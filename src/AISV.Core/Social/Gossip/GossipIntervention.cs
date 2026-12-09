using System;
using System.Text;
using AISV.Core.Text;

namespace AISV.Core.Social.Gossip;

/// <summary>玩家干预镇上八卦的方式。</summary>
public enum GossipInterventionKind
{
	Clarify,
	PressStatement,
	CounterRumor
}

/// <summary>借流言反击时的切入角度。</summary>
public enum CounterRumorAngle
{
	PromoteMart,
	UndercutPierre,
	ShiftFocus
}

/// <summary>一次八卦干预的结算结果。</summary>
public sealed record GossipInterventionOutcome(
	bool Ok,
	bool Backfired,
	string Code,
	string Summary,
	int GoldDelta,
	int FriendshipDelta,
	float MartBoostDelta);

/// <summary>八卦干预纯规则：当面澄清、周报发声明、借流言反击的概率与结算（不依赖游戏 API）。</summary>
public static class GossipIntervention
{
	public const int StatementCost = 500;

	public const int MaxCounterPerDay = 1;

	private const ulong FnvOffsetBasis = 14695981039346656037UL;
	private const ulong FnvPrime = 1099511628211UL;

	/// <summary>当面澄清成功率：好感与在场加成，传闻失真度越高越难澄清，钳位在 0.30～0.95。</summary>
	public static float ClarifyChance(int hearts, bool nearby, float warp) =>
		Math.Clamp(0.55f + hearts * 0.04f + (nearby ? 0.25f : 0f) - warp * 0.20f, 0.30f, 0.95f);

	/// <summary>借流言反击翻车率：快嘴村民知情、近期反击次数多会增加翻车，传话人好感高可降低风险，钳位在 0.12～0.65。</summary>
	public static float BackfireChance(bool fastSpreaderAware, int recentCounters, int carrierHearts) =>
		Math.Clamp(0.22f + (fastSpreaderAware ? 0.12f : 0f) + recentCounters * 0.15f - carrierHearts * 0.015f, 0.12f, 0.65f);

	/// <summary>基于 FNV-1a 的确定性掷骰，返回 [0, 1) 区间浮点数。</summary>
	public static float Roll(string seedKey, int day, ulong gameId)
	{
		string payload = $"{seedKey ?? ""}|{day}|{gameId}";
		ulong hash = FnvOffsetBasis;
		foreach (byte b in Encoding.UTF8.GetBytes(payload))
		{
			hash ^= b;
			hash *= FnvPrime;
		}
		uint top24 = (uint)(hash >> 40);
		return top24 / 16777216.0f;
	}

	/// <summary>结算“当面澄清”：按好感、是否在场、传闻失真度决定能否说服对方。</summary>
	public static GossipInterventionOutcome ResolveClarify(
		string key,
		int hearts,
		bool nearby,
		float warp,
		int day,
		ulong gameId,
		string npcDisplay)
	{
		string who = string.IsNullOrWhiteSpace(npcDisplay)
			? Tr.Get("gossip.intervene.someone", "对方")
			: npcDisplay.Trim();
		float chance = ClarifyChance(hearts, nearby, warp);
		float roll = Roll($"clarify:{key ?? ""}:{who}", day, gameId);
		if (roll < chance)
		{
			return new GossipInterventionOutcome(
				Ok: true,
				Backfired: false,
				Code: "clarified",
				Summary: Tr.Get("gossip.intervene.clarifyOk", "你向{{npc}}解释清楚了原委，{{npc}}表示相信你。", ("npc", who)),
				GoldDelta: 0,
				FriendshipDelta: 20,
				MartBoostDelta: 0f);
		}
		return new GossipInterventionOutcome(
			Ok: false,
			Backfired: false,
			Code: "clarify_failed",
			Summary: Tr.Get("gossip.intervene.clarifyFail", "{{npc}}还有些半信半疑，这次没能完全打消顾虑。", ("npc", who)),
			GoldDelta: 0,
			FriendshipDelta: 0,
			MartBoostDelta: 0f);
	}

