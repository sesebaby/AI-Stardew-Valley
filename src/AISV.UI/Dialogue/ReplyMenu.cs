using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Outings;
using AISV.Game.Outings;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Dialogue;

/// <summary>
/// 回复框：上面是村民刚说的话（带表情立绘），下面写你的回应，可以附一个"想一起做的事"，可以勾"保密"（不进八卦）。
/// 发出去以后显示"在想……"，可以取消；失败时可以改一改或重发。
/// </summary>
public sealed partial class ReplyMenu : IClickableMenu
{
	private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(600);

	private const int MaxReplyChars = 300, MaxActionChars = 200;

	private const int IdLetThem = 100, IdNextToggle = 101, IdQuickBase = 200, IdErrand = 300, IdLoan = 301,
		IdReply = 400, IdAction = 401, IdSecret = 500, IdProposal = 501, IdInviteOut = 502, IdDate = 503,
		IdClose = 600, IdSkip = 601, IdSend = 602;

	private readonly NPC _npc;

	private readonly string _displayName;

	private readonly bool _multiTurn;

	private readonly int _hearts;

	private readonly TextArea _reply = new TextArea(MaxReplyChars) { Placeholder = Tr.Get("reply.placeholder", "想说什么？Ctrl+回车发送") };

	private readonly TextArea _action = new TextArea(MaxActionChars) { Placeholder = Tr.Get("reply.actionPlaceholder", "比如：一起去海边走走（可以不填）") };

	private readonly Stopwatch _processingClock = new Stopwatch();

	private TextArea _active;

	private bool _backspaceHeld;

	private double _backspaceTimer;

	private int _lineScroll;

	private bool _keepSecret;

	private readonly bool _showAction;

	private readonly string? _inviteLabel;

	private readonly string? _inviteTip;

	private bool _inviting;

	private Rectangle _inviteToggle;

	private readonly ProposalKind? _proposalKind;

	private bool _proposing;

	private Rectangle _proposalToggle;

	private Rectangle _proposalHit;

	private readonly OutingOptions _outings;

	private OutingKind? _outing;

	private Rectangle _inviteOutToggle;

	private Rectangle _inviteOutHit;

	private readonly bool _errands;

	private Rectangle _errandHit;

	private readonly bool _loans;

	private Rectangle _loanHit;

	private bool _pillsAbove;

	private Rectangle _dateToggle;

	private Rectangle _dateHit;

	private bool _processing;

	private bool _cancelled;

	private string _shownLine;

	// 玩家先开口：台词卡空着，可以点"让 TA 先说"；玩家说过第一句后按钮就收起来。
	private readonly bool _playerFirst;

	private bool _opening;

	private bool _spoke;

	private Rectangle _letThemButton;

	// "下次我先开口"开关：null 表示不显示（节日、孩子）。
	private bool? _nextIStart;

	private Rectangle _nextToggle;

	private Rectangle _nextHit;

	// 孩子：没有保密、也没有"想一起做点什么"。
	private readonly bool _kid;

	private string? _failure;

	private string? _failureTitle;

	private Rectangle _panel;

	private Rectangle _lineCard;

	private Rectangle _secretToggle;

	private Rectangle _secretHit;

	private Rectangle _sendButton;

	private Rectangle _skipButton;

	private Rectangle _closeButton;

	private int _portraitSize = 132;

	private int _labelHeight = 34;

	private int _speakerLeft;

	private int _nextLabelMaxW = 200;

	/// <summary>快捷回复：模型附带的“你可以这样接”，点了直接发，右键（手柄 Y）填进输入框改一改。</summary>
	private IReadOnlyList<QuickReply> _quick = Array.Empty<QuickReply>();

	private readonly List<Rectangle> _quickRects = new List<Rectangle>();

	private readonly List<List<string>> _quickLines = new List<List<string>>();

	private int _quickHintReserve;

	/// <summary>手柄选中的那条快捷回复（-1 = 没选）。</summary>
	private int _quickFocus = -1;

	/// <summary>手柄/Steam Deck 软键盘的临时文本框和回写目标。</summary>
	private TextBox? _padTextBox;

	private TextArea? _padTextTarget;

	/// <summary>表情变了从头算：立绘的小动作只在刚换表情时明显一点，之后隔一会儿再来一下。</summary>
	private readonly Stopwatch _faceClock = Stopwatch.StartNew();

	/// <summary>立绘跟着表情轻轻动（设置里能关）。</summary>
	public bool PortraitMotion { get; set; } = true;

