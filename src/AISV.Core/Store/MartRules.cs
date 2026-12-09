using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Consequences;
using AISV.Core.Storage;

namespace AISV.Core.Store;

/// <summary>Pierre 和 Joja 的经营状况：正常 → 吃紧 → 亏损 → 停业整顿（只在 AI星露谷 的经济里）。</summary>
public static class Competition
{
	public const string Pierre = "Pierre";

	public const string Joja = "Joja";

	public const int Normal = 0;

	public const int Tight = 1;

	public const int Losing = 2;

	public const int Closed = 3;

	/// <summary>三家店分走镇上购物的份额：吸引力 = 品种 × 价格 × 口碑；Pierre 和 Joja 有底子。</summary>
	public static (double Pierre, double Joja, double Ours) Shares(int ourKinds, double ourPriceRatio, int reputation, bool jojaOpen, double pierreBoost = 0, double jojaBoost = 0)
	{
		double ours = ourKinds <= 0 ? 0 : Math.Min(3.0, ourKinds * 0.18) * Math.Clamp(1.7 - ourPriceRatio * 0.7, 0.2, 1.4) * Math.Clamp(1 + reputation / 100.0, 0.5, 1.5);
		double pierre = 1.4 + pierreBoost;
		double joja = jojaOpen ? 1.1 + jojaBoost : 0;
		double total = ours + pierre + joja;
		return (pierre / total, joja / total, ours / total);
	}

	/// <summary>按最近一周的份额定经营状况：份额被抢走越多越难熬；对手停业后要份额回升到一半以上才重新营业。</summary>
	public static int Health(double weekShare, double normalShare, int current)
	{
		double ratio = normalShare <= 0 ? 1 : weekShare / normalShare;
		int target = ratio >= 0.8 ? Normal : ratio >= 0.6 ? Tight : ratio >= 0.4 ? Losing : Closed;
		if (current == Closed && ratio < 0.5)
		{
			return Closed;
		}
		// 一天最多变一档，免得忽上忽下。
		return target > current ? current + 1 : target < current ? current - 1 : current;
	}

	/// <summary>停业整顿时的营业时间（开门晚、关门早）。</summary>
	public static (int Open, int Close) Hours(int open, int close, int health) => health switch
	{
		Closed => (Math.Max(open, 1100), Math.Min(close, 1500)),
		Losing => (Math.Max(open, 1000), Math.Min(close, 1600)),
		_ => (open, close)
	};

	/// <summary>能不能来上门理论：亏损以上、这一季还没来过。</summary>
	public static bool MayConfront(int health, int lastSeason, int season, double roll, int percent = 20) => health >= Losing && lastSeason != season && roll * 100 < percent;
}

/// <summary>偷来的东西放在店里卖，买的人认不认得出来。</summary>
public static class StolenRules
{
	/// <summary>
	/// 基础：买的就是失主 15%，是失主的家人或密友 6%，其他人 1%；稀有（价值高）的 ×1.5～2；便宜得可疑（不到原价一半）×1.5；
	/// 偷来越久越难认，每过一周 ×0.8。最后限在 0～35%：只是有可能被认出来，不能让卖赃物这条路玩不下去。
	/// </summary>
	public static double Chance(bool buyerIsVictim, bool buyerIsClose, int basePrice, int price, int daysSinceStolen)
	{
		double p = buyerIsVictim ? 0.15 : buyerIsClose ? 0.06 : 0.01;
		p *= basePrice >= 1000 ? 2.0 : basePrice >= 300 ? 1.5 : 1.0;
		if (basePrice > 0 && price < basePrice / 2)
		{
			p *= 1.5;
		}
		p *= Math.Pow(0.8, Math.Max(0, daysSinceStolen) / 7);
		return Math.Clamp(p, 0, 0.35);
	}
}

/// <summary>
/// 卖赃物被认出的后果：按这一季的"案底"次数逐级加重。第 1 次罚款；第 2 次罚款翻倍、停业整顿 3 天；第 3 次起被带走（当天结束）、没收店里的赃物、罚三倍、停业 7 天。
/// 失主按脾气反应：好感扣多少、心情掉多少、记不记仇都不一样。
/// </summary>
public static class FenceRules
{
	/// <summary>失主的反应方式（见 <see cref="ReactionStyles"/>）。</summary>
	public static ReactionStyle? StyleOf(string npc) => ReactionStyles.StyleOf(npc);

	public static ReactionStyle Parse(string? text) => ReactionStyles.Parse(text);

	public static double FriendshipFactor(ReactionStyle s) => ReactionStyles.FriendshipFactor(s);

