using System;
using System.Collections.Generic;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Life;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Life;

/// <summary>
/// 小镇永久像素地标渲染器（v0.9.0）：
/// 1) 将已完成的心愿（robin_gazebo / haley_exhibit / willy_contest / maru_invention）在 Town 地图绘制为可互动地标；
/// 2) 仅使用一张缓存的 128x64 Warm Hearth 程序化像素图集，稳态 DrawWorld 零堆分配；
/// 3) 严格使用 !Game1.eventUp &amp;&amp; !Game1.isFestival() &amp;&amp; Game1.currentLocation?.Name == "Town" 守卫与 5x5 螺旋无遮挡落点探测。
/// </summary>
public sealed class TownLandmarkRenderer
{
	private const int AtlasW = 128;
	private const int AtlasH = 64;
	private const int ExhibitAtlasX = 32;
	private const int ExhibitInnerX = ExhibitAtlasX + 6;
	private const int ExhibitInnerY = 7;
	private const int ExhibitInnerW = 20;
	private const int ExhibitInnerH = 14;
	private const int ExhibitPhotoX = ExhibitInnerX + 1;
	private const int ExhibitPhotoY = ExhibitInnerY + 1;
	private const int ExhibitPhotoW = ExhibitInnerW - 2;
	private const int ExhibitPhotoH = ExhibitInnerH - 2;

	private static readonly Color ExhibitCream = new(248, 236, 212);
	private static readonly Color ExhibitSky = new(118, 198, 238);
	private static readonly Color ExhibitSea = new(56, 142, 198);
	private static readonly Color ExhibitSunset = new(242, 146, 88);
	private static readonly Color ExhibitSand = new(238, 210, 148);
	private static readonly Color ExhibitLeafMid = new(82, 162, 78);
	private static readonly Color ExhibitGoldMid = new(244, 196, 58);
	private static readonly Color ExhibitGoldHi = new(255, 242, 152);

	private sealed class LandmarkSpec
	{
		public string GoalId { get; }
		public string TitleKey { get; }
		public string TitleFallback { get; }
		public Point PreferredTile { get; }
		public Rectangle Source { get; }
		public float Scale { get; }

		public LandmarkSpec(string goalId, string titleKey, string titleFallback, Point preferredTile, Rectangle source, float scale)
		{
			GoalId = goalId;
			TitleKey = titleKey;
			TitleFallback = titleFallback;
			PreferredTile = preferredTile;
			Source = source;
			Scale = scale;
		}
	}

	private sealed class PlacedLandmark
	{
		public LandmarkSpec Spec { get; }
		public Point Tile { get; set; }
		public string Title { get; set; }

		public PlacedLandmark(LandmarkSpec spec, Point tile, string title)
		{
			Spec = spec;
			Tile = tile;
			Title = title;
		}
	}

	private static readonly Rectangle SrcShadow = new(0, 32, 32, 16);
	private static readonly Rectangle SrcSparkle = new(32, 32, 16, 16);
	private static readonly Rectangle SrcBlossom = new(48, 32, 16, 16);
	private static readonly Rectangle SrcMintPulse = new(64, 32, 16, 16);

	private static readonly LandmarkSpec[] Specs =
	{
		new LandmarkSpec("robin_gazebo", "life.landmark.gazebo", "罗宾的花架凉亭", new Point(37, 66), new Rectangle(0, 0, 32, 32), 2.0f),
		new LandmarkSpec("haley_exhibit", "life.landmark.exhibit", "海莉的摄影展板", new Point(48, 63), new Rectangle(32, 0, 32, 32), 2.0f),
		new LandmarkSpec("willy_contest", "life.landmark.trophy", "威利的金鱼奖杯台", new Point(50, 70), new Rectangle(64, 0, 32, 32), 2.0f),
		new LandmarkSpec("maru_invention", "life.landmark.robot", "玛鲁的浇水机站", new Point(43, 72), new Rectangle(96, 0, 32, 32), 2.0f)
	};

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;
	private static Texture2D? _bakedExhibitSource;
	private static bool _hasCustomExhibitPhoto;

	private readonly Func<ModConfig> _config;
	private readonly LifeService _life;
	private readonly LifeBenefitService _benefits;
	private readonly ILog _log;

