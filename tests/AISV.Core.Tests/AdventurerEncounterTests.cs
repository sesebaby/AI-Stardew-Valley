using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Companions;
using AISV.Core.Config;
using Xunit;

namespace AISV.Core.Tests;

public sealed class AdventurerEncounterTests
{
	[Fact]
	public void ClassifyLocationIdentifiesMinesSkullCavernVolcanoWoodsForestAndExclusions()
	{
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation(null, 0));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("", 0));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("Town", 0));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("Farm", 0));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("Mine", 0));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("UndergroundMine1", 1));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("UndergroundMine4", 4));
		Assert.Equal(EncounterLocationKind.None, AdventurerEncounterRules.ClassifyLocation("VolcanoDungeon0", 0));

		Assert.Equal(EncounterLocationKind.MineShaft, AdventurerEncounterRules.ClassifyLocation("UndergroundMine5", 5));
		Assert.Equal(EncounterLocationKind.MineShaft, AdventurerEncounterRules.ClassifyLocation("UndergroundMine45", 0));
		Assert.Equal(EncounterLocationKind.MineShaft, AdventurerEncounterRules.ClassifyLocation("UndergroundMine120", 120));
		Assert.Equal(EncounterLocationKind.MineShaft, AdventurerEncounterRules.ClassifyLocation("UndergroundMine77377", 77377));
		Assert.Equal(EncounterLocationKind.MineShaft, AdventurerEncounterRules.ClassifyLocation("MineShaft", 25));

		Assert.Equal(EncounterLocationKind.SkullCavern, AdventurerEncounterRules.ClassifyLocation("UndergroundMine121", 121));
		Assert.Equal(EncounterLocationKind.SkullCavern, AdventurerEncounterRules.ClassifyLocation("UndergroundMine150", 0));
		Assert.Equal(EncounterLocationKind.SkullCavern, AdventurerEncounterRules.ClassifyLocation("SkullCavern", 0));

		Assert.Equal(EncounterLocationKind.VolcanoDungeon, AdventurerEncounterRules.ClassifyLocation("VolcanoDungeon1", 0));
		Assert.Equal(EncounterLocationKind.VolcanoDungeon, AdventurerEncounterRules.ClassifyLocation("VolcanoDungeon7", 0));
		Assert.Equal(EncounterLocationKind.VolcanoDungeon, AdventurerEncounterRules.ClassifyLocation("VolcanoDungeon", 0));

		Assert.Equal(EncounterLocationKind.Woods, AdventurerEncounterRules.ClassifyLocation("Woods", 0));
		Assert.Equal(EncounterLocationKind.Forest, AdventurerEncounterRules.ClassifyLocation("Forest", 0));
	}

	[Fact]
	public void ShouldTriggerEncounterEnforcesCooldownActiveGuardDeterminismAndRates()
	{
		Assert.False(AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.None, 42, "AISV_Kael", false, false));
		Assert.False(AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.Woods, 42, "AISV_Kael", alreadyEncounteredToday: true, hasActiveEncounter: false));
		Assert.False(AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.Woods, 42, "AISV_Kael", alreadyEncounteredToday: false, hasActiveEncounter: true));
		Assert.False(AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.Woods, 42, "", alreadyEncounteredToday: false, hasActiveEncounter: false));

		EncounterDecision cooldown = AdventurerEncounterRules.EvaluateEncounter(EncounterLocationKind.MineShaft, 42, "AISV_Kael", true, false);
		Assert.False(cooldown.ShouldSpawn);
		Assert.Equal("daily_cooldown", cooldown.Reason);
		Assert.Equal(35, cooldown.ChancePercent);

		EncounterDecision active = AdventurerEncounterRules.EvaluateEncounter(EncounterLocationKind.Woods, 42, "AISV_Kael", false, true);
		Assert.False(active.ShouldSpawn);
		Assert.Equal("active_encounter", active.Reason);
		Assert.Equal(45, active.ChancePercent);

		bool first = AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.MineShaft, 1337, "AISV_Kael", false, false);
		bool second = AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.MineShaft, 1337, "AISV_Kael", false, false);
		Assert.Equal(first, second);

		int mineHits = 0;
		int woodsHits = 0;
		int forestHits = 0;
		for (int s = 0; s < 1000; s++)
		{
			if (AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.MineShaft, s, "AISV_Kael", false, false))
			{
				mineHits++;
			}
			if (AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.Woods, s, "AISV_Kael", false, false))
			{
				woodsHits++;
			}
			if (AdventurerEncounterRules.ShouldTriggerEncounter(EncounterLocationKind.Forest, s, "AISV_Kael", false, false))
			{
				forestHits++;
			}
		}

		Assert.InRange(woodsHits, 380, 520);
		Assert.InRange(mineHits, 280, 420);
		Assert.InRange(forestHits, 190, 310);
		Assert.True(woodsHits > mineHits);
		Assert.True(mineHits > forestHits);
	}

	[Fact]
	public void BuildEncounterLootGeneratesRealItemsWithHeartFreeAndPaidRules()
	{
		Assert.Empty(AdventurerEncounterRules.BuildEncounterLoot(EncounterLocationKind.None, 0, 5, 1));

		EncounterLocationKind[] kinds =
		{
			EncounterLocationKind.MineShaft,
			EncounterLocationKind.SkullCavern,
			EncounterLocationKind.VolcanoDungeon,
			EncounterLocationKind.Woods,
			EncounterLocationKind.Forest
		};

		foreach (EncounterLocationKind kind in kinds)
		{
			int level = kind == EncounterLocationKind.SkullCavern ? 135 : kind == EncounterLocationKind.MineShaft ? 55 : 0;
			IReadOnlyList<EncounterLootOffer> freeOffers = AdventurerEncounterRules.BuildEncounterLoot(kind, level, hearts: 4, seed: 2026);
			IReadOnlyList<EncounterLootOffer> paidOffers = AdventurerEncounterRules.BuildEncounterLoot(kind, level, hearts: 3, seed: 2026);

			Assert.InRange(freeOffers.Count, 2, 3);
			Assert.Equal(freeOffers.Count, freeOffers.Select(x => x.QualifiedItemId).Distinct().Count());
			Assert.All(freeOffers, o =>
			{
				Assert.StartsWith("(O)", o.QualifiedItemId);
				Assert.True(o.Stack >= 1);
				Assert.True(o.Free);
				Assert.Equal(0, o.Price);
			});

			Assert.Equal(freeOffers.Count, paidOffers.Count);
			Assert.All(paidOffers, o =>
			{
				Assert.StartsWith("(O)", o.QualifiedItemId);
				Assert.True(o.Stack >= 1);
				Assert.False(o.Free);
				Assert.True(o.Price >= 25);
			});

			// Deterministic for identical parameters
			IReadOnlyList<EncounterLootOffer> repeat = AdventurerEncounterRules.BuildEncounterLoot(kind, level, hearts: 4, seed: 2026);
			Assert.Equal(freeOffers, repeat);
		}

		// Depth-specific loot verification
		HashSet<string> skullPool = Enumerable.Range(0, 30)
			.SelectMany(s => AdventurerEncounterRules.BuildEncounterLoot(EncounterLocationKind.SkullCavern, 140, 2, s))
			.Select(o => o.QualifiedItemId)
			.ToHashSet();
		Assert.Contains("(O)386", skullPool); // Iridium Ore
		Assert.Contains("(O)749", skullPool); // Omni Geode

		HashSet<string> woodsPool = Enumerable.Range(0, 30)
			.SelectMany(s => AdventurerEncounterRules.BuildEncounterLoot(EncounterLocationKind.Woods, 0, 5, s))
			.Select(o => o.QualifiedItemId)
			.ToHashSet();
		Assert.Contains("(O)709", woodsPool); // Hardwood
		Assert.Contains("(O)422", woodsPool); // Purple Mushroom
	}

	[Fact]
	public void PickAmbientLineAndLocationLabelReturnVariedLocalizedText()
	{
		EncounterLocationKind[] kinds =
		{
			EncounterLocationKind.MineShaft,
			EncounterLocationKind.SkullCavern,
			EncounterLocationKind.VolcanoDungeon,
			EncounterLocationKind.Woods,
			EncounterLocationKind.Forest
		};

		foreach (EncounterLocationKind kind in kinds)
		{
			Assert.False(string.IsNullOrWhiteSpace(AdventurerEncounterRules.LocationLabel(kind)));
			HashSet<string> idleLines = Enumerable.Range(0, 40)
				.Select(s => AdventurerEncounterRules.PickAmbientLine(kind, inCombat: false, s))
				.ToHashSet();
			Assert.Equal(3, idleLines.Count);
			Assert.All(idleLines, l => Assert.False(string.IsNullOrWhiteSpace(l)));
		}

		HashSet<string> combatLines = Enumerable.Range(0, 40)
			.Select(s => AdventurerEncounterRules.PickAmbientLine(EncounterLocationKind.MineShaft, inCombat: true, s))
			.ToHashSet();
		Assert.Equal(3, combatLines.Count);
		Assert.Equal("", AdventurerEncounterRules.LocationLabel(EncounterLocationKind.None));
	}

	[Fact]
	public void ModConfigEnablesCustomNpcAdventurerByDefault()
	{
		ModConfig cfg = new ModConfig().Normalize();
		Assert.True(cfg.CustomNpcAdventurerOn);
	}
}
