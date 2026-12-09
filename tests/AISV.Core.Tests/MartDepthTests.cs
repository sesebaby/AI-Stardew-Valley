using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Storage;
using AISV.Core.Store;
using Xunit;

namespace AISV.Core.Tests;

public sealed class MartDepthTests
{
	[Fact]
	public void TidyInitializesCollectionsFixesComparersAndCapsLogs()
	{
		MartState.Tidy(null);

		MartState state = new MartState
		{
			Vips = new Dictionary<string, VipProfile>(StringComparer.Ordinal)
			{
				["Abigail"] = new VipProfile { Npc = "", Wishlist = null! }
			},
			Rivals = new Dictionary<string, RivalState>(StringComparer.Ordinal)
			{
				["Pierre"] = new RivalState { Health = 1 }
			},
			Clerks = null!,
			Welcomed = null!,
			Shares = null!,
			Reviews = null!,
			Promotions = null!,
			Orders = null!,
			Delivered = null!,
			Stockouts = Enumerable.Range(1, 75).Select(i => new StockoutRecord { ItemId = $"(O){i}", Count = i }).ToList(),
			StaffLogs = Enumerable.Range(1, 30).Select(i => new StaffEventLog { Day = i, Npc = "Sam", Text = $"log{i}" }).ToList(),
			PierreEnding = null!
		};

		MartState.Tidy(state);

		Assert.True(state.Vips.ContainsKey("abigail"));
		Assert.Equal("Abigail", state.Vips["abigail"].Npc);
		Assert.NotNull(state.Vips["abigail"].Wishlist);
		Assert.True(state.Rivals.ContainsKey("pierre"));
		Assert.NotNull(state.Clerks);
		Assert.NotNull(state.Welcomed);
		Assert.NotNull(state.Shares);
		Assert.NotNull(state.Reviews);
		Assert.NotNull(state.Promotions);
		Assert.NotNull(state.Orders);
		Assert.NotNull(state.Delivered);
		Assert.Equal(60, state.Stockouts.Count);
		Assert.Equal("(O)16", state.Stockouts[0].ItemId);
		Assert.Equal(20, state.StaffLogs.Count);
		Assert.Equal(11, state.StaffLogs[0].Day);
		Assert.Equal("", state.PierreEnding);
	}

	[Fact]
	public void TidyRemovesNullAndWhitespaceEntriesEvenWhenOrdinalIgnoreCase()
	{
		MartState state = new MartState
		{
			Vips = new Dictionary<string, VipProfile>(StringComparer.OrdinalIgnoreCase)
			{
				[""] = new VipProfile { Npc = "" },
				["   "] = new VipProfile { Npc = " " },
				["Ghost"] = null!,
				["Abigail"] = new VipProfile { Npc = "Abigail" }
			},
			Rivals = new Dictionary<string, RivalState>(StringComparer.OrdinalIgnoreCase)
			{
				[" "] = new RivalState(),
				["Morris"] = null!,
				["Pierre"] = new RivalState { Health = 1 }
			},
			Welcomed = new List<string> { null!, "", "  ", "Greenhouse" },
			Shares = new List<DayShare> { null!, new DayShare { Day = 1 } },
			Reviews = new List<Review> { null!, new Review() },
			Promotions = new List<Promotion> { null!, new Promotion() },
			Orders = new List<Order> { null!, new Order() },
			Delivered = new List<Order> { null!, new Order() }
		};

		MartState.Tidy(state);

		Assert.Single(state.Vips);
		Assert.True(state.Vips.ContainsKey("abigail"));
		Assert.Single(state.Rivals);
		Assert.True(state.Rivals.ContainsKey("pierre"));
		Assert.Equal(new[] { "Greenhouse" }, state.Welcomed);
		Assert.Single(state.Shares);
		Assert.Single(state.Reviews);
		Assert.Single(state.Promotions);
		Assert.Single(state.Orders);
		Assert.Single(state.Delivered);
	}