	private readonly List<PlacedLandmark> _resolved = new(4);
	private readonly List<(string GoalId, string Title, Point Tile)> _snapshot = new(4);
	private GameLocation? _resolvedLocation;
	private int _resolvedGoalSignature = -1;

	/// <summary>玩家点击海莉摄影展板（haley_exhibit）时的扩展回调（用于打开「海莉季度摄影展」弹窗）。</summary>
	public Action? OnHaleyExhibitOpened { get; set; }

	/// <summary>当前图集中的海莉摄影展板画心是否已预烘焙玩家/小镇实景照片。</summary>
	public bool HasCustomHaleyExhibitPhoto => _hasCustomExhibitPhoto;

	public TownLandmarkRenderer(Func<ModConfig> config, LifeService life, LifeBenefitService benefits, ILog log)
	{
		_config = config;
		_life = life;
		_benefits = benefits;
		_log = log;
	}

	public void Invalidate()
	{
		_resolvedLocation = null;
		_resolvedGoalSignature = -1;
		_resolved.Clear();
		_snapshot.Clear();
	}

	/// <summary>释放共享的程序化地标像素图集纹理资源。</summary>
	public static void DisposeAtlas()
	{
		_atlas?.Dispose();
		_atlas = null;
		_atlasDevice = null;
		_atlasPixels = null;
		_bakedExhibitSource = null;
		_hasCustomExhibitPhoto = false;
	}

	/// <summary>
	/// 在入城或新照片更新时（绘制热路径外）将精选实景照片降采样并预烘焙写回静态图集 `_atlas` 的海莉展板画心区域；
	/// 传入 null 时还原原本程序化海岸日光 3 格迷你照。保持 DrawWorld（World_Sorted）100% 零堆分配、零切纹理。
	/// </summary>
	public void UpdateHaleyExhibitPhoto(Texture2D? photoTex)
	{
		_atlasPixels ??= BuildAtlasPixels();

		if (photoTex == null || photoTex.IsDisposed || photoTex.Width <= 0 || photoTex.Height <= 0
			|| photoTex.Format != SurfaceFormat.Color)
		{
			if (_hasCustomExhibitPhoto || _bakedExhibitSource != null)
			{
				DrawDefaultHaleyExhibitArt(_atlasPixels);
				_bakedExhibitSource = null;
				_hasCustomExhibitPhoto = false;
				UploadAtlasPixelsIfReady();
			}
			return;
		}

		if (_hasCustomExhibitPhoto && ReferenceEquals(_bakedExhibitSource, photoTex))
		{
			return;
		}

		try
		{
			int srcW = photoTex.Width;
			int srcH = photoTex.Height;
			Color[] src = new Color[srcW * srcH];
			photoTex.GetData(src);

			BakePhotoIntoExhibitFrame(_atlasPixels, src, srcW, srcH);
			_bakedExhibitSource = photoTex;
			_hasCustomExhibitPhoto = true;
			UploadAtlasPixelsIfReady();
		}
		catch (Exception ex)
		{
			_log.Debug($"预烘焙海莉摄影展板照片失败，回退默认海岸画心：{ex.Message}");
			DrawDefaultHaleyExhibitArt(_atlasPixels);
			_bakedExhibitSource = null;
			_hasCustomExhibitPhoto = false;
			UploadAtlasPixelsIfReady();
		}
	}

