using System;
using System.Buffers;
using System.Collections.Generic;
using AISV.Core.Looks;
using AISV.Core.Persona;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Pants;
using StardewValley.GameData.Shirts;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;

namespace AISV.Game.Persona;

/// <summary>穿搭可视化预览规格（供「看衣猜人」剪影/真身卡片与配件条渲染复用）。</summary>
public sealed record OutfitVisualSpec(
	string? HatId,
	string? ShirtId,
	string? PantsId,
	Color? ShirtTint = null,
	Color? PantsTint = null,
	string? NpcName = null,
	bool IsBeachVariant = false);

public sealed partial class VanillaFarmerArtBuilder
{
	public const int OutfitPreviewWidth = 96;
	public const int OutfitPreviewHeight = 128;
	public const int AccessoryStripWidth = 112;
	public const int AccessoryStripHeight = 36;

	private const int LogicalCanvasW = 24;
	private const int LogicalCanvasH = 36;
	private const int LogicalCanvasPixels = LogicalCanvasW * LogicalCanvasH;
	private const int LogicalNpcOffsetX = 4;
	private const int LogicalNpcOffsetY = 4;
	private const int PreviewPixelScale = 3;
	private const int PreviewDestOffsetX = (OutfitPreviewWidth - LogicalCanvasW * PreviewPixelScale) / 2;  // 12
	private const int PreviewDestOffsetY = (OutfitPreviewHeight - LogicalCanvasH * PreviewPixelScale) / 2; // 10

	private const int HatFrameSize = 20;
	private const int HatBlockHeight = HatFrameSize * 4;
	private const int BakedOutfitRegionW = LogicalCanvasW * 4; // 96
	private const int BakedOutfitRegionH = LogicalCanvasH * 4; // 144
	private const int BakedOutfitRegionPixels = BakedOutfitRegionW * BakedOutfitRegionH;

	private const int StripSlotSize = 32;
	private const int StripSlotGap = 4;
	private const int StripMarginX = 4;
	private const int StripMarginY = 2;

	private static readonly Color SilhouetteBodyBase = new(88, 52, 34);
	private static readonly Color SilhouetteBodyRim = new(132, 86, 56);
	private static readonly Color SilhouetteBodyDeep = new(74, 42, 26);
	private static readonly Color SilhouetteHatOutline = new(106, 66, 34);
	private static readonly Color SilhouetteHatMid = new(166, 114, 58);
	private static readonly Color SilhouetteHatBright = new(230, 180, 102);
	private static readonly Color SilhouetteHatHighlight = new(248, 220, 148);

	private static readonly Color StripSlotFill = new(255, 241, 206);
	private static readonly Color StripSlotBorder = new(150, 92, 48);
	private static readonly Color StripSlotTopLight = new(255, 250, 232);
	private static readonly Color StripSlotBottomShade = new(230, 194, 140);
	private static readonly Color StripEmptyFill = new(242, 214, 162);
	private static readonly Color StripEmptyDash = new(180, 132, 80);

	/// <summary>可选原版干净正面帧提供器：(npcName, preferWinter) =&gt; 16×32 像素数组，用于在 NPC 已被叠帽时绕过双层叠帽。</summary>
	public Func<string, bool, Color[]?>? UnmodifiedNpcFrontFrameProvider { get; set; }

