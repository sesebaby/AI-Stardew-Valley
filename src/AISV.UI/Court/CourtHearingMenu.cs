using System;
using System.Collections.Generic;
using AISV.Core.Court;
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

namespace AISV.UI.Court;

/// <summary>
/// 鹈鹕镇社区听证与质证剧场叠加层（Warm Hearth 羊皮纸卷轴 + 底部三分之一质证面板）。
/// 严控顶部卷轴与底部质证面板尺寸，保留屏幕中段 55%+ 视野展示法庭现场、证人与审判长席位。
/// 禁止动漫速度线或科幻血条：使用羊皮纸证言红笔划除（羽毛笔 + 深红蜡封）与嫌疑人木框微裂纹 + 汗滴表现心理防线动摇。
/// </summary>
public sealed partial class CourtHearingMenu : IClickableMenu
{
	private const int MaxArgumentChars = 200;
	private const int MaxExhibitChips = 4;
	private const int MaxQuickChips = 3;
	private const int TestimonyTopOffset = 30;

	private const int IdClose = 100;
	private const int IdExhibitBase = 150;
	private const int IdChipBase = 200;
	private const int IdInput = 300;
	private const int IdSend = 400;
	private const int IdVerdict = 401;
	private const int IdNewspaper = 402;

	private static readonly string[] Dots = { "", ".", "..", "..." };
	private static readonly float[] AdaptiveLabelScales = { 0.62f, 0.56f, 0.50f, 0.45f };
	private static readonly string[] ExhibitFocusNames = { "court_ex_0", "court_ex_1", "court_ex_2", "court_ex_3" };
	private static readonly string[] ChipFocusNames = { "court_chip_0", "court_chip_1", "court_chip_2" };

	private readonly Func<CourtHearingStateDto> _getState;
	private readonly Func<string, string?, CourtActionResult> _submitTurn;
	private readonly Func<CourtNewspaperDto?>? _getLatestNewspaper;
	private readonly Func<string, Texture2D?>? _loadNewspaperTex;
	private readonly Action? _onOpenNewspaper;
	private readonly Func<Rectangle> _scrollAvoidProvider;
	private readonly TextArea _input = new(MaxArgumentChars) { SingleLine = true };
	private string _rawPlaceholder = "";

	private readonly Rectangle[] _exhibitRects = new Rectangle[MaxExhibitChips];
	private readonly string[] _exhibitIds = { "", "", "", "" };
	private readonly List<string>[] _exhibitLines =
	{
		new List<string>(2),
		new List<string>(2),
		new List<string>(2),
		new List<string>(2)
	};
	private readonly float[] _exhibitScales = { 0.72f, 0.72f, 0.72f, 0.72f };
	private readonly bool[] _exhibitContradicts = new bool[MaxExhibitChips];
	private int _exhibitCount;
	private string? _selectedExhibitId;

	private readonly Rectangle[] _chipRects = new Rectangle[MaxQuickChips];
	private readonly string[] _chipSources = { "", "", "" };
	private readonly List<string>[] _chipLines =
	{
		new List<string>(2),
		new List<string>(2),
		new List<string>(2)
	};
	private readonly float[] _chipScales = { 0.72f, 0.72f, 0.72f };
	private int _chipCount;

	private readonly List<string> _testimonyLines = new(4);
	private readonly List<string> _outcomeLines = new(4);
	private int _strikeLineIndex = -1;
	private int _strikeStartX;
	private int _strikeEndX;
	private int _strikeY;

	private CourtHearingStateDto _state = CourtHearingStateDto.Empty;
	private NPC? _suspectNpc;
	private string _lastSuspectId = "";

	private bool _compact;
	private bool _wasAwaitingAi;
	private bool _wasCompleted;
	private bool _wasContradictionStruck;
	private int _pollCounter;

	private float _contradictAnim;
	private float _shakeTimer;
	private double _sweatTime;
	private double _totalTime;

	private bool _backspaceHeld;
	private double _backspaceTimer;
	private TextBox? _padTextBox;

	private string _feedbackText = "";
	private int _feedbackUntilTicks;
	private bool _wasFeedbackActive;

	private string _cachedSuspectName = "";
	private string _cachedRoundBadge = "";
	private string _cachedDefensePill = "";
	private string _cachedWitnessTitle = "";
	private string _cachedOffenseTag = "";
	private string _cachedContradictBadge = "";
	private string _cachedHeader = "";
	private string _cachedSendLabel = "";
	private string _cachedVerdictLabel = "";
	private string _cachedNewspaperLabel = "";
	private readonly string[] _cachedAwaitingDots = new string[4];
	private string _cachedNoExhibitsText = "";
	private string _cachedOutcomeHeadline = "";
	private string _cachedVerdictBadge = "";
	private float _headerScale = 1f;

