using System.Text.Json;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Romance;
using Xunit;

namespace AISV.Core.Tests;

public class ReverseProposalTests
{
	private static ReverseProposalSituation EligibleSituation(string npcName = "Penny") => new ReverseProposalSituation
	{
		NpcName = npcName,
		Age = 0,
		Datable = true,
		Personality = "warm and gentle",
		RoommateMarriage = false,
		ReverseProposalEnabled = true,
		Hearts = 10,
		Status = "dating",
		PlayerAlreadyEngagedOrMarried = false,
		ADateCount = 2,
		AlreadyProposed = false
	};

	[Fact]
	public void ModConfig_FormalDateAndReverseProposalToggles_DefaultTrueAndPreservedInNormalize()
	{
		ModConfig defaults = new ModConfig();
		Assert.True(defaults.FormalDatesOn);
		Assert.True(defaults.ReverseProposalOn);
		Assert.True(defaults.PolaroidWallOn);
		Assert.True(defaults.ShurabaWalkInOn);

		ModConfig normalizedDefaults = new ModConfig().Normalize();
		Assert.True(normalizedDefaults.FormalDatesOn);
		Assert.True(normalizedDefaults.ReverseProposalOn);
		Assert.True(normalizedDefaults.PolaroidWallOn);
		Assert.True(normalizedDefaults.ShurabaWalkInOn);

		ModConfig disabled = new ModConfig
		{
			FormalDatesOn = false,
			ReverseProposalOn = false,
			PolaroidWallOn = false,
			ShurabaWalkInOn = false
		}.Normalize();
		Assert.False(disabled.FormalDatesOn);
		Assert.False(disabled.ReverseProposalOn);
		Assert.False(disabled.PolaroidWallOn);
		Assert.False(disabled.ShurabaWalkInOn);

		string json = JsonSerializer.Serialize(disabled);
		ModConfig? roundTrip = JsonSerializer.Deserialize<ModConfig>(json)?.Normalize();
		Assert.NotNull(roundTrip);
		Assert.False(roundTrip!.FormalDatesOn);
		Assert.False(roundTrip.ReverseProposalOn);
		Assert.False(roundTrip.PolaroidWallOn);
		Assert.False(roundTrip.ShurabaWalkInOn);
	}

