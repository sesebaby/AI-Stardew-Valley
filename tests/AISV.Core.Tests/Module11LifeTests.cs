using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AISV.Core.Life;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class Module11LifeTests
{
	private static readonly string[] ExpectedAllNpcs =
	{
		"Haley", "Sam", "Leah", "Maru", "Penny", "Abigail", "Pam", "Gus", "Linus", "Emily", "Willy", "Robin",
		"Shane", "Clint", "Demetrius", "Alex", "Sebastian", "Elliott", "Harvey", "Caroline", "Pierre", "Marnie",
		"Jodi", "Kent", "Evelyn", "George", "Lewis", "Jas", "Vincent", "Wizard", "Krobus", "Dwarf", "Sandy", "Leo"
	};

	private static readonly HashSet<string> ValidLocations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"Town", "Saloon", "Beach", "Mountain", "Forest", "ArchaeologyHouse"
	};

	private static readonly HashSet<string> ValidMoods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"happy", "surprised", "sad", "angry", "neutral"
	};

	private static string RepoRoot()
	{
		DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AISV.sln")))
		{
			dir = dir.Parent;
		}
		return dir!.FullName;
	}

	private static string GoalsJsonPath() => Path.Combine(RepoRoot(), "src/AISV.Mod/assets/life/goals.json");

	private static LifeCatalog LoadBundledCatalog() => LifeCatalog.Parse(File.ReadAllText(GoalsJsonPath()));

	private static LifeGoalDef MakeDef(string npc = "Haley", int steps = 4, int helpStep = 2) => new LifeGoalDef
	{
		Id = npc.ToLowerInvariant() + "_test_goal",
		Npc = npc,
		Goal = "办展",
		Steps = Enumerable.Range(1, steps).Select(i => "第" + i + "步").ToList(),
		Help = helpStep > 0 ? new LifeHelp { Step = helpStep, Item = "(O)388", Amount = 5, Ask = "ask", Thanks = "thanks" } : null,
		Ending = new LifeEnding { Cast = new List<string> { npc } }
	};

	[Fact]
	public void BundledGoalsHave34DistinctVillagersZeroProblemsAndValidAssets()
	{
		string root = RepoRoot();
		string rawJson = File.ReadAllText(GoalsJsonPath());
		LifeCatalog catalog = LifeCatalog.Parse(rawJson);

		Assert.Empty(catalog.Problems);
		Assert.True(catalog.Goals.Count >= 34, $"Expected >= 34 goals, got {catalog.Goals.Count}");
		Assert.Equal(catalog.Goals.Count, catalog.Goals.Select(g => g.Npc).Distinct(StringComparer.OrdinalIgnoreCase).Count());
		Assert.Equal(catalog.Goals.Count, catalog.Goals.Select(g => g.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

		foreach (string npc in ExpectedAllNpcs)
		{
			Assert.Contains(catalog.Goals, g => string.Equals(g.Npc, npc, StringComparison.OrdinalIgnoreCase));
		}

		foreach (LifeGoalDef g in catalog.Goals)
		{
			Assert.Contains(g.Ending.Location, ValidLocations);
			Assert.True(LifeRules.Lines(g.Ending.Lines, g.Ending.Cast).Count >= 3, g.Id);
			foreach (string rawLine in g.Ending.Lines)
			{
				string[] parts = rawLine.Split('|');
				Assert.True(parts.Length >= 3, $"{g.Id} line missing mood: {rawLine}");
				Assert.Contains(parts[2].Trim(), ValidMoods);
			}
			if (g.Help != null)
			{
				Assert.StartsWith("(O)", g.Help.Item, StringComparison.Ordinal);
			}
			if (g.Ending.Prop.Length > 0)
			{
				bool isVanilla = LifeRules.VanillaProp(g.Ending.Prop) != null;
				bool propExists = File.Exists(Path.Combine(root, "src/AISV.Mod/assets/life/props", g.Ending.Prop + ".png"));
				Assert.True(isVanilla || propExists, $"Invalid prop '{g.Ending.Prop}' on {g.Id}");
			}
			if (g.Ending.Art.Length > 0)
			{
				bool artExists = File.Exists(Path.Combine(root, "src/AISV.Mod/assets/diary/life", g.Ending.Art + ".png"));
				Assert.True(artExists, $"Invalid art '{g.Ending.Art}' on {g.Id}");
			}
		}

		// Nexus banned words check
		string[] banned = { "额度", "账号", "登录", "充值", "推广", "AI星露谷服务器", "支持作者", "支持一下", "打开就算完成", "Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad" };
		foreach (string word in banned)
		{
			Assert.DoesNotContain(word, rawJson, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Fact]
	public void ResolveSetbackAndBenefitUseExplicitMetadataOrDeterministicFallback()
	{
		LifeCatalog catalog = LoadBundledCatalog();
		LifeGoalDef haley = catalog.Get("haley_exhibit")!;
		Assert.NotNull(haley.Setback);
		Assert.NotNull(haley.Benefit);
		Assert.Same(haley.Setback, LifeRules.ResolveSetbackDef(haley));
		Assert.Same(haley.Benefit, LifeRules.ResolveBenefitDef(haley));

		LifeGoalDef minimal = MakeDef("Clint", steps: 3, helpStep: 1);
		LifeSetbackDef fallbackSetback = LifeRules.ResolveSetbackDef(minimal);
		Assert.False(string.IsNullOrWhiteSpace(fallbackSetback.Title));
		Assert.False(string.IsNullOrWhiteSpace(fallbackSetback.Prompt));
		Assert.Equal(250, fallbackSetback.RescueCost);
		Assert.Equal("(O)388", fallbackSetback.RescueItem);
		Assert.Equal(5, fallbackSetback.RescueAmount);

		LifeGoalDef noHelp = MakeDef("Willy", steps: 3, helpStep: 0);
		LifeSetbackDef fallbackNoHelp = LifeRules.ResolveSetbackDef(noHelp);
		Assert.Equal(250, fallbackNoHelp.RescueCost);
		Assert.Equal("", fallbackNoHelp.RescueItem);

		LifeBenefitDef fallbackBenefit = LifeRules.ResolveBenefitDef(minimal);
		Assert.False(string.IsNullOrWhiteSpace(fallbackBenefit.Id));
		Assert.False(string.IsNullOrWhiteSpace(fallbackBenefit.Title));
		Assert.True(fallbackBenefit.Value > 0);
	}

	[Fact]
	public void SetbackTriggersAtThirtyPercentThresholdAndOnlyOnce()
	{
		LifeGoalDef def = MakeDef(steps: 4, helpStep: 2);

		// Stage 0 is not eligible
		LifeGoal atStart = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 0 };
		Assert.False(LifeRules.TryTriggerSetback(atStart, def, 10, 0.0));
		Assert.False(atStart.SetbackRolled);

		// Roll 0.30 does not trigger (threshold is < 0.30), but marks rolled
		LifeGoal missed = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 1 };
		Assert.False(LifeRules.TryTriggerSetback(missed, def, 10, 0.30));
		Assert.True(missed.SetbackRolled);
		Assert.False(missed.SetbackActive);
		Assert.False(LifeRules.TryTriggerSetback(missed, def, 11, 0.05));

		// Roll 0.29 triggers
		LifeGoal hit = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 2 };
		Assert.True(LifeRules.TryTriggerSetback(hit, def, 14, 0.29));
		Assert.True(hit.SetbackRolled);
		Assert.True(hit.SetbackActive);
		Assert.Equal(14, hit.SetbackDay);
		Assert.False(string.IsNullOrWhiteSpace(hit.SetbackTitle));
		Assert.False(string.IsNullOrWhiteSpace(hit.SetbackPrompt));
		Assert.Equal(SetbackOutcomes.None, hit.SetbackOutcome);
	}

	[Fact]
	public void SetbackRescueClearsBlockAndGivesBonusProgress()
	{
		LifeGoalDef def = MakeDef(steps: 4, helpStep: 2);
		LifeGoal g = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 1, LastStepDay = 5 };
		Assert.True(LifeRules.TryTriggerSetback(g, def, 10, 0.10));

		Assert.True(LifeRules.ResolveSetbackRescue(g, def, 12, byPlayer: true));
		Assert.False(g.SetbackActive);
		Assert.Equal(SetbackOutcomes.Rescued, g.SetbackOutcome);
		Assert.True(g.RescuedByPlayer);
		Assert.Equal(12, g.LastStepDay);
		Assert.Equal(1, g.Helped);
		Assert.True(g.Active);
	}

	[Fact]
	public void SetbackTimeoutBecomesDelayedOrRegretAfterFourteenDays()
	{
		LifeGoalDef def = MakeDef(steps: 4, helpStep: 2);
		LifeGoal delayed = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 1, LastStepDay = 5 };
		Assert.True(LifeRules.TryTriggerSetback(delayed, def, 10, 0.10));

		Assert.Null(LifeRules.ResolveSetbackTimeout(delayed, def, 10 + LifeRules.SetbackDelayDays - 1, 0.10));
		Assert.True(delayed.SetbackActive);

		Assert.Equal(SetbackOutcomes.Delayed, LifeRules.ResolveSetbackTimeout(delayed, def, 10 + LifeRules.SetbackDelayDays, 0.50));
		Assert.False(delayed.SetbackActive);
		Assert.Equal(SetbackOutcomes.Delayed, delayed.SetbackOutcome);
		Assert.Equal(10 + LifeRules.SetbackDelayDays, delayed.LastStepDay);
		Assert.True(delayed.Active);

		LifeGoal regret = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 3, LastStepDay = 5 };
		Assert.True(LifeRules.TryTriggerSetback(regret, def, 20, 0.05));
		Assert.Equal(SetbackOutcomes.Regret, LifeRules.ResolveSetbackTimeout(regret, def, 20 + LifeRules.SetbackDelayDays, 0.20));
		Assert.False(regret.SetbackActive);
		Assert.Equal(SetbackOutcomes.Regret, regret.SetbackOutcome);
		Assert.Equal("dropped", regret.Outcome);
		Assert.Equal(20 + LifeRules.SetbackDelayDays, regret.EndedDay);
		Assert.False(regret.Active);
	}

	[Fact]
	public void CompletingGoalActivatesOngoingBenefit()
	{
		LifeCatalog catalog = LoadBundledCatalog();
		LifeGoalDef haley = catalog.Get("haley_exhibit")!;
		LifeBook book = new LifeBook();
		LifeGoal g = new LifeGoal { Id = haley.Id, Npc = haley.Npc, Stage = haley.Steps.Count - 1 };
		book.Goals.Add(g);

		Assert.Empty(LifeRules.ActiveBenefits(book, catalog));
		Assert.True(LifeRules.Advance(g, haley, 40));
		Assert.Equal("done", g.Outcome);
		Assert.True(g.BenefitActive);

		var benefits = LifeRules.ActiveBenefits(book, catalog);
		Assert.Single(benefits);
		Assert.Equal(haley.Benefit!.Id, benefits[0].Benefit.Id);
	}

	[Fact]
	public void Schema1SavesDeserializeWithSafeModule11Defaults()
	{
		const string legacyJson = """
		{
		  "lastTick": 14,
		  "goals": [
		    { "id": "haley_exhibit", "npc": "Haley", "stage": 2, "startedDay": 7, "lastStepDay": 14, "outcome": "" }
		  ],
		  "couples": [
		    { "a": "Sam", "b": "Leah", "phase": "married", "since": 7, "weddingDay": 28, "weddingShown": true }
		  ]
		}
		""";

		LifeBook? loaded = System.Text.Json.JsonSerializer.Deserialize<LifeBook>(legacyJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
		Assert.NotNull(loaded);
		LifeGoal g = Assert.Single(loaded!.Goals);
		Assert.False(g.SetbackActive);
		Assert.Equal(SetbackOutcomes.None, g.SetbackOutcome);
		Assert.False(g.BenefitActive);

		Couple c = Assert.Single(loaded.Couples);
		Assert.Equal("", c.SharedHome);
		Assert.Equal(-1, c.MovedInDay);
		Assert.False(c.MarriageColdWar);
		Assert.Equal(70, c.HarmonyScore);
		Assert.Equal(-1, c.LastVisitDay);
	}

	[Fact]
	public void CohabitationChoosesSafeIndoorSharedHomeAndTracksMarriageEcology()
	{
		SharedHomePlan p1 = LifeCohabitationRules.ChooseSharedHome("Shane", "Leah");
		SharedHomePlan p2 = LifeCohabitationRules.ChooseSharedHome("Leah", "Shane");
		Assert.Equal(p1, p2);
		Assert.Equal("LeahHouse", p1.SharedHome);
		Assert.Equal("Shane", p1.MoverNpc);
		Assert.True(p1.HomeX > 0 && p1.HomeY > 0);

		SharedHomePlan sebHaley = LifeCohabitationRules.ChooseSharedHome("Sebastian", "Haley");
		Assert.Equal("HaleyHouse", sebHaley.SharedHome);
		Assert.Equal("Sebastian", sebHaley.MoverNpc);

		Couple dating = new Couple { A = "Sam", B = "Penny", Phase = CouplePhases.Dating, Since = 7 };
		Assert.False(LifeCohabitationRules.EnsureCohabitation(dating, 14));
		Assert.Equal("", dating.SharedHome);

		Couple married = new Couple { A = "Sam", B = "Elliott", Phase = CouplePhases.Married, Since = 7 };
		Assert.True(LifeCohabitationRules.EnsureCohabitation(married, 35));
		Assert.Equal("ElliottHouse", married.SharedHome);
		Assert.Equal("Sam", married.MoverNpc);
		Assert.Equal(35, married.MovedInDay);
		Assert.False(LifeCohabitationRules.EnsureCohabitation(married, 42));

		int initialHarmony = married.HarmonyScore;
		Assert.Equal(70, initialHarmony);

		// High strain triggers cold war
		Assert.True(LifeCohabitationRules.TickMarriageEcology(married, strain: 0.85f, today: 40, roll: 0.10));
		Assert.True(married.MarriageColdWar);
		Assert.Equal(1, married.ColdWarDays);
		Assert.True(married.HarmonyScore < initialHarmony);

		// Continuing tension increments cold war days
		LifeCohabitationRules.TickMarriageEcology(married, strain: 0.70f, today: 41, roll: 0.80);
		Assert.True(married.MarriageColdWar);
		Assert.Equal(2, married.ColdWarDays);
		Assert.InRange(married.HarmonyScore, 0, 100);

		// Reconciliation clears cold war and restores harmony
		Assert.True(LifeCohabitationRules.ReconcileMarriage(married));
		Assert.False(married.MarriageColdWar);
		Assert.Equal(0, married.ColdWarDays);
		Assert.InRange(married.HarmonyScore, 55, 100);
	}

	[Fact]
	public void Schema1CompletedGoalsBackfillBenefitActiveViaHelperAndActiveBenefits()
	{
		const string v1CompletedJson = """
		{
		  "lastTick": 42,
		  "goals": [
		    { "id": "haley_exhibit", "npc": "Haley", "stage": 4, "startedDay": 7, "lastStepDay": 35, "outcome": "done", "endedDay": 35 }
		  ]
		}
		""";

		LifeCatalog catalog = LoadBundledCatalog();
		LifeBook bookForHelper = System.Text.Json.JsonSerializer.Deserialize<LifeBook>(v1CompletedJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		Assert.False(bookForHelper.Goals[0].BenefitActive);
		Assert.True(LifeRules.BackfillLoadedBook(bookForHelper));
		Assert.True(bookForHelper.Goals[0].BenefitActive);
		Assert.False(LifeRules.BackfillLoadedBook(bookForHelper));

		LifeBook bookForQuery = System.Text.Json.JsonSerializer.Deserialize<LifeBook>(v1CompletedJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		Assert.False(bookForQuery.Goals[0].BenefitActive);
		var active = LifeRules.ActiveBenefits(bookForQuery, catalog);
		Assert.Single(active);
		Assert.True(bookForQuery.Goals[0].BenefitActive);
		Assert.Equal("haley_exhibit", active[0].Def.Id);
	}

	[Fact]
	public void ExplicitNullJsonPropertiesDeserializeSafely()
	{
		const string nullBookJson = """
		{
		  "goals": [
		    { "id": null, "npc": null, "outcome": null, "helpRequest": null, "notes": null, "scene": null, "setbackTitle": null, "setbackOutcome": null }
		  ],
		  "couples": null,
		  "jobs": null
		}
		""";

		LifeBook book = System.Text.Json.JsonSerializer.Deserialize<LifeBook>(nullBookJson, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
		Assert.NotNull(book.Couples);
		Assert.NotNull(book.Jobs);
		LifeGoal g = Assert.Single(book.Goals);
		Assert.Equal("", g.Id);
		Assert.Equal("", g.Npc);
		Assert.Equal("", g.Outcome);
		Assert.Equal("", g.HelpRequest);
		Assert.True(g.Active);

		LifeGoalDef def = MakeDef("Haley", steps: 3, helpStep: 1);
		g.Stage = 1;
		Assert.True(LifeRules.WantsHelp(g, def));

		const string nullCatalogJson = """
		{
		  "goals": [
		    null,
		    { "id": null, "npc": null, "goal": null, "steps": null, "ending": null }
		  ]
		}
		""";
		LifeCatalog parsed = LifeCatalog.Parse(nullCatalogJson);
		Assert.Single(parsed.Goals);
		Assert.NotEmpty(parsed.Problems);

		LifeCatalog emptyCatalog = LifeCatalog.Parse("""{ "goals": null }""");
		Assert.Empty(emptyCatalog.Goals);
	}

	[Fact]
	public void AdvanceGuardsEmptyStepsAndSetbackBoundsHold()
	{
		LifeGoalDef emptySteps = new LifeGoalDef { Id = "empty", Npc = "Haley", Steps = new List<string>() };
		LifeGoal emptyGoal = new LifeGoal { Id = "empty", Npc = "Haley", Stage = 0 };
		Assert.False(LifeRules.Advance(emptyGoal, emptySteps, 10));
		Assert.True(emptyGoal.Active);

		LifeGoalDef def = MakeDef(steps: 4, helpStep: 2);

		// Stage == 0, !Active, Stage >= Steps.Count, and already SetbackActive must all return false
		LifeGoal stageZero = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 0 };
		Assert.False(LifeRules.TryTriggerSetback(stageZero, def, 10, 0.0));

		LifeGoal completed = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 4, Outcome = "done" };
		Assert.False(LifeRules.TryTriggerSetback(completed, def, 10, 0.0));

		LifeGoal atEnd = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 4, Outcome = "" };
		Assert.False(LifeRules.TryTriggerSetback(atEnd, def, 10, 0.0));

		// Rescue guards !SetbackActive and handles byPlayer: false
		LifeGoal notInSetback = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 2, SetbackActive = false };
		Assert.False(LifeRules.ResolveSetbackRescue(notInSetback, def, 12, byPlayer: true));

		LifeGoal selfRescued = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 2, LastStepDay = 5 };
		Assert.True(LifeRules.TryTriggerSetback(selfRescued, def, 10, 0.10));
		Assert.True(LifeRules.ResolveSetbackRescue(selfRescued, def, 14, byPlayer: false));
		Assert.False(selfRescued.SetbackActive);
		Assert.Equal(SetbackOutcomes.Rescued, selfRescued.SetbackOutcome);
		Assert.False(selfRescued.RescuedByPlayer);
		Assert.Equal(0, selfRescued.Helped);
		Assert.Equal(14, selfRescued.LastStepDay);

		// Timeout boundary at roll == 0.35 -> Delayed (not Regret)
		LifeGoal boundary = new LifeGoal { Id = def.Id, Npc = def.Npc, Stage = 2, LastStepDay = 5 };
		Assert.True(LifeRules.TryTriggerSetback(boundary, def, 10, 0.10));
		Assert.Equal(SetbackOutcomes.Delayed, LifeRules.ResolveSetbackTimeout(boundary, def, 10 + LifeRules.SetbackDelayDays, 0.35));
		Assert.True(boundary.Active);
		Assert.Equal(SetbackOutcomes.Delayed, boundary.SetbackOutcome);
	}

	[Fact]
	public void MarriageEcologyHandlesNaNStrainAndAutoReconciles()
	{
		Couple married = new Couple
		{
			A = "Leah",
			B = "Elliott",
			Phase = CouplePhases.Married,
			Since = 10,
			HarmonyScore = 70
		};

		// NaN / Infinity strain should be sanitized to 0f and not trigger cold war
		Assert.False(LifeCohabitationRules.TickMarriageEcology(married, float.NaN, today: 20, roll: 0.0));
		Assert.False(married.MarriageColdWar);
		Assert.Equal(0, married.ColdWarDays);
		Assert.InRange(married.HarmonyScore, 70, 100);

		Assert.False(LifeCohabitationRules.TickMarriageEcology(married, float.PositiveInfinity, today: 21, roll: 0.0));
		Assert.False(married.MarriageColdWar);

		// Auto-reconcile during cold war when strain < 0.20, HarmonyScore >= 70, and roll < 0.40
		married.MarriageColdWar = true;
		married.ColdWarDays = 3;
		married.HarmonyScore = 70;
		Assert.True(LifeCohabitationRules.TickMarriageEcology(married, strain: 0.10f, today: 25, roll: 0.30));
		Assert.False(married.MarriageColdWar);
		Assert.Equal(0, married.ColdWarDays);
		Assert.InRange(married.HarmonyScore, 72, 100);
	}
}
