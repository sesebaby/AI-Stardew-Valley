using System;
using System.Collections.Generic;
using AISV.Core.Text;

namespace AISV.Core.Companions;

/// <summary>独立冒险家野外偶遇的场景分类。</summary>
public enum EncounterLocationKind
{
	None = 0,
	MineShaft = 1,
	SkullCavern = 2,
	VolcanoDungeon = 3,
	Woods = 4,
	Forest = 5
}

/// <summary>冒险家探险背包里的单件战利品分享项。</summary>
public sealed record EncounterLootOffer(string QualifiedItemId, int Stack, int Price, bool Free);

/// <summary>一次冒险家偶遇判定的结构化结果。</summary>
public sealed record EncounterDecision(bool ShouldSpawn, EncounterLocationKind LocationKind, int ChancePercent, string Reason);

/// <summary>
/// 独立冒险家（矿洞 / 头骨山洞 / 火山地牢 / 秘密森林 / 煤矿森林）偶遇的纯 Core 确定性规则：
/// 场景判定、触发率与每日防重、按场景深度生成真实 SDV 1.6 战利品（>= 4 心免费分享，否则半价转让 >= 25g）以及冒泡台词。
/// </summary>
public static class AdventurerEncounterRules
{
	private const int QuarryMineLevel = 77377;

	private readonly record struct LootEntry(string QualifiedItemId, int MinStack, int MaxStack, int HalfUnitPrice);

	private static readonly LootEntry[] ShallowMineLoot =
	{
		new("(O)378", 4, 8, 12),   // 铜矿石
		new("(O)535", 1, 3, 35),   // 晶洞
		new("(O)380", 2, 4, 25),   // 铁矿石
		new("(O)420", 1, 2, 38),   // 红蘑菇
		new("(O)60", 1, 1, 125)    // 绿宝石
	};

	private static readonly LootEntry[] MidMineLoot =
	{
		new("(O)380", 3, 6, 25),   // 铁矿石
		new("(O)384", 1, 3, 45),   // 金矿石
		new("(O)535", 2, 3, 35),   // 晶洞
		new("(O)60", 1, 1, 125),   // 绿宝石
		new("(O)64", 1, 1, 125),   // 红宝石
		new("(O)420", 1, 2, 38),   // 红蘑菇
		new("(O)773", 1, 1, 250)   // 生命药水
	};

	private static readonly LootEntry[] DeepMineLoot =
	{
		new("(O)384", 2, 5, 45),   // 金矿石
		new("(O)749", 1, 2, 100),  // 万象晶洞
		new("(O)64", 1, 1, 125),   // 红宝石
		new("(O)60", 1, 1, 125),   // 绿宝石
		new("(O)773", 1, 1, 250),  // 生命药水
		new("(O)422", 1, 2, 125),  // 紫蘑菇
		new("(O)72", 1, 1, 375)    // 钻石
	};

	private static readonly LootEntry[] SkullCavernLoot =
	{
		new("(O)386", 2, 4, 150),  // 铱矿石
		new("(O)749", 2, 3, 100),  // 万象晶洞
		new("(O)72", 1, 1, 375),   // 钻石
		new("(O)773", 1, 1, 250),  // 生命药水
		new("(O)384", 3, 6, 45),   // 金矿石
		new("(O)64", 1, 1, 125)    // 红宝石
	};

	private static readonly LootEntry[] VolcanoLoot =
	{
		new("(O)386", 1, 3, 150),  // 铱矿石
		new("(O)384", 3, 6, 45),   // 金矿石
		new("(O)749", 1, 3, 100),  // 万象晶洞
		new("(O)773", 1, 1, 250),  // 生命药水
		new("(O)64", 1, 1, 125),   // 红宝石
		new("(O)72", 1, 1, 375)    // 钻石
	};

	private static readonly LootEntry[] WoodsLoot =
	{
		new("(O)709", 3, 6, 20),   // 硬木
		new("(O)422", 1, 2, 125),  // 紫蘑菇
		new("(O)420", 2, 3, 38),   // 红蘑菇
		new("(O)773", 1, 1, 250),  // 生命药水
		new("(O)60", 1, 1, 125)    // 绿宝石
	};

	private static readonly LootEntry[] ForestLoot =
	{
		new("(O)709", 2, 4, 20),   // 硬木
		new("(O)420", 2, 4, 38),   // 红蘑菇
		new("(O)535", 1, 2, 35),   // 晶洞
		new("(O)378", 3, 5, 12),   // 铜矿石
		new("(O)422", 1, 1, 125)   // 紫蘑菇
	};

