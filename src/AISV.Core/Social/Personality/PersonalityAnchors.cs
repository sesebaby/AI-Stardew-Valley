using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using AISV.Core.Persona;

namespace AISV.Core.Social.Personality;

/// <summary>单个性格维度的先天锚点：初始基准线与软上下限。</summary>
public readonly record struct TraitAnchor(float Baseline, float MinCap, float MaxCap);

/// <summary>
/// 全部内置村民的 7 维先天性格锚点（Vanilla 35 位）。
/// 防止对话把阴郁/固执型角色彻底洗成老好人，同时给成长和转折点留出真实空间。
/// </summary>
public static class PersonalityAnchors
{
	public const string Openness = "openness";
	public const string Kindness = "kindness";
	public const string Resentment = "resentment";
	public const string Honesty = "honesty";
	public const string SocialConfidence = "social_confidence";
	public const string Vanity = "vanity";
	public const string RomanticOpenness = "romantic_openness";

	public static readonly TraitAnchor DefaultAnchor = new TraitAnchor(0f, -0.75f, 0.75f);

	/// <summary>界面与存档统一使用的 7 个性格维度顺序。</summary>
	public static readonly IReadOnlyList<string> TraitKeys = new[]
	{
		Openness, Kindness, Resentment, Honesty, SocialConfidence, Vanity, RomanticOpenness
	};

	private sealed record NpcTraitSet(
		TraitAnchor Openness,
		TraitAnchor Kindness,
		TraitAnchor Resentment,
		TraitAnchor Honesty,
		TraitAnchor SocialConfidence,
		TraitAnchor Vanity,
		TraitAnchor RomanticOpenness);

	private static readonly Dictionary<string, NpcTraitSet> Anchors = BuildAnchors();

	private static readonly ConcurrentDictionary<string, NpcTraitSet> CustomAnchors = new(StringComparer.OrdinalIgnoreCase);

	public static readonly TraitAnchor LockedChildRomanceAnchor = new TraitAnchor(-0.80f, -1.00f, -0.50f);

	public static IReadOnlyCollection<string> AnchoredNpcNames => Anchors.Keys;

	/// <summary>注册自创/自定义 NPC 的 7 维先天性格锚点（顺序同 <see cref="TraitKeys"/>，线程安全）。</summary>
	public static void RegisterCustomAnchor(string npc, TraitAnchor[] anchors)
	{
		if (string.IsNullOrWhiteSpace(npc) || anchors == null || anchors.Length < TraitKeys.Count)
		{
			return;
		}
		CustomAnchors[npc.Trim()] = new NpcTraitSet(
			anchors[0], anchors[1], anchors[2], anchors[3], anchors[4], anchors[5], anchors[6]);
	}

	/// <summary>清空当前存档注册的动态自定义性格锚点。</summary>
	public static void ClearCustomAnchors() => CustomAnchors.Clear();

