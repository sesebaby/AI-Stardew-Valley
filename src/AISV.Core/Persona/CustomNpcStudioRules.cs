using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AISV.Core.Text;

namespace AISV.Core.Persona;

/// <summary>内置的自定义 NPC 日程模板，使用星露谷 1.6 原版可行走坐标。</summary>
public enum CustomNpcScheduleTemplate
{
	TownWalker,
	Shopkeeper,
	ForestScholar,
	SaloonMusician,
	HarborAngler
}

/// <summary>自定义 NPC 的旅居与世界定位。</summary>
public enum CustomNpcRole
{
	Resident = 0,
	WeekendVisitor = 1,
	Adventurer = 2
}

/// <summary>自定义 NPC 的初始亲友/关系绑定条目。</summary>
public sealed class CustomNpcBondLink
{
	public string NpcName { get; set; } = "";

	public string RelationType { get; set; } = "Friend";
}

/// <summary>自定义 NPC 外观与基础属性草稿。</summary>
public sealed class CustomNpcAppearance
{
	public int SkinToneIndex { get; set; }

	public int HairStyleIndex { get; set; }

	public int HairColorIndex { get; set; }

	public int OutfitIndex { get; set; }

	public int OutfitColorIndex { get; set; }

	public int AccessoryIndex { get; set; }

	public string CustomSpritePngPath { get; set; } = "";

	public string CustomPortraitPngPath { get; set; } = "";

	public string Gender { get; set; } = "Undefined";

	public string Age { get; set; } = "Adult";

	public bool UseVanillaCreator { get; set; } = true;

	public int VanillaSkin { get; set; }

	public int VanillaHair { get; set; } = 16;

	public string VanillaShirtId { get; set; } = "1000";

	public string VanillaPantsId { get; set; } = "0";

	public int VanillaAccessory { get; set; } = -1;

	public string VanillaEyeColorHex { get; set; } = CustomNpcStudioRules.DefaultVanillaEyeColorHex;

	public string VanillaHairColorHex { get; set; } = CustomNpcStudioRules.DefaultVanillaHairColorHex;

	public string VanillaPantsColorHex { get; set; } = CustomNpcStudioRules.DefaultVanillaPantsColorHex;

	public string PortraitMode { get; set; } = CustomNpcStudioRules.PortraitModeVanillaHead;

	public string PortraitTemplateNpc { get; set; } = "";
}

/// <summary>工坊中正在编辑的自定义 NPC 草稿。</summary>
public sealed class CustomNpcDraft
{
	public string NpcId { get; set; } = "";

	public string DisplayName { get; set; } = "";

	public string Occupation { get; set; } = "";

	public string HomeRegion { get; set; } = "Town";

	public CustomNpcScheduleTemplate ScheduleTemplate { get; set; } = CustomNpcScheduleTemplate.TownWalker;

	public CustomNpcAppearance Appearance { get; set; } = new();

	public List<string> Traits { get; set; } = new();

	public string Catchphrase { get; set; } = "";

	public string Personality { get; set; } = "";

	public string Lore { get; set; } = "";

	public string SpeechStyle { get; set; } = "";

	public string Likes { get; set; } = "";

	public string Dislikes { get; set; } = "";

	public bool CanRomance { get; set; }

	public List<string> Examples { get; set; } = new();

	public string CustomSpriteBaseName { get; set; } = "";

	public string CustomPortraitBaseName { get; set; } = "";

	public string UpdatedUtcIso { get; set; } = "";

	public string BirthSeason { get; set; } = "spring";

	public int BirthDay { get; set; } = 1;

	public string SpouseRoomStyle { get; set; } = "cozy";

	public string SpousePatioStyle { get; set; } = "garden";

	public List<string> LovedGiftIds { get; set; } = new();

	public List<string> DislikedGiftIds { get; set; } = new();

	public CustomNpcRole Role { get; set; } = CustomNpcRole.Resident;

	public List<CustomNpcBondLink> InitialBonds { get; set; } = new();
}

/// <summary>导出的 Content Patcher 内容包文件集合与配套角色卡/分享码。</summary>
public sealed record ContentPatcherPackOutput(
	string PackFolderName,
	string ManifestJson,
	string ContentJson,
	CharacterCard Card,
	string ShareCode,
	string SpriteRelPath,
	string PortraitRelPath,
	string BlankJsonRelPath = "assets/blank.json",
	string BlankJsonContent = "{}");

/// <summary>自定义 NPC 工坊的纯逻辑规则：ID 清洗、儿童保护锁、角色卡合成、Content Patcher 导出与 PNG 头校验。</summary>
public static class CustomNpcStudioRules
{
	public const string DefaultNpcId = "AISV_Villager";

	public const string PackFolder = "AISV_CustomNpcs_Pack";

	public const string GeneratedPackUniqueId = "AISV.CustomNpcs.Generated";

	public const int MaxNpcIdLength = 32;

	public const int MaxTraits = 3;

	public const int MaxExamples = 4;

	public const int MaxGiftIds = 12;

	public const int MaxInitialBonds = 2;

	public static readonly IReadOnlyList<string> ValidSeasons = new[] { "spring", "summer", "fall", "winter" };

