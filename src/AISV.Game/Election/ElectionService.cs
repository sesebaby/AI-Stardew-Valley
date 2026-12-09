using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Election;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.World;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Objects;

namespace AISV.Game.Election;

/// <summary>
/// 鹈鹕镇镇长竞选与市政议会总调度服务（Module 05）：
/// 1) 双季竞选排期（夏 14 / 冬 14，节日自动避让）与 5 位候选人动态解锁；
/// 2) 镇广场辩论舞台搭建（安全避让婚礼/地标/犬舍/店门）、NpcBusyPriority.CourtElection(100) 抢占租约与 01:40 硬清场；
/// 3) 3 轮辩论 AI 裁判与离线确定性兜底、黑板 40/40/20 算票与 3 选 1 镇政 Buff；
/// 4) 深度市政议会 6 项法案、换季维护扣款与失信触发星落餐吧抗议；
/// 5) 实现 IElectionUiBridge 为手机/电脑应用与黑板开票弹窗提供统一快照与操作接口。
/// </summary>
public sealed partial class ElectionService : IElectionUiBridge
{
	public const string ElectionOwnerKey = "election";
	public const string StageOwnerModDataKey = "AIStardewValley.Core/ElectionStageOwner";
	public const string MayorSpeedBuffId = "AISV_Mayor_PavedRoads";
	private const int CurfewForceEndTime = 2540; // 01:40 强制全清

	private sealed class StageActor
	{
		public string NpcName = "";
		public NPC Real = null!;
		public NPC Clone = null!;
		public GameLocation Venue = null!;
		public Vector2 WorldPos;
		public bool IsCandidate;
		public bool IsProtester;
	}

	private static readonly ElectionPersistedBook EmptyBook = new();

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly NpcDirectory _npcs;
	private readonly LedgerService _ledger;
	private readonly SocialSystem _social;
	private readonly Relationships _relationships;
	private readonly ILog _log;
	private readonly Random _random = new();

	private readonly List<StageActor> _stageClones = new(12);
	private readonly List<Vector2> _protesterPosBuffer = new(ElectionStageRenderer.MaxProtesters);
	private readonly Dictionary<string, bool> _preemptedNpcs = new(StringComparer.OrdinalIgnoreCase);

	private ElectionSchedulePlan _todayPlan = new(false, -1, false, false, "uninitialized");
	private bool _debateStageActive;
	private bool _protestActorsSeated;
	private bool _remindedToday;
	private bool _stageAutoOpenedToday;
	private Point _debateAnchorTile;
	private int _lastSyncedProtesterDay = -1;

	private int _debateRound = 1;
	private int _playerApproval = 50;
	private int _opponentApproval = 50;
	private string _opponentId = "Lewis";
	private string _opponentLine = "";
	private string _moderatorNote = "";
	private string _moodTicker = "";
	private bool _debateAwaitingAi;

