using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Life;
using AISV.Core.Social.Conflicts;
using AISV.Core.Social.Web;
using Xunit;

namespace AISV.Core.Tests;

public class Module11ConflictTests
{
	[Theory]
	[InlineData(0.25f, 0.10f, false, "tense", ConflictStages.ColdWar)]
	[InlineData(0.35f, 0.30f, true, "acquaintance", ConflictStages.ColdWar)]
	[InlineData(0.45f, 0.10f, false, "tense", ConflictStages.Quarrel)]
	[InlineData(0.20f, 0.35f, true, "friendly", ConflictStages.Quarrel)]
	[InlineData(0.72f, 0.10f, false, "tense", ConflictStages.Brawl)]
	[InlineData(0.40f, 0.60f, false, "rivalry", ConflictStages.Brawl)]
	[InlineData(0.40f, 0.55f, false, "Sworn", ConflictStages.Brawl)]
	public void ComputeEscalationStageClassifiesThresholds(float friction, float strain, bool fromMarriage, string standing, string expected)
	{
		string stage = NpcConflictRules.ComputeEscalationStage(friction, strain, fromMarriage, standing);
		Assert.Equal(expected, stage);
	}

	[Fact]
	public void ApplyInterventionMediateResolvesAndClearsColdWar()
	{
		NpcConflictRecord rec = new NpcConflictRecord
		{
			Id = "c1",
			NpcA = "Shane",
			NpcB = "Pierre",
			Stage = ConflictStages.Quarrel,
			Intensity = 0.6f,
			StartedDay = 12,
			FromMarriage = false
		};

		InterventionDelta delta = NpcConflictRules.ApplyIntervention(rec, InterventionKinds.Mediate, 15);

		Assert.True(delta.AffinityA > 0f);
		Assert.True(delta.AffinityB > 0f);
		Assert.Equal(-0.28f, delta.FrictionDelta);
		Assert.Equal(-0.25f, delta.StrainDelta);
		Assert.True(delta.ClearsColdWar);
		Assert.Equal(ConflictStages.Resolved, rec.Stage);
		Assert.Equal(InterventionKinds.Mediate, rec.IntervenedKind);
		Assert.Equal(15, rec.ResolvedDay);
		Assert.False(string.IsNullOrWhiteSpace(delta.Summary));
		Assert.False(string.IsNullOrWhiteSpace(delta.Headline));
		Assert.Equal(delta.Summary, rec.InterventionOutcome);
	}

	[Fact]
	public void ApplyInterventionSideAAndSideBAdjustAsymmetricAffinities()
	{
		NpcConflictRecord recA = new NpcConflictRecord
		{
			Id = "c2",
			NpcA = "Haley",
			NpcB = "Emily",
			Stage = ConflictStages.Quarrel,
			Intensity = 0.5f,
			StartedDay = 20
		};
		InterventionDelta sideA = NpcConflictRules.ApplyIntervention(recA, InterventionKinds.SideA, 20);
		Assert.True(sideA.AffinityA > 0f);
		Assert.True(sideA.AffinityB < 0f);
		Assert.Equal(0.10f, sideA.FrictionDelta);
		Assert.False(sideA.ClearsColdWar);
		Assert.Equal(ConflictStages.Quarrel, recA.Stage);
		Assert.Equal(InterventionKinds.SideA, recA.IntervenedKind);

		NpcConflictRecord recB = new NpcConflictRecord
		{
			Id = "c3",
			NpcA = "Haley",
			NpcB = "Emily",
			Stage = ConflictStages.Brawl,
			Intensity = 0.8f,
			StartedDay = 21
		};
		InterventionDelta sideB = NpcConflictRules.ApplyIntervention(recB, InterventionKinds.SideB, 21);
		Assert.True(sideB.AffinityA < 0f);
		Assert.True(sideB.AffinityB > 0f);
		Assert.Equal(0.10f, sideB.FrictionDelta);
		Assert.False(sideB.ClearsColdWar);
		Assert.Equal(ConflictStages.Brawl, recB.Stage);
		Assert.Equal(InterventionKinds.SideB, recB.IntervenedKind);
	}

	[Fact]
	public void ApplyInterventionWatchRaisesFrictionAndAnnoysBoth()
	{
		NpcConflictRecord rec = new NpcConflictRecord
		{
			Id = "c4",
			NpcA = "Alex",
			NpcB = "Sebastian",
			Stage = ConflictStages.ColdWar,
			Intensity = 0.4f,
			StartedDay = 25
		};

		InterventionDelta watch = NpcConflictRules.ApplyIntervention(rec, InterventionKinds.Watch, 25);

		Assert.Equal(-5f, watch.AffinityA);
		Assert.Equal(-5f, watch.AffinityB);
		Assert.Equal(0.08f, watch.FrictionDelta);
		Assert.False(watch.ClearsColdWar);
		Assert.Equal(InterventionKinds.Watch, rec.IntervenedKind);
		Assert.Equal(ConflictStages.ColdWar, rec.Stage);
		Assert.False(string.IsNullOrWhiteSpace(watch.Summary));
		Assert.False(string.IsNullOrWhiteSpace(watch.Headline));
	}

