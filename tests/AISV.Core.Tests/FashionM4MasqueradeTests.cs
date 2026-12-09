using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using AISV.Core.Text;
using Xunit;

namespace AISV.Core.Tests;

public class FashionM4MasqueradeTests
{
	[Fact]
	public void IsMasqueradeNight_OnlyMatchesBiweeklyFridays5And19()
	{
		for (int day = 0; day <= 30; day++)
		{
			bool expected = day is 5 or 19;
			Assert.Equal(expected, MasqueradeRules.IsMasqueradeNight(day, isFestivalDay: false, auctionScheduledTonight: false));
		}

		// 其他周五（第 12 / 26 日）不得触发
		Assert.False(MasqueradeRules.IsMasqueradeNight(12, isFestivalDay: false, auctionScheduledTonight: false));
		Assert.False(MasqueradeRules.IsMasqueradeNight(26, isFestivalDay: false, auctionScheduledTonight: false));
	}

	[Fact]
	public void IsMasqueradeNight_StrictlyMutuallyExclusiveWithFestivalAndAuction()
	{
		Assert.False(MasqueradeRules.IsMasqueradeNight(5, isFestivalDay: true, auctionScheduledTonight: false));
		Assert.False(MasqueradeRules.IsMasqueradeNight(19, isFestivalDay: true, auctionScheduledTonight: false));
		Assert.False(MasqueradeRules.IsMasqueradeNight(5, isFestivalDay: false, auctionScheduledTonight: true));
		Assert.False(MasqueradeRules.IsMasqueradeNight(19, isFestivalDay: false, auctionScheduledTonight: true));
		Assert.False(MasqueradeRules.IsMasqueradeNight(19, isFestivalDay: true, auctionScheduledTonight: true));

		Assert.Equal(1900, MasqueradeRules.StartTime);
		Assert.Equal(2330, MasqueradeRules.EndTime);
		Assert.Equal(2540, MasqueradeRules.CurfewForceEndTime);
		Assert.True(MasqueradeRules.IsWithinEventWindow(1900));
		Assert.True(MasqueradeRules.IsWithinEventWindow(2230));
		Assert.False(MasqueradeRules.IsWithinEventWindow(1850));
		Assert.False(MasqueradeRules.IsWithinEventWindow(2330));
	}

	[Fact]
	public void ThemePool_HasFiveThemesWithVerifiedVanillaHatsAndStableRotation()
	{
		IReadOnlyList<MasqueradeThemeSpec> themes = MasqueradeRules.Themes;
		Assert.Equal(5, themes.Count);

		string[] expectedIds = { "starlight_gala", "sea_breeze", "autumn_harvest", "forest_fairy", "mine_chic" };
		Assert.Equal(expectedIds, themes.Select(t => t.Id).ToArray());

		foreach (MasqueradeThemeSpec spec in themes)
		{
			Assert.False(string.IsNullOrWhiteSpace(spec.Title));
			Assert.False(string.IsNullOrWhiteSpace(spec.Hint));
			Assert.NotEmpty(spec.Keywords);
			Assert.NotEmpty(spec.SuggestedHatIds);
			foreach (string hatId in spec.SuggestedHatIds)
			{
				Assert.True(
					NpcWardrobeRules.IsKnownVanillaHatId(hatId),
					$"主题 {spec.Id} 推荐帽饰 {hatId} 必须是经校验的原版 1.6 (H) 帽饰 ID。");
			}
		}

		// 相同参数确定性一致
		MasqueradeThemeSpec a = MasqueradeRules.PickTheme(year: 2, season: "fall", day: 19, worldSeed: 424242);
		MasqueradeThemeSpec b = MasqueradeRules.PickTheme(year: 2, season: "fall", day: 19, worldSeed: 424242);
		Assert.Equal(a.Id, b.Id);

		// 连续 5 个双周舞会夜无缝轮换覆盖全部 5 套主题且相邻两期不重复
		(int Year, string Season, int Day)[] consecutiveNights =
		{
			(1, "spring", 5),
			(1, "spring", 19),
			(1, "summer", 5),
			(1, "summer", 19),
			(1, "fall", 5)
		};
		List<string> pickedIds = new();
		foreach ((int y, string s, int d) in consecutiveNights)
		{
			pickedIds.Add(MasqueradeRules.PickTheme(y, s, d, worldSeed: 98765).Id);
		}
		Assert.Equal(5, pickedIds.Distinct(StringComparer.Ordinal).Count());
		for (int i = 1; i < pickedIds.Count; i++)
		{
			Assert.NotEqual(pickedIds[i - 1], pickedIds[i]);
		}
	}

