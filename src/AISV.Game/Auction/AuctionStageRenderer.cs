using System;
using AISV.Core.Auction;
using AISV.Core.Config;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.Auction;

/// <summary>
/// 鹈鹕镇木质古董沙龙舞台渲染器（Warm Hearth Cottage 木屋色调）：
/// 1) 缓存 160x112 程序化纯像素图集（胡桃木拍卖台、天鹅绒展台、暗红金边地毯、黄铜煤油灯、木槌、画架、风滚草、灰蛾、“查封”红蜡章）；
/// 2) 2-3 盏暖黄煤油灯真实 LightSource 生命周期管理（结束 / 01:40 / 换图 / 回标题 100% 清理）；
/// 3) 48 槽位固定值类型粒子池，稳态 DrawWorld/UpdateTicked 零 LINQ、零托管堆分配；
/// 4) 严格按 StandingPixel.Y / 10000f 深度排序，绝不遮挡站在台前的玩家与村民。
/// </summary>
public sealed class AuctionStageRenderer
{
	public const int MaxParticles = 48;

	private const int AtlasW = 160;
	private const int AtlasH = 112;

	private const string LampLeftId = "AISV_Auction_Lamp_L";
	private const string LampRightId = "AISV_Auction_Lamp_R";
	private const string LampCenterId = "AISV_Auction_Lamp_C";

	// 严格对标 Hearth (cottage) 色板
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
	private static readonly Color ShadowTint = new(52, 30, 16);
	private static readonly Color LampSubtractColor = new(0, 62, 132);

	// 160x112 静态图集切片
	private static readonly Rectangle SrcPodium = new(0, 0, 32, 32);
	private static readonly Rectangle SrcPedestal = new(32, 0, 24, 28);
	private static readonly Rectangle SrcLantern = new(56, 0, 14, 20);
	private static readonly Rectangle SrcGavel = new(70, 0, 18, 14);
	private static readonly Rectangle SrcEasel = new(88, 0, 18, 24);
	private static readonly Rectangle SrcStampSeal = new(106, 0, 22, 22);
	private static readonly Rectangle SrcMysteryDrape = new(132, 0, 20, 20);

	private static readonly Rectangle SrcVelvetRug = new(0, 36, 48, 24);
	private static readonly Rectangle SrcHalo = new(48, 36, 24, 24);
	private static readonly Rectangle SrcTumbleweed = new(72, 36, 16, 16);
	private static readonly Rectangle SrcCoin = new(88, 36, 8, 8);
	private static readonly Rectangle SrcMoth = new(96, 36, 8, 8);
	private static readonly Rectangle SrcDustPuff = new(104, 36, 12, 12);
	private static readonly Rectangle SrcSparkle = new(116, 36, 10, 10);
	private static readonly Rectangle SrcEmptyPouch = new(126, 36, 14, 14);
	private static readonly Rectangle SrcWoodChip = new(140, 36, 6, 6);

	private enum ParticleKind : byte
	{
		None = 0,
		Spark = 1,
		Coin = 2,
		WoodChip = 3,
		Dust = 4,
		Tumbleweed = 5,
		Moth = 6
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
	private string _venueName = "";
	private Point _anchorTile;
	private AuctionKind _kind;
	private LotPhase _phase;
	private string _lotQualifiedId = "";
	private int _lotQuality;
	private bool _isUnknownBox;
	private bool _isStolenBust;
	private bool _bustPreviewHold;
	private bool _vfxPreviewHold;

	private ParsedItemData? _cachedItemData;
	private Texture2D? _cachedItemTex;
	private Rectangle _cachedItemSrc;
	private string _cachedItemIdKey = "";

	private float _elapsed;
	private float _gavelSwingRemaining;
	private float _hitstopRemaining;
	private float _bustStampRemaining;
	private float _bankruptPouchRemaining;
	private Vector2 _bankruptPouchPos;
	private Vector2 _cameraNudge;
	private GameLocation? _lightLocation;

	public AuctionStageRenderer(Func<ModConfig> config)
	{
		_config = config ?? (() => new ModConfig());
	}

	public bool IsStageActive => _stageActive;

	public Point AnchorTile => _anchorTile;

	public Vector2 CurrentCameraNudge => _cameraNudge;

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

	/// <summary>释放共享静态图集资源（回标题或卸载时调用）。</summary>
	public static void DisposeAtlas()
	{
		_atlas?.Dispose();
		_atlas = null;
		_atlasDevice = null;
	}

	/// <summary>锁定或解除查封红蜡印章预览状态，避免常规舞台同步在截图前覆盖演出现场。</summary>
	public void SetBustPreviewHold(bool active)
	{
		_bustPreviewHold = active;
		_isStolenBust = active || _phase == LotPhase.ConfiscatedBust;
	}