	public ElectionService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		NpcDirectory npcs,
		LedgerService ledger,
		SocialSystem social,
		Relationships relationships,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
		_ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_relationships = relationships ?? throw new ArgumentNullException(nameof(relationships));
		_log = log ?? new NullLog();
		Stage = new ElectionStageRenderer(config);
	}

	public ElectionStageRenderer Stage { get; }

	public ElectionNetService? Net { get; set; }

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	public Func<int>? MartRevenueProvider { get; set; }

	public Func<bool>? MartSuccessProvider { get; set; }

	public Action<string>? NewsHeadlineSink { get; set; }

	public ElectionPersistedBook? Book => _store()?.Get(ElectionPersistedBook.Path, ElectionPersistedBook.Doc);

	public bool IsDebateStageActive => _debateStageActive;

	/// <summary>判断在镇广场点击的位置是否命中辩论演讲台或台上主持/候选人（用于世界内交互打开/恢复辩论剧场）。</summary>
	public bool TryInteractDebateStage(GameLocation? location, Point tile)
	{
		if (!Context.IsWorldReady
			|| location == null
			|| !string.Equals(location.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return false;
		}
		ElectionPersistedBook book = EffectiveBook();
		if (!_debateStageActive && book.Phase != ElectionPhase.Debating)
		{
			return false;
		}

		Point anchor = _debateAnchorTile != Point.Zero ? _debateAnchorTile : Stage.DebateAnchorTile;
		if (anchor != Point.Zero
			&& Math.Abs(tile.X - anchor.X) <= 2
			&& tile.Y >= anchor.Y - 1
			&& tile.Y <= anchor.Y + 2)
		{
			return true;
		}

		for (int i = 0; i < _stageClones.Count; i++)
		{
			StageActor actor = _stageClones[i];
			if (!actor.IsCandidate)
			{
				continue;
			}
			Point cTile = actor.Clone.TilePoint;
			if (Math.Abs(tile.X - cTile.X) <= 1 && Math.Abs(tile.Y - cTile.Y) <= 1)
			{
				return true;
			}
		}

		return false;
	}

	private static int Today => (Game1.Date?.TotalDays ?? 0) + 1;

	private static int CurrentAbsoluteSeasonIndex()
	{
		int seasonInYear = Utility.getSeasonNumber(Game1.currentSeason ?? "spring");
		return Math.Max(0, Game1.year - 1) * 4 + Math.Clamp(seasonInYear, 0, 3);
	}

	private void Dirty() => _store()?.MarkDirty(ElectionPersistedBook.Path);

	private string Display(string npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		if (string.Equals(npcName, "Player", StringComparison.OrdinalIgnoreCase))
		{
			return Game1.player?.Name ?? "Farmer";
		}
		return _npcs.Names.Display(npcName);
	}

	private ElectionPersistedBook EffectiveBook()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState?.Book is ElectionPersistedBook remoteBook)
		{
			return remoteBook;
		}
		return Book ?? EmptyBook;
	}

	// ---------------- 生命周期 ----------------

	public void OnSaveLoaded()
	{
		ForceCleanupAll();
		_remindedToday = false;
		_stageAutoOpenedToday = false;
		_lastSyncedProtesterDay = -1;

		if (Context.IsMainPlayer && Book is ElectionPersistedBook book)
		{
			EnsureBookInitialized(book);
			RefreshCandidates(book);
		}
		EvaluateTodaySchedule();
		SyncMayorSpeedBuff();
		SyncWorldStageVisuals();
	}

	public void OnDayStarted()
	{
		ForceCleanupAll();
		_remindedToday = false;
		_stageAutoOpenedToday = false;
		_lastSyncedProtesterDay = -1;

		if (Context.IsMainPlayer && Book is ElectionPersistedBook book)
		{
			EnsureBookInitialized(book);
			ProcessSeasonRolloverIfNeeded(book);
			RefreshCandidates(book);
			EvaluateTodaySchedule();

			if (!_remindedToday && _config().ModOn && _config().ElectionOn && _todayPlan.IsDebateDay && !Utility.isFestivalDay())
			{
				_remindedToday = true;
				Notices.Queue(Tr.Get(
					"election.notice.debateToday",
					"今天是鹈鹕镇镇长辩论日！下午 16:00 起可在镇广场参加演讲，或随时在手机「镇长竞选」应用开场。"));
			}
			Net?.BroadcastStateSnapshot();
		}
		else
		{
			EvaluateTodaySchedule();
		}

		SyncMayorSpeedBuff();
		SyncWorldStageVisuals();
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (newTime >= CurfewForceEndTime)
		{
			ForceCleanupAll();
			return;
		}

		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn || Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			if (_debateStageActive || _protestActorsSeated)
			{
				ReleaseAllStageActors();
				_debateStageActive = false;
				_protestActorsSeated = false;
			}
			SyncMayorSpeedBuff();
			SyncWorldStageVisuals();
			return;
		}

		SyncMayorSpeedBuff();

		if (!Context.IsMainPlayer)
		{
			SyncWorldStageVisuals();
			return;
		}

		ElectionPersistedBook? book = Book;
		if (book == null)
		{
			return;
		}

		if (!_todayPlan.IsDebateDay && !book.VotedThisSeason)
		{
			EvaluateTodaySchedule();
		}

		if (_todayPlan.IsDebateDay && !book.VotedThisSeason && !_stageAutoOpenedToday && newTime >= 1600 && newTime < 2200)
		{
			_stageAutoOpenedToday = true;
			StartDebate();
		}
		else if (_debateStageActive && newTime >= 2230 && book.Phase != ElectionPhase.BuffSelection)
		{
			ConcludeDebateStageOnly();
		}

		// 非辩论时段且白天 10:00..21:00，若抗议激活则在星落餐吧前安排抗议村民
		if (book.ProtestActive && !_debateStageActive)
		{
			if (newTime >= 1000 && newTime < 2100 && !_protestActorsSeated && _lastSyncedProtesterDay != Today)
			{
				SeatProtestActors(book);
			}
			else if (newTime >= 2100 && _protestActorsSeated)
			{
				ReleaseAllStageActors();
				_protestActorsSeated = false;
			}
		}

		SyncWorldStageVisuals();
	}

	public void OnUpdateTicked(float dtSeconds)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		ModConfig cfg = _config();
		if (Game1.timeOfDay >= CurfewForceEndTime || Game1.isFestival() || Game1.eventUp || !cfg.ModOn || !cfg.ElectionOn)
		{
			if (_debateStageActive || _protestActorsSeated || Stage.IsStageActive)
			{
				ForceCleanupAll();
			}
			if (Game1.ticks % 60 == 0)
			{
				SyncMayorSpeedBuff();
			}
			return;
		}

		if (Game1.ticks % 60 == 0)
		{
			SyncMayorSpeedBuff();
		}

		if (_protestActorsSeated)
		{
			RefreshProtesterPositionsBuffer();
			Stage.SetProtesterWorldPositions(_protesterPosBuffer);
		}
		else
		{
			Stage.SetProtesterWorldPositions(null);
		}

		Stage.Update(dtSeconds);
	}

	public void OnWarped(GameLocation? newLocation)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		string locName = newLocation?.Name ?? "";
		if (!string.Equals(locName, "Town", StringComparison.OrdinalIgnoreCase))
		{
			Stage.ClearSceneVisualsOnly();
		}
		else
		{
			SyncWorldStageVisuals();
		}
	}

	public void OnDayEnding()
	{
		bool resetDebating = false;
		if (Context.IsMainPlayer && Book is ElectionPersistedBook book && book.Phase == ElectionPhase.Debating)
		{
			book.Phase = ElectionPhase.Idle;
			Dirty();
			resetDebating = true;
		}
		ForceCleanupAll();
		if (resetDebating)
		{
			Net?.BroadcastStateSnapshot();
		}
		Net?.OnDayEnding();
	}

	public void OnSaving()
	{
		ForceCleanupAll();
	}

	public void OnReturnedToTitle()
	{
		if (Game1.player?.buffs is { } buffs && buffs.IsApplied(MayorSpeedBuffId))
		{
			buffs.Remove(MayorSpeedBuffId);
		}
		ForceCleanupAll();
		ElectionStageRenderer.DisposeAtlas();
		Net?.OnReturnedToTitle();
	}

	public void OnPeerDisconnected(long peerId)
	{
		Net?.OnPeerDisconnected(peerId);
	}

	public void ForceCleanupAll()
	{
		_debateStageActive = false;
		_protestActorsSeated = false;
		_debateAwaitingAi = false;
		_aiRequestSeq++;
		_debateAnchorTile = Point.Zero;
		_protesterPosBuffer.Clear();
		ReleaseAllStageActors();
		Stage.ClearAll();
	}

	// ---------------- 排期与候选人 ----------------

	public void EvaluateTodaySchedule()
	{
		if (!Context.IsWorldReady)
		{
			_todayPlan = new ElectionSchedulePlan(false, -1, false, false, "not_ready");
			return;
		}
		ElectionPersistedBook book = EffectiveBook();
		int seasonIdx = CurrentAbsoluteSeasonIndex();
		bool isTodayFestival = Utility.isFestivalDay();
		_todayPlan = ElectionRules.EvaluateDebateSchedule(
			seasonIndex: seasonIdx,
			dayOfMonth: Game1.dayOfMonth,
			isFestivalDay: day => Utility.isFestivalDay(day, Game1.season) || (day == Game1.dayOfMonth && isTodayFestival),
			votedThisSeason: book.VotedThisSeason,
			mode: book.Mode);
	}

	private void EnsureBookInitialized(ElectionPersistedBook book)
	{
		bool changed = false;
		if (string.IsNullOrWhiteSpace(book.CurrentMayorId))
		{
			book.CurrentMayorId = "Lewis";
			changed = true;
		}
		if (book.SeasonIndex <= 0 && CurrentAbsoluteSeasonIndex() > 0)
		{
			book.SeasonIndex = CurrentAbsoluteSeasonIndex();
			changed = true;
		}
		ElectionMode desiredMode = _config().ElectionDeepCouncilOn ? ElectionMode.DeepCouncil : ElectionMode.LightDebate;
		if (book.Mode != desiredMode)
		{
			book.Mode = desiredMode;
			changed = true;
		}
		int beforeCount = book.Policies.Count;
		ElectionRules.EnsurePolicyCatalog(book);
		if (book.Policies.Count != beforeCount)
		{
			changed = true;
		}
		if (changed)
		{
			Dirty();
		}
	}

	private void RefreshCandidates(ElectionPersistedBook book, bool forcePlayerRegistered = false)
	{
		bool wasRegistered = forcePlayerRegistered || book.Candidates.Any(c => c.IsPlayer && c.Unlocked);
		int pierreHearts = _relationships.EffectiveHearts("Pierre");
		int robinHearts = _relationships.EffectiveHearts("Robin");
		int morrisHearts = _relationships.EffectiveHearts("Morris");
		int farmBuildings = Game1.getFarm()?.buildings?.Count ?? 0;
		bool joja = Game1.MasterPlayer?.mailReceived.Contains("JojaMember") ?? false;
		int martRev = MartRevenueProvider?.Invoke() ?? 0;
		bool martOk = MartSuccessProvider?.Invoke() ?? martRev >= 5000;

		CandidateUnlockContext ctx = new(
			PlayerRegistered: wasRegistered,
			PierreHearts: pierreHearts,
			MartSuccess: martOk,
			RobinHearts: robinHearts,
			FarmBuildingsCount: farmBuildings,
			JojaPath: joja,
			MartRevenue: martRev,
			MorrisHearts: morrisHearts,
			PlayerName: Game1.player?.Name ?? "Farmer");

		List<ElectionCandidate> rebuilt = ElectionRules.BuildCandidates(ctx);
		foreach (ElectionCandidate next in rebuilt)
		{
			ElectionCandidate? prev = book.Candidates.FirstOrDefault(c => string.Equals(c.Id, next.Id, StringComparison.OrdinalIgnoreCase));
			if (prev != null)
			{
				next.StanceScoreSum = prev.StanceScoreSum;
				next.SupportEstimate = prev.SupportEstimate;
				if (prev.IsPlayer && prev.Unlocked)
				{
					next.Unlocked = true;
				}
				if (prev.Promises != null && prev.Promises.Count > 0)
				{
					next.Promises = new List<string>(prev.Promises);
				}
			}
		}
		book.Candidates = rebuilt;
		Dirty();
	}

	// ---------------- 舞台锚点与 NpcBusy 舞台替身调度 ----------------

	private static Point FindSafeDebateAnchor(GameLocation? town)
	{
		Point[] preferred =
		{
			new(32, 62), new(33, 62), new(31, 62), new(32, 61),
			new(32, 63), new(33, 61), new(31, 61), new(33, 63), new(34, 62)
		};
		if (town == null)
		{
			return preferred[0];
		}

		for (int i = 0; i < preferred.Length; i++)
		{
			Point p = preferred[i];
			if (p.X < 39 && !IsDebateFootprintReservedInTown(p) && IsAreaClear(town, p))
			{
				return p;
			}
		}

		for (int r = 1; r <= 5; r++)
		{
			for (int dy = -r; dy <= r; dy++)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
					{
						continue;
					}
					Point p = new(32 + dx, 62 + dy);
					if (p.X < 39 && !IsDebateFootprintReservedInTown(p) && IsAreaClear(town, p))
					{
						return p;
					}
				}
			}
		}

		return preferred[0];
	}

	private static bool IsDebateFootprintReservedInTown(Point anchor)
	{
		for (int dy = -1; dy <= 3; dy++)
		{
			for (int dx = -2; dx <= 2; dx++)
			{
				if (IsReservedTownTile(new Point(anchor.X + dx, anchor.Y + dy)))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static bool IsReservedTownTile(Point p)
	{
		// 公开石板广场核心区 (29..37, 60..65) 明确允许作为辩论舞台（位于 Y >= 66 粉砖圆环/婚礼道具区上方，保证左右铜提灯均落在开阔石板广场上）
		if (p.X >= 29 && p.X <= 37 && p.Y >= 60 && p.Y <= 65)
		{
			return false;
		}
		// 婚礼区 (24..32, 59..69)
		if (p.X >= 24 && p.X <= 32 && p.Y >= 59 && p.Y <= 69)
		{
			return true;
		}
		// 星落餐吧建筑、屋顶与南侧入口区 (X >= 40 && Y >= 62)
		if (p.X >= 40 && p.Y >= 62)
		{
			return true;
		}
		// 罗宾凉亭地标 (37, 66) 与皮埃尔门 (43, 58)
		if ((p.X == 37 && p.Y == 66) || (p.X == 43 && p.Y == 58))
		{
			return true;
		}
		// 亚历克斯狗舍 (53..57, 64..68)
		if (p.X >= 53 && p.X <= 57 && p.Y >= 64 && p.Y <= 68)
		{
			return true;
		}
		// 其余心愿地标专属列 (37 仅 Y>=66, 43/48/50) 及具体地标坐标
		if ((p.X == 37 && p.Y >= 66 && p.Y <= 73) || ((p.X == 43 || p.X == 48 || p.X == 50) && p.Y >= 62 && p.Y <= 73))
		{
			return true;
		}
		if ((p.X == 48 && p.Y == 63) || (p.X == 50 && p.Y == 70) || (p.X == 43 && p.Y == 72))
		{
			return true;
		}
		// 餐吧门 (45,71)、镇广场拍卖备用区 (47..52, 65..69)、河边长椅 (68..69,58)
		if ((p.X == 45 && p.Y == 71) || (p.X == 52 && p.Y == 68) || ((p.X == 68 || p.X == 69) && p.Y == 58))
		{
			return true;
		}
		return p.X >= 47 && p.X <= 51 && p.Y >= 65 && p.Y <= 69;
	}

	private static bool IsAreaClear(GameLocation loc, Point anchor)
	{
		for (int dy = -1; dy <= 3; dy++)
		{
			for (int dx = -2; dx <= 2; dx++)
			{
				if (!IsTileClear(loc, new Point(anchor.X + dx, anchor.Y + dy)))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static bool IsTileClear(GameLocation loc, Point p)
	{
		Vector2 v = new(p.X, p.Y);
		if (!loc.isTileOnMap(v) || !loc.hasTileAt(p.X, p.Y, "Back") || !loc.isTilePassable(v))
		{
			return false;
		}
		if (loc.isWaterTile(p.X, p.Y)
			|| loc.hasTileAt(p.X, p.Y, "Buildings")
			|| loc.hasTileAt(p.X, p.Y, "Front")
			|| loc.hasTileAt(p.X, p.Y, "AlwaysFront"))
		{
			return false;
		}
		if (loc.doors.ContainsKey(p) || loc.doors.ContainsKey(new Point(p.X, p.Y - 1)))
		{
			return false;
		}
		if (loc.objects.ContainsKey(v) || loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects))
		{
			return false;
		}
		Rectangle tileRect = new(p.X * 64, p.Y * 64, 64, 64);
		foreach (Furniture? furniture in loc.furniture)
		{
			if (furniture != null && furniture.boundingBox.Value.Intersects(tileRect))
			{
				return false;
			}
		}
		return true;
	}

	private void SeatDebateStageActors(ElectionPersistedBook book)
	{
		ReleaseAllStageActors();
		_protestActorsSeated = false;
		_preemptedNpcs.Clear();

		GameLocation? town = Game1.getLocationFromName("Town");
		if (town == null)
		{
			return;
		}
		Point anchor = FindSafeDebateAnchor(town);
		_debateAnchorTile = anchor;

		// 1. 讲台候选人与主持人：Lewis 站讲台，解锁的 Pierre / Robin / Morris 分列左右两侧
		Point[] stageSlots = { new(0, 0), new(-1, 0), new(1, 0), new(-2, 0) };
		int stageSlotIdx = 0;
		List<string> stageNames = new() { "Lewis" };
		foreach (ElectionCandidate cand in book.Candidates)
		{
			if (!cand.IsPlayer && cand.Unlocked && !stageNames.Contains(cand.Id, StringComparer.OrdinalIgnoreCase))
			{
				stageNames.Add(cand.Id);
			}
		}
		for (int i = 0; i < stageNames.Count && stageSlotIdx < stageSlots.Length; i++)
		{
			if (TryHoldStageNpc(stageNames[i], allowNonVillager: true, out NPC? real) && real != null)
			{
				Point tile = anchor + stageSlots[stageSlotIdx++];
				NPC clone = CreateStageClone(real, town, tile, 2);
				real.IsInvisible = true;
				_stageClones.Add(new StageActor
				{
					NpcName = real.Name,
					Real = real,
					Clone = clone,
					Venue = town,
					WorldPos = clone.Position + new Vector2(32f, 32f),
					IsCandidate = true
				});
			}
		}

		// 2. 5-6 名镇民观众站在讲台前方（Y+2 / Y+3），避开左右 ±204f 提灯，动态混入启用成年自创/模组村民
		string[] spectatorPool = { "Harvey", "Gus", "Pam", "Linus", "Emily", "Penny", "Clint", "Marnie", "Haley", "George" };
		List<string> spectators = BuildDynamicCrowdPool(spectatorPool, shuffleBase: true);
		Point[] seatOffsets = { new(-1, 2), new(0, 2), new(1, 2), new(-1, 3), new(0, 3), new(1, 3) };
		int audienceCount = 0;
		foreach (string specName in spectators)
		{
			if (audienceCount >= 6)
			{
				break;
			}
			if (_stageClones.Any(a => string.Equals(a.NpcName, specName, StringComparison.OrdinalIgnoreCase)))
			{
				continue;
			}
			if (!TryHoldStageNpc(specName, allowNonVillager: false, out NPC? real) || real == null)
			{
				continue;
			}
			Point tile = anchor + seatOffsets[audienceCount++];
			NPC clone = CreateStageClone(real, town, tile, 0);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				Real = real,
				Clone = clone,
				Venue = town,
				WorldPos = clone.Position + new Vector2(32f, 32f),
				IsCandidate = false
			});
		}
	}

	private bool IsEligibleAdultVillager(NPC? n)
		=> n != null
		&& n.IsVillager
		&& n.CanSocialize
		&& !n.IsInvisible
		&& !NpcBusy.IsStandIn(n)
		&& _npcs.IsEnabled(n)
		&& !ChildSafety.IsChild(n.Name, n.Age);

	private static bool IsManagedCustomNpc(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		if (npcName.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return Game1.characterData != null
			&& Game1.characterData.TryGetValue(npcName, out var data)
			&& data?.CustomFields != null
			&& data.CustomFields.TryGetValue(PersonaResolver.OwnPrefix + "Managed", out string? v)
			&& string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
	}

	private List<string> BuildDynamicCrowdPool(IEnumerable<string> preferredBase, bool shuffleBase)
	{
		List<string> baseNames = new();
		HashSet<string> baseSet = new(StringComparer.OrdinalIgnoreCase);
		foreach (string cand in preferredBase)
		{
			if (string.IsNullOrWhiteSpace(cand) || !baseSet.Add(cand))
			{
				continue;
			}
			NPC? n = Game1.getCharacterFromName(cand);
			if (IsEligibleAdultVillager(n))
			{
				baseNames.Add(n!.Name);
			}
		}
		if (shuffleBase)
		{
			baseNames = baseNames.OrderBy(_ => _random.Next()).ToList();
		}

		List<string> custom = new();
		List<string> other = new();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (!IsEligibleAdultVillager(n) || baseSet.Contains(n.Name))
			{
				continue;
			}
			if (IsManagedCustomNpc(n.Name))
			{
				custom.Add(n.Name);
			}
			else
			{
				other.Add(n.Name);
			}
		}
		List<string> extras = custom.OrderBy(_ => _random.Next())
			.Concat(other.OrderBy(_ => _random.Next()))
			.ToList();

		List<string> merged = new(baseNames.Count + extras.Count);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		int max = Math.Max(baseNames.Count, extras.Count);
		for (int i = 0; i < max; i++)
		{
			if (i < baseNames.Count && seen.Add(baseNames[i]))
			{
				merged.Add(baseNames[i]);
			}
			if (i < extras.Count && seen.Add(extras[i]))
			{
				merged.Add(extras[i]);
			}
		}
		return merged;
	}

	private void SeatProtestActors(ElectionPersistedBook book)
	{
		ModConfig cfg = _config();
		if (!Context.IsMainPlayer
			|| !cfg.ModOn
			|| !cfg.ElectionOn
			|| _debateStageActive
			|| !book.ProtestActive
			|| Utility.isFestivalDay()
			|| Game1.isFestival()
			|| Game1.eventUp
			|| Game1.timeOfDay >= 2100)
		{
			return;
		}
		GameLocation? town = Game1.getLocationFromName("Town");
		if (town == null)
		{
			return;
		}

		ReleaseAllStageActors();
		_protestActorsSeated = false;

		// 星落餐吧南侧开阔土路横向舒展站位（间隔 3 格，第 4 位兜底 (44,75)），保证人物、标语牌与气泡互不遮挡
		Point[] protestTiles = { new(43, 73), new(46, 73), new(49, 73), new(44, 75) };
		IEnumerable<string> baseProtesters = book.ProtestingNpcs != null && book.ProtestingNpcs.Count > 0
			? book.ProtestingNpcs
			: new[] { "Pam", "Linus", "Shane" };
		List<string> protesters = BuildDynamicCrowdPool(baseProtesters, shuffleBase: false);

		int placed = 0;
		for (int i = 0; i < protesters.Count && placed < protestTiles.Length; i++)
		{
			if (!TryHoldStageNpc(protesters[i], allowNonVillager: false, out NPC? real) || real == null)
			{
				continue;
			}
			Point tile = protestTiles[placed++];
			NPC clone = CreateStageClone(real, town, tile, 2);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				Real = real,
				Clone = clone,
				Venue = town,
				WorldPos = clone.Position + new Vector2(32f, 32f),
				IsProtester = true
			});
			NpcSpeech.Say(clone, Tr.Get("election.protest.chant", "镇长不能只画饼不兑现！"), 3200);
			clone.doEmote(12);
		}

		_protestActorsSeated = placed > 0;
		_lastSyncedProtesterDay = Today;
		RefreshProtesterPositionsBuffer();
		Stage.SetProtesterWorldPositions(_protesterPosBuffer);
	}

	private void RefreshProtesterPositionsBuffer()
	{
		_protesterPosBuffer.Clear();
		for (int i = 0; i < _stageClones.Count && _protesterPosBuffer.Count < ElectionStageRenderer.MaxProtesters; i++)
		{
			if (_stageClones[i].IsProtester)
			{
				_protesterPosBuffer.Add(_stageClones[i].WorldPos);
			}
		}
	}

	private bool TryHoldStageNpc(string npcName, bool allowNonVillager, out NPC? real)
	{
		real = Game1.getCharacterFromName(npcName);
		if (real == null || NpcBusy.IsStandIn(real))
		{
			real = null;
			return false;
		}
		if (!allowNonVillager && (!real.IsVillager || ChildSafety.IsChild(real.Name, real.Age)))
		{
			real = null;
			return false;
		}
		string heldName = real.Name;
		if (real.IsInvisible && !NpcBusy.IsHeld(heldName, ElectionOwnerKey))
		{
			real = null;
			return false;
		}
		if (!NpcBusy.TryHold(heldName, ElectionOwnerKey, NpcBusyPriority.CourtElection, () => OnNpcPreempted(heldName)))
		{
			real = null;
			return false;
		}
		return true;
	}

	private static NPC CreateStageClone(NPC real, GameLocation venue, Point tile, int facing)
	{
		AnimatedSprite sprite = new AnimatedSprite(real.Sprite.textureName.Value, 0, real.Sprite.SpriteWidth, real.Sprite.SpriteHeight);
		NPC clone = new NPC(
			sprite,
			tile.ToVector2() * 64f,
			venue.Name,
			facing,
			$"aisv_election_{real.Name}",
			real is Child ? NpcBusy.BlankPortrait : real.Portrait,
			eventActor: true);
		clone.displayName = real.displayName;
		clone.AllowDynamicAppearance = false;
		clone.Age = real.Age;
		clone.Breather = real.Breather;
		clone.HideShadow = false;
		clone.modData[NpcBusy.StandInKey] = "1";
		clone.modData[StageOwnerModDataKey] = ElectionOwnerKey;
		clone.modData["AIStardewValley.Core/Real"] = real.Name;
		venue.characters.Add(clone);
		clone.currentLocation = venue;
		return clone;
	}

	private void OnNpcPreempted(string npcName)
	{
		_preemptedNpcs[npcName] = true;
		for (int i = _stageClones.Count - 1; i >= 0; i--)
		{
			StageActor actor = _stageClones[i];
			if (!string.Equals(actor.NpcName, npcName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
			_stageClones.RemoveAt(i);
		}
	}

	private void ReleaseAllStageActors()
	{
		for (int i = 0; i < _stageClones.Count; i++)
		{
			StageActor actor = _stageClones[i];
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
		}
		_stageClones.Clear();
		NpcBusy.ReleaseAll(ElectionOwnerKey);
	}
}
