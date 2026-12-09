using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using AISV.Core.Storage;

namespace AISV.Core.News;

/// <summary>周报编辑部预约的头版广告（小超市或农场）。</summary>
public sealed class WeeklyFrontAd
{
	[JsonPropertyName("kind")]
	public string Kind { get; set; } = "";

	[JsonPropertyName("headline")]
	public string Headline { get; set; } = "";

	[JsonPropertyName("body")]
	public string Body { get; set; } = "";

	[JsonPropertyName("paid_gold")]
	public int PaidGold { get; set; }

	[JsonPropertyName("queued_day")]
	public int QueuedDay { get; set; }
}

/// <summary>玩家投稿给周报的短讯。</summary>
public sealed class WeeklySubmission
{
	[JsonPropertyName("author")]
	public string Author { get; set; } = "";

	[JsonPropertyName("title")]
	public string Title { get; set; } = "";

	[JsonPropertyName("body")]
	public string Body { get; set; } = "";

	[JsonPropertyName("queued_day")]
	public int QueuedDay { get; set; }
}

/// <summary>玩家花钱在周报刊登的八卦澄清声明。</summary>
public sealed class WeeklyStatement
{
	[JsonPropertyName("gossip_key")]
	public string GossipKey { get; set; } = "";

	[JsonPropertyName("title")]
	public string Title { get; set; } = "";

	[JsonPropertyName("body")]
	public string Body { get; set; } = "";

	[JsonPropertyName("paid_gold")]
	public int PaidGold { get; set; }

	[JsonPropertyName("queued_day")]
	public int QueuedDay { get; set; }
}

/// <summary>周六采访栏目的提问与农夫回复摘录。</summary>
public sealed class WeeklyInterview
{
	[JsonPropertyName("reporter")]
	public string Reporter { get; set; } = "";

	[JsonPropertyName("reporter_name")]
	public string ReporterName { get; set; } = "";

	[JsonPropertyName("question")]
	public string Question { get; set; } = "";

	[JsonPropertyName("player_name")]
	public string PlayerName { get; set; } = "";

	[JsonPropertyName("quote")]
	public string Quote { get; set; } = "";

	[JsonPropertyName("day")]
	public int Day { get; set; }
}

/// <summary>周报编辑部待出刊队列与统计状态（town/gazette_desk.json）。</summary>
public sealed class WeeklyNewsDeskData
{
	[JsonPropertyName("pending_ad")]
	public WeeklyFrontAd? PendingAd { get; set; }

	[JsonPropertyName("pending_submission")]
	public WeeklySubmission? PendingSubmission { get; set; }

	[JsonPropertyName("pending_statements")]
	public List<WeeklyStatement> PendingStatements { get; set; } = new List<WeeklyStatement>();

	[JsonPropertyName("pending_interview")]
	public WeeklyInterview? PendingInterview { get; set; }

	[JsonPropertyName("pending_gourmet_column")]
	public GourmetColumn? PendingGourmetColumn { get; set; }

	[JsonPropertyName("last_interview_week")]
	public int LastInterviewWeek { get; set; } = -1;

	[JsonPropertyName("mart_ad_boost_until_day")]
	public int MartAdBoostUntilDay { get; set; } = -1;

	[JsonPropertyName("recent_counter_days")]
	public List<int> RecentCounterDays { get; set; } = new List<int>();
}

/// <summary>周报编辑部纯规则：出刊前排队内容清理、采访时间窗与借流言反击频率统计。</summary>
public static class WeeklyNewsDesk
{
	public const string Path = "town/gazette_desk.json";

	public static readonly DocumentType<WeeklyNewsDeskData> Doc = new DocumentType<WeeklyNewsDeskData>("周报编辑部", 1, () => new WeeklyNewsDeskData());

	public const int FrontAdCost = 400;

	public const int StatementCost = 500;

	public const int MaxSubmissionChars = 80;

	/// <summary>每周六（6、13、20、27 日）为周报采访日。</summary>
	public static bool IsInterviewDay(int dayOfMonth) => dayOfMonth % 7 == 6;

	/// <summary>采访时段：上午 10:00 到下午 17:00。</summary>
	public static bool IsInterviewHours(int timeOfDay) => timeOfDay >= 1000 && timeOfDay <= 1700;

