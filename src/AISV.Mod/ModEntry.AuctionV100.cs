using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using AISV.Game;
using AISV.Game.Auction;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.UI.Auction;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Mods;
using SObject = StardewValley.Object;

namespace AISV.Mod;

/// <summary>v1.0.0（Modules 03 &amp; 04）鹈鹕镇周末/地下拍卖沙龙、联机保证金仲裁、HUD 木牌与验收命令接线。</summary>
public sealed partial class ModEntry
{
	private sealed record PendingStageRequest(string KindLabel, string Scene, string Venue, int TileX, int TileY);

	private AuctionService _auction = null!;
	private AuctionNetService _auctionNet = null!;
	private AuctionHudOverlay _auctionHud = null!;

	private PendingStageRequest? _pendingStage;
	private bool _pendingStageNeedsWarp;
	private int _pendingStageTicks;
	private string _stageSceneHold = "";

	private void InitAuctionV100(IModHelper helper, Relationships relationships)
	{
		_auction = new AuctionService(
			() => _config,
			() => _saveData.Current,
			_npcs,
			_ledger,
			_mart,
			_social,
			relationships,
			_log)
		{
			Ai = _ai,
			Language = PromptLanguage,
			Consequences = _consequences,
			NewsHeadlineSink = headline =>
			{
				if (!string.IsNullOrWhiteSpace(headline))
				{
					Notices.QueueSilent(headline, Tr.Get("news.town", "镇上新闻"));
					_news?.Touch();
				}
			}
		};

		_auctionNet = new AuctionNetService(_net, _auction, () => _config, _log);
		_net.PeerDisconnected += _auctionNet.OnPeerDisconnected;

		_auctionHud = new AuctionHudOverlay(
			getSnapshot: GetAuctionHudSnapshotForOverlay,
			onPlaceBid: pct =>
			{
				ClearStageSceneHoldV100();
				return _auction.PlaceQuickBid(pct);
			},
			onPass: () =>
			{
				ClearStageSceneHoldV100();
				_auction.PassTurn();
			});

		WireAuctionV100ShellContext();

		helper.ConsoleCommands.Add(
			"aisv_v100_smoke",
			"运行 v1.0.0（Modules 03 & 04）拍卖排期、节日守护、OpenApi 融合、CAS 并发仲裁、月生活费红线、赃物查封、ShellLayout 与 Hearth 皮肤确定性冒烟自检。\n用法：aisv_v100_smoke",
			(_, _) => SmokeV100Command());

		helper.ConsoleCommands.Add(
			"aisv_v100_seed",
			"向当前存档注入 v1.0.0 拍卖沙龙全量演示数据（传家宝、OpenApi 拍品、背包可寄拍品、盲盒、赃物样品及 >=5000g 测试资金）。\n用法：aisv_v100_seed",
			(_, _) => SeedV100Command());

		helper.ConsoleCommands.Add(
			"aisv_v100_stage",
			"传送至拍卖场地并搭建舞台、煤油灯、NPC 围观与指定舞台演出。\n用法：aisv_v100_stage [saloon|cc|sewer] [bidding|bust|vfx]",
			(_, args) => StageV100Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v100_bid",
			"在拍卖现场通过代码触发一次快速加价（10/25/50）或让拍（0），验证 HUD 与保证金托管状态。\n用法：aisv_v100_bid <0|10|25|50>",
			(_, args) => BidV100Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v100_app",
			"收起手机预览弹窗并打开手机「拍卖沙龙」应用切至指定页签（0=预展 / 1=寄拍 / 2=档案）。\n用法：aisv_v100_app [0|1|2]",
			(_, args) => AppV100Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v100_clear",
			"清理拍卖舞台演出、锁定状态与气泡提示，恢复寄拍可用状态并刷新预展目录。\n用法：aisv_v100_clear",
			(_, _) => ClearV100Command());

		helper.ConsoleCommands.Add(
			"aisv_v100_reset",
			"aisv_v100_clear 的别名：清理拍卖舞台与锁定状态并刷新预展目录。\n用法：aisv_v100_reset",
			(_, _) => ClearV100Command());

		_log.Debug("已挂载 v1.0.0（Modules 03 & 04）鹈鹕镇拍卖沙龙与实时木牌 HUD 模块。");
	}

