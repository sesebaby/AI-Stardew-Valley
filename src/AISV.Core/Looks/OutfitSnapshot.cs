using System;
using System.Text;

namespace AISV.Core.Looks;

/// <summary>沙漠节艾米丽/珊迪换装主题。</summary>
public enum DesertMakeoverTheme
{
	VanillaRandom = 0,
	DateGlamour = 1,
	MineIntimidation = 2,
	EmilyMindRead = 3
}

/// <summary>玩家当前穿搭相对季节、场合或造型的反差类别。</summary>
public enum OutfitContrastKind
{
	None = 0,
	WinterTooLight = 1,
	ResortHeavyArmor = 2,
	QuirkyCombo = 3,
	MatchedResort = 4,
	DesertMakeoverFresh = 5
}

/// <summary>玩家四槽穿搭与特殊状态快照（纯 Core，零游戏依赖）。</summary>
public sealed class OutfitSnapshot
{
	public string HatId { get; set; } = "";

	public string HatName { get; set; } = "";

	public string ShirtId { get; set; } = "";

	public string ShirtName { get; set; } = "";

	public string ShirtColorTag { get; set; } = "";

	public string PantsId { get; set; } = "";

	public string PantsName { get; set; } = "";

	public string PantsColorTag { get; set; } = "";

	public string BootsId { get; set; } = "";

	public string BootsName { get; set; } = "";

	public bool IsSwimwear { get; set; }

	public bool FromDesertMakeover { get; set; }

	public string MakeoverTheme { get; set; } = "";

	public int MakeoverDay { get; set; }

	/// <summary>无 LINQ、零堆分配的确定性 FNV-1a 穿搭签名哈希。</summary>
	public int ComputeSignatureHash() => ComputeHash(
		HatId,
		ShirtId,
		ShirtColorTag,
		PantsId,
		PantsColorTag,
		BootsId,
		IsSwimwear,
		FromDesertMakeover,
		MakeoverTheme,
		MakeoverDay);

	/// <summary>零分配静态签名哈希，供高频传感器（如 WatchSensors 每 30 tick）直接调用。</summary>
	public static int ComputeHash(
		string? hatId,
		string? shirtId,
		string? shirtColorTag,
		string? pantsId,
		string? pantsColorTag,
		string? bootsId,
		bool isSwimwear,
		bool fromDesertMakeover = false,
		string? makeoverTheme = null,
		int makeoverDay = 0)
	{
		unchecked
		{
			uint hash = 2166136261u;
			hash = MixString(hash, hatId);
			hash = MixString(hash, shirtId);
			hash = MixString(hash, shirtColorTag);
			hash = MixString(hash, pantsId);
			hash = MixString(hash, pantsColorTag);
			hash = MixString(hash, bootsId);
			hash = MixByte(hash, isSwimwear ? (byte)1 : (byte)0);
			hash = MixByte(hash, fromDesertMakeover ? (byte)1 : (byte)0);
			hash = MixString(hash, makeoverTheme);
			hash = MixInt(hash, makeoverDay);
			return (int)hash;
		}
	}

	/// <summary>按 RGB 数值归类为简短中文色系标签（零分配）。</summary>
	public static string ClassifyColorTag(byte r, byte g, byte b)
	{
		int max = r > g ? (r > b ? r : b) : (g > b ? g : b);
		int min = r < g ? (r < b ? r : b) : (g < b ? g : b);
		int delta = max - min;

		if (max <= 48)
		{
			return "黑";
		}
		if (min >= 215 && delta <= 28)
		{
			return "白";
		}
		if (delta <= 22)
		{
			return max >= 175 ? "灰" : (max <= 85 ? "黑" : "灰");
		}

		// 棕色特判：偏暖低亮度橙红
		if (r >= 90 && r <= 185 && g >= 45 && g <= 130 && b <= 75 && r > g && g >= b)
		{
			return "棕";
		}
		// 粉色特判：高亮红偏紫/浅红
		if (r >= 200 && b >= 120 && g >= 95 && r >= b && g < r)
		{
			return "粉";
		}

		float hue;
		if (max == r)
		{
			hue = 60f * (((g - b) / (float)delta) % 6f);
		}
		else if (max == g)
		{
			hue = 60f * (((b - r) / (float)delta) + 2f);
		}
		else
		{
			hue = 60f * (((r - g) / (float)delta) + 4f);
		}
		if (hue < 0f)
		{
			hue += 360f;
		}

		if (hue < 18f || hue >= 342f)
		{
			return "红";
		}
		if (hue < 44f)
		{
			return max < 165 ? "棕" : "橙";
		}
		if (hue < 72f)
		{
			return "黄";
		}
		if (hue < 165f)
		{
			return "绿";
		}
		if (hue < 252f)
		{
			return "蓝";
		}
		if (hue < 305f)
		{
			return "紫";
		}
		return "粉";
	}

