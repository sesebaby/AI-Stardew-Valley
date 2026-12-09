using System;
using System.Collections.Generic;
using AISV.Core.Config;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Objects;

namespace AISV.Game.Election;

/// <summary>
/// 鹈鹕镇镇长竞选、广场路灯与抗议标语牌世界渲染器（严格 Warm Hearth 木屋色调）：
/// 1) 缓存 160x128 程序化纯像素图集（橡木演讲台、金徽章、红金彩旗、黄铜提灯、锻铁木柱路灯、花坛、木制抗议标语牌）；
/// 2) 仅通过 RenderedStep(RenderSteps.World_Sorted) 的 DrawWorld(SpriteBatch) 绘制，按 StandingPixel.Y / 10000f 严格深度排序；
/// 3) 48 槽位固定值类型粒子池（赞许金星/红心、不满烟雾/怒纹），稳态零 LINQ、零托管堆分配；
/// 4) 统一管理舞台提灯与 4 盏广场路灯真实 LightSource（01:40 / 换图 / 结束 / 回标题全清）。
/// </summary>
public sealed class ElectionStageRenderer
{
	public const int MaxParticles = 48;
	public const int MaxStreetlamps = 4;
	public const int MaxProtesters = 4;

	private const int AtlasW = 160;
	private const int AtlasH = 128;

	private const string DebateLampLeftId = "AISV_Election_DebateLamp_L";
	private const string DebateLampRightId = "AISV_Election_DebateLamp_R";
	private static readonly string[] StreetlampLightIds =
	{
		"AISV_Election_StreetLamp_0",
		"AISV_Election_StreetLamp_1",
		"AISV_Election_StreetLamp_2",
		"AISV_Election_StreetLamp_3"
	};

	// 严格对标 Warm Hearth (cottage) 色板 —— 禁止霓虹/冷蓝
	private static readonly Color Bark = new(82, 42, 20);
	private static readonly Color Timber = new(142, 84, 40);
	private static readonly Color Wood = new(128, 74, 34);
	private static readonly Color Sapling = new(196, 134, 72);
	private static readonly Color Slip = new(255, 241, 206);
	private static readonly Color Parchment = new(250, 226, 176);
	private static readonly Color Seam = new(214, 168, 110);
	private static readonly Color Quill = new(86, 34, 14);
	private static readonly Color Leaf = new(92, 148, 44);
	private static readonly Color LeafDeep = new(56, 104, 28);
	private static readonly Color Honey = new(255, 226, 150);
	private static readonly Color Amber = new(214, 142, 20);
	private static readonly Color AmberPale = new(255, 226, 140);
	private static readonly Color Rose = new(214, 120, 150);
	private static readonly Color Ember = new(219, 84, 54);
	private static readonly Color Berry = new(200, 70, 60);
	private static readonly Color VelvetDeep = new(118, 36, 40);
	private static readonly Color IronDark = new(46, 34, 28);
	private static readonly Color IronMid = new(78, 58, 46);
	private static readonly Color IronLight = new(118, 92, 74);
	private static readonly Color ShadowTint = new(52, 30, 16);
	private static readonly Color LampSubtractColor = new(0, 62, 132);

	// 160x128 静态图集切片
	private static readonly Rectangle SrcPodium = new(0, 0, 32, 32);
	private static readonly Rectangle SrcBunting = new(32, 0, 48, 16);
	private static readonly Rectangle SrcRug = new(80, 0, 48, 24);
	private static readonly Rectangle SrcLantern = new(128, 0, 14, 20);
	private static readonly Rectangle SrcHalo = new(0, 32, 24, 24);
	private static readonly Rectangle SrcStreetlamp = new(24, 32, 18, 44);
	private static readonly Rectangle SrcPlanterBox = new(42, 32, 26, 18);
	private static readonly Rectangle SrcPlacard = new(68, 32, 22, 26);
	private static readonly Rectangle SrcAngerMark = new(90, 32, 12, 12);
	private static readonly Rectangle SrcDiscontentPuff = new(102, 32, 12, 12);
	private static readonly Rectangle SrcSparkle = new(114, 32, 10, 10);
	private static readonly Rectangle SrcHeartMark = new(124, 32, 12, 10);
	private static readonly Rectangle SrcBannerPost = new(136, 32, 12, 36);

	private static readonly Point[] PreferredLampTiles =
	{
		new(27, 60),
		new(38, 60),
		new(27, 69),
		new(39, 71)
	};

