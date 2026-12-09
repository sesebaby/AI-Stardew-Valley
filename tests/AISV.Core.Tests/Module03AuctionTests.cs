using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Social.Personality;
using AISV.Core.World.Ledger;
using Xunit;

namespace AISV.Core.Tests;

public class Module03AuctionTests
{
	[Fact]
	public void ScheduleRespectsToggleFestivalsAndRoutes()
	{
		// 1. 开关关闭永不开拍
		AuctionSchedulePlan disabled = AuctionRules.EvaluateSchedule(false, true, 6, false, true, false);
		Assert.False(disabled.ShouldRun);

		// 2. 节日当天永不开拍（即使是周六）
		AuctionSchedulePlan festivalSat = AuctionRules.EvaluateSchedule(true, true, 13, true, true, false);
		Assert.False(festivalSat.ShouldRun);
		Assert.Equal("festival_excluded", festivalSat.Reason);

		// 3. 周六（6/13/20/27）：社区中心完工且非 Joja -> CommunityGrand @ 2000..2330
		AuctionSchedulePlan grand = AuctionRules.EvaluateSchedule(true, false, 6, false, true, false);
		Assert.True(grand.ShouldRun);
		Assert.Equal(AuctionKind.CommunityGrand, grand.Kind);
		Assert.Equal("CommunityCenter", grand.Venue);
		Assert.Equal("Lewis", grand.Auctioneer);
		Assert.Equal(2000, grand.StartTime);
		Assert.Equal(2330, grand.EndTime);
		Assert.True(AuctionRules.IsWithinWindow(grand, 2000));
		Assert.True(AuctionRules.IsWithinWindow(grand, 2330));
		Assert.False(AuctionRules.IsWithinWindow(grand, 1950));

		// 4. 周六：社区中心未完工或 Joja 线 -> SaloonShowcase
		AuctionSchedulePlan saloon = AuctionRules.EvaluateSchedule(true, false, 20, false, false, false);
		Assert.True(saloon.ShouldRun);
		Assert.Equal(AuctionKind.SaloonShowcase, saloon.Kind);
		Assert.Equal("Saloon", saloon.Venue);
		Assert.Equal("Lewis", saloon.Auctioneer);

		AuctionSchedulePlan joja = AuctionRules.EvaluateSchedule(true, false, 27, false, true, true);
		Assert.True(joja.ShouldRun);
		Assert.Equal(AuctionKind.SaloonShowcase, joja.Kind);
		Assert.Equal("Morris", joja.Auctioneer);

		// 5. 周三(3/10/17/24)与周五(5/12/19/26)：仅开启地下暗拍时触发 2100..2350
		Assert.False(AuctionRules.EvaluateSchedule(true, false, 3, false, true, false).ShouldRun);
		AuctionSchedulePlan wed = AuctionRules.EvaluateSchedule(true, true, 10, false, true, false);
		Assert.True(wed.ShouldRun);
		Assert.Equal(AuctionKind.UndergroundMidnight, wed.Kind);
		Assert.Equal(2100, wed.StartTime);
		Assert.Equal(2350, wed.EndTime);
		Assert.True(AuctionRules.EvaluateSchedule(true, true, 19, false, false, false).ShouldRun);
		Assert.False(AuctionRules.EvaluateSchedule(true, true, 4, false, true, false).ShouldRun);
	}

	[Fact]
	public void LedgerMonthlyReserveAndAuctionEntryKindMatchSpec()
	{
		Assert.Equal("auction", EntryKinds.Auction);
		Assert.False(string.IsNullOrWhiteSpace(LedgerRules.KindLabel(EntryKinds.Auction)));

		// Pierre: Thrifty (80) * 4 = 320
		Assert.Equal(320, LedgerRules.MonthlyLivingReserve(LedgerRules.Jobs["Pierre"]));
		// Gus: Normal (160) * 4 = 640
		Assert.Equal(640, LedgerRules.MonthlyLivingReserve(LedgerRules.Jobs["Gus"]));
		// Morris: Lavish (300) * 4 = 1200
		Assert.Equal(1200, LedgerRules.MonthlyLivingReserve(LedgerRules.Jobs["Morris"]));
		// Jas: Child -> 0
		Assert.Equal(0, LedgerRules.MonthlyLivingReserve(LedgerRules.Jobs["Jas"]));
	}