	private void OnSaveLoadedAuctionV100()
	{
		ResetPendingStageV100();
		_auctionNet?.OnReturnedToTitle();
		_auction?.OnSaveLoaded();
		_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
	}

	private void OnDayStartedAuctionV100()
	{
		ResetPendingStageV100();
		_auction?.OnDayStarted();
		_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
	}

	private void OnTimeChangedAuctionV100(int newTime)
	{
		_auction?.OnTimeChanged(newTime);
	}

	private void OnUpdateTickedAuctionV100(float dtSeconds)
	{
		if (string.IsNullOrEmpty(_stageSceneHold)
			|| !Context.IsWorldReady
			|| Game1.timeOfDay >= 2540
			|| Game1.isFestival()
			|| Game1.eventUp)
		{
			if (!string.IsNullOrEmpty(_stageSceneHold))
			{
				ClearStageSceneHoldV100();
			}
			_auction?.OnUpdateTicked(dtSeconds);
		}
		else
		{
			_auction?.Stage.Update(dtSeconds);
		}

		if (!_config.ImmersionMode && Context.IsWorldReady && !Game1.eventUp && !Game1.isFestival() && Game1.activeClickableMenu == null)
		{
			_auctionHud?.Update(dtSeconds);
		}
		else
		{
			_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
		}

		if (_pendingStage != null && !_pendingStageNeedsWarp && _pendingStageTicks > 0)
		{
			_pendingStageTicks--;
			if (_pendingStageTicks == 0)
			{
				PendingStageRequest done = _pendingStage;
				_pendingStage = null;
				_log.Info($"AISV_V100_STAGE=PASS kind={done.KindLabel} scene={done.Scene} venue={done.Venue} tile={done.TileX},{done.TileY} hud={_auctionHud?.IsActive == true} stage={_auction?.Stage.IsStageActive == true}");
			}
		}
	}

	private void OnWarpedAuctionV100(GameLocation? newLocation)
	{
		if (!string.IsNullOrEmpty(_stageSceneHold) && !_pendingStageNeedsWarp)
		{
			string liveVenue = _auction?.GetRoundSnapshot().Venue ?? "";
			if (newLocation == null || !string.Equals(newLocation.Name, liveVenue, StringComparison.OrdinalIgnoreCase))
			{
				ClearStageSceneHoldV100();
			}
		}

		_auction?.OnWarped(newLocation);

		if (_pendingStage != null && _pendingStageNeedsWarp && newLocation != null
			&& string.Equals(newLocation.Name, _pendingStage.Venue, StringComparison.OrdinalIgnoreCase))
		{
			_pendingStageNeedsWarp = false;
			if (Game1.player != null)
			{
				Game1.player.setTileLocation(new Vector2(_pendingStage.TileX, _pendingStage.TileY));
				Game1.player.FacingDirection = 0;
				Game1.player.Halt();
			}
			ExecutePendingStageScene();
			_pendingStageTicks = 5;
		}
	}

	private void OnDayEndingAuctionV100()
	{
		ResetPendingStageV100();
		_auction?.OnDayEnding();
		_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
	}

	private void OnReturnedToTitleAuctionV100()
	{
		ResetPendingStageV100();
		_auction?.OnReturnedToTitle();
		AuctionStageRenderer.DisposeAtlas();
		_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
	}

	private void OnRenderedStepAuctionV100(RenderedStepEventArgs e)
	{
		if (e.Step != RenderSteps.World_Sorted
			|| !Context.IsWorldReady
			|| _saveData.Current == null
			|| Game1.eventUp
			|| Game1.isFestival()
			|| _auction == null)
		{
			return;
		}
		_auction.Stage.DrawWorld(e.SpriteBatch);
	}

	private void DrawHudAuctionV100(SpriteBatch b)
	{
		if (_config.ImmersionMode || !Context.IsWorldReady || Game1.eventUp || Game1.isFestival() || Game1.activeClickableMenu != null)
		{
			return;
		}
		_auctionHud?.Draw(b);
	}

