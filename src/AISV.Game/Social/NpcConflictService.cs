using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Life;
using AISV.Core.Persona;
using AISV.Core.Social.Conflicts;
using AISV.Core.Social.Drama;
using AISV.Core.Social.Web;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.TerrainFeatures;

namespace AISV.Game.Social;

/// <summary>
/// 村民冲突与劝架导演（仅主机权威调度）：
/// 从社交网摩擦、社交剧情不满值与婚后冷战筛选对象，按 <see cref="NpcBusyPriority.Brawl"/> 租约占住双方，
/// 在同地图非节日场景下展开有界时长的争吵/斗殴并支持玩家点击劝架或偏帮。
/// </summary>
public sealed class NpcConflictService
{
	public const string ConflictOwner = "npc_conflict";

	public const int CurfewTime = 2540;

	private const int MinDurationMinutes = 120;

	private const int MaxDurationMinutes = 180;

	private const int DefaultDurationMinutes = 150;

	private sealed class ActiveSession
	{
		public string ConflictId = "";
		public string NpcA = "";
		public string NpcB = "";
		public string Stage = ConflictStages.Quarrel;
		public string Location = "";
		public Point TileA;
		public Point TileB;
		public int FacingA;
		public int FacingB;
		public int StartedDay;
		public int StartedTime;
		public int DurationMinutes = DefaultDurationMinutes;
	}

	private readonly Func<DocumentStore?> _store;

	private readonly SocialSystem _social;

	private readonly Func<ModConfig> _config;

	private readonly ILog _log;

	private readonly Dictionary<string, ActiveSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

	private readonly List<ActiveSession> _tickScratch = new(8);

	private readonly HashSet<string> _releasing = new(StringComparer.OrdinalIgnoreCase);

	private int _lastEvaluatedHour = -1;

	private int _tickCount;

	public NpcConflictService(
		DocumentStore store,
		SocialSystem social,
		Func<ModConfig> config,
		Func<IReadOnlyList<Couple>>? couplesProvider = null,
		Action<string, string>? reconcileCouple = null,
		Func<string, bool>? isBrawlVisualActive = null,
		Action<string>? newsHeadlineSink = null,
		Func<string, string>? display = null,
		ILog? log = null)
		: this(() => store, social, config, couplesProvider, reconcileCouple, isBrawlVisualActive, newsHeadlineSink, display, log)
	{
	}

	public NpcConflictService(
		Func<DocumentStore?> store,
		SocialSystem social,
		Func<ModConfig> config,
		Func<IReadOnlyList<Couple>>? couplesProvider = null,
		Action<string, string>? reconcileCouple = null,
		Func<string, bool>? isBrawlVisualActive = null,
		Action<string>? newsHeadlineSink = null,
		Func<string, string>? display = null,
		ILog? log = null)
	{
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		CouplesProvider = couplesProvider;
		ReconcileCouple = reconcileCouple;
		IsBrawlVisualActive = isBrawlVisualActive;
		NewsHeadlineSink = newsHeadlineSink;
		Display = display ?? (n => n);
		_log = log ?? NullLog.Instance;
	}

	/// <summary>视觉爆发事件：kind 为 quarrel / brawl / mediate / side_a / side_b / watch / clear。</summary>
	public event Action<string, NPC?, NPC?>? OnVisualBurst;

	public Func<IReadOnlyList<Couple>>? CouplesProvider { get; set; }

	public Action<string, string>? ReconcileCouple { get; set; }

	public Func<string, bool>? IsBrawlVisualActive { get; set; }

	public Action<string>? NewsHeadlineSink { get; set; }

	public Func<string, string> Display { get; set; }

	public TownConflictBook? Book => _store()?.Get(TownConflictBook.Path, TownConflictBook.Doc);

	public IReadOnlyList<NpcConflictRecord> ActiveConflicts => Book?.Active ?? (IReadOnlyList<NpcConflictRecord>)Array.Empty<NpcConflictRecord>();

	public IReadOnlyList<NpcConflictRecord> HistoryConflicts => Book?.History ?? (IReadOnlyList<NpcConflictRecord>)Array.Empty<NpcConflictRecord>();

	public bool HasActiveSession => _sessions.Count > 0;

