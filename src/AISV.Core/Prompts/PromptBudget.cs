using System;
using System.Collections.Generic;

namespace AISV.Core.Prompts;

/// <summary>
/// 提示词超过上限时，按顺序把可有可无的占位换成空的，直到放得下（人设、对话记录、玩家这句这些从不丢）。
/// 上限给得宽：平常一段都不丢，只在八卦、世界、mod 资料堆得特别长时才省。
/// </summary>
public static class PromptBudget
{
	/// <summary>
	/// 对话回复先丢的段：别的 mod 的资料 → 听来的八卦 → 性格变化 → 过往 → 事件账本 → 感受 → 世界概况。
	/// 世界概况最后才丢：里面有镇上的设定和这次开场白对应的原版台词，丢了回复容易和开场白对不上。
	/// </summary>
	public static readonly IReadOnlyList<string> ReplyDropOrder = new[] { "FROM_MODS", "RUMORS_HEARD", "HOW_THEY_CHANGED", "PAST_LIFE", "EVENT_LEDGER", "HOW_THEY_FEEL", "WORLD_BRIEF" };

	/// <summary>开场白先丢的段。</summary>
	public static readonly IReadOnlyList<string> OpeningDropOrder = new[] { "TOWN_FACTS", "HOW_THEY_CHANGED", "RUMORS_HEARD", "EVENT_LEDGER", "HOW_THEY_FEEL", "PAST_LIFE" };

	/// <summary>填模板；maxChars ≤ 0 不限（调用方要把模板外另加的前缀长度先扣掉）。dropped 是被清空的占位名。</summary>
	public static string Fit(Func<IReadOnlyDictionary<string, string?>, string> fill, Dictionary<string, string?> values, IReadOnlyList<string> dropOrder, int maxChars, out List<string> dropped)
	{
		dropped = new List<string>();
		string text = fill(values);
		if (maxChars <= 0 || text.Length <= maxChars)
		{
			return text;
		}
		foreach (string key in dropOrder)
		{
			if (text.Length <= maxChars)
			{
				break;
			}
			if (!values.TryGetValue(key, out string? v) || string.IsNullOrEmpty(v))
			{
				continue;
			}
			values[key] = "";
			dropped.Add(key);
			text = fill(values);
		}
		return text;
	}

	/// <summary>按估算 token 数裁剪模板；maxTokens ≤ 0 不限。不修改调用方传入的 slots。</summary>
	public static string FitTokens(Func<Dictionary<string, string>, string> render, IReadOnlyDictionary<string, string> slots, IReadOnlyList<string> dropOrder, int maxTokens)
	{
		Dictionary<string, string> copy = new Dictionary<string, string>(slots, StringComparer.Ordinal);
		string text = render(copy);
		if (maxTokens <= 0 || TokenEstimator.Estimate(text) <= maxTokens)
		{
			return text;
		}
		foreach (string key in dropOrder)
		{
			if (TokenEstimator.Estimate(text) <= maxTokens)
			{
				break;
			}
			if (!copy.TryGetValue(key, out string? v) || string.IsNullOrEmpty(v))
			{
				continue;
			}
			copy[key] = "";
			text = render(copy);
		}
		return text;
	}

	/// <summary>按估算 token 数裁剪模板并记录被清空的占位名；maxTokens ≤ 0 不限。</summary>
	public static string FitTokens(Func<IReadOnlyDictionary<string, string?>, string> fill, Dictionary<string, string?> values, IReadOnlyList<string> dropOrder, int maxTokens, out List<string> dropped, string? initialText = null)
	{
		dropped = new List<string>();
		string text = initialText ?? fill(values);
		if (maxTokens <= 0 || TokenEstimator.Estimate(text) <= maxTokens)
		{
			return text;
		}
		foreach (string key in dropOrder)
		{
			if (TokenEstimator.Estimate(text) <= maxTokens)
			{
				break;
			}
			if (!values.TryGetValue(key, out string? v) || string.IsNullOrEmpty(v))
			{
				continue;
			}
			values[key] = "";
			dropped.Add(key);
			text = fill(values);
		}
		return text;
	}
}
