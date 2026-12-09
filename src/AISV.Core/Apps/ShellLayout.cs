using System;
using System.Collections.Generic;

namespace AISV.Core.Apps;

/// <summary>外壳三层信息架构分组：主屏核心 8 项、镇上生活、实用工具箱。</summary>
public enum ShellFolder
{
	Primary = 0,
	TownLife = 1,
	UtilityBox = 2
}

/// <summary>外壳入口路由类型。</summary>
public enum ShellEntryKind
{
	App = 0,
	ShellTab = 1,
	SocialTab = 2,
	WorldTab = 3,
	Action = 4
}

/// <summary>外壳三层目录中的单个入口规格。</summary>
public sealed record ShellEntrySpec(string Id, ShellFolder Folder, ShellEntryKind Kind, string RouteArg);

/// <summary>通知重要程度分档。</summary>
public enum NoticeTier
{
	Strong = 0,
	Silent = 1
}

/// <summary>通知免打扰模式。</summary>
public enum NoticeDndMode
{
	All = 0,
	StrongOnly = 1,
	Off = 2
}

/// <summary>三层信息架构目录映射与工具方法。</summary>
public static class ShellLayout
{
	private static readonly ShellEntrySpec[] PrimaryArray =
	{
		new ShellEntrySpec("messenger", ShellFolder.Primary, ShellEntryKind.SocialTab, "Messenger"),
		new ShellEntrySpec("residents", ShellFolder.Primary, ShellEntryKind.SocialTab, "Residents"),
		new ShellEntrySpec("today", ShellFolder.Primary, ShellEntryKind.ShellTab, "Today"),
		new ShellEntrySpec("mart", ShellFolder.Primary, ShellEntryKind.App, "mart"),
		new ShellEntrySpec("news", ShellFolder.Primary, ShellEntryKind.WorldTab, "News"),
		new ShellEntrySpec("contacts", ShellFolder.Primary, ShellEntryKind.SocialTab, "Contacts"),
		new ShellEntrySpec("studio", ShellFolder.Primary, ShellEntryKind.App, "studio"),
		new ShellEntrySpec("aistatus", ShellFolder.Primary, ShellEntryKind.Action, "aistatus")
	};

	private static readonly ShellEntrySpec[] TownLifeArray =
	{
		new ShellEntrySpec("pelican", ShellFolder.TownLife, ShellEntryKind.App, "pelican"),
		new ShellEntrySpec("mood", ShellFolder.TownLife, ShellEntryKind.App, "mood"),
		new ShellEntrySpec("gossip", ShellFolder.TownLife, ShellEntryKind.App, "gossip"),
		new ShellEntrySpec("web", ShellFolder.TownLife, ShellEntryKind.App, "web"),
		new ShellEntrySpec("family", ShellFolder.TownLife, ShellEntryKind.App, "family"),
		new ShellEntrySpec("family_journal", ShellFolder.TownLife, ShellEntryKind.App, "family_journal"),
		new ShellEntrySpec("reviews", ShellFolder.TownLife, ShellEntryKind.App, "reviews"),
		new ShellEntrySpec("whosaid", ShellFolder.TownLife, ShellEntryKind.App, "whosaid"),
		new ShellEntrySpec("outfitguess", ShellFolder.TownLife, ShellEntryKind.App, "outfitguess"),
		new ShellEntrySpec("outings", ShellFolder.TownLife, ShellEntryKind.SocialTab, "Outings"),
		new ShellEntrySpec("arcs", ShellFolder.TownLife, ShellEntryKind.SocialTab, "Arcs"),
		new ShellEntrySpec("diary", ShellFolder.TownLife, ShellEntryKind.SocialTab, "Diary"),
		new ShellEntrySpec("letters", ShellFolder.TownLife, ShellEntryKind.SocialTab, "Letters"),
		new ShellEntrySpec("market", ShellFolder.TownLife, ShellEntryKind.WorldTab, "Market"),
		new ShellEntrySpec("commissions", ShellFolder.TownLife, ShellEntryKind.WorldTab, "Commissions"),
		new ShellEntrySpec("ledger", ShellFolder.TownLife, ShellEntryKind.WorldTab, "Ledger"),
		new ShellEntrySpec("help", ShellFolder.TownLife, ShellEntryKind.App, "help"),
		new ShellEntrySpec("chores", ShellFolder.TownLife, ShellEntryKind.App, "chores"),
		new ShellEntrySpec("ads", ShellFolder.TownLife, ShellEntryKind.App, "ads"),
		new ShellEntrySpec("year", ShellFolder.TownLife, ShellEntryKind.App, "year"),
		new ShellEntrySpec("where", ShellFolder.TownLife, ShellEntryKind.App, "where"),
		new ShellEntrySpec("auction", ShellFolder.TownLife, ShellEntryKind.App, "auction"),
		new ShellEntrySpec("election", ShellFolder.TownLife, ShellEntryKind.App, "election"),
		new ShellEntrySpec("court", ShellFolder.TownLife, ShellEntryKind.App, "court")
	};

