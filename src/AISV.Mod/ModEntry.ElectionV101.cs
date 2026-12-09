using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Election;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Election;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.UI.Election;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buffs;
using StardewValley.Menus;
using StardewValley.Mods;

namespace AISV.Mod;

/// <summary>v1.0.1（Module 05）镇长竞选、市政议会、广场舞台、三选一政令 Buff 与验收命令接线。</summary>
public sealed partial class ModEntry
{
	private enum PendingElectionStagePhase
	{
		None = 0,
		WaitingWarpAndFade = 1,
		WaitingViewportSnap = 2,
		WaitingDebateBubbles = 3,
		WaitingFinalLog = 4
	}

	private sealed record PendingElectionStageRequest(string Mode, bool OpenDebateMenu, int TileX, int TileY, int Facing);

	private ElectionService _election = null!;
	private ElectionNetService _electionNet = null!;

	private PendingElectionStageRequest? _pendingElectionStage;
	private PendingElectionStagePhase _pendingElectionPhase;
	private bool _pendingElectionNeedsWarp;
	private int _pendingElectionTicks;

	private bool _pendingOpenDebateAfterWarp;
	private bool _pendingOpenDebateArrived;
	private Point _pendingOpenDebateTargetTile;
	private int _pendingOpenDebateSettleTicks;
	private int _pendingOpenDebateTimeoutTicks;

	private int _lastElectionMedicalRefundDay = -1;
	private readonly Dictionary<string, int> _refundedMailboxCounts = new(StringComparer.OrdinalIgnoreCase);
	private readonly ConditionalWeakTable<ShopMenu, object> _discountedShopMenus = new();

	private void InitElectionV101(IModHelper helper, Relationships relationships, MaterialFactory materials)
	{
		_election = new ElectionService(
			() => _config,
			() => _saveData.Current,
			_npcs,
			_ledger,
			_social,
			relationships,
			_log)
		{
			Ai = _ai,
			Language = PromptLanguage,
			MartRevenueProvider = () => _mart?.Sales?.All
				.Where(s => s.Source == StoreSale.Ours)
				.Sum(s => s.Total) ?? 0,
			MartSuccessProvider = () => (_mart?.Sales?.All
				.Where(s => s.Source == StoreSale.Ours)
				.Sum(s => s.Total) ?? 0) >= 5000,
			NewsHeadlineSink = headline =>
			{
				if (!string.IsNullOrWhiteSpace(headline))
				{
					Notices.QueueSilent(headline, Tr.Get("news.town", "镇上新闻"));
					_news?.Touch();
				}
			}
		};

		_electionNet = new ElectionNetService(_net, _election, () => _config, _log);
		_net.PeerDisconnected += _electionNet.OnPeerDisconnected;
		materials.VillageStateProvider = _election.BuildVillageStatePromptBlock;

		WireElectionShellContext();
		helper.Events.Input.ButtonPressed += OnButtonPressedElectionV101;

		helper.ConsoleCommands.Add(
			"aisv_v101_smoke",
			"运行 v1.0.1（Module 05）双季竞选排期、节日顺延、40/40/20 算票、三选一 Buff、6 项市政法案、失信抗议、ShellLayout 与 Hearth 皮肤确定性冒烟自检。\n用法：aisv_v101_smoke",
			(_, _) => SmokeV101Command());

		helper.ConsoleCommands.Add(
			"aisv_v101_seed",
			"向当前存档注入 v1.0.1 镇长竞选演示数据（解锁玩家与 Lewis/Pierre/Robin 候选人、示例辩论/议会状态与充足测试资金）。\n用法：aisv_v101_seed",
			(_, _) => SeedV101Command());

		helper.ConsoleCommands.Add(
			"aisv_v101_stage",
			"传送至鹈鹕镇广场并搭建辩论舞台、夜间暖黄路灯或餐吧前抗议场景。\n用法：aisv_v101_stage <debate|lamps|protest> [stageonly]",
			(_, args) => StageV101Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v101_ballot",
			"打开镇长竞选木质黑板开票与三选一 Buff 弹窗（可选 reveal 立即揭晓胜选与 Buff 卡）。\n用法：aisv_v101_ballot [reveal]",
			(_, args) => BallotV101Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v101_app",
			"收起手机预览弹窗并打开手机「镇长竞选」应用切至指定页签（0=竞选辩论 / 1=市政议会 / 2=民意开票）。\n用法：aisv_v101_app [0|1|2]",
			(_, args) => AppV101Command(args));

		_log.Debug("已挂载 v1.0.1（Module 05）鹈鹕镇镇长竞选与市政议会模块。");
	}

	private void OnSaveLoadedElectionV101()
	{
		ResetPendingElectionStageV101();
		_lastElectionMedicalRefundDay = -1;
		_refundedMailboxCounts.Clear();
		_electionNet?.OnReturnedToTitle();
		_election?.OnSaveLoaded();
		SyncMayorSpeedBuffV101();
	}

	private void OnDayStartedElectionV101()
	{
		ResetPendingElectionStageV101();
		_election?.OnDayStarted();
		SyncMayorSpeedBuffV101();
		TryRefundMorningFaintMedicalAidV101();
	}

	private void OnTimeChangedElectionV101(int newTime)
	{
		_election?.OnTimeChanged(newTime);
	}

	private void OnUpdateTickedElectionV101(float dtSeconds)
	{
		_election?.OnUpdateTicked(dtSeconds);
		AdvancePendingElectionStageV101();
		AdvancePendingOpenDebateAfterWarpV101();
	}

