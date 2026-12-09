using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Court;
using AISV.Core.Diagnostics;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Court;

/// <summary>
/// 《鹈鹕镇周报》头版特刊渲染与异步归档器（360x440 复古棕褐色半色调版面）：
/// 1) 复用池化的 360x440 RenderTarget2D，在 try/finally 中严格保存并恢复 RenderTargets 与 Viewport（且在 GetData 前恢复）；
/// 2) 通过 IsBlackFrame 检测黑帧/空帧并无缝切换至完整 CPU 棕褐色半色调木刻像素合成器（RenderCpuNewspaper）；
/// 3) 缓存已生成 Texture2D（LRU 上限 12 张）并通过 Task.Run + SemaphoreSlim + .tmp 原子重命名异步写入 PNG。
/// </summary>
public sealed class FrontPageNewspaperRenderer : IDisposable
{
	public const int Width = 360;
	public const int Height = 440;
	public const int MaxCached = 12;

	private const int BlackSumThreshold = 18;
	private const double BlackRatioThreshold = 0.92;

	// Warm Hearth 复古棕褐色半色调报版色板
	private static readonly Color PaperLight = new(255, 241, 206);   // Hearth.Slip
	private static readonly Color PaperBase = new(244, 224, 180);    // 老化新闻纸
	private static readonly Color PaperMid = new(228, 198, 146);     // 半色调底纸
	private static readonly Color PaperEdge = new(196, 160, 108);
	private static readonly Color Bark = new(82, 42, 20);            // 深木炭墨边
	private static readonly Color Quill = new(68, 30, 14);           // 主油墨
	private static readonly Color QuillMuted = new(126, 82, 48);     // 副标题与版面细线
	private static readonly Color Amber = new(214, 142, 20);
	private static readonly Color Honey = new(255, 226, 150);
	private static readonly Color Berry = new(194, 64, 54);          // 朱红火漆
	private static readonly Color BerryDeep = new(138, 34, 28);
	private static readonly Color Leaf = new(76, 138, 52);           // 橄榄枝无罪花环
	private static readonly Color LeafLight = new(156, 204, 100);
	private static readonly Color IronDark = new(56, 52, 54);
	private static readonly Color IronMid = new(112, 118, 128);

	private readonly string _root;
	private readonly ILog _log;
	private readonly Color[] _pixelBuffer = new Color[Width * Height];
	private readonly Dictionary<string, Texture2D> _cache = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<string> _lruOrder = new(MaxCached + 2);
	private readonly SemaphoreSlim _ioLock = new(1, 1);

	private RenderTarget2D? _pooledTarget;
	private GraphicsDevice? _targetDevice;
	private SpriteBatch? _batch;
	private GraphicsDevice? _batchDevice;
	private Texture2D? _pixel;
	private GraphicsDevice? _pixelDevice;
	private string? _activeFolder;
	private bool _disposed;

	public FrontPageNewspaperRenderer(string modDirectory, ILog? log = null)
	{
		string baseDir = string.IsNullOrWhiteSpace(modDirectory) ? "." : Path.GetFullPath(modDirectory);
		_root = Path.Combine(baseDir, "Data", "court-newspapers");
		_log = log ?? NullLog.Instance;
	}

	private string Folder => Path.Combine(_root, ResolveSaveFolder());

	/// <summary>生成或更新某场听证会/悬案结案的《鹈鹕镇周报》头版图像，缓存纹理并异步保存 PNG，返回完整路径。</summary>
	public string RenderFrontPage(
		HearingCaseRecord hearing,
		Func<string, string>? displayName = null,
		Func<string, NPC?>? npcResolver = null)
	{
		if (hearing == null || _disposed)
		{
			return "";
		}

		EnsureSameSaveFolder();
		string caseKey = string.IsNullOrWhiteSpace(hearing.CaseId)
			? $"court_d{Math.Max(1, hearing.DayNumber)}_{Guid.NewGuid().ToString("N")[..6]}"
			: hearing.CaseId.Trim();
		string fileName = NormalizeFileName(caseKey);
		string fullPath = Path.Combine(Folder, fileName);

		GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
		if (device == null || device.IsDisposed)
		{
			return fullPath;
		}

		string targetNpcName = hearing.Mystery != null && !string.IsNullOrWhiteSpace(hearing.Mystery.TrueCulprit)
			&& hearing.Mystery.SolvedCorrectly
			? hearing.Mystery.TrueCulprit
			: (string.IsNullOrWhiteSpace(hearing.WitnessNpc) ? hearing.DefendantName : hearing.WitnessNpc);
		NPC? portraitNpc = npcResolver?.Invoke(targetNpcName) ?? SafeFindNpc(targetNpcName);
		string speakerLabel = displayName != null
			? displayName(string.IsNullOrWhiteSpace(hearing.DefendantName) ? "Farmer" : hearing.DefendantName)
			: (string.IsNullOrWhiteSpace(hearing.DefendantName) ? "Farmer" : hearing.DefendantName);

		Color[]? renderedPixels = TryRenderNewspaperRt(device, hearing, speakerLabel, portraitNpc);
		if (renderedPixels == null)
		{
			renderedPixels = new Color[Width * Height];
			RenderCpuNewspaper(renderedPixels, hearing, speakerLabel, portraitNpc);
		}

		Texture2D tex = new(device, Width, Height);
		try
		{
			tex.SetData(renderedPixels);
		}
		catch
		{
			if (!tex.IsDisposed)
			{
				tex.Dispose();
			}
			return fullPath;
		}

		RememberInCache(fileName, tex);
		SavePngAsync(Folder, fileName, tex);
		return fullPath;
	}

