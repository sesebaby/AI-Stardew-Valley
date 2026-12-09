using System;
using System.Collections.Generic;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.GameData.Characters;
using StardewValley.GameData.Pants;
using StardewValley.GameData.Shirts;
using StardewValley.TokenizableStrings;

namespace AISV.Game.Persona;

/// <summary>原版/Mod 捏人部件条目（ID + 展示名称）。</summary>
public readonly record struct VanillaOptionItem(string Id, string Label);

/// <summary>星露谷 1.6 原版与 Mod 捏人目录缓存（肤色样本、发型、上衣、裤装、可用村民立绘底板）。</summary>
public sealed class VanillaCreatorCatalog
{
	public static readonly Color[] FallbackSkinSwatches =
	{
		new(255, 214, 180), new(242, 182, 140), new(220, 148, 102), new(186, 114, 72),
		new(146, 84, 52), new(104, 58, 36), new(252, 224, 206), new(238, 196, 166),
		new(212, 162, 122), new(176, 122, 82), new(134, 86, 56), new(92, 54, 34),
		new(218, 228, 232), new(184, 216, 186), new(176, 204, 234), new(216, 184, 226),
		new(236, 178, 188), new(238, 212, 144), new(146, 196, 144), new(124, 166, 216),
		new(172, 134, 206), new(216, 126, 132), new(142, 148, 158), new(84, 92, 106)
	};

	public VanillaCreatorCatalog(
		IReadOnlyList<int> hairIds,
		IReadOnlyList<VanillaOptionItem> shirts,
		IReadOnlyList<VanillaOptionItem> pants,
		IReadOnlyList<Color> skinSwatches,
		IReadOnlyList<VanillaOptionItem> villagerPortraitTemplates,
		bool loadedFromGameData)
	{
		HairIds = hairIds;
		Shirts = shirts;
		Pants = pants;
		SkinSwatches = skinSwatches;
		VillagerPortraitTemplates = villagerPortraitTemplates;
		LoadedFromGameData = loadedFromGameData;
	}

	public IReadOnlyList<int> HairIds { get; }

	public IReadOnlyList<VanillaOptionItem> Shirts { get; }

	public IReadOnlyList<VanillaOptionItem> Pants { get; }

	public IReadOnlyList<Color> SkinSwatches { get; }

	public IReadOnlyList<VanillaOptionItem> VillagerPortraitTemplates { get; }

	internal bool LoadedFromGameData { get; }

	public static VanillaCreatorCatalog CreateFallback()
	{
		int[] hairs = new int[74];
		for (int i = 0; i < hairs.Length; i++)
		{
			hairs[i] = i;
		}
		return new VanillaCreatorCatalog(
			hairs,
			new[] { new VanillaOptionItem(CustomNpcStudioRules.DefaultVanillaShirtId, "#" + CustomNpcStudioRules.DefaultVanillaShirtId) },
			new[] { new VanillaOptionItem(CustomNpcStudioRules.DefaultVanillaPantsId, "#" + CustomNpcStudioRules.DefaultVanillaPantsId) },
			FallbackSkinSwatches,
			Array.Empty<VanillaOptionItem>(),
			loadedFromGameData: false);
	}
}

/// <summary>
/// 复用星露谷 1.6 原版创建角色管线的离线像素烘焙器：
/// 直接实例化完全离线、与 <c>Game1.player</c> 零共享引用的独立 <see cref="Farmer"/>
/// 与原版 <see cref="FarmerRenderer"/>，在池化 256x768 RenderTarget2D（4 行行走 + 2 行花舞动作）上以 scale=1f 绘制，
/// 再精确 4x 降采样为 64x384 标准四向行走 + 第 10–11 行花舞动作图（帧 40..47）与 128x128 原版对齐四表情头像；异常或标题界面自动安全回退。
/// </summary>
public sealed partial class VanillaFarmerArtBuilder : IDisposable
{
	private const int BakedCellW = 64;
	private const int BakedCellH = 128;
	private const int BakedRtRows = 6; // 0..3 行走帧，4..5 花舞节动作帧（映射到输出第 10..11 行）
	private const int BakedSheetW = BakedCellW * 4;           // 256
	private const int BakedSheetH = BakedCellH * BakedRtRows; // 768
	private const int PortraitRtW = BakedCellW * 2;           // 128（仅回读左上两格）
	private const int PortraitRtH = BakedCellH;               // 128

	private const int SpriteW = CustomNpcArtBuilder.SpriteWidth;      // 64
	private const int SpriteH = CustomNpcArtBuilder.FullSpriteHeight; // 384（12 行）
	private const int CellW = CustomNpcArtBuilder.SpriteCellW;        // 16
	private const int CellH = CustomNpcArtBuilder.SpriteCellH;        // 32
	private const int PortraitW = CustomNpcArtBuilder.PortraitWidth;  // 128
	private const int PortraitH = CustomNpcArtBuilder.PortraitHeight; // 128
	private const int PortraitCell = CustomNpcArtBuilder.PortraitCellSize; // 64

	private static readonly Color DefaultEyeColor = new(122, 68, 52);
	private static readonly Color DefaultHairColor = new(193, 80, 46);
	private static readonly Color DefaultPantsColor = new(46, 85, 184);

	// 标准 NPC 64x384 行走图 0–3 行（南/东/北/西）对应 FarmerRenderer 帧号与翻转参数
	private static readonly int[] RowFacings = { 2, 1, 0, 3 };
	private static readonly bool[] RowFlips = { false, false, false, true };
	private static readonly int[][] RowFrames =
	{
		new[] { 0, 1, 0, 2 },
		new[] { 6, 7, 6, 8 },
		new[] { 12, 13, 12, 14 },
		new[] { 6, 7, 6, 8 }
	};

	private readonly record struct DancePose(int Facing, int Frame, bool Flip);

