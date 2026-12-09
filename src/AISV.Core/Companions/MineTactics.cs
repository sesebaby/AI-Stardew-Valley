using System;
using System.Collections.Generic;

namespace AISV.Core.Companions;

/// <summary>下矿四象限战术指令。</summary>
public enum TacticOrder
{
	None = 0,
	Heal = 1,
	Focus = 2,
	Guard = 3,
	Retreat = 4
}

/// <summary>下矿战术覆盖态：生效 15 秒（900 tick @ 60fps），过期自动归回 None。</summary>
public sealed class TacticState
{
	/// <summary>战术态持续时长（15 秒 @ 60fps）。</summary>
	public const int DurationTicks = 900;

	public TacticOrder Order { get; private set; }

	public int SetAtTick { get; private set; }

	public int ExpiresAtTick { get; private set; }

	public void Set(TacticOrder order, int nowTick)
	{
		if (order == TacticOrder.None)
		{
			Clear();
			return;
		}
		Order = order;
		SetAtTick = nowTick;
		ExpiresAtTick = nowTick + DurationTicks;
	}

	public TacticOrder Active(int nowTick) =>
		Order == TacticOrder.None || nowTick >= ExpiresAtTick ? TacticOrder.None : Order;

	/// <summary>剩余时间比例 [0, 1]，供战术倒计时条绘制。</summary>
	public float RemainingFraction(int nowTick)
	{
		if (Order == TacticOrder.None || nowTick >= ExpiresAtTick)
		{
			return 0f;
		}
		int span = ExpiresAtTick - SetAtTick;
		if (span <= 0)
		{
			return 0f;
		}
		return Math.Clamp((float)(ExpiresAtTick - nowTick) / span, 0f, 1f);
	}

	public void Clear()
	{
		Order = TacticOrder.None;
		SetAtTick = 0;
		ExpiresAtTick = 0;
	}
}

/// <summary>下矿与战斗纯数值规则：伤害缩放、镐级门槛、矿脉与稀有掉落识别、大怪识别、回血量。</summary>
public static class MineTacticRules
{
	private const float BaseCritChance = 0.04f;
	private const float BaseCritMult = 3.0f;
	private const int DefaultCooldownTicks = 48;
	private const float DefaultKnockback = 1.0f;

