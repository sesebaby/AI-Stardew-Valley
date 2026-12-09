using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using AISV.Core.Text;

namespace AISV.Core.Social;

/// <summary>结构化心情原因标签常量。</summary>
public static class MoodCauseTags
{
	public const string LikesWeather = "likes_weather";
	public const string DislikesWeather = "dislikes_weather";
	public const string LovesSeason = "loves_season";
	public const string DislikesSeason = "dislikes_season";
	public const string LikesDay = "likes_day";
	public const string DislikesDay = "dislikes_day";
	public const string Birthday = "birthday";
	public const string GoodEvent = "good_event";
	public const string BadEvent = "bad_event";
	public const string NormalDay = "normal_day";
}

/// <summary>一位村民今天的心情。</summary>
public sealed class NpcMood
{
	[JsonPropertyName("because")]
	public string Because { get; set; } = "";

	/// <summary>结构化原因标签（如 likes_weather / loves_season / good_event）。</summary>
	[JsonPropertyName("tags")]
	public List<string> CauseTags { get; set; } = new List<string>();

	/// <summary>-100～100。</summary>
	[JsonPropertyName("level")]
	public int Level { get; set; }

	[JsonPropertyName("npc")]
	public string Npc { get; set; } = "";

	/// <summary>excited / happy / neutral / irritated / melancholic。</summary>
	[JsonPropertyName("temper")]
	public string Temper { get; set; } = "neutral";
}

/// <summary>算每日心情时需要的一位村民的情况。</summary>
public readonly record struct MoodInput(string Name, bool IsBirthday, int Hearts);

