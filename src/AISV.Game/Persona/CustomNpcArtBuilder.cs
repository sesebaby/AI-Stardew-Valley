using System;
using System.IO;
using AISV.Core.Persona;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace AISV.Game.Persona;

/// <summary>
/// 跨平台纯像素艺术生成器：在 CPU Color[] 上绘制标准星露谷 64x384 行走+花舞图与 128x128 肖像图，
/// 并提供安全的自定义 PNG 校验加载（完全基于 MonoGame 纹理与字节流，不依赖原生系统绘图库）。
/// </summary>
public static class CustomNpcArtBuilder
{
	public const int SpriteWidth = 64;
	/// <summary>自定义行走图最小允许高度（64x128 仅含四向行走；不足 384 时自动禁用花舞节跳舞）。</summary>
	public const int SpriteHeight = 128;
	/// <summary>含第 10–11 行花舞节动作帧（40..47）的完整烘焙行走图高度（64x384）。</summary>
	public const int FullSpriteHeight = 384;
	public const int SpriteCellW = 16;
	public const int SpriteCellH = 32;

	public const int PortraitWidth = 128;
	public const int PortraitHeight = 128;
	public const int PortraitCellSize = 64;

	private const int MaxCustomPngBytes = 16 * 1024 * 1024;
	private const int MaxCustomPngDimension = 4096;

	private static readonly Color InkOutline = new(46, 28, 18);
	private static readonly Color BootDark = new(74, 44, 26);
	private static readonly Color BootLight = new(112, 70, 42);
	private static readonly Color PantsDark = new(56, 66, 92);
	private static readonly Color PantsShade = new(40, 48, 70);
	private static readonly Color ShirtCream = new(246, 238, 218);
	private static readonly Color ShirtShade = new(216, 202, 178);
	private static readonly Color EyeSclera = new(252, 248, 240);
	private static readonly Color GlassFrame = new(78, 56, 40);
	private static readonly Color GlassTint = new(218, 240, 252, 110);
	private static readonly Color FlowerPetal = new(246, 134, 166);
	private static readonly Color FlowerCenter = new(248, 206, 72);
	private static readonly Color FlowerLeaf = new(86, 152, 62);
	private static readonly Color BeretBase = new(168, 66, 54);
	private static readonly Color BeretShade = new(122, 42, 34);
	private static readonly Color BeretLight = new(206, 98, 82);
	private static readonly Color GoldClasp = new(226, 174, 48);

	internal readonly record struct SkinPalette(Color Base, Color Shade, Color Highlight, Color Blush);
	internal readonly record struct HairPalette(Color Base, Color Dark, Color Shine);
	internal readonly record struct OutfitPalette(Color Base, Color Shade, Color Light, Color Accent);

	private static readonly SkinPalette[] SkinTones =
	{
		new(new Color(255, 224, 198), new Color(224, 178, 148), new Color(255, 240, 224), new Color(248, 166, 158)),
		new(new Color(248, 204, 168), new Color(214, 158, 120), new Color(255, 224, 194), new Color(240, 142, 128)),
		new(new Color(232, 178, 128), new Color(194, 134, 86), new Color(248, 202, 154), new Color(222, 124, 102)),
		new(new Color(204, 148, 102), new Color(166, 108, 66), new Color(224, 172, 126), new Color(196, 106, 86)),
		new(new Color(158, 102, 66), new Color(120, 72, 42), new Color(184, 126, 86), new Color(158, 78, 64)),
		new(new Color(108, 66, 44), new Color(76, 44, 28), new Color(136, 88, 60), new Color(124, 58, 52))
	};

	private static readonly HairPalette[] HairColors =
	{
		new(new Color(138, 76, 42), new Color(92, 46, 24), new Color(184, 114, 72)),
		new(new Color(44, 42, 56), new Color(24, 22, 34), new Color(84, 82, 108)),
		new(new Color(236, 194, 92), new Color(186, 136, 46), new Color(252, 228, 148)),
		new(new Color(204, 92, 46), new Color(148, 54, 24), new Color(240, 136, 80)),
		new(new Color(234, 142, 168), new Color(184, 92, 122), new Color(252, 192, 210)),
		new(new Color(72, 138, 86), new Color(44, 94, 56), new Color(118, 184, 124)),
		new(new Color(68, 114, 194), new Color(40, 72, 142), new Color(116, 164, 236)),
		new(new Color(196, 188, 224), new Color(142, 132, 178), new Color(234, 228, 250))
	};

	private static readonly OutfitPalette[] OutfitColors =
	{
		new(new Color(84, 146, 68), new Color(54, 102, 42), new Color(126, 186, 102), new Color(244, 222, 162)),
		new(new Color(184, 66, 56), new Color(132, 38, 34), new Color(222, 106, 92), new Color(250, 228, 176)),
		new(new Color(68, 112, 172), new Color(44, 74, 124), new Color(108, 154, 212), new Color(236, 196, 112)),
		new(new Color(220, 164, 48), new Color(168, 114, 24), new Color(246, 202, 98), new Color(114, 66, 36)),
		new(new Color(144, 78, 142), new Color(98, 48, 98), new Color(186, 118, 182), new Color(248, 220, 184)),
		new(new Color(196, 108, 64), new Color(144, 70, 38), new Color(228, 146, 100), new Color(244, 232, 206)),
		new(new Color(78, 86, 98), new Color(50, 56, 66), new Color(118, 128, 142), new Color(214, 152, 68)),
		new(new Color(66, 158, 156), new Color(40, 110, 112), new Color(112, 198, 192), new Color(250, 234, 188))
	};