	public static readonly IReadOnlyList<string> ValidSpouseRoomStyles = new[] { "cozy", "botanist", "scholar", "music", "artisan", "starry" };

	public static readonly IReadOnlyList<string> ValidSpousePatioStyles = new[] { "garden", "music", "books", "workout", "art", "tea" };

	public static readonly IReadOnlyList<string> ValidRelationTypes = new[] { "Friend", "Mentor", "Sibling", "Rival" };

	public const int VanillaSkinCount = 24;

	public const int VanillaAccessoryCount = 30;

	public const int MaxVanillaHairIndex = 9999;

	public const string DefaultVanillaShirtId = "1000";

	public const string DefaultVanillaPantsId = "0";

	public const string DefaultVanillaEyeColorHex = "#7A4434";

	public const string DefaultVanillaHairColorHex = "#C1502E";

	public const string DefaultVanillaPantsColorHex = "#2E55B8";

	public const string PortraitModeVanillaHead = "VanillaHead";

	public const string PortraitModeVillagerTemplate = "VillagerTemplate";

	private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

	public static IReadOnlyList<string> TraitPresets => new[]
	{
		Tr.Get("studio.trait.warm", "热心肠"),
		Tr.Get("studio.trait.shy", "有点慢热"),
		Tr.Get("studio.trait.curious", "好奇心强"),
		Tr.Get("studio.trait.gentle", "温柔细腻"),
		Tr.Get("studio.trait.humorous", "爱开玩笑"),
		Tr.Get("studio.trait.bookish", "喜欢安静看书"),
		Tr.Get("studio.trait.outdoorsy", "向往山野"),
		Tr.Get("studio.trait.crafty", "心灵手巧"),
		Tr.Get("studio.trait.observant", "细心观察"),
		Tr.Get("studio.trait.optimistic", "乐观开朗")
	};

	public static IReadOnlyList<string> OccupationPresets => new[]
	{
		Tr.Get("studio.job.botanist", "草药与植物学者"),
		Tr.Get("studio.job.artisan", "手工艺人"),
		Tr.Get("studio.job.baker", "面包与甜点师"),
		Tr.Get("studio.job.musician", "流浪乐手"),
		Tr.Get("studio.job.angler", "海湾钓客"),
		Tr.Get("studio.job.archivist", "民俗记录者"),
		Tr.Get("studio.job.merchant", "旅行杂货商"),
		Tr.Get("studio.job.painter", "风景画师")
	};

	public static string ScheduleTemplateTitle(CustomNpcScheduleTemplate template) => template switch
	{
		CustomNpcScheduleTemplate.TownWalker => Tr.Get("studio.schedule.townWalker", "小镇漫步者"),
		CustomNpcScheduleTemplate.Shopkeeper => Tr.Get("studio.schedule.shopkeeper", "杂货店主"),
		CustomNpcScheduleTemplate.ForestScholar => Tr.Get("studio.schedule.forestScholar", "林间学者"),
		CustomNpcScheduleTemplate.SaloonMusician => Tr.Get("studio.schedule.saloonMusician", "酒馆乐手"),
		CustomNpcScheduleTemplate.HarborAngler => Tr.Get("studio.schedule.harborAngler", "海港钓客"),
		_ => Tr.Get("studio.schedule.townWalker", "小镇漫步者")
	};

	public static string ScheduleTemplateDescription(CustomNpcScheduleTemplate template) => template switch
	{
		CustomNpcScheduleTemplate.TownWalker => Tr.Get("studio.scheduleDesc.townWalker", "白天在鹈鹕镇广场散步，傍晚去星之果实餐吧歇脚。"),
		CustomNpcScheduleTemplate.Shopkeeper => Tr.Get("studio.scheduleDesc.shopkeeper", "上午和下午待在皮埃尔杂货店附近，晚上去餐吧聊天。"),
		CustomNpcScheduleTemplate.ForestScholar => Tr.Get("studio.scheduleDesc.forestScholar", "清晨去煤矿森林观察自然，下午泡在博物馆读书。"),
		CustomNpcScheduleTemplate.SaloonMusician => Tr.Get("studio.scheduleDesc.saloonMusician", "午后在镇中心练琴，天黑后常驻星之果实餐吧。"),
		CustomNpcScheduleTemplate.HarborAngler => Tr.Get("studio.scheduleDesc.harborAngler", "清晨去沙滩码头吹海风，傍晚回餐吧喝一杯。"),
		_ => Tr.Get("studio.scheduleDesc.townWalker", "白天在鹈鹕镇广场散步，傍晚去星之果实餐吧歇脚。")
	};

