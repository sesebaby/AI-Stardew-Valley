using System;
using System.Collections.Generic;
using AISV.Core.Dialogue;
using AISV.Core.Romance;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Outings;

/// <summary>
/// v0.8.0 三幕式正式约会与反向求婚电影级世界/HUD 渲染器：
/// 1) 0.35s 平滑 8% 上下电影遮幅黑边与轻柔镜头中心偏移；
/// 2) 固定 60 槽位值类型粒子池（五大地点的萤火/花瓣/星尘/海光，稳态零堆分配）；
/// 3) 静态像素图集临时布景道具（含海边日落 4 帧跳动篝火 + 真实 LightSource 生命周期管理）；
/// 4) 0.8s 冷蓝修罗场暗角渐变（JealousUltimatum / DesperatePlea）；
/// 5) 100% 程序化 47 名村民通用单膝下跪献戒叠加层（脚底椭圆投影 + +4px 膝/靴落地锚定 + 举手剪影 + 16x16 美人鱼吊坠与环绕星光）及 1.35x 特写立绘框。
/// </summary>
public sealed class FormalDateRenderer
{
	public const int MaxParticles = 60;
	public const float LetterboxDuration = 0.35f;
	public const float LetterboxRatio = 0.08f;
	public const float ShurabaFadeDuration = 0.8f;
	public const float DefaultCloseupScale = 1.35f;

	private const string CampfireLightId = "AISV_FormalDate_Campfire";
	private const int AtlasW = 128;
	private const int AtlasH = 80;

	private static readonly Rectangle SrcPicnicBlanket = new(0, 0, 36, 24);
	private static readonly Rectangle SrcPicnicBasket = new(36, 0, 16, 14);
	private static readonly Rectangle SrcBilliardsMat = new(52, 0, 36, 20);
	private static readonly Rectangle SrcFizzyGlasses = new(88, 0, 14, 14);
	private static readonly Rectangle SrcHalo = new(102, 0, 16, 16);
	private static readonly Rectangle SrcDriftwoodMat = new(0, 24, 34, 20);
	private static readonly Rectangle SrcCampfireBase = new(34, 24, 18, 14);
	private static readonly Rectangle SrcMuseumPedestal = new(100, 24, 16, 14);
	private static readonly Rectangle SrcIslandMat = new(0, 44, 36, 22);
	private static readonly Rectangle SrcTropicalMugs = new(36, 44, 16, 14);
	private static readonly Rectangle SrcShellChime = new(52, 44, 14, 20);
	private static readonly Rectangle SrcKneelGroundCue = new(66, 44, 16, 16);
	private static readonly Rectangle SrcKneelHandCue = new(82, 44, 16, 14);
	private static readonly Rectangle SrcSoftPetal = new(98, 44, 10, 10);

	private static readonly Color LetterboxInk = new(10, 12, 18);
	private static readonly Color LetterboxTrimWarm = new(224, 198, 152);
	private static readonly Color LetterboxTrimCold = new(206, 118, 92);
	private static readonly Color CampfireLightSubtract = new(0, 62, 128);

	private struct Particle
	{
		public bool Active;
		public int Sequence;
		public float BaseX;
		public float BaseY;
		public Vector2 Pos;
		public float Vx;
		public float Vy;
		public float Amp;
		public float Freq;
		public float Phase;
		public float Age;
		public float Life;
		public float Size;
		public byte Variant;
	}

	private readonly Particle[] _particles = new Particle[MaxParticles];
	private readonly Random _rng = new();

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;

	private GameLocation? _activeLocation;
	private GameLocation? _lightLocation;
	private string? _expectedLocationName;
	private bool _hasEnteredVenue;
	private float _elapsed;
	private float _spawnAccum;
	private float _letterboxProgress;
	private bool _closing;

	private float _shurabaIntensity;
	private float _shurabaStartIntensity;
	private float _shurabaTarget;
	private float _shurabaElapsed;
	private Vector2 _cameraNudge;
	private int _particleSeq;

	public bool IsActive { get; private set; }
	public FormalVenueId Venue { get; private set; }
	public string PartnerNpcName { get; private set; } = "";
	public Vector2 AnchorWorldPos { get; private set; }
	public bool IsKneeling { get; private set; }
	public ProposalBranch ShurabaBranch { get; private set; } = ProposalBranch.Sweet;
	public float LetterboxProgress => _letterboxProgress;
	public float ShurabaIntensity => _shurabaIntensity;
	public Vector2 CurrentCameraNudge => _cameraNudge;

	public int ActiveParticleCount
	{
		get
		{
			int count = 0;
			for (int i = 0; i < MaxParticles; i++)
			{
				if (_particles[i].Active) count++;
			}
			return count;
		}
	}

	/// <summary>进入正式约会电影演出态：平滑展开 8% 遮幅黑边、点亮场景粒子并同步海边篝火光源。</summary>
	public void BeginDate(FormalVenueId venue, string? npcName = null, Vector2? anchorWorldPos = null)
	{
		Venue = venue;
		PartnerNpcName = (npcName ?? "").Trim();
		IsActive = true;
		_closing = false;
		_elapsed = 0f;
		_spawnAccum = 0f;
		_shurabaIntensity = 0f;
		_shurabaStartIntensity = 0f;
		_shurabaTarget = 0f;
		_shurabaElapsed = 0f;
		ShurabaBranch = ProposalBranch.Sweet;
		IsKneeling = false;
		_cameraNudge = Vector2.Zero;
		_activeLocation = null;
		_expectedLocationName = FormalDateRules.VenueLocationId(venue);
		_hasEnteredVenue = false;

		AnchorWorldPos = anchorWorldPos ?? ResolveDefaultAnchor(PartnerNpcName);
		Array.Clear(_particles, 0, MaxParticles);
		SeedInitialParticles(16);

		RemoveCampfireLight();
		SyncLocation();
	}

	public void SetAnchor(Vector2 anchorWorldPos)
	{
		AnchorWorldPos = anchorWorldPos;
		if (IsActive && _hasEnteredVenue && Venue == FormalVenueId.BeachSunset) SyncCampfireLight();
	}

	/// <summary>同步当前场景是否已进入目标约会地点；在异步传送完成前不会误触发清场，进入后立即补齐光源。</summary>
	public void SyncLocation()
	{
		if (!IsActive && _letterboxProgress <= 0f) return;
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			if (_hasEnteredVenue) Clear();
			return;
		}

		bool atVenue = !string.IsNullOrEmpty(_expectedLocationName)
			&& string.Equals(Game1.currentLocation.NameOrUniqueName, _expectedLocationName, StringComparison.OrdinalIgnoreCase);

