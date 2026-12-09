using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Tools;

namespace AISV.Game.Companions;

/// <summary>
/// 冒险特效（硬池化 ≤ 48 粒子，稳态零堆分配）：
/// 稀有矿十字星光、救场回血暖绿扩散光环、矿石/剑光火花、撤退梯子菱形微光，以及武器挥砍与挥镐残影。
/// 所有世界特效均前置 <c>loc == Game1.currentLocation</c> 守卫，切图或回标题时自动清空。
/// </summary>
public static class AdventureEffects
{
	public const int MaxParticles = 48;

	private const int HaloSegments = 24;

	private static readonly Color HealGreen = new(124, 245, 154); // #7CF59A 高亮暖绿
	private static readonly Color HealMint = new(200, 255, 212);  // #C8FFD4 明亮薄荷高光
	private static readonly Color HealOutline = new(26, 86, 46);  // 深翠像素描边，防杂色地面吃色
	private static readonly Color HealGold = new(255, 234, 142);  // 暖金微光点
	private static readonly Color OreYellow = new(255, 210, 90);
	private static readonly Color IridiumPurple = new(196, 123, 255);
	private static readonly Color SwordWhite = new(242, 247, 255);
	private static readonly Color StoneWarm = new(214, 198, 174);
	private static readonly Color LadderGold = new(255, 216, 89);       // #FFD859 高对比暖金黄
	private static readonly Color LadderGlowOrange = new(255, 158, 44); // #FF9E2C 外层暖橙光晕
	private static readonly Color LadderCream = new(255, 248, 200);
	private static readonly Color LadderOutline = new(64, 30, 8);

	private static readonly Color[] RareStarPalette =
	{
		new(255, 232, 117),
		new(255, 248, 204),
		new(139, 240, 255),
		new(246, 166, 255)
	};

	private enum ParticleKind : byte
	{
		None = 0,
		StarCross = 1,
		HealHalo = 2,
		HealMote = 3,
		Spark = 4,
		LadderPing = 5,
		HealCross = 6,
		LadderArrow = 7
	}

	private struct Particle
	{
		public bool Active;
		public ParticleKind Kind;
		public int Sequence;
		public Vector2 Pos;
		public Vector2 Vel;
		public Vector2 Accel;
		public float Age;
		public float Life;
		public float Size;
		public float EndSize;
		public float Rot;
		public float RotSpeed;
		public float Depth;
		public Color Color;
	}

	private static readonly Particle[] Pool = new Particle[MaxParticles];

	private static int _seq;

	private static GameLocation? _poolLocation;

	/// <summary>当前池中活跃粒子数（用于调试/验证严格 ≤ 48）。</summary>
	public static int ActiveCount
	{
		get
		{
			int count = 0;
			for (int i = 0; i < MaxParticles; i++)
			{
				if (Pool[i].Active)
				{
					count++;
				}
			}
			return count;
		}
	}

	/// <summary>清空全部自定义粒子（切图、读档、回标题、离队清理）。</summary>
	public static void Clear()
	{
		Array.Clear(Pool, 0, MaxParticles);
		_poolLocation = null;
	}

