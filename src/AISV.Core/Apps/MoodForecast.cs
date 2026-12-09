using System;
using System.Collections.Generic;
using System.Linq;

namespace AISV.Core.Apps;

/// <summary>心情预报里的天气。</summary>
public enum MoodSky
{
	Rainbow,
	Sunny,
	PartlyCloudy,
	Cloudy,
	Foggy,
	Rainy,
	Stormy
}

public enum MoodCause
{
	LikesWeather,
	DislikesWeather,
	LovesSeason,
	DislikesSeason,
	LikesDay,
	DislikesDay,
	Birthday,
	GoodEvent,
	BadEvent,
	NormalDay,
	Other
}

/// <summary>心情原因里的一条（<see cref="Text"/> 是原话）。</summary>
public readonly record struct MoodCauseItem(MoodCause Kind, string Text);

public enum MoodAdvice
{
	BirthdayGift,
	GoodDayToTalk,
	ChatOrGift,
	GentleTalk,
	LovedGift,
	TreadLightly,
	WeatherWillPass,
	TomorrowIsBetter
}

/// <summary>把每日心情换成天气：分数、心情、生日决定天气，原因决定给玩家的建议。</summary>
public static class MoodForecast
{
	public static MoodSky Sky(string? baseMood, int score, bool birthday)
	{
		if (birthday && score >= 0 || score >= 60)
		{
			return MoodSky.Rainbow;
		}
		return (baseMood ?? "").Trim().ToLowerInvariant() switch
		{
			"excited" => MoodSky.Sunny,
			"happy" => MoodSky.PartlyCloudy,
			"neutral" => MoodSky.Cloudy,
			"anxious" => MoodSky.Foggy,
			"irritated" => MoodSky.Stormy,
			"melancholic" => MoodSky.Rainy,
			_ => SkyForScore(score)
		};
	}

	public static MoodSky SkyForScore(int score)
	{
		if (score >= 60)
		{
			return MoodSky.Rainbow;
		}
		if (score >= 30)
		{
			return MoodSky.Sunny;
		}
		if (score >= 10)
		{
			return MoodSky.PartlyCloudy;
		}
		if (score > -10)
		{
			return MoodSky.Cloudy;
		}
		return score > -30 ? MoodSky.Stormy : MoodSky.Rainy;
	}

	/// <summary>全村的天气：平均分，最高到晴（彩虹留给个人）。</summary>
	public static MoodSky Village(IEnumerable<int> scores)
	{
		List<int> list = scores.ToList();
		if (list.Count == 0)
		{
			return MoodSky.Cloudy;
		}
		int avg = (int)Math.Round(list.Average(), MidpointRounding.AwayFromZero);
		return avg >= 60 ? MoodSky.Sunny : SkyForScore(avg);
	}

	public static bool IsBright(MoodSky sky) => sky is MoodSky.Rainbow or MoodSky.Sunny or MoodSky.PartlyCloudy;

	/// <summary>拆开心情原因（用"；"连起来的几句），去掉重复（好事、不痛快的事、生日各算一条）；有别的原因时去掉"平平常常"。</summary>
	public static IReadOnlyList<MoodCauseItem> Causes(string? reason) => Causes(reason, null);

	/// <summary>拆开心情原因；可选结合结构化 <paramref name="tags"/> 识别多语言文本，并兼容新旧中文变体。</summary>
	public static IReadOnlyList<MoodCauseItem> Causes(string? reason, IReadOnlyList<string>? tags)
	{
		List<MoodCauseItem> list = new List<MoodCauseItem>();
		if (string.IsNullOrWhiteSpace(reason))
		{
			return list;
		}
		string[] parts = reason.Split('；', ';');
		int tagIndex = 0;
		for (int i = 0; i < parts.Length; i++)
		{
			string part = parts[i].Trim().TrimEnd('。');
			if (part.Length == 0)
			{
				continue;
			}
			MoodCause kind = KindOf(part);
			if (kind == MoodCause.Other && tags != null && tagIndex < tags.Count)
			{
				kind = TagToKind(tags[tagIndex]);
			}
			tagIndex++;
			MoodCauseItem item = new MoodCauseItem(kind, part);
			bool merged = kind is MoodCause.GoodEvent or MoodCause.BadEvent or MoodCause.Birthday or MoodCause.NormalDay;
			if (merged ? list.All(c => c.Kind != kind) : !list.Contains(item))
			{
				list.Add(item);
			}
		}
		if (list.Count > 1)
		{
			list.RemoveAll(c => c.Kind == MoodCause.NormalDay);
		}
		return list;
	}

