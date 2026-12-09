using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Storage;
using AISV.Core.Text;

namespace AISV.Core.Looks;

/// <summary>单条居民当日自主换装记录（纯 Core，零 SMAPI/游戏依赖）。</summary>
public sealed class NpcDailyOutfitRecord
{
	public string NpcName { get; set; } = "";

	public string HatId { get; set; } = "";

	public string HatDisplayName { get; set; } = "";

	public string ShirtId { get; set; } = "";

	public string ShirtDisplayName { get; set; } = "";

	public string ShirtColorHex { get; set; } = "";

	public string PantsId { get; set; } = "";

	public string PantsDisplayName { get; set; } = "";

	public string PantsColorHex { get; set; } = "";

	public string StyleTag { get; set; } = "";

	public string Reason { get; set; } = "";

	public string BorrowedFrom { get; set; } = "";

	/// <summary>当月日期（1～28）。</summary>
	public int Day { get; set; } = 1;

	public int Year { get; set; } = 1;

	public string Season { get; set; } = "spring";

	/// <summary>从第 1 年春 1 日起的累计总天数，供联机轻量快照与归还校验使用。</summary>
	public int TotalDay { get; set; }
}

/// <summary>居民互借衣橱配饰记录（带 CAS 乐观锁版本号，防房主/客机重复归还刷双倍好感）。</summary>
public sealed class NpcBorrowPairRecord
{
	public string PairId { get; set; } = "";

	public string BorrowerNpc { get; set; } = "";

	public string OwnerNpc { get; set; } = "";

	public string HatId { get; set; } = "";

	public string ItemLabel { get; set; } = "";

	public long Version { get; set; } = 1;

	public bool Returned { get; set; }

	public long ReturnedByFarmerId { get; set; }

	public string ReturnedByFarmerName { get; set; } = "";

	public int ReturnedDay { get; set; }

	/// <summary>产生借衣关系的总天数。</summary>
	public int Day { get; set; }
}

/// <summary>全镇居民穿搭与互借衣橱账本（存盘路径 <c>town/npc_wardrobe.json</c>）。</summary>
public sealed class NpcWardrobeBook
{
	public const string Path = "town/npc_wardrobe.json";

	public static readonly DocumentType<NpcWardrobeBook> Doc = new("居民穿搭账本", 1, () => new NpcWardrobeBook());

	public int LastRolledTotalDay { get; set; }

	public int LastCountedTotalDay { get; set; }

	public List<NpcDailyOutfitRecord> TodayOutfits { get; set; } = new();

	public List<NpcBorrowPairRecord> TodayBorrows { get; set; } = new();

	/// <summary>按年份统计每位村民的累计换装次数（Year → { NpcName → Count }），供年度图鉴“全镇换装王”复用。</summary>
	public Dictionary<int, Dictionary<string, int>> YearlyOutfitCountByNpc { get; set; } = new();
}

/// <summary>经 SDV 1.6 原版 Data/hats 校验的帽饰条目。</summary>
public sealed record HatCatalogEntry(string HatId, string DefaultName, string StyleTag);

/// <summary>单日掷出的居民换装与互借衣橱结果。</summary>
public sealed class NpcWardrobeRollResult
{
	public int TotalDay { get; set; }

	public int Day { get; set; } = 1;

	public int Year { get; set; } = 1;

	public string Season { get; set; } = "spring";

	public List<NpcDailyOutfitRecord> Outfits { get; set; } = new();

	public List<NpcBorrowPairRecord> Borrows { get; set; } = new();
}

/// <summary>
/// 居民每日自主换装、互借衣橱 CAS 原子还衣与年度换装王纯规则（零 SMAPI/SDV/MonoGame 依赖）。
/// 所有内置 <c>(H)</c> 帽饰 ID 均已对照星露谷 1.6.15 <c>Content/Data/hats.xnb</c> 与 <c>hats.zh-CN.xnb</c> 实测校验。
/// </summary>
public static class NpcWardrobeRules
{
	public const int MinDailyVillagers = 2;

	public const int MaxDailyVillagers = 5;

	public const int DefaultBorrowChancePercent = 18;

	public const int BorrowReturnFriendshipBonus = 25;

	public const string FailNotFound = "not_found";

	public const string FailAlreadyReturned = "already_returned";

	public const string FailVersionConflict = "version_conflict";

	// 全部帽饰 ID 与中文译名均逐条核对自 SDV 1.6.15 Content/Data/hats.xnb & hats.zh-CN.xnb（仅使用稳定整数 (H) ID）。
	private static readonly HatCatalogEntry[] CatalogList =
	{
		new("(H)0", "牛仔帽", "desert"),
		new("(H)1", "圆顶礼帽", "fall"),
		new("(H)2", "大礼帽", "masquerade"),
		new("(H)3", "墨西哥帽", "desert"),
		new("(H)4", "草帽", "summer"),
		new("(H)5", "大檐帽", "casual"),
		new("(H)6", "蓝色软帽", "spring"),
		new("(H)7", "紫红小帽", "fall"),
		new("(H)11", "护耳", "winter"),
		new("(H)12", "精美蝴蝶结", "spring"),
		new("(H)13", "热带风小发卡", "summer"),
		new("(H)14", "蝴蝶结", "spring"),
		new("(H)15", "猎人帽", "winter"),
		new("(H)16", "司机帽", "casual"),
		new("(H)17", "水手帽", "rain"),
		new("(H)18", "老伙计帽", "casual"),
		new("(H)19", "软呢帽", "fall"),
		new("(H)20", "凉帽", "summer"),
		new("(H)21", "幸运蝴蝶结", "spring"),
		new("(H)22", "波尔卡蝴蝶结", "spring"),
		new("(H)25", "圣诞帽", "winter"),
		new("(H)26", "三重冕", "masquerade"),
		new("(H)28", "防雨帽", "rain"),
		new("(H)29", "雏菊发卡", "spring"),
		new("(H)30", "西瓜发卡", "summer"),
		new("(H)32", "猫耳", "masquerade"),
		new("(H)33", "牛仔女郎帽", "desert"),
		new("(H)34", "专业牛仔帽", "desert"),
		new("(H)41", "艾米丽的魔法帽", "masquerade"),
		new("(H)42", "蘑菇帽", "fall"),
		new("(H)45", "标志帽", "casual"),
		new("(H)47", "时尚帽", "masquerade"),
		new("(H)52", "斑点头巾", "casual"),
		new("(H)53", "毛线帽", "winter"),
		new("(H)54", "宽松毛线帽", "winter"),
		new("(H)55", "钓鱼帽", "rain"),
		new("(H)60", "神秘帽", "masquerade"),
		new("(H)61", "厨师帽", "casual"),
		new("(H)62", "海盗帽", "masquerade"),
		new("(H)63", "平顶帽", "fall"),
		new("(H)64", "优雅头巾", "desert"),
		new("(H)65", "白色头巾", "desert"),
		new("(H)70", "女巫帽", "masquerade"),
		new("(H)72", "绿色头巾", "desert"),
		new("(H)77", "粉色蝴蝶结", "spring"),
		new("(H)78", "青蛙帽", "rain"),
		new("(H)79", "小帽子", "casual"),
		new("(H)83", "黑色牛仔帽", "casual"),
		new("(H)88", "太阳镜", "summer"),
		new("(H)89", "护目镜", "casual"),
		new("(H)90", "采集者帽", "fall")
	};