	/// <summary>锁定或解除冷幽默演出预览状态，确保破产钱袋、风滚草与光晕保持足够时长供实机截图。</summary>
	public void SetVfxPreviewHold(bool active)
	{
		_vfxPreviewHold = active;
		if (active)
		{
			if (_bankruptPouchRemaining > 0f)
			{
				_bankruptPouchRemaining = Math.Max(_bankruptPouchRemaining, 3.8f);
			}
			for (int i = 0; i < MaxParticles; i++)
			{
				if (_particles[i].Active && _particles[i].Kind is ParticleKind.Tumbleweed or ParticleKind.Moth)
				{
					_particles[i].Life = Math.Max(_particles[i].Life, _particles[i].Age + 3.8f);
				}
			}
		}
	}

	/// <summary>重置舞台渲染器全部演出状态与光源。</summary>
	public void Reset() => ClearAll();

	/// <summary>同步舞台当前场地、锚点与拍品状态。</summary>
	public void SyncStage(
		bool active,
		string venueName,
		Point anchorTile,
		AuctionKind kind,
		LotPhase phase,
		string qualifiedItemId,
		int quality,
		bool isUnknownBox)
	{
		bool wasActive = _stageActive;
		_stageActive = active;
		_venueName = venueName ?? "";
		_anchorTile = anchorTile;
		_kind = kind;
		_phase = phase;
		_lotQuality = quality;
		_isUnknownBox = isUnknownBox;

		string nextId = qualifiedItemId ?? "";
		if (!string.Equals(_lotQualifiedId, nextId, StringComparison.Ordinal))
		{
			if (!string.IsNullOrEmpty(_lotQualifiedId))
			{
				_bustPreviewHold = false;
				_vfxPreviewHold = false;
			}
			_lotQualifiedId = nextId;
			RefreshCachedItemSprite(nextId);
		}

		if (!active)
		{
			_bustPreviewHold = false;
			_vfxPreviewHold = false;
		}
		_isStolenBust = phase == LotPhase.ConfiscatedBust || _bustPreviewHold;

		if (!active && wasActive)
		{
			ClearLights();
			ClearParticles();
			_gavelSwingRemaining = 0f;
			_hitstopRemaining = 0f;
			_bustStampRemaining = 0f;
			_bankruptPouchRemaining = 0f;
			_cameraNudge = Vector2.Zero;
		}
	}

	/// <summary>立即清空所有灯光、粒子与临时演出状态（01:40 / DayEnding / Warped / ReturnedToTitle）。</summary>
	public void ClearAll()
	{
		_stageActive = false;
		_venueName = "";
		_lotQualifiedId = "";
		_cachedItemIdKey = "";
		_cachedItemData = null;
		_cachedItemTex = null;
		_isStolenBust = false;
		_bustPreviewHold = false;
		_vfxPreviewHold = false;
		_gavelSwingRemaining = 0f;
		_hitstopRemaining = 0f;
		_bustStampRemaining = 0f;
		_bankruptPouchRemaining = 0f;
		_cameraNudge = Vector2.Zero;
		ClearParticles();
		ClearLights();
	}

	/// <summary>仅清理煤油灯与粒子（跨地图切出场地时调用，保留舞台逻辑状态）。</summary>
	public void ClearSceneVisualsOnly()
	{
		ClearLights();
		ClearParticles();
		_cameraNudge = Vector2.Zero;
	}

	/// <summary>触发四向冷幽默/落槌/查封舞台演出特效。</summary>
	public void TriggerCue(AuctionVfxCue cue, Vector2? worldPos = null)
	{
		if (!_config().AuctionStageVfxOn || cue == AuctionVfxCue.None)
		{
			return;
		}
		Vector2 stageCenter = StageCenterWorld();
		Vector2 origin = worldPos ?? stageCenter;

		switch (cue)
		{
			case AuctionVfxCue.AuctioneerHitstop:
			case AuctionVfxCue.GavelHammer:
				_bustPreviewHold = false;
				_vfxPreviewHold = false;
				_isStolenBust = _phase == LotPhase.ConfiscatedBust;
				_gavelSwingRemaining = 0.42f;
				_hitstopRemaining = 0.10f; // <= 120ms 轻柔敲槌顿挫
				SpawnBurst(stageCenter + new Vector2(-28f, -20f), ParticleKind.WoodChip, 4, 48f, 0.55f);
				SpawnBurst(stageCenter + new Vector2(-28f, -24f), ParticleKind.Spark, 5, 40f, 0.65f);
				break;

			case AuctionVfxCue.BidderSpark:
				SpawnBurst(origin + new Vector2(0f, -56f), ParticleKind.Coin, 4, 34f, 0.70f);
				SpawnBurst(origin + new Vector2(0f, -64f), ParticleKind.Spark, 3, 28f, 0.55f);
				break;

			case AuctionVfxCue.DryHumorUnsold:
			case AuctionVfxCue.TumbleweedSkip:
				SpawnTumbleweed(stageCenter + new Vector2(-150f, 162f));
				SpawnBurst(stageCenter + new Vector2(18f, 20f), ParticleKind.Dust, 4, 22f, 0.85f);
				break;

			case AuctionVfxCue.SheriffBustConfiscate:
				_isStolenBust = true;
				_bustStampRemaining = 2.8f;
				_hitstopRemaining = 0.12f;
				SpawnBurst(stageCenter + new Vector2(28f, -22f), ParticleKind.Dust, 6, 46f, 0.75f);
				break;

			case AuctionVfxCue.LedgerBankruptSigh:
				_bankruptPouchRemaining = _vfxPreviewHold ? 4.0f : 3.4f;
				_bankruptPouchPos = origin + new Vector2(-46f, -44f);
				SpawnBankruptMoths(_bankruptPouchPos, _vfxPreviewHold ? 3.8f : 2.2f);
				break;
		}
	}

