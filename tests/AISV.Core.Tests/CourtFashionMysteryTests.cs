using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Court;
using Xunit;

namespace AISV.Core.Tests;

public class CourtFashionMysteryTests
{
	private static readonly string[] NexusBannedWords =
	{
		"额度", "账号", "登录", "充值", "推广", "AI星露谷服务器", "支持作者", "支持一下",
		"打开就算完成", "Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad"
	};

	private static readonly HashSet<string> MissingSignatureHatLocations =
		new(StringComparer.OrdinalIgnoreCase) { "Saloon", "Town", "HaleyHouse", "SeedShop" };

	private static readonly HashSet<string> SwappedFestivalCostumeLocations =
		new(StringComparer.OrdinalIgnoreCase) { "HaleyHouse", "Saloon", "Town", "ArchaeologyHouse" };

	[Fact]
	public void SeasonalMysteryPoolSelectsBothFashionTemplatesWithValidExhibitsAndLocations()
	{
		MysteryCaseRecord? hatCase = null;
		MysteryCaseRecord? costumeCase = null;
		MysteryCaseRecord? hatCaseFiveExhibits = null;
		MysteryCaseRecord? costumeCaseFiveExhibits = null;

		for (int seed = 1; seed <= 400; seed++)
		{
			MysteryCaseRecord rec = CourtRules.GenerateSeasonalMystery(seed, seasonIndex: seed % 4, caseCounter: seed % 5);
			if (rec.IncidentSummary.Contains("招牌帽饰", StringComparison.Ordinal))
			{
				hatCase ??= rec;
				if (rec.Exhibits.Count >= 4)
				{
					hatCaseFiveExhibits ??= rec;
				}
			}
			else if (rec.IncidentSummary.Contains("压轴礼服", StringComparison.Ordinal))
			{
				costumeCase ??= rec;
				if (rec.Exhibits.Count >= 4)
				{
					costumeCaseFiveExhibits ??= rec;
				}
			}

			if (hatCase != null && costumeCase != null && hatCaseFiveExhibits != null && costumeCaseFiveExhibits != null)
			{
				break;
			}
		}

		Assert.NotNull(hatCase);
		Assert.NotNull(costumeCase);
		Assert.NotNull(hatCaseFiveExhibits);
		Assert.NotNull(costumeCaseFiveExhibits);

		AssertValidFashionMystery(hatCase!, expectedCrimeLocation: "Saloon", MissingSignatureHatLocations);
		AssertValidFashionMystery(hatCaseFiveExhibits!, expectedCrimeLocation: "Saloon", MissingSignatureHatLocations);

		AssertValidFashionMystery(costumeCase!, expectedCrimeLocation: "HaleyHouse", SwappedFestivalCostumeLocations);
		AssertValidFashionMystery(costumeCaseFiveExhibits!, expectedCrimeLocation: "HaleyHouse", SwappedFestivalCostumeLocations);
	}

	[Fact]
	public void FashionMysteryAccusationsResolveTrueCulpritAndWrongInnocentCorrectly()
	{
		MysteryCaseRecord? hatCase = FindFashionMystery("招牌帽饰");
		MysteryCaseRecord? costumeCase = FindFashionMystery("压轴礼服");

		Assert.NotNull(hatCase);
		Assert.NotNull(costumeCase);

		// 1) 招牌帽饰失窃案：指认真凶 + 关键矛盾物证 -> 破案成功 + 神探勋章 + 高分
		AccusationEvaluation hatWithKey = CourtRules.EvaluateAccusation(hatCase!, hatCase!.TrueCulprit, hatCase.KeyContradictionExhibitId);
		Assert.True(hatWithKey.IsCorrectCulprit);
		Assert.True(hatWithKey.KeyExhibitCorroborated);
		Assert.Equal(96, hatWithKey.VerdictScore);
		Assert.Equal(VerdictTier.Acquitted, hatWithKey.Verdict);
		Assert.Equal(NewspaperSealKind.DetectiveMedal, hatWithKey.Seal);
		AssertNoNexusBannedWords(hatWithKey.Headline);
		AssertNoNexusBannedWords(hatWithKey.Summary);

		AccusationEvaluation hatWithoutKey = CourtRules.EvaluateAccusation(hatCase, hatCase.TrueCulprit, null);
		Assert.True(hatWithoutKey.IsCorrectCulprit);
		Assert.False(hatWithoutKey.KeyExhibitCorroborated);
		Assert.True(hatWithKey.VerdictScore > hatWithoutKey.VerdictScore);

		// 执行结案：指认真凶写入 Resolved & SolvedCorrectly
		AccusationEvaluation resolvedCorrect = CourtRules.ResolveMysteryAccusation(hatCase, hatCase.TrueCulprit, hatCase.KeyContradictionExhibitId);
		Assert.True(resolvedCorrect.IsCorrectCulprit);
		Assert.True(hatCase.Resolved);
		Assert.True(hatCase.SolvedCorrectly);
		Assert.Equal(hatCase.TrueCulprit, hatCase.AccusedNpc);

		// 2) 礼服掉包案：冤枉无辜红鲱鱼 -> 结案失败 + 铁栏印章 + SolvedCorrectly == false
		string innocent = costumeCase!.RedHerrings[0].SuspectNpc;
		AccusationEvaluation resolvedWrong = CourtRules.ResolveMysteryAccusation(costumeCase, innocent, costumeCase.KeyContradictionExhibitId);
		Assert.False(resolvedWrong.IsCorrectCulprit);
		Assert.False(resolvedWrong.KeyExhibitCorroborated);
		Assert.Equal(NewspaperSealKind.WantedJailBars, resolvedWrong.Seal);
		Assert.True(costumeCase.Resolved);
		Assert.False(costumeCase.SolvedCorrectly);
		Assert.Equal(innocent, costumeCase.AccusedNpc);
		AssertNoNexusBannedWords(resolvedWrong.Headline);
		AssertNoNexusBannedWords(resolvedWrong.Summary);

		// FinalizeHearing 与新闻头版生成无禁词且印章一致
		HearingCaseRecord solvedHearing = new()
		{
			CaseId = hatCase.CaseId,
			DayNumber = 18,
			Mode = CourtMode.SeasonalMystery,
			Offense = OffenseKind.MysteryCase,
			DefendantName = "Farmer",
			WitnessNpc = hatCase.TrueCulprit,
			VenueName = "Saloon",
			BaseSeverity = 24,
			HeartsScore = 6f,
			WitnessCertainty = 0.5f,
			Mystery = hatCase,
			Exhibits = hatCase.Exhibits
		};
		hatCase.Exhibits[0].Collected = true;
		CourtRules.FinalizeHearing(solvedHearing);
		Assert.Equal(VerdictTier.Acquitted, solvedHearing.Verdict);
		Assert.Equal(NewspaperSealKind.DetectiveMedal, solvedHearing.NewspaperSeal);
		AssertNoNexusBannedWords(solvedHearing.NewspaperHeadline);
		AssertNoNexusBannedWords(solvedHearing.NewspaperBody);
	}

