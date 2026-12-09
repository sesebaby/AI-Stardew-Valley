using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Fashion;
using AISV.Core.Text;

namespace AISV.Core.Looks;

/// <summary>
/// 原版步行成年村民的基础外观身份与保头换装裁切参数（经 SDV 1.6.15 Characters / skinColors 逐像素实测核验）。
/// 换装渲染保留原版行走图真实头脸与垂发/胡须，仅替换颈下服装与肢体，并在原版头顶叠戴帽饰。
/// </summary>
public sealed record NpcVanillaIdentity(
	string NpcName,
	bool IsFemale,
	int SkinIndex,
	int HairStyle,
	string HairColorHex,
	string EyeColorHex,
	int Accessory = -1,
	int CutDown = 16,
	int CutSide = 16,
	int CutUp = 15,
	int HairDrop = 0,
	int HeadShiftY = 0,
	int HatAnchorY = 0);

/// <summary>经 SDV 1.6.15 Data/Shirts 核验的稳定 (S) 上衣条目。</summary>
public sealed record ShirtCatalogEntry(
	string ShirtId,
	string DefaultName,
	string StyleTag,
	bool CanBeDyed,
	bool PreferFemale = false,
	bool PreferMale = false);

/// <summary>经 SDV 1.6.15 Data/Pants 核验的稳定 (P) 下装/裙装条目。</summary>
public sealed record PantsCatalogEntry(
	string PantsId,
	string DefaultName,
	string StyleTag,
	bool CanBeDyed,
	bool PreferFemale = false);

/// <summary>为单个村民确定性搭配出的整套全身换装方案。</summary>
public sealed record NpcPickedFullOutfit(
	string ShirtId,
	string ShirtName,
	string ShirtColorHex,
	string PantsId,
	string PantsName,
	string PantsColorHex,
	string HatId,
	string HatName,
	string StyleTag);

/// <summary>供渲染层消费的轻量全身穿搭视觉规格（纯 Core DTO，零 MonoGame/SDV 依赖）。</summary>
public sealed record NpcFullOutfitVisualSpec(
	string NpcName,
	string? ShirtId,
	string? ShirtColorHex,
	string? PantsId,
	string? PantsColorHex,
	string? HatId);

/// <summary>
/// 全身原版服装目录与确定性穿搭生成器（纯 Core，零 SMAPI/SDV/MonoGame 依赖）。
/// 覆盖 25 位步行成年村民（严格排除轮椅 George、儿童 Jas/Vincent/Leo、非人 Dwarf/Krobus 与常驻戴帽角色）
/// 以及经 SDV 1.6.15 校验的 64 件 <c>(S)</c> 上衣与 12 件 <c>(P)</c> 下装/裙装。
/// </summary>
public static class NpcOutfitCatalog
{
	private static readonly NpcVanillaIdentity[] IdentityList =
	{
		// 参数顺序：NpcName, IsFemale, SkinIndex, HairStyle, HairHex, EyeHex, Accessory, CutDown, CutSide, CutUp, HairDrop, HeadShiftY, HatAnchorY
		new("Abigail",   true,  23, 29, "#7B42B8", "#2E8B57", -1, 17, 17, 19,  8, 0, -2),
		new("Alex",      false, 22,  0, "#7A4624", "#2E7D32", -1, 15, 15, 15,  0, 0, -4),
		new("Caroline",  true,  22, 25, "#1E9E4A", "#2E7D60", -1, 17, 16, 17,  3, 0, -2),
		new("Clint",     false,  3,  2, "#9C5430", "#3B82C4",  0, 15, 15, 14,  2, 0, -5),
		new("Demetrius", false, 14, 11, "#2B1C14", "#2B1B12", -1, 12, 12, 12,  0, 2, -5),
		new("Elliott",   false, 22, 47, "#C95420", "#2E8B57", -1, 14, 14, 14, 10, 0, -4),
		new("Emily",     true,   0, 27, "#1E7AE6", "#D43B4A", -1, 16, 16, 16,  2, 0, -3),
		new("Evelyn",    true,  10, 41, "#D8D4DE", "#5A4A60", -1, 19, 19, 19,  0, 0, -1),
		new("Gus",       false, 11,  4, "#8C4A1E", "#4A3020", 22, 16, 15, 14,  0, 0, -4),
		new("Haley",     true,  22, 26, "#F5D25B", "#2E9CE6", -1, 17, 17, 16,  6, 0, -2),
		new("Harvey",    false, 22, 46, "#8A542C", "#3A7A4A", 17, 14, 14, 14,  0, 0, -4),
		new("Jodi",      true,  22, 36, "#B87A3C", "#3A6CC8", -1, 17, 17, 16,  5, 0, -2),
		new("Kent",      false, 20,  3, "#C88A2E", "#3C84B8", -1, 14, 14, 14,  0, 0, -4),
		new("Leah",      true,  22, 24, "#D4521E", "#7C3AA8", -1, 17, 17, 17,  6, 0, -2),
		new("Linus",     false, 23, 44, "#D6D6D6", "#4E8A38", 20, 18, 18, 17,  3, 0, -2),
		new("Marnie",    true,  22, 40, "#8C4A22", "#5A3A2A", -1, 18, 18, 18,  4, 0, -2),
		new("Maru",      true,   4, 25, "#7A2418", "#4A2820", 25, 17, 17, 17,  0, 0, -2),
		new("Pam",       true,  20, 40, "#E2B85A", "#6C4C78", -1, 19, 17, 17,  2, 0, -2),
		new("Penny",     true,   3, 41, "#D4562A", "#2E9664", -1, 18, 18, 19,  0, 0, -2),
		new("Pierre",    false,  0,  4, "#C46A28", "#3B74B8",  8, 15, 15, 14,  0, 0, -4),
		new("Robin",     true,  20, 16, "#D45A24", "#2E9674", -1, 16, 16, 15,  0, 0, -3),
		new("Sam",       false, 22,  8, "#F0C83C", "#349642", -1, 15, 15, 14,  0, 0, -4),
		new("Sandy",     true,  22, 22, "#D42868", "#2B3458", -1, 16, 16, 16,  7, 0, -3),
		new("Sebastian", false,  0,  9, "#261E38", "#3B3458", -1, 15, 15, 15,  4, 0, -4),
		new("Shane",     false,  0,  2, "#3A2C46", "#3B3242", -1, 15, 15, 14,  0, 0, -4)
	};

