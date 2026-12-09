using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Theme;

/// <summary>窗口上的小装饰：铜角、藤蔓、当季的花、木框上打盹的猫，还有飘落的花瓣或雪。</summary>
internal static class FrameDecor
{
	private static readonly Dictionary<char, Color> Ink = new Dictionary<char, Color>
	{
		['k'] = new Color(62, 34, 18), ['b'] = new Color(190, 136, 58), ['B'] = new Color(240, 200, 110), ['d'] = new Color(120, 78, 30),
		['g'] = new Color(92, 148, 44), ['G'] = new Color(140, 192, 66), ['D'] = new Color(52, 100, 34),
		['p'] = new Color(240, 140, 170), ['P'] = new Color(255, 196, 212), ['y'] = new Color(250, 214, 80), ['o'] = new Color(232, 132, 48), ['O'] = new Color(248, 178, 76), ['r'] = new Color(190, 72, 44),
		['w'] = new Color(244, 248, 255), ['s'] = new Color(180, 208, 236), ['c'] = new Color(226, 150, 74), ['C'] = new Color(246, 196, 120), ['n'] = new Color(240, 130, 130)
	};

	private static readonly PixelArt Corner = PixelArt.Of(Ink, "kkkkkkkkkk", "kBBBBBBBbk", "kBbbbbbbdk", "kBbkkbdkk.", "kBbkBdk...", "kBbbdk....", "kBbdk.....", "kBdk......", "kbk.......", "kk........");

	private static readonly PixelArt Vine = PixelArt.Of(Ink, "..DD............", ".DGGD....DD.....", ".DgGGD..DGGD....", "..DggGDDGggD....", "...DDgggDDD..DD.", "......gggD..DGGD", "....DDDgggDDGggD", "...DGGDDggggDDD.", "...DgGgDDgggD...", "....DDD..Dggg...", "..........ggD...", "...DD....Dgg....", "..DGGD..DggD....", "..DgGGDDggD.....", "...DDggggD......", ".....DDDD.......");

	private static readonly PixelArt Blossom = PixelArt.Of(Ink, "..pp.pp..", ".pPPpPPp.", ".pPPPPPp.", "..pPyPp..", ".pPPPPPp.", ".pPPpPPp.", "..pp.pp..");

	private static readonly PixelArt Sunflower = PixelArt.Of(Ink, "..y.y.y..", ".yyyyyyy.", "yyyddyyyy", ".yddddyy.", "yyyddyyyy", ".yyyyyyy.", "..y.y.y..");

	private static readonly PixelArt Maple = PixelArt.Of(Ink, "....r....", ".r.rOr.r.", ".rOOOOOr.", "rOOoOoOOr", ".rOOoOOr.", "..rOoOr..", "....d....", "....d....");

	private static readonly PixelArt Snow = PixelArt.Of(Ink, "....s....", ".s..w..s.", "..s.w.s..", "...sws...", "swwwwwwws", "...sws...", "..s.w.s..", ".s..w..s.", "....s....");

	private static readonly PixelArt Cat = PixelArt.Of(Ink, "k...k...........", "kCkkCk..........", "kCCCCk...kkkkk..", "kkCCkCkkkCCCCCk.", "kCCCCCCCCcCCCCCk", "kCnCCcCCCCcCCCkk", ".kkCCCcCCCCcCCkC", "...kkkkkkkkkkk.k");


	private static readonly (int X, int Y, int W, int H)[] KnotCells =
	{
		(0, 0, 40, 4), (0, 0, 4, 40), (8, 8, 20, 4), (8, 8, 4, 20), (16, 16, 8, 8), (32, 8, 4, 12), (8, 32, 12, 4)
	};