	private static readonly ShellEntrySpec[] UtilityBoxArray =
	{
		new ShellEntrySpec("agenda", ShellFolder.UtilityBox, ShellEntryKind.App, "agenda"),
		new ShellEntrySpec("horoscope", ShellFolder.UtilityBox, ShellEntryKind.App, "horoscope"),
		new ShellEntrySpec("sky", ShellFolder.UtilityBox, ShellEntryKind.App, "sky"),
		new ShellEntrySpec("junimo", ShellFolder.UtilityBox, ShellEntryKind.App, "junimo"),
		new ShellEntrySpec("perfection", ShellFolder.UtilityBox, ShellEntryKind.App, "perfection"),
		new ShellEntrySpec("todo", ShellFolder.UtilityBox, ShellEntryKind.App, "todo"),
		new ShellEntrySpec("focus", ShellFolder.UtilityBox, ShellEntryKind.App, "focus"),
		new ShellEntrySpec("birthdays", ShellFolder.UtilityBox, ShellEntryKind.App, "birthdays"),
		new ShellEntrySpec("aquarium", ShellFolder.UtilityBox, ShellEntryKind.App, "aquarium"),
		new ShellEntrySpec("cookbook", ShellFolder.UtilityBox, ShellEntryKind.App, "cookbook"),
		new ShellEntrySpec("museum", ShellFolder.UtilityBox, ShellEntryKind.App, "museum"),
		new ShellEntrySpec("author", ShellFolder.UtilityBox, ShellEntryKind.App, "author"),
		new ShellEntrySpec("thanks", ShellFolder.UtilityBox, ShellEntryKind.App, "thanks"),
		new ShellEntrySpec("look", ShellFolder.UtilityBox, ShellEntryKind.Action, "look"),
		new ShellEntrySpec("settings", ShellFolder.UtilityBox, ShellEntryKind.ShellTab, "Settings")
	};

	private static readonly ShellEntrySpec[] AllArray = BuildAll();

	private static readonly Dictionary<string, ShellEntrySpec> Lookup = BuildLookup(AllArray);

	public static IReadOnlyList<ShellEntrySpec> PrimaryEntries => PrimaryArray;

	public static IReadOnlyList<ShellEntrySpec> TownLifeEntries => TownLifeArray;

	public static IReadOnlyList<ShellEntrySpec> UtilityBoxEntries => UtilityBoxArray;

	public static IReadOnlyList<ShellEntrySpec> AllEntries => AllArray;

	/// <summary>返回某个入口所属的文件夹；未知 ID 安全兜底到 UtilityBox。</summary>
	public static ShellFolder FolderOf(string? id)
	{
		if (string.IsNullOrWhiteSpace(id))
		{
			return ShellFolder.UtilityBox;
		}
		return Lookup.TryGetValue(id.Trim(), out ShellEntrySpec? spec) ? spec.Folder : ShellFolder.UtilityBox;
	}

	/// <summary>按文件夹返回预设入口列表。</summary>
	public static IReadOnlyList<ShellEntrySpec> EntriesForFolder(ShellFolder folder) => folder switch
	{
		ShellFolder.Primary => PrimaryArray,
		ShellFolder.TownLife => TownLifeArray,
		_ => UtilityBoxArray
	};

	/// <summary>按 ID 查找入口规格。</summary>
	public static ShellEntrySpec? EntryOf(string? id)
	{
		if (string.IsNullOrWhiteSpace(id))
		{
			return null;
		}
		return Lookup.TryGetValue(id.Trim(), out ShellEntrySpec? spec) ? spec : null;
	}

	/// <summary>检查传入的应用 ID 列表是否均已被三层目录覆盖，返回未覆盖的 ID。</summary>
	public static IReadOnlyList<string> ValidateAppCoverage(IEnumerable<string> appIds)
	{
		if (appIds == null)
		{
			return Array.Empty<string>();
		}
		List<string> missing = new List<string>();
		foreach (string raw in appIds)
		{
			if (string.IsNullOrWhiteSpace(raw))
			{
				continue;
			}
			string id = raw.Trim();
			if (!Lookup.ContainsKey(id))
			{
				missing.Add(id);
			}
		}
		return missing;
	}