		if (!_hasEnteredVenue)
		{
			if (!atVenue) return;
			_hasEnteredVenue = true;
			_activeLocation = Game1.currentLocation;
			if (IsActive && !_closing && Venue == FormalVenueId.BeachSunset) SyncCampfireLight();
			return;
		}

		if (!atVenue || (_activeLocation != null && _activeLocation != Game1.currentLocation))
		{
			Clear();
		}
	}

	/// <summary>切换或解除伴侣单膝下跪求婚动作叠加层。</summary>
	public void SetKneeling(bool isKneeling, string? npcName = null)
	{
		IsKneeling = isKneeling;
		if (!string.IsNullOrWhiteSpace(npcName)) PartnerNpcName = npcName.Trim();
	}

	/// <summary>在 0.8s 内平滑切换修罗场冷蓝暗角渐变（JealousUltimatum / DesperatePlea）。</summary>
	public void TriggerShurabaTint(ProposalBranch branch)
	{
		ShurabaBranch = branch;
		_shurabaStartIntensity = _shurabaIntensity;
		_shurabaElapsed = 0f;
		_shurabaTarget = branch switch
		{
			ProposalBranch.JealousUltimatum => 1.0f,
			ProposalBranch.DesperatePlea => 0.78f,
			_ => 0.0f
		};
	}

	/// <summary>结束约会电影演出态：立即清理 LightSource，并平滑收起遮幅黑边。</summary>
	public void EndDate(bool immediate = false)
	{
		RemoveCampfireLight();
		IsKneeling = false;
		_hasEnteredVenue = false;
		_shurabaStartIntensity = _shurabaIntensity;
		_shurabaTarget = 0f;
		_shurabaElapsed = 0f;

		if (immediate || !IsActive)
		{
			IsActive = false;
			_closing = false;
			_letterboxProgress = 0f;
			_shurabaIntensity = 0f;
			_cameraNudge = Vector2.Zero;
			_activeLocation = null;
			_expectedLocationName = null;
			Array.Clear(_particles, 0, MaxParticles);
			return;
		}
		_closing = true;
	}

	/// <summary>强制重置全部状态（回标题/切图时调用）。</summary>
	public void Clear() => EndDate(immediate: true);

	/// <summary>按帧推进遮幅、冷蓝渐变、镜头聚焦偏置、粒子池与篝火光源（稳态零堆分配）。</summary>
	public void Update(float dtSeconds)
	{
		if (!IsActive && _letterboxProgress <= 0f) return;
		if (!Context.IsWorldReady) { Clear(); return; }

		if (!_closing)
		{
			SyncLocation();
			if ((!IsActive && _letterboxProgress <= 0f) || !_hasEnteredVenue) return;
		}
		else if (Game1.currentLocation == null)
		{
			Clear();
			return;
		}

		float dt = Math.Clamp(dtSeconds, 0f, 0.1f);
		if (dt <= 0f || Game1.paused) return;

		_elapsed += dt;
		if (_closing)
		{
			_letterboxProgress = Math.Max(0f, _letterboxProgress - dt / LetterboxDuration);
			if (_letterboxProgress <= 0f)
			{
				IsActive = false;
				_closing = false;
				_shurabaIntensity = 0f;
				_cameraNudge = Vector2.Zero;
				_activeLocation = null;
				_expectedLocationName = null;
				_hasEnteredVenue = false;
				Array.Clear(_particles, 0, MaxParticles);
				RemoveCampfireLight();
				return;
			}
		}
		else if (IsActive)
		{
			_letterboxProgress = Math.Min(1f, _letterboxProgress + dt / LetterboxDuration);
		}

		if (MathF.Abs(_shurabaIntensity - _shurabaTarget) > 0.0005f)
		{
			_shurabaElapsed = Math.Min(ShurabaFadeDuration, _shurabaElapsed + dt);
			_shurabaIntensity = MathHelper.Lerp(_shurabaStartIntensity, _shurabaTarget, SmoothStep(_shurabaElapsed / ShurabaFadeDuration));
		}
		else
		{
			_shurabaIntensity = _shurabaTarget;
		}

		UpdateCameraNudge(dt);
		UpdateParticles(dt);

		if (IsActive && !_closing)
		{
			float spawnInterval = Venue == FormalVenueId.WoodsPicnic ? 0.14f : 0.16f;
			_spawnAccum += dt;
			while (_spawnAccum >= spawnInterval)
			{
				_spawnAccum -= spawnInterval;
				SpawnOneAmbientParticle();
			}
			if (Venue == FormalVenueId.BeachSunset) SyncCampfireLight();
		}
	}

	/// <summary>世界坐标系总入口：绘制约会布景道具、60 槽粒子与 47 名村民通用单膝下跪叠加层。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || (!IsActive && _letterboxProgress <= 0f)
			|| !Context.IsWorldReady || Game1.currentLocation == null
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (!_hasEnteredVenue || (_activeLocation != null && _activeLocation != Game1.currentLocation)) return;

		DrawWorldProps(b);
		DrawParticles(b);

		if (IsKneeling && !string.IsNullOrEmpty(PartnerNpcName))
		{
			NPC? partner = Game1.currentLocation.getCharacterFromName(PartnerNpcName);
			if (partner != null) DrawProceduralKneelOverlay(b, partner, _elapsed);
		}
	}

	/// <summary>绘制五大正式约会地点的临时像素布景道具（layerDepth 严格 <= 0.0024f，低于角色脚底层深）。</summary>
	public void DrawWorldProps(SpriteBatch b)
	{
		if (b == null || !IsActive || !_hasEnteredVenue || Game1.staminaRect == null || Game1.staminaRect.IsDisposed) return;

		Vector2 center = AnchorWorldPos + new Vector2(0f, 10f);
		Vector2 screenProbe = Game1.GlobalToLocal(Game1.viewport, center);
		if (screenProbe.X < -220f || screenProbe.Y < -220f
			|| screenProbe.X > Game1.viewport.Width + 220f || screenProbe.Y > Game1.viewport.Height + 220f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Texture2D px = Game1.staminaRect;
		const float floorDepth = 0.0020f;
		const float propDepth = 0.0023f;

		switch (Venue)
		{
			case FormalVenueId.WoodsPicnic:
				DrawWorldTex(b, atlas, SrcPicnicBlanket, center - new Vector2(SrcPicnicBlanket.Width * 1.25f, SrcPicnicBlanket.Height * 1.25f), 2.5f, SpriteEffects.None, floorDepth);
				DrawWorldTex(b, atlas, SrcPicnicBasket, center + new Vector2(-18f, -14f), 2.4f, SpriteEffects.None, propDepth);
				break;

			case FormalVenueId.SaloonBilliards:
			{
				float glowPulse = 0.20f + 0.06f * MathF.Sin(_elapsed * 3.0f);
				DrawWorldTex(b, atlas, SrcHalo, center - new Vector2(40f, 34f), 5.0f, SpriteEffects.None, 0.0018f, new Color(78, 224, 146) * glowPulse);
				DrawWorldTex(b, atlas, SrcBilliardsMat, center - new Vector2(SrcBilliardsMat.Width * 1.25f, SrcBilliardsMat.Height * 1.25f), 2.5f, SpriteEffects.None, floorDepth);
				DrawWorldTex(b, atlas, SrcFizzyGlasses, center + new Vector2(22f, -18f), 2.2f, SpriteEffects.None, propDepth);
				break;
			}
			case FormalVenueId.BeachSunset:
			{
				DrawWorldTex(b, atlas, SrcDriftwoodMat, center - new Vector2(SrcDriftwoodMat.Width * 1.25f, SrcDriftwoodMat.Height * 1.15f), 2.5f, SpriteEffects.None, floorDepth);
				Vector2 fireAnchor = center + new Vector2(0f, -24f);
				float firePulse = 0.32f + 0.09f * MathF.Sin(_elapsed * 7.8f);
				DrawWorldTex(b, atlas, SrcHalo, fireAnchor - new Vector2(36f, 34f), 4.5f, SpriteEffects.None, 0.0019f, new Color(255, 168, 64) * firePulse);
				DrawWorldTex(b, atlas, SrcCampfireBase, fireAnchor - new Vector2(SrcCampfireBase.Width * 1.25f, SrcCampfireBase.Height * 0.9f), 2.5f, SpriteEffects.None, 0.0021f);

				int frame = (int)(_elapsed * 9.0f) & 3;
				if (Game1.mouseCursors != null && !Game1.mouseCursors.IsDisposed)
				{
					DrawWorldTex(b, Game1.mouseCursors, new Rectangle(276 + frame * 12, 1985, 12, 11), fireAnchor - new Vector2(18f, 34f), 3.0f, SpriteEffects.None, propDepth);
				}
				else
				{
					DrawWorldTex(b, atlas, new Rectangle(52 + frame * 12, 24, 12, 12), fireAnchor - new Vector2(16f, 32f), 2.6f, SpriteEffects.None, propDepth);
				}
				break;
			}
			case FormalVenueId.RainyMuseum:
			{
				float beamPulse = 0.18f + 0.04f * MathF.Sin(_elapsed * 2.2f);
				Color beamGold = new Color(255, 224, 134) * beamPulse;
				for (int band = 0; band < 6; band++)
				{
					int w = 34 + band * 12;
					int yOff = -96 + band * 18;
					int xOff = -w / 2 + (band - 3) * 4;
					DrawWorldRect(b, px, new Rectangle((int)center.X + xOff, (int)center.Y + yOff, w, 18), beamGold * (1f - band * 0.08f), 0.0019f);
				}
				DrawWorldTex(b, atlas, SrcHalo, center - new Vector2(36f, 26f), 4.5f, SpriteEffects.None, floorDepth, new Color(255, 214, 112) * 0.26f);
				DrawWorldTex(b, atlas, SrcMuseumPedestal, center - new Vector2(SrcMuseumPedestal.Width * 1.3f, SrcMuseumPedestal.Height * 1.1f), 2.6f, SpriteEffects.None, propDepth);
				break;
			}
			case FormalVenueId.IslandGetaway:
			{
				DrawWorldTex(b, atlas, SrcIslandMat, center - new Vector2(SrcIslandMat.Width * 1.25f, SrcIslandMat.Height * 1.2f), 2.5f, SpriteEffects.None, floorDepth);
				DrawWorldTex(b, atlas, SrcTropicalMugs, center + new Vector2(-24f, -14f), 2.3f, SpriteEffects.None, propDepth);
				float sway = MathF.Sin(_elapsed * 2.6f) * 3.0f;
				DrawWorldTex(b, atlas, SrcShellChime, center + new Vector2(26f + sway, -44f), 2.4f, SpriteEffects.None, propDepth + 0.0001f);
				break;
			}
		}
	}

	/// <summary>100% 程序化 47 名村民通用单膝下跪叠加层。</summary>
	public void DrawProceduralKneelOverlay(SpriteBatch b, NPC? npc) => DrawProceduralKneelOverlay(b, npc, _elapsed);

	public void DrawProceduralKneelOverlay(SpriteBatch b, NPC? npc, double timeSeconds)
	{
		if (b == null || npc == null || !Context.IsWorldReady || Game1.currentLocation == null
			|| (npc.currentLocation != null && npc.currentLocation != Game1.currentLocation)
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Texture2D px = Game1.staminaRect;
		float t = (float)timeSeconds;

		int spriteW = npc.Sprite != null && npc.Sprite.SpriteWidth > 0 ? npc.Sprite.SpriteWidth : 16;
		int spriteH = npc.Sprite != null && npc.Sprite.SpriteHeight > 0 ? npc.Sprite.SpriteHeight : 32;
		float centerX = npc.Position.X + spriteW * 2f;
		float footY = npc.Position.Y + 64f;
		float farmerX = Game1.player != null ? Game1.player.Position.X + 32f : centerX + 64f;
		bool faceRight = farmerX >= centerX;
		float dirSign = faceRight ? 1f : -1f;

		Vector2 screenProbe = Game1.GlobalToLocal(Game1.viewport, new Vector2(centerX, footY));
		if (screenProbe.X < -128f || screenProbe.Y < -128f
			|| screenProbe.X > Game1.viewport.Width + 128f || screenProbe.Y > Game1.viewport.Height + 128f)
		{
			return;
		}

		float npcDepth = Math.Clamp(npc.StandingPixel.Y / 10000f, 0.004f, 0.98f);

		// 1) 膝下椭圆阴影 + +4px 靴底/下摆落地锚定（阴影排在 NPC 身后）
		if (Game1.shadowTexture != null && !Game1.shadowTexture.IsDisposed)
		{
			Vector2 shadowPos = Game1.GlobalToLocal(Game1.viewport, new Vector2(centerX + dirSign * 7f, footY + 2f));
			b.Draw(Game1.shadowTexture, new Vector2(MathF.Round(shadowPos.X), MathF.Round(shadowPos.Y)),
				Game1.shadowTexture.Bounds, Color.White * 0.72f, 0f,
				new Vector2(Game1.shadowTexture.Width * 0.5f, Game1.shadowTexture.Height * 0.5f),
				new Vector2(4.4f, 3.2f), SpriteEffects.None, Math.Max(0.0026f, npcDepth - 0.0002f));
		}

		if (npc.Sprite?.Texture is { IsDisposed: false } npcTex)
		{
			int frameIdx = Math.Max(0, npc.Sprite.CurrentFrame);
			int cols = Math.Max(1, npcTex.Width / spriteW);
			int srcX = (frameIdx % cols) * spriteW;
			int srcY = (frameIdx / cols) * spriteH + Math.Max(0, spriteH - 6);
			if (srcX + spriteW <= npcTex.Width && srcY + 6 <= npcTex.Height)
			{
				Vector2 lowerWorld = new(npc.Position.X + dirSign * 4f, footY - 20f);
				DrawWorldTex(b, npcTex, new Rectangle(srcX, srcY, spriteW, 6), lowerWorld, 4f, SpriteEffects.None, npcDepth - 0.0001f, new Color(255, 240, 210) * 0.92f);
			}
		}

		SpriteEffects flip = faceRight ? SpriteEffects.None : SpriteEffects.FlipHorizontally;
		DrawWorldTex(b, atlas, SrcKneelGroundCue, new Vector2(centerX + dirSign * 6f - SrcKneelGroundCue.Width * 1.4f, footY - 18f), 2.8f, flip, npcDepth - 0.00005f);

		// 2) 朝向农夫伸出的单手托举剪影（严格排在 NPC 前方）
		DrawWorldTex(b, atlas, SrcKneelHandCue, new Vector2(centerX + dirSign * 14f - SrcKneelHandCue.Width * 1.1f, footY - 58f), 2.2f, flip, npcDepth + 0.0001f);

		// 3) 掌心上方悬停的 16x16 美人鱼吊坠 ((O)460) + 光晕
		float bob = MathF.Sin(t * 3.4f) * 2.5f;
		Vector2 palmCenter = new(centerX + dirSign * 26f, footY - 76f + bob);
		float haloScale = 2.6f + 0.25f * MathF.Sin(t * 4.5f);
		DrawWorldTex(b, atlas, SrcHalo, palmCenter - new Vector2(SrcHalo.Width * haloScale * 0.5f, SrcHalo.Height * haloScale * 0.5f),
			haloScale, SpriteEffects.None, npcDepth + 0.0002f, new Color(255, 224, 148) * 0.55f);

		if (Game1.objectSpriteSheet != null && !Game1.objectSpriteSheet.IsDisposed)
		{
			Rectangle pendantSrc = Game1.getSourceRectForStandardTileSheet(Game1.objectSpriteSheet, 460, 16, 16);
			Vector2 pendantScreen = Game1.GlobalToLocal(Game1.viewport, palmCenter - new Vector2(16f, 16f));
			b.Draw(Game1.objectSpriteSheet, new Vector2(MathF.Round(pendantScreen.X), MathF.Round(pendantScreen.Y)),
				pendantSrc, Color.White, 0f, Vector2.Zero, 2.0f, SpriteEffects.None, npcDepth + 0.0003f);
		}

		// 4) 环绕吊坠的 6 颗星光微粒（纯栈上循环，零堆分配）
		for (int i = 0; i < 6; i++)
		{
			float ang = t * 2.8f + i * (MathF.PI * 2f / 6f);
			Vector2 starScreen = Game1.GlobalToLocal(Game1.viewport, palmCenter + new Vector2(MathF.Cos(ang) * 20f, MathF.Sin(ang) * 11f));
			int sx = (int)MathF.Round(starScreen.X);
			int sy = (int)MathF.Round(starScreen.Y);
			float twinkle = 0.60f + 0.40f * MathF.Sin(t * 7.5f + i * 1.4f);
			Color moteColor = (i & 1) == 0 ? new Color(255, 242, 164) : new Color(138, 242, 255);
			b.Draw(px, new Rectangle(sx - 3, sy - 1, 6, 2), null, moteColor * twinkle, 0f, Vector2.Zero, SpriteEffects.None, npcDepth + 0.0005f);
			b.Draw(px, new Rectangle(sx - 1, sy - 3, 2, 6), null, moteColor * twinkle, 0f, Vector2.Zero, SpriteEffects.None, npcDepth + 0.0005f);
		}
	}

	/// <summary>HUD 渲染入口：绘制 0.8s 冷蓝修罗场暗角与 8% 上下电影黑边遮幅。</summary>
	public void DrawHud(SpriteBatch b)
	{
		if (b == null || (!IsActive && _letterboxProgress <= 0f) || Game1.staminaRect == null || Game1.staminaRect.IsDisposed) return;

		if (_shurabaIntensity > 0.005f) DrawColdBlueVignette(b, _shurabaIntensity, ShurabaBranch, _elapsed);

		float eased = SmoothStep(_letterboxProgress);
		if (eased <= 0.005f) return;

		int vw = Math.Max(1, Game1.uiViewport.Width);
		int vh = Math.Max(1, Game1.uiViewport.Height);
		int barH = Math.Max(2, (int)MathF.Round(vh * LetterboxRatio * eased));
		Texture2D px = Game1.staminaRect;
		Color barColor = LetterboxInk * (0.94f * eased);
		Color trimColor = (_shurabaIntensity > 0.25f ? LetterboxTrimCold : LetterboxTrimWarm) * (0.26f * eased);

		b.Draw(px, new Rectangle(0, 0, vw, barH), barColor);
		b.Draw(px, new Rectangle(0, barH - 2, vw, 2), trimColor);
		b.Draw(px, new Rectangle(0, vh - barH, vw, barH), barColor);
		b.Draw(px, new Rectangle(0, vh - barH, vw, 2), trimColor);
	}

	/// <summary>使用多层渐变边界条带在屏幕四周绘制戏剧性暖赤暮色修罗场暗角（无贴图分配）。</summary>
	public static void DrawColdBlueVignette(SpriteBatch b, float intensity, ProposalBranch branch = ProposalBranch.JealousUltimatum, float pulseTime = 0f)
	{
		if (b == null || intensity <= 0.005f || Game1.staminaRect == null || Game1.staminaRect.IsDisposed) return;

		float clamped = Math.Clamp(intensity, 0f, 1f);
		float pulse = branch == ProposalBranch.JealousUltimatum
			? 1.0f + 0.08f * MathF.Sin(pulseTime * 3.2f)
			: 1.0f + 0.04f * MathF.Sin(pulseTime * 2.0f);
		float strength = Math.Clamp(clamped * pulse, 0f, 1f);

		int vw = Math.Max(1, Game1.uiViewport.Width);
		int vh = Math.Max(1, Game1.uiViewport.Height);
		Texture2D px = Game1.staminaRect;
		Color wash = branch == ProposalBranch.JealousUltimatum ? new Color(64, 24, 32) : new Color(78, 30, 36);
		Color edgeDeep = branch == ProposalBranch.JealousUltimatum ? new Color(42, 14, 22) : new Color(54, 18, 26);

		b.Draw(px, new Rectangle(0, 0, vw, vh), wash * (0.14f * strength));

		const int bands = 8;
		int edgeW = Math.Max(24, (int)(vw * 0.14f));
		int edgeH = Math.Max(20, (int)(vh * 0.14f));
		for (int i = 0; i < bands; i++)
		{
			float frac = 1f - i / (float)bands;
			Color c = edgeDeep * (frac * frac * 0.11f * strength);
			int bw = Math.Max(4, edgeW * (bands - i) / bands);
			int bh = Math.Max(4, edgeH * (bands - i) / bands);
			b.Draw(px, new Rectangle(0, 0, vw, bh), c);
			b.Draw(px, new Rectangle(0, vh - bh, vw, bh), c);
			b.Draw(px, new Rectangle(0, 0, bw, vh), c);
			b.Draw(px, new Rectangle(vw - bw, 0, bw, vh), c);
		}
	}

	/// <summary>在 HUD 指定位置绘制 1.35x 放大情绪特写立绘框（支持全 47+ 村民立绘与无立绘兜底）。</summary>
	public static void DrawPortraitCloseup(SpriteBatch b, NPC? npc, string? emotion, Rectangle targetBox, float scale = DefaultCloseupScale)
	{
		int tiles = 6;
		Texture2D? sheet = TrySafePortrait(npc);
		if (sheet != null)
		{
			int tileSize = sheet.Width < 128 ? Math.Max(1, Math.Min(sheet.Width, sheet.Height)) : Math.Max(64, sheet.Width / 2);
			tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(sheet.Width, sheet.Height)));
			tiles = Math.Max(1, sheet.Width / tileSize) * Math.Max(1, sheet.Height / tileSize);
		}
		int index = Emotion.PortraitIndex(Emotion.PortraitCommandFor(npc?.Name ?? "", emotion, tiles));
		DrawPortraitCloseup(b, npc, index, targetBox, scale);
	}

	/// <summary>在 HUD 指定位置绘制 1.35x 放大情绪特写立绘框。</summary>
	public static void DrawPortraitCloseup(SpriteBatch b, NPC? npc, int emotionIndex, Rectangle targetBox, float scale = DefaultCloseupScale)
	{
		if (b == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed || targetBox.Width <= 0 || targetBox.Height <= 0) return;

		float s = scale > 0.05f ? scale : DefaultCloseupScale;
		int boxW = Math.Max(24, (int)MathF.Round(targetBox.Width * s));
		int boxH = Math.Max(24, (int)MathF.Round(targetBox.Height * s));
		Rectangle box = new(targetBox.Center.X - boxW / 2, targetBox.Center.Y - boxH / 2, boxW, boxH);

		Texture2D px = Game1.staminaRect;
		b.Draw(px, new Rectangle(box.X + 4, box.Y + 5, box.Width, box.Height), new Color(36, 20, 12, 120));
		b.Draw(px, box, new Color(82, 42, 20));
		b.Draw(px, new Rectangle(box.X + 3, box.Y + 3, box.Width - 6, box.Height - 6), new Color(232, 190, 92));
		b.Draw(px, new Rectangle(box.X + 5, box.Y + 5, box.Width - 10, box.Height - 10), new Color(255, 241, 206));

		Rectangle inner = new(box.X + 9, box.Y + 9, Math.Max(8, box.Width - 18), Math.Max(8, box.Height - 18));
		b.Draw(px, inner, new Color(52, 34, 24));

		Texture2D? portrait = TrySafePortrait(npc);
		if (portrait != null)
		{
			int tileSize = portrait.Width < 128 ? Math.Max(1, Math.Min(portrait.Width, portrait.Height)) : Math.Max(64, portrait.Width / 2);
			tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(portrait.Width, portrait.Height)));
			int cols = Math.Max(1, portrait.Width / tileSize);
			int tiles = Math.Max(1, cols * Math.Max(1, portrait.Height / tileSize));
			int idx = Math.Clamp(emotionIndex, 0, tiles - 1);
			b.Draw(portrait, inner, new Rectangle((idx % cols) * tileSize, (idx / cols) * tileSize, tileSize, tileSize), Color.White);

			if (idx == 4) b.Draw(px, new Rectangle(inner.X, inner.Bottom - 8, inner.Width, 8), new Color(255, 134, 166) * 0.28f);
			else if (idx == 1) b.Draw(px, new Rectangle(inner.X, inner.Y, inner.Width, 6), new Color(255, 228, 128) * 0.22f);
		}
		else if (npc?.Sprite?.Texture is { IsDisposed: false } spriteTex)
		{
			int sw = npc.Sprite.SpriteWidth > 0 ? npc.Sprite.SpriteWidth : 16;
			int sh = npc.Sprite.SpriteHeight > 0 ? npc.Sprite.SpriteHeight : 32;
			Rectangle src = new(0, 0, Math.Min(sw, spriteTex.Width), Math.Min(sh, spriteTex.Height));
			int drawW = Math.Max(16, inner.Height * src.Width / Math.Max(1, src.Height));
			b.Draw(spriteTex, new Rectangle(inner.Center.X - drawW / 2, inner.Y, drawW, inner.Height), src, Color.White);
		}
	}

	private static Texture2D? TrySafePortrait(NPC? npc)
	{
		if (npc == null) return null;
		try { return npc.Portrait is { IsDisposed: false } p && p.Width > 0 && p.Height > 0 ? p : null; }
		catch { return null; }
	}

	private Vector2 ResolveDefaultAnchor(string npcName)
	{
		if (!Context.IsWorldReady || Game1.player == null) return Vector2.Zero;
		Vector2 playerCenter = Game1.player.Position + new Vector2(32f, 32f);
		NPC? npc = !string.IsNullOrEmpty(npcName) ? Game1.currentLocation?.getCharacterFromName(npcName) : null;
		return npc != null ? (playerCenter + npc.Position + new Vector2(32f, 32f)) * 0.5f : playerCenter + new Vector2(48f, 0f);
	}

	private void SyncCampfireLight()
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null || Game1.currentLightSources == null) return;
		GameLocation loc = Game1.currentLocation;
		if (_lightLocation != null && _lightLocation != loc) RemoveCampfireLight();

		Vector2 campfirePos = AnchorWorldPos + new Vector2(0f, -14f);
		float flicker = 2.75f + 0.25f * MathF.Sin(_elapsed * 8.2f) + 0.12f * MathF.Cos(_elapsed * 14.7f);

		if (!Game1.currentLightSources.TryGetValue(CampfireLightId, out LightSource? light) || light == null)
		{
			Game1.currentLightSources[CampfireLightId] = new LightSource(
				CampfireLightId, LightSource.lantern, campfirePos, flicker, CampfireLightSubtract, LightSource.LightContext.None, 0L, loc.NameOrUniqueName);
		}
		else
		{
			light.position.Value = campfirePos;
			light.radius.Value = flicker;
			light.onlyLocation.Value = loc.NameOrUniqueName;
		}
		_lightLocation = loc;
	}

	private void RemoveCampfireLight()
	{
		try { Game1.currentLightSources?.Remove(CampfireLightId); } catch { }
		_lightLocation = null;
	}

	private void UpdateCameraNudge(float dt)
	{
		if (!IsActive || _closing || Game1.player == null)
		{
			_cameraNudge = Vector2.Lerp(_cameraNudge, Vector2.Zero, Math.Clamp(dt * 6f, 0f, 1f));
			return;
		}
		Vector2 focus = AnchorWorldPos;
		if (!string.IsNullOrEmpty(PartnerNpcName))
		{
			NPC? partner = Game1.currentLocation?.getCharacterFromName(PartnerNpcName);
			if (partner != null) focus = ((Game1.player.Position + partner.Position) * 0.5f) + new Vector2(32f, 16f);
		}
		Vector2 delta = focus - (Game1.player.Position + new Vector2(32f, 32f));
		float len = delta.Length();
		if (len > 28f) delta *= 28f / len;
		_cameraNudge = Vector2.Lerp(_cameraNudge, delta, Math.Clamp(dt * 4.5f, 0f, 1f));
	}

	private void SeedInitialParticles(int count)
	{
		int n = Math.Clamp(count, 1, MaxParticles);
		for (int i = 0; i < n; i++) SpawnOneAmbientParticle(prewarmAge: true);
	}

	private void SpawnOneAmbientParticle(bool prewarmAge = false)
	{
		Vector2 origin = AnchorWorldPos + new Vector2(((float)_rng.NextDouble() * 2f - 1f) * 240f, ((float)_rng.NextDouble() * 2f - 1f) * 160f);
		float vx = 0f, vy = -16f, amp = 10f, freq = 2.6f;
		float life = 2.4f + (float)_rng.NextDouble() * 1.4f;
		float size = 0.85f + (float)_rng.NextDouble() * 0.45f;

		switch (Venue)
		{
			case FormalVenueId.WoodsPicnic:
				origin.Y = AnchorWorldPos.Y - 140f + (float)_rng.NextDouble() * 120f;
				vx = 8f + (float)_rng.NextDouble() * 10f;
				vy = 14f + (float)_rng.NextDouble() * 14f;
				amp = 14f + (float)_rng.NextDouble() * 10f;
				freq = 2.0f + (float)_rng.NextDouble() * 1.2f;
				life = 3.0f + (float)_rng.NextDouble() * 1.6f;
				break;
			case FormalVenueId.BeachSunset:
				vx = ((float)_rng.NextDouble() * 2f - 1f) * 8f;
				vy = -12f - (float)_rng.NextDouble() * 14f;
				amp = 10f + (float)_rng.NextDouble() * 8f;
				freq = 2.8f + (float)_rng.NextDouble() * 1.5f;
				break;
			case FormalVenueId.SaloonBilliards:
				origin.Y = AnchorWorldPos.Y + 30f - (float)_rng.NextDouble() * 90f;
				vx = ((float)_rng.NextDouble() * 2f - 1f) * 6f;
				vy = -18f - (float)_rng.NextDouble() * 14f;
				amp = 6f + (float)_rng.NextDouble() * 6f;
				freq = 3.2f + (float)_rng.NextDouble() * 1.4f;
				life = 1.9f + (float)_rng.NextDouble() * 1.1f;
				break;
			case FormalVenueId.RainyMuseum:
				origin.Y = AnchorWorldPos.Y - 120f + (float)_rng.NextDouble() * 100f;
				vx = 12f + (float)_rng.NextDouble() * 10f;
				vy = 13f + (float)_rng.NextDouble() * 11f;
				amp = 5f + (float)_rng.NextDouble() * 5f;
				freq = 2.4f + (float)_rng.NextDouble() * 1.0f;
				break;
			case FormalVenueId.IslandGetaway:
				vx = ((float)_rng.NextDouble() * 2f - 1f) * 9f;
				vy = -14f - (float)_rng.NextDouble() * 15f;
				amp = 9f + (float)_rng.NextDouble() * 8f;
				freq = 3.0f + (float)_rng.NextDouble() * 1.6f;
				break;
		}

		InsertParticle(new Particle
		{
			Active = true,
			BaseX = origin.X,
			BaseY = origin.Y,
			Pos = origin,
			Vx = vx,
			Vy = vy,
			Amp = amp,
			Freq = freq,
			Phase = (float)(_rng.NextDouble() * MathF.PI * 2f),
			Age = prewarmAge ? (float)_rng.NextDouble() * life * 0.65f : 0f,
			Life = life,
			Size = size,
			Variant = (byte)_rng.Next(0, 3)
		});
	}

	private void UpdateParticles(float dt)
	{
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!_particles[i].Active) continue;
			ref Particle p = ref _particles[i];
			p.Age += dt;
			if (p.Age >= p.Life || p.Life <= 0f) { p.Active = false; continue; }
			p.BaseX += p.Vx * dt;
			p.BaseY += p.Vy * dt;
			p.Pos.X = p.BaseX + MathF.Sin(p.Age * p.Freq + p.Phase) * p.Amp;
			p.Pos.Y = p.BaseY;
		}
	}

	private void DrawParticles(SpriteBatch b)
	{
		Span<int> order = stackalloc int[MaxParticles];
		int count = 0;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (_particles[i].Active && _particles[i].Life > 0f) order[count++] = i;
		}
		if (count == 0) return;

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

		Texture2D px = Game1.staminaRect;
		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		float fadeEnvelope = _closing ? SmoothStep(_letterboxProgress) : 1f;

		for (int n = 0; n < count; n++)
		{
			ref Particle p = ref _particles[order[n]];
			float t = Math.Clamp(p.Age / p.Life, 0f, 1f);
			float env = t < 0.15f ? t / 0.15f : MathF.Pow(1f - (t - 0.15f) / 0.85f, 1.25f);
			float alpha = Math.Clamp(env * (0.76f + 0.24f * MathF.Sin(p.Age * 8.0f + p.Phase)) * fadeEnvelope, 0f, 1f);
			if (alpha <= 0.01f) continue;

			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, p.Pos);
			if (screen.X < -32f || screen.Y < -32f || screen.X > Game1.viewport.Width + 32f || screen.Y > Game1.viewport.Height + 32f) continue;

			int cx = (int)MathF.Round(screen.X);
			int cy = (int)MathF.Round(screen.Y);
			ResolveParticleColors(Venue, p.Variant, out Color outer, out Color core);

			if (Venue == FormalVenueId.WoodsPicnic)
			{
				b.Draw(atlas, new Vector2(cx, cy), SrcSoftPetal, outer * (alpha * 0.92f),
					MathF.Sin(p.Age * 2.8f + p.Phase) * 0.55f, new Vector2(SrcSoftPetal.Width * 0.5f, SrcSoftPetal.Height * 0.5f),
					1.35f * p.Size, SpriteEffects.None, 0.985f);
			}
			else
			{
				int arm = Math.Max(3, (int)MathF.Round(5f * p.Size));
				b.Draw(px, new Rectangle(cx - arm - 1, cy - 1, (arm + 1) * 2, 2), null, outer * (alpha * 0.45f), 0f, Vector2.Zero, SpriteEffects.None, 0.984f);
				b.Draw(px, new Rectangle(cx - 1, cy - arm - 1, 2, (arm + 1) * 2), null, outer * (alpha * 0.45f), 0f, Vector2.Zero, SpriteEffects.None, 0.984f);
				b.Draw(px, new Rectangle(cx - 3, cy - 3, 6, 6), null, outer * (alpha * 0.85f), 0f, Vector2.Zero, SpriteEffects.None, 0.985f);
				b.Draw(px, new Rectangle(cx - 1, cy - 1, 3, 3), null, core * alpha, 0f, Vector2.Zero, SpriteEffects.None, 0.986f);
			}
		}
	}

	private static void ResolveParticleColors(FormalVenueId venue, byte variant, out Color outer, out Color core)
	{
		switch (venue)
		{
			case FormalVenueId.WoodsPicnic:
				outer = variant == 0 ? new Color(255, 198, 218) : new Color(172, 232, 168);
				core = variant == 0 ? new Color(255, 238, 244) : new Color(230, 252, 224);
				break;
			case FormalVenueId.BeachSunset:
				outer = new Color(255, 206, 82);
				core = new Color(255, 248, 204);
				break;
			case FormalVenueId.SaloonBilliards:
				outer = variant == 0 ? new Color(255, 152, 74) : new Color(255, 204, 108);
				core = new Color(255, 242, 196);
				break;
			case FormalVenueId.RainyMuseum:
				outer = variant == 0 ? new Color(255, 226, 146) : new Color(204, 228, 255);
				core = new Color(255, 252, 236);
				break;
			default:
				outer = variant == 0 ? new Color(102, 234, 246) : new Color(255, 222, 104);
				core = variant == 0 ? new Color(228, 254, 255) : new Color(255, 250, 216);
				break;
		}
	}

	private void InsertParticle(in Particle p)
	{
		int slot = -1, oldestSlot = 0, oldestSeq = int.MaxValue;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!_particles[i].Active) { slot = i; break; }
			if (_particles[i].Sequence < oldestSeq) { oldestSeq = _particles[i].Sequence; oldestSlot = i; }
		}
		if (slot < 0) slot = oldestSlot;
		_particles[slot] = p;
		_particles[slot].Active = true;
		_particles[slot].Sequence = ++_particleSeq;
	}

	private static float SmoothStep(float x)
	{
		float t = Math.Clamp(x, 0f, 1f);
		return t * t * (3f - 2f * t);
	}

	private static void DrawWorldTex(SpriteBatch b, Texture2D tex, Rectangle src, Vector2 worldPos, float scale, SpriteEffects fx, float depth, Color? tint = null)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		b.Draw(tex, new Vector2(MathF.Round(screen.X), MathF.Round(screen.Y)), src, tint ?? Color.White, 0f, Vector2.Zero, scale, fx, depth);
	}

	private static void DrawWorldRect(SpriteBatch b, Texture2D px, Rectangle worldRect, Color color, float depth)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldRect.X, worldRect.Y));
		b.Draw(px, new Rectangle((int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), worldRect.Width, worldRect.Height), null, color, 0f, Vector2.Zero, SpriteEffects.None, depth);
	}

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd)) return _atlas;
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
			['k'] = new Color(46, 26, 18), ['d'] = new Color(92, 52, 28), ['m'] = new Color(152, 96, 52),
			['l'] = new Color(204, 146, 86), ['c'] = new Color(250, 240, 218), ['p'] = new Color(228, 114, 108),
			['r'] = new Color(192, 68, 72), ['w'] = Color.White, ['y'] = new Color(252, 214, 78),
			['o'] = new Color(238, 138, 44), ['a'] = new Color(255, 244, 174), ['s'] = new Color(124, 132, 144),
			['S'] = new Color(176, 184, 196), ['b'] = new Color(74, 176, 224), ['B'] = new Color(162, 238, 250),
			['v'] = new Color(198, 66, 86), ['f'] = new Color(238, 212, 158)
		};

		BuildCheckerBlanket(px, 0, 0, 36, 24, new Color(128, 74, 54), new Color(250, 240, 218), new Color(228, 118, 108));
		Blit(px, 36, 0, pal,
			"....kkkkkkkk....", "...kllllllllk...", "..kdmmdmmmdmdk..", ".kllllllllllllk.",
			".kdmmdmmmdmmmdk.", ".klmlmlmlmlmlmk.", ".kdmmdmmmdmmmdk.", ".kkkkkkkkkkkkkk.",
			"..kwwk....kwwk..", "..kcck....kcck..", "..kppk....kppk..", "...kk......kk...");

		BuildBilliardsMat(px, 52, 0, 36, 20);
		Blit(px, 88, 0, pal,
			".kkkk....kkkk.", ".kwwk....kwwk.", ".kyyk....kppk.", ".kooy....krrk.",
			".kooy....krrk.", "..kk......kk..", "..kk......kk..", ".kddk....kddk.");

		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 16; x++)
			{
				float dx = (x + 0.5f - 8f) / 8f, dy = (y + 0.5f - 8f) / 8f;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				if (dist < 1f) px[y * AtlasW + 102 + x] = Color.White * MathF.Pow(1f - dist, 1.85f);
			}
		}

		BuildCheckerBlanket(px, 0, 24, 34, 20, new Color(84, 58, 40), new Color(214, 186, 142), new Color(188, 152, 108));
		Blit(px, 34, 25, pal,
			".....kdd..ddk.....", "....kmmkddkmmk....", "..kkdkkmmmmkkdkk..", ".kSSskddddddksSSk.",
			"kSssSkmmmmmmkSssSk", "kssskdkkkkkkdksssk", ".kkkSSskkkkSSskkk.", "..kSssSkkkSssSk...", "...kkkkkkkkkkk....");

		Blit(px, 52, 24, pal, ".....oo.....", "....oyyo....", "...oyaaao...", "...oyaaao...", "..ooyaaaoo..", "..rryaaayr..", "..rryyoyyr..", "...rrrorr...");
		Blit(px, 64, 24, pal, "....oo......", "....oyyo....", "....oyaaao..", "...ooyaaao..", "..rryaaaoo..", "..rryaayyr..", "...rryoyrr..", "....rrrr....");
		Blit(px, 76, 24, pal, "......oo....", "....oyyo....", "..oaaayo....", "..oaaayoo...", "..ooyaaayr..", "..ryyaaayr..", "...rroyrr...", "....rrrr....");
		Blit(px, 88, 24, pal, ".....oo.....", "....oyyo....", "...ooyyyo...", "..ooyaaaoo..", "..ryaaaayr..", "..ryyaaayr..", "...rryyrr...", "....rrrr....");

		Blit(px, 100, 24, pal,
			"...kkkkkkkkkk...", "..kyyyyyyyyyyk..", ".kdvvvvvvvvvvdk.", ".kdvvvvvvvvvvdk.",
			"..kyyddddddyyk..", "...kyyyyyyyyk...", "...kddddddddk...", "...kddddddddk...",
			"..kyyyyyyyyyyk..", "..kddddddddddk..", ".kyyyyyyyyyyyyk.", ".kkkkkkkkkkkkkk.");

		BuildCheckerBlanket(px, 0, 44, 36, 22, new Color(86, 58, 38), new Color(246, 214, 148), new Color(92, 206, 214));
		Blit(px, 36, 44, pal,
			"..pp........yy..", ".pppp......yyyy.", "..kk........kk..", ".kBBk......kppk.",
			".kbbk......kppk.", ".kbbk......kook.", ".kcck......kcck.", "..kk........kk..");
		Blit(px, 52, 44, pal,
			".....kkkk.....", "....kllllk....", "...kmmmmmmk...", "...kdkdkdkk...", "...d..d..d....",
			"..kck.kBk.kpk.", "..kwk.kck.kwk.", "...k...k...k..", "...d...d...d..", "..kpk.kwk.kBk.",
			"..kck.kpk.kck.", "...k...k...k..", ".......d......", "......kyk.....", ".......k......");

		Blit(px, 66, 48, pal, "....kkkk.kkkk...", "...kddddkddddk..", "...kmmmmkmmmmk..", "...kkkkkkkkkkk..", "..kkkkkkkkkkkk..");
		Blit(px, 82, 45, pal, ".........kkkk...", "........kffffk..", ".......kffffffk.", "....kkkkfffffk..", "..kkddddkffffk..", ".kddddddkfffk...", "kddddddddkkk....", ".kkkkkkkk.......");
		Blit(px, 98, 45, pal, "...wwww...", "..wwwwww..", ".wwwwwwww.", ".wwwwwwww.", "..wwwwww..", "...wwww...");

		return px;
	}

	private static void BuildCheckerBlanket(Color[] dest, int ox, int oy, int w, int h, Color border, Color light, Color accent)
	{
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				Color c;
				if (y == 0 || y == h - 1 || x == 0 || x == w - 1)
				{
					bool corner = (x == 0 || x == w - 1) && (y == 0 || y == h - 1);
					c = corner ? Color.Transparent : border;
				}
				else if (y == 1 || y == h - 2 || x == 1 || x == w - 2) c = light;
				else c = ((x - 2) / 4 + (y - 2) / 4) % 2 == 0 ? light : accent;
				if (c.A > 0) dest[(oy + y) * AtlasW + ox + x] = c;
			}
		}
	}

	private static void BuildBilliardsMat(Color[] dest, int ox, int oy, int w, int h)
	{
		Color railDark = new(74, 38, 20), railLight = new(132, 74, 38), feltDark = new(26, 106, 62), feltMid = new(40, 148, 86);
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				Color c;
				if (y == 0 || y == h - 1 || x == 0 || x == w - 1)
				{
					bool corner = (x == 0 || x == w - 1) && (y == 0 || y == h - 1);
					c = corner ? Color.Transparent : railDark;
				}
				else if (y <= 2 || y >= h - 3 || x <= 2 || x >= w - 3) c = railLight;
				else if (y == 3 || y == h - 4 || x == 3 || x == w - 4) c = feltDark;
				else c = feltMid;
				if (c.A > 0) dest[(oy + y) * AtlasW + ox + x] = c;
			}
		}
		for (int x = 6; x <= 18; x++) SetPixel(dest, ox, oy, x, 10, new Color(236, 204, 144));
		SetPixel(dest, ox, oy, 20, 10, Color.White);
		SetPixel(dest, ox, oy, 21, 10, Color.White);
		SetPixel(dest, ox, oy, 26, 9, new Color(226, 72, 76));
		SetPixel(dest, ox, oy, 27, 10, new Color(252, 214, 72));
		SetPixel(dest, ox, oy, 26, 11, new Color(226, 72, 76));
	}

	private static void SetPixel(Color[] dest, int ox, int oy, int x, int y, Color c)
	{
		if (x >= 0 && y >= 0 && ox + x < AtlasW && oy + y < AtlasH) dest[(oy + y) * AtlasW + ox + x] = c;
	}

	private static void Blit(Color[] dest, int ox, int oy, Dictionary<char, Color> palette, params string[] rows)
	{
		for (int y = 0; y < rows.Length; y++)
		{
			string row = rows[y];
			for (int x = 0; x < row.Length; x++)
			{
				if (palette.TryGetValue(row[x], out Color c)) dest[(oy + y) * AtlasW + ox + x] = c;
			}
		}
	}
}
