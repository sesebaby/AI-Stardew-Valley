using System;
using System.Collections.Generic;
using AISV.Core.Store;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;

namespace AISV.Game.Store;

/// <summary>
/// 农夫小超市世界坐标纯像素视觉渲染器（RenderedWorld）：
/// 1) 1★→5★ 阶梯式手绘木工店铺装潢（角托、门柱木饰、木雕店徽、花盆、三角旗、5★ 屋檐暖钨丝串灯 + 花拱门晃动铜风铃）；
/// 2) 顾客头顶轻量纯图标像素云气泡（品类图标、5 秒珊瑚红缺货空箱警示、排队 > 3 人金色脉冲沙漏）。
/// 全程使用静态缓存贴图与值类型矩形，稳态零堆分配，并支持图形设备重置自动重建。
/// </summary>
public static class MartDecorRenderer
{
	/// <summary>顾客头顶视觉状态快照（轻量值类型，避免跨模块强耦合）。</summary>
	public readonly record struct CustomerBubbleData(
		string NpcName,
		Vector2 WorldPixelPos,
		string WantGroup,
		bool IsStockout,
		int StockoutTicksLeft,
		bool ShowQueueHourglass);

	// 128x96 静态像素图集布局（100% 手绘木工风纯像素，仅构建一次）
	private const int AtlasW = 128;
	private const int AtlasH = 96;

	private static readonly Rectangle SrcBracket = new Rectangle(0, 0, 12, 12);
	private static readonly Rectangle SrcDoorTrim = new Rectangle(12, 0, 8, 16);
	private static readonly Rectangle SrcSconce = new Rectangle(20, 0, 8, 12);
	private static readonly Rectangle SrcPlanter = new Rectangle(28, 0, 12, 14);
	private static readonly Rectangle SrcPennant = new Rectangle(40, 0, 10, 12);
	private static readonly Rectangle SrcBulb = new Rectangle(50, 0, 7, 9);
	private static readonly Rectangle SrcWindchime = new Rectangle(57, 0, 10, 18);
	private static readonly Rectangle SrcHourglass = new Rectangle(67, 0, 10, 12);
	private static readonly Rectangle SrcBasket = new Rectangle(77, 0, 12, 12);
	private static readonly Rectangle SrcStockout = new Rectangle(89, 0, 14, 14);
	private static readonly Rectangle SrcCrest = new Rectangle(0, 18, 28, 16);
	private static readonly Rectangle SrcVine = new Rectangle(28, 18, 16, 10);
	private static readonly Rectangle SrcHalo = new Rectangle(44, 18, 16, 16);
	private static readonly Rectangle SrcCloud = new Rectangle(0, 36, 28, 24);
	private static readonly Rectangle SrcCloudStockout = new Rectangle(28, 36, 28, 24);

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;