	private static readonly Dictionary<string, HatCatalogEntry> CatalogMap =
		CatalogList.ToDictionary(h => h.HatId, StringComparer.OrdinalIgnoreCase);

	private static readonly string[] RainPoolIds = { "(H)28", "(H)55", "(H)78", "(H)17" };

	private static readonly string[] WinterPoolIds = { "(H)11", "(H)53", "(H)54", "(H)15", "(H)25" };

	private static readonly string[] SpringPoolIds = { "(H)29", "(H)12", "(H)14", "(H)6", "(H)77", "(H)22" };

	private static readonly string[] SummerPoolIds = { "(H)4", "(H)88", "(H)13", "(H)30", "(H)20" };

	private static readonly string[] FallPoolIds = { "(H)42", "(H)90", "(H)19", "(H)7", "(H)1", "(H)63" };

	private static readonly string[] MasqueradePoolIds = { "(H)2", "(H)26", "(H)47", "(H)41", "(H)60", "(H)70", "(H)62", "(H)32" };

	private static readonly string[] DesertPoolIds = { "(H)0", "(H)3", "(H)33", "(H)34", "(H)64", "(H)65", "(H)72", "(H)88" };

	private static readonly string[] CheerfulMoodPoolIds = { "(H)29", "(H)47", "(H)88", "(H)13", "(H)21", "(H)77", "(H)30", "(H)32" };

	private static readonly string[] CozyMoodPoolIds = { "(H)53", "(H)54", "(H)19", "(H)83", "(H)18", "(H)28", "(H)15" };

	private static readonly Dictionary<string, string[]> NpcFavoriteHatIds = new(StringComparer.OrdinalIgnoreCase)
	{
		["Emily"] = new[] { "(H)41", "(H)47", "(H)13", "(H)64", "(H)52" },
		["Haley"] = new[] { "(H)88", "(H)47", "(H)26", "(H)77", "(H)29" },
		["Abigail"] = new[] { "(H)70", "(H)60", "(H)32", "(H)83" },
		["Penny"] = new[] { "(H)6", "(H)29", "(H)12", "(H)7" },
		["Maru"] = new[] { "(H)89", "(H)14", "(H)53", "(H)79" },
		["Leah"] = new[] { "(H)90", "(H)42", "(H)4", "(H)52" },
		["Sam"] = new[] { "(H)54", "(H)20", "(H)88", "(H)45" },
		["Sebastian"] = new[] { "(H)54", "(H)78", "(H)83", "(H)89" },
		["Alex"] = new[] { "(H)20", "(H)45", "(H)88", "(H)53" },
		["Shane"] = new[] { "(H)16", "(H)18", "(H)53", "(H)28" },
		["Elliott"] = new[] { "(H)19", "(H)2", "(H)1", "(H)17" },
		["Harvey"] = new[] { "(H)1", "(H)19", "(H)89", "(H)11" },
		["Robin"] = new[] { "(H)89", "(H)4", "(H)15", "(H)52" },
		["Marnie"] = new[] { "(H)4", "(H)33", "(H)29", "(H)6" },
		["Caroline"] = new[] { "(H)29", "(H)7", "(H)63", "(H)22" },
		["Jodi"] = new[] { "(H)6", "(H)12", "(H)52", "(H)11" },
		["Willy"] = new[] { "(H)55", "(H)28", "(H)17", "(H)18" },
		["Gus"] = new[] { "(H)61", "(H)1", "(H)19" },
		["Lewis"] = new[] { "(H)0", "(H)2", "(H)18" },
		["Pierre"] = new[] { "(H)1", "(H)19", "(H)63" },
		["Clint"] = new[] { "(H)89", "(H)53", "(H)15" },
		["Linus"] = new[] { "(H)90", "(H)42", "(H)4" },
		["Demetrius"] = new[] { "(H)89", "(H)90", "(H)55" },
		["Evelyn"] = new[] { "(H)6", "(H)29", "(H)22" },
		["Pam"] = new[] { "(H)16", "(H)34", "(H)88" },
		["Kent"] = new[] { "(H)15", "(H)5", "(H)18" },
		["Sandy"] = new[] { "(H)64", "(H)47", "(H)13", "(H)88" },
		["Wizard"] = new[] { "(H)60", "(H)70", "(H)2" }
	};

	private static readonly (string First, string Second)[] FriendPairs =
	{
		("Emily", "Haley"),
		("Sam", "Sebastian"),
		("Penny", "Maru"),
		("Alex", "Sam"),
		("Robin", "Marnie"),
		("Abigail", "Sebastian"),
		("Abigail", "Sam"),
		("Caroline", "Jodi"),
		("Leah", "Elliott"),
		("Emily", "Sandy"),
		("Willy", "Gus"),
		("Robin", "Caroline"),
		("Shane", "Marnie"),
		("Harvey", "Maru")
	};