	private static uint MixString(uint hash, string? value)
	{
		unchecked
		{
			hash = MixByte(hash, (byte)0x1F);
			if (string.IsNullOrEmpty(value))
			{
				return hash;
			}
			for (int i = 0; i < value.Length; i++)
			{
				char c = value[i];
				if (c >= 'A' && c <= 'Z')
				{
					c = (char)(c + 32);
				}
				hash ^= (byte)(c & 0xFF);
				hash *= 16777619u;
				if (c > 0xFF)
				{
					hash ^= (byte)(c >> 8);
					hash *= 16777619u;
				}
			}
			return hash;
		}
	}

	private static uint MixByte(uint hash, byte b)
	{
		unchecked
		{
			hash ^= b;
			return hash * 16777619u;
		}
	}

	private static uint MixInt(uint hash, int value)
	{
		unchecked
		{
			hash = MixByte(hash, (byte)(value & 0xFF));
			hash = MixByte(hash, (byte)((value >> 8) & 0xFF));
			hash = MixByte(hash, (byte)((value >> 16) & 0xFF));
			return MixByte(hash, (byte)((value >> 24) & 0xFF));
		}
	}
}

/// <summary>穿搭反差判定结果（Brief 严格不超过 24 字中文纯文本）。</summary>
public sealed record OutfitContrastResult(OutfitContrastKind Kind, string Brief)
{
	public const int MaxBriefChars = 24;

	public static readonly OutfitContrastResult None = new(OutfitContrastKind.None, "");

	public bool HasContrast => Kind != OutfitContrastKind.None && !string.IsNullOrWhiteSpace(Brief);
}

/// <summary>正式约会前恋人发出的情侣装/主题穿搭心愿。</summary>
public sealed class DateDressRequest
{
	public string NpcName { get; set; } = "";

	public string Keyword { get; set; } = "";

	public string ColorTag { get; set; } = "";

	public string AccessoryHint { get; set; } = "";

	public int TargetDay { get; set; }

	public string DisplayPrompt { get; set; } = "";

	public bool Sent { get; set; }

	public bool Matches(OutfitSnapshot? outfit) => OutfitContrastRule.MatchesRequest(outfit, this);

	public static bool MatchesRequest(OutfitSnapshot? outfit, DateDressRequest? request) =>
		OutfitContrastRule.MatchesRequest(outfit, request);
}

/// <summary>穿搭反差评估、约会穿搭心愿匹配与对话提示词单行格式化。</summary>
public static class OutfitContrastRule
{
	private static readonly string[] LightClothingKeywords =
	{
		"泳", "比基尼", "背心", "短裤", "草裙", "抹胸", "吊带",
		"swim", "bikini", "tank", "shorts", "tube top", "halter", "strapless"
	};

	private static readonly string[] HeavyArmorKeywords =
	{
		"盔", "头盔", "矿工", "安全帽", "铠", "骑士", "重甲", "太空靴", "火龙靴", "热靴", "余烬", "矮人头",
		"helmet", "hard hat", "knight", "armor", "armour", "space boots", "dragonscale", "cinderclown", "combat boots", "dwarf helm", "squire"
	};

	private static readonly string[] ResortKeywords =
	{
		"草帽", "墨镜", "太阳镜", "夏威夷", "热带", "扶桑", "度假", "沙滩", "泳", "比基尼", "水手", "热带风", "凉鞋",
		"straw", "sunglass", "shades", "hawaii", "tropical", "hibiscus", "resort", "beach", "swim", "bikini", "sailor", "lei", "shorts"
	};

