using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Text;

namespace AISV.Core.Ai;

/// <summary>一类请求今天用掉的 token：次数、输入、输出。</summary>
public sealed record TokenTally(string Name, AiSlot Slot, int Calls, long Prompt, long Completion)
{
	public long Total => Prompt + Completion;

	public long AveragePrompt => Calls == 0 ? 0 : Prompt / Calls;
}

/// <summary>按三档模型汇总的今日 token 与缓存命中。</summary>
public sealed record TierBreakdown(AiTier Tier, int Calls, long Prompt, long CachedPrompt, long Completion)
{
	public long Total => Prompt + Completion;
}

/// <summary>
/// 按请求名记当天的 token（网关回了 usage 才有数）：AI 状态页据此告诉玩家 token 花在哪、哪类请求的提示词最长。
/// 不加锁，调用方负责。
/// </summary>
public sealed class TokenLedger
{
	private readonly Dictionary<string, (int Calls, long Prompt, long CachedPrompt, long Completion)> _today = new Dictionary<string, (int, long, long, long)>(StringComparer.OrdinalIgnoreCase);

	public long TotalPrompt => _today.Values.Sum(v => v.Prompt);

	public long TotalCached => _today.Values.Sum(v => v.CachedPrompt);

	public long TotalCompletion => _today.Values.Sum(v => v.Completion);

	public long TotalTokens => TotalPrompt + TotalCompletion;

	public float CacheHitRate => TotalPrompt > 0 ? Math.Clamp((float)TotalCached / TotalPrompt, 0f, 1f) : 0f;

	/// <summary>昨天（或上一天）的参考总量，供账本 UI 对比省流效果。</summary>
	public long BaselineTokens { get; set; }

	public void Add(string name, int prompt, int completion) => Add(name, prompt, 0, completion);

	public void Add(string name, int prompt, int cachedPrompt, int completion)
	{
		string key = string.IsNullOrWhiteSpace(name) ? "?" : name;
		(int calls, long p, long cached, long c) = _today.GetValueOrDefault(key);
		_today[key] = (calls + 1, p + Math.Max(0, prompt), cached + Math.Max(0, cachedPrompt), c + Math.Max(0, completion));
	}

	public void Clear() => _today.Clear();

	/// <summary>用得多的在前。</summary>
	public IReadOnlyList<TokenTally> Today() => _today
		.Select(t => new TokenTally(t.Key, SlotRouter.Classify(t.Key), t.Value.Calls, t.Value.Prompt, t.Value.Completion))
		.OrderByDescending(t => t.Total)
		.ThenBy(t => t.Name, StringComparer.Ordinal)
		.ToList();

	public IReadOnlyList<TierBreakdown> Tiers(ModConfig? config = null) => _today
		.GroupBy(t => SlotRouter.ClassifyTier(t.Key, config))
		.Select(g => new TierBreakdown(
			g.Key,
			g.Sum(x => x.Value.Calls),
			g.Sum(x => x.Value.Prompt),
			g.Sum(x => x.Value.CachedPrompt),
			g.Sum(x => x.Value.Completion)))
		.OrderBy(b => (int)b.Tier)
		.ToList();

	public long SlotTotal(AiSlot slot) => Today().Where(t => t.Slot == slot).Sum(t => t.Total);

	/// <summary>请求名在状态页上的叫法；不认识的照原名显示。</summary>
	public static string Label(string name) => (name ?? "").Trim().ToLowerInvariant() switch
	{
		"dialogue_generation" => Tr.Get("tokens.opening", "开场白"),
		"evaluate_response" => Tr.Get("tokens.reply", "对话回复"),
		"dialogue_minimal" => Tr.Get("tokens.firstMeet", "初次见面"),
		"heart_event_followup" => Tr.Get("tokens.heartEvent", "心事件后聊一句"),
		"group_conversation" => Tr.Get("tokens.group", "多人聊天"),
		"gossip_analysis" => Tr.Get("tokens.gossip", "八卦和日记"),
		"gossip_compaction" => Tr.Get("tokens.compaction", "整理记忆"),
		"ledger_compress" => Tr.Get("tokens.ledgerCompress", "整理事件账本"),
		"card_probe" => Tr.Get("tokens.cardProbe", "角色卡试聊"),
		"emotional_profile" => Tr.Get("tokens.profile", "村民性格变化"),
		"letter_generation" => Tr.Get("tokens.letter", "村民来信"),
		"story_arc_detection" or "arc_conclusion" => Tr.Get("tokens.arc", "故事线"),
		"npc_social_moment" => Tr.Get("tokens.social", "村民之间的事"),
		"weekly_news" or "news_interview" => Tr.Get("tokens.news", "周报"),
		"messenger_villager_text" => Tr.Get("tokens.messenger", "村民发消息"),
		"spouse_story" or "spouse_day_plan" => Tr.Get("tokens.spouse", "配偶的日子"),
		"quest_text" => Tr.Get("tokens.quest", "委托文字"),
		"gift_naming" => Tr.Get("tokens.gift", "礼物起名"),
		"pet_thought" => Tr.Get("tokens.pet", "宠物心里话"),
		"child_opening" or "child_reply" or "kid_grown" or "child_runaway" => Tr.Get("tokens.child", "孩子说话"),
		"villager_growth" => Tr.Get("tokens.growth", "村民成长"),
		"store_review" or "store_comment" => Tr.Get("tokens.store", "小店评价"),
		"store_blindbox" => Tr.Get("shell.settings.blindBoxes", "盲盒"),
		"brawl_line" => Tr.Get("tokens.brawl", "吵架"),
		"meetup_remark" => Tr.Get("tokens.meetup", "约见"),
		"mine_banter" or "mine_prefetch" => Tr.Get("tokens.mineBanter", "下矿吐槽"),
		"life_step" or "life_ending" => Tr.Get("tokens.life", "村民自己的人生"),
		"market_reason" => Tr.Get("tokens.market", "行情"),
		"console_ask" => Tr.Get("tokens.console", "控制台提问"),
		"scene_overheard_exchange" => Tr.Get("tokens.overheard", "听到的对话"),
		"invite_out_proposal" or "invite_out_scene_lines" => Tr.Get("tokens.outing", "约出去玩"),
		"relationship_proposal" => Tr.Get("tokens.proposal", "表白和求婚"),
		"item_request_plan" or "item_request_lines" => Tr.Get("tokens.itemRequest", "村民找你要东西"),
		"errand_reply" => Tr.Get("tokens.errand", "跑腿"),
		"loan_reply" or "debt_notice" => Tr.Get("tokens.ledger", "借钱还钱"),
		"classifieds" or "rival_ad" => Tr.Get("tokens.classifieds", "分类广告"),
		"diagnostic_connection_test" or "connection_test" => Tr.Get("tokens.test", "测试连接"),
		_ => name ?? ""
	};
}
