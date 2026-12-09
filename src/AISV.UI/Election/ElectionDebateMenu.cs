using System;
using System.Collections.Generic;
using AISV.Core.Election;
using AISV.Core.Text;
using AISV.Game.Outings;
using AISV.UI.Dialogue;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Election;

/// <summary>
/// 鹈鹕镇镇长竞选三轮广场辩论底部剧场叠加层（Warm Hearth 风格）。
/// 严控在底部三分之一区域，保留屏幕中上部 60%+ 视野展示镇广场辩论舞台与围观村民。
/// </summary>
public sealed class ElectionDebateMenu : IClickableMenu
{
	private const int MaxPitchChars = 200;

	private const int IdClose = 100;
	private const int IdChipBase = 200;
	private const int IdInput = 300;
	private const int IdSend = 400;
	private const int IdOpenBallot = 401;

	private static readonly string[] Dots = { "", ".", "..", "..." };
	private static readonly string[] ChipFocusNames = { "debate_chip_0", "debate_chip_1", "debate_chip_2" };

	private readonly Func<ElectionDebateStateDto> _getState;
	private readonly Func<string, ElectionActionResult> _submitPitch;
	private readonly Action? _onOpenBallot;
	private readonly TextArea _input = new TextArea(MaxPitchChars) { SingleLine = true };
	private string _rawPlaceholder = "";

	private readonly Rectangle[] _chipRects = new Rectangle[3];
	private readonly string[] _chipSources = { "", "", "" };
	private readonly List<string>[] _chipLines =
	{
		new List<string>(2),
		new List<string>(2),
		new List<string>(2)
	};
	private readonly float[] _chipScales = { 0.72f, 0.72f, 0.72f };
	private int _chipCount;
	private float _headerScale = 1f;

	private readonly List<string> _cachedLines = new List<string>(12);
	private string _cachedLineSource = "";
	private int _cachedLineWidth;

	private ElectionDebateStateDto _state = ElectionDebateStateDto.Empty;
	private NPC? _opponentNpc;
	private string _lastOpponentId = "";

	private bool _compact;
	private bool _wasAwaitingAi;
	private bool _wasCompleted;
	private int _lineScroll;
	private int _pollCounter;

	private bool _backspaceHeld;
	private double _backspaceTimer;
	private TextBox? _padTextBox;

	private string _feedbackText = "";
	private int _feedbackUntilTicks;

	private string _cachedName = "";
	private string _cachedRoundBadge = "";
	private string _cachedApproval = "";
	private string _cachedMoodSub = "";
	private string _cachedHeader = "";
	private string _cachedFooterNote = "";
	private string _cachedSendLabel = "";
	private string _cachedBallotLabel = "";
	private string _cachedAwaitingText = "";

	private Rectangle _panel;
	private Rectangle _leftCard;
	private Rectangle _portraitTargetRect;
	private Rectangle _nameRect;
	private Rectangle _roundPillRect;
	private Rectangle _approvalLabelRect;
	private Rectangle _approvalBarRect;
	private Rectangle _subBadgeRect;
	private Rectangle _speechCard;
	private Rectangle _sendButton;
	private Rectangle _ballotButton;

	public ElectionDebateMenu(IElectionUiBridge bridge, Action? onOpenBallot = null)
		: this(
			(bridge ?? throw new ArgumentNullException(nameof(bridge))).GetDebateState,
			bridge.SubmitDebatePitch,
			onOpenBallot ?? (() => Game1.activeClickableMenu = new ElectionBallotMenu(bridge)))
	{
	}

	public ElectionDebateMenu(
		Func<ElectionDebateStateDto> getState,
		Func<string, ElectionActionResult> submitPitch,
		Action? onOpenBallot = null)
	{
		_getState = getState ?? throw new ArgumentNullException(nameof(getState));
		_submitPitch = submitPitch ?? throw new ArgumentNullException(nameof(submitPitch));
		_onOpenBallot = onOpenBallot;

		_rawPlaceholder = Tr.Get("election.debate.placeholder", "写下你的竞选观点或反驳…（Enter 发言）");
		_input.Placeholder = _rawPlaceholder;
		SyncFromState(forceLayout: true);

		if (!IsInputLocked)
		{
			_input.Focus();
		}
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("bigSelect");
	}

	private bool IsInputLocked => _state.IsCompleted || _state.IsAwaitingAi;