	private static readonly string[] QuirkyKeywords =
	{
		"垃圾桶", "水滴鱼", "淘盘", "恐龙", "鸡面具", "哥布林", "骷髅", "南瓜", "外星", "鱿鱼", "甜筒", "齐先生", "青蛙", "老虎", "史莱姆", "小丑",
		"trash", "blobfish", "pan", "dinosaur", "chicken mask", "goblin", "skeleton", "pumpkin", "alien", "squid", "cone hat", "qi mask", "frog", "tiger", "slime", "jester"
	};

	private static readonly (string Canonical, string[] Aliases)[] ColorGroups =
	{
		("红", new[] { "红", "赤", "绯", "朱", "酒红", "red", "crimson", "scarlet", "ruby" }),
		("橙", new[] { "橙", "橘", "桔", "orange", "coral", "amber" }),
		("黄", new[] { "黄", "金", "米黄", "柠檬", "yellow", "gold", "golden", "lemon" }),
		("绿", new[] { "绿", "青", "翠", "薄荷", "墨绿", "green", "emerald", "mint", "olive", "sage" }),
		("蓝", new[] { "蓝", "靛", "蔚蓝", "海军", "青蓝", "blue", "navy", "azure", "cyan", "teal", "sky" }),
		("紫", new[] { "紫", "薰衣草", "靛紫", "purple", "violet", "lavender", "plum" }),
		("粉", new[] { "粉", "桃", "樱", "玫", "pink", "rose", "peach", "magenta" }),
		("白", new[] { "白", "象牙", "米白", "浅白", "white", "ivory", "cream", "pearl" }),
		("黑", new[] { "黑", "暗", "墨", "深色", "black", "dark", "charcoal", "ebony" }),
		("棕", new[] { "棕", "褐", "咖", "卡其", "暖棕", "brown", "tan", "khaki", "coffee", "chestnut" }),
		("灰", new[] { "灰", "银", "gray", "grey", "silver" })
	};

	private static readonly (string Key, string[] Aliases)[] ThemeSynonyms =
	{
		("度假", new[] { "度假", "海滩", "沙滩", "热带", "夏威夷", "泳", "清凉", "清爽", "resort", "beach", "tropical", "hawaii", "swim", "summer" }),
		("泳装", new[] { "泳", "比基尼", "沙滩", "swim", "bikini", "bathing" }),
		("礼服", new[] { "礼服", "西装", "燕尾", "晚礼", "衬衫", "领结", "正式", "suit", "tux", "dress", "gown", "formal", "bow tie", "collar" }),
		("复古", new[] { "复古", "毛衣", "马甲", "吊带", "格纹", "学院", "条纹", "vintage", "retro", "vest", "sweater", "plaid", "tweed", "classic" }),
		("田园", new[] { "田园", "背带", "草帽", "围裙", "碎花", "农夫", "棉布", "overalls", "straw", "floral", "apron", "cottage", "farmer" }),
		("夹克", new[] { "夹克", "皮衣", "外套", "卫衣", "风衣", "jacket", "coat", "hoodie", "bomber", "leather" }),
		("清爽", new[] { "清爽", "浅色", "白", "短袖", "夏", "海风", "breezy", "light", "white", "pastel" })
	};

	private static readonly (string Key, string[] Aliases)[] AccessorySynonyms =
	{
		("草帽", new[] { "草帽", "遮阳帽", "渔夫帽", "straw", "sun hat", "sombrero" }),
		("墨镜", new[] { "墨镜", "太阳镜", "眼镜", "护目镜", "sunglass", "shades", "goggles", "glasses" }),
		("眼镜", new[] { "眼镜", "墨镜", "护目镜", "单片镜", "glasses", "shades", "goggles", "monocle" }),
		("蝴蝶结", new[] { "蝴蝶结", "发夹", "发饰", "丝带", "花", "bow", "ribbon", "clip", "daisy", "flower", "tiara" }),
		("扶桑", new[] { "扶桑", "花", "发饰", "蝴蝶结", "草帽", "hibiscus", "flower", "daisy", "tropi", "bow", "straw" }),
		("礼帽", new[] { "礼帽", "绅士帽", "软呢帽", "贝雷帽", "牛仔帽", "fedora", "top hat", "bowler", "beret", "cowboy" }),
		("帽子", new[] { "帽", "头饰", "发饰", "冠", "结", "墨镜", "眼镜", "hat", "cap", "bow", "crown", "tiara", "helm", "beanie", "beret", "shades" })
	};