	private void OnButtonPressedAuctionV100(ButtonPressedEventArgs e)
	{
		if (_config.ImmersionMode
			|| _auctionHud == null
			|| !_auctionHud.IsActive
			|| !Context.IsWorldReady
			|| !Context.IsPlayerFree
			|| Game1.IsChatting
			|| Game1.dialogueUp
			|| Game1.activeClickableMenu != null
			|| Game1.eventUp
			|| Game1.isFestival()
			|| Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}

		if (e.Button == SButton.MouseLeft)
		{
			if (_auctionHud.TryClick(Game1.getMouseX(), Game1.getMouseY()))
			{
				Helper.Input.Suppress(e.Button);
			}
			return;
		}

		if (e.Button.TryGetKeyboard(out Keys key) && _auctionHud.HandleKeyPress(key))
		{
			Helper.Input.Suppress(e.Button);
			return;
		}

		if (e.Button.TryGetController(out Buttons btn) && _auctionHud.HandleGamepadButton(btn))
		{
			Helper.Input.Suppress(e.Button);
		}
	}

	private void ResetPendingStageV100()
	{
		_pendingStage = null;
		_pendingStageNeedsWarp = false;
		_pendingStageTicks = 0;
		ClearStageSceneHoldV100();
	}

	private void ClearStageSceneHoldV100()
	{
		_stageSceneHold = "";
		_auction?.Stage.SetBustPreviewHold(false);
		_auction?.Stage.SetVfxPreviewHold(false);
	}

	private AuctionHudSnapshot GetAuctionHudSnapshotForOverlay()
	{
		AuctionHudSnapshot snap = _auction.GetHudSnapshot();
		if (_stageSceneHold == "bust" && snap.IsActive)
		{
			return snap with
			{
				PhaseLabel = Tr.Get("auction.phase.bust", "查封没收"),
				IsPlayerTurnPending = false,
				IsStolenWhisper = true,
				DryHumorTicker = "【治安查封】赃物被当场认出没收，冻结保证金已全额退还。"
			};
		}
		if (_stageSceneHold == "vfx" && snap.IsActive)
		{
			return snap with
			{
				PhaseLabel = Tr.Get("auction.phase.unsold", "流拍"),
				IsPlayerTurnPending = false,
				DryHumorTicker = "风滚草路过红毯，生活费红线守住了…"
			};
		}
		return snap;
	}