	[Fact]
	public void ScoreEntryOffline_RewardsThemeMatchingHatAndKeywordsDeterministically()
	{
		MasqueradeThemeSpec gala = MasqueradeRules.FindTheme("starlight_gala")!;
		Assert.NotNull(gala);

		MasqueradeEntryRecord onTheme = new()
		{
			ActorId = "farmer:1001",
			DisplayName = "农夫甲",
			IsFarmer = true,
			FarmerId = 1001,
			HatId = "(H)2",
			OutfitSummary = "大礼帽 + 红色复古礼服西装"
		};
		MasqueradeEntryRecord plain = new()
		{
			ActorId = "farmer:1002",
			DisplayName = "农夫乙",
			IsFarmer = true,
			FarmerId = 1002,
			HatId = "",
			OutfitSummary = "普通农装"
		};

		int onThemeScore1 = MasqueradeRules.ScoreEntryOffline(onTheme, gala, seed: 777);
		int onThemeScore2 = MasqueradeRules.ScoreEntryOffline(onTheme, gala, seed: 777);
		int plainScore = MasqueradeRules.ScoreEntryOffline(plain, gala, seed: 777);

		Assert.Equal(onThemeScore1, onThemeScore2);
		Assert.InRange(onThemeScore1, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);
		Assert.InRange(plainScore, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);
		Assert.True(onThemeScore1 >= plainScore + 20, $"切题穿搭({onThemeScore1})应显著高于普通穿搭({plainScore})。");
	}

	[Fact]
	public void RankEntries_SortsMultiFarmerAndNpcEntriesDeterministicallyOnTies()
	{
		List<MasqueradeEntryRecord> entries = new()
		{
			new() { ActorId = "npc:Leah", DisplayName = "莉亚", IsFarmer = false, QueueOrder = 4, Score = 88 },
			new() { ActorId = "farmer:2002", DisplayName = "农夫二号", IsFarmer = true, FarmerId = 2002, QueueOrder = 3, Score = 92 },
			new() { ActorId = "npc:Abigail", DisplayName = "阿比盖尔", IsFarmer = false, QueueOrder = 1, Score = 92 },
			new() { ActorId = "farmer:1001", DisplayName = "农夫一号", IsFarmer = true, FarmerId = 1001, QueueOrder = 2, Score = 92 },
			new() { ActorId = "npc:Sam", DisplayName = "山姆", IsFarmer = false, QueueOrder = 5, Score = 79 },
			// 与 Leah 同分且同 QueueOrder，按 ActorId 字典序决定先后
			new() { ActorId = "npc:Elliott", DisplayName = "艾利欧特", IsFarmer = false, QueueOrder = 4, Score = 88 }
		};

		List<MasqueradeEntryRecord> ranked = MasqueradeRules.RankEntries(entries);
		Assert.Equal(6, ranked.Count);

		// 92 分三人按 QueueOrder 1 -> 2 -> 3 稳定排序
		Assert.Equal("npc:Abigail", ranked[0].ActorId);
		Assert.Equal(1, ranked[0].Rank);
		Assert.Equal("farmer:1001", ranked[1].ActorId);
		Assert.Equal(2, ranked[1].Rank);
		Assert.Equal("farmer:2002", ranked[2].ActorId);
		Assert.Equal(3, ranked[2].Rank);

		// 88 分同 QueueOrder 按 ActorId 字典序：npc:Elliott < npc:Leah
		Assert.Equal("npc:Elliott", ranked[3].ActorId);
		Assert.Equal(4, ranked[3].Rank);
		Assert.Equal("npc:Leah", ranked[4].ActorId);
		Assert.Equal(5, ranked[4].Rank);

		// 79 分末位
		Assert.Equal("npc:Sam", ranked[5].ActorId);
		Assert.Equal(6, ranked[5].Rank);

		// 离线评语与三位评委台词非空
		MasqueradeThemeSpec theme = MasqueradeRules.FindTheme("sea_breeze")!;
		string topComment = MasqueradeRules.BuildOfflineJudgeComment(ranked[0], theme, rank: 1);
		string otherComment = MasqueradeRules.BuildOfflineJudgeComment(ranked[4], theme, rank: 5);
		Assert.Contains("阿比盖尔", topComment);
		Assert.False(string.IsNullOrWhiteSpace(otherComment));

		(string emily, string haley, string gus) = MasqueradeRules.BuildOfflineJudgeLines(theme, ranked[0].DisplayName, ranked[0].Score);
		Assert.Contains("阿比盖尔", emily);
		Assert.Contains("阿比盖尔", haley);
		Assert.Contains("阿比盖尔", gus);
	}

