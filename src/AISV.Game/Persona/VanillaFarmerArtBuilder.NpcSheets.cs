using System;
using System.Buffers;
using System.Collections.Generic;
using AISV.Core.Looks;
using AISV.Core.Persona;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;

namespace AISV.Game.Persona;

public sealed partial class VanillaFarmerArtBuilder
{
	private const int BaldVanillaHairId = 52; // SDV 1.6.15 实测 100% 光头（0 个不透明像素），杜绝原版农夫长发垂落穿帮
	private const int HairPaletteMaxL1Dist = 24;

	private const int NpcBakeRowTopY = 32;
	private const int NpcBakeRowBottomY = 224;
	private const int NpcBakeStripOriginX = 16;
	private const int NpcBakeStripWidth = 224; // 3 唯一帧槽 [16..80), [96..160), [176..240)，左右各留 16px 缓冲
	private const int NpcBakeBodyStripPixels = NpcBakeStripWidth * BakedCellH;
	private const int SingleBakedCellPixels = BakedCellW * BakedCellH;
	private const int SingleLogicalCellPixels = CellW * CellH;

	private static readonly int[] NpcBakeUniqueCols = { 0, 1, 3 };
	private static readonly int[] NpcBakeSlotX = { 16, 96, 176 };
	private static readonly int[] HairBfsDx = { 0, -1, 1, -1, 1 };
	private static readonly int[] HairBfsDy = { 1, 1, 1, 0, 0 };

	/// <summary>可选原版干净 64×128 非冬季基础行走图提供器（供看衣猜人保头全身换装预览复用，避免从已被修改的贴图采样）。</summary>
	public Func<string, Color[]?>? UnmodifiedNpcBaseSheetProvider { get; set; }

	/// <summary>解析可选 #RRGGBB 颜色字符串，空值或非法格式返回 null。</summary>
	public static Color? ParseOptionalHex(string? hex)
	{
		if (string.IsNullOrWhiteSpace(hex))
		{
			return null;
		}
		return CustomNpcStudioRules.TryParseHexColor(hex, out byte r, out byte g, out byte b)
			? new Color(r, g, b)
			: null;
	}

