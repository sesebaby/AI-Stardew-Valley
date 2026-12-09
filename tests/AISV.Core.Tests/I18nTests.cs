using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AISV.Core.Text;
using Xunit;

namespace AISV.Core.Tests;

public class I18nTests
{
	private static readonly string[] ExpectedLocaleFiles =
	{
		"default.json", "zh.json", "de.json", "es.json", "fr.json", "hu.json",
		"it.json", "ja.json", "ko.json", "pt.json", "ru.json", "tr.json"
	};

	private static readonly string[] LatinAndCyrillicLocaleFiles =
	{
		"default.json", "de.json", "es.json", "fr.json", "hu.json",
		"it.json", "pt.json", "ru.json", "tr.json"
	};

	private static readonly string[] V110KeyPrefixes =
	{
		"fashion.", "outfitQuiz.", "apps.outfitguess"
	};

	private static string RepoRoot()
	{
		DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AISV.sln")))
		{
			dir = dir.Parent;
		}
		return dir!.FullName;
	}

	private static bool IsBuildOutputPath(string path)
	{
		string normalized = path.Replace('\\', '/');
		return normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
			|| normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void EveryKeyInCodeIsInChineseFileWithSameText()
	{
		string root = RepoRoot();
		using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/AISV.Mod/i18n/zh.json")));
		Regex call = new Regex("Tr\\.Get\\(\"([^\"]+)\",\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
		foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildOutputPath(f)))
		{
			foreach (Match m in call.Matches(File.ReadAllText(file)))
			{
				Assert.True(doc.RootElement.TryGetProperty(m.Groups[1].Value, out JsonElement v), $"zh.json 缺少 {m.Groups[1].Value}（{Path.GetFileName(file)}）");
				Assert.Equal(Regex.Unescape(m.Groups[2].Value), v.GetString());
			}
		}
	}

	[Fact]
	public void AllTwelveLocaleFilesExist()
	{
		string folder = Path.Combine(RepoRoot(), "src/AISV.Mod/i18n");
		HashSet<string> actual = Directory.EnumerateFiles(folder, "*.json")
			.Select(Path.GetFileName)
			.Where(n => n != null)
			.Select(n => n!)
			.ToHashSet(StringComparer.OrdinalIgnoreCase);

		foreach (string expected in ExpectedLocaleFiles)
		{
			Assert.True(actual.Contains(expected), $"src/AISV.Mod/i18n 缺少语言文件：{expected}");
		}
		Assert.Equal(ExpectedLocaleFiles.Length, actual.Count);
	}

	[Fact]
	public void OtherLanguagesCoverEveryKeyAndKeepPlaceholders()
	{
		string folder = Path.Combine(RepoRoot(), "src/AISV.Mod/i18n");
		Regex token = new Regex("\\{\\{\\w+\\}\\}");
		using JsonDocument zh = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "zh.json")));
		HashSet<string> zhKeys = new(StringComparer.Ordinal);
		foreach (JsonProperty source in zh.RootElement.EnumerateObject())
		{
			string? zhVal = source.Value.GetString();
			Assert.False(string.IsNullOrWhiteSpace(zhVal), $"zh.json 的 {source.Name} 不能为空");
			zhKeys.Add(source.Name);
		}

		foreach (string localeFile in ExpectedLocaleFiles.Where(n => !string.Equals(n, "zh.json", StringComparison.OrdinalIgnoreCase)))
		{
			string file = Path.Combine(folder, localeFile);
			Assert.True(File.Exists(file), $"缺少语言文件：{localeFile}");
			using JsonDocument other = JsonDocument.Parse(File.ReadAllText(file));

			// 校验无孤儿键且所有键值非空（与 zh.json 100% 双向键集一致）
			int otherCount = 0;
			foreach (JsonProperty prop in other.RootElement.EnumerateObject())
			{
				otherCount++;
				Assert.True(zhKeys.Contains(prop.Name), $"{localeFile} 包含 zh.json 中不存在的孤儿键：{prop.Name}");
				Assert.False(string.IsNullOrWhiteSpace(prop.Value.GetString()), $"{localeFile} 的 {prop.Name} 不能为空");
			}
			Assert.Equal(zhKeys.Count, otherCount);

			foreach (JsonProperty source in zh.RootElement.EnumerateObject())
			{
				Assert.True(other.RootElement.TryGetProperty(source.Name, out JsonElement v), $"{localeFile} 缺少 {source.Name}");
				string[] want = token.Matches(source.Value.GetString()!).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
				string[] got = token.Matches(v.GetString()!).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToArray();
				Assert.True(want.SequenceEqual(got), $"{localeFile} 的 {source.Name} 占位符不对");
			}
		}
	}

	[Fact]
	public void V110KeysInLatinAndCyrillicLocalesContainNoUntranslatedChineseCharacters()
	{
		string folder = Path.Combine(RepoRoot(), "src/AISV.Mod/i18n");
		Regex cjk = new Regex("[\\u4E00-\\u9FFF]");
		using JsonDocument zh = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "zh.json")));
		string[] v110Keys = zh.RootElement.EnumerateObject()
			.Select(p => p.Name)
			.Where(k => V110KeyPrefixes.Any(prefix => k.StartsWith(prefix, StringComparison.Ordinal)))
			.ToArray();
		Assert.NotEmpty(v110Keys);

		foreach (string localeFile in LatinAndCyrillicLocaleFiles)
		{
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, localeFile)));
			foreach (string key in v110Keys)
			{
				Assert.True(doc.RootElement.TryGetProperty(key, out JsonElement v), $"{localeFile} 缺少 v1.1.0 键：{key}");
				string text = v.GetString() ?? "";
				Assert.False(cjk.IsMatch(text), $"{localeFile} 的 {key} 含未译中文字符：{text}");
			}
		}
	}

	[Fact]
	public void TrUsesLookupAndReplacesTokens()
	{
		try
		{
			Tr.Use(k => k == "k" ? "你好 {{name}}" : null);
			Assert.Equal("你好 阿哲", Tr.Get("k", "x", ("name", "阿哲")));
			Assert.Equal("默认 1", Tr.Get("missing", "默认 {{n}}", ("n", 1)));
		}
		finally
		{
			Tr.Use(_ => null);
		}
	}

	[Fact]
	public void GlyphsSwapsOnlyWhatTheFontCannotDraw()
	{
		// 拉丁字体：有 ASCII 和 —，没有 – … “ ” 和中文标点。
		bool latin(char c) => c < 0x80 || c == '—';
		Assert.Equal("A—B ... \"x\"", Glyphs.Fix("A–B … “x”", latin));
		Assert.Equal("Leah: hi", Glyphs.Fix("Leah：hi", latin).TrimEnd());
		Assert.Equal(" 12", Glyphs.Fix("♥ 12", latin));
		// 字体里有的不动，没有备选的字原样留着。
		Assert.Equal("莉亚：“好”…", Glyphs.Fix("莉亚：“好”…", _ => true));
		Assert.Equal("噂", Glyphs.Fix("噂", latin));
	}
}
