using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Stories;
using AISV.Core.Text;

namespace AISV.Core.Life;

/// <summary>一对村民的现况（从关系图读出来）。</summary>
public sealed record PairState(string A, string B, float Fondness, float Spark, float Strain);

/// <summary>每周推进一次：心愿往前走一步、感情往前走一步。</summary>
public static class LifeRules
{
	public const int TickDays = 7;

	/// <summary>同时最多几个心愿在推进。</summary>
	public const int MaxGoals = 6;

	/// <summary>同时最多几对在交往（含订婚、新婚）。</summary>
	public const int MaxNewCouples = 3;

	/// <summary>心愿卡了这么多周就硬往前推一步，免得永远不动。</summary>
	public const int StuckWeeks = 3;

	/// <summary>心愿中途触发波折的概率。</summary>
	public const double SetbackChance = 0.30;

	/// <summary>波折未在这么多天内解决，就会陷入耽搁或抱憾放弃。</summary>
	public const int SetbackDelayDays = 14;

	public static bool Due(LifeBook b, int today) => b.LastTick < 0 || today - b.LastTick >= TickDays;

	/// <summary>能开始的心愿：这位村民在镇上、没有进行中的心愿、这个心愿没做过、到年份了。</summary>
	public static List<LifeGoalDef> Startable(LifeCatalog c, LifeBook b, Func<string, bool> available, int year) =>
		c.Goals.Where(g => year >= g.FromYear && available(g.Npc) && b.Active(g.Npc) == null && b.Goals.All(x => !Same(x.Id, g.Id))).ToList();

	/// <summary>这周往前走一步的机会：心情好、你帮过、和人处得好都更容易；托你帮忙还没回音时慢一点。</summary>
	public static double StepChance(LifeGoal g, int mood, int closeFriends, bool waitingForHelp)
	{
		double p = 0.5 + Math.Min(g.Helped, 2) * 0.15 + Math.Clamp(mood, -100, 100) / 400.0 + Math.Min(closeFriends, 3) * 0.03;
		if (waitingForHelp)
		{
			p -= 0.2;
		}
		return Math.Clamp(p, 0.15, 0.95);
	}

	/// <summary>这周走不走一步（<paramref name="roll"/> 是 0～1 的随机数）。</summary>
	public static bool Steps(LifeGoal g, double chance, double roll, int today) => roll < chance || today - g.LastStepDay >= StuckWeeks * TickDays;

	/// <summary>往前走一步；走到最后一步就达成。返回是不是刚达成。</summary>
	public static bool Advance(LifeGoal g, LifeGoalDef def, int today)
	{
		if (g == null || def == null || !g.Active || def.Steps == null || def.Steps.Count == 0)
		{
			return false;
		}
		g.Stage = Math.Min(def.Steps.Count, g.Stage + 1);
		g.LastStepDay = today;
		if (g.Stage >= def.Steps.Count)
		{
			g.Outcome = "done";
			g.EndedDay = today;
			g.SetbackActive = false;
			g.BenefitActive = true;
			return true;
		}
		return false;
	}

	/// <summary>到了要托你帮忙的那一步（还没开口）。</summary>
	public static bool WantsHelp(LifeGoal g, LifeGoalDef def) =>
		g != null && def != null && def.Help != null && g.Active && g.Stage == def.Help.Step && string.IsNullOrEmpty(g.HelpRequest);

	/// <summary>取心愿波折定义；未显式配置时按帮忙物品或 250G 补救生成确定性方案。</summary>
	public static LifeSetbackDef ResolveSetbackDef(LifeGoalDef def, string? displayName = null)
	{
		if (def.Setback != null && !string.IsNullOrWhiteSpace(def.Setback.Title))
		{
			return def.Setback;
		}
		string who = string.IsNullOrWhiteSpace(displayName) ? def.Npc : displayName;
		bool hasHelp = def.Help != null && !string.IsNullOrWhiteSpace(def.Help.Item);
		return new LifeSetbackDef
		{
			Title = Tr.Get("life.setback.fallbackTitle", "{{name}}的心愿遇到波折", ("name", who)),
			Prompt = Tr.Get("life.setback.fallbackPrompt", "「{{goal}}」推进到一半出了点状况，顺手搭把手就能稳住节奏。", ("goal", def.Goal)),
			RescueCost = 250,
			RescueItem = hasHelp ? def.Help!.Item : "",
			RescueAmount = hasHelp ? Math.Max(1, def.Help!.Amount) : 0,
			DelayNote = Tr.Get("life.note.setbackDelayFallback", "耽搁了一阵子，只好重新收拾心情再往下走。")
		};
	}

