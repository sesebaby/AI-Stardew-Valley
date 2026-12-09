using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AISV.Core.Compat;
using AISV.Core.Consequences;
using Xunit;

namespace AISV.Core.Tests;

public class MultiplayerTheftAndBubbleTests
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

	[Fact]
	public void TheftRecord_RoundTripsJsonForNetSync()
	{
		TheftRecord original = new TheftRecord
		{
			Id = "t12-1340-abcdef",
			Kind = TheftRecord.Pickpocket,
			Day = 12,
			Time = 1340,
			Location = "Town",
			Victims = new List<string> { "Pierre" },
			Items = new List<StolenItem>
			{
				new StolenItem { Id = "(O)72", Name = "钻石", Stack = 2, Quality = 0, Price = 750 }
			},
			Coins = 120,
			Caught = true,
			CaughtBy = "Pierre"
		};

		string json = JsonSerializer.Serialize(original);
		TheftRecord? decoded = JsonSerializer.Deserialize<TheftRecord>(json);

		Assert.NotNull(decoded);
		Assert.Equal(original.Id, decoded!.Id);
		Assert.Equal(original.Kind, decoded.Kind);
		Assert.Equal(original.Location, decoded.Location);
		Assert.Single(decoded.Victims);
		Assert.Equal("Pierre", decoded.Victims[0]);
		Assert.Single(decoded.Items);
		Assert.Equal(1620, decoded.Value);
		Assert.True(decoded.Caught);
		Assert.Equal("Pierre", decoded.CaughtBy);
	}

	[Fact]
	public void ConsequenceState_TracksStrikesSeparatelyPerFarmer()
	{
		ConsequenceState state = new ConsequenceState();
		long hostId = 1001L;
		long farmhandId = 2002L;
		int season = ConsequenceRules.SeasonKey(1, 0);

		int fhStrike1 = state.AddStrike(farmhandId, Misdeeds.TheftCaught, "", season);
		int fhStrike2 = state.AddStrike(farmhandId, Misdeeds.TheftCaught, "", season);
		int hostStrike1 = state.AddStrike(hostId, Misdeeds.TheftCaught, "", season);

		Assert.Equal(1, fhStrike1);
		Assert.Equal(2, fhStrike2);
		Assert.Equal(1, hostStrike1);
		Assert.Equal(2, state.StrikesOf(farmhandId, Misdeeds.TheftCaught, "", season));
		Assert.Equal(1, state.StrikesOf(hostId, Misdeeds.TheftCaught, "", season));
	}

	[Fact]
	public void ConsequencePlan_CapsFineByTargetFarmerWallet()
	{
		MisdeedCatalog catalog = MisdeedCatalog.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src/AISV.Mod/assets/consequences/catalog.json")));
		MisdeedSpec fence = catalog.Get(Misdeeds.Fence)!;

		ConsequencePlan poorFarmhandPlan = ConsequenceRules.Plan(fence, 1, new PlanInput(ItemValue: 500, Money: 120, SettingPenalty: 100, ReactionStyle.Hot, ArrestAllowed: true, OwnerIsSomeoneElse: false));
		ConsequencePlan richHostPlan = ConsequenceRules.Plan(fence, 1, new PlanInput(ItemValue: 500, Money: 50000, SettingPenalty: 100, ReactionStyle.Hot, ArrestAllowed: true, OwnerIsSomeoneElse: false));

		Assert.Equal(120, poorFarmhandPlan.Fine);
		Assert.Equal(2500, richHostPlan.Fine);
	}

	[Fact]
	public void TheftRules_LossNoticedDistinguishesCaughtVsUnseen()
	{
		TheftRecord unseen = new TheftRecord
		{
			Kind = TheftRecord.Burglary,
			Location = "SeedShop",
			Victims = new List<string> { "Pierre" },
			Coins = 200,
			Caught = false
		};
		TheftRecord caught = new TheftRecord
		{
			Kind = TheftRecord.Pickpocket,
			Location = "Town",
			Victims = new List<string> { "Lewis" },
			Caught = true,
			CaughtBy = "Lewis"
		};

		Assert.True(TheftRules.LossNoticed(unseen));
		Assert.False(TheftRules.LossNoticed(caught));
		Assert.True(TheftRules.WorthRecording(unseen, horse: false));
		Assert.True(TheftRules.WorthRecording(caught, horse: false));
	}
}
