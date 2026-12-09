using System;
using System.Collections.Generic;
using AISV.Core.Family;
using AISV.Core.Text;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Objects;

namespace AISV.Game.Family;

/// <summary>
/// 家庭世界像素渲染器（v0.9.1）：
/// 1) 农舍二/三级儿童房内按少年特长摆放专属可互动暖木角落道具（避让婴儿床、儿童床、家具、墙面拍立得与传送门）；
/// 2) 为上学阶段孩子与课堂替身背上精致的皮革树叶迷你像素书包，随朝向自动偏移与层深排序；
/// 3) 仅使用一张缓存的 128x64 Warm Hearth 程序化像素图集，稳态 DrawWorld 零堆分配。
/// </summary>
public sealed class FamilyWorldRenderer
{
	private const int AtlasW = 128;
	private const int AtlasH = 64;
	private const int NurseryMinX = 30;
	private const int NurseryMaxX = 41;
	private const int NurseryMinY = 14;
	private const int NurseryMaxY = 18;
	private const float PropScale = 3.0f;
	private const float BackpackScale = 2.5f;

	private static readonly Rectangle SrcFarmHelper = new(0, 0, 32, 32);
	private static readonly Rectangle SrcAngler = new(32, 0, 32, 32);
	private static readonly Rectangle SrcMuseumScholar = new(64, 0, 32, 32);
	private static readonly Rectangle SrcForestExplorer = new(96, 0, 32, 32);
	private static readonly Rectangle SrcSchoolBackpack = new(0, 32, 16, 16);
	private static readonly Rectangle SrcFloorShadow = new(16, 32, 32, 16);
	private static readonly Rectangle SrcFrontStraps = new(48, 32, 16, 16);
	private static readonly Vector2 BackpackOrigin = new(8f, 8f);

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;

	private readonly struct PlacedProp
	{
		public string Specialty { get; }
		public Point Tile { get; }
		public Rectangle Source { get; }

		public PlacedProp(string specialty, Point tile, Rectangle source)
		{
			Specialty = specialty;
			Tile = tile;
			Source = source;
		}
	}

	private readonly Func<FarmHouse, int, Rectangle?>? _getWallSlotRect;
	private readonly Func<IReadOnlyList<string>> _activeSpecialties;
	private readonly Func<string, bool>? _isSchoolKidOrStandIn;
	private readonly Func<int>? _activeSpecMask;

	private readonly List<PlacedProp> _resolvedProps = new(4);
	private readonly List<(string Specialty, Point Tile)> _propSnapshot = new(4);
	private readonly string[] _cachedPropsSpec = new string[4];

	private string _cachedHouseName = "";
	private int _cachedUpgrade = -1;
	private int _cachedSpecMask = -1;
	private int _cachedFurnitureCount = -1;
	private int _cachedFurnitureHash = 0;
	private int _cachedObjectsCount = -1;
	private bool _propsDirty = true;

	public FamilyWorldRenderer(
		Func<FarmHouse, int, Rectangle?>? getWallSlotRect,
		Func<IReadOnlyList<string>> activeSpecialties,
		Func<string, bool>? isSchoolKidOrStandIn,
		Func<int>? activeSpecMask = null)
	{
		_getWallSlotRect = getWallSlotRect;
		_activeSpecialties = activeSpecialties;
		_isSchoolKidOrStandIn = isSchoolKidOrStandIn;
		_activeSpecMask = activeSpecMask;
	}

	/// <summary>可选：实机预览兜底书包世界格坐标（当场景内暂无上学儿童替身时用于展示）。</summary>
	public Vector2? DemoBackpackPos { get; set; }

	public int DemoBackpackFacing { get; set; } = 2;

	public void Invalidate()
	{
		_cachedHouseName = "";
		_cachedUpgrade = -1;
		_cachedSpecMask = -1;
		_cachedFurnitureCount = -1;
		_cachedFurnitureHash = 0;
		_cachedObjectsCount = -1;
		_propsDirty = true;
		_resolvedProps.Clear();
		_propSnapshot.Clear();
	}

