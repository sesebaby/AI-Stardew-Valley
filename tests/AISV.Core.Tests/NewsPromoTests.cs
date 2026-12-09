using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using AISV.Core.News;
using AISV.Core.Promo;
using AISV.Core.Social.Gossip;
using Xunit;

namespace AISV.Core.Tests;

public class NewsPromoTests
{
	private static readonly IReadOnlyList<string[]> Names = new List<string[]>
	{
		new[] { "Abigail", "阿比盖尔" },
		new[] { "Sam", "山姆" },
		new[] { "Pierre", "皮埃尔" }
	};

	[Theory]
	[InlineData(7, "spring", 1, 1)]
	[InlineData(14, "spring", 1, 2)]
	[InlineData(28, "spring", 1, 4)]
	[InlineData(7, "summer", 1, 5)]
	[InlineData(7, "spring", 2, 17)]
	public void IssueNumberCountsWeeksFromFirstSunday(int day, string season, int year, int issue)
	{
		Assert.Equal(issue, WeeklyNewsRules.IssueNumber(day, season, year));
	}

	[Fact]
	public void IssueDaysAreEverySunday()
	{
		Assert.Equal(new[] { 7, 14, 21, 28 }, Enumerable.Range(1, 28).Where(WeeklyNewsRules.IsIssueDay));
	}

	[Fact]
	public void FactsKeepNewestFifteenInOrder()
	{
		List<GossipEntry> entries = Enumerable.Range(1, 20).Select(d => new GossipEntry { Day = d, Season = "spring", Year = 1, Fact = "第" + d + "天" }).Reverse().ToList();
		List<GossipEntry> facts = WeeklyNewsRules.FactEntriesOf(entries);
		Assert.Equal(15, facts.Count);
		Assert.Equal(6, facts[0].Day);
		Assert.Equal(20, facts[^1].Day);
		Assert.Contains("] 第20天", WeeklyNewsRules.Facts(entries));
	}

	[Fact]
	public void FactCheckDropsSentencesWithUnknownNumbersOrPeople()
	{
		string facts = "- [第 1 年春 5 日] 阿比盖尔在矿洞里待了 3 个小时。";
		string text = "⛏️ 阿比盖尔在矿洞待了 3 个小时！山姆说他也去了。她挖到了 12 块铜矿。";
		string kept = NewspaperFactCheck.FilterSentences(text, facts, Names, out int dropped);
		Assert.Equal(2, dropped);
		Assert.Equal("⛏️ 阿比盖尔在矿洞待了 3 个小时！", kept);
	}

	[Fact]
	public void FactCheckTreatsInternalAndDisplayNameAsOnePerson()
	{
		Assert.True(NewspaperFactCheck.IsGrounded("Abigail went to the mines.", "阿比盖尔去了矿洞", Names));
		Assert.False(NewspaperFactCheck.IsGrounded("Pierre raised prices.", "阿比盖尔去了矿洞", Names));
		Assert.False(NewspaperFactCheck.ContainsName("Samuel", "Sam"));
	}

	[Fact]
	public void ParseAcceptsObjectOrArray()
	{
		Assert.Equal(2, WeeklyNewsRules.Parse("```json\n{\"articles\":[{\"text\":\"a\"},{\"text\":\"b\"}]}\n```")!.Count);
		Assert.Equal("x", WeeklyNewsRules.Parse("[\"x\"]")![0].Text);
		Assert.Null(WeeklyNewsRules.Parse("没写出来"));
	}

	[Fact]
	public void PublishNeedsAtLeastOneColumn()
	{
		Assert.Null(WeeklyNewsRules.Publish(null, "", Names, new WeeklyColumns(), 7, "spring", 1, null));
		WeeklyColumns columns = new WeeklyColumns();
		columns.Market.Add(new WeeklyMarketLine { ItemId = "(O)24", Name = "防风草", Price = 40, WeekChange = 12.5f });
		WeeklyNews? n = WeeklyNewsRules.Publish(new[] { new WeeklyNewsEntry { Text = "皮埃尔涨价了。" } }, "", Names, columns, 14, "spring", 1, ("山谷之外", "远方^的消息"));
		Assert.NotNull(n);
		Assert.Empty(n!.Stories);
		Assert.Equal(1, n.CutLines);
		Assert.Equal(2, n.Edition);
		Assert.Equal("远方的消息", n.FarBody);
	}

