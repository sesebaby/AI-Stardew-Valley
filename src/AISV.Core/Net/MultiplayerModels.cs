using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace AISV.Core.Net;

/// <summary>联机同步健康状态。</summary>
public enum SyncHealthLevel
{
	Gray = 0,
	Amber = 1,
	Green = 2
}

/// <summary>联机同步健康快照，供 HUD 与设置页状态卡渲染。</summary>
public sealed record SyncHealthSnapshot(
	SyncHealthLevel Level,
	string Label,
	string Detail,
	int PeerCount,
	int PendingRpcs,
	int LastSyncAgeSec);

/// <summary>农场帮手发往房主的对话/互动状态提案，由房主权威裁定后写盘同步。</summary>
public sealed class DialogueStateProposal
{
	private string _proposalId = "";
	private string _farmerName = "";
	private string _npcName = "";
	private string _kind = "talk";
	private string _emotion = "neutral";
	private string _summary = "";
	private string _personalityTrait = "";
	private string _keyMemory = "";

	public string ProposalId { get => _proposalId; set => _proposalId = value ?? ""; }

	public long FarmerId { get; set; }

	public string FarmerName { get => _farmerName; set => _farmerName = value ?? ""; }

	public string NpcName { get => _npcName; set => _npcName = value ?? ""; }

	/// <summary>"talk" / "text" / "proposal" / "outing" / "gift"</summary>
	public string Kind { get => _kind; set => _kind = value ?? ""; }

	public int Day { get; set; }

	public int MoodDelta { get; set; }

	public int FriendshipPoints { get; set; }

	public string Emotion { get => _emotion; set => _emotion = value ?? ""; }

	public string Summary { get => _summary; set => _summary = value ?? ""; }

	public bool KeepSecret { get; set; }

	public string PersonalityTrait { get => _personalityTrait; set => _personalityTrait = value ?? ""; }

	public float PersonalityDelta { get; set; }

	public string KeyMemory { get => _keyMemory; set => _keyMemory = value ?? ""; }

	public bool RomanceTarget { get; set; }
}

/// <summary>房主裁定状态提案后的回执。</summary>
public sealed record StateProposalAck(bool Accepted, string Reason, int AppliedMoodDelta, float AppliedPersonalityDelta);

/// <summary>房主裁定对话状态提案的确定性规则（去重、限频、裁剪、数值夹紧）。</summary>
public static class StateProposalRules
{
	public const int MaxMoodDelta = 12;

	public const float MaxPersonalityDelta = 0.15f;

	public const int MaxDailyProposalsPerPair = 6;

	public const int MaxSummaryChars = 160;

	public const int MaxHistoryEntries = 512;

	private static readonly ConditionalWeakTable<HashSet<string>, Queue<string>> FallbackSeenOrders = new ConditionalWeakTable<HashSet<string>, Queue<string>>();

	private static readonly ConditionalWeakTable<Dictionary<string, int>, Queue<string>> FallbackPairOrders = new ConditionalWeakTable<Dictionary<string, int>, Queue<string>>();

	public static StateProposalAck Arbitrate(
		DialogueStateProposal? p,
		HashSet<string> seenProposalIds,
		Dictionary<string, int> pairDailyCounts)
	{
		ArgumentNullException.ThrowIfNull(seenProposalIds);
		ArgumentNullException.ThrowIfNull(pairDailyCounts);
		Queue<string> seenOrder = FallbackSeenOrders.GetOrCreateValue(seenProposalIds);
		Queue<string> pairOrder = FallbackPairOrders.GetOrCreateValue(pairDailyCounts);
		return Arbitrate(p, seenProposalIds, pairDailyCounts, authoritativeToday: -1, seenOrder, pairOrder);
	}

	public static StateProposalAck Arbitrate(
		DialogueStateProposal? p,
		HashSet<string> seenProposalIds,
		Dictionary<string, int> pairDailyCounts,
		int authoritativeToday,
		Queue<string>? seenOrder = null,
		Queue<string>? pairOrder = null)
	{
		ArgumentNullException.ThrowIfNull(seenProposalIds);
		ArgumentNullException.ThrowIfNull(pairDailyCounts);
		if (p == null)
		{
			return new StateProposalAck(false, "invalid", 0, 0f);
		}
		string proposalId = p.ProposalId.Trim();
		string npcName = p.NpcName.Trim();
		if (proposalId.Length == 0 || npcName.Length == 0)
		{
			return new StateProposalAck(false, "invalid", 0, 0f);
		}
		if (authoritativeToday > 0 && p.Day > 0 && p.Day < authoritativeToday - 1)
		{
			return new StateProposalAck(false, "stale_day", 0, 0f);
		}

		seenOrder ??= FallbackSeenOrders.GetOrCreateValue(seenProposalIds);
		pairOrder ??= FallbackPairOrders.GetOrCreateValue(pairDailyCounts);
		if (seenProposalIds.Count == 0 && seenOrder.Count > 0)
		{
			seenOrder.Clear();
		}
		if (pairDailyCounts.Count == 0 && pairOrder.Count > 0)
		{
			pairOrder.Clear();
		}

		if (seenProposalIds.Contains(proposalId))
		{
			return new StateProposalAck(false, "duplicate", 0, 0f);
		}

		string pairKey = $"{p.Day}|{p.FarmerId}|{npcName.ToLowerInvariant()}";
		pairDailyCounts.TryGetValue(pairKey, out int count);
		if (count >= MaxDailyProposalsPerPair)
		{
			if (seenProposalIds.Add(proposalId))
			{
				seenOrder.Enqueue(proposalId);
			}
			TrimHistory(seenProposalIds, seenOrder, pairDailyCounts, pairOrder, authoritativeToday > 0 ? authoritativeToday : p.Day);
			return new StateProposalAck(false, "daily_cap", 0, 0f);
		}

		if (seenProposalIds.Add(proposalId))
		{
			seenOrder.Enqueue(proposalId);
		}
		if (!pairDailyCounts.ContainsKey(pairKey))
		{
			pairOrder.Enqueue(pairKey);
		}
		pairDailyCounts[pairKey] = count + 1;
		TrimHistory(seenProposalIds, seenOrder, pairDailyCounts, pairOrder, authoritativeToday > 0 ? authoritativeToday : p.Day);

		int mood = Math.Clamp(p.MoodDelta, -MaxMoodDelta, MaxMoodDelta);
		float personality = float.IsFinite(p.PersonalityDelta)
			? Math.Clamp(p.PersonalityDelta, -MaxPersonalityDelta, MaxPersonalityDelta)
			: 0f;
		return new StateProposalAck(true, "accepted", mood, personality);
	}

