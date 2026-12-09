using System;
using System.Collections.Generic;
using System.IO;
using AISV.Core.Store;
using Xunit;

namespace AISV.Core.Tests;

public sealed class ItemTagClassifierTests
{
	private static string RepoRoot()
	{
		DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AISV.sln")))
		{
			dir = dir.Parent;
		}
		return dir!.FullName;
	}

	[Theory]
	[InlineData("vegetable_item", Goods.Vegetable)]
	[InlineData("fruit_item", Goods.Fruit)]
	[InlineData("flower_item", Goods.Flower)]
	[InlineData("fish_ocean", Goods.Fish)]
	[InlineData("fish_river", Goods.Fish)]
	[InlineData("fish_lake_pond", Goods.Fish)]
	[InlineData("fish_legendary", Goods.Fish)]
	[InlineData("egg_item", Goods.Animal)]
	[InlineData("large_egg_item", Goods.Animal)]
	[InlineData("milk_item", Goods.Animal)]
	[InlineData("large_milk_item", Goods.Animal)]
	[InlineData("truffle_item", Goods.Animal)]
	[InlineData("dairy_item", Goods.Animal)]
	[InlineData("cheese_item", Goods.Artisan)]
	[InlineData("mayo_item", Goods.Artisan)]
	[InlineData("honey_item", Goods.Artisan)]
	[InlineData("wine_item", Goods.Artisan)]
	[InlineData("juice_item", Goods.Artisan)]
	[InlineData("jelly_item", Goods.Artisan)]
	[InlineData("pickles_item", Goods.Artisan)]
	[InlineData("artisan_item", Goods.Artisan)]
	[InlineData("syrup_item", Goods.Artisan)]
	[InlineData("jam_item", Goods.Artisan)]
	[InlineData("dried_fruit_item", Goods.Artisan)]
	[InlineData("fermented_item", Goods.Artisan)]
	[InlineData("flour_item", Goods.Artisan)]
	[InlineData("oil_item", Goods.Artisan)]
	[InlineData("cooking_item", Goods.Food)]
	[InlineData("baked_goods_item", Goods.Food)]
	[InlineData("pastry_item", Goods.Food)]
	[InlineData("candy_item", Goods.Food)]
	[InlineData("tea_item", Goods.Food)]
	[InlineData("coffee_item", Goods.Food)]
	[InlineData("forage_item", Goods.Forage)]
	[InlineData("mushroom_item", Goods.Forage)]
	[InlineData("herb_item", Goods.Forage)]
	[InlineData("nut_item", Goods.Forage)]
	[InlineData("citrus_item", Goods.Fruit)]
	[InlineData("berry_item", Goods.Fruit)]
	[InlineData("melon_item", Goods.Fruit)]
	[InlineData("gem_item", Goods.Mineral)]
	[InlineData("mineral_item", Goods.Mineral)]
	[InlineData("geode_mineral_item", Goods.Mineral)]
	[InlineData("copper_bar", Goods.Mineral)]
	[InlineData("iron_bar", Goods.Mineral)]
	[InlineData("gold_bar", Goods.Mineral)]
	[InlineData("iridium_bar", Goods.Mineral)]
	[InlineData("radioactive_bar", Goods.Mineral)]
	[InlineData("refined_quartz", Goods.Mineral)]
	[InlineData("artifact_item", Goods.Artifact)]
	[InlineData("ancient_relic_item", Goods.Artifact)]
	[InlineData("fossil_item", Goods.Artifact)]
	public void Layer1MatchesExactVanillaAndModTagsEvenWithZeroCategory(string tag, string expectedGroup)
	{
		var classifier = new ItemTagClassifier();
		(string group, string layer) = classifier.ClassifyWithSource(new[] { tag }, category: 0);
		Assert.Equal(expectedGroup, group);
		Assert.Equal(ItemTagClassifier.LayerContextTag, layer);
	}

	[Theory]
	[InlineData("wildflour_lavender_syrup", Goods.Artisan)]
	[InlineData("cornucopia_pastry_tart", Goods.Food)]
	[InlineData("artisan_truffle_butter", Goods.Artisan)]
	[InlineData("flower_tulip", Goods.Flower)]
	[InlineData("floral_bouquet_spring", Goods.Flower)]
	[InlineData("root_crop_daikon", Goods.Vegetable)]
	[InlineData("veggie_turnip", Goods.Vegetable)]
	[InlineData("citrus_yuzu", Goods.Fruit)]
	[InlineData("atelier_soap_lavender", Goods.Artisan)]
	[InlineData("rsv_mountain_herb", Goods.Forage)]
	[InlineData("sve_ancient_fossil", Goods.Artifact)]
	[InlineData("gold_bar", Goods.Mineral)]
	[InlineData("metal_bar_gold", Goods.Mineral)]
	[InlineData("mod_metal_bar_bronze", Goods.Mineral)]
	[InlineData("FLOWER_TULIP", Goods.Flower)]
	public void Layer1MatchesModPrefixAndSegmentTagsCaseInsensitively(string tag, string expectedGroup)
	{
		var classifier = new ItemTagClassifier();
		(string group, string layer) = classifier.ClassifyWithSource(new[] { "color_white", tag }, category: 0);
		Assert.Equal(expectedGroup, group);
		Assert.Equal(ItemTagClassifier.LayerContextTag, layer);
	}

