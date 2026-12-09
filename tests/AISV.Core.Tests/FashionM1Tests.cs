using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AISV.Core.Ai;
using AISV.Core.Awareness;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Festivals;
using AISV.Core.Looks;
using AISV.Core.Romance;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class FashionM1Tests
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
	public void OutfitSnapshot_SignatureHashIsDeterministicAndSensitiveToAllVisualFields()
	{
		OutfitSnapshot baseline = new OutfitSnapshot
		{
			HatId = "(H)28",
			HatName = "草帽",
			ShirtId = "(S)1000",
			ShirtName = "经典背带衫",
			ShirtColorTag = "蓝",
			PantsId = "(P)0",
			PantsName = "农夫裤",
			PantsColorTag = "黑",
			BootsId = "(B)504",
			BootsName = "皮靴",
			IsSwimwear = false,
			FromDesertMakeover = false,
			MakeoverTheme = "",
			MakeoverDay = 0
		};

		int h1 = baseline.ComputeSignatureHash();
		int h2 = OutfitSnapshot.ComputeHash(
			baseline.HatId,
			baseline.ShirtId,
			baseline.ShirtColorTag,
			baseline.PantsId,
			baseline.PantsColorTag,
			baseline.BootsId,
			baseline.IsSwimwear,
			baseline.FromDesertMakeover,
			baseline.MakeoverTheme,
			baseline.MakeoverDay);
		Assert.Equal(h1, h2);

		// 大小写不敏感
		OutfitSnapshot upper = new OutfitSnapshot
		{
			HatId = "(h)28",
			ShirtId = "(s)1000",
			ShirtColorTag = "蓝",
			PantsId = "(p)0",
			PantsColorTag = "黑",
			BootsId = "(b)504"
		};
		Assert.Equal(h1, upper.ComputeSignatureHash());

		// 改变任一视觉字段均改变签名
		baseline.HatId = "(H)10";
		Assert.NotEqual(h1, baseline.ComputeSignatureHash());
		baseline.HatId = "(H)28";
		baseline.IsSwimwear = true;
		Assert.NotEqual(h1, baseline.ComputeSignatureHash());
		baseline.IsSwimwear = false;
		baseline.FromDesertMakeover = true;
		baseline.MakeoverTheme = "DateGlamour";
		baseline.MakeoverDay = 15;
		Assert.NotEqual(h1, baseline.ComputeSignatureHash());
	}

	[Theory]
	[InlineData(230, 30, 30, "红")]
	[InlineData(240, 140, 20, "橙")]
	[InlineData(240, 220, 30, "黄")]
	[InlineData(40, 180, 60, "绿")]
	[InlineData(30, 100, 220, "蓝")]
	[InlineData(150, 40, 200, "紫")]
	[InlineData(245, 130, 175, "粉")]
	[InlineData(250, 250, 250, "白")]
	[InlineData(15, 15, 15, "黑")]
	[InlineData(130, 130, 130, "灰")]
	[InlineData(135, 80, 40, "棕")]
	public void OutfitSnapshot_ClassifyColorTagMapsRepresentativeRgb(byte r, byte g, byte b, string expected)
	{
		Assert.Equal(expected, OutfitSnapshot.ClassifyColorTag(r, g, b));
	}

	[Fact]
	public void OutfitContrastRule_EvaluatesAllContrastCategoriesWithin24Chars()
	{
		// 1. 冬天户外穿泳装 -> WinterTooLight
		OutfitSnapshot swimwear = new OutfitSnapshot { IsSwimwear = true, ShirtName = "泳衣" };
		OutfitContrastResult winterSwim = OutfitContrastRule.Evaluate(swimwear, "winter", "Town", isRaining: false, isResortOpen: false, todayTotalDay: 90);
		Assert.Equal(OutfitContrastKind.WinterTooLight, winterSwim.Kind);
		Assert.True(winterSwim.HasContrast);
		Assert.InRange(winterSwim.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		// 冬天在姜岛或温泉不算 WinterTooLight，而是 MatchedResort
		OutfitContrastResult islandWinter = OutfitContrastRule.Evaluate(swimwear, "winter", "IslandSouth", isRaining: false, isResortOpen: true, todayTotalDay: 90);
		Assert.Equal(OutfitContrastKind.MatchedResort, islandWinter.Kind);
		Assert.InRange(islandWinter.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		// 2. 海边/度假区穿矿工头盔重装 -> ResortHeavyArmor
		OutfitSnapshot heavy = new OutfitSnapshot { HatName = "骑士头盔", BootsName = "太空靴", ShirtName = "工作服" };
		OutfitContrastResult resortHeavy = OutfitContrastRule.Evaluate(heavy, "summer", "IslandSouth", isRaining: false, isResortOpen: true, todayTotalDay: 40);
		Assert.Equal(OutfitContrastKind.ResortHeavyArmor, resortHeavy.Kind);
		Assert.InRange(resortHeavy.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		// 3. 沙漠节刚换新造型（2 天内） -> DesertMakeoverFresh；过期后回落 None
		OutfitSnapshot desertNew = new OutfitSnapshot
		{
			ShirtName = "流苏上衣",
			ShirtColorTag = "红",
			FromDesertMakeover = true,
			MakeoverTheme = nameof(DesertMakeoverTheme.DateGlamour),
			MakeoverDay = 15
		};
		OutfitContrastResult fresh = OutfitContrastRule.Evaluate(desertNew, "spring", "Town", isRaining: false, isResortOpen: false, todayTotalDay: 16);
		Assert.Equal(OutfitContrastKind.DesertMakeoverFresh, fresh.Kind);
		Assert.InRange(fresh.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		OutfitContrastResult expired = OutfitContrastRule.Evaluate(desertNew, "spring", "Town", isRaining: false, isResortOpen: false, todayTotalDay: 20);
		Assert.Equal(OutfitContrastKind.None, expired.Kind);

		// 4. 海边草帽度假穿搭 -> MatchedResort
		OutfitSnapshot resort = new OutfitSnapshot { HatName = "度假草帽", ShirtName = "夏威夷衬衫", ShirtColorTag = "黄" };
		OutfitContrastResult matchedResort = OutfitContrastRule.Evaluate(resort, "summer", "Beach", isRaining: false, isResortOpen: true, todayTotalDay: 40);
		Assert.Equal(OutfitContrastKind.MatchedResort, matchedResort.Kind);
		Assert.InRange(matchedResort.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		// 5. 搞怪混搭（垃圾桶盖 / 镇上雨天穿泳装） -> QuirkyCombo
		OutfitSnapshot quirky = new OutfitSnapshot { HatName = "垃圾桶盖", ShirtName = "普通上衣" };
		OutfitContrastResult quirkyRes = OutfitContrastRule.Evaluate(quirky, "fall", "Town", isRaining: false, isResortOpen: false, todayTotalDay: 65);
		Assert.Equal(OutfitContrastKind.QuirkyCombo, quirkyRes.Kind);
		Assert.InRange(quirkyRes.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		OutfitContrastResult rainSwim = OutfitContrastRule.Evaluate(swimwear, "summer", "Town", isRaining: true, isResortOpen: false, todayTotalDay: 40);
		Assert.Equal(OutfitContrastKind.QuirkyCombo, rainSwim.Kind);
		Assert.InRange(rainSwim.Brief.Length, 1, OutfitContrastResult.MaxBriefChars);

		// 6. 普通日常装 -> None
		OutfitSnapshot plain = new OutfitSnapshot { ShirtName = "工作衬衫", ShirtColorTag = "蓝", PantsName = "牛仔裤", PantsColorTag = "蓝" };
		OutfitContrastResult none = OutfitContrastRule.Evaluate(plain, "spring", "Town", isRaining: false, isResortOpen: false, todayTotalDay: 5);
		Assert.Equal(OutfitContrastKind.None, none.Kind);
		Assert.False(none.HasContrast);
		Assert.Equal("", none.Brief);
	}

	[Fact]
	public void DateDressRequest_MatchesAndFormatPromptLineWorkTogether()
	{
		DateDressRequest blueStraw = new DateDressRequest
		{
			NpcName = "Haley",
			Keyword = "度假",
			ColorTag = "蓝",
			AccessoryHint = "草帽",
			TargetDay = 42,
			DisplayPrompt = "穿蓝色系或戴草帽吧。"
		};

		OutfitSnapshot blueShirt = new OutfitSnapshot { ShirtName = "海风衬衫", ShirtColorTag = "蓝", PantsName = "长裤" };
		OutfitSnapshot englishBlue = new OutfitSnapshot { ShirtName = "Navy Pullover", ShirtColorTag = "blue" };
		OutfitSnapshot strawHat = new OutfitSnapshot { HatName = "草帽", ShirtName = "红毛衣", ShirtColorTag = "红" };
		OutfitSnapshot mismatch = new OutfitSnapshot { HatName = "骑士头盔", ShirtName = "红铠甲", ShirtColorTag = "红", PantsColorTag = "黑" };

		Assert.True(OutfitContrastRule.MatchesRequest(blueShirt, blueStraw));
		Assert.True(blueStraw.Matches(englishBlue));
		Assert.True(DateDressRequest.MatchesRequest(strawHat, blueStraw));
		Assert.False(OutfitContrastRule.MatchesRequest(mismatch, blueStraw));
		Assert.False(OutfitContrastRule.MatchesRequest(blueShirt, new DateDressRequest()));
		Assert.False(OutfitContrastRule.MatchesRequest(null, blueStraw));

		OutfitContrastResult contrast = OutfitContrastRule.Evaluate(strawHat, "summer", "Beach", false, true, 42);
		string promptLine = OutfitContrastRule.FormatPromptLine(strawHat, contrast, blueStraw);
		Assert.Contains("【农夫今日穿搭】", promptLine);
		Assert.Contains("草帽", promptLine);
		Assert.Contains(contrast.Brief, promptLine);
		Assert.Contains("贴合", promptLine);
	}

	[Fact]
	public void FormalDateRules_DressBonusAndPickDressRequest()
	{
		Assert.Equal(80, FormalDateRules.ApplyDressBonus(80, matched: false));
		Assert.Equal(92, FormalDateRules.ApplyDressBonus(80, matched: true));
		Assert.Equal(12, FormalDateRules.ComputeDressBonusDelta(80, matched: true));
		Assert.Equal(0, FormalDateRules.ComputeDressBonusDelta(80, matched: false));
		Assert.Equal(100, FormalDateRules.ApplyDressBonus(95, matched: true));
		Assert.Equal(0, FormalDateRules.ApplyDressBonus(0, matched: true));
		Assert.Equal(0, FormalDateRules.ApplyDressBonus(-10, matched: true));
		Assert.Equal(2, FormalDateRules.ApplyDressBonus(1, matched: true));

		foreach (FormalVenueId venue in Enum.GetValues<FormalVenueId>())
		{
			DateDressRequest r1 = FormalDateRules.PickDressRequest("Haley", venue, seed: 123, targetDay: 45);
			DateDressRequest r2 = FormalDateRules.PickDressRequest("Haley", venue, seed: 123, targetDay: 45);
			Assert.Equal("Haley", r1.NpcName);
			Assert.Equal(45, r1.TargetDay);
			Assert.False(r1.Sent);
			Assert.False(string.IsNullOrWhiteSpace(r1.DisplayPrompt));
			Assert.False(string.IsNullOrWhiteSpace(r1.ColorTag));
			Assert.Equal(r1.Keyword, r2.Keyword);
			Assert.Equal(r1.ColorTag, r2.ColorTag);
			Assert.Equal(r1.AccessoryHint, r2.AccessoryHint);

			// 所选愿望一定能被对应色系穿搭命中
			OutfitSnapshot matching = new OutfitSnapshot { ShirtColorTag = r1.ColorTag, ShirtName = "测试上衣" };
			Assert.True(r1.Matches(matching));
		}
	}

	[Fact]
	public void WardrobeEscrow_IsolatesByFarmerPersistsAndNeverOverwritesManualGear()
	{
		Assert.Equal("wardrobe/escrow_1001.json", WardrobeEscrowRecord.PathFor(1001));
		Assert.NotEqual(WardrobeEscrowRecord.PathFor(1001), WardrobeEscrowRecord.PathFor(2002));

		WardrobeEscrowRecord session = WardrobeEscrowRules.CreateSession(1001, enteredDay: 35, enteredLocation: "IslandSouth");
		Assert.True(session.IsActive);
		Assert.False(WardrobeEscrowRules.CanEnterEscrow(session));
		Assert.False(string.IsNullOrWhiteSpace(session.Token));
		Assert.NotEqual(session.Token, WardrobeEscrowRules.NewToken(1001, 35));

		session.SetSlot(new WardrobeEscrowSlot
		{
			SlotName = WardrobeEscrowRules.SlotHat,
			OriginalItemXml = "<Hat><itemId>28</itemId></Hat>",
			OriginalQualifiedId = "(H)28",
			OriginalDisplayName = "草帽",
			TempToken = session.Token
		});
		session.SetSlot(new WardrobeEscrowSlot
		{
			SlotName = WardrobeEscrowRules.SlotShirt,
			OriginalItemXml = "<Clothing><itemId>1000</itemId></Clothing>",
			OriginalQualifiedId = "(S)1000",
			OriginalDisplayName = "白衬衫",
			TempToken = session.Token
		});
		session.SetSlot(new WardrobeEscrowSlot
		{
			SlotName = WardrobeEscrowRules.SlotPants,
			OriginalItemXml = "",
			OriginalQualifiedId = "",
			OriginalDisplayName = "",
			TempToken = session.Token
		});
		session.SetSlot(new WardrobeEscrowSlot
		{
			SlotName = WardrobeEscrowRules.SlotBoots,
			OriginalItemXml = "<Boots><itemId>514</itemId></Boots>",
			OriginalQualifiedId = "(B)514",
			OriginalDisplayName = "太空靴",
			TempToken = session.Token
		});

		// DocumentStore 持久化往返（按 FarmerId 独立文件）
		MemoryBackend backend = new MemoryBackend();
		DocumentStore store1 = new DocumentStore(backend, NullLog.Instance);
		store1.Put(WardrobeEscrowRecord.PathFor(1001), WardrobeEscrowRecord.DocFor(1001), session);
		Assert.Equal(1, store1.Commit());

		DocumentStore store2 = new DocumentStore(backend, NullLog.Instance);
		WardrobeEscrowRecord loaded = store2.Get(WardrobeEscrowRecord.PathFor(1001), WardrobeEscrowRecord.DocFor(1001));
		Assert.True(loaded.IsActive);
		Assert.Equal(session.Token, loaded.Token);
		Assert.Equal(4, loaded.Slots.Count);

		// 还原规则测试：
		// 1) 当前槽穿着匹配临时装且托管了原装 -> RestoreToSlot
		Assert.Equal(
			EscrowSlotRestoreAction.RestoreToSlot,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("hat"), currentSlotIsEmpty: false, currentSlotTempToken: loaded.Token));

		// 2) 当前槽为空且托管了原装 -> RestoreToSlot
		Assert.Equal(
			EscrowSlotRestoreAction.RestoreToSlot,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("shirt"), currentSlotIsEmpty: true, currentSlotTempToken: null));

		// 3) 玩家手动换上了真装备（无 TempToken 或 Token 不匹配）且托管了原装 -> ReturnOriginalToInventory（绝不覆盖真装备！）
		Assert.Equal(
			EscrowSlotRestoreAction.ReturnOriginalToInventory,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("boots"), currentSlotIsEmpty: false, currentSlotTempToken: null));
		Assert.Equal(
			EscrowSlotRestoreAction.ReturnOriginalToInventory,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("boots"), currentSlotIsEmpty: false, currentSlotTempToken: "other_token"));

		// 4) 原先空槽、当前穿着匹配临时装 -> ClearTempOnly
		Assert.Equal(
			EscrowSlotRestoreAction.ClearTempOnly,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("pants"), currentSlotIsEmpty: false, currentSlotTempToken: loaded.Token));

		// 5) 原先空槽、玩家自己换了真裤子 -> Skip（不动玩家的新裤子）
		Assert.Equal(
			EscrowSlotRestoreAction.Skip,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("pants"), currentSlotIsEmpty: false, currentSlotTempToken: null));

		// 6) 原先空槽、现在也空 -> Skip
		Assert.Equal(
			EscrowSlotRestoreAction.Skip,
			WardrobeEscrowRules.DecideSlotRestore(loaded.GetSlot("pants"), currentSlotIsEmpty: true, currentSlotTempToken: null));

		WardrobeEscrowRules.ClearSession(loaded);
		Assert.False(loaded.IsActive);
		Assert.True(WardrobeEscrowRules.CanEnterEscrow(loaded));
		Assert.Empty(loaded.Slots);
	}

	[Fact]
	public void FashionSyncModels_AllDtosAndRpcsRoundTripThroughJson()
	{
		JsonSerializerOptions json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

		FashionStateSnapshot snap = new FashionStateSnapshot
		{
			Revision = 7,
			BeachLockedNpcs = { "Haley", "Emily" },
			DailyOutfits =
			{
				new NpcDailyOutfitDto
				{
					NpcName = "Haley",
					HatId = "(H)28",
					HatName = "草帽",
					StyleTag = "summer",
					Reason = "晴天逛街",
					BorrowedFrom = "Emily",
					TotalDay = 42
				}
			},
			BorrowedPairs =
			{
				new NpcBorrowPairDto
				{
					PairId = "pair_1",
					OwnerNpc = "Emily",
					BorrowerNpc = "Haley",
					ItemId = "(H)28",
					ItemName = "草帽",
					Version = 2,
					Returned = false,
					ReturnedByFarmerId = 0
				}
			},
			ExhibitVotes = { ["photo_1"] = 3 },
			SaloonVouchersByFarmer = { [1001] = 250, [2002] = 100 },
			MasqueradeActive = true,
			MasqueradeTheme = "星夜复古",
			MasqueradeVenue = "Saloon",
			MasqueradeAnchorX = 24,
			MasqueradeAnchorY = 19,
			MasqueradePhase = "runway",
			MasqueradeActors =
			{
				new MasqueradeActorDto
				{
					ActorId = "farmer:2002",
					DisplayName = "客机农夫",
					IsFarmer = true,
					FarmerId = 2002,
					OutfitSummary = "红夹克配礼帽",
					HatId = "(H)10",
					QueueOrder = 1
				}
			},
			MasqueradeScores =
			{
				new MasqueradeScoreDto
				{
					ActorId = "farmer:2002",
					DisplayName = "客机农夫",
					IsFarmer = true,
					FarmerId = 2002,
					Score = 94,
					Rank = 1,
					JudgeComment = "气场拉满"
				}
			},
			CurfewCleared = false
		};

		FashionStateSnapshot? snapBack = JsonSerializer.Deserialize<FashionStateSnapshot>(JsonSerializer.Serialize(snap, json), json);
		Assert.NotNull(snapBack);
		Assert.Equal(7, snapBack!.Revision);
		Assert.Equal(new[] { "Haley", "Emily" }, snapBack.BeachLockedNpcs);
		Assert.Single(snapBack.DailyOutfits);
		Assert.Equal("Emily", snapBack.DailyOutfits[0].BorrowedFrom);
		Assert.Single(snapBack.BorrowedPairs);
		Assert.Equal(2, snapBack.BorrowedPairs[0].Version);
		Assert.Equal(3, snapBack.ExhibitVotes["photo_1"]);
		Assert.Equal(250, snapBack.SaloonVouchersByFarmer[1001]);
		Assert.True(snapBack.MasqueradeActive);
		Assert.Equal(24, snapBack.MasqueradeAnchorX);
		Assert.Equal(94, snapBack.MasqueradeScores[0].Score);

		// 验证全部 RPC 记录均可稳定 JSON 序列化/反序列化
		DesertMakeoverReport makeover = new(2002, "小农", 1, 15, "spring", "Emily", "DateGlamour", "亮片礼服", "很适合你", "act-1");
		Assert.Equal(makeover, JsonSerializer.Deserialize<DesertMakeoverReport>(JsonSerializer.Serialize(makeover, json), json));

		EntityHatReport entityHat = new(2002, "小农", 16, "Farm", "Horse", "horse_1", "小马", "(H)28", "草帽", "act-2");
		Assert.Equal(entityHat, JsonSerializer.Deserialize<EntityHatReport>(JsonSerializer.Serialize(entityHat, json), json));

		BorrowReturnRequest brReq = new(2002, "小农", "pair_1", 2, "act-3");
		Assert.Equal(brReq, JsonSerializer.Deserialize<BorrowReturnRequest>(JsonSerializer.Serialize(brReq, json), json));

		BorrowReturnReply brRep = new(true, 3, false, "已归还", "Emily", "Haley", 25);
		Assert.Equal(brRep, JsonSerializer.Deserialize<BorrowReturnReply>(JsonSerializer.Serialize(brRep, json), json));

		PhotoChunkRequest pcReq = new(2002, "p1", "p1.png", 0);
		Assert.Equal(pcReq, JsonSerializer.Deserialize<PhotoChunkRequest>(JsonSerializer.Serialize(pcReq, json), json));

		PhotoChunkPacket pcPkt = new("p1", "p1.png", 0, 2, 12000, "abcdef", "AQID");
		Assert.Equal(pcPkt, JsonSerializer.Deserialize<PhotoChunkPacket>(JsonSerializer.Serialize(pcPkt, json), json));

		ExhibitVoteRequest evReq = new(2002, "小农", "1_summer", "p1", "act-4");
		Assert.Equal(evReq, JsonSerializer.Deserialize<ExhibitVoteRequest>(JsonSerializer.Serialize(evReq, json), json));

		ExhibitVoteReply evRep = new(true, false, 4, "投票成功");
		Assert.Equal(evRep, JsonSerializer.Deserialize<ExhibitVoteReply>(JsonSerializer.Serialize(evRep, json), json));

		MasqueradeEnterRequest mqReq = new(2002, "小农", "复古红", "(H)10", "act-5");
		Assert.Equal(mqReq, JsonSerializer.Deserialize<MasqueradeEnterRequest>(JsonSerializer.Serialize(mqReq, json), json));

		MasqueradeEnterReply mqRep = new(true, 2, "已排入走秀队列");
		Assert.Equal(mqRep, JsonSerializer.Deserialize<MasqueradeEnterReply>(JsonSerializer.Serialize(mqRep, json), json));

		QuizClaimRequest qcReq = new(2002, "小农", 42, 3, 200, "settle-1");
		Assert.Equal(qcReq, JsonSerializer.Deserialize<QuizClaimRequest>(JsonSerializer.Serialize(qcReq, json), json));

		QuizClaimReply qcRep = new(true, false, 150, 50, 50, "已核销");
		Assert.Equal(qcRep, JsonSerializer.Deserialize<QuizClaimReply>(JsonSerializer.Serialize(qcRep, json), json));

		VoucherSpendRequest vsReq = new(2002, "小农", 50, "settle-2", 4);
		Assert.Equal(vsReq, JsonSerializer.Deserialize<VoucherSpendRequest>(JsonSerializer.Serialize(vsReq, json), json));

		VoucherSpendReply vsRep = new(true, false, 50, 0, 5, "已抵扣");
		Assert.Equal(vsRep, JsonSerializer.Deserialize<VoucherSpendReply>(JsonSerializer.Serialize(vsRep, json), json));

		FashionNotice notice = new("makeover", "沙漠节换装完成", "DesertFestival", 2002, "act-6", "reward");
		Assert.Equal(notice, JsonSerializer.Deserialize<FashionNotice>(JsonSerializer.Serialize(notice, json), json));

		Assert.Equal(8192, FashionNetOps.MaxPhotoChunkRawBytes);
	}

	[Fact]
	public void IdempotencyLedger_Enforces128CapacityCaseInsensitiveDedupeAndFifoEviction()
	{
		IdempotencyLedger ledger = new IdempotencyLedger();
		Assert.Equal(128, ledger.Capacity);
		Assert.Equal(0, ledger.Count);

		// 拒绝空白键
		Assert.False(ledger.TryRecord(null));
		Assert.False(ledger.TryRecord("   "));
		Assert.Equal(0, ledger.Count);

		// 大小写不敏感去重
		Assert.True(ledger.TryRecord("settle_0"));
		Assert.False(ledger.TryRecord("SETTLE_0"));
		Assert.True(ledger.Contains("settle_0"));
		Assert.Equal(1, ledger.Count);

		// 填满至 128 条后，第 129 条淘汰最早的 settle_0
		for (int i = 1; i < 128; i++)
		{
			Assert.True(ledger.TryRecord($"settle_{i}"));
		}
		Assert.Equal(128, ledger.Count);
		Assert.True(ledger.Contains("settle_0"));

		Assert.True(ledger.TryRecord("settle_128"));
		Assert.Equal(128, ledger.Count);
		Assert.False(ledger.Contains("settle_0"));
		Assert.True(ledger.Contains("settle_1"));
		Assert.True(ledger.Contains("settle_128"));

		// 被淘汰的最旧键可以再次登记
		Assert.True(ledger.TryRecord("settle_0"));
		Assert.False(ledger.Contains("settle_1"));

		ledger.Clear();
		Assert.Equal(0, ledger.Count);
		Assert.Empty(ledger.Snapshot());
	}

	[Fact]
	public void ModConfig_FashionDefaultsAndNormalize()
	{
		ModConfig defaults = new ModConfig();
		Assert.True(defaults.EnableFashionEcosystem);
		Assert.True(defaults.AutoResortAttire);
		Assert.True(defaults.EnableNpcDailyOutfits);
		Assert.True(defaults.EnableNpcAutoPhotos);
		Assert.True(defaults.EnableMasqueradeBall);
		Assert.True(defaults.EnableFashionCuriosities);
		Assert.Equal("", defaults.ResortHatId);
		Assert.Equal("", defaults.ResortShirtId);
		Assert.Equal("", defaults.ResortPantsId);

		ModConfig dirty = new ModConfig
		{
			EnableFashionEcosystem = false,
			AutoResortAttire = false,
			ResortHatId = "  (H)28\r\n ",
			ResortShirtId = null!,
			ResortPantsId = "\t(P)0  "
		}.Normalize();

		Assert.False(dirty.EnableFashionEcosystem);
		Assert.False(dirty.AutoResortAttire);
		Assert.Equal("(H)28", dirty.ResortHatId);
		Assert.Equal("", dirty.ResortShirtId);
		Assert.Equal("(P)0", dirty.ResortPantsId);

		string json = JsonSerializer.Serialize(dirty);
		ModConfig? roundTrip = JsonSerializer.Deserialize<ModConfig>(json)?.Normalize();
		Assert.NotNull(roundTrip);
		Assert.False(roundTrip!.EnableFashionEcosystem);
		Assert.Equal("(H)28", roundTrip.ResortHatId);
		Assert.Equal("(P)0", roundTrip.ResortPantsId);
	}

	[Theory]
	[InlineData("desert_makeover")]
	[InlineData("town_photo_caption")]
	[InlineData("haley_exhibit_review")]
	[InlineData("masquerade_judge")]
	[InlineData("outfit_guess_clues")]
	public void SlotRouter_RoutesFashionRequestsToBackgroundAndFastTier(string requestName)
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify(requestName));
		Assert.Equal(AiSlot.Background, SlotRouter.Classify(requestName.ToUpperInvariant()));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier(requestName));
		Assert.Equal(AiTier.Fast, SlotRouter.ClassifyTier(requestName, new ModConfig { TokenSaverMode = true }));
		Assert.False(SlotRouter.IsEssential(requestName));
	}

	[Fact]
	public void DialogueMaterialAndOpeningTopicOutfit_WorkWithoutBreakingDefaults()
	{
		DialogueMaterial m = new DialogueMaterial();
		Assert.Equal("", m.OutfitContext);
		m.OutfitContext = "【农夫今日穿搭】戴着草帽";
		Assert.Equal("【农夫今日穿搭】戴着草帽", m.OutfitContext);

		// 旧调用不设 HasOutfitHook 时权重为 0，不影响已有开场话题权重
		OpeningTopicInput legacy = new OpeningTopicInput();
		Assert.False(legacy.HasOutfitHook);
		Assert.DoesNotContain(OpeningTopicPicker.Weights(legacy), w => w.Topic == OpeningTopic.Outfit);

		// 命中 HasOutfitHook 时加权重 38，并映射到 focus_outfit
		OpeningTopicInput hooked = new OpeningTopicInput { HasOutfitHook = true };
		Assert.Equal(38, OpeningTopicPicker.Weights(hooked).Single(w => w.Topic == OpeningTopic.Outfit).Weight);
		Assert.Equal("focus_outfit", OpeningTopicPicker.FocusTemplate(OpeningTopic.Outfit));

		string promptPath = Path.Combine(RepoRoot(), "src", "AISV.Mod", "assets", "prompts", "focus_outfit.txt");
		Assert.True(File.Exists(promptPath));
		string focusText = File.ReadAllText(promptPath).Trim();
		Assert.InRange(focusText.Length, 10, 120);
	}

	[Fact]
	public void PassiveFestivalDesertFestival_LoadsAndMatchesWithoutAffectingActiveFestivals()
	{
		string packsDir = Path.Combine(RepoRoot(), "src", "AISV.Mod", "assets", "festivals");
		IReadOnlyList<FestivalPack> packs = FestivalPacks.Load(packsDir, NullLog.Instance);

		FestivalPack? desert = packs.FirstOrDefault(p => p.Id == "desert_festival");
		Assert.NotNull(desert);
		Assert.Equal("沙漠节", desert!.Name);
		Assert.True(desert.Detection.PassiveFestival);
		Assert.Equal("DesertFestival", desert.Detection.PassiveFestivalId);
		Assert.False(string.IsNullOrWhiteSpace(desert.Direction));
		Assert.False(string.IsNullOrWhiteSpace(desert.Gossip.Summary));

		// 被动节日绝不误命中主动节日 Matches
		Assert.False(desert.Detection.Matches("spring", 15, "DesertFestival", "DesertFestival", null));
		Assert.False(desert.Detection.Matches("spring", 15, "Temp", "Temp", null));

		// 被动节日精确匹配 DesertFestival ID 与地图
		Assert.True(desert.Detection.MatchesPassive("DesertFestival", "DesertFestival", "DesertFestival"));
		Assert.True(desert.Detection.MatchesPassive("desertfestival", "DesertFestival", ""));
		Assert.False(desert.Detection.MatchesPassive("TroutDerby", "DesertFestival", "DesertFestival"));
		Assert.False(desert.Detection.MatchesPassive("DesertFestival", "Town", "Town"));
		Assert.True(desert.Detection.MatchesPassive(id => id == "DesertFestival", "DesertFestival", "DesertFestival"));
		Assert.False(desert.Detection.MatchesPassive(id => false, "DesertFestival", "DesertFestival"));

		// 既有 10 个主动节日不受影响
		IReadOnlyList<FestivalPack> activePacks = packs.Where(p => !p.Detection.PassiveFestival).ToList();
		Assert.Equal(10, activePacks.Count);
		Assert.Equal("egg_festival", activePacks.First(p => p.Detection.Matches("spring", 13, "Temp", "Temp", null)).Id);
		Assert.Equal("flower_dance", activePacks.First(p => p.Detection.Matches("spring", 24, "Temp", "Temp", null)).Id);
	}

	[Fact]
	public void AwarenessCatalog_IncludesOutfitSightingAndEntityHatPrankCleanly()
	{
		string catalogPath = Path.Combine(RepoRoot(), "src", "AISV.Mod", "assets", "awareness", "catalog.json");
		SightingCatalog catalog = SightingCatalog.Parse(File.ReadAllText(catalogPath));
		Assert.Empty(catalog.Problems);

		EventDefinition outfit = catalog.Get("outfit_sighting");
		Assert.True(outfit.IsKnown);
		Assert.True(outfit.HasPhrases);
		Assert.NotNull(outfit.Callout);
		Assert.True(outfit.Callout!.HasLines);
		Assert.Contains("{farmer}", catalog.Reaction("outfit_sighting").Title);

		EventDefinition entityHat = catalog.Get("entity_hat_prank");
		Assert.True(entityHat.IsKnown);
		Assert.True(entityHat.HasPhrases);
		Assert.NotNull(entityHat.Callout);
		Assert.True(entityHat.Callout!.HasLines);
		Assert.Contains("{farmer}", catalog.Reaction("entity_hat_prank").Title);

		SightingWriter writer = new SightingWriter(() => catalog);
		Sighting s1 = new Sighting
		{
			EventId = "15:1000:outfit_sighting:1",
			Act = "Custom",
			Doer = "阿哲",
			Place = "Town",
			OnDay = 15,
			Clock = 1000
		};
		s1.Facts["actionId"] = "outfit_sighting";
		s1.Facts["contrast"] = "WinterTooLight";
		s1.Facts["brief"] = "寒冬腊月穿泳装出门，真是抗冻";
		string line1 = writer.Sentence(s1, new Witness { Who = "Emily", FirstHand = true });
		Assert.Contains("大冬天穿得单薄极了", line1);
		Assert.Contains("寒冬腊月穿泳装出门", line1);

		Sighting s2 = new Sighting
		{
			EventId = "15:1100:entity_hat_prank:1",
			Act = "Custom",
			Doer = "阿哲",
			Place = "Farm",
			OnDay = 15,
			Clock = 1100
		};
		s2.Facts["actionId"] = "entity_hat_prank";
		s2.Facts["entity"] = "海胆";
		s2.Facts["hat"] = "草帽";
		string line2 = writer.Sentence(s2, new Witness { Who = "Haley", FirstHand = true });
		Assert.Contains("海胆", line2);
		Assert.Contains("草帽", line2);
	}

	[Fact]
	public void FormalDateRules_SafeSlicePreservesDressPolaroidTagWithinCap()
	{
		const string tag = "·约定穿搭";
		string longCaption = "星露谷海边晚霞微风与你的温柔笑容";
		int prefixBudget = Math.Max(1, FormalDateRules.MaxPolaroidCaptionChars - tag.Length);
		string combined = FormalDateRules.SafeSlice(longCaption, prefixBudget).TrimEnd() + tag;

		Assert.True(combined.Length <= FormalDateRules.MaxPolaroidCaptionChars);
		Assert.EndsWith(tag, combined, StringComparison.Ordinal);
		Assert.Equal(combined, FormalDateRules.TrimCaption(combined, FormalVenueId.BeachSunset, "Haley"));
	}
}