	[Theory]
	[InlineData("polaroid_caption")]
	[InlineData("pre_proposal_sms")]
	public void SlotRouter_ClassifiesBackgroundFastRequests(string requestName)
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify(requestName));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier(requestName));
		Assert.False(SlotRouter.IsEssential(requestName));
	}

	[Fact]
	public void ModConfig_Normalize_AlignsDefaultsClampsAndCleansHotkeys()
	{
		ModConfig cfg = new ModConfig
		{
			RumorsInPrompt = 0,
			MailMissingDays = 0,
			MailHeartSteps = null!,
			ReplyTokenCap = -10,
			RecentTurnsInPrompt = -3,
			PromptCharLimit = -50,
			KeyPhone = "T, J, ///",
			KeyShell = "OemQuestion, F9",
			KeyRumors = "None, F6",
			KeyAboutMe = "  F7  ",
			KeyGroupTalk = "T, G"
		}.Normalize();

		Assert.Equal(36, cfg.RumorsInPrompt);
		Assert.Equal(9, cfg.MailMissingDays);
		Assert.Equal(new[] { 2, 5, 8, 10 }, cfg.MailHeartSteps);
		Assert.Equal(12000, cfg.ReplyTokenCap);
		Assert.Equal(10, cfg.RecentTurnsInPrompt);
		Assert.Equal(0, cfg.PromptCharLimit);
		Assert.Equal("J", cfg.KeyPhone);
		Assert.Equal("F9", cfg.KeyShell);
		Assert.Equal("F6", cfg.KeyRumors);
		Assert.Equal("F7", cfg.KeyAboutMe);
		Assert.Equal("G", cfg.KeyGroupTalk);
	}

	[Theory]
	[InlineData("formal_date")]
	[InlineData("formal_date_proposal")]
	[InlineData("formal_date_act")]
	[InlineData("reverse_proposal")]
	public void SlotRouter_ClassifiesFormalDateAndReverseProposalAsDialogueAndStoryTier(string requestName)
	{
		Assert.Equal(AiSlot.Dialogue, SlotRouter.Classify(requestName));
		Assert.Equal(AiTier.Story, SlotRouter.ClassifyTier(requestName));
		Assert.Equal(AiTier.Story, SlotRouter.ClassifyTier(requestName, new ModConfig { TokenSaverMode = true }));
		Assert.False(SlotRouter.IsEssential(requestName));
	}

	[Theory]
	[InlineData("Jas")]
	[InlineData("Vincent")]
	[InlineData("Leo")]
	[InlineData("Morgan")]
	[InlineData("Krobus")]
	public void CanTriggerReverseProposal_HardLocksChildrenAndKrobus(string npcName)
	{
		ReverseProposalSituation situation = EligibleSituation(npcName) with
		{
			Hearts = 14,
			ADateCount = 5
		};
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(situation));
	}

	[Theory]
	[InlineData(2, true, "friendly")]
	[InlineData(1, false, "teen but non-datable")]
	[InlineData(0, true, "She is a young girl who loves dolls")]
	[InlineData(0, true, "This villager is a kid at heart and still a child")]
	[InlineData(0, true, "她其实还是个孩子")]
	[InlineData(0, true, "人设里是个小孩")]
	public void CanTriggerReverseProposal_HardLocksAge2NonDatableTeenAndChildCoded(int age, bool datable, string personality)
	{
		ReverseProposalSituation situation = EligibleSituation("CustomNpc") with
		{
			Age = age,
			Datable = datable,
			Personality = personality
		};
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(situation));
	}

	[Fact]
	public void CanTriggerReverseProposal_HardLocksRoommateMarriageAndInvalidInputs()
	{
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(null));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("")));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("CustomNpc") with { RoommateMarriage = true }));
		Assert.True(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Abigail") with { Age = 1, Datable = true }));
	}

	[Fact]
	public void CanTriggerReverseProposal_EnforcesTenHeartsAndTwoADatesGate()
	{
		Assert.True(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah")));
		Assert.True(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { Status = "Dating", Hearts = 12, ADateCount = 4 }));

		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { Hearts = 9 }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { ADateCount = 0 }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { ADateCount = 1 }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { Status = "none" }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { Status = "engaged" }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { Status = "married" }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { ReverseProposalEnabled = false }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { AlreadyProposed = true }));
		Assert.False(ReverseProposalRules.CanTriggerReverseProposal(EligibleSituation("Leah") with { PlayerAlreadyEngagedOrMarried = true }));
	}

	[Theory]
	[InlineData(PersonalityArchetype.GentleWarm, false, false, FormalVenueId.WoodsPicnic)]
	[InlineData(PersonalityArchetype.GentleWarm, true, true, FormalVenueId.WoodsPicnic)]
	[InlineData(PersonalityArchetype.EnergeticPlayful, false, false, FormalVenueId.SaloonBilliards)]
	[InlineData(PersonalityArchetype.EnergeticPlayful, true, true, FormalVenueId.SaloonBilliards)]
	[InlineData(PersonalityArchetype.ArtisticDreamy, false, false, FormalVenueId.BeachSunset)]
	[InlineData(PersonalityArchetype.ArtisticDreamy, true, true, FormalVenueId.RainyMuseum)]
	[InlineData(PersonalityArchetype.ShyReserved, false, false, FormalVenueId.RainyMuseum)]
	[InlineData(PersonalityArchetype.ShyReserved, true, true, FormalVenueId.RainyMuseum)]
	[InlineData(PersonalityArchetype.MatureSteady, true, false, FormalVenueId.IslandGetaway)]
	[InlineData(PersonalityArchetype.MatureSteady, false, false, FormalVenueId.BeachSunset)]
	public void SelectVenueForArchetype_MapsAllFivePersonalities(
		PersonalityArchetype archetype,
		bool islandUnlocked,
		bool isRaining,
		FormalVenueId expected)
	{
		Assert.Equal(expected, ReverseProposalRules.SelectVenueForArchetype(archetype, islandUnlocked, isRaining));
	}

	[Theory]
	[InlineData("Penny", null, PersonalityArchetype.GentleWarm)]
	[InlineData("Haley", null, PersonalityArchetype.EnergeticPlayful)]
	[InlineData("Leah", null, PersonalityArchetype.ArtisticDreamy)]
	[InlineData("Sebastian", null, PersonalityArchetype.ShyReserved)]
	[InlineData("Harvey", null, PersonalityArchetype.MatureSteady)]
	[InlineData("Custom1", "害羞寡言", PersonalityArchetype.ShyReserved)]
	[InlineData("Custom2", "loves poetry and art", PersonalityArchetype.ArtisticDreamy)]
	[InlineData("Custom3", "活泼开朗", PersonalityArchetype.EnergeticPlayful)]
	[InlineData("Custom4", "稳重成熟", PersonalityArchetype.MatureSteady)]
	[InlineData("Custom5", "ordinary kind villager", PersonalityArchetype.GentleWarm)]
	public void InferArchetype_AndPreProposalSms_MatchVillagerAndPersonality(
		string npcName,
		string? personality,
		PersonalityArchetype expected)
	{
		PersonalityArchetype actual = ReverseProposalRules.InferArchetype(npcName, personality);
		Assert.Equal(expected, actual);

		FormalVenueId venue = ReverseProposalRules.SelectVenueForArchetype(actual, islandUnlocked: true, isRaining: false);
		string sms = ReverseProposalRules.BuildPreProposalSms("测试恋人", actual, venue);
		Assert.Contains("测试恋人", sms);
		Assert.Contains(FormalDateRules.VenueTitle(venue), sms);
	}

	[Fact]
	public void EvaluateShurabaBranch_DistinguishesSweetDesperatePleaAndJealousUltimatum()
	{
		ShurabaOutcome sweet = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 0, caughtCheating: false, seed: 5);
		Assert.Equal(ProposalBranch.Sweet, sweet.Branch);
		Assert.False(sweet.HasThirdPartyWalkIn);

		ShurabaOutcome plea = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 1, caughtCheating: false, seed: 10);
		Assert.Equal(ProposalBranch.DesperatePlea, plea.Branch);
		Assert.True(plea.HasThirdPartyWalkIn);

		ShurabaOutcome multiDating = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 2, caughtCheating: false, seed: 30);
		Assert.Equal(ProposalBranch.JealousUltimatum, multiDating.Branch);
		Assert.False(multiDating.HasThirdPartyWalkIn);

		ShurabaOutcome cheated = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 0, caughtCheating: true, seed: 24);
		Assert.Equal(ProposalBranch.JealousUltimatum, cheated.Branch);
		Assert.True(cheated.HasThirdPartyWalkIn);

		ShurabaOutcome walkInOff = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 2, caughtCheating: true, seed: 0, shurabaWalkInEnabled: false);
		Assert.Equal(ProposalBranch.JealousUltimatum, walkInOff.Branch);
		Assert.False(walkInOff.HasThirdPartyWalkIn);
	}

	[Fact]
	public void EvaluateShurabaBranch_HasExact25PercentWalkInDistributionAcrossSeeds0To99()
	{
		int walkIns = 0;
		for (int seed = 0; seed < 100; seed++)
		{
			ShurabaOutcome outcome = ReverseProposalRules.EvaluateShurabaBranch(otherDatingCount: 1, caughtCheating: false, seed: seed);
			if (outcome.HasThirdPartyWalkIn)
			{
				walkIns++;
			}
		}
		Assert.Equal(25, walkIns);
	}

	[Theory]
	[InlineData("我愿意", ProposalIntent.Accept, false)]
	[InlineData("Yes, I do!", ProposalIntent.Accept, false)]
	[InlineData("当然，余生请多指教。", ProposalIntent.Accept, false)]
	[InlineData("我不能答应你", ProposalIntent.Decline, false)]
	[InlineData("对不起，我们还是做朋友吧", ProposalIntent.Decline, false)]
	[InlineData("Sorry, I can't marry you.", ProposalIntent.Decline, false)]
	[InlineData("好吧", ProposalIntent.Accept, true)]
	[InlineData("嗯", ProposalIntent.Accept, true)]
	[InlineData("sure", ProposalIntent.Accept, true)]
	[InlineData("算了", ProposalIntent.Decline, true)]
	[InlineData("不", ProposalIntent.Decline, true)]
	[InlineData("nah", ProposalIntent.Decline, true)]
	[InlineData("让我想想", ProposalIntent.Unclear, true)]
	[InlineData("我愿意……也许再考虑一下？", ProposalIntent.Accept, true)]
	[InlineData("考虑一下再说吧", ProposalIntent.Unclear, true)]
	[InlineData("我不能答应，但也许以后再说？", ProposalIntent.Decline, true)]
	[InlineData("好吧，不过我还是有点不确定", ProposalIntent.Unclear, true)]
	[InlineData("今天天气真不错", ProposalIntent.Unclear, true)]
	[InlineData("i don't", ProposalIntent.Decline, false)]
	[InlineData("I do not", ProposalIntent.Decline, false)]
	[InlineData("of course not", ProposalIntent.Decline, false)]
	[InlineData("definitely not", ProposalIntent.Decline, false)]
	[InlineData("absolutely not", ProposalIntent.Decline, false)]
	[InlineData("当然不", ProposalIntent.Decline, false)]
	[InlineData("let's stay friends forever", ProposalIntent.Decline, false)]
	[InlineData("yeah right", ProposalIntent.Decline, false)]
	[InlineData("I'm not sure", ProposalIntent.Unclear, true)]
	[InlineData("i don't know", ProposalIntent.Unclear, true)]
	[InlineData("yesterday i thought about it", ProposalIntent.Unclear, true)]
	[InlineData("now i need time", ProposalIntent.Unclear, true)]
	[InlineData("不要紧，我愿意", ProposalIntent.Accept, false)]
	[InlineData("我不想拒绝你，我愿意", ProposalIntent.Accept, false)]
	[InlineData("", ProposalIntent.Unclear, true)]
	[InlineData(null, ProposalIntent.Unclear, true)]
	public void ParseProposalResponse_RequiresSecondaryConfirmWheneverConfidenceBelow075(
		string? text,
		ProposalIntent expectedIntent,
		bool expectedNeedsConfirm)
	{
		(ProposalIntent intent, double confidence, bool needsConfirm) = ReverseProposalRules.ParseProposalResponse(text);
		Assert.Equal(expectedIntent, intent);
		Assert.Equal(expectedNeedsConfirm, needsConfirm);
		if (confidence < ReverseProposalRules.ConfirmConfidenceThreshold)
		{
			Assert.True(needsConfirm);
		}
		if (!needsConfirm)
		{
			Assert.True(confidence >= ReverseProposalRules.ConfirmConfidenceThreshold);
		}
	}

	[Fact]
	public void ParseProposalAiOrFallback_HandlesValidJsonAndFallbackBranches()
	{
		string prompt = ReverseProposalRules.BuildProposalPrompt(
			"艾米丽",
			PersonalityArchetype.ArtisticDreamy,
			FormalVenueId.BeachSunset,
			ProposalBranch.JealousUltimatum,
			"一起经历过星落夜",
			thirdPartyNpcDisplay: "莉亚");
		Assert.Contains("JealousUltimatum", prompt);
		Assert.Contains("莉亚", prompt);

		ReverseProposalAiScript parsed = ReverseProposalRules.ParseProposalAiOrFallback(
			"{\"says\":\"只看着我好吗？\",\"feeling\":\"love\",\"accept_reply\":\"太好了。\",\"decline_reply\":\"我尊重你。\",\"caption\":\"海边约定\"}",
			"艾米丽",
			PersonalityArchetype.ArtisticDreamy,
			FormalVenueId.BeachSunset,
			ProposalBranch.Sweet);
		Assert.False(parsed.UsedFallback);
		Assert.Equal("只看着我好吗？", parsed.Says);
		Assert.Equal("love", parsed.Emotion);
		Assert.Equal("海边约定", parsed.Caption);

		ReverseProposalAiScript fallbackUltimatum = ReverseProposalRules.ParseProposalAiOrFallback(
			"not json",
			"艾米丽",
			PersonalityArchetype.ArtisticDreamy,
			FormalVenueId.BeachSunset,
			ProposalBranch.JealousUltimatum);
		Assert.True(fallbackUltimatum.UsedFallback);
		Assert.Equal("angry", fallbackUltimatum.Emotion);

		ReverseProposalAiScript fallbackPlea = ReverseProposalRules.ParseProposalAiOrFallback(
			null,
			"艾米丽",
			PersonalityArchetype.ArtisticDreamy,
			FormalVenueId.BeachSunset,
			ProposalBranch.DesperatePlea);
		Assert.True(fallbackPlea.UsedFallback);
		Assert.Equal("sad", fallbackPlea.Emotion);
	}
}