	/// <param name="festival">节日上没有"想一起做的事"，只有内容包提供的邀请开关（<paramref name="inviteLabel"/>，可以没有）。</param>
	/// <param name="proposals">这一轮能不能表白或求婚（同一时间最多只有一种）。</param>
	/// <param name="outings">这一轮能不能约出去、约会。</param>
	/// <param name="errands">能不能从这里托他办事。</param>
	/// <param name="loans">能不能从这里向他借钱（或还钱）。</param>
	/// <param name="nextIStart">显示"下次我先开口"开关和它现在的值；null 不显示。</param>
	/// <param name="kid">和孩子说话：不显示保密和"想一起做点什么"。</param>
	public ReplyMenu(NPC npc, string displayName, string line, string? emotion, bool multiTurn, int hearts, bool festival = false, string? inviteLabel = null, string? inviteTip = null, ProposalOptions? proposals = null, OutingOptions? outings = null, bool errands = false, bool loans = false, bool? nextIStart = null, bool kid = false)
	{
		_kid = kid;
		_playerFirst = string.IsNullOrWhiteSpace(line) && !festival;
		_nextIStart = festival || kid ? null : nextIStart;
		_errands = errands && !festival;
		_loans = loans && !festival;
		_showAction = !festival && !kid;
		_proposalKind = festival || proposals == null ? null : proposals.Marriage ? ProposalKind.Marriage : proposals.Dating ? ProposalKind.Dating : null;
		_outings = festival || outings == null ? OutingOptions.None : outings;
		_inviteLabel = inviteLabel;
		_inviteTip = inviteTip;
		_npc = npc;
		_displayName = displayName;
		_multiTurn = multiTurn;
		_hearts = hearts;
		DisplayedLine = line;
		// 卡片不经过游戏的对话解析，模型写的翻页和表情指令画之前整理掉；DisplayedLine 留原文（要写进记录）。
		_shownLine = GameDialogueText.ForDisplay(line, Game1.player?.Name ?? "").Replace("#$b#", " ");
		DisplayedEmotion = emotion;
		_active = _reply;
		Layout();
		_reply.Focus();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	/// <summary>回复框上面显示的那句（多轮时是上一句反应；玩家先开口时是空的）。</summary>
	public string DisplayedLine { get; private set; }

	public string? DisplayedEmotion { get; private set; }

	/// <summary>台词卡空着：等玩家先开口。</summary>
	public bool AwaitingPlayer => _playerFirst && string.IsNullOrWhiteSpace(DisplayedLine);

	/// <summary>点了"让 TA 先说"。</summary>
	public event Action? OpenerRequested;

	/// <summary>"下次我先开口"开关变了。</summary>
	public event Action<bool>? NextIStartChanged;

	/// <summary>"让 TA 先说"生成好了（或失败了，传 null）：填进台词卡。</summary>
	public void ShowOpener(string? line, string? emotion = null)
	{
		_opening = false;
		if (string.IsNullOrWhiteSpace(line))
		{
			Game1.playSound("cancel");
			return;
		}
		DisplayedLine = line;
		DisplayedEmotion = emotion;
		_faceClock.Restart();
		_shownLine = GameDialogueText.ForDisplay(line, Game1.player?.Name ?? "").Replace("#$b#", " ");
		_lineScroll = 0;
		RebuildFocusChain();
		Game1.playSound("smallSelect");
	}

	private bool CanAskOpener => AwaitingPlayer && !_spoke && !_opening && !Locked;

	/// <summary>玩家打开了节日邀请开关。</summary>
	/// <summary>放上快捷回复（最多三条）。放不下时少放几条，一条都放不下就不放。</summary>
	public void SetQuickReplies(IReadOnlyList<QuickReply> quick)
	{
		_quick = quick.Take(QuickReplies.Max).ToList();
		_quickFocus = -1;
		Layout();
	}

	private bool QuickUsable => _quickRects.Count > 0 && !Locked && !AwaitingPlayer;

	public bool Inviting => _inviting;

	/// <summary>玩家打开了表白/求婚开关：这句话就是表白或求婚。</summary>
	public ProposalKind? Proposal => _proposing ? _proposalKind : null;

	private string ProposalLabel => _proposalKind == ProposalKind.Marriage ? Tr.Get("reply.proposeMarriage", "求婚") : Tr.Get("reply.proposeDating", "表白");

	/// <summary>玩家打开了约出去 / 约会开关：这句话就是邀约。</summary>
	public OutingKind? Outing => _outing;

	private static string InviteOutLabel => Tr.Get("reply.inviteOut", "约出去");

	private static string DateLabel => Tr.Get("reply.spouseDate", "约会");

	/// <summary>发出回应：文字、想一起做的事（没有为 null）、保密。</summary>
	public event Action<string, string?, bool>? Submitted;

	/// <summary>关掉回复框（配偶对话会留着下次接着聊）。</summary>
	public event Action? Cancelled;

	/// <summary>不回了：这场对话结束，照样加一点好感。</summary>
	public event Action? Skipped;

	/// <summary>不等这次的回应了。</summary>
	public event Action? ProcessingCancelled;

	/// <summary>点了"托办件事"。</summary>
	public event Action? ErrandRequested;

	/// <summary>点了"借钱"。</summary>
	public event Action? LoanRequested;

	private static string LoanLabel => Tr.Get("reply.loan", "借钱");

	private static string ErrandLabel => Tr.Get("reply.errand", "托办件事");

	private bool Locked => _processing || _failure != null;

	/// <summary>挪到回复框右上角的按钮会和告白/邀约提示撞上，这时先藏起来。</summary>
	private bool PillsHidden => _pillsAbove && (_proposing || _outing != null);

	private void Layout()
	{
		int width = Math.Max(480, Math.Min(980, Game1.uiViewport.Width - 64));
		// 有快捷回复时窗口高一点，把它们放在台词下面，不挤输入框。
		int height = Math.Max(420, Math.Min(_quick.Count > 0 ? 740 : 620, Game1.uiViewport.Height - 64));
		xPositionOnScreen = (Game1.uiViewport.Width - width) / 2;
		yPositionOnScreen = (Game1.uiViewport.Height - height) / 2;
		this.width = width;
		this.height = height;
		_panel = new Rectangle(xPositionOnScreen, yPositionOnScreen, width, height);
		// 界面放大或窗口很矮时（比如 125%-150% 缩放、720p/800p）换紧凑排法，不让按钮压住输入框。
		bool compact = height < (_quick.Count > 0 ? 700 : 560);
		bool tight = height < 520;
		int pad = compact ? 16 : (_quick.Count > 0 ? 22 : 28);
		int left = _panel.X + pad;
		int inner = width - pad * 2;
		int buttonHeight = compact ? 44 : (_quick.Count > 0 ? 50 : 56);
		int btnGap = compact ? 10 : 16;
		_portraitSize = tight ? 80 : compact ? 96 : 132;
		_labelHeight = compact ? 26 : (_quick.Count > 0 ? 30 : 34);
		// 爱心排宽 126：这一列至少要放得下它，立绘比它窄时居中。
		int column = Math.Max(_portraitSize, 128) + 18;
		_speakerLeft = left;
		// 有快捷回复时台词卡矮一点（三行字放得下，再长用滚轮看），把地方让给快捷回复。
		int lineHeight = _quick.Count > 0 ? (tight ? 84 : compact ? 96 : 118) : (tight ? 100 : compact ? 126 : 168);
		_lineCard = new Rectangle(left + column, _panel.Y + pad + (compact ? 0 : 4), Math.Max(180, inner - column), lineHeight);

		// 右下操作按钮按实测宽度排版（德/俄语长词不截断、不撞开关）。
		int buttonsTop = _panel.Bottom - pad - buttonHeight;
		string skipText = _multiTurn ? Tr.Get("reply.finish", "聊到这") : Tr.Get("reply.skip", "不回了");
		int sendW = Math.Max(130, (int)Math.Max(Hearth.Width(Tr.Get("reply.send", "发送")), Hearth.Width(Tr.Get("reply.retry", "重发"))) + 28);
		int skipW = Math.Max(118, (int)Math.Max(Hearth.Width(skipText), Hearth.Width(Tr.Get("reply.edit", "改一改"))) + 28);
		int closeW = Math.Max(118, (int)Math.Max(Hearth.Width(Tr.Get("reply.close", "先不说了")), Math.Max(Hearth.Width(Tr.Get("reply.stopWaiting", "不等了")), Hearth.Width(Tr.Get("reply.end", "结束")))) + 28);
		int totalBtns = sendW + skipW + closeW + btnGap * 2;
		if (totalBtns > inner)
		{
			float shrink = Math.Max(0.4f, (inner - btnGap * 2) / (float)(sendW + skipW + closeW));
			sendW = Math.Max(80, (int)(sendW * shrink));
			skipW = Math.Max(80, (int)(skipW * shrink));
			closeW = Math.Max(80, (int)(closeW * shrink));
		}
		_sendButton = new Rectangle(_panel.Right - pad - sendW, buttonsTop, sendW, buttonHeight);
		_skipButton = new Rectangle(_sendButton.X - btnGap - skipW, buttonsTop, skipW, buttonHeight);
		_closeButton = new Rectangle(_skipButton.X - btnGap - closeW, buttonsTop, closeW, buttonHeight);

		// 左下开关列：底排空间不够（窄屏/德俄语）时自动折到按钮上方第二排，绝不撞上关闭按钮。
		int bottomToggleLimit = _closeButton.X - 16;
		int baseToggleY = buttonsTop + (buttonHeight - 28) / 2;
		int upperToggleY = buttonsTop - 38;
		bool usedUpperRow = false;
		int row1X = left;
		int row2X = left;
		(Rectangle Toggle, Rectangle Hit) PlaceToggle(bool active, string label)
		{
			if (!active)
			{
				return (Rectangle.Empty, Rectangle.Empty);
			}
			int hitW = 56 + 12 + (int)Hearth.Width(label) + 8;
			if (!usedUpperRow && row1X + hitW <= bottomToggleLimit)
			{
				Rectangle t = new Rectangle(row1X, baseToggleY, 56, 28);
				Rectangle h = new Rectangle(t.X - 4, t.Y - 8, hitW, 44);
				row1X = h.Right + 20;
				return (t, h);
			}
			usedUpperRow = true;
			int clampedW = Math.Min(hitW, Math.Max(80, _panel.Right - pad - row2X));
			Rectangle ut = new Rectangle(row2X, upperToggleY, 56, 28);
			Rectangle uh = new Rectangle(ut.X - 4, ut.Y - 6, clampedW, 40);
			row2X = uh.Right + 20;
			return (ut, uh);
		}
		(_secretToggle, _secretHit) = PlaceToggle(!_kid, Tr.Get("reply.keepSecret", "保密"));
		(_proposalToggle, _proposalHit) = PlaceToggle(_proposalKind != null, ProposalLabel);
		(_inviteOutToggle, _inviteOutHit) = PlaceToggle(_outings.Invite, InviteOutLabel);
		(_dateToggle, _dateHit) = PlaceToggle(_outings.Date, DateLabel);

		int errandW = _errands ? (int)Hearth.Width(ErrandLabel, 0.8f) + 32 : 0;
		int loanW = _loans ? (int)Hearth.Width(LoanLabel, 0.8f) + 32 : 0;
		int pillsW = errandW + loanW + (_errands && _loans ? 10 : 0);
		bool pillsBelow = pillsW > 0 && !usedUpperRow && row1X + pillsW <= _closeButton.X - 12;
		_pillsAbove = pillsW > 0 && !pillsBelow;

		int controlsTop = usedUpperRow ? upperToggleY - 8 : buttonsTop;
		int actionHeight = _showAction ? (tight ? 38 : compact ? 40 : (_quick.Count > 0 ? 52 : 64)) : (_inviteLabel != null ? 44 : 0);
		int actionGap = compact ? 6 : 10;
		int actionBlock = _showAction ? (_labelHeight + actionHeight + actionGap) : (_inviteLabel != null ? (actionHeight + 8) : 0);
		int Room(int top) => controlsTop - (compact ? 8 : 12) - actionBlock - top;

		// 保证回复框和标签绝不压住左侧立绘/名字/爱心区。
		int speakerBottom = _lineCard.Y + _portraitSize + (_hearts > 7 ? 62 : 48);
		int minReplyTop = speakerBottom + _labelHeight + 4;
		int nextRowBottom = _nextIStart != null ? _lineCard.Bottom + 36 : _lineCard.Bottom + 8;
		int y = Math.Max(minReplyTop, nextRowBottom + _labelHeight + (_pillsAbove ? 8 : 4));

		// 快捷回复：允许 1~2 行折行，按实际行数动态算卡片高度，放不下时少放几条。
		_quickRects.Clear();
		_quickLines.Clear();
		int quickGap = compact ? 5 : 6;
		int quickTop = _lineCard.Bottom + (_nextIStart != null ? 38 : 10);
		int pillsRoom = _pillsAbove ? 8 : 0;
		int lineH = Math.Max(24, Hearth.LineHeight(1f));
		int oneLineCardH = Math.Max(compact ? 36 : 38, lineH + 10);
		int twoLineCardH = lineH * 2 + 8;
		string sampleHint = QuickHintText();
		int rawHintW = Game1.options.gamepadControls ? MeasurePadHintWidth(sampleHint) : (int)Hearth.Width(sampleHint) + 16;
		_quickHintReserve = Math.Min(rawHintW, Math.Max(88, _lineCard.Width / 3));

		List<(List<string> Lines, int Height)> measuredQuick = new List<(List<string>, int)>(_quick.Count);
		for (int i = 0; i < _quick.Count; i++)
		{
			(string tag, _) = QuickTone(_quick[i].Tone);
			int tagW = (int)Hearth.Width(tag) + 18;
			int textRoom = Math.Max(100, _lineCard.Width - 10 - tagW - 10 - 12 - _quickHintReserve);
			List<string> lines = WrapQuick(_quick[i].Text, textRoom);
			int cardH = lines.Count > 1 ? twoLineCardH : oneLineCardH;
			measuredQuick.Add((lines, cardH));
		}
		for (int n = _quick.Count; n > 0; n--)
		{
			int totalH = (n - 1) * quickGap;
			for (int i = 0; i < n; i++)
			{
				totalH += measuredQuick[i].Height;
			}
			int top = Math.Max(minReplyTop, quickTop + totalH + (compact ? 8 : 10) + _labelHeight + pillsRoom);
			if (Room(top) >= (compact ? 42 : 56))
			{
				int qy = quickTop;
				for (int i = 0; i < n; i++)
				{
					int ch = measuredQuick[i].Height;
					_quickRects.Add(new Rectangle(_lineCard.X, qy, _lineCard.Width, ch));
					_quickLines.Add(measuredQuick[i].Lines);
					qy += ch + quickGap;
				}
				y = Math.Max(y, top);
				break;
			}
		}
		_quickFocus = Math.Min(_quickFocus, _quickRects.Count - 1);
		int replyHeight = Math.Max(compact ? 42 : 56, Room(y));
		_reply.Bounds = new Rectangle(left, y, inner, replyHeight);
		_action.Bounds = _showAction
			? new Rectangle(left, _reply.Bounds.Bottom + _labelHeight + actionGap, inner, actionHeight)
			: new Rectangle(left, _reply.Bounds.Bottom + 8, inner, actionHeight);
		_inviteToggle = new Rectangle(left, _action.Bounds.Y + Math.Max(0, (_action.Bounds.Height - 28) / 2), 56, 28);

		int px = pillsBelow ? row1X : _panel.Right - pad - pillsW;
		int py = pillsBelow ? baseToggleY - 6 : _reply.Bounds.Y - 38;
		int pillH = pillsBelow ? 40 : 34;
		_errandHit = _errands ? new Rectangle(px, py, errandW, pillH) : Rectangle.Empty;
		px = _errands ? _errandHit.Right + 10 : px;
		_loanHit = _loans ? new Rectangle(px, py, loanW, pillH) : Rectangle.Empty;

		int letW = Math.Min(_lineCard.Width - 24, (int)Hearth.Width(LetThemLabel) + 48);
		_letThemButton = new Rectangle(_lineCard.Center.X - letW / 2, _lineCard.Bottom - 58, letW, 46);

		// “下次我先开口”限制在台词卡左沿以内，超宽截断，绝不左撞立绘列。
		int nextY = _lineCard.Bottom + 6;
		bool dodgePills = _pillsAbove && pillsW > 0 && Math.Abs(nextY - py) < 38;
		int nextRight = dodgePills ? (_errands ? _errandHit.X : _loanHit.X) - 16 : _lineCard.Right;
		int fullNextW = 56 + 10 + (int)Hearth.Width(NextIStartLabel, 0.8f) + 8;
		int nextX = Math.Max(_lineCard.X, nextRight - fullNextW);
		_nextLabelMaxW = Math.Max(40, nextRight - (nextX + 56 + 10));
		int actualNextW = Math.Max(64, nextRight - nextX);
		_nextToggle = _nextIStart == null ? Rectangle.Empty : new Rectangle(nextX, nextY, 56, 28);
		_nextHit = _nextIStart == null ? Rectangle.Empty : new Rectangle(nextX - 4, nextY - 6, actualNextW + 8, 40);

		RebuildFocusChain();
	}

	private static string LetThemLabel => Tr.Get("reply.letThemStart", "让 TA 先说");

	private static string NextIStartLabel => Tr.Get("reply.nextIStart", "下次我先开口");

	private static string QuickHintText() => Game1.options.gamepadControls
		? Tr.Get("reply.quickHintPad", "Y 改一改")
		: Tr.Get("reply.quickHint", "右键改一改");

	private static List<string> WrapQuick(string text, int room)
	{
		int w = Math.Max(80, room);
		List<string> lines = Hearth.WrapLines(text, w);
		if (lines.Count == 0)
		{
			return new List<string> { "" };
		}
		if (lines.Count <= 2)
		{
			return lines;
		}
		string tail = lines[1];
		for (int i = 2; i < lines.Count; i++)
		{
			if (tail.Length > 0 && lines[i].Length > 0 && tail[^1] < 128 && lines[i][0] < 128)
			{
				tail += " ";
			}
			tail += lines[i];
		}
		return new List<string> { lines[0], Hearth.Truncate(tail, w) };
	}

	private static (string Key, string Label) SplitPadHint(string hint)
	{
		string trimmed = (hint ?? "").Trim();
		if (trimmed.Length >= 2 && (trimmed[0] == 'Y' || trimmed[0] == 'y') && trimmed[1] == ' ')
		{
			return ("Y", trimmed.Substring(2).TrimStart());
		}
		return ("Y", trimmed);
	}

	private static int MeasurePadHintWidth(string hint)
	{
		(string key, string rest) = SplitPadHint(hint);
		int capW = Math.Max(26, (int)Hearth.Width(key) + 12);
		int restW = rest.Length > 0 ? (int)Hearth.Width(rest) + 8 : 0;
		return capW + restW + 14;
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	/// <summary>回应失败：保留写好的话，给出原因，可以重发、改一改或结束。</summary>
	public void ShowFailure(string reason, string? title = null)
	{
		_processing = false;
		_failure = reason ?? "";
		_failureTitle = title;
		_processingClock.Restart();
		_reply.Locked = true;
		_action.Locked = true;
		RebuildFocusChain();
		Game1.playSound("cancel");
	}

	public void CloseMenu() => exitThisMenu(playSound: false);

	/// <summary>游戏对话框顶掉回复框时（显示反应），把键盘还回去。</summary>
	public void ReleaseKeyboard()
	{
		ClosePadTextEntry();
		_reply.Blur();
		_action.Blur();
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (_failure != null)
		{
			if (_sendButton.Contains(x, y))
			{
				_failure = null;
				Submit();
			}
			else if (_skipButton.Contains(x, y))
			{
				_failure = null;
				Unlock();
				Game1.playSound("smallSelect");
			}
			else if (_closeButton.Contains(x, y))
			{
				Cancel(force: true);
			}
			return;
		}
		if (_processing)
		{
			if (_closeButton.Contains(x, y))
			{
				CancelProcessing();
			}
			return;
		}
		if (CanAskOpener && _letThemButton.Contains(x, y))
		{
			_opening = true;
			RebuildFocusChain();
			Game1.playSound("bigSelect");
			OpenerRequested?.Invoke();
			return;
		}
		if (QuickUsable && QuickAt(x, y) is int picked)
		{
			// 开着表白、求婚或邀约开关时，这句话会当成表白或邀约发出去：只填进输入框，让玩家自己按发送。
			if (_proposing || _outing != null)
			{
				FillQuick(picked);
			}
			else
			{
				SubmitNow(_quick[picked].Text);
			}
			return;
		}
		if (_nextIStart != null && _nextHit.Contains(x, y))
		{
			_nextIStart = !_nextIStart.Value;
			Game1.playSound("drumkit6");
			NextIStartChanged?.Invoke(_nextIStart.Value);
			return;
		}
		if (_reply.Bounds.Contains(x, y))
		{
			Activate(_reply);
			if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse)
			{
				OpenTextEntry(_reply);
			}
		}
		else if (_showAction && _outing == null && _action.Bounds.Contains(x, y))
		{
			Activate(_action);
			if (Game1.options.gamepadControls && !Game1.lastCursorMotionWasMouse)
			{
				OpenTextEntry(_action);
			}
		}
		else if (_inviteLabel != null && !_showAction && _action.Bounds.Contains(x, y))
		{
			_inviting = !_inviting;
			Game1.playSound("drumkit6");
		}
		else if (!_kid && (_secretHit.Contains(x, y) || _secretToggle.Contains(x, y)))
		{
			_keepSecret = !_keepSecret;
			Game1.playSound("drumkit6");
		}
		else if (_proposalKind != null && _proposalHit.Contains(x, y))
		{
			_proposing = !_proposing;
			if (_proposing)
			{
				_outing = null;
				_action.Locked = false;
			}
			RebuildFocusChain();
			Game1.playSound(_proposing ? "give_gift" : "drumkit6");
		}
		else if (_outings.Invite && _inviteOutHit.Contains(x, y))
		{
			ToggleOuting(OutingKind.Invite);
		}
		else if (_outings.Date && _dateHit.Contains(x, y))
		{
			ToggleOuting(OutingKind.SpouseDate);
		}
		else if (_errandHit.Contains(x, y) && !Locked && !PillsHidden)
		{
			Game1.playSound("bigSelect");
			ErrandRequested?.Invoke();
		}
		else if (_loanHit.Contains(x, y) && !Locked && !PillsHidden)
		{
			Game1.playSound("bigSelect");
			LoanRequested?.Invoke();
		}
		else if (_sendButton.Contains(x, y))
		{
			Submit();
		}
		else if (_skipButton.Contains(x, y) && !AwaitingPlayer)
		{
			Skip();
		}
		else if (_closeButton.Contains(x, y))
		{
			Cancel();
		}
	}

	/// <summary>右键快捷回复：填进输入框，改一改再发。</summary>
	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (QuickUsable && QuickAt(x, y) is int picked)
		{
			FillQuick(picked);
		}
	}

