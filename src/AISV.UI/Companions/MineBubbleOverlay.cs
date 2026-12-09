using System;
using System.Collections.Generic;
using System.Text;
using AISV.Core.Companions;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.UI.Companions;

/// <summary>
/// 下矿/火山战斗专用轻量气泡渲染器（与 <see cref="HeadBubbles"/> 完全独立，稳态零堆分配）：
/// 最多 4 条固定槽位、严格锁死 260px 最大宽与最多 2 行、左侧 16×16 自适应高清立绘裁切头像、
/// 指数平滑阻尼跟随、P0 危急暖红呼吸边框与感叹号角标、以及强制避让玩家 3 格战斗安全区 / 血条体力条 / 时钟 HUD。
/// </summary>
public sealed class MineBubbleOverlay
{
	public const int MaxSlots = 4;

	public const int MaxBubbleWidth = 260;

	private const int AvatarSize = 16;

	private const int AvatarFrame = 18;

	private const int PadLeft = 8;

	private const int AvatarGap = 8;

	private const int PadRight = 10;

	private const int PadY = 7;

	private const int ScreenMargin = 8;

	private const int BubbleGap = 8;

	private const int TailSize = 6;

	private const int ClockHudW = 316;

	private const int ClockHudH = 244;

	private const int VitalHudW = 150;

	private const int VitalHudH = 290;

	private const int FloorHudW = 110;

	private const int FloorHudH = 76;

	private const float DampingRate = 10f;

	private const float FadeInSec = 0.15f;

	private const float FadeOutSec = 0.25f;

	private const float OffLocationGraceSec = 1.5f;

	private static readonly Color UrgentRed = new Color(216, 75, 67);

	private static readonly Color UrgentCoral = new Color(240, 138, 104);

	private static readonly Color UrgentBadgeFill = new Color(196, 52, 46);

	private static readonly Color UrgentBadgeRim = new Color(255, 228, 200);

	private static readonly Color TextCream = new Color(252, 242, 218);

	private static readonly Color TextShadow = new Color(24, 14, 8);

	/// <summary>常见村民低饱和暖色调边框表（克制不刺眼，贴合矿洞微光）。</summary>
	private static readonly Dictionary<string, Color> CharacterBorders = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
	{
		["Abigail"] = new Color(158, 126, 178),
		["Sebastian"] = new Color(122, 132, 166),
		["Sam"] = new Color(196, 164, 96),
		["Penny"] = new Color(188, 134, 102),
		["Haley"] = new Color(204, 176, 112),
		["Emily"] = new Color(108, 158, 154),
		["Alex"] = new Color(172, 146, 100),
		["Leah"] = new Color(178, 126, 102),
		["Maru"] = new Color(168, 126, 146),
		["Elliott"] = new Color(176, 122, 108),
		["Shane"] = new Color(116, 140, 164),
		["Harvey"] = new Color(138, 154, 112),
		["Robin"] = new Color(184, 134, 96),
		["Demetrius"] = new Color(128, 146, 134),
		["Linus"] = new Color(142, 154, 108),
		["Clint"] = new Color(156, 128, 110),
		["Willy"] = new Color(120, 148, 154),
		["Kent"] = new Color(134, 148, 116),
		["Gus"] = new Color(188, 140, 96),
		["Krobus"] = new Color(134, 132, 156),
		["Dwarf"] = new Color(182, 138, 92),
		["Wizard"] = new Color(148, 120, 172),
		["Sandy"] = new Color(192, 134, 148),
		["Marnie"] = new Color(174, 138, 106),
		["Caroline"] = new Color(128, 162, 120),
		["Jodi"] = new Color(176, 142, 118),
		["Pam"] = new Color(178, 152, 106),
		["Leo"] = new Color(136, 164, 112)
	};

	private sealed class Slot
	{
		public bool Active;

		public NPC? Npc;

		public string Line1 = "";

		public string Line2 = "";

		public bool Urgent;

		public float DelaySec;

		public float ElapsedSec;

		public float DurationSec;

		public float OffMapSec;

		public int BoxW;

		public int BoxH;

		public int LineH;

		public Color AccentBorder;

		public Vector2 Pos;

		public bool HasPos;

		public void Reset()
		{
			Active = false;
			Npc = null;
			Line1 = "";
			Line2 = "";
			Urgent = false;
			DelaySec = 0f;
			ElapsedSec = 0f;
			DurationSec = 0f;
			OffMapSec = 0f;
			BoxW = 0;
			BoxH = 0;
			LineH = 0;
			AccentBorder = Hearth.SlipEdge;
			Pos = Vector2.Zero;
			HasPos = false;
		}
	}

	private readonly struct AvoidZones
	{
		public readonly Rectangle Combat;

		public readonly Rectangle Clock;

		public readonly Rectangle Vital;

		public readonly Rectangle Floor;

		public readonly Rectangle Extra;

		public AvoidZones(Rectangle combat, Rectangle clock, Rectangle vital, Rectangle floor, Rectangle extra)
		{
			Combat = combat;
			Clock = clock;
			Vital = vital;
			Floor = floor;
			Extra = extra;
		}

		public bool HitsCombat(Rectangle r) => r.Intersects(Combat);

		public bool HitsHud(Rectangle r) =>
			r.Intersects(Clock)
			|| r.Intersects(Vital)
			|| r.Intersects(Floor)
			|| (!Extra.IsEmpty && r.Intersects(Extra));

		public bool IsClear(Rectangle r) => !HitsCombat(r) && !HitsHud(r);
	}

	private readonly Slot[] _slots;

	/// <summary>本帧已摆放的矿洞气泡矩形（固定数组复用，0 堆分配）。</summary>
	private readonly Rectangle[] _placed = new Rectangle[MaxSlots];

	private Func<Rectangle>? _extraAvoidRect;

	private int _placedCount;

	public MineBubbleOverlay(Func<Rectangle>? extraAvoidRect = null)
	{
		_extraAvoidRect = extraAvoidRect;
		_slots = new Slot[MaxSlots];
		for (int i = 0; i < MaxSlots; i++)
		{
			_slots[i] = new Slot();
		}
	}

	/// <summary>可选附加避让矩形（如左上角活跃战术胶囊），实时避让防止与矿洞气泡重叠。</summary>
	public Func<Rectangle>? ExtraAvoidRect
	{
		get => _extraAvoidRect;
		set => _extraAvoidRect = value;
	}

