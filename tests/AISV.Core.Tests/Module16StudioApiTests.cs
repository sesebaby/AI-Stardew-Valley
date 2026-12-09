using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Storage;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace AISV.Core.Tests;

public class Module16StudioApiTests
{
	[Theory]
	[InlineData(null, "AISV_Villager")]
	[InlineData("", "AISV_Villager")]
	[InlineData("   ", "AISV_Villager")]
	[InlineData("AISV_", "AISV_Villager")]
	[InlineData("Alice", "AISV_Alice")]
	[InlineData("AISV_Alice", "AISV_Alice")]
	[InlineData("aisv_Bob_02", "AISV_Bob_02")]
	[InlineData("Robin Hood!", "AISV_Robin_Hood")]
	public void SanitizeNpcId_FormatsValidPrefixAndCharacters(string? raw, string expected)
	{
		Assert.Equal(expected, CustomNpcStudioRules.SanitizeNpcId(raw));
	}

	[Fact]
	public void SanitizeNpcId_NonAsciiGeneratesDeterministicUniqueHashIds()
	{
		string id1 = CustomNpcStudioRules.SanitizeNpcId("星露谷村民");
		string id1Repeat = CustomNpcStudioRules.SanitizeNpcId("星露谷村民");
		string id2 = CustomNpcStudioRules.SanitizeNpcId("山谷新邻居");

		Assert.Equal(id1, id1Repeat);
		Assert.NotEqual(id1, id2);
		Assert.NotEqual(CustomNpcStudioRules.DefaultNpcId, id1);
		Assert.Matches("^AISV_Npc_[0-9A-F]{8}$", id1);
		Assert.Matches("^AISV_Npc_[0-9A-F]{8}$", id2);
		Assert.True(id1.Length <= CustomNpcStudioRules.MaxNpcIdLength);
	}

	[Fact]
	public void SanitizeNpcId_EnforcesMaxLength32AndStrictCharset()
	{
		string longRaw = "VeryLongCustomCharacterIdentifierThatExceedsThirtyTwoChars_12345";
		string id = CustomNpcStudioRules.SanitizeNpcId(longRaw);
		Assert.True(id.Length <= 32);
		Assert.StartsWith("AISV_", id, StringComparison.Ordinal);
		Assert.Matches("^AISV_[A-Za-z0-9_]+$", id);
	}

	[Theory]
	[InlineData("Child", true, false)]
	[InlineData("Teen", true, false)]
	[InlineData("teen", true, false)]
	[InlineData("Adult", true, true)]
	[InlineData("Adult", false, false)]
	public void NormalizeDraft_EnforcesChildSafetyRomanceLock(string age, bool requestedRomance, bool expectedRomance)
	{
		CustomNpcDraft draft = new()
		{
			NpcId = "Lina",
			DisplayName = "莉娜",
			CanRomance = requestedRomance,
			Appearance = new CustomNpcAppearance
			{
				Age = age,
				Gender = "Female",
				SkinToneIndex = -4,
				HairStyleIndex = 99,
				HairColorIndex = 12,
				OutfitIndex = -1,
				OutfitColorIndex = 20,
				AccessoryIndex = 10
			},
			Traits = new List<string> { "热心肠", "热心肠", "好奇心强", "温柔细腻", "爱开玩笑" },
			Examples = new List<string> { "早安。", "今天风真好。", "别忘了喝水。", "晚上见。", "第五句应该被截断。" }
		};

		CustomNpcDraft normalized = CustomNpcStudioRules.NormalizeDraft(draft);

		Assert.Equal(expectedRomance, normalized.CanRomance);
		Assert.InRange(normalized.Appearance.SkinToneIndex, 0, 5);
		Assert.InRange(normalized.Appearance.HairStyleIndex, 0, 7);
		Assert.InRange(normalized.Appearance.HairColorIndex, 0, 7);
		Assert.InRange(normalized.Appearance.OutfitIndex, 0, 5);
		Assert.InRange(normalized.Appearance.OutfitColorIndex, 0, 7);
		Assert.InRange(normalized.Appearance.AccessoryIndex, 0, 4);
		Assert.Equal(3, normalized.Traits.Count);
		Assert.Equal(4, normalized.Examples.Count);
	}

	[Fact]
	public void ScheduleTemplates_AllFiveProduceValidEntriesAndMetadata()
	{
		CustomNpcScheduleTemplate[] all = Enum.GetValues<CustomNpcScheduleTemplate>();
		Assert.Equal(5, all.Length);

		foreach (CustomNpcScheduleTemplate template in all)
		{
			Assert.False(string.IsNullOrWhiteSpace(CustomNpcStudioRules.ScheduleTemplateTitle(template)));
			Assert.False(string.IsNullOrWhiteSpace(CustomNpcStudioRules.ScheduleTemplateDescription(template)));
			Dictionary<string, string> entries = CustomNpcStudioRules.BuildScheduleEntries(template);
			Assert.True(entries.ContainsKey("spring"));
			Assert.True(entries.ContainsKey("rain"));
			Assert.True(entries.ContainsKey("default"));
			Assert.All(entries.Values, line => Assert.Matches(@"^\d{3,4} [A-Za-z]+ \d+ \d+ \d", line));
		}

		Assert.InRange(CustomNpcStudioRules.TraitPresets.Count, 8, 10);
		Assert.NotEmpty(CustomNpcStudioRules.OccupationPresets);
	}

	[Fact]
	public void BuildCharacterCard_RoundTripsThroughCharacterCardShare()
	{
		CustomNpcDraft draft = new()
		{
			NpcId = "Milo",
			DisplayName = "米洛",
			Occupation = "草药与植物学者",
			HomeRegion = "Town",
			ScheduleTemplate = CustomNpcScheduleTemplate.ForestScholar,
			Appearance = new CustomNpcAppearance { Age = "Adult", Gender = "Male", HairStyleIndex = 3 },
			Traits = new List<string> { "温柔细腻", "好奇心强" },
			Catchphrase = "露水还没干呢",
			Personality = "温和的植物学者，对山谷里的每株野草都充满耐心。",
			Lore = "从城里搬来煤矿森林边写植物志。",
			SpeechStyle = "语气温柔条理",
			Likes = "野山葵、绿茶",
			Dislikes = "Joja 可乐",
			CanRomance = true,
			Examples = new List<string> { "露水还没干呢，先看看这株蕨芽。", "雨后的林子味道最干净。" }
		};

		CharacterCard card = CustomNpcStudioRules.BuildCharacterCard(draft);
		string code = CharacterCardShare.Encode(card);
		Assert.True(CharacterCardShare.TryDecode(code, out CharacterCard? decoded, out ShareCodeError err));
		Assert.Equal(ShareCodeError.None, err);
		Assert.NotNull(decoded);
		Assert.Equal("米洛", decoded!.DisplayName);
		Assert.Contains("植物学者", decoded.Personality);
		Assert.Contains("露水还没干呢", decoded.Speech);
		Assert.Equal(2, decoded.Examples.Count);
	}

