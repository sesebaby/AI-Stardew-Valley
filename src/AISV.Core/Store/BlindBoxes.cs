using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Storage;

namespace AISV.Core.Store;

/// <summary>三种盲盒：各是一样独立的物品，放在一起也不会叠成一摞。</summary>
public static class BoxKinds
{
	/// <summary>福袋（牛皮纸麻绳）：没有头奖，均价不低于定价的 95% 才算良心。</summary>
	public const string Fair = "fair";

	/// <summary>一番赏礼盒（铱星紫金匣）：里面至少有一件值定价 2.5 倍以上的头奖。</summary>
	public const string Lucky = "lucky";

	/// <summary>黑心盒：塞了垃圾、树液、石头，或者均价不到定价的四成，或者混了偷来的东西。</summary>
	public const string Shady = "shady";

	public static readonly string[] All = { Fair, Lucky, Shady };
}

/// <summary>开出来是赚是亏（按开出的东西值多少 ÷ 买盒子花了多少）。</summary>
public static class BoxTiers
{
	/// <summary>大爆惊喜：≥180%。</summary>
	public const string Jackpot = "jackpot";

	/// <summary>小赚满意：105%～179%。</summary>
	public const string Win = "win";

	/// <summary>保本一般：75%～104%。</summary>
	public const string Even = "even";

	/// <summary>血亏上头：35%～74%。</summary>
	public const string Loss = "loss";

	/// <summary>纯纯诈骗：不到 35%，或者开出垃圾、空盒。</summary>
	public const string Scam = "scam";

	/// <summary>开出赃物。</summary>
	public const string Stolen = "stolen";

	public static readonly string[] All = { Jackpot, Win, Even, Loss, Scam, Stolen };
}

/// <summary>放进盲盒的一件奖品（整摞算一件）。</summary>
public readonly record struct BoxPrize(string Name, int Value, bool Junk, bool Stolen);

/// <summary>盲盒的规矩：怎么定是哪种盒子、开出来算哪一档、良心指数、谁会买、买几盒。</summary>
public static class BoxRules
{
	public const int MaxPrizes = 12;

	public const int MinPrice = 20;

	public const int MaxPrice = 20000;

	/// <summary>头奖：值定价的几倍以上。</summary>
	public const double JackpotRatio = 2.5;

	/// <summary>良心：均价不低于定价的几成。</summary>
	public const double FairRatio = 0.95;

	/// <summary>黑心：均价不到定价的几成。</summary>
	public const double ShadyRatio = 0.40;

	/// <summary>全店一天最多卖几盒。</summary>
	public const int DailyCap = 6;

	/// <summary>冲动的人一天最多连买几盒。</summary>
	public const int ImpulsiveCap = 2;

	/// <summary>良心指数看最近几盒。</summary>
	public const int Rolling = 10;

	/// <summary>良心指数低于这个，第二天客流往下掉。</summary>
	public const double FairnessFloor = 0.65;

	/// <summary>被骗一次后几天没人碰盲盒。</summary>
	public const int ShunDays = 3;

	/// <summary>七天里开出几回黑心盒，镇长写信警告。</summary>
	public const int WarningScams = 3;

	/// <summary>开盒记录留多少条。</summary>
	public const int KeepLog = 60;

	/// <summary>爱刺激、容易上头的人：更爱买一番赏，亏了可能再来一盒。</summary>
	public static readonly IReadOnlySet<string> Impulsive = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Sam", "Alex", "Abigail", "Sebastian", "Haley", "Shane", "Emily" };

	/// <summary>垃圾、树液、石头、纤维：塞进盒子就是骗人。</summary>
	public static bool IsJunk(string qualifiedId, int category) => category == -20 || qualifiedId is "(O)92" or "(O)390" or "(O)771" or "(O)168" or "(O)169" or "(O)170" or "(O)171" or "(O)172";

	/// <summary>整摞奖品的总价值（用 long 计算并饱和截断，防高价 Mod 物品整组溢出）。</summary>
	public static int StackValue(int unitPrice, int stack)
	{
		if (unitPrice <= 0)
		{
			return 0;
		}
		long total = (long)unitPrice * Math.Max(1L, stack);
		return total >= int.MaxValue ? int.MaxValue : (int)total;
	}

	/// <summary>这一批放进去的东西、这个定价，打出来是哪种盒子。</summary>
	public static string Classify(IReadOnlyList<BoxPrize> prizes, int price)
	{
		if (prizes.Count == 0 || price <= 0)
		{
			return BoxKinds.Fair;
		}
		double avg = prizes.Average(p => (double)p.Value);
		if (prizes.Any(p => p.Stolen || p.Junk) || avg < price * ShadyRatio)
		{
			return BoxKinds.Shady;
		}
		return prizes.Any(p => p.Value >= price * JackpotRatio) ? BoxKinds.Lucky : BoxKinds.Fair;
	}

