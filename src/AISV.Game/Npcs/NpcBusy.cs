using System;
using System.Collections.Generic;
using StardewValley;

namespace AISV.Game.Npcs;

/// <summary>NpcBusy 优先级租约档位：高优先级可抢占低优先级并触发其回收回调。</summary>
public static class NpcBusyPriority
{
	public const int CourtElection = 100;

	public const int Auction = 90;

	public const int Masquerade = 85;

	public const int FormalDate = 80;

	public const int Companion = 70;

	public const int Brawl = 60;

	public const int MartShopper = 40;

	public const int Encounter = 35;

	public const int Ambient = 20;
}

/// <summary>
/// "这位村民现在被别的事占着吗"统一问这里：各个系统登记自己的判断（群聊、日程覆盖、小超市顾客、配偶日程、
/// 别的 mod 的店员顾客……），也可以直接按名字占住一位村民。主动走过来、群聊、日程覆盖、挑顾客都先问它。
/// </summary>
public static class NpcBusy
{
	private sealed record HoldLease(string Owner, int Priority, Action? OnPreempted);

	private static readonly List<(string Source, Func<string, bool> Busy)> Sources = new List<(string, Func<string, bool>)>();

	private static readonly Dictionary<string, HoldLease> Holds = new Dictionary<string, HoldLease>(StringComparer.OrdinalIgnoreCase);

	private static readonly object HoldLock = new object();

	private static readonly object SourcesLock = new object();

	/// <summary>登记一个判断；同名的来源会被替换。</summary>
	public static void Register(string source, Func<string, bool> busy)
	{
		if (string.IsNullOrWhiteSpace(source) || busy == null)
		{
			return;
		}
		lock (SourcesLock)
		{
			Sources.RemoveAll(s => string.Equals(s.Source, source, StringComparison.OrdinalIgnoreCase));
			Sources.Add((source, busy));
		}
	}

	private static (string Source, Func<string, bool> Busy)[] SnapshotSources()
	{
		lock (SourcesLock)
		{
			return Sources.ToArray();
		}
	}

