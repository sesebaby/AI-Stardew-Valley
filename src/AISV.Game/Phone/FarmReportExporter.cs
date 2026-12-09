using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AISV.Core.Dialogue;
using AISV.Core.Social;
using AISV.Core.Social.Gossip;
using AISV.Core.Store;
using AISV.Core.World.Market;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.Game.World;
using StardewValley;

namespace AISV.Game.Phone;

/// <summary>将农夫小超市、市场行情、熟客与社交亮点导出为本地 Markdown 简报。</summary>
public static class FarmReportExporter
{
	private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

	/// <summary>导出当天的农场与镇上经营简报到模组目录 exports/ 下，不包含任何密钥或本地系统路径。</summary>
	public static bool TryExport(string modDirectory, MartService? mart, MarketService? market, SocialSystem? social, out string filePath, out string error)
	{
		filePath = string.Empty;
		error = string.Empty;

		if (string.IsNullOrWhiteSpace(modDirectory))
		{
			error = "模组目录为空，无法导出简报。";
			return false;
		}

		try
		{
			string baseDir = Path.GetFullPath(modDirectory.Trim());
			string exportsDir = Path.GetFullPath(Path.Combine(baseDir, "exports"));
			string basePrefix = EnsureTrailingSeparator(baseDir);
			if (!exportsDir.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
			{
				error = "导出目录路径校验失败。";
				return false;
			}

			int year = Math.Max(1, Game1.year);
			string seasonSegment = SanitizeFileSegment(Game1.currentSeason, "spring");
			int day = Math.Clamp(Game1.dayOfMonth, 1, 28);
			string fileName = $"farm_report_Y{year}_{seasonSegment}_{day}.md";
			string targetPath = Path.GetFullPath(Path.Combine(exportsDir, fileName));
			string exportsPrefix = EnsureTrailingSeparator(exportsDir);
			if (!targetPath.StartsWith(exportsPrefix, StringComparison.OrdinalIgnoreCase))
			{
				error = "导出文件路径校验失败。";
				return false;
			}

			Directory.CreateDirectory(exportsDir);
			string markdown = BuildMarkdown(year, seasonSegment, day, mart, market, social);
			File.WriteAllText(targetPath, markdown, Utf8NoBom);
			filePath = targetPath;
			return true;
		}
		catch (Exception ex)
		{
			filePath = string.Empty;
			error = ex.Message;
			return false;
		}
	}

	private static string BuildMarkdown(int year, string season, int day, MartService? mart, MarketService? market, SocialSystem? social)
	{
		int totalDays = Game1.Date?.TotalDays ?? Dates.TotalDays(day, season, year);
		string farmerName = CleanInline(Game1.player?.Name, "农夫");
		string farmName = CleanInline(Game1.player?.farmName?.Value, "星露谷");
		int gold = Game1.player?.Money ?? 0;
		string seasonLabel = HistoryFormatter.SeasonName(season);

		StringBuilder sb = new StringBuilder(1024);
		sb.AppendLine($"# {farmName}农场经营简报（第 {year} 年 {seasonLabel} {day} 日）");
		sb.AppendLine();
		sb.AppendLine("## 一、农场概览");
		sb.AppendLine($"- **农夫**：{farmerName}");
		sb.AppendLine($"- **农场**：{farmName}");
		sb.AppendLine($"- **游戏日期**：第 {year} 年 {seasonLabel} {day} 日（Y{year} {season} {day}）");
		sb.AppendLine($"- **当前资金**：{gold.ToString("N0", CultureInfo.InvariantCulture)}g");
		sb.AppendLine();

		AppendMartSection(sb, mart, totalDays);
		AppendMarketSection(sb, market);
		AppendVipAndSocialSection(sb, mart, social);

		return sb.ToString();
	}

	private static void AppendMartSection(StringBuilder sb, MartService? mart, int today)
	{
		sb.AppendLine("## 二、农夫小超市");
		if (mart == null)
		{
			sb.AppendLine("- 小超市服务未启用。");
			sb.AppendLine();
			return;
		}

		if (mart.State is not MartState state)
		{
			sb.AppendLine("- 尚未加载小超市存档数据。");
			sb.AppendLine();
			return;
		}

		IReadOnlyList<Review> reviews = state.Reviews ?? (IReadOnlyList<Review>)Array.Empty<Review>();
		double avgStars = ReviewRules.Average(reviews);
		int[] revenue7d = mart.Sales.Revenue(today, 7);
		int sum7d = revenue7d.Sum();
		int todayRev = revenue7d.Length > 0 ? revenue7d[^1] : 0;

		sb.AppendLine($"- **门店状态**：{(mart.HasShop ? "已开业" : "尚未在农场建造门店")}（店型 `{mart.Type.Id}` · Lv.{mart.Level}）");
		sb.AppendLine($"- **店铺评分**：{avgStars:0.0} ★（共 {reviews.Count} 条评价，口碑 {state.Reputation}）");
		sb.AppendLine($"- **近 7 日营业额**：{sum7d.ToString("N0", CultureInfo.InvariantCulture)}g（今日 {todayRev.ToString("N0", CultureInfo.InvariantCulture)}g，钱箱待取 {state.Cashbox.ToString("N0", CultureInfo.InvariantCulture)}g）");

		if (SurgeRules.IsActive(state, today))
		{
			string surgeItem = CleanInline(state.SurgeItemName, state.SurgeGroup);
			sb.AppendLine($"- **美食探店风潮**：进行中 — {surgeItem}（品类 `{state.SurgeGroup}`，客流 ×{state.SurgeTrafficMult:0.00}，溢价 +{state.SurgePremiumBonus:P0}，连续缺货 {state.SurgeMissStreak}/{SurgeRules.CollapseMissLimit}）");
		}
		else if (state.SurgeCollapsed)
		{
			sb.AppendLine("- **美食探店风潮**：最近一次风潮因连续缺货崩盘。");
		}
		else
		{
			sb.AppendLine("- **美食探店风潮**：暂无进行中的风潮。");
		}

		PierreWarOutcome pierre = mart.GetPierreStatus();
		string endingTag = string.IsNullOrWhiteSpace(pierre.Ending) ? "normal" : pierre.Ending;
		string pierreLine = $"- **皮埃尔商战**：状态 `{endingTag}`（信任 {state.PierreTrust} / 敌意 {state.PierreHostility}）— {CleanInline(pierre.Summary, "常规竞争中")}";
		if (state.BoycottUntil >= today)
		{
			pierreLine += $"；行业抵制持续至第 {state.BoycottUntil} 天";
		}
		if (state.PierreSnipeDay == today)
		{
			pierreLine += "；今日正借缺货风波压价竞争";
		}
		sb.AppendLine(pierreLine);
		sb.AppendLine();
	}

	private static void AppendMarketSection(StringBuilder sb, MarketService? market)
	{
		sb.AppendLine("## 三、今日市场行情");
		if (market == null || !market.Enabled || market.State is not MarketState state)
		{
			sb.AppendLine("- 市场行情未启用或暂无当日价格数据。");
			sb.AppendLine();
			return;
		}

		IReadOnlyList<string> hotNames = market.HotNames();
		sb.AppendLine($"- **本周热门**：{(hotNames.Count > 0 ? string.Join("、", hotNames.Select(n => CleanInline(n, n))) : "暂无")}");
		if (market.TodayFestival is MarketFestivalInfo fest)
		{
			sb.AppendLine($"- **节日溢价窗口**：{CleanInline(fest.Name, fest.Id)}（+{fest.Bonus:P0}）");
		}
		int lastNightDiff = market.LastNightGold(state);
		if (lastNightDiff != 0)
		{
			string sign = lastNightDiff > 0 ? "+" : "";
			sb.AppendLine($"- **昨晚出货行情盈亏**：{sign}{lastNightDiff.ToString("N0", CultureInfo.InvariantCulture)}g");
		}

		IReadOnlyList<MarketRow> rows = market.AllRows();
		if (rows.Count == 0)
		{
			sb.AppendLine("- 今日暂无可展示的作物行情。");
			sb.AppendLine();
			return;
		}

		List<MarketRow> topGainers = rows
			.OrderByDescending(r => r.ChangePercent)
			.ThenByDescending(r => r.Factor)
			.ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
			.Take(5)
			.ToList();
		sb.AppendLine("- **涨幅 / 强势前列**：");
		foreach (MarketRow r in topGainers)
		{
			sb.AppendLine($"  - {FormatMarketRow(r)}");
		}

		List<MarketRow> topDrops = rows
			.Where(r => r.ChangePercent < 0f || r.Dumping)
			.OrderBy(r => r.ChangePercent)
			.ThenBy(r => r.Factor)
			.Take(3)
			.ToList();
		if (topDrops.Count > 0)
		{
			sb.AppendLine("- **回调 / 倾销预警**：");
			foreach (MarketRow r in topDrops)
			{
				sb.AppendLine($"  - {FormatMarketRow(r)}");
			}
		}
		sb.AppendLine();
	}

	private static void AppendVipAndSocialSection(StringBuilder sb, MartService? mart, SocialSystem? social)
	{
		sb.AppendLine("## 四、熟客 VIP 与社交动态");

		Dictionary<string, VipProfile>? vips = mart?.State?.Vips;
		if (vips != null && vips.Count > 0)
		{
			List<VipProfile> topVips = vips.Values
				.Where(v => v != null && !string.IsNullOrWhiteSpace(v.Npc))
				.OrderByDescending(v => v.TotalSpent)
				.ThenByDescending(v => v.Visits)
				.Take(5)
				.ToList();
			if (topVips.Count > 0)
			{
				sb.AppendLine("- **核心熟客 Top 5**：");
				foreach (VipProfile v in topVips)
				{
					string name = CleanInline(mart!.Display(v.Npc), v.Npc);
					string tier = TierLabel(MartVipRules.TierOf(v));
					sb.AppendLine($"  - {name}（{tier}）：到店 {v.Visits} 次，累计消费 {v.TotalSpent.ToString("N0", CultureInfo.InvariantCulture)}g");
				}
			}
		}
		else
		{
			sb.AppendLine("- **核心熟客**：暂无 VIP 到店消费记录。");
		}

		if (social == null)
		{
			sb.AppendLine("- **社交动态**：社交系统未启用。");
			sb.AppendLine();
			return;
		}

		List<(string Npc, RelationshipMilestone Milestone)> milestones = social.Milestones
			.Everything()
			.OrderByDescending(x => Dates.TotalDays(x.Milestone.Day, x.Milestone.Season, x.Milestone.Year))
			.Take(6)
			.ToList();
		if (milestones.Count > 0)
		{
			sb.AppendLine("- **近期关系里程碑**：");
			foreach ((string npc, RelationshipMilestone m) in milestones)
			{
				string npcName = CleanInline(Game1.getCharacterFromName(npc)?.displayName ?? npc, npc);
				string date = $"第 {m.Year} 年{HistoryFormatter.SeasonName(m.Season)} {m.Day} 日";
				string desc = CleanInline(MilestoneBook.Describe(m), m.Kind);
				sb.AppendLine($"  - [{date}] {npcName}：{desc}");
			}
		}

		List<GossipEntry> gossip = social.Gossip.Feed().Take(5).ToList();
		if (gossip.Count > 0)
		{
			sb.AppendLine("- **近期镇上八卦**：");
			foreach (GossipEntry g in gossip)
			{
				string text = CleanInline(string.IsNullOrWhiteSpace(g.Rumor) ? g.Fact : g.Rumor, "");
				if (text.Length > 0)
				{
					sb.AppendLine($"  - [{GossipBook.DateText(g)}] {text}");
				}
			}
		}
		sb.AppendLine();
	}

	private static string FormatMarketRow(MarketRow r)
	{
		string name = CleanInline(r.DisplayName, r.ItemId);
		string change = r.ChangePercent > 0f
			? $"+{r.ChangePercent:0.0}%"
			: $"{r.ChangePercent:0.0}%";
		List<string> tags = new List<string>(4);
		if (r.Hot)
		{
			tags.Add("热门");
		}
		if (r.FestivalSurge)
		{
			tags.Add("节日");
		}
		if (r.Dumping)
		{
			tags.Add("倾销");
		}
		if (r.Oversupplied)
		{
			tags.Add("供过于求");
		}
		string suffix = tags.Count > 0 ? $" [{string.Join("/", tags)}]" : string.Empty;
		return $"{name}：{r.TodayPrice}g（基准 {r.BasePrice}g，×{r.Factor:0.00}，{change}）{suffix}";
	}

	private static string TierLabel(VipTier tier) => tier switch
	{
		VipTier.Gold => "金卡 VIP",
		VipTier.Silver => "银卡 VIP",
		VipTier.Regular => "熟客",
		_ => "路人"
	};

	private static string SanitizeFileSegment(string? raw, string fallback)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return fallback;
		}
		char[] invalid = Path.GetInvalidFileNameChars();
		StringBuilder sb = new StringBuilder(raw.Length);
		foreach (char ch in raw.Trim().ToLowerInvariant())
		{
			if (ch == '/' || ch == '\\' || ch == '.' || Array.IndexOf(invalid, ch) >= 0)
			{
				continue;
			}
			if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
			{
				sb.Append(ch);
			}
		}
		return sb.Length > 0 ? sb.ToString() : fallback;
	}

	private static string CleanInline(string? value, string fallback)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return fallback;
		}
		return value.Replace('\r', ' ').Replace('\n', ' ').Trim();
	}

	private static string EnsureTrailingSeparator(string path) =>
		path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
			? path
			: path + Path.DirectorySeparatorChar;
}