	/// <summary>取心愿完成后的长期回馈定义；未显式配置时生成确定性余韵。</summary>
	public static LifeBenefitDef ResolveBenefitDef(LifeGoalDef def, string? displayName = null)
	{
		if (def.Benefit != null && !string.IsNullOrWhiteSpace(def.Benefit.Title))
		{
			return def.Benefit;
		}
		string who = string.IsNullOrWhiteSpace(displayName) ? def.Npc : displayName;
		return new LifeBenefitDef
		{
			Id = $"{def.Id}_benefit",
			Title = Tr.Get("life.benefit.fallbackTitle", "{{goal}}的余韵", ("goal", def.Goal)),
			Summary = Tr.Get("life.benefit.fallbackSummary", "{{name}}心愿成真，镇上的氛围也更踏实温暖了。", ("name", who)),
			Kind = "mood",
			Value = 5
		};
	}

	/// <summary>心愿进行到中段时尝试触发一次波折（30% 概率）；每个心愿至多骰一次。</summary>
	public static bool TryTriggerSetback(LifeGoal g, LifeGoalDef def, int today, double roll, string? displayName = null)
	{
		if (!g.Active || g.SetbackActive || g.SetbackRolled || g.Stage < 1 || g.Stage >= def.Steps.Count)
		{
			return false;
		}
		g.SetbackRolled = true;
		if (roll >= SetbackChance)
		{
			return false;
		}
		LifeSetbackDef s = ResolveSetbackDef(def, displayName);
		g.SetbackActive = true;
		g.SetbackDay = today;
		g.SetbackTitle = s.Title;
		g.SetbackPrompt = s.Prompt;
		g.SetbackOutcome = SetbackOutcomes.None;
		return true;
	}

	/// <summary>及时补救波折：解除卡顿并推后最近进展日期，玩家出手额外记为一次帮忙。</summary>
	public static bool ResolveSetbackRescue(LifeGoal g, LifeGoalDef def, int today, bool byPlayer)
	{
		if (!g.Active || !g.SetbackActive)
		{
			return false;
		}
		g.SetbackActive = false;
		g.SetbackOutcome = SetbackOutcomes.Rescued;
		g.RescuedByPlayer = byPlayer;
		g.LastStepDay = today;
		if (byPlayer)
		{
			g.Helped++;
		}
		return true;
	}

	/// <summary>波折超过 <see cref="SetbackDelayDays"/> 天未处理：转为耽搁，或在坏骰时抱憾放弃。</summary>
	public static string? ResolveSetbackTimeout(LifeGoal g, LifeGoalDef def, int today, double roll)
	{
		if (!g.Active || !g.SetbackActive || today - g.SetbackDay < SetbackDelayDays)
		{
			return null;
		}
		g.SetbackActive = false;
		if (roll < 0.35)
		{
			g.Outcome = "dropped";
			g.SetbackOutcome = SetbackOutcomes.Regret;
			g.EndedDay = today;
			return SetbackOutcomes.Regret;
		}
		g.SetbackOutcome = SetbackOutcomes.Delayed;
		g.LastStepDay = today;
		return SetbackOutcomes.Delayed;
	}

	/// <summary>补全旧版（schema 1）存档读取后的心愿状态，确保已达成心愿激活长期回馈且已结束心愿不再处于波折卡住状态。</summary>
	public static bool BackfillLoadedBook(LifeBook? book)
	{
		if (book == null || book.Goals == null)
		{
			return false;
		}
		bool changed = false;
		foreach (LifeGoal g in book.Goals)
		{
			if (g == null)
			{
				continue;
			}
			if (string.Equals(g.Outcome, "done", StringComparison.OrdinalIgnoreCase))
			{
				if (!g.BenefitActive)
				{
					g.BenefitActive = true;
					changed = true;
				}
				if (g.SetbackActive)
				{
					g.SetbackActive = false;
					changed = true;
				}
			}
			else if (string.Equals(g.Outcome, "dropped", StringComparison.OrdinalIgnoreCase) && g.SetbackActive)
			{
				g.SetbackActive = false;
				changed = true;
			}
		}
		return changed;
	}

	/// <summary>列出所有已达成且正在生效的长期回馈；同时兼容补全旧版存档中尚未标记激活的已完成心愿。</summary>
	public static List<(LifeGoal Goal, LifeGoalDef Def, LifeBenefitDef Benefit)> ActiveBenefits(LifeBook book, LifeCatalog catalog, Func<string, string>? display = null)
	{
		List<(LifeGoal, LifeGoalDef, LifeBenefitDef)> list = new List<(LifeGoal, LifeGoalDef, LifeBenefitDef)>();
		if (book == null || catalog == null || book.Goals == null)
		{
			return list;
		}
		foreach (LifeGoal g in book.Goals)
		{
			if (g == null)
			{
				continue;
			}
			bool completed = string.Equals(g.Outcome, "done", StringComparison.OrdinalIgnoreCase);
			if (completed && !g.BenefitActive)
			{
				g.BenefitActive = true;
			}
			if ((completed || (g.BenefitActive && !string.Equals(g.Outcome, "dropped", StringComparison.OrdinalIgnoreCase)))
				&& catalog.Get(g.Id) is LifeGoalDef def)
			{
				list.Add((g, def, ResolveBenefitDef(def, display?.Invoke(def.Npc))));
			}
		}
		return list;
	}