	private Rectangle _scrollPanel;
	private Rectangle _scrollPaper;
	private Rectangle _waxSealRect;

	private Rectangle _panel;
	private Rectangle _leftCard;
	private Rectangle _portraitTargetRect;
	private Rectangle _nameRect;
	private Rectangle _roundPillRect;
	private Rectangle _defensePillRect;
	private Rectangle _rightArea;
	private Rectangle _exhibitBarRect;
	private Rectangle _outcomeCardRect;
	private Rectangle _sendButton;
	private Rectangle _verdictButton;
	private Rectangle _newspaperButton;

	public CourtHearingMenu(ICourtUiBridge bridge, Action? onOpenNewspaper = null, Func<string, Texture2D?>? loadNewspaperTex = null)
		: this(
			(bridge ?? throw new ArgumentNullException(nameof(bridge))).GetHearingState,
			bridge.SubmitHearingTurn,
			bridge.GetLatestNewspaper,
			loadNewspaperTex,
			onOpenNewspaper)
	{
	}

	public CourtHearingMenu(
		Func<CourtHearingStateDto> getState,
		Func<string, string?, CourtActionResult> submitTurn,
		Func<CourtNewspaperDto?>? getLatestNewspaper = null,
		Func<string, Texture2D?>? loadNewspaperTex = null,
		Action? onOpenNewspaper = null)
	{
		_getState = getState ?? throw new ArgumentNullException(nameof(getState));
		_submitTurn = submitTurn ?? throw new ArgumentNullException(nameof(submitTurn));
		_getLatestNewspaper = getLatestNewspaper;
		_loadNewspaperTex = loadNewspaperTex;
		_onOpenNewspaper = onOpenNewspaper;
		_scrollAvoidProvider = () => Game1.activeClickableMenu == this ? _scrollPanel : Rectangle.Empty;

		_rawPlaceholder = Tr.Get("court.hearing.placeholder", "输入你的质证陈词或反驳要点…（Enter 提交）");
		_input.Placeholder = _rawPlaceholder;
		SyncFromState(forceLayout: true);
		HeadBubbles.ExtraAvoidRect = _scrollAvoidProvider;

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

	/// <summary>顶部证言卷轴外框（UI 坐标），供 <see cref="HeadBubbles.ExtraAvoidRect"/> 避让。</summary>
	public Rectangle ScrollAvoidRect => _scrollPanel;

	private bool IsInputLocked => _state.IsCompleted || _state.IsAwaitingAi;

	private void SyncFromState(bool forceLayout = false)
	{
		CourtHearingStateDto next;
		try
		{
			next = _getState() ?? CourtHearingStateDto.Empty;
		}
		catch (Exception)
		{
			next = CourtHearingStateDto.Empty;
		}

		bool newlyStruck = !_wasContradictionStruck && next.ContradictionStruck;
		if (newlyStruck)
		{
			_contradictAnim = 0.01f;
			_shakeTimer = 0.52f;
			Game1.playSound("hammer");
		}
		if (next.ContradictionStruck && _contradictAnim <= 0f) _contradictAnim = 1f;
		if (!next.ContradictionStruck) _contradictAnim = 0f;
		_wasContradictionStruck = next.ContradictionStruck;

		if (next.SuspectDefenseHp < _state.SuspectDefenseHp && !newlyStruck) _shakeTimer = Math.Max(_shakeTimer, 0.35f);

		bool layoutNeeded = forceLayout
			|| next.IsCompleted != _state.IsCompleted
			|| next.IsAwaitingAi != _state.IsAwaitingAi
			|| next.RoundNumber != _state.RoundNumber
			|| next.MaxRounds != _state.MaxRounds
			|| next.SuspectDefenseHp != _state.SuspectDefenseHp
			|| next.ContradictionStruck != _state.ContradictionStruck
			|| next.HasNewspaperReady != _state.HasNewspaperReady
			|| !string.Equals(next.SuspectNpc, _state.SuspectNpc, StringComparison.Ordinal)
			|| !string.Equals(next.WitnessDisplay, _state.WitnessDisplay, StringComparison.Ordinal)
			|| !string.Equals(next.WitnessTestimony, _state.WitnessTestimony, StringComparison.Ordinal)
			|| !string.Equals(next.LieExcerpt, _state.LieExcerpt, StringComparison.Ordinal)
			|| !string.Equals(next.PhaseLabel, _state.PhaseLabel, StringComparison.Ordinal)
			|| !string.Equals(next.OutcomeHeadline, _state.OutcomeHeadline, StringComparison.Ordinal)
			|| !string.Equals(next.OutcomeSummary, _state.OutcomeSummary, StringComparison.Ordinal)
			|| ExhibitsChanged(next.Exhibits)
			|| ChipsChanged(next.QuickArguments);

		_state = next;

		if (!string.Equals(_lastSuspectId, _state.SuspectNpc, StringComparison.Ordinal))
		{
			_lastSuspectId = _state.SuspectNpc ?? "";
			_suspectNpc = ResolveNpc(_lastSuspectId);
		}

		if (layoutNeeded)
		{
			Layout();
		}
	}

	private bool ExhibitsChanged(IReadOnlyList<CourtExhibitRowDto>? incoming)
	{
		int count = incoming != null ? Math.Min(MaxExhibitChips, incoming.Count) : 0;
		if (count != _exhibitCount) return true;
		for (int i = 0; i < count; i++)
		{
			CourtExhibitRowDto e = incoming![i];
			if (e == null || !string.Equals(e.Id, _exhibitIds[i], StringComparison.Ordinal)) return true;
		}
		return false;
	}

	private bool ChipsChanged(List<string>? incoming)
	{
		int count = incoming != null ? Math.Min(MaxQuickChips, incoming.Count) : 0;
		if (count != _chipCount) return true;
		for (int i = 0; i < count; i++)
		{
			if (!string.Equals(incoming![i] ?? "", _chipSources[i], StringComparison.Ordinal)) return true;
		}
		return false;
	}

	private static NPC? ResolveNpc(string? id)
	{
		if (string.IsNullOrWhiteSpace(id)) return null;
		try { return Game1.getCharacterFromName(id.Trim(), mustBeVillager: false); }
		catch (Exception) { return null; }
	}

	private void Layout()
	{
		int uiVw = Math.Max(480, Game1.uiViewport.Width);
		int uiVh = Math.Max(360, Game1.uiViewport.Height);

		// 顶部卷轴：预留右上角 316px 时钟/金币 HUD，Y = 10，高度 116~124px
		int scrollW = Math.Min(780, Math.Max(360, uiVw - 636));
		int scrollH = uiVh <= 820 ? 116 : 124;
		_scrollPanel = new Rectangle((uiVw - scrollW) / 2, 10, scrollW, scrollH);
		_scrollPaper = new Rectangle(_scrollPanel.X + 18, _scrollPanel.Y + 10, _scrollPanel.Width - 36, _scrollPanel.Height - 20);
		_waxSealRect = new Rectangle(_scrollPaper.Right - 60, _scrollPaper.Bottom - 52, 48, 48);

		// 底部三分之一质证面板：保留中段 55%+ 视野展示法庭现场与审判席
		int w = Math.Min(940, Math.Max(420, uiVw - 48));
		int h = uiVh <= 820
			? Math.Clamp((int)MathF.Round(uiVh * 0.27f), 208, 218)
			: Math.Clamp((int)MathF.Round(uiVh * 0.32f), 212, 266);
		int x = (uiVw - w) / 2;
		int y = Math.Max(_scrollPanel.Bottom + 48, uiVh - h - (uiVh <= 820 ? 12 : 16));

		xPositionOnScreen = x;
		yPositionOnScreen = y;
		width = w;
		height = h;
		_panel = new Rectangle(x, y, w, h);
		_compact = h < 236;

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 42, _panel.Y + 10, 32, 32),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 2.6f) { myID = IdClose };