	private static void TrimHistory(
		HashSet<string> seenProposalIds,
		Queue<string> seenOrder,
		Dictionary<string, int> pairDailyCounts,
		Queue<string> pairOrder,
		int currentDay)
	{
		int target = MaxHistoryEntries / 2;
		if (seenProposalIds.Count > MaxHistoryEntries)
		{
			while (seenProposalIds.Count > target && seenOrder.Count > 0)
			{
				seenProposalIds.Remove(seenOrder.Dequeue());
			}
			if (seenProposalIds.Count > MaxHistoryEntries)
			{
				int removeCount = seenProposalIds.Count - target;
				foreach (string old in seenProposalIds.OrderBy(static id => id, StringComparer.Ordinal).Take(removeCount).ToList())
				{
					seenProposalIds.Remove(old);
				}
			}
		}
		if (pairDailyCounts.Count > MaxHistoryEntries)
		{
			string dayPrefix = currentDay.ToString(CultureInfo.InvariantCulture) + "|";
			foreach (string key in pairDailyCounts.Keys.Where(k => !k.StartsWith(dayPrefix, StringComparison.Ordinal)).ToList())
			{
				pairDailyCounts.Remove(key);
			}
			if (pairDailyCounts.Count > MaxHistoryEntries)
			{
				while (pairDailyCounts.Count > target && pairOrder.Count > 0)
				{
					pairDailyCounts.Remove(pairOrder.Dequeue());
				}
			}
			if (pairDailyCounts.Count > MaxHistoryEntries)
			{
				int removeCount = pairDailyCounts.Count - target;
				foreach (string key in pairDailyCounts.Keys.OrderBy(static k => k, StringComparer.Ordinal).Take(removeCount).ToList())
				{
					pairDailyCounts.Remove(key);
				}
			}
		}
	}
}

/// <summary>NPC 正在与哪位农夫对话的占用标记编解码。</summary>
public static class BusyTalkTag
{
	public const string ModDataKey = "AIStardewValley/BusyTalk";

	private const int MaxFarmerNameChars = 40;

	public static string Encode(long farmerId, string? farmerName) => $"{farmerId}|{Sanitize(farmerName)}";

	public static bool TryDecode(string? raw, out long farmerId, out string farmerName)
	{
		farmerId = 0;
		farmerName = "";
		if (string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		int sep = raw.IndexOf('|');
		if (sep <= 0)
		{
			return false;
		}
		string idPart = raw.Substring(0, sep).Trim();
		if (!long.TryParse(idPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
		{
			return false;
		}
		farmerId = parsed;
		farmerName = sep + 1 < raw.Length ? raw.Substring(sep + 1).Trim() : "";
		return true;
	}

	private static string Sanitize(string? farmerName)
	{
		if (string.IsNullOrWhiteSpace(farmerName))
		{
			return "";
		}
		string clean = farmerName.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
		return clean.Length > MaxFarmerNameChars ? clean.Substring(0, MaxFarmerNameChars) : clean;
	}
}

/// <summary>多农夫头像/徽章配色槽位（0..5 确定性映射）。</summary>
public static class FarmerColorRules
{
	public const int SlotCount = 6;

	public static int ColorSlot(long farmerId, string? farmerName)
	{
		ulong hash = 14695981039346656037UL;
		if (farmerId != 0)
		{
			unchecked
			{
				ulong v = (ulong)farmerId;
				for (int i = 0; i < 8; i++)
				{
					hash ^= (byte)(v >> (i * 8));
					hash *= 1099511628211UL;
				}
			}
		}
		else if (!string.IsNullOrWhiteSpace(farmerName))
		{
			foreach (char ch in farmerName.Trim())
			{
				unchecked
				{
					hash ^= ch;
					hash *= 1099511628211UL;
				}
			}
		}
		else
		{
			return 0;
		}
		return (int)(hash % SlotCount);
	}
}
