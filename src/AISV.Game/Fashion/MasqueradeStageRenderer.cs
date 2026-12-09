using System;
using AISV.Core.Config;
using AISV.Core.Fashion;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Fashion;

/// <summary>
/// 星落餐吧换装舞会 T 台舞台渲染器（Warm Hearth Cottage 暖光木屋风）：
/// 1) 静态缓存 160x112 程序化纯像素图集（深红金边 T 台绒毯、柔光聚光底圈、黄铜舞台柱灯、胡桃木金柱、脚灯、星光碎屑、闪光灯爆点、彩带亮片）；
/// 2) 仅在 <c>Saloon</c> 且舞台激活时渲染，复用 (24, 19) 5x5 安全锚点；
/// 3) T 台绒毯与聚光底毯层深严格 &lt;= 0.0018f（绝不盖脚），48 槽固定值类型粒子池层深严格 Clamp(worldY / 10000f, 0.002f, 0.92f)（绝不遮挡吧台房梁）；
/// 4) 3 盏暖色舞台灯 <see cref="LightSource"/>（AISV_Masq_Lamp_L / R / C）在结束/换图/01:40/日终/回标题 100% 清理。
/// </summary>
public sealed class MasqueradeStageRenderer
{
	public const int MaxParticles = 48;

	private const int AtlasW = 160;
	private const int AtlasH = 112;

	private const string LampLeftId = "AISV_Masq_Lamp_L";
	private const string LampRightId = "AISV_Masq_Lamp_R";
	private const string LampCenterId = "AISV_Masq_Lamp_C";

	// Warm Hearth Cottage 暖光木屋节日色板
	private static readonly Color Bark = new(82, 42, 20);
	private static readonly Color Timber = new(142, 84, 40);
	private static readonly Color Wood = new(122, 68, 30);
	private static readonly Color Sapling = new(196, 134, 72);
	private static readonly Color Slip = new(255, 244, 214);
	private static readonly Color Parchment = new(250, 226, 176);
	private static readonly Color Honey = new(255, 226, 150);
	private static readonly Color Amber = new(214, 146, 26);
	private static readonly Color AmberPale = new(255, 230, 152);
	private static readonly Color Ember = new(224, 96, 58);
	private static readonly Color Berry = new(184, 52, 62);
	private static readonly Color VelvetDeep = new(104, 28, 42);
	private static readonly Color PlumEdge = new(74, 22, 36);
	private static readonly Color RoseSoft = new(236, 144, 168);
	private static readonly Color SageRibbon = new(118, 176, 108);
	private static readonly Color SkyRibbon = new(126, 184, 224);
	private static readonly Color ShadowTint = new(46, 24, 16);
	private static readonly Color LampSubtractColor = new(0, 56, 126);

	// 160x112 图集切片
	private static readonly Rectangle SrcRunwayRug = new(0, 0, 38, 60);
	private static readonly Rectangle SrcStageLamp = new(40, 0, 16, 28);
	private static readonly Rectangle SrcStanchion = new(58, 0, 12, 22);
	private static readonly Rectangle SrcFootlight = new(72, 0, 12, 10);
	private static readonly Rectangle SrcCrownEmblem = new(86, 0, 16, 12);
	private static readonly Rectangle SrcHalo = new(104, 0, 28, 28);

	private static readonly Rectangle SrcSpotPool = new(40, 32, 32, 32);
	private static readonly Rectangle SrcStarlight = new(76, 32, 10, 10);
	private static readonly Rectangle SrcFlashBurst = new(88, 32, 14, 14);
	private static readonly Rectangle SrcRibbonGold = new(104, 32, 8, 8);
	private static readonly Rectangle SrcRibbonRose = new(114, 32, 8, 8);
	private static readonly Rectangle SrcRibbonSage = new(124, 32, 8, 8);
	private static readonly Rectangle SrcRibbonSky = new(134, 32, 8, 8);

