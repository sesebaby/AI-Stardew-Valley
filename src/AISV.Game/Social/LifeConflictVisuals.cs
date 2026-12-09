using System;
using System.Collections.Generic;
using AISV.Core.Config;
using AISV.Core.Life;
using AISV.Core.Social.Conflicts;
using AISV.Core.Text;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Social;

/// <summary>
/// 村民恋爱心意、冷战争吵与斗殴世界视觉特效（Display.RenderedStep -> RenderSteps.World_Sorted）：
/// 1) 固定 64 槽位值类型粒子池（稳态零堆分配）；
/// 2) 单张程序化 128×64 像素图集（恋爱粉心与脸颊微红、争吵乌云与闪电、斗殴漫画烟尘团与旋转星标）；
/// 3) 每 4.5s 最多为 2 名 7 格内空闲路人触发轻气泡围观台词（不打断寻路与界面）。
/// </summary>
public sealed class LifeConflictVisuals : IDisposable
{
	public const int MaxParticles = 64;

	public const float BystanderIntervalSeconds = 4.5f;

	public const float BystanderRadiusTiles = 7f;

	public const int MaxBystandersPerWave = 2;

	private const int AtlasW = 128;

	private const int AtlasH = 64;

	private static readonly Rectangle SrcHeart = new(0, 0, 14, 12);

	private static readonly Rectangle SrcBlush = new(16, 0, 14, 8);

	private static readonly Rectangle SrcStormCloud = new(32, 0, 22, 14);

	private static readonly Rectangle SrcLightning = new(56, 0, 12, 16);

	private static readonly Rectangle SrcSmokeBig = new(70, 0, 22, 18);

	private static readonly Rectangle SrcSmokeSmall = new(94, 0, 14, 12);

	private static readonly Rectangle SrcComicStar = new(110, 0, 14, 14);

	private static readonly Rectangle SrcSparkCross = new(0, 18, 10, 10);

	private static readonly Rectangle SrcAngerMark = new(12, 18, 12, 12);

	private static readonly Rectangle SrcWarmGlow = new(26, 18, 16, 16);

	private static readonly string[] BystanderLines =
	{
		"哎呀，又吵起来了…",
		"快找人劝劝架吧！",
		"这火气也太大了……",
		"别再动手啦，有话好好说！"
	};

	private static readonly string[] BystanderKeys =
	{
		"conflict.bystander.1",
		"conflict.bystander.2",
		"conflict.bystander.3",
		"conflict.bystander.4"
	};

	private enum ParticleKind : byte
	{
		Heart = 0,
		StormSpark = 1,
		AngerMark = 2,
		DustPuff = 3,
		ComicStar = 4,
		SparkCross = 5
	}

	private struct Particle
	{
		public bool Active;
		public int Sequence;
		public ParticleKind Kind;
		public float BaseX;
		public float BaseY;
		public Vector2 Pos;
		public float Vx;
		public float Vy;
		public float Amp;
		public float Freq;
		public float Phase;
		public float RotSpeed;
		public float Scale;
		public float Age;
		public float Life;
		public float Depth;
	}

	private static Texture2D? _atlas;

	private static GraphicsDevice? _atlasDevice;

	private static Color[]? _atlasPixels;

	private readonly Particle[] _particles = new Particle[MaxParticles];

	private readonly Random _rng = new();

	private Func<ModConfig>? _config;

	private Func<IReadOnlyList<Couple>>? _couplesProvider;

	private Func<IReadOnlyList<NpcConflictRecord>>? _conflictsProvider;

	private Func<string, bool>? _isBrawlActive;

	private GameLocation? _poolLocation;

	private float _elapsed;

	private float _ambientSpawnAccum;

	private float _bystanderCooldown;

	private int _bystanderLineCursor;

	private int _seq;

	public LifeConflictVisuals(
		Func<ModConfig>? config = null,
		Func<IReadOnlyList<Couple>>? couplesProvider = null,
		Func<IReadOnlyList<NpcConflictRecord>>? conflictsProvider = null,
		Func<string, bool>? isBrawlActive = null)
	{
		_config = config;
		_couplesProvider = couplesProvider;
		_conflictsProvider = conflictsProvider;
		_isBrawlActive = isBrawlActive;
	}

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

	public int BystanderBubbleCount { get; private set; }