	[Fact]
	public void Layer1IgnoresNegatedAndInternalAisvTagsAndAvoidsSubstringFalsePositives()
	{
		var classifier = new ItemTagClassifier();

		// Negated and internal aisv_* tags must not trigger Layer 1
		(string group1, string layer1) = classifier.ClassifyWithSource(
			new[] { "!vegetable_item", "aisv_flower_item", "aisv_fish_ocean" },
			category: -79);
		Assert.Equal(Goods.Fruit, group1);
		Assert.Equal(ItemTagClassifier.LayerCategory, layer1);

		// Substrings inside unrelated words (scale -> ale, barrel -> bar) and modded food bars must not match
		(string group2, string layer2) = classifier.ClassifyWithSource(
			new[] { "scale_item", "barrel_item", "female_npc", "chocolate_bar", "granola_bar", "mod_chocolate_bar" },
			category: 0);
		Assert.Equal(Goods.General, group2);
		Assert.Equal(ItemTagClassifier.LayerFallback, layer2);
	}

	[Fact]
	public void FastPathsPreserveRuleOrderPrecedenceAcrossCollectionTypes()
	{
		var classifier = new ItemTagClassifier();

		string[][] precedenceCases =
		{
			// Exact match beats earlier prefix/stem tag
			new[] { "flower_tulip", "vegetable_item" },
			// Earlier prefix rule (root_crop_ before ore_) wins regardless of tag order
			new[] { "ore_iron", "root_crop_daikon" },
			// Any prefix match (flower_) beats earlier stem match (wildflour_lavender_syrup)
			new[] { "wildflour_lavender_syrup", "flower_tulip" },
			// Earlier stem rule (root_crop before ore) wins regardless of tag order
			new[] { "mod_ore_tin", "mod_root_crop_yam" }
		};
		string[] expected = { Goods.Vegetable, Goods.Vegetable, Goods.Flower, Goods.Vegetable };

		for (int i = 0; i < precedenceCases.Length; i++)
		{
			string[] arrayTags = precedenceCases[i];
			var hashSetTags = new HashSet<string>(arrayTags);
			var listTags = new List<string>(arrayTags);
			var queueTags = new Queue<string>(arrayTags);

			Assert.Equal(expected[i], classifier.Classify(arrayTags, 0));
			Assert.Equal(expected[i], classifier.Classify(hashSetTags, 0));
			Assert.Equal(expected[i], classifier.Classify(listTags, 0));
			Assert.Equal(expected[i], classifier.Classify(queueTags, 0));
		}
	}

	[Fact]
	public void Layer2FallsBackToCategoryAndArtifactFlagWhenTagsAreEmptyOrUnknown()
	{
		var classifier = new ItemTagClassifier();

		Assert.Equal((Goods.Vegetable, ItemTagClassifier.LayerCategory),
			classifier.ClassifyWithSource(Array.Empty<string>(), -75));
		Assert.Equal((Goods.Fish, ItemTagClassifier.LayerCategory),
			classifier.ClassifyWithSource(null, -4));
		Assert.Equal((Goods.Artifact, ItemTagClassifier.LayerCategory),
			classifier.ClassifyWithSource(new[] { "unmapped_custom_tag" }, 0, isArtifact: true));
	}

	[Fact]
	public void Layer3FallsBackToGeneralWhenTagsAndCategoryDoNotMatch()
	{
		var classifier = new ItemTagClassifier();

		(string group, string layer) = classifier.ClassifyWithSource(new[] { "color_blue" }, category: -999, isArtifact: false);
		Assert.Equal(Goods.General, group);
		Assert.Equal(ItemTagClassifier.LayerFallback, layer);
		Assert.Equal(Goods.General, classifier.Classify(null, 0));
	}