	private enum ParticleKind : byte
	{
		None = 0,
		Starlight = 1,
		CameraFlash = 2,
		RibbonGold = 3,
		RibbonRose = 4,
		RibbonSage = 5,
		RibbonSky = 6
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
	private readonly Random _rng = new();

	private bool _stageActive;
	private string _venueName = MasqueradeRules.DefaultVenue;
	private Point _anchorTile = new(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY);
	private string _phase = MasqueradePhase.Closed;
	private string _themeId = "";
	private Color _themeAccentColor = AmberPale;

	private float _elapsed;
	private float _ambientEmitAccum;
	private float _spotlightBoostRemaining;
	private float _flashPulseRemaining;
	private GameLocation? _lightLocation;

	public MasqueradeStageRenderer(Func<ModConfig> config)
	{
		_config = config ?? (() => new ModConfig());
	}

	public bool IsStageActive => _stageActive;

	public Point AnchorTile => _anchorTile;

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

	/// <summary>释放静态自建图集资源（回标题或卸载时调用）。</summary>
	public static void DisposeAtlas()
	{
		if (_atlas is { IsDisposed: false })
		{
			try
			{
				_atlas.Dispose();
			}
			catch
			{
			}
		}
		_atlas = null;
		_atlasDevice = null;
	}

	public void Reset() => ClearAll();

	/// <summary>同步舞台激活状态、场地、锚点、阶段与主题色氛围。</summary>
	public void SyncStage(bool active, string venueName, Point anchorTile, string phase, string themeId)
	{
		bool wasActive = _stageActive;
		_stageActive = active;
		_venueName = string.IsNullOrWhiteSpace(venueName) ? MasqueradeRules.DefaultVenue : venueName.Trim();
		_anchorTile = anchorTile == Point.Zero
			? new Point(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY)
			: anchorTile;
		_phase = MasqueradePhase.Normalize(phase);
		_themeId = (themeId ?? "").Trim();
		_themeAccentColor = ResolveThemeAccentColor(_themeId);

		if (!active && wasActive)
		{
			ClearLights();
			ClearParticles();
			_ambientEmitAccum = 0f;
			_spotlightBoostRemaining = 0f;
			_flashPulseRemaining = 0f;
		}
	}

	/// <summary>玩家或村民踏上 T 台时触发暖色聚光与星光碎屑爆发。</summary>
	public void TriggerRunwaySpotlightBurst(Vector2? worldPos = null)
	{
		if (!_stageActive)
		{
			return;
		}
		_spotlightBoostRemaining = 2.6f;
		Vector2 origin = worldPos ?? RunwayFocalWorld();
		SpawnBurst(origin + new Vector2(0f, -20f), ParticleKind.Starlight, 8, 46f, 0.95f);
		SpawnRibbonBurst(origin + new Vector2(0f, -34f), 6, 62f, 1.35f);
	}

	/// <summary>走秀抓拍或合影瞬间触发相机闪光灯爆点。</summary>
	public void TriggerCameraFlash(Vector2? worldPos = null)
	{
		if (!_stageActive)
		{
			return;
		}
		_flashPulseRemaining = 0.55f;
		Vector2 origin = worldPos ?? RunwayFocalWorld();
		SpawnBurst(origin + new Vector2(0f, -36f), ParticleKind.CameraFlash, 4, 34f, 0.48f);
		SpawnBurst(origin + new Vector2(0f, -28f), ParticleKind.Starlight, 6, 52f, 0.85f);
	}

