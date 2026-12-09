using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Group;
using AISV.Core.Net;
using AISV.Core.Social.Diary;
using AISV.Core.Store;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Store;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace AISV.Mod;

/// <summary>v0.9.2（Module 15）多农夫联机协作、BusyTalk 防冲突气泡、状态提案仲裁与同步健康灯接线。</summary>
public sealed partial class ModEntry
{
	private StateProposalService _stateProposals = null!;

	private MartNetService _martNet = null!;

	private void InitModule15V092(IModHelper helper)
	{
		_stateProposals = new StateProposalService(_net, _social, () => _config, _log);
		_stateProposals.AttachNet(_net);

		_martNet = new MartNetService(_net, _mart, () => _config, _log, () => _config.MultiplayerParityOn);
		_net.PeerDisconnected += _martNet.OnPeerDisconnected;

		_offers.AttachNet(_net, () => _config.MultiplayerParityOn);
		_messenger.AttachNet(_net, () => _config.MultiplayerParityOn);
		_kidGrowth.AttachNet(_net);
		_runaway.AttachNet(_net);
		_residents.AttachNet(_net);
		_groups.AttachNet(_net);

		_social.Net = _net;
		_conversations.StateProposals = _stateProposals;
		_conversations.IsRemoteLinked = () => _net.Linked;
		HeadBubbles.ShowMultiplayerBusyBubble = () => _config.MultiplayerBusyBubbleOn;

		WireModule15ShellContext();

		helper.ConsoleCommands.Add(
			"aisv_v092_smoke",
			"运行 v0.9.2（Module 15）联机仲裁、货架锁、收银租约、BusyTalk、农夫配色与同步健康灯确定性冒烟自检。\n用法：aisv_v092_smoke",
			(_, _) => SmokeV092Command());

		helper.ConsoleCommands.Add(
			"aisv_v092_seed",
			"向当前存档注入 v0.9.2 多农夫居民群消息与 3 位农夫联名日记演示数据。\n用法：aisv_v092_seed",
			(_, _) => SeedV092Command());

		helper.ConsoleCommands.Add(
			"aisv_v092_busy",
			"在玩家附近放置村民并挂载远端农夫 BusyTalk 占用标记，用于预览防冲突头顶气泡。\n用法：aisv_v092_busy [npc|clear] [farmerName]",
			(_, args) => BusyV092Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v092_sync",
			"切换 v0.9.2 联机同步健康灯 QA 模拟状态。\n用法：aisv_v092_sync [green|amber|gray|clear]",
			(_, args) => SyncV092Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v092_open",
			"打开 v0.9.2 联机相关界面（居民群 / 联名日记 / 联机设置 / 手机 / 主窗口）。\n用法：aisv_v092_open [residents|diary|settings|phone|window]",
			(_, args) => OpenV092Command(args));

		_log.Debug("已挂载 v0.9.2（Module 15）联机协作与多农夫体验增强模块。");
	}

	private void OnSaveLoadedModule15()
	{
		ClearAllBusyTalkTagsModule15();
		if (_net != null)
		{
			_net.DemoHealthOverride = null;
		}
		_martNet?.Reset();
	}

	private void OnDayStartedModule15()
	{
		_stateProposals?.ResetDaily(Game1.Date?.TotalDays ?? -1);
	}

	private void OnDayEndingModule15()
	{
		_stateProposals?.OnDayEnding();
		_martNet?.OnDayEnding();
	}

	private void OnReturnedToTitleModule15()
	{
		_stateProposals?.OnReturnedToTitle();
		_martNet?.OnReturnedToTitle();
		ClearAllBusyTalkTagsModule15();
		if (_net != null)
		{
			_net.DemoHealthOverride = null;
		}
	}

	private void OnUpdateTickedModule15()
	{
		_martNet?.OnUpdateTicked();
	}

	private static void ClearAllBusyTalkTagsModule15()
	{
		if (Game1.locations == null)
		{
			return;
		}
		foreach (GameLocation loc in Game1.locations)
		{
			if (loc?.characters == null)
			{
				continue;
			}
			foreach (NPC npc in loc.characters)
			{
				npc?.modData.Remove(BusyTalkTag.ModDataKey);
			}
		}
	}

