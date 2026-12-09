using System;
using System.Collections.Generic;
using AISV.Core.Dialogue;
using AISV.Core.Romance;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Objects;
using xTile.Layers;

namespace AISV.Game.Outings;

/// <summary>
/// v0.8.0 拍立得即时显影飞入手机动效与农舍北墙回忆相片墙世界渲染器：
/// 1) 1.85s 弹出悬停 + 二次贝塞尔曲线（1.0f -> 0.18f 缩放）飞向手机 HUD 入口；
/// 2) 动态解析 FarmHouse.getWalls()[0] 北墙安全坐标（兼容 upgradeLevel 0/1/2/3），自动避让墙上家具与窗户；
/// 3) 稳态零堆分配绘制最多 4 张 42x50 像素迷你奶油相框、黄铜图钉、缩略图/场地明信片插画与悬停金边高亮，并提供世界坐标命中判定。
/// </summary>
public sealed class PolaroidWallRenderer
{
	public const float HoldSeconds = 1.85f;
	public const float PopInSeconds = 0.26f;
	public const float FlySeconds = 0.65f;
	public const int FlyCardWidth = 200;
	public const int FlyCardHeight = 236;
	public const int WallThumbWidth = 42;
	public const int WallThumbHeight = 50;
	public const int MaxWallSlots = PolaroidBook.MaxPinned;

	private static readonly Color PaperCream = new(250, 244, 230);
	private static readonly Color PaperBorder = new(206, 192, 166);
	private static readonly Color WellDark = new(40, 28, 22);
	private static readonly Color WellFrame = new(58, 50, 44);
	private static readonly Color SepiaDark = new(56, 40, 28);
	private static readonly Color SepiaMuted = new(114, 92, 72);
	private static readonly Color BrassGold = new(238, 194, 78);
	private static readonly Color BrassDark = new(134, 88, 24);
	private static readonly Color ProposalHeart = new(232, 74, 102);
	private static readonly Color HoverGold = new(255, 224, 112);

	private readonly record struct CachedNpcVisual(Texture2D? Portrait, Texture2D? Sprite, int SpriteW, int SpriteH, int Day);

	private readonly Dictionary<string, CachedNpcVisual> _npcCache = new(StringComparer.OrdinalIgnoreCase);
	private readonly Rectangle[] _slotRects = new Rectangle[MaxWallSlots];
	private readonly float[] _slotDepths = new float[MaxWallSlots];
	private int _slotCount;

	private FarmHouse? _cachedHouse;
	private int _cachedUpgrade = -1;
	private int _cachedFurnitureCount = -1;
	private int _cachedFurnitureSig;
	private float _furnitureCheckTimer;

	private PolaroidEntry? _flyEntry;
	private Texture2D? _flyPhotoTex;
	private Vector2 _flyPhoneTarget;
	private string _flyDateVenueLine = "";
	private string _flyCaptionLine = "";
	private Vector2 _flyDateVenueSize;
	private Vector2 _flyCaptionSize;
	private float _flyDateVenueScale = 0.56f;
	private float _flyCaptionScale = 0.72f;
	private bool _flyMeasured;
	private float _flyTimer;

	public bool IsFlyActive { get; private set; }

	public string? ActiveFlyEntryId => IsFlyActive ? _flyEntry?.Id : null;

	public int LastHoveredSlot { get; private set; } = -1;

	/// <summary>触发拍立得即时显影：悬停展示 1.85s 后沿二次贝塞尔曲线飞入手机 HUD 图标。</summary>
	public void TriggerFly(PolaroidEntry entry, Texture2D? photoTex, string? displayVenue, Vector2 phoneHudTarget)
	{
		ArgumentNullException.ThrowIfNull(entry);
		_flyEntry = entry;
		_flyPhotoTex = photoTex != null && !photoTex.IsDisposed ? photoTex : null;
		_flyPhoneTarget = phoneHudTarget;
		_flyTimer = 0f;
		IsFlyActive = true;

		string venueText = string.IsNullOrWhiteSpace(displayVenue)
			? FormalDateRules.VenueTitle(entry.Venue)
			: displayVenue.Trim();
		string seasonLabel = SeasonDisplay(entry.Season);
		string rawMeta = $"Y{Math.Max(1, entry.Year)} {seasonLabel} {Math.Clamp(entry.Day, 1, 28)} - {venueText}";
		_flyDateVenueLine = Glyphs.Fix(TextTools.CleanForGame(rawMeta));

		string rawCap = string.IsNullOrWhiteSpace(entry.Caption)
			? FormalDateRules.DefaultVenueCaption(entry.Venue)
			: entry.Caption;
		_flyCaptionLine = Glyphs.Fix(TextTools.CleanForGame(FormalDateRules.TrimCaption(rawCap, entry.Venue, entry.NpcDisplay)));
		_flyMeasured = false;
		MeasureFlyLinesIfReady();
	}

	public void CancelFly()
	{
		IsFlyActive = false;
		_flyEntry = null;
		_flyPhotoTex = null;
		_flyTimer = 0f;
		_flyMeasured = false;
	}

	public void InvalidateWallCache()
	{
		_cachedHouse = null;
		_cachedUpgrade = -1;
		_cachedFurnitureCount = -1;
		_cachedFurnitureSig = 0;
		_furnitureCheckTimer = 0f;
		_slotCount = 0;
		Array.Clear(_slotDepths, 0, MaxWallSlots);
		LastHoveredSlot = -1;
	}

	public void Clear()
	{
		CancelFly();
		InvalidateWallCache();
		_npcCache.Clear();
	}

