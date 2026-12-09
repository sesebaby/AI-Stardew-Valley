using System;
using System.Collections.Generic;
using AISV.Core.Config;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using xTile.Layers;

namespace AISV.Game.Court;

/// <summary>世界场景中的模式 B 待搜查线索点快照（零堆分配值类型）。</summary>
public readonly record struct CourtWorldClue(
	string ExhibitId,
	string Title,
	string LocationName,
	Point Tile,
	bool Collected);

/// <summary>
/// 鹈鹕镇社区法庭与悬案世界线索渲染器（Warm Hearth 木屋色调）：
/// 1) 缓存 160x128 程序化纯像素图集（胡桃木法官席、黄铜天平、红金桌帷、Law &amp; Order 警长蓝金星徽、证人木台、天鹅绒陪审地毯、黄铜提灯、火漆物证包与星芒）；
/// 2) 严格通过 RenderedStep(RenderSteps.World_Sorted) 的 DrawWorld(SpriteBatch) 绘制，按 StandingPixel.Y / 10000f 排序；
/// 3) 48 槽位固定值类型粒子池（陪审团绿星赞许/黄雾质疑/质证裂纹火花/悬案暖金微光），稳态零 LINQ、零托管堆分配；
/// 4) 管理按场地宽度自适应的舞台提灯真实 LightSource 及 0.25s 平滑镜头焦点推移（边界严格钳位，01:40 / 换图 / 回标题全清）。
/// </summary>
public sealed class CourtStageRenderer
{
	public const int MaxParticles = 48;
	public const int MaxWorldClues = 8;

	private const int AtlasW = 160;
	private const int AtlasH = 128;
	private const int CurfewTime = 2540;
	private const float DefaultFocusDuration = 0.25f;

	private const string LampLeftId = "AISV_Court_Lamp_L";
	private const string LampRightId = "AISV_Court_Lamp_R";

	// 严格对标 Warm Hearth (cottage) 色板
	private static readonly Color Bark = new(82, 42, 20);
	private static readonly Color Walnut = new(104, 56, 28);
	private static readonly Color Timber = new(142, 84, 40);
	private static readonly Color Wood = new(128, 74, 34);
	private static readonly Color Sapling = new(196, 134, 72);
	private static readonly Color Slip = new(255, 241, 206);
	private static readonly Color Parchment = new(250, 226, 176);
	private static readonly Color Seam = new(214, 168, 110);
	private static readonly Color Quill = new(86, 34, 14);
	private static readonly Color Honey = new(255, 226, 150);
	private static readonly Color Amber = new(214, 142, 20);
	private static readonly Color AmberPale = new(255, 226, 140);
	private static readonly Color Ember = new(219, 84, 54);
	private static readonly Color Berry = new(200, 70, 60);
	private static readonly Color VelvetDeep = new(118, 36, 40);
	private static readonly Color JuryGreen = new(96, 168, 62);
	private static readonly Color JuryGreenHi = new(176, 228, 120);
	private static readonly Color SkepticYellow = new(238, 194, 58);
	private static readonly Color SkepticWarm = new(255, 234, 148);
	private static readonly Color SweatLight = new(214, 240, 255);
	private static readonly Color SweatBlue = new(126, 186, 224);
	private static readonly Color SheriffBlue = new(44, 86, 146);
	private static readonly Color SheriffBlueHi = new(88, 142, 204);
	private static readonly Color ShadowTint = new(52, 30, 16);
	private static readonly Color LampSubtractColor = new(0, 62, 132);

	// 160x128 静态图集切片
	private static readonly Rectangle SrcBench = new(0, 0, 44, 32);
	private static readonly Rectangle SrcWitnessStand = new(44, 0, 26, 28);
	private static readonly Rectangle SrcScales = new(70, 0, 20, 18);
	private static readonly Rectangle SrcTownMedallion = new(90, 0, 14, 14);
	private static readonly Rectangle SrcSheriffBadge = new(104, 0, 14, 14);
	private static readonly Rectangle SrcLantern = new(118, 0, 14, 20);
	private static readonly Rectangle SrcClueParcel = new(132, 0, 18, 18);

	private static readonly Rectangle SrcRug = new(0, 36, 48, 24);
	private static readonly Rectangle SrcHalo = new(48, 36, 24, 24);
	private static readonly Rectangle SrcGreenApproval = new(72, 36, 12, 12);
	private static readonly Rectangle SrcYellowSkeptic = new(84, 36, 12, 12);
	private static readonly Rectangle SrcAmberSparkle = new(96, 36, 12, 12);
	private static readonly Rectangle SrcSweatDrop = new(108, 36, 10, 12);
	private static readonly Rectangle SrcCrackMark = new(118, 36, 14, 12);

	private enum ParticleKind : byte
	{
		None = 0,
		GreenApproval = 1,
		YellowSkeptic = 2,
		AmberSparkle = 3,
		Sweat = 4,
		Crack = 5
	}

