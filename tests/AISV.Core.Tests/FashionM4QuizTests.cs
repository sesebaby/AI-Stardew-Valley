using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using Xunit;

namespace AISV.Core.Tests;

public class FashionM4QuizTests
{
	private static readonly string[] NexusForbiddenWords =
	{
		"额度", "账号", "登录", "充值", "推广", "AI星露谷服务器",
		"支持作者", "支持一下", "打开就算完成",
		"Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad",
		"http://", "https://"
	};

	private static readonly string[] TownVillagers =
	{
		"Abigail", "Alex", "Caroline", "Clint", "Elliott", "Emily",
		"Gus", "Haley", "Harvey", "Leah", "Maru", "Penny",
		"Robin", "Sam", "Sebastian", "Shane"
	};

	private static OutfitQuizCandidate MakeCandidate(
		string npc,
		string display,
		string hatId,
		string hatName,
		OutfitQuizSourceKind source,
		string styleTag = "casual",
		string clueHint = "",
		string? borrowedFrom = null,
		string? borrowedFromDisplay = null,
		string? shirtId = null,
		string? pantsId = null)
	{
		return new OutfitQuizCandidate(
			NpcName: npc,
			DisplayName: display,
			HatId: hatId,
			HatName: hatName,
			ShirtId: shirtId,
			PantsId: pantsId,
			StyleTag: styleTag,
			ClueHint: clueHint,
			SourceKind: source,
			BorrowedFromNpc: borrowedFrom,
			BorrowedFromDisplay: borrowedFromDisplay);
	}