	private static readonly ShirtCatalogEntry[] ShirtList =
	{
		new("(S)1000", "经典背带裤",   "casual",     false),
		new("(S)1002", "薄荷女式衬衫", "spring",     false, PreferFemale: true),
		new("(S)1010", "西装上衣",     "masquerade", false, PreferMale: true),
		new("(S)1016", "夜空 T 恤",    "masquerade", false),
		new("(S)1018", "棕色夹克衫",   "fall",       false),
		new("(S)1019", "水手服",       "summer",     false),
		new("(S)1027", "粉色条纹衫",   "spring",     false, PreferFemale: true),
		new("(S)1028", "爱心 T 恤",    "spring",     false),
		new("(S)1034", "绿色束腰上衣", "forest",     false),
		new("(S)1035", "靓红女式衬衫", "masquerade", false, PreferFemale: true),
		new("(S)1039", "复古彩虹衫",   "summer",     false),
		new("(S)1123", "领带衬衫",     "masquerade", true,  PreferMale: true),
		new("(S)1127", "艾米丽的魔法衣", "forest",   false),
		new("(S)1128", "条纹衫",       "summer",     true),
		new("(S)1131", "牛仔披风",     "desert",     true),
		new("(S)1137", "运动员夹克",   "casual",     true,  PreferMale: true),
		new("(S)1138", "黑皮夹克",     "mine",       false),
		new("(S)1139", "吊带上衣",     "summer",     true,  PreferFemale: true),
		new("(S)1140", "纽扣衬衫",     "casual",     true),
		new("(S)1143", "扎染上衣",     "summer",     false),
		new("(S)1154", "法兰绒上衣",   "fall",       true),
		new("(S)1155", "轰炸机夹克",   "mine",       false),
		new("(S)1157", "钓鱼背心",     "rain",       false),
		new("(S)1160", "灰色卫衣",     "winter",     false),
		new("(S)1161", "蓝色卫衣",     "winter",     false),
		new("(S)1162", "红色卫衣",     "winter",     false),
		new("(S)1163", "牛仔夹克",     "mine",       false),
		new("(S)1164", "运动风衣",     "rain",       false),
		new("(S)1171", "绿洲礼服",     "masquerade", false, PreferFemale: true),
		new("(S)1173", "平整领结衫",   "spring",     true,  PreferFemale: true),
		new("(S)1178", "龟脖毛衣",     "winter",     true),
		new("(S)1183", "灰色西装",     "masquerade", false, PreferMale: true),
		new("(S)1184", "红色无尾礼服", "masquerade", false, PreferMale: true),
		new("(S)1185", "藏青色无尾礼服", "masquerade", false, PreferMale: true),
		new("(S)1187", "叶子上衣",     "forest",     false),
		new("(S)1191", "衬衫领结",     "spring",     true),
		new("(S)1193", "海洋上衣",     "summer",     false),
		new("(S)1197", "紫色女式衬衫", "forest",     false, PreferFemale: true),
		new("(S)1198", "老式 Polo 衫", "casual",     false),
		new("(S)1199", "托加长袍",     "desert",     false),
		new("(S)1200", "星星 T 恤",    "masquerade", true),
		new("(S)1204", "假日 T 恤",    "summer",     false),
		new("(S)1211", "深色夹克",     "mine",       false),
		new("(S)1212", "日落 T 恤",    "desert",     false),
		new("(S)1214", "大海 T 恤",    "summer",     false),
		new("(S)1215", "神秘衣",       "forest",     false),
		new("(S)1218", "开衫",         "fall",       true),
		new("(S)1221", "皮带外套",     "winter",     false),
		new("(S)1222", "金边 T 恤",    "masquerade", true),
		new("(S)1231", "帆布夹克",     "mine",       false),
		new("(S)1237", "棕色西装",     "fall",       false, PreferMale: true),
		new("(S)1241", "护林员制服",   "mine",       false),
		new("(S)1243", "皇室披风",     "masquerade", false),
		new("(S)1251", "红色法兰绒上衣", "fall",     false),
		new("(S)1253", "暖色法兰绒上衣", "fall",     false),
		new("(S)1255", "绿色法兰绒上衣", "forest",   false),
		new("(S)1258", "春季 T 恤",    "spring",     false),
		new("(S)1260", "雨衣",         "rain",       false),
		new("(S)1271", "短夹克",       "casual",     true),
		new("(S)1272", "圆点上衣",     "spring",     true,  PreferFemale: true),
		new("(S)1277", "丝绸上衣",     "masquerade", true,  PreferFemale: true),
		new("(S)1283", "流苏背心",     "desert",     true),
		new("(S)1289", "暗色西装",     "masquerade", false, PreferMale: true),
		new("(S)1296", "热带日出 T 恤", "summer",    false)
	};

