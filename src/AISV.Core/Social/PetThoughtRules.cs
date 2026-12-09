using System;
using System.Text.Json;

namespace AISV.Core.Social;

/// <summary>宠物方向提示的异常类型。</summary>
public static class PetAlertKinds
{
	public const string Runaway = "runaway";

	public const string CoopDoor = "coop_door";

	public const string UnfedAnimals = "unfed";
}

/// <summary>宠物心里话的规则：多久冒一句、心情对哪个表情、怎么读模型的回答。</summary>
public static class PetThoughtRules
{
	/// <summary>两句心里话之间至少隔多少游戏分钟。</summary>
	public const int GapMinutes = 60;

	/// <summary>每句最多多少字。</summary>
	public const int MaxChars = 24;

	public static int Minutes(int time) => time / 100 * 60 + time % 100;

	/// <summary>今天还能不能再冒一句：没到上限、离上一句够久（lastTime &lt; 0 表示今天还没说过）。</summary>
	public static bool CanThink(int countToday, int daily, int lastTime, int now)
	{
		return countToday < Math.Max(1, daily) && (lastTime < 0 || Minutes(now) - Minutes(lastTime) >= GapMinutes);
	}

	/// <summary>掷骰：roll 是 [0,1) 的随机数。</summary>
	public static bool Rolls(double roll, int percent) => roll * 100 < Math.Clamp(percent, 0, 100);

	public static readonly string[] Moods = { "happy", "bored", "hungry", "sleepy", "curious", "sad" };

	/// <summary>心情对应的游戏表情编号（开心、无聊、饿、困、好奇、委屈）。</summary>
	public static int Emote(string? mood) => (mood ?? "").Trim().ToLowerInvariant() switch
	{
		"happy" or "开心" => 32,
		"bored" or "无聊" => 40,
		"hungry" or "饿" => 36,
		"sleepy" or "困" => 24,
		"curious" or "好奇" => 8,
		"sad" or "委屈" => 28,
		_ => 32
	};

	/// <summary>读 {"mood":"…","line":"…"}；不是 JSON 时把整段当成那句话（心情按开心）。读不出来返回 null。</summary>
	public static (string Mood, string Line)? Parse(string? text)
	{
		string raw = (text ?? "").Trim();
		if (raw.Length == 0)
		{
			return null;
		}
		int start = raw.IndexOf('{');
		int end = raw.LastIndexOf('}');
		if (start >= 0 && end > start)
		{
			try
			{
				using JsonDocument doc = JsonDocument.Parse(raw.Substring(start, end - start + 1));
				JsonElement root = doc.RootElement;
				string mood = root.TryGetProperty("mood", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
				string line = root.TryGetProperty("line", out JsonElement l) && l.ValueKind == JsonValueKind.String ? l.GetString() ?? "" : "";
				line = Clean(line);
				return line.Length == 0 ? null : (mood.Trim().ToLowerInvariant(), line);
			}
			catch (JsonException)
			{
				return null;
			}
		}
		string only = Clean(raw);
		return only.Length == 0 ? null : ("happy", only);
	}

	/// <summary>生成宠物发现异常时的方向性内心独白（24 字以内，确定性兜底，不依赖 AI）。</summary>
	public static string BuildDirectionalHint(string kind, string petType, string direction, string targetDetail)
	{
		string dir = string.IsNullOrWhiteSpace(direction) ? "那边" : direction.Trim();
		string detail = (targetDetail ?? "").Trim();
		string species = (petType ?? "").Trim().ToLowerInvariant();
		bool isDog = species is "dog" or "狗";
		bool isCat = species is "cat" or "猫";

		string raw = (kind ?? "").Trim().ToLowerInvariant() switch
		{
			PetAlertKinds.Runaway => BuildRunawayHint(isDog, dir, detail),
			PetAlertKinds.CoopDoor => BuildCoopDoorHint(isCat, dir, detail),
			PetAlertKinds.UnfedAnimals => BuildUnfedHint(dir, detail),
			_ => $"朝{dir}嗅了嗅，那边好像有动静！"
		};
		return Clean(raw);
	}

	private static string BuildRunawayHint(bool isDog, string dir, string detail)
	{
		string kid = detail.Length > 0 && detail.Length <= 5 ? detail : "小主人";
		return isDog
			? $"朝{dir}灌木摇尾巴！{kid}躲那儿！"
			: $"朝{dir}草丛盯住！{kid}躲那儿！";
	}

	private static string BuildCoopDoorHint(bool isCat, string dir, string detail)
	{
		string shelter = detail.Length > 0 && detail.Length <= 4 ? detail : "禽舍";
		return isCat
			? $"朝{dir}蹭蹭，{shelter}门还开着！"
			: $"朝{dir}拱去，{shelter}门没关！";
	}

	private static string BuildUnfedHint(string dir, string detail)
	{
		string place = detail.Length > 0 && detail.Length <= 4 ? detail : "棚里";
		return $"朝{dir}探头，{place}动物饿啦！";
	}

	private static string Clean(string line)
	{
		string t = line.Trim().Trim('"', '“', '”', '（', '）', '(', ')').Trim();
		return t.Length > MaxChars ? t.Substring(0, MaxChars) : t;
	}
}
