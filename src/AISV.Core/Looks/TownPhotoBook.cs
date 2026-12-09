using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Storage;

namespace AISV.Core.Looks;

/// <summary>小镇实景照片分类。</summary>
public enum TownPhotoKind
{
	FormalDate = 0,
	TownSelfie = 1,
	HaleyStreetShot = 2,
	GroupPhoto = 3,
	MasqueradeBall = 4,
	DesertMakeover = 5,
	SpouseOutfit = 6
}

/// <summary>全镇共享相册中的一条实景拍摄记录（房主权威落盘，经 DocumentStore 增量同步给联机客机）。</summary>
public sealed class TownPhotoEntry
{
	public string Id { get; set; } = "";

	public TownPhotoKind Kind { get; set; } = TownPhotoKind.TownSelfie;

	public string LeadNpc { get; set; } = "";

	public string LeadDisplay { get; set; } = "";

	public List<string> Participants { get; set; } = new();

	public string Photographer { get; set; } = "";

	public string LocationName { get; set; } = "";

	public string LocationDisplay { get; set; } = "";

	public int Day { get; set; } = 1;

	public string Season { get; set; } = "spring";

	public int Year { get; set; } = 1;

	public int TotalDay { get; set; }

	public string Caption { get; set; } = "";

	public string OutfitSummary { get; set; } = "";

	public string FileName { get; set; } = "";

	public string Sha256 { get; set; } = "";

	public int Likes { get; set; }

	public int ExhibitVotes { get; set; }

	public long CapturedByFarmerId { get; set; }

	public string PhotoKey => string.IsNullOrWhiteSpace(FileName) ? "" : "townphoto:" + FileName;
}

/// <summary>年度回顾「年度图鉴大赏」纯 Core 统计摘要。</summary>
public sealed record YearFashionFacts(
	int Year,
	int TotalTownPhotos,
	string TopPhotoKey,
	string TopPhotoCaption,
	int TopPhotoLikes,
	string FashionMonarchNpc,
	int FashionMonarchCount,
	string LargestGroupPhotoKey,
	string LargestGroupCaption,
	int LargestGroupSize);

/// <summary>全镇实景影像账本（social/town_photos.json，上限 60 张 + 按季展板票箱）。</summary>
public sealed class TownPhotoBook
{
	public const string Path = "social/town_photos.json";

	public const int MaxEntries = 60;

	public static readonly DocumentType<TownPhotoBook> Doc = new("小镇影像相册", 1, () => new TownPhotoBook());

	public List<TownPhotoEntry> Entries { get; set; } = new();

	/// <summary>展板投票幂等记录：Key = "{year}_{season}|{photoId}|{farmerId}"。</summary>
	public HashSet<string> ExhibitVoteKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>各季展板胜出风格标签（触发次日全镇跟风换装）：Key = "{year}_{season}"。</summary>
	public Dictionary<string, string> SeasonTrendStyle { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>上次海莉与艾米丽双人影展评语缓存（避免重复调用 AI）。</summary>
	public string CachedExhibitReviewKey { get; set; } = "";

	public string CachedHaleyReview { get; set; } = "";

	public string CachedEmilyReview { get; set; } = "";
}

/// <summary>小镇实景相册纯规则：上限 LRU 淘汰、展板幂等投票与年度图鉴大赏聚合。</summary>
public static class TownPhotoRules
{
	public static string SeasonKey(int year, string? season)
	{
		string s = string.IsNullOrWhiteSpace(season) ? "spring" : season.Trim().ToLowerInvariant();
		return $"{Math.Max(1, year)}_{s}";
	}

	public static string VoteKey(int year, string? season, string photoId, long farmerId)
		=> $"{SeasonKey(year, season)}|{photoId.Trim()}|{farmerId}";

	/// <summary>向相册插入照片并按 60 张上限执行 LRU 淘汰，返回被淘汰条目的文件名以便磁盘清理。</summary>
	public static List<string> AddEntry(TownPhotoBook book, TownPhotoEntry entry)
	{
		List<string> evictedFiles = new();
		if (book == null || entry == null || string.IsNullOrWhiteSpace(entry.Id))
		{
			return evictedFiles;
		}
		int existing = book.Entries.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
		if (existing >= 0)
		{
			book.Entries[existing] = entry;
		}
		else
		{
			book.Entries.Add(entry);
		}
		while (book.Entries.Count > TownPhotoBook.MaxEntries)
		{
			// 优先淘汰最早且非高票/非超大合影的照片
			int dropIdx = 0;
			int bestScore = int.MaxValue;
			int searchCap = Math.Min(book.Entries.Count - 1, 16);
			for (int i = 0; i < searchCap; i++)
			{
				TownPhotoEntry cand = book.Entries[i];
				int keepScore = cand.ExhibitVotes * 10 + cand.Likes + (cand.Participants.Count >= 4 ? 15 : 0);
				if (keepScore < bestScore)
				{
					bestScore = keepScore;
					dropIdx = i;
				}
			}
			TownPhotoEntry removed = book.Entries[dropIdx];
			book.Entries.RemoveAt(dropIdx);
			if (!string.IsNullOrWhiteSpace(removed.FileName))
			{
				evictedFiles.Add(removed.FileName);
			}
		}
		return evictedFiles;
	}

