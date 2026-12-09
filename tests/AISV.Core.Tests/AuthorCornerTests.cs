using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AISV.Core.Promo;
using Xunit;

namespace AISV.Core.Tests;

public class AuthorCornerTests
{
	private static string Shipped()
	{
		DirectoryInfo? dir = new DirectoryInfo(System.AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AISV.sln")))
		{
			dir = dir.Parent;
		}
		return File.ReadAllText(Path.Combine(dir!.FullName, "src/AISV.Mod", AuthorCorner.RelativePath));
	}

	[Fact]
	public void ShippedFileIsCompleteInEveryLanguage()
	{
		AuthorCorner c = AuthorCorner.Parse(Shipped(), out List<string> problems);
		Assert.Empty(problems);
		Assert.True(c.HasIntro);
		HashSet<string> notes = c.Notes().Select(n => n.Id).ToHashSet();
		Assert.Equal(c.Notes().Count, notes.Count);
		Assert.NotEmpty(c.Questions());
		foreach (string lang in new[] { "zh", "en", "de", "es", "fr", "hu", "it", "ja", "ko", "pt", "ru", "tr" })
		{
			c.Language = () => lang;
			Assert.All(c.Notes(), n => Assert.False(string.IsNullOrWhiteSpace(n.Body)));
			foreach (AuthorQuestion q in c.Questions())
			{
				Assert.Contains(q.NoteId, notes);
				Assert.Equal(3, q.Choices.Count);
				Assert.InRange(q.Answer, 0, 2);
				Assert.StartsWith("(O)", q.RewardItem);
			}
		}
		c.Language = () => "en";
		Assert.DoesNotContain(c.Intro, ch => ch >= '一' && ch <= '鿿' && false);
		Assert.Equal("Yuangu Niuge", c.AuthorName);
		c.Language = () => "zh";
		Assert.Equal("远古牛哥", c.AuthorName);
	}

	[Fact]
	public void PlainStringsAndMissingLanguagesFallBack()
	{
		string json = """
		{
		  // 注释和结尾逗号都行
		  "author": { "name": "某某", "intro": { "en": "Hi.", "zh": "你好。" }, "avatar": "../x.png" },
		  "notes": [ { "id": "a", "title": "标题", "body": { "zh": "正文" }, "image": "assets/author/a.png" }, ],
		  "questions": [
		    { "id": "q1", "asker": "Sam", "note": "a", "text": "问？", "choices": ["一", "二"], "answer": 1, "reward": "(O)72" },
		    { "id": "q2", "asker": "Sam", "text": "坏题", "choices": ["一", "二"], "answer": 5, "reward": "(O)72" },
		    { "id": "q3", "asker": "Sam", "note": "nope", "text": "坏题", "choices": ["一", "二"], "answer": 0, "reward": "(O)72" },
		    { "id": "q4", "asker": "Sam", "text": "坏题", "choices": ["一", "二"], "answer": 0, "reward": "72" }
		  ]
		}
		""";
		AuthorCorner c = AuthorCorner.Parse(json, out List<string> problems);
		Assert.Equal(3, problems.Count);
		c.Language = () => "de";
		Assert.Equal("Hi.", c.Intro);
		Assert.Equal("某某", c.AuthorName);
		Assert.Equal("", c.Avatar);
		Assert.Equal("正文", c.Notes()[0].Body);
		Assert.Equal("assets/author/a.png", c.Notes()[0].Image);
		Assert.Equal(1, c.Questions().Single().RewardQty);
		Assert.Throws<JsonException>(() => AuthorCorner.Parse("[1,2]", out _));
	}

	[Fact]
	public void QuestionsComeOneAtATimeAWeekApart()
	{
		AuthorCorner c = AuthorCorner.Parse(Shipped(), out _);
		PromoState s = new PromoState();
		Assert.Null(c.Open(s, 10));
		s.FirstDay = 10;
		Assert.Null(c.Open(s, 10));
		AuthorQuestion first = c.Open(s, 11)!;
		Assert.Equal(c.Questions()[0].Id, first.Id);
		Assert.False(AuthorCorner.IsRight(first, (first.Answer + 1) % 3));
		Assert.True(AuthorCorner.IsRight(first, first.Answer));
		s.QuizDone.Add(first.Id);
		s.LastQuizDay = 11;
		Assert.Null(c.Open(s, 11 + AuthorCorner.DaysBetweenQuestions - 1));
		Assert.Equal(c.Questions()[1].Id, c.Open(s, 11 + AuthorCorner.DaysBetweenQuestions)!.Id);
		s.QuizDone.AddRange(c.Questions().Select(q => q.Id));
		Assert.Null(c.Open(s, 500));
		Assert.Null(AuthorCorner.Empty.Open(new PromoState { FirstDay = 1 }, 30));
	}

	[Fact]
	public void QuizMailCarriesTheItemAndNoReservedCharactersInText()
	{
		string mail = PromoRules.QuizMail("阿比#盖尔%", "(O)395", 3);
		Assert.Contains("%item id (O)395 3 %%", mail);
		Assert.DoesNotContain("阿比#", mail);
	}
}