	public static Dictionary<string, string> BuildScheduleEntries(CustomNpcScheduleTemplate template) => template switch
	{
		CustomNpcScheduleTemplate.Shopkeeper => new Dictionary<string, string>
		{
			["spring"] = "610 Town 43 58 2/830 SeedShop 6 20 2/1700 Town 43 58 2/1900 Saloon 14 20 0/2200 Town 30 68 2",
			["rain"] = "610 SeedShop 6 20 2/1730 Saloon 14 20 0/2130 Town 30 68 2",
			["default"] = "610 Town 43 58 2/830 SeedShop 6 20 2/1700 Town 43 58 2/1900 Saloon 14 20 0/2200 Town 30 68 2",
			["marriage_Mon"] = "830 SeedShop 6 20 2/1530 Town 43 58 2/1900 Saloon 14 20 0/2200 bed",
			["marriage_Wed"] = "900 Town 43 58 2/1330 SeedShop 6 20 2/1800 Town 30 68 2/2200 bed",
			["marriage_Fri"] = "830 SeedShop 6 20 2/1630 Saloon 14 20 0/2200 bed",
			["marriage_Sat"] = "930 Town 43 58 2/1430 Town 26 70 2/1830 Saloon 14 20 0/2200 bed",
			["marriage_Sun"] = "1000 Town 30 68 2/1500 SeedShop 6 20 2/2200 bed"
		},
		CustomNpcScheduleTemplate.ForestScholar => new Dictionary<string, string>
		{
			["spring"] = "610 Forest 90 16 2/900 Forest 70 50 2/1330 ArchaeologyHouse 12 11 0/1800 Town 28 69 2/2130 Forest 90 16 2",
			["rain"] = "610 ArchaeologyHouse 12 11 0/1500 Saloon 25 22 2/2100 Town 30 68 2",
			["default"] = "610 Forest 90 16 2/900 Forest 70 50 2/1330 ArchaeologyHouse 12 11 0/1800 Town 28 69 2/2130 Forest 90 16 2",
			["marriage_Mon"] = "830 Forest 70 50 2/1330 ArchaeologyHouse 12 11 0/1800 Town 28 69 2/2200 bed",
			["marriage_Wed"] = "900 ArchaeologyHouse 12 11 0/1530 Forest 90 16 2/2200 bed",
			["marriage_Fri"] = "830 Forest 90 16 2/1400 ArchaeologyHouse 12 11 0/1830 Saloon 25 22 2/2200 bed",
			["marriage_Sat"] = "930 Forest 70 50 2/1500 Town 28 69 2/2200 bed",
			["marriage_Sun"] = "1000 ArchaeologyHouse 12 11 0/1600 Town 30 68 2/2200 bed"
		},
		CustomNpcScheduleTemplate.SaloonMusician => new Dictionary<string, string>
		{
			["spring"] = "610 Town 25 70 2/1100 Town 35 68 2/1530 Saloon 30 21 2/1900 Saloon 18 21 2/2300 Town 30 68 2",
			["rain"] = "610 Saloon 18 21 2/1400 Saloon 30 21 2/2230 Town 30 68 2",
			["default"] = "610 Town 25 70 2/1100 Town 35 68 2/1530 Saloon 30 21 2/1900 Saloon 18 21 2/2300 Town 30 68 2",
			["marriage_Mon"] = "930 Town 25 70 2/1430 Saloon 30 21 2/1830 Saloon 18 21 2/2200 bed",
			["marriage_Wed"] = "1000 Town 35 68 2/1600 Saloon 18 21 2/2200 bed",
			["marriage_Fri"] = "900 Town 25 70 2/1500 Saloon 30 21 2/1900 Saloon 18 21 2/2200 bed",
			["marriage_Sat"] = "1000 Town 30 68 2/1530 Saloon 30 21 2/2200 bed",
			["marriage_Sun"] = "1030 Town 35 68 2/1630 Saloon 18 21 2/2200 bed"
		},
		CustomNpcScheduleTemplate.HarborAngler => new Dictionary<string, string>
		{
			["spring"] = "610 Beach 20 24 2/800 Beach 38 34 2/1500 Beach 18 28 2/1830 Saloon 14 20 0/2200 Beach 20 24 2",
			["rain"] = "610 Beach 38 34 2/1400 Saloon 14 20 0/2130 Town 30 68 2",
			["default"] = "610 Beach 20 24 2/800 Beach 38 34 2/1500 Beach 18 28 2/1830 Saloon 14 20 0/2200 Beach 20 24 2",
			["marriage_Mon"] = "830 Beach 20 24 2/1300 Beach 38 34 2/1800 Saloon 14 20 0/2200 bed",
			["marriage_Wed"] = "900 Beach 38 34 2/1530 Beach 18 28 2/2200 bed",
			["marriage_Fri"] = "830 Beach 20 24 2/1430 Beach 18 28 2/1830 Saloon 14 20 0/2200 bed",
			["marriage_Sat"] = "930 Beach 38 34 2/1600 Town 30 68 2/2200 bed",
			["marriage_Sun"] = "1000 Beach 20 24 2/1500 Beach 18 28 2/2200 bed"
		},
		_ => new Dictionary<string, string>
		{
			["spring"] = "610 Town 30 68 2/930 Town 43 58 2/1330 Town 26 70 2/1730 Saloon 18 21 2/2100 Town 30 68 2",
			["rain"] = "610 Town 30 68 2/1000 SeedShop 10 23 2/1500 Saloon 18 21 2/2100 Town 30 68 2",
			["default"] = "610 Town 30 68 2/930 Town 43 58 2/1330 Town 26 70 2/1730 Saloon 18 21 2/2100 Town 30 68 2",
			["marriage_Mon"] = "900 Town 30 68 2/1330 Town 43 58 2/1730 Saloon 18 21 2/2200 bed",
			["marriage_Wed"] = "930 Town 26 70 2/1400 SeedShop 10 23 2/1800 Town 30 68 2/2200 bed",
			["marriage_Fri"] = "900 Town 43 58 2/1430 Town 26 70 2/1800 Saloon 18 21 2/2200 bed",
			["marriage_Sat"] = "1000 Town 30 68 2/1500 Town 43 58 2/2200 bed",
			["marriage_Sun"] = "1030 Town 26 70 2/1600 Saloon 18 21 2/2200 bed"
		}
	};