	[Fact]
	public void RecordHistoryAndSettlementIdempotency_EnforceCapsAndDeduplicate()
	{
		MasqueradeBook book = new();

		// 连续写入 30 场舞会历史，必须裁剪至上限 24 且保留最新场次
		for (int i = 1; i <= 30; i++)
		{
			MasqueradeNightRecord night = new()
			{
				NightId = $"masq_{i}",
				TotalDay = i * 14,
				Year = 1 + (i / 8),
				Season = "spring",
				Day = i % 2 == 0 ? 19 : 5,
				ThemeId = "starlight_gala",
				ThemeTitle = "星光复古之夜",
				WinnerId = $"farmer:{i}",
				WinnerName = $"冠军{i}",
				Awarded = true,
				SettlementId = $"settle_{i}"
			};
			MasqueradeRules.RecordHistory(book, night);
		}

		Assert.Equal(MasqueradeBook.MaxHistory, book.History.Count);
		Assert.Equal("masq_30", book.History[0].NightId);
		Assert.Equal("masq_7", book.History[^1].NightId);
		Assert.DoesNotContain(book.History, h => h.NightId == "masq_1");
		Assert.Equal(30 * 14, book.LastNightDay);

		// 同 NightId 覆盖更新不新增条目
		MasqueradeRules.RecordHistory(book, new MasqueradeNightRecord
		{
			NightId = "masq_30",
			TotalDay = 30 * 14,
			ThemeId = "mine_chic",
			ThemeTitle = "酷飒探险工装",
			WinnerName = "更新后冠军"
		});
		Assert.Equal(MasqueradeBook.MaxHistory, book.History.Count);
		Assert.Equal("更新后冠军", book.History[0].WinnerName);

		// 颁奖结算 ID 幂等防重与 64 上限裁剪
		Assert.True(MasqueradeRules.TryMarkSettlementAwarded(book, "masq_award:night_A"));
		Assert.False(MasqueradeRules.TryMarkSettlementAwarded(book, "MASQ_AWARD:NIGHT_A"));
		for (int i = 0; i < 70; i++)
		{
			Assert.True(MasqueradeRules.TryMarkSettlementAwarded(book, $"masq_award:batch_{i}"));
		}
		Assert.Equal(MasqueradeBook.MaxAwardedSettlementIds, book.AwardedSettlementIds.Count);
		Assert.Contains("masq_award:batch_69", book.AwardedSettlementIds);

		// JSON 序列化往返正常
		string json = JsonSerializer.Serialize(book);
		MasqueradeBook? roundTrip = JsonSerializer.Deserialize<MasqueradeBook>(json);
		Assert.NotNull(roundTrip);
		Assert.Equal(MasqueradeBook.MaxHistory, roundTrip!.History.Count);
		Assert.Equal(MasqueradeBook.MaxAwardedSettlementIds, roundTrip.AwardedSettlementIds.Count);
		Assert.False(MasqueradeBannerDto.Empty.IsLive);
		Assert.Empty(MasqueradeBannerDto.Empty.Leaderboard);
	}

	[Fact]
	public void RankEntries_HandlesNullEmptyAndNullElements()
	{
		Assert.Empty(MasqueradeRules.RankEntries(null));
		Assert.Empty(MasqueradeRules.RankEntries(new List<MasqueradeEntryRecord>()));

		List<MasqueradeEntryRecord> mixed = new()
		{
			null!,
			new MasqueradeEntryRecord { ActorId = "farmer:42", DisplayName = "阿星", IsFarmer = true, FarmerId = 42, QueueOrder = 1, Score = 85 },
			null!
		};
		List<MasqueradeEntryRecord> ranked = MasqueradeRules.RankEntries(mixed);
		Assert.Single(ranked);
		Assert.Equal("farmer:42", ranked[0].ActorId);
		Assert.Equal(1, ranked[0].Rank);
	}