	[Fact]
	public void FashionMysteryGenerationIsDeterministicAndRedactsCulpritInEarlyStages()
	{
		for (int seed = 1; seed <= 250; seed++)
		{
			MysteryCaseRecord a = CourtRules.GenerateSeasonalMystery(seed, seasonIndex: 2, caseCounter: 1);
			if (!a.IncidentSummary.Contains("招牌帽饰", StringComparison.Ordinal)
				&& !a.IncidentSummary.Contains("压轴礼服", StringComparison.Ordinal))
			{
				continue;
			}

			MysteryCaseRecord b = CourtRules.GenerateSeasonalMystery(seed, seasonIndex: 2, caseCounter: 1);
			Assert.Equal(a.CaseId, b.CaseId);
			Assert.Equal(a.TrueCulprit, b.TrueCulprit);
			Assert.Equal(a.KeyContradictionExhibitId, b.KeyContradictionExhibitId);
			Assert.Equal(a.Exhibits.Select(e => e.LocationFound), b.Exhibits.Select(e => e.LocationFound));

			string innocent = a.RedHerrings[0].SuspectNpc;
			RedactedRoleplayContext earlyCtx = CourtGuard.RedactMysterySecretsForStage(a, CourtPhase.InvestigatingClues, innocent);
			Assert.Equal("UNKNOWN", earlyCtx.TrueCulprit);
			Assert.Equal("UNRESOLVED", earlyCtx.KeyContradictionNote);
			return;
		}

		Assert.Fail("在 250 个随机种子内未抽到任何风尚悬案模板。");
	}

	private static MysteryCaseRecord? FindFashionMystery(string keyword)
	{
		for (int seed = 1; seed <= 400; seed++)
		{
			MysteryCaseRecord rec = CourtRules.GenerateSeasonalMystery(seed, seasonIndex: seed % 4, caseCounter: seed % 7);
			if (rec.IncidentSummary.Contains(keyword, StringComparison.Ordinal))
			{
				return rec;
			}
		}
		return null;
	}

	private static void AssertValidFashionMystery(
		MysteryCaseRecord rec,
		string expectedCrimeLocation,
		HashSet<string> allowedLocations)
	{
		Assert.False(string.IsNullOrWhiteSpace(rec.CaseId));
		Assert.False(string.IsNullOrWhiteSpace(rec.VictimNpc));
		Assert.False(string.IsNullOrWhiteSpace(rec.TrueCulprit));
		Assert.NotEqual(rec.VictimNpc, rec.TrueCulprit);
		Assert.Equal(expectedCrimeLocation, rec.CrimeLocation);
		Assert.False(string.IsNullOrWhiteSpace(rec.CrimeTimeWindow));

		Assert.Contains(rec.TrueCulprit, rec.Suspects);
		Assert.DoesNotContain(rec.VictimNpc, rec.Suspects);
		Assert.Equal(rec.Suspects.Count, rec.Suspects.Distinct(StringComparer.OrdinalIgnoreCase).Count());

		Assert.InRange(rec.RedHerrings.Count, 2, 3);
		Assert.DoesNotContain(rec.RedHerrings, r => string.Equals(r.SuspectNpc, rec.TrueCulprit, StringComparison.OrdinalIgnoreCase));

		Assert.InRange(rec.Exhibits.Count, 3, 5);
		Assert.Equal(rec.Exhibits.Count, rec.Exhibits.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

		EvidenceExhibit? keyExhibit = rec.Exhibits.FirstOrDefault(e => e.IsContradiction && e.Id == rec.KeyContradictionExhibitId);
		Assert.NotNull(keyExhibit);
		Assert.Equal("alibi_time_location", keyExhibit!.TargetClaimKey);

		AssertNoNexusBannedWords(rec.IncidentSummary);
		foreach (EvidenceExhibit ex in rec.Exhibits)
		{
			Assert.False(string.IsNullOrWhiteSpace(ex.Title));
			Assert.False(string.IsNullOrWhiteSpace(ex.Summary));
			Assert.False(string.IsNullOrWhiteSpace(ex.LocationFound));
			Assert.Contains(ex.LocationFound, allowedLocations);
			AssertNoNexusBannedWords(ex.Title);
			AssertNoNexusBannedWords(ex.Summary);
		}
	}

	private static void AssertNoNexusBannedWords(string text)
	{
		Assert.False(string.IsNullOrWhiteSpace(text));
		foreach (string word in NexusBannedWords)
		{
			Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
		}
	}
}
