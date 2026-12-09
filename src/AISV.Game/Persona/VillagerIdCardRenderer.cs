using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.Game.Persona;

/// <summary>居民身份证导出结果（含本地 PNG 路径、AISV1 分享码与独立预览纹理）。</summary>
public sealed record IdCardExportResult(
	bool Ok,
	string FilePath,
	string ShareCode,
	Texture2D? PreviewTexture,
	string Error);

/// <summary>
/// 640x380 暖炉木屋复古像素风「居民身份证 / VILLAGER ID」渲染与导出器：
/// 复用池化 RenderTarget2D（在 finally 中无条件恢复 RenderTargets 与 Viewport），
/// 若出现黑帧或字体/渲染异常则回退至 CPU Color[] 合成，并保留最多 6 张独立预览纹理副本。
/// </summary>
public sealed class VillagerIdCardRenderer : IDisposable
{
	public const int CardWidth = 640;
	public const int CardHeight = 380;
	public const int MaxCachedPreviews = 6;

	private const int BlackSumThreshold = 18;
	private const double BlankRatioThreshold = 0.92;

	// Warm Hearth 调色板常量（与 AISV.UI.Theme.Hearth 保持一致）
	private static readonly Color Bark = new(82, 42, 20);
	private static readonly Color Timber = new(142, 84, 40);
	private static readonly Color Parchment = new(250, 226, 176);
	private static readonly Color ParchmentDeep = new(240, 204, 146);
	private static readonly Color Slip = new(255, 241, 206);
	private static readonly Color SlipEdge = new(150, 92, 48);
	private static readonly Color Seam = new(214, 168, 110);
	private static readonly Color Quill = new(86, 34, 14);
	private static readonly Color QuillSoft = new(124, 74, 40);
	private static readonly Color Amber = new(214, 142, 20);
	private static readonly Color Honey = new(255, 226, 150);
	private static readonly Color HeaderRibbon = new(196, 84, 52);
	private static readonly Color RibbonHighlight = new(226, 118, 84);

	private readonly ILog _log;
	private readonly VanillaFarmerArtBuilder? _artBuilder;
	private readonly Color[] _rtReadBuffer = new Color[CardWidth * CardHeight];
	private readonly List<Texture2D> _previewCache = new();

	private RenderTarget2D? _pooledTarget;
	private GraphicsDevice? _targetDevice;
	private SpriteBatch? _ownedBatch;
	private GraphicsDevice? _batchDevice;
	private Texture2D? _pixel;
	private GraphicsDevice? _pixelDevice;
	private bool _disposed;

	private sealed record CardProfile(
		string NpcId,
		string DisplayName,
		string Occupation,
		string OccupationAscii,
		string HomeRegion,
		IReadOnlyList<string> Traits,
		string Catchphrase,
		string Excerpt,
		string StatusTag,
		string StatusTagAscii,
		string ShareCode);

	public VillagerIdCardRenderer(ILog? log = null, VanillaFarmerArtBuilder? artBuilder = null)
	{
		_log = log ?? NullLog.Instance;
		_artBuilder = artBuilder;
	}

	/// <summary>
	/// 解析身份证导出目录：优先读取环境变量 AISV_IDCARD_OUT_DIR，否则使用 {modDir}/exports/id-cards。
	/// </summary>
	public static string ResolveOutputDir(string modDir)
	{
		string? env = Environment.GetEnvironmentVariable("AISV_IDCARD_OUT_DIR");
		if (!string.IsNullOrWhiteSpace(env))
		{
			return Path.GetFullPath(env.Trim());
		}
		string root = string.IsNullOrWhiteSpace(modDir) ? "." : Path.GetFullPath(modDir);
		return Path.Combine(root, "exports", "id-cards");
	}

