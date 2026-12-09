using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AISV.Core.Diagnostics;
using AISV.Core.Promo;

namespace AISV.Game.Promo;

/// <summary>读 mod 文件夹里的 assets/author/anecdotes.json（两个版本都用）。没有或写错了就是空的作者轶事，mod 照样起得来。</summary>
public static class AuthorCornerFile
{
	public static AuthorCorner Load(string modDirectory, Func<string> language, ILog log)
	{
		string path = Path.Combine(modDirectory, AuthorCorner.RelativePath);
		if (!File.Exists(path))
		{
			log.Warn("没找到作者轶事的内容 " + AuthorCorner.RelativePath + "，作者轶事里只剩作品。");
			return AuthorCorner.Empty;
		}
		try
		{
			AuthorCorner corner = AuthorCorner.Parse(File.ReadAllText(path), out List<string> problems);
			foreach (string p in problems)
			{
				log.Warn("作者轶事 " + AuthorCorner.RelativePath + "：" + p);
			}
			corner.Language = language;
			return corner;
		}
		catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
		{
			log.Warn("作者轶事 " + AuthorCorner.RelativePath + " 读不出来：" + ex.Message);
			return AuthorCorner.Empty;
		}
	}
}