	private static readonly (int Dx, int Dy, bool FromRight, bool FromBottom, float Phase, float Speed, bool Large)[] StarMotes =
	{
		(22, 10, false, false, 0.2f, 2.1f, true),
		(54, 12, false, false, 1.4f, 1.7f, false),
		(96, 8, false, false, 2.8f, 2.4f, false),
		(70, 11, false, true, 4.1f, 1.9f, false),
		(26, 10, true, false, 0.9f, 2.3f, true),
		(62, 13, true, false, 2.2f, 1.6f, false),
		(108, 9, true, false, 3.7f, 2.0f, false),
		(148, 11, true, false, 5.0f, 1.8f, false),
		(24, 12, false, true, 1.7f, 1.5f, false),
		(26, 12, true, true, 3.3f, 2.2f, false)
	};

	private static int CurrentSeasonIndex() => Game1.currentSeason switch
	{
		"summer" => 1,
		"fall" => 2,
		"winter" => 3,
		_ => 0
	};

	private static PixelArt Flower => FlowerForSeason(CurrentSeasonIndex());

	private static PixelArt FlowerForSeason(int season) => (season & 3) switch
	{
		1 => Sunflower,
		2 => Maple,
		3 => Snow,
		_ => Blossom
	};

	/// <summary>游戏物品图里的编号：星之果实、五彩碎片、防风草、钻石、向日葵、河豚。</summary>
	private static readonly int[] Keepsakes = { 434, 74, 24, 72, 421, 128 };

	/// <summary>当季作物：春防风草、夏甜瓜、秋南瓜、冬水晶果。</summary>
	public static void SeasonCrop(SpriteBatch b, int x, int y, int size) => Item(b, Game1.currentSeason switch { "summer" => 254, "fall" => 276, "winter" => 414, _ => 24 }, x, y, size);

	/// <summary>金币小图标。</summary>
	public static void Coin(SpriteBatch b, int x, int y, int scale) => b.Draw(Game1.mouseCursors, new Rectangle(x, y, 9 * scale, 10 * scale), new Rectangle(193, 373, 9, 10), Color.White);

	/// <summary>小窗口的装饰：四角铜片，左下一枝藤蔓开着当季的花。</summary>
	public static void DrawSmall(SpriteBatch b, Rectangle outer)
	{
		Corner.Draw(b, outer.X + 4, outer.Y + 4, 3);
		Corner.Draw(b, outer.Right - 34, outer.Y + 4, 3, flipX: true);
		Corner.Draw(b, outer.X + 4, outer.Bottom - 34, 3, flipY: true);
		Corner.Draw(b, outer.Right - 34, outer.Bottom - 34, 3, flipX: true, flipY: true);
		Vine.Draw(b, outer.X - 8, outer.Bottom - 50, 3, flipY: true);
		Flower.Draw(b, outer.X + 12, outer.Bottom - 54, 3);
		Item(b, Keepsakes[0], outer.Right - 26, outer.Y - 12, 32);
	}

	/// <summary>显示器边上的小摆设：按当前皮肤匹配边框材质，严格贴合外框 18px 边框带（不侵入屏幕纸面区）。</summary>
	public static void DrawMonitorDecor(SpriteBatch b, Rectangle outer)
	{
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
		int season = CurrentSeasonIndex();
		string skin = Hearth.CurrentSkin;
		DrawSkinAccentFrameCore(b, outer, skin, season, t, compact: true, monitorBezel: true);
		Cat.Draw(b, outer.X + 90, outer.Y - 18 + (Math.Sin(t * 1.6) > 0.3 ? 0 : 2), 4);
		if (skin == "cottage")
		{
			for (int i = 0; i < 3; i++)
			{
				Item(b, Keepsakes[i], outer.Center.X + 60 + i * 36, outer.Bottom - 26, 24, (float)Math.Sin(t * 1.4 + i) * 1.5f);
			}
		}
	}

	public static void Item(SpriteBatch b, int id, int x, int y, int size, float bob = 0f)
	{
		Rectangle source = Game1.getSourceRectForStandardTileSheet(Game1.objectSpriteSheet, id, 16, 16);
		b.Draw(Game1.objectSpriteSheet, new Rectangle(x, y + (int)bob, size, size), source, Color.White);
	}