	/// <summary>
	/// 为游戏内村民或工坊草稿渲染并导出 640x380 复古像素居民身份证 PNG，并返回独立预览纹理与 AISV1 分享码。
	/// </summary>
	public IdCardExportResult ExportIdCard(
		GraphicsDevice gd,
		SpriteBatch? batch,
		string modDir,
		NPC? npc,
		CustomNpcDraft? studioDraft,
		CharacterCard? overrideCard = null)
	{
		if (_disposed)
		{
			return new IdCardExportResult(false, "", "", null, "Renderer is disposed.");
		}
		if (gd == null || gd.IsDisposed)
		{
			return new IdCardExportResult(false, "", "", null, "GraphicsDevice is unavailable.");
		}
		if (npc == null && studioDraft == null && (overrideCard == null || overrideCard.IsEmpty))
		{
			return new IdCardExportResult(false, "", "", null, "No villager or custom draft provided.");
		}

		Texture2D? ownedPortrait = null;
		try
		{
			CardProfile profile = BuildProfile(npc, studioDraft, overrideCard);
			(Texture2D portraitTex, Rectangle portraitSrc, bool ownsPortrait) = ResolvePortrait(gd, npc, studioDraft);
			if (ownsPortrait)
			{
				ownedPortrait = portraitTex;
			}

			Color[] pixels = new Color[CardWidth * CardHeight];
			bool rendered = TryRenderCardRt(gd, batch, profile, portraitTex, portraitSrc, pixels);
			if (!rendered)
			{
				RenderFallbackCardCpu(pixels, profile, portraitTex, portraitSrc);
			}

			Texture2D preview = new(gd, CardWidth, CardHeight);
			try
			{
				preview.SetData(pixels);
			}
			catch
			{
				if (!preview.IsDisposed)
				{
					preview.Dispose();
				}
				throw;
			}
			TrackPreview(preview);

			byte[] pngBytes;
			using (MemoryStream ms = new(32768))
			{
				preview.SaveAsPng(ms, CardWidth, CardHeight);
				pngBytes = ms.ToArray();
			}

			string outDir = ResolveOutputDir(modDir);
			Directory.CreateDirectory(outDir);
			string safeName = SanitizeFileStem(profile.NpcId);
			string filePath = Path.Combine(outDir, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
			WriteBytesAtomic(filePath, pngBytes);

			return new IdCardExportResult(true, filePath, profile.ShareCode, preview, "");
		}
		catch (Exception ex)
		{
			_log.Warn($"导出居民身份证失败：{ex.Message}");
			return new IdCardExportResult(false, "", "", null, ex.Message);
		}
		finally
		{
			if (ownedPortrait != null && !ownedPortrait.IsDisposed)
			{
				ownedPortrait.Dispose();
			}
		}
	}

	public void Dispose()
	{
		_disposed = true;
		foreach (Texture2D tex in _previewCache)
		{
			if (!tex.IsDisposed)
			{
				tex.Dispose();
			}
		}
		_previewCache.Clear();

		if (_pooledTarget != null && !_pooledTarget.IsDisposed)
		{
			_pooledTarget.Dispose();
		}
		_pooledTarget = null;
		_targetDevice = null;

		if (_ownedBatch != null && !_ownedBatch.IsDisposed)
		{
			_ownedBatch.Dispose();
		}
		_ownedBatch = null;
		_batchDevice = null;

		if (_pixel != null && !_pixel.IsDisposed)
		{
			_pixel.Dispose();
		}
		_pixel = null;
		_pixelDevice = null;
	}

	private static CardProfile BuildProfile(NPC? npc, CustomNpcDraft? studioDraft, CharacterCard? overrideCard)
	{
		CustomNpcDraft? draft = studioDraft != null ? CustomNpcStudioRules.NormalizeDraft(studioDraft) : null;
		string npcId = draft != null
			? draft.NpcId
			: (!string.IsNullOrWhiteSpace(npc?.Name) ? npc!.Name : "AISV_Villager");

		CharacterCard card;
		if (overrideCard != null && !overrideCard.IsEmpty)
		{
			card = new CharacterCard
			{
				DisplayName = overrideCard.DisplayName,
				Personality = overrideCard.Personality,
				Appearance = overrideCard.Appearance,
				Lore = overrideCard.Lore,
				SocialTags = overrideCard.SocialTags,
				Speech = overrideCard.Speech,
				Examples = overrideCard.Examples != null ? new List<string>(overrideCard.Examples) : new List<string>()
			}.Normalized();
		}
		else if (draft != null)
		{
			card = CustomNpcStudioRules.BuildCharacterCard(draft);
		}
		else
		{
			card = SynthesizeVillagerCard(npc!, npcId);
		}

		string displayName = FirstNonEmpty(
			overrideCard?.DisplayName,
			draft?.DisplayName,
			SafeGetNpcDisplayName(npc),
			card.DisplayName,
			npcId);
		if (string.IsNullOrWhiteSpace(card.DisplayName))
		{
			card.DisplayName = displayName;
		}

		string shareCode = draft != null && CharacterCardShare.TryEncodeStudio(card, draft, out string studioCode, out _)
			? studioCode
			: CharacterCardShare.Encode(card);

		List<string> traits = new();
		if (draft != null && draft.Traits.Count > 0)
		{
			traits.AddRange(draft.Traits.Take(3));
		}
		else if (!string.IsNullOrWhiteSpace(card.SocialTags))
		{
			foreach (string part in card.SocialTags.Split(new[] { '、', ',', '，', '/', '|' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string clean = part.Trim();
				if (clean.Length > 0 && !traits.Contains(clean, StringComparer.OrdinalIgnoreCase))
				{
					traits.Add(clean);
					if (traits.Count >= 3)
					{
						break;
					}
				}
			}
		}

		string occupation = FirstNonEmpty(
			draft?.Occupation,
			traits.Count > 0 ? traits[0] : null,
			npc != null ? AgeLabel(npc.Age) : "山谷居民");
		string occupationAscii = npc != null ? AgeLabelAscii(npc.Age) : "Town Resident";

		string homeRegion = FirstNonEmpty(
			draft?.HomeRegion,
			ResolveNpcHomeRegion(npc),
			"Pelican Town");

		string catchphrase = FirstNonEmpty(
			draft?.Catchphrase,
			card.Examples.FirstOrDefault(),
			card.Speech);

		string excerpt = FirstNonEmpty(
			draft?.Personality,
			card.Personality,
			card.Lore,
			"生活在星露谷的居民。");

		string statusTag = draft != null
			? (draft.CanRomance ? "可恋爱" : draft.Appearance.Age)
			: (SafeIsDatable(npc) ? "可恋爱" : "镇民档案");
		string statusTagAscii = draft != null
			? (draft.CanRomance ? "Datable" : draft.Appearance.Age)
			: (SafeIsDatable(npc) ? "Datable" : "Resident");

		return new CardProfile(npcId, displayName, occupation, occupationAscii, homeRegion, traits, catchphrase, excerpt, statusTag, statusTagAscii, shareCode);
	}

	private static CharacterCard SynthesizeVillagerCard(NPC npc, string npcId)
	{
		CharacterData? data = null;
		try
		{
			if (Game1.characterData != null)
			{
				Game1.characterData.TryGetValue(npcId, out data);
			}
		}
		catch
		{
			data = null;
		}

		Dictionary<string, string>? customFields = data?.CustomFields != null
			? new Dictionary<string, string>(data.CustomFields)
			: null;
		NpcPersona resolved = PersonaResolver.Resolve(new PersonaInput
		{
			Name = npcId,
			DisplayName = SafeGetNpcDisplayName(npc),
			Traits = new NpcTraits(npc.Age, npc.Manners, npc.SocialAnxiety, npc.Optimism),
			CustomFields = customFields
		}, SafeGameYear());

		string home = data?.HomeRegion ?? "Pelican Town";
		return new CharacterCard
		{
			DisplayName = SafeGetNpcDisplayName(npc),
			Personality = resolved.Personality,
			Lore = $"常在 {home} 一带活动。",
			SocialTags = AgeLabel(npc.Age)
		}.Normalized();
	}

	private (Texture2D Portrait, Rectangle SourceRect, bool OwnsTexture) ResolvePortrait(
		GraphicsDevice gd,
		NPC? npc,
		CustomNpcDraft? studioDraft)
	{
		try
		{
			Texture2D? npcPortrait = npc?.Portrait;
			if (npcPortrait != null && !npcPortrait.IsDisposed && npcPortrait.Width >= 64 && npcPortrait.Height >= 64)
			{
				return (npcPortrait, new Rectangle(0, 0, 64, 64), false);
			}
		}
		catch
		{
			// 读取原版立绘异常时继续尝试工坊立绘。
		}

		if (studioDraft != null)
		{
			string? customPath = studioDraft.Appearance?.CustomPortraitPngPath;
			if (!string.IsNullOrWhiteSpace(customPath)
				&& CustomNpcArtBuilder.TryLoadCustomPng(gd, customPath, 64, 64, out Texture2D? customTex, out _)
				&& customTex != null)
			{
				return (customTex, new Rectangle(0, 0, 64, 64), true);
			}
			Texture2D generated = BuildStudioPortrait(gd, studioDraft.Appearance);
			return (generated, new Rectangle(0, 0, 64, 64), true);
		}

		Texture2D fallback = BuildStudioPortrait(gd, new CustomNpcAppearance());
		return (fallback, new Rectangle(0, 0, 64, 64), true);
	}

	private Texture2D BuildStudioPortrait(GraphicsDevice gd, CustomNpcAppearance? appearance)
	{
		if (_artBuilder != null)
		{
			return _artBuilder.BuildPortraitSheet(gd, appearance);
		}
		using VanillaFarmerArtBuilder temp = new(_log);
		return temp.BuildPortraitSheet(gd, appearance);
	}

	private bool TryRenderCardRt(
		GraphicsDevice gd,
		SpriteBatch? callerBatch,
		CardProfile profile,
		Texture2D portrait,
		Rectangle portraitSrc,
		Color[] outPixels)
	{
		SpriteFont? titleFont = Game1.dialogueFont ?? Game1.smallFont;
		SpriteFont? bodyFont = Game1.smallFont ?? Game1.dialogueFont;
		if (titleFont == null && bodyFont == null)
		{
			return false;
		}
		titleFont ??= bodyFont!;
		bodyFont ??= titleFont!;

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool batchActive = false;
		SpriteBatch sb = ResolveSafeBatch(gd, callerBatch);

		try
		{
			RenderTarget2D target = EnsureTarget(gd);
			Texture2D px = EnsurePixel(gd);

			gd.SetRenderTarget(target);
			gd.Viewport = new Viewport(0, 0, CardWidth, CardHeight);
			gd.Clear(Bark);

			sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, null, null);
			batchActive = true;

			// 1. 双层木框与羊皮纸内底
			FillRect(sb, px, new Rectangle(0, 0, CardWidth, CardHeight), Bark);
			FillRect(sb, px, new Rectangle(4, 4, CardWidth - 8, CardHeight - 8), Timber);
			FillRect(sb, px, new Rectangle(10, 10, CardWidth - 20, CardHeight - 20), Bark);
			FillRect(sb, px, new Rectangle(12, 12, CardWidth - 24, CardHeight - 24), Parchment);
			DrawCornerRivets(sb, px);

			// 2. 顶部红色丝带标题栏
			Rectangle ribbonRect = new(22, 22, 596, 42);
			FillRect(sb, px, ribbonRect, HeaderRibbon);
			FillRect(sb, px, new Rectangle(ribbonRect.X, ribbonRect.Y, ribbonRect.Width, 2), RibbonHighlight);
			DrawBorder(sb, px, ribbonRect, Bark, 2);

			string headerTitle = PrepareLabelText(bodyFont, "居民身份证 / VILLAGER ID", "VILLAGER ID");
			Vector2 headerSize = SafeMeasure(bodyFont, headerTitle);
			float headerY = ribbonRect.Y + (ribbonRect.Height - headerSize.Y) * 0.5f;
			DrawTextShadowed(sb, bodyFont, headerTitle, new Vector2(36, headerY), Slip, Bark);

			string idBadge = Ellipsize(bodyFont, PrepareFontText(bodyFont, "ID: " + profile.NpcId), 230f);
			Vector2 badgeSize = SafeMeasure(bodyFont, idBadge);
			sb.DrawString(bodyFont, idBadge, new Vector2(ribbonRect.Right - 14 - badgeSize.X, ribbonRect.Y + (ribbonRect.Height - badgeSize.Y) * 0.5f), Honey);

			// 3. 左侧立绘相框 (128x128 + 金色镶边)
			Rectangle portraitWell = new(26, 76, 148, 226);
			FillRect(sb, px, portraitWell, ParchmentDeep);
			DrawBorder(sb, px, portraitWell, SlipEdge, 2);

			Rectangle goldFrame = new(33, 83, 134, 134);
			FillRect(sb, px, goldFrame, Amber);
			DrawBorder(sb, px, goldFrame, Bark, 1);
			Rectangle portraitDst = new(36, 86, 128, 128);
			FillRect(sb, px, portraitDst, Slip);
			sb.Draw(portrait, portraitDst, portraitSrc, Color.White);
			DrawBorder(sb, px, portraitDst, Bark, 1);

			// 立绘下方身份小印章
			Rectangle statusBox = new(36, 228, 128, 30);
			FillRect(sb, px, statusBox, Honey);
			DrawBorder(sb, px, statusBox, Amber, 2);
			string statusText = Ellipsize(bodyFont, PrepareLabelText(bodyFont, profile.StatusTag, profile.StatusTagAscii), 116f);
			Vector2 statusSize = SafeMeasure(bodyFont, statusText);
			sb.DrawString(bodyFont, statusText, new Vector2(statusBox.X + (statusBox.Width - statusSize.X) * 0.5f, statusBox.Y + (statusBox.Height - statusSize.Y) * 0.5f), Quill);

			string regionPrepared = PrepareFontText(bodyFont, profile.HomeRegion);
			if (!HasLetterOrDigit(regionPrepared))
			{
				regionPrepared = PrepareFontText(bodyFont, "Pelican Town");
			}
			string regionSmall = Ellipsize(bodyFont, regionPrepared, 132f);
			Vector2 regionSize = SafeMeasure(bodyFont, regionSmall);
			sb.DrawString(bodyFont, regionSmall, new Vector2(portraitWell.X + (portraitWell.Width - regionSize.X) * 0.5f, 268f), QuillSoft);

			// 4. 右侧信息卡区
			Rectangle infoWell = new(186, 76, 428, 226);
			FillRect(sb, px, infoWell, Slip);
			DrawBorder(sb, px, infoWell, SlipEdge, 2);

			string namePrepared = PrepareFontText(titleFont, profile.DisplayName);
			if (!HasLetterOrDigit(namePrepared))
			{
				namePrepared = PrepareFontText(titleFont, profile.NpcId);
			}
			string nameText = Ellipsize(titleFont, namePrepared, 396f);
			Vector2 nameSize = SafeMeasure(titleFont, nameText);
			sb.DrawString(titleFont, nameText, new Vector2(202f, 82f), Quill);

			float subY = Math.Max(120f, 82f + Math.Min(nameSize.Y, 36f) + 2f);
			string occPrepared = PrepareLabelText(bodyFont, profile.Occupation, profile.OccupationAscii);
			string subLine = Ellipsize(bodyFont, $"{occPrepared}  |  {regionPrepared}", 396f);
			sb.DrawString(bodyFont, subLine, new Vector2(202f, subY), QuillSoft);

			float seamY = subY + Math.Min(SafeMeasure(bodyFont, "A").Y, 26f) + 4f;
			FillRect(sb, px, new Rectangle(202, (int)seamY, 396, 2), Seam);

			// 特性胶囊（最多 3 枚）
			float pillX = 202f;
			float pillY = seamY + 6f;
			const float pillH = 26f;
			bool drewAnyPill = false;
			foreach (string rawTrait in profile.Traits.Take(3))
			{
				string preparedTrait = PrepareFontText(bodyFont, rawTrait);
				if (!HasLetterOrDigit(preparedTrait))
				{
					continue;
				}
				string trait = Ellipsize(bodyFont, preparedTrait, 140f);
				if (trait.Length == 0)
				{
					continue;
				}
				Vector2 ts = SafeMeasure(bodyFont, trait);
				float pw = Math.Min(156f, ts.X + 18f);
				if (pillX + pw > infoWell.Right - 14)
				{
					break;
				}
				Rectangle pillRect = new((int)pillX, (int)pillY, (int)pw, (int)pillH);
				FillRect(sb, px, pillRect, Honey);
				DrawBorder(sb, px, pillRect, Amber, 2);
				sb.DrawString(bodyFont, trait, new Vector2(pillRect.X + 9f, pillRect.Y + (pillRect.Height - ts.Y) * 0.5f), Quill);
				pillX += pw + 8f;
				drewAnyPill = true;
			}

			// 口头禅 / 人设摘要（收缩中文字体过高的 MeasureString 行距，确保简介区稳定显示 2～4 行）
			float bioY = drewAnyPill ? pillY + pillH + 6f : seamY + 6f;
			float bioMaxH = infoWell.Bottom - 8f - bioY;
			float rawLineH = Math.Max(18f, SafeMeasure(bodyFont, "Ay").Y);
			float lineH = MathF.Round(Math.Clamp(rawLineH * 0.78f, 22f, 26f));
			int maxLines = Math.Max(1, (int)(bioMaxH / lineH));

			string catchClean = PrepareFontText(bodyFont, profile.Catchphrase).Trim();
			string excerptClean = PrepareFontText(bodyFont, profile.Excerpt).Trim();
			if (!HasLetterOrDigit(excerptClean))
			{
				excerptClean = PrepareFontText(bodyFont, $"{regionPrepared} resident.").Trim();
			}
			string bioPrepared;
			if (HasLetterOrDigit(catchClean))
			{
				bool hasCornerQuotes = bodyFont.Characters.Contains('「') && bodyFont.Characters.Contains('」');
				bool hasCurlyQuotes = bodyFont.Characters.Contains('“') && bodyFont.Characters.Contains('”');
				string quotedCatch = hasCornerQuotes
					? $"「{catchClean}」"
					: (hasCurlyQuotes ? $"“{catchClean}”" : $"\"{catchClean}\"");
				bioPrepared = string.IsNullOrEmpty(excerptClean)
					? quotedCatch
					: $"{quotedCatch} {excerptClean}";
			}
			else
			{
				bioPrepared = excerptClean;
			}
			List<string> lines = WrapLines(bodyFont, bioPrepared, 396f, maxLines);
			for (int i = 0; i < lines.Count; i++)
			{
				sb.DrawString(bodyFont, lines[i], new Vector2(202f, bioY + i * lineH), Quill);
			}

			// 5. 底部 AISV1 分享码条（纯离线分享码文本，无外部链接）
			Rectangle codeBar = new(26, 314, 588, 42);
			FillRect(sb, px, codeBar, ParchmentDeep);
			DrawBorder(sb, px, codeBar, Bark, 2);

			string compactCode = CompactShareCodeForBar(bodyFont, profile.ShareCode, 562f);
			Vector2 codeSize = SafeMeasure(bodyFont, compactCode);
			sb.DrawString(bodyFont, compactCode, new Vector2(codeBar.X + 14f, codeBar.Y + (codeBar.Height - codeSize.Y) * 0.5f), Quill);

			sb.End();
			batchActive = false;

			gd.SetRenderTargets(prevTargets);
			gd.Viewport = prevViewport;

			target.GetData(_rtReadBuffer);
			if (IsBlankOrBlack(_rtReadBuffer))
			{
				_log.Debug($"身份证 RenderTarget 抓取 {profile.NpcId} 为空帧，自动切换 CPU 合成兜底。");
				return false;
			}
			Array.Copy(_rtReadBuffer, outPixels, outPixels.Length);
			return true;
		}
		catch (Exception ex)
		{
			_log.Debug($"身份证 RenderTarget 渲染异常（{profile.NpcId}），改用 CPU 兜底：{ex.Message}");
			return false;
		}
		finally
		{
			if (batchActive)
			{
				try { sb.End(); } catch { }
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
					// 设备丢失或重置时忽略 RenderTarget/Viewport 恢复异常。
				}
			}
		}
	}

	/// <summary>检测缓冲是否超过 92% 为空或近黑像素（r+g+b &lt; 18）。</summary>
	public static bool IsBlankOrBlack(Color[]? pixels)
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
		return (double)dark / pixels.Length > BlankRatioThreshold;
	}