	private static readonly Vector2[] FallbackProtestPositions =
	{
		new(43 * 64f + 32f, 73 * 64f + 32f),
		new(46 * 64f + 32f, 73 * 64f + 32f),
		new(49 * 64f + 32f, 73 * 64f + 32f)
	};

	private enum ParticleKind : byte
	{
		None = 0,
		Sparkle = 1,
		Heart = 2,
		Anger = 3,
		Discontent = 4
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
	private readonly Point[] _resolvedLampTiles = new Point[MaxStreetlamps];
	private readonly Vector2[] _protesterWorldPositions = new Vector2[MaxProtesters];
	private readonly Random _rng = new();

	private bool _debateActive;
	private string _debateVenue = "Town";
	private Point _debateAnchorTile;

	private bool _streetlampsActive;
	private int _resolvedLampCount;
	private GameLocation? _resolvedLampLocation;

	private bool _protestActive;
	private int _protesterCount;
	private float _protestParticleTimer;

	private float _elapsed;
	private GameLocation? _lightLocation;

	public ElectionStageRenderer(Func<ModConfig> config)
	{
		_config = config ?? (() => new ModConfig());
	}

	public bool IsStageActive => _debateActive || _streetlampsActive || _protestActive;

	public bool IsDebateStageActive => _debateActive;

	public bool AreStreetlampsActive => _streetlampsActive;

	public bool IsProtestActive => _protestActive;

	public Point DebateAnchorTile => _debateAnchorTile;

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

	public void SyncState(
		bool debateActive,
		string debateVenue,
		Point debateAnchorTile,
		bool streetlampsActive,
		bool protestActive)
	{
		bool wasDebate = _debateActive;
		_debateActive = debateActive;
		_debateVenue = string.IsNullOrWhiteSpace(debateVenue) ? "Town" : debateVenue;
		_debateAnchorTile = debateAnchorTile;
		_streetlampsActive = streetlampsActive;
		_protestActive = protestActive;

		if (!streetlampsActive)
		{
			_resolvedLampCount = 0;
			_resolvedLampLocation = null;
		}
		if (!protestActive)
		{
			_protesterCount = 0;
		}
		if (!IsStageActive && wasDebate)
		{
			ClearLights();
			ClearParticles();
		}
	}

	public void SetProtesterWorldPositions(IReadOnlyList<Vector2>? positions)
	{
		_protesterCount = 0;
		if (positions == null)
		{
			return;
		}
		int count = Math.Min(MaxProtesters, positions.Count);
		for (int i = 0; i < count; i++)
		{
			_protesterWorldPositions[i] = positions[i];
		}
		_protesterCount = count;
	}

	public void ClearSceneVisualsOnly()
	{
		ClearLights();
		ClearParticles();
		_resolvedLampCount = 0;
		_resolvedLampLocation = null;
	}

	public void ClearAll()
	{
		_debateActive = false;
		_debateVenue = "Town";
		_debateAnchorTile = Point.Zero;
		_streetlampsActive = false;
		_resolvedLampCount = 0;
		_resolvedLampLocation = null;
		_protestActive = false;
		_protesterCount = 0;
		_protestParticleTimer = 0f;
		ClearParticles();
		ClearLights();
	}