	/// <summary>生成 64x384 标准四向四帧行走图 + 第 10–11 行花舞节动作帧（0=南、1=东、2=北、3=西，40..47=花舞）。</summary>
	public static Texture2D BuildSpriteSheet(GraphicsDevice gd, CustomNpcAppearance? app)
	{
		if (gd == null || gd.IsDisposed)
		{
			throw new ArgumentNullException(nameof(gd));
		}
		CustomNpcAppearance a = app ?? new CustomNpcAppearance();
		SkinPalette skin = SkinTones[Math.Clamp(a.SkinToneIndex, 0, SkinTones.Length - 1)];
		HairPalette hair = HairColors[Math.Clamp(a.HairColorIndex, 0, HairColors.Length - 1)];
		OutfitPalette outfit = OutfitColors[Math.Clamp(a.OutfitColorIndex, 0, OutfitColors.Length - 1)];
		int hairStyle = Math.Clamp(a.HairStyleIndex, 0, 7);
		int outfitStyle = Math.Clamp(a.OutfitIndex, 0, 5);
		int accessory = Math.Clamp(a.AccessoryIndex, 0, 4);
		bool isFemale = string.Equals(a.Gender, "Female", StringComparison.OrdinalIgnoreCase);

		Color[] sheet = new Color[SpriteWidth * FullSpriteHeight];
		Color[] cell = new Color[SpriteCellW * SpriteCellH];

		for (int row = 0; row < 4; row++)
		{
			for (int col = 0; col < 4; col++)
			{
				Array.Clear(cell, 0, cell.Length);
				int drawDir = row == 3 ? 1 : row;
				DrawSpriteFrame(cell, drawDir, col, skin, hair, hairStyle, outfit, outfitStyle, accessory);
				if (row == 3)
				{
					MirrorHorizontal(cell, SpriteCellW, SpriteCellH);
				}
				BlitCell(sheet, SpriteWidth, cell, SpriteCellW, SpriteCellH, col * SpriteCellW, row * SpriteCellH);
			}
		}

		// 第 10–11 行（y=320..383，帧 40..47）：花舞节动作帧
		(int RowDir, int ColFrame)[] dancePoses = isFemale
			? new[]
			{
				(0, 0), (1, 1), (3, 1), (0, 1),
				(2, 0), (2, 1), (1, 0), (3, 0)
			}
			: new[]
			{
				(0, 0), (1, 1), (3, 1), (0, 1),
				(2, 0), (3, 1), (2, 1), (1, 1)
			};

		for (int idx = 0; idx < dancePoses.Length; idx++)
		{
			(int poseRowDir, int poseCol) = dancePoses[idx];
			Array.Clear(cell, 0, cell.Length);
			int drawDir = poseRowDir == 3 ? 1 : poseRowDir;
			DrawSpriteFrame(cell, drawDir, poseCol, skin, hair, hairStyle, outfit, outfitStyle, accessory);
			if (poseRowDir == 3)
			{
				MirrorHorizontal(cell, SpriteCellW, SpriteCellH);
			}
			int targetRow = 10 + (idx / 4);
			int targetCol = idx % 4;
			BlitCell(sheet, SpriteWidth, cell, SpriteCellW, SpriteCellH, targetCol * SpriteCellW, targetRow * SpriteCellH);
		}

		Texture2D tex = new(gd, SpriteWidth, FullSpriteHeight);
		try
		{
			tex.SetData(sheet);
			return tex;
		}
		catch
		{
			if (!tex.IsDisposed)
			{
				tex.Dispose();
			}
			throw;
		}
	}

	/// <summary>生成 128x128 四宫格高清像素立绘（严格对齐星露谷原版：0=平静、1=开心、2=忧伤、3=害羞）。</summary>
	public static Texture2D BuildPortraitSheet(GraphicsDevice gd, CustomNpcAppearance? app)
	{
		if (gd == null || gd.IsDisposed)
		{
			throw new ArgumentNullException(nameof(gd));
		}
		CustomNpcAppearance a = app ?? new CustomNpcAppearance();
		SkinPalette skin = SkinTones[Math.Clamp(a.SkinToneIndex, 0, SkinTones.Length - 1)];
		HairPalette hair = HairColors[Math.Clamp(a.HairColorIndex, 0, HairColors.Length - 1)];
		OutfitPalette outfit = OutfitColors[Math.Clamp(a.OutfitColorIndex, 0, OutfitColors.Length - 1)];
		int hairStyle = Math.Clamp(a.HairStyleIndex, 0, 7);
		int outfitStyle = Math.Clamp(a.OutfitIndex, 0, 5);
		int accessory = Math.Clamp(a.AccessoryIndex, 0, 4);

		Color[] sheet = new Color[PortraitWidth * PortraitHeight];
		Color[] cell = new Color[PortraitCellSize * PortraitCellSize];

		for (int gy = 0; gy < 2; gy++)
		{
			for (int gx = 0; gx < 2; gx++)
			{
				int expression = gy * 2 + gx; // 0: Neutral (0,0), 1: Happy (64,0), 2: Sad/Teary (0,64), 3: Blush/Shy (64,64)
				Array.Clear(cell, 0, cell.Length);
				DrawPortraitCell(cell, expression, skin, hair, hairStyle, outfit, outfitStyle, accessory);
				BlitCell(sheet, PortraitWidth, cell, PortraitCellSize, PortraitCellSize, gx * PortraitCellSize, gy * PortraitCellSize);
			}
		}

		Texture2D tex = new(gd, PortraitWidth, PortraitHeight);
		try
		{
			tex.SetData(sheet);
			return tex;
		}
		catch
		{
			if (!tex.IsDisposed)
			{
				tex.Dispose();
			}
			throw;
		}
	}

