using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using AISV.Core.Text;

namespace AISV.Core.Promo;

/// <summary>作者轶事里的一篇开发手记（Image 是 mod 文件夹里的相对路径，没有为空）。</summary>
public sealed record AuthorNote(string Id, string Title, string Body, string Image);

/// <summary>镇上的人在委托板上问的一题，答案在开发手记里。</summary>
public sealed record AuthorQuestion(string Id, string Asker, string Text, IReadOnlyList<string> Choices, int Answer, string NoteId, string RewardItem, int RewardQty);

/// <summary>
/// 一段按语言写的文字：JSON 里可以直接写一串（所有语言都用它），也可以写 {"zh": "…", "en": "…", "de": "…"}。
/// 找不到当前语言时依次用英文、中文、随便哪一种。
/// </summary>
public sealed class LocalText
{
	public static readonly LocalText Empty = new LocalText(new Dictionary<string, string>());

	private readonly IReadOnlyDictionary<string, string> _byLanguage;

	private LocalText(IReadOnlyDictionary<string, string> byLanguage)
	{
		_byLanguage = byLanguage;
	}

	public bool IsEmpty => _byLanguage.Count == 0;

	public static LocalText Parse(JsonNode? node)
	{
		if (node is JsonValue v && v.TryGetValue(out string? s))
		{
			return string.IsNullOrWhiteSpace(s) ? Empty : new LocalText(new Dictionary<string, string> { [""] = s.Trim() });
		}
		if (node is JsonObject o)
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach ((string key, JsonNode? value) in o)
			{
				if (value is JsonValue lv && lv.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
				{
					map[key.Trim()] = text.Trim();
				}
			}
			return map.Count == 0 ? Empty : new LocalText(map);
		}
		return Empty;
	}

	public string In(string language)
	{
		foreach (string key in new[] { language, "", "en", "zh" })
		{
			if (_byLanguage.TryGetValue(key, out string? text))
			{
				return Glyphs.Fix(text);
			}
		}
		return _byLanguage.Count > 0 ? Glyphs.Fix(_byLanguage.Values.First()) : "";
	}
}

/// <summary>
/// 作者轶事的内容：作者名字、头像和介绍、开发手记（可以配截图），和镇上的人照着手记出的问答（答对给一点谢礼）。
/// 全都写在 mod 文件夹的 assets/author/anecdotes.json 里，换游戏名、截图、介绍只改那个文件，不用改代码。
/// 作品介绍另外从随包的 assets/author.json 来。
/// </summary>
public sealed class AuthorCorner
{
	public const string RelativePath = "assets/author/anecdotes.json";

	/// <summary>答对一题后，隔几天板上才出下一题。</summary>
	public const int DaysBetweenQuestions = 7;

	public static readonly AuthorCorner Empty = new AuthorCorner();

	private sealed record NoteData(string Id, LocalText Title, LocalText Body, string Image);

	private sealed record QuestionData(string Id, string Asker, LocalText Text, IReadOnlyList<LocalText> Choices, int Answer, string NoteId, string RewardItem, int RewardQty);

	private LocalText _name = LocalText.Empty;

	private LocalText _intro = LocalText.Empty;

	private IReadOnlyList<NoteData> _notes = Array.Empty<NoteData>();

	private IReadOnlyList<QuestionData> _questions = Array.Empty<QuestionData>();

	/// <summary>当前语言（i18n 文件名那种：zh、en、de……）。</summary>
	public Func<string> Language { get; set; } = () => "zh";

	/// <summary>头像图片（mod 文件夹里的相对路径），没有就画默认图标。</summary>
	public string Avatar { get; private set; } = "";

	public string AuthorName => _name.In(Language());

	public string Intro => _intro.In(Language());

	public bool HasIntro => !_intro.IsEmpty;

	public IReadOnlyList<AuthorNote> Notes()
	{
		string lang = Language();
		return _notes.Select(n => new AuthorNote(n.Id, n.Title.In(lang), n.Body.In(lang), n.Image)).ToList();
	}

	public IReadOnlyList<AuthorQuestion> Questions()
	{
		string lang = Language();
		return _questions.Select(q => new AuthorQuestion(q.Id, q.Asker, q.Text.In(lang), q.Choices.Select(c => c.In(lang)).ToList(), q.Answer, q.NoteId, q.RewardItem, q.RewardQty)).ToList();
	}