	public static void DisposeAtlas()
	{
		_atlas?.Dispose();
		_atlas = null;
		_atlasDevice = null;
	}

	public IReadOnlyList<(string Specialty, Point Tile)> ResolvedProps()
	{
		if (Game1.currentLocation is FarmHouse fh && fh.upgradeLevel >= 2)
		{
			EnsurePropsPlaced(fh);
		}
		return _propSnapshot;
	}

	/// <summary>在 RenderSteps.World_Sorted 中统一绘制农舍儿童房道具与上学书包（稳态零堆分配）。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		DrawFarmHouseProps(b);
		DrawSchoolBackpacks(b);
	}

	/// <summary>绘制农舍二/三级儿童房特长角落道具（稳态零堆分配）。</summary>
	public void DrawFarmHouseProps(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.eventUp || Game1.isFestival()
			|| Game1.currentLocation is not FarmHouse fh || fh.upgradeLevel < 2
			|| b.GraphicsDevice == null || b.GraphicsDevice.IsDisposed)
		{
			return;
		}

		EnsurePropsPlaced(fh);
		if (_resolvedProps.Count == 0)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		int viewW = Game1.viewport.Width;
		int viewH = Game1.viewport.Height;

		for (int i = 0; i < _resolvedProps.Count; i++)
		{
			PlacedProp prop = _resolvedProps[i];
			float centerX = prop.Tile.X * 64f + 32f;
			float bottomY = (prop.Tile.Y + 1) * 64f - 4f;
			Vector2 screenBase = Game1.GlobalToLocal(Game1.viewport, new Vector2(centerX, bottomY));

			if (screenBase.X < -128f || screenBase.Y < -128f || screenBase.X > viewW + 128f || screenBase.Y > viewH + 128f)
			{
				continue;
			}

			float layerDepth = Math.Clamp(bottomY / 10000f, 0.002f, 0.985f);
			Vector2 shadowPos = new(MathF.Round(screenBase.X - 48f), MathF.Round(screenBase.Y - 24f));
			b.Draw(atlas, shadowPos, SrcFloorShadow, Color.White * 0.52f, 0f, Vector2.Zero, PropScale, SpriteEffects.None, Math.Max(0.001f, layerDepth - 0.0004f));

			Vector2 propPos = new(MathF.Round(screenBase.X - 48f), MathF.Round(screenBase.Y - 96f));
			b.Draw(atlas, propPos, prop.Source, Color.White, 0f, Vector2.Zero, PropScale, SpriteEffects.None, layerDepth);
		}
	}

	/// <summary>绘制上学孩子与课堂替身背上的迷你像素书包（稳态零堆分配）。</summary>
	public void DrawSchoolBackpacks(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.eventUp || Game1.isFestival()
			|| Game1.currentLocation is not GameLocation loc
			|| b.GraphicsDevice == null || b.GraphicsDevice.IsDisposed)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		int viewW = Game1.viewport.Width;
		int viewH = Game1.viewport.Height;
		bool drewAny = false;

		var chars = loc.characters;
		for (int i = 0; i < chars.Count; i++)
		{
			NPC npc = chars[i];
			if (npc == null || npc.IsInvisible)
			{
				continue;
			}
			bool isSchool = (npc is Child ch && !ch.isSleeping.Value && KidGrowthService.Stage(ch) == KidStages.School)
				|| (npc.modData.TryGetValue(NpcBusy.StandInKey, out string? reason)
					&& string.Equals(reason, KidGrowthService.SchoolReason, StringComparison.Ordinal)
					&& (npc.Name.StartsWith("AISV_DemoSchool_", StringComparison.Ordinal) || (_isSchoolKidOrStandIn?.Invoke(npc.Name) ?? true)));
			if (!isSchool)
			{
				continue;
			}

			Vector2 local = npc.getLocalPosition(Game1.viewport);
			if (local.X < -96f || local.Y < -96f || local.X > viewW + 96f || local.Y > viewH + 96f)
			{
				continue;
			}

			float bob = npc.isMoving() ? MathF.Sin(npc.Position.X * 0.08f + npc.Position.Y * 0.08f) * 2f : 0f;
			float baseDepth = Math.Clamp(npc.StandingPixel.Y / 10000f, 0.002f, 0.985f);
			DrawBackpackSprite(b, atlas, local, npc.FacingDirection, bob, baseDepth);
			drewAny = true;
		}

		if (!drewAny && DemoBackpackPos is Vector2 demoTile)
		{
			Vector2 demoWorld = new(demoTile.X * 64f, demoTile.Y * 64f);
			Vector2 demoLocal = Game1.GlobalToLocal(Game1.viewport, demoWorld);
			float baseDepth = Math.Clamp((demoWorld.Y + 48f) / 10000f, 0.002f, 0.985f);
			DrawBackpackSprite(b, atlas, demoLocal, DemoBackpackFacing, 0f, baseDepth);
		}
	}

	/// <summary>交互检测：点击/调查儿童房特长道具时返回温暖的文字反馈。</summary>
	public bool TryInteract(FarmHouse? fh, Vector2 grabTile, out string toast)
	{
		toast = "";
		if (fh == null || fh.upgradeLevel < 2 || Game1.eventUp || Game1.isFestival())
		{
			return false;
		}
		EnsurePropsPlaced(fh);
		if (_resolvedProps.Count == 0)
		{
			return false;
		}

		int gx = (int)MathF.Floor(grabTile.X);
		int gy = (int)MathF.Floor(grabTile.Y);
		for (int i = 0; i < _resolvedProps.Count; i++)
		{
			PlacedProp prop = _resolvedProps[i];
			if (prop.Tile.X == gx && (prop.Tile.Y == gy || prop.Tile.Y == gy + 1))
			{
				toast = DescribePropToast(prop.Specialty);
				return toast.Length > 0;
			}
		}
		return false;
	}

	private static void DrawBackpackSprite(SpriteBatch b, Texture2D atlas, Vector2 localTileTopLeft, int facing, float bob, float baseDepth)
	{
		float ox;
		float oy;
		float depth;
		SpriteEffects fx = SpriteEffects.None;

		switch (facing)
		{
			case 0: // Up：背对镜头，书包在人物正前方显示
				ox = 32f;
				oy = -10f + bob;
				depth = Math.Min(0.995f, baseDepth + 0.0004f);
				break;
			case 2: // Down：面对镜头，书包本体在肩后，前肩带与上沿压在肩前
				ox = 32f;
				oy = -12f + bob;
				depth = Math.Max(0.001f, baseDepth - 0.0003f);
				break;
			case 1: // Right：朝右走，书包贴在左侧背部并露出缝线包身与叶饰
				ox = 17f;
				oy = -9f + bob;
				depth = Math.Max(0.001f, baseDepth - 0.0001f);
				break;
			default: // 3 Left：朝左走，书包贴在右侧背部
				ox = 47f;
				oy = -9f + bob;
				depth = Math.Max(0.001f, baseDepth - 0.0001f);
				fx = SpriteEffects.FlipHorizontally;
				break;
		}

		Vector2 drawPos = new(MathF.Round(localTileTopLeft.X + ox), MathF.Round(localTileTopLeft.Y + oy));
		b.Draw(atlas, drawPos, SrcSchoolBackpack, Color.White, 0f, BackpackOrigin, BackpackScale, fx, depth);
		if (facing == 2)
		{
			b.Draw(atlas, drawPos, SrcFrontStraps, Color.White, 0f, BackpackOrigin, BackpackScale, SpriteEffects.None, Math.Min(0.995f, baseDepth + 0.0003f));
		}
	}

	private void EnsurePropsPlaced(FarmHouse fh)
	{
		int furnitureCount = fh.furniture.Count;
		int objectsCount = fh.objects.Length;
		int furnitureHash = ComputeFurnitureHash(fh);
		string houseName = fh.NameOrUniqueName ?? "FarmHouse";
		bool layoutUnchanged = !_propsDirty
			&& _cachedHouseName == houseName
			&& _cachedUpgrade == fh.upgradeLevel
			&& _cachedFurnitureCount == furnitureCount
			&& _cachedFurnitureHash == furnitureHash
			&& _cachedObjectsCount == objectsCount;

		if (layoutUnchanged)
		{
			if (_activeSpecMask == null)
			{
				return;
			}
			int quickMask = _activeSpecMask();
			if (quickMask == _cachedSpecMask)
			{
				return;
			}
		}

		int specMask = _activeSpecMask != null ? _activeSpecMask() : ComputeSpecMask();
		if (layoutUnchanged && _cachedSpecMask == specMask)
		{
			return;
		}

		_cachedHouseName = houseName;
		_cachedUpgrade = fh.upgradeLevel;
		_cachedSpecMask = specMask;
		_cachedFurnitureCount = furnitureCount;
		_cachedFurnitureHash = furnitureHash;
		_cachedObjectsCount = objectsCount;
		_propsDirty = false;

		_resolvedProps.Clear();
		_propSnapshot.Clear();
		if (specMask == 0)
		{
			return;
		}

		int specCount = 0;
		if ((specMask & 1) != 0) _cachedPropsSpec[specCount++] = KidSpecialties.FarmHelper;
		if ((specMask & 2) != 0) _cachedPropsSpec[specCount++] = KidSpecialties.Angler;
		if ((specMask & 4) != 0) _cachedPropsSpec[specCount++] = KidSpecialties.MuseumScholar;
		if ((specMask & 8) != 0) _cachedPropsSpec[specCount++] = KidSpecialties.ForestExplorer;

		Rectangle? crib = fh.GetCribBounds();
		Point bed0 = fh.GetChildBedSpot(0);
		Point bed1 = fh.GetChildBedSpot(1);

		for (int i = 0; i < specCount; i++)
		{
			string spec = _cachedPropsSpec[i];
			if (!TryFindNurseryTile(fh, crib, bed0, bed1, out Point tile))
			{
				continue;
			}
			_resolvedProps.Add(new PlacedProp(spec, tile, SourceForSpecialty(spec)));
			_propSnapshot.Add((spec, tile));
		}
	}

	private static int ComputeFurnitureHash(FarmHouse fh)
	{
		var furniture = fh.furniture;
		int hash = furniture.Count * 397;
		for (int i = 0; i < furniture.Count; i++)
		{
			Furniture f = furniture[i];
			if (f == null || f.furniture_type.Value == Furniture.rug)
			{
				continue;
			}
			hash = unchecked(hash * 31 + (int)f.TileLocation.X);
			hash = unchecked(hash * 31 + (int)f.TileLocation.Y);
			hash = unchecked(hash * 31 + f.furniture_type.Value);
			hash = unchecked(hash * 31 + (f.ItemId?.GetHashCode(StringComparison.Ordinal) ?? 0));
		}
		return hash;
	}

	private int ComputeSpecMask()
	{
		IReadOnlyList<string> specs = _activeSpecialties();
		int mask = 0;
		for (int i = 0; i < specs.Count; i++)
		{
			mask |= SpecialtyBit(specs[i]);
		}
		return mask;
	}

	private static int SpecialtyBit(string? specialty)
	{
		if (string.IsNullOrWhiteSpace(specialty))
		{
			return 0;
		}
		ReadOnlySpan<char> span = specialty.AsSpan().Trim();
		if (span.Equals(KidSpecialties.FarmHelper.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 1;
		}
		if (span.Equals(KidSpecialties.Angler.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 2;
		}
		if (span.Equals(KidSpecialties.MuseumScholar.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 4;
		}
		if (span.Equals(KidSpecialties.ForestExplorer.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 8;
		}
		return 0;
	}

	private bool TryFindNurseryTile(FarmHouse fh, Rectangle? crib, Point bed0, Point bed1, out Point result)
	{
		// 第一轮优先间隔至少 2 格的靠边安全点；第二轮放宽到任意可用空地。
		for (int pass = 0; pass < 2; pass++)
		{
			bool enforceSpacing = pass == 0;
			for (int y = NurseryMinY; y <= NurseryMaxY; y++)
			{
				for (int x = NurseryMinX; x <= NurseryMaxX; x++)
				{
					if (!IsSafeNurseryTile(fh, crib, bed0, bed1, x, y))
					{
						continue;
					}
					if (enforceSpacing && IsNearPlacedProp(x, y))
					{
						continue;
					}
					if (IsAlreadyPlaced(x, y))
					{
						continue;
					}
					result = new Point(x, y);
					return true;
				}
			}
		}
		result = Point.Zero;
		return false;
	}

	private bool IsAlreadyPlaced(int x, int y)
	{
		for (int i = 0; i < _resolvedProps.Count; i++)
		{
			Point t = _resolvedProps[i].Tile;
			if (t.X == x && t.Y == y)
			{
				return true;
			}
		}
		return false;
	}

	private bool IsNearPlacedProp(int x, int y)
	{
		for (int i = 0; i < _resolvedProps.Count; i++)
		{
			Point t = _resolvedProps[i].Tile;
			if (Math.Abs(t.X - x) + Math.Abs(t.Y - y) < 2)
			{
				return true;
			}
		}
		return false;
	}

	private bool IsSafeNurseryTile(FarmHouse fh, Rectangle? crib, Point bed0, Point bed1, int tx, int ty)
	{
		Vector2 tileVec = new(tx, ty);
		if (!fh.isTileOnMap(tileVec) || !fh.hasTileAt(tx, ty, "Back") || fh.hasTileAt(tx, ty, "Buildings") || !fh.isTilePassable(tileVec))
		{
			return false;
		}
		if (fh.objects.ContainsKey(tileVec))
		{
			return false;
		}
		if (crib.HasValue && crib.Value.Contains(tx, ty))
		{
			return false;
		}
		if (IsNearChildBed(bed0, tx, ty) || IsNearChildBed(bed1, tx, ty))
		{
			return false;
		}

		for (int i = 0; i < fh.warps.Count; i++)
		{
			Warp w = fh.warps[i];
			if (Math.Abs(w.X - tx) <= 1 && Math.Abs(w.Y - ty) <= 1)
			{
				return false;
			}
		}

		Point pt = new(tx, ty);
		if (fh.doors.ContainsKey(pt) || fh.doors.ContainsKey(new Point(tx, ty - 1)))
		{
			return false;
		}

		Rectangle tileWorldRect = new(tx * 64, ty * 64, 64, 64);
		for (int i = 0; i < fh.furniture.Count; i++)
		{
			Furniture f = fh.furniture[i];
			if (f == null || f.furniture_type.Value == Furniture.rug)
			{
				continue;
			}
			if (f.boundingBox.Value.Intersects(tileWorldRect) || ((int)f.TileLocation.X == tx && (int)f.TileLocation.Y == ty))
			{
				return false;
			}
		}

		if (_getWallSlotRect != null)
		{
			Rectangle tallPropFootprint = new(tx * 64, (ty - 1) * 64, 64, 128);
			for (int slot = 0; slot < 4; slot++)
			{
				Rectangle? wallRect = _getWallSlotRect(fh, slot);
				if (wallRect.HasValue && !wallRect.Value.IsEmpty && tallPropFootprint.Intersects(wallRect.Value))
				{
					return false;
				}
			}
		}

		return !fh.IsTileOccupiedBy(tileVec, CollisionMask.All, CollisionMask.Characters);
	}

	private static bool IsNearChildBed(Point bedSpot, int tx, int ty) =>
		bedSpot.X > 0 && bedSpot.Y > 0
		&& tx >= bedSpot.X - 1 && tx <= bedSpot.X + 1
		&& ty >= bedSpot.Y - 1 && ty <= bedSpot.Y + 2;

	private static Rectangle SourceForSpecialty(string specialty) => specialty switch
	{
		KidSpecialties.FarmHelper => SrcFarmHelper,
		KidSpecialties.Angler => SrcAngler,
		KidSpecialties.MuseumScholar => SrcMuseumScholar,
		KidSpecialties.ForestExplorer => SrcForestExplorer,
		_ => SrcFarmHelper
	};

	private static string DescribePropToast(string specialty) => specialty switch
	{
		KidSpecialties.FarmHelper => Tr.Get("family.prop.farmHelper", "小木画架上夹着动物草图，旁边的嫩芽木箱还散发着泥土清香。"),
		KidSpecialties.Angler => Tr.Get("family.prop.angler", "竹制小鱼竿架靠在墙边，木桶里还留着上次钓鱼挑的小亮片。"),
		KidSpecialties.MuseumScholar => Tr.Get("family.prop.scholar", "栎木标本架摆得整整齐齐，紫水晶和石英在灯光下闪闪发亮。"),
		KidSpecialties.ForestExplorer => Tr.Get("family.prop.explorer", "黄铜桌面望远镜对着窗外森林，旁边摊开着画满蘑菇的野外笔记。"),
		_ => ""
	};

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd))
		{
			return _atlas;
		}
		_atlas?.Dispose();
		_atlasPixels ??= BuildAtlasPixels();
		Texture2D tex = new(gd, AtlasW, AtlasH);
		tex.SetData(_atlasPixels);
		_atlas = tex;
		_atlasDevice = gd;
		return tex;
	}

	private static Color[] BuildAtlasPixels()
	{
		Color[] px = new Color[AtlasW * AtlasH];

		// Warm Hearth 调色板
		Color ink = new(44, 28, 22);
		Color woodDark = new(102, 58, 32);
		Color woodMid = new(158, 98, 52);
		Color woodLight = new(206, 146, 86);
		Color cream = new(248, 236, 212);
		Color paperShade = new(226, 208, 176);
		Color leafDark = new(48, 112, 56);
		Color leafMid = new(88, 166, 82);
		Color leafLight = new(138, 210, 112);
		Color bamboo = new(196, 176, 98);
		Color bambooDark = new(144, 124, 58);
		Color water = new(82, 168, 214);
		Color waterHi = new(166, 224, 248);
		Color amethyst = new(178, 102, 226);
		Color amethystHi = new(232, 186, 255);
		Color quartz = new(236, 244, 252);
		Color goldMid = new(234, 184, 62);
		Color goldHi = new(255, 234, 138);
		Color brassDark = new(146, 98, 34);
		Color redCap = new(214, 72, 66);
		Color leatherDark = new(118, 64, 34);
		Color leatherMid = new(166, 98, 52);
		Color leatherLight = new(204, 136, 82);

		// 0) farm_helper (0, 0, 32, 32): 迷你画架 + 嫩芽木箱
		int ox = 0;
		// 木画架双腿与画框
		FillRect(px, ox + 6, 18, 2, 12, woodDark);
		FillRect(px, ox + 17, 18, 2, 12, woodDark);
		FillRect(px, ox + 11, 19, 2, 9, woodDark);
		FillRect(px, ox + 4, 5, 16, 14, woodDark);
		FillRect(px, ox + 5, 6, 14, 12, woodMid);
		FillRect(px, ox + 6, 7, 12, 10, cream);
		// 画布上的太阳与小苗涂鸦
		FillRect(px, ox + 14, 8, 3, 3, goldMid);
		FillRect(px, ox + 8, 13, 8, 2, leafMid);
		FillRect(px, ox + 11, 10, 2, 4, leafDark);
		// 右下角嫩芽木箱
		FillRect(px, ox + 18, 21, 11, 9, woodDark);
		FillRect(px, ox + 19, 22, 9, 7, woodLight);
		OutlineRect(px, ox + 18, 21, 11, 9, ink);
		FillRect(px, ox + 20, 20, 7, 2, woodMid);
		FillRect(px, ox + 22, 16, 2, 4, leafDark);
		FillRect(px, ox + 20, 17, 3, 2, leafMid);
		FillRect(px, ox + 24, 16, 3, 2, leafLight);

		// 1) angler (32, 0, 32, 32): 迷你竹制鱼竿架 + 木水桶
		ox = 32;
		// 底座与支架
		FillRect(px, ox + 5, 25, 14, 5, woodDark);
		FillRect(px, ox + 6, 26, 12, 3, woodMid);
		OutlineRect(px, ox + 5, 25, 14, 5, ink);
		FillRect(px, ox + 8, 9, 2, 16, woodDark);
		FillRect(px, ox + 15, 9, 2, 16, woodDark);
		FillRect(px, ox + 7, 11, 11, 2, woodLight);
		// 两根竹竿斜靠 + 蓝羽鱼饵
		for (int k = 0; k < 18; k++)
		{
			SetPx(px, ox + 7 + k / 3, 5 + k, bamboo);
			SetPx(px, ox + 11 + k / 3, 4 + k, bambooDark);
		}
		FillRect(px, ox + 14, 13, 2, 4, water);
		SetPx(px, ox + 14, 17, redCap);
		// 右侧木水桶
		FillRect(px, ox + 19, 19, 9, 11, woodDark);
		FillRect(px, ox + 20, 20, 7, 9, woodMid);
		FillRect(px, ox + 20, 20, 7, 2, water);
		FillRect(px, ox + 22, 20, 3, 1, waterHi);
		FillRect(px, ox + 19, 24, 9, 1, brassDark);
		OutlineRect(px, ox + 19, 19, 9, 11, ink);

		// 2) museum_scholar (64, 0, 32, 32): 栎木矿物标本展示架
		ox = 64;
		FillRect(px, ox + 5, 6, 22, 24, woodDark);
		FillRect(px, ox + 6, 7, 20, 22, woodMid);
		OutlineRect(px, ox + 5, 6, 22, 24, ink);
		// 上下两格内嵌背板
		FillRect(px, ox + 7, 8, 18, 8, paperShade);
		FillRect(px, ox + 7, 19, 18, 8, paperShade);
		FillRect(px, ox + 6, 16, 20, 3, woodLight);
		// 紫水晶 + 白石英
		FillRect(px, ox + 9, 11, 5, 5, amethyst);
		FillRect(px, ox + 10, 9, 3, 2, amethyst);
		SetPx(px, ox + 11, 10, amethystHi);
		FillRect(px, ox + 18, 10, 4, 6, quartz);
		SetPx(px, ox + 19, 9, Color.White);
		// 下层金晶洞 + 翻开图鉴
		FillRect(px, ox + 9, 21, 5, 5, brassDark);
		FillRect(px, ox + 10, 22, 3, 3, goldMid);
		SetPx(px, ox + 11, 22, goldHi);
		FillRect(px, ox + 16, 22, 8, 4, cream);
		FillRect(px, ox + 19, 22, 2, 4, woodDark);

		// 3) forest_explorer (96, 0, 32, 32): 黄铜桌面望远镜 + 蘑菇野外笔记
		ox = 96;
		// 矮木桌
		FillRect(px, ox + 4, 18, 24, 3, woodLight);
		OutlineRect(px, ox + 4, 18, 24, 3, ink);
		FillRect(px, ox + 6, 21, 3, 9, woodDark);
		FillRect(px, ox + 23, 21, 3, 9, woodDark);
		// 黄铜三脚架与望远镜筒
		FillRect(px, ox + 10, 14, 2, 4, brassDark);
		FillRect(px, ox + 8, 16, 2, 2, brassDark);
		FillRect(px, ox + 12, 16, 2, 2, brassDark);
		FillRect(px, ox + 7, 10, 11, 4, goldMid);
		FillRect(px, ox + 16, 9, 4, 5, brassDark);
		FillRect(px, ox + 18, 10, 2, 3, waterHi);
		SetPx(px, ox + 10, 11, goldHi);
		// 右侧摊开的笔记本与小红蘑菇
		FillRect(px, ox + 17, 15, 8, 3, cream);
		FillRect(px, ox + 20, 15, 2, 3, woodDark);
		FillRect(px, ox + 22, 11, 5, 3, redCap);
		SetPx(px, ox + 23, 12, cream);
		SetPx(px, ox + 25, 11, cream);
		FillRect(px, ox + 23, 14, 3, 4, cream);

		// Extra (0, 32, 16, 16): 上学迷你像素书包（缝线皮革 + 黄铜扣 + 嫩绿小树叶挂饰）
		int by = 32;
		FillRect(px, 3, by + 2, 10, 11, leatherDark);
		FillRect(px, 4, by + 3, 8, 9, leatherMid);
		OutlineRect(px, 3, by + 2, 10, 11, ink);
		// 顶盖与缝线
		FillRect(px, 4, by + 3, 8, 4, leatherLight);
		SetPx(px, 5, by + 5, cream);
		SetPx(px, 10, by + 5, cream);
		// 黄铜扣与前袋
		FillRect(px, 7, by + 6, 2, 2, goldHi);
		FillRect(px, 5, by + 8, 6, 3, leatherDark);
		// 顶部小提手
		FillRect(px, 6, by + 1, 4, 1, ink);
		// 侧面嫩绿小树叶挂件
		FillRect(px, 11, by + 7, 3, 3, leafMid);
		SetPx(px, 12, by + 8, leafLight);

		// 正面朝下时叠加在肩前的双缝线背带与上沿 (48, 32, 16, 16)
		int sx = 48;
		FillRect(px, sx + 4, by + 2, 8, 2, leatherLight);
		OutlineRect(px, sx + 4, by + 2, 8, 2, ink);
		FillRect(px, sx + 4, by + 4, 2, 7, leatherDark);
		FillRect(px, sx + 10, by + 4, 2, 7, leatherDark);
		SetPx(px, sx + 5, by + 5, cream);
		SetPx(px, sx + 5, by + 8, goldHi);
		SetPx(px, sx + 10, by + 5, cream);
		SetPx(px, sx + 10, by + 8, goldHi);

		// 地面柔和椭圆阴影 (16, 32, 32, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 32; x++)
			{
				float dx = (x + 0.5f - 16f) / 13f;
				float dy = (y + 0.5f - 8f) / 5.5f;
				float d = MathF.Sqrt(dx * dx + dy * dy);
				if (d < 1f)
				{
					px[(32 + y) * AtlasW + 16 + x] = new Color(24, 18, 16) * (0.45f * (1f - d * d));
				}
			}
		}

		return px;
	}

	private static void SetPx(Color[] px, int x, int y, Color c)
	{
		if (x >= 0 && x < AtlasW && y >= 0 && y < AtlasH)
		{
			px[y * AtlasW + x] = c;
		}
	}

	private static void FillRect(Color[] px, int x, int y, int w, int h, Color c)
	{
		for (int yy = y; yy < y + h; yy++)
		{
			for (int xx = x; xx < x + w; xx++)
			{
				SetPx(px, xx, yy, c);
			}
		}
	}

	private static void OutlineRect(Color[] px, int x, int y, int w, int h, Color c)
	{
		for (int xx = x; xx < x + w; xx++)
		{
			SetPx(px, xx, y, c);
			SetPx(px, xx, y + h - 1, c);
		}
		for (int yy = y; yy < y + h; yy++)
		{
			SetPx(px, x, yy, c);
			SetPx(px, x + w - 1, yy, c);
		}
	}
}
