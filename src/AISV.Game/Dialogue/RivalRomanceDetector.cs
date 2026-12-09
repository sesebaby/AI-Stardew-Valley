using System;
using System.Collections.Generic;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using StardewValley;

namespace AISV.Game.Dialogue;

/// <summary>
/// 联机浪漫修罗场检测：当另一位农夫也与当前玩家正在追求/约会/已婚的同一位可攻略村民关系亲密时，
/// 生成一句温和的角色扮演三角关系提示，供对话上下文自然带出醋意或微妙气氛。
/// </summary>
public static class RivalRomanceDetector
{
	/// <summary>单人 QA 调试用覆盖表（NPC 内部名 -> 情敌农夫名）。</summary>
	public static readonly Dictionary<string, string> DemoRivals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>检测是否存在同追一位村民的联机情敌，存在则返回一句 RP 提示，否则返回空字符串。</summary>
	public static string DescribeRivalry(Farmer? current, NPC? npc, bool enabled, string? personality = null)
	{
		if (!enabled || current == null || npc == null || string.IsNullOrWhiteSpace(npc.Name))
		{
			return "";
		}
		if (!ChildSafety.AgeAllowsRomance(npc.Name, npc.Age, npc.datable.Value)
			|| ChildSafety.IsChildCoded(npc.Name, npc.Age, personality)
			|| string.Equals(npc.Name, "Krobus", StringComparison.OrdinalIgnoreCase))
		{
			return "";
		}
		if (!current.friendshipData.TryGetValue(npc.Name, out Friendship? myFriendship) || myFriendship.RoommateMarriage)
		{
			return "";
		}

		bool currentPartner = myFriendship.IsDating() || myFriendship.IsEngaged() || myFriendship.IsMarried();
		int currentHearts = myFriendship.Points / 250;
		bool currentCourting = currentPartner || (npc.datable.Value && currentHearts >= 6);
		if (!currentCourting)
		{
			return "";
		}

		string? rivalName = FindRivalName(current, npc);
		if (string.IsNullOrWhiteSpace(rivalName))
		{
			return "";
		}

		string npcDisplay = SanitizeInlineName(string.IsNullOrWhiteSpace(npc.displayName) ? npc.Name : npc.displayName);
		return $"你隐约察觉 {rivalName} 最近也对 {npcDisplay} 格外上心，两人之间气氛有些微妙。";
	}

	private static string? FindRivalName(Farmer current, NPC npc)
	{
		if (DemoRivals.TryGetValue(npc.Name, out string? demoRival) && !string.IsNullOrWhiteSpace(demoRival))
		{
			string cleanDemo = SanitizeInlineName(demoRival);
			return cleanDemo.Length > 0 ? cleanDemo : null;
		}

		IEnumerable<Farmer>? farmers = Game1.getAllFarmers();
		if (farmers == null)
		{
			return null;
		}
		foreach (Farmer other in farmers)
		{
			if (other == null || other.UniqueMultiplayerID == current.UniqueMultiplayerID)
			{
				continue;
			}
			if (!other.friendshipData.TryGetValue(npc.Name, out Friendship? otherFriendship) || otherFriendship.RoommateMarriage)
			{
				continue;
			}
			bool otherPartner = otherFriendship.IsDating() || otherFriendship.IsEngaged() || otherFriendship.IsMarried();
			int otherHearts = otherFriendship.Points / 250;
			if (otherPartner || (npc.datable.Value && otherHearts >= 8))
			{
				string raw = string.IsNullOrWhiteSpace(other.Name) ? other.UniqueMultiplayerID.ToString() : other.Name;
				string clean = SanitizeInlineName(raw);
				return clean.Length > 0 ? clean : other.UniqueMultiplayerID.ToString();
			}
		}
		return null;
	}

	private static string SanitizeInlineName(string? raw) =>
		PromptText.Sanitize(raw, 40).Replace('\r', ' ').Replace('\n', ' ').Trim();
}