	[Fact]
	public void RiskAppetiteIsDeterministicAndClampedBetween015And065()
	{
		float haleyA = PersonalityRules.RiskAppetite("Haley");
		float haleyB = PersonalityRules.RiskAppetite("haley");
		Assert.Equal(haleyA, haleyB);
		Assert.InRange(haleyA, 0.15f, 0.65f);

		foreach (string npc in PersonalityAnchors.AnchoredNpcNames)
		{
			float risk = PersonalityRules.RiskAppetite(npc);
			Assert.InRange(risk, 0.15f, 0.65f);
		}
		Assert.InRange(PersonalityRules.RiskAppetite("UnknownCustomVillager"), 0.15f, 0.65f);

		// 极值钳位验证
		Assert.Equal(0.15f, PersonalityRules.RiskAppetiteFromTraits(-1f, 1f, -1f, 1f, -1f, -1f, -1f));
		Assert.Equal(0.65f, PersonalityRules.RiskAppetiteFromTraits(1f, -1f, 1f, -1f, 1f, 1f, 1f));

		// 高面子+高自信 NPC 风险偏好高于谨慎型 NPC
		Assert.True(PersonalityRules.RiskAppetite("Haley") > PersonalityRules.RiskAppetite("Clint"));
	}

	[Fact]
	public void MaxWtpNeverBreachesMonthlyLivingReserveAndHandlesInsolvency()
	{
		AuctionLot lot = new AuctionLot
		{
			LotId = "lot-heirloom-1",
			Title = "刻字旧铜罗盘",
			OwnerId = "Willy",
			Source = LotSource.NpcHeirloom,
			BaseValue = 500,
			AppraisalValue = 625,
			ReservePrice = 425,
			MinIncrement = AuctionRules.ComputeMinIncrement(425)
		};

		// 1. 手头只够月生活费：硬上限必须为 0，触发 LedgerBankruptSigh
		Occupation pierreJob = LedgerRules.Jobs["Pierre"]; // MonthlyReserve = 320
		NpcWallet brokePierre = new NpcWallet { Npc = "Pierre", Gold = 200, Savings = 120 };
		AuctionWtpBreakdown brokeWtp = AuctionRules.ComputeWtpBreakdown("Pierre", brokePierre, pierreJob, lot);
		Assert.True(brokeWtp.IsInsolvent);
		Assert.Equal(0, brokeWtp.MaxWtp);

		NpcBidDecision sighDecision = AuctionRules.EvaluateNextNpcBid(lot, 0, "", "Pierre", brokePierre, pierreJob, 100);
		Assert.False(sighDecision.ShouldBid);
		Assert.True(sighDecision.IsInsolventSigh);
		Assert.Equal(AuctionVfxCue.LedgerBankruptSigh, sighDecision.VfxCue);

		// 2. 中等存款 NPC：成交后剩余总资金绝对 >= MonthlyLivingReserve
		Occupation gusJob = LedgerRules.Jobs["Gus"]; // MonthlyReserve = 640
		NpcWallet gusWallet = new NpcWallet { Npc = "Gus", Gold = 600, Savings = 1000 };
		AuctionWtpBreakdown gusWtp = AuctionRules.ComputeWtpBreakdown("Gus", gusWallet, gusJob, lot, hearts: 8, storyMatch: true);
		Assert.False(gusWtp.IsInsolvent);
		Assert.True(gusWtp.MaxWtp > 0);
		Assert.True(gusWallet.Total - gusWtp.MaxWtp >= 640);

		// 3. 富豪防大户软上限：Wizard 83,000g 也不会对 500g 物品喊出数万天价
		Occupation wizardJob = LedgerRules.Jobs["Wizard"];
		NpcWallet wizardWallet = new NpcWallet { Npc = "Wizard", Gold = 3000, Savings = 80000 };
		AuctionLot cheapLot = new AuctionLot
		{
			LotId = "lot-cheap",
			Title = "普通萝卜",
			BaseValue = 100,
			AppraisalValue = 100,
			ReservePrice = 85,
			MinIncrement = 10
		};
		int wizardWtp = AuctionRules.ComputeMaxWillingToPay("Wizard", wizardWallet, wizardJob, cheapLot, hearts: 10, storyMatch: true, isRivalPresent: true);
		Assert.InRange(wizardWtp, 85, 250);
	}