	private void SyncFromState(bool forceLayout = false)
	{
		ElectionDebateStateDto next;
		try
		{
			next = _getState() ?? ElectionDebateStateDto.Empty;
		}
		catch (Exception)
		{
			next = ElectionDebateStateDto.Empty;
		}

		bool layoutNeeded = forceLayout
			|| next.IsCompleted != _state.IsCompleted
			|| next.IsAwaitingAi != _state.IsAwaitingAi
			|| next.RoundNumber != _state.RoundNumber
			|| next.MaxRounds != _state.MaxRounds
			|| !string.Equals(next.OpponentId, _state.OpponentId, StringComparison.Ordinal)
			|| !string.Equals(next.OpponentLine, _state.OpponentLine, StringComparison.Ordinal)
			|| !string.Equals(next.ModeratorNote, _state.ModeratorNote, StringComparison.Ordinal)
			|| !string.Equals(next.MoodTicker, _state.MoodTicker, StringComparison.Ordinal)
			|| next.PlayerApproval != _state.PlayerApproval
			|| next.OpponentApproval != _state.OpponentApproval
			|| ChipsChanged(next.QuickPitches);

		if (!string.Equals(next.OpponentLine, _state.OpponentLine, StringComparison.Ordinal))
		{
			_lineScroll = 0;
		}

		_state = next;

		if (!string.Equals(_lastOpponentId, _state.OpponentId, StringComparison.Ordinal))
		{
			_lastOpponentId = _state.OpponentId ?? "";
			_opponentNpc = ResolveOpponentNpc(_lastOpponentId);
		}

		if (layoutNeeded)
		{
			Layout();
		}
	}