	/// <summary>神秘的符文圆环：两道虚线圈、八个符号、当中一颗星。很淡，只当纸上的底纹。</summary>
	public static void RuneCircle(SpriteBatch b, Vector2 c, float radius, Color ink, float spin = 0f, bool heart = true)
	{
		for (int ring = 0; ring < 2; ring++)
		{
			float r = radius * (ring == 0 ? 1f : 0.72f);
			int dots = (int)(r * 0.8f);
			for (int i = 0; i < dots; i += 2)
			{
				double a = i * Math.PI * 2 / dots + spin * (ring == 0 ? 1 : -1);
				Hearth.Fill(b, new Rectangle((int)(c.X + Math.Cos(a) * r), (int)(c.Y + Math.Sin(a) * r), 4, 4), ink);
			}
		}
		for (int i = 0; i < 8; i++)
		{
			double a = i * Math.PI / 4 + spin;
			Vector2 at = c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * radius * 0.86f;
			Hearth.Fill(b, new Rectangle((int)at.X - 2, (int)at.Y - 8, 4, 16), ink);
			Hearth.Fill(b, new Rectangle((int)at.X - 6, (int)at.Y + (i % 2 == 0 ? -8 : 4), 12, 4), ink);
		}
		for (int i = 0; heart && i < 8; i++)
		{
			double a = i * Math.PI / 4 - spin;
			Vector2 from = c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * radius * (i % 2 == 0 ? 0.2f : 0.28f);
			Vector2 to = c + new Vector2((float)Math.Cos(a), (float)Math.Sin(a)) * radius * (i % 2 == 0 ? 0.56f : 0.42f);
			Hearth.Line(b, from, to, ink, 4f);
		}
		if (heart)
		{
			Hearth.Fill(b, new Rectangle((int)c.X - 8, (int)c.Y - 4, 16, 8), ink);
			Hearth.Fill(b, new Rectangle((int)c.X - 4, (int)c.Y - 8, 8, 16), ink);
		}
	}

	/// <summary>四角的结绳纹，用在纸面四周。</summary>
	public static void KnotCorner(SpriteBatch b, int x, int y, int dirX, int dirY, Color ink)
	{
		for (int i = 0; i < KnotCells.Length; i++)
		{
			(int cx, int cy, int cw, int ch) = KnotCells[i];
			int px = dirX > 0 ? x + cx : x - cx - cw;
			int py = dirY > 0 ? y + cy : y - cy - ch;
			Hearth.Fill(b, new Rectangle(px, py, cw, ch), ink);
		}
	}

	/// <summary>纸面底纹：非精简模式下右下角画转动的符文，四角结绳纹。画在内容下面。</summary>
	public static void PaperMarks(SpriteBatch b, Rectangle page) => PaperMarks(b, page, compact: false);

	/// <summary>纸面底纹：compact 为 true 时省略占画面大面积的右下角符文圆环，仅保留轻量角纹。</summary>
	public static void PaperMarks(SpriteBatch b, Rectangle page, bool compact)
	{
		Color ink = Hearth.Sapling * (compact ? 0.14f : 0.2f);
		if (!compact)
		{
			double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
			RuneCircle(b, new Vector2(page.Right - 150, page.Bottom - 150), 118f, ink, (float)(t * 0.05));
		}
		KnotCorner(b, page.X + 10, page.Y + 10, 1, 1, ink);
		KnotCorner(b, page.Right - 10, page.Y + 10, -1, 1, ink);
		KnotCorner(b, page.X + 10, page.Bottom - 10, 1, -1, ink);
		KnotCorner(b, page.Right - 10, page.Bottom - 10, -1, -1, ink);
	}

	public static void DrawFrame(SpriteBatch b, Rectangle outer) =>
		DrawFrame(b, outer, CurrentSeasonIndex(), Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0, compact: false);

