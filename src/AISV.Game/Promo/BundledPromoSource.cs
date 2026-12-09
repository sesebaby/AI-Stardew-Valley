using System;
using System.IO;
using System.Text.Json.Nodes;
using AISV.Core.Diagnostics;
using AISV.Core.Promo;
using Microsoft.Xna.Framework.Graphics;

namespace AISV.Game.Promo;

/// <summary>
/// mod 自带的作者作品资料：assets/author.json（只使用 campaign 等字段，不含外部链接），
/// 图片写 mod 文件夹里的相对路径（如 assets/author/cover.png）。不联网。
/// </summary>
public sealed class BundledPromoSource : IPromoSource
{
	public const string RelativePath = "assets/author.json";

	private readonly string _modDirectory;

	private readonly ILog _log;

	private readonly ModImages _images;

	public BundledPromoSource(string modDirectory, ILog log)
	{
		_modDirectory = modDirectory;
		_log = log;
		_images = new ModImages(modDirectory, log);
	}

	public bool Available { get; private set; }

	public PromoCampaign Campaign { get; private set; } = new PromoCampaign();

	public int Version { get; private set; }

	public void LoadCached()
	{
		string path = Path.Combine(_modDirectory, RelativePath);
		if (!File.Exists(path))
		{
			return;
		}
		try
		{
			if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject o)
			{
				// 随包的资料只取作品和作者部分，不带外部链接。
				JsonObject? c = o["campaign"] as JsonObject;
				if (c != null)
				{
					c["url"] = "";
				}
				Campaign = PromoCampaign.Parse(c);
				Available = true;
				Version++;
			}
		}
		catch (Exception ex)
		{
			// 文件写错了（坏 JSON、重复的键……）也不能让 mod 起不来。
			_log.Warn("作者资料 assets/author.json 读不出来：" + ex.Message);
		}
	}

	public void Refresh(bool force = false)
	{
	}

	public Texture2D? Texture(string image) => _images.Get(image);
}