	private bool ChipsChanged(List<string>? incoming)
	{
		int count = incoming != null ? Math.Min(3, incoming.Count) : 0;
		if (count != _chipCount)
		{
			return true;
		}
		for (int i = 0; i < count; i++)
		{
			if (!string.Equals(incoming![i] ?? "", _chipSources[i], StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	private static NPC? ResolveOpponentNpc(string? id)
	{
		if (string.IsNullOrWhiteSpace(id))
		{
			return null;
		}
		try
		{
			return Game1.getCharacterFromName(id.Trim(), mustBeVillager: false);
		}
		catch (Exception)
		{
			return null;
		}
	}

	private void Layout()
	{
		int uiVw = Math.Max(480, Game1.uiViewport.Width);
		int uiVh = Math.Max(360, Game1.uiViewport.Height);

		int w = Math.Min(920, Math.Max(420, uiVw - 48));
		int h = Math.Clamp((int)MathF.Round(uiVh * 0.34f), 210, 278);
		int x = (uiVw - w) / 2;
		int y = Math.Max(16, uiVh - h - 16);

		xPositionOnScreen = x;
		yPositionOnScreen = y;
		width = w;
		height = h;
		_panel = new Rectangle(x, y, w, h);
		_compact = h < 246;

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 42, _panel.Y + 10, 32, 32),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 2.6f) { myID = IdClose };

		int padX = _compact ? 16 : 20;
		int padTop = _compact ? 10 : 14;
		int padBot = _compact ? 10 : 14;
		int innerW = w - padX * 2;
		int leftW = Math.Clamp((int)(innerW * 0.24f), 184, 212);
		_leftCard = new Rectangle(_panel.X + padX, _panel.Y + padTop, leftW, h - padTop - padBot);

		int portraitBase = _compact ? 58 : 68;
		int portraitHalf = (int)MathF.Ceiling(portraitBase * 1.35f * 0.5f);
		int portraitCenterY = _leftCard.Y + portraitHalf + 4;
		_portraitTargetRect = new Rectangle(_leftCard.Center.X - portraitBase / 2, portraitCenterY - portraitBase / 2, portraitBase, portraitBase);

		int metaTop = Math.Max(portraitCenterY + portraitHalf + (_compact ? 4 : 6), _panel.Y + (_compact ? 98 : 114));
		int nameH = _compact ? 22 : 24;
		int pillH = _compact ? 24 : 26;
		_nameRect = new Rectangle(_leftCard.X + 4, metaTop, _leftCard.Width - 8, nameH);
		_roundPillRect = new Rectangle(_leftCard.X + 6, _nameRect.Bottom + 3, _leftCard.Width - 12, pillH);
		_approvalLabelRect = new Rectangle(_leftCard.X + 6, _roundPillRect.Bottom + 4, _leftCard.Width - 12, 24);
		_approvalBarRect = new Rectangle(_leftCard.X + 10, _approvalLabelRect.Bottom + 4, _leftCard.Width - 20, 10);
		_subBadgeRect = new Rectangle(_leftCard.X + 6, _approvalBarRect.Bottom + 4, _leftCard.Width - 12, 22);

		int rightX = _leftCard.Right + (_compact ? 12 : 16);
		int rightW = Math.Max(200, _panel.Right - padX - rightX);
		int contentBottom = _panel.Bottom - padBot;
		int speechTop = _panel.Y + (_compact ? 42 : 44);

		_cachedSendLabel = Tr.Get("election.debate.btnSend", "发言反驳");
		_cachedBallotLabel = Tr.Get("election.debate.btnBallot", "进入开票");

		if (_state.IsCompleted)
		{
			int btnH = _compact ? 38 : 42;
			int btnW = Math.Clamp((int)Hearth.Width(_cachedBallotLabel, 0.82f) + 36, 150, Math.Min(230, rightW));
			_ballotButton = new Rectangle(rightX + rightW - btnW, contentBottom - btnH, btnW, btnH);
			_speechCard = new Rectangle(rightX, speechTop, rightW, Math.Max(56, _ballotButton.Y - 8 - speechTop));
			_input.Bounds = Rectangle.Empty;
			_sendButton = Rectangle.Empty;
			_chipCount = 0;
			Array.Clear(_chipRects);
			for (int i = 0; i < 3; i++)
			{
				_chipLines[i].Clear();
				_chipScales[i] = 0.72f;
			}
		}
		else
		{
			List<string>? rawChips = _state.QuickPitches;
			_chipCount = rawChips != null ? Math.Min(3, rawChips.Count) : 0;
			int rowGap = _compact ? 5 : 8;
			int inputH = _compact ? 38 : 44;
			int chipH = _chipCount > 0 ? (_compact ? 42 : 44) : 0;
			int inputY = contentBottom - inputH;
			int chipY = _chipCount > 0 ? inputY - rowGap - chipH : inputY;
			_speechCard = new Rectangle(rightX, speechTop, rightW, Math.Max(54, chipY - rowGap - speechTop));

			if (_chipCount > 0)
			{
				int chipGap = 8;
				int chipW = (rightW - chipGap * (_chipCount - 1)) / _chipCount;
				for (int i = 0; i < 3; i++)
				{
					if (i < _chipCount)
					{
						int cw = i == _chipCount - 1 ? rightW - (chipW + chipGap) * (_chipCount - 1) : chipW;
						_chipRects[i] = new Rectangle(rightX + i * (chipW + chipGap), chipY, cw, chipH);
						string cleanChip = ShellText.Clean(rawChips![i]);
						_chipSources[i] = rawChips[i] ?? "";
						FitChipText(i, cleanChip, Math.Max(32, cw - 12));
					}
					else
					{
						_chipRects[i] = Rectangle.Empty;
						_chipSources[i] = "";
						_chipLines[i].Clear();
						_chipScales[i] = 0.72f;
					}
				}
			}
			else
			{
				for (int i = 0; i < 3; i++)
				{
					_chipRects[i] = Rectangle.Empty;
					_chipSources[i] = "";
					_chipLines[i].Clear();
					_chipScales[i] = 0.72f;
				}
			}

			int sendW = Math.Clamp((int)Hearth.Width(_cachedSendLabel, 0.80f) + 32, 108, 152);
			_sendButton = new Rectangle(rightX + rightW - sendW, inputY, sendW, inputH);
			_input.Bounds = new Rectangle(rightX, inputY, Math.Max(120, rightW - sendW - 8), inputH);
			_input.Placeholder = Hearth.Truncate(_rawPlaceholder, Math.Max(40, _input.Bounds.Width - 28), 1f);
			_ballotButton = Rectangle.Empty;
		}

		RebuildDisplayCaches();
		RebuildFocusChain();
	}

	private void RebuildDisplayCaches()
	{
		string oppDisplay = !string.IsNullOrWhiteSpace(_state.OpponentName)
			? ShellText.Clean(_state.OpponentName)
			: (_opponentNpc != null ? (!string.IsNullOrWhiteSpace(_opponentNpc.displayName) ? _opponentNpc.displayName : _opponentNpc.Name) : Tr.Get("election.debate.defaultOpp", "现镇长刘易斯"));
		_cachedName = Hearth.Truncate(oppDisplay, Math.Max(40, _nameRect.Width), 0.84f);

		int maxRounds = Math.Max(1, _state.MaxRounds);
		int round = Math.Clamp(_state.RoundNumber, 1, maxRounds);
		string rawRound = _state.IsCompleted
			? Tr.Get("election.debate.roundDone", "辩论圆满结束")
			: Tr.Get("election.debate.roundBadge", "第 {{cur}}/{{max}} 轮", ("cur", round), ("max", maxRounds));
		_cachedRoundBadge = Hearth.Truncate(rawRound, Math.Max(24, _roundPillRect.Width - 12), 0.72f);

		int pApp = Math.Clamp(_state.PlayerApproval, 0, 100);
		int oApp = Math.Clamp(_state.OpponentApproval, 0, 100);
		string rawApproval = Tr.Get("election.debate.approval", "支持 {{p}}% : {{o}}%", ("p", pApp), ("o", oApp));
		_cachedApproval = Hearth.Truncate(rawApproval, Math.Max(24, _approvalLabelRect.Width), 0.68f);

		string rawMood = Tr.Get("election.debate.stageTag", "镇广场辩论台");
		_cachedMoodSub = Hearth.Truncate(rawMood, Math.Max(24, _leftCard.Width - 16), 0.68f);

		int headerMaxW = Math.Max(80, _speechCard.Width - 52);
		string rawHeader = HasFeedback()
			? _feedbackText
			: (!string.IsNullOrWhiteSpace(_state.ModeratorNote)
				? ShellText.Clean(_state.ModeratorNote)
				: (!string.IsNullOrWhiteSpace(_state.MoodTicker)
					? ShellText.Clean(_state.MoodTicker)
					: Tr.Get("election.debate.headerHint", "左键点击快速观点直接发言 · 右键填入输入框修改")));
		FitHeaderText(rawHeader, headerMaxW);

		_cachedAwaitingText = Hearth.Truncate(
			Tr.Get("election.debate.thinking", "{{name}}与镇民正在思考回应", ("name", oppDisplay)),
			Math.Max(60, _speechCard.Width - 32), 0.84f);

		string bodyText = string.IsNullOrWhiteSpace(_state.OpponentLine)
			? Tr.Get("election.debate.opening", "广场灯光已经点亮，请围绕农庄与镇民生活发表你的竞选陈词！")
			: ShellText.Clean(_state.OpponentLine);
		int lineWrapW = Math.Max(60, _speechCard.Width - 38);
		EnsureCachedLines(bodyText, lineWrapW, ref _cachedLineSource, ref _cachedLineWidth, _cachedLines, 0.84f);

		if (_state.IsCompleted)
		{
			int footerAvail = Math.Max(40, _ballotButton.X - _speechCard.X - 12);
			_cachedFooterNote = Hearth.Truncate(
				Tr.Get("election.debate.footerDone", "三轮辩论已收官，点击右侧按钮前往黑板开票！"),
				footerAvail, 0.76f);
		}
		else
		{
			_cachedFooterNote = "";
		}
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		List<List<ClickableComponent>> rows = new List<List<ClickableComponent>>();
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new ClickableComponent(bounds, name) { myID = id };

		if (upperRightCloseButton != null)
		{
			rows.Add(new List<ClickableComponent> { upperRightCloseButton });
		}

		if (_state.IsCompleted)
		{
			rows.Add(new List<ClickableComponent> { Comp(IdOpenBallot, _ballotButton, "openBallot") });
		}
		else if (!_state.IsAwaitingAi)
		{
			if (_chipCount > 0)
			{
				List<ClickableComponent> chipRow = new List<ClickableComponent>(_chipCount);
				for (int i = 0; i < _chipCount; i++)
				{
					if (_chipRects[i].Width > 0)
					{
						chipRow.Add(Comp(IdChipBase + i, _chipRects[i], ChipFocusNames[i]));
					}
				}
				if (chipRow.Count > 0)
				{
					rows.Add(chipRow);
				}
			}
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdInput, _input.Bounds, "debateInput"),
				Comp(IdSend, _sendButton, "debateSend")
			});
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

		bool awaiting = _state.IsAwaitingAi;
		bool leftAwaiting = _wasAwaitingAi && !awaiting;
		_wasAwaitingAi = awaiting;

		if (prevId >= 0 && !(leftAwaiting && prevId == IdClose))
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	private static ClickableComponent ClosestByX(List<ClickableComponent> row, int centerX)
	{
		ClickableComponent best = row[0];
		int bestDist = Math.Abs(best.bounds.Center.X - centerX);
		for (int i = 1; i < row.Count; i++)
		{
			int d = Math.Abs(row[i].bounds.Center.X - centerX);
			if (d < bestDist)
			{
				best = row[i];
				bestDist = d;
			}
		}
		return best;
	}

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			return;
		}
		int targetId = _state.IsCompleted ? IdOpenBallot : IdInput;
		currentlySnappedComponent = getComponentWithID(targetId) ?? allClickableComponents[0];
		snapCursorToCurrentSnappedComponent();
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void applyMovementKey(int direction)
	{
		if (Game1.textEntry == null)
		{
			base.applyMovementKey(direction);
		}
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y))
		{
			CloseMenu();
			return;
		}
		if (_state.IsCompleted)
		{
			if (_ballotButton.Contains(x, y))
			{
				TriggerOpenBallot();
			}
			return;
		}
		if (_state.IsAwaitingAi)
		{
			return;
		}

		for (int i = 0; i < _chipCount; i++)
		{
			if (_chipRects[i].Contains(x, y))
			{
				SubmitPitch(_chipSources[i]);
				return;
			}
		}

		if (_input.Bounds.Contains(x, y))
		{
			_input.Focus();
			if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse)
			{
				OpenTextEntry();
			}
		}
		else if (_sendButton.Contains(x, y))
		{
			SubmitCurrentInput();
		}
	}

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (IsInputLocked)
		{
			return;
		}
		for (int i = 0; i < _chipCount; i++)
		{
			if (_chipRects[i].Contains(x, y))
			{
				_input.Text = _chipSources[i];
				_input.Focus();
				Game1.playSound("smallSelect");
				return;
			}
		}
	}

	public override void receiveScrollWheelAction(int direction)
	{
		_lineScroll = Math.Max(0, _lineScroll + (direction < 0 ? 1 : -1));
	}

	public override void receiveKeyPress(Keys key)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		if (key == Keys.Escape)
		{
			CloseMenu();
			return;
		}
		if (key == Keys.Enter)
		{
			if (_state.IsCompleted)
			{
				TriggerOpenBallot();
				return;
			}
			if (_state.IsAwaitingAi)
			{
				return;
			}
			KeyboardState ks = Keyboard.GetState();
			if (ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift))
			{
				_input.NewLine();
			}
			else
			{
				SubmitCurrentInput();
			}
			return;
		}
		if (key == Keys.Back && !IsInputLocked)
		{
			_input.DeleteChar();
			_backspaceHeld = true;
			_backspaceTimer = 0;
		}
		// 吞掉 E / 背包 / 菜单快捷键，避免打字期间误关辩论剧场。
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		if (button == Buttons.B)
		{
			CloseMenu();
			return;
		}
		if (button == Buttons.A && Game1.options.gamepadControls)
		{
			if (_state.IsCompleted && currentlySnappedComponent?.myID == IdOpenBallot)
			{
				TriggerOpenBallot();
				return;
			}
			if (!IsInputLocked)
			{
				int mx = Game1.getMouseX();
				int my = Game1.getMouseY();
				if (currentlySnappedComponent?.myID == IdInput || (currentlySnappedComponent == null && _input.Bounds.Contains(mx, my)))
				{
					OpenTextEntry();
					return;
				}
			}
		}
		if (button == Buttons.Y && !IsInputLocked && currentlySnappedComponent != null)
		{
			int cid = currentlySnappedComponent.myID - IdChipBase;
			if (cid >= 0 && cid < _chipCount)
			{
				SubmitPitch(_chipSources[cid]);
			}
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());

		if (++_pollCounter >= 6)
		{
			_pollCounter = 0;
			SyncFromState();
		}

		if (!_wasCompleted && _state.IsCompleted)
		{
			_wasCompleted = true;
			_input.Locked = true;
			_input.Blur();
			Layout();
		}
		else if (_wasAwaitingAi && !_state.IsAwaitingAi && !_state.IsCompleted)
		{
			RebuildFocusChain();
		}

		if (_padTextBox != null)
		{
			_input.Text = _padTextBox.Text ?? "";
			if (Game1.textEntry == null)
			{
				ClosePadTextEntry();
			}
		}
		else if (!IsInputLocked && Game1.textEntry == null && Game1.keyboardDispatcher.Subscriber == null)
		{
			_input.Focus();
		}

		if (_backspaceHeld && Keyboard.GetState().IsKeyDown(Keys.Back) && !IsInputLocked)
		{
			_backspaceTimer += time.ElapsedGameTime.TotalMilliseconds;
			if (_backspaceTimer >= 400)
			{
				_backspaceTimer -= 50;
				_input.DeleteChar();
			}
		}
		else
		{
			_backspaceHeld = false;
		}

		if (_input.Locked != IsInputLocked)
		{
			_input.Locked = IsInputLocked;
		}
	}

	protected override void cleanupBeforeExit()
	{
		ClosePadTextEntry(refocus: false);
		if (Game1.textEntry != null)
		{
			Game1.closeTextEntry();
		}
		_input.Blur();
		base.cleanupBeforeExit();
	}

	public override void draw(SpriteBatch b)
	{
		string prevSkin = Hearth.PushSkin("cottage");
		try
		{
			Hearth.WoodFrame(b, _panel);
			FrameDecor.DrawSmall(b, _panel);
			DrawLeftColumn(b);
			DrawRightColumn(b);
			if (upperRightCloseButton != null)
			{
				Hearth.CrossPlate(b, upperRightCloseButton.bounds, Hearth.Hover(upperRightCloseButton.bounds));
			}
			drawMouse(b);
		}
		finally
		{
			Hearth.UseSkin(prevSkin);
		}
	}

	private void DrawLeftColumn(SpriteBatch b)
	{
		Hearth.CardSlip(b, _leftCard);
		FormalDateRenderer.DrawPortraitCloseup(b, _opponentNpc, "neutral", _portraitTargetRect, FormalDateRenderer.DefaultCloseupScale);

		Vector2 nameSize = Hearth.Measure(_cachedName, 0.84f);
		Hearth.InkBold(b, _cachedName, new Vector2(_nameRect.Center.X - nameSize.X / 2f, _nameRect.Y + 2), Hearth.Quill, 0.84f);

		Color roundFill = _state.IsCompleted ? Hearth.LeafPale : Hearth.Honey;
		Color roundBorder = _state.IsCompleted ? Hearth.Leaf : Hearth.Amber;
		Color roundInk = _state.IsCompleted ? Hearth.LeafDeep : Hearth.Quill;
		Hearth.Bordered(b, _roundPillRect, roundFill, roundBorder, 8, 2);
		Hearth.InkMiddle(b, _cachedRoundBadge, _roundPillRect, roundInk, 0.72f);

		Hearth.InkMiddle(b, _cachedApproval, _approvalLabelRect, Hearth.QuillSoft, 0.68f);
		float ratio = Math.Clamp(_state.PlayerApproval, 0, 100) / 100f;
		Hearth.Gauge(b, _approvalBarRect, ratio, Hearth.Leaf);

		if (!_compact && _subBadgeRect.Bottom <= _leftCard.Bottom - 2)
		{
			Hearth.InkMiddle(b, _cachedMoodSub, _subBadgeRect, Hearth.QuillPale, 0.68f);
		}
	}

	private void DrawRightColumn(SpriteBatch b)
	{
		int rightX = _speechCard.X;
		int headerY = Math.Max(_leftCard.Y + 4, _panel.Y + Hearth.WindowBorder);
		Color headerColor = HasFeedback() ? Hearth.Berry : Hearth.QuillSoft;
		if (_headerScale >= 0.99f)
		{
			Hearth.Ink(b, _cachedHeader, new Vector2(rightX + 2, headerY), headerColor, 0.72f);
		}
		else
		{
			b.DrawString(Game1.smallFont, _cachedHeader, new Vector2(rightX + 2, headerY + 2), headerColor, 0f, Vector2.Zero, _headerScale, SpriteEffects.None, 1f);
		}

		Hearth.CardSlip(b, _speechCard);
		Rectangle textBox = new Rectangle(_speechCard.X + 14, _speechCard.Y + 8, Math.Max(40, _speechCard.Width - 28), Math.Max(20, _speechCard.Height - 16));

		if (_state.IsAwaitingAi)
		{
			int dotIdx = (int)((Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0) * 2.5) & 3;
			Hearth.InkMiddle(b, _cachedAwaitingText + Dots[dotIdx], textBox, Hearth.LeafDeep, 0.84f);
		}
		else
		{
			int lh = Hearth.LineHeight(0.84f);
			int maxVisible = Math.Max(1, textBox.Height / lh);
			_lineScroll = Math.Clamp(_lineScroll, 0, Math.Max(0, _cachedLines.Count - maxVisible));
			for (int i = 0; i < maxVisible && i + _lineScroll < _cachedLines.Count; i++)
			{
				Hearth.Ink(b, _cachedLines[i + _lineScroll], new Vector2(textBox.X, textBox.Y + i * lh), Hearth.Quill, 0.84f);
			}
			if (_cachedLines.Count > maxVisible)
			{
				Rectangle track = new Rectangle(textBox.Right - 4, textBox.Y + 2, 4, textBox.Height - 4);
				Hearth.Fill(b, track, Hearth.Seam);
				int thumbH = Math.Max(12, track.Height * maxVisible / _cachedLines.Count);
				int thumbY = track.Y + (track.Height - thumbH) * _lineScroll / Math.Max(1, _cachedLines.Count - maxVisible);
				Hearth.Fill(b, new Rectangle(track.X, thumbY, track.Width, thumbH), Hearth.QuillPale);
			}
		}

		int mx = Game1.getMouseX();
		int my = Game1.getMouseY();

		if (_state.IsCompleted)
		{
			Hearth.Ink(b, _cachedFooterNote, new Vector2(rightX + 2, _ballotButton.Y + 10), Hearth.LeafDeep, 0.76f);
			bool hoverBallot = _ballotButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdOpenBallot;
			Hearth.PressPlate(b, _ballotButton, _cachedBallotLabel, primary: true, hover: hoverBallot, scale: 0.82f);
			return;
		}

		bool locked = IsInputLocked;
		for (int i = 0; i < _chipCount; i++)
		{
			Rectangle cr = _chipRects[i];
			bool focused = !locked && currentlySnappedComponent?.myID == IdChipBase + i;
			bool hover = !locked && (cr.Contains(mx, my) || focused);
			Rectangle drawn = hover ? new Rectangle(cr.X, cr.Y - 2, cr.Width, cr.Height) : cr;
			Color fill = hover ? Hearth.AmberPale : Hearth.Slip;
			Color border = hover ? Hearth.Amber : Hearth.SlipEdge;
			Hearth.Bordered(b, drawn, locked ? Hearth.ParchmentDeep : fill, border, 8, 2);

			List<string> lines = _chipLines[i];
			Color inkColor = locked ? Hearth.QuillPale : Hearth.Quill;
			if (lines.Count == 1 && _chipScales[i] >= 0.71f)
			{
				Hearth.InkMiddle(b, lines[0], drawn, inkColor, 0.72f);
			}
			else if (lines.Count > 0)
			{
				float sc = _chipScales[i];
				int lineH = Math.Max(12, (int)MathF.Round(Game1.smallFont.LineSpacing * sc));
				int totalH = lines.Count * lineH;
				int startY = drawn.Y + Math.Max(2, (drawn.Height - totalH) / 2);
				for (int l = 0; l < lines.Count; l++)
				{
					string line = lines[l];
					Vector2 sz = Game1.smallFont.MeasureString(line) * sc;
					float px = MathF.Round(drawn.Center.X - sz.X * 0.5f);
					float py = MathF.Round(startY + l * lineH);
					b.DrawString(Game1.smallFont, line, new Vector2(px, py), inkColor, 0f, Vector2.Zero, sc, SpriteEffects.None, 1f);
				}
			}
		}

		_input.Draw(b);
		bool sendDisabled = locked || _input.Text.Trim().Length == 0;
		bool sendHover = !sendDisabled && (_sendButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdSend);
		Hearth.PressPlate(b, _sendButton, _cachedSendLabel, primary: true, hover: sendHover, disabled: sendDisabled, scale: 0.80f);
	}

	private void SubmitCurrentInput()
	{
		string text = _input.Text.Trim();
		if (text.Length == 0)
		{
			Game1.playSound("cancel");
			return;
		}
		SubmitPitch(text);
	}

	private void SubmitPitch(string pitch)
	{
		if (IsInputLocked)
		{
			return;
		}
		string clean = (pitch ?? "").Trim();
		if (clean.Length == 0)
		{
			return;
		}
		ClosePadTextEntry(refocus: false);

		ElectionActionResult res = _submitPitch(clean);
		if (res.Ok)
		{
			_input.Text = "";
			_feedbackText = "";
			_feedbackUntilTicks = 0;
			Game1.playSound("smallSelect");
			SyncFromState(forceLayout: true);
		}
		else
		{
			_feedbackText = string.IsNullOrWhiteSpace(res.Message)
				? Tr.Get("election.debate.submitFail", "暂时无法提交这段陈词")
				: ShellText.Clean(res.Message);
			_feedbackUntilTicks = Game1.ticks + 180;
			RebuildDisplayCaches();
			Game1.playSound("cancel");
		}
	}

	private void TriggerOpenBallot()
	{
		Game1.playSound("bigSelect");
		if (_onOpenBallot != null)
		{
			exitThisMenu(playSound: false);
			_onOpenBallot();
		}
		else
		{
			CloseMenu();
		}
	}

	private void CloseMenu()
	{
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}

	private bool HasFeedback() => _feedbackText.Length > 0 && Game1.ticks <= _feedbackUntilTicks;

	private void OpenTextEntry()
	{
		if (IsInputLocked || Game1.textEntry != null)
		{
			return;
		}
		_input.Focus();
		Texture2D? boxTex = null;
		try
		{
			boxTex = Game1.content?.Load<Texture2D>("LooseSprites\\textBox");
		}
		catch (Exception)
		{
		}
		TextBox tb = new TextBox(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = _input.Bounds.X,
			Y = _input.Bounds.Y,
			Width = Math.Clamp(_input.Bounds.Width, 240, 640),
			Height = 48,
			textLimit = MaxPitchChars,
			limitWidth = false,
			TitleText = Tr.Get("election.debate.padInputTitle", "输入竞选辩论发言"),
			Text = _input.Text
		};
		tb.OnEnterPressed += sender =>
		{
			if (sender != null)
			{
				_input.Text = sender.Text ?? "";
			}
			ClosePadTextEntry();
		};
		_padTextBox = tb;
		tb.Selected = true;
		Game1.showTextEntry(tb);
	}

	private void ClosePadTextEntry(bool refocus = true)
	{
		if (_padTextBox != null)
		{
			_input.Text = _padTextBox.Text ?? "";
			_padTextBox.Selected = false;
			_padTextBox = null;
		}
		if (refocus && !IsInputLocked)
		{
			_input.Focus();
		}
	}

	private void FitHeaderText(string rawHeader, int maxWidth)
	{
		string clean = rawHeader ?? "";
		if (Hearth.Width(clean, 0.72f) <= maxWidth)
		{
			_headerScale = 1f;
			_cachedHeader = clean;
			return;
		}
		string fixedText = Glyphs.Fix(clean);
		if (Game1.smallFont.MeasureString(fixedText).X * 0.86f <= maxWidth)
		{
			_headerScale = 0.86f;
			_cachedHeader = fixedText;
			return;
		}
		_headerScale = 0.80f;
		_cachedHeader = TruncateRaw(clean, maxWidth, 0.80f);
	}

	private void FitChipText(int index, string cleanChip, int maxWidth)
	{
		List<string> target = _chipLines[index];
		target.Clear();
		if (string.IsNullOrEmpty(cleanChip))
		{
			_chipScales[index] = 0.72f;
			return;
		}

		int availW = Math.Max(32, maxWidth);
		if (Hearth.Width(cleanChip, 0.72f) <= availW)
		{
			target.Add(cleanChip);
			_chipScales[index] = 0.72f;
			return;
		}

		float[] candidates = { 0.68f, 0.64f, 0.60f, 0.56f, 0.52f };
		string[]? lastSplit = null;
		float chosenScale = candidates[^1];
		for (int s = 0; s < candidates.Length; s++)
		{
			float sc = candidates[s];
			int wrapW = Math.Max(32, (int)(availW / sc));
			string wrapped = Game1.parseText(Glyphs.Fix(cleanChip), Game1.smallFont, wrapW);
			string[] split = wrapped.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
			if (split.Length <= 2)
			{
				_chipScales[index] = sc;
				for (int i = 0; i < split.Length; i++)
				{
					target.Add(split[i].Trim());
				}
				return;
			}
			lastSplit = split;
		}

		_chipScales[index] = chosenScale;
		if (lastSplit != null && lastSplit.Length >= 2)
		{
			target.Add(lastSplit[0].Trim());
			string rest = string.Join(" ", lastSplit, 1, lastSplit.Length - 1).Trim();
			target.Add(TruncateRaw(rest, availW, chosenScale));
		}
		else
		{
			target.Add(TruncateRaw(cleanChip, availW, chosenScale));
		}
	}

	private static string TruncateRaw(string text, float maxWidth, float scale)
	{
		string fixedText = Glyphs.Fix(text ?? "");
		SpriteFont font = Game1.smallFont;
		if (font.MeasureString(fixedText).X * scale <= maxWidth)
		{
			return fixedText;
		}
		float room = Math.Max(0f, maxWidth - font.MeasureString("…").X * scale);
		int n = fixedText.Length;
		while (n > 0 && font.MeasureString(fixedText.Substring(0, n)).X * scale > room)
		{
			n--;
		}
		return fixedText.Substring(0, n) + "…";
	}

	private static void EnsureCachedLines(string source, int maxWidth, ref string cachedSource, ref int cachedWidth, List<string> target, float scale)
	{
		string clean = source ?? "";
		int w = Math.Max(40, maxWidth);
		if (cachedSource == clean && cachedWidth == w)
		{
			return;
		}
		cachedSource = clean;
		cachedWidth = w;
		target.Clear();
		target.AddRange(Hearth.WrapLines(clean, w, scale));
	}
}