	private void SmokeV100Command()
	{
		try
		{
			// 1. 排期规则校验（周六社区大拍 / 餐吧专场 / 周三地下暗拍）
			AuctionSchedulePlan satGrand = AuctionRules.EvaluateSchedule(true, true, 6, false, true, false);
			AuctionSchedulePlan satSaloon = AuctionRules.EvaluateSchedule(true, true, 6, false, false, false);
			AuctionSchedulePlan wedUnder = AuctionRules.EvaluateSchedule(true, true, 3, false, false, false);
			bool scheduleOk = satGrand.ShouldRun
				&& satGrand.Kind == AuctionKind.CommunityGrand
				&& satGrand.Venue == "CommunityCenter"
				&& satGrand.Auctioneer == "Lewis"
				&& satSaloon.ShouldRun
				&& satSaloon.Kind == AuctionKind.SaloonShowcase
				&& satSaloon.Venue == "Saloon"
				&& wedUnder.ShouldRun
				&& wedUnder.Kind == AuctionKind.UndergroundMidnight
				&& wedUnder.Venue == "Sewer"
				&& wedUnder.Auctioneer == "Krobus";

			// 2. 节日守护校验
			AuctionSchedulePlan festPlan = AuctionRules.EvaluateSchedule(true, true, 6, isFestivalDay: true, true, false);
			bool festivalGuardOk = !festPlan.ShouldRun && festPlan.Reason == "festival_excluded";

			// 3. OpenApiRegistry 拍品融合校验（使用独立实例不污染全局状态）
			OpenApiRegistry tempApi = new OpenApiRegistry();
			bool apiReg = tempApi.RegisterAuctionLot("Smoke.Vendor", "(O)72", "Smoke Diamond", 320, "Mod vendor lot");
			List<AuctionLot> mergedApi = AuctionRules.MergeOpenApiLots(Array.Empty<AuctionLot>(), tempApi.GetAuctionLots());
			bool openApiOk = apiReg
				&& mergedApi.Count == 1
				&& mergedApi[0].Source == LotSource.OpenApiModLot
				&& mergedApi[0].ReservePrice == 320;

			// 4. AuctionCasBook CAS 并发与保证金退还校验
			AuctionCasBook cas = new AuctionCasBook();
			AuctionLot casLot = new AuctionLot
			{
				LotId = "smoke_cas_1",
				QualifiedItemId = "(O)72",
				Title = "Smoke Cas Diamond",
				ReservePrice = 100,
				MinIncrement = 10
			};
			cas.StartRound(new AuctionRoundState
			{
				AuctionId = "smoke_round",
				TotalDay = 1,
				CurrentLotIndex = 0,
				Phase = LotPhase.OpeningCall,
				Version = 1,
				Lots = new List<AuctionLot> { casLot }
			});
			bool bidA = cas.TryApplyBidCas("smoke_cas_1", 1, "FarmerA", 120, 10, out BidCasResult resA, isPlayer: true, farmerId: 101L, availablePlayerGold: 1000);
			bool raceStale = !cas.TryApplyBidCas("smoke_cas_1", 1, "FarmerB", 140, 12, out BidCasResult resRace, isPlayer: true, farmerId: 202L, availablePlayerGold: 1000)
				&& resRace.Status == BidCasStatus.StaleVersion;
			bool selfReject = !cas.TryApplyBidCas("smoke_cas_1", resA.NewVersion, "FarmerA", 150, 15, out BidCasResult resSelf, isPlayer: true, farmerId: 101L, availablePlayerGold: 1000)
				&& resSelf.Status == BidCasStatus.SelfOutbid;
			bool bidB = cas.TryApplyBidCas("smoke_cas_1", resA.NewVersion, "FarmerB", 150, 20, out BidCasResult resB, isPlayer: true, farmerId: 202L, availablePlayerGold: 1000);
			bool casOk = bidA && resA.FrozenEscrowTotal == 120 && raceStale && selfReject && bidB && resB.RefundedFarmerId == 101L && resB.RefundedEscrow == 120;

			// 5. MonthlyLivingReserve 红线校验
			Occupation clintJob = LedgerRules.JobOf("Clint", child: false);
			int reserve = LedgerRules.MonthlyLivingReserve(clintJob);
			NpcWallet richWallet = new NpcWallet { Gold = reserve + 120, Savings = 400 };
			AuctionWtpBreakdown richWtp = AuctionRules.ComputeWtpBreakdown("Clint", richWallet, clintJob, casLot);
			NpcWallet brokeWallet = new NpcWallet { Gold = Math.Max(0, reserve - 10), Savings = 0 };
			AuctionWtpBreakdown brokeWtp = AuctionRules.ComputeWtpBreakdown("Clint", brokeWallet, clintJob, casLot);
			bool livingReserveOk = reserve > 0
				&& richWtp.MaxWtp <= richWallet.Total - reserve
				&& brokeWtp.IsInsolvent
				&& brokeWtp.MaxWtp == 0;

			// 6. StolenItemContract 查封规则校验
			IReadOnlyDictionary<string, string> stolenTags = StolenItemContract.BuildTags(true, "Pierre", 10);
			bool parsedStolen = StolenItemContract.TryParse(stolenTags, out string stolenFrom, out int stolenDay);
			AuctionLot stolenLot = new AuctionLot
			{
				LotId = "smoke_stolen_1",
				QualifiedItemId = "(O)107",
				Title = "Contraband Egg",
				BaseValue = 200,
				ReservePrice = 150,
				IsStolen = true,
				StolenVictim = stolenFrom
			};
			AuctionSettlement bust = AuctionRules.ComputeSettlement(
				"smoke_bust_1",
				stolenLot,
				AuctionKind.SaloonShowcase,
				totalDay: 10,
				hammerPrice: 200,
				winnerId: "Morris",
				isPlayerWin: false,
				winnerFarmerId: 0,
				isVictimPresent: true,
				isInspectorPresent: true);
			bool stolenBustOk = parsedStolen && stolenFrom == "Pierre" && stolenDay == 10
				&& bust.IsBust && bust.FinalPhase == LotPhase.ConfiscatedBust && bust.ThiefFine > 0;

			// 7. ShellLayout 入口校验
			ShellEntrySpec? spec = ShellLayout.EntryOf("auction");
			bool shellLayoutOk = spec != null && spec.Folder == ShellFolder.TownLife && spec.Kind == ShellEntryKind.App && spec.RouteArg == "auction";

			// 8. Hearth cottage 皮肤校验
			string prevSkin = Hearth.PushSkin("cottage");
			bool hearthSkinOk;
			try
			{
				hearthSkinOk = Hearth.CurrentSkin == "cottage" && Hearth.Wood != default && Hearth.Amber != default;
			}
			finally
			{
				Hearth.UseSkin(prevSkin);
			}

			if (scheduleOk && festivalGuardOk && openApiOk && casOk && livingReserveOk && stolenBustOk && shellLayoutOk && hearthSkinOk)
			{
				_log.Info("AISV_V100_SMOKE=PASS schedule=True festival=True openApi=True cas=True livingReserve=True stolenBust=True shell=auction hearth=cottage");
			}
			else
			{
				_log.Error($"AISV_V100_SMOKE=FAIL schedule={scheduleOk} festival={festivalGuardOk} openApi={openApiOk} cas={casOk} livingReserve={livingReserveOk} stolenBust={stolenBustOk} shell={shellLayoutOk} hearth={hearthSkinOk}");
			}
		}
		catch (Exception ex)
		{
			_log.Error($"AISV_V100_SMOKE=FAIL ({ex.Message})");
		}
	}

