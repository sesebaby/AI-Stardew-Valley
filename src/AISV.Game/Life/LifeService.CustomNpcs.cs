using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Life;
using AISV.Core.Persona;
using AISV.Core.Social.Web;
using AISV.Game.Npcs;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.Game.Life;

/// <summary>自创 NPC（AISV_*）的人生心愿动态合成、读档回退与婚礼亲友观礼扩展。</summary>
public sealed partial class LifeService
{
	private const string CustomGoalPrefix = "custom_goal_";

	private static readonly string[] DefaultWeddingGuests =
	{
		"Gus", "Robin", "Pierre", "Marnie", "Emily", "Pam", "Caroline", "Evelyn"
	};

	/// <summary>将所有启用且成年的受管自创 NPC 合成心愿并入当前会话的 <see cref="Catalog"/>。</summary>
	public void RefreshCustomNpcGoals()
	{
		LifeCatalog catalog = Catalog;
		if (Game1.characterData == null)
		{
			return;
		}
		foreach ((string npcId, CharacterData data) in Game1.characterData)
		{
			if (string.IsNullOrWhiteSpace(npcId) || !IsEligibleCustomGoalNpc(npcId, data))
			{
				continue;
			}
			LifeGoalDef synthesized = SynthesizeGoalFromData(npcId, data);
			int idx = catalog.Goals.FindIndex(g => g != null && string.Equals(g.Id, synthesized.Id, StringComparison.OrdinalIgnoreCase));
			if (idx >= 0)
			{
				catalog.Goals[idx] = synthesized;
			}
			else
			{
				catalog.Goals.Add(synthesized);
			}
		}
	}

	/// <summary>解析心愿定义；若是自创 NPC 的 <c>custom_goal_*</c> 且尚未并入目录，则即时合成回退，杜绝读档被强弃。</summary>
	private LifeGoalDef? ResolveGoalDef(string? goalId, string? npcFallback = null)
	{
		if (string.IsNullOrWhiteSpace(goalId))
		{
			return null;
		}
		string trimmed = goalId.Trim();
		if (Catalog.Get(trimmed) is LifeGoalDef found)
		{
			return found;
		}
		if (!trimmed.StartsWith(CustomGoalPrefix, StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		string npcId = !string.IsNullOrWhiteSpace(npcFallback)
			? npcFallback.Trim()
			: trimmed[CustomGoalPrefix.Length..].Trim();
		if (npcId.Length == 0)
		{
			return null;
		}
		CharacterData? data = Game1.characterData != null && Game1.characterData.TryGetValue(npcId, out CharacterData? cd) ? cd : null;
		LifeGoalDef synthesized = data != null
			? SynthesizeGoalFromData(npcId, data)
			: LifeRules.SynthesizeCustomGoal(npcId, Display(npcId), null, null, null);
		Catalog.Goals.Add(synthesized);
		return synthesized;
	}

	/// <summary>婚礼观礼嘉宾：优先挑选新人亲友（FriendsAndFamily）与社交网熟人，再由原版宾客补足至 3 位。</summary>
	private List<string> SelectWeddingGuests(Couple c, string officiant)
	{
		List<string> ordered = new List<string>();
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { officiant, c.A, c.B };

		void AddIfEligible(string? candidate)
		{
			if (string.IsNullOrWhiteSpace(candidate) || ordered.Count >= 3)
			{
				return;
			}
			string name = candidate.Trim();
			if (!seen.Add(name))
			{
				return;
			}
			if (Game1.getCharacterFromName(name) is NPC npc && npc.IsVillager && !NpcBusy.IsStandIn(npc) && !npc.IsInvisible && _npcs.IsEnabled(npc))
			{
				ordered.Add(npc.Name);
			}
		}

		// 1. 新人双方的显式亲友（FriendsAndFamily）
		if (Game1.characterData != null)
		{
			foreach (string spouse in new[] { c.A, c.B })
			{
				if (Game1.characterData.TryGetValue(spouse, out CharacterData? cd) && cd?.FriendsAndFamily != null)
				{
					foreach (string rel in cd.FriendsAndFamily.Keys)
					{
						AddIfEligible(rel);
					}
				}
			}
		}

		// 2. 社交网中与新人最亲近的朋友
		var friends = _social.Web.Edges
			.Where(e => e.Encounters > 0 && e.Friction < BondLines.TenseTension
				&& (c.Has(e.First) || c.Has(e.Second)))
			.Select(e => (Name: c.Has(e.First) ? e.Second : e.First, Score: e.Closeness + e.Liking + e.Trust))
			.OrderByDescending(x => x.Score);
		foreach ((string friend, _) in friends)
		{
			AddIfEligible(friend);
		}

		// 3. 原版常驻观礼嘉宾兜底补齐
		foreach (string fallback in DefaultWeddingGuests)
		{
			AddIfEligible(fallback);
		}
		return ordered;
	}

	private bool IsEligibleCustomGoalNpc(string npcId, CharacterData? data)
	{
		if (data?.CustomFields == null || !IsManagedCustomFields(data.CustomFields))
		{
			return false;
		}
		if (!_npcs.IsEnabled(npcId))
		{
			return false;
		}
		NPC? live = Game1.getCharacterFromName(npcId);
		int? age = live?.Age ?? (data.Age == NpcAge.Child ? ChildSafety.AgeChild : data.Age == NpcAge.Teen ? ChildSafety.AgeTeen : ChildSafety.AgeAdult);
		if (ChildSafety.IsChild(npcId, age))
		{
			return false;
		}
		return live == null || (!NpcBusy.IsStandIn(live) && live.IsVillager);
	}

	private LifeGoalDef SynthesizeGoalFromData(string npcId, CharacterData data)
	{
		Dictionary<string, string>? fields = data.CustomFields;
		string occupation = ReadCustomField(fields, "Occupation");
		string traits = ReadCustomField(fields, "Traits");
		if (traits.Length == 0)
		{
			traits = ReadCustomField(fields, "SocialTags");
		}
		string homeRegion = data.HomeRegion.ToString();
		if (data.Home != null && data.Home.Count > 0 && !string.IsNullOrWhiteSpace(data.Home[0].Location))
		{
			homeRegion = data.Home[0].Location;
		}
		return LifeRules.SynthesizeCustomGoal(npcId, Display(npcId), occupation, traits, homeRegion);
	}

	private static bool IsManagedCustomFields(Dictionary<string, string>? fields)
	{
		if (fields == null || !fields.TryGetValue(PersonaResolver.OwnPrefix + "Managed", out string? own))
		{
			return false;
		}
		string value = own?.Trim() ?? "";
		return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1";
	}

	private static string ReadCustomField(Dictionary<string, string>? fields, string key) =>
		fields != null && fields.TryGetValue(PersonaResolver.OwnPrefix + key, out string? value) ? value?.Trim() ?? "" : "";
}