	[Fact]
	public void BuildRound_GeneratesFiveDistinctQuestionsWithFourUniqueChoices()
	{
		List<OutfitQuizCandidate> pool = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)47", "时尚帽", OutfitQuizSourceKind.MasqueradeBall, "masquerade"),
			MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe, "summer", "大晴天出门特意挑了清爽配饰"),
			MakeCandidate("Sam", "山姆", "(H)54", "宽松毛线帽", OutfitQuizSourceKind.DailyWardrobe, "cheerful"),
			MakeCandidate("Leah", "莉亚", "(H)42", "蘑菇帽", OutfitQuizSourceKind.DesertMakeover, "desert", shirtId: "(S)1000", pantsId: "(P)0"),
			MakeCandidate("Abigail", "阿比盖尔", "(H)70", "女巫帽", OutfitQuizSourceKind.FallbackWardrobe, "fall"),
			MakeCandidate("Penny", "潘妮", "(H)29", "雏菊发卡", OutfitQuizSourceKind.FallbackWardrobe, "spring")
		};

		List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(pool, TownVillagers, new Random(20260401));

		Assert.Equal(OutfitQuizRules.RoundsPerGame, round.Count);
		Assert.Equal(OutfitQuizRules.RoundsPerGame, round.Select(q => q.AnswerNpc).Distinct(StringComparer.OrdinalIgnoreCase).Count());

		foreach (OutfitQuizQuestion q in round)
		{
			Assert.Equal(OutfitQuizRules.ChoicesPerQuestion, q.Choices.Count);
			Assert.Equal(OutfitQuizRules.ChoicesPerQuestion, q.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count());
			Assert.Contains(q.AnswerNpc, q.Choices, StringComparer.OrdinalIgnoreCase);
			Assert.False(string.IsNullOrWhiteSpace(q.ClueLine));
			Assert.False(string.IsNullOrWhiteSpace(q.RevealLine));
			Assert.DoesNotContain(q.Subject.NpcName, q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain(q.Subject.DisplayName, q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(H)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(S)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(P)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Fact]
	public void BuildRound_PrioritizesBorrowedTricksCapsAtTwoAndAlwaysIncludesOriginalOwnerInChoices()
	{
		// 故意给 3 个互借彩蛋局，验证上限最多抽 2 题，且原主人即使不在 allVillagers 中也必进 4 选 1 干扰项。
		List<OutfitQuizCandidate> pool = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)88", "太阳镜", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "跟海莉借来换换口味", "Haley", "海莉"),
			MakeCandidate("Sam", "山姆", "(H)78", "青蛙帽", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "跟塞巴斯蒂安借来换换口味", "Sebastian", "塞巴斯蒂安"),
			MakeCandidate("Penny", "潘妮", "(H)89", "护目镜", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "跟玛鲁借来换换口味", "Maru", "玛鲁"),
			MakeCandidate("Leah", "莉亚", "(H)90", "采集者帽", OutfitQuizSourceKind.DailyWardrobe, "fall"),
			MakeCandidate("Abigail", "阿比盖尔", "(H)70", "女巫帽", OutfitQuizSourceKind.MasqueradeBall, "masquerade"),
			MakeCandidate("Harvey", "哈维", "(H)1", "圆顶礼帽", OutfitQuizSourceKind.FallbackWardrobe, "casual")
		};

		// 故意不含 Haley / Sebastian / Maru，验证 BorrowedFromNpc 仍会被强制加入干扰项。
		string[] partialVillagers = { "Alex", "Clint", "Elliott", "Gus", "Robin", "Shane" };

		for (int seed = 1; seed <= 12; seed++)
		{
			List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(pool, partialVillagers, new Random(seed * 97));
			Assert.Equal(OutfitQuizRules.RoundsPerGame, round.Count);

			List<OutfitQuizQuestion> borrowed = round.Where(q => q.IsBorrowedTrick).ToList();
			Assert.Equal(OutfitQuizRules.MaxBorrowedTricksPerRound, borrowed.Count);

			foreach (OutfitQuizQuestion q in borrowed)
			{
				Assert.Equal(OutfitQuizRules.ChoicesPerQuestion, q.Choices.Count);
				Assert.Equal(OutfitQuizRules.ChoicesPerQuestion, q.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count());
				Assert.Contains(q.AnswerNpc, q.Choices, StringComparer.OrdinalIgnoreCase);
				Assert.Contains(q.Subject.BorrowedFromNpc!, q.Choices, StringComparer.OrdinalIgnoreCase);

				// 答题前线索绝不能剧透穿戴者或原主人姓名。
				Assert.DoesNotContain(q.Subject.DisplayName, q.ClueLine, StringComparison.OrdinalIgnoreCase);
				Assert.DoesNotContain(q.Subject.BorrowedFromDisplay!, q.ClueLine, StringComparison.OrdinalIgnoreCase);
				Assert.DoesNotContain(q.Subject.BorrowedFromNpc!, q.ClueLine, StringComparison.OrdinalIgnoreCase);

				// 揭晓文案必须点破真实穿戴者与原主人。
				Assert.Contains(q.Subject.DisplayName, q.RevealLine, StringComparison.Ordinal);
				Assert.Contains(q.Subject.BorrowedFromDisplay!, q.RevealLine, StringComparison.Ordinal);
			}
		}
	}

	[Fact]
	public void BuildRound_FillsWithFallbackAndDegradesGracefullyWhenCandidatesInsufficient()
	{
		// 空池 / 单人 / 同人重复：优雅返回空列表。
		Assert.Empty(OutfitQuizRules.BuildRound(Array.Empty<OutfitQuizCandidate>(), TownVillagers, new Random(1)));
		Assert.Empty(OutfitQuizRules.BuildRound(
			new[] { MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe) },
			TownVillagers,
			new Random(2)));
		Assert.Empty(OutfitQuizRules.BuildRound(
			new[]
			{
				MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe),
				MakeCandidate("haley", "海莉", "(H)29", "雏菊发卡", OutfitQuizSourceKind.FallbackWardrobe)
			},
			TownVillagers,
			new Random(3)));

		// 仅 2 位候选且总村民仅 2 位：降级生成 2 题、每题 2 个不重复选项。
		List<OutfitQuizQuestion> tiny = OutfitQuizRules.BuildRound(
			new[]
			{
				MakeCandidate("Emily", "艾米丽", "(H)47", "时尚帽", OutfitQuizSourceKind.DailyWardrobe),
				MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe)
			},
			Array.Empty<string>(),
			new Random(4));
		Assert.Equal(2, tiny.Count);
		Assert.All(tiny, q =>
		{
			Assert.Equal(2, q.Choices.Count);
			Assert.Equal(2, q.Choices.Distinct(StringComparer.OrdinalIgnoreCase).Count());
			Assert.Contains(q.AnswerNpc, q.Choices, StringComparer.OrdinalIgnoreCase);
		});

		// 2 位主来源 + 4 位备选：优先保留 2 位主来源，再用备选补足至 5 题。
		List<OutfitQuizCandidate> mixed = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)47", "时尚帽", OutfitQuizSourceKind.MasqueradeBall, "masquerade"),
			MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe, "summer"),
			MakeCandidate("Sam", "山姆", "(H)54", "宽松毛线帽", OutfitQuizSourceKind.FallbackWardrobe, "casual"),
			MakeCandidate("Leah", "莉亚", "(H)42", "蘑菇帽", OutfitQuizSourceKind.FallbackWardrobe, "fall"),
			MakeCandidate("Maru", "玛鲁", "(H)89", "护目镜", OutfitQuizSourceKind.FallbackWardrobe, "casual"),
			MakeCandidate("Penny", "潘妮", "(H)29", "雏菊发卡", OutfitQuizSourceKind.FallbackWardrobe, "spring")
		};
		List<OutfitQuizQuestion> padded = OutfitQuizRules.BuildRound(mixed, TownVillagers, new Random(5));
		Assert.Equal(5, padded.Count);
		Assert.Contains(padded, q => q.AnswerNpc == "Emily");
		Assert.Contains(padded, q => q.AnswerNpc == "Haley");
	}

	[Fact]
	public void ResolveClueLine_UsesSafeAiClueAndBlocksLeakyNamesOrRawIds()
	{
		OutfitQuizCandidate emily = MakeCandidate("Emily", "艾米丽", "(H)41", "艾米丽的魔法帽", OutfitQuizSourceKind.DailyWardrobe, "masquerade");

		// 合法 AI 线索被采纳。
		Dictionary<string, string> goodAi = new()
		{
			["Emily"] = "偏爱亮眼色彩与缝纫灵感，帽檐间仿佛带着星尘微光。"
		};
		Assert.Equal(goodAi["Emily"], OutfitQuizRules.ResolveClueLine(emily, isBorrowedTrick: false, goodAi));

		// 泄漏人名或原始 (H) ID 的 AI 线索被拦截，且不会泄漏「艾米丽的魔法帽」中的姓名。
		Dictionary<string, string> leakyName = new() { ["Emily"] = "这是艾米丽最喜欢的帽子！" };
		string fallback1 = OutfitQuizRules.ResolveClueLine(emily, isBorrowedTrick: false, leakyName);
		Assert.DoesNotContain("艾米丽", fallback1, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("Emily", fallback1, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("(H)", fallback1, StringComparison.OrdinalIgnoreCase);

		Dictionary<string, string> leakyId = new() { ["Emily"] = "今天戴的是 (H)41 哦" };
		string fallback2 = OutfitQuizRules.ResolveClueLine(emily, isBorrowedTrick: false, leakyId);
		Assert.DoesNotContain("(H)41", fallback2, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("艾米丽", fallback2, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void ResolveClueLine_BlocksBorrowedSpoilerVariantsAndOriginalOwner()
	{
		OutfitQuizCandidate borrowed = MakeCandidate(
			"Emily", "艾米丽", "(H)88", "太阳镜",
			OutfitQuizSourceKind.BorrowedTrick, "borrowed", "",
			borrowedFrom: "Haley", borrowedFromDisplay: "海莉");

		string[] leakyClues =
		{
			"戴着借的太阳镜走在镇上格外耀眼",
			"今天借戴出门的太阳镜很有度假感",
			"这是一顶互借来的晴天招牌配饰",
			"Wearing a borrowed pair of shades today!",
			"Someone lent this sunny accessory for the walk",
			"A loaned look turning heads around the square",
			"风格像极了 Haley 平日里的最爱",
			"看着很像海莉衣橱里的夏日招牌"
		};

		foreach (string leaky in leakyClues)
		{
			Dictionary<string, string> ai = new() { ["Emily"] = leaky };
			string resolved = OutfitQuizRules.ResolveClueLine(borrowed, isBorrowedTrick: true, ai);
			Assert.NotEqual(leaky, resolved);
			Assert.DoesNotContain("Haley", resolved, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("海莉", resolved, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("Emily", resolved, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("艾米丽", resolved, StringComparison.OrdinalIgnoreCase);
		}

		// 非剧透词（含 silent/plenty，不应被 "lent" 误杀）与安全中文线索应正常放行。
		Dictionary<string, string> safeEn = new() { ["Emily"] = "A silent stroll with plenty of sunny flair" };
		Assert.Equal(safeEn["Emily"], OutfitQuizRules.ResolveClueLine(borrowed, isBorrowedTrick: true, safeEn));

		Dictionary<string, string> safeZh = new() { ["Emily"] = "在晴天广场上戴着酷酷墨镜，气场格外明快。" };
		Assert.Equal(safeZh["Emily"], OutfitQuizRules.ResolveClueLine(borrowed, isBorrowedTrick: true, safeZh));
	}

	[Fact]
	public void ResolveClueLine_BlocksRawShirtAndPantsIdsInClueHint()
	{
		OutfitQuizCandidate leakyShirt = MakeCandidate(
			"Leah", "莉亚", "(H)42", "蘑菇帽",
			OutfitQuizSourceKind.DesertMakeover, "desert",
			clueHint: "今天搭了 (S)1000 上衣走在集市上");
		string shirtResolved = OutfitQuizRules.ResolveClueLine(leakyShirt, isBorrowedTrick: false);
		Assert.NotEqual(leakyShirt.ClueHint, shirtResolved);
		Assert.DoesNotContain("(S)", shirtResolved, StringComparison.OrdinalIgnoreCase);

		OutfitQuizCandidate leakyPants = MakeCandidate(
			"Leah", "莉亚", "(H)42", "蘑菇帽",
			OutfitQuizSourceKind.DailyWardrobe, "fall",
			clueHint: "配着 (P)0 长裤散步很有秋日氛围");
		string pantsResolved = OutfitQuizRules.ResolveClueLine(leakyPants, isBorrowedTrick: false);
		Assert.NotEqual(leakyPants.ClueHint, pantsResolved);
		Assert.DoesNotContain("(P)", pantsResolved, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void ResolveClueLine_AsciiWordBoundaryAllowsSubstringsAndBlocksStandaloneNames()
	{
		OutfitQuizCandidate sam = MakeCandidate("Sam", "山姆", "(H)54", "宽松毛线帽", OutfitQuizSourceKind.DailyWardrobe, "cheerful");

		Dictionary<string, string> safeSameSample = new()
		{
			["Sam"] = "Same upbeat sample style with a cozy knit beanie"
		};
		Assert.Equal(safeSameSample["Sam"], OutfitQuizRules.ResolveClueLine(sam, isBorrowedTrick: false, safeSameSample));

		Dictionary<string, string> leakySam = new()
		{
			["Sam"] = "Totally Sam rocking a knit beanie near the river"
		};
		string blockedSam = OutfitQuizRules.ResolveClueLine(sam, isBorrowedTrick: false, leakySam);
		Assert.NotEqual(leakySam["Sam"], blockedSam);
		Assert.DoesNotContain("Sam", blockedSam, StringComparison.OrdinalIgnoreCase);

		Dictionary<string, string> leakySamPossessive = new()
		{
			["Sam"] = "Sam's signature cozy knit hat on a sunny day"
		};
		string blockedPossessive = OutfitQuizRules.ResolveClueLine(sam, isBorrowedTrick: false, leakySamPossessive);
		Assert.NotEqual(leakySamPossessive["Sam"], blockedPossessive);

		OutfitQuizCandidate gus = MakeCandidate("Gus", "格斯", "(H)1", "圆顶礼帽", OutfitQuizSourceKind.DailyWardrobe, "cozy");
		Dictionary<string, string> safeGust = new()
		{
			["Gus"] = "Braving an autumn gust in a warm classic hat"
		};
		Assert.Equal(safeGust["Gus"], OutfitQuizRules.ResolveClueLine(gus, isBorrowedTrick: false, safeGust));
	}

	[Fact]
	public void BuildRound_DowngradesSelfBorrowAndMissingOwnerToDailyWardrobe()
	{
		List<OutfitQuizCandidate> pool = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)88", "太阳镜", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "阳光明媚的清爽街拍", "Emily", "艾米丽"),
			MakeCandidate("Haley", "海莉", "(H)29", "雏菊发卡", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "田园花瓣风格的亮眼搭配", null, null),
			MakeCandidate("Leah", "莉亚", "(H)42", "蘑菇帽", OutfitQuizSourceKind.DailyWardrobe, "fall"),
			MakeCandidate("Sam", "山姆", "(H)54", "宽松毛线帽", OutfitQuizSourceKind.DailyWardrobe, "cheerful"),
			MakeCandidate("Penny", "潘妮", "(H)1", "圆顶礼帽", OutfitQuizSourceKind.FallbackWardrobe, "spring")
		};

		List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(pool, TownVillagers, new Random(12345));
		Assert.Equal(OutfitQuizRules.RoundsPerGame, round.Count);

		OutfitQuizQuestion emilyQ = Assert.Single(round, q => q.AnswerNpc == "Emily");
		Assert.False(emilyQ.IsBorrowedTrick);
		Assert.Equal(OutfitQuizSourceKind.DailyWardrobe, emilyQ.Subject.SourceKind);
		Assert.Null(emilyQ.Subject.BorrowedFromNpc);
		Assert.DoesNotContain("借来", emilyQ.RevealLine, StringComparison.Ordinal);

		OutfitQuizQuestion haleyQ = Assert.Single(round, q => q.AnswerNpc == "Haley");
		Assert.False(haleyQ.IsBorrowedTrick);
		Assert.Equal(OutfitQuizSourceKind.DailyWardrobe, haleyQ.Subject.SourceKind);
		Assert.Null(haleyQ.Subject.BorrowedFromNpc);
		Assert.DoesNotContain("借来", haleyQ.RevealLine, StringComparison.Ordinal);
	}

	[Fact]
	public void BuildRound_PureThreeBorrowedPoolCapsAtMaxBorrowedTricksPerRound()
	{
		List<OutfitQuizCandidate> onlyBorrowed = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)88", "太阳镜", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "", "Haley", "海莉"),
			MakeCandidate("Sam", "山姆", "(H)78", "青蛙帽", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "", "Sebastian", "塞巴斯蒂安"),
			MakeCandidate("Penny", "潘妮", "(H)89", "护目镜", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "", "Maru", "玛鲁")
		};

		for (int seed = 1; seed <= 8; seed++)
		{
			List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(onlyBorrowed, TownVillagers, new Random(seed * 31));
			Assert.Equal(OutfitQuizRules.MaxBorrowedTricksPerRound, round.Count);
			Assert.All(round, q => Assert.True(q.IsBorrowedTrick));
		}
	}

	[Theory]
	[InlineData(-1, 5, 0)]
	[InlineData(0, 5, 0)]
	[InlineData(1, 5, 0)]
	[InlineData(2, 5, 100)]
	[InlineData(3, 5, 180)]
	[InlineData(4, 5, 260)]
	[InlineData(5, 5, 350)]
	[InlineData(8, 5, 350)]
	[InlineData(0, 0, 0)]
	[InlineData(2, 0, 0)]
	[InlineData(1, 4, 0)]
	[InlineData(2, 4, 100)]
	[InlineData(3, 4, 180)]
	[InlineData(4, 4, 350)]
	[InlineData(1, 3, 0)]
	[InlineData(2, 3, 180)]
	[InlineData(3, 3, 350)]
	[InlineData(1, 2, 100)]
	[InlineData(2, 2, 350)]
	public void ComputeRewardAmount_MatchesExactTiersAndProportionalShortRounds(int right, int total, int expected)
	{
		int actual = OutfitQuizRules.ComputeRewardAmount(right, total);
		Assert.Equal(expected, actual);
		Assert.InRange(actual, 0, OutfitQuizRules.MaxDailyReward);
	}

	[Fact]
	public void AllQuizTexts_AreNonEmptyAndFreeOfNexusForbiddenWords()
	{
		List<string> texts = new();

		foreach (OutfitQuizSourceKind kind in Enum.GetValues<OutfitQuizSourceKind>())
		{
			string label = OutfitQuizRules.SourceLabel(kind);
			Assert.False(string.IsNullOrWhiteSpace(label));
			texts.Add(label);
		}

		for (int r = 0; r <= OutfitQuizRules.RoundsPerGame; r++)
		{
			string verdict = OutfitQuizRules.Verdict(r, OutfitQuizRules.RoundsPerGame);
			Assert.False(string.IsNullOrWhiteSpace(verdict));
			texts.Add(verdict);
		}
		Assert.Equal("", OutfitQuizRules.Verdict(0, 0));

		foreach (string style in new[] { "rain", "winter", "spring", "summer", "fall", "masquerade", "desert", "borrowed", "cheerful", "cozy", "casual" })
		{
			string label = OutfitQuizRules.StyleLabel(style);
			Assert.False(string.IsNullOrWhiteSpace(label));
			texts.Add(label);
		}

		List<OutfitQuizCandidate> allKinds = new()
		{
			MakeCandidate("Emily", "艾米丽", "(H)47", "时尚帽", OutfitQuizSourceKind.MasqueradeBall, "masquerade"),
			MakeCandidate("Haley", "海莉", "(H)88", "太阳镜", OutfitQuizSourceKind.DailyWardrobe, "summer"),
			MakeCandidate("Sam", "山姆", "(H)78", "青蛙帽", OutfitQuizSourceKind.BorrowedTrick, "borrowed", "", "Sebastian", "塞巴斯蒂安"),
			MakeCandidate("Leah", "莉亚", "(H)0", "牛仔帽", OutfitQuizSourceKind.DesertMakeover, "desert"),
			MakeCandidate("Abigail", "阿比盖尔", "(H)70", "女巫帽", OutfitQuizSourceKind.FallbackWardrobe, "fall")
		};
		List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(allKinds, TownVillagers, new Random(77));
		Assert.Equal(5, round.Count);
		foreach (OutfitQuizQuestion q in round)
		{
			Assert.False(string.IsNullOrWhiteSpace(q.ClueLine));
			Assert.False(string.IsNullOrWhiteSpace(q.RevealLine));
			texts.Add(q.ClueLine);
			texts.Add(q.RevealLine);
		}

		foreach (string text in texts)
		{
			foreach (string forbidden in NexusForbiddenWords)
			{
				Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
			}
		}
	}
}