	/// <summary>
	/// 评估玩家穿搭与季节、地点、天气与沙漠节换装的反差，返回类型及 ≤24 字纯文本摘要。
	/// </summary>
	public static OutfitContrastResult Evaluate(
		OutfitSnapshot? outfit,
		string? season,
		string? locationName,
		bool isRaining,
		bool isResortOpen,
		int todayTotalDay)
	{
		if (outfit == null)
		{
			return OutfitContrastResult.None;
		}

		string s = (season ?? "").Trim().ToLowerInvariant();
		string loc = (locationName ?? "").Trim();
		bool isIsland = IsIslandLocation(loc);
		bool isWarmWaterSpot = isIsland || IsBathHousePool(loc);
		bool isBeachOrResort = isWarmWaterSpot || IsBeachLocation(loc);
		bool isResortContext = isBeachOrResort && (isWarmWaterSpot || isResortOpen || !string.Equals(s, "winter", StringComparison.Ordinal));
		bool isColdOutdoorsWinter = string.Equals(s, "winter", StringComparison.Ordinal)
			&& !isWarmWaterSpot
			&& !IsDesertLocation(loc)
			&& !IsMineLocation(loc)
			&& !IsIndoorsLocation(loc);

		// 1. 冬天户外穿着泳装或清凉夏装
		if (isColdOutdoorsWinter && (outfit.IsSwimwear || HasLightClothing(outfit)))
		{
			string brief = outfit.IsSwimwear ? "寒冬腊月穿泳装出门，真是抗冻" : "大冬天穿得这么单薄，看着就冷";
			return MakeResult(OutfitContrastKind.WinterTooLight, brief);
		}

		// 2. 海边/姜岛度假区穿着重装盔甲或矿工装备
		if (isResortContext && !outfit.IsSwimwear && HasHeavyArmor(outfit))
		{
			return MakeResult(OutfitContrastKind.ResortHeavyArmor, "海边度假还戴着重装盔甲，不热吗");
		}

		// 3. 沙漠节刚换的新造型（0～2 天内）
		if (outfit.FromDesertMakeover && IsFreshMakeover(outfit.MakeoverDay, todayTotalDay))
		{
			return MakeResult(OutfitContrastKind.DesertMakeoverFresh, "沙漠节刚换的新造型，看着很新鲜");
		}

		// 4. 在海滩/姜岛/温泉穿着应景度假装或泳装
		if (isResortContext && (outfit.IsSwimwear || HasResortAttire(outfit)))
		{
			return MakeResult(OutfitContrastKind.MatchedResort, "这身清凉度假穿搭和海风很配");
		}

		// 5. 搞怪头饰或非水域/雨天穿泳装
		if (outfit.IsSwimwear && !isBeachOrResort)
		{
			string brief = isRaining ? "下雨天还穿着泳装，够洒脱的" : "穿着泳装在镇上逛，回头率拉满";
			return MakeResult(OutfitContrastKind.QuirkyCombo, brief);
		}
		if (HasQuirkyPiece(outfit))
		{
			return MakeResult(OutfitContrastKind.QuirkyCombo, "这身混搭造型挺搞怪，让人忍俊不禁");
		}

		return OutfitContrastResult.None;
	}