	/// <summary>识别地点是否属于冒险家偶遇场景：普通矿洞 >= 5 层、头骨山洞 >= 121 层、火山地牢、秘密森林、煤矿森林。</summary>
	public static EncounterLocationKind ClassifyLocation(string? locName, int mineLevel)
	{
		string name = (locName ?? "").Trim();
		if (name.Length == 0)
		{
			return EncounterLocationKind.None;
		}
		if (name.Equals("Woods", StringComparison.OrdinalIgnoreCase))
		{
			return EncounterLocationKind.Woods;
		}
		if (name.Equals("Forest", StringComparison.OrdinalIgnoreCase))
		{
			return EncounterLocationKind.Forest;
		}
		if (name.Equals("SkullCavern", StringComparison.OrdinalIgnoreCase))
		{
			return EncounterLocationKind.SkullCavern;
		}
		if (name.StartsWith("VolcanoDungeon", StringComparison.OrdinalIgnoreCase))
		{
			return name.Equals("VolcanoDungeon0", StringComparison.OrdinalIgnoreCase)
				? EncounterLocationKind.None
				: EncounterLocationKind.VolcanoDungeon;
		}
		if (name.StartsWith("UndergroundMine", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("MineShaft", StringComparison.OrdinalIgnoreCase))
		{
			int level = mineLevel;
			if (level <= 0 && name.StartsWith("UndergroundMine", StringComparison.OrdinalIgnoreCase) && name.Length > 15)
			{
				int.TryParse(name.Substring(15), out level);
			}
			if (level == QuarryMineLevel)
			{
				return EncounterLocationKind.MineShaft;
			}
			if (level >= 121)
			{
				return EncounterLocationKind.SkullCavern;
			}
			if (level >= 5)
			{
				return EncounterLocationKind.MineShaft;
			}
		}
		return EncounterLocationKind.None;
	}

	/// <summary>各地点的偶遇触发概率（%）：矿洞/头骨洞/火山 35%、秘密森林 45%、煤矿森林 25%。</summary>
	public static int TriggerChancePercent(EncounterLocationKind kind) => kind switch
	{
		EncounterLocationKind.MineShaft => 35,
		EncounterLocationKind.SkullCavern => 35,
		EncounterLocationKind.VolcanoDungeon => 35,
		EncounterLocationKind.Woods => 45,
		EncounterLocationKind.Forest => 25,
		_ => 0
	};

	/// <summary>返回完整偶遇评估决策（含原因与概率）。</summary>
	public static EncounterDecision EvaluateEncounter(
		EncounterLocationKind kind,
		int daySeed,
		string? npcId,
		bool alreadyEncounteredToday,
		bool hasActiveEncounter)
	{
		int chance = TriggerChancePercent(kind);
		if (kind == EncounterLocationKind.None || chance <= 0)
		{
			return new EncounterDecision(false, EncounterLocationKind.None, 0, "unsupported_location");
		}
		if (hasActiveEncounter)
		{
			return new EncounterDecision(false, kind, chance, "active_encounter");
		}
		if (alreadyEncounteredToday)
		{
			return new EncounterDecision(false, kind, chance, "daily_cooldown");
		}
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return new EncounterDecision(false, kind, chance, "missing_npc");
		}
		ulong state = MixSeed(daySeed, (int)kind, npcId.Trim());
		int roll = (int)(NextUInt64(ref state) % 100UL);
		bool spawn = roll < chance;
		return new EncounterDecision(spawn, kind, chance, spawn ? "triggered" : "missed_roll");
	}

	/// <summary>确定性判定本次进图是否触发冒险家偶遇。</summary>
	public static bool ShouldTriggerEncounter(
		EncounterLocationKind kind,
		int daySeed,
		string npcId,
		bool alreadyEncounteredToday,
		bool hasActiveEncounter) =>
		EvaluateEncounter(kind, daySeed, npcId, alreadyEncounteredToday, hasActiveEncounter).ShouldSpawn;

	/// <summary>按地点类型、矿层深度与好感心数确定性生成 2～3 件真实 SDV 1.6 战利品；>= 4 心首次免费分享，否则半价转让（最低 25g）。</summary>
	public static IReadOnlyList<EncounterLootOffer> BuildEncounterLoot(
		EncounterLocationKind kind,
		int mineLevel,
		int hearts,
		int seed)
	{
		if (kind == EncounterLocationKind.None)
		{
			return Array.Empty<EncounterLootOffer>();
		}
		LootEntry[] pool = kind switch
		{
			EncounterLocationKind.SkullCavern => SkullCavernLoot,
			EncounterLocationKind.VolcanoDungeon => VolcanoLoot,
			EncounterLocationKind.Woods => WoodsLoot,
			EncounterLocationKind.Forest => ForestLoot,
			_ => mineLevel >= 80 ? DeepMineLoot : mineLevel >= 40 ? MidMineLoot : ShallowMineLoot
		};

		ulong state = MixSeed(seed, mineLevel * 13 + (int)kind, "encounter_loot");
		int count = Math.Min(pool.Length, 2 + (int)(NextUInt64(ref state) % 2UL));
		bool free = hearts >= 4;

		List<LootEntry> remaining = new List<LootEntry>(pool);
		List<EncounterLootOffer> offers = new List<EncounterLootOffer>(count);
		for (int i = 0; i < count && remaining.Count > 0; i++)
		{
			int pickIdx = (int)(NextUInt64(ref state) % (ulong)remaining.Count);
			LootEntry entry = remaining[pickIdx];
			remaining.RemoveAt(pickIdx);

			int span = Math.Max(1, entry.MaxStack - entry.MinStack + 1);
			int stack = entry.MinStack + (int)(NextUInt64(ref state) % (ulong)span);
			int price = free ? 0 : Math.Max(25, entry.HalfUnitPrice * stack);
			offers.Add(new EncounterLootOffer(entry.QualifiedItemId, stack, price, free));
		}
		return offers;
	}