	[Fact]
	public void ScoreEntryOffline_HandlesNullInputsAndLongStrings()
	{
		Assert.Equal(MasqueradeRules.MinScore, MasqueradeRules.ScoreEntryOffline(null, null));

		MasqueradeEntryRecord nullFields = new()
		{
			ActorId = null!,
			DisplayName = null!,
			HatId = null!,
			OutfitSummary = null!
		};
		int nullFieldsScore = MasqueradeRules.ScoreEntryOffline(nullFields, null, seed: int.MinValue);
		Assert.InRange(nullFieldsScore, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);

		string veryLongSummary = new string('装', 16000) + " 礼帽 复古 西装 " + new string('x', 16000);
		MasqueradeEntryRecord longEntry = new()
		{
			ActorId = "farmer:" + new string('9', 4096),
			DisplayName = new string('名', 2048),
			HatId = "(H)2",
			OutfitSummary = veryLongSummary
		};
		MasqueradeThemeSpec gala = MasqueradeRules.FindTheme("starlight_gala")!;
		int score1 = MasqueradeRules.ScoreEntryOffline(longEntry, gala, seed: int.MinValue);
		int score2 = MasqueradeRules.ScoreEntryOffline(longEntry, gala, seed: int.MinValue);
		Assert.Equal(score1, score2);
		Assert.InRange(score1, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);
	}

	[Fact]
	public void PickTheme_CrossYearBoundaryAndMinValueSeedNeverOverflowOrRepeat()
	{
		int[] seeds = { 0, 1, -1, 424242, int.MinValue, int.MaxValue };
		foreach (int seed in seeds)
		{
			MasqueradeThemeSpec y1Winter19 = MasqueradeRules.PickTheme(year: 1, season: "winter", day: 19, worldSeed: seed);
			MasqueradeThemeSpec y2Spring5 = MasqueradeRules.PickTheme(year: 2, season: "spring", day: 5, worldSeed: seed);
			Assert.NotNull(y1Winter19);
			Assert.NotNull(y2Spring5);
			Assert.NotEqual(y1Winter19.Id, y2Spring5.Id);
		}

		// 异常年份与季节也必须稳定兜底
		MasqueradeThemeSpec fallback = MasqueradeRules.PickTheme(year: 0, season: null, day: 5, worldSeed: int.MinValue);
		Assert.Contains(MasqueradeRules.Themes, t => t.Id == fallback.Id);
	}

	[Fact]
	public void FindTheme_MatchesLocalizedTitlesExactAndSubstring()
	{
		Dictionary<string, string> fakeI18n = new(StringComparer.Ordinal)
		{
			["fashion.masquerade.theme.starlight_gala.title"] = "Starlight Retro Gala",
			["fashion.masquerade.theme.sea_breeze.title"] = "Meeresbrise Sommerparty",
			["fashion.masquerade.theme.forest_fairy.title"] = "森の妖精ファンタジー"
		};

		try
		{
			Tr.Use(key => fakeI18n.TryGetValue(key, out string? val) ? val : null);

			Assert.Equal("starlight_gala", MasqueradeRules.FindTheme("Starlight Retro Gala")?.Id);
			Assert.Equal("starlight_gala", MasqueradeRules.FindTheme("starlight retro")?.Id);
			Assert.Equal("sea_breeze", MasqueradeRules.FindTheme("Meeresbrise Sommerparty")?.Id);
			Assert.Equal("sea_breeze", MasqueradeRules.FindTheme("Meeresbrise")?.Id);
			Assert.Equal("forest_fairy", MasqueradeRules.FindTheme("森の妖精")?.Id);

			// 原始中文标题与主题 ID 仍保持兼容
			Assert.Equal("starlight_gala", MasqueradeRules.FindTheme("星光复古之夜")?.Id);
			Assert.Equal("mine_chic", MasqueradeRules.FindTheme("mine_chic")?.Id);
			Assert.Null(MasqueradeRules.FindTheme(null));
			Assert.Null(MasqueradeRules.FindTheme("   "));
			Assert.Null(MasqueradeRules.FindTheme("no_such_theme_xyz"));
		}
		finally
		{
			Tr.Use(_ => null);
		}
	}

