using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace AISV.Core.Store;

/// <summary>
/// 物品上下文标签三层分类引擎：
/// Layer 1（context_tag）精确/前缀（含 Mod 下划线词段）匹配 SDV 1.6 与常见 Mod 标签；
/// Layer 2（category）回退到原版分类/文物判断（<see cref="Goods.Of"/>）；
/// Layer 3（fallback）兜底为 <see cref="Goods.General"/>。
/// 采用不可变规则快照原子替换，查询路径无锁定且稳态零堆分配。
/// </summary>
public sealed class ItemTagClassifier
{
	public const string LayerContextTag = "context_tag";
	public const string LayerCategory = "category";
	public const string LayerFallback = "fallback";

	public static ItemTagClassifier Default { get; } = new ItemTagClassifier();

	private static readonly HashSet<string> ValidGroups = new HashSet<string>(Goods.All, StringComparer.OrdinalIgnoreCase);

	private static readonly JsonDocumentOptions DocOptions = new JsonDocumentOptions
	{
		AllowTrailingCommas = true,
		CommentHandling = JsonCommentHandling.Skip
	};

	private static readonly RuleSnapshot DefaultSnapshot = CreateDefaultSnapshot();

	private volatile RuleSnapshot _snapshot = DefaultSnapshot;

	/// <summary>从指定 JSON 文件热加载分类规则；文件缺失或格式无效时安全保留当前规则。</summary>
	public void LoadFromFile(string path) => TryLoadFromFile(path, out _);