	public bool IsInActiveConflict(string? npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return false;
		}
		string name = npc.Trim();
		foreach (ActiveSession s in _sessions.Values)
		{
			if (string.Equals(s.NpcA, name, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(s.NpcB, name, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	public bool IsBrawlActive(string? npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return false;
		}
		string name = npc.Trim();
		if (IsBrawlVisualActive?.Invoke(name) == true)
		{
			return true;
		}
		foreach (ActiveSession s in _sessions.Values)
		{
			if (string.Equals(s.Stage, ConflictStages.Brawl, StringComparison.OrdinalIgnoreCase)
				&& (string.Equals(s.NpcA, name, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(s.NpcB, name, StringComparison.OrdinalIgnoreCase)))
			{
				return true;
			}
		}
		return false;
	}

	public void OnSaveLoaded()
	{
		ReleaseAllHolds(archiveActiveInWorld: false);
		_lastEvaluatedHour = -1;
		if (Context.IsMainPlayer && Book is { } book)
		{
			CleanupStaleBookRecords(book);
		}
	}

	public void OnDayStarted()
	{
		ReleaseAllHolds(archiveActiveInWorld: true);
		_lastEvaluatedHour = -1;
		if (!Context.IsMainPlayer || Book is not { } book)
		{
			return;
		}
		CleanupStaleBookRecords(book);
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.NpcConflictsOn || !cfg.DramaOn)
		{
			return;
		}
		SeedColdWarsFromState(book, Today);
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (!Context.IsMainPlayer)
		{
			ReleaseAllHolds(archiveActiveInWorld: false);
			return;
		}
		if (newTime >= CurfewTime)
		{
			ReleaseAllHolds(archiveActiveInWorld: true, "夜深了，两人各自收起火气回家休息。");
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.NpcConflictsOn)
		{
			ReleaseAllHolds(archiveActiveInWorld: true, "冲突开关已关闭，双方各自散开。");
			return;
		}
		if (Game1.eventUp || Game1.isFestival())
		{
			ReleaseAllHolds(archiveActiveInWorld: true, "镇上有重要活动，两人暂时收起争执。");
			return;
		}

		ExpireElapsedSessions(newTime);
		TickHourly(newTime);
	}

	public void TickHourly(int newTime)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		int hour = newTime / 100;
		if (hour == _lastEvaluatedHour)
		{
			return;
		}
		_lastEvaluatedHour = hour;

		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.NpcConflictsOn || !cfg.DramaOn)
		{
			return;
		}
		if (newTime < 800 || newTime >= CurfewTime || Game1.eventUp || Game1.isFestival())
		{
			return;
		}
		if (_sessions.Count > 0 || Book is not { } book)
		{
			return;
		}
		if (CleanupStaleColdWars(book))
		{
			MarkAndCommitBook();
		}
		int today = Today;
		if (book.LastSpawnDay == today)
		{
			return;
		}
		if (book.Active.Any(r => r != null && r.IsActive && !string.Equals(r.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}

		TrySpawnPeriodicConflict(book, today, newTime);
	}

	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || _sessions.Count == 0)
		{
			return;
		}
		if (++_tickCount % 20 != 0)
		{
			return;
		}
		if (Game1.eventUp || Game1.isFestival())
		{
			ReleaseAllHolds(archiveActiveInWorld: true);
			return;
		}
		_tickScratch.Clear();
		foreach (ActiveSession s in _sessions.Values)
		{
			_tickScratch.Add(s);
		}
		for (int i = 0; i < _tickScratch.Count; i++)
		{
			ActiveSession s = _tickScratch[i];
			NPC? a = Game1.getCharacterFromName(s.NpcA);
			NPC? b = Game1.getCharacterFromName(s.NpcB);
			if (a == null || b == null || a.currentLocation == null || b.currentLocation == null || a.currentLocation != b.currentLocation)
			{
				ReleaseConflict(s.ConflictId, preempted: false);
				continue;
			}
			HoldStillAndFace(a, s.FacingA);
			HoldStillAndFace(b, s.FacingB);
		}
		_tickScratch.Clear();
	}

	public void OnDayEnding()
	{
		ReleaseAllHolds(archiveActiveInWorld: true, "夜色已深，争执暂告一段落。");
		_lastEvaluatedHour = -1;
	}

	public void OnReturnedToTitle()
	{
		ReleaseAllHolds(archiveActiveInWorld: false);
		_lastEvaluatedHour = -1;
	}

	public void OnWarped()
	{
		if (!Context.IsMainPlayer)
		{
			return;
		}
		if (Game1.eventUp || Game1.isFestival())
		{
			ReleaseAllHolds(archiveActiveInWorld: true, "活动开始，两人暂时收起争执。");
		}
		OnVisualBurst?.Invoke("clear", null, null);
	}

	/// <summary>在指定地图与图块附近查找活跃的争吵/斗殴冲突（用于点击介入菜单，绝不占用 T 键）。</summary>
	public NpcConflictRecord? FindNearbyConflict(GameLocation? loc, Vector2 tile, float maxDistTiles = 3.2f)
	{
		if (loc == null || Book is not { } book || book.Active.Count == 0)
		{
			return null;
		}
		float bestDist = maxDistTiles;
		NpcConflictRecord? best = null;
		for (int i = 0; i < book.Active.Count; i++)
		{
			NpcConflictRecord rec = book.Active[i];
			if (rec == null || !rec.IsActive || string.Equals(rec.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			NPC? a = FindInLocation(loc, rec.NpcA);
			NPC? b = FindInLocation(loc, rec.NpcB);
			bool locMatches = string.Equals(rec.Location, loc.NameOrUniqueName, StringComparison.OrdinalIgnoreCase);
			if (a == null && b == null && !locMatches)
			{
				continue;
			}

			float dist = float.MaxValue;
			if (a != null)
			{
				dist = Math.Min(dist, Vector2.Distance(tile, a.Tile));
			}
			if (b != null)
			{
				dist = Math.Min(dist, Vector2.Distance(tile, b.Tile));
			}
			if (locMatches)
			{
				dist = Math.Min(dist, Vector2.Distance(tile, new Vector2(rec.TileX, rec.TileY)));
			}
			if (dist <= bestDist)
			{
				bestDist = dist;
				best = rec;
			}
		}
		return best;
	}

	/// <summary>玩家对冲突作出劝架/偏帮/围观选择并权威结算。</summary>
	public bool ResolveIntervention(string conflictId, string interventionKind, out string summary)
	{
		if (!Context.IsMainPlayer)
		{
			summary = "仅房主可结算冲突介入。";
			return false;
		}
		if (string.IsNullOrWhiteSpace(conflictId) || Book is not { } book)
		{
			summary = "未找到进行中的冲突记录。";
			return false;
		}

		NpcConflictRecord? rec = book.Active.FirstOrDefault(r => r != null && string.Equals(r.Id, conflictId.Trim(), StringComparison.OrdinalIgnoreCase));
		if (rec == null)
		{
			summary = "这场冲突已经平息了。";
			return false;
		}

		GameDate date = GameState.Today;
		int today = date.TotalDays;
		InterventionDelta delta = NpcConflictRules.ApplyIntervention(rec, interventionKind, today);
		string displayA = ResolveDisplayName(rec.NpcA);
		string displayB = ResolveDisplayName(rec.NpcB);
		string localizedSummary = FormatDisplayText(delta.Summary, rec.NpcA, displayA, rec.NpcB, displayB);
		string localizedHeadline = FormatDisplayText(delta.Headline, rec.NpcA, displayA, rec.NpcB, displayB);
		rec.InterventionOutcome = localizedSummary;
		summary = localizedSummary;
		InterventionDelta localizedDelta = delta with { Summary = localizedSummary, Headline = localizedHeadline };

		ReleaseLeaseOnly(rec.Id, rec.NpcA, rec.NpcB);
		ApplyFriendshipDelta(rec.NpcA, delta.AffinityA);
		ApplyFriendshipDelta(rec.NpcB, delta.AffinityB);
		ApplySocialWebDelta(rec, localizedDelta, date);
		ApplySocialDramaDelta(rec.NpcA, rec.NpcB, delta, today);

		if (delta.ClearsColdWar)
		{
			ReconcileCouple?.Invoke(rec.NpcA, rec.NpcB);
		}

		if (!string.IsNullOrWhiteSpace(localizedSummary))
		{
			_social.Gossip.AddVillageMoment(date.Day, date.Season, date.Year, localizedSummary, localizedHeadline, new[] { rec.NpcA, rec.NpcB });
			_social.RecordLedgerEvent("npc_conflict", localizedSummary, new[] { rec.NpcA, rec.NpcB }, null, date, delta.ClearsColdWar ? 0.72f : 0.62f);
		}
		if (!string.IsNullOrWhiteSpace(localizedHeadline))
		{
			NewsHeadlineSink?.Invoke(localizedHeadline);
		}

		book.History.RemoveAll(r =>
			r == null
			|| (r.InvolvesPair(rec.NpcA, rec.NpcB)
				&& r.StartedDay == rec.StartedDay
				&& string.Equals(r.Stage, rec.Stage, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(r.IntervenedKind, rec.IntervenedKind, StringComparison.OrdinalIgnoreCase)));
		NpcConflictRules.AppendHistory(book, rec);
		MarkAndCommitBook();

		NPC? npcA = Game1.getCharacterFromName(rec.NpcA);
		NPC? npcB = Game1.getCharacterFromName(rec.NpcB);
		string normalizedKind = (rec.IntervenedKind ?? InterventionKinds.Watch).Trim().ToLowerInvariant();
		OnVisualBurst?.Invoke(normalizedKind, npcA, npcB);
		EmitOutcomeBubbles(npcA, npcB, normalizedKind);

		_log.Info($"村民冲突结算：{rec.NpcA} 与 {rec.NpcB} -> {normalizedKind}（{summary}）");
		return true;
	}

	/// <summary>调试/冒烟命令辅助：将两位村民安置在玩家附近或小镇广场空地并开启冲突。</summary>
	public bool StageDemoConflict(string npcA, string npcB, string stage, out string msg)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			msg = "请先加载存档再执行冲突演示。";
			return false;
		}
		if (!Context.IsMainPlayer)
		{
			msg = "仅房主可执行冲突演示。";
			return false;
		}
		if (Book is not { } book)
		{
			msg = "冲突账本未就绪。";
			return false;
		}

		string nameA = string.IsNullOrWhiteSpace(npcA) ? "Shane" : npcA.Trim();
		string nameB = string.IsNullOrWhiteSpace(npcB) ? "Pierre" : npcB.Trim();
		NPC? a = Game1.getCharacterFromName(nameA);
		NPC? b = Game1.getCharacterFromName(nameB);
		if (a == null || b == null)
		{
			msg = $"找不到指定村民：{nameA} 或 {nameB}。";
			return false;
		}
		if (string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase))
		{
			msg = "需要两位不同的村民。";
			return false;
		}
		if (!IsAdultPairEligible(a.Name, b.Name))
		{
			msg = $"仅支持成年非替身村民参与冲突演示：{a.Name} 与 {b.Name} 不符合条件。";
			return false;
		}

		string targetStage = NormalizeStageForDemo(stage);
		if (!ResolveDemoSpot(out GameLocation? targetLoc, out Point tileA, out Point tileB, out bool horizontal) || targetLoc == null)
		{
			msg = "当前地图与小镇广场均未找到双人空地。";
			return false;
		}

		ReleaseExistingConflictsFor(a.Name);
		ReleaseExistingConflictsFor(b.Name);

		string conflictId = $"conflict_{Today}_{book.NextSeq}";
		if (!TryAcquirePairHold(conflictId, a.Name, b.Name, out string? blockedBy))
		{
			msg = $"无法占用村民（当前有更高优先级活动：{blockedBy ?? "忙碌中"}）。";
			return false;
		}

		book.NextSeq++;
		int facingA = horizontal ? 1 : 2;
		int facingB = horizontal ? 3 : 0;

		PositionCharacter(a, targetLoc, tileA, facingA);
		PositionCharacter(b, targetLoc, tileB, facingB);

		NpcConflictRecord rec = new()
		{
			Id = conflictId,
			NpcA = a.Name,
			NpcB = b.Name,
			Stage = targetStage,
			Reason = targetStage == ConflictStages.Brawl
				? "积怨当街爆发，双方互相推搡起来"
				: "旧账翻涌上来，两人在街上针锋相对",
			Location = targetLoc.NameOrUniqueName,
			TileX = tileA.X,
			TileY = tileA.Y,
			StartedDay = Today,
			StartedTime = Game1.timeOfDay,
			Intensity = targetStage == ConflictStages.Brawl ? 0.85f : 0.58f,
			FromMarriage = IsMarriedCouple(a.Name, b.Name)
		};

		book.Active.RemoveAll(r => r == null || r.InvolvesPair(a.Name, b.Name));
		book.History.RemoveAll(r =>
			r == null
			|| (r.InvolvesPair(a.Name, b.Name)
				&& r.StartedDay == Today
				&& string.Equals(r.Stage, targetStage, StringComparison.OrdinalIgnoreCase)
				&& string.IsNullOrWhiteSpace(r.IntervenedKind)));
		book.Active.Add(rec);
		_sessions[rec.Id] = new ActiveSession
		{
			ConflictId = rec.Id,
			NpcA = a.Name,
			NpcB = b.Name,
			Stage = rec.Stage,
			Location = rec.Location,
			TileA = tileA,
			TileB = tileB,
			FacingA = facingA,
			FacingB = facingB,
			StartedDay = rec.StartedDay,
			StartedTime = rec.StartedTime,
			DurationMinutes = DefaultDurationMinutes
		};

		MarkAndCommitBook();
		OnVisualBurst?.Invoke(rec.Stage, a, b);
		EmitStartBubbles(a, b, rec.Stage);

		msg = $"已在 {targetLoc.NameOrUniqueName} ({tileA.X},{tileA.Y}) 触发 {a.Name} 与 {b.Name} 的 {rec.Stage} 冲突（租约优先级 {NpcBusyPriority.Brawl}）。";
		return true;
	}

	/// <summary>抢占或取消某个进行中的冲突并安全释放双方 NpcBusy 租约。</summary>
	public void ReleaseConflict(string conflictId, bool preempted, string? note = null)
	{
		if (string.IsNullOrWhiteSpace(conflictId) || !_releasing.Add(conflictId))
		{
			return;
		}
		try
		{
			_sessions.TryGetValue(conflictId, out ActiveSession? session);
			_sessions.Remove(conflictId);

			TownConflictBook? book = Book;
			NpcConflictRecord? rec = book?.Active.FirstOrDefault(r => r != null && string.Equals(r.Id, conflictId, StringComparison.OrdinalIgnoreCase));

			string aName = rec?.NpcA ?? session?.NpcA ?? "";
			string bName = rec?.NpcB ?? session?.NpcB ?? "";
			ReleaseNpcHold(aName);
			ReleaseNpcHold(bName);

			if (book != null && rec != null)
			{
				if (string.IsNullOrWhiteSpace(rec.InterventionOutcome))
				{
					rec.InterventionOutcome = !string.IsNullOrWhiteSpace(note)
						? note
						: preempted
							? "两人正要继续理论，因各自另有要事暂时散开。"
							: "两人争执了一阵后各自散去，心里仍留着几分芥蒂。";
				}
				NpcConflictRules.AppendHistory(book, rec);
				MarkAndCommitBook();
			}
		}
		finally
		{
			_releasing.Remove(conflictId);
		}
	}

	private void TrySpawnPeriodicConflict(TownConflictBook book, int today, int nowTime)
	{
		var candidates = GatherCandidates();
		if (candidates.Count == 0)
		{
			return;
		}

		foreach (var cand in candidates)
		{
			string stage = NpcConflictRules.ComputeEscalationStage(cand.Friction, cand.Strain, cand.FromMarriage, cand.Standing);
			if (string.Equals(stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				EnsureColdWarRecorded(book, cand, today, nowTime);
				continue;
			}

			NPC? a = Game1.getCharacterFromName(cand.NpcA);
			NPC? b = Game1.getCharacterFromName(cand.NpcB);
			if (!CanStageLivePair(a, b, out GameLocation? loc))
			{
				continue;
			}
			if (!TryFindPairSpots(loc!, a!.TilePoint, Game1.player?.TilePoint ?? Point.Zero, out Point tileA, out Point tileB, out bool horizontal))
			{
				continue;
			}

			string conflictId = $"conflict_{today}_{book.NextSeq}";
			if (!TryAcquirePairHold(conflictId, a.Name, b.Name, out _))
			{
				continue;
			}

			book.NextSeq++;
			book.LastSpawnDay = today;
			int facingA = horizontal ? 1 : 2;
			int facingB = horizontal ? 3 : 0;

			PositionCharacter(a, loc!, tileA, facingA);
			PositionCharacter(b!, loc!, tileB, facingB);

			NpcConflictRecord rec = new()
			{
				Id = conflictId,
				NpcA = a.Name,
				NpcB = b!.Name,
				Stage = stage,
				Reason = BuildReason(cand),
				Location = loc!.NameOrUniqueName,
				TileX = tileA.X,
				TileY = tileA.Y,
				StartedDay = today,
				StartedTime = nowTime,
				Intensity = Math.Clamp(Math.Max(cand.Friction, cand.Strain), 0.35f, 1f),
				FromMarriage = cand.FromMarriage
			};

			book.Active.RemoveAll(r => r == null || r.InvolvesPair(a.Name, b.Name));
			book.Active.Add(rec);
			int duration = MinDurationMinutes + Math.Abs(conflictId.GetHashCode()) % (MaxDurationMinutes - MinDurationMinutes + 1);
			_sessions[rec.Id] = new ActiveSession
			{
				ConflictId = rec.Id,
				NpcA = a.Name,
				NpcB = b.Name,
				Stage = rec.Stage,
				Location = rec.Location,
				TileA = tileA,
				TileB = tileB,
				FacingA = facingA,
				FacingB = facingB,
				StartedDay = today,
				StartedTime = nowTime,
				DurationMinutes = duration
			};

			MarkAndCommitBook();
			OnVisualBurst?.Invoke(rec.Stage, a, b);
			EmitStartBubbles(a, b, rec.Stage);
			_log.Info($"村民冲突爆发：{a.Name} 与 {b.Name} 在 {rec.Location} 进入 {rec.Stage}。");
			return;
		}
	}

	private readonly record struct ConflictCandidate(string NpcA, string NpcB, float Friction, float Strain, bool FromMarriage, string Standing, float Score);

	private List<ConflictCandidate> GatherCandidates()
	{
		Dictionary<string, ConflictCandidate> map = new(StringComparer.OrdinalIgnoreCase);

		IReadOnlyList<Couple>? couples = CouplesProvider?.Invoke();
		if (couples != null)
		{
			for (int i = 0; i < couples.Count; i++)
			{
				Couple c = couples[i];
				if (c == null || !string.Equals(c.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (!c.MarriageColdWar && c.HarmonyScore > 38)
				{
					continue;
				}
				if (!IsAdultPairEligible(c.A, c.B))
				{
					continue;
				}
				float marriageStrain = Math.Clamp((65f - c.HarmonyScore) / 65f + (c.MarriageColdWar ? 0.25f : 0f), 0.2f, 1f);
				UpsertCandidate(map, c.A, c.B, 0.35f, marriageStrain, true, "married");
			}
		}

		IReadOnlyList<NpcSocialEdge> edges = _social.Web.Edges;
		for (int i = 0; i < edges.Count; i++)
		{
			NpcSocialEdge e = edges[i];
			if (e == null || !IsAdultPairEligible(e.First, e.Second))
			{
				continue;
			}
			bool tenseStanding = string.Equals(e.Standing, "rivalry", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(e.Standing, "tense", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(e.Standing, "awkward", StringComparison.OrdinalIgnoreCase);
			if (e.Friction < 0.30f && !tenseStanding)
			{
				continue;
			}
			UpsertCandidate(map, e.First, e.Second, e.Friction, 0f, IsMarriedCouple(e.First, e.Second), e.Standing);
		}

		List<Opinion> opinions = _social.Drama.Data.Opinions;
		for (int i = 0; i < opinions.Count; i++)
		{
			Opinion o = opinions[i];
			if (o == null || string.IsNullOrWhiteSpace(o.Who) || string.IsNullOrWhiteSpace(o.About))
			{
				continue;
			}
			if (string.Equals(o.Who, "Farmer", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(o.About, "Farmer", StringComparison.OrdinalIgnoreCase)
				|| !IsAdultPairEligible(o.Who, o.About))
			{
				continue;
			}
			float strain = Math.Clamp(o.Annoyance + o.Doubt * 0.55f, 0f, 1f);
			if (strain < 0.32f)
			{
				continue;
			}
			NpcSocialEdge? edge = _social.Web.Find(o.Who, o.About);
			UpsertCandidate(map, o.Who, o.About, edge?.Friction ?? 0.25f, strain, IsMarriedCouple(o.Who, o.About), edge?.Standing ?? "");
		}

		return map.Values.OrderByDescending(c => c.Score).ToList();
	}

	private static void UpsertCandidate(Dictionary<string, ConflictCandidate> map, string a, string b, float friction, float strain, bool fromMarriage, string standing)
	{
		string key = SocialWeb.PairKey(a, b);
		if (map.TryGetValue(key, out ConflictCandidate existing))
		{
			float f = Math.Max(existing.Friction, friction);
			float s = Math.Max(existing.Strain, strain);
			bool m = existing.FromMarriage || fromMarriage;
			string st = string.IsNullOrWhiteSpace(existing.Standing) ? standing : existing.Standing;
			map[key] = new ConflictCandidate(existing.NpcA, existing.NpcB, f, s, m, st, f + s + (m ? 0.25f : 0f));
			return;
		}
		string first = string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? a.Trim() : b.Trim();
		string second = string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0 ? b.Trim() : a.Trim();
		map[key] = new ConflictCandidate(first, second, friction, strain, fromMarriage, standing, friction + strain + (fromMarriage ? 0.25f : 0f));
	}

	private void SeedColdWarsFromState(TownConflictBook book, int today)
	{
		var candidates = GatherCandidates();
		bool dirty = false;
		foreach (var cand in candidates.Take(4))
		{
			if (book.HasActivePair(cand.NpcA, cand.NpcB))
			{
				continue;
			}
			string stage = NpcConflictRules.ComputeEscalationStage(cand.Friction, cand.Strain, cand.FromMarriage, cand.Standing);
			if (string.Equals(stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				dirty |= EnsureColdWarRecorded(book, cand, today, Game1.timeOfDay);
			}
		}
		if (dirty)
		{
			MarkAndCommitBook();
		}
	}

	private static bool EnsureColdWarRecorded(TownConflictBook book, ConflictCandidate cand, int today, int timeOfDay)
	{
		if (book.HasActivePair(cand.NpcA, cand.NpcB))
		{
			return false;
		}
		book.Active.Add(new NpcConflictRecord
		{
			Id = $"conflict_{today}_{book.NextSeq++}",
			NpcA = cand.NpcA,
			NpcB = cand.NpcB,
			Stage = ConflictStages.ColdWar,
			Reason = BuildReason(cand),
			StartedDay = today,
			StartedTime = timeOfDay,
			Intensity = Math.Clamp(Math.Max(cand.Friction, cand.Strain), 0.25f, 0.55f),
			FromMarriage = cand.FromMarriage
		});
		return true;
	}

	private static string BuildReason(ConflictCandidate cand) => cand.FromMarriage
		? "婚后家务与日常琐事积攒了不少怨气"
		: string.Equals(cand.Standing, "rivalry", StringComparison.OrdinalIgnoreCase)
			? "宿怨再起，双方互不相让"
			: "彼此积累的不满与误会骤然升级";

	private bool TryAcquirePairHold(string conflictId, string npcA, string npcB, out string? blockedBy)
	{
		if (NpcBusy.PriorityOf(npcA) >= NpcBusyPriority.Brawl)
		{
			blockedBy = NpcBusy.Why(npcA);
			return false;
		}
		if (NpcBusy.PriorityOf(npcB) >= NpcBusyPriority.Brawl)
		{
			blockedBy = NpcBusy.Why(npcB);
			return false;
		}
		if (!NpcBusy.TryHold(npcA, ConflictOwner, NpcBusyPriority.Brawl, () => ReleaseConflict(conflictId, preempted: true)))
		{
			blockedBy = NpcBusy.Why(npcA);
			return false;
		}
		if (!NpcBusy.TryHold(npcB, ConflictOwner, NpcBusyPriority.Brawl, () => ReleaseConflict(conflictId, preempted: true)))
		{
			blockedBy = NpcBusy.Why(npcB);
			NpcBusy.Release(npcA, ConflictOwner);
			return false;
		}
		blockedBy = null;
		return true;
	}

	private void CleanupStaleBookRecords(TownConflictBook book)
	{
		if (book.Active == null || book.Active.Count == 0)
		{
			return;
		}
		bool dirty = false;

		for (int i = book.Active.Count - 1; i >= 0; i--)
		{
			NpcConflictRecord rec = book.Active[i];
			if (rec == null)
			{
				book.Active.RemoveAt(i);
				dirty = true;
				continue;
			}
			if (!string.Equals(rec.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				if (!string.IsNullOrWhiteSpace(rec.Id) && _sessions.ContainsKey(rec.Id))
				{
					continue;
				}
				if (string.IsNullOrWhiteSpace(rec.InterventionOutcome))
				{
					rec.InterventionOutcome = "两人争执了一阵后各自散去，心里仍留着几分芥蒂。";
				}
				NpcConflictRules.AppendHistory(book, rec);
				dirty = true;
			}
		}

		dirty |= CleanupStaleColdWars(book);

		if (dirty)
		{
			MarkAndCommitBook();
		}
	}

	private bool CleanupStaleColdWars(TownConflictBook book)
	{
		if (book.Active == null || book.Active.Count == 0)
		{
			return false;
		}
		IReadOnlyList<Couple>? couples = CouplesProvider?.Invoke();
		if (couples == null)
		{
			return false;
		}

		bool dirty = false;
		for (int i = book.Active.Count - 1; i >= 0; i--)
		{
			NpcConflictRecord rec = book.Active[i];
			if (rec == null || !string.Equals(rec.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			Couple? matched = FindCouplePair(couples, rec.NpcA, rec.NpcB);
			bool staleColdWar = matched != null
				&& string.Equals(matched.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase)
				&& !matched.MarriageColdWar;
			if (!staleColdWar && rec.FromMarriage && (matched == null || !string.Equals(matched.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase)))
			{
				staleColdWar = true;
			}
			if (staleColdWar)
			{
				rec.Stage = ConflictStages.Resolved;
				rec.ResolvedDay = Today;
				if (string.IsNullOrWhiteSpace(rec.InterventionOutcome))
				{
					rec.InterventionOutcome = "夫妻间的冷战已经慢慢融冰。";
				}
				NpcConflictRules.AppendHistory(book, rec);
				dirty = true;
			}
		}
		return dirty;
	}

	private static Couple? FindCouplePair(IReadOnlyList<Couple> couples, string a, string b)
	{
		for (int i = 0; i < couples.Count; i++)
		{
			Couple c = couples[i];
			if (c != null && c.Has(a) && c.Has(b))
			{
				return c;
			}
		}
		return null;
	}

	private void ReleaseExistingConflictsFor(string npcName)
	{
		if (Book is { } book)
		{
			foreach (NpcConflictRecord rec in book.Active.Where(r => r != null && r.Involves(npcName)).ToList())
			{
				ReleaseConflict(rec.Id, preempted: true);
			}
		}
		foreach (ActiveSession s in _sessions.Values.Where(s =>
			string.Equals(s.NpcA, npcName, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(s.NpcB, npcName, StringComparison.OrdinalIgnoreCase)).ToList())
		{
			ReleaseConflict(s.ConflictId, preempted: true);
		}
	}

	private void ExpireElapsedSessions(int nowTime)
	{
		int today = Today;
		foreach (ActiveSession s in _sessions.Values.ToList())
		{
			if (s.StartedDay != today || ElapsedInGameMinutes(s.StartedTime, nowTime) >= s.DurationMinutes)
			{
				ReleaseConflict(s.ConflictId, preempted: false);
			}
		}
	}

	private void ReleaseAllHolds(bool archiveActiveInWorld, string? note = null)
	{
		if (archiveActiveInWorld)
		{
			foreach (string id in _sessions.Keys.ToList())
			{
				ReleaseConflict(id, preempted: false, note);
			}
		}
		else
		{
			_sessions.Clear();
		}
		NpcBusy.ReleaseAll(ConflictOwner);
	}

	private void ReleaseLeaseOnly(string conflictId, string npcA, string npcB)
	{
		_sessions.Remove(conflictId);
		ReleaseNpcHold(npcA);
		ReleaseNpcHold(npcB);
	}

	private static void ReleaseNpcHold(string npc)
	{
		if (!string.IsNullOrWhiteSpace(npc))
		{
			NpcBusy.Release(npc, ConflictOwner);
		}
	}

	private void ApplyFriendshipDelta(string npc, float deltaPoints)
	{
		int delta = (int)MathF.Round(deltaPoints);
		if (delta == 0 || Game1.player == null || string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		Relationships.ChangeFriendship(Game1.player, npc, delta);
	}

	private void ApplySocialWebDelta(NpcConflictRecord rec, InterventionDelta delta, GameDate date)
	{
		NpcSocialEdge? existing = _social.Web.Find(rec.NpcA, rec.NpcB);
		float beforeFriction = existing?.Friction ?? 0.35f;
		float beforeLiking = existing?.Liking ?? 0.35f;

		string tone = delta.ClearsColdWar ? "sweet" : "tense";
		NpcSocialMoment moment = SocialWeb.Direct(rec.NpcA, rec.NpcB, string.IsNullOrWhiteSpace(rec.Location) ? "Town" : rec.Location, "npc_conflict", tone, delta.Summary, false, date);
		_social.Web.Apply(moment);

		NpcSocialEdge? edge = _social.Web.Find(rec.NpcA, rec.NpcB);
		if (edge != null)
		{
			edge.Friction = Math.Clamp(beforeFriction + delta.FrictionDelta, 0f, 1f);
			edge.Liking = Math.Clamp(beforeLiking + (delta.ClearsColdWar ? 0.08f : -0.05f), 0f, 1f);
			edge.Standing = SocialWeb.Classify(edge);
			_store()?.MarkDirty(SocialWeb.Path);
		}
	}

	private void ApplySocialDramaDelta(string npcA, string npcB, InterventionDelta delta, int today)
	{
		DramaState drama = _social.Drama.Data;
		bool changed = false;
		changed |= AdjustOpinionPair(drama, npcA, npcB, delta, today);
		changed |= AdjustOpinionPair(drama, npcB, npcA, delta, today);
		if (changed)
		{
			_store()?.MarkDirty(SocialDrama.Path);
		}
	}

	private static bool AdjustOpinionPair(DramaState drama, string holder, string target, InterventionDelta delta, int today)
	{
		Opinion? o = drama.Opinions.FirstOrDefault(x => DramaRules.Same(x.Who, holder) && DramaRules.Same(x.About, target));
		if (o == null)
		{
			if (delta.StrainDelta <= 0f)
			{
				return false;
			}
			o = OpinionRules.Fresh(holder, target);
			drama.Opinions.Add(o);
		}
		o.Annoyance = DramaRules.Clamp01(o.Annoyance + delta.StrainDelta);
		o.Doubt = DramaRules.Clamp01(o.Doubt + delta.StrainDelta * 0.6f);
		if (delta.ClearsColdWar)
		{
			o.Faith = DramaRules.Clamp01(o.Faith + 0.08f);
		}
		o.Attitude = OpinionRules.Classify(o);
		o.MovedOn = today;
		return true;
	}

	private void EmitStartBubbles(NPC? a, NPC? b, string stage)
	{
		bool brawl = string.Equals(stage, ConflictStages.Brawl, StringComparison.OrdinalIgnoreCase);
		if (a != null)
		{
			NpcSpeech.Say(a, brawl
				? Tr.Get("conflict.start.brawlA", "你别太过分了！")
				: Tr.Get("conflict.start.quarrelA", "这件事我可忍你很久了！"), 3200);
		}
		if (b != null)
		{
			NpcSpeech.Say(b, brawl
				? Tr.Get("conflict.start.brawlB", "谁怕谁啊，有本事再说一遍！")
				: Tr.Get("conflict.start.quarrelB", "先看看你自己吧！"), 3200);
		}
	}

	private void EmitOutcomeBubbles(NPC? a, NPC? b, string kind)
	{
		switch (kind)
		{
			case InterventionKinds.Mediate:
				if (a != null) NpcSpeech.Say(a, Tr.Get("conflict.end.mediateA", "好吧……看在你的面子上，先消消气。"), 3200);
				if (b != null) NpcSpeech.Say(b, Tr.Get("conflict.end.mediateB", "呼……刚才是我太冲动了。"), 3200);
				break;
			case InterventionKinds.SideA:
				if (a != null) NpcSpeech.Say(a, Tr.Get("conflict.end.sideWin", "还是你明事理！"), 3000);
				if (b != null) NpcSpeech.Say(b, Tr.Get("conflict.end.sideLose", "哼，你们俩一起针对我是吧？"), 3200);
				break;
			case InterventionKinds.SideB:
				if (a != null) NpcSpeech.Say(a, Tr.Get("conflict.end.sideLose", "哼，你们俩一起针对我是吧？"), 3200);
				if (b != null) NpcSpeech.Say(b, Tr.Get("conflict.end.sideWin", "还是你明事理！"), 3000);
				break;
			default:
				if (a != null) NpcSpeech.Say(a, Tr.Get("conflict.end.watch", "看什么看，这事没完！"), 3000);
				break;
		}
	}

	private bool IsMarriedCouple(string a, string b)
	{
		IReadOnlyList<Couple>? couples = CouplesProvider?.Invoke();
		if (couples == null)
		{
			return false;
		}
		for (int i = 0; i < couples.Count; i++)
		{
			Couple c = couples[i];
			if (c != null && string.Equals(c.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase) && c.Has(a) && c.Has(b))
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsAdultPairEligible(string a, string b)
	{
		if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (ChildSafety.IsListed(a) || ChildSafety.IsListed(b))
		{
			return false;
		}
		NPC? na = Game1.getCharacterFromName(a);
		NPC? nb = Game1.getCharacterFromName(b);
		if (ChildSafety.IsChild(a, na?.Age) || ChildSafety.IsChild(b, nb?.Age))
		{
			return false;
		}
		return !NpcBusy.IsStandIn(na) && !NpcBusy.IsStandIn(nb);
	}

	private static bool CanStageLivePair(NPC? a, NPC? b, out GameLocation? location)
	{
		location = null;
		if (a == null || b == null || a.IsInvisible || b.IsInvisible || a.isSleeping.Value || b.isSleeping.Value)
		{
			return false;
		}
		GameLocation? loc = a.currentLocation;
		if (loc == null || loc != b.currentLocation)
		{
			return false;
		}
		if (loc.currentEvent != null || loc.IsFarm || string.Equals(loc.NameOrUniqueName, "FarmHouse", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if ((loc.Name ?? "").Contains("Temp", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		location = loc;
		return true;
	}

	private bool ResolveDemoSpot(out GameLocation? targetLoc, out Point tileA, out Point tileB, out bool horizontal)
	{
		GameLocation? current = Game1.currentLocation;
		if (current != null && current.currentEvent == null && !(current.Name ?? "").Contains("Temp", StringComparison.OrdinalIgnoreCase) && Game1.player != null)
		{
			Point anchor = new(Game1.player.TilePoint.X + 2, Game1.player.TilePoint.Y);
			if (TryFindPairSpots(current, anchor, Game1.player.TilePoint, out tileA, out tileB, out horizontal))
			{
				targetLoc = current;
				return true;
			}
		}
		GameLocation? town = Game1.getLocationFromName("Town");
		if (town != null)
		{
			Point townCenter = new(28, 67);
			Point playerTile = current == town && Game1.player != null ? Game1.player.TilePoint : new Point(-100, -100);
			if (TryFindPairSpots(town, townCenter, playerTile, out tileA, out tileB, out horizontal))
			{
				targetLoc = town;
				return true;
			}
		}
		targetLoc = null;
		tileA = Point.Zero;
		tileB = Point.Zero;
		horizontal = true;
		return false;
	}

	private static bool TryFindPairSpots(GameLocation loc, Point anchor, Point avoidTile, out Point tileA, out Point tileB, out bool horizontal)
	{
		for (int radius = 0; radius <= 6; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					Point pA = new(anchor.X + dx, anchor.Y + dy);
					Point pRight = new(pA.X + 1, pA.Y);
					if (pA != avoidTile && pRight != avoidTile && IsClearStandTile(loc, pA) && IsClearStandTile(loc, pRight))
					{
						tileA = pA;
						tileB = pRight;
						horizontal = true;
						return true;
					}
					Point pDown = new(pA.X, pA.Y + 1);
					if (pA != avoidTile && pDown != avoidTile && IsClearStandTile(loc, pA) && IsClearStandTile(loc, pDown))
					{
						tileA = pA;
						tileB = pDown;
						horizontal = false;
						return true;
					}
				}
			}
		}
		tileA = anchor;
		tileB = anchor;
		horizontal = true;
		return false;
	}

	private static bool IsClearStandTile(GameLocation loc, Point tile)
	{
		if (tile.X < 0 || tile.Y < 0)
		{
			return false;
		}
		Vector2 v = new(tile.X, tile.Y);
		try
		{
			if (!loc.isTileOnMap(v)
				|| loc.Map?.GetLayer("Back")?.Tiles[tile.X, tile.Y] == null
				|| loc.doesTileHaveProperty(tile.X, tile.Y, "Water", "Back") != null
				|| !loc.isTilePassable(v))
			{
				return false;
			}
			foreach (Warp warp in loc.warps)
			{
				if (warp.X == tile.X && warp.Y == tile.Y)
				{
					return false;
				}
			}
			Rectangle box = new(tile.X * 64, tile.Y * 64, 64, 64);
			return !loc.objects.ContainsKey(v)
				&& loc.getBuildingAt(v) == null
				&& (!loc.terrainFeatures.TryGetValue(v, out TerrainFeature? tf) || tf is Flooring)
				&& !loc.largeTerrainFeatures.Any(f => f.getBoundingBox().Intersects(box));
		}
		catch
		{
			return false;
		}
	}

	private static void PositionCharacter(NPC npc, GameLocation loc, Point tile, int facing)
	{
		npc.IsInvisible = false;
		npc.Halt();
		npc.controller = null;
		npc.temporaryController = null;
		if (npc.currentLocation != loc || npc.TilePoint != tile)
		{
			Game1.warpCharacter(npc, loc.NameOrUniqueName, new Vector2(tile.X, tile.Y));
		}
		npc.faceDirection(facing);
	}

	private static void HoldStillAndFace(NPC npc, int facing)
	{
		npc.Halt();
		npc.controller = null;
		npc.temporaryController = null;
		if (npc.FacingDirection != facing)
		{
			npc.faceDirection(facing);
		}
	}

	private static NPC? FindInLocation(GameLocation loc, string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		for (int i = 0; i < loc.characters.Count; i++)
		{
			NPC c = loc.characters[i];
			if (c != null && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return c;
			}
		}
		return null;
	}

	private void MarkAndCommitBook()
	{
		DocumentStore? store = _store();
		if (store == null)
		{
			return;
		}
		try
		{
			store.MarkDirty(TownConflictBook.Path);
			store.Commit(new[] { TownConflictBook.Path });
		}
		catch (Exception ex)
		{
			_log.Debug($"保存冲突账本时出错：{ex.Message}");
		}
	}

	private static string NormalizeStageForDemo(string? stage) => (stage ?? "").Trim().ToLowerInvariant() switch
	{
		ConflictStages.Quarrel => ConflictStages.Quarrel,
		ConflictStages.ColdWar => ConflictStages.ColdWar,
		_ => ConflictStages.Brawl
	};

	private static int ElapsedInGameMinutes(int startTime, int nowTime)
	{
		int startMin = (startTime / 100) * 60 + (startTime % 100);
		int nowMin = (nowTime / 100) * 60 + (nowTime % 100);
		return Math.Max(0, nowMin - startMin);
	}

	private static int Today => GameState.Today.TotalDays;

	private string ResolveDisplayName(string internalName)
	{
		if (string.IsNullOrWhiteSpace(internalName))
		{
			return internalName ?? "";
		}
		string trimmed = internalName.Trim();
		try
		{
			string? charDisplay = Game1.getCharacterFromName(trimmed)?.displayName;
			if (!string.IsNullOrWhiteSpace(charDisplay))
			{
				return charDisplay;
			}
		}
		catch
		{
			// 游戏世界未加载或测试环境无角色数据时回退到本地化名称映射。
		}
		string mapped = Display(trimmed);
		return !string.IsNullOrWhiteSpace(mapped) ? mapped : trimmed;
	}

	private static string FormatDisplayText(string text, string internalA, string displayA, string internalB, string displayB)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return text ?? "";
		}
		string result = text;
		if ((internalB?.Length ?? 0) > (internalA?.Length ?? 0))
		{
			result = ReplaceNameToken(result, internalB, displayB);
			result = ReplaceNameToken(result, internalA, displayA);
		}
		else
		{
			result = ReplaceNameToken(result, internalA, displayA);
			result = ReplaceNameToken(result, internalB, displayB);
		}
		return result;
	}

	private static string ReplaceNameToken(string text, string? internalName, string? displayName)
	{
		if (string.IsNullOrWhiteSpace(internalName) || string.IsNullOrWhiteSpace(displayName)
			|| string.Equals(internalName, displayName, StringComparison.Ordinal))
		{
			return text;
		}
		return text.Replace(internalName, displayName, StringComparison.OrdinalIgnoreCase);
	}
}