		int padX = _compact ? 16 : 20;
		int padTop = _compact ? 10 : 12;
		int padBot = _compact ? 10 : 12;
		int innerW = w - padX * 2;
		int leftW = Math.Clamp((int)(innerW * 0.24f), 184, 212);
		_leftCard = new Rectangle(_panel.X + padX, _panel.Y + padTop, leftW, h - padTop - padBot);

		int portraitBase = _compact ? 54 : 64;
		int portraitHalf = (int)MathF.Ceiling(portraitBase * FormalDateRenderer.DefaultCloseupScale * 0.5f);
		int portraitCenterY = _leftCard.Y + portraitHalf + 4;
		_portraitTargetRect = new Rectangle(_leftCard.Center.X - portraitBase / 2, portraitCenterY - portraitBase / 2, portraitBase, portraitBase);

		int metaTop = Math.Max(portraitCenterY + portraitHalf + 4, _leftCard.Y + (_compact ? 84 : 102));
		_nameRect = new Rectangle(_leftCard.X + 4, metaTop, _leftCard.Width - 8, 22);
		_roundPillRect = new Rectangle(_leftCard.X + 8, _nameRect.Bottom + 3, _leftCard.Width - 16, 24);
		_defensePillRect = new Rectangle(_leftCard.X + 8, _roundPillRect.Bottom + 4, _leftCard.Width - 16, 24);

