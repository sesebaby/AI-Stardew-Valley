using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;

namespace AISV.Core.Store;

/// <summary>熟客等级：路人 → 熟客 → 银卡 → 金卡。</summary>
public enum VipTier
{
	Passerby = 0,
	Regular = 1,
	Silver = 2,
	Gold = 3
}

/// <summary>每周心愿单中的一类货及其来源（persona / season / memory）。</summary>
public sealed class WishlistGroup
{
	public string Group { get; set; } = "";

	public string Source { get; set; } = "persona";
}

/// <summary>农夫小超市熟客档案。</summary>
public sealed class VipProfile
{
	public string Npc { get; set; } = "";

	public int Visits { get; set; }

	public int TotalSpent { get; set; }

	public int ConsecutiveBuys { get; set; }

	public int ConsecutiveMisses { get; set; }

	public int LastVisitDay { get; set; } = -1;

	public int ListWeek { get; set; } = -1;

	public List<WishlistGroup> Wishlist { get; set; } = new();
}

/// <summary>熟客成长与三源每周心愿单规则。</summary>
public static class MartVipRules
{
	public const string SourcePersona = "persona";
	public const string SourceSeason = "season";
	public const string SourceMemory = "memory";

	private static readonly string[] FallbackGroups =
	{
		Goods.Vegetable,
		Goods.Fruit,
		Goods.Flower,
		Goods.Fish,
		Goods.Animal,
		Goods.Artisan,
		Goods.Food,
		Goods.Forage,
		Goods.Mineral,
		Goods.Artifact
	};

	public static VipTier TierOf(int visits, int spent)
	{
		if (visits >= 16 && spent >= 8000)
		{
			return VipTier.Gold;
		}
		if (visits >= 8 && spent >= 2500)
		{
			return VipTier.Silver;
		}
		if (visits >= 3)
		{
			return VipTier.Regular;
		}
		return VipTier.Passerby;
	}

	public static VipTier TierOf(VipProfile? profile) => profile == null ? VipTier.Passerby : TierOf(profile.Visits, profile.TotalSpent);

	public static double ToleranceBonus(VipTier tier) => tier switch
	{
		VipTier.Regular => 0.05,
		VipTier.Silver => 0.08,
		VipTier.Gold => 0.12,
		_ => 0.0
	};

	public static double BudgetMultiplier(VipTier tier) => tier switch
	{
		VipTier.Silver => 1.10,
		VipTier.Gold => 1.20,
		_ => 1.0
	};

	/// <summary>
	/// 生成本周 3～4 类心愿清单：50% 人设偏好 + 30% 季节与天气 + 20% 聊天记忆，保留来源标签且不重复。
	/// </summary>
	public static List<WishlistGroup> BuildWeeklyList(
		string npc,
		string season,
		bool rain,
		IReadOnlyList<string>? personaGroups,
		IReadOnlyList<string>? memoryGroups,
		int week,
		ulong seed)
	{
		ulong state = MixSeed(seed, week, npc ?? "");
		int targetCount = 3 + (int)(NextUInt64(ref state) % 2);

		List<string> personaPool = NormalizeGroups(personaGroups);
		List<string> memoryPool = NormalizeGroups(memoryGroups);
		List<(string Group, double Weight)> seasonPool = BuildSeasonPool(season, rain);

		List<WishlistGroup> result = new List<WishlistGroup>(targetCount);
		HashSet<string> picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < targetCount; i++)
		{
			List<string> availPersona = personaPool.Where(g => !picked.Contains(g)).ToList();
			List<(string Group, double Weight)> availSeason = seasonPool.Where(x => !picked.Contains(x.Group)).ToList();
			List<string> availMemory = memoryPool.Where(g => !picked.Contains(g)).ToList();

			double wPersona = availPersona.Count > 0 ? 0.50 : 0.0;
			double wSeason = availSeason.Count > 0 ? 0.30 : 0.0;
			double wMemory = availMemory.Count > 0 ? 0.20 : 0.0;
			double totalW = wPersona + wSeason + wMemory;

			if (totalW <= 0)
			{
				string? fallback = PickUnusedFallback(picked, ref state);
				if (fallback == null)
				{
					break;
				}
				picked.Add(fallback);
				result.Add(new WishlistGroup { Group = fallback, Source = SourceSeason });
				continue;
			}

			double roll = NextDouble(ref state) * totalW;
			if (roll < wPersona)
			{
				string g = availPersona[(int)(NextUInt64(ref state) % (ulong)availPersona.Count)];
				picked.Add(g);
				result.Add(new WishlistGroup { Group = g, Source = SourcePersona });
			}
			else if (roll < wPersona + wSeason)
			{
				string g = PickWeighted(availSeason, ref state);
				picked.Add(g);
				result.Add(new WishlistGroup { Group = g, Source = SourceSeason });
			}
			else
			{
				string g = availMemory[(int)(NextUInt64(ref state) % (ulong)availMemory.Count)];
				picked.Add(g);
				result.Add(new WishlistGroup { Group = g, Source = SourceMemory });
			}
		}