	/// <summary>按帧推进拍立得悬停/贝塞尔飞行计时器及墙面家具缓存校验（零堆分配）。</summary>
	public void Update(float dtSeconds)
	{
		float dt = Math.Clamp(dtSeconds, 0f, 0.1f);
		if (dt <= 0f || Game1.paused)
		{
			return;
		}

		if (_furnitureCheckTimer > 0f)
		{
			_furnitureCheckTimer -= dt;
		}

		if (!IsFlyActive)
		{
			return;
		}

		_flyTimer += dt;
		if (_flyTimer >= HoldSeconds + FlySeconds)
		{
			CancelFly();
		}
	}

	/// <summary>在 HUD 渲染拍立得悬停卡与飞入手机贝塞尔曲线动画（稳态零堆分配）。</summary>
	public void DrawHud(SpriteBatch b)
	{
		if (b == null || !IsFlyActive || _flyEntry == null
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		MeasureFlyLinesIfReady();

		int uiW = Math.Max(320, Game1.uiViewport.Width);
		int uiH = Math.Max(240, Game1.uiViewport.Height);
		Vector2 holdPos = new(uiW * 0.5f, Math.Max(148f, uiH * 0.30f));
		Vector2 targetPos = _flyPhoneTarget.X > 1f || _flyPhoneTarget.Y > 1f
			? _flyPhoneTarget
			: new Vector2(68f, uiH - 72f);

		Vector2 center;
		float scale;
		float alpha;
		float rot;

		if (_flyTimer < HoldSeconds)
		{
			float popT = Math.Clamp(_flyTimer / PopInSeconds, 0f, 1f);
			float popScale = popT < 1f ? EaseOutBack(popT) : 1.0f;
			float bob = MathF.Sin(_flyTimer * 2.4f) * 2.2f;
			center = holdPos + new Vector2(0f, bob);
			scale = MathHelper.Lerp(0.55f, 1.0f, popScale);
			alpha = Math.Clamp(_flyTimer / 0.12f, 0f, 1f);
			rot = -0.025f;
		}
		else
		{
			float u = Math.Clamp((_flyTimer - HoldSeconds) / FlySeconds, 0f, 1f);
			float eased = SmoothStep(u);
			Vector2 control = new(
				(holdPos.X + targetPos.X) * 0.5f - Math.Max(72f, uiW * 0.08f),
				Math.Min(holdPos.Y, targetPos.Y) - 88f);
			float inv = 1f - eased;
			center = inv * inv * holdPos + 2f * inv * eased * control + eased * eased * targetPos;
			scale = MathHelper.Lerp(1.0f, 0.18f, eased);
			alpha = u < 0.65f ? 1f : Math.Clamp(1f - (u - 0.65f) / 0.35f, 0f, 1f);
			rot = MathHelper.Lerp(-0.025f, -0.18f, eased);
		}

		if (alpha <= 0.01f || scale <= 0.02f)
		{
			return;
		}

		DrawFlyCard(b, _flyEntry, _flyPhotoTex, center, scale, rot, alpha);
	}

	/// <summary>在农舍北墙绘制最多 4 张已上墙的迷你奶油拍立得回忆相片（动态避让家具与窗户）。</summary>
	public void DrawFarmHouseWall(
		SpriteBatch b,
		FarmHouse? farmHouse,
		IReadOnlyList<PolaroidEntry>? pinnedEntries,
		Func<PolaroidEntry, Texture2D?>? textureResolver = null,
		double timeSeconds = 0.0)
	{
		if (b == null || farmHouse == null || pinnedEntries == null || pinnedEntries.Count == 0
			|| !Context.IsWorldReady || Game1.currentLocation != farmHouse
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			LastHoveredSlot = -1;
			return;
		}

		EnsureWallSlots(farmHouse);
		if (_slotCount == 0)
		{
			LastHoveredSlot = -1;
			return;
		}

		Vector2 cursorWorld = new(
			Game1.getMouseX(ui_scale: false) + Game1.viewport.X,
			Game1.getMouseY(ui_scale: false) + Game1.viewport.Y);
		Point cursorPt = new((int)MathF.Round(cursorWorld.X), (int)MathF.Round(cursorWorld.Y));

		int hovered = -1;
		int count = Math.Min(pinnedEntries.Count, _slotCount);
		for (int i = 0; i < count; i++)
		{
			if (_slotRects[i].Contains(cursorPt))
			{
				hovered = i;
				break;
			}
		}
		LastHoveredSlot = hovered;

		Texture2D px = Game1.staminaRect;
		for (int i = 0; i < count; i++)
		{
			PolaroidEntry entry = pinnedEntries[i];
			if (entry == null)
			{
				continue;
			}

			Rectangle worldRect = _slotRects[i];
			Vector2 screenProbe = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldRect.X, worldRect.Y));
			if (screenProbe.X + worldRect.Width < -24f || screenProbe.Y + worldRect.Height < -24f
				|| screenProbe.X > Game1.viewport.Width + 24f || screenProbe.Y > Game1.viewport.Height + 24f)
			{
				continue;
			}

			float alpha = IsOccludedByActor(farmHouse, worldRect) ? 0.34f : 1.0f;
			bool isHovered = i == hovered;
			Texture2D? thumb = textureResolver?.Invoke(entry);
			if (thumb != null && thumb.IsDisposed)
			{
				thumb = null;
			}

			DrawMiniWallPolaroid(b, px, worldRect, entry, thumb, isHovered, alpha, timeSeconds, _slotDepths[i]);
		}
	}

	/// <summary>检测世界像素坐标是否命中农舍回忆墙上的任意相片槽位。</summary>
	public int TryHitWallGallery(FarmHouse? farmHouse, Vector2 cursorWorldPx)
	{
		if (farmHouse == null || !Context.IsWorldReady)
		{
			return -1;
		}
		EnsureWallSlots(farmHouse);
		Point pt = new((int)MathF.Round(cursorWorldPx.X), (int)MathF.Round(cursorWorldPx.Y));
		for (int i = 0; i < _slotCount; i++)
		{
			if (_slotRects[i].Contains(pt))
			{
				return i;
			}
		}
		return -1;
	}

	/// <summary>检测世界像素坐标是否命中农舍回忆墙相片，并输出对应的 PolaroidEntry。</summary>
	public bool TryHitWallGallery(
		FarmHouse? farmHouse,
		Vector2 cursorWorldPx,
		IReadOnlyList<PolaroidEntry>? pinnedEntries,
		out PolaroidEntry? hitEntry)
	{
		hitEntry = null;
		if (pinnedEntries == null || pinnedEntries.Count == 0)
		{
			return false;
		}
		int slot = TryHitWallGallery(farmHouse, cursorWorldPx);
		if (slot < 0 || slot >= pinnedEntries.Count)
		{
			return false;
		}
		hitEntry = pinnedEntries[slot];
		return hitEntry != null;
	}

	public Rectangle GetWallSlotRect(FarmHouse? farmHouse, int slotIndex)
	{
		if (farmHouse == null || slotIndex < 0 || slotIndex >= MaxWallSlots)
		{
			return Rectangle.Empty;
		}
		EnsureWallSlots(farmHouse);
		return slotIndex < _slotCount ? _slotRects[slotIndex] : Rectangle.Empty;
	}

	private void DrawFlyCard(SpriteBatch b, PolaroidEntry entry, Texture2D? photoTex, Vector2 center, float scale, float rot, float alpha)
	{
		Texture2D px = Game1.staminaRect;
		float cos = MathF.Cos(rot);
		float sin = MathF.Sin(rot);
		float halfW = FlyCardWidth * 0.5f;
		float halfH = FlyCardHeight * 0.5f;

		// 投影
		DrawRotatedRect(b, px, center, -halfW + 6f, -halfH + 8f, FlyCardWidth, FlyCardHeight, scale, rot, cos, sin, Color.Black * (0.34f * alpha));

		// 外边框 + 奶油相纸
		DrawRotatedRect(b, px, center, -halfW, -halfH, FlyCardWidth, FlyCardHeight, scale, rot, cos, sin, PaperBorder * alpha);
		DrawRotatedRect(b, px, center, -halfW + 2f, -halfH + 2f, FlyCardWidth - 4f, FlyCardHeight - 4f, scale, rot, cos, sin, PaperCream * alpha);

		// 暗色内相框井 (176x154)
		float wellX = -halfW + 12f;
		float wellY = -halfH + 12f;
		const float wellW = 176f;
		const float wellH = 154f;
		DrawRotatedRect(b, px, center, wellX - 2f, wellY - 2f, wellW + 4f, wellH + 4f, scale, rot, cos, sin, WellFrame * alpha);
		DrawRotatedRect(b, px, center, wellX, wellY, wellW, wellH, scale, rot, cos, sin, WellDark * alpha);

		if (photoTex != null)
		{
			Rectangle src = AspectCropSource(photoTex.Width, photoTex.Height, wellW / wellH);
			Vector2 topLeft = center + Rotate(wellX, wellY, cos, sin) * scale;
			Vector2 texScale = new(wellW * scale / Math.Max(1, src.Width), wellH * scale / Math.Max(1, src.Height));
			b.Draw(photoTex, topLeft, src, Color.White * alpha, rot, Vector2.Zero, texScale, SpriteEffects.None, 0f);
		}
		else
		{
			DrawVenueBackdrop(b, px, center, wellX, wellY, wellW, wellH, entry.Venue, scale, rot, cos, sin, alpha);
			DrawNpcCameo(b, entry, center, wellX, wellY, wellW, wellH, scale, rot, cos, sin, alpha);
		}

		// 求婚拍立得右上角金边爱心印记
		if (entry.IsProposal)
		{
			float badgeX = halfW - 22f;
			float badgeY = -halfH + 8f;
			DrawRotatedRect(b, px, center, badgeX - 1f, badgeY - 1f, 14f, 14f, scale, rot, cos, sin, BrassGold * alpha);
			DrawRotatedRect(b, px, center, badgeX + 1f, badgeY + 1f, 10f, 10f, scale, rot, cos, sin, ProposalHeart * alpha);
		}

		// 底部手写体风格文字（日期 + 地点、AI 题字 <= 15 字）
		if (Game1.smallFont != null && scale >= 0.28f)
		{
			SpriteFont font = Game1.smallFont;
			float footerTop = wellY + wellH + 10f;

			if (!string.IsNullOrEmpty(_flyDateVenueLine))
			{
				float s1 = _flyDateVenueScale * scale;
				float textW1 = _flyDateVenueSize.X * _flyDateVenueScale;
				float lx1 = -textW1 * 0.5f;
				Vector2 p1 = center + Rotate(lx1, footerTop, cos, sin) * scale;
				b.DrawString(font, _flyDateVenueLine, p1, SepiaMuted * alpha, rot, Vector2.Zero, s1, SpriteEffects.None, 0f);
			}

			if (!string.IsNullOrEmpty(_flyCaptionLine))
			{
				float s2 = _flyCaptionScale * scale;
				float textW2 = _flyCaptionSize.X * _flyCaptionScale;
				float lx2 = -textW2 * 0.5f;
				Vector2 p2 = center + Rotate(lx2, footerTop + 22f, cos, sin) * scale;
				b.DrawString(font, _flyCaptionLine, p2, SepiaDark * alpha, rot, Vector2.Zero, s2, SpriteEffects.None, 0f);
			}
		}
	}

	private void DrawMiniWallPolaroid(
		SpriteBatch b,
		Texture2D px,
		Rectangle worldRect,
		PolaroidEntry entry,
		Texture2D? thumb,
		bool isHovered,
		float alpha,
		double timeSeconds,
		float depth)
	{
		// 悬停高亮光晕框
		if (isHovered)
		{
			float pulse = 0.65f + 0.25f * MathF.Sin((float)(timeSeconds * 5.2));
			DrawWorldRect(b, px, new Rectangle(worldRect.X - 3, worldRect.Y - 3, worldRect.Width + 6, worldRect.Height + 6), HoverGold * (pulse * alpha), depth - 0.0002f);
		}

		// 墙面投影
		DrawWorldRect(b, px, new Rectangle(worldRect.X + 2, worldRect.Y + 3, worldRect.Width, worldRect.Height), Color.Black * (0.28f * alpha), depth - 0.0001f);

		// 外框 + 奶油底纸 (42x50)
		DrawWorldRect(b, px, worldRect, (isHovered ? HoverGold : PaperBorder) * alpha, depth);
		DrawWorldRect(b, px, new Rectangle(worldRect.X + 2, worldRect.Y + 2, worldRect.Width - 4, worldRect.Height - 4), PaperCream * alpha, depth + 0.0001f);

		// 顶部中央黄铜图钉 (6x6)
		int tackX = worldRect.X + worldRect.Width / 2 - 3;
		int tackY = worldRect.Y - 2;
		DrawWorldRect(b, px, new Rectangle(tackX, tackY, 6, 6), BrassDark * alpha, depth + 0.0005f);
		DrawWorldRect(b, px, new Rectangle(tackX + 1, tackY + 1, 4, 4), BrassGold * alpha, depth + 0.0006f);

		// 迷你相片内井 (34x30)
		Rectangle well = new(worldRect.X + 4, worldRect.Y + 5, 34, 30);
		DrawWorldRect(b, px, well, WellDark * alpha, depth + 0.0002f);

		if (thumb != null)
		{
			Rectangle src = AspectCropSource(thumb.Width, thumb.Height, well.Width / (float)well.Height);
			Vector2 screenWell = Game1.GlobalToLocal(Game1.viewport, new Vector2(well.X, well.Y));
			b.Draw(
				thumb,
				new Rectangle((int)MathF.Round(screenWell.X), (int)MathF.Round(screenWell.Y), well.Width, well.Height),
				src,
				Color.White * alpha,
				0f,
				Vector2.Zero,
				SpriteEffects.None,
				depth + 0.0003f);
		}
		else
		{
			ResolveVenueColors(entry.Venue, out Color topC, out Color botC, out Color accentC);
			DrawWorldRect(b, px, new Rectangle(well.X, well.Y, well.Width, 16), topC * alpha, depth + 0.00025f);
			DrawWorldRect(b, px, new Rectangle(well.X, well.Y + 16, well.Width, well.Height - 16), botC * alpha, depth + 0.00025f);
			DrawWorldRect(b, px, new Rectangle(well.X + 4, well.Y + 14, well.Width - 8, 2), accentC * (0.75f * alpha), depth + 0.00028f);

			CachedNpcVisual vis = ResolveNpcVisual(entry.NpcName);
			if (vis.Portrait != null)
			{
				int tile = Math.Min(64, Math.Min(vis.Portrait.Width, vis.Portrait.Height));
				Rectangle src = new(0, 0, tile, tile);
				Vector2 screenCam = Game1.GlobalToLocal(Game1.viewport, new Vector2(well.X + 5, well.Y + 3));
				b.Draw(
					vis.Portrait,
					new Rectangle((int)MathF.Round(screenCam.X), (int)MathF.Round(screenCam.Y), 24, 24),
					src,
					Color.White * alpha,
					0f,
					Vector2.Zero,
					SpriteEffects.None,
					depth + 0.00032f);
			}
			else if (vis.Sprite != null)
			{
				Rectangle src = new(0, 0, Math.Min(vis.SpriteW, vis.Sprite.Width), Math.Min(vis.SpriteH, vis.Sprite.Height));
				Vector2 screenCam = Game1.GlobalToLocal(Game1.viewport, new Vector2(well.X + 9, well.Y + 2));
				b.Draw(
					vis.Sprite,
					new Rectangle((int)MathF.Round(screenCam.X), (int)MathF.Round(screenCam.Y), 16, 26),
					src,
					Color.White * alpha,
					0f,
					Vector2.Zero,
					SpriteEffects.None,
					depth + 0.00032f);
			}
		}

		// 底部手写体模拟墨线 + 求婚红心标记
		int lineY = well.Bottom + 5;
		DrawWorldRect(b, px, new Rectangle(worldRect.X + 6, lineY, 26, 2), SepiaDark * (0.72f * alpha), depth + 0.0003f);
		DrawWorldRect(b, px, new Rectangle(worldRect.X + 9, lineY + 4, 18, 2), SepiaMuted * (0.58f * alpha), depth + 0.0003f);
		if (entry.IsProposal)
		{
			DrawWorldRect(b, px, new Rectangle(worldRect.Right - 9, lineY + 1, 5, 5), ProposalHeart * alpha, depth + 0.0004f);
		}
	}

	private void DrawVenueBackdrop(
		SpriteBatch b,
		Texture2D px,
		Vector2 center,
		float wellX,
		float wellY,
		float wellW,
		float wellH,
		FormalVenueId venue,
		float scale,
		float rot,
		float cos,
		float sin,
		float alpha)
	{
		ResolveVenueColors(venue, out Color topC, out Color botC, out Color accentC);
		float topH = wellH * 0.56f;
		DrawRotatedRect(b, px, center, wellX, wellY, wellW, topH, scale, rot, cos, sin, topC * alpha);
		DrawRotatedRect(b, px, center, wellX, wellY + topH, wellW, wellH - topH, scale, rot, cos, sin, botC * alpha);
		DrawRotatedRect(b, px, center, wellX + 8f, wellY + topH - 6f, wellW - 16f, 8f, scale, rot, cos, sin, accentC * (0.68f * alpha));
	}

	private void DrawNpcCameo(
		SpriteBatch b,
		PolaroidEntry entry,
		Vector2 center,
		float wellX,
		float wellY,
		float wellW,
		float wellH,
		float scale,
		float rot,
		float cos,
		float sin,
		float alpha)
	{
		CachedNpcVisual vis = ResolveNpcVisual(entry.NpcName);
		if (vis.Portrait != null)
		{
			int tileSize = vis.Portrait.Width < 128
				? Math.Max(1, Math.Min(vis.Portrait.Width, vis.Portrait.Height))
				: Math.Max(64, vis.Portrait.Width / 2);
			tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(vis.Portrait.Width, vis.Portrait.Height)));
			int cols = Math.Max(1, vis.Portrait.Width / tileSize);
			int tiles = cols * Math.Max(1, vis.Portrait.Height / tileSize);
			int idx = Math.Clamp(Emotion.PortraitIndex(Emotion.PortraitCommandFor(entry.NpcName, entry.Emotion, tiles)), 0, tiles - 1);
			Rectangle src = new((idx % cols) * tileSize, (idx / cols) * tileSize, tileSize, tileSize);

			const float size = 96f;
			float lx = wellX + (wellW - size) * 0.5f;
			float ly = wellY + (wellH - size) * 0.5f + 6f;
			DrawRotatedRect(b, Game1.staminaRect, center, lx - 3f, ly - 3f, size + 6f, size + 6f, scale, rot, cos, sin, PaperCream * (0.88f * alpha));
			Vector2 topLeft = center + Rotate(lx, ly, cos, sin) * scale;
			Vector2 camScale = new(size * scale / src.Width, size * scale / src.Height);
			b.Draw(vis.Portrait, topLeft, src, Color.White * alpha, rot, Vector2.Zero, camScale, SpriteEffects.None, 0f);
			return;
		}

		if (vis.Sprite != null)
		{
			Rectangle src = new(0, 0, Math.Min(vis.SpriteW, vis.Sprite.Width), Math.Min(vis.SpriteH, vis.Sprite.Height));
			const float drawW = 56f;
			const float drawH = 112f;
			float lx = wellX + (wellW - drawW) * 0.5f;
			float ly = wellY + (wellH - drawH) * 0.5f;
			Vector2 topLeft = center + Rotate(lx, ly, cos, sin) * scale;
			Vector2 camScale = new(drawW * scale / Math.Max(1, src.Width), drawH * scale / Math.Max(1, src.Height));
			b.Draw(vis.Sprite, topLeft, src, Color.White * alpha, rot, Vector2.Zero, camScale, SpriteEffects.None, 0f);
		}
	}

	private CachedNpcVisual ResolveNpcVisual(string npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return default;
		}

		int day = Context.IsWorldReady ? Game1.Date.TotalDays : -1;
		if (_npcCache.TryGetValue(npcName, out CachedNpcVisual cached) && cached.Day == day)
		{
			if ((cached.Portrait == null || !cached.Portrait.IsDisposed)
				&& (cached.Sprite == null || !cached.Sprite.IsDisposed))
			{
				return cached;
			}
		}

		Texture2D? portrait = null;
		Texture2D? sprite = null;
		int sw = 16;
		int sh = 32;

		NPC? npc = Game1.getCharacterFromName(npcName);
		if (npc != null)
		{
			try
			{
				if (npc.Portrait is { IsDisposed: false } p && p.Width > 0 && p.Height > 0)
				{
					portrait = p;
				}
			}
			catch
			{
			}
			if (npc.Sprite?.Texture is { IsDisposed: false } s)
			{
				sprite = s;
				sw = npc.Sprite.SpriteWidth > 0 ? npc.Sprite.SpriteWidth : 16;
				sh = npc.Sprite.SpriteHeight > 0 ? npc.Sprite.SpriteHeight : 32;
			}
		}

		if (portrait == null)
		{
			try
			{
				Texture2D loaded = Game1.content.Load<Texture2D>($"Portraits\\{npcName}");
				if (loaded != null && !loaded.IsDisposed)
				{
					portrait = loaded;
				}
			}
			catch
			{
			}
		}

		CachedNpcVisual result = new(portrait, sprite, sw, sh, day);
		_npcCache[npcName] = result;
		return result;
	}

	private void EnsureWallSlots(FarmHouse farmHouse)
	{
		int furnitureCount = farmHouse.furniture.Count;
		int upgrade = farmHouse.upgradeLevel;
		bool quickDirty = _cachedHouse != farmHouse || _cachedUpgrade != upgrade || _cachedFurnitureCount != furnitureCount;

		if (!quickDirty && _furnitureCheckTimer > 0f)
		{
			return;
		}

		int sig = ComputeFurnitureSignature(farmHouse);
		_furnitureCheckTimer = 0.5f;

		if (!quickDirty && sig == _cachedFurnitureSig)
		{
			return;
		}

		_cachedHouse = farmHouse;
		_cachedUpgrade = upgrade;
		_cachedFurnitureCount = furnitureCount;
		_cachedFurnitureSig = sig;
		_slotCount = 0;
		Array.Clear(_slotDepths, 0, MaxWallSlots);

		// 优先使用星露谷 1.6 DecoratableLocation.wallpaperTiles 真实墙面坐标（规避 2/3 级农舍 getWalls() 未偏移与未装修黑洞）
		if (CollectFromWallpaperTiles(farmHouse))
		{
			return;
		}

#pragma warning disable CS0618
		List<Rectangle> walls = farmHouse.getWalls();
#pragma warning restore CS0618
		if (walls == null || walls.Count == 0)
		{
			return;
		}

		// 从真实存在室内地板的墙面收集槽位（先 stride=2 再 stride=1）
		for (int pass = 0; pass < 2 && _slotCount < MaxWallSlots; pass++)
		{
			bool checkLayers = pass == 0;
			for (int i = 0; i < walls.Count && _slotCount < MaxWallSlots; i++)
			{
				Rectangle w = walls[i];
				if (w.Width < 2 || w.Height < 2)
				{
					continue;
				}
				CollectFromWall(farmHouse, w, stride: 2, checkMapLayers: checkLayers);
				CollectFromWall(farmHouse, w, stride: 1, checkMapLayers: checkLayers);
			}
		}
	}

	private bool CollectFromWallpaperTiles(FarmHouse house)
	{
		if (house.wallpaperTiles == null || house.wallpaperTiles.Count == 0)
		{
			return false;
		}

		Layer? backLayer = house.Map?.GetLayer("Back");
		Layer? buildingsLayer = house.Map?.GetLayer("Buildings");
		Layer? frontLayer = house.Map?.GetLayer("Front");

		string? bestWallId = null;
		int bestScore = -1;
		int bestWallY = int.MaxValue;

		IEnumerable<string> wallOrder = house.wallpaperIDs != null && house.wallpaperIDs.Count > 0
			? house.wallpaperIDs
			: house.wallpaperTiles.Keys;

		foreach (string wallId in wallOrder)
		{
			if (!house.wallpaperTiles.TryGetValue(wallId, out List<Vector3>? coords) || coords == null || coords.Count == 0)
			{
				continue;
			}
			int clearCount = 0;
			int minY = int.MaxValue;
			for (int i = 0; i < coords.Count; i++)
			{
				Vector3 v = coords[i];
				if ((int)MathF.Round(v.Z) != 1)
				{
					continue;
				}
				int tx = (int)v.X;
				int ty = (int)v.Y;
				if (!IsValidWallSlotTile(house, backLayer, buildingsLayer, frontLayer, tx, ty, checkMapLayers: true))
				{
					continue;
				}
				clearCount++;
				if (ty < minY) minY = ty;
			}
			if (clearCount <= 0)
			{
				continue;
			}
			// 优先选能一次挂满 4 张且靠北（Y 较小）的主墙面
			int score = clearCount >= MaxWallSlots ? 1000 + clearCount : clearCount;
			if (score > bestScore || (score == bestScore && minY < bestWallY))
			{
				bestScore = score;
				bestWallId = wallId;
				bestWallY = minY;
			}
		}

		if (bestWallId != null && house.wallpaperTiles.TryGetValue(bestWallId, out List<Vector3>? bestCoords))
		{
			CollectWallpaperList(house, bestCoords, backLayer, buildingsLayer, frontLayer, stride: 2);
			if (_slotCount < MaxWallSlots)
			{
				CollectWallpaperList(house, bestCoords, backLayer, buildingsLayer, frontLayer, stride: 1);
			}
		}

		if (_slotCount < MaxWallSlots)
		{
			foreach (string wallId in wallOrder)
			{
				if (string.Equals(wallId, bestWallId, StringComparison.Ordinal))
				{
					continue;
				}
				if (house.wallpaperTiles.TryGetValue(wallId, out List<Vector3>? coords) && coords != null)
				{
					CollectWallpaperList(house, coords, backLayer, buildingsLayer, frontLayer, stride: 2);
					if (_slotCount < MaxWallSlots)
					{
						CollectWallpaperList(house, coords, backLayer, buildingsLayer, frontLayer, stride: 1);
					}
				}
				if (_slotCount >= MaxWallSlots)
				{
					break;
				}
			}
		}

		return _slotCount > 0;
	}

	private void CollectWallpaperList(
		FarmHouse house,
		List<Vector3> coords,
		Layer? backLayer,
		Layer? buildingsLayer,
		Layer? frontLayer,
		int stride)
	{
		for (int i = 0; i < coords.Count && _slotCount < MaxWallSlots; i++)
		{
			Vector3 v = coords[i];
			if ((int)MathF.Round(v.Z) != 1)
			{
				continue;
			}
			int tx = (int)v.X;
			int ty = (int)v.Y;
			if (stride > 1 && (tx & 1) != 0)
			{
				continue;
			}
			if (!IsValidWallSlotTile(house, backLayer, buildingsLayer, frontLayer, tx, ty, checkMapLayers: true))
			{
				continue;
			}
			int worldY = ty * 64 + (64 - WallThumbHeight) / 2;
			Rectangle cand = new(tx * 64 + (64 - WallThumbWidth) / 2, worldY, WallThumbWidth, WallThumbHeight);
			if (ContainsSlotNearX(cand.X))
			{
				continue;
			}
			int idx = _slotCount++;
			_slotRects[idx] = cand;
			_slotDepths[idx] = Math.Clamp(((ty + 2) * 64 - 44) / 10000f, 0.015f, 0.90f);
		}
	}

	private static bool IsValidWallSlotTile(
		FarmHouse house,
		Layer? backLayer,
		Layer? buildingsLayer,
		Layer? frontLayer,
		int tx,
		int ty,
		bool checkMapLayers)
	{
		if (backLayer != null)
		{
			if (tx < 0 || ty < 0 || tx >= backLayer.LayerWidth || ty + 2 >= backLayer.LayerHeight)
			{
				return false;
			}
			if (backLayer.Tiles[tx, ty] == null || backLayer.Tiles[tx, ty + 2] == null)
			{
				return false;
			}
		}
		if (!house.isTilePassable(new Vector2(tx, ty + 2)))
		{
			return false;
		}
		if (checkMapLayers && !IsTileClear(backLayer, buildingsLayer, frontLayer, tx, ty))
		{
			return false;
		}
		int worldY = ty * 64 + (64 - WallThumbHeight) / 2;
		Rectangle cand = new(tx * 64 + (64 - WallThumbWidth) / 2, worldY, WallThumbWidth, WallThumbHeight);
		return !CollidesWithFurnitureOrObjects(house, cand, tx, ty + 1);
	}

	private void CollectFromWall(FarmHouse house, Rectangle wall, int stride, bool checkMapLayers)
	{
		if (wall.Width <= 0 || wall.Height < 2)
		{
			return;
		}

		int ty = wall.Y + 1;
		int worldY = ty * 64 + (64 - WallThumbHeight) / 2;
		float wallDepth = Math.Clamp(((wall.Y + wall.Height) * 64 - 44) / 10000f, 0.015f, 0.90f);
		Layer? backLayer = checkMapLayers ? house.Map?.GetLayer("Back") : null;
		Layer? buildingsLayer = checkMapLayers ? house.Map?.GetLayer("Buildings") : null;
		Layer? frontLayer = checkMapLayers ? house.Map?.GetLayer("Front") : null;

		for (int tx = wall.Left; tx < wall.Right && _slotCount < MaxWallSlots; tx += stride)
		{
			Rectangle cand = new(tx * 64 + (64 - WallThumbWidth) / 2, worldY, WallThumbWidth, WallThumbHeight);
			if (ContainsSlotNearX(cand.X))
			{
				continue;
			}

			if (!IsValidWallSlotTile(house, backLayer, buildingsLayer, frontLayer, tx, ty, checkMapLayers))
			{
				continue;
			}

			int idx = _slotCount++;
			_slotRects[idx] = cand;
			_slotDepths[idx] = wallDepth;
		}
	}

	private bool ContainsSlotNearX(int worldX)
	{
		for (int i = 0; i < _slotCount; i++)
		{
			if (Math.Abs(_slotRects[i].X - worldX) < 32)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsTileClear(Layer? back, Layer? buildings, Layer? front, int tx, int ty)
	{
		if (back != null)
		{
			if (tx < 0 || ty < 0 || tx >= back.LayerWidth || ty >= back.LayerHeight || back.Tiles[tx, ty] == null)
			{
				return false;
			}
		}
		if (buildings != null && tx >= 0 && ty >= 0 && tx < buildings.LayerWidth && ty < buildings.LayerHeight && buildings.Tiles[tx, ty] != null)
		{
			return false;
		}
		if (front != null && tx >= 0 && ty >= 0 && tx < front.LayerWidth && ty < front.LayerHeight && front.Tiles[tx, ty] != null)
		{
			return false;
		}
		return true;
	}

	private static bool CollidesWithFurnitureOrObjects(FarmHouse house, Rectangle cand, int tileX, int baseboardTileY)
	{
		for (int i = 0; i < house.furniture.Count; i++)
		{
			Furniture f = house.furniture[i];
			if (f == null || f.furniture_type.Value == Furniture.rug)
			{
				continue;
			}
			Rectangle fBox = f.GetBoundingBox();
			int visualW = Math.Max(fBox.Width, f.sourceRect.Width * 4);
			int visualTop = Math.Min(fBox.Top, fBox.Bottom - f.sourceRect.Height * 4);
			Rectangle fVisual = new(fBox.Left - 4, visualTop - 4, visualW + 8, (fBox.Bottom - visualTop) + 8);
			if (fVisual.Intersects(cand))
			{
				return true;
			}
		}

		Vector2 baseboardKey = new(tileX, baseboardTileY);
		if (house.objects.ContainsKey(baseboardKey))
		{
			return true;
		}
		return false;
	}

	private static int ComputeFurnitureSignature(FarmHouse house)
	{
		int hash = house.furniture.Count * 397;
		for (int i = 0; i < house.furniture.Count; i++)
		{
			Furniture f = house.furniture[i];
			if (f == null || f.furniture_type.Value == Furniture.rug)
			{
				continue;
			}
			Rectangle box = f.GetBoundingBox();
			hash = unchecked(hash * 31 + box.X);
			hash = unchecked(hash * 31 + box.Y);
			hash = unchecked(hash * 31 + f.furniture_type.Value);
		}
		return hash;
	}

	private static bool IsOccludedByActor(FarmHouse house, Rectangle polaroidRect)
	{
		if (Game1.player != null)
		{
			Rectangle pBox = Game1.player.GetBoundingBox();
			Rectangle pSprite = new(pBox.X - 8, pBox.Bottom - 120, pBox.Width + 16, 120);
			if (pBox.Bottom > polaroidRect.Bottom && pSprite.Intersects(polaroidRect))
			{
				return true;
			}
		}

		for (int i = 0; i < house.characters.Count; i++)
		{
			NPC npc = house.characters[i];
			if (npc == null || npc.IsInvisible)
			{
				continue;
			}
			Rectangle nBox = npc.GetBoundingBox();
			Rectangle nSprite = new(nBox.X - 8, nBox.Bottom - 120, nBox.Width + 16, 120);
			if (nBox.Bottom > polaroidRect.Bottom && nSprite.Intersects(polaroidRect))
			{
				return true;
			}
		}
		return false;
	}

	private void MeasureFlyLinesIfReady()
	{
		if (_flyMeasured || Game1.smallFont == null)
		{
			return;
		}
		SpriteFont font = Game1.smallFont;
		const float maxLineW = 176f;

		_flyDateVenueSize = string.IsNullOrEmpty(_flyDateVenueLine) ? Vector2.Zero : font.MeasureString(_flyDateVenueLine);
		_flyCaptionSize = string.IsNullOrEmpty(_flyCaptionLine) ? Vector2.Zero : font.MeasureString(_flyCaptionLine);

		_flyDateVenueScale = _flyDateVenueSize.X > 1f ? Math.Min(0.56f, maxLineW / _flyDateVenueSize.X) : 0.56f;
		_flyCaptionScale = _flyCaptionSize.X > 1f ? Math.Min(0.74f, maxLineW / _flyCaptionSize.X) : 0.74f;
		_flyMeasured = true;
	}

	private static string SeasonDisplay(string? season) => (season ?? "").Trim().ToLowerInvariant() switch
	{
		"summer" => Tr.Get("season.summer", "夏"),
		"fall" => Tr.Get("season.fall", "秋"),
		"winter" => Tr.Get("season.winter", "冬"),
		_ => Tr.Get("season.spring", "春")
	};

	private static void ResolveVenueColors(FormalVenueId venue, out Color top, out Color bottom, out Color accent)
	{
		switch (venue)
		{
			case FormalVenueId.SaloonBilliards:
				top = new Color(92, 54, 34);
				bottom = new Color(32, 118, 72);
				accent = new Color(246, 198, 92);
				break;
			case FormalVenueId.BeachSunset:
				top = new Color(236, 134, 96);
				bottom = new Color(46, 98, 152);
				accent = new Color(255, 224, 136);
				break;
			case FormalVenueId.WoodsPicnic:
				top = new Color(68, 126, 86);
				bottom = new Color(44, 86, 56);
				accent = new Color(242, 174, 178);
				break;
			case FormalVenueId.RainyMuseum:
				top = new Color(56, 72, 108);
				bottom = new Color(88, 66, 48);
				accent = new Color(238, 204, 114);
				break;
			default: // IslandGetaway
				top = new Color(74, 186, 214);
				bottom = new Color(232, 194, 134);
				accent = new Color(255, 138, 122);
				break;
		}
	}

	private static Rectangle AspectCropSource(int texW, int texH, float targetAspect)
	{
		if (texW <= 0 || texH <= 0)
		{
			return new Rectangle(0, 0, 1, 1);
		}
		float texAspect = texW / (float)texH;
		if (texAspect > targetAspect)
		{
			int cropW = Math.Max(1, (int)MathF.Round(texH * targetAspect));
			return new Rectangle((texW - cropW) / 2, 0, cropW, texH);
		}
		int cropH = Math.Max(1, (int)MathF.Round(texW / targetAspect));
		return new Rectangle(0, (texH - cropH) / 2, texW, cropH);
	}

	private static void DrawRotatedRect(
		SpriteBatch b,
		Texture2D px,
		Vector2 cardCenter,
		float localX,
		float localY,
		float width,
		float height,
		float cardScale,
		float rot,
		float cos,
		float sin,
		Color color)
	{
		Vector2 pos = cardCenter + Rotate(localX, localY, cos, sin) * cardScale;
		Vector2 scaleVec = new(width * cardScale / Math.Max(1, px.Width), height * cardScale / Math.Max(1, px.Height));
		b.Draw(px, pos, null, color, rot, Vector2.Zero, scaleVec, SpriteEffects.None, 0f);
	}

	private static void DrawWorldRect(SpriteBatch b, Texture2D px, Rectangle worldRect, Color color, float depth)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldRect.X, worldRect.Y));
		b.Draw(
			px,
			new Rectangle((int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), worldRect.Width, worldRect.Height),
			null,
			color,
			0f,
			Vector2.Zero,
			SpriteEffects.None,
			depth);
	}

	private static Vector2 Rotate(float x, float y, float cos, float sin) => new(x * cos - y * sin, x * sin + y * cos);

	private static float SmoothStep(float x)
	{
		float t = Math.Clamp(x, 0f, 1f);
		return t * t * (3f - 2f * t);
	}

	private static float EaseOutBack(float x)
	{
		float t = Math.Clamp(x, 0f, 1f);
		const float c1 = 1.70158f;
		const float c3 = c1 + 1f;
		float u = t - 1f;
		return 1f + c3 * u * u * u + c1 * u * u;
	}
}