	public void SetProviders(
		Func<ModConfig>? config,
		Func<IReadOnlyList<Couple>>? couplesProvider,
		Func<IReadOnlyList<NpcConflictRecord>>? conflictsProvider,
		Func<string, bool>? isBrawlActive = null)
	{
		_config = config;
		_couplesProvider = couplesProvider;
		_conflictsProvider = conflictsProvider;
		_isBrawlActive = isBrawlActive;
	}

	public void Dispose()
	{
		_atlas?.Dispose();
		_atlas = null;
		_atlasDevice = null;
	}

	/// <summary>清空池化粒子与当前地图视觉状态（切图/回标题/节日/事件时调用）。</summary>
	public void Clear(bool resetCounters = false)
	{
		Array.Clear(_particles, 0, MaxParticles);
		_poolLocation = null;
		_ambientSpawnAccum = 0f;
		_bystanderCooldown = 0f;
		if (resetCounters)
		{
			BystanderBubbleCount = 0;
		}
	}

	/// <summary>响应冲突爆发或调解结算的瞬时微粒喷发。</summary>
	public void TriggerBurst(string kind, NPC? npcA, NPC? npcB)
	{
		if (string.Equals(kind, "clear", StringComparison.OrdinalIgnoreCase))
		{
			Clear();
			return;
		}
		if (!Context.IsWorldReady || Game1.currentLocation == null || Game1.eventUp || Game1.isFestival())
		{
			return;
		}
		GameLocation here = Game1.currentLocation;
		if (_poolLocation != here)
		{
			Array.Clear(_particles, 0, MaxParticles);
			_poolLocation = here;
		}

		NPC? anchorNpc = npcA != null && npcA.currentLocation == here ? npcA : npcB != null && npcB.currentLocation == here ? npcB : null;
		if (anchorNpc == null)
		{
			return;
		}

		Vector2 mid = npcA != null && npcB != null && npcA.currentLocation == here && npcB.currentLocation == here
			? (npcA.Position + npcB.Position) * 0.5f + new Vector2(32f, -20f)
			: anchorNpc.Position + new Vector2(32f, -28f);

		float burstDepth = npcA != null && npcB != null && npcA.currentLocation == here && npcB.currentLocation == here
			? Math.Max(NpcFrontDepth(npcA, 24f), NpcFrontDepth(npcB, 24f))
			: NpcFrontDepth(anchorNpc, 24f);

		string normalized = (kind ?? "").Trim().ToLowerInvariant();
		if (normalized == ConflictStages.Brawl)
		{
			for (int i = 0; i < 8; i++)
			{
				SpawnBurstParticle(ParticleKind.DustPuff, mid, spreadX: 34f, spreadY: 18f, speed: 34f, life: 0.75f, scale: 1.9f, depth: burstDepth);
			}
			for (int i = 0; i < 4; i++)
			{
				SpawnBurstParticle(ParticleKind.ComicStar, mid + new Vector2(0f, -18f), spreadX: 34f, spreadY: 18f, speed: 48f, life: 0.9f, scale: 1.55f, depth: Math.Min(0.995f, burstDepth + 0.0004f));
			}
		}
		else if (normalized == ConflictStages.Quarrel)
		{
			for (int i = 0; i < 4; i++)
			{
				SpawnBurstParticle(ParticleKind.AngerMark, mid + new Vector2(0f, -34f), spreadX: 28f, spreadY: 12f, speed: 24f, life: 0.85f, scale: 1.4f, depth: burstDepth);
			}
			for (int i = 0; i < 3; i++)
			{
				SpawnBurstParticle(ParticleKind.StormSpark, mid + new Vector2(0f, -38f), spreadX: 24f, spreadY: 10f, speed: 32f, life: 0.65f, scale: 1.25f, depth: Math.Min(0.995f, burstDepth + 0.0002f));
			}
		}
		else if (normalized == InterventionKinds.Mediate)
		{
			for (int i = 0; i < 8; i++)
			{
				SpawnBurstParticle(ParticleKind.Heart, mid + new Vector2(0f, -28f), spreadX: 32f, spreadY: 14f, speed: 26f, life: 1.25f, scale: 1.35f, depth: burstDepth);
			}
		}
	}

