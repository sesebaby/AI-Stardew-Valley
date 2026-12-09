using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AISV.Core.Apps;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using Xunit;

namespace AISV.Core.Tests;

public class FashionFullOutfitTests
{
	private static readonly Regex HexColorRegex = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

	private static readonly string[] NexusForbiddenWords =
	{
		"额度", "账号", "登录", "充值", "推广", "AI星露谷服务器",
		"支持作者", "支持一下", "打开就算完成",
		"Support the Author", "AISV server", "AI Stardew Valley server", "Stardew Squad",
		"http://", "https://"
	};

	private static readonly string[] Expected25Adults =
	{
		"Abigail", "Alex", "Caroline", "Clint", "Demetrius",
		"Elliott", "Emily", "Evelyn", "Gus", "Haley",
		"Harvey", "Jodi", "Kent", "Leah", "Linus",
		"Marnie", "Maru", "Pam", "Penny", "Pierre",
		"Robin", "Sam", "Sandy", "Sebastian", "Shane"
	};

	private static readonly string[] ExcludedNpcs =
	{
		"George", "Jas", "Vincent", "Leo", "Dwarf", "Krobus",
		"Lewis", "Willy", "Wizard", "Marlon", "Gil", "Gunther",
		"", "   ", null!
	};

	[Fact]
	public void Identities_Exactly25WalkingAdultsValidAndExcludedRolesRejected()
	{
		Assert.Equal(25, NpcOutfitCatalog.AllIdentities.Count);

		HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
		foreach (NpcVanillaIdentity id in NpcOutfitCatalog.AllIdentities)
		{
			Assert.False(string.IsNullOrWhiteSpace(id.NpcName));
			Assert.True(names.Add(id.NpcName), $"重复村民身份：{id.NpcName}");
			Assert.InRange(id.SkinIndex, 0, 23);
			Assert.InRange(id.HairStyle, 0, 55);
			Assert.Matches(HexColorRegex, id.HairColorHex);
			Assert.Matches(HexColorRegex, id.EyeColorHex);
			Assert.True(id.Accessory == -1 || (id.Accessory >= 0 && id.Accessory <= 29),
				$"非法配饰编号 {id.Accessory}（NPC={id.NpcName}）");

			Assert.True(NpcOutfitCatalog.SupportsFullBodyOutfit(id.NpcName));
			Assert.True(NpcOutfitCatalog.SupportsFullBodyOutfit(id.NpcName.ToLowerInvariant()));
			Assert.True(NpcOutfitCatalog.TryGetIdentity($"  {id.NpcName.ToUpperInvariant()}  ", out NpcVanillaIdentity lookedUp));
			Assert.Equal(id, lookedUp);
		}

		foreach (string expected in Expected25Adults)
		{
			Assert.True(NpcOutfitCatalog.SupportsFullBodyOutfit(expected), $"缺少步行成年村民：{expected}");
		}

		foreach (string excluded in ExcludedNpcs)
		{
			Assert.False(NpcOutfitCatalog.SupportsFullBodyOutfit(excluded), $"不应支持全身换装：{excluded}");
			Assert.False(NpcOutfitCatalog.TryGetIdentity(excluded, out _));
		}
	}

	[Fact]
	public void ShirtAndPantsCatalogs_HaveQualifiedIdsUniqueEntriesAndValidNames()
	{
		Assert.Equal(64, NpcOutfitCatalog.AllShirts.Count);
		HashSet<string> shirtIds = new(StringComparer.OrdinalIgnoreCase);
		foreach (ShirtCatalogEntry s in NpcOutfitCatalog.AllShirts)
		{
			Assert.StartsWith("(S)", s.ShirtId, StringComparison.Ordinal);
			Assert.True(int.TryParse(s.ShirtId.Substring(3), out int num) && num >= 1000, $"无效上衣 ID：{s.ShirtId}");
			Assert.False(string.IsNullOrWhiteSpace(s.DefaultName));
			Assert.False(string.IsNullOrWhiteSpace(s.StyleTag));
			Assert.False(s.PreferFemale && s.PreferMale, $"上衣不可同时仅限男女：{s.ShirtId}");
			Assert.True(shirtIds.Add(s.ShirtId), $"重复上衣 ID：{s.ShirtId}");
			Assert.True(NpcOutfitCatalog.IsKnownVanillaShirtId(s.ShirtId));
			Assert.True(NpcOutfitCatalog.IsKnownVanillaShirtId(s.ShirtId.ToLowerInvariant()));
			Assert.Equal(s.DefaultName, NpcOutfitCatalog.GetDefaultShirtName(s.ShirtId));
		}

		Assert.Equal(12, NpcOutfitCatalog.AllPants.Count);
		HashSet<string> pantsIds = new(StringComparer.OrdinalIgnoreCase);
		foreach (PantsCatalogEntry p in NpcOutfitCatalog.AllPants)
		{
			Assert.StartsWith("(P)", p.PantsId, StringComparison.Ordinal);
			Assert.True(int.TryParse(p.PantsId.Substring(3), out int num) && num >= 0 && num <= 15, $"无效下装 ID：{p.PantsId}");
			Assert.False(string.IsNullOrWhiteSpace(p.DefaultName));
			Assert.False(string.IsNullOrWhiteSpace(p.StyleTag));
			Assert.True(pantsIds.Add(p.PantsId), $"重复下装 ID：{p.PantsId}");
			Assert.True(NpcOutfitCatalog.IsKnownVanillaPantsId(p.PantsId));
			Assert.Equal(p.DefaultName, NpcOutfitCatalog.GetDefaultPantsName(p.PantsId));
		}

		Assert.False(NpcOutfitCatalog.IsKnownVanillaShirtId(null));
		Assert.False(NpcOutfitCatalog.IsKnownVanillaShirtId("(H)0"));
		Assert.False(NpcOutfitCatalog.IsKnownVanillaPantsId("(S)1000"));
		Assert.Equal("", NpcOutfitCatalog.GetDefaultShirtName(""));
		Assert.Equal("", NpcOutfitCatalog.GetDefaultPantsName(null));
	}