	private int? QuickAt(int x, int y)
	{
		for (int i = 0; i < _quickRects.Count; i++)
		{
			if (_quickRects[i].Contains(x, y))
			{
				return i;
			}
		}
		return null;
	}

	private void FillQuick(int index)
	{
		_reply.Text = _quick[index].Text;
		Activate(_reply);
		Game1.playSound("smallSelect");
	}

	/// <summary>邀约开关和表白开关同时只开一个；邀约时“想一起做点什么”不用填。</summary>
	private void ToggleOuting(OutingKind kind)
	{
		_outing = _outing == kind ? null : kind;
		_action.Locked = _outing != null;
		if (_outing != null)
		{
			_proposing = false;
			_action.Blur();
			if (_active == _action)
			{
				Activate(_reply);
			}
		}
		RebuildFocusChain();
		Game1.playSound(_outing != null ? "give_gift" : "drumkit6");
	}

	private void DrawOutingToggle(SpriteBatch b, bool shown, Rectangle toggle, OutingKind kind, string label, int labelY, int tipLeftLimit)
	{
		if (!shown)
		{
			return;
		}
		bool on = _outing == kind;
		Hearth.Latch(b, toggle, on);
		Hearth.Ink(b, label, new Vector2(toggle.Right + 12, toggle.Y), on ? Hearth.Leaf : Hearth.QuillSoft);
		if (on)
		{
			string tip = kind == OutingKind.SpouseDate ? Tr.Get("reply.spouseDateTip", "这句话会当作约会邀请，去不去由对方决定") : Tr.Get("reply.inviteOutTip", "这句话会当作邀约，去不去、去哪由对方决定");
			DrawRightHeaderTip(b, tip, labelY + 4, tipLeftLimit);
		}
	}