	/// <summary>
	/// 离线烘焙步行成年村民的 64×128 四向四帧保头全身换装行走图（纯 RAM 像素输出）：
	/// 仅用光头 Farmer 烘焙颈下服装与肢体，再把原版村民真实头脸与垂发/胡须精准叠合到顶层，最后纯 CPU 叠戴原版帽饰。
	/// 严禁在 <c>OnAssetRequested</c> 或 <c>Rendered*</c> 中调用；缺少干净 64×128 原版底图时直接返回 <c>false</c>。
	/// </summary>
	public bool TryBakeNpcFullOutfitSheet(
		GraphicsDevice gd,
		NpcFullOutfitVisualSpec? spec,
		Color[]? cleanNpcSheet64x128,
		out Color[] sheet64x128)
	{
		sheet64x128 = Array.Empty<Color>();
		if (_disposed
			|| gd == null
			|| gd.IsDisposed
			|| spec == null
			|| string.IsNullOrWhiteSpace(spec.NpcName)
			|| cleanNpcSheet64x128 is not { Length: SpriteW * SpriteH }
			|| Game1.player == null
			|| Game1.content == null
			|| FarmerRenderer.hairStylesTexture == null)
		{
			return false;
		}

		if (!NpcOutfitCatalog.TryGetIdentity(spec.NpcName, out NpcVanillaIdentity identity))
		{
			return false;
		}
		if (!HasValidPixelContentRange(cleanNpcSheet64x128, SpriteW * SpriteH, minOpaque: 64))
		{
			return false;
		}

		Color? shirtColor = ParseOptionalHex(spec.ShirtColorHex);
		Color? pantsColor = ParseOptionalHex(spec.PantsColorHex);
		CustomNpcAppearance app = BuildBaldBodyAppearance(identity, spec.ShirtId, spec.PantsId, spec.PantsColorHex);

		VanillaCreatorCatalog catalog = GetCatalog();
		Farmer? fake = PrepareFakeFarmer(gd, app, catalog);
		if (fake == null)
		{
			return false;
		}

		Clothing? wornShirt = TryCreateClothingItem(spec.ShirtId, ItemRegistry.type_shirt, Clothing.ClothesType.SHIRT, shirtColor);
		Clothing? wornPants = TryCreateClothingItem(spec.PantsId, ItemRegistry.type_pants, Clothing.ClothesType.PANTS, pantsColor);

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool prevUiDraw = FarmerRenderer.isDrawingForUI;
		bool batchActive = false;
		SpriteBatch? sb = null;
		Color[] stripBuf = ArrayPool<Color>.Shared.Rent(NpcBakeBodyStripPixels);
		Color[] outPixels = new Color[SpriteW * SpriteH];
		bool gpuBaked = false;

		try
		{
			ApplyBaldBodyClothing(fake, spec.ShirtId, spec.PantsId, wornShirt, wornPants, pantsColor);

			FarmerRenderer.isDrawingForUI = true;
			RenderTarget2D rt = EnsureTarget(gd);
			sb = EnsureBatch(gd);

			// 分两趟烘焙颈下身体（Pass 0 = 南/东，Pass 1 = 北/西）：无帽无需头部余量移位，仅绘 3 个唯一帧（col 0/1/3）后复用 col 0 -> col 2。
			for (int pass = 0; pass < 2; pass++)
			{
				int rowA = pass * 2;
				int rowB = rowA + 1;

				gd.SetRenderTarget(rt);
				gd.Viewport = new Viewport(0, 0, BakedSheetW, BakedSheetH);
				gd.Clear(Color.Transparent);

				sb.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
				batchActive = true;

				DrawNpcBakeRow(sb, fake, rowA, NpcBakeRowTopY);
				DrawNpcBakeRow(sb, fake, rowB, NpcBakeRowBottomY);

				sb.End();
				batchActive = false;

				gd.SetRenderTargets(prevTargets);
				gd.Viewport = prevViewport;

				ReadAndDownsampleNpcBodyRow(rt, NpcBakeRowTopY, stripBuf, outPixels, rowA);
				ReadAndDownsampleNpcBodyRow(rt, NpcBakeRowBottomY, stripBuf, outPixels, rowB);
			}

			gpuBaked = true;
		}
		catch (Exception ex)
		{
			_log.Debug($"离屏烘焙 NPC 全身换装身体层（{spec.NpcName}）失败：{ex.Message}");
			return false;
		}
		finally
		{
			FarmerRenderer.isDrawingForUI = prevUiDraw;
			if (batchActive && sb != null && !sb.IsDisposed)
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
					// 设备重置或丢失时忽略恢复异常。
				}
			}
			try
			{
				fake.hat.Value = null;
				fake.shirtItem.Value = null;
				fake.pantsItem.Value = null;
				fake.FarmerRenderer.MarkSpriteDirty();
			}
			catch
			{
				// 忽略临时农夫复位异常。
			}
			_lastBaseTexSignature = null;
			ArrayPool<Color>.Shared.Return(stripBuf);
		}

		if (!gpuBaked)
		{
			return false;
		}

		// 清除每格裸露的光头 Farmer 头部像素，仅保留领口上方 1px 颈部肤色桥接，杜绝高个村民下巴与衣领间出现透明缝。
		for (int row = 0; row < 4; row++)
		{
			int[] frames = RowFrames[row];
			for (int col = 0; col < 4; col++)
			{
				int syDraw = ResolveFarmerBodyCutY(frames[col], identity.IsFemale);
				ClearBakedFarmerHeadInCell(outPixels, SpriteW, col * CellW, row * CellH, syDraw);
			}
		}

		// 从原版背面静立帧（Row 2, Col 0）提取纯发色板，并将原版真实头脸 + 垂发/胡须叠合到全部 4×4 格顶层。
		List<Color>? hairPalette = identity.HairDrop > 0
			? ExtractNpcHairPalette(cleanNpcSheet64x128, identity.CutUp)
			: null;

		for (int row = 0; row < 4; row++)
		{
			int baseCut = row == 0 ? identity.CutDown : row == 2 ? identity.CutUp : identity.CutSide;
			for (int col = 0; col < 4; col++)
			{
				int bobY = (col == 1 || col == 3) ? 1 : 0;
				int cutY = Math.Clamp(baseCut + bobY, 1, CellH);
				CompositeNpcHeadAndHairCell(
					cleanNpcSheet64x128,
					SpriteW,
					col * CellW,
					row * CellH,
					outPixels,
					SpriteW,
					col * CellW,
					row * CellH,
					cutY,
					identity.HairDrop,
					identity.HeadShiftY,
					hairPalette);
			}
		}

		// 纯 CPU 将原版 20×80 帽饰四向精确叠戴到全部 4×4 格头顶。
		if (!string.IsNullOrWhiteSpace(spec.HatId))
		{
			TryStampVanillaHatOntoSheet(spec.HatId, identity, outPixels);
		}

		if (!HasValidPixelContent(outPixels, minOpaque: 64, minLit: 32))
		{
			return false;
		}

		sheet64x128 = outPixels;
		return true;
	}

	/// <summary>
	/// 为「看衣猜人」预览画布（24×36）合成保头 NPC 全身换装正面帧：
	/// 仅 GPU 烘焙单帧（Down-0）光头身体层，叠合原版真实头脸与垂发/胡须到 <paramref name="bodyCanvas"/>，
	/// 并将正面帽饰独立写入 <paramref name="hatCanvas"/>，同时无缝支持剪影与全彩揭晓两种模式。
	/// </summary>
	private bool TryComposeNpcFullOutfitPreviewCanvas(GraphicsDevice gd, OutfitVisualSpec spec, Color[] bodyCanvas, Color[] hatCanvas)
	{
		if (_disposed
			|| gd == null
			|| gd.IsDisposed
			|| spec == null
			|| string.IsNullOrWhiteSpace(spec.NpcName)
			|| Game1.player == null
			|| Game1.content == null
			|| FarmerRenderer.hairStylesTexture == null)
		{
			return false;
		}

		if (!NpcOutfitCatalog.TryGetIdentity(spec.NpcName, out NpcVanillaIdentity identity))
		{
			return false;
		}

		if (!TryAcquireCleanNpcBaseSheet(identity.NpcName, out Color[] cleanBase, out Color[]? rentedCleanBase))
		{
			return false;
		}

		try
		{
			Color pantsColor = spec.PantsTint ?? DefaultPantsColor;
			string pantsHex = $"#{pantsColor.R:X2}{pantsColor.G:X2}{pantsColor.B:X2}";
			CustomNpcAppearance app = BuildBaldBodyAppearance(identity, spec.ShirtId, spec.PantsId, pantsHex);

			VanillaCreatorCatalog catalog = GetCatalog();
			Farmer? fake = PrepareFakeFarmer(gd, app, catalog);
			if (fake == null)
			{
				return false;
			}

			Clothing? wornShirt = TryCreateClothingItem(spec.ShirtId, ItemRegistry.type_shirt, Clothing.ClothesType.SHIRT, spec.ShirtTint);
			Clothing? wornPants = TryCreateClothingItem(spec.PantsId, ItemRegistry.type_pants, Clothing.ClothesType.PANTS, spec.PantsTint);

			RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
			Viewport prevViewport = gd.Viewport;
			bool prevUiDraw = FarmerRenderer.isDrawingForUI;
			bool batchActive = false;
			SpriteBatch? sb = null;
			Color[] cellRt = ArrayPool<Color>.Shared.Rent(SingleBakedCellPixels);
			Color[] bodyCell = ArrayPool<Color>.Shared.Rent(SingleLogicalCellPixels);

			try
			{
				ApplyBaldBodyClothing(fake, spec.ShirtId, spec.PantsId, wornShirt, wornPants, spec.PantsTint);

				FarmerRenderer.isDrawingForUI = true;
				RenderTarget2D rt = EnsureTarget(gd);
				sb = EnsureBatch(gd);

				gd.SetRenderTarget(rt);
				gd.Viewport = new Viewport(0, 0, BakedSheetW, BakedSheetH);
				gd.Clear(Color.Transparent);

				sb.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
				batchActive = true;

				fake.faceDirection(2);
				fake.currentEyes = 0;
				fake.FarmerSprite.setCurrentSingleFrame(0, 32000, secondaryArm: false, flip: false);
				fake.FarmerRenderer.draw(
					sb,
					fake.FarmerSprite.CurrentAnimationFrame,
					fake.FarmerSprite.CurrentFrame,
					fake.FarmerSprite.SourceRect,
					new Vector2(32f, 32f),
					Vector2.Zero,
					0.5f,
					2,
					Color.White,
					0f,
					1f,
					fake);

				sb.End();
				batchActive = false;

				gd.SetRenderTargets(prevTargets);
				gd.Viewport = prevViewport;

				rt.GetData(0, new Rectangle(32, 32, BakedCellW, BakedCellH), cellRt, 0, SingleBakedCellPixels);
				DownsampleRegion4x(cellRt, BakedCellW, bodyCell, CellW, CellH);

				int syDraw = 15 + (identity.IsFemale ? 1 : 0);
				ClearBakedFarmerHeadInCell(bodyCell, CellW, cellBaseX: 0, cellBaseY: 0, syDraw);

				List<Color>? hairPalette = identity.HairDrop > 0
					? ExtractNpcHairPalette(cleanBase, identity.CutUp)
					: null;
				int cutY = Math.Clamp(identity.CutDown, 1, CellH);
				CompositeNpcHeadAndHairCell(
					cleanBase,
					SpriteW,
					srcCellX: 0,
					srcCellY: 0,
					bodyCell,
					CellW,
					dstCellX: 0,
					dstCellY: 0,
					cutY,
					identity.HairDrop,
					identity.HeadShiftY,
					hairPalette);

				if (!HasValidPixelContentRange(bodyCell, SingleLogicalCellPixels, minOpaque: 24))
				{
					return false;
				}

				CopyFrontCellToBodyCanvas(bodyCell, bodyCanvas);

				if (!string.IsNullOrWhiteSpace(spec.HatId))
				{
					TryStampVanillaFrontHatWithAnchor(spec.HatId, identity.HatAnchorY + identity.HeadShiftY, hatCanvas);
				}

				return true;
			}
			catch (Exception ex)
			{
				_log.Debug($"离屏合成 NPC 全身穿搭预览（{identity.NpcName}）失败：{ex.Message}");
				return false;
			}
			finally
			{
				FarmerRenderer.isDrawingForUI = prevUiDraw;
				if (batchActive && sb != null && !sb.IsDisposed)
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
						// 设备重置或丢失时忽略恢复异常。
					}
				}
				try
				{
					fake.hat.Value = null;
					fake.shirtItem.Value = null;
					fake.pantsItem.Value = null;
					fake.FarmerRenderer.MarkSpriteDirty();
				}
				catch
				{
					// 忽略临时农夫复位异常。
				}
				_lastBaseTexSignature = null;
				ArrayPool<Color>.Shared.Return(bodyCell);
				ArrayPool<Color>.Shared.Return(cellRt);
			}
		}
		finally
		{
			if (rentedCleanBase != null)
			{
				ArrayPool<Color>.Shared.Return(rentedCleanBase);
			}
		}
	}

	private static CustomNpcAppearance BuildBaldBodyAppearance(
		NpcVanillaIdentity identity,
		string? shirtId,
		string? pantsId,
		string? pantsColorHex)
	{
		return new CustomNpcAppearance
		{
			UseVanillaCreator = true,
			Gender = identity.IsFemale ? "Female" : "Male",
			VanillaSkin = identity.SkinIndex,
			VanillaHair = BaldVanillaHairId,
			VanillaHairColorHex = identity.HairColorHex,
			VanillaEyeColorHex = identity.EyeColorHex,
			VanillaAccessory = -1,
			VanillaShirtId = !string.IsNullOrWhiteSpace(shirtId)
				? StripQualifier(shirtId)
				: CustomNpcStudioRules.DefaultVanillaShirtId,
			VanillaPantsId = !string.IsNullOrWhiteSpace(pantsId)
				? StripQualifier(pantsId)
				: CustomNpcStudioRules.DefaultVanillaPantsId,
			VanillaPantsColorHex = !string.IsNullOrWhiteSpace(pantsColorHex)
				? pantsColorHex.Trim()
				: CustomNpcStudioRules.DefaultVanillaPantsColorHex
		};
	}

	private void ApplyBaldBodyClothing(
		Farmer fake,
		string? shirtId,
		string? pantsId,
		Clothing? wornShirt,
		Clothing? wornPants,
		Color? pantsColor)
	{
		fake.hat.Value = null;
		fake.changeHairStyle(BaldVanillaHairId);
		fake.changeAccessory(-1);
		fake.shirtItem.Value = wornShirt;
		fake.pantsItem.Value = wornPants;
		if (wornShirt == null && !string.IsNullOrWhiteSpace(shirtId))
		{
			fake.changeShirt(StripQualifier(shirtId));
		}
		if (wornPants == null && !string.IsNullOrWhiteSpace(pantsId))
		{
			fake.changePantStyle(StripQualifier(pantsId));
		}
		if (pantsColor.HasValue && (wornPants == null || wornPants.dyeable.Value))
		{
			fake.changePantsColor(pantsColor.Value);
		}
		fake.FarmerRenderer.MarkSpriteDirty();
		_lastBaseTexSignature = null;
	}

	private static void DrawNpcBakeRow(SpriteBatch sb, Farmer fake, int row, int drawY)
	{
		int facing = RowFacings[row];
		bool flip = RowFlips[row];
		int[] frames = RowFrames[row];

		for (int slot = 0; slot < NpcBakeUniqueCols.Length; slot++)
		{
			int col = NpcBakeUniqueCols[slot];
			fake.faceDirection(facing);
			fake.currentEyes = 0;
			fake.FarmerSprite.setCurrentSingleFrame(frames[col], 32000, secondaryArm: false, flip: flip);
			fake.FarmerRenderer.draw(
				sb,
				fake.FarmerSprite.CurrentAnimationFrame,
				fake.FarmerSprite.CurrentFrame,
				fake.FarmerSprite.SourceRect,
				new Vector2(NpcBakeSlotX[slot], drawY),
				Vector2.Zero,
				0.5f,
				facing,
				Color.White,
				0f,
				1f,
				fake);
		}
	}

	private static void ReadAndDownsampleNpcBodyRow(
		RenderTarget2D rt,
		int stripY,
		Color[] stripBuf,
		Color[] outPixels,
		int dstRow)
	{
		rt.GetData(
			0,
			new Rectangle(NpcBakeStripOriginX, stripY, NpcBakeStripWidth, BakedCellH),
			stripBuf,
			0,
			NpcBakeBodyStripPixels);
		for (int slot = 0; slot < NpcBakeUniqueCols.Length; slot++)
		{
			int col = NpcBakeUniqueCols[slot];
			int localOffsetX = NpcBakeSlotX[slot] - NpcBakeStripOriginX;
			DownsampleBodyCellFromStrip4x(stripBuf, NpcBakeStripWidth, localOffsetX, outPixels, col, dstRow);
		}
		CopyCellInSheet(outPixels, srcCol: 0, dstCol: 2, row: dstRow);
	}

	private static void DownsampleBodyCellFromStrip4x(
		Color[] strip,
		int stripStride,
		int srcOffsetX,
		Color[] dst64x128,
		int dstCol,
		int dstRow)
	{
		int dstBaseX = dstCol * CellW;
		int dstBaseY = dstRow * CellH;
		for (int y = 0; y < CellH; y++)
		{
			int syBase = y * 4;
			int dstRowStart = (dstBaseY + y) * SpriteW + dstBaseX;
			for (int x = 0; x < CellW; x++)
			{
				int sxBase = srcOffsetX + x * 4;
				Color picked = strip[(syBase + 1) * stripStride + (sxBase + 1)];
				if (picked.A == 0)
				{
					picked = FindOpaqueInBlock4x4(strip, stripStride, sxBase, syBase);
				}
				dst64x128[dstRowStart + x] = picked;
			}
		}
	}

	private static void CopyCellInSheet(Color[] sheet64x128, int srcCol, int dstCol, int row)
	{
		int srcBaseX = srcCol * CellW;
		int dstBaseX = dstCol * CellW;
		int baseY = row * CellH;
		for (int y = 0; y < CellH; y++)
		{
			int rowStart = (baseY + y) * SpriteW;
			Array.Copy(sheet64x128, rowStart + srcBaseX, sheet64x128, rowStart + dstBaseX, CellW);
		}
	}

	private static int ResolveFarmerBodyCutY(int frame, bool isFemale)
	{
		int[]? offsets = FarmerRenderer.featureYOffsetPerFrame;
		int featY = (offsets != null && frame >= 0 && frame < offsets.Length) ? offsets[frame] : 1;
		return Math.Clamp(14 + featY + (isFemale ? 1 : 0), 1, CellH);
	}

	private static void ClearBakedFarmerHeadInCell(Color[] buf, int stride, int cellBaseX, int cellBaseY, int syDraw)
	{
		int maxY = Math.Min(syDraw, CellH);
		for (int y = 0; y < maxY; y++)
		{
			int rowStart = (cellBaseY + y) * stride + cellBaseX;
			bool isNeckRow = y == syDraw - 1;
			for (int x = 0; x < CellW; x++)
			{
				if (isNeckRow && x >= 5 && x <= 10)
				{
					continue;
				}
				buf[rowStart + x] = Color.Transparent;
			}
		}
	}

	private static List<Color> ExtractNpcHairPalette(Color[] cleanSheet64x128, int cutUp)
	{
		int clampedCutUp = Math.Clamp(cutUp, 1, CellH);
		List<Color> palette = new(16);
		const int upRowBaseY = 2 * CellH;
		for (int y = 0; y < clampedCutUp; y++)
		{
			int rowOffset = (upRowBaseY + y) * SpriteW;
			for (int x = 0; x < CellW; x++)
			{
				Color c = cleanSheet64x128[rowOffset + x];
				if (c.A == 0)
				{
					continue;
				}
				Color rgb = NormalizeOpaqueRgb(c);
				uint packed = rgb.PackedValue;
				bool exists = false;
				for (int i = 0; i < palette.Count; i++)
				{
					if (palette[i].PackedValue == packed)
					{
						exists = true;
						break;
					}
				}
				if (!exists)
				{
					palette.Add(rgb);
				}
			}
		}
		return palette;
	}

	private static Color NormalizeOpaqueRgb(Color c)
	{
		if (c.A == 255)
		{
			return c;
		}
		return new Color(
			Math.Min(255, c.R * 255 / c.A),
			Math.Min(255, c.G * 255 / c.A),
			Math.Min(255, c.B * 255 / c.A),
			255);
	}

	private static bool MatchesHairPalette(Color px, List<Color> hairPalette, int maxL1Dist)
	{
		if (px.A == 0 || hairPalette.Count == 0)
		{
			return false;
		}
		int r = px.A == 255 ? px.R : Math.Min(255, px.R * 255 / px.A);
		int g = px.A == 255 ? px.G : Math.Min(255, px.G * 255 / px.A);
		int b = px.A == 255 ? px.B : Math.Min(255, px.B * 255 / px.A);
		for (int i = 0; i < hairPalette.Count; i++)
		{
			Color p = hairPalette[i];
			if (Math.Abs(r - p.R) + Math.Abs(g - p.G) + Math.Abs(b - p.B) <= maxL1Dist)
			{
				return true;
			}
		}
		return false;
	}

	private static void CompositeNpcHeadAndHairCell(
		Color[] srcSheet,
		int srcStride,
		int srcCellX,
		int srcCellY,
		Color[] dstBuf,
		int dstStride,
		int dstCellX,
		int dstCellY,
		int cutY,
		int hairDrop,
		int headShiftY,
		List<Color>? hairPalette)
	{
		int clampedCutY = Math.Clamp(cutY, 0, CellH);
		for (int y = 0; y < clampedCutY; y++)
		{
			int dstY = y + headShiftY;
			if (dstY < 0 || dstY >= CellH)
			{
				continue;
			}
			int srcRow = (srcCellY + y) * srcStride + srcCellX;
			int dstRow = (dstCellY + dstY) * dstStride + dstCellX;
			for (int x = 0; x < CellW; x++)
			{
				Color px = srcSheet[srcRow + x];
				if (px.A != 0)
				{
					dstBuf[dstRow + x] = BlendOverPremul(dstBuf[dstRow + x], px);
				}
			}
		}

		if (hairDrop <= 0 || hairPalette == null || hairPalette.Count == 0 || clampedCutY <= 0 || clampedCutY >= CellH)
		{
			return;
		}

		int maxHairY = Math.Min(CellH - 1, clampedCutY + hairDrop - 1);
		Span<bool> visited = stackalloc bool[CellW * CellH];
		Span<int> queue = stackalloc int[CellW * CellH];
		int head = 0;
		int tail = 0;

		int seedY = clampedCutY - 1;
		int seedRow = (srcCellY + seedY) * srcStride + srcCellX;
		for (int x = 0; x < CellW; x++)
		{
			Color px = srcSheet[seedRow + x];
			if (px.A != 0 && MatchesHairPalette(px, hairPalette, HairPaletteMaxL1Dist))
			{
				int idx = seedY * CellW + x;
				visited[idx] = true;
				queue[tail++] = idx;
			}
		}

		while (head < tail)
		{
			int cur = queue[head++];
			int cy = cur / CellW;
			int cx = cur - cy * CellW;

			for (int k = 0; k < HairBfsDx.Length; k++)
			{
				int nx = cx + HairBfsDx[k];
				int ny = cy + HairBfsDy[k];
				if (nx < 0 || nx >= CellW || ny < clampedCutY || ny > maxHairY)
				{
					continue;
				}
				int nIdx = ny * CellW + nx;
				if (visited[nIdx])
				{
					continue;
				}
				Color nc = srcSheet[(srcCellY + ny) * srcStride + (srcCellX + nx)];
				if (nc.A == 0 || !MatchesHairPalette(nc, hairPalette, HairPaletteMaxL1Dist))
				{
					continue;
				}
				visited[nIdx] = true;
				queue[tail++] = nIdx;

				int dstY = ny + headShiftY;
				if (dstY >= 0 && dstY < CellH)
				{
					int dstIdx = (dstCellY + dstY) * dstStride + (dstCellX + nx);
					dstBuf[dstIdx] = BlendOverPremul(dstBuf[dstIdx], nc);
				}
			}
		}
	}

	private static bool TryResolveHatTexture(string hatId, out ParsedItemData data, out Texture2D hatTex, out string normalized)
	{
		data = null!;
		hatTex = null!;
		normalized = NormalizeQualifiedId(hatId, ItemRegistry.type_hat);
		if (normalized.Length == 0)
		{
			return false;
		}

		ParsedItemData? parsed;
		try
		{
			parsed = ItemRegistry.GetDataOrErrorItem(normalized);
		}
		catch
		{
			return false;
		}
		if (parsed == null
			|| parsed.IsErrorItem
			|| !string.Equals(parsed.GetItemTypeId(), ItemRegistry.type_hat, StringComparison.Ordinal)
			|| parsed.SpriteIndex < 0)
		{
			return false;
		}

		// 借用原版共享图集读取，绝不 Dispose。
		Texture2D? tex = parsed.GetTexture();
		if (tex == null || tex.IsDisposed || tex.Format != SurfaceFormat.Color)
		{
			return false;
		}

		data = parsed;
		hatTex = tex;
		return true;
	}

	private void TryStampVanillaHatOntoSheet(string hatId, NpcVanillaIdentity identity, Color[] sheet64x128)
	{
		if (!TryResolveHatTexture(hatId, out ParsedItemData data, out Texture2D hatTex, out string normalized))
		{
			return;
		}

		int hatsPerRow = Math.Max(1, hatTex.Width / HatFrameSize);
		int srcBaseX = (data.SpriteIndex % hatsPerRow) * HatFrameSize;
		int srcBaseY = (data.SpriteIndex / hatsPerRow) * HatBlockHeight;
		if (srcBaseX < 0
			|| srcBaseY < 0
			|| srcBaseX + HatFrameSize > hatTex.Width
			|| srcBaseY + HatBlockHeight > hatTex.Height)
		{
			return;
		}

		int blockPixels = HatFrameSize * HatBlockHeight;
		Color[] hatPixels = ArrayPool<Color>.Shared.Rent(blockPixels);
		try
		{
			hatTex.GetData(0, new Rectangle(srcBaseX, srcBaseY, HatFrameSize, HatBlockHeight), hatPixels, 0, blockPixels);

			const int ox = -2;
			// 直接按校准后的眼高/发顶锚点落帽（超高礼帽顶部按单格边界自然裁切，绝不强行下压遮挡眼睛）。
			int baseOy = identity.HatAnchorY + identity.HeadShiftY;

			for (int row = 0; row < 4; row++)
			{
				// Characters 前 4 行顺序：下=0, 右=1, 上=2, 左=3；hats 顺序：下=0, 右=1, 左=2, 上=3。
				int hatRow = row switch
				{
					0 => 0,
					1 => 1,
					2 => 3,
					3 => 2,
					_ => 0
				};
				int hatRowBaseY = hatRow * HatFrameSize;
				int frameTop = row * CellH;
				int frameBottom = frameTop + CellH;

				for (int col = 0; col < 4; col++)
				{
					int bobY = (col == 1 || col == 3) ? 1 : 0;
					int frameLeft = col * CellW;
					int frameRight = frameLeft + CellW;
					int dstOriginX = frameLeft + ox;
					int dstOriginY = frameTop + baseOy + bobY;

					for (int hy = 0; hy < HatFrameSize; hy++)
					{
						int dy = dstOriginY + hy;
						if (dy < frameTop || dy >= frameBottom)
						{
							continue;
						}
						int srcRowOffset = (hatRowBaseY + hy) * HatFrameSize;
						int dstRowOffset = dy * SpriteW;

						for (int hx = 0; hx < HatFrameSize; hx++)
						{
							int dx = dstOriginX + hx;
							if (dx < frameLeft || dx >= frameRight)
							{
								continue;
							}
							Color src = hatPixels[srcRowOffset + hx];
							if (src.A == 0)
							{
								continue;
							}
							int dstIdx = dstRowOffset + dx;
							sheet64x128[dstIdx] = BlendOverPremul(sheet64x128[dstIdx], src);
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"叠绘帽饰 {normalized} 到全身换装图（{identity.NpcName}）失败：{ex.Message}");
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(hatPixels);
		}
	}

	private void TryStampVanillaFrontHatWithAnchor(string hatId, int anchorY, Color[] hatCanvas, int ox = -2)
	{
		if (!TryResolveHatTexture(hatId, out ParsedItemData data, out Texture2D hatTex, out string normalized))
		{
			return;
		}

		int hatsPerRow = Math.Max(1, hatTex.Width / HatFrameSize);
		int srcBaseX = (data.SpriteIndex % hatsPerRow) * HatFrameSize;
		int srcBaseY = (data.SpriteIndex / hatsPerRow) * HatBlockHeight;
		Rectangle srcRect = srcBaseX >= 0
			&& srcBaseY >= 0
			&& srcBaseX + HatFrameSize <= hatTex.Width
			&& srcBaseY + HatFrameSize <= hatTex.Height
			? new Rectangle(srcBaseX, srcBaseY, HatFrameSize, HatFrameSize)
			: Rectangle.Intersect(data.GetSourceRect(), hatTex.Bounds);

		if (srcRect.Width <= 0 || srcRect.Height <= 0 || srcRect.Width * srcRect.Height > 1024)
		{
			return;
		}

		int pixelCount = srcRect.Width * srcRect.Height;
		Color[] hatPixels = ArrayPool<Color>.Shared.Rent(pixelCount);
		try
		{
			hatTex.GetData(0, srcRect, hatPixels, 0, pixelCount);
			// 24x36 预览画布自带 4px 顶留白（LogicalNpcOffsetY = 4），直接按眼高/发顶锚点落帽，不因高帽下压遮眼。
			int oy = anchorY;

			int dstOriginX = LogicalNpcOffsetX + ox;
			int dstOriginY = LogicalNpcOffsetY + oy;
			for (int hy = 0; hy < srcRect.Height; hy++)
			{
				int dy = dstOriginY + hy;
				if (dy < 0 || dy >= LogicalCanvasH)
				{
					continue;
				}
				int srcRow = hy * srcRect.Width;
				int dstRow = dy * LogicalCanvasW;
				for (int hx = 0; hx < srcRect.Width; hx++)
				{
					int dx = dstOriginX + hx;
					if (dx < 0 || dx >= LogicalCanvasW)
					{
						continue;
					}
					Color c = hatPixels[srcRow + hx];
					if (c.A != 0)
					{
						hatCanvas[dstRow + dx] = BlendOverPremul(hatCanvas[dstRow + dx], c);
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"采样帽饰 {normalized} 正面帧失败：{ex.Message}");
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(hatPixels);
		}
	}

	private bool TryAcquireCleanNpcBaseSheet(string npcName, out Color[] cleanBase, out Color[]? rentedBuffer)
	{
		cleanBase = Array.Empty<Color>();
		rentedBuffer = null;

		Color[]? provided = TryInvokeBaseSheetProvider(npcName);
		if (provided is { Length: SpriteW * SpriteH } && HasValidPixelContentRange(provided, SpriteW * SpriteH, minOpaque: 64))
		{
			cleanBase = provided;
			return true;
		}

		Texture2D? spriteTex = TryLoadVillagerSpriteTexture(npcName, isBeachVariant: false, preferWinter: false);
		provided = TryInvokeBaseSheetProvider(npcName);
		if (provided is { Length: SpriteW * SpriteH } && HasValidPixelContentRange(provided, SpriteW * SpriteH, minOpaque: 64))
		{
			cleanBase = provided;
			return true;
		}

		if (spriteTex == null
			|| spriteTex.IsDisposed
			|| spriteTex.Format != SurfaceFormat.Color
			|| spriteTex.Width != SpriteW
			|| spriteTex.Height < SpriteH)
		{
			return false;
		}

		Color[] rented = ArrayPool<Color>.Shared.Rent(SpriteW * SpriteH);
		try
		{
			spriteTex.GetData(0, new Rectangle(0, 0, SpriteW, SpriteH), rented, 0, SpriteW * SpriteH);
			if (!HasValidPixelContentRange(rented, SpriteW * SpriteH, minOpaque: 64))
			{
				ArrayPool<Color>.Shared.Return(rented);
				return false;
			}
			cleanBase = rented;
			rentedBuffer = rented;
			return true;
		}
		catch (Exception ex)
		{
			ArrayPool<Color>.Shared.Return(rented);
			_log.Debug($"采样 NPC 基础行走图 {npcName} 失败：{ex.Message}");
			return false;
		}
	}

	private Color[]? TryInvokeBaseSheetProvider(string npcName)
	{
		if (UnmodifiedNpcBaseSheetProvider == null)
		{
			return null;
		}
		try
		{
			return UnmodifiedNpcBaseSheetProvider.Invoke(npcName);
		}
		catch (Exception ex)
		{
			_log.Debug($"读取 NPC {npcName} 原版干净 64×128 基础行走图失败：{ex.Message}");
			return null;
		}
	}
}