	/// <summary>
	/// 校验把本批奖品合并进已有货池后，在新定价下是否仍归类为同一个档位。
	/// 防止先低价塞满普通池、再塞单件高价物改池价洗旧盒的跨批套利。
	/// </summary>
	public static bool CanMergePool(string targetKind, IReadOnlyList<BoxPrize> existing, IReadOnlyList<BoxPrize> incoming, int price)
	{
		if (existing.Count == 0)
		{
			return true;
		}
		List<BoxPrize> combined = new List<BoxPrize>(existing.Count + incoming.Count);
		combined.AddRange(existing);
		combined.AddRange(incoming);
		return Classify(combined, price) == targetKind;
	}

	/// <summary>从奖池中找出当前仍达头奖门槛（价值 ≥ 盒价 × 2.5）且最贵的奖品名；没有返回空串。</summary>
	public static string HighestJackpot(IReadOnlyList<BoxPrize> prizes, int price)
	{
		if (price <= 0 || prizes.Count == 0)
		{
			return "";
		}
		double threshold = price * JackpotRatio;
		string best = "";
		int bestValue = -1;
		for (int i = 0; i < prizes.Count; i++)
		{
			BoxPrize p = prizes[i];
			if (p.Value >= threshold && p.Value > bestValue)
			{
				bestValue = p.Value;
				best = p.Name;
			}
		}
		return best;
	}

	/// <summary>算不算良心价（只用来给你看：福袋均价够不够定价的 95%）。</summary>
	public static bool Honest(IReadOnlyList<BoxPrize> prizes, int price) => prizes.Count > 0 && Classify(prizes, price) != BoxKinds.Shady && prizes.Average(p => (double)p.Value) >= price * FairRatio;

	/// <summary>开出来算哪一档。</summary>
	public static string Tier(int value, int paid, bool junk, bool stolen)
	{
		if (stolen)
		{
			return BoxTiers.Stolen;
		}
		double r = paid <= 0 ? 1 : (double)value / paid;
		return junk || value <= 0 || r < 0.35 ? BoxTiers.Scam : r >= 1.8 ? BoxTiers.Jackpot : r >= 1.05 ? BoxTiers.Win : r >= 0.75 ? BoxTiers.Even : BoxTiers.Loss;
	}

	/// <summary>良心指数：最近 <see cref="Rolling"/> 盒开出的总价值 ÷ 花的总钱（一盒最多按 3 倍算，免得一个头奖把骗局盖过去）。没开过返回 1。</summary>
	public static double Fairness(IEnumerable<BoxOpening> log)
	{
		List<BoxOpening> last = log.Where(o => o.Paid > 0).TakeLast(Rolling).ToList();
		if (last.Count == 0)
		{
			return 1;
		}
		double paid = last.Sum(o => (double)o.Paid);
		double got = last.Sum(o => Math.Min(o.Value, o.Paid * 3.0) * (o.Tier is BoxTiers.Scam or BoxTiers.Stolen ? 0 : 1));
		return got / paid;
	}

	/// <summary>
	/// 第二天的客流倍率：开过不到 3 盒、或者良心指数不低于 65% 时不变；低于 65% 后每低一成客流减半（最低 15%）。
	/// </summary>
	public static double TrafficFactor(double fairness, int opened) => opened < 3 || fairness >= FairnessFloor ? 1 : Math.Max(0.15, Math.Pow(0.5, (FairnessFloor - fairness) / 0.1));

	/// <summary>
	/// 这位顾客想不想买一盒：基础 15%；一番赏对爱刺激的人 ×2.5、对别人 ×1.2；良心指数低了越来越少人买；
	/// 被骗过的这几天、全店今天卖满、这人今天买够了、身上的钱不够都不买；盒价超过身上一半的钱时减半。
	/// </summary>
	public static double BuyChance(string kind, bool impulsive, double fairness, int opened, bool shunned, int soldToday, int boughtToday, int gold, int price)
	{
		if (shunned || soldToday >= DailyCap || boughtToday >= (impulsive ? ImpulsiveCap : 1) || price <= 0 || gold < price)
		{
			return 0;
		}
		double p = 0.15 * (kind == BoxKinds.Lucky ? impulsive ? 2.5 : 1.2 : impulsive ? 1.3 : 1) * ((long)price * 2 > gold ? 0.5 : 1);
		return Math.Clamp(p * TrafficFactor(fairness, opened), 0, 0.6);
	}