	[Fact]
	public void BuildContentPatcherFiles_MergesMultipleDraftsAndEmitsValidSchema()
	{
		CustomNpcDraft first = new()
		{
			NpcId = "Clover",
			DisplayName = "克洛弗",
			Occupation = "面包与甜点师",
			ScheduleTemplate = CustomNpcScheduleTemplate.Shopkeeper,
			Appearance = new CustomNpcAppearance { Age = "Adult", Gender = "Female" },
			Personality = "清晨五点就在揉面的元气甜点师。",
			CanRomance = true
		};
		CustomNpcDraft second = new()
		{
			NpcId = "Pip",
			DisplayName = "皮普",
			Occupation = "民俗记录者",
			ScheduleTemplate = CustomNpcScheduleTemplate.TownWalker,
			Appearance = new CustomNpcAppearance { Age = "Child", Gender = "Male" },
			Personality = "背着速写本到处找故事的小记者。",
			CanRomance = true
		};

		ContentPatcherPackOutput output = CustomNpcStudioRules.BuildContentPatcherFiles(second, new[] { first, second });
		Assert.Equal("assets/AISV_Pip_sprites.png", output.SpriteRelPath);
		Assert.Equal("assets/AISV_Pip_portrait.png", output.PortraitRelPath);
		Assert.Equal("assets/blank.json", output.BlankJsonRelPath);
		Assert.Equal("{}", output.BlankJsonContent);
		Assert.StartsWith(CharacterCardShare.Prefix, output.ShareCode, StringComparison.Ordinal);

		using JsonDocument manifestDoc = JsonDocument.Parse(output.ManifestJson);
		Assert.Equal("AISV.CustomNpcs.Generated", manifestDoc.RootElement.GetProperty("UniqueID").GetString());
		Assert.Equal("Pathoschild.ContentPatcher", manifestDoc.RootElement.GetProperty("ContentPackFor").GetProperty("UniqueID").GetString());

		using JsonDocument contentDoc = JsonDocument.Parse(output.ContentJson);
		Assert.Equal("2.0.0", contentDoc.RootElement.GetProperty("Format").GetString());
		JsonElement changes = contentDoc.RootElement.GetProperty("Changes");
		JsonElement charPatch = changes.EnumerateArray().First(c => c.GetProperty("Target").GetString() == "Data/Characters");
		JsonElement entries = charPatch.GetProperty("Entries");
		Assert.True(entries.TryGetProperty("AISV_Clover", out JsonElement cloverEntry));
		Assert.True(entries.TryGetProperty("AISV_Pip", out JsonElement pipEntry));
		Assert.False(cloverEntry.TryGetProperty("PortraitName", out _));
		Assert.False(pipEntry.TryGetProperty("PortraitName", out _));
		Assert.Equal(JsonValueKind.String, cloverEntry.GetProperty("CanSocialize").ValueKind);
		Assert.Equal("TRUE", cloverEntry.GetProperty("CanSocialize").GetString());
		Assert.True(cloverEntry.GetProperty("CanBeRomanced").GetBoolean());
		Assert.False(pipEntry.GetProperty("CanBeRomanced").GetBoolean());

		JsonElement cloverFields = cloverEntry.GetProperty("CustomFields");
		Assert.Equal("true", cloverFields.GetProperty("AIStardewValley/Managed").GetString());
		Assert.False(string.IsNullOrWhiteSpace(cloverFields.GetProperty("AIStardewValley/Personality").GetString()));
		Assert.False(string.IsNullOrWhiteSpace(cloverFields.GetProperty("AIStardewValley/Appearance").GetString()));
		Assert.False(string.IsNullOrWhiteSpace(cloverFields.GetProperty("AIStardewValley/Lore").GetString()));
		Assert.False(string.IsNullOrWhiteSpace(cloverFields.GetProperty("AIStardewValley/SocialTags").GetString()));
		Assert.False(string.IsNullOrWhiteSpace(cloverFields.GetProperty("AIStardewValley/Credit").GetString()));

		List<JsonElement> changeList = changes.EnumerateArray().ToList();
		foreach (string id in new[] { "AISV_Clover", "AISV_Pip" })
		{
			Assert.Contains(changeList, c => c.GetProperty("Action").GetString() == "Load" && c.GetProperty("Target").GetString() == $"Characters/{id}");
			Assert.Contains(changeList, c => c.GetProperty("Action").GetString() == "Load" && c.GetProperty("Target").GetString() == $"Portraits/{id}");

			foreach (string target in new[] { $"Characters/schedules/{id}", $"Characters/Dialogue/{id}" })
			{
				int loadIdx = changeList.FindIndex(c => c.GetProperty("Action").GetString() == "Load" && c.GetProperty("Target").GetString() == target);
				int editIdx = changeList.FindIndex(c => c.GetProperty("Action").GetString() == "EditData" && c.GetProperty("Target").GetString() == target);
				Assert.True(loadIdx >= 0, $"Missing Load patch for {target}");
				Assert.True(editIdx > loadIdx, $"Load must appear before EditData for {target}");
				Assert.Equal("assets/blank.json", changeList[loadIdx].GetProperty("FromFile").GetString());
			}
		}
	}

	[Fact]
	public void ValidatePngHeader_ChecksExact8ByteSignature()
	{
		byte[] valid = { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0 };
		byte[] shortBytes = { 137, 80, 78, 71 };
		byte[] badMagic = { 137, 80, 78, 72, 13, 10, 26, 10 };

		Assert.True(CustomNpcStudioRules.ValidatePngHeader(valid));
		Assert.False(CustomNpcStudioRules.ValidatePngHeader(null));
		Assert.False(CustomNpcStudioRules.ValidatePngHeader(shortBytes));
		Assert.False(CustomNpcStudioRules.ValidatePngHeader(badMagic));
	}

	[Fact]
	public void OpenApiRegistry_EnforcesCapsDedupSanitizationAndExpiry()
	{
		OpenApiRegistry api = new();

		for (int i = 0; i < OpenApiRegistry.MaxAuctionLots; i++)
		{
			Assert.True(api.RegisterAuctionLot("Mod.Test", $"(O)Item_{i}", $"Lot {i}", 5, "Hint"));
		}
		Assert.False(api.RegisterAuctionLot("Mod.Test", "(O)Item_Overflow", "Overflow", 100));
		Assert.True(api.RegisterAuctionLot("mod.test", "(O)Item_0", "Updated Lot 0", 3));
		IReadOnlyList<AuctionLotEntry> lots = api.GetAuctionLots();
		Assert.Equal(OpenApiRegistry.MaxAuctionLots, lots.Count);
		Assert.Equal("Updated Lot 0", lots[0].Title);
		Assert.Equal(10, lots[0].ReservePrice);

		for (int i = 0; i < OpenApiRegistry.MaxCouncilIssues; i++)
		{
			Assert.True(api.RegisterCouncilIssue("Mod.Test", $"issue_{i}", $"Title {i}", "Summary"));
		}
		Assert.False(api.RegisterCouncilIssue("Mod.Test", "issue_overflow", "Overflow"));
		Assert.True(api.RegisterCouncilIssue("mod.test", "issue_0", "Updated Issue 0", "New Summary"));
		Assert.Equal(OpenApiRegistry.MaxCouncilIssues, api.GetCouncilIssues().Count);

		string dirtyLong = "<script>alert(1)</script>\r\n" + new string('A', 220);
		Assert.True(api.InjectTemporaryContext("Mod.Test", "Robin", dirtyLong, expiresTotalDay: 10));
		Assert.True(api.InjectTemporaryContext("Mod.Test", "robin", "Second note", expiresTotalDay: 15));
		Assert.True(api.InjectTemporaryContext("Mod.Test", "ROBIN", "Third note", expiresTotalDay: 20));
		Assert.False(api.InjectTemporaryContext("Mod.Test", "Robin", "Fourth note", expiresTotalDay: 20));

		IReadOnlyList<TemporaryContextEntry> day10 = api.GetTemporaryContextsFor("Robin", 10);
		Assert.Equal(3, day10.Count);
		Assert.DoesNotContain('<', day10[0].ContextNote);
		Assert.DoesNotContain('>', day10[0].ContextNote);
		Assert.DoesNotContain('\r', day10[0].ContextNote);
		Assert.DoesNotContain('\n', day10[0].ContextNote);
		Assert.True(day10[0].ContextNote.Length <= 180);

		Assert.Equal(1, api.PruneExpired(12));
		Assert.Equal(2, api.GetTemporaryContextsFor("Robin", 12).Count);

		// Verify InjectTemporaryContext with currentTotalDay evicts expired entries before enforcing cap
		Assert.True(api.InjectTemporaryContext("Mod.Test", "Robin", "Third active note", expiresTotalDay: 25, currentTotalDay: 12));
		Assert.False(api.InjectTemporaryContext("Mod.Test", "Robin", "Fourth active note", expiresTotalDay: 26, currentTotalDay: 12));
		Assert.True(api.InjectTemporaryContext("Mod.Test", "Robin", "Evicts day 15", expiresTotalDay: 30, currentTotalDay: 16));
		Assert.Equal(3, api.GetTemporaryContextsFor("Robin", 16).Count);

		// Verify Title sanitization, \u2028/\u2029 stripping, and UTF-16 surrogate boundary truncation
		api.ClearSession();
		Assert.True(api.RegisterAuctionLot("Mod.Test", "(O)CleanTest", "<b>Lot</b>\u0007\u2028Title", 15));
		Assert.Equal("bLot/b Title", api.GetAuctionLots().Last().Title);
		Assert.True(api.RegisterCouncilIssue("Mod.Test", "clean_issue", "<script>Issue</script>\u0008\u2029Name"));
		Assert.Equal("scriptIssue/script Name", api.GetCouncilIssues().Last().Title);

		string surrogateEdge = new string('B', OpenApiRegistry.MaxContextNoteLength - 1) + "\U0001F600";
		Assert.True(api.InjectTemporaryContext("Mod.Test", "Haley", "Line1\u2028Line2\u2029" + surrogateEdge, expiresTotalDay: 50));
		string sanitizedSurrogate = api.GetTemporaryContextsFor("Haley", 1)[0].ContextNote;
		Assert.DoesNotContain('\u2028', sanitizedSurrogate);
		Assert.DoesNotContain('\u2029', sanitizedSurrogate);
		Assert.True(sanitizedSurrogate.Length <= OpenApiRegistry.MaxContextNoteLength);

		string exactSurrogateEdge = new string('C', OpenApiRegistry.MaxContextNoteLength - 1) + "\U0001F600";
		Assert.True(api.InjectTemporaryContext("Mod.Test", "Emily", exactSurrogateEdge, expiresTotalDay: 50));
		string emilyNote = api.GetTemporaryContextsFor("Emily", 1)[0].ContextNote;
		Assert.Equal(OpenApiRegistry.MaxContextNoteLength - 1, emilyNote.Length);
		Assert.False(char.IsHighSurrogate(emilyNote[^1]));

		api.ClearSession();
		Assert.Empty(api.GetAuctionLots());
		Assert.Empty(api.GetCouncilIssues());
		Assert.Empty(api.GetTemporaryContextsFor("Robin", 1));
	}