	[Fact]
	public void CustomJsonHotReloadOverridesRulesAndResetRestoresDefaults()
	{
		var classifier = new ItemTagClassifier();
		const string customJson = """
		{
		  "version": 1,
		  "exact": [
		    { "tag": "custom_magic_orb", "group": "artifact" },
		    { "tag": "vegetable_item", "group": "food" }
		  ],
		  "prefix": [
		    { "prefix": "custom_gem_", "group": "mineral" },
		    { "prefix": "custom_", "group": "forage" }
		  ]
		}
		""";

		Assert.True(classifier.TryLoadFromJson(customJson, out string? error), error);
		Assert.Null(error);

		// Exact override works
		Assert.Equal(Goods.Artifact, classifier.Classify(new[] { "custom_magic_orb" }, 0));
		Assert.Equal(Goods.Food, classifier.Classify(new[] { "vegetable_item" }, 0));
		// Prefix rule order: custom_gem_ appears before custom_
		Assert.Equal(Goods.Mineral, classifier.Classify(new[] { "custom_gem_ruby" }, 0));
		Assert.Equal(Goods.Forage, classifier.Classify(new[] { "custom_leaf" }, 0));

		classifier.ResetToDefaults();
		Assert.Equal(Goods.Vegetable, classifier.Classify(new[] { "vegetable_item" }, 0));
		Assert.Equal(Goods.General, classifier.Classify(new[] { "custom_magic_orb" }, 0));
	}

	[Theory]
	[InlineData("")]
	[InlineData("{ not valid json")]
	[InlineData("[]")]
	[InlineData("{\"version\": 2, \"exact\": []}")]
	[InlineData("{\"version\": 1}")]
	[InlineData("{\"version\": 1, \"exact\": [{\"tag\": \"foo\", \"group\": \"invalid_group\"}]}")]
	[InlineData("{\"version\": 1, \"prefix\": [{\"prefix\": \"\", \"group\": \"food\"}]}")]
	public void InvalidJsonDoesNotCorruptExistingRules(string badJson)
	{
		var classifier = new ItemTagClassifier();
		Assert.True(classifier.TryLoadFromJson(
			"{\"version\":1,\"exact\":[{\"tag\":\"special_cheese\",\"group\":\"artisan\"}],\"prefix\":[]}",
			out _));

		Assert.False(classifier.TryLoadFromJson(badJson, out string? error));
		Assert.False(string.IsNullOrWhiteSpace(error));

		// Existing snapshot remains intact
		Assert.Equal(Goods.Artisan, classifier.Classify(new[] { "special_cheese" }, 0));
	}

	[Fact]
	public void MissingFileDoesNotCorruptExistingRulesAndLoadFromFileIsSafe()
	{
		var classifier = new ItemTagClassifier();
		string missing = Path.Combine(Path.GetTempPath(), "aisv_missing_rules_" + Guid.NewGuid().ToString("N") + ".json");

		Assert.False(classifier.TryLoadFromFile(missing, out string? error));
		Assert.False(string.IsNullOrWhiteSpace(error));

		// LoadFromFile should not throw on missing path and defaults still work
		classifier.LoadFromFile(missing);
		Assert.Equal(Goods.Vegetable, classifier.Classify(new[] { "vegetable_item" }, 0));
	}

	[Fact]
	public void ShippedSupermarketTagRulesJsonParsesCleanlyAndCoversCoreTags()
	{
		string path = Path.Combine(RepoRoot(), "src", "AISV.Mod", "assets", "store", "supermarket_tag_rules.json");
		Assert.True(File.Exists(path), $"Expected rules file at {path}");

		var classifier = new ItemTagClassifier();
		// Clear defaults first by loading minimal snapshot, then load shipped file to prove it supplies everything
		Assert.True(classifier.TryLoadFromJson("{\"version\":1,\"exact\":[],\"prefix\":[]}", out _));
		Assert.Equal(Goods.General, classifier.Classify(new[] { "vegetable_item" }, 0));

		Assert.True(classifier.TryLoadFromFile(path, out string? error), error);
		Assert.Null(error);

		Assert.Equal(Goods.Vegetable, classifier.Classify(new[] { "vegetable_item" }, 0));
		Assert.Equal(Goods.Artisan, classifier.Classify(new[] { "wildflour_lavender_syrup" }, 0));
		Assert.Equal(Goods.Food, classifier.Classify(new[] { "cornucopia_pastry_tart" }, 0));
		Assert.Equal(Goods.Artisan, classifier.Classify(new[] { "artisan_truffle_butter" }, 0));
		Assert.Equal(Goods.Flower, classifier.Classify(new[] { "flower_tulip" }, 0));
		Assert.Equal(Goods.Artifact, classifier.Classify(new[] { "ancient_relic_item" }, 0));
		Assert.Equal(Goods.Mineral, classifier.Classify(new[] { "geode_mineral_item" }, 0));
		Assert.Equal(Goods.Mineral, classifier.Classify(new[] { "copper_bar" }, 0));
		Assert.Equal(Goods.Mineral, classifier.Classify(new[] { "metal_bar_gold" }, 0));
		Assert.Equal(Goods.General, classifier.Classify(new[] { "chocolate_bar" }, 0));
		Assert.Equal(Goods.General, classifier.Classify(new[] { "granola_bar" }, 0));
		Assert.Equal(Goods.Forage, classifier.Classify(new[] { "herb_item" }, 0));
		Assert.Equal(Goods.Animal, classifier.Classify(new[] { "dairy_item" }, 0));
	}
}