	public static void DrawFrame(SpriteBatch b, Rectangle outer, int season, double elapsedSeconds, bool compact = false)
	{
		string skin = Hearth.CurrentSkin;
		DrawSkinAccentFrame(b, outer, skin, season, elapsedSeconds, compact);
		if (compact)
		{
			return;
		}
		PixelArt seasonalFlower = FlowerForSeason(season);
		if (skin == "cottage")
		{
			Vine.Draw(b, outer.X - 10, outer.Bottom - 74, 4, flipY: true);
			Vine.Draw(b, outer.Right - 44, outer.Bottom - 120, 3, flipX: true);
			Vine.Draw(b, outer.X + 46, outer.Bottom - 40, 3);
			seasonalFlower.Draw(b, outer.X + 18, outer.Bottom - 76, 4);
			seasonalFlower.Draw(b, outer.X + 92, outer.Bottom - 34, 3);
			seasonalFlower.Draw(b, outer.Right - 34, outer.Bottom - 136, 3);
			seasonalFlower.Draw(b, outer.Right - 150, outer.Bottom - 20, 3);
		}
		else if (skin == "forest")
		{
			seasonalFlower.Draw(b, outer.X + 18, outer.Bottom - 76, 4);
			seasonalFlower.Draw(b, outer.Right - 34, outer.Bottom - 136, 3);
			seasonalFlower.Draw(b, outer.Right - 150, outer.Bottom - 20, 3);
		}
		// 下边框上摆一排小物件，慢慢上下浮动（compact 模式已提前返回隐藏）。
		int step = Math.Max(64, outer.Width / (Keepsakes.Length + 3));
		for (int i = 0; i < Keepsakes.Length; i++)
		{
			Item(b, Keepsakes[i], outer.X + step * (i + 2) - 16, outer.Bottom - 26, 32, (float)Math.Sin(elapsedSeconds * 1.4 + i) * 2f);
		}
		Cat.Draw(b, outer.X + 150, outer.Y - 18 + (Math.Sin(elapsedSeconds * 1.6) > 0.3 ? 0 : 2), 4);
	}

	/// <summary>按皮肤绘制深化材质边框装饰（零堆分配）：木屋黄铜铆钉、森林翠绿磨砂角釉与藤蔓、星夜银白细线与微闪星尘。</summary>
	public static void DrawSkinAccentFrame(SpriteBatch b, Rectangle outer, string skin, int season, double elapsedSeconds, bool compact = false) =>
		DrawSkinAccentFrameCore(b, outer, skin, season, elapsedSeconds, compact, monitorBezel: false);

	private static void DrawSkinAccentFrameCore(SpriteBatch b, Rectangle outer, string skin, int season, double elapsedSeconds, bool compact, bool monitorBezel)
	{
		if (outer.Width < 48 || outer.Height < 48)
		{
			return;
		}
		if (string.Equals(skin, "forest", StringComparison.OrdinalIgnoreCase))
		{
			DrawForestFrame(b, outer, season, compact, monitorBezel);
			return;
		}
		if (string.Equals(skin, "starry", StringComparison.OrdinalIgnoreCase))
		{
			DrawStarryFrame(b, outer, elapsedSeconds, compact, monitorBezel);
			return;
		}
		DrawCottageFrame(b, outer, elapsedSeconds, compact, monitorBezel);
	}

