using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AISV.Core.Dialogue;

namespace AISV.Core.Companions;

/// <summary>下矿气泡吐槽优先级（数值越小越优先）。</summary>
public enum BanterPriority
{
	P0 = 0,
	P1 = 1,
	P2 = 2
}

/// <summary>下矿轻量气泡触发事件类别。</summary>
public enum BanterEventKind
{
	LowHealth,
	Swarm,
	RareLoot,
	BigKill,
	TacticAck,
	Milestone,
	LateNight,
	DuoBanter,
	LadderSpotted
}

/// <summary>一条待显示的下矿气泡台词（支持双人错峰延迟）。</summary>
public sealed record BanterLine(string Speaker, string Text, BanterPriority Priority, bool Urgent, int DelayMs = 0);

/// <summary>按 (同伴名, 桶名) 缓存预取短句的内存池，线程安全，实现危急时刻 0ms 秒出。</summary>
public sealed class BanterPrefetchPool
{
	public const int MaxPerBucket = 4;

	private readonly object _lock = new object();

	private readonly Dictionary<string, List<string>> _buckets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

	/// <summary>存入预取短句：逐条硬控字数并去重，单桶上限 4 条。</summary>
	public void Store(string npc, string bucket, IEnumerable<string> lines)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(bucket) || lines == null)
		{
			return;
		}
		string key = BucketKey(npc, bucket);
		lock (_lock)
		{
			if (!_buckets.TryGetValue(key, out List<string>? list))
			{
				list = new List<string>(MaxPerBucket);
				_buckets[key] = list;
			}
			foreach (string raw in lines)
			{
				if (list.Count >= MaxPerBucket)
				{
					break;
				}
				string clean = MineBanterRules.ClampLine(raw);
				if (clean.Length == 0 || ContainsDuplicate(list, clean))
				{
					continue;
				}
				list.Add(clean);
			}
		}
	}

	/// <summary>消费弹出一条预取短句；空桶返回 false。</summary>
	public bool TryTake(string npc, string bucket, out string line)
	{
		line = "";
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(bucket))
		{
			return false;
		}
		string key = BucketKey(npc, bucket);
		lock (_lock)
		{
			if (!_buckets.TryGetValue(key, out List<string>? list) || list.Count == 0)
			{
				return false;
			}
			line = list[0];
			list.RemoveAt(0);
			return true;
		}
	}

	public int Count(string npc, string bucket)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(bucket))
		{
			return 0;
		}
		string key = BucketKey(npc, bucket);
		lock (_lock)
		{
			return _buckets.TryGetValue(key, out List<string>? list) ? list.Count : 0;
		}
	}

	public void Clear()
	{
		lock (_lock)
		{
			_buckets.Clear();
		}
	}

	private static string BucketKey(string npc, string bucket) => $"{npc.Trim()}|{bucket.Trim()}";

	private static bool ContainsDuplicate(List<string> existing, string candidate)
	{
		string key = TextTools.Key(candidate);
		for (int i = 0; i < existing.Count; i++)
		{
			if (existing[i].Equals(candidate, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			if (key.Length > 0 && TextTools.Key(existing[i]) == key)
			{
				return true;
			}
		}
		return false;
	}
}

/// <summary>下矿轻量吐槽纯规则：节流冷却、里程碑、午夜报时、关联双人配对、15字/45字符硬控、低成本提示词与容错解析。</summary>
public static class MineBanterRules
{
	public const int LowHealthCdSeconds = 45;
	public const int SwarmCdSeconds = 30;
	public const int GlobalGapSeconds = 8;
	public const int MinPrefetchFloorStep = 5;
	public const int DailyAiCallCap = 24;

	public const int MaxCjkChars = 15;
	public const int MaxLatinChars = 45;
	public const int DuoDelayMs = 950;

	public const string PrefetchRequest = "mine_prefetch";
	public const string BanterRequest = "mine_banter";

	public const string BucketDanger = "danger";
	public const string BucketLoot = "loot";
	public const string BucketBanter = "banter";

	private static readonly (string A, string B)[] RelatedPairs =
	{
		("Abigail", "Sebastian"),
		("Abigail", "Sam"),
		("Sebastian", "Sam"),
		("Maru", "Penny"),
		("Haley", "Emily"),
		("Alex", "Haley"),
		("Shane", "Emily"),
		("Leah", "Elliott"),
		("Harvey", "Maru"),
		("Robin", "Demetrius"),
		("Clint", "Emily"),
		("Willy", "Elliott"),
		("Linus", "Wizard")
	};

	private static readonly Regex CodeFence = new Regex(@"^```[A-Za-z0-9_-]*\s*|\s*```$", RegexOptions.Compiled);
	private static readonly Regex LeadingBullet = new Regex(@"^\s*(?:[-*•·]+|\d{1,2}\s*[.、)\]}])\s*", RegexOptions.Compiled);
	private static readonly Regex MarkdownWrap = new Regex(@"(?:\*\*|__|~~|`)", RegexOptions.Compiled);
	private static readonly Regex AsteriskAction = new Regex(@"\*[^*\n]{1,24}\*", RegexOptions.Compiled);
	private static readonly Regex ParenNote = new Regex(@"（[^（）\n]*）|\([^()\n]*\)", RegexOptions.Compiled);
	private static readonly Regex BracketSpeaker = new Regex(@"^\s*[\[【][^\]】]{1,20}[\]】]\s*", RegexOptions.Compiled);
	private static readonly Regex ColonSpeaker = new Regex(@"^\s*[\p{L}][\p{L}\s'·\-]{0,15}\s*[:：]\s*", RegexOptions.Compiled);
	private static readonly Regex LabeledLine = new Regex(@"^\s*(?:[-*•]\s*|\d+[.、)]\s*)?([A-Za-z\u4E00-\u9FFF]{1,12})\s*[:：]\s*(.+)$", RegexOptions.Compiled);
	private static readonly Regex MultiSpace = new Regex(@"\s{2,}", RegexOptions.Compiled);

	private static readonly char[] CjkSentenceEnders = { '。', '！', '？', '!', '?', '…', '～', '~' };
	private static readonly char[] CjkPauseMarks = { '，', '、', ',', '；', ';' };
	private static readonly char[] LatinSentenceEnders = { '.', '!', '?', '…' };

	public static BanterPriority PriorityOf(BanterEventKind kind) => kind switch
	{
		BanterEventKind.LowHealth or BanterEventKind.Swarm => BanterPriority.P0,
		BanterEventKind.RareLoot or BanterEventKind.BigKill or BanterEventKind.TacticAck => BanterPriority.P1,
		_ => BanterPriority.P2
	};

	/// <summary>按事件类型映射到预取池桶名（danger / loot / banter）。</summary>
	public static string BucketOf(BanterEventKind kind) => kind switch
	{
		BanterEventKind.LowHealth or BanterEventKind.Swarm => BucketDanger,
		BanterEventKind.RareLoot or BanterEventKind.BigKill => BucketLoot,
		_ => BucketBanter
	};

	/// <summary>是否关键矿层里程碑（普通矿 5/10/20/40/80/100/120，头骨山洞 25/50/100/150，火山 5/9/10）。</summary>
	public static bool IsMilestoneFloor(bool isVolcano, int level)
	{
		if (level <= 0)
		{
			return false;
		}
		if (isVolcano)
		{
			return level is 5 or 9 or 10;
		}
		if (level > 120)
		{
			int sk = level - 120;
			return sk is 25 or 50 or 100 or 150;
		}
		return level is 5 or 10 or 20 or 40 or 80 or 100 or 120;
	}

	/// <summary>是否逼近午夜提醒时刻（23:00 / 00:00 / 01:00）。</summary>
	public static bool IsLateNightMark(int timeOfDay) => timeOfDay is 2300 or 2400 or 2500;

	/// <summary>在当前同行同伴里查找内置或自定义关联双人组合；无匹配对时返回 null（由调用方决定是否回退）。</summary>
	public static (string First, string Second)? FindRelatedPair(IReadOnlyList<string>? activeNpcs, Func<string, string, bool>? isRelated = null)
	{
		if (activeNpcs == null || activeNpcs.Count < 2)
		{
			return null;
		}
		Dictionary<string, string> present = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		List<string> ordered = new List<string>(activeNpcs.Count);
		for (int i = 0; i < activeNpcs.Count; i++)
		{
			string n = (activeNpcs[i] ?? "").Trim();
			if (n.Length > 0 && !present.ContainsKey(n))
			{
				present[n] = n;
				ordered.Add(n);
			}
		}
		if (present.Count < 2)
		{
			return null;
		}
		for (int i = 0; i < RelatedPairs.Length; i++)
		{
			(string a, string b) = RelatedPairs[i];
			if (present.TryGetValue(a, out string? actualA) && present.TryGetValue(b, out string? actualB))
			{
				return (actualA, actualB);
			}
		}
		if (isRelated != null)
		{
			for (int i = 0; i < ordered.Count; i++)
			{
				for (int j = i + 1; j < ordered.Count; j++)
				{
					if (isRelated(ordered[i], ordered[j]) || isRelated(ordered[j], ordered[i]))
					{
						return (ordered[i], ordered[j]);
					}
				}
			}
		}
		return null;
	}

	/// <summary>
	/// 清理气泡短句并硬控长度：剥除引号、markdown、角色名前缀、括号注脚与 AI 套话；
	/// 含 CJK 字符上限 15 字，纯拉丁/西里尔语上限 45 字符并尽量按词尾截断。
	/// </summary>
	public static string ClampLine(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string s = CodeFence.Replace(raw.Trim(), "").Trim();
		s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
		s = LeadingBullet.Replace(s, "").Trim();
		s = MarkdownWrap.Replace(s, "");
		s = AsteriskAction.Replace(s, " ");
		s = s.Replace("*", "");
		s = RemoveParentheticals(s);
		s = StripOuterQuotes(s);
		s = StripSpeakerPrefix(s);
		s = StripOuterQuotes(s);
		s = DialogueGuard.Clean(s);
		s = TextTools.CleanForGame(s);
		s = MultiSpace.Replace(s, " ").Trim();
		if (s.Length == 0)
		{
			return "";
		}
		return ContainsCjk(s) ? ClampCjk(s, MaxCjkChars) : ClampLatin(s, MaxLatinChars);
	}

	/// <summary>生成约 35–50 token 的微型人设指纹，压低下矿吐槽提示词开销。</summary>
	public static string MicroFingerprint(string displayName, string? personality, string? voiceStyle)
	{
		string name = string.IsNullOrWhiteSpace(displayName) ? "同伴" : displayName.Trim();
		string p = CompactSnippet(personality, cjkMax: 42, latinMax: 90);
		string v = CompactSnippet(voiceStyle, cjkMax: 28, latinMax: 60);
		StringBuilder sb = new StringBuilder(128);
		sb.Append("角色：").Append(name);
		if (p.Length > 0)
		{
			sb.Append("｜性格：").Append(p);
		}
		if (v.Length > 0)
		{
			sb.Append("｜口吻：").Append(v);
		}
		return sb.ToString();
	}

	/// <summary>构建进层异步预取提示词：一次请求生成 4 条按 danger / loot / banter 分桶的极短气泡。</summary>
	public static (string System, string User) BuildPrefetchPrompt(string fingerprint, string placeDesc, string language, string? playerName = null)
	{
		string lang = string.IsNullOrWhiteSpace(language) ? "Chinese (中文)" : language.Trim();
		string farmer = string.IsNullOrWhiteSpace(playerName) ? "农夫" : playerName.Trim();
		string place = string.IsNullOrWhiteSpace(placeDesc) ? "矿洞" : placeDesc.Trim();
		string system =
			"你是星露谷物语里的同行村民，正陪农夫下矿冒险。\n" +
			fingerprint.Trim() + "\n" +
			$"用 {lang} 写 4 条极短的头顶气泡反应：每条不超过 15 个汉字（或 45 个字符），口语自然，严禁加引号、角色名、括号动作或 AI 套话。\n" +
			"严格按以下 JSON 输出，不要多余说明：\n" +
			"{\"danger\":[\"危急提醒1\",\"危急提醒2\"],\"loot\":[\"挖到好东西或击杀强敌\"],\"banter\":[\"矿洞打气或闲聊\"]}";
		string user = $"位置：{place}；同行农夫：{farmer}。请一次生成 4 条贴合人设的极短矿洞气泡。";
		return (system, user);
	}

	/// <summary>容错解析预取响应：同时支持 JSON、JSON 数组、danger:/loot:/banter: 文本行与纯行兜底。</summary>
	public static Dictionary<string, List<string>> ParsePrefetch(string? raw)
	{
		Dictionary<string, List<string>> result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
		{
			[BucketDanger] = new List<string>(),
			[BucketLoot] = new List<string>(),
			[BucketBanter] = new List<string>()
		};
		if (string.IsNullOrWhiteSpace(raw))
		{
			return result;
		}
		if (TryParsePrefetchJson(raw, result) && TotalCount(result) > 0)
		{
			return result;
		}
		if (TryParsePrefetchLabeledLines(raw, result) && TotalCount(result) > 0)
		{
			return result;
		}
		List<string> plain = ExtractPlainLines(raw);
		DistributeFallbackLines(plain, result);
		return result;
	}

	/// <summary>构建单句实时吐槽提示词（P1/P2），硬控 ≤ 15 汉字 / 45 字符、严禁套话。</summary>
	public static (string System, string User) BuildSinglePrompt(string fingerprint, BanterEventKind kind, string detail, string language, string? playerName = null)
	{
		string lang = string.IsNullOrWhiteSpace(language) ? "Chinese (中文)" : language.Trim();
		string farmer = string.IsNullOrWhiteSpace(playerName) ? "农夫" : playerName.Trim();
		string system =
			"你是星露谷物语里的同行村民，正陪农夫下矿冒险。\n" +
			fingerprint.Trim() + "\n" +
			$"用 {lang} 说 1 句极短的头顶气泡反应：硬性不超过 15 个汉字（或 45 个字符），自然口语，绝不加引号、角色名、括号动作或 AI 套话。只输出这一句话。";
		string extra = string.IsNullOrWhiteSpace(detail) ? "" : $"（{detail.Trim()}）";
		string user = $"同行农夫：{farmer}。刚刚发生：{EventHint(kind)}{extra}。直接说 1 句。";
		return (system, user);
	}

	/// <summary>构建关联双人接梗提示词：1 次请求返回 2 句简短互动。</summary>
	public static (string System, string User) BuildDuoPrompt(
		string fingerprintA,
		string nameA,
		string fingerprintB,
		string nameB,
		string context,
		string language,
		string? playerName = null)
	{
		string lang = string.IsNullOrWhiteSpace(language) ? "Chinese (中文)" : language.Trim();
		string farmer = string.IsNullOrWhiteSpace(playerName) ? "农夫" : playerName.Trim();
		string aName = string.IsNullOrWhiteSpace(nameA) ? "同伴A" : nameA.Trim();
		string bName = string.IsNullOrWhiteSpace(nameB) ? "同伴B" : nameB.Trim();
		string ctx = string.IsNullOrWhiteSpace(context) ? "结伴下矿" : context.Trim();
		string system =
			"你是星露谷物语里两位同行的村民，正陪农夫一起下矿。\n" +
			"A：" + fingerprintA.Trim() + "\n" +
			"B：" + fingerprintB.Trim() + "\n" +
			$"用 {lang} 写一段双人接梗（A 先说 1 句，B 接 1 句）：每句硬性不超过 15 个汉字（或 45 个字符），自然口语，绝不加括号动作、角色名前缀或 AI 套话。\n" +
			"严格按 JSON 输出：{\"a\":\"A的话\",\"b\":\"B的接话\"}";
		string user = $"同行农夫：{farmer}；眼下情况：{ctx}。先由 {aName} 开口，再由 {bName} 接 1 句。";
		return (system, user);
	}

	/// <summary>容错解析双人接梗响应：支持 JSON 对象、JSON 数组与两行纯文本，返回经硬控的 (LineA, LineB)。</summary>
	public static (string LineA, string LineB)? ParseDuo(string? raw, string? nameA = null, string? nameB = null)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return null;
		}
		if (TryParseDuoJson(raw, nameA, nameB, out string a, out string b))
		{
			return (a, b);
		}
		List<string> lines = ExtractPlainLines(raw);
		if (lines.Count >= 2)
		{
			return (lines[0], lines[1]);
		}
		return null;
	}

	private static string EventHint(BanterEventKind kind) => kind switch
	{
		BanterEventKind.LowHealth => "农夫血量危急或中了负面状态",
		BanterEventKind.Swarm => "周围一下子围上好多怪物",
		BanterEventKind.RareLoot => "刚挖到稀有宝物",
		BanterEventKind.BigKill => "刚合力干掉一只强敌",
		BanterEventKind.TacticAck => "收到农夫下达的新战术指令",
		BanterEventKind.Milestone => "到达了关键矿层",
		BanterEventKind.LateNight => "夜已经很深了快到午夜",
		BanterEventKind.LadderSpotted => "发现了通往下一层的梯子",
		_ => "下矿同行时的随口闲聊"
	};

	private static bool TryParsePrefetchJson(string raw, Dictionary<string, List<string>> target)
	{
		string cleaned = JsonCleaner.Clean(raw);
		if (cleaned.Length == 0 || (cleaned[0] != '{' && cleaned[0] != '['))
		{
			return false;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(cleaned);
			if (doc.RootElement.ValueKind == JsonValueKind.Object)
			{
				foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
				{
					string? bucket = MapBucketAlias(prop.Name);
					if (bucket == null)
					{
						continue;
					}
					if (prop.Value.ValueKind == JsonValueKind.String)
					{
						AddClampedUnique(target[bucket], prop.Value.GetString());
					}
					else if (prop.Value.ValueKind == JsonValueKind.Array)
					{
						foreach (JsonElement elem in prop.Value.EnumerateArray())
						{
							if (elem.ValueKind == JsonValueKind.String)
							{
								AddClampedUnique(target[bucket], elem.GetString());
							}
						}
					}
				}
				return true;
			}
			if (doc.RootElement.ValueKind == JsonValueKind.Array)
			{
				List<string> items = new List<string>();
				foreach (JsonElement elem in doc.RootElement.EnumerateArray())
				{
					if (elem.ValueKind == JsonValueKind.String)
					{
						string line = ClampLine(elem.GetString());
						if (line.Length > 0)
						{
							items.Add(line);
						}
					}
				}
				DistributeFallbackLines(items, target);
				return items.Count > 0;
			}
		}
		catch (JsonException)
		{
		}
		return false;
	}

	private static bool TryParsePrefetchLabeledLines(string raw, Dictionary<string, List<string>> target)
	{
		string text = CodeFence.Replace(raw.Trim(), "");
		bool matched = false;
		foreach (string rawLine in text.Split('\n'))
		{
			Match m = LabeledLine.Match(rawLine.Trim());
			if (!m.Success)
			{
				continue;
			}
			string? bucket = MapBucketAlias(m.Groups[1].Value);
			if (bucket == null)
			{
				continue;
			}
			if (AddClampedUnique(target[bucket], m.Groups[2].Value))
			{
				matched = true;
			}
		}
		return matched;
	}

	private static bool TryParseDuoJson(string raw, string? nameA, string? nameB, out string lineA, out string lineB)
	{
		lineA = "";
		lineB = "";
		string cleaned = JsonCleaner.Clean(raw);
		if (cleaned.Length == 0 || (cleaned[0] != '{' && cleaned[0] != '['))
		{
			return false;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(cleaned);
			if (doc.RootElement.ValueKind == JsonValueKind.Object)
			{
				string? rawA = ReadFirstString(doc.RootElement, "a", "first", "lineA", "line1", nameA);
				string? rawB = ReadFirstString(doc.RootElement, "b", "second", "lineB", "line2", nameB);
				if (rawA == null && rawB == null && TryReadLinesProperty(doc.RootElement, out string? arrA, out string? arrB))
				{
					rawA = arrA;
					rawB = arrB;
				}
				lineA = ClampLine(rawA);
				lineB = ClampLine(rawB);
				return lineA.Length > 0 && lineB.Length > 0;
			}
			if (doc.RootElement.ValueKind == JsonValueKind.Array)
			{
				List<string> items = new List<string>();
				foreach (JsonElement elem in doc.RootElement.EnumerateArray())
				{
					string? text = elem.ValueKind == JsonValueKind.String
						? elem.GetString()
						: elem.ValueKind == JsonValueKind.Object
							? ReadFirstString(elem, "text", "line", "says")
							: null;
					string clamped = ClampLine(text);
					if (clamped.Length > 0)
					{
						items.Add(clamped);
					}
				}
				if (items.Count >= 2)
				{
					lineA = items[0];
					lineB = items[1];
					return true;
				}
			}
		}
		catch (JsonException)
		{
		}
		return false;
	}

	private static bool TryReadLinesProperty(JsonElement obj, out string? a, out string? b)
	{
		a = null;
		b = null;
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			if (!prop.Name.Equals("lines", StringComparison.OrdinalIgnoreCase) || prop.Value.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			List<string> items = new List<string>();
			foreach (JsonElement elem in prop.Value.EnumerateArray())
			{
				string? text = elem.ValueKind == JsonValueKind.String
					? elem.GetString()
					: elem.ValueKind == JsonValueKind.Object
						? ReadFirstString(elem, "text", "line", "says")
						: null;
				if (!string.IsNullOrWhiteSpace(text))
				{
					items.Add(text);
				}
			}
			if (items.Count >= 2)
			{
				a = items[0];
				b = items[1];
				return true;
			}
		}
		return false;
	}

	private static string? ReadFirstString(JsonElement obj, params string?[] names)
	{
		foreach (string? candidate in names)
		{
			if (string.IsNullOrWhiteSpace(candidate))
			{
				continue;
			}
			foreach (JsonProperty prop in obj.EnumerateObject())
			{
				if (prop.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
				{
					return prop.Value.GetString();
				}
			}
		}
		return null;
	}

	private static string? MapBucketAlias(string key) => key.Trim().ToLowerInvariant() switch
	{
		"danger" or "urgent" or "warn" or "warning" or "alert" or "危急" or "危险" or "警报" => BucketDanger,
		"loot" or "rare" or "kill" or "combat" or "treasure" or "掉落" or "战利品" or "稀有" or "战斗" => BucketLoot,
		"banter" or "chat" or "idle" or "misc" or "talk" or "闲聊" or "吐槽" or "日常" => BucketBanter,
		_ => null
	};

	private static List<string> ExtractPlainLines(string raw)
	{
		string text = CodeFence.Replace(raw.Trim(), "");
		List<string> lines = new List<string>();
		foreach (string part in text.Split('\n'))
		{
			string trimmed = part.Trim();
			if (trimmed.Length == 0 || trimmed == "{" || trimmed == "}" || trimmed == "[" || trimmed == "]")
			{
				continue;
			}
			string clean = ClampLine(trimmed);
			if (clean.Length > 0)
			{
				lines.Add(clean);
			}
		}
		return lines;
	}

	private static void DistributeFallbackLines(List<string> lines, Dictionary<string, List<string>> target)
	{
		if (lines.Count == 0)
		{
			return;
		}
		if (lines.Count == 1)
		{
			AddClampedUnique(target[BucketBanter], lines[0]);
			return;
		}
		int dangerCount = lines.Count >= 4 ? 2 : 1;
		int idx = 0;
		for (; idx < dangerCount && idx < lines.Count; idx++)
		{
			AddClampedUnique(target[BucketDanger], lines[idx]);
		}
		if (idx < lines.Count)
		{
			AddClampedUnique(target[BucketLoot], lines[idx++]);
		}
		for (; idx < lines.Count; idx++)
		{
			AddClampedUnique(target[BucketBanter], lines[idx]);
		}
	}

	private static bool AddClampedUnique(List<string> list, string? raw)
	{
		if (list.Count >= BanterPrefetchPool.MaxPerBucket)
		{
			return false;
		}
		string clean = ClampLine(raw);
		if (clean.Length == 0)
		{
			return false;
		}
		string key = TextTools.Key(clean);
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i].Equals(clean, StringComparison.OrdinalIgnoreCase) || (key.Length > 0 && TextTools.Key(list[i]) == key))
			{
				return false;
			}
		}
		list.Add(clean);
		return true;
	}

	private static int TotalCount(Dictionary<string, List<string>> map) => map.Values.Sum(l => l.Count);

	private static string RemoveParentheticals(string s)
	{
		return ParenNote.Replace(s, match =>
		{
			bool leftAscii = match.Index > 0 && IsAsciiWord(s[match.Index - 1]);
			int after = match.Index + match.Length;
			bool rightAscii = after < s.Length && IsAsciiWord(s[after]);
			return leftAscii && rightAscii ? " " : "";
		}).Trim();
	}

	private static bool IsAsciiWord(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

	private static string StripOuterQuotes(string s)
	{
		s = s.Trim();
		while (s.Length >= 2)
		{
			char first = s[0];
			char last = s[^1];
			bool paired = (first == '"' && last == '"')
				|| (first == '\'' && last == '\'')
				|| (first == '“' && last == '”')
				|| (first == '‘' && last == '’')
				|| (first == '「' && last == '」')
				|| (first == '『' && last == '』')
				|| (first == '«' && last == '»');
			if (!paired)
			{
				break;
			}
			s = s[1..^1].Trim();
		}
		return s.Trim('"', '“', '”', '「', '」', '『', '』').Trim();
	}

	private static string StripSpeakerPrefix(string s)
	{
		string withoutBracket = BracketSpeaker.Replace(s, "").Trim();
		if (withoutBracket.Length > 0)
		{
			s = withoutBracket;
		}
		Match m = ColonSpeaker.Match(s);
		if (m.Success)
		{
			string rest = s.Substring(m.Length).Trim();
			if (rest.Length > 0)
			{
				s = rest;
			}
		}
		return s;
	}

	private static bool ContainsCjk(string s)
	{
		for (int i = 0; i < s.Length; i++)
		{
			char c = s[i];
			if ((c >= '\u4E00' && c <= '\u9FFF')
				|| (c >= '\u3400' && c <= '\u4DBF')
				|| (c >= '\uF900' && c <= '\uFAFF')
				|| (c >= '\u3040' && c <= '\u30FF')
				|| (c >= '\uAC00' && c <= '\uD7AF')
				|| (c >= '\u1100' && c <= '\u11FF'))
			{
				return true;
			}
		}
		return false;
	}

	private static string ClampCjk(string s, int max)
	{
		if (s.Length <= max)
		{
			return s;
		}
		string head = s.Substring(0, max);
		int end = head.LastIndexOfAny(CjkSentenceEnders);
		if (end >= 5)
		{
			return head.Substring(0, end + 1).TrimEnd();
		}
		int pause = head.LastIndexOfAny(CjkPauseMarks);
		if (pause >= 7)
		{
			return head.Substring(0, pause).TrimEnd();
		}
		return head.TrimEnd('，', '、', ',', '；', ';', ' ');
	}

	private static string ClampLatin(string s, int max)
	{
		if (s.Length <= max)
		{
			return s;
		}
		string head = s.Substring(0, max);
		int end = head.LastIndexOfAny(LatinSentenceEnders);
		if (end >= 15)
		{
			return head.Substring(0, end + 1).TrimEnd();
		}
		if (s[max] == ' ')
		{
			return head.TrimEnd(',', ';', ':', '-', ' ');
		}
		int space = head.LastIndexOf(' ');
		if (space >= 18)
		{
			return head.Substring(0, space).TrimEnd(',', ';', ':', '-', ' ');
		}
		return head.TrimEnd();
	}

	private static string CompactSnippet(string? raw, int cjkMax, int latinMax)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string s = MultiSpace.Replace(raw.Replace('\r', ' ').Replace('\n', ' ').Trim(), " ");
		return ContainsCjk(s) ? ClampCjk(s, cjkMax) : ClampLatin(s, latinMax);
	}
}