	private static readonly HashSet<string> SteelPickaxeNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"46", "764", "VolcanoGoldNode", "95",
		"2", "4", "6", "8", "10", "12", "14"
	};

	private static readonly HashSet<string> CopperPickaxeNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"290", "850"
	};

	private static readonly HashSet<string> OreOrGemNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		// 铱矿、神秘石、放射性矿、金矿、铁矿、铜矿
		"765", "46", "95", "764", "VolcanoGoldNode", "290", "850", "751", "849",
		// 宝石节点（含随机宝石矿脉 44）
		"2", "4", "6", "8", "10", "12", "14", "44",
		// 煤炭节点
		"BasicCoalNode0", "BasicCoalNode1", "VolcanoCoalNode0", "VolcanoCoalNode1",
		// 晶洞、骨化石、万象晶洞、火山灰晶石
		"75", "76", "77", "816", "817", "819", "843", "844"
	};

	private static readonly HashSet<string> RareMineItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"(O)74", "74",
		"(O)72", "72",
		"(O)386", "386",
		"(O)896", "896",
		"(BC)272", "272"
	};

	private static readonly string[] BigMonsterKeywords =
	{
		"Serpent",
		"Iridium Bat",
		"Lava Bat",
		"Mummy",
		"Pepper Rex",
		"Magma Sprite",
		"Magma Sparker",
		"Lava Lurk",
		"Squid Kid"
	};

	/// <summary>按农夫战斗等级、主武器面板、战斗职业与当前战术计算同伴攻击面板。</summary>
	public static (int Min, int Max, float CritChance, float CritMult, float Knockback, int CooldownTicks) CombatStats(
		int combatLevel,
		int weaponMin,
		int weaponMax,
		bool fighter,
		bool brute,
		bool scout,
		bool desperado,
		TacticOrder tactic)
	{
		int lv = Math.Max(0, combatLevel);
		int wMin = Math.Max(0, weaponMin);
		int wMax = Math.Max(wMin, weaponMax);

		int baseMin = Math.Max(4 + lv * 5, (int)Math.Round(wMin * 0.60));
		int baseMax = Math.Max(10 + lv * 11, (int)Math.Round(wMax * 0.72));
		if (baseMax < baseMin + 2)
		{
			baseMax = baseMin + 2;
		}

		double dmgMult = 1.0;
		if (fighter)
		{
			dmgMult *= 1.1;
		}
		if (brute)
		{
			dmgMult *= 1.15;
		}

		float knockback = DefaultKnockback;
		int cooldown = DefaultCooldownTicks;
		switch (tactic)
		{
			case TacticOrder.Focus:
				dmgMult *= 1.15;
				cooldown = 42;
				knockback = 0.9f;
				break;
			case TacticOrder.Guard:
				knockback = 1.6f;
				cooldown = DefaultCooldownTicks;
				break;
			case TacticOrder.Heal:
			case TacticOrder.Retreat:
				dmgMult *= 0.9;
				cooldown = 54;
				break;
		}

		int min = Math.Max(1, (int)Math.Round(baseMin * dmgMult));
		int max = Math.Max(min + 2, (int)Math.Round(baseMax * dmgMult));
		float critChance = Math.Clamp(BaseCritChance * (scout ? 1.5f : 1.0f), 0f, 1f);
		float critMult = BaseCritMult * (desperado ? 2.0f : 1.0f);

		return (min, max, critChance, critMult, knockback, cooldown);
	}

	/// <summary>单次命中伤害结算（不再叠加引擎的 Fighter/Brute/Scout/Desperado 二次乘算）。</summary>
	public static int ResolveHitDamage(int rolledBase, bool isCrit, float critMult, int attackBuff)
	{
		int dmg = Math.Max(1, rolledBase);
		if (isCrit)
		{
			dmg = (int)(dmg * Math.Max(1f, critMult));
		}
		return Math.Max(1, dmg + Math.Max(0, attackBuff) * 3);
	}

	/// <summary>矿石/宝石节点所需的最低镐子等级（0 基础、1 铜、2 钢、3 金）。</summary>
	public static int RequiredPickaxeLevel(string? itemId)
	{
		string id = NormalizeObjectId(itemId);
		if (id.Length == 0)
		{
			return 0;
		}
		if (id.Equals("765", StringComparison.OrdinalIgnoreCase))
		{
			return 3;
		}
		if (SteelPickaxeNodes.Contains(id))
		{
			return 2;
		}
		if (CopperPickaxeNodes.Contains(id))
		{
			return 1;
		}
		return 0;
	}

	/// <summary>是不是高价值矿脉、宝石、煤炭、晶洞、火山灰晶石或卡利科蛋石（与普通杂石区分）。</summary>
	public static bool IsMineOreOrGem(string? itemId)
	{
		string id = NormalizeObjectId(itemId);
		if (id.Length == 0)
		{
			return false;
		}
		return OreOrGemNodes.Contains(id) || id.StartsWith("CalicoEggStone_", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>是不是五彩碎片、钻石、铱矿、银河之魂或自动抚摸机等稀有矿洞战利品。</summary>
	public static bool IsRareMineItem(string? qualifiedOrPlainId)
	{
		string id = (qualifiedOrPlainId ?? "").Trim();
		return id.Length > 0 && RareMineItems.Contains(id);
	}

	/// <summary>是不是值得重点播报的高危强敌（飞蛇、铱蝠/熔岩蝠、木乃伊、霸王龙、熔岩精灵/潜伏者、鱿鱼小子）。</summary>
	public static bool IsBigMonster(string? monsterName)
	{
		string name = (monsterName ?? "").Trim();
		if (name.Length == 0)
		{
			return false;
		}
		for (int i = 0; i < BigMonsterKeywords.Length; i++)
		{
			if (name.Contains(BigMonsterKeywords[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>同伴回血量：优先补血战术 25%、紧急自救 18%，下限 15、上限不超过最大生命值。</summary>
	public static int HealAmount(int maxHealth, TacticOrder tactic)
	{
		if (maxHealth <= 0)
		{
			return 0;
		}
		double ratio = tactic == TacticOrder.Heal ? 0.25 : 0.18;
		int amount = (int)Math.Round(maxHealth * ratio);
		return Math.Min(maxHealth, Math.Max(15, amount));
	}

	private static string NormalizeObjectId(string? itemId)
	{
		string id = (itemId ?? "").Trim();
		if (id.StartsWith("(O)", StringComparison.OrdinalIgnoreCase))
		{
			id = id.Substring(3).Trim();
		}
		return id;
	}
}
