using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Life;

namespace AISV.Core.Social.Conflicts;

/// <summary>玩家介入一次冲突后对双方好感与关系紧张度的结算增量。</summary>
public sealed record InterventionDelta(
	float AffinityA,
	float AffinityB,
	float FrictionDelta,
	float StrainDelta,
	string Summary,
	string Headline,
	bool ClearsColdWar);

/// <summary>村民冷战、争吵、斗殴升级与编年史投影规则（纯逻辑，不依赖游戏对象）。</summary>
public static class NpcConflictRules
{
	public const int DefaultMaxHistory = 60;

	public static string ComputeEscalationStage(float friction, float strain, bool fromMarriage, string standing)
	{
		float f = Clamp01(friction);
		float s = Clamp01(strain);
		string st = (standing ?? "").Trim();
		bool rivalry = string.Equals(st, "rivalry", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(st, "sworn", StringComparison.OrdinalIgnoreCase);

		if (f >= 0.72f || (rivalry && s >= 0.55f))
		{
			return ConflictStages.Brawl;
		}
		if (f >= 0.45f || (fromMarriage && s >= 0.35f))
		{
			return ConflictStages.Quarrel;
		}
		return ConflictStages.ColdWar;
	}

	public static InterventionDelta ApplyIntervention(NpcConflictRecord rec, string? kind, int today)
	{
		ArgumentNullException.ThrowIfNull(rec);

		string a = string.IsNullOrWhiteSpace(rec.NpcA) ? "村民甲" : rec.NpcA.Trim();
		string b = string.IsNullOrWhiteSpace(rec.NpcB) ? "村民乙" : rec.NpcB.Trim();
		string normalized = NormalizeIntervention(kind);

		switch (normalized)
		{
			case InterventionKinds.Mediate:
			{
				rec.Stage = ConflictStages.Resolved;
				rec.ResolvedDay = today;
				rec.IntervenedKind = InterventionKinds.Mediate;
				rec.Intensity = Clamp01(rec.Intensity - 0.35f);
				string summary = $"你耐心劝解了{a}与{b}，双方冷静下来言归于好。";
				string headline = $"{a}与{b}经农夫调解后和解";
				rec.InterventionOutcome = summary;
				return new InterventionDelta(15f, 15f, -0.28f, -0.25f, summary, headline, true);
			}
			case InterventionKinds.SideA:
			{
				rec.IntervenedKind = InterventionKinds.SideA;
				rec.Intensity = Clamp01(rec.Intensity + 0.10f);
				string summary = $"你在争执中站到了{a}一边，{a}颇感欣慰，{b}却更加恼火。";
				string headline = $"农夫在{a}与{b}的争执中偏帮了{a}";
				rec.InterventionOutcome = summary;
				return new InterventionDelta(20f, -20f, 0.10f, 0.08f, summary, headline, false);
			}
			case InterventionKinds.SideB:
			{
				rec.IntervenedKind = InterventionKinds.SideB;
				rec.Intensity = Clamp01(rec.Intensity + 0.10f);
				string summary = $"你在争执中站到了{b}一边，{b}颇感欣慰，{a}却更加恼火。";
				string headline = $"农夫在{a}与{b}的争执中偏帮了{b}";
				rec.InterventionOutcome = summary;
				return new InterventionDelta(-20f, 20f, 0.10f, 0.08f, summary, headline, false);
			}
			default:
			{
				rec.IntervenedKind = InterventionKinds.Watch;
				rec.Intensity = Clamp01(rec.Intensity + 0.08f);
				string summary = $"你在旁袖手围观了{a}与{b}的冲突，两人余怒未消，这件事很快成了镇上的八卦谈资。";
				string headline = $"{a}与{b}当街争执引来围观";
				rec.InterventionOutcome = summary;
				return new InterventionDelta(-5f, -5f, 0.08f, 0.05f, summary, headline, false);
			}
		}
	}

	public static void AppendHistory(TownConflictBook book, NpcConflictRecord rec, int maxHistory = DefaultMaxHistory)
	{
		ArgumentNullException.ThrowIfNull(book);
		ArgumentNullException.ThrowIfNull(rec);

		book.Active ??= new List<NpcConflictRecord>();
		book.History ??= new List<NpcConflictRecord>();

		book.Active.RemoveAll(item => item == null || ReferenceEquals(item, rec) || (!string.IsNullOrWhiteSpace(rec.Id) && string.Equals(item.Id, rec.Id, StringComparison.OrdinalIgnoreCase)));
		if (!string.IsNullOrWhiteSpace(rec.Id))
		{
			book.History.RemoveAll(item => item == null || string.Equals(item.Id, rec.Id, StringComparison.OrdinalIgnoreCase));
		}

		book.History.Add(rec);
		int cap = Math.Max(0, maxHistory);
		while (book.History.Count > cap)
		{
			book.History.RemoveAt(0);
		}
	}

	public static List<LifeChronicleItem> BuildChronicle(
		IEnumerable<LifeGoal> goals,
		IReadOnlyDictionary<string, LifeGoalDef> defs,
		IEnumerable<Couple> couples,
		TownConflictBook conflicts,
		string? filterKind = null,
		string? filterNpc = null)
	{
		List<LifeChronicleItem> items = new List<LifeChronicleItem>();

		foreach (LifeGoal g in goals ?? Enumerable.Empty<LifeGoal>())
		{
			if (g == null || string.IsNullOrWhiteSpace(g.Npc))
			{
				continue;
			}
			LifeGoalDef? def = null;
			if (defs != null && !string.IsNullOrWhiteSpace(g.Id))
			{
				defs.TryGetValue(g.Id, out def);
			}
			items.Add(ProjectGoal(g, def));
		}

		foreach (Couple c in couples ?? Enumerable.Empty<Couple>())
		{
			if (c == null || string.IsNullOrWhiteSpace(c.A) || string.IsNullOrWhiteSpace(c.B))
			{
				continue;
			}
			items.Add(ProjectCouple(c));
		}

		if (conflicts != null)
		{
			HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (NpcConflictRecord rec in (conflicts.Active ?? Enumerable.Empty<NpcConflictRecord>()).Concat(conflicts.History ?? Enumerable.Empty<NpcConflictRecord>()))
			{
				if (rec == null || string.IsNullOrWhiteSpace(rec.NpcA) || string.IsNullOrWhiteSpace(rec.NpcB))
				{
					continue;
				}
				if (!string.IsNullOrWhiteSpace(rec.Id) && !seenIds.Add(rec.Id))
				{
					continue;
				}
				items.Add(ProjectConflict(rec));
			}
		}

		string kindFilter = (filterKind ?? "").Trim();
		if (kindFilter.Length > 0 && !string.Equals(kindFilter, "all", StringComparison.OrdinalIgnoreCase))
		{
			items = items.Where(i => string.Equals(i.Kind, kindFilter, StringComparison.OrdinalIgnoreCase)).ToList();
		}

		string npcFilter = (filterNpc ?? "").Trim();
		if (npcFilter.Length > 0)
		{
			items = items.Where(i =>
				string.Equals(i.NpcA, npcFilter, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(i.NpcB, npcFilter, StringComparison.OrdinalIgnoreCase)).ToList();
		}

		return items
			.OrderByDescending(i => i.Day)
			.ThenByDescending(i => i.Highlight)
			.ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
			.ToList();
	}

	private static LifeChronicleItem ProjectGoal(LifeGoal g, LifeGoalDef? def)
	{
		string npc = g.Npc.Trim();
		string goalTitle = def != null && !string.IsNullOrWhiteSpace(def.Goal) ? def.Goal.Trim() : g.Id;
		string lastNote = g.Notes?.LastOrDefault(n => !string.IsNullOrWhiteSpace(n))?.Trim() ?? "";

		if (string.Equals(g.Outcome, "done", StringComparison.OrdinalIgnoreCase))
		{
			int day = g.EndedDay >= 0 ? g.EndedDay : Math.Max(g.LastStepDay, g.StartedDay);
			return new LifeChronicleItem
			{
				Kind = "wish",
				Day = day,
				Title = $"{npc} 达成了心愿「{goalTitle}」",
				Summary = lastNote.Length > 0 ? lastNote : $"历经 {Math.Max(1, g.Stage)} 步努力，心愿终于实现。",
				NpcA = npc,
				NpcB = "",
				Highlight = true,
				RefId = g.Id
			};
		}

		if (string.Equals(g.Outcome, "dropped", StringComparison.OrdinalIgnoreCase))
		{
			int day = g.EndedDay >= 0 ? g.EndedDay : Math.Max(g.SetbackDay, Math.Max(g.LastStepDay, g.StartedDay));
			string droppedSetbackTitle = (g.SetbackTitle ?? "").Trim();
			string droppedSummary = lastNote.Length > 0
				? lastNote
				: droppedSetbackTitle.Length > 0
					? $"因「{droppedSetbackTitle}」未果，这件事暂时搁置。"
					: "这件事暂时告一段落。";
			return new LifeChronicleItem
			{
				Kind = "wish",
				Day = day,
				Title = $"{npc} 搁置了心愿「{goalTitle}」",
				Summary = droppedSummary,
				NpcA = npc,
				NpcB = "",
				Highlight = false,
				RefId = g.Id
			};
		}

		int stepDay = Math.Max(g.LastStepDay, g.StartedDay);
		string stepDesc = def != null && g.Stage > 0 && g.Stage <= def.Steps.Count ? def.Steps[g.Stage - 1] : "";
		string setbackTitle = (g.SetbackTitle ?? "").Trim();
		string setbackPrompt = (g.SetbackPrompt ?? "").Trim();
		string setbackOutcome = (g.SetbackOutcome ?? "").Trim().ToLowerInvariant();
		bool hasSetbackNote = lastNote.Contains("波折", StringComparison.OrdinalIgnoreCase)
			|| lastNote.Contains("挫折", StringComparison.OrdinalIgnoreCase)
			|| lastNote.Contains("受挫", StringComparison.OrdinalIgnoreCase)
			|| lastNote.Contains("救场", StringComparison.OrdinalIgnoreCase);
		bool hasSetback = g.SetbackActive
			|| hasSetbackNote
			|| setbackTitle.Length > 0
			|| setbackOutcome.Length > 0
			|| g.SetbackDay > 0;

		if (hasSetback)
		{
			int setbackDay = g.SetbackActive && g.SetbackDay > 0
				? g.SetbackDay
				: g.SetbackDay > 0
					? Math.Max(stepDay, g.SetbackDay)
					: stepDay;
			string setbackHeader = setbackOutcome switch
			{
				SetbackOutcomes.Delayed when !g.SetbackActive => $"{npc} 的心愿「{goalTitle}」因波折耽搁",
				SetbackOutcomes.Rescued when !g.SetbackActive => $"{npc} 化解了心愿「{goalTitle}」的波折",
				_ => $"{npc} 的心愿「{goalTitle}」遇到波折"
			};
			string title = setbackTitle.Length > 0 ? $"{setbackHeader}：{setbackTitle}" : setbackHeader;
			string summary = lastNote.Length > 0
				? lastNote
				: setbackPrompt.Length > 0
					? setbackPrompt
					: setbackTitle.Length > 0
						? setbackTitle
						: stepDesc.Length > 0 ? stepDesc : goalTitle;

			return new LifeChronicleItem
			{
				Kind = "wish",
				Day = setbackDay,
				Title = title,
				Summary = summary,
				NpcA = npc,
				NpcB = "",
				Highlight = g.SetbackActive,
				RefId = g.Id
			};
		}

		string normalTitle = g.Stage <= 0
			? $"{npc} 许下了心愿「{goalTitle}」"
			: $"{npc} 推进了心愿「{goalTitle}」（第 {g.Stage} 步）";

		string normalSummary = lastNote.Length > 0
			? lastNote
			: stepDesc.Length > 0 ? stepDesc : goalTitle;

		return new LifeChronicleItem
		{
			Kind = "wish",
			Day = stepDay,
			Title = normalTitle,
			Summary = normalSummary,
			NpcA = npc,
			NpcB = "",
			Highlight = false,
			RefId = g.Id
		};
	}

	private static LifeChronicleItem ProjectCouple(Couple c)
	{
		string a = c.A.Trim();
		string b = c.B.Trim();
		string refId = $"{a}|{b}";

		return (c.Phase ?? "").Trim().ToLowerInvariant() switch
		{
			CouplePhases.Married => new LifeChronicleItem
			{
				Kind = "romance",
				Day = c.WeddingDay >= 0 ? c.WeddingDay : c.Since,
				Title = $"{a} 与 {b} 喜结连理",
				Summary = "两人在镇上举办了婚礼，开启婚后同居与互相串门的新生活。",
				NpcA = a,
				NpcB = b,
				Highlight = true,
				RefId = refId
			},
			CouplePhases.Engaged => new LifeChronicleItem
			{
				Kind = "romance",
				Day = c.WeddingDay > 7 ? c.WeddingDay - 7 : c.Since,
				Title = $"{a} 与 {b} 订婚了",
				Summary = c.WeddingDay >= 0 ? $"两人定下婚约，计划在第 {c.WeddingDay} 天举办婚礼。" : "两人决定携手步入婚姻。",
				NpcA = a,
				NpcB = b,
				Highlight = true,
				RefId = refId
			},
			CouplePhases.BrokenUp => new LifeChronicleItem
			{
				Kind = "romance",
				Day = c.Since,
				Title = $"{a} 与 {b} 分手了",
				Summary = "感情积累了太多隔阂，两人最终各自退回朋友位置。",
				NpcA = a,
				NpcB = b,
				Highlight = false,
				RefId = refId
			},
			_ => new LifeChronicleItem
			{
				Kind = "romance",
				Day = c.Since,
				Title = $"{a} 与 {b} 开始交往",
				Summary = "两人暗生情愫，正式走到了一起。",
				NpcA = a,
				NpcB = b,
				Highlight = false,
				RefId = refId
			}
		};
	}

	private static LifeChronicleItem ProjectConflict(NpcConflictRecord r)
	{
		string a = string.IsNullOrWhiteSpace(r.NpcA) ? "村民甲" : r.NpcA.Trim();
		string b = string.IsNullOrWhiteSpace(r.NpcB) ? "村民乙" : r.NpcB.Trim();
		string stage = (r.Stage ?? "").Trim().ToLowerInvariant();
		int day = stage == ConflictStages.Resolved && r.ResolvedDay >= 0 ? r.ResolvedDay : r.StartedDay;

		string title = stage switch
		{
			ConflictStages.Resolved => $"{a} 与 {b} 化解矛盾",
			ConflictStages.Brawl => $"{a} 与 {b} 爆发当街冲突",
			ConflictStages.Quarrel => $"{a} 与 {b} 激烈争吵",
			_ => r.FromMarriage ? $"{a} 与 {b} 陷入婚后冷战" : $"{a} 与 {b} 陷入冷战"
		};

		string summary = !string.IsNullOrWhiteSpace(r.Reason) && !string.IsNullOrWhiteSpace(r.InterventionOutcome)
			? $"{r.Reason.Trim()}；{r.InterventionOutcome.Trim()}"
			: !string.IsNullOrWhiteSpace(r.InterventionOutcome)
				? r.InterventionOutcome.Trim()
				: !string.IsNullOrWhiteSpace(r.Reason)
					? r.Reason.Trim()
					: "两人之间气氛有些僵硬。";

		bool highlight = stage == ConflictStages.Brawl
			|| (stage == ConflictStages.Resolved && string.Equals(r.IntervenedKind, InterventionKinds.Mediate, StringComparison.OrdinalIgnoreCase));

		return new LifeChronicleItem
		{
			Kind = "conflict",
			Day = day,
			Title = title,
			Summary = summary,
			NpcA = a,
			NpcB = b,
			Highlight = highlight,
			RefId = r.Id
		};
	}

	private static string NormalizeIntervention(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
	{
		InterventionKinds.Mediate => InterventionKinds.Mediate,
		InterventionKinds.SideA => InterventionKinds.SideA,
		InterventionKinds.SideB => InterventionKinds.SideB,
		_ => InterventionKinds.Watch
	};

	private static float Clamp01(float v) => float.IsNaN(v) ? 0f : Math.Clamp(v, 0f, 1f);
}