		return result;
	}

	public static void RecordVisit(
		VipProfile? profile,
		int today,
		int spent,
		bool bought,
		out bool referralGossip,
		out bool missComplaint)
	{
		if (profile == null)
		{
			referralGossip = false;
			missComplaint = false;
			return;
		}
		profile.Visits++;
		profile.TotalSpent += Math.Max(0, spent);
		profile.LastVisitDay = today;
		if (bought)
		{
			profile.ConsecutiveBuys++;
			profile.ConsecutiveMisses = 0;
			referralGossip = profile.ConsecutiveBuys > 0 && profile.ConsecutiveBuys % 3 == 0;
			missComplaint = false;
		}
		else
		{
			profile.ConsecutiveBuys = 0;
			profile.ConsecutiveMisses++;
			referralGossip = false;
			missComplaint = profile.ConsecutiveMisses >= 2;
		}
	}

	private static List<string> NormalizeGroups(IReadOnlyList<string>? raw)
	{
		List<string> list = new List<string>();
		if (raw == null)
		{
			return list;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string? g in raw)
		{
			if (string.IsNullOrWhiteSpace(g))
			{
				continue;
			}
			string? canonical = Goods.All.FirstOrDefault(x => x.Equals(g.Trim(), StringComparison.OrdinalIgnoreCase));
			if (canonical != null && seen.Add(canonical))
			{
				list.Add(canonical);
			}
		}
		return list;
	}

	private static List<(string Group, double Weight)> BuildSeasonPool(string season, bool rain)
	{
		string norm = SeasonalPromoRules.NormalizeSeason(season);
		List<(string Group, double Weight)> pool = norm switch
		{
			"summer" => new List<(string, double)> { (Goods.Fruit, 1.5), (Goods.Fish, 1.5) },
			"fall" => new List<(string, double)> { (Goods.Artisan, 1.5), (Goods.Vegetable, 1.5) },
			"winter" => new List<(string, double)> { (Goods.Food, 1.5), (Goods.Mineral, 1.5) },
			_ => new List<(string, double)> { (Goods.Vegetable, 1.5), (Goods.Flower, 1.5) }
		};
		if (rain)
		{
			AddOrBoost(pool, Goods.Fish, 2.5);
			AddOrBoost(pool, Goods.Food, 2.2);
		}
		return pool;
	}

	private static void AddOrBoost(List<(string Group, double Weight)> pool, string group, double boost)
	{
		int idx = pool.FindIndex(x => x.Group == group);
		if (idx >= 0)
		{
			pool[idx] = (group, pool[idx].Weight + boost);
		}
		else
		{
			pool.Add((group, boost));
		}
	}

	private static string PickWeighted(List<(string Group, double Weight)> pool, ref ulong state)
	{
		double total = pool.Sum(x => x.Weight);
		double at = NextDouble(ref state) * total;
		foreach ((string g, double w) in pool)
		{
			at -= w;
			if (at <= 0)
			{
				return g;
			}
		}
		return pool[^1].Group;
	}

	private static string? PickUnusedFallback(HashSet<string> picked, ref ulong state)
	{
		List<string> avail = FallbackGroups.Where(g => !picked.Contains(g)).ToList();
		if (avail.Count == 0)
		{
			return null;
		}
		return avail[(int)(NextUInt64(ref state) % (ulong)avail.Count)];
	}

	internal static ulong MixSeed(ulong seed, int salt, string text)
	{
		ulong h = 14695981039346656037UL ^ seed ^ (ulong)(uint)salt * 0x9E3779B97F4A7C15UL;
		foreach (char ch in text)
		{
			h ^= ch;
			h *= 1099511628211UL;
		}
		return h == 0 ? 0x9E3779B97F4A7C15UL : h;
	}

	internal static ulong NextUInt64(ref ulong state)
	{
		state += 0x9E3779B97F4A7C15UL;
		ulong z = state;
		z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
		z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
		return z ^ (z >> 31);
	}

	internal static double NextDouble(ref ulong state) => (NextUInt64(ref state) >> 11) * (1.0 / (1UL << 53));
}