	/// <summary>按固定步长推进粒子状态（零堆分配）。</summary>
	public static void Update(float dt)
	{
		if (dt <= 0f)
		{
			return;
		}
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			if (_poolLocation != null)
			{
				Clear();
			}
			return;
		}
		if (_poolLocation != null && _poolLocation != Game1.currentLocation)
		{
			Clear();
			return;
		}
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!Pool[i].Active)
			{
				continue;
			}
			ref Particle p = ref Pool[i];
			p.Age += dt;
			if (p.Age >= p.Life)
			{
				p.Active = false;
				continue;
			}
			if (p.Age < 0f)
			{
				continue;
			}
			p.Pos.X += p.Vel.X * dt;
			p.Pos.Y += p.Vel.Y * dt;
			p.Vel.X += p.Accel.X * dt;
			p.Vel.Y += p.Accel.Y * dt;
			p.Rot += p.RotSpeed * dt;
		}
	}

	/// <summary>在世界坐标系绘制全部池化粒子（栈上按 Depth 升序排序避免 Deferred 倒挂，稳态零堆分配）。</summary>
	public static void DrawWorld(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.currentLocation == null
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (_poolLocation != null && _poolLocation != Game1.currentLocation)
		{
			Clear();
			return;
		}
		Span<int> order = stackalloc int[MaxParticles];
		int count = 0;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!Pool[i].Active || Pool[i].Age < 0f || Pool[i].Life <= 0f)
			{
				continue;
			}
			order[count++] = i;
		}
		if (count == 0)
		{
			return;
		}
		// 栈上插入排序（count <= 48，零托管堆分配）：按 Depth 升序、同层按生成序号升序绘制。
		for (int i = 1; i < count; i++)
		{
			int key = order[i];
			float keyDepth = Pool[key].Depth;
			int keySeq = Pool[key].Sequence;
			int j = i - 1;
			while (j >= 0)
			{
				int prev = order[j];
				float prevDepth = Pool[prev].Depth;
				if (prevDepth < keyDepth || (prevDepth == keyDepth && Pool[prev].Sequence <= keySeq))
				{
					break;
				}
				order[j + 1] = prev;
				j--;
			}
			order[j + 1] = key;
		}
		Texture2D pixel = Game1.staminaRect;
		for (int n = 0; n < count; n++)
		{
			ref Particle p = ref Pool[order[n]];
			float t = Math.Clamp(p.Age / p.Life, 0f, 1f);
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, p.Pos);
			switch (p.Kind)
			{
				case ParticleKind.StarCross:
					DrawStarCross(b, pixel, screen, p, t);
					break;
				case ParticleKind.HealHalo:
					DrawHealHaloRing(b, pixel, screen, p.Size, p.EndSize, p.Color, HealMint, drawBaseGlow: true, t, p.Depth, 1f);
					break;
				case ParticleKind.HealMote:
					DrawHealMote(b, pixel, screen, p, t);
					break;
				case ParticleKind.HealCross:
					DrawHealCross(b, pixel, screen, p, t);
					break;
				case ParticleKind.Spark:
					DrawSpark(b, pixel, screen, p, t);
					break;
				case ParticleKind.LadderPing:
					DrawLadderPing(b, pixel, screen, p, t);
					break;
				case ParticleKind.LadderArrow:
					DrawLadderArrow(b, pixel, screen, p, t);
					break;
			}
		}
	}

	// ---------------- 1. 稀有矿十字星光 ----------------

	/// <summary>挖出稀有矿（五彩碎片/钻石/铱矿/银河之魂/自动抚摸机）时头顶喷出 7 颗十字星芒并浮起 16×16 物品图标。</summary>
	public static void RareLoot(GameLocation loc, NPC npc, Item item)
	{
		if (loc == null || npc == null || item == null || loc != Game1.currentLocation)
		{
			return;
		}
		ChoreEffects.Pop(npc, item);
		loc.playSound("discoverMineral", npc.Tile);
		Vector2 origin = npc.Position + new Vector2(32f, -92f);
		float depth = 0.995f;
		int count = 7;
		for (int i = 0; i < count; i++)
		{
			float angle = -MathF.PI * 0.85f + (MathF.PI * 0.70f) * (i / (float)(count - 1)) + NextSigned() * 0.18f;
			float speed = 58f + Next01() * 54f;
			Spawn(loc, new Particle
			{
				Active = true,
				Kind = ParticleKind.StarCross,
				Pos = origin + new Vector2(NextSigned() * 14f, NextSigned() * 10f),
				Vel = new Vector2(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed - 22f),
				Accel = new Vector2(0f, 95f),
				Age = 0f,
				Life = 0.68f + Next01() * 0.28f,
				Size = 10f + Next01() * 6f,
				EndSize = 2f,
				Rot = Next01() * MathF.PI * 0.5f,
				RotSpeed = NextSigned() * 2.4f,
				Depth = depth,
				Color = RareStarPalette[i % RareStarPalette.Length]
			});
		}
	}

	// ---------------- 2. 救场回血暖绿扩散光环 ----------------

	/// <summary>给玩家救场回血时在玩家脚下展开暖绿径向底晕与 3px 高亮脉冲双环（进入原版 FrontToBack 踩在脚下）+ 两侧 6 颗绿色像素十字与暖金微光点。</summary>
	public static void HealHalo(GameLocation loc, Farmer target)
	{
		if (loc == null || target == null || loc != Game1.currentLocation)
		{
			return;
		}
		loc.playSound("healSound");
		Vector2 feet = target.getStandingPosition() + new Vector2(0f, 6f);
		float ringDepth = Math.Clamp((target.StandingPixel.Y - 6f) / 10000f, 0.001f, 0.99f);
		loc.temporarySprites.Add(new HealHaloSprite(feet, delaySeconds: 0f, lifeSeconds: 0.85f, startRadius: 18f, endRadius: 62f, HealGreen, HealMint, drawBaseGlow: true, ringDepth));
		loc.temporarySprites.Add(new HealHaloSprite(feet, delaySeconds: 0.16f, lifeSeconds: 0.78f, startRadius: 12f, endRadius: 50f, HealMint, HealGreen, drawBaseGlow: false, ringDepth));
		float moteDepth = Math.Clamp((target.StandingPixel.Y + 24f) / 10000f, 0.002f, 0.995f);
		// 严格喷出 6 颗粒子（4 颗高辨识像素绿十字 + 2 颗暖金微光点），全部位于玩家左右两侧（|dx| >= 24px）避开正中面部遮挡。
		for (int i = 0; i < 6; i++)
		{
			float side = (i & 1) == 0 ? -1f : 1f;
			int tier = i / 2;
			bool isCross = i < 4;
			float offsetX = side * (25f + tier * 7f + Next01() * 10f);
			float offsetY = -10f - tier * 18f + NextSigned() * 5f;
			Spawn(loc, new Particle
			{
				Active = true,
				Kind = isCross ? ParticleKind.HealCross : ParticleKind.HealMote,
				Pos = feet + new Vector2(offsetX, offsetY),
				Vel = new Vector2(side * (6f + Next01() * 8f), -(46f + Next01() * 24f)),
				Accel = new Vector2(0f, -8f),
				Age = -(tier * 0.08f + Next01() * 0.04f),
				Life = 0.78f + Next01() * 0.22f,
				Size = isCross ? (14f + Next01() * 2.5f) : (9f + Next01() * 2.5f),
				EndSize = isCross ? 10f : 4f,
				Depth = moteDepth,
				Color = isCross ? ((i & 2) == 0 ? HealGreen : HealMint) : HealGold
			});
		}
	}

	// ---------------- 3. 矿石火花 / 剑光微粒 ----------------

	/// <summary>在世界像素坐标迸发 3–4 颗短促火花微粒。</summary>
	public static void Sparks(GameLocation loc, Vector2 worldCenter, Color color, int count = 4)
	{
		if (loc == null || loc != Game1.currentLocation)
		{
			return;
		}
		int clamped = Math.Clamp(count, 1, 6);
		float depth = Math.Clamp((worldCenter.Y + 8f) / 10000f, 0.002f, 0.995f);
		for (int i = 0; i < clamped; i++)
		{
			float angle = Next01() * MathF.PI * 2f;
			float speed = 75f + Next01() * 85f;
			Spawn(loc, new Particle
			{
				Active = true,
				Kind = ParticleKind.Spark,
				Pos = worldCenter + new Vector2(NextSigned() * 8f, NextSigned() * 8f),
				Vel = new Vector2(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed - 35f),
				Accel = new Vector2(0f, 240f),
				Age = 0f,
				Life = 0.24f + Next01() * 0.16f,
				Size = 7f + Next01() * 4f,
				EndSize = 2f,
				Depth = depth,
				Color = color
			});
		}
	}

	// ---------------- 4. 梯子发现微光 ----------------

	/// <summary>Retreat 战术发现梯子或洞口时在梯子格闪烁 3px 高对比暖金菱形光圈 + 正上方轻跳亮金向下指引箭头 ▼。</summary>
	public static void LadderPing(GameLocation loc, Point tile)
	{
		if (loc == null || loc != Game1.currentLocation)
		{
			return;
		}
		Vector2 center = new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f);
		float depth = Math.Clamp((tile.Y * 64f + 48f) / 10000f, 0.002f, 0.992f);
		Spawn(loc, new Particle
		{
			Active = true,
			Kind = ParticleKind.LadderPing,
			Pos = center,
			Age = 0f,
			Life = 1.15f,
			Size = 20f,
			EndSize = 46f,
			Depth = depth,
			Color = LadderGold
		});
		Spawn(loc, new Particle
		{
			Active = true,
			Kind = ParticleKind.LadderPing,
			Pos = center,
			Age = -0.18f,
			Life = 1.00f,
			Size = 14f,
			EndSize = 36f,
			Depth = depth,
			Color = LadderCream
		});
		SpawnOrRefreshLadderArrow(loc, center, Math.Min(0.996f, depth + 0.002f));
	}

	private static void SpawnOrRefreshLadderArrow(GameLocation loc, Vector2 center, float depth)
	{
		if (_poolLocation == loc)
		{
			for (int i = 0; i < MaxParticles; i++)
			{
				if (Pool[i].Active && Pool[i].Kind == ParticleKind.LadderArrow
					&& Vector2.DistanceSquared(Pool[i].Pos, center) <= 64f)
				{
					Pool[i].Age = 0f;
					Pool[i].Life = 1.28f;
					Pool[i].Depth = depth;
					return;
				}
			}
		}
		Spawn(loc, new Particle
		{
			Active = true,
			Kind = ParticleKind.LadderArrow,
			Pos = center,
			Age = 0f,
			Life = 1.28f,
			Size = 24f,
			EndSize = 24f,
			Depth = depth,
			Color = LadderGold
		});
	}

	// ---------------- 5. 武器挥砍与挥镐演出 ----------------

	/// <summary>挥剑命中演出：朝向目标、短促摆臂帧、swordswipe 音效、复用玩家最佳近战武器外观的 ~115° 挥砍弧光（朝上背面层深）+ 剑火花。</summary>
	public static void Slash(GameLocation loc, NPC npc, Vector2 targetCenter, Farmer? leader = null)
	{
		if (loc == null || npc == null || loc != Game1.currentLocation)
		{
			return;
		}
		npc.faceGeneralDirection(targetCenter, 0, false, false);
		PlayArmSwing(npc, fast: true);
		loc.playSound("swordswipe", npc.Tile);

		const float scale = 3.4f;
		float depth = SwingLayerDepth(npc);
		Vector2 hand = SwingOrigin(npc, scale);
		GetArcAngles(npc.FacingDirection, out float startRot, out float rotDelta, out bool flip);
		ResolveLeaderWeaponSprite(leader, out string textureName, out Rectangle weaponRect);

		TemporaryAnimatedSprite slash = new TemporaryAnimatedSprite(
			textureName,
			weaponRect,
			340f,
			1,
			0,
			hand,
			false,
			flip,
			depth,
			0.055f,
			Color.White,
			scale,
			0f,
			startRot,
			rotDelta)
		{
			motion = DirectionImpulse(npc.FacingDirection, 0.85f)
		};
		loc.temporarySprites.Add(slash);
		Sparks(loc, targetCenter, SwordWhite, 4);
	}

	/// <summary>挥镐敲矿演出：朝向矿石、短促摆臂 + 轻跳、TileSheets\tools 镐子挥击残影（朝上背面层深）、碎裂音效与火花（未碎时不重复播 hammer）。</summary>
	public static void MineSwing(GameLocation loc, NPC npc, Point tile, bool broke, bool isOre, bool isIridium = false, int pickaxeLevel = 2, bool playBreakSound = true)
	{
		if (loc == null || npc == null || loc != Game1.currentLocation)
		{
			return;
		}
		Vector2 tileCenter = new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f);
		npc.faceGeneralDirection(tileCenter, 0, false, false);
		PlayArmSwing(npc, fast: false);
		npc.jumpWithoutSound(1.8f);

		const float scale = 3.2f;
		float depth = SwingLayerDepth(npc);
		Vector2 hand = SwingOrigin(npc, scale);
		GetArcAngles(npc.FacingDirection, out float startRot, out float rotDelta, out bool flip);
		int toolIndex = 105 + Math.Clamp(pickaxeLevel, 0, 4) * 7;
		Rectangle pickRect = Game1.toolSpriteSheet != null && !Game1.toolSpriteSheet.IsDisposed
			? Game1.getSourceRectForStandardTileSheet(Game1.toolSpriteSheet, toolIndex, 16, 16)
			: new Rectangle(0, 0, 16, 16);

		TemporaryAnimatedSprite swing = new TemporaryAnimatedSprite(
			"TileSheets\\tools",
			pickRect,
			340f,
			1,
			0,
			hand,
			false,
			flip,
			depth,
			0.055f,
			Color.White,
			scale,
			0f,
			startRot,
			rotDelta)
		{
			motion = DirectionImpulse(npc.FacingDirection, 0.65f)
		};
		loc.temporarySprites.Add(swing);

		if (broke)
		{
			if (playBreakSound)
			{
				loc.playSound("stoneCrack", new Vector2(tile.X, tile.Y));
			}
			Game1.createRadialDebris(loc, 14, tile.X, tile.Y, 4, false, -1, false, null);
		}
		Color sparkColor = isIridium ? IridiumPurple : isOre ? OreYellow : StoneWarm;
		Sparks(loc, tileCenter, sparkColor, broke ? 4 : 3);
	}

	// ---------------- 内部实现 ----------------

	private static void ResolveLeaderWeaponSprite(Farmer? leader, out string textureName, out Rectangle sourceRect)
	{
		Farmer? who = leader ?? Game1.player;
		MeleeWeapon? best = null;
		int bestMax = -1;
		int bestMin = -1;
		if (who != null)
		{
			ConsiderLeaderWeapon(who.CurrentTool as MeleeWeapon, ref best, ref bestMin, ref bestMax);
			for (int i = 0; i < who.Items.Count; i++)
			{
				if (who.Items[i] is MeleeWeapon mw)
				{
					ConsiderLeaderWeapon(mw, ref best, ref bestMin, ref bestMax);
				}
			}
		}
		if (best != null)
		{
			ParsedItemData data = ItemRegistry.GetDataOrErrorItem(best.GetDrawnItemId());
			if (!data.IsErrorItem && !string.IsNullOrEmpty(data.TextureName))
			{
				Rectangle rect = data.GetSourceRect();
				if (rect.Width > 0 && rect.Height > 0)
				{
					textureName = data.TextureName;
					sourceRect = rect;
					return;
				}
			}
			int idx = best.InitialParentTileIndex >= 0 ? best.InitialParentTileIndex : best.ParentSheetIndex;
			if (idx >= 0 && Tool.weaponsTexture != null && !Tool.weaponsTexture.IsDisposed)
			{
				textureName = "TileSheets\\weapons";
				sourceRect = Game1.getSourceRectForStandardTileSheet(Tool.weaponsTexture, idx, 16, 16);
				return;
			}
		}
		textureName = "TileSheets\\weapons";
		sourceRect = Tool.weaponsTexture != null && !Tool.weaponsTexture.IsDisposed
			? Game1.getSourceRectForStandardTileSheet(Tool.weaponsTexture, 1, 16, 16)
			: new Rectangle(16, 0, 16, 16);
	}

	private static void ConsiderLeaderWeapon(MeleeWeapon? mw, ref MeleeWeapon? best, ref int bestMin, ref int bestMax)
	{
		if (mw == null || mw.isScythe())
		{
			return;
		}
		int min = mw.minDamage.Value;
		int max = mw.maxDamage.Value;
		if (max > bestMax || (max == bestMax && min > bestMin))
		{
			best = mw;
			bestMin = min;
			bestMax = max;
		}
	}

	private static float SwingLayerDepth(NPC npc)
	{
		if (npc.FacingDirection == 0)
		{
			return Math.Max(0.001f, (npc.StandingPixel.Y - 9) / 10000f);
		}
		return Math.Min(0.999f, (npc.StandingPixel.Y + 4) / 10000f);
	}

	private static Vector2 SwingOrigin(NPC npc, float scale)
	{
		// TemporaryAnimatedSprite 以 position + (8 * scale, 8 * scale) 为旋转中心绘制，
		// 故以 NPC 水平中心 npc.Position.X + 32f 为基准扣除半宽，保证左右方向完全镜像对称。
		float half = 8f * scale;
		Vector2 center = new Vector2(npc.Position.X + 32f, npc.Position.Y - 4f);
		Vector2 pivot = npc.FacingDirection switch
		{
			0 => center + new Vector2(0f, -28f),
			1 => center + new Vector2(24f, -4f),
			3 => center + new Vector2(-24f, -4f),
			_ => center + new Vector2(0f, 16f)
		};
		return new Vector2(pivot.X - half, pivot.Y - half);
	}

	private static void GetArcAngles(int facing, out float startRot, out float rotDelta, out bool flip)
	{
		switch (facing)
		{
			case 0:
				startRot = -1.25f;
				rotDelta = 0.095f;
				flip = false;
				break;
			case 1:
				startRot = -0.85f;
				rotDelta = 0.11f;
				flip = false;
				break;
			case 3:
				startRot = 0.85f;
				rotDelta = -0.11f;
				flip = true;
				break;
			default:
				startRot = 0.85f;
				rotDelta = 0.095f;
				flip = false;
				break;
		}
	}

	private static Vector2 DirectionImpulse(int facing, float speed) => facing switch
	{
		0 => new Vector2(0f, -speed),
		1 => new Vector2(speed, 0f),
		3 => new Vector2(-speed, 0f),
		_ => new Vector2(0f, speed)
	};

	private static void PlayArmSwing(NPC npc, bool fast)
	{
		if (npc.Sprite == null)
		{
			return;
		}
		bool flip = npc.FacingDirection == 3 && npc.Sprite.textureUsesFlippedRightForLeft;
		int baseFrame = npc.FacingDirection switch
		{
			0 => 8,
			1 => 4,
			3 => flip ? 4 : 12,
			_ => 0
		};
		int f1 = fast ? 75 : 100;
		int f2 = fast ? 95 : 120;
		int f3 = fast ? 70 : 90;
		npc.Sprite.setCurrentAnimation(new List<FarmerSprite.AnimationFrame>
		{
			new(baseFrame + 1, f1, secondaryArm: false, flip: flip, hideArm: false),
			new(baseFrame + 3, f2, secondaryArm: false, flip: flip, hideArm: false),
			new(baseFrame, f3, secondaryArm: false, flip: flip, hideArm: false)
		});
		npc.Sprite.loop = false;
	}

	private static void Spawn(GameLocation loc, in Particle particle)
	{
		if (_poolLocation != loc)
		{
			Clear();
			_poolLocation = loc;
		}
		int slot = -1;
		int oldestSlot = 0;
		int oldestSeq = int.MaxValue;
		for (int i = 0; i < MaxParticles; i++)
		{
			if (!Pool[i].Active)
			{
				slot = i;
				break;
			}
			if (Pool[i].Sequence < oldestSeq)
			{
				oldestSeq = Pool[i].Sequence;
				oldestSlot = i;
			}
		}
		if (slot < 0)
		{
			slot = oldestSlot;
		}
		Pool[slot] = particle;
		Pool[slot].Active = true;
		Pool[slot].Sequence = ++_seq;
	}

	private static void DrawStarCross(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float alpha = MathF.Sin(t * MathF.PI);
		if (alpha <= 0.01f)
		{
			return;
		}
		float len = MathHelper.Lerp(p.Size, p.EndSize, t * t) * (0.75f + 0.35f * alpha);
		float thick = Math.Max(2f, len * 0.22f);
		Color col = p.Color * alpha;
		Vector2 origin = new(0.5f, 0.5f);
		b.Draw(pixel, screen, null, col, p.Rot, origin, new Vector2(len, thick), SpriteEffects.None, p.Depth);
		b.Draw(pixel, screen, null, col, p.Rot + MathF.PI * 0.5f, origin, new Vector2(len, thick), SpriteEffects.None, p.Depth);
		b.Draw(pixel, screen, null, Color.White * (alpha * 0.9f), p.Rot, origin, new Vector2(thick * 1.1f, thick * 1.1f), SpriteEffects.None, Math.Min(0.999f, p.Depth + 0.0005f));
	}

	private static void DrawHealHaloRing(
		SpriteBatch b,
		Texture2D pixel,
		Vector2 screen,
		float startRadius,
		float endRadius,
		Color outerColor,
		Color innerColor,
		bool drawBaseGlow,
		float t,
		float depth,
		float extraAlpha)
	{
		float eased = 1f - (1f - t) * (1f - t);
		float rx = MathHelper.Lerp(startRadius, endRadius, eased);
		float ry = rx * 0.56f;
		float fadeIn = t < 0.12f ? t / 0.12f : 1f;
		float fadeOut = t > 0.65f ? (1f - t) / 0.35f : 1f;
		float env = Math.Clamp(fadeIn * fadeOut, 0f, 1f) * extraAlpha;
		if (env <= 0.01f)
		{
			return;
		}

		// 1. 柔和半透明暖绿径向渐变底晕（3 层同心薄圆片，叠加中心 alpha ≈ 0.26，整像素无接缝零堆分配）。
		if (drawBaseGlow)
		{
			float discDepth = Math.Max(0.0005f, depth - 0.0002f);
			DrawFilledEllipse(b, pixel, screen, rx * 0.96f, ry * 0.96f, HealGreen * (0.10f * env), discDepth, slices: 12);
			DrawFilledEllipse(b, pixel, screen, rx * 0.68f, ry * 0.68f, HealGreen * (0.10f * env), Math.Min(0.99f, discDepth + 0.00004f), slices: 9);
			DrawFilledEllipse(b, pixel, screen, rx * 0.42f, ry * 0.42f, HealMint * (0.09f * env), Math.Min(0.99f, discDepth + 0.00008f), slices: 6);
		}

		// 2. 外层 3px 高亮脉冲双环（#7CF59A 外环 + #C8FFD4 内亮环 + 柔光底衬，棕土与同伴衣着下清晰可见）。
		float pulse = 0.84f + 0.16f * MathF.Sin(t * MathF.PI * 4f);
		float outerAlpha = env * pulse * 0.94f;
		float outerThick = MathHelper.Lerp(3.6f, 2.9f, t);
		float innerThick = MathHelper.Lerp(3.0f, 2.4f, t);
		float glowDepth = Math.Max(0.0006f, depth - 0.00008f);
		float innerDepth = Math.Min(0.991f, depth + 0.00008f);

		float innerRx = Math.Max(4f, rx - 5.2f);
		float innerRy = Math.Max(2.5f, ry - 3.0f);
		Color glowCol = outerColor * (outerAlpha * 0.30f);
		Color outerCol = outerColor * outerAlpha;
		Color innerCol = innerColor * (outerAlpha * 0.92f);

		float step = MathF.PI * 2f / HaloSegments;
		Vector2 prevOut = new(screen.X + rx, screen.Y);
		Vector2 prevIn = new(screen.X + innerRx, screen.Y);
		for (int i = 1; i <= HaloSegments; i++)
		{
			float a = i * step;
			float ca = MathF.Cos(a);
			float sa = MathF.Sin(a);
			Vector2 nextOut = new(screen.X + ca * rx, screen.Y + sa * ry);
			Vector2 nextIn = new(screen.X + ca * innerRx, screen.Y + sa * innerRy);
			DrawSegment(b, pixel, prevOut, nextOut, outerThick + 3.0f, glowCol, glowDepth);
			DrawSegment(b, pixel, prevOut, nextOut, outerThick, outerCol, depth);
			DrawSegment(b, pixel, prevIn, nextIn, innerThick, innerCol, innerDepth);
			prevOut = nextOut;
			prevIn = nextIn;
		}
	}

	private static void DrawFilledEllipse(
		SpriteBatch b,
		Texture2D pixel,
		Vector2 center,
		float rx,
		float ry,
		Color color,
		float depth,
		int slices)
	{
		if (rx < 1f || ry < 1f || slices <= 0)
		{
			return;
		}
		float top = center.Y - ry;
		float sliceH = (ry * 2f) / slices;
		for (int i = 0; i < slices; i++)
		{
			int y0 = (int)MathF.Floor(top + i * sliceH);
			int y1 = (int)MathF.Floor(top + (i + 1) * sliceH);
			int h = y1 - y0;
			if (h <= 0)
			{
				continue;
			}
			float midY = (y0 + h * 0.5f) - center.Y;
			float ny = Math.Clamp(midY / ry, -1f, 1f);
			float halfW = rx * MathF.Sqrt(Math.Max(0f, 1f - ny * ny));
			if (halfW < 0.5f)
			{
				continue;
			}
			b.Draw(pixel, new Vector2(MathF.Round(center.X - halfW), y0), null, color, 0f, Vector2.Zero, new Vector2(MathF.Round(halfW * 2f), h), SpriteEffects.None, depth);
		}
	}

	/// <summary>
	/// 进入原版 <c>loc.temporarySprites</c> 的脚底治疗扩散光环：在 <c>SpriteSortMode.FrontToBack</c> 阶段按真实
	/// <c>layerDepth = (StandingPixel.Y - 6) / 10000</c> 渲染在农夫脚下，绝不遮挡人物身体。
	/// </summary>
	private sealed class HealHaloSprite : TemporaryAnimatedSprite
	{
		private readonly float _life;
		private readonly float _startRadius;
		private readonly float _endRadius;
		private readonly Color _outerColor;
		private readonly Color _innerColor;
		private readonly bool _drawBaseGlow;
		private float _age;

		public HealHaloSprite(
			Vector2 worldFeet,
			float delaySeconds,
			float lifeSeconds,
			float startRadius,
			float endRadius,
			Color outerColor,
			Color innerColor,
			bool drawBaseGlow,
			float depth)
		{
			position = worldFeet;
			layerDepth = depth;
			drawAboveAlwaysFront = false;
			texture = Game1.staminaRect;
			sourceRect = new Rectangle(0, 0, 1, 1);
			_age = -delaySeconds;
			_life = lifeSeconds;
			_startRadius = startRadius;
			_endRadius = endRadius;
			_outerColor = outerColor;
			_innerColor = innerColor;
			_drawBaseGlow = drawBaseGlow;
		}

		public override bool update(GameTime time)
		{
			if (paused)
			{
				return false;
			}
			_age += (float)time.ElapsedGameTime.TotalSeconds;
			return _age >= _life;
		}

		public override void draw(SpriteBatch spriteBatch, bool localPosition = false, int xOffset = 0, int yOffset = 0, float extraAlpha = 1f)
		{
			if (_age < 0f || _life <= 0f || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
			{
				return;
			}
			Vector2 screen = localPosition
				? position + new Vector2(xOffset, yOffset)
				: Game1.GlobalToLocal(Game1.viewport, position) + new Vector2(xOffset, yOffset);
			float t = Math.Clamp(_age / _life, 0f, 1f);
			DrawHealHaloRing(spriteBatch, Game1.staminaRect, screen, _startRadius, _endRadius, _outerColor, _innerColor, _drawBaseGlow, t, layerDepth + layerDepthOffset, extraAlpha);
		}
	}

	private static void DrawHealCross(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float fade = t < 0.14f ? t / 0.14f : (t > 0.70f ? (1f - t) / 0.30f : 1f);
		float alpha = Math.Clamp(fade, 0f, 1f) * 0.96f;
		if (alpha <= 0.01f)
		{
			return;
		}
		float arm = MathF.Round(MathHelper.Lerp(p.Size, p.EndSize, t * 0.6f));
		float thick = Math.Max(4f, MathF.Round(arm * 0.30f));
		Vector2 origin = new(0.5f, 0.5f);
		Vector2 snapped = new(MathF.Round(screen.X), MathF.Round(screen.Y));
		float bgDepth = Math.Max(0.001f, p.Depth - 0.0001f);
		float hiDepth = Math.Min(0.999f, p.Depth + 0.0001f);

		// 深翠像素描边 + 高亮绿十字 + 薄荷高光核心，即使同伴站在旁边也能一眼识别。
		Color rim = HealOutline * (alpha * 0.88f);
		b.Draw(pixel, snapped, null, rim, 0f, origin, new Vector2(arm + 4f, thick + 4f), SpriteEffects.None, bgDepth);
		b.Draw(pixel, snapped, null, rim, 0f, origin, new Vector2(thick + 4f, arm + 4f), SpriteEffects.None, bgDepth);

		Color body = p.Color * alpha;
		b.Draw(pixel, snapped, null, body, 0f, origin, new Vector2(arm, thick), SpriteEffects.None, p.Depth);
		b.Draw(pixel, snapped, null, body, 0f, origin, new Vector2(thick, arm), SpriteEffects.None, p.Depth);

		Color core = HealMint * alpha;
		b.Draw(pixel, snapped, null, core, 0f, origin, new Vector2(Math.Max(2f, arm - 4f), 2f), SpriteEffects.None, hiDepth);
		b.Draw(pixel, snapped, null, core, 0f, origin, new Vector2(2f, Math.Max(2f, arm - 4f)), SpriteEffects.None, hiDepth);
	}

	private static void DrawHealMote(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float alpha = MathF.Sin(t * MathF.PI) * 0.95f;
		if (alpha <= 0.01f)
		{
			return;
		}
		float size = MathHelper.Lerp(p.Size, p.EndSize, t);
		Vector2 origin = new(0.5f, 0.5f);
		float bgDepth = Math.Max(0.001f, p.Depth - 0.0001f);
		float hiDepth = Math.Min(0.999f, p.Depth + 0.0001f);
		b.Draw(pixel, screen, null, p.Color * (alpha * 0.38f), MathF.PI * 0.25f, origin, new Vector2(size * 1.55f, size * 1.55f), SpriteEffects.None, bgDepth);
		b.Draw(pixel, screen, null, p.Color * alpha, MathF.PI * 0.25f, origin, new Vector2(size, size), SpriteEffects.None, p.Depth);
		b.Draw(pixel, screen, null, Color.White * (alpha * 0.90f), MathF.PI * 0.25f, origin, new Vector2(size * 0.45f, size * 0.45f), SpriteEffects.None, hiDepth);
	}

	private static void DrawSpark(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float alpha = 1f - t;
		if (alpha <= 0.01f)
		{
			return;
		}
		float len = MathHelper.Lerp(p.Size, p.EndSize, t);
		float rot = p.Vel.LengthSquared() > 1f ? MathF.Atan2(p.Vel.Y, p.Vel.X) : p.Rot;
		b.Draw(pixel, screen, null, p.Color * alpha, rot, new Vector2(0.5f, 0.5f), new Vector2(len, 2.5f), SpriteEffects.None, p.Depth);
	}

	private static void DrawLadderPing(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float eased = 1f - (1f - t) * (1f - t);
		float r = MathHelper.Lerp(p.Size, p.EndSize, eased);
		float fade = t < 0.08f ? t / 0.08f : (t > 0.72f ? (1f - t) / 0.28f : 1f);
		float pulse = 0.85f + 0.15f * MathF.Sin(t * MathF.PI * 4f);
		float alpha = Math.Clamp(fade, 0f, 1f) * pulse * 0.96f;
		if (alpha <= 0.01f)
		{
			return;
		}
		// 3px+ 高对比暖金黄描边（#FFD859）+ 外层 1px 暖橙光晕（#FF9E2C @ 0.45f）。
		float thickness = MathHelper.Lerp(3.8f, 3.0f, t);
		float glowThickness = thickness + 2.4f;
		Color glowCol = LadderGlowOrange * (0.45f * alpha);
		Color col = p.Color * alpha;
		float glowDepth = Math.Max(0.001f, p.Depth - 0.0001f);
		float sparkDepth = Math.Min(0.995f, p.Depth + 0.0001f);

		Vector2 top = new(screen.X, screen.Y - r);
		Vector2 right = new(screen.X + r, screen.Y);
		Vector2 bottom = new(screen.X, screen.Y + r);
		Vector2 left = new(screen.X - r, screen.Y);

		DrawSegment(b, pixel, top, right, glowThickness, glowCol, glowDepth);
		DrawSegment(b, pixel, right, bottom, glowThickness, glowCol, glowDepth);
		DrawSegment(b, pixel, bottom, left, glowThickness, glowCol, glowDepth);
		DrawSegment(b, pixel, left, top, glowThickness, glowCol, glowDepth);

		DrawSegment(b, pixel, top, right, thickness, col, p.Depth);
		DrawSegment(b, pixel, right, bottom, thickness, col, p.Depth);
		DrawSegment(b, pixel, bottom, left, thickness, col, p.Depth);
		DrawSegment(b, pixel, left, top, thickness, col, p.Depth);

		// 四角高光星点增强暗矿地面对比度。
		Color glint = LadderCream * (alpha * 0.92f);
		Vector2 origin = new(0.5f, 0.5f);
		Vector2 dot = new(4f, 4f);
		b.Draw(pixel, top, null, glint, 0f, origin, dot, SpriteEffects.None, sparkDepth);
		b.Draw(pixel, right, null, glint, 0f, origin, dot, SpriteEffects.None, sparkDepth);
		b.Draw(pixel, bottom, null, glint, 0f, origin, dot, SpriteEffects.None, sparkDepth);
		b.Draw(pixel, left, null, glint, 0f, origin, dot, SpriteEffects.None, sparkDepth);
	}

	private static void DrawLadderArrow(SpriteBatch b, Texture2D pixel, Vector2 screen, in Particle p, float t)
	{
		float fade = t < 0.08f ? t / 0.08f : (t > 0.80f ? (1f - t) / 0.20f : 1f);
		float alpha = Math.Clamp(fade, 0f, 1f);
		if (alpha <= 0.01f)
		{
			return;
		}
		float timeSec = Game1.currentGameTime != null ? (float)Game1.currentGameTime.TotalGameTime.TotalSeconds : p.Age;
		float bob = MathF.Sin(timeSec * 7f) * 5f;
		float cx = MathF.Round(screen.X);
		float topY = MathF.Round(screen.Y - 52f + bob);

		float glowDepth = Math.Max(0.001f, p.Depth - 0.0002f);
		float rimDepth = Math.Max(0.001f, p.Depth - 0.0001f);
		float hiDepth = Math.Min(0.999f, p.Depth + 0.0001f);
		Color glow = LadderGlowOrange * (0.45f * alpha);
		Color outline = LadderOutline * (0.92f * alpha);
		Color gold = LadderGold * alpha;
		Color shine = LadderCream * (0.95f * alpha);

		// 梯子格正上方亮金色像素向下指引箭头 ▼（外层暖橙光晕 + 深棕描边 + 高对比暖金主体 + 顶部奶油高光）。
		b.Draw(pixel, new Vector2(cx - 16f, topY - 4f), null, glow, 0f, Vector2.Zero, new Vector2(32f, 8f), SpriteEffects.None, glowDepth);
		b.Draw(pixel, new Vector2(cx - 12f, topY + 4f), null, glow, 0f, Vector2.Zero, new Vector2(24f, 6f), SpriteEffects.None, glowDepth);
		b.Draw(pixel, new Vector2(cx - 8f, topY + 10f), null, glow, 0f, Vector2.Zero, new Vector2(16f, 6f), SpriteEffects.None, glowDepth);
		b.Draw(pixel, new Vector2(cx - 4f, topY + 16f), null, glow, 0f, Vector2.Zero, new Vector2(8f, 6f), SpriteEffects.None, glowDepth);

		b.Draw(pixel, new Vector2(cx - 14f, topY - 2f), null, outline, 0f, Vector2.Zero, new Vector2(28f, 7f), SpriteEffects.None, rimDepth);
		b.Draw(pixel, new Vector2(cx - 11f, topY + 5f), null, outline, 0f, Vector2.Zero, new Vector2(22f, 4f), SpriteEffects.None, rimDepth);
		b.Draw(pixel, new Vector2(cx - 8f, topY + 9f), null, outline, 0f, Vector2.Zero, new Vector2(16f, 4f), SpriteEffects.None, rimDepth);
		b.Draw(pixel, new Vector2(cx - 5f, topY + 13f), null, outline, 0f, Vector2.Zero, new Vector2(10f, 4f), SpriteEffects.None, rimDepth);
		b.Draw(pixel, new Vector2(cx - 2f, topY + 17f), null, outline, 0f, Vector2.Zero, new Vector2(4f, 3f), SpriteEffects.None, rimDepth);

		b.Draw(pixel, new Vector2(cx - 12f, topY), null, gold, 0f, Vector2.Zero, new Vector2(24f, 4f), SpriteEffects.None, p.Depth);
		b.Draw(pixel, new Vector2(cx - 9f, topY + 4f), null, gold, 0f, Vector2.Zero, new Vector2(18f, 4f), SpriteEffects.None, p.Depth);
		b.Draw(pixel, new Vector2(cx - 6f, topY + 8f), null, gold, 0f, Vector2.Zero, new Vector2(12f, 4f), SpriteEffects.None, p.Depth);
		b.Draw(pixel, new Vector2(cx - 3f, topY + 12f), null, gold, 0f, Vector2.Zero, new Vector2(6f, 4f), SpriteEffects.None, p.Depth);
		b.Draw(pixel, new Vector2(cx - 1f, topY + 16f), null, gold, 0f, Vector2.Zero, new Vector2(2f, 2f), SpriteEffects.None, p.Depth);

		b.Draw(pixel, new Vector2(cx - 10f, topY + 1f), null, shine, 0f, Vector2.Zero, new Vector2(20f, 2f), SpriteEffects.None, hiDepth);
		b.Draw(pixel, new Vector2(cx - 6f, topY + 4f), null, shine, 0f, Vector2.Zero, new Vector2(12f, 2f), SpriteEffects.None, hiDepth);
		b.Draw(pixel, new Vector2(cx - 2f, topY + 7f), null, shine, 0f, Vector2.Zero, new Vector2(4f, 2f), SpriteEffects.None, hiDepth);
	}

	private static void DrawSegment(SpriteBatch b, Texture2D pixel, Vector2 from, Vector2 to, float thickness, Color color, float depth)
	{
		Vector2 d = to - from;
		float len = d.Length();
		if (len <= 0.01f)
		{
			return;
		}
		b.Draw(pixel, from, null, color, MathF.Atan2(d.Y, d.X), new Vector2(0f, 0.5f), new Vector2(len + 0.8f, thickness), SpriteEffects.None, depth);
	}

	private static float Next01() => (float)Game1.random.NextDouble();

	private static float NextSigned() => (float)(Game1.random.NextDouble() * 2.0 - 1.0);
}
