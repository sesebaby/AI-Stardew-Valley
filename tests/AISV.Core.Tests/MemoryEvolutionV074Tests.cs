using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Social;
using AISV.Core.Social.Personality;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class MemoryEvolutionV074Tests
{
	[Fact]
	public void AnchorsCoverAllVanillaNpcsAndExcludeSveNpcs()
	{
		string[] vanilla = BuiltInPersonas.VanillaNames.ToArray();
		Assert.Equal(35, vanilla.Length);
		foreach (string npc in vanilla)
		{
			Assert.Contains(npc, PersonalityAnchors.AnchoredNpcNames);
			foreach (string trait in PersonalityAnchors.TraitKeys)
			{
				TraitAnchor a = PersonalityAnchors.For(npc, trait);
				Assert.InRange(a.MinCap, -1f, 1f);
				Assert.InRange(a.MaxCap, -1f, 1f);
				Assert.True(a.MinCap <= a.Baseline && a.Baseline <= a.MaxCap, $"{npc}.{trait} invalid range");
			}
		}

		Assert.Equal(35, PersonalityAnchors.AnchoredNpcNames.Count);
		Assert.Equal(PersonalityAnchors.DefaultAnchor, PersonalityAnchors.For("Sophia", PersonalityAnchors.Openness));
		Assert.Equal(PersonalityAnchors.DefaultAnchor, PersonalityAnchors.For("Victor", PersonalityAnchors.Kindness));
		Assert.Equal(PersonalityAnchors.DefaultAnchor, PersonalityAnchors.For("Apples", PersonalityAnchors.Vanity));
	}

	[Fact]
	public void BlueprintAnchorCapsAreEnforced()
	{
		Assert.True(PersonalityAnchors.For("Sebastian", PersonalityAnchors.Openness).MaxCap <= 0.55f);
		Assert.True(PersonalityAnchors.For("George", PersonalityAnchors.Kindness).MaxCap <= 0.45f);
		Assert.True(PersonalityAnchors.For("Shane", PersonalityAnchors.Openness).MaxCap <= 0.55f);
		Assert.True(PersonalityAnchors.For("Haley", PersonalityAnchors.Vanity).MinCap >= 0.05f);
		Assert.Equal(PersonalityAnchors.For("Qi", PersonalityAnchors.Openness), PersonalityAnchors.For("Mr. Qi", PersonalityAnchors.Openness));
	}

	[Fact]
	public void DiminishingReturnsAndCapsPreventUnrealisticDrift()
	{
		NpcPersonalityState sebastian = new NpcPersonalityState { Npc = "Sebastian" };
		InteractionSignal warmSignal = new InteractionSignal { Npc = "Sebastian", OnDay = 1, Why = "聊得很投缘" };
		warmSignal.Nudges[PersonalityAnchors.Openness] = 0.08f;

		Assert.True(PersonalityEvolution.Apply("Sebastian", sebastian, warmSignal));
		float firstLevel = sebastian.Traits[PersonalityAnchors.Openness].Level;
		TraitAnchor sebAnchor = PersonalityAnchors.For("Sebastian", PersonalityAnchors.Openness);
		float firstStep = firstLevel - sebAnchor.Baseline;
		Assert.True(firstStep > 0.05f);

		float prevStep = firstStep;
		for (int i = 2; i <= 40; i++)
		{
			warmSignal.OnDay = i;
			float before = sebastian.Traits[PersonalityAnchors.Openness].Level;
			PersonalityEvolution.Apply("Sebastian", sebastian, warmSignal);
			float after = sebastian.Traits[PersonalityAnchors.Openness].Level;
			float step = after - before;
			Assert.True(step <= prevStep + 0.0001f);
			prevStep = step;
		}
		Assert.True(sebastian.Traits[PersonalityAnchors.Openness].Level <= 0.55f);

		NpcPersonalityState george = new NpcPersonalityState { Npc = "George" };
		InteractionSignal kindSignal = new InteractionSignal { Npc = "George", OnDay = 1, Why = "帮忙" };
		kindSignal.Nudges[PersonalityAnchors.Kindness] = 0.08f;
		for (int i = 0; i < 50; i++)
		{
			PersonalityEvolution.Apply("George", george, kindSignal);
		}
		Assert.True(george.Traits[PersonalityAnchors.Kindness].Level <= 0.45f);

		NpcPersonalityState haley = new NpcPersonalityState { Npc = "Haley" };
		InteractionSignal humbleSignal = new InteractionSignal { Npc = "Haley", OnDay = 1, Why = "看重摄影" };
		humbleSignal.Nudges[PersonalityAnchors.Vanity] = -0.08f;
		for (int i = 0; i < 50; i++)
		{
			PersonalityEvolution.Apply("Haley", haley, humbleSignal);
		}
		Assert.True(haley.Traits[PersonalityAnchors.Vanity].Level >= 0.05f);
	}

	[Fact]
	public void DailyDecayStepsOncePerDayAndNeverOvershootsBaseline()
	{
		TraitAnchor anchor = PersonalityAnchors.For("Sebastian", PersonalityAnchors.Openness);
		NpcPersonalityState state = new NpcPersonalityState
		{
			Npc = "Sebastian",
			UpdatedOn = 10,
			LastDriftDay = 10,
			Traits = new Dictionary<string, PersonalityTraitState>
			{
				[PersonalityAnchors.Openness] = new PersonalityTraitState { Level = anchor.Baseline + 0.022f }
			}
		};

		// Same day: no drift
		Assert.False(PersonalityEvolution.AdvanceDay("Sebastian", state, 10));
		Assert.Equal(anchor.Baseline + 0.022f, state.Traits[PersonalityAnchors.Openness].Level, 5);

		// +1 day: decays by 0.005
		Assert.True(PersonalityEvolution.AdvanceDay("Sebastian", state, 11));
		Assert.Equal(anchor.Baseline + 0.017f, state.Traits[PersonalityAnchors.Openness].Level, 5);

		// Calling same day again: no additional decay
		Assert.False(PersonalityEvolution.AdvanceDay("Sebastian", state, 11));
		Assert.Equal(anchor.Baseline + 0.017f, state.Traits[PersonalityAnchors.Openness].Level, 5);

		// +10 days: 0.050 would overshoot 0.017, so stops cleanly at baseline
		Assert.True(PersonalityEvolution.AdvanceDay("Sebastian", state, 21));
		Assert.Equal(anchor.Baseline, state.Traits[PersonalityAnchors.Openness].Level, 5);
	}

	[Fact]
	public void TurningPointsShiftBaselineWithinCapsAndExposeDriftBars()
	{
		DocumentStore store = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		ModConfig cfg = new ModConfig();
		PersonalityBook book = new PersonalityBook(() => store, () => cfg, _ => true, n => n);
		TraitAnchor anchor = PersonalityAnchors.For("Sebastian", PersonalityAnchors.Openness);

		Assert.True(book.RecordTurningPoint("Sebastian", PersonalityAnchors.Openness, 0.40f, "第一次敞开心扉", new GameDate(5, "spring", 1)));
		// Single shift clamped to +0.15
		NpcPersonalityState seb = book.Find("Sebastian")!;
		Assert.Equal(0.15f, seb.Traits[PersonalityAnchors.Openness].BaselineShift, 5);
		Assert.Single(seb.TurningPoints);
		Assert.True(seb.Traits[PersonalityAnchors.Openness].Level > anchor.Baseline);

		// Cumulative shift clamped to +0.30
		book.RecordTurningPoint("Sebastian", PersonalityAnchors.Openness, 0.15f, "深交", new GameDate(8, "spring", 1));
		book.RecordTurningPoint("Sebastian", PersonalityAnchors.Openness, 0.15f, "彻底信任", new GameDate(12, "spring", 1));
		Assert.Equal(0.30f, seb.Traits[PersonalityAnchors.Openness].BaselineShift, 5);

		IReadOnlyList<PersonalityBarSnapshot> bars = book.GetDriftBars("Sebastian");
		Assert.Equal(7, bars.Count);
		Assert.Equal(PersonalityAnchors.TraitKeys, bars.Select(b => b.TraitKey));
		PersonalityBarSnapshot openBar = bars.Single(b => b.TraitKey == PersonalityAnchors.Openness);
		Assert.Equal(anchor.Baseline, openBar.InnateBaseline, 5);
		Assert.Equal(Math.Clamp(anchor.Baseline + 0.30f, anchor.MinCap, anchor.MaxCap), openBar.EffectiveBaseline, 5);
		Assert.Equal(anchor.MinCap, openBar.MinCap, 5);
		Assert.Equal(anchor.MaxCap, openBar.MaxCap, 5);
	}

	[Fact]
	public void PersonalityBookUpgradesVersion1DocumentCleanly()
	{
		MemoryBackend backend = new MemoryBackend();
		JsonObject v1 = new JsonObject
		{
			["schema"] = 1,
			["data"] = new JsonObject
			{
				["villagers"] = new JsonArray
				{
					new JsonObject
					{
						["npc"] = "George",
						["updated_on"] = 14,
						["traits"] = new JsonObject
						{
							["kindness"] = new JsonObject { ["level"] = 0.90f, ["certainty"] = 0.5f, ["why"] = "旧档", ["changed_on"] = 14 }
						}
					}
				},
				["ties"] = new JsonArray()
			}
		};
		backend.Write(PersonalityBook.Path, v1.ToJsonString());

		DocumentStore store = new DocumentStore(backend, NullLog.Instance);
		ModConfig cfg = new ModConfig();
		PersonalityBook book = new PersonalityBook(() => store, () => cfg, _ => true, n => n);
		NpcPersonalityState? george = book.Find("George");
		Assert.NotNull(george);
		Assert.Equal(14, george!.LastDriftDay);
		Assert.Equal(0f, george.Traits["kindness"].BaselineShift, 5);
		// Clamped to George's kindness MaxCap (0.45)
		Assert.True(george.Traits["kindness"].Level <= 0.45f);
	}

	[Fact]
	public void SlotRouterThreeTierClassificationAndTokenSaverDowngrade()
	{
		Assert.Equal(AiSlot.Dialogue, SlotRouter.Classify("card_probe"));
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("ledger_compress"));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("card_probe"));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("ledger_compress"));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("mine_banter"));
		Assert.Equal(AiTier.Story, SlotRouter.ClassifyTier("relationship_proposal"));
		Assert.Equal(AiTier.Story, SlotRouter.ClassifyTier("spouse_story"));
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("dialogue_generation"));
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("emotional_profile"));

		ModConfig saver = new ModConfig { TokenSaverMode = true, NightlyCallsPerDay = 80, SystemPromptTokenCap = 2200 };
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("emotional_profile", saver));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier("quest_text", saver));
		// Essential background & dialogue & story stay on their tiers
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("gossip_analysis", saver));
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("weekly_news", saver));
		Assert.Equal(AiTier.Standard, SlotRouter.ClassifyTier("dialogue_generation", saver));
		Assert.Equal(AiTier.Story, SlotRouter.ClassifyTier("arc_conclusion", saver));

		Assert.Equal(56, SlotRouter.EffectiveNightlyLimit(saver));
		Assert.Equal(5, SlotRouter.EffectiveNightlyLimit(new ModConfig { TokenSaverMode = true, NightlyCallsPerDay = 3 }));
		Assert.Equal(0, SlotRouter.EffectiveNightlyLimit(new ModConfig { TokenSaverMode = true, NightlyCallsPerDay = 0 }));
		Assert.Equal(1600, saver.EffectivePromptTokenCap);
	}

	[Fact]
	public void SlotRouterTierModelsAndConfigNormalize()
	{
		ModConfig cfg = new ModConfig
		{
			FastModel = "  fast-m ",
			StoryModel = " story-m ",
			NightlyModel = "night-m",
			CustomLlmModel = "std-m",
			NightlyBackupModels = "nbak, fast-m",
			ChatBackupModels = "cbak, std-m",
			SystemPromptTokenCap = 900,
			DailyTokenBudget = -10
		}.Normalize();

		Assert.Equal("fast-m", cfg.FastModel);
		Assert.Equal("story-m", cfg.StoryModel);
		Assert.Equal(1200, cfg.SystemPromptTokenCap);
		Assert.Equal(0, cfg.DailyTokenBudget);
		Assert.Equal(0, new ModConfig { SystemPromptTokenCap = 0 }.Normalize().SystemPromptTokenCap);

		Assert.Equal(new[] { "fast-m", "night-m", "std-m" }, SlotRouter.TierModels(cfg, AiTier.Fast, AiSlot.Background, useServer: false));
		Assert.Equal(new[] { "night-m", "nbak", "fast-m" }, SlotRouter.TierModels(cfg, AiTier.Standard, AiSlot.Background, useServer: false));
		Assert.Equal(new[] { "std-m", "cbak" }, SlotRouter.TierModels(cfg, AiTier.Standard, AiSlot.Dialogue, useServer: false));
		Assert.Equal(new[] { "story-m", "std-m", "cbak" }, SlotRouter.TierModels(cfg, AiTier.Story, AiSlot.Dialogue, useServer: false));
		Assert.Equal(new[] { SlotRouter.ServerDialogueAlias }, SlotRouter.TierModels(cfg, AiTier.Story, AiSlot.Dialogue, useServer: true));
		Assert.Equal(new[] { SlotRouter.ServerBackgroundAlias }, SlotRouter.TierModels(cfg, AiTier.Fast, AiSlot.Background, useServer: true));
	}

	[Fact]
	public async Task ChatClientParsesOpenAiAndAnthropicCachedTokensAndTokenLedgerAggregates()
	{
		ModConfig cfg = new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test/v1", CustomLlmApiKey = "k", FastModel = "fast-m", StoryModel = "story-m" };
		FakeHttp fake = new FakeHttp();
		fake.Reply(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"好的\"}}],\"usage\":{\"prompt_tokens\":1000,\"prompt_tokens_details\":{\"cached_tokens\":600},\"completion_tokens\":100,\"total_tokens\":1100}}")
			.Reply(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"明白\"}}],\"usage\":{\"prompt_tokens\":2000,\"cache_read_input_tokens\":1200,\"completion_tokens\":200,\"total_tokens\":2200}}");

		HttpClient http = new HttpClient(fake);
		ChatClient client = new ChatClient(http, () => cfg, NullLog.Instance);
		List<(string Name, int Prompt, int Cached, int Completion)> seen = new List<(string, int, int, int)>();
		client.UsageDetailed += (name, p, c, outT, _, _) => seen.Add((name, p, c, outT));

		AiService ai = new AiService(() => cfg, client, NullLog.Instance);
		Assert.True((await ai.SendAsync(new ChatRequest("mine_banter", "S", "U", 200, 0.7))).Ok);
		Assert.True((await ai.SendAsync(new ChatRequest("spouse_story", "S", "U", 400, 0.7))).Ok);

		Assert.Equal(2, seen.Count);
		Assert.Equal(("mine_banter", 1000, 600, 100), seen[0]);
		Assert.Equal(("spouse_story", 2000, 1200, 200), seen[1]);
		Assert.Equal(3300, ai.TokensToday);
		Assert.Equal(0.6f, ai.CacheHitRate, 3);
		Assert.Equal((3000L, 1800L, 300L), ai.TokenTotals);
		Assert.Equal(2, ai.TokensByTier.Count);
		Assert.Equal(AiTier.Fast, ai.TokensByTier[0].Tier);
		Assert.Equal(1100, ai.TokensByTier[0].Total);
		Assert.Equal(AiTier.Story, ai.TokensByTier[1].Tier);
		Assert.Equal(2200, ai.TokensByTier[1].Total);

		ai.StartNewDay();
		Assert.Equal(3300, ai.TokensBaseline);
		Assert.Equal(0, ai.TokensToday);
		Assert.NotEqual("ledger_compress", TokenLedger.Label("ledger_compress"));
		Assert.NotEqual("card_probe", TokenLedger.Label("card_probe"));
	}

	[Fact]
	public void CharacterCardExamplesAndPersonaInjectionWork()
	{
		CharacterCard card = new CharacterCard
		{
			DisplayName = "小山",
			Examples = new List<string> { "  哼，别打扰我。 ", "", "随便吧。", "走开", "第五条会被截掉", "第六条" }
		}.Normalized();
		Assert.Equal(4, card.Examples.Count);
		Assert.False(card.IsEmpty);
		Assert.True(new CharacterCard().IsEmpty);

		NpcPersona resolved = PersonaResolver.Resolve(new PersonaInput { Name = "Sebastian", Card = card }, 1);
		Assert.Contains("示例台词", resolved.Personality);
		Assert.Contains("哼，别打扰我。", resolved.Personality);
		Assert.Contains("第五条会被截掉", resolved.Personality);
		Assert.DoesNotContain("第六条", resolved.Personality);
	}

	[Fact]
	public void CharacterCardShareRoundTripAndSecurityGuards()
	{
		CharacterCard original = new CharacterCard
		{
			DisplayName = "阿比",
			Personality = "喜欢去矿洞探险的紫发姑娘。",
			Speech = "随性利落",
			Examples = new List<string> { "走，下矿看看！", "紫水晶真不错。" }
		};

		string code = CharacterCardShare.Encode(original);
		Assert.StartsWith("AISV1:", code, StringComparison.Ordinal);

		string wrapped = $"  {code.Substring(0, 12)}\r\n  {code.Substring(12)}  ";
		Assert.True(CharacterCardShare.TryDecode(wrapped, out CharacterCard? decoded, out ShareCodeError err));
		Assert.Equal(ShareCodeError.None, err);
		Assert.NotNull(decoded);
		Assert.Equal(original.DisplayName, decoded!.DisplayName);
		Assert.Equal(original.Personality, decoded.Personality);
		Assert.Equal(original.Examples, decoded.Examples);

		// Invalid inputs
		Assert.False(CharacterCardShare.TryDecode("   ", out _, out ShareCodeError emptyErr));
		Assert.Equal(ShareCodeError.Empty, emptyErr);

		Assert.False(CharacterCardShare.TryDecode("BAD1:abc.1234", out _, out ShareCodeError prefixErr));
		Assert.Equal(ShareCodeError.InvalidPrefix, prefixErr);

		// Tamper payload -> CRC mismatch
		int dot = code.IndexOf('.');
		char flipped = code[7] == 'A' ? 'B' : 'A';
		string tampered = code.Substring(0, 7) + flipped + code.Substring(8);
		Assert.False(CharacterCardShare.TryDecode(tampered, out _, out ShareCodeError crcErr));
		Assert.Equal(ShareCodeError.InvalidChecksum, crcErr);

		// Tamper CRC directly
		string badCrc = code.Substring(0, dot + 1) + "0000";
		if (badCrc == code)
		{
			badCrc = code.Substring(0, dot + 1) + "FFFF";
		}
		Assert.False(CharacterCardShare.TryDecode(badCrc, out _, out ShareCodeError badCrcErr));
		Assert.Equal(ShareCodeError.InvalidChecksum, badCrcErr);

		// Gzip bomb (> 32,768 bytes) with valid CRC must be rejected as TooLarge
		byte[] hugePayload = Encoding.UTF8.GetBytes("{\"Personality\":\"" + new string('A', 40000) + "\"}");
		byte[] gzBytes;
		using (MemoryStream ms = new MemoryStream())
		{
			using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
			{
				gz.Write(hugePayload, 0, hugePayload.Length);
			}
			gzBytes = ms.ToArray();
		}
		string b64Url = Convert.ToBase64String(gzBytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
		ushort bombCrc = CharacterCardShare.Crc16CcittFalse(Encoding.UTF8.GetBytes(b64Url));
		string bombCode = $"AISV1:{b64Url}.{bombCrc:X4}";
		Assert.False(CharacterCardShare.TryDecode(bombCode, out _, out ShareCodeError bombErr));
		Assert.Equal(ShareCodeError.TooLarge, bombErr);

		// Standard Base64 characters ('+', '/', '=') must be rejected even with valid CRC
		string stdB64 = Convert.ToBase64String(new byte[] { 0xFB, 0xEF, 0xFF, 0x3F }); // contains '+' and '/' and '='
		ushort stdCrc = CharacterCardShare.Crc16CcittFalse(Encoding.UTF8.GetBytes(stdB64));
		Assert.False(CharacterCardShare.TryDecode($"AISV1:{stdB64}.{stdCrc:X4}", out _, out ShareCodeError stdErr));
		Assert.Equal(ShareCodeError.CorruptPayload, stdErr);

		// Truncated / corrupt GZip bytes with valid CRC must return CorruptPayload
		string corruptB64Url = Convert.ToBase64String(new byte[] { 0x1F, 0x8B, 0x08, 0x00, 0xAA, 0xBB }).Replace('+', '-').Replace('/', '_').TrimEnd('=');
		ushort corruptCrc = CharacterCardShare.Crc16CcittFalse(Encoding.UTF8.GetBytes(corruptB64Url));
		Assert.False(CharacterCardShare.TryDecode($"AISV1:{corruptB64Url}.{corruptCrc:X4}", out _, out ShareCodeError corruptErr));
		Assert.Equal(ShareCodeError.CorruptPayload, corruptErr);
	}

	[Fact]
	public async Task DailyTokenBudgetBlocksNonEssentialBackgroundAndSeedSampleUsageIsIdempotent()
	{
		ModConfig cfg = new ModConfig
		{
			AiConnectionMode = "own",
			CustomLlmBaseUrl = "http://gw.test/v1",
			CustomLlmApiKey = "k",
			FastModel = "fast-m",
			NightlyModel = "night-m",
			CustomLlmModel = "std-m",
			DailyTokenBudget = 1000
		};
		FakeHttp fake = new FakeHttp();
		fake.Reply(HttpStatusCode.OK, FakeHttp.Chat("必需后台完成", completion: 20))
			.Reply(HttpStatusCode.OK, FakeHttp.Chat("对话完成", completion: 20));
		HttpClient http = new HttpClient(fake);
		ChatClient client = new ChatClient(http, () => cfg, NullLog.Instance);
		CaptureLog log = new CaptureLog();
		AiService ai = new AiService(() => cfg, client, log);
		var seed = new (string Name, int Prompt, int Cached, int Completion)[]
		{
			("mine_banter", 800, 400, 250),
			("dialogue_generation", 400, 200, 100)
		};
		ai.SeedSampleUsage(seed, baselineTokens: 5000);
		ai.SeedSampleUsage(seed, baselineTokens: 5000); // idempotent second call
		Assert.Equal(1550, ai.TokensToday);
		Assert.Equal(1550, ai.TokensSession);
		Assert.Equal(2, ai.SucceededToday);
		Assert.Equal(1, ai.BackgroundUsage.Used);
		Assert.Equal(5000, ai.TokensBaseline);

		// Non-essential background blocked once daily token budget exceeded
		AiResult skipped = await ai.SendAsync(new ChatRequest("mine_banter", "S", "U", 100, 0.7));
		Assert.False(skipped.Ok);
		Assert.Equal(FailureKind.SkippedDailyLimit, skipped.Failure);
		Assert.Equal(1, ai.BackgroundUsage.Skipped);
		Assert.Contains(log.Infos, m => m.Contains("每日预算"));

		// Essential background and dialogue remain permitted
		AiResult essential = await ai.SendAsync(new ChatRequest("gossip_analysis", "S", "U", 100, 0.7));
		Assert.True(essential.Ok);
		AiResult dialogue = await ai.SendAsync(new ChatRequest("dialogue_generation", "S", "U", 100, 0.7));
		Assert.True(dialogue.Ok);
	}

	[Fact]
	public void TurningPointIsPublicByDefaultAndRendersInVillagerDiaryTimeline()
	{
		DocumentStore store = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		ModConfig cfg = new ModConfig();
		PersonalityBook book = new PersonalityBook(() => store, () => cfg, _ => true, n => n);

		Assert.True(book.RecordTurningPoint("Abigail", PersonalityAnchors.Openness, 0.14f, "决定试着对你敞开心扉。", new GameDate(5, "spring", 1)));
		Assert.True(book.RecordTurningPoint("Abigail", PersonalityAnchors.Honesty, 0.08f, "私下里的犹豫。", new GameDate(6, "spring", 1), isPrivate: true));

		NpcPersonalityState state = book.Find("Abigail")!;
		Assert.False(state.TurningPoints.Single(t => t.OnDay == 5).Private);
		Assert.True(state.TurningPoints.Single(t => t.OnDay == 6).Private);

		List<TimelineNode> timeline = VillagerDiary.BuildTimeline(new VillagerFacts
		{
			Npc = "Abigail",
			Name = "阿比盖尔",
			Today = 6,
			Personality = state
		});
		TimelineNode tpNode = Assert.Single(timeline, n => n.Kind == TimelineNodeKind.TurningPoint);
		Assert.Equal("决定试着对你敞开心扉。", tpNode.Body);

		List<DiaryLine> changes = VillagerDiary.Write(VillagerChapter.Changes, new VillagerFacts
		{
			Npc = "Abigail",
			Name = "阿比盖尔",
			Today = 6,
			Personality = state
		});
		Assert.Contains(changes, l => l.Text.Contains("决定试着对你敞开心扉。", StringComparison.Ordinal));
		Assert.DoesNotContain(changes, l => l.Text.Contains("私下里的犹豫", StringComparison.Ordinal));
	}

	[Fact]
	public void GeorgeRelativeToBaselineSummaryAndSelfBlockReflectPositiveDrift()
	{
		TraitAnchor kindAnchor = PersonalityAnchors.For("George", PersonalityAnchors.Kindness);
		Assert.True(kindAnchor.Baseline < -0.1f); // -0.25

		NpcPersonalityState atBaseline = new NpcPersonalityState
		{
			Npc = "George",
			Traits = new Dictionary<string, PersonalityTraitState>
			{
				[PersonalityAnchors.Kindness] = new PersonalityTraitState { Level = kindAnchor.Baseline, Certainty = 0.3f }
			}
		};
		PersonalityEvolution.UpdateSummary(atBaseline);
		Assert.Equal("", atBaseline.SelfPortrait);
		Assert.Equal("", PersonalityBook.SelfBlock(atBaseline, "乔治"));

		// George rises from -0.25 to +0.05 (delta = +0.30)
		NpcPersonalityState warmer = new NpcPersonalityState
		{
			Npc = "George",
			Traits = new Dictionary<string, PersonalityTraitState>
			{
				[PersonalityAnchors.Kindness] = new PersonalityTraitState { Level = kindAnchor.Baseline + 0.30f, Certainty = 0.4f }
			}
		};
		PersonalityEvolution.UpdateSummary(warmer);
		Assert.Contains("待人更和善", warmer.SelfPortrait);
		Assert.DoesNotContain("说话更带刺", warmer.SelfPortrait);

		string selfBlock = PersonalityBook.SelfBlock(warmer, "乔治");
		Assert.Contains("和善明显上升了", selfBlock);
		Assert.DoesNotContain("下降", selfBlock);
	}

	[Fact]
	public async Task DialogueEngineFitEnforcesDualCapsAndReplyAsyncSupportsRequestNameOverride()
	{
		ModConfig cfg = new ModConfig
		{
			PromptCharLimit = 0, // disable char limit so token cap solely triggers
			SystemPromptTokenCap = 2200,
			TokenSaverMode = true // EffectivePromptTokenCap = 1600
		}.Normalize();
		FakeSender ai = new FakeSender();
		ai.Reply("{\"says\":\"你好！\",\"warmth\":15,\"feeling\":\"happy\"}");
		PromptTemplates templates = new PromptTemplates(new DirectoryBackend(DialogueEngineTests.PromptDir()), NullLog.Instance);
		DocumentStore store = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		ConversationLog log = new ConversationLog(() => store, () => 100);
		CaptureLog diag = new CaptureLog();
		DialogueEngine engine = new DialogueEngine(() => cfg, ai, templates, log, new RecentLines(), diag, () => "简体中文", new OpeningTopicPicker(new Random(1)));

		DialogueMaterial m = new DialogueMaterial
		{
			NpcName = "Abigail",
			DisplayName = "阿比盖尔",
			PlayerName = "小麦",
			Hearts = 4,
			RawHearts = 4,
			Season = "spring",
			Day = 13,
			Year = 1,
			Personality = "爱冒险的紫发女孩。",
			ModContext = new string('甲', 2500),
			GossipMemory = new string('乙', 2500),
			EventLedger = new string('丙', 2500),
			EventsSeen = new HashSet<int>()
		};
		ReplyResult? res = await engine.ReplyAsync(m, "最近怎么样？", new GameDate(13, "spring", 1), currentLine: "嗨！", requestName: "card_probe");
		Assert.NotNull(res);
		Assert.Equal("card_probe", ai.Requests[0].Name);
		Assert.True(TokenEstimator.Estimate(ai.Requests[0].System) <= 1600);
		Assert.Contains(diag.Infos, msg => msg.Contains("token 上限 1600·省流"));
	}

	private sealed class CaptureLog : ILog
	{
		public List<string> Infos { get; } = new List<string>();
		public void Trace(string message) { }
		public void Debug(string message) { }
		public void Info(string message) => Infos.Add(message);
		public void Warn(string message) { }
		public void Error(string message) { }
	}
}