	[Fact]
	public void AppendHistoryMovesFromActiveAndCapsAtSixty()
	{
		TownConflictBook book = new TownConflictBook();
		for (int i = 1; i <= 65; i++)
		{
			NpcConflictRecord rec = new NpcConflictRecord
			{
				Id = $"c_{i}",
				NpcA = "Sam",
				NpcB = "Shane",
				StartedDay = i
			};
			book.Active.Add(rec);
			NpcConflictRules.AppendHistory(book, rec);
		}

		Assert.Empty(book.Active);
		Assert.Equal(60, book.History.Count);
		Assert.Equal("c_6", book.History[0].Id);
		Assert.Equal("c_65", book.History[^1].Id);
	}

	[Fact]
	public void VillageMapAssignsLinkStylesAndConflictOverrides()
	{
		static bool SamePair(string x, string y, string p1, string p2) =>
			(x == p1 && y == p2) || (x == p2 && y == p1);

		MapPolicy policy = new MapPolicy(
			IsCouple: (a, b) => SamePair(a, b, "Pierre", "Caroline") || SamePair(a, b, "Sam", "Penny") || SamePair(a, b, "Robin", "Demetrius"),
			RomanceAllowed: (_, _) => true,
			AdultDrama: false)
		{
			IsMarriedPair = (a, b) => SamePair(a, b, "Pierre", "Caroline") || SamePair(a, b, "Robin", "Demetrius"),
			IsColdWarPair = (a, b) => SamePair(a, b, "Robin", "Demetrius"),
			HasActiveConflict = (a, b) => SamePair(a, b, "Gus", "Pam"),
			PairMilestoneCount = (a, b) => SamePair(a, b, "Pierre", "Caroline") ? 3 : 0
		};

		NpcSocialEdge[] edges =
		{
			new NpcSocialEdge { First = "Pierre", Second = "Caroline", Liking = 0.8f, Trust = 0.8f, Friction = 0.05f, Closeness = 0.9f, Encounters = 12 },
			new NpcSocialEdge { First = "Robin", Second = "Demetrius", Liking = 0.6f, Trust = 0.6f, Friction = 0.10f, Closeness = 0.8f, Encounters = 10 },
			new NpcSocialEdge { First = "Sam", Second = "Penny", Liking = 0.7f, Trust = 0.5f, Friction = 0.05f, Closeness = 0.6f, Encounters = 8 },
			new NpcSocialEdge { First = "Abigail", Second = "Sebastian", Liking = 0.5f, Trust = 0.4f, Friction = 0.05f, Closeness = 0.5f, Encounters = 6, Tags = new List<string> { "secret_crush" } },
			new NpcSocialEdge { First = "Lewis", Second = "Marnie", Liking = 0.6f, Trust = 0.6f, Friction = 0.05f, Closeness = 0.6f, Encounters = 7 },
			new NpcSocialEdge { First = "Clint", Second = "Shane", Liking = 0.1f, Trust = 0.1f, Friction = 0.85f, Closeness = 0.5f, Encounters = 6 },
			new NpcSocialEdge { First = "Gus", Second = "Pam", Liking = 0.5f, Trust = 0.4f, Friction = 0.2f, Closeness = 0.4f, Encounters = 4 }
		};

		MapModel model = VillageMap.Build(edges, 50, policy);

		Tie pierreCaroline = model.Ties.Single(t => t.Involves("Pierre") && t.Involves("Caroline"));
		Assert.Equal(LinkStyle.MarriedGold, pierreCaroline.Style);
		Assert.Equal(3, pierreCaroline.MilestoneCount);
		Assert.False(pierreCaroline.HasActiveConflict);

		Tie robinDemetrius = model.Ties.Single(t => t.Involves("Robin") && t.Involves("Demetrius"));
		Assert.Equal(LinkStyle.ConflictRed, robinDemetrius.Style);

		Tie samPenny = model.Ties.Single(t => t.Involves("Sam") && t.Involves("Penny"));
		Assert.Equal(LinkStyle.RomancePink, samPenny.Style);

		Tie abiSeb = model.Ties.Single(t => t.Involves("Abigail") && t.Involves("Sebastian"));
		Assert.Equal(LinkStyle.RomancePink, abiSeb.Style);

		Tie lewisMarnie = model.Ties.Single(t => t.Involves("Lewis") && t.Involves("Marnie"));
		Assert.Equal(LinkStyle.Normal, lewisMarnie.Style);

		Tie clintShane = model.Ties.Single(t => t.Involves("Clint") && t.Involves("Shane"));
		Assert.Equal(LinkStyle.ConflictRed, clintShane.Style);

		Tie gusPam = model.Ties.Single(t => t.Involves("Gus") && t.Involves("Pam"));
		Assert.Equal(LinkStyle.ConflictRed, gusPam.Style);
		Assert.True(gusPam.HasActiveConflict);
	}

