using System.Collections.Generic;
using System.Linq;
using AISV.Core.Awareness;
using AISV.Core.Store;
using Xunit;

namespace AISV.Core.Tests;

public class BlindBoxTests
{
	private static BoxPrize P(int value, bool junk = false, bool stolen = false) => new BoxPrize("x", value, junk, stolen);

	[Fact]
	public void KindFollowsWhatIsInside()
	{
		// 均价够、没有头奖：福袋。
		Assert.Equal(BoxKinds.Fair, BoxRules.Classify(new[] { P(100), P(120), P(90) }, 100));
		// 有一件值 2.5 倍以上：一番赏。
		Assert.Equal(BoxKinds.Lucky, BoxRules.Classify(new[] { P(60), P(60), P(260) }, 100));
		// 塞了垃圾、偷来的、均价不到四成：黑心。
		Assert.Equal(BoxKinds.Shady, BoxRules.Classify(new[] { P(300), P(2, junk: true) }, 100));
		Assert.Equal(BoxKinds.Shady, BoxRules.Classify(new[] { P(300, stolen: true) }, 100));
		Assert.Equal(BoxKinds.Shady, BoxRules.Classify(new[] { P(30), P(40) }, 100));
	}

	[Fact]
	public void HonestNeedsNinetyFivePercent()
	{
		Assert.True(BoxRules.Honest(new[] { P(95), P(95) }, 100));
		Assert.False(BoxRules.Honest(new[] { P(80), P(90) }, 100));
		Assert.False(BoxRules.Honest(new[] { P(300), P(1, junk: true) }, 100));
	}

	[Theory]
	[InlineData(180, 100, false, false, BoxTiers.Jackpot)]
	[InlineData(105, 100, false, false, BoxTiers.Win)]
	[InlineData(75, 100, false, false, BoxTiers.Even)]
	[InlineData(35, 100, false, false, BoxTiers.Loss)]
	[InlineData(34, 100, false, false, BoxTiers.Scam)]
	[InlineData(500, 100, true, false, BoxTiers.Scam)]
	[InlineData(0, 100, false, false, BoxTiers.Scam)]
	[InlineData(500, 100, false, true, BoxTiers.Stolen)]
	public void SixTiers(int value, int paid, bool junk, bool stolen, string tier)
	{
		Assert.Equal(tier, BoxRules.Tier(value, paid, junk, stolen));
	}

	[Fact]
	public void FairnessLooksAtLastTenAndCapsJackpots()
	{
		BoxState s = new BoxState();
		Assert.Equal(1, BoxRules.Fairness(s.Log));
		for (int i = 0; i < 12; i++)
		{
			BoxRules.Record(s, new BoxOpening { Day = 1, Paid = 100, Value = 100, Tier = BoxTiers.Even });
		}
		Assert.Equal(1, BoxRules.Fairness(s.Log), 3);
		// 一个十倍的头奖最多按三倍算；诈骗按零算。
		BoxRules.Record(s, new BoxOpening { Day = 1, Paid = 100, Value = 1000, Tier = BoxTiers.Jackpot });
		BoxRules.Record(s, new BoxOpening { Day = 1, Paid = 100, Value = 20, Tier = BoxTiers.Scam });
		Assert.Equal((8 * 100 + 300 + 0) / 1000.0, BoxRules.Fairness(s.Log), 3);
	}

	[Fact]
	public void LowFairnessCutsTraffic()
	{
		Assert.Equal(1, BoxRules.TrafficFactor(0.2, 2));
		Assert.Equal(1, BoxRules.TrafficFactor(0.7, 10));
		Assert.Equal(0.5, BoxRules.TrafficFactor(0.55, 10), 3);
		Assert.Equal(0.15, BoxRules.TrafficFactor(0.0, 10), 3);
	}

