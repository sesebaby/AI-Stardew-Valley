using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AISV.Core.Text;

namespace AISV.Core.Persona;

/// <summary>自定义 NPC 预设礼物偏好包（无 (O) 前缀的标准星露谷 1.6 ItemId）。</summary>
public sealed record GiftTastePreset(
	string Key,
	string Label,
	IReadOnlyList<string> LovedIds,
	IReadOnlyList<string> DislikedIds);

/// <summary>瓦片矩形（供 Core 纯规则层表达配偶房 6x9 / 户外小院 4x4 源区域）。</summary>
public readonly record struct TileRect(int X, int Y, int Width, int Height);

/// <summary>
/// 自定义 NPC 完整星露谷 1.6 Content Patcher 2.0.0 世界生态生成器：
/// 负责 Data/Characters（含婚房/小院/亲吻帧/花舞/冬日星/姜岛/生日/亲友/CustomFields）、
/// 订婚与婚后对话、8 大原版节日（Set-Up + MainEvent + _y2）以及无 (O) 前缀的 Data/NPCGiftTastes。
/// </summary>
public static class CustomNpcWorldPackBuilder
{
	private readonly record struct FestivalSpot(int X, int Y, int Facing);

	private sealed record FestivalSpec(
		string Id,
		string DisplayLabel,
		bool HasMainEvent,
		bool UsesHyphenMainEventLayer,
		FestivalSpot[] Spots);

	private static readonly JsonSerializerOptions PackJsonOptions = new()
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private static readonly string[] DefaultDislikedIds = { "167", "330" };

	private static readonly string[] DefaultLikeIds = { "591", "395", "614", "223", "340" };

	private static readonly string[] DefaultHateIds = { "168", "172" };

	private static readonly Dictionary<string, TileRect> SpouseRoomRects = new(StringComparer.OrdinalIgnoreCase)
	{
		["cozy"] = new(18, 0, 6, 9),      // Haley 温馨暖光房
		["botanist"] = new(12, 0, 6, 9),  // Leah 绿意木屋
		["scholar"] = new(6, 0, 6, 9),    // Penny 书阁
		["music"] = new(24, 9, 6, 9),     // Sam 乐手排练室
		["artisan"] = new(6, 18, 6, 9),   // Emily 手作彩艺工坊
		["starry"] = new(24, 0, 6, 9)     // Maru 观星与仪器室
	};

	private static readonly Dictionary<string, TileRect> SpousePatioRects = new(StringComparer.OrdinalIgnoreCase)
	{
		["garden"] = new(4, 0, 4, 4),     // Penny 盆栽花圃小院
		["music"] = new(0, 0, 4, 4),      // Abigail 林间奏乐角
		["books"] = new(12, 4, 4, 4),     // Elliott 露天阅读角
		["workout"] = new(4, 4, 4, 4),    // Alex 户外健身角
		["art"] = new(8, 0, 4, 4),        // Leah 雕塑手作角
		["tea"] = new(8, 4, 4, 4)         // Harvey 清茶花景角
	};