	[Fact]
	public void StoreReplacesSameDayAndKeepsTwelve()
	{
		List<WeeklyNews> all = new List<WeeklyNews>();
		for (int i = 1; i <= 14; i++)
		{
			WeeklyNewsRules.Store(all, new WeeklyNews { Day = 7, Season = "spring", Year = i, Edition = i });
		}
		WeeklyNewsRules.Store(all, new WeeklyNews { Day = 7, Season = "spring", Year = 14, Edition = 99 });
		Assert.Equal(12, all.Count);
		Assert.Equal(99, WeeklyNewsRules.Newest(all)[0].Edition);
	}

	[Fact]
	public void MailGoesOutOneOrTwoDaysAfterIssue()
	{
		WeeklyNews n = new WeeklyNews { Day = 7, Season = "spring", Year = 1 };
		Assert.False(WeeklyNewsRules.ShouldMail(n, 7));
		Assert.True(WeeklyNewsRules.ShouldMail(n, 8));
		Assert.True(WeeklyNewsRules.ShouldMail(n, 9));
		Assert.False(WeeklyNewsRules.ShouldMail(n, 10));
		Assert.Equal("AISV.WeeklyNews.1.spring.7", WeeklyNewsRules.MailKey(n));
	}

	[Fact]
	public void MailSummaryHasLeadMarketAndPointer()
	{
		WeeklyNews n = new WeeklyNews { Day = 7, Season = "spring", Year = 1, Edition = 1 };
		n.Stories.Add(new WeeklyNewsEntry { Text = "🎉 镇上开了舞会。" });
		n.Prices.Add(new WeeklyMarketLine { Name = "防风草", Price = 40, WeekChange = 12.5f });
		n.Jobs.Add(new WeeklyCommissionLine { Id = "c1" });
		string mail = WeeklyNewsRules.MailContent(n);
		Assert.Contains("头条：🎉 镇上开了舞会。", mail);
		Assert.Contains("防风草 40g（比一周前涨 12.5％）", mail);
		Assert.Contains("还有 1 条委托", mail);
		Assert.EndsWith("[#]鹈鹕镇周报 第1期", mail);
		Assert.DoesNotContain("%", mail);
	}

	[Fact]
	public void WeekChangeComparesWithFirstDay()
	{
		Assert.Equal(25f, WeeklyNewsRules.WeekChange(new[] { 0.8f, 0.9f, 1.0f }));
		Assert.Equal(0f, WeeklyNewsRules.WeekChange(new[] { 1f }));
	}

	private static JsonObject Content(string game = "星海旅人") => JsonNode.Parse($$"""
		{
		  "campaign": { "gameName": "《{{game}}》", "tagline": "一起去看星星。", "paperEveryIssues": 0, "letterEveryDays": 3 }
		}
		""")!.AsObject();

	[Fact]
	public void CampaignParseDropsExternalUrlsInNexusFlavor()
	{
		JsonObject raw = (JsonObject)Content()["campaign"]!;
		raw["url"] = "https://example.com/game";
		PromoCampaign c = PromoCampaign.Parse(raw);
		Assert.Equal("星海旅人", c.Game);
		Assert.Equal("一起去看星星", c.Line);
		Assert.Equal(1, c.PaperEveryIssues);
		Assert.Equal(28, c.LetterEveryDays);
		Assert.Equal("", c.Url);
	}