	// ---------------- 八卦多变体 ----------------

	public const int GoalStartVariantCount = 8;

	public const int GossipVariantCount = 3;

	/// <summary>稳定的 FNV-1a 字符串哈希，跨平台结果一致。</summary>
	public static uint StableHash(string text)
	{
		uint hash = 2166136261u;
		if (!string.IsNullOrEmpty(text))
		{
			foreach (char ch in text)
			{
				hash ^= ch;
				hash *= 16777619u;
			}
		}
		hash ^= hash >> 16;
		hash *= 0x7feb352du;
		hash ^= hash >> 15;
		return hash;
	}

	/// <summary>按稳定哈希选句；若与上一次索引冲突则顺延一位，避免连续撞句。</summary>
	public static int PickVariant(string seed, int count, int lastIndex = -1)
	{
		if (count <= 1)
		{
			return 0;
		}
		int idx = (int)(StableHash(seed) % (uint)count);
		if (idx == lastIndex)
		{
			idx = (idx + 1) % count;
		}
		return idx;
	}

	/// <summary>按稳定哈希选句并避开最近用过的索引集合。</summary>
	public static int PickVariant(string seed, int count, IReadOnlyCollection<int>? recent)
	{
		if (count <= 1)
		{
			return 0;
		}
		int start = (int)(StableHash(seed) % (uint)count);
		if (recent == null || recent.Count == 0)
		{
			return start;
		}
		for (int offset = 0; offset < count; offset++)
		{
			int candidate = (start + offset) % count;
			if (!recent.Contains(candidate))
			{
				return candidate;
			}
		}
		return start;
	}

	public static string GoalStartGossip(string name, string goal, int variant) => Mod(variant, GoalStartVariantCount) switch
	{
		1 => Tr.Get("life.gossip.start.1", "{{name}}最近干劲十足，一门心思想着{{goal}}。", ("name", name), ("goal", goal)),
		2 => Tr.Get("life.gossip.start.2", "酒馆里有人聊起，{{name}}心里一直惦记着{{goal}}呢。", ("name", name), ("goal", goal)),
		3 => Tr.Get("life.gossip.start.3", "路过广场时听见{{name}}念叨，这阵子盼着能{{goal}}。", ("name", name), ("goal", goal)),
		4 => Tr.Get("life.gossip.start.4", "这几天{{name}}眼里亮亮的，原来是打定主意想{{goal}}。", ("name", name), ("goal", goal)),
		5 => Tr.Get("life.gossip.start.5", "镇上都在传，{{name}}这回是铁了心想{{goal}}。", ("name", name), ("goal", goal)),
		6 => Tr.Get("life.gossip.start.6", "瞧{{name}}最近那副上心的劲头，八成是盼着{{goal}}。", ("name", name), ("goal", goal)),
		7 => Tr.Get("life.gossip.start.7", "前两天{{name}}跟人聊起心愿，说最想{{goal}}。", ("name", name), ("goal", goal)),
		_ => Tr.Get("life.gossip.start", "听说{{name}}想{{goal}}，已经开始张罗了。", ("name", name), ("goal", goal))
	};