	// 全部 64 组节日坐标均针对星露谷 1.6.15 原版 Year 1 与 Year 2 节日地图做过可达性、无障碍、无原版 NPC 重叠核验。
	private static readonly FestivalSpec[] VanillaFestivals =
	{
		new(
			"spring13", "复活节", HasMainEvent: true, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(18, 54, 2), new FestivalSpot(24, 54, 2),
				new FestivalSpot(27, 54, 2), new FestivalSpot(20, 55, 2),
				new FestivalSpot(25, 56, 2), new FestivalSpot(31, 56, 2),
				new FestivalSpot(18, 58, 1), new FestivalSpot(21, 58, 2)
			}),
		new(
			"spring24", "花舞节", HasMainEvent: true, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(5, 30, 1), new FestivalSpot(23, 31, 3),
				new FestivalSpot(6, 32, 0), new FestivalSpot(18, 32, 0),
				new FestivalSpot(8, 33, 0), new FestivalSpot(16, 33, 0),
				new FestivalSpot(20, 33, 0), new FestivalSpot(22, 34, 0)
			}),
		new(
			"summer11", "夏威夷宴会", HasMainEvent: true, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(23, 10, 2), new FestivalSpot(21, 12, 2),
				new FestivalSpot(44, 15, 3), new FestivalSpot(16, 16, 1),
				new FestivalSpot(18, 17, 2), new FestivalSpot(41, 17, 3),
				new FestivalSpot(39, 19, 0), new FestivalSpot(42, 19, 3)
			}),
		new(
			"summer28", "月光水母起舞", HasMainEvent: false, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(18, 15, 2), new FestivalSpot(21, 15, 2),
				new FestivalSpot(24, 15, 2), new FestivalSpot(27, 15, 2),
				new FestivalSpot(30, 15, 2), new FestivalSpot(33, 15, 2),
				new FestivalSpot(36, 15, 2), new FestivalSpot(39, 15, 2)
			}),
		new(
			"fall16", "星露谷展览会", HasMainEvent: false, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(18, 54, 2), new FestivalSpot(21, 54, 2),
				new FestivalSpot(27, 54, 2), new FestivalSpot(23, 55, 2),
				new FestivalSpot(25, 56, 2), new FestivalSpot(27, 57, 2),
				new FestivalSpot(30, 57, 2), new FestivalSpot(18, 58, 1)
			}),
		new(
			"fall27", "万灵节", HasMainEvent: false, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(19, 53, 2), new FestivalSpot(22, 53, 2),
				new FestivalSpot(25, 53, 2), new FestivalSpot(29, 53, 2),
				new FestivalSpot(27, 54, 2), new FestivalSpot(18, 55, 1),
				new FestivalSpot(21, 55, 2), new FestivalSpot(24, 55, 2)
			}),
		new(
			"winter8", "冰雪节", HasMainEvent: true, UsesHyphenMainEventLayer: true,
			new[]
			{
				new FestivalSpot(63, 22, 2), new FestivalSpot(66, 22, 2),
				new FestivalSpot(69, 22, 2), new FestivalSpot(82, 22, 3),
				new FestivalSpot(65, 24, 2), new FestivalSpot(79, 24, 3),
				new FestivalSpot(76, 26, 2), new FestivalSpot(60, 27, 1)
			}),
		new(
			"winter25", "冬日星盛宴", HasMainEvent: false, UsesHyphenMainEventLayer: false,
			new[]
			{
				new FestivalSpot(18, 54, 2), new FestivalSpot(21, 54, 2),
				new FestivalSpot(24, 54, 2), new FestivalSpot(27, 54, 2),
				new FestivalSpot(25, 56, 2), new FestivalSpot(28, 56, 2),
				new FestivalSpot(18, 58, 1), new FestivalSpot(23, 58, 2)
			})
	};

	/// <summary>6 套内置礼物偏好包（无 (O) 前缀的标准 SDV 1.6 ItemId）。</summary>
	public static IReadOnlyList<GiftTastePreset> GiftTastePresets => new[]
	{
		new GiftTastePreset(
			"flowers",
			Tr.Get("studio.giftPreset.flowers", "花草花束"),
			new[] { "591", "593", "595", "597", "376", "421" },
			DefaultDislikedIds),
		new GiftTastePreset(
			"coffee",
			Tr.Get("studio.giftPreset.coffee", "咖啡甜点"),
			new[] { "395", "614", "253", "221", "222", "223" },
			DefaultDislikedIds),
		new GiftTastePreset(
			"gems",
			Tr.Get("studio.giftPreset.gems", "宝石矿石"),
			new[] { "72", "60", "64", "66", "68", "70" },
			DefaultDislikedIds),
		new GiftTastePreset(
			"seafood",
			Tr.Get("studio.giftPreset.seafood", "海产鲜味"),
			new[] { "149", "150", "720", "227", "228", "727" },
			DefaultDislikedIds),
		new GiftTastePreset(
			"artisan",
			Tr.Get("studio.giftPreset.artisan", "工匠佳酿"),
			new[] { "348", "424", "426", "340", "344", "445" },
			DefaultDislikedIds),
		new GiftTastePreset(
			"books",
			Tr.Get("studio.giftPreset.books", "典籍读物"),
			new[] { "Book_Speed", "Book_Woodcutting", "Book_Defense", "Book_Friendship", "Book_PriceCatalogue", "Book_WildSeeds" },
			DefaultDislikedIds)
	};

	public static GiftTastePreset? FindGiftTastePreset(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return null;
		}
		string trimmed = key.Trim();
		foreach (GiftTastePreset preset in GiftTastePresets)
		{
			if (string.Equals(preset.Key, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				return preset;
			}
		}
		return null;
	}

	public static string MatchGiftTastePresetKey(IReadOnlyList<string>? lovedIds)
	{
		if (lovedIds == null || lovedIds.Count == 0)
		{
			return "";
		}
		HashSet<string> set = new(lovedIds, StringComparer.OrdinalIgnoreCase);
		foreach (GiftTastePreset preset in GiftTastePresets)
		{
			if (preset.LovedIds.Count == set.Count && preset.LovedIds.All(set.Contains))
			{
				return preset.Key;
			}
		}
		return "";
	}

	public static string RoleTitle(CustomNpcRole role) => role switch
	{
		CustomNpcRole.WeekendVisitor => Tr.Get("studio.role.weekendVisitor", "周末访客"),
		CustomNpcRole.Adventurer => Tr.Get("studio.role.adventurer", "独立冒险家"),
		_ => Tr.Get("studio.role.resident", "常驻镇民")
	};

	public static string RoleDescription(CustomNpcRole role) => role switch
	{
		CustomNpcRole.WeekendVisitor => Tr.Get("studio.roleDesc.weekendVisitor", "周五至周日来鹈鹕镇小住，婚后转为常驻农舍。"),
		CustomNpcRole.Adventurer => Tr.Get("studio.roleDesc.adventurer", "平时照常在镇上活动，还会在矿洞、火山与秘林中和你偶遇并肩作战。"),
		_ => Tr.Get("studio.roleDesc.resident", "每天在鹈鹕镇生活，参与冬日星秘密送礼与全部小镇节日。")
	};

	public static string SeasonTitle(string? season) => (season ?? "spring").Trim().ToLowerInvariant() switch
	{
		"summer" => Tr.Get("studio.season.summer", "夏季"),
		"fall" => Tr.Get("studio.season.fall", "秋季"),
		"winter" => Tr.Get("studio.season.winter", "冬季"),
		_ => Tr.Get("studio.season.spring", "春季")
	};

	public static string SpouseRoomStyleTitle(string? style) => (style ?? "cozy").Trim().ToLowerInvariant() switch
	{
		"botanist" => Tr.Get("studio.room.botanist", "绿意花房"),
		"scholar" => Tr.Get("studio.room.scholar", "静谧书阁"),
		"music" => Tr.Get("studio.room.music", "乐手排练室"),
		"artisan" => Tr.Get("studio.room.artisan", "手作工坊"),
		"starry" => Tr.Get("studio.room.starry", "观星阁"),
		_ => Tr.Get("studio.room.cozy", "温馨木屋")
	};

	public static string SpousePatioStyleTitle(string? style) => (style ?? "garden").Trim().ToLowerInvariant() switch
	{
		"music" => Tr.Get("studio.patio.music", "林间奏乐角"),
		"books" => Tr.Get("studio.patio.books", "露天阅读角"),
		"workout" => Tr.Get("studio.patio.workout", "户外健身角"),
		"art" => Tr.Get("studio.patio.art", "雕塑画廊"),
		"tea" => Tr.Get("studio.patio.tea", "清茶花景角"),
		_ => Tr.Get("studio.patio.garden", "花圃小院")
	};

	public static string RelationTypeTitle(string? relationType) => (relationType ?? "Friend").Trim().ToLowerInvariant() switch
	{
		"mentor" => Tr.Get("studio.relation.mentor", "师友"),
		"sibling" => Tr.Get("studio.relation.sibling", "手足"),
		"rival" => Tr.Get("studio.relation.rival", "劲敌"),
		_ => Tr.Get("studio.relation.friend", "挚友")
	};

	public static TileRect ResolveSpouseRoomRect(string? style) =>
		SpouseRoomRects.TryGetValue((style ?? "").Trim(), out TileRect rect) ? rect : SpouseRoomRects["cozy"];

	public static TileRect ResolveSpousePatioRect(string? style) =>
		SpousePatioRects.TryGetValue((style ?? "").Trim(), out TileRect rect) ? rect : SpousePatioRects["garden"];

	/// <summary>根据职业、旅居定位、性格特质与日程模板推导跑腿技能标签（cook / mine / fish / forage）。</summary>
	public static string InferSkills(CustomNpcDraft d)
	{
		HashSet<string> skills = new(StringComparer.OrdinalIgnoreCase);
		string blob = string.Join(" ", d.Occupation, string.Join(" ", d.Traits), d.Likes, d.Lore).ToLowerInvariant();

		if (ContainsAny(blob, "baker", "cook", "chef", "tea", "coffee", "saloon", "sweet", "pastry", "面包", "甜点", "厨", "茶", "咖啡", "烘焙", "料理", "酒馆", "美食")
			|| d.ScheduleTemplate == CustomNpcScheduleTemplate.Shopkeeper)
		{
			skills.Add("cook");
		}
		if (d.Role == CustomNpcRole.Adventurer
			|| ContainsAny(blob, "mine", "miner", "smith", "gem", "ore", "adventur", "explor", "blade", "sword", "矿", "铁匠", "宝石", "冒险", "探险", "铸", "猎"))
		{
			skills.Add("mine");
		}
		if (d.ScheduleTemplate == CustomNpcScheduleTemplate.HarborAngler
			|| ContainsAny(blob, "angler", "fish", "harbor", "sea", "beach", "mariner", "钓", "海", "渔", "港"))
		{
			skills.Add("fish");
		}
		if (d.ScheduleTemplate == CustomNpcScheduleTemplate.ForestScholar
			|| d.Role == CustomNpcRole.Adventurer
			|| ContainsAny(blob, "botan", "herb", "forest", "scholar", "nature", "outdoor", "paint", "flower", "craft", "artisan", "草药", "植物", "林", "山野", "自然", "采集", "花", "画", "手作"))
		{
			skills.Add("forage");
		}

		if (skills.Count == 0)
		{
			skills.Add("forage");
		}

		List<string> ordered = new();
		foreach (string k in new[] { "cook", "mine", "fish", "forage" })
		{
			if (skills.Contains(k))
			{
				ordered.Add(k);
			}
		}
		return string.Join(",", ordered);
	}

	public static Dictionary<string, string> BuildFriendsAndFamily(CustomNpcDraft d)
	{
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
		foreach (CustomNpcBondLink bond in d.InitialBonds)
		{
			if (!string.IsNullOrWhiteSpace(bond.NpcName)
				&& !string.Equals(bond.NpcName, d.NpcId, StringComparison.OrdinalIgnoreCase))
			{
				map[bond.NpcName] = RelationTypeTitle(bond.RelationType);
			}
		}
		return map;
	}

	public static Dictionary<string, string> BuildCustomFields(CustomNpcDraft d, CharacterCard npcCard) => new()
	{
		[PersonaResolver.OwnPrefix + "Managed"] = "true",
		[PersonaResolver.OwnPrefix + "Personality"] = npcCard.Personality,
		[PersonaResolver.OwnPrefix + "Appearance"] = npcCard.Appearance,
		[PersonaResolver.OwnPrefix + "Lore"] = npcCard.Lore,
		[PersonaResolver.OwnPrefix + "SocialTags"] = npcCard.SocialTags,
		[PersonaResolver.OwnPrefix + "Credit"] = "AISV Custom NPC Studio",
		[PersonaResolver.OwnPrefix + "Occupation"] = d.Occupation,
		[PersonaResolver.OwnPrefix + "Role"] = d.Role.ToString(),
		[PersonaResolver.OwnPrefix + "Traits"] = string.Join("、", d.Traits),
		[PersonaResolver.OwnPrefix + "Skills"] = InferSkills(d),
		[PersonaResolver.OwnPrefix + "BirthSeason"] = d.BirthSeason,
		[PersonaResolver.OwnPrefix + "BirthDay"] = d.BirthDay.ToString(CultureInfo.InvariantCulture)
	};

	public static Dictionary<string, object> BuildCharacterEntry(CustomNpcDraft d, CharacterCard npcCard, bool flowerDanceAllowed)
	{
		string shownName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName;
		(string homeLoc, int homeX, int homeY) = CustomNpcStudioRules.DefaultHomeSpot(d.ScheduleTemplate);
		TileRect roomRect = ResolveSpouseRoomRect(d.SpouseRoomStyle);
		TileRect patioRect = ResolveSpousePatioRect(d.SpousePatioStyle);

		Dictionary<string, object> entry = new()
		{
			["DisplayName"] = shownName,
			["BirthSeason"] = d.BirthSeason,
			["BirthDay"] = d.BirthDay,
			["HomeRegion"] = d.HomeRegion,
			["Language"] = "Default",
			["Gender"] = d.Appearance.Gender,
			["Age"] = d.Appearance.Age,
			["Manner"] = 1,
			["SocialAnxiety"] = 1,
			["Optimism"] = 1,
			["Calendar"] = "AlwaysShown",
			["SocialTab"] = "UnknownUntilMet",
			["CanSocialize"] = "TRUE",
			["CanReceiveGifts"] = true,
			["CanBeRomanced"] = d.CanRomance,
			["CanVisitIsland"] = "TRUE",
			["FlowerDanceCanDance"] = d.CanRomance && flowerDanceAllowed,
			["WinterStarParticipant"] = d.Role == CustomNpcRole.Resident ? "true" : "false",
			["SpawnIfMissing"] = true,
			["TextureName"] = d.NpcId,
			["KissSpriteIndex"] = 4,
			["KissSpriteFacingRight"] = true,
			["Size"] = new Dictionary<string, int> { ["X"] = 16, ["Y"] = 32 },
			["SpouseRoom"] = new Dictionary<string, object>
			{
				["MapAsset"] = "spouseRooms",
				["MapSourceRect"] = RectDict(roomRect)
			},
			["SpousePatio"] = new Dictionary<string, object>
			{
				["MapAsset"] = "spousePatios",
				["MapSourceRect"] = RectDict(patioRect)
			},
			["Home"] = new[]
			{
				new Dictionary<string, object>
				{
					["Id"] = "Default",
					["Location"] = homeLoc,
					["Tile"] = new Dictionary<string, int> { ["X"] = homeX, ["Y"] = homeY },
					["Direction"] = "down"
				}
			},
			["CustomFields"] = BuildCustomFields(d, npcCard)
		};

		Dictionary<string, string> friends = BuildFriendsAndFamily(d);
		if (friends.Count > 0)
		{
			entry["FriendsAndFamily"] = friends;
		}
		return entry;
	}

	/// <summary>生成日常 + 花束/美人鱼吊坠完整原版对话键（4 格立绘仅用 $h/$s/$u）。</summary>
	public static Dictionary<string, string> BuildDialogueEntries(CustomNpcDraft d)
	{
		string shownName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName;
		string intro = string.IsNullOrWhiteSpace(d.Catchphrase)
			? $"你好，我是{shownName}。很高兴来到鹈鹕镇。"
			: $"{d.Catchphrase} 我是{shownName}，请多关照！";
		string mon = string.IsNullOrWhiteSpace(d.Occupation)
			? "新的一周开始了，今天也要好好度过。"
			: $"周一得打起精神处理{d.Occupation}的事了。";
		string thu = string.IsNullOrWhiteSpace(d.Likes)
			? "今天天气不错，适合出门走走。"
			: $"要是有机会接触到{d.Likes}，心情就会变好呢。";
		string sat = string.IsNullOrWhiteSpace(d.Catchphrase)
			? "周末大家都比较放松，你也别太累了。"
			: $"{d.Catchphrase} 周末好好歇一歇吧。";

		return new Dictionary<string, string>
		{
			["Introduction"] = intro,
			["Mon"] = mon,
			["Thu"] = thu,
			["Sat"] = sat,
			["AcceptBouquet"] = $"这束花是送给我的吗？$u#$b#其实我也一直在等你开口，以后请多指教啦，@。$h",
			["RejectBouquet_NotFriends"] = "啊，这份心意太突然了……我们还是先多相处一阵子再说吧。$u",
			["RejectBouquet_Divorced"] = "我们之间还有些没解开的心结，现在收下这束花不太合适。$s",
			["RejectMermaidPendant_NotDatable"] = "谢谢你的好意，不过我现在还没有打算走进婚姻呢。",
			["RejectMermaidPendant_NotFriends"] = "美人鱼吊坠可是很郑重的承诺……等我们彼此更了解后再谈吧。$u",
			["RejectMermaidPendant_NeedHouseUpgrade"] = "我也很期待和你一起生活，不过先等农舍再宽敞一点好吗？$h"
		};
	}

	/// <summary>生成婚后完整对话表（Characters/Dialogue/MarriageDialogue{id}）。</summary>
	public static Dictionary<string, string> BuildMarriageDialogueEntries(CustomNpcDraft d)
	{
		string shownName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName;
		string id = d.NpcId;
		string jobHint = string.IsNullOrWhiteSpace(d.Occupation) ? "手头的小活计" : d.Occupation;
		string likeHint = string.IsNullOrWhiteSpace(d.Likes) ? "热茶和暖阳" : d.Likes;
		string catchPrefix = string.IsNullOrWhiteSpace(d.Catchphrase) ? "" : d.Catchphrase.Trim() + " ";

		return new Dictionary<string, string>
		{
			["Rainy_Day_0"] = $"早安，@。外头在下雨，出门记得披件外套，别着凉了。$h",
			["Rainy_Day_1"] = $"听着雨滴打在屋檐上的声音，和你在屋里待着就很安心。$u",
			["Rainy_Day_2"] = $"下雨天正好整理一下{jobHint}的笔记，等你忙完回来一起喝口热的。",
			["Rainy_Night_0"] = $"雨声渐渐小了，今天辛苦你啦，早点歇着吧。$h",
			["Rainy_Night_1"] = $"外边湿漉漉的，还是咱们自己家最暖和。$u",
			["Rainy_Night_2"] = $"我把屋里收拾好了，今晚好好睡一觉。",
			["Indoor_Day_0"] = $"{catchPrefix}早安，@！今天农场里有什么安排？$h",
			["Indoor_Day_1"] = $"我刚把屋里通风打扫了一遍，空气清爽多了。$h",
			["Indoor_Day_2"] = $"忙完农活别忘了吃口东西，要是有{likeHint}就更完美了。",
			["Indoor_Night_0"] = $"欢迎回家，@。今天在外面顺不顺利？$h",
			["Indoor_Night_1"] = $"忙了一整天，快坐下来喘口气吧，我陪你聊会儿天。$u",
			["Indoor_Night_2"] = $"夜深了，明天还有新的一天等着咱们呢。",
			["Outdoor_0"] = $"农场的风吹过来真舒服，每天醒来能看到这片景色真好。$h",
			["Outdoor_1"] = $"我出来透透气，顺便看看院子周边有没有需要照料的地方。",
			["Outdoor_2"] = $"你忙你的，我就在屋前转转，随时喊我一声就行。$h",
			["Good_0"] = $"和你在一起的日子，每天都像刚晒过太阳的被子一样暖烘烘的。$u",
			["Good_1"] = $"遇到你之后，我才真正觉得鹈鹕镇是我的家。$h",
			["Good_2"] = $"{catchPrefix}能成为你的伴侣，是{shownName}最庆幸的事。$u",
			["Neutral_0"] = "今天过得挺平静的，安安稳稳的也很好。",
			["Neutral_1"] = $"我在盘算着最近{jobHint}的新点子，回头讲给你听。",
			["Neutral_2"] = "要是有什么需要我搭把手的，随时告诉我。",
			[$"funLeave_{id}"] = $"我今天想去镇上逛逛、看看老朋友们，晚饭前准时回来。$h",
			[$"funReturn_{id}"] = $"我回来啦，@！在镇上转了一圈，果然还是回到你身边最踏实。$h",
			[$"patio_{id}"] = $"在小院里吹吹风、晒晒太阳，感觉一整天都有干劲了。$h"
		};
	}

	/// <summary>生成订婚期对话键（Data/EngagementDialogue：{id}0 / {id}1）。</summary>
	public static Dictionary<string, string> BuildEngagementDialogueEntries(CustomNpcDraft d)
	{
		string id = d.NpcId;
		return new Dictionary<string, string>
		{
			[$"{id}0"] = "一想到过几天就要举行婚礼了，心里又紧张又欢喜呢。$u#$e#以后咱们就是真正的一家人了！$h",
			[$"{id}1"] = "我已经开始收拾行李、想象搬进农舍后的清晨了。$h#$e#谢谢你选择我，@。$u"
		};
	}

	/// <summary>
	/// 生成标准 10 段 `/`-分隔的 Data/NPCGiftTastes 字符串：
	/// LoveDlg/LoveIds/LikeDlg/LikeIds/DislikeDlg/DislikeIds/HateDlg/HateIds/NeutralDlg/NeutralIds
	/// 严格保证所有 ItemId 均为无 (O) 前缀的标准星露谷 1.6 ID，且台词绝不含 `/`。
	/// </summary>
	public static string BuildGiftTasteLine(CustomNpcDraft d)
	{
		List<string> loved = d.LovedGiftIds.Count > 0
			? new List<string>(d.LovedGiftIds)
			: InferDefaultLovedIds(d);

		HashSet<string> lovedSet = new(loved, StringComparer.OrdinalIgnoreCase);

		List<string> disliked = d.DislikedGiftIds.Count > 0
			? d.DislikedGiftIds.Where(id => !lovedSet.Contains(id)).ToList()
			: DefaultDislikedIds.Where(id => !lovedSet.Contains(id)).ToList();

		HashSet<string> dislikedSet = new(disliked, StringComparer.OrdinalIgnoreCase);

		List<string> liked = DefaultLikeIds
			.Where(id => !lovedSet.Contains(id) && !dislikedSet.Contains(id))
			.ToList();

		List<string> hated = DefaultHateIds
			.Where(id => !lovedSet.Contains(id) && !dislikedSet.Contains(id))
			.ToList();

		string catchNote = StripGiftDelimiters(d.Catchphrase);
		string loveDlg = string.IsNullOrEmpty(catchNote)
			? "天哪，这正是我最喜欢的！谢谢你，@！$h"
			: $"{catchNote} 这正是我最喜欢的！谢谢你，@！$h";
		string likeDlg = "真贴心，我很喜欢这份礼物，谢谢你！$h";
		string dislikeDlg = "呃……谢谢你的好意，不过我不太习惯这个。$s";
		string hateDlg = "抱歉，这个我实在收不下……$s";
		string neutralDlg = "谢谢你特意带礼物给我。";

		string[] segments =
		{
			StripGiftDelimiters(loveDlg),
			string.Join(" ", loved),
			StripGiftDelimiters(likeDlg),
			string.Join(" ", liked),
			StripGiftDelimiters(dislikeDlg),
			string.Join(" ", disliked),
			StripGiftDelimiters(hateDlg),
			string.Join(" ", hated),
			StripGiftDelimiters(neutralDlg),
			""
		};
		return string.Join("/", segments);
	}

	/// <summary>生成完整 Content Patcher 2.0.0 内容包（支持空列表生成合法 Changes: []）。</summary>
	public static ContentPatcherPackOutput BuildPack(
		IReadOnlyList<CustomNpcDraft> mergedDrafts,
		CustomNpcDraft? activeDraft = null,
		IReadOnlySet<string>? noDanceNpcIds = null)
	{
		Dictionary<string, object> manifest = new()
		{
			["Name"] = "AISV Custom NPCs (Generated)",
			["Author"] = "AISV Studio",
			["Version"] = "1.0.0",
			["Description"] = "Custom NPCs generated in-game by AI Stardew Valley Character Studio.",
			["UniqueID"] = CustomNpcStudioRules.GeneratedPackUniqueId,
			["UpdateKeys"] = Array.Empty<string>(),
			["ContentPackFor"] = new Dictionary<string, string>
			{
				["UniqueID"] = "Pathoschild.ContentPatcher"
			}
		};

		List<object> changes = new();
		if (mergedDrafts.Count > 0)
		{
			Dictionary<string, object> characterEntries = new();
			Dictionary<string, string> giftTasteEntries = new();
			Dictionary<string, string> engagementEntries = new();

			foreach (CustomNpcDraft d in mergedDrafts)
			{
				CharacterCard npcCard = CustomNpcStudioRules.BuildCharacterCard(d);
				bool flowerDanceAllowed = noDanceNpcIds == null || !noDanceNpcIds.Contains(d.NpcId);
				characterEntries[d.NpcId] = BuildCharacterEntry(d, npcCard, flowerDanceAllowed);
				giftTasteEntries[d.NpcId] = BuildGiftTasteLine(d);
				foreach (KeyValuePair<string, string> kv in BuildEngagementDialogueEntries(d))
				{
					engagementEntries[kv.Key] = kv.Value;
				}
			}

			changes.Add(new Dictionary<string, object>
			{
				["Action"] = "EditData",
				["Target"] = "Data/Characters",
				["Entries"] = characterEntries
			});

			changes.Add(new Dictionary<string, object>
			{
				["Action"] = "EditData",
				["Target"] = "Data/NPCGiftTastes",
				["Entries"] = giftTasteEntries
			});

			changes.Add(new Dictionary<string, object>
			{
				["Action"] = "EditData",
				["Target"] = "Data/EngagementDialogue",
				["Entries"] = engagementEntries
			});

			foreach (CustomNpcDraft d in mergedDrafts)
			{
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "Load",
					["Target"] = $"Characters/{d.NpcId}",
					["FromFile"] = $"assets/{d.NpcId}_sprites.png"
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "Load",
					["Target"] = $"Portraits/{d.NpcId}",
					["FromFile"] = $"assets/{d.NpcId}_portrait.png"
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "Load",
					["Target"] = $"Characters/schedules/{d.NpcId}",
					["FromFile"] = "assets/blank.json"
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "EditData",
					["Target"] = $"Characters/schedules/{d.NpcId}",
					["Entries"] = CustomNpcStudioRules.BuildScheduleEntries(d.ScheduleTemplate)
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "Load",
					["Target"] = $"Characters/Dialogue/{d.NpcId}",
					["FromFile"] = "assets/blank.json"
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "EditData",
					["Target"] = $"Characters/Dialogue/{d.NpcId}",
					["Entries"] = BuildDialogueEntries(d)
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "Load",
					["Target"] = $"Characters/Dialogue/MarriageDialogue{d.NpcId}",
					["FromFile"] = "assets/blank.json"
				});
				changes.Add(new Dictionary<string, object>
				{
					["Action"] = "EditData",
					["Target"] = $"Characters/Dialogue/MarriageDialogue{d.NpcId}",
					["Entries"] = BuildMarriageDialogueEntries(d)
				});
			}

			AddFestivalPatches(changes, mergedDrafts);
		}

		Dictionary<string, object> content = new()
		{
			["Format"] = "2.0.0",
			["Changes"] = changes
		};

		CustomNpcDraft? effectiveActive = activeDraft ?? (mergedDrafts.Count > 0 ? mergedDrafts[^1] : null);
		CharacterCard activeCard = effectiveActive != null ? CustomNpcStudioRules.BuildCharacterCard(effectiveActive) : new CharacterCard();
		string shareCode = "";
		if (effectiveActive != null)
		{
			shareCode = CharacterCardShare.TryEncodeStudio(activeCard, effectiveActive, out string studioCode, out _)
				? studioCode
				: CharacterCardShare.Encode(activeCard);
		}
		string spriteRel = effectiveActive != null ? $"assets/{effectiveActive.NpcId}_sprites.png" : "";
		string portraitRel = effectiveActive != null ? $"assets/{effectiveActive.NpcId}_portrait.png" : "";

		return new ContentPatcherPackOutput(
			CustomNpcStudioRules.PackFolder,
			JsonSerializer.Serialize(manifest, PackJsonOptions),
			JsonSerializer.Serialize(content, PackJsonOptions),
			activeCard,
			shareCode,
			spriteRel,
			portraitRel,
			"assets/blank.json",
			"{}");
	}

	private static void AddFestivalPatches(List<object> changes, IReadOnlyList<CustomNpcDraft> drafts)
	{
		foreach (FestivalSpec fest in VanillaFestivals)
		{
			Dictionary<string, string> entries = new();
			List<object> textOps = new();

			for (int i = 0; i < drafts.Count; i++)
			{
				CustomNpcDraft d = drafts[i];
				FestivalSpot spot = fest.Spots[i % fest.Spots.Length];
				string actorPlacement = $"{d.NpcId} {spot.X} {spot.Y} {spot.Facing}";

				textOps.Add(BuildAppendOp("Set-Up_additionalCharacters", actorPlacement));
				textOps.Add(BuildAppendOp("Set-Up_additionalCharacters_y2", actorPlacement));

				if (fest.HasMainEvent)
				{
					textOps.Add(BuildAppendOp("MainEvent_additionalCharacters", actorPlacement));
					textOps.Add(BuildAppendOp("MainEvent_additionalCharacters_y2", actorPlacement));
					if (fest.UsesHyphenMainEventLayer)
					{
						// SDV 1.6 冰雪节主事件脚本使用 "loadActors Main-Event"
						textOps.Add(BuildAppendOp("Main-Event_additionalCharacters", actorPlacement));
						textOps.Add(BuildAppendOp("Main-Event_additionalCharacters_y2", actorPlacement));
					}
				}

				(string y1Line, string y2Line, string spouseLine) = BuildFestivalLines(fest.Id, fest.DisplayLabel, d);
				entries[d.NpcId] = y1Line;
				entries[$"{d.NpcId}_y2"] = y2Line;
				entries[$"{d.NpcId}_spouse"] = spouseLine;
			}

			changes.Add(new Dictionary<string, object>
			{
				["Action"] = "EditData",
				["Target"] = $"Data/Festivals/{fest.Id}",
				["Entries"] = entries,
				["TextOperations"] = textOps
			});
		}
	}

	private static Dictionary<string, object> BuildAppendOp(string entryKey, string value) => new()
	{
		["Operation"] = "Append",
		["Target"] = new[] { "Entries", entryKey },
		["Value"] = value,
		["Delimiter"] = "/"
	};

	private static (string Y1, string Y2, string Spouse) BuildFestivalLines(string festivalId, string label, CustomNpcDraft d)
	{
		string catchPrefix = string.IsNullOrWhiteSpace(d.Catchphrase) ? "" : d.Catchphrase.Trim() + " ";
		return festivalId switch
		{
			"spring13" => (
				$"{catchPrefix}复活节真热闹，广场上到处都是彩蛋的香味！$h",
				"今年我仔细观察了藏蛋路线，看看谁能拔得头筹吧！$h",
				"亲爱的，等下寻蛋比赛加油，我就在广场边替你鼓掌！$u"),
			"spring24" => (
				$"{catchPrefix}春风里全是花香，花舞节的草地真漂亮。$h",
				"又是一年花舞节，镇上的大家看起来都神采奕奕的。$h",
				"能和你在花海里共舞一曲，这一整年都会好运连连吧。$u"),
			"summer11" => (
				"大锅里的夏威夷浓汤香气飘满整个海滩了！$h",
				"今年州长看起来兴致很高，不知道大家往锅里放了什么宝贝。",
				"海风吹着真舒服，待会儿尝完汤我们沿着海岸线走走吧。$u"),
			"summer28" => (
				"夏夜的海面静悄悄的，就等月光水母游过来了……",
				"每年看一次月光水母起舞，都觉得夏天没有白过。$h",
				"靠我近一点，夜风有点凉——看，水母的微光亮起来了。$u"),
			"fall16" => (
				$"{catchPrefix}星露谷展览会的摊位好丰盛，我逛得眼花缭乱！$h",
				"今年你的农产品展示台肯定能吸引全场目光！$h",
				"走吧亲爱的，咱们把小游戏玩个遍再回家！$h"),
			"fall27" => (
				"万灵节的南瓜灯一亮起来，整条街都神秘兮兮的。",
				"听说迷宫深处藏着黄金南瓜，你打算去试试身手吗？$h",
				"牵好我的手，待会儿进迷宫可别被骷髅架子吓一跳呀。$u"),
			"winter8" => (
				"冰雪节的冰雕手艺真厉害，冷风吹着都觉得有意思！$h",
				"冰面冻得结结实实，今年的冰钓比赛肯定精彩。$h",
				"手凉不凉？看完冰钓比赛咱们就回去烤火喝热茶吧。$u"),
			"winter25" => (
				$"{catchPrefix}冬日星盛宴快乐！大雪天里大家聚在一起最暖心了。$h",
				"一年过得真快呀，能和鹈鹕镇的朋友们共度冬日星真好。$h",
				"冬日星快乐，@！今年最珍贵的礼物，就是有你陪在身边。$u"),
			_ => (
				$"{catchPrefix}{label}真热闹！$h",
				$"今年的{label}气氛也很棒！$h",
				$"和你一起过{label}真开心。$u")
		};
	}

	private static List<string> InferDefaultLovedIds(CustomNpcDraft d)
	{
		string blob = string.Join(" ", d.Occupation, string.Join(" ", d.Traits), d.Likes).ToLowerInvariant();
		if (ContainsAny(blob, "花", "草药", "植物", "flower", "botan", "herb"))
		{
			return new List<string> { "591", "593", "595", "597", "376", "421" };
		}
		if (ContainsAny(blob, "矿", "宝石", "冒险", "铁匠", "gem", "mine", "smith") || d.Role == CustomNpcRole.Adventurer)
		{
			return new List<string> { "72", "60", "64", "66", "68", "70" };
		}
		if (ContainsAny(blob, "钓", "海", "鱼", "fish", "angler", "sea") || d.ScheduleTemplate == CustomNpcScheduleTemplate.HarborAngler)
		{
			return new List<string> { "149", "150", "720", "227", "228", "727" };
		}
		if (ContainsAny(blob, "书", "学", "记录", "book", "scholar", "archiv") || d.ScheduleTemplate == CustomNpcScheduleTemplate.ForestScholar)
		{
			return new List<string> { "Book_Speed", "Book_Friendship", "Book_WildSeeds", "395", "614" };
		}
		if (ContainsAny(blob, "手工", "工匠", "酒", "画", "artisan", "craft", "paint"))
		{
			return new List<string> { "348", "424", "426", "340", "344", "445" };
		}
		return new List<string> { "395", "614", "253", "221", "222", "223" };
	}

	private static Dictionary<string, int> RectDict(TileRect r) => new()
	{
		["X"] = r.X,
		["Y"] = r.Y,
		["Width"] = r.Width,
		["Height"] = r.Height
	};

	private static string StripGiftDelimiters(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		StringBuilder sb = new(text.Length);
		foreach (char c in text)
		{
			if (c == '/' || c == '\r' || c == '\n')
			{
				sb.Append(' ');
			}
			else
			{
				sb.Append(c);
			}
		}
		return sb.ToString().Trim();
	}

	private static bool ContainsAny(string haystack, params string[] needles)
	{
		foreach (string n in needles)
		{
			if (haystack.Contains(n, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}
}