	/// <summary>判断玩家当前穿搭是否满足约会穿搭心愿（任意非空条件命中即视为用心搭配）。</summary>
	public static bool MatchesRequest(OutfitSnapshot? outfit, DateDressRequest? request)
	{
		if (outfit == null || request == null)
		{
			return false;
		}
		string color = (request.ColorTag ?? "").Trim();
		string keyword = (request.Keyword ?? "").Trim();
		string accessory = (request.AccessoryHint ?? "").Trim();
		if (color.Length == 0 && keyword.Length == 0 && accessory.Length == 0)
		{
			return false;
		}

		if (color.Length > 0 && MatchesColor(outfit, color))
		{
			return true;
		}
		if (keyword.Length > 0 && MatchesKeyword(outfit, keyword))
		{
			return true;
		}
		if (accessory.Length > 0 && MatchesAccessory(outfit, accessory))
		{
			return true;
		}
		return false;
	}

	/// <summary>为 DialogueMaterial.OutfitContext 生成简洁的单行中文穿搭提示块。</summary>
	public static string FormatPromptLine(
		OutfitSnapshot? outfit,
		OutfitContrastResult? contrast,
		DateDressRequest? dressRequest = null)
	{
		if (outfit == null)
		{
			return "";
		}

		StringBuilder parts = new StringBuilder(120);
		if (outfit.IsSwimwear)
		{
			AppendPiece(parts, "泳装");
		}
		if (!string.IsNullOrWhiteSpace(outfit.HatName))
		{
			AppendPiece(parts, "戴着" + outfit.HatName.Trim());
		}
		if (!string.IsNullOrWhiteSpace(outfit.ShirtName) || !string.IsNullOrWhiteSpace(outfit.ShirtColorTag))
		{
			string shirt = FormatColoredPiece(outfit.ShirtColorTag, outfit.ShirtName, "上衣");
			AppendPiece(parts, "穿着" + shirt);
		}
		if (!string.IsNullOrWhiteSpace(outfit.PantsName) || !string.IsNullOrWhiteSpace(outfit.PantsColorTag))
		{
			string pants = FormatColoredPiece(outfit.PantsColorTag, outfit.PantsName, "下装");
			AppendPiece(parts, "搭配" + pants);
		}
		if (!string.IsNullOrWhiteSpace(outfit.BootsName))
		{
			AppendPiece(parts, "脚穿" + outfit.BootsName.Trim());
		}
		if (outfit.FromDesertMakeover)
		{
			AppendPiece(parts, string.IsNullOrWhiteSpace(outfit.MakeoverTheme) ? "沙漠节新造型" : $"沙漠节造型（{outfit.MakeoverTheme.Trim()}）");
		}

		bool hasContrast = contrast != null && contrast.HasContrast;
		if (parts.Length == 0 && !hasContrast && dressRequest == null)
		{
			return "";
		}

		StringBuilder line = new StringBuilder(160);
		line.Append("【农夫今日穿搭】");
		if (parts.Length > 0)
		{
			line.Append(parts);
		}
		else
		{
			line.Append("日常农装");
		}
		if (hasContrast)
		{
			line.Append("；亮点：").Append(ClampBrief(contrast!.Brief));
		}
		if (dressRequest != null)
		{
			bool matched = MatchesRequest(outfit, dressRequest);
			line.Append(matched ? "；很贴合你的约会穿搭心愿" : "；与约会穿搭心愿略有不同");
		}
		return line.ToString();
	}

	private static OutfitContrastResult MakeResult(OutfitContrastKind kind, string brief) =>
		new(kind, ClampBrief(brief));

	private static string ClampBrief(string? text)
	{
		string clean = (text ?? "").Trim();
		return clean.Length <= OutfitContrastResult.MaxBriefChars
			? clean
			: clean[..OutfitContrastResult.MaxBriefChars];
	}

	private static bool IsFreshMakeover(int makeoverDay, int todayTotalDay)
	{
		if (makeoverDay <= 0 || todayTotalDay <= 0)
		{
			return true;
		}
		int diff = todayTotalDay - makeoverDay;
		return diff >= 0 && diff <= 2;
	}

	private static bool IsIslandLocation(string loc) =>
		loc.StartsWith("Island", StringComparison.OrdinalIgnoreCase);

	private static bool IsBeachLocation(string loc) =>
		loc.Equals("Beach", StringComparison.OrdinalIgnoreCase)
		|| loc.Equals("BeachNightMarket", StringComparison.OrdinalIgnoreCase);