/// <summary>季节主题大促周。</summary>
public sealed record SeasonalPromo(string Id, string Title, string Season, int StartDay, int EndDay, string[] BoostGroups, double DemandMult, double TrafficBonus);

/// <summary>当前或即将到来的主题大促周。</summary>
public sealed record UpcomingSeasonalPromo(SeasonalPromo Promo, int DaysUntil);

/// <summary>四季主题大促日历（每季第 8～14 天、第 22～28 天）。</summary>
public static class SeasonalPromoRules
{
	private static readonly string[] SeasonOrder = { "spring", "summer", "fall", "winter" };

	public static readonly SeasonalPromo[] All =
	{
		new("spring_berry", "春草莓甜品周", "spring", 8, 14, new[] { Goods.Fruit, Goods.Food }, 1.35, 0.20),
		new("spring_flower", "花舞鲜花礼周", "spring", 22, 28, new[] { Goods.Flower, Goods.Artisan }, 1.40, 0.25),
		new("summer_chill", "夏日冰饮解暑周", "summer", 8, 14, new[] { Goods.Fruit, Goods.Artisan, Goods.Food }, 1.35, 0.20),
		new("summer_nightmarket", "夜市海鲜特惠周", "summer", 22, 28, new[] { Goods.Fish, Goods.Food }, 1.40, 0.25),
		new("fall_brew", "秋收工匠酿造周", "fall", 8, 14, new[] { Goods.Artisan, Goods.Vegetable }, 1.40, 0.25),
		new("fall_spooks", "万灵节美食狂欢周", "fall", 22, 28, new[] { Goods.Vegetable, Goods.Food, Goods.Fruit }, 1.35, 0.20),
		new("winter_warm", "暖冬热食热饮周", "winter", 8, 14, new[] { Goods.Food, Goods.Artisan }, 1.35, 0.20),
		new("winter_star", "冬日星礼盒臻选周", "winter", 22, 28, new[] { Goods.Artisan, Goods.Artifact, Goods.Mineral }, 1.45, 0.30)
	};

	public static string NormalizeSeason(string? season) => (season ?? "").Trim().ToLowerInvariant() switch
	{
		"1" or "summer" or "夏" => "summer",
		"2" or "fall" or "autumn" or "秋" => "fall",
		"3" or "winter" or "冬" => "winter",
		_ => "spring"
	};

	public static string LocalizedTitle(SeasonalPromo promo) => Tr.Get($"mart.promo.{promo.Id}", promo.Title);

	public static SeasonalPromo? Active(string season, int dayOfMonth)
	{
		string s = NormalizeSeason(season);
		return All.FirstOrDefault(p => p.Season == s && dayOfMonth >= p.StartDay && dayOfMonth <= p.EndDay);
	}