		int rightX = _leftCard.Right + (_compact ? 12 : 16);
		int rightW = Math.Max(220, _panel.Right - padX - rightX);
		int headerY = Math.Max(_leftCard.Y + 2, _panel.Y + Hearth.WindowBorder);
		int rightTop = Math.Max(_panel.Y + (_compact ? 42 : 44), headerY + Hearth.LineHeight(0.72f) + 2);
		int contentBottom = _panel.Bottom - padBot;
		_rightArea = new Rectangle(rightX, rightTop, rightW, Math.Max(120, contentBottom - rightTop));

		_cachedSendLabel = Tr.Get("court.hearing.btnSend", "质证发言");
		_cachedVerdictLabel = Tr.Get("court.hearing.btnVerdict", "当庭宣判");
		_cachedNewspaperLabel = Tr.Get("court.hearing.btnNewspaper", "查看头版周报");

		if (_state.IsCompleted)
		{
			_exhibitCount = 0;
			_chipCount = 0;
			_input.Bounds = Rectangle.Empty;
			_sendButton = Rectangle.Empty;
			_verdictButton = Rectangle.Empty;

			int btnH = _compact ? 38 : 42;
			int btnW = Math.Clamp((int)Hearth.Width(_cachedNewspaperLabel, 0.80f) + 34, 156, Math.Min(230, rightW));
			_newspaperButton = new Rectangle(rightX + rightW - btnW, contentBottom - btnH, btnW, btnH);
			_outcomeCardRect = new Rectangle(rightX, rightTop, rightW, Math.Max(64, _newspaperButton.Y - 8 - rightTop));
		}
		else
		{
			_newspaperButton = Rectangle.Empty;
			_outcomeCardRect = Rectangle.Empty;

			int rowGap = _compact ? 5 : 7;
			int inputH = _compact ? 40 : 42;
			int inputY = contentBottom - inputH;

			int sendW = Math.Clamp((int)Hearth.Width(_cachedSendLabel, 0.78f) + 28, 102, 138);
			int verdictW = Math.Clamp((int)Hearth.Width(_cachedVerdictLabel, 0.78f) + 28, 102, 138);
			_verdictButton = new Rectangle(rightX + rightW - verdictW, inputY, verdictW, inputH);
			_sendButton = new Rectangle(_verdictButton.X - 8 - sendW, inputY, sendW, inputH);
			_input.Bounds = new Rectangle(rightX, inputY, Math.Max(120, _sendButton.X - 8 - rightX), inputH);
			_input.Placeholder = Hearth.Truncate(_rawPlaceholder, Math.Max(40, _input.Bounds.Width - 28), 1f);

			List<string>? rawChips = _state.QuickArguments;
			_chipCount = rawChips != null ? Math.Min(MaxQuickChips, rawChips.Count) : 0;
			int chipH = _chipCount > 0 ? (_compact ? 38 : 46) : 0;
			int chipY = _chipCount > 0 ? inputY - rowGap - chipH : inputY;

			if (_chipCount > 0)
			{
				int chipGap = 8;
				int chipW = (rightW - chipGap * (_chipCount - 1)) / _chipCount;
				for (int i = 0; i < MaxQuickChips; i++)
				{
					if (i < _chipCount)
					{
						int cw = i == _chipCount - 1 ? rightW - (chipW + chipGap) * (_chipCount - 1) : chipW;
						_chipRects[i] = new Rectangle(rightX + i * (chipW + chipGap), chipY, cw, chipH);
						_chipSources[i] = rawChips![i] ?? "";
						FitChipText(i, ShellText.Clean(rawChips[i]), Math.Max(30, cw - 12));
					}
					else ClearChipSlot(i);
				}
			}
			else for (int i = 0; i < MaxQuickChips; i++) ClearChipSlot(i);

			int exBottom = _chipCount > 0 ? chipY - rowGap : inputY - rowGap;
			int exH = Math.Max(34, exBottom - rightTop);
			_exhibitBarRect = new Rectangle(rightX, rightTop, rightW, exH);

			IReadOnlyList<CourtExhibitRowDto>? rawEx = _state.Exhibits;
			_exhibitCount = rawEx != null ? Math.Min(MaxExhibitChips, rawEx.Count) : 0;
			if (_exhibitCount > 0)
			{
				int exGap = 8;
				int exW = (rightW - exGap * (_exhibitCount - 1)) / _exhibitCount;
				int cardH = Math.Min(exH, _compact ? 52 : 66);
				int cardY = _exhibitBarRect.Y + Math.Max(0, (exH - cardH) / 2);
				bool selectedStillValid = false;
				for (int i = 0; i < MaxExhibitChips; i++)
				{
					if (i < _exhibitCount)
					{
						CourtExhibitRowDto ex = rawEx![i];
						int ew = i == _exhibitCount - 1 ? rightW - (exW + exGap) * (_exhibitCount - 1) : exW;
						_exhibitRects[i] = new Rectangle(rightX + i * (exW + exGap), cardY, ew, cardH);
						_exhibitIds[i] = ex.Id ?? "";
						FitTwoLineLabel(ShellText.Clean(ex.Title), Math.Max(28, ew - 14), _exhibitLines[i], out _exhibitScales[i]);
						_exhibitContradicts[i] = ex.IsContradiction;
						if (string.Equals(_selectedExhibitId, _exhibitIds[i], StringComparison.OrdinalIgnoreCase)) selectedStillValid = true;
					}
					else ClearExhibitSlot(i);
				}
				if (!selectedStillValid) _selectedExhibitId = null;
			}
			else
			{
				_selectedExhibitId = null;
				for (int i = 0; i < MaxExhibitChips; i++) ClearExhibitSlot(i);
			}
		}