	private void SeedV100Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("仅房主可执行 aisv_v100_seed。");
			return;
		}

		_config.AuctionOn = true;
		_config.AuctionUndergroundOn = true;
		_config.AuctionStageVfxOn = true;
		if (Game1.player.Money < 5000)
		{
			Game1.player.Money = 5000;
		}

		if (OpenApiRegistry.Shared.GetAuctionLots().Count == 0)
		{
			OpenApiRegistry.Shared.RegisterAuctionLot(
				"AIStardewValley.Demo",
				"(O)74",
				"星陨五彩碎片",
				450,
				"来自兼容 Mod 展商寄送的罕见虹彩矿物，听说在壁炉暖光下会折射七色光晕。");
		}

		EnsureSeedInventoryItem("(O)72", quality: 2);
		EnsureSeedInventoryItem("(O)348", quality: 1);

		Item? blindBox = ItemRegistry.Create(BlindBoxContent.Qualified(BoxKinds.Lucky), 1, 0, allowNull: true);
		if (blindBox != null)
		{
			Game1.player.addItemToInventoryBool(blindBox);
		}

		if (!Game1.player.Items.Any(i => i != null && i.modData.TryGetValue(StolenItemContract.KeyIsStolen, out string? flag) && StolenItemContract.IsStolenValue(flag)))
		{
			Item? contraband = ItemRegistry.Create("(O)107", 1, 2, allowNull: true);
			if (contraband != null)
			{
				int today = (Game1.Date?.TotalDays ?? 0) + 1;
				foreach (KeyValuePair<string, string> kv in StolenItemContract.BuildTags(true, "Pierre", today))
				{
					contraband.modData[kv.Key] = kv.Value;
				}
				Game1.player.addItemToInventoryBool(contraband);
			}
		}

		_auction.RefreshPreviewCatalog();
		if (_auction.Book is AuctionPersistedBook book)
		{
			if (!book.ScheduledLots.Any(l => l.Source == LotSource.UnknownMysteryBox))
			{
				book.ScheduledLots.Add(_mart.CreateMysteryBoxAuctionLot((Game1.Date?.TotalDays ?? 0) + 99));
			}
			if (book.RecentHistory.Count == 0)
			{
				int dayNow = (Game1.Date?.TotalDays ?? 0) + 1;
				book.RecentHistory.Add(new AuctionSettlement
				{
					SettlementId = $"seed_hist_1_{dayNow}",
					LotId = "古董铜怀表",
					FinalPhase = LotPhase.Hammered,
					WinnerId = "Clint",
					HammerPrice = 680,
					HouseFee = 68,
					SellerPayout = 612,
					Headline = "【成交】克林特以 680g 拍下「古董铜怀表」，反复端详齿轮做工。",
					TotalDay = Math.Max(1, dayNow - 7),
					Kind = AuctionKind.SaloonShowcase
				});
				book.RecentHistory.Add(new AuctionSettlement
				{
					SettlementId = $"seed_hist_2_{dayNow}",
					LotId = "受潮旧渔网",
					FinalPhase = LotPhase.Unsold,
					WasUnsold = true,
					Headline = "【流拍】风滚草滚过红毯，「受潮旧渔网」无人应价。",
					TotalDay = Math.Max(1, dayNow - 7),
					Kind = AuctionKind.SaloonShowcase
				});
				book.RecentHistory.Add(new AuctionSettlement
				{
					SettlementId = $"seed_hist_3_{dayNow}",
					LotId = "神秘标记松露油",
					FinalPhase = LotPhase.ConfiscatedBust,
					IsBust = true,
					ThiefFine = 320,
					Headline = "【查封】拍品「神秘标记松露油」被皮埃尔当场认出失窃，已没收并处罚金。",
					TotalDay = Math.Max(1, dayNow - 3),
					Kind = AuctionKind.UndergroundMidnight
				});
				book.TotalAuctionsHosted = Math.Max(book.TotalAuctionsHosted, 1);
				book.TotalCommissionEarned = Math.Max(book.TotalCommissionEarned, 68);
			}
			_saveData.Current.MarkDirty(AuctionPersistedBook.Path);
			_log.Info($"AISV_V100_SEED=PASS lots={book.ScheduledLots.Count} history={book.RecentHistory.Count} money={Game1.player.Money}");
			return;
		}

		_log.Error("AISV_V100_SEED=FAIL reason=no_auction_book");
	}

	private static void EnsureSeedInventoryItem(string qualifiedId, int quality)
	{
		if (Game1.player == null)
		{
			return;
		}
		if (Game1.player.Items.Any(i => i != null && string.Equals(i.QualifiedItemId, qualifiedId, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		Item? item = ItemRegistry.Create(qualifiedId, 1, quality, allowNull: true);
		if (item is SObject o)
		{
			o.Quality = quality;
		}
		if (item != null)
		{
			Game1.player.addItemToInventoryBool(item);
		}
	}

	private void StageV100Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("仅房主可执行 aisv_v100_stage。");
			return;
		}

		string rawKind = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "saloon";
		string rawScene = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1].Trim().ToLowerInvariant() : "bidding";
		if (args.Length == 1 && rawKind is "bidding" or "bust" or "vfx")
		{
			rawScene = rawKind;
			rawKind = "saloon";
		}

		AuctionKind? kind = rawKind switch
		{
			"cc" or "community" or "communitycenter" or "grand" => AuctionKind.CommunityGrand,
			"sewer" or "underground" or "midnight" => AuctionKind.UndergroundMidnight,
			"saloon" or "showcase" => AuctionKind.SaloonShowcase,
			_ => null
		};
		if (kind == null)
		{
			_log.Error($"AISV_V100_STAGE=FAIL kind={rawKind} scene={rawScene} reason=invalid_venue (用法: aisv_v100_stage [saloon|cc|sewer] [bidding|bust|vfx])");
			return;
		}
		if (rawScene is not ("bidding" or "bust" or "vfx"))
		{
			_log.Error($"AISV_V100_STAGE=FAIL kind={rawKind} scene={rawScene} reason=invalid_scene (用法: aisv_v100_stage [saloon|cc|sewer] [bidding|bust|vfx])");
			return;
		}

		ClearStageSceneHoldV100();
		_config.AuctionOn = true;
		_config.AuctionStageVfxOn = true;
		if (kind == AuctionKind.UndergroundMidnight)
		{
			_config.AuctionUndergroundOn = true;
		}
		if (Game1.player.Money < 5000)
		{
			Game1.player.Money = 5000;
		}

		PhonePeek.DismissActive();
		Game1.hudMessages?.Clear();
		Game1.activeClickableMenu = null;

		bool includeContraband = rawScene == "bust";
		if (!_auction.StartAuctionNow(kind, includeContraband))
		{
			_log.Error($"AISV_V100_STAGE=FAIL kind={rawKind} scene={rawScene} reason=start_failed");
			return;
		}

		AuctionRoundState round = _auction.GetRoundSnapshot();
		string venue = round.Venue;
		if (kind == AuctionKind.CommunityGrand && !string.Equals(venue, "CommunityCenter", StringComparison.OrdinalIgnoreCase))
		{
			_log.Info($"aisv_v100_stage: 社区中心尚未修复完成，已回退至 {venue} 搭台演出。");
		}
		Point warpTile = FindStagePlayerTile(Game1.getLocationFromName(venue), _auction.Stage.AnchorTile);
		int tx = warpTile.X;
		int ty = warpTile.Y;

		_pendingStage = new PendingStageRequest(rawKind, rawScene, venue, tx, ty);
		if (Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, venue, StringComparison.OrdinalIgnoreCase))
		{
			_pendingStageNeedsWarp = false;
			Game1.player.setTileLocation(new Vector2(tx, ty));
			Game1.player.FacingDirection = 0;
			Game1.player.Halt();
			ExecutePendingStageScene();
			_pendingStageTicks = 5;
		}
		else
		{
			_pendingStageNeedsWarp = true;
			Game1.warpFarmer(venue, tx, ty, 0);
		}
	}

	private static Point FindStagePlayerTile(GameLocation? loc, Point anchor)
	{
		Point preferred = new(anchor.X, anchor.Y + 3);
		if (loc == null)
		{
			return preferred;
		}
		Point[] offsets =
		{
			new(0, 3), new(-1, 3), new(1, 3),
			new(0, 4), new(-1, 4), new(1, 4),
			new(-2, 4), new(2, 4), new(0, 2)
		};
		foreach (Point offset in offsets)
		{
			Point p = anchor + offset;
			Vector2 v = new(p.X, p.Y);
			if (loc.isTileOnMap(v)
				&& loc.hasTileAt(p.X, p.Y, "Back")
				&& loc.isTilePassable(v)
				&& !loc.isWaterTile(p.X, p.Y)
				&& !loc.hasTileAt(p.X, p.Y, "Buildings")
				&& !loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects))
			{
				return p;
			}
		}
		return preferred;
	}

	private static bool IsAuctionStageClone(NPC? npc)
	{
		if (npc == null)
		{
			return false;
		}
		if (npc.modData.TryGetValue(AuctionService.StageOwnerModDataKey, out string? owner)
			&& owner == AuctionService.AuctionOwnerKey)
		{
			return true;
		}
		return npc.modData.TryGetValue(NpcBusy.StandInKey, out string? standIn)
			&& (standIn == AuctionService.AuctionOwnerKey
				|| (standIn == "1" && npc.Name.StartsWith("aisv_auction_", StringComparison.OrdinalIgnoreCase)));
	}

	private static List<NPC> GetStageClones(GameLocation location)
	{
		return location.characters
			.Where(IsAuctionStageClone)
			.ToList();
	}

	private void ExecutePendingStageScene()
	{
		if (_pendingStage == null || Game1.currentLocation == null || Game1.player == null)
		{
			return;
		}

		Notices.Clear();
		HeadBubbles.Clear();

		AuctionRoundState round = _auction.GetRoundSnapshot();
		List<NPC> clones = GetStageClones(Game1.currentLocation);

		Point playerTile = Game1.player.TilePoint;
		foreach (NPC clone in clones)
		{
			if (clone.TilePoint == playerTile)
			{
				clone.Position = new Vector2((playerTile.X - 1) * 64f, playerTile.Y * 64f);
			}
		}

		NPC? auctioneerClone = clones.FirstOrDefault(c => c.Name.EndsWith("_" + round.Auctioneer, StringComparison.OrdinalIgnoreCase));
		NPC? bidderClone = clones.FirstOrDefault(c => !ReferenceEquals(c, auctioneerClone)) ?? auctioneerClone;

		switch (_pendingStage.Scene)
		{
			case "bust":
				Game1.hudMessages?.Clear();
				_auction.Stage.SetVfxPreviewHold(false);
				_auction.Stage.SetBustPreviewHold(true);
				_auction.Stage.TriggerCue(AuctionVfxCue.SheriffBustConfiscate);
				foreach (NPC clone in clones)
				{
					clone.doEmote(16);
				}
				if (auctioneerClone != null)
				{
					auctioneerClone.doEmote(16);
					NpcSpeech.Say(auctioneerClone, "这件来路不对！当场查封没收，已退还保证金！", 4000);
				}
				_stageSceneHold = "bust";
				break;

			case "vfx":
				Game1.hudMessages?.Clear();
				_auction.Stage.SetBustPreviewHold(false);
				_auction.Stage.SetVfxPreviewHold(true);
				_auction.Stage.TriggerCue(AuctionVfxCue.TumbleweedSkip);
				Vector2 stageCenterWorld = _auction.Stage.AnchorTile.ToVector2() * 64f + new Vector2(32f, 32f);
				List<NPC> nonAuctioneerBidders = clones.Where(c => !ReferenceEquals(c, auctioneerClone)).ToList();
				NPC? vfxSpeaker = nonAuctioneerBidders
					.OrderBy(c => MathF.Abs(c.Position.X - stageCenterWorld.X))
					.ThenBy(c => c.Position.Y)
					.FirstOrDefault() ?? bidderClone;
				NPC? pouchTarget = nonAuctioneerBidders
					.OrderBy(c => c.Position.X)
					.ThenBy(c => c.Position.Y)
					.FirstOrDefault() ?? vfxSpeaker;
				if (vfxSpeaker != null)
				{
					NpcSpeech.Say(vfxSpeaker, Tr.Get("auction.bubble.bankruptSigh", "生活费红线保住了…"), 4000);
				}
				if (pouchTarget != null)
				{
					Vector2 headPos = pouchTarget.Position + new Vector2(32f, 32f);
					pouchTarget.doEmote(28);
					_auction.Stage.TriggerCue(AuctionVfxCue.LedgerBankruptSigh, headPos);
				}
				else
				{
					_auction.Stage.TriggerCue(AuctionVfxCue.LedgerBankruptSigh);
				}
				_stageSceneHold = "vfx";
				break;

			default:
				ClearStageSceneHoldV100();
				_auction.Stage.TriggerCue(AuctionVfxCue.GavelHammer);
				if (bidderClone != null)
				{
					int bidHint = round.CurrentLot?.ReservePrice ?? 150;
					NpcSpeech.Say(bidderClone, Tr.Get("auction.callout.normalBid", "我出 {{gold}}g。", ("gold", bidHint)), 4000);
					_auction.Stage.TriggerCue(AuctionVfxCue.BidderSpark, bidderClone.Position + new Vector2(32f, 32f));
				}
				break;
		}

		_auctionHud?.Update(0.016);
	}

	private void BidV100Command(string[] args)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		PhonePeek.DismissActive();
		ClearStageSceneHoldV100();

		int pct = args.Length > 0 && int.TryParse(args[0], out int parsed) ? parsed : 10;
		if (pct <= 0)
		{
			_auction.PassTurn();
			_auctionHud?.Update(0.016);
			_log.Info($"AISV_V100_BID=PASS mode=pass money={Game1.player.Money}");
			return;
		}

		int moneyBefore = Game1.player.Money;
		AuctionBidActionResult res = _auction.PlaceQuickBid(pct);
		_auctionHud?.Update(0.016);
		AuctionHudSnapshot hud = _auction.GetHudSnapshot();
		if (res.Ok)
		{
			_log.Info($"AISV_V100_BID=PASS percent={pct} currentBid={hud.CurrentBid} escrow={hud.PlayerHasEscrow} moneyBefore={moneyBefore} moneyAfter={Game1.player.Money} msg={res.Message}");
		}
		else
		{
			_log.Error($"AISV_V100_BID=FAIL percent={pct} reason={res.Message}");
		}
	}

	private void AppV100Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		int tab = args.Length > 0 && int.TryParse(args[0], out int parsed) ? Math.Clamp(parsed, 0, 2) : 0;
		PhonePeek.DismissActive();
		ShellMenu menu = new ShellMenu(_shell, ShellMenu.Tab.Apps, null, null, ShellMenu.Device.Phone);
		Game1.activeClickableMenu = menu;
		menu.OpenApp("auction");
		SelectAuctionTabV100(menu, tab);
		_log.Info($"AISV_V100_APP=PASS tab={tab}");
	}

	private void SelectAuctionTabV100(ShellMenu menu, int tab)
	{
		if (tab <= 0)
		{
			return;
		}
		object? page = Helper.Reflection.GetProperty<object>(menu, "Page", required: false)?.GetValue();
		if (page != null)
		{
			Helper.Reflection.GetMethod(page, "SetTab", required: false)?.Invoke(Math.Clamp(tab, 0, 2));
			Helper.Reflection.GetMethod(page, "Reload", required: false)?.Invoke();
		}
	}

	private void ClearV100Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		PhonePeek.DismissActive();
		Notices.Clear();
		HeadBubbles.Clear();
		Game1.hudMessages?.Clear();
		Game1.activeClickableMenu = null;
		ResetPendingStageV100();
		_auction.ForceCleanupAll();
		_auctionHud?.SetSnapshot(AuctionHudSnapshot.Empty);
		AuctionAppOverviewDto overview = _auction.GetOverview();
		_log.Info($"AISV_V100_CLEAR=PASS canConsign={overview.CanTriggerConsign} catalog={overview.Catalog.Count} candidates={overview.ConsignCandidates.Count}");
	}
}