/// <summary>记录单趟下矿高光事件，离矿时挑出权重最高的 1–2 条简洁事实摘要回流八卦与关键记忆。</summary>
public sealed class MineHighlightTracker
{
	private sealed record HighlightItem(string Category, int Weight, string Summary);

	private readonly object _lock = new object();

	private readonly List<string> _companions = new List<string>();

	private readonly List<(string ItemName, string? Finder, int Weight)> _rareLoots = new List<(string, string?, int)>();

	private readonly Dictionary<string, (string MonsterName, string? LastKiller, int Count)> _bigKills =
		new Dictionary<string, (string, string?, int)>(StringComparer.OrdinalIgnoreCase);

	private readonly List<(string Healer, int HealthAfter)> _clutchSaves = new List<(string, int)>();

	private string _deepestArea = "";

	private int _deepestLevel;

	private bool _deepestIsVolcano;

	private int _deepestScore;

	public IReadOnlyList<string> Companions
	{
		get
		{
			lock (_lock)
			{
				return _companions.ToList();
			}
		}
	}

	public int DeepestFloor
	{
		get
		{
			lock (_lock)
			{
				return _deepestLevel;
			}
		}
	}

	public bool HasHighlights
	{
		get
		{
			lock (_lock)
			{
				return _rareLoots.Count > 0 || _bigKills.Count > 0 || _clutchSaves.Count > 0 || FloorHighlightWeight() > 0;
			}
		}
	}