		RebuildDisplayCaches();
		RebuildFocusChain();
	}

	private void ClearChipSlot(int i) { _chipRects[i] = Rectangle.Empty; _chipSources[i] = ""; _chipLines[i].Clear(); _chipScales[i] = 0.72f; }

	private void ClearExhibitSlot(int i) { _exhibitRects[i] = Rectangle.Empty; _exhibitIds[i] = ""; _exhibitLines[i].Clear(); _exhibitScales[i] = 0.72f; _exhibitContradicts[i] = false; }

	private void RebuildDisplayCaches()
	{
		string suspectName = !string.IsNullOrWhiteSpace(_state.SuspectDisplay)
			? ShellText.Clean(_state.SuspectDisplay)
			: (_suspectNpc != null ? (!string.IsNullOrWhiteSpace(_suspectNpc.displayName) ? _suspectNpc.displayName : _suspectNpc.Name) : Tr.Get("court.hearing.defaultSuspect", "当事镇民"));
		_cachedSuspectName = Hearth.Truncate(suspectName, Math.Max(40, _nameRect.Width), 0.82f);

		int maxRounds = Math.Max(1, _state.MaxRounds);
		int round = Math.Clamp(_state.RoundNumber, 1, maxRounds);
		string rawRound = _state.IsCompleted
			? Tr.Get("court.hearing.roundDone", "听证已宣判")
			: Tr.Get("court.hearing.roundBadge", "质证 {{cur}}/{{max}}", ("cur", round), ("max", maxRounds));
		_cachedRoundBadge = Hearth.Truncate(rawRound, Math.Max(24, _roundPillRect.Width - 10), 0.70f);

		int hp = Math.Clamp(_state.SuspectDefenseHp, 0, 100);
		string rawDefense = hp >= 65
			? Tr.Get("court.defense.steady", "心防稳固")
			: hp >= 35
				? Tr.Get("court.defense.shaken", "言辞动摇")
				: Tr.Get("court.defense.cracked", "破绽百出");
		_cachedDefensePill = Hearth.Truncate(rawDefense, Math.Max(24, _defensePillRect.Width - 10), 0.70f);

		// 顶部卷轴证言排版与红墨水删除线坐标预计算
		_cachedOffenseTag = !string.IsNullOrWhiteSpace(_state.OffenseTag)
			? ShellText.Clean(_state.OffenseTag)
			: ShellText.Clean(_state.Title);

		_cachedContradictBadge = !string.IsNullOrWhiteSpace(_state.ContradictionBadgeText)
			? ShellText.Clean(_state.ContradictionBadgeText)
			: Tr.Get("court.hearing.contradictionStruck", "证词破绽已揭穿！");

		string witnessName = !string.IsNullOrWhiteSpace(_state.WitnessDisplay)
			? ShellText.Clean(_state.WitnessDisplay)
			: Tr.Get("court.hearing.witnessFallback", "当庭证言");
		int titleReserve = _cachedOffenseTag.Length > 0 ? Hearth.TagWidth(_cachedOffenseTag, 0.68f) + 46 : 36;
		_cachedWitnessTitle = Hearth.Truncate(
			Tr.Get("court.hearing.witnessLabel", "证人：{{name}}", ("name", witnessName)),
			Math.Max(80, _scrollPaper.Width - titleReserve), 0.76f);

		string testimony = string.IsNullOrWhiteSpace(_state.WitnessTestimony)
			? Tr.Get("court.hearing.testimonyEmpty", "现场证人正在整理证词，请核对物证并提出质证。")
			: ShellText.Clean(_state.WitnessTestimony);

		int testReserve = _state.ContradictionStruck
			? Hearth.TagWidth(_cachedContradictBadge, 0.66f) + 86
			: 34;
		int testWrapW = Math.Max(140, _scrollPaper.Width - testReserve);
		_testimonyLines.Clear();
		_testimonyLines.AddRange(Hearth.WrapLines(testimony, testWrapW, 0.80f));
		ComputeLieStrikeCoordinates();

		// 右侧状态提示与零分配文本缓存
		RefreshHeaderCache();
		_wasFeedbackActive = HasFeedback();

		string awaitingBase = Hearth.Truncate(
			Tr.Get("court.hearing.thinking", "法庭与{{name}}正在整理供词", ("name", suspectName)),
			Math.Max(80, _rightArea.Width - 40), 0.82f);
		for (int i = 0; i < 4; i++)
		{
			_cachedAwaitingDots[i] = awaitingBase + Dots[i];
		}

		_cachedNoExhibitsText = Hearth.Truncate(
			Tr.Get("court.hearing.noExhibits", "暂无额外呈堂物证，可直接围绕证言陈词质证"),
			Math.Max(80, Math.Max(120, _exhibitBarRect.Width - 24)), 0.74f);

		_cachedVerdictBadge = !string.IsNullOrWhiteSpace(_state.VerdictBadge)
			? ShellText.Clean(_state.VerdictBadge)
			: Tr.Get("court.hearing.verdictDone", "听证裁决");
		_cachedOutcomeHeadline = Hearth.Truncate(
			string.IsNullOrWhiteSpace(_state.OutcomeHeadline) ? Tr.Get("court.hearing.outcomeFallback", "本次社区听证已完成裁决") : ShellText.Clean(_state.OutcomeHeadline),
			Math.Max(80, Math.Max(120, _outcomeCardRect.Width - 28)), 0.86f);
		_outcomeLines.Clear();
		if (!string.IsNullOrWhiteSpace(_state.OutcomeSummary))
		{
			_outcomeLines.AddRange(Hearth.WrapLines(ShellText.Clean(_state.OutcomeSummary), Math.Max(100, _outcomeCardRect.Width - 28), 0.74f));
		}
	}

	private void RefreshHeaderCache()
	{
		int headerMaxW = Math.Max(80, _rightArea.Width - 40);
		string rawHeader = HasFeedback()
			? _feedbackText
			: (!string.IsNullOrWhiteSpace(_state.PhaseLabel)
				? ShellText.Clean(_state.PhaseLabel)
				: Tr.Get("court.hearing.headerHint", "点击物证呈堂质证 · 左键快问快答 · 右键填入编辑"));
		FitHeaderText(rawHeader, headerMaxW);
	}

	private void ComputeLieStrikeCoordinates()
	{
		_strikeLineIndex = -1;
		if (!_state.ContradictionStruck || _testimonyLines.Count == 0)
		{
			return;
		}

		int textX = _scrollPaper.X + 16;
		int textTopY = _scrollPaper.Y + TestimonyTopOffset;
		int lh = Hearth.LineHeight(0.80f);
		string lie = ShellText.Clean(_state.LieExcerpt);

		if (lie.Length > 0)
		{
			for (int i = 0; i < Math.Min(2, _testimonyLines.Count); i++)
			{
				string line = _testimonyLines[i];
				int idx = line.IndexOf(lie, StringComparison.OrdinalIgnoreCase);
				if (idx >= 0)
				{
					string prefix = line.Substring(0, idx);
					string matched = line.Substring(idx, lie.Length);
					_strikeLineIndex = i;
					_strikeStartX = textX + (int)MathF.Floor(Hearth.Width(prefix, 0.80f));
					_strikeEndX = _strikeStartX + Math.Max(24, (int)MathF.Ceiling(Hearth.Width(matched, 0.80f)));
					_strikeY = textTopY + i * lh + lh / 2 - 1;
					return;
				}
			}
		}

		// 若证言经换行拆分未能整串匹配，在第一行核心词句上划除并落笔
		string firstLine = _testimonyLines[0];
		int lineW = Math.Max(36, (int)Hearth.Width(firstLine, 0.80f));
		_strikeLineIndex = 0;
		_strikeStartX = textX + Math.Min(16, lineW / 6);
		_strikeEndX = textX + Math.Max(42, lineW - Math.Min(16, lineW / 6));
		_strikeY = textTopY + lh / 2 - 1;
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		List<List<ClickableComponent>> rows = new();
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new(bounds, name) { myID = id };

		if (upperRightCloseButton != null) rows.Add(new List<ClickableComponent> { upperRightCloseButton });

		if (_state.IsCompleted)
		{
			rows.Add(new List<ClickableComponent> { Comp(IdNewspaper, _newspaperButton, "court_open_newspaper") });
		}
		else if (!_state.IsAwaitingAi)
		{
			if (_exhibitCount > 0)
			{
				List<ClickableComponent> exRow = new(_exhibitCount);
				for (int i = 0; i < _exhibitCount; i++) if (_exhibitRects[i].Width > 0) exRow.Add(Comp(IdExhibitBase + i, _exhibitRects[i], ExhibitFocusNames[i]));
				if (exRow.Count > 0) rows.Add(exRow);
			}
			if (_chipCount > 0)
			{
				List<ClickableComponent> chipRow = new(_chipCount);
				for (int i = 0; i < _chipCount; i++) if (_chipRects[i].Width > 0) chipRow.Add(Comp(IdChipBase + i, _chipRects[i], ChipFocusNames[i]));
				if (chipRow.Count > 0) rows.Add(chipRow);
			}
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdInput, _input.Bounds, "court_input"),
				Comp(IdSend, _sendButton, "court_send"),
				Comp(IdVerdict, _verdictButton, "court_verdict")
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
		int targetId = _state.IsCompleted ? IdNewspaper : IdInput;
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
			if (_newspaperButton.Contains(x, y))
			{
				TriggerOpenNewspaper();
			}
			return;
		}
		if (_state.IsAwaitingAi)
		{
			return;
		}

		for (int i = 0; i < _exhibitCount; i++)
		{
			if (_exhibitRects[i].Contains(x, y))
			{
				ToggleExhibit(_exhibitIds[i]);
				return;
			}
		}

		for (int i = 0; i < _chipCount; i++)
		{
			if (_chipRects[i].Contains(x, y))
			{
				SubmitTurn(_chipSources[i], _selectedExhibitId);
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
		else if (_verdictButton.Contains(x, y))
		{
			SubmitVerdict();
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
				TriggerOpenNewspaper();
				return;
			}
			if (!_state.IsAwaitingAi)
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
			int snappedId = currentlySnappedComponent?.myID ?? -1;
			if (_state.IsCompleted && snappedId == IdNewspaper)
			{
				TriggerOpenNewspaper();
				return;
			}
			if (!IsInputLocked)
			{
				int exIdx = snappedId - IdExhibitBase;
				if (exIdx >= 0 && exIdx < _exhibitCount)
				{
					ToggleExhibit(_exhibitIds[exIdx]);
					return;
				}
				int chipIdx = snappedId - IdChipBase;
				if (chipIdx >= 0 && chipIdx < _chipCount)
				{
					SubmitTurn(_chipSources[chipIdx], _selectedExhibitId);
					return;
				}
				if (snappedId == IdSend)
				{
					SubmitCurrentInput();
					return;
				}
				if (snappedId == IdVerdict)
				{
					SubmitVerdict();
					return;
				}
				int mx = Game1.getMouseX();
				int my = Game1.getMouseY();
				if (snappedId == IdInput || (currentlySnappedComponent == null && _input.Bounds.Contains(mx, my)))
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
				SubmitTurn(_chipSources[cid], _selectedExhibitId);
			}
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());

		float dt = (float)time.ElapsedGameTime.TotalSeconds;
		_totalTime += dt;
		_sweatTime += dt;

		if (_contradictAnim > 0f && _contradictAnim < 1f)
		{
			_contradictAnim = Math.Min(1f, _contradictAnim + dt * 3.2f);
		}
		if (_shakeTimer > 0f)
		{
			_shakeTimer = Math.Max(0f, _shakeTimer - dt);
		}

		if (++_pollCounter >= 6)
		{
			_pollCounter = 0;
			SyncFromState();
		}

		bool feedbackNow = HasFeedback();
		if (_wasFeedbackActive && !feedbackNow)
		{
			_feedbackText = "";
			_feedbackUntilTicks = 0;
			RefreshHeaderCache();
		}
		_wasFeedbackActive = feedbackNow;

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
		if (ReferenceEquals(HeadBubbles.ExtraAvoidRect, _scrollAvoidProvider))
		{
			HeadBubbles.ExtraAvoidRect = null;
		}
		ClosePadTextEntry(refocus: false);
		if (Game1.textEntry != null)
		{
			Game1.closeTextEntry();
		}
		_input.Blur();
		base.cleanupBeforeExit();
	}

	private void ToggleExhibit(string exhibitId)
	{
		if (string.IsNullOrWhiteSpace(exhibitId) || IsInputLocked)
		{
			return;
		}
		_selectedExhibitId = string.Equals(_selectedExhibitId, exhibitId, StringComparison.OrdinalIgnoreCase)
			? null
			: exhibitId;
		Game1.playSound("smallSelect");
	}

	private void SubmitCurrentInput()
	{
		string text = _input.Text.Trim();
		if (text.Length == 0 && string.IsNullOrEmpty(_selectedExhibitId))
		{
			Game1.playSound("cancel");
			return;
		}
		if (text.Length == 0 && !string.IsNullOrEmpty(_selectedExhibitId))
		{
			text = Tr.Get("court.hearing.presentExhibitFallback", "呈交选定物证并质证");
		}
		SubmitTurn(text, _selectedExhibitId);
	}

	private void SubmitVerdict()
	{
		SubmitTurn(Tr.Get("court.hearing.verdictCommand", "当庭宣判"), _selectedExhibitId);
	}

	private void SubmitTurn(string argument, string? exhibitId)
	{
		if (IsInputLocked)
		{
			return;
		}
		string clean = (argument ?? "").Trim();
		if (clean.Length == 0)
		{
			return;
		}
		ClosePadTextEntry(refocus: false);

		CourtActionResult res = _submitTurn(clean, exhibitId);
		if (res.Ok)
		{
			_input.Text = "";
			_feedbackText = string.IsNullOrWhiteSpace(res.Message) ? "" : ShellText.Clean(res.Message);
			_feedbackUntilTicks = _feedbackText.Length > 0 ? Game1.ticks + 160 : 0;
			Game1.playSound("smallSelect");
			SyncFromState(forceLayout: true);
			if (res.OpenedNewspaper)
			{
				TriggerOpenNewspaper();
			}
		}
		else
		{
			_feedbackText = string.IsNullOrWhiteSpace(res.Message)
				? Tr.Get("court.hearing.submitFail", "暂时无法提交这段质证")
				: ShellText.Clean(res.Message);
			_feedbackUntilTicks = Game1.ticks + 180;
			RebuildDisplayCaches();
			Game1.playSound("cancel");
		}
		_wasFeedbackActive = HasFeedback();
	}

	private void TriggerOpenNewspaper()
	{
		Game1.playSound("bigSelect");
		if (_onOpenNewspaper != null)
		{
			exitThisMenu(playSound: false);
			_onOpenNewspaper();
			return;
		}
		if (_getLatestNewspaper != null)
		{
			CourtNewspaperDto? latest = _getLatestNewspaper();
			exitThisMenu(playSound: false);
			Game1.activeClickableMenu = new FrontPageNewspaperMenu(latest, _loadNewspaperTex);
			return;
		}
		CloseMenu();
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
			textLimit = MaxArgumentChars,
			limitWidth = false,
			TitleText = Tr.Get("court.hearing.padInputTitle", "输入当庭质证发言"),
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
		if (Game1.smallFont.MeasureString(fixedText).X * 0.84f <= maxWidth)
		{
			_headerScale = 0.84f;
			_cachedHeader = fixedText;
			return;
		}
		_headerScale = 0.78f;
		_cachedHeader = Hearth.Truncate(clean, maxWidth, 0.78f);
	}

	/// <summary>两行自适应换行（零省略号截断）：逐档缩放字号确保快速质证话术与物证卡标签完整可见。</summary>
	private void FitChipText(int index, string cleanChip, int maxWidth)
		=> FitTwoLineLabel(cleanChip, maxWidth, _chipLines[index], out _chipScales[index]);

	private static void FitTwoLineLabel(string cleanText, int maxWidth, List<string> target, out float outScale)
	{
		target.Clear();
		if (string.IsNullOrEmpty(cleanText))
		{
			outScale = 0.72f;
			return;
		}

		int availW = Math.Max(32, maxWidth);
		if (Hearth.Width(cleanText, 0.72f) <= availW)
		{
			target.Add(cleanText);
			outScale = 0.72f;
			return;
		}

		string fixedText = Glyphs.Fix(cleanText);
		string[]? lastSplit = null;
		float chosenScale = AdaptiveLabelScales[^1];
		for (int s = 0; s < AdaptiveLabelScales.Length; s++)
		{
			float sc = AdaptiveLabelScales[s];
			int wrapW = Math.Max(32, (int)(availW / sc));
			string wrapped = Game1.parseText(fixedText, Game1.smallFont, wrapW);
			string[] split = wrapped.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
			if (split.Length <= 2)
			{
				outScale = sc;
				for (int i = 0; i < split.Length; i++)
				{
					target.Add(split[i].Trim());
				}
				return;
			}
			lastSplit = split;
		}

		// 若仍超过两行，将第 2 行起合并以小字号完整容纳，不加省略号
		outScale = chosenScale;
		if (lastSplit != null && lastSplit.Length >= 2)
		{
			target.Add(lastSplit[0].Trim());
			target.Add(string.Join(" ", lastSplit, 1, lastSplit.Length - 1).Trim());
		}
		else
		{
			target.Add(fixedText);
		}
	}
}