	[Fact]
	public void PickDailyOutfit_IsDeterministicRespectsGenderAndCanBeDyedAcrossStyles()
	{
		Dictionary<string, ShirtCatalogEntry> shirtsById = NpcOutfitCatalog.AllShirts.ToDictionary(s => s.ShirtId, StringComparer.OrdinalIgnoreCase);
		Dictionary<string, PantsCatalogEntry> pantsById = NpcOutfitCatalog.AllPants.ToDictionary(p => p.PantsId, StringComparer.OrdinalIgnoreCase);

		string[] styles = { "rain", "winter", "summer", "fall", "spring", "desert", "masquerade", "casual", "mood_happy", "mood_cozy", "personality", "borrowed" };
		string[] seasons = { "spring", "summer", "fall", "winter" };

		foreach (NpcVanillaIdentity identity in NpcOutfitCatalog.AllIdentities)
		{
			for (int i = 0; i < styles.Length; i++)
			{
				string style = styles[i];
				string season = seasons[i % seasons.Length];
				bool isRaining = style == "rain";
				bool isMasq = style == "masquerade";
				bool isDesert = style == "desert";
				int seed = 1000 + i * 37;

				NpcPickedFullOutfit a = NpcOutfitCatalog.PickDailyOutfit(
					identity.NpcName, style, season, isRaining, isMasq, isDesert, "(H)4", "草帽", seed);
				NpcPickedFullOutfit b = NpcOutfitCatalog.PickDailyOutfit(
					identity.NpcName, style, season, isRaining, isMasq, isDesert, "(H)4", "草帽", seed);

				Assert.Equal(a, b);
				Assert.True(shirtsById.TryGetValue(a.ShirtId, out ShirtCatalogEntry? shirt));
				Assert.True(pantsById.TryGetValue(a.PantsId, out PantsCatalogEntry? pants));
				Assert.Equal(shirt!.DefaultName, a.ShirtName);
				Assert.Equal(pants!.DefaultName, a.PantsName);
				Assert.Equal("(H)4", a.HatId);
				Assert.Equal("草帽", a.HatName);

				// 严格性别偏好约束：男 NPC 绝不穿女装/裙装，女 NPC 绝不穿纯男款西装
				if (!identity.IsFemale)
				{
					Assert.False(shirt.PreferFemale, $"男性 NPC {identity.NpcName} 不应分配女款上衣 {shirt.ShirtId}");
					Assert.False(pants.PreferFemale, $"男性 NPC {identity.NpcName} 不应分配女款裙装 {pants.PantsId}");
				}
				else
				{
					Assert.False(shirt.PreferMale, $"女性 NPC {identity.NpcName} 不应分配男款上衣 {shirt.ShirtId}");
				}

				// 染色约束：CanBeDyed 为 true 时给出合法 #RRGGBB；为 false 时必为空串
				if (shirt.CanBeDyed)
				{
					Assert.Matches(HexColorRegex, a.ShirtColorHex);
				}
				else
				{
					Assert.Equal("", a.ShirtColorHex);
				}

				if (pants.CanBeDyed)
				{
					Assert.Matches(HexColorRegex, a.PantsColorHex);
				}
				else
				{
					Assert.Equal("", a.PantsColorHex);
				}
			}
		}

		// 未知 NPC 优雅降级为中性单品，不抛异常
		NpcPickedFullOutfit unknown = NpcOutfitCatalog.PickDailyOutfit("CustomModNpc", "casual", "spring", false, false, false, null, null, 42);
		Assert.True(NpcOutfitCatalog.IsKnownVanillaShirtId(unknown.ShirtId));
		Assert.True(NpcOutfitCatalog.IsKnownVanillaPantsId(unknown.PantsId));
		Assert.False(shirtsById[unknown.ShirtId].PreferFemale);
		Assert.False(shirtsById[unknown.ShirtId].PreferMale);
		Assert.False(pantsById[unknown.PantsId].PreferFemale);
	}

	[Fact]
	public void PickMasqueradeOutfit_CoversAllFiveThemesForMaleAndFemaleNpcs()
	{
		Dictionary<string, ShirtCatalogEntry> shirtsById = NpcOutfitCatalog.AllShirts.ToDictionary(s => s.ShirtId, StringComparer.OrdinalIgnoreCase);
		Dictionary<string, PantsCatalogEntry> pantsById = NpcOutfitCatalog.AllPants.ToDictionary(p => p.PantsId, StringComparer.OrdinalIgnoreCase);

		string[] themeIds = { "starlight_gala", "sea_breeze", "autumn_harvest", "forest_fairy", "mine_chic" };
		string[] maleNpcs = { "Alex", "Elliott", "Harvey", "Sam", "Sebastian" };
		string[] femaleNpcs = { "Abigail", "Emily", "Haley", "Leah", "Penny" };

		foreach (string themeId in themeIds)
		{
			MasqueradeThemeSpec spec = MasqueradeRules.FindTheme(themeId)!;
			Assert.NotNull(spec);

			foreach (string npc in maleNpcs.Concat(femaleNpcs))
			{
				bool isFemale = NpcOutfitCatalog.TryGetIdentity(npc, out NpcVanillaIdentity id) && id.IsFemale;

				for (int seed = 1; seed <= 6; seed++)
				{
					NpcPickedFullOutfit picked = NpcOutfitCatalog.PickMasqueradeOutfit(npc, themeId, fallbackHatId: null, seed: seed * 19);
					NpcPickedFullOutfit repeat = NpcOutfitCatalog.PickMasqueradeOutfit(npc, themeId, fallbackHatId: null, seed: seed * 19);
					Assert.Equal(picked, repeat);

					Assert.Equal(themeId, picked.StyleTag);
					Assert.True(shirtsById.TryGetValue(picked.ShirtId, out ShirtCatalogEntry? shirt));
					Assert.True(pantsById.TryGetValue(picked.PantsId, out PantsCatalogEntry? pants));
					Assert.Contains(picked.HatId, spec.SuggestedHatIds, StringComparer.OrdinalIgnoreCase);
					Assert.False(string.IsNullOrWhiteSpace(picked.HatName));

					if (!isFemale)
					{
						Assert.False(shirt!.PreferFemale);
						Assert.False(pants!.PreferFemale);
					}
					else
					{
						Assert.False(shirt!.PreferMale);
					}

					Assert.Equal(shirt.CanBeDyed, HexColorRegex.IsMatch(picked.ShirtColorHex));
					Assert.Equal(pants.CanBeDyed, HexColorRegex.IsMatch(picked.PantsColorHex));
				}

				// 指定 fallbackHatId 时保持该帽饰
				NpcPickedFullOutfit fixedHat = NpcOutfitCatalog.PickMasqueradeOutfit(npc, themeId, fallbackHatId: "(H)47", seed: 99);
				Assert.Equal("(H)47", fixedHat.HatId);
				Assert.Equal("时尚帽", fixedHat.HatName);
			}
		}

		// 未知主题 ID 稳定回落默认主题
		NpcPickedFullOutfit fallbackTheme = NpcOutfitCatalog.PickMasqueradeOutfit("Haley", "unknown_theme", null, 7);
		Assert.Equal(MasqueradeRules.DefaultTheme.Id, fallbackTheme.StyleTag);
	}

