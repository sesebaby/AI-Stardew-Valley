using System;
using System.Collections.Generic;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;

namespace AISV.UI.Companions;

/// <summary>
/// 下矿四象限战术轮盘 + 左上角 15 秒活跃战术紧凑提示条（完全零模态阻塞：不打开 activeClickableMenu，不暂停战斗）。
/// 键盘在矿洞/火山/火山口按住 <see cref="ModConfig.KeyTacticsWheel"/>（默认 G）即时展开、松开确认；
/// 手柄仅在矿洞/火山/火山口且有同伴时拦截 LB：按下即消费防首帧切武器，&lt; 11 tick（~183ms）松开时手动补切工具栏，
/// 长按 ≥ 11 tick 展开轮盘并消费释放事件，真正做到零冲突。
/// </summary>
public sealed class TacticsWheelOverlay
{
	private const int LbHoldThresholdTicks = 11;

	private const float MouseCancelRadius = 36f;

	private const float StickDeadzone = 0.35f;

	private const int CardW = 136;

	private const int CardH = 62;

	private const int HubW = 108;

	private const int HubH = 54;

	private const int CardGap = 12;

	private const int OuterPad = 12;

	private const int WheelOuterW = CardW * 2 + HubW + CardGap * 2 + OuterPad * 2;

	private const int WheelOuterH = CardH * 2 + HubH + CardGap * 2 + OuterPad * 2;

	private const int OctChamferX = 124;

	private const int OctChamferY = 66;

	private const float KeyBadgeBaseScale = 0.80f;

	private const float KeyBadgeMaxTextW = 42f;

	private const int CardTextMaxW = CardW - 14;

	private const int HubTextMaxW = HubW - 14;

	private const int HubTextMaxH = HubH - 10;

	private const int BadgeMaxW = 196;

	private const int BadgeMinW = 132;

	private const int BadgeH = 48;

	private const int BadgeTextMaxW = BadgeMaxW - 46;

	private const float MinCardScale = 0.72f;

	private const float MinHubScale = 0.68f;

	private const float MinBadgeScale = 0.72f;

	private const float GamepadHintScale = 0.78f;

	private const string GamepadHintText = "RS / B";

	private static readonly Color HealAccent = new Color(110, 192, 92);
	private static readonly Color HealGlow = new Color(76, 134, 62);

	private static readonly Color FocusAccent = new Color(255, 154, 60); // #FF9A3C 高对比暖橙金
	private static readonly Color FocusGlow = new Color(176, 86, 36);

	private static readonly Color GuardAccent = new Color(98, 152, 206);
	private static readonly Color GuardGlow = new Color(56, 94, 138);

	private static readonly Color RetreatAccent = new Color(228, 184, 78);
	private static readonly Color RetreatGlow = new Color(152, 118, 46);

	private static readonly Color HighlightGold = new Color(255, 220, 120);
	private static readonly Color CreamInk = new Color(254, 244, 220);
	private static readonly Color SoftCreamInk = new Color(224, 206, 176);
	private static readonly Color TextShadow = new Color(22, 12, 6);

	private static readonly PixelArt IconHeal = PixelArt.Of(
		PixelArt.Inks(('G', new Color(96, 186, 82)), ('L', new Color(172, 236, 146))),
		"...kkk...",
		"..kkGkk..",
		"..kGLGk..",
		"kkkGLGkkk",
		"kGLLLLLGk",
		"kkkGLGkkk",
		"..kGLGk..",
		"..kkGkk..",
		"...kkk...");

	private static readonly PixelArt IconFocus = PixelArt.Of(
		PixelArt.Inks(
			('o', new Color(255, 154, 60)),  // #FF9A3C 高对比暖橙金准星外圈
			('y', new Color(255, 214, 118)), // 明亮暖金刻度星芒
			('r', new Color(255, 108, 66)),  // 高饱和暖橙红十字准线
			('W', new Color(255, 250, 224))),
		"....y....",
		"..ooooo..",
		".oo.y.oo.",
		".o..r..o.",
		"yoyrWryoy",
		".o..r..o.",
		".oo.y.oo.",
		"..ooooo..",
		"....y....");

	private static readonly PixelArt IconGuard = PixelArt.Of(
		PixelArt.Inks(('B', new Color(68, 114, 168)), ('b', new Color(112, 166, 222)), ('w', new Color(206, 230, 250)), ('W', Color.White)),
		".kkkkkkk.",
		"kBBBBBBBk",
		"kBbbbbbBk",
		"kBbWWwbBk",
		"kBbbbbbBk",
		".kBbbbBk.",
		"..kBbBk..",
		"...kBk...",
		"....k....");

	private static readonly PixelArt IconRetreat = PixelArt.Of(
		PixelArt.Inks(('Y', new Color(238, 194, 86)), ('y', new Color(196, 142, 48))),
		".kk...kk.",
		".kYkkkYk.",
		".kY...Yk.",
		".kYYYYYk.",
		".kY...Yk.",
		".kYYYYYk.",
		".kY...Yk.",
		".kYYYYYk.",
		".kk...kk.");

	private struct CachedLabel
	{
		public string CardText;
		public Vector2 CardSize;
		public float CardScale;

		public string HubLine1;
		public string HubLine2;
		public Vector2 HubSize1;
		public Vector2 HubSize2;
		public float HubScale;

		public string BadgeText;
		public Vector2 BadgeSize;
		public float BadgeScale;
		public int BadgeWidth;
	}

	private readonly Func<ModConfig> _config;

	private readonly Func<IReadOnlyList<NPC>> _activeFollowers;

	private readonly Func<TacticState> _tactics;

	private readonly Action<TacticOrder> _applyTactic;

	private readonly Func<SButton, bool> _isDown;

	private readonly List<SButton> _parsedKeys = new List<SButton>(4);

	private readonly CachedLabel[] _labelCache = new CachedLabel[5];

	private string? _cachedKeySpec;

	private bool _textCacheReady;

	private LocalizedContentManager.LanguageCode _cachedLang;

	private SpriteFont? _cachedFont;

	private Vector2 _gamepadHintSize;

	private bool _keyBadgeCacheReady;

	private bool _cachedBadgeGamepad;

	private SButton _cachedBadgeKey = SButton.None;

	private SpriteFont? _cachedBadgeFont;

	private string _cachedBadgeText = "[G]";

	private Vector2 _cachedBadgeSize;

	private float _cachedBadgeScale = KeyBadgeBaseScale;

	private bool _wheelOpen;

	private bool _openedByGamepad;

	private SButton _activeKey = SButton.None;

	private bool _lbHeld;

	private int _lbPressTick;

	private bool _lbSuppressed;

	private bool _lbWheelOpened;

	private TacticOrder _hovered = TacticOrder.None;

	private float _openAnim;