	private struct Particle
	{
		public bool Active;
		public ParticleKind Kind;
		public Vector2 Pos;
		public Vector2 Vel;
		public float Age;
		public float Life;
		public float Scale;
		public float Rotation;
		public float Spin;
	}

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;

	private readonly Func<ModConfig> _config;
	private readonly Particle[] _particles = new Particle[MaxParticles];
	private readonly CourtWorldClue[] _clues = new CourtWorldClue[MaxWorldClues];
	private readonly Random _rng = new();

	private bool _courtActive;
	private string _venueName = "";
	private Point _anchorTile;
	private bool _policeTrimActive;
	private int _clueCount;
	private float _clueSparkleTimer;
	private float _elapsed;
	private GameLocation? _lightLocation;

	// 0.25s 平滑镜头推移状态
	private bool _cameraFocusActive;
	private bool _cameraReturning;
	private bool _weFrozeViewport;
	private Vector2 _focusStartTopLeft;
	private Vector2 _focusTargetWorld;
	private float _focusElapsed;
	private float _focusDuration = DefaultFocusDuration;

	public CourtStageRenderer(Func<ModConfig> config)
	{
		_config = config ?? (() => new ModConfig());
	}

	public bool IsStageActive => _courtActive || _clueCount > 0;

	public bool IsCourtActive => _courtActive;

	public string VenueName => _venueName;

	public Point AnchorTile => _anchorTile;

	public bool PoliceTrimActive => _policeTrimActive;

	public int ActiveParticleCount
	{
		get
		{
			int count = 0;
			for (int i = 0; i < MaxParticles; i++)
			{
				if (_particles[i].Active)
				{
					count++;
				}
			}
			return count;
		}
	}

	public static void DisposeAtlas()
	{
		_atlas?.Dispose();
		_atlas = null;
		_atlasDevice = null;
	}

	public void SyncCourtState(
		bool courtActive,
		string venueName,
		Point anchorTile,
		bool policeTrimActive)
	{
		bool wasActive = _courtActive;
		_courtActive = courtActive;
		_venueName = string.IsNullOrWhiteSpace(venueName) ? "" : venueName.Trim();
		_anchorTile = anchorTile;
		_policeTrimActive = policeTrimActive;

		if (!courtActive && wasActive)
		{
			ClearLights();
			ClearCameraFocusImmediate();
		}
	}

	public void SyncWorldClues(IReadOnlyList<CourtWorldClue>? clues)
	{
		_clueCount = 0;
		if (clues == null)
		{
			return;
		}
		int count = Math.Min(MaxWorldClues, clues.Count);
		for (int i = 0; i < count; i++)
		{
			_clues[i] = clues[i];
		}
		_clueCount = count;
	}

	/// <summary>检查当前地图指定地砖（或邻接 1 格）是否存在未搜集的闪光线索。</summary>
	public bool InspectClueAtTile(string? locationName, Point tile, out string exhibitId)
	{
		exhibitId = "";
		if (string.IsNullOrWhiteSpace(locationName) || _clueCount == 0)
		{
			return false;
		}
		string loc = locationName.Trim();
		for (int i = 0; i < _clueCount; i++)
		{
			ref readonly CourtWorldClue clue = ref _clues[i];
			if (clue.Collected || !string.Equals(clue.LocationName, loc, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (Math.Abs(clue.Tile.X - tile.X) <= 1 && Math.Abs(clue.Tile.Y - tile.Y) <= 1)
			{
				exhibitId = clue.ExhibitId;
				return true;
			}
		}
		return false;
	}

	/// <summary>检查当前位置是否位于法庭舞台讲台附近（供直接点击现场重开听证面板）。</summary>
	public bool IsTileNearBench(string? locationName, Point tile)
	{
		if (!_courtActive || string.IsNullOrWhiteSpace(locationName) || !string.Equals(locationName.Trim(), _venueName, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		return Math.Abs(tile.X - _anchorTile.X) <= 2 && Math.Abs(tile.Y - _anchorTile.Y) <= 2;
	}

	/// <summary>触发 0.25s 平滑镜头焦距推移，指向发言的证人或法官席。</summary>
	public void SetCameraFocus(Vector2 worldTarget, float durationSeconds = DefaultFocusDuration)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			return;
		}
		_focusStartTopLeft = new Vector2(Game1.viewport.X, Game1.viewport.Y);
		_focusTargetWorld = worldTarget;
		_focusElapsed = 0f;
		_focusDuration = Math.Clamp(durationSeconds, 0.08f, 1.0f);
		_cameraFocusActive = true;
		_cameraReturning = false;
	}

	/// <summary>在 0.25s 内平滑将镜头退回玩家中心。</summary>
	public void ClearCameraFocus(float durationSeconds = DefaultFocusDuration)
	{
		if (!_cameraFocusActive && !_weFrozeViewport)
		{
			return;
		}
		_focusStartTopLeft = new Vector2(Game1.viewport.X, Game1.viewport.Y);
		_focusElapsed = 0f;
		_focusDuration = Math.Clamp(durationSeconds, 0.08f, 1.0f);
		_cameraFocusActive = true;
		_cameraReturning = true;
	}

	public void ClearSceneVisualsOnly()
	{
		ClearLights();
		ClearParticles();
		ClearCameraFocusImmediate();
	}

	public void ClearAll()
	{
		_courtActive = false;
		_venueName = "";
		_anchorTile = Point.Zero;
		_policeTrimActive = false;
		_clueCount = 0;
		_clueSparkleTimer = 0f;
		ClearParticles();
		ClearLights();
		ClearCameraFocusImmediate();
	}

	public void TriggerJuryApprovalBurst(Vector2 worldPos)
	{
		if (!CanShowCourtVisuals())
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -54f), ParticleKind.GreenApproval, 3, 28f, 0.90f);
		SpawnBurst(worldPos + new Vector2(0f, -48f), ParticleKind.AmberSparkle, 2, 24f, 0.75f);
	}