	private static readonly PantsCatalogEntry[] PantsList =
	{
		new("(P)0",  "农夫裤",     "casual",     true),
		new("(P)1",  "短裤",       "summer",     true),
		new("(P)2",  "长裙",       "masquerade", true,  PreferFemale: true),
		new("(P)3",  "短裙",       "spring",     true,  PreferFemale: true),
		new("(P)4",  "褶裙",       "spring",     true,  PreferFemale: true),
		new("(P)7",  "夏威夷草裙", "summer",     false, PreferFemale: true),
		new("(P)8",  "精灵裤",     "forest",     true),
		new("(P)9",  "紧身裤",     "casual",     true),
		new("(P)10", "宽松裤",     "mine",       true),
		new("(P)11", "简单长裙",   "masquerade", true,  PreferFemale: true),
		new("(P)12", "休闲裤",     "fall",       true),
		new("(P)13", "休闲短裤",   "summer",     true)
	};

	private static readonly Dictionary<string, NpcVanillaIdentity> IdentityMap =
		IdentityList.ToDictionary(i => i.NpcName, StringComparer.OrdinalIgnoreCase);

	private static readonly Dictionary<string, ShirtCatalogEntry> ShirtMap =
		ShirtList.ToDictionary(s => s.ShirtId, StringComparer.OrdinalIgnoreCase);

	private static readonly Dictionary<string, PantsCatalogEntry> PantsMap =
		PantsList.ToDictionary(p => p.PantsId, StringComparer.OrdinalIgnoreCase);

	// 场景/主题专属上衣池
	private static readonly string[] RainShirtIds = { "(S)1260", "(S)1164", "(S)1157", "(S)1161", "(S)1221", "(S)1271" };
	private static readonly string[] WinterShirtIds = { "(S)1160", "(S)1161", "(S)1162", "(S)1178", "(S)1221", "(S)1218", "(S)1251", "(S)1253" };
	private static readonly string[] SpringShirtIds = { "(S)1002", "(S)1027", "(S)1028", "(S)1173", "(S)1191", "(S)1258", "(S)1272", "(S)1140", "(S)1198" };
	private static readonly string[] SummerShirtIds = { "(S)1019", "(S)1039", "(S)1128", "(S)1139", "(S)1143", "(S)1193", "(S)1204", "(S)1214", "(S)1296" };
	private static readonly string[] FallShirtIds = { "(S)1018", "(S)1154", "(S)1218", "(S)1237", "(S)1251", "(S)1253", "(S)1255", "(S)1271" };
	private static readonly string[] DesertShirtIds = { "(S)1131", "(S)1199", "(S)1212", "(S)1283", "(S)1039", "(S)1143", "(S)1204", "(S)1296" };
	private static readonly string[] MasqueradeShirtIds =
	{
		"(S)1010", "(S)1016", "(S)1035", "(S)1123", "(S)1171", "(S)1183",
		"(S)1184", "(S)1185", "(S)1200", "(S)1222", "(S)1243", "(S)1277", "(S)1289"
	};
	private static readonly string[] ForestShirtIds = { "(S)1034", "(S)1127", "(S)1187", "(S)1197", "(S)1215", "(S)1255" };
	private static readonly string[] MineShirtIds = { "(S)1138", "(S)1155", "(S)1163", "(S)1211", "(S)1231", "(S)1241" };
	private static readonly string[] CasualShirtIds = { "(S)1000", "(S)1137", "(S)1140", "(S)1198", "(S)1271", "(S)1128", "(S)1154", "(S)1218" };
	private static readonly string[] HappyShirtIds =
	{
		"(S)1002", "(S)1027", "(S)1028", "(S)1039", "(S)1128", "(S)1139", "(S)1143",
		"(S)1173", "(S)1191", "(S)1200", "(S)1258", "(S)1272", "(S)1296", "(S)1137", "(S)1140"
	};
	private static readonly string[] CozyShirtIds =
	{
		"(S)1154", "(S)1160", "(S)1161", "(S)1162", "(S)1178", "(S)1218",
		"(S)1251", "(S)1253", "(S)1255", "(S)1018", "(S)1140"
	};