	public static UpcomingSeasonalPromo? Upcoming(string season, int dayOfMonth, int withinDays = 7)
	{
		SeasonalPromo? active = Active(season, dayOfMonth);
		if (active != null)
		{
			return new UpcomingSeasonalPromo(active, 0);
		}
		string s = NormalizeSeason(season);
		int sIdx = Array.IndexOf(SeasonOrder, s);
		if (sIdx < 0)
		{
			sIdx = 0;
		}
		SeasonalPromo? best = null;
		int bestDays = int.MaxValue;
		foreach (SeasonalPromo p in All)
		{
			int daysUntil;
			if (p.Season == s && p.StartDay > dayOfMonth)
			{
				daysUntil = p.StartDay - dayOfMonth;
			}
			else
			{
				int pIdx = Array.IndexOf(SeasonOrder, p.Season);
				int seasonDiff = (pIdx - sIdx + 4) % 4;
				if (seasonDiff == 0)
				{
					seasonDiff = 4;
				}
				daysUntil = (28 - dayOfMonth) + (seasonDiff - 1) * 28 + p.StartDay;
			}
			if (daysUntil > 0 && daysUntil <= withinDays && daysUntil < bestDays)
			{
				best = p;
				bestDays = daysUntil;
			}
		}
		return best == null ? null : new UpcomingSeasonalPromo(best, bestDays);
	}

	public static double DemandBoost(string season, int dayOfMonth, string group)
	{
		if (string.IsNullOrWhiteSpace(group))
		{
			return 1.0;
		}
		SeasonalPromo? active = Active(season, dayOfMonth);
		return active != null && active.BoostGroups.Contains(group.Trim(), StringComparer.OrdinalIgnoreCase) ? active.DemandMult : 1.0;
	}

	public static double TrafficBoost(string season, int dayOfMonth) => Active(season, dayOfMonth)?.TrafficBonus ?? 0.0;
}

/// <summary>店员四维成长轴。</summary>
public enum StaffAxis
{
	Cashier,
	Stocker,
	Service,
	Security
}

/// <summary>店员日常职场小事件。</summary>
public sealed record StaffEvent(string Code, string Line, int XPDelta, string Axis, bool SuggestsRestock);

/// <summary>店员职场日志条目（存档最多保留 20 条）。</summary>
public sealed class StaffEventLog
{
	public int Day { get; set; }

	public string Npc { get; set; } = "";

	public string Role { get; set; } = "";

	public string Text { get; set; } = "";
}

/// <summary>店员四维成长等级与职场事件规则。</summary>
public static class StaffGrowthRules
{
	public static readonly int[] LevelThresholds = { 0, 40, 110, 220, 380 };

	public static int LevelForXp(int xp) => xp >= 380 ? 5 : xp >= 220 ? 4 : xp >= 110 ? 3 : xp >= 40 ? 2 : 1;

	public static int NextLevelXp(int level) => level switch
	{
		<= 1 => 40,
		2 => 110,
		3 => 220,
		_ => 380
	};

	public static int CheckoutTicks(int cashierLv) => Math.Clamp(90 - (cashierLv - 1) * 11, 45, 90);

	public static double ShelfLifeBonus(int stockerLv) => Math.Clamp((stockerLv - 1) * 0.10, 0, 0.40);

	public static double ReviewPenaltyScale(int serviceLv) => Math.Clamp(1.0 - (serviceLv - 1) * 0.15, 0.40, 1.0);

	public static double SecurityBlockChance(int securityLv) => Math.Clamp(0.25 + (securityLv - 1) * 0.15, 0.25, 0.85);

	public static int GetXp(Clerk? clerk, StaffAxis axis)
	{
		if (clerk == null)
		{
			return 0;
		}
		return axis switch
		{
			StaffAxis.Cashier => clerk.CashierXp,
			StaffAxis.Stocker => clerk.StockerXp,
			StaffAxis.Service => clerk.ServiceXp,
			StaffAxis.Security => clerk.SecurityXp,
			_ => 0
		};
	}

	public static void AddXp(Clerk? clerk, string axis, int delta)
	{
		if (clerk == null || delta == 0)
		{
			return;
		}
		switch ((axis ?? "").Trim().ToLowerInvariant())
		{
			case "cashier":
				clerk.CashierXp = Math.Max(0, clerk.CashierXp + delta);
				break;
			case "stocker":
				clerk.StockerXp = Math.Max(0, clerk.StockerXp + delta);
				break;
			case "service":
				clerk.ServiceXp = Math.Max(0, clerk.ServiceXp + delta);
				break;
			case "security":
				clerk.SecurityXp = Math.Max(0, clerk.SecurityXp + delta);
				break;
		}
	}

	public const int InitialTalentXp = 45;

