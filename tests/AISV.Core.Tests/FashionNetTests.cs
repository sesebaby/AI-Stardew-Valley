using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Apps;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using AISV.Core.Storage;
using AISV.Core.World.Ledger;
using Xunit;

namespace AISV.Core.Tests;

/// <summary>
/// v1.1.0 风尚与影像联机同步模型、幂等去重、互借 CAS、摄影展投票、抵用券账本与多农夫舞会仲裁单元测试。
/// </summary>
public class FashionNetTests
{
	private static readonly JsonSerializerOptions CamelCaseOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase
	};

	private static readonly JsonSerializerOptions CaseInsensitiveOptions = new()
	{
		PropertyNameCaseInsensitive = true
	};

	[Fact]
	public void FashionStateSnapshot_AllFieldsRoundTripAndCaseInsensitiveDeserialize()
	{
		FashionStateSnapshot original = new()
		{
			Revision = 42,
			BeachLockedNpcs = new List<string> { "Haley", "Emily", "Alex" },
			DailyOutfits = new List<NpcDailyOutfitDto>
			{
				new()
				{
					NpcName = "Emily",
					HatId = "(H)88",
					HatName = "太阳镜",
					StyleTag = "borrowed",
					Reason = "跟海莉借来换换口味",
					BorrowedFrom = "Haley",
					TotalDay = 43
				},
				new()
				{
					NpcName = "Sam",
					HatId = "(H)54",
					HatName = "宽松毛线帽",
					StyleTag = "cheerful",
					Reason = "今天心情很好",
					BorrowedFrom = "",
					TotalDay = 43
				}
			},
			BorrowedPairs = new List<NpcBorrowPairDto>
			{
				new()
				{
					PairId = "borrow_43_emily_haley",
					OwnerNpc = "Haley",
					BorrowerNpc = "Emily",
					ItemId = "(H)88",
					ItemName = "太阳镜",
					Version = 2,
					Returned = true,
					ReturnedByFarmerId = 2002L
				}
			},
			ExhibitVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
			{
				["Photo_Spring_01"] = 5,
				["photo_spring_02"] = 3
			},
			SaloonVouchersByFarmer = new Dictionary<long, int>
			{
				[1001L] = 350,
				[2002L] = 820
			},
			SaloonVoucherEpoch = 9,
			MasqueradeActive = true,
			MasqueradeThemeId = "starlight_gala",
			MasqueradeTheme = "星光复古之夜",
			MasqueradeVenue = "Saloon",
			MasqueradeAnchorX = 24,
			MasqueradeAnchorY = 19,
			MasqueradePhase = MasqueradePhase.Judging,
			MasqueradeActors = new List<MasqueradeActorDto>
			{
				new()
				{
					ActorId = "farmer:1001",
					DisplayName = "房主阿星",
					IsFarmer = true,
					FarmerId = 1001L,
					OutfitSummary = "大礼帽 + 复古西装",
					HatId = "(H)2",
					QueueOrder = 1
				},
				new()
				{
					ActorId = "farmer:2002",
					DisplayName = "帮手小月",
					IsFarmer = true,
					FarmerId = 2002L,
					OutfitSummary = "三重冕 + 丝绒礼服",
					HatId = "(H)26",
					QueueOrder = 2
				}
			},
			MasqueradeScores = new List<MasqueradeScoreDto>
			{
				new()
				{
					ActorId = "farmer:1001",
					DisplayName = "房主阿星",
					IsFarmer = true,
					FarmerId = 1001L,
					Score = 95,
					Rank = 1,
					JudgeComment = "艾米丽：全场焦点实至名归！"
				},
				new()
				{
					ActorId = "farmer:2002",
					DisplayName = "帮手小月",
					IsFarmer = true,
					FarmerId = 2002L,
					Score = 95,
					Rank = 2,
					JudgeComment = "海莉：灯光下质感拉满！"
				}
			},
			CurfewCleared = true
		};

		// 默认构造的 ExhibitVotes 具备大小写不敏感比较器
		Assert.Equal(5, original.ExhibitVotes["photo_spring_01"]);
		Assert.Equal(3, original.ExhibitVotes["PHOTO_SPRING_02"]);

		// 1) 标准 PascalCase JSON 往返
		string pascalJson = JsonSerializer.Serialize(original);
		FashionStateSnapshot? rtPascal = JsonSerializer.Deserialize<FashionStateSnapshot>(pascalJson);
		Assert.NotNull(rtPascal);
		AssertSnapshotEqual(original, rtPascal!);

		// 2) camelCase / 大小写不敏感 JSON 反序列化往返
		string camelJson = JsonSerializer.Serialize(original, CamelCaseOptions);
		Assert.Contains("\"revision\":42", camelJson, StringComparison.Ordinal);
		Assert.Contains("\"curfewCleared\":true", camelJson, StringComparison.Ordinal);
		FashionStateSnapshot? rtCamel = JsonSerializer.Deserialize<FashionStateSnapshot>(camelJson, CaseInsensitiveOptions);
		Assert.NotNull(rtCamel);
		AssertSnapshotEqual(original, rtCamel!);

		// 3) 空 JSON 对象反序列化安全落回非空默认值
		FashionStateSnapshot? empty = JsonSerializer.Deserialize<FashionStateSnapshot>("{}");
		Assert.NotNull(empty);
		Assert.Equal(0, empty!.Revision);
		Assert.NotNull(empty.BeachLockedNpcs);
		Assert.NotNull(empty.DailyOutfits);
		Assert.NotNull(empty.BorrowedPairs);
		Assert.NotNull(empty.ExhibitVotes);
		Assert.NotNull(empty.SaloonVouchersByFarmer);
		Assert.NotNull(empty.MasqueradeActors);
		Assert.NotNull(empty.MasqueradeScores);
		Assert.False(empty.MasqueradeActive);
		Assert.False(empty.CurfewCleared);
	}

	[Fact]
	public void FashionNetOps_AllConstantsAreUniqueAndMaxPhotoChunkIs8192()
	{
		Assert.Equal(8192, FashionNetOps.MaxPhotoChunkRawBytes);

		string[] expectedOps =
		{
			FashionNetOps.StateChannel,
			FashionNetOps.StatePushOp,
			FashionNetOps.DesertMakeoverOp,
			FashionNetOps.EntityHatOp,
			FashionNetOps.ReturnBorrowedOp,
			FashionNetOps.PhotoUploadOp,
			FashionNetOps.PhotoChunkReqOp,
			FashionNetOps.PhotoChunkPushOp,
			FashionNetOps.ExhibitVoteOp,
			FashionNetOps.MasqueradeEnterOp,
			FashionNetOps.QuizClaimOp,
			FashionNetOps.VoucherSpendOp,
			FashionNetOps.NoticeOp
		};

		// 通过反射核对 FashionNetOps 全部公开字符串常量，避免新增常量漏测
		string[] reflectedOps = typeof(FashionNetOps)
			.GetFields(BindingFlags.Public | BindingFlags.Static)
			.Where(f => f.IsLiteral && f.FieldType == typeof(string))
			.Select(f => (string)f.GetRawConstantValue()!)
			.ToArray();

		Assert.Equal(expectedOps.Length, reflectedOps.Length);
		Assert.Equal(expectedOps.Length, reflectedOps.Distinct(StringComparer.OrdinalIgnoreCase).Count());
		Assert.All(reflectedOps, op =>
		{
			Assert.False(string.IsNullOrWhiteSpace(op));
			Assert.StartsWith("fashion.", op, StringComparison.Ordinal);
		});
	}

	[Fact]
	public void AllFashionRpcPayloads_RoundTripThroughJsonIncludingCaseInsensitive()
	{
		byte[] rawChunk = new byte[FashionNetOps.MaxPhotoChunkRawBytes];
		for (int i = 0; i < rawChunk.Length; i++)
		{
			rawChunk[i] = (byte)(i * 31 & 0xFF);
		}
		string chunkSha = Convert.ToHexString(SHA256.HashData(rawChunk)).ToLowerInvariant();
		string chunkB64 = Convert.ToBase64String(rawChunk);

		AssertRpcRoundTrip(new DesertMakeoverReport(
			FarmerId: 2002L,
			FarmerName: "阿星",
			Year: 2,
			Day: 15,
			Season: "spring",
			StylistNpc: "Emily",
			ThemeId: "desert_sunset",
			OutfitSummary: "牛仔帽 + 沙丘斗篷",
			AiComment: "艾米丽：沙漠夕阳配你刚好！",
			ActionId: "desert:2002:43"));

		AssertRpcRoundTrip(new EntityHatReport(
			FarmerId: 2002L,
			FarmerName: "阿星",
			TotalDay: 43,
			LocationName: "Farm",
			EntityKind: "horse",
			EntityKey: "horse:Grover",
			EntityDisplayName: "疾风",
			HatId: "(H)0",
			HatName: "牛仔帽",
			ActionId: "hat:2002:horse:43"));

		AssertRpcRoundTrip(new BorrowReturnRequest(
			FarmerId: 2002L,
			FarmerName: "小月",
			PairId: "borrow_43_emily_haley",
			ExpectedVersion: 1,
			ActionId: "ret:2002:borrow_43_emily_haley"));

		AssertRpcRoundTrip(new BorrowReturnReply(
			Ok: true,
			NewVersion: 2,
			AlreadyReturned: false,
			Message: "已替艾米丽归还给海莉",
			OwnerNpc: "Haley",
			BorrowerNpc: "Emily",
			FriendshipBonus: NpcWardrobeRules.BorrowReturnFriendshipBonus));

		AssertRpcRoundTrip(new PhotoChunkRequest(
			FarmerId: 2002L,
			PhotoId: "photo_001",
			FileName: "photo_001.png",
			StartChunkIndex: 2));

		PhotoChunkPacket packet = AssertRpcRoundTrip(new PhotoChunkPacket(
			PhotoId: "photo_001",
			FileName: "photo_001.png",
			ChunkIndex: 0,
			TotalChunks: 4,
			TotalBytes: FashionNetOps.MaxPhotoChunkRawBytes * 4,
			Sha256: chunkSha,
			DataBase64: chunkB64));
		Assert.Equal(FashionNetOps.MaxPhotoChunkRawBytes, Convert.FromBase64String(packet.DataBase64).Length);

		AssertRpcRoundTrip(new ExhibitVoteRequest(
			FarmerId: 2002L,
			FarmerName: "小月",
			SeasonKey: "1_spring",
			PhotoId: "photo_001",
			ActionId: "vote:2002:1_spring:photo_001"));

		AssertRpcRoundTrip(new ExhibitVoteReply(
			Ok: true,
			Duplicate: false,
			TotalVotes: 4,
			Message: "投票成功"));

		AssertRpcRoundTrip(new MasqueradeEnterRequest(
			FarmerId: 2002L,
			FarmerName: "小月",
			OutfitSummary: "女巫帽 + 森林披风",
			HatId: "(H)70",
			ActionId: "masq:enter:2002:19"));

		AssertRpcRoundTrip(new MasqueradeEnterReply(
			Ok: true,
			QueuePosition: 3,
			Message: "已排入第 3 位登台"));

		AssertRpcRoundTrip(new QuizClaimRequest(
			FarmerId: 2002L,
			FarmerName: "小月",
			TotalDay: 43,
			CorrectCount: 5,
			RewardAmount: LedgerRules.MaxQuizDailyReward,
			SettlementId: "quiz:2002:43"));

		AssertRpcRoundTrip(new QuizClaimReply(
			Ok: true,
			Duplicate: false,
			PaidDownTab: 150,
			AddedVoucher: 200,
			CurrentVoucher: 550,
			Message: "奖励已到账"));

		AssertRpcRoundTrip(new VoucherSpendRequest(
			FarmerId: 2002L,
			FarmerName: "小月",
			RequestedAmount: 220,
			SettlementId: "voucher:2002:tx9",
			ClientEpoch: 5));

		AssertRpcRoundTrip(new VoucherSpendReply(
			Ok: true,
			Duplicate: false,
			ApprovedAmount: 220,
			RemainingVoucher: 330,
			ServerEpoch: 6,
			Message: "已抵扣 220g"));

		AssertRpcRoundTrip(new FashionNotice(
			Kind: "masquerade_award",
			Message: "今晚星落餐吧换装舞会冠军揭晓！",
			TargetId: "masq_19",
			FarmerId: 2002L,
			ActionId: "notice:masq:19",
			SoundName: "reward"));
	}

	[Fact]
	public void IdempotencyLedger_DeduplicatesEvictsFifo128PreservesOrderAndClears()
	{
		Assert.Equal(128, IdempotencyLedger.DefaultCapacity);
		Assert.Equal(1, new IdempotencyLedger(0).Capacity);
		Assert.Equal(1, new IdempotencyLedger(-10).Capacity);

		IdempotencyLedger ledger = new();
		Assert.Equal(128, ledger.Capacity);
		Assert.Equal(0, ledger.Count);

		// 空白或 null 键被拒绝
		Assert.False(ledger.TryRecord(null));
		Assert.False(ledger.TryRecord(""));
		Assert.False(ledger.TryRecord("   "));
		Assert.False(ledger.Contains(null));
		Assert.False(ledger.Contains("   "));
		Assert.Equal(0, ledger.Count);

		// 大小写不敏感且自动 Trim 去重
		Assert.True(ledger.TryRecord("  action:Alpha  "));
		Assert.False(ledger.TryRecord("ACTION:alpha"));
		Assert.True(ledger.Contains("action:alpha"));
		Assert.True(ledger.Contains(" ACTION:ALPHA "));
		Assert.Equal(1, ledger.Count);

		// 重复记录不得破坏 FIFO 队列或误淘汰其他条目
		IdempotencyLedger small = new(capacity: 3);
		Assert.True(small.TryRecord("A"));
		Assert.True(small.TryRecord("B"));
		Assert.True(small.TryRecord("C"));
		Assert.False(small.TryRecord("a"));
		Assert.False(small.TryRecord("B"));
		Assert.Equal(new[] { "A", "B", "C" }, small.Snapshot());

		// 填满默认 128 容量后严格按 FIFO 淘汰最旧键
		ledger.Clear();
		Assert.Equal(0, ledger.Count);
		Assert.Empty(ledger.Snapshot());

		for (int i = 0; i < IdempotencyLedger.DefaultCapacity; i++)
		{
			Assert.True(ledger.TryRecord($"k_{i}"));
		}
		Assert.Equal(128, ledger.Count);
		Assert.True(ledger.Contains("k_0"));
		Assert.True(ledger.Contains("k_127"));

		// 第 129 条挤出 k_0，保留 k_1..k_128
		Assert.True(ledger.TryRecord("k_128"));
		Assert.Equal(128, ledger.Count);
		Assert.False(ledger.Contains("k_0"));
		Assert.True(ledger.Contains("k_1"));
		Assert.True(ledger.Contains("k_128"));

		IReadOnlyList<string> snap = ledger.Snapshot();
		Assert.Equal(128, snap.Count);
		Assert.Equal("k_1", snap[0]);
		Assert.Equal("k_128", snap[^1]);

		// 已淘汰的 k_0 重新入队成功并挤出 k_1
		Assert.True(ledger.TryRecord("k_0"));
		Assert.False(ledger.Contains("k_1"));
		Assert.True(ledger.Contains("k_0"));

		// Clear 后全部重置，历史键可再次登记
		ledger.Clear();
		Assert.Equal(0, ledger.Count);
		Assert.False(ledger.Contains("k_128"));
		Assert.Empty(ledger.Snapshot());
		Assert.True(ledger.TryRecord("k_128"));
		Assert.Equal(1, ledger.Count);
	}

	[Fact]
	public async Task IdempotencyLedger_IsThreadSafeUnderConcurrentContention()
	{
		IdempotencyLedger ledger = new();
		const int racers = 32;
		int wins = 0;
		using ManualResetEventSlim gate = new(false);

		Task[] raceTasks = Enumerable.Range(0, racers).Select(i => Task.Run(() =>
		{
			gate.Wait();
			string key = i % 2 == 0 ? "shared_rpc_key" : " SHARED_RPC_KEY ";
			if (ledger.TryRecord(key))
			{
				Interlocked.Increment(ref wins);
			}
		})).ToArray();

		gate.Set();
		await Task.WhenAll(raceTasks);
		Assert.Equal(1, wins);
		Assert.Equal(1, ledger.Count);

		// 多线程高频写入远超 128 容量：无异常、容量封顶、快照无重复
		ConcurrentBag<Exception> errors = new();
		Parallel.For(0, 1000, i =>
		{
			try
			{
				ledger.TryRecord($"burst_{i % 320}");
				_ = ledger.Contains($"burst_{(i + 7) % 320}");
				if (i % 50 == 0)
				{
					_ = ledger.Snapshot();
				}
			}
			catch (Exception ex)
			{
				errors.Add(ex);
			}
		});

		Assert.Empty(errors);
		Assert.InRange(ledger.Count, 1, IdempotencyLedger.DefaultCapacity);
		IReadOnlyList<string> finalSnap = ledger.Snapshot();
		Assert.Equal(ledger.Count, finalSnap.Count);
		Assert.Equal(finalSnap.Count, finalSnap.Distinct(StringComparer.OrdinalIgnoreCase).Count());
	}

	[Fact]
	public void BorrowReturnCas_IncrementsVersionAndRejectsStaleOrDuplicateReturns()
	{
		NpcWardrobeBook book = new()
		{
			LastRolledTotalDay = 43,
			TodayOutfits = new List<NpcDailyOutfitRecord>
			{
				new()
				{
					NpcName = "Emily",
					HatId = "(H)88",
					HatDisplayName = "太阳镜",
					StyleTag = "borrowed",
					BorrowedFrom = "Haley",
					TotalDay = 43
				},
				new()
				{
					NpcName = "Leah",
					HatId = "(H)42",
					HatDisplayName = "蘑菇帽",
					StyleTag = "fall",
					BorrowedFrom = "",
					TotalDay = 43
				}
			},
			TodayBorrows = new List<NpcBorrowPairRecord>
			{
				new()
				{
					PairId = "borrow_43_emily_haley",
					BorrowerNpc = "Emily",
					OwnerNpc = "Haley",
					HatId = "(H)88",
					ItemLabel = "太阳镜",
					Version = 1,
					Returned = false,
					Day = 43
				}
			}
		};

		// 不存在的 pairId -> not_found
		Assert.False(NpcWardrobeRules.TryReturnBorrowed(book, "missing_pair", 1, 1001L, "房主", 43, out NpcBorrowPairRecord? notFound, out string reasonMissing));
		Assert.Null(notFound);
		Assert.Equal(NpcWardrobeRules.FailNotFound, reasonMissing);

		// 过期/错误 CAS 版本号 -> version_conflict，且不修改原状态与穿搭
		Assert.False(NpcWardrobeRules.TryReturnBorrowed(book, "borrow_43_emily_haley", expectedVersion: 0, 2002L, "帮手", 43, out NpcBorrowPairRecord? conflict, out string reasonConflict));
		Assert.NotNull(conflict);
		Assert.Equal(NpcWardrobeRules.FailVersionConflict, reasonConflict);
		Assert.False(conflict!.Returned);
		Assert.Equal(1, conflict.Version);
		Assert.Equal(2, book.TodayOutfits.Count);

		// 正确版本（v1）CAS 归还成功 -> Version 递增至 2，仅移除借衣人借来的穿搭标记
		Assert.True(NpcWardrobeRules.TryReturnBorrowed(book, "BORROW_43_EMILY_HALEY", expectedVersion: 1, 2002L, "帮手小月", 43, out NpcBorrowPairRecord? returned, out string reasonOk));
		Assert.Equal("", reasonOk);
		Assert.NotNull(returned);
		Assert.True(returned!.Returned);
		Assert.Equal(2, returned.Version);
		Assert.Equal(2002L, returned.ReturnedByFarmerId);
		Assert.Equal("帮手小月", returned.ReturnedByFarmerName);
		Assert.Equal(43, returned.ReturnedDay);
		Assert.Single(book.TodayOutfits);
		Assert.Equal("Leah", book.TodayOutfits[0].NpcName);

		// 二次归还（无论传旧版本 1 还是新版本 2，房主或客机重试）一律拒绝并报 already_returned，Version 维持 2
		Assert.False(NpcWardrobeRules.TryReturnBorrowed(book, "borrow_43_emily_haley", expectedVersion: 1, 1001L, "房主", 43, out NpcBorrowPairRecord? dupOld, out string reasonDupOld));
		Assert.Equal(NpcWardrobeRules.FailAlreadyReturned, reasonDupOld);
		Assert.Equal(2, dupOld!.Version);
		Assert.Equal(2002L, dupOld.ReturnedByFarmerId);

		Assert.False(NpcWardrobeRules.TryReturnBorrowed(book, "borrow_43_emily_haley", expectedVersion: 2, 3003L, "客机二号", 43, out NpcBorrowPairRecord? dupNew, out string reasonDupNew));
		Assert.Equal(NpcWardrobeRules.FailAlreadyReturned, reasonDupNew);
		Assert.Equal(2, dupNew!.Version);
		Assert.Equal(2002L, dupNew.ReturnedByFarmerId);

		// DTO 往返保留 CAS 版本与归还人信息
		NpcBorrowPairDto dto = NpcWardrobeRules.ToDto(returned);
		NpcBorrowPairRecord fromDto = NpcWardrobeRules.FromDto(dto, fallbackTotalDay: 43);
		Assert.Equal(returned.PairId, fromDto.PairId);
		Assert.Equal(2, fromDto.Version);
		Assert.True(fromDto.Returned);
		Assert.Equal(2002L, fromDto.ReturnedByFarmerId);
	}

	[Fact]
	public void TownPhotoExhibitVotes_IsolateByYearSeasonPhotoAndFarmer()
	{
		// VoteKey 规范化校验
		string kHostSpring = TownPhotoRules.VoteKey(1, "Spring", " photo_A ", 1001L);
		string kPeerSpring = TownPhotoRules.VoteKey(1, "spring", "photo_A", 2002L);
		string kHostSummer = TownPhotoRules.VoteKey(1, "summer", "photo_A", 1001L);
		string kHostYear2 = TownPhotoRules.VoteKey(2, "spring", "photo_A", 1001L);
		string kHostPhotoB = TownPhotoRules.VoteKey(1, "spring", "photo_B", 1001L);

		Assert.Equal("1_spring|photo_A|1001", kHostSpring);
		Assert.Equal("1_spring|photo_A|2002", kPeerSpring);
		Assert.Equal(5, new[] { kHostSpring, kPeerSpring, kHostSummer, kHostYear2, kHostPhotoB }.Distinct(StringComparer.OrdinalIgnoreCase).Count());

		TownPhotoBook book = new();
		TownPhotoRules.AddEntry(book, new TownPhotoEntry
		{
			Id = "photo_A",
			Kind = TownPhotoKind.HaleyStreetShot,
			LeadNpc = "Haley",
			Year = 1,
			Season = "spring",
			Day = 12,
			TotalDay = 12,
			FileName = "photo_A.png",
			OutfitSummary = "春日雏菊街拍",
			Likes = 2
		});

		// 房主首次投票成功
		Assert.True(TownPhotoRules.TryCastExhibitVote(book, "photo_A", farmerId: 1001L, year: 1, season: "spring", out int v1, out bool dup1));
		Assert.Equal(1, v1);
		Assert.False(dup1);

		// 同农夫同季重复投票（大小写变化）拒绝且不重复计票
		Assert.False(TownPhotoRules.TryCastExhibitVote(book, "PHOTO_A", farmerId: 1001L, year: 1, season: "SPRING", out int vDup, out bool dup2));
		Assert.Equal(1, vDup);
		Assert.True(dup2);

		// 两名联机农场帮手分别投票，互不冲突
		Assert.True(TownPhotoRules.TryCastExhibitVote(book, "photo_A", farmerId: 2002L, year: 1, season: "spring", out int v2, out bool dup3));
		Assert.Equal(2, v2);
		Assert.False(dup3);

		Assert.True(TownPhotoRules.TryCastExhibitVote(book, "photo_A", farmerId: 3003L, year: 1, season: "spring", out int v3, out bool dup4));
		Assert.Equal(3, v3);
		Assert.False(dup4);

		// 同一农夫在另一季节 / 另一年份重新投票互不干扰
		Assert.True(TownPhotoRules.TryCastExhibitVote(book, "photo_A", farmerId: 1001L, year: 1, season: "summer", out int v4, out bool dup5));
		Assert.Equal(4, v4);
		Assert.False(dup5);
		Assert.Equal("春日雏菊街拍", book.SeasonTrendStyle["1_spring"]);
		Assert.Equal("春日雏菊街拍", book.SeasonTrendStyle["1_summer"]);

		// 未知照片拒绝
		Assert.False(TownPhotoRules.TryCastExhibitVote(book, "unknown_photo", farmerId: 1001L, year: 1, season: "spring", out int vMissing, out bool dupMissing));
		Assert.Equal(0, vMissing);
		Assert.False(dupMissing);

		// DocumentStore 导出导入后多农夫票箱保持完整
		DocumentStore host = new(new MemoryBackend());
		TownPhotoBook hostBook = host.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
		hostBook.Entries.AddRange(book.Entries);
		foreach (string key in book.ExhibitVoteKeys)
		{
			hostBook.ExhibitVoteKeys.Add(key);
		}
		foreach (KeyValuePair<string, string> kv in book.SeasonTrendStyle)
		{
			hostBook.SeasonTrendStyle[kv.Key] = kv.Value;
		}
		host.MarkDirty(TownPhotoBook.Path);

		DocumentStore client = new(new MemoryBackend());
		client.Import(TownPhotoBook.Path, host.Export(TownPhotoBook.Path)!);
		TownPhotoBook synced = client.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
		Assert.Equal(4, synced.ExhibitVoteKeys.Count);
		Assert.Equal(4, synced.Entries[0].ExhibitVotes);
	}

	[Fact]
	public void LedgerSaloonVouchersAndSettlementHistory_RespectBoundsAndRoundTrip()
	{
		Assert.Equal(1000, LedgerRules.MaxSaloonVoucher);
		Assert.Equal(350, LedgerRules.MaxQuizDailyReward);
		Assert.Equal(128, LedgerRules.MaxFashionSettlementHistory);
		Assert.Equal(LedgerRules.MaxQuizDailyReward, OutfitQuizRules.MaxDailyReward);

		// 答题满档与边界值永远不超 MaxQuizDailyReward (350)
		Assert.Equal(LedgerRules.MaxQuizDailyReward, OutfitQuizRules.ComputeRewardAmount(5, 5));
		Assert.Equal(LedgerRules.MaxQuizDailyReward, OutfitQuizRules.ComputeRewardAmount(99, 5));

		// DocumentStore 同步 LedgerBook 的酒馆抵用券、答题领奖日与幂等结算键
		DocumentStore host = new(new MemoryBackend());
		LedgerBook book = host.Get(LedgerBook.Path, LedgerBook.Doc);
		book.SaloonVouchers[1001L] = LedgerRules.MaxSaloonVoucher;
		book.SaloonVouchers[2002L] = 350;
		book.LastQuizClaimDayByFarmer[1001L] = 43;
		book.LastQuizClaimDayByFarmer[2002L] = 42;
		for (int i = 0; i < LedgerRules.MaxFashionSettlementHistory; i++)
		{
			book.AppliedFashionSettlements.Add($"settle_{i}");
		}
		host.MarkDirty(LedgerBook.Path);

		DocumentStore farmhand = new(new MemoryBackend());
		farmhand.Import(LedgerBook.Path, host.Export(LedgerBook.Path)!);
		LedgerBook synced = farmhand.Get(LedgerBook.Path, LedgerBook.Doc);

		Assert.Equal(LedgerRules.MaxSaloonVoucher, synced.SaloonVouchers[1001L]);
		Assert.Equal(350, synced.SaloonVouchers[2002L]);
		Assert.Equal(43, synced.LastQuizClaimDayByFarmer[1001L]);
		Assert.Equal(42, synced.LastQuizClaimDayByFarmer[2002L]);
		Assert.Equal(LedgerRules.MaxFashionSettlementHistory, synced.AppliedFashionSettlements.Count);
		Assert.Equal("settle_0", synced.AppliedFashionSettlements[0]);
		Assert.Equal("settle_127", synced.AppliedFashionSettlements[^1]);

		// 旧存档（无 v1.1.0 三个新字段）反序列化兼容，不出现 null 集合
		LedgerBook? legacy = JsonSerializer.Deserialize<LedgerBook>("{\"NextDebt\":3,\"LastDailyDay\":10}");
		Assert.NotNull(legacy);
		Assert.NotNull(legacy!.SaloonVouchers);
		Assert.Empty(legacy.SaloonVouchers);
		Assert.NotNull(legacy.LastQuizClaimDayByFarmer);
		Assert.Empty(legacy.LastQuizClaimDayByFarmer);
		Assert.NotNull(legacy.AppliedFashionSettlements);
		Assert.Empty(legacy.AppliedFashionSettlements);
	}

	[Fact]
	public void MultiFarmerMasqueradeRankingAndSettlementIdempotency_AreDeterministicAcrossHostAndClients()
	{
		// 房主与客机同分平局：按 QueueOrder 升序仲裁；同分且同 QueueOrder 时按 ActorId 字典序仲裁
		MasqueradeEntryRecord[] baseEntries =
		{
			new() { ActorId = "farmer:3003", DisplayName = "客机乙", IsFarmer = true, FarmerId = 3003L, QueueOrder = 2, Score = 94 },
			new() { ActorId = "farmer:1001", DisplayName = "房主甲", IsFarmer = true, FarmerId = 1001L, QueueOrder = 1, Score = 94 },
			new() { ActorId = "farmer:2002", DisplayName = "客机甲", IsFarmer = true, FarmerId = 2002L, QueueOrder = 2, Score = 94 },
			new() { ActorId = "npc:Emily", DisplayName = "艾米丽", IsFarmer = false, FarmerId = 0, QueueOrder = 3, Score = 94 },
			new() { ActorId = "npc:Haley", DisplayName = "海莉", IsFarmer = false, FarmerId = 0, QueueOrder = 0, Score = 89 }
		};

		// 无论输入顺序如何打乱（房主视角 vs 客机视角），排名结果必须完全一致
		List<MasqueradeEntryRecord> hostRanked = MasqueradeRules.RankEntries(baseEntries.ToList());
		List<MasqueradeEntryRecord> clientInput = Enumerable.Reverse(baseEntries)
			.Select(e => new MasqueradeEntryRecord
			{
				ActorId = e.ActorId,
				DisplayName = e.DisplayName,
				IsFarmer = e.IsFarmer,
				FarmerId = e.FarmerId,
				QueueOrder = e.QueueOrder,
				Score = e.Score
			})
			.ToList();
		List<MasqueradeEntryRecord> clientRanked = MasqueradeRules.RankEntries(clientInput);

		string[] expectedOrder = { "farmer:1001", "farmer:2002", "farmer:3003", "npc:Emily", "npc:Haley" };
		Assert.Equal(expectedOrder, hostRanked.Select(e => e.ActorId).ToArray());
		Assert.Equal(expectedOrder, clientRanked.Select(e => e.ActorId).ToArray());
		Assert.Equal(new[] { 1, 2, 3, 4, 5 }, hostRanked.Select(e => e.Rank).ToArray());
		Assert.Equal(new[] { 1, 2, 3, 4, 5 }, clientRanked.Select(e => e.Rank).ToArray());

		// 结算幂等 TryMarkSettlementAwarded：防重复颁奖、忽略大小写与首尾空白、超 64 条 FIFO 裁剪
		MasqueradeBook book = new();
		Assert.False(MasqueradeRules.TryMarkSettlementAwarded(null, "masq:1:spring:19"));
		Assert.False(MasqueradeRules.TryMarkSettlementAwarded(book, null));
		Assert.False(MasqueradeRules.TryMarkSettlementAwarded(book, "   "));

		Assert.True(MasqueradeRules.TryMarkSettlementAwarded(book, " masq:1:spring:19 "));
		Assert.False(MasqueradeRules.TryMarkSettlementAwarded(book, "MASQ:1:SPRING:19"));
		Assert.Single(book.AwardedSettlementIds);

		for (int i = 0; i < MasqueradeBook.MaxAwardedSettlementIds; i++)
		{
			Assert.True(MasqueradeRules.TryMarkSettlementAwarded(book, $"masq:seq:{i}"));
		}
		Assert.Equal(MasqueradeBook.MaxAwardedSettlementIds, book.AwardedSettlementIds.Count);
		Assert.DoesNotContain("masq:1:spring:19", book.AwardedSettlementIds, StringComparer.OrdinalIgnoreCase);
		Assert.Equal("masq:seq:0", book.AwardedSettlementIds[0]);
		Assert.Equal($"masq:seq:{MasqueradeBook.MaxAwardedSettlementIds - 1}", book.AwardedSettlementIds[^1]);
	}

	private static T AssertRpcRoundTrip<T>(T value) where T : notnull
	{
		string pascalJson = JsonSerializer.Serialize(value);
		T? fromPascal = JsonSerializer.Deserialize<T>(pascalJson);
		Assert.NotNull(fromPascal);
		Assert.Equal(value, fromPascal);

		string camelJson = JsonSerializer.Serialize(value, CamelCaseOptions);
		T? fromCamel = JsonSerializer.Deserialize<T>(camelJson, CaseInsensitiveOptions);
		Assert.NotNull(fromCamel);
		Assert.Equal(value, fromCamel);
		return fromPascal!;
	}

	private static void AssertSnapshotEqual(FashionStateSnapshot want, FashionStateSnapshot got)
	{
		Assert.Equal(want.Revision, got.Revision);
		Assert.Equal(want.BeachLockedNpcs, got.BeachLockedNpcs);

		Assert.Equal(want.DailyOutfits.Count, got.DailyOutfits.Count);
		for (int i = 0; i < want.DailyOutfits.Count; i++)
		{
			Assert.Equal(want.DailyOutfits[i].NpcName, got.DailyOutfits[i].NpcName);
			Assert.Equal(want.DailyOutfits[i].HatId, got.DailyOutfits[i].HatId);
			Assert.Equal(want.DailyOutfits[i].HatName, got.DailyOutfits[i].HatName);
			Assert.Equal(want.DailyOutfits[i].StyleTag, got.DailyOutfits[i].StyleTag);
			Assert.Equal(want.DailyOutfits[i].Reason, got.DailyOutfits[i].Reason);
			Assert.Equal(want.DailyOutfits[i].BorrowedFrom, got.DailyOutfits[i].BorrowedFrom);
			Assert.Equal(want.DailyOutfits[i].TotalDay, got.DailyOutfits[i].TotalDay);
		}

		Assert.Equal(want.BorrowedPairs.Count, got.BorrowedPairs.Count);
		for (int i = 0; i < want.BorrowedPairs.Count; i++)
		{
			Assert.Equal(want.BorrowedPairs[i].PairId, got.BorrowedPairs[i].PairId);
			Assert.Equal(want.BorrowedPairs[i].OwnerNpc, got.BorrowedPairs[i].OwnerNpc);
			Assert.Equal(want.BorrowedPairs[i].BorrowerNpc, got.BorrowedPairs[i].BorrowerNpc);
			Assert.Equal(want.BorrowedPairs[i].ItemId, got.BorrowedPairs[i].ItemId);
			Assert.Equal(want.BorrowedPairs[i].ItemName, got.BorrowedPairs[i].ItemName);
			Assert.Equal(want.BorrowedPairs[i].Version, got.BorrowedPairs[i].Version);
			Assert.Equal(want.BorrowedPairs[i].Returned, got.BorrowedPairs[i].Returned);
			Assert.Equal(want.BorrowedPairs[i].ReturnedByFarmerId, got.BorrowedPairs[i].ReturnedByFarmerId);
		}

		Assert.Equal(want.ExhibitVotes.Count, got.ExhibitVotes.Count);
		foreach (KeyValuePair<string, int> kv in want.ExhibitVotes)
		{
			Assert.True(got.ExhibitVotes.TryGetValue(kv.Key, out int v), $"缺少 ExhibitVotes 键：{kv.Key}");
			Assert.Equal(kv.Value, v);
		}

		Assert.Equal(want.SaloonVouchersByFarmer, got.SaloonVouchersByFarmer);
		Assert.Equal(want.SaloonVoucherEpoch, got.SaloonVoucherEpoch);
		Assert.Equal(want.MasqueradeActive, got.MasqueradeActive);
		Assert.Equal(want.MasqueradeThemeId, got.MasqueradeThemeId);
		Assert.Equal(want.MasqueradeTheme, got.MasqueradeTheme);
		Assert.Equal(want.MasqueradeVenue, got.MasqueradeVenue);
		Assert.Equal(want.MasqueradeAnchorX, got.MasqueradeAnchorX);
		Assert.Equal(want.MasqueradeAnchorY, got.MasqueradeAnchorY);
		Assert.Equal(want.MasqueradePhase, got.MasqueradePhase);

		Assert.Equal(want.MasqueradeActors.Count, got.MasqueradeActors.Count);
		for (int i = 0; i < want.MasqueradeActors.Count; i++)
		{
			Assert.Equal(want.MasqueradeActors[i].ActorId, got.MasqueradeActors[i].ActorId);
			Assert.Equal(want.MasqueradeActors[i].DisplayName, got.MasqueradeActors[i].DisplayName);
			Assert.Equal(want.MasqueradeActors[i].IsFarmer, got.MasqueradeActors[i].IsFarmer);
			Assert.Equal(want.MasqueradeActors[i].FarmerId, got.MasqueradeActors[i].FarmerId);
			Assert.Equal(want.MasqueradeActors[i].OutfitSummary, got.MasqueradeActors[i].OutfitSummary);
			Assert.Equal(want.MasqueradeActors[i].HatId, got.MasqueradeActors[i].HatId);
			Assert.Equal(want.MasqueradeActors[i].QueueOrder, got.MasqueradeActors[i].QueueOrder);
		}

		Assert.Equal(want.MasqueradeScores.Count, got.MasqueradeScores.Count);
		for (int i = 0; i < want.MasqueradeScores.Count; i++)
		{
			Assert.Equal(want.MasqueradeScores[i].ActorId, got.MasqueradeScores[i].ActorId);
			Assert.Equal(want.MasqueradeScores[i].DisplayName, got.MasqueradeScores[i].DisplayName);
			Assert.Equal(want.MasqueradeScores[i].IsFarmer, got.MasqueradeScores[i].IsFarmer);
			Assert.Equal(want.MasqueradeScores[i].FarmerId, got.MasqueradeScores[i].FarmerId);
			Assert.Equal(want.MasqueradeScores[i].Score, got.MasqueradeScores[i].Score);
			Assert.Equal(want.MasqueradeScores[i].Rank, got.MasqueradeScores[i].Rank);
			Assert.Equal(want.MasqueradeScores[i].JudgeComment, got.MasqueradeScores[i].JudgeComment);
		}

		Assert.Equal(want.CurfewCleared, got.CurfewCleared);
	}
}