	/// <summary>颁奖时刻触发漫天彩带亮片与星光。</summary>
	public void TriggerAwardCelebration(Vector2? worldPos = null)
	{
		if (!_stageActive)
		{
			return;
		}
		_spotlightBoostRemaining = 4.2f;
		_flashPulseRemaining = 0.65f;
		Vector2 origin = worldPos ?? RunwayFocalWorld();
		SpawnRibbonBurst(origin + new Vector2(0f, -44f), 16, 86f, 1.9f);
		SpawnBurst(origin + new Vector2(0f, -32f), ParticleKind.Starlight, 10, 56f, 1.25f);
		SpawnBurst(origin + new Vector2(0f, -42f), ParticleKind.CameraFlash, 4, 32f, 0.55f);
	}

	/// <summary>仅清理舞台灯光与粒子（换图切出餐吧时调用，保留逻辑状态）。</summary>
	public void ClearSceneVisualsOnly()
	{
		ClearLights();
		ClearParticles();
		_ambientEmitAccum = 0f;
	}

	/// <summary>完全清空舞台状态、3 盏灯光与全部粒子（结束 / 01:40 / 日终 / 回标题）。</summary>
	public void ClearAll()
	{
		_stageActive = false;
		_phase = MasqueradePhase.Closed;
		_themeId = "";
		_themeAccentColor = AmberPale;
		_ambientEmitAccum = 0f;
		_spotlightBoostRemaining = 0f;
		_flashPulseRemaining = 0f;
		ClearParticles();
		ClearLights();
	}

	/// <summary>每帧更新聚光呼吸、48 槽池化粒子与 3 盏暖色舞台灯（稳态零堆分配）。</summary>
	public void Update(float dtSeconds)
	{
		if (dtSeconds <= 0f)
		{
			return;
		}
		float dt = Math.Min(dtSeconds, 0.05f);
		_elapsed += dt;

		if (_spotlightBoostRemaining > 0f)
		{
			_spotlightBoostRemaining = Math.Max(0f, _spotlightBoostRemaining - dt);
		}
		if (_flashPulseRemaining > 0f)
		{
			_flashPulseRemaining = Math.Max(0f, _flashPulseRemaining - dt);
		}

		bool inSaloon = IsVisibleInSaloon();
		if (inSaloon)
		{
			_ambientEmitAccum += dt;
			float interval = _phase is MasqueradePhase.Runway or MasqueradePhase.Awarded ? 0.32f : 0.65f;
			if (_ambientEmitAccum >= interval)
			{
				_ambientEmitAccum = 0f;
				SpawnAmbientStarlight();
			}
		}

		UpdateParticles(dt);
		SyncStageLights(inSaloon);
	}

	/// <summary>在 RenderedWorld 绘制星落餐吧换装舞会 T 台、绒毯、灯柱与池化粒子（稳态零堆分配）。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !IsVisibleInSaloon() || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		Vector2 center = StageCenterWorld();
		Vector2 centerScreen = Game1.GlobalToLocal(Game1.viewport, center);
		if (centerScreen.X < -320f || centerScreen.Y < -280f
			|| centerScreen.X > Game1.viewport.Width + 320f || centerScreen.Y > Game1.viewport.Height + 280f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Color themeAccent = _themeAccentColor;

		// 1. T 台深红金边绒毯（层深严格 <= 0.0018f，绝不盖住脚底或地毯上的人物）
		Vector2 rugWorld = center + new Vector2(0f, 64f);
		Vector2 rugScreen = Game1.GlobalToLocal(Game1.viewport, rugWorld);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(rugScreen.X - 57f), MathF.Round(rugScreen.Y - 90f)),
			SrcRunwayRug,
			Color.White,
			0f,
			Vector2.Zero,
			3f,
			SpriteEffects.None,
			0.0014f);

