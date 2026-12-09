using System;
using System.Collections.Generic;
using AISV.Core.Dialogue;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.Game.Outings;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Outings;

/// <summary>
/// v0.8.0 正式约会三幕演出与 AI 反向求婚/修罗场质询底部剧场式对话叠加层。
/// 严格贴合底部 8% 遮幅黑边上方，保留屏幕中上部 60%+ 视野以展示情侣站位、布景道具与单膝下跪献戒动画。
/// </summary>
public sealed class FormalDateMenu : IClickableMenu
{
	private const int MaxReplyChars = 200;

	private const int IdClose = 100;
	private const int IdChipBase = 200;
	private const int IdInput = 300;
	private const int IdSend = 400;
	private const int IdCloseAction = 401;
	private const int IdConfirmAccept = 500;
	private const int IdConfirmCancel = 501;

	private static readonly string[] Dots = { "", ".", "..", "..." };

	private readonly FormalDateService _service;
	private readonly TextArea _input = new TextArea(MaxReplyChars);

	private readonly Rectangle[] _chipRects = new Rectangle[3];
	private readonly string[] _chipTitles = new string[3];
	private readonly string[] _chipTexts = new string[3];
	private int _chipCount = 3;

	private readonly List<string> _cachedNpcLines = new List<string>(12);
	private string _cachedNpcSource = "";
	private int _cachedNpcWidth;

	private readonly List<string> _cachedModalLines = new List<string>(8);
	private string _cachedModalSource = "";
	private int _cachedModalWidth;

	private NPC? _partnerNpc;
	private NPC? _witnessNpc;
	private string _npcDisplay = "";
	private FormalVenueId _venue = FormalVenueId.BeachSunset;
	private DateAct _act = DateAct.Icebreaker;
	private int _score = FormalDateRules.InitialScore;
	private DateGrade _grade = DateGrade.B;
	private string _emotion = Emotion.Neutral;
	private string _npcLine = "";
	private string _actionNote = "";
	private string _completionCaption = "";

	private bool _isProposalMode;
	private ProposalBranch _branch = ProposalBranch.Sweet;
	private ProposalIntent _proposalOutcome = ProposalIntent.Unclear;
	private ProposalIntent _pendingIntent = ProposalIntent.Unclear;
	private bool _showingSecondaryConfirm;
	private bool _completed;
	private bool _compact;
	private bool _wasAwaitingAiTurn;
	private int _modalDismissedTick = -1;
	private int _lineScroll;

	private bool _backspaceHeld;
	private double _backspaceTimer;
	private TextBox? _padTextBox;

	private Rectangle _panel, _leftCard, _portraitTargetRect, _nameRect, _actPillRect, _badgePillRect, _subBadgeRect;
	private Rectangle _speechCard, _sendButton, _closeActionButton, _confirmModal, _confirmAcceptBtn, _confirmCancelBtn;

