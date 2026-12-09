using System;
using System.Collections.Generic;
using AISV.Core.Store;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Store;

/// <summary>
/// 爆单排队顾客门外视觉条目（轻量值类型，避免每帧堆分配）。
/// </summary>
public readonly record struct OutdoorQueueEntry(
	string NpcName,
	Vector2 WorldPixelPos,
	string WantGroup,
	double PhaseOffset);

/// <summary>
/// 农夫小超市 v0.7.7 高端大单自然语言议价与美食家探店世界视觉渲染器（RenderedWorld）：
/// 1) 4 套世界微表情气泡（皱眉黑线 / 双目金星 / 拍案皇冠 / 识破青筋闪电）与可选大单/美食家皇冠提示；
/// 2) 固定池化（32 槽位值类型 struct）金色品鉴星光十字粒子，稳态零堆分配；
/// 3) 北墙正中护墙板可交互鎏金荣誉木匾（GourmetPlaque）及柔和流光扫过动画；
/// 4) 爆单日门外 3-6 人排队站姿立绘快照与头顶品类愿望云气泡。
/// </summary>
public static class MartBargainVisuals
{
	public const int MaxSparkles = 32;
	public const int MaxOutdoorQueueDraw = 6;

	private const int AtlasW = 128;
	private const int AtlasH = 64;

	private const int PlaqueW = 48;
	private const int PlaqueH = 28;
	private const float PlaqueScale = 2f;

	private static readonly Rectangle SrcFrownLines = new(0, 0, 16, 16);
	private static readonly Rectangle SrcGoldStarEyes = new(16, 0, 16, 16);
	private static readonly Rectangle SrcSlamCrown = new(32, 0, 16, 16);
	private static readonly Rectangle SrcVeinLightning = new(48, 0, 16, 16);
	private static readonly Rectangle SrcCueCrown = new(64, 0, 14, 12);
	private static readonly Rectangle SrcGourmetBadge = new(78, 0, 16, 14);
	private static readonly Rectangle SrcHalo = new(96, 0, 16, 16);
	private static readonly Rectangle SrcFallbackNpc = new(112, 0, 16, 24);
	private static readonly Rectangle SrcPlaque = new(0, 24, PlaqueW, PlaqueH);

	private static readonly Color HaloGold = new(255, 214, 102);
	private static readonly Color HaloWarn = new(236, 78, 92);
	private static readonly Color SparkleOuter = new(255, 208, 76);
	private static readonly Color SparkleOutline = new(102, 54, 12);
	private static readonly Color SparkleMid = new(255, 216, 68);
	private static readonly Color SparkleCore = new(255, 252, 224);
	private static readonly Color PlaqueSheen = new(255, 246, 184);
	private static readonly Color PlaqueGemRuby = new(224, 64, 72);
	private static readonly Color PlaqueGemGold = new(255, 222, 88);

	private struct TastingSparkle
	{
		public bool Active;
		public int Sequence;
		public float BaseX;
		public Vector2 Pos;
		public float Vy;
		public float Amp;
		public float Freq;
		public float Phase;
		public float Age;
		public float Life;
		public float SizeScale;
	}

	private readonly record struct CachedNpcSprite(Texture2D? Tex, int SpriteW, int SpriteH, int CachedDay);

	private static readonly TastingSparkle[] SparklePool = new TastingSparkle[MaxSparkles];
	private static readonly Random SparkleRng = new();
	private static readonly Dictionary<string, CachedNpcSprite> NpcSpriteCache = new(StringComparer.OrdinalIgnoreCase);

	private static Texture2D? _atlas;
	private static GraphicsDevice? _atlasDevice;
	private static Color[]? _atlasPixels;
	private static GameLocation? _sparkleLocation;
	private static int _sparkleSeq;

	/// <summary>当前池中活跃的金色品鉴星光粒子数量（严格不超过 32）。</summary>
	public static int ActiveSparkleCount
	{
		get
		{
			int count = 0;
			for (int i = 0; i < MaxSparkles; i++)
			{
				if (SparklePool[i].Active)
				{
					count++;
				}
			}
			return count;
		}
	}

