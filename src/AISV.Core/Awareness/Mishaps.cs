using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Storage;

namespace AISV.Core.Awareness;

/// <summary>农夫出的一回糗（bonds/mishaps.json）：第二天路过的人会拿来打趣。</summary>
public sealed class Mishap
{
	public int Day { get; set; }

	/// <summary>trash / sleep_outside / bomb / gift / blindbox（小超市卖黑心盲盒被曝光）。</summary>
	public string Type { get; set; } = "";

	/// <summary>收礼的人（gift）。</summary>
	public string Subject { get; set; } = "";

	/// <summary>礼物合不合对方口味：disliked / hated。</summary>
	public string Taste { get; set; } = "";

	/// <summary>当场看到、听到的人。</summary>
	public List<string> Witnesses { get; set; } = new List<string>();
}

public sealed class MishapLog
{
	public const string Path = "bonds/mishaps.json";

	public static readonly DocumentType<MishapLog> Doc = new DocumentType<MishapLog>("出糗", 1, () => new MishapLog());

	public List<Mishap> Items { get; set; } = new List<Mishap>();
}

/// <summary>今天能拿来打趣的一件事：谁知道（Everyone 时镇上人人都听说了）。</summary>
public sealed record Tease(string Type, string Subject, IReadOnlyCollection<string> Knowers, bool Everyone);

/// <summary>
/// 社死次日冒泡：翻垃圾桶被撞见、累倒在外面在外面、在自家农场放炮、连着两天给同一个人送讨厌的东西（或者送了恨的东西），
/// 第二天你路过知道的人时，对方头顶冒一句调侃，不弹窗。每天最多 <see cref="DailyCap"/> 句，一人一天一句，一件事最多两个人提。
/// </summary>
public static class MishapRules
{
	public const int DailyCap = 3;

	public const int PerEvent = 2;

	/// <summary>只记最近几天。</summary>
	public const int KeepDays = 3;

	/// <summary>离多近才会冒（格）。</summary>
	public const int ReachTiles = 4;

	/// <summary>两句之间至少隔多少 tick。</summary>
	public const int GapTicks = 1200;

	/// <summary>这件事算不算糗：炸的是自家农场；礼物是对方不喜欢或讨厌的。</summary>
	public static bool Counts(string type, string place, string taste) => type switch
	{
		"trash" or "sleep_outside" or "blindbox" => true,
		"bomb" => place.StartsWith("Farm", StringComparison.Ordinal)
			&& !place.StartsWith("FarmHouse", StringComparison.Ordinal)
			&& !place.StartsWith("FarmCave", StringComparison.Ordinal),
		"gift" => taste is "disliked" or "hated",
		_ => false
	};

	public static void Add(MishapLog log, Mishap m, int today)
	{
		log.Items.RemoveAll(x => x.Day < today - KeepDays);
		Mishap? same = log.Items.FirstOrDefault(x => x.Day == m.Day && x.Type == m.Type && string.Equals(x.Subject, m.Subject, StringComparison.OrdinalIgnoreCase));
		if (same != null)
		{
			same.Witnesses = same.Witnesses.Union(m.Witnesses, StringComparer.OrdinalIgnoreCase).ToList();
			if (m.Taste == "hated")
			{
				same.Taste = "hated";
			}
			return;
		}
		log.Items.Add(m);
	}

	/// <summary>
	/// 今天能提的：昨天的翻垃圾桶（看见的人）、累倒、炸农场和卖黑心盲盒（镇上都听说了）；
	/// 礼物要昨天送了对方讨厌的，或者前天、昨天连着送了对方不喜欢的（收礼的人和看见的人知道）。
	/// </summary>
	public static IReadOnlyList<Tease> Today(MishapLog log, int today)
	{
		List<Tease> list = new List<Tease>();
		foreach (Mishap m in log.Items.Where(x => x.Day == today - 1))
		{
			switch (m.Type)
			{
				case "trash" when m.Witnesses.Count > 0:
					AddOnce(list, new Tease("trash", "", m.Witnesses, false));
					break;
				case "sleep_outside":
				case "bomb":
				case "blindbox":
					AddOnce(list, new Tease(m.Type, "", m.Witnesses, true));
					break;
				case "gift" when m.Subject.Length > 0 && (m.Taste == "hated" || GiftOn(log, m.Subject, today - 2)):
				{
					HashSet<string> knowers = new HashSet<string>(m.Witnesses, StringComparer.OrdinalIgnoreCase) { m.Subject };
					foreach (Mishap before in log.Items.Where(x => x.Type == "gift" && string.Equals(x.Subject, m.Subject, StringComparison.OrdinalIgnoreCase) && x.Day == today - 2))
					{
						knowers.UnionWith(before.Witnesses);
					}
					AddOnce(list, new Tease("gift", m.Subject, knowers, false));
					break;
				}
			}
		}
		return list;
	}

	private static bool GiftOn(MishapLog log, string npc, int day) =>
		log.Items.Any(x => x.Type == "gift" && x.Day == day && string.Equals(x.Subject, npc, StringComparison.OrdinalIgnoreCase));

	/// <summary>这位村民能提哪件（自己就是收礼的人优先，其次自己看见的，最后人人都听说的）。</summary>
	public static Tease? For(string npc, IReadOnlyList<Tease> teases, IReadOnlyDictionary<Tease, int> told)
	{
		Tease? best = null;
		int bestRank = int.MaxValue;
		for (int i = 0; i < teases.Count; i++)
		{
			Tease t = teases[i];
			if (told.TryGetValue(t, out int count) && count >= PerEvent)
			{
				continue;
			}
			bool knows = Knows(t.Knowers, npc);
			if (!t.Everyone && !knows)
			{
				continue;
			}
			int rank = string.Equals(t.Subject, npc, StringComparison.OrdinalIgnoreCase) ? 0 : knows ? 1 : 2;
			if (rank < bestRank)
			{
				bestRank = rank;
				best = t;
				if (rank == 0)
				{
					break;
				}
			}
		}
		return best;
	}

	private static bool Knows(IReadOnlyCollection<string> knowers, string npc)
	{
		if (knowers is HashSet<string> set && set.Comparer == StringComparer.OrdinalIgnoreCase)
		{
			return set.Contains(npc);
		}
		if (knowers is List<string> list)
		{
			for (int i = 0; i < list.Count; i++)
			{
				if (string.Equals(list[i], npc, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}
		if (knowers is string[] arr)
		{
			for (int i = 0; i < arr.Length; i++)
			{
				if (string.Equals(arr[i], npc, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}
		foreach (string k in knowers)
		{
			if (string.Equals(k, npc, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static void AddOnce(List<Tease> list, Tease t)
	{
		if (!list.Any(x => x.Type == t.Type && string.Equals(x.Subject, t.Subject, StringComparison.OrdinalIgnoreCase)))
		{
			list.Add(t);
		}
	}
}