	private void DrawRightHeaderTip(SpriteBatch b, string tip, int y, int leftLimit)
	{
		int avail = _reply.Bounds.Right - 4 - leftLimit;
		if (avail < 60)
		{
			return;
		}
		string shown = Hearth.Truncate(tip, avail, 0.8f);
		Vector2 size = Hearth.Measure(shown, 0.8f);
		Hearth.Ink(b, shown, new Vector2(_reply.Bounds.Right - size.X - 4, y), Hearth.Leaf, 0.8f);
	}

	public override void receiveKeyPress(Keys key)
	{
		// 输入框接管键盘时，别让 E 之类的游戏快捷键关掉菜单。
		if (key == Keys.Enter && !_processing)
		{
			KeyboardState keys = Keyboard.GetState();
			if (_failure != null || keys.IsKeyDown(Keys.LeftControl) || keys.IsKeyDown(Keys.RightControl))
			{
				_failure = null;
				Submit();
			}
			else
			{
				_active.NewLine();
			}
			return;
		}
		if (key == Keys.Back && !Locked)
		{
			_active.DeleteChar();
			_backspaceHeld = true;
			_backspaceTimer = 0;
			return;
		}
		if (key == Keys.Tab && !Locked && _showAction && _outing == null)
		{
			Activate(_active == _reply ? _action : _reply);
			Game1.playSound("smallSelect");
			return;
		}
		if (key == Keys.Escape)
		{
			if (_processing)
			{
				CancelProcessing();
			}
			else
			{
				Cancel(force: _failure != null);
			}
		}
	}