	/// <summary>传送进 Town 或每日开局时计算并缓存已完成地标的安全落点（5x5 螺旋探测）。</summary>
	public void EnsurePlaced(GameLocation? town)
	{
		if (town == null || !string.Equals(town.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		LifeBook? book = _life.Book;
		if (book == null)
		{
			_resolved.Clear();
			_snapshot.Clear();
			_resolvedLocation = town;
			_resolvedGoalSignature = 0;
			return;
		}

		int sig = ComputeGoalSignature(book);
		if (ReferenceEquals(_resolvedLocation, town) && _resolvedGoalSignature == sig)
		{
			return;
		}

		_resolved.Clear();
		_snapshot.Clear();
		_resolvedLocation = town;
		_resolvedGoalSignature = sig;

		HashSet<Point> used = new();
		for (int i = 0; i < Specs.Length; i++)
		{
			LandmarkSpec spec = Specs[i];
			if (!IsLandmarkGoalCompleted(book, spec.GoalId))
			{
				continue;
			}
			Point tile = FindSpiralTile(town, spec.PreferredTile, used);
			used.Add(tile);
			string title = Tr.Get(spec.TitleKey, spec.TitleFallback);
			_resolved.Add(new PlacedLandmark(spec, tile, title));
			_snapshot.Add((spec.GoalId, title, tile));
			_log.Debug($"小镇地标就位：{spec.GoalId} -> Town({tile.X},{tile.Y})");
		}
	}

	/// <summary>在 RenderSteps.World_Sorted 中绘制小镇永久像素地标（稳态零堆分配）。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.eventUp || Game1.isFestival()
			|| Game1.currentLocation?.Name != "Town"
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.LifeOn || !cfg.LifeLandmarksOn)
		{
			return;
		}

		LifeBook? book = _life.Book;
		if (book == null)
		{
			return;
		}
		int sig = ComputeGoalSignature(book);
		if (!ReferenceEquals(_resolvedLocation, Game1.currentLocation) || _resolvedGoalSignature != sig)
		{
			EnsurePlaced(Game1.currentLocation);
		}
		if (_resolved.Count == 0)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		float timeSec = Game1.currentGameTime != null ? (float)Game1.currentGameTime.TotalGameTime.TotalSeconds : 0f;
		int viewW = Game1.viewport.Width;
		int viewH = Game1.viewport.Height;

		for (int i = 0; i < _resolved.Count; i++)
		{
			PlacedLandmark item = _resolved[i];
			LandmarkSpec spec = item.Spec;
			float tileCenterX = item.Tile.X * 64f + 32f;
			float bottomPixelY = (item.Tile.Y + 1) * 64f - 2f;
			Vector2 baseScreen = Game1.GlobalToLocal(Game1.viewport, new Vector2(tileCenterX, bottomPixelY));

			if (baseScreen.X < -128f || baseScreen.Y < -128f || baseScreen.X > viewW + 128f || baseScreen.Y > viewH + 128f)
			{
				continue;
			}

			float drawW = spec.Source.Width * spec.Scale;
			float drawH = spec.Source.Height * spec.Scale;
			float layerDepth = Math.Clamp(bottomPixelY / 10000f, 0.002f, 0.985f);

			// 1) 柔和地面阴影（排在本体下方）
			Vector2 shadowPos = new(MathF.Round(baseScreen.X - 32f), MathF.Round(baseScreen.Y - 18f));
			b.Draw(atlas, shadowPos, SrcShadow, Color.White * 0.65f, 0f, Vector2.Zero, 2.0f, SpriteEffects.None, Math.Max(0.001f, layerDepth - 0.0004f));

			// 2) 地标本体（bottom-centered 对齐脚底，layerDepth = bottomPixelY / 10000f）
			Vector2 spritePos = new(MathF.Round(baseScreen.X - drawW * 0.5f), MathF.Round(baseScreen.Y - drawH));
			b.Draw(atlas, spritePos, spec.Source, Color.White, 0f, Vector2.Zero, spec.Scale, SpriteEffects.None, layerDepth);

			// 3) 轻量呼吸点缀（花瓣/光点/信号灯，无堆分配）
			DrawAmbientAccent(b, atlas, spec.GoalId, baseScreen, drawH, timeSec, layerDepth + 0.0002f);
		}
	}

	/// <summary>交互检测：点击/调查小镇地标时触发长期回馈福利并给出提示。</summary>
	public bool TryInteract(GameLocation? loc, Vector2 grabTile, out string toast)
		=> TryInteract(loc, grabTile, out toast, out _);

	/// <summary>交互检测重载：点击/调查小镇地标时返回命中的地标 ID，并在命中海莉摄影展板时触发可选扩展回调。</summary>
	public bool TryInteract(GameLocation? location, Vector2 tile, out string toast, out string? hitGoalId)
	{
		toast = "";
		hitGoalId = null;
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.LifeOn || !cfg.LifeLandmarksOn || location == null
			|| !string.Equals(location.Name, "Town", StringComparison.OrdinalIgnoreCase)
			|| Game1.eventUp || Game1.isFestival())
		{
			return false;
		}
		EnsurePlaced(location);
		if (_resolved.Count == 0)
		{
			return false;
		}