	/// <summary>按 (年_季, PhotoId, FarmerId) 幂等记录一次展板投票。</summary>
	public static bool TryCastExhibitVote(
		TownPhotoBook book,
		string photoId,
		long farmerId,
		int year,
		string season,
		out int newVotes,
		out bool alreadyVoted)
	{
		newVotes = 0;
		alreadyVoted = false;
		if (book == null || string.IsNullOrWhiteSpace(photoId))
		{
			return false;
		}
		TownPhotoEntry? entry = book.Entries.FirstOrDefault(e => string.Equals(e.Id, photoId, StringComparison.OrdinalIgnoreCase));
		if (entry == null)
		{
			return false;
		}
		string seasonKey = SeasonKey(year, season);
		string key = VoteKey(year, season, entry.Id, farmerId);
		if (!book.ExhibitVoteKeys.Add(key))
		{
			alreadyVoted = true;
			newVotes = entry.ExhibitVotes;
			return false;
		}
		entry.ExhibitVotes++;
		entry.Likes++;
		newVotes = entry.ExhibitVotes;
		string seasonPrefix = seasonKey + "|";
		HashSet<string> votedThisSeason = new(StringComparer.OrdinalIgnoreCase);
		foreach (string voteKey in book.ExhibitVoteKeys)
		{
			if (!voteKey.StartsWith(seasonPrefix, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			int lastSep = voteKey.LastIndexOf('|');
			if (lastSep > seasonPrefix.Length)
			{
				votedThisSeason.Add(voteKey.Substring(seasonPrefix.Length, lastSep - seasonPrefix.Length));
			}
		}
		TownPhotoEntry? leader = book.Entries
			.Where(e => e != null
				&& e.ExhibitVotes > 0
				&& !string.IsNullOrWhiteSpace(e.OutfitSummary)
				&& (votedThisSeason.Contains(e.Id) || string.Equals(SeasonKey(e.Year, e.Season), seasonKey, StringComparison.OrdinalIgnoreCase)))
			.OrderByDescending(e => e.ExhibitVotes)
			.ThenByDescending(e => e.Likes)
			.FirstOrDefault();
		if (leader != null)
		{
			book.SeasonTrendStyle[seasonKey] = leader.OutfitSummary;
		}
		return true;
	}

	/// <summary>挑选最近 7 天内最适合登上《鹈鹕镇周报》头版的实拍照片。</summary>
	public static TownPhotoEntry? PickWeeklyLeadPhoto(TownPhotoBook? book, int todayTotalDay, int windowDays = 7)
	{
		if (book == null || book.Entries.Count == 0)
		{
			return null;
		}
		int minDay = Math.Max(1, todayTotalDay - Math.Max(1, windowDays));
		return book.Entries
			.Where(e => !string.IsNullOrWhiteSpace(e.FileName) && e.TotalDay >= minDay && e.TotalDay <= todayTotalDay)
			.OrderByDescending(e => e.Kind == TownPhotoKind.MasqueradeBall ? 3 : e.Kind == TownPhotoKind.GroupPhoto ? 2 : 1)
			.ThenByDescending(e => e.ExhibitVotes * 3 + e.Likes + e.Participants.Count * 2)
			.ThenByDescending(e => e.TotalDay)
			.FirstOrDefault();
	}

	/// <summary>挑选用于海莉摄影展板展示的精选照片（按点赞/票数/时间降序）。</summary>
	public static List<TownPhotoEntry> PickExhibitHighlights(TownPhotoBook? book, int maxCount = 6)
	{
		if (book == null || book.Entries.Count == 0 || maxCount <= 0)
		{
			return new List<TownPhotoEntry>();
		}
		return book.Entries
			.Where(e => !string.IsNullOrWhiteSpace(e.FileName))
			.OrderByDescending(e => e.ExhibitVotes * 4 + e.Likes + (e.Photographer.Equals("Haley", StringComparison.OrdinalIgnoreCase) ? 3 : 0))
			.ThenByDescending(e => e.TotalDay)
			.Take(maxCount)
			.ToList();
	}

	/// <summary>计算年度回顾「年度图鉴大赏」摘要；无任何数据时返回 null 保持兼容。</summary>
	public static YearFashionFacts? BuildYearFashionFacts(TownPhotoBook? photoBook, NpcWardrobeBook? wardrobeBook, int year)
	{
		List<TownPhotoEntry> yearPhotos = photoBook?.Entries
			.Where(e => e.Year == year && !string.IsNullOrWhiteSpace(e.FileName))
			.ToList() ?? new List<TownPhotoEntry>();
		(string monarchNpc, int monarchCount) = NpcWardrobeRules.GetTopFashionVillager(wardrobeBook, year);
		if (yearPhotos.Count == 0 && monarchCount <= 0)
		{
			return null;
		}
		TownPhotoEntry? topPhoto = yearPhotos
			.OrderByDescending(e => e.Likes + e.ExhibitVotes * 2)
			.ThenByDescending(e => e.TotalDay)
			.FirstOrDefault();
		TownPhotoEntry? largestGroup = yearPhotos
			.Where(e => e.Participants.Count >= 2 || e.Kind == TownPhotoKind.GroupPhoto || e.Kind == TownPhotoKind.MasqueradeBall)
			.OrderByDescending(e => e.Participants.Count)
			.ThenByDescending(e => e.Likes)
			.FirstOrDefault() ?? topPhoto;
		return new YearFashionFacts(
			Year: year,
			TotalTownPhotos: yearPhotos.Count,
			TopPhotoKey: topPhoto?.PhotoKey ?? "",
			TopPhotoCaption: topPhoto?.Caption ?? "",
			TopPhotoLikes: topPhoto != null ? topPhoto.Likes + topPhoto.ExhibitVotes : 0,
			FashionMonarchNpc: monarchNpc,
			FashionMonarchCount: monarchCount,
			LargestGroupPhotoKey: largestGroup?.PhotoKey ?? "",
			LargestGroupCaption: largestGroup?.Caption ?? "",
			LargestGroupSize: largestGroup?.Participants.Count ?? 0);
	}
}