	public void TriggerJurySkepticalBurst(Vector2 worldPos)
	{
		if (!CanShowCourtVisuals())
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -56f), ParticleKind.YellowSkeptic, 3, 24f, 0.95f);
	}

	public void TriggerContradictionStrike(Vector2 witnessWorldPos, Vector2 benchWorldPos)
	{
		if (!CanShowCourtVisuals())
		{
			return;
		}
		SpawnBurst(witnessWorldPos + new Vector2(0f, -44f), ParticleKind.Crack, 4, 34f, 0.80f);
		SpawnBurst(witnessWorldPos + new Vector2(0f, -56f), ParticleKind.Sweat, 3, 28f, 0.90f);
		SpawnBurst(benchWorldPos + new Vector2(0f, -32f), ParticleKind.AmberSparkle, 6, 46f, 0.85f);
	}

	public void TriggerClueSparkleBurst(Vector2 worldPos)
	{
		if (!Context.IsWorldReady || Game1.timeOfDay >= CurfewTime)
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -20f), ParticleKind.AmberSparkle, 7, 42f, 0.85f);
	}

	public void Update(float dtSeconds)
	{
		if (dtSeconds <= 0f)
		{
			return;
		}
		float dt = Math.Min(dtSeconds, 0.05f);
		_elapsed += dt;

		ModConfig cfg = _config();
		if (!Context.IsWorldReady || Game1.timeOfDay >= CurfewTime || Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp || !cfg.ModOn || (!cfg.CourtHearingOn && !cfg.CourtMysteryOn))
		{
			ClearSceneVisualsOnly();
			return;
		}

		UpdateParticles(dt);
		UpdateCameraFocus(dt);

		GameLocation? here = Game1.currentLocation;
		if (here != null && cfg.CourtMysteryOn && _clueCount > 0)
		{
			_clueSparkleTimer -= dt;
			if (_clueSparkleTimer <= 0f)
			{
				_clueSparkleTimer = 0.95f;
				EmitVisibleClueSparkles(here.Name ?? "");
			}
		}

		SyncLights();
	}

	/// <summary>0.25s 平滑镜头焦距推移与边界钳位。</summary>
	public void UpdateCameraFocus(float dt)
	{
		if (!_cameraFocusActive)
		{
			return;
		}
		GameLocation? here = Game1.currentLocation;
		if (here == null || here.Map == null || Game1.player == null || (_courtActive && !string.Equals(here.Name, _venueName, StringComparison.OrdinalIgnoreCase)))
		{
			ClearCameraFocusImmediate();
			return;
		}

		_focusElapsed += Math.Max(0f, dt);
		float rawT = _focusDuration > 0.001f ? Math.Clamp(_focusElapsed / _focusDuration, 0f, 1f) : 1f;
		float smooth = rawT * rawT * (3f - 2f * rawT);

		Vector2 goalWorld = _cameraReturning
			? Game1.player.StandingPixel.ToVector2()
			: _focusTargetWorld;
		Vector2 clampedGoalTopLeft = ClampViewportTopLeft(here, goalWorld);

		Vector2 current = Vector2.Lerp(_focusStartTopLeft, clampedGoalTopLeft, smooth);
		Game1.viewportFreeze = true;
		_weFrozeViewport = true;
		Game1.viewport.X = (int)MathF.Round(current.X);
		Game1.viewport.Y = (int)MathF.Round(current.Y);

		if (rawT >= 1f)
		{
			if (_cameraReturning)
			{
				ClearCameraFocusImmediate();
			}
			else
			{
				_cameraFocusActive = false;
			}
		}
	}

	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.currentLocation == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || Game1.timeOfDay >= CurfewTime || Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return;
		}

		GameLocation here = Game1.currentLocation;
		string locName = here.Name ?? "";
		bool drawCourt = cfg.CourtHearingOn && _courtActive && string.Equals(locName, _venueName, StringComparison.OrdinalIgnoreCase);
		bool drawClues = cfg.CourtMysteryOn && HasUncollectedClueIn(locName);

		if (!drawCourt && !drawClues && ActiveParticleCount == 0)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);

		if (drawCourt)
		{
			DrawCourtroomProps(b, atlas);
		}
		if (drawClues)
		{
			DrawWorldClues(b, atlas, locName);
		}

		DrawParticles(b, atlas);
	}

	private bool CanShowCourtVisuals()
	{
		ModConfig cfg = _config();
		return cfg.ModOn
			&& cfg.CourtHearingOn
			&& Context.IsWorldReady
			&& Game1.timeOfDay < CurfewTime
			&& !Utility.isFestivalDay()
			&& !Game1.isFestival()
			&& !Game1.eventUp;
	}

	private void DrawCourtroomProps(SpriteBatch b, Texture2D atlas)
	{
		Vector2 center = BenchCenterWorld();
		Vector2 centerScreen = Game1.GlobalToLocal(Game1.viewport, center);
		if (centerScreen.X < -340f || centerScreen.Y < -280f
			|| centerScreen.X > Game1.viewport.Width + 340f || centerScreen.Y > Game1.viewport.Height + 280f)
		{
			return;
		}

		// 1. 天鹅绒陪审隔离地毯（严格贴地层深 0.0014f）
		Vector2 rugWorld = center + new Vector2(0f, 52f);
		Vector2 rugScreen = Game1.GlobalToLocal(Game1.viewport, rugWorld);
		b.Draw(atlas, new Vector2(MathF.Round(rugScreen.X - 72f), MathF.Round(rugScreen.Y - 24f)), SrcRug, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, 0.0014f);

		// 2. 法官胡桃木审理台 + 桌帷（StandingPixel.Y / 10000f 排序）
		Vector2 benchWorld = center + new Vector2(0f, 12f);
		float benchDepth = Math.Clamp((benchWorld.Y + 26f) / 10000f, 0.002f, 0.985f);
		Vector2 benchScreen = Game1.GlobalToLocal(Game1.viewport, benchWorld);
		b.Draw(atlas, new Vector2(MathF.Round(benchScreen.X - 66f), MathF.Round(benchScreen.Y - 64f)), SrcBench, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, benchDepth);

		// 桌台正面勋章：常规为小镇金橡木徽章；Law & Order SV 联动且监狱加载时切换为蓝金警长星徽
		Rectangle medallionSrc = _policeTrimActive ? SrcSheriffBadge : SrcTownMedallion;
		b.Draw(atlas, new Vector2(MathF.Round(benchScreen.X - 18f), MathF.Round(benchScreen.Y - 28f)), medallionSrc, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, benchDepth + 0.0003f);

		// 法官席台面黄铜平衡天平
		b.Draw(atlas, new Vector2(MathF.Round(benchScreen.X + 26f), MathF.Round(benchScreen.Y - 94f)), SrcScales, Color.White, 0f, Vector2.Zero, 2.2f, SpriteEffects.None, benchDepth + 0.0004f);

		GetStagePropOffsets(
			out Vector2 witnessOffset,
			out Vector2 leftLanternOffset,
			out Vector2 rightLanternOffset,
			out _,
			out _);

		// 3. 证人木质证言台（偏左前侧，按场地宽度适配，避开桌椅与 NPC 头顶气泡）
		Vector2 witnessWorld = center + witnessOffset;
		float witnessDepth = Math.Clamp((witnessWorld.Y + 22f) / 10000f, 0.002f, 0.985f);
		Vector2 witnessScreen = Game1.GlobalToLocal(Game1.viewport, witnessWorld);
		b.Draw(atlas, new Vector2(MathF.Round(witnessScreen.X - 32f), MathF.Round(witnessScreen.Y - 56f)), SrcWitnessStand, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, witnessDepth);

		// 4. 两侧暖黄煤油提灯（按场地宽度置位，避让桌椅与 NPC 头顶文字和表情）
		DrawStageLantern(b, atlas, center + leftLanternOffset, 0f);
		DrawStageLantern(b, atlas, center + rightLanternOffset, 1.7f);
	}

	private void DrawStageLantern(SpriteBatch b, Texture2D atlas, Vector2 worldPos, float phaseOffset)
	{
		float depth = Math.Clamp((worldPos.Y + 14f) / 10000f, 0.002f, 0.985f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		float pulse = 0.25f + 0.07f * MathF.Sin(_elapsed * 4.0f + phaseOffset);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 30f), MathF.Round(screen.Y - 64f)), SrcHalo, AmberPale * pulse, 0f, Vector2.Zero, 2.6f, SpriteEffects.None, depth - 0.0002f);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 18f), MathF.Round(screen.Y - 48f)), SrcLantern, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, depth);
	}

	private void DrawWorldClues(SpriteBatch b, Texture2D atlas, string locName)
	{
		for (int i = 0; i < _clueCount; i++)
		{
			ref readonly CourtWorldClue clue = ref _clues[i];
			if (clue.Collected || !string.Equals(clue.LocationName, locName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			Vector2 worldPos = new(clue.Tile.X * 64f + 32f, clue.Tile.Y * 64f + 36f);
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
			if (screen.X < -96f || screen.Y < -96f || screen.X > Game1.viewport.Width + 96f || screen.Y > Game1.viewport.Height + 96f)
			{
				continue;
			}

			float bob = MathF.Sin(_elapsed * 3.4f + i * 1.3f) * 3f;
			float pulse = 0.26f + 0.12f * MathF.Sin(_elapsed * 4.8f + i * 1.9f);
			float depth = Math.Clamp((worldPos.Y + 12f) / 10000f, 0.002f, 0.985f);

			// 地面琥珀暖光晕
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 28f), MathF.Round(screen.Y - 26f)), SrcHalo, AmberPale * pulse, 0f, Vector2.Zero, 2.3f, SpriteEffects.None, depth - 0.0002f);
			// 火漆物证袋
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 18f), MathF.Round(screen.Y - 24f + bob)), SrcClueParcel, Color.White, 0f, Vector2.Zero, 2.0f, SpriteEffects.None, depth);
			// 角落闪亮星芒
			float starScale = 1.4f + 0.35f * MathF.Sin(_elapsed * 6.0f + i);
			b.Draw(atlas, new Vector2(MathF.Round(screen.X + 8f), MathF.Round(screen.Y - 30f + bob)), SrcAmberSparkle, Color.White * 0.92f, _elapsed * 0.8f, new Vector2(6f, 6f), starScale, SpriteEffects.None, depth + 0.0002f);
		}
	}

	private void EmitVisibleClueSparkles(string locName)
	{
		for (int i = 0; i < _clueCount; i++)
		{
			ref readonly CourtWorldClue clue = ref _clues[i];
			if (clue.Collected || !string.Equals(clue.LocationName, locName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			Vector2 worldPos = new(clue.Tile.X * 64f + 32f, clue.Tile.Y * 64f + 22f);
			SpawnBurst(worldPos, ParticleKind.AmberSparkle, 1, 18f, 0.80f);
		}
	}

	private bool HasUncollectedClueIn(string locName)
	{
		for (int i = 0; i < _clueCount; i++)
		{
			if (!_clues[i].Collected && string.Equals(_clues[i].LocationName, locName, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private void DrawParticles(SpriteBatch b, Texture2D atlas)
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			ref readonly Particle p = ref _particles[i];
			if (!p.Active)
			{
				continue;
			}
			float t = p.Life > 0f ? Math.Clamp(p.Age / p.Life, 0f, 1f) : 1f;
			float alpha = t > 0.70f ? Math.Clamp((1f - t) / 0.30f, 0f, 1f) : 1f;
			Rectangle src = p.Kind switch
			{
				ParticleKind.GreenApproval => SrcGreenApproval,
				ParticleKind.YellowSkeptic => SrcYellowSkeptic,
				ParticleKind.Sweat => SrcSweatDrop,
				ParticleKind.Crack => SrcCrackMark,
				_ => SrcAmberSparkle
			};
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, p.Pos);
			float depth = Math.Clamp((p.Pos.Y + 64f) / 10000f, 0.002f, 0.965f);
			Vector2 origin = new(src.Width * 0.5f, src.Height * 0.5f);
			b.Draw(atlas, screen, src, Color.White * alpha, p.Rotation, origin, p.Scale, SpriteEffects.None, depth);
		}
	}

	private void UpdateParticles(float dt)
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			ref Particle p = ref _particles[i];
			if (!p.Active)
			{
				continue;
			}
			p.Age += dt;
			if (p.Age >= p.Life)
			{
				p.Active = false;
				continue;
			}
			p.Pos += p.Vel * dt;
			p.Rotation += p.Spin * dt;
			if (p.Kind is ParticleKind.GreenApproval or ParticleKind.AmberSparkle)
			{
				p.Vel.Y -= 16f * dt;
			}
			else if (p.Kind == ParticleKind.Sweat)
			{
				p.Vel.Y += 42f * dt;
			}
		}
	}

	private void SpawnBurst(Vector2 origin, ParticleKind kind, int count, float speed, float life)
	{
		for (int c = 0; c < count; c++)
		{
			int slot = FindFreeParticleSlot();
			if (slot < 0)
			{
				return;
			}
			double angle = -Math.PI * 0.20 - _rng.NextDouble() * Math.PI * 0.60;
			float spd = speed * (0.65f + (float)_rng.NextDouble() * 0.60f);
			_particles[slot] = new Particle
			{
				Active = true,
				Kind = kind,
				Pos = origin + new Vector2((float)(_rng.NextDouble() * 14 - 7), (float)(_rng.NextDouble() * 8 - 4)),
				Vel = new Vector2(MathF.Cos((float)angle) * spd, MathF.Sin((float)angle) * spd),
				Age = 0f,
				Life = life * (0.85f + (float)_rng.NextDouble() * 0.30f),
				Scale = kind == ParticleKind.Crack ? 2.2f : 2.0f,
				Rotation = 0f,
				Spin = kind == ParticleKind.Crack ? 0f : (float)(_rng.NextDouble() * 2.2 - 1.1)
			};
		}
	}

	private int FindFreeParticleSlot()
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!_particles[i].Active)
			{
				return i;
			}
		}
		return -1;
	}

	private void ClearParticles()
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			_particles[i].Active = false;
		}
	}

	private void ClearCameraFocusImmediate()
	{
		_cameraFocusActive = false;
		_cameraReturning = false;
		if (_weFrozeViewport)
		{
			_weFrozeViewport = false;
			try
			{
				Game1.viewportFreeze = false;
			}
			catch
			{
			}
		}
	}

	private static Vector2 ClampViewportTopLeft(GameLocation loc, Vector2 worldCenter)
	{
		Layer? back = loc.Map?.GetLayer("Back");
		int mapW = back != null ? back.LayerWidth * 64 : Game1.viewport.Width;
		int mapH = back != null ? back.LayerHeight * 64 : Game1.viewport.Height;
		float x = mapW <= Game1.viewport.Width
			? (mapW - Game1.viewport.Width) * 0.5f
			: Math.Clamp(worldCenter.X - Game1.viewport.Width * 0.5f, 0f, mapW - Game1.viewport.Width);
		float y = mapH <= Game1.viewport.Height
			? (mapH - Game1.viewport.Height) * 0.5f
			: Math.Clamp(worldCenter.Y - Game1.viewport.Height * 0.5f, 0f, mapH - Game1.viewport.Height);
		return new Vector2(x, y);
	}

	private Vector2 BenchCenterWorld() => new(_anchorTile.X * 64f + 32f, _anchorTile.Y * 64f + 32f);

	private void GetStagePropOffsets(
		out Vector2 witnessOffset,
		out Vector2 leftLanternOffset,
		out Vector2 rightLanternOffset,
		out Vector2 leftLightOffset,
		out Vector2 rightLightOffset)
	{
		if (string.Equals(_venueName, "ManorHouse", StringComparison.OrdinalIgnoreCase))
		{
			witnessOffset = new Vector2(-84f, 44f);
			leftLanternOffset = new Vector2(-110f, -6f);
			rightLanternOffset = new Vector2(104f, -6f);
			leftLightOffset = new Vector2(-110f, -24f);
			rightLightOffset = new Vector2(104f, -24f);
		}
		else
		{
			witnessOffset = new Vector2(-112f, 64f);
			leftLanternOffset = new Vector2(-172f, 16f);
			rightLanternOffset = new Vector2(172f, 16f);
			leftLightOffset = new Vector2(-172f, -10f);
			rightLightOffset = new Vector2(172f, -10f);
		}
	}

	private void SyncLights()
	{
		if (!CanShowCourtVisuals() || !_courtActive || Game1.currentLocation == null || Game1.currentLightSources == null)
		{
			ClearLights();
			return;
		}

		GameLocation loc = Game1.currentLocation;
		if (_lightLocation != null && _lightLocation != loc)
		{
			ClearLights();
		}

		if (!string.Equals(loc.Name, _venueName, StringComparison.OrdinalIgnoreCase))
		{
			ClearLights();
			return;
		}

		Vector2 center = BenchCenterWorld();
		GetStagePropOffsets(out _, out _, out _, out Vector2 leftLightOffset, out Vector2 rightLightOffset);
		float flickerA = 2.25f + 0.14f * MathF.Sin(_elapsed * 5.8f);
		float flickerB = 2.25f + 0.14f * MathF.Cos(_elapsed * 6.2f);
		UpsertLight(LampLeftId, center + leftLightOffset, flickerA, loc.NameOrUniqueName);
		UpsertLight(LampRightId, center + rightLightOffset, flickerB, loc.NameOrUniqueName);
		_lightLocation = loc;
	}

	private static void UpsertLight(string id, Vector2 pos, float radius, string locName)
	{
		if (!Game1.currentLightSources.TryGetValue(id, out LightSource? light) || light == null)
		{
			Game1.currentLightSources[id] = new LightSource(
				id,
				LightSource.lantern,
				pos,
				radius,
				LampSubtractColor,
				LightSource.LightContext.None,
				0L,
				locName);
		}
		else
		{
			light.position.Value = pos;
			light.radius.Value = radius;
			light.onlyLocation.Value = locName;
		}
	}

	private void ClearLights()
	{
		try
		{
			if (Game1.currentLightSources != null)
			{
				Game1.currentLightSources.Remove(LampLeftId);
				Game1.currentLightSources.Remove(LampRightId);
			}
		}
		catch
		{
		}
		_lightLocation = null;
	}

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd))
		{
			return _atlas;
		}
		_atlas?.Dispose();
		_atlasDevice = gd;
		_atlas = new Texture2D(gd, AtlasW, AtlasH);
		_atlasPixels ??= new Color[AtlasW * AtlasH];
		Array.Clear(_atlasPixels, 0, _atlasPixels.Length);

		PaintBench(_atlasPixels, SrcBench);
		PaintWitnessStand(_atlasPixels, SrcWitnessStand);
		PaintScales(_atlasPixels, SrcScales);
		PaintTownMedallion(_atlasPixels, SrcTownMedallion);
		PaintSheriffBadge(_atlasPixels, SrcSheriffBadge);
		PaintLantern(_atlasPixels, SrcLantern);
		PaintClueParcel(_atlasPixels, SrcClueParcel);
		PaintRug(_atlasPixels, SrcRug);
		PaintHalo(_atlasPixels, SrcHalo);
		PaintGreenApproval(_atlasPixels, SrcGreenApproval);
		PaintYellowSkeptic(_atlasPixels, SrcYellowSkeptic);
		PaintAmberSparkle(_atlasPixels, SrcAmberSparkle);
		PaintSweatDrop(_atlasPixels, SrcSweatDrop);
		PaintCrackMark(_atlasPixels, SrcCrackMark);

		_atlas.SetData(_atlasPixels);
		return _atlas;
	}

	private static void Put(Color[] px, int x, int y, Color c)
	{
		if ((uint)x < AtlasW && (uint)y < AtlasH)
		{
			px[y * AtlasW + x] = c;
		}
	}

	private static void Fill(Color[] px, int x, int y, int w, int h, Color c)
	{
		for (int dy = 0; dy < h; dy++)
		{
			for (int dx = 0; dx < w; dx++)
			{
				Put(px, x + dx, y + dy, c);
			}
		}
	}

	private static void PaintBench(Color[] px, Rectangle r)
	{
		// 胡桃木审判席主台与红金桌帷
		Fill(px, r.X + 2, r.Y + 28, r.Width - 4, 3, ShadowTint * 0.55f);
		Fill(px, r.X + 2, r.Y + 6, r.Width - 4, 22, Bark);
		Fill(px, r.X + 4, r.Y + 8, r.Width - 8, 18, Walnut);
		Fill(px, r.X + 6, r.Y + 11, r.Width - 12, 13, Wood);
		// 桌沿高光
		Fill(px, r.X + 1, r.Y + 2, r.Width - 2, 5, Bark);
		Fill(px, r.X + 2, r.Y + 3, r.Width - 4, 3, Sapling);
		// 红金桌帷居中垂挂
		Fill(px, r.X + 12, r.Y + 8, 20, 17, Bark);
		Fill(px, r.X + 13, r.Y + 9, 18, 15, VelvetDeep);
		Fill(px, r.X + 14, r.Y + 10, 16, 12, Berry);
		Fill(px, r.X + 13, r.Y + 22, 18, 2, Amber);
		Fill(px, r.X + 15, r.Y + 23, 14, 1, Honey);
	}

	private static void PaintWitnessStand(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 24, r.Width - 4, 3, ShadowTint * 0.50f);
		Fill(px, r.X + 2, r.Y + 5, r.Width - 4, 20, Bark);
		Fill(px, r.X + 4, r.Y + 7, r.Width - 8, 16, Wood);
		Fill(px, r.X + 6, r.Y + 10, r.Width - 12, 10, Timber);
		Fill(px, r.X + 1, r.Y + 2, r.Width - 2, 4, Bark);
		Fill(px, r.X + 2, r.Y + 3, r.Width - 4, 2, Sapling);
		Fill(px, r.X + 8, r.Y + 12, 10, 2, Seam);
	}

	private static void PaintScales(Color[] px, Rectangle r)
	{
		// 黄铜正义天平
		Fill(px, r.X + 6, r.Y + 14, 8, 3, Bark);
		Fill(px, r.X + 7, r.Y + 14, 6, 2, Amber);
		Fill(px, r.X + 9, r.Y + 4, 2, 10, Amber);
		Fill(px, r.X + 9, r.Y + 2, 2, 2, Honey);
		Fill(px, r.X + 3, r.Y + 5, 14, 2, Honey);
		Put(px, r.X + 4, r.Y + 7, Bark);
		Put(px, r.X + 15, r.Y + 7, Bark);
		Put(px, r.X + 4, r.Y + 8, Amber);
		Put(px, r.X + 15, r.Y + 8, Amber);
		Fill(px, r.X + 2, r.Y + 9, 5, 2, Honey);
		Fill(px, r.X + 13, r.Y + 9, 5, 2, Honey);
	}

	private static void PaintTownMedallion(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 2, 10, 10, Bark);
		Fill(px, r.X + 3, r.Y + 3, 8, 8, Amber);
		Fill(px, r.X + 4, r.Y + 4, 6, 6, Honey);
		Fill(px, r.X + 6, r.Y + 4, 2, 6, Quill);
		Fill(px, r.X + 4, r.Y + 6, 6, 2, Amber);
	}

	private static void PaintSheriffBadge(Color[] px, Rectangle r)
	{
		// 联动 Law & Order SV 蓝金警长星徽
		Fill(px, r.X + 2, r.Y + 2, 10, 10, Bark);
		Fill(px, r.X + 3, r.Y + 3, 8, 8, SheriffBlue);
		Fill(px, r.X + 4, r.Y + 4, 6, 6, SheriffBlueHi);
		// 中心金色星芒
		Fill(px, r.X + 6, r.Y + 4, 2, 6, Honey);
		Fill(px, r.X + 4, r.Y + 6, 6, 2, Honey);
		Fill(px, r.X + 5, r.Y + 5, 4, 4, Amber);
		Put(px, r.X + 6, r.Y + 6, Slip);
		Put(px, r.X + 7, r.Y + 6, Slip);
	}

	private static void PaintLantern(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 5, r.Y + 1, 4, 2, Bark);
		Fill(px, r.X + 3, r.Y + 3, 8, 2, Amber);
		Fill(px, r.X + 3, r.Y + 5, 8, 9, Bark);
		Fill(px, r.X + 4, r.Y + 6, 6, 7, AmberPale);
		Fill(px, r.X + 5, r.Y + 8, 4, 4, Honey);
		Fill(px, r.X + 6, r.Y + 9, 2, 2, Ember);
		Fill(px, r.X + 2, r.Y + 14, 10, 4, Bark);
		Fill(px, r.X + 3, r.Y + 15, 8, 2, Timber);
	}

	private static void PaintClueParcel(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 14, 14, 2, ShadowTint * 0.55f);
		Fill(px, r.X + 2, r.Y + 4, 14, 11, Bark);
		Fill(px, r.X + 3, r.Y + 5, 12, 9, Parchment);
		Fill(px, r.X + 4, r.Y + 6, 10, 7, Slip);
		Fill(px, r.X + 3, r.Y + 9, 12, 2, Amber);
		Fill(px, r.X + 7, r.Y + 8, 4, 4, Berry);
		Put(px, r.X + 8, r.Y + 9, Honey);
	}

	private static void PaintRug(Color[] px, Rectangle r)
	{
		Fill(px, r.X, r.Y, r.Width, r.Height, Bark);
		Fill(px, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, Honey);
		Fill(px, r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6, Berry);
		Fill(px, r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10, VelvetDeep);
		Fill(px, r.X + 18, r.Y + 10, 12, 4, Amber * 0.80f);
	}

	private static void PaintHalo(Color[] px, Rectangle r)
	{
		float cx = r.Width * 0.5f;
		float cy = r.Height * 0.5f;
		float maxR = r.Width * 0.5f;
		for (int y = 0; y < r.Height; y++)
		{
			for (int x = 0; x < r.Width; x++)
			{
				float dist = MathF.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
				float a = Math.Clamp(1f - dist / maxR, 0f, 1f);
				Put(px, r.X + x, r.Y + y, Color.White * (a * a));
			}
		}
	}

	private static void PaintGreenApproval(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 1, 4, 10, JuryGreen);
		Fill(px, r.X + 1, r.Y + 4, 10, 4, JuryGreen);
		Fill(px, r.X + 3, r.Y + 3, 6, 6, JuryGreenHi);
		Fill(px, r.X + 5, r.Y + 5, 2, 2, Slip);
	}

	private static void PaintYellowSkeptic(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 2, 6, 2, SkepticYellow);
		Fill(px, r.X + 7, r.Y + 4, 2, 2, SkepticYellow);
		Fill(px, r.X + 5, r.Y + 6, 2, 2, SkepticWarm);
		Fill(px, r.X + 5, r.Y + 9, 2, 2, SkepticYellow);
	}

	private static void PaintAmberSparkle(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 5, r.Y + 1, 2, 10, Honey);
		Fill(px, r.X + 1, r.Y + 5, 10, 2, Honey);
		Fill(px, r.X + 4, r.Y + 4, 4, 4, AmberPale);
		Fill(px, r.X + 5, r.Y + 5, 2, 2, Slip);
	}

	private static void PaintSweatDrop(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 1, 2, 2, SweatBlue);
		Fill(px, r.X + 3, r.Y + 3, 4, 3, SweatBlue);
		Fill(px, r.X + 2, r.Y + 6, 6, 4, SweatLight);
		Fill(px, r.X + 3, r.Y + 10, 4, 1, SweatBlue);
	}

	private static void PaintCrackMark(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 2, 3, 2, Berry);
		Fill(px, r.X + 5, r.Y + 4, 3, 2, Ember);
		Fill(px, r.X + 7, r.Y + 6, 4, 2, Honey);
		Fill(px, r.X + 4, r.Y + 8, 3, 2, Berry);
	}
}