	/// <summary>结算“花钱登报声明”：防重发、校验金币是否足够 500g。</summary>
	public static GossipInterventionOutcome ResolvePressStatement(string key, int playerGold, bool alreadyStatement)
	{
		if (alreadyStatement)
		{
			return new GossipInterventionOutcome(
				Ok: false,
				Backfired: false,
				Code: "already_statement",
				Summary: Tr.Get("gossip.intervene.alreadyStatement", "这条八卦已经向周报递交过澄清声明了。"),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 0f);
		}
		if (playerGold < StatementCost)
		{
			return new GossipInterventionOutcome(
				Ok: false,
				Backfired: false,
				Code: "not_enough_gold",
				Summary: Tr.Get("gossip.intervene.noGold", "手头金币不够，刊登澄清声明需要 {{cost}}g。", ("cost", StatementCost)),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 0f);
		}
		return new GossipInterventionOutcome(
			Ok: true,
			Backfired: false,
			Code: "statement",
			Summary: Tr.Get("gossip.intervene.statementOk", "你花了 {{cost}}g 向《鹈鹕镇周报》递交澄清声明，将在下期周报刊登。", ("cost", StatementCost)),
			GoldDelta: -StatementCost,
			FriendshipDelta: 0,
			MartBoostDelta: 0f);
	}

	/// <summary>结算“借流言反击”：校验每日上限 1 次，按翻车率决定是否反噬好感或顺势带来小超市热度加成。</summary>
	public static GossipInterventionOutcome ResolveCounterRumor(
		string key,
		CounterRumorAngle angle,
		bool fastSpreaderAware,
		int recentCounters,
		int carrierHearts,
		int countersToday,
		int day,
		ulong gameId,
		string targetDisplay)
	{
		if (countersToday >= MaxCounterPerDay)
		{
			return new GossipInterventionOutcome(
				Ok: false,
				Backfired: false,
				Code: "daily_cap",
				Summary: Tr.Get("gossip.intervene.dailyCap", "今天已经借流言反击过一次了，明天再找机会吧。"),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 0f);
		}

		string target = string.IsNullOrWhiteSpace(targetDisplay)
			? Tr.Get("gossip.intervene.someone", "对方")
			: targetDisplay.Trim();
		float backfireChance = BackfireChance(fastSpreaderAware, recentCounters, carrierHearts);
		float roll = Roll($"counter:{key ?? ""}:{angle}:{target}", day, gameId);
		if (roll < backfireChance)
		{
			return new GossipInterventionOutcome(
				Ok: false,
				Backfired: true,
				Code: "backfired",
				Summary: Tr.Get("gossip.intervene.counterBackfired", "反击风声走漏了！{{target}}觉得你在背后搅浑水，对你的好感下降了。", ("target", target)),
				GoldDelta: 0,
				FriendshipDelta: -30,
				MartBoostDelta: 0f);
		}

		return angle switch
		{
			CounterRumorAngle.PromoteMart => new GossipInterventionOutcome(
				Ok: true,
				Backfired: false,
				Code: "countered",
				Summary: Tr.Get("gossip.intervene.counterMart", "你顺着话头替自家小超市打起了口碑，镇上讨论热度涨起来了。"),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 2f),
			CounterRumorAngle.UndercutPierre => new GossipInterventionOutcome(
				Ok: true,
				Backfired: false,
				Code: "countered",
				Summary: Tr.Get("gossip.intervene.counterPierre", "你把大家的注意力引向了皮埃尔的标价，顺带替自家小超市拉了一波人气。"),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 1f),
			_ => new GossipInterventionOutcome(
				Ok: true,
				Backfired: false,
				Code: "countered",
				Summary: Tr.Get("gossip.intervene.counterShift", "你巧妙地把话题岔了过去，原本围着{{target}}转的风声渐渐散了。", ("target", target)),
				GoldDelta: 0,
				FriendshipDelta: 0,
				MartBoostDelta: 0f)
		};
	}
}