	[Fact]
	public void VipTiersToleranceAndBudgetFollowThresholds()
	{
		Assert.Equal(VipTier.Passerby, MartVipRules.TierOf(2, 9999));
		Assert.Equal(VipTier.Regular, MartVipRules.TierOf(3, 0));
		Assert.Equal(VipTier.Regular, MartVipRules.TierOf(8, 2499));
		Assert.Equal(VipTier.Silver, MartVipRules.TierOf(8, 2500));
		Assert.Equal(VipTier.Silver, MartVipRules.TierOf(16, 7999));
		Assert.Equal(VipTier.Gold, MartVipRules.TierOf(16, 8000));

		Assert.Equal(0.0, MartVipRules.ToleranceBonus(VipTier.Passerby), 3);
		Assert.Equal(0.05, MartVipRules.ToleranceBonus(VipTier.Regular), 3);
		Assert.Equal(0.08, MartVipRules.ToleranceBonus(VipTier.Silver), 3);
		Assert.Equal(0.12, MartVipRules.ToleranceBonus(VipTier.Gold), 3);

		Assert.Equal(1.0, MartVipRules.BudgetMultiplier(VipTier.Passerby), 3);
		Assert.Equal(1.0, MartVipRules.BudgetMultiplier(VipTier.Regular), 3);
		Assert.Equal(1.10, MartVipRules.BudgetMultiplier(VipTier.Silver), 3);
		Assert.Equal(1.20, MartVipRules.BudgetMultiplier(VipTier.Gold), 3);
	}

	[Fact]
	public void WeeklyWishlistIsDeterministicDistinctAndPreservesThreeSources()
	{
		string[] persona = { Goods.Mineral, Goods.Artisan, Goods.Animal };
		string[] memory = { Goods.Forage, Goods.General };

		List<WishlistGroup> a = MartVipRules.BuildWeeklyList("Abigail", "spring", false, persona, memory, 3, 12345UL);
		List<WishlistGroup> b = MartVipRules.BuildWeeklyList("Abigail", "spring", false, persona, memory, 3, 12345UL);

		Assert.InRange(a.Count, 3, 4);
		Assert.Equal(a.Select(x => (x.Group, x.Source)), b.Select(x => (x.Group, x.Source)));
		Assert.Equal(a.Count, a.Select(x => x.Group).Distinct().Count());
		Assert.All(a, x => Assert.Contains(x.Source, new[] { "persona", "season", "memory" }));

		// Across many weeks, persona (~50%) > season (~30%) > memory (~20%).
		Dictionary<string, int> counts = new Dictionary<string, int> { ["persona"] = 0, ["season"] = 0, ["memory"] = 0 };
		for (int w = 0; w < 200; w++)
		{
			foreach (WishlistGroup item in MartVipRules.BuildWeeklyList("Abigail", "fall", false, persona, memory, w, 999UL))
			{
				counts[item.Source]++;
			}
		}
		Assert.True(counts["persona"] > counts["season"]);
		Assert.True(counts["season"] > counts["memory"]);
		Assert.True(counts["memory"] > 0);
	}

	[Fact]
	public void WeeklyWishlistRainBoostsFishAndFoodAndEmptyPoolsStillFill()
	{
		int rainFishOrFood = 0;
		int dryFishOrFood = 0;
		for (int w = 0; w < 120; w++)
		{
			List<WishlistGroup> rainList = MartVipRules.BuildWeeklyList("Willy", "spring", true, Array.Empty<string>(), Array.Empty<string>(), w, 42UL);
			List<WishlistGroup> dryList = MartVipRules.BuildWeeklyList("Willy", "spring", false, Array.Empty<string>(), Array.Empty<string>(), w, 42UL);
			Assert.InRange(rainList.Count, 3, 4);
			Assert.InRange(dryList.Count, 3, 4);
			Assert.Equal(rainList.Count, rainList.Select(x => x.Group).Distinct().Count());
			rainFishOrFood += rainList.Count(x => x.Source == "season" && x.Group is Goods.Fish or Goods.Food);
			dryFishOrFood += dryList.Count(x => x.Source == "season" && x.Group is Goods.Fish or Goods.Food);
		}
		Assert.True(rainFishOrFood > dryFishOrFood);
	}