		int gx = (int)MathF.Floor(tile.X);
		int gy = (int)MathF.Floor(tile.Y);
		PlacedLandmark? hit = null;
		for (int i = 0; i < _resolved.Count; i++)
		{
			PlacedLandmark p = _resolved[i];
			if (p.Tile.X == gx && (p.Tile.Y == gy || p.Tile.Y == gy + 1))
			{
				hit = p;
				break;
			}
		}
		if (hit == null)
		{
			return false;
		}

		hitGoalId = hit.Spec.GoalId;
		_benefits.ClaimLandmarkPerk(_life.Book, _life.Catalog, hit.Spec.GoalId, out toast);
		if (toast.Length == 0)
		{
			toast = hit.Title;
		}
		if (string.Equals(hit.Spec.GoalId, "haley_exhibit", StringComparison.OrdinalIgnoreCase) && OnHaleyExhibitOpened != null)
		{
			try
			{
				OnHaleyExhibitOpened.Invoke();
			}
			catch (Exception ex)
			{
				_log.Warn($"打开海莉摄影展弹窗回调异常：{ex.Message}");
			}
		}
		return true;
	}

	/// <summary>返回当前已解析的 Town 地标坐标列表（供 UI 与 aisv_v090_smoke 巡检）。</summary>
	public IReadOnlyList<(string GoalId, string Title, Point Tile)> ResolvedLandmarks()
	{
		if (Game1.getLocationFromName("Town") is GameLocation town)
		{
			EnsurePlaced(town);
		}
		return _snapshot;
	}

	private static void DrawAmbientAccent(SpriteBatch b, Texture2D atlas, string goalId, Vector2 baseScreen, float drawH, float t, float depth)
	{
		switch (goalId)
		{
			case "robin_gazebo":
			{
				float bob = MathF.Sin(t * 2.2f) * 3f;
				float alpha = 0.65f + 0.25f * MathF.Sin(t * 3.1f);
				b.Draw(atlas, new Vector2(MathF.Round(baseScreen.X - 24f), MathF.Round(baseScreen.Y - drawH + 10f + bob)), SrcBlossom, Color.White * alpha, 0f, Vector2.Zero, 1.4f, SpriteEffects.None, depth);
				break;
			}
			case "willy_contest":
			{
				float alpha = 0.50f + 0.45f * MathF.Sin(t * 4.5f);
				b.Draw(atlas, new Vector2(MathF.Round(baseScreen.X + 2f), MathF.Round(baseScreen.Y - drawH + 2f)), SrcSparkle, new Color(255, 240, 140) * alpha, 0f, Vector2.Zero, 1.4f, SpriteEffects.None, depth);
				break;
			}
			case "maru_invention":
			{
				float alpha = 0.45f + 0.55f * MathF.Abs(MathF.Sin(t * 3.6f));
				b.Draw(atlas, new Vector2(MathF.Round(baseScreen.X - 8f), MathF.Round(baseScreen.Y - drawH - 2f)), SrcMintPulse, Color.White * alpha, 0f, Vector2.Zero, 1.25f, SpriteEffects.None, depth);
				break;
			}
			default:
			{
				float alpha = 0.40f + 0.30f * MathF.Sin(t * 2.8f);
				b.Draw(atlas, new Vector2(MathF.Round(baseScreen.X + 10f), MathF.Round(baseScreen.Y - drawH + 6f)), SrcSparkle, new Color(255, 232, 178) * alpha, 0f, Vector2.Zero, 1.25f, SpriteEffects.None, depth);
				break;
			}
		}
	}

	private static bool IsLandmarkGoalCompleted(LifeBook book, string goalId)
	{
		for (int i = 0; i < book.Goals.Count; i++)
		{
			LifeGoal g = book.Goals[i];
			if (string.Equals(g.Id, goalId, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(g.Outcome, "done", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static int ComputeGoalSignature(LifeBook book)
	{
		int mask = 0;
		for (int i = 0; i < Specs.Length; i++)
		{
			if (IsLandmarkGoalCompleted(book, Specs[i].GoalId))
			{
				mask |= 1 << i;
			}
		}
		return mask;
	}

	private static Point FindSpiralTile(GameLocation town, Point preferred, HashSet<Point> used)
	{
		// 先在 5x5 螺旋内寻找安全无遮挡格子，若周围全被占用则保留 2 格兜底再回到首选格。
		for (int radius = 0; radius <= 2; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != radius)
					{
						continue;
					}
					Point candidate = new(preferred.X + dx, preferred.Y + dy);
					if (!used.Contains(candidate) && IsSafeTownTile(town, candidate))
					{
						return candidate;
					}
				}
			}
		}
		return preferred;
	}

	private static bool IsSafeTownTile(GameLocation town, Point p)
	{
		if (IsReservedTownSpot(p))
		{
			return false;
		}
		Vector2 v = new(p.X, p.Y);
		if (!town.isTileOnMap(v) || !town.hasTileAt(p.X, p.Y, "Back") || !town.isTilePassable(v))
		{
			return false;
		}
		if (town.isWaterTile(p.X, p.Y) || town.doesTileHaveProperty(p.X, p.Y, "Water", "Back") != null)
		{
			return false;
		}
		if (town.hasTileAt(p.X, p.Y, "Buildings"))
		{
			return false;
		}
		for (int i = 0; i < town.warps.Count; i++)
		{
			Warp w = town.warps[i];
			if (w.X == p.X && w.Y == p.Y)
			{
				return false;
			}
		}
		if (town.doors.ContainsKey(p) || town.doors.ContainsKey(new Point(p.X, p.Y - 1)))
		{
			return false;
		}
		return !town.IsTileOccupiedBy(v, CollisionMask.All, CollisionMask.Characters);
	}

	private static bool IsReservedTownSpot(Point p)
	{
		// 避开婚礼区域 (24..32, 59..69)、镇广场中心 (52, 68)、皮埃尔门口 (43, 58)、星之果实酒吧门口 (45, 71)、亚历克斯狗舍围栏 (53..57, 64..68)、河边约会长椅 (68..69, 58)。
		if (p.X >= 24 && p.X <= 32 && p.Y >= 59 && p.Y <= 69)
		{
			return true;
		}
		if (p.X >= 53 && p.X <= 57 && p.Y >= 64 && p.Y <= 68)
		{
			return true;
		}
		if ((p.X == 52 && p.Y == 68) || (p.X == 43 && p.Y == 58) || (p.X == 45 && p.Y == 71) || ((p.X == 68 || p.X == 69) && p.Y == 58))
		{
			return true;
		}
		return false;
	}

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
		Color stone = new(154, 150, 142);
		Color stoneDark = new(108, 104, 98);
		Color leafDark = new(48, 112, 56);
		Color leafMid = new(82, 162, 78);
		Color leafLight = new(132, 206, 108);
		Color blossom = new(244, 152, 178);
		Color blossomHi = new(255, 214, 228);
		Color sky = ExhibitSky;
		Color sea = ExhibitSea;
		Color goldDark = new(184, 126, 28);
		Color goldMid = ExhibitGoldMid;
		Color goldHi = ExhibitGoldHi;
		Color copperDark = new(142, 74, 42);
		Color copperMid = new(204, 114, 62);
		Color mint = new(116, 224, 192);
		Color mintHi = new(206, 252, 238);
		Color slate = new(84, 94, 108);

		// 1) robin_gazebo (0, 0, 32, 32)：暖木花架凉亭（藤蔓顶棚 + 粉花 + 双柱石阶）
		FillRect(px, 4, 26, 24, 4, stone);
		FillRect(px, 5, 29, 22, 2, stoneDark);
		OutlineRect(px, 4, 26, 24, 5, ink);
		// 左右木柱与横梁
		FillRect(px, 6, 10, 4, 17, woodMid);
		FillRect(px, 7, 10, 1, 17, woodLight);
		FillRect(px, 22, 10, 4, 17, woodMid);
		FillRect(px, 23, 10, 1, 17, woodLight);
		FillRect(px, 9, 21, 14, 3, woodDark);
		FillRect(px, 10, 21, 12, 2, woodLight);
		// 拱形花架顶棚与藤蔓
		FillRect(px, 3, 7, 26, 5, woodDark);
		FillRect(px, 4, 8, 24, 3, woodMid);
		FillRect(px, 6, 4, 20, 4, leafDark);
		FillRect(px, 4, 6, 24, 4, leafMid);
		FillRect(px, 8, 5, 16, 3, leafLight);
		// 垂蔓与粉色花簇
		FillRect(px, 5, 10, 3, 5, leafMid);
		FillRect(px, 24, 10, 3, 6, leafMid);
		FillRect(px, 7, 5, 3, 2, blossom);
		SetPx(px, 8, 5, blossomHi);
		FillRect(px, 14, 4, 4, 3, blossom);
		FillRect(px, 15, 4, 2, 1, blossomHi);
		FillRect(px, 21, 6, 3, 2, blossom);
		SetPx(px, 6, 12, blossom);
		SetPx(px, 25, 13, blossom);

		// 2) haley_exhibit (32, 0, 32, 32)：海莉的摄影展板（画架木框 + 三张海岸日光照片）
		int ox = ExhibitAtlasX;
		// 支架双腿
		FillRect(px, ox + 7, 22, 3, 9, woodDark);
		FillRect(px, ox + 22, 22, 3, 9, woodDark);
		FillRect(px, ox + 15, 23, 2, 7, woodDark);
		// 主木框与底托
		FillRect(px, ox + 4, 5, 24, 18, woodDark);
		FillRect(px, ox + 5, 6, 22, 16, woodMid);
		FillRect(px, ox + 3, 21, 26, 3, woodLight);
		OutlineRect(px, ox + 3, 21, 26, 3, ink);
		// 默认画心：奶油卡纸 + 三张迷你海岸照片 + 铜钉
		DrawDefaultHaleyExhibitArt(px);

		// 3) willy_contest (64, 0, 32, 32)：威利的金鱼奖杯台（栎木底座 + 铭牌 + 金鱼奖杯）
		ox = 64;
		FillRect(px, ox + 7, 25, 18, 5, woodDark);
		FillRect(px, ox + 8, 17, 16, 9, woodMid);
		FillRect(px, ox + 9, 17, 14, 2, woodLight);
		OutlineRect(px, ox + 7, 16, 18, 14, ink);
		// 金色铭牌与蓝丝带
		FillRect(px, ox + 11, 20, 10, 4, goldMid);
		FillRect(px, ox + 12, 21, 8, 2, goldHi);
		FillRect(px, ox + 14, 25, 4, 4, sea);
		// 金鱼奖杯杯座与鱼身
		FillRect(px, ox + 11, 14, 10, 3, goldDark);
		FillRect(px, ox + 14, 12, 4, 2, goldMid);
		FillRect(px, ox + 9, 6, 11, 6, goldMid);
		FillRect(px, ox + 11, 7, 7, 3, goldHi);
		FillRect(px, ox + 20, 7, 4, 4, goldDark);
		FillRect(px, ox + 21, 6, 3, 2, goldMid);
		FillRect(px, ox + 21, 10, 3, 2, goldMid);
		SetPx(px, ox + 11, 8, ink);

		// 4) maru_invention (96, 0, 32, 32)：玛鲁的浇水机站（黄铜天线 + 薄荷护目镜 + 铜壳充电座）
		ox = 96;
		// 充电底座
		FillRect(px, ox + 6, 25, 20, 5, slate);
		FillRect(px, ox + 7, 25, 18, 2, stone);
		OutlineRect(px, ox + 6, 25, 20, 5, ink);
		// 机器人双脚与铜机身
		FillRect(px, ox + 10, 22, 4, 3, copperDark);
		FillRect(px, ox + 18, 22, 4, 3, copperDark);
		FillRect(px, ox + 9, 11, 14, 11, copperMid);
		FillRect(px, ox + 10, 12, 12, 9, copperDark);
		FillRect(px, ox + 11, 13, 10, 6, copperMid);
		// 透明小水箱侧翼
		FillRect(px, ox + 6, 14, 3, 7, sky);
		FillRect(px, ox + 23, 14, 3, 7, sky);
		// 头部屏幕与薄荷亮眼
		FillRect(px, ox + 11, 7, 10, 6, slate);
		FillRect(px, ox + 12, 8, 8, 4, ink);
		FillRect(px, ox + 13, 9, 2, 2, mint);
		FillRect(px, ox + 17, 9, 2, 2, mint);
		SetPx(px, ox + 13, 9, mintHi);
		SetPx(px, ox + 17, 9, mintHi);
		// 天线与顶端指示灯
		FillRect(px, ox + 15, 3, 2, 4, goldDark);
		FillRect(px, ox + 14, 1, 4, 2, mint);

		// 底部柔和椭圆阴影 (0, 32, 32, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 32; x++)
			{
				float dx = (x + 0.5f - 16f) / 14f;
				float dy = (y + 0.5f - 8f) / 6f;
				float d = MathF.Sqrt(dx * dx + dy * dy);
				if (d < 1f)
				{
					px[(32 + y) * AtlasW + x] = new Color(24, 18, 16) * (0.45f * (1f - d * d));
				}
			}
		}

		// 亮光星点 (32, 32, 16, 16)
		FillRect(px, 39, 35, 2, 10, Color.White);
		FillRect(px, 35, 39, 10, 2, Color.White);
		FillRect(px, 38, 38, 4, 4, Color.White);

		// 落英花瓣 (48, 32, 16, 16)
		FillRect(px, 53, 37, 5, 4, blossom);
		FillRect(px, 54, 38, 3, 2, blossomHi);

		// 薄荷信号光晕 (64, 32, 16, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 16; x++)
			{
				float dx = (x + 0.5f - 8f) / 7f;
				float dy = (y + 0.5f - 8f) / 7f;
				float d = MathF.Sqrt(dx * dx + dy * dy);
				if (d < 1f)
				{
					px[(32 + y) * AtlasW + 64 + x] = mintHi * MathF.Pow(1f - d, 1.6f);
				}
			}
		}

		return px;
	}

	private static void UploadAtlasPixelsIfReady()
	{
		if (_atlas != null && !_atlas.IsDisposed && _atlasPixels != null)
		{
			_atlas.SetData(_atlasPixels);
		}
	}

	private static void DrawDefaultHaleyExhibitArt(Color[] px)
	{
		int ox = ExhibitAtlasX;
		FillRect(px, ExhibitInnerX, ExhibitInnerY, ExhibitInnerW, ExhibitInnerH, ExhibitCream);

		// 三张迷你海岸照片 + 铜钉
		FillRect(px, ox + 7, 8, 6, 6, ExhibitSky);
		FillRect(px, ox + 7, 11, 6, 2, ExhibitSea);
		FillRect(px, ox + 7, 13, 6, 1, ExhibitSand);
		SetPx(px, ox + 10, 8, ExhibitGoldMid);

		FillRect(px, ox + 14, 8, 11, 6, ExhibitSunset);
		FillRect(px, ox + 14, 11, 11, 2, ExhibitSea);
		FillRect(px, ox + 18, 9, 2, 2, ExhibitGoldHi);
		SetPx(px, ox + 19, 8, ExhibitGoldMid);

		FillRect(px, ox + 9, 15, 14, 5, ExhibitSky);
		FillRect(px, ox + 9, 17, 14, 2, ExhibitLeafMid);
		FillRect(px, ox + 9, 19, 14, 1, ExhibitSand);
		SetPx(px, ox + 16, 15, ExhibitGoldMid);
	}

	private static void BakePhotoIntoExhibitFrame(Color[] atlasPx, Color[] src, int srcW, int srcH)
	{
		// 保留 1px 奶油拍立得白边装裱卡纸，防止照片边缘与深棕木框粘连
		FillRect(atlasPx, ExhibitInnerX, ExhibitInnerY, ExhibitInnerW, ExhibitInnerH, ExhibitCream);

		float targetAspect = ExhibitPhotoW / (float)ExhibitPhotoH;
		float srcAspect = srcW / (float)srcH;
		float cropX = 0f;
		float cropY = 0f;
		float cropW = srcW;
		float cropH = srcH;
		if (srcAspect > targetAspect)
		{
			cropW = srcH * targetAspect;
			cropX = (srcW - cropW) * 0.5f;
		}
		else if (srcAspect < targetAspect)
		{
			cropH = srcW / targetAspect;
			cropY = (srcH - cropH) * 0.5f;
		}

		float stepX = cropW / ExhibitPhotoW;
		float stepY = cropH / ExhibitPhotoH;
		bool useAreaAverage = stepX >= 1.25f || stepY >= 1.25f;

		for (int dy = 0; dy < ExhibitPhotoH; dy++)
		{
			for (int dx = 0; dx < ExhibitPhotoW; dx++)
			{
				Color sampled;
				if (useAreaAverage)
				{
					int x0 = Math.Clamp((int)MathF.Floor(cropX + dx * stepX), 0, srcW - 1);
					int x1 = Math.Clamp((int)MathF.Ceiling(cropX + (dx + 1) * stepX) - 1, x0, srcW - 1);
					int y0 = Math.Clamp((int)MathF.Floor(cropY + dy * stepY), 0, srcH - 1);
					int y1 = Math.Clamp((int)MathF.Ceiling(cropY + (dy + 1) * stepY) - 1, y0, srcH - 1);

					int strideX = Math.Max(1, (x1 - x0 + 1) / 8);
					int strideY = Math.Max(1, (y1 - y0 + 1) / 8);
					long sumR = 0;
					long sumG = 0;
					long sumB = 0;
					long sumA = 0;
					int count = 0;
					for (int sy = y0; sy <= y1; sy += strideY)
					{
						int row = sy * srcW;
						for (int sx = x0; sx <= x1; sx += strideX)
						{
							Color c = src[row + sx];
							sumR += c.R;
							sumG += c.G;
							sumB += c.B;
							sumA += c.A;
							count++;
						}
					}
					if (count > 0)
					{
						byte r = (byte)Math.Clamp((int)(sumR / count), 0, 255);
						byte g = (byte)Math.Clamp((int)(sumG / count), 0, 255);
						byte b = (byte)Math.Clamp((int)(sumB / count), 0, 255);
						byte a = (byte)Math.Clamp((int)(sumA / count), 0, 255);
						sampled = BlendOntoCream(r, g, b, a);
					}
					else
					{
						sampled = ExhibitCream;
					}
				}
				else
				{
					float fx = Math.Clamp(cropX + (dx + 0.5f) * stepX - 0.5f, 0f, srcW - 1);
					float fy = Math.Clamp(cropY + (dy + 0.5f) * stepY - 0.5f, 0f, srcH - 1);
					int x0 = (int)MathF.Floor(fx);
					int y0 = (int)MathF.Floor(fy);
					int x1 = Math.Min(srcW - 1, x0 + 1);
					int y1 = Math.Min(srcH - 1, y0 + 1);
					float tx = fx - x0;
					float ty = fy - y0;

					Color c00 = src[y0 * srcW + x0];
					Color c10 = src[y0 * srcW + x1];
					Color c01 = src[y1 * srcW + x0];
					Color c11 = src[y1 * srcW + x1];
					Color top = Color.Lerp(c00, c10, tx);
					Color bot = Color.Lerp(c01, c11, tx);
					Color mix = Color.Lerp(top, bot, ty);
					sampled = BlendOntoCream(mix.R, mix.G, mix.B, mix.A);
				}

				SetPx(atlasPx, ExhibitPhotoX + dx, ExhibitPhotoY + dy, sampled);
			}
		}

		// 顶部装裱铜钉
		SetPx(atlasPx, ExhibitAtlasX + 15, ExhibitInnerY, ExhibitGoldMid);
		SetPx(atlasPx, ExhibitAtlasX + 16, ExhibitInnerY, ExhibitGoldHi);
	}

	private static Color BlendOntoCream(byte r, byte g, byte b, byte a)
	{
		if (a >= 250)
		{
			return new Color(r, g, b, (byte)255);
		}
		float alpha = a / 255f;
		float inv = 1f - alpha;
		return new Color(
			(byte)Math.Clamp((int)MathF.Round(r * alpha + ExhibitCream.R * inv), 0, 255),
			(byte)Math.Clamp((int)MathF.Round(g * alpha + ExhibitCream.G * inv), 0, 255),
			(byte)Math.Clamp((int)MathF.Round(b * alpha + ExhibitCream.B * inv), 0, 255),
			(byte)255);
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