	public override void receiveScrollWheelAction(int direction)
	{
		_lineScroll = Math.Max(0, _lineScroll + (direction < 0 ? 1 : -1));
	}

	public override void update(GameTime time)
	{
		base.update(time);
		if (_padTextBox != null && _padTextTarget != null)
		{
			_padTextTarget.Text = _padTextBox.Text ?? "";
			if (Game1.textEntry == null)
			{
				ClosePadTextEntry();
			}
		}
		else if (!Locked && Game1.textEntry == null && Game1.keyboardDispatcher.Subscriber == null)
		{
			_active.Focus();
		}
		// 长按退格：停 400 毫秒后连删。
		if (_backspaceHeld && Keyboard.GetState().IsKeyDown(Keys.Back) && !Locked)
		{
			_backspaceTimer += time.ElapsedGameTime.TotalMilliseconds;
			if (_backspaceTimer >= 400)
			{
				_backspaceTimer -= 50;
				_active.DeleteChar();
			}
		}
		else
		{
			_backspaceHeld = false;
		}
	}

	private void Activate(TextArea area)
	{
		(area == _reply ? _action : _reply).Blur();
		_active = area;
		area.Focus();
	}

	/// <summary>替玩家把这句话填进回复框并发出去（聊天框里说的话被这位村民听见时）。</summary>
	public void SubmitNow(string text)
	{
		_reply.Text = text;
		Submit();
	}

	private void Submit()
	{
		if (_processing)
		{
			return;
		}
		string text = _reply.Text.Trim();
		if (text.Length == 0)
		{
			return;
		}
		Game1.playSound("coin");
		ClosePadTextEntry();
		_failure = null;
		_processing = true;
		_processingClock.Restart();
		_reply.Locked = true;
		_action.Locked = true;
		string? action = !_showAction || _outing != null || string.IsNullOrWhiteSpace(_action.Text) ? null : _action.Text.Trim();
		_spoke = true;
		RebuildFocusChain();
		Submitted?.Invoke(text, action, _keepSecret);
	}

	private void Unlock()
	{
		_reply.Locked = false;
		_action.Locked = _outing != null;
		RebuildFocusChain();
		_active.Focus();
	}

	private void CancelProcessing()
	{
		if (_processing && _processingClock.Elapsed >= CancelGrace)
		{
			ProcessingCancelled?.Invoke();
			ShowFailure(Tr.Get("reply.cancelled", "不等这次的回应了。"), Tr.Get("reply.cancelledTitle", "已取消"));
		}
	}

	private void Cancel(bool force = false)
	{
		if ((_processing && !force) || _cancelled)
		{
			return;
		}
		// 同一次按键可能先后走手柄和键盘两条路：刚显示"已取消"就别接着把菜单关了。
		if (force && _processingClock.IsRunning && _processingClock.Elapsed < TimeSpan.FromMilliseconds(200))
		{
			return;
		}
		_cancelled = true;
		Game1.playSound("bigDeSelect");
		Cancelled?.Invoke();
		exitThisMenu();
	}

	private void Skip()
	{
		if (_processing)
		{
			return;
		}
		Game1.playSound("coin");
		Skipped?.Invoke();
		exitThisMenu();
	}

	protected override void cleanupBeforeExit()
	{
		if (_padTextBox != null)
		{
			_padTextBox.Selected = false;
			_padTextBox = null;
			_padTextTarget = null;
		}
		if (Game1.textEntry != null)
		{
			Game1.closeTextEntry();
		}
		_reply.Blur();
		_action.Blur();
		base.cleanupBeforeExit();
	}

