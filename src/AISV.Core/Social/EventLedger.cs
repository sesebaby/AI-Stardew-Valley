using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AISV.Core.Dialogue;
using AISV.Core.Prompts;
using AISV.Core.Storage;

namespace AISV.Core.Social;

public sealed class EventLedgerEntry
{
	public string Id { get; set; } = "";

	public int Day { get; set; }

	public string Season { get; set; } = "";

	public int Year { get; set; } = 1;

	public int DayOfMonth { get; set; } = 1;

	public string Kind { get; set; } = "talk";

	public string Summary { get; set; } = "";

	public List<string> Participants { get; set; } = new List<string>();

	public List<string> Witnesses { get; set; } = new List<string>();

	public float Importance { get; set; } = 0.5f;

	public bool Pinned { get; set; }

	public int RecallCount { get; set; }

	public int LastRecalledDay { get; set; }
}

public sealed class MemoryCapsule
{
	public string PeriodKey { get; set; } = "";

	public string Npc { get; set; } = "";

	public string Summary { get; set; } = "";

	public List<string> EvidenceIds { get; set; } = new List<string>();

	public int CreatedDay { get; set; }

	public bool Sealed { get; set; }
}

public sealed class PinnedHighlight
{
	public string Id { get; set; } = "";

	public string EntryId { get; set; } = "";

	public string Npc { get; set; } = "";

	public string Kind { get; set; } = "";

	public string Summary { get; set; } = "";

	public int Day { get; set; }

	public string Season { get; set; } = "";

	public int Year { get; set; } = 1;

	public int DayOfMonth { get; set; } = 1;

	public bool IsAuto { get; set; }
}

public sealed class EventLedgerData
{
	public int NextSeq { get; set; } = 1;

	public List<EventLedgerEntry> Entries { get; set; } = new List<EventLedgerEntry>();

	public List<MemoryCapsule> Capsules { get; set; } = new List<MemoryCapsule>();

	public List<PinnedHighlight> Highlights { get; set; } = new List<PinnedHighlight>();
}

public readonly record struct RecallResult(bool Matched, bool CrossSeason, string? EntryId);

public readonly record struct PinResult(bool Success, bool AutoTriggered, bool Full);

public sealed record CompressionBatch(string Npc, string PeriodKey, IReadOnlyList<EventLedgerEntry> Entries);

/// <summary>
/// 城镇事件账本：记录重点互动、基于艾宾浩斯遗忘曲线衰减与复述巩固、高光钉选、季度记忆胶囊封存。
/// </summary>
public sealed class EventLedger
{
	public const string Path = "town/event_ledger.json";

	public const int RetentionWindowDays = 14;

	public const int MaxAutoHighlights = 3;

	public const int MaxManualHighlights = 2;

	public const int MaxHighlightsPerNpc = 5;

	private const int MaxSummaryChars = 120;

	private const int MaxCompressionBatches = 6;

	private static readonly DocumentType<EventLedgerData> Doc = new DocumentType<EventLedgerData>("事件账本", 1, () => new EventLedgerData());