	/// <summary>尝试从指定 JSON 文件热加载分类规则，失败时保留原规则并返回错误信息。</summary>
	public bool TryLoadFromFile(string path, out string? error)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			error = "Rules file path is empty.";
			return false;
		}
		if (!File.Exists(path))
		{
			error = $"Rules file not found: {path}";
			return false;
		}
		try
		{
			string json = File.ReadAllText(path);
			return TryLoadFromJson(json, out error);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
		{
			error = ex.Message;
			return false;
		}
	}

	/// <summary>尝试从 JSON 字符串解析并原子切换规则快照，无效 JSON 不会破坏现有规则。</summary>
	public bool TryLoadFromJson(string json, out string? error)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			error = "Tag rules JSON is empty.";
			return false;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(json, DocOptions);
			if (!TryParseSnapshot(doc.RootElement, out RuleSnapshot? next, out error) || next == null)
			{
				return false;
			}
			_snapshot = next;
			return true;
		}
		catch (JsonException ex)
		{
			error = ex.Message;
			return false;
		}
	}

	/// <summary>恢复为内置默认规则快照。</summary>
	public void ResetToDefaults()
	{
		_snapshot = DefaultSnapshot;
	}

	/// <summary>三层分类：先查上下文标签，再回退物品分类/文物标记，最后兜底 general。</summary>
	public string Classify(IReadOnlyCollection<string>? contextTags, int category, bool isArtifact = false)
		=> ClassifyWithSource(contextTags, category, isArtifact).Group;

	/// <summary>三层分类并返回命中来源层级（context_tag / category / fallback）。</summary>
	public (string Group, string Layer) ClassifyWithSource(IReadOnlyCollection<string>? contextTags, int category, bool isArtifact = false)
	{
		RuleSnapshot snapshot = _snapshot;
		if (contextTags != null && contextTags.Count > 0)
		{
			if (TryClassifyByTags(snapshot, contextTags, out string? tagGroup) && tagGroup != null)
			{
				return (tagGroup, LayerContextTag);
			}
		}

		string byCategory = Goods.Of(category, isArtifact);
		if (!string.Equals(byCategory, Goods.General, StringComparison.Ordinal))
		{
			return (byCategory, LayerCategory);
		}

		return (Goods.General, LayerFallback);
	}

	private static bool TryClassifyByTags(RuleSnapshot snapshot, IReadOnlyCollection<string> contextTags, out string? group)
	{
		IReadOnlyList<PrefixRule> prefixes = snapshot.Prefix;
		int bestPrefixIdx = int.MaxValue;
		int bestStemIdx = int.MaxValue;

		// 1. 优先走零分配快路径（SDV Item.GetContextTags() 为 HashSet<string>，测试/调用方常见数组与 List<string>）
		if (contextTags is HashSet<string> set)
		{
			foreach (string raw in set)
			{
				if (ProcessTag(snapshot, prefixes, raw, ref bestPrefixIdx, ref bestStemIdx, out group))
				{
					return true;
				}
			}
		}
		else if (contextTags is IReadOnlyList<string> list)
		{
			for (int i = 0; i < list.Count; i++)
			{
				if (ProcessTag(snapshot, prefixes, list[i], ref bestPrefixIdx, ref bestStemIdx, out group))
				{
					return true;
				}
			}
		}
		else
		{
			foreach (string raw in contextTags)
			{
				if (ProcessTag(snapshot, prefixes, raw, ref bestPrefixIdx, ref bestStemIdx, out group))
				{
					return true;
				}
			}
		}

		if (bestPrefixIdx < prefixes.Count)
		{
			group = prefixes[bestPrefixIdx].Group;
			return true;
		}
		if (bestStemIdx < prefixes.Count)
		{
			group = prefixes[bestStemIdx].Group;
			return true;
		}

		group = null;
		return false;
	}

	private static bool ProcessTag(
		RuleSnapshot snapshot,
		IReadOnlyList<PrefixRule> prefixes,
		string? raw,
		ref int bestPrefixIdx,
		ref int bestStemIdx,
		out string? exactGroup)
	{
		if (!TryNormalizeTag(raw, out string tag))
		{
			exactGroup = null;
			return false;
		}

		// 精确规则优先，避免非特定前缀抢占标准精确标签
		if (snapshot.Exact.TryGetValue(tag, out exactGroup))
		{
			return true;
		}

		// 前缀规则按配置顺序保持优先级（默认配置已按最长/最具体优先排序）
		if (bestPrefixIdx > 0)
		{
			int prefixLimit = Math.Min(prefixes.Count, bestPrefixIdx);
			for (int i = 0; i < prefixLimit; i++)
			{
				if (tag.StartsWith(prefixes[i].Prefix, StringComparison.OrdinalIgnoreCase))
				{
					bestPrefixIdx = i;
					break;
				}
			}
		}

		// Mod 生态标签常以模组 ID 为前缀（如 wildflour_lavender_syrup、cornucopia_pastry_tart），仅在无任何前缀命中时按词段边界匹配词干
		if (bestPrefixIdx == int.MaxValue && bestStemIdx > 0)
		{
			int stemLimit = Math.Min(prefixes.Count, bestStemIdx);
			for (int i = 0; i < stemLimit; i++)
			{
				PrefixRule rule = prefixes[i];
				if (rule.Stem.Length > 0 && MatchesSegment(tag, rule.Stem))
				{
					bestStemIdx = i;
					break;
				}
			}
		}

		return false;
	}

	private static bool TryNormalizeTag(string? raw, out string tag)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			tag = string.Empty;
			return false;
		}
		tag = char.IsWhiteSpace(raw[0]) || char.IsWhiteSpace(raw[raw.Length - 1]) ? raw.Trim() : raw;
		if (tag.Length == 0 || tag[0] == '!' || tag.StartsWith("aisv_", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		return true;
	}

	private static bool MatchesSegment(string tag, string stem)
	{
		int searchFrom = 0;
		while (searchFrom <= tag.Length - stem.Length)
		{
			int idx = tag.IndexOf(stem, searchFrom, StringComparison.OrdinalIgnoreCase);
			if (idx < 0)
			{
				return false;
			}
			bool leftBoundary = idx == 0 || tag[idx - 1] == '_';
			int end = idx + stem.Length;
			bool rightBoundary = end == tag.Length || tag[end] == '_';
			if (leftBoundary && rightBoundary)
			{
				return true;
			}
			searchFrom = idx + 1;
		}
		return false;
	}

	private static bool TryParseSnapshot(JsonElement root, out RuleSnapshot? snapshot, out string? error)
	{
		snapshot = null;
		if (root.ValueKind != JsonValueKind.Object)
		{
			error = "Tag rules root must be a JSON object.";
			return false;
		}

		if (!TryGetPropertyIgnoreCase(root, "version", out JsonElement versionEl)
			|| versionEl.ValueKind != JsonValueKind.Number
			|| !versionEl.TryGetInt32(out int version)
			|| version != 1)
		{
			error = "Tag rules must specify supported integer \"version\": 1.";
			return false;
		}

		bool hasExact = TryGetPropertyIgnoreCase(root, "exact", out JsonElement exactEl);
		bool hasPrefix = TryGetPropertyIgnoreCase(root, "prefix", out JsonElement prefixEl);
		if (!hasExact && !hasPrefix)
		{
			error = "Tag rules must define at least \"exact\" or \"prefix\".";
			return false;
		}

		var exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (hasExact)
		{
			if (exactEl.ValueKind != JsonValueKind.Array)
			{
				error = "\"exact\" must be an array.";
				return false;
			}
			foreach (JsonElement item in exactEl.EnumerateArray())
			{
				if (!TryParseExactEntry(item, exact, out error))
				{
					return false;
				}
			}
		}

		var prefix = new List<PrefixRule>();
		if (hasPrefix)
		{
			if (prefixEl.ValueKind != JsonValueKind.Array)
			{
				error = "\"prefix\" must be an array.";
				return false;
			}
			foreach (JsonElement item in prefixEl.EnumerateArray())
			{
				if (!TryParsePrefixEntry(item, prefix, out error))
				{
					return false;
				}
			}
		}

		snapshot = new RuleSnapshot(exact, prefix);
		error = null;
		return true;
	}

	private static bool TryParseExactEntry(JsonElement item, Dictionary<string, string> exact, out string? error)
	{
		if (item.ValueKind != JsonValueKind.Object)
		{
			error = "Each \"exact\" entry must be an object.";
			return false;
		}
		if (!TryParseGroup(item, out string? group, out error) || group == null)
		{
			return false;
		}
		if (TryGetPropertyIgnoreCase(item, "tag", out JsonElement tagEl))
		{
			if (tagEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tagEl.GetString()))
			{
				error = "Exact entry \"tag\" must be a non-empty string.";
				return false;
			}
			exact[tagEl.GetString()!.Trim().ToLowerInvariant()] = group;
			error = null;
			return true;
		}
		if (TryGetPropertyIgnoreCase(item, "tags", out JsonElement tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
		{
			int added = 0;
			foreach (JsonElement t in tagsEl.EnumerateArray())
			{
				if (t.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(t.GetString()))
				{
					error = "Exact entry \"tags\" must contain non-empty strings.";
					return false;
				}
				exact[t.GetString()!.Trim().ToLowerInvariant()] = group;
				added++;
			}
			if (added == 0)
			{
				error = "Exact entry \"tags\" cannot be empty.";
				return false;
			}
			error = null;
			return true;
		}
		error = "Exact entry must specify \"tag\" (or \"tags\").";
		return false;
	}

	private static bool TryParsePrefixEntry(JsonElement item, List<PrefixRule> prefixes, out string? error)
	{
		if (item.ValueKind != JsonValueKind.Object)
		{
			error = "Each \"prefix\" entry must be an object.";
			return false;
		}
		if (!TryParseGroup(item, out string? group, out error) || group == null)
		{
			return false;
		}
		if (TryGetPropertyIgnoreCase(item, "prefix", out JsonElement prefixEl))
		{
			if (prefixEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prefixEl.GetString()))
			{
				error = "Prefix entry \"prefix\" must be a non-empty string.";
				return false;
			}
			AddPrefixRule(prefixes, prefixEl.GetString()!, group);
			error = null;
			return true;
		}
		if (TryGetPropertyIgnoreCase(item, "prefixes", out JsonElement listEl) && listEl.ValueKind == JsonValueKind.Array)
		{
			int added = 0;
			foreach (JsonElement p in listEl.EnumerateArray())
			{
				if (p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString()))
				{
					error = "Prefix entry \"prefixes\" must contain non-empty strings.";
					return false;
				}
				AddPrefixRule(prefixes, p.GetString()!, group);
				added++;
			}
			if (added == 0)
			{
				error = "Prefix entry \"prefixes\" cannot be empty.";
				return false;
			}
			error = null;
			return true;
		}
		error = "Prefix entry must specify \"prefix\" (or \"prefixes\").";
		return false;
	}

	private static void AddPrefixRule(List<PrefixRule> target, string rawPrefix, string group)
	{
		string normalized = rawPrefix.Trim().ToLowerInvariant();
		string stem = normalized.TrimEnd('_');
		target.Add(new PrefixRule(normalized, stem, group));
	}

	private static bool TryParseGroup(JsonElement item, out string? group, out string? error)
	{
		if (!TryGetPropertyIgnoreCase(item, "group", out JsonElement groupEl) || groupEl.ValueKind != JsonValueKind.String)
		{
			group = null;
			error = "Rule entry must specify string \"group\".";
			return false;
		}
		string? rawGroup = groupEl.GetString()?.Trim().ToLowerInvariant();
		if (string.IsNullOrEmpty(rawGroup) || !ValidGroups.Contains(rawGroup))
		{
			group = null;
			error = $"Unknown goods group \"{groupEl.GetString()}\".";
			return false;
		}
		group = CanonicalGroup(rawGroup);
		error = null;
		return true;
	}

	private static string CanonicalGroup(string group)
	{
		foreach (string known in Goods.All)
		{
			if (string.Equals(known, group, StringComparison.OrdinalIgnoreCase))
			{
				return known;
			}
		}
		return group;
	}

	private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
	{
		if (obj.TryGetProperty(name, out value))
		{
			return true;
		}
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				value = prop.Value;
				return true;
			}
		}
		value = default;
		return false;
	}

	private static RuleSnapshot CreateDefaultSnapshot()
	{
		var exact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["vegetable_item"] = Goods.Vegetable,
			["veggie_item"] = Goods.Vegetable,
			["root_crop_item"] = Goods.Vegetable,

			["fruit_item"] = Goods.Fruit,
			["citrus_item"] = Goods.Fruit,
			["berry_item"] = Goods.Fruit,
			["melon_item"] = Goods.Fruit,

			["flower_item"] = Goods.Flower,
			["floral_item"] = Goods.Flower,
			["bouquet_item"] = Goods.Flower,

			["fish_ocean"] = Goods.Fish,
			["fish_river"] = Goods.Fish,
			["fish_lake_pond"] = Goods.Fish,
			["fish_legendary"] = Goods.Fish,
			["fish_crab_pot"] = Goods.Fish,

			["egg_item"] = Goods.Animal,
			["large_egg_item"] = Goods.Animal,
			["milk_item"] = Goods.Animal,
			["large_milk_item"] = Goods.Animal,
			["truffle_item"] = Goods.Animal,
			["dairy_item"] = Goods.Animal,
			["wool_item"] = Goods.Animal,
			["feather_item"] = Goods.Animal,
			["meat_item"] = Goods.Animal,

			["cheese_item"] = Goods.Artisan,
			["mayo_item"] = Goods.Artisan,
			["honey_item"] = Goods.Artisan,
			["wine_item"] = Goods.Artisan,
			["juice_item"] = Goods.Artisan,
			["jelly_item"] = Goods.Artisan,
			["pickles_item"] = Goods.Artisan,
			["artisan_item"] = Goods.Artisan,
			["syrup_item"] = Goods.Artisan,
			["jam_item"] = Goods.Artisan,
			["dried_fruit_item"] = Goods.Artisan,
			["fermented_item"] = Goods.Artisan,
			["flour_item"] = Goods.Artisan,
			["oil_item"] = Goods.Artisan,
			["aged_roe_item"] = Goods.Artisan,
			["alcohol_item"] = Goods.Artisan,
			["mead_item"] = Goods.Artisan,
			["beer_item"] = Goods.Artisan,
			["pale_ale_item"] = Goods.Artisan,

			["cooking_item"] = Goods.Food,
			["baked_goods_item"] = Goods.Food,
			["pastry_item"] = Goods.Food,
			["candy_item"] = Goods.Food,
			["tea_item"] = Goods.Food,
			["coffee_item"] = Goods.Food,
			["dessert_item"] = Goods.Food,
			["soup_item"] = Goods.Food,
			["salad_item"] = Goods.Food,

			["forage_item"] = Goods.Forage,
			["forage_item_mines"] = Goods.Forage,
			["forage_item_beach"] = Goods.Forage,
			["forage_item_desert"] = Goods.Forage,
			["forage_item_secret_woods"] = Goods.Forage,
			["mushroom_item"] = Goods.Forage,
			["edible_mushroom"] = Goods.Forage,
			["herb_item"] = Goods.Forage,
			["nut_item"] = Goods.Forage,

			["gem_item"] = Goods.Mineral,
			["mineral_item"] = Goods.Mineral,
			["geode_mineral_item"] = Goods.Mineral,
			["crystal_item"] = Goods.Mineral,
			["ore_item"] = Goods.Mineral,
			["copper_bar"] = Goods.Mineral,
			["iron_bar"] = Goods.Mineral,
			["gold_bar"] = Goods.Mineral,
			["iridium_bar"] = Goods.Mineral,
			["radioactive_bar"] = Goods.Mineral,
			["refined_quartz"] = Goods.Mineral,

			["artifact_item"] = Goods.Artifact,
			["ancient_relic_item"] = Goods.Artifact,
			["fossil_item"] = Goods.Artifact
		};

		var prefix = new List<PrefixRule>();
		AddPrefixRule(prefix, "root_crop_", Goods.Vegetable);
		AddPrefixRule(prefix, "vegetable_", Goods.Vegetable);
		AddPrefixRule(prefix, "metal_bar_", Goods.Mineral);
		AddPrefixRule(prefix, "artifact_", Goods.Artifact);
		AddPrefixRule(prefix, "mushroom_", Goods.Forage);
		AddPrefixRule(prefix, "bouquet_", Goods.Flower);
		AddPrefixRule(prefix, "artisan_", Goods.Artisan);
		AddPrefixRule(prefix, "atelier_", Goods.Artisan);
		AddPrefixRule(prefix, "dessert_", Goods.Food);
		AddPrefixRule(prefix, "cooking_", Goods.Food);
		AddPrefixRule(prefix, "mineral_", Goods.Mineral);
		AddPrefixRule(prefix, "crystal_", Goods.Mineral);
		AddPrefixRule(prefix, "fossil_", Goods.Artifact);
		AddPrefixRule(prefix, "flower_", Goods.Flower);
		AddPrefixRule(prefix, "floral_", Goods.Flower);
		AddPrefixRule(prefix, "citrus_", Goods.Fruit);
		AddPrefixRule(prefix, "veggie_", Goods.Vegetable);
		AddPrefixRule(prefix, "cheese_", Goods.Artisan);
		AddPrefixRule(prefix, "pickle_", Goods.Artisan);
		AddPrefixRule(prefix, "pastry_", Goods.Food);
		AddPrefixRule(prefix, "coffee_", Goods.Food);
		AddPrefixRule(prefix, "forage_", Goods.Forage);
		AddPrefixRule(prefix, "relic_", Goods.Artifact);
		AddPrefixRule(prefix, "fruit_", Goods.Fruit);
		AddPrefixRule(prefix, "berry_", Goods.Fruit);
		AddPrefixRule(prefix, "melon_", Goods.Fruit);
		AddPrefixRule(prefix, "syrup_", Goods.Artisan);
		AddPrefixRule(prefix, "dairy_", Goods.Animal);
		AddPrefixRule(prefix, "baked_", Goods.Food);
		AddPrefixRule(prefix, "candy_", Goods.Food);
		AddPrefixRule(prefix, "salad_", Goods.Food);
		AddPrefixRule(prefix, "fish_", Goods.Fish);
		AddPrefixRule(prefix, "wine_", Goods.Artisan);
		AddPrefixRule(prefix, "brew_", Goods.Artisan);
		AddPrefixRule(prefix, "mead_", Goods.Artisan);
		AddPrefixRule(prefix, "beer_", Goods.Artisan);
		AddPrefixRule(prefix, "jelly_", Goods.Artisan);
		AddPrefixRule(prefix, "milk_", Goods.Animal);
		AddPrefixRule(prefix, "wool_", Goods.Animal);
		AddPrefixRule(prefix, "meat_", Goods.Animal);
		AddPrefixRule(prefix, "soup_", Goods.Food);
		AddPrefixRule(prefix, "herb_", Goods.Forage);
		AddPrefixRule(prefix, "ale_", Goods.Artisan);
		AddPrefixRule(prefix, "jam_", Goods.Artisan);
		AddPrefixRule(prefix, "oil_", Goods.Artisan);
		AddPrefixRule(prefix, "egg_", Goods.Animal);
		AddPrefixRule(prefix, "tea_", Goods.Food);
		AddPrefixRule(prefix, "gem_", Goods.Mineral);
		AddPrefixRule(prefix, "ore_", Goods.Mineral);

		return new RuleSnapshot(exact, prefix);
	}

	private readonly record struct PrefixRule(string Prefix, string Stem, string Group);

	private sealed class RuleSnapshot
	{
		public IReadOnlyDictionary<string, string> Exact { get; }
		public IReadOnlyList<PrefixRule> Prefix { get; }

		public RuleSnapshot(IReadOnlyDictionary<string, string> exact, IReadOnlyList<PrefixRule> prefix)
		{
			Exact = exact;
			Prefix = prefix;
		}
	}
}