	[Fact]
	public void FormatOutfitSummary_FormatsAllCombinationsCleanly()
	{
		Assert.Equal("「水手服」配「短裙」与「草帽」", NpcOutfitCatalog.FormatOutfitSummary("水手服", "短裙", "草帽"));
		Assert.Equal("「水手服」配「短裙」", NpcOutfitCatalog.FormatOutfitSummary("水手服", "短裙", ""));
		Assert.Equal("「草帽」", NpcOutfitCatalog.FormatOutfitSummary("", "", "草帽"));
		Assert.Equal("", NpcOutfitCatalog.FormatOutfitSummary("", "", ""));
		Assert.Equal("", NpcOutfitCatalog.FormatOutfitSummary(null, null, null));
	}

	[Fact]
	public void RollDailyWardrobe_PopulatesFullOutfitsForWalkingAdultsAndKeepsGeorgeHatOnly()
	{
		// 仅传入 George：保持仅戴帽（ShirtId 与 PantsId 均为空）
		NpcWardrobeRollResult georgeOnly = NpcWardrobeRules.RollDailyWardrobe(
			seed: 12345,
			totalDay: 10,
			season: "spring",
			year: 1,
			isRaining: false,
			isMasqueradeEve: false,
			isDesertFestival: false,
			eligibleNpcs: new[] { "George" });
		NpcDailyOutfitRecord georgeRec = Assert.Single(georgeOnly.Outfits);
		Assert.Equal("George", georgeRec.NpcName);
		Assert.False(string.IsNullOrWhiteSpace(georgeRec.HatId));
		Assert.Equal("", georgeRec.ShirtId);
		Assert.Equal("", georgeRec.ShirtDisplayName);
		Assert.Equal("", georgeRec.ShirtColorHex);
		Assert.Equal("", georgeRec.PantsId);
		Assert.Equal("", georgeRec.PantsDisplayName);
		Assert.Equal("", georgeRec.PantsColorHex);

		// 混排步行成年村民与 George/Lewis/Willy：步行成年人（含互借帽饰者）均获全身穿搭，非支持者保持仅戴帽
		string[] mixedPool = { "Emily", "Haley", "Sam", "Sebastian", "George", "Lewis", "Willy" };
		NpcWardrobeRollResult roll1 = NpcWardrobeRules.RollDailyWardrobe(
			seed: 8888,
			totalDay: 19,
			season: "fall",
			year: 1,
			isRaining: false,
			isMasqueradeEve: true,
			isDesertFestival: false,
			eligibleNpcs: mixedPool,
			forceBorrowPair: true);
		NpcWardrobeRollResult roll2 = NpcWardrobeRules.RollDailyWardrobe(
			seed: 8888,
			totalDay: 19,
			season: "fall",
			year: 1,
			isRaining: false,
			isMasqueradeEve: true,
			isDesertFestival: false,
			eligibleNpcs: Enumerable.Reverse(mixedPool).ToArray(),
			forceBorrowPair: true);

		Assert.Equal(roll1.Outfits.Count, roll2.Outfits.Count);
		Assert.NotEmpty(roll1.Borrows);

		for (int i = 0; i < roll1.Outfits.Count; i++)
		{
			NpcDailyOutfitRecord a = roll1.Outfits[i];
			NpcDailyOutfitRecord b = roll2.Outfits[i];
			Assert.Equal(a.NpcName, b.NpcName);
			Assert.Equal(a.ShirtId, b.ShirtId);
			Assert.Equal(a.ShirtColorHex, b.ShirtColorHex);
			Assert.Equal(a.PantsId, b.PantsId);
			Assert.Equal(a.PantsColorHex, b.PantsColorHex);

			if (NpcOutfitCatalog.SupportsFullBodyOutfit(a.NpcName))
			{
				Assert.True(NpcOutfitCatalog.IsKnownVanillaShirtId(a.ShirtId));
				Assert.False(string.IsNullOrWhiteSpace(a.ShirtDisplayName));
				Assert.True(NpcOutfitCatalog.IsKnownVanillaPantsId(a.PantsId));
				Assert.False(string.IsNullOrWhiteSpace(a.PantsDisplayName));
			}
			else
			{
				Assert.Equal("", a.ShirtId);
				Assert.Equal("", a.PantsId);
			}
		}

		// ToVisualOutfitMap 仅收录支持全身换装且有衣服的村民，自动过滤 George/Lewis/Willy
		Dictionary<string, NpcFullOutfitVisualSpec> visualMap = NpcWardrobeRules.ToVisualOutfitMap(roll1.Outfits);
		Assert.DoesNotContain("George", visualMap.Keys, StringComparer.OrdinalIgnoreCase);
		Assert.DoesNotContain("Lewis", visualMap.Keys, StringComparer.OrdinalIgnoreCase);
		Assert.DoesNotContain("Willy", visualMap.Keys, StringComparer.OrdinalIgnoreCase);
		foreach (NpcDailyOutfitRecord rec in roll1.Outfits.Where(o => NpcOutfitCatalog.SupportsFullBodyOutfit(o.NpcName)))
		{
			Assert.True(visualMap.TryGetValue(rec.NpcName, out NpcFullOutfitVisualSpec? spec));
			Assert.Equal(rec.ShirtId, spec!.ShirtId);
			Assert.Equal(rec.PantsId, spec.PantsId);
			Assert.Equal(rec.HatId, spec.HatId);
		}
	}