	private static void DrawCottageFrame(SpriteBatch b, Rectangle outer, double elapsedSeconds, bool compact, bool monitorBezel)
	{
		// 木条轨道上沿暖色光泽与下沿阴影
		int railW = Math.Max(0, outer.Width - 68);
		if (railW > 0)
		{
			Hearth.Fill(b, new Rectangle(outer.X + 34, outer.Y + 6, railW, 2), new Color(246, 214, 150) * 0.34f);
			Hearth.Fill(b, new Rectangle(outer.X + 34, outer.Bottom - 8, railW, 2), new Color(176, 114, 52) * 0.32f);
		}
		int cornerScale = monitorBezel ? 2 : compact ? 3 : 4;
		int cornerInset = monitorBezel ? 2 : 4;
		int cornerSpan = 10 * cornerScale;
		Corner.Draw(b, outer.X + cornerInset, outer.Y + cornerInset, cornerScale);
		Corner.Draw(b, outer.Right - cornerInset - cornerSpan, outer.Y + cornerInset, cornerScale, flipX: true);
		Corner.Draw(b, outer.X + cornerInset, outer.Bottom - cornerInset - cornerSpan, cornerScale, flipY: true);
		Corner.Draw(b, outer.Right - cornerInset - cornerSpan, outer.Bottom - cornerInset - cornerSpan, cornerScale, flipX: true, flipY: true);
		// 手工黄铜铆钉（四角各 2 枚 + 宽框顶/底中段铆钉）
		DrawBrassRivet(b, outer.X + 10, outer.Y + 10, elapsedSeconds, 0);
		DrawBrassRivet(b, outer.X + 26, outer.Y + 10, elapsedSeconds, 1);
		DrawBrassRivet(b, outer.Right - 16, outer.Y + 10, elapsedSeconds, 2);
		DrawBrassRivet(b, outer.Right - 32, outer.Y + 10, elapsedSeconds, 3);
		DrawBrassRivet(b, outer.X + 10, outer.Bottom - 16, elapsedSeconds, 4);
		DrawBrassRivet(b, outer.X + 26, outer.Bottom - 16, elapsedSeconds, 5);
		DrawBrassRivet(b, outer.Right - 16, outer.Bottom - 16, elapsedSeconds, 6);
		DrawBrassRivet(b, outer.Right - 32, outer.Bottom - 16, elapsedSeconds, 7);
		if (!compact && outer.Width >= 560)
		{
			DrawBrassRivet(b, outer.X + outer.Width / 3, outer.Y + 8, elapsedSeconds, 8);
			DrawBrassRivet(b, outer.X + outer.Width * 2 / 3, outer.Y + 8, elapsedSeconds, 9);
		}
	}