	/// <summary>弹出一条战斗轻量气泡；同一 NPC 自动覆盖旧槽，满 4 条时淘汰最旧非危急槽。</summary>
	public void Show(NPC npc, string text, bool urgent, int delayMs = 0, int durationMs = 3600)
	{
		if (npc == null || string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string clamped = MineBanterRules.ClampLine(text);
		if (clamped.Length == 0)
		{
			return;
		}
		int maxTextW = MaxBubbleWidth - (PadLeft + AvatarFrame + AvatarGap + PadRight);
		(string line1, string line2, int maxLineW, int lineH) = LayoutTwoLines(clamped, maxTextW);
		if (line1.Length == 0)
		{
			return;
		}

		Slot slot = AcquireSlot(npc, urgent);
		bool keepSmoothedPos = slot.Active && ReferenceEquals(slot.Npc, npc) && slot.HasPos && delayMs <= 0;
		Vector2 prevPos = slot.Pos;

		slot.Active = true;
		slot.Npc = npc;
		slot.Line1 = line1;
		slot.Line2 = line2;
		slot.Urgent = urgent;
		slot.DelaySec = Math.Max(0, delayMs) / 1000f;
		slot.ElapsedSec = 0f;
		slot.DurationSec = Math.Clamp(durationMs > 0 ? durationMs : 3600, 1200, 8000) / 1000f;
		slot.OffMapSec = 0f;
		slot.LineH = lineH;
		slot.BoxW = Math.Clamp(PadLeft + AvatarFrame + AvatarGap + maxLineW + PadRight, 88, MaxBubbleWidth);
		int textH = line2.Length > 0 ? lineH * 2 - 2 : lineH;
		slot.BoxH = Math.Max(AvatarFrame + PadY * 2, textH + PadY * 2);
		slot.AccentBorder = ThemeColorFor(npc.Name);
		if (keepSmoothedPos)
		{
			slot.Pos = prevPos;
			slot.HasPos = true;
		}
		else
		{
			slot.HasPos = false;
			if (slot.DelaySec <= 0f && npc.currentLocation == Game1.currentLocation)
			{
				slot.Pos = HeadWorldPos(npc);
				slot.HasPos = true;
			}
		}
	}

	public void Clear()
	{
		for (int i = 0; i < MaxSlots; i++)
		{
			_slots[i].Reset();
		}
		_placedCount = 0;
	}

	/// <summary>推进倒计时与世界坐标指数阻尼跟随；单人开菜单/对话、暂停或过场剧情时自动暂停倒计时。</summary>
	public void Update(float dt)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			Clear();
			return;
		}
		if (Game1.paused || Game1.eventUp || (!Context.IsMultiplayer && (Game1.activeClickableMenu != null || Game1.dialogueUp)))
		{
			return;
		}
		float step = Math.Clamp(dt, 0f, 0.1f);
		float lerpFactor = 1f - MathF.Exp(-DampingRate * step);