	[Fact]
	public void WhoBuysAndHowOften()
	{
		double lucky = BoxRules.BuyChance(BoxKinds.Lucky, impulsive: true, 1, 0, shunned: false, soldToday: 0, boughtToday: 0, gold: 500, price: 100);
		double plain = BoxRules.BuyChance(BoxKinds.Lucky, impulsive: false, 1, 0, false, 0, 0, 500, 100);
		Assert.True(lucky > plain);
		Assert.Equal(0, BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, shunned: true, 0, 0, 500, 100));
		Assert.Equal(0, BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, soldToday: BoxRules.DailyCap, 0, 500, 100));
		Assert.Equal(0, BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, 0, boughtToday: 1, 500, 100));
		Assert.True(BoxRules.BuyChance(BoxKinds.Fair, true, 1, 0, false, 0, boughtToday: 1, 500, 100) > 0);
		Assert.Equal(0, BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, 0, 0, gold: 80, price: 100));
		// 盒价超过身上一半的钱：减半。
		Assert.Equal(plain / 2, BoxRules.BuyChance(BoxKinds.Lucky, false, 1, 0, false, 0, 0, 150, 100), 3);
	}

	[Fact]
	public void OnlyImpulsiveLosersGoAgain()
	{
		Assert.True(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: 300, price: 100, roll: 0.1));
		Assert.False(BoxRules.Again(BoxTiers.Loss, impulsive: false, 1, 300, 100, 0.1));
		Assert.False(BoxRules.Again(BoxTiers.Win, true, 1, 300, 100, 0.1));
		Assert.False(BoxRules.Again(BoxTiers.Loss, true, BoxRules.ImpulsiveCap, 300, 100, 0.1));
		Assert.False(BoxRules.Again(BoxTiers.Loss, true, 1, 150, 100, 0.1));
		// 全店达到每日限购上限时不再触发"再来一盒"。
		Assert.True(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: 300, price: 100, roll: 0.1, soldToday: BoxRules.DailyCap - 1));
		Assert.False(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: 300, price: 100, roll: 0.1, soldToday: BoxRules.DailyCap));
		Assert.False(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: 300, price: 100, roll: 0.1, soldToday: BoxRules.DailyCap + 2));
		// 极值与零价保护：price * 2 不得 32 位溢出。
		Assert.False(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: 300, price: 0, roll: 0.1));
		Assert.False(BoxRules.Again(BoxTiers.Loss, impulsive: true, boughtToday: 1, gold: int.MaxValue, price: int.MaxValue / 2 + 100, roll: 0.1));
	}

	[Fact]
	public void MergePoolBlocksCrossBatchArbitrage()
	{
		// 漏洞场景：先塞 12 个 20g 低价物进 Fair 池，再塞 1 个 500g 瓜定价 500g 试图洗旧盒。
		List<BoxPrize> existingFair = Enumerable.Repeat(P(20), 12).ToList();
		BoxPrize[] incomingMelon = { P(500) };
		Assert.Equal(BoxKinds.Fair, BoxRules.Classify(incomingMelon, 500));
		Assert.False(BoxRules.CanMergePool(BoxKinds.Fair, existingFair, incomingMelon, 500));

		// 抽空头奖后池内残留大量低价物，补单件头奖总池均价不足四成也会拒绝。
		List<BoxPrize> depletedLucky = Enumerable.Repeat(P(10), 10).ToList();
		BoxPrize[] oneJackpot = { P(250) };
		Assert.Equal(BoxKinds.Lucky, BoxRules.Classify(oneJackpot, 100));
		Assert.False(BoxRules.CanMergePool(BoxKinds.Lucky, depletedLucky, oneJackpot, 100));

		// 降价导致旧 Fair 池已有物品跨过头奖线改变档位，同样拒绝。
		Assert.False(BoxRules.CanMergePool(BoxKinds.Fair, new[] { P(200) }, new[] { P(80) }, 80));

		// 正常同档补货（原价或新价下合并总池仍归属同档）与空池均允许。
		Assert.True(BoxRules.CanMergePool(BoxKinds.Fair, new[] { P(100), P(110) }, new[] { P(95) }, 100));
		Assert.True(BoxRules.CanMergePool(BoxKinds.Lucky, new[] { P(50), P(50) }, new[] { P(300), P(50) }, 100));
		Assert.True(BoxRules.CanMergePool(BoxKinds.Fair, System.Array.Empty<BoxPrize>(), incomingMelon, 500));
	}

	[Fact]
	public void HighestJackpotTracksMultipleJackpots()
	{
		List<BoxPrize> pool = new List<BoxPrize>
		{
			new BoxPrize("Starfruit", 500, false, false),
			new BoxPrize("Melon", 300, false, false),
			new BoxPrize("Parsnip", 50, false, false)
		};
		Assert.Equal("Starfruit", BoxRules.HighestJackpot(pool, 100));
		pool.RemoveAt(0);
		Assert.Equal("Melon", BoxRules.HighestJackpot(pool, 100));
		pool.RemoveAt(0);
		Assert.Equal("", BoxRules.HighestJackpot(pool, 100));

		// 同名双头奖：抽走一件后另一件仍在池里。
		List<BoxPrize> dup = new List<BoxPrize>
		{
			new BoxPrize("Starfruit", 500, false, false),
			new BoxPrize("Starfruit", 500, false, false)
		};
		dup.RemoveAt(0);
		Assert.Equal("Starfruit", BoxRules.HighestJackpot(dup, 100));
	}

	[Fact]
	public void StackValueAndExtremePricesDoNotOverflow()
	{
		Assert.Equal(int.MaxValue, BoxRules.StackValue(10_000_000, 999));
		Assert.Equal(int.MaxValue, BoxRules.StackValue(int.MaxValue, 2));
		Assert.Equal(100, BoxRules.StackValue(100, 0));
		Assert.Equal(0, BoxRules.StackValue(0, 10));
		Assert.Equal(0, BoxRules.StackValue(-50, 10));

		// 极高价值整组放进盲盒不会溢出成负数而被误判黑心。
		Assert.Equal(BoxKinds.Lucky, BoxRules.Classify(new[] { P(int.MaxValue), P(int.MaxValue) }, BoxRules.MaxPrice));

		// BuyChance 极端高价不因 price * 2 溢出而跳过减半或抛异常，零价返回 0。
		Assert.Equal(0, BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, 0, 0, 500, 0));
		double normal = BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, 0, 0, 200, 100);
		double extreme = BoxRules.BuyChance(BoxKinds.Fair, false, 1, 0, false, 0, 0, int.MaxValue, int.MaxValue / 2 + 100);
		Assert.Equal(normal / 2, extreme, 3);
	}

	[Fact]
	public void LogCountsTodayAndWeek()
	{
		BoxState s = new BoxState();
		BoxRules.Record(s, new BoxOpening { Day = 3, Npc = "Sam", Paid = 100, Value = 50, Tier = BoxTiers.Loss });
		BoxRules.Record(s, new BoxOpening { Day = 10, Npc = "Sam", Paid = 100, Value = 400, Tier = BoxTiers.Jackpot });
		BoxRules.Record(s, new BoxOpening { Day = 10, Npc = "Emily", Paid = 100, Value = 10, Tier = BoxTiers.Scam });
		Assert.Equal(2, BoxRules.SoldOn(s, 10));
		Assert.Equal(0, BoxRules.SoldOn(s, 11));
		Assert.Equal(1, BoxRules.BoughtToday(s, "sam", 10));
		Assert.Equal(1, BoxRules.RecentScams(s.Log, 10));
		IReadOnlyList<BoxOpening> week = BoxRules.Highlights(s, 10, 5);
		Assert.Equal(new[] { BoxTiers.Jackpot, BoxTiers.Scam }, week.Select(o => o.Tier));
		(double good, double okay, double bad) = BoxRules.Split(s.Log);
		Assert.Equal(1 / 3.0, good, 3);
		Assert.Equal(1 / 3.0, okay, 3);
		Assert.Equal(1 / 3.0, bad, 3);
	}

	[Fact]
	public void JunkIsTrashSapStoneFiber()
	{
		Assert.True(BoxRules.IsJunk("(O)92", 0));
		Assert.True(BoxRules.IsJunk("(O)168", -20));
		Assert.True(BoxRules.IsJunk("(O)390", -16));
		Assert.False(BoxRules.IsJunk("(O)72", 0));
	}

	[Fact]
	public void ShadyBoxIsTownNewsNextDay()
	{
		MishapLog log = new MishapLog();
		Assert.True(MishapRules.Counts("blindbox", "", ""));
		MishapRules.Add(log, new Mishap { Day = 4, Type = "blindbox" }, 4);
		Tease t = Assert.Single(MishapRules.Today(log, 5));
		Assert.True(t.Everyone);
	}
}