	[Fact]
	public void MasqueradePhase_NormalizeAndHelpersCoverAllStates()
	{
		Assert.Equal(MasqueradePhase.Closed, MasqueradePhase.Normalize(null));
		Assert.Equal(MasqueradePhase.Closed, MasqueradePhase.Normalize(""));
		Assert.Equal(MasqueradePhase.Closed, MasqueradePhase.Normalize("   "));
		Assert.Equal(MasqueradePhase.Closed, MasqueradePhase.Normalize("unknown_phase"));
		Assert.Equal(MasqueradePhase.Scheduled, MasqueradePhase.Normalize(" SCHEDULED "));
		Assert.Equal(MasqueradePhase.Gathering, MasqueradePhase.Normalize("gathering"));
		Assert.Equal(MasqueradePhase.Runway, MasqueradePhase.Normalize("RuNwAy"));
		Assert.Equal(MasqueradePhase.Judging, MasqueradePhase.Normalize("JUDGING"));
		Assert.Equal(MasqueradePhase.Awarded, MasqueradePhase.Normalize("awarded"));
		Assert.Equal(MasqueradePhase.Closed, MasqueradePhase.Normalize("Closed"));

		Assert.False(MasqueradePhase.IsLivePhase(null));
		Assert.False(MasqueradePhase.IsLivePhase(MasqueradePhase.Scheduled));
		Assert.False(MasqueradePhase.IsLivePhase(MasqueradePhase.Closed));
		Assert.True(MasqueradePhase.IsLivePhase(MasqueradePhase.Gathering));
		Assert.True(MasqueradePhase.IsLivePhase(MasqueradePhase.Runway));
		Assert.True(MasqueradePhase.IsLivePhase(MasqueradePhase.Judging));
		Assert.True(MasqueradePhase.IsLivePhase(MasqueradePhase.Awarded));

		Assert.True(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Gathering));
		Assert.True(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Runway));
		Assert.False(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Scheduled));
		Assert.False(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Judging));
		Assert.False(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Awarded));
		Assert.False(MasqueradePhase.CanAcceptEntries(MasqueradePhase.Closed));
		Assert.False(MasqueradePhase.CanAcceptEntries(null));
	}

	[Fact]
	public void DefaultChineseTexts_MatchFallbackGuestAndContainNoNexusForbiddenWords()
	{
		string[] nexusForbiddenWords =
		{
			"额度", "账号", "登录", "充值", "推广", "AI星露谷服务器",
			"支持作者", "支持一下", "打开就算完成",
			"Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad",
			"http://", "https://"
		};

		List<string> texts = new();
		foreach (MasqueradeThemeSpec theme in MasqueradeRules.Themes)
		{
			texts.Add(theme.Title);
			texts.Add(theme.Hint);
			texts.Add(MasqueradeRules.GetThemeTitle(theme));
			texts.Add(MasqueradeRules.GetThemeHint(theme));
			(string emily, string haley, string gus) = MasqueradeRules.BuildOfflineJudgeLines(theme, "", 88);
			Assert.Contains("参赛嘉宾", emily);
			Assert.DoesNotContain("今晚之星", emily);
			Assert.Contains("参赛嘉宾", haley);
			Assert.Contains("参赛嘉宾", gus);
			texts.Add(emily);
			texts.Add(haley);
			texts.Add(gus);
		}

		string[] phases =
		{
			MasqueradePhase.Scheduled,
			MasqueradePhase.Gathering,
			MasqueradePhase.Runway,
			MasqueradePhase.Judging,
			MasqueradePhase.Awarded,
			MasqueradePhase.Closed,
			""
		};
		foreach (string p in phases)
		{
			string label = MasqueradeRules.GetPhaseLabel(p);
			Assert.False(string.IsNullOrWhiteSpace(label));
			texts.Add(label);
		}

		for (int rank = 1; rank <= 4; rank++)
		{
			for (int order = 0; order < 3; order++)
			{
				MasqueradeEntryRecord sample = new() { ActorId = $"npc:G{order}", DisplayName = order == 0 ? "" : $"嘉宾{order}", QueueOrder = order };
				string comment = MasqueradeRules.BuildOfflineJudgeComment(sample, MasqueradeRules.DefaultTheme, rank);
				Assert.False(string.IsNullOrWhiteSpace(comment));
				if (rank == 1 && order == 0)
				{
					Assert.Contains("参赛嘉宾", comment);
				}
				texts.Add(comment);
			}
		}

		foreach (string text in texts)
		{
			foreach (string forbidden in nexusForbiddenWords)
			{
				Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
			}
		}

		// 验证 FashionStateSnapshot 新增字段 JSON 往返
		FashionStateSnapshot snap = new()
		{
			Revision = 7,
			SaloonVoucherEpoch = 42,
			MasqueradeThemeId = "forest_fairy",
			MasqueradeTheme = "秘境森系奇遇",
			MasqueradeActive = true
		};
		FashionStateSnapshot? roundTrip = JsonSerializer.Deserialize<FashionStateSnapshot>(JsonSerializer.Serialize(snap));
		Assert.NotNull(roundTrip);
		Assert.Equal(42, roundTrip!.SaloonVoucherEpoch);
		Assert.Equal("forest_fairy", roundTrip.MasqueradeThemeId);
	}
}