/// <summary>村民的每日心情。只在主线程用。</summary>
public sealed class MoodBook
{
	// 天气偏好（天气用 Sunny / Rainy / Stormy / Snowy）。
	private static readonly Dictionary<string, Dictionary<string, int>> WeatherLikes = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase)
	{
		["Sebastian"] = new() { ["Rainy"] = 30, ["Stormy"] = 20, ["Sunny"] = -10 },
		["Penny"] = new() { ["Rainy"] = -15, ["Sunny"] = 15 },
		["Haley"] = new() { ["Rainy"] = -25, ["Sunny"] = 30 },
		["Shane"] = new() { ["Rainy"] = -20, ["Stormy"] = -30 },
		["Leah"] = new() { ["Sunny"] = 20, ["Rainy"] = 5 },
		["Abigail"] = new() { ["Rainy"] = 10, ["Stormy"] = 20 },
		["Emily"] = new() { ["Sunny"] = 15 },
		["Alex"] = new() { ["Sunny"] = 20, ["Rainy"] = -20 },
		["Sam"] = new() { ["Sunny"] = 15, ["Rainy"] = -10 },
		["Elliott"] = new() { ["Rainy"] = 15, ["Stormy"] = -10 },
		["Maru"] = new() { ["Sunny"] = 10 },
		["Harvey"] = new() { ["Stormy"] = -25 },
		["Linus"] = new() { ["Rainy"] = -15, ["Snowy"] = -20 },
		["Willy"] = new() { ["Rainy"] = 10, ["Sunny"] = 15 },
		["Clint"] = new() { ["Rainy"] = -10 },
		["Wizard"] = new() { ["Stormy"] = 20, ["Rainy"] = 10 }
	};

	private static readonly Dictionary<string, Dictionary<string, int>> SeasonLikes = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase)
	{
		["Sebastian"] = new() { ["fall"] = 15, ["winter"] = 10, ["summer"] = -15 },
		["Haley"] = new() { ["summer"] = 20, ["spring"] = 10, ["winter"] = -20 },
		["Shane"] = new() { ["spring"] = -10, ["winter"] = -20 },
		["Penny"] = new() { ["spring"] = 15, ["summer"] = 10 },
		["Leah"] = new() { ["fall"] = 20, ["spring"] = 10 },
		["Elliott"] = new() { ["summer"] = 15, ["fall"] = 10 },
		["Alex"] = new() { ["summer"] = 20, ["winter"] = -15 },
		["Sam"] = new() { ["summer"] = 15 },
		["Emily"] = new() { ["spring"] = 15 },
		["Abigail"] = new() { ["fall"] = 20, ["winter"] = 10 },
		["Maru"] = new() { ["summer"] = 10, ["spring"] = 10 },
		["Harvey"] = new() { ["spring"] = 10 },
		["Linus"] = new() { ["spring"] = 15, ["summer"] = 10, ["winter"] = -25 },
		["Willy"] = new() { ["summer"] = 15, ["spring"] = 10 },
		["Evelyn"] = new() { ["spring"] = 20 },
		["George"] = new() { ["winter"] = -20 }
	};

	// 星期几：(日期 - 1) % 7，0 = 星期一。
	private static readonly Dictionary<string, Dictionary<int, int>> WeekdayLikes = new Dictionary<string, Dictionary<int, int>>(StringComparer.OrdinalIgnoreCase)
	{
		["Shane"] = new() { [0] = -20, [4] = -15 },
		["Sam"] = new() { [0] = -15, [5] = 20 },
		["Gus"] = new() { [5] = 10, [6] = 10 },
		["Penny"] = new() { [1] = 10, [3] = 10 },
		["Pam"] = new() { [0] = -10 },
		["Lewis"] = new() { [0] = 10 },
		["Clint"] = new() { [4] = -10 }
	};

	private readonly Dictionary<string, NpcMood> _today = new Dictionary<string, NpcMood>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _carried = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private int _dayOfMonth = 1;

	public int Count => _today.Count;

	public static string Label(int score)
	{
		if (score <= -30)
		{
			return "melancholic";
		}
		if (score <= -10)
		{
			return "irritated";
		}
		if (score >= 30)
		{
			return "excited";
		}
		return score >= 10 ? "happy" : "neutral";
	}

	/// <summary>天亮时算所有内置村民今天的心情。<paramref name="weather"/> 是 Sunny / Rainy / Stormy / Snowy。</summary>
	public void CalculateDay(string weather, string season, int dayOfMonth, IEnumerable<MoodInput> villagers)
	{
		_today.Clear();
		_dayOfMonth = dayOfMonth;
		int weekday = (dayOfMonth - 1) % 7;
		string weatherWord = WeatherWord(weather);
		string seasonWord = SeasonWord(season);
		string dayWord = WeekdayWord(weekday);
		int[] likesWeatherCounts = new int[6];
		int[] dislikesWeatherCounts = new int[6];
		int[] lovesSeasonCounts = new int[4];
		int[] dislikesSeasonCounts = new int[4];
		int[] likesDayCounts = new int[4];
		int[] dislikesDayCounts = new int[4];
		int[] birthdayCounts = new int[4];
		int[] goodRecentCounts = new int[4];
		int[] badRecentCounts = new int[4];
		int[] normalCounts = new int[6];
		foreach (MoodInput v in villagers)
		{
			int score = 0;
			List<string> why = new List<string>();
			List<string> tags = new List<string>();
			uint hash = StableHash($"{v.Name}|{dayOfMonth}");
			if (WeatherLikes.TryGetValue(v.Name, out var w) && w.TryGetValue(weather, out int byWeather))
			{
				score += byWeather;
				if (byWeather > 0)
				{
					int variant = PickBalanced(likesWeatherCounts, (int)(hash % 6u));
					why.Add(LikesWeatherPhrase(weatherWord, variant));
					tags.Add(MoodCauseTags.LikesWeather);
				}
				else
				{
					int variant = PickBalanced(dislikesWeatherCounts, (int)(hash % 6u));
					why.Add(DislikesWeatherPhrase(weatherWord, variant));
					tags.Add(MoodCauseTags.DislikesWeather);
				}
			}
			if (SeasonLikes.TryGetValue(v.Name, out var s) && s.TryGetValue(season, out int bySeason))
			{
				score += bySeason;
				int start = (int)((hash >> 3) % 4u);
				if (bySeason > 10)
				{
					why.Add(LovesSeasonPhrase(seasonWord, PickBalanced(lovesSeasonCounts, start)));
					tags.Add(MoodCauseTags.LovesSeason);
				}
				else if (bySeason < -10)
				{
					why.Add(DislikesSeasonPhrase(seasonWord, PickBalanced(dislikesSeasonCounts, start)));
					tags.Add(MoodCauseTags.DislikesSeason);
				}
			}
			if (WeekdayLikes.TryGetValue(v.Name, out var d) && d.TryGetValue(weekday, out int byDay))
			{
				score += byDay;
				int start = (int)((hash >> 5) % 4u);
				if (byDay > 0)
				{
					why.Add(LikesDayPhrase(dayWord, PickBalanced(likesDayCounts, start)));
					tags.Add(MoodCauseTags.LikesDay);
				}
				else
				{
					why.Add(DislikesDayPhrase(dayWord, PickBalanced(dislikesDayCounts, start)));
					tags.Add(MoodCauseTags.DislikesDay);
				}
			}
			if (v.IsBirthday)
			{
				score += 40;
				why.Add(BirthdayPhrase(PickBalanced(birthdayCounts, (int)((hash >> 7) % 4u))));
				tags.Add(MoodCauseTags.Birthday);
			}
			if (_carried.TryGetValue(v.Name, out int carried) && carried != 0)
			{
				score += carried;
				int start = (int)((hash >> 9) % 4u);
				if (carried > 0)
				{
					why.Add(GoodRecentPhrase(PickBalanced(goodRecentCounts, start)));
					tags.Add(MoodCauseTags.GoodEvent);
				}
				else
				{
					why.Add(BadRecentPhrase(PickBalanced(badRecentCounts, start)));
					tags.Add(MoodCauseTags.BadEvent);
				}
			}
			if (v.Hearts >= 8)
			{
				score += 10;
			}
			else if (v.Hearts <= 1)
			{
				score -= 5;
			}
			score = Math.Clamp(score, -100, 100);
			string label = v.IsBirthday && score >= 0 ? "excited" : Label(score);
			if (why.Count == 0)
			{
				why.Add(NormalDayPhrase(PickBalanced(normalCounts, (int)((hash >> 11) % 6u))));
				tags.Add(MoodCauseTags.NormalDay);
			}
			_today[v.Name] = new NpcMood
			{
				Npc = v.Name,
				Temper = label,
				Because = string.Join("；", why),
				CauseTags = tags,
				Level = score
			};
		}
		_carried.Clear();
	}

	/// <summary>聊天等事让心情变了：当场改今天的分，同时记下，明天算心情时再算一次。</summary>
	public void Adjust(string npcName, int amount)
	{
		Adjusted?.Invoke(npcName, amount);
		if (amount == 0)
		{
			return;
		}
		_carried[npcName] = (_carried.TryGetValue(npcName, out int sum) ? sum : 0) + amount;
		if (_today.TryGetValue(npcName, out NpcMood? mood))
		{
			mood.Level = Math.Clamp(mood.Level + amount, -100, 100);
			mood.CauseTags ??= new List<string>();
			bool good = amount > 0;
			string tag = good ? MoodCauseTags.GoodEvent : MoodCauseTags.BadEvent;
			if (!HasEventCause(mood, tag, good))
			{
				int variant = (int)(StableHash($"{npcName}|{_dayOfMonth}|{(good ? "good" : "bad")}") % 4u);
				string phrase = good ? GoodNowPhrase(variant) : BadNowPhrase(variant);
				if (IsOnlyNormalDay(mood))
				{
					mood.Because = phrase;
					mood.CauseTags.RemoveAll(t => string.Equals(t, MoodCauseTags.NormalDay, StringComparison.OrdinalIgnoreCase));
				}
				else
				{
					mood.Because = string.IsNullOrWhiteSpace(mood.Because) ? phrase : mood.Because + "；" + phrase;
				}
				mood.CauseTags.Add(tag);
			}
			mood.Temper = Label(mood.Level);
		}
	}

	/// <summary>心情被改了（联机的农场帮手转给房主）。</summary>
	public event Action<string, int>? Adjusted;

	public NpcMood? Get(string npcName) => _today.TryGetValue(npcName, out NpcMood? mood) ? mood : null;

	public IReadOnlyCollection<NpcMood> All => _today.Values;

	/// <summary>一天结束时清空（攒下的变化留到明天）。</summary>
	public void EndDay() => _today.Clear();

	/// <summary>换存档时全部清空。</summary>
	public void Reset()
	{
		_today.Clear();
		_carried.Clear();
		_dayOfMonth = 1;
	}

	/// <summary>联机：用房主发来的心情替换。</summary>
	public void ReplaceAll(IEnumerable<NpcMood> moods)
	{
		List<NpcMood> list = moods.Where(m => !string.IsNullOrWhiteSpace(m.Npc)).ToList();
		if (list.Count == 0)
		{
			return;
		}
		_today.Clear();
		foreach (NpcMood m in list)
		{
			m.CauseTags ??= new List<string>();
			_today[m.Npc] = m;
		}
	}

	/// <summary>对话提示词里的心情块；还没算心情时为空。</summary>
	public string PromptBlock(string npcName)
	{
		NpcMood? mood = Get(npcName);
		return mood == null ? "" : $"\n【今天的心情】{MoodWord(mood.Temper)}：{mood.Because}。不用把心情说出口，让它渗进口气里：不痛快时话少、慢吞吞，高兴时轻快、爱多说两句。\n";
	}

	/// <summary>心情偏低（烦躁或低落）。</summary>
	public bool IsLow(string npcName) => Get(npcName)?.Temper is "melancholic" or "irritated";

	/// <summary>心情偏高（开心或兴奋）。</summary>
	public bool IsHigh(string npcName) => Get(npcName)?.Temper is "excited" or "happy";

	public static string MoodWord(string baseMood) => baseMood switch
	{
		"excited" => Tr.Get("mood.word.excited", "兴奋"),
		"happy" => Tr.Get("mood.word.happy", "开心"),
		"irritated" => Tr.Get("mood.word.irritated", "烦躁"),
		"melancholic" => Tr.Get("mood.word.melancholic", "低落"),
		_ => Tr.Get("mood.word.neutral", "平静")
	};

	public static string WeatherWord(string weather) => weather switch
	{
		"Rainy" => Tr.Get("mood.weather.rainy", "下雨"),
		"Stormy" => Tr.Get("mood.weather.stormy", "暴风雨"),
		"Snowy" => Tr.Get("mood.weather.snowy", "下雪"),
		_ => Tr.Get("mood.weather.sunny", "大晴")
	};

	public static string SeasonWord(string season) => season.ToLowerInvariant() switch
	{
		"spring" => Tr.Get("mood.season.spring", "春天"),
		"summer" => Tr.Get("mood.season.summer", "夏天"),
		"fall" => Tr.Get("mood.season.fall", "秋天"),
		"winter" => Tr.Get("mood.season.winter", "冬天"),
		_ => season
	};

	public static string WeekdayWord(int weekday) => weekday switch
	{
		0 => Tr.Get("mood.day.mon", "星期一"),
		4 => Tr.Get("mood.day.fri", "星期五"),
		5 => Tr.Get("mood.day.sat", "星期六"),
		6 => Tr.Get("mood.day.sun", "星期天"),
		_ => Tr.Get("mood.day.today", "今天这个日子")
	};

	public static string LikesWeatherPhrase(string weatherWord, int variant) => Mod(variant, 6) switch
	{
		1 => Tr.Get("mood.cause.likesWeather.1", "一到{{weather}}天就精神抖擞", ("weather", weatherWord)),
		2 => Tr.Get("mood.cause.likesWeather.2", "外头这{{weather}}天正合心意", ("weather", weatherWord)),
		3 => Tr.Get("mood.cause.likesWeather.3", "最享受这样的{{weather}}天", ("weather", weatherWord)),
		4 => Tr.Get("mood.cause.likesWeather.4", "就盼着这样的{{weather}}天", ("weather", weatherWord)),
		5 => Tr.Get("mood.cause.likesWeather.5", "碰上{{weather}}天格外舒畅", ("weather", weatherWord)),
		_ => Tr.Get("mood.cause.likesWeather.0", "爱这种{{weather}}天", ("weather", weatherWord))
	};

	public static string DislikesWeatherPhrase(string weatherWord, int variant) => Mod(variant, 6) switch
	{
		1 => Tr.Get("mood.cause.dislikesWeather.1", "一碰上{{weather}}天就心里发闷", ("weather", weatherWord)),
		2 => Tr.Get("mood.cause.dislikesWeather.2", "这{{weather}}天真叫人不自在", ("weather", weatherWord)),
		3 => Tr.Get("mood.cause.dislikesWeather.3", "讨厌外头这种{{weather}}天", ("weather", weatherWord)),
		4 => Tr.Get("mood.cause.dislikesWeather.4", "最怕赶上这种{{weather}}天", ("weather", weatherWord)),
		5 => Tr.Get("mood.cause.dislikesWeather.5", "外头这{{weather}}天让人没兴致", ("weather", weatherWord)),
		_ => Tr.Get("mood.cause.dislikesWeather.0", "受不了{{weather}}天", ("weather", weatherWord))
	};

	public static string LovesSeasonPhrase(string seasonWord, int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.lovesSeason.1", "一到{{season}}心情就亮堂", ("season", seasonWord)),
		2 => Tr.Get("mood.cause.lovesSeason.2", "满心欢喜盼着{{season}}", ("season", seasonWord)),
		3 => Tr.Get("mood.cause.lovesSeason.3", "还是{{season}}最让人舒心", ("season", seasonWord)),
		_ => Tr.Get("mood.cause.lovesSeason.0", "最喜欢{{season}}", ("season", seasonWord))
	};

	public static string DislikesSeasonPhrase(string seasonWord, int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.dislikesSeason.1", "总觉得{{season}}不大好熬", ("season", seasonWord)),
		2 => Tr.Get("mood.cause.dislikesSeason.2", "一到{{season}}就提不起兴致", ("season", seasonWord)),
		3 => Tr.Get("mood.cause.dislikesSeason.3", "对{{season}}实在爱不起来", ("season", seasonWord)),
		_ => Tr.Get("mood.cause.dislikesSeason.0", "不太喜欢{{season}}", ("season", seasonWord))
	};

	public static string LikesDayPhrase(string dayWord, int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.likesDay.1", "一到{{day}}脚步都轻快了", ("day", dayWord)),
		2 => Tr.Get("mood.cause.likesDay.2", "就数{{day}}最让人期待", ("day", dayWord)),
		3 => Tr.Get("mood.cause.likesDay.3", "赶上{{day}}格外舒坦", ("day", dayWord)),
		_ => Tr.Get("mood.cause.likesDay.0", "{{day}}让人有盼头", ("day", dayWord))
	};

	public static string DislikesDayPhrase(string dayWord, int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.dislikesDay.1", "一想到是{{day}}就犯懒", ("day", dayWord)),
		2 => Tr.Get("mood.cause.dislikesDay.2", "{{day}}过得总觉得格外慢", ("day", dayWord)),
		3 => Tr.Get("mood.cause.dislikesDay.3", "逢上{{day}}就有点没精神", ("day", dayWord)),
		_ => Tr.Get("mood.cause.dislikesDay.0", "{{day}}总提不起劲", ("day", dayWord))
	};

	public static string BirthdayPhrase(int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.birthday.1", "今天是自己的生日，格外开心"),
		2 => Tr.Get("mood.cause.birthday.2", "过生日的好日子，心里美滋滋"),
		3 => Tr.Get("mood.cause.birthday.3", "迎来生日，整个人神采飞扬"),
		_ => Tr.Get("mood.cause.birthday.0", "今天过生日")
	};

	public static string GoodRecentPhrase(int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.goodRecent.1", "近来顺心事不少"),
		2 => Tr.Get("mood.cause.goodRecent.2", "这阵子走了好运，心里敞亮"),
		3 => Tr.Get("mood.cause.goodRecent.3", "前两天碰上件叫人高兴的事"),
		_ => Tr.Get("mood.cause.goodRecent.0", "最近碰上了好事")
	};

	public static string BadRecentPhrase(int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.badRecent.1", "近来遇上些糟心事"),
		2 => Tr.Get("mood.cause.badRecent.2", "前两天闹了点小别扭，还没缓过来"),
		3 => Tr.Get("mood.cause.badRecent.3", "这阵子碰上点烦心事"),
		_ => Tr.Get("mood.cause.badRecent.0", "最近碰上了不痛快的事")
	};

	public static string GoodNowPhrase(int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.goodNow.1", "刚遇上件顺心事"),
		2 => Tr.Get("mood.cause.goodNow.2", "刚才那件事叫人心里一暖"),
		3 => Tr.Get("mood.cause.goodNow.3", "刚听见个好消息，眉开眼笑"),
		_ => Tr.Get("mood.cause.goodNow.0", "刚碰上了好事")
	};

	public static string BadNowPhrase(int variant) => Mod4(variant) switch
	{
		1 => Tr.Get("mood.cause.badNow.1", "刚遇上点糟心事"),
		2 => Tr.Get("mood.cause.badNow.2", "刚才那件事叫人心里添堵"),
		3 => Tr.Get("mood.cause.badNow.3", "刚碰上件烦心事，有点郁闷"),
		_ => Tr.Get("mood.cause.badNow.0", "刚碰上了不痛快的事")
	};

	public static string NormalDayPhrase(int variant) => Mod(variant, 6) switch
	{
		1 => Tr.Get("mood.cause.normal.1", "安安稳稳的一天"),
		2 => Tr.Get("mood.cause.normal.2", "照常过日子的平静一天"),
		3 => Tr.Get("mood.cause.normal.3", "没什么波澜的寻常一天"),
		4 => Tr.Get("mood.cause.normal.4", "不紧不慢的普通一天"),
		5 => Tr.Get("mood.cause.normal.5", "风平浪静的日常一天"),
		_ => Tr.Get("mood.cause.normal.0", "平平常常的一天")
	};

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

	private static int Mod4(int variant) => Mod(variant, 4);

	private static int Mod(int variant, int count) => ((variant % count) + count) % count;

	private static int PickBalanced(int[] counts, int start)
	{
		int len = counts.Length;
		int origin = Mod(start, len);
		int best = origin;
		int min = counts[origin];
		for (int offset = 1; offset < len; offset++)
		{
			int idx = (origin + offset) % len;
			if (counts[idx] < min)
			{
				min = counts[idx];
				best = idx;
			}
		}
		counts[best]++;
		return best;
	}

	private static bool HasEventCause(NpcMood mood, string tag, bool good)
	{
		if (mood.CauseTags != null && mood.CauseTags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}
		string text = mood.Because ?? "";
		return good
			? text.Contains("好事") || text.Contains("顺心事") || text.Contains("走了好运") || text.Contains("叫人高兴的事") || text.Contains("心里一暖") || text.Contains("好消息")
			: text.Contains("不痛快") || text.Contains("糟心事") || text.Contains("烦心事") || text.Contains("添堵") || text.Contains("小别扭");
	}

	private static bool IsOnlyNormalDay(NpcMood mood)
	{
		if (mood.CauseTags != null && mood.CauseTags.Count == 1 && string.Equals(mood.CauseTags[0], MoodCauseTags.NormalDay, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string text = (mood.Because ?? "").Trim();
		if (text.Length == 0 || text.Contains('；') || text.Contains(';'))
		{
			return false;
		}
		return text.Contains("平平常常") || text.Contains("安安稳稳") || text.Contains("照常过日子") || text.Contains("寻常一天") || text.Contains("普通一天") || text.Contains("日常一天");
	}
}
