using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.News;
using AISV.Core.Social;
using Xunit;

namespace AISV.Core.Tests;

public class GourmetNewsTests
{
	[Fact]
	public void PublishGourmetExtraWorksOnNonSundayAndPreservesScoresAndQuotesWithoutFactCheckStripping()
	{
		List<WeeklyNews> book = new List<WeeklyNews>();
		int version = 0;

		GourmetColumn column = new GourmetColumn
		{
			Title = "春雨里的 94 分松露油惊喜^@%#[]$",
			CriticName = "格斯$",
			ItemName = "松露油[特酿]",
			Group = "artisan#",
			Score = 94,
			SoldGold = 12800,
			PlayerQuote = "这是山谷清晨的味道@，12800g 值回票价^！",
			TownBuzz = "阿比盖尔和山姆都在议论 12800g 的成交价%[#]。",
			Day = 1,
			Season = "spring",
			Year = 1
		};

		Assert.False(WeeklyNewsRules.IsIssueDay(2));
		WeeklyNews published = WeeklyNewsRules.PublishGourmetExtra(book, column, day: 2, season: "spring", year: 1, touch: () => version++);

		Assert.Equal(1, version);
		Assert.Single(book);
		Assert.Equal(2, published.Day);
		Assert.Equal("spring", published.Season);
		Assert.Equal(1, published.Year);
		Assert.Equal(Dates.TotalDays(2, "spring", 1), published.TotalDay);
		Assert.Equal(WeeklyNewsRules.IssueNumber(2, "spring", 1), published.Edition);
		Assert.NotEmpty(published.Stories);

		Assert.NotNull(published.GourmetColumn);
		GourmetColumn kept = published.GourmetColumn!;
		Assert.Equal("春雨里的 94 分松露油惊喜", kept.Title);
		Assert.Equal("格斯", kept.CriticName);
		Assert.Equal("松露油特酿", kept.ItemName);
		Assert.Equal("artisan", kept.Group);
		Assert.Equal(94, kept.Score);
		Assert.Equal(12800, kept.SoldGold);
		Assert.Equal("这是山谷清晨的味道，12800g 值回票价！", kept.PlayerQuote);
		Assert.Equal("阿比盖尔和山姆都在议论 12800g 的成交价。", kept.TownBuzz);

		foreach (string field in new[] { kept.Title, kept.CriticName, kept.ItemName, kept.Group, kept.PlayerQuote, kept.TownBuzz })
		{
			Assert.DoesNotContain("^", field);
			Assert.DoesNotContain("@", field);
			Assert.DoesNotContain("%", field);
			Assert.DoesNotContain("#", field);
			Assert.DoesNotContain("[", field);
			Assert.DoesNotContain("]", field);
			Assert.DoesNotContain("$", field);
		}
	}

	[Fact]
	public void PublishGourmetExtraAttachesToExistingSameDayEditionWithoutLosingExistingArticles()
	{
		WeeklyNews existingSunday = new WeeklyNews
		{
			Day = 7,
			Season = "spring",
			Year = 1,
			Edition = 1,
			FarTitle = "镇外风向",
			FarBody = "矿洞附近天气晴朗。",
			FrontAd = new WeeklyFrontAd { Kind = "mart", Headline = "农夫小超市特卖", Body = "欢迎光临", PaidGold = 400, QueuedDay = 5 }
		};
		existingSunday.Stories.Add(new WeeklyNewsEntry { Text = "🎉 镇上开了春季集市。" });
		existingSunday.Prices.Add(new WeeklyMarketLine { ItemId = "(O)24", Name = "防风草", Price = 45, WeekChange = 10f });
		existingSunday.Jobs.Add(new WeeklyCommissionLine { Id = "c-1", Headline = "急需防风草" });

		List<WeeklyNews> book = new List<WeeklyNews> { existingSunday };
		int version = 0;

		GourmetColumn review = new GourmetColumn
		{
			Title = "周日午后的远古水果酒",
			CriticName = "威利",
			ItemName = "远古水果酒",
			Group = "artisan",
			Score = 98,
			SoldGold = 25000,
			PlayerQuote = "陈酿了整整两季。",
			TownBuzz = "全镇都听说卖出了 25000g。"
		};

		WeeklyNews updated = WeeklyNewsRules.PublishGourmetExtra(book, review, day: 7, season: "spring", year: 1, touch: () => version++);

		Assert.Equal(1, version);
		Assert.Same(existingSunday, Assert.Single(book));
		Assert.Same(existingSunday, updated);
		Assert.Single(updated.Stories);
		Assert.Equal("🎉 镇上开了春季集市。", updated.Stories[0].Text);
		Assert.Single(updated.Prices);
		Assert.Single(updated.Jobs);
		Assert.NotNull(updated.FrontAd);
		Assert.NotNull(updated.GourmetColumn);
		Assert.Equal(98, updated.GourmetColumn!.Score);
		Assert.Equal(25000, updated.GourmetColumn.SoldGold);
		Assert.Equal(7, updated.GourmetColumn.Day);
		Assert.Equal("spring", updated.GourmetColumn.Season);
		Assert.Equal(1, updated.GourmetColumn.Year);
	}