	/// <summary>
	/// 按 ID、职业、性格标签、是否儿童及是否可恋爱，确定性派生 7 维非平庸先天性格锚点；
	/// 儿童或不可恋爱角色严格锁定 <see cref="RomanticOpenness"/> 为 (-0.80, -1.00, -0.50)。
	/// </summary>
	public static TraitAnchor[] DeriveForCustomNpc(string npcId, string? occupation, string? traits, bool isChild, bool canRomance)
	{
		string id = string.IsNullOrWhiteSpace(npcId) ? "custom_npc" : npcId.Trim();
		uint seed = StableHash(id.ToLowerInvariant());
		float open = HashOffset(seed, 0);
		float kind = HashOffset(seed, 1) + 0.08f;
		float resent = HashOffset(seed, 2) - 0.08f;
		float honest = HashOffset(seed, 3) + 0.12f;
		float social = HashOffset(seed, 4);
		float vanity = HashOffset(seed, 5) - 0.06f;
		float romantic = HashOffset(seed, 6) + 0.06f;

		string t = (traits ?? "").Trim();
		string o = (occupation ?? "").Trim();
		if (t.Length > 0)
		{
			if (HasAny(t, "热心肠", "热心", "warm", "kind", "friendly"))
			{
				open += 0.18f; kind += 0.25f; resent -= 0.15f; social += 0.15f;
			}
			if (HasAny(t, "有点慢热", "慢热", "内向", "shy", "introvert"))
			{
				open -= 0.15f; social -= 0.28f; vanity -= 0.10f;
			}
			if (HasAny(t, "好奇心强", "好奇", "curious"))
			{
				open += 0.22f; honest += 0.10f; social += 0.08f;
			}
			if (HasAny(t, "温柔细腻", "温柔", "gentle", "tender"))
			{
				kind += 0.28f; open += 0.10f; resent -= 0.20f; vanity -= 0.12f;
			}
			if (HasAny(t, "爱开玩笑", "幽默", "humorous", "witty", "funny"))
			{
				social += 0.25f; open += 0.18f; resent -= 0.12f;
			}
			if (HasAny(t, "喜欢安静看书", "安静", "看书", "bookish", "quiet", "reader"))
			{
				social -= 0.22f; honest += 0.15f; vanity -= 0.12f; kind += 0.08f;
			}
			if (HasAny(t, "向往山野", "山野", "outdoorsy", "wild", "nature"))
			{
				open += 0.12f; honest += 0.18f; vanity -= 0.22f;
			}
			if (HasAny(t, "心灵手巧", "手巧", "crafty", "handy"))
			{
				honest += 0.16f; kind += 0.12f; social += 0.06f;
			}
			if (HasAny(t, "细心观察", "细心", "observant", "careful"))
			{
				honest += 0.18f; open -= 0.06f; vanity -= 0.08f;
			}
			if (HasAny(t, "乐观开朗", "开朗", "乐观", "optimistic", "cheerful"))
			{
				open += 0.22f; social += 0.24f; kind += 0.16f; resent -= 0.22f;
			}
		}

		if (o.Length > 0)
		{
			if (HasAny(o, "草药", "植物", "botanist", "herb", "florist"))
			{
				kind += 0.12f; honest += 0.10f; vanity -= 0.12f;
			}
			if (HasAny(o, "手工", "工匠", "artisan", "craft"))
			{
				honest += 0.12f; kind += 0.08f; vanity -= 0.10f;
			}
			if (HasAny(o, "面包", "甜点", "厨", "baker", "chef", "cook"))
			{
				kind += 0.16f; open += 0.10f; social += 0.10f; resent -= 0.10f;
			}
			if (HasAny(o, "乐手", "音乐", "musician", "bard", "singer"))
			{
				open += 0.15f; social += 0.18f; vanity += 0.10f; romantic += 0.14f;
			}
			if (HasAny(o, "钓", "海湾", "渔", "angler", "fish"))
			{
				honest += 0.15f; vanity -= 0.16f; resent -= 0.08f;
			}
			if (HasAny(o, "记录", "学者", "档案", "archivist", "scholar"))
			{
				honest += 0.18f; open += 0.08f; social -= 0.10f;
			}
			if (HasAny(o, "商", "店", "merchant", "shop", "trader"))
			{
				social += 0.16f; vanity += 0.14f; open += 0.08f;
			}
			if (HasAny(o, "画师", "艺术", "painter", "artist"))
			{
				open += 0.14f; romantic += 0.10f; vanity -= 0.08f;
			}
			if (HasAny(o, "冒险", "矿", "剑", "adventurer", "miner", "explorer"))
			{
				social += 0.14f; open += 0.12f; honest += 0.12f; vanity -= 0.14f;
			}
		}

		if (isChild)
		{
			honest += 0.12f;
			vanity -= 0.15f;
			resent -= 0.10f;
		}

		TraitAnchor romanticAnchor = isChild || !canRomance
			? LockedChildRomanceAnchor
			: BuildDerivedAnchor(romantic, seed, 6, -0.15f, 0.30f);

		return new[]
		{
			BuildDerivedAnchor(open, seed, 0, -0.45f, 0.50f),
			BuildDerivedAnchor(kind, seed, 1, -0.35f, 0.55f),
			BuildDerivedAnchor(resent, seed, 2, -0.45f, 0.40f),
			BuildDerivedAnchor(honest, seed, 3, -0.30f, 0.50f),
			BuildDerivedAnchor(social, seed, 4, -0.45f, 0.50f),
			BuildDerivedAnchor(vanity, seed, 5, -0.50f, 0.45f),
			romanticAnchor
		};
	}

