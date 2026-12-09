using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AISV.Core.Diagnostics;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class FashionM2Tests
{
	private static readonly string[] TownVillagers =
	{
		"Abigail", "Alex", "Caroline", "Clint", "Demetrius", "Elliott", "Emily",
		"Evelyn", "Gus", "Haley", "Harvey", "Jodi", "Kent", "Leah", "Lewis",
		"Linus", "Marnie", "Maru", "Pam", "Penny", "Pierre", "Robin", "Sam",
		"Sandy", "Sebastian", "Shane", "Willy"
	};

	[Fact]
	public void Catalog_AllVanillaHatsHaveValidQualifiedNumericIdsAndNames()
	{
		Assert.NotEmpty(NpcWardrobeRules.AllCatalogHats);
		HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);

		foreach (HatCatalogEntry hat in NpcWardrobeRules.AllCatalogHats)
		{
			Assert.StartsWith("(H)", hat.HatId, StringComparison.Ordinal);
			Assert.True(int.TryParse(hat.HatId.Substring(3), out int numericId) && numericId >= 0 && numericId <= 93, $"无效原版帽饰 ID: {hat.HatId}");
			Assert.False(string.IsNullOrWhiteSpace(hat.DefaultName));
			Assert.False(string.IsNullOrWhiteSpace(hat.StyleTag));
			Assert.True(ids.Add(hat.HatId), $"重复帽饰 ID: {hat.HatId}");
			Assert.True(NpcWardrobeRules.IsKnownVanillaHatId(hat.HatId));
			Assert.Equal(hat.DefaultName, NpcWardrobeRules.GetDefaultHatName(hat.HatId));
		}

		// 验证各天气/季节/场合池中的所有 ID 均存在于目录中
		foreach (string id in NpcWardrobeRules.RainHatIds
			.Concat(NpcWardrobeRules.WinterHatIds)
			.Concat(NpcWardrobeRules.MasqueradeHatIds)
			.Concat(NpcWardrobeRules.DesertHatIds))
		{
			Assert.True(NpcWardrobeRules.IsKnownVanillaHatId(id), $"场景池中的帽饰未登记：{id}");
		}
	}

	[Fact]
	public void RollDailyWardrobe_IsDeterministicOrderIndependentAndBounded2To5()
	{
		NpcWardrobeRollResult r1 = NpcWardrobeRules.RollDailyWardrobe(
			seed: 424242,
			totalDay: 15,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: false,
			eligibleNpcs: TownVillagers);

		// 打乱输入顺序后结果仍应 100% 一致
		List<string> reversed = Enumerable.Reverse(TownVillagers).ToList();
		NpcWardrobeRollResult r2 = NpcWardrobeRules.RollDailyWardrobe(
			seed: 424242,
			totalDay: 15,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: false,
			eligibleNpcs: reversed);

		Assert.InRange(r1.Outfits.Count, NpcWardrobeRules.MinDailyVillagers, NpcWardrobeRules.MaxDailyVillagers);
		Assert.Equal(r1.Outfits.Count, r2.Outfits.Count);
		for (int i = 0; i < r1.Outfits.Count; i++)
		{
			Assert.Equal(r1.Outfits[i].NpcName, r2.Outfits[i].NpcName);
			Assert.Equal(r1.Outfits[i].HatId, r2.Outfits[i].HatId);
			Assert.Equal(r1.Outfits[i].StyleTag, r2.Outfits[i].StyleTag);
			Assert.Equal(r1.Outfits[i].BorrowedFrom, r2.Outfits[i].BorrowedFrom);
			Assert.Equal(15, r1.Outfits[i].Day);
			Assert.Equal(1, r1.Outfits[i].Year);
			Assert.Equal("spring", r1.Outfits[i].Season);
			Assert.True(NpcWardrobeRules.IsKnownVanillaHatId(r1.Outfits[i].HatId));
		}

		// 跨 30 天持续满足 2–5 位与唯一村民约束
		for (int day = 1; day <= 30; day++)
		{
			NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
				seed: 778899,
				totalDay: day,
				season: "summer",
				year: 1,
				isRaining: false,
				isMasqueradeEve: false,
				isDesertFestival: false,
				eligibleNpcs: TownVillagers);
			Assert.InRange(roll.Outfits.Count, 2, 5);
			Assert.Equal(roll.Outfits.Count, roll.Outfits.Select(o => o.NpcName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
		}

		// 边界：空名单与单人名单
		Assert.Empty(NpcWardrobeRules.RollDailyWardrobe(1, 1, "spring", 1, false, false, false, Array.Empty<string>()).Outfits);
		NpcWardrobeRollResult single = NpcWardrobeRules.RollDailyWardrobe(1, 1, "spring", 1, false, false, false, new[] { "Haley" });
		Assert.Single(single.Outfits);
		Assert.Empty(single.Borrows);
	}

	[Fact]
	public void RollDailyWardrobe_StronglyPrefersRainAndWinterHatsInMatchingConditions()
	{
		HashSet<string> rainSet = new(NpcWardrobeRules.RainHatIds, StringComparer.OrdinalIgnoreCase);
		HashSet<string> winterSet = new(NpcWardrobeRules.WinterHatIds, StringComparer.OrdinalIgnoreCase);

		int rainTotal = 0;
		int rainMatches = 0;
		for (int day = 1; day <= 40; day++)
		{
			NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
				seed: 10001,
				totalDay: day,
				season: "spring",
				year: 1,
				isRaining: true,
				isMasqueradeEve: false,
				isDesertFestival: false,
				eligibleNpcs: TownVillagers);
			foreach (NpcDailyOutfitRecord o in roll.Outfits.Where(x => string.IsNullOrEmpty(x.BorrowedFrom)))
			{
				rainTotal++;
				if (rainSet.Contains(o.HatId))
				{
					rainMatches++;
				}
			}
		}
		Assert.True(rainTotal > 0);
		Assert.True(rainMatches / (double)rainTotal >= 0.65, $"雨天防雨帽占比过低：{rainMatches}/{rainTotal}");

		int winterTotal = 0;
		int winterMatches = 0;
		for (int day = 85; day <= 112; day++)
		{
			NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
				seed: 20002,
				totalDay: day,
				season: "winter",
				year: 1,
				isRaining: false,
				isMasqueradeEve: false,
				isDesertFestival: false,
				eligibleNpcs: TownVillagers);
			foreach (NpcDailyOutfitRecord o in roll.Outfits.Where(x => string.IsNullOrEmpty(x.BorrowedFrom)))
			{
				winterTotal++;
				if (winterSet.Contains(o.HatId))
				{
					winterMatches++;
				}
			}
		}
		Assert.True(winterTotal > 0);
		Assert.True(winterMatches / (double)winterTotal >= 0.65, $"冬天保暖帽占比过低：{winterMatches}/{winterTotal}");
	}

	[Fact]
	public void RollDailyWardrobe_GeneratesBorrowPairsOnFestivalsAndAtLowRateOnNormalDays()
	{
		// 舞会前夕必出 1 对借衣
		NpcWardrobeRollResult masquerade = NpcWardrobeRules.RollDailyWardrobe(
			seed: 999,
			totalDay: 11,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: true,
			isDesertFestival: false,
			eligibleNpcs: TownVillagers);
		Assert.Single(masquerade.Borrows);
		NpcBorrowPairRecord mBorrow = masquerade.Borrows[0];
		Assert.Equal(1, mBorrow.Version);
		Assert.False(mBorrow.Returned);
		Assert.NotEqual(mBorrow.BorrowerNpc, mBorrow.OwnerNpc, StringComparer.OrdinalIgnoreCase);
		Assert.Contains(masquerade.Outfits, o =>
			string.Equals(o.NpcName, mBorrow.BorrowerNpc, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(o.BorrowedFrom, mBorrow.OwnerNpc, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(o.HatId, mBorrow.HatId, StringComparison.OrdinalIgnoreCase));

		// 沙漠节必出 1 对借衣
		NpcWardrobeRollResult desert = NpcWardrobeRules.RollDailyWardrobe(
			seed: 555,
			totalDay: 16,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: true,
			eligibleNpcs: TownVillagers);
		Assert.Single(desert.Borrows);

		// 强制调试刷新（forceBorrowPair: true）在仅有 Emily & Haley 时也稳定生成借衣对
		NpcWardrobeRollResult forced = NpcWardrobeRules.RollDailyWardrobe(
			seed: 123,
			totalDay: 4,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: false,
			eligibleNpcs: new[] { "Emily", "Haley" },
			forceBorrowPair: true);
		Assert.Single(forced.Borrows);

		// 无亲密好友组合时即使强制也不崩溃且不生成非法借衣对
		NpcWardrobeRollResult noFriends = NpcWardrobeRules.RollDailyWardrobe(
			seed: 123,
			totalDay: 4,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: false,
			eligibleNpcs: new[] { "Linus", "Pam", "Clint" },
			forceBorrowPair: true);
		Assert.Empty(noFriends.Borrows);

		// 常规日低概率（目标 18%，200 天样本落在合理统计区间 5%~35%）
		int borrowDays = 0;
		for (int d = 1; d <= 200; d++)
		{
			NpcWardrobeRollResult r = NpcWardrobeRules.RollDailyWardrobe(
				seed: 314159,
				totalDay: d,
				season: "summer",
				year: 1,
				isRaining: false,
				isMasqueradeEve: false,
				isDesertFestival: false,
				eligibleNpcs: TownVillagers);
			if (r.Borrows.Count > 0)
			{
				borrowDays++;
			}
		}
		Assert.InRange(borrowDays, 10, 70);
	}

	[Fact]
	public void TryReturnBorrowed_EnforcesCasAtomicityVersionCheckAndBlocksDuplicateReward()
	{
		NpcWardrobeBook book = new();
		NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
			seed: 2026,
			totalDay: 20,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: true,
			isDesertFestival: false,
			eligibleNpcs: new[] { "Emily", "Haley", "Sam", "Sebastian" },
			forceBorrowPair: true);
		NpcWardrobeRules.ApplyRollToBook(book, roll, year: 1);

		NpcBorrowPairRecord pair = Assert.Single(book.TodayBorrows);
		string pairId = pair.PairId;
		Assert.Equal(1, pair.Version);
		Assert.False(pair.Returned);

		// 1. 错误 PairId -> FailNotFound
		bool missingOk = NpcWardrobeRules.TryReturnBorrowed(book, "nonexistent_pair", 1, 1001, "房主", 20, out NpcBorrowPairRecord? missingRec, out string missingReason);
		Assert.False(missingOk);
		Assert.Null(missingRec);
		Assert.Equal(NpcWardrobeRules.FailNotFound, missingReason);
		Assert.False(string.IsNullOrWhiteSpace(NpcWardrobeRules.FormatReturnFailMessage(missingReason)));

		// 2. 错误版本号 -> FailVersionConflict（绝不篡改状态）
		bool conflictOk = NpcWardrobeRules.TryReturnBorrowed(book, pairId, expectedVersion: 99, farmerId: 1001, farmerName: "房主", todayTotalDay: 20, out NpcBorrowPairRecord? conflictRec, out string conflictReason);
		Assert.False(conflictOk);
		Assert.NotNull(conflictRec);
		Assert.Equal(1, conflictRec!.Version);
		Assert.False(conflictRec.Returned);
		Assert.Equal(NpcWardrobeRules.FailVersionConflict, conflictReason);
		Assert.False(string.IsNullOrWhiteSpace(NpcWardrobeRules.FormatReturnFailMessage(conflictReason)));

		// 3. 首次正确版本号 CAS 归还 -> 成功，Version 递增，清理借衣人借衣穿戴标记
		bool winOk = NpcWardrobeRules.TryReturnBorrowed(book, pairId, expectedVersion: 1, farmerId: 1001, farmerName: "房主", todayTotalDay: 20, out NpcBorrowPairRecord? won, out string winReason);
		Assert.True(winOk);
		Assert.Equal("", winReason);
		Assert.NotNull(won);
		Assert.True(won!.Returned);
		Assert.Equal(2, won.Version);
		Assert.Equal(1001, won.ReturnedByFarmerId);
		Assert.Equal("房主", won.ReturnedByFarmerName);
		Assert.Equal(20, won.ReturnedDay);
		Assert.DoesNotContain(book.TodayOutfits, o =>
			string.Equals(o.NpcName, pair.BorrowerNpc, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(o.BorrowedFrom, pair.OwnerNpc, StringComparison.OrdinalIgnoreCase));

		// 4. 客机并发拿着旧版本号 1 重复还衣 -> 被拒绝（FailAlreadyReturned），绝不触发二次奖励
		bool replayOld = NpcWardrobeRules.TryReturnBorrowed(book, pairId, expectedVersion: 1, farmerId: 2002, farmerName: "客机农夫", todayTotalDay: 20, out NpcBorrowPairRecord? afterOld, out string oldReason);
		Assert.False(replayOld);
		Assert.Equal(NpcWardrobeRules.FailAlreadyReturned, oldReason);
		Assert.Equal(2, afterOld!.Version);
		Assert.Equal(1001, afterOld.ReturnedByFarmerId);
		Assert.False(string.IsNullOrWhiteSpace(NpcWardrobeRules.FormatReturnFailMessage(oldReason)));

		// 5. 即使拿着新版本号 2 再次归还 -> 同样返回 FailAlreadyReturned
		bool replayNew = NpcWardrobeRules.TryReturnBorrowed(book, pairId, expectedVersion: 2, farmerId: 2002, farmerName: "客机农夫", todayTotalDay: 20, out _, out string newReason);
		Assert.False(replayNew);
		Assert.Equal(NpcWardrobeRules.FailAlreadyReturned, newReason);
	}

	[Fact]
	public void YearlyChampion_TracksCountsPerYearAvoidsSameDayDoubleCountAndPersistsInDocumentStore()
	{
		NpcWardrobeBook book = new();

		// 第 1 年统计：Haley 3 次、Emily 2 次、Sam 2 次
		NpcWardrobeRules.ApplyRollToBook(book, new NpcWardrobeRollResult
		{
			TotalDay = 1,
			Day = 1,
			Year = 1,
			Season = "spring",
			Outfits =
			{
				new NpcDailyOutfitRecord { NpcName = "Haley", HatId = "(H)47", HatDisplayName = "时尚帽", Day = 1, Year = 1, Season = "spring", TotalDay = 1 },
				new NpcDailyOutfitRecord { NpcName = "Emily", HatId = "(H)41", HatDisplayName = "艾米丽的魔法帽", Day = 1, Year = 1, Season = "spring", TotalDay = 1 }
			}
		}, year: 1);

		// 同一天重复刷新不重复计入年度次数
		NpcWardrobeRules.ApplyRollToBook(book, new NpcWardrobeRollResult
		{
			TotalDay = 1,
			Day = 1,
			Year = 1,
			Season = "spring",
			Outfits =
			{
				new NpcDailyOutfitRecord { NpcName = "Haley", HatId = "(H)88", HatDisplayName = "太阳镜", Day = 1, Year = 1, Season = "spring", TotalDay = 1 }
			}
		}, year: 1);

		NpcWardrobeRules.ApplyRollToBook(book, new NpcWardrobeRollResult
		{
			TotalDay = 2,
			Day = 2,
			Year = 1,
			Season = "spring",
			Outfits =
			{
				new NpcDailyOutfitRecord { NpcName = "haley", HatId = "(H)29", HatDisplayName = "雏菊发卡", Day = 2, Year = 1, Season = "spring", TotalDay = 2 },
				new NpcDailyOutfitRecord { NpcName = "Sam", HatId = "(H)54", HatDisplayName = "宽松毛线帽", Day = 2, Year = 1, Season = "spring", TotalDay = 2 }
			}
		}, year: 1);

		NpcWardrobeRules.ApplyRollToBook(book, new NpcWardrobeRollResult
		{
			TotalDay = 3,
			Day = 3,
			Year = 1,
			Season = "spring",
			Outfits =
			{
				new NpcDailyOutfitRecord { NpcName = "Haley", HatId = "(H)77", HatDisplayName = "粉色蝴蝶结", Day = 3, Year = 1, Season = "spring", TotalDay = 3 },
				new NpcDailyOutfitRecord { NpcName = "Emily", HatId = "(H)13", HatDisplayName = "热带风小发卡", Day = 3, Year = 1, Season = "spring", TotalDay = 3 },
				new NpcDailyOutfitRecord { NpcName = "Sam", HatId = "(H)20", HatDisplayName = "凉帽", Day = 3, Year = 1, Season = "spring", TotalDay = 3 }
			}
		}, year: 1);

		// 第 2 年统计：Abigail 1 次（与第 1 年隔离）
		NpcWardrobeRules.ApplyRollToBook(book, new NpcWardrobeRollResult
		{
			TotalDay = 113,
			Day = 1,
			Year = 2,
			Season = "spring",
			Outfits =
			{
				new NpcDailyOutfitRecord { NpcName = "Abigail", HatId = "(H)70", HatDisplayName = "女巫帽", Day = 1, Year = 2, Season = "spring", TotalDay = 113 }
			}
		}, year: 2);

		(string y1Champ, int y1Count) = NpcWardrobeRules.GetTopFashionVillager(book, year: 1);
		Assert.Equal("Haley", y1Champ, ignoreCase: true);
		Assert.Equal(3, y1Count);

		(string y2Champ, int y2Count) = NpcWardrobeRules.GetTopFashionVillager(book, year: 2);
		Assert.Equal("Abigail", y2Champ);
		Assert.Equal(1, y2Count);

		(string y3Champ, int y3Count) = NpcWardrobeRules.GetTopFashionVillager(book, year: 3);
		Assert.Equal("", y3Champ);
		Assert.Equal(0, y3Count);

		// 平票时按名字字母序稳定决胜（Emily 在 Sam 前）
		IReadOnlyList<(string NpcName, int Count)> board = NpcWardrobeRules.GetYearlyLeaderboard(book, year: 1, topN: 3);
		Assert.Equal(3, board.Count);
		Assert.Equal("Haley", board[0].NpcName, ignoreCase: true);
		Assert.Equal("Emily", board[1].NpcName, ignoreCase: true);
		Assert.Equal("Sam", board[2].NpcName, ignoreCase: true);

		// DocumentStore 持久化往返测试（含 Dictionary<int, Dictionary<string, int>>）
		MemoryBackend backend = new();
		DocumentStore store1 = new(backend, NullLog.Instance);
		store1.Put(NpcWardrobeBook.Path, NpcWardrobeBook.Doc, book);
		Assert.Equal(1, store1.Commit());

		DocumentStore store2 = new(backend, NullLog.Instance);
		NpcWardrobeBook loaded = store2.Get(NpcWardrobeBook.Path, NpcWardrobeBook.Doc);
		Assert.Equal(113, loaded.LastRolledTotalDay);
		Assert.Equal(("Haley", 3), NpcWardrobeRules.GetTopFashionVillager(loaded, 1));
		Assert.Equal(("Abigail", 1), NpcWardrobeRules.GetTopFashionVillager(loaded, 2));
	}

	[Fact]
	public void DtoConversionAndVisualHatMap_RoundTripCleanlyWithFashionStateSnapshot()
	{
		NpcDailyOutfitRecord outfit = new()
		{
			NpcName = "Haley",
			HatId = "(H)47",
			HatDisplayName = "时尚帽",
			StyleTag = "borrowed",
			Reason = "跟艾米丽借来换换口味",
			BorrowedFrom = "Emily",
			Day = 12,
			Year = 1,
			Season = "summer",
			TotalDay = 40
		};
		NpcBorrowPairRecord borrow = new()
		{
			PairId = "borrow_40_haley_emily",
			BorrowerNpc = "Haley",
			OwnerNpc = "Emily",
			HatId = "(H)47",
			ItemLabel = "时尚帽",
			Version = 2,
			Returned = false,
			ReturnedByFarmerId = 0,
			Day = 40
		};

		NpcDailyOutfitDto outfitDto = NpcWardrobeRules.ToDto(outfit);
		NpcBorrowPairDto borrowDto = NpcWardrobeRules.ToDto(borrow);

		FashionStateSnapshot snap = new()
		{
			Revision = 9,
			DailyOutfits = { outfitDto },
			BorrowedPairs = { borrowDto }
		};

		JsonSerializerOptions json = new() { PropertyNameCaseInsensitive = true };
		FashionStateSnapshot? restoredSnap = JsonSerializer.Deserialize<FashionStateSnapshot>(JsonSerializer.Serialize(snap, json), json);
		Assert.NotNull(restoredSnap);

		NpcDailyOutfitRecord outfitBack = NpcWardrobeRules.FromDto(restoredSnap!.DailyOutfits[0]);
		Assert.Equal("Haley", outfitBack.NpcName);
		Assert.Equal("(H)47", outfitBack.HatId);
		Assert.Equal("时尚帽", outfitBack.HatDisplayName);
		Assert.Equal("Emily", outfitBack.BorrowedFrom);
		Assert.Equal(40, outfitBack.TotalDay);
		Assert.Equal(12, outfitBack.Day);
		Assert.Equal("summer", outfitBack.Season);
		Assert.Equal(1, outfitBack.Year);

		NpcBorrowPairRecord borrowBack = NpcWardrobeRules.FromDto(restoredSnap.BorrowedPairs[0], fallbackTotalDay: 40);
		Assert.Equal("borrow_40_haley_emily", borrowBack.PairId);
		Assert.Equal("Haley", borrowBack.BorrowerNpc);
		Assert.Equal("Emily", borrowBack.OwnerNpc);
		Assert.Equal("(H)47", borrowBack.HatId);
		Assert.Equal("时尚帽", borrowBack.ItemLabel);
		Assert.Equal(2, borrowBack.Version);
		Assert.False(borrowBack.Returned);

		// 视觉叠帽映射与白名单过滤
		Dictionary<string, string> allHats = NpcWardrobeRules.ToVisualHatMap(new[] { outfitBack });
		Assert.Single(allHats);
		Assert.Equal("(H)47", allHats["Haley"]);

		Dictionary<string, string> filteredHats = NpcWardrobeRules.ToVisualHatMap(restoredSnap.DailyOutfits, npc => !string.Equals(npc, "Haley", StringComparison.OrdinalIgnoreCase));
		Assert.Empty(filteredHats);
	}
}