	/// <summary>每帧更新舞台动画、池化粒子与暖黄煤油灯光源。</summary>
	public void Update(float dtSeconds)
	{
		if (dtSeconds <= 0f)
		{
			return;
		}
		float dt = Math.Min(dtSeconds, 0.05f);
		_elapsed += dt;

		if (_gavelSwingRemaining > 0f)
		{
			_gavelSwingRemaining = Math.Max(0f, _gavelSwingRemaining - dt);
		}
		if (_hitstopRemaining > 0f)
		{
			_hitstopRemaining = Math.Max(0f, _hitstopRemaining - dt);
			float amp = (_hitstopRemaining / 0.12f) * 2.0f;
			_cameraNudge = new Vector2(MathF.Sin(_elapsed * 65f) * amp, MathF.Cos(_elapsed * 58f) * amp * 0.6f);
		}
		else
		{
			_cameraNudge = Vector2.Zero;
		}

		if (_bustStampRemaining > 0f)
		{
			_bustStampRemaining = Math.Max(0f, _bustStampRemaining - dt);
		}
		if (_bankruptPouchRemaining > 0f)
		{
			_bankruptPouchRemaining = _vfxPreviewHold
				? Math.Max(1.4f, _bankruptPouchRemaining - dt)
				: Math.Max(0f, _bankruptPouchRemaining - dt);
		}

		UpdateParticles(dt);
		SyncLanternLights();
	}