	private static bool IsBathHousePool(string loc) =>
		loc.Equals("BathHouse_Pool", StringComparison.OrdinalIgnoreCase);

	private static bool IsDesertLocation(string loc) =>
		loc.Equals("Desert", StringComparison.OrdinalIgnoreCase)
		|| loc.Equals("DesertFestival", StringComparison.OrdinalIgnoreCase);

	private static bool IsMineLocation(string loc) =>
		loc.StartsWith("UndergroundMine", StringComparison.OrdinalIgnoreCase)
		|| loc.Equals("Mine", StringComparison.OrdinalIgnoreCase)
		|| loc.Equals("SkullCave", StringComparison.OrdinalIgnoreCase)
		|| loc.StartsWith("VolcanoDungeon", StringComparison.OrdinalIgnoreCase);

	private static bool IsIndoorsLocation(string loc)
	{
		if (loc.Length == 0)
		{
			return false;
		}
		return loc.Equals("FarmHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("Cabin", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("Saloon", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("SeedShop", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("HaleyHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("JoshHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("SamHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("ScienceHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("ArchaeologyHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("Hospital", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("CommunityCenter", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("Greenhouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("Blacksmith", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("AnimalShop", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("ManorHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("WizardHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("JojaMart", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("MovieTheater", StringComparison.OrdinalIgnoreCase)
			|| loc.StartsWith("BathHouse_", StringComparison.OrdinalIgnoreCase);
	}

	private static bool HasLightClothing(OutfitSnapshot o) =>
		ContainsAny(o.ShirtName, LightClothingKeywords)
		|| ContainsAny(o.ShirtId, LightClothingKeywords)
		|| ContainsAny(o.PantsName, LightClothingKeywords)
		|| ContainsAny(o.PantsId, LightClothingKeywords);

	private static bool HasHeavyArmor(OutfitSnapshot o) =>
		ContainsAny(o.HatName, HeavyArmorKeywords)
		|| ContainsAny(o.HatId, HeavyArmorKeywords)
		|| ContainsAny(o.ShirtName, HeavyArmorKeywords)
		|| ContainsAny(o.ShirtId, HeavyArmorKeywords)
		|| ContainsAny(o.BootsName, HeavyArmorKeywords)
		|| ContainsAny(o.BootsId, HeavyArmorKeywords);

	private static bool HasResortAttire(OutfitSnapshot o) =>
		ContainsAny(o.HatName, ResortKeywords)
		|| ContainsAny(o.HatId, ResortKeywords)
		|| ContainsAny(o.ShirtName, ResortKeywords)
		|| ContainsAny(o.ShirtId, ResortKeywords)
		|| ContainsAny(o.PantsName, ResortKeywords)
		|| ContainsAny(o.PantsId, ResortKeywords);

	private static bool HasQuirkyPiece(OutfitSnapshot o) =>
		ContainsAny(o.HatName, QuirkyKeywords)
		|| ContainsAny(o.HatId, QuirkyKeywords)
		|| ContainsAny(o.ShirtName, QuirkyKeywords);

	private static bool MatchesColor(OutfitSnapshot o, string requestedColor)
	{
		string[] aliases = ExpandColorAliases(requestedColor);
		return ContainsAny(o.ShirtColorTag, aliases)
			|| ContainsAny(o.PantsColorTag, aliases)
			|| ContainsAny(o.ShirtName, aliases)
			|| ContainsAny(o.PantsName, aliases)
			|| ContainsAny(o.HatName, aliases)
			|| ContainsAny(o.BootsName, aliases);
	}

	private static bool MatchesKeyword(OutfitSnapshot o, string keyword)
	{
		if (ContainsText(o.HatName, keyword) || ContainsText(o.HatId, keyword)
			|| ContainsText(o.ShirtName, keyword) || ContainsText(o.ShirtId, keyword)
			|| ContainsText(o.PantsName, keyword) || ContainsText(o.PantsId, keyword)
			|| ContainsText(o.BootsName, keyword) || ContainsText(o.BootsId, keyword)
			|| ContainsText(o.MakeoverTheme, keyword)
			|| ContainsText(o.ShirtColorTag, keyword) || ContainsText(o.PantsColorTag, keyword))
		{
			return true;
		}
		if (o.IsSwimwear && (ContainsText(keyword, "泳") || ContainsText(keyword, "度假") || ContainsText(keyword, "swim") || ContainsText(keyword, "resort") || ContainsText(keyword, "beach")))
		{
			return true;
		}
		foreach ((string key, string[] aliases) in ThemeSynonyms)
		{
			if (keyword.Equals(key, StringComparison.OrdinalIgnoreCase) || ContainsAny(keyword, aliases))
			{
				if (ContainsAny(o.HatName, aliases) || ContainsAny(o.ShirtName, aliases) || ContainsAny(o.PantsName, aliases)
					|| ContainsAny(o.BootsName, aliases) || ContainsAny(o.MakeoverTheme, aliases)
					|| ContainsAny(o.ShirtColorTag, aliases) || ContainsAny(o.PantsColorTag, aliases))
				{
					return true;
				}
			}
		}
		return MatchesColorIfColorWord(o, keyword);
	}

	private static bool MatchesAccessory(OutfitSnapshot o, string hint)
	{
		bool hasAnyHat = !string.IsNullOrWhiteSpace(o.HatId) || !string.IsNullOrWhiteSpace(o.HatName);
		if (hasAnyHat && (hint.Equals("帽子", StringComparison.OrdinalIgnoreCase) || hint.Equals("any_hat", StringComparison.OrdinalIgnoreCase) || hint.Equals("hat", StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}
		if (ContainsText(o.HatName, hint) || ContainsText(o.HatId, hint)
			|| ContainsText(o.BootsName, hint) || ContainsText(o.BootsId, hint)
			|| ContainsText(o.ShirtName, hint))
		{
			return true;
		}
		foreach ((string key, string[] aliases) in AccessorySynonyms)
		{
			if (hint.Equals(key, StringComparison.OrdinalIgnoreCase) || ContainsAny(hint, aliases))
			{
				if (ContainsAny(o.HatName, aliases) || ContainsAny(o.HatId, aliases))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static bool MatchesColorIfColorWord(OutfitSnapshot o, string token)
	{
		foreach ((string canonical, string[] aliases) in ColorGroups)
		{
			if (token.Equals(canonical, StringComparison.OrdinalIgnoreCase))
			{
				return ContainsAny(o.ShirtColorTag, aliases)
					|| ContainsAny(o.PantsColorTag, aliases)
					|| ContainsAny(o.ShirtName, aliases)
					|| ContainsAny(o.PantsName, aliases);
			}
		}
		return false;
	}

	private static string[] ExpandColorAliases(string color)
	{
		foreach ((string canonical, string[] aliases) in ColorGroups)
		{
			if (color.Equals(canonical, StringComparison.OrdinalIgnoreCase))
			{
				return aliases;
			}
			for (int i = 0; i < aliases.Length; i++)
			{
				if (color.Equals(aliases[i], StringComparison.OrdinalIgnoreCase) || color.Contains(aliases[i], StringComparison.OrdinalIgnoreCase))
				{
					return aliases;
				}
			}
		}
		return new[] { color };
	}

	private static bool ContainsAny(string? haystack, string[] needles)
	{
		if (string.IsNullOrWhiteSpace(haystack))
		{
			return false;
		}
		for (int i = 0; i < needles.Length; i++)
		{
			if (haystack.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsText(string? haystack, string needle) =>
		!string.IsNullOrWhiteSpace(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

	private static void AppendPiece(StringBuilder sb, string piece)
	{
		if (sb.Length > 0)
		{
			sb.Append('，');
		}
		sb.Append(piece);
	}

	private static string FormatColoredPiece(string? colorTag, string? name, string fallbackLabel)
	{
		string c = (colorTag ?? "").Trim();
		string n = (name ?? "").Trim();
		if (n.Length == 0)
		{
			return c.Length > 0 ? c + "色" + fallbackLabel : fallbackLabel;
		}
		if (c.Length == 0 || n.Contains(c, StringComparison.OrdinalIgnoreCase))
		{
			return n;
		}
		return c + "色" + n;
	}
}