	/// <summary>校验并安全加载玩家本地 PNG（校验魔数头与最小宽高，绝不泄漏纹理）。</summary>
	public static bool TryLoadCustomPng(GraphicsDevice gd, string? path, int minW, int minH, out Texture2D? tex, out string? error)
	{
		tex = null;
		error = null;

		if (gd == null || gd.IsDisposed)
		{
			error = "GraphicsDevice is unavailable.";
			return false;
		}
		if (string.IsNullOrWhiteSpace(path))
		{
			error = "PNG path is empty.";
			return false;
		}
		string trimmed = path.Trim();
		if (trimmed.StartsWith("\\\\") || trimmed.StartsWith("//"))
		{
			error = "UNC paths are not allowed for custom PNG files.";
			return false;
		}
		if (!File.Exists(trimmed))
		{
			error = $"File not found: {trimmed}";
			return false;
		}

		Texture2D? loaded = null;
		try
		{
			using (FileStream fs = new(trimmed, FileMode.Open, FileAccess.Read, FileShare.Read))
			{
				if (fs.Length <= 0 || fs.Length > MaxCustomPngBytes)
				{
					error = "PNG file size is invalid or exceeds 16 MB.";
					return false;
				}
				byte[] header = new byte[24];
				int total = 0;
				while (total < header.Length)
				{
					int read = fs.Read(header, total, header.Length - total);
					if (read <= 0)
					{
						break;
					}
					total += read;
				}
				if (total < header.Length || !CustomNpcStudioRules.ValidatePngHeader(header))
				{
					error = "Invalid PNG file signature.";
					return false;
				}
				if (header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
				{
					error = "Invalid PNG IHDR chunk.";
					return false;
				}
				uint ihdrW = ((uint)header[16] << 24) | ((uint)header[17] << 16) | ((uint)header[18] << 8) | header[19];
				uint ihdrH = ((uint)header[20] << 24) | ((uint)header[21] << 16) | ((uint)header[22] << 8) | header[23];
				if (ihdrW < (uint)minW || ihdrH < (uint)minH)
				{
					error = $"PNG dimensions {ihdrW}x{ihdrH} are smaller than required {minW}x{minH}.";
					return false;
				}
				if (ihdrW > MaxCustomPngDimension || ihdrH > MaxCustomPngDimension)
				{
					error = $"PNG dimensions {ihdrW}x{ihdrH} exceed maximum allowed {MaxCustomPngDimension}x{MaxCustomPngDimension}.";
					return false;
				}
			}

			byte[] bytes = File.ReadAllBytes(trimmed);
			using MemoryStream ms = new(bytes, writable: false);
			loaded = Texture2D.FromStream(gd, ms);
			if (loaded.Width < minW || loaded.Height < minH)
			{
				error = $"PNG dimensions {loaded.Width}x{loaded.Height} are smaller than required {minW}x{minH}.";
				loaded.Dispose();
				loaded = null;
				return false;
			}
			tex = loaded;
			loaded = null;
			return true;
		}
		catch (Exception ex)
		{
			if (loaded != null && !loaded.IsDisposed)
			{
				loaded.Dispose();
			}
			error = $"Failed to load PNG: {ex.Message}";
			return false;
		}
	}

	private static void DrawSpriteFrame(
		Color[] buf,
		int dir,
		int col,
		SkinPalette skin,
		HairPalette hair,
		int hairStyle,
		OutfitPalette outfit,
		int outfitStyle,
		int accessory)
	{
		int bob = (col == 1 || col == 3) ? -1 : 0;
		int stride = col == 1 ? 1 : col == 3 ? -1 : 0;

		// 1. 腿与靴子 (y=24..30)
		DrawSpriteLegs(buf, dir, stride, outfit, outfitStyle);

		// 2. 长发背面层（长发/双马尾/辫子在躯干后方时）
		if (dir == 0 || dir == 2)
		{
			DrawSpriteBackHair(buf, dir, bob, hair, hairStyle);
		}

		// 3. 躯干、手臂与服饰 (y=14..24 + bob)
		DrawSpriteTorso(buf, dir, bob, stride, skin, outfit, outfitStyle);

		// 4. 头部与脸部 (y=5..14 + bob)
		DrawSpriteHead(buf, dir, bob, skin, hair);

		// 5. 发型前景与轮廓
		DrawSpriteHair(buf, dir, bob, hair, hairStyle);

		// 6. 配饰
		DrawSpriteAccessory(buf, dir, bob, accessory, outfit);
	}

	private static void DrawSpriteLegs(Color[] buf, int dir, int stride, OutfitPalette outfit, int outfitStyle)
	{
		bool isSkirt = outfitStyle == 2;
		Color legCol = isSkirt ? outfit.Shade : (outfitStyle == 0 ? new Color(54, 88, 138) : PantsDark);
		Color legShade = isSkirt ? outfit.Shade : (outfitStyle == 0 ? new Color(38, 64, 106) : PantsShade);

		if (dir == 0 || dir == 2)
		{
			int leftY = stride > 0 ? 23 : 24;
			int rightY = stride < 0 ? 23 : 24;
			// 左腿
			FillRect(buf, 16, 32, 5, leftY, 2, 4, legCol);
			SetPx(buf, 16, 32, 4, leftY + 1, InkOutline);
			SetPx(buf, 16, 32, 4, leftY + 2, InkOutline);
			FillRect(buf, 16, 32, 5, leftY + 4, 2, 2, BootDark);
			SetPx(buf, 16, 32, 5, leftY + 4, BootLight);
			// 右腿
			FillRect(buf, 16, 32, 9, rightY, 2, 4, legShade);
			SetPx(buf, 16, 32, 11, rightY + 1, InkOutline);
			SetPx(buf, 16, 32, 11, rightY + 2, InkOutline);
			FillRect(buf, 16, 32, 9, rightY + 4, 2, 2, BootDark);
			SetPx(buf, 16, 32, 9, rightY + 4, BootLight);
		}
		else
		{
			// 朝右行走
			if (stride == 0)
			{
				FillRect(buf, 16, 32, 6, 24, 4, 4, legCol);
				FillRect(buf, 16, 32, 6, 28, 4, 2, BootDark);
				SetPx(buf, 16, 32, 9, 29, BootLight);
				SetPx(buf, 16, 32, 10, 29, BootDark);
			}
			else
			{
				int frontX = stride > 0 ? 8 : 5;
				int backX = stride > 0 ? 5 : 8;
				FillRect(buf, 16, 32, backX, 24, 2, 4, legShade);
				FillRect(buf, 16, 32, backX, 28, 3, 2, BootDark);
				FillRect(buf, 16, 32, frontX, 24, 2, 4, legCol);
				FillRect(buf, 16, 32, frontX, 28, 3, 2, BootDark);
				SetPx(buf, 16, 32, frontX + 1, 28, BootLight);
			}
		}
	}

	private static void DrawSpriteBackHair(Color[] buf, int dir, int bob, HairPalette hair, int hairStyle)
	{
		if (hairStyle == 1 || hairStyle == 6)
		{
			FillRect(buf, 16, 32, 4, 12 + bob, 8, 6, hair.Dark);
		}
		else if (hairStyle == 5)
		{
			FillRect(buf, 16, 32, 3, 12 + bob, 2, 7, hair.Dark);
			FillRect(buf, 16, 32, 11, 12 + bob, 2, 7, hair.Dark);
		}
		else if (hairStyle == 7)
		{
			FillRect(buf, 16, 32, 2, 9 + bob, 2, 8, hair.Base);
			FillRect(buf, 16, 32, 12, 9 + bob, 2, 8, hair.Base);
			SetPx(buf, 16, 32, 2, 17 + bob, hair.Dark);
			SetPx(buf, 16, 32, 13, 17 + bob, hair.Dark);
		}
	}

	private static void DrawSpriteTorso(
		Color[] buf,
		int dir,
		int bob,
		int stride,
		SkinPalette skin,
		OutfitPalette outfit,
		int outfitStyle)
	{
		int topY = 15 + bob;
		if (dir == 0 || dir == 2)
		{
			// 外轮廓与主体
			FillRect(buf, 16, 32, 4, topY, 8, 9, InkOutline);
			FillRect(buf, 16, 32, 5, topY + 1, 6, 7, outfit.Base);
			FillRect(buf, 16, 32, 5, topY + 1, 6, 2, outfit.Light);

			// 手臂摆动
			int leftArmY = topY + 1 + (stride > 0 ? 1 : stride < 0 ? -1 : 0);
			int rightArmY = topY + 1 + (stride < 0 ? 1 : stride > 0 ? -1 : 0);
			FillRect(buf, 16, 32, 3, leftArmY, 2, 5, outfit.Shade);
			FillRect(buf, 16, 32, 3, leftArmY + 5, 2, 2, skin.Base);
			FillRect(buf, 16, 32, 11, rightArmY, 2, 5, outfit.Shade);
			FillRect(buf, 16, 32, 11, rightArmY + 5, 2, 2, skin.Base);

			// 款式细节
			ApplySpriteOutfitDetails(buf, dir, topY, outfit, outfitStyle);
		}
		else
		{
			// 侧身躯干
			FillRect(buf, 16, 32, 5, topY, 6, 9, InkOutline);
			FillRect(buf, 16, 32, 6, topY + 1, 4, 7, outfit.Base);
			FillRect(buf, 16, 32, 6, topY + 1, 4, 2, outfit.Light);
			ApplySpriteOutfitDetails(buf, dir, topY, outfit, outfitStyle);

			// 侧身摆臂
			int armX = 7 - stride;
			FillRect(buf, 16, 32, armX, topY + 2, 2, 4, outfit.Shade);
			FillRect(buf, 16, 32, armX, topY + 6, 2, 2, skin.Base);
		}
	}

	private static void ApplySpriteOutfitDetails(Color[] buf, int dir, int topY, OutfitPalette outfit, int outfitStyle)
	{
		switch (outfitStyle)
		{
			case 0: // 背带裤
				if (dir != 2)
				{
					FillRect(buf, 16, 32, 5, topY + 1, 6, 2, ShirtCream);
					SetPx(buf, 16, 32, 6, topY + 2, outfit.Shade);
					SetPx(buf, 16, 32, 9, topY + 2, outfit.Shade);
					FillRect(buf, 16, 32, 5, topY + 3, 6, 5, outfit.Base);
					SetPx(buf, 16, 32, 6, topY + 3, GoldClasp);
					SetPx(buf, 16, 32, 9, topY + 3, GoldClasp);
				}
				break;
			case 1: // 束腰衫+皮带
				FillRect(buf, 16, 32, 5, topY + 5, 6, 1, BootDark);
				if (dir == 0)
				{
					SetPx(buf, 16, 32, 7, topY + 5, GoldClasp);
					SetPx(buf, 16, 32, 8, topY + 5, GoldClasp);
					SetPx(buf, 16, 32, 7, topY + 1, ShirtCream);
					SetPx(buf, 16, 32, 8, topY + 1, ShirtCream);
				}
				break;
			case 2: // 围裙连衣裙
				FillRect(buf, 16, 32, 4, topY + 6, 8, 4, outfit.Base);
				FillRect(buf, 16, 32, 5, topY + 9, 6, 1, outfit.Shade);
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 6, topY + 3, 4, 6, ShirtCream);
					FillRect(buf, 16, 32, 6, topY + 8, 4, 1, ShirtShade);
				}
				break;
			case 3: // 马甲外套
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 7, topY + 1, 2, 6, ShirtCream);
					SetPx(buf, 16, 32, 6, topY + 2, outfit.Shade);
					SetPx(buf, 16, 32, 9, topY + 2, outfit.Shade);
					SetPx(buf, 16, 32, 7, topY + 4, GoldClasp);
				}
				break;
			case 4: // 旅人斗篷
				FillRect(buf, 16, 32, 4, topY + 1, 8, 8, outfit.Shade);
				FillRect(buf, 16, 32, 5, topY + 1, 6, 5, outfit.Base);
				if (dir == 0)
				{
					SetPx(buf, 16, 32, 7, topY + 1, GoldClasp);
					SetPx(buf, 16, 32, 8, topY + 1, GoldClasp);
				}
				break;
			case 5: // 条纹毛衣
				FillRect(buf, 16, 32, 5, topY + 3, 6, 1, outfit.Accent);
				FillRect(buf, 16, 32, 5, topY + 6, 6, 1, outfit.Accent);
				break;
		}
	}

	private static void DrawSpriteHead(Color[] buf, int dir, int bob, SkinPalette skin, HairPalette hair)
	{
		int hy = 5 + bob;
		// 脖子
		FillRect(buf, 16, 32, 7, hy + 9, 2, 2, skin.Shade);
		// 头部轮廓
		FillRect(buf, 16, 32, 4, hy, 8, 9, InkOutline);
		FillRect(buf, 16, 32, 5, hy + 1, 6, 7, skin.Base);
		FillRect(buf, 16, 32, 4, hy + 2, 8, 6, skin.Base);
		// 下巴阴影
		FillRect(buf, 16, 32, 5, hy + 8, 6, 1, skin.Shade);

		if (dir == 0)
		{
			// 眼睛与腮红
			SetPx(buf, 16, 32, 5, hy + 5, InkOutline);
			SetPx(buf, 16, 32, 5, hy + 6, InkOutline);
			SetPx(buf, 16, 32, 10, hy + 5, InkOutline);
			SetPx(buf, 16, 32, 10, hy + 6, InkOutline);
			SetPx(buf, 16, 32, 4, hy + 7, skin.Blush);
			SetPx(buf, 16, 32, 11, hy + 7, skin.Blush);
		}
		else if (dir == 1)
		{
			// 侧脸朝右
			SetPx(buf, 16, 32, 9, hy + 5, InkOutline);
			SetPx(buf, 16, 32, 9, hy + 6, InkOutline);
			SetPx(buf, 16, 32, 10, hy + 7, skin.Blush);
			SetPx(buf, 16, 32, 4, hy + 5, hair.Dark);
		}
	}

	private static void DrawSpriteHair(Color[] buf, int dir, int bob, HairPalette hair, int hairStyle)
	{
		int hy = 3 + bob;
		// 基础头顶发冠
		FillRect(buf, 16, 32, 4, hy + 1, 8, 4, hair.Base);
		FillRect(buf, 16, 32, 5, hy, 6, 2, hair.Base);
		FillRect(buf, 16, 32, 5, hy + 1, 6, 1, hair.Shine);
		SetPx(buf, 16, 32, 3, hy + 2, hair.Dark);
		SetPx(buf, 16, 32, 12, hy + 2, hair.Dark);

		if (dir == 2)
		{
			// 背面覆盖完整后脑勺
			FillRect(buf, 16, 32, 4, hy + 2, 8, 9, hair.Base);
			FillRect(buf, 16, 32, 5, hy + 2, 6, 2, hair.Shine);
			FillRect(buf, 16, 32, 4, hy + 9, 8, 2, hair.Dark);
		}
		else if (dir == 1)
		{
			// 侧面后脑勺
			FillRect(buf, 16, 32, 4, hy + 2, 3, 9, hair.Base);
			FillRect(buf, 16, 32, 4, hy + 9, 2, 2, hair.Dark);
		}

		switch (hairStyle)
		{
			case 0: // 齐耳短发 Bob
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 3, hy + 3, 2, 8, hair.Base);
					FillRect(buf, 16, 32, 11, hy + 3, 2, 8, hair.Base);
					FillRect(buf, 16, 32, 5, hy + 4, 6, 1, hair.Dark);
				}
				break;
			case 1: // 齐刘海长发 Bangs
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 4, hy + 4, 8, 2, hair.Base);
					FillRect(buf, 16, 32, 4, hy + 5, 8, 1, hair.Dark);
					FillRect(buf, 16, 32, 3, hy + 4, 1, 10, hair.Base);
					FillRect(buf, 16, 32, 12, hy + 4, 1, 10, hair.Base);
				}
				else if (dir == 1)
				{
					FillRect(buf, 16, 32, 3, hy + 4, 2, 11, hair.Base);
				}
				break;
			case 2: // 高马尾 Ponytail
				if (dir == 1)
				{
					FillRect(buf, 16, 32, 2, hy + 3, 2, 7, hair.Base);
					SetPx(buf, 16, 32, 1, hy + 7, hair.Dark);
					SetPx(buf, 16, 32, 3, hy + 3, GoldClasp);
				}
				else if (dir == 2)
				{
					FillRect(buf, 16, 32, 6, hy + 2, 4, 2, GoldClasp);
					FillRect(buf, 16, 32, 6, hy + 4, 4, 9, hair.Dark);
					FillRect(buf, 16, 32, 7, hy + 4, 2, 8, hair.Base);
				}
				break;
			case 3: // 刺猬短发 Spiky
				SetPx(buf, 16, 32, 4, hy - 1, hair.Base);
				SetPx(buf, 16, 32, 6, hy - 2, hair.Shine);
				SetPx(buf, 16, 32, 8, hy - 1, hair.Base);
				SetPx(buf, 16, 32, 10, hy - 2, hair.Shine);
				SetPx(buf, 16, 32, 12, hy - 1, hair.Dark);
				if (dir == 0)
				{
					SetPx(buf, 16, 32, 5, hy + 4, hair.Dark);
					SetPx(buf, 16, 32, 8, hy + 4, hair.Dark);
					SetPx(buf, 16, 32, 10, hy + 4, hair.Dark);
				}
				break;
			case 4: // 蓬松卷发 Curly
				FillRect(buf, 16, 32, 3, hy + 1, 10, 4, hair.Base);
				FillRect(buf, 16, 32, 2, hy + 3, 2, 8, hair.Base);
				FillRect(buf, 16, 32, 12, hy + 3, 2, 8, hair.Base);
				SetPx(buf, 16, 32, 3, hy + 5, hair.Shine);
				SetPx(buf, 16, 32, 12, hy + 6, hair.Shine);
				break;
			case 5: // 双麻花辫 Braids
				if (dir != 2)
				{
					FillRect(buf, 16, 32, 3, hy + 6, 2, 9, hair.Base);
					SetPx(buf, 16, 32, 3, hy + 8, hair.Dark);
					SetPx(buf, 16, 32, 4, hy + 11, hair.Dark);
					SetPx(buf, 16, 32, 3, hy + 14, GoldClasp);
					if (dir == 0)
					{
						FillRect(buf, 16, 32, 11, hy + 6, 2, 9, hair.Base);
						SetPx(buf, 16, 32, 12, hy + 8, hair.Dark);
						SetPx(buf, 16, 32, 11, hy + 11, hair.Dark);
						SetPx(buf, 16, 32, 12, hy + 14, GoldClasp);
					}
				}
				break;
			case 6: // 偏分长发 Sweeping
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 4, hy + 3, 5, 2, hair.Base);
					FillRect(buf, 16, 32, 4, hy + 5, 3, 2, hair.Dark);
					FillRect(buf, 16, 32, 3, hy + 4, 1, 9, hair.Base);
				}
				else if (dir == 1)
				{
					FillRect(buf, 16, 32, 8, hy + 3, 3, 2, hair.Base);
				}
				break;
			case 7: // 双马尾 Twin-tails
				FillRect(buf, 16, 32, 1, hy + 4, 3, 9, hair.Base);
				FillRect(buf, 16, 32, 12, hy + 4, 3, 9, hair.Base);
				SetPx(buf, 16, 32, 3, hy + 4, GoldClasp);
				SetPx(buf, 16, 32, 12, hy + 4, GoldClasp);
				break;
		}
	}

	private static void DrawSpriteAccessory(Color[] buf, int dir, int bob, int accessory, OutfitPalette outfit)
	{
		int hy = 3 + bob;
		switch (accessory)
		{
			case 1: // 圆框眼镜
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 4, hy + 6, 3, 3, GlassFrame);
					SetPx(buf, 16, 32, 5, hy + 7, InkOutline);
					FillRect(buf, 16, 32, 9, hy + 6, 3, 3, GlassFrame);
					SetPx(buf, 16, 32, 10, hy + 7, InkOutline);
					FillRect(buf, 16, 32, 7, hy + 7, 2, 1, GlassFrame);
				}
				else if (dir == 1)
				{
					FillRect(buf, 16, 32, 8, hy + 6, 3, 3, GlassFrame);
					SetPx(buf, 16, 32, 9, hy + 7, InkOutline);
				}
				break;
			case 2: // 花朵发卡
				int fx = dir == 1 ? 8 : 10;
				SetPx(buf, 16, 32, fx, hy + 3, FlowerPetal);
				SetPx(buf, 16, 32, fx + 1, hy + 2, FlowerPetal);
				SetPx(buf, 16, 32, fx + 1, hy + 4, FlowerPetal);
				SetPx(buf, 16, 32, fx + 2, hy + 3, FlowerPetal);
				SetPx(buf, 16, 32, fx + 1, hy + 3, FlowerCenter);
				SetPx(buf, 16, 32, fx, hy + 4, FlowerLeaf);
				break;
			case 3: // 贝雷帽
				FillRect(buf, 16, 32, 3, hy, 10, 3, BeretBase);
				FillRect(buf, 16, 32, 4, hy - 1, 7, 1, BeretLight);
				FillRect(buf, 16, 32, 4, hy + 2, 8, 1, BeretShade);
				SetPx(buf, 16, 32, 7, hy - 2, BeretShade);
				break;
			case 4: // 暖色围巾
				FillRect(buf, 16, 32, 4, hy + 11, 8, 2, outfit.Accent);
				if (dir == 0)
				{
					FillRect(buf, 16, 32, 9, hy + 12, 2, 4, outfit.Accent);
				}
				else if (dir == 1)
				{
					FillRect(buf, 16, 32, 4, hy + 12, 2, 4, outfit.Accent);
				}
				break;
		}
	}

	private static void DrawPortraitCell(
		Color[] buf,
		int expression,
		SkinPalette skin,
		HairPalette hair,
		int hairStyle,
		OutfitPalette outfit,
		int outfitStyle,
		int accessory)
	{
		// 1. 后层长发
		DrawPortraitBackHair(buf, hair, hairStyle);

		// 2. 颈部与肩膀胸像 (y=42..63)
		DrawPortraitShoulders(buf, skin, outfit, outfitStyle);

		// 3. 脸部轮廓与肤色阴影
		DrawPortraitFace(buf, skin);

		// 4. 五官表情 (0=平静, 1=开心微笑, 2=忧伤/担心, 3=害羞/脸红)
		DrawPortraitExpression(buf, expression, skin, hair);

		// 5. 前层发型与刘海高光
		DrawPortraitFrontHair(buf, hair, hairStyle);

		// 6. 配饰
		DrawPortraitAccessory(buf, accessory, outfit);
	}

	private static void DrawPortraitBackHair(Color[] buf, HairPalette hair, int hairStyle)
	{
		switch (hairStyle)
		{
			case 1: // 齐刘海长发
			case 6: // 偏分长发
				FillEllipse(buf, 64, 64, 32, 32, 20, 22, InkOutline);
				FillEllipse(buf, 64, 64, 32, 32, 18, 20, hair.Dark);
				FillRect(buf, 64, 64, 14, 28, 36, 32, InkOutline);
				FillRect(buf, 64, 64, 16, 28, 32, 32, hair.Dark);
				break;
			case 2: // 高马尾
				FillEllipse(buf, 64, 64, 48, 24, 9, 14, InkOutline);
				FillEllipse(buf, 64, 64, 48, 24, 7, 12, hair.Base);
				FillRect(buf, 64, 64, 46, 26, 4, 14, hair.Dark);
				break;
			case 4: // 蓬松卷发
				FillEllipse(buf, 64, 64, 32, 26, 23, 19, InkOutline);
				FillEllipse(buf, 64, 64, 32, 26, 21, 17, hair.Dark);
				FillEllipse(buf, 64, 64, 17, 36, 8, 10, hair.Base);
				FillEllipse(buf, 64, 64, 47, 36, 8, 10, hair.Base);
				break;
			case 5: // 双麻花辫
				for (int i = 0; i < 4; i++)
				{
					int py = 36 + i * 6;
					FillEllipse(buf, 64, 64, 17, py, 5, 5, InkOutline);
					FillEllipse(buf, 64, 64, 17, py, 3, 3, hair.Base);
					FillEllipse(buf, 64, 64, 47, py, 5, 5, InkOutline);
					FillEllipse(buf, 64, 64, 47, py, 3, 3, hair.Base);
				}
				break;
			case 7: // 双马尾
				FillEllipse(buf, 64, 64, 12, 30, 8, 15, InkOutline);
				FillEllipse(buf, 64, 64, 12, 30, 6, 13, hair.Base);
				FillEllipse(buf, 64, 64, 52, 30, 8, 15, InkOutline);
				FillEllipse(buf, 64, 64, 52, 30, 6, 13, hair.Base);
				break;
		}
	}

	private static void DrawPortraitShoulders(Color[] buf, SkinPalette skin, OutfitPalette outfit, int outfitStyle)
	{
		// 脖子
		FillRect(buf, 64, 64, 26, 40, 12, 10, InkOutline);
		FillRect(buf, 64, 64, 28, 40, 8, 9, skin.Base);
		FillRect(buf, 64, 64, 28, 41, 8, 3, skin.Shade);

		// 肩膀基础胸像 (y=47..63)
		FillEllipse(buf, 64, 64, 32, 60, 24, 15, InkOutline);
		FillEllipse(buf, 64, 64, 32, 60, 22, 13, outfit.Base);
		FillRect(buf, 64, 64, 12, 54, 40, 10, outfit.Base);
		FillRect(buf, 64, 64, 14, 52, 36, 2, outfit.Light);

		switch (outfitStyle)
		{
			case 0: // 背带裤
				FillRect(buf, 64, 64, 20, 48, 24, 16, ShirtCream);
				FillRect(buf, 64, 64, 20, 48, 5, 16, outfit.Base);
				FillRect(buf, 64, 64, 39, 48, 5, 16, outfit.Base);
				FillRect(buf, 64, 64, 23, 55, 18, 9, outfit.Base);
				FillRect(buf, 64, 64, 21, 55, 3, 3, GoldClasp);
				FillRect(buf, 64, 64, 40, 55, 3, 3, GoldClasp);
				break;
			case 1: // 束腰衫 V领
				FillRect(buf, 64, 64, 26, 47, 12, 6, ShirtCream);
				FillRect(buf, 64, 64, 29, 47, 6, 8, skin.Base);
				FillRect(buf, 64, 64, 24, 48, 4, 8, outfit.Accent);
				FillRect(buf, 64, 64, 36, 48, 4, 8, outfit.Accent);
				break;
			case 2: // 围裙连衣裙
				FillRect(buf, 64, 64, 23, 50, 18, 14, ShirtCream);
				FillRect(buf, 64, 64, 21, 48, 3, 12, ShirtCream);
				FillRect(buf, 64, 64, 40, 48, 3, 12, ShirtCream);
				FillRect(buf, 64, 64, 23, 50, 18, 2, ShirtShade);
				break;
			case 3: // 马甲外套
				FillRect(buf, 64, 64, 26, 48, 12, 16, ShirtCream);
				FillRect(buf, 64, 64, 23, 49, 5, 15, outfit.Shade);
				FillRect(buf, 64, 64, 36, 49, 5, 15, outfit.Shade);
				FillRect(buf, 64, 64, 31, 52, 2, 12, outfit.Accent);
				break;
			case 4: // 斗篷
				FillEllipse(buf, 64, 64, 32, 57, 25, 13, outfit.Shade);
				FillEllipse(buf, 64, 64, 32, 55, 22, 10, outfit.Base);
				FillRect(buf, 64, 64, 29, 50, 6, 4, GoldClasp);
				break;
			case 5: // 条纹毛衣
				FillRect(buf, 64, 64, 25, 47, 14, 3, outfit.Shade);
				FillRect(buf, 64, 64, 15, 54, 34, 3, outfit.Accent);
				FillRect(buf, 64, 64, 12, 60, 40, 3, outfit.Accent);
				break;
		}
	}

	private static void DrawPortraitFace(Color[] buf, SkinPalette skin)
	{
		// 双耳
		FillEllipse(buf, 64, 64, 17, 30, 4, 5, InkOutline);
		FillEllipse(buf, 64, 64, 17, 30, 2, 3, skin.Shade);
		FillEllipse(buf, 64, 64, 47, 30, 4, 5, InkOutline);
		FillEllipse(buf, 64, 64, 47, 30, 2, 3, skin.Shade);

		// 脸庞
		FillEllipse(buf, 64, 64, 32, 29, 15, 17, InkOutline);
		FillEllipse(buf, 64, 64, 32, 29, 13, 15, skin.Base);
		// 下颌与脸颊高光
		FillEllipse(buf, 64, 64, 32, 39, 9, 4, skin.Shade);
		FillEllipse(buf, 64, 64, 32, 35, 11, 8, skin.Base);
		FillEllipse(buf, 64, 64, 25, 33, 3, 2, skin.Highlight);
		FillEllipse(buf, 64, 64, 39, 33, 3, 2, skin.Highlight);
	}

	private static void DrawPortraitExpression(Color[] buf, int expression, SkinPalette skin, HairPalette hair)
	{
		Color iris = hair.Dark;
		// 鼻子
		FillRect(buf, 64, 64, 31, 34, 2, 2, skin.Shade);

		if (expression == 1)
		{
			// 开心：弯弯月牙眼 + 腮红 + 灿烂微笑
			FillRect(buf, 64, 64, 22, 29, 5, 2, InkOutline);
			SetPx(buf, 64, 64, 21, 31, InkOutline);
			SetPx(buf, 64, 64, 27, 31, InkOutline);
			FillRect(buf, 64, 64, 37, 29, 5, 2, InkOutline);
			SetPx(buf, 64, 64, 36, 31, InkOutline);
			SetPx(buf, 64, 64, 42, 31, InkOutline);

			FillRect(buf, 64, 64, 21, 34, 5, 2, skin.Blush);
			FillRect(buf, 64, 64, 38, 34, 5, 2, skin.Blush);

			// 弯眉
			FillRect(buf, 64, 64, 22, 25, 5, 1, hair.Dark);
			FillRect(buf, 64, 64, 37, 25, 5, 1, hair.Dark);

			// 笑嘴
			FillRect(buf, 64, 64, 28, 38, 8, 2, InkOutline);
			FillRect(buf, 64, 64, 29, 38, 6, 1, EyeSclera);
			SetPx(buf, 64, 64, 27, 37, InkOutline);
			SetPx(buf, 64, 64, 36, 37, InkOutline);
			return;
		}

		// 标准睁眼（0=平静, 2=忧伤/担心, 3=害羞/脸红）
		int eyeH = expression == 3 ? 6 : 5;
		int eyeY = expression == 3 ? 27 : 28;
		DrawPortraitEye(buf, 22, eyeY, eyeH, iris);
		DrawPortraitEye(buf, 37, eyeY, eyeH, iris);

		if (expression == 0)
		{
			// 平静眉眼与柔和嘴唇
			FillRect(buf, 64, 64, 22, 25, 5, 1, hair.Dark);
			FillRect(buf, 64, 64, 37, 25, 5, 1, hair.Dark);
			FillRect(buf, 64, 64, 21, 34, 4, 2, skin.Blush);
			FillRect(buf, 64, 64, 39, 34, 4, 2, skin.Blush);
			FillRect(buf, 64, 64, 29, 38, 6, 1, InkOutline);
		}
		else if (expression == 2)
		{
			// 忧伤 / 担心（槽位 2 = $s）：八字眉 + 泪光 + 微撇嘴
			SetPx(buf, 64, 64, 22, 26, hair.Dark);
			FillRect(buf, 64, 64, 23, 25, 3, 1, hair.Dark);
			SetPx(buf, 64, 64, 26, 24, hair.Dark);
			SetPx(buf, 64, 64, 37, 24, hair.Dark);
			FillRect(buf, 64, 64, 38, 25, 3, 1, hair.Dark);
			SetPx(buf, 64, 64, 41, 26, hair.Dark);

			SetPx(buf, 64, 64, 23, 33, new Color(166, 214, 246));
			SetPx(buf, 64, 64, 40, 33, new Color(166, 214, 246));
			FillRect(buf, 64, 64, 29, 39, 6, 1, InkOutline);
			SetPx(buf, 64, 64, 28, 40, InkOutline);
			SetPx(buf, 64, 64, 35, 40, InkOutline);
		}
		else
		{
			// 害羞 / 脸红（槽位 3 = $u）：高挑柔眉 + 浓腮红 + 小圆嘴
			FillRect(buf, 64, 64, 22, 24, 5, 1, hair.Dark);
			FillRect(buf, 64, 64, 37, 24, 5, 1, hair.Dark);
			FillRect(buf, 64, 64, 20, 34, 6, 3, skin.Blush);
			FillRect(buf, 64, 64, 38, 34, 6, 3, skin.Blush);
			SetPx(buf, 64, 64, 22, 35, skin.Highlight);
			SetPx(buf, 64, 64, 40, 35, skin.Highlight);
			FillRect(buf, 64, 64, 30, 38, 4, 3, InkOutline);
			FillRect(buf, 64, 64, 31, 39, 2, 1, skin.Blush);
		}
	}

	private static void DrawPortraitEye(Color[] buf, int x, int y, int h, Color iris)
	{
		FillRect(buf, 64, 64, x, y, 5, 1, InkOutline);
		FillRect(buf, 64, 64, x, y + 1, 5, h - 1, EyeSclera);
		FillRect(buf, 64, 64, x + 1, y + 1, 3, h - 1, iris);
		FillRect(buf, 64, 64, x + 1, y + 2, 2, Math.Max(1, h - 3), InkOutline);
		SetPx(buf, 64, 64, x + 1, y + 1, Color.White);
	}

	private static void DrawPortraitFrontHair(Color[] buf, HairPalette hair, int hairStyle)
	{
		// 头顶轮廓发冠
		FillEllipse(buf, 64, 64, 32, 16, 16, 9, InkOutline);
		FillEllipse(buf, 64, 64, 32, 16, 14, 7, hair.Base);
		FillRect(buf, 64, 64, 22, 13, 20, 2, hair.Shine);

		switch (hairStyle)
		{
			case 0: // 齐耳短发 Bob
				FillEllipse(buf, 64, 64, 17, 25, 5, 11, InkOutline);
				FillEllipse(buf, 64, 64, 17, 25, 3, 9, hair.Base);
				FillEllipse(buf, 64, 64, 47, 25, 5, 11, InkOutline);
				FillEllipse(buf, 64, 64, 47, 25, 3, 9, hair.Base);
				FillRect(buf, 64, 64, 20, 17, 24, 5, hair.Base);
				FillRect(buf, 64, 64, 20, 22, 24, 1, hair.Dark);
				break;
			case 1: // 齐刘海 Bangs
				FillRect(buf, 64, 64, 18, 17, 28, 7, hair.Base);
				FillRect(buf, 64, 64, 19, 23, 26, 2, hair.Dark);
				FillRect(buf, 64, 64, 22, 19, 20, 1, hair.Shine);
				break;
			case 2: // 高马尾 Ponytail
				FillRect(buf, 64, 64, 19, 17, 10, 5, hair.Base);
				FillRect(buf, 64, 64, 35, 17, 10, 5, hair.Base);
				FillRect(buf, 64, 64, 42, 14, 4, 4, GoldClasp);
				break;
			case 3: // 刺猬短发 Spiky
				FillTriangle(buf, 64, 64, 16, 15, 22, 5, 27, 15, hair.Base);
				FillTriangle(buf, 64, 64, 26, 14, 32, 3, 38, 14, hair.Shine);
				FillTriangle(buf, 64, 64, 37, 15, 43, 5, 48, 15, hair.Base);
				FillTriangle(buf, 64, 64, 21, 18, 25, 25, 28, 18, hair.Dark);
				FillTriangle(buf, 64, 64, 36, 18, 40, 25, 43, 18, hair.Dark);
				break;
			case 4: // 蓬松卷发 Curly
				FillEllipse(buf, 64, 64, 21, 16, 7, 5, hair.Base);
				FillEllipse(buf, 64, 64, 32, 15, 7, 5, hair.Shine);
				FillEllipse(buf, 64, 64, 43, 16, 7, 5, hair.Base);
				FillEllipse(buf, 64, 64, 18, 23, 4, 5, hair.Dark);
				FillEllipse(buf, 64, 64, 46, 23, 4, 5, hair.Dark);
				break;
			case 5: // 双麻花辫 Braids
				FillRect(buf, 64, 64, 19, 17, 12, 5, hair.Base);
				FillRect(buf, 64, 64, 33, 17, 12, 5, hair.Base);
				FillRect(buf, 64, 64, 15, 50, 4, 3, GoldClasp);
				FillRect(buf, 64, 64, 45, 50, 4, 3, GoldClasp);
				break;
			case 6: // 偏分长发 Sweeping
				FillRect(buf, 64, 64, 18, 16, 22, 6, hair.Base);
				FillRect(buf, 64, 64, 18, 21, 14, 3, hair.Dark);
				FillRect(buf, 64, 64, 16, 22, 5, 16, hair.Base);
				break;
			case 7: // 双马尾 Twin-tails
				FillRect(buf, 64, 64, 19, 17, 26, 5, hair.Base);
				FillRect(buf, 64, 64, 15, 17, 4, 4, GoldClasp);
				FillRect(buf, 64, 64, 45, 17, 4, 4, GoldClasp);
				break;
		}
	}

	private static void DrawPortraitAccessory(Color[] buf, int accessory, OutfitPalette outfit)
	{
		switch (accessory)
		{
			case 1: // 圆框眼镜
				DrawRectOutline(buf, 64, 64, 20, 27, 9, 8, GlassFrame);
				DrawRectOutline(buf, 64, 64, 35, 27, 9, 8, GlassFrame);
				FillRect(buf, 64, 64, 29, 30, 6, 2, GlassFrame);
				BlendRect(buf, 64, 64, 21, 28, 7, 6, GlassTint);
				BlendRect(buf, 64, 64, 36, 28, 7, 6, GlassTint);
				break;
			case 2: // 花朵发卡
				FillEllipse(buf, 64, 64, 44, 19, 4, 4, FlowerLeaf);
				FillEllipse(buf, 64, 64, 43, 14, 3, 3, FlowerPetal);
				FillEllipse(buf, 64, 64, 47, 17, 3, 3, FlowerPetal);
				FillEllipse(buf, 64, 64, 40, 17, 3, 3, FlowerPetal);
				FillEllipse(buf, 64, 64, 44, 17, 2, 2, FlowerCenter);
				break;
			case 3: // 贝雷帽
				FillEllipse(buf, 64, 64, 32, 11, 18, 7, InkOutline);
				FillEllipse(buf, 64, 64, 32, 11, 16, 5, BeretBase);
				FillEllipse(buf, 64, 64, 30, 9, 10, 2, BeretLight);
				FillRect(buf, 64, 64, 17, 14, 30, 3, BeretShade);
				FillRect(buf, 64, 64, 31, 4, 2, 3, InkOutline);
				break;
			case 4: // 暖色围巾
				FillEllipse(buf, 64, 64, 32, 46, 15, 6, InkOutline);
				FillEllipse(buf, 64, 64, 32, 46, 13, 4, outfit.Accent);
				FillRect(buf, 64, 64, 33, 48, 7, 13, InkOutline);
				FillRect(buf, 64, 64, 34, 48, 5, 12, outfit.Accent);
				break;
		}
	}

	private static void BlitCell(Color[] dest, int destW, Color[] src, int cellW, int cellH, int ox, int oy)
	{
		for (int y = 0; y < cellH; y++)
		{
			int destRow = (oy + y) * destW + ox;
			int srcRow = y * cellW;
			Array.Copy(src, srcRow, dest, destRow, cellW);
		}
	}

	private static void MirrorHorizontal(Color[] buf, int w, int h)
	{
		for (int y = 0; y < h; y++)
		{
			int row = y * w;
			for (int x = 0; x < w / 2; x++)
			{
				(buf[row + x], buf[row + (w - 1 - x)]) = (buf[row + (w - 1 - x)], buf[row + x]);
			}
		}
	}

	private static void SetPx(Color[] buf, int w, int h, int x, int y, Color c)
	{
		if (x >= 0 && x < w && y >= 0 && y < h)
		{
			buf[y * w + x] = c;
		}
	}

	private static void FillRect(Color[] buf, int w, int h, int rx, int ry, int rw, int rh, Color c)
	{
		int x0 = Math.Max(0, rx);
		int y0 = Math.Max(0, ry);
		int x1 = Math.Min(w, rx + rw);
		int y1 = Math.Min(h, ry + rh);
		for (int y = y0; y < y1; y++)
		{
			int row = y * w;
			for (int x = x0; x < x1; x++)
			{
				buf[row + x] = c;
			}
		}
	}

	private static void BlendRect(Color[] buf, int w, int h, int rx, int ry, int rw, int rh, Color overlay)
	{
		float a = overlay.A / 255f;
		int x0 = Math.Max(0, rx);
		int y0 = Math.Max(0, ry);
		int x1 = Math.Min(w, rx + rw);
		int y1 = Math.Min(h, ry + rh);
		for (int y = y0; y < y1; y++)
		{
			int row = y * w;
			for (int x = x0; x < x1; x++)
			{
				Color dst = buf[row + x];
				if (dst.A == 0)
				{
					continue;
				}
				buf[row + x] = Color.Lerp(dst, new Color(overlay.R, overlay.G, overlay.B, (byte)255), a);
			}
		}
	}

	private static void DrawRectOutline(Color[] buf, int w, int h, int rx, int ry, int rw, int rh, Color c)
	{
		FillRect(buf, w, h, rx, ry, rw, 1, c);
		FillRect(buf, w, h, rx, ry + rh - 1, rw, 1, c);
		FillRect(buf, w, h, rx, ry, 1, rh, c);
		FillRect(buf, w, h, rx + rw - 1, ry, 1, rh, c);
	}

	private static void FillEllipse(Color[] buf, int w, int h, int cx, int cy, int rx, int ry, Color c)
	{
		if (rx <= 0 || ry <= 0)
		{
			return;
		}
		int x0 = Math.Max(0, cx - rx);
		int x1 = Math.Min(w - 1, cx + rx);
		int y0 = Math.Max(0, cy - ry);
		int y1 = Math.Min(h - 1, cy + ry);
		float rx2 = rx * rx;
		float ry2 = ry * ry;
		for (int y = y0; y <= y1; y++)
		{
			float dy = y - cy;
			float ny = dy * dy / ry2;
			int row = y * w;
			for (int x = x0; x <= x1; x++)
			{
				float dx = x - cx;
				if (dx * dx / rx2 + ny <= 1.0f)
				{
					buf[row + x] = c;
				}
			}
		}
	}

	private static void FillTriangle(Color[] buf, int w, int h, int x0, int y0, int x1, int y1, int x2, int y2, Color c)
	{
		int minX = Math.Max(0, Math.Min(x0, Math.Min(x1, x2)));
		int maxX = Math.Min(w - 1, Math.Max(x0, Math.Max(x1, x2)));
		int minY = Math.Max(0, Math.Min(y0, Math.Min(y1, y2)));
		int maxY = Math.Min(h - 1, Math.Max(y0, Math.Max(y1, y2)));
		for (int y = minY; y <= maxY; y++)
		{
			for (int x = minX; x <= maxX; x++)
			{
				int e0 = (x - x1) * (y0 - y1) - (x0 - x1) * (y - y1);
				int e1 = (x - x2) * (y1 - y2) - (x1 - x2) * (y - y2);
				int e2 = (x - x0) * (y2 - y0) - (x2 - x0) * (y - y0);
				bool hasNeg = e0 < 0 || e1 < 0 || e2 < 0;
				bool hasPos = e0 > 0 || e1 > 0 || e2 > 0;
				if (!(hasNeg && hasPos))
				{
					buf[y * w + x] = c;
				}
			}
		}
	}
}