	private static void RenderFallbackCardCpu(Color[] buf, CardProfile profile, Texture2D portrait, Rectangle portraitSrc)
	{
		CpuFillRect(buf, 0, 0, CardWidth, CardHeight, Bark);
		CpuFillRect(buf, 4, 4, CardWidth - 8, CardHeight - 8, Timber);
		CpuFillRect(buf, 10, 10, CardWidth - 20, CardHeight - 20, Bark);
		CpuFillRect(buf, 12, 12, CardWidth - 24, CardHeight - 24, Parchment);

		// 四角铆钉
		CpuFillRect(buf, 16, 16, 4, 4, Amber);
		CpuFillRect(buf, CardWidth - 20, 16, 4, 4, Amber);
		CpuFillRect(buf, 16, CardHeight - 20, 4, 4, Amber);
		CpuFillRect(buf, CardWidth - 20, CardHeight - 20, 4, 4, Amber);

		// 顶部丝带
		CpuFillRect(buf, 22, 22, 596, 42, HeaderRibbon);
		CpuFillRect(buf, 22, 22, 596, 2, RibbonHighlight);
		CpuDrawBorder(buf, 22, 22, 596, 42, Bark, 2);
		CpuDrawAsciiText(buf, 36, 36, "VILLAGER ID", 2, Slip);
		CpuDrawAsciiText(buf, 420, 38, "ID: " + profile.NpcId, 2, Honey);

		// 左侧立绘框
		CpuFillRect(buf, 26, 76, 148, 226, ParchmentDeep);
		CpuDrawBorder(buf, 26, 76, 148, 226, SlipEdge, 2);
		CpuFillRect(buf, 33, 83, 134, 134, Amber);
		CpuDrawBorder(buf, 33, 83, 134, 134, Bark, 1);
		CpuFillRect(buf, 36, 86, 128, 128, Slip);
		BlitPortraitCpu(buf, portrait, portraitSrc, 36, 86, 128);
		CpuDrawBorder(buf, 36, 86, 128, 128, Bark, 1);

		CpuFillRect(buf, 36, 228, 128, 30, Honey);
		CpuDrawBorder(buf, 36, 228, 128, 30, Amber, 2);
		CpuDrawAsciiText(buf, 46, 238, profile.StatusTagAscii, 2, Quill);

		// 右侧信息框
		CpuFillRect(buf, 186, 76, 428, 226, Slip);
		CpuDrawBorder(buf, 186, 76, 428, 226, SlipEdge, 2);
		CpuDrawAsciiText(buf, 202, 92, profile.NpcId, 2, Quill);
		CpuFillRect(buf, 202, 132, 396, 2, Seam);

		int pillX = 202;
		for (int i = 0; i < Math.Min(3, profile.Traits.Count); i++)
		{
			CpuFillRect(buf, pillX, 148, 110, 24, Honey);
			CpuDrawBorder(buf, pillX, 148, 110, 24, Amber, 2);
			pillX += 118;
		}

		// 底部 AISV1 分享码条（保留 Base64Url 精确大小写）
		CpuFillRect(buf, 26, 314, 588, 42, ParchmentDeep);
		CpuDrawBorder(buf, 26, 314, 588, 42, Bark, 2);
		string codePreview = profile.ShareCode.Length > 44
			? profile.ShareCode[..30] + "..." + profile.ShareCode[^8..]
			: profile.ShareCode;
		CpuDrawAsciiText(buf, 40, 327, codePreview, 2, Quill);
	}