	[Fact]
	public void BuildChronicleSortsNewestFirstAndFiltersByKindAndNpc()
	{
		Dictionary<string, LifeGoalDef> defs = new Dictionary<string, LifeGoalDef>
		{
			["haley_photo"] = new LifeGoalDef
			{
				Id = "haley_photo",
				Npc = "Haley",
				Goal = "办一次摄影展",
				Steps = new List<string> { "挑胶卷", "布展" }
			},
			["sam_band"] = new LifeGoalDef
			{
				Id = "sam_band",
				Npc = "Sam",
				Goal = "镇广场演出",
				Steps = new List<string> { "排练", "调试音箱" }
			}
		};

		List<LifeGoal> goals = new List<LifeGoal>
		{
			new LifeGoal { Id = "haley_photo", Npc = "Haley", Stage = 2, StartedDay = 5, LastStepDay = 15, Outcome = "done", EndedDay = 30, Notes = new List<string> { "照片在广场大受欢迎" } },
			new LifeGoal { Id = "sam_band", Npc = "Sam", Stage = 1, StartedDay = 10, LastStepDay = 20, Outcome = "", Notes = new List<string> { "音箱坏了遇到挫折，请农夫来救场" } }
		};

		List<Couple> couples = new List<Couple>
		{
			new Couple { A = "Sam", B = "Penny", Phase = CouplePhases.Married, Since = 12, WeddingDay = 40 },
			new Couple { A = "Alex", B = "Emily", Phase = CouplePhases.Dating, Since = 18 }
		};

		TownConflictBook conflicts = new TownConflictBook
		{
			Active = new List<NpcConflictRecord>
			{
				new NpcConflictRecord { Id = "conf_1", NpcA = "Shane", NpcB = "Pierre", Stage = ConflictStages.Brawl, Reason = "货架价签争议", StartedDay = 45 }
			},
			History = new List<NpcConflictRecord>
			{
				new NpcConflictRecord { Id = "conf_0", NpcA = "Sam", NpcB = "Sebastian", Stage = ConflictStages.Resolved, Reason = "排练迟到", InterventionOutcome = "经劝解和好", IntervenedKind = InterventionKinds.Mediate, StartedDay = 8, ResolvedDay = 9 }
			}
		};

		List<LifeChronicleItem> all = NpcConflictRules.BuildChronicle(goals, defs, couples, conflicts);
		Assert.Equal(6, all.Count);
		Assert.Equal(new[] { 45, 40, 30, 20, 18, 9 }, all.Select(i => i.Day).ToArray());

		List<LifeChronicleItem> wishes = NpcConflictRules.BuildChronicle(goals, defs, couples, conflicts, filterKind: "wish");
		Assert.Equal(2, wishes.Count);
		Assert.All(wishes, w => Assert.Equal("wish", w.Kind));

		List<LifeChronicleItem> samItems = NpcConflictRules.BuildChronicle(goals, defs, couples, conflicts, filterNpc: "Sam");
		Assert.Equal(3, samItems.Count);
		Assert.Equal(new[] { 40, 20, 9 }, samItems.Select(i => i.Day).ToArray());
	}

	[Fact]
	public void ModConfigAndConflictBookHaveExpectedDefaults()
	{
		ModConfig cfg = new ModConfig();
		Assert.True(cfg.LifeSetbacksOn);
		Assert.True(cfg.LifeCohabitationOn);
		Assert.True(cfg.LifeLandmarksOn);
		Assert.True(cfg.NpcConflictsOn);

		Assert.Equal("town/conflicts.json", TownConflictBook.Path);
		TownConflictBook book = TownConflictBook.Doc.CreateDefault();
		Assert.Empty(book.Active);
		Assert.Empty(book.History);
		Assert.Equal(-1, book.LastSpawnDay);
		Assert.Equal(1, book.NextSeq);
	}