	private static readonly HashSet<string> MilestoneKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"confession", "proposal", "wedding", "child", "wish"
	};

	private static readonly HashSet<char> CjkStopChars = new HashSet<char>
	{
		'的', '了', '着', '过', '在', '是', '我', '你', '他', '她', '它', '们',
		'和', '与', '及', '也', '都', '就', '还', '很', '太', '好', '去', '来',
		'说', '看', '做', '给', '把', '被', '对', '从', '到', '向', '跟', '让',
		'啊', '呢', '吗', '吧', '呀', '哦', '嗯', '嘛', '啦', '么', '个', '这', '那',
		'有', '没', '不', '会', '能', '要', '想', '只', '再', '又', '更', '才', '刚',
		'别', '真', '挺', '呗', '哈', '哇', '哟', '唉', '哼', '哪', '谁'
	};

	private static readonly string[] FramingPhrases =
	{
		"回应「", "说道「", "说「", "「", "」", "『", "』", "：", ":", "“", "”"
	};

	private static readonly string[] ConversationalCjkStopPhrases =
	{
		"早上好", "晚上好", "吃晚饭", "没关系", "别太累", "注意休息",
		"真不错", "天气真", "农场里", "怎么样", "谢谢你"
	};

	private const int MinLatinLen = 5;

	private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"我们", "你们", "他们", "她们", "自己", "什么", "怎么", "为什么", "因为", "所以",
		"但是", "不过", "还是", "或者", "今天", "昨天", "明天", "现在", "时候", "地方",
		"东西", "事情", "农夫", "村民", "镇上", "山谷", "鹈鹕", "真的", "其实", "应该",
		"可以", "已经", "没有", "不是", "这个", "那个", "这样", "那样", "一起", "一直",
		"有点", "一点", "觉得", "感觉", "知道", "喜欢", "开心", "高兴", "说话", "聊天",
		"朋友", "春天", "夏天", "秋天", "冬天", "记得", "上次", "那天", "最近", "刚才",
		"早上好", "晚上好", "吃晚饭", "没关系", "别太累", "注意休息", "真不错", "天气真",
		"农场里", "怎么样", "谢谢你", "晚安", "再见",
		"that", "this", "with", "from", "they", "them", "their", "have", "been", "were",
		"what", "when", "where", "which", "there", "about", "would", "could", "should",
		"really", "today", "yesterday", "tomorrow", "farmer", "villager", "pelican", "town", "valley",
		"spring", "summer", "fall", "winter", "said", "talk", "talked", "remember",
		"good", "nice", "hope", "like", "time", "work", "home", "feel", "rain", "well", "sure", "hello", "thanks"
	};

	private readonly Func<DocumentStore?> _store;

	private readonly object _sync = new object();

	public EventLedger(Func<DocumentStore?> store)
	{
		_store = store;
	}

	/// <summary>艾宾浩斯保持度 R = 0.5 ^ (age / (halfLife * stability))，每次复述提供 +15% 稳定度（上限 20 次）。</summary>
	public static float Retention(EventLedgerEntry e, int today)
	{
		float halfLife = 3.5f + Math.Clamp(e.Importance, 0.1f, 1f) * 10.5f;
		float stability = 1f + 0.15f * Math.Min(Math.Max(0, e.RecallCount), 20);
		int age = Math.Max(0, today - e.Day);
		return MathF.Pow(0.5f, age / (halfLife * stability));
	}

	/// <summary>记录一条事件；同日同类型同摘要去重，里程碑自动钉选高光。</summary>
	public EventLedgerEntry? Record(string kind, string summary, IEnumerable<string> participants, IEnumerable<string>? witnesses, GameDate date, float importance = 0.5f, bool autoPinMilestone = false)
	{
		string cleanSummary = CleanSummary(summary);
		if (cleanSummary.Length == 0)
		{
			return null;
		}
		string cleanKind = string.IsNullOrWhiteSpace(kind) ? "talk" : kind.Trim().ToLowerInvariant();
		int totalDay = date.TotalDays;
		string season = NormalizeSeason(date.Season);
		int year = Math.Max(1, date.Year);
		int dayOfMonth = Math.Clamp(date.Day, 1, 28);
		List<string> partList = CleanNames(participants);
		HashSet<string> partSet = new HashSet<string>(partList, StringComparer.OrdinalIgnoreCase);
		List<string> witList = CleanNames(witnesses).Where(w => !partSet.Contains(w)).ToList();

		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return null;
			}
			EventLedgerEntry? duplicate = data.Entries.FirstOrDefault(e =>
				e.Day == totalDay
				&& string.Equals(e.Kind, cleanKind, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(e.Summary, cleanSummary, StringComparison.Ordinal));
			if (duplicate != null)
			{
				if (string.Equals(cleanKind, "festival", StringComparison.OrdinalIgnoreCase))
				{
					bool merged = false;
					duplicate.Participants ??= new List<string>();
					duplicate.Witnesses ??= new List<string>();
					HashSet<string> existingParticipants = new HashSet<string>(duplicate.Participants, StringComparer.OrdinalIgnoreCase);
					foreach (string p in partList)
					{
						if (existingParticipants.Add(p))
						{
							duplicate.Participants.Add(p);
							merged = true;
						}
					}
					if (duplicate.Witnesses.RemoveAll(w => existingParticipants.Contains(w)) > 0)
					{
						merged = true;
					}
					HashSet<string> existingWitnesses = new HashSet<string>(duplicate.Witnesses, StringComparer.OrdinalIgnoreCase);
					foreach (string w in witList)
					{
						if (!existingParticipants.Contains(w) && existingWitnesses.Add(w))
						{
							duplicate.Witnesses.Add(w);
							merged = true;
						}
					}
					if (merged)
					{
						Touch();
					}
				}
				return duplicate;
			}
			int seq = Math.Max(1, data.NextSeq);
			data.NextSeq = seq + 1;
			EventLedgerEntry entry = new EventLedgerEntry
			{
				Id = $"ev_{totalDay}_{seq:D2}",
				Day = totalDay,
				Season = season,
				Year = year,
				DayOfMonth = dayOfMonth,
				Kind = cleanKind,
				Summary = cleanSummary,
				Participants = partList,
				Witnesses = witList,
				Importance = Math.Clamp(importance, 0.1f, 1f),
				Pinned = false,
				RecallCount = 0,
				LastRecalledDay = 0
			};
			data.Entries.Add(entry);

			if (autoPinMilestone || MilestoneKinds.Contains(cleanKind))
			{
				foreach (string npc in partList)
				{
					if (TryAddHighlight(data, npc, entry, isAuto: true))
					{
						entry.Pinned = true;
					}
				}
			}

			Touch();
			return entry;
		}
	}

	/// <summary>手动钉选事件为该村民的高光回忆（每名村民最多 2 个手动、5 个总高光）。</summary>
	public PinResult PinManual(string npc, string entryId)
	{
		string cleanNpc = (npc ?? "").Trim();
		string cleanId = (entryId ?? "").Trim();
		if (cleanNpc.Length == 0 || cleanId.Length == 0)
		{
			return new PinResult(false, false, false);
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return new PinResult(false, false, false);
			}
			EventLedgerEntry? entry = data.Entries.FirstOrDefault(e => string.Equals(e.Id, cleanId, StringComparison.OrdinalIgnoreCase));
			if (entry == null || !Involves(entry, cleanNpc))
			{
				return new PinResult(false, false, false);
			}
			PinnedHighlight? existing = data.Highlights.FirstOrDefault(h =>
				string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(h.EntryId, entry.Id, StringComparison.OrdinalIgnoreCase));
			if (existing != null)
			{
				if (!entry.Pinned)
				{
					entry.Pinned = true;
					Touch();
				}
				return new PinResult(true, existing.IsAuto, false);
			}
			List<PinnedHighlight> npcHighlights = data.Highlights
				.Where(h => string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase))
				.ToList();
			int manualCount = npcHighlights.Count(h => !h.IsAuto);
			if (npcHighlights.Count >= MaxHighlightsPerNpc || manualCount >= MaxManualHighlights)
			{
				return new PinResult(false, false, true);
			}
			TryAddHighlight(data, cleanNpc, entry, isAuto: false);
			entry.Pinned = true;
			Touch();
			return new PinResult(true, false, false);
		}
	}

	/// <summary>取消高光钉选；若没有其他高光指向同一事件，则把事件的 Pinned 复位为 false。</summary>
	public bool Unpin(string npc, string highlightIdOrEntryId)
	{
		string cleanNpc = (npc ?? "").Trim();
		string target = (highlightIdOrEntryId ?? "").Trim();
		if (cleanNpc.Length == 0 || target.Length == 0)
		{
			return false;
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return false;
			}
			List<PinnedHighlight> removed = data.Highlights.Where(h =>
				string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase)
				&& (string.Equals(h.Id, target, StringComparison.OrdinalIgnoreCase) || string.Equals(h.EntryId, target, StringComparison.OrdinalIgnoreCase)))
				.ToList();
			if (removed.Count == 0)
			{
				return false;
			}
			foreach (PinnedHighlight h in removed)
			{
				data.Highlights.Remove(h);
			}
			foreach (string entryId in removed.Select(h => h.EntryId).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				bool stillPinned = data.Highlights.Any(h => string.Equals(h.EntryId, entryId, StringComparison.OrdinalIgnoreCase));
				if (!stillPinned)
				{
					EventLedgerEntry? entry = data.Entries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
					if (entry != null)
					{
						entry.Pinned = false;
					}
				}
			}
			Touch();
			return true;
		}
	}

	public IReadOnlyList<PinnedHighlight> HighlightsOf(string npc)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0)
		{
			return Array.Empty<PinnedHighlight>();
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return Array.Empty<PinnedHighlight>();
			}
			return data.Highlights
				.Where(h => string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase))
				.OrderBy(h => h.Day)
				.ThenBy(h => h.Id, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}

	public IReadOnlyList<EventLedgerEntry> RecentForNpc(string npc)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0)
		{
			return Array.Empty<EventLedgerEntry>();
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return Array.Empty<EventLedgerEntry>();
			}
			return data.Entries
				.Where(e => Involves(e, cleanNpc))
				.OrderByDescending(e => e.Day)
				.ThenByDescending(e => e.Id, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}

	public IReadOnlyList<EventLedgerEntry> RecentForNpc(string npc, int today, int windowDays = RetentionWindowDays)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0)
		{
			return Array.Empty<EventLedgerEntry>();
		}
		int minDay = today - Math.Max(0, windowDays);
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return Array.Empty<EventLedgerEntry>();
			}
			return data.Entries
				.Where(e => Involves(e, cleanNpc) && ((e.Day >= minDay && e.Day <= today) || (e.Pinned && e.Day <= today)))
				.OrderByDescending(e => e.Day)
				.ThenByDescending(e => e.Id, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}

	public IReadOnlyList<MemoryCapsule> CapsulesOf(string npc)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0)
		{
			return Array.Empty<MemoryCapsule>();
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return Array.Empty<MemoryCapsule>();
			}
			return data.Capsules
				.Where(c => string.Equals(c.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(c => c.CreatedDay)
				.ThenByDescending(c => c.PeriodKey, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}

	/// <summary>按权重投影某位村民的近期重点事件、高光与封存胶囊到对话提示词。</summary>
	public string ProjectForNpc(string npc, int today, int maxEntries = 6, int maxChars = 750)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0 || maxChars <= 0)
		{
			return "";
		}
		List<EventLedgerEntry> picked;
		List<MemoryCapsule> capsules;
		List<PinnedHighlight> highlights;
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return "";
			}
			int minDay = today - RetentionWindowDays;
			picked = data.Entries
				.Where(e => Involves(e, cleanNpc) && ((e.Day >= minDay && e.Day <= today) || (e.Pinned && e.Day <= today)))
				.Select(e => (Entry: e, Score: ScoreEntry(e, cleanNpc, today)))
				.OrderByDescending(x => x.Score)
				.ThenByDescending(x => x.Entry.Day)
				.Take(Math.Max(0, maxEntries))
				.Select(x => x.Entry)
				.ToList();

			capsules = data.Capsules
				.Where(c => c.Sealed && string.Equals(c.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(c => c.CreatedDay)
				.Take(2)
				.ToList();

			HashSet<string> shownIds = new HashSet<string>(picked.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
			highlights = data.Highlights
				.Where(h => string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase) && !shownIds.Contains(h.EntryId))
				.OrderBy(h => h.Day)
				.ToList();
		}

		if (picked.Count == 0 && capsules.Count == 0 && highlights.Count == 0)
		{
			return "";
		}

		StringBuilder sb = new StringBuilder();
		AppendLineWithinCap(sb, "〔近期与重点经历〕", maxChars);
		foreach (EventLedgerEntry e in picked)
		{
			string line = $"[{e.Id}] Y{e.Year} {HistoryFormatter.SeasonName(e.Season)} {e.DayOfMonth} ({e.Kind}): {e.Summary}";
			if (!AppendLineWithinCap(sb, line, maxChars))
			{
				break;
			}
		}
		foreach (PinnedHighlight h in highlights)
		{
			string line = $"[高光] Y{h.Year} {HistoryFormatter.SeasonName(h.Season)} {h.DayOfMonth} ({h.Kind}): {h.Summary}";
			if (!AppendLineWithinCap(sb, line, maxChars))
			{
				break;
			}
		}
		foreach (MemoryCapsule c in capsules)
		{
			string line = $"[封存 {c.PeriodKey}] {c.Summary}";
			if (!AppendLineWithinCap(sb, line, maxChars))
			{
				break;
			}
		}
		string result = sb.ToString().TrimEnd();
		return result.Length <= maxChars ? result : PromptText.Truncate(result, maxChars);
	}

	/// <summary>检测村民回复是否主动提到了过往事件或封存胶囊，命中则提高记忆稳定度。</summary>
	public RecallResult NoteRecall(string npc, string replyText, GameDate today)
	{
		string cleanNpc = (npc ?? "").Trim();
		if (cleanNpc.Length == 0 || string.IsNullOrWhiteSpace(replyText))
		{
			return new RecallResult(false, false, null);
		}
		int todayDays = today.TotalDays;
		string todaySeason = NormalizeSeason(today.Season);
		int todayYear = Math.Max(1, today.Year);
		TextSignals replySignals = ExtractSignals(replyText, cleanNpc);
		if (replySignals.IsEmpty)
		{
			return new RecallResult(false, false, null);
		}

		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return new RecallResult(false, false, null);
			}

			EventLedgerEntry? bestEntry = null;
			int bestScore = 0;
			foreach (EventLedgerEntry e in data.Entries.Where(e => Involves(e, cleanNpc) && e.Day < todayDays).OrderByDescending(e => e.Pinned).ThenByDescending(e => e.Day))
			{
				int matchScore = MatchScore(replySignals, ExtractSignals(e.Summary, cleanNpc));
				if (matchScore > bestScore)
				{
					bestScore = matchScore;
					bestEntry = e;
				}
			}
			if (bestEntry != null)
			{
				bestEntry.RecallCount++;
				bestEntry.LastRecalledDay = todayDays;
				Touch();
				bool sameSeasonYear = bestEntry.Year == todayYear && string.Equals(NormalizeSeason(bestEntry.Season), todaySeason, StringComparison.OrdinalIgnoreCase);
				bool crossSeason = !sameSeasonYear || (todayDays - bestEntry.Day >= 28);
				return new RecallResult(true, crossSeason, bestEntry.Id);
			}

			foreach (PinnedHighlight h in data.Highlights.Where(h => string.Equals(h.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase) && h.Day < todayDays))
			{
				if (MatchScore(replySignals, ExtractSignals(h.Summary, cleanNpc)) > 0)
				{
					bool sameSeasonYear = h.Year == todayYear && string.Equals(NormalizeSeason(h.Season), todaySeason, StringComparison.OrdinalIgnoreCase);
					bool crossSeason = !sameSeasonYear || (todayDays - h.Day >= 28);
					return new RecallResult(true, crossSeason, h.EntryId);
				}
			}

			foreach (MemoryCapsule c in data.Capsules.Where(c => c.Sealed && string.Equals(c.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.CreatedDay))
			{
				if (MatchScore(replySignals, ExtractSignals(c.Summary, cleanNpc)) > 0)
				{
					bool boosted = false;
					foreach (string evId in c.EvidenceIds)
					{
						EventLedgerEntry? ev = data.Entries.FirstOrDefault(e => string.Equals(e.Id, evId, StringComparison.OrdinalIgnoreCase));
						if (ev != null)
						{
							ev.RecallCount++;
							ev.LastRecalledDay = todayDays;
							boosted = true;
						}
					}
					if (boosted)
					{
						Touch();
					}
					string todayPeriod = $"Y{todayYear}-{todaySeason}";
					bool crossSeason = !string.Equals((c.PeriodKey ?? "").Trim(), todayPeriod, StringComparison.OrdinalIgnoreCase)
						|| (todayDays - c.CreatedDay >= 28);
					return new RecallResult(true, crossSeason, c.EvidenceIds.FirstOrDefault() ?? c.PeriodKey);
				}
			}

			return new RecallResult(false, false, null);
		}
	}

	/// <summary>收集超过 14 天、未钉选、尚未生成封存胶囊的跨期记忆批次（每次最多 6 批）。</summary>
	public IReadOnlyList<CompressionBatch> CollectCompressionCandidates(GameDate today)
	{
		int todayDays = today.TotalDays;
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return Array.Empty<CompressionBatch>();
			}
			HashSet<(string Npc, string PeriodKey)> sealedKeys = new HashSet<(string, string)>(
				data.Capsules
					.Where(c => c.Sealed)
					.Select(c => (c.Npc.Trim().ToLowerInvariant(), c.PeriodKey.Trim().ToLowerInvariant())));

			Dictionary<(string NpcKey, string PeriodKey), (string Npc, string Period, List<EventLedgerEntry> List)> groups = new();
			foreach (EventLedgerEntry e in data.Entries)
			{
				if (e.Pinned || todayDays - e.Day <= RetentionWindowDays)
				{
					continue;
				}
				string period = PeriodKeyFor(e);
				foreach (string npc in e.Participants.Concat(e.Witnesses).Distinct(StringComparer.OrdinalIgnoreCase))
				{
					if (string.IsNullOrWhiteSpace(npc))
					{
						continue;
					}
					string cleanNpc = npc.Trim();
					(string, string) sealedKey = (cleanNpc.ToLowerInvariant(), period.ToLowerInvariant());
					if (sealedKeys.Contains(sealedKey))
					{
						continue;
					}
					if (!groups.TryGetValue(sealedKey, out var bucket))
					{
						bucket = (cleanNpc, period, new List<EventLedgerEntry>());
						groups[sealedKey] = bucket;
					}
					bucket.List.Add(e);
				}
			}

			return groups.Values
				.Where(g => g.List.Count >= 2)
				.OrderBy(g => g.List.Min(e => e.Day))
				.ThenByDescending(g => g.List.Count)
				.Take(MaxCompressionBatches)
				.Select(g => new CompressionBatch(g.Npc, g.Period, g.List.OrderBy(e => e.Day).ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase).ToList()))
				.ToList();
		}
	}

	/// <summary>校验证据编号并封存季度记忆胶囊；已封存胶囊严格只读，无效证据或空摘要拒绝写入。</summary>
	public bool VerifyAndSealCapsule(string npc, string periodKey, string summary, IReadOnlyList<string> evidenceIds, int today)
	{
		string cleanNpc = (npc ?? "").Trim();
		string cleanPeriod = (periodKey ?? "").Trim();
		string cleanSummary = CleanSummary(summary, 240);
		if (cleanNpc.Length == 0 || cleanPeriod.Length == 0 || cleanSummary.Length == 0 || evidenceIds == null || evidenceIds.Count == 0)
		{
			return false;
		}
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return false;
			}
			bool alreadySealed = data.Capsules.Any(c =>
				c.Sealed
				&& string.Equals(c.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(c.PeriodKey, cleanPeriod, StringComparison.OrdinalIgnoreCase));
			if (alreadySealed)
			{
				return false;
			}
			Dictionary<string, EventLedgerEntry> validMap = new Dictionary<string, EventLedgerEntry>(StringComparer.OrdinalIgnoreCase);
			foreach (EventLedgerEntry e in data.Entries)
			{
				if (!string.IsNullOrWhiteSpace(e.Id)
					&& Involves(e, cleanNpc)
					&& string.Equals(PeriodKeyFor(e), cleanPeriod, StringComparison.OrdinalIgnoreCase))
				{
					validMap.TryAdd(e.Id, e);
				}
			}

			List<string> verifiedIds = new List<string>();
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string rawId in evidenceIds)
			{
				string id = (rawId ?? "").Trim();
				if (id.Length > 0 && validMap.TryGetValue(id, out EventLedgerEntry? matched) && seen.Add(matched.Id))
				{
					verifiedIds.Add(matched.Id);
				}
			}
			if (verifiedIds.Count == 0)
			{
				return false;
			}
			data.Capsules.RemoveAll(c =>
				!c.Sealed
				&& string.Equals(c.Npc, cleanNpc, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(c.PeriodKey, cleanPeriod, StringComparison.OrdinalIgnoreCase));

			data.Capsules.Add(new MemoryCapsule
			{
				PeriodKey = cleanPeriod,
				Npc = cleanNpc,
				Summary = cleanSummary,
				EvidenceIds = verifiedIds,
				CreatedDay = today,
				Sealed = true
			});
			Touch();
			return true;
		}
	}

	/// <summary>清理超过遗忘阈值（Retention &lt; 0.12）的未钉选旧事件。</summary>
	public int PruneExpired(int today)
	{
		lock (_sync)
		{
			EventLedgerData? data = Data();
			if (data == null)
			{
				return 0;
			}
			HashSet<(string Npc, string Period)> sealedKeys = new HashSet<(string, string)>(
				data.Capsules
					.Where(c => c.Sealed)
					.Select(c => (c.Npc.Trim().ToLowerInvariant(), c.PeriodKey.Trim().ToLowerInvariant())));
			HashSet<string> sealedEvidenceIds = new HashSet<string>(
				data.Capsules
					.Where(c => c.Sealed)
					.SelectMany(c => c.EvidenceIds ?? Enumerable.Empty<string>())
					.Where(id => !string.IsNullOrWhiteSpace(id))
					.Select(id => id.Trim()),
				StringComparer.OrdinalIgnoreCase);

			int removed = data.Entries.RemoveAll(e =>
			{
				if (e.Pinned || today - e.Day <= RetentionWindowDays)
				{
					return false;
				}
				if (Retention(e, today) >= 0.12f)
				{
					return false;
				}
				if (today - e.Day > 28)
				{
					return true;
				}
				if (sealedEvidenceIds.Contains(e.Id))
				{
					return true;
				}
				string period = PeriodKeyFor(e).ToLowerInvariant();
				List<string> involved = e.Participants.Concat(e.Witnesses)
					.Where(n => !string.IsNullOrWhiteSpace(n))
					.Select(n => n.Trim().ToLowerInvariant())
					.Distinct()
					.ToList();
				return involved.Count > 0 && involved.All(n => sealedKeys.Contains((n, period)));
			});
			if (removed > 0)
			{
				Touch();
			}
			return removed;
		}
	}

	public void Reset()
	{
	}

	private EventLedgerData? Data() => _store()?.Get(Path, Doc);

	private void Touch() => _store()?.MarkDirty(Path);

	private static bool TryAddHighlight(EventLedgerData data, string npc, EventLedgerEntry entry, bool isAuto)
	{
		List<PinnedHighlight> current = data.Highlights
			.Where(h => string.Equals(h.Npc, npc, StringComparison.OrdinalIgnoreCase))
			.ToList();
		if (current.Any(h => string.Equals(h.EntryId, entry.Id, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		if (current.Count >= MaxHighlightsPerNpc)
		{
			return false;
		}
		if (isAuto && current.Count(h => h.IsAuto) >= MaxAutoHighlights)
		{
			return false;
		}
		if (!isAuto && current.Count(h => !h.IsAuto) >= MaxManualHighlights)
		{
			return false;
		}
		data.Highlights.Add(new PinnedHighlight
		{
			Id = $"hl_{entry.Id}_{npc}",
			EntryId = entry.Id,
			Npc = npc,
			Kind = entry.Kind,
			Summary = entry.Summary,
			Day = entry.Day,
			Season = entry.Season,
			Year = entry.Year,
			DayOfMonth = entry.DayOfMonth,
			IsAuto = isAuto
		});
		return true;
	}

	private static float ScoreEntry(EventLedgerEntry e, string npc, int today)
	{
		float pinBoost = e.Pinned ? 1.5f : 0f;
		float participantBoost = e.Participants.Any(p => string.Equals(p, npc, StringComparison.OrdinalIgnoreCase)) ? 0.15f : 0f;
		return pinBoost + e.Importance * Retention(e, today) + participantBoost;
	}

	private static bool Involves(EventLedgerEntry e, string npc) =>
		e.Participants.Any(p => string.Equals(p, npc, StringComparison.OrdinalIgnoreCase))
		|| e.Witnesses.Any(w => string.Equals(w, npc, StringComparison.OrdinalIgnoreCase));

	private static string PeriodKeyFor(EventLedgerEntry e) =>
		$"Y{Math.Max(1, e.Year)}-{NormalizeSeason(e.Season)}";

	private static string NormalizeSeason(string? season)
	{
		string s = (season ?? "").Trim().ToLowerInvariant();
		return s is "spring" or "summer" or "fall" or "winter" ? s : "spring";
	}

	private static string CleanSummary(string? text, int maxChars = MaxSummaryChars)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		string singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
		return PromptText.Truncate(singleLine, maxChars);
	}

	private static List<string> CleanNames(IEnumerable<string>? names)
	{
		List<string> result = new List<string>();
		if (names == null)
		{
			return result;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string raw in names)
		{
			string clean = (raw ?? "").Trim();
			if (clean.Length > 0 && seen.Add(clean))
			{
				result.Add(clean);
			}
		}
		return result;
	}

	private static bool AppendLineWithinCap(StringBuilder sb, string line, int maxChars)
	{
		int extra = line.Length + (sb.Length > 0 ? 1 : 0);
		if (sb.Length + extra <= maxChars)
		{
			if (sb.Length > 0)
			{
				sb.Append('\n');
			}
			sb.Append(line);
			return true;
		}
		if (sb.Length == 0 && maxChars > 0)
		{
			sb.Append(PromptText.Truncate(line, maxChars));
		}
		return false;
	}

	private readonly struct TextSignals
	{
		public readonly HashSet<string> CjkBigrams;
		public readonly HashSet<string> CjkPhrases;
		public readonly HashSet<string> LatinWords;

		public TextSignals(HashSet<string> cjkBigrams, HashSet<string> cjkPhrases, HashSet<string> latinWords)
		{
			CjkBigrams = cjkBigrams;
			CjkPhrases = cjkPhrases;
			LatinWords = latinWords;
		}

		public bool IsEmpty => CjkBigrams.Count == 0 && CjkPhrases.Count == 0 && LatinWords.Count == 0;
	}

	private static TextSignals ExtractSignals(string text, string npcName)
	{
		HashSet<string> bigrams = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> phrases = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> latin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		string normalized = text.Trim();
		if (!string.IsNullOrWhiteSpace(npcName))
		{
			normalized = normalized.Replace(npcName, " ", StringComparison.OrdinalIgnoreCase);
		}
		foreach (string framing in FramingPhrases)
		{
			normalized = normalized.Replace(framing, " ", StringComparison.Ordinal);
		}
		foreach (string phrase in ConversationalCjkStopPhrases)
		{
			normalized = normalized.Replace(phrase, " ", StringComparison.Ordinal);
		}

		StringBuilder cjkRun = new StringBuilder();
		StringBuilder latinRun = new StringBuilder();

		void FlushCjk()
		{
			if (cjkRun.Length >= 2)
			{
				string run = cjkRun.ToString();
				for (int i = 0; i <= run.Length - 2; i++)
				{
					char a = run[i];
					char b = run[i + 1];
					if (CjkStopChars.Contains(a) || CjkStopChars.Contains(b))
					{
						continue;
					}
					string bg = run.Substring(i, 2);
					if (!StopWords.Contains(bg))
					{
						bigrams.Add(bg);
					}
				}
				for (int i = 0; i <= run.Length - 3; i++)
				{
					string tri = run.Substring(i, 3);
					if (CjkStopChars.Contains(tri[0]) || CjkStopChars.Contains(tri[2]))
					{
						continue;
					}
					if (StopWords.Contains(tri) || StopWords.Contains(tri.Substring(0, 2)) || StopWords.Contains(tri.Substring(1, 2)))
					{
						continue;
					}
					phrases.Add(tri);
				}
			}
			cjkRun.Clear();
		}

		void FlushLatin()
		{
			if (latinRun.Length >= MinLatinLen)
			{
				string word = latinRun.ToString().ToLowerInvariant();
				if (!StopWords.Contains(word) && !string.Equals(word, npcName, StringComparison.OrdinalIgnoreCase))
				{
					latin.Add(word);
				}
			}
			latinRun.Clear();
		}

		for (int i = 0; i < normalized.Length; i++)
		{
			char c = normalized[i];
			if (c >= '\u4E00' && c <= '\u9FFF')
			{
				FlushLatin();
				cjkRun.Append(c);
			}
			else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))
			{
				FlushCjk();
				latinRun.Append(c);
			}
			else
			{
				FlushCjk();
				FlushLatin();
			}
		}
		FlushCjk();
		FlushLatin();
		return new TextSignals(bigrams, phrases, latin);
	}

	private static int MatchScore(TextSignals reply, TextSignals entry)
	{
		int phraseHits = 0;
		foreach (string p in entry.CjkPhrases)
		{
			if (reply.CjkPhrases.Contains(p))
			{
				phraseHits++;
			}
		}
		int latinHits = 0;
		foreach (string w in entry.LatinWords)
		{
			if (reply.LatinWords.Contains(w))
			{
				latinHits++;
			}
		}
		int bigramHits = 0;
		foreach (string bg in entry.CjkBigrams)
		{
			if (reply.CjkBigrams.Contains(bg))
			{
				bigramHits++;
			}
		}
		if (phraseHits >= 2 || (phraseHits >= 1 && bigramHits >= 2) || latinHits >= 2 || bigramHits >= 3)
		{
			return phraseHits * 3 + latinHits * 3 + bigramHits;
		}
		return 0;
	}
}