	[Fact]
	public void Eligibility_ApiOptOutOverridesAllNpcModsAndSelectedPicks()
	{
		const string testNpc = "Module16_ApiOptOutNpc";
		MemoryBackend cache = new();
		OptOutList optOut = new(new HttpClient(new FakeHttp()), cache, new NpcOwnershipScanner(cache, NullLog.Instance), NullLog.Instance);
		ModConfig config = new()
		{
			ModVillagerScope = NpcModActivationMode.SelectedMods,
			ModVillagerPicks = new List<string> { "Author.PartnerPack" }
		};
		NpcEligibility eligibility = new(() => config, optOut, NullLog.Instance);
		eligibility.SetLoadedMods(new[] { "Author.PartnerPack" });
		eligibility.SetOwners(new Dictionary<string, string> { [testNpc] = "Author.PartnerPack" });
		eligibility.SetWorld(new NpcEligibility.World(new HashSet<string> { testNpc }, new HashSet<string>(), new HashSet<string> { testNpc }));

		try
		{
			Assert.True(eligibility.IsEnabled(testNpc));
			Assert.True(OpenApiRegistry.Shared.RegisterNpcOptOut("Author.PartnerPack", testNpc, "Quest cutscene active"));

			Assert.Equal("api_opt_out", eligibility.RejectionReason(testNpc, isVillager: true, isManaged: true, present: true));
			Assert.False(eligibility.IsEnabled(testNpc));

			config.ModVillagerScope = NpcModActivationMode.AllNpcMods;
			Assert.False(eligibility.IsEnabled(testNpc));
			Assert.True(OpenApiRegistry.Shared.IsOptedOut(" " + testNpc.ToLowerInvariant() + "\n", out string reason));
			Assert.Equal("Quest cutscene active", reason);

			eligibility.SetExpelledCheck(null);
			Assert.False(eligibility.IsEnabled(testNpc));
		}
		finally
		{
			OpenApiRegistry.Shared.UnregisterNpcOptOut(testNpc);
		}
	}

	[Fact]
	public void EcosystemCompat_IdentifiesExpansionsAndSkipsRetiredMods()
	{
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion("Skellady.SBVCP"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion(null, "Sunberry Village"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion("Lumisteria.MtVapius"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion(null, "MountVapius"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion("Xun.BV"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion(null, "BaldursVillage"));
		Assert.True(EcosystemCompat.IsActiveCompatibleExpansion("Rafseazz.RSVCP"));

		Assert.True(EcosystemCompat.IsDefaultOptOutExpansion("LemurKat.EastScarp"));
		Assert.False(EcosystemCompat.IsActiveCompatibleExpansion("LemurKat.EastScarp"));

		Assert.True(EcosystemCompat.IsRetiredMod("Author.PasserbyCemetery", null));
		Assert.True(EcosystemCompat.IsRetiredMod(null, "Passerby Cemetery"));
		Assert.True(EcosystemCompat.IsRetiredMod("passerby", null));
		Assert.True(EcosystemCompat.ShouldSkipDiagnosticAlert(null, "[CP] PasserbyCemetery"));
		Assert.Equal(EcosystemPosture.Retired, EcosystemCompat.GetPosture(null, "Passerby Cemetery"));
		Assert.False(EcosystemCompat.IsRetiredMod("Skellady.SBVCP"));
	}

	[Theory]
	[InlineData("#a1b2c3", "#000000", "#A1B2C3")]
	[InlineData("  7a4434 ", "#000000", "#7A4434")]
	[InlineData("#FFF", "#123456", "#123456")]
	[InlineData("#GGGGGG", "#123456", "#123456")]
	[InlineData("", "#C1502E", "#C1502E")]
	[InlineData(null, "#2E55B8", "#2E55B8")]
	public void NormalizeHexColor_SanitizesOrFallsBack(string? raw, string fallback, string expected)
	{
		Assert.Equal(expected, CustomNpcStudioRules.NormalizeHexColor(raw, fallback));
	}

	[Fact]
	public void NormalizeDraft_ClampsVanillaCreatorFieldsAndPreservesChildLock()
	{
		CustomNpcDraft raw = new()
		{
			NpcId = "Kiri",
			DisplayName = "雾里",
			CanRomance = true,
			Appearance = new CustomNpcAppearance
			{
				Gender = "Male",
				Age = "Teen",
				UseVanillaCreator = true,
				VanillaSkin = 99,
				VanillaHair = -5,
				VanillaShirtId = "  \r\n  ",
				VanillaPantsId = "",
				VanillaAccessory = 88,
				VanillaEyeColorHex = "not-a-color",
				VanillaHairColorHex = "33aa55",
				VanillaPantsColorHex = "#12345",
				PortraitMode = "villagertemplate",
				PortraitTemplateNpc = "  Abigail\r\n "
			}
		};

		CustomNpcDraft norm = CustomNpcStudioRules.NormalizeDraft(raw);

		Assert.False(norm.CanRomance);
		Assert.True(norm.Appearance.UseVanillaCreator);
		Assert.Equal("Male", norm.Appearance.Gender);
		Assert.Equal("Teen", norm.Appearance.Age);
		Assert.Equal(23, norm.Appearance.VanillaSkin);
		Assert.Equal(0, norm.Appearance.VanillaHair);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaShirtId, norm.Appearance.VanillaShirtId);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaPantsId, norm.Appearance.VanillaPantsId);
		Assert.Equal(29, norm.Appearance.VanillaAccessory);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaEyeColorHex, norm.Appearance.VanillaEyeColorHex);
		Assert.Equal("#33AA55", norm.Appearance.VanillaHairColorHex);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaPantsColorHex, norm.Appearance.VanillaPantsColorHex);
		Assert.Equal(CustomNpcStudioRules.PortraitModeVillagerTemplate, norm.Appearance.PortraitMode);
		Assert.Equal("Abigail", norm.Appearance.PortraitTemplateNpc);

		// 负值边界验证（-2 钳制为 -1 = 无配饰；无效立绘模式回退 VanillaHead）
		raw.Appearance.VanillaSkin = -3;
		raw.Appearance.VanillaHair = 50000;
		raw.Appearance.VanillaAccessory = -9;
		raw.Appearance.PortraitMode = "UnknownMode";
		CustomNpcDraft norm2 = CustomNpcStudioRules.NormalizeDraft(raw);
		Assert.Equal(0, norm2.Appearance.VanillaSkin);
		Assert.Equal(CustomNpcStudioRules.MaxVanillaHairIndex, norm2.Appearance.VanillaHair);
		Assert.Equal(-1, norm2.Appearance.VanillaAccessory);
		Assert.Equal(CustomNpcStudioRules.PortraitModeVanillaHead, norm2.Appearance.PortraitMode);
	}