	public static TraitAnchor For(string? npc, string? traitKey)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(traitKey))
		{
			return DefaultAnchor;
		}
		string trimmed = npc.Trim();
		string canonical = BuiltInPersonas.Canonical(trimmed);
		if (!Anchors.TryGetValue(canonical, out NpcTraitSet? set)
			&& !CustomAnchors.TryGetValue(trimmed, out set)
			&& !CustomAnchors.TryGetValue(canonical, out set))
		{
			return DefaultAnchor;
		}
		return traitKey.Trim().ToLowerInvariant() switch
		{
			Openness => set.Openness,
			Kindness => set.Kindness,
			Resentment => set.Resentment,
			Honesty => set.Honesty,
			SocialConfidence => set.SocialConfidence,
			Vanity => set.Vanity,
			RomanticOpenness => set.RomanticOpenness,
			_ => DefaultAnchor
		};
	}

	private static TraitAnchor BuildDerivedAnchor(float raw, uint seed, int slot, float minBase, float maxBase)
	{
		float b = Math.Clamp(raw, minBase, maxBase);
		if (Math.Abs(b) < 0.04f)
		{
			b = (((seed >> (slot * 3)) & 1u) == 0u ? 0.06f : -0.06f);
			b = Math.Clamp(b, minBase, maxBase);
		}
		b = MathF.Round(b, 2);
		float minCap = MathF.Round(Math.Clamp(b - 0.65f, -0.95f, -0.15f), 2);
		float maxCap = MathF.Round(Math.Clamp(b + 0.65f, 0.15f, 0.95f), 2);
		return new TraitAnchor(b, minCap, maxCap);
	}

	private static float HashOffset(uint seed, int slot)
	{
		uint v = (seed >> (slot * 4)) & 0xFu;
		return (v / 15f - 0.5f) * 0.20f;
	}

	private static uint StableHash(string text)
	{
		uint h = 2166136261u;
		for (int i = 0; i < text.Length; i++)
		{
			h ^= text[i];
			h *= 16777619u;
		}
		h ^= h >> 16;
		h *= 0x7feb352du;
		h ^= h >> 15;
		return h;
	}

	private static bool HasAny(string haystack, params string[] needles)
	{
		for (int i = 0; i < needles.Length; i++)
		{
			if (haystack.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static TraitAnchor A(float baseline, float minCap, float maxCap) => new TraitAnchor(baseline, minCap, maxCap);

	private static Dictionary<string, NpcTraitSet> BuildAnchors()
	{
		Dictionary<string, NpcTraitSet> map = new Dictionary<string, NpcTraitSet>(StringComparer.OrdinalIgnoreCase)
		{
			// ---- 35 Vanilla NPCs ----
			// 顺序: openness, kindness, resentment, honesty, social_confidence, vanity, romantic_openness
			["Abigail"] = new(
				A(0.10f, -0.60f, 0.75f), A(0.10f, -0.60f, 0.75f), A(0.05f, -0.60f, 0.75f),
				A(0.25f, -0.50f, 0.85f), A(0.20f, -0.50f, 0.85f), A(-0.20f, -0.80f, 0.45f), A(0.10f, -0.60f, 0.80f)),
			["Sam"] = new(
				A(0.25f, -0.50f, 0.85f), A(0.30f, -0.45f, 0.85f), A(-0.20f, -0.80f, 0.55f),
				A(0.10f, -0.60f, 0.75f), A(0.35f, -0.40f, 0.90f), A(0.05f, -0.60f, 0.65f), A(0.15f, -0.55f, 0.80f)),
			["Sebastian"] = new(
				A(-0.20f, -0.80f, 0.55f), A(0.05f, -0.65f, 0.70f), A(0.15f, -0.55f, 0.80f),
				A(0.20f, -0.55f, 0.80f), A(-0.25f, -0.85f, 0.50f), A(-0.25f, -0.85f, 0.40f), A(-0.05f, -0.70f, 0.70f)),
			["Haley"] = new(
				A(-0.10f, -0.75f, 0.65f), A(-0.05f, -0.70f, 0.75f), A(0.05f, -0.65f, 0.75f),
				A(0.15f, -0.55f, 0.80f), A(0.35f, -0.40f, 0.90f), A(0.45f, 0.05f, 0.90f), A(0.10f, -0.60f, 0.80f)),
			["Emily"] = new(
				A(0.35f, -0.40f, 0.90f), A(0.45f, -0.30f, 0.95f), A(-0.35f, -0.90f, 0.40f),
				A(0.25f, -0.50f, 0.85f), A(0.30f, -0.45f, 0.85f), A(-0.15f, -0.80f, 0.50f), A(0.20f, -0.50f, 0.85f)),
			["Alex"] = new(
				A(0.05f, -0.65f, 0.75f), A(0.05f, -0.65f, 0.75f), A(0.00f, -0.65f, 0.70f),
				A(0.10f, -0.60f, 0.75f), A(0.40f, -0.35f, 0.90f), A(0.30f, -0.30f, 0.85f), A(0.15f, -0.55f, 0.80f)),
			["Maru"] = new(
				A(0.20f, -0.55f, 0.80f), A(0.30f, -0.45f, 0.85f), A(-0.20f, -0.80f, 0.50f),
				A(0.30f, -0.45f, 0.85f), A(0.15f, -0.55f, 0.80f), A(-0.20f, -0.80f, 0.45f), A(0.10f, -0.60f, 0.75f)),
			["Penny"] = new(
				A(-0.05f, -0.70f, 0.70f), A(0.45f, -0.30f, 0.95f), A(-0.25f, -0.85f, 0.45f),
				A(0.20f, -0.50f, 0.85f), A(-0.20f, -0.80f, 0.55f), A(-0.25f, -0.85f, 0.40f), A(0.05f, -0.65f, 0.75f)),
			["Leah"] = new(
				A(0.15f, -0.60f, 0.80f), A(0.25f, -0.50f, 0.85f), A(-0.15f, -0.75f, 0.55f),
				A(0.30f, -0.45f, 0.85f), A(0.10f, -0.60f, 0.75f), A(-0.25f, -0.85f, 0.45f), A(0.15f, -0.55f, 0.80f)),
			["Elliott"] = new(
				A(0.15f, -0.55f, 0.80f), A(0.25f, -0.50f, 0.85f), A(-0.15f, -0.75f, 0.55f),
				A(0.15f, -0.55f, 0.80f), A(0.20f, -0.50f, 0.85f), A(0.20f, -0.40f, 0.80f), A(0.25f, -0.45f, 0.85f)),
			["Shane"] = new(
				A(-0.25f, -0.85f, 0.55f), A(-0.10f, -0.75f, 0.65f), A(0.25f, -0.50f, 0.85f),
				A(0.15f, -0.55f, 0.80f), A(-0.20f, -0.80f, 0.55f), A(-0.25f, -0.85f, 0.40f), A(-0.15f, -0.75f, 0.65f)),
			["Harvey"] = new(
				A(0.05f, -0.65f, 0.75f), A(0.35f, -0.40f, 0.90f), A(-0.25f, -0.85f, 0.45f),
				A(0.25f, -0.50f, 0.85f), A(-0.15f, -0.75f, 0.60f), A(-0.10f, -0.75f, 0.50f), A(0.10f, -0.60f, 0.80f)),
			["Caroline"] = new(
				A(0.15f, -0.55f, 0.75f), A(0.35f, -0.40f, 0.90f), A(-0.20f, -0.80f, 0.50f),
				A(0.10f, -0.60f, 0.75f), A(0.15f, -0.55f, 0.80f), A(0.00f, -0.65f, 0.60f), A(-0.25f, -0.85f, 0.40f)),
			["Pierre"] = new(
				A(0.05f, -0.65f, 0.70f), A(0.05f, -0.65f, 0.70f), A(0.15f, -0.55f, 0.80f),
				A(-0.10f, -0.75f, 0.60f), A(0.25f, -0.45f, 0.85f), A(0.25f, -0.35f, 0.80f), A(-0.30f, -0.85f, 0.35f)),
			["Gus"] = new(
				A(0.30f, -0.45f, 0.85f), A(0.50f, -0.25f, 0.95f), A(-0.35f, -0.90f, 0.35f),
				A(0.25f, -0.50f, 0.85f), A(0.35f, -0.40f, 0.90f), A(-0.15f, -0.80f, 0.50f), A(-0.15f, -0.80f, 0.50f)),
			["Lewis"] = new(
				A(0.10f, -0.60f, 0.70f), A(0.20f, -0.50f, 0.80f), A(-0.10f, -0.75f, 0.60f),
				A(-0.15f, -0.80f, 0.55f), A(0.35f, -0.40f, 0.85f), A(0.30f, -0.25f, 0.85f), A(-0.10f, -0.75f, 0.55f)),
			["Robin"] = new(
				A(0.30f, -0.45f, 0.85f), A(0.30f, -0.45f, 0.85f), A(-0.20f, -0.80f, 0.50f),
				A(0.35f, -0.40f, 0.90f), A(0.35f, -0.40f, 0.90f), A(-0.10f, -0.75f, 0.55f), A(-0.30f, -0.85f, 0.35f)),
			["Demetrius"] = new(
				A(0.00f, -0.70f, 0.70f), A(0.15f, -0.55f, 0.80f), A(-0.15f, -0.75f, 0.55f),
				A(0.35f, -0.40f, 0.90f), A(0.10f, -0.60f, 0.75f), A(-0.05f, -0.70f, 0.60f), A(-0.30f, -0.85f, 0.35f)),
			["Linus"] = new(
				A(-0.15f, -0.80f, 0.60f), A(0.35f, -0.40f, 0.90f), A(-0.15f, -0.80f, 0.55f),
				A(0.40f, -0.35f, 0.90f), A(-0.15f, -0.75f, 0.60f), A(-0.55f, -0.95f, 0.15f), A(-0.35f, -0.90f, 0.30f)),
			["Willy"] = new(
				A(0.15f, -0.55f, 0.80f), A(0.35f, -0.40f, 0.90f), A(-0.25f, -0.85f, 0.45f),
				A(0.40f, -0.35f, 0.90f), A(0.20f, -0.50f, 0.80f), A(-0.30f, -0.85f, 0.35f), A(-0.20f, -0.80f, 0.45f)),
			["Clint"] = new(
				A(-0.15f, -0.80f, 0.60f), A(0.10f, -0.60f, 0.75f), A(0.10f, -0.60f, 0.75f),
				A(0.10f, -0.60f, 0.75f), A(-0.40f, -0.90f, 0.40f), A(-0.15f, -0.80f, 0.50f), A(-0.10f, -0.75f, 0.65f)),
			["Marnie"] = new(
				A(0.25f, -0.50f, 0.85f), A(0.45f, -0.30f, 0.95f), A(-0.30f, -0.85f, 0.40f),
				A(0.15f, -0.55f, 0.80f), A(0.20f, -0.50f, 0.80f), A(-0.10f, -0.75f, 0.50f), A(0.05f, -0.65f, 0.70f)),
			["Jodi"] = new(
				A(0.15f, -0.55f, 0.80f), A(0.40f, -0.35f, 0.90f), A(-0.20f, -0.80f, 0.50f),
				A(0.20f, -0.50f, 0.85f), A(0.15f, -0.55f, 0.80f), A(-0.15f, -0.80f, 0.50f), A(-0.30f, -0.85f, 0.35f)),
			["Kent"] = new(
				A(-0.20f, -0.80f, 0.55f), A(0.10f, -0.60f, 0.75f), A(0.10f, -0.60f, 0.75f),
				A(0.30f, -0.45f, 0.85f), A(-0.05f, -0.70f, 0.65f), A(-0.25f, -0.85f, 0.40f), A(-0.30f, -0.85f, 0.35f)),
			["Vincent"] = new(
				A(0.35f, -0.40f, 0.90f), A(0.25f, -0.45f, 0.85f), A(-0.25f, -0.85f, 0.45f),
				A(0.35f, -0.40f, 0.90f), A(0.15f, -0.55f, 0.80f), A(-0.30f, -0.85f, 0.35f), A(-0.80f, -1.00f, -0.50f)),
			["Jas"] = new(
				A(-0.10f, -0.75f, 0.65f), A(0.40f, -0.35f, 0.90f), A(-0.30f, -0.85f, 0.40f),
				A(0.30f, -0.45f, 0.85f), A(-0.25f, -0.85f, 0.50f), A(-0.25f, -0.85f, 0.40f), A(-0.80f, -1.00f, -0.50f)),
			["Leo"] = new(
				A(-0.15f, -0.80f, 0.65f), A(0.30f, -0.45f, 0.85f), A(-0.25f, -0.85f, 0.45f),
				A(0.35f, -0.40f, 0.90f), A(-0.30f, -0.85f, 0.50f), A(-0.45f, -0.95f, 0.25f), A(-0.80f, -1.00f, -0.50f)),
			["Evelyn"] = new(
				A(0.30f, -0.45f, 0.85f), A(0.55f, -0.20f, 0.95f), A(-0.40f, -0.95f, 0.30f),
				A(0.30f, -0.45f, 0.85f), A(0.25f, -0.45f, 0.85f), A(-0.20f, -0.80f, 0.45f), A(-0.35f, -0.90f, 0.30f)),
			["George"] = new(
				A(-0.30f, -0.85f, 0.45f), A(-0.25f, -0.80f, 0.45f), A(0.30f, -0.40f, 0.85f),
				A(0.35f, -0.40f, 0.90f), A(0.05f, -0.65f, 0.70f), A(-0.15f, -0.80f, 0.50f), A(-0.40f, -0.90f, 0.25f)),
			["Pam"] = new(
				A(0.15f, -0.55f, 0.80f), A(0.05f, -0.65f, 0.75f), A(0.15f, -0.55f, 0.80f),
				A(0.30f, -0.45f, 0.85f), A(0.30f, -0.45f, 0.85f), A(-0.20f, -0.80f, 0.45f), A(-0.20f, -0.80f, 0.45f)),
			["Sandy"] = new(
				A(0.35f, -0.40f, 0.90f), A(0.35f, -0.40f, 0.90f), A(-0.25f, -0.85f, 0.45f),
				A(0.15f, -0.55f, 0.80f), A(0.35f, -0.40f, 0.90f), A(0.25f, -0.35f, 0.80f), A(0.10f, -0.60f, 0.75f)),
			["Qi"] = new(
				A(-0.45f, -0.95f, 0.25f), A(-0.10f, -0.75f, 0.50f), A(-0.10f, -0.75f, 0.55f),
				A(-0.10f, -0.75f, 0.55f), A(0.45f, -0.25f, 0.95f), A(0.10f, -0.60f, 0.70f), A(-0.60f, -0.95f, 0.10f)),
			["Krobus"] = new(
				A(-0.15f, -0.80f, 0.65f), A(0.40f, -0.35f, 0.90f), A(-0.30f, -0.85f, 0.40f),
				A(0.35f, -0.40f, 0.90f), A(-0.40f, -0.90f, 0.35f), A(-0.45f, -0.95f, 0.20f), A(-0.45f, -0.95f, 0.25f)),
			["Dwarf"] = new(
				A(-0.20f, -0.80f, 0.55f), A(-0.05f, -0.70f, 0.65f), A(0.15f, -0.55f, 0.80f),
				A(0.25f, -0.50f, 0.85f), A(0.10f, -0.60f, 0.75f), A(0.05f, -0.60f, 0.65f), A(-0.55f, -0.95f, 0.15f)),
			["Wizard"] = new(
				A(-0.35f, -0.90f, 0.40f), A(-0.05f, -0.70f, 0.65f), A(0.10f, -0.60f, 0.75f),
				A(0.15f, -0.55f, 0.80f), A(0.25f, -0.45f, 0.85f), A(0.15f, -0.50f, 0.75f), A(-0.30f, -0.85f, 0.40f)),
		};

		return map;
	}
}