	// 五大换装舞会主题专属服装池
	private static readonly string[] GalaThemeShirts =
	{
		"(S)1010", "(S)1016", "(S)1035", "(S)1123", "(S)1171", "(S)1183",
		"(S)1184", "(S)1185", "(S)1200", "(S)1222", "(S)1243", "(S)1277", "(S)1289"
	};
	private static readonly string[] SeaBreezeThemeShirts =
	{
		"(S)1019", "(S)1039", "(S)1128", "(S)1139", "(S)1143", "(S)1193", "(S)1204", "(S)1214", "(S)1296"
	};
	private static readonly string[] AutumnHarvestThemeShirts =
	{
		"(S)1018", "(S)1154", "(S)1218", "(S)1237", "(S)1251", "(S)1253", "(S)1255", "(S)1178", "(S)1191"
	};
	private static readonly string[] ForestFairyThemeShirts =
	{
		"(S)1034", "(S)1127", "(S)1187", "(S)1197", "(S)1215", "(S)1255", "(S)1002", "(S)1173", "(S)1272", "(S)1191"
	};
	private static readonly string[] MineChicThemeShirts =
	{
		"(S)1138", "(S)1155", "(S)1163", "(S)1211", "(S)1231", "(S)1241", "(S)1131", "(S)1271", "(S)1283"
	};

	// 协调染色色板（按风格/主题分组）
	private static readonly Dictionary<string, string[]> ShirtDyePalettes = new(StringComparer.OrdinalIgnoreCase)
	{
		["rain"]           = new[] { "#3B7A9E", "#2F6B7A", "#C89B3C", "#4E6E8E", "#5A8A78", "#6B7C93" },
		["winter"]         = new[] { "#8A2B3B", "#2E4A7A", "#2F644A", "#B84A39", "#5C3E6E", "#4A6482" },
		["spring"]         = new[] { "#E587A0", "#68B88E", "#75A8E0", "#F0B65E", "#A682D8", "#5EC2B7" },
		["summer"]         = new[] { "#2B8AC6", "#24A6A6", "#E86F51", "#F2C14E", "#54B8D4", "#E88496" },
		["fall"]           = new[] { "#B8522A", "#C97A2B", "#8C3B2B", "#5F6F3A", "#9E5A34", "#7C2E3A" },
		["desert"]         = new[] { "#D97A36", "#C85A42", "#2D9B9E", "#D9A84E", "#B86B43", "#4A8FB5" },
		["masquerade"]     = new[] { "#7A1E3A", "#2B3568", "#5B2C6F", "#1F4E5F", "#A67C2E", "#8B2F52" },
		["starlight_gala"] = new[] { "#7A1E3A", "#2B3568", "#5B2C6F", "#1F4E5F", "#A67C2E", "#8B2F52" },
		["sea_breeze"]     = new[] { "#2B8AC6", "#24A6A6", "#E86F51", "#F2C14E", "#54B8D4", "#3C78C4" },
		["autumn_harvest"] = new[] { "#B8522A", "#C97A2B", "#8C3B2B", "#5F6F3A", "#9E5A34", "#7C2E3A" },
		["forest_fairy"]   = new[] { "#2E8B57", "#4A9E6B", "#8E63B5", "#D4729A", "#3B8E8E", "#6B9E48" },
		["mine_chic"]      = new[] { "#384252", "#5C3D2E", "#2E4466", "#8C4A2B", "#4A5240", "#7A2E38" },
		["forest"]         = new[] { "#2E8B57", "#4A9E6B", "#6B9E48", "#3B8E8E", "#8E63B5" },
		["mine"]           = new[] { "#384252", "#5C3D2E", "#2E4466", "#8C4A2B", "#4A5240" },
		["casual"]         = new[] { "#3B6EA5", "#4A8C6F", "#C86B58", "#7A5FA8", "#C89844", "#4D7C8A" }
	};

	private static readonly Dictionary<string, string[]> PantsDyePalettes = new(StringComparer.OrdinalIgnoreCase)
	{
		["rain"]           = new[] { "#2D4259", "#3B4B5E", "#4A433C", "#2F4F4F", "#383D47" },
		["winter"]         = new[] { "#2B3852", "#4E2A36", "#3D3532", "#2C473B", "#343A4A" },
		["spring"]         = new[] { "#4C6FA5", "#6B8E78", "#9E6B8A", "#C8A97E", "#587B9C", "#8A6F9E" },
		["summer"]         = new[] { "#2D5D8A", "#D6C7A9", "#3A7CA5", "#4A8E8E", "#C86D58", "#5E8C6A" },
		["fall"]           = new[] { "#4E3828", "#5A4634", "#3F4B30", "#6B3A2A", "#3C3430", "#5C4E3C" },
		["desert"]         = new[] { "#9C7852", "#6E4B3A", "#3D6E78", "#B58E5E", "#52463A" },
		["masquerade"]     = new[] { "#1F2433", "#2D2238", "#3B1E2E", "#24344D", "#36333D", "#4A2540" },
		["starlight_gala"] = new[] { "#1F2433", "#2D2238", "#3B1E2E", "#24344D", "#36333D", "#4A2540" },
		["sea_breeze"]     = new[] { "#2D5D8A", "#D6C7A9", "#3A7CA5", "#4A8E8E", "#E2D9C5", "#C86D58" },
		["autumn_harvest"] = new[] { "#4E3828", "#5A4634", "#3F4B30", "#6B3A2A", "#3C3430", "#5C4E3C" },
		["forest_fairy"]   = new[] { "#2A583D", "#3F6B4E", "#543E6E", "#3A5644", "#4B6858", "#6E4A7A" },
		["mine_chic"]      = new[] { "#2D333D", "#3A4659", "#4A3B30", "#333C38", "#3E3538", "#2B303A" },
		["forest"]         = new[] { "#2A583D", "#3F6B4E", "#543E6E", "#4B6858", "#3A5644" },
		["mine"]           = new[] { "#2D333D", "#3A4659", "#4A3B30", "#333C38", "#2B303A" },
		["casual"]         = new[] { "#364D73", "#4A433C", "#3A5446", "#3E4352", "#5E493B", "#4C5E73" }
	};