	public static int MoodDrop(ReactionStyle s) => ReactionStyles.MoodDrop(s);

	/// <summary>"案底"按季算：换季清零。</summary>
	public static int Strike(int lastSeason, int lastStrikes, int season) => (lastSeason == season ? lastStrikes : 0) + 1;

	/// <summary>罚款：货值 ×5，限在 300～3000g；第 2 次 ×2，第 3 次起 ×3。</summary>
	public static int Fine(int value, int strike) => Math.Clamp(value * 5, 300, 3000) * (strike >= 3 ? 3 : strike == 2 ? 2 : 1);

	/// <summary>停业整顿几天：第 1 次不停，第 2 次 3 天，第 3 次起 7 天。</summary>
	public static int ClosedDays(int strike) => strike >= 3 ? 7 : strike == 2 ? 3 : 0;

	/// <summary>第 3 次起被带走（关了逮捕的话只罚款、停业）。</summary>
	public static bool Arrest(int strike, bool allowed) => allowed && strike >= 3;

	/// <summary>口碑掉多少。</summary>
	public static int ReputationDrop(int strike) => strike >= 3 ? 40 : strike == 2 ? 30 : 20;
}

/// <summary>小超市自己的状态（store/farmer_mart.json）。</summary>
public sealed class MartState
{
	public const string Path = "store/farmer_mart.json";

	public static readonly DocumentType<MartState> Doc = new DocumentType<MartState>("农夫小超市", 1, () => new MartState());

	/// <summary>没人看店时收下的钱。</summary>
	public int Cashbox { get; set; }

	public int NextTx { get; set; } = 1;

	/// <summary>口碑（-100～100）：价格公道、认出赃物、动手打人都会改。</summary>
	public int Reputation { get; set; }

	/// <summary>Pierre / Joja 的经营状况和最近的份额。</summary>
	public Dictionary<string, RivalState> Rivals { get; set; } = new Dictionary<string, RivalState>(StringComparer.OrdinalIgnoreCase);

	/// <summary>让一步：到这天之前我们的价格对顾客来说贵两成。</summary>
	public int ConcedeUntil { get; set; } = -1;

	/// <summary>雇的店员：名字、每天工钱。</summary>
	public List<Clerk> Clerks { get; set; } = new List<Clerk>();

	/// <summary>送过开店礼包（货架、收银台）的建筑。</summary>
	public List<string> Welcomed { get; set; } = new List<string>();

	/// <summary>这些天的份额（三家，按天）。</summary>
	public List<DayShare> Shares { get; set; } = new List<DayShare>();

	/// <summary>店型（general / greengrocer / fishmonger / florist / deli / workshop / curio）。</summary>
	public string ShopType { get; set; } = "general";

	/// <summary>上次换店型是哪天（一周只能换一次）。</summary>
	public int ShopTypeDay { get; set; } = -100;

	/// <summary>累计营业额（店的经验，决定等级）。</summary>
	public int Xp { get; set; }

	/// <summary>顾客评价（最多留 80 条）。</summary>
	public List<Review> Reviews { get; set; } = new List<Review>();

	/// <summary>海报和橱窗。</summary>
	public List<Promotion> Promotions { get; set; } = new List<Promotion>();

	/// <summary>还没送到的进货单。</summary>
	public List<Order> Orders { get; set; } = new List<Order>();

	/// <summary>最近送到的进货（留 40 笔）：从 Pierre 进的货会帮他一把。</summary>
	public List<Order> Delivered { get; set; } = new List<Order>();

	/// <summary>这一季卖赃物被认出几次（Year*4+季节）。</summary>
	public int FenceSeason { get; set; } = -1;

	public int FenceStrikes { get; set; }

	/// <summary>停业整顿到这天（不含）为止。</summary>
	public int ClosedUntil { get; set; } = -1;

	/// <summary>在外面被认出、等你回来时再被带走（第 3 次）。</summary>
	public bool ArrestPending { get; set; }

	/// <summary>今天用过喇叭没有。</summary>
	public int MegaphoneDay { get; set; } = -1;

	/// <summary>熟客档案（按 NPC 名忽略大小写索引）。</summary>
	public Dictionary<string, VipProfile> Vips { get; set; } = new Dictionary<string, VipProfile>(StringComparer.OrdinalIgnoreCase);

	/// <summary>皮埃尔信任度（0～100）。</summary>
	public int PierreTrust { get; set; }

	/// <summary>皮埃尔敌意度（0～100）。</summary>
	public int PierreHostility { get; set; }

	/// <summary>皮埃尔商战结局标识。</summary>
	public string PierreEnding { get; set; } = "";