	/// <summary>占住一位村民（reason 只用于日志和调试，默认 Ambient 优先级；不覆盖更高优先级的其他租约）。</summary>
	public static void Hold(string npc, string reason)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		string owner = reason ?? "";
		lock (HoldLock)
		{
			if (Holds.TryGetValue(npc, out HoldLease? existing)
				&& existing.Priority > NpcBusyPriority.Ambient
				&& !string.Equals(existing.Owner, owner, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			Holds[npc] = new HoldLease(owner, NpcBusyPriority.Ambient, null);
		}
	}

	/// <summary>按优先级租约占用村民；若已有同级或更高优先级的其他占用者则返回 false，低优先级占用者将被抢占并触发回收回调。</summary>
	public static bool TryHold(string npc, string owner, int priority, Action? onPreempted = null)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(owner))
		{
			return false;
		}
		Action? preemptedCallback = null;
		lock (HoldLock)
		{
			if (Holds.TryGetValue(npc, out HoldLease? existing))
			{
				bool sameOwner = string.Equals(existing.Owner, owner, StringComparison.OrdinalIgnoreCase);
				if (!sameOwner && existing.Priority >= priority)
				{
					return false;
				}
				if (!sameOwner)
				{
					preemptedCallback = existing.OnPreempted;
				}
			}
			Holds[npc] = new HoldLease(owner, priority, onPreempted);
		}
		if (preemptedCallback != null)
		{
			try
			{
				preemptedCallback.Invoke();
			}
			catch
			{
				// 被抢占方的清理异常不影响新租约接管。
			}
		}
		return true;
	}

	public static void Release(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		lock (HoldLock)
		{
			if (Holds.TryGetValue(npc, out HoldLease? existing) && existing.Priority > NpcBusyPriority.Ambient)
			{
				return;
			}
			Holds.Remove(npc);
		}
	}

	/// <summary>仅当当前占用者匹配 owner 时释放，防止低优先级清理误删高优先级租约。</summary>
	public static void Release(string npc, string owner)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(owner))
		{
			return;
		}
		lock (HoldLock)
		{
			if (Holds.TryGetValue(npc, out HoldLease? existing) && string.Equals(existing.Owner, owner, StringComparison.OrdinalIgnoreCase))
			{
				Holds.Remove(npc);
			}
		}
	}

	/// <summary>放掉某个原因占住的所有村民（换天、回标题时）。</summary>
	public static void ReleaseAll(string reason)
	{
		lock (HoldLock)
		{
			List<string> names = new List<string>();
			foreach (KeyValuePair<string, HoldLease> h in Holds)
			{
				if (string.Equals(h.Value.Owner, reason, StringComparison.OrdinalIgnoreCase))
				{
					names.Add(h.Key);
				}
			}
			foreach (string n in names)
			{
				Holds.Remove(n);
			}
		}
	}

	/// <summary>清空所有占用租约（回标题或重置状态时调用）。</summary>
	public static void Reset()
	{
		lock (HoldLock)
		{
			Holds.Clear();
		}
	}

	/// <summary><see cref="Reset"/> 的别名，清空所有占用租约。</summary>
	public static void ReleaseAll() => Reset();

	public static int PriorityOf(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return 0;
		}
		lock (HoldLock)
		{
			return Holds.TryGetValue(npc, out HoldLease? existing) ? existing.Priority : 0;
		}
	}

	public static bool IsHeld(string npc, string? reason = null)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return false;
		}
		lock (HoldLock)
		{
			return Holds.TryGetValue(npc, out HoldLease? r) && (reason == null || string.Equals(r.Owner, reason, StringComparison.OrdinalIgnoreCase));
		}
	}

	/// <summary>谁占着他（没有为 null）。</summary>
	public static string? Why(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return null;
		}
		lock (HoldLock)
		{
			if (Holds.TryGetValue(npc, out HoldLease? held))
			{
				return held.Owner;
			}
		}
		foreach ((string source, Func<string, bool> busy) in SnapshotSources())
		{
			try
			{
				if (busy(npc))
				{
					return source;
				}
			}
			catch
			{
				// 某个系统的判断出错不影响别的。
			}
		}
		return null;
	}

	public static bool Is(string npc) => Why(npc) != null;

	/// <summary>只看登记的判断、不看 Hold：日程覆盖自己带着走的人（顾客、配偶日程）用 Hold 占住，覆盖本身不该被它挡住。</summary>
	public static bool IsBySources(string npc)
	{
		foreach ((string _, Func<string, bool> busy) in SnapshotSources())
		{
			try
			{
				if (busy(npc))
				{
					return true;
				}
			}
			catch
			{
			}
		}
		return false;
	}

	/// <summary>别的 mod 临时放出来的替身（比如 Farmer's Store 的顾客、店员），不是真村民。</summary>
	public static bool IsStandIn(NPC? npc) => npc != null && (npc.Name.StartsWith("COS_NPC_", StringComparison.OrdinalIgnoreCase) || npc.Name.StartsWith("COS_EMP_", StringComparison.OrdinalIgnoreCase) || npc.modData.ContainsKey(StandInKey));

	/// <summary>我们自己放的替身（离家出走的孩子、在院子里玩的孩子）打这个标记。</summary>
	public const string StandInKey = "AIStardewValley.Core/StandIn";

	private static Microsoft.Xna.Framework.Graphics.Texture2D? _blank;

	/// <summary>替身用的空白立绘（孩子没有立绘，免得游戏去读不存在的 Portraits/替身名）。</summary>
	public static Microsoft.Xna.Framework.Graphics.Texture2D BlankPortrait => _blank is { IsDisposed: false } t ? t : _blank = new Microsoft.Xna.Framework.Graphics.Texture2D(StardewValley.Game1.graphics.GraphicsDevice, 64, 64);
}
