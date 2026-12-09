using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Dialogue;
using AISV.Core.Family;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class Module12FamilyTests
{
	[Fact]
	public void SelectSpecialtyDeterministicallyMapsAllFourSpecialties()
	{
		KidGrowth farmKid = new()
		{
			Plays = 10,
			Chats = 3,
			Traits = new List<string> { "clingy", "lively" }
		};
		KidGrowth anglerKid = new()
		{
			Plays = 0,
			Chats = 4,
			Traits = new List<string> { "quiet" }
		};
		KidGrowth scholarKid = new()
		{
			ClassesWatched = 5,
			Chats = 4,
			Traits = new List<string> { "curious" }
		};
		KidGrowth explorerKid = new()
		{
			Runaways = 4,
			FoundSlow = 2,
			Traits = new List<string> { "independent", "mischievous" }
		};

		Assert.Equal(KidSpecialties.FarmHelper, KidSpecialties.SelectSpecialty(farmKid));
		Assert.Equal(KidSpecialties.Angler, KidSpecialties.SelectSpecialty(anglerKid));
		Assert.Equal(KidSpecialties.MuseumScholar, KidSpecialties.SelectSpecialty(scholarKid));
		Assert.Equal(KidSpecialties.ForestExplorer, KidSpecialties.SelectSpecialty(explorerKid));

		// Deterministic across repeated calls and via GrowthRules
		Assert.Equal(KidSpecialties.SelectSpecialty(farmKid), GrowthRules.SelectSpecialty(farmKid));
		Assert.Equal(KidSpecialties.SelectSpecialty(anglerKid), GrowthRules.SelectSpecialty(anglerKid));
		Assert.Equal(KidSpecialties.SelectSpecialty(scholarKid), GrowthRules.SelectSpecialty(scholarKid));
		Assert.Equal(KidSpecialties.SelectSpecialty(explorerKid), GrowthRules.SelectSpecialty(explorerKid));

		foreach (string spec in KidSpecialties.All)
		{
			Assert.False(string.IsNullOrWhiteSpace(GrowthRules.SpecialtyLabel(spec)));
			Assert.False(string.IsNullOrWhiteSpace(GrowthRules.SpecialtyPropKind(spec)));
		}
		Assert.Equal("", GrowthRules.SpecialtyLabel("unknown"));
		Assert.Equal("", GrowthRules.SpecialtyPropKind("unknown"));
	}

	[Fact]
	public void KidGrowthV1JsonDeserializationIsBackwardCompatible()
	{
		const string v1Json = """
		{
			"schema": 1,
			"data": {
				"1_Leo": {
					"Seen": "teen",
					"Since": 180,
					"Chats": 12,
					"Plays": 7,
					"Gifts": 3,
					"Runaways": 1,
					"FoundQuick": 1,
					"FoundSlow": 0,
					"ClassesWatched": 4,
					"Classes": 15,
					"LastChatDay": 179,
					"Persona": "喜欢跟着家人干农活的少年",
					"Traits": ["lively", "curious"]
				}
			}
		}
		""";

		MemoryBackend backend = new();
		backend.Write(GrowthBook.Path, v1Json);
		DocumentStore store = new(backend);
		GrowthBook book = new(() => store);
		KidGrowth? loaded = book.Find("1_Leo");

		Assert.NotNull(loaded);
		Assert.Equal(KidStages.Teen, loaded!.Seen);
		Assert.Equal(180, loaded.Since);
		Assert.Equal(12, loaded.Chats);
		Assert.Equal("", loaded.Specialty);
		Assert.Equal(-1, loaded.SpecialtyDay);
		Assert.Equal(-1, loaded.LastOutingDay);
		Assert.Equal("", loaded.LastPtaSeason);
		Assert.Equal(0, loaded.OutingCount);
		Assert.Equal(0, loaded.PtaCount);
		Assert.NotNull(loaded.JournalNotes);
		Assert.Empty(loaded.JournalNotes);

		// Explicit nulls in JSON are safely coalesced to non-null defaults.
		KidGrowth? nullFields = JsonSerializer.Deserialize<KidGrowth>(
			"{\"Seen\":null,\"Persona\":null,\"Specialty\":null,\"LastPtaSeason\":null,\"JournalNotes\":null,\"Traits\":null}");
		Assert.NotNull(nullFields);
		Assert.Equal(KidStages.Toddler, nullFields!.Seen);
		Assert.Equal("", nullFields.Persona);
		Assert.Equal("", nullFields.Specialty);
		Assert.Equal("", nullFields.LastPtaSeason);
		Assert.NotNull(nullFields.JournalNotes);
		Assert.Empty(nullFields.JournalNotes);
		Assert.NotNull(nullFields.Traits);
		Assert.Empty(nullFields.Traits);
	}

	[Fact]
	public void SelectSpecialtyHandlesNullAndEmptyKidGrowthDeterministically()
	{
		Assert.Equal(KidSpecialties.FarmHelper, KidSpecialties.SelectSpecialty(null));
		Assert.Equal(KidSpecialties.FarmHelper, GrowthRules.SelectSpecialty(null));

		// Empty KidGrowth has 0 chats/plays so quiet trait dominates -> Angler.
		KidGrowth empty = new();
		Assert.Equal(KidSpecialties.Angler, KidSpecialties.SelectSpecialty(empty));
		Assert.Equal(KidSpecialties.Angler, GrowthRules.SelectSpecialty(empty));
	}

	[Fact]
	public void FamilyLifeBookHandlesExplicitNullJsonFieldsAndNullEntriesSafely()
	{
		FamilyLifeBook? book = JsonSerializer.Deserialize<FamilyLifeBook>(
			"{\"KnownFurnitureIds\":null,\"KnownPetIds\":null,\"Milestones\":null,\"PetAlerts\":null}");
		Assert.NotNull(book);
		Assert.NotNull(book!.KnownFurnitureIds);
		Assert.NotNull(book.KnownPetIds);
		Assert.NotNull(book.Milestones);
		Assert.NotNull(book.PetAlerts);
		Assert.Empty(book.KnownFurnitureIds);
		Assert.Empty(book.KnownPetIds);
		Assert.Empty(book.Milestones);
		Assert.Empty(book.PetAlerts);

		FamilyMilestone? milestoneNulls = JsonSerializer.Deserialize<FamilyMilestone>(
			"{\"Id\":null,\"Kind\":null,\"Title\":null,\"Summary\":null,\"Actor\":null,\"PolaroidId\":null}");
		Assert.NotNull(milestoneNulls);
		Assert.Equal("", milestoneNulls!.Id);
		Assert.Equal("", milestoneNulls.Kind);
		Assert.Equal("", milestoneNulls.Title);
		Assert.Equal("", milestoneNulls.Summary);
		Assert.Equal("", milestoneNulls.Actor);
		Assert.Equal("", milestoneNulls.PolaroidId);

		PetAlertEntry? alertNulls = JsonSerializer.Deserialize<PetAlertEntry>(
			"{\"PetName\":null,\"Kind\":null,\"Text\":null}");
		Assert.NotNull(alertNulls);
		Assert.Equal("", alertNulls!.PetName);
		Assert.Equal("", alertNulls.Kind);
		Assert.Equal("", alertNulls.Text);

		Assert.False(book.AddMilestone(null));
		Assert.False(book.AddPetAlert(null));
		Assert.Empty(book.Milestones);
		Assert.Empty(book.PetAlerts);
	}

	[Fact]
	public void FamilyLifeBookDedupesMilestonesCapsListsNewestFirstAndPersists()
	{
		MemoryBackend backend = new();
		DocumentStore store = new(backend);
		FamilyLifeBook book = store.Get(FamilyLifeBook.Path, FamilyLifeBook.Doc);

		Assert.Equal(-1, book.LastWelcomeHomeDay);
		Assert.Equal(-1, book.LastDinnerDay);
		Assert.Empty(book.KnownFurnitureIds);
		Assert.Empty(book.KnownPetIds);

		// Non-empty Id dedupes case-insensitively
		Assert.True(book.AddMilestone(new FamilyMilestone { Id = "PTA:Y2_spring", Kind = FamilyMilestoneKinds.Pta, Day = 10, Title = "第一条" }));
		Assert.False(book.AddMilestone(new FamilyMilestone { Id = "pta:y2_spring", Kind = FamilyMilestoneKinds.Pta, Day = 11, Title = "重复" }));

		// Empty Id is allowed without dedupe
		Assert.True(book.AddMilestone(new FamilyMilestone { Id = "", Kind = FamilyMilestoneKinds.Outing, Day = 12, Title = "无ID-1" }));
		Assert.True(book.AddMilestone(new FamilyMilestone { Id = "", Kind = FamilyMilestoneKinds.Outing, Day = 13, Title = "无ID-2" }));

		// Fill past cap of 60 and verify newest-first truncation
		for (int i = 0; i < 65; i++)
		{
			book.AddMilestone(new FamilyMilestone { Id = $"m:{i}", Kind = FamilyMilestoneKinds.Specialty, Day = 20 + i, Title = $"M{i}" });
		}
		Assert.Equal(FamilyLifeBook.MaxMilestones, book.Milestones.Count);
		Assert.Equal("m:64", book.Milestones[0].Id);
		Assert.Equal("m:5", book.Milestones[^1].Id);

		// PetAlerts cap (20) and newest-first
		Assert.False(book.AddPetAlert(new PetAlertEntry { Day = 1, Time = 800, PetName = "Miso", Kind = "nap", Text = "   " }));
		for (int i = 0; i < 25; i++)
		{
			Assert.True(book.AddPetAlert(new PetAlertEntry { Day = 10 + i, Time = 900, PetName = "Miso", Kind = "bark", Text = $"Alert {i}" }));
		}
		Assert.Equal(FamilyLifeBook.MaxPetAlerts, book.PetAlerts.Count);
		Assert.Equal("Alert 24", book.PetAlerts[0].Text);
		Assert.Equal("Alert 5", book.PetAlerts[^1].Text);

		store.MarkDirty(FamilyLifeBook.Path);
		Assert.Equal(1, store.Commit());

		DocumentStore reloaded = new(backend);
		FamilyLifeBook roundTrip = reloaded.Get(FamilyLifeBook.Path, FamilyLifeBook.Doc);
		Assert.Equal(FamilyLifeBook.MaxMilestones, roundTrip.Milestones.Count);
		Assert.Equal(FamilyLifeBook.MaxPetAlerts, roundTrip.PetAlerts.Count);
		Assert.Equal("m:64", roundTrip.Milestones[0].Id);
		Assert.Equal("Alert 24", roundTrip.PetAlerts[0].Text);
	}

	[Fact]
	public void ChildDialogueInjectsSpecialtyWhenPresentAndOmitsWhenEmpty()
	{
		ChildContext withSpecialty = new()
		{
			Key = "1_Mira",
			Name = "Mira",
			Boy = false,
			StageId = KidStages.Teen,
			Stage = GrowthRules.StageText(KidStages.Teen),
			ParentName = "小麦",
			ParentRole = "妈妈",
			Traits = new[] { "independent" },
			Specialty = KidSpecialties.ForestExplorer,
			Day = 250
		};

		string personaWith = ChildPrompts.Persona(withSpecialty);
		string systemWith = ChildPrompts.System(withSpecialty, new List<ChildTurn>(), opening: true);
		Assert.Contains("森林探险家", personaWith);
		Assert.Contains("森林探险家", systemWith);

		ChildContext withoutSpecialty = new()
		{
			Key = "1_Leo",
			Name = "Leo",
			Boy = true,
			StageId = KidStages.School,
			Stage = GrowthRules.StageText(KidStages.School),
			ParentName = "小麦",
			ParentRole = "妈妈",
			Traits = new[] { "curious" },
			Day = 120
		};
		string personaWithout = ChildPrompts.Persona(withoutSpecialty);
		Assert.DoesNotContain("兴趣特长", personaWithout);
	}
}