	private static void BlitPortraitCpu(Color[] dest, Texture2D portrait, Rectangle srcRect, int dx0, int dy0, int destSize)
	{
		try
		{
			if (portrait.IsDisposed || srcRect.Width <= 0 || srcRect.Height <= 0)
			{
				return;
			}
			Color[] src = new Color[srcRect.Width * srcRect.Height];
			portrait.GetData(0, srcRect, src, 0, src.Length);
			for (int dy = 0; dy < destSize; dy++)
			{
				int sy = dy * srcRect.Height / destSize;
				int py = dy0 + dy;
				if (py < 0 || py >= CardHeight)
				{
					continue;
				}
				for (int dx = 0; dx < destSize; dx++)
				{
					int sx = dx * srcRect.Width / destSize;
					int px = dx0 + dx;
					if (px < 0 || px >= CardWidth)
					{
						continue;
					}
					Color sc = src[sy * srcRect.Width + sx];
					if (sc.A == 0)
					{
						continue;
					}
					float a = sc.A / 255f;
					int idx = py * CardWidth + px;
					dest[idx] = Color.Lerp(dest[idx], new Color(sc.R, sc.G, sc.B, (byte)255), a);
				}
			}
		}
		catch
		{
			// 忽略立绘像素读取失败，保留羊皮纸框。
		}
	}