		// 2. T 台中心聚光柔光底毯（层深 0.0017f <= 0.0018f）
		float spotPulse = 0.24f + 0.08f * MathF.Sin(_elapsed * 3.4f) + (_spotlightBoostRemaining > 0f ? 0.16f : 0f);
		if (_flashPulseRemaining > 0f)
		{
			spotPulse = Math.Min(0.65f, spotPulse + _flashPulseRemaining * 0.45f);
		}
		Vector2 spotWorld = RunwayFocalWorld();
		Vector2 spotScreen = Game1.GlobalToLocal(Game1.viewport, spotWorld);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(spotScreen.X - 48f), MathF.Round(spotScreen.Y - 48f)),
			SrcSpotPool,
			themeAccent * spotPulse,
			0f,
			Vector2.Zero,
			3f,
			SpriteEffects.None,
			0.0017f);

		// 3. 左右两盏黄铜暖光舞台柱灯（严格 Y 排序且 <= 0.92f）
		DrawStageLampProp(b, atlas, center + new Vector2(-132f, -46f), 0f, themeAccent);
		DrawStageLampProp(b, atlas, center + new Vector2(132f, -46f), 1.8f, themeAccent);

		// 4. T 台两侧四根胡桃木金柱（夹在绒毯与观礼席之间，绝不挡路）
		DrawStanchionProp(b, atlas, center + new Vector2(-68f, 10f));
		DrawStanchionProp(b, atlas, center + new Vector2(68f, 10f));
		DrawStanchionProp(b, atlas, center + new Vector2(-68f, 126f));
		DrawStanchionProp(b, atlas, center + new Vector2(68f, 126f));

		// 5. T 台前端双侧暖色脚灯
		DrawFootlightProp(b, atlas, center + new Vector2(-58f, 154f), 0.5f);
		DrawFootlightProp(b, atlas, center + new Vector2(58f, 154f), 2.3f);

		// 6. 颁奖阶段在绒毯顶端浮现温润金冠徽章（贴毯装饰，层深 0.0018f）
		if (_phase == MasqueradePhase.Awarded)
		{
			float crownAlpha = 0.78f + 0.18f * MathF.Sin(_elapsed * 4.5f);
			Vector2 emblemScreen = Game1.GlobalToLocal(Game1.viewport, center + new Vector2(0f, -12f));
			b.Draw(
				atlas,
				new Vector2(MathF.Round(emblemScreen.X - 20f), MathF.Round(emblemScreen.Y - 15f)),
				SrcCrownEmblem,
				Color.White * crownAlpha,
				0f,
				Vector2.Zero,
				2.5f,
				SpriteEffects.None,
				0.0018f);
		}

		// 7. 固定 48 槽池化粒子（层深严格 Clamp(worldY / 10000f, 0.002f, 0.92f)）
		DrawParticles(b, atlas);
	}

	private bool IsVisibleInSaloon()
	{
		if (!_stageActive || !Context.IsWorldReady || !_config().ModOn || !_config().EnableFashionEcosystem || !_config().EnableMasqueradeBall)
		{
			return false;
		}
		if (Game1.isFestival() || Game1.eventUp || Game1.currentLocation == null)
		{
			return false;
		}
		return string.Equals(Game1.currentLocation.Name, "Saloon", StringComparison.OrdinalIgnoreCase)
			&& string.Equals(_venueName, "Saloon", StringComparison.OrdinalIgnoreCase);
	}

	private Vector2 StageCenterWorld() => new(_anchorTile.X * 64f + 32f, _anchorTile.Y * 64f + 32f);

	private Vector2 RunwayFocalWorld() => StageCenterWorld() + new Vector2(0f, 64f);

	private static Color ResolveThemeAccentColor(string themeId) => themeId.ToLowerInvariant() switch
	{
		"sea_breeze" => new Color(216, 242, 255),
		"autumn_harvest" => new Color(255, 212, 134),
		"forest_fairy" => new Color(214, 248, 198),
		"mine_chic" => new Color(255, 220, 168),
		_ => AmberPale
	};

	private void DrawStageLampProp(SpriteBatch b, Texture2D atlas, Vector2 worldPos, float phaseOffset, Color accent)
	{
		float depth = Math.Clamp((worldPos.Y + 14f) / 10000f, 0.002f, 0.92f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		float haloAlpha = 0.20f + 0.06f * MathF.Sin(_elapsed * 4.2f + phaseOffset);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X - 36f), MathF.Round(screen.Y - 78f)),
			SrcHalo,
			accent * haloAlpha,
			0f,
			Vector2.Zero,
			2.6f,
			SpriteEffects.None,
			Math.Max(0.002f, depth - 0.0002f));
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X - 20f), MathF.Round(screen.Y - 62f)),
			SrcStageLamp,
			Color.White,
			0f,
			Vector2.Zero,
			2.5f,
			SpriteEffects.None,
			depth);
	}

	private static void DrawStanchionProp(SpriteBatch b, Texture2D atlas, Vector2 worldPos)
	{
		float depth = Math.Clamp((worldPos.Y + 12f) / 10000f, 0.002f, 0.92f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X - 15f), MathF.Round(screen.Y - 46f)),
			SrcStanchion,
			Color.White,
			0f,
			Vector2.Zero,
			2.5f,
			SpriteEffects.None,
			depth);
	}

	private void DrawFootlightProp(SpriteBatch b, Texture2D atlas, Vector2 worldPos, float phaseOffset)
	{
		float depth = Math.Clamp((worldPos.Y + 8f) / 10000f, 0.002f, 0.92f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		float glow = 0.16f + 0.05f * MathF.Sin(_elapsed * 5.1f + phaseOffset);
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X - 22f), MathF.Round(screen.Y - 26f)),
			SrcHalo,
			Honey * glow,
			0f,
			Vector2.Zero,
			1.6f,
			SpriteEffects.None,
			Math.Max(0.002f, depth - 0.0002f));
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X - 15f), MathF.Round(screen.Y - 18f)),
			SrcFootlight,
			Color.White,
			0f,
			Vector2.Zero,
			2.5f,
			SpriteEffects.None,
			depth);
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
				ParticleKind.CameraFlash => SrcFlashBurst,
				ParticleKind.RibbonGold => SrcRibbonGold,
				ParticleKind.RibbonRose => SrcRibbonRose,
				ParticleKind.RibbonSage => SrcRibbonSage,
				ParticleKind.RibbonSky => SrcRibbonSky,
				_ => SrcStarlight
			};
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, p.Pos);
			float depth = Math.Clamp(p.Pos.Y / 10000f, 0.002f, 0.92f);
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

			if (p.Kind is ParticleKind.RibbonGold or ParticleKind.RibbonRose or ParticleKind.RibbonSage or ParticleKind.RibbonSky)
			{
				p.Vel.Y += 46f * dt;
				p.Pos.X += MathF.Sin(p.Age * 7.5f + i) * 14f * dt;
			}
			else if (p.Kind == ParticleKind.Starlight)
			{
				p.Vel.Y -= 8f * dt;
			}
		}
	}

	private void SpawnAmbientStarlight()
	{
		int slot = FindFreeParticleSlot();
		if (slot < 0)
		{
			return;
		}
		Vector2 center = RunwayFocalWorld();
		float ox = (float)(_rng.NextDouble() * 148.0 - 74.0);
		float oy = (float)(_rng.NextDouble() * 136.0 - 72.0);
		_particles[slot] = new Particle
		{
			Active = true,
			Kind = ParticleKind.Starlight,
			Pos = center + new Vector2(ox, oy),
			Vel = new Vector2((float)(_rng.NextDouble() * 10.0 - 5.0), -14f - (float)(_rng.NextDouble() * 10.0)),
			Age = 0f,
			Life = 0.95f + (float)_rng.NextDouble() * 0.55f,
			Scale = 1.6f + (float)_rng.NextDouble() * 0.65f,
			Rotation = 0f,
			Spin = (float)(_rng.NextDouble() * 2.4 - 1.2)
		};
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
			double angle = _rng.NextDouble() * Math.PI * 2.0;
			float spd = speed * (0.45f + (float)_rng.NextDouble() * 0.70f);
			_particles[slot] = new Particle
			{
				Active = true,
				Kind = kind,
				Pos = origin + new Vector2((float)(_rng.NextDouble() * 20.0 - 10.0), (float)(_rng.NextDouble() * 14.0 - 7.0)),
				Vel = new Vector2(MathF.Cos((float)angle) * spd, MathF.Sin((float)angle) * spd - 16f),
				Age = 0f,
				Life = life * (0.82f + (float)_rng.NextDouble() * 0.36f),
				Scale = kind == ParticleKind.CameraFlash ? 2.4f : 2.0f,
				Rotation = (float)(_rng.NextDouble() * Math.PI),
				Spin = (float)(_rng.NextDouble() * 5.0 - 2.5)
			};
		}
	}

	private void SpawnRibbonBurst(Vector2 origin, int count, float speed, float life)
	{
		for (int c = 0; c < count; c++)
		{
			int slot = FindFreeParticleSlot();
			if (slot < 0)
			{
				return;
			}
			ParticleKind kind = (c % 4) switch
			{
				0 => ParticleKind.RibbonGold,
				1 => ParticleKind.RibbonRose,
				2 => ParticleKind.RibbonSage,
				_ => ParticleKind.RibbonSky
			};
			double angle = -Math.PI * 0.12 - _rng.NextDouble() * Math.PI * 0.76;
			float spd = speed * (0.60f + (float)_rng.NextDouble() * 0.65f);
			_particles[slot] = new Particle
			{
				Active = true,
				Kind = kind,
				Pos = origin + new Vector2((float)(_rng.NextDouble() * 34.0 - 17.0), (float)(_rng.NextDouble() * 12.0 - 6.0)),
				Vel = new Vector2(MathF.Cos((float)angle) * spd, MathF.Sin((float)angle) * spd - 24f),
				Age = 0f,
				Life = life * (0.85f + (float)_rng.NextDouble() * 0.35f),
				Scale = 2.15f,
				Rotation = (float)(_rng.NextDouble() * Math.PI),
				Spin = (float)(_rng.NextDouble() * 6.0 - 3.0)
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

	private void SyncStageLights(bool inSaloon)
	{
		if (!inSaloon || Game1.currentLightSources == null || Game1.currentLocation == null)
		{
			ClearLights();
			return;
		}

		GameLocation loc = Game1.currentLocation;
		if (_lightLocation != null && !ReferenceEquals(_lightLocation, loc))
		{
			ClearLights();
		}

		Vector2 center = StageCenterWorld();
		float flickerL = 2.45f + 0.14f * MathF.Sin(_elapsed * 6.0f);
		float flickerR = 2.45f + 0.14f * MathF.Cos(_elapsed * 6.4f);
		float centerRadius = 2.25f
			+ (_spotlightBoostRemaining > 0f ? 0.55f : 0f)
			+ (_flashPulseRemaining > 0f ? 0.75f * (_flashPulseRemaining / 0.65f) : 0f);

		UpsertLight(LampLeftId, center + new Vector2(-132f, -64f), flickerL, loc.NameOrUniqueName);
		UpsertLight(LampRightId, center + new Vector2(132f, -64f), flickerR, loc.NameOrUniqueName);
		UpsertLight(LampCenterId, RunwayFocalWorld() + new Vector2(0f, -12f), centerRadius, loc.NameOrUniqueName);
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
				Game1.currentLightSources.Remove(LampCenterId);
			}
		}
		catch
		{
		}
		_lightLocation = null;
	}

	// ================= 程序化 160x112 像素图集绘制 =================

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd))
		{
			return _atlas;
		}
		if (_atlas is { IsDisposed: false })
		{
			try
			{
				_atlas.Dispose();
			}
			catch
			{
			}
		}
		_atlasDevice = gd;
		_atlas = new Texture2D(gd, AtlasW, AtlasH);
		_atlasPixels ??= new Color[AtlasW * AtlasH];
		Array.Clear(_atlasPixels, 0, _atlasPixels.Length);

		PaintRunwayRug(_atlasPixels, SrcRunwayRug);
		PaintStageLamp(_atlasPixels, SrcStageLamp);
		PaintStanchion(_atlasPixels, SrcStanchion);
		PaintFootlight(_atlasPixels, SrcFootlight);
		PaintCrownEmblem(_atlasPixels, SrcCrownEmblem);
		PaintRadialHalo(_atlasPixels, SrcHalo);
		PaintSpotPool(_atlasPixels, SrcSpotPool);
		PaintStarlight(_atlasPixels, SrcStarlight);
		PaintFlashBurst(_atlasPixels, SrcFlashBurst);
		PaintRibbon(_atlasPixels, SrcRibbonGold, Amber, Honey);
		PaintRibbon(_atlasPixels, SrcRibbonRose, Berry, RoseSoft);
		PaintRibbon(_atlasPixels, SrcRibbonSage, new Color(76, 128, 66), SageRibbon);
		PaintRibbon(_atlasPixels, SrcRibbonSky, new Color(72, 128, 174), SkyRibbon);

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

	private static void PaintRunwayRug(Color[] px, Rectangle r)
	{
		// 外框深棕影 + 金色绣边 + 绯红天鹅绒 T 台主毯 + 中轴菱星纹
		Fill(px, r.X, r.Y, r.Width, r.Height, PlumEdge);
		Fill(px, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, Amber);
		Fill(px, r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4, Honey);
		Fill(px, r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6, Berry);
		Fill(px, r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10, VelvetDeep);

		// 顶部与底部的金色流苏装饰
		for (int x = 3; x < r.Width - 3; x += 2)
		{
			Put(px, r.X + x, r.Y, Honey);
			Put(px, r.X + x, r.Y + r.Height - 1, Honey);
		}
		// 中轴三枚菱形星纹
		int midX = r.X + r.Width / 2;
		int[] ys = { r.Y + 14, r.Y + 30, r.Y + 46 };
		for (int i = 0; i < ys.Length; i++)
		{
			int cy = ys[i];
			Fill(px, midX - 1, cy - 3, 2, 6, Amber * 0.85f);
			Fill(px, midX - 3, cy - 1, 6, 2, Amber * 0.85f);
			Fill(px, midX - 1, cy - 1, 2, 2, Honey);
		}
	}

	private static void PaintStageLamp(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 24, 10, 3, ShadowTint * 0.55f);
		Fill(px, r.X + 4, r.Y + 21, 8, 4, Bark);
		Fill(px, r.X + 5, r.Y + 22, 6, 2, Amber);
		Fill(px, r.X + 6, r.Y + 11, 4, 11, Bark);
		Fill(px, r.X + 7, r.Y + 11, 2, 10, Timber);
		// 灯头黄铜罩与暖光灯芯
		Fill(px, r.X + 3, r.Y + 2, 10, 9, Bark);
		Fill(px, r.X + 4, r.Y + 1, 8, 2, Amber);
		Fill(px, r.X + 4, r.Y + 3, 8, 7, AmberPale);
		Fill(px, r.X + 5, r.Y + 4, 6, 5, Honey);
		Fill(px, r.X + 6, r.Y + 5, 4, 3, Slip);
		Fill(px, r.X + 7, r.Y + 6, 2, 2, Ember);
	}

	private static void PaintStanchion(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 19, 8, 2, ShadowTint * 0.5f);
		Fill(px, r.X + 2, r.Y + 17, 8, 3, Bark);
		Fill(px, r.X + 3, r.Y + 18, 6, 1, Amber);
		Fill(px, r.X + 4, r.Y + 5, 4, 13, Bark);
		Fill(px, r.X + 5, r.Y + 6, 2, 11, Wood);
		// 顶部黄铜圆球
		Fill(px, r.X + 3, r.Y + 1, 6, 5, Bark);
		Fill(px, r.X + 4, r.Y + 2, 4, 3, Amber);
		Fill(px, r.X + 5, r.Y + 2, 2, 2, Honey);
	}

	private static void PaintFootlight(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 1, r.Y + 4, 10, 5, Bark);
		Fill(px, r.X + 2, r.Y + 5, 8, 3, Timber);
		Fill(px, r.X + 3, r.Y + 2, 6, 3, Amber);
		Fill(px, r.X + 4, r.Y + 2, 4, 2, Slip);
	}

	private static void PaintCrownEmblem(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 8, 12, 3, Bark);
		Fill(px, r.X + 3, r.Y + 9, 10, 1, Amber);
		Fill(px, r.X + 2, r.Y + 4, 3, 5, Amber);
		Fill(px, r.X + 6, r.Y + 2, 4, 7, Honey);
		Fill(px, r.X + 11, r.Y + 4, 3, 5, Amber);
		Put(px, r.X + 3, r.Y + 3, Slip);
		Put(px, r.X + 7, r.Y + 1, Slip);
		Put(px, r.X + 8, r.Y + 1, Slip);
		Put(px, r.X + 12, r.Y + 3, Slip);
		Put(px, r.X + 7, r.Y + 6, Berry);
		Put(px, r.X + 8, r.Y + 6, Berry);
	}

	private static void PaintRadialHalo(Color[] px, Rectangle r)
	{
		float cx = r.Width * 0.5f;
		float cy = r.Height * 0.5f;
		float maxR = r.Width * 0.5f;
		for (int y = 0; y < r.Height; y++)
		{
			for (int x = 0; x < r.Width; x++)
			{
				float dx = x + 0.5f - cx;
				float dy = y + 0.5f - cy;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				float a = Math.Clamp(1f - dist / maxR, 0f, 1f);
				Put(px, r.X + x, r.Y + y, Color.White * (a * a));
			}
		}
	}

	private static void PaintSpotPool(Color[] px, Rectangle r)
	{
		float cx = r.Width * 0.5f;
		float cy = r.Height * 0.5f;
		float rx = r.Width * 0.48f;
		float ry = r.Height * 0.44f;
		for (int y = 0; y < r.Height; y++)
		{
			for (int x = 0; x < r.Width; x++)
			{
				float nx = (x + 0.5f - cx) / rx;
				float ny = (y + 0.5f - cy) / ry;
				float d = MathF.Sqrt(nx * nx + ny * ny);
				if (d >= 1f)
				{
					continue;
				}
				float inner = 1f - d;
				float ring = d > 0.72f && d < 0.90f ? 0.32f : 0f;
				float a = Math.Clamp(inner * inner * 0.85f + ring, 0f, 1f);
				Put(px, r.X + x, r.Y + y, Color.White * a);
			}
		}
	}

	private static void PaintStarlight(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 1, 2, 8, Honey);
		Fill(px, r.X + 1, r.Y + 4, 8, 2, Honey);
		Fill(px, r.X + 4, r.Y + 4, 2, 2, Slip);
	}

	private static void PaintFlashBurst(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 6, r.Y + 1, 2, 12, Slip);
		Fill(px, r.X + 1, r.Y + 6, 12, 2, Slip);
		Fill(px, r.X + 4, r.Y + 4, 6, 6, Honey);
		Fill(px, r.X + 5, r.Y + 5, 4, 4, Color.White);
	}

	private static void PaintRibbon(Color[] px, Rectangle r, Color edge, Color core)
	{
		Fill(px, r.X + 1, r.Y + 2, 6, 4, edge);
		Fill(px, r.X + 2, r.Y + 3, 4, 2, core);
		Put(px, r.X + 2, r.Y + 2, Slip);
	}
}