	[Fact]
	public void RecordVisitTracksReferralGossipAndMissComplaints()
	{
		VipProfile p = new VipProfile { Npc = "Gus" };

		MartVipRules.RecordVisit(p, 1, 100, true, out bool g1, out bool m1);
		Assert.False(g1 || m1);
		MartVipRules.RecordVisit(p, 2, 120, true, out bool g2, out bool m2);
		Assert.False(g2 || m2);
		MartVipRules.RecordVisit(p, 3, 150, true, out bool g3, out bool m3);
		Assert.True(g3);
		Assert.False(m3);
		Assert.Equal(3, p.Visits);
		Assert.Equal(370, p.TotalSpent);
		Assert.Equal(3, p.ConsecutiveBuys);

		MartVipRules.RecordVisit(p, 4, 0, false, out bool g4, out bool m4);
		Assert.False(g4 || m4);
		Assert.Equal(0, p.ConsecutiveBuys);
		Assert.Equal(1, p.ConsecutiveMisses);

		MartVipRules.RecordVisit(p, 5, 0, false, out bool g5, out bool m5);
		Assert.False(g5);
		Assert.True(m5);
		Assert.Equal(2, p.ConsecutiveMisses);

		MartVipRules.RecordVisit(p, 6, 80, true, out bool g6, out bool m6);
		Assert.False(g6 || m6);
		Assert.Equal(0, p.ConsecutiveMisses);
		Assert.Equal(1, p.ConsecutiveBuys);
	}

	[Fact]
	public void SeasonalPromosCoverAllFourSeasonsAndUpcomingLookahead()
	{
		Assert.Equal(8, SeasonalPromoRules.All.Length);

		Assert.Equal("spring_berry", SeasonalPromoRules.Active("spring", 8)?.Id);
		Assert.Equal("spring_flower", SeasonalPromoRules.Active("spring", 28)?.Id);
		Assert.Equal("summer_chill", SeasonalPromoRules.Active("summer", 14)?.Id);
		Assert.Equal("summer_nightmarket", SeasonalPromoRules.Active("summer", 22)?.Id);
		Assert.Equal("fall_brew", SeasonalPromoRules.Active("fall", 10)?.Id);
		Assert.Equal("fall_spooks", SeasonalPromoRules.Active("fall", 25)?.Id);
		Assert.Equal("winter_warm", SeasonalPromoRules.Active("winter", 12)?.Id);
		Assert.Equal("winter_star", SeasonalPromoRules.Active("winter", 24)?.Id);
		Assert.Null(SeasonalPromoRules.Active("spring", 3));

		UpcomingSeasonalPromo? activeUpcoming = SeasonalPromoRules.Upcoming("winter", 22);
		Assert.NotNull(activeUpcoming);
		Assert.Equal(0, activeUpcoming!.DaysUntil);
		Assert.Equal("winter_star", activeUpcoming.Promo.Id);

		UpcomingSeasonalPromo? soon = SeasonalPromoRules.Upcoming("summer", 18);
		Assert.NotNull(soon);
		Assert.Equal(4, soon!.DaysUntil);
		Assert.Equal("summer_nightmarket", soon.Promo.Id);

		// Cross-season lookahead when withinDays spans into next season
		UpcomingSeasonalPromo? crossSeason = SeasonalPromoRules.Upcoming("winter", 28, withinDays: 8);
		Assert.NotNull(crossSeason);
		Assert.Equal(0, crossSeason!.DaysUntil);
		Assert.Equal("winter_star", crossSeason.Promo.Id);

		Assert.Equal(1.45, SeasonalPromoRules.DemandBoost("winter", 24, Goods.Artifact), 3);
		Assert.Equal(1.45, SeasonalPromoRules.DemandBoost("winter", 24, "Artifact"), 3);
		Assert.Equal(1.35, SeasonalPromoRules.DemandBoost("spring", 10, "Fruit"), 3);
		Assert.Equal(1.0, SeasonalPromoRules.DemandBoost("winter", 24, Goods.Fish), 3);
		Assert.Equal(0.30, SeasonalPromoRules.TrafficBoost("winter", 24), 3);
	}