	/// <summary>每帧推进粒子池、持续冲突微粒与路人围观气泡（稳态零堆分配）。</summary>
	public void Update(float dtSeconds)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			Clear();
			return;
		}
		if (Game1.eventUp || Game1.isFestival())
		{
			Clear();
			return;
		}
		if (Game1.paused)
		{
			return;
		}

		ModConfig? cfg = _config?.Invoke();
		if (cfg != null && !cfg.ModOn)
		{
			Clear();
			return;
		}

		GameLocation here = Game1.currentLocation;
		if (_poolLocation != here)
		{
			Array.Clear(_particles, 0, MaxParticles);
			_poolLocation = here;
		}

		float dt = Math.Clamp(dtSeconds, 0f, 0.1f);
		if (dt <= 0f)
		{
			return;
		}
		_elapsed += dt;
		if (_bystanderCooldown > 0f)
		{
			_bystanderCooldown = Math.Max(0f, _bystanderCooldown - dt);
		}

		UpdateParticles(dt);

		_ambientSpawnAccum += dt;
		if (_ambientSpawnAccum >= 0.28f)
		{
			_ambientSpawnAccum -= 0.28f;
			SpawnAmbientForLocation(here, cfg);
		}
	}

	/// <summary>在 RenderSteps.World_Sorted 阶段绘制情侣粉心/腮红、争吵乌云闪电、斗殴漫画烟尘与粒子池。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.currentLocation == null || Game1.eventUp || Game1.isFestival())
		{
			return;
		}
		if (Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		ModConfig? cfg = _config?.Invoke();
		if (cfg != null && !cfg.ModOn)
		{
			return;
		}

		GameLocation here = Game1.currentLocation;
		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);

		DrawDatingVisuals(b, atlas, here, cfg);
		DrawConflictVisuals(b, atlas, here, cfg);
		DrawParticles(b, atlas);
	}

	private void SpawnAmbientForLocation(GameLocation here, ModConfig? cfg)
	{
		bool conflictsEnabled = cfg == null || cfg.NpcConflictsOn;
		IReadOnlyList<NpcConflictRecord>? conflicts = conflictsEnabled ? _conflictsProvider?.Invoke() : null;
		bool hasBystanderWave = false;

		if (conflicts != null)
		{
			for (int i = 0; i < conflicts.Count; i++)
			{
				NpcConflictRecord rec = conflicts[i];
				if (rec == null || !rec.IsActive || string.Equals(rec.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				NPC? a = FindInLocation(here, rec.NpcA);
				NPC? b = FindInLocation(here, rec.NpcB);
				if (a == null || b == null || a.IsInvisible || b.IsInvisible)
				{
					continue;
				}

				Vector2 mid = (a.Position + b.Position) * 0.5f + new Vector2(32f, -20f);
				bool isBrawl = string.Equals(rec.Stage, ConflictStages.Brawl, StringComparison.OrdinalIgnoreCase)
					|| (_isBrawlActive?.Invoke(rec.NpcA) == true)
					|| (_isBrawlActive?.Invoke(rec.NpcB) == true);

				if (isBrawl)
				{
					if (Game1.activeClickableMenu == null)
					{
						a.shakeTimer = Math.Max(a.shakeTimer, 140);
						b.shakeTimer = Math.Max(b.shakeTimer, 140);
					}
					float dustDepth = Math.Max(NpcFrontDepth(a, 24f), NpcFrontDepth(b, 24f));
					float starDepth = Math.Max(NpcFrontDepth(a, 28f), NpcFrontDepth(b, 28f));
					SpawnBurstParticle(ParticleKind.DustPuff, mid, spreadX: 22f, spreadY: 12f, speed: 24f, life: 0.72f, scale: 1.75f, depth: dustDepth);
					SpawnBurstParticle(ParticleKind.ComicStar, mid + new Vector2(0f, -16f), spreadX: 38f, spreadY: 20f, speed: 34f, life: 0.78f, scale: 1.45f, depth: starDepth);
				}
				else
				{
					SpawnBurstParticle(ParticleKind.AngerMark, a.Position + new Vector2(32f, -68f), spreadX: 12f, spreadY: 6f, speed: 14f, life: 0.85f, scale: 1.2f, depth: NpcFrontDepth(a, 22f));
					SpawnBurstParticle(ParticleKind.StormSpark, b.Position + new Vector2(32f, -68f), spreadX: 12f, spreadY: 6f, speed: 18f, life: 0.7f, scale: 1.15f, depth: NpcFrontDepth(b, 22f));
				}

				if (!hasBystanderWave && _bystanderCooldown <= 0f && !Game1.dialogueUp && Game1.activeClickableMenu == null)
				{
					hasBystanderWave = TryEmitBystanderBubbles(here, rec, (a.Tile + b.Tile) * 0.5f);
				}
			}
		}

		bool couplesEnabled = cfg == null || cfg.VillagerCouplesOn;
		IReadOnlyList<Couple>? couples = couplesEnabled ? _couplesProvider?.Invoke() : null;
		if (couples != null)
		{
			for (int i = 0; i < couples.Count; i++)
			{
				Couple c = couples[i];
				if (c == null || !c.Together || c.MarriageColdWar)
				{
					continue;
				}
				if (c.Phase != CouplePhases.Dating && c.Phase != CouplePhases.Engaged)
				{
					continue;
				}
				NPC? a = FindInLocation(here, c.A);
				NPC? b = FindInLocation(here, c.B);
				if (a == null || b == null || a.IsInvisible || b.IsInvisible)
				{
					continue;
				}
				if (Vector2.DistanceSquared(a.Tile, b.Tile) >= 16f)
				{
					continue;
				}
				if (_rng.NextDouble() < 0.55)
				{
					Vector2 heartOrigin = (a.Position + b.Position) * 0.5f + new Vector2(32f, -72f);
					float heartDepth = Math.Max(NpcFrontDepth(a, 20f), NpcFrontDepth(b, 20f));
					SpawnBurstParticle(ParticleKind.Heart, heartOrigin, spreadX: 18f, spreadY: 8f, speed: 14f, life: 1.35f, scale: 1.2f, depth: heartDepth);
				}
			}
		}
	}

	private bool TryEmitBystanderBubbles(GameLocation here, NpcConflictRecord rec, Vector2 midTile)
	{
		int emitted = 0;
		const float radiusSq = BystanderRadiusTiles * BystanderRadiusTiles;
		for (int i = 0; i < here.characters.Count && emitted < MaxBystandersPerWave; i++)
		{
			NPC ch = here.characters[i];
			if (ch == null || !ch.IsVillager || ch.IsInvisible || ch.isSleeping.Value)
			{
				continue;
			}
			if (rec.Involves(ch.Name) || NpcBusy.IsStandIn(ch) || NpcBusy.Is(ch.Name))
			{
				continue;
			}
			if (Vector2.DistanceSquared(midTile, ch.Tile) > radiusSq)
			{
				continue;
			}
			int idx = (_bystanderLineCursor++) % BystanderLines.Length;
			string line = Tr.Get(BystanderKeys[idx], BystanderLines[idx]);
			NpcSpeech.Say(ch, line, 3200);
			emitted++;
			BystanderBubbleCount++;
		}
		if (emitted > 0)
		{
			_bystanderCooldown = BystanderIntervalSeconds;
			return true;
		}
		return false;
	}

	private void DrawDatingVisuals(SpriteBatch b, Texture2D atlas, GameLocation here, ModConfig? cfg)
	{
		if (cfg != null && !cfg.VillagerCouplesOn)
		{
			return;
		}
		IReadOnlyList<Couple>? couples = _couplesProvider?.Invoke();
		if (couples == null || couples.Count == 0)
		{
			return;
		}

		for (int i = 0; i < couples.Count; i++)
		{
			Couple c = couples[i];
			if (c == null || !c.Together || c.MarriageColdWar)
			{
				continue;
			}
			if (c.Phase != CouplePhases.Dating && c.Phase != CouplePhases.Engaged)
			{
				continue;
			}
			NPC? a = FindInLocation(here, c.A);
			NPC? bNpc = FindInLocation(here, c.B);
			if (a == null || bNpc == null || a.IsInvisible || bNpc.IsInvisible)
			{
				continue;
			}
			if (Vector2.DistanceSquared(a.Tile, bNpc.Tile) >= 16f)
			{
				continue;
			}

			DrawCheekBlush(b, atlas, a);
			DrawCheekBlush(b, atlas, bNpc);

			float bob = MathF.Sin(_elapsed * 3.4f + i * 1.1f) * 3f;
			Vector2 heartWorld = (a.Position + bNpc.Position) * 0.5f + new Vector2(32f, -86f + bob);
			float depth = Math.Max(NpcFrontDepth(a, 18f), NpcFrontDepth(bNpc, 18f));
			DrawAtlasCentered(b, atlas, SrcHeart, heartWorld, 2.0f, 0f, Color.White * 0.94f, depth);
		}
	}

	private void DrawConflictVisuals(SpriteBatch b, Texture2D atlas, GameLocation here, ModConfig? cfg)
	{
		if (cfg != null && !cfg.NpcConflictsOn)
		{
			return;
		}
		IReadOnlyList<NpcConflictRecord>? conflicts = _conflictsProvider?.Invoke();
		if (conflicts == null || conflicts.Count == 0)
		{
			return;
		}

		for (int i = 0; i < conflicts.Count; i++)
		{
			NpcConflictRecord rec = conflicts[i];
			if (rec == null || !rec.IsActive || string.Equals(rec.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			NPC? a = FindInLocation(here, rec.NpcA);
			NPC? bNpc = FindInLocation(here, rec.NpcB);
			if (a == null && bNpc == null)
			{
				continue;
			}

			bool isBrawl = string.Equals(rec.Stage, ConflictStages.Brawl, StringComparison.OrdinalIgnoreCase)
				|| (_isBrawlActive?.Invoke(rec.NpcA) == true)
				|| (_isBrawlActive?.Invoke(rec.NpcB) == true);

			if (isBrawl)
			{
				Vector2 mid = a != null && bNpc != null
					? (a.Position + bNpc.Position) * 0.5f + new Vector2(32f, -18f)
					: (a ?? bNpc)!.Position + new Vector2(32f, -18f);
				float depth = Math.Max(
					a != null ? NpcFrontDepth(a, 24f) : 0.001f,
					bNpc != null ? NpcFrontDepth(bNpc, 24f) : 0.001f);
				float starDepth = Math.Min(0.996f, Math.Max(
					a != null ? NpcFrontDepth(a, 28f) : 0.0014f,
					bNpc != null ? NpcFrontDepth(bNpc, 28f) : 0.0014f));

				float shakeX = MathF.Round(MathF.Sin(_elapsed * 42f));
				float shakeY = MathF.Round(MathF.Cos(_elapsed * 36f));
				Vector2 shake = new(Math.Clamp(shakeX, -1f, 1f), Math.Clamp(shakeY, -1f, 1f));

				float puffScale = 2.65f + 0.25f * MathF.Sin(_elapsed * 9.5f);
				DrawAtlasCentered(b, atlas, SrcSmokeBig, mid + shake + new Vector2(-10f, 4f), puffScale, 0f, Color.White * 0.90f, depth);
				DrawAtlasCentered(b, atlas, SrcSmokeBig, mid - shake + new Vector2(12f, -6f), puffScale * 0.86f, 0f, new Color(252, 248, 238) * 0.86f, Math.Min(0.995f, depth + 0.0002f));

				float angle = _elapsed * 5.4f;
				Vector2 starOffsetA = new(MathF.Cos(angle) * 44f, MathF.Sin(angle) * 24f - 6f);
				Vector2 starOffsetB = new(MathF.Cos(angle + MathF.PI) * 42f, MathF.Sin(angle + MathF.PI) * 22f - 8f);
				DrawAtlasCentered(b, atlas, SrcComicStar, mid + starOffsetA + shake, 2.1f, angle * 0.8f, Color.White, starDepth);
				DrawAtlasCentered(b, atlas, SrcComicStar, mid + starOffsetB - shake, 1.85f, -angle * 0.9f, Color.White, starDepth);
			}
			else
			{
				if (a != null && !a.IsInvisible)
				{
					DrawQuarrelOverhead(b, atlas, a, phaseOffset: 0f);
				}
				if (bNpc != null && !bNpc.IsInvisible)
				{
					DrawQuarrelOverhead(b, atlas, bNpc, phaseOffset: 1.7f);
				}
			}
		}
	}

	private void DrawCheekBlush(SpriteBatch b, Texture2D atlas, NPC npc)
	{
		if (npc.IsInvisible)
		{
			return;
		}
		float pulse = 0.34f + 0.10f * MathF.Sin(_elapsed * 3.0f);
		Vector2 cheekPos = npc.Position + new Vector2(32f, -20f);
		float depth = NpcFrontDepth(npc, 6f);
		DrawAtlasCentered(b, atlas, SrcWarmGlow, cheekPos, 2.0f, 0f, new Color(255, 168, 192) * (pulse * 0.55f), depth);
		DrawAtlasCentered(b, atlas, SrcBlush, cheekPos, 2.1f, 0f, Color.White * pulse, depth + 0.0001f);
	}

	private void DrawQuarrelOverhead(SpriteBatch b, Texture2D atlas, NPC npc, float phaseOffset)
	{
		float bob = MathF.Sin(_elapsed * 4.5f + phaseOffset) * 2.5f;
		Vector2 headPos = npc.Position + new Vector2(32f, -86f + bob);
		float depth = NpcFrontDepth(npc, 20f);

		DrawAtlasCentered(b, atlas, SrcStormCloud, headPos, 2.35f, 0f, Color.White * 0.95f, depth);
		bool boltOn = MathF.Sin(_elapsed * 16f + phaseOffset) > -0.2f;
		if (boltOn)
		{
			float jitterX = MathF.Round(MathF.Sin(_elapsed * 28f + phaseOffset));
			DrawAtlasCentered(b, atlas, SrcLightning, headPos + new Vector2(jitterX, 16f), 1.95f, 0f, Color.White, depth + 0.0002f);
		}
	}

	private void UpdateParticles(float dt)
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!_particles[i].Active)
			{
				continue;
			}
			ref Particle p = ref _particles[i];
			p.Age += dt;
			if (p.Age >= p.Life || p.Life <= 0f)
			{
				p.Active = false;
				continue;
			}
			p.BaseX += p.Vx * dt;
			p.BaseY += p.Vy * dt;
			p.Pos.X = p.BaseX + MathF.Sin(p.Age * p.Freq + p.Phase) * p.Amp;
			p.Pos.Y = p.BaseY;
		}
	}

	private void DrawParticles(SpriteBatch b, Texture2D atlas)
	{
		Span<int> order = stackalloc int[MaxParticles];
		int count = 0;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (_particles[i].Active && _particles[i].Life > 0f)
			{
				order[count++] = i;
			}
		}
		if (count == 0)
		{
			return;
		}

		for (int i = 1; i < count; i++)
		{
			int key = order[i];
			float keyY = _particles[key].Pos.Y;
			int keySeq = _particles[key].Sequence;
			int j = i - 1;
			while (j >= 0 && (_particles[order[j]].Pos.Y > keyY || (_particles[order[j]].Pos.Y == keyY && _particles[order[j]].Sequence > keySeq)))
			{
				order[j + 1] = order[j];
				j--;
			}
			order[j + 1] = key;
		}

		for (int n = 0; n < count; n++)
		{
			ref Particle p = ref _particles[order[n]];
			float t = Math.Clamp(p.Age / p.Life, 0f, 1f);
			float env = t < 0.16f ? t / 0.16f : MathF.Pow(1f - (t - 0.16f) / 0.84f, 1.25f);
			float alpha = Math.Clamp(env, 0f, 1f);
			if (alpha <= 0.01f)
			{
				continue;
			}

			Rectangle src = p.Kind switch
			{
				ParticleKind.Heart => SrcHeart,
				ParticleKind.StormSpark => SrcLightning,
				ParticleKind.AngerMark => SrcAngerMark,
				ParticleKind.DustPuff => SrcSmokeSmall,
				ParticleKind.ComicStar => SrcComicStar,
				_ => SrcSparkCross
			};

			float rot = p.RotSpeed * p.Age;
			float scale = p.Scale * (p.Kind == ParticleKind.DustPuff ? (0.85f + t * 0.45f) : 1f);
			float depth = p.Depth > 0f ? p.Depth : Math.Clamp((p.Pos.Y + 64f) / 10000f, 0.001f, 0.994f);
			DrawAtlasCentered(b, atlas, src, p.Pos, scale, rot, Color.White * alpha, depth);
		}
	}

	private void SpawnBurstParticle(ParticleKind kind, Vector2 origin, float spreadX, float spreadY, float speed, float life, float scale, float depth)
	{
		float ox = origin.X + ((float)_rng.NextDouble() * 2f - 1f) * spreadX;
		float oy = origin.Y + ((float)_rng.NextDouble() * 2f - 1f) * spreadY;
		float vx = ((float)_rng.NextDouble() * 2f - 1f) * speed;
		float vy = kind == ParticleKind.Heart
			? -18f - (float)_rng.NextDouble() * 14f
			: -12f - (float)_rng.NextDouble() * (speed * 0.7f);
		float rotSpeed = kind == ParticleKind.ComicStar ? ((float)_rng.NextDouble() * 2f - 1f) * 6.5f : 0f;

		InsertParticle(new Particle
		{
			Active = true,
			Kind = kind,
			BaseX = ox,
			BaseY = oy,
			Pos = new Vector2(ox, oy),
			Vx = vx,
			Vy = vy,
			Amp = kind == ParticleKind.Heart ? 6f : 3f,
			Freq = 3.2f + (float)_rng.NextDouble() * 2.0f,
			Phase = (float)(_rng.NextDouble() * MathF.PI * 2f),
			RotSpeed = rotSpeed,
			Scale = scale,
			Age = 0f,
			Life = life,
			Depth = depth
		});
	}

	private void InsertParticle(in Particle p)
	{
		int slot = -1;
		int oldestSlot = 0;
		int oldestSeq = int.MaxValue;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!_particles[i].Active)
			{
				slot = i;
				break;
			}
			if (_particles[i].Sequence < oldestSeq)
			{
				oldestSeq = _particles[i].Sequence;
				oldestSlot = i;
			}
		}
		if (slot < 0)
		{
			slot = oldestSlot;
		}
		_particles[slot] = p;
		_particles[slot].Active = true;
		_particles[slot].Sequence = ++_seq;
	}

	private static float NpcFrontDepth(NPC npc, float pxOffset = 16f) =>
		Math.Clamp((Math.Max(npc.StandingPixel.Y, npc.Position.Y + 32f) + pxOffset) / 10000f, 0.001f, 0.994f);

	private static void DrawAtlasCentered(SpriteBatch b, Texture2D atlas, Rectangle src, Vector2 worldPos, float scale, float rotation, Color color, float depth)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		if (screen.X < -64f || screen.Y < -64f || screen.X > Game1.viewport.Width + 64f || screen.Y > Game1.viewport.Height + 64f)
		{
			return;
		}
		b.Draw(
			atlas,
			new Vector2(MathF.Round(screen.X), MathF.Round(screen.Y)),
			src,
			color,
			rotation,
			new Vector2(src.Width * 0.5f, src.Height * 0.5f),
			scale,
			SpriteEffects.None,
			depth);
	}

	private static NPC? FindInLocation(GameLocation loc, string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		for (int i = 0; i < loc.characters.Count; i++)
		{
			NPC ch = loc.characters[i];
			if (ch != null && string.Equals(ch.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return ch;
			}
		}
		return null;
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
		var pal = new Dictionary<char, Color>
		{
			['k'] = new Color(46, 26, 24),
			['p'] = new Color(255, 138, 168),
			['P'] = new Color(255, 188, 208),
			['r'] = new Color(224, 68, 98),
			['w'] = Color.White,
			['c'] = new Color(252, 246, 232),
			['t'] = new Color(216, 204, 186),
			['b'] = new Color(112, 92, 80),
			['s'] = new Color(76, 84, 108),
			['S'] = new Color(118, 128, 156),
			['d'] = new Color(46, 52, 72),
			['g'] = new Color(166, 178, 204),
			['y'] = new Color(255, 222, 72),
			['o'] = new Color(242, 152, 44),
			['a'] = new Color(255, 248, 196),
			['x'] = new Color(236, 76, 72)
		};

		// 1) 恋爱粉心 (0, 0, 14, 12)
		Blit(px, 0, 0, pal,
			"..kkkk..kkkk..",
			".kPPPPkkPPPPk.",
			"kPwPPPkkPPPPPk",
			"kPpppppppppprk",
			"kPpppppppppprk",
			".kppppppppprk.",
			"..kppppppprk..",
			"...kppppprk...",
			"....kppprk....",
			".....kprk.....",
			"......kk......");

		// 2) 脸颊微红 (16, 0, 14, 8)
		Blit(px, 16, 0, pal,
			"..............",
			".ppp......ppp.",
			"pPPPp....pPPPp",
			"pPPPp....pPPPp",
			".ppp......ppp.");

		// 3) 争吵乌云 (32, 0, 22, 14)
		Blit(px, 32, 0, pal,
			"......dddddddddd......",
			"....ddggggggggggdd....",
			"..ddggSSSSSSSSSSggdd..",
			".dggSSSSSSSSSSSSSSggd.",
			"dgSSSSSSSSSSSSSSSSSSgd",
			"dSSSSSSSSSSSSSSSSSSSSd",
			"dSSssssssssssssssssSSd",
			"dssssssssssssssssssssd",
			".dssssssssssssssssssd.",
			"..dddddddddddddddddd..");

		// 4) 闪烁闪电 (56, 0, 12, 16)
		Blit(px, 56, 0, pal,
			".....oooo...",
			"....oyyyo...",
			"...oyayyo...",
			"..oyayyyo...",
			".oyayyyyo...",
			".oyyyyyyyoo.",
			"..ooooyyyyo.",
			".....oyayyo.",
			"....oyayyo..",
			"...oyayyo...",
			"..oyyyyo....",
			"..oyyyo.....",
			"...ooo......");

		// 5) 斗殴大烟尘团 (70, 0, 22, 18)
		Blit(px, 70, 0, pal,
			".....bbbb....bbbb.....",
			"...bbwwwwbbbbwwwwbb...",
			"..bwwwwwwwwwwwwwwwwb..",
			".bwwwccccccccccccccwb.",
			"bwwwccccccccccccccccwb",
			"bwwccccccccccccccccccb",
			"bwwcccccttttttttcccccb",
			"bwwcccttttttttttttcccb",
			".bwwttttttttttttttttb.",
			"..bttttttttttttttttb..",
			"...bbbbttttttttbbbb...",
			".......bbbbbbbb.......");

		// 6) 粒子小烟尘团 (94, 0, 14, 12)
		Blit(px, 94, 0, pal,
			"...bbb..bbb...",
			".bbwwwbbwwwbb.",
			"bwwwccccccwwwb",
			"bwccccccccccwb",
			"bwcccttttcccwb",
			".bwttttttttwb.",
			"..bbbttttbbb..",
			".....bbbb.....");

		// 7) 斗殴旋转漫画星标 (110, 0, 14, 14) - 深色外描边以在白色烟尘与金色头发上清晰可见
		Blit(px, 110, 0, pal,
			"......kk......",
			".....kyyk.....",
			"....kyaayk....",
			"kkkkyaaaaykkkk",
			"koyyyaaaayyyok",
			".kooyaaaayook.",
			"..koyyaayyok..",
			".koyyokkoyyok.",
			".kyyk....kyyk.",
			"..kk......kk..");

		// 8) 小十字闪光 (0, 18, 10, 10)
		Blit(px, 0, 18, pal,
			"....oo....",
			"....yy....",
			"...oyyo...",
			"ooyaaayyoo",
			"...oyyo...",
			"....yy....",
			"....oo....");

		// 9) 争吵怒气十字标记 (12, 18, 12, 12)
		Blit(px, 12, 18, pal,
			"..kk....kk..",
			".kxxk..kxxk.",
			"..kxxkkxxk..",
			"...kkkkkk...",
			".kxxk..kxxk.",
			"kxxk....kxxk",
			".kk......kk.");

		// 10) 柔光光晕 (26, 18, 16, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 16; x++)
			{
				float dx = (x + 0.5f - 8f) / 8f;
				float dy = (y + 0.5f - 8f) / 8f;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				if (dist < 1f)
				{
					px[(18 + y) * AtlasW + 26 + x] = Color.White * MathF.Pow(1f - dist, 1.85f);
				}
			}
		}

		return px;
	}

	private static void Blit(Color[] dest, int ox, int oy, Dictionary<char, Color> palette, params string[] rows)
	{
		for (int y = 0; y < rows.Length; y++)
		{
			string row = rows[y];
			for (int x = 0; x < row.Length; x++)
			{
				if (palette.TryGetValue(row[x], out Color c))
				{
					dest[(oy + y) * AtlasW + ox + x] = c;
				}
			}
		}
	}
}