	public static string DatingGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.dating.1", "镇上传开了，{{a}}和{{b}}最近走得格外近，原来已经在交往了。", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.dating.2", "傍晚有人撞见{{a}}和{{b}}并肩聊天，两人看样子是正式在一起了。", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.dating", "{{a}}和{{b}}在一起了！好几个人看见他们晚上一起散步。", ("a", a), ("b", b))
	};

	public static string EngagedGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.engaged.1", "好消息传遍小镇，{{a}}和{{b}}已经订婚，下周就在镇广场办婚礼！", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.engaged.2", "酒馆里都在道喜呢——{{a}}和{{b}}定下婚事了，下周镇广场见！", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.engaged", "{{a}}向{{b}}求婚了，{{b}}答应了！婚礼下周在镇广场办。", ("a", a), ("b", b))
	};

	public static string MarriedGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.married.1", "镇广场今天热闹极了，{{a}}和{{b}}在大家的祝福声里结为夫妻。", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.married.2", "花拱门下掌声一片，{{a}}和{{b}}今天正式喜结连理啦。", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.married", "{{a}}和{{b}}今天在镇广场办了婚礼，刘易斯镇长主持，全镇的人都去了。", ("a", a), ("b", b))
	};

	public static string CohabitGossip(string mover, string home, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.cohabit.1", "这几天帮着搬家挺热闹，{{mover}}已经收拾好行李住进{{home}}了。", ("mover", mover), ("home", home)),
		2 => Tr.Get("life.gossip.cohabit.2", "路过{{home}}时瞧见屋里添了不少新物件，{{mover}}正式搬过来一起过日子啦。", ("mover", mover), ("home", home)),
		_ => Tr.Get("life.gossip.cohabit", "{{mover}}婚后搬进了{{home}}，正式开始同居生活。", ("mover", mover), ("home", home))
	};

	public static string BrokenUpGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.brokenUp.1", "真让人唏嘘，{{a}}和{{b}}还是分开了，最近各自闷着头忙活。", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.brokenUp.2", "听说{{a}}和{{b}}结束了这段感情，镇上聊起这事都有点惋惜。", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.brokenUp", "{{a}}和{{b}}分手了。两个人最近见面都绕着走。", ("a", a), ("b", b))
	};

	public static string SetbackDelayedGossip(string name, string goal, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.setbackDelayed.1", "前阵子出了点岔子，{{name}}想{{goal}}的计划只好先缓一缓。", ("name", name), ("goal", goal)),
		2 => Tr.Get("life.gossip.setbackDelayed.2", "听人提起，{{name}}在「{{goal}}」上碰了点壁，进度慢了下来。", ("name", name), ("goal", goal)),
		_ => Tr.Get("life.gossip.setbackDelayed", "{{name}}的心愿「{{goal}}」因波折耽搁了些时日。", ("name", name), ("goal", goal))
	};

	public static string ColdWarStartGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.coldWarStart.1", "这两天{{a}}和{{b}}闹了些别扭，家里气氛一下子冷了下来。", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.coldWarStart.2", "有人注意到{{a}}和{{b}}最近各走各的，看样子小两口在冷战呢。", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.coldWarStart", "{{a}}和{{b}}婚后起了龃龉，最近进入了冷战。", ("a", a), ("b", b))
	};

	public static string ColdWarHealGossip(string a, string b, int variant) => Mod(variant, GossipVariantCount) switch
	{
		1 => Tr.Get("life.gossip.coldWarHeal.1", "闹了几天的别扭总算翻篇了，{{a}}和{{b}}又有说有笑地走在一起。", ("a", a), ("b", b)),
		2 => Tr.Get("life.gossip.coldWarHeal.2", "看来{{a}}和{{b}}已经和好如初，屋里又重新热闹起来啦。", ("a", a), ("b", b)),
		_ => Tr.Get("life.gossip.coldWarHeal", "{{a}}和{{b}}解开了心结，婚后生活重新融洽起来。", ("a", a), ("b", b))
	};

	private static int Mod(int value, int count) => count <= 1 ? 0 : ((value % count) + count) % count;

	// ---------------- 感情 ----------------

	/// <summary>两个人能不能开始交往：都单身、不是你的恋人、都同意谈恋爱（规则由外面判断）。</summary>
	public static bool CanPair(LifeBook b, string a, string bName, Func<string, string, bool> romanceAllowed, Func<string, bool> taken) =>
		!Same(a, bName) && b.CoupleOf(a) == null && b.CoupleOf(bName) == null && !taken(a) && !taken(bName) && romanceAllowed(a, bName)
		&& !b.Couples.Any(c => c.Phase == CouplePhases.BrokenUp && c.Has(a) && c.Has(bName));

	/// <summary>暗生好感的一对里挑一对开始交往（火花最大的）。</summary>
	public static PairState? NewCouple(IEnumerable<PairState> crushes, LifeBook b, Func<string, string, bool> romanceAllowed, Func<string, bool> taken)
	{
		if (b.Couples.Count(c => c.Together) >= MaxNewCouples)
		{
			return null;
		}
		return crushes.Where(p => p.Spark >= 0.3f && p.Strain < 0.4f && CanPair(b, p.A, p.B, romanceAllowed, taken)).OrderByDescending(p => p.Spark + p.Fondness).FirstOrDefault();
	}

	/// <summary>
	/// 一对这周怎么走：交往满三周且感情好 → 订婚；订婚后一周办婚礼 → 结婚；紧张太多 → 分手。返回新的阶段（不变返回 null）。
	/// </summary>
	public static string? NextPhase(Couple c, PairState now, int today, double roll)
	{
		switch (c.Phase)
		{
			case CouplePhases.Dating:
				if (now.Strain >= 0.5f && roll < 0.5)
				{
					return CouplePhases.BrokenUp;
				}
				if (today - c.Since >= 21 && now.Fondness >= 0.45f && now.Strain < 0.35f && roll < 0.35)
				{
					return CouplePhases.Engaged;
				}
				return null;
			case CouplePhases.Engaged:
				if (now.Strain >= 0.6f && roll < 0.3)
				{
					return CouplePhases.BrokenUp;
				}
				return c.WeddingDay >= 0 && today >= c.WeddingDay ? CouplePhases.Married : null;
			default:
				return null;
		}
	}

	/// <summary>在一起的这一周：感情慢慢变深。</summary>
	public static (float Fondness, float Spark) Grow(PairState p) => (Math.Min(1f, p.Fondness + 0.04f), Math.Min(1f, p.Spark + 0.02f));

	// ---------------- 约会 ----------------

	/// <summary>晚上约会的地方：两人各站一格、面对面。</summary>
	public static readonly IReadOnlyList<DatePlace> DatePlaces = new[]
	{
		new DatePlace("星之果实酒吧", "Saloon", 15, 21, 1, 16, 21, 3),
		new DatePlace("镇上的河边", "Town", 68, 58, 1, 69, 58, 3),
		new DatePlace("海滩", "Beach", 40, 22, 1, 41, 22, 3),
		new DatePlace("山里的湖边", "Mountain", 47, 25, 1, 48, 25, 3)
	};

	public const int DateStart = 1900;

	public const int DateEnd = 2130;

	/// <summary>晚上要在酒吧干活的，不约出去。</summary>
	public static bool WorksEvenings(string npc) => npc is "Gus" or "Emily";

	// ---------------- 结局戏 ----------------

	/// <summary>达成后这么多天内去那里都能看到。</summary>
	public const int EndingDays = 7;

	/// <summary>几点到几点去能碰上：酒吧是晚上，别的地方是白天。</summary>
	public static (int From, int To) EndingHours(string location) => string.Equals(location, "Saloon", StringComparison.OrdinalIgnoreCase) ? (1700, 2400) : (900, 1800);

	/// <summary>每个地方演结局戏的空地（主角站的那一格）。</summary>
	public static (int X, int Y) Stage(string location) => location switch
	{
		"Saloon" => (21, 20),
		"Beach" => (36, 21),
		"ArchaeologyHouse" => (14, 11),
		"Mountain" => (16, 28),
		"Forest" => (104, 33),
		_ => (30, 64)
	};

	/// <summary>
	/// 结局戏的站位：主角在 (x, y) 面朝大家，两边的人侧身看着主角，后排的人面朝主角，农夫站在最前面；镜头对着主角下面一格。
	/// <paramref name="speakers"/> 是按开口顺序排好的人（和 <see cref="ConclusionScript.Build"/> 一样），主角不管第几个开口都站中间。
	/// </summary>
	public static ConclusionScript.Layout EndingLayout(int x, int y, IReadOnlyList<string> speakers, string hero)
	{
		Queue<ConclusionScript.Spot> around = new Queue<ConclusionScript.Spot>(new[]
		{
			new ConclusionScript.Spot(x - 2, y + 1, 1), new ConclusionScript.Spot(x + 2, y + 1, 3), new ConclusionScript.Spot(x - 1, y + 2, 0),
			new ConclusionScript.Spot(x + 1, y + 2, 0), new ConclusionScript.Spot(x - 3, y + 2, 1), new ConclusionScript.Spot(x + 3, y + 2, 3)
		});
		List<ConclusionScript.Spot> spots = speakers.Select(s => Same(s, hero) ? new ConclusionScript.Spot(x, y, 2) : around.Count > 0 ? around.Dequeue() : new ConclusionScript.Spot(x + 4, y + 1, 3)).ToList();
		return new ConclusionScript.Layout(x, y + 1, new ConclusionScript.Spot(x, y + 3, 0), spots.Count > 0 ? spots : new[] { new ConclusionScript.Spot(x, y, 2) });
	}

	/// <summary>道具左上角在哪一格：底边正中对着主角往右 dx、往下 dy 格。</summary>
	public static (int X, int Y) PropAt(int heroX, int heroY, int dx, int dy, int width, int height)
	{
		int cols = Math.Max(1, (width + 15) / 16), rows = Math.Max(1, (height + 15) / 16);
		return (heroX + dx - (cols - 1) / 2, heroY + dy - rows + 1);
	}

	public static bool EndingDue(LifeGoal g, LifeGoalDef def, string here, int today, int time)
	{
		(int from, int to) = EndingHours(def.Ending.Location);
		return g.Outcome == "done" && !g.EndingShown && today - g.EndedDay <= EndingDays
			&& string.Equals(here, def.Ending.Location, StringComparison.OrdinalIgnoreCase) && time >= from && time < to;
	}

	/// <summary>"谁|说什么|心情" → 台词；只留到场的人说的。</summary>
	public static List<ConclusionLine> Lines(IEnumerable<string> raw, IReadOnlyCollection<string> cast) => raw
		.Select(l => l.Split('|'))
		.Where(p => p.Length >= 2 && p[1].Trim().Length > 0 && cast.Any(c => Same(c, p[0].Trim())))
		.Select(p => new ConclusionLine { Who = cast.First(c => Same(c, p[0].Trim())), Line = p[1].Trim(), Feeling = p.Length > 2 ? p[2].Trim() : "neutral" })
		.ToList();

	/// <summary>
	/// 事件里摆一张静止的道具图（每格 16 像素，按游戏的 4 倍画）：贴图里 (sx, sy) 起 width x height 的一块，左上角在 (x, y) 格，前后层次按最下面那一排算。
	/// 贴图名里的 / 换成 \，免得被当成命令分隔符。
	/// </summary>
	public static string PropCommand(string asset, int sx, int sy, int width, int height, int x, int y)
	{
		int rows = Math.Max(1, (height + 15) / 16);
		return $"/temporaryAnimatedSprite {asset.Replace('/', '\\')} {sx} {sy} {width} {height} 999999 1 0 {x} {y} false false {y + rows - 1} 0 1 0 0 0";
	}

	/// <summary>
	/// 道具写成"原版贴图@x,y,宽,高"时用原版素材的那一块（比如 TileSheets/Craftables@64,448,16,32）；不是这种写法返回 null。
	/// </summary>
	public static (string Asset, int X, int Y, int W, int H)? VanillaProp(string prop)
	{
		int at = prop.IndexOf('@');
		if (at <= 0)
		{
			return null;
		}
		int[] n = prop[(at + 1)..].Split(',').Select(p => int.TryParse(p.Trim(), out int v) ? v : -1).ToArray();
		return n.Length == 4 && n.All(v => v >= 0) && n[2] > 0 && n[3] > 0 ? (prop[..at].Trim(), n[0], n[1], n[2], n[3]) : null;
	}

	/// <summary>原版婚礼的位置（镇上，新人站的那一格）。</summary>
	public const int WeddingX = 27;

	public const int WeddingY = 63;

	/// <summary>
	/// 原版婚礼的布置（LooseSprites/Cursors 里的花拱门和四根花柱，位置照原版）：拱门上半截挡在人前面，下半截和前排花柱铺在地上。
	/// </summary>
	public static string WeddingDecor() =>
		"/temporaryAnimatedSprite LooseSprites\\Cursors 540 1196 98 48 99999 1 99999 25 59 false false 150 0 1 0 0 0"
		+ "/temporaryAnimatedSprite LooseSprites\\Cursors 540 1244 98 31 99999 1 99999 25 62 false false 0 0 1 0 0 0"
		+ "/temporaryAnimatedSprite LooseSprites\\Cursors 527 1249 12 25 99999 1 99999 24 62 false false 0 0 1 0 0 0"
		+ "/temporaryAnimatedSprite LooseSprites\\Cursors 527 1249 12 25 99999 1 99999 32 62 false false 0 0 1 0 0 0"
		+ "/temporaryAnimatedSprite LooseSprites\\Cursors 527 1249 12 25 99999 1 99999 24 69 false false 150 0 1 0 0 0"
		+ "/temporaryAnimatedSprite LooseSprites\\Cursors 527 1249 12 25 99999 1 99999 32 69 false false 150 0 1 0 0 0";

	/// <summary>
	/// 婚礼的站位，照原版：新人在 (x, y) 并排面朝大家，主婚人在他们前面一格面朝新人，宾客在后面几排，农夫站在宾客中间。
	/// <paramref name="speakers"/> 是按开口顺序排好的人（和 <see cref="ConclusionScript.Build"/> 一样），返回每人的位置。
	/// </summary>
	public static ConclusionScript.Layout WeddingLayout(int x, int y, IReadOnlyList<string> speakers, string a, string b, string officiant)
	{
		Queue<ConclusionScript.Spot> guests = new Queue<ConclusionScript.Spot>(new[]
		{
			new ConclusionScript.Spot(x - 1, y + 2, 0), new ConclusionScript.Spot(x + 2, y + 2, 0), new ConclusionScript.Spot(x - 2, y + 3, 0),
			new ConclusionScript.Spot(x + 3, y + 3, 0), new ConclusionScript.Spot(x - 1, y + 4, 0), new ConclusionScript.Spot(x + 2, y + 4, 0)
		});
		List<ConclusionScript.Spot> spots = speakers.Select(s =>
			Same(s, officiant) ? new ConclusionScript.Spot(x, y + 1, 0)
			: Same(s, a) ? new ConclusionScript.Spot(x, y, 2)
			: Same(s, b) ? new ConclusionScript.Spot(x + 1, y, 2)
			: guests.Count > 0 ? guests.Dequeue() : new ConclusionScript.Spot(x + 4, y + 2, 0)).ToList();
		return new ConclusionScript.Layout(x, y + 1, new ConclusionScript.Spot(x + 1, y + 3, 0), spots.Count > 0 ? spots : new[] { new ConclusionScript.Spot(x, y + 1, 0) });
	}

	/// <summary>为成年自创 NPC 确定性合成合法的人生心愿（含 3 步进展、求助、波折、回馈与安全舞台结局）。</summary>
	public static LifeGoalDef SynthesizeCustomGoal(string npcId, string displayName, string? occupation, string? traits, string? homeRegion)
	{
		string id = string.IsNullOrWhiteSpace(npcId) ? "AISV_Villager" : npcId.Trim();
		string name = string.IsNullOrWhiteSpace(displayName) ? id : displayName.Trim();
		string occ = (occupation ?? "").Trim();
		string tr = (traits ?? "").Trim();
		string reg = (homeRegion ?? "").Trim();
		string goalId = "custom_goal_" + id;

		(string goal, string s1, string s2, string s3, string helpItem, int helpAmt, string helpAsk, string helpThanks, string stage, string setbackTitle, string setbackPrompt, string benefitTitle, string benefitSummary) =
			MatchCustomGoalBlueprint(occ, tr, reg, name, id);

		return new LifeGoalDef
		{
			Id = goalId,
			Npc = id,
			Goal = goal,
			FromYear = 1,
			Steps = new List<string> { s1, s2, s3 },
			Help = new LifeHelp
			{
				Step = 2,
				Item = helpItem,
				Amount = helpAmt,
				Ask = helpAsk,
				Thanks = helpThanks
			},
			Setback = new LifeSetbackDef
			{
				Title = setbackTitle,
				Prompt = setbackPrompt,
				RescueCost = 250,
				RescueItem = helpItem,
				RescueAmount = helpAmt,
				DelayNote = $"{name}暂时放缓了节奏，调整好状态后再继续推进。"
			},
			Benefit = new LifeBenefitDef
			{
				Id = goalId + "_benefit",
				Title = benefitTitle,
				Summary = benefitSummary,
				Kind = "mood",
				Value = 5
			},
			Ending = new LifeEnding
			{
				Location = stage,
				Cast = new List<string> { id },
				Lines = new List<string>
				{
					$"{id}|终于走到这一天了，「{goal}」总算成形啦！|happy",
					$"{id}|一路上少不了大家的照应，心里真是说不出的踏实。|happy",
					$"{id}|以后在鹈鹕镇的日子，我也想继续把这份心意分享给大家！|happy"
				}
			}
		};
	}

	private static (string Goal, string S1, string S2, string S3, string HelpItem, int HelpAmt, string HelpAsk, string HelpThanks, string Stage, string SetbackTitle, string SetbackPrompt, string BenefitTitle, string BenefitSummary)
		MatchCustomGoalBlueprint(string occ, string traits, string homeRegion, string name, string id)
	{
		static bool Any(string src, params string[] keys)
		{
			for (int i = 0; i < keys.Length; i++)
			{
				if (src.Contains(keys[i], StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}

		if (Any(occ, "草药", "植物", "botanist", "herb", "florist"))
		{
			return (
				"编一本鹈鹕镇草木图鉴",
				"去林间采集当季草药并整理压花标本",
				"对照季节手绘叶片脉络并核对药性笔记",
				"装订成册并邀请乡亲们翻看草木图鉴",
				"(O)771", 5, "能帮我带点纤维来装订标本册吗？", "太好了，这下封面就能牢牢装订起来了！",
				"Forest",
				"标本受潮发卷",
				$"「编一本鹈鹕镇草木图鉴」的几页干花标本受了潮，帮{name}补齐材料就能挽救回来。",
				"山谷草木手记",
				$"{name}完成了草木图鉴，镇上的人对山野草木更有兴致了。"
			);
		}
		if (Any(occ, "面包", "甜点", "厨", "baker", "chef", "cook"))
		{
			return (
				"推出一款星露谷限定甜点",
				"反复调试面团比例和当季果酱风味",
				"准备试吃小样并听取老顾客们的意见",
				"在星之果实餐吧办一场热闹的新品试吃会",
				"(O)246", 3, "手头的小麦粉快用完了，能帮我带几袋吗？", "有这批好面粉，这炉点心一定香飘整条街！",
				"Saloon",
				"烤炉火候失稳",
				$"「推出一款星露谷限定甜点」试烤时火候出了岔子，搭把手就能重新烤出完美成品。",
				"小镇限定点心",
				$"{name}的新点心大受欢迎，餐吧里多了阵阵甜香。"
			);
		}
		if (Any(occ, "乐手", "音乐", "musician", "bard", "singer"))
		{
			return (
				"在餐吧办一场自己的专场演出",
				"把在山谷听见的风声雨声写成新旋律",
				"每晚排练曲目并找大家试听定调",
				"在星之果实餐吧登台奏响整场山谷新曲",
				"(O)388", 5, "想修一修手头的琴架，能匀我几块木材吗？", "谢啦，这下上台演奏稳当多了！",
				"Saloon",
				"琴弦临场断响",
				$"「在餐吧办一场自己的专场演出」排练时乐器出了小状况，帮{name}应急修整就能准时开演。",
				"山谷夜曲余音",
				$"{name}的专场演出掌声不断，夜晚的餐吧格外温暖。"
			);
		}
		if (Any(occ, "钓", "海湾", "渔", "angler", "fish"))
		{
			return (
				"写一本山谷四季渔获手记",
				"清晨守在海湾码头记录潮汐与鱼群动向",
				"整理不同天气下的抛竿点位和饵料心得",
				"在沙滩码头与大家分享完整的四季渔获手记",
				"(O)388", 5, "码头边少了个顺手的小木凳，能带点木材吗？", "太顺手了，这下记笔记舒服多了！",
				"Beach",
				"海风掀翻手稿",
				$"「写一本山谷四季渔获手记」的几页海图被海风吹乱了，帮{name}补齐工具就能整理复原。",
				"海湾垂钓指南",
				$"{name}的渔获手记成了镇上钓客们津津乐道的秘籍。"
			);
		}
		if (Any(occ, "记录", "学者", "档案", "archivist", "scholar") || Any(traits, "看书", "bookish"))
		{
			return (
				"编撰一份鹈鹕镇风物志",
				"走访镇上各家收集老故事与手写剪报",
				"在博物馆伏案校对年代与地名注释",
				"把装订好的鹈鹕镇风物志赠予博物馆陈列",
				"(O)330", 3, "制作印泥封蜡缺些黏土，能顺手带一点吗？", "正是我要的质地，风物志就差这最后一道封章！",
				"ArchaeologyHouse",
				"旧档页码错乱",
				$"「编撰一份鹈鹕镇风物志」整理到一半散了页码，搭把手就能重新编排妥当。",
				"鹈鹕镇风物志",
				$"{name}编撰的风物志陈列在博物馆里，大家都很珍惜这份共同记忆。"
			);
		}
		if (Any(occ, "手工", "工匠", "画师", "艺术", "artisan", "craft", "painter", "artist"))
		{
			return (
				"在镇广场办一场手作艺术小展",
				"挑选最满意的作品打磨细节与装裱",
				"在广场空地试摆展台并写好每件作品的小故事",
				"迎着晴空揭幕小展，请乡亲们细细观赏",
				"(O)388", 5, "搭展台还差几块结实的木材，能帮我带点吗？", "太感谢了，这下每件作品都有稳稳的展架啦！",
				"Town",
				"展架临时松动",
				$"「在镇广场办一场手作艺术小展」布展时木架松动了，帮{name}加固一下就能如期开幕。",
				"镇广场艺术小展",
				$"{name}的作品赢得了满堂喝彩，广场氛围变得更有生气了。"
			);
		}
		if (Any(occ, "冒险", "矿", "剑", "adventurer", "miner", "explorer"))
		{
			return (
				"绘制一份山谷野外探险图谱",
				"沿矿洞与林地实地踏勘并标记安全营地",
				"把怪物习性与矿脉分布整理成简明图示",
				"在镇广场与大家交流这份实用的探险图谱",
				"(O)390", 5, "沿途要做几处指路石标，能带点石头给我吗？", "稳妥多了，以后进山探路心里更有底！",
				"Town",
				"探路装备受损",
				$"「绘制一份山谷野外探险图谱」半途磨坏了随身器具，帮{name}补给一番就能继续绘制。",
				"山谷探险图谱",
				$"{name}的探险图谱让小镇的冒险氛围热闹了不少。"
			);
		}

		string fallbackStage = homeRegion.Trim().ToLowerInvariant() switch
		{
			"beach" => "Beach",
			"forest" => "Forest",
			"saloon" => "Saloon",
			"archaeologyhouse" => "ArchaeologyHouse",
			_ => (StableHash(id) % 2u == 0u) ? "Town" : "Saloon"
		};
		return (
			"在鹈鹕镇办一场邻里分享会",
			"四处走动倾听乡亲们的日常趣事与心愿",
			"用心准备茶点与小礼物布置聚会角落",
			"把大家聚在一块儿热热闹闹地办成分享会",
			"(O)388", 5, "布置场地还差一点木材，能帮我带几块吗？", "太贴心了，聚会一定能办得暖融融的！",
			fallbackStage,
			"场地布置遇到小插曲",
			$"「在鹈鹕镇办一场邻里分享会」筹备时手头紧了一点，顺手帮{name}一把就能圆满办成。",
			"暖心邻里聚会",
			$"{name}办的邻里分享会让镇上大家的距离又近了不少。"
		);
	}

	private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>约会的地方：两人的位置和朝向。</summary>
public sealed record DatePlace(string Name, string Location, int AX, int AY, int AFacing, int BX, int BY, int BFacing);