	public TacticsWheelOverlay(
		Func<ModConfig> config,
		Func<IReadOnlyList<NPC>> activeFollowers,
		Func<TacticState> tactics,
		Action<TacticOrder> applyTactic,
		Func<SButton, bool> isDown)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_activeFollowers = activeFollowers ?? throw new ArgumentNullException(nameof(activeFollowers));
		_tactics = tactics ?? throw new ArgumentNullException(nameof(tactics));
		_applyTactic = applyTactic ?? throw new ArgumentNullException(nameof(applyTactic));
		_isDown = isDown ?? throw new ArgumentNullException(nameof(isDown));
	}

	public bool IsWheelOpen => _wheelOpen;

	/// <summary>当前左上角活跃战术胶囊的屏幕矩形（未显示时返回 <see cref="Rectangle.Empty"/>），供矿洞气泡避让。</summary>
	public Rectangle ActiveBadgeBounds
	{
		get
		{
			if (!TryGetActiveBadgeState(out TacticOrder active, out _, out bool inMine))
			{
				return Rectangle.Empty;
			}
			int w = BadgeMinW;
			SpriteFont? font = Game1.smallFont;
			if (font != null)
			{
				EnsureTextCache(font);
				w = _labelCache[(int)active].BadgeWidth;
			}
			int x = 18;
			int y = inMine ? 88 : 18;
			return new Rectangle(x, y, w, BadgeH);
		}
	}

	public void OnButtonPressed(SButton button, Action suppress)
	{
		if (!Context.IsWorldReady || !Context.IsPlayerFree || Game1.IsChatting || Game1.activeClickableMenu != null || Game1.dialogueUp || Game1.eventUp)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.CompanionModuleOn)
		{
			return;
		}
		if (_wheelOpen)
		{
			if (button is SButton.Escape or SButton.MouseRight or SButton.ControllerB)
			{
				suppress();
				CancelWheel();
				return;
			}
			// 轮盘展开期间拦截容易误触挥剑/吃食物/切工具栏/开菜单的交互键，保留 WASD / 左摇杆走位躲怪。
			if (button == _activeKey
				|| (_openedByGamepad && button == SButton.LeftShoulder)
				|| MatchesConfiguredKey(cfg.KeyTacticsWheel, button)
				|| IsWheelConflictButton(button))
			{
				suppress();
			}
			return;
		}
		if (!cfg.CrewMinesOn || !IsMineLocation(Game1.currentLocation) || _activeFollowers().Count == 0)
		{
			return;
		}

		// 手柄 LB：按下第 1 帧即消费阻止原版切工具栏；< 11 tick 短按松开时手动补切一次工具栏，长按则直接弹轮盘绝不切走武器。
		if (button == SButton.LeftShoulder)
		{
			suppress();
			_lbHeld = true;
			_lbPressTick = Game1.ticks;
			_lbSuppressed = true;
			_lbWheelOpened = false;
			return;
		}

		// 键盘快捷键（默认 G，支持逗号分隔多键）：仅矿洞/火山/火山口且开启同伴下矿时即时展开并消费。
		if (MatchesConfiguredKey(cfg.KeyTacticsWheel, button))
		{
			suppress();
			OpenWheel(byGamepad: false, key: button);
		}
	}

	public void OnButtonReleased(SButton button, Action suppress)
	{
		if (button == SButton.LeftShoulder && (_lbHeld || _lbWheelOpened || _lbSuppressed))
		{
			bool wasWheel = _lbWheelOpened;
			bool wasSuppressed = _lbSuppressed;
			int heldTicks = Game1.ticks - _lbPressTick;
			_lbHeld = false;
			_lbPressTick = 0;
			_lbSuppressed = false;
			_lbWheelOpened = false;
			if (wasWheel)
			{
				suppress();
				ConfirmAndClose();
			}
			else if (wasSuppressed && heldTicks < LbHoldThresholdTicks && IsPlayerFreeForToolbar())
			{
				Game1.player?.shiftToolbar(false);
			}
			return;
		}
		if (_wheelOpen && !_openedByGamepad && button == _activeKey)
		{
			suppress();
			ConfirmAndClose();
		}
	}

	public void Update()
	{
		if (!Context.IsWorldReady)
		{
			Clear();
			return;
		}
		ModConfig cfg = _config();
		bool playerFree = IsPlayerFreeForToolbar();
		bool canRun = playerFree && cfg.CompanionModuleOn && cfg.CrewMinesOn && IsMineLocation(Game1.currentLocation);

		// 手柄 LB 长按检测（≥ 11 ticks ≈ 183ms 弹出轮盘；提前松开若未触发 OnButtonReleased 则在此补切工具栏）。
		if (_lbHeld)
		{
			if (!canRun || _activeFollowers().Count == 0)
			{
				CancelWheel();
				return;
			}
			if (!_isDown(SButton.LeftShoulder))
			{
				bool wasWheel = _lbWheelOpened;
				bool wasSuppressed = _lbSuppressed;
				int heldTicks = Game1.ticks - _lbPressTick;
				_lbHeld = false;
				_lbPressTick = 0;
				_lbSuppressed = false;
				_lbWheelOpened = false;
				if (wasWheel)
				{
					ConfirmAndClose();
				}
				else if (wasSuppressed && heldTicks < LbHoldThresholdTicks && playerFree)
				{
					Game1.player?.shiftToolbar(false);
				}
				return;
			}
			if (!_lbWheelOpened && Game1.ticks - _lbPressTick >= LbHoldThresholdTicks)
			{
				_lbWheelOpened = true;
				_lbSuppressed = false;
				OpenWheel(byGamepad: true, key: SButton.LeftShoulder);
			}
		}

		if (!_wheelOpen)
		{
			_openAnim = 0f;
			return;
		}

		if (!canRun || _activeFollowers().Count == 0)
		{
			CancelWheel();
			return;
		}

		// 兜底：若松键事件因切窗或焦点丢失未触发，按实时按键状态收口。
		if (!_openedByGamepad && _activeKey != SButton.None && !_isDown(_activeKey))
		{
			ConfirmAndClose();
			return;
		}
		if (_openedByGamepad && !_isDown(SButton.LeftShoulder))
		{
			ConfirmAndClose();
			return;
		}

		_openAnim = Math.Min(1f, _openAnim + 0.16f);
		TacticOrder next = _openedByGamepad ? SampleGamepadDirection() : SampleKeyboardMouseDirection();
		if (next != _hovered)
		{
			if (next != TacticOrder.None)
			{
				Game1.playSound("shiny4");
			}
			_hovered = next;
		}
	}

	public void Draw(SpriteBatch b)
	{
		if (!Context.IsWorldReady || !Game1.displayHUD || Game1.eventUp || Game1.activeClickableMenu != null)
		{
			return;
		}
		DrawActiveBadge(b);
		if (_wheelOpen)
		{
			DrawWheel(b);
		}
	}

	public void Clear()
	{
		_wheelOpen = false;
		_openedByGamepad = false;
		_activeKey = SButton.None;
		_lbHeld = false;
		_lbPressTick = 0;
		_lbSuppressed = false;
		_lbWheelOpened = false;
		_hovered = TacticOrder.None;
		_openAnim = 0f;
	}

	private void OpenWheel(bool byGamepad, SButton key)
	{
		_wheelOpen = true;
		_openedByGamepad = byGamepad;
		_activeKey = key;
		_hovered = TacticOrder.None;
		_openAnim = 0.25f;
		Game1.playSound("shwip");
	}

	private void CancelWheel()
	{
		_wheelOpen = false;
		_openedByGamepad = false;
		_activeKey = SButton.None;
		_lbHeld = false;
		_lbPressTick = 0;
		_lbSuppressed = false;
		_lbWheelOpened = false;
		_hovered = TacticOrder.None;
		_openAnim = 0f;
	}

	private void ConfirmAndClose()
	{
		TacticOrder picked = _hovered;
		CancelWheel();
		if (picked != TacticOrder.None)
		{
			Game1.playSound("drumkit6");
			_applyTactic(picked);
		}
	}

	private TacticOrder SampleGamepadDirection()
	{
		GamePadState pad = Game1.input.GetGamePadState();
		if (pad.IsConnected)
		{
			// 优先右摇杆，其次左摇杆（MonoGame 摇杆 +Y 向上，-Y 向下）。
			Vector2 rs = pad.ThumbSticks.Right;
			if (rs.LengthSquared() >= StickDeadzone * StickDeadzone)
			{
				return QuadrantFromStick(rs);
			}
			Vector2 ls = pad.ThumbSticks.Left;
			if (ls.LengthSquared() >= StickDeadzone * StickDeadzone)
			{
				return QuadrantFromStick(ls);
			}
		}
		// 十字键读 SMAPI 原始按压态，避免被 OnButtonPressed 消费后 GamePadState 读不到方向。
		if (_isDown(SButton.DPadUp))
		{
			return TacticOrder.Heal;
		}
		if (_isDown(SButton.DPadRight))
		{
			return TacticOrder.Focus;
		}
		if (_isDown(SButton.DPadDown))
		{
			return TacticOrder.Guard;
		}
		if (_isDown(SButton.DPadLeft))
		{
			return TacticOrder.Retreat;
		}
		return TacticOrder.None;
	}

	private static TacticOrder SampleKeyboardMouseDirection()
	{
		float cx = Game1.uiViewport.Width * 0.5f;
		float cy = Game1.uiViewport.Height * 0.5f;
		float dx = Game1.getMouseX() - cx;
		float dy = Game1.getMouseY() - cy;
		if (dx * dx + dy * dy < MouseCancelRadius * MouseCancelRadius)
		{
			return TacticOrder.None;
		}
		if (MathF.Abs(dx) >= MathF.Abs(dy))
		{
			return dx > 0f ? TacticOrder.Focus : TacticOrder.Retreat;
		}
		return dy < 0f ? TacticOrder.Heal : TacticOrder.Guard;
	}

	private static TacticOrder QuadrantFromStick(Vector2 stick)
	{
		if (MathF.Abs(stick.X) >= MathF.Abs(stick.Y))
		{
			return stick.X > 0f ? TacticOrder.Focus : TacticOrder.Retreat;
		}
		return stick.Y > 0f ? TacticOrder.Heal : TacticOrder.Guard;
	}

	private void DrawWheel(SpriteBatch b)
	{
		SpriteFont? font = Game1.smallFont;
		if (font == null)
		{
			return;
		}
		EnsureTextCache(font);

		int vw = Math.Max(1, Game1.uiViewport.Width);
		int vh = Math.Max(1, Game1.uiViewport.Height);
		int cx = vw / 2;
		int cy = vh / 2;
		float alpha = Math.Clamp(_openAnim, 0.2f, 1f);

		// 半透明切角八边形木质罗盘底盘（外框底色真实 alpha 0.78f，削去四角大块空地，开轮盘时仍能隐约看清玩家与怪物）。
		Rectangle outer = new Rectangle(cx - WheelOuterW / 2, cy - WheelOuterH / 2, WheelOuterW, WheelOuterH);
		Color ringFill = Color.Lerp(Hearth.Bark, new Color(34, 20, 12), 0.45f) * (0.78f * alpha);
		Color ringRim = Hearth.Timber * (0.94f * alpha);
		DrawOctagonFill(b, new Rectangle(outer.X + 3, outer.Y + 5, outer.Width, outer.Height), OctChamferX, OctChamferY, Color.Black * (0.18f * alpha));
		DrawOctagonFill(b, Hearth.Inflate(outer, -3), OctChamferX - 5, OctChamferY - 3, ringFill);
		DrawOctagonBorder(b, outer, OctChamferX, OctChamferY, ringRim, thickness: 3);
		DrawOctagonBorder(b, Hearth.Inflate(outer, -6), OctChamferX - 4, OctChamferY - 2, Hearth.Sapling * (0.32f * alpha), thickness: 2);

		// 四象限卡片布局（紧贴切角八边形木质罗盘内圈，留足 12px 通道放暖金辐条与指向三角）。
		Rectangle rHeal = new Rectangle(cx - CardW / 2, cy - HubH / 2 - CardGap - CardH, CardW, CardH);
		Rectangle rGuard = new Rectangle(cx - CardW / 2, cy + HubH / 2 + CardGap, CardW, CardH);
		Rectangle rRetreat = new Rectangle(cx - HubW / 2 - CardGap - CardW, cy - CardH / 2, CardW, CardH);
		Rectangle rFocus = new Rectangle(cx + HubW / 2 + CardGap, cy - CardH / 2, CardW, CardH);
		Rectangle hub = new Rectangle(cx - HubW / 2, cy - HubH / 2, HubW, HubH);

		// 4 条低调暖金细辐条连接中心轮毂与四张战术卡，并点缀 4 道极淡对角罗盘刻度线。
		DrawCompassSpokes(b, outer, hub, rHeal, rFocus, rGuard, rRetreat, cx, cy, _hovered, alpha);

		TacticOrder activeNow = _tactics().Active(Game1.ticks);
		DrawQuadrant(b, font, rHeal, TacticOrder.Heal, IconHeal, HealAccent, HealGlow, activeNow == TacticOrder.Heal, alpha);
		DrawQuadrant(b, font, rFocus, TacticOrder.Focus, IconFocus, FocusAccent, FocusGlow, activeNow == TacticOrder.Focus, alpha);
		DrawQuadrant(b, font, rGuard, TacticOrder.Guard, IconGuard, GuardAccent, GuardGlow, activeNow == TacticOrder.Guard, alpha);
		DrawQuadrant(b, font, rRetreat, TacticOrder.Retreat, IconRetreat, RetreatAccent, RetreatGlow, activeNow == TacticOrder.Retreat, alpha);

		// 中心轮毂：未悬停显示“松开取消”；悬停任意象限时显示该象限大号彩色图标 + 极简按键徽标（[G] ↑ / [LB] ↑），不重复文案。
		bool hasHover = _hovered != TacticOrder.None;
		Color hubFill = hasHover
			? Color.Lerp(Hearth.Bark, AccentOf(_hovered), 0.24f) * (0.94f * alpha)
			: Color.Lerp(Hearth.Bark, new Color(46, 28, 18), 0.35f) * (0.92f * alpha);
		Color hubBorder = hasHover ? HighlightGold * alpha : Hearth.SlipEdge * (0.9f * alpha);
		Hearth.Bordered(b, hub, hubFill, hubBorder, radius: 12, thickness: hasHover ? 3 : 2);
		Hearth.Fill(b, new Rectangle(hub.X + 8, hub.Y + 3, hub.Width - 16, 2), (hasHover ? HighlightGold : Hearth.Sapling) * (0.32f * alpha));

		Color centerShadow = TextShadow * (0.60f * alpha);
		if (hasHover)
		{
			DrawHubPointer(b, hub, cx, cy, _hovered, alpha);
			DrawHoveredHubContent(b, font, hub, _hovered, alpha, centerShadow);
		}
		else
		{
			ref readonly CachedLabel cancel = ref _labelCache[(int)TacticOrder.None];
			Color centerColor = SoftCreamInk * alpha;
			if (cancel.HubLine2.Length == 0)
			{
				DrawCenteredScaled(b, font, cancel.HubLine1, cancel.HubSize1, cancel.HubScale, hub, centerColor, centerShadow);
			}
			else
			{
				float lineGap = -2f;
				float totalH = cancel.HubSize1.Y + cancel.HubSize2.Y + lineGap;
				float startY = hub.Y + (hub.Height - totalH) * 0.5f + 1f;
				DrawScaledText(b, font, cancel.HubLine1, new Vector2(hub.Center.X - cancel.HubSize1.X * 0.5f, startY), cancel.HubScale, centerColor, centerShadow);
				DrawScaledText(b, font, cancel.HubLine2, new Vector2(hub.Center.X - cancel.HubSize2.X * 0.5f, startY + cancel.HubSize1.Y + lineGap), cancel.HubScale, centerColor, centerShadow);
			}
		}

		// 手柄模式在轮盘正下方加一行极简提示（零分配预测量）。
		if (_openedByGamepad)
		{
			int pillW = (int)MathF.Ceiling(_gamepadHintSize.X) + 18;
			int pillH = Math.Max(22, (int)MathF.Ceiling(_gamepadHintSize.Y) + 4);
			int pillY = Math.Min(vh - pillH - 4, outer.Bottom + 6);
			Rectangle pill = new Rectangle(cx - pillW / 2, pillY, pillW, pillH);
			Hearth.Bordered(b, pill, ringFill, Hearth.SlipEdge * (0.78f * alpha), radius: 6, thickness: 2);
			DrawCenteredScaled(b, font, GamepadHintText, _gamepadHintSize, GamepadHintScale, pill, SoftCreamInk * alpha, centerShadow);
		}
	}

	private void DrawHoveredHubContent(SpriteBatch b, SpriteFont font, Rectangle hub, TacticOrder hovered, float alpha, Color shadow)
	{
		EnsureKeyBadgeCache(font);
		PixelArt icon = IconOf(hovered);
		const int iconScale = 3; // 9×9 @ 3x = 27×27 彩色大号图标
		int iconW = icon.Width * iconScale;
		int iconH = icon.Height * iconScale;
		const int iconGap = 6;
		const int arrowGap = 4;
		const int arrowW = 10;

		int pillW = Math.Clamp((int)MathF.Ceiling(_cachedBadgeSize.X) + 8, 24, 52);
		int pillH = Math.Clamp((int)MathF.Ceiling(_cachedBadgeSize.Y) + 4, 24, 28);
		int totalW = iconW + iconGap + pillW + arrowGap + arrowW;
		int startX = hub.Center.X - totalW / 2;

		int iconX = startX;
		int iconY = hub.Center.Y - iconH / 2;
		icon.Draw(b, iconX, iconY, scale: iconScale, alpha: alpha);

		Rectangle keyPill = new Rectangle(iconX + iconW + iconGap, hub.Center.Y - pillH / 2, pillW, pillH);
		Color pillFill = new Color(24, 14, 8) * (0.82f * alpha);
		Color pillBorder = HighlightGold * (0.78f * alpha);
		Hearth.Fill(b, keyPill, pillFill);
		Hearth.HLine(b, keyPill.X, keyPill.Y, keyPill.Width, pillBorder, 1);
		Hearth.HLine(b, keyPill.X, keyPill.Bottom - 1, keyPill.Width, pillBorder, 1);
		Hearth.VLine(b, keyPill.X, keyPill.Y, keyPill.Height, pillBorder, 1);
		Hearth.VLine(b, keyPill.Right - 1, keyPill.Y, keyPill.Height, pillBorder, 1);
		DrawCenteredScaled(b, font, _cachedBadgeText, _cachedBadgeSize, _cachedBadgeScale, keyPill, CreamInk * alpha, shadow);

		// 极简像素上箭头 ↑（纯像素绘制，12 语言字体零缺字风险，直观表示松开确认）。
		int arrowCx = keyPill.Right + arrowGap + arrowW / 2;
		int arrowTopY = hub.Center.Y - 6;
		DrawPixelUpArrow(b, arrowCx, arrowTopY, HighlightGold * alpha, CreamInk * alpha, shadow);
	}

	private static void DrawPixelUpArrow(SpriteBatch b, int cx, int topY, Color gold, Color tip, Color shadow)
	{
		// 轻影
		Hearth.Fill(b, new Rectangle(cx, topY + 1, 2, 2), shadow);
		Hearth.Fill(b, new Rectangle(cx - 2, topY + 3, 6, 2), shadow);
		Hearth.Fill(b, new Rectangle(cx - 4, topY + 5, 10, 2), shadow);
		Hearth.Fill(b, new Rectangle(cx, topY + 7, 2, 6), shadow);
		// 主体（2px 像素台阶上箭头）
		Hearth.Fill(b, new Rectangle(cx - 1, topY, 2, 2), tip);
		Hearth.Fill(b, new Rectangle(cx - 3, topY + 2, 6, 2), gold);
		Hearth.Fill(b, new Rectangle(cx - 5, topY + 4, 10, 2), gold);
		Hearth.Fill(b, new Rectangle(cx - 1, topY + 6, 2, 6), gold);
	}

	private static void DrawCompassSpokes(
		SpriteBatch b,
		Rectangle outer,
		Rectangle hub,
		Rectangle rHeal,
		Rectangle rFocus,
		Rectangle rGuard,
		Rectangle rRetreat,
		int cx,
		int cy,
		TacticOrder hovered,
		float alpha)
	{
		// 4 条极淡对角罗盘辅助刻度线（从轮毂四角指向切角斜边中点，提升木质罗盘质感且不遮挡视线）。
		Color diagCol = Hearth.Sapling * (0.18f * alpha);
		int diagDx = OctChamferX / 2;
		int diagDy = OctChamferY / 2;
		Hearth.Line(b, new Vector2(hub.X + 4, hub.Y + 4), new Vector2(outer.X + diagDx, outer.Y + diagDy), diagCol, 2f);
		Hearth.Line(b, new Vector2(hub.Right - 4, hub.Y + 4), new Vector2(outer.Right - diagDx, outer.Y + diagDy), diagCol, 2f);
		Hearth.Line(b, new Vector2(hub.X + 4, hub.Bottom - 4), new Vector2(outer.X + diagDx, outer.Bottom - diagDy), diagCol, 2f);
		Hearth.Line(b, new Vector2(hub.Right - 4, hub.Bottom - 4), new Vector2(outer.Right - diagDx, outer.Bottom - diagDy), diagCol, 2f);

		// 4 条连接中心轮毂与四张战术卡的低调暖金细辐条（悬停对应象限时略微提亮）。
		Color idleOuter = Hearth.Bark * (0.45f * alpha);
		Color idleCore = Hearth.Honey * (0.40f * alpha);
		Color litOuter = HighlightGold * (0.30f * alpha);
		Color litCore = HighlightGold * (0.85f * alpha);

		// 上辐条（Heal）
		bool healLit = hovered == TacticOrder.Heal;
		int topLen = Math.Max(0, hub.Y - rHeal.Bottom + 4);
		Hearth.VLine(b, cx - 2, rHeal.Bottom - 2, topLen, healLit ? litOuter : idleOuter, 4);
		Hearth.VLine(b, cx - 1, rHeal.Bottom - 2, topLen, healLit ? litCore : idleCore, 2);

		// 下辐条（Guard）
		bool guardLit = hovered == TacticOrder.Guard;
		int botLen = Math.Max(0, rGuard.Y - hub.Bottom + 4);
		Hearth.VLine(b, cx - 2, hub.Bottom - 2, botLen, guardLit ? litOuter : idleOuter, 4);
		Hearth.VLine(b, cx - 1, hub.Bottom - 2, botLen, guardLit ? litCore : idleCore, 2);

		// 左辐条（Retreat）
		bool retreatLit = hovered == TacticOrder.Retreat;
		int leftLen = Math.Max(0, hub.X - rRetreat.Right + 4);
		Hearth.HLine(b, rRetreat.Right - 2, cy - 2, leftLen, retreatLit ? litOuter : idleOuter, 4);
		Hearth.HLine(b, rRetreat.Right - 2, cy - 1, leftLen, retreatLit ? litCore : idleCore, 2);

		// 右辐条（Focus）
		bool focusLit = hovered == TacticOrder.Focus;
		int rightLen = Math.Max(0, rFocus.X - hub.Right + 4);
		Hearth.HLine(b, hub.Right - 2, cy - 2, rightLen, focusLit ? litOuter : idleOuter, 4);
		Hearth.HLine(b, hub.Right - 2, cy - 1, rightLen, focusLit ? litCore : idleCore, 2);
	}

	private static void DrawOctagonFill(SpriteBatch b, Rectangle r, int cutX, int cutY, Color fill)
	{
		if (r.Width <= 0 || r.Height <= 0)
		{
			return;
		}
		int cx = Math.Clamp(cutX, 0, r.Width / 2 - 2);
		int cy = Math.Clamp(cutY, 0, r.Height / 2 - 2);
		int midH = r.Height - cy * 2;
		if (midH > 0)
		{
			Hearth.Fill(b, new Rectangle(r.X, r.Y + cy, r.Width, midH), fill);
		}
		// 2px 整像素水平条带填充上下切角：零重叠无双层叠色、零托管堆分配。
		const int step = 2;
		for (int dy = 0; dy < cy; dy += step)
		{
			int h = Math.Min(step, cy - dy);
			float frac = (cy - dy - h * 0.5f) / Math.Max(1, cy);
			int inset = ((int)MathF.Round(cx * frac) / 2) * 2;
			int w = r.Width - inset * 2;
			if (w <= 0)
			{
				continue;
			}
			Hearth.Fill(b, new Rectangle(r.X + inset, r.Y + dy, w, h), fill);
			Hearth.Fill(b, new Rectangle(r.X + inset, r.Bottom - dy - h, w, h), fill);
		}
	}

	private static void DrawOctagonBorder(SpriteBatch b, Rectangle r, int cutX, int cutY, Color color, int thickness)
	{
		if (r.Width <= 0 || r.Height <= 0 || thickness <= 0)
		{
			return;
		}
		int cx = Math.Clamp(cutX, 0, r.Width / 2 - 2);
		int cy = Math.Clamp(cutY, 0, r.Height / 2 - 2);
		int topW = Math.Max(0, r.Width - cx * 2);
		int sideH = Math.Max(0, r.Height - cy * 2);
		float halfT = thickness * 0.5f;

		// 四条直边
		Hearth.HLine(b, r.X + cx, r.Y, topW, color, thickness);
		Hearth.HLine(b, r.X + cx, r.Bottom - thickness, topW, color, thickness);
		Hearth.VLine(b, r.X, r.Y + cy, sideH, color, thickness);
		Hearth.VLine(b, r.Right - thickness, r.Y + cy, sideH, color, thickness);

		// 四条 45°/斜切边（按线宽居中对齐至直边中轴，四角严密无缝衔接）。
		Hearth.Line(b, new Vector2(r.X + halfT, r.Y + cy + 1f), new Vector2(r.X + cx + 1f, r.Y + halfT), color, thickness);
		Hearth.Line(b, new Vector2(r.Right - cx - 1f, r.Y + halfT), new Vector2(r.Right - halfT, r.Y + cy + 1f), color, thickness);
		Hearth.Line(b, new Vector2(r.Right - halfT, r.Bottom - cy - 1f), new Vector2(r.Right - cx - 1f, r.Bottom - halfT), color, thickness);
		Hearth.Line(b, new Vector2(r.X + cx + 1f, r.Bottom - halfT), new Vector2(r.X + halfT, r.Bottom - cy - 1f), color, thickness);
	}

	private void EnsureKeyBadgeCache(SpriteFont font)
	{
		if (_keyBadgeCacheReady
			&& _cachedBadgeGamepad == _openedByGamepad
			&& _cachedBadgeKey == _activeKey
			&& ReferenceEquals(_cachedBadgeFont, font))
		{
			return;
		}
		_keyBadgeCacheReady = true;
		_cachedBadgeGamepad = _openedByGamepad;
		_cachedBadgeKey = _activeKey;
		_cachedBadgeFont = font;

		string keyTag = _openedByGamepad ? "LB" : FormatShortKeyName(_activeKey);
		_cachedBadgeText = "[" + keyTag + "]";
		Vector2 raw = font.MeasureString(_cachedBadgeText);
		float scaleW = raw.X > 0f ? KeyBadgeMaxTextW / raw.X : KeyBadgeBaseScale;
		float scaleH = raw.Y > 0f ? 24f / raw.Y : KeyBadgeBaseScale;
		float scale = Math.Min(KeyBadgeBaseScale, Math.Min(scaleW, scaleH));
		_cachedBadgeScale = Math.Max(0.60f, scale);
		_cachedBadgeSize = raw * _cachedBadgeScale;
	}

	private static string FormatShortKeyName(SButton key)
	{
		switch (key)
		{
			case SButton.None:
				return "G";
			case SButton.LeftShoulder:
				return "LB";
			case SButton.RightShoulder:
				return "RB";
			case SButton.LeftTrigger:
				return "LT";
			case SButton.RightTrigger:
				return "RT";
			case SButton.LeftAlt:
			case SButton.RightAlt:
				return "ALT";
			case SButton.LeftControl:
			case SButton.RightControl:
				return "CTL";
			case SButton.LeftShift:
			case SButton.RightShift:
				return "SHF";
			case SButton.Tab:
				return "TAB";
			case SButton.Space:
				return "SPC";
			case SButton.MouseMiddle:
				return "M3";
			case SButton.MouseX1:
				return "M4";
			case SButton.MouseX2:
				return "M5";
			case >= SButton.D0 and <= SButton.D9:
				return ((char)('0' + (key - SButton.D0))).ToString();
		}
		string name = key.ToString();
		return name.Length <= 3 ? name.ToUpperInvariant() : name.Substring(0, 3).ToUpperInvariant();
	}

	private static void DrawHubPointer(SpriteBatch b, Rectangle hub, int cx, int cy, TacticOrder dir, float alpha)
	{
		Color gold = HighlightGold * alpha;
		Color tip = CreamInk * alpha;
		switch (dir)
		{
			case TacticOrder.Heal:
				Hearth.Fill(b, new Rectangle(cx - 5, hub.Y - 2, 10, 2), gold);
				Hearth.Fill(b, new Rectangle(cx - 3, hub.Y - 4, 6, 2), gold);
				Hearth.Fill(b, new Rectangle(cx - 1, hub.Y - 6, 2, 2), tip);
				break;
			case TacticOrder.Guard:
				Hearth.Fill(b, new Rectangle(cx - 5, hub.Bottom, 10, 2), gold);
				Hearth.Fill(b, new Rectangle(cx - 3, hub.Bottom + 2, 6, 2), gold);
				Hearth.Fill(b, new Rectangle(cx - 1, hub.Bottom + 4, 2, 2), tip);
				break;
			case TacticOrder.Focus:
				Hearth.Fill(b, new Rectangle(hub.Right, cy - 5, 2, 10), gold);
				Hearth.Fill(b, new Rectangle(hub.Right + 2, cy - 3, 2, 6), gold);
				Hearth.Fill(b, new Rectangle(hub.Right + 4, cy - 1, 2, 2), tip);
				break;
			case TacticOrder.Retreat:
				Hearth.Fill(b, new Rectangle(hub.X - 2, cy - 5, 2, 10), gold);
				Hearth.Fill(b, new Rectangle(hub.X - 4, cy - 3, 2, 6), gold);
				Hearth.Fill(b, new Rectangle(hub.X - 6, cy - 1, 2, 2), tip);
				break;
		}
	}

	private void DrawQuadrant(
		SpriteBatch b,
		SpriteFont font,
		Rectangle r,
		TacticOrder order,
		PixelArt icon,
		Color accent,
		Color glow,
		bool isCurrentActive,
		float alpha)
	{
		bool selected = _hovered == order;
		Color fill = selected
			? Color.Lerp(glow, Hearth.Amber, 0.25f) * (0.95f * alpha)
			: Color.Lerp(Hearth.Bark, glow, isCurrentActive ? 0.30f : 0.14f) * (0.88f * alpha);
		Color border = selected
			? HighlightGold * alpha
			: (isCurrentActive ? accent : Hearth.SlipEdge) * (0.90f * alpha);

		if (selected)
		{
			Hearth.FillRounded(b, Hearth.Inflate(r, 2), HighlightGold * (0.28f * alpha), radius: 10);
		}
		Hearth.Bordered(b, r, fill, border, radius: 8, thickness: selected ? 3 : 2);
		Hearth.Fill(b, new Rectangle(r.X + 6, r.Y + 3, r.Width - 12, 2), (selected ? HighlightGold : accent) * (0.40f * alpha));

		// 象限图标居中偏上（9×9 @ 2x = 18×18）。
		int iconX = r.Center.X - icon.Width;
		int iconY = r.Y + 8;
		icon.Draw(b, iconX, iconY, scale: 2, alpha: alpha);

		// 象限名称居中偏下（使用预计算真实缩放与截断缓存，零堆分配，12 语不截成半截）。
		ref readonly CachedLabel entry = ref _labelCache[(int)order];
		Rectangle labelRow = new Rectangle(r.X + 4, r.Y + 28, r.Width - 8, r.Height - 31);
		Color ink = (selected ? CreamInk : SoftCreamInk) * alpha;
		Color shadow = TextShadow * (0.62f * alpha);
		DrawCenteredScaled(b, font, entry.CardText, entry.CardSize, entry.CardScale, labelRow, ink, shadow);
	}

	private void DrawActiveBadge(SpriteBatch b)
	{
		if (!TryGetActiveBadgeState(out TacticOrder active, out float frac, out bool inMine))
		{
			return;
		}
		SpriteFont? font = Game1.smallFont;
		if (font == null)
		{
			return;
		}
		EnsureTextCache(font);
		ref readonly CachedLabel entry = ref _labelCache[(int)active];

		// 矿洞/火山左上角 (16,16) 原版会画矿层数字，顺移到 (18, 88) 避让楼层数字与 3 格战斗圈。
		int x = 18;
		int y = inMine ? 88 : 18;
		Rectangle capsule = new Rectangle(x, y, entry.BadgeWidth, BadgeH);

		Color accent = AccentOf(active);
		Color fill = Color.Lerp(Hearth.Bark, new Color(34, 20, 12), 0.45f) * 0.88f;
		Hearth.FillRounded(b, new Rectangle(capsule.X + 2, capsule.Y + 3, capsule.Width, capsule.Height), Color.Black * 0.25f, radius: 8);
		Hearth.Bordered(b, capsule, fill, accent * 0.94f, radius: 8, thickness: 2);
		Hearth.Fill(b, new Rectangle(capsule.X + 6, capsule.Y + 2, capsule.Width - 12, 2), accent * 0.35f);

		// 左侧战术小图标（18×18）。
		PixelArt icon = IconOf(active);
		icon.Draw(b, capsule.X + 10, capsule.Y + (capsule.Height - icon.Height * 2) / 2, scale: 2, alpha: 0.96f);

		// 右侧上行：预缓存短名称；下行：带深色底槽与 1px 暗边框的 15 秒实时缩短倒计时条。
		int contentX = capsule.X + 36;
		int contentW = capsule.Right - contentX - 10;
		float textBandH = 29f;
		float textY = capsule.Y + 3f + Math.Max(0f, (textBandH - entry.BadgeSize.Y) * 0.5f);
		DrawScaledText(b, font, entry.BadgeText, new Vector2(contentX, textY), entry.BadgeScale, CreamInk, TextShadow * 0.65f);

		Rectangle trackOuter = new Rectangle(contentX, capsule.Bottom - 11, Math.Max(20, contentW), 7);
		Rectangle track = new Rectangle(trackOuter.X + 1, trackOuter.Y + 1, Math.Max(2, trackOuter.Width - 2), Math.Max(2, trackOuter.Height - 2));
		Color trackBorder = new Color(12, 7, 4) * 0.92f;
		Hearth.HLine(b, trackOuter.X, trackOuter.Y, trackOuter.Width, trackBorder, 1);
		Hearth.HLine(b, trackOuter.X, trackOuter.Bottom - 1, trackOuter.Width, trackBorder, 1);
		Hearth.VLine(b, trackOuter.X, trackOuter.Y + 1, trackOuter.Height - 2, trackBorder, 1);
		Hearth.VLine(b, trackOuter.Right - 1, trackOuter.Y + 1, trackOuter.Height - 2, trackBorder, 1);
		Hearth.Fill(b, track, Color.Black * 0.45f);
		int fillW = (int)MathF.Round(track.Width * frac);
		if (fillW > 0)
		{
			Hearth.Fill(b, new Rectangle(track.X, track.Y, fillW, track.Height), accent);
			Hearth.Fill(b, new Rectangle(track.X, track.Y, fillW, 2), Color.White * 0.35f);
			if (fillW >= 3 && fillW < track.Width)
			{
				Hearth.Fill(b, new Rectangle(track.X + fillW - 1, track.Y, 1, track.Height), Color.White * 0.55f);
			}
		}
	}

	private bool TryGetActiveBadgeState(out TacticOrder active, out float frac, out bool inMine)
	{
		active = TacticOrder.None;
		frac = 0f;
		inMine = false;
		if (!Context.IsWorldReady || !Game1.displayHUD || Game1.eventUp || Game1.activeClickableMenu != null)
		{
			return false;
		}
		TacticState state = _tactics();
		active = state.Active(Game1.ticks);
		if (active == TacticOrder.None)
		{
			return false;
		}
		inMine = IsMineLocation(Game1.currentLocation);
		if (!inMine && _activeFollowers().Count == 0)
		{
			return false;
		}
		frac = state.RemainingFraction(Game1.ticks);
		return frac > 0f;
	}

	private void EnsureTextCache(SpriteFont font)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_textCacheReady && _cachedLang == lang && ReferenceEquals(_cachedFont, font))
		{
			return;
		}
		_cachedLang = lang;
		_cachedFont = font;
		_textCacheReady = true;

		string ellipsis = Glyphs.Fix("…");
		_labelCache[(int)TacticOrder.None] = BuildCachedLabel(font, Tr.Get("mine.tactic.cancel", "松开取消"), ellipsis);
		_labelCache[(int)TacticOrder.Heal] = BuildCachedLabel(font, LabelOf(TacticOrder.Heal), ellipsis);
		_labelCache[(int)TacticOrder.Focus] = BuildCachedLabel(font, LabelOf(TacticOrder.Focus), ellipsis);
		_labelCache[(int)TacticOrder.Guard] = BuildCachedLabel(font, LabelOf(TacticOrder.Guard), ellipsis);
		_labelCache[(int)TacticOrder.Retreat] = BuildCachedLabel(font, LabelOf(TacticOrder.Retreat), ellipsis);

		_gamepadHintSize = font.MeasureString(GamepadHintText) * GamepadHintScale;
	}

	private static CachedLabel BuildCachedLabel(SpriteFont font, string rawText, string ellipsis)
	{
		string fixedText = Glyphs.Fix(rawText ?? "");
		(string cardText, Vector2 cardSize, float cardScale) = FitSingleLine(font, fixedText, CardTextMaxW, MinCardScale, ellipsis);
		(string hubL1, string hubL2, Vector2 hubS1, Vector2 hubS2, float hubScale) = FitHubText(font, fixedText, HubTextMaxW, HubTextMaxH, ellipsis);
		(string badgeText, Vector2 badgeSize, float badgeScale) = FitSingleLine(font, fixedText, BadgeTextMaxW, MinBadgeScale, ellipsis);
		int badgeW = Math.Clamp((int)MathF.Ceiling(badgeSize.X) + 48, BadgeMinW, BadgeMaxW);

		return new CachedLabel
		{
			CardText = cardText,
			CardSize = cardSize,
			CardScale = cardScale,
			HubLine1 = hubL1,
			HubLine2 = hubL2,
			HubSize1 = hubS1,
			HubSize2 = hubS2,
			HubScale = hubScale,
			BadgeText = badgeText,
			BadgeSize = badgeSize,
			BadgeScale = badgeScale,
			BadgeWidth = badgeW
		};
	}

	private static (string Text, Vector2 Size, float Scale) FitSingleLine(
		SpriteFont font,
		string fixedText,
		float maxWidth,
		float minScale,
		string ellipsis)
	{
		if (fixedText.Length == 0)
		{
			return ("", Vector2.Zero, 1f);
		}
		Vector2 raw = font.MeasureString(fixedText);
		if (raw.X <= 0f)
		{
			return (fixedText, raw, 1f);
		}
		if (raw.X <= maxWidth)
		{
			return (fixedText, raw, 1f);
		}
		float fitScale = maxWidth / raw.X;
		if (fitScale >= minScale)
		{
			return (fixedText, raw * fitScale, fitScale);
		}

		// 缩至 minScale 仍超宽时才预截断，切语言时仅算一次。
		float ellipsisW = font.MeasureString(ellipsis).X * minScale;
		float room = Math.Max(8f, maxWidth - ellipsisW);
		int n = fixedText.Length;
		while (n > 1 && font.MeasureString(fixedText.Substring(0, n)).X * minScale > room)
		{
			n--;
		}
		if (n > 1 && n < fixedText.Length && char.IsHighSurrogate(fixedText[n - 1]))
		{
			n--;
		}
		string truncated = fixedText.Substring(0, n).TrimEnd() + ellipsis;
		return (truncated, font.MeasureString(truncated) * minScale, minScale);
	}

	private static (string Line1, string Line2, Vector2 Size1, Vector2 Size2, float Scale) FitHubText(
		SpriteFont font,
		string fixedText,
		float maxWidth,
		float maxHeight,
		string ellipsis)
	{
		if (fixedText.Length == 0)
		{
			return ("", "", Vector2.Zero, Vector2.Zero, 1f);
		}
		Vector2 raw = font.MeasureString(fixedText);
		if (raw.X <= maxWidth)
		{
			return (fixedText, "", raw, Vector2.Zero, 1f);
		}
		float singleScale = maxWidth / raw.X;
		if (singleScale >= 0.74f)
		{
			return (fixedText, "", raw * singleScale, Vector2.Zero, singleScale);
		}

		// 德/俄/西/法/英等较长词组优先按空格自然拆成居中两行，避免中心圆盘截成半截。
		int splitIdx = FindBalancedSpace(fixedText);
		if (splitIdx > 0 && splitIdx < fixedText.Length - 1)
		{
			string l1 = fixedText.Substring(0, splitIdx).TrimEnd();
			string l2 = fixedText.Substring(splitIdx + 1).TrimStart();
			if (l1.Length > 0 && l2.Length > 0)
			{
				Vector2 s1 = font.MeasureString(l1);
				Vector2 s2 = font.MeasureString(l2);
				float maxLineW = Math.Max(s1.X, s2.X);
				float twoH = Math.Max(s1.Y, s2.Y) * 1.85f;
				float scaleW = maxLineW > maxWidth ? maxWidth / maxLineW : 1f;
				float scaleH = twoH > maxHeight ? maxHeight / twoH : 1f;
				float twoScale = Math.Min(scaleW, scaleH);
				if (twoScale >= MinHubScale)
				{
					return (l1, l2, s1 * twoScale, s2 * twoScale, twoScale);
				}
			}
		}

		(string text, Vector2 size, float scale) = FitSingleLine(font, fixedText, maxWidth, MinHubScale, ellipsis);
		return (text, "", size, Vector2.Zero, scale);
	}

	private static int FindBalancedSpace(string text)
	{
		int mid = text.Length / 2;
		int best = -1;
		int bestDist = int.MaxValue;
		for (int i = 1; i < text.Length - 1; i++)
		{
			if (text[i] == ' ')
			{
				int dist = Math.Abs(i - mid);
				if (dist < bestDist)
				{
					bestDist = dist;
					best = i;
				}
			}
		}
		return best;
	}

	private static void DrawCenteredScaled(
		SpriteBatch b,
		SpriteFont font,
		string text,
		Vector2 size,
		float scale,
		Rectangle box,
		Color color,
		Color shadow)
	{
		if (text.Length == 0)
		{
			return;
		}
		Vector2 pos = new Vector2(box.Center.X - size.X * 0.5f, box.Center.Y - size.Y * 0.5f + 1f);
		DrawScaledText(b, font, text, pos, scale, color, shadow);
	}

	private static void DrawScaledText(
		SpriteBatch b,
		SpriteFont font,
		string text,
		Vector2 pos,
		float scale,
		Color color,
		Color shadow)
	{
		if (text.Length == 0)
		{
			return;
		}
		Vector2 p = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));
		b.DrawString(font, text, new Vector2(p.X + 1f, p.Y + 1f), shadow, 0f, Vector2.Zero, scale, SpriteEffects.None, 1f);
		b.DrawString(font, text, p, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 1f);
	}

	private static bool IsPlayerFreeForToolbar() =>
		Context.IsWorldReady
		&& Context.IsPlayerFree
		&& !Game1.IsChatting
		&& Game1.activeClickableMenu == null
		&& !Game1.dialogueUp
		&& !Game1.eventUp;

	private static bool IsWheelConflictButton(SButton button) => button switch
	{
		SButton.MouseLeft
		or SButton.MouseMiddle
		or SButton.MouseX1
		or SButton.MouseX2
		or SButton.DPadUp
		or SButton.DPadDown
		or SButton.DPadLeft
		or SButton.DPadRight
		or SButton.ControllerA
		or SButton.ControllerX
		or SButton.ControllerY
		or SButton.RightShoulder
		or SButton.LeftTrigger
		or SButton.RightTrigger
		or SButton.ControllerStart
		or SButton.ControllerBack
		or SButton.LeftStick
		or SButton.RightStick
		or SButton.C
		or SButton.X
		or SButton.Space
		or SButton.Tab
		or SButton.E
		or SButton.I
		or SButton.M
		or SButton.F
		or SButton.D0
		or SButton.D1
		or SButton.D2
		or SButton.D3
		or SButton.D4
		or SButton.D5
		or SButton.D6
		or SButton.D7
		or SButton.D8
		or SButton.D9
		or SButton.OemMinus
		or SButton.OemPlus => true,
		_ => false
	};

	private bool MatchesConfiguredKey(string? spec, SButton pressed)
	{
		string raw = spec ?? "";
		if (!string.Equals(raw, _cachedKeySpec, StringComparison.Ordinal))
		{
			_cachedKeySpec = raw;
			_parsedKeys.Clear();
			if (!string.IsNullOrWhiteSpace(raw))
			{
				string[] parts = raw.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
				for (int i = 0; i < parts.Length; i++)
				{
					if (Enum.TryParse(parts[i].Trim(), ignoreCase: true, out SButton parsed) && parsed != SButton.None)
					{
						_parsedKeys.Add(parsed);
					}
				}
			}
		}
		for (int i = 0; i < _parsedKeys.Count; i++)
		{
			if (_parsedKeys[i] == pressed)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsMineLocation(GameLocation? loc) =>
		loc is MineShaft or VolcanoDungeon or Caldera
		|| (loc != null && string.Equals(loc.Name, "Caldera", StringComparison.OrdinalIgnoreCase));

	public static string LabelOf(TacticOrder order) => order switch
	{
		TacticOrder.Heal => Tr.Get("mine.tactic.heal", "优先补血"),
		TacticOrder.Focus => Tr.Get("mine.tactic.focus", "集火目标"),
		TacticOrder.Guard => Tr.Get("mine.tactic.guard", "掩护断后"),
		TacticOrder.Retreat => Tr.Get("mine.tactic.retreat", "撤退找梯"),
		_ => ""
	};

	private static Color AccentOf(TacticOrder order) => order switch
	{
		TacticOrder.Heal => HealAccent,
		TacticOrder.Focus => FocusAccent,
		TacticOrder.Guard => GuardAccent,
		TacticOrder.Retreat => RetreatAccent,
		_ => Hearth.SlipEdge
	};

	private static PixelArt IconOf(TacticOrder order) => order switch
	{
		TacticOrder.Heal => IconHeal,
		TacticOrder.Focus => IconFocus,
		TacticOrder.Guard => IconGuard,
		_ => IconRetreat
	};
}
