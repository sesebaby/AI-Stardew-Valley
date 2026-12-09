using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AISV.Core.Dialogue;
using AISV.Core.Storage;

namespace AISV.Core.Romance;

/// <summary>单张正式约会 / 求婚拍立得照片记录。</summary>
public sealed class PolaroidEntry
{
	public string Id { get; set; } = "";

	public string NpcName { get; set; } = "";

	public string NpcDisplay { get; set; } = "";

	public FormalVenueId Venue { get; set; }

	public int Day { get; set; } = 1;

	public string Season { get; set; } = "spring";

	public int Year { get; set; } = 1;

	public int TotalDay { get; set; }

	public string Caption { get; set; } = "";

	public string FileName { get; set; } = "";

	public string Emotion { get; set; } = Dialogue.Emotion.Neutral;

	public bool IsProposal { get; set; }

	/// <summary>-1 表示未上墙；0..3 表示农舍回忆墙的 4 个固定相框槽位。</summary>
	public int PinnedSlot { get; set; } = -1;

	public AISV.Core.Looks.TownPhotoKind Kind { get; set; } = AISV.Core.Looks.TownPhotoKind.FormalDate;

	public List<string> Participants { get; set; } = new();

	public string LocationName { get; set; } = "";

	public string OutfitSummary { get; set; } = "";

	public string Photographer { get; set; } = "";

	public int Likes { get; set; }
}

/// <summary>每位可恋爱村民的正式约会与反向求婚进度。</summary>
public sealed class DateProgressRecord
{
	public int LastFormalDateDay { get; set; }

	public int ADateCount { get; set; }

	public int TotalDates { get; set; }

	public int PreProposalSmsSentDay { get; set; }

	public bool ReverseProposalDone { get; set; }
}

/// <summary>存档内拍立得回忆墙与约会进度文档（social/polaroids.json）。</summary>
public sealed class PolaroidArchiveData
{
	public List<PolaroidEntry> Entries { get; set; } = new List<PolaroidEntry>();

	public Dictionary<string, DateProgressRecord> Progress { get; set; } = new Dictionary<string, DateProgressRecord>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>拍立得回忆墙存储规则：最多保留 36 张、农舍墙面最多钉选 4 张。</summary>
public static class PolaroidBook
{
	public const string Path = "social/polaroids.json";

	public const int MaxEntries = 36;

	public const int MaxPinned = 4;

	public static readonly DocumentType<PolaroidArchiveData> Doc = new DocumentType<PolaroidArchiveData>(
		"拍立得回忆墙",
		1,
		() => new PolaroidArchiveData());

