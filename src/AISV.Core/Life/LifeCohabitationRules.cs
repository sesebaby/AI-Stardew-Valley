using System;
using System.Collections.Generic;

namespace AISV.Core.Life;

/// <summary>婚后同居方案：共同住处、搬入的一方与室内安全落脚格。</summary>
public sealed record SharedHomePlan(string SharedHome, string MoverNpc, int HomeX, int HomeY);

/// <summary>婚后同居选址、婚姻和谐度与冷战/和好演化规则。</summary>
public static class LifeCohabitationRules
{
	private sealed record HomeSpec(string Location, int Priority, int X, int Y);

	private static readonly HomeSpec FallbackHome = new HomeSpec("Saloon", 0, 16, 20);

	private static readonly IReadOnlyDictionary<string, HomeSpec> Homes = new Dictionary<string, HomeSpec>(StringComparer.OrdinalIgnoreCase)
	{
		// 独立住宅 / 宽敞单户居所（优先作为婚后共同居所）
		["Elliott"] = new HomeSpec("ElliottHouse", 3, 2, 6),
		["Leah"] = new HomeSpec("LeahHouse", 3, 5, 7),
		["Haley"] = new HomeSpec("HaleyHouse", 3, 19, 16),
		["Emily"] = new HomeSpec("HaleyHouse", 3, 19, 16),
		["Harvey"] = new HomeSpec("HarveyRoom", 3, 4, 6),
		["Lewis"] = new HomeSpec("ManorHouse", 3, 8, 6),
		["Wizard"] = new HomeSpec("WizardHouse", 3, 3, 17),
		["Willy"] = new HomeSpec("FishShop", 3, 4, 7),
		["Sandy"] = new HomeSpec("SandyHouse", 3, 2, 6),

		// 家庭主屋 / 店铺居所
		["Marnie"] = new HomeSpec("AnimalShop", 2, 17, 15),
		["Gus"] = new HomeSpec("Saloon", 2, 16, 20),
		["Clint"] = new HomeSpec("Blacksmith", 2, 8, 13),
		["Robin"] = new HomeSpec("ScienceHouse", 2, 22, 20),
		["Demetrius"] = new HomeSpec("ScienceHouse", 2, 22, 20),
		["Pierre"] = new HomeSpec("SeedShop", 2, 12, 23),
		["Caroline"] = new HomeSpec("SeedShop", 2, 12, 23),
		["Jodi"] = new HomeSpec("SamHouse", 2, 6, 6),
		["Kent"] = new HomeSpec("SamHouse", 2, 6, 6),
		["Evelyn"] = new HomeSpec("JoshHouse", 2, 8, 20),
		["George"] = new HomeSpec("JoshHouse", 2, 8, 20),
		["Pam"] = new HomeSpec("Trailer", 2, 13, 7),
		["Gunther"] = new HomeSpec("ArchaeologyHouse", 2, 17, 10),
		["Krobus"] = new HomeSpec("Sewer", 2, 30, 18),

		// 与长辈同住的年轻村民或单间住处（伴侣若有独立居所则优先搬出）
		["Sebastian"] = new HomeSpec("SebastianRoom", 1, 6, 6),
		["Maru"] = new HomeSpec("ScienceHouse", 1, 9, 6),
		["Sam"] = new HomeSpec("SamHouse", 1, 17, 16),
		["Abigail"] = new HomeSpec("SeedShop", 1, 11, 21),
		["Alex"] = new HomeSpec("JoshHouse", 1, 14, 6),
		["Penny"] = new HomeSpec("Trailer", 1, 13, 7),
		["Shane"] = new HomeSpec("AnimalShop", 1, 24, 16),
		["Linus"] = new HomeSpec("Tent", 1, 3, 3),
		["Dwarf"] = new HomeSpec("Mine", 1, 43, 8),
		["Leo"] = new HomeSpec("Tent", 1, 3, 3)
	};

	/// <summary>为一对结婚村民确定性选出婚后共同住处、搬入者及室内安全站位。</summary>
	public static SharedHomePlan ChooseSharedHome(string npcA, string npcB)
	{
		HomeSpec aSpec = HomeOf(npcA);
		HomeSpec bSpec = HomeOf(npcB);
		bool aHosts = aSpec.Priority > bSpec.Priority
			|| (aSpec.Priority == bSpec.Priority && string.Compare(npcA, npcB, StringComparison.OrdinalIgnoreCase) <= 0);
		HomeSpec chosen = aHosts ? aSpec : bSpec;
		string mover = aHosts ? (npcB ?? "") : (npcA ?? "");
		return new SharedHomePlan(chosen.Location, mover, chosen.X, chosen.Y);
	}

	/// <summary>结婚后自动补齐同居房屋、搬入方与入住日期；尚未结婚或已配置时返回 false。</summary>
	public static bool EnsureCohabitation(Couple couple, int today)
	{
		if (couple == null || !string.Equals(couple.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		bool changed = false;
		SharedHomePlan plan = ChooseSharedHome(couple.A, couple.B);
		if (string.IsNullOrWhiteSpace(couple.SharedHome))
		{
			couple.SharedHome = plan.SharedHome;
			changed = true;
		}
		if (string.IsNullOrWhiteSpace(couple.MoverNpc))
		{
			couple.MoverNpc = plan.MoverNpc;
			changed = true;
		}
		if (couple.MovedInDay < 0)
		{
			couple.MovedInDay = today;
			changed = true;
		}
		return changed;
	}

	/// <summary>按当前关系紧张度推进婚后和谐度（0..100）、冷战触发与冷战天数累积。</summary>
	public static bool TickMarriageEcology(Couple couple, float strain, int today, double roll)
	{
		if (couple == null || !string.Equals(couple.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (float.IsNaN(strain) || float.IsInfinity(strain))
		{
			strain = 0f;
		}
		float s = Math.Clamp(strain, 0f, 1f);
		int delta = s >= 0.60f
			? -(int)Math.Round(8f + (s - 0.60f) * 20f)
			: s >= 0.40f
				? -3
				: couple.MarriageColdWar
					? 2
					: (int)Math.Round(4f + (0.40f - s) * 10f);
		couple.HarmonyScore = Math.Clamp(couple.HarmonyScore + delta, 0, 100);

		if (!couple.MarriageColdWar)
		{
			if (couple.ColdWarDays < 0)
			{
				couple.ColdWarDays = 0;
			}
			if ((s >= 0.60f && (roll < 0.50 || couple.HarmonyScore <= 45))
				|| (s >= 0.45f && couple.HarmonyScore <= 25))
			{
				couple.MarriageColdWar = true;
				couple.ColdWarDays = Math.Max(1, couple.ColdWarDays);
				return true;
			}
			return false;
		}

		couple.ColdWarDays = Math.Max(1, couple.ColdWarDays + 1);
		if (s < 0.20f && couple.HarmonyScore >= 70 && roll < 0.40)
		{
			ReconcileMarriage(couple);
			return true;
		}
		return false;
	}

	/// <summary>结束婚后冷战并恢复一段和谐度。</summary>
	public static bool ReconcileMarriage(Couple couple)
	{
		if (couple == null || !string.Equals(couple.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		couple.MarriageColdWar = false;
		couple.ColdWarDays = 0;
		couple.HarmonyScore = Math.Clamp(Math.Max(couple.HarmonyScore + 15, 55), 0, 100);
		return true;
	}

	private static HomeSpec HomeOf(string npc) => !string.IsNullOrWhiteSpace(npc) && Homes.TryGetValue(npc, out HomeSpec? h) ? h : FallbackHome;
}