	/// <summary>
	/// 生成 96×128 穿搭清晰像素预览纹理（支持暖木屋深棕剪影模式与全彩真身揭晓模式）。
	/// 严禁在 <c>Rendered*</c> 渲染事件中调用；应在 <c>Update</c> / <c>Reload</c> 等绘制外路径调用。
	/// 返回的新建 <see cref="Texture2D"/> 由调用方负责 <c>Dispose</c>，本方法绝不释放任何游戏共享图集。
	/// </summary>
	public Texture2D? BuildOutfitPreview(GraphicsDevice gd, OutfitVisualSpec? spec, bool silhouetteMode)
	{
		if (_disposed || gd == null || gd.IsDisposed || spec == null)
		{
			return null;
		}

		Color[] bodyCanvas = ArrayPool<Color>.Shared.Rent(LogicalCanvasPixels);
		Color[] hatCanvas = ArrayPool<Color>.Shared.Rent(LogicalCanvasPixels);
		Color[] output = ArrayPool<Color>.Shared.Rent(OutfitPreviewWidth * OutfitPreviewHeight);
		try
		{
			Array.Clear(bodyCanvas, 0, LogicalCanvasPixels);
			Array.Clear(hatCanvas, 0, LogicalCanvasPixels);
			Array.Clear(output, 0, OutfitPreviewWidth * OutfitPreviewHeight);

			bool hasFarmerClothes = !string.IsNullOrWhiteSpace(spec.ShirtId) || !string.IsNullOrWhiteSpace(spec.PantsId);
			bool hasNpc = !string.IsNullOrWhiteSpace(spec.NpcName);
			bool composed = false;

			if (hasNpc && !hasFarmerClothes)
			{
				composed = TryComposeNpcOutfitCanvas(spec.NpcName!.Trim(), spec.IsBeachVariant, spec.HatId, bodyCanvas, hatCanvas);
			}

			if (!composed && hasNpc && hasFarmerClothes && !spec.IsBeachVariant && NpcOutfitCatalog.SupportsFullBodyOutfit(spec.NpcName))
			{
				composed = TryComposeNpcFullOutfitPreviewCanvas(gd, spec, bodyCanvas, hatCanvas);
			}

			if (!composed)
			{
				composed = TryBakeFarmerOutfitCanvas(gd, spec, silhouetteMode, bodyCanvas, hatCanvas);
			}

			if (!composed && hasNpc)
			{
				composed = TryComposeNpcOutfitCanvas(spec.NpcName!.Trim(), spec.IsBeachVariant, spec.HatId, bodyCanvas, hatCanvas);
			}

			if (!composed)
			{
				composed = TryComposeHatOnlyFallbackCanvas(spec.HatId, bodyCanvas, hatCanvas);
			}

			if (!composed)
			{
				return null;
			}

			RenderLogicalCanvasToPreview(bodyCanvas, hatCanvas, silhouetteMode, output);

			Texture2D tex = new(gd, OutfitPreviewWidth, OutfitPreviewHeight);
			try
			{
				tex.SetData(output, 0, OutfitPreviewWidth * OutfitPreviewHeight);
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
		catch (Exception ex)
		{
			_log.Debug($"生成穿搭预览纹理失败：{ex.Message}");
			return null;
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(output);
			ArrayPool<Color>.Shared.Return(hatCanvas);
			ArrayPool<Color>.Shared.Return(bodyCanvas);
		}
	}

	/// <summary>
	/// 纯 CPU 合成 112×36（3 格 32×32 暖羊皮纸小框 + 4px 间距）横向服饰配件条。
	/// 仅借用 <see cref="ItemRegistry"/> 共享图集采样像素，零 GPU RT 切换，绝不释放共享图集；
	/// 返回纹理所有权交由调用方负责 <c>Dispose</c>。
	/// </summary>
	public Texture2D? BuildAccessoryStrip(GraphicsDevice gd, string? hatId, string? shirtId, string? pantsId)
		=> BuildAccessoryStrip(gd, hatId, shirtId, pantsId, shirtTint: null, pantsTint: null);

	/// <summary>
	/// 纯 CPU 合成带染色表现的 112×36 横向服饰配件条（可染色上衣与下装按真实染色叠加，不可染色花纹款保留原色）。
	/// </summary>
	public Texture2D? BuildAccessoryStrip(GraphicsDevice gd, string? hatId, string? shirtId, string? pantsId, Color? shirtTint, Color? pantsTint)
	{
		if (_disposed || gd == null || gd.IsDisposed)
		{
			return null;
		}

		int totalPixels = AccessoryStripWidth * AccessoryStripHeight;
		Color[] pixels = ArrayPool<Color>.Shared.Rent(totalPixels);
		try
		{
			Array.Clear(pixels, 0, totalPixels);

			DrawAccessorySlot(pixels, slotIndex: 0, NormalizeQualifiedId(hatId, ItemRegistry.type_hat));
			DrawAccessorySlot(pixels, slotIndex: 1, NormalizeQualifiedId(shirtId, ItemRegistry.type_shirt), shirtTint);
			DrawAccessorySlot(pixels, slotIndex: 2, NormalizeQualifiedId(pantsId, ItemRegistry.type_pants), pantsTint);

			Texture2D tex = new(gd, AccessoryStripWidth, AccessoryStripHeight);
			try
			{
				tex.SetData(pixels, 0, totalPixels);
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
		catch (Exception ex)
		{
			_log.Debug($"生成服饰配件条失败：{ex.Message}");
			return null;
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(pixels);
		}
	}

	// ================= NPC 纯 CPU 行走图 + 原版帽饰叠绘 =================

	private bool TryComposeNpcOutfitCanvas(string npcName, bool isBeachVariant, string? hatId, Color[] bodyCanvas, Color[] hatCanvas)
	{
		bool preferWinter = !isBeachVariant && string.Equals(Game1.currentSeason, "winter", StringComparison.OrdinalIgnoreCase);

		if (TryCopyProvidedCleanFrontFrame(npcName, isBeachVariant, preferWinter, bodyCanvas))
		{
			if (!string.IsNullOrWhiteSpace(hatId))
			{
				TryStampVanillaFrontHat(npcName, hatId, hatCanvas);
			}
			return true;
		}

		Texture2D? spriteTex = TryLoadVillagerSpriteTexture(npcName, isBeachVariant, preferWinter);
		if (spriteTex == null || spriteTex.IsDisposed || spriteTex.Format != SurfaceFormat.Color || spriteTex.Width < CellW || spriteTex.Height < CellH)
		{
			return false;
		}

		// 若加载 Characters/<Npc> 刚触发 NpcLooks 叠帽回调并填充了干净原版正面帧，则优先采用该无帽底图，防止冷缓存首帧双层叠帽。
		if (TryCopyProvidedCleanFrontFrame(npcName, isBeachVariant, preferWinter, bodyCanvas))
		{
			if (!string.IsNullOrWhiteSpace(hatId))
			{
				TryStampVanillaFrontHat(npcName, hatId, hatCanvas);
			}
			return true;
		}

		Color[] cellPixels = ArrayPool<Color>.Shared.Rent(CellW * CellH);
		try
		{
			spriteTex.GetData(0, new Rectangle(0, 0, CellW, CellH), cellPixels, 0, CellW * CellH);
			if (!HasValidPixelContentRange(cellPixels, CellW * CellH, minOpaque: 24))
			{
				return false;
			}

			CopyFrontCellToBodyCanvas(cellPixels, bodyCanvas);

			if (!string.IsNullOrWhiteSpace(hatId))
			{
				TryStampVanillaFrontHat(npcName, hatId, hatCanvas);
			}

			return true;
		}
		catch (Exception ex)
		{
			_log.Debug($"采样 NPC 行走图 {npcName} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(cellPixels);
		}
	}

	private bool TryCopyProvidedCleanFrontFrame(string npcName, bool isBeachVariant, bool preferWinter, Color[] bodyCanvas)
	{
		if (isBeachVariant || UnmodifiedNpcFrontFrameProvider == null)
		{
			return false;
		}
		try
		{
			Color[]? cleanFrame = UnmodifiedNpcFrontFrameProvider.Invoke(npcName, preferWinter);
			if (cleanFrame is { Length: >= CellW * CellH }
				&& HasValidPixelContentRange(cleanFrame, CellW * CellH, minOpaque: 24))
			{
				CopyFrontCellToBodyCanvas(cleanFrame, bodyCanvas);
				return true;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取 NPC {npcName} 无帽原版正面帧失败：{ex.Message}");
		}
		return false;
	}

	private static void CopyFrontCellToBodyCanvas(Color[] cellPixels, Color[] bodyCanvas)
	{
		for (int y = 0; y < CellH; y++)
		{
			int dstRow = (LogicalNpcOffsetY + y) * LogicalCanvasW + LogicalNpcOffsetX;
			int srcRow = y * CellW;
			for (int x = 0; x < CellW; x++)
			{
				bodyCanvas[dstRow + x] = cellPixels[srcRow + x];
			}
		}
	}

	private static Texture2D? TryLoadVillagerSpriteTexture(string npcName, bool isBeachVariant, bool preferWinter)
	{
		if (Game1.content != null)
		{
			if (isBeachVariant)
			{
				Texture2D? beach = TryLoadContentTexture($"Characters/{npcName}_Beach");
				if (beach != null)
				{
					return beach;
				}
			}
			else if (preferWinter)
			{
				Texture2D? winter = TryLoadContentTexture($"Characters/{npcName}_Winter");
				if (winter != null)
				{
					return winter;
				}
			}

			Texture2D? direct = TryLoadContentTexture($"Characters/{npcName}");
			if (direct != null)
			{
				return direct;
			}

			try
			{
				if (Game1.characterData != null
					&& Game1.characterData.TryGetValue(npcName, out CharacterData? data)
					&& !string.IsNullOrWhiteSpace(data?.TextureName))
				{
					string key = NormalizeCharacterTextureKey(data.TextureName);
					if (isBeachVariant)
					{
						Texture2D? dataBeach = TryLoadContentTexture($"Characters/{key}_Beach");
						if (dataBeach != null)
						{
							return dataBeach;
						}
					}
					else if (preferWinter)
					{
						Texture2D? dataWinter = TryLoadContentTexture($"Characters/{key}_Winter");
						if (dataWinter != null)
						{
							return dataWinter;
						}
					}
					Texture2D? dataTex = TryLoadContentTexture($"Characters/{key}");
					if (dataTex != null)
					{
						return dataTex;
					}
				}
			}
			catch
			{
				// 忽略查表异常，继续尝试实时 NPC 实例贴图。
			}
		}

		try
		{
			NPC? live = Game1.getCharacterFromName(npcName);
			if (live?.Sprite?.Texture is { IsDisposed: false } liveTex)
			{
				return liveTex;
			}
		}
		catch
		{
			// 忽略实时 NPC 贴图异常。
		}

		return null;
	}

	private static Texture2D? TryLoadContentTexture(string assetName)
	{
		try
		{
			if (Game1.content != null && Game1.content.DoesAssetExist<Texture2D>(assetName))
			{
				Texture2D tex = Game1.content.Load<Texture2D>(assetName);
				if (tex != null && !tex.IsDisposed)
				{
					return tex;
				}
			}
		}
		catch
		{
			// 资产缺失或不可用时安全返回 null。
		}
		return null;
	}

	private void TryStampVanillaFrontHat(string npcName, string hatId, Color[] hatCanvas)
	{
		(int ox, int baseOy) = ResolveNpcHatAnchor(npcName);
		TryStampVanillaFrontHatWithAnchor(hatId, baseOy, hatCanvas, ox);
	}

	private static (int Ox, int Oy) ResolveNpcHatAnchor(string npc)
	{
		if (NpcOutfitCatalog.TryGetIdentity(npc, out NpcVanillaIdentity id))
		{
			return (-2, id.HatAnchorY);
		}
		return npc.Equals("George", StringComparison.OrdinalIgnoreCase) ? (-2, -1) : (-2, -2);
	}

	// ================= 离线 Farmer RenderTarget2D 管线 =================

	private bool TryBakeFarmerOutfitCanvas(GraphicsDevice gd, OutfitVisualSpec spec, bool silhouetteMode, Color[] bodyCanvas, Color[] hatCanvas)
	{
		if (Game1.player == null || Game1.content == null || FarmerRenderer.hairStylesTexture == null)
		{
			return false;
		}

		VanillaCreatorCatalog catalog = GetCatalog();
		CustomNpcAppearance baseApp = BuildBaseAppearanceForOutfit(spec);
		Farmer? fake = PrepareFakeFarmer(gd, baseApp, catalog);
		if (fake == null)
		{
			return false;
		}

		Hat? wornHat = TryCreateHatItem(spec.HatId);
		Clothing? wornShirt = TryCreateClothingItem(spec.ShirtId, ItemRegistry.type_shirt, Clothing.ClothesType.SHIRT, spec.ShirtTint);
		Clothing? wornPants = TryCreateClothingItem(spec.PantsId, ItemRegistry.type_pants, Clothing.ClothesType.PANTS, spec.PantsTint);

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool prevUiDraw = FarmerRenderer.isDrawingForUI;
		bool batchActive = false;
		SpriteBatch? sb = null;
		Color[] bodyRt = ArrayPool<Color>.Shared.Rent(BakedOutfitRegionPixels);
		Color[] fullRt = ArrayPool<Color>.Shared.Rent(BakedOutfitRegionPixels);
		Color[] fullLogical = ArrayPool<Color>.Shared.Rent(LogicalCanvasPixels);

		try
		{
			fake.hat.Value = null;
			fake.shirtItem.Value = wornShirt;
			fake.pantsItem.Value = wornPants;
			if (wornShirt == null && !string.IsNullOrWhiteSpace(spec.ShirtId))
			{
				fake.changeShirt(StripQualifier(spec.ShirtId));
			}
			if (wornPants == null && !string.IsNullOrWhiteSpace(spec.PantsId))
			{
				fake.changePantStyle(StripQualifier(spec.PantsId));
			}
			if (spec.PantsTint.HasValue && (wornPants == null || wornPants.dyeable.Value))
			{
				fake.changePantsColor(spec.PantsTint.Value);
			}
			fake.FarmerRenderer.MarkSpriteDirty();
			_lastBaseTexSignature = null;

			FarmerRenderer.isDrawingForUI = true;
			RenderTarget2D rt = EnsureTarget(gd);
			sb = EnsureBatch(gd);

			gd.SetRenderTarget(rt);
			gd.Viewport = new Viewport(0, 0, BakedSheetW, BakedSheetH);
			gd.Clear(Color.Transparent);

			sb.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
			batchActive = true;

			// 格 A（32, 32）：不戴帽的农夫正面站立身形
			fake.faceDirection(2);
			fake.currentEyes = 0;
			fake.hat.Value = null;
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

			// 格 B（144, 32）：戴上真实 Hat 的完整正面造型（用于像素差分精准分离帽饰蒙版）
			if (wornHat != null)
			{
				fake.faceDirection(2);
				fake.currentEyes = 0;
				fake.hat.Value = wornHat;
				fake.FarmerSprite.setCurrentSingleFrame(0, 32000, secondaryArm: false, flip: false);
				fake.FarmerRenderer.draw(
					sb,
					fake.FarmerSprite.CurrentAnimationFrame,
					fake.FarmerSprite.CurrentFrame,
					fake.FarmerSprite.SourceRect,
					new Vector2(144f, 32f),
					Vector2.Zero,
					0.5f,
					2,
					Color.White,
					0f,
					1f,
					fake);
			}

			sb.End();
			batchActive = false;

			gd.SetRenderTargets(prevTargets);
			gd.Viewport = prevViewport;

			rt.GetData(0, new Rectangle(16, 16, BakedOutfitRegionW, BakedOutfitRegionH), bodyRt, 0, BakedOutfitRegionPixels);
			DownsampleRegion4x(bodyRt, BakedOutfitRegionW, bodyCanvas, LogicalCanvasW, LogicalCanvasH);

			if (!HasValidPixelContentRange(bodyCanvas, LogicalCanvasPixels, minOpaque: 24))
			{
				return false;
			}

			if (wornHat != null)
			{
				rt.GetData(0, new Rectangle(128, 16, BakedOutfitRegionW, BakedOutfitRegionH), fullRt, 0, BakedOutfitRegionPixels);
				DownsampleRegion4x(fullRt, BakedOutfitRegionW, fullLogical, LogicalCanvasW, LogicalCanvasH);
				if (!silhouetteMode)
				{
					// 全彩揭晓模式直接采用原版 FarmerRenderer 戴帽完整成图，彻底杜绝毛线帽/头巾/雨帽下透出多余头发。
					Array.Copy(fullLogical, bodyCanvas, LogicalCanvasPixels);
				}
				else
				{
					Color eyeColor = ParseHexOrDefault(baseApp.VanillaEyeColorHex, DefaultEyeColor);
					SeparateSilhouetteBodyAndHat(bodyCanvas, fullLogical, hatCanvas, wornHat, baseApp.VanillaSkin, catalog, eyeColor);
				}
			}

			return true;
		}
		catch (Exception ex)
		{
			_log.Debug($"离屏农夫穿搭烘焙失败：{ex.Message}");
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
			ArrayPool<Color>.Shared.Return(fullLogical);
			ArrayPool<Color>.Shared.Return(fullRt);
			ArrayPool<Color>.Shared.Return(bodyRt);
		}
	}

	private static void SeparateSilhouetteBodyAndHat(
		Color[] bodyCanvas, Color[] fullLogical, Color[] hatCanvas,
		Hat wornHat, int skinIndex, VanillaCreatorCatalog catalog, Color eyeColor)
	{
		bool mayHideHair = wornHat.hairDrawType.Value != (int)Hat.HairDrawType.DrawFullHair;
		(Color skinDark, Color skinMid, Color skinMain, bool hasExactTriplet) = mayHideHair ? ResolveSkinPalette(skinIndex, catalog) : default;
		for (int i = 0; i < LogicalCanvasPixels; i++)
		{
			Color full = fullLogical[i];
			if (full.A == 0) { bodyCanvas[i] = Color.Transparent; continue; }
			Color body = bodyCanvas[i];
			if (full == body) continue;
			if (body.A == 0) { hatCanvas[i] = full; continue; }
			if (mayHideHair && (i / LogicalCanvasW >= 22 || IsRevealedFaceOrSkinPixel(full, skinDark, skinMid, skinMain, hasExactTriplet, eyeColor)))
				bodyCanvas[i] = full;
			else
				hatCanvas[i] = full;
		}
	}

	private static (Color Dark, Color Mid, Color Main, bool HasExactTriplet) ResolveSkinPalette(int skinIndex, VanillaCreatorCatalog catalog)
	{
		int clamped = Math.Clamp(skinIndex, 0, CustomNpcStudioRules.VanillaSkinCount - 1);
		try
		{
			if (Game1.content != null)
			{
				Texture2D tex = Game1.content.Load<Texture2D>("Characters\\Farmer\\skinColors");
				if (tex != null && !tex.IsDisposed && tex.Width >= 3 && clamped < tex.Height)
				{
					Color[] row = new Color[3];
					tex.GetData(0, new Rectangle(0, clamped, 3, 1), row, 0, 3);
					if (row[0].A > 0 && row[1].A > 0 && row[2].A > 0) return (row[0], row[1], row[2], true);
				}
			}
		}
		catch { }
		Color main = clamped < catalog.SkinSwatches.Count ? catalog.SkinSwatches[clamped] : VanillaCreatorCatalog.FallbackSkinSwatches[clamped];
		Color mid = new((byte)(main.R * 82 / 100), (byte)(main.G * 78 / 100), (byte)(main.B * 75 / 100));
		Color dark = new((byte)(main.R * 58 / 100), (byte)(main.G * 52 / 100), (byte)(main.B * 50 / 100));
		return (dark, mid, main, false);
	}

	private static bool IsRevealedFaceOrSkinPixel(Color pixel, Color skinDark, Color skinMid, Color skinMain, bool hasExactTriplet, Color eyeColor)
	{
		int r = pixel.A == 255 ? pixel.R : Math.Min(255, pixel.R * 255 / pixel.A);
		int g = pixel.A == 255 ? pixel.G : Math.Min(255, pixel.G * 255 / pixel.A);
		int b = pixel.A == 255 ? pixel.B : Math.Min(255, pixel.B * 255 / pixel.A);
		int skinTol = hasExactTriplet ? 18 : 48;
		if (IsColorNear(r, g, b, skinMain, skinTol) || IsColorNear(r, g, b, skinMid, skinTol)
			|| IsColorNear(r, g, b, skinDark, skinTol) || IsColorNear(r, g, b, eyeColor, 18))
			return true;
		Color darkEye = new((byte)(eyeColor.R * 70 / 100), (byte)(eyeColor.G * 70 / 100), (byte)(eyeColor.B * 70 / 100));
		return IsColorNear(r, g, b, darkEye, 14);
	}

	private static bool IsColorNear(int r, int g, int b, Color target, int tolerance)
		=> Math.Abs(r - target.R) <= tolerance && Math.Abs(g - target.G) <= tolerance && Math.Abs(b - target.B) <= tolerance;

	private static CustomNpcAppearance BuildBaseAppearanceForOutfit(OutfitVisualSpec spec)
	{
		Color pantsColor = spec.PantsTint ?? DefaultPantsColor;
		string shirtId = !string.IsNullOrWhiteSpace(spec.ShirtId) ? StripQualifier(spec.ShirtId) : CustomNpcStudioRules.DefaultVanillaShirtId;
		string pantsId = !string.IsNullOrWhiteSpace(spec.PantsId) ? StripQualifier(spec.PantsId) : CustomNpcStudioRules.DefaultVanillaPantsId;
		string pantsHex = $"#{pantsColor.R:X2}{pantsColor.G:X2}{pantsColor.B:X2}";

		if (!string.IsNullOrWhiteSpace(spec.NpcName)
			&& NpcOutfitCatalog.TryGetIdentity(spec.NpcName.Trim(), out NpcVanillaIdentity id))
		{
			return new CustomNpcAppearance
			{
				UseVanillaCreator = true,
				Gender = id.IsFemale ? "Female" : "Male",
				VanillaSkin = id.SkinIndex,
				VanillaHair = id.HairStyle,
				VanillaHairColorHex = id.HairColorHex,
				VanillaEyeColorHex = id.EyeColorHex,
				VanillaShirtId = shirtId,
				VanillaPantsId = pantsId,
				VanillaPantsColorHex = pantsHex,
				VanillaAccessory = id.Accessory
			};
		}

		Farmer? player = Game1.player;
		Color eye = player != null ? player.newEyeColor.Value : DefaultEyeColor;
		Color hair = player != null ? player.hairstyleColor.Value : DefaultHairColor;

		return new CustomNpcAppearance
		{
			UseVanillaCreator = true,
			Gender = player != null && !player.IsMale ? "Female" : "Male",
			VanillaSkin = player != null ? Math.Clamp(player.skin.Value, 0, CustomNpcStudioRules.VanillaSkinCount - 1) : 0,
			VanillaHair = player != null ? Math.Max(0, player.hair.Value) : 0,
			VanillaHairColorHex = $"#{hair.R:X2}{hair.G:X2}{hair.B:X2}",
			VanillaEyeColorHex = $"#{eye.R:X2}{eye.G:X2}{eye.B:X2}",
			VanillaShirtId = shirtId,
			VanillaPantsId = pantsId,
			VanillaPantsColorHex = pantsHex,
			VanillaAccessory = -1
		};
	}

	private static Hat? TryCreateHatItem(string? hatId)
	{
		string normalized = NormalizeQualifiedId(hatId, ItemRegistry.type_hat);
		if (normalized.Length == 0)
		{
			return null;
		}
		try
		{
			return ItemRegistry.Create(normalized, 1, 0, allowNull: true) as Hat;
		}
		catch
		{
			return null;
		}
	}

	private static Clothing? TryCreateClothingItem(string? rawId, string typePrefix, Clothing.ClothesType expectedType, Color? tint)
	{
		string normalized = NormalizeQualifiedId(rawId, typePrefix);
		if (normalized.Length == 0)
		{
			return null;
		}
		try
		{
			if (ItemRegistry.Create(normalized, 1, 0, allowNull: true) is Clothing clothing && clothing.clothesType.Value == expectedType)
			{
				if (tint.HasValue && clothing.dyeable.Value)
				{
					clothing.clothesColor.Value = tint.Value;
				}
				return clothing;
			}
		}
		catch
		{
			// 忽略无效服装 ID。
		}
		return null;
	}

	private bool TryComposeHatOnlyFallbackCanvas(string? hatId, Color[] bodyCanvas, Color[] hatCanvas)
	{
		if (string.IsNullOrWhiteSpace(hatId))
		{
			return false;
		}
		TryStampVanillaFrontHat("", hatId, hatCanvas);
		if (!HasValidPixelContentRange(hatCanvas, LogicalCanvasPixels, minOpaque: 6))
		{
			return false;
		}

		// 绘制柔和简约人台轮廓，避免只有孤零零帽子漂浮。
		Color mannequin = SilhouetteBodyBase;
		FillLogicalEllipse(bodyCanvas, centerX: 12, centerY: 13, rx: 4, ry: 4, mannequin);
		FillLogicalRect(bodyCanvas, x: 9, y: 18, w: 6, h: 9, mannequin);
		FillLogicalRect(bodyCanvas, x: 9, y: 27, w: 2, h: 6, mannequin);
		FillLogicalRect(bodyCanvas, x: 13, y: 27, w: 2, h: 6, mannequin);
		return true;
	}

	// ================= 剪影/全彩合成与 3x 锐利像素放大 =================

	private static void RenderLogicalCanvasToPreview(Color[] bodyCanvas, Color[] hatCanvas, bool silhouetteMode, Color[] output)
	{
		// 底座柔和椭圆地影，增强立绘舞台感。
		DrawGroundShadow(output);

		int bodyMinY = LogicalCanvasH;
		int bodyMaxY = 0;
		if (silhouetteMode)
		{
			for (int y = 0; y < LogicalCanvasH; y++)
			{
				int row = y * LogicalCanvasW;
				for (int x = 0; x < LogicalCanvasW; x++)
				{
					if (bodyCanvas[row + x].A > 0)
					{
						if (y < bodyMinY) bodyMinY = y;
						if (y > bodyMaxY) bodyMaxY = y;
					}
				}
			}
		}
		int bodySpan = Math.Max(1, bodyMaxY - bodyMinY);

		for (int ly = 0; ly < LogicalCanvasH; ly++)
		{
			int row = ly * LogicalCanvasW;
			for (int lx = 0; lx < LogicalCanvasW; lx++)
			{
				int idx = row + lx;
				Color body = bodyCanvas[idx];
				Color hat = hatCanvas[idx];
				if (body.A == 0 && hat.A == 0)
				{
					continue;
				}

				Color finalPixel;
				if (!silhouetteMode)
				{
					finalPixel = BlendOverPremul(body, hat);
				}
				else if (hat.A > 0)
				{
					Color styledHat = StylizeSilhouetteHatPixel(hat);
					if (body.A > 0 && styledHat.A < 255)
					{
						Color silBody = StylizeSilhouetteBodyPixel(bodyCanvas, hatCanvas, lx, ly, body.A, bodyMinY, bodySpan);
						finalPixel = BlendOverPremul(silBody, styledHat);
					}
					else
					{
						finalPixel = styledHat;
					}
				}
				else
				{
					finalPixel = StylizeSilhouetteBodyPixel(bodyCanvas, hatCanvas, lx, ly, body.A, bodyMinY, bodySpan);
				}

				if (finalPixel.A == 0)
				{
					continue;
				}

				int dx0 = PreviewDestOffsetX + lx * PreviewPixelScale;
				int dy0 = PreviewDestOffsetY + ly * PreviewPixelScale;
				for (int py = 0; py < PreviewPixelScale; py++)
				{
					int pyAbs = dy0 + py;
					if (pyAbs < 0 || pyAbs >= OutfitPreviewHeight)
					{
						continue;
					}
					int dstRow = pyAbs * OutfitPreviewWidth;
					for (int px = 0; px < PreviewPixelScale; px++)
					{
						int pxAbs = dx0 + px;
						if (pxAbs >= 0 && pxAbs < OutfitPreviewWidth)
						{
							output[dstRow + pxAbs] = BlendOverPremul(output[dstRow + pxAbs], finalPixel);
						}
					}
				}
			}
		}
	}

	private static Color StylizeSilhouetteBodyPixel(Color[] bodyCanvas, Color[] hatCanvas, int x, int y, byte alpha, int minY, int span)
	{
		bool isTopEdge = y == 0 || (bodyCanvas[(y - 1) * LogicalCanvasW + x].A == 0 && hatCanvas[(y - 1) * LogicalCanvasW + x].A == 0);
		if (isTopEdge)
		{
			return PremultiplyColor(SilhouetteBodyRim, alpha);
		}

		float t = Math.Clamp((y - minY) / (float)span, 0f, 1f);
		Color shaded = Color.Lerp(SilhouetteBodyBase, SilhouetteBodyDeep, t * 0.65f);
		return PremultiplyColor(shaded, alpha);
	}

	private static Color StylizeSilhouetteHatPixel(Color hat)
	{
		byte a = hat.A;
		if (a == 0)
		{
			return Color.Transparent;
		}
		float r = a == 255 ? hat.R : Math.Min(255f, hat.R * 255f / a);
		float g = a == 255 ? hat.G : Math.Min(255f, hat.G * 255f / a);
		float b = a == 255 ? hat.B : Math.Min(255f, hat.B * 255f / a);
		float lum = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;

		Color tinted;
		if (lum < 0.24f)
		{
			tinted = SilhouetteHatOutline;
		}
		else if (lum < 0.55f)
		{
			tinted = Color.Lerp(SilhouetteHatMid, SilhouetteHatBright, (lum - 0.24f) / 0.31f);
		}
		else
		{
			tinted = Color.Lerp(SilhouetteHatBright, SilhouetteHatHighlight, (lum - 0.55f) / 0.45f);
		}
		return PremultiplyColor(tinted, a);
	}

	private static void DrawGroundShadow(Color[] output)
	{
		const float cx = OutfitPreviewWidth * 0.5f;
		const float cy = OutfitPreviewHeight - 10.5f;
		const float rx = 25f;
		const float ry = 5.5f;
		Color shadow = PremultiplyColor(new Color(82, 42, 20), 48);

		for (int y = OutfitPreviewHeight - 18; y < OutfitPreviewHeight - 2; y++)
		{
			float ny = (y - cy) / ry;
			float ny2 = ny * ny;
			if (ny2 > 1f)
			{
				continue;
			}
			int row = y * OutfitPreviewWidth;
			for (int x = 18; x < OutfitPreviewWidth - 18; x++)
			{
				float nx = (x - cx) / rx;
				if (nx * nx + ny2 <= 1f)
				{
					output[row + x] = shadow;
				}
			}
		}
	}

	// ================= 纯 CPU 112×36 横向服饰配件条 =================

	private void DrawAccessorySlot(Color[] strip, int slotIndex, string qualifiedItemId, Color? dyeTint = null)
	{
		int x0 = StripMarginX + slotIndex * (StripSlotSize + StripSlotGap);
		int y0 = StripMarginY;

		bool drawnItem = false;
		if (qualifiedItemId.Length > 0)
		{
			DrawFilledAccessoryBox(strip, x0, y0);
			drawnItem = TryBlitItemIconToSlot(strip, x0, y0, qualifiedItemId, dyeTint);
		}

		if (!drawnItem)
		{
			DrawEmptyAccessoryBox(strip, x0, y0);
		}
	}

	private static void DrawFilledAccessoryBox(Color[] strip, int x0, int y0)
	{
		for (int y = 0; y < StripSlotSize; y++)
		{
			int row = (y0 + y) * AccessoryStripWidth;
			for (int x = 0; x < StripSlotSize; x++)
			{
				bool corner = (x == 0 || x == StripSlotSize - 1) && (y == 0 || y == StripSlotSize - 1);
				if (corner)
				{
					strip[row + x0 + x] = Color.Transparent;
					continue;
				}
				bool border = x == 0 || y == 0 || x == StripSlotSize - 1 || y == StripSlotSize - 1;
				if (border)
				{
					strip[row + x0 + x] = StripSlotBorder;
				}
				else if (y == 1)
				{
					strip[row + x0 + x] = StripSlotTopLight;
				}
				else if (y == StripSlotSize - 2)
				{
					strip[row + x0 + x] = StripSlotBottomShade;
				}
				else
				{
					strip[row + x0 + x] = StripSlotFill;
				}
			}
		}
	}

	private static void DrawEmptyAccessoryBox(Color[] strip, int x0, int y0)
	{
		Color fill = PremultiplyColor(StripEmptyFill, 150);
		Color dash = PremultiplyColor(StripEmptyDash, 200);
		Color centerMark = PremultiplyColor(StripEmptyDash, 130);

		for (int y = 0; y < StripSlotSize; y++)
		{
			int row = (y0 + y) * AccessoryStripWidth;
			for (int x = 0; x < StripSlotSize; x++)
			{
				bool corner = (x == 0 || x == StripSlotSize - 1) && (y == 0 || y == StripSlotSize - 1);
				if (corner)
				{
					strip[row + x0 + x] = Color.Transparent;
					continue;
				}
				bool onTopOrBottom = y == 0 || y == StripSlotSize - 1;
				bool onLeftOrRight = x == 0 || x == StripSlotSize - 1;
				if (onTopOrBottom)
				{
					strip[row + x0 + x] = (x / 3) % 2 == 0 ? dash : Color.Transparent;
				}
				else if (onLeftOrRight)
				{
					strip[row + x0 + x] = (y / 3) % 2 == 0 ? dash : Color.Transparent;
				}
				else
				{
					strip[row + x0 + x] = fill;
				}
			}
		}

		// 居中小短横作为淡雅空槽占位符。
		int midY = y0 + StripSlotSize / 2;
		for (int dx = -3; dx <= 3; dx++)
		{
			strip[midY * AccessoryStripWidth + x0 + StripSlotSize / 2 + dx] = centerMark;
		}
	}

	private bool TryBlitItemIconToSlot(Color[] strip, int slotX, int slotY, string qualifiedItemId, Color? dyeTint = null)
	{
		ParsedItemData? data;
		try
		{
			data = ItemRegistry.GetDataOrErrorItem(qualifiedItemId);
		}
		catch
		{
			return false;
		}
		if (data == null || data.IsErrorItem)
		{
			return false;
		}

		Color? activeTint = dyeTint.HasValue && IsClothingDyeable(data) ? dyeTint : null;

		// 借用游戏共享图集采样像素，绝不 Dispose。
		Texture2D? tex = data.GetTexture();
		if (tex == null || tex.IsDisposed || tex.Format != SurfaceFormat.Color)
		{
			return false;
		}

		Rectangle srcRect = Rectangle.Intersect(data.GetSourceRect(), tex.Bounds);
		if (srcRect.Width <= 0 || srcRect.Height <= 0 || srcRect.Width * srcRect.Height > 4096)
		{
			return false;
		}

		int pixelCount = srcRect.Width * srcRect.Height;
		Color[] iconPixels = ArrayPool<Color>.Shared.Rent(pixelCount);
		try
		{
			tex.GetData(0, srcRect, iconPixels, 0, pixelCount);

			int minX = srcRect.Width;
			int minY = srcRect.Height;
			int maxX = -1;
			int maxY = -1;
			for (int y = 0; y < srcRect.Height; y++)
			{
				int row = y * srcRect.Width;
				for (int x = 0; x < srcRect.Width; x++)
				{
					if (iconPixels[row + x].A > 0)
					{
						if (x < minX) minX = x;
						if (x > maxX) maxX = x;
						if (y < minY) minY = y;
						if (y > maxY) maxY = y;
					}
				}
			}
			if (maxX < minX || maxY < minY)
			{
				return false;
			}

			int bbW = maxX - minX + 1;
			int bbH = maxY - minY + 1;
			const int innerMax = StripSlotSize - 6; // 26px，保留 3px 内边距
			int scale = Math.Clamp(Math.Min(innerMax / bbW, innerMax / bbH), 1, 3);
			int scaledW = bbW * scale;
			int scaledH = bbH * scale;

			if (scaledW <= innerMax && scaledH <= innerMax)
			{
				int dstX0 = slotX + (StripSlotSize - scaledW) / 2;
				int dstY0 = slotY + (StripSlotSize - scaledH) / 2;
				for (int sy = 0; sy < bbH; sy++)
				{
					int srcRow = (minY + sy) * srcRect.Width + minX;
					for (int sx = 0; sx < bbW; sx++)
					{
						Color c = iconPixels[srcRow + sx];
						if (c.A == 0)
						{
							continue;
						}
						if (activeTint.HasValue)
						{
							c = ApplyDyeTintPremul(c, activeTint.Value);
						}
						int px0 = dstX0 + sx * scale;
						int py0 = dstY0 + sy * scale;
						for (int py = 0; py < scale; py++)
						{
							int dstRow = (py0 + py) * AccessoryStripWidth;
							for (int px = 0; px < scale; px++)
							{
								int dstIdx = dstRow + px0 + px;
								strip[dstIdx] = BlendOverPremul(strip[dstIdx], c);
							}
						}
					}
				}
			}
			else
			{
				// 极端大尺寸 Mod 图标时最近邻等比缩进 26×26 内。
				float fit = Math.Min(innerMax / (float)bbW, innerMax / (float)bbH);
				int drawW = Math.Max(1, (int)MathF.Round(bbW * fit));
				int drawH = Math.Max(1, (int)MathF.Round(bbH * fit));
				int dstX0 = slotX + (StripSlotSize - drawW) / 2;
				int dstY0 = slotY + (StripSlotSize - drawH) / 2;
				for (int dy = 0; dy < drawH; dy++)
				{
					int sy = minY + Math.Min(bbH - 1, dy * bbH / drawH);
					int dstRow = (dstY0 + dy) * AccessoryStripWidth;
					for (int dx = 0; dx < drawW; dx++)
					{
						int sx = minX + Math.Min(bbW - 1, dx * bbW / drawW);
						Color c = iconPixels[sy * srcRect.Width + sx];
						if (c.A != 0)
						{
							if (activeTint.HasValue)
							{
								c = ApplyDyeTintPremul(c, activeTint.Value);
							}
							int dstIdx = dstRow + dstX0 + dx;
							strip[dstIdx] = BlendOverPremul(strip[dstIdx], c);
						}
					}
				}
			}

			return true;
		}
		catch (Exception ex)
		{
			_log.Debug($"采样配件图标 {qualifiedItemId} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(iconPixels);
		}
	}

	// ================= 像素与 ID 通用小工具 =================

	private static bool IsClothingDyeable(ParsedItemData data)
	{
		string typeId = data.GetItemTypeId();
		string itemId = data.ItemId;
		if (string.IsNullOrEmpty(itemId))
		{
			return false;
		}
		if (string.Equals(typeId, ItemRegistry.type_shirt, StringComparison.Ordinal))
		{
			return Game1.shirtData != null
				&& Game1.shirtData.TryGetValue(itemId, out ShirtData? shirt)
				&& shirt != null
				&& shirt.CanBeDyed;
		}
		if (string.Equals(typeId, ItemRegistry.type_pants, StringComparison.Ordinal))
		{
			return Game1.pantsData != null
				&& Game1.pantsData.TryGetValue(itemId, out PantsData? pants)
				&& pants != null
				&& pants.CanBeDyed;
		}
		return false;
	}

	private static Color ApplyDyeTintPremul(Color src, Color tint)
	{
		byte a = src.A;
		if (a == 0)
		{
			return Color.Transparent;
		}
		if (a == 255)
		{
			return new Color(
				(src.R * tint.R + 127) / 255,
				(src.G * tint.G + 127) / 255,
				(src.B * tint.B + 127) / 255,
				255);
		}
		float sr = Math.Min(255f, src.R * 255f / a);
		float sg = Math.Min(255f, src.G * 255f / a);
		float sb = Math.Min(255f, src.B * 255f / a);
		Color tinted = new(
			Math.Clamp((int)MathF.Round(sr * (tint.R / 255f)), 0, 255),
			Math.Clamp((int)MathF.Round(sg * (tint.G / 255f)), 0, 255),
			Math.Clamp((int)MathF.Round(sb * (tint.B / 255f)), 0, 255));
		return PremultiplyColor(tinted, a);
	}

	private static string NormalizeQualifiedId(string? raw, string defaultQualifier)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string trimmed = raw.Trim();
		return trimmed.StartsWith('(') ? trimmed : defaultQualifier + trimmed;
	}

	private static string StripQualifier(string raw)
	{
		string trimmed = raw.Trim();
		if (trimmed.StartsWith('('))
		{
			int close = trimmed.IndexOf(')');
			if (close > 0 && close + 1 < trimmed.Length)
			{
				return trimmed[(close + 1)..];
			}
		}
		return trimmed;
	}

	private static void DownsampleRegion4x(Color[] src4x, int srcStride, Color[] dst, int dstW, int dstH)
	{
		for (int y = 0; y < dstH; y++)
		{
			int syBase = y * 4;
			int dstRow = y * dstW;
			for (int x = 0; x < dstW; x++)
			{
				int sxBase = x * 4;
				Color picked = src4x[(syBase + 1) * srcStride + (sxBase + 1)];
				if (picked.A == 0)
				{
					picked = FindOpaqueInBlock4x4(src4x, srcStride, sxBase, syBase);
				}
				dst[dstRow + x] = picked;
			}
		}
	}

	private static bool HasValidPixelContentRange(Color[] pixels, int length, int minOpaque)
	{
		int opaque = 0;
		for (int i = 0; i < length; i++)
		{
			if (pixels[i].A > 0)
			{
				if (++opaque >= minOpaque)
				{
					return true;
				}
			}
		}
		return false;
	}

	private static Color PremultiplyColor(Color rgb, byte alpha)
	{
		if (alpha == 0)
		{
			return Color.Transparent;
		}
		if (alpha == 255)
		{
			return new Color(rgb.R, rgb.G, rgb.B, (byte)255);
		}
		return new Color(
			(rgb.R * alpha + 127) / 255,
			(rgb.G * alpha + 127) / 255,
			(rgb.B * alpha + 127) / 255,
			alpha);
	}

	private static Color BlendOverPremul(Color dst, Color src)
	{
		if (src.A == 0)
		{
			return dst;
		}
		if (src.A == 255 || dst.A == 0)
		{
			return src;
		}
		int invA = 255 - src.A;
		int r = src.R + ((dst.R * invA + 127) / 255);
		int g = src.G + ((dst.G * invA + 127) / 255);
		int b = src.B + ((dst.B * invA + 127) / 255);
		int a = src.A + ((dst.A * invA + 127) / 255);
		return new Color(
			r > 255 ? 255 : r,
			g > 255 ? 255 : g,
			b > 255 ? 255 : b,
			a > 255 ? 255 : a);
	}

	private static void FillLogicalRect(Color[] canvas, int x, int y, int w, int h, Color c)
	{
		for (int dy = 0; dy < h; dy++)
		{
			int py = y + dy;
			if (py < 0 || py >= LogicalCanvasH) continue;
			int row = py * LogicalCanvasW;
			for (int dx = 0; dx < w; dx++)
			{
				int px = x + dx;
				if (px >= 0 && px < LogicalCanvasW)
				{
					canvas[row + px] = c;
				}
			}
		}
	}

	private static void FillLogicalEllipse(Color[] canvas, int centerX, int centerY, int rx, int ry, Color c)
	{
		for (int y = centerY - ry; y <= centerY + ry; y++)
		{
			if (y < 0 || y >= LogicalCanvasH) continue;
			float ny = (y - centerY) / (float)Math.Max(1, ry);
			int row = y * LogicalCanvasW;
			for (int x = centerX - rx; x <= centerX + rx; x++)
			{
				if (x < 0 || x >= LogicalCanvasW) continue;
				float nx = (x - centerX) / (float)Math.Max(1, rx);
				if (nx * nx + ny * ny <= 1f)
				{
					canvas[row + x] = c;
				}
			}
		}
	}
}