	public static IReadOnlyList<NpcVanillaIdentity> AllIdentities => IdentityList;

	public static IReadOnlyList<ShirtCatalogEntry> AllShirts => ShirtList;

	public static IReadOnlyList<PantsCatalogEntry> AllPants => PantsList;

	public static bool SupportsFullBodyOutfit(string? npcName) =>
		!string.IsNullOrWhiteSpace(npcName) && IdentityMap.ContainsKey(npcName.Trim());

	public static bool TryGetIdentity(string? npcName, out NpcVanillaIdentity identity)
	{
		if (!string.IsNullOrWhiteSpace(npcName) && IdentityMap.TryGetValue(npcName.Trim(), out NpcVanillaIdentity? found))
		{
			identity = found;
			return true;
		}
		identity = default!;
		return false;
	}

	public static bool IsKnownVanillaShirtId(string? shirtId) =>
		!string.IsNullOrWhiteSpace(shirtId) && ShirtMap.ContainsKey(shirtId.Trim());

	public static bool IsKnownVanillaPantsId(string? pantsId) =>
		!string.IsNullOrWhiteSpace(pantsId) && PantsMap.ContainsKey(pantsId.Trim());

	public static string GetDefaultShirtName(string? shirtId)
	{
		if (string.IsNullOrWhiteSpace(shirtId))
		{
			return "";
		}
		string trimmed = shirtId.Trim();
		return ShirtMap.TryGetValue(trimmed, out ShirtCatalogEntry? entry) ? entry.DefaultName : trimmed;
	}

	public static string GetDefaultPantsName(string? pantsId)
	{
		if (string.IsNullOrWhiteSpace(pantsId))
		{
			return "";
		}
		string trimmed = pantsId.Trim();
		return PantsMap.TryGetValue(trimmed, out PantsCatalogEntry? entry) ? entry.DefaultName : trimmed;
	}

	/// <summary>
	/// 为指定村民确定性生成一套与天气、季节、节日、风格和性别偏好协调的日常全身穿搭，
	/// 并保留传入的帽饰信息（<paramref name="existingHatId"/> / <paramref name="existingHatName"/>）。
	/// </summary>
	public static NpcPickedFullOutfit PickDailyOutfit(
		string npcName,
		string styleTag,
		string season,
		bool isRaining,
		bool isMasqueradeEve,
		bool isDesertFestival,
		string? existingHatId,
		string? existingHatName,
		int seed)
	{
		string normNpc = (npcName ?? "").Trim();
		string normStyle = (styleTag ?? "").Trim().ToLowerInvariant();
		string normSeason = NormalizeSeason(season);

		bool knownNpc = TryGetIdentity(normNpc, out NpcVanillaIdentity identity);
		bool isFemale = knownNpc && identity.IsFemale;
		bool unisexOnly = !knownNpc;

		string effectiveStyle = ResolveEffectiveDailyStyle(normStyle, normSeason, isRaining, isMasqueradeEve, isDesertFestival);
		uint state = MixSeed(seed, normNpc, effectiveStyle, normSeason);

		string[] shirtPoolIds = ResolveDailyShirtPool(effectiveStyle, normSeason);
		ShirtCatalogEntry shirt = PickShirtFromIds(shirtPoolIds, isFemale, unisexOnly, ref state);

		bool isColdWinter = string.Equals(normSeason, "winter", StringComparison.Ordinal) && !isDesertFestival;
		string[] pantsPoolIds = ResolveDailyPantsPool(effectiveStyle, isFemale, isColdWinter);
		PantsCatalogEntry pants = PickPantsFromIds(pantsPoolIds, isFemale, unisexOnly, ref state);

		string paletteKey = ResolvePaletteKey(effectiveStyle, normSeason);
		string shirtColor = shirt.CanBeDyed ? PickFromPalette(ShirtDyePalettes, paletteKey, ref state) : "";
		string pantsColor = pants.CanBeDyed ? PickFromPalette(PantsDyePalettes, paletteKey, ref state) : "";

		string hatId = (existingHatId ?? "").Trim();
		string hatName = !string.IsNullOrWhiteSpace(existingHatName)
			? existingHatName.Trim()
			: (hatId.Length > 0 ? NpcWardrobeRules.GetDefaultHatName(hatId) : "");

		string resultStyle = normStyle.Length > 0 ? normStyle : effectiveStyle;

		return new NpcPickedFullOutfit(
			ShirtId: shirt.ShirtId,
			ShirtName: shirt.DefaultName,
			ShirtColorHex: shirtColor,
			PantsId: pants.PantsId,
			PantsName: pants.DefaultName,
			PantsColorHex: pantsColor,
			HatId: hatId,
			HatName: hatName,
			StyleTag: resultStyle);
	}

