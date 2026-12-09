using System;
using System.Collections.Generic;
using AISV.Core.Dialogue;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Store;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Menus;

namespace AISV.UI.Store;

/// <summary>
/// 农夫小超市高端大单自然语言议价与美食家探店面板（左右分栏、机械翻牌报价、满意度温度计、怀表耐心灯、红金火漆成交印章）。
/// </summary>
public sealed class BargainMenu : IClickableMenu
{
	private const int MaxPitchChars = 240;
	private const double FlipIntervalMs = 60.0;

	private const int IdClose = 100;
	private const int IdChipBase = 200;
	private const int IdInput = 300;
	private const int IdSend = 400;
	private const int IdAccept = 401;
	private const int IdTagPrice = 402;
	private const int IdConfirmClose = 403;

	private static readonly string[] DigitStrings = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };

	private static readonly Dictionary<char, Color> ArtInks = PixelArt.Inks(
		('d', new Color(118, 72, 34)),
		('G', new Color(238, 194, 72)),
		('g', new Color(156, 140, 122)),
		('L', new Color(255, 232, 134)),
		('R', new Color(136, 22, 26)));

	private static readonly PixelArt WatchLit = PixelArt.Of(
		ArtInks,
		"....kkk....", "...kLLLk...", "....kGk....", "..kkGGGkk..", ".kGsssssGk.", "kGsssksssGk",
		"kGssskkksGk", "kGsssssssGk", "kGsswssssGk", ".kGsssssGk.", "..kkGGGkk..", "....kkk....");

	private static readonly PixelArt WatchSpent = PixelArt.Of(
		ArtInks,
		"....kkk....", "...kgggk...", "....kdk....", "..kkgggkk..", ".kgdddddgk.", "kgddkRdddgk",
		"kgdddkRddgk", "kgddddkddgk", "kgdddkdddgk", ".kgdddddgk.", "..kkgggkk..", "....kkk....");

	private readonly BargainRequest _req;
	private readonly BargainSessionState _session;
	private readonly string _npcId;
	private readonly string _npcDisplayName;
	private readonly ParsedItemData? _itemData;
	private readonly TextArea _input = new TextArea(MaxPitchChars)
	{
		Placeholder = Tr.Get("mart.bargain.ui.placeholder", "说说产地工艺、新鲜度、风味或礼貌诚意…（Enter 发送）")
	};

	private readonly int[] _shownDigits = new int[8];
	private readonly int[] _targetDigits = new int[8];
	private int _digitCount = 1;
	private int _displayOfferGold;
	private int _targetOfferGold;
	private double _flipElapsedMs;
	private int _lastOfferDelta;

	private float _displaySatisfaction;
	private float _sealAnimTimer;
	private bool _isSealed;
	private bool _processing;
	private bool _outcomeDispatched;
	private bool _compact;
	private bool _ultraShort;
	private int _thermoRight;

	private bool _backspaceHeld;
	private double _backspaceTimer;
	private TextBox? _padTextBox;

	private BargainRoundEntry? _lastRound;
	private string _lastReply;
	private int _logScroll;
	private readonly List<string> _cachedLogLines = new List<string>();
	private string _cachedLogSource = "";
	private int _cachedLogWidth;
	private readonly List<string> _cachedNoteLines = new List<string>();
	private string _cachedNoteSource = "";
	private int _cachedNoteWidth;
	private readonly List<string> _cachedRangeLines = new List<string>();
	private string _cachedRangeSource = "";
	private int _cachedRangeWidth;

	private readonly Rectangle[] _chipRects = new Rectangle[3];
	private readonly string[] _chipTitles = new string[3];
	private readonly string[] _chipPitches = new string[3];

	private Rectangle _panel, _customerCard, _portraitRect, _meterCard, _thermoTubeRect, _thermoBulbRect, _watchAreaRect, _itemCard, _itemIconRect;
	private Rectangle _quoteCard, _logCard, _sendButton, _acceptButton, _tagPriceButton, _confirmCloseButton;

	public BargainMenu(BargainRequest req)
	{
		_req = req ?? throw new ArgumentNullException(nameof(req));
		_session = req.Session ?? throw new ArgumentNullException(nameof(req.Session));
		_npcId = !string.IsNullOrWhiteSpace(_session.NpcName) ? _session.NpcName : req.Customer?.Name ?? "";
		_npcDisplayName = !string.IsNullOrWhiteSpace(req.Customer?.displayName) ? req.Customer.displayName : _npcId;
		try { _itemData = !string.IsNullOrWhiteSpace(_session.ItemId) ? ItemRegistry.GetData(_session.ItemId) ?? ItemRegistry.GetDataOrErrorItem(_session.ItemId) : null; }
		catch { _itemData = null; }

		_displaySatisfaction = Math.Clamp(_session.Satisfaction, 0, 100);
		_displayOfferGold = Math.Max(0, _session.CurrentOfferGold);
		_targetOfferGold = _displayOfferGold;
		SyncDigits(_displayOfferGold, immediate: true);

		if (_session.Rounds.Count > 0)
		{
			_lastRound = _session.Rounds[^1];
			_lastReply = _lastRound.AiReply;
		}
		else
		{
			_lastReply = _session.CustomerKind == BargainCustomerKind.GourmetCritic
				? Tr.Get("mart.bargain.ui.openingCritic", "听说你们小店藏着好货，不妨说说它的火候、来历与风味。")
				: Tr.Get("mart.bargain.ui.openingRegular", "这件货我看上了，你给讲讲成色和诚意，合适咱们就拍板。");
		}

		if (_session.Status is BargainStatus.DealClosed or BargainStatus.GreatSuccess)
		{
			_isSealed = true;
			_sealAnimTimer = 0.01f;
			_input.Locked = true;
		}
		else if (_session.Status is BargainStatus.WalkedAway or BargainStatus.ExposedStolen)
		{
			_outcomeDispatched = true;
			_input.Locked = true;
		}

		InitQuickChips();
		Layout();
		if (!IsTerminal) _input.Focus();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus) snapToDefaultClickableComponent();
		Game1.playSound("bigSelect");
	}

	private bool IsTerminal => _isSealed || _session.Status != BargainStatus.Active;

	private bool Locked => _processing || IsTerminal;

	/// <summary>测试/预览辅助：在面板上展示红金火漆成交印章与金句状态，不立即关闭窗口。</summary>
	public void TriggerDealSealPreviewForTest(string? quote = null)
	{
		if (!string.IsNullOrWhiteSpace(quote)) _session.BestQuote = quote.Trim();
		else if (string.IsNullOrWhiteSpace(_session.BestQuote)) _session.BestQuote = Tr.Get("mart.bargain.defaultQuote", "真材实料，风味绝佳。");

		if (_session.Status == BargainStatus.Active)
		{
			_session.Satisfaction = Math.Max(_session.Satisfaction, _session.GreatSuccessThreshold);
			_session.CurrentOfferGold = Math.Clamp(_session.MaxGold, _session.MinGold, _session.MaxGold);
			_session.Status = BargainStatus.GreatSuccess;
		}
		_displaySatisfaction = _session.Satisfaction;
		SetOfferTarget(_session.CurrentOfferGold, immediate: true);
		if (string.IsNullOrWhiteSpace(_lastReply) || _session.Rounds.Count == 0)
		{
			_lastReply = Tr.Get("mart.bargain.ui.sealPreviewReply", "妙极了！这手艺与成色没得挑，就按这个价拍板成交！");
			_cachedLogSource = "";
		}
		EnterSealedState();
	}

	private void InitQuickChips()
	{
		_chipTitles[0] = Tr.Get("mart.bargain.ui.chipCraftTitle", "强调产地工艺");
		_chipPitches[0] = Tr.Get("mart.bargain.ui.chipCraftPitch", "这件货是农场精工细作的压箱好物，成色和星级都经得起细品。");

		_chipTitles[1] = Tr.Get("mart.bargain.ui.chipFreshTitle", "说明新鲜风味");
		_chipPitches[1] = _session.FreshnessStage >= 2
			? Tr.Get("mart.bargain.ui.chipFreshHonestPitch", "不瞒您说这批货已放了些时日，胜在风味醇熟，我按实情给您诚意价。")
			: Tr.Get("mart.bargain.ui.chipFreshPitch", "今早锁鲜到柜，当季风味正是最醇厚饱满的时候，请您品鉴。");

		_chipTitles[2] = Tr.Get("mart.bargain.ui.chipPoliteTitle", "老熟客礼遇");
		_chipPitches[2] = Tr.Get("mart.bargain.ui.chipPolitePitch", "感谢您特意来小店捧场，若承蒙赏光，我愿为您备一份熟客诚意礼遇。");
	}

	private void Layout()
	{
		int w = Math.Min(920, Math.Max(320, Game1.uiViewport.Width - 48));
		int h = Math.Min(568, Math.Max(320, Game1.uiViewport.Height - 44));
		xPositionOnScreen = (Game1.uiViewport.Width - w) / 2;
		yPositionOnScreen = (Game1.uiViewport.Height - h) / 2;
		width = w;
		height = h;
		_panel = new Rectangle(xPositionOnScreen, yPositionOnScreen, w, h);
		_compact = h < 530;
		_ultraShort = Game1.uiViewport.Height < 480 || h < 460;

		int pad = _ultraShort ? 18 : (_compact ? 20 : 24);
		int colGap = _ultraShort ? 12 : (_compact ? 14 : 18);
		int rowGap = _ultraShort ? 4 : (_compact ? 6 : 8);
		int innerLeft = _panel.X + pad;
		int innerTop = _panel.Y + (_ultraShort ? 16 : (_compact ? 20 : 24));
		int innerW = w - pad * 2;
		int innerH = h - (_ultraShort ? 32 : (_compact ? 40 : 48));

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 44, _panel.Y + 10, 36, 36),
			Game1.mouseCursors,
			new Rectangle(337, 494, 12, 12),
			3f)
		{
			myID = IdClose
		};

		int leftW = (int)(innerW * 0.38f);
		int rightX = innerLeft + leftW + colGap;
		int rightW = innerW - leftW - colGap;

		int custH = _ultraShort ? 92 : (_compact ? 98 : 104);
		_customerCard = new Rectangle(innerLeft, innerTop, leftW, custH);
		int portraitSize = _ultraShort ? 52 : (_compact ? 56 : 64);
		_portraitRect = new Rectangle(_customerCard.X + 10, _customerCard.Y + (custH - portraitSize) / 2, portraitSize, portraitSize);

		int itemH = _ultraShort ? 148 : (_compact ? 174 : 192);
		int meterH = Math.Max(118, innerH - custH - itemH - rowGap * 2);
		_meterCard = new Rectangle(innerLeft, _customerCard.Bottom + rowGap, leftW, meterH);

		_thermoRight = _meterCard.X + (_compact ? 98 : 108);
		int bulbW = 24, bulbH = 20, tubeW = 16;
		int thermoLeft = _meterCard.X + 14;
		int tubeTop = _meterCard.Y + 42;
		int bulbBottomMax = _meterCard.Bottom - 36;
		int tubeBottom = bulbBottomMax - (bulbH - 4);
		_thermoTubeRect = new Rectangle(thermoLeft + (bulbW - tubeW) / 2, tubeTop, tubeW, Math.Max(28, tubeBottom - tubeTop));
		_thermoBulbRect = new Rectangle(thermoLeft, _thermoTubeRect.Bottom - 4, bulbW, bulbH);

		int watchX = _thermoRight + 10;
		_watchAreaRect = new Rectangle(watchX, _meterCard.Y + 10, Math.Max(80, _meterCard.Right - 10 - watchX), _meterCard.Height - 20);

		int itemY = _meterCard.Bottom + rowGap;
		_itemCard = new Rectangle(innerLeft, itemY, leftW, Math.Max(120, innerTop + innerH - itemY));
		int iconSize = _ultraShort ? 42 : (_compact ? 46 : 52);
		_itemIconRect = new Rectangle(_itemCard.X + 12, _itemCard.Y + 10, iconSize, iconSize);

		int quoteH = _ultraShort ? 74 : (_compact ? 86 : 102);
		_quoteCard = new Rectangle(rightX, innerTop, Math.Max(200, rightW - 28), quoteH);

		int btnH = _ultraShort ? 36 : (_compact ? 42 : 48);
		int chipH = _ultraShort ? 32 : (_compact ? 36 : 42);
		int fixedRight = quoteH + chipH + btnH + rowGap * 4;
		int availForLogAndInput = Math.Max(90, innerH - fixedRight);
		int targetInputH = _ultraShort ? 46 : (_compact ? 64 : 84);
		int maxLogH = _compact ? 148 : 176;
		int minLogH = _ultraShort ? 64 : 96;
		int logH = Math.Clamp(availForLogAndInput - targetInputH, minLogH, maxLogH);
		int inputH = Math.Max(38, availForLogAndInput - logH);
		if (logH + inputH > availForLogAndInput)
		{
			logH = Math.Max(48, availForLogAndInput - inputH);
		}

		_logCard = new Rectangle(rightX, _quoteCard.Bottom + rowGap, rightW, logH);

		int chipY = _logCard.Bottom + rowGap;
		int chipGap = 8;
		int chipW = (rightW - chipGap * 2) / 3;
		for (int i = 0; i < 3; i++)
		{
			int cw = i == 2 ? rightW - (chipW + chipGap) * 2 : chipW;
			_chipRects[i] = new Rectangle(rightX + i * (chipW + chipGap), chipY, cw, chipH);
		}

		int actionsTop = innerTop + innerH - btnH;
		int inputTop = chipY + chipH + rowGap;
		_input.Bounds = new Rectangle(rightX, inputTop, rightW, Math.Max(36, Math.Min(inputH, actionsTop - rowGap - inputTop)));

		int btnGap = 10;
		int btnW = (rightW - btnGap * 2) / 3;
		_sendButton = new Rectangle(rightX, actionsTop, btnW, btnH);
		_acceptButton = new Rectangle(_sendButton.Right + btnGap, actionsTop, btnW, btnH);
		_tagPriceButton = new Rectangle(_acceptButton.Right + btnGap, actionsTop, rightW - (_acceptButton.Right + btnGap - rightX), btnH);
		int confirmW = Math.Min(220, rightW);
		_confirmCloseButton = new Rectangle(rightX + rightW - confirmW, actionsTop, confirmW, btnH);

		_cachedLogSource = "";
		_cachedNoteSource = "";
		_cachedRangeSource = "";
		RebuildFocusChain();
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		var rows = new List<List<ClickableComponent>>();
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new ClickableComponent(bounds, name) { myID = id };

		if (upperRightCloseButton != null) rows.Add(new List<ClickableComponent> { upperRightCloseButton });
		if (!Locked)
		{
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdChipBase, _chipRects[0], "chip_0"),
				Comp(IdChipBase + 1, _chipRects[1], "chip_1"),
				Comp(IdChipBase + 2, _chipRects[2], "chip_2")
			});
			rows.Add(new List<ClickableComponent> { Comp(IdInput, _input.Bounds, "pitchInput") });
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdSend, _sendButton, "sendPitch"),
				Comp(IdAccept, _acceptButton, "acceptOffer"),
				Comp(IdTagPrice, _tagPriceButton, "settleTag")
			});
		}
		else if (!_processing)
		{
			rows.Add(new List<ClickableComponent> { Comp(IdConfirmClose, _confirmCloseButton, "confirmClose") });
		}

		allClickableComponents = new List<ClickableComponent>();
		for (int r = 0; r < rows.Count; r++)
		{
			List<ClickableComponent> row = rows[r];
			for (int c = 0; c < row.Count; c++)
			{
				ClickableComponent cur = row[c];
				cur.leftNeighborID = c > 0 ? row[c - 1].myID : -1;
				cur.rightNeighborID = c + 1 < row.Count ? row[c + 1].myID : -1;
				cur.upNeighborID = r > 0 ? ClosestByX(rows[r - 1], cur.bounds.Center.X).myID : -1;
				cur.downNeighborID = r + 1 < rows.Count ? ClosestByX(rows[r + 1], cur.bounds.Center.X).myID : -1;
				allClickableComponents.Add(cur);
			}
		}

		if (!_processing && prevId == IdClose)
		{
			currentlySnappedComponent = IsTerminal
				? getComponentWithID(IdConfirmClose)
				: (getComponentWithID(IdInput) ?? getComponentWithID(IdSend));
			if (currentlySnappedComponent != null && Game1.options.gamepadControls && Game1.options.SnappyMenus)
			{
				snapCursorToCurrentSnappedComponent();
			}
		}
		else if (prevId >= 0)
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && Game1.options.gamepadControls && Game1.options.SnappyMenus) snapToDefaultClickableComponent();
	}

	private static ClickableComponent ClosestByX(List<ClickableComponent> row, int centerX)
	{
		ClickableComponent best = row[0];
		int bestDist = Math.Abs(best.bounds.Center.X - centerX);
		for (int i = 1; i < row.Count; i++)
		{
			int d = Math.Abs(row[i].bounds.Center.X - centerX);
			if (d < bestDist) { best = row[i]; bestDist = d; }
		}
		return best;
	}

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0) return;
		int targetId = !Locked ? IdInput : (!_processing ? IdConfirmClose : IdClose);
		currentlySnappedComponent = getComponentWithID(targetId) ?? allClickableComponents[0];
		snapCursorToCurrentSnappedComponent();
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds) { base.gameWindowSizeChanged(oldBounds, newBounds); Layout(); }

	public override void applyMovementKey(int direction) { if (Game1.textEntry == null) base.applyMovementKey(direction); }

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y)) { CloseWithOutcome(); return; }
		if (IsTerminal) { if (_confirmCloseButton.Contains(x, y)) CloseWithOutcome(); return; }
		if (_processing) return;
		for (int i = 0; i < 3; i++)
		{
			if (_chipRects[i].Contains(x, y)) { HandleChipClick(i); return; }
		}
		if (_input.Bounds.Contains(x, y))
		{
			_input.Focus();
			if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse) OpenTextEntry();
		}
		else if (_sendButton.Contains(x, y)) SubmitCurrentPitch();
		else if (_acceptButton.Contains(x, y)) AcceptCurrentOffer();
		else if (_tagPriceButton.Contains(x, y)) SettleAtTagPrice();
	}

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (Locked) return;
		for (int i = 0; i < 3; i++)
		{
			if (_chipRects[i].Contains(x, y)) { _input.Text = _chipPitches[i]; _input.Focus(); Game1.playSound("smallSelect"); return; }
		}
	}

	public override void receiveScrollWheelAction(int direction) => _logScroll = Math.Max(0, _logScroll + (direction < 0 ? 1 : -1));

	public override void receiveKeyPress(Keys key)
	{
		if (Game1.textEntry != null) return;
		if (key == Keys.Escape) { CloseWithOutcome(); return; }
		if (key == Keys.Enter)
		{
			if (IsTerminal) { CloseWithOutcome(); return; }
			if (_processing) return;
			KeyboardState keys = Keyboard.GetState();
			if (keys.IsKeyDown(Keys.LeftShift) || keys.IsKeyDown(Keys.RightShift)) _input.NewLine();
			else SubmitCurrentPitch();
		}
		else if (key == Keys.Back && !Locked)
		{
			_input.DeleteChar();
			_backspaceHeld = true;
			_backspaceTimer = 0;
		}
		// 吞掉 E / 背包 / 菜单快捷键，避免玩家打字时意外关掉议价窗口。
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (Game1.textEntry != null) return;
		if (button == Buttons.B) { CloseWithOutcome(); return; }
		if (button == Buttons.A && Game1.options.gamepadControls && !Locked)
		{
			int mx = Game1.getMouseX(), my = Game1.getMouseY();
			if (currentlySnappedComponent?.myID == IdInput || (currentlySnappedComponent == null && _input.Bounds.Contains(mx, my)))
			{
				OpenTextEntry();
				return;
			}
		}
		if (button == Buttons.Y && !Locked && currentlySnappedComponent != null)
		{
			int cid = currentlySnappedComponent.myID - IdChipBase;
			if (cid >= 0 && cid < 3) { _input.Text = _chipPitches[cid]; SubmitCurrentPitch(); }
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());

		if (_padTextBox != null)
		{
			_input.Text = _padTextBox.Text ?? "";
			if (Game1.textEntry == null) ClosePadTextEntry();
		}
		else if (!Locked && Game1.textEntry == null && Game1.keyboardDispatcher.Subscriber == null)
		{
			_input.Focus();
		}

		if (_backspaceHeld && Keyboard.GetState().IsKeyDown(Keys.Back) && !Locked)
		{
			_backspaceTimer += time.ElapsedGameTime.TotalMilliseconds;
			if (_backspaceTimer >= 400) { _backspaceTimer -= 50; _input.DeleteChar(); }
		}
		else _backspaceHeld = false;

		float dt = (float)time.ElapsedGameTime.TotalSeconds;
		float satDiff = _session.Satisfaction - _displaySatisfaction;
		_displaySatisfaction = Math.Abs(satDiff) < 0.15f ? _session.Satisfaction : _displaySatisfaction + satDiff * Math.Min(1f, dt * 8f);
		if (_isSealed && _sealAnimTimer < 0.30f) _sealAnimTimer = Math.Min(0.30f, _sealAnimTimer + dt);
		StepSplitFlapCounter(time.ElapsedGameTime.TotalMilliseconds);
	}

	protected override void cleanupBeforeExit()
	{
		ClosePadTextEntry(refocus: false);
		if (Game1.textEntry != null) Game1.closeTextEntry();
		_input.Blur();
		if (!_outcomeDispatched) { _outcomeDispatched = true; _req.Cancel(); }
		base.cleanupBeforeExit();
	}

	private void HandleChipClick(int index)
	{
		string pitch = _chipPitches[index];
		if (string.Equals(_input.Text.Trim(), pitch.Trim(), StringComparison.Ordinal))
		{
			SubmitCurrentPitch();
			return;
		}
		_input.Text = pitch;
		_input.Focus();
		Game1.playSound("smallSelect");
	}

	private void SubmitCurrentPitch()
	{
		if (Locked) return;
		string pitch = _input.Text.Trim();
		if (pitch.Length == 0) { Game1.playSound("cancel"); return; }
		ClosePadTextEntry(refocus: false);
		_processing = true;
		_input.Locked = true;
		RebuildFocusChain();
		Game1.playSound("coin");

		int prevOffer = _session.CurrentOfferGold;
		_req.SubmitPitch(pitch, entry =>
		{
			_processing = false;
			_lastRound = entry;
			_lastReply = !string.IsNullOrWhiteSpace(entry.AiReply) ? entry.AiReply : _lastReply;
			_lastOfferDelta = entry.OfferGold - prevOffer;
			_logScroll = 0;
			_cachedLogSource = "";
			_input.Text = "";
			SetOfferTarget(entry.OfferGold, immediate: false);

			if (_session.Status is BargainStatus.DealClosed or BargainStatus.GreatSuccess) EnterSealedState();
			else if (_session.Status is BargainStatus.WalkedAway or BargainStatus.ExposedStolen)
			{
				_outcomeDispatched = true;
				_input.Locked = true;
				_input.Blur();
				Game1.playSound("cancel");
				RebuildFocusChain();
			}
			else
			{
				_input.Locked = false;
				_input.Focus();
				Game1.playSound(entry.DeltaSatisfaction >= 0 ? "smallSelect" : "thudStep");
				RebuildFocusChain();
			}
		});
	}

	private void AcceptCurrentOffer()
	{
		if (Locked) return;
		ClosePadTextEntry(refocus: false);
		int prevOffer = _session.CurrentOfferGold;
		if (!_outcomeDispatched) { _outcomeDispatched = true; _req.AcceptOffer(); }
		if (_session.Status == BargainStatus.Active)
		{
			_session.Status = _session.Satisfaction >= _session.GreatSuccessThreshold ? BargainStatus.GreatSuccess : BargainStatus.DealClosed;
		}
		_lastOfferDelta = _session.CurrentOfferGold - prevOffer;
		SetOfferTarget(_session.CurrentOfferGold, immediate: false);
		if (_session.Status is BargainStatus.WalkedAway or BargainStatus.ExposedStolen)
		{
			_input.Locked = true;
			_input.Blur();
			Game1.playSound("cancel");
			RebuildFocusChain();
			return;
		}
		if (string.IsNullOrWhiteSpace(_lastReply) || _session.Rounds.Count == 0)
		{
			_lastReply = Tr.Get("mart.bargain.ui.sealPreviewReply", "妙极了！这手艺与成色没得挑，就按这个价拍板成交！");
			_cachedLogSource = "";
		}
		EnterSealedState();
	}

	private void SettleAtTagPrice()
	{
		if (Locked) return;
		ClosePadTextEntry(refocus: false);
		if (!_outcomeDispatched) { _outcomeDispatched = true; _req.SettleTagPrice(); }
		Game1.playSound("purchaseClick");
		exitThisMenu(playSound: false);
	}

	private void EnterSealedState()
	{
		_isSealed = true;
		_sealAnimTimer = 0f;
		_input.Locked = true;
		_input.Blur();
		Game1.playSound(_session.Status == BargainStatus.GreatSuccess ? "reward" : "purchaseClick");
		RebuildFocusChain();
	}

	private void CloseWithOutcome()
	{
		if (_processing) return;
		if (_isSealed && !_outcomeDispatched) { _outcomeDispatched = true; _req.AcceptOffer(); }
		else if (!_outcomeDispatched) { _outcomeDispatched = true; _req.Cancel(); }
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}

	private void OpenTextEntry()
	{
		if (Locked || Game1.textEntry != null) return;
		_input.Focus();
		Texture2D? boxTex = null;
		try { boxTex = Game1.content?.Load<Texture2D>("LooseSprites\\textBox"); } catch { }
		TextBox tb = new TextBox(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = _input.Bounds.X, Y = _input.Bounds.Y,
			Width = Math.Clamp(_input.Bounds.Width, 240, 640), Height = 48,
			textLimit = MaxPitchChars, limitWidth = false,
			TitleText = Tr.Get("mart.bargain.ui.padInputTitle", "输入议价话术"), Text = _input.Text
		};
		tb.OnEnterPressed += sender => { if (sender != null) _input.Text = sender.Text ?? ""; ClosePadTextEntry(); };
		_padTextBox = tb;
		tb.Selected = true;
		Game1.showTextEntry(tb);
	}

	private void ClosePadTextEntry(bool refocus = true)
	{
		if (_padTextBox != null) { _input.Text = _padTextBox.Text ?? ""; _padTextBox.Selected = false; _padTextBox = null; }
		if (refocus && !Locked) _input.Focus();
	}

	private void SetOfferTarget(int targetGold, bool immediate)
	{
		_targetOfferGold = Math.Clamp(targetGold, 0, 99999999);
		SyncDigits(_targetOfferGold, immediate);
	}

	private void SyncDigits(int target, bool immediate)
	{
		int maxVal = Math.Max(_displayOfferGold, Math.Max(1, target));
		int count = 0;
		for (int v = maxVal; v > 0 && count < 8; v /= 10) count++;
		_digitCount = Math.Max(1, count);

		int t = Math.Max(0, target), d = Math.Max(0, _displayOfferGold);
		for (int i = _digitCount - 1; i >= 0; i--)
		{
			_targetDigits[i] = t % 10; t /= 10;
			_shownDigits[i] = immediate ? _targetDigits[i] : d % 10; d /= 10;
		}
		if (immediate) { _displayOfferGold = Math.Max(0, target); _flipElapsedMs = 0; }
	}

	private void StepSplitFlapCounter(double elapsedMs)
	{
		if (_displayOfferGold == _targetOfferGold) { _flipElapsedMs = 0; return; }
		_flipElapsedMs += elapsedMs;
		while (_flipElapsedMs >= FlipIntervalMs && _displayOfferGold != _targetOfferGold)
		{
			_flipElapsedMs -= FlipIntervalMs;
			int rebuilt = 0;
			bool allMatch = true;
			for (int i = 0; i < _digitCount; i++)
			{
				if (_shownDigits[i] != _targetDigits[i]) _shownDigits[i] = (_shownDigits[i] + 1) % 10;
				if (_shownDigits[i] != _targetDigits[i]) allMatch = false;
				rebuilt = rebuilt * 10 + _shownDigits[i];
			}
			_displayOfferGold = allMatch ? _targetOfferGold : rebuilt;
			if (allMatch) { SyncDigits(_targetOfferGold, immediate: true); Game1.playSound("smallSelect"); break; }
		}
	}

	public override void draw(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.48f);
		Hearth.WoodFrame(b, _panel);
		FrameDecor.DrawSmall(b, _panel);
		upperRightCloseButton?.draw(b);

		DrawCustomerCard(b);
		DrawMeterCard(b);
		DrawItemCard(b);

		DrawQuoteCard(b);
		DrawLogAndAxesCard(b);
		DrawQuickChips(b);
		DrawInputAndButtons(b);

		if (_isSealed)
		{
			DrawWaxSeal(b);
		}
		drawMouse(b);
	}

	private void DrawCustomerCard(SpriteBatch b)
	{
		Hearth.CardSlip(b, _customerCard);
		DrawPortrait(b, _portraitRect);

		int tx = _portraitRect.Right + 12;
		int avail = Math.Max(60, _customerCard.Right - 10 - tx);
		Hearth.InkBold(b, Hearth.Truncate(_npcDisplayName, avail, 0.85f), new Vector2(tx, _customerCard.Y + (_compact ? 4 : 6)), Hearth.Quill, 0.85f);

		bool isCritic = _session.CustomerKind == BargainCustomerKind.GourmetCritic;
		string badge = !string.IsNullOrWhiteSpace(_req.CustomerTitle)
			? _req.CustomerTitle
			: isCritic ? Tr.Get("mart.bargain.criticTitle", "外地美食家") : Tr.Get("mart.bargain.regularTitle", "挑剔熟客");
		Color pillFill = isCritic ? new Color(244, 198, 72) : Hearth.AmberPale;
		Color pillBorder = isCritic ? new Color(164, 96, 18) : Hearth.Amber;
		Color pillInk = isCritic ? new Color(86, 42, 8) : Hearth.Quill;
		string shownBadge = Hearth.Truncate(badge, Math.Max(24, avail - 18), 0.7f);
		Rectangle badgeRect = new Rectangle(tx, _customerCard.Y + (_ultraShort ? 30 : (_compact ? 32 : 36)), Math.Min(avail, (int)Hearth.Width(shownBadge, 0.7f) + 18), 30);
		Hearth.Bordered(b, badgeRect, pillFill, pillBorder, 8, 2);
		Hearth.InkMiddle(b, shownBadge, badgeRect, pillInk, 0.7f);

		int shownRound = Math.Clamp(_session.Status == BargainStatus.Active ? _session.Round + 1 : Math.Max(1, _session.Round), 1, BargainSessionState.MaxRounds);
		string roundText = Tr.Get("mart.bargain.ui.round", "第 {{cur}}/{{max}} 轮", ("cur", shownRound), ("max", BargainSessionState.MaxRounds));
		Hearth.Ink(b, Hearth.Truncate(roundText, avail, 0.75f), new Vector2(tx, badgeRect.Bottom + (_ultraShort ? 1 : (_compact ? 2 : 3))), Hearth.QuillSoft, 0.75f);
	}

	private void DrawPortrait(SpriteBatch b, Rectangle box)
	{
		Hearth.Bordered(b, box, new Color(246, 214, 150), Hearth.Bark, 8, 3);
		string emotion = EmotionForCurrentState();
		Texture2D? over = PortraitOverrides.For(_npcId, emotion);
		Texture2D? portrait = over ?? SafePortrait();
		if (portrait != null && portrait.Width > 0 && portrait.Height > 0)
		{
			bool singleOverride = over != null && portrait.Width == portrait.Height;
			int tileSize = portrait.Width < 128 || singleOverride
				? Math.Max(1, Math.Min(portrait.Width, portrait.Height))
				: Math.Max(64, portrait.Width / 2);
			tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(portrait.Width, portrait.Height)));
			int cols = Math.Max(1, portrait.Width / tileSize);
			int tiles = cols * Math.Max(1, portrait.Height / tileSize);
			int idx = Math.Clamp(Emotion.PortraitIndex(Emotion.PortraitCommandFor(_npcId, emotion, tiles)), 0, tiles - 1);
			Rectangle src = new Rectangle((idx % cols) * tileSize, (idx / cols) * tileSize, tileSize, tileSize);
			b.Draw(portrait, Hearth.Inflate(box, -3), src, Color.White);
		}
		else
		{
			Hearth.Cameo(b, Hearth.Inflate(box, -4), _req.Customer, _npcDisplayName);
		}
	}

	private string EmotionForCurrentState()
	{
		if (_session.Status == BargainStatus.ExposedStolen || _session.MicroEmote == BargainMicroEmote.VeinLightning)
			return "angry";
		if (_session.Status == BargainStatus.WalkedAway || _session.MicroEmote == BargainMicroEmote.FrownLines)
			return "sad";
		if (_session.Status is BargainStatus.GreatSuccess or BargainStatus.DealClosed || _session.MicroEmote == BargainMicroEmote.SlamCrown)
			return "happy";
		if (_session.MicroEmote == BargainMicroEmote.GoldStarEyes)
			return "surprised";
		return "neutral";
	}

	private Texture2D? SafePortrait()
	{
		try { return _req.Customer?.Portrait is { IsDisposed: false } p ? p : null; }
		catch { return null; }
	}

	private void DrawMeterCard(SpriteBatch b)
	{
		Hearth.CardSlip(b, _meterCard);
		int satMaxW = Math.Max(32, _thermoRight - _meterCard.X - 10);
		Hearth.Ink(b, Hearth.Truncate(Tr.Get("mart.bargain.ui.satisfaction", "满意度"), satMaxW, 0.72f), new Vector2(_meterCard.X + 10, _meterCard.Y + 8), Hearth.QuillSoft, 0.72f);

		Hearth.FillRounded(b, _thermoBulbRect, Hearth.Bark, 8);
		Hearth.FillRounded(b, _thermoTubeRect, Hearth.Bark, 4);
		Rectangle innerTube = new Rectangle(_thermoTubeRect.X + 3, _thermoTubeRect.Y + 3, _thermoTubeRect.Width - 6, _thermoTubeRect.Height - 2);
		Hearth.Fill(b, innerTube, Hearth.Slip);
		Hearth.Fill(b, new Rectangle(innerTube.X + 1, innerTube.Y + 2, 2, Math.Max(1, innerTube.Height - 4)), Color.White * 0.75f);

		Rectangle innerBulb = new Rectangle(_thermoBulbRect.X + 4, _thermoBulbRect.Y + 3, _thermoBulbRect.Width - 8, _thermoBulbRect.Height - 7);
		float ratio = Math.Clamp(_displaySatisfaction / 100f, 0f, 1f);
		Color mercury = _displaySatisfaction >= _session.GreatSuccessThreshold
			? new Color(86, 178, 56)
			: _displaySatisfaction >= 35f ? Hearth.Amber : Hearth.Berry;

		Hearth.FillRounded(b, innerBulb, mercury, 4);
		Hearth.Fill(b, new Rectangle(innerBulb.X + 3, innerBulb.Y + 2, 4, 4), Color.White * 0.45f);
		int fillH = (int)Math.Round(innerTube.Height * ratio);
		if (fillH > 0)
		{
			Rectangle col = new Rectangle(innerTube.X, innerTube.Bottom - fillH, innerTube.Width, fillH);
			Hearth.Fill(b, col, mercury);
			Hearth.Fill(b, new Rectangle(col.X + 1, col.Y, 2, col.Height), Color.White * 0.35f);
		}

		for (int pct = 25; pct <= 75; pct += 25)
		{
			Hearth.Fill(b, new Rectangle(innerTube.Right - 4, innerTube.Bottom - (int)(innerTube.Height * (pct / 100f)), 4, 2), Hearth.Bark * 0.45f);
		}
		int threshY = innerTube.Bottom - (int)Math.Round(innerTube.Height * Math.Clamp(_session.GreatSuccessThreshold / 100f, 0f, 1f));
		Hearth.Fill(b, new Rectangle(_thermoTubeRect.X - 3, threshY, _thermoTubeRect.Width + 8, 3), new Color(216, 48, 44));
		Hearth.Fill(b, new Rectangle(_thermoTubeRect.Right + 5, threshY - 2, 5, 7), new Color(240, 188, 52));
		Hearth.Ink(b, $"{_session.GreatSuccessThreshold}", new Vector2(_thermoTubeRect.Right + 12, threshY - 14), new Color(176, 44, 34), 0.7f);

		int satNum = Math.Clamp((int)Math.Round(_displaySatisfaction), 0, 100);
		Hearth.InkBold(b, Hearth.Truncate($"{satNum}/100", satMaxW, 0.78f), new Vector2(_meterCard.X + 10, _thermoBulbRect.Bottom + 2), mercury == Hearth.Berry ? Hearth.Berry : Hearth.Quill, 0.78f);

		Hearth.VLine(b, _watchAreaRect.X - 6, _meterCard.Y + 12, _meterCard.Height - 24, Hearth.Seam, 2);
		string patHeader = Tr.Get("mart.bargain.ui.patience", "耐心") + $" {_session.Patience}/{BargainSessionState.InitialPatience}";
		Hearth.Ink(b, Hearth.Truncate(patHeader, _watchAreaRect.Width, 0.76f), new Vector2(_watchAreaRect.X, _watchAreaRect.Y), Hearth.QuillSoft, 0.76f);

		int watchScale = (_watchAreaRect.Width >= 116 && _watchAreaRect.Height >= 166) ? 3 : 2;
		int watchW = WatchLit.Width * watchScale;
		int watchH = WatchLit.Height * watchScale;
		int watchGap = Math.Max(4, (_watchAreaRect.Width - watchW * 3) / 3);
		int watchY = _watchAreaRect.Y + (_compact ? 28 : 32);
		double sec = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		for (int i = 0; i < BargainSessionState.InitialPatience; i++)
		{
			bool lit = i < _session.Patience;
			float alpha = lit ? (0.90f + 0.10f * (float)Math.Sin(sec * 3.5 + i)) : 0.72f;
			(lit ? WatchLit : WatchSpent).Draw(b, _watchAreaRect.X + i * (watchW + watchGap), watchY, watchScale, alpha);
		}

		(string emoteLabel, Color emoteFill, Color emoteInk) = MicroEmoteBadge(_session.MicroEmote);
		Rectangle emoteRect = new Rectangle(_watchAreaRect.X, watchY + watchH + (_compact ? 6 : 8), Math.Max(60, _watchAreaRect.Width - 4), 34);
		Hearth.Bordered(b, emoteRect, emoteFill, Hearth.SlipEdge, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(emoteLabel, emoteRect.Width - 12, 0.7f), emoteRect, emoteInk, 0.7f);

		string noteText = _session.Status == BargainStatus.WalkedAway
			? Tr.Get("mart.bargain.ui.walkedBanner", "对方已失去耐心离店")
			: _session.Status == BargainStatus.ExposedStolen
				? Tr.Get("mart.bargain.ui.stolenBanner", "货品被认出为赃物，交易取消")
				: Tr.Get("mart.bargain.ui.greatTick", "{{n}} 大成功", ("n", _session.GreatSuccessThreshold));
		Color noteColor = _session.Status is BargainStatus.WalkedAway or BargainStatus.ExposedStolen ? Hearth.Berry : Hearth.QuillSoft;

		int noteTop = emoteRect.Bottom + 4;
		int noteMaxW = Math.Max(40, _watchAreaRect.Width - 2);
		EnsureCachedLines(noteText, noteMaxW, ref _cachedNoteSource, ref _cachedNoteWidth, _cachedNoteLines, 0.68f);
		int noteAvailH = Math.Max(24, _meterCard.Bottom - 6 - noteTop);
		int maxNoteLines = noteAvailH >= 48 ? 2 : 1;
		int noteStep = Math.Min(26, Math.Max(22, noteAvailH / 2));
		int drawLines = Math.Min(maxNoteLines, _cachedNoteLines.Count);
		for (int i = 0; i < drawLines; i++)
		{
			string line = _cachedNoteLines[i];
			if (i == drawLines - 1 && _cachedNoteLines.Count > drawLines)
			{
				line = Hearth.Truncate(string.Join(" ", _cachedNoteLines.GetRange(i, _cachedNoteLines.Count - i)), noteMaxW, 0.68f);
			}
			Hearth.Ink(b, line, new Vector2(_watchAreaRect.X, noteTop + i * noteStep), noteColor, 0.68f);
		}
	}

	private static (string Label, Color Fill, Color Ink) MicroEmoteBadge(BargainMicroEmote emote) => emote switch
	{
		BargainMicroEmote.SlamCrown => (Tr.Get("mart.bargain.ui.emoteCrown", "拍案叫绝"), new Color(255, 224, 128), new Color(110, 48, 8)),
		BargainMicroEmote.GoldStarEyes => (Tr.Get("mart.bargain.ui.emoteStar", "两眼放光"), Hearth.LeafPale, Hearth.LeafDeep),
		BargainMicroEmote.FrownLines => (Tr.Get("mart.bargain.ui.emoteFrown", "微微皱眉"), new Color(246, 214, 198), Hearth.Rust),
		BargainMicroEmote.VeinLightning => (Tr.Get("mart.bargain.ui.emoteVein", "怒气上涌"), new Color(252, 214, 214), Hearth.Berry),
		_ => (Tr.Get("mart.bargain.ui.emoteNone", "仔细端详"), Hearth.ParchmentDeep, Hearth.QuillSoft)
	};

	private void DrawItemCard(SpriteBatch b)
	{
		Hearth.CardSlip(b, _itemCard);
		Hearth.Bordered(b, Hearth.Inflate(_itemIconRect, 3), Hearth.ParchmentDeep, Hearth.Seam, 8, 2);
		if (_itemData != null)
		{
			b.Draw(_itemData.GetTexture(), _itemIconRect, _itemData.GetSourceRect(), Color.White);
		}
		if (_session.Quality > 0)
		{
			Rectangle src = _session.Quality >= 4 ? new Rectangle(346, 392, 8, 8)
				: _session.Quality >= 2 ? new Rectangle(346, 400, 8, 8)
				: new Rectangle(338, 400, 8, 8);
			b.Draw(Game1.mouseCursors, new Rectangle(_itemIconRect.X + 1, _itemIconRect.Bottom - 17, 16, 16), src, Color.White);
		}

		int tx = _itemIconRect.Right + 10;
		int avail = Math.Max(60, _itemCard.Right - 10 - tx);
		Hearth.InkBold(b, Hearth.Truncate(_session.ItemName, avail, 0.8f), new Vector2(tx, _itemCard.Y + 8), Hearth.Quill, 0.8f);

		string qualText = _session.Quality switch
		{
			>= 4 => Tr.Get("mart.bargain.ui.qualityIridium", "铱星"),
			2 => Tr.Get("mart.bargain.ui.qualityGold", "金星"),
			1 => Tr.Get("mart.bargain.ui.qualitySilver", "银星"),
			_ => Tr.Get("mart.bargain.ui.qualityNormal", "普通")
		};
		string freshStage = _session.FreshnessStage switch { 0 => Freshness.SameDay, 1 => Freshness.Fresh, 2 => Freshness.Near, _ => Freshness.Expired };
		Color freshFill = _session.FreshnessStage >= 3 ? new Color(252, 214, 214) : _session.FreshnessStage == 2 ? new Color(254, 230, 198) : Hearth.LeafPale;
		Color freshInk = _session.FreshnessStage >= 3 ? Hearth.Berry : _session.FreshnessStage == 2 ? Hearth.Rust : Hearth.LeafDeep;

		int pillH = _compact ? 28 : 30;
		int tagY = _itemCard.Y + (_ultraShort ? 34 : (_compact ? 36 : 38));
		Rectangle qTag = DrawSmallPill(b, tx, tagY, qualText, Hearth.Honey, Hearth.Quill, avail, pillH);
		int remAvail = _itemCard.Right - 10 - (qTag.Right + 6);
		if (remAvail >= 44)
		{
			DrawSmallPill(b, qTag.Right + 6, tagY, MartNames.Stage(freshStage), freshFill, freshInk, remAvail, pillH);
		}

		int lineY = Math.Max(_itemIconRect.Bottom + 6, tagY + pillH + (_ultraShort ? 2 : 4));
		int innerW = _itemCard.Width - 20;
		string priceLine = Tr.Get("mart.bargain.ui.pricePair", "标价 {{ask}}g · 基准 {{base}}g", ("ask", _session.AskPriceGold), ("base", _session.BaseUnitGold));
		Hearth.Ink(b, Hearth.Truncate(priceLine, innerW, 0.72f), new Vector2(_itemCard.X + 10, lineY), Hearth.Quill, 0.72f);

		int rangeY = lineY + (_ultraShort ? 24 : (_compact ? 26 : 30));
		string rangeText = Tr.Get("mart.bargain.ui.rangeLock", "区间 {{min}}%–{{max}}% ({{minG}}g–{{maxG}}g)",
			("min", _session.MinPercent), ("max", _session.MaxPercent), ("minG", _session.MinGold), ("maxG", _session.MaxGold));
		int rangeMaxW = Math.Max(60, innerW - 14);
		EnsureCachedLines(rangeText, rangeMaxW, ref _cachedRangeSource, ref _cachedRangeWidth, _cachedRangeLines, 0.68f);

		int stolenReserve = _session.Status == BargainStatus.ExposedStolen ? 34 : 6;
		int maxRangeH = Math.Max(30, _itemCard.Bottom - stolenReserve - rangeY);
		bool wrapRange = _cachedRangeLines.Count >= 2 && maxRangeH >= 50;
		int rangeH = wrapRange ? Math.Min(54, maxRangeH) : Math.Min(32, maxRangeH);
		Rectangle rangeRect = new Rectangle(_itemCard.X + 10, rangeY, innerW, rangeH);
		Hearth.Bordered(b, rangeRect, Hearth.ParchmentDeep, Hearth.Seam, 8, 2);

		if (wrapRange)
		{
			int lineStep = Math.Min(24, Math.Max(20, (rangeH - 8) / 2));
			int textTop = rangeRect.Y + Math.Max(2, (rangeRect.Height - lineStep * 2 - 4) / 2);
			string line0 = _cachedRangeLines[0];
			string line1 = _cachedRangeLines.Count > 2
				? Hearth.Truncate(string.Join(" ", _cachedRangeLines.GetRange(1, _cachedRangeLines.Count - 1)), rangeMaxW, 0.68f)
				: _cachedRangeLines[1];
			Hearth.Ink(b, line0, new Vector2(rangeRect.X + 7, textTop), Hearth.QuillSoft, 0.68f);
			Hearth.Ink(b, line1, new Vector2(rangeRect.X + 7, textTop + lineStep), Hearth.QuillSoft, 0.68f);
		}
		else
		{
			string singleRange = _cachedRangeLines.Count <= 1
				? rangeText
				: $"{_session.MinPercent}%–{_session.MaxPercent}% ({_session.MinGold}–{_session.MaxGold}g)";
			Hearth.InkMiddle(b, Hearth.Truncate(singleRange, rangeMaxW, 0.68f), rangeRect, Hearth.QuillSoft, 0.68f);
		}

		if (_session.Status == BargainStatus.ExposedStolen)
		{
			int stolenY = Math.Min(rangeRect.Bottom + 4, _itemCard.Bottom - 30);
			DrawSmallPill(b, _itemCard.X + 10, stolenY, Tr.Get("mart.bargain.ui.stolenTag", "来路存疑"), new Color(252, 214, 214), Hearth.Berry, innerW, height: 28);
		}
	}

	private static Rectangle DrawSmallPill(SpriteBatch b, int x, int y, string text, Color fill, Color ink, int maxW, int height = 28)
	{
		string shown = Hearth.Truncate(text, Math.Max(20, maxW - 14), 0.68f);
		Rectangle r = new Rectangle(x, y, Math.Min(maxW, (int)Hearth.Width(shown, 0.68f) + 14), height);
		Hearth.FillRounded(b, r, fill, 6);
		Hearth.InkMiddle(b, shown, r, ink, 0.68f);
		return r;
	}

	private void DrawQuoteCard(SpriteBatch b)
	{
		Hearth.Bordered(b, _quoteCard, new Color(68, 42, 24), Hearth.Bark, 10, 4);
		Hearth.Fill(b, new Rectangle(_quoteCard.X + 8, _quoteCard.Y + 4, _quoteCard.Width - 16, 3), new Color(176, 118, 56) * 0.6f);

		string offerLabel = Tr.Get("mart.bargain.ui.offerLabel", "当前出价");
		int labelW = Math.Min(136, (int)Hearth.Width(offerLabel, 0.75f) + 22);
		Hearth.Ink(b, Hearth.Truncate(offerLabel, Math.Max(40, labelW - 14), 0.75f), new Vector2(_quoteCard.X + 14, _quoteCard.Y + (_ultraShort ? 8 : 12)), new Color(242, 214, 152), 0.75f);

		if (_lastOfferDelta != 0)
		{
			string deltaStr = _lastOfferDelta > 0 ? $"+{_lastOfferDelta}g" : $"{_lastOfferDelta}g";
			Color deltaColor = _lastOfferDelta > 0 ? new Color(148, 228, 106) : new Color(248, 126, 114);
			Hearth.Ink(b, Hearth.Truncate(deltaStr, Math.Max(40, labelW - 14), 0.78f), new Vector2(_quoteCard.X + 14, _quoteCard.Y + (_ultraShort ? 36 : (_compact ? 40 : 48))), deltaColor, 0.78f);
		}

		int boxW = _compact ? 26 : 30;
		int boxH = _ultraShort ? 38 : (_compact ? 42 : 48);
		int gap = 4;
		int gSuffixW = (int)Math.Ceiling(Hearth.Width("g", 0.9f)) + 8;
		int sealReserve = _isSealed ? Math.Max(82, SealWidth() + 18) : 16;
		int minStartX = _quoteCard.X + labelW;
		int maxDigitsRight = _quoteCard.Right - sealReserve;
		int availDigitsW = Math.Max(60, maxDigitsRight - minStartX);

		int totalW = _digitCount * boxW + Math.Max(0, _digitCount - 1) * gap + gSuffixW;
		if (totalW > availDigitsW && _digitCount > 0)
		{
			int usable = Math.Max(_digitCount * 14, availDigitsW - gSuffixW);
			gap = Math.Min(gap, Math.Max(1, usable / Math.Max(1, _digitCount * 6)));
			boxW = Math.Clamp((usable - Math.Max(0, _digitCount - 1) * gap) / _digitCount, 14, boxW);
			if (_digitCount * boxW + Math.Max(0, _digitCount - 1) * gap + gSuffixW > availDigitsW && gap > 1)
			{
				gap = 1;
				boxW = Math.Clamp((usable - Math.Max(0, _digitCount - 1) * gap) / _digitCount, 12, boxW);
			}
			totalW = _digitCount * boxW + Math.Max(0, _digitCount - 1) * gap + gSuffixW;
		}
		int startX = Math.Max(minStartX, maxDigitsRight - totalW);
		int boxY = _quoteCard.Y + (_quoteCard.Height - boxH) / 2;

		bool rolling = _displayOfferGold != _targetOfferGold;
		float flipPhase = rolling ? (float)(_flipElapsedMs / FlipIntervalMs) : 0f;
		for (int i = 0; i < _digitCount; i++)
		{
			Rectangle box = new Rectangle(startX + i * (boxW + gap), boxY, boxW, boxH);
			Hearth.Bordered(b, box, new Color(52, 34, 24), Hearth.Bark, 4, 2);
			Hearth.Fill(b, new Rectangle(box.X + 2, box.Y + 2, box.Width - 4, box.Height / 2 - 2), new Color(72, 48, 34));
			if (rolling && _shownDigits[i] != _targetDigits[i] && flipPhase < 0.5f)
			{
				Hearth.Fill(b, new Rectangle(box.X + 3, box.Y + 3, box.Width - 6, box.Height / 2 - 4), new Color(255, 224, 150) * 0.18f);
			}
			Hearth.InkMiddle(b, DigitStrings[Math.Clamp(_shownDigits[i], 0, 9)], box, new Color(255, 244, 212), 1.0f);
			Hearth.Fill(b, new Rectangle(box.X + 1, box.Center.Y - 1, box.Width - 2, 2), new Color(32, 18, 12));
			Hearth.Fill(b, new Rectangle(box.X + 1, box.Center.Y - 2, 3, 4), new Color(196, 168, 108));
			Hearth.Fill(b, new Rectangle(box.Right - 4, box.Center.Y - 2, 3, 4), new Color(196, 168, 108));
		}
		int gX = startX + _digitCount * boxW + Math.Max(0, _digitCount - 1) * gap + 4;
		Hearth.InkBold(b, "g", new Vector2(gX, boxY + boxH - 28), new Color(246, 204, 88), 0.9f);
	}

	private string SealLabelText() => _session.Status == BargainStatus.GreatSuccess
		? Tr.Get("mart.bargain.ui.sealGreat", "大成功!")
		: Tr.Get("mart.bargain.ui.sealDeal", "成交!");

	private int SealWidth() => Math.Clamp((int)Hearth.Width(SealLabelText()) + 28, _compact ? 68 : 76, 136);

	private void DrawWaxSeal(SpriteBatch b)
	{
		string sealLabel = SealLabelText();
		float t = Math.Clamp(_sealAnimTimer / 0.24f, 0f, 1f);
		int dropOffset = t < 1f ? -(int)Math.Round((1f - t * t) * 14f) : 0;
		int sealW = SealWidth();
		int sealH = _compact ? 58 : 66;
		Rectangle outer = new Rectangle(_quoteCard.Right - sealW - 8, _quoteCard.Y + 6 + dropOffset, sealW, sealH);

		Hearth.FillRounded(b, new Rectangle(outer.X + 3, outer.Y + 4, outer.Width, outer.Height), Color.Black * 0.28f, 12);
		Hearth.Bordered(b, outer, new Color(198, 40, 38), new Color(132, 20, 24), 12, 4);
		Hearth.Fill(b, new Rectangle(outer.X + 14, outer.Bottom - 2, 8, 8), new Color(168, 28, 30));
		Hearth.Fill(b, new Rectangle(outer.X + 16, outer.Bottom + 4, 4, 4), new Color(198, 40, 38));

		Rectangle goldRing = Hearth.Inflate(outer, -6);
		Hearth.Bordered(b, goldRing, new Color(172, 28, 32), new Color(244, 198, 72), 10, 3);
		Hearth.Fill(b, new Rectangle(goldRing.X + 8, goldRing.Y + 4, Math.Max(4, goldRing.Width - 16), 3), new Color(255, 232, 134) * 0.55f);
		Hearth.InkMiddle(b, Hearth.Truncate(sealLabel, goldRing.Width - 10), goldRing, new Color(255, 244, 196));
	}

	private void DrawLogAndAxesCard(SpriteBatch b)
	{
		Hearth.CardSlip(b, _logCard);
		int pad = 12;
		int axesH = _ultraShort ? 36 : (_compact ? 42 : 46);
		int quoteBarH = _session.Status == BargainStatus.GreatSuccess && !string.IsNullOrWhiteSpace(_session.BestQuote) ? (_ultraShort ? 26 : 30) : 0;
		Rectangle textArea = new Rectangle(_logCard.X + pad, _logCard.Y + 8, _logCard.Width - pad * 2, Math.Max(28, _logCard.Height - axesH - quoteBarH - 18));

		if (_processing)
		{
			string dots = new string('.', (int)((Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0) * 2.5) % 4);
			Hearth.InkMiddle(b, Tr.Get("mart.bargain.ui.thinking", "{{name}}正在品鉴斟酌", ("name", _npcDisplayName)) + dots, textArea, Hearth.Leaf, 0.85f);
		}
		else
		{
			EnsureCachedLines(_lastReply ?? "", textArea.Width - 12, ref _cachedLogSource, ref _cachedLogWidth, _cachedLogLines, 1f);
			int lh = Hearth.LineHeight();
			int maxVisible = Math.Max(1, textArea.Height / lh);
			_logScroll = Math.Clamp(_logScroll, 0, Math.Max(0, _cachedLogLines.Count - maxVisible));
			for (int i = 0; i < maxVisible && i + _logScroll < _cachedLogLines.Count; i++)
			{
				Hearth.Ink(b, _cachedLogLines[i + _logScroll], new Vector2(textArea.X, textArea.Y + i * lh), Hearth.Quill, 0.85f);
			}
			if (_cachedLogLines.Count > maxVisible)
			{
				Rectangle track = new Rectangle(textArea.Right - 4, textArea.Y + 2, 4, textArea.Height - 4);
				Hearth.Fill(b, track, Hearth.Seam);
				int thumbH = Math.Max(14, track.Height * maxVisible / _cachedLogLines.Count);
				int thumbY = track.Y + (track.Height - thumbH) * _logScroll / Math.Max(1, _cachedLogLines.Count - maxVisible);
				Hearth.Fill(b, new Rectangle(track.X, thumbY, track.Width, thumbH), Hearth.QuillPale);
			}
		}

		if (quoteBarH > 0)
		{
			Rectangle quoteBar = new Rectangle(_logCard.X + pad, _logCard.Bottom - axesH - quoteBarH - 10, _logCard.Width - pad * 2, quoteBarH);
			Hearth.Bordered(b, quoteBar, Hearth.Honey, Hearth.Amber, 6, 2);
			string q = Tr.Get("mart.bargain.ui.quotePreview", "引用金句：「{{quote}}」", ("quote", _session.BestQuote));
			Hearth.InkMiddle(b, Hearth.Truncate(q, quoteBar.Width - 14, 0.68f), quoteBar, new Color(110, 48, 12), 0.68f);
		}

		int axesY = _logCard.Bottom - axesH - 6;
		int pillGap = 6;
		int pillW = (_logCard.Width - pad * 2 - pillGap * 3) / 4;
		int x0 = _logCard.X + pad;
		DrawAxisPill(b, new Rectangle(x0, axesY, pillW, axesH), Tr.Get("mart.bargain.ui.axisCraft", "工艺"), _lastRound?.CraftScore);
		DrawAxisPill(b, new Rectangle(x0 + pillW + pillGap, axesY, pillW, axesH), Tr.Get("mart.bargain.ui.axisFreshness", "新鲜"), _lastRound?.FreshnessScore);
		DrawAxisPill(b, new Rectangle(x0 + (pillW + pillGap) * 2, axesY, pillW, axesH), Tr.Get("mart.bargain.ui.axisTaste", "风味"), _lastRound?.TasteScore);
		DrawAxisPill(b, new Rectangle(x0 + (pillW + pillGap) * 3, axesY, _logCard.Width - pad * 2 - (pillW + pillGap) * 3, axesH), Tr.Get("mart.bargain.ui.axisEtiquette", "礼仪"), _lastRound?.EtiquetteScore);
	}

	private static void EnsureCachedLines(string source, int maxWidth, ref string cachedSource, ref int cachedWidth, List<string> target, float scale)
	{
		if (cachedSource == source && cachedWidth == maxWidth) return;
		cachedSource = source;
		cachedWidth = maxWidth;
		target.Clear();
		target.AddRange(Hearth.WrapLines(source, Math.Max(40, maxWidth), scale));
	}

	private static void DrawAxisPill(SpriteBatch b, Rectangle r, string label, int? score)
	{
		Color fill = !score.HasValue ? Hearth.ParchmentDeep : score.Value >= 20 ? Hearth.LeafPale : score.Value >= 12 ? Hearth.Slip : new Color(252, 224, 214);
		Color ink = !score.HasValue ? Hearth.QuillSoft : score.Value >= 20 ? Hearth.LeafDeep : score.Value >= 12 ? Hearth.Quill : Hearth.Berry;
		Hearth.Bordered(b, r, fill, Hearth.Seam, 6, 2);
		string txt = score.HasValue ? $"{label} {score.Value}/25" : $"{label} --/25";
		Hearth.InkMiddle(b, Hearth.Truncate(txt, r.Width - 8, 0.68f), new Rectangle(r.X, r.Y, r.Width, r.Height - 5), ink, 0.68f);
		if (score.HasValue)
		{
			int barW = Math.Max(0, (int)((r.Width - 12) * Math.Clamp(score.Value / 25f, 0f, 1f)));
			Hearth.Fill(b, new Rectangle(r.X + 6, r.Bottom - 6, r.Width - 12, 3), Hearth.Seam * 0.6f);
			Hearth.Fill(b, new Rectangle(r.X + 6, r.Bottom - 6, barW, 3), ink);
		}
	}

	private void DrawQuickChips(SpriteBatch b)
	{
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		bool disabled = Locked;
		float chipScale = _ultraShort ? 0.66f : (_compact ? 0.68f : 0.72f);
		for (int i = 0; i < 3; i++)
		{
			Rectangle r = _chipRects[i];
			bool focused = !disabled && currentlySnappedComponent?.myID == IdChipBase + i;
			bool hover = !disabled && (r.Contains(mx, my) || focused);
			Rectangle drawn = hover ? new Rectangle(r.X, r.Y - 2, r.Width, r.Height) : r;
			Hearth.Bordered(b, drawn, disabled ? Hearth.ParchmentDeep : hover ? Hearth.AmberPale : Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(_chipTitles[i], Math.Max(18, drawn.Width - 14), chipScale), drawn, disabled ? Hearth.QuillPale : Hearth.Quill, chipScale);
		}
	}

	private void DrawInputAndButtons(SpriteBatch b)
	{
		_input.Draw(b);
		string count = $"{_input.Text.Length}/{MaxPitchChars}";
		Vector2 cSize = Hearth.Measure(count, 0.68f);
		Hearth.Ink(b, count, new Vector2(_input.Bounds.Right - cSize.X - 10f, _input.Bounds.Bottom - cSize.Y - 6f),
			_input.Text.Length >= MaxPitchChars ? Hearth.Berry : Hearth.QuillPale, 0.68f);

		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		if (IsTerminal)
		{
			string label = _isSealed ? Tr.Get("mart.bargain.ui.btnConfirmSeal", "确定成交") : Tr.Get("mart.bargain.ui.btnClose", "关闭");
			Hearth.PressPlate(b, _confirmCloseButton, Hearth.Truncate(label, _confirmCloseButton.Width - 16), primary: _isSealed,
				hover: _confirmCloseButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdConfirmClose);
			return;
		}

		bool sendDisabled = _processing || _input.Text.Trim().Length == 0;
		Hearth.PressPlate(b, _sendButton, Hearth.Truncate(Tr.Get("mart.bargain.ui.btnSend", "发送话术"), _sendButton.Width - 14),
			primary: true, hover: !sendDisabled && (_sendButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdSend), disabled: sendDisabled, scale: 0.82f);
		Hearth.PressPlate(b, _acceptButton, Hearth.Truncate(Tr.Get("mart.bargain.ui.btnAccept", "立刻成交"), _acceptButton.Width - 14),
			primary: false, hover: !_processing && (_acceptButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdAccept), disabled: _processing, scale: 0.82f);
		Hearth.PressPlate(b, _tagPriceButton, Hearth.Truncate(Tr.Get("mart.bargain.ui.btnTag", "按标价结账"), _tagPriceButton.Width - 14),
			primary: false, hover: !_processing && (_tagPriceButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdTagPrice), disabled: _processing, scale: 0.82f);
	}
}