	[Fact]
	public void VanillaAppearance_JsonRoundTripAndLegacyDeserializationWork()
	{
		CustomNpcDraft starter = CustomNpcStudioRules.CreateStarterDraft();
		starter.Appearance.VanillaSkin = 4;
		starter.Appearance.VanillaHair = 23;
		starter.Appearance.VanillaShirtId = "1042";
		starter.Appearance.VanillaPantsId = "2";
		starter.Appearance.VanillaAccessory = 11;
		starter.Appearance.VanillaEyeColorHex = "#3A72B8";
		starter.Appearance.VanillaHairColorHex = "#D49B4B";
		starter.Appearance.VanillaPantsColorHex = "#485E3C";
		starter.Appearance.PortraitMode = CustomNpcStudioRules.PortraitModeVillagerTemplate;
		starter.Appearance.PortraitTemplateNpc = "Leah";

		string json = JsonSerializer.Serialize(starter);
		CustomNpcDraft? restored = JsonSerializer.Deserialize<CustomNpcDraft>(json);
		Assert.NotNull(restored);
		CustomNpcDraft norm = CustomNpcStudioRules.NormalizeDraft(restored);

		Assert.True(norm.Appearance.UseVanillaCreator);
		Assert.Equal("Female", norm.Appearance.Gender);
		Assert.Equal(4, norm.Appearance.VanillaSkin);
		Assert.Equal(23, norm.Appearance.VanillaHair);
		Assert.Equal("1042", norm.Appearance.VanillaShirtId);
		Assert.Equal("2", norm.Appearance.VanillaPantsId);
		Assert.Equal(11, norm.Appearance.VanillaAccessory);
		Assert.Equal("#3A72B8", norm.Appearance.VanillaEyeColorHex);
		Assert.Equal("#D49B4B", norm.Appearance.VanillaHairColorHex);
		Assert.Equal("#485E3C", norm.Appearance.VanillaPantsColorHex);
		Assert.Equal(CustomNpcStudioRules.PortraitModeVillagerTemplate, norm.Appearance.PortraitMode);
		Assert.Equal("Leah", norm.Appearance.PortraitTemplateNpc);

		// 旧版草稿 JSON（不含新原版字段）反序列化后自动补齐合法原版默认值
		const string legacyJson = """
			{
			  "NpcId": "AISV_Legacy",
			  "DisplayName": "旧档邻居",
			  "Appearance": {
			    "SkinToneIndex": 2,
			    "HairStyleIndex": 3,
			    "Gender": "Male",
			    "Age": "Adult"
			  },
			  "CanRomance": true
			}
			""";
		CustomNpcDraft? legacy = JsonSerializer.Deserialize<CustomNpcDraft>(legacyJson);
		Assert.NotNull(legacy);
		CustomNpcDraft legacyNorm = CustomNpcStudioRules.NormalizeDraft(legacy);
		Assert.True(legacyNorm.Appearance.UseVanillaCreator);
		Assert.Equal("Male", legacyNorm.Appearance.Gender);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaShirtId, legacyNorm.Appearance.VanillaShirtId);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaPantsId, legacyNorm.Appearance.VanillaPantsId);
		Assert.Equal(-1, legacyNorm.Appearance.VanillaAccessory);
		Assert.Equal(CustomNpcStudioRules.DefaultVanillaEyeColorHex, legacyNorm.Appearance.VanillaEyeColorHex);
		Assert.Equal(CustomNpcStudioRules.PortraitModeVanillaHead, legacyNorm.Appearance.PortraitMode);

		// CP 内容包与角色卡导出兼容
		CharacterCard card = CustomNpcStudioRules.BuildCharacterCard(norm);
		Assert.Contains("女性", card.Appearance);
		Assert.Contains("1042", card.Appearance);
		ContentPatcherPackOutput pack = CustomNpcStudioRules.BuildContentPatcherFiles(norm);
		Assert.Equal("assets/AISV_Mira_sprites.png", pack.SpriteRelPath);
		Assert.Equal("assets/AISV_Mira_portrait.png", pack.PortraitRelPath);
	}

	[Fact]
	public void CreateStarterDraft_ProducesValidCoordinatedVanillaFemaleDraft()
	{
		CustomNpcDraft mira = CustomNpcStudioRules.NormalizeDraft(CustomNpcStudioRules.CreateStarterDraft());
		Assert.Equal("AISV_Mira", mira.NpcId);
		Assert.Equal("Female", mira.Appearance.Gender);
		Assert.Equal("Adult", mira.Appearance.Age);
		Assert.True(mira.Appearance.UseVanillaCreator);
		Assert.True(mira.CanRomance);
		Assert.Equal(-1, mira.Appearance.VanillaAccessory);
		Assert.Empty(mira.LovedGiftIds);
		Assert.Equal("", CustomNpcWorldPackBuilder.MatchGiftTastePresetKey(mira.LovedGiftIds));
		Assert.DoesNotContain("168", mira.DislikedGiftIds);
		Assert.True(CustomNpcStudioRules.TryParseHexColor(mira.Appearance.VanillaEyeColorHex, out _, out _, out _));
		Assert.True(CustomNpcStudioRules.TryParseHexColor(mira.Appearance.VanillaHairColorHex, out _, out _, out _));
		Assert.True(CustomNpcStudioRules.TryParseHexColor(mira.Appearance.VanillaPantsColorHex, out _, out _, out _));
	}

	[Fact]
	public void StudioShareCode_EncodeAndTryDecodeStudio_RoundTripsAndStripsMaliciousPaths()
	{
		CustomNpcDraft draft = CustomNpcStudioRules.CreateStarterDraft();
		draft.NpcId = "AISV_Lark";
		draft.DisplayName = "云雀";
		draft.Occupation = "宝石与矿洞探险家";
		draft.BirthSeason = "fall";
		draft.BirthDay = 19;
		draft.SpouseRoomStyle = "starry";
		draft.SpousePatioStyle = "tea";
		draft.Role = CustomNpcRole.Adventurer;
		draft.LovedGiftIds = new List<string> { "(O)72", "60", "64" };
		draft.DislikedGiftIds = new List<string> { "(O)167", "330" };
		draft.InitialBonds = new List<CustomNpcBondLink>
		{
			new() { NpcName = "Abigail", RelationType = "Friend" },
			new() { NpcName = "Marlon", RelationType = "Mentor" }
		};
		draft.Appearance.CustomSpritePngPath = @"\\evil-server\share\sprite.png";
		draft.Appearance.CustomPortraitPngPath = @"C:\Windows\System32\secret.png";
		draft.CustomSpriteBaseName = "local_sprite.png";
		draft.CustomPortraitBaseName = "local_portrait.png";

		CharacterCard card = CustomNpcStudioRules.BuildCharacterCard(draft);
		Assert.True(CharacterCardShare.TryEncodeStudio(card, draft, out string code, out ShareCodeError encErr));
		Assert.Equal(ShareCodeError.None, encErr);
		Assert.StartsWith(CharacterCardShare.Prefix, code, StringComparison.Ordinal);

		// 调用方草稿不被编码过程破坏
		Assert.Equal(@"\\evil-server\share\sprite.png", draft.Appearance.CustomSpritePngPath);

		// 向后兼容旧版 TryDecode
		Assert.True(CharacterCardShare.TryDecode(code, out CharacterCard? legacyCard, out ShareCodeError legacyErr));
		Assert.Equal(ShareCodeError.None, legacyErr);
		Assert.NotNull(legacyCard);
		Assert.Equal("云雀", legacyCard!.DisplayName);

		// 工坊完整解码：保留外观与生活设定，同时彻底清除本地路径
		Assert.True(CharacterCardShare.TryDecodeStudio(code, out CharacterCard? decCard, out CustomNpcDraft? decDraft, out bool hasStudio, out ShareCodeError decErr));
		Assert.Equal(ShareCodeError.None, decErr);
		Assert.True(hasStudio);
		Assert.NotNull(decCard);
		Assert.NotNull(decDraft);
		Assert.Equal("AISV_Lark", decDraft!.NpcId);
		Assert.Equal("fall", decDraft.BirthSeason);
		Assert.Equal(19, decDraft.BirthDay);
		Assert.Equal("starry", decDraft.SpouseRoomStyle);
		Assert.Equal("tea", decDraft.SpousePatioStyle);
		Assert.Equal(CustomNpcRole.Adventurer, decDraft.Role);
		Assert.Equal(new[] { "72", "60", "64" }, decDraft.LovedGiftIds);
		Assert.Equal(new[] { "167", "330" }, decDraft.DislikedGiftIds);
		Assert.Equal(2, decDraft.InitialBonds.Count);
		Assert.Equal("", decDraft.Appearance.CustomSpritePngPath);
		Assert.Equal("", decDraft.Appearance.CustomPortraitPngPath);
		Assert.Equal("", decDraft.CustomSpriteBaseName);
		Assert.Equal("", decDraft.CustomPortraitBaseName);
	}

	[Fact]
	public void StudioShareCode_MaliciousRawStudioPayload_IsSanitizedOnDecode()
	{
		const string maliciousJson = """
			{
			  "DisplayName": "小调皮",
			  "Personality": "好奇心很强的镇上孩子",
			  "Appearance": "",
			  "Lore": "",
			  "SocialTags": "探险",
			  "Speech": "",
			  "Examples": [],
			  "studio": {
			    "NpcId": "AISV_Inject",
			    "DisplayName": "小调皮",
			    "BirthSeason": "monsoon",
			    "BirthDay": 99,
			    "SpouseRoomStyle": "../../etc/passwd",
			    "SpousePatioStyle": "blank_slot",
			    "Role": 999,
			    "CanRomance": true,
			    "LovedGiftIds": ["(O)395", "614/hack", "bad id", "../72", "Book_Speed"],
			    "DislikedGiftIds": ["(O)167", "395", "bad/slash"],
			    "InitialBonds": [
			      { "NpcName": "AISV_Inject", "RelationType": "Friend" },
			      { "NpcName": "Robin", "RelationType": "Mentor" },
			      { "NpcName": "Linus", "RelationType": "UnknownRel" },
			      { "NpcName": "Sam", "RelationType": "Sibling" }
			    ],
			    "CustomSpriteBaseName": "evil.png",
			    "CustomPortraitBaseName": "evil2.png",
			    "Appearance": {
			      "Age": "Child",
			      "Gender": "Female",
			      "CustomSpritePngPath": "C:/secret/a.png",
			      "CustomPortraitPngPath": "\\\\unc\\b.png"
			    }
			  }
			}
			""";

		string craftedCode = BuildRawShareCode(maliciousJson);
		Assert.True(CharacterCardShare.TryDecodeStudio(craftedCode, out CharacterCard? card, out CustomNpcDraft? draft, out bool hasStudio, out ShareCodeError err));
		Assert.Equal(ShareCodeError.None, err);
		Assert.True(hasStudio);
		Assert.NotNull(card);
		Assert.NotNull(draft);

		// 所有本地路径强制清空
		Assert.Equal("", draft!.Appearance.CustomSpritePngPath);
		Assert.Equal("", draft.Appearance.CustomPortraitPngPath);
		Assert.Equal("", draft.CustomSpriteBaseName);
		Assert.Equal("", draft.CustomPortraitBaseName);
		// 儿童锁、枚举/样式白名单、生日钳位
		Assert.False(draft.CanRomance);
		Assert.Equal("spring", draft.BirthSeason);
		Assert.Equal(28, draft.BirthDay);
		Assert.Equal("cozy", draft.SpouseRoomStyle);
		Assert.Equal("garden", draft.SpousePatioStyle);
		Assert.Equal(CustomNpcRole.Resident, draft.Role);
		// 礼物 ID 净化：剥离 (O)，拒绝斜杠/空格/路径穿越，且不喜欢列表不重复最爱
		Assert.Equal(new[] { "395", "Book_Speed" }, draft.LovedGiftIds);
		Assert.Equal(new[] { "167" }, draft.DislikedGiftIds);
		// 亲友净化：剔除自指，最多 2 条，非法关系类型回退 Friend
		Assert.Equal(2, draft.InitialBonds.Count);
		Assert.Equal("Robin", draft.InitialBonds[0].NpcName);
		Assert.Equal("Mentor", draft.InitialBonds[0].RelationType);
		Assert.Equal("Linus", draft.InitialBonds[1].NpcName);
		Assert.Equal("Friend", draft.InitialBonds[1].RelationType);
	}

	[Fact]
	public void StudioShareCode_LegacyCodeWithoutStudioBlock_SynthesizesSafeStarterDraft()
	{
		CharacterCard oldCard = new()
		{
			DisplayName = "林小雨",
			Personality = "温柔的雨季画家，喜欢写生。",
			Lore = "从小城搬到鹈鹕镇画风景。",
			SocialTags = "风景画师、温柔细腻、安静",
			Speech = "轻声细语",
			Examples = new List<string> { "雨滴打在水洼上真好看。" }
		};
		string legacyCode = CharacterCardShare.Encode(oldCard);

		Assert.True(CharacterCardShare.TryDecodeStudio(legacyCode, out CharacterCard? card, out CustomNpcDraft? draft, out bool hasStudio, out ShareCodeError err));
		Assert.Equal(ShareCodeError.None, err);
		Assert.False(hasStudio);
		Assert.NotNull(card);
		Assert.NotNull(draft);
		Assert.Equal("林小雨", draft!.DisplayName);
		Assert.Contains("画家", draft.Personality);
		Assert.Equal("风景画师", draft.Occupation);
		Assert.Equal("", draft.Appearance.CustomSpritePngPath);
		Assert.Equal("", draft.Appearance.CustomPortraitPngPath);

		// 旧版儿童人设卡合成草稿自动启用儿童锁
		CharacterCard childCard = new()
		{
			DisplayName = "小豆子",
			Personality = "八岁的小学生，天天跟着文森特抓虫子。"
		};
		Assert.True(CharacterCardShare.TryDecodeStudio(CharacterCardShare.Encode(childCard), out _, out CustomNpcDraft? childDraft, out bool childHasStudio, out _));
		Assert.False(childHasStudio);
		Assert.Equal("Child", childDraft!.Appearance.Age);
		Assert.False(childDraft.CanRomance);
	}

	[Fact]
	public void StudioShareCode_OversizedPayload_ReturnsTooLarge()
	{
		CharacterCard hugeCard = new()
		{
			DisplayName = "Oversized",
			Personality = new string('A', CharacterCardShare.MaxDecompressedBytes + 1024)
		};
		CustomNpcDraft draft = CustomNpcStudioRules.CreateStarterDraft();

		Assert.False(CharacterCardShare.TryEncodeStudio(hugeCard, draft, out string code, out ShareCodeError err));
		Assert.Equal(ShareCodeError.TooLarge, err);
		Assert.Equal("", code);

		string viaOut = CharacterCardShare.EncodeStudio(hugeCard, draft, out ShareCodeError err2);
		Assert.Equal(ShareCodeError.TooLarge, err2);
		Assert.Equal("", viaOut);
	}

	[Fact]
	public void BuildContentPatcherFiles_EmitsFullSdv16WorldMarriageGiftAndCustomFields()
	{
		CustomNpcDraft resident = new()
		{
			NpcId = "AISV_Clara",
			DisplayName = "克拉拉",
			Occupation = "草药与植物学者",
			ScheduleTemplate = CustomNpcScheduleTemplate.ForestScholar,
			Appearance = new CustomNpcAppearance { Age = "Adult", Gender = "Female" },
			Traits = new List<string> { "温柔细腻", "好奇心强" },
			Catchphrase = "山风吹过/带来花香",
			Personality = "温和细心的植物学者。",
			CanRomance = true,
			BirthSeason = "summer",
			BirthDay = 12,
			SpouseRoomStyle = "botanist",
			SpousePatioStyle = "art",
			Role = CustomNpcRole.Resident,
			LovedGiftIds = new List<string> { "(O)395", "(O)614", "Book_Speed", "bad/id" },
			DislikedGiftIds = new List<string> { "(O)167", "330" },
			InitialBonds = new List<CustomNpcBondLink>
			{
				new() { NpcName = "Leah", RelationType = "Friend" },
				new() { NpcName = "AISV_Clara", RelationType = "Rival" }
			}
		};
		CustomNpcDraft visitor = new()
		{
			NpcId = "AISV_Vance",
			DisplayName = "万斯",
			Occupation = "矿洞探险家",
			ScheduleTemplate = CustomNpcScheduleTemplate.HarborAngler,
			Appearance = new CustomNpcAppearance { Age = "Adult", Gender = "Male" },
			CanRomance = true,
			Role = CustomNpcRole.WeekendVisitor,
			BirthSeason = "winter",
			BirthDay = 22,
			SpouseRoomStyle = "music",
			SpousePatioStyle = "workout"
		};

		HashSet<string> noDance = new(StringComparer.OrdinalIgnoreCase) { "AISV_Vance" };
		ContentPatcherPackOutput output = CustomNpcStudioRules.BuildContentPatcherFiles(resident, new[] { resident, visitor }, noDance);

		using JsonDocument doc = JsonDocument.Parse(output.ContentJson);
		List<JsonElement> changes = doc.RootElement.GetProperty("Changes").EnumerateArray().ToList();

		// 1. Data/Characters
		JsonElement charsPatch = changes.First(c => c.GetProperty("Target").GetString() == "Data/Characters");
		JsonElement clara = charsPatch.GetProperty("Entries").GetProperty("AISV_Clara");
		JsonElement vance = charsPatch.GetProperty("Entries").GetProperty("AISV_Vance");

		Assert.Equal("AISV_Clara", clara.GetProperty("TextureName").GetString());
		Assert.Equal(4, clara.GetProperty("KissSpriteIndex").GetInt32());
		Assert.True(clara.GetProperty("KissSpriteFacingRight").GetBoolean());
		Assert.Equal("summer", clara.GetProperty("BirthSeason").GetString());
		Assert.Equal(12, clara.GetProperty("BirthDay").GetInt32());
		Assert.Equal("AlwaysShown", clara.GetProperty("Calendar").GetString());
		Assert.Equal("UnknownUntilMet", clara.GetProperty("SocialTab").GetString());
		Assert.Equal("TRUE", clara.GetProperty("CanVisitIsland").GetString());
		Assert.True(clara.GetProperty("FlowerDanceCanDance").GetBoolean());
		Assert.False(vance.GetProperty("FlowerDanceCanDance").GetBoolean());
		Assert.Equal("true", clara.GetProperty("WinterStarParticipant").GetString());
		Assert.Equal("false", vance.GetProperty("WinterStarParticipant").GetString());

		// SpouseRoom & SpousePatio
		JsonElement claraRoom = clara.GetProperty("SpouseRoom");
		Assert.Equal("spouseRooms", claraRoom.GetProperty("MapAsset").GetString());
		Assert.Equal(6, claraRoom.GetProperty("MapSourceRect").GetProperty("Width").GetInt32());
		Assert.Equal(9, claraRoom.GetProperty("MapSourceRect").GetProperty("Height").GetInt32());

		JsonElement claraPatio = clara.GetProperty("SpousePatio");
		Assert.Equal("spousePatios", claraPatio.GetProperty("MapAsset").GetString());
		Assert.Equal(4, claraPatio.GetProperty("MapSourceRect").GetProperty("Width").GetInt32());
		Assert.Equal(4, claraPatio.GetProperty("MapSourceRect").GetProperty("Height").GetInt32());

		// FriendsAndFamily（已过滤自指）
		JsonElement ff = clara.GetProperty("FriendsAndFamily");
		Assert.True(ff.TryGetProperty("Leah", out _));
		Assert.False(ff.TryGetProperty("AISV_Clara", out _));

		// CustomFields 全字段
		JsonElement cf = clara.GetProperty("CustomFields");
		Assert.Equal("true", cf.GetProperty("AIStardewValley/Managed").GetString());
		Assert.Equal("草药与植物学者", cf.GetProperty("AIStardewValley/Occupation").GetString());
		Assert.Equal("Resident", cf.GetProperty("AIStardewValley/Role").GetString());
		Assert.Contains("温柔细腻", cf.GetProperty("AIStardewValley/Traits").GetString());
		Assert.Contains("forage", cf.GetProperty("AIStardewValley/Skills").GetString());
		Assert.Equal("summer", cf.GetProperty("AIStardewValley/BirthSeason").GetString());
		Assert.Equal("12", cf.GetProperty("AIStardewValley/BirthDay").GetString());

		// 2. 婚后日程：全部 5 套模板都含 marriage_Mon/Wed/Fri/Sat/Sun 且均以 2200 bed 结尾（不含 BusStop）
		foreach (CustomNpcScheduleTemplate tpl in Enum.GetValues<CustomNpcScheduleTemplate>())
		{
			Dictionary<string, string> sched = CustomNpcStudioRules.BuildScheduleEntries(tpl);
			foreach (string key in new[] { "marriage_Mon", "marriage_Wed", "marriage_Fri", "marriage_Sat", "marriage_Sun" })
			{
				Assert.True(sched.ContainsKey(key), $"Missing {key} in {tpl}");
				Assert.EndsWith("2200 bed", sched[key], StringComparison.Ordinal);
				Assert.DoesNotContain("BusStop", sched[key], StringComparison.OrdinalIgnoreCase);
			}
		}

		// 3. 花束/求婚/婚后/订婚对话
		JsonElement dlgPatch = changes.First(c => c.GetProperty("Action").GetString() == "EditData" && c.GetProperty("Target").GetString() == "Characters/Dialogue/AISV_Clara");
		JsonElement dlgEntries = dlgPatch.GetProperty("Entries");
		foreach (string k in new[]
		{
			"AcceptBouquet", "RejectBouquet_NotFriends", "RejectBouquet_Divorced",
			"RejectMermaidPendant_NotDatable", "RejectMermaidPendant_NotFriends", "RejectMermaidPendant_NeedHouseUpgrade"
		})
		{
			Assert.True(dlgEntries.TryGetProperty(k, out JsonElement v) && !string.IsNullOrWhiteSpace(v.GetString()), $"Missing dialogue key {k}");
		}

		int marriageLoadIdx = changes.FindIndex(c => c.GetProperty("Action").GetString() == "Load" && c.GetProperty("Target").GetString() == "Characters/Dialogue/MarriageDialogueAISV_Clara");
		int marriageEditIdx = changes.FindIndex(c => c.GetProperty("Action").GetString() == "EditData" && c.GetProperty("Target").GetString() == "Characters/Dialogue/MarriageDialogueAISV_Clara");
		Assert.True(marriageLoadIdx >= 0 && marriageEditIdx > marriageLoadIdx);
		JsonElement mdEntries = changes[marriageEditIdx].GetProperty("Entries");
		foreach (string k in new[]
		{
			"Rainy_Day_0", "Rainy_Day_1", "Rainy_Day_2", "Rainy_Night_0", "Rainy_Night_1", "Rainy_Night_2",
			"Indoor_Day_0", "Indoor_Day_1", "Indoor_Day_2", "Indoor_Night_0", "Indoor_Night_1", "Indoor_Night_2",
			"Outdoor_0", "Outdoor_1", "Outdoor_2", "Good_0", "Good_1", "Good_2", "Neutral_0", "Neutral_1", "Neutral_2",
			"funLeave_AISV_Clara", "funReturn_AISV_Clara", "patio_AISV_Clara"
		})
		{
			Assert.True(mdEntries.TryGetProperty(k, out JsonElement mv) && !string.IsNullOrWhiteSpace(mv.GetString()), $"Missing marriage dialogue {k}");
		}

		JsonElement engPatch = changes.First(c => c.GetProperty("Target").GetString() == "Data/EngagementDialogue");
		Assert.True(engPatch.GetProperty("Entries").TryGetProperty("AISV_Clara0", out _));
		Assert.True(engPatch.GetProperty("Entries").TryGetProperty("AISV_Clara1", out _));

		// 4. Data/NPCGiftTastes：标准 10 段 `/`-分隔，严禁 (O) 前缀，台词已剥离 `/`
		JsonElement giftPatch = changes.First(c => c.GetProperty("Target").GetString() == "Data/NPCGiftTastes");
		string claraTaste = giftPatch.GetProperty("Entries").GetProperty("AISV_Clara").GetString()!;
		Assert.DoesNotContain("(O)", claraTaste, StringComparison.OrdinalIgnoreCase);
		string[] segments = claraTaste.Split('/');
		Assert.Equal(10, segments.Length);
		Assert.Contains("395", segments[1]);
		Assert.Contains("614", segments[1]);
		Assert.Contains("Book_Speed", segments[1]);
		Assert.DoesNotContain("bad", segments[1]);
		Assert.Contains("167", segments[5]);
		Assert.Contains("330", segments[5]);
	}

	[Fact]
	public void BuildContentPatcherFiles_EmitsAll8FestivalsWith8DistinctSpotsAndTextOps()
	{
		List<CustomNpcDraft> eight = new();
		for (int i = 0; i < 8; i++)
		{
			eight.Add(new CustomNpcDraft
			{
				NpcId = $"AISV_FestNpc{i}",
				DisplayName = $"节庆居民{i}",
				Appearance = new CustomNpcAppearance { Age = "Adult", Gender = i % 2 == 0 ? "Female" : "Male" },
				CanRomance = true
			});
		}

		ContentPatcherPackOutput output = CustomNpcStudioRules.BuildContentPatcherFiles(eight);
		using JsonDocument doc = JsonDocument.Parse(output.ContentJson);
		List<JsonElement> changes = doc.RootElement.GetProperty("Changes").EnumerateArray().ToList();

		string[] all8 = { "spring13", "spring24", "summer11", "summer28", "fall16", "fall27", "winter8", "winter25" };
		HashSet<string> withMain = new(StringComparer.OrdinalIgnoreCase) { "spring13", "spring24", "summer11", "winter8" };

		foreach (string fest in all8)
		{
			JsonElement patch = changes.First(c => c.GetProperty("Action").GetString() == "EditData" && c.GetProperty("Target").GetString() == $"Data/Festivals/{fest}");
			JsonElement entries = patch.GetProperty("Entries");
			for (int i = 0; i < 8; i++)
			{
				string id = $"AISV_FestNpc{i}";
				Assert.True(entries.TryGetProperty(id, out _));
				Assert.True(entries.TryGetProperty($"{id}_y2", out _));
				Assert.True(entries.TryGetProperty($"{id}_spouse", out _));
			}

			List<JsonElement> ops = patch.GetProperty("TextOperations").EnumerateArray().ToList();
			Assert.All(ops, op =>
			{
				Assert.Equal("Append", op.GetProperty("Operation").GetString());
				Assert.Equal("/", op.GetProperty("Delimiter").GetString());
			});

			List<string> setupCoords = ops
				.Where(op => op.GetProperty("Target")[1].GetString() == "Set-Up_additionalCharacters")
				.Select(op =>
				{
					string[] parts = op.GetProperty("Value").GetString()!.Split(' ');
					Assert.Equal(4, parts.Length);
					return $"{parts[1]},{parts[2]}";
				})
				.ToList();
			Assert.Equal(8, setupCoords.Count);
			Assert.Equal(8, setupCoords.Distinct().Count());
			Assert.Equal(8, ops.Count(op => op.GetProperty("Target")[1].GetString() == "Set-Up_additionalCharacters_y2"));

			if (withMain.Contains(fest))
			{
				Assert.Equal(8, ops.Count(op => op.GetProperty("Target")[1].GetString() == "MainEvent_additionalCharacters"));
				Assert.Equal(8, ops.Count(op => op.GetProperty("Target")[1].GetString() == "MainEvent_additionalCharacters_y2"));
			}
		}
	}

	[Fact]
	public void BuildContentPatcherFiles_EmptyDraftList_ProducesValidEmptyChangesArray()
	{
		ContentPatcherPackOutput output = CustomNpcStudioRules.BuildContentPatcherFiles(Array.Empty<CustomNpcDraft>());

		using JsonDocument manifestDoc = JsonDocument.Parse(output.ManifestJson);
		Assert.Equal(CustomNpcStudioRules.GeneratedPackUniqueId, manifestDoc.RootElement.GetProperty("UniqueID").GetString());

		using JsonDocument contentDoc = JsonDocument.Parse(output.ContentJson);
		Assert.Equal("2.0.0", contentDoc.RootElement.GetProperty("Format").GetString());
		Assert.Equal(JsonValueKind.Array, contentDoc.RootElement.GetProperty("Changes").ValueKind);
		Assert.Equal(0, contentDoc.RootElement.GetProperty("Changes").GetArrayLength());
		Assert.Equal("", output.ShareCode);
	}

	[Fact]
	public void SpouseRoomAndPatioStyles_AllSixResolveToVerifiedVanillaNonBlankRects()
	{
		HashSet<string> roomCoords = new();
		foreach (string style in CustomNpcStudioRules.ValidSpouseRoomStyles)
		{
			TileRect r = CustomNpcWorldPackBuilder.ResolveSpouseRoomRect(style);
			Assert.Equal(6, r.Width);
			Assert.Equal(9, r.Height);
			Assert.True(r.X % 6 == 0 && r.Y % 9 == 0);
			Assert.True(roomCoords.Add($"{r.X},{r.Y}"));
			Assert.False(string.IsNullOrWhiteSpace(CustomNpcWorldPackBuilder.SpouseRoomStyleTitle(style)));
		}

		HashSet<string> patioCoords = new();
		foreach (string style in CustomNpcStudioRules.ValidSpousePatioStyles)
		{
			TileRect p = CustomNpcWorldPackBuilder.ResolveSpousePatioRect(style);
			Assert.Equal(4, p.Width);
			Assert.Equal(4, p.Height);
			Assert.True(p.X % 4 == 0 && p.Y % 4 == 0);
			// 避开 Maps/spousePatios 的空白槽位 (8,8) 与 (12,8)
			Assert.False(p.Y == 8 && p.X >= 8);
			Assert.True(patioCoords.Add($"{p.X},{p.Y}"));
			Assert.False(string.IsNullOrWhiteSpace(CustomNpcWorldPackBuilder.SpousePatioStyleTitle(style)));
		}

		Assert.Equal(6, CustomNpcWorldPackBuilder.GiftTastePresets.Count);
		foreach (GiftTastePreset preset in CustomNpcWorldPackBuilder.GiftTastePresets)
		{
			Assert.False(string.IsNullOrWhiteSpace(preset.Label));
			Assert.NotEmpty(preset.LovedIds);
			Assert.All(preset.LovedIds, id =>
			{
				Assert.DoesNotContain("(O)", id, StringComparison.OrdinalIgnoreCase);
				Assert.Matches("^[A-Za-z0-9_-]+$", id);
			});
		}
	}

	[Theory]
	[InlineData("AISV_Mira", "love", 4, "$u", 3)]
	[InlineData("AISV_Mira", "shy", 4, "$u", 3)]
	[InlineData("AISV_Mira", "sad", 4, "$s", 2)]
	[InlineData("AISV_Mira", "happy", 4, "$h", 1)]
	[InlineData("AISV_Mira", "neutral", 4, "", 0)]
	[InlineData("AISV_Mira", "love", 6, "$l", 4)]
	[InlineData("AISV_Mira", "shy", 6, "$l", 4)]
	[InlineData("AISV_Mira", "love", 3, "$h", 1)]
	[InlineData("AISV_Mira", "shy", 1, "", 0)]
	public void PortraitCommandFor_Clamps4TileLoveAndShyToBlushSlot3(string npc, string emotion, int tiles, string expectedCmd, int expectedIdx)
	{
		string cmd = Emotion.PortraitCommandFor(npc, emotion, tiles);
		Assert.Equal(expectedCmd, cmd);
		Assert.Equal(expectedIdx, Emotion.PortraitIndex(cmd));
	}

	[Fact]
	public void BuildGiftTasteLine_DeduplicatesDislikedAndHatedAndStarterAutoMatches()
	{
		// 起手草稿默认自动匹配（LovedGiftIds 为空），不预占 flowers 偏好包且不与 hated 重复 168
		CustomNpcDraft starter = CustomNpcStudioRules.NormalizeDraft(CustomNpcStudioRules.CreateStarterDraft());
		Assert.Empty(starter.LovedGiftIds);
		string starterLine = CustomNpcWorldPackBuilder.BuildGiftTasteLine(starter);
		string[] starterSegs = starterLine.Split('/');
		Assert.Equal(10, starterSegs.Length);

		string[] sLoved = starterSegs[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] sLiked = starterSegs[3].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] sDisliked = starterSegs[5].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] sHated = starterSegs[7].Split(' ', StringSplitOptions.RemoveEmptyEntries);

		Assert.Contains("591", sLoved);
		Assert.DoesNotContain("168", sDisliked);
		Assert.Contains("168", sHated);
		Assert.Contains("172", sHated);
		AssertNoGiftOverlap(sLoved, sLiked, sDisliked, sHated);

		// 全部 6 套预设礼物包的默认 DislikedIds 都不含 168
		foreach (GiftTastePreset preset in CustomNpcWorldPackBuilder.GiftTastePresets)
		{
			Assert.DoesNotContain("168", preset.DislikedIds);
		}

		// 若草稿显式将 168 放入 DislikedGiftIds，BuildGiftTasteLine 必须从 hated 中剔除 168 防止双档冲突
		CustomNpcDraft explicitOverlap = new()
		{
			NpcId = "AISV_Dedup",
			DisplayName = "测试去重",
			LovedGiftIds = new List<string> { "395", "614" },
			DislikedGiftIds = new List<string> { "167", "168", "330" }
		};
		string[] customSegs = CustomNpcWorldPackBuilder.BuildGiftTasteLine(CustomNpcStudioRules.NormalizeDraft(explicitOverlap)).Split('/');
		Assert.Equal(10, customSegs.Length);

		string[] cLoved = customSegs[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] cLiked = customSegs[3].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] cDisliked = customSegs[5].Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] cHated = customSegs[7].Split(' ', StringSplitOptions.RemoveEmptyEntries);

		Assert.Contains("168", cDisliked);
		Assert.DoesNotContain("168", cHated);
		Assert.Contains("172", cHated);
		AssertNoGiftOverlap(cLoved, cLiked, cDisliked, cHated);
	}

	[Fact]
	public void DefaultHomeSpot_MatchesCharacterEntryHomeForAllScheduleTemplates()
	{
		foreach (CustomNpcScheduleTemplate tpl in Enum.GetValues<CustomNpcScheduleTemplate>())
		{
			(string loc, int x, int y) = CustomNpcStudioRules.DefaultHomeSpot(tpl);
			Assert.False(string.IsNullOrWhiteSpace(loc));
			Assert.True(x > 0 && y > 0);

			CustomNpcDraft draft = CustomNpcStudioRules.NormalizeDraft(new CustomNpcDraft
			{
				NpcId = $"AISV_Home_{tpl}",
				DisplayName = "居所测试",
				ScheduleTemplate = tpl
			});
			ContentPatcherPackOutput pack = CustomNpcStudioRules.BuildContentPatcherFiles(draft);
			using JsonDocument doc = JsonDocument.Parse(pack.ContentJson);
			JsonElement charPatch = doc.RootElement.GetProperty("Changes").EnumerateArray()
				.First(c => c.GetProperty("Target").GetString() == "Data/Characters");
			JsonElement home = charPatch.GetProperty("Entries").GetProperty(draft.NpcId).GetProperty("Home")[0];
			Assert.Equal(loc, home.GetProperty("Location").GetString());
			Assert.Equal(x, home.GetProperty("Tile").GetProperty("X").GetInt32());
			Assert.Equal(y, home.GetProperty("Tile").GetProperty("Y").GetInt32());
		}
	}

	private static void AssertNoGiftOverlap(params string[][] buckets)
	{
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		foreach (string[] bucket in buckets)
		{
			foreach (string id in bucket)
			{
				Assert.True(seen.Add(id), $"Gift item ID '{id}' appeared in multiple gift taste buckets.");
			}
		}
	}

	private static string BuildRawShareCode(string rawJson)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(rawJson);
		byte[] gz;
		using (MemoryStream ms = new())
		{
			using (GZipStream zip = new(ms, CompressionLevel.Optimal, leaveOpen: true))
			{
				zip.Write(bytes, 0, bytes.Length);
			}
			gz = ms.ToArray();
		}
		string payload = Convert.ToBase64String(gz).Replace('+', '-').Replace('/', '_').TrimEnd('=');
		ushort crc = CharacterCardShare.Crc16CcittFalse(Encoding.UTF8.GetBytes(payload));
		return $"{CharacterCardShare.Prefix}{payload}.{crc:X4}";
	}
}
