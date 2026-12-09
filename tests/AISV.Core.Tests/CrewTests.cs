using System.Text.Json;
using AISV.Core.Companions;
using Xunit;

namespace AISV.Core.Tests;

public class CrewTests
{
	[Fact]
	public void OldSavesKeepOnSiteFlag()
	{
		FarmHelpJob? j = JsonSerializer.Deserialize<FarmHelpJob>("{\"Task\":\"water\",\"UsedSquad\":true}");
		Assert.True(j!.OnSite);
		Assert.Contains("\"UsedSquad\":true", JsonSerializer.Serialize(new FarmHelpJob { OnSite = true }));
	}

	[Theory]
	[InlineData(10, 10, "今天")]
	[InlineData(11, 10, "明天")]
	[InlineData(12, 10, "后天")]
	[InlineData(15, 10, "5 天后")]
	[InlineData(9, 10, "昨天")]
	[InlineData(7, 10, "3 天前")]
	public void WhenTextCoversTodayTomorrowAndPast(int day, int today, string text)
	{
		Assert.Equal(text, MeetupRules.WhenText(day, today));
	}

	[Theory]
	[InlineData("Caldera", true)]
	[InlineData("caldera", true)]
	[InlineData("QiNutRoom", true)]
	[InlineData("MovieTheater", true)]
	[InlineData("WizardHouseBasement", true)]
	[InlineData("", true)]
	[InlineData("Farm", false)]
	[InlineData("Town", false)]
	[InlineData("Mine", false)]
	public void NoFollowBlocksRestrictedAndEmptyLocations(string location, bool blocked)
	{
		Assert.Equal(blocked, CompanyRules.NoFollow(location));
	}

	[Theory]
	[InlineData(600, 0, 0, 600)]
	[InlineData(600, 5, 0, 600)]
	[InlineData(0, 0, 0, 0)]
	[InlineData(600, 10, 10, 0)]
	[InlineData(600, 15, 10, 0)]
	[InlineData(500, 20, 10, 0)]
	[InlineData(600, 0, 10, 600)]
	[InlineData(600, 5, 10, 300)]
	public void RefundForHandlesZeroTargetAndOverCompletion(int price, int done, int target, int expected)
	{
		Assert.Equal(expected, FarmHelpRules.RefundFor(price, done, target));
	}
}