	[Fact]
	public void WardrobeAndMasqueradeDtos_RoundTripFullClothingAndDeserializeLegacyHatOnlyJson()
	{
		NpcDailyOutfitRecord fullRecord = new()
		{
			NpcName = "Haley",
			HatId = "(H)88",
			HatDisplayName = "太阳镜",
			ShirtId = "(S)1139",
			ShirtDisplayName = "吊带上衣",
			ShirtColorHex = "#E86F51",
			PantsId = "(P)3",
			PantsDisplayName = "短裙",
			PantsColorHex = "#2D5D8A",
			StyleTag = "summer",
			Reason = "大太阳天戴上清爽遮阳配饰",
			Day = 12,
			Year = 1,
			Season = "summer",
			TotalDay = 40
		};

		NpcDailyOutfitDto dto = NpcWardrobeRules.ToDto(fullRecord);
		string json = JsonSerializer.Serialize(dto);
		NpcDailyOutfitDto? dtoBack = JsonSerializer.Deserialize<NpcDailyOutfitDto>(json);
		Assert.NotNull(dtoBack);

		NpcDailyOutfitRecord recBack = NpcWardrobeRules.FromDto(dtoBack!);
		Assert.Equal("(S)1139", recBack.ShirtId);
		Assert.Equal("吊带上衣", recBack.ShirtDisplayName);
		Assert.Equal("#E86F51", recBack.ShirtColorHex);
		Assert.Equal("(P)3", recBack.PantsId);
		Assert.Equal("短裙", recBack.PantsDisplayName);
		Assert.Equal("#2D5D8A", recBack.PantsColorHex);

		Dictionary<string, NpcFullOutfitVisualSpec> dtoVisual = NpcWardrobeRules.ToVisualOutfitMap(new[] { dtoBack! });
		Assert.Single(dtoVisual);
		Assert.Equal("(S)1139", dtoVisual["Haley"].ShirtId);
		Assert.Equal("#E86F51", dtoVisual["Haley"].ShirtColorHex);

		// 旧版仅戴帽 JSON 反序列化（无上衣/下装字段）：100% 兼容且默认 ""
		const string legacyDailyJson = "{\"NpcName\":\"Haley\",\"HatId\":\"(H)88\",\"HatName\":\"太阳镜\",\"StyleTag\":\"summer\",\"Reason\":\"晴天\",\"BorrowedFrom\":\"\",\"TotalDay\":40}";
		NpcDailyOutfitDto? legacyDto = JsonSerializer.Deserialize<NpcDailyOutfitDto>(legacyDailyJson);
		Assert.NotNull(legacyDto);
		Assert.Equal("", legacyDto!.ShirtId);
		Assert.Equal("", legacyDto.ShirtName);
		Assert.Equal("", legacyDto.ShirtColorHex);
		Assert.Equal("", legacyDto.PantsId);
		Assert.Equal("", legacyDto.PantsName);
		Assert.Equal("", legacyDto.PantsColorHex);

		NpcDailyOutfitRecord legacyRec = NpcWardrobeRules.FromDto(legacyDto);
		Assert.Equal("", legacyRec.ShirtId);
		Assert.Equal("", legacyRec.PantsId);
		Assert.Empty(NpcWardrobeRules.ToVisualOutfitMap(new[] { legacyRec }));

		// MasqueradeNightRecord CloneNight 与 MasqueradeActorDto 完整保留 6 个服装字段
		MasqueradeNightRecord night = new()
		{
			NightId = "masq_full_1",
			TotalDay = 19,
			ThemeId = "starlight_gala",
			Entries =
			{
				new MasqueradeEntryRecord
				{
					ActorId = "npc:Emily",
					DisplayName = "艾米丽",
					IsFarmer = false,
					HatId = "(H)26",
					ShirtId = "(S)1277",
					ShirtName = "丝绸上衣",
					ShirtColorHex = "#7A1E3A",
					PantsId = "(P)2",
					PantsName = "长裙",
					PantsColorHex = "#1F2433",
					OutfitSummary = "「丝绸上衣」配「长裙」与「三重冕」",
					QueueOrder = 1,
					Score = 92
				}
			}
		};
		MasqueradeNightRecord cloned = MasqueradeRules.CloneNight(night);
		MasqueradeEntryRecord clonedEntry = Assert.Single(cloned.Entries);
		Assert.Equal("(S)1277", clonedEntry.ShirtId);
		Assert.Equal("丝绸上衣", clonedEntry.ShirtName);
		Assert.Equal("#7A1E3A", clonedEntry.ShirtColorHex);
		Assert.Equal("(P)2", clonedEntry.PantsId);
		Assert.Equal("长裙", clonedEntry.PantsName);
		Assert.Equal("#1F2433", clonedEntry.PantsColorHex);

		const string legacyActorJson = "{\"ActorId\":\"npc:Haley\",\"DisplayName\":\"海莉\",\"HatId\":\"(H)26\",\"QueueOrder\":1}";
		MasqueradeActorDto? legacyActor = JsonSerializer.Deserialize<MasqueradeActorDto>(legacyActorJson);
		Assert.NotNull(legacyActor);
		Assert.Equal("", legacyActor!.ShirtId);
		Assert.Equal("", legacyActor.PantsId);
	}