	[Fact]
	public void EvaluateNextNpcBidRespectsCooldownSelfOutbidAndGroupPool()
	{
		AuctionLot lot = new AuctionLot
		{
			LotId = "lot-pool",
			Title = "古董茶具",
			BaseValue = 500,
			AppraisalValue = 550,
			ReservePrice = 400,
			MinIncrement = 40
		};
		Occupation robinJob = LedgerRules.Jobs["Robin"]; // reserve 640
		NpcWallet robinWallet = new NpcWallet { Npc = "Robin", Gold = 650, Savings = 350 }; // hardCap ~148 < 400
		Occupation demJob = LedgerRules.Jobs["Demetrius"]; // reserve 320
		NpcWallet demWallet = new NpcWallet { Npc = "Demetrius", Gold = 550, Savings = 350 }; // hardCap ~344 < 400

		// 自己已是最高出价者时绝不自己抬自己
		NpcBidDecision self = AuctionRules.EvaluateNextNpcBid(lot, 400, "Robin", "Robin", robinWallet, robinJob, 500);
		Assert.False(self.ShouldBid);

		// 冷却期未过时不出价
		NpcBidDecision cooling = AuctionRules.EvaluateNextNpcBid(lot, 0, "", "Robin", robinWallet, robinJob, 150, lastBidTick: 100, cooldownTicks: 90);
		Assert.False(cooling.ShouldBid);

		// 个人不足 400g 但亲友拼单成功
		Assert.True(AuctionRules.ComputeMaxWillingToPay("Robin", robinWallet, robinJob, lot) < 400);
		Assert.True(AuctionRules.ComputeMaxWillingToPay("Demetrius", demWallet, demJob, lot) < 400);
		NpcBidDecision pooled = AuctionRules.EvaluateNextNpcBid(
			lot, 0, "", "Robin", robinWallet, robinJob, 500,
			poolPartners: new[] { ("Demetrius", demWallet, demJob) });
		Assert.True(pooled.ShouldBid);
		Assert.True(pooled.IsGroupPool);
		Assert.Equal(400, pooled.BidAmount);
		Assert.Contains("Robin", pooled.PoolContributors);
		Assert.Contains("Demetrius", pooled.PoolContributors);
	}

	[Fact]
	public void StolenItemContractAndAuctionBustConfiscateProperly()
	{
		Assert.Equal("StardewThief/IsStolen", StolenItemContract.KeyIsStolen);
		Assert.Equal("StardewThief/StolenFrom", StolenItemContract.KeyStolenFrom);
		Assert.Equal("StardewThief/StolenDay", StolenItemContract.KeyStolenDay);
		Assert.True(StolenItemContract.IsStolenValue("true"));
		Assert.True(StolenItemContract.IsStolenValue(" TRUE "));
		Assert.False(StolenItemContract.IsStolenValue("false"));
		Assert.False(StolenItemContract.IsStolenValue(null));

		IReadOnlyDictionary<string, string> tags = StolenItemContract.BuildTags(true, "Pierre", 14);
		Assert.True(StolenItemContract.TryParse(tags, out string victim, out int day));
		Assert.Equal("Pierre", victim);
		Assert.Equal(14, day);

		// 公开场 + 原失主在场 + 无伪装：0.65 + 0.25 + 0.15 = 1.05 -> 钳位 0.98
		Assert.Equal(0.98, StolenItemContract.ComputeDetectProbability(true, true, false), 3);
		// 地下暗拍 + 无失主 + 伪装包装：0.65 - 0.30 - 0.25 = 0.10
		Assert.Equal(0.10, StolenItemContract.ComputeDetectProbability(false, false, true), 3);

		AuctionLot stolenLot = new AuctionLot
		{
			LotId = "lot-stolen-1",
			Title = "皮埃尔的金库钥匙",
			BaseValue = 1000,
			AppraisalValue = 1000,
			ReservePrice = 850,
			MinIncrement = 85,
			IsStolen = true,
			StolenVictim = "Pierre",
			Source = LotSource.StolenContraband
		};

		AuctionSettlement bust = AuctionRules.ComputeSettlement(
			"settle-bust-1",
			stolenLot,
			AuctionKind.SaloonShowcase,
			totalDay: 20,
			hammerPrice: 1200,
			winnerId: "Farmer:1",
			isPlayerWin: true,
			winnerFarmerId: 1,
			isVictimPresent: true,
			isInspectorPresent: true,
			priorSeasonBustStrikes: 0);

		Assert.Equal(LotPhase.ConfiscatedBust, bust.FinalPhase);
		Assert.True(bust.IsBust);
		Assert.Equal(0, bust.HammerPrice);
		Assert.Equal(0, bust.SellerPayout);
		Assert.Equal(1500, bust.ThiefFine);
		Assert.Equal(-50, bust.BustFriendshipPenalty);
		Assert.Equal(AuctionVfxCue.SheriffBustConfiscate, bust.VfxCue);
	}