	/// <summary>行业抵制结束日（含当天）。</summary>
	public int BoycottUntil { get; set; } = -1;

	/// <summary>缺货记录（最多留 60 条）。</summary>
	public List<StockoutRecord> Stockouts { get; set; } = new List<StockoutRecord>();

	/// <summary>店员职场事件日志（最多留 20 条）。</summary>
	public List<StaffEventLog> StaffLogs { get; set; } = new List<StaffEventLog>();

	/// <summary>装潢星级覆盖值（0 表示使用真实评价星级）。</summary>
	public int DecorStarOverride { get; set; }

	/// <summary>上一次触发高端大单议价是哪天（防疲劳：每天最多一次）。</summary>
	public int LastBargainDay { get; set; } = -1;

	/// <summary>美食家探店带火风潮起始日（-1 表示未激活）。</summary>
	public int SurgeDay { get; set; } = -1;

	/// <summary>美食家风潮带火的商品大类。</summary>
	public string SurgeGroup { get; set; } = "";

	/// <summary>美食家风潮代表货品名称。</summary>
	public string SurgeItemName { get; set; } = "";

	/// <summary>美食家风潮客流倍率（默认 1.0）。</summary>
	public double SurgeTrafficMult { get; set; } = 1.0;

	/// <summary>美食家风潮溢价加成。</summary>
	public double SurgePremiumBonus { get; set; } = 0.0;

	/// <summary>风潮期间连续缺货次数（达到 3 次则风潮崩盘）。</summary>
	public int SurgeMissStreak { get; set; } = 0;

	/// <summary>本次风潮是否因连续缺货而崩盘。</summary>
	public bool SurgeCollapsed { get; set; } = false;

	/// <summary>皮埃尔借缺货风波落井下石的日期（-1 表示未触发）。</summary>
	public int PierreSnipeDay { get; set; } = -1;

	/// <summary>美食家探店大成功荣誉牌匾列表（最多保留 24 块）。</summary>
	public List<GourmetPlaque> Plaques { get; set; } = new();

	/// <summary>待刊登至下期《鹈鹕镇周报》的美食探店专栏草稿。</summary>
	public GourmetColumnRecord? PendingNewsColumn { get; set; }