	private void AdvancePendingElectionStageV101()
	{
		if (_pendingElectionStage == null || _pendingElectionNeedsWarp || Game1.IsFading())
		{
			return;
		}

		if (_pendingElectionTicks > 0)
		{
			_pendingElectionTicks--;
			if (_pendingElectionTicks > 0)
			{
				return;
			}
		}

		switch (_pendingElectionPhase)
		{
			case PendingElectionStagePhase.WaitingViewportSnap:
				if (Game1.player != null)
				{
					Game1.player.setTileLocation(new Vector2(_pendingElectionStage.TileX, _pendingElectionStage.TileY));
					Game1.player.FacingDirection = _pendingElectionStage.Facing;
					Game1.player.Halt();
				}
				PhonePeek.DismissActive();
				ExecutePendingElectionStageScene();
				if (_pendingElectionStage.Mode == "debate" && _pendingElectionStage.OpenDebateMenu)
				{
					// 等待约 12 tick (~200ms) 让主持人与观众头顶气泡淡入到完全不透明后再弹辩论窗
					_pendingElectionPhase = PendingElectionStagePhase.WaitingDebateBubbles;
					_pendingElectionTicks = 12;
				}
				else
				{
					_pendingElectionPhase = PendingElectionStagePhase.WaitingFinalLog;
					_pendingElectionTicks = 2;
				}
				break;

			case PendingElectionStagePhase.WaitingDebateBubbles:
				PhonePeek.DismissActive();
				OpenElectionDebateMenuV101();
				_pendingElectionPhase = PendingElectionStagePhase.WaitingFinalLog;
				_pendingElectionTicks = 2;
				break;

			case PendingElectionStagePhase.WaitingFinalLog:
				PhonePeek.DismissActive();
				Notices.Clear();
				Game1.hudMessages?.Clear();
				PendingElectionStageRequest done = _pendingElectionStage;
				ResetPendingElectionStageV101();
				_log.Info($"AISV_V101_STAGE=PASS mode={done.Mode} tile={done.TileX},{done.TileY} stage={_election?.Stage.IsStageActive == true} debate={_election?.IsDebateStageActive == true} lamps={_election?.IsPavedLampsActive == true}");
				break;
		}
	}