	private static void DrawBrassRivet(SpriteBatch b, int x, int y, double elapsedSeconds, int seed)
	{
		float gleam = 0.45f + 0.45f * (0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * 1.9 + seed * 1.15)));
		Hearth.Fill(b, new Rectangle(x, y, 6, 6), new Color(112, 68, 26));
		Hearth.Fill(b, new Rectangle(x + 1, y + 1, 4, 4), new Color(234, 190, 92));
		Hearth.Fill(b, new Rectangle(x + 1, y + 1, 2, 2), Color.White * gleam);
	}

	private static void DrawForestFrame(SpriteBatch b, Rectangle outer, int season, bool compact, bool monitorBezel)
	{
		// 1px 苔藓内框细边（紧贴边框内缘，不侵入正文区）
		Rectangle innerEdge = Hearth.Inflate(outer, -14);
		if (innerEdge.Width > 8 && innerEdge.Height > 8)
		{
			Color mossEdge = new Color(74, 128, 84) * 0.52f;
			Hearth.Fill(b, new Rectangle(innerEdge.X, innerEdge.Y, innerEdge.Width, 2), mossEdge);
			Hearth.Fill(b, new Rectangle(innerEdge.X, innerEdge.Bottom - 2, innerEdge.Width, 2), mossEdge);
			Hearth.Fill(b, new Rectangle(innerEdge.X, innerEdge.Y, 2, innerEdge.Height), mossEdge);
			Hearth.Fill(b, new Rectangle(innerEdge.Right - 2, innerEdge.Y, 2, innerEdge.Height), mossEdge);
		}
		// 四角翠绿磨砂内角釉（仅贴合四角外框 16px 边缘带）
		DrawFrostedCornerGlaze(b, outer.X + 4, outer.Y + 4, 1, 1);
		DrawFrostedCornerGlaze(b, outer.Right - 4, outer.Y + 4, -1, 1);
		DrawFrostedCornerGlaze(b, outer.X + 4, outer.Bottom - 4, 1, -1);
		DrawFrostedCornerGlaze(b, outer.Right - 4, outer.Bottom - 4, -1, -1);
		if (monitorBezel)
		{
			// 显示器模式：紧凑藤蔓与花朵严格落在外框 18px 边缘带及下边框，绝不侵入屏幕纸面区
			Vine.Draw(b, outer.X - 14, outer.Y - 14, 2);
			Vine.Draw(b, outer.Right - 18, outer.Y - 14, 2, flipX: true);
			Vine.Draw(b, outer.X - 8, outer.Bottom - 30, 2, flipY: true);
			Vine.Draw(b, outer.Right - 24, outer.Bottom - 30, 2, flipX: true, flipY: true);
			PixelArt seasonalFlower = FlowerForSeason(season);
			seasonalFlower.Draw(b, outer.X + 2, outer.Bottom - 26, 2);
			seasonalFlower.Draw(b, outer.Right - 20, outer.Bottom - 24, 2);
			return;
		}
		// 四角卷曲藤蔓角饰
		int vineScale = compact ? 2 : 3;
		int vineSpan = 16 * vineScale;
		Vine.Draw(b, outer.X - 6, outer.Y - 4, vineScale);
		Vine.Draw(b, outer.Right - vineSpan + 6, outer.Y - 4, vineScale, flipX: true);
		Vine.Draw(b, outer.X - 6, outer.Bottom - vineSpan + 4, vineScale, flipY: true);
		Vine.Draw(b, outer.Right - vineSpan + 6, outer.Bottom - vineSpan + 4, vineScale, flipX: true, flipY: true);
		if (compact)
		{
			FlowerForSeason(season).Draw(b, outer.X + 8, outer.Bottom - 34, 2);
		}
	}

	private static void DrawFrostedCornerGlaze(SpriteBatch b, int cornerX, int cornerY, int dirX, int dirY)
	{
		Color glaze = new Color(150, 218, 174) * 0.24f;
		Color frost = new Color(224, 248, 230) * 0.28f;
		for (int step = 0; step < 3; step++)
		{
			int len = 20 - step * 5;
			int offset = step * 4;
			int hx = dirX > 0 ? cornerX : cornerX - len;
			int hy = dirY > 0 ? cornerY + offset : cornerY - offset - 4;
			Hearth.Fill(b, new Rectangle(hx, hy, len, 4), step == 0 ? frost : glaze);
			int vx = dirX > 0 ? cornerX + offset : cornerX - offset - 4;
			int vy = dirY > 0 ? cornerY : cornerY - len;
			Hearth.Fill(b, new Rectangle(vx, vy, 4, len), step == 0 ? frost : glaze);
		}
	}

	private static void DrawStarryFrame(SpriteBatch b, Rectangle outer, double elapsedSeconds, bool compact, bool monitorBezel)
	{
		Rectangle outerHair = Hearth.Inflate(outer, -6);
		if (outerHair.Width > 16 && outerHair.Height > 16)
		{
			Color silverOuter = Hearth.AccentSilver * 0.74f;
			Hearth.Fill(b, new Rectangle(outerHair.X, outerHair.Y, outerHair.Width, 1), silverOuter);
			Hearth.Fill(b, new Rectangle(outerHair.X, outerHair.Bottom - 1, outerHair.Width, 1), silverOuter);
			Hearth.Fill(b, new Rectangle(outerHair.X, outerHair.Y, 1, outerHair.Height), silverOuter);
			Hearth.Fill(b, new Rectangle(outerHair.Right - 1, outerHair.Y, 1, outerHair.Height), silverOuter);
		}
		Rectangle innerHair = Hearth.Inflate(outer, -11);
		if (innerHair.Width > 20 && innerHair.Height > 20)
		{
			Color silverInner = Hearth.AccentSilver * 0.38f;
			Hearth.Fill(b, new Rectangle(innerHair.X, innerHair.Y, innerHair.Width, 1), silverInner);
			Hearth.Fill(b, new Rectangle(innerHair.X, innerHair.Bottom - 1, innerHair.Width, 1), silverInner);
			Hearth.Fill(b, new Rectangle(innerHair.X, innerHair.Y, 1, innerHair.Height), silverInner);
			Hearth.Fill(b, new Rectangle(innerHair.Right - 1, innerHair.Y, 1, innerHair.Height), silverInner);
			// 四角银白小菱角标记
			Color tick = Hearth.AccentSilver * 0.88f;
			Hearth.Fill(b, new Rectangle(innerHair.X - 1, innerHair.Y - 1, 3, 3), tick);
			Hearth.Fill(b, new Rectangle(innerHair.Right - 2, innerHair.Y - 1, 3, 3), tick);
			Hearth.Fill(b, new Rectangle(innerHair.X - 1, innerHair.Bottom - 2, 3, 3), tick);
			Hearth.Fill(b, new Rectangle(innerHair.Right - 2, innerHair.Bottom - 2, 3, 3), tick);
		}
		// 沿顶部与底部边框边缘绘制微闪星尘（纯正弦相位，无堆分配）
		int count = compact && !monitorBezel ? 6 : StarMotes.Length;
		for (int i = 0; i < count; i++)
		{
			(int dx, int dy, bool fromRight, bool fromBottom, float phase, float speed, bool large) = StarMotes[i];
			if ((monitorBezel && dy > 14) || dx >= outer.Width / 2 - 12 || dy >= outer.Height / 2 - 12)
			{
				continue;
			}
			int sx = fromRight ? outer.Right - dx : outer.X + dx;
			int sy = fromBottom ? outer.Bottom - dy : outer.Y + dy;
			float tw = 0.5f + 0.5f * MathF.Sin((float)(elapsedSeconds * speed + phase));
			float coreAlpha = 0.28f + 0.72f * tw;
			Hearth.Fill(b, new Rectangle(sx, sy, 2, 2), Color.White * coreAlpha);
			if (large || tw > 0.62f)
			{
				Color arm = Hearth.AccentSilver * (coreAlpha * 0.58f);
				Hearth.Fill(b, new Rectangle(sx - 2, sy, 6, 1), arm);
				Hearth.Fill(b, new Rectangle(sx, sy - 2, 1, 6), arm);
			}
		}
	}

	/// <summary>木板下面挂的小灯笼，光微微闪。</summary>
	public static void Lantern(SpriteBatch b, int x, int y)
	{
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
		float glow = 0.75f + (float)Math.Sin(t * 3 + x) * 0.2f;
		Hearth.Fill(b, new Rectangle(x + 8, y, 4, 8), new Color(70, 50, 34));
		Hearth.Fill(b, new Rectangle(x, y + 8, 20, 4), new Color(70, 50, 34));
		Hearth.Fill(b, new Rectangle(x, y + 12, 20, 16), new Color(70, 50, 34));
		Hearth.Fill(b, new Rectangle(x + 4, y + 12, 12, 12), new Color(255, 214, 110) * glow);
		Hearth.Fill(b, new Rectangle(x + 8, y + 12, 4, 12), new Color(255, 244, 190) * glow);
		Hearth.Fill(b, new Rectangle(x + 4, y + 28, 12, 4), new Color(70, 50, 34));
	}

	/// <summary>窗口外慢慢飘的花瓣（冬天是雪）。</summary>
	public static void DrawDrift(SpriteBatch b, int width, int height)
	{
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
		Color mote = Game1.currentSeason switch
		{
			"summer" => new Color(190, 226, 110),
			"fall" => new Color(232, 134, 48),
			"winter" => Color.White,
			_ => new Color(255, 190, 210)
		};
		for (int i = 0; i < 16; i++)
		{
			double speed = 18 + i * 3 % 17;
			int y = (int)((t * speed + i * 97) % (height + 40)) - 20;
			int x = (int)((i * 173 % Math.Max(1, width)) + Math.Sin(t * 0.8 + i) * 26);
			Hearth.Fill(b, new Rectangle(x + 3, y, 6, 3), mote * 0.8f);
			Hearth.Fill(b, new Rectangle(x, y + 3, 9, 3), mote * 0.8f);
			Hearth.Fill(b, new Rectangle(x, y + 6, 6, 3), mote * 0.55f);
		}
	}
}