	/// <summary>读档或初始化后清理空引用、大小写比较器与列表上限。</summary>
	public static void Tidy(MartState? s)
	{
		if (s == null)
		{
			return;
		}
		s.Rivals = TidyMap(s.Rivals);
		s.Vips = TidyMap(s.Vips);

		foreach ((string key, VipProfile? profile) in s.Vips)
		{
			if (profile == null)
			{
				continue;
			}
			if (string.IsNullOrEmpty(profile.Npc))
			{
				profile.Npc = key ?? "";
			}
			profile.Wishlist ??= new List<WishlistGroup>();
			profile.Wishlist.RemoveAll(w => w == null);
			foreach (WishlistGroup w in profile.Wishlist)
			{
				w.Group ??= "";
				w.Source = string.IsNullOrWhiteSpace(w.Source) ? MartVipRules.SourcePersona : w.Source;
			}
		}

		s.Clerks ??= new List<Clerk>();
		s.Clerks.RemoveAll(c => c == null);
		foreach (Clerk c in s.Clerks)
		{
			c.Npc ??= "";
			c.Role = string.IsNullOrWhiteSpace(c.Role) ? Staff.Cashier : c.Role;
		}

		s.Welcomed ??= new List<string>();
		s.Welcomed.RemoveAll(x => string.IsNullOrWhiteSpace(x));
		s.Shares ??= new List<DayShare>();
		s.Shares.RemoveAll(x => x == null);
		s.Reviews ??= new List<Review>();
		s.Reviews.RemoveAll(x => x == null);
		s.Promotions ??= new List<Promotion>();
		s.Promotions.RemoveAll(x => x == null);
		s.Orders ??= new List<Order>();
		s.Orders.RemoveAll(x => x == null);
		s.Delivered ??= new List<Order>();
		s.Delivered.RemoveAll(x => x == null);

		s.Stockouts ??= new List<StockoutRecord>();
		s.Stockouts.RemoveAll(r => r == null);
		if (s.Stockouts.Count > 60)
		{
			s.Stockouts.RemoveRange(0, s.Stockouts.Count - 60);
		}

		s.StaffLogs ??= new List<StaffEventLog>();
		s.StaffLogs.RemoveAll(l => l == null);
		if (s.StaffLogs.Count > 20)
		{
			s.StaffLogs.RemoveRange(0, s.StaffLogs.Count - 20);
		}

		s.ShopType = string.IsNullOrWhiteSpace(s.ShopType) ? "general" : s.ShopType;
		s.PierreEnding ??= "";

		s.SurgeGroup = (s.SurgeGroup ?? "").Trim();
		s.SurgeItemName = (s.SurgeItemName ?? "").Trim();
		if (double.IsNaN(s.SurgeTrafficMult) || double.IsInfinity(s.SurgeTrafficMult) || s.SurgeTrafficMult < 1.0)
		{
			s.SurgeTrafficMult = 1.0;
		}
		if (double.IsNaN(s.SurgePremiumBonus) || double.IsInfinity(s.SurgePremiumBonus) || s.SurgePremiumBonus < 0.0)
		{
			s.SurgePremiumBonus = 0.0;
		}
		if (s.SurgeMissStreak < 0)
		{
			s.SurgeMissStreak = 0;
		}
		if (s.SurgeCollapsed)
		{
			s.SurgeTrafficMult = 1.0;
			s.SurgePremiumBonus = 0.0;
		}

		s.Plaques ??= new List<GourmetPlaque>();
		s.Plaques.RemoveAll(p => p == null);
		foreach (GourmetPlaque plaque in s.Plaques)
		{
			plaque.Id = (plaque.Id ?? "").Trim();
			plaque.Season = (plaque.Season ?? "").Trim();
			plaque.CriticName = (plaque.CriticName ?? "").Trim();
			plaque.ItemName = (plaque.ItemName ?? "").Trim();
			plaque.Group = (plaque.Group ?? "").Trim();
			plaque.Quote = (plaque.Quote ?? "").Trim();
		}
		if (s.Plaques.Count > 24)
		{
			s.Plaques.RemoveRange(0, s.Plaques.Count - 24);
		}

		if (s.PendingNewsColumn != null)
		{
			s.PendingNewsColumn.Title = (s.PendingNewsColumn.Title ?? "").Trim();
			s.PendingNewsColumn.CriticName = (s.PendingNewsColumn.CriticName ?? "").Trim();
			s.PendingNewsColumn.ItemName = (s.PendingNewsColumn.ItemName ?? "").Trim();
			s.PendingNewsColumn.Group = (s.PendingNewsColumn.Group ?? "").Trim();
			s.PendingNewsColumn.PlayerQuote = (s.PendingNewsColumn.PlayerQuote ?? "").Trim();
			s.PendingNewsColumn.TownBuzz = (s.PendingNewsColumn.TownBuzz ?? "").Trim();
		}
	}

	private static Dictionary<string, T> TidyMap<T>(Dictionary<string, T>? map) where T : class
	{
		if (map == null)
		{
			return new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
		}
		if (!Equals(map.Comparer, StringComparer.OrdinalIgnoreCase))
		{
			Dictionary<string, T> clean = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
			foreach ((string key, T? value) in map)
			{
				if (!string.IsNullOrWhiteSpace(key) && value != null)
				{
					clean[key] = value;
				}
			}
			return clean;
		}
		List<string>? badKeys = null;
		foreach ((string key, T? value) in map)
		{
			if (string.IsNullOrWhiteSpace(key) || value == null)
			{
				badKeys ??= new List<string>();
				badKeys.Add(key);
			}
		}
		if (badKeys != null)
		{
			foreach (string badKey in badKeys)
			{
				if (badKey != null)
				{
					map.Remove(badKey);
				}
			}
		}
		return map;
	}
}

public sealed class RivalState
{
	public int Health { get; set; }

	/// <summary>上一次来理论是哪一季（年×4+季）。</summary>
	public int ConfrontedSeason { get; set; } = -1;

	public int Brawls { get; set; }

	/// <summary>投资入股、合伙之后不再抢生意。</summary>
	public bool Partner { get; set; }
}

public sealed class Clerk
{
	public string Npc { get; set; } = "";

	public int Wage { get; set; }

	public int HiredDay { get; set; }

	/// <summary>岗位：cashier 收银 / stocker 理货 / greeter 迎宾。</summary>
	public string Role { get; set; } = Staff.Cashier;

	/// <summary>合同到哪天（含这天）；0 = 没写期限（旧存档）。</summary>
	public int Until { get; set; }

	public int CashierXp { get; set; }

	public int StockerXp { get; set; }

	public int ServiceXp { get; set; }

	public int SecurityXp { get; set; }

	public int LastEventDay { get; set; } = -1;
}

public sealed class DayShare
{
	public int Day { get; set; }

	public double Pierre { get; set; }

	public double Joja { get; set; }

	public double Ours { get; set; }
}