	public FormalDateMenu(FormalDateService service)
	{
		_service = service ?? throw new ArgumentNullException(nameof(service));
		_service.OnSessionUpdated += HandleSessionUpdated;
		_service.OnProposalUpdated += HandleProposalUpdated;

		SyncFromServiceInitial();
		InitQuickChips();
		Layout();

		if (!IsInputLocked) _input.Focus();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus) snapToDefaultClickableComponent();
		Game1.playSound("bigSelect");
	}

	private bool IsInputLocked => _completed || _showingSecondaryConfirm || _service.IsAwaitingAiTurn;

	private void SyncFromServiceInitial()
	{
		_partnerNpc = _service.PartnerNpc;
		_witnessNpc = _service.ThirdPartyWitness;

		if (_service.IsProposalSession)
		{
			_isProposalMode = true;
			_venue = _service.ActiveVenue;
			_branch = _service.ActiveBranch;
			_npcDisplay = ResolveNpcDisplay(_partnerNpc, null);
			ReverseProposalAiScript? script = _service.ActiveProposalScript;
			_npcLine = script?.Says ?? "";
			_emotion = Emotion.Normalize(script?.Emotion);
			_actionNote = "";
			_showingSecondaryConfirm = _service.IsPendingSecondaryConfirm;
			if (_showingSecondaryConfirm)
			{
				(_pendingIntent, _, _) = ReverseProposalRules.ParseProposalResponse(_service.PendingConfirmPlayerText);
			}
			_input.Placeholder = Tr.Get("date.ui.proposalPlaceholder", "写下你对求婚的回复…（Enter 发送）");
			return;
		}

		_isProposalMode = false;
		_input.Placeholder = Tr.Get("date.ui.datePlaceholder", "说点什么回应今晚的气氛…（Enter 发送）");
		if (_service.ActiveDate is { } session)
		{
			ApplySessionSnapshot(session);
		}
	}

	private void ApplySessionSnapshot(FormalDateSession session)
	{
		_npcDisplay = ResolveNpcDisplay(_partnerNpc, session.NpcDisplay);
		_venue = session.Venue;
		_act = session.Act;
		_score = session.Score;
		_grade = session.Grade;
		_emotion = Emotion.Normalize(session.Emotion);
		_completionCaption = session.AiCaption;

		if (session.Turns.Count > 0)
		{
			FormalDateTurn last = session.Turns[^1];
			_npcLine = last.NpcLine;
			_actionNote = last.ActionNote;
		}
		else
		{
			string venueTitle = FormalDateRules.VenueTitle(session.Venue);
			string propDesc = FormalDateRules.VenuePropDescription(session.Venue);
			_npcLine = Tr.Get("date.ui.openingLine", "你们并肩来到「{{venue}}」。{{prop}}，想先说点什么？",
				("venue", venueTitle), ("prop", propDesc));
			_actionNote = propDesc;
		}

		_lineScroll = 0;
		_cachedNpcSource = "";
		if (session.Act == DateAct.Completed) EnterCompletedState();
	}

	private void HandleSessionUpdated(FormalDateSession session)
	{
		if (session == null || _isProposalMode) return;
		_partnerNpc ??= _service.PartnerNpc;
		_input.Text = "";
		ApplySessionSnapshot(session);
		if (!_completed) { _input.Locked = false; _input.Focus(); }
		Layout();
	}

	private void HandleProposalUpdated(ReverseProposalAiScript script, ProposalBranch branch, NPC? witness)
	{
		if (!_isProposalMode || _completed || script == null) return;
		_venue = _service.ActiveVenue;
		_branch = branch;
		_witnessNpc = witness ?? _service.ThirdPartyWitness;
		_partnerNpc ??= _service.PartnerNpc;
		_npcDisplay = ResolveNpcDisplay(_partnerNpc, null);
		_npcLine = script.Says;
		_emotion = Emotion.Normalize(script.Emotion);
		_lineScroll = 0;
		_cachedNpcSource = "";
		Layout();
	}

	private void InitQuickChips()
	{
		if (_isProposalMode)
		{
			_chipCount = 2;
			_chipTitles[0] = Tr.Get("date.ui.chipAcceptProposal", "欣然答应");
			_chipTexts[0] = Tr.Get("date.ui.chipAcceptProposalText", "我愿意，余生请多指教。");

			_chipTitles[1] = Tr.Get("date.ui.chipDeferProposal", "暂缓回复");
			_chipTexts[1] = Tr.Get("date.ui.chipDeferProposalText", "抱歉，我还没准备好结婚。");
			return;
		}

		_chipCount = 3;
		_chipTitles[0] = Tr.Get("date.ui.chipGentle", "温柔回应");
		_chipTexts[0] = Tr.Get("date.ui.chipGentleText", "能和你一起来到这里，今晚的风都变得很温柔。");

		_chipTitles[1] = Tr.Get("date.ui.chipTease", "打趣撩拨");
		_chipTexts[1] = Tr.Get("date.ui.chipTeaseText", "老实说，你今天是不是特意打扮过来见我的？");

		_chipTitles[2] = Tr.Get("date.ui.chipListen", "认真倾听");
		_chipTexts[2] = Tr.Get("date.ui.chipListenText", "我在听呢，今天发生的事我都想听你慢慢说。");
	}

	private void Layout()
	{
		int uiVw = Math.Max(480, Game1.uiViewport.Width);
		int uiVh = Math.Max(360, Game1.uiViewport.Height);
		int letterboxH = Math.Max(2, (int)MathF.Round(uiVh * FormalDateRenderer.LetterboxRatio));

		int w = Math.Min(920, Math.Max(420, uiVw - 48));
		int h = Math.Clamp((int)MathF.Round(uiVh * 0.34f), 204, 274);
		if (uiVh >= 680) h = Math.Max(h, 244);
		int x = (uiVw - w) / 2;
		int y = Math.Max(letterboxH + 8, uiVh - letterboxH - h - 8);

		xPositionOnScreen = x;
		yPositionOnScreen = y;
		width = w;
		height = h;
		_panel = new Rectangle(x, y, w, h);
		_compact = h < 244;

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 42, _panel.Y + 10, 32, 32),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 2.6f) { myID = IdClose };

		int padX = _compact ? 16 : 20, padTop = _compact ? 10 : 14, padBot = _compact ? 10 : 14;
		int innerW = w - padX * 2;
		int leftW = Math.Clamp((int)(innerW * 0.24f), 160, 208);
		_leftCard = new Rectangle(_panel.X + padX, _panel.Y + padTop, leftW, h - padTop - padBot);

		int portraitBase = _compact ? 60 : 70;
		int portraitCenterY = _panel.Y + (_compact ? 49 : 55);
		_portraitTargetRect = new Rectangle(_leftCard.Center.X - portraitBase / 2, portraitCenterY - portraitBase / 2, portraitBase, portraitBase);

		int metaTop = _panel.Y + (_compact ? 101 : 114);
		int nameH = _compact ? 24 : 26, pillH = 28;
		_nameRect = new Rectangle(_leftCard.X + 4, metaTop, _leftCard.Width - 8, nameH);
		_actPillRect = new Rectangle(_leftCard.X + 6, _nameRect.Bottom + 3, _leftCard.Width - 12, pillH);
		_badgePillRect = new Rectangle(_leftCard.X + 6, _actPillRect.Bottom + 4, _leftCard.Width - 12, pillH);
		_subBadgeRect = new Rectangle(_leftCard.X + 6, _badgePillRect.Bottom + 3, _leftCard.Width - 12, 22);

		int rightX = _leftCard.Right + (_compact ? 12 : 16);
		int rightW = Math.Max(200, _panel.Right - padX - rightX);
		int contentBottom = _panel.Bottom - padBot;
		int speechTop = _panel.Y + padTop + (_compact ? 22 : 24);

		if (_completed)
		{
			int btnH = _compact ? 38 : 42, btnW = Math.Min(210, rightW);
			_closeActionButton = new Rectangle(rightX + rightW - btnW, contentBottom - btnH, btnW, btnH);
			_speechCard = new Rectangle(rightX, speechTop, rightW, Math.Max(60, _closeActionButton.Y - 8 - speechTop));
			_input.Bounds = Rectangle.Empty;
			_sendButton = Rectangle.Empty;
			Array.Clear(_chipRects);
		}
		else
		{
			int rowGap = _compact ? 5 : 8, inputH = _compact ? 42 : 46, chipH = _compact ? 32 : 34;
			int inputY = contentBottom - inputH;
			int chipY = inputY - rowGap - chipH;
			_speechCard = new Rectangle(rightX, speechTop, rightW, Math.Max(54, chipY - rowGap - speechTop));

			int chipGap = 8, count = Math.Max(1, _chipCount);
			int chipW = (rightW - chipGap * (count - 1)) / count;
			for (int i = 0; i < _chipRects.Length; i++)
			{
				_chipRects[i] = i < count
					? new Rectangle(rightX + i * (chipW + chipGap), chipY, i == count - 1 ? rightW - (chipW + chipGap) * (count - 1) : chipW, chipH)
					: Rectangle.Empty;
			}

			int sendW = Math.Clamp((int)Hearth.Width(Tr.Get("date.ui.btnSend", "发送"), 0.82f) + 32, 92, 138);
			_sendButton = new Rectangle(rightX + rightW - sendW, inputY, sendW, inputH);
			_input.Bounds = new Rectangle(rightX, inputY, Math.Max(120, rightW - sendW - 8), inputH);
			_closeActionButton = Rectangle.Empty;
		}

		LayoutSecondaryModal(uiVw, uiVh);
		_cachedNpcSource = "";
		_cachedModalSource = "";
		RebuildFocusChain();
	}

	private void LayoutSecondaryModal(int uiVw, int uiVh)
	{
		int modalW = Math.Min(540, Math.Max(320, uiVw - 48));
		int textW = modalW - 52;
		string body = BuildModalBodyText();
		EnsureCachedLines(body, textW, ref _cachedModalSource, ref _cachedModalWidth, _cachedModalLines, 0.8f);

		int bodyH = Math.Max(1, _cachedModalLines.Count) * Hearth.LineHeight(0.8f);
		int btnH = 44;
		int modalH = Math.Clamp(26 + 38 + bodyH + 22 + btnH + 24, 190, uiVh - 40);
		int letterboxH = Math.Max(2, (int)MathF.Round(uiVh * FormalDateRenderer.LetterboxRatio));
		int upperBandBottom = Math.Max(letterboxH + modalH + 16, _panel.Y - 12);
		int preferredY = letterboxH + Math.Max(14, (upperBandBottom - letterboxH - modalH) / 4);
		int modalY = Math.Clamp(preferredY, 12, Math.Max(12, uiVh - modalH - 12));
		_confirmModal = new Rectangle((uiVw - modalW) / 2, modalY, modalW, modalH);

		int btnGap = 14;
		int halfW = (modalW - 52 - btnGap) / 2;
		int btnY = _confirmModal.Bottom - 22 - btnH;
		_confirmAcceptBtn = new Rectangle(_confirmModal.X + 26, btnY, halfW, btnH);
		_confirmCancelBtn = new Rectangle(_confirmAcceptBtn.Right + btnGap, btnY, modalW - 52 - halfW - btnGap, btnH);
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		List<List<ClickableComponent>> rows = new List<List<ClickableComponent>>();
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new ClickableComponent(bounds, name) { myID = id };

		if (_showingSecondaryConfirm)
		{
			rows.Add(new List<ClickableComponent> { Comp(IdConfirmAccept, _confirmAcceptBtn, "confirmAccept"), Comp(IdConfirmCancel, _confirmCancelBtn, "confirmCancel") });
		}
		else
		{
			if (upperRightCloseButton != null) rows.Add(new List<ClickableComponent> { upperRightCloseButton });
			if (_completed) rows.Add(new List<ClickableComponent> { Comp(IdCloseAction, _closeActionButton, "closeDate") });
			else if (!_service.IsAwaitingAiTurn)
			{
				List<ClickableComponent> chipRow = new List<ClickableComponent>(_chipCount);
				for (int i = 0; i < _chipCount; i++)
				{
					if (_chipRects[i].Width > 0) chipRow.Add(Comp(IdChipBase + i, _chipRects[i], "chip_" + i));
				}
				if (chipRow.Count > 0) rows.Add(chipRow);
				rows.Add(new List<ClickableComponent> { Comp(IdInput, _input.Bounds, "dateInput"), Comp(IdSend, _sendButton, "sendReply") });
			}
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

		bool awaiting = _service.IsAwaitingAiTurn;
		bool leftAwaiting = _wasAwaitingAiTurn && !awaiting;
		_wasAwaitingAiTurn = awaiting;

		if (prevId >= 0 && !(leftAwaiting && prevId == IdClose))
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
		int targetId = _showingSecondaryConfirm ? IdConfirmCancel : _completed ? IdCloseAction : IdInput;
		currentlySnappedComponent = getComponentWithID(targetId) ?? allClickableComponents[0];
		snapCursorToCurrentSnappedComponent();
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds) { base.gameWindowSizeChanged(oldBounds, newBounds); Layout(); }

	public override void applyMovementKey(int direction) { if (Game1.textEntry == null) base.applyMovementKey(direction); }

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (_modalDismissedTick == Game1.ticks) return;
		if (_showingSecondaryConfirm)
		{
			if (_confirmAcceptBtn.Contains(x, y)) ConfirmSecondaryModal();
			else if (_confirmCancelBtn.Contains(x, y)) CancelSecondaryConfirm();
			return;
		}
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y)) { CloseMenu(); return; }
		if (_completed) { if (_closeActionButton.Contains(x, y)) CloseMenu(); return; }
		if (_service.IsAwaitingAiTurn) return;

		for (int i = 0; i < _chipCount; i++)
		{
			if (_chipRects[i].Contains(x, y)) { SubmitText(_chipTexts[i]); return; }
		}
		if (_input.Bounds.Contains(x, y))
		{
			_input.Focus();
			if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse) OpenTextEntry();
		}
		else if (_sendButton.Contains(x, y)) SubmitCurrentInput();
	}

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (IsInputLocked) return;
		for (int i = 0; i < _chipCount; i++)
		{
			if (_chipRects[i].Contains(x, y)) { _input.Text = _chipTexts[i]; _input.Focus(); Game1.playSound("smallSelect"); return; }
		}
	}

	public override void receiveScrollWheelAction(int direction) { if (!_showingSecondaryConfirm) _lineScroll = Math.Max(0, _lineScroll + (direction < 0 ? 1 : -1)); }

	public override void receiveKeyPress(Keys key)
	{
		if (Game1.textEntry != null) return;
		if (_showingSecondaryConfirm)
		{
			if (key == Keys.Escape) CancelSecondaryConfirm();
			else if (key == Keys.Enter) { if (currentlySnappedComponent?.myID == IdConfirmAccept) ConfirmSecondaryModal(); else CancelSecondaryConfirm(); }
			return;
		}
		if (key == Keys.Escape) { CloseMenu(); return; }
		if (key == Keys.Enter)
		{
			if (_completed) { CloseMenu(); return; }
			if (_service.IsAwaitingAiTurn) return;
			KeyboardState ks = Keyboard.GetState();
			if (ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift)) _input.NewLine();
			else SubmitCurrentInput();
			return;
		}
		if (key == Keys.Back && !IsInputLocked) { _input.DeleteChar(); _backspaceHeld = true; _backspaceTimer = 0; }
		// 吞掉 E / 背包 / 菜单快捷键，避免打字期间误关约会叠层。
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (Game1.textEntry != null) return;
		if (button == Buttons.B) { if (_showingSecondaryConfirm) CancelSecondaryConfirm(); else CloseMenu(); return; }
		if (button == Buttons.A && Game1.options.gamepadControls)
		{
			if (_showingSecondaryConfirm)
			{
				_modalDismissedTick = Game1.ticks;
				if (currentlySnappedComponent?.myID == IdConfirmAccept) ConfirmSecondaryModal(); else CancelSecondaryConfirm();
				return;
			}
			if (!IsInputLocked)
			{
				int mx = Game1.getMouseX(), my = Game1.getMouseY();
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
			if (cid >= 0 && cid < _chipCount) SubmitText(_chipTexts[cid]);
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());

		if (!_completed && _service.ActiveDate == null && !_service.IsProposalSession) { exitThisMenu(playSound: false); return; }
		if (_wasAwaitingAiTurn && !_service.IsAwaitingAiTurn && !_completed) RebuildFocusChain();

		if (_padTextBox != null)
		{
			_input.Text = _padTextBox.Text ?? "";
			if (Game1.textEntry == null) ClosePadTextEntry();
		}
		else if (!IsInputLocked && Game1.textEntry == null && Game1.keyboardDispatcher.Subscriber == null)
		{
			_input.Focus();
		}

		if (_backspaceHeld && Keyboard.GetState().IsKeyDown(Keys.Back) && !IsInputLocked)
		{
			_backspaceTimer += time.ElapsedGameTime.TotalMilliseconds;
			if (_backspaceTimer >= 400) { _backspaceTimer -= 50; _input.DeleteChar(); }
		}
		else _backspaceHeld = false;

		if (_input.Locked != IsInputLocked) _input.Locked = IsInputLocked;
	}

	protected override void cleanupBeforeExit()
	{
		_service.OnSessionUpdated -= HandleSessionUpdated;
		_service.OnProposalUpdated -= HandleProposalUpdated;
		ClosePadTextEntry(refocus: false);
		if (Game1.textEntry != null) Game1.closeTextEntry();
		_input.Blur();
		if (!_completed && (_service.ActiveDate != null || _service.IsProposalSession)) _service.Cleanup();
		base.cleanupBeforeExit();
	}

	private void SubmitCurrentInput()
	{
		string text = _input.Text.Trim();
		if (text.Length == 0)
		{
			Game1.playSound("cancel");
			return;
		}
		SubmitText(text);
	}

	private void SubmitText(string text)
	{
		if (IsInputLocked)
		{
			return;
		}
		string clean = (text ?? "").Trim();
		if (clean.Length == 0)
		{
			return;
		}
		ClosePadTextEntry(refocus: false);

		if (_isProposalMode)
		{
			ProposalReplyOutcome outcome = _service.SubmitProposalReply(clean);
			if (outcome.NeedsSecondaryConfirm)
			{
				(_pendingIntent, _, _) = ReverseProposalRules.ParseProposalResponse(clean);
				_showingSecondaryConfirm = true;
				_input.Blur();
				LayoutSecondaryModal(Math.Max(480, Game1.uiViewport.Width), Math.Max(360, Game1.uiViewport.Height));
				RebuildFocusChain();
				Game1.playSound("smallSelect");
				return;
			}
			ApplyProposalOutcome(outcome);
			return;
		}

		_input.Locked = true;
		_input.Blur();
		if (_service.SubmitTurn(clean))
		{
			Game1.playSound("smallSelect");
			RebuildFocusChain();
		}
		else
		{
			_input.Locked = false;
			_input.Focus();
			Game1.playSound("cancel");
		}
	}

	private void ConfirmSecondaryModal()
	{
		string pending = _service.PendingConfirmPlayerText;
		string effectiveReply = _pendingIntent == ProposalIntent.Unclear
			? Tr.Get("date.ui.chipAcceptProposalText", "我愿意，余生请多指教。")
			: pending;

		_showingSecondaryConfirm = false;
		ProposalReplyOutcome outcome = _service.SubmitProposalReply(effectiveReply, confirmedOverride: true);
		ApplyProposalOutcome(outcome);
	}

	private void CancelSecondaryConfirm()
	{
		_showingSecondaryConfirm = false;
		if (!string.IsNullOrWhiteSpace(_service.PendingConfirmPlayerText))
		{
			_input.Text = _service.PendingConfirmPlayerText;
		}
		_input.Locked = false;
		_input.Focus();
		RebuildFocusChain();
		Game1.playSound("smallDeSelect");
	}

	private void ApplyProposalOutcome(ProposalReplyOutcome outcome)
	{
		if (!string.IsNullOrWhiteSpace(outcome.NpcLine))
		{
			_npcLine = outcome.NpcLine;
			_cachedNpcSource = "";
			_lineScroll = 0;
		}
		if (!outcome.Handled && !outcome.NeedsSecondaryConfirm)
		{
			_emotion = "sad";
			EnterCompletedState();
			Game1.playSound("cancel");
			return;
		}
		_proposalOutcome = outcome.Intent;
		_emotion = outcome.Intent == ProposalIntent.Accept ? "love" : "sad";
		EnterCompletedState();
		Game1.playSound(outcome.Intent == ProposalIntent.Accept ? "reward" : "smallDeSelect");
	}

	private void EnterCompletedState()
	{
		_completed = true;
		_showingSecondaryConfirm = false;
		_input.Locked = true;
		_input.Blur();
		Layout();
	}

	private void CloseMenu()
	{
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}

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
		catch
		{
		}
		TextBox tb = new TextBox(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = _input.Bounds.X,
			Y = _input.Bounds.Y,
			Width = Math.Clamp(_input.Bounds.Width, 240, 640),
			Height = 48,
			textLimit = MaxReplyChars,
			limitWidth = false,
			TitleText = Tr.Get("date.ui.padInputTitle", "输入约会回应"),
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

	public override void draw(SpriteBatch b)
	{
		// 保留上中部 60%+ 视野完全无遮挡，仅在底部三分之一绘制剧场对白叠加框。
		Hearth.WoodFrame(b, _panel);
		FrameDecor.DrawSmall(b, _panel);
		DrawLeftPortraitColumn(b);
		DrawRightDialogueColumn(b);
		upperRightCloseButton?.draw(b);

		if (_showingSecondaryConfirm)
		{
			DrawSecondaryConfirmModal(b);
		}
		drawMouse(b);
	}

	private void DrawLeftPortraitColumn(SpriteBatch b)
	{
		Hearth.CardSlip(b, _leftCard);
		FormalDateRenderer.DrawPortraitCloseup(b, _partnerNpc, _emotion, _portraitTargetRect, FormalDateRenderer.DefaultCloseupScale);

		int maxW = Math.Max(40, _nameRect.Width);
		string shownName = Hearth.Truncate(_npcDisplay, maxW, 0.85f);
		Vector2 nameSize = Hearth.Measure(shownName, 0.85f);
		Hearth.InkBold(b, shownName, new Vector2(_nameRect.Center.X - nameSize.X / 2f, _nameRect.Y + 2), Hearth.Quill, 0.85f);

		(string actText, Color actFill, Color actBorder, Color actInk) = ResolveActBadge();
		Hearth.Bordered(b, _actPillRect, actFill, actBorder, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(actText, _actPillRect.Width - 12, 0.72f), _actPillRect, actInk, 0.72f);

		(string badgeText, Color badgeFill, Color badgeBorder, Color badgeInk) = ResolveSecondaryBadge();
		Hearth.Bordered(b, _badgePillRect, badgeFill, badgeBorder, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(badgeText, _badgePillRect.Width - 12, 0.7f), _badgePillRect, badgeInk, 0.7f);

		if (!_compact && _subBadgeRect.Bottom <= _leftCard.Bottom)
		{
			if (_isProposalMode && _witnessNpc != null)
			{
				string witnessName = !string.IsNullOrWhiteSpace(_witnessNpc.displayName) ? _witnessNpc.displayName : _witnessNpc.Name;
				string witnessText = Tr.Get("date.ui.witnessPill", "在场：{{name}}", ("name", witnessName));
				Hearth.InkMiddle(b, Hearth.Truncate(witnessText, _subBadgeRect.Width, 0.68f), _subBadgeRect, Hearth.Berry, 0.68f);
			}
			else if (!_isProposalMode)
			{
				string venueShort = FormalDateRules.VenueTitle(_venue);
				Hearth.InkMiddle(b, Hearth.Truncate(venueShort, _subBadgeRect.Width, 0.68f), _subBadgeRect, Hearth.QuillSoft, 0.68f);
			}
		}
	}

	private void DrawRightDialogueColumn(SpriteBatch b)
	{
		int rightX = _speechCard.X;
		int headerW = Math.Max(80, _speechCard.Width - 44);
		int headerY = _leftCard.Y + 2;

		string topHint = _isProposalMode
			? BranchSubtitle()
			: (!string.IsNullOrWhiteSpace(_actionNote) ? _actionNote : FormalDateRules.VenueTitle(_venue));
		if (_isProposalMode && (_compact || _subBadgeRect.Bottom > _leftCard.Bottom) && _witnessNpc != null)
		{
			string witnessName = !string.IsNullOrWhiteSpace(_witnessNpc.displayName) ? _witnessNpc.displayName : _witnessNpc.Name;
			topHint += " · " + Tr.Get("date.ui.witnessPill", "在场：{{name}}", ("name", witnessName));
		}
		Hearth.Ink(b, Hearth.Truncate(topHint, headerW, 0.72f), new Vector2(rightX + 2, headerY), Hearth.QuillSoft, 0.72f);

		Hearth.CardSlip(b, _speechCard);
		Rectangle textBox = new Rectangle(_speechCard.X + 14, _speechCard.Y + 8, Math.Max(40, _speechCard.Width - 28), Math.Max(20, _speechCard.Height - 16));

		if (_service.IsAwaitingAiTurn)
		{
			int dotIdx = (int)((Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0) * 2.5) & 3;
			string waitText = Tr.Get("date.ui.awaiting", "{{name}}正在轻声回应", ("name", _npcDisplay)) + Dots[dotIdx];
			Hearth.InkMiddle(b, Hearth.Truncate(waitText, textBox.Width, 0.85f), textBox, Hearth.LeafDeep, 0.85f);
		}
		else
		{
			EnsureCachedLines(_npcLine, textBox.Width - 10, ref _cachedNpcSource, ref _cachedNpcWidth, _cachedNpcLines, 0.85f);
			int lh = Hearth.LineHeight(0.85f);
			int maxVisible = Math.Max(1, textBox.Height / lh);
			_lineScroll = Math.Clamp(_lineScroll, 0, Math.Max(0, _cachedNpcLines.Count - maxVisible));
			for (int i = 0; i < maxVisible && i + _lineScroll < _cachedNpcLines.Count; i++)
			{
				Hearth.Ink(b, _cachedNpcLines[i + _lineScroll], new Vector2(textBox.X, textBox.Y + i * lh), Hearth.Quill, 0.85f);
			}
			if (_cachedNpcLines.Count > maxVisible)
			{
				Rectangle track = new Rectangle(textBox.Right - 4, textBox.Y + 2, 4, textBox.Height - 4);
				Hearth.Fill(b, track, Hearth.Seam);
				int thumbH = Math.Max(12, track.Height * maxVisible / _cachedNpcLines.Count);
				int thumbY = track.Y + (track.Height - thumbH) * _lineScroll / Math.Max(1, _cachedNpcLines.Count - maxVisible);
				Hearth.Fill(b, new Rectangle(track.X, thumbY, track.Width, thumbH), Hearth.QuillPale);
			}
		}

		int mx = Game1.getMouseX();
		int my = Game1.getMouseY();

		if (_completed)
		{
			string footerNote = _isProposalMode
				? (_proposalOutcome == ProposalIntent.Accept
					? Tr.Get("date.ui.engagedNote", "已订婚，三日后举办婚礼！")
					: Tr.Get("date.ui.declinedNote", "已礼貌回复对方。"))
				: Tr.Get("date.ui.polaroidNote", "拍立得题字：《{{caption}}》", ("caption", _completionCaption));
			int noteAvail = Math.Max(40, _closeActionButton.X - rightX - 12);
			Hearth.Ink(b, Hearth.Truncate(footerNote, noteAvail, 0.78f), new Vector2(rightX + 2, _closeActionButton.Y + 10), _isProposalMode && _proposalOutcome == ProposalIntent.Accept ? Hearth.LeafDeep : Hearth.QuillSoft, 0.78f);

			string closeText = _isProposalMode
				? Tr.Get("date.ui.btnClose", "关闭")
				: Tr.Get("date.ui.btnFinish", "完成并离开");
			bool hoverClose = _closeActionButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdCloseAction;
			Hearth.PressPlate(b, _closeActionButton, closeText, primary: true, hover: hoverClose, scale: 0.82f);
			return;
		}

		bool locked = IsInputLocked;
		for (int i = 0; i < _chipCount; i++)
		{
			Rectangle cr = _chipRects[i];
			bool focused = !locked && currentlySnappedComponent?.myID == IdChipBase + i;
			bool hover = !locked && (cr.Contains(mx, my) || focused);
			Rectangle drawn = hover ? new Rectangle(cr.X, cr.Y - 2, cr.Width, cr.Height) : cr;
			Color fill = _isProposalMode && i == 0 ? (hover ? Hearth.LeafPale : Hearth.Honey) : (hover ? Hearth.AmberPale : Hearth.Slip);
			Color border = _isProposalMode && i == 0 ? Hearth.Leaf : (hover ? Hearth.Amber : Hearth.SlipEdge);
			Hearth.Bordered(b, drawn, locked ? Hearth.ParchmentDeep : fill, border, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(_chipTitles[i], Math.Max(18, drawn.Width - 12), 0.72f), drawn, locked ? Hearth.QuillPale : Hearth.Quill, 0.72f);
		}

		_input.Draw(b);
		bool sendDisabled = locked || _input.Text.Trim().Length == 0;
		bool sendHover = !sendDisabled && (_sendButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdSend);
		Hearth.PressPlate(b, _sendButton, Tr.Get("date.ui.btnSend", "发送"), primary: true, hover: sendHover, disabled: sendDisabled, scale: 0.82f);
	}

	private void DrawSecondaryConfirmModal(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Math.Max(1, Game1.uiViewport.Width), Math.Max(1, Game1.uiViewport.Height)), Color.Black * 0.52f);
		Hearth.WoodFrame(b, _confirmModal);
		FrameDecor.DrawSmall(b, _confirmModal);

		string title = _pendingIntent == ProposalIntent.Decline
			? Tr.Get("date.proposal.confirmDeclineTitle", "确认婉拒求婚？")
			: Tr.Get("date.proposal.confirmTitle", "确认接受求婚？");
		Hearth.InkBold(b, Hearth.Truncate(title, _confirmModal.Width - 52, 0.95f), new Vector2(_confirmModal.X + 26, _confirmModal.Y + 24), Hearth.Quill, 0.95f);

		int bodyX = _confirmModal.X + 26;
		int bodyY = _confirmModal.Y + 62;
		int textW = _confirmModal.Width - 52;
		EnsureCachedLines(BuildModalBodyText(), textW, ref _cachedModalSource, ref _cachedModalWidth, _cachedModalLines, 0.8f);
		int lh = Hearth.LineHeight(0.8f);
		int maxBodyY = _confirmAcceptBtn.Y - 8;
		for (int i = 0; i < _cachedModalLines.Count; i++)
		{
			int ly = bodyY + i * lh;
			if (ly + lh > maxBodyY) break;
			Hearth.Ink(b, _cachedModalLines[i], new Vector2(bodyX, ly), Hearth.QuillSoft, 0.8f);
		}

		int mx = Game1.getMouseX();
		int my = Game1.getMouseY();
		string confirmText = _pendingIntent == ProposalIntent.Decline
			? Tr.Get("date.proposal.confirmDeclineBtn", "确认婉拒")
			: Tr.Get("date.proposal.confirmAcceptBtn", "确认结婚");
		string cancelText = Tr.Get("date.proposal.confirmReconsiderBtn", "再想想 / 修改回答");

		bool acceptHover = _confirmAcceptBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdConfirmAccept;
		bool cancelHover = _confirmCancelBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdConfirmCancel;

		Hearth.PressPlate(b, _confirmAcceptBtn, confirmText, primary: _pendingIntent != ProposalIntent.Decline, hover: acceptHover, scale: 0.8f);
		Hearth.PressPlate(b, _confirmCancelBtn, cancelText, primary: false, hover: cancelHover, scale: 0.8f);
	}

	private string BuildModalBodyText()
	{
		string body = _pendingIntent == ProposalIntent.Decline
			? Tr.Get("date.proposal.confirmDeclineBody", "你的回答偏向婉拒，确认礼貌谢绝这次求婚吗？")
			: Tr.Get("date.proposal.confirmBody", "系统发现你的回答略含糊，确认直接进入 3 天婚礼倒计时吗？");
		string pending = _service.PendingConfirmPlayerText;
		if (string.IsNullOrWhiteSpace(pending))
		{
			return body;
		}
		string quote = Tr.Get("date.proposal.confirmQuote", "你的回答：「{{reply}}」", ("reply", pending));
		return quote + "\n" + body;
	}

	private (string Text, Color Fill, Color Border, Color Ink) ResolveActBadge()
	{
		if (_isProposalMode)
		{
			return _branch switch
			{
				ProposalBranch.JealousUltimatum => (Tr.Get("date.ui.shurabaUltimatum", "修罗场质询"), Hearth.RosePale, Hearth.Berry, Hearth.Berry),
				ProposalBranch.DesperatePlea => (Tr.Get("date.ui.shurabaPlea", "修罗场挽留"), Hearth.AmberPale, Hearth.Rust, Hearth.Quill),
				_ => (Tr.Get("date.ui.proposalSweet", "反向求婚"), Hearth.RosePale, Hearth.Rose, Hearth.Quill)
			};
		}

		return _act switch
		{
			DateAct.Icebreaker => (Tr.Get("date.ui.act1", "第一幕：破冰"), Hearth.AmberPale, Hearth.Amber, Hearth.Quill),
			DateAct.PropInteraction => (Tr.Get("date.ui.act2", "第二幕：景物互动"), Hearth.LeafPale, Hearth.Leaf, Hearth.LeafDeep),
			DateAct.Monologue => (Tr.Get("date.ui.act3", "第三幕：心动独白"), Hearth.RosePale, Hearth.Rose, Hearth.Quill),
			_ => (Tr.Get("date.ui.actDone", "约会圆满结束"), Hearth.Honey, Hearth.Amber, Hearth.Quill)
		};
	}

	private (string Text, Color Fill, Color Border, Color Ink) ResolveSecondaryBadge()
	{
		if (_isProposalMode)
		{
			return _branch switch
			{
				ProposalBranch.JealousUltimatum => (Tr.Get("date.ui.branchUltimatum", "修罗场对峙"), Hearth.RosePale, Hearth.Berry, Hearth.Berry),
				ProposalBranch.DesperatePlea => (Tr.Get("date.ui.branchPlea", "深情挽留"), Hearth.AmberPale, Hearth.Rust, Hearth.Quill),
				_ => (Tr.Get("date.ui.branchSweet", "心动告白"), Hearth.Honey, Hearth.Amber, Hearth.Quill)
			};
		}

		string scoreText = Tr.Get("date.ui.scoreGrade", "{{score}}分 · {{grade}}级", ("score", _score), ("grade", _grade.ToString()));
		return _grade switch
		{
			DateGrade.S => (scoreText, Hearth.AmberPale, Hearth.Amber, Hearth.Quill),
			DateGrade.A => (scoreText, Hearth.LeafPale, Hearth.Leaf, Hearth.LeafDeep),
			_ => (scoreText, Hearth.ParchmentDeep, Hearth.Seam, Hearth.QuillSoft)
		};
	}

	private string BranchSubtitle()
	{
		string venue = FormalDateRules.VenueTitle(_venue);
		return _branch == ProposalBranch.Sweet
			? venue
			: venue + " · " + (_branch == ProposalBranch.JealousUltimatum
				? Tr.Get("date.ui.shurabaUltimatum", "修罗场质询")
				: Tr.Get("date.ui.shurabaPlea", "修罗场挽留"));
	}

	private static string ResolveNpcDisplay(NPC? npc, string? preferred)
	{
		if (!string.IsNullOrWhiteSpace(preferred))
		{
			return preferred.Trim();
		}
		if (npc != null)
		{
			return !string.IsNullOrWhiteSpace(npc.displayName) ? npc.displayName : npc.Name;
		}
		return "";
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
