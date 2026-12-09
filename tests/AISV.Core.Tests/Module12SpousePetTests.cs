using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Family;
using AISV.Core.Social;
using Xunit;

namespace AISV.Core.Tests;

public class Module12SpousePetTests
{
	private static readonly string[] NexusBannedWords =
	{
		"额度", "账号", "登录", "充值", "推广", "AI星露谷服务器", "支持作者", "支持一下",
		"打开就算完成", "Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad"
	};

	private static void AssertCleanText(string text)
	{
		Assert.False(string.IsNullOrWhiteSpace(text));
		foreach (string word in NexusBannedWords)
		{
			Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Theory]
	[InlineData(0, 0, 0, 10, 10, false)]
	[InlineData(56, 0, 2, 10, 10, false)]
	[InlineData(111, 0, 3, 10, 9, false)]
	[InlineData(112, 0, 0, 10, 10, true)]
	[InlineData(112, 0, 1, 10, 11, true)]
	[InlineData(224, 2, 2, 15, 15, true)]
	[InlineData(113, 0, 0, 10, 11, false)]
	[InlineData(115, 1, 1, 7, 7, true)]
	public void IsWeddingAnniversaryHandlesExactAndFallbackDates(
		int daysMarried, int weddingSeason, int todaySeason, int weddingDay, int todayDay, bool expected)
	{
		bool actual = SpouseHomeRules.IsWeddingAnniversary(daysMarried, weddingSeason, todaySeason, weddingDay, todayDay);
		Assert.Equal(expected, actual);
	}

	[Fact]
	public void BuildDinnerRoundsHandlesZeroKidsWithWarmTwoRoundDialogue()
	{
		IReadOnlyList<DinnerRoundLine> rounds = SpouseHomeRules.BuildDinnerRounds("阿比盖尔", Array.Empty<string>(), "秋日收获");

		Assert.InRange(rounds.Count, 2, 4);
		Assert.All(rounds, r =>
		{
			Assert.Equal("阿比盖尔", r.SpeakerName);
			Assert.False(r.IsChild);
			AssertCleanText(r.Text);
		});
		Assert.Equal(rounds.Count, rounds.Select(r => r.Text).Distinct(StringComparer.Ordinal).Count());
	}

	[Fact]
	public void BuildDinnerRoundsHandlesTwoKidsWithSpouseOpenerAndCloser()
	{
		IReadOnlyList<DinnerRoundLine> rounds = SpouseHomeRules.BuildDinnerRounds("莉亚", new[] { "小团子", "小米" }, "冬日炉火");

		Assert.Equal(4, rounds.Count);
		Assert.False(rounds[0].IsChild);
		Assert.Equal("莉亚", rounds[0].SpeakerName);
		Assert.True(rounds[1].IsChild);
		Assert.Equal("小团子", rounds[1].SpeakerName);
		Assert.True(rounds[2].IsChild);
		Assert.Equal("小米", rounds[2].SpeakerName);
		Assert.False(rounds[3].IsChild);
		Assert.Equal("莉亚", rounds[3].SpeakerName);

		foreach (DinnerRoundLine round in rounds)
		{
			AssertCleanText(round.Text);
		}
		Assert.Equal(rounds.Count, rounds.Select(r => r.Text).Distinct(StringComparer.Ordinal).Count());
	}

	[Fact]
	public void BuildFurnitureNewPetAndWelcomeHomeCommentsAreWarmAndClean()
	{
		string furniture = SpouseHomeRules.BuildFurnitureComment("海莉", "橡木茶几");
		Assert.Contains("橡木茶几", furniture);
		AssertCleanText(furniture);

		string newPet = SpouseHomeRules.BuildNewPetComment("潘妮", "麻薯", "Cat");
		Assert.Contains("麻薯", newPet);
		Assert.Contains("小猫", newPet);
		AssertCleanText(newPet);

		string welcome = SpouseHomeRules.BuildWelcomeHomeLine("塞巴斯蒂安", "咖啡");
		Assert.Equal("你回来啦！刚泡好热腾腾的咖啡，快歇一会儿。", welcome);
		AssertCleanText(welcome);

		string letterSubject = SpouseHomeRules.BuildAnniversaryLetterSubject(2);
		string letterBody = SpouseHomeRules.BuildAnniversaryLetterBody("山姆", "农夫", 2);
		AssertCleanText(letterSubject);
		AssertCleanText(letterBody);
	}

	[Theory]
	[InlineData(PetAlertKinds.Runaway, "Dog", "东北", "小宝")]
	[InlineData(PetAlertKinds.Runaway, "Cat", "西南", "Leo")]
	[InlineData(PetAlertKinds.CoopDoor, "Cat", "北", "鸡舍")]
	[InlineData(PetAlertKinds.CoopDoor, "Dog", "东南", "畜棚")]
	[InlineData(PetAlertKinds.UnfedAnimals, "Dog", "东", "畜棚")]
	[InlineData(PetAlertKinds.UnfedAnimals, "Turtle", "西", "鸡舍")]
	public void BuildDirectionalHintIsConciseWithinMaxCharsAndClean(
		string kind, string petType, string direction, string detail)
	{
		string hint = PetThoughtRules.BuildDirectionalHint(kind, petType, direction, detail);

		AssertCleanText(hint);
		Assert.True(hint.Length <= PetThoughtRules.MaxChars, $"Expected <= {PetThoughtRules.MaxChars} chars, got {hint.Length}: '{hint}'");
		Assert.Contains(direction, hint);
		Assert.Equal(hint, PetThoughtRules.BuildDirectionalHint(kind, petType, direction, detail));
	}

	[Fact]
	public void BuildDinnerRoundsHandlesOneKidThreeKidsAndNullInputs()
	{
		IReadOnlyList<DinnerRoundLine> oneKid = SpouseHomeRules.BuildDinnerRounds("潘妮", new[] { "小米" }, "春雨微凉");
		Assert.Equal(3, oneKid.Count);
		Assert.False(oneKid[0].IsChild);
		Assert.Equal("潘妮", oneKid[0].SpeakerName);
		Assert.True(oneKid[1].IsChild);
		Assert.Equal("小米", oneKid[1].SpeakerName);
		Assert.False(oneKid[2].IsChild);
		Assert.Equal("潘妮", oneKid[2].SpeakerName);
		Assert.All(oneKid, r => AssertCleanText(r.Text));
		Assert.Equal(oneKid.Count, oneKid.Select(r => r.Text).Distinct(StringComparer.Ordinal).Count());

		IReadOnlyList<DinnerRoundLine> threeKids = SpouseHomeRules.BuildDinnerRounds("海莉", new[] { "大宝", "二宝", "三宝" }, "夏夜萤火");
		Assert.Equal(4, threeKids.Count);
		Assert.Equal("大宝", threeKids[1].SpeakerName);
		Assert.Equal("二宝", threeKids[2].SpeakerName);
		Assert.DoesNotContain(threeKids, r => r.SpeakerName == "三宝");
		Assert.All(threeKids, r => AssertCleanText(r.Text));

		IReadOnlyList<DinnerRoundLine> nullInputs = SpouseHomeRules.BuildDinnerRounds(null!, null!, null);
		Assert.Equal(2, nullInputs.Count);
		Assert.All(nullInputs, r =>
		{
			Assert.Equal("伴侣", r.SpeakerName);
			Assert.False(r.IsChild);
			AssertCleanText(r.Text);
		});

		IReadOnlyList<DinnerRoundLine> filteredKids = SpouseHomeRules.BuildDinnerRounds("玛鲁", new[] { null!, "  ", "小星" }, null);
		Assert.Equal(3, filteredKids.Count);
		Assert.Equal("小星", filteredKids[1].SpeakerName);
	}

	[Theory]
	[InlineData(PetAlertKinds.Runaway, "狗", "北", "名字特别特别长的小朋友", "小主人", "摇尾巴")]
	[InlineData(PetAlertKinds.Runaway, "猫", "南", "非常非常长的小孩名字", "小主人", "草丛盯住")]
	[InlineData(PetAlertKinds.CoopDoor, "猫", "西", "豪华双层大鸡舍", "禽舍", "蹭蹭")]
	[InlineData(PetAlertKinds.CoopDoor, "狗", "东", "远处的豪华大畜棚", "禽舍", "拱去")]
	[InlineData(PetAlertKinds.UnfedAnimals, "狗", "东南", "很远很远的大畜棚", "棚里", "动物饿啦")]
	public void BuildDirectionalHintHandlesChinesePetTypesAndLongDetailFallback(
		string kind, string petType, string direction, string longDetail, string expectedFallback, string expectedVerb)
	{
		string hint = PetThoughtRules.BuildDirectionalHint(kind, petType, direction, longDetail);

		AssertCleanText(hint);
		Assert.True(hint.Length <= PetThoughtRules.MaxChars, $"Expected <= {PetThoughtRules.MaxChars} chars, got {hint.Length}: '{hint}'");
		Assert.Contains(direction, hint);
		Assert.Contains(expectedFallback, hint);
		Assert.Contains(expectedVerb, hint);
		Assert.DoesNotContain(longDetail, hint);
	}

	[Fact]
	public void BuildDirectionalHintHandlesBlankDirectionAndUnknownKind()
	{
		string blankDir = PetThoughtRules.BuildDirectionalHint(PetAlertKinds.Runaway, "狗", "", null!);
		AssertCleanText(blankDir);
		Assert.Contains("那边", blankDir);
		Assert.True(blankDir.Length <= PetThoughtRules.MaxChars);

		string unknownKind = PetThoughtRules.BuildDirectionalHint("custom", "猫", "西北", "谷仓");
		AssertCleanText(unknownKind);
		Assert.Contains("西北", unknownKind);
		Assert.True(unknownKind.Length <= PetThoughtRules.MaxChars);
	}
}