	public static void Tidy(PolaroidArchiveData? data)
	{
		if (data == null)
		{
			return;
		}
		data.Entries ??= new List<PolaroidEntry>();
		NormalizeProgressDictionary(data);

		List<PolaroidEntry> cleaned = new List<PolaroidEntry>(data.Entries.Count);
		HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (PolaroidEntry? raw in data.Entries)
		{
			if (raw == null)
			{
				continue;
			}
			raw.NpcName = (raw.NpcName ?? "").Trim();
			raw.NpcDisplay = string.IsNullOrWhiteSpace(raw.NpcDisplay) ? raw.NpcName : raw.NpcDisplay.Trim();
			raw.Id = SanitizeId(raw.Id, raw.NpcName, raw.TotalDay);
			if (!seenIds.Add(raw.Id))
			{
				continue;
			}
			raw.Season = string.IsNullOrWhiteSpace(raw.Season) ? "spring" : raw.Season.Trim().ToLowerInvariant();
			raw.Day = Math.Clamp(raw.Day <= 0 ? 1 : raw.Day, 1, 28);
			raw.Year = Math.Max(1, raw.Year);
			raw.TotalDay = Math.Max(0, raw.TotalDay);
			raw.FileName = NormalizeFileName(raw.FileName);
			raw.Emotion = Dialogue.Emotion.Normalize(raw.Emotion);
			raw.Caption = FormalDateRules.TrimCaption(raw.Caption, raw.Venue, raw.NpcDisplay);
			if (raw.PinnedSlot < 0 || raw.PinnedSlot >= MaxPinned)
			{
				raw.PinnedSlot = -1;
			}
			if (!Enum.IsDefined(typeof(AISV.Core.Looks.TownPhotoKind), raw.Kind))
			{
				raw.Kind = AISV.Core.Looks.TownPhotoKind.FormalDate;
			}
			raw.Participants = raw.Participants == null
				? new List<string>()
				: raw.Participants
					.Where(p => !string.IsNullOrWhiteSpace(p))
					.Select(p => p.Trim())
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.ToList();
			raw.LocationName = (raw.LocationName ?? "").Trim();
			raw.OutfitSummary = (raw.OutfitSummary ?? "").Trim();
			raw.Photographer = (raw.Photographer ?? "").Trim();
			raw.Likes = Math.Max(0, raw.Likes);
			cleaned.Add(raw);
		}

		// 先规范化上墙槽位：去重、重排 0..3、严格不超过 MaxPinned = 4，避免超额上墙占位影响后续淘汰。
		List<PolaroidEntry> pinned = cleaned
			.Where(e => e.PinnedSlot >= 0)
			.OrderBy(e => e.PinnedSlot)
			.ThenByDescending(e => e.TotalDay)
			.ToList();

		for (int i = 0; i < pinned.Count; i++)
		{
			pinned[i].PinnedSlot = i < MaxPinned ? i : -1;
		}

		// 再按时间从旧到新清理超额的未上墙照片，保护农舍墙面已钉选照片不被挤掉。
		while (cleaned.Count > MaxEntries)
		{
			int dropIndex = FindOldestUnpinnedIndex(cleaned);
			if (dropIndex < 0)
			{
				dropIndex = FindOldestIndex(cleaned);
			}
			if (dropIndex < 0)
			{
				break;
			}
			cleaned.RemoveAt(dropIndex);
		}

		data.Entries = cleaned;
	}

	public static PolaroidEntry AddEntry(PolaroidArchiveData data, PolaroidEntry entry)
	{
		ArgumentNullException.ThrowIfNull(data);
		ArgumentNullException.ThrowIfNull(entry);
		Tidy(data);
		if (string.IsNullOrWhiteSpace(entry.Id))
		{
			entry.Id = NewId(entry.NpcName, entry.TotalDay);
		}
		data.Entries.Add(entry);
		Tidy(data);
		return entry;
	}

	public static PolaroidEntry AddEntry(
		PolaroidArchiveData data,
		string npcName,
		string npcDisplay,
		FormalVenueId venue,
		int day,
		string season,
		int year,
		int totalDay,
		string? caption,
		string fileName,
		string? emotion = null,
		bool isProposal = false)
	{
		PolaroidEntry entry = new PolaroidEntry
		{
			Id = NewId(npcName, totalDay),
			NpcName = (npcName ?? "").Trim(),
			NpcDisplay = string.IsNullOrWhiteSpace(npcDisplay) ? (npcName ?? "").Trim() : npcDisplay.Trim(),
			Venue = venue,
			Day = Math.Clamp(day <= 0 ? 1 : day, 1, 28),
			Season = string.IsNullOrWhiteSpace(season) ? "spring" : season.Trim().ToLowerInvariant(),
			Year = Math.Max(1, year),
			TotalDay = Math.Max(0, totalDay),
			Caption = FormalDateRules.TrimCaption(caption, venue, npcDisplay),
			FileName = (fileName ?? "").Trim(),
			Emotion = Dialogue.Emotion.Normalize(emotion),
			IsProposal = isProposal,
			PinnedSlot = -1
		};
		return AddEntry(data, entry);
	}