	private SpriteBatch ResolveSafeBatch(GraphicsDevice gd, SpriteBatch? callerBatch)
	{
		if (callerBatch != null && !callerBatch.IsDisposed && !ReferenceEquals(callerBatch, Game1.spriteBatch))
		{
			return callerBatch;
		}
		if (_ownedBatch == null || _ownedBatch.IsDisposed || _batchDevice != gd)
		{
			if (_ownedBatch != null && !_ownedBatch.IsDisposed)
			{
				_ownedBatch.Dispose();
			}
			_ownedBatch = new SpriteBatch(gd);
			_batchDevice = gd;
		}
		return _ownedBatch;
	}

	private RenderTarget2D EnsureTarget(GraphicsDevice gd)
	{
		if (_pooledTarget == null || _pooledTarget.IsDisposed || _targetDevice != gd)
		{
			if (_pooledTarget != null && !_pooledTarget.IsDisposed)
			{
				_pooledTarget.Dispose();
			}
			_pooledTarget = new RenderTarget2D(gd, CardWidth, CardHeight, false, SurfaceFormat.Color, DepthFormat.None);
			_targetDevice = gd;
		}
		return _pooledTarget;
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

	private void TrackPreview(Texture2D preview)
	{
		_previewCache.Add(preview);
		while (_previewCache.Count > MaxCachedPreviews)
		{
			Texture2D oldest = _previewCache[0];
			_previewCache.RemoveAt(0);
			if (!oldest.IsDisposed)
			{
				oldest.Dispose();
			}
		}
	}

	private static void DrawCornerRivets(SpriteBatch sb, Texture2D px)
	{
		FillRect(sb, px, new Rectangle(16, 16, 4, 4), Amber);
		FillRect(sb, px, new Rectangle(CardWidth - 20, 16, 4, 4), Amber);
		FillRect(sb, px, new Rectangle(16, CardHeight - 20, 4, 4), Amber);
		FillRect(sb, px, new Rectangle(CardWidth - 20, CardHeight - 20, 4, 4), Amber);
	}

	private static void FillRect(SpriteBatch sb, Texture2D px, Rectangle r, Color c) => sb.Draw(px, r, c);

	private static void DrawBorder(SpriteBatch sb, Texture2D px, Rectangle r, Color c, int thickness)
	{
		sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, thickness), c);
		sb.Draw(px, new Rectangle(r.X, r.Bottom - thickness, r.Width, thickness), c);
		sb.Draw(px, new Rectangle(r.X, r.Y, thickness, r.Height), c);
		sb.Draw(px, new Rectangle(r.Right - thickness, r.Y, thickness, r.Height), c);
	}

	private static void DrawTextShadowed(SpriteBatch sb, SpriteFont font, string text, Vector2 pos, Color fg, Color shadow)
	{
		sb.DrawString(font, text, pos + new Vector2(1f, 1f), shadow);
		sb.DrawString(font, text, pos, fg);
	}

	private static string PrepareLabelText(SpriteFont font, string? raw, string asciiFallback)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return PrepareFontText(font, asciiFallback);
		}
		string cleaned = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
		string fixedText = font.Characters.Count > 0
			? Glyphs.Fix(cleaned, c => font.Characters.Contains(c)).Trim()
			: Glyphs.Fix(cleaned).Trim();
		if (font.Characters.Count > 0)
		{
			foreach (char c in fixedText)
			{
				if (!char.IsWhiteSpace(c) && !font.Characters.Contains(c))
				{
					return PrepareFontText(font, asciiFallback);
				}
			}
		}
		return fixedText;
	}

	private static bool HasLetterOrDigit(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		foreach (char c in text)
		{
			if (char.IsLetterOrDigit(c))
			{
				return true;
			}
		}
		return false;
	}

	private static string PrepareFontText(SpriteFont font, string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
		string fixedText = font.Characters.Count > 0
			? Glyphs.Fix(cleaned, c => font.Characters.Contains(c)).Trim()
			: Glyphs.Fix(cleaned).Trim();
		if (font.DefaultCharacter != null || font.Characters.Count == 0)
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
		return sb.ToString().Trim();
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
			return new Vector2(text.Length * 10f, 20f);
		}
	}

	private static string Ellipsize(SpriteFont font, string text, float maxWidth)
	{
		if (string.IsNullOrEmpty(text) || SafeMeasure(font, text).X <= maxWidth)
		{
			return text;
		}
		const string ellipsis = "...";
		float room = Math.Max(8f, maxWidth - SafeMeasure(font, ellipsis).X);
		int len = text.Length;
		while (len > 1 && SafeMeasure(font, text.Substring(0, len)).X > room)
		{
			len--;
		}
		return text.Substring(0, len).TrimEnd() + ellipsis;
	}

	private static List<string> WrapLines(SpriteFont font, string text, float maxWidth, int maxLines)
	{
		List<string> result = new();
		if (string.IsNullOrWhiteSpace(text) || maxLines <= 0)
		{
			return result;
		}
		int idx = 0;
		string remaining = text.Trim();
		while (idx < remaining.Length && result.Count < maxLines)
		{
			if (result.Count == maxLines - 1)
			{
				result.Add(Ellipsize(font, remaining.Substring(idx).TrimStart(), maxWidth));
				break;
			}
			int end = idx;
			int lastSpace = -1;
			while (end < remaining.Length)
			{
				char ch = remaining[end];
				if (ch == ' ')
				{
					lastSpace = end;
				}
				string candidate = remaining.Substring(idx, end - idx + 1);
				if (SafeMeasure(font, candidate).X > maxWidth)
				{
					break;
				}
				end++;
			}
			if (end >= remaining.Length)
			{
				result.Add(remaining.Substring(idx).Trim());
				break;
			}
			// 中日文连续排布允许在字间直接断行，避免前部单个空格导致整行被过早折断
			bool cjkBreak = end > idx && (IsCjkBreakable(remaining[end - 1]) || IsCjkBreakable(remaining[end]));
			int breakAt = !cjkBreak && lastSpace > idx ? lastSpace : Math.Max(idx + 1, end);
			result.Add(remaining.Substring(idx, breakAt - idx).Trim());
			idx = breakAt;
			while (idx < remaining.Length && remaining[idx] == ' ')
			{
				idx++;
			}
		}
		return result;
	}

	private static bool IsCjkBreakable(char c) =>
		(c >= 0x4E00 && c <= 0x9FFF)
		|| (c >= 0x3400 && c <= 0x4DBF)
		|| (c >= 0x3040 && c <= 0x30FF)
		|| (c >= 0x3000 && c <= 0x303F)
		|| (c >= 0xFF00 && c <= 0xFFEF);

	private static string CompactShareCodeForBar(SpriteFont font, string shareCode, float maxWidth)
	{
		string prefixLabel = PrepareLabelText(font, "分享码:", "Code:") + " ";
		string full = prefixLabel + shareCode;
		if (SafeMeasure(font, full).X <= maxWidth)
		{
			return full;
		}
		int dot = shareCode.LastIndexOf('.');
		string tail = dot > 0
			? shareCode.Substring(dot).TrimStart('.')
			: (shareCode.Length > 6 ? shareCode[^6..] : shareCode);
		int keepHead = Math.Min(36, Math.Max(12, shareCode.Length - tail.Length));
		while (keepHead > 10)
		{
			string head = shareCode.Substring(0, keepHead).TrimEnd('.');
			string candidate = prefixLabel + head + "..." + tail;
			if (SafeMeasure(font, candidate).X <= maxWidth)
			{
				return candidate;
			}
			keepHead -= 2;
		}
		return Ellipsize(font, full, maxWidth);
	}

	private static string FirstNonEmpty(params string?[] candidates)
	{
		foreach (string? c in candidates)
		{
			if (!string.IsNullOrWhiteSpace(c))
			{
				return c.Trim();
			}
		}
		return "";
	}

	private static string SafeGetNpcDisplayName(NPC? npc)
	{
		if (npc == null)
		{
			return "";
		}
		try
		{
			return !string.IsNullOrWhiteSpace(npc.displayName) ? npc.displayName : (npc.Name ?? "");
		}
		catch
		{
			return npc.Name ?? "";
		}
	}

	private static string ResolveNpcHomeRegion(NPC? npc)
	{
		if (npc == null)
		{
			return "";
		}
		try
		{
			if (Game1.characterData != null && Game1.characterData.TryGetValue(npc.Name, out CharacterData? d) && !string.IsNullOrWhiteSpace(d.HomeRegion))
			{
				return d.HomeRegion;
			}
			return npc.currentLocation?.Name ?? "";
		}
		catch
		{
			return "";
		}
	}

	private static bool SafeIsDatable(NPC? npc)
	{
		if (npc == null)
		{
			return false;
		}
		try
		{
			return npc.datable.Value;
		}
		catch
		{
			return false;
		}
	}

	private static int SafeGameYear()
	{
		try
		{
			return Math.Max(1, Game1.year);
		}
		catch
		{
			return 1;
		}
	}

	private static string AgeLabel(int age) => age switch
	{
		1 => "青年居民",
		2 => "小居民",
		_ => "成年居民"
	};

	private static string AgeLabelAscii(int age) => age switch
	{
		1 => "Young Adult",
		2 => "Child",
		_ => "Adult"
	};

	private static string SanitizeFileStem(string raw)
	{
		string trimmed = string.IsNullOrWhiteSpace(raw) ? "villager" : raw.Trim();
		char[] invalid = Path.GetInvalidFileNameChars();
		StringBuilder sb = new(trimmed.Length);
		foreach (char c in trimmed)
		{
			if (Array.IndexOf(invalid, c) >= 0 || char.IsWhiteSpace(c))
			{
				sb.Append('_');
			}
			else
			{
				sb.Append(c);
			}
		}
		string stem = sb.ToString().Trim('_');
		if (stem.Length == 0)
		{
			return "villager";
		}
		return stem.Length > 40 ? stem.Substring(0, 40) : stem;
	}

	private static void WriteBytesAtomic(string targetPath, byte[] bytes)
	{
		string? tmpPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
		try
		{
			File.WriteAllBytes(tmpPath, bytes);
			File.Move(tmpPath, targetPath, overwrite: true);
			tmpPath = null;
		}
		finally
		{
			if (tmpPath != null)
			{
				try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
			}
		}
	}

	private static void CpuFillRect(Color[] buf, int rx, int ry, int rw, int rh, Color c)
	{
		int x0 = Math.Max(0, rx);
		int y0 = Math.Max(0, ry);
		int x1 = Math.Min(CardWidth, rx + rw);
		int y1 = Math.Min(CardHeight, ry + rh);
		for (int y = y0; y < y1; y++)
		{
			int row = y * CardWidth;
			for (int x = x0; x < x1; x++)
			{
				buf[row + x] = c;
			}
		}
	}

	private static void CpuDrawBorder(Color[] buf, int rx, int ry, int rw, int rh, Color c, int thickness)
	{
		CpuFillRect(buf, rx, ry, rw, thickness, c);
		CpuFillRect(buf, rx, ry + rh - thickness, rw, thickness, c);
		CpuFillRect(buf, rx, ry, thickness, rh, c);
		CpuFillRect(buf, rx + rw - thickness, ry, thickness, rh, c);
	}

	private static void CpuDrawAsciiText(Color[] buf, int x, int y, string text, int scale, Color color)
	{
		int cursorX = x;
		foreach (char ch in text)
		{
			byte[]? glyph = GetMiniGlyph(ch);
			if (glyph != null)
			{
				for (int row = 0; row < glyph.Length; row++)
				{
					byte bits = glyph[row];
					for (int col = 0; col < 3; col++)
					{
						if ((bits & (1 << (2 - col))) != 0)
						{
							CpuFillRect(buf, cursorX + col * scale, y + row * scale, scale, scale, color);
						}
					}
				}
			}
			cursorX += 4 * scale;
			if (cursorX + 4 * scale >= CardWidth - 28)
			{
				break;
			}
		}
	}

	private static byte[]? GetMiniGlyph(char ch) => ch switch
	{
		'A' => new byte[] { 2, 5, 7, 5, 5, 0 },
		'B' => new byte[] { 6, 5, 6, 5, 6, 0 },
		'C' => new byte[] { 3, 4, 4, 4, 3, 0 },
		'D' => new byte[] { 6, 5, 5, 5, 6, 0 },
		'E' => new byte[] { 7, 4, 6, 4, 7, 0 },
		'F' => new byte[] { 7, 4, 6, 4, 4, 0 },
		'G' => new byte[] { 3, 4, 5, 5, 3, 0 },
		'H' => new byte[] { 5, 5, 7, 5, 5, 0 },
		'I' => new byte[] { 7, 2, 2, 2, 7, 0 },
		'J' => new byte[] { 1, 1, 1, 5, 2, 0 },
		'K' => new byte[] { 5, 5, 6, 5, 5, 0 },
		'L' => new byte[] { 4, 4, 4, 4, 7, 0 },
		'M' => new byte[] { 5, 7, 7, 5, 5, 0 },
		'N' => new byte[] { 5, 7, 7, 7, 5, 0 },
		'O' => new byte[] { 2, 5, 5, 5, 2, 0 },
		'P' => new byte[] { 6, 5, 6, 4, 4, 0 },
		'Q' => new byte[] { 2, 5, 5, 7, 3, 0 },
		'R' => new byte[] { 6, 5, 6, 5, 5, 0 },
		'S' => new byte[] { 3, 4, 2, 1, 6, 0 },
		'T' => new byte[] { 7, 2, 2, 2, 2, 0 },
		'U' => new byte[] { 5, 5, 5, 5, 7, 0 },
		'V' => new byte[] { 5, 5, 5, 5, 2, 0 },
		'W' => new byte[] { 5, 5, 7, 7, 5, 0 },
		'X' => new byte[] { 5, 5, 2, 5, 5, 0 },
		'Y' => new byte[] { 5, 5, 2, 2, 2, 0 },
		'Z' => new byte[] { 7, 1, 2, 4, 7, 0 },
		'a' => new byte[] { 0, 6, 3, 5, 3, 0 },
		'b' => new byte[] { 4, 4, 6, 5, 6, 0 },
		'c' => new byte[] { 0, 3, 4, 4, 3, 0 },
		'd' => new byte[] { 1, 1, 3, 5, 3, 0 },
		'e' => new byte[] { 0, 2, 5, 6, 3, 0 },
		'f' => new byte[] { 3, 4, 7, 4, 4, 0 },
		'g' => new byte[] { 0, 3, 5, 3, 1, 6 },
		'h' => new byte[] { 4, 4, 6, 5, 5, 0 },
		'i' => new byte[] { 2, 0, 2, 2, 2, 0 },
		'j' => new byte[] { 1, 0, 1, 1, 5, 2 },
		'k' => new byte[] { 4, 4, 5, 6, 5, 0 },
		'l' => new byte[] { 6, 2, 2, 2, 3, 0 },
		'm' => new byte[] { 0, 7, 7, 5, 5, 0 },
		'n' => new byte[] { 0, 6, 5, 5, 5, 0 },
		'o' => new byte[] { 0, 2, 5, 5, 2, 0 },
		'p' => new byte[] { 0, 6, 5, 6, 4, 4 },
		'q' => new byte[] { 0, 3, 5, 3, 1, 1 },
		'r' => new byte[] { 0, 3, 4, 4, 4, 0 },
		's' => new byte[] { 0, 3, 6, 3, 6, 0 },
		't' => new byte[] { 2, 7, 2, 2, 3, 0 },
		'u' => new byte[] { 0, 5, 5, 5, 3, 0 },
		'v' => new byte[] { 0, 5, 5, 5, 2, 0 },
		'w' => new byte[] { 0, 5, 5, 7, 5, 0 },
		'x' => new byte[] { 0, 5, 2, 2, 5, 0 },
		'y' => new byte[] { 0, 5, 5, 3, 1, 6 },
		'z' => new byte[] { 0, 7, 2, 4, 7, 0 },
		'0' => new byte[] { 7, 5, 5, 5, 7, 0 },
		'1' => new byte[] { 2, 6, 2, 2, 7, 0 },
		'2' => new byte[] { 7, 1, 7, 4, 7, 0 },
		'3' => new byte[] { 7, 1, 3, 1, 7, 0 },
		'4' => new byte[] { 5, 5, 7, 1, 1, 0 },
		'5' => new byte[] { 7, 4, 7, 1, 7, 0 },
		'6' => new byte[] { 7, 4, 7, 5, 7, 0 },
		'7' => new byte[] { 7, 1, 2, 2, 2, 0 },
		'8' => new byte[] { 7, 5, 7, 5, 7, 0 },
		'9' => new byte[] { 7, 5, 7, 1, 7, 0 },
		':' => new byte[] { 0, 2, 0, 2, 0, 0 },
		'.' => new byte[] { 0, 0, 0, 0, 2, 0 },
		'-' => new byte[] { 0, 0, 7, 0, 0, 0 },
		'_' => new byte[] { 0, 0, 0, 0, 7, 0 },
		'/' => new byte[] { 1, 1, 2, 4, 4, 0 },
		'+' => new byte[] { 0, 2, 7, 2, 0, 0 },
		'=' => new byte[] { 0, 7, 0, 7, 0, 0 },
		_ => null
	};
}