	[Fact]
	public void PromoTimingRespectsQuietDaysAndGaps()
	{
		PromoState s = new PromoState { FirstDay = 10 };
		Assert.False(PromoRules.Due(s, -1, 7, PromoRules.GossipQuietDays, 11));
		Assert.True(PromoRules.Due(s, -1, 7, PromoRules.GossipQuietDays, 12));
		Assert.False(PromoRules.Due(s, 12, 7, PromoRules.GossipQuietDays, 18));
		Assert.True(PromoRules.Due(s, 12, 7, PromoRules.GossipQuietDays, 19));
		PromoCampaign c = PromoCampaign.Parse(Content()["campaign"] as JsonObject);
		Assert.False(PromoRules.LetterDue(s, c, 30));
		Assert.True(PromoRules.LetterDue(s, c, 31));
		s.LetterGames.Add("星海旅人");
		Assert.False(PromoRules.LetterDue(s, c, 100));
		Assert.True(PromoRules.ArcRoom(1, 3));
		Assert.False(PromoRules.ArcRoom(2, 3));
	}

	[Fact]
	public void PaperColumnOnlyOnItsIssues()
	{
		PromoCampaign c = new PromoCampaign { GameName = "星海旅人", PaperEveryIssues = 4 };
		Assert.Null(PromoRules.PaperColumn(c, 3));
		(string title, string text) = PromoRules.PaperColumn(c, 8)!.Value;
		Assert.Equal("山谷之外", title);
		Assert.Contains("《星海旅人》", text);
		Assert.Null(PromoRules.PaperColumn(new PromoCampaign(), 4));
	}

	[Fact]
	public void PromoTextsUseTownWording()
	{
		PromoCampaign c = new PromoCampaign { GameName = "星海旅人", Tagline = "一起去看星星" };
		Assert.Equal("听说祖祖城有个叫远古牛哥的人做了个新游戏《星海旅人》，一起去看星星，挺想去看看的。", PromoRules.Gossip(c, "山姆").Chat);
		Assert.Equal(2, PromoRules.GroupLines(c, 2).Count);
		Assert.Single(PromoRules.GroupLines(c, 1));
		Assert.DoesNotContain("\n", PromoRules.LetterBody(c));
		Assert.StartsWith("@：^", PromoRules.LetterBody(c));
		AISV.Core.Stories.StoryArc arc = PromoRules.Arc(c, "AIStardewValley.Core", 1, "summer");
		Assert.Equal("AIStardewValley.Core/promo-y1-summer", arc.Id);
		Assert.All(arc.Goals, o => Assert.Equal("talk_to", o.Kind));
	}

	[Fact]
	public void PublishPreservesPlayerAuthoredDeskColumnsWithoutFactCheckStripping()
	{
		WeeklyFrontAd ad = new WeeklyFrontAd
		{
			Kind = "mart",
			Headline = "海莉都赞不绝口的 99g 特价^防风草",
			Body = "欢迎来小超市，山姆昨天买了 50 个[#]！",
			PaidGold = 400,
			QueuedDay = 5
		};
		WeeklySubmission sub = new WeeklySubmission
		{
			Author = "农夫@星露谷",
			Title = "阿比盖尔和矿洞的 88 个秘密",
			Body = "其实皮埃尔没说过$那种话。",
			QueuedDay = 6
		};
		WeeklyStatement[] statements =
		{
			new WeeklyStatement
			{
				GossipKey = "gossip:1",
				Title = "关于 33 块木头的澄清%",
				Body = "山姆当时在场，只是个误会。",
				PaidGold = 500,
				QueuedDay = 6
			}
		};
		WeeklyInterview interview = new WeeklyInterview
		{
			Reporter = "Abigail",
			ReporterName = "阿比盖尔",
			Question = "这周准备种 120 棵草莓吗？",
			PlayerName = "农夫",
			Quote = "是啊，皮埃尔那边买不到那么多[！]",
			Day = 6
		};

		// facts 为空时，常规 AI 新闻会被 fact check 删光，但玩家专栏必须原文保留（仅去掉信件控制符）。
		WeeklyNews? issue = WeeklyNewsRules.Publish(
			new[] { new WeeklyNewsEntry { Text = "阿比盖尔挖到了 12 块铜矿。" } },
			"",
			Names,
			new WeeklyColumns(),
			7,
			"spring",
			1,
			null,
			frontAd: ad,
			submission: sub,
			statements: statements,
			interview: interview);

		Assert.NotNull(issue);
		Assert.Empty(issue!.Stories);
		Assert.Equal(1, issue.CutLines);
		Assert.NotNull(issue.FrontAd);
		Assert.Equal("海莉都赞不绝口的 99g 特价防风草", issue.FrontAd!.Headline);
		Assert.Equal("欢迎来小超市，山姆昨天买了 50 个！", issue.FrontAd.Body);
		Assert.NotNull(issue.Submission);
		Assert.Equal("农夫星露谷", issue.Submission!.Author);
		Assert.Equal("阿比盖尔和矿洞的 88 个秘密", issue.Submission.Title);
		Assert.Equal("其实皮埃尔没说过那种话。", issue.Submission.Body);
		WeeklyStatement keptStatement = Assert.Single(issue.Statements);
		Assert.Equal("关于 33 块木头的澄清", keptStatement.Title);
		Assert.Equal("山姆当时在场，只是个误会。", keptStatement.Body);
		Assert.NotNull(issue.Interview);
		Assert.Equal("这周准备种 120 棵草莓吗？", issue.Interview!.Question);
		Assert.Equal("是啊，皮埃尔那边买不到那么多！", issue.Interview.Quote);
	}