	public void RecordCompanion(string npcName)
	{
		string name = (npcName ?? "").Trim();
		if (name.Length == 0)
		{
			return;
		}
		lock (_lock)
		{
			if (!_companions.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)))
			{
				_companions.Add(name);
			}
		}
	}

	public void RecordFloor(string areaName, int level, bool isVolcano = false)
	{
		if (level <= 0)
		{
			return;
		}
		int score = FloorScore(isVolcano, level);
		lock (_lock)
		{
			if (score > _deepestScore || (score == _deepestScore && level > _deepestLevel))
			{
				_deepestScore = score;
				_deepestLevel = level;
				_deepestIsVolcano = isVolcano;
				_deepestArea = (areaName ?? "").Trim();
			}
		}
	}

	public void RecordRareLoot(string itemName, string? finderNpc = null, string? itemId = null)
	{
		string item = (itemName ?? "").Trim();
		if (item.Length == 0)
		{
			return;
		}
		string? finder = string.IsNullOrWhiteSpace(finderNpc) ? null : finderNpc.Trim();
		int weight = IsJackpotRare(item, itemId) ? 100 : 90;
		lock (_lock)
		{
			if (finder != null)
			{
				AddCompanionUnsafe(finder);
			}
			_rareLoots.Add((item, finder, weight));
		}
	}

	public void RecordBigKill(string monsterName, string? killerNpc = null)
	{
		string monster = (monsterName ?? "").Trim();
		if (monster.Length == 0)
		{
			return;
		}
		string? killer = string.IsNullOrWhiteSpace(killerNpc) ? null : killerNpc.Trim();
		lock (_lock)
		{
			if (killer != null)
			{
				AddCompanionUnsafe(killer);
			}
			if (_bigKills.TryGetValue(monster, out (string MonsterName, string? LastKiller, int Count) cur))
			{
				_bigKills[monster] = (cur.MonsterName, killer ?? cur.LastKiller, cur.Count + 1);
			}
			else
			{
				_bigKills[monster] = (monster, killer, 1);
			}
		}
	}

	public void RecordClutchSave(string healerNpc, int healthAfter = 0)
	{
		string healer = (healerNpc ?? "").Trim();
		if (healer.Length == 0)
		{
			return;
		}
		lock (_lock)
		{
			AddCompanionUnsafe(healer);
			_clutchSaves.Add((healer, Math.Max(0, healthAfter)));
		}
	}

	/// <summary>离矿时挑出权重最高的 1–2 条简洁事实摘要并重置本趟记录。</summary>
	public IReadOnlyList<string> BuildExitHighlights(int maxCount = 2, string? playerName = null)
	{
		lock (_lock)
		{
			if (maxCount <= 0)
			{
				ResetUnsafe();
				return Array.Empty<string>();
			}
			string farmer = string.IsNullOrWhiteSpace(playerName) ? "农夫" : playerName.Trim();
			string place = FormatPlaceUnsafe();
			string crew = _companions.Count > 0 ? string.Join("、", _companions) : "同伴";

			List<HighlightItem> candidates = new List<HighlightItem>();

			// 残血救场
			if (_clutchSaves.Count > 0)
			{
				string healer = _clutchSaves[^1].Healer;
				string text = _clutchSaves.Count > 1
					? $"在{place}险情不断，{healer}几次出手帮{farmer}稳住了血线。"
					: $"在{place}危急关头，{healer}及时出手救了{farmer}一命。";
				candidates.Add(new HighlightItem("save", 95, text));
			}

			// 稀有矿/战利品（按权重降序去重）
			HashSet<string> seenLoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach ((string itemName, string? finder, int weight) in _rareLoots.OrderByDescending(x => x.Weight))
			{
				if (!seenLoot.Add(itemName))
				{
					continue;
				}
				string who = finder ?? crew;
				string text = $"{farmer}和{who}在{place}挖到了稀有的{itemName}。";
				candidates.Add(new HighlightItem("loot", weight, text));
			}

			// 大怪击杀
			foreach ((string monster, string? killer, int count) in _bigKills.Values.OrderByDescending(x => x.Count))
			{
				string who = killer ?? crew;
				int weight = count >= 3 ? 82 : 75;
				string text = count > 1
					? $"{farmer}和{who}在{place}联手放倒了 {count} 只{monster}。"
					: $"{farmer}和{who}在{place}合力放倒了一只{monster}。";
				candidates.Add(new HighlightItem("kill", weight, text));
			}

			// 最深矿层推进
			int floorWeight = FloorHighlightWeight();
			if (floorWeight > 0)
			{
				string text = $"{farmer}和{crew}结伴下矿，一路打到了{FormatDeepestTargetUnsafe()}。";
				candidates.Add(new HighlightItem("floor", floorWeight, text));
			}

			// 先按类别多样性取最高权重，不够 maxCount 再按权重补齐
			List<HighlightItem> ordered = candidates.OrderByDescending(c => c.Weight).ToList();
			List<string> picked = new List<string>(maxCount);
			HashSet<string> usedCategories = new HashSet<string>(StringComparer.Ordinal);
			List<HighlightItem> leftover = new List<HighlightItem>();

			for (int i = 0; i < ordered.Count; i++)
			{
				HighlightItem item = ordered[i];
				if (usedCategories.Add(item.Category))
				{
					picked.Add(item.Summary);
					if (picked.Count >= maxCount)
					{
						break;
					}
				}
				else
				{
					leftover.Add(item);
				}
			}
			for (int i = 0; picked.Count < maxCount && i < leftover.Count; i++)
			{
				picked.Add(leftover[i].Summary);
			}

			ResetUnsafe();
			return picked;
		}
	}

	public void Reset()
	{
		lock (_lock)
		{
			ResetUnsafe();
		}
	}

	private void ResetUnsafe()
	{
		_companions.Clear();
		_rareLoots.Clear();
		_bigKills.Clear();
		_clutchSaves.Clear();
		_deepestArea = "";
		_deepestLevel = 0;
		_deepestIsVolcano = false;
		_deepestScore = 0;
	}

	private void AddCompanionUnsafe(string name)
	{
		if (!_companions.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)))
		{
			_companions.Add(name);
		}
	}

	private int FloorHighlightWeight()
	{
		if (_deepestLevel <= 0)
		{
			return 0;
		}
		if (_deepestIsVolcano)
		{
			return _deepestLevel >= 9 ? 85 : _deepestLevel >= 5 ? 65 : 0;
		}
		if (_deepestLevel > 120)
		{
			int sk = _deepestLevel - 120;
			return sk >= 100 ? 92 : sk >= 25 ? 80 : sk >= 10 ? 60 : 0;
		}
		return _deepestLevel >= 80 ? 65 : _deepestLevel >= 20 ? 50 : 0;
	}

	private static int FloorScore(bool isVolcano, int level)
	{
		if (isVolcano)
		{
			return 2000 + level * 20;
		}
		if (level > 120)
		{
			return 1000 + (level - 120);
		}
		return level;
	}

	private string FormatPlaceUnsafe()
	{
		if (_deepestIsVolcano)
		{
			return "火山地牢";
		}
		if (_deepestLevel > 120)
		{
			return "头骨山洞";
		}
		return _deepestArea.Length > 0 ? _deepestArea : "矿洞";
	}

	private string FormatDeepestTargetUnsafe()
	{
		if (_deepestIsVolcano)
		{
			return $"火山地牢第 {_deepestLevel} 层";
		}
		if (_deepestLevel > 120)
		{
			return $"头骨山洞第 {_deepestLevel - 120} 层";
		}
		string area = _deepestArea.Length > 0 ? _deepestArea : "矿洞";
		return $"{area}第 {_deepestLevel} 层";
	}

	private static bool IsJackpotRare(string itemName, string? itemId)
	{
		string id = (itemId ?? "").Trim();
		if (id.Equals("(O)74", StringComparison.OrdinalIgnoreCase)
			|| id.Equals("74", StringComparison.OrdinalIgnoreCase)
			|| id.Equals("(O)896", StringComparison.OrdinalIgnoreCase)
			|| id.Equals("896", StringComparison.OrdinalIgnoreCase)
			|| id.Equals("(BC)272", StringComparison.OrdinalIgnoreCase)
			|| id.Equals("272", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return itemName.Contains("五彩碎片", StringComparison.OrdinalIgnoreCase)
			|| itemName.Contains("Prismatic Shard", StringComparison.OrdinalIgnoreCase)
			|| itemName.Contains("自动抚摸", StringComparison.OrdinalIgnoreCase)
			|| itemName.Contains("Auto-Petter", StringComparison.OrdinalIgnoreCase)
			|| itemName.Contains("银河之魂", StringComparison.OrdinalIgnoreCase)
			|| itemName.Contains("Galaxy Soul", StringComparison.OrdinalIgnoreCase);
	}
}