	[Fact]
	public async Task CasBookHandlesConcurrentBidsEscrowAndIdempotentSettlement()
	{
		AuctionCasBook cas = new AuctionCasBook();
		AuctionLot lot = new AuctionLot
		{
			LotId = "lot-cas-1",
			Title = "铱星棱彩碎片",
			OwnerId = "Farmer",
			BaseValue = 1000,
			AppraisalValue = 1500,
			ReservePrice = 500,
			MinIncrement = 50
		};
		cas.StartRound(new AuctionRoundState
		{
			AuctionId = "auc-20",
			TotalDay = 20,
			Kind = AuctionKind.CommunityGrand,
			Lots = new List<AuctionLot> { lot }
		});

		long initialVersion = cas.Version;
		// 12 个并发抢拍同时使用相同 initialVersion，只允许严格 1 人成功
		Task<BidCasResult>[] racers = Enumerable.Range(1, 12).Select(i => Task.Run(() =>
		{
			cas.TryApplyBidCas(
				"lot-cas-1",
				initialVersion,
				$"Farmer:{i}",
				500,
				nowTick: 100 + i,
				out BidCasResult res,
				isPlayer: true,
				farmerId: i,
				availablePlayerGold: 5000);
			return res;
		})).ToArray();

		BidCasResult[] outcomes = await Task.WhenAll(racers);
		Assert.Equal(1, outcomes.Count(o => o.Accepted));
		Assert.Equal(11, outcomes.Count(o => !o.Accepted && o.Status == BidCasStatus.StaleVersion));

		BidCasResult winnerBid = outcomes.Single(o => o.Accepted);
		long firstFarmer = winnerBid.AppliedBid!.FarmerId;
		Assert.Equal(500, cas.GetHeldEscrow(firstFarmer));

		// 自己抬自己必须拒绝
		Assert.False(cas.TryApplyBidCas("lot-cas-1", winnerBid.NewVersion, $"Farmer:{firstFarmer}", 600, 200, out BidCasResult selfRes, isPlayer: true, farmerId: firstFarmer, availablePlayerGold: 5000));
		Assert.Equal(BidCasStatus.SelfOutbid, selfRes.Status);

		// 低于最低加价必须拒绝
		Assert.False(cas.TryApplyBidCas("lot-cas-1", winnerBid.NewVersion, "Haley", 540, 201, out BidCasResult lowRes));
		Assert.Equal(BidCasStatus.BidTooLow, lowRes.Status);

		// 另一位玩家反超，释放第一位玩家的 500g 保证金并冻结新玩家 600g
		long secondFarmer = firstFarmer == 1 ? 2 : 1;
		Assert.True(cas.TryApplyBidCas("lot-cas-1", winnerBid.NewVersion, $"Farmer:{secondFarmer}", 600, 205, out BidCasResult outbidRes, isPlayer: true, farmerId: secondFarmer, availablePlayerGold: 5000));
		Assert.Equal(500, outbidRes.RefundedEscrow);
		Assert.Equal(firstFarmer, outbidRes.RefundedFarmerId);
		Assert.Equal(0, cas.GetHeldEscrow(firstFarmer));
		Assert.Equal(600, cas.GetHeldEscrow(secondFarmer));

		// 反偷拍延长时间上限 3 次（最终由玩家 Farmer:{secondFarmer} 反超并持有冻结保证金）
		string[] extBidders = { "Morris", "Haley", $"Farmer:{secondFarmer}" };
		for (int ext = 0; ext < 3; ext++)
		{
			Assert.Equal(LotPhase.GoingOnce, cas.AdvancePhase());
			long v = cas.Version;
			string bidder = extBidders[ext];
			bool isPlayer = ext == 2;
			long fid = isPlayer ? secondFarmer : 0;
			int bid = cas.GetSnapshot().CurrentBid + 50;
			Assert.True(cas.TryApplyBidCas("lot-cas-1", v, bidder, bid, 300 + ext, out _, isPlayer: isPlayer, farmerId: fid, availablePlayerGold: 5000));
		}
		Assert.Equal(AuctionContracts.MaxAntiSnipeExtensions, cas.GetSnapshot().ExtensionCount);
		int expectedHammer = cas.GetSnapshot().CurrentBid;
		Assert.Equal(expectedHammer, cas.GetHeldEscrow(secondFarmer));

		// 幂等结算验证：重复调用同一 settlementId 或 lotId 不会重复结算
		Assert.True(cas.TrySettleLot(
			"lot-cas-1",
			"settle-cas-1",
			(l, r) => AuctionRules.ComputeSettlement("settle-cas-1", l, r.Kind, r.TotalDay, r.CurrentBid, r.HighestBidderId, r.HighestBidderIsPlayer, r.HighestBidderFarmerId, sellerHearts: 6),
			out AuctionSettlement? firstSettle,
			out bool already1,
			out IReadOnlyList<EscrowSettlementDelta> deltas1));
		Assert.False(already1);
		Assert.NotNull(firstSettle);
		Assert.Equal(LotPhase.Hammered, firstSettle!.FinalPhase);
		Assert.True(firstSettle.IsPlayerWin);
		Assert.Equal(0, cas.GetTotalHeldEscrow());
		EscrowSettlementDelta playerDelta = Assert.Single(deltas1);
		Assert.Equal(secondFarmer, playerDelta.FarmerId);
		Assert.Equal(expectedHammer, playerDelta.ChargedAmount);
		Assert.Equal(0, playerDelta.RefundedAmount);

		Assert.True(cas.TrySettleLot(
			"lot-cas-1",
			"settle-cas-1",
			(l, r) => throw new InvalidOperationException("Must not re-evaluate already settled lot"),
			out AuctionSettlement? dupSettle,
			out bool already2,
			out IReadOnlyList<EscrowSettlementDelta> deltas2));
		Assert.True(already2);
		Assert.Equal(firstSettle.SettlementId, dupSettle!.SettlementId);
		Assert.Empty(deltas2);
	}