	/// <summary>解析免打扰模式配置值。</summary>
	public static NoticeDndMode ParseDndMode(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return NoticeDndMode.All;
		}
		return raw.Trim().ToLowerInvariant() switch
		{
			"strong_only" or "strongonly" or "strong" => NoticeDndMode.StrongOnly,
			"off" or "none" => NoticeDndMode.Off,
			_ => NoticeDndMode.All
		};
	}

	private static ShellEntrySpec[] BuildAll()
	{
		ShellEntrySpec[] all = new ShellEntrySpec[PrimaryArray.Length + TownLifeArray.Length + UtilityBoxArray.Length];
		int offset = 0;
		Array.Copy(PrimaryArray, 0, all, offset, PrimaryArray.Length);
		offset += PrimaryArray.Length;
		Array.Copy(TownLifeArray, 0, all, offset, TownLifeArray.Length);
		offset += TownLifeArray.Length;
		Array.Copy(UtilityBoxArray, 0, all, offset, UtilityBoxArray.Length);
		return all;
	}

	private static Dictionary<string, ShellEntrySpec> BuildLookup(ShellEntrySpec[] entries)
	{
		Dictionary<string, ShellEntrySpec> map = new Dictionary<string, ShellEntrySpec>(entries.Length, StringComparer.OrdinalIgnoreCase);
		foreach (ShellEntrySpec spec in entries)
		{
			map[spec.Id] = spec;
		}
		return map;
	}
}

/// <summary>池化横幅通知条目。</summary>
public sealed class NoticeItem
{
	public int Id { get; private set; }

	public NoticeTier Tier { get; private set; }

	public string Title { get; private set; } = string.Empty;

	public string Body { get; private set; } = string.Empty;

	public string Route { get; private set; } = string.Empty;

	public float HoldSeconds { get; private set; }

	public float ElapsedSeconds { get; private set; }

	public bool IsRead { get; internal set; }

	public float Alpha { get; internal set; }

	public float SlideProgress { get; internal set; }

	public bool IsActive { get; internal set; }

	public void Reset(int id, NoticeTier tier, string? title, string? body, string? route, float holdSeconds)
	{
		Id = id;
		Tier = tier;
		Title = title ?? string.Empty;
		Body = body ?? string.Empty;
		Route = route ?? string.Empty;
		HoldSeconds = holdSeconds > 0f ? holdSeconds : NoticeFeed.DefaultHoldSeconds(tier);
		ElapsedSeconds = 0f;
		IsRead = false;
		Alpha = 0f;
		SlideProgress = 0f;
		IsActive = true;
	}

	internal void Advance(float dtSeconds)
	{
		ElapsedSeconds += dtSeconds;
		if (ElapsedSeconds >= HoldSeconds)
		{
			ElapsedSeconds = HoldSeconds;
			Alpha = 0f;
			SlideProgress = 1f;
			IsActive = false;
			return;
		}
		const float fadeIn = 0.18f;
		const float fadeOut = 0.25f;
		if (ElapsedSeconds < fadeIn)
		{
			float t = ElapsedSeconds / fadeIn;
			SlideProgress = t;
			Alpha = t;
			return;
		}
		SlideProgress = 1f;
		float remaining = HoldSeconds - ElapsedSeconds;
		Alpha = remaining < fadeOut ? Math.Max(0f, remaining / fadeOut) : 1f;
	}

	internal void ClearSlot()
	{
		Id = 0;
		Tier = NoticeTier.Silent;
		Title = string.Empty;
		Body = string.Empty;
		Route = string.Empty;
		HoldSeconds = 0f;
		ElapsedSeconds = 0f;
		IsRead = true;
		Alpha = 0f;
		SlideProgress = 0f;
		IsActive = false;
	}
}

/// <summary>固定容量池化的通知队列，ActiveSnapshot 与 Tick 全程零堆分配。</summary>
public sealed class NoticeFeed
{
	public const int MaxCapacity = 16;

	public const float StrongHoldSeconds = 4.2f;

	public const float SilentHoldSeconds = 2.0f;

	public const float DedupeWindowSeconds = 1.0f;

	private readonly NoticeItem[] _pool = new NoticeItem[MaxCapacity];

	private readonly List<NoticeItem> _activeBuffer = new List<NoticeItem>(MaxCapacity);

	private int _nextId = 1;