	/// <summary>反序列化后兜底保证集合与字符串不为 null。</summary>
	public static void Tidy(WeeklyNewsDeskData? d)
	{
		if (d == null)
		{
			return;
		}
		d.PendingStatements ??= new List<WeeklyStatement>();
		d.PendingStatements.RemoveAll(s => s == null);
		d.RecentCounterDays ??= new List<int>();
		if (d.PendingAd != null)
		{
			d.PendingAd.Kind ??= "";
			d.PendingAd.Headline ??= "";
			d.PendingAd.Body ??= "";
		}
		if (d.PendingSubmission != null)
		{
			d.PendingSubmission.Author ??= "";
			d.PendingSubmission.Title ??= "";
			d.PendingSubmission.Body ??= "";
		}
		foreach (WeeklyStatement s in d.PendingStatements)
		{
			s.GossipKey ??= "";
			s.Title ??= "";
			s.Body ??= "";
		}
		if (d.PendingInterview != null)
		{
			d.PendingInterview.Reporter ??= "";
			d.PendingInterview.ReporterName ??= "";
			d.PendingInterview.Question ??= "";
			d.PendingInterview.PlayerName ??= "";
			d.PendingInterview.Quote ??= "";
		}
		if (d.PendingGourmetColumn != null)
		{
			WeeklyNewsRules.TidyGourmetColumn(d.PendingGourmetColumn);
		}
	}

	/// <summary>统计最近 <paramref name="windowDays"/> 天内借流言反击的次数。</summary>
	public static int CountRecentCounters(WeeklyNewsDeskData d, int today, int windowDays = 7)
	{
		Tidy(d);
		int minDay = today - Math.Max(0, windowDays);
		return d.RecentCounterDays.Count(day => day >= minDay && day <= today);
	}

	/// <summary>记录一次借流言反击发生的日期，并顺手清理过旧的记录。</summary>
	public static void RecordCounterDay(WeeklyNewsDeskData d, int today)
	{
		Tidy(d);
		d.RecentCounterDays.Add(today);
		d.RecentCounterDays.RemoveAll(day => day < today - 14 || day > today);
	}

	/// <summary>出刊时取出所有待刊登内容并清空队列；若刊登了小超市头版广告，则激活接下来 3 天的热度加成。</summary>
	public static (WeeklyFrontAd? Ad, WeeklySubmission? Submission, List<WeeklyStatement> Statements, WeeklyInterview? Interview) ConsumeForIssue(
		WeeklyNewsDeskData desk,
		int issueTotalDay)
	{
		Tidy(desk);
		WeeklyFrontAd? ad = desk.PendingAd;
		WeeklySubmission? submission = desk.PendingSubmission;
		List<WeeklyStatement> statements = desk.PendingStatements.ToList();
		WeeklyInterview? interview = desk.PendingInterview;

		desk.PendingAd = null;
		desk.PendingSubmission = null;
		desk.PendingStatements.Clear();
		desk.PendingInterview = null;

		if (ad != null && string.Equals(ad.Kind, "mart", StringComparison.OrdinalIgnoreCase))
		{
			desk.MartAdBoostUntilDay = issueTotalDay + 3;
		}

		return (ad, submission, statements, interview);
	}

	/// <summary>取出并清空待刊美食家专栏草稿，避免编辑部队列长期滞留。</summary>
	public static GourmetColumn? ConsumePendingGourmetColumn(WeeklyNewsDeskData? desk)
	{
		if (desk == null)
		{
			return null;
		}
		Tidy(desk);
		GourmetColumn? column = desk.PendingGourmetColumn;
		desk.PendingGourmetColumn = null;
		return column;
	}

	/// <summary>出刊时一并取出待刊美食家专栏的重载，保持旧 4 元组签名兼容。</summary>
	public static (WeeklyFrontAd? Ad, WeeklySubmission? Submission, List<WeeklyStatement> Statements, WeeklyInterview? Interview) ConsumeForIssue(
		WeeklyNewsDeskData desk,
		int issueTotalDay,
		out GourmetColumn? gourmetColumn)
	{
		var consumed = ConsumeForIssue(desk, issueTotalDay);
		gourmetColumn = ConsumePendingGourmetColumn(desk);
		return consumed;
	}
}
