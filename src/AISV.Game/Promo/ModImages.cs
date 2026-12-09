using System;
using System.Collections.Generic;
using System.IO;
using AISV.Core.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.Game.Promo;

/// <summary>
/// 读 mod 文件夹里的图片（作者资料的封面、作者轶事的头像和截图）：只认相对路径，读过的记住，读不出来就当没有。主线程用。
/// </summary>
public sealed class ModImages
{
	private readonly string _modDirectory;

	private readonly ILog _log;

	private readonly Dictionary<string, Texture2D?> _textures = new Dictionary<string, Texture2D?>(StringComparer.Ordinal);

	public ModImages(string modDirectory, ILog log)
	{
		_modDirectory = modDirectory;
		_log = log;
	}

	public Texture2D? Get(string image)
	{
		if (string.IsNullOrWhiteSpace(image) || image.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(image))
		{
			return null;
		}
		if (_textures.TryGetValue(image, out Texture2D? t))
		{
			return t;
		}
		string path = Path.Combine(_modDirectory, image);
		try
		{
			if (File.Exists(path))
			{
				using FileStream fs = File.OpenRead(path);
				t = Texture2D.FromStream(Game1.graphics.GraphicsDevice, fs);
				Color[] px = new Color[t.Width * t.Height];
				t.GetData(px);
				for (int i = 0; i < px.Length; i++)
				{
					px[i] = px[i].A == 255 ? px[i] : Color.FromNonPremultiplied(px[i].R, px[i].G, px[i].B, px[i].A);
				}
				t.SetData(px);
			}
			else
			{
				_log.Debug("mod 文件夹里没有这张图：" + image);
			}
		}
		catch (Exception ex)
		{
			_log.Debug("图片读不出来：" + image + "（" + ex.GetType().Name + "）");
			t = null;
		}
		_textures[image] = t;
		return t;
	}
}