	private static readonly HashSet<string> DefaultExcludedNpcs = new(StringComparer.OrdinalIgnoreCase)
	{
		"Krobus", "Dwarf", "Birdie", "Leo", "Qi", "MrQi", "MisterQi", "Henchman",
		"Bouncer", "Gunther", "Marlon", "Morris", "ProfessorSnail", "Fizz",
		"Governor", "Grandpa", "Gil", "Bear", "TrashBear", "OldMariner"
	};

	public static IReadOnlyList<HatCatalogEntry> AllCatalogHats => CatalogList;

	public static IReadOnlyDictionary<string, HatCatalogEntry> CatalogById => CatalogMap;

	public static IReadOnlyList<string> RainHatIds => RainPoolIds;

	public static IReadOnlyList<string> WinterHatIds => WinterPoolIds;

	public static IReadOnlyList<string> MasqueradeHatIds => MasqueradePoolIds;

	public static IReadOnlyList<string> DesertHatIds => DesertPoolIds;

	public static IReadOnlyList<(string First, string Second)> CloseFriendPairs => FriendPairs;

	public static bool IsKnownVanillaHatId(string? hatId) =>
		!string.IsNullOrWhiteSpace(hatId) && CatalogMap.ContainsKey(hatId.Trim());

	public static string GetDefaultHatName(string? hatId)
	{
		if (string.IsNullOrWhiteSpace(hatId))
		{
			return "";
		}
		return CatalogMap.TryGetValue(hatId.Trim(), out HatCatalogEntry? entry) ? entry.DefaultName : hatId.Trim();
	}

	public static bool IsDefaultHatEligibleNpc(string? npcName) =>
		!string.IsNullOrWhiteSpace(npcName) && !DefaultExcludedNpcs.Contains(npcName.Trim());