	[Fact]
	public void StaffGrowthLevelsAndMultipliersScaleAcrossFiveLevels()
	{
		Assert.Equal(1, StaffGrowthRules.LevelForXp(0));
		Assert.Equal(1, StaffGrowthRules.LevelForXp(39));
		Assert.Equal(2, StaffGrowthRules.LevelForXp(40));
		Assert.Equal(3, StaffGrowthRules.LevelForXp(110));
		Assert.Equal(4, StaffGrowthRules.LevelForXp(220));
		Assert.Equal(5, StaffGrowthRules.LevelForXp(380));
		Assert.Equal(5, StaffGrowthRules.LevelForXp(999));

		Assert.Equal(40, StaffGrowthRules.NextLevelXp(1));
		Assert.Equal(110, StaffGrowthRules.NextLevelXp(2));
		Assert.Equal(220, StaffGrowthRules.NextLevelXp(3));
		Assert.Equal(380, StaffGrowthRules.NextLevelXp(4));
		Assert.Equal(380, StaffGrowthRules.NextLevelXp(5));

		Assert.Equal(90, StaffGrowthRules.CheckoutTicks(1));
		Assert.Equal(46, StaffGrowthRules.CheckoutTicks(5));
		Assert.Equal(45, StaffGrowthRules.CheckoutTicks(6));

		Assert.Equal(0.0, StaffGrowthRules.ShelfLifeBonus(1), 3);
		Assert.Equal(0.40, StaffGrowthRules.ShelfLifeBonus(5), 3);

		Assert.Equal(1.0, StaffGrowthRules.ReviewPenaltyScale(1), 3);
		Assert.Equal(0.40, StaffGrowthRules.ReviewPenaltyScale(5), 3);

		Assert.Equal(0.25, StaffGrowthRules.SecurityBlockChance(1), 3);
		Assert.Equal(0.85, StaffGrowthRules.SecurityBlockChance(5), 3);
	}

	[Fact]
	public void StaffWorkplaceEventsIncludeSamShaneAndDiligentRoles()
	{
		List<StaffEvent> samEvents = Enumerable.Range(1, 60)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Sam", Staff.Cashier, d, 101UL))
			.ToList();
		Assert.Contains(samEvents, e => e.Code == "sam_headphones" && e.XPDelta == 0 && !e.SuggestsRestock);
		Assert.Contains(samEvents, e => e.Code == "sam_restock" && e.XPDelta > 0 && e.SuggestsRestock);

		List<StaffEvent> shaneEvents = Enumerable.Range(1, 60)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Shane", Staff.Greeter, d, 101UL))
			.ToList();
		Assert.Contains(shaneEvents, e => e.Code == "shane_wine" && e.XPDelta == 0);
		Assert.Contains(shaneEvents, e => e.Code == "shane_security" && e.Axis == "security" && e.XPDelta > 0);

		StaffEvent emilyStocker = StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Stocker, 1, 1UL);
		Assert.False(string.IsNullOrWhiteSpace(emilyStocker.Line));

		List<StaffEvent> emilyCashierEvents = Enumerable.Range(1, 20)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Emily", "Cashier", d, 1UL))
			.ToList();
		Assert.Contains(emilyCashierEvents, e => e.Code == "diligent_cashier");
		Assert.DoesNotContain(emilyCashierEvents, e => e.Code == "diligent_service");

