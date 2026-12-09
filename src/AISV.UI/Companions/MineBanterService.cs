using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Social.Personality;
using AISV.Core.Text;
using AISV.Core.World;
using AISV.Game.Dialogue;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Characters;
using StardewValley.Locations;
using StardewValley.Monsters;

namespace AISV.UI.Companions;

/// <summary>
/// 下矿轻量气泡吐槽总控（完全解耦于 CrewService，由 ModEntry 接线）：
/// - 进层异步预取 + 换层立即取消未完成请求，彻底杜绝跳层请求堆积与掉帧；
/// - 事件矩阵 P0（残血/中毒、怪潮，0ms 秒出）> P1（稀有掉落、大怪击杀、残血救场、战术响应、发现梯子）> P2（里程碑、双人接梗、午夜提醒）；
/// - 离矿自动汇总 1–2 条高光事件回流至八卦树与关键记忆。
/// </summary>
public sealed class MineBanterService
{
	private const int ScanIntervalTicks = 20;

	private const int SwarmThreshold = 4;

	private const float SwarmRangePx = 4.5f * 64f;

	private const double LootCdSeconds = 6.0;

	private const double RescueCdSeconds = 8.0;

	private const double TacticAckCdSeconds = 4.0;

	private const double LadderCdSeconds = 10.0;

	private const double DuoChance = 0.35;

	private const int PrefetchMaxTokens = 420;

	private const int SingleMaxTokens = 300;

	private const string HighlightOrigin = "mine_adventure";

	private readonly Func<ModConfig> _config;

	private readonly Func<IAiSender> _ai;

	private readonly Func<IReadOnlyList<NPC>> _activeFollowers;

	private readonly Func<string, string> _displayName;

	private readonly Func<string, (string Personality, string Voice)> _personaOf;

	private readonly Action<string, IReadOnlyList<string>, string> _recordExitHighlight;

	private readonly Action<string> _log;

	private readonly Func<string>? _promptLanguage;

	private readonly Func<bool>? _isAiUnavailable;

	private sealed class FloorPrefetchBatch
	{
		public int InFlight;
	}

	private readonly MineBubbleOverlay _bubbles;

	private readonly BanterPrefetchPool _prefetchPool = new BanterPrefetchPool();

	private readonly MineHighlightTracker _highlights = new MineHighlightTracker();

	private readonly List<string> _tripCompanionIds = new List<string>(4);

	private readonly HashSet<(bool IsVolcano, int Level)> _milestonesSeenToday = new HashSet<(bool, int)>();

	private readonly HashSet<int> _lateNightSeenToday = new HashSet<int>();

	private CancellationTokenSource? _floorCts;

	private FloorPrefetchBatch? _floorBatch;

	private int _dailyAiCalls;

	private int _scanTick;

	private double _clockSec;

	private double _lastEmitSec = -100.0;

	private double _lastLowHpSec = -100.0;

	private double _lastSwarmSec = -100.0;

	private double _lastLootSec = -100.0;

	private double _lastRescueSec = -100.0;

	private double _lastTacticAckSec = -100.0;

	private double _lastLadderSec = -100.0;

	private bool _inMineTrip;

	private bool _lastPrefetchVolcano;

	private int _lastPrefetchLevel = int.MinValue;

	private bool _ladderSpottedThisFloor;

	private bool _pendingFloorArrival;

	private GameLocation? _pendingFloorLoc;