	/// <summary>
	/// 确定性掷出当日 2–5 位白名单村民的自主换装与可选 1 对亲密好友互借衣橱。
	/// 相同输入（忽略 <paramref name="eligibleNpcs"/> 原始排列顺序）必定产生完全一致的结果。
	/// </summary>
	public static NpcWardrobeRollResult RollDailyWardrobe(
		int seed,
		int totalDay,
		string season,
		int year,
		bool isRaining,
		bool isMasqueradeEve,
		bool isDesertFestival,
		IReadOnlyList<string> eligibleNpcs,
		IReadOnlyDictionary<string, string>? npcMoodTags = null,
		bool forceBorrowPair = false,
		Func<string, string>? displayNameResolver = null)
	{
		string normSeason = NormalizeSeason(season, totalDay);
		int effectiveYear = year > 0 ? year : ComputeYearFromTotalDay(totalDay);
		int dayOfMonth = ComputeDayOfMonth(totalDay);
		int effectiveTotalDay = totalDay > 0 ? totalDay : new GameDate(dayOfMonth, normSeason, effectiveYear).TotalDays;

		NpcWardrobeRollResult result = new()
		{
			TotalDay = effectiveTotalDay,
			Day = dayOfMonth,
			Year = effectiveYear,
			Season = normSeason
		};

		if (eligibleNpcs == null || eligibleNpcs.Count == 0)
		{
			return result;
		}

		// 先按大小写不敏感去重并规范排序，确保输入顺序变化不破坏跨端确定性。
		List<string> pool = eligibleNpcs
			.Where(n => !string.IsNullOrWhiteSpace(n))
			.Select(n => n.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
			.ToList();

		if (pool.Count == 0)
		{
			return result;
		}

		DeterministicRng rng = new(DeriveRollSeed(seed, effectiveTotalDay, normSeason, effectiveYear, isRaining, isMasqueradeEve, isDesertFestival));

		int desiredCount = isMasqueradeEve || isDesertFestival
			? rng.NextInt(4, MaxDailyVillagers + 1)
			: rng.NextInt(MinDailyVillagers, MaxDailyVillagers + 1);
		int pickCount = Math.Min(pool.Count, desiredCount);

		HashSet<string> usedHatIds = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> selectedNpcSet = new(StringComparer.OrdinalIgnoreCase);

		// 1. 互借衣橱：舞会前夕 / 沙漠节 / 强制调试必出 1 对，其余日子 18% 概率触发。
		bool shouldBorrow = forceBorrowPair
			|| isMasqueradeEve
			|| isDesertFestival
			|| rng.NextInt(0, 100) < DefaultBorrowChancePercent;

		if (shouldBorrow && pool.Count >= 2)
		{
			HashSet<string> poolSet = new(pool, StringComparer.OrdinalIgnoreCase);
			List<(string First, string Second)> availablePairs = new();
			for (int i = 0; i < FriendPairs.Length; i++)
			{
				(string a, string b) = FriendPairs[i];
				if (poolSet.Contains(a) && poolSet.Contains(b))
				{
					availablePairs.Add((ResolveCanonicalName(pool, a), ResolveCanonicalName(pool, b)));
				}
			}

			if (availablePairs.Count > 0)
			{
				(string first, string second) = availablePairs[rng.NextInt(0, availablePairs.Count)];
				bool swap = rng.NextInt(0, 2) == 1;
				string owner = swap ? second : first;
				string borrower = swap ? first : second;

				HatCatalogEntry borrowedHat = PickBorrowedHat(owner, normSeason, isRaining, isMasqueradeEve, isDesertFestival, ref rng);
				usedHatIds.Add(borrowedHat.HatId);
				selectedNpcSet.Add(borrower);

				string ownerDisplay = ResolveDisplay(owner, displayNameResolver);
				string borrowReason = Tr.Get("fashion.wardrobe.reason.borrowed", "跟{{owner}}借来换换口味",
					("owner", ownerDisplay));

				result.Outfits.Add(new NpcDailyOutfitRecord
				{
					NpcName = borrower,
					HatId = borrowedHat.HatId,
					HatDisplayName = borrowedHat.DefaultName,
					StyleTag = "borrowed",
					Reason = borrowReason,
					BorrowedFrom = owner,
					Day = dayOfMonth,
					Year = effectiveYear,
					Season = normSeason,
					TotalDay = effectiveTotalDay
				});

				result.Borrows.Add(new NpcBorrowPairRecord
				{
					PairId = $"borrow_{effectiveTotalDay}_{borrower.ToLowerInvariant()}_{owner.ToLowerInvariant()}",
					BorrowerNpc = borrower,
					OwnerNpc = owner,
					HatId = borrowedHat.HatId,
					ItemLabel = borrowedHat.DefaultName,
					Version = 1,
					Returned = false,
					ReturnedByFarmerId = 0,
					ReturnedByFarmerName = "",
					ReturnedDay = 0,
					Day = effectiveTotalDay
				});
			}
		}

		// 2. 从剩余候选村民中确定性洗牌补齐当日 2–5 位换装人选。
		List<string> remaining = pool.Where(n => !selectedNpcSet.Contains(n)).ToList();
		for (int i = remaining.Count - 1; i > 0; i--)
		{
			int j = rng.NextInt(0, i + 1);
			(remaining[i], remaining[j]) = (remaining[j], remaining[i]);
		}

		for (int i = 0; i < remaining.Count && result.Outfits.Count < pickCount; i++)
		{
			string npc = remaining[i];
			string moodTag = LookupMoodTag(npcMoodTags, npc);
			(HatCatalogEntry hat, string styleTag, string reason) = PickRegularHat(
				npc,
				normSeason,
				isRaining,
				isMasqueradeEve,
				isDesertFestival,
				moodTag,
				usedHatIds,
				ref rng);

			usedHatIds.Add(hat.HatId);
			selectedNpcSet.Add(npc);

			result.Outfits.Add(new NpcDailyOutfitRecord
			{
				NpcName = npc,
				HatId = hat.HatId,
				HatDisplayName = hat.DefaultName,
				StyleTag = styleTag,
				Reason = reason,
				BorrowedFrom = "",
				Day = dayOfMonth,
				Year = effectiveYear,
				Season = normSeason,
				TotalDay = effectiveTotalDay
			});
		}

		// 3. 为支持全身换装的步行成年村民确定性补齐上衣、下装与协调染色（轮椅/儿童/非人等保持仅戴帽）。
		for (int i = 0; i < result.Outfits.Count; i++)
		{
			NpcDailyOutfitRecord rec = result.Outfits[i];
			if (!NpcOutfitCatalog.SupportsFullBodyOutfit(rec.NpcName))
			{
				continue;
			}
			int outfitSeed = DeriveOutfitSubSeed(seed, effectiveTotalDay, effectiveYear, normSeason, rec.NpcName);
			NpcPickedFullOutfit picked = NpcOutfitCatalog.PickDailyOutfit(
				rec.NpcName,
				rec.StyleTag,
				normSeason,
				isRaining,
				isMasqueradeEve,
				isDesertFestival,
				rec.HatId,
				rec.HatDisplayName,
				outfitSeed);
			rec.ShirtId = picked.ShirtId;
			rec.ShirtDisplayName = picked.ShirtName;
			rec.ShirtColorHex = picked.ShirtColorHex;
			rec.PantsId = picked.PantsId;
			rec.PantsDisplayName = picked.PantsName;
			rec.PantsColorHex = picked.PantsColorHex;
		}

		return result;
	}

	/// <summary>将掷出的当日穿搭写入账本，并按自然日去重累加年度换装榜计数。</summary>
	public static void ApplyRollToBook(
		NpcWardrobeBook book,
		NpcWardrobeRollResult roll,
		int year,
		bool forceIncrementYearlyCount = false)
	{
		ArgumentNullException.ThrowIfNull(book);
		ArgumentNullException.ThrowIfNull(roll);

		book.TodayOutfits = roll.Outfits ?? new List<NpcDailyOutfitRecord>();
		book.TodayBorrows = roll.Borrows ?? new List<NpcBorrowPairRecord>();
		book.LastRolledTotalDay = roll.TotalDay;

		int effectiveYear = year > 0 ? year : (roll.Year > 0 ? roll.Year : 1);
		if (forceIncrementYearlyCount || book.LastCountedTotalDay != roll.TotalDay)
		{
			RecordOutfitCountsForYear(book, effectiveYear, book.TodayOutfits);
			book.LastCountedTotalDay = roll.TotalDay;
		}
	}

	/// <summary>累加指定年份各村民的换装次数（大小写不敏感合并，防 JSON 反序列化后出现重复键）。</summary>
	public static void RecordOutfitCountsForYear(NpcWardrobeBook book, int year, IEnumerable<NpcDailyOutfitRecord>? outfits)
	{
		ArgumentNullException.ThrowIfNull(book);
		if (outfits == null || year <= 0)
		{
			return;
		}
		book.YearlyOutfitCountByNpc ??= new Dictionary<int, Dictionary<string, int>>();
		if (!book.YearlyOutfitCountByNpc.TryGetValue(year, out Dictionary<string, int>? byNpc) || byNpc == null)
		{
			byNpc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			book.YearlyOutfitCountByNpc[year] = byNpc;
		}

		HashSet<string> countedThisCall = new(StringComparer.OrdinalIgnoreCase);
		foreach (NpcDailyOutfitRecord rec in outfits)
		{
			string npc = (rec?.NpcName ?? "").Trim();
			if (npc.Length == 0 || !countedThisCall.Add(npc))
			{
				continue;
			}
			string? existingKey = FindKeyIgnoreCase(byNpc, npc);
			if (existingKey != null)
			{
				byNpc[existingKey] = byNpc[existingKey] + 1;
			}
			else
			{
				byNpc[npc] = 1;
			}
		}
	}

	/// <summary>
	/// 纯 Core CAS 原子归还借衣状态机：
	/// 严格校验存在性 → 未归还 → 版本匹配；成功后递增 Version、写归还元数据并移除借衣人当日借衣穿戴标记。
	/// 彻底杜绝房主与客机并发归还或重放刷双倍好感。
	/// </summary>
	public static bool TryReturnBorrowed(
		NpcWardrobeBook book,
		string pairId,
		long expectedVersion,
		long farmerId,
		string farmerName,
		int todayTotalDay,
		out NpcBorrowPairRecord? updated,
		out string failReason)
	{
		updated = null;
		failReason = "";

		if (book == null || string.IsNullOrWhiteSpace(pairId))
		{
			failReason = FailNotFound;
			return false;
		}

		book.TodayBorrows ??= new List<NpcBorrowPairRecord>();
		string targetId = pairId.Trim();
		NpcBorrowPairRecord? pair = book.TodayBorrows.FirstOrDefault(
			b => b != null && string.Equals(b.PairId, targetId, StringComparison.OrdinalIgnoreCase));

		if (pair == null)
		{
			failReason = FailNotFound;
			return false;
		}

		if (pair.Returned)
		{
			updated = pair;
			failReason = FailAlreadyReturned;
			return false;
		}

		if (pair.Version != expectedVersion)
		{
			updated = pair;
			failReason = FailVersionConflict;
			return false;
		}

		pair.Returned = true;
		pair.Version = expectedVersion + 1;
		pair.ReturnedByFarmerId = farmerId;
		pair.ReturnedByFarmerName = (farmerName ?? "").Trim();
		pair.ReturnedDay = todayTotalDay;

		// 清理借衣人身上的借衣穿戴标记，使全服视觉与提示词即时同步。
		if (book.TodayOutfits != null && book.TodayOutfits.Count > 0)
		{
			book.TodayOutfits.RemoveAll(o =>
				o != null
				&& string.Equals(o.NpcName, pair.BorrowerNpc, StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(o.BorrowedFrom)
				&& string.Equals(o.BorrowedFrom, pair.OwnerNpc, StringComparison.OrdinalIgnoreCase));
		}

		updated = pair;
		return true;
	}

	/// <summary>将归还 CAS 失败码转换为玩家可见本地化提示。</summary>
	public static string FormatReturnFailMessage(string? failReason) => (failReason ?? "").Trim() switch
	{
		FailNotFound => Tr.Get("fashion.wardrobe.return.notFound", "没有找到待归还的借衣记录。"),
		FailAlreadyReturned => Tr.Get("fashion.wardrobe.return.alreadyReturned", "这件借来的配饰已经有人先一步归还了。"),
		FailVersionConflict => Tr.Get("fashion.wardrobe.return.versionConflict", "借衣状态刚刚更新，请重试。"),
		_ => Tr.Get("fashion.wardrobe.return.failed", "归还借来的配饰失败，请稍后再试。")
	};

	/// <summary>查询指定年份的“全镇换装王”（供 M3 年度图鉴复用；无数据时返回 ("", 0)）。</summary>
	public static (string NpcName, int Count) GetTopFashionVillager(NpcWardrobeBook? book, int year)
	{
		IReadOnlyList<(string NpcName, int Count)> board = GetYearlyLeaderboard(book, year, topN: 1);
		return board.Count > 0 ? board[0] : ("", 0);
	}

	/// <summary>查询指定年份换装次数前 N 名（按次数降序、名字字典序稳定决胜）。</summary>
	public static IReadOnlyList<(string NpcName, int Count)> GetYearlyLeaderboard(NpcWardrobeBook? book, int year, int topN = 5)
	{
		if (book?.YearlyOutfitCountByNpc == null || topN <= 0 || !book.YearlyOutfitCountByNpc.TryGetValue(year, out Dictionary<string, int>? raw) || raw == null || raw.Count == 0)
		{
			return Array.Empty<(string, int)>();
		}

		// 兼容反序列化后的大小写键合并
		Dictionary<string, int> merged = new(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, int> kv in raw)
		{
			string key = (kv.Key ?? "").Trim();
			if (key.Length == 0 || kv.Value <= 0)
			{
				continue;
			}
			merged[key] = merged.TryGetValue(key, out int prev) ? prev + kv.Value : kv.Value;
		}

		return merged
			.OrderByDescending(kv => kv.Value)
			.ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
			.Take(topN)
			.Select(kv => (kv.Key, kv.Value))
			.ToList();
	}

	// ---------------- DTO 与视觉映射转换 ----------------

	public static NpcDailyOutfitDto ToDto(NpcDailyOutfitRecord record)
	{
		ArgumentNullException.ThrowIfNull(record);
		int totalDay = record.TotalDay > 0
			? record.TotalDay
			: new GameDate(Math.Clamp(record.Day, 1, 28), NormalizeSeason(record.Season, 1), Math.Max(1, record.Year)).TotalDays;

		return new NpcDailyOutfitDto
		{
			NpcName = record.NpcName ?? "",
			HatId = record.HatId ?? "",
			HatName = string.IsNullOrWhiteSpace(record.HatDisplayName) ? GetDefaultHatName(record.HatId) : record.HatDisplayName,
			ShirtId = record.ShirtId ?? "",
			ShirtName = string.IsNullOrWhiteSpace(record.ShirtDisplayName)
				? NpcOutfitCatalog.GetDefaultShirtName(record.ShirtId)
				: record.ShirtDisplayName,
			ShirtColorHex = record.ShirtColorHex ?? "",
			PantsId = record.PantsId ?? "",
			PantsName = string.IsNullOrWhiteSpace(record.PantsDisplayName)
				? NpcOutfitCatalog.GetDefaultPantsName(record.PantsId)
				: record.PantsDisplayName,
			PantsColorHex = record.PantsColorHex ?? "",
			StyleTag = record.StyleTag ?? "",
			Reason = record.Reason ?? "",
			BorrowedFrom = record.BorrowedFrom ?? "",
			TotalDay = totalDay
		};
	}

	public static NpcDailyOutfitRecord FromDto(NpcDailyOutfitDto dto, int fallbackYear = 1, string fallbackSeason = "")
	{
		ArgumentNullException.ThrowIfNull(dto);
		int totalDay = dto.TotalDay;
		int year = totalDay > 0 ? ComputeYearFromTotalDay(totalDay) : Math.Max(1, fallbackYear);
		string season = totalDay > 0 ? ComputeSeasonFromTotalDay(totalDay) : NormalizeSeason(fallbackSeason, 1);
		int day = totalDay > 0 ? ComputeDayOfMonth(totalDay) : 1;

		return new NpcDailyOutfitRecord
		{
			NpcName = (dto.NpcName ?? "").Trim(),
			HatId = (dto.HatId ?? "").Trim(),
			HatDisplayName = string.IsNullOrWhiteSpace(dto.HatName) ? GetDefaultHatName(dto.HatId) : dto.HatName.Trim(),
			ShirtId = (dto.ShirtId ?? "").Trim(),
			ShirtDisplayName = string.IsNullOrWhiteSpace(dto.ShirtName)
				? NpcOutfitCatalog.GetDefaultShirtName(dto.ShirtId)
				: dto.ShirtName.Trim(),
			ShirtColorHex = (dto.ShirtColorHex ?? "").Trim(),
			PantsId = (dto.PantsId ?? "").Trim(),
			PantsDisplayName = string.IsNullOrWhiteSpace(dto.PantsName)
				? NpcOutfitCatalog.GetDefaultPantsName(dto.PantsId)
				: dto.PantsName.Trim(),
			PantsColorHex = (dto.PantsColorHex ?? "").Trim(),
			StyleTag = (dto.StyleTag ?? "").Trim(),
			Reason = (dto.Reason ?? "").Trim(),
			BorrowedFrom = (dto.BorrowedFrom ?? "").Trim(),
			Day = day,
			Year = year,
			Season = season,
			TotalDay = totalDay > 0 ? totalDay : new GameDate(day, season, year).TotalDays
		};
	}

	public static NpcBorrowPairDto ToDto(NpcBorrowPairRecord record)
	{
		ArgumentNullException.ThrowIfNull(record);
		return new NpcBorrowPairDto
		{
			PairId = record.PairId ?? "",
			OwnerNpc = record.OwnerNpc ?? "",
			BorrowerNpc = record.BorrowerNpc ?? "",
			ItemId = record.HatId ?? "",
			ItemName = string.IsNullOrWhiteSpace(record.ItemLabel) ? GetDefaultHatName(record.HatId) : record.ItemLabel,
			Version = record.Version,
			Returned = record.Returned,
			ReturnedByFarmerId = record.ReturnedByFarmerId
		};
	}

	public static NpcBorrowPairRecord FromDto(NpcBorrowPairDto dto, int fallbackTotalDay = 0)
	{
		ArgumentNullException.ThrowIfNull(dto);
		return new NpcBorrowPairRecord
		{
			PairId = (dto.PairId ?? "").Trim(),
			OwnerNpc = (dto.OwnerNpc ?? "").Trim(),
			BorrowerNpc = (dto.BorrowerNpc ?? "").Trim(),
			HatId = (dto.ItemId ?? "").Trim(),
			ItemLabel = string.IsNullOrWhiteSpace(dto.ItemName) ? GetDefaultHatName(dto.ItemId) : dto.ItemName.Trim(),
			Version = dto.Version,
			Returned = dto.Returned,
			ReturnedByFarmerId = dto.ReturnedByFarmerId,
			ReturnedByFarmerName = "",
			ReturnedDay = dto.Returned ? fallbackTotalDay : 0,
			Day = fallbackTotalDay
		};
	}

	public static Dictionary<string, string> ToVisualHatMap(
		IEnumerable<NpcDailyOutfitRecord>? outfits,
		Func<string, bool>? filter = null)
	{
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
		if (outfits == null)
		{
			return map;
		}
		foreach (NpcDailyOutfitRecord rec in outfits)
		{
			if (rec == null || string.IsNullOrWhiteSpace(rec.NpcName) || string.IsNullOrWhiteSpace(rec.HatId))
			{
				continue;
			}
			string npc = rec.NpcName.Trim();
			if (filter != null && !filter(npc))
			{
				continue;
			}
			map[npc] = rec.HatId.Trim();
		}
		return map;
	}

	public static Dictionary<string, string> ToVisualHatMap(
		IEnumerable<NpcDailyOutfitDto>? outfits,
		Func<string, bool>? filter = null)
	{
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
		if (outfits == null)
		{
			return map;
		}
		foreach (NpcDailyOutfitDto dto in outfits)
		{
			if (dto == null || string.IsNullOrWhiteSpace(dto.NpcName) || string.IsNullOrWhiteSpace(dto.HatId))
			{
				continue;
			}
			string npc = dto.NpcName.Trim();
			if (filter != null && !filter(npc))
			{
				continue;
			}
			map[npc] = dto.HatId.Trim();
		}
		return map;
	}

	public static Dictionary<string, NpcFullOutfitVisualSpec> ToVisualOutfitMap(
		IEnumerable<NpcDailyOutfitRecord>? outfits,
		Func<string, bool>? filter = null)
	{
		Dictionary<string, NpcFullOutfitVisualSpec> map = new(StringComparer.OrdinalIgnoreCase);
		if (outfits == null)
		{
			return map;
		}
		foreach (NpcDailyOutfitRecord rec in outfits)
		{
			if (rec == null || string.IsNullOrWhiteSpace(rec.NpcName))
			{
				continue;
			}
			string npc = rec.NpcName.Trim();
			if (!NpcOutfitCatalog.SupportsFullBodyOutfit(npc))
			{
				continue;
			}
			if (filter != null && !filter(npc))
			{
				continue;
			}
			string? shirtId = string.IsNullOrWhiteSpace(rec.ShirtId) ? null : rec.ShirtId.Trim();
			string? pantsId = string.IsNullOrWhiteSpace(rec.PantsId) ? null : rec.PantsId.Trim();
			if (shirtId == null && pantsId == null)
			{
				continue;
			}
			string? shirtColor = string.IsNullOrWhiteSpace(rec.ShirtColorHex) ? null : rec.ShirtColorHex.Trim();
			string? pantsColor = string.IsNullOrWhiteSpace(rec.PantsColorHex) ? null : rec.PantsColorHex.Trim();
			string? hatId = string.IsNullOrWhiteSpace(rec.HatId) ? null : rec.HatId.Trim();
			map[npc] = new NpcFullOutfitVisualSpec(npc, shirtId, shirtColor, pantsId, pantsColor, hatId);
		}
		return map;
	}

	public static Dictionary<string, NpcFullOutfitVisualSpec> ToVisualOutfitMap(
		IEnumerable<NpcDailyOutfitDto>? outfits,
		Func<string, bool>? filter = null)
	{
		Dictionary<string, NpcFullOutfitVisualSpec> map = new(StringComparer.OrdinalIgnoreCase);
		if (outfits == null)
		{
			return map;
		}
		foreach (NpcDailyOutfitDto dto in outfits)
		{
			if (dto == null || string.IsNullOrWhiteSpace(dto.NpcName))
			{
				continue;
			}
			string npc = dto.NpcName.Trim();
			if (!NpcOutfitCatalog.SupportsFullBodyOutfit(npc))
			{
				continue;
			}
			if (filter != null && !filter(npc))
			{
				continue;
			}
			string? shirtId = string.IsNullOrWhiteSpace(dto.ShirtId) ? null : dto.ShirtId.Trim();
			string? pantsId = string.IsNullOrWhiteSpace(dto.PantsId) ? null : dto.PantsId.Trim();
			if (shirtId == null && pantsId == null)
			{
				continue;
			}
			string? shirtColor = string.IsNullOrWhiteSpace(dto.ShirtColorHex) ? null : dto.ShirtColorHex.Trim();
			string? pantsColor = string.IsNullOrWhiteSpace(dto.PantsColorHex) ? null : dto.PantsColorHex.Trim();
			string? hatId = string.IsNullOrWhiteSpace(dto.HatId) ? null : dto.HatId.Trim();
			map[npc] = new NpcFullOutfitVisualSpec(npc, shirtId, shirtColor, pantsId, pantsColor, hatId);
		}
		return map;
	}

	// ---------------- 内部选帽与确定性伪随机 ----------------

	private static HatCatalogEntry PickBorrowedHat(
		string ownerNpc,
		string season,
		bool isRaining,
		bool isMasqueradeEve,
		bool isDesertFestival,
		ref DeterministicRng rng)
	{
		if (NpcFavoriteHatIds.TryGetValue(ownerNpc, out string[]? favs) && favs.Length > 0)
		{
			return ResolveCatalog(favs[rng.NextInt(0, favs.Length)]);
		}
		string[] fallbackPool = isRaining
			? RainPoolIds
			: isMasqueradeEve
				? MasqueradePoolIds
				: isDesertFestival
					? DesertPoolIds
					: SeasonPool(season);
		return ResolveCatalog(fallbackPool[rng.NextInt(0, fallbackPool.Length)]);
	}

	private static (HatCatalogEntry Hat, string StyleTag, string Reason) PickRegularHat(
		string npc,
		string season,
		bool isRaining,
		bool isMasqueradeEve,
		bool isDesertFestival,
		string moodTag,
		HashSet<string> usedHatIds,
		ref DeterministicRng rng)
	{
		NpcFavoriteHatIds.TryGetValue(npc, out string[]? favs);
		bool hasFavs = favs is { Length: > 0 };

		if (isRaining && rng.NextInt(0, 100) < 82)
		{
			return (
				PickFromPool(RainPoolIds, usedHatIds, ref rng),
				"rain",
				Tr.Get("fashion.wardrobe.reason.rain", "下雨天戴上防雨行头出门"));
		}

		if (isMasqueradeEve && rng.NextInt(0, 100) < 85)
		{
			return (
				PickFromPool(MasqueradePoolIds, usedHatIds, ref rng),
				"masquerade",
				Tr.Get("fashion.wardrobe.reason.masquerade", "为星落餐吧换装舞会提前试搭造型"));
		}

		if (isDesertFestival && rng.NextInt(0, 100) < 85)
		{
			return (
				PickFromPool(DesertPoolIds, usedHatIds, ref rng),
				"desert",
				Tr.Get("fashion.wardrobe.reason.desert", "趁着沙漠节换上清爽度假风配饰"));
		}

		if (string.Equals(season, "winter", StringComparison.Ordinal) && rng.NextInt(0, 100) < 82)
		{
			return (
				PickFromPool(WinterPoolIds, usedHatIds, ref rng),
				"winter",
				Tr.Get("fashion.wardrobe.reason.winter", "天冷换上暖和的冬日帽饰"));
		}

		if (moodTag is "excited" or "happy" && rng.NextInt(0, 100) < 42)
		{
			return (
				PickFromPool(CheerfulMoodPoolIds, usedHatIds, ref rng),
				"mood_happy",
				Tr.Get("fashion.wardrobe.reason.happy", "今天心情不错，特意打扮了一番"));
		}

		if (moodTag is "melancholic" or "irritated" && rng.NextInt(0, 100) < 48)
		{
			return (
				PickFromPool(CozyMoodPoolIds, usedHatIds, ref rng),
				"mood_cozy",
				Tr.Get("fashion.wardrobe.reason.cozy", "想低调放松一下，随手挑了顶顺手的帽子"));
		}

		if (hasFavs && rng.NextInt(0, 100) < 55)
		{
			return (
				PickFromPool(favs!, usedHatIds, ref rng),
				"personality",
				Tr.Get("fashion.wardrobe.reason.personal", "翻衣橱时挑中了平时最合心意的那一顶"));
		}

		string[] seasonPool = SeasonPool(season);
		return (
			PickFromPool(seasonPool, usedHatIds, ref rng),
			season,
			SeasonReason(season));
	}

	private static HatCatalogEntry PickFromPool(string[] poolIds, HashSet<string> usedHatIds, ref DeterministicRng rng)
	{
		List<string> unused = new(poolIds.Length);
		for (int i = 0; i < poolIds.Length; i++)
		{
			if (!usedHatIds.Contains(poolIds[i]))
			{
				unused.Add(poolIds[i]);
			}
		}
		string pickedId = unused.Count > 0
			? unused[rng.NextInt(0, unused.Count)]
			: poolIds[rng.NextInt(0, poolIds.Length)];
		return ResolveCatalog(pickedId);
	}

	private static HatCatalogEntry ResolveCatalog(string hatId) =>
		CatalogMap.TryGetValue(hatId, out HatCatalogEntry? entry) ? entry : CatalogList[0];

	private static string[] SeasonPool(string season) => season switch
	{
		"summer" => SummerPoolIds,
		"fall" => FallPoolIds,
		"winter" => WinterPoolIds,
		_ => SpringPoolIds
	};

	private static string SeasonReason(string season) => season switch
	{
		"summer" => Tr.Get("fashion.wardrobe.reason.summer", "大太阳天戴上清爽遮阳配饰"),
		"fall" => Tr.Get("fashion.wardrobe.reason.fall", "秋意渐浓，换顶应景的秋日帽子"),
		"winter" => Tr.Get("fashion.wardrobe.reason.winter", "天冷换上暖和的冬日帽饰"),
		_ => Tr.Get("fashion.wardrobe.reason.spring", "趁春风正好换个轻快新造型")
	};

	private static string LookupMoodTag(IReadOnlyDictionary<string, string>? npcMoodTags, string npcName)
	{
		if (npcMoodTags == null || npcMoodTags.Count == 0)
		{
			return "neutral";
		}
		if (npcMoodTags.TryGetValue(npcName, out string? direct) && !string.IsNullOrWhiteSpace(direct))
		{
			return direct.Trim().ToLowerInvariant();
		}
		foreach (KeyValuePair<string, string> kv in npcMoodTags)
		{
			if (string.Equals(kv.Key, npcName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
			{
				return kv.Value.Trim().ToLowerInvariant();
			}
		}
		return "neutral";
	}

	private static string ResolveCanonicalName(List<string> pool, string target)
	{
		for (int i = 0; i < pool.Count; i++)
		{
			if (string.Equals(pool[i], target, StringComparison.OrdinalIgnoreCase))
			{
				return pool[i];
			}
		}
		return target;
	}

	private static string ResolveDisplay(string npcName, Func<string, string>? resolver)
	{
		if (resolver == null)
		{
			return npcName;
		}
		string? resolved = resolver(npcName);
		return string.IsNullOrWhiteSpace(resolved) ? npcName : resolved.Trim();
	}

	private static string? FindKeyIgnoreCase(Dictionary<string, int> dict, string target)
	{
		if (dict.ContainsKey(target))
		{
			return target;
		}
		foreach (string key in dict.Keys)
		{
			if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase))
			{
				return key;
			}
		}
		return null;
	}

	private static string NormalizeSeason(string? season, int totalDay)
	{
		string clean = (season ?? "").Trim().ToLowerInvariant();
		return clean switch
		{
			"spring" or "summer" or "fall" or "winter" => clean,
			_ => ComputeSeasonFromTotalDay(totalDay)
		};
	}

	private static int ComputeDayOfMonth(int totalDay) =>
		totalDay > 0 ? ((totalDay - 1) % 28) + 1 : 1;

	private static int ComputeYearFromTotalDay(int totalDay) =>
		totalDay > 0 ? ((totalDay - 1) / 112) + 1 : 1;

	private static string ComputeSeasonFromTotalDay(int totalDay)
	{
		if (totalDay <= 0)
		{
			return "spring";
		}
		int idx = ((totalDay - 1) / 28) % 4;
		return idx switch
		{
			1 => "summer",
			2 => "fall",
			3 => "winter",
			_ => "spring"
		};
	}

	private static uint DeriveRollSeed(int seed, int totalDay, string season, int year, bool isRaining, bool isMasqueradeEve, bool isDesertFestival)
	{
		unchecked
		{
			uint h = 2166136261u;
			h = Mix(h, (uint)seed);
			h = Mix(h, (uint)totalDay);
			h = Mix(h, (uint)year);
			h = Mix(h, (uint)GameDate.SeasonIndex(season));
			uint flags = (isRaining ? 1u : 0u) | (isMasqueradeEve ? 2u : 0u) | (isDesertFestival ? 4u : 0u);
			h = Mix(h, flags);
			h ^= h >> 16;
			h *= 0x7feb352du;
			h ^= h >> 15;
			h *= 0x846ca68bu;
			h ^= h >> 16;
			return h == 0u ? 0x9e3779b9u : h;
		}
	}

	private static uint Mix(uint hash, uint value)
	{
		unchecked
		{
			hash ^= value;
			return hash * 16777619u;
		}
	}

	private static int DeriveOutfitSubSeed(int seed, int totalDay, int year, string season, string npcName)
	{
		unchecked
		{
			uint h = 2166136261u;
			h = Mix(h, (uint)seed);
			h = Mix(h, (uint)totalDay);
			h = Mix(h, (uint)year);
			h = Mix(h, (uint)GameDate.SeasonIndex(season));
			for (int i = 0; i < npcName.Length; i++)
			{
				char c = npcName[i];
				if (c >= 'A' && c <= 'Z')
				{
					c = (char)(c + 32);
				}
				h = Mix(h, c);
			}
			h ^= h >> 16;
			h *= 0x7feb352du;
			h ^= h >> 15;
			h *= 0x846ca68bu;
			h ^= h >> 16;
			return (int)h;
		}
	}

	private struct DeterministicRng
	{
		private uint _state;

		public DeterministicRng(uint seed)
		{
			_state = seed == 0u ? 0x6d2b79f5u : seed;
		}

		public uint NextUInt()
		{
			unchecked
			{
				uint x = _state;
				x ^= x << 13;
				x ^= x >> 17;
				x ^= x << 5;
				_state = x;
				return x;
			}
		}

		public int NextInt(int minInclusive, int maxExclusive)
		{
			if (maxExclusive <= minInclusive)
			{
				return minInclusive;
			}
			uint span = (uint)(maxExclusive - minInclusive);
			return minInclusive + (int)(NextUInt() % span);
		}
	}
}