	[Fact]
	public void UnsoldStreakAndHeirloomPrefixAndOpenApiIngestionWorkCleanly()
	{
		// 传家宝前缀绝不能使用 aisv_*，防止与盲盒 Packable 冲突
		Assert.Equal("AIStardewValley.Core/Heirloom", AuctionContracts.HeirloomModDataPrefix);
		Assert.False(AuctionContracts.HeirloomModDataPrefix.StartsWith("aisv_", StringComparison.OrdinalIgnoreCase));

		AuctionLot lot = new AuctionLot
		{
			LotId = "lot-unsold-1",
			Title = "陈年旧靴",
			BaseValue = 50,
			ReservePrice = 50,
			MinIncrement = 10
		};

		AuctionSettlement firstUnsold = AuctionRules.ComputeSettlement("s1", lot, AuctionKind.SaloonShowcase, 6, 0, "", false, 0, unsoldStreak: 0);
		Assert.True(firstUnsold.WasUnsold);
		Assert.Equal(LotPhase.Unsold, firstUnsold.FinalPhase);
		Assert.Equal(AuctionVfxCue.DryHumorUnsold, firstUnsold.VfxCue);

		AuctionSettlement secondUnsold = AuctionRules.ComputeSettlement("s2", lot, AuctionKind.SaloonShowcase, 6, 0, "", false, 0, unsoldStreak: 1);
		Assert.Equal(AuctionVfxCue.TumbleweedSkip, secondUnsold.VfxCue);

		AuctionPersistedBook book = new AuctionPersistedBook();
		for (int i = 0; i < 40; i++)
		{
			AuctionRules.RecordSettlement(book, new AuctionSettlement
			{
				SettlementId = $"hist-{i}",
				LotId = $"lot-{i}",
				FinalPhase = LotPhase.Hammered,
				HouseFee = 10,
				TotalDay = i + 1
			});
		}
		Assert.Equal(AuctionPersistedBook.MaxRecentHistory, book.RecentHistory.Count);
		Assert.Equal(400, book.TotalCommissionEarned);

		// OpenApiRegistry 转换与底价/加价校验
		OpenApiRegistry registry = new OpenApiRegistry();
		Assert.True(registry.RegisterAuctionLot("Test.Mod", "(O)74", "模组彩虹宝石", 5, "来自神秘模组"));
		Assert.True(registry.RegisterAuctionLot("Test.Mod", "(O)279", "模组魔法糖冰棍", 2000, "限量甜点"));

		List<AuctionLot> merged = AuctionRules.MergeOpenApiLots(new[] { lot }, registry.GetAuctionLots());
		Assert.Equal(3, merged.Count);
		AuctionLot lowApiLot = merged.Single(l => l.QualifiedItemId == "(O)74");
		Assert.Equal(LotSource.OpenApiModLot, lowApiLot.Source);
		Assert.Equal(10, lowApiLot.ReservePrice); // Clamped to >= 10
		Assert.Equal(10, lowApiLot.MinIncrement);

		AuctionLot highApiLot = merged.Single(l => l.QualifiedItemId == "(O)279");
		Assert.Equal(2000, highApiLot.ReservePrice);
		Assert.Equal(200, highApiLot.MinIncrement);
	}