	/// <summary>按完整路径、文件名或 CaseId 从缓存或磁盘加载周报头版纹理。</summary>
	public Texture2D? GetTexture(string? pathOrKey)
	{
		if (_disposed || string.IsNullOrWhiteSpace(pathOrKey))
		{
			return null;
		}

		EnsureSameSaveFolder();
		string raw = pathOrKey.Trim();
		string key = NormalizeFileName(Path.GetFileName(raw));

		if (_cache.TryGetValue(key, out Texture2D? cached))
		{
			if (!cached.IsDisposed)
			{
				TouchLru(key);
				return cached;
			}
			_cache.Remove(key);
			_lruOrder.Remove(key);
		}

		GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
		if (device == null || device.IsDisposed)
		{
			return null;
		}

		Texture2D? loaded = null;
		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;
			string diskPath = File.Exists(raw) ? raw : Path.Combine(Folder, key);
			if (File.Exists(diskPath))
			{
				using FileStream stream = File.OpenRead(diskPath);
				loaded = Texture2D.FromStream(device, stream);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取周报头版图片 {key} 失败：{ex.Message}");
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}

		if (loaded != null)
		{
			RememberInCache(key, loaded);
		}
		return loaded;
	}

	/// <summary>检测像素缓冲是否为空帧或近黑帧。</summary>
	public static bool IsBlackFrame(Color[]? pixels)
	{
		if (pixels == null || pixels.Length == 0)
		{
			return true;
		}
		int dark = 0;
		for (int i = 0; i < pixels.Length; i++)
		{
			Color c = pixels[i];
			if (c.A == 0 || c.R + c.G + c.B < BlackSumThreshold)
			{
				dark++;
			}
		}
		return (double)dark / pixels.Length > BlackRatioThreshold;
	}

	public void OnReturnedToTitle()
	{
		ClearTextureCache();
		_activeFolder = null;
	}

	public void Dispose()
	{
		_disposed = true;
		ClearTextureCache();
		if (_pooledTarget != null && !_pooledTarget.IsDisposed)
		{
			_pooledTarget.Dispose();
		}
		_pooledTarget = null;
		_targetDevice = null;

		if (_batch != null && !_batch.IsDisposed)
		{
			_batch.Dispose();
		}
		_batch = null;
		_batchDevice = null;

		if (_pixel != null && !_pixel.IsDisposed)
		{
			_pixel.Dispose();
		}
		_pixel = null;
		_pixelDevice = null;

		_ioLock.Dispose();
	}