	private static readonly Dictionary<string, string> GroupItemIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		[Goods.Vegetable] = "(O)24",
		[Goods.Fruit] = "(O)400",
		[Goods.Flower] = "(O)591",
		[Goods.Fish] = "(O)145",
		[Goods.Animal] = "(O)184",
		[Goods.Artisan] = "(O)348",
		[Goods.Food] = "(O)206",
		[Goods.Forage] = "(O)16",
		[Goods.Mineral] = "(O)72",
		[Goods.Artifact] = "(O)110"
	};

	private static readonly Dictionary<string, (ParsedItemData Data, Rectangle Src)> CachedGroupIcons = new Dictionary<string, (ParsedItemData, Rectangle)>(StringComparer.OrdinalIgnoreCase);

	private static readonly Color[] BuntingPalette =
	{
		new Color(248, 232, 192),
		new Color(122, 174, 92),
		new Color(214, 96, 76),
		new Color(242, 192, 72)
	};

	private static readonly Color CordColor = new Color(64, 42, 28);
	private static readonly Color OakDark = new Color(76, 40, 20);
	private static readonly Color OakMid = new Color(138, 82, 42);
	private static readonly Color OakLight = new Color(186, 126, 72);
	private static readonly Color BrassGold = new Color(242, 198, 76);
	private static readonly Color WarmGlow = new Color(255, 214, 126);
	private static readonly Color HourglassGlow = new Color(255, 222, 108);

	/// <summary>在 RenderedWorld 绘制 1★→5★ 阶梯式手绘木工店铺装潢。</summary>
	public static void DrawShopDecor(SpriteBatch b, GameLocation shop, int starRating, double timeSeconds)
	{
		if (b == null || shop == null || !Context.IsWorldReady || Game1.currentLocation != shop
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		int stars = Math.Clamp(starRating, 1, 5);
		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Texture2D px = Game1.staminaRect;

		int mapW = shop.Map != null && shop.Map.Layers.Count > 0 ? shop.Map.Layers[0].LayerWidth : MartInterior.Width;
		int roomLeftPx = 64;
		int roomRightPx = Math.Max(roomLeftPx + 256, (mapW - 1) * 64);
		int roomW = roomRightPx - roomLeftPx;

		Warp? warp = shop.warps.Count > 0 ? shop.warps[0] : null;
		int doorTileX = warp?.X ?? MartInterior.DoorX;
		int doorWallY = warp != null ? Math.Max(6, warp.Y - 3) : 12;

		Rectangle counterTiles = MartInterior.Counter;
		int counterLeftPx = counterTiles.X * 64;
		int counterRightPx = counterTiles.Right * 64;
		int counterCenterPx = (counterLeftPx + counterRightPx) / 2;

		// 1★+：北墙双角木工角托 + 门框左右木柱饰条
		DrawWorldTex(b, atlas, SrcBracket, new Vector2(roomLeftPx + 4, 8f), 3f, SpriteEffects.None, 0.0205f);
		DrawWorldTex(b, atlas, SrcBracket, new Vector2(roomRightPx - 40, 8f), 3f, SpriteEffects.FlipHorizontally, 0.0205f);
		DrawWorldTex(b, atlas, SrcDoorTrim, new Vector2((doorTileX - 1) * 64 + 36, doorWallY * 64 - 12), 3f, SpriteEffects.None, 0.092f);
		DrawWorldTex(b, atlas, SrcDoorTrim, new Vector2((doorTileX + 1) * 64 + 4, doorWallY * 64 - 12), 3f, SpriteEffects.FlipHorizontally, 0.092f);

		if (stars < 2)
		{
			return;
		}

		// 2★+：柜台正面下沿橡木饰边与铜铆钉（层深严格在 Buildings 第5行 0.0384 与 y=6 NPC 0.0448 之间；动态避让遮挡柜台右端的前置货架/促销桶）+ 左右墙暖壁灯
		int counterTrimY = counterTiles.Bottom * 64 - 10;
		int trimLeft = counterLeftPx + 6;
		int trimRight = counterRightPx - 6;
		for (int i = 0; i < shop.furniture.Count; i++)
		{
			Furniture f = shop.furniture[i];
			if (f.furniture_type.Value == Furniture.rug)
			{
				continue;
			}
			Rectangle fBox = f.GetBoundingBox();
			int fVisualTop = Math.Min(fBox.Top, fBox.Bottom - f.sourceRect.Height * 4);
			if (fVisualTop < counterTrimY + 6 && fBox.Bottom > counterTrimY
				&& fBox.Left > counterLeftPx + 64 && fBox.Left < trimRight)
			{
				trimRight = Math.Max(trimLeft, fBox.Left - 2);
			}
		}
		if (trimRight - trimLeft >= 16)
		{
			int trimW = trimRight - trimLeft;
			DrawWorldRect(b, px, new Rectangle(trimLeft, counterTrimY, trimW, 6), OakDark, 0.0390f);
			DrawWorldRect(b, px, new Rectangle(trimLeft + 2, counterTrimY + 2, Math.Max(4, trimW - 4), 2), OakLight, 0.0392f);
			for (int sx = trimLeft + 10; sx <= trimRight - 14; sx += 64)
			{
				DrawWorldRect(b, px, new Rectangle(sx, counterTrimY + 1, 4, 4), BrassGold, 0.0394f);
			}
		}

		Vector2 leftSconce = new Vector2(roomLeftPx + 14, 138f);
		Vector2 rightSconce = new Vector2(roomRightPx - 38, 138f);
		float sconcePulse = 0.24f + 0.06f * MathF.Sin((float)(timeSeconds * 3.1));
		DrawWorldTex(b, atlas, SrcHalo, leftSconce + new Vector2(-12f, -14f), 3f, SpriteEffects.None, 0.0205f, WarmGlow * sconcePulse);
		DrawWorldTex(b, atlas, SrcHalo, rightSconce + new Vector2(-12f, -14f), 3f, SpriteEffects.None, 0.0205f, WarmGlow * sconcePulse);
		DrawWorldTex(b, atlas, SrcSconce, leftSconce, 3f, SpriteEffects.None, 0.0215f);
		DrawWorldTex(b, atlas, SrcSconce, rightSconce, 3f, SpriteEffects.FlipHorizontally, 0.0215f);

		if (stars < 3)
		{
			return;
		}

		// 3★+：柜台上方木雕店徽匾额（Y=66 清晰位于屋檐彩旗与串灯下方）+ 北墙吊挂绿植花架（避开 (12,2) 海报与右上角壁灯/角托）
		DrawWorldTex(b, atlas, SrcCrest, new Vector2(counterCenterPx - 42, 66f), 3f, SpriteEffects.None, 0.0245f);
		DrawWorldTex(b, atlas, SrcPlanter, new Vector2(8 * 64 + 14, 140f), 3f, SpriteEffects.None, 0.0220f);
		DrawWorldTex(b, atlas, SrcPlanter, new Vector2(roomRightPx - 60, 90f), 3f, SpriteEffects.None, 0.0220f);

		if (stars < 4)
		{
			return;
		}

		// 4★+：屋檐橡木护墙横梁（Y=14..22）+ 集市布艺三角旗（Y=33..55 位于 5★ 串灯下方且在 3★ 匾额上方，层次分明不交叉）
		DrawWorldRect(b, px, new Rectangle(roomLeftPx, 14, roomW, 8), OakDark, 0.0196f);
		DrawWorldRect(b, px, new Rectangle(roomLeftPx, 16, roomW, 4), OakMid, 0.0198f);
		DrawWorldRect(b, px, new Rectangle(roomLeftPx, 17, roomW, 2), OakLight, 0.0200f);

		DrawBuntingSpan(b, atlas, px, roomLeftPx + 32, counterRightPx + 24, 33f, 6, 0.0225f);
		DrawBuntingSpan(b, atlas, px, Math.Max(counterRightPx + 76, 10 * 64), roomRightPx - 32, 33f, 6, 0.0225f);

		if (stars < 5)
		{
			return;
		}

		// 5★ 顶配：屋檐暖钨丝串灯（Y=18..32 沿屋檐贴梁轻垂，与下方 Y=33..55 彩旗留出清晰壁面间隔）
		DrawTungstenStringLights(b, atlas, px, roomLeftPx + 22, roomRightPx - 22, 18f, 14, timeSeconds, 0.0235f);

		// 5★ 顶配：门口花拱门 + 随时间微摆的铜风铃（紧贴门框顶部 Y=746 居中跨越 x=8，不遮挡 (7,11) 迎宾）
		const int archWidth = 88;
		int archLeft = doorTileX * 64 + 32 - archWidth / 2;
		int archTop = doorWallY * 64 - 22;
		DrawFloralArch(b, atlas, px, archLeft, archTop, archWidth, timeSeconds, 0.094f);
	}

	/// <summary>绘制单名顾客头顶纯像素云气泡（品类图标 / 5 秒珊瑚红缺货警示 / 排队 &gt; 3 人金色脉冲沙漏）。</summary>
	public static void DrawCustomerBubble(
		SpriteBatch b,
		Vector2 worldPixelPos,
		string wantGroup,
		bool isStockout,
		int stockoutTicksLeft,
		bool showQueueHourglass,
		double timeSeconds)
	{
		if (b == null || !Context.IsWorldReady || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		bool hasCloud = isStockout || !string.IsNullOrWhiteSpace(wantGroup);
		if (!hasCloud && !showQueueHourglass)
		{
			return;
		}

		// 视野外快速剔除
		Vector2 screenCenter = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldPixelPos.X + 32f, worldPixelPos.Y - 64f));
		if (screenCenter.X < -120f || screenCenter.Y < -140f
			|| screenCenter.X > Game1.viewport.Width + 120f || screenCenter.Y > Game1.viewport.Height + 140f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		float bob = MathF.Sin((float)(timeSeconds * 3.6 + worldPixelPos.X * 0.03)) * 2.5f;
		float shakeX = 0f;
		float bubbleAlpha = 1f;
		if (isStockout && stockoutTicksLeft > 0)
		{
			if (stockoutTicksLeft < 20)
			{
				bubbleAlpha = Math.Clamp(stockoutTicksLeft / 20f, 0.25f, 1f);
			}
			if (stockoutTicksLeft > 275)
			{
				shakeX = MathF.Sin((float)(timeSeconds * 36.0)) * 2f;
			}
		}

		// 排队密集纵/横队形采用更紧凑云气泡并做确定性水平错位，避免遮挡前排人脸或与相邻列沙漏相撞
		int tileX = (int)MathF.Round(worldPixelPos.X / 64f);
		int tileY = (int)MathF.Round(worldPixelPos.Y / 64f);
		float queueStaggerX = showQueueHourglass
			? (((tileY & 1) == 0 ? -8f : 8f) + (tileX <= 2 ? -6f : 6f))
			: 0f;
		float cloudScale = showQueueHourglass ? 1.6f : 2f;
		float offsetY = showQueueHourglass ? 78f : 94f;
		Vector2 cloudCenter = new Vector2(worldPixelPos.X + 32f + shakeX + queueStaggerX, worldPixelPos.Y - offsetY + bob);

		if (hasCloud)
		{
			DrawCategoryCloudBubble(b, cloudCenter, wantGroup, cloudScale, bubbleAlpha, isStockout, 0.986f);
		}

		if (showQueueHourglass)
		{
			float pulse = 0.78f + 0.22f * MathF.Sin((float)(timeSeconds * 5.2 + worldPixelPos.Y * 0.02));
			float hgScale = 1.6f;
			Vector2 hgPos = hasCloud
				? new Vector2(cloudCenter.X + SrcCloud.Width * cloudScale * 0.5f - 8f, cloudCenter.Y - SrcCloud.Height * cloudScale * 0.5f - 6f)
				: new Vector2(worldPixelPos.X + 32f + queueStaggerX - SrcHourglass.Width * hgScale * 0.5f, worldPixelPos.Y - 84f + bob);

			DrawWorldTex(b, atlas, SrcHalo, hgPos + new Vector2(-5f, -4f), 1.6f, SpriteEffects.None, 0.987f, HourglassGlow * (0.45f * pulse));
			DrawWorldTex(b, atlas, SrcHourglass, hgPos, hgScale, SpriteEffects.None, 0.989f, Color.White * (0.88f + 0.12f * pulse));
		}
	}

	/// <summary>绘制纯像素云朵愿望气泡与品类图标（供店内顾客与爆单日门外排队队伍复用，稳态零堆分配）。</summary>
	public static void DrawCategoryCloudBubble(
		SpriteBatch b,
		Vector2 cloudCenterWorld,
		string wantGroup,
		float cloudScale = 1.8f,
		float alpha = 1f,
		bool isStockout = false,
		float layerDepth = 0.986f)
	{
		if (b == null || !Context.IsWorldReady || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (!isStockout && string.IsNullOrWhiteSpace(wantGroup))
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		float cw = SrcCloud.Width * cloudScale;
		float ch = SrcCloud.Height * cloudScale;
		Vector2 cloudTopLeft = new Vector2(cloudCenterWorld.X - cw * 0.5f, cloudCenterWorld.Y - ch * 0.5f);
		Rectangle cloudSrc = isStockout ? SrcCloudStockout : SrcCloud;
		DrawWorldTex(b, atlas, cloudSrc, cloudTopLeft, cloudScale, SpriteEffects.None, layerDepth, Color.White * alpha);

		Vector2 contentCenter = new Vector2(cloudCenterWorld.X, cloudCenterWorld.Y - 3f * cloudScale);
		float iconDepth = Math.Min(0.999f, layerDepth + 0.002f);
		if (isStockout)
		{
			float iconScale = cloudScale < 1.8f ? 1.45f : 1.7f;
			Vector2 iconPos = new Vector2(
				contentCenter.X - SrcStockout.Width * iconScale * 0.5f,
				contentCenter.Y - SrcStockout.Height * iconScale * 0.5f);
			DrawWorldTex(b, atlas, SrcStockout, iconPos, iconScale, SpriteEffects.None, iconDepth, Color.White * alpha);
		}
		else
		{
			DrawGroupIconInBubble(b, atlas, wantGroup, contentCenter, alpha, cloudScale, iconDepth);
		}
	}

	/// <summary>批量绘制全部顾客头顶视觉气泡（零堆分配索引遍历）。</summary>
	public static void DrawCustomerBubbles(SpriteBatch b, IReadOnlyList<CustomerBubbleData>? customers, double timeSeconds)
	{
		if (b == null || customers == null || customers.Count == 0)
		{
			return;
		}
		for (int i = 0; i < customers.Count; i++)
		{
			CustomerBubbleData c = customers[i];
			DrawCustomerBubble(b, c.WorldPixelPos, c.WantGroup, c.IsStockout, c.StockoutTicksLeft, c.ShowQueueHourglass, timeSeconds);
		}
	}

	private static void DrawGroupIconInBubble(SpriteBatch b, Texture2D atlas, string wantGroup, Vector2 centerWorld, float alpha, float cloudScale, float iconDepth = 0.988f)
	{
		if (TryGetGroupIcon(wantGroup, out Texture2D? tex, out Rectangle src) && tex != null && !tex.IsDisposed)
		{
			float scale = cloudScale < 1.8f ? 1.35f : 1.5f;
			Vector2 pos = new Vector2(centerWorld.X - src.Width * scale * 0.5f, centerWorld.Y - src.Height * scale * 0.5f);
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, pos);
			b.Draw(tex, new Vector2(MathF.Round(screen.X), MathF.Round(screen.Y)), src, Color.White * alpha, 0f, Vector2.Zero, scale, SpriteEffects.None, iconDepth);
			return;
		}

		// 杂货 / 未知品类使用手绘像素购物篮
		float basketScale = cloudScale < 1.8f ? 1.5f : 1.8f;
		Vector2 bPos = new Vector2(centerWorld.X - SrcBasket.Width * basketScale * 0.5f, centerWorld.Y - SrcBasket.Height * basketScale * 0.5f);
		DrawWorldTex(b, atlas, SrcBasket, bPos, basketScale, SpriteEffects.None, iconDepth, Color.White * alpha);
	}

	private static bool TryGetGroupIcon(string wantGroup, out Texture2D? tex, out Rectangle src)
	{
		tex = null;
		src = Rectangle.Empty;
		if (string.IsNullOrWhiteSpace(wantGroup) || !GroupItemIds.TryGetValue(wantGroup, out string? qid))
		{
			return false;
		}

		if (CachedGroupIcons.TryGetValue(wantGroup, out var cached))
		{
			tex = cached.Data.GetTexture();
			if (tex != null && !tex.IsDisposed)
			{
				src = cached.Src;
				return true;
			}
		}

		ParsedItemData data = ItemRegistry.GetDataOrErrorItem(qid);
		Texture2D resolved = data.GetTexture();
		if (resolved == null || resolved.IsDisposed)
		{
			return false;
		}
		Rectangle r = data.GetSourceRect();
		CachedGroupIcons[wantGroup] = (data, r);
		tex = resolved;
		src = r;
		return true;
	}

	private static void DrawBuntingSpan(SpriteBatch b, Texture2D atlas, Texture2D px, int xStart, int xEnd, float topY, int count, float depth)
	{
		if (xEnd <= xStart || count <= 0)
		{
			return;
		}
		int span = xEnd - xStart;
		// 细绳微垂像素段（dip=7f，紧致彩旗避免下压至 3★ 匾额）
		for (int s = 0; s < count; s++)
		{
			float t0 = s / (float)count;
			float t1 = (s + 1) / (float)count;
			float x0 = xStart + span * t0;
			float x1 = xStart + span * t1;
			float y0 = topY + MathF.Sin(t0 * MathF.PI) * 7f;
			float y1 = topY + MathF.Sin(t1 * MathF.PI) * 7f;
			int midX = (int)((x0 + x1) * 0.5f);
			int midY = (int)((y0 + y1) * 0.5f);
			DrawWorldRect(b, px, new Rectangle((int)x0, (int)y0, Math.Max(2, (int)(x1 - x0)), 2), CordColor, depth);
			Color tint = BuntingPalette[s % BuntingPalette.Length];
			DrawWorldTex(b, atlas, SrcPennant, new Vector2(midX - 7.5f, midY), 1.5f, SpriteEffects.None, depth + 0.0005f, tint);
		}
	}

	private static void DrawTungstenStringLights(SpriteBatch b, Texture2D atlas, Texture2D px, int xStart, int xEnd, float baseY, int bulbs, double timeSeconds, float depth)
	{
		if (xEnd <= xStart || bulbs <= 1)
		{
			return;
		}
		int span = xEnd - xStart;
		const int arcs = 4;
		for (int i = 0; i < bulbs; i++)
		{
			float t = i / (float)(bulbs - 1);
			float x = xStart + span * t;
			float arcPhase = (t * arcs) % 1f;
			float dip = MathF.Sin(arcPhase * MathF.PI) * 5f;
			float y = baseY + dip;

			if (i < bulbs - 1)
			{
				float nt = (i + 1) / (float)(bulbs - 1);
				float nx = xStart + span * nt;
				float ny = baseY + MathF.Sin(((nt * arcs) % 1f) * MathF.PI) * 5f;
				int segW = Math.Max(2, (int)(nx - x));
				DrawWorldRect(b, px, new Rectangle((int)x, (int)((y + ny) * 0.5f), segW, 2), CordColor, depth);
			}

			float twinkle = 0.72f + 0.28f * MathF.Cos((float)(timeSeconds * 2.4 + i * 1.15));
			DrawWorldTex(b, atlas, SrcHalo, new Vector2(x - 14f, y - 8f), 1.8f, SpriteEffects.None, depth + 0.0003f, WarmGlow * (0.42f * twinkle));
			DrawWorldTex(b, atlas, SrcBulb, new Vector2(x - 4.5f, y - 1f), 1.25f, SpriteEffects.None, depth + 0.0006f, Color.White * (0.85f + 0.15f * twinkle));
		}
	}

	private static void DrawFloralArch(SpriteBatch b, Texture2D atlas, Texture2D px, int archLeft, int archTop, int archW, double timeSeconds, float depth)
	{
		// 木拱顶梁
		DrawWorldRect(b, px, new Rectangle(archLeft, archTop + 6, archW, 10), OakDark, depth);
		DrawWorldRect(b, px, new Rectangle(archLeft + 2, archTop + 8, archW - 4, 6), OakMid, depth + 0.0002f);

		// 两侧支撑短托
		DrawWorldTex(b, atlas, SrcBracket, new Vector2(archLeft, archTop + 14), 2f, SpriteEffects.None, depth + 0.0001f);
		DrawWorldTex(b, atlas, SrcBracket, new Vector2(archLeft + archW - 24, archTop + 14), 2f, SpriteEffects.FlipHorizontally, depth + 0.0001f);

		// 3 段花藤装饰
		for (int i = 0; i < 3; i++)
		{
			DrawWorldTex(b, atlas, SrcVine, new Vector2(archLeft + 2 + i * 26, archTop - 2), 2f, i % 2 == 1 ? SpriteEffects.FlipHorizontally : SpriteEffects.None, depth + 0.0004f);
		}

		// 拱门 4 颗小暖灯
		for (int i = 0; i < 4; i++)
		{
			float lx = archLeft + 14 + i * 20;
			float ly = archTop + 16;
			float twinkle = 0.75f + 0.25f * MathF.Cos((float)(timeSeconds * 2.8 + i * 1.4));
			DrawWorldTex(b, atlas, SrcHalo, new Vector2(lx - 10f, ly - 6f), 1.8f, SpriteEffects.None, depth + 0.0005f, WarmGlow * (0.40f * twinkle));
			DrawWorldTex(b, atlas, SrcBulb, new Vector2(lx - 4f, ly), 1.6f, SpriteEffects.None, depth + 0.0007f);
		}

		// 铜风铃（右侧门柱上方垂下，远离左侧迎宾位，按正弦相位轻摆）
		float sway = MathF.Sin((float)(timeSeconds * 1.9)) * 0.14f;
		Vector2 chimePivotWorld = new Vector2(archLeft + archW - 10, archTop + 18);
		Vector2 chimeScreen = Game1.GlobalToLocal(Game1.viewport, chimePivotWorld);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(chimeScreen.X), MathF.Round(chimeScreen.Y)),
			SrcWindchime,
			Color.White,
			sway,
			new Vector2(5f, 1f),
			2f,
			SpriteEffects.None,
			depth + 0.0009f);
	}

	private static void DrawWorldTex(SpriteBatch b, Texture2D tex, Rectangle src, Vector2 worldPos, float scale, SpriteEffects fx, float depth, Color? tint = null)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		b.Draw(
			tex,
			new Vector2(MathF.Round(screen.X), MathF.Round(screen.Y)),
			src,
			tint ?? Color.White,
			0f,
			Vector2.Zero,
			scale,
			fx,
			depth);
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

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd))
		{
			return _atlas;
		}
		_atlas?.Dispose();
		_atlasPixels ??= BuildAtlasPixels();
		Texture2D tex = new Texture2D(gd, AtlasW, AtlasH);
		tex.SetData(_atlasPixels);
		_atlas = tex;
		_atlasDevice = gd;
		return tex;
	}

	private static Color[] BuildAtlasPixels()
	{
		Color[] px = new Color[AtlasW * AtlasH];
		var wood = new Dictionary<char, Color>
		{
			['d'] = OakDark,
			['m'] = OakMid,
			['l'] = OakLight,
			['g'] = BrassGold,
			['y'] = new Color(255, 238, 152),
			['w'] = new Color(255, 250, 232),
			['k'] = new Color(54, 34, 22),
			['v'] = new Color(72, 128, 48),
			['p'] = new Color(132, 194, 78),
			['c'] = new Color(184, 96, 52),
			['r'] = new Color(224, 86, 86),
			['b'] = new Color(246, 178, 196),
			['s'] = new Color(226, 214, 186),
			['a'] = new Color(255, 202, 86),
			['o'] = new Color(230, 124, 48)
		};

		// 木工角托 (0, 0, 12, 12)
		Blit(px, 0, 0, wood,
			"dddddddddddd",
			"dlllllllllll",
			"dmmgmmmmmmmd",
			"dmmmmmmdddd.",
			"dmmmdmdd....",
			"dmmddd......",
			"dmmdd.......",
			"dmmd........",
			"dmd.........",
			"dgd.........",
			"ddd.........",
			"............");

		// 门柱木饰 (12, 0, 8, 16)
		Blit(px, 12, 0, wood,
			"dddddddd",
			"dllmmmmd",
			"dmggggmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmlmmmmd",
			"dmggggmd",
			"dmmlllmd",
			"dddddddd",
			"........");

		// 暖壁灯 (20, 0, 8, 12)
		Blit(px, 20, 0, wood,
			"........",
			"dd......",
			"dmdd....",
			"d..ddd..",
			"d.dwywd.",
			"d.dwaad.",
			"dddaaadd",
			"...ddd..",
			"....d...",
			"........",
			"........",
			"........");

		// 挂墙花盆 (28, 0, 12, 14)
		Blit(px, 28, 0, wood,
			"....dddd....",
			"..dpvppvpd..",
			".dpvvppvvpd.",
			"..dvpvvpvd..",
			"..dddddddd..",
			"..dccccccd..",
			"...dccdcd...",
			"...dccccd...",
			"....dddd....",
			"..dv....vd..",
			"..p......p..",
			"............",
			"............",
			"............");

		// 三角旗（白底可染色） (40, 0, 10, 12)
		Blit(px, 40, 0, new Dictionary<char, Color>
		{
			['d'] = new Color(96, 68, 48),
			['w'] = Color.White,
			['s'] = new Color(216, 212, 204)
		},
			"dddddddddd",
			"dwwwwwwwwd",
			"dwwwwwwwsd",
			".dwwwwssd.",
			".dwwwwsd..",
			"..dwwwd...",
			"..dwwsd...",
			"...dwd....",
			"...dsd....",
			"....d.....",
			"..........",
			"..........");

		// 钨丝灯泡 (50, 0, 7, 9)
		Blit(px, 50, 0, wood,
			"..ddd..",
			"..dgd..",
			".daaad.",
			"dawwwad",
			"dayyyad",
			"daaaaad",
			".daaadd",
			"..ddd..",
			".......");

		// 铜风铃 (57, 0, 10, 18)
		Blit(px, 57, 0, wood,
			"...dddd...",
			"..dggggd..",
			".dmmllmm..",
			".dddddddd.",
			".d.g.g.g..",
			".d.y.y.y..",
			"...g.g.g..",
			"...y.y.y..",
			"...g.g.g..",
			"...d.d.d..",
			"....d.....",
			"...drd....",
			"...dwd....",
			"...drd....",
			"...ddd....",
			"..........",
			"..........",
			"..........");

		// 金色脉冲沙漏 (67, 0, 10, 12)
		Blit(px, 67, 0, wood,
			"dddddddddd",
			"dmmmmmmmmd",
			".dyyyyyyd.",
			".dgyyggyd.",
			"..dgyygd..",
			"...dyyd...",
			"...dyyd...",
			"..dgyygd..",
			".dggyyggd.",
			".dyyyyyyd.",
			"dmmmmmmmmd",
			"dddddddddd");

		// 杂货小竹篮 (77, 0, 12, 12)
		Blit(px, 77, 0, wood,
			"...dddddd...",
			"..dmmmmmm...",
			".dm......md.",
			"dddddddddddd",
			"dllmmmmmmlld",
			"dmlmlmlmlmmd",
			"dmmmmmmmmmmd",
			"dmlmlmlmlmmd",
			".dmmmmmmmmd.",
			".dddddddddd.",
			"............",
			"............");

		// 缺货醒目珊瑚红叹号徽章 (89, 0, 14, 14) — 纯白云底上高对比度 #E4483A 珊瑚红感叹号
		Blit(px, 89, 0, new Dictionary<char, Color>
		{
			['e'] = new Color(176, 36, 28),
			['r'] = new Color(228, 72, 58),
			['h'] = new Color(255, 138, 122)
		},
			".....eeee.....",
			"....errrre....",
			"....erhhre....",
			"....errrre....",
			"....errrre....",
			".....erre.....",
			".....erre.....",
			".....eeee.....",
			"..............",
			".....eeee.....",
			"....erhhre....",
			"....errrre....",
			".....eeee.....",
			"..............");

		// 木雕店徽匾额 (0, 18, 28, 16)
		Blit(px, 0, 18, wood,
			"..dddddddddddddddddddddddd..",
			".dmmmmmmmmmmmmmmmmmmmmmmmmd.",
			"dgllllllllllllllllllllllllgd",
			"dlmmddddddddddddddddddddmmld",
			"dlmdssssssssssssssssssssdmld",
			"dlmdsssssssppppsssssssssdmld",
			"dlmdsssssspyyypsssssssssdmld",
			"dlmdsssssspyyypsssssssssdmld",
			"dlmdsssssssvpvssssssssssdmld",
			"dlmdssssssssvsssssssssssdmld",
			"dlmdssssssssssssssssssssdmld",
			"dlmmddddddddddddddddddddmmld",
			"dgmmmmmmmmmmmmmmmmmmmmmmmmgd",
			".dddddddddddddddddddddddddd.",
			"............................",
			"............................");

		// 花拱门藤蔓段 (28, 18, 16, 10)
		Blit(px, 28, 18, wood,
			"..vv...pp...vv..",
			".vppv.prrp.vppv.",
			"vvppvvpbbpvvppvv",
			".vpvvvppppvvvpv.",
			"pyyppvvvvvvppbbp",
			"pwwp..vvpp..pbbp",
			".pp....vpv...pp.",
			"........p.......",
			"................",
			"................");

		// 柔和圆形光晕 (44, 18, 16, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 16; x++)
			{
				float dx = (x + 0.5f - 8f) / 8f;
				float dy = (y + 0.5f - 8f) / 8f;
				float d = MathF.Sqrt(dx * dx + dy * dy);
				if (d < 1f)
				{
					float a = MathF.Pow(1f - d, 1.8f);
					px[(18 + y) * AtlasW + 44 + x] = Color.White * a;
				}
			}
		}

		// 白底暖棕像素云气泡 (0, 36, 28, 24)
		BuildCloudBubble(px, 0, 36, new Color(84, 46, 26), new Color(236, 224, 202), new Color(255, 252, 244), thickOutline: false);

		// 缺货加粗 2px 珊瑚红 (#E4483A) 描边白底像素云气泡 (28, 36, 28, 24)
		BuildCloudBubble(px, 28, 36, new Color(228, 72, 58), new Color(248, 226, 222), Color.White, thickOutline: true);

		return px;
	}

	private static void BuildCloudBubble(Color[] dest, int ox, int oy, Color border, Color shade, Color fill, bool thickOutline)
	{
		string[] shape = thickOutline
			? new[]
			{
				"......dddddd....dddddd......",
				"....dddddddddddddddddddd....",
				"...ddddffffffffffffffdddd...",
				"..dddffffffffffffffffffddd..",
				".dddffffffffffffffffffffddd.",
				".ddffffffffffffffffffffffdd.",
				"dddffffffffffffffffffffffddd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"ddffffffffffffffffffffffffdd",
				"dddffffffffffffffffffffffddd",
				".ddssssssssssssssssssssssdd.",
				".dddddddddddddddddddddddddd.",
				"..ddddddddddd..ddddddddddd..",
				"............dddd............",
				"............dffd............",
				"............dddd............",
				".............dd.............",
				".............dd.............",
				"............................",
			}
			: new[]
			{
				"......dddddd....dddddd......",
				"....ddffffffddddffffffdd....",
				"...dffffffffffffffffffffd...",
				"..dffffffffffffffffffffffd..",
				".dffffffffffffffffffffffffd.",
				".dffffffffffffffffffffffffd.",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				"dffffffffffffffffffffffffffd",
				".dssssssssssssssssssssssssd.",
				".dssssssssssssssssssssssssd.",
				"..ddddddddddd..ddddddddddd..",
				"............dffd............",
				"............dssd............",
				".............dd.............",
				"............dffd............",
				".............dd.............",
				"............................",
			};
		for (int y = 0; y < shape.Length; y++)
		{
			string row = shape[y];
			for (int x = 0; x < row.Length; x++)
			{
				Color c = row[x] switch
				{
					'd' => border,
					's' => shade,
					'f' => fill,
					_ => Color.Transparent
				};
				if (c.A > 0)
				{
					dest[(oy + y) * AtlasW + ox + x] = c;
				}
			}
		}
	}

	private static void Blit(Color[] dest, int ox, int oy, Dictionary<char, Color> palette, params string[] rows)
	{
		for (int y = 0; y < rows.Length; y++)
		{
			string row = rows[y];
			for (int x = 0; x < row.Length; x++)
			{
				if (palette.TryGetValue(row[x], out Color c))
				{
					dest[(oy + y) * AtlasW + ox + x] = c;
				}
			}
		}
	}
}