	private void SmokeV092Command()
	{
		try
		{
			HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
			Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

			DialogueStateProposal p1 = new DialogueStateProposal
			{
				ProposalId = "smoke-1",
				FarmerId = 1001L,
				FarmerName = "SmokeFarmer",
				NpcName = "Sam",
				Day = 42,
				MoodDelta = 25,
				PersonalityDelta = 0.50f,
				Summary = "Smoke test chat"
			};
			StateProposalAck ack1 = StateProposalRules.Arbitrate(p1, seen, counts);
			if (!ack1.Accepted || ack1.AppliedMoodDelta != StateProposalRules.MaxMoodDelta || Math.Abs(ack1.AppliedPersonalityDelta - StateProposalRules.MaxPersonalityDelta) > 0.0001f)
			{
				_log.Error($"AISV_V092_SMOKE=FAIL (StateProposalRules clamp: {ack1})");
				return;
			}

			StateProposalAck dup = StateProposalRules.Arbitrate(p1, seen, counts);
			if (dup.Accepted || dup.Reason != "duplicate")
			{
				_log.Error($"AISV_V092_SMOKE=FAIL (StateProposalRules duplicate: {dup})");
				return;
			}

			for (int i = 2; i <= StateProposalRules.MaxDailyProposalsPerPair; i++)
			{
				StateProposalAck next = StateProposalRules.Arbitrate(new DialogueStateProposal
				{
					ProposalId = $"smoke-{i}",
					FarmerId = 1001L,
					NpcName = "Sam",
					Day = 42
				}, seen, counts);
				if (!next.Accepted)
				{
					_log.Error($"AISV_V092_SMOKE=FAIL (StateProposalRules cap early at {i}: {next})");
					return;
				}
			}
			StateProposalAck over = StateProposalRules.Arbitrate(new DialogueStateProposal
			{
				ProposalId = "smoke-over",
				FarmerId = 1001L,
				NpcName = "Sam",
				Day = 42
			}, seen, counts);
			if (over.Accepted || over.Reason != "daily_cap")
			{
				_log.Error($"AISV_V092_SMOKE=FAIL (StateProposalRules daily_cap: {over})");
				return;
			}

			MartSlotLockBook slotBook = new MartSlotLockBook();
			if (!slotBook.TryAcquire("shelf-a", 0, 101L, "FarmerA", 100, out string ownerA) || ownerA != "FarmerA")
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartSlotLockBook acquire)");
				return;
			}
			if (slotBook.TryAcquire("shelf-a", 0, 202L, "FarmerB", 120, out string ownerB) || ownerB != "FarmerA")
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartSlotLockBook conflict)");
				return;
			}
			if (!slotBook.Release("shelf-a", 0, 101L) || !slotBook.TryAcquire("shelf-a", 0, 202L, "FarmerB", 130, out _))
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartSlotLockBook release/reacquire)");
				return;
			}
			if (slotBook.SweepExpired(130 + MartSlotLockBook.DefaultTtlTicks + 1) < 1)
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartSlotLockBook sweep)");
				return;
			}

			MartCashierLease cashier = new MartCashierLease();
			if (!cashier.TryClaim("visit-1", 101L, "FarmerA", 100, out _))
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartCashierLease claim)");
				return;
			}
			if (cashier.TryClaim("visit-1", 202L, "FarmerB", 120, out string holder) || holder != "FarmerA")
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartCashierLease conflict)");
				return;
			}
			if (cashier.TrySettle("visit-1", 202L, out string rOther) || rOther != "claimed_by_other")
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartCashierLease settle non-owner)");
				return;
			}
			if (!cashier.TrySettle("visit-1", 101L, out _) || cashier.TrySettle("visit-1", 101L, out string rDup) || rDup != "already_settled")
			{
				_log.Error("AISV_V092_SMOKE=FAIL (MartCashierLease idempotent settle)");
				return;
			}

			string encodedBusy = BusyTalkTag.Encode(99887766L, "旅人|阿星\n");
			if (!BusyTalkTag.TryDecode(encodedBusy, out long busyId, out string busyName) || busyId != 99887766L || string.IsNullOrEmpty(busyName))
			{
				_log.Error("AISV_V092_SMOKE=FAIL (BusyTalkTag roundtrip)");
				return;
			}

			int colorA = FarmerColorRules.ColorSlot(1001L, "旅人阿星");
			int colorB = FarmerColorRules.ColorSlot(1001L, "旅人阿星");
			if (colorA < 0 || colorA >= FarmerColorRules.SlotCount || colorA != colorB)
			{
				_log.Error("AISV_V092_SMOKE=FAIL (FarmerColorRules)");
				return;
			}

			if (_net == null)
			{
				_log.Error("AISV_V092_SMOKE=FAIL (NetSync uninitialized)");
				return;
			}
			SyncHealthLevel? prevOverride = _net.DemoHealthOverride;
			try
			{
				SyncHealthLevel[] levels = { SyncHealthLevel.Gray, SyncHealthLevel.Amber, SyncHealthLevel.Green };
				foreach (SyncHealthLevel level in levels)
				{
					_net.DemoHealthOverride = level;
					SyncHealthSnapshot snap = _net.GetSyncHealth();
					if (snap.Level != level || string.IsNullOrWhiteSpace(snap.Label) || string.IsNullOrWhiteSpace(snap.Detail))
					{
						_log.Error($"AISV_V092_SMOKE=FAIL (SyncHealth {level})");
						return;
					}
				}
			}
			finally
			{
				_net.DemoHealthOverride = prevOverride;
			}

			_log.Info("AISV_V092_SMOKE=PASS");
		}
		catch (Exception ex)
		{
			_log.Error($"AISV_V092_SMOKE=FAIL ({ex.Message})");
		}
	}

	private void SeedV092Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		DocumentStore store = _saveData.Current;
		GameDate today = GameState.Today;
		long localId = Game1.player.UniqueMultiplayerID;
		string localName = string.IsNullOrWhiteSpace(Game1.player.Name) ? "农夫" : Game1.player.Name;
		long remote1Id = localId == 1001L ? 3001L : 1001L;
		long remote2Id = localId == 2002L ? 3002L : 2002L;
		const string remote1Name = "旅人阿星";
		const string remote2Name = "山谷小琳";

		ResidentsState group = store.Get(ResidentsGroup.Path, ResidentsGroup.Doc);
		bool hasRemoteDemo = group.Messages.Any(m => m.IsPlayer && (m.FarmerId == remote1Id || m.FarmerId == remote2Id));
		if (!hasRemoteDemo)
		{
			ResidentsMessage[] demoMessages =
			{
				new ResidentsMessage
				{
					Speaker = localName,
					FarmerId = localId,
					IsPlayer = true,
					Text = "大家早安！今天农场新摘了一批草莓，欢迎来小超市逛逛。",
					Emotion = "happy",
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Time = 820
				},
				new ResidentsMessage
				{
					Speaker = "Haley",
					FarmerId = 0,
					IsPlayer = false,
					Text = "刚摘的草莓拍照一定超好看！待会儿我顺路去挑几颗。",
					Emotion = "happy",
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Time = 840
				},
				new ResidentsMessage
				{
					Speaker = remote1Name,
					FarmerId = remote1Id,
					IsPlayer = true,
					Text = "我刚从矿洞出来，今天在 40 层挖了满满一背包铁矿石！",
					Emotion = "excited",
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Time = 910
				},
				new ResidentsMessage
				{
					Speaker = "Sam",
					FarmerId = 0,
					IsPlayer = false,
					Text = "阿星效率太高了吧！晚上要不要一起去餐吧听音乐？",
					Emotion = "happy",
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Time = 930
				},
				new ResidentsMessage
				{
					Speaker = remote2Name,
					FarmerId = remote2Id,
					IsPlayer = true,
					Text = "好呀！我已经先把小超市货架上的果酱补齐了。",
					Emotion = "grateful",
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Time = 950
				}
			};
			foreach (ResidentsMessage msg in demoMessages)
			{
				ResidentsGroup.Append(group, msg);
			}
			store.MarkDirty(ResidentsGroup.Path);
			_residents?.Touch();
		}

		DiaryEntry? diary = _social.Diary.Find(today);
		if (diary == null)
		{
			_social.Diary.Add("今天大家分工照料农场与小超市，旅人阿星下矿满载而归，山谷小琳把货架摆得整整齐齐，晚上在居民群里聊得格外热闹。", today);
			diary = _social.Diary.Find(today);
		}
		if (diary != null)
		{
			_social.Diary.SetDetails(today, string.IsNullOrWhiteSpace(diary.Sky) ? "Sun" : diary.Sky, string.IsNullOrWhiteSpace(diary.Spirit) ? "happy" : diary.Spirit);
			int slot0 = FarmerColorRules.ColorSlot(localId, localName);
			int slot1 = FarmerColorRules.ColorSlot(remote1Id, remote1Name);
			if (slot1 == slot0)
			{
				slot1 = (slot0 + 1) % FarmerColorRules.SlotCount;
			}
			int slot2 = FarmerColorRules.ColorSlot(remote2Id, remote2Name);
			while (slot2 == slot0 || slot2 == slot1)
			{
				slot2 = (slot2 + 1) % FarmerColorRules.SlotCount;
			}
			diary.CoSigners = new List<DiaryCoSigner>
			{
				new DiaryCoSigner(localId, localName, slot0),
				new DiaryCoSigner(remote1Id, remote1Name, slot1),
				new DiaryCoSigner(remote2Id, remote2Name, slot2)
			};
			store.MarkDirty(PlayerDiary.Path);
		}

		_log.Info("AISV_V092_SEED=PASS");
	}

	private void BusyV092Command(string[] args)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (args.Length > 0 && args[0].Trim().Equals("clear", StringComparison.OrdinalIgnoreCase))
		{
			ClearAllBusyTalkTagsModule15();
			_log.Info("AISV_V092_BUSY=PASS");
			return;
		}

		string npcName = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim() : "Sam";
		string farmerName = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? string.Join(" ", args.Skip(1)).Trim() : "旅人阿星";

		NPC? npc = Game1.getCharacterFromName(npcName, mustBeVillager: false)
			?? GameState.FindNpc(npcName)
			?? (args.Length == 0 ? Game1.getCharacterFromName("Haley", mustBeVillager: false) : null)
			?? Game1.currentLocation.characters.FirstOrDefault(c => c != null && c.IsVillager);
		if (npc == null)
		{
			_log.Warn($"AISV_V092_BUSY=FAIL (未找到村民 {npcName})");
			return;
		}

		GameLocation here = Game1.currentLocation;
		Point playerTile = Game1.player.TilePoint;
		bool needWarp = npc.currentLocation != here || Vector2.Distance(npc.Tile, Game1.player.Tile) > 5f;
		if (needWarp)
		{
			Point spot = FindNearbyOpenTileModule15(here, playerTile);
			Game1.warpCharacter(npc, here, new Vector2(spot.X, spot.Y));
		}
		npc.IsInvisible = false;
		npc.Halt();
		npc.faceGeneralDirection(Game1.player.getStandingPosition(), 0, opposite: false, useTileCalculations: false);
		long fakeId = Game1.player?.UniqueMultiplayerID == 99887766L ? 88776655L : 99887766L;
		npc.modData[BusyTalkTag.ModDataKey] = BusyTalkTag.Encode(fakeId, farmerName);

		_log.Info($"AISV_V092_BUSY=PASS ({npc.Name} -> {farmerName})");
	}

	private static Point FindNearbyOpenTileModule15(GameLocation location, Point center)
	{
		Point[] offsets =
		{
			new Point(2, 0), new Point(-2, 0), new Point(0, 2), new Point(0, -2),
			new Point(1, 1), new Point(-1, 1), new Point(1, -1), new Point(-1, -1),
			new Point(3, 0), new Point(-3, 0)
		};
		for (int i = 0; i < offsets.Length; i++)
		{
			Point candidate = new Point(center.X + offsets[i].X, center.Y + offsets[i].Y);
			if (location.isTileOnMap(candidate) && location.isTilePassable(new xTile.Dimensions.Location(candidate.X, candidate.Y), Game1.viewport))
			{
				return candidate;
			}
		}
		return new Point(center.X + 2, center.Y);
	}

	private void SyncV092Command(string[] args)
	{
		if (_net == null)
		{
			_log.Warn("AISV_V092_SYNC=FAIL (NetSync uninitialized)");
			return;
		}
		string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "green";
		switch (mode)
		{
			case "green":
				_net.DemoHealthOverride = SyncHealthLevel.Green;
				break;
			case "amber":
				_net.DemoHealthOverride = SyncHealthLevel.Amber;
				break;
			case "gray":
				_net.DemoHealthOverride = SyncHealthLevel.Gray;
				break;
			case "clear":
			case "reset":
			case "none":
				_net.DemoHealthOverride = null;
				break;
			default:
				_log.Info("用法：aisv_v092_sync [green|amber|gray|clear]");
				return;
		}
		SyncHealthSnapshot snap = _net.GetSyncHealth();
		_log.Info($"AISV_V092_SYNC=PASS ({snap.Level}: {snap.Label} - {snap.Detail})");
	}

	private void OpenV092Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("先进存档。");
			return;
		}
		string target = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "residents";
		ShellMenu menu;
		switch (target)
		{
			case "residents":
				menu = new ShellMenu(_shell, ShellMenu.Tab.Social, ShellMenu.SocialTab.Residents, device: ShellMenu.Device.Window);
				break;
			case "diary":
				menu = new ShellMenu(_shell, ShellMenu.Tab.Social, ShellMenu.SocialTab.Diary, device: ShellMenu.Device.Window);
				break;
			case "settings":
				menu = new ShellMenu(_shell, ShellMenu.Tab.Settings, device: ShellMenu.Device.Window);
				object? page = Helper.Reflection.GetProperty<object>(menu, "Page", required: false)?.GetValue();
				if (page != null)
				{
					TextBox? search = Helper.Reflection.GetField<TextBox>(page, "_search", required: false)?.GetValue();
					if (search != null)
					{
						search.Text = Tr.Get("config.multiplayer", "联机与多农夫");
					}
				}
				break;
			case "phone":
				menu = new ShellMenu(_shell, device: ShellMenu.Device.Phone);
				break;
			case "window":
				menu = new ShellMenu(_shell, device: ShellMenu.Device.Window);
				break;
			default:
				_log.Info("用法：aisv_v092_open [residents|diary|settings|phone|window]");
				return;
		}
		Game1.playSound("bigSelect");
		Game1.activeClickableMenu = menu;
		_log.Info($"AISV_V092_OPEN=PASS ({target})");
	}
}