	[Fact]
	public void BuildChronicleProjectsRuntimeSetbacksDroppedEngagedAndDedupesConflicts()
	{
		Dictionary<string, LifeGoalDef> defs = new Dictionary<string, LifeGoalDef>
		{
			["haley_exhibit"] = new LifeGoalDef
			{
				Id = "haley_exhibit",
				Npc = "Haley",
				Goal = "办一次摄影展",
				Steps = new List<string> { "选片", "暗房冲洗", "布展" }
			},
			["clint_forge"] = new LifeGoalDef
			{
				Id = "clint_forge",
				Npc = "Clint",
				Goal = "打造大师长剑",
				Steps = new List<string> { "选矿", "淬火" }
			}
		};

		List<LifeGoal> goals = new List<LifeGoal>
		{
			new LifeGoal
			{
				Id = "haley_exhibit",
				Npc = "Haley",
				Stage = 1,
				StartedDay = 5,
				LastStepDay = 12,
				SetbackActive = true,
				SetbackDay = 25,
				SetbackTitle = "胶卷受潮",
				SetbackPrompt = "需要重新冲洗底片",
				Notes = new List<string> { "Haley的「办一次摄影展」遇到波折：胶卷受潮。" }
			},
			new LifeGoal
			{
				Id = "clint_forge",
				Npc = "Clint",
				Stage = 1,
				StartedDay = 3,
				LastStepDay = 10,
				Outcome = "dropped",
				EndedDay = 24
			}
		};

		List<Couple> couples = new List<Couple>
		{
			new Couple { A = "Emily", B = "Shane", Phase = CouplePhases.Engaged, Since = 7, WeddingDay = 35 },
			new Couple { A = "Leah", B = "Elliott", Phase = CouplePhases.Engaged, Since = 4, WeddingDay = -1 }
		};

		TownConflictBook conflicts = new TownConflictBook
		{
			Active = new List<NpcConflictRecord>
			{
				new NpcConflictRecord { Id = "dup_1", NpcA = "Alex", NpcB = "Sam", Stage = ConflictStages.Quarrel, StartedDay = 19 },
				new NpcConflictRecord { Id = "bad_1", NpcA = " ", NpcB = "Pierre", Stage = ConflictStages.ColdWar, StartedDay = 22 },
				new NpcConflictRecord { Id = "bad_2", NpcA = "Pierre", NpcB = null!, Stage = ConflictStages.ColdWar, StartedDay = 23 }
			},
			History = new List<NpcConflictRecord>
			{
				new NpcConflictRecord { Id = "dup_1", NpcA = "Alex", NpcB = "Sam", Stage = ConflictStages.Resolved, StartedDay = 19, ResolvedDay = 20 }
			}
		};

		List<LifeChronicleItem> items = NpcConflictRules.BuildChronicle(goals, defs, couples, conflicts);

		LifeChronicleItem haley = Assert.Single(items, i => i.RefId == "haley_exhibit");
		Assert.Equal(25, haley.Day);
		Assert.Contains("波折", haley.Title);
		Assert.Contains("胶卷受潮", haley.Title);
		Assert.DoesNotContain("推进了心愿", haley.Title);
		Assert.True(haley.Highlight);

		LifeChronicleItem clint = Assert.Single(items, i => i.RefId == "clint_forge");
		Assert.Equal(24, clint.Day);
		Assert.Contains("搁置了心愿", clint.Title);

		LifeChronicleItem emilyShane = Assert.Single(items, i => i.RefId == "Emily|Shane");
		Assert.Equal(28, emilyShane.Day);

		LifeChronicleItem leahElliott = Assert.Single(items, i => i.RefId == "Leah|Elliott");
		Assert.Equal(4, leahElliott.Day);

		LifeChronicleItem dedupedConflict = Assert.Single(items, i => i.Kind == "conflict");
		Assert.Equal("dup_1", dedupedConflict.RefId);
	}

	[Fact]
	public void ApplyInterventionNormalizesUnknownAndNullKindToWatch()
	{
		NpcConflictRecord recNull = new NpcConflictRecord { Id = "c_null", NpcA = "Sam", NpcB = "Shane", Stage = ConflictStages.ColdWar, Intensity = 0.3f };
		InterventionDelta deltaNull = NpcConflictRules.ApplyIntervention(recNull, null, 12);
		Assert.Equal(InterventionKinds.Watch, recNull.IntervenedKind);
		Assert.Equal(-5f, deltaNull.AffinityA);
		Assert.Equal(-5f, deltaNull.AffinityB);

		NpcConflictRecord recUnknown = new NpcConflictRecord { Id = "c_unk", NpcA = "Sam", NpcB = "Shane", Stage = ConflictStages.Quarrel, Intensity = 0.5f };
		InterventionDelta deltaUnknown = NpcConflictRules.ApplyIntervention(recUnknown, "bribe", 13);
		Assert.Equal(InterventionKinds.Watch, recUnknown.IntervenedKind);
		Assert.Equal(0.08f, deltaUnknown.FrictionDelta);
		Assert.False(deltaUnknown.ClearsColdWar);
	}
}
