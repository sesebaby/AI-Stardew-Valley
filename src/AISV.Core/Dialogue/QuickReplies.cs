using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AISV.Core.Dialogue;

/// <summary>一条快捷回复。Tone 是模型给的位置：0 亲近、1 打趣、2 婉拒或岔开（前面哪条被丢掉，后面的语气也不跟着挪）。</summary>
public sealed record QuickReply(int Tone, string Text);

/// <summary>
/// 快捷回复：村民这句话后面附带的三条“你可以这样接”（亲近 / 打趣 / 婉拒或岔开），和村民的话一起在同一次请求里回来，不多花一次请求。
/// 模型没给、给得不对就当没有，照常只显示输入框。
/// </summary>
public static class QuickReplies
{
	public const int Max = 3;

	/// <summary>一条最多多少字：中日韩 40 字，拉丁字母、西里尔字母这些按词算的语言放宽到 90 个字符。</summary>
	public const int MaxCharsCjk = 40;

	public const int MaxCharsWords = 90;

	/// <summary>JSON 里的键（开场白和回复共用）。</summary>
	public const string JsonKey = "you_could_say";

	/// <summary>开场白 JSON 里村民那段话的键：要的是 says，模型偶尔写成别的。</summary>
	private static readonly string[] LineKeys = { "says", "line", "dialogue", "text", "reply", "opening", "content" };

	/// <summary>模型自己写的序号（“1.”“2、”“3)”）。</summary>
	private static readonly Regex Number = new Regex(@"^\s*[1-3]\s*[.、)）:：]\s*", RegexOptions.Compiled);

	/// <summary>模型把语气标签也写进来（“亲近：”“Tease:”）。只认这几个词，不碰“好吧：我认输”这种正常的话。</summary>
	private static readonly Regex Label = new Regex(@"^\s*[（(]?(亲近|打趣|婉拒|岔开|婉拒或岔开|warm|friendly|tease|teasing|decline|deflect)[)）]?\s*[:：]\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex LooseLine = new Regex(@"""(says|line|dialogue|text|reply|opening)""\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	public static int MaxChars(string text) => text.Any(IsCjk) ? MaxCharsCjk : MaxCharsWords;

	private static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uac00' and <= '\ud7af' or >= '\uf900' and <= '\ufaff';

	public static IReadOnlyList<QuickReply> Clean(IEnumerable<string?>? raw)
	{
		List<QuickReply> list = new List<QuickReply>();
		int tone = -1;
		foreach (string? r in raw ?? Enumerable.Empty<string?>())
		{
			if (++tone >= Max)
			{
				break;
			}
			string t = TextTools.StripStage(r).Trim().Trim('"', '“', '”', '「', '」', '\'', ' ');
			t = Label.Replace(Number.Replace(t, ""), "").Trim().Trim('"', '“', '”', '「', '」');
			if (t.Length == 0 || t.Length > MaxChars(t) || t.Contains('\n') || list.Any(q => q.Text == t))
			{
				continue;
			}
			list.Add(new QuickReply(tone, t));
		}
		return list;
	}

	/// <summary>
	/// 开场白：要了 JSON 就从 {"says": …, "you_could_say": […]} 里拆出来；回的是纯文字（模型没照做、或玩家关了快捷回复）就整段当开场白。
	/// 看着是 JSON 却拆不出村民的话时 Line 为空（当这次没生成），不把 JSON 原样念出来。
	/// </summary>
	public static (string? Line, IReadOnlyList<QuickReply> Quick) SplitOpening(string? raw)
	{
		string text = (raw ?? "").Trim();
		string body = text.Trim('`').Trim();
		if (body.StartsWith("json", StringComparison.OrdinalIgnoreCase))
		{
			body = body[4..].Trim();
		}
		bool looksJson = body.StartsWith('{') || body.StartsWith('[') || text.Contains("\"says\"", StringComparison.Ordinal);
		if (!looksJson)
		{
			return (text.Length > 0 ? text : null, Array.Empty<QuickReply>());
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(JsonCleaner.Clean(text));
			JsonElement root = doc.RootElement;
			if (root.ValueKind == JsonValueKind.Array)
			{
				root = root.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
			}
			if (root.ValueKind == JsonValueKind.Object)
			{
				foreach (string key in LineKeys)
				{
					if (root.TryGetProperty(key, out JsonElement says) && says.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(says.GetString()))
					{
						return (says.GetString()!.Trim(), root.TryGetProperty(JsonKey, out JsonElement q) ? Clean(Read(q)) : Array.Empty<QuickReply>());
					}
				}
			}
		}
		catch (JsonException)
		{
		}
		// JSON 坏了：能抠出村民那句话就用它，快捷回复不要了。
		Match m = LooseLine.Match(text);
		if (m.Success)
		{
			try
			{
				string line = JsonSerializer.Deserialize<string>("\"" + m.Groups[2].Value + "\"") ?? "";
				if (line.Trim().Length > 0)
				{
					return (line.Trim(), Array.Empty<QuickReply>());
				}
			}
			catch (JsonException)
			{
			}
		}
		return (null, Array.Empty<QuickReply>());
	}

	internal static IEnumerable<string?> Read(JsonElement e) => e.ValueKind switch
	{
		JsonValueKind.Array => e.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null),
		// 偶尔回成一串，用 / ｜ 或换行隔开。
		JsonValueKind.String => (e.GetString() ?? "").Split(new[] { '／', '/', '｜', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries),
		_ => Enumerable.Empty<string?>()
	};
}

/// <summary>you_could_say 不管回成数组、一串还是别的，都不让整段回复解析失败。</summary>
public sealed class QuickRepliesConverter : JsonConverter<List<string>?>
{
	public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		using JsonDocument doc = JsonDocument.ParseValue(ref reader);
		return QuickReplies.Read(doc.RootElement).Where(s => s != null).Select(s => s!).ToList();
	}

	public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value ?? new List<string>(), options);
}