	private Color[]? TryRenderNewspaperRt(
		GraphicsDevice gd,
		HearingCaseRecord hearing,
		string speakerLabel,
		NPC? portraitNpc)
	{
		SpriteFont? titleFont = Game1.dialogueFont ?? Game1.smallFont;
		SpriteFont? bodyFont = Game1.smallFont ?? Game1.dialogueFont;
		if (titleFont == null || bodyFont == null)
		{
			return null;
		}

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool batchActive = false;

		try
		{
			RenderTarget2D target = EnsureTarget(gd);
			SpriteBatch sb = EnsureBatch(gd);
			Texture2D px = EnsurePixel(gd);

			gd.SetRenderTarget(target);
			gd.Viewport = new Viewport(0, 0, Width, Height);
			gd.Clear(PaperBase);

			sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null);
			batchActive = true;

			// 1. 复古新闻纸半色调噪点与双线报框
			FillRect(sb, px, new Rectangle(0, 0, Width, Height), PaperBase);
			for (int y = 6; y < Height - 6; y += 6)
			{
				for (int x = 6; x < Width - 6; x += 6)
				{
					if (((x / 6 + y / 6) & 1) == 0)
					{
						FillRect(sb, px, new Rectangle(x, y, 2, 2), PaperEdge * 0.25f);
					}
				}
			}
			DrawBorder(sb, px, new Rectangle(6, 6, Width - 12, Height - 12), Bark, 3);
			DrawBorder(sb, px, new Rectangle(12, 12, Width - 24, Height - 24), QuillMuted, 1);

			// 2. 报头横幅
			Rectangle masthead = new(18, 18, Width - 36, 54);
			FillRect(sb, px, masthead, PaperLight);
			DrawBorder(sb, px, masthead, Bark, 2);
			const float mastScale = 0.78f;
			string mastText = PrepareLabel(bodyFont, "《鹈鹕镇周报》", "PELICAN GAZETTE");
			Vector2 mastSize = SafeMeasure(bodyFont, mastText) * mastScale;
			sb.DrawString(bodyFont, mastText, new Vector2(masthead.Center.X - mastSize.X * 0.5f, masthead.Y + 4f), Quill, 0f, Vector2.Zero, mastScale, SpriteEffects.None, 0f);

			const float issueScale = 0.56f;
			string issueBar = PrepareFontText(bodyFont, $"DAY {Math.Max(1, hearing.DayNumber + 1)}  *  SPECIAL EDITION");
			Vector2 issueSize = SafeMeasure(bodyFont, issueBar) * issueScale;
			sb.DrawString(bodyFont, issueBar, new Vector2(masthead.Center.X - issueSize.X * 0.5f, masthead.Bottom - issueSize.Y - 3f), QuillMuted, 0f, Vector2.Zero, issueScale, SpriteEffects.None, 0f);

			// 3. 大字头条区
			Rectangle headlineBox = new(18, 78, Width - 36, 58);
			FillRect(sb, px, headlineBox, PaperMid);
			DrawBorder(sb, px, headlineBox, QuillMuted, 1);
			string headline = PrepareLabel(bodyFont, hearing.NewspaperHeadline, BuildAsciiHeadline(hearing, speakerLabel));
			DrawWrappedText(sb, bodyFont, headline, new Rectangle(headlineBox.X + 8, headlineBox.Y + 3, headlineBox.Width - 16, headlineBox.Height - 5), Quill, 2, 0.76f);

			// 4. 中段木刻插画与火漆印章区
			Rectangle woodcutBox = new(24, 142, Width - 48, 140);
			FillRect(sb, px, woodcutBox, PaperLight);
			DrawBorder(sb, px, woodcutBox, Bark, 2);
			DrawWoodcutHalftoneBg(sb, px, woodcutBox);
			DrawPortraitInWoodcut(sb, px, woodcutBox, portraitNpc);
			DrawSealMotifRt(sb, px, woodcutBox, hearing.NewspaperSeal);

			// 5. 两栏新闻排印线与正文摘要
			Rectangle copyBox = new(18, 288, Width - 36, 96);
			FillRect(sb, px, copyBox, PaperLight);
			DrawBorder(sb, px, copyBox, QuillMuted, 1);
			FillRect(sb, px, new Rectangle(copyBox.Center.X, copyBox.Y + 8, 1, copyBox.Height - 16), PaperEdge);

			string bodyCopy = PrepareLabel(bodyFont, hearing.NewspaperBody, BuildAsciiSubhead(hearing, speakerLabel));
			DrawWrappedText(sb, bodyFont, bodyCopy, new Rectangle(copyBox.X + 8, copyBox.Y + 6, copyBox.Width / 2 - 14, copyBox.Height - 10), Quill, 4, 0.62f);
			for (int row = 0; row < 5; row++)
			{
				int lineY = copyBox.Y + 13 + row * 16;
				int lineW = row == 4 ? (copyBox.Width / 2 - 36) : (copyBox.Width / 2 - 20);
				FillRect(sb, px, new Rectangle(copyBox.Center.X + 10, lineY, lineW, 3), QuillMuted * 0.55f);
			}

			// 6. 底部裁定印章条
			Rectangle footer = new(18, 390, Width - 36, 30);
			Color footerBg = hearing.NewspaperSeal switch
			{
				NewspaperSealKind.AcquittedWreath => Leaf,
				NewspaperSealKind.DetectiveMedal => Amber,
				NewspaperSealKind.WantedJailBars => Berry,
				_ => QuillMuted
			};
			FillRect(sb, px, footer, footerBg);
			DrawBorder(sb, px, footer, Bark, 2);
			const float sealScale = 0.72f;
			string sealTag = PrepareLabel(bodyFont, SealLabelZh(hearing.NewspaperSeal, hearing.Verdict), SealLabelAscii(hearing.NewspaperSeal, hearing.Verdict));
			Vector2 tagSize = SafeMeasure(bodyFont, sealTag) * sealScale;
			sb.DrawString(bodyFont, sealTag, new Vector2(footer.Center.X - tagSize.X * 0.5f, footer.Center.Y - tagSize.Y * 0.5f), PaperLight, 0f, Vector2.Zero, sealScale, SpriteEffects.None, 0f);

			sb.End();
			batchActive = false;

			// 必须在 GetData 之前恢复 RenderTarget 与 Viewport
			gd.SetRenderTargets(prevTargets);
			gd.Viewport = prevViewport;

			target.GetData(_pixelBuffer);
			if (IsBlackFrame(_pixelBuffer))
			{
				_log.Debug($"周报头版 RenderTarget 抓取 {hearing.CaseId} 为空帧，自动切换 CPU 半色调合成兜底。");
				return null;
			}

			Color[] copy = new Color[_pixelBuffer.Length];
			Array.Copy(_pixelBuffer, copy, copy.Length);
			return copy;
		}
		catch (Exception ex)
		{
			_log.Debug($"周报头版 RenderTarget 渲染异常（{hearing.CaseId}），自动切换 CPU 兜底：{ex.Message}");
			return null;
		}
		finally
		{
			if (batchActive)
			{
				try { _batch?.End(); } catch { }
			}
			if (!gd.IsDisposed)
			{
				try
				{
					gd.SetRenderTargets(prevTargets);
					gd.Viewport = prevViewport;
				}
				catch
				{
				}
			}
		}
	}

	private static void RenderCpuNewspaper(
		Color[] buf,
		HearingCaseRecord hearing,
		string speakerLabel,
		NPC? portraitNpc)
	{
		// 1. 复古新闻纸底色 + 半色调点阵网点
		CpuFillRect(buf, 0, 0, Width, Height, PaperBase);
		for (int y = 6; y < Height - 6; y++)
		{
			for (int x = 6; x < Width - 6; x++)
			{
				if ((x % 4 == 0) && (y % 4 == 0))
				{
					buf[y * Width + x] = Color.Lerp(PaperBase, PaperEdge, 0.35f);
				}
			}
		}
		CpuDrawBorder(buf, 6, 6, Width - 12, Height - 12, Bark, 3);
		CpuDrawBorder(buf, 12, 12, Width - 24, Height - 24, QuillMuted, 1);

		// 2. 报头横幅
		CpuFillRect(buf, 18, 18, Width - 36, 54, PaperLight);
		CpuDrawBorder(buf, 18, 18, Width - 36, 54, Bark, 2);
		CpuDrawAsciiCentered(buf, 18, 24, Width - 36, "PELICAN GAZETTE", 2, Quill);
		CpuDrawAsciiCentered(buf, 18, 54, Width - 36, $"DAY {Math.Max(1, hearing.DayNumber + 1)} * SPECIAL EDITION", 1, QuillMuted);

		// 3. 大字头条框
		CpuFillRect(buf, 18, 78, Width - 36, 58, PaperMid);
		CpuDrawBorder(buf, 18, 78, Width - 36, 58, QuillMuted, 1);
		string asciiHead = BuildAsciiHeadline(hearing, speakerLabel);
		CpuDrawAsciiCentered(buf, 22, 99, Width - 44, asciiHead, 2, Quill);

		// 4. 木刻版画插图框（含棕褐色半色调斜线 + 肖像 + 印章图案）
		const int woodX = 24;
		const int woodY = 142;
		const int woodW = Width - 48;
		const int woodH = 140;
		CpuFillRect(buf, woodX, woodY, woodW, woodH, PaperLight);
		for (int y = woodY + 4; y < woodY + woodH - 4; y += 3)
		{
			for (int x = woodX + 4; x < woodX + woodW - 4; x += 3)
			{
				if (((x + y) & 1) == 0)
				{
					buf[y * Width + x] = Color.Lerp(PaperLight, PaperEdge, 0.42f);
				}
			}
		}
		CpuDrawBorder(buf, woodX, woodY, woodW, woodH, Bark, 2);
		CpuBlitSepiaPortrait(buf, portraitNpc, woodX + 20, woodY + 12, 116);
		CpuDrawSealIllustration(buf, woodX + woodW - 142, woodY + 10, 120, hearing.NewspaperSeal);

		// 5. 仿新闻双栏排版细线
		CpuFillRect(buf, 18, 288, Width - 36, 96, PaperLight);
		CpuDrawBorder(buf, 18, 288, Width - 36, 96, QuillMuted, 1);
		CpuFillRect(buf, Width / 2, 296, 1, 80, PaperEdge);

		string subline = BuildAsciiSubhead(hearing, speakerLabel);
		CpuDrawAsciiText(buf, 26, 298, subline.Length > 22 ? subline[..22] : subline, 1, Quill);
		for (int row = 0; row < 5; row++)
		{
			int ly = 316 + row * 13;
			int wL = row == 4 ? 96 : 138;
			int wR = row == 4 ? 88 : 138;
			CpuFillRect(buf, 26, ly, wL, 3, Color.Lerp(PaperLight, QuillMuted, 0.55f));
			CpuFillRect(buf, Width / 2 + 12, 298 + row * 15, wR, 3, Color.Lerp(PaperLight, QuillMuted, 0.55f));
		}

		// 6. 底部裁定印章条
		Color footerBg = hearing.NewspaperSeal switch
		{
			NewspaperSealKind.AcquittedWreath => Leaf,
			NewspaperSealKind.DetectiveMedal => Amber,
			NewspaperSealKind.WantedJailBars => Berry,
			_ => QuillMuted
		};
		CpuFillRect(buf, 18, 390, Width - 36, 30, footerBg);
		CpuDrawBorder(buf, 18, 390, Width - 36, 30, Bark, 2);
		CpuDrawAsciiCentered(buf, 18, 398, Width - 36, SealLabelAscii(hearing.NewspaperSeal, hearing.Verdict), 2, PaperLight);
	}

	private static void DrawWoodcutHalftoneBg(SpriteBatch sb, Texture2D px, Rectangle box)
	{
		for (int y = box.Y + 4; y < box.Bottom - 4; y += 4)
		{
			FillRect(sb, px, new Rectangle(box.X + 4, y, box.Width - 8, 1), PaperEdge * 0.35f);
		}
	}

	private static void DrawPortraitInWoodcut(SpriteBatch sb, Texture2D px, Rectangle box, NPC? npc)
	{
		Rectangle frame = new(box.X + 18, box.Y + 10, 118, 118);
		FillRect(sb, px, frame, PaperMid);
		DrawBorder(sb, px, frame, Bark, 2);
		Texture2D? portrait = npc?.Portrait;
		if (portrait != null && !portrait.IsDisposed && portrait.Width >= 64 && portrait.Height >= 64)
		{
			Rectangle src = new(0, 0, 64, 64);
			Rectangle dst = new(frame.X + 5, frame.Y + 5, frame.Width - 10, frame.Height - 10);
			sb.Draw(portrait, dst, src, new Color(240, 222, 192));
		}
	}

	private static void DrawSealMotifRt(SpriteBatch sb, Texture2D px, Rectangle box, NewspaperSealKind seal)
	{
		Rectangle emblem = new(box.Right - 140, box.Y + 10, 120, 120);
		FillRect(sb, px, emblem, PaperBase);
		DrawBorder(sb, px, emblem, Bark, 2);

		if (seal == NewspaperSealKind.WantedJailBars)
		{
			for (int bar = 0; bar < 5; bar++)
			{
				FillRect(sb, px, new Rectangle(emblem.X + 16 + bar * 21, emblem.Y + 12, 6, emblem.Height - 24), IronDark);
			}
			FillRect(sb, px, new Rectangle(emblem.X + 10, emblem.Center.Y - 12, emblem.Width - 20, 24), Berry);
			DrawBorder(sb, px, new Rectangle(emblem.X + 10, emblem.Center.Y - 12, emblem.Width - 20, 24), Bark, 2);
		}
		else if (seal == NewspaperSealKind.AcquittedWreath)
		{
			DrawBorder(sb, px, new Rectangle(emblem.X + 16, emblem.Y + 16, emblem.Width - 32, emblem.Height - 32), Leaf, 8);
			FillRect(sb, px, new Rectangle(emblem.Center.X - 18, emblem.Center.Y - 18, 36, 36), Berry);
			FillRect(sb, px, new Rectangle(emblem.Center.X - 10, emblem.Center.Y - 10, 20, 20), Honey);
		}
		else if (seal == NewspaperSealKind.DetectiveMedal)
		{
			FillRect(sb, px, new Rectangle(emblem.Center.X - 30, emblem.Center.Y - 30, 60, 60), Amber);
			DrawBorder(sb, px, new Rectangle(emblem.Center.X - 30, emblem.Center.Y - 30, 60, 60), Bark, 2);
			FillRect(sb, px, new Rectangle(emblem.Center.X - 14, emblem.Center.Y - 14, 28, 28), Honey);
		}
		else
		{
			// 社区听证天平
			FillRect(sb, px, new Rectangle(emblem.Center.X - 3, emblem.Y + 22, 6, 72), Bark);
			FillRect(sb, px, new Rectangle(emblem.X + 20, emblem.Y + 34, emblem.Width - 40, 5), Bark);
			FillRect(sb, px, new Rectangle(emblem.X + 20, emblem.Y + 58, 24, 8), Amber);
			FillRect(sb, px, new Rectangle(emblem.Right - 44, emblem.Y + 58, 24, 8), Amber);
		}
	}

	private static void CpuBlitSepiaPortrait(Color[] dest, NPC? npc, int dx0, int dy0, int destSize)
	{
		CpuFillRect(dest, dx0, dy0, destSize, destSize, PaperMid);
		CpuDrawBorder(dest, dx0, dy0, destSize, destSize, Bark, 2);
		Texture2D? portrait = npc?.Portrait;
		if (portrait == null || portrait.IsDisposed || portrait.Width < 64 || portrait.Height < 64)
		{
			return;
		}
		try
		{
			Color[] src = new Color[64 * 64];
			portrait.GetData(0, new Rectangle(0, 0, 64, 64), src, 0, src.Length);
			int inner = destSize - 8;
			for (int dy = 0; dy < inner; dy++)
			{
				int py = dy0 + 4 + dy;
				int sy = dy * 64 / inner;
				for (int dx = 0; dx < inner; dx++)
				{
					int px = dx0 + 4 + dx;
					int sx = dx * 64 / inner;
					Color sc = src[sy * 64 + sx];
					if (sc.A == 0)
					{
						continue;
					}
					float luma = (0.299f * sc.R + 0.587f * sc.G + 0.114f * sc.B) / 255f;
					Color sepia = Color.Lerp(Quill, PaperLight, luma);
					int idx = py * Width + px;
					dest[idx] = Color.Lerp(dest[idx], sepia, sc.A / 255f);
				}
			}
		}
		catch
		{
		}
	}

	private static void CpuDrawSealIllustration(Color[] buf, int x0, int y0, int size, NewspaperSealKind seal)
	{
		CpuFillRect(buf, x0, y0, size, size, PaperBase);
		CpuDrawBorder(buf, x0, y0, size, size, Bark, 2);

		if (seal == NewspaperSealKind.WantedJailBars)
		{
			for (int i = 0; i < 5; i++)
			{
				CpuFillRect(buf, x0 + 16 + i * 21, y0 + 12, 6, size - 24, IronDark);
				CpuFillRect(buf, x0 + 17 + i * 21, y0 + 12, 2, size - 24, IronMid);
			}
			CpuFillRect(buf, x0 + 10, y0 + size / 2 - 12, size - 20, 24, Berry);
			CpuDrawBorder(buf, x0 + 10, y0 + size / 2 - 12, size - 20, 24, Bark, 2);
			CpuDrawAsciiCentered(buf, x0 + 10, y0 + size / 2 - 4, size - 20, "GUILTY", 1, PaperLight);
		}
		else if (seal == NewspaperSealKind.AcquittedWreath)
		{
			CpuDrawBorder(buf, x0 + 16, y0 + 16, size - 32, size - 32, Leaf, 8);
			CpuDrawBorder(buf, x0 + 20, y0 + 20, size - 40, size - 40, LeafLight, 2);
			CpuFillRect(buf, x0 + size / 2 - 16, y0 + size / 2 - 16, 32, 32, Berry);
			CpuFillRect(buf, x0 + size / 2 - 8, y0 + size / 2 - 8, 16, 16, Honey);
		}
		else if (seal == NewspaperSealKind.DetectiveMedal)
		{
			CpuFillRect(buf, x0 + size / 2 - 28, y0 + size / 2 - 28, 56, 56, Amber);
			CpuDrawBorder(buf, x0 + size / 2 - 28, y0 + size / 2 - 28, 56, 56, Bark, 2);
			CpuFillRect(buf, x0 + size / 2 - 14, y0 + size / 2 - 14, 28, 28, Honey);
			CpuDrawAsciiCentered(buf, x0 + 16, y0 + size / 2 - 4, size - 32, "SOLVED", 1, Quill);
		}
		else
		{
			CpuFillRect(buf, x0 + size / 2 - 3, y0 + 20, 6, size - 40, Bark);
			CpuFillRect(buf, x0 + 20, y0 + 32, size - 40, 5, Bark);
			CpuFillRect(buf, x0 + 20, y0 + 54, 24, 8, Amber);
			CpuFillRect(buf, x0 + size - 44, y0 + 54, 24, 8, Amber);
		}
	}

	private static string BuildAsciiHeadline(HearingCaseRecord hearing, string speakerLabel)
	{
		string who = ToAsciiOrDefault(speakerLabel, "FARMER");
		if (hearing.NewspaperSeal == NewspaperSealKind.DetectiveMedal)
		{
			return $"MYSTERY SOLVED: {who}";
		}
		return hearing.Verdict switch
		{
			VerdictTier.Acquitted => $"ACQUITTED: {who}",
			VerdictTier.CommunityService => $"SERVICE ORDER: {who}",
			VerdictTier.PerjuryPenalty => $"PERJURY FINE: {who}",
			_ => $"VERDICT UPHELD: {who}"
		};
	}

	private static string BuildAsciiSubhead(HearingCaseRecord hearing, string speakerLabel)
	{
		string venue = ToAsciiOrDefault(hearing.VenueName, "PELICAN TOWN");
		return $"{venue} SCORE {hearing.FinalVerdictScore}/100";
	}

	private static string SealLabelZh(NewspaperSealKind seal, VerdictTier tier) => seal switch
	{
		NewspaperSealKind.DetectiveMedal => "神探破案勋章",
		NewspaperSealKind.AcquittedWreath => "当庭无罪花环",
		NewspaperSealKind.WantedJailBars => tier == VerdictTier.PerjuryPenalty ? "伪证加罚通告" : "维持原判通告",
		_ => "社区劳动抵债"
	};

	private static string SealLabelAscii(NewspaperSealKind seal, VerdictTier tier) => seal switch
	{
		NewspaperSealKind.DetectiveMedal => "DETECTIVE MEDAL",
		NewspaperSealKind.AcquittedWreath => "ACQUITTED WREATH",
		NewspaperSealKind.WantedJailBars => tier == VerdictTier.PerjuryPenalty ? "PERJURY PENALTY" : "VERDICT UPHELD",
		_ => "COMMUNITY SERVICE"
	};

	private static string ToAsciiOrDefault(string? text, string fallback)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return fallback;
		}
		StringBuilder sb = new(text.Length);
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (c >= ' ' && c <= '~')
			{
				sb.Append(char.ToUpperInvariant(c));
			}
		}
		string res = sb.ToString().Trim();
		return res.Length > 0 ? res : fallback;
	}

	private static NPC? SafeFindNpc(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		try
		{
			return Game1.getCharacterFromName(name);
		}
		catch
		{
			return null;
		}
	}

	private void SavePngAsync(string folder, string fileName, Texture2D texture)
	{
		try
		{
			using MemoryStream ms = new(16384);
			texture.SaveAsPng(ms, texture.Width, texture.Height);
			byte[] pngBytes = ms.ToArray();
			string fullPath = Path.Combine(folder, fileName);
			_ = Task.Run(async () =>
			{
				if (_disposed)
				{
					return;
				}
				bool locked = false;
				string? tmpPath = null;
				try
				{
					await _ioLock.WaitAsync().ConfigureAwait(false);
					locked = true;
					Directory.CreateDirectory(folder);
					tmpPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
					await File.WriteAllBytesAsync(tmpPath, pngBytes).ConfigureAwait(false);
					File.Move(tmpPath, fullPath, overwrite: true);
					tmpPath = null;
				}
				catch (ObjectDisposedException)
				{
				}
				catch (Exception ex)
				{
					_log.Warn($"异步保存周报头版 {fileName} 失败：{ex.Message}");
				}
				finally
				{
					if (tmpPath != null)
					{
						try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
					}
					if (locked)
					{
						try { _ioLock.Release(); } catch (ObjectDisposedException) { }
					}
				}
			});
		}
		catch (Exception ex)
		{
			_log.Warn($"编码周报头版 {fileName} 失败：{ex.Message}");
		}
	}

	private void EnsureSameSaveFolder()
	{
		string current = Folder;
		if (string.Equals(_activeFolder, current, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		ClearTextureCache();
		_activeFolder = current;
	}

	private void ClearTextureCache()
	{
		foreach (Texture2D tex in _cache.Values)
		{
			if (!tex.IsDisposed)
			{
				tex.Dispose();
			}
		}
		_cache.Clear();
		_lruOrder.Clear();
	}

	private void RememberInCache(string key, Texture2D tex)
	{
		if (_cache.TryGetValue(key, out Texture2D? existing) && !ReferenceEquals(existing, tex) && !existing.IsDisposed)
		{
			existing.Dispose();
		}
		_cache[key] = tex;
		TouchLru(key);
		while (_lruOrder.Count > MaxCached)
		{
			string oldest = _lruOrder[0];
			_lruOrder.RemoveAt(0);
			if (_cache.Remove(oldest, out Texture2D? oldTex) && oldTex != null && !oldTex.IsDisposed)
			{
				oldTex.Dispose();
			}
		}
	}

	private void TouchLru(string key)
	{
		_lruOrder.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
		_lruOrder.Add(key);
	}

	private RenderTarget2D EnsureTarget(GraphicsDevice gd)
	{
		if (_pooledTarget == null || _pooledTarget.IsDisposed || _targetDevice != gd)
		{
			if (_pooledTarget != null && !_pooledTarget.IsDisposed)
			{
				_pooledTarget.Dispose();
			}
			_pooledTarget = new RenderTarget2D(gd, Width, Height, false, SurfaceFormat.Color, DepthFormat.None);
			_targetDevice = gd;
		}
		return _pooledTarget;
	}

	private SpriteBatch EnsureBatch(GraphicsDevice gd)
	{
		if (_batch == null || _batch.IsDisposed || _batchDevice != gd)
		{
			if (_batch != null && !_batch.IsDisposed)
			{
				_batch.Dispose();
			}
			_batch = new SpriteBatch(gd);
			_batchDevice = gd;
		}
		return _batch;
	}

	private Texture2D EnsurePixel(GraphicsDevice gd)
	{
		if (_pixel == null || _pixel.IsDisposed || _pixelDevice != gd)
		{
			if (_pixel != null && !_pixel.IsDisposed)
			{
				_pixel.Dispose();
			}
			_pixel = new Texture2D(gd, 1, 1);
			_pixel.SetData(new[] { Color.White });
			_pixelDevice = gd;
		}
		return _pixel;
	}

	private static string NormalizeFileName(string fileName)
	{
		string name = Path.GetFileName((fileName ?? "").Trim());
		char[] invalid = Path.GetInvalidFileNameChars();
		if (name.IndexOfAny(invalid) >= 0)
		{
			StringBuilder sb = new(name.Length);
			for (int i = 0; i < name.Length; i++)
			{
				if (Array.IndexOf(invalid, name[i]) < 0)
				{
					sb.Append(name[i]);
				}
			}
			name = sb.ToString().Trim();
		}
		if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || string.Equals(name, ".png", StringComparison.OrdinalIgnoreCase))
		{
			name = "frontpage";
		}
		return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name : name + ".png";
	}

	private static string ResolveSaveFolder()
	{
		string candidate = !string.IsNullOrWhiteSpace(Constants.SaveFolderName)
			? Constants.SaveFolderName
			: !string.IsNullOrWhiteSpace(Constants.CurrentSavePath)
				? Path.GetFileName(Constants.CurrentSavePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
				: $"save_{Game1.uniqueIDForThisGame}";
		if (string.IsNullOrWhiteSpace(candidate))
		{
			candidate = $"save_{Game1.uniqueIDForThisGame}";
		}
		char[] invalid = Path.GetInvalidFileNameChars();
		char[] chars = candidate.ToCharArray();
		for (int i = 0; i < chars.Length; i++)
		{
			if (Array.IndexOf(invalid, chars[i]) >= 0)
			{
				chars[i] = '_';
			}
		}
		return new string(chars);
	}

	private static void FillRect(SpriteBatch sb, Texture2D px, Rectangle r, Color c) => sb.Draw(px, r, c);

	private static void DrawBorder(SpriteBatch sb, Texture2D px, Rectangle r, Color c, int thickness)
	{
		sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, thickness), c);
		sb.Draw(px, new Rectangle(r.X, r.Bottom - thickness, r.Width, thickness), c);
		sb.Draw(px, new Rectangle(r.X, r.Y, thickness, r.Height), c);
		sb.Draw(px, new Rectangle(r.Right - thickness, r.Y, thickness, r.Height), c);
	}

	private static string PrepareLabel(SpriteFont font, string? raw, string asciiFallback)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return PrepareFontText(font, asciiFallback);
		}
		string fixedText = Glyphs.Fix(raw.Replace('\r', ' ').Replace('\n', ' ').Trim());
		if (font.DefaultCharacter != null)
		{
			return fixedText;
		}
		foreach (char c in fixedText)
		{
			if (!char.IsWhiteSpace(c) && !font.Characters.Contains(c))
			{
				return PrepareFontText(font, asciiFallback);
			}
		}
		return fixedText;
	}

	private static string PrepareFontText(SpriteFont font, string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string fixedText = Glyphs.Fix(raw.Replace('\r', ' ').Replace('\n', ' ').Trim());
		if (font.DefaultCharacter != null)
		{
			return fixedText;
		}
		StringBuilder sb = new(fixedText.Length);
		foreach (char c in fixedText)
		{
			if (c == ' ' || font.Characters.Contains(c))
			{
				sb.Append(c);
			}
		}
		return sb.ToString();
	}

	private static Vector2 SafeMeasure(SpriteFont font, string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return Vector2.Zero;
		}
		try
		{
			return font.MeasureString(text);
		}
		catch
		{
			return new Vector2(text.Length * 10f, 18f);
		}
	}

	private static void DrawWrappedText(SpriteBatch sb, SpriteFont font, string text, Rectangle bounds, Color color, int maxLines, float scale = 1f)
	{
		if (string.IsNullOrWhiteSpace(text) || maxLines <= 0 || bounds.Width <= 0 || bounds.Height <= 0 || scale <= 0f)
		{
			return;
		}
		float lineH = Math.Max(12f, SafeMeasure(font, "Ay").Y * scale);
		string ellipsis = (font.DefaultCharacter != null || font.Characters.Contains('…')) ? "…" : "...";
		int idx = 0;
		int lineIdx = 0;
		string remaining = text.Trim();
		while (idx < remaining.Length && lineIdx < maxLines && bounds.Y + (lineIdx + 1) * lineH <= bounds.Bottom)
		{
			bool isLastAllowedLine = lineIdx + 1 >= maxLines || bounds.Y + (lineIdx + 2) * lineH > bounds.Bottom;
			int end = idx;
			int lastSpace = -1;
			while (end < remaining.Length)
			{
				if (remaining[end] == ' ')
				{
					lastSpace = end;
				}
				if (SafeMeasure(font, remaining.Substring(idx, end - idx + 1)).X * scale > bounds.Width)
				{
					break;
				}
				end++;
			}
			string line;
			if (end >= remaining.Length)
			{
				line = remaining.Substring(idx).Trim();
				idx = remaining.Length;
			}
			else if (isLastAllowedLine)
			{
				int split = Math.Max(idx + 1, end);
				while (split > idx + 1 && SafeMeasure(font, remaining.Substring(idx, split - idx).TrimEnd() + ellipsis).X * scale > bounds.Width)
				{
					split--;
				}
				line = remaining.Substring(idx, split - idx).TrimEnd() + ellipsis;
				idx = remaining.Length;
			}
			else
			{
				int split = lastSpace > idx ? lastSpace : Math.Max(idx + 1, end);
				line = remaining.Substring(idx, split - idx).Trim();
				idx = split;
				while (idx < remaining.Length && remaining[idx] == ' ')
				{
					idx++;
				}
			}
			sb.DrawString(font, line, new Vector2(bounds.X, bounds.Y + lineIdx * lineH), color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
			lineIdx++;
		}
	}

	private static void CpuFillRect(Color[] buf, int x, int y, int w, int h, Color c)
	{
		int x0 = Math.Max(0, x);
		int y0 = Math.Max(0, y);
		int x1 = Math.Min(Width, x + w);
		int y1 = Math.Min(Height, y + h);
		for (int py = y0; py < y1; py++)
		{
			for (int px = x0; px < x1; px++)
			{
				buf[py * Width + px] = c;
			}
		}
	}

	private static void CpuDrawBorder(Color[] buf, int x, int y, int w, int h, Color c, int thickness)
	{
		CpuFillRect(buf, x, y, w, thickness, c);
		CpuFillRect(buf, x, y + h - thickness, w, thickness, c);
		CpuFillRect(buf, x, y, thickness, h, c);
		CpuFillRect(buf, x + w - thickness, y, thickness, h, c);
	}

	private static void CpuDrawAsciiCentered(Color[] buf, int x, int y, int w, string text, int scale, Color c)
	{
		int textW = text.Length * 6 * scale;
		int startX = x + Math.Max(0, (w - textW) / 2);
		CpuDrawAsciiText(buf, startX, y, text, scale, c);
	}

	private static void CpuDrawAsciiText(Color[] buf, int x, int y, string text, int scale, Color c)
	{
		int cursorX = x;
		for (int i = 0; i < text.Length; i++)
		{
			char ch = char.ToUpperInvariant(text[i]);
			if (ch == ' ')
			{
				cursorX += 4 * scale;
				continue;
			}
			byte[] glyph = GetMiniGlyph5x7(ch);
			for (int col = 0; col < 5; col++)
			{
				byte colBits = glyph[col];
				for (int row = 0; row < 7; row++)
				{
					if ((colBits & (1 << row)) != 0)
					{
						CpuFillRect(buf, cursorX + col * scale, y + row * scale, scale, scale, c);
					}
				}
			}
			cursorX += 6 * scale;
		}
	}

	private static byte[] GetMiniGlyph5x7(char c) => c switch
	{
		'A' => new byte[] { 0x7E, 0x09, 0x09, 0x09, 0x7E },
		'B' => new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x36 },
		'C' => new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x22 },
		'D' => new byte[] { 0x7F, 0x41, 0x41, 0x22, 0x1C },
		'E' => new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x41 },
		'F' => new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x01 },
		'G' => new byte[] { 0x3E, 0x41, 0x49, 0x49, 0x7A },
		'H' => new byte[] { 0x7F, 0x08, 0x08, 0x08, 0x7F },
		'I' => new byte[] { 0x00, 0x41, 0x7F, 0x41, 0x00 },
		'J' => new byte[] { 0x20, 0x40, 0x41, 0x3F, 0x01 },
		'K' => new byte[] { 0x7F, 0x08, 0x14, 0x22, 0x41 },
		'L' => new byte[] { 0x7F, 0x40, 0x40, 0x40, 0x40 },
		'M' => new byte[] { 0x7F, 0x02, 0x0C, 0x02, 0x7F },
		'N' => new byte[] { 0x7F, 0x04, 0x08, 0x10, 0x7F },
		'O' => new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x3E },
		'P' => new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x06 },
		'Q' => new byte[] { 0x3E, 0x41, 0x51, 0x21, 0x5E },
		'R' => new byte[] { 0x7F, 0x09, 0x19, 0x29, 0x46 },
		'S' => new byte[] { 0x46, 0x49, 0x49, 0x49, 0x31 },
		'T' => new byte[] { 0x01, 0x01, 0x7F, 0x01, 0x01 },
		'U' => new byte[] { 0x3F, 0x40, 0x40, 0x40, 0x3F },
		'V' => new byte[] { 0x1F, 0x20, 0x40, 0x20, 0x1F },
		'W' => new byte[] { 0x7F, 0x20, 0x18, 0x20, 0x7F },
		'X' => new byte[] { 0x63, 0x14, 0x08, 0x14, 0x63 },
		'Y' => new byte[] { 0x03, 0x04, 0x78, 0x04, 0x03 },
		'Z' => new byte[] { 0x61, 0x51, 0x49, 0x45, 0x43 },
		'0' => new byte[] { 0x3E, 0x51, 0x49, 0x45, 0x3E },
		'1' => new byte[] { 0x00, 0x42, 0x7F, 0x40, 0x00 },
		'2' => new byte[] { 0x42, 0x61, 0x51, 0x49, 0x46 },
		'3' => new byte[] { 0x21, 0x41, 0x45, 0x4B, 0x31 },
		'4' => new byte[] { 0x18, 0x14, 0x12, 0x7F, 0x10 },
		'5' => new byte[] { 0x27, 0x45, 0x45, 0x45, 0x39 },
		'6' => new byte[] { 0x3C, 0x4A, 0x49, 0x49, 0x30 },
		'7' => new byte[] { 0x01, 0x71, 0x09, 0x05, 0x03 },
		'8' => new byte[] { 0x36, 0x49, 0x49, 0x49, 0x36 },
		'9' => new byte[] { 0x06, 0x49, 0x49, 0x29, 0x1E },
		':' => new byte[] { 0x00, 0x36, 0x36, 0x00, 0x00 },
		'-' => new byte[] { 0x08, 0x08, 0x08, 0x08, 0x08 },
		'/' => new byte[] { 0x20, 0x10, 0x08, 0x04, 0x02 },
		'*' => new byte[] { 0x14, 0x08, 0x3E, 0x08, 0x14 },
		_ => new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00 }
	};
}