	[Fact]
	public void PublishGourmetExtraRespectsMaxEditionsAndKeepsRecentIssues()
	{
		List<WeeklyNews> book = new List<WeeklyNews>();
		for (int i = 1; i <= WeeklyNewsRules.MaxEditions; i++)
		{
			WeeklyNewsRules.Store(book, new WeeklyNews { Day = i, Season = "spring", Year = 1, Edition = WeeklyNewsRules.IssueNumber(i, "spring", 1) });
		}
		int version = 0;

		WeeklyNews extra = WeeklyNewsRules.PublishGourmetExtra(
			book,
			new GourmetColumn { Title = "第 13 天探店特刊", CriticName = "格斯", ItemName = "草莓派", Score = 88, SoldGold = 4200 },
			day: 13,
			season: "spring",
			year: 1,
			touch: () => version++);

		Assert.Equal(1, version);
		Assert.Equal(WeeklyNewsRules.MaxEditions, book.Count);
		Assert.DoesNotContain(book, n => n.Day == 1 && n.Season == "spring" && n.Year == 1);
		Assert.Contains(book, n => ReferenceEquals(n, extra) && n.Day == 13);
		Assert.Equal(13, WeeklyNewsRules.Newest(book)[0].Day);
	}

	[Fact]
	public void TidyAndDeskTidySanitizeStringsAndClampScoreAndSoldGold()
	{
		WeeklyNews issue = new WeeklyNews
		{
			Day = 3,
			Season = "summer",
			Year = 1,
			GourmetColumn = new GourmetColumn
			{
				Title = "爆分^测试$",
				CriticName = "艾利欧特@",
				ItemName = "杨桃果酒#",
				Group = "artisan%",
				Score = 150,
				SoldGold = -500,
				PlayerQuote = "[quote]",
				TownBuzz = "镇上^反响",
				Season = "summer$"
			}
		};
		WeeklyNewsRules.Tidy(issue);
		Assert.Equal(100, issue.GourmetColumn!.Score);
		Assert.Equal(0, issue.GourmetColumn.SoldGold);
		Assert.Equal("爆分测试", issue.GourmetColumn.Title);
		Assert.Equal("艾利欧特", issue.GourmetColumn.CriticName);
		Assert.Equal("杨桃果酒", issue.GourmetColumn.ItemName);
		Assert.Equal("artisan", issue.GourmetColumn.Group);
		Assert.Equal("quote", issue.GourmetColumn.PlayerQuote);
		Assert.Equal("镇上反响", issue.GourmetColumn.TownBuzz);
		Assert.Equal("summer", issue.GourmetColumn.Season);

		WeeklyNewsDeskData desk = new WeeklyNewsDeskData
		{
			PendingGourmetColumn = new GourmetColumn
			{
				Title = "待刊^特稿%",
				Score = -12,
				SoldGold = -1,
				PlayerQuote = null!,
				TownBuzz = null!
			}
		};
		WeeklyNewsDesk.Tidy(desk);
		Assert.NotNull(desk.PendingGourmetColumn);
		Assert.Equal("待刊特稿", desk.PendingGourmetColumn!.Title);
		Assert.Equal(0, desk.PendingGourmetColumn.Score);
		Assert.Equal(0, desk.PendingGourmetColumn.SoldGold);
		Assert.Equal("", desk.PendingGourmetColumn.PlayerQuote);
		Assert.Equal("", desk.PendingGourmetColumn.TownBuzz);

		string json = JsonSerializer.Serialize(issue);
		WeeklyNews? roundTrip = JsonSerializer.Deserialize<WeeklyNews>(json);
		WeeklyNewsRules.Tidy(roundTrip);
		Assert.NotNull(roundTrip?.GourmetColumn);
		Assert.Equal("爆分测试", roundTrip!.GourmetColumn!.Title);
		Assert.Equal(100, roundTrip.GourmetColumn.Score);
	}

