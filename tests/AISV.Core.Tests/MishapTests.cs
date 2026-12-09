using System.Collections.Generic;
using System.Linq;
using AISV.Core.Awareness;
using AISV.Core.Group;
using Xunit;

namespace AISV.Core.Tests;

public class MishapTests
{
	[Theory]
	[InlineData("trash", "Town", "", true)]
	[InlineData("sleep_outside", "Forest", "", true)]
	[InlineData("bomb", "Farm", "", true)]
	[InlineData("bomb", "Mine", "", false)]
	[InlineData("bomb", "FarmHouse", "", false)]
	[InlineData("bomb", "FarmCave", "", false)]
	[InlineData("gift", "Town", "liked", false)]
	[InlineData("gift", "Town", "disliked", true)]
	[InlineData("gift", "Town", "hated", true)]
	[InlineData("kiss", "Town", "", false)]
	public void OnlyEmbarrassingThingsCount(string type, string place, string taste, bool counts)
	{
		Assert.Equal(counts, MishapRules.Counts(type, place, taste));
	}

	[Fact]
	public void TrashNeedsWitnessesPassOutIsPublic()
	{
		MishapLog log = new MishapLog();
		MishapRules.Add(log, new Mishap { Day = 9, Type = "trash" }, 9);
		MishapRules.Add(log, new Mishap { Day = 9, Type = "sleep_outside" }, 9);
		IReadOnlyList<Tease> today = MishapRules.Today(log, 10);
		Assert.Single(today);
		Assert.True(today[0].Everyone);
		Assert.Empty(MishapRules.Today(log, 11));
	}

	[Fact]
	public void DislikedGiftNeedsTwoDaysHatedNeedsOne()
	{
		MishapLog log = new MishapLog();
		MishapRules.Add(log, new Mishap { Day = 9, Type = "gift", Subject = "Haley", Taste = "disliked" }, 9);
		Assert.Empty(MishapRules.Today(log, 10));
		MishapRules.Add(log, new Mishap { Day = 10, Type = "gift", Subject = "Haley", Taste = "disliked", Witnesses = new List<string> { "Emily" } }, 10);
		Tease t = Assert.Single(MishapRules.Today(log, 11));
		Assert.Contains("Haley", t.Knowers);
		Assert.Contains("Emily", t.Knowers);
		MishapRules.Add(log, new Mishap { Day = 12, Type = "gift", Subject = "Alex", Taste = "hated" }, 12);
		Assert.Contains(MishapRules.Today(log, 13), x => x.Subject == "Alex");
	}

	[Fact]
	public void RecipientFirstAndEachEventAtMostTwice()
	{
		Tease gift = new Tease("gift", "Haley", new[] { "Haley", "Emily" }, false);
		Tease boom = new Tease("bomb", "", new string[0], true);
		IReadOnlyList<Tease> all = new[] { boom, gift };
		Dictionary<Tease, int> told = new Dictionary<Tease, int>();
		Assert.Same(gift, MishapRules.For("Haley", all, told));
		Assert.Same(boom, MishapRules.For("Lewis", all, told));
		told[boom] = MishapRules.PerEvent;
		Assert.Null(MishapRules.For("Lewis", all, told));
	}

	[Fact]
	public void SameDaySameThingMerges()
	{
		MishapLog log = new MishapLog();
		MishapRules.Add(log, new Mishap { Day = 3, Type = "trash", Witnesses = new List<string> { "Linus" } }, 3);
		MishapRules.Add(log, new Mishap { Day = 3, Type = "trash", Witnesses = new List<string> { "Gus" } }, 3);
		Assert.Equal(new[] { "Linus", "Gus" }, log.Items.Single().Witnesses);
		MishapRules.Add(log, new Mishap { Day = 9, Type = "trash" }, 9);
		Assert.DoesNotContain(log.Items, m => m.Day == 3);
	}

	[Fact]
	public void SubjectMatchingAndDedupeAreCaseInsensitive()
	{
		MishapLog log = new MishapLog();
		MishapRules.Add(log, new Mishap { Day = 9, Type = "gift", Subject = "haley", Taste = "disliked", Witnesses = new List<string> { "Sam" } }, 9);
		MishapRules.Add(log, new Mishap { Day = 10, Type = "gift", Subject = "Haley", Taste = "disliked", Witnesses = new List<string> { "Emily" } }, 10);
		Tease streak = Assert.Single(MishapRules.Today(log, 11));
		Assert.Contains("Haley", streak.Knowers);
		Assert.Contains("Emily", streak.Knowers);
		Assert.Contains("Sam", streak.Knowers);
		Assert.Same(streak, MishapRules.For("haley", new[] { streak }, new Dictionary<Tease, int>()));
		Assert.Same(streak, MishapRules.For("sam", new[] { streak }, new Dictionary<Tease, int>()));

		// 即使已有重复大小写条目，Today 也应按大小写无关去重。
		MishapLog dup = new MishapLog();
		dup.Items.Add(new Mishap { Day = 10, Type = "gift", Subject = "haley", Taste = "hated", Witnesses = new List<string> { "Emily" } });
		dup.Items.Add(new Mishap { Day = 10, Type = "gift", Subject = "Haley", Taste = "hated", Witnesses = new List<string> { "Sam" } });
		Assert.Single(MishapRules.Today(dup, 11));
	}

	[Theory]
	[InlineData(5, 1850, "Saloon", false)]
	[InlineData(5, 1900, "Saloon", true)]
	[InlineData(12, 2150, "Saloon", true)]
	[InlineData(12, 2200, "Saloon", false)]
	[InlineData(19, 1900, "Saloon", true)]
	[InlineData(26, 2150, "Saloon", true)]
	[InlineData(26, 2200, "Saloon", false)]
	[InlineData(4, 2000, "Saloon", false)]
	[InlineData(6, 2000, "Saloon", false)]
	[InlineData(1, 2000, "Saloon", false)]
	[InlineData(28, 2000, "Saloon", false)]
	[InlineData(5, 2000, "Town", false)]
	[InlineData(5, 2000, "saloon", false)]
	[InlineData(5, 2000, "", false)]
	public void TavernIsFridayEveningAtTheSaloon(int day, int time, string place, bool tavern)
	{
		Assert.Equal(tavern, GroupRules.TavernNight(day, time, place));
	}
}