	private void OnWarpedElectionV101(GameLocation? newLocation)
	{
		_election?.OnWarped(newLocation);
		SyncMayorSpeedBuffV101();

		if (_pendingElectionStage != null && _pendingElectionNeedsWarp && newLocation != null
			&& string.Equals(newLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			_pendingElectionNeedsWarp = false;
			if (Game1.player != null)
			{
				Game1.player.setTileLocation(new Vector2(_pendingElectionStage.TileX, _pendingElectionStage.TileY));
				Game1.player.FacingDirection = _pendingElectionStage.Facing;
				Game1.player.Halt();
			}
			_pendingElectionPhase = PendingElectionStagePhase.WaitingViewportSnap;
			_pendingElectionTicks = 2;
		}

		if (_pendingOpenDebateAfterWarp)
		{
			if (newLocation != null && string.Equals(newLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
			{
				_pendingOpenDebateArrived = true;
				_pendingOpenDebateSettleTicks = 2;
				if (Game1.player != null)
				{
					Game1.player.setTileLocation(new Vector2(_pendingOpenDebateTargetTile.X, _pendingOpenDebateTargetTile.Y));
					Game1.player.FacingDirection = 0;
					Game1.player.Halt();
					Game1.viewportFreeze = false;
					Game1.UpdateViewPort(overrideFreeze: true, Game1.player.StandingPixel);
				}
			}
			else
			{
				ClearPendingOpenDebateAfterWarpV101();
			}
		}
	}

	private void OnRenderedStepElectionV101(RenderedStepEventArgs e)
	{
		if (e.Step != RenderSteps.World_Sorted
			|| !Context.IsWorldReady
			|| _saveData.Current == null
			|| Game1.eventUp
			|| Game1.isFestival()
			|| _election == null)
		{
			return;
		}
		_election.Stage.DrawWorld(e.SpriteBatch);
	}

	private void OnButtonPressedElectionV101(object? sender, ButtonPressedEventArgs e)
	{
		if (!Context.IsWorldReady
			|| !Context.IsPlayerFree
			|| _saveData.Current == null
			|| Game1.player == null
			|| Game1.activeClickableMenu != null
			|| Game1.eventUp
			|| Game1.isFestival()
			|| Game1.dialogueUp
			|| Game1.IsChatting
			|| Helper.Input.IsSuppressed(e.Button)
			|| !e.Button.IsActionButton()
			|| _election == null
			|| !_config.ModOn
			|| !_config.ElectionOn)
		{
			return;
		}
		GameLocation? here = Game1.currentLocation;
		if (here == null || !string.Equals(here.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		Point grabTile = new((int)e.Cursor.GrabTile.X, (int)e.Cursor.GrabTile.Y);
		Point cursorTile = new((int)e.Cursor.Tile.X, (int)e.Cursor.Tile.Y);
		bool mouseClose = Game1.lastCursorMotionWasMouse && Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 4.0f;

		if (_election.TryInteractDebateStage(here, grabTile) || (mouseClose && _election.TryInteractDebateStage(here, cursorTile)))
		{
			Helper.Input.Suppress(e.Button);
			ElectionActionResult res = _election.StartOrResumeDebate();
			if (res.Ok)
			{
				OpenElectionDebateMenuV101();
			}
			else if (!string.IsNullOrWhiteSpace(res.Message))
			{
				Game1.addHUDMessage(new HUDMessage(res.Message, HUDMessage.error_type));
			}
		}
	}

	private void OnDayEndingElectionV101()
	{
		ResetPendingElectionStageV101();
		_election?.OnDayEnding();
	}

	private void OnSavingElectionV101()
	{
		ResetPendingElectionStageV101();
		_election?.OnSaving();
	}

	private void OnReturnedToTitleElectionV101()
	{
		ResetPendingElectionStageV101();
		_lastElectionMedicalRefundDay = -1;
		_refundedMailboxCounts.Clear();
		_election?.OnReturnedToTitle();
		ElectionStageRenderer.DisposeAtlas();
	}

	private void OnMenuChangedElectionV101(IClickableMenu? oldMenu, IClickableMenu? newMenu)
	{
		if (!Context.IsWorldReady || !_config.ModOn || !_config.ElectionOn || _election == null)
		{
			return;
		}
		if (newMenu is not ShopMenu shop || string.IsNullOrWhiteSpace(shop.ShopId))
		{
			return;
		}
		if (!string.Equals(shop.ShopId, "SeedShop", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(shop.ShopId, "Joja", StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(shop.ShopId, "JojaMart", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		float discountRate = _election.GetSeedDiscountRate();
		if (discountRate <= 0f || _discountedShopMenus.TryGetValue(shop, out _))
		{
			return;
		}
		_discountedShopMenus.Add(shop, new object());

		if (shop.currency != 0 || shop.forSale == null || shop.itemPriceAndStock == null)
		{
			return;
		}

		for (int i = 0; i < shop.forSale.Count; i++)
		{
			ISalable salable = shop.forSale[i];
			if (salable is not Item item || (shop.buyBackItems != null && shop.buyBackItems.Contains(salable)))
			{
				continue;
			}
			if (item.Category is not (StardewValley.Object.SeedsCategory or StardewValley.Object.fertilizerCategory))
			{
				continue;
			}
			if (shop.itemPriceAndStock.TryGetValue(salable, out ItemStockInformation? stock)
				&& stock != null
				&& string.IsNullOrEmpty(stock.TradeItem))
			{
				int minSafePrice = Math.Max(1, Math.Max(0, item.sellToStorePrice(-1L)) * Math.Max(1, item.Stack) + 1);
				if (stock.Price > minSafePrice)
				{
					stock.Price = Math.Max(minSafePrice, (int)MathF.Round(stock.Price * (1f - discountRate)));
				}
			}
		}
	}

	private void TryRefundMorningFaintMedicalAidV101()
	{
		if (!Context.IsWorldReady || Game1.player == null || _election == null || !_config.ModOn || !_config.ElectionOn)
		{
			return;
		}
		if (Game1.player.mailbox == null || Game1.player.mailbox.Count == 0)
		{
			_refundedMailboxCounts.Clear();
			return;
		}

		Dictionary<string, (int Count, long UnitFee)> currentFaintMails = new(StringComparer.OrdinalIgnoreCase);
		foreach (string mail in Game1.player.mailbox)
		{
			if (!TryParseFaintMailFee(mail, out long unitFee))
			{
				continue;
			}
			if (currentFaintMails.TryGetValue(mail, out (int Count, long UnitFee) existing))
			{
				currentFaintMails[mail] = (existing.Count + 1, existing.UnitFee);
			}
			else
			{
				currentFaintMails[mail] = (1, unitFee);
			}
		}

		if (_refundedMailboxCounts.Count > 0)
		{
			List<string>? toRemove = null;
			List<(string Key, int Count)>? toLower = null;
			foreach (KeyValuePair<string, int> kv in _refundedMailboxCounts)
			{
				if (!currentFaintMails.TryGetValue(kv.Key, out (int Count, long UnitFee) cur) || cur.Count <= 0)
				{
					toRemove ??= new List<string>();
					toRemove.Add(kv.Key);
				}
				else if (cur.Count < kv.Value)
				{
					toLower ??= new List<(string, int)>();
					toLower.Add((kv.Key, cur.Count));
				}
			}
			if (toRemove != null)
			{
				foreach (string key in toRemove)
				{
					_refundedMailboxCounts.Remove(key);
				}
			}
			if (toLower != null)
			{
				foreach ((string key, int count) in toLower)
				{
					_refundedMailboxCounts[key] = count;
				}
			}
		}

		if (!_election.IsMedicalAidActive || currentFaintMails.Count == 0)
		{
			return;
		}

		int today = (Game1.Date?.TotalDays ?? 0) + 1;
		if (_lastElectionMedicalRefundDay == today)
		{
			return;
		}

		long billedTotal = 0;
		foreach (KeyValuePair<string, (int Count, long UnitFee)> kv in currentFaintMails)
		{
			_refundedMailboxCounts.TryGetValue(kv.Key, out int refundedCount);
			int unreadNewCount = kv.Value.Count - refundedCount;
			if (unreadNewCount <= 0)
			{
				continue;
			}
			billedTotal += kv.Value.UnitFee * unreadNewCount;
			_refundedMailboxCounts[kv.Key] = kv.Value.Count;
		}

		int clampedTotal = (int)Math.Clamp(billedTotal, 0L, 1000L);
		if (clampedTotal > 0)
		{
			_lastElectionMedicalRefundDay = today;
			_election.TryApplyMedicalAid(Game1.player, clampedTotal);
		}
	}

	private static bool TryParseFaintMailFee(string mail, out long fee)
	{
		fee = 0;
		if (string.IsNullOrWhiteSpace(mail))
		{
			return false;
		}
		if (!mail.StartsWith("passedOut", StringComparison.OrdinalIgnoreCase)
			&& !mail.Contains("PassedOut_Billed", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string[] parts = mail.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length >= 2 && int.TryParse(parts[1], out int parsedFee))
		{
			fee = Math.Max(0L, (long)parsedFee);
			return true;
		}
		if (mail.Contains("PassedOut_Billed", StringComparison.OrdinalIgnoreCase))
		{
			fee = 1000L;
			return true;
		}
		return false;
	}

	private void SyncMayorSpeedBuffV101()
	{
		if (!Context.IsWorldReady || Game1.player?.buffs == null || _election == null)
		{
			return;
		}

		bool shouldHaveBuff = _config.ModOn && _config.ElectionOn && !Game1.isFestival() && _election.IsPavedLampsActive;
		bool hasBuff = Game1.player.buffs.IsApplied(ElectionService.MayorSpeedBuffId);
		if (!shouldHaveBuff)
		{
			if (hasBuff)
			{
				Game1.player.buffs.Remove(ElectionService.MayorSpeedBuffId);
			}
			return;
		}

		if (!hasBuff)
		{
			BuffEffects effects = new();
			effects.Speed.Value = 1f;
			Buff buff = new(
				id: ElectionService.MayorSpeedBuffId,
				source: "AISV_Election",
				displaySource: Tr.Get("election.buff.source", "镇长市政"),
				duration: Buff.ENDLESS,
				iconTexture: Game1.buffsIcons,
				iconSheetIndex: Buff.speed,
				effects: effects,
				isDebuff: false,
				displayName: Tr.Get("election.buff.paved.title", "镇道整修与夜间路灯"),
				description: Tr.Get("election.buff.paved.desc", "移速 +1，夜间广场亮起暖黄路灯。"));
			Game1.player.applyBuff(buff);
		}
	}

	private void OpenOrWarpToElectionDebateV101()
	{
		if (_election == null || !Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		if (Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			ClearPendingOpenDebateAfterWarpV101();
			OpenElectionDebateMenuV101();
			return;
		}

		GameLocation? town = Game1.getLocationFromName("Town");
		Point anchor = _election.Stage.DebateAnchorTile;
		if (anchor == Point.Zero)
		{
			anchor = new Point(40, 67);
		}
		Point[] offsets =
		{
			new(0, 0), new(0, 1), new(-1, 1), new(1, 1), new(-1, 0), new(1, 0)
		};
		Point playerTile = FindPassableTownTile(town, anchor + new Point(0, 3), offsets);
		if (town != null)
		{
			foreach (Point offset in offsets)
			{
				Point candidate = anchor + new Point(0, 3) + offset;
				if (IsTownTilePassable(town, candidate) && !town.characters.Any(c => c.TilePoint == candidate))
				{
					playerTile = candidate;
					break;
				}
			}
		}

		PhonePeek.DismissActive();
		Game1.activeClickableMenu = null;
		ResetPendingElectionStageV101();
		_pendingOpenDebateAfterWarp = true;
		_pendingOpenDebateArrived = false;
		_pendingOpenDebateTargetTile = playerTile;
		_pendingOpenDebateSettleTicks = 0;
		_pendingOpenDebateTimeoutTicks = 600;
		Game1.warpFarmer("Town", playerTile.X, playerTile.Y, 0);
	}

	private void AdvancePendingOpenDebateAfterWarpV101()
	{
		if (!_pendingOpenDebateAfterWarp)
		{
			return;
		}
		if (!Context.IsWorldReady || _election == null || Game1.eventUp || Game1.isFestival())
		{
			ClearPendingOpenDebateAfterWarpV101();
			return;
		}
		if (_pendingOpenDebateTimeoutTicks > 0)
		{
			_pendingOpenDebateTimeoutTicks--;
			if (_pendingOpenDebateTimeoutTicks == 0)
			{
				ClearPendingOpenDebateAfterWarpV101();
				return;
			}
		}
		if (!_pendingOpenDebateArrived || Game1.IsFading())
		{
			return;
		}
		if (_pendingOpenDebateSettleTicks > 0)
		{
			_pendingOpenDebateSettleTicks--;
			if (_pendingOpenDebateSettleTicks > 0)
			{
				return;
			}
		}

		ClearPendingOpenDebateAfterWarpV101();
		if (Game1.currentLocation == null || !string.Equals(Game1.currentLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		_election.OnWarped(Game1.currentLocation);
		if (Game1.player != null)
		{
			Game1.player.FacingDirection = 0;
			Game1.player.Halt();
			Game1.viewportFreeze = false;
			Game1.UpdateViewPort(overrideFreeze: true, Game1.player.StandingPixel);

			Point playerTile = Game1.player.TilePoint;
			Point anchor = _election.Stage.DebateAnchorTile == Point.Zero ? new Point(40, 67) : _election.Stage.DebateAnchorTile;
			List<NPC> clones = Game1.currentLocation.characters.Where(IsElectionStageClone).ToList();
			foreach (NPC clone in clones)
			{
				if (clone.TilePoint == playerTile)
				{
					Point safe = FindFreeStageTile(Game1.currentLocation, anchor, playerTile, clones, new Point[]
					{
						new(2, 3), new(-2, 3), new(0, 4), new(1, 4), new(-1, 4), new(2, 2), new(-2, 2)
					});
					if (safe != playerTile)
					{
						clone.Position = safe.ToVector2() * 64f;
					}
				}
			}
		}
		PhonePeek.DismissActive();
		OpenElectionDebateMenuV101();
	}

	private void ClearPendingOpenDebateAfterWarpV101()
	{
		_pendingOpenDebateAfterWarp = false;
		_pendingOpenDebateArrived = false;
		_pendingOpenDebateTargetTile = Point.Zero;
		_pendingOpenDebateSettleTicks = 0;
		_pendingOpenDebateTimeoutTicks = 0;
	}

	private void OpenElectionDebateMenuV101()
	{
		if (_election == null || !Context.IsWorldReady)
		{
			return;
		}
		Game1.activeClickableMenu = new ElectionDebateMenu(_election, OpenElectionBallotMenuV101);
	}

	private void OpenElectionBallotMenuV101()
	{
		if (_election == null || !Context.IsWorldReady)
		{
			return;
		}
		Game1.activeClickableMenu = new ElectionBallotMenu(_election);
	}

	private void SelectElectionTabV101(ShellMenu menu, int tab)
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

	private void ResetPendingElectionStageV101()
	{
		_pendingElectionStage = null;
		_pendingElectionPhase = PendingElectionStagePhase.None;
		_pendingElectionNeedsWarp = false;
		_pendingElectionTicks = 0;
		ClearPendingOpenDebateAfterWarpV101();
	}

	private void SmokeV101Command()
	{
		try
		{
			// 1. 双季竞选排期与节日自动避让校验
			ElectionSchedulePlan springOff = ElectionRules.EvaluateDebateSchedule(seasonIndex: 0, dayOfMonth: 14);
			ElectionSchedulePlan summerOn = ElectionRules.EvaluateDebateSchedule(seasonIndex: 1, dayOfMonth: 14, isFestivalDay: _ => false);
			ElectionSchedulePlan winterFestDay = ElectionRules.EvaluateDebateSchedule(seasonIndex: 3, dayOfMonth: 14, isFestivalDay: d => d == 14);
			ElectionSchedulePlan winterShifted = ElectionRules.EvaluateDebateSchedule(seasonIndex: 3, dayOfMonth: 15, isFestivalDay: d => d == 14);
			bool scheduleOk = !springOff.IsDebateDay && springOff.Reason == "off_season"
				&& summerOn.IsDebateDay && summerOn.ScheduledDayOfMonth == 14 && !summerOn.ShiftedFromFestival;
			bool festivalSkipOk = !winterFestDay.IsDebateDay && winterFestDay.ShiftedFromFestival && winterFestDay.ScheduledDayOfMonth == 15
				&& winterShifted.IsDebateDay && winterShifted.ScheduledDayOfMonth == 15 && winterShifted.ShiftedFromFestival;

			// 2. 40/40/20 算票与悬念排序校验
			List<ElectionCandidate> cands = ElectionRules.BuildCandidates(new CandidateUnlockContext(
				PlayerRegistered: true,
				PierreHearts: 5,
				MartSuccess: true,
				RobinHearts: 5,
				FarmBuildingsCount: 3,
				JojaPath: false,
				MartRevenue: 12000,
				MorrisHearts: 0,
				PlayerName: "Farmer"));
			ElectionCandidate playerCand = cands.First(c => c.IsPlayer);
			playerCand.PlatformVector = new CivicVector(0.9f, 0.2f, 0.2f, 0.4f);
			BallotVoteEntry voteCheck = ElectionRules.ComputeVoterScore("Harvey", playerCand, affinityHearts: 10f, llmStanceScore: 10, reputation01: 1f, rumorDelta: 0f, brokenPromiseCount: 0);
			List<VoterBallotInput> voters = new()
			{
				new("Harvey", new Dictionary<string, float> { ["Player"] = 9f, ["Lewis"] = 5f }, new Dictionary<string, int> { ["Player"] = 6, ["Lewis"] = 2 }, new Dictionary<string, float> { ["Player"] = 0.9f, ["Lewis"] = 0.6f }),
				new("Robin", new Dictionary<string, float> { ["Player"] = 9f, ["Lewis"] = 5f }, new Dictionary<string, int> { ["Player"] = 6, ["Lewis"] = 2 }, new Dictionary<string, float> { ["Player"] = 0.9f, ["Lewis"] = 0.6f }),
				new("Pam", new Dictionary<string, float> { ["Player"] = 8f, ["Lewis"] = 5f }, new Dictionary<string, int> { ["Player"] = 5, ["Lewis"] = 2 }, new Dictionary<string, float> { ["Player"] = 0.85f, ["Lewis"] = 0.6f }),
				new("Pierre", new Dictionary<string, float> { ["Player"] = 2f, ["Pierre"] = 9f }, new Dictionary<string, int> { ["Player"] = 0, ["Pierre"] = 6 }, new Dictionary<string, float> { ["Player"] = 0.5f, ["Pierre"] = 0.8f })
			};
			ElectionTallyResult tally = ElectionRules.TallyElection(cands, voters);
			bool voteOk = Math.Abs(voteCheck.FriendshipPart - 40f) < 0.01f
				&& voteCheck.InterestPart > 0f && voteCheck.InterestPart <= 40f
				&& Math.Abs(voteCheck.ReputationPart - 20f) < 0.01f
				&& tally.WinnerId == "Player"
				&& tally.UsedSuspenseLastThree
				&& tally.OrderedVotes.Count == 4;

			// 3. 三选一镇政 Buff 校验
			ElectionPersistedBook smokeBook = new();
			IReadOnlyList<TownBuffSpec> buffChoices = ElectionRules.GetTownBuffChoices();
			bool buffApplied = ElectionRules.ApplyBuffSelection(smokeBook, TownBuffKind.PavedLampsSpeed, currentTotalDay: 42);
			bool buffsOk = buffChoices.Count == 3
				&& buffApplied
				&& smokeBook.ActiveBuff == TownBuffKind.PavedLampsSpeed
				&& smokeBook.Phase == ElectionPhase.InOffice;

			// 4. 6 项深度市政议会法案校验
			ElectionRules.EnsurePolicyCatalog(smokeBook);
			bool enacted = ElectionRules.TryEnactPolicy(smokeBook, CouncilPolicyKind.PavedRoadsLamps, 100_000, 42, out int remGold, out string reason);
			bool policiesOk = ElectionRules.CouncilPolicyCatalog.Count == 6
				&& smokeBook.Policies.Count == 6
				&& enacted
				&& reason == "enacted"
				&& remGold == 50_000;

			// 5. 失信违约触发抗议校验
			bool firstStrike = ElectionRules.RecordBrokenPromise(smokeBook, new[] { "Pam", "Linus" });
			bool secondStrike = ElectionRules.RecordBrokenPromise(smokeBook, new[] { "Shane" });
			bool protestOk = !firstStrike
				&& secondStrike
				&& smokeBook.ProtestActive
				&& smokeBook.BrokenPromiseCount >= ElectionRules.BrokenPromiseProtestThreshold
				&& smokeBook.ProtestingNpcs.Count >= 2;

			// 6. ShellLayout 入口校验
			ShellEntrySpec? spec = ShellLayout.EntryOf("election");
			bool shellOk = spec != null
				&& spec.Folder == ShellFolder.TownLife
				&& spec.Kind == ShellEntryKind.App
				&& spec.RouteArg == "election";

			// 7. Hearth cottage 皮肤校验
			string prevSkin = Hearth.PushSkin("cottage");
			bool hearthOk;
			try
			{
				hearthOk = Hearth.CurrentSkin == "cottage" && Hearth.Wood != default && Hearth.Amber != default;
			}
			finally
			{
				Hearth.UseSkin(prevSkin);
			}

			if (scheduleOk && festivalSkipOk && voteOk && buffsOk && policiesOk && protestOk && shellOk && hearthOk)
			{
				_log.Info("AISV_V101_SMOKE=PASS schedule=True festivalSkip=True vote40_40_20=True buffs3=True policies6=True protest=True shell=election hearth=cottage");
			}
			else
			{
				_log.Error($"AISV_V101_SMOKE=FAIL schedule={scheduleOk} festivalSkip={festivalSkipOk} vote40_40_20={voteOk} buffs3={buffsOk} policies6={policiesOk} protest={protestOk} shell={shellOk} hearth={hearthOk}");
			}
		}
		catch (Exception ex)
		{
			_log.Error($"AISV_V101_SMOKE=FAIL ({ex.Message})");
		}
	}

	private void SeedV101Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("仅房主可执行 aisv_v101_seed。");
			return;
		}

		_config.ModOn = true;
		_config.ElectionOn = true;
		_config.ElectionDeepCouncilOn = true;
		_config.ElectionWorldPropsOn = true;

		if (Game1.player.Money < 250_000)
		{
			Game1.player.Money = 250_000;
		}

		_election.RegisterPlayer();
		if (_election.Book is not ElectionPersistedBook book)
		{
			_log.Error("AISV_V101_SEED=FAIL reason=no_election_book");
			return;
		}

		EnsureDemoCandidatesAndHistory(book);
		book.LastTally = BuildDemoBallotTally(book);
		ApplyDemoSupportEstimates(book, book.LastTally);
		book.ActiveBuff = TownBuffKind.None;
		SyncMayorSpeedBuffV101();
		_saveData.Current.MarkDirty(ElectionPersistedBook.Path);
		_electionNet?.BroadcastStateSnapshot();

		int unlockedCount = book.Candidates.Count(c => c.Unlocked);
		_log.Info($"AISV_V101_SEED=PASS candidates={unlockedCount} policies={book.Policies.Count} money={Game1.player.Money}");
	}

	private void StageV101Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("仅房主可执行 aisv_v101_stage。");
			return;
		}

		string mode = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "debate";
		if (mode is not ("debate" or "lamps" or "protest"))
		{
			_log.Error($"AISV_V101_STAGE=FAIL mode={mode} reason=invalid_mode (用法: aisv_v101_stage <debate|lamps|protest> [stageonly])");
			return;
		}

		bool stageOnly = args.Length > 1 && string.Equals(args[1].Trim(), "stageonly", StringComparison.OrdinalIgnoreCase);

		_config.ModOn = true;
		_config.ElectionOn = true;
		_config.ElectionWorldPropsOn = true;
		if (Game1.player.Money < 250_000)
		{
			Game1.player.Money = 250_000;
		}

		PhonePeek.DismissActive();
		Notices.Clear();
		HeadBubbles.Clear();
		Game1.hudMessages?.Clear();
		Game1.activeClickableMenu = null;
		ResetPendingElectionStageV101();

		if (_election.Book is ElectionPersistedBook book)
		{
			EnsureDemoCandidatesAndHistory(book);
		}

		GameLocation? town = Game1.getLocationFromName("Town");
		Point playerTile;
		int facing = 0;

		if (mode == "debate")
		{
			if (Game1.timeOfDay >= 2500)
			{
				Game1.timeOfDay = 1700;
			}
			ElectionActionResult res = _election.StartDebate(forceRestart: true);
			if (!res.Ok)
			{
				_log.Error($"AISV_V101_STAGE=FAIL mode=debate reason={res.Message}");
				return;
			}
			Point anchor = _election.Stage.DebateAnchorTile;
			if (anchor == Point.Zero)
			{
				anchor = new Point(40, 67);
			}
			playerTile = FindPassableTownTile(town, anchor + new Point(0, 3), new Point[]
			{
				new(0, 0), new(0, 1), new(-1, 1), new(1, 1), new(-1, 0), new(1, 0)
			});
			facing = 0;
		}
		else if (mode == "lamps")
		{
			_election.ForceCleanupAll();
			if (_election.Book is ElectionPersistedBook lampBook)
			{
				int today = (Game1.Date?.TotalDays ?? 0) + 1;
				lampBook.Phase = ElectionPhase.InOffice;
				lampBook.ActiveBuff = TownBuffKind.PavedLampsSpeed;
				lampBook.MayorTermEndDay = today + ElectionRules.DefaultTermDays;
				if (_config.ElectionDeepCouncilOn || lampBook.Mode == ElectionMode.DeepCouncil)
				{
					ElectionRules.EnsurePolicyCatalog(lampBook);
					CouncilPolicyState? lampPolicy = lampBook.Policies.FirstOrDefault(p => p.Kind == CouncilPolicyKind.PavedRoadsLamps);
					if (lampPolicy != null)
					{
						lampPolicy.IsEnacted = true;
						lampPolicy.PromisesKept = true;
						lampPolicy.LastEnactedDay = today;
					}
				}
				_saveData.Current.MarkDirty(ElectionPersistedBook.Path);
			}
			Game1.timeOfDay = 2030;
			_election.OnTimeChanged(Game1.timeOfDay);
			SyncMayorSpeedBuffV101();
			playerTile = FindPassableTownTile(town, new Point(34, 63), new Point[]
			{
				new(0, 0), new(1, 0), new(-1, 0), new(0, 1), new(0, -1)
			});
			facing = 2;
		}
		else
		{
			_election.ForceCleanupAll();
			if (Game1.timeOfDay < 1000 || Game1.timeOfDay >= 2000)
			{
				Game1.timeOfDay = 1300;
			}
			if (_election.Book is ElectionPersistedBook protestBook)
			{
				if (protestBook.Phase == ElectionPhase.Debating)
				{
					protestBook.Phase = ElectionPhase.InOffice;
				}
				protestBook.BrokenPromiseCount = Math.Max(protestBook.BrokenPromiseCount, ElectionRules.BrokenPromiseProtestThreshold - 1);
				_election.RecordBrokenPromise(new[] { "Pam", "Linus", "Shane" });
			}
			playerTile = FindPassableTownTile(town, new Point(46, 75), new Point[]
			{
				new(0, 0), new(-1, 0), new(1, 0), new(0, 1), new(0, -1)
			});
			facing = 0;
		}

		PhonePeek.DismissActive();
		Notices.Clear();
		Game1.hudMessages?.Clear();

		_pendingElectionStage = new PendingElectionStageRequest(mode, mode == "debate" && !stageOnly, playerTile.X, playerTile.Y, facing);
		if (Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			_pendingElectionNeedsWarp = false;
			Game1.player.setTileLocation(new Vector2(playerTile.X, playerTile.Y));
			Game1.player.FacingDirection = facing;
			Game1.player.Halt();
			_pendingElectionPhase = PendingElectionStagePhase.WaitingViewportSnap;
			_pendingElectionTicks = 2;
		}
		else
		{
			_pendingElectionNeedsWarp = true;
			_pendingElectionPhase = PendingElectionStagePhase.WaitingWarpAndFade;
			_pendingElectionTicks = 0;
			Game1.warpFarmer("Town", playerTile.X, playerTile.Y, facing);
		}
	}

	private void ExecutePendingElectionStageScene()
	{
		if (_pendingElectionStage == null || Game1.currentLocation == null || Game1.player == null)
		{
			return;
		}

		PhonePeek.DismissActive();
		Notices.Clear();
		HeadBubbles.Clear();
		Game1.hudMessages?.Clear();

		string mode = _pendingElectionStage.Mode;
		if (mode == "debate")
		{
			List<NPC> clones = Game1.currentLocation.characters
				.Where(IsElectionStageClone)
				.ToList();

			Point playerTile = Game1.player.TilePoint;
			Point anchor = _election.Stage.DebateAnchorTile == Point.Zero ? new Point(40, 67) : _election.Stage.DebateAnchorTile;
			foreach (NPC clone in clones)
			{
				if (clone.TilePoint == playerTile)
				{
					Point safe = FindFreeStageTile(Game1.currentLocation, anchor, playerTile, clones, new Point[]
					{
						new(2, 3), new(-2, 3), new(0, 4), new(1, 4), new(-1, 4), new(2, 2), new(-2, 2)
					});
					if (safe != playerTile)
					{
						clone.Position = safe.ToVector2() * 64f;
					}
				}
			}

			int cheered = 0;
			foreach (NPC clone in clones)
			{
				if (clone.Name.EndsWith("_Lewis", StringComparison.OrdinalIgnoreCase))
				{
					NpcSpeech.Say(clone, Tr.Get("election.stage.moderatorDemo", "请发表你的镇长竞选施政演说！"), 3600);
					continue;
				}
				if (clone.Name.EndsWith("_Pierre", StringComparison.OrdinalIgnoreCase)
					|| clone.Name.EndsWith("_Robin", StringComparison.OrdinalIgnoreCase)
					|| clone.Name.EndsWith("_Morris", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (cheered < 3)
				{
					clone.doEmote(20);
					NpcSpeech.Say(clone, cheered == 0
						? Tr.Get("election.audience.approve", "说得好！我投你一票！")
						: Tr.Get("election.stage.cheerDemo", "这个主意真不错！"), 3400);
					_election.Stage.TriggerApprovalBurst(clone.Position + new Vector2(32f, 32f));
					cheered++;
				}
			}
		}
		else if (mode == "lamps")
		{
			Game1.timeOfDay = 2030;
			Game1.currentLocation.switchOutNightTiles();
			_election.OnTimeChanged(Game1.timeOfDay);
			SyncMayorSpeedBuffV101();
			_election.Stage.Update(0.016f);
		}
		else if (mode == "protest")
		{
			List<NPC> protesters = Game1.currentLocation.characters
				.Where(IsElectionStageClone)
				.ToList();
			for (int i = 0; i < protesters.Count; i++)
			{
				NPC p = protesters[i];
				p.doEmote(12);
				NpcSpeech.Say(p, i % 2 == 0
					? Tr.Get("election.protest.chant", "镇长不能只画饼不兑现！")
					: Tr.Get("election.protest.chant2", "承诺的市政拨款何时到位？"), 3600);
				_election.Stage.TriggerBooBurst(p.Position + new Vector2(32f, 32f));
			}
			_election.Stage.Update(0.016f);
		}
	}

	private void BallotV101Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		_config.ModOn = true;
		_config.ElectionOn = true;

		if (_election.Book is ElectionPersistedBook book)
		{
			EnsureDemoCandidatesAndHistory(book);
			if (!HasMultiCandidateBallotDemo(book.LastTally))
			{
				book.LastTally = BuildDemoBallotTally(book);
			}
			ApplyDemoSupportEstimates(book, book.LastTally);
			if (string.Equals(book.LastTally?.WinnerId, "Player", StringComparison.OrdinalIgnoreCase))
			{
				book.CurrentMayorId = "Player";
				book.Phase = ElectionPhase.BuffSelection;
				book.ActiveBuff = TownBuffKind.None;
				SyncMayorSpeedBuffV101();
			}
			_saveData.Current.MarkDirty(ElectionPersistedBook.Path);
			_electionNet?.BroadcastStateSnapshot();
		}

		bool reveal = args.Any(a => string.Equals(a.Trim(), "reveal", StringComparison.OrdinalIgnoreCase));

		PhonePeek.DismissActive();
		Notices.Clear();
		HeadBubbles.Clear();
		Game1.hudMessages?.Clear();

		ElectionBallotMenu menu = reveal
			? new ElectionBallotMenu(_election)
			: new ElectionBallotMenu(
				() => _election.GetBallotState() with { RevealedCount = 0, IsTallyFinished = false },
				_election.PickWinnerBuff);
		if (reveal)
		{
			menu.receiveKeyPress(Keys.Space);
		}
		Game1.activeClickableMenu = menu;
		_log.Info($"AISV_V101_BALLOT=PASS reveal={reveal}");
	}

	private void AppV101Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		int tab = args.Length > 0 && int.TryParse(args[0], out int parsed) ? Math.Clamp(parsed, 0, 2) : 0;
		PhonePeek.DismissActive();
		Notices.Clear();
		HeadBubbles.Clear();
		Game1.hudMessages?.Clear();
		ShellMenu menu = new ShellMenu(_shell, ShellMenu.Tab.Apps, null, null, ShellMenu.Device.Phone);
		Game1.activeClickableMenu = menu;
		menu.OpenApp("election");
		SelectElectionTabV101(menu, tab);
		_log.Info($"AISV_V101_APP=PASS tab={tab}");
	}

	private void EnsureDemoCandidatesAndHistory(ElectionPersistedBook book)
	{
		if (string.IsNullOrWhiteSpace(book.CurrentMayorId))
		{
			book.CurrentMayorId = "Lewis";
		}
		ElectionRules.EnsurePolicyCatalog(book);

		List<ElectionCandidate> defaults = ElectionRules.BuildCandidates(new CandidateUnlockContext(
			PlayerRegistered: true,
			PierreHearts: 5,
			MartSuccess: true,
			RobinHearts: 5,
			FarmBuildingsCount: 3,
			JojaPath: false,
			MartRevenue: 12000,
			MorrisHearts: 0,
			PlayerName: Game1.player?.Name ?? "Farmer"));

		if (book.Candidates.Count == 0)
		{
			book.Candidates = defaults;
		}
		else
		{
			foreach (ElectionCandidate def in defaults)
			{
				ElectionCandidate? existing = book.Candidates.FirstOrDefault(c => string.Equals(c.Id, def.Id, StringComparison.OrdinalIgnoreCase));
				if (existing == null)
				{
					book.Candidates.Add(def);
				}
				else if (def.Id is "Lewis" or "Player" or "Pierre" or "Robin" or "Morris")
				{
					existing.Unlocked = true;
					if (def.IsPlayer && !string.IsNullOrWhiteSpace(def.DisplayName))
					{
						existing.DisplayName = def.DisplayName;
					}
					if (string.IsNullOrWhiteSpace(existing.PlatformSummary))
					{
						existing.PlatformSummary = def.PlatformSummary;
					}
					existing.PlatformVector ??= def.PlatformVector;
				}
			}
		}

		if (book.DebateHistory.Count == 0)
		{
			book.DebateHistory.Add(new DebateTurnRecord
			{
				TurnIndex = 1,
				SpeakerId = "Player",
				PitchText = "优先翻修小镇石板路并加装夜间暖黄路灯，让大伙走夜路更稳当。",
				FocusAxis = CivicAxis.Infra,
				ClampedStanceScore = 6,
				InferredVector = new CivicVector(0.2f, 0.9f, 0.25f, 0.35f),
				ModeratorReaction = "刘易斯点头记录，台下木匠罗宾与乔治纷纷表示赞同。",
				RivalRebuttal = "皮埃尔提醒大家也要顾及杂货店商贸税负与集市人流。"
			});
		}

		if (!HasMultiCandidateBallotDemo(book.LastTally))
		{
			book.LastTally = BuildDemoBallotTally(book);
		}
		ApplyDemoSupportEstimates(book, book.LastTally);
	}

	private static bool HasMultiCandidateBallotDemo(ElectionTallyResult? tally)
	{
		if (tally == null || tally.OrderedVotes.Count < 20)
		{
			return false;
		}
		int nonZeroCandidates = 0;
		foreach (KeyValuePair<string, int> kv in tally.CountsByCandidate)
		{
			if (kv.Value > 0)
			{
				nonZeroCandidates++;
			}
		}
		return nonZeroCandidates >= 5;
	}

	private static void ApplyDemoSupportEstimates(ElectionPersistedBook book, ElectionTallyResult? tally)
	{
		if (tally == null || tally.OrderedVotes.Count == 0)
		{
			return;
		}
		int totalVotes = Math.Max(1, tally.OrderedVotes.Count);
		foreach (ElectionCandidate cand in book.Candidates)
		{
			int votes = tally.CountsByCandidate.GetValueOrDefault(cand.Id);
			cand.SupportEstimate = MathF.Round((votes * 100f) / totalVotes, 1);
		}
	}

	private static ElectionTallyResult BuildDemoBallotTally(ElectionPersistedBook book)
	{
		(string Npc, string Fav)[] ballots =
		{
			("Abigail", "Player"),
			("Emily", "Player"),
			("Leah", "Player"),
			("Haley", "Player"),
			("Penny", "Player"),
			("Linus", "Player"),
			("Willy", "Player"),
			("Elliott", "Player"),
			("Sam", "Player"),
			("Lewis", "Lewis"),
			("Marnie", "Lewis"),
			("George", "Lewis"),
			("Evelyn", "Lewis"),
			("Jas", "Lewis"),
			("Vincent", "Lewis"),
			("Harvey", "Lewis"),
			("Pierre", "Pierre"),
			("Caroline", "Pierre"),
			("Gus", "Pierre"),
			("Clint", "Pierre"),
			("Alex", "Pierre"),
			("Robin", "Robin"),
			("Demetrius", "Robin"),
			("Maru", "Robin"),
			("Sebastian", "Robin"),
			("Morris", "Morris"),
			("Shane", "Morris"),
			("Pam", "Morris")
		};

		string[] candidateIds = { "Player", "Lewis", "Pierre", "Robin", "Morris" };
		List<VoterBallotInput> voters = new(ballots.Length);
		for (int i = 0; i < ballots.Length; i++)
		{
			(string npc, string fav) = ballots[i];
			Dictionary<string, float> affinity = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, int> stance = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, float> rep = new(StringComparer.OrdinalIgnoreCase);

			foreach (string cid in candidateIds)
			{
				bool isFav = string.Equals(cid, fav, StringComparison.OrdinalIgnoreCase);
				affinity[cid] = isFav ? 9.0f : 3.2f;
				stance[cid] = isFav ? 7 : 0;
				rep[cid] = isFav ? 0.88f : 0.52f;
			}

			voters.Add(new VoterBallotInput(npc, affinity, stance, rep));
		}

		return ElectionRules.TallyElection(book.Candidates, voters);
	}

	private static Point FindFreeStageTile(GameLocation? loc, Point anchor, Point playerTile, List<NPC> clones, Point[] offsets)
	{
		if (loc == null)
		{
			return playerTile;
		}
		foreach (Point offset in offsets)
		{
			Point p = anchor + offset;
			if (p != playerTile && !clones.Any(c => c.TilePoint == p) && IsTownTilePassable(loc, p))
			{
				return p;
			}
		}
		return playerTile;
	}

	private static bool IsElectionStageClone(NPC? npc)
	{
		if (npc == null)
		{
			return false;
		}
		if (npc.modData.TryGetValue(ElectionService.StageOwnerModDataKey, out string? owner)
			&& owner == ElectionService.ElectionOwnerKey)
		{
			return true;
		}
		return npc.modData.TryGetValue(NpcBusy.StandInKey, out string? standIn)
			&& standIn == "1"
			&& npc.Name.StartsWith("aisv_election_", StringComparison.OrdinalIgnoreCase);
	}

	private static Point FindPassableTownTile(GameLocation? loc, Point anchor, Point[] offsets)
	{
		if (loc == null)
		{
			return anchor;
		}
		foreach (Point offset in offsets)
		{
			Point p = anchor + offset;
			if (IsTownTilePassable(loc, p))
			{
				return p;
			}
		}
		return anchor;
	}

	private static bool IsTownTilePassable(GameLocation loc, Point p)
	{
		Vector2 v = new(p.X, p.Y);
		return loc.isTileOnMap(v)
			&& loc.hasTileAt(p.X, p.Y, "Back")
			&& loc.isTilePassable(v)
			&& !loc.isWaterTile(p.X, p.Y)
			&& !loc.hasTileAt(p.X, p.Y, "Buildings")
			&& !loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects);
	}
}
