using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.News;
using AISV.Core.Social.Drama;
using AISV.Core.Social.Gossip;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class GossipInterventionTests
{
	[Fact]
	public void ClarifyChanceRespectsBoundsAndMonotonicity()
	{
		Assert.Equal(0.30f, GossipIntervention.ClarifyChance(hearts: -10, nearby: false, warp: 5f), 4);
		Assert.Equal(0.95f, GossipIntervention.ClarifyChance(hearts: 14, nearby: true, warp: 0f), 4);

		float baseChance = GossipIntervention.ClarifyChance(hearts: 3, nearby: false, warp: 0.4f);
		Assert.True(GossipIntervention.ClarifyChance(hearts: 6, nearby: false, warp: 0.4f) > baseChance);
		Assert.True(GossipIntervention.ClarifyChance(hearts: 3, nearby: true, warp: 0.4f) > baseChance);
		Assert.True(GossipIntervention.ClarifyChance(hearts: 3, nearby: false, warp: 0.9f) < baseChance);
	}

	[Fact]
	public void BackfireChanceRespectsBoundsAndMonotonicity()
	{
		Assert.Equal(0.12f, GossipIntervention.BackfireChance(fastSpreaderAware: false, recentCounters: 0, carrierHearts: 14), 4);
		Assert.Equal(0.65f, GossipIntervention.BackfireChance(fastSpreaderAware: true, recentCounters: 5, carrierHearts: 0), 4);

		float baseRisk = GossipIntervention.BackfireChance(fastSpreaderAware: false, recentCounters: 1, carrierHearts: 4);
		Assert.True(GossipIntervention.BackfireChance(fastSpreaderAware: true, recentCounters: 1, carrierHearts: 4) > baseRisk);
		Assert.True(GossipIntervention.BackfireChance(fastSpreaderAware: false, recentCounters: 2, carrierHearts: 4) > baseRisk);
		Assert.True(GossipIntervention.BackfireChance(fastSpreaderAware: false, recentCounters: 1, carrierHearts: 8) < baseRisk);
	}

	[Fact]
	public void ResolveClarifyIsDeterministicAndBenefitsFromNearbyBonus()
	{
		float r1 = GossipIntervention.Roll("k1", 12, 999UL);
		float r2 = GossipIntervention.Roll("k1", 12, 999UL);
		Assert.Equal(r1, r2);
		Assert.InRange(r1, 0f, 0.9999999f);

		GossipInterventionOutcome a = GossipIntervention.ResolveClarify("k1", 4, nearby: true, warp: 0.2f, day: 12, gameId: 999UL, npcDisplay: "山姆");
		GossipInterventionOutcome b = GossipIntervention.ResolveClarify("k1", 4, nearby: true, warp: 0.2f, day: 12, gameId: 999UL, npcDisplay: "山姆");
		Assert.Equal(a, b);

		// 找一个刚好落在 (不加在场概率, 加在场概率) 之间的确定性种子，验证在场加成能把失败变成成功。
		float withoutNearby = GossipIntervention.ClarifyChance(hearts: 2, nearby: false, warp: 0.5f);
		float withNearby = GossipIntervention.ClarifyChance(hearts: 2, nearby: true, warp: 0.5f);
		int? bridgeDay = null;
		for (int d = 1; d < 200; d++)
		{
			float roll = GossipIntervention.Roll("clarify:k-bridge:山姆", d, 42UL);
			if (roll >= withoutNearby && roll < withNearby)
			{
				bridgeDay = d;
				break;
			}
		}
		Assert.NotNull(bridgeDay);
		GossipInterventionOutcome farOutcome = GossipIntervention.ResolveClarify("k-bridge", 2, nearby: false, warp: 0.5f, day: bridgeDay!.Value, gameId: 42UL, npcDisplay: "山姆");
		GossipInterventionOutcome nearOutcome = GossipIntervention.ResolveClarify("k-bridge", 2, nearby: true, warp: 0.5f, day: bridgeDay.Value, gameId: 42UL, npcDisplay: "山姆");
		Assert.False(farOutcome.Ok);
		Assert.True(nearOutcome.Ok);
		Assert.Equal("clarified", nearOutcome.Code);
		Assert.Equal(0, nearOutcome.GoldDelta);
	}

	[Fact]
	public void ResolvePressStatementChecksGoldAndDuplicates()
	{
		GossipInterventionOutcome dup = GossipIntervention.ResolvePressStatement("k1", playerGold: 2000, alreadyStatement: true);
		Assert.False(dup.Ok);
		Assert.Equal("already_statement", dup.Code);
		Assert.Equal(0, dup.GoldDelta);

		GossipInterventionOutcome poor = GossipIntervention.ResolvePressStatement("k1", playerGold: GossipIntervention.StatementCost - 1, alreadyStatement: false);
		Assert.False(poor.Ok);
		Assert.Equal("not_enough_gold", poor.Code);
		Assert.Equal(0, poor.GoldDelta);

		GossipInterventionOutcome ok = GossipIntervention.ResolvePressStatement("k1", playerGold: GossipIntervention.StatementCost, alreadyStatement: false);
		Assert.True(ok.Ok);
		Assert.False(ok.Backfired);
		Assert.Equal("statement", ok.Code);
		Assert.Equal(-GossipIntervention.StatementCost, ok.GoldDelta);
	}

	[Fact]
	public void ResolveCounterRumorEnforcesDailyCapAndHandlesSuccessVsBackfire()
	{
		GossipInterventionOutcome capped = GossipIntervention.ResolveCounterRumor(
			"k1", CounterRumorAngle.PromoteMart, fastSpreaderAware: false, recentCounters: 0, carrierHearts: 6,
			countersToday: GossipIntervention.MaxCounterPerDay, day: 10, gameId: 123UL, targetDisplay: "皮埃尔");
		Assert.False(capped.Ok);
		Assert.False(capped.Backfired);
		Assert.Equal("daily_cap", capped.Code);

		float risk = GossipIntervention.BackfireChance(fastSpreaderAware: true, recentCounters: 2, carrierHearts: 0);
		int? successDay = null;
		int? backfireDay = null;
		for (int d = 1; d < 300 && (successDay == null || backfireDay == null); d++)
		{
			float roll = GossipIntervention.Roll($"counter:k-counter:{CounterRumorAngle.PromoteMart}:皮埃尔", d, 777UL);
			if (roll < risk && backfireDay == null)
			{
				backfireDay = d;
			}
			else if (roll >= risk && successDay == null)
			{
				successDay = d;
			}
		}
		Assert.NotNull(successDay);
		Assert.NotNull(backfireDay);

		GossipInterventionOutcome win = GossipIntervention.ResolveCounterRumor(
			"k-counter", CounterRumorAngle.PromoteMart, fastSpreaderAware: true, recentCounters: 2, carrierHearts: 0,
			countersToday: 0, day: successDay!.Value, gameId: 777UL, targetDisplay: "皮埃尔");
		Assert.True(win.Ok);
		Assert.False(win.Backfired);
		Assert.Equal("countered", win.Code);
		Assert.Equal(2f, win.MartBoostDelta);
		Assert.Equal(0, win.FriendshipDelta);

		GossipInterventionOutcome fail = GossipIntervention.ResolveCounterRumor(
			"k-counter", CounterRumorAngle.PromoteMart, fastSpreaderAware: true, recentCounters: 2, carrierHearts: 0,
			countersToday: 0, day: backfireDay!.Value, gameId: 777UL, targetDisplay: "皮埃尔");
		Assert.False(fail.Ok);
		Assert.True(fail.Backfired);
		Assert.Equal("backfired", fail.Code);
		Assert.Equal(-30, fail.FriendshipDelta);
		Assert.Equal(0f, fail.MartBoostDelta);
	}

	[Fact]
	public void SocialDramaCoolRumorAndApplyCounterBackfireUpdateStateSafely()
	{
		ModConfig c = new ModConfig { DramaHeat = "Dramatic" }.Normalize();
		DocumentStore store = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		SocialDrama drama = new SocialDrama(() => store, () => c, _ => true, _ => true, n => n, NullLog.Instance);

		drama.ApplyGossip(new GossipEntry
		{
			Day = 5,
			Season = "spring",
			Year = 1,
			Fact = "听说 Abigail 撒谎了",
			Rumor = "听说 Abigail 撒谎了",
			StartedBy = "Haley",
			KnownTo = new List<string> { "Gus", "Sam" },
			BornOn = 5
		});

		Rumor rumor = Assert.Single(drama.Data.Rumors);
		float heatBefore = rumor.Heat;
		float warpBefore = rumor.Warp;
		float beliefBefore = rumor.Believability;
		Opinion gusBefore = drama.Data.Opinions.Single(o => o.Who == "Gus" && o.About == "Abigail");
		float annoyanceBefore = gusBefore.Annoyance;

		int cooled = drama.CoolRumor(rumor.Id, heatMult: 0.4f, warpMult: 0.5f, believabilityMult: 0.6f, opinionRecovery: 5);
		Assert.Equal(1, cooled);
		Assert.Equal(heatBefore * 0.4f, rumor.Heat, 4);
		Assert.Equal(warpBefore * 0.5f, rumor.Warp, 4);
		Assert.Equal(beliefBefore * 0.6f, rumor.Believability, 4);
		Assert.True(gusBefore.Annoyance < annoyanceBefore);

		drama.ApplyCounterBackfire("Pierre", "听说有人在传价签的事", today: 12);
		Opinion pierreAboutFarmer = drama.Data.Opinions.Single(o => o.Who == "Pierre" && o.About == RumorRules.Farmer);
		Assert.True(pierreAboutFarmer.Annoyance > 0f);
		Assert.True(pierreAboutFarmer.Doubt > 0f);
		Assert.Contains("counter_backfire", pierreAboutFarmer.Labels);
		Assert.Contains(drama.Data.Beats, b => b.Kind == "counter_backfire" && b.Doer == "Pierre");
	}

	[Fact]
	public void WeeklyNewsDeskInterviewWindowsAndConsumeForIssueWork()
	{
		Assert.Equal(new[] { 6, 13, 20, 27 }, Enumerable.Range(1, 28).Where(WeeklyNewsDesk.IsInterviewDay));
		Assert.False(WeeklyNewsDesk.IsInterviewHours(950));
		Assert.True(WeeklyNewsDesk.IsInterviewHours(1000));
		Assert.True(WeeklyNewsDesk.IsInterviewHours(1430));
		Assert.True(WeeklyNewsDesk.IsInterviewHours(1700));
		Assert.False(WeeklyNewsDesk.IsInterviewHours(1710));

		WeeklyNewsDeskData desk = new WeeklyNewsDeskData
		{
			PendingAd = new WeeklyFrontAd { Kind = "mart", Headline = "新货上架", Body = "欢迎光临", PaidGold = 400, QueuedDay = 5 },
			PendingSubmission = new WeeklySubmission { Author = "农夫", Title = "投稿", Body = "今天大丰收", QueuedDay = 5 },
			PendingStatements = { new WeeklyStatement { GossipKey = "g1", Title = "澄清", Body = "不是真的", PaidGold = 500, QueuedDay = 6 } },
			PendingInterview = new WeeklyInterview { Reporter = "Abigail", ReporterName = "阿比盖尔", Question = "忙什么呢", PlayerName = "农夫", Quote = "种防风草", Day = 6 }
		};

		WeeklyNewsDesk.RecordCounterDay(desk, 4);
		WeeklyNewsDesk.RecordCounterDay(desk, 10);
		Assert.Equal(2, WeeklyNewsDesk.CountRecentCounters(desk, 10, windowDays: 7));
		Assert.Equal(1, WeeklyNewsDesk.CountRecentCounters(desk, 12, windowDays: 7));

		var consumed = WeeklyNewsDesk.ConsumeForIssue(desk, issueTotalDay: 7);
		Assert.NotNull(consumed.Ad);
		Assert.NotNull(consumed.Submission);
		Assert.Single(consumed.Statements);
		Assert.NotNull(consumed.Interview);
		Assert.Null(desk.PendingAd);
		Assert.Null(desk.PendingSubmission);
		Assert.Empty(desk.PendingStatements);
		Assert.Null(desk.PendingInterview);
		Assert.Equal(10, desk.MartAdBoostUntilDay);
	}

	[Fact]
	public void GossipBookNormalizationPreservesInterventionFields()
	{
		MemoryBackend backend = new MemoryBackend();
		backend.Write(GossipBook.PromptPath, """
		{
		  "schema": 1,
		  "data": [
		    {
		      "day": 3,
		      "season": "spring",
		      "year": 1,
		      "fact": "山姆在广场摔了一跤",
		      "rumor": "山姆摔跤了",
		      "known_to": ["Sam", "Abigail"],
		      "intervened": "clarified",
		      "intervened_day": 4,
		      "clarified_npcs": ["Sam", "sam", " "]
		    },
		    {
		      "day": 4,
		      "season": "spring",
		      "year": 1,
		      "fact": "旧存档没有干预字段",
		      "rumor": "旧存档八卦",
		      "known_to": ["Gus"],
		      "intervened": null,
		      "clarified_npcs": null
		    }
		  ]
		}
		""");
		ModConfig cfg = new ModConfig().Normalize();
		DocumentStore store = new DocumentStore(backend, NullLog.Instance);
		GossipBook book = new GossipBook(() => store, () => cfg, _ => true, _ => true, n => n, NullLog.Instance);

		IReadOnlyList<GossipEntry> prompt = book.PromptEntries;
		Assert.Equal(2, prompt.Count);
		Assert.Equal("clarified", prompt[0].Intervened);
		Assert.Equal(4, prompt[0].IntervenedDay);
		Assert.NotNull(prompt[0].ClarifiedNpcs);
		Assert.Equal("", prompt[1].Intervened);
		Assert.Equal(-1, prompt[1].IntervenedDay);
		Assert.NotNull(prompt[1].ClarifiedNpcs);
	}

	[Fact]
	public void SlotRouterAndTokenLedgerClassifyClassifiedsAndNewsInterview()
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("classifieds"));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("classifieds"));
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("news_interview"));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("news_interview"));
		Assert.NotEqual("news_interview", TokenLedger.Label("news_interview"));
	}

	[Fact]
	public void SpreadForDayHaltsWhenIntervenedStatementOrHopsLeftZeroEvenOutsideFestivals()
	{
		GossipEntry statementHalted = new GossipEntry
		{
			Day = 1,
			Season = "spring",
			Year = 1,
			Fact = "普通日常八卦",
			Rumor = "普通日常八卦",
			Kind = "",
			StartedBy = "Sam",
			KnownTo = new List<string> { "Sam" },
			BornOn = 1,
			LastSpreadOn = 1,
			HopsLeft = -1,
			Intervened = "statement"
		};
		Assert.False(GossipSpread.SpreadForDay(statementHalted, today: 2));
		Assert.Single(statementHalted.KnownTo);

		GossipEntry hopsHalted = new GossipEntry
		{
			Day = 1,
			Season = "spring",
			Year = 1,
			Fact = "普通跳数归零八卦",
			Rumor = "普通跳数归零八卦",
			Kind = "",
			StartedBy = "Sam",
			KnownTo = new List<string> { "Sam" },
			BornOn = 1,
			LastSpreadOn = 1,
			HopsLeft = 0,
			Intervened = ""
		};
		Assert.False(GossipSpread.SpreadForDay(hopsHalted, today: 2));
		Assert.Single(hopsHalted.KnownTo);

		GossipEntry festivalWithHops = new GossipEntry
		{
			Day = 1,
			Season = "spring",
			Year = 1,
			Fact = "花舞节八卦",
			Rumor = "花舞节八卦",
			Kind = "festival",
			StartedBy = "Sam",
			KnownTo = new List<string> { "Sam" },
			BornOn = 1,
			LastSpreadOn = 1,
			HopsLeft = 1,
			Intervened = ""
		};
		Assert.True(GossipSpread.SpreadForDay(festivalWithHops, today: 2));
		Assert.Equal(0, festivalWithHops.HopsLeft);
		Assert.False(GossipSpread.SpreadForDay(festivalWithHops, today: 3));
	}

	[Fact]
	public void MultiDaySmallCircleGossipDriftsLaterHopsToDistortedWhileKeepingOriginAndWitnessAtZero()
	{
		GossipWorld world = new GossipWorld(
			new[] { "Sam", "Robin", "Caroline", "Gus", "Lewis", "Pierre" },
			Array.Empty<(string, string)>(),
			_ => false,
			new[] { "Caroline" });
		string[] aware = { "Sam", "Robin", "Caroline", "Gus", "Lewis", "Pierre" };

		GossipStory multiDay = new GossipStory("Sam", new[] { "Sam", "Robin" }, "有人看见山姆和罗宾在森林聊木工", aware, "Caroline", 1, 15, false);
		Trail multiTrail = GossipTrail.Build(multiDay, world, "Balanced");

		Assert.Equal(3, multiTrail.Steps);
		Assert.Equal(0f, multiTrail.Root.Drift);
		Assert.Equal(HeardHow.Witness, multiTrail.Find("Robin")!.How);
		Assert.Equal(0f, multiTrail.Find("Robin")!.Drift);

		TrailNode step1 = multiTrail.Find("Caroline")!;
		Assert.Equal(1, step1.Step);
		Assert.Equal(Fidelity.Faithful, step1.Fidelity);

		TrailNode step3 = multiTrail.Find("Pierre")!;
		Assert.Equal(3, step3.Step);
		Assert.Equal(Fidelity.Distorted, step3.Fidelity);
		Assert.True(step3.Drift >= GossipTrail.DistortedFrom);

		// When spreadDays <= steps (extraDays == 0), drift uses only hop progression and stays unchanged across spreadDays <= steps.
		Trail exactStepsTrail = GossipTrail.Build(multiDay with { LastSpreadDay = 4 }, world, "Balanced");
		Trail shorterDaysTrail = GossipTrail.Build(multiDay with { LastSpreadDay = 2 }, world, "Balanced");

		Assert.Equal(3, exactStepsTrail.Steps);
		Assert.Equal(0.12f, exactStepsTrail.Find("Caroline")!.Drift, 4);
		Assert.Equal(0.12f + 0.035f * 1.35f * 2f, exactStepsTrail.Find("Pierre")!.Drift, 4);
		Assert.Equal(Fidelity.Faithful, exactStepsTrail.Find("Pierre")!.Fidelity);
		Assert.Equal(
			exactStepsTrail.Rows.Select(r => (r.Npc, r.Drift)),
			shorterDaysTrail.Rows.Select(r => (r.Npc, r.Drift)));
	}
}