	// 花舞节第 10–11 行（帧 40..47，y=320..383）：
	// 女性（Girls：40..43 站姿与东/南/西摇摆，46..47 双侧摇摆；44..45 同步填充防空帧）
	private static readonly DancePose[] FemaleDancePoses =
	{
		new(2, 0, false),  // 40: 朝南起势
		new(1, 7, false),  // 41: 朝东轻步
		new(3, 7, true),   // 42: 朝西轻步
		new(2, 1, false),  // 43: 朝南中拍
		new(0, 12, false), // 44: 朝北站姿（兜底）
		new(0, 13, false), // 45: 朝北迈步（兜底）
		new(1, 6, false),  // 46: 朝东舞姿
		new(3, 6, true)    // 47: 朝西舞姿
	};

	// 男性/中性（Guys：44..47 北起势、西转步、北进舞步、东转步；40..43 同步填充防空帧）
	private static readonly DancePose[] MaleDancePoses =
	{
		new(2, 0, false),  // 40: 朝南起势（兜底）
		new(1, 7, false),  // 41: 朝东轻步（兜底）
		new(3, 7, true),   // 42: 朝西轻步（兜底）
		new(2, 1, false),  // 43: 朝南中拍（兜底）
		new(0, 12, false), // 44: 朝北对望站姿
		new(3, 7, true),   // 45: 朝西舞步
		new(0, 13, false), // 46: 朝北前进步
		new(1, 7, false)   // 47: 朝东舞步
	};

	private readonly record struct BaseTextureSignature(bool IsMale, int Skin, string EyeHex, string ShirtId);

	private readonly ILog _log;
	private readonly Color[] _rtPixels = new Color[BakedSheetW * BakedSheetH];
	private readonly Color[] _portraitRtPixels = new Color[PortraitRtW * PortraitRtH];
	private readonly Color[] _downsampledSheet = new Color[SpriteW * SpriteH];
	private readonly Color[] _headNeutral = new Color[CellW * CellH];
	private readonly Color[] _headSoftEyes = new Color[CellW * CellH];
	private readonly Color[] _portraitPixels = new Color[PortraitW * PortraitH];

	private RenderTarget2D? _sheetRt;
	private GraphicsDevice? _rtDevice;
	private SpriteBatch? _batch;
	private GraphicsDevice? _batchDevice;
	private Farmer? _fakeFarmer;
	private GraphicsDevice? _fakeDevice;
	private BaseTextureSignature? _lastBaseTexSignature;

	private VanillaCreatorCatalog? _catalog;
	private LocalizedContentManager.LanguageCode _catalogLang = (LocalizedContentManager.LanguageCode)(-1);
	private bool _disposed;

	public VanillaFarmerArtBuilder(ILog? log = null)
	{
		_log = log ?? NullLog.Instance;
	}