	public override void draw(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.45f);
		Hearth.WoodFrame(b, _panel);
		FrameDecor.DrawSmall(b, _panel);
		DrawSpeaker(b);
		DrawLine(b);
		DrawQuick(b);
		int labelY = _reply.Bounds.Y - _labelHeight;
		string replyLabel = Tr.Get("reply.label", "你的回应");
		Hearth.Ink(b, replyLabel, new Vector2(_reply.Bounds.X + 4, labelY), Hearth.QuillSoft);
		int tipLeftLimit = _reply.Bounds.X + 4 + (int)Hearth.Width(replyLabel) + 16;
		_reply.Draw(b);
		DrawCounter(b, _reply, MaxReplyChars);
		if (_showAction)
		{
			string actionLabel = _outing != null ? Tr.Get("reply.actionDuringOuting", "约出去的时候这一栏不用填") : Tr.Get("reply.actionLabel", "想一起做点什么（可选）");
			Hearth.Ink(b, Hearth.Truncate(actionLabel, _action.Bounds.Width - 8), new Vector2(_action.Bounds.X + 4, _action.Bounds.Y - _labelHeight), _outing != null ? Hearth.QuillPale : Hearth.QuillSoft);
			_action.Draw(b);
			DrawCounter(b, _action, MaxActionChars);
		}
		else if (_inviteLabel != null)
		{
			Hearth.Latch(b, _inviteToggle, _inviting);
			int labelRoom = Math.Max(60, _action.Bounds.Right - (_inviteToggle.Right + 12));
			string shownLabel = Hearth.Truncate(_inviteLabel, labelRoom);
			Hearth.Ink(b, shownLabel, new Vector2(_inviteToggle.Right + 12, _inviteToggle.Y), Hearth.Quill);
			if (!string.IsNullOrWhiteSpace(_inviteTip))
			{
				int tipX = _inviteToggle.Right + 12 + (int)Hearth.Width(shownLabel) + 20;
				int tipRoom = _action.Bounds.Right - tipX;
				if (tipRoom >= 120 && Hearth.Width(_inviteTip) <= tipRoom)
				{
					Hearth.Ink(b, _inviteTip, new Vector2(tipX, _inviteToggle.Y), Hearth.QuillSoft);
				}
				else if (tipRoom >= 80)
				{
					Hearth.Ink(b, Hearth.Truncate(_inviteTip, tipRoom), new Vector2(tipX, _inviteToggle.Y), Hearth.QuillSoft);
				}
				else
				{
					Hearth.Ink(b, Hearth.Truncate(_inviteTip, _action.Bounds.Width), new Vector2(_inviteToggle.X, _inviteToggle.Bottom + 2), Hearth.QuillSoft);
				}
			}
		}
		if (!_kid)
		{
			Hearth.Latch(b, _secretToggle, _keepSecret);
			Hearth.Ink(b, Tr.Get("reply.keepSecret", "保密"), new Vector2(_secretToggle.Right + 12, _secretToggle.Y), Hearth.QuillSoft);
		}
		if (_nextIStart is bool next)
		{
			Hearth.Latch(b, _nextToggle, next);
			Hearth.Ink(b, Hearth.Truncate(NextIStartLabel, _nextLabelMaxW, 0.8f), new Vector2(_nextToggle.Right + 10, _nextToggle.Y + 2), next ? Hearth.Leaf : Hearth.QuillSoft, 0.8f);
			if (next && _nextHit.Contains(Game1.getMouseX(), Game1.getMouseY()))
			{
				string tip = Hearth.Truncate(Tr.Get("reply.nextIStartTip", "下次点村民时不等 TA 开场，直接由你起话题"), _lineCard.Width, 0.7f);
				Vector2 size = Hearth.Measure(tip, 0.7f);
				Hearth.Ink(b, tip, new Vector2(Math.Max(_lineCard.X, _lineCard.Right - size.X), _nextHit.Bottom + 2), Hearth.Leaf, 0.7f);
			}
		}
		if (_proposalKind != null)
		{
			Hearth.Latch(b, _proposalToggle, _proposing);
			Hearth.Ink(b, ProposalLabel, new Vector2(_proposalToggle.Right + 12, _proposalToggle.Y), _proposing ? Hearth.Leaf : Hearth.QuillSoft);
			if (_proposing)
			{
				string tip = _proposalKind == ProposalKind.Marriage ? Tr.Get("reply.proposeMarriageTip", "这句话会当作求婚说出口，答不答应由对方决定") : Tr.Get("reply.proposeDatingTip", "这句话会当作表白说出口，答不答应由对方决定");
				DrawRightHeaderTip(b, tip, labelY + 4, tipLeftLimit);
			}
		}
		DrawOutingToggle(b, _outings.Invite, _inviteOutToggle, OutingKind.Invite, InviteOutLabel, labelY, tipLeftLimit);
		DrawOutingToggle(b, _outings.Date, _dateToggle, OutingKind.SpouseDate, DateLabel, labelY, tipLeftLimit);
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		bool pillsHidden = PillsHidden;
		if (_errandHit != Rectangle.Empty && !Locked && !pillsHidden)
		{
			bool hover = _errandHit.Contains(mx, my);
			Hearth.Bordered(b, _errandHit, hover ? Hearth.AmberPale : Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 20);
			Hearth.InkMiddle(b, ErrandLabel, _errandHit, hover ? Hearth.Amber : Hearth.QuillSoft, 0.8f);
		}
		if (_loanHit != Rectangle.Empty && !Locked && !pillsHidden)
		{
			bool hover = _loanHit.Contains(mx, my);
			Hearth.Bordered(b, _loanHit, hover ? Hearth.AmberPale : Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 20);
			Hearth.InkMiddle(b, LoanLabel, _loanHit, hover ? Hearth.Amber : Hearth.QuillSoft, 0.8f);
		}
		if (_failure != null)
		{
			DrawFailure(b);
			Hearth.PressPlate(b, _closeButton, Hearth.Truncate(Tr.Get("reply.end", "结束"), _closeButton.Width - 16), hover: _closeButton.Contains(mx, my));
			Hearth.PressPlate(b, _skipButton, Hearth.Truncate(Tr.Get("reply.edit", "改一改"), _skipButton.Width - 16), hover: _skipButton.Contains(mx, my));
			Hearth.PressPlate(b, _sendButton, Hearth.Truncate(Tr.Get("reply.retry", "重发"), _sendButton.Width - 16), primary: true, hover: _sendButton.Contains(mx, my));
		}
		else if (_processing)
		{
			string dots = new string('.', (int)(_processingClock.Elapsed.TotalSeconds * 2) % 4);
			int thinkX = _closeButton.Right + 20;
			int thinkRoom = Math.Max(60, _panel.Right - 20 - thinkX);
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("reply.thinking", "{{npc}}在想", ("npc", _displayName)) + dots, thinkRoom), new Vector2(thinkX, _sendButton.Y + 12), Hearth.Leaf);
			Hearth.PressPlate(b, _closeButton, Hearth.Truncate(Tr.Get("reply.stopWaiting", "不等了"), _closeButton.Width - 16), hover: _closeButton.Contains(mx, my), disabled: _processingClock.Elapsed < CancelGrace);
		}
		else
		{
			Hearth.PressPlate(b, _closeButton, Hearth.Truncate(Tr.Get("reply.close", "先不说了"), _closeButton.Width - 16), hover: _closeButton.Contains(mx, my));
			if (!AwaitingPlayer)
			{
				string skipLabel = _multiTurn ? Tr.Get("reply.finish", "聊到这") : Tr.Get("reply.skip", "不回了");
				Hearth.PressPlate(b, _skipButton, Hearth.Truncate(skipLabel, _skipButton.Width - 16), hover: _skipButton.Contains(mx, my));
			}
			Hearth.PressPlate(b, _sendButton, Hearth.Truncate(Tr.Get("reply.send", "发送"), _sendButton.Width - 16), primary: true, hover: _sendButton.Contains(mx, my), disabled: _reply.Text.Trim().Length == 0);
		}
		drawMouse(b);
	}

	/// <summary>快捷回复的语气（提示词里要的顺序：亲近、打趣、婉拒）。</summary>
	private static (string Tag, Color Color) QuickTone(int tone) => tone switch
	{
		0 => (Tr.Get("reply.quickWarm", "亲近"), Hearth.Leaf),
		1 => (Tr.Get("reply.quickTease", "打趣"), Hearth.Amber),
		_ => (Tr.Get("reply.quickDecline", "婉拒"), Hearth.Rose)
	};

	/// <summary>快捷回复：支持最多 2 行折行；悬停上抬 2px，手柄焦点加 2px 金色呼吸边框与简洁键帽徽标。</summary>
	private void DrawQuick(SpriteBatch b)
	{
		if (_quickRects.Count == 0 || AwaitingPlayer)
		{
			return;
		}
		bool usable = QuickUsable;
		bool padMode = Game1.options.gamepadControls;
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		double sec = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		float pulse = 0.5f + 0.5f * (float)Math.Sin(sec * 4.5);
		Color breathingGold = Color.Lerp(new Color(230, 168, 28), new Color(255, 228, 112), pulse) * (0.78f + 0.22f * pulse);
		int lineH = Math.Max(24, Hearth.LineHeight(1f));
		for (int i = 0; i < _quickRects.Count; i++)
		{
			Rectangle r = _quickRects[i];
			bool padFocused = usable && padMode && i == _quickFocus;
			bool hovered = usable && r.Contains(mx, my);
			bool lit = padFocused || hovered;
			if (lit)
			{
				r.Y -= 2;
			}
			(string tag, Color tone) = QuickTone(_quick[i].Tone);
			Color borderColor = padFocused ? breathingGold : lit ? Hearth.Amber : Hearth.SlipEdge;
			Hearth.Bordered(b, r, lit ? Hearth.AmberPale : Hearth.Slip, borderColor, 10, 2);
			int tagW = (int)Hearth.Width(tag) + 18;
			int pillH = Math.Min(r.Height - 8, lineH + 4);
			Rectangle pill = new Rectangle(r.X + 10, r.Y + (r.Height - pillH) / 2, tagW, pillH);
			Hearth.FillRounded(b, pill, usable ? tone : Hearth.QuillPale, 10);
			Hearth.InkMiddle(b, tag, pill, Color.White);
			int tx = pill.Right + 10;
			List<string> lines = i < _quickLines.Count ? _quickLines[i] : WrapQuick(_quick[i].Text, r.Right - 12 - _quickHintReserve - tx);
			int textBlockH = lines.Count * lineH;
			int ty = r.Y + Math.Max(4, (r.Height - textBlockH) / 2);
			Color ink = usable ? Hearth.Quill : Hearth.QuillPale;
			for (int k = 0; k < lines.Count; k++)
			{
				Hearth.Ink(b, lines[k], new Vector2(tx, ty + k * lineH), ink);
			}
			if (lit)
			{
				string hint = QuickHintText();
				if (padMode)
				{
					DrawPadKeyHint(b, r, hint, _quickHintReserve);
				}
				else
				{
					string shown = Hearth.Truncate(hint, Math.Max(40, _quickHintReserve - 10));
					Vector2 hs = Hearth.Measure(shown);
					Hearth.Ink(b, shown, new Vector2(r.Right - 10 - hs.X, r.Y + (r.Height - hs.Y) / 2), Hearth.QuillSoft);
				}
			}
		}
	}

	private static void DrawPadKeyHint(SpriteBatch b, Rectangle card, string hint, int maxWidth)
	{
		(string key, string rest) = SplitPadHint(hint);
		int capW = Math.Max(26, (int)Hearth.Width(key) + 12);
		int capH = Math.Min(card.Height - 8, 28);
		int labelRoom = Math.Max(0, maxWidth - capW - 18);
		string shown = labelRoom >= 36 && rest.Length > 0 ? Hearth.Truncate(rest, labelRoom) : "";
		int labelW = shown.Length > 0 ? (int)Hearth.Width(shown) + 6 : 0;
		int totalW = capW + labelW;
		int x = card.Right - 10 - totalW;
		Rectangle cap = new Rectangle(x, card.Y + (card.Height - capH) / 2, capW, capH);
		Hearth.Bordered(b, cap, Hearth.Amber, Hearth.Bark, 8, 2);
		Hearth.InkMiddle(b, key, cap, Color.White);
		if (shown.Length > 0)
		{
			Vector2 hs = Hearth.Measure(shown);
			Hearth.Ink(b, shown, new Vector2(cap.Right + 6, card.Y + (card.Height - hs.Y) / 2), Hearth.QuillSoft);
		}
	}

	/// <summary>
	/// 立绘的小动作（不画新图，只挪位置、叠颜色）：开心轻跳、生气微抖、惊讶轻弹微抖、喜欢/害羞腮红、难过偏冷。
	/// PortraitMotion 关闭时全部清零。
	/// </summary>
	private (Point Offset, Color Tint, float BlushAlpha) FaceMotion()
	{
		if (!PortraitMotion)
		{
			return (Point.Zero, Color.White, 0f);
		}
		double t = _faceClock.Elapsed.TotalSeconds;
		switch (Emotion.Normalize(DisplayedEmotion))
		{
		case "happy":
		{
			double p = t % 3.2;
			int dy = p < 0.5 ? -(int)Math.Round(2 * Math.Abs(Math.Sin(p * Math.PI / 0.25))) : 0;
			return (new Point(0, dy), Color.White, 0f);
		}
		case "angry":
		{
			double p = t % 4.0;
			int dx = p < 0.4 ? ((int)(p * 25) % 2 == 0 ? 2 : -2) : 0;
			return (new Point(dx, 0), Color.White, 0f);
		}
		case "surprised":
		{
			double p = t % 3.6;
			if (p >= 0.36)
			{
				return (Point.Zero, Color.White, 0f);
			}
			int dx = (int)(p * 28) % 2 == 0 ? 2 : -2;
			int dy = p < 0.18 ? -1 : 0;
			return (new Point(dx, dy), Color.White, 0f);
		}
		case "love":
			return (Point.Zero, Color.White, 0.45f);
		case "shy":
			return (Point.Zero, Color.White, 0.34f);
		case "sad":
			return (Point.Zero, new Color(196, 206, 232), 0f);
		default:
			return (Point.Zero, Color.White, 0f);
		}
	}

	/// <summary>输入框右下角的字数，写满时变红。</summary>
	private static void DrawCounter(SpriteBatch b, TextArea area, int max)
	{
		const float scale = 0.7f;
		string text = area.Text.Length + "/" + max;
		Vector2 size = Hearth.Measure(text, scale);
		Hearth.Ink(b, text, new Vector2(area.Bounds.Right - size.X - 12f, area.Bounds.Bottom - size.Y - 6f), area.Text.Length >= max ? Hearth.Berry : Hearth.QuillPale, scale);
	}

	private void DrawSpeaker(SpriteBatch b)
	{
		Rectangle box = new Rectangle(_speakerLeft + Math.Max(0, 128 - _portraitSize) / 2, _lineCard.Y, _portraitSize, _portraitSize);
		Hearth.CardSlip(b, box);
		Texture2D? over = PortraitOverrides.For(_npc.Name, DisplayedEmotion);
		Texture2D? portrait = over ?? SafePortrait();
		if (portrait != null && portrait.Width > 0 && portrait.Height > 0)
		{
			bool singleOverride = over != null && portrait.Width == portrait.Height;
			int tileSize = portrait.Width < 128 || singleOverride ? Math.Max(1, Math.Min(portrait.Width, portrait.Height)) : Math.Max(64, portrait.Width / 2);
			tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(portrait.Width, portrait.Height)));
			int cols = Math.Max(1, portrait.Width / tileSize);
			int rows = Math.Max(1, portrait.Height / tileSize);
			int tiles = cols * rows;
			int index = Emotion.PortraitIndex(Emotion.PortraitCommandFor(_npc.Name, DisplayedEmotion, tiles));
			index = Math.Clamp(index, 0, tiles - 1);
			Rectangle src = new Rectangle((index % cols) * tileSize, (index / cols) * tileSize, tileSize, tileSize);
			(Point offset, Color tint, float blushAlpha) = FaceMotion();
			Rectangle inner = Hearth.Inflate(box, -4);
			Rectangle face = new Rectangle(inner.X + offset.X, inner.Y + offset.Y, inner.Width, inner.Height);
			Hearth.BeginClip(b, inner);
			try
			{
				b.Draw(portrait, face, src, tint);
				if (blushAlpha > 0f)
				{
					// 两小块像素腮红，按 64×64 立绘里脸颊大概的位置放（一像素 = 立绘的一格）。
					float px = face.Width / 64f;
					foreach (int cx in new[] { 22, 38 })
					{
						Hearth.Fill(b, new Rectangle(face.X + (int)(cx * px), face.Y + (int)(33 * px), (int)Math.Ceiling(5 * px), (int)Math.Ceiling(2 * px)), new Color(255, 110, 130) * blushAlpha);
					}
				}
			}
			finally
			{
				Hearth.EndClip(b);
			}
		}
		else
		{
			// 孩子没有立绘：画游戏里的小人。
			Hearth.Cameo(b, new Rectangle(box.X + 8, box.Y + 8, box.Width - 16, box.Height - 16), _npc, _displayName);
		}
		Hearth.InkMiddle(b, Hearth.Truncate(_displayName, box.Width + 20), new Rectangle(box.X - 10, box.Bottom + 2, box.Width + 20, 32), Hearth.Quill);
		// 每排 7 颗，超过 7 心时再画一排（最多 14 心）。
		Hearth.Hearts(b, new Vector2(_speakerLeft + 2, box.Bottom + 34), Math.Min(_hearts, 7), 7);
		if (_hearts > 7)
		{
			Hearth.Hearts(b, new Vector2(_speakerLeft + 2, box.Bottom + 48), Math.Min(_hearts - 7, 7), 7);
		}
	}

	private void DrawLine(SpriteBatch b)
	{
		Hearth.CardSlip(b, _lineCard);
		if (AwaitingPlayer)
		{
			if (_opening)
			{
				string dots = new string('.', (int)(DateTime.UtcNow.TimeOfDay.TotalSeconds * 2) % 4);
				Hearth.InkMiddle(b, Tr.Get("reply.thinking", "{{npc}}在想", ("npc", _displayName)) + dots, new Rectangle(_lineCard.X, _lineCard.Y + 16, _lineCard.Width, 40), Hearth.Leaf);
				return;
			}
			if (_spoke && _reply.Text.Trim().Length > 0)
			{
				// 你先开口、话已经说出去了：顶上写你说了什么，等 TA 回话。
				string said = Hearth.Wrap(Tr.Get("reply.youSaid", "你：{{text}}", ("text", _reply.Text.Trim())), _lineCard.Width - 32);
				int rowH = Hearth.LineHeight();
				string[] rows = said.Split('\n');
				int maxRows = Math.Max(1, (_lineCard.Height - 24) / rowH);
				for (int i = 0; i < Math.Min(rows.Length, maxRows); i++)
				{
					string row = i == maxRows - 1 && rows.Length > maxRows ? rows[i] + "…" : rows[i];
					Hearth.Ink(b, row, new Vector2(_lineCard.X + 16, _lineCard.Y + 12 + i * rowH), Hearth.QuillSoft);
				}
				return;
			}
			Hearth.InkMiddle(b, Tr.Get("reply.youStart", "{{npc}}在等你开口……", ("npc", _displayName)), new Rectangle(_lineCard.X, _lineCard.Y + 16, _lineCard.Width, 40), Hearth.QuillSoft);
			if (CanAskOpener)
			{
				Hearth.PressPlate(b, _letThemButton, Hearth.Truncate(LetThemLabel, _letThemButton.Width - 16), hover: _letThemButton.Contains(Game1.getMouseX(), Game1.getMouseY()));
			}
			return;
		}
		string text = Hearth.Wrap(_shownLine, _lineCard.Width - 32);
		string[] lines = text.Split('\n');
		int lh = Hearth.LineHeight();
		int max = Math.Max(1, (_lineCard.Height - 24) / lh);
		// 放不下时用滚轮看后面的。
		_lineScroll = Math.Clamp(_lineScroll, 0, Math.Max(0, lines.Length - max));
		for (int i = 0; i < max && i + _lineScroll < lines.Length; i++)
		{
			b.DrawString(Game1.smallFont, lines[i + _lineScroll], new Vector2(_lineCard.X + 16, _lineCard.Y + 12 + i * lh), Hearth.Quill);
		}
		if (lines.Length > max)
		{
			Rectangle track = new Rectangle(_lineCard.Right - 12, _lineCard.Y + 12, 4, _lineCard.Height - 24);
			Hearth.Fill(b, track, Hearth.Seam);
			int thumb = Math.Max(16, track.Height * max / lines.Length);
			int top = track.Y + (track.Height - thumb) * _lineScroll / Math.Max(1, lines.Length - max);
			Hearth.Fill(b, new Rectangle(track.X, top, track.Width, thumb), Hearth.QuillPale);
		}
	}

	private void DrawFailure(SpriteBatch b)
	{
		// 盖住输入框区域：原因可能有好几行（比如网络错误）。
		Rectangle r = _showAction
			? new Rectangle(_reply.Bounds.X, _reply.Bounds.Y, _reply.Bounds.Width, Math.Max(_reply.Bounds.Height, _action.Bounds.Bottom - _reply.Bounds.Y))
			: _reply.Bounds;
		Hearth.Bordered(b, r, new Color(255, 246, 240), Hearth.Rust);
		string title = _failureTitle ?? Tr.Get("reply.failedTitle", "这次没有回应");
		Hearth.Ink(b, title, new Vector2(r.X + 16, r.Y + 10), Hearth.Berry);
		string[] lines = Hearth.Wrap((_failure ?? "") + "\n" + Tr.Get("reply.kept", "你写的话还在，可以重发。"), r.Width - 32).Split('\n');
		int lh = Hearth.LineHeight();
		int top = r.Y + 10 + lh + 4;
		int max = Math.Max(1, (r.Bottom - 8 - top) / lh);
		for (int i = 0; i < max && i < lines.Length; i++)
		{
			b.DrawString(Game1.smallFont, lines[i], new Vector2(r.X + 16, top + i * lh), Hearth.Quill);
		}
	}

	private Texture2D? SafePortrait()
	{
		try
		{
			return _npc.Portrait is { IsDisposed: false } p ? p : null;
		}
		catch
		{
			return null;
		}
	}
}