	/// <summary>
	/// 为星落餐吧换装舞会五大主题确定性生成全身礼服/主题穿搭（含主题协调染色与配套帽饰）。
	/// </summary>
	public static NpcPickedFullOutfit PickMasqueradeOutfit(
		string npcName,
		string themeId,
		string? fallbackHatId,
		int seed)
	{
		string normNpc = (npcName ?? "").Trim();
		MasqueradeThemeSpec theme = MasqueradeRules.FindTheme(themeId) ?? MasqueradeRules.DefaultTheme;

		bool knownNpc = TryGetIdentity(normNpc, out NpcVanillaIdentity identity);
		bool isFemale = knownNpc && identity.IsFemale;
		bool unisexOnly = !knownNpc;

		uint state = MixSeed(seed, normNpc, theme.Id, "masquerade");

		string[] shirtPoolIds = theme.Id switch
		{
			"sea_breeze"     => SeaBreezeThemeShirts,
			"autumn_harvest" => AutumnHarvestThemeShirts,
			"forest_fairy"   => ForestFairyThemeShirts,
			"mine_chic"      => MineChicThemeShirts,
			_                => GalaThemeShirts
		};
		ShirtCatalogEntry shirt = PickShirtFromIds(shirtPoolIds, isFemale, unisexOnly, ref state);

		string[] pantsPoolIds = ResolveMasqueradePantsPool(theme.Id, isFemale);
		PantsCatalogEntry pants = PickPantsFromIds(pantsPoolIds, isFemale, unisexOnly, ref state);

		string shirtColor = shirt.CanBeDyed ? PickFromPalette(ShirtDyePalettes, theme.Id, ref state) : "";
		string pantsColor = pants.CanBeDyed ? PickFromPalette(PantsDyePalettes, theme.Id, ref state) : "";

		string hatId = (fallbackHatId ?? "").Trim();
		if (hatId.Length == 0 && theme.SuggestedHatIds.Length > 0)
		{
			hatId = PickMasqueradeHat(theme.SuggestedHatIds, isFemale, ref state);
		}
		string hatName = hatId.Length > 0 ? NpcWardrobeRules.GetDefaultHatName(hatId) : "";

		return new NpcPickedFullOutfit(
			ShirtId: shirt.ShirtId,
			ShirtName: shirt.DefaultName,
			ShirtColorHex: shirtColor,
			PantsId: pants.PantsId,
			PantsName: pants.DefaultName,
			PantsColorHex: pantsColor,
			HatId: hatId,
			HatName: hatName,
			StyleTag: theme.Id);
	}

	/// <summary>生成玩家可读的整套穿搭本地化摘要。</summary>
	public static string FormatOutfitSummary(string? shirtName, string? pantsName, string? hatName)
	{
		string shirt = (shirtName ?? "").Trim();
		string pants = (pantsName ?? "").Trim();
		string hat = (hatName ?? "").Trim();

		if (shirt.Length > 0 && pants.Length > 0 && hat.Length > 0)
		{
			return Tr.Get(
				"fashion.outfit.summary.full",
				"「{{shirt}}」配「{{pants}}」与「{{hat}}」",
				("shirt", shirt),
				("pants", pants),
				("hat", hat));
		}
		if (shirt.Length > 0 && pants.Length > 0)
		{
			return Tr.Get(
				"fashion.outfit.summary.clothes",
				"「{{shirt}}」配「{{pants}}」",
				("shirt", shirt),
				("pants", pants));
		}
		if (hat.Length > 0)
		{
			return Tr.Get(
				"fashion.outfit.summary.hatOnly",
				"「{{hat}}」",
				("hat", hat));
		}
		return "";
	}

	// ---------------- 内部选衣与确定性伪随机 ----------------

	private static string NormalizeSeason(string? season) => (season ?? "").Trim().ToLowerInvariant() switch
	{
		"summer" => "summer",
		"fall"   => "fall",
		"winter" => "winter",
		_        => "spring"
	};