	/// <summary>按场景与战斗状态挑选本地化冒泡台词。</summary>
	public static string PickAmbientLine(EncounterLocationKind kind, bool inCombat, int seed)
	{
		ulong state = MixSeed(seed, (int)kind * 7 + (inCombat ? 1 : 0), "adventurer_line");
		int v = (int)(NextUInt64(ref state) % 3UL);
		if (inCombat)
		{
			return v switch
			{
				0 => Tr.Get("adventurer.line.combat.0", "小心侧面，这只交给我来挡！"),
				1 => Tr.Get("adventurer.line.combat.1", "总算活动开筋骨了，看剑！"),
				_ => Tr.Get("adventurer.line.combat.2", "这些家伙真缠人，一起清掉吧。")
			};
		}
		return kind switch
		{
			EncounterLocationKind.SkullCavern => v switch
			{
				0 => Tr.Get("adventurer.line.skull.0", "沙漠洞窟底下全是铱矿味儿，别掉以轻心。"),
				1 => Tr.Get("adventurer.line.skull.1", "没想到你也下到这么深了，真巧啊。"),
				_ => Tr.Get("adventurer.line.skull.2", "补给还够吗？这边刚清出一小片落脚点。")
			},
			EncounterLocationKind.VolcanoDungeon => v switch
			{
				0 => Tr.Get("adventurer.line.volcano.0", "岩浆热气扑面而来，不过好货也都在深处。"),
				1 => Tr.Get("adventurer.line.volcano.1", "火山里机关多，走两步就得留意脚下。"),
				_ => Tr.Get("adventurer.line.volcano.2", "刚撬开几块好矿石，你要不要搭把手？")
			},
			EncounterLocationKind.Woods => v switch
			{
				0 => Tr.Get("adventurer.line.woods.0", "秘密森林里静悄悄的，正好顺路砍点硬木。"),
				1 => Tr.Get("adventurer.line.woods.1", "树影底下常藏着好蘑菇，别走太快。"),
				_ => Tr.Get("adventurer.line.woods.2", "这片林子的史莱姆总爱偷袭，幸好我盯着呢。")
			},
			EncounterLocationKind.Forest => v switch
			{
				0 => Tr.Get("adventurer.line.forest.0", "出来踩踩点、活动一下，山林风真舒坦。"),
				1 => Tr.Get("adventurer.line.forest.1", "顺着林边巡了一圈，捡到点实用小玩意。"),
				_ => Tr.Get("adventurer.line.forest.2", "今天打算去哪探险？缺搭档的话叫我一声。")
			},
			_ => v switch
			{
				0 => Tr.Get("adventurer.line.mine.0", "你也来下矿？这一层的石头听着挺空，说不定有好货。"),
				1 => Tr.Get("adventurer.line.mine.1", "前头怪刚被我赶开一点，过来歇口气吧。"),
				_ => Tr.Get("adventurer.line.mine.2", "矿灯照着前面还算清楚，要一起往下探吗？")
			}
		};
	}

	/// <summary>返回本地化场景名（供提示与 AI 聊天上下文使用）。</summary>
	public static string LocationLabel(EncounterLocationKind kind) => kind switch
	{
		EncounterLocationKind.SkullCavern => Tr.Get("adventurer.loc.skullCavern", "头骨山洞"),
		EncounterLocationKind.VolcanoDungeon => Tr.Get("adventurer.loc.volcano", "火山地牢"),
		EncounterLocationKind.Woods => Tr.Get("adventurer.loc.woods", "秘密森林"),
		EncounterLocationKind.Forest => Tr.Get("adventurer.loc.forest", "煤矿森林"),
		EncounterLocationKind.MineShaft => Tr.Get("adventurer.loc.mines", "矿洞"),
		_ => ""
	};

	private static ulong MixSeed(int seed, int salt, string text)
	{
		ulong h = 14695981039346656037UL ^ (ulong)(uint)seed ^ (ulong)(uint)salt * 0x9E3779B97F4A7C15UL;
		for (int i = 0; i < text.Length; i++)
		{
			h ^= char.ToLowerInvariant(text[i]);
			h *= 1099511628211UL;
		}
		return h == 0 ? 0x9E3779B97F4A7C15UL : h;
	}

	private static ulong NextUInt64(ref ulong state)
	{
		state += 0x9E3779B97F4A7C15UL;
		ulong z = state;
		z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
		z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
		return z ^ (z >> 31);
	}
}