	/// <summary>获取当前语言下缓存的星露谷原版 + Mod 捏人部件目录。</summary>
	public VanillaCreatorCatalog GetCatalog()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		bool gameDataReady = Game1.shirtData is { Count: > 0 }
			&& Game1.pantsData is { Count: > 0 }
			&& FarmerRenderer.hairStylesTexture != null;
		if (_catalog != null && _catalogLang == lang && (_catalog.LoadedFromGameData || !gameDataReady))
		{
			return _catalog;
		}
		_catalogLang = lang;
		_catalog = BuildCatalog(gameDataReady);
		return _catalog;
	}

	/// <summary>生成 64x384 标准四向行走 + 第 10–11 行花舞节动作图（启用原版体系时实时烘焙，否则回退纯像素生成器）。</summary>
	public Texture2D BuildSpriteSheet(GraphicsDevice gd, CustomNpcAppearance? app)
	{
		if (gd == null || gd.IsDisposed)
		{
			throw new ArgumentNullException(nameof(gd));
		}
		CustomNpcAppearance a = app ?? new CustomNpcAppearance();
		if (_disposed || !a.UseVanillaCreator || Game1.player == null || Game1.content == null || FarmerRenderer.hairStylesTexture == null)
		{
			return CustomNpcArtBuilder.BuildSpriteSheet(gd, a);
		}

		try
		{
			if (TryBakeVanillaSpriteSheet(gd, a))
			{
				Texture2D tex = new(gd, SpriteW, SpriteH);
				try
				{
					tex.SetData(_downsampledSheet);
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
		}
		catch (Exception ex)
		{
			_log.Warn($"原版小人行走图烘焙失败，自动回退纯像素生成：{ex.Message}");
		}

		return CustomNpcArtBuilder.BuildSpriteSheet(gd, a);
	}

	/// <summary>生成 128x128 四宫格立绘（支持原版像素头像 / 借用村民立绘 / 回退纯像素生成）。</summary>
	public Texture2D BuildPortraitSheet(GraphicsDevice gd, CustomNpcAppearance? app)
	{
		if (gd == null || gd.IsDisposed)
		{
			throw new ArgumentNullException(nameof(gd));
		}
		CustomNpcAppearance a = app ?? new CustomNpcAppearance();

		if (!_disposed
			&& string.Equals(a.PortraitMode, CustomNpcStudioRules.PortraitModeVillagerTemplate, StringComparison.OrdinalIgnoreCase)
			&& !string.IsNullOrWhiteSpace(a.PortraitTemplateNpc)
			&& TryBuildVillagerTemplatePortrait(gd, a.PortraitTemplateNpc.Trim(), out Texture2D? templateTex)
			&& templateTex != null)
		{
			return templateTex;
		}

		if (!_disposed && a.UseVanillaCreator && Game1.player != null && Game1.content != null && FarmerRenderer.hairStylesTexture != null)
		{
			try
			{
				if (TryBakeVanillaHeadPortrait(gd, a))
				{
					Texture2D tex = new(gd, PortraitW, PortraitH);
					try
					{
						tex.SetData(_portraitPixels);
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
			}
			catch (Exception ex)
			{
				_log.Warn($"原版像素头像烘焙失败，自动回退纯像素生成：{ex.Message}");
			}
		}

		return CustomNpcArtBuilder.BuildPortraitSheet(gd, a);
	}

	/// <summary>解析 #RRGGBB 颜色字符串，失败时返回默认色。</summary>
	public static Color ParseHexOrDefault(string? hex, Color fallback)
	{
		return CustomNpcStudioRules.TryParseHexColor(hex, out byte r, out byte g, out byte b)
			? new Color(r, g, b)
			: fallback;
	}

	/// <summary>返回标题界面或切换存档时释放池化 GPU 与临时农夫资源，保持实例可复用于下一局。</summary>
	public void ResetSession()
	{
		ReleasePooledResources();
		_catalog = null;
		_catalogLang = (LocalizedContentManager.LanguageCode)(-1);
	}

	public void Dispose()
	{
		_disposed = true;
		ReleasePooledResources();
		_catalog = null;
	}

	private void ReleasePooledResources()
	{
		if (_fakeFarmer != null)
		{
			try { _fakeFarmer.FarmerRenderer?.unload(); } catch { }
			_fakeFarmer = null;
			_fakeDevice = null;
		}
		_lastBaseTexSignature = null;
		if (_sheetRt != null && !_sheetRt.IsDisposed)
		{
			try { _sheetRt.Dispose(); } catch { }
		}
		_sheetRt = null;
		_rtDevice = null;

		if (_batch != null && !_batch.IsDisposed)
		{
			try { _batch.Dispose(); } catch { }
		}
		_batch = null;
		_batchDevice = null;
	}

	private bool TryBakeVanillaSpriteSheet(GraphicsDevice gd, CustomNpcAppearance app)
	{
		VanillaCreatorCatalog catalog = GetCatalog();
		Farmer? fake = PrepareFakeFarmer(gd, app, catalog);
		if (fake == null)
		{
			return false;
		}

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool prevUiDraw = FarmerRenderer.isDrawingForUI;
		bool batchActive = false;
		SpriteBatch? sb = null;

		try
		{
			FarmerRenderer.isDrawingForUI = true;
			RenderTarget2D rt = EnsureTarget(gd);
			sb = EnsureBatch(gd);

			gd.SetRenderTarget(rt);
			gd.Viewport = new Viewport(0, 0, BakedSheetW, BakedSheetH);
			gd.Clear(Color.Transparent);

			sb.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
			batchActive = true;

			for (int row = 0; row < 4; row++)
			{
				int facing = RowFacings[row];
				bool flip = RowFlips[row];
				int[] frames = RowFrames[row];
				for (int col = 0; col < 4; col++)
				{
					fake.faceDirection(facing);
					fake.currentEyes = 0;
					fake.FarmerSprite.setCurrentSingleFrame(frames[col], 32000, secondaryArm: false, flip: flip);
					fake.FarmerRenderer.draw(
						sb,
						fake.FarmerSprite.CurrentAnimationFrame,
						fake.FarmerSprite.CurrentFrame,
						fake.FarmerSprite.SourceRect,
						new Vector2(col * BakedCellW, row * BakedCellH),
						Vector2.Zero,
						0.5f,
						facing,
						Color.White,
						0f,
						1f,
						fake);
				}
			}

			// RT 第 4–5 行：烘焙花舞节动作帧 40..47（最终写入输出第 10–11 行 y=320..383）
			bool isFemale = string.Equals(app.Gender, "Female", StringComparison.OrdinalIgnoreCase);
			DancePose[] dancePoses = isFemale ? FemaleDancePoses : MaleDancePoses;
			for (int idx = 0; idx < dancePoses.Length; idx++)
			{
				DancePose pose = dancePoses[idx];
				int rtRow = 4 + (idx / 4);
				int col = idx % 4;
				fake.faceDirection(pose.Facing);
				fake.currentEyes = 0;
				fake.FarmerSprite.setCurrentSingleFrame(pose.Frame, 32000, secondaryArm: false, flip: pose.Flip);
				fake.FarmerRenderer.draw(
					sb,
					fake.FarmerSprite.CurrentAnimationFrame,
					fake.FarmerSprite.CurrentFrame,
					fake.FarmerSprite.SourceRect,
					new Vector2(col * BakedCellW, rtRow * BakedCellH),
					Vector2.Zero,
					0.5f,
					pose.Facing,
					Color.White,
					0f,
					1f,
					fake);
			}

			sb.End();
			batchActive = false;

			gd.SetRenderTargets(prevTargets);
			gd.Viewport = prevViewport;

			rt.GetData(_rtPixels);
			Downsample4xTo64x384(_rtPixels, _downsampledSheet);
			return HasValidPixelContent(_downsampledSheet, minOpaque: 64, minLit: 32);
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
		}
	}

	private bool TryBakeVanillaHeadPortrait(GraphicsDevice gd, CustomNpcAppearance app)
	{
		VanillaCreatorCatalog catalog = GetCatalog();
		Farmer? fake = PrepareFakeFarmer(gd, app, catalog);
		if (fake == null)
		{
			return false;
		}

		RenderTargetBinding[] prevTargets = gd.GetRenderTargets();
		Viewport prevViewport = gd.Viewport;
		bool prevUiDraw = FarmerRenderer.isDrawingForUI;
		bool batchActive = false;
		SpriteBatch? sb = null;

		try
		{
			FarmerRenderer.isDrawingForUI = true;
			RenderTarget2D rt = EnsureTarget(gd);
			sb = EnsureBatch(gd);

			gd.SetRenderTarget(rt);
			gd.Viewport = new Viewport(0, 0, BakedSheetW, BakedSheetH);
			gd.Clear(Color.Transparent);

			sb.Begin(SpriteSortMode.FrontToBack, BlendState.AlphaBlend, SamplerState.PointClamp);
			batchActive = true;

			// 格 0：朝南静立正常睁眼（currentEyes = 0）
			fake.faceDirection(2);
			fake.currentEyes = 0;
			fake.FarmerSprite.setCurrentSingleFrame(0, 32000, secondaryArm: false, flip: false);
			fake.FarmerRenderer.draw(
				sb,
				fake.FarmerSprite.CurrentAnimationFrame,
				fake.FarmerSprite.CurrentFrame,
				fake.FarmerSprite.SourceRect,
				Vector2.Zero,
				Vector2.Zero,
				0.5f,
				2,
				Color.White,
				0f,
				1f,
				fake);

			// 格 1：朝南静立柔和半眯眼（currentEyes = 4，用于开心/忧伤表情）
			fake.faceDirection(2);
			fake.currentEyes = 4;
			fake.FarmerSprite.setCurrentSingleFrame(0, 32000, secondaryArm: false, flip: false);
			fake.FarmerRenderer.draw(
				sb,
				fake.FarmerSprite.CurrentAnimationFrame,
				fake.FarmerSprite.CurrentFrame,
				fake.FarmerSprite.SourceRect,
				new Vector2(BakedCellW, 0f),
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

			rt.GetData(0, new Rectangle(0, 0, BakedCellW * 2, BakedCellH), _portraitRtPixels, 0, BakedCellW * 2 * BakedCellH);
			DownsampleSingleCell4x(_portraitRtPixels, PortraitRtW, cellCol: 0, cellRow: 0, _headNeutral);
			DownsampleSingleCell4x(_portraitRtPixels, PortraitRtW, cellCol: 1, cellRow: 0, _headSoftEyes);

			if (!HasValidPixelContent(_headNeutral, minOpaque: 24, minLit: 12))
			{
				return false;
			}

			ComposeVanillaHeadPortrait(_headNeutral, _headSoftEyes, _portraitPixels, app.VanillaAccessory);
			return true;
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
		}
	}

	private bool TryBuildVillagerTemplatePortrait(GraphicsDevice gd, string npcName, out Texture2D? result)
	{
		result = null;
		Texture2D? src = TryLoadVillagerPortraitTexture(npcName);
		if (src == null || src.IsDisposed || src.Width < PortraitCell || src.Height < PortraitCell)
		{
			return false;
		}

		try
		{
			Array.Clear(_portraitPixels, 0, _portraitPixels.Length);
			if (src.Width >= PortraitW && src.Height >= PortraitH)
			{
				src.GetData(0, new Rectangle(0, 0, PortraitW, PortraitH), _portraitPixels, 0, _portraitPixels.Length);
			}
			else
			{
				Color[] single = new Color[PortraitCell * PortraitCell];
				src.GetData(0, new Rectangle(0, 0, PortraitCell, PortraitCell), single, 0, single.Length);
				for (int qy = 0; qy < 2; qy++)
				{
					for (int qx = 0; qx < 2; qx++)
					{
						BlitBlock(_portraitPixels, PortraitW, single, PortraitCell, PortraitCell, qx * PortraitCell, qy * PortraitCell);
					}
				}
			}

			Texture2D copy = new(gd, PortraitW, PortraitH);
			try
			{
				copy.SetData(_portraitPixels);
				result = copy;
				return true;
			}
			catch
			{
				if (!copy.IsDisposed)
				{
					copy.Dispose();
				}
				throw;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"借用村民立绘 {npcName} 失败，回退原版像素头像：{ex.Message}");
			return false;
		}
	}

	private static Texture2D? TryLoadVillagerPortraitTexture(string npcName)
	{
		try
		{
			if (Game1.content != null && Game1.content.DoesAssetExist<Texture2D>($"Portraits/{npcName}"))
			{
				return Game1.content.Load<Texture2D>($"Portraits/{npcName}");
			}
		}
		catch
		{
			// 尝试通过 TextureName 或实时 NPC 实例继续查找。
		}

		try
		{
			if (Game1.characterData != null
				&& Game1.characterData.TryGetValue(npcName, out CharacterData? data)
				&& !string.IsNullOrWhiteSpace(data?.TextureName))
			{
				string texKey = NormalizeCharacterTextureKey(data.TextureName);
				if (Game1.content != null && Game1.content.DoesAssetExist<Texture2D>($"Portraits/{texKey}"))
				{
					return Game1.content.Load<Texture2D>($"Portraits/{texKey}");
				}
			}
		}
		catch
		{
			// 继续尝试实时 NPC 对象的 Portrait。
		}

		try
		{
			NPC? live = Game1.getCharacterFromName(npcName);
			if (live?.Portrait is { IsDisposed: false } p)
			{
				return p;
			}
		}
		catch
		{
			// 忽略无立绘 NPC 异常。
		}

		return null;
	}

	private Farmer? PrepareFakeFarmer(GraphicsDevice gd, CustomNpcAppearance app, VanillaCreatorCatalog catalog)
	{
		if (Game1.player == null || Game1.content == null || FarmerRenderer.hairStylesTexture == null)
		{
			return null;
		}

		bool isMale = !string.Equals(app.Gender, "Female", StringComparison.OrdinalIgnoreCase);

		if (_fakeFarmer == null || _fakeDevice != gd)
		{
			if (_fakeFarmer != null)
			{
				try { _fakeFarmer.FarmerRenderer?.unload(); } catch { }
			}
			// 直接实例化完全离线的 Farmer，与 Game1.player 零共享对象引用，避免联机/单机下污染真实玩家装备 NetFields 树
			Farmer created = new(new FarmerSprite(null), Vector2.Zero, 1, "", new List<Item>(), isMale);
			created.isFakeEventActor = true;
			created.UniqueMultiplayerID = 0;
			created.bathingClothes.Set(false);
			created.swimming.Set(false);
			created.prismaticHair.Set(false);
			created.changeShoeColor("2");
			created.armOffset = Vector2.Zero;
			created.currentLocation = null;
			_fakeFarmer = created;
			_fakeDevice = gd;
			_lastBaseTexSignature = null;
		}

		Farmer fake = _fakeFarmer;
		fake.isFakeEventActor = true;
		fake.UniqueMultiplayerID = 0;
		fake.bathingClothes.Set(false);
		fake.swimming.Set(false);
		fake.prismaticHair.Set(false);
		fake.armOffset = Vector2.Zero;

		int skin = Math.Clamp(app.VanillaSkin, 0, CustomNpcStudioRules.VanillaSkinCount - 1);
		Color eyeColor = ParseHexOrDefault(app.VanillaEyeColorHex, DefaultEyeColor);
		string eyeHex = $"#{eyeColor.R:X2}{eyeColor.G:X2}{eyeColor.B:X2}";
		string validShirt = ResolveValidShirtId(app.VanillaShirtId, catalog.Shirts);
		BaseTextureSignature baseSig = new(isMale, skin, eyeHex, validShirt);

		// 仅在真正影响 baseTexture 的参数变化时重染底图并调用 MarkSpriteDirty，避免纯调发色/裤色反复重建底图
		if (!_lastBaseTexSignature.HasValue || _lastBaseTexSignature.Value != baseSig)
		{
			fake.changeGender(isMale);
			fake.changeSkinColor(skin, force: true);
			fake.changeEyeColor(eyeColor);
			fake.changeShirt(validShirt);
			fake.FarmerRenderer.MarkSpriteDirty();
			_lastBaseTexSignature = baseSig;
		}

		int validHair = ResolveValidHair(app.VanillaHair, catalog.HairIds);
		fake.changeHairStyle(validHair);
		fake.changeHairColor(ParseHexOrDefault(app.VanillaHairColorHex, DefaultHairColor));

		string validPants = ResolveValidPantsId(app.VanillaPantsId, catalog.Pants);
		fake.changePantStyle(validPants);
		fake.changePantsColor(ParseHexOrDefault(app.VanillaPantsColorHex, DefaultPantsColor));

		fake.changeAccessory(Math.Clamp(app.VanillaAccessory, -1, CustomNpcStudioRules.VanillaAccessoryCount - 1));
		return fake;
	}

	private static int ResolveValidHair(int requested, IReadOnlyList<int> hairIds)
	{
		if (hairIds.Count == 0)
		{
			return Math.Max(0, requested);
		}
		for (int i = 0; i < hairIds.Count; i++)
		{
			if (hairIds[i] == requested)
			{
				return requested;
			}
		}
		return hairIds[0];
	}

	private static string ResolveValidShirtId(string? requested, IReadOnlyList<VanillaOptionItem> shirts)
	{
		string id = string.IsNullOrWhiteSpace(requested) ? CustomNpcStudioRules.DefaultVanillaShirtId : requested.Trim();
		if (Game1.shirtData != null && Game1.shirtData.ContainsKey(id))
		{
			return id;
		}
		return shirts.Count > 0 ? shirts[0].Id : CustomNpcStudioRules.DefaultVanillaShirtId;
	}

	private static string ResolveValidPantsId(string? requested, IReadOnlyList<VanillaOptionItem> pants)
	{
		string id = string.IsNullOrWhiteSpace(requested) ? CustomNpcStudioRules.DefaultVanillaPantsId : requested.Trim();
		if (Game1.pantsData != null && Game1.pantsData.ContainsKey(id))
		{
			return id;
		}
		return pants.Count > 0 ? pants[0].Id : CustomNpcStudioRules.DefaultVanillaPantsId;
	}

	private static void Downsample4xTo64x384(Color[] src256x768, Color[] dst64x384)
	{
		Array.Clear(dst64x384, 0, dst64x384.Length);
		// RT 行 0..3 -> 输出行 0..3（y = 0..127，常规四向行走）
		DownsampleRows4x(src256x768, dst64x384, srcStartRow: 0, dstStartRow: 0, rowCount: 4);
		// RT 行 4..5 -> 输出行 10..11（y = 320..383，花舞节帧 40..47）
		DownsampleRows4x(src256x768, dst64x384, srcStartRow: 4, dstStartRow: 10, rowCount: 2);
	}

	private static void DownsampleRows4x(Color[] src, Color[] dst, int srcStartRow, int dstStartRow, int rowCount)
	{
		int pixelRows = rowCount * CellH;
		int srcPixelBaseY = srcStartRow * BakedCellH;
		int dstPixelBaseY = dstStartRow * CellH;
		for (int dy = 0; dy < pixelRows; dy++)
		{
			int syBase = srcPixelBaseY + dy * 4;
			int dstRow = (dstPixelBaseY + dy) * SpriteW;
			for (int x = 0; x < SpriteW; x++)
			{
				int sxBase = x * 4;
				Color picked = src[(syBase + 1) * BakedSheetW + (sxBase + 1)];
				if (picked.A == 0)
				{
					picked = FindOpaqueInBlock4x4(src, BakedSheetW, sxBase, syBase);
				}
				dst[dstRow + x] = picked;
			}
		}
	}

	private static void DownsampleSingleCell4x(Color[] src, int srcStride, int cellCol, int cellRow, Color[] dst16x32)
	{
		int baseX = cellCol * BakedCellW;
		int baseY = cellRow * BakedCellH;
		for (int y = 0; y < CellH; y++)
		{
			int syBase = baseY + y * 4;
			int dstRow = y * CellW;
			for (int x = 0; x < CellW; x++)
			{
				int sxBase = baseX + x * 4;
				Color picked = src[(syBase + 1) * srcStride + (sxBase + 1)];
				if (picked.A == 0)
				{
					picked = FindOpaqueInBlock4x4(src, srcStride, sxBase, syBase);
				}
				dst16x32[dstRow + x] = picked;
			}
		}
	}

	private static Color FindOpaqueInBlock4x4(Color[] src, int srcStride, int sxBase, int syBase)
	{
		for (int dy = 0; dy < 4; dy++)
		{
			int row = (syBase + dy) * srcStride + sxBase;
			for (int dx = 0; dx < 4; dx++)
			{
				Color c = src[row + dx];
				if (c.A > 0)
				{
					return c;
				}
			}
		}
		return Color.Transparent;
	}

	private static bool HasValidPixelContent(Color[] pixels, int minOpaque, int minLit)
	{
		int opaque = 0;
		int lit = 0;
		for (int i = 0; i < pixels.Length; i++)
		{
			Color c = pixels[i];
			if (c.A > 0)
			{
				opaque++;
				if (c.R + c.G + c.B >= 18)
				{
					lit++;
				}
			}
		}
		return opaque >= minOpaque && lit >= minLit;
	}

	/// <summary>
	/// 将 16x32 朝南静立帧的头肩半身（高 18px，切在垂手上方杜绝断手残影）以整数 3x（48x54，水平居中、offsetY=6）
	/// 锐利绘制到透明背景的 4 个 64x64 表情格（严格对齐星露谷 1.6 原版标准）：
	/// 0=平静（左上）、1=开心（右上，$h）、2=忧伤（左下，$s 垂眼+眉影+泪光）、3=害羞（右下，$u 双颊红晕+微惊小嘴）。
	/// </summary>
	private static void ComposeVanillaHeadPortrait(Color[] neutral16x32, Color[] softEyes16x32, Color[] dest128x128, int vanillaAccessory)
	{
		Array.Clear(dest128x128, 0, dest128x128.Length);

		int topRow = 0;
		for (int y = 0; y < 12; y++)
		{
			bool any = false;
			int row = y * CellW;
			for (int x = 0; x < CellW; x++)
			{
				if (neutral16x32[row + x].A > 0)
				{
					any = true;
					break;
				}
			}
			if (any)
			{
				topRow = y;
				break;
			}
		}

		// 取顶部 18 像素高（18 * 3 = 54px），只保留头顶/脸/颈部与衣领上肩，彻底切在垂手上方；水平居中 offsetX = 8，offsetY = 6
		int cropTop = Math.Clamp(topRow, 0, 2);
		const int cropH = 18;
		const int scale = 3;
		const int offsetX = (PortraitCell - CellW * scale) / 2; // 8
		const int offsetY = 6;

		// 0: 平静（左上，0,0）
		BlitScaled3x(dest128x128, 0, 0, neutral16x32, cropTop, cropH, offsetX, offsetY);

		// 1: 开心（右上，64,0，$h）—— 柔和笑眼 + 暖粉腮红 + 轻微笑意
		BlitScaled3x(dest128x128, PortraitCell, 0, softEyes16x32, cropTop, cropH, offsetX, offsetY);
		ApplyCheekBlush(dest128x128, PortraitCell, 0, cropTop, offsetX, offsetY, new Color(246, 134, 142), 0.34f);
		ApplySubtleSmile(dest128x128, PortraitCell, 0, cropTop, offsetX, offsetY);

		// 2: 忧伤（左下，0,64，$s）—— 垂眼 + 微垂眉影 + 右眼角泪光点缀
		BlitScaled3x(dest128x128, 0, PortraitCell, softEyes16x32, cropTop, cropH, offsetX, offsetY);
		ApplySadAccents(dest128x128, 0, PortraitCell, cropTop, offsetX, offsetY, vanillaAccessory);

		// 3: 害羞（右下，64,64，$u / 4 格立绘 love & shy）—— 睁大眼 + 浓郁双颊红晕 + 微惊羞涩小嘴
		BlitScaled3x(dest128x128, PortraitCell, PortraitCell, neutral16x32, cropTop, cropH, offsetX, offsetY);
		ApplyCheekBlush(dest128x128, PortraitCell, PortraitCell, cropTop, offsetX, offsetY, new Color(248, 118, 146), 0.46f);
		ApplySurprisedMouth(dest128x128, PortraitCell, PortraitCell, cropTop, offsetX, offsetY);
	}

	private static void BlitScaled3x(Color[] dest, int qx, int qy, Color[] src16x32, int cropTop, int cropH, int offsetX, int offsetY)
	{
		for (int sy = 0; sy < cropH; sy++)
		{
			int srcY = cropTop + sy;
			if (srcY < 0 || srcY >= CellH)
			{
				continue;
			}
			int dy0 = qy + offsetY + sy * 3;
			for (int sx = 0; sx < CellW; sx++)
			{
				Color c = src16x32[srcY * CellW + sx];
				if (c.A == 0)
				{
					continue;
				}
				int dx0 = qx + offsetX + sx * 3;
				for (int py = 0; py < 3; py++)
				{
					int pyAbs = dy0 + py;
					if (pyAbs < qy || pyAbs >= qy + PortraitCell)
					{
						continue;
					}
					int dstRow = pyAbs * PortraitW;
					for (int px = 0; px < 3; px++)
					{
						int pxAbs = dx0 + px;
						if (pxAbs >= qx && pxAbs < qx + PortraitCell)
						{
							dest[dstRow + pxAbs] = c;
						}
					}
				}
			}
		}
	}

	private static void ApplyCheekBlush(Color[] dest, int qx, int qy, int cropTop, int offsetX, int offsetY, Color blush, float alpha)
	{
		int cheekY = qy + offsetY + (13 - cropTop) * 3;
		int leftX = qx + offsetX + 4 * 3 + 1;
		int rightX = qx + offsetX + 10 * 3 + 2;
		BlendRectIfOpaque(dest, qx, qy, leftX, cheekY, 5, 3, blush, alpha);
		BlendRectIfOpaque(dest, qx, qy, rightX, cheekY, 5, 3, blush, alpha);
	}

	private static void ApplySubtleSmile(Color[] dest, int qx, int qy, int cropTop, int offsetX, int offsetY)
	{
		int my = qy + offsetY + (13 - cropTop) * 3 + 2;
		int mx = qx + offsetX + 7 * 3 + 1;
		Color lip = new(146, 72, 64);
		BlendRectIfOpaque(dest, qx, qy, mx, my, 4, 2, lip, 0.52f);
		BlendRectIfOpaque(dest, qx, qy, mx - 1, my - 1, 1, 1, lip, 0.36f);
		BlendRectIfOpaque(dest, qx, qy, mx + 4, my - 1, 1, 1, lip, 0.36f);
	}

	private static void ApplySurprisedMouth(Color[] dest, int qx, int qy, int cropTop, int offsetX, int offsetY)
	{
		int my = qy + offsetY + (13 - cropTop) * 3 + 1;
		int mx = qx + offsetX + 7 * 3 + 2;
		bool canHighlight = IsSkinBlendTarget(GetQuadrantPixel(dest, qx, qy, mx + 1, my + 1));
		BlendRectIfOpaque(dest, qx, qy, mx, my, 3, 3, new Color(156, 68, 72), 0.62f, skinOnly: true);
		if (canHighlight)
		{
			BlendRectIfOpaque(dest, qx, qy, mx + 1, my + 1, 1, 1, new Color(238, 154, 158), 0.55f, skinOnly: false);
		}
	}

	private static void ApplySadAccents(Color[] dest, int qx, int qy, int cropTop, int offsetX, int offsetY, int vanillaAccessory)
	{
		int browY = qy + offsetY + (10 - cropTop) * 3 + 1;
		BlendRectIfOpaque(dest, qx, qy, qx + offsetX + 5 * 3, browY, 4, 2, new Color(72, 64, 86), 0.24f, skinOnly: true);
		BlendRectIfOpaque(dest, qx, qy, qx + offsetX + 9 * 3 + 2, browY, 4, 2, new Color(72, 64, 86), 0.24f, skinOnly: true);

		int tearX = qx + offsetX + 10 * 3 + 1;
		int tearY = qy + offsetY + (13 - cropTop) * 3;
		if (IsEyewearAccessory(vanillaAccessory) || HasCoolLensPixel(dest, qx, qy, tearX, tearY, 2, 3))
		{
			// 避开眼镜镜片与下沿，向下微移 1 个源像素（3px）落在脸颊皮肤上
			tearY += 3;
		}
		bool canGlint = IsSkinBlendTarget(GetQuadrantPixel(dest, qx, qy, tearX, tearY));
		BlendRectIfOpaque(dest, qx, qy, tearX, tearY, 2, 3, new Color(142, 212, 250), 0.85f, skinOnly: true);
		if (canGlint)
		{
			BlendRectIfOpaque(dest, qx, qy, tearX, tearY, 1, 1, new Color(235, 248, 255), 0.90f, skinOnly: false);
		}
	}

	private static bool IsEyewearAccessory(int accessory) => accessory is 8 or 9 or 10 or 14 or 17 or 25;

	private static bool HasCoolLensPixel(Color[] dest, int qx, int qy, int x0, int y0, int w, int h)
	{
		for (int dy = 0; dy < h; dy++)
		{
			for (int dx = 0; dx < w; dx++)
			{
				Color c = GetQuadrantPixel(dest, qx, qy, x0 + dx, y0 + dy);
				if (c.A == 0)
				{
					continue;
				}
				if (c.B > c.R + 20 || (c.B >= 165 && c.G >= 165 && c.B >= c.R + 10))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static Color GetQuadrantPixel(Color[] dest, int qx, int qy, int px, int py)
	{
		if (px < qx || px >= qx + PortraitCell || py < qy || py >= qy + PortraitCell)
		{
			return Color.Transparent;
		}
		return dest[py * PortraitW + px];
	}

	private static bool IsSkinBlendTarget(Color cur)
	{
		if (cur.A == 0)
		{
			return false;
		}
		// 跳过深色轮廓描边与冷色眼镜镜片，仅对脸颊/皮肤暖色像素柔和晕染
		if (cur.R + cur.G + cur.B < 230)
		{
			return false;
		}
		if (cur.B > cur.R + 20)
		{
			return false;
		}
		return true;
	}

	private static void BlendRectIfOpaque(Color[] dest, int qx, int qy, int x0, int y0, int w, int h, Color tint, float alpha, bool skinOnly = true)
	{
		for (int dy = 0; dy < h; dy++)
		{
			int py = y0 + dy;
			if (py < qy || py >= qy + PortraitCell)
			{
				continue;
			}
			int row = py * PortraitW;
			for (int dx = 0; dx < w; dx++)
			{
				int px = x0 + dx;
				if (px < qx || px >= qx + PortraitCell)
				{
					continue;
				}
				Color cur = dest[row + px];
				if (skinOnly ? !IsSkinBlendTarget(cur) : cur.A == 0)
				{
					continue;
				}
				dest[row + px] = new Color(
					(byte)Math.Clamp((int)(cur.R + (tint.R - cur.R) * alpha), 0, 255),
					(byte)Math.Clamp((int)(cur.G + (tint.G - cur.G) * alpha), 0, 255),
					(byte)Math.Clamp((int)(cur.B + (tint.B - cur.B) * alpha), 0, 255),
					cur.A);
			}
		}
	}

	private static void BlitBlock(Color[] dest, int destW, Color[] src, int srcW, int srcH, int dx0, int dy0)
	{
		for (int y = 0; y < srcH; y++)
		{
			Array.Copy(src, y * srcW, dest, (dy0 + y) * destW + dx0, srcW);
		}
	}

	private RenderTarget2D EnsureTarget(GraphicsDevice gd)
	{
		if (_sheetRt == null || _sheetRt.IsDisposed || _rtDevice != gd)
		{
			if (_sheetRt != null && !_sheetRt.IsDisposed)
			{
				_sheetRt.Dispose();
			}
			_sheetRt = new RenderTarget2D(gd, BakedSheetW, BakedSheetH, false, SurfaceFormat.Color, DepthFormat.None);
			_rtDevice = gd;
		}
		return _sheetRt;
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

	private VanillaCreatorCatalog BuildCatalog(bool gameDataReady)
	{
		List<int> hairs = LoadHairIds();
		List<VanillaOptionItem> shirts = LoadShirts();
		List<VanillaOptionItem> pants = LoadPants();
		Color[] skins = LoadSkinSwatches();
		List<VanillaOptionItem> portraits = LoadVillagerPortraitTemplates();
		return new VanillaCreatorCatalog(hairs, shirts, pants, skins, portraits, gameDataReady);
	}

	private List<int> LoadHairIds()
	{
		try
		{
			List<int>? all = FarmerRenderer.hairStylesTexture != null ? Farmer.GetAllHairstyleIndices() : null;
			if (all is { Count: > 0 })
			{
				List<int> copy = new(all.Count);
				for (int i = 0; i < all.Count; i++)
				{
					copy.Add(all[i]);
				}
				return copy;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取原版发型目录失败，使用默认发型范围：{ex.Message}");
		}

		List<int> fallback = new(74);
		for (int i = 0; i < 74; i++)
		{
			fallback.Add(i);
		}
		return fallback;
	}

	private List<VanillaOptionItem> LoadShirts()
	{
		List<VanillaOptionItem> list = new();
		try
		{
			if (Game1.shirtData != null)
			{
				foreach (KeyValuePair<string, ShirtData> kv in Game1.shirtData)
				{
					if (kv.Value != null && kv.Value.CanChooseDuringCharacterCustomization)
					{
						string label = ResolveClothingLabel(kv.Value.DisplayName, kv.Value.Name, kv.Key);
						list.Add(new VanillaOptionItem(kv.Key, label));
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取原版上衣目录失败：{ex.Message}");
		}

		if (list.Count == 0)
		{
			list.Add(new VanillaOptionItem(CustomNpcStudioRules.DefaultVanillaShirtId, "#" + CustomNpcStudioRules.DefaultVanillaShirtId));
		}
		else
		{
			list.Sort(CompareOptionIds);
		}
		return list;
	}

	private List<VanillaOptionItem> LoadPants()
	{
		List<VanillaOptionItem> list = new();
		try
		{
			if (Game1.pantsData != null)
			{
				foreach (KeyValuePair<string, PantsData> kv in Game1.pantsData)
				{
					if (kv.Value != null && kv.Value.CanChooseDuringCharacterCustomization)
					{
						string label = ResolveClothingLabel(kv.Value.DisplayName, kv.Value.Name, kv.Key);
						list.Add(new VanillaOptionItem(kv.Key, label));
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取原版裤装目录失败：{ex.Message}");
		}

		if (list.Count == 0)
		{
			list.Add(new VanillaOptionItem(CustomNpcStudioRules.DefaultVanillaPantsId, "#" + CustomNpcStudioRules.DefaultVanillaPantsId));
		}
		else
		{
			list.Sort(CompareOptionIds);
		}
		return list;
	}

	private Color[] LoadSkinSwatches()
	{
		Color[] swatches = new Color[CustomNpcStudioRules.VanillaSkinCount];
		Array.Copy(VanillaCreatorCatalog.FallbackSkinSwatches, swatches, swatches.Length);
		try
		{
			if (Game1.content != null)
			{
				Texture2D tex = Game1.content.Load<Texture2D>("Characters\\Farmer\\skinColors");
				if (tex != null && !tex.IsDisposed && tex.Width >= 1 && tex.Height >= 1)
				{
					Color[] pixels = new Color[tex.Width * tex.Height];
					tex.GetData(pixels);
					int count = Math.Min(swatches.Length, tex.Height);
					// skinColors 每行 3 列：0=最暗阴影(260)，1=中调(261)，2=脸部主亮面肤色(262)
					int mainCol = Math.Min(2, tex.Width - 1);
					for (int i = 0; i < count; i++)
					{
						Color main = pixels[i * tex.Width + mainCol];
						if (main.A > 0)
						{
							swatches[i] = new Color(main.R, main.G, main.B, (byte)255);
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"采样原版 skinColors 失败，使用内置色卡：{ex.Message}");
		}
		return swatches;
	}

	private List<VanillaOptionItem> LoadVillagerPortraitTemplates()
	{
		List<VanillaOptionItem> list = new();
		try
		{
			if (Game1.characterData != null && Game1.content != null)
			{
				foreach (KeyValuePair<string, CharacterData> kv in Game1.characterData)
				{
					string id = kv.Key;
					CharacterData? data = kv.Value;
					if (string.IsNullOrWhiteSpace(id)
						|| data == null
						|| id.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					string portraitAsset = $"Portraits/{id}";
					bool exists = Game1.content.DoesAssetExist<Texture2D>(portraitAsset);
					if (!exists && !string.IsNullOrWhiteSpace(data.TextureName))
					{
						string texKey = NormalizeCharacterTextureKey(data.TextureName);
						exists = Game1.content.DoesAssetExist<Texture2D>($"Portraits/{texKey}");
					}
					if (!exists)
					{
						continue;
					}

					string display = ResolveClothingLabel(data.DisplayName, id, id);
					list.Add(new VanillaOptionItem(id, display));
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取村民立绘底板列表失败：{ex.Message}");
		}

		list.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
		return list;
	}

	private static string NormalizeCharacterTextureKey(string raw)
	{
		string texKey = raw.Trim().Replace('\\', '/');
		if (texKey.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase))
		{
			texKey = texKey.Substring("Characters/".Length);
		}
		return texKey;
	}

	private static string ResolveClothingLabel(string? tokenDisplayName, string? fallbackName, string id)
	{
		string parsed = "";
		if (!string.IsNullOrWhiteSpace(tokenDisplayName))
		{
			try
			{
				parsed = TokenParser.ParseText(tokenDisplayName) ?? "";
			}
			catch
			{
				parsed = "";
			}
		}
		parsed = CleanLabel(parsed);
		if (parsed.Length > 0 && !parsed.Contains("[LocalizedText", StringComparison.OrdinalIgnoreCase))
		{
			return parsed;
		}
		string name = CleanLabel(fallbackName);
		return name.Length > 0 ? name : "#" + id;
	}

	private static string CleanLabel(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		return raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
	}

	private static int CompareOptionIds(VanillaOptionItem a, VanillaOptionItem b)
	{
		bool aNum = int.TryParse(a.Id, out int ai);
		bool bNum = int.TryParse(b.Id, out int bi);
		if (aNum && bNum)
		{
			return ai.CompareTo(bi);
		}
		if (aNum) return -1;
		if (bNum) return 1;
		return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
	}
}