	private static string ResolveEffectiveDailyStyle(
		string normStyle,
		string normSeason,
		bool isRaining,
		bool isMasqueradeEve,
		bool isDesertFestival)
	{
		switch (normStyle)
		{
			case "rain":
			case "winter":
			case "spring":
			case "summer":
			case "fall":
			case "desert":
			case "masquerade":
			case "forest":
			case "mine":
			case "mood_happy":
			case "cheerful":
			case "mood_cozy":
			case "cozy":
				return normStyle;
			default:
				if (isRaining)
				{
					return "rain";
				}
				if (isMasqueradeEve)
				{
					return "masquerade";
				}
				if (isDesertFestival)
				{
					return "desert";
				}
				return normStyle is "casual" or "personality" or "borrowed" ? normSeason : "casual";
		}
	}

	private static string[] ResolveDailyShirtPool(string effectiveStyle, string normSeason) => effectiveStyle switch
	{
		"rain"                       => RainShirtIds,
		"winter"                     => WinterShirtIds,
		"spring"                     => SpringShirtIds,
		"summer"                     => SummerShirtIds,
		"fall"                       => FallShirtIds,
		"desert"                     => DesertShirtIds,
		"masquerade"                 => MasqueradeShirtIds,
		"forest"                     => ForestShirtIds,
		"mine"                       => MineShirtIds,
		"mood_happy" or "cheerful"   => string.Equals(normSeason, "winter", StringComparison.Ordinal) ? WinterShirtIds : HappyShirtIds,
		"mood_cozy" or "cozy"        => CozyShirtIds,
		_                            => CasualShirtIds
	};

	private static string[] ResolveDailyPantsPool(string effectiveStyle, bool isFemale, bool isColdWinter)
	{
		if (isColdWinter)
		{
			return isFemale
				? new[] { "(P)2", "(P)11", "(P)12", "(P)9", "(P)0" }
				: new[] { "(P)0", "(P)12", "(P)9", "(P)10" };
		}

		return effectiveStyle switch
		{
			"winter" => isFemale
				? new[] { "(P)2", "(P)11", "(P)12", "(P)9", "(P)0" }
				: new[] { "(P)0", "(P)12", "(P)9", "(P)10" },
			"rain" => isFemale
				? new[] { "(P)9", "(P)12", "(P)0", "(P)10" }
				: new[] { "(P)0", "(P)12", "(P)10", "(P)9" },
			"summer" => isFemale
				? new[] { "(P)3", "(P)4", "(P)7", "(P)1", "(P)13" }
				: new[] { "(P)1", "(P)13", "(P)12", "(P)0" },
			"desert" => isFemale
				? new[] { "(P)7", "(P)3", "(P)2", "(P)11", "(P)13" }
				: new[] { "(P)1", "(P)13", "(P)10", "(P)12" },
			"masquerade" => isFemale
				? new[] { "(P)2", "(P)11", "(P)4", "(P)3" }
				: new[] { "(P)12", "(P)9", "(P)0" },
			"spring" or "mood_happy" or "cheerful" => isFemale
				? new[] { "(P)3", "(P)4", "(P)11", "(P)9", "(P)12" }
				: new[] { "(P)12", "(P)0", "(P)9", "(P)13" },
			"fall" or "mood_cozy" or "cozy" => isFemale
				? new[] { "(P)2", "(P)4", "(P)11", "(P)12", "(P)9" }
				: new[] { "(P)12", "(P)0", "(P)10", "(P)9" },
			"forest" => isFemale
				? new[] { "(P)8", "(P)2", "(P)3", "(P)4", "(P)11" }
				: new[] { "(P)8", "(P)12", "(P)0" },
			"mine" => new[] { "(P)10", "(P)0", "(P)9", "(P)12" },
			_ => isFemale
				? new[] { "(P)3", "(P)4", "(P)11", "(P)9", "(P)12", "(P)0" }
				: new[] { "(P)0", "(P)12", "(P)9", "(P)10" }
		};
	}

	private static string[] ResolveMasqueradePantsPool(string themeId, bool isFemale) => themeId switch
	{
		"sea_breeze" => isFemale
			? new[] { "(P)7", "(P)3", "(P)4", "(P)1", "(P)13" }
			: new[] { "(P)1", "(P)13", "(P)12" },
		"autumn_harvest" => isFemale
			? new[] { "(P)2", "(P)4", "(P)11", "(P)12" }
			: new[] { "(P)12", "(P)0", "(P)10", "(P)9" },
		"forest_fairy" => isFemale
			? new[] { "(P)8", "(P)2", "(P)3", "(P)4", "(P)11" }
			: new[] { "(P)8", "(P)12", "(P)0" },
		"mine_chic" => new[] { "(P)10", "(P)9", "(P)0", "(P)12" },
		_ => isFemale
			? new[] { "(P)2", "(P)11", "(P)4" }
			: new[] { "(P)12", "(P)9", "(P)0" }
	};

	private static readonly HashSet<string> FeminineHatIds = new(StringComparer.OrdinalIgnoreCase)
	{
		"(H)12", "(H)13", "(H)14", "(H)21", "(H)22", "(H)26", "(H)29", "(H)30", "(H)33", "(H)77"
	};

