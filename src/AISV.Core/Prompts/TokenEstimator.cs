using System;
using System.Collections.Generic;

namespace AISV.Core.Prompts;

/// <summary>
/// 零分配启发式 Token 估算器：按中文/全角标点与 ASCII/拉丁字符经验比例估算，用于提示词预算裁剪。
/// </summary>
public static class TokenEstimator
{
	public const float CjkTokensPerChar = 0.68f;

	public const float LatinTokensPerChar = 0.26f;

	/// <summary>估算单段文本的 token 数；空或全空白返回 0，非空至少返回 1。</summary>
	public static int Estimate(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return 0;
		}
		float sum = 0f;
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			sum += IsCjkOrFullwidth(c) ? CjkTokensPerChar : LatinTokensPerChar;
		}
		return Math.Max(1, (int)MathF.Ceiling(sum));
	}

	/// <summary>估算多段文本的 token 总数。</summary>
	public static int Estimate(IEnumerable<string?>? parts)
	{
		if (parts == null)
		{
			return 0;
		}
		int total = 0;
		foreach (string? part in parts)
		{
			total += Estimate(part);
		}
		return total;
	}

	/// <summary>判断文本是否在 token 上限之内；maxTokens ≤ 0 视为不限。</summary>
	public static bool Fits(string? text, int maxTokens) => maxTokens <= 0 || Estimate(text) <= maxTokens;

	private static bool IsCjkOrFullwidth(char c) =>
		(c >= '\u4E00' && c <= '\u9FFF')
		|| (c >= '\u3400' && c <= '\u4DBF')
		|| (c >= '\uF900' && c <= '\uFAFF')
		|| (c >= '\u3000' && c <= '\u303F')
		|| (c >= '\u3040' && c <= '\u30FF')
		|| (c >= '\uAC00' && c <= '\uD7AF')
		|| (c >= '\uFF00' && c <= '\uFFEF');
}