	public static MoodCause TagToKind(string? tag) => (tag ?? "").Trim().ToLowerInvariant() switch
	{
		"likes_weather" => MoodCause.LikesWeather,
		"dislikes_weather" => MoodCause.DislikesWeather,
		"loves_season" => MoodCause.LovesSeason,
		"dislikes_season" => MoodCause.DislikesSeason,
		"likes_day" => MoodCause.LikesDay,
		"dislikes_day" => MoodCause.DislikesDay,
		"birthday" => MoodCause.Birthday,
		"good_event" => MoodCause.GoodEvent,
		"bad_event" => MoodCause.BadEvent,
		"normal_day" => MoodCause.NormalDay,
		_ => MoodCause.Other
	};

	private static MoodCause KindOf(string part)
	{
		if (part.Contains("生日"))
		{
			return MoodCause.Birthday;
		}
		if ((part.StartsWith("爱这种") && part.EndsWith("天"))
			|| part.Contains("天就精神抖擞")
			|| part.Contains("天正合心意")
			|| (part.StartsWith("最享受这样的") && part.EndsWith("天"))
			|| (part.StartsWith("就盼着这样的") && part.EndsWith("天"))
			|| part.Contains("天格外舒畅"))
		{
			return MoodCause.LikesWeather;
		}
		if ((part.StartsWith("受不了") && part.EndsWith("天"))
			|| part.Contains("天就心里发闷")
			|| part.Contains("天真叫人不自在")
			|| (part.StartsWith("讨厌外头这种") && part.EndsWith("天"))
			|| (part.StartsWith("最怕赶上这种") && part.EndsWith("天"))
			|| part.Contains("天让人没兴致"))
		{
			return MoodCause.DislikesWeather;
		}
		if (part.StartsWith("最喜欢")
			|| part.EndsWith("心情就亮堂")
			|| part.StartsWith("满心欢喜盼着")
			|| part.EndsWith("最让人舒心"))
		{
			return MoodCause.LovesSeason;
		}
		if (part.StartsWith("不太喜欢")
			|| part.EndsWith("不大好熬")
			|| part.EndsWith("就提不起兴致")
			|| part.EndsWith("实在爱不起来"))
		{
			return MoodCause.DislikesSeason;
		}
		if (part.EndsWith("让人有盼头")
			|| part.EndsWith("脚步都轻快了")
			|| part.EndsWith("最让人期待")
			|| part.EndsWith("格外舒坦"))
		{
			return MoodCause.LikesDay;
		}
		if (part.EndsWith("总提不起劲")
			|| part.EndsWith("就犯懒")
			|| part.EndsWith("过得总觉得格外慢")
			|| part.EndsWith("就有点没精神"))
		{
			return MoodCause.DislikesDay;
		}
		if (part.Contains("好事")
			|| part.Contains("顺心事")
			|| part.Contains("走了好运")
			|| part.Contains("叫人高兴的事")
			|| part.Contains("心里一暖")
			|| part.Contains("好消息"))
		{
			return MoodCause.GoodEvent;
		}
		if (part.Contains("不痛快")
			|| part.Contains("糟心事")
			|| part.Contains("烦心事")
			|| part.Contains("添堵")
			|| part.Contains("小别扭"))
		{
			return MoodCause.BadEvent;
		}
		return part.Contains("平平常常")
			|| part.Contains("安安稳稳")
			|| part.Contains("照常过日子")
			|| part.Contains("寻常一天")
			|| part.Contains("普通一天")
			|| part.Contains("日常一天")
			? MoodCause.NormalDay
			: MoodCause.Other;
	}

	public static IReadOnlyList<MoodAdvice> Advice(MoodSky sky, IReadOnlyList<MoodCauseItem> causes)
	{
		List<MoodAdvice> list = new List<MoodAdvice>();
		if (causes.Any(c => c.Kind == MoodCause.Birthday))
		{
			list.Add(MoodAdvice.BirthdayGift);
		}
		if (IsBright(sky))
		{
			if (list.Count == 0)
			{
				list.Add(MoodAdvice.GoodDayToTalk);
			}
			return list;
		}
		list.Add(sky switch
		{
			MoodSky.Cloudy => MoodAdvice.ChatOrGift,
			MoodSky.Foggy => MoodAdvice.GentleTalk,
			MoodSky.Rainy => MoodAdvice.LovedGift,
			_ => MoodAdvice.TreadLightly
		});
		if (causes.Any(c => c.Kind == MoodCause.DislikesWeather))
		{
			list.Add(MoodAdvice.WeatherWillPass);
		}
		if (causes.Any(c => c.Kind == MoodCause.DislikesDay))
		{
			list.Add(MoodAdvice.TomorrowIsBetter);
		}
		return list;
	}

	/// <summary>-100～100 换成 0～1（画分数条用）。</summary>
	public static float Fraction(int score) => (Math.Clamp(score, -100, 100) + 100) / 200f;
}
