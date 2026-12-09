using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AISV.Core.Compat;

/// <summary>第三方 Mod 通过开放 API 注册的拍卖拍品条目。</summary>
public sealed record AuctionLotEntry(string OwnerModId, string ItemQualifiedId, string Title, int ReservePrice, string StoryHint);

/// <summary>第三方 Mod 通过开放 API 提交的镇民议事会议题条目。</summary>
public sealed record CouncilIssueEntry(string OwnerModId, string IssueId, string Title, string Summary);

/// <summary>第三方 Mod 为特定 NPC 注入的临时背景提示（按游戏总天数过期）。</summary>
public sealed record TemporaryContextEntry(string OwnerModId, string NpcName, string ContextNote, int ExpiresTotalDay);

/// <summary>第三方 Mod 动态声明不希望 AI 驱动的 NPC 条目。</summary>
public sealed record DynamicOptOutEntry(string OwnerModId, string NpcName, string Reason);

/// <summary>
/// 开放 API 线程安全内存注册表：管理第三方 Mod 注册的拍品、议题、临时上下文与动态退出声明。
/// </summary>
public sealed class OpenApiRegistry
{
	public const int MaxAuctionLots = 32;

	public const int MaxCouncilIssues = 24;

	public const int MaxTemporaryContextPerNpc = 3;

	public const int MaxContextNoteLength = 180;

	public const int MinReservePrice = 10;

	public static OpenApiRegistry Shared { get; } = new();

	private readonly object _gate = new();

	private readonly List<AuctionLotEntry> _auctionLots = new();

	private readonly List<CouncilIssueEntry> _councilIssues = new();