	[Fact]
	public void SlotRouterClassifiesStoreGourmetColumnAsBackgroundAndStoreBargainAsDialogue()
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("store_gourmet_column"));
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("STORE_GOURMET_COLUMN"));
		Assert.Equal(AiSlot.Dialogue, SlotRouter.Classify("store_bargain"));
		Assert.Equal(AiSlot.Dialogue, SlotRouter.Classify("STORE_BARGAIN"));

		ModConfig saver = new ModConfig { TokenSaverMode = true };
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("store_gourmet_column", saver));
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("store_bargain", saver));
	}

	[Fact]
	public void StorePreservesSundayMorningGourmetExtraWhenSundayNightIssueHasNoGourmetColumn()
	{
		List<WeeklyNews> book = new List<WeeklyNews>();
		GourmetColumn morningColumn = new GourmetColumn
		{
			Title = "周日早间探店特刊：金色松露油",
			CriticName = "艾利欧特",
			ItemName = "松露油",
			Group = "artisan",
			Score = 95,
			SoldGold = 18000,
			PlayerQuote = "清晨压榨的芳香。",
			TownBuzz = "全镇食客早上都在排队。"
		};

		WeeklyNews morningExtra = WeeklyNewsRules.PublishGourmetExtra(book, morningColumn, day: 7, season: "spring", year: 1);
		Assert.Single(book);
		Assert.NotNull(morningExtra.GourmetColumn);

		WeeklyNews sundayNightIssue = new WeeklyNews
		{
			Day = 7,
			Season = "spring",
			Year = 1,
			Edition = WeeklyNewsRules.IssueNumber(7, "spring", 1)
		};
		sundayNightIssue.Stories.Add(new WeeklyNewsEntry { Text = "📰 周日晚间正式周报出刊。" });

		WeeklyNewsRules.Store(book, sundayNightIssue);

		WeeklyNews kept = Assert.Single(book);
		Assert.Same(sundayNightIssue, kept);
		Assert.NotNull(kept.GourmetColumn);
		Assert.Equal("周日早间探店特刊：金色松露油", kept.GourmetColumn!.Title);
		Assert.Equal(95, kept.GourmetColumn.Score);
		Assert.Equal(18000, kept.GourmetColumn.SoldGold);
		Assert.Single(kept.Stories);
		Assert.Equal("📰 周日晚间正式周报出刊。", kept.Stories[0].Text);
	}

	[Fact]
	public void DeskConsumePendingGourmetColumnAndOverloadClearPendingState()
	{
		WeeklyNewsDeskData desk = new WeeklyNewsDeskData
		{
			PendingAd = new WeeklyFrontAd { Kind = "mart", Headline = "特卖", Body = "欢迎", PaidGold = 400, QueuedDay = 6 },
			PendingGourmetColumn = new GourmetColumn
			{
				Title = "周末美食专栏^",
				CriticName = "格斯@",
				ItemName = "杨桃果酒",
				Score = 92,
				SoldGold = 9500
			}
		};

		var consumed = WeeklyNewsDesk.ConsumeForIssue(desk, issueTotalDay: 7, out GourmetColumn? gourmet);

		Assert.NotNull(consumed.Ad);
		Assert.NotNull(gourmet);
		Assert.Equal("周末美食专栏", gourmet!.Title);
		Assert.Equal("格斯", gourmet.CriticName);
		Assert.Equal(92, gourmet.Score);
		Assert.Null(desk.PendingGourmetColumn);
		Assert.Null(WeeklyNewsDesk.ConsumePendingGourmetColumn(desk));
	}
}