	[Fact]
	public void OutfitQuizRules_GeneratesFullOutfitCluesAndRevealsWithoutSpoilersOrRawIds()
	{
		List<OutfitQuizCandidate> pool = new()
		{
			// 1. Emily 穿着“艾米丽的魔法衣”：绝不能在线索中泄漏“艾米丽”！
			new OutfitQuizCandidate(
				NpcName: "Emily",
				DisplayName: "艾米丽",
				HatId: "(H)41",
				HatName: "艾米丽的魔法帽",
				ShirtId: "(S)1127",
				PantsId: "(P)2",
				StyleTag: "masquerade",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.MasqueradeBall,
				ShirtName: "艾米丽的魔法衣",
				ShirtColorHex: "",
				PantsName: "长裙",
				PantsColorHex: "#2D2238"),
			// 2. Haley 常规全身穿搭
			new OutfitQuizCandidate(
				NpcName: "Haley",
				DisplayName: "海莉",
				HatId: "(H)88",
				HatName: "太阳镜",
				ShirtId: "(S)1139",
				PantsId: "(P)3",
				StyleTag: "summer",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.DailyWardrobe,
				ShirtName: "吊带上衣",
				ShirtColorHex: "#E86F51",
				PantsName: "短裙",
				PantsColorHex: "#2D5D8A"),
			// 3. Sam 互借彩蛋全身穿搭
			new OutfitQuizCandidate(
				NpcName: "Sam",
				DisplayName: "山姆",
				HatId: "(H)78",
				HatName: "青蛙帽",
				ShirtId: "(S)1137",
				PantsId: "(P)12",
				StyleTag: "borrowed",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.BorrowedTrick,
				BorrowedFromNpc: "Sebastian",
				BorrowedFromDisplay: "塞巴斯蒂安",
				ShirtName: "运动员夹克",
				ShirtColorHex: "#3B6EA5",
				PantsName: "休闲裤",
				PantsColorHex: "#364D73"),
			// 4. Leah 沙漠节全身改造
			new OutfitQuizCandidate(
				NpcName: "Leah",
				DisplayName: "莉亚",
				HatId: "(H)0",
				HatName: "牛仔帽",
				ShirtId: "(S)1283",
				PantsId: "(P)7",
				StyleTag: "desert",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.DesertMakeover,
				ShirtName: "流苏背心",
				ShirtColorHex: "#D97A36",
				PantsName: "夏威夷草裙",
				PantsColorHex: ""),
			// 5. Abigail 备选全身穿搭（含刻意注入原始 ID 的脏数据测试）
			new OutfitQuizCandidate(
				NpcName: "Abigail",
				DisplayName: "阿比盖尔",
				HatId: "(H)70",
				HatName: "女巫帽",
				ShirtId: "(S)1138",
				PantsId: "(P)10",
				StyleTag: "fall",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.FallbackWardrobe,
				ShirtName: "黑皮夹克",
				ShirtColorHex: "",
				PantsName: "宽松裤",
				PantsColorHex: "#2D333D")
		};

		string[] villagers = { "Emily", "Haley", "Sam", "Sebastian", "Leah", "Abigail", "Alex", "Penny" };
		List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(pool, villagers, new Random(20261206));
		Assert.Equal(5, round.Count);

		foreach (OutfitQuizQuestion q in round)
		{
			Assert.False(string.IsNullOrWhiteSpace(q.ClueLine));
			Assert.False(string.IsNullOrWhiteSpace(q.RevealLine));

			// 绝不泄漏答案姓名、原主人姓名或原始物品 ID
			Assert.DoesNotContain(q.Subject.NpcName, q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain(q.Subject.DisplayName, q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(H)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(S)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(P)", q.ClueLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(H)", q.RevealLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(S)", q.RevealLine, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("(P)", q.RevealLine, StringComparison.OrdinalIgnoreCase);

			if (q.IsBorrowedTrick)
			{
				Assert.DoesNotContain(q.Subject.BorrowedFromNpc!, q.ClueLine, StringComparison.OrdinalIgnoreCase);
				Assert.DoesNotContain(q.Subject.BorrowedFromDisplay!, q.ClueLine, StringComparison.OrdinalIgnoreCase);
				Assert.Contains(q.Subject.BorrowedFromDisplay!, q.RevealLine, StringComparison.Ordinal);
			}

			foreach (string forbidden in NexusForbiddenWords)
			{
				Assert.DoesNotContain(forbidden, q.ClueLine, StringComparison.OrdinalIgnoreCase);
				Assert.DoesNotContain(forbidden, q.RevealLine, StringComparison.OrdinalIgnoreCase);
			}
		}

		// 验证 Haley 正常生成全身线索与揭晓
		OutfitQuizQuestion haleyQ = Assert.Single(round, q => q.AnswerNpc == "Haley");
		Assert.Contains("吊带上衣", haleyQ.ClueLine);
		Assert.Contains("短裙", haleyQ.ClueLine);
		Assert.Contains("太阳镜", haleyQ.ClueLine);
		Assert.Contains("吊带上衣", haleyQ.RevealLine);
		Assert.Contains("短裙", haleyQ.RevealLine);

		// 验证 Sam 互借彩蛋包含全身线索与揭晓
		OutfitQuizQuestion samQ = Assert.Single(round, q => q.AnswerNpc == "Sam");
		Assert.Contains("运动员夹克", samQ.ClueLine);
		Assert.Contains("休闲裤", samQ.ClueLine);
		Assert.Contains("青蛙帽", samQ.ClueLine);
		Assert.Contains("运动员夹克", samQ.RevealLine);
		Assert.Contains("塞巴斯蒂安", samQ.RevealLine);

		// 验证 Emily 含姓名的上衣名被安全拦截，不泄题
		OutfitQuizQuestion emilyQ = Assert.Single(round, q => q.AnswerNpc == "Emily");
		Assert.DoesNotContain("艾米丽", emilyQ.ClueLine);
		Assert.Contains("艾米丽", emilyQ.RevealLine);

		// 验证脏数据 ShirtName="(S)1138" 被拦截，不泄漏原始 ID
		OutfitQuizCandidate rawIdSubject = new(
			"Alex", "亚历克斯", "(H)20", "凉帽", "(S)1138", "(P)0", "casual", "",
			OutfitQuizSourceKind.DailyWardrobe, ShirtName: "(S)1138", PantsName: "(P)0");
		string rawClue = OutfitQuizRules.ResolveClueLine(rawIdSubject, isBorrowedTrick: false);
		Assert.DoesNotContain("(S)", rawClue, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("(P)", rawClue, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void OutfitQuizRules_BlocksNoApostrophePossessivesPreservesBorrowedClothesAndMapsNewStyles()
	{
		// 1. 德语/北欧无撇号所有格防剧透："Emilys magisches Hemd"（主角 Emily）必须被拦截
		OutfitQuizCandidate emilyDe = new(
			NpcName: "Emily",
			DisplayName: "Emily",
			HatId: "(H)4",
			HatName: "Strohhut",
			ShirtId: "(S)1127",
			PantsId: "(P)2",
			StyleTag: "forest",
			ClueHint: "Emilys magisches Hemd leuchtet im Wald.",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "Emilys magisches Hemd",
			PantsName: "Langer Rock");
		string emilyClue = OutfitQuizRules.ResolveClueLine(emilyDe, isBorrowedTrick: false);
		Assert.DoesNotContain("Emily", emilyClue, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Strohhut", emilyClue);
		Assert.Equal("秘境森系风", OutfitQuizRules.StyleLabel("forest"));
		Assert.Equal("矿洞探险风", OutfitQuizRules.StyleLabel("mine"));

		// 2. 互借彩蛋中帽饰含原主人无撇号所有格（"Emilys magischer Hut"）被拦截时，仍应保留全身上下装线索（borrowedClothes）
		OutfitQuizCandidate borrowedSpoilerHat = new(
			NpcName: "Haley",
			DisplayName: "Haley",
			HatId: "(H)41",
			HatName: "Emilys magischer Hut",
			ShirtId: "(S)1277",
			PantsId: "(P)3",
			StyleTag: "borrowed",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.BorrowedTrick,
			BorrowedFromNpc: "Emily",
			BorrowedFromDisplay: "Emily",
			ShirtName: "丝绸上衣",
			PantsName: "短裙");
		string borrowedClue = OutfitQuizRules.ResolveClueLine(borrowedSpoilerHat, isBorrowedTrick: true);
		Assert.DoesNotContain("Emily", borrowedClue, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("丝绸上衣", borrowedClue);
		Assert.Contains("短裙", borrowedClue);

		// 3. AI 润色线索中出现 "Haleys" / "Sams" 同样被拦截，但 "Sam" 绝不误杀 "Sample Shirt" / "Same"；"Gus" 绝不误杀 "Gust Jacket"
		OutfitQuizCandidate samSample = new(
			NpcName: "Sam",
			DisplayName: "Sam",
			HatId: "(H)0",
			HatName: "Cowboy Hat",
			ShirtId: "(S)1140",
			PantsId: "(P)0",
			StyleTag: "casual",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "Sample Shirt",
			PantsName: "Farmer Pants");
		Dictionary<string, string> spoilerAi = new() { ["Sam"] = "Sams Lieblingsjacke ist heute wieder dabei." };
		string samClue = OutfitQuizRules.ResolveClueLine(samSample, isBorrowedTrick: false, spoilerAi);
		Assert.DoesNotContain("Sams", samClue, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Sample Shirt", samClue);
		Assert.Contains("Farmer Pants", samClue);

		OutfitQuizCandidate gusGust = new(
			NpcName: "Gus",
			DisplayName: "Gus",
			HatId: "(H)20",
			HatName: "Straw Hat",
			ShirtId: "(S)1164",
			PantsId: "(P)12",
			StyleTag: "mine",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "Gust Jacket",
			PantsName: "Relaxed Pants");
		string gusClue = OutfitQuizRules.ResolveClueLine(gusGust, isBorrowedTrick: false);
		Assert.Contains("Gust Jacket", gusClue);
		Assert.Contains("Relaxed Pants", gusClue);
	}

	[Fact]
	public void PickDailyOutfit_ExplicitWinterStyleNeverPicksShortsOrShortSkirtInAnySeason()
	{
		string[] seasons = { "spring", "summer", "fall", "winter" };
		HashSet<string> forbiddenWinterPants = new(StringComparer.OrdinalIgnoreCase) { "(P)1", "(P)3", "(P)13" };

		IEnumerable<string> targets = NpcOutfitCatalog.AllIdentities.Select(i => i.NpcName).Append("CustomModNpc");
		foreach (string npc in targets)
		{
			foreach (string season in seasons)
			{
				for (int seed = 0; seed < 20; seed++)
				{
					NpcPickedFullOutfit picked = NpcOutfitCatalog.PickDailyOutfit(
						npc, "winter", season,
						isRaining: false, isMasqueradeEve: false, isDesertFestival: false,
						existingHatId: null, existingHatName: null, seed: seed * 17 + 3);
					Assert.DoesNotContain(picked.PantsId, forbiddenWinterPants);
				}
			}
		}
	}

	[Fact]
	public void FashionStateSnapshot_MasqueradeActiveJudges_RoundTripsJson()
	{
		FashionStateSnapshot snapshot = new()
		{
			Revision = 42,
			MasqueradeActive = true,
			MasqueradeThemeId = "starlight_gala",
			MasqueradeTheme = "星光晚宴",
			MasqueradePhase = "runway",
			MasqueradeActiveJudges = new List<string> { "Emily", "Haley", "Lewis" }
		};

		string json = JsonSerializer.Serialize(snapshot);
		FashionStateSnapshot? roundTripped = JsonSerializer.Deserialize<FashionStateSnapshot>(json);
		Assert.NotNull(roundTripped);
		Assert.Equal(42, roundTripped!.Revision);
		Assert.True(roundTripped.MasqueradeActive);
		Assert.Equal(new[] { "Emily", "Haley", "Lewis" }, roundTripped.MasqueradeActiveJudges);

		// 旧版快照缺省 MasqueradeActiveJudges 字段时反序列化仍为空非空列表
		FashionStateSnapshot? legacy = JsonSerializer.Deserialize<FashionStateSnapshot>("{\"Revision\":1,\"MasqueradeActive\":false}");
		Assert.NotNull(legacy);
		Assert.NotNull(legacy!.MasqueradeActiveJudges);
		Assert.Empty(legacy.MasqueradeActiveJudges);
	}

	[Fact]
	public void AllIdentities_HaveValidHeadPreservationAndHatAnchorMetrics()
	{
		Assert.Equal(25, NpcOutfitCatalog.AllIdentities.Count);
		foreach (NpcVanillaIdentity id in NpcOutfitCatalog.AllIdentities)
		{
			Assert.InRange(id.SkinIndex, 0, 23);
			Assert.InRange(id.CutDown, 12, 19);
			Assert.InRange(id.CutSide, 12, 19);
			Assert.InRange(id.CutUp, 12, 19);
			Assert.InRange(id.HairDrop, 0, 12);
			Assert.InRange(id.HeadShiftY, 0, 3);
			Assert.InRange(id.HatAnchorY, -5, 0);
			// 有效落帽纵向锚点必须保持在发顶/额头上沿，绝不压过双眼
			Assert.InRange(id.HatAnchorY + id.HeadShiftY, -5, -1);
		}

		Assert.True(NpcOutfitCatalog.TryGetIdentity("Abigail", out NpcVanillaIdentity abigail));
		Assert.True(abigail.HairDrop >= 6);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Haley", out NpcVanillaIdentity haley));
		Assert.True(haley.HairDrop >= 5);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Elliott", out NpcVanillaIdentity elliott));
		Assert.True(elliott.HairDrop >= 8);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Linus", out NpcVanillaIdentity linus));
		Assert.Equal(18, linus.CutDown);
		Assert.True(linus.HairDrop >= 3);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Demetrius", out NpcVanillaIdentity demetrius));
		Assert.Equal(12, demetrius.CutDown);
		Assert.Equal(2, demetrius.HeadShiftY);
		Assert.Equal(-5, demetrius.HatAnchorY);
		Assert.Equal(14, demetrius.SkinIndex);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Pam", out NpcVanillaIdentity pam));
		Assert.Equal(19, pam.CutDown);
		Assert.True(pam.HairDrop >= 2);
		Assert.True(pam.HatAnchorY <= -2);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Penny", out NpcVanillaIdentity penny));
		Assert.Equal(18, penny.CutDown);
		Assert.Equal(19, penny.CutUp);
		Assert.True(penny.HatAnchorY <= -2);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Marnie", out NpcVanillaIdentity marnie));
		Assert.Equal(18, marnie.CutDown);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Evelyn", out NpcVanillaIdentity evelyn));
		Assert.Equal(19, evelyn.CutDown);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Clint", out NpcVanillaIdentity clint));
		Assert.Equal(-5, clint.HatAnchorY);
		Assert.True(NpcOutfitCatalog.TryGetIdentity("Sebastian", out NpcVanillaIdentity sebastian));
		Assert.True(sebastian.HairDrop >= 4);
	}

	[Fact]
	public void OutfitQuizPersonaHints_AllSupportedVillagersHaveSpoilerFreeDeductiveClues()
	{
		foreach (NpcVanillaIdentity id in NpcOutfitCatalog.AllIdentities)
		{
			string trait = OutfitQuizPersonaHints.TryGetTraitClue(id.NpcName);
			string spot = OutfitQuizPersonaHints.TryGetTypicalSpotHint(id.NpcName);
			Assert.False(string.IsNullOrWhiteSpace(trait), $"Missing trait clue for {id.NpcName}");
			Assert.False(string.IsNullOrWhiteSpace(spot), $"Missing spot hint for {id.NpcName}");
			Assert.DoesNotContain(id.NpcName, trait, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain(id.NpcName, spot, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Fact]
	public void OutfitQuizRules_OfflineClueWeavesLocationAndTraitWithoutNameLeak()
	{
		OutfitQuizCandidate pam = new(
			NpcName: "Pam",
			DisplayName: "潘姆",
			HatId: "(H)11",
			HatName: "牛仔女郎帽",
			ShirtId: "(S)1143",
			PantsId: "(P)3",
			StyleTag: "desert",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "热带日出T恤",
			PantsName: "短裙",
			LocationHint: "星落餐吧");
		string clue = OutfitQuizRules.ResolveClueLine(pam, isBorrowedTrick: false);
		Assert.Contains("星落餐吧", clue);
		Assert.Contains("巴士站", clue);
		Assert.Contains("热带日出T恤", clue);
		Assert.DoesNotContain("潘姆", clue);
		Assert.DoesNotContain("Pam", clue, StringComparison.OrdinalIgnoreCase);

		// 若 LocationHint 意外含主角名，自动过滤掉地点避免剧透
		OutfitQuizCandidate pierre = new(
			NpcName: "Pierre",
			DisplayName: "皮埃尔",
			HatId: "(H)6",
			HatName: "礼帽",
			ShirtId: "(S)1140",
			PantsId: "(P)0",
			StyleTag: "casual",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "纽扣衬衫",
			PantsName: "农夫裤",
			LocationHint: "皮埃尔的杂货店");
		string pierreClue = OutfitQuizRules.ResolveClueLine(pierre, isBorrowedTrick: false);
		Assert.DoesNotContain("皮埃尔", pierreClue);
		Assert.Contains("老店", pierreClue);
	}

	[Fact]
	public void OutfitQuizRules_ProbeAntiSpoilerAndOfflineFallback()
	{
		OutfitQuizCandidate pam = new(
			NpcName: "Pam",
			DisplayName: "潘姆",
			HatId: "(H)11",
			HatName: "牛仔女郎帽",
			ShirtId: "(S)1143",
			PantsId: "(P)3",
			StyleTag: "desert",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "热带日出T恤",
			PantsName: "短裙",
			LocationHint: "星落餐吧");
		string[] forbidden = { "Pam", "潘姆", "Wizard", "法师", "Kent", "肯特", "Leah", "莉亚" };

		// 合法 AI 套话回复直接通过
		OutfitQuizProbeReply ok = OutfitQuizRules.ResolveProbeReply(
			"大巴车停着也是停着，换身亮堂点的去餐吧喝一杯解解乏！",
			pam, forbidden, isBorrowedTrick: false, OutfitQuizRules.ProbeKindWhy, "为什么换这身？", 0);
		Assert.True(ok.Ok);
		Assert.True(ok.FromAi);
		Assert.Contains("大巴车", ok.Answer);

		// 泄露候选项名字或主角名时拦截并切离线人设兜底
		OutfitQuizProbeReply leakyChoice = OutfitQuizRules.ResolveProbeReply(
			"我可不是莉亚，我平时都爱去酒馆喝酒！",
			pam, forbidden, isBorrowedTrick: false, OutfitQuizRules.ProbeKindHabit, "平时爱干啥？", 0);
		Assert.True(leakyChoice.Ok);
		Assert.False(leakyChoice.FromAi);
		Assert.DoesNotContain("莉亚", leakyChoice.Answer);
		Assert.DoesNotContain("潘姆", leakyChoice.Answer);
		Assert.Contains("巴士站", leakyChoice.Answer);

		// 离线自由提问路由到位置/习惯
		OutfitQuizProbeReply whereOffline = OutfitQuizRules.ResolveProbeReply(
			null, pam, forbidden, isBorrowedTrick: false, null, "你今天在哪逛？", 0);
		Assert.False(whereOffline.FromAi);
		Assert.Contains("星落餐吧", whereOffline.Answer);

		// 互借彩蛋套话禁止泄露原主人与借字
		OutfitQuizCandidate borrowed = pam with
		{
			NpcName = "Sam",
			DisplayName = "山姆",
			SourceKind = OutfitQuizSourceKind.BorrowedTrick,
			BorrowedFromNpc = "Alex",
			BorrowedFromDisplay = "亚历克斯"
		};
		OutfitQuizProbeReply leakyBorrow = OutfitQuizRules.ResolveProbeReply(
			"这是我跟亚历克斯借来的墨镜！",
			borrowed, new[] { "Sam", "山姆", "Alex", "亚历克斯" }, isBorrowedTrick: true, OutfitQuizRules.ProbeKindWhy, "哪来的？", 0);
		Assert.False(leakyBorrow.FromAi);
		Assert.DoesNotContain("亚历克斯", leakyBorrow.Answer);
		Assert.DoesNotContain("山姆", leakyBorrow.Answer);

		// BuildRound 正确挂载并清洗 RevealQuote
		List<OutfitQuizQuestion> round = OutfitQuizRules.BuildRound(
			new[] { pam, borrowed },
			new[] { "Pam", "Sam", "Alex", "Leah", "Kent" },
			new Random(42),
			aiClues: new Dictionary<string, string> { ["Pam"] = "开完大巴换身清爽衣服去酒馆小酌一杯，谁还认不出来？" },
			aiRevealQuotes: new Dictionary<string, string> { ["Pam"] = "哈哈，眼力真毒！穿成这样去餐吧，格斯准保吓一跳！", ["Sam"] = "坏了 (H)11 露馅了" });
		OutfitQuizQuestion? pamQ = round.Find(q => q.AnswerNpc == "Pam");
		OutfitQuizQuestion? samQ = round.Find(q => q.AnswerNpc == "Sam");
		Assert.NotNull(pamQ);
		Assert.NotNull(samQ);
		Assert.Contains("格斯", pamQ!.RevealQuote);
		Assert.Null(samQ!.RevealQuote);
	}

	[Fact]
	public void OutfitQuizRules_TownWideForbiddenTokensBorrowedVerbsAndOfflineProbeScrubbing()
	{
		OutfitQuizCandidate pam = new(
			NpcName: "Pam",
			DisplayName: "潘姆",
			HatId: "(H)11",
			HatName: "牛仔女郎帽",
			ShirtId: "(S)1143",
			PantsId: "(P)3",
			StyleTag: "desert",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.DailyWardrobe,
			ShirtName: "热带日出T恤",
			PantsName: "短裙",
			LocationHint: "索菲亚的葡萄园");
		string[] townForbidden = { "Pam", "潘姆", "Penny", "佩妮", "潘妮", "Sophia", "索菲亚", "Wizard", "法师" };

		// 1. 非选项亲属名（"女儿佩妮"）在开题 AI 线索与套话追问中均被拦截，同时未映射含人名地点也被过滤
		Dictionary<string, string> relativeLeakAi = new()
		{
			["Pam"] = "平时爱去餐吧小酌，家里女儿佩妮总念叨我别喝太晚。"
		};
		Assert.False(OutfitQuizRules.TryCleanSafeClue(relativeLeakAi["Pam"], pam, isBorrowedTrick: false, townForbidden, out _));
		string resolvedClue = OutfitQuizRules.ResolveClueLine(pam, isBorrowedTrick: false, relativeLeakAi, townForbidden);
		Assert.DoesNotContain("佩妮", resolvedClue);
		Assert.DoesNotContain("索菲亚", resolvedClue);
		Assert.Contains("巴士站", resolvedClue);

		OutfitQuizProbeReply relativeLeakProbe = OutfitQuizRules.ResolveProbeReply(
			"别提了，家里女儿佩妮今天又念叨我换身新衣裳去酒馆。",
			pam, townForbidden, isBorrowedTrick: false, OutfitQuizRules.ProbeKindWhere, "你今天去哪了？", 0);
		Assert.True(relativeLeakProbe.Ok);
		Assert.False(relativeLeakProbe.FromAi);
		Assert.DoesNotContain("佩妮", relativeLeakProbe.Answer);
		Assert.DoesNotContain("索菲亚", relativeLeakProbe.Answer);
		Assert.Contains("巴士站", relativeLeakProbe.Answer);

		// 2. BorrowedTrick 拦截新增中英文剧透动词（"借了" / "lend" 等），且不误杀 "blend" / "splendid"
		OutfitQuizCandidate haleyBorrowed = new(
			NpcName: "Haley",
			DisplayName: "海莉",
			HatId: "(H)41",
			HatName: "艾米丽的魔法帽",
			ShirtId: null,
			PantsId: null,
			StyleTag: "borrowed",
			ClueHint: "",
			SourceKind: OutfitQuizSourceKind.BorrowedTrick,
			BorrowedFromNpc: "Emily",
			BorrowedFromDisplay: "艾米丽",
			LocationHint: "艾米丽的缝纫房");
		string[] borrowedVerbs = { "今天顺手借了好友的酷炫帽子出门拍照！", "A kind friend chose to lend this hat for a sunny walk.", "Someone was lending out a bright look today!" };
		foreach (string leaky in borrowedVerbs)
		{
			Assert.False(OutfitQuizRules.TryCleanSafeClue(leaky, haleyBorrowed, isBorrowedTrick: true, townForbidden, out _));
			string safe = OutfitQuizRules.ResolveClueLine(haleyBorrowed, isBorrowedTrick: true, new Dictionary<string, string> { ["Haley"] = leaky }, townForbidden);
			Assert.NotEqual(leaky, safe);
			Assert.DoesNotContain("艾米丽", safe);
			OutfitQuizProbeReply probe = OutfitQuizRules.ResolveProbeReply(leaky, haleyBorrowed, townForbidden, isBorrowedTrick: true, OutfitQuizRules.ProbeKindWhy, "为什么这么穿？", 0);
			Assert.False(probe.FromAi);
		}
		Assert.True(OutfitQuizRules.TryCleanSafeClue(
			"A splendid blend of sunny charm and bold flair today!",
			haleyBorrowed, isBorrowedTrick: true, townForbidden, out string safeBlend));
		Assert.Contains("splendid blend", safeBlend);

		// 3. 离线套话兜底（BuildOfflineProbeReply）同样清洗含原主人姓名的借衣物品与地点
		string offlineWhy = OutfitQuizPersonaHints.BuildOfflineProbeReply(
			haleyBorrowed, isBorrowedTrick: true, OutfitQuizRules.ProbeKindWhy, "为什么戴这顶帽？", 0, townForbidden);
		Assert.DoesNotContain("艾米丽", offlineWhy);
		Assert.DoesNotContain("Emily", offlineWhy, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("今天这身新行头", offlineWhy);

		string offlineWhere = OutfitQuizPersonaHints.BuildOfflineProbeReply(
			haleyBorrowed, isBorrowedTrick: true, OutfitQuizRules.ProbeKindWhere, "今天在哪见到你？", 1, townForbidden);
		Assert.DoesNotContain("艾米丽", offlineWhere);
		Assert.Contains("柳巷", offlineWhere);
	}
}
