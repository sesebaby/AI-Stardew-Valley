using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using AISV.Core.Storage;

namespace AISV.Core.Social.Conflicts;

public static class ConflictStages
{
	public const string ColdWar = "cold_war";

	public const string Quarrel = "quarrel";

	public const string Brawl = "brawl";

	public const string Resolved = "resolved";
}

public static class InterventionKinds
{
	public const string Mediate = "mediate";

	public const string SideA = "side_a";

	public const string SideB = "side_b";

	public const string Watch = "watch";
}

/// <summary>两位村民之间的一次冲突事件（冷战、争吵或斗殴）。</summary>
public sealed class NpcConflictRecord
{
	public string Id { get; set; } = "";

	public string NpcA { get; set; } = "";

	public string NpcB { get; set; } = "";

	public string Stage { get; set; } = ConflictStages.ColdWar;

	public string Reason { get; set; } = "";

	public string Location { get; set; } = "";

	public int TileX { get; set; }

	public int TileY { get; set; }

	public int StartedDay { get; set; }

	public int StartedTime { get; set; }

	public float Intensity { get; set; }

	public bool FromMarriage { get; set; }

	public string BystanderReaction { get; set; } = "";

	public string InterventionOutcome { get; set; } = "";

	public string IntervenedKind { get; set; } = "";

	public int ResolvedDay { get; set; } = -1;

	[JsonIgnore]
	public bool IsActive => !string.Equals(Stage, ConflictStages.Resolved, StringComparison.OrdinalIgnoreCase);

	public bool Involves(string? npc) =>
		!string.IsNullOrWhiteSpace(npc)
		&& (string.Equals(NpcA, npc.Trim(), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(NpcB, npc.Trim(), StringComparison.OrdinalIgnoreCase));

	public bool InvolvesPair(string? a, string? b) =>
		!string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
		&& !string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)
		&& Involves(a) && Involves(b);
}

/// <summary>小镇冲突与斗殴存档账本（town/conflicts.json）。</summary>
public sealed class TownConflictBook
{
	public const string Path = "town/conflicts.json";

	public static readonly DocumentType<TownConflictBook> Doc = new("小镇冲突与斗殴", 1, () => new TownConflictBook());

	public List<NpcConflictRecord> Active { get; set; } = new List<NpcConflictRecord>();

	public List<NpcConflictRecord> History { get; set; } = new List<NpcConflictRecord>();

	public int LastSpawnDay { get; set; } = -1;

	public int NextSeq { get; set; } = 1;

	public bool HasActivePair(string? a, string? b) =>
		Active.Any(r => r != null && r.IsActive && r.InvolvesPair(a, b));

	public bool HasColdWarPair(string? a, string? b) =>
		Active.Any(r => r != null && string.Equals(r.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase) && r.InvolvesPair(a, b));
}

/// <summary>小镇编年史里的一条大事记（心愿 / 恋爱 / 冲突）。</summary>
public sealed class LifeChronicleItem
{
	/// <summary>"wish" / "romance" / "conflict"。</summary>
	public string Kind { get; set; } = "";

	public int Day { get; set; }

	public string Title { get; set; } = "";

	public string Summary { get; set; } = "";

	public string NpcA { get; set; } = "";

	public string NpcB { get; set; } = "";

	public bool Highlight { get; set; }

	public string RefId { get; set; } = "";
}