	private readonly Dictionary<string, List<TemporaryContextEntry>> _temporaryContexts = new(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, DynamicOptOutEntry> _optOuts = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>注册或更新拍卖拍品（同 OwnerModId + ItemQualifiedId 去重，全局上限 32，底价 >= 10）。</summary>
	public bool RegisterAuctionLot(string ownerModId, string itemQualifiedId, string title, int reservePrice, string storyHint = "")
	{
		string owner = CleanSingleLine(ownerModId, 80);
		string itemId = CleanSingleLine(itemQualifiedId, 80);
		if (owner.Length == 0 || itemId.Length == 0)
		{
			return false;
		}
		string cleanTitle = SanitizeNote(title, 80);
		if (cleanTitle.Length == 0)
		{
			cleanTitle = itemId;
		}
		int clampedPrice = Math.Max(MinReservePrice, reservePrice);
		string cleanHint = SanitizeNote(storyHint, MaxContextNoteLength);
		AuctionLotEntry entry = new(owner, itemId, cleanTitle, clampedPrice, cleanHint);

		lock (_gate)
		{
			int existing = _auctionLots.FindIndex(x =>
				string.Equals(x.OwnerModId, owner, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(x.ItemQualifiedId, itemId, StringComparison.OrdinalIgnoreCase));
			if (existing >= 0)
			{
				_auctionLots[existing] = entry;
				return true;
			}
			if (_auctionLots.Count >= MaxAuctionLots)
			{
				return false;
			}
			_auctionLots.Add(entry);
			return true;
		}
	}

	public IReadOnlyList<AuctionLotEntry> GetAuctionLots()
	{
		lock (_gate)
		{
			return _auctionLots.ToList();
		}
	}

	/// <summary>注册或更新镇民议事会议题（同 OwnerModId + IssueId 去重，全局上限 24）。</summary>
	public bool RegisterCouncilIssue(string ownerModId, string issueId, string title, string summary = "")
	{
		string owner = CleanSingleLine(ownerModId, 80);
		string id = CleanSingleLine(issueId, 80);
		if (owner.Length == 0 || id.Length == 0)
		{
			return false;
		}
		string cleanTitle = SanitizeNote(title, 100);
		if (cleanTitle.Length == 0)
		{
			cleanTitle = id;
		}
		string cleanSummary = SanitizeNote(summary, MaxContextNoteLength);
		CouncilIssueEntry entry = new(owner, id, cleanTitle, cleanSummary);

		lock (_gate)
		{
			int existing = _councilIssues.FindIndex(x =>
				string.Equals(x.OwnerModId, owner, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(x.IssueId, id, StringComparison.OrdinalIgnoreCase));
			if (existing >= 0)
			{
				_councilIssues[existing] = entry;
				return true;
			}
			if (_councilIssues.Count >= MaxCouncilIssues)
			{
				return false;
			}
			_councilIssues.Add(entry);
			return true;
		}
	}

	public IReadOnlyList<CouncilIssueEntry> GetCouncilIssues()
	{
		lock (_gate)
		{
			return _councilIssues.ToList();
		}
	}

	/// <summary>为指定 NPC 注入临时上下文（单 NPC 上限 3 条；剥离尖括号与换行并截断至 <= 180 字符）。</summary>
	public bool InjectTemporaryContext(string ownerModId, string npcName, string contextNote, int expiresTotalDay)
		=> InjectTemporaryContextInternal(ownerModId, npcName, contextNote, expiresTotalDay, currentTotalDay: null);

	/// <summary>为指定 NPC 注入临时上下文；传入 currentTotalDay 时会在检查容量上限前先淘汰已过期条目。</summary>
	public bool InjectTemporaryContext(string ownerModId, string npcName, string contextNote, int expiresTotalDay, int currentTotalDay)
		=> InjectTemporaryContextInternal(ownerModId, npcName, contextNote, expiresTotalDay, currentTotalDay);

	private bool InjectTemporaryContextInternal(string ownerModId, string npcName, string contextNote, int expiresTotalDay, int? currentTotalDay)
	{
		string owner = CleanSingleLine(ownerModId, 80);
		string npc = CleanSingleLine(npcName, 80);
		string note = SanitizeNote(contextNote, MaxContextNoteLength);
		if (owner.Length == 0 || npc.Length == 0 || note.Length == 0)
		{
			return false;
		}

		lock (_gate)
		{
			if (!_temporaryContexts.TryGetValue(npc, out List<TemporaryContextEntry>? list))
			{
				list = new List<TemporaryContextEntry>();
				_temporaryContexts[npc] = list;
			}
			if (currentTotalDay.HasValue)
			{
				list.RemoveAll(e => e.ExpiresTotalDay < currentTotalDay.Value);
			}
			if (list.Count >= MaxTemporaryContextPerNpc)
			{
				return false;
			}
			list.Add(new TemporaryContextEntry(owner, npc, note, expiresTotalDay));
			return true;
		}
	}

	public IReadOnlyList<TemporaryContextEntry> GetTemporaryContextsFor(string npcName, int currentTotalDay)
	{
		string npc = CleanSingleLine(npcName, 80);
		if (npc.Length == 0)
		{
			return Array.Empty<TemporaryContextEntry>();
		}

		lock (_gate)
		{
			if (!_temporaryContexts.TryGetValue(npc, out List<TemporaryContextEntry>? list) || list.Count == 0)
			{
				return Array.Empty<TemporaryContextEntry>();
			}
			return list.Where(e => e.ExpiresTotalDay >= currentTotalDay).ToList();
		}
	}

	/// <summary>注册动态 NPC 排除（不区分大小写，高优先级覆盖默认模式和勾选名单）。</summary>
	public bool RegisterNpcOptOut(string ownerModId, string npcName, string reason = "")
	{
		string owner = CleanSingleLine(ownerModId, 80);
		string npc = CleanSingleLine(npcName, 80);
		if (owner.Length == 0 || npc.Length == 0)
		{
			return false;
		}
		string cleanReason = SanitizeNote(reason, MaxContextNoteLength);
		lock (_gate)
		{
			_optOuts[npc] = new DynamicOptOutEntry(owner, npc, cleanReason);
			return true;
		}
	}

	public bool UnregisterNpcOptOut(string npcName)
	{
		string npc = CleanSingleLine(npcName, 80);
		if (npc.Length == 0)
		{
			return false;
		}
		lock (_gate)
		{
			return _optOuts.Remove(npc);
		}
	}

	public bool IsOptedOut(string npcName, out string reason)
	{
		reason = "";
		string npc = CleanSingleLine(npcName, 80);
		if (npc.Length == 0)
		{
			return false;
		}
		lock (_gate)
		{
			if (_optOuts.TryGetValue(npc, out DynamicOptOutEntry? entry))
			{
				reason = entry.Reason.Length > 0 ? entry.Reason : "api_opt_out";
				return true;
			}
			return false;
		}
	}

	/// <summary>清理所有 ExpiresTotalDay 小于 currentTotalDay 的过期临时上下文。</summary>
	public int PruneExpired(int currentTotalDay)
	{
		int removed = 0;
		lock (_gate)
		{
			List<string> emptyKeys = new();
			foreach (KeyValuePair<string, List<TemporaryContextEntry>> pair in _temporaryContexts)
			{
				int count = pair.Value.RemoveAll(e => e.ExpiresTotalDay < currentTotalDay);
				removed += count;
				if (pair.Value.Count == 0)
				{
					emptyKeys.Add(pair.Key);
				}
			}
			foreach (string key in emptyKeys)
			{
				_temporaryContexts.Remove(key);
			}
		}
		return removed;
	}

	/// <summary>清空当前会话内通过开放 API 注册的全部状态。</summary>
	public void ClearSession()
	{
		lock (_gate)
		{
			_auctionLots.Clear();
			_councilIssues.Clear();
			_temporaryContexts.Clear();
			_optOuts.Clear();
		}
	}

	private static string CleanSingleLine(string? raw, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		StringBuilder sb = new(raw.Length);
		foreach (char c in raw)
		{
			if (c is '\r' or '\n' or '\u2028' or '\u2029')
			{
				sb.Append(' ');
			}
			else if (!char.IsControl(c))
			{
				sb.Append(c);
			}
		}
		string cleaned = sb.ToString().Trim();
		return TruncateSafe(cleaned, maxLen);
	}

	private static string SanitizeNote(string? raw, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		StringBuilder sb = new(raw.Length);
		bool prevSpace = false;
		foreach (char c in raw)
		{
			if (c is '<' or '>')
			{
				continue;
			}
			if (c is '\r' or '\n' or '\t' or ' ' or '\u2028' or '\u2029')
			{
				if (sb.Length > 0 && !prevSpace)
				{
					sb.Append(' ');
					prevSpace = true;
				}
				continue;
			}
			if (!char.IsControl(c))
			{
				sb.Append(c);
				prevSpace = false;
			}
		}
		string result = sb.ToString().Trim();
		return TruncateSafe(result, maxLen);
	}

	private static string TruncateSafe(string text, int maxLen)
	{
		if (text.Length <= maxLen)
		{
			return text;
		}
		int len = maxLen;
		if (len > 0 && char.IsHighSurrogate(text[len - 1]))
		{
			len--;
		}
		return text.Substring(0, len).TrimEnd();
	}
}