	/// <summary>
	/// 绘制 NPC 头顶议价微表情（4 套）或可选高端大单/美食家皇冠提示徽章。
	/// 仅在存在活动微表情，或具备高端议价资格/美食家身份时绘制，不遮挡普通顾客。
	/// </summary>
	public static void DrawBargainCueAndEmote(
		SpriteBatch b,
		Vector2 worldPixelPos,
		BargainMicroEmote emote,
		bool isGourmetCritic,
		bool isBargainReady,
		double timeSeconds)
	{
		if (b == null || !Context.IsWorldReady || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (emote == BargainMicroEmote.None && !isGourmetCritic && !isBargainReady)
		{
			return;
		}

		Vector2 screenProbe = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldPixelPos.X + 32f, worldPixelPos.Y - 96f));
		if (screenProbe.X < -96f || screenProbe.Y < -96f
			|| screenProbe.X > Game1.viewport.Width + 96f || screenProbe.Y > Game1.viewport.Height + 96f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		float bob = MathF.Sin((float)(timeSeconds * 3.8 + worldPixelPos.X * 0.04)) * 2.2f;
		float centerX = worldPixelPos.X + 32f;
		float centerY = worldPixelPos.Y - 96f + bob;

		if (emote != BargainMicroEmote.None)
		{
			Rectangle src;
			float scale = 2.25f;
			float jitterX = 0f;
			Color haloTint = HaloGold;
			float haloAlpha = 0.42f;

			switch (emote)
			{
				case BargainMicroEmote.FrownLines:
					src = SrcFrownLines;
					jitterX = MathF.Sin((float)(timeSeconds * 22.0)) * 1.4f;
					haloTint = new Color(180, 140, 110);
					haloAlpha = 0.28f;
					break;
				case BargainMicroEmote.GoldStarEyes:
					src = SrcGoldStarEyes;
					scale = 2.25f + 0.10f * MathF.Sin((float)(timeSeconds * 6.0));
					haloAlpha = 0.46f + 0.14f * MathF.Sin((float)(timeSeconds * 6.0));
					break;
				case BargainMicroEmote.SlamCrown:
					src = SrcSlamCrown;
					scale = 2.25f + 0.18f * MathF.Abs(MathF.Sin((float)(timeSeconds * 4.6)));
					haloAlpha = 0.55f;
					break;
				case BargainMicroEmote.VeinLightning:
					src = SrcVeinLightning;
					jitterX = MathF.Sin((float)(timeSeconds * 32.0)) * 1.8f;
					haloTint = HaloWarn;
					haloAlpha = 0.52f;
					break;
				default:
					return;
			}

			float haloScale = scale * 1.45f;
			Vector2 haloPos = new(
				centerX + jitterX - SrcHalo.Width * haloScale * 0.5f,
				centerY - SrcHalo.Height * haloScale * 0.5f);
			DrawWorldTex(b, atlas, SrcHalo, haloPos, haloScale, SpriteEffects.None, 0.990f, haloTint * haloAlpha);

			Vector2 iconPos = new(
				centerX + jitterX - src.Width * scale * 0.5f,
				centerY - src.Height * scale * 0.5f);
			DrawWorldTex(b, atlas, src, iconPos, scale, SpriteEffects.None, 0.991f);
			return;
		}

		// emote == None 且有议价资格/美食家身份：紧凑金色厨师帽/皇冠提示徽章
		Rectangle cueSrc = isGourmetCritic ? SrcGourmetBadge : SrcCueCrown;
		float pulse = 0.5f + 0.5f * MathF.Sin((float)(timeSeconds * 4.2 + worldPixelPos.X * 0.02));
		float cueScale = 1.85f + 0.14f * pulse;
		float cueHaloScale = 2.3f + 0.25f * pulse;

		Vector2 cueHaloPos = new(
			centerX - SrcHalo.Width * cueHaloScale * 0.5f,
			centerY - SrcHalo.Height * cueHaloScale * 0.5f);
		DrawWorldTex(b, atlas, SrcHalo, cueHaloPos, cueHaloScale, SpriteEffects.None, 0.990f, HaloGold * (0.28f + 0.22f * pulse));

		Vector2 cuePos = new(
			centerX - cueSrc.Width * cueScale * 0.5f,
			centerY - cueSrc.Height * cueScale * 0.5f);
		DrawWorldTex(b, atlas, cueSrc, cuePos, cueScale, SpriteEffects.None, 0.991f, Color.White * (0.90f + 0.10f * pulse));
	}