	public void TriggerApprovalBurst(Vector2 worldPos)
	{
		if (!CanShowVisuals())
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -52f), ParticleKind.Sparkle, 4, 34f, 0.85f);
		SpawnBurst(worldPos + new Vector2(0f, -58f), ParticleKind.Heart, 2, 26f, 0.95f);
	}

	public void TriggerBooBurst(Vector2 worldPos)
	{
		if (!CanShowVisuals())
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -54f), ParticleKind.Anger, 3, 28f, 0.90f);
		SpawnBurst(worldPos + new Vector2(0f, -48f), ParticleKind.Discontent, 3, 22f, 0.85f);
	}

	public void TriggerDebateGavelOrBell(Vector2 worldPos)
	{
		if (!CanShowVisuals())
		{
			return;
		}
		SpawnBurst(worldPos + new Vector2(0f, -24f), ParticleKind.Sparkle, 6, 44f, 0.80f);
	}

	public void Update(float dtSeconds)
	{
		if (dtSeconds <= 0f)
		{
			return;
		}
		float dt = Math.Min(dtSeconds, 0.05f);
		_elapsed += dt;

		if (!Context.IsWorldReady || Game1.timeOfDay >= 2540 || Game1.isFestival() || Game1.eventUp || !_config().ElectionOn || !_config().ElectionWorldPropsOn)
		{
			ClearSceneVisualsOnly();
			return;
		}

		UpdateParticles(dt);

		GameLocation? here = Game1.currentLocation;
		if (here != null && _streetlampsActive && string.Equals(here.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			EnsureStreetlampsResolved(here);
		}

		if (_protestActive && here != null && string.Equals(here.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			_protestParticleTimer -= dt;
			if (_protestParticleTimer <= 0f)
			{
				_protestParticleTimer = 1.65f;
				EmitProtestAmbientParticles();
			}
		}

		SyncLights();
	}

	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !CanShowVisuals() || Game1.currentLocation == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		GameLocation here = Game1.currentLocation;
		string locName = here.Name ?? "";
		bool inTown = string.Equals(locName, "Town", StringComparison.OrdinalIgnoreCase);
		bool drawDebate = _debateActive && string.Equals(locName, _debateVenue, StringComparison.OrdinalIgnoreCase);
		bool drawLamps = _streetlampsActive && inTown;
		bool drawProtests = _protestActive && inTown;

		if (!drawDebate && !drawLamps && !drawProtests && ActiveParticleCount == 0)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);

		if (drawDebate)
		{
			DrawDebateStage(b, atlas);
		}
		if (drawLamps)
		{
			EnsureStreetlampsResolved(here);
			DrawStreetlampsAndPlanters(b, atlas);
		}
		if (drawProtests)
		{
			DrawProtestPlacards(b, atlas);
		}

		DrawParticles(b, atlas);
	}

	private bool CanShowVisuals()
	{
		ModConfig cfg = _config();
		return cfg.ModOn
			&& cfg.ElectionOn
			&& cfg.ElectionWorldPropsOn
			&& Context.IsWorldReady
			&& Game1.timeOfDay < 2540
			&& !Game1.isFestival()
			&& !Game1.eventUp;
	}

	private void DrawDebateStage(SpriteBatch b, Texture2D atlas)
	{
		Vector2 center = DebateStageCenterWorld();
		Vector2 centerScreen = Game1.GlobalToLocal(Game1.viewport, center);
		if (centerScreen.X < -320f || centerScreen.Y < -280f
			|| centerScreen.X > Game1.viewport.Width + 320f || centerScreen.Y > Game1.viewport.Height + 280f)
		{
			return;
		}

		// 1. 红金节庆地毯（贴地层深 0.0014f）
		Vector2 rugWorld = center + new Vector2(0f, 44f);
		Vector2 rugScreen = Game1.GlobalToLocal(Game1.viewport, rugWorld);
		b.Draw(atlas, new Vector2(MathF.Round(rugScreen.X - 72f), MathF.Round(rugScreen.Y - 24f)), SrcRug, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, 0.0014f);

		// 2. 两侧节庆木柱与红金三角彩旗（站在演讲台后侧，深度略低于讲台）
		Vector2 leftPostWorld = center + new Vector2(-118f, -18f);
		Vector2 rightPostWorld = center + new Vector2(118f, -18f);
		float postDepth = Math.Clamp((leftPostWorld.Y + 10f) / 10000f, 0.002f, 0.985f);
		Vector2 leftPostScreen = Game1.GlobalToLocal(Game1.viewport, leftPostWorld);
		Vector2 rightPostScreen = Game1.GlobalToLocal(Game1.viewport, rightPostWorld);
		b.Draw(atlas, new Vector2(MathF.Round(leftPostScreen.X - 15f), MathF.Round(leftPostScreen.Y - 90f)), SrcBannerPost, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, postDepth);
		b.Draw(atlas, new Vector2(MathF.Round(rightPostScreen.X - 15f), MathF.Round(rightPostScreen.Y - 90f)), SrcBannerPost, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, postDepth);

		float sway = MathF.Sin(_elapsed * 2.1f) * 1.5f;
		Vector2 buntingLeftScreen = new(MathF.Round(centerScreen.X - 120f), MathF.Round(centerScreen.Y - 92f + sway));
		Vector2 buntingRightScreen = new(MathF.Round(centerScreen.X + 0f), MathF.Round(centerScreen.Y - 92f - sway * 0.5f));
		b.Draw(atlas, buntingLeftScreen, SrcBunting, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, postDepth + 0.0002f);
		b.Draw(atlas, buntingRightScreen, SrcBunting, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.FlipHorizontally, postDepth + 0.0002f);

		// 3. 橡木镇长辩论讲台（带金色小镇徽章）
		Vector2 podiumWorld = center + new Vector2(0f, 2f);
		float podiumBottomY = podiumWorld.Y + 28f;
		float podiumDepth = Math.Clamp(podiumBottomY / 10000f, 0.002f, 0.985f);
		Vector2 podiumScreen = Game1.GlobalToLocal(Game1.viewport, podiumWorld);
		b.Draw(atlas, new Vector2(MathF.Round(podiumScreen.X - 48f), MathF.Round(podiumScreen.Y - 68f)), SrcPodium, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, podiumDepth);

		// 4. 左右黄铜提灯（严格对称置于 ±204f，避免观众气泡与表情遮挡双灯）
		DrawStageLantern(b, atlas, center + new Vector2(-204f, 12f), 0f);
		DrawStageLantern(b, atlas, center + new Vector2(204f, 12f), 1.8f);
	}

	private void DrawStageLantern(SpriteBatch b, Texture2D atlas, Vector2 worldPos, float phaseOffset)
	{
		float depth = Math.Clamp((worldPos.Y + 14f) / 10000f, 0.002f, 0.985f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		float pulse = 0.24f + 0.07f * MathF.Sin(_elapsed * 4.2f + phaseOffset);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 30f), MathF.Round(screen.Y - 64f)), SrcHalo, AmberPale * pulse, 0f, Vector2.Zero, 2.6f, SpriteEffects.None, depth - 0.0002f);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 18f), MathF.Round(screen.Y - 48f)), SrcLantern, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, depth);
	}

	private void DrawStreetlampsAndPlanters(SpriteBatch b, Texture2D atlas)
	{
		for (int i = 0; i < _resolvedLampCount; i++)
		{
			Point tile = _resolvedLampTiles[i];
			Vector2 worldPos = new(tile.X * 64f + 32f, tile.Y * 64f + 46f);
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
			if (screen.X < -120f || screen.Y < -160f || screen.X > Game1.viewport.Width + 120f || screen.Y > Game1.viewport.Height + 120f)
			{
				continue;
			}

			float lampDepth = Math.Clamp((worldPos.Y + 10f) / 10000f, 0.002f, 0.985f);
			float planterDepth = Math.Clamp((worldPos.Y + 18f) / 10000f, 0.002f, 0.985f);

			// 暖黄夜间光晕（傍晚 17:00 后随天色增强）
			float glowStrength = Game1.timeOfDay >= 1700 ? 0.34f : 0.16f;
			float pulse = glowStrength + 0.05f * MathF.Sin(_elapsed * 3.6f + i * 1.4f);
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 30f), MathF.Round(screen.Y - 120f)), SrcHalo, AmberPale * pulse, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, lampDepth - 0.0002f);

			// 锻铁木柱路灯 + 底座花坛
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 22f), MathF.Round(screen.Y - 110f)), SrcStreetlamp, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, lampDepth);
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 32f), MathF.Round(screen.Y - 24f)), SrcPlanterBox, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, planterDepth);
		}
	}

	private void DrawProtestPlacards(SpriteBatch b, Texture2D atlas)
	{
		int count = _protesterCount > 0 ? _protesterCount : FallbackProtestPositions.Length;
		for (int i = 0; i < count; i++)
		{
			Vector2 basePos = _protesterCount > 0 ? _protesterWorldPositions[i] : FallbackProtestPositions[i];
			float bob = MathF.Abs(MathF.Sin(_elapsed * 4.5f + i * 1.7f)) * 4f;
			Vector2 placardWorld = basePos + new Vector2(i % 2 == 0 ? -24f : 24f, -38f - bob);
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, placardWorld);
			if (screen.X < -100f || screen.Y < -140f || screen.X > Game1.viewport.Width + 100f || screen.Y > Game1.viewport.Height + 100f)
			{
				continue;
			}
			float depth = Math.Clamp((basePos.Y + 26f) / 10000f, 0.002f, 0.985f);
			float tilt = MathF.Sin(_elapsed * 5.2f + i * 2.1f) * 0.08f;
			b.Draw(atlas, new Vector2(MathF.Round(screen.X - 22f), MathF.Round(screen.Y - 46f)), SrcPlacard, Color.White, tilt, Vector2.Zero, 2.1f, SpriteEffects.None, depth);
		}
	}

	private void EmitProtestAmbientParticles()
	{
		int count = _protesterCount > 0 ? _protesterCount : FallbackProtestPositions.Length;
		for (int i = 0; i < count; i++)
		{
			Vector2 pos = _protesterCount > 0 ? _protesterWorldPositions[i] : FallbackProtestPositions[i];
			SpawnBurst(pos + new Vector2(0f, -64f), i % 2 == 0 ? ParticleKind.Anger : ParticleKind.Discontent, 1, 20f, 0.9f);
		}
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
				ParticleKind.Heart => SrcHeartMark,
				ParticleKind.Anger => SrcAngerMark,
				ParticleKind.Discontent => SrcDiscontentPuff,
				_ => SrcSparkle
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
			if (p.Kind is ParticleKind.Sparkle or ParticleKind.Heart)
			{
				p.Vel.Y -= 16f * dt;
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
				Scale = kind == ParticleKind.Discontent ? 2.1f : 2.0f,
				Rotation = 0f,
				Spin = (float)(_rng.NextDouble() * 2.4 - 1.2)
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

	private Vector2 DebateStageCenterWorld() => new(_debateAnchorTile.X * 64f + 32f, _debateAnchorTile.Y * 64f + 32f);

	private void EnsureStreetlampsResolved(GameLocation town)
	{
		if (_resolvedLampLocation == town && _resolvedLampCount > 0)
		{
			return;
		}
		_resolvedLampLocation = town;
		_resolvedLampCount = 0;
		for (int i = 0; i < PreferredLampTiles.Length && i < MaxStreetlamps; i++)
		{
			Point resolved = FindSafeLampTile(town, PreferredLampTiles[i]);
			_resolvedLampTiles[_resolvedLampCount++] = resolved;
		}
	}

	private Point FindSafeLampTile(GameLocation town, Point preferred)
	{
		for (int r = 0; r <= 3; r++)
		{
			for (int dy = -r; dy <= r; dy++)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
					{
						continue;
					}
					Point cand = new(preferred.X + dx, preferred.Y + dy);
					if (IsLampTileSafe(town, cand))
					{
						return cand;
					}
				}
			}
		}
		return preferred;
	}

	private bool IsLampTileSafe(GameLocation town, Point p)
	{
		if (IsReservedTownSpot(p))
		{
			return false;
		}
		for (int i = 0; i < _resolvedLampCount; i++)
		{
			if (_resolvedLampTiles[i] == p)
			{
				return false;
			}
		}
		Vector2 v = new(p.X, p.Y);
		if (!town.isTileOnMap(v) || !town.hasTileAt(p.X, p.Y, "Back") || !town.isTilePassable(v))
		{
			return false;
		}
		if (town.isWaterTile(p.X, p.Y)
			|| town.hasTileAt(p.X, p.Y, "Buildings")
			|| town.hasTileAt(p.X, p.Y, "Front")
			|| town.hasTileAt(p.X, p.Y, "AlwaysFront"))
		{
			return false;
		}
		if (town.doesTileHaveProperty(p.X, p.Y, "Action", "Buildings") != null
			|| town.doesTileHaveProperty(p.X, p.Y, "Action", "Back") != null)
		{
			return false;
		}
		if (town.doors.ContainsKey(p) || town.doors.ContainsKey(new Point(p.X, p.Y - 1)))
		{
			return false;
		}
		return !town.objects.ContainsKey(v)
			&& !town.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects);
	}

	public static bool IsReservedTownSpot(Point p)
	{
		// 严格避让餐吧垃圾桶 (47,70) 周边、原版路灯 (41,68) 周边、餐吧区 (X >= 40 && Y >= 62)、辩论舞台核心 (33..37, 61..65) 与内圈婚礼徽章 (25..31, 62..68)
		if (Math.Abs(p.X - 47) <= 1 && Math.Abs(p.Y - 70) <= 1)
		{
			return true;
		}
		if (Math.Abs(p.X - 41) <= 1 && Math.Abs(p.Y - 68) <= 1)
		{
			return true;
		}
		if (p.X >= 40 && p.Y >= 62)
		{
			return true;
		}
		if (p.X >= 33 && p.X <= 37 && p.Y >= 61 && p.Y <= 65)
		{
			return true;
		}
		if (p.X >= 25 && p.X <= 31 && p.Y >= 62 && p.Y <= 68)
		{
			return true;
		}
		if (p.X >= 53 && p.X <= 57 && p.Y >= 64 && p.Y <= 68)
		{
			return true;
		}
		if ((p.X == 37 && p.Y >= 66 && p.Y <= 73) || ((p.X == 43 || p.X == 48 || p.X == 50) && p.Y >= 62 && p.Y <= 73))
		{
			return true;
		}
		if ((p.X == 37 && p.Y == 66) || (p.X == 48 && p.Y == 63) || (p.X == 50 && p.Y == 70) || (p.X == 43 && p.Y == 72))
		{
			return true;
		}
		if ((p.X == 43 && p.Y == 58) || (p.X == 45 && p.Y == 71) || (p.X == 52 && p.Y == 68) || ((p.X == 68 || p.X == 69) && p.Y == 58))
		{
			return true;
		}
		return p.X >= 47 && p.X <= 51 && p.Y >= 65 && p.Y <= 69;
	}

	private void SyncLights()
	{
		if (!CanShowVisuals() || Game1.currentLocation == null || Game1.currentLightSources == null)
		{
			ClearLights();
			return;
		}

		GameLocation loc = Game1.currentLocation;
		if (_lightLocation != null && _lightLocation != loc)
		{
			ClearLights();
		}

		bool showDebateLamps = _debateActive && string.Equals(loc.Name, _debateVenue, StringComparison.OrdinalIgnoreCase);
		bool showStreetlamps = _streetlampsActive && string.Equals(loc.Name, "Town", StringComparison.OrdinalIgnoreCase);

		if (showDebateLamps)
		{
			Vector2 center = DebateStageCenterWorld();
			float flickerA = 2.30f + 0.14f * MathF.Sin(_elapsed * 6.0f);
			float flickerB = 2.30f + 0.14f * MathF.Cos(_elapsed * 6.4f);
			UpsertLight(DebateLampLeftId, center + new Vector2(-204f, -12f), flickerA, loc.NameOrUniqueName);
			UpsertLight(DebateLampRightId, center + new Vector2(204f, -12f), flickerB, loc.NameOrUniqueName);
		}
		else
		{
			Game1.currentLightSources.Remove(DebateLampLeftId);
			Game1.currentLightSources.Remove(DebateLampRightId);
		}

		if (showStreetlamps)
		{
			EnsureStreetlampsResolved(loc);
			float baseRadius = Game1.timeOfDay >= 1700 ? 2.45f : 1.35f;
			for (int i = 0; i < StreetlampLightIds.Length; i++)
			{
				if (i < _resolvedLampCount)
				{
					Point t = _resolvedLampTiles[i];
					Vector2 pos = new(t.X * 64f + 32f, t.Y * 64f - 44f);
					float flicker = baseRadius + 0.10f * MathF.Sin(_elapsed * 4.8f + i * 1.3f);
					UpsertLight(StreetlampLightIds[i], pos, flicker, loc.NameOrUniqueName);
				}
				else
				{
					Game1.currentLightSources.Remove(StreetlampLightIds[i]);
				}
			}
		}
		else
		{
			for (int i = 0; i < StreetlampLightIds.Length; i++)
			{
				Game1.currentLightSources.Remove(StreetlampLightIds[i]);
			}
		}

		_lightLocation = (showDebateLamps || showStreetlamps) ? loc : null;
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
				Game1.currentLightSources.Remove(DebateLampLeftId);
				Game1.currentLightSources.Remove(DebateLampRightId);
				for (int i = 0; i < StreetlampLightIds.Length; i++)
				{
					Game1.currentLightSources.Remove(StreetlampLightIds[i]);
				}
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

		PaintPodium(_atlasPixels, SrcPodium);
		PaintBunting(_atlasPixels, SrcBunting);
		PaintRug(_atlasPixels, SrcRug);
		PaintLantern(_atlasPixels, SrcLantern);
		PaintHalo(_atlasPixels, SrcHalo);
		PaintStreetlamp(_atlasPixels, SrcStreetlamp);
		PaintPlanterBox(_atlasPixels, SrcPlanterBox);
		PaintPlacard(_atlasPixels, SrcPlacard);
		PaintAngerMark(_atlasPixels, SrcAngerMark);
		PaintDiscontentPuff(_atlasPixels, SrcDiscontentPuff);
		PaintSparkle(_atlasPixels, SrcSparkle);
		PaintHeartMark(_atlasPixels, SrcHeartMark);
		PaintBannerPost(_atlasPixels, SrcBannerPost);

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

	private static void PaintPodium(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 28, r.Width - 4, 3, ShadowTint * 0.55f);
		Fill(px, r.X + 2, r.Y + 6, r.Width - 4, 22, Bark);
		Fill(px, r.X + 4, r.Y + 8, r.Width - 8, 18, Wood);
		Fill(px, r.X + 6, r.Y + 11, r.Width - 12, 13, Timber);
		Fill(px, r.X + 1, r.Y + 3, r.Width - 2, 5, Bark);
		Fill(px, r.X + 2, r.Y + 4, r.Width - 4, 3, Sapling);
		// 暖金小镇徽章盾牌（羊皮纸底 + 黄金十字稻穗纹）
		Fill(px, r.X + 10, r.Y + 12, 12, 10, Bark);
		Fill(px, r.X + 11, r.Y + 13, 10, 8, Amber);
		Fill(px, r.X + 12, r.Y + 14, 8, 6, Honey);
		Fill(px, r.X + 15, r.Y + 14, 2, 6, Quill);
		Fill(px, r.X + 13, r.Y + 16, 6, 2, Amber);
		Put(px, r.X + 5, r.Y + 9, Honey);
		Put(px, r.X + r.Width - 6, r.Y + 9, Honey);
	}

	private static void PaintBunting(Color[] px, Rectangle r)
	{
		// 弧形绳索 + 5 面红金交替节庆三角彩旗
		for (int x = 0; x < r.Width; x++)
		{
			float u = (x - (r.Width - 1) * 0.5f) / (r.Width * 0.5f);
			int sag = (int)MathF.Round((1f - u * u) * 3f);
			Put(px, r.X + x, r.Y + 1 + sag, Bark);
			Put(px, r.X + x, r.Y + 2 + sag, Seam);
		}
		for (int flag = 0; flag < 5; flag++)
		{
			int fx = 3 + flag * 9;
			Color fill = flag % 2 == 0 ? Berry : Amber;
			Color hi = flag % 2 == 0 ? Rose : Honey;
			for (int row = 0; row < 7; row++)
			{
				int inset = row / 2;
				int w = 7 - inset * 2;
				if (w <= 0)
				{
					continue;
				}
				int baseSag = (flag == 2 ? 4 : (flag == 1 || flag == 3 ? 3 : 2));
				Fill(px, r.X + fx + inset, r.Y + baseSag + row, w, 1, row == 0 ? hi : fill);
				Put(px, r.X + fx + inset, r.Y + baseSag + row, Bark);
				Put(px, r.X + fx + inset + w - 1, r.Y + baseSag + row, Bark);
			}
		}
	}

	private static void PaintRug(Color[] px, Rectangle r)
	{
		Fill(px, r.X, r.Y, r.Width, r.Height, Bark);
		Fill(px, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, Honey);
		Fill(px, r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6, Berry);
		Fill(px, r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10, VelvetDeep);
		Fill(px, r.X + 18, r.Y + 10, 12, 4, Amber * 0.75f);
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

	private static void PaintStreetlamp(Color[] px, Rectangle r)
	{
		// 锻铁顶帽 + 暖黄灯笼头 + 锻铁橡木混合灯柱
		Fill(px, r.X + 7, r.Y + 1, 4, 2, IronDark);
		Fill(px, r.X + 4, r.Y + 3, 10, 2, IronMid);
		Fill(px, r.X + 5, r.Y + 5, 8, 9, IronDark);
		Fill(px, r.X + 6, r.Y + 6, 6, 7, AmberPale);
		Fill(px, r.X + 7, r.Y + 7, 4, 5, Honey);
		Fill(px, r.X + 8, r.Y + 9, 2, 2, Ember);
		Fill(px, r.X + 5, r.Y + 14, 8, 2, IronLight);
		// 橡木嵌锻铁灯柱
		Fill(px, r.X + 7, r.Y + 16, 4, 22, Bark);
		Fill(px, r.X + 8, r.Y + 16, 2, 22, Wood);
		Fill(px, r.X + 6, r.Y + 21, 6, 2, IronMid);
		Fill(px, r.X + 6, r.Y + 31, 6, 2, IronMid);
		// 底座
		Fill(px, r.X + 5, r.Y + 38, 8, 4, IronDark);
		Fill(px, r.X + 6, r.Y + 39, 6, 2, IronLight);
	}

	private static void PaintPlanterBox(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 15, r.Width - 4, 2, ShadowTint * 0.5f);
		// 橡木花槽
		Fill(px, r.X + 2, r.Y + 7, r.Width - 4, 9, Bark);
		Fill(px, r.X + 3, r.Y + 8, r.Width - 6, 7, Wood);
		Fill(px, r.X + 4, r.Y + 9, r.Width - 8, 5, Timber);
		Fill(px, r.X + 1, r.Y + 6, r.Width - 2, 2, Sapling);
		// 绿叶灌木与玫瑰/琥珀小花
		Fill(px, r.X + 4, r.Y + 2, 18, 5, LeafDeep);
		Fill(px, r.X + 5, r.Y + 1, 16, 5, Leaf);
		Fill(px, r.X + 6, r.Y + 2, 2, 2, Rose);
		Fill(px, r.X + 11, r.Y + 1, 3, 2, Honey);
		Fill(px, r.X + 17, r.Y + 2, 2, 2, Ember);
		Fill(px, r.X + 14, r.Y + 4, 2, 2, AmberPale);
	}

	private static void PaintPlacard(Color[] px, Rectangle r)
	{
		// 木柄
		Fill(px, r.X + 10, r.Y + 14, 2, 11, Bark);
		Fill(px, r.X + 10, r.Y + 14, 1, 11, Sapling);
		// 羊皮纸/木板牌面
		Fill(px, r.X + 2, r.Y + 2, 18, 13, Bark);
		Fill(px, r.X + 3, r.Y + 3, 16, 11, Parchment);
		Fill(px, r.X + 4, r.Y + 4, 14, 9, Slip);
		// 手绘红色横幅线与感叹标记（纯几何图形，无文字乱码）
		Fill(px, r.X + 5, r.Y + 5, 12, 2, Berry);
		Fill(px, r.X + 6, r.Y + 8, 6, 2, Quill);
		Fill(px, r.X + 14, r.Y + 7, 2, 3, Ember);
		Fill(px, r.X + 14, r.Y + 11, 2, 1, Ember);
	}

	private static void PaintAngerMark(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 2, 3, 2, Berry);
		Fill(px, r.X + 4, r.Y + 4, 1, 2, Ember);
		Fill(px, r.X + 7, r.Y + 2, 3, 2, Berry);
		Fill(px, r.X + 7, r.Y + 4, 1, 2, Ember);
		Fill(px, r.X + 2, r.Y + 8, 3, 2, Berry);
		Fill(px, r.X + 4, r.Y + 6, 1, 2, Ember);
		Fill(px, r.X + 7, r.Y + 8, 3, 2, Berry);
		Fill(px, r.X + 7, r.Y + 6, 1, 2, Ember);
	}

	private static void PaintDiscontentPuff(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 4, 6, 4, Seam * 0.75f);
		Fill(px, r.X + 4, r.Y + 3, 4, 6, Parchment * 0.70f);
		Fill(px, r.X + 5, r.Y + 5, 2, 2, Quill * 0.65f);
	}

	private static void PaintSparkle(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 1, 2, 8, Honey);
		Fill(px, r.X + 1, r.Y + 4, 8, 2, Honey);
		Fill(px, r.X + 4, r.Y + 4, 2, 2, Slip);
	}

	private static void PaintHeartMark(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 2, 3, 2, Rose);
		Fill(px, r.X + 7, r.Y + 2, 3, 2, Rose);
		Fill(px, r.X + 1, r.Y + 4, 10, 2, Berry);
		Fill(px, r.X + 2, r.Y + 6, 8, 2, Rose);
		Fill(px, r.X + 4, r.Y + 8, 4, 1, VelvetDeep);
	}

	private static void PaintBannerPost(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 2, 4, 3, Amber);
		Fill(px, r.X + 5, r.Y + 1, 2, 2, Honey);
		Fill(px, r.X + 4, r.Y + 5, 4, 28, Bark);
		Fill(px, r.X + 5, r.Y + 5, 2, 28, Timber);
		Fill(px, r.X + 3, r.Y + 32, 6, 3, Bark);
	}
}