	[Fact]
	public void TidyAndFactCheckHandleNullCollectionsAndNullInputsSafely()
	{
		WeeklyNews dirty = new WeeklyNews
		{
			Day = 7,
			Year = 1,
			Season = null!,
			FarTitle = null!,
			FarBody = null!,
			Stories = null!,
			Prices = null!,
			Jobs = null!,
			Purse = null!,
			Statements = null!
		};
		WeeklyNewsRules.Tidy(dirty);
		Assert.NotNull(dirty.Stories);
		Assert.NotNull(dirty.Prices);
		Assert.NotNull(dirty.Jobs);
		Assert.NotNull(dirty.Purse);
		Assert.NotNull(dirty.Statements);
		Assert.Equal("", dirty.Season);
		Assert.Equal("", dirty.FarTitle);
		Assert.Equal("", dirty.FarBody);

		WeeklyNews withNullElements = new WeeklyNews
		{
			Day = 7,
			Season = "spring",
			Year = 1,
			Stories = new List<WeeklyNewsEntry> { null!, new WeeklyNewsEntry { Text = null! } },
			Prices = new List<WeeklyMarketLine> { null!, new WeeklyMarketLine { ItemId = null!, Name = null! } },
			Jobs = new List<WeeklyCommissionLine> { null!, new WeeklyCommissionLine { Headline = null!, Id = null!, Poster = null!, PosterName = null!, Task = null! } },
			Purse = new List<string> { null!, "钱事" },
			Statements = new List<WeeklyStatement> { null!, new WeeklyStatement { GossipKey = null!, Title = null!, Body = null! } }
		};
		WeeklyNewsRules.Tidy(withNullElements);
		Assert.Single(withNullElements.Stories);
		Assert.Equal("", withNullElements.Stories[0].Text);
		Assert.Single(withNullElements.Prices);
		Assert.Equal("", withNullElements.Prices[0].Name);
		Assert.Single(withNullElements.Jobs);
		Assert.Equal("", withNullElements.Jobs[0].Headline);
		Assert.Single(withNullElements.Purse);
		Assert.Single(withNullElements.Statements);
		Assert.Equal("", withNullElements.Statements[0].Title);

		WeeklyNewsDeskData desk = new WeeklyNewsDeskData
		{
			PendingStatements = new List<WeeklyStatement> { null!, new WeeklyStatement { GossipKey = null!, Title = null!, Body = null! } }
		};
		WeeklyNewsDesk.Tidy(desk);
		Assert.Single(desk.PendingStatements);
		Assert.Equal("", desk.PendingStatements[0].GossipKey);

		Assert.True(NewspaperFactCheck.IsGrounded("镇上今天天气不错。", null!, null!));
		Assert.False(NewspaperFactCheck.IsGrounded("阿比盖尔挖到 3 块铜矿。", null!, Names));
	}
}