	/// <summary>亏了再来一盒：只有冲动的人，在血亏上头那一档，全店今天还没卖满、今天还能买、钱还够盒价 2 倍，一半可能。</summary>
	public static bool Again(string tier, bool impulsive, int boughtToday, int gold, int price, double roll, int soldToday = 0) =>
		impulsive && tier == BoxTiers.Loss && soldToday < DailyCap && boughtToday < ImpulsiveCap && price > 0 && gold >= (long)price * 2 && roll < 0.5;

	/// <summary>最近七天开出几回黑心（诈骗）。</summary>
	public static int RecentScams(IEnumerable<BoxOpening> log, int today) => log.Count(o => o.Day > today - 7 && o.Tier == BoxTiers.Scam);

	/// <summary>记下一回开盒，只留最近 <see cref="KeepLog"/> 条。</summary>
	public static void Record(BoxState s, BoxOpening o)
	{
		s.Log.Add(o);
		if (s.Log.Count > KeepLog)
		{
			s.Log.RemoveRange(0, s.Log.Count - KeepLog);
		}
		if (s.SoldDay != o.Day)
		{
			s.SoldDay = o.Day;
			s.SoldToday = 0;
		}
		if (o.Paid > 0)
		{
			s.SoldToday++;
		}
	}

	/// <summary>今天卖了几盒。</summary>
	public static int SoldOn(BoxState s, int today) => s.SoldDay == today ? s.SoldToday : 0;

	/// <summary>这位今天买了几盒。</summary>
	public static int BoughtToday(BoxState s, string npc, int today) => s.Log.Count(o => o.Day == today && o.Paid > 0 && string.Equals(o.Npc, npc, StringComparison.OrdinalIgnoreCase));

	/// <summary>这一周的开盒趣闻：大爆、诈骗、赃物排前面，其余按日子新到旧。</summary>
	public static IReadOnlyList<BoxOpening> Highlights(BoxState s, int today, int count) => s.Log
		.Where(o => o.Day > today - 7)
		.OrderBy(o => o.Tier switch { BoxTiers.Jackpot => 0, BoxTiers.Stolen => 1, BoxTiers.Scam => 2, _ => 3 })
		.ThenByDescending(o => o.Day).ThenByDescending(o => o.Time)
		.Take(count).ToList();

	/// <summary>良心口碑条的三段：开得值（小赚以上）、还行（保本、小亏）、被坑（诈骗、赃物），各占最近几盒的几成。</summary>
	public static (double Good, double Okay, double Bad) Split(IEnumerable<BoxOpening> log)
	{
		List<BoxOpening> last = log.Where(o => o.Paid > 0).TakeLast(Rolling).ToList();
		if (last.Count == 0)
		{
			return (0, 0, 0);
		}
		double n = last.Count;
		return (last.Count(o => o.Tier is BoxTiers.Jackpot or BoxTiers.Win) / n, last.Count(o => o.Tier is BoxTiers.Even or BoxTiers.Loss) / n, last.Count(o => o.Tier is BoxTiers.Scam or BoxTiers.Stolen) / n);
	}
}

/// <summary>一回开盒（谁、哪种盒子、花了多少、开出什么、值多少、哪一档）。</summary>
public sealed class BoxOpening
{
	public int Day { get; set; }

	public int Time { get; set; }

	public string Npc { get; set; } = "";

	public string Kind { get; set; } = BoxKinds.Fair;

	public int Paid { get; set; }

	public string Item { get; set; } = "";

	public int Value { get; set; }

	public string Tier { get; set; } = BoxTiers.Even;
}

/// <summary>每种盒子一个价（同一种盒子放在一起会叠成一摞，所以一个价）。</summary>
public sealed class BoxPool
{
	public int Price { get; set; }

	public int PackedDay { get; set; }

	/// <summary>这一池里的头奖（一番赏）：名字，被抽走后清空。</summary>
	public string Jackpot { get; set; } = "";
}

/// <summary>盲盒（store/blind_boxes.json）：每种盒子的定价、开盒记录、今天卖了几盒、被骗后几天没人买。奖品本身放在存档的共享库存里。</summary>
public sealed class BoxState
{
	public const string Path = "store/blind_boxes.json";

	public static readonly DocumentType<BoxState> Doc = new DocumentType<BoxState>("盲盒", 1, () => new BoxState());

	public Dictionary<string, BoxPool> Pools { get; set; } = new Dictionary<string, BoxPool>(StringComparer.OrdinalIgnoreCase);

	public List<BoxOpening> Log { get; set; } = new List<BoxOpening>();

	public int SoldDay { get; set; } = -1;

	public int SoldToday { get; set; }

	/// <summary>到这天（不含）之前没人碰盲盒。</summary>
	public int ShunUntil { get; set; } = -1;

	/// <summary>镇长上次为黑心盒写信是哪一季（年×4+季）。</summary>
	public int WarnedSeason { get; set; } = -1;
}