		for (int i = 0; i < MaxSlots; i++)
		{
			Slot s = _slots[i];
			if (!s.Active)
			{
				continue;
			}
			NPC? npc = s.Npc;
			if (npc == null || npc.currentLocation == null)
			{
				s.Reset();
				continue;
			}
			if (npc.currentLocation != Game1.currentLocation)
			{
				s.OffMapSec += step;
				if (s.OffMapSec >= OffLocationGraceSec)
				{
					s.Reset();
				}
				continue;
			}
			s.OffMapSec = 0f;

			if (s.DelaySec > 0f)
			{
				s.DelaySec -= step;
				if (s.DelaySec <= 0f)
				{
					s.DelaySec = 0f;
					s.Pos = HeadWorldPos(npc);
					s.HasPos = true;
				}
				continue;
			}

			s.ElapsedSec += step;
			if (s.ElapsedSec >= s.DurationSec)
			{
				s.Reset();
				continue;
			}

			Vector2 target = HeadWorldPos(npc);
			if (!s.HasPos || Vector2.DistanceSquared(s.Pos, target) > 384f * 384f)
			{
				s.Pos = target;
				s.HasPos = true;
			}
			else
			{
				s.Pos = Vector2.Lerp(s.Pos, target, lerpFactor);
			}
		}
	}

	/// <summary>在 HUD 层绘制所有就绪气泡（零稳态堆分配，强制避让战斗安全区、HUD、矿层数与战术胶囊）。</summary>
	public void Draw(SpriteBatch b)
	{
		if (!Context.IsWorldReady || !Game1.displayHUD || Game1.eventUp || Game1.activeClickableMenu != null || Game1.currentLocation == null)
		{
			return;
		}
		_placedCount = 0;

		int vw = Math.Max(1, Game1.uiViewport.Width);
		int vh = Math.Max(1, Game1.uiViewport.Height);
		Rectangle clockZone = new Rectangle(Math.Max(0, vw - ClockHudW), 0, Math.Min(ClockHudW, vw), Math.Min(ClockHudH, vh));
		Rectangle vitalZone = new Rectangle(Math.Max(0, vw - VitalHudW), Math.Max(0, vh - VitalHudH), Math.Min(VitalHudW, vw), Math.Min(VitalHudH, vh));
		Rectangle floorZone = new Rectangle(0, 0, Math.Min(FloorHudW, vw), Math.Min(FloorHudH, vh));
		Rectangle rawExtra = _extraAvoidRect?.Invoke() ?? Rectangle.Empty;
		Rectangle extraZone = rawExtra.IsEmpty ? Rectangle.Empty : Hearth.Inflate(rawExtra, 4);
		Vector2 playerUi = PlayerScreenCenter();
		Rectangle combatZone = BuildCombatZone(playerUi);
		AvoidZones zones = new AvoidZones(combatZone, clockZone, vitalZone, floorZone, extraZone);

		for (int i = 0; i < MaxSlots; i++)
		{
			Slot s = _slots[i];
			if (!s.Active || s.DelaySec > 0f || s.Npc == null)
			{
				continue;
			}
			if (s.Npc.currentLocation != Game1.currentLocation || s.Npc.IsInvisible)
			{
				continue;
			}
			float alpha = Math.Clamp(Math.Min(s.ElapsedSec / FadeInSec, (s.DurationSec - s.ElapsedSec) / FadeOutSec), 0f, 1f);
			if (alpha <= 0.01f)
			{
				continue;
			}
			Vector2 worldPos = s.HasPos ? s.Pos : HeadWorldPos(s.Npc);
			Vector2 anchor = WorldToUi(worldPos);
			Rectangle rect = PlaceSafely(anchor, s.BoxW, s.BoxH, vw, vh, playerUi, zones);
			if (_placedCount < MaxSlots)
			{
				_placed[_placedCount++] = rect;
			}
			DrawBubble(b, s, rect, anchor, vw, vh, alpha);
		}
	}

	private Slot AcquireSlot(NPC npc, bool urgent)
	{
		for (int i = 0; i < MaxSlots; i++)
		{
			if (_slots[i].Active && ReferenceEquals(_slots[i].Npc, npc))
			{
				return _slots[i];
			}
		}
		for (int i = 0; i < MaxSlots; i++)
		{
			if (!_slots[i].Active)
			{
				return _slots[i];
			}
		}
		int evict = 0;
		float bestRemaining = float.MaxValue;
		bool foundNonUrgent = false;
		for (int i = 0; i < MaxSlots; i++)
		{
			Slot c = _slots[i];
			if (urgent && c.Urgent && foundNonUrgent)
			{
				continue;
			}
			float rem = c.DelaySec + Math.Max(0f, c.DurationSec - c.ElapsedSec);
			if (!foundNonUrgent && !c.Urgent)
			{
				foundNonUrgent = true;
				evict = i;
				bestRemaining = rem;
			}
			else if (rem < bestRemaining)
			{
				evict = i;
				bestRemaining = rem;
			}
		}
		return _slots[evict];
	}

	private static Vector2 HeadWorldPos(NPC npc)
	{
		Point p = npc.StandingPixel;
		float spriteH = (npc.Sprite?.SpriteHeight ?? 32) * 4f * npc.Scale;
		return new Vector2(p.X, p.Y - spriteH + 16f);
	}

	private static Vector2 WorldToUi(Vector2 world) =>
		Utility.ModifyCoordinatesForUIScale(Game1.GlobalToLocal(Game1.viewport, world));

	private static Vector2 PlayerScreenCenter()
	{
		Point p = Game1.player.StandingPixel;
		Vector2 world = new Vector2(p.X, p.Y - 32f);
		return WorldToUi(world);
	}

	private static Rectangle BuildCombatZone(Vector2 playerUi)
	{
		float uiScale = Math.Max(0.25f, Game1.options.uiScale);
		float radiusPx = 3f * 64f * Game1.options.zoomLevel / uiScale;
		int r = (int)MathF.Ceiling(radiusPx);
		return new Rectangle((int)playerUi.X - r, (int)playerUi.Y - r, r * 2, r * 2);
	}

	private Rectangle PlaceSafely(
		Vector2 anchor,
		int w,
		int h,
		int vw,
		int vh,
		Vector2 playerUi,
		in AvoidZones zones)
	{
		int maxX = Math.Max(ScreenMargin, vw - w - ScreenMargin);
		int maxY = Math.Max(ScreenMargin, vh - h - ScreenMargin);

		Rectangle r = new Rectangle(
			Math.Clamp((int)MathF.Round(anchor.X) - w / 2, ScreenMargin, maxX),
			Math.Clamp((int)MathF.Round(anchor.Y) - h - 14, ScreenMargin, maxY),
			w,
			h);

		// 1. 强制避让玩家 3 格战斗半径：优先保持与说话人 X 对齐并做垂直位移（上沿/下沿），垂直装不下才做横向最小位移。
		if (zones.HitsCombat(r))
		{
			r = PushOutOfCombatZone(r, anchor, playerUi, zones, vw, vh, maxX, maxY);
		}

		// 2. 避让右上角时钟 HUD、右下角血条/体力条、左上角矿层数字与活跃战术胶囊（全分支严守 combatZone，优先保持 X 靠近说话人）。
		if (r.Intersects(zones.Clock))
		{
			r = PushOutOfHud(r, zones.Clock, anchor, zones, vw, vh, maxX, maxY);
		}
		if (r.Intersects(zones.Vital))
		{
			r = PushOutOfHud(r, zones.Vital, anchor, zones, vw, vh, maxX, maxY);
		}
		if (r.Intersects(zones.Floor))
		{
			r = PushOutOfHud(r, zones.Floor, anchor, zones, vw, vh, maxX, maxY);
		}
		if (!zones.Extra.IsEmpty && r.Intersects(zones.Extra))
		{
			r = PushOutOfHud(r, zones.Extra, anchor, zones, vw, vh, maxX, maxY);
		}

		// 3. 仅对真正矩形相交的同帧气泡做最小推离：优先保持原 X 纵向错开，其次贴合 combatZone 另一侧，再试最小横移。
		int stepDir = 0;
		for (int iter = 0; iter < MaxSlots; iter++)
		{
			if (!IntersectsPlaced(r, out Rectangle hit))
			{
				break;
			}
			int upY = hit.Y - h - BubbleGap;
			int downY = hit.Bottom + BubbleGap;
			Rectangle up = new Rectangle(r.X, upY, w, h);
			Rectangle down = new Rectangle(r.X, downY, w, h);
			bool preferDown = r.Y >= zones.Combat.Bottom;
			Rectangle firstV = preferDown ? down : up;
			Rectangle secondV = preferDown ? up : down;

			if (InBounds(firstV, maxX, maxY) && zones.IsClear(firstV) && !IntersectsPlaced(firstV, out _))
			{
				r = firstV;
				break;
			}
			if (InBounds(secondV, maxX, maxY) && zones.IsClear(secondV) && !IntersectsPlaced(secondV, out _))
			{
				r = secondV;
				break;
			}

			// 同列继续向同一方向叠放，不改变 X 防止把气泡甩离说话人。
			if (stepDir <= 0 && InBounds(up, maxX, maxY) && zones.IsClear(up) && up.Y != r.Y)
			{
				stepDir = -1;
				r = up;
				continue;
			}
			if (stepDir >= 0 && InBounds(down, maxX, maxY) && zones.IsClear(down) && down.Y != r.Y)
			{
				stepDir = 1;
				r = down;
				continue;
			}

			// 保持 X 不变，尝试放到 combatZone 另一侧紧贴边缘。
			int oppY = r.Y < zones.Combat.Center.Y ? zones.Combat.Bottom + BubbleGap : zones.Combat.Y - h - BubbleGap;
			Rectangle opp = new Rectangle(r.X, oppY, w, h);
			if (InBounds(opp, maxX, maxY) && zones.IsClear(opp) && !IntersectsPlaced(opp, out _))
			{
				r = opp;
				break;
			}

			// 垂直确实装不下，才围绕相交矩形做最小横向位移。
			Rectangle hLeft = new Rectangle(hit.X - w - BubbleGap, r.Y, w, h);
			Rectangle hRight = new Rectangle(hit.Right + BubbleGap, r.Y, w, h);
			bool leftCloser = MathF.Abs(hLeft.Center.X - anchor.X) <= MathF.Abs(hRight.Center.X - anchor.X);
			Rectangle hFirst = leftCloser ? hLeft : hRight;
			Rectangle hSecond = leftCloser ? hRight : hLeft;
			if (InBounds(hFirst, maxX, maxY) && zones.IsClear(hFirst) && !IntersectsPlaced(hFirst, out _))
			{
				r = hFirst;
				break;
			}
			if (InBounds(hSecond, maxX, maxY) && zones.IsClear(hSecond) && !IntersectsPlaced(hSecond, out _))
			{
				r = hSecond;
				break;
			}

			Rectangle corner = PickSafeCorner(w, h, vw, vh, maxX, maxY, anchor, zones);
			if (!zones.HitsCombat(corner) && !IntersectsPlaced(corner, out _))
			{
				r = corner;
			}
			break;
		}

		return new Rectangle(Math.Clamp(r.X, ScreenMargin, maxX), Math.Clamp(r.Y, ScreenMargin, maxY), w, h);
	}

	private Rectangle PushOutOfCombatZone(
		Rectangle initial,
		Vector2 anchor,
		Vector2 playerUi,
		in AvoidZones zones,
		int vw,
		int vh,
		int maxX,
		int maxY)
	{
		int w = initial.Width;
		int h = initial.Height;
		int clampedX = Math.Clamp(initial.X, ScreenMargin, maxX);
		int clampedY = Math.Clamp(initial.Y, ScreenMargin, maxY);

		Rectangle cTop = new Rectangle(clampedX, zones.Combat.Y - h - BubbleGap, w, h);
		Rectangle cBottom = new Rectangle(clampedX, zones.Combat.Bottom + BubbleGap, w, h);

		// NPC 在战斗圈偏下方时优先紧贴 combatZone 下沿（脚下），否则优先紧贴上沿（头顶），全程优先保持与说话人 X 对齐。
		bool npcLower = anchor.Y > playerUi.Y;
		Rectangle primaryV = npcLower ? cBottom : cTop;
		int primaryDir = npcLower ? 1 : -1;
		Rectangle secondaryV = npcLower ? cTop : cBottom;
		int secondaryDir = npcLower ? -1 : 1;

		// 第一轮：严格保持与说话人 X 对齐（0 横向漂移），先试主/次垂直位及其同列堆叠。
		if (InBounds(primaryV, maxX, maxY) && zones.IsClear(primaryV))
		{
			if (!IntersectsPlaced(primaryV, out _))
			{
				return primaryV;
			}
			if (TryStackVertically(primaryV, primaryDir, zones, maxX, maxY, out Rectangle stacked1))
			{
				return stacked1;
			}
		}
		if (InBounds(secondaryV, maxX, maxY) && zones.IsClear(secondaryV))
		{
			if (!IntersectsPlaced(secondaryV, out _))
			{
				return secondaryV;
			}
			if (TryStackVertically(secondaryV, secondaryDir, zones, maxX, maxY, out Rectangle stacked2))
			{
				return stacked2;
			}
		}

		// 第二轮：若垂直位仅轻微擦到角落 HUD（时钟/矿层/血条/胶囊），只做最小水平微调避开该 HUD，不把气泡甩出 combatZone 外侧。
		if (TryNudgeVerticalOutOfHud(primaryV, anchor.X, zones, maxX, maxY, requireNoPlaced: true, out Rectangle nudged1))
		{
			return nudged1;
		}
		if (TryNudgeVerticalOutOfHud(secondaryV, anchor.X, zones, maxX, maxY, requireNoPlaced: true, out Rectangle nudged2))
		{
			return nudged2;
		}

		// 第三轮：垂直上下都装不下时，才做横向最小位移（选距离说话人中心更近的一侧）。
		Rectangle cLeft = new Rectangle(zones.Combat.X - w - BubbleGap, clampedY, w, h);
		Rectangle cRight = new Rectangle(zones.Combat.Right + BubbleGap, clampedY, w, h);
		bool preferRight = MathF.Abs(cRight.Center.X - anchor.X) < MathF.Abs(cLeft.Center.X - anchor.X)
			|| (MathF.Abs(cRight.Center.X - anchor.X) == MathF.Abs(cLeft.Center.X - anchor.X) && anchor.X >= playerUi.X);
		Rectangle cSidePrimary = preferRight ? cRight : cLeft;
		Rectangle cSideSecondary = preferRight ? cLeft : cRight;

		if (InBounds(cSidePrimary, maxX, maxY) && zones.IsClear(cSidePrimary) && !IntersectsPlaced(cSidePrimary, out _))
		{
			return cSidePrimary;
		}
		if (InBounds(cSideSecondary, maxX, maxY) && zones.IsClear(cSideSecondary) && !IntersectsPlaced(cSideSecondary, out _))
		{
			return cSideSecondary;
		}

		// 第四轮：放宽同帧气泡碰撞（交由 Step 3 最小错开），依然严格垂直优先并严守全部安全区。
		if (InBounds(primaryV, maxX, maxY) && zones.IsClear(primaryV))
		{
			return primaryV;
		}
		if (InBounds(secondaryV, maxX, maxY) && zones.IsClear(secondaryV))
		{
			return secondaryV;
		}
		if (TryNudgeVerticalOutOfHud(primaryV, anchor.X, zones, maxX, maxY, requireNoPlaced: false, out Rectangle nudgedRelaxed1))
		{
			return nudgedRelaxed1;
		}
		if (TryNudgeVerticalOutOfHud(secondaryV, anchor.X, zones, maxX, maxY, requireNoPlaced: false, out Rectangle nudgedRelaxed2))
		{
			return nudgedRelaxed2;
		}
		if (InBounds(cSidePrimary, maxX, maxY) && zones.IsClear(cSidePrimary))
		{
			return cSidePrimary;
		}
		if (InBounds(cSideSecondary, maxX, maxY) && zones.IsClear(cSideSecondary))
		{
			return cSideSecondary;
		}

		// 极端小屏兜底：绝不退回压矿层数字或 combatZone，选距说话人最近的安全角。
		return PickSafeCorner(w, h, vw, vh, maxX, maxY, anchor, zones);
	}

	private bool TryStackVertically(Rectangle start, int dir, in AvoidZones zones, int maxX, int maxY, out Rectangle result)
	{
		Rectangle cur = start;
		for (int step = 0; step < MaxSlots; step++)
		{
			if (!IntersectsPlaced(cur, out Rectangle hit))
			{
				result = cur;
				return true;
			}
			int nextY = dir < 0 ? hit.Y - cur.Height - BubbleGap : hit.Bottom + BubbleGap;
			Rectangle next = new Rectangle(cur.X, nextY, cur.Width, cur.Height);
			if (!InBounds(next, maxX, maxY) || !zones.IsClear(next))
			{
				break;
			}
			cur = next;
		}
		if (!IntersectsPlaced(cur, out _))
		{
			result = cur;
			return true;
		}
		result = Rectangle.Empty;
		return false;
	}

	private bool TryNudgeVerticalOutOfHud(
		Rectangle cand,
		float anchorX,
		in AvoidZones zones,
		int maxX,
		int maxY,
		bool requireNoPlaced,
		out Rectangle result)
	{
		result = Rectangle.Empty;
		if (cand.Y < ScreenMargin || cand.Y > maxY || zones.HitsCombat(cand) || !zones.HitsHud(cand))
		{
			return false;
		}
		Rectangle blocking = zones.Clock.Intersects(cand)
			? zones.Clock
			: zones.Vital.Intersects(cand)
				? zones.Vital
				: zones.Floor.Intersects(cand)
					? zones.Floor
					: zones.Extra;
		if (blocking.IsEmpty)
		{
			return false;
		}
		Rectangle left = new Rectangle(blocking.X - cand.Width - BubbleGap, cand.Y, cand.Width, cand.Height);
		Rectangle right = new Rectangle(blocking.Right + BubbleGap, cand.Y, cand.Width, cand.Height);
		bool leftCloser = MathF.Abs(left.Center.X - anchorX) <= MathF.Abs(right.Center.X - anchorX);
		Rectangle first = leftCloser ? left : right;
		Rectangle second = leftCloser ? right : left;
		if (InBounds(first, maxX, maxY) && zones.IsClear(first) && (!requireNoPlaced || !IntersectsPlaced(first, out _)))
		{
			result = first;
			return true;
		}
		if (InBounds(second, maxX, maxY) && zones.IsClear(second) && (!requireNoPlaced || !IntersectsPlaced(second, out _)))
		{
			result = second;
			return true;
		}
		return false;
	}

	private Rectangle PushOutOfHud(
		Rectangle r,
		Rectangle hud,
		Vector2 anchor,
		in AvoidZones zones,
		int vw,
		int vh,
		int maxX,
		int maxY)
	{
		int w = r.Width;
		int h = r.Height;
		Rectangle cUp = new Rectangle(r.X, hud.Y - h - BubbleGap, w, h);
		Rectangle cDown = new Rectangle(r.X, hud.Bottom + BubbleGap, w, h);
		Rectangle cLeft = new Rectangle(hud.X - w - BubbleGap, r.Y, w, h);
		Rectangle cRight = new Rectangle(hud.Right + BubbleGap, r.Y, w, h);

		// 第一轮：在完全无冲突候选中选距说话人综合偏移最小的（加重水平漂移惩罚，优先保持 X 对齐）。
		if (TryPickClosestHudCandidate(cUp, cDown, cLeft, cRight, anchor, r.Center.Y, zones, maxX, maxY, requireNoPlaced: true, out Rectangle best))
		{
			return best;
		}
		// 第二轮：放宽同帧气泡碰撞交由 Step 3 错开，仍严守全部 HUD 与 combatZone。
		if (TryPickClosestHudCandidate(cUp, cDown, cLeft, cRight, anchor, r.Center.Y, zones, maxX, maxY, requireNoPlaced: false, out best))
		{
			return best;
		}

		// 兜底：选距说话人最近的安全角，绝不撞进 combatZone。
		return PickSafeCorner(w, h, vw, vh, maxX, maxY, anchor, zones);
	}

	private bool TryPickClosestHudCandidate(
		Rectangle cUp,
		Rectangle cDown,
		Rectangle cLeft,
		Rectangle cRight,
		Vector2 anchor,
		int refCenterY,
		in AvoidZones zones,
		int maxX,
		int maxY,
		bool requireNoPlaced,
		out Rectangle best)
	{
		best = Rectangle.Empty;
		float bestScore = float.MaxValue;
		EvaluateHudCandidate(cUp, anchor, refCenterY, zones, maxX, maxY, requireNoPlaced, ref best, ref bestScore);
		EvaluateHudCandidate(cDown, anchor, refCenterY, zones, maxX, maxY, requireNoPlaced, ref best, ref bestScore);
		EvaluateHudCandidate(cLeft, anchor, refCenterY, zones, maxX, maxY, requireNoPlaced, ref best, ref bestScore);
		EvaluateHudCandidate(cRight, anchor, refCenterY, zones, maxX, maxY, requireNoPlaced, ref best, ref bestScore);
		return bestScore < float.MaxValue;
	}

	private void EvaluateHudCandidate(
		Rectangle cand,
		Vector2 anchor,
		int refCenterY,
		in AvoidZones zones,
		int maxX,
		int maxY,
		bool requireNoPlaced,
		ref Rectangle best,
		ref float bestScore)
	{
		if (!InBounds(cand, maxX, maxY) || !zones.IsClear(cand))
		{
			return;
		}
		if (requireNoPlaced && IntersectsPlaced(cand, out _))
		{
			return;
		}
		float score = MathF.Abs(cand.Center.X - anchor.X) * 1.6f + MathF.Abs(cand.Center.Y - refCenterY);
		if (score < bestScore)
		{
			bestScore = score;
			best = cand;
		}
	}

	private Rectangle PickSafeCorner(
		int w,
		int h,
		int vw,
		int vh,
		int maxX,
		int maxY,
		Vector2 anchor,
		in AvoidZones zones)
	{
		// 左下安全角 (12, vh-h-12)、左上避开矿层/胶囊 (18, 146+)、顶中避开矿层/胶囊、底中避开血条。
		Rectangle bottomLeft = new Rectangle(Math.Clamp(12, ScreenMargin, maxX), Math.Clamp(vh - h - 12, ScreenMargin, maxY), w, h);
		int safeTopLeftY = Math.Max(146, !zones.Extra.IsEmpty ? zones.Extra.Bottom + BubbleGap : 146);
		Rectangle topLeftBelowHud = new Rectangle(Math.Clamp(18, ScreenMargin, maxX), Math.Clamp(safeTopLeftY, ScreenMargin, maxY), w, h);
		int topCenterX = Math.Clamp(Math.Max(zones.Floor.Right + BubbleGap, !zones.Extra.IsEmpty ? zones.Extra.Right + BubbleGap : 0), ScreenMargin, maxX);
		Rectangle topCenter = new Rectangle(topCenterX, ScreenMargin, w, h);
		int botCenterX = Math.Clamp(zones.Vital.X - w - BubbleGap, ScreenMargin, maxX);
		Rectangle bottomCenter = new Rectangle(botCenterX, Math.Clamp(vh - h - 12, ScreenMargin, maxY), w, h);

		Rectangle best = bottomLeft;
		int bestTier = -1;
		float bestDistSq = float.MaxValue;

		EvaluateCorner(bottomLeft, anchor, zones, ref best, ref bestTier, ref bestDistSq);
		EvaluateCorner(topLeftBelowHud, anchor, zones, ref best, ref bestTier, ref bestDistSq);
		EvaluateCorner(topCenter, anchor, zones, ref best, ref bestTier, ref bestDistSq);
		EvaluateCorner(bottomCenter, anchor, zones, ref best, ref bestTier, ref bestDistSq);
		return best;
	}

	private void EvaluateCorner(
		Rectangle cand,
		Vector2 anchor,
		in AvoidZones zones,
		ref Rectangle best,
		ref int bestTier,
		ref float bestDistSq)
	{
		bool clearCombat = !zones.HitsCombat(cand);
		bool clearHud = !zones.HitsHud(cand);
		bool clearPlaced = !IntersectsPlaced(cand, out _);
		int tier = clearCombat
			? (clearHud ? (clearPlaced ? 3 : 2) : 1)
			: 0;
		float dx = cand.Center.X - anchor.X;
		float dy = cand.Center.Y - anchor.Y;
		float distSq = dx * dx + dy * dy;
		if (tier > bestTier || (tier == bestTier && distSq < bestDistSq))
		{
			best = cand;
			bestTier = tier;
			bestDistSq = distSq;
		}
	}

	private static bool InBounds(Rectangle r, int maxX, int maxY) =>
		r.X >= ScreenMargin && r.Y >= ScreenMargin && r.X <= maxX && r.Y <= maxY;

	private bool IntersectsPlaced(Rectangle r, out Rectangle hit)
	{
		for (int i = 0; i < _placedCount; i++)
		{
			if (r.Intersects(_placed[i]))
			{
				hit = _placed[i];
				return true;
			}
		}
		hit = Rectangle.Empty;
		return false;
	}

	private static void DrawBubble(SpriteBatch b, Slot s, Rectangle r, Vector2 anchor, int vw, int vh, float alpha)
	{
		Color woodBase = Color.Lerp(Hearth.Bark, new Color(36, 22, 14), 0.45f);
		Color fill = woodBase * (0.86f * alpha);
		Color border;
		if (s.Urgent)
		{
			float pulse = 0.5f + 0.5f * MathF.Sin(s.ElapsedSec * 6f);
			border = Color.Lerp(UrgentRed, UrgentCoral, pulse) * alpha;
		}
		else
		{
			border = s.AccentBorder * (0.94f * alpha);
		}

		// 轻影 + 半透明深暖木纹底 + 低饱和主题色边（或危急脉冲红边）。
		Hearth.FillRounded(b, new Rectangle(r.X + 2, r.Y + 3, r.Width, r.Height), Color.Black * (0.28f * alpha), 8);
		Hearth.Bordered(b, r, fill, border, radius: 8, thickness: 2);
		// 内沿柔暖木纹高光，增加层次但不抢视线。
		Hearth.Fill(b, new Rectangle(r.X + 6, r.Y + 2, Math.Max(0, r.Width - 12), 2), Hearth.Sapling * (0.24f * alpha));
		// 动态尾标指向说话人：紧贴说话人方向，绝不固定画在中心指空气。
		DrawDynamicTail(b, r, anchor, fill, border, s.Urgent, vw, vh, alpha);

		// 左侧 16×16 迷你头像框（垂直居中）。
		int ax = r.X + PadLeft;
		int ay = r.Y + (r.Height - AvatarFrame) / 2;
		Rectangle frameRect = new Rectangle(ax, ay, AvatarFrame, AvatarFrame);
		Rectangle innerRect = new Rectangle(ax + 1, ay + 1, AvatarSize, AvatarSize);
		DrawMiniAvatar(b, s.Npc!, frameRect, innerRect, s.AccentBorder, alpha);

		// 右侧文字（最多 2 行，已预折行零分配）。
		int tx = frameRect.Right + AvatarGap;
		int textBlockH = s.Line2.Length > 0 ? s.LineH * 2 - 2 : s.LineH;
		int ty = r.Y + (r.Height - textBlockH) / 2 + 1;
		Color ink = TextCream * alpha;
		Color shadow = TextShadow * (0.65f * alpha);

		Hearth.Ink(b, s.Line1, new Vector2(tx + 1, ty + 1), shadow);
		Hearth.Ink(b, s.Line1, new Vector2(tx, ty), ink);
		if (s.Line2.Length > 0)
		{
			int ty2 = ty + s.LineH - 2;
			Hearth.Ink(b, s.Line2, new Vector2(tx + 1, ty2 + 1), shadow);
			Hearth.Ink(b, s.Line2, new Vector2(tx, ty2), ink);
		}

		// P0 危急感叹号角标（右上角紧凑像素标，全语言字体无关）。
		if (s.Urgent)
		{
			int bx = Math.Min(vw - 18, r.Right - 9);
			int by = Math.Max(2, r.Y - 6);
			Rectangle badge = new Rectangle(bx, by, 16, 16);
			Hearth.Bordered(b, badge, UrgentBadgeFill * alpha, UrgentBadgeRim * alpha, radius: 4, thickness: 2);
			Hearth.Fill(b, new Rectangle(badge.X + 7, badge.Y + 3, 2, 6), Color.White * alpha);
			Hearth.Fill(b, new Rectangle(badge.X + 7, badge.Y + 11, 2, 2), Color.White * alpha);
		}
	}

	private static void DrawDynamicTail(
		SpriteBatch b,
		Rectangle r,
		Vector2 anchor,
		Color fill,
		Color border,
		bool urgent,
		int vw,
		int vh,
		float alpha)
	{
		// 说话人远离屏幕外时不画尾标，杜绝指空墙。
		if (anchor.X < -48f || anchor.X > vw + 48f || anchor.Y < -48f || anchor.Y > vh + 48f)
		{
			return;
		}
		float horizDelta = MathF.Abs(anchor.X - r.Center.X);
		Color shadow = Color.Black * (0.24f * alpha);

		// 气泡被迫横移到远离说话人：仅在说话人接近同一水平带时画紧凑侧指角，否则隐藏尾标。
		if (horizDelta > r.Width * 0.75f)
		{
			if (horizDelta <= r.Width * 1.75f && anchor.Y >= r.Y - 64f && anchor.Y <= r.Bottom + 96f)
			{
				int minY = Math.Min(r.Center.Y, r.Y + 12);
				int maxY = Math.Max(r.Center.Y, r.Bottom - 12);
				int tailY = Math.Clamp((int)MathF.Round(anchor.Y + 16f), minY, maxY);
				if (anchor.X < r.Center.X)
				{
					if (r.X - TailSize >= 2)
					{
						DrawLeftTail(b, r.X, tailY, fill, border, shadow);
					}
				}
				else if (r.Right + TailSize <= vw - 2)
				{
					DrawRightTail(b, r.Right, tailY, fill, border, shadow);
				}
			}
			return;
		}

		int minX = Math.Min(r.Center.X, r.X + 20);
		int maxX = Math.Max(r.Center.X, r.Right - 20);
		if (r.Bottom <= anchor.Y + 36f)
		{
			if (r.Bottom + TailSize <= vh - 2)
			{
				int tailX = Math.Clamp((int)MathF.Round(anchor.X), minX, maxX);
				DrawBottomTail(b, tailX, r.Bottom, fill, border, shadow);
			}
		}
		else if (r.Y >= anchor.Y - 12f)
		{
			if (r.Y - TailSize >= 2)
			{
				int topMaxX = urgent ? Math.Max(minX, r.Right - 28) : maxX;
				int tailX = Math.Clamp((int)MathF.Round(anchor.X), minX, topMaxX);
				DrawTopTail(b, tailX, r.Y, fill, border, shadow);
			}
		}
	}

	private static void DrawBottomTail(SpriteBatch b, int tx, int y, Color fill, Color border, Color shadow)
	{
		Hearth.Fill(b, new Rectangle(tx - 3, y + 2, 10, 2), shadow);
		Hearth.Fill(b, new Rectangle(tx - 1, y + 4, 6, 2), shadow);
		Hearth.Fill(b, new Rectangle(tx + 1, y + 6, 2, 2), shadow);

		Hearth.Fill(b, new Rectangle(tx - 5, y, 2, 2), border);
		Hearth.Fill(b, new Rectangle(tx - 3, y, 6, 2), fill);
		Hearth.Fill(b, new Rectangle(tx + 3, y, 2, 2), border);

		Hearth.Fill(b, new Rectangle(tx - 3, y + 2, 2, 2), border);
		Hearth.Fill(b, new Rectangle(tx - 1, y + 2, 2, 2), fill);
		Hearth.Fill(b, new Rectangle(tx + 1, y + 2, 2, 2), border);

		Hearth.Fill(b, new Rectangle(tx - 1, y + 4, 2, 2), border);
	}

	private static void DrawTopTail(SpriteBatch b, int tx, int y, Color fill, Color border, Color shadow)
	{
		Hearth.Fill(b, new Rectangle(tx - 3, y - 2, 10, 2), shadow);
		Hearth.Fill(b, new Rectangle(tx - 1, y - 4, 6, 2), shadow);

		Hearth.Fill(b, new Rectangle(tx - 5, y - 2, 2, 2), border);
		Hearth.Fill(b, new Rectangle(tx - 3, y - 2, 6, 2), fill);
		Hearth.Fill(b, new Rectangle(tx + 3, y - 2, 2, 2), border);

		Hearth.Fill(b, new Rectangle(tx - 3, y - 4, 2, 2), border);
		Hearth.Fill(b, new Rectangle(tx - 1, y - 4, 2, 2), fill);
		Hearth.Fill(b, new Rectangle(tx + 1, y - 4, 2, 2), border);

		Hearth.Fill(b, new Rectangle(tx - 1, y - 6, 2, 2), border);
	}

	private static void DrawLeftTail(SpriteBatch b, int x, int ty, Color fill, Color border, Color shadow)
	{
		Hearth.Fill(b, new Rectangle(x - 2, ty - 3, 2, 10), shadow);
		Hearth.Fill(b, new Rectangle(x - 4, ty - 1, 2, 6), shadow);

		Hearth.Fill(b, new Rectangle(x - 2, ty - 5, 2, 2), border);
		Hearth.Fill(b, new Rectangle(x - 2, ty - 3, 2, 6), fill);
		Hearth.Fill(b, new Rectangle(x - 2, ty + 3, 2, 2), border);

		Hearth.Fill(b, new Rectangle(x - 4, ty - 3, 2, 2), border);
		Hearth.Fill(b, new Rectangle(x - 4, ty - 1, 2, 2), fill);
		Hearth.Fill(b, new Rectangle(x - 4, ty + 1, 2, 2), border);

		Hearth.Fill(b, new Rectangle(x - 6, ty - 1, 2, 2), border);
	}

	private static void DrawRightTail(SpriteBatch b, int x, int ty, Color fill, Color border, Color shadow)
	{
		Hearth.Fill(b, new Rectangle(x + 2, ty - 3, 2, 10), shadow);
		Hearth.Fill(b, new Rectangle(x + 4, ty - 1, 2, 6), shadow);

		Hearth.Fill(b, new Rectangle(x, ty - 5, 2, 2), border);
		Hearth.Fill(b, new Rectangle(x, ty - 3, 2, 6), fill);
		Hearth.Fill(b, new Rectangle(x, ty + 3, 2, 2), border);

		Hearth.Fill(b, new Rectangle(x + 2, ty - 3, 2, 2), border);
		Hearth.Fill(b, new Rectangle(x + 2, ty - 1, 2, 2), fill);
		Hearth.Fill(b, new Rectangle(x + 2, ty + 1, 2, 2), border);

		Hearth.Fill(b, new Rectangle(x + 4, ty - 1, 2, 2), border);
	}

	private static void DrawMiniAvatar(SpriteBatch b, NPC npc, Rectangle frame, Rectangle inner, Color fallbackColor, float alpha)
	{
		Hearth.Fill(b, frame, Hearth.Bark * (0.95f * alpha));
		Texture2D? sheet = TryGetPortrait(npc);
		if (sheet != null)
		{
			// 准确区分标准 2 列多行立绘表（原版 128×192+/2x 256×384+/4x 512×768+）、单格正方形高清立绘（128×128/256×256）与单列竖图。
			int tileSize = ResolvePortraitTileSize(sheet.Width, sheet.Height);
			int crop = Math.Max(12, (int)(tileSize * 0.76f));
			int sx = (tileSize - crop) / 2;
			int sy = (int)(tileSize * 0.08f);
			Rectangle src = Rectangle.Intersect(new Rectangle(sx, sy, crop, crop), sheet.Bounds);
			if (src.Width > 0 && src.Height > 0)
			{
				b.Draw(sheet, inner, src, Color.White * alpha);
				return;
			}
		}
		// 无立绘安全降级：柔和低饱和圆标。
		Hearth.FillRounded(b, inner, fallbackColor * (0.9f * alpha), radius: 6);
		Hearth.Fill(b, new Rectangle(inner.X + 4, inner.Y + 4, 4, 4), Color.White * (0.35f * alpha));
	}

	private static int ResolvePortraitTileSize(int width, int height)
	{
		int minDim = Math.Min(width, height);
		if (minDim <= 0)
		{
			return 16;
		}
		// 单格正方形图（64×64、128×128、256×256、512×512）：整张即第 0 格，不按 2 列折半。
		if (width == height)
		{
			return Math.Clamp(width, 16, minDim);
		}
		// 横排图（如 128×64、256×128）：格高即单格边长。
		if (height < width)
		{
			return Math.Clamp(height, 16, minDim);
		}
		// 窄宽单列竖图（如 64×192）：格宽即单格边长。
		if (width < 128)
		{
			return Math.Clamp(width, 16, minDim);
		}
		// 高度超过宽度 2 倍：若整除 width 则按单列竖图取 width；若仅整除 width/2（如原版 2 列 5 行 128×320）仍按 2 列取 width/2。
		if (height > width * 2)
		{
			int tile = height % width == 0 ? width : width / 2;
			return Math.Clamp(tile, 16, minDim);
		}
		// 标准 2 列多行立绘网格（原版 128×192/128×256、2x 256×384/256×512、4x 512×768/512×1024）。
		return Math.Clamp(width / 2, 16, minDim);
	}

	private static Texture2D? TryGetPortrait(NPC npc)
	{
		try
		{
			Texture2D? sheet = npc.Portrait;
			return sheet is { IsDisposed: false, Width: > 0, Height: > 0 } ? sheet : null;
		}
		catch
		{
			return null;
		}
	}

	private static (string Line1, string Line2, int MaxWidth, int LineHeight) LayoutTwoLines(string clamped, int maxWidth)
	{
		SpriteFont? font = Game1.smallFont;
		string fixedText = Glyphs.Fix(clamped);
		if (font == null)
		{
			return (fixedText, "", Math.Min(maxWidth, fixedText.Length * 14), 24);
		}
		int lh = Math.Max(20, font.LineSpacing);
		float fullW = font.MeasureString(fixedText).X;
		if (fullW <= maxWidth)
		{
			return (fixedText, "", (int)MathF.Ceiling(fullW), lh);
		}

		int split = FitPrefixLength(font, fixedText, maxWidth);
		if (split <= 0)
		{
			split = 1;
		}
		// 拉丁语系尽量按空格换行，避免生硬切词。
		if (split < fixedText.Length && fixedText[split] != ' ')
		{
			int lastSpace = fixedText.LastIndexOf(' ', split - 1);
			if (lastSpace >= split / 2)
			{
				split = lastSpace;
			}
		}
		string line1 = fixedText.Substring(0, split).TrimEnd();
		string rest = fixedText.Substring(split).TrimStart();
		if (rest.Length == 0)
		{
			return (line1, "", (int)MathF.Ceiling(font.MeasureString(line1).X), lh);
		}

		string line2;
		float w2 = font.MeasureString(rest).X;
		if (w2 <= maxWidth)
		{
			line2 = rest;
		}
		else
		{
			string ellipsis = Glyphs.Fix("…");
			float room = Math.Max(16f, maxWidth - font.MeasureString(ellipsis).X);
			int take2 = FitPrefixLength(font, rest, room);
			line2 = rest.Substring(0, take2).TrimEnd() + ellipsis;
			w2 = font.MeasureString(line2).X;
		}

		float w1 = font.MeasureString(line1).X;
		int maxW = Math.Min(maxWidth, (int)MathF.Ceiling(Math.Max(w1, w2)));
		return (line1, line2, maxW, lh);
	}

	private static readonly StringBuilder MeasureBuf = new StringBuilder(64);

	private static int FitPrefixLength(SpriteFont font, string s, float maxWidth)
	{
		int lo = 1;
		int hi = s.Length;
		while (lo < hi)
		{
			int mid = (lo + hi + 1) / 2;
			MeasureBuf.Clear();
			MeasureBuf.Append(s, 0, mid);
			if (font.MeasureString(MeasureBuf).X <= maxWidth)
			{
				lo = mid;
			}
			else
			{
				hi = mid - 1;
			}
		}
		if (lo > 1 && lo < s.Length && char.IsHighSurrogate(s[lo - 1]))
		{
			lo--;
		}
		return lo;
	}

	private static Color ThemeColorFor(string? npcName)
	{
		string name = (npcName ?? "").Trim();
		if (name.Length == 0)
		{
			return Hearth.SlipEdge;
		}
		if (CharacterBorders.TryGetValue(name, out Color known))
		{
			return known;
		}
		// 稳定 FNV-1a 哈希映射到低饱和暖色域，兼容任意 SVE / 模组村民。
		uint h = 2166136261u;
		for (int i = 0; i < name.Length; i++)
		{
			h ^= char.ToLowerInvariant(name[i]);
			h *= 16777619u;
		}
		float hue = (h % 360u) / 360f;
		return MutedHsl(hue, sat: 0.34f, lum: 0.56f);
	}

	private static Color MutedHsl(float h, float sat, float lum)
	{
		float q = lum < 0.5f ? lum * (1f + sat) : lum + sat - lum * sat;
		float p = 2f * lum - q;
		float r = HueToRgb(p, q, h + 1f / 3f);
		float g = HueToRgb(p, q, h);
		float b = HueToRgb(p, q, h - 1f / 3f);
		return new Color((int)(r * 255f), (int)(g * 255f), (int)(b * 255f));
	}

	private static float HueToRgb(float p, float q, float t)
	{
		if (t < 0f)
		{
			t += 1f;
		}
		if (t > 1f)
		{
			t -= 1f;
		}
		if (t < 1f / 6f)
		{
			return p + (q - p) * 6f * t;
		}
		if (t < 0.5f)
		{
			return q;
		}
		if (t < 2f / 3f)
		{
			return p + (q - p) * (2f / 3f - t) * 6f;
		}
		return p;
	}
}