	/// <summary>
	/// 现在委托板上挂的那一题：进存档第二天起出第一题，答对一题后隔 <see cref="DaysBetweenQuestions"/> 天出下一题，全答完就没有了。
	/// </summary>
	public AuthorQuestion? Open(PromoState s, int today)
	{
		if (s.FirstDay < 0 || today <= s.FirstDay)
		{
			return null;
		}
		if (s.LastQuizDay >= 0 && today - s.LastQuizDay < DaysBetweenQuestions)
		{
			return null;
		}
		return Questions().FirstOrDefault(q => !s.QuizDone.Contains(q.Id));
	}

	public static bool IsRight(AuthorQuestion q, int choice) => choice == q.Answer;

	/// <summary>
	/// 读 anecdotes.json。写错的条目（没有 id、答案越界、谢礼不是物品 ID、指向不存在的手记……）跳过，problems 里写为什么；
	/// 整个文件不是 JSON 时抛 JsonException。
	/// </summary>
	public static AuthorCorner Parse(string json, out List<string> problems)
	{
		problems = new List<string>();
		JsonObject root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
			?? throw new JsonException("最外层要是一个对象 {…}");
		AuthorCorner corner = new AuthorCorner();
		if (root["author"] is JsonObject author)
		{
			corner._name = LocalText.Parse(author["name"]);
			corner._intro = LocalText.Parse(author["intro"]);
			corner.Avatar = SafePath(Str(author, "avatar"));
		}
		List<NoteData> notes = new List<NoteData>();
		foreach (JsonObject n in Objects(root["notes"]))
		{
			string id = Str(n, "id");
			LocalText title = LocalText.Parse(n["title"]), body = LocalText.Parse(n["body"]);
			if (id.Length == 0 || body.IsEmpty || notes.Any(x => x.Id == id))
			{
				problems.Add($"手记“{id}”没写 id 或正文，或者 id 重复了");
				continue;
			}
			notes.Add(new NoteData(id, title, body, SafePath(Str(n, "image"))));
		}
		List<QuestionData> questions = new List<QuestionData>();
		foreach (JsonObject q in Objects(root["questions"]))
		{
			string id = Str(q, "id");
			List<LocalText> choices = (q["choices"] as JsonArray ?? new JsonArray()).Select(LocalText.Parse).ToList();
			int answer = q["answer"] is JsonValue av && av.TryGetValue(out int a) ? a : -1;
			int qty = q["qty"] is JsonValue qv && qv.TryGetValue(out int n2) ? Math.Clamp(n2, 1, 999) : 1;
			string note = Str(q, "note"), reward = Str(q, "reward"), asker = Str(q, "asker");
			string? why = id.Length == 0 || questions.Any(x => x.Id == id) ? "没写 id 或 id 重复"
				: asker.Length == 0 ? "没写谁来问（asker，村民的英文内部名）"
				: LocalText.Parse(q["text"]).IsEmpty ? "没写题目"
				: choices.Count < 2 || choices.Any(c => c.IsEmpty) ? "答案选项少于两个或有空的"
				: answer < 0 || answer >= choices.Count ? "answer 要是正确选项的序号（从 0 数）"
				: !reward.StartsWith("(", StringComparison.Ordinal) ? "谢礼 reward 要写带类型的物品 ID，比如 (O)395"
				: note.Length > 0 && notes.All(x => x.Id != note) ? $"指向的手记“{note}”不存在"
				: null;
			if (why != null)
			{
				problems.Add($"问答“{id}”跳过：{why}");
				continue;
			}
			questions.Add(new QuestionData(id, asker, LocalText.Parse(q["text"]), choices, answer, note, reward, qty));
		}
		corner._notes = notes;
		corner._questions = questions;
		return corner;
	}

	private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? new JsonArray()).OfType<JsonObject>();

	private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : "";

	/// <summary>图片只认 mod 文件夹里的相对路径。</summary>
	private static string SafePath(string path) => path.Length == 0 || path.Contains("..", StringComparison.Ordinal) || path.StartsWith('/') || path.StartsWith('\\') || path.Contains(':') ? "" : path.Replace('\\', '/');
}