	[Fact]
	public void NonFiniteTraitsWealthyDeclineSelfOutbidNameCollisionCancelAndIdempotentRecordAreSafe()
	{
		// 1. NaN / Infinity traits clamp safely within [0.15, 0.65]
		float nanRisk = PersonalityRules.RiskAppetiteFromTraits(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, float.NaN, 0.5f, float.NaN);
		Assert.InRange(nanRisk, PersonalityRules.MinRiskAppetite, PersonalityRules.MaxRiskAppetite);
		Assert.True(float.IsFinite(nanRisk));

		// 2. Wealthy NPC declining an overpriced lot does NOT emit false bankruptcy sigh
		AuctionLot overpricedLot = new AuctionLot
		{
			LotId = "lot-overpriced",
			Title = "普通萝卜",
			BaseValue = 100,
			AppraisalValue = 100,
			ReservePrice = 100,
			MinIncrement = 20
		};
		Occupation wizardJob = LedgerRules.Jobs["Wizard"];
		NpcWallet wizardWallet = new NpcWallet { Npc = "Wizard", Gold = 5000, Savings = 80000 };
		NpcBidDecision wealthyDecline = AuctionRules.EvaluateNextNpcBid(
			overpricedLot,
			currentBid: 500,
			highestBidderId: "Haley",
			npcName: "Wizard",
			wallet: wizardWallet,
			occupation: wizardJob,
			nowTick: 200);
		Assert.False(wealthyDecline.ShouldBid);
		Assert.False(wealthyDecline.IsInsolventSigh);
		Assert.Equal("budget_passed", wealthyDecline.Tone);
		Assert.Equal(AuctionVfxCue.None, wealthyDecline.VfxCue);

		// 3. Player sharing an NPC's name can outbid that NPC, and same farmerId still triggers SelfOutbid
		AuctionCasBook cas = new AuctionCasBook();
		cas.StartRound(new AuctionRoundState
		{
			AuctionId = "auc-name-collision",
			TotalDay = 13,
			Lots = new List<AuctionLot>
			{
				new AuctionLot { LotId = "lot-1", Title = "怀表", BaseValue = 100, ReservePrice = 100, MinIncrement = 10 },
				new AuctionLot { LotId = "lot-2", Title = "茶壶", BaseValue = 100, ReservePrice = 100, MinIncrement = 10 }
			}
		});
		long v0 = cas.Version;
		Assert.True(cas.TryApplyBidCas("lot-1", v0, "Haley", 100, 10, out BidCasResult npcLead, isPlayer: false));
		Assert.True(cas.TryApplyBidCas("lot-1", npcLead.NewVersion, "Haley", 120, 20, out BidCasResult playerOutbid, isPlayer: true, farmerId: 42, availablePlayerGold: 500));
		Assert.True(playerOutbid.Accepted);
		Assert.False(cas.TryApplyBidCas("lot-1", playerOutbid.NewVersion, "PlayerHaley", 140, 30, out BidCasResult sameFarmerSelf, isPlayer: true, farmerId: 42, availablePlayerGold: 500));
		Assert.Equal(BidCasStatus.SelfOutbid, sameFarmerSelf.Status);

		// 4. CancelRound resets phase, current lot, escrow, highest bidder, and bumps version
		long vBeforeCancel = cas.Version;
		cas.CancelRound();
		AuctionRoundState cancelledSnap = cas.GetSnapshot();
		Assert.Equal(LotPhase.Cancelled, cancelledSnap.Phase);
		Assert.Equal(-1, cancelledSnap.CurrentLotIndex);
		Assert.Equal(0, cancelledSnap.PhaseTicksRemaining);
		Assert.Equal(0, cancelledSnap.CurrentBid);
		Assert.Equal("", cancelledSnap.HighestBidderId);
		Assert.False(cancelledSnap.HighestBidderIsPlayer);
		Assert.Equal(0, cancelledSnap.HighestBidderFarmerId);
		Assert.Empty(cancelledSnap.PlayerEscrow);
		Assert.Equal(vBeforeCancel + 1, cancelledSnap.Version);

		// 5. RecordSettlement is idempotent for aggregate counters when SettlementId already exists
		AuctionPersistedBook book = new AuctionPersistedBook();
		AuctionSettlement hammer = new AuctionSettlement
		{
			SettlementId = "dup-s-1",
			LotId = "lot-1",
			FinalPhase = LotPhase.Hammered,
			HouseFee = 75,
			TotalDay = 13
		};
		AuctionRules.RecordSettlement(book, hammer);
		AuctionRules.RecordSettlement(book, hammer);
		Assert.Single(book.RecentHistory);
		Assert.Equal(75, book.TotalCommissionEarned);

		AuctionSettlement bust = new AuctionSettlement
		{
			SettlementId = "dup-s-2",
			LotId = "lot-2",
			FinalPhase = LotPhase.ConfiscatedBust,
			IsBust = true,
			TotalDay = 13
		};
		AuctionRules.RecordSettlement(book, bust);
		AuctionRules.RecordSettlement(book, bust);
		Assert.Equal(1, book.TotalBustsCaught);
		Assert.Equal(2, book.RecentHistory.Count);
	}