	private static string PickMasqueradeHat(string[] suggestedHatIds, bool isFemale, ref uint state)
	{
		if (isFemale || suggestedHatIds.Length <= 1)
		{
			return suggestedHatIds[NextIndex(ref state, suggestedHatIds.Length)];
		}
		List<string> filtered = new(suggestedHatIds.Length);
		for (int i = 0; i < suggestedHatIds.Length; i++)
		{
			if (!FeminineHatIds.Contains(suggestedHatIds[i]))
			{
				filtered.Add(suggestedHatIds[i]);
			}
		}
		return filtered.Count > 0
			? filtered[NextIndex(ref state, filtered.Count)]
			: suggestedHatIds[NextIndex(ref state, suggestedHatIds.Length)];
	}

	private static string ResolvePaletteKey(string effectiveStyle, string normSeason) => effectiveStyle switch
	{
		"mood_happy" or "cheerful" => normSeason == "winter" ? "winter" : "spring",
		"mood_cozy" or "cozy"      => normSeason == "winter" ? "winter" : "fall",
		_ when ShirtDyePalettes.ContainsKey(effectiveStyle) => effectiveStyle,
		_ => ShirtDyePalettes.ContainsKey(normSeason) ? normSeason : "casual"
	};

	private static ShirtCatalogEntry PickShirtFromIds(string[] candidateIds, bool isFemale, bool unisexOnly, ref uint state)
	{
		List<ShirtCatalogEntry> compatible = new(candidateIds.Length);
		for (int i = 0; i < candidateIds.Length; i++)
		{
			if (!ShirtMap.TryGetValue(candidateIds[i], out ShirtCatalogEntry? entry))
			{
				continue;
			}
			if (!IsShirtAllowed(entry, isFemale, unisexOnly))
			{
				continue;
			}
			compatible.Add(entry);
		}

		if (compatible.Count == 0)
		{
			for (int i = 0; i < ShirtList.Length; i++)
			{
				if (IsShirtAllowed(ShirtList[i], isFemale, unisexOnly))
				{
					compatible.Add(ShirtList[i]);
				}
			}
		}

		return compatible[NextIndex(ref state, compatible.Count)];
	}

	private static PantsCatalogEntry PickPantsFromIds(string[] candidateIds, bool isFemale, bool unisexOnly, ref uint state)
	{
		List<PantsCatalogEntry> compatible = new(candidateIds.Length);
		for (int i = 0; i < candidateIds.Length; i++)
		{
			if (!PantsMap.TryGetValue(candidateIds[i], out PantsCatalogEntry? entry))
			{
				continue;
			}
			if (!IsPantsAllowed(entry, isFemale, unisexOnly))
			{
				continue;
			}
			compatible.Add(entry);
		}

		if (compatible.Count == 0)
		{
			for (int i = 0; i < PantsList.Length; i++)
			{
				if (IsPantsAllowed(PantsList[i], isFemale, unisexOnly))
				{
					compatible.Add(PantsList[i]);
				}
			}
		}

		return compatible[NextIndex(ref state, compatible.Count)];
	}

	private static bool IsShirtAllowed(ShirtCatalogEntry entry, bool isFemale, bool unisexOnly)
	{
		if (unisexOnly)
		{
			return !entry.PreferFemale && !entry.PreferMale;
		}
		return isFemale ? !entry.PreferMale : !entry.PreferFemale;
	}

	private static bool IsPantsAllowed(PantsCatalogEntry entry, bool isFemale, bool unisexOnly)
	{
		if (unisexOnly || !isFemale)
		{
			return !entry.PreferFemale;
		}
		return true;
	}

	private static string PickFromPalette(Dictionary<string, string[]> palettes, string key, ref uint state)
	{
		if (!palettes.TryGetValue(key, out string[]? colors) || colors.Length == 0)
		{
			colors = palettes["casual"];
		}
		return colors[NextIndex(ref state, colors.Length)];
	}

	private static uint MixSeed(int seed, string npcName, string tagA, string tagB)
	{
		unchecked
		{
			uint h = 2166136261u;
			h = MixUInt(h, (uint)seed);
			h = MixString(h, npcName);
			h = MixString(h, tagA);
			h = MixString(h, tagB);
			h ^= h >> 16;
			h *= 0x7feb352du;
			h ^= h >> 15;
			h *= 0x846ca68bu;
			h ^= h >> 16;
			return h == 0u ? 0x9e3779b9u : h;
		}
	}

	private static uint MixUInt(uint h, uint v)
	{
		unchecked
		{
			h ^= v;
			return h * 16777619u;
		}
	}

	private static uint MixString(uint h, string text)
	{
		unchecked
		{
			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];
				if (c >= 'A' && c <= 'Z')
				{
					c = (char)(c + 32);
				}
				h ^= (byte)(c & 0xFF);
				h *= 16777619u;
				if (c > 0xFF)
				{
					h ^= (byte)(c >> 8);
					h *= 16777619u;
				}
			}
			return h;
		}
	}

	private static int NextIndex(ref uint state, int count)
	{
		if (count <= 1)
		{
			return 0;
		}
		unchecked
		{
			uint x = state;
			x ^= x << 13;
			x ^= x >> 17;
			x ^= x << 5;
			state = x == 0u ? 0x6d2b79f5u : x;
			return (int)(state % (uint)count);
		}
	}
}
