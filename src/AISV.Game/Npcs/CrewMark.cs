using System.Linq;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Npcs;

/// <summary>
/// 村民身上的“正跟着农夫”记号：我们自己的同伴（modData 里记着带他的农夫），也认装了 The Stardew Squad 时它带走的人，免得两边抢人。
/// </summary>
public static class CrewMark
{
	public const string LeaderKey = "AIStardewValley/CrewLeader";

	/// <summary>The Stardew Squad 的记号（玩家另外装了它时）。</summary>
	public const string SquadKey = "TheStardewSquad/RecruiterId";

	public static bool IsControlled(NPC? npc) => npc != null && (npc.modData.ContainsKey(LeaderKey) || npc.modData.ContainsKey(SquadKey));

	/// <summary>是不是我们自己带着的（Squad 带走的不算）。</summary>
	public static bool IsOurs(NPC? npc) => npc != null && npc.modData.ContainsKey(LeaderKey);

	public static void Mark(NPC npc, long farmer) => npc.modData[LeaderKey] = farmer.ToString();

	public static void Unmark(NPC npc) => npc.modData.Remove(LeaderKey);

	public static bool IsControlled(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName) || !Context.IsWorldReady)
		{
			return false;
		}
		try
		{
			NPC? here = Game1.currentLocation?.characters.FirstOrDefault(c => string.Equals(c.Name, npcName, System.StringComparison.OrdinalIgnoreCase));
			return IsControlled(here ?? Game1.getCharacterFromName(npcName));
		}
		catch
		{
			return false;
		}
	}
}