	public NoticeFeed()
	{
		for (int i = 0; i < MaxCapacity; i++)
		{
			_pool[i] = new NoticeItem();
		}
	}

	public int UnreadStrongCount { get; private set; }

	public IReadOnlyList<NoticeItem> ActiveSnapshot => _activeBuffer;

	public static float DefaultHoldSeconds(NoticeTier tier) => tier == NoticeTier.Strong ? StrongHoldSeconds : SilentHoldSeconds;

	public NoticeItem? Enqueue(NoticeTier tier, string title, string body, string route, NoticeDndMode dnd)
	{
		if (dnd == NoticeDndMode.Off)
		{
			return null;
		}
		if (dnd == NoticeDndMode.StrongOnly && tier == NoticeTier.Silent)
		{
			return null;
		}
		string cleanTitle = title ?? string.Empty;
		string cleanBody = body ?? string.Empty;
		string cleanRoute = route ?? string.Empty;
		for (int i = 0; i < MaxCapacity; i++)
		{
			NoticeItem existing = _pool[i];
			if (existing.IsActive
				&& existing.ElapsedSeconds < DedupeWindowSeconds
				&& existing.Tier == tier
				&& string.Equals(existing.Title, cleanTitle, StringComparison.Ordinal)
				&& string.Equals(existing.Body, cleanBody, StringComparison.Ordinal)
				&& string.Equals(existing.Route, cleanRoute, StringComparison.Ordinal))
			{
				return null;
			}
		}
		NoticeItem slot = PickSlot();
		if (slot.Id != 0 && slot.Tier == NoticeTier.Strong && !slot.IsRead && UnreadStrongCount > 0)
		{
			UnreadStrongCount--;
		}
		slot.Reset(_nextId++, tier, cleanTitle, cleanBody, cleanRoute, DefaultHoldSeconds(tier));
		if (tier == NoticeTier.Strong)
		{
			UnreadStrongCount++;
		}
		RebuildActiveSnapshot();
		return slot;
	}

	public void Tick(float dtSeconds)
	{
		if (float.IsNaN(dtSeconds) || float.IsInfinity(dtSeconds) || dtSeconds <= 0f)
		{
			return;
		}
		bool anyActive = false;
		for (int i = 0; i < MaxCapacity; i++)
		{
			NoticeItem item = _pool[i];
			if (!item.IsActive)
			{
				continue;
			}
			item.Advance(dtSeconds);
			if (item.IsActive)
			{
				anyActive = true;
			}
		}
		if (anyActive || _activeBuffer.Count > 0)
		{
			RebuildActiveSnapshot();
		}
	}

	public void MarkRead(int id)
	{
		if (id <= 0)
		{
			return;
		}
		for (int i = 0; i < MaxCapacity; i++)
		{
			NoticeItem item = _pool[i];
			if (item.Id == id)
			{
				if (!item.IsRead)
				{
					item.IsRead = true;
					if (item.Tier == NoticeTier.Strong && UnreadStrongCount > 0)
					{
						UnreadStrongCount--;
					}
				}
				return;
			}
		}
	}

	public void Clear()
	{
		for (int i = 0; i < MaxCapacity; i++)
		{
			_pool[i].ClearSlot();
		}
		_activeBuffer.Clear();
		UnreadStrongCount = 0;
	}

	private NoticeItem PickSlot()
	{
		NoticeItem? bestInactive = null;
		NoticeItem bestActive = _pool[0];
		for (int i = 0; i < MaxCapacity; i++)
		{
			NoticeItem candidate = _pool[i];
			if (!candidate.IsActive)
			{
				if (bestInactive == null || candidate.Id < bestInactive.Id)
				{
					bestInactive = candidate;
				}
			}
			else if (candidate.Id < bestActive.Id)
			{
				bestActive = candidate;
			}
		}
		return bestInactive ?? bestActive;
	}

	private void RebuildActiveSnapshot()
	{
		_activeBuffer.Clear();
		for (int i = 0; i < MaxCapacity; i++)
		{
			NoticeItem item = _pool[i];
			if (item.IsActive)
			{
				_activeBuffer.Add(item);
			}
		}
		for (int i = 1; i < _activeBuffer.Count; i++)
		{
			NoticeItem key = _activeBuffer[i];
			int j = i - 1;
			while (j >= 0 && _activeBuffer[j].Id > key.Id)
			{
				_activeBuffer[j + 1] = _activeBuffer[j];
				j--;
			}
			_activeBuffer[j + 1] = key;
		}
	}
}