	public MineBanterService(
		Func<ModConfig> config,
		Func<IAiSender> ai,
		Func<IReadOnlyList<NPC>> activeFollowers,
		Func<string, string> displayName,
		Func<string, (string Personality, string Voice)> personaOf,
		Action<string, IReadOnlyList<string>, string> recordExitHighlight,
		Action<string> log,
		Func<string>? promptLanguage = null,
		Func<bool>? isAiUnavailable = null,
		Func<Rectangle>? extraAvoidRect = null)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_ai = ai ?? throw new ArgumentNullException(nameof(ai));
		_activeFollowers = activeFollowers ?? throw new ArgumentNullException(nameof(activeFollowers));
		_displayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		_personaOf = personaOf ?? throw new ArgumentNullException(nameof(personaOf));
		_recordExitHighlight = recordExitHighlight ?? throw new ArgumentNullException(nameof(recordExitHighlight));
		_log = log ?? throw new ArgumentNullException(nameof(log));
		_promptLanguage = promptLanguage;
		_isAiUnavailable = isAiUnavailable;
		_bubbles = new MineBubbleOverlay(extraAvoidRect);
	}

	public MineBubbleOverlay Bubbles => _bubbles;

	/// <summary>可选动态亲友关系判定（默认已自动读取 Game1.characterData.FriendsAndFamily、VillageRelations 与 WorldData.ExtraClose）。</summary>
	public Func<string, string, bool>? IsRelatedPair { get; set; }

	private bool IsFeatureEnabled
	{
		get
		{
			if (!Context.IsWorldReady)
			{
				return false;
			}
			ModConfig cfg = _config();
			if (!cfg.CompanionModuleOn || !cfg.MineBanterOn)
			{
				return false;
			}
			return Context.IsMainPlayer || _activeFollowers().Count > 0;
		}
	}

	private bool CanTrackTrip
	{
		get
		{
			if (!Context.IsWorldReady)
			{
				return false;
			}
			ModConfig cfg = _config();
			return cfg.CompanionModuleOn && (Context.IsMainPlayer || _activeFollowers().Count > 0);
		}
	}

	// ---------------- 生命周期与换层 ----------------

	public void OnWarped(GameLocation? oldLoc, GameLocation? newLoc)
	{
		// 换层/离矿第一时间取消上一层所有在途预取与吐槽请求，绝不堆积。
		CancelFloorWork();
		_bubbles.Clear();
		_ladderSpottedThisFloor = false;

		bool wasMine = IsMineLocation(oldLoc);
		bool nowMine = IsMineLocation(newLoc);

		if (wasMine && !nowMine)
		{
			_pendingFloorArrival = false;
			_pendingFloorLoc = null;
			FlushExitHighlights();
			ResetTripState();
			return;
		}
		if (!nowMine || !CanTrackTrip)
		{
			_pendingFloorArrival = false;
			_pendingFloorLoc = null;
			return;
		}

		// CrewService 可能在后续 tick 才把同伴传送到新矿层：若此刻已有同伴在场则立刻处理，否则标记等待同伴落地即触发。
		IReadOnlyList<NPC> followers = _activeFollowers();
		if (followers.Count > 0)
		{
			_pendingFloorArrival = false;
			_pendingFloorLoc = null;
			HandleMineFloorArrived(newLoc!, followers);
		}
		else
		{
			_pendingFloorArrival = true;
			_pendingFloorLoc = newLoc;
		}
	}

	private void HandleMineFloorArrived(GameLocation loc, IReadOnlyList<NPC> followers)
	{
		(bool isVolcano, int level, bool isQuarry, string areaName, string placeDesc) = DescribeMine(loc);
		TrackCompanions(followers);
		if (!isQuarry && level > 0)
		{
			_highlights.RecordFloor(areaName, level, isVolcano);
		}

		if (!IsFeatureEnabled)
		{
			_inMineTrip = true;
			return;
		}

		CancellationToken ct = ResetFloorToken();

		bool hasPrefetchedBefore = _lastPrefetchLevel != int.MinValue;
		bool shouldPrefetch = !_inMineTrip
			|| !hasPrefetchedBefore
			|| isVolcano != _lastPrefetchVolcano
			|| (!isQuarry && Math.Abs(level - _lastPrefetchLevel) >= MineBanterRules.MinPrefetchFloorStep)
			|| (AreAllFollowerBucketsEmpty(followers) && !HasPrefetchInFlight());
		_inMineTrip = true;
		if (shouldPrefetch)
		{
			TriggerFloorPrefetch(followers, isVolcano, level, placeDesc, ct);
		}

		if (!isQuarry && MineBanterRules.IsMilestoneFloor(isVolcano, level) && !_milestonesSeenToday.Contains((isVolcano, level)))
		{
			TriggerMilestoneBanter(followers, isVolcano, level, placeDesc, ct);
		}
	}

	public void OnUpdateTicked()
	{
		float dt = (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
		_bubbles.Update(dt);

		if (!CanTrackTrip || Game1.paused || (!Context.IsMultiplayer && Game1.activeClickableMenu != null) || Game1.eventUp)
		{
			return;
		}
		_clockSec += Math.Clamp(dt, 0f, 0.1f);

		// 若刚换层时同伴尚未传送落地，每 tick 零分配检测，一落地立刻触发进层预取与里程碑吐槽。
		if (_pendingFloorArrival)
		{
			GameLocation? curLoc = Game1.currentLocation;
			if (!ReferenceEquals(curLoc, _pendingFloorLoc) || !IsMineLocation(curLoc))
			{
				_pendingFloorArrival = false;
				_pendingFloorLoc = null;
			}
			else
			{
				IReadOnlyList<NPC> arrived = _activeFollowers();
				if (arrived.Count > 0)
				{
					_pendingFloorArrival = false;
					_pendingFloorLoc = null;
					HandleMineFloorArrived(curLoc!, arrived);
				}
			}
		}

		if (!IsFeatureEnabled)
		{
			return;
		}

		if (++_scanTick < ScanIntervalTicks)
		{
			return;
		}
		_scanTick = 0;

		GameLocation? loc = Game1.currentLocation;
		if (!IsMineLocation(loc))
		{
			return;
		}
		IReadOnlyList<NPC> followers = _activeFollowers();
		if (followers.Count == 0)
		{
			return;
		}
		TrackCompanions(followers);

		// P0 残血 / 负面状态（HP ≤ 25% 或减速/虚弱/黑暗/恶心/冰冻，CD 45s，0ms 秒出）。
		Farmer player = Game1.player;
		bool lowHp = player.maxHealth > 0 && player.health * 4 <= player.maxHealth;
		if ((lowHp || HasDangerDebuff(player)) && _clockSec - _lastLowHpSec >= MineBanterRules.LowHealthCdSeconds)
		{
			NPC? speaker = PickSpeakerWithBucket(followers, loc!, MineBanterRules.BucketDanger);
			if (speaker != null)
			{
				_lastLowHpSec = _clockSec;
				_lastEmitSec = _clockSec;
				string line = _prefetchPool.TryTake(speaker.Name, MineBanterRules.BucketDanger, out string pooled)
					? pooled
					: PickLocalLowHp();
				_bubbles.Show(speaker, line, urgent: true);
				return;
			}
		}

		// P0 怪潮（4.5 格内活怪物 ≥ 4，CD 30s，0ms 秒出）。
		if (_clockSec - _lastSwarmSec >= MineBanterRules.SwarmCdSeconds && CountNearbyMonsters(loc!, player.Position) >= SwarmThreshold)
		{
			NPC? speaker = PickSpeakerWithBucket(followers, loc!, MineBanterRules.BucketDanger);
			if (speaker != null)
			{
				_lastSwarmSec = _clockSec;
				_lastEmitSec = _clockSec;
				string line = _prefetchPool.TryTake(speaker.Name, MineBanterRules.BucketDanger, out string pooled)
					? pooled
					: PickLocalSwarm();
				_bubbles.Show(speaker, line, urgent: true);
			}
		}
	}

	public void OnTimeChanged(int newTime)
	{
		if (!IsFeatureEnabled || !MineBanterRules.IsLateNightMark(newTime))
		{
			return;
		}
		GameLocation? loc = Game1.currentLocation;
		if (!IsMineLocation(loc) || !_lateNightSeenToday.Add(newTime))
		{
			return;
		}
		IReadOnlyList<NPC> followers = _activeFollowers();
		NPC? speaker = PickRandomPresentFollower(followers, loc!);
		if (speaker == null)
		{
			return;
		}
		_lastEmitSec = _clockSec;
		string fallback = PickLocalLateNight(newTime);
		if (!CanCallAi())
		{
			_bubbles.Show(speaker, fallback, urgent: newTime >= 2500);
			return;
		}
		string detail = $"{newTime / 100}:00";
		FireSingleAiBanter(speaker, BanterEventKind.LateNight, detail, urgent: newTime >= 2500, fallback, EnsureFloorToken());
	}

	/// <summary>日终收尾（含矿内 2:00 晕倒或未离矿直接入睡）：结算未回流的下矿高光并清理在途任务。</summary>
	public void OnDayEnding()
	{
		CancelFloorWork();
		_bubbles.Clear();
		if (_inMineTrip || _highlights.HasHighlights)
		{
			FlushExitHighlights();
		}
		ResetTripState();
	}

	public void OnDayStarted()
	{
		CancelFloorWork();
		_bubbles.Clear();
		ResetTripState();
		Interlocked.Exchange(ref _dailyAiCalls, 0);
		_milestonesSeenToday.Clear();
		_lateNightSeenToday.Clear();
		_scanTick = 0;
		_clockSec = 0.0;
		_lastEmitSec = -100.0;
		_lastLowHpSec = -100.0;
		_lastSwarmSec = -100.0;
		_lastLootSec = -100.0;
		_lastRescueSec = -100.0;
		_lastTacticAckSec = -100.0;
		_lastLadderSec = -100.0;
	}

	public void OnReturnedToTitle()
	{
		OnDayStarted();
	}

	public void DrawHud(SpriteBatch b) => _bubbles.Draw(b);

	// ---------------- P1 事件回调（供 ModEntry 接线至 CrewService / 战术轮盘） ----------------

	public void OnRareLoot(NPC npc, Item item)
	{
		if (npc == null || item == null || !CanTrackTrip)
		{
			return;
		}
		string itemName = string.IsNullOrWhiteSpace(item.DisplayName) ? item.Name : item.DisplayName;
		TrackCompanionId(npc.Name);
		_highlights.RecordRareLoot(itemName, _displayName(npc.Name), item.QualifiedItemId);

		if (!IsFeatureEnabled || _clockSec - _lastLootSec < LootCdSeconds)
		{
			return;
		}
		_lastLootSec = _clockSec;
		_lastEmitSec = _clockSec;

		if (_prefetchPool.TryTake(npc.Name, MineBanterRules.BucketLoot, out string pooled))
		{
			_bubbles.Show(npc, pooled, urgent: false);
			return;
		}
		string fallback = PickLocalRareLoot(itemName);
		if (!CanCallAi())
		{
			_bubbles.Show(npc, fallback, urgent: false);
			return;
		}
		FireSingleAiBanter(npc, BanterEventKind.RareLoot, itemName, urgent: false, fallback, EnsureFloorToken());
	}

	public void OnMonsterKilled(NPC npc, string monsterName, bool isBig)
	{
		if (!isBig || npc == null || string.IsNullOrWhiteSpace(monsterName) || !CanTrackTrip)
		{
			return;
		}
		TrackCompanionId(npc.Name);
		_highlights.RecordBigKill(monsterName, _displayName(npc.Name));

		if (!IsFeatureEnabled || !CanEmitGlobal())
		{
			return;
		}
		_lastEmitSec = _clockSec;

		if (_prefetchPool.TryTake(npc.Name, MineBanterRules.BucketLoot, out string lootLine))
		{
			_bubbles.Show(npc, lootLine, urgent: false);
			return;
		}
		if (_prefetchPool.TryTake(npc.Name, MineBanterRules.BucketBanter, out string banterLine))
		{
			_bubbles.Show(npc, banterLine, urgent: false);
			return;
		}
		string fallback = PickLocalBigKill();
		if (!CanCallAi())
		{
			_bubbles.Show(npc, fallback, urgent: false);
			return;
		}
		FireSingleAiBanter(npc, BanterEventKind.BigKill, monsterName, urgent: false, fallback, EnsureFloorToken());
	}

	public void OnRescueHeal(NPC npc, int healed)
	{
		if (npc == null || !CanTrackTrip)
		{
			return;
		}
		TrackCompanionId(npc.Name);
		_highlights.RecordClutchSave(_displayName(npc.Name), Game1.player?.health ?? 0);

		if (!IsFeatureEnabled || _clockSec - _lastRescueSec < RescueCdSeconds)
		{
			return;
		}
		_lastRescueSec = _clockSec;
		_lastEmitSec = _clockSec;
		_bubbles.Show(npc, PickLocalRescueHeal(healed), urgent: false);
	}

	public void OnTacticChanged(TacticOrder order)
	{
		if (order == TacticOrder.None || !IsFeatureEnabled || !_config().CrewMinesOn)
		{
			return;
		}
		if (_clockSec - _lastTacticAckSec < TacticAckCdSeconds)
		{
			return;
		}
		GameLocation? loc = Game1.currentLocation;
		if (!IsMineLocation(loc))
		{
			return;
		}
		NPC? speaker = PickRandomPresentFollower(_activeFollowers(), loc!);
		if (speaker == null)
		{
			return;
		}
		_lastTacticAckSec = _clockSec;
		_lastEmitSec = _clockSec;
		_bubbles.Show(speaker, PickLocalTacticAck(order), urgent: false, delayMs: 0, durationMs: 2600);
	}

	public void OnLadderSpotted(NPC npc)
	{
		if (npc == null || !IsFeatureEnabled || _ladderSpottedThisFloor)
		{
			return;
		}
		if (_clockSec - _lastLadderSec < LadderCdSeconds)
		{
			return;
		}
		_ladderSpottedThisFloor = true;
		_lastLadderSec = _clockSec;
		_lastEmitSec = _clockSec;
		_bubbles.Show(npc, PickLocalLadder(), urgent: false, delayMs: 0, durationMs: 3000);
	}

	// ---------------- 异步预取 / 里程碑 / 双人接梗 ----------------

	private void TriggerFloorPrefetch(IReadOnlyList<NPC> followers, bool isVolcano, int level, string placeDesc, CancellationToken ct)
	{
		if (!CanCallAi())
		{
			return;
		}
		FloorPrefetchBatch batch = _floorBatch ??= new FloorPrefetchBatch();
		string lang = ResolveLanguage();
		string farmerName = Game1.player?.Name ?? "";
		int count = Math.Min(2, followers.Count);
		for (int i = 0; i < count; i++)
		{
			NPC npc = followers[i];
			if (npc == null || !TryReserveAiCall())
			{
				break;
			}
			string npcName = npc.Name;
			string fp = BuildFingerprint(npcName);
			(string system, string user) = MineBanterRules.BuildPrefetchPrompt(fp, placeDesc, lang, farmerName);
			Interlocked.Increment(ref batch.InFlight);
			_ = RunPrefetchAsync(npcName, isVolcano, level, system, user, batch, ct);
		}
	}

	private async Task RunPrefetchAsync(
		string npcName,
		bool isVolcano,
		int level,
		string system,
		string user,
		FloorPrefetchBatch batch,
		CancellationToken ct)
	{
		try
		{
			AiResult res = await _ai().SendAsync(new ChatRequest(MineBanterRules.PrefetchRequest, system, user, PrefetchMaxTokens, 0.85), ct).ConfigureAwait(false);
			if (ct.IsCancellationRequested || !res.Ok || string.IsNullOrWhiteSpace(res.Text))
			{
				return;
			}
			Dictionary<string, List<string>> parsed = MineBanterRules.ParsePrefetch(res.Text);
			int stored = 0;
			foreach (KeyValuePair<string, List<string>> kv in parsed)
			{
				if (kv.Value.Count > 0)
				{
					int before = _prefetchPool.Count(npcName, kv.Key);
					_prefetchPool.Store(npcName, kv.Key, kv.Value);
					int after = _prefetchPool.Count(npcName, kv.Key);
					if (after > before)
					{
						stored += after - before;
					}
				}
			}
			// 仅在实际成功存入 ≥ 1 条短句后才推进预取水位，避免跳层取消或失败导致后续多层空窗。
			if (stored > 0 && !ct.IsCancellationRequested)
			{
				MainThread.Run(() =>
				{
					if (!ct.IsCancellationRequested && _inMineTrip)
					{
						_lastPrefetchVolcano = isVolcano;
						_lastPrefetchLevel = level;
					}
				});
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			_log($"[MineBanter] prefetch skipped for {npcName}: {ex.Message}");
		}
		finally
		{
			Interlocked.Decrement(ref batch.InFlight);
		}
	}

	private bool HasPrefetchInFlight()
	{
		FloorPrefetchBatch? batch = _floorBatch;
		return batch != null && Volatile.Read(ref batch.InFlight) > 0;
	}

	private bool AreAllFollowerBucketsEmpty(IReadOnlyList<NPC> followers)
	{
		for (int i = 0; i < followers.Count; i++)
		{
			NPC npc = followers[i];
			if (npc == null || string.IsNullOrWhiteSpace(npc.Name))
			{
				continue;
			}
			if (_prefetchPool.Count(npc.Name, MineBanterRules.BucketDanger) > 0
				|| _prefetchPool.Count(npc.Name, MineBanterRules.BucketLoot) > 0
				|| _prefetchPool.Count(npc.Name, MineBanterRules.BucketBanter) > 0)
			{
				return false;
			}
		}
		return true;
	}

	private void TriggerMilestoneBanter(IReadOnlyList<NPC> followers, bool isVolcano, int level, string placeDesc, CancellationToken ct)
	{
		if (!CanEmitGlobal())
		{
			return;
		}
		_milestonesSeenToday.Add((isVolcano, level));
		int shownFloor = !isVolcano && level > 120 ? level - 120 : level;

		// 35% 概率检测同行关联双人组合，触发 1 次双人接梗（第 2 句错峰 950ms）。
		if (followers.Count >= 2 && Game1.random.NextDouble() < DuoChance)
		{
			string[] names = new string[followers.Count];
			for (int i = 0; i < followers.Count; i++)
			{
				names[i] = followers[i].Name;
			}
			(string First, string Second)? pair = MineBanterRules.FindRelatedPair(names, AreCompanionsRelated);
			if (pair.HasValue)
			{
				_lastEmitSec = _clockSec;
				TriggerDuoBanter(pair.Value.First, pair.Value.Second, placeDesc, shownFloor, ct);
				return;
			}
		}

		NPC speaker = followers[Game1.random.Next(followers.Count)];
		_lastEmitSec = _clockSec;
		string fallback = PickLocalMilestone(shownFloor);
		if (_prefetchPool.TryTake(speaker.Name, MineBanterRules.BucketBanter, out string pooled))
		{
			_bubbles.Show(speaker, pooled, urgent: false, delayMs: 350);
			return;
		}
		if (!CanCallAi())
		{
			_bubbles.Show(speaker, fallback, urgent: false, delayMs: 350);
			return;
		}
		FireSingleAiBanter(speaker, BanterEventKind.Milestone, placeDesc, urgent: false, fallback, ct);
	}

	private bool AreCompanionsRelated(string a, string b)
	{
		if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (HasDeclaredFriendOrFamily(a, b) || HasDeclaredFriendOrFamily(b, a))
		{
			return true;
		}
		if (VillageRelations.IsCouple(a, b) || VillageRelations.IsFamily(a, b))
		{
			return true;
		}
		if (WorldData.ExtraClose?.Invoke(a, b) == true)
		{
			return true;
		}
		return IsRelatedPair?.Invoke(a, b) == true;
	}

	private static bool HasDeclaredFriendOrFamily(string owner, string other)
	{
		if (Game1.characterData == null || !Game1.characterData.TryGetValue(owner, out CharacterData? data) || data?.FriendsAndFamily == null)
		{
			return false;
		}
		foreach (string key in data.FriendsAndFamily.Keys)
		{
			if (string.Equals(key, other, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private void TriggerDuoBanter(string npcA, string npcB, string contextDesc, int shownFloor, CancellationToken ct)
	{
		string fallbackA = Tr.Get("mine.banter.duo.a", "第 {{floor}} 层，还撑得住吗？", ("floor", shownFloor));
		string fallbackB = Tr.Get("mine.banter.duo.b", "少废话，矿还没挖够呢！");
		if (!CanCallAi() || !TryReserveAiCall())
		{
			ShowDuoOnMainThread(npcA, fallbackA, npcB, fallbackB, ct);
			return;
		}
		string dispA = _displayName(npcA);
		string dispB = _displayName(npcB);
		string fpA = BuildFingerprint(npcA);
		string fpB = BuildFingerprint(npcB);
		string lang = ResolveLanguage();
		string farmer = Game1.player?.Name ?? "";
		(string system, string user) = MineBanterRules.BuildDuoPrompt(fpA, dispA, fpB, dispB, contextDesc, lang, farmer);

		_ = Task.Run(async () =>
		{
			(string LineA, string LineB)? parsed = null;
			try
			{
				AiResult res = await _ai().SendAsync(new ChatRequest(MineBanterRules.BanterRequest, system, user, SingleMaxTokens, 0.9), ct).ConfigureAwait(false);
				if (!ct.IsCancellationRequested && res.Ok && !string.IsNullOrWhiteSpace(res.Text))
				{
					parsed = MineBanterRules.ParseDuo(res.Text, dispA, dispB);
				}
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				_log($"[MineBanter] duo skipped ({npcA}/{npcB}): {ex.Message}");
			}
			if (ct.IsCancellationRequested)
			{
				return;
			}
			string lineA = parsed.HasValue ? parsed.Value.LineA : fallbackA;
			string lineB = parsed.HasValue ? parsed.Value.LineB : fallbackB;
			MainThread.Run(() => ShowDuoOnMainThread(npcA, lineA, npcB, lineB, ct));
		});
	}

	private void ShowDuoOnMainThread(string npcA, string lineA, string npcB, string lineB, CancellationToken ct)
	{
		if (ct.IsCancellationRequested || !IsFeatureEnabled || !IsMineLocation(Game1.currentLocation))
		{
			return;
		}
		IReadOnlyList<NPC> followers = _activeFollowers();
		NPC? first = FindFollower(followers, npcA);
		NPC? second = FindFollower(followers, npcB);
		if (first != null)
		{
			_bubbles.Show(first, lineA, urgent: false, delayMs: 0, durationMs: 3600);
		}
		if (second != null)
		{
			_bubbles.Show(second, lineB, urgent: false, delayMs: MineBanterRules.DuoDelayMs, durationMs: 3600);
		}
	}

	private void FireSingleAiBanter(NPC speaker, BanterEventKind kind, string detail, bool urgent, string fallback, CancellationToken ct)
	{
		if (!TryReserveAiCall())
		{
			_bubbles.Show(speaker, fallback, urgent: urgent);
			return;
		}
		string npcName = speaker.Name;
		string fp = BuildFingerprint(npcName);
		string lang = ResolveLanguage();
		string farmer = Game1.player?.Name ?? "";
		(string system, string user) = MineBanterRules.BuildSinglePrompt(fp, kind, detail, lang, farmer);

		_ = Task.Run(async () =>
		{
			string line = "";
			try
			{
				AiResult res = await _ai().SendAsync(new ChatRequest(MineBanterRules.BanterRequest, system, user, SingleMaxTokens, 0.9), ct).ConfigureAwait(false);
				if (!ct.IsCancellationRequested && res.Ok && !string.IsNullOrWhiteSpace(res.Text))
				{
					line = MineBanterRules.ClampLine(res.Text);
				}
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				_log($"[MineBanter] single skipped ({npcName}/{kind}): {ex.Message}");
			}
			if (ct.IsCancellationRequested)
			{
				return;
			}
			string chosen = line.Length > 0 ? line : fallback;
			MainThread.Run(() =>
			{
				if (ct.IsCancellationRequested || !IsFeatureEnabled || !IsMineLocation(Game1.currentLocation))
				{
					return;
				}
				NPC? live = FindFollower(_activeFollowers(), npcName);
				if (live != null)
				{
					_bubbles.Show(live, chosen, urgent: urgent);
				}
			});
		});
	}

	// ---------------- 离矿高光回流与内部辅助 ----------------

	private void FlushExitHighlights()
	{
		if (!_highlights.HasHighlights)
		{
			return;
		}
		IReadOnlyList<string> summaries = _highlights.BuildExitHighlights(2, Game1.player?.Name);
		if (summaries.Count == 0)
		{
			return;
		}
		string[] knowers = _tripCompanionIds.ToArray();
		for (int i = 0; i < summaries.Count; i++)
		{
			try
			{
				_recordExitHighlight(summaries[i], knowers, HighlightOrigin);
			}
			catch (Exception ex)
			{
				_log($"[MineBanter] recordExitHighlight failed: {ex.Message}");
			}
		}
	}

	private void ResetTripState()
	{
		_prefetchPool.Clear();
		_highlights.Reset();
		_tripCompanionIds.Clear();
		_inMineTrip = false;
		_lastPrefetchVolcano = false;
		_lastPrefetchLevel = int.MinValue;
		_ladderSpottedThisFloor = false;
		_pendingFloorArrival = false;
		_pendingFloorLoc = null;
	}

	private CancellationToken ResetFloorToken()
	{
		_floorBatch = null;
		CancellationTokenSource next = new CancellationTokenSource();
		CancellationTokenSource? prev = Interlocked.Exchange(ref _floorCts, next);
		CancelSourceQuietly(prev);
		return next.Token;
	}

	private CancellationToken EnsureFloorToken()
	{
		CancellationTokenSource? cur = Volatile.Read(ref _floorCts);
		if (cur == null)
		{
			CancellationTokenSource created = new CancellationTokenSource();
			cur = Interlocked.CompareExchange(ref _floorCts, created, null) ?? created;
		}
		return cur.Token;
	}

	private void CancelFloorWork()
	{
		_floorBatch = null;
		CancelSourceQuietly(Interlocked.Exchange(ref _floorCts, null));
	}

	private static void CancelSourceQuietly(CancellationTokenSource? cts)
	{
		if (cts == null)
		{
			return;
		}
		try
		{
			cts.Cancel();
		}
		catch
		{
		}
		// 严禁立即 Dispose：并发 Task.Run / HTTP 重试可能仍在读取 Token 或注册取消回调，
		// 交由 GC 在后台任务全部退出后回收，避免触发 ObjectDisposedException 污染 AI 失败统计。
	}

	private bool CanEmitGlobal() => _clockSec - _lastEmitSec >= MineBanterRules.GlobalGapSeconds;

	private bool CanCallAi()
	{
		ModConfig cfg = _config();
		if (!cfg.AiOn || Volatile.Read(ref _dailyAiCalls) >= MineBanterRules.DailyAiCallCap)
		{
			return false;
		}
		if (_isAiUnavailable?.Invoke() == true)
		{
			return false;
		}
		if (_ai() is AiService svc && svc.IsDialogueUnavailable())
		{
			return false;
		}
		return true;
	}

	private bool TryReserveAiCall()
	{
		while (true)
		{
			int cur = Volatile.Read(ref _dailyAiCalls);
			if (cur >= MineBanterRules.DailyAiCallCap)
			{
				return false;
			}
			if (Interlocked.CompareExchange(ref _dailyAiCalls, cur + 1, cur) == cur)
			{
				return true;
			}
		}
	}

	private string BuildFingerprint(string npcName)
	{
		(string personality, string voice) = _personaOf(npcName);
		return MineBanterRules.MicroFingerprint(_displayName(npcName), personality, voice);
	}

	private string ResolveLanguage()
	{
		if (_promptLanguage != null)
		{
			string custom = _promptLanguage();
			if (!string.IsNullOrWhiteSpace(custom))
			{
				return custom;
			}
		}
		ModConfig cfg = _config();
		return PromptLanguage.Resolve(cfg.SpeechLanguage, cfg.SpeechLanguageName, LocalizedContentManager.CurrentLanguageString);
	}

	private void TrackCompanions(IReadOnlyList<NPC> followers)
	{
		for (int i = 0; i < followers.Count; i++)
		{
			NPC npc = followers[i];
			if (npc != null && !string.IsNullOrWhiteSpace(npc.Name))
			{
				TrackCompanionId(npc.Name);
			}
		}
	}

	private void TrackCompanionId(string npcName)
	{
		for (int i = 0; i < _tripCompanionIds.Count; i++)
		{
			if (_tripCompanionIds[i].Equals(npcName, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
		}
		_tripCompanionIds.Add(npcName);
		_highlights.RecordCompanion(_displayName(npcName));
	}

	private NPC? PickSpeakerWithBucket(IReadOnlyList<NPC> followers, GameLocation loc, string bucket)
	{
		NPC? fallback = null;
		int presentCount = 0;
		for (int i = 0; i < followers.Count; i++)
		{
			NPC npc = followers[i];
			if (npc == null || npc.currentLocation != loc || npc.IsInvisible)
			{
				continue;
			}
			presentCount++;
			if (_prefetchPool.Count(npc.Name, bucket) > 0)
			{
				return npc;
			}
			if (fallback == null || Game1.random.Next(presentCount) == 0)
			{
				fallback = npc;
			}
		}
		return fallback;
	}

	private static NPC? PickRandomPresentFollower(IReadOnlyList<NPC> followers, GameLocation loc)
	{
		NPC? picked = null;
		int seen = 0;
		for (int i = 0; i < followers.Count; i++)
		{
			NPC npc = followers[i];
			if (npc == null || npc.currentLocation != loc || npc.IsInvisible)
			{
				continue;
			}
			seen++;
			if (Game1.random.Next(seen) == 0)
			{
				picked = npc;
			}
		}
		return picked;
	}

	private static NPC? FindFollower(IReadOnlyList<NPC> followers, string npcName)
	{
		for (int i = 0; i < followers.Count; i++)
		{
			NPC npc = followers[i];
			if (npc != null && npc.Name.Equals(npcName, StringComparison.OrdinalIgnoreCase))
			{
				return npc;
			}
		}
		return null;
	}

	private static bool IsCaldera(GameLocation? loc) =>
		loc is Caldera || (loc != null && string.Equals(loc.Name, "Caldera", StringComparison.OrdinalIgnoreCase));

	private static bool IsMineLocation(GameLocation? loc) =>
		loc is MineShaft or VolcanoDungeon || IsCaldera(loc);

	private static (bool IsVolcano, int Level, bool IsQuarry, string AreaName, string PlaceDesc) DescribeMine(GameLocation loc)
	{
		if (IsCaldera(loc))
		{
			return (true, 10, false, "火山地牢", "火山口（火山第 10 层）");
		}
		if (loc is VolcanoDungeon vd)
		{
			int lv = vd.level.Value;
			return (true, lv, false, "火山地牢", $"火山地牢第 {lv} 层");
		}
		if (loc is MineShaft ms)
		{
			int lv = ms.mineLevel;
			if (lv == MineShaft.quarryMineShaft)
			{
				return (false, 0, true, "采石场矿洞", "采石场矿洞");
			}
			if (lv > 120)
			{
				return (false, lv, false, "头骨山洞", $"头骨山洞第 {lv - 120} 层");
			}
			return (false, lv, false, "矿洞", $"矿洞第 {lv} 层");
		}
		return (false, 0, false, "矿洞", "矿洞");
	}

	private static bool HasDangerDebuff(Farmer p)
	{
		if (p.buffs == null)
		{
			return false;
		}
		return p.buffs.IsApplied("13") // Slimed（减速）
			|| p.buffs.IsApplied("19") // Frozen（冰冻）
			|| p.buffs.IsApplied("25") // Nauseous（恶心）
			|| p.buffs.IsApplied("26") // Darkness（黑暗）
			|| p.buffs.IsApplied("27") // Weakness（虚弱）
			|| p.buffs.IsApplied("12"); // Goblins Curse（诅咒）
	}

	private static int CountNearbyMonsters(GameLocation loc, Vector2 playerPos)
	{
		const float rangeSq = SwarmRangePx * SwarmRangePx;
		int count = 0;
		foreach (NPC c in loc.characters)
		{
			if (c is Monster m && m.Health > 0 && !m.IsInvisible)
			{
				float dx = m.Position.X - playerPos.X;
				float dy = m.Position.Y - playerPos.Y;
				if (dx * dx + dy * dy <= rangeSq)
				{
					count++;
					if (count >= SwarmThreshold)
					{
						return count;
					}
				}
			}
		}
		return count;
	}

	// ---------------- 本地 12 语言兜底短句（全部 ≤ 15 汉字 / 45 字符） ----------------

	private static string PickLocalLowHp() => Game1.random.Next(3) switch
	{
		0 => Tr.Get("mine.banter.lowHp.1", "快吃东西！我帮你挡着！"),
		1 => Tr.Get("mine.banter.lowHp.2", "血线太危险了，先退一步！"),
		_ => Tr.Get("mine.banter.lowHp.3", "撑住，别硬扛！先补口血！")
	};

	private static string PickLocalSwarm() => Game1.random.Next(3) switch
	{
		0 => Tr.Get("mine.banter.swarm.1", "好多怪围上来了，小心背后！"),
		1 => Tr.Get("mine.banter.swarm.2", "别被包饺子，背靠背！"),
		_ => Tr.Get("mine.banter.swarm.3", "怪潮来了，先清近身的！")
	};

	private static string PickLocalRareLoot(string itemName) => Game1.random.Next(2) == 0
		? Tr.Get("mine.banter.loot.1", "哇！挖到{{item}}了！", ("item", itemName))
		: Tr.Get("mine.banter.loot.2", "运气爆棚，是{{item}}！", ("item", itemName));

	private static string PickLocalBigKill() => Game1.random.Next(2) == 0
		? Tr.Get("mine.banter.bigKill.1", "搞定！这家伙真难缠！")
		: Tr.Get("mine.banter.bigKill.2", "漂亮，联手放倒它了！");

	private static string PickLocalRescueHeal(int healed) => healed > 0 && Game1.random.Next(2) == 0
		? Tr.Get("mine.banter.healSave.1", "接住补给，稳住血线！")
		: Tr.Get("mine.banter.healSave.2", "还好赶上了，缓口气！");

	private static string PickLocalTacticAck(TacticOrder order) => order switch
	{
		TacticOrder.Heal => Tr.Get("mine.banter.tactic.heal", "收到！盯紧你的血线！"),
		TacticOrder.Focus => Tr.Get("mine.banter.tactic.focus", "明白，跟着你集火！"),
		TacticOrder.Guard => Tr.Get("mine.banter.tactic.guard", "放心，后背交给我！"),
		TacticOrder.Retreat => Tr.Get("mine.banter.tactic.retreat", "走，先找梯子撤退！"),
		_ => ""
	};

	private static string PickLocalLadder() => Game1.random.Next(2) == 0
		? Tr.Get("mine.banter.ladder.1", "那边有梯子，随时能下！")
		: Tr.Get("mine.banter.ladder.2", "找到梯子了，这边走！");

	private static string PickLocalMilestone(int floor) => Game1.random.Next(2) == 0
		? Tr.Get("mine.banter.milestone.1", "已经到第 {{floor}} 层了！", ("floor", floor))
		: Tr.Get("mine.banter.milestone.2", "越往下越刺激，跟紧我！");

	private static string PickLocalLateNight(int timeOfDay) => timeOfDay switch
	{
		2300 => Tr.Get("mine.banter.lateNight.23", "快十一点了，注意时间！"),
		2400 => Tr.Get("mine.banter.lateNight.24", "都午夜了，别晕在矿里！"),
		_ => Tr.Get("mine.banter.lateNight.25", "凌晨一点了！快回农场！")
	};
}