	/// <summary>清洗内部 ID：规范为 "AISV_" + [A-Za-z0-9_]，总长不超过 32 字符。</summary>
	public static string SanitizeNpcId(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return DefaultNpcId;
		}
		string trimmed = raw.Trim();
		if (trimmed.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase))
		{
			trimmed = trimmed.Substring(5);
		}
		StringBuilder sb = new(MaxNpcIdLength);
		bool lastUnderscore = false;
		foreach (char ch in trimmed)
		{
			if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
			{
				sb.Append(ch);
				lastUnderscore = false;
			}
			else if (ch is '_' or '-' or ' ')
			{
				if (sb.Length > 0 && !lastUnderscore)
				{
					sb.Append('_');
					lastUnderscore = true;
				}
			}
		}
		string body = sb.ToString().Trim('_');
		if (body.Length == 0)
		{
			return trimmed.Length > 0 && HasNonAscii(trimmed)
				? "AISV_Npc_" + ComputeShortHash8(trimmed)
				: DefaultNpcId;
		}
		int maxBody = MaxNpcIdLength - 5;
		if (body.Length > maxBody)
		{
			body = body.Substring(0, maxBody).TrimEnd('_');
		}
		return body.Length == 0 ? DefaultNpcId : "AISV_" + body;
	}

	private static bool HasNonAscii(string value)
	{
		foreach (char c in value)
		{
			if (c > 0x7F)
			{
				return true;
			}
		}
		return false;
	}

	private static string ComputeShortHash8(string value)
	{
		byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
		return Convert.ToHexString(hash).Substring(0, 8);
	}

	/// <summary>归一化草稿并强制执行儿童保护锁：非 Adult 年龄一律禁用可恋爱。</summary>
	public static CustomNpcDraft NormalizeDraft(CustomNpcDraft? draft)
	{
		CustomNpcDraft src = draft ?? new CustomNpcDraft();
		CustomNpcAppearance a = src.Appearance ?? new CustomNpcAppearance();
		string normalizedAge = NormalizeAge(a.Age);
		bool isAdult = string.Equals(normalizedAge, "Adult", StringComparison.OrdinalIgnoreCase);

		CustomNpcAppearance appearance = new()
		{
			SkinToneIndex = Math.Clamp(a.SkinToneIndex, 0, 5),
			HairStyleIndex = Math.Clamp(a.HairStyleIndex, 0, 7),
			HairColorIndex = Math.Clamp(a.HairColorIndex, 0, 7),
			OutfitIndex = Math.Clamp(a.OutfitIndex, 0, 5),
			OutfitColorIndex = Math.Clamp(a.OutfitColorIndex, 0, 7),
			AccessoryIndex = Math.Clamp(a.AccessoryIndex, 0, 4),
			CustomSpritePngPath = CleanSingleLine(a.CustomSpritePngPath, 260),
			CustomPortraitPngPath = CleanSingleLine(a.CustomPortraitPngPath, 260),
			Gender = NormalizeGender(a.Gender),
			Age = normalizedAge,
			UseVanillaCreator = a.UseVanillaCreator,
			VanillaSkin = Math.Clamp(a.VanillaSkin, 0, VanillaSkinCount - 1),
			VanillaHair = Math.Clamp(a.VanillaHair, 0, MaxVanillaHairIndex),
			VanillaShirtId = NormalizeClothingId(a.VanillaShirtId, DefaultVanillaShirtId),
			VanillaPantsId = NormalizeClothingId(a.VanillaPantsId, DefaultVanillaPantsId),
			VanillaAccessory = Math.Clamp(a.VanillaAccessory, -1, VanillaAccessoryCount - 1),
			VanillaEyeColorHex = NormalizeHexColor(a.VanillaEyeColorHex, DefaultVanillaEyeColorHex),
			VanillaHairColorHex = NormalizeHexColor(a.VanillaHairColorHex, DefaultVanillaHairColorHex),
			VanillaPantsColorHex = NormalizeHexColor(a.VanillaPantsColorHex, DefaultVanillaPantsColorHex),
			PortraitMode = NormalizePortraitMode(a.PortraitMode),
			PortraitTemplateNpc = CleanSingleLine(a.PortraitTemplateNpc, 64)
		};

		List<string> traits = (src.Traits ?? new List<string>())
			.Select(t => CleanSingleLine(t, 40))
			.Where(t => t.Length > 0)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Take(MaxTraits)
			.ToList();

		List<string> examples = (src.Examples ?? new List<string>())
			.Select(e => CleanSingleLine(e, 200))
			.Where(e => e.Length > 0)
			.Take(MaxExamples)
			.ToList();

		string homeRegion = CleanSingleLine(src.HomeRegion, 32);
		if (homeRegion.Length == 0)
		{
			homeRegion = "Town";
		}

		CustomNpcScheduleTemplate schedule = Enum.IsDefined(typeof(CustomNpcScheduleTemplate), src.ScheduleTemplate)
			? src.ScheduleTemplate
			: CustomNpcScheduleTemplate.TownWalker;

		string sanitizedNpcId = SanitizeNpcId(src.NpcId);
		CustomNpcRole role = Enum.IsDefined(typeof(CustomNpcRole), src.Role)
			? src.Role
			: CustomNpcRole.Resident;
		List<string> lovedGifts = SanitizeGiftIds(src.LovedGiftIds);
		HashSet<string> lovedSet = new(lovedGifts, StringComparer.OrdinalIgnoreCase);
		List<string> dislikedGifts = SanitizeGiftIds(src.DislikedGiftIds)
			.Where(id => !lovedSet.Contains(id))
			.ToList();
		List<CustomNpcBondLink> bonds = SanitizeInitialBonds(src.InitialBonds, sanitizedNpcId);

		return new CustomNpcDraft
		{
			NpcId = sanitizedNpcId,
			DisplayName = CleanSingleLine(src.DisplayName, 40),
			Occupation = CleanSingleLine(src.Occupation, 48),
			HomeRegion = homeRegion,
			ScheduleTemplate = schedule,
			Appearance = appearance,
			Traits = traits,
			Catchphrase = CleanSingleLine(src.Catchphrase, 60),
			Personality = CleanBlock(src.Personality, 400),
			Lore = CleanBlock(src.Lore, 500),
			SpeechStyle = CleanSingleLine(src.SpeechStyle, 160),
			Likes = CleanSingleLine(src.Likes, 160),
			Dislikes = CleanSingleLine(src.Dislikes, 160),
			CanRomance = isAdult && src.CanRomance,
			Examples = examples,
			CustomSpriteBaseName = CleanSingleLine(src.CustomSpriteBaseName, 80),
			CustomPortraitBaseName = CleanSingleLine(src.CustomPortraitBaseName, 80),
			UpdatedUtcIso = CleanSingleLine(src.UpdatedUtcIso, 40),
			BirthSeason = NormalizeSeason(src.BirthSeason),
			BirthDay = Math.Clamp(src.BirthDay, 1, 28),
			SpouseRoomStyle = NormalizeSpouseRoomStyle(src.SpouseRoomStyle),
			SpousePatioStyle = NormalizeSpousePatioStyle(src.SpousePatioStyle),
			LovedGiftIds = lovedGifts,
			DislikedGiftIds = dislikedGifts,
			Role = role,
			InitialBonds = bonds
		};
	}

	/// <summary>将工坊草稿合成标准 CharacterCard，用于分享码和实时对话试聊。</summary>
	public static CharacterCard BuildCharacterCard(CustomNpcDraft draft)
	{
		CustomNpcDraft d = NormalizeDraft(draft);
		string shownName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName;

		StringBuilder personality = new();
		if (!string.IsNullOrWhiteSpace(d.Personality))
		{
			personality.Append(d.Personality);
		}
		else
		{
			personality.Append($"身份：{shownName}");
			if (!string.IsNullOrWhiteSpace(d.Occupation))
			{
				personality.Append($"，职业是{d.Occupation}");
			}
			personality.Append("。");
			if (d.Traits.Count > 0)
			{
				personality.Append("性格特点：").Append(string.Join("、", d.Traits)).Append("。");
			}
		}

		StringBuilder appearance = new();
		if (d.Appearance.UseVanillaCreator)
		{
			string ageText = d.Appearance.Age switch
			{
				"Child" => "儿童",
				"Teen" => "少年",
				_ => "成年"
			};
			string genderText = d.Appearance.Gender switch
			{
				"Female" => "女性",
				"Male" => "男性",
				_ => "中性气质"
			};
			string hairColorDesc = DescribeHexColor(d.Appearance.VanillaHairColorHex);
			string eyeColorDesc = DescribeHexColor(d.Appearance.VanillaEyeColorHex);
			string pantsColorDesc = DescribeHexColor(d.Appearance.VanillaPantsColorHex);
			appearance.Append($"{ageText}{genderText}，留着{hairColorDesc}发型（款式 #{d.Appearance.VanillaHair + 1}），{eyeColorDesc}眼眸，身着上衣 #{d.Appearance.VanillaShirtId} 与{pantsColorDesc}下装（肤色 #{d.Appearance.VanillaSkin + 1}");
			if (d.Appearance.VanillaAccessory >= 0)
			{
				appearance.Append($"，配饰 #{d.Appearance.VanillaAccessory + 1}");
			}
			appearance.Append('）');
		}
		else
		{
			appearance.Append($"年龄层：{d.Appearance.Age}，性别：{d.Appearance.Gender}");
			appearance.Append($"（肤色 #{d.Appearance.SkinToneIndex + 1}、发型 #{d.Appearance.HairStyleIndex + 1}、服饰 #{d.Appearance.OutfitIndex + 1}）");
		}
		if (!string.IsNullOrWhiteSpace(d.CustomSpriteBaseName))
		{
			appearance.Append($"，自定义立绘资源：{d.CustomSpriteBaseName}");
		}

		StringBuilder lore = new();
		if (!string.IsNullOrWhiteSpace(d.Lore))
		{
			lore.Append(d.Lore);
		}
		else if (!string.IsNullOrWhiteSpace(d.Occupation))
		{
			lore.Append($"平时在{d.HomeRegion}一带生活，主要从事{d.Occupation}。");
		}
		if (!string.IsNullOrWhiteSpace(d.Likes))
		{
			if (lore.Length > 0)
			{
				lore.Append(' ');
			}
			lore.Append($"喜欢：{d.Likes}。");
		}
		if (!string.IsNullOrWhiteSpace(d.Dislikes))
		{
			if (lore.Length > 0)
			{
				lore.Append(' ');
			}
			lore.Append($"不喜欢：{d.Dislikes}。");
		}

		List<string> tags = new();
		if (!string.IsNullOrWhiteSpace(d.Occupation))
		{
			tags.Add(d.Occupation);
		}
		tags.AddRange(d.Traits);
		string socialTags = string.Join("、", tags.Distinct(StringComparer.OrdinalIgnoreCase));

		string speech = d.SpeechStyle;
		if (!string.IsNullOrWhiteSpace(d.Catchphrase))
		{
			speech = string.IsNullOrWhiteSpace(speech)
				? $"常挂在嘴边的话：「{d.Catchphrase}」"
				: $"{speech}；常说「{d.Catchphrase}」";
		}

		return new CharacterCard
		{
			DisplayName = shownName,
			Personality = personality.ToString(),
			Appearance = appearance.ToString(),
			Lore = lore.ToString(),
			SocialTags = socialTags,
			Speech = speech,
			Examples = new List<string>(d.Examples)
		}.Normalized();
	}

	/// <summary>生成合并所有草稿的 Content Patcher 2.0.0 内容包文件。</summary>
	public static ContentPatcherPackOutput BuildContentPatcherFiles(CustomNpcDraft activeDraft, IReadOnlyList<CustomNpcDraft>? allDrafts = null) =>
		BuildContentPatcherFiles(activeDraft, allDrafts, noDanceNpcIds: null);

	/// <summary>生成合并所有草稿的 Content Patcher 2.0.0 内容包文件（可指定自定义散图高度不足 384 的禁舞名单）。</summary>
	public static ContentPatcherPackOutput BuildContentPatcherFiles(
		CustomNpcDraft activeDraft,
		IReadOnlyList<CustomNpcDraft>? allDrafts,
		IReadOnlySet<string>? noDanceNpcIds)
	{
		CustomNpcDraft active = NormalizeDraft(activeDraft);
		List<CustomNpcDraft> merged = MergeDrafts(active, allDrafts);
		return CustomNpcWorldPackBuilder.BuildPack(merged, active, noDanceNpcIds);
	}

	/// <summary>按完整草稿集合生成 Content Patcher 2.0.0 内容包（删除最后一位角色时输出合法空 Changes: []）。</summary>
	public static ContentPatcherPackOutput BuildContentPatcherFiles(
		IReadOnlyList<CustomNpcDraft> allDrafts,
		IReadOnlySet<string>? noDanceNpcIds = null)
	{
		List<CustomNpcDraft> merged = NormalizeAndDedupeDrafts(allDrafts);
		CustomNpcDraft? active = merged.Count > 0 ? merged[^1] : null;
		return CustomNpcWorldPackBuilder.BuildPack(merged, active, noDanceNpcIds);
	}

	/// <summary>校验 PNG 8 字节魔数头。</summary>
	public static bool ValidatePngHeader(byte[]? bytes)
	{
		if (bytes == null || bytes.Length < PngSignature.Length)
		{
			return false;
		}
		for (int i = 0; i < PngSignature.Length; i++)
		{
			if (bytes[i] != PngSignature[i])
			{
				return false;
			}
		}
		return true;
	}

	private static List<CustomNpcDraft> MergeDrafts(CustomNpcDraft active, IReadOnlyList<CustomNpcDraft>? allDrafts)
	{
		List<CustomNpcDraft> merged = NormalizeAndDedupeDrafts(allDrafts);
		int existingIdx = merged.FindIndex(d => string.Equals(d.NpcId, active.NpcId, StringComparison.OrdinalIgnoreCase));
		if (existingIdx >= 0)
		{
			merged[existingIdx] = active;
		}
		else
		{
			merged.Add(active);
		}
		return merged;
	}

	private static List<CustomNpcDraft> NormalizeAndDedupeDrafts(IReadOnlyList<CustomNpcDraft>? allDrafts)
	{
		List<CustomNpcDraft> merged = new();
		Dictionary<string, int> indexById = new(StringComparer.OrdinalIgnoreCase);

		if (allDrafts != null)
		{
			foreach (CustomNpcDraft raw in allDrafts)
			{
				if (raw == null)
				{
					continue;
				}
				CustomNpcDraft norm = NormalizeDraft(raw);
				if (indexById.TryGetValue(norm.NpcId, out int idx))
				{
					merged[idx] = norm;
				}
				else
				{
					indexById[norm.NpcId] = merged.Count;
					merged.Add(norm);
				}
			}
		}
		return merged;
	}

	public static (string Location, int X, int Y) DefaultHomeSpot(CustomNpcScheduleTemplate template) => template switch
	{
		CustomNpcScheduleTemplate.Shopkeeper => ("Town", 43, 58),
		CustomNpcScheduleTemplate.ForestScholar => ("Forest", 90, 16),
		CustomNpcScheduleTemplate.SaloonMusician => ("Town", 25, 70),
		CustomNpcScheduleTemplate.HarborAngler => ("Beach", 20, 24),
		_ => ("Town", 30, 68)
	};

	public static string NormalizeSeason(string? raw)
	{
		string s = (raw ?? "").Trim().ToLowerInvariant();
		return s is "spring" or "summer" or "fall" or "winter" ? s : "spring";
	}

	public static string NormalizeSpouseRoomStyle(string? raw)
	{
		string s = (raw ?? "").Trim().ToLowerInvariant();
		return s is "cozy" or "botanist" or "scholar" or "music" or "artisan" or "starry" ? s : "cozy";
	}

	public static string NormalizeSpousePatioStyle(string? raw)
	{
		string s = (raw ?? "").Trim().ToLowerInvariant();
		return s is "garden" or "music" or "books" or "workout" or "art" or "tea" ? s : "garden";
	}

	public static string NormalizeRelationType(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
	{
		"mentor" => "Mentor",
		"sibling" => "Sibling",
		"rival" => "Rival",
		_ => "Friend"
	};

	/// <summary>清洗单个星露谷 1.6 无前缀 ItemId（剥离 (O) 前缀，仅允许 [A-Za-z0-9_-]，严禁 `/` 或空白）。</summary>
	public static string SanitizeGiftItemId(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string s = raw.Trim();
		if (s.StartsWith("(O)", StringComparison.OrdinalIgnoreCase))
		{
			s = s.Substring(3).Trim();
		}
		if (s.Length == 0 || s.Length > 64)
		{
			return "";
		}
		foreach (char c in s)
		{
			bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
			if (!ok)
			{
				return "";
			}
		}
		return s;
	}

	private static List<string> SanitizeGiftIds(IEnumerable<string>? rawIds)
	{
		List<string> result = new();
		if (rawIds == null)
		{
			return result;
		}
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		foreach (string? raw in rawIds)
		{
			string clean = SanitizeGiftItemId(raw);
			if (clean.Length > 0 && seen.Add(clean))
			{
				result.Add(clean);
				if (result.Count >= MaxGiftIds)
				{
					break;
				}
			}
		}
		return result;
	}

	private static List<CustomNpcBondLink> SanitizeInitialBonds(IEnumerable<CustomNpcBondLink>? rawBonds, string selfNpcId)
	{
		List<CustomNpcBondLink> result = new();
		if (rawBonds == null)
		{
			return result;
		}
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		foreach (CustomNpcBondLink? bond in rawBonds)
		{
			if (bond == null)
			{
				continue;
			}
			string npcName = CleanSingleLine(bond.NpcName, 40);
			if (npcName.Length == 0
				|| npcName.Contains('/')
				|| npcName.Contains('\\')
				|| string.Equals(npcName, selfNpcId, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (seen.Add(npcName))
			{
				result.Add(new CustomNpcBondLink
				{
					NpcName = npcName,
					RelationType = NormalizeRelationType(bond.RelationType)
				});
				if (result.Count >= MaxInitialBonds)
				{
					break;
				}
			}
		}
		return result;
	}

	private static string NormalizeGender(string? raw)
	{
		if (string.Equals(raw?.Trim(), "Male", StringComparison.OrdinalIgnoreCase))
		{
			return "Male";
		}
		if (string.Equals(raw?.Trim(), "Female", StringComparison.OrdinalIgnoreCase))
		{
			return "Female";
		}
		return "Undefined";
	}

	private static string NormalizeAge(string? raw)
	{
		if (string.Equals(raw?.Trim(), "Teen", StringComparison.OrdinalIgnoreCase))
		{
			return "Teen";
		}
		if (string.Equals(raw?.Trim(), "Child", StringComparison.OrdinalIgnoreCase))
		{
			return "Child";
		}
		return "Adult";
	}

	private static string CleanSingleLine(string? raw, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
		return cleaned.Length > maxLen ? cleaned.Substring(0, maxLen).TrimEnd() : cleaned;
	}

	/// <summary>创建默认的米拉起手草稿（预配协调的原版女性外形）。</summary>
	public static CustomNpcDraft CreateStarterDraft() => new()
	{
		NpcId = "AISV_Mira",
		DisplayName = Tr.Get("studio.defaultName", "米拉"),
		Occupation = Tr.Get("studio.job.botanist", "草药与植物学者"),
		HomeRegion = "Town",
		ScheduleTemplate = CustomNpcScheduleTemplate.TownWalker,
		Appearance = new CustomNpcAppearance
		{
			Gender = "Female",
			Age = "Adult",
			UseVanillaCreator = true,
			VanillaSkin = 0,
			VanillaHair = 16,
			VanillaShirtId = DefaultVanillaShirtId,
			VanillaPantsId = DefaultVanillaPantsId,
			VanillaAccessory = -1,
			VanillaEyeColorHex = "#4E7A48",
			VanillaHairColorHex = "#B85A34",
			VanillaPantsColorHex = "#3E6B48",
			PortraitMode = PortraitModeVanillaHead,
			PortraitTemplateNpc = "",
			SkinToneIndex = 0,
			HairStyleIndex = 1,
			HairColorIndex = 0,
			OutfitIndex = 2,
			OutfitColorIndex = 0,
			AccessoryIndex = 2
		},
		Traits = new List<string>
		{
			Tr.Get("studio.trait.warm", "热心肠"),
			Tr.Get("studio.trait.curious", "好奇心强")
		},
		Catchphrase = Tr.Get("studio.defaultCatch", "风里都有山谷草木的香气呢。"),
		CanRomance = true,
		BirthSeason = "spring",
		BirthDay = 14,
		SpouseRoomStyle = "botanist",
		SpousePatioStyle = "garden",
		LovedGiftIds = new List<string>(),
		DislikedGiftIds = new List<string> { "167", "330" },
		Role = CustomNpcRole.Resident
	};

	/// <summary>校验并规范化 #RRGGBB 十六进制颜色，非法时回退到默认值。</summary>
	public static string NormalizeHexColor(string? raw, string fallback)
	{
		if (TryParseHexColor(raw, out byte r, out byte g, out byte b))
		{
			return FormatHexColor(r, g, b);
		}
		if (TryParseHexColor(fallback, out byte fr, out byte fg, out byte fb))
		{
			return FormatHexColor(fr, fg, fb);
		}
		return "#FFFFFF";
	}

	/// <summary>解析 #RRGGBB 或 RRGGBB 十六进制颜色。</summary>
	public static bool TryParseHexColor(string? raw, out byte r, out byte g, out byte b)
	{
		r = g = b = 0;
		if (string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		string s = raw.Trim();
		if (s.StartsWith('#'))
		{
			s = s.Substring(1);
		}
		if (s.Length != 6)
		{
			return false;
		}
		int hiR = HexVal(s[0]), loR = HexVal(s[1]);
		int hiG = HexVal(s[2]), loG = HexVal(s[3]);
		int hiB = HexVal(s[4]), loB = HexVal(s[5]);
		if (hiR < 0 || loR < 0 || hiG < 0 || loG < 0 || hiB < 0 || loB < 0)
		{
			return false;
		}
		r = (byte)((hiR << 4) | loR);
		g = (byte)((hiG << 4) | loG);
		b = (byte)((hiB << 4) | loB);
		return true;
	}

	/// <summary>格式化 RGB 字节为大写 #RRGGBB 字符串。</summary>
	public static string FormatHexColor(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

	/// <summary>规范化立绘模式（VanillaHead / VillagerTemplate）。</summary>
	public static string NormalizePortraitMode(string? raw)
	{
		if (string.Equals(raw?.Trim(), PortraitModeVillagerTemplate, StringComparison.OrdinalIgnoreCase))
		{
			return PortraitModeVillagerTemplate;
		}
		return PortraitModeVanillaHead;
	}

	private static int HexVal(char ch) => ch switch
	{
		>= '0' and <= '9' => ch - '0',
		>= 'a' and <= 'f' => ch - 'a' + 10,
		>= 'A' and <= 'F' => ch - 'A' + 10,
		_ => -1
	};

	private static string NormalizeClothingId(string? raw, string fallback)
	{
		string clean = CleanSingleLine(raw, 64);
		return clean.Length > 0 ? clean : fallback;
	}

	private static string DescribeHexColor(string hex)
	{
		if (!TryParseHexColor(hex, out byte r, out byte g, out byte b))
		{
			return "自然色";
		}
		float rf = r / 255f, gf = g / 255f, bf = b / 255f;
		float max = Math.Max(rf, Math.Max(gf, bf));
		float min = Math.Min(rf, Math.Min(gf, bf));
		float delta = max - min;
		float sat = max > 0.001f ? delta / max : 0f;
		if (max < 0.22f)
		{
			return "乌黑色";
		}
		if (sat < 0.16f)
		{
			return max > 0.80f ? "银白色" : max > 0.45f ? "浅灰色" : "深炭灰";
		}
		float hue;
		if (delta < 0.001f) hue = 0f;
		else if (max == rf) hue = 60f * (((gf - bf) / delta) % 6f);
		else if (max == gf) hue = 60f * ((bf - rf) / delta + 2f);
		else hue = 60f * ((rf - gf) / delta + 4f);
		if (hue < 0f) hue += 360f;

		if (hue < 18f || hue >= 342f) return max < 0.55f ? "酒红色" : sat < 0.45f ? "柔粉色" : "绯红色";
		if (hue < 42f) return max < 0.58f ? "栗棕色" : "暖棕橙";
		if (hue < 68f) return max > 0.72f ? "金黄色" : "琥珀棕";
		if (hue < 162f) return max < 0.52f ? "墨绿色" : "翠绿色";
		if (hue < 205f) return "青碧色";
		if (hue < 252f) return max < 0.52f ? "深海蓝" : "晴空蓝";
		if (hue < 296f) return "紫罗兰";
		return max > 0.72f ? "樱花粉" : "玫红色";
	}

	private static string CleanBlock(string? raw, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
		return cleaned.Length > maxLen ? cleaned.Substring(0, maxLen).TrimEnd() : cleaned;
	}
}