	/// <summary>按自定义 NPC 职业、旅居定位与性格标签赋予开局 Lv 2（45 XP）对应天赋轴。</summary>
	public static (int CashierXp, int StockerXp, int ServiceXp, int SecurityXp, StaffAxis? PrimaryAxis) InitialXpForOccupation(
		string? occupation,
		string? roleTag,
		string? traits)
	{
		string occ = (occupation ?? "").Trim();
		string role = (roleTag ?? "").Trim();
		string traitText = (traits ?? "").Trim();

		if (role.Equals("Adventurer", StringComparison.OrdinalIgnoreCase)
			|| ContainsAny(occ, "钓客", "angler", "冒险", "adventurer"))
		{
			return (0, 0, 0, InitialTalentXp, StaffAxis.Security);
		}
		if (ContainsAny(occ, "杂货", "商", "merchant", "shopkeeper"))
		{
			return (InitialTalentXp, 0, 0, 0, StaffAxis.Cashier);
		}
		if (ContainsAny(occ, "草药", "植物", "手工艺", "面包", "甜点", "botanist", "artisan", "baker"))
		{
			return (0, InitialTalentXp, 0, 0, StaffAxis.Stocker);
		}
		if (ContainsAny(occ, "乐手", "画师", "民俗", "musician", "painter", "archivist")
			|| ContainsAny(traitText, "热心肠", "乐观", "warm", "optimistic"))
		{
			return (0, 0, InitialTalentXp, 0, StaffAxis.Service);
		}
		return (0, 0, 0, 0, null);
	}