		List<StaffEvent> emilyUpperStockerEvents = Enumerable.Range(1, 20)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Emily", " Stocker ", d, 1UL))
			.ToList();
		Assert.Contains(emilyUpperStockerEvents, e => e.Code == "diligent_stocker");
		Assert.DoesNotContain(emilyUpperStockerEvents, e => e.Code == "diligent_service");

		Clerk clerk = new Clerk { Npc = "Shane", Role = Staff.Greeter };
		StaffGrowthRules.AddXp(clerk, "security", 45);
		Assert.Equal(2, StaffGrowthRules.LevelForXp(StaffGrowthRules.GetXp(clerk, StaffAxis.Security)));
	}

	[Fact]
	public void StaffWorkplaceEventsProduceMultipleVariantsWhilePreservingContracts()
	{
		List<StaffEvent> cashierRuns = Enumerable.Range(1, 120)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Cashier, d, 2026UL))
			.ToList();
		List<StaffEvent> stockerRuns = Enumerable.Range(1, 120)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Stocker, d, 2026UL))
			.ToList();
		List<StaffEvent> greeterRuns = Enumerable.Range(1, 120)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Greeter, d, 2026UL))
			.ToList();

		List<StaffEvent> security = cashierRuns.Concat(stockerRuns).Concat(greeterRuns)
			.Where(e => e.Code == "alert_security").ToList();
		Assert.NotEmpty(security);
		Assert.All(security, e =>
		{
			Assert.Equal(10, e.XPDelta);
			Assert.Equal("security", e.Axis);
			Assert.False(e.SuggestsRestock);
			Assert.Contains("Emily", e.Line);
		});
		Assert.Equal(3, security.Select(e => e.Line).Distinct().Count());

		List<StaffEvent> diligentCashier = cashierRuns.Where(e => e.Code == "diligent_cashier").ToList();
		Assert.NotEmpty(diligentCashier);
		Assert.All(diligentCashier, e =>
		{
			Assert.Equal(10, e.XPDelta);
			Assert.Equal("cashier", e.Axis);
			Assert.False(e.SuggestsRestock);
			Assert.Contains("Emily", e.Line);
		});
		Assert.Equal(3, diligentCashier.Select(e => e.Line).Distinct().Count());

		List<StaffEvent> diligentStocker = stockerRuns.Where(e => e.Code == "diligent_stocker").ToList();
		Assert.NotEmpty(diligentStocker);
		Assert.All(diligentStocker, e =>
		{
			Assert.Equal(10, e.XPDelta);
			Assert.Equal("stocker", e.Axis);
			Assert.True(e.SuggestsRestock);
			Assert.Contains("Emily", e.Line);
		});
		Assert.Equal(3, diligentStocker.Select(e => e.Line).Distinct().Count());

		List<StaffEvent> diligentService = greeterRuns.Where(e => e.Code == "diligent_service").ToList();
		Assert.NotEmpty(diligentService);
		Assert.All(diligentService, e =>
		{
			Assert.Equal(10, e.XPDelta);
			Assert.Equal("service", e.Axis);
			Assert.False(e.SuggestsRestock);
			Assert.Contains("Emily", e.Line);
		});
		Assert.Equal(3, diligentService.Select(e => e.Line).Distinct().Count());

		Assert.Equal(
			StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Cashier, 17, 2026UL),
			StaffGrowthRules.RollWorkplaceEvent("Emily", Staff.Cashier, 17, 2026UL));
	}

	[Fact]
	public void StaffInitialXpForOccupationGrantsLv2OnMatchingAxis()
	{
		var adv = StaffGrowthRules.InitialXpForOccupation("草药与植物学者", "Adventurer", "热心肠");
		Assert.Equal(StaffAxis.Security, adv.PrimaryAxis);
		Assert.Equal(45, adv.SecurityXp);
		Assert.Equal(2, StaffGrowthRules.LevelForXp(adv.SecurityXp));
		Assert.Equal(0, adv.CashierXp + adv.StockerXp + adv.ServiceXp);

		var angler = StaffGrowthRules.InitialXpForOccupation("海湾钓客", "Resident", "");
		Assert.Equal(StaffAxis.Security, angler.PrimaryAxis);
		Assert.Equal(45, angler.SecurityXp);

		var merchant = StaffGrowthRules.InitialXpForOccupation("旅行杂货商", "Resident", "热心肠");
		Assert.Equal(StaffAxis.Cashier, merchant.PrimaryAxis);
		Assert.Equal(45, merchant.CashierXp);
		Assert.Equal(2, StaffGrowthRules.LevelForXp(merchant.CashierXp));

		var enShopkeeper = StaffGrowthRules.InitialXpForOccupation("Shopkeeper", null, null);
		Assert.Equal(StaffAxis.Cashier, enShopkeeper.PrimaryAxis);
		Assert.Equal(45, enShopkeeper.CashierXp);

		var botanist = StaffGrowthRules.InitialXpForOccupation("草药与植物学者", "Resident", "");
		Assert.Equal(StaffAxis.Stocker, botanist.PrimaryAxis);
		Assert.Equal(45, botanist.StockerXp);

		var baker = StaffGrowthRules.InitialXpForOccupation("面包与甜点师", "Resident", "");
		Assert.Equal(StaffAxis.Stocker, baker.PrimaryAxis);
		Assert.Equal(45, baker.StockerXp);

		var artisan = StaffGrowthRules.InitialXpForOccupation("Artisan", null, null);
		Assert.Equal(StaffAxis.Stocker, artisan.PrimaryAxis);
		Assert.Equal(45, artisan.StockerXp);

		var musician = StaffGrowthRules.InitialXpForOccupation("流浪乐手", "Resident", "");
		Assert.Equal(StaffAxis.Service, musician.PrimaryAxis);
		Assert.Equal(45, musician.ServiceXp);

		var painter = StaffGrowthRules.InitialXpForOccupation("风景画师", "Resident", "");
		Assert.Equal(StaffAxis.Service, painter.PrimaryAxis);
		Assert.Equal(45, painter.ServiceXp);

		var archivist = StaffGrowthRules.InitialXpForOccupation("民俗记录者", "Resident", "");
		Assert.Equal(StaffAxis.Service, archivist.PrimaryAxis);
		Assert.Equal(45, archivist.ServiceXp);

		var warmTrait = StaffGrowthRules.InitialXpForOccupation("自由职业", "Resident", "热心肠、细心观察");
		Assert.Equal(StaffAxis.Service, warmTrait.PrimaryAxis);
		Assert.Equal(45, warmTrait.ServiceXp);

		var none = StaffGrowthRules.InitialXpForOccupation("路人", "Resident", "有点慢热");
		Assert.Null(none.PrimaryAxis);
		Assert.Equal(0, none.CashierXp + none.StockerXp + none.ServiceXp + none.SecurityXp);
	}

	[Fact]
	public void StaffWorkplaceEventUsesDisplayNameNeverLeaksRawIdAndIncludesCustomVariants()
	{
		List<StaffEvent> miraEvents = Enumerable.Range(1, 160)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("AISV_Mira", Staff.Stocker, d, 2026UL, displayName: "米拉", occupation: "草药与植物学者"))
			.ToList();

		Assert.All(miraEvents, e =>
		{
			Assert.DoesNotContain("AISV_Mira", e.Line, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("米拉", e.Line);
		});

		HashSet<string> customCodes = miraEvents
			.Select(e => e.Code)
			.Where(c => c.StartsWith("custom_", StringComparison.Ordinal))
			.ToHashSet();
		Assert.Contains("custom_artisan_display", customCodes);
		Assert.Contains("custom_merchant_tally", customCodes);
		Assert.Contains("custom_story_charm", customCodes);
		Assert.Contains("custom_adventurer_watch", customCodes);

		// Sam/Shane special branches still key on internal npc ID even when localized displayName is passed.
		List<StaffEvent> samLocalized = Enumerable.Range(1, 60)
			.Select(d => StaffGrowthRules.RollWorkplaceEvent("Sam", Staff.Cashier, d, 101UL, displayName: "山姆"))
			.ToList();
		Assert.Contains(samLocalized, e => e.Code == "sam_headphones");
		Assert.Contains(samLocalized, e => e.Code == "sam_restock");
	}

	[Fact]
	public void PierreWarEvaluatesAllFourEndingsAndModifiers()
	{
		PierreWarOutcome boycottByDate = PierreWarRules.Evaluate(80, 10, false, 0, 5, 0, 50, boycottUntil: 20, today: 20);
		Assert.Equal(PierreEndings.GuildBoycott, boycottByDate.Ending);
		Assert.Equal(1.25, boycottByDate.SupplierMultiplier, 3);
		Assert.Equal(-0.15, boycottByDate.TrafficBonus, 3);

		PierreWarOutcome boycottOrganic = PierreWarRules.Evaluate(20, 85, false, 1, 2, 2, 0, boycottUntil: -1, today: 10);
		Assert.Equal(PierreEndings.GuildBoycott, boycottOrganic.Ending);

		PierreWarOutcome joint = PierreWarRules.Evaluate(85, 20, false, 0, 3, 0, 20, -1, 10);
		Assert.Equal(PierreEndings.JointTourism, joint.Ending);
		Assert.Equal(0.30, joint.WeekendTrafficBonus, 3);

		PierreWarOutcome direct = PierreWarRules.Evaluate(65, 44, false, 0, 2, 0, 10, -1, 10);
		Assert.Equal(PierreEndings.DirectSupply, direct.Ending);
		Assert.Equal(0.85, direct.SupplierMultiplier, 3);

		PierreWarOutcome monopoly = PierreWarRules.Evaluate(20, 50, false, Competition.Closed, 4, 0, 10, -1, 10);
		Assert.Equal(PierreEndings.MonopolyPolarized, monopoly.Ending);
		Assert.Equal(0.25, monopoly.TrafficBonus, 3);
		Assert.Equal(-0.15, monopoly.TrustFactor, 3);

		PierreWarOutcome none = PierreWarRules.Evaluate(30, 30, false, Competition.Tight, 2, 0, 0, -1, 10);
		Assert.Equal(PierreEndings.None, none.Ending);
		Assert.Equal(1.0, none.SupplierMultiplier, 3);
	}

	[Fact]
	public void PriceGuardAndAntiMisSellProtectPlayersAndAssets()
	{
		Assert.Equal(0, PriceGuardRules.Evaluate(100, 120).Level);
		Assert.Equal(1, PriceGuardRules.Evaluate(125, 120).Level);
		Assert.Equal(2, PriceGuardRules.Evaluate(150, 120).Level);
		Assert.Equal(1, PriceGuardRules.Evaluate(105, 120, stage: Freshness.Near).Level);
		Assert.Equal(1, PriceGuardRules.Evaluate(115, 130, marketDemand: 0.70).Level);
		Assert.Equal(1, PriceGuardRules.Evaluate(80, 120, pierreHostility: 65).Level);
		Assert.Equal(2, PriceGuardRules.Evaluate(115, 120, stage: Freshness.Near, marketDemand: 0.75).Level);
		Assert.Equal(2, PriceGuardRules.Evaluate(90, 120, stage: Freshness.Expired).Level);

		Assert.True(AntiMisSellRules.IsAutoProtected("(O)74", null, false, 2000));
		Assert.True(AntiMisSellRules.IsAutoProtected("(O)434", null, false, 100));
		Assert.True(AntiMisSellRules.IsAutoProtected("(O)100", null, true, 50));
		Assert.True(AntiMisSellRules.IsAutoProtected("(O)163", new[] { "fish_legendary" }, false, 500));
		Assert.False(AntiMisSellRules.IsAutoProtected("(O)24", new[] { "crop_spring" }, false, 35));
		Assert.True(AntiMisSellRules.RequiresConfirm(1000, false));
		Assert.True(AntiMisSellRules.RequiresConfirm(50, true));
		Assert.False(AntiMisSellRules.RequiresConfirm(999, false));
	}

	[Fact]
	public void StoreSaleBookComputesDailySeriesAndCategoryTotals()
	{
		MemoryBackend backend = new MemoryBackend();
		DocumentStore store = new DocumentStore(backend);
		StoreSaleBook book = new StoreSaleBook(() => store);

		// Day 8: Vegetable (100 total, market 80 -> cost 52, profit 48)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "8-1", ItemId = "(O)24", Qty = 1, UnitPrice = 100, MarketPrice = 80, Day = 8 });
		// Day 10: Fruit x2 (200 total, no MarketPrice -> UnitPrice 100 * 2 * 0.65 = 130, profit 70)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-1", ItemId = "(O)400", Qty = 2, UnitPrice = 100, MarketPrice = 0, Day = 10 });
		// Day 10: Fish (150 total, market 100 -> cost 65, profit 85)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-2", ItemId = "(O)145", Qty = 1, UnitPrice = 150, MarketPrice = 100, Day = 10 });
		// Day 10: Flower (60)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-3", ItemId = "(O)591", Qty = 1, UnitPrice = 60, MarketPrice = 50, Day = 10 });
		// Day 10: Artisan (300)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-4", ItemId = "(O)348", Qty = 1, UnitPrice = 300, MarketPrice = 300, Day = 10 });
		// Day 10: Food (90)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-5", ItemId = "(O)194", Qty = 1, UnitPrice = 90, MarketPrice = 80, Day = 10 });
		// Day 10: Mineral -> Other (40)
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-6", ItemId = "(O)80", Qty = 1, UnitPrice = 40, MarketPrice = 40, Day = 10 });
		// Reclaimed stolen item -> 0 revenue, 0 profit
		book.Record(new StoreSale { Source = StoreSale.Ours, TxId = "10-7", ItemId = "(O)24", Qty = 1, UnitPrice = 500, MarketPrice = 500, Day = 10, Reclaimed = true });
		// Other store -> excluded
		book.Record(new StoreSale { Source = StoreSale.Cos, TxId = "c-1", ItemId = "(O)24", Qty = 1, UnitPrice = 999, MarketPrice = 500, Day = 10 });

		(int[] rev, int[] profit) = book.DailySeries(today: 10, days: 3);
		Assert.Equal(new[] { 100, 0, 840 }, rev);
		Assert.Equal(48, profit[0]);
		Assert.Equal(0, profit[1]);
		Assert.Equal(70 + 85 + (60 - 32) + (300 - 195) + (90 - 52) + (40 - 26), profit[2]);

		int[] cats = book.CategoryTotals(today: 10, days: 3, id => id switch
		{
			"(O)24" => Goods.Vegetable,
			"(O)400" => Goods.Fruit,
			"(O)591" => Goods.Flower,
			"(O)145" => Goods.Fish,
			"(O)348" => Goods.Artisan,
			"(O)194" => Goods.Food,
			_ => Goods.Mineral
		});
		Assert.Equal(new[] { 300, 60, 150, 300, 90, 40 }, cats);

		Assert.False(book.Record(null));
		Assert.Empty(book.Revenue(today: 10, days: 0));
		Assert.Empty(book.Revenue(today: 10, days: -3));
		Assert.Equal(new[] { 100, 0, 840 }, book.Revenue(today: 10, days: 3));
	}
}
