using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AISV.Core.Diagnostics;
using AISV.Core.Looks;
using AISV.Core.Romance;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class FashionM3Tests
{
	private static TownPhotoEntry MakePhoto(
		string id,
		int totalDay,
		TownPhotoKind kind = TownPhotoKind.TownSelfie,
		string fileName = "",
		int likes = 5,
		int votes = 0,
		string photographer = "",
		string caption = "",
		string outfitSummary = "",
		int year = 1,
		string season = "spring",
		params string[] participants)
	{
		return new TownPhotoEntry
		{
			Id = id,
			Kind = kind,
			LeadNpc = participants.Length > 0 ? participants[0] : "Haley",
			LeadDisplay = participants.Length > 0 ? participants[0] : "Haley",
			Participants = participants.Length > 0 ? participants.ToList() : new List<string> { "Haley" },
			Photographer = photographer,
			LocationName = "Town",
			LocationDisplay = "鹈鹕镇广场",
			Day = ((Math.Max(1, totalDay) - 1) % 28) + 1,
			Season = season,
			Year = year,
			TotalDay = totalDay,
			Caption = string.IsNullOrWhiteSpace(caption) ? $"照片_{id}" : caption,
			OutfitSummary = outfitSummary,
			FileName = string.IsNullOrEmpty(fileName) ? $"{id}.png" : fileName,
			Likes = likes,
			ExhibitVotes = votes
		};
	}

	[Fact]
	public void AddEntry_EnforcesMaxSixtyProtectsHighVotesAndLargeGroupsAndReturnsEvictedFiles()
	{
		TownPhotoBook book = new();

		// 早期放入两张高价值照片：1 张高展板票数、1 张 4 人大合影，夹杂普通低赞自拍
		TownPhotoRules.AddEntry(book, MakePhoto("vip_votes", totalDay: 1, TownPhotoKind.HaleyStreetShot, likes: 3, votes: 4, photographer: "Haley", participants: new[] { "Emily" }));
		TownPhotoRules.AddEntry(book, MakePhoto("plain_1", totalDay: 2, TownPhotoKind.TownSelfie, likes: 1, votes: 0, participants: new[] { "Sam" }));
		TownPhotoRules.AddEntry(book, MakePhoto("vip_group", totalDay: 3, TownPhotoKind.GroupPhoto, likes: 2, votes: 0, participants: new[] { "Abigail", "Sam", "Sebastian", "Leah" }));
		TownPhotoRules.AddEntry(book, MakePhoto("plain_2", totalDay: 4, TownPhotoKind.TownSelfie, likes: 2, votes: 0, participants: new[] { "Alex" }));
		TownPhotoRules.AddEntry(book, MakePhoto("plain_3", totalDay: 5, TownPhotoKind.TownSelfie, likes: 3, votes: 0, participants: new[] { "Maru" }));

		for (int i = 6; i <= TownPhotoBook.MaxEntries; i++)
		{
			List<string> none = TownPhotoRules.AddEntry(book, MakePhoto($"p_{i}", totalDay: i, likes: 6 + (i % 5), participants: new[] { "Penny" }));
			Assert.Empty(none);
		}
		Assert.Equal(TownPhotoBook.MaxEntries, book.Entries.Count);

		// 再插入 3 张新照片：应优先淘汰最早期低分普通自拍（plain_1 / plain_2 / plain_3），保护高票与 4 人大合影
		List<string> evictedAll = new();
		evictedAll.AddRange(TownPhotoRules.AddEntry(book, MakePhoto("new_61", totalDay: 61, likes: 8, participants: new[] { "Haley" })));
		evictedAll.AddRange(TownPhotoRules.AddEntry(book, MakePhoto("new_62", totalDay: 62, likes: 8, participants: new[] { "Emily" })));
		evictedAll.AddRange(TownPhotoRules.AddEntry(book, MakePhoto("new_63", totalDay: 63, likes: 8, participants: new[] { "Leah" })));

		Assert.Equal(TownPhotoBook.MaxEntries, book.Entries.Count);
		Assert.Equal(3, evictedAll.Count);
		Assert.Contains("plain_1.png", evictedAll);
		Assert.Contains("plain_2.png", evictedAll);
		Assert.Contains("plain_3.png", evictedAll);
		Assert.Contains(book.Entries, e => e.Id == "vip_votes");
		Assert.Contains(book.Entries, e => e.Id == "vip_group");

		// 同 ID 覆盖更新不增加总数且不触发淘汰
		TownPhotoEntry updated = MakePhoto("vip_votes", totalDay: 1, TownPhotoKind.HaleyStreetShot, likes: 99, votes: 10, caption: "更新后标题", participants: new[] { "Emily" });
		List<string> updateEvicted = TownPhotoRules.AddEntry(book, updated);
		Assert.Empty(updateEvicted);
		Assert.Equal(TownPhotoBook.MaxEntries, book.Entries.Count);
		Assert.Equal("更新后标题", book.Entries.First(e => e.Id == "vip_votes").Caption);
		Assert.Equal("townphoto:vip_votes.png", updated.PhotoKey);
	}

	[Fact]
	public void TryCastExhibitVote_EnforcesIdempotencyUpdatesCountsAndRecordsSeasonTrend()
	{
		TownPhotoBook book = new();
		TownPhotoEntry photo = MakePhoto("exhibit_1", totalDay: 12, TownPhotoKind.HaleyStreetShot, likes: 5, votes: 0, outfitSummary: "时尚帽街拍风", participants: new[] { "Haley" });
		TownPhotoRules.AddEntry(book, photo);

		// 首次投票成功：票数+1、点赞+1、写入当季流行风格
		bool firstOk = TownPhotoRules.TryCastExhibitVote(book, "exhibit_1", farmerId: 1001, year: 1, season: "spring", out int votes1, out bool dup1);
		Assert.True(firstOk);
		Assert.False(dup1);
		Assert.Equal(1, votes1);
		Assert.Equal(1, photo.ExhibitVotes);
		Assert.Equal(6, photo.Likes);
		Assert.Equal("时尚帽街拍风", book.SeasonTrendStyle["1_spring"]);

		// 同一农夫同一季重复投票（大小写不敏感）：幂等拦截，绝不二次加票
		bool repeatOk = TownPhotoRules.TryCastExhibitVote(book, "EXHIBIT_1", farmerId: 1001, year: 1, season: "SPRING", out int votesDup, out bool dup2);
		Assert.False(repeatOk);
		Assert.True(dup2);
		Assert.Equal(1, votesDup);
		Assert.Equal(1, photo.ExhibitVotes);
		Assert.Equal(6, photo.Likes);

		// 同季另一位联机农夫投票：允许
		bool peerOk = TownPhotoRules.TryCastExhibitVote(book, "exhibit_1", farmerId: 2002, year: 1, season: "spring", out int votes2, out bool dup3);
		Assert.True(peerOk);
		Assert.False(dup3);
		Assert.Equal(2, votes2);
		Assert.Equal(7, photo.Likes);

		// 跨季同一农夫可再次投票
		bool summerOk = TownPhotoRules.TryCastExhibitVote(book, "exhibit_1", farmerId: 1001, year: 1, season: "summer", out int votes3, out bool dup4);
		Assert.True(summerOk);
		Assert.False(dup4);
		Assert.Equal(3, votes3);
		Assert.Equal("时尚帽街拍风", book.SeasonTrendStyle["1_summer"]);

		// 1 票新作品绝不覆盖高票领跑作品的当季流行风格
		TownPhotoEntry runnerUp = MakePhoto("exhibit_2", totalDay: 13, TownPhotoKind.TownSelfie, likes: 2, votes: 0, outfitSummary: "一票牛仔风", participants: new[] { "Sam" });
		TownPhotoRules.AddEntry(book, runnerUp);
		bool lowVoteOk = TownPhotoRules.TryCastExhibitVote(book, "exhibit_2", farmerId: 3003, year: 1, season: "spring", out int votesLow, out bool dupLow);
		Assert.True(lowVoteOk);
		Assert.False(dupLow);
		Assert.Equal(1, votesLow);
		Assert.Equal("时尚帽街拍风", book.SeasonTrendStyle["1_spring"]);

		// 不存在的照片 ID 干净失败
		bool missingOk = TownPhotoRules.TryCastExhibitVote(book, "missing_id", farmerId: 1001, year: 1, season: "spring", out int votesMissing, out bool dupMissing);
		Assert.False(missingOk);
		Assert.False(dupMissing);
		Assert.Equal(0, votesMissing);
	}

	[Fact]
	public void PickWeeklyLeadPhoto_FiltersWindowAndPrioritizesMasqueradeThenGroupThenEngagement()
	{
		Assert.Null(TownPhotoRules.PickWeeklyLeadPhoto(null, todayTotalDay: 21));

		TownPhotoBook book = new();
		// 窗口外（超过 7 天前）的大合影不应入选
		TownPhotoRules.AddEntry(book, MakePhoto("old_ball", totalDay: 10, TownPhotoKind.MasqueradeBall, likes: 50, votes: 10, participants: new[] { "Emily", "Haley", "Sam", "Leah" }));
		// 无文件名的条目不应入选
		TownPhotoEntry noFile = MakePhoto("no_file", totalDay: 20, TownPhotoKind.MasqueradeBall, likes: 99, votes: 20);
		noFile.FileName = "";
		TownPhotoRules.AddEntry(book, noFile);

		// 窗口内：普通高赞自拍 vs 合影
		TownPhotoRules.AddEntry(book, MakePhoto("selfie_hot", totalDay: 20, TownPhotoKind.TownSelfie, likes: 40, votes: 5, participants: new[] { "Haley" }));
		TownPhotoRules.AddEntry(book, MakePhoto("group_recent", totalDay: 18, TownPhotoKind.GroupPhoto, likes: 8, votes: 0, participants: new[] { "Sam", "Sebastian", "Abigail" }));

		TownPhotoEntry? pick1 = TownPhotoRules.PickWeeklyLeadPhoto(book, todayTotalDay: 21, windowDays: 7);
		Assert.NotNull(pick1);
		Assert.Equal("group_recent", pick1!.Id);

		// 同类型合影按互动热度决胜
		TownPhotoRules.AddEntry(book, MakePhoto("group_hotter", totalDay: 19, TownPhotoKind.GroupPhoto, likes: 12, votes: 2, participants: new[] { "Sam", "Sebastian", "Abigail", "Maru" }));
		TownPhotoEntry? pick2 = TownPhotoRules.PickWeeklyLeadPhoto(book, todayTotalDay: 21, windowDays: 7);
		Assert.Equal("group_hotter", pick2!.Id);

		// 换装舞会大合影优先级最高
		TownPhotoRules.AddEntry(book, MakePhoto("ball_recent", totalDay: 19, TownPhotoKind.MasqueradeBall, likes: 5, votes: 0, participants: new[] { "Emily", "Haley", "Gus" }));
		TownPhotoEntry? pick3 = TownPhotoRules.PickWeeklyLeadPhoto(book, todayTotalDay: 21, windowDays: 7);
		Assert.Equal("ball_recent", pick3!.Id);
	}

	[Fact]
	public void PickExhibitHighlights_RanksByVotesLikesHaleyBonusAndRespectsLimit()
	{
		Assert.Empty(TownPhotoRules.PickExhibitHighlights(null, maxCount: 6));

		TownPhotoBook book = new();
		// score = ExhibitVotes * 4 + Likes + (Haley ? 3 : 0)
		TownPhotoRules.AddEntry(book, MakePhoto("a_low", totalDay: 10, likes: 8, votes: 0, photographer: "Sam")); // 8
		TownPhotoRules.AddEntry(book, MakePhoto("b_haley", totalDay: 9, likes: 10, votes: 0, photographer: "Haley")); // 13
		TownPhotoRules.AddEntry(book, MakePhoto("c_plain", totalDay: 11, likes: 12, votes: 0, photographer: "Leah")); // 12
		TownPhotoRules.AddEntry(book, MakePhoto("d_voted", totalDay: 8, likes: 4, votes: 3, photographer: "")); // 16
		TownPhotoRules.AddEntry(book, MakePhoto("e_tie_new", totalDay: 15, likes: 12, votes: 0, photographer: "")); // 12 (newer than c_plain)

		TownPhotoEntry blank = MakePhoto("f_blank", totalDay: 20, likes: 99, votes: 99);
		blank.FileName = "";
		TownPhotoRules.AddEntry(book, blank);

		List<TownPhotoEntry> top3 = TownPhotoRules.PickExhibitHighlights(book, maxCount: 3);
		Assert.Equal(3, top3.Count);
		Assert.Equal("d_voted", top3[0].Id);
		Assert.Equal("b_haley", top3[1].Id);
		Assert.Equal("e_tie_new", top3[2].Id);

		Assert.Empty(TownPhotoRules.PickExhibitHighlights(book, maxCount: 0));
	}

	[Fact]
	public void BuildYearFashionFacts_AggregatesYearPhotosWardrobeMonarchAndLargestGroup()
	{
		TownPhotoBook emptyPhotos = new();
		NpcWardrobeBook emptyWardrobe = new();
		Assert.Null(TownPhotoRules.BuildYearFashionFacts(emptyPhotos, emptyWardrobe, year: 1));

		TownPhotoBook photoBook = new();
		TownPhotoRules.AddEntry(photoBook, MakePhoto("y1_top", totalDay: 20, TownPhotoKind.HaleyStreetShot, likes: 18, votes: 4, caption: "春日街拍冠军", year: 1, participants: new[] { "Haley" }));
		TownPhotoRules.AddEntry(photoBook, MakePhoto("y1_group", totalDay: 45, TownPhotoKind.GroupPhoto, likes: 10, votes: 1, caption: "酒馆四人欢聚", year: 1, season: "summer", participants: new[] { "Emily", "Gus", "Sam", "Abigail" }));
		TownPhotoRules.AddEntry(photoBook, MakePhoto("y2_other", totalDay: 120, TownPhotoKind.MasqueradeBall, likes: 99, votes: 20, caption: "第二年舞会", year: 2, participants: new[] { "Emily", "Haley", "Sam", "Sebastian", "Leah" }));

		NpcWardrobeBook wardrobeBook = new();
		wardrobeBook.YearlyOutfitCountByNpc[1] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
		{
			["Emily"] = 9,
			["Haley"] = 14,
			["Sam"] = 5
		};
		wardrobeBook.YearlyOutfitCountByNpc[2] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
		{
			["Abigail"] = 7
		};

		YearFashionFacts? y1 = TownPhotoRules.BuildYearFashionFacts(photoBook, wardrobeBook, year: 1);
		Assert.NotNull(y1);
		Assert.Equal(1, y1!.Year);
		Assert.Equal(2, y1.TotalTownPhotos);
		Assert.Equal("townphoto:y1_top.png", y1.TopPhotoKey);
		Assert.Equal("春日街拍冠军", y1.TopPhotoCaption);
		Assert.Equal(22, y1.TopPhotoLikes); // Likes(18) + ExhibitVotes(4)
		Assert.Equal("Haley", y1.FashionMonarchNpc);
		Assert.Equal(14, y1.FashionMonarchCount);
		Assert.Equal("townphoto:y1_group.png", y1.LargestGroupPhotoKey);
		Assert.Equal("酒馆四人欢聚", y1.LargestGroupCaption);
		Assert.Equal(4, y1.LargestGroupSize);

		YearFashionFacts? y2 = TownPhotoRules.BuildYearFashionFacts(photoBook, wardrobeBook, year: 2);
		Assert.NotNull(y2);
		Assert.Equal(1, y2!.TotalTownPhotos);
		Assert.Equal("Abigail", y2.FashionMonarchNpc);
		Assert.Equal(7, y2.FashionMonarchCount);
		Assert.Equal(5, y2.LargestGroupSize);

		Assert.Null(TownPhotoRules.BuildYearFashionFacts(photoBook, wardrobeBook, year: 3));
	}

	[Fact]
	public void TownPhotoBook_PersistsThroughDocumentStoreCleanly()
	{
		TownPhotoBook book = new()
		{
			CachedExhibitReviewKey = "1_spring|p1:2",
			CachedHaleyReview = "构图满分！",
			CachedEmilyReview = "色彩和气场都很迷人！"
		};
		TownPhotoRules.AddEntry(book, MakePhoto("p1", totalDay: 14, TownPhotoKind.GroupPhoto, likes: 12, votes: 0, photographer: "Haley", outfitSummary: "复古草帽", participants: new[] { "Haley", "Emily", "Leah" }));
		Assert.True(TownPhotoRules.TryCastExhibitVote(book, "p1", farmerId: 42, year: 1, season: "spring", out _, out _));

		MemoryBackend backend = new();
		DocumentStore store1 = new(backend, NullLog.Instance);
		store1.Put(TownPhotoBook.Path, TownPhotoBook.Doc, book);
		Assert.Equal(1, store1.Commit());

		DocumentStore store2 = new(backend, NullLog.Instance);
		TownPhotoBook loaded = store2.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
		Assert.Single(loaded.Entries);
		Assert.Equal("p1", loaded.Entries[0].Id);
		Assert.Equal("townphoto:p1.png", loaded.Entries[0].PhotoKey);
		Assert.Equal(1, loaded.Entries[0].ExhibitVotes);
		Assert.Contains(TownPhotoRules.VoteKey(1, "spring", "p1", 42), loaded.ExhibitVoteKeys);
		Assert.Equal("复古草帽", loaded.SeasonTrendStyle["1_spring"]);
		Assert.Equal("构图满分！", loaded.CachedHaleyReview);
		Assert.Equal("色彩和气场都很迷人！", loaded.CachedEmilyReview);
	}

	[Fact]
	public void PolaroidEntry_BackwardCompatibleDeserializationAndExtendedFieldsRoundTrip()
	{
		// 1. 模拟旧版 v0.8.0 存档 JSON（完全不含 M3 新增的 6 个字段）
		const string legacyJson = """
		{
			"Entries": [
				{
					"Id": "pol_Penny_14_aabbccdd",
					"NpcName": "Penny",
					"NpcDisplay": "潘妮",
					"Venue": 3,
					"Day": 14,
					"Season": "spring",
					"Year": 1,
					"TotalDay": 14,
					"Caption": "雨中博物馆午后",
					"FileName": "pol_Penny_14_aabbccdd.png",
					"Emotion": "happy",
					"IsProposal": false,
					"PinnedSlot": 0
				}
			],
			"Progress": {
				"Penny": {
					"LastFormalDateDay": 14,
					"ADateCount": 1,
					"TotalDates": 1,
					"PreProposalSmsSentDay": 0,
					"ReverseProposalDone": false
				}
			}
		}
		""";

		JsonSerializerOptions opts = new() { PropertyNameCaseInsensitive = true };
		PolaroidArchiveData? restored = JsonSerializer.Deserialize<PolaroidArchiveData>(legacyJson, opts);
		Assert.NotNull(restored);
		PolaroidBook.Tidy(restored);

		PolaroidEntry legacy = Assert.Single(restored!.Entries);
		Assert.Equal("pol_Penny_14_aabbccdd", legacy.Id);
		Assert.Equal(TownPhotoKind.FormalDate, legacy.Kind);
		Assert.NotNull(legacy.Participants);
		Assert.Empty(legacy.Participants);
		Assert.Equal("", legacy.LocationName);
		Assert.Equal("", legacy.OutfitSummary);
		Assert.Equal("", legacy.Photographer);
		Assert.Equal(0, legacy.Likes);
		Assert.Equal(0, legacy.PinnedSlot);

		// 2. 边界脏数据 JSON（null 列表/字符串、非法枚举、负数点赞、重复参与者）经 Tidy 安全归一化
		const string dirtyJson = """
		{
			"Entries": [
				{
					"Id": "pol_dirty_1",
					"NpcName": "Haley",
					"NpcDisplay": "海莉",
					"Venue": 1,
					"Day": 5,
					"Season": "summer",
					"Year": 1,
					"TotalDay": 33,
					"Caption": "沙滩合影",
					"FileName": "pol_dirty_1.png",
					"Kind": 999,
					"Participants": [" Haley ", "", "emily", "HALEY"],
					"LocationName": null,
					"OutfitSummary": "  海风草帽  ",
					"Photographer": null,
					"Likes": -12
				}
			]
		}
		""";

		PolaroidArchiveData? dirty = JsonSerializer.Deserialize<PolaroidArchiveData>(dirtyJson, opts);
		Assert.NotNull(dirty);
		PolaroidBook.Tidy(dirty);
		PolaroidEntry cleaned = Assert.Single(dirty!.Entries);
		Assert.Equal(TownPhotoKind.FormalDate, cleaned.Kind);
		Assert.Equal(new[] { "Haley", "emily" }, cleaned.Participants);
		Assert.Equal("", cleaned.LocationName);
		Assert.Equal("海风草帽", cleaned.OutfitSummary);
		Assert.Equal("", cleaned.Photographer);
		Assert.Equal(0, cleaned.Likes);

		// 3. 新版多人小镇合影上墙记录经 DocumentStore 持久化与 TogglePin 完整往返
		PolaroidEntry pinnedGroup = new()
		{
			Id = "pol_town_group_1",
			NpcName = "Emily",
			NpcDisplay = "艾米丽",
			Venue = FormalVenueId.SaloonBilliards,
			Day = 12,
			Season = "fall",
			Year = 1,
			TotalDay = 68,
			Caption = "星落餐吧四人合影",
			FileName = "pol_town_group_1.png",
			Emotion = "happy",
			Kind = TownPhotoKind.GroupPhoto,
			Participants = new List<string> { "Emily", "Haley", "Gus", "Sam" },
			LocationName = "Saloon",
			OutfitSummary = "礼服与魔法帽",
			Photographer = "Haley",
			Likes = 27
		};
		PolaroidBook.AddEntry(restored, pinnedGroup);
		Assert.True(PolaroidBook.TogglePin(restored, pinnedGroup.Id));

		MemoryBackend backend = new();
		DocumentStore store1 = new(backend, NullLog.Instance);
		store1.Put(PolaroidBook.Path, PolaroidBook.Doc, restored);
		Assert.Equal(1, store1.Commit());

		DocumentStore store2 = new(backend, NullLog.Instance);
		PolaroidArchiveData loaded = store2.Get(PolaroidBook.Path, PolaroidBook.Doc);
		PolaroidBook.Tidy(loaded);

		IReadOnlyList<PolaroidEntry> pinned = PolaroidBook.GetPinned(loaded);
		Assert.Equal(2, pinned.Count);
		PolaroidEntry? loadedGroup = pinned.FirstOrDefault(e => e.Id == "pol_town_group_1");
		Assert.NotNull(loadedGroup);
		Assert.Equal(TownPhotoKind.GroupPhoto, loadedGroup!.Kind);
		Assert.Equal(new[] { "Emily", "Haley", "Gus", "Sam" }, loadedGroup.Participants);
		Assert.Equal("Saloon", loadedGroup.LocationName);
		Assert.Equal("礼服与魔法帽", loadedGroup.OutfitSummary);
		Assert.Equal("Haley", loadedGroup.Photographer);
		Assert.Equal(27, loadedGroup.Likes);
	}
}