	private static bool ContainsAny(string text, params string[] keywords)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		for (int i = 0; i < keywords.Length; i++)
		{
			if (text.Contains(keywords[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	public static StaffEvent RollWorkplaceEvent(
		string npc,
		string role,
		int day,
		ulong seed,
		string? displayName = null,
		string? occupation = null)
	{
		string npcId = npc ?? "";
		ulong state = MartVipRules.MixSeed(seed, day, npcId + "|" + (role ?? ""));
		int roll = (int)(MartVipRules.NextUInt64(ref state) % 100);
		string name = !string.IsNullOrWhiteSpace(displayName)
			? displayName.Trim()
			: string.IsNullOrWhiteSpace(npcId)
				? Tr.Get("mart.staff.defaultName", "店员")
				: npcId;

		if (npcId.Equals("Sam", StringComparison.OrdinalIgnoreCase))
		{
			if (roll < 35)
			{
				return new StaffEvent(
					"sam_headphones",
					Tr.Get("mart.staff.event.samHeadphones", "山姆戴着耳机随节拍晃头，差点没听见柜台那边在叫人。"),
					0,
					"cashier",
					false);
			}
			if (roll < 75)
			{
				return new StaffEvent(
					"sam_restock",
					Tr.Get("mart.staff.event.samRestock", "山姆顺手把快空的热销货架补齐了一轮，还提醒你盯紧库存。"),
					12,
					"stocker",
					true);
			}
		}
		else if (npcId.Equals("Shane", StringComparison.OrdinalIgnoreCase))
		{
			if (roll < 35)
			{
				return new StaffEvent(
					"shane_wine",
					Tr.Get("mart.staff.event.shaneWine", "谢恩盯着工匠酒架发了会儿呆，叹了口气又接着干活。"),
					0,
					"service",
					false);
			}
			if (roll < 75)
			{
				return new StaffEvent(
					"shane_security",
					Tr.Get("mart.staff.event.shaneSecurity", "谢恩一眼揪住想顺手牵羊的家伙，把货稳稳追了回来。"),
					15,
					"security",
					false);
			}
		}

		bool isCustomNpc = npcId.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase)
			|| !string.IsNullOrWhiteSpace(occupation);
		if (isCustomNpc && roll < 44)
		{
			StaffAxis? occAxis = InitialXpForOccupation(occupation, null, null).PrimaryAxis;
			int customPick = occAxis.HasValue && roll < 28
				? occAxis.Value switch
				{
					StaffAxis.Cashier => 0,
					StaffAxis.Stocker => 1,
					StaffAxis.Service => 2,
					_ => 3
				}
				: (int)(MartVipRules.NextUInt64(ref state) % 4);
			return customPick switch
			{
				0 => new StaffEvent(
					"custom_merchant_tally",
					Tr.Get("mart.staff.event.customMerchantTally", "{{npc}}拿出随身小账本利落地核完了零钱与价签，忙峰期收银一点没卡壳。", ("npc", name)),
					12,
					"cashier",
					false),
				1 => new StaffEvent(
					"custom_artisan_display",
					Tr.Get("mart.staff.event.customArtisanDisplay", "{{npc}}凭着手艺人的眼光重新搭了陈列区，货架立刻亮眼了不少，还顺手记下了缺货清单。", ("npc", name)),
					12,
					"stocker",
					true),
				2 => new StaffEvent(
					"custom_story_charm",
					Tr.Get("mart.staff.event.customStoryCharm", "{{npc}}边迎客边和街坊聊起远方见闻，把不少路过的客人逗得顺手又挑了几样货。", ("npc", name)),
					12,
					"service",
					false),
				_ => new StaffEvent(
					"custom_adventurer_watch",
					Tr.Get("mart.staff.event.customAdventurerWatch", "{{npc}}常年在外历练练出了好眼力，一眼识破角落里的可疑举动并稳稳拦了下来。", ("npc", name)),
					12,
					"security",
					false)
			};
		}

		int variant = (int)(MartVipRules.NextUInt64(ref state) % 3);

		if (roll >= 82)
		{
			string line = variant switch
			{
				0 => Tr.Get("mart.staff.event.alertSecurity", "{{npc}}巡店时留了个心眼，顺手拦下了一起可疑顺手牵羊。", ("npc", name)),
				1 => Tr.Get("mart.staff.event.alertSecurity.1", "{{npc}}盯着角落里的动静多看了两眼，及时保住了货架上的好货。", ("npc", name)),
				_ => Tr.Get("mart.staff.event.alertSecurity.2", "{{npc}}整理货架时眼尖发现不对劲，三两句话就稳住了局面。", ("npc", name))
			};
			return new StaffEvent("alert_security", line, 10, "security", false);
		}

		return (role ?? "").Trim().ToLowerInvariant() switch
		{
			Staff.Cashier => new StaffEvent(
				"diligent_cashier",
				variant switch
				{
					0 => Tr.Get("mart.staff.event.diligentCashier", "{{npc}}今天手脚麻利，收银台前几乎没排过队。", ("npc", name)),
					1 => Tr.Get("mart.staff.event.diligentCashier.1", "{{npc}}找零又快又准，忙峰期也把收银台打理得井井有条。", ("npc", name)),
					_ => Tr.Get("mart.staff.event.diligentCashier.2", "{{npc}}一边利落算账装袋，一边还能笑着和街坊聊两句。", ("npc", name))
				},
				10,
				"cashier",
				false),
			Staff.Stocker => new StaffEvent(
				"diligent_stocker",
				variant switch
				{
					0 => Tr.Get("mart.staff.event.diligentStocker", "{{npc}}把货架按新鲜度前移码齐，还不忘提醒快缺货的品类。", ("npc", name)),
					1 => Tr.Get("mart.staff.event.diligentStocker.1", "{{npc}}趁空档把冷柜和货架擦得锃亮，顺带盘清了底仓余货。", ("npc", name)),
					_ => Tr.Get("mart.staff.event.diligentStocker.2", "{{npc}}把热销品都摆到了最顺手的位置，还记下了几样该补的货。", ("npc", name))
				},
				10,
				"stocker",
				true),
			_ => new StaffEvent(
				"diligent_service",
				variant switch
				{
					0 => Tr.Get("mart.staff.event.diligentService", "{{npc}}笑眯眯地迎客导购，不少熟客临走都夸店里热闹舒心。", ("npc", name)),
					1 => Tr.Get("mart.staff.event.diligentService.1", "{{npc}}耐心地给新客人介绍当季好货，好几位顺手多拿了两样。", ("npc", name)),
					_ => Tr.Get("mart.staff.event.diligentService.2", "{{npc}}记住了几位老街坊常买的东西，刚进门就把人逗乐了。", ("npc", name))
				},
				10,
				"service",
				false)
		};
	}
}

/// <summary>皮埃尔商战 4 种结局标识。</summary>
public static class PierreEndings
{
	public const string DirectSupply = "direct_supply";
	public const string JointTourism = "joint_tourism";
	public const string MonopolyPolarized = "monopoly";
	public const string GuildBoycott = "boycott";
	public const string None = "";
}

/// <summary>皮埃尔商战结局评估结果。</summary>
public sealed record PierreWarOutcome(
	string Ending,
	double SupplierMultiplier,
	double TrafficBonus,
	double WeekendTrafficBonus,
	double TrustFactor,
	string Summary);

/// <summary>皮埃尔信任度/敌意度与 4 结局判定规则。</summary>
public static class PierreWarRules
{
	public const double BoycottSupplierMarkup = 1.25;
	public const double BoycottTrafficPenalty = -0.15;
	public const double DirectSupplyDiscount = 0.85;
	public const double JointTourismWeekendTrafficBonus = 0.30;
	public const double MonopolyTrafficBonus = 0.25;
	public const double MonopolyTrustFactor = -0.15;

	public static PierreWarOutcome Evaluate(
		int trust,
		int hostility,
		bool partnered,
		int pierreHealth,
		int shopLevel,
		int fenceStrikes,
		int reputation,
		int boycottUntil,
		int today)
	{
		if (today <= boycottUntil || (hostility >= 80 && fenceStrikes >= 2 && trust < 30))
		{
			return new PierreWarOutcome(
				PierreEndings.GuildBoycott,
				Math.Clamp(BoycottSupplierMarkup, 0.70, 1.50),
				Math.Clamp(BoycottTrafficPenalty, -0.50, 0.50),
				0.0,
				0.0,
				Tr.Get("mart.pierre.ending.boycott", "行业抵制：货源进价上浮，客流受流言影响下滑。"));
		}

		if ((partnered || trust >= 85) && shopLevel >= 3)
		{
			return new PierreWarOutcome(
				PierreEndings.JointTourism,
				1.0,
				0.0,
				Math.Clamp(JointTourismWeekendTrafficBonus, 0.0, 0.50),
				0.0,
				Tr.Get("mart.pierre.ending.jointTourism", "联名文旅合作：周末小镇客流显著增加。"));
		}

		if (trust >= 65 && hostility < 45)
		{
			return new PierreWarOutcome(
				PierreEndings.DirectSupply,
				Math.Clamp(DirectSupplyDiscount, 0.70, 1.50),
				0.0,
				0.0,
				0.0,
				Tr.Get("mart.pierre.ending.directSupply", "直供协议：皮埃尔向小超市开放批量折扣进货价。"));
		}

		if (pierreHealth >= Competition.Closed && hostility >= 50)
		{
			return new PierreWarOutcome(
				PierreEndings.MonopolyPolarized,
				1.0,
				Math.Clamp(MonopolyTrafficBonus, -0.50, 0.50),
				0.0,
				Math.Clamp(MonopolyTrustFactor, -0.50, 0.50),
				Tr.Get("mart.pierre.ending.monopoly", "一家独大两极化：客流涌向小超市，但部分老街坊心存芥蒂。"));
		}

		_ = reputation;
		return new PierreWarOutcome(
			PierreEndings.None,
			1.0,
			0.0,
			0.0,
			0.0,
			Tr.Get("mart.pierre.ending.none", "两家店铺仍在正常暗中较劲。"));
	}
}

/// <summary>一键智能补货模式。</summary>
public enum RestockMode
{
	ZoneTemp,
	FifoFresh,
	PromoVip,
	HighMargin
}

/// <summary>四轴调价安全提示结果（0=公道 1=偏贵/注意 2=高风险）。</summary>
public sealed record PriceSafetyResult(int Level, string Summary);

/// <summary>四轴价格安全评估：容忍上限、临期惩罚、冷门滞销、皮埃尔敌意风险。</summary>
public static class PriceGuardRules
{
	public static PriceSafetyResult Evaluate(
		int pct,
		double toleranceCap,
		string stage = Freshness.Normal,
		double marketDemand = 1.0,
		int pierreHostility = 0)
	{
		double capPct = toleranceCap <= 0
			? 110.0
			: toleranceCap < 1.0
				? 100.0 * (1.0 + toleranceCap)
				: toleranceCap <= 5.0
					? 100.0 * toleranceCap
					: toleranceCap;

		if (stage == Freshness.Expired)
		{
			return new PriceSafetyResult(2, Tr.Get("mart.priceGuard.expired", "已过期，建议下架折价"));
		}

		int cautions = 0;
		bool danger = false;
		string reason = "";

		if (pct >= capPct + 25.0)
		{
			danger = true;
			reason = Tr.Get("mart.priceGuard.overCapDanger", "远超上限，极易获差评");
		}
		else if (pct > capPct)
		{
			cautions++;
			reason = Tr.Get("mart.priceGuard.overCap", "价格偏高，影响成交");
		}

		if (pct > 100 && stage == Freshness.Near)
		{
			if (pct > 125)
			{
				danger = true;
				reason = Tr.Get("mart.priceGuard.nearDanger", "临期加价高，易被差评");
			}
			else
			{
				cautions++;
				if (string.IsNullOrEmpty(reason))
				{
					reason = Tr.Get("mart.priceGuard.nearCaution", "货品临期，勿高于原价");
				}
			}
		}

		if (marketDemand < 0.85 && pct > 110)
		{
			if (pct > 135)
			{
				danger = true;
				reason = Tr.Get("mart.priceGuard.coldDanger", "行情冷价高，极易滞销");
			}
			else
			{
				cautions++;
				if (string.IsNullOrEmpty(reason))
				{
					reason = Tr.Get("mart.priceGuard.coldCaution", "行情偏冷，高价难卖出");
				}
			}
		}

		if (pierreHostility >= 60 && pct <= 85)
		{
			if (pierreHostility >= 80 && pct <= 70)
			{
				danger = true;
				reason = Tr.Get("mart.priceGuard.pierreDanger", "低价倾销，恐遭行业抵制");
			}
			else
			{
				cautions++;
				if (string.IsNullOrEmpty(reason))
				{
					reason = Tr.Get("mart.priceGuard.pierreCaution", "大幅压价，恐激化敌意");
				}
			}
		}

		if (danger || cautions >= 2)
		{
			return new PriceSafetyResult(2, string.IsNullOrEmpty(reason)
				? Tr.Get("mart.priceGuard.multiDanger", "多风险叠加，建议调价")
				: reason);
		}
		if (cautions == 1)
		{
			return new PriceSafetyResult(1, reason);
		}
		return new PriceSafetyResult(0, Tr.Get("mart.priceGuard.fair", "定价公道，适销对路"));
	}
}

/// <summary>防误卖保护规则：传奇稀有品、未捐赠博物馆藏品与高价物二次确认。</summary>
public static class AntiMisSellRules
{
	public static readonly HashSet<string> ProtectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"(O)74",
		"(O)373",
		"(O)279",
		"(O)797",
		"(O)434"
	};

	private static readonly string[] ProtectedTags =
	{
		"fish_legendary",
		"fish_legendary_family",
		"quest_item"
	};

	public static bool IsAutoProtected(
		string qualifiedItemId,
		IReadOnlyCollection<string>? contextTags,
		bool isUnDonatedArtifactOrMineral,
		int basePrice)
	{
		if (!string.IsNullOrWhiteSpace(qualifiedItemId) && ProtectedIds.Contains(qualifiedItemId))
		{
			return true;
		}
		if (isUnDonatedArtifactOrMineral || basePrice >= 2000)
		{
			return true;
		}
		if (contextTags != null)
		{
			foreach (string tag in contextTags)
			{
				if (ProtectedTags.Any(p => p.Equals(tag, StringComparison.OrdinalIgnoreCase)))
				{
					return true;
				}
			}
		}
		return false;
	}

	public static bool RequiresConfirm(int basePrice, bool autoProtected) => autoProtected || basePrice >= 1000;
}

/// <summary>缺货记录（存档最多保留 60 条）。</summary>
public sealed class StockoutRecord
{
	public string ItemId { get; set; } = "";

	public string ItemName { get; set; } = "";

	public string Group { get; set; } = "";

	public int Count { get; set; }

	public int LostGold { get; set; }

	public int LastDay { get; set; }
}