	/// <summary>
	/// 切换照片的上墙状态；返回操作后该照片是否处于上墙状态。
	/// 取消时自动重排剩余槽位为 0..k-1；已满 4 张时替换最早槽位（0 号）并重排为 0..3，上限严格为 4。
	/// </summary>
	public static bool TogglePin(PolaroidArchiveData data, string entryId)
	{
		ArgumentNullException.ThrowIfNull(data);
		if (string.IsNullOrWhiteSpace(entryId))
		{
			return false;
		}
		Tidy(data);
		string cleanId = entryId.Trim();
		PolaroidEntry? target = data.Entries.FirstOrDefault(e => string.Equals(e.Id, cleanId, StringComparison.OrdinalIgnoreCase));
		if (target == null)
		{
			return false;
		}

		List<PolaroidEntry> pinned = data.Entries
			.Where(e => e.PinnedSlot >= 0)
			.OrderBy(e => e.PinnedSlot)
			.ToList();

		if (target.PinnedSlot >= 0)
		{
			target.PinnedSlot = -1;
			pinned.Remove(target);
			ReassignSlots(pinned);
			return false;
		}

		if (pinned.Count >= MaxPinned)
		{
			PolaroidEntry oldest = pinned[0];
			oldest.PinnedSlot = -1;
			pinned.RemoveAt(0);
		}

		pinned.Add(target);
		ReassignSlots(pinned);
		return true;
	}

	public static IReadOnlyList<PolaroidEntry> GetPinned(PolaroidArchiveData? data)
	{
		if (data?.Entries == null || data.Entries.Count == 0)
		{
			return Array.Empty<PolaroidEntry>();
		}
		return data.Entries
			.Where(e => e != null && e.PinnedSlot >= 0 && e.PinnedSlot < MaxPinned)
			.OrderBy(e => e.PinnedSlot)
			.Take(MaxPinned)
			.ToList();
	}

	public static IReadOnlyList<PolaroidEntry> GetRecent(PolaroidArchiveData? data, string? npcName = null)
	{
		if (data?.Entries == null || data.Entries.Count == 0)
		{
			return Array.Empty<PolaroidEntry>();
		}
		IEnumerable<PolaroidEntry> query = data.Entries.Where(e => e != null);
		if (!string.IsNullOrWhiteSpace(npcName))
		{
			string cleanNpc = npcName.Trim();
			query = query.Where(e => string.Equals(e.NpcName, cleanNpc, StringComparison.OrdinalIgnoreCase));
		}
		return query.OrderByDescending(e => e.TotalDay).ThenByDescending(e => e.IsProposal).ToList();
	}

	public static DateProgressRecord GetOrCreateProgress(PolaroidArchiveData data, string npcName)
	{
		ArgumentNullException.ThrowIfNull(data);
		NormalizeProgressDictionary(data);
		string key = (npcName ?? "").Trim();
		if (key.Length == 0)
		{
			return new DateProgressRecord();
		}
		if (!data.Progress.TryGetValue(key, out DateProgressRecord? rec) || rec == null)
		{
			rec = new DateProgressRecord();
			data.Progress[key] = rec;
		}
		return rec;
	}

	public static DateProgressRecord RecordCompletedDate(PolaroidArchiveData data, string npcName, int totalDay, DateGrade grade)
	{
		DateProgressRecord rec = GetOrCreateProgress(data, npcName);
		rec.LastFormalDateDay = Math.Max(rec.LastFormalDateDay, totalDay);
		rec.TotalDates++;
		if (grade is DateGrade.A or DateGrade.S)
		{
			rec.ADateCount++;
		}
		return rec;
	}

	public static string NewId(string? npcName, int totalDay)
	{
		string safe = new string((npcName ?? "").Trim()
			.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')
			.ToArray()).Trim('_');
		if (safe.Length == 0)
		{
			safe = "npc";
		}
		if (safe.Length > 14)
		{
			safe = safe[..14];
		}
		return $"pol_{safe}_{totalDay}_{Guid.NewGuid().ToString("N")[..8]}";
	}