	/// <summary>在指定世界坐标中心生成固定池化的金色品鉴星光十字粒子（上限 32，零 GC 淘汰最旧粒子）。</summary>
	public static void SpawnTastingSparkles(Vector2 worldCenter, int count = 16)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			return;
		}
		if (_sparkleLocation != Game1.currentLocation)
		{
			Array.Clear(SparklePool, 0, MaxSparkles);
			_sparkleLocation = Game1.currentLocation;
		}

		int spawnCount = Math.Clamp(count, 1, MaxSparkles);
		for (int i = 0; i < spawnCount; i++)
		{
			float jitterX = ((float)SparkleRng.NextDouble() * 2f - 1f) * 30f;
			float jitterY = ((float)SparkleRng.NextDouble() * 2f - 1f) * 18f;
			float startX = worldCenter.X + jitterX;
			float startY = worldCenter.Y + jitterY;
			InsertSparkle(new TastingSparkle
			{
				Active = true,
				BaseX = startX,
				Pos = new Vector2(startX, startY),
				Vy = -22f - (float)SparkleRng.NextDouble() * 20f,
				Amp = 5f + (float)SparkleRng.NextDouble() * 7f,
				Freq = 3.0f + (float)SparkleRng.NextDouble() * 1.8f,
				Phase = (float)(SparkleRng.NextDouble() * MathF.PI * 2f),
				Age = 0f,
				Life = 1.15f + (float)SparkleRng.NextDouble() * 0.50f,
				SizeScale = 0.85f + (float)SparkleRng.NextDouble() * 0.40f
			});
		}
	}

	/// <summary>清空池中所有金色品鉴星光粒子（切图/新一天/回标题时可调用）。</summary>
	public static void ClearSparkles()
	{
		Array.Clear(SparklePool, 0, MaxSparkles);
		_sparkleLocation = null;
	}

	/// <summary>更新并绘制金色品鉴星光十字微粒（栈上排序，稳态零堆分配）。</summary>
	public static void UpdateAndDrawSparkles(SpriteBatch b, float dtSeconds)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			if (_sparkleLocation != null)
			{
				ClearSparkles();
			}
			return;
		}
		if (_sparkleLocation != null && _sparkleLocation != Game1.currentLocation)
		{
			ClearSparkles();
			return;
		}

		if (dtSeconds > 0f && !Game1.paused)
		{
			float step = Math.Min(dtSeconds, 0.1f);
			for (int i = 0; i < MaxSparkles; i++)
			{
				if (!SparklePool[i].Active)
				{
					continue;
				}
				ref TastingSparkle m = ref SparklePool[i];
				m.Age += step;
				if (m.Age >= m.Life || m.Life <= 0f)
				{
					m.Active = false;
					continue;
				}
				m.Pos.Y += m.Vy * step;
				m.Pos.X = m.BaseX + MathF.Sin(m.Age * m.Freq + m.Phase) * m.Amp;
			}
		}

		if (b == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		Span<int> order = stackalloc int[MaxSparkles];
		int count = 0;
		for (int i = 0; i < MaxSparkles; i++)
		{
			if (SparklePool[i].Active && SparklePool[i].Life > 0f && SparklePool[i].Age >= 0f)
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
			float keyY = SparklePool[key].Pos.Y;
			int keySeq = SparklePool[key].Sequence;
			int j = i - 1;
			while (j >= 0)
			{
				int prev = order[j];
				float prevY = SparklePool[prev].Pos.Y;
				if (prevY < keyY || (prevY == keyY && SparklePool[prev].Sequence <= keySeq))
				{
					break;
				}
				order[j + 1] = prev;
				j--;
			}
			order[j + 1] = key;
		}

		Texture2D px = Game1.staminaRect;
		for (int n = 0; n < count; n++)
		{
			ref TastingSparkle m = ref SparklePool[order[n]];
			float t = Math.Clamp(m.Age / m.Life, 0f, 1f);
			float envelope = t < 0.12f
				? t / 0.12f
				: MathF.Pow(1f - (t - 0.12f) / 0.88f, 1.35f);
			float pulse = 0.72f + 0.28f * MathF.Sin(m.Age * 11.0f + m.Phase);
			float alpha = Math.Clamp(envelope * pulse, 0f, 1f);
			if (alpha <= 0.01f)
			{
				continue;
			}

			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, m.Pos);
			if (screen.X < -32f || screen.Y < -32f
				|| screen.X > Game1.viewport.Width + 32f || screen.Y > Game1.viewport.Height + 32f)
			{
				continue;
			}

			int cx = (int)MathF.Round(screen.X);
			int cy = (int)MathF.Round(screen.Y);
			int arm = Math.Max(4, (int)MathF.Round(7f * m.SizeScale * (0.85f + 0.25f * pulse)));
			int thick = Math.Max(2, (int)MathF.Round(2f * m.SizeScale));
			int halfT = thick / 2;

			// 柔和暖金外晕十字
			Color outerC = SparkleOuter * (alpha * 0.26f);
			b.Draw(px, new Rectangle(cx - arm - 2, cy - halfT - 1, (arm + 2) * 2, thick + 2), null, outerC, 0f, Vector2.Zero, SpriteEffects.None, 0.9840f);
			b.Draw(px, new Rectangle(cx - halfT - 1, cy - arm - 2, thick + 2, (arm + 2) * 2), null, outerC, 0f, Vector2.Zero, SpriteEffects.None, 0.9840f);

			// 高对比深琥珀十字描边
			Color outlineC = SparkleOutline * (alpha * 0.78f);
			b.Draw(px, new Rectangle(cx - arm - 1, cy - halfT - 1, (arm + 1) * 2, thick + 2), null, outlineC, 0f, Vector2.Zero, SpriteEffects.None, 0.9845f);
			b.Draw(px, new Rectangle(cx - halfT - 1, cy - arm - 1, thick + 2, (arm + 1) * 2), null, outlineC, 0f, Vector2.Zero, SpriteEffects.None, 0.9845f);

			// 饱和金色四角星十字
			Color midC = SparkleMid * (alpha * 0.96f);
			b.Draw(px, new Rectangle(cx - arm, cy - halfT, arm * 2, thick), null, midC, 0f, Vector2.Zero, SpriteEffects.None, 0.9850f);
			b.Draw(px, new Rectangle(cx - halfT, cy - arm, thick, arm * 2), null, midC, 0f, Vector2.Zero, SpriteEffects.None, 0.9850f);

			// 暖白高光亮核
			int core = Math.Max(2, thick);
			b.Draw(px, new Rectangle(cx - core / 2, cy - core / 2, core, core), null, SparkleCore * alpha, 0f, Vector2.Zero, SpriteEffects.None, 0.9855f);
		}
	}

	/// <summary>
	/// 返回北墙可交互鎏金荣誉木匾的世界坐标矩形（x=336..432, y=176..232）。
	/// 精准锚定在柜台后方第 5-6 列木质护墙板上，上方距蔬菜海报底部留 16px，下方距柜台上沿留 16px，
	/// 完全避开窗户(x=2)、木雕店徽(y=66)、挂墙花盆(x=8)、公告板(x=9-11)与货架顶部。
	/// </summary>
	public static Rectangle GetPlaqueWorldRect(GameLocation shop)
	{
		if (shop == null)
		{
			return Rectangle.Empty;
		}
		int w = (int)(PlaqueW * PlaqueScale);
		int h = (int)(PlaqueH * PlaqueScale);
		int centerX = MartInterior.Counter.X * 64 + 256;
		return new Rectangle(centerX - w / 2, 176, w, h);
	}

	/// <summary>
	/// 在北墙护墙板绘制鎏金荣誉木匾（仅当已获得美食家荣誉木匾时渲染，layerDepth = 0.0260f..0.0265f 严格位于北墙 y=3 0.0256f 前方、y=4 柜台/货架/玩家 0.0320f 后方）。
	/// </summary>
	public static void DrawGoldenPlaque(SpriteBatch b, GameLocation shop, GourmetPlaque? plaque, double timeSeconds)
	{
		if (b == null || shop == null || plaque == null || !Context.IsWorldReady || Game1.currentLocation != shop
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		Rectangle worldRect = GetPlaqueWorldRect(shop);
		if (worldRect.IsEmpty)
		{
			return;
		}

		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldRect.X, worldRect.Y));
		if (screen.X + worldRect.Width < -32f || screen.Y + worldRect.Height < -32f
			|| screen.X > Game1.viewport.Width + 32f || screen.Y > Game1.viewport.Height + 32f)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Texture2D px = Game1.staminaRect;

		// 柔和暖金底晕
		float ambientPulse = 0.14f + 0.05f * MathF.Sin((float)(timeSeconds * 2.4));
		DrawWorldRect(b, px, new Rectangle(worldRect.X - 4, worldRect.Y - 3, worldRect.Width + 8, worldRect.Height + 6), HaloGold * ambientPulse, 0.0260f);

		// 鎏金木匾主体 (layerDepth = 0.0262f)
		DrawWorldTex(b, atlas, SrcPlaque, new Vector2(worldRect.X, worldRect.Y), PlaqueScale, SpriteEffects.None, 0.0262f);

		// 按美食家评分点亮底部荣誉星点（88+ 两星，95+ 红宝石三星）
		int stars = plaque.Score >= 95 ? 3 : plaque.Score >= 88 ? 2 : 1;
		int starStartX = worldRect.X + 46;
		int starY = worldRect.Y + 40;
		for (int i = 0; i < stars; i++)
		{
			Color gem = (i == 1 && stars == 3) ? PlaqueGemRuby : PlaqueGemGold;
			DrawWorldRect(b, px, new Rectangle(starStartX + i * 10, starY, 6, 4), gem, 0.0264f);
		}

		// 周期性柔和鎏金流光扫过特效（严格裁剪在木匾内框内）
		float cycle = (float)(timeSeconds % 3.6);
		if (cycle < 0.85f)
		{
			float p = cycle / 0.85f;
			int innerLeft = worldRect.X + 8;
			int innerRight = worldRect.Right - 14;
			int innerTop = worldRect.Y + 8;
			int innerH = worldRect.Height - 16;
			int sweepX = (int)MathF.Round(MathHelper.Lerp(innerLeft, innerRight, p));
			float fade = MathF.Sin(p * MathF.PI);
			int bandTopH = innerH / 2;

			DrawWorldRect(b, px, new Rectangle(sweepX + 2, innerTop, 6, bandTopH), PlaqueSheen * (0.36f * fade), 0.0265f);
			DrawWorldRect(b, px, new Rectangle(sweepX, innerTop + bandTopH, 6, innerH - bandTopH), PlaqueSheen * (0.28f * fade), 0.0265f);
		}
	}

	/// <summary>
	/// 绘制爆单日门外 3-6 人排队队列与头顶目标商品愿望云气泡（不篡改真实 NPC 状态，稳态零堆分配）。
	/// </summary>
	public static void DrawOutdoorSurgeQueue(
		SpriteBatch b,
		GameLocation farm,
		IReadOnlyList<OutdoorQueueEntry>? queue,
		double timeSeconds)
	{
		if (b == null || farm == null || queue == null || queue.Count == 0
			|| !Context.IsWorldReady || Game1.currentLocation != farm
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		Texture2D? shadowTex = Game1.shadowTexture != null && !Game1.shadowTexture.IsDisposed ? Game1.shadowTexture : null;
		int count = Math.Min(queue.Count, MaxOutdoorQueueDraw);

		float minRowY = float.MaxValue;
		for (int i = 0; i < count; i++)
		{
			if (queue[i].WorldPixelPos.Y < minRowY)
			{
				minRowY = queue[i].WorldPixelPos.Y;
			}
		}

		for (int i = 0; i < count; i++)
		{
			OutdoorQueueEntry entry = queue[i];
			float rowDelta = entry.WorldPixelPos.Y - minRowY;
			bool isFrontRow = rowDelta > 16f;
			// 前排若仅隔 1 格 (64px)，前排头顶气泡 (Y - 90) 会直接挡住后排 NPC 头部；统一拉齐至 oy = 2 间距 (minRowY + 128px) 并错开前后排气泡水平偏移
			Vector2 effectivePos = isFrontRow && rowDelta < 96f
				? new Vector2(entry.WorldPixelPos.X, minRowY + 128f)
				: entry.WorldPixelPos;

			Vector2 screenFeet = Game1.GlobalToLocal(Game1.viewport, effectivePos + new Vector2(32f, 32f));
			if (screenFeet.X < -140f || screenFeet.Y < -180f
				|| screenFeet.X > Game1.viewport.Width + 140f || screenFeet.Y > Game1.viewport.Height + 140f)
			{
				continue;
			}

			float baseLayer = Math.Clamp((effectivePos.Y + 64f) / 10000f, 0.001f, 0.98f);
			float idleBreath = MathF.Sin((float)(timeSeconds * 2.6 + entry.PhaseOffset)) > 0.72f ? -1f : 0f;

			if (shadowTex != null)
			{
				Vector2 shadowScreen = Game1.GlobalToLocal(Game1.viewport, effectivePos + new Vector2(32f, 56f));
				b.Draw(
					shadowTex,
					new Vector2(MathF.Round(shadowScreen.X), MathF.Round(shadowScreen.Y)),
					shadowTex.Bounds,
					Color.White * 0.65f,
					0f,
					new Vector2(shadowTex.Width * 0.5f, shadowTex.Height * 0.5f),
					4f,
					SpriteEffects.None,
					Math.Max(0.0005f, baseLayer - 0.0002f));
			}

			if (TryResolveNpcSprite(entry.NpcName, out Texture2D? npcTex, out int spriteW, out int spriteH) && npcTex != null)
			{
				// 朝正下方第 0 帧：站在农场排队位面朝门外或顺着队列静候
				float drawX = effectivePos.X + (64f - spriteW * 4f) * 0.5f;
				float drawY = effectivePos.Y + 64f - spriteH * 4f + idleBreath;
				Vector2 npcScreen = Game1.GlobalToLocal(Game1.viewport, new Vector2(drawX, drawY));
				b.Draw(
					npcTex,
					new Vector2(MathF.Round(npcScreen.X), MathF.Round(npcScreen.Y)),
					new Rectangle(0, 0, spriteW, spriteH),
					Color.White,
					0f,
					Vector2.Zero,
					4f,
					SpriteEffects.None,
					baseLayer);
			}
			else
			{
				Vector2 fbPos = new(effectivePos.X, effectivePos.Y - 32f + idleBreath);
				DrawWorldTex(b, atlas, SrcFallbackNpc, fbPos, 4f, SpriteEffects.None, baseLayer);
			}

			if (!string.IsNullOrWhiteSpace(entry.WantGroup))
			{
				float bob = MathF.Sin((float)(timeSeconds * 3.4 + entry.PhaseOffset)) * 2.4f;
				float staggerX = isFrontRow ? 12f : -12f;
				Vector2 cloudCenter = new(effectivePos.X + 32f + staggerX, effectivePos.Y - 90f + bob);
				MartDecorRenderer.DrawCategoryCloudBubble(b, cloudCenter, entry.WantGroup, 1.65f, 1f, isStockout: false, 0.986f);
			}
		}
	}

	private static bool TryResolveNpcSprite(string npcName, out Texture2D? tex, out int spriteW, out int spriteH)
	{
		tex = null;
		spriteW = 16;
		spriteH = 32;
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}

		int today = Context.IsWorldReady ? Game1.Date.TotalDays : -1;
		if (NpcSpriteCache.TryGetValue(npcName, out CachedNpcSprite cached) && cached.CachedDay == today)
		{
			if (cached.Tex != null && !cached.Tex.IsDisposed)
			{
				tex = cached.Tex;
				spriteW = cached.SpriteW;
				spriteH = cached.SpriteH;
				return true;
			}
			return false;
		}

		Texture2D? resolved = null;
		int w = 16;
		int h = 32;

		NPC? real = Game1.getCharacterFromName(npcName);
		if (real?.Sprite?.Texture != null && !real.Sprite.Texture.IsDisposed)
		{
			resolved = real.Sprite.Texture;
			w = real.Sprite.SpriteWidth > 0 ? real.Sprite.SpriteWidth : 16;
			h = real.Sprite.SpriteHeight > 0 ? real.Sprite.SpriteHeight : 32;
		}
		else
		{
			try
			{
				resolved = Game1.content.Load<Texture2D>($"Characters\\{npcName}");
			}
			catch
			{
				resolved = null;
			}
		}

		if (resolved != null && resolved.IsDisposed)
		{
			resolved = null;
		}

		NpcSpriteCache[npcName] = new CachedNpcSprite(resolved, w, h, today);
		tex = resolved;
		spriteW = w;
		spriteH = h;
		return resolved != null;
	}

	private static void InsertSparkle(in TastingSparkle sparkle)
	{
		int slot = -1;
		int oldestSlot = 0;
		int oldestSeq = int.MaxValue;
		for (int i = 0; i < MaxSparkles; i++)
		{
			if (!SparklePool[i].Active)
			{
				slot = i;
				break;
			}
			if (SparklePool[i].Sequence < oldestSeq)
			{
				oldestSeq = SparklePool[i].Sequence;
				oldestSlot = i;
			}
		}
		if (slot < 0)
		{
			slot = oldestSlot;
		}
		SparklePool[slot] = sparkle;
		SparklePool[slot].Active = true;
		SparklePool[slot].Sequence = ++_sparkleSeq;
	}

	private static void DrawWorldTex(SpriteBatch b, Texture2D tex, Rectangle src, Vector2 worldPos, float scale, SpriteEffects fx, float depth, Color? tint = null)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);
		b.Draw(
			tex,
			new Vector2(MathF.Round(screen.X), MathF.Round(screen.Y)),
			src,
			tint ?? Color.White,
			0f,
			Vector2.Zero,
			scale,
			fx,
			depth);
	}

	private static void DrawWorldRect(SpriteBatch b, Texture2D px, Rectangle worldRect, Color color, float depth)
	{
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, new Vector2(worldRect.X, worldRect.Y));
		b.Draw(
			px,
			new Rectangle((int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), worldRect.Width, worldRect.Height),
			null,
			color,
			0f,
			Vector2.Zero,
			SpriteEffects.None,
			depth);
	}

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_atlas != null && !_atlas.IsDisposed && ReferenceEquals(_atlasDevice, gd))
		{
			return _atlas;
		}
		_atlas?.Dispose();
		_atlasPixels ??= BuildAtlasPixels();
		Texture2D tex = new Texture2D(gd, AtlasW, AtlasH);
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
			['d'] = new Color(56, 28, 16),
			['k'] = new Color(40, 20, 14),
			['w'] = new Color(255, 248, 228),
			['s'] = new Color(224, 202, 168),
			['i'] = new Color(36, 20, 16),
			['n'] = new Color(72, 36, 24),
			['a'] = new Color(184, 108, 22),
			['o'] = new Color(212, 134, 24),
			['g'] = new Color(255, 208, 56),
			['y'] = new Color(255, 244, 168),
			['p'] = Color.White,
			['r'] = new Color(228, 52, 68),
			['h'] = new Color(255, 164, 174),
			['c'] = new Color(198, 42, 64),
			['f'] = new Color(255, 240, 244),
			['v'] = new Color(172, 36, 52),
			['u'] = new Color(255, 230, 60),
			['b'] = new Color(236, 118, 126),
			['m'] = new Color(108, 56, 30),
			['l'] = new Color(162, 102, 56)
		};

		// 1) 皱眉黑线 (0, 0, 16, 16)
		Blit(px, 0, 0, pal,
			"..kkkkkkkkkkkk..",
			".kwwwwwwwwwwwwk.",
			"kwwwwwwwiwiwiwwk",
			"kwwwwwwwiwiwiwwk",
			"kwwwwwwwwwwwwwwk",
			"kwwiwwwwwwwwiwwk",
			"kwwwiiwwwwiiwwwk",
			"kwwwwiwwwwiwwwwk",
			"kwwiiwwwwwwiiwwk",
			"kwwwwwwwwwwwwwwk",
			"kwwwwwiiiiwwwwwk",
			"kwwwwiwwwwiwwwwk",
			"kwwwwwwwwwwwwwwk",
			"kssssssssssssssk",
			".kssssssssssssk.",
			"..kkkkkkkkkkkk..");

		// 2) 双目金星 (16, 0, 16, 16)
		Blit(px, 16, 0, pal,
			"..dddddddddddd..",
			".dnnnnnnnnnnnnd.",
			"dnnnnnnnnnnnnnnd",
			"dnnngnnnnnngnnnd",
			"dnnnynnnnnnynnnd",
			"dnngygnnnngygnnd",
			"dngypygnngypygnd",
			"dgypppyggypppygd",
			"dngypygnngypygnd",
			"dnngygnnnngygnnd",
			"dnnnynnnnnnynnnd",
			"dnnngnnnnnngnnnd",
			"dnnnnnnnnnnnnnnd",
			"dkkkkkkkkkkkkkkd",
			".dkkkkkkkkkkkkd.",
			"..dddddddddddd..");

		// 3) 拍案皇冠 (32, 0, 16, 16)
		Blit(px, 32, 0, pal,
			"..o....yy....o..",
			"...y...dd...y...",
			"......dggd......",
			".dd...dygd...dd.",
			"dggd..dggd..dggd",
			"dygd.dggggd.dgyd",
			"dggddggggggddggd",
			"dgggggddddgggggd",
			"dggggdrhhdgggggd",
			"dggggdrrrrdggggd",
			"dgooggddddggoogd",
			"dggggggggggggggd",
			"dooooooooooooood",
			".dddddddddddddd.",
			"..y..........y..",
			".o............o.");

		// 4) 识破青筋闪电 (48, 0, 16, 16)
		Blit(px, 48, 0, pal,
			"..dddddddddddd..",
			".dccccccccccccd.",
			"dcffffffffffffcd",
			"dcffvvffffaaufcd",
			"dcfvfvfffaauffcd",
			"dcfvvfffaauuffcd",
			"dcffffaauupuffcd",
			"dcfvvfduuuuupfcd",
			"dcfvfvfdaauupfcd",
			"dcffvvffffaufccd",
			"dcffffffffauffcd",
			"dcfffffffaufffcd",
			"dcfffffffdffffcd",
			"dccccccccccccccd",
			".dccccccccccccd.",
			"..dddddddddddd..");

		// 5) 可选议价紧凑皇冠微标 (64, 0, 14, 12)
		Blit(px, 64, 0, pal,
			"......dd......",
			".dd..dggd..dd.",
			"dggd.dygd.dggd",
			"dygddggggddggd",
			"dggggggggggggd",
			"dggggdrrdggggd",
			"dgoooddddooogd",
			"dggggggggggggd",
			"dooooooooooood",
			".dddddddddddd.",
			"..............",
			"..............");

		// 6) 美食家厨师皇冠微标 (78, 0, 16, 14)
		Blit(px, 78, 0, pal,
			"....dddddddd....",
			"...dppppppppd...",
			"..dppppppppppd..",
			"..dpsswwwwsspd..",
			"...dppppppppd...",
			"..ddssssssssdd..",
			".dggddddddddggd.",
			".dyggrrggyyggod.",
			".dggggggggggggd.",
			".dooooooooooood.",
			"..dddddddddddd..",
			"................",
			"................",
			"................");

		// 7) 柔和圆形光晕 (96, 0, 16, 16)
		for (int y = 0; y < 16; y++)
		{
			for (int x = 0; x < 16; x++)
			{
				float dx = (x + 0.5f - 8f) / 8f;
				float dy = (y + 0.5f - 8f) / 8f;
				float dist = MathF.Sqrt(dx * dx + dy * dy);
				if (dist < 1f)
				{
					float a = MathF.Pow(1f - dist, 1.8f);
					px[y * AtlasW + 96 + x] = Color.White * a;
				}
			}
		}

		// 8) 兜底门外排队人影 (112, 0, 16, 24)
		Blit(px, 112, 0, pal,
			".....dddddd.....",
			"....dmmmmimd....",
			"....dmmmmmmmd...",
			"....dsssssssd...",
			"....dsisssisd...",
			"....dsssssssd...",
			".....dsssssd....",
			"....ddddddddd...",
			"...dllllllllld..",
			"...dmmmmmmmmmd..",
			"...dmmmmmmmmmd..",
			"...dmmmmmmmmmd..",
			"...dmmmmmmmmmd..",
			"....dddddddddd..",
			"....dmmdddmmd...",
			"....dmmdddmmd...",
			"....dmmdddmmd...",
			"....ddd...ddd...",
			"....ddd...ddd...",
			"................",
			"................",
			"................",
			"................",
			"................");

		// 9) 北墙鎏金荣誉木匾 (0, 24, 48, 28)
		BuildGoldenPlaque(px, 0, 24);

		return px;
	}

	private static void BuildGoldenPlaque(Color[] dest, int ox, int oy)
	{
		Color shadow = new(60, 28, 14);
		Color goldBright = new(255, 238, 152);
		Color goldMid = new(242, 192, 68);
		Color goldDark = new(176, 110, 24);
		Color oakTop = new(82, 38, 18);
		Color oakPanel = new(112, 56, 28);
		Color oakShade = new(92, 44, 20);
		Color ruby = new(224, 58, 70);

		for (int y = 0; y < PlaqueH; y++)
		{
			for (int x = 0; x < PlaqueW; x++)
			{
				Color c;
				if (y == 0 || y == PlaqueH - 1 || x == 0 || x == PlaqueW - 1)
				{
					bool corner = (x == 0 || x == PlaqueW - 1) && (y == 0 || y == PlaqueH - 1);
					c = corner ? Color.Transparent : shadow;
				}
				else if (y == 1 || x == 1)
				{
					c = goldBright;
				}
				else if (y == PlaqueH - 2 || x == PlaqueW - 2)
				{
					c = goldDark;
				}
				else if (y == 2 || y == PlaqueH - 3 || x == 2 || x == PlaqueW - 3)
				{
					c = goldMid;
				}
				else if (y == 3 || y == PlaqueH - 4 || x == 3 || x == PlaqueW - 4)
				{
					c = shadow;
				}
				else if (y == 4)
				{
					c = oakTop;
				}
				else if (y >= PlaqueH - 6)
				{
					c = oakShade;
				}
				else
				{
					c = oakPanel;
				}

				if (c.A > 0)
				{
					dest[(oy + y) * AtlasW + ox + x] = c;
				}
			}
		}

		// 四角金铆钉
		SetPixel(dest, ox, oy, 3, 3, goldBright);
		SetPixel(dest, ox, oy, PlaqueW - 4, 3, goldBright);
		SetPixel(dest, ox, oy, 3, PlaqueH - 4, goldBright);
		SetPixel(dest, ox, oy, PlaqueW - 4, PlaqueH - 4, goldBright);

		// 左侧雕刻皇冠勋章 (x=7..18, y=7..18)
		var badgePal = new Dictionary<char, Color>
		{
			['d'] = shadow,
			['g'] = goldMid,
			['y'] = goldBright,
			['o'] = goldDark,
			['r'] = ruby
		};
		Blit(dest, ox + 7, oy + 7, badgePal,
			"..dd..dd..dd..",
			".dggddggddggd.",
			".dyggggggggyd.",
			".dggggddggggd.",
			".dgggdrrdgggd.",
			".doggddddggod.",
			".dggggggggggd.",
			"..dddddddddd..",
			"....oooooo....");

		// 右侧镌刻鎏金标题条与评语铭文横纹 (x=23..42)
		for (int x = 23; x <= 41; x++)
		{
			SetPixel(dest, ox, oy, x, 8, goldBright);
			SetPixel(dest, ox, oy, x, 9, goldMid);
		}
		for (int x = 23; x <= 39; x++)
		{
			SetPixel(dest, ox, oy, x, 13, goldMid);
		}
		for (int x = 23; x <= 36; x++)
		{
			SetPixel(dest, ox, oy, x, 16, goldDark);
		}
	}

	private static void SetPixel(Color[] dest, int ox, int oy, int x, int y, Color c)
	{
		if (x >= 0 && y >= 0 && ox + x < AtlasW && oy + y < AtlasH)
		{
			dest[(oy + y) * AtlasW + ox + x] = c;
		}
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