	[Fact]
	public void CasBookPhaseCountdownTicksToZeroAndAdvancesAcrossAllThreeLotsToConcluded()
	{
		AuctionCasBook cas = new AuctionCasBook();
		List<AuctionLot> lots = new List<AuctionLot>
		{
			new() { LotId = "lot-1", Title = "黄铜怀表", OwnerId = "Lewis", BaseValue = 200, ReservePrice = 200, MinIncrement = 20 },
			new() { LotId = "lot-2", Title = "旧海图", OwnerId = "Willy", BaseValue = 300, ReservePrice = 300, MinIncrement = 30 },
			new() { LotId = "lot-3", Title = "星果蜜酒", OwnerId = "Gus", BaseValue = 400, ReservePrice = 400, MinIncrement = 40 }
		};
		cas.StartRound(new AuctionRoundState
		{
			AuctionId = "auc-multi-lot",
			TotalDay = 6,
			Kind = AuctionKind.SaloonShowcase,
			Venue = "Saloon",
			Auctioneer = "Lewis",
			CurrentLotIndex = 0,
			Phase = LotPhase.OpeningCall,
			PhaseTicksRemaining = 480,
			Lots = lots
		});

		// 验证 TickPhaseCountdown 平滑倒数且不递增 CAS Version（不误伤并发出价乐观锁）
		long vStart = cas.Version;
		Assert.Equal(479, cas.TickPhaseCountdown());
		Assert.Equal(479, cas.PhaseTicksRemaining);
		Assert.Equal(479, cas.GetSnapshot().PhaseTicksRemaining);
		Assert.Equal(vStart, cas.Version);

		// Lot #1：玩家出价 -> LiveBidding -> GoingOnce -> GoingTwice -> Hammered -> 120 tick 结算停顿 -> 切 Lot #2
		Assert.True(cas.TryApplyBidCas("lot-1", cas.Version, "Farmer", 200, 10, out _, isPlayer: true, farmerId: 7, availablePlayerGold: 5000));
		Assert.Equal(LotPhase.LiveBidding, cas.GetSnapshot().Phase);
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(0, cas.PhaseTicksRemaining);

		Assert.Equal(LotPhase.GoingOnce, cas.AdvancePhase(300));
		Assert.Equal(300, cas.GetSnapshot().PhaseTicksRemaining);
		while (cas.TickPhaseCountdown() > 0) { }

		Assert.Equal(LotPhase.GoingTwice, cas.AdvancePhase(240));
		Assert.Equal(240, cas.GetSnapshot().PhaseTicksRemaining);
		while (cas.TickPhaseCountdown() > 0) { }

		Assert.Equal(LotPhase.Hammered, cas.AdvancePhase(AuctionCasBook.DefaultSettlementPauseTicks));
		Assert.True(cas.TrySettleLot(
			"lot-1",
			"auc-multi-lot:lot-1",
			(l, r) => AuctionRules.ComputeSettlement("auc-multi-lot:lot-1", l, r.Kind, r.TotalDay, r.CurrentBid, r.HighestBidderId, r.HighestBidderIsPlayer, r.HighestBidderFarmerId),
			out AuctionSettlement? settle1,
			out bool already1,
			out _));
		Assert.False(already1);
		Assert.Equal(LotPhase.Hammered, settle1!.FinalPhase);
		Assert.Equal(AuctionCasBook.DefaultSettlementPauseTicks, cas.GetSnapshot().PhaseTicksRemaining);

		int pauseTicks = 0;
		while (cas.TickPhaseCountdown() > 0)
		{
			pauseTicks++;
		}
		Assert.Equal(AuctionCasBook.DefaultSettlementPauseTicks - 1, pauseTicks);
		Assert.Equal(0, cas.GetSnapshot().PhaseTicksRemaining);

		// 切入 Lot #2（无出价流拍）：OpeningCall -> GoingOnce -> GoingTwice -> Unsold -> 结算停顿 -> 切 Lot #3
		Assert.True(cas.TrySelectLot(1, 480));
		Assert.Equal(1, cas.GetSnapshot().CurrentLotIndex);
		Assert.Equal("lot-2", cas.GetSnapshot().CurrentLot!.LotId);
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.GoingOnce, cas.AdvancePhase(300));
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.GoingTwice, cas.AdvancePhase(240));
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.Unsold, cas.AdvancePhase(AuctionCasBook.DefaultSettlementPauseTicks));
		Assert.True(cas.TrySettleLot(
			"lot-2",
			"auc-multi-lot:lot-2",
			(l, r) => AuctionRules.ComputeSettlement("auc-multi-lot:lot-2", l, r.Kind, r.TotalDay, r.CurrentBid, r.HighestBidderId, r.HighestBidderIsPlayer, r.HighestBidderFarmerId),
			out AuctionSettlement? settle2,
			out _,
			out _));
		Assert.Equal(LotPhase.Unsold, settle2!.FinalPhase);
		while (cas.TickPhaseCountdown() > 0) { }

		// 切入 Lot #3（NPC 出价成交）-> 结算停顿 -> 全部 3 件拍品结束，无更多拍品（TrySelectLot(3) == false）
		Assert.True(cas.TrySelectLot(2, 480));
		Assert.Equal(2, cas.GetSnapshot().CurrentLotIndex);
		Assert.True(cas.TryApplyBidCas("lot-3", cas.Version, "Pierre", 400, 50, out _, isPlayer: false));
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.GoingOnce, cas.AdvancePhase(300));
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.GoingTwice, cas.AdvancePhase(240));
		while (cas.TickPhaseCountdown() > 0) { }
		Assert.Equal(LotPhase.Hammered, cas.AdvancePhase(AuctionCasBook.DefaultSettlementPauseTicks));
		Assert.True(cas.TrySettleLot(
			"lot-3",
			"auc-multi-lot:lot-3",
			(l, r) => AuctionRules.ComputeSettlement("auc-multi-lot:lot-3", l, r.Kind, r.TotalDay, r.CurrentBid, r.HighestBidderId, r.HighestBidderIsPlayer, r.HighestBidderFarmerId),
			out AuctionSettlement? settle3,
			out _,
			out _));
		Assert.Equal(LotPhase.Hammered, settle3!.FinalPhase);
		while (cas.TickPhaseCountdown() > 0) { }

		Assert.False(cas.TrySelectLot(3, 480));
		AuctionRoundState finalSnap = cas.GetSnapshot();
		Assert.Equal(3, finalSnap.SettledLotIds.Count);
		Assert.Equal(3, finalSnap.Settlements.Count);
	}
}