	private static void ReassignSlots(List<PolaroidEntry> pinned)
	{
		for (int i = 0; i < pinned.Count; i++)
		{
			pinned[i].PinnedSlot = i < MaxPinned ? i : -1;
		}
	}

	private static int FindOldestUnpinnedIndex(List<PolaroidEntry> entries)
	{
		int best = -1;
		int bestDay = int.MaxValue;
		for (int i = 0; i < entries.Count; i++)
		{
			if (entries[i].PinnedSlot >= 0)
			{
				continue;
			}
			if (entries[i].TotalDay < bestDay)
			{
				bestDay = entries[i].TotalDay;
				best = i;
			}
		}
		return best;
	}

	private static int FindOldestIndex(List<PolaroidEntry> entries)
	{
		int best = -1;
		int bestDay = int.MaxValue;
		for (int i = 0; i < entries.Count; i++)
		{
			if (entries[i].TotalDay < bestDay)
			{
				bestDay = entries[i].TotalDay;
				best = i;
			}
		}
		return best;
	}

	private static string SanitizeId(string? rawId, string npcName, int totalDay)
	{
		string trimmed = (rawId ?? "").Trim();
		if (trimmed.Length == 0)
		{
			return NewId(npcName, totalDay);
		}
		string noTraversal = trimmed.Replace("..", "", StringComparison.Ordinal);
		StringBuilder sb = new StringBuilder(noTraversal.Length);
		foreach (char c in noTraversal)
		{
			if (char.IsLetterOrDigit(c) || c is '-' or '_')
			{
				sb.Append(c);
			}
		}
		string safe = sb.ToString().Trim('_');
		return safe.Length > 0 ? safe : NewId(npcName, totalDay);
	}

	private static string NormalizeFileName(string? rawFileName)
	{
		string trimmed = (rawFileName ?? "").Trim();
		if (trimmed.Length == 0)
		{
			return "";
		}
		string name = System.IO.Path.GetFileName(trimmed.Replace('\\', '/'));
		return name is "" or "." or ".." ? "" : name;
	}

	private static void NormalizeProgressDictionary(PolaroidArchiveData data)
	{
		if (data.Progress == null)
		{
			data.Progress = new Dictionary<string, DateProgressRecord>(StringComparer.OrdinalIgnoreCase);
			return;
		}
		Dictionary<string, DateProgressRecord> normalized = new Dictionary<string, DateProgressRecord>(StringComparer.OrdinalIgnoreCase);
		foreach ((string key, DateProgressRecord? value) in data.Progress)
		{
			if (string.IsNullOrWhiteSpace(key) || value == null)
			{
				continue;
			}
			string cleanKey = key.Trim();
			int lastDay = Math.Max(0, value.LastFormalDateDay);
			int aDates = Math.Max(0, value.ADateCount);
			int totalDates = Math.Max(0, value.TotalDates);
			int smsDay = Math.Max(0, value.PreProposalSmsSentDay);
			bool proposalDone = value.ReverseProposalDone;

			if (normalized.TryGetValue(cleanKey, out DateProgressRecord? existing))
			{
				existing.LastFormalDateDay = Math.Max(existing.LastFormalDateDay, lastDay);
				existing.ADateCount = Math.Max(existing.ADateCount, aDates);
				existing.TotalDates = Math.Max(existing.TotalDates, totalDates);
				existing.PreProposalSmsSentDay = Math.Max(existing.PreProposalSmsSentDay, smsDay);
				existing.ReverseProposalDone |= proposalDone;
			}
			else
			{
				normalized[cleanKey] = new DateProgressRecord
				{
					LastFormalDateDay = lastDay,
					ADateCount = aDates,
					TotalDates = totalDates,
					PreProposalSmsSentDay = smsDay,
					ReverseProposalDone = proposalDone
				};
			}
		}
		data.Progress = normalized;
	}
}