	/// <summary>在 RenderedWorld 绘制木质古董沙龙舞台道具、悬浮拍品与池化粒子。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (!_stageActive || b == null || !Context.IsWorldReady || Game1.isFestival() || Game1.eventUp
			|| Game1.currentLocation == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (!string.Equals(Game1.currentLocation.Name, _venueName, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		Vector2 center = StageCenterWorld();
		Vector2 centerScreen = Game1.GlobalToLocal(Game1.viewport, center);
		if (centerScreen.X < -280f || centerScreen.Y < -240f
			|| centerScreen.X > Game1.viewport.Width + 280f || centerScreen.Y > Game1.viewport.Height + 240f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);

		// 1. 暗红金边织锦地毯（严格贴地层深 0.0014f）
		Vector2 rugWorld = center + new Vector2(0f, 52f);
		Vector2 rugScreen = Game1.GlobalToLocal(Game1.viewport, rugWorld);
		b.Draw(atlas, new Vector2(MathF.Round(rugScreen.X - 72f), MathF.Round(rugScreen.Y - 24f)), SrcVelvetRug, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, 0.0014f);

		// 2. 胡桃木拍卖台（2x1，站在台前的村民 Y > podiumBottomY，天然遮挡正确）
		Vector2 podiumWorld = center + new Vector2(-26f, 0f);
		float podiumBottomY = podiumWorld.Y + 28f;
		float podiumDepth = Math.Clamp(podiumBottomY / 10000f, 0.002f, 0.985f);
		Vector2 podiumScreen = Game1.GlobalToLocal(Game1.viewport, podiumWorld);
		b.Draw(atlas, new Vector2(MathF.Round(podiumScreen.X - 48f), MathF.Round(podiumScreen.Y - 68f)), SrcPodium, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, podiumDepth);

		// 拍卖木槌（挥槌动画）
		float gavelAngle = 0f;
		float gavelLift = 0f;
		if (_gavelSwingRemaining > 0f)
		{
			float p = 1f - (_gavelSwingRemaining / 0.42f);
			if (p < 0.45f)
			{
				gavelAngle = -0.75f * (p / 0.45f);
				gavelLift = -8f * (p / 0.45f);
			}
			else
			{
				float strike = (p - 0.45f) / 0.55f;
				gavelAngle = -0.75f + 0.95f * MathF.Min(1f, strike * 1.4f);
				gavelLift = -8f * (1f - strike);
			}
		}
		Vector2 gavelScreen = new(MathF.Round(podiumScreen.X + 12f), MathF.Round(podiumScreen.Y - 56f + gavelLift));
		b.Draw(atlas, gavelScreen, SrcGavel, Color.White, gavelAngle, new Vector2(9f, 7f), 2.2f, SpriteEffects.None, podiumDepth + 0.0003f);

		// 3. 天鹅绒展台 + 悬浮拍品
		Vector2 pedestalWorld = center + new Vector2(50f, 2f);
		float pedestalBottomY = pedestalWorld.Y + 26f;
		float pedestalDepth = Math.Clamp(pedestalBottomY / 10000f, 0.002f, 0.985f);
		Vector2 pedestalScreen = Game1.GlobalToLocal(Game1.viewport, pedestalWorld);
		b.Draw(atlas, new Vector2(MathF.Round(pedestalScreen.X - 36f), MathF.Round(pedestalScreen.Y - 58f)), SrcPedestal, Color.White, 0f, Vector2.Zero, 3f, SpriteEffects.None, pedestalDepth);

		DrawLotOnPedestal(b, atlas, pedestalScreen, pedestalDepth + 0.0004f);

		// 4. 侧翼木制预展画架
		Vector2 easelWorld = center + new Vector2(-102f, -4f);
		float easelDepth = Math.Clamp((easelWorld.Y + 22f) / 10000f, 0.002f, 0.985f);
		Vector2 easelScreen = Game1.GlobalToLocal(Game1.viewport, easelWorld);
		b.Draw(atlas, new Vector2(MathF.Round(easelScreen.X - 24f), MathF.Round(easelScreen.Y - 54f)), SrcEasel, Color.White, 0f, Vector2.Zero, 2.75f, SpriteEffects.None, easelDepth);

		// 5. 左右黄铜暖煤油灯 + 轻柔暖光晕（位于画架与展台外侧，避开两侧竞拍者气泡与感叹号）
		DrawLanternProp(b, atlas, center + new Vector2(-188f, 10f), 0f);
		DrawLanternProp(b, atlas, center + new Vector2(150f, 14f), 1.9f);

		// 6. 查封红蜡印章（赃物抓包演出，置于拍品右上方保留物品主体辨识度）
		if (_isStolenBust || _bustStampRemaining > 0f)
		{
			float stampScale = _bustStampRemaining > 2.55f ? 2.5f : 2.1f;
			Vector2 stampPos = new(MathF.Round(pedestalScreen.X + 14f), MathF.Round(pedestalScreen.Y - 104f));
			b.Draw(atlas, stampPos, SrcStampSeal, Color.White, -0.14f, Vector2.Zero, stampScale, SpriteEffects.None, pedestalDepth + 0.0012f);
		}

		// 7. 破产倒扣钱袋图标
		if (_bankruptPouchRemaining > 0f)
		{
			Vector2 pouchScreen = Game1.GlobalToLocal(Game1.viewport, _bankruptPouchPos);
			float alpha = Math.Clamp(_bankruptPouchRemaining / 0.4f, 0f, 1f);
			b.Draw(atlas, new Vector2(MathF.Round(pouchScreen.X - 20f), MathF.Round(pouchScreen.Y - 20f)), SrcEmptyPouch, Color.White * alpha, 0f, Vector2.Zero, 2.9f, SpriteEffects.None, 0.96f);
		}

		// 8. 固定池化粒子
		DrawParticles(b, atlas);
	}

	private void DrawLotOnPedestal(SpriteBatch b, Texture2D atlas, Vector2 pedestalScreen, float depth)
	{
		float bob = MathF.Sin(_elapsed * 2.8f) * 3.5f;
		Vector2 itemScreen = new(MathF.Round(pedestalScreen.X), MathF.Round(pedestalScreen.Y - 68f + bob));

		if (_isUnknownBox && _phase < LotPhase.Hammered)
		{
			b.Draw(atlas, itemScreen - new Vector2(24f, 24f), SrcMysteryDrape, Color.White, 0f, Vector2.Zero, 2.4f, SpriteEffects.None, depth);
			return;
		}

		if (_cachedItemTex != null && !_cachedItemTex.IsDisposed)
		{
			if (_lotQuality >= 4 || _vfxPreviewHold)
			{
				float haloBase = _vfxPreviewHold ? 0.36f : 0.25f;
				float haloAlpha = haloBase + 0.12f * MathF.Sin(_elapsed * 4.2f);
				b.Draw(atlas, itemScreen - new Vector2(30f, 30f), SrcHalo, Honey * haloAlpha, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, depth - 0.0001f);
			}
			Vector2 origin = new(_cachedItemSrc.Width * 0.5f, _cachedItemSrc.Height * 0.5f);
			b.Draw(_cachedItemTex, itemScreen, _cachedItemSrc, Color.White, 0f, origin, 2.5f, SpriteEffects.None, depth);
		}
		else if (!string.IsNullOrEmpty(_lotQualifiedId))
		{
			b.Draw(atlas, itemScreen - new Vector2(15f, 15f), SrcSparkle, Honey, 0f, Vector2.Zero, 3f, SpriteEffects.None, depth);
		}
	}

	private void DrawLanternProp(SpriteBatch b, Texture2D atlas, Vector2 worldPos, float phaseOffset)
	{
		float depth = Math.Clamp((worldPos.Y + 14f) / 10000f, 0.002f, 0.985f);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		float pulse = 0.22f + 0.06f * MathF.Sin(_elapsed * 4.5f + phaseOffset);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 30f), MathF.Round(screen.Y - 64f)), SrcHalo, AmberPale * pulse, 0f, Vector2.Zero, 2.6f, SpriteEffects.None, depth - 0.0002f);
		b.Draw(atlas, new Vector2(MathF.Round(screen.X - 18f), MathF.Round(screen.Y - 48f)), SrcLantern, Color.White, 0f, Vector2.Zero, 2.5f, SpriteEffects.None, depth);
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
			float alpha = t > 0.72f ? Math.Clamp((1f - t) / 0.28f, 0f, 1f) : 1f;
			Rectangle src = p.Kind switch
			{
				ParticleKind.Coin => SrcCoin,
				ParticleKind.WoodChip => SrcWoodChip,
				ParticleKind.Dust => SrcDustPuff,
				ParticleKind.Tumbleweed => SrcTumbleweed,
				ParticleKind.Moth => SrcMoth,
				_ => SrcSparkle
			};
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, p.Pos);
			float depth = p.Kind == ParticleKind.Tumbleweed
				? Math.Clamp((p.Pos.Y + 32f) / 10000f, 0.002f, 0.985f)
				: (p.Kind == ParticleKind.Moth ? 0.965f : 0.95f);
			Vector2 origin = new(src.Width * 0.5f, src.Height * 0.5f);
			b.Draw(atlas, screen, src, Color.White * alpha, p.Rotation, origin, p.Scale, SpriteEffects.None, depth);
		}
	}

	private void UpdateParticles(float dt)
	{
		Vector2 stageCenter = StageCenterWorld();
		for (int i = 0; i < MaxParticles; i++)
		{
			ref Particle p = ref _particles[i];
			if (!p.Active)
			{
				continue;
			}
			p.Age += dt;
			if (_vfxPreviewHold && p.Kind is ParticleKind.Tumbleweed or ParticleKind.Moth && p.Age >= p.Life - 0.35f)
			{
				p.Life = p.Age + 2.4f;
			}
			if (p.Age >= p.Life)
			{
				p.Active = false;
				continue;
			}
			p.Pos += p.Vel * dt;
			p.Rotation += p.Spin * dt;
			if (p.Kind is ParticleKind.WoodChip or ParticleKind.Coin)
			{
				p.Vel.Y += 92f * dt;
			}
			else if (p.Kind == ParticleKind.Tumbleweed)
			{
				p.Pos.Y += MathF.Sin(p.Age * 9f) * 18f * dt;
				if (_vfxPreviewHold && p.Pos.X > stageCenter.X + 148f)
				{
					p.Pos = stageCenter + new Vector2(-150f, 162f);
				}
			}
			else if (p.Kind == ParticleKind.Moth)
			{
				p.Pos.X += MathF.Sin(p.Age * 6.5f + i * 2.1f) * 10f * dt;
				p.Pos.Y += MathF.Cos(p.Age * 5.2f + i * 1.7f) * 7f * dt;
			}
		}
	}

	private void SpawnBankruptMoths(Vector2 pouchPos, float life)
	{
		Span<Vector2> offsets = stackalloc Vector2[3]
		{
			new(-8f, -15f),
			new(-6f, 14f),
			new(12f, 8f)
		};
		Span<Vector2> vels = stackalloc Vector2[3]
		{
			new(-2f, -3f),
			new(-2f, 2f),
			new(2f, 1f)
		};
		for (int c = 0; c < 3; c++)
		{
			int slot = FindFreeParticleSlot();
			if (slot < 0)
			{
				return;
			}
			_particles[slot] = new Particle
			{
				Active = true,
				Kind = ParticleKind.Moth,
				Pos = pouchPos + offsets[c],
				Vel = vels[c],
				Age = 0f,
				Life = life * (0.92f + c * 0.06f),
				Scale = 2.9f,
				Rotation = 0f,
				Spin = (float)(_rng.NextDouble() * 0.8 - 0.4)
			};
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
			double angle = -Math.PI * 0.15 - _rng.NextDouble() * Math.PI * 0.70;
			float spd = speed * (0.65f + (float)_rng.NextDouble() * 0.65f);
			_particles[slot] = new Particle
			{
				Active = true,
				Kind = kind,
				Pos = origin + new Vector2((float)(_rng.NextDouble() * 14 - 7), (float)(_rng.NextDouble() * 8 - 4)),
				Vel = new Vector2(MathF.Cos((float)angle) * spd, MathF.Sin((float)angle) * spd),
				Age = 0f,
				Life = life * (0.85f + (float)_rng.NextDouble() * 0.35f),
				Scale = kind == ParticleKind.Moth ? 2.9f : (kind == ParticleKind.Dust ? 2.2f : 2.0f),
				Rotation = 0f,
				Spin = (float)(_rng.NextDouble() * 4.0 - 2.0)
			};
		}
	}

	private void SpawnTumbleweed(Vector2 startPos)
	{
		int slot = FindFreeParticleSlot();
		if (slot < 0)
		{
			return;
		}
		_particles[slot] = new Particle
		{
			Active = true,
			Kind = ParticleKind.Tumbleweed,
			Pos = startPos,
			Vel = new Vector2(82f, 0f),
			Age = 0f,
			Life = _vfxPreviewHold ? 4.5f : 3.6f,
			Scale = 2.65f,
			Rotation = 0f,
			Spin = 4.2f
		};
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

	private Vector2 StageCenterWorld() => new(_anchorTile.X * 64f + 32f, _anchorTile.Y * 64f + 32f);

	private void RefreshCachedItemSprite(string qualifiedItemId)
	{
		_cachedItemIdKey = qualifiedItemId;
		_cachedItemData = null;
		_cachedItemTex = null;
		_cachedItemSrc = Rectangle.Empty;
		if (string.IsNullOrWhiteSpace(qualifiedItemId))
		{
			return;
		}
		try
		{
			ParsedItemData? data = ItemRegistry.GetDataOrErrorItem(qualifiedItemId);
			if (data != null)
			{
				_cachedItemData = data;
				_cachedItemTex = data.GetTexture();
				_cachedItemSrc = data.GetSourceRect();
			}
		}
		catch
		{
			// 兼容极少数动态物品未就绪
		}
	}

	private void SyncLanternLights()
	{
		if (!_stageActive || !_config().AuctionStageVfxOn || !Context.IsWorldReady || Game1.currentLocation == null
			|| Game1.currentLightSources == null || Game1.isFestival() || Game1.eventUp
			|| !string.Equals(Game1.currentLocation.Name, _venueName, StringComparison.OrdinalIgnoreCase))
		{
			ClearLights();
			return;
		}

		GameLocation loc = Game1.currentLocation;
		if (_lightLocation != null && _lightLocation != loc)
		{
			ClearLights();
		}

		Vector2 center = StageCenterWorld();
		float flickerA = 2.35f + 0.16f * MathF.Sin(_elapsed * 6.5f);
		float flickerB = 2.35f + 0.16f * MathF.Cos(_elapsed * 7.1f);
		UpsertLight(LampLeftId, center + new Vector2(-188f, -14f), flickerA, loc.NameOrUniqueName);
		UpsertLight(LampRightId, center + new Vector2(150f, -10f), flickerB, loc.NameOrUniqueName);
		UpsertLight(LampCenterId, center + new Vector2(50f, -32f), 1.85f, loc.NameOrUniqueName);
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
		PaintPedestal(_atlasPixels, SrcPedestal);
		PaintLantern(_atlasPixels, SrcLantern);
		PaintGavel(_atlasPixels, SrcGavel);
		PaintEasel(_atlasPixels, SrcEasel);
		PaintStampSeal(_atlasPixels, SrcStampSeal);
		PaintMysteryDrape(_atlasPixels, SrcMysteryDrape);
		PaintVelvetRug(_atlasPixels, SrcVelvetRug);
		PaintHalo(_atlasPixels, SrcHalo);
		PaintTumbleweed(_atlasPixels, SrcTumbleweed);
		PaintCoin(_atlasPixels, SrcCoin);
		PaintMoth(_atlasPixels, SrcMoth);
		PaintDust(_atlasPixels, SrcDustPuff);
		PaintSparkle(_atlasPixels, SrcSparkle);
		PaintEmptyPouch(_atlasPixels, SrcEmptyPouch);
		PaintWoodChip(_atlasPixels, SrcWoodChip);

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
		// 前徽章羊皮纸牌与黄铜铆钉
		Fill(px, r.X + 10, r.Y + 13, 12, 8, Bark);
		Fill(px, r.X + 11, r.Y + 14, 10, 6, Parchment);
		Fill(px, r.X + 13, r.Y + 16, 6, 2, Amber);
		Put(px, r.X + 5, r.Y + 9, Honey);
		Put(px, r.X + r.Width - 6, r.Y + 9, Honey);
	}

	private static void PaintPedestal(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 24, r.Width - 4, 3, ShadowTint * 0.5f);
		Fill(px, r.X + 4, r.Y + 8, r.Width - 8, 17, Bark);
		Fill(px, r.X + 6, r.Y + 9, r.Width - 12, 14, Wood);
		Fill(px, r.X + 8, r.Y + 11, r.Width - 16, 10, Timber);
		Fill(px, r.X + 2, r.Y + 4, r.Width - 4, 5, Bark);
		Fill(px, r.X + 3, r.Y + 5, r.Width - 6, 3, Berry);
		Fill(px, r.X + 5, r.Y + 5, r.Width - 10, 2, Rose);
		Fill(px, r.X + 4, r.Y + 8, r.Width - 8, 1, Amber);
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

	private static void PaintGavel(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 2, 10, 6, Bark);
		Fill(px, r.X + 3, r.Y + 3, 8, 4, Wood);
		Fill(px, r.X + 4, r.Y + 3, 2, 4, Amber);
		Fill(px, r.X + 8, r.Y + 3, 2, 4, Amber);
		Fill(px, r.X + 6, r.Y + 8, 3, 5, Bark);
		Fill(px, r.X + 7, r.Y + 8, 1, 5, Sapling);
	}

	private static void PaintEasel(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 17, 2, 6, Bark);
		Fill(px, r.X + 13, r.Y + 17, 2, 6, Bark);
		Fill(px, r.X + 8, r.Y + 1, 2, 21, Timber);
		Fill(px, r.X + 2, r.Y + 4, 14, 13, Bark);
		Fill(px, r.X + 3, r.Y + 5, 12, 11, Slip);
		Fill(px, r.X + 5, r.Y + 7, 8, 2, Quill);
		Fill(px, r.X + 5, r.Y + 11, 6, 2, Leaf);
	}

	private static void PaintStampSeal(Color[] px, Rectangle r)
	{
		float cx = (r.Width - 1) * 0.5f;
		float cy = (r.Height - 1) * 0.5f;
		for (int y = 0; y < r.Height; y++)
		{
			for (int x = 0; x < r.Width; x++)
			{
				float dx = x - cx;
				float dy = y - cy;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				float ang = MathF.Atan2(dy, dx);
				float outerR = 9.1f + 0.95f * MathF.Cos(ang * 8f);
				if (dist > outerR)
				{
					continue;
				}
				Color c;
				if (dist > outerR - 1.35f)
				{
					c = Bark;
				}
				else if (dist >= 5.2f && dist <= 6.5f)
				{
					c = (dx + dy) < 0f ? Parchment : Amber;
				}
				else if (dist < 5.2f)
				{
					bool onCross = dist <= 4.3f && (Math.Abs(x - y) <= 1 || Math.Abs((x + y) - (r.Width - 1)) <= 1);
					bool onCrossCore = dist <= 3.8f && (x == y || (x + y) == (r.Width - 1));
					c = onCrossCore ? Slip : (onCross ? Parchment : VelvetDeep);
				}
				else
				{
					c = (dx + dy) < -2.2f ? Ember : ((dx + dy) > 2.2f ? VelvetDeep : Berry);
				}
				Put(px, r.X + x, r.Y + y, c);
			}
		}
	}

	private static void PaintMysteryDrape(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 4, 14, 13, Bark);
		Fill(px, r.X + 4, r.Y + 5, 12, 11, VelvetDeep);
		Fill(px, r.X + 5, r.Y + 6, 10, 9, Timber);
		// 问号纯像素点阵
		Fill(px, r.X + 8, r.Y + 7, 4, 2, Honey);
		Fill(px, r.X + 10, r.Y + 9, 2, 2, Honey);
		Fill(px, r.X + 9, r.Y + 12, 2, 2, Honey);
	}

	private static void PaintVelvetRug(Color[] px, Rectangle r)
	{
		Fill(px, r.X, r.Y, r.Width, r.Height, Bark);
		Fill(px, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, Honey);
		Fill(px, r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6, Berry);
		Fill(px, r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10, VelvetDeep);
		Fill(px, r.X + 18, r.Y + 10, 12, 4, Amber * 0.7f);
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

	private static void PaintTumbleweed(Color[] px, Rectangle r)
	{
		float cx = (r.Width - 1) * 0.5f;
		float cy = (r.Height - 1) * 0.5f;
		for (int y = 0; y < r.Height; y++)
		{
			for (int x = 0; x < r.Width; x++)
			{
				float dx = x - cx;
				float dy = y - cy;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				float ang = MathF.Atan2(dy, dx);
				float outerR = 6.2f + 1.15f * MathF.Cos(ang * 7f);
				if (dist > outerR)
				{
					continue;
				}
				Color c;
				bool onSpoke = dist <= 1.3f
					|| (dist < outerR - 1.0f && (Math.Abs(x - y) == 0 || Math.Abs((x + y) - (r.Width - 1)) == 0));
				if (dist >= outerR - 1.25f || onSpoke)
				{
					c = Bark;
				}
				else if (dist <= 4.1f && ((x + y) % 2 == 0))
				{
					c = (dx + dy) < 1.0f ? Honey : Seam;
				}
				else if (dist <= 4.1f)
				{
					c = Seam;
				}
				else
				{
					c = (dx + dy) < 1.5f ? Sapling : Timber;
				}
				Put(px, r.X + x, r.Y + y, c);
			}
		}
	}

	private static void PaintCoin(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 2, r.Y + 1, 4, 6, Bark);
		Fill(px, r.X + 1, r.Y + 2, 6, 4, Amber);
		Fill(px, r.X + 2, r.Y + 2, 4, 4, Honey);
	}

	private static void PaintMoth(Color[] px, Rectangle r)
	{
		// 触角与深色轮廓，确保在暖木地板上双翼剪影清晰
		Put(px, r.X + 2, r.Y, Bark);
		Put(px, r.X + 5, r.Y, Bark);
		Fill(px, r.X + 3, r.Y + 1, 2, 5, Bark);
		Fill(px, r.X + 3, r.Y + 3, 2, 2, Quill);
		// 上翼暖象牙高光
		Fill(px, r.X + 1, r.Y + 1, 2, 2, Slip);
		Fill(px, r.X + 5, r.Y + 1, 2, 2, Slip);
		Put(px, r.X, r.Y + 2, Bark);
		Put(px, r.X + 7, r.Y + 2, Bark);
		Put(px, r.X, r.Y + 3, Bark);
		Put(px, r.X + 7, r.Y + 3, Bark);
		Fill(px, r.X + 1, r.Y + 3, 2, 1, Parchment);
		Fill(px, r.X + 5, r.Y + 3, 2, 1, Parchment);
		// 下翼
		Fill(px, r.X + 1, r.Y + 4, 2, 1, Slip);
		Fill(px, r.X + 5, r.Y + 4, 2, 1, Slip);
		Fill(px, r.X + 1, r.Y + 5, 2, 1, Parchment);
		Fill(px, r.X + 5, r.Y + 5, 2, 1, Parchment);
		Fill(px, r.X + 1, r.Y + 6, 6, 1, Bark);
	}

	private static void PaintDust(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 3, r.Y + 4, 6, 4, Parchment * 0.7f);
		Fill(px, r.X + 4, r.Y + 3, 4, 6, Seam * 0.65f);
	}

	private static void PaintSparkle(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 4, r.Y + 1, 2, 8, Honey);
		Fill(px, r.X + 1, r.Y + 4, 8, 2, Honey);
		Fill(px, r.X + 4, r.Y + 4, 2, 2, Slip);
	}

	private static void PaintEmptyPouch(Color[] px, Rectangle r)
	{
		// 1px 深棕轮廓：倒扣空钱袋（上方为干瘪袋底，下方为敞口束绳与黄铜环孔）
		Fill(px, r.X + 4, r.Y + 1, 6, 1, Bark);
		Fill(px, r.X + 3, r.Y + 2, 8, 1, Bark);
		Fill(px, r.X + 4, r.Y + 2, 6, 1, Sapling);
		for (int y = 3; y <= 6; y++)
		{
			Put(px, r.X + 2, r.Y + y, Bark);
			Fill(px, r.X + 3, r.Y + y, 8, 1, y <= 4 ? Sapling : Timber);
			Fill(px, r.X + 8, r.Y + y, 3, 1, Wood);
			Put(px, r.X + 11, r.Y + y, Bark);
		}
		// 干瘪褶皱
		Put(px, r.X + 6, r.Y + 4, Quill);
		Put(px, r.X + 7, r.Y + 5, Quill);
		Put(px, r.X + 3, r.Y + 7, Bark);
		Fill(px, r.X + 4, r.Y + 7, 6, 1, Wood);
		Put(px, r.X + 10, r.Y + 7, Bark);
		// 束绳颈部 + 黄铜扣眼
		Put(px, r.X + 3, r.Y + 8, Bark);
		Fill(px, r.X + 4, r.Y + 8, 6, 1, Amber);
		Fill(px, r.X + 6, r.Y + 8, 2, 1, Honey);
		Put(px, r.X + 10, r.Y + 8, Bark);
		Put(px, r.X + 3, r.Y + 9, Bark);
		Fill(px, r.X + 4, r.Y + 9, 6, 1, Amber);
		Fill(px, r.X + 6, r.Y + 9, 2, 1, Honey);
		Put(px, r.X + 10, r.Y + 9, Bark);
		// 倒扣敞口下摆
		Put(px, r.X + 2, r.Y + 10, Bark);
		Put(px, r.X + 3, r.Y + 10, Timber);
		Fill(px, r.X + 4, r.Y + 10, 6, 1, Quill);
		Put(px, r.X + 10, r.Y + 10, Timber);
		Put(px, r.X + 11, r.Y + 10, Bark);
		Put(px, r.X + 2, r.Y + 11, Bark);
		Fill(px, r.X + 3, r.Y + 11, 2, 1, Seam);
		Fill(px, r.X + 5, r.Y + 11, 4, 1, Quill);
		Fill(px, r.X + 9, r.Y + 11, 2, 1, Seam);
		Put(px, r.X + 11, r.Y + 11, Bark);
		Fill(px, r.X + 2, r.Y + 12, 3, 1, Bark);
		Fill(px, r.X + 5, r.Y + 12, 4, 1, Quill);
		Fill(px, r.X + 9, r.Y + 12, 3, 1, Bark);
	}

	private static void PaintWoodChip(Color[] px, Rectangle r)
	{
		Fill(px, r.X + 1, r.Y + 1, 4, 3, Bark);
		Fill(px, r.X + 2, r.Y + 2, 2, 2, Sapling);
	}
}
