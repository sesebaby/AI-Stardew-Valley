using System;
using System.Collections.Generic;
using AISV.Core.Apps;
using AISV.Core.Fashion;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Npcs;
using AISV.Game.Persona;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 「看衣猜人」风尚小游戏与星落餐吧换装舞会入口页（Warm Hearth 手账风）：
/// 顶部常驻换装舞会状态横幅，主体提供 Intro / Quiz / Finish 三阶段交互；
/// 剪影/真身/配件条纹理严格在 <see cref="Update"/> 中离屏构建并于切题/关闭时即时释放，
/// 稳态 <see cref="Draw"/> 零 GPU RT 切换、零高频托管堆分配，适配 Steam Deck 1280×800、12 语长词与手柄焦点链。
/// </summary>
internal sealed partial class OutfitGuessPage : ShellPage, IDisposable
{
	private enum QuizPhase { Intro = 0, Quiz = 1, Finish = 2 }

	private const int MasqueradeBtnFocusId = 97010;
	private const int IntroStartFocusId = 97100;
	private const int ChoiceFocusBase = 97200;
	private const int NextBtnFocusId = 97210;
	private const int ClaimBtnFocusId = 97300;
	private const int AgainBtnFocusId = 97301;

	private const int PreviewFrameW = 112;
	private const int PreviewFrameH = 140;
	private const int AccessoryStripW = VanillaFarmerArtBuilder.AccessoryStripWidth;   // 112
	private const int AccessoryStripH = VanillaFarmerArtBuilder.AccessoryStripHeight;  // 36
	private const int PreviewTexW = VanillaFarmerArtBuilder.OutfitPreviewWidth;        // 96
	private const int PreviewTexH = VanillaFarmerArtBuilder.OutfitPreviewHeight;       // 128

	private static readonly string[] ChoiceFocusNames = { "outfit_choice_0", "outfit_choice_1", "outfit_choice_2", "outfit_choice_3" };

	private readonly Random _random = new();
	private readonly Scroller _scroll = new();
	private readonly List<OutfitQuizQuestion> _round = new(OutfitQuizRules.RoundsPerGame);
	private readonly List<ClickableComponent> _focusTargets = new(16);
	private readonly List<ClickableComponent> _focusPool = new(16);
	private int _focusPoolCursor;

	private readonly Action _masqueradeAction, _startAction, _nextAction, _claimAction, _againAction;
	private readonly Action[] _choiceActions = new Action[OutfitQuizRules.ChoicesPerQuestion];

	private IReadOnlyList<OutfitQuizCandidate> _pool = Array.Empty<OutfitQuizCandidate>();
	private Dictionary<string, string>? _aiClues, _aiRevealQuotes;
	private bool _aiCluesRequested, _aiCluesLoading;
	private MasqueradeBannerDto _banner = MasqueradeBannerDto.Empty;

	private QuizPhase _phase = QuizPhase.Intro;
	private int _index, _right, _distinctPoolCount, _localVoucher;
	private string? _picked;
	private bool _canStart, _claimedToday, _claimingReward, _enteringRunway, _claimResultOk = true;
	private string _claimResultText = "";

	// 自持预览纹理（严格仅在 Update() 构建，切题与 Closed/Dispose 即时释放）
	private Texture2D? _texSilhouette, _texReveal, _texAccessories;
	private bool _previewDirty, _closed;

	// 滚动拖拽与短暂提示条状态
	private Rectangle _bodyRect, _scrollTrackRect;
	private bool _draggingScroll, _dragOnRail, _scrollToNextPending, _focusNextPending;
	private int _dragLastY;
	private string _feedbackText = "", _shownFeedbackText = "";
	private bool _feedbackOk = true;
	private int _feedbackUntilTicks;

	// 布局与多语安全缓存（零每帧折行/测宽分配）
	private int _cachedAreaW = -1, _cachedContentW = -1;
	private bool _cachedCompact, _layoutDirty = true;
	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);

	private string _bannerPhaseTag = "", _bannerHeadline = "", _bannerVenueTag = "", _bannerStatusLine = "", _bannerLeaderLine = "", _bannerBtnLabel = "";
	private int _bannerBtnW;
	private bool _showBannerBtn;

	private string _introHeadline = "", _introPoolTag = "", _introVoucherTag = "", _introDailyTag = "", _startBtnLabel = "";
	private int _introPillsH = 34, _startBtnW = 180;
	private readonly List<string> _introDescLines = new(4), _introTierLines = new(3);

	private string _progressText = "", _sourceTagText = "", _borrowedBadgeText = "", _clueHeadingText = "", _aiLoadingBadgeText = "";
	private string _ribbonMysteryText = "", _ribbonRightText = "", _ribbonWrongText = "";
	private string _markRightText = "", _markWrongText = "", _nextBtnLabel = "";
	private int _markReserveW = 36, _nextBtnW = 160, _quizChoiceCols = 2, _clueHeadingW;
	private bool _aiLoadingBadgeInline;
	private readonly List<string> _clueLines = new(6), _revealLines = new(4), _revealQuoteLines = new(3);
	private readonly string[] _shownChoices = new string[OutfitQuizRules.ChoicesPerQuestion];

	private string _finishScoreText = "", _finishVoucherLine = "", _claimBtnLabel = "", _againBtnLabel = "";
	private int _claimBtnW = 240, _againBtnW = 160;
	private bool _finishButtonsStacked;
	private readonly List<string> _verdictLines = new(3), _earnedLines = new(3), _claimResultLines = new(4);

	public OutfitGuessPage(ShellContext ctx) : base(ctx)
	{
		_masqueradeAction = TriggerMasqueradeEnter;
		_startAction = () =>
		{
			if (!_canStart) { Game1.playSound("cancel"); return; }
			StartRound();
			Game1.playSound("bigSelect");
		};
		_nextAction = () => { AdvanceQuestion(); Game1.playSound("smallSelect"); };
		_claimAction = TriggerClaimReward;
		_againAction = () =>
		{
			RefreshPoolAndMeta();
			if (_canStart) { StartRound(); Game1.playSound("bigSelect"); }
			else { _phase = QuizPhase.Intro; ResetQuestionProbeState(clearHistory: true); DisposePreviewTextures(); _scroll.Reset(); _layoutDirty = true; Game1.playSound("cancel"); }
		};
		for (int i = 0; i < _choiceActions.Length; i++)
		{
			int idx = i;
			_choiceActions[i] = () => PickChoice(idx);
		}
		InitProbe();
		Reload();
	}

	public override string Title => Tr.Get("outfitQuiz.title", "看衣猜人");
	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;
	public override void Scroll(int direction) => _scroll.Wheel(direction);
	public override bool KeyPress(Keys key) => HandleProbeKeyPress(key) || _scroll.PageKeys(key, Math.Max(80, _bodyRect.Height - 80));

	public override void OnLeftClickHeld(int x, int y)
	{
		if (_scroll.Max <= 0) { _draggingScroll = false; _dragOnRail = false; return; }
		if (!_draggingScroll)
		{
			if (_scrollTrackRect.Width > 0 && _scrollTrackRect.Contains(x, y)) { _draggingScroll = true; _dragOnRail = true; ApplyRailDrag(y); }
			else if (_bodyRect.Contains(x, y)) { _draggingScroll = true; _dragOnRail = false; _dragLastY = y; }
			return;
		}
		if (_dragOnRail) { ApplyRailDrag(y); return; }
		int dy = _dragLastY - y;
		if (Math.Abs(dy) >= 2) { _scroll.By(dy); _dragLastY = y; }
	}

	public override void OnReleaseLeftClick(int x, int y)
	{
		_draggingScroll = false;
		_dragOnRail = false;
	}

	internal override bool OnGamepadButton(Buttons b)
	{
		if (TryOpenGamepadProbeKeyboard(b)) return true;
		if (b == Buttons.RightThumbstickDown && _scroll.Offset < _scroll.Max) { _scroll.Wheel(-1); return true; }
		if (b == Buttons.RightThumbstickUp && _scroll.Offset > 0) { _scroll.Wheel(1); return true; }
		if (b is Buttons.DPadDown or Buttons.LeftThumbstickDown)
		{
			ClickableComponent? snapped = (Host as IClickableMenu ?? Game1.activeClickableMenu)?.currentlySnappedComponent;
			bool guardOk = snapped == null || snapped.myID >= MasqueradeBtnFocusId || snapped.myID < 90000;
			bool canScroll = snapped == null || snapped.downNeighborID == -1 || (snapped.myID < 90000 && _focusTargets.Count == 0);
			if (guardOk && canScroll && _scroll.Offset < _scroll.Max)
			{
				_scroll.Wheel(-1);
				return true;
			}
		}
		else if (b is Buttons.DPadUp or Buttons.LeftThumbstickUp)
		{
			ClickableComponent? snapped = (Host as IClickableMenu ?? Game1.activeClickableMenu)?.currentlySnappedComponent;
			bool guardOk = snapped == null || snapped.myID >= MasqueradeBtnFocusId || snapped.myID < 90000;
			bool canScroll = snapped == null || snapped.upNeighborID == -1 || (snapped.myID < 90000 && _focusTargets.Count == 0);
			if (guardOk && canScroll && _scroll.Offset > 0)
			{
				_scroll.Wheel(1);
				return true;
			}
		}
		return false;
	}

	public override void Reload()
	{
		if (_closed) return;
		RefreshBanner();
		RefreshMeta();
		if (_phase == QuizPhase.Intro) RefreshPool();
		TryRequestAiClues();
		_layoutDirty = true;
	}

	public override void Update()
	{
		if (_closed || !_previewDirty || _phase != QuizPhase.Quiz) return;
		if (_index < 0 || _index >= _round.Count) { _previewDirty = false; return; }
		GraphicsDevice? gd = Game1.graphics?.GraphicsDevice;
		if (gd == null || gd.IsDisposed) return;

		_previewDirty = false;
		DisposePreviewTextures();

		OutfitQuizCandidate subject = _round[_index].Subject;
		try { _texSilhouette = Ctx.BuildOutfitQuizPreview?.Invoke(gd, subject, true); }
		catch (Exception ex) { Ctx.Log.Debug($"构建剪影预览失败：{ex.Message}"); _texSilhouette = null; }

		try { _texReveal = Ctx.BuildOutfitQuizPreview?.Invoke(gd, subject, false); }
		catch (Exception ex) { Ctx.Log.Debug($"构建真身揭晓预览失败：{ex.Message}"); _texReveal = null; }

		try
		{
			_texAccessories = Ctx.BuildOutfitAccessoryStripForCandidate?.Invoke(gd, subject)
				?? Ctx.BuildOutfitAccessoryStrip?.Invoke(gd, subject.HatId, subject.ShirtId, subject.PantsId);
		}
		catch (Exception ex) { Ctx.Log.Debug($"构建配件条纹理失败：{ex.Message}"); _texAccessories = null; }

		if (_closed) DisposePreviewTextures();
	}

	public override void Closed()
	{
		_closed = true;
		_draggingScroll = false;
		_dragOnRail = false;
		_scrollToNextPending = false;
		_focusNextPending = false;
		CloseProbeState();
		DisposePreviewTextures();
	}

	public void Dispose() => Closed();

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_focusTargets.Clear();
		_focusPoolCursor = 0;
		UpdateProbeInputFrame();
		if (_phase == QuizPhase.Quiz && _picked == null && _probeFields.Typing)
			hits.Add(area, _probeBlurAction);

		bool compact = area.Width < 700 || area.Height < 380;
		int padLeft = compact ? 10 : 22;
		int padRight = compact ? 26 : 30;
		int contentW = Math.Max(220, Math.Min(area.Width - padLeft - padRight, 900));
		EnsureLayoutCache(area.Width, contentW, compact);

		int bannerH = DrawMasqueradeBanner(b, area, contentW, compact, hits, out Rectangle bannerBtnRect);
		_bodyRect = new Rectangle(area.X, area.Y + bannerH, area.Width, Math.Max(80, area.Bottom - (area.Y + bannerH)));
		_scrollTrackRect = new Rectangle(_bodyRect.Right - 26, _bodyRect.Y + 6, 24, Math.Max(20, _bodyRect.Height - 12));

		Hearth.Paper(b, _bodyRect);
		Hearth.BeginClip(b, _bodyRect);

		int x = ComputeContentX(_bodyRect, contentW, compact);
		int y = _bodyRect.Y + (compact ? 10 : 14) - _scroll.Offset;

		if (HasFeedback()) y = DrawFeedbackBanner(b, x, y, contentW);

		if (_phase == QuizPhase.Intro) y = DrawIntro(b, x, y, contentW, compact, hits);
		else if (_phase == QuizPhase.Quiz && _index >= 0 && _index < _round.Count) y = DrawQuiz(b, x, y, contentW, compact, hits);
		else y = DrawFinish(b, x, y, contentW, compact, hits);

		Hearth.EndClip(b);
		_scroll.Finish(b, _bodyRect, y + 12);
		if (_scrollToNextPending)
		{
			_scrollToNextPending = false;
			if (_phase == QuizPhase.Quiz && _picked != null && _scroll.Max > 0)
			{
				int delta = _scroll.Max - _scroll.Offset;
				if (delta > 0) _scroll.By(delta);
			}
		}

		// 顶部舞会按钮放在焦点列表尾部，使默认焦点始终优先落在答题主体按钮上。
		if (_showBannerBtn && bannerBtnRect != Rectangle.Empty) AddFocus(MasqueradeBtnFocusId, bannerBtnRect, "outfit_ball_enter");
		RebuildFocusChain();

		if (_focusNextPending)
		{
			if (_phase != QuizPhase.Quiz || _picked == null)
			{
				_focusNextPending = false;
			}
			else if (FindFocusById(NextBtnFocusId) is ClickableComponent nextFocus)
			{
				_focusNextPending = false;
				if (Game1.options.gamepadControls && Game1.options.SnappyMenus && !Game1.lastCursorMotionWasMouse)
				{
					IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
					if (menu != null)
					{
						menu.currentlySnappedComponent = nextFocus;
						menu.snapCursorToCurrentSnappedComponent();
					}
				}
			}
		}
	}

	// ================= 顶部常驻：星落餐吧换装舞会状态横幅 =================

	private int DrawMasqueradeBanner(SpriteBatch b, Rectangle area, int contentW, bool compact, Hits hits, out Rectangle btnRect)
	{
		btnRect = Rectangle.Empty;
		int x = ComputeContentX(area, contentW, compact);
		int tagH = Hearth.LineHeight(0.70f) + 10;
		int titleLh = Hearth.LineHeight(0.84f);
		int statusLh = Hearth.LineHeight(0.72f);
		bool hasLeader = _bannerLeaderLine.Length > 0;

		int h = 10 + Math.Max(tagH, titleLh) + 6 + statusLh + (hasLeader ? statusLh + 4 : 0) + (compact && _showBannerBtn ? 42 : 0) + 10;
		h = Math.Max(compact ? 78 : 66, h);

		Rectangle bar = new(area.X, area.Y, area.Width, h);
		Color barBg = _banner.IsLive ? Hearth.AmberPale : (_banner.IsTonight ? Hearth.Honey : Hearth.HeaderTint);
		Hearth.Fill(b, bar, barBg);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 2, bar.Width, 2), _banner.IsLive ? Hearth.Amber : Hearth.Seam);

		int right = x + contentW;
		int cy = bar.Y + 10;
		bool canClick = !_enteringRunway && _banner.CanEnterRunway && Ctx.MasqueradeEnterRunway != null;

		if (!compact && _showBannerBtn && _bannerBtnW > 0)
		{
			btnRect = new Rectangle(right - _bannerBtnW, bar.Center.Y - 19, _bannerBtnW, 38);
			Hearth.PressPlate(b, btnRect, _bannerBtnLabel, primary: true, hover: canClick && Hearth.Hover(btnRect, bar), disabled: !canClick, scale: 0.76f);
			if (canClick) hits.Add(btnRect, _masqueradeAction, bar);
		}

		Color phaseFill = _banner.IsLive ? Hearth.RosePale : (_banner.IsTonight ? Hearth.Slip : Hearth.ParchmentDeep);
		Color phaseInk = _banner.IsLive ? Hearth.Berry : (_banner.IsTonight ? Hearth.Quill : Hearth.QuillSoft);
		Rectangle phaseRect = Hearth.Tag(b, new Vector2(x, cy), _bannerPhaseTag, phaseFill, phaseInk, 0.70f);

		int titleX = phaseRect.Right + 8;
		Hearth.InkBold(b, _bannerHeadline, new Vector2(titleX, cy + Math.Max(0, (phaseRect.Height - titleLh) / 2)), Hearth.Quill, 0.84f);

		if (_bannerVenueTag.Length > 0)
		{
			int vx = titleX + (int)Hearth.Width(_bannerHeadline, 0.84f) + 8;
			int maxVenueRight = (!compact && _showBannerBtn && _bannerBtnW > 0) ? right - _bannerBtnW - 10 : right;
			if (vx + Hearth.TagWidth(_bannerVenueTag, 0.68f) <= maxVenueRight)
				Hearth.Tag(b, new Vector2(vx, cy), _bannerVenueTag, Hearth.Slip, Hearth.QuillSoft, 0.68f);
		}

		cy += Math.Max(tagH, titleLh) + 6;
		Hearth.Ink(b, _bannerStatusLine, new Vector2(x, cy), _banner.IsLive ? Hearth.Quill : Hearth.QuillSoft, 0.72f);

		if (hasLeader)
		{
			cy += statusLh + 4;
			Hearth.Ink(b, _bannerLeaderLine, new Vector2(x, cy), Hearth.Bark, 0.70f);
		}

		if (compact && _showBannerBtn && _bannerBtnW > 0)
		{
			btnRect = new Rectangle(x, bar.Bottom - 44, Math.Min(_bannerBtnW, contentW), 34);
			Hearth.PressPlate(b, btnRect, _bannerBtnLabel, primary: true, hover: canClick && Hearth.Hover(btnRect, bar), disabled: !canClick, scale: 0.72f);
			if (canClick) hits.Add(btnRect, _masqueradeAction, bar);
		}

		return h;
	}

	// ================= Phase 1：Intro 开始页 =================

	private int DrawIntro(SpriteBatch b, int x, int y, int contentW, bool compact, Hits hits)
	{
		int pad = compact ? 14 : 20;
		int innerW = Math.Max(140, contentW - pad * 2);
		int headLh = Hearth.LineHeight(1.08f), descLh = Hearth.LineHeight(0.76f), tierLh = Hearth.LineHeight(0.72f);
		int tagH = Hearth.LineHeight(0.72f) + 10;

		int cardH = pad + headLh + 12 + Math.Max(1, _introDescLines.Count) * descLh + 14 + _introPillsH + 18
			+ Math.Max(1, _introTierLines.Count) * tierLh + 18 + 50 + pad;
		Rectangle card = new(x, y, contentW, cardH);

		if (card.Bottom >= _bodyRect.Y && card.Y <= _bodyRect.Bottom)
		{
			Hearth.CardSlip(b, card);
			int cx = card.X + pad, cy = card.Y + pad;

			Hearth.InkMiddle(b, _introHeadline, new Rectangle(cx, cy, innerW, headLh), Hearth.Quill, 1.08f);
			cy += headLh + 12;

			for (int i = 0; i < _introDescLines.Count; i++) { Hearth.Ink(b, _introDescLines[i], new Vector2(cx, cy), Hearth.QuillSoft, 0.76f); cy += descLh; }
			cy += 14;

			cy = DrawThreeWrappedPills(b, cx, cy, innerW, tagH,
				_introPoolTag, _canStart ? Hearth.LeafPale : Hearth.RosePale, _canStart ? Hearth.LeafDeep : Hearth.Berry,
				_introVoucherTag, Hearth.Honey, Hearth.Quill,
				_introDailyTag, _claimedToday ? Hearth.ParchmentDeep : Hearth.AmberPale, _claimedToday ? Hearth.QuillSoft : Hearth.Bark);

			cy += 8;
			Hearth.Dotted(b, cx, cy, innerW);
			cy += 10;

			for (int i = 0; i < _introTierLines.Count; i++) { Hearth.Ink(b, _introTierLines[i], new Vector2(cx, cy), Hearth.QuillPale, 0.72f); cy += tierLh; }

			int bw = Math.Min(_startBtnW, innerW);
			Rectangle btn = new(card.Center.X - bw / 2, card.Bottom - pad - 50, bw, 50);
			Hearth.PressPlate(b, btn, _startBtnLabel, primary: true, hover: _canStart && Hearth.Hover(btn, _bodyRect), disabled: !_canStart, scale: 0.86f);
			if (_canStart)
			{
				hits.Add(btn, _startAction, _bodyRect);
				AddFocus(IntroStartFocusId, btn, "outfit_intro_start", _bodyRect);
			}
		}

		return y + cardH + 12;
	}

	// ================= Phase 2：Quiz 答题页（左剪影+配件条 / 右线索卡 / 下 2×2 选项） =================

	private int DrawQuiz(SpriteBatch b, int x, int y, int contentW, bool compact, Hits hits)
	{
		OutfitQuizQuestion q = _round[_index];
		bool answered = _picked != null;
		bool answeredRight = answered && string.Equals(_picked, q.AnswerNpc, StringComparison.OrdinalIgnoreCase);

		int progLh = Hearth.LineHeight(0.76f);
		Hearth.Ink(b, _progressText, new Vector2(x + 2, y), Hearth.QuillSoft, 0.76f);
		if (!compact && contentW >= 460)
		{
			int gaugeW = Math.Min(160, contentW / 4);
			float frac = _round.Count > 0 ? (_index + (answered ? 1f : 0.25f)) / _round.Count : 0f;
			Hearth.Gauge(b, new Rectangle(x + contentW - gaugeW, y + Math.Max(2, (progLh - 10) / 2), gaugeW, 10), frac, Hearth.Leaf);
		}
		y += progLh + 8;

		bool sideBySide = contentW >= 480;
		int pad = compact ? 12 : 16;
		int innerW = Math.Max(160, contentW - pad * 2);
		int leftBlockH = PreviewFrameH + 6 + AccessoryStripH;
		int clueLh = Hearth.LineHeight(0.84f), revealLh = Hearth.LineHeight(0.74f), headingLh = Hearth.LineHeight(0.76f);
		int tagH = Hearth.LineHeight(0.70f) + 10;
		int loadingTagH = Hearth.LineHeight(0.66f) + 10;
		int rightW = sideBySide ? Math.Max(140, innerW - PreviewFrameW - 18) : innerW;
		bool showAiLoading = _aiCluesLoading && !answered && _aiLoadingBadgeText.Length > 0;

		int tagsH = ComputeTwoTagsHeight(rightW, _sourceTagText, q.IsBorrowedTrick ? _borrowedBadgeText : "", tagH);
		int headingRowH = showAiLoading ? (_aiLoadingBadgeInline ? Math.Max(headingLh, loadingTagH) : headingLh + 4 + loadingTagH) : headingLh;
		int revealBoxH = answered
			? (10 + Math.Max(1, _revealLines.Count) * revealLh + (_revealQuoteLines.Count > 0 ? 6 + _revealQuoteLines.Count * revealLh : 0) + 10)
			: 0;
		int rightBlockH = tagsH + 8 + headingRowH + 6 + Math.Max(1, _clueLines.Count) * clueLh + (answered ? 12 + revealBoxH : 0);
		int cardH = sideBySide ? pad + Math.Max(leftBlockH, rightBlockH) + pad : pad + leftBlockH + 14 + rightBlockH + pad;

		Rectangle card = new(x, y, contentW, cardH);
		if (card.Bottom >= _bodyRect.Y && card.Y <= _bodyRect.Bottom)
		{
			Hearth.CardSlip(b, card, highlight: q.IsBorrowedTrick && answered);

			int previewX = sideBySide ? card.X + pad : card.Center.X - PreviewFrameW / 2;
			int previewY = sideBySide ? card.Y + pad + Math.Max(0, (cardH - pad * 2 - leftBlockH) / 2) : card.Y + pad;
			DrawPreviewAndAccessories(b, previewX, previewY, answered, answeredRight);

			int rx = sideBySide ? previewX + PreviewFrameW + 18 : card.X + pad;
			int ry = sideBySide ? card.Y + pad : previewY + leftBlockH + 14;

			ry = DrawQuizTagsRow(b, rx, ry, rightW, tagH, q.IsBorrowedTrick) + 8;
			if (showAiLoading)
			{
				if (_aiLoadingBadgeInline)
				{
					Hearth.InkBold(b, _clueHeadingText, new Vector2(rx, ry + Math.Max(0, (headingRowH - headingLh) / 2)), Hearth.QuillSoft, 0.76f);
					Hearth.Tag(b, new Vector2(rx + _clueHeadingW + 8, ry + Math.Max(0, (headingRowH - loadingTagH) / 2)), _aiLoadingBadgeText, Hearth.AmberPale, Hearth.Bark, 0.66f);
				}
				else
				{
					Hearth.InkBold(b, _clueHeadingText, new Vector2(rx, ry), Hearth.QuillSoft, 0.76f);
					Hearth.Tag(b, new Vector2(rx, ry + headingLh + 4), _aiLoadingBadgeText, Hearth.AmberPale, Hearth.Bark, 0.66f);
				}
			}
			else
			{
				Hearth.InkBold(b, _clueHeadingText, new Vector2(rx, ry), Hearth.QuillSoft, 0.76f);
			}
			ry += headingRowH + 6;

			for (int i = 0; i < _clueLines.Count; i++) { Hearth.Ink(b, _clueLines[i], new Vector2(rx, ry), Hearth.Quill, 0.84f); ry += clueLh; }

			if (answered)
			{
				ry += 6;
				Hearth.Dotted(b, rx, ry, rightW);
				ry += 6;
				Rectangle revealBox = new(rx, ry, rightW, revealBoxH);
				Hearth.Bordered(b, revealBox, answeredRight ? Hearth.LeafPale : Hearth.AmberPale, answeredRight ? Hearth.Leaf : Hearth.Amber, 8, 2);
				int rty = revealBox.Y + 10;
				for (int i = 0; i < _revealLines.Count; i++) { Hearth.Ink(b, _revealLines[i], new Vector2(revealBox.X + 10, rty), Hearth.Quill, 0.74f); rty += revealLh; }
				if (_revealQuoteLines.Count > 0)
				{
					rty += 6;
					int quoteH = _revealQuoteLines.Count * revealLh;
					Hearth.VLine(b, revealBox.X + 10, rty + 2, Math.Max(4, quoteH - 4), answeredRight ? Hearth.Leaf : Hearth.Amber, 3);
					for (int i = 0; i < _revealQuoteLines.Count; i++)
					{
						Hearth.Ink(b, _revealQuoteLines[i], new Vector2(revealBox.X + 20, rty), Hearth.Bark, 0.74f);
						rty += revealLh;
					}
				}
			}
		}
		y += cardH + 8;

		// 向神秘人套话追问面板（位于主线索卡与 2×2 村民选项之间）
		y = DrawProbeSection(b, x, y, contentW, compact, answered, hits);

		// 2×2 村民选项网格
		int cols = _quizChoiceCols;
		int colGap = 10, rowGap = 8, ch = 60;
		int cw = (contentW - colGap * (cols - 1)) / cols;
		int choiceCount = Math.Min(q.Choices.Count, OutfitQuizRules.ChoicesPerQuestion);

		for (int i = 0; i < choiceCount; i++)
		{
			string npc = q.Choices[i];
			Rectangle r = new(x + (i % cols) * (cw + colGap), y + (i / cols) * (ch + rowGap), cw, ch);
			if (r.Bottom < _bodyRect.Y || r.Y > _bodyRect.Bottom) continue;

			bool isAnswer = string.Equals(npc, q.AnswerNpc, StringComparison.OrdinalIgnoreCase);
			bool isChosen = answered && string.Equals(npc, _picked, StringComparison.OrdinalIgnoreCase);
			bool hover = !answered && Hearth.Hover(r, _bodyRect);

			Color fill = !answered ? (hover ? Hearth.ParchmentDeep : Hearth.Slip) : isAnswer ? Hearth.LeafPale : isChosen ? Hearth.RosePale : Hearth.Slip;
			Color border = !answered ? (hover ? Hearth.Bark : Hearth.SlipEdge) : isAnswer ? Hearth.Leaf : isChosen ? Hearth.Berry : Hearth.Seam;

			Hearth.Bordered(b, r, fill, border, 12, answered && (isAnswer || isChosen) ? 3 : 2);
			Kit.Avatar(b, new Rectangle(r.X + 12, r.Y + (ch - 48) / 2, 48, 48), Ctx, npc);

			int textY = r.Center.Y - Hearth.LineHeight(0.88f) / 2;
			Hearth.InkBold(b, _shownChoices[i], new Vector2(r.X + 70, textY), Hearth.Quill, 0.88f);

			if (answered && (isAnswer || isChosen))
			{
				string mark = isAnswer ? _markRightText : _markWrongText;
				int mw = (int)Hearth.Width(mark, 0.88f);
				Hearth.InkBold(b, mark, new Vector2(r.Right - 14 - mw, textY), isAnswer ? Hearth.LeafDeep : Hearth.Berry, 0.88f);
			}

			if (!answered)
			{
				hits.Add(r, _choiceActions[i], _bodyRect);
				AddFocus(ChoiceFocusBase + i, r, ChoiceFocusNames[i], _bodyRect);
			}
		}

		y += ((choiceCount + cols - 1) / cols) * (ch + rowGap);
		if (!answered) RegisterProbeFocusTargets();

		if (answered)
		{
			y += 4;
			int bw = Math.Min(_nextBtnW, contentW);
			Rectangle nextBtn = new(x + contentW - bw, y, bw, 46);
			if (nextBtn.Bottom >= _bodyRect.Y && nextBtn.Y <= _bodyRect.Bottom)
			{
				Hearth.PressPlate(b, nextBtn, _nextBtnLabel, primary: true, hover: Hearth.Hover(nextBtn, _bodyRect), scale: 0.84f);
				hits.Add(nextBtn, _nextAction, _bodyRect);
				AddFocus(NextBtnFocusId, nextBtn, "outfit_next_btn", _bodyRect);
			}
			y += 52;
		}

		return y + 8;
	}

	private void DrawPreviewAndAccessories(SpriteBatch b, int x, int y, bool answered, bool answeredRight)
	{
		Rectangle frame = new(x, y, PreviewFrameW, PreviewFrameH);
		Hearth.Bordered(b, frame, !answered ? Hearth.ParchmentDeep : (answeredRight ? Hearth.LeafPale : Hearth.Slip),
			!answered ? Hearth.SlipEdge : (answeredRight ? Hearth.Leaf : Hearth.Berry), 10, 3);
		Hearth.Fill(b, new Rectangle(frame.X + 6, frame.Y + 3, frame.Width - 12, 3), Color.White * 0.45f);

		Texture2D? activeTex = !answered ? _texSilhouette : (_texReveal ?? _texSilhouette);
		if (activeTex is { IsDisposed: false })
			b.Draw(activeTex, new Rectangle(frame.X + (PreviewFrameW - PreviewTexW) / 2, frame.Y + 3, PreviewTexW, PreviewTexH), Color.White);
		else
			Hearth.Glyph(b, new Rectangle(frame.Center.X - 24, frame.Y + 26, 48, 62), Hearth.Bark * 0.65f, "?");

		Rectangle ribbon = new(frame.X + 4, frame.Bottom - 26, frame.Width - 8, 22);
		Hearth.FillRounded(b, ribbon, !answered ? Hearth.Bark * 0.82f : (answeredRight ? Hearth.LeafDeep : Hearth.Berry), 4);
		Hearth.InkMiddle(b, !answered ? _ribbonMysteryText : (answeredRight ? _ribbonRightText : _ribbonWrongText),
			ribbon, !answered ? Hearth.FrameInk : Color.White, 0.68f);

		Rectangle stripRect = new(x, frame.Bottom + 6, AccessoryStripW, AccessoryStripH);
		if (_texAccessories is { IsDisposed: false }) b.Draw(_texAccessories, stripRect, Color.White);
		else
		{
			for (int s = 0; s < 3; s++)
				Hearth.Bordered(b, new Rectangle(stripRect.X + 4 + s * 36, stripRect.Y + 2, 32, 32), Hearth.Parchment * 0.7f, Hearth.Seam, 4, 2);
		}
	}

	private int DrawQuizTagsRow(SpriteBatch b, int x, int y, int maxW, int tagH, bool isBorrowed)
	{
		Rectangle srcRect = Hearth.Tag(b, new Vector2(x, y), _sourceTagText, Hearth.ParchmentDeep, Hearth.QuillSoft, 0.70f);
		if (!isBorrowed || _borrowedBadgeText.Length == 0) return y + tagH;
		if (srcRect.Right + 8 + Hearth.TagWidth(_borrowedBadgeText, 0.70f) <= x + maxW)
		{
			Hearth.Tag(b, new Vector2(srcRect.Right + 8, y), _borrowedBadgeText, Hearth.AmberPale, Hearth.Bark, 0.70f);
			return y + tagH;
		}
		Hearth.Tag(b, new Vector2(x, y + tagH + 6), _borrowedBadgeText, Hearth.AmberPale, Hearth.Bark, 0.70f);
		return y + tagH * 2 + 6;
	}

	// ================= Phase 3：Finish 结算与酒账/抵用券领奖页 =================

	private int DrawFinish(SpriteBatch b, int x, int y, int contentW, bool compact, Hits hits)
	{
		int pad = compact ? 14 : 20;
		int innerW = Math.Max(160, contentW - pad * 2);
		int earnedReward = OutfitQuizRules.ComputeRewardAmount(_right, _round.Count);
		bool showClaimBtn = !_claimedToday && earnedReward > 0;

		int scoreLh = Hearth.LineHeight(1.18f), verdictLh = Hearth.LineHeight(0.82f), infoLh = Hearth.LineHeight(0.76f);
		int claimMsgH = _claimResultLines.Count > 0 ? (10 + _claimResultLines.Count * infoLh + 10) : 0;
		int infoBoxH = 12 + Math.Max(1, _earnedLines.Count) * infoLh + 8 + infoLh + (claimMsgH > 0 ? 8 + claimMsgH : 0) + 12;
		int buttonsH = showClaimBtn && _finishButtonsStacked ? 106 : 48;

		int cardH = pad + scoreLh + 10 + Math.Max(1, _verdictLines.Count) * verdictLh + 14 + infoBoxH + 16 + buttonsH + pad;
		Rectangle card = new(x, y, contentW, cardH);

		if (card.Bottom >= _bodyRect.Y && card.Y <= _bodyRect.Bottom)
		{
			Hearth.CardSlip(b, card, highlight: earnedReward > 0);
			int cx = card.X + pad, cy = card.Y + pad;

			Hearth.InkMiddle(b, _finishScoreText, new Rectangle(cx, cy, innerW, scoreLh), Hearth.Quill, 1.18f);
			cy += scoreLh + 10;

			for (int i = 0; i < _verdictLines.Count; i++) { Hearth.InkMiddle(b, _verdictLines[i], new Rectangle(cx, cy, innerW, verdictLh), Hearth.QuillSoft, 0.82f); cy += verdictLh; }
			cy += 14;

			Rectangle infoBox = new(cx, cy, innerW, infoBoxH);
			Hearth.Bordered(b, infoBox, Hearth.ParchmentDeep, Hearth.Seam, 10, 2);
			int iy = infoBox.Y + 12;
			for (int i = 0; i < _earnedLines.Count; i++) { Hearth.Ink(b, _earnedLines[i], new Vector2(infoBox.X + 12, iy), Hearth.Quill, 0.76f); iy += infoLh; }
			iy += 8;
			Hearth.InkBold(b, _finishVoucherLine, new Vector2(infoBox.X + 12, iy), Hearth.Bark, 0.76f);
			iy += infoLh;

			if (_claimResultLines.Count > 0)
			{
				iy += 8;
				Rectangle resBox = new(infoBox.X + 10, iy, infoBox.Width - 20, claimMsgH);
				Hearth.Bordered(b, resBox, _claimResultOk ? Hearth.LeafPale : Hearth.RosePale, _claimResultOk ? Hearth.Leaf : Hearth.Berry, 8, 2);
				int ry = resBox.Y + 8;
				for (int i = 0; i < _claimResultLines.Count; i++) { Hearth.Ink(b, _claimResultLines[i], new Vector2(resBox.X + 10, ry), _claimResultOk ? Hearth.LeafDeep : Hearth.Berry, 0.74f); ry += infoLh; }
			}

			int btnTopY = infoBox.Bottom + 16;
			int aw = Math.Min(_againBtnW, innerW);
			if (showClaimBtn)
			{
				int cw = Math.Min(_claimBtnW, innerW);
				bool canClaim = !_claimingReward;
				Rectangle claimBtn = _finishButtonsStacked
					? new Rectangle(card.Center.X - cw / 2, btnTopY, cw, 48)
					: new Rectangle(card.Center.X - (cw + 14 + aw) / 2, btnTopY, cw, 48);
				Rectangle againBtn = _finishButtonsStacked
					? new Rectangle(card.Center.X - aw / 2, claimBtn.Bottom + 10, aw, 48)
					: new Rectangle(claimBtn.Right + 14, btnTopY, aw, 48);

				Hearth.PressPlate(b, claimBtn, _claimBtnLabel, primary: true, hover: canClaim && Hearth.Hover(claimBtn, _bodyRect), disabled: !canClaim, scale: 0.82f);
				if (canClaim) { hits.Add(claimBtn, _claimAction, _bodyRect); AddFocus(ClaimBtnFocusId, claimBtn, "outfit_claim_btn", _bodyRect); }

				Hearth.PressPlate(b, againBtn, _againBtnLabel, primary: false, hover: Hearth.Hover(againBtn, _bodyRect), scale: 0.82f);
				hits.Add(againBtn, _againAction, _bodyRect);
				AddFocus(AgainBtnFocusId, againBtn, "outfit_again_btn", _bodyRect);
			}
			else
			{
				Rectangle againBtn = new(card.Center.X - aw / 2, btnTopY, aw, 48);
				Hearth.PressPlate(b, againBtn, _againBtnLabel, primary: true, hover: Hearth.Hover(againBtn, _bodyRect), scale: 0.84f);
				hits.Add(againBtn, _againAction, _bodyRect);
				AddFocus(AgainBtnFocusId, againBtn, "outfit_again_btn", _bodyRect);
			}
		}

		return y + cardH + 12;
	}

	private int DrawFeedbackBanner(SpriteBatch b, int x, int y, int w)
	{
		int h = Hearth.LineHeight(0.76f) + 18;
		Rectangle r = new(x, y, w, h);
		Hearth.CardSlip(b, r, fill: _feedbackOk ? Hearth.LeafPale : Hearth.RosePale);
		Hearth.InkMiddle(b, _shownFeedbackText, r, _feedbackOk ? Hearth.LeafDeep : Hearth.Berry, 0.76f);
		return y + h + 10;
	}

	// ================= 交互状态转换与领奖/登台 =================

	private void StartRound()
	{
		RefreshPoolAndMeta();
		List<OutfitQuizQuestion> built = OutfitQuizRules.BuildRound(_pool, CollectVillagerPool(), _random, _aiClues, _aiRevealQuotes);
		_round.Clear();
		_round.AddRange(built);
		_index = 0;
		_right = 0;
		_picked = null;
		_claimResultText = "";
		_claimResultOk = true;
		_claimingReward = false;
		_scrollToNextPending = false;
		_focusNextPending = false;
		ResetQuestionProbeState(clearHistory: true);
		_scroll.Reset();

		if (_round.Count == 0)
		{
			_phase = QuizPhase.Intro;
			DisposePreviewTextures();
			SetFeedback(Tr.Get("outfitQuiz.err.noQuestions", "今日穿搭题库暂时不足，请稍后再试。"), ok: false);
		}
		else
		{
			_phase = QuizPhase.Quiz;
			DisposePreviewTextures();
			_previewDirty = true;
			TryRequestAiClues();
		}
		_layoutDirty = true;
	}

	private void PickChoice(int choiceIndex)
	{
		if (_phase != QuizPhase.Quiz || _picked != null || _index < 0 || _index >= _round.Count) return;
		OutfitQuizQuestion q = _round[_index];
		if (choiceIndex < 0 || choiceIndex >= q.Choices.Count) return;

		_picked = q.Choices[choiceIndex];
		OnQuestionAnsweredProbeState();
		bool correct = string.Equals(_picked, q.AnswerNpc, StringComparison.OrdinalIgnoreCase);
		if (correct) _right++;
		Game1.playSound(correct ? "reward" : "cancel");
		_scrollToNextPending = true;
		_focusNextPending = true;
		if (_scroll.Max > 0) _scroll.By(_scroll.Max - _scroll.Offset);
		_layoutDirty = true;
	}

	private void AdvanceQuestion()
	{
		if (_phase != QuizPhase.Quiz) return;
		_index++;
		_picked = null;
		_scrollToNextPending = false;
		_focusNextPending = false;
		ResetQuestionProbeState(clearHistory: true);
		_scroll.Reset();
		DisposePreviewTextures();

		if (_index >= _round.Count) { _phase = QuizPhase.Finish; RefreshMeta(); }
		else _previewDirty = true;
		_layoutDirty = true;
	}

	private void TriggerMasqueradeEnter()
	{
		if (_probeFields.Typing) _probeFields.BlurAll();
		if (_enteringRunway || !_banner.CanEnterRunway) return;
		if (Ctx.MasqueradeEnterRunway == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("outfitQuiz.ball.unavailable", "舞会登台服务尚未就绪。"), ok: false);
			return;
		}

		_enteringRunway = true;
		_layoutDirty = true;
		Game1.playSound("bigSelect");

		try
		{
			Ctx.MasqueradeEnterRunway(reply =>
			{
				if (_closed) return;
				_enteringRunway = false;
				bool ok = reply != null && reply.Ok;
				string msg = reply != null && !string.IsNullOrWhiteSpace(reply.Message)
					? reply.Message
					: ok
						? Tr.Get("outfitQuiz.ball.entered", "已加入走秀队列（第 {{pos}} 位），快去星落餐吧舞台大放异彩吧！", ("pos", Math.Max(1, reply?.QueuePosition ?? 1)))
						: Tr.Get("outfitQuiz.ball.enterFail", "目前暂无法登台，请确认舞会正在星落餐吧进行中。");
				Game1.playSound(ok ? "reward" : "cancel");
				SetFeedback(msg, ok);
				RefreshBanner();
				_layoutDirty = true;
			});
		}
		catch (Exception ex)
		{
			_enteringRunway = false;
			Ctx.Log.Debug($"换装舞会登台回调异常：{ex.Message}");
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("outfitQuiz.ball.enterFail", "目前暂无法登台，请确认舞会正在星落餐吧进行中。"), ok: false);
			_layoutDirty = true;
		}
	}

	private void TriggerClaimReward()
	{
		int reward = OutfitQuizRules.ComputeRewardAmount(_right, _round.Count);
		if (_claimingReward || _claimedToday || reward <= 0) return;
		if (Ctx.ClaimOutfitQuizReward == null)
		{
			ApplyClaimError(Tr.Get("outfitQuiz.claim.unavailable", "酒馆赏金核销服务尚未就绪。"));
			return;
		}

		_claimingReward = true;
		_layoutDirty = true;
		Game1.playSound("smallSelect");

		try
		{
			Ctx.ClaimOutfitQuizReward(_right, reward, reply =>
			{
				if (_closed) return;
				_claimingReward = false;
				if (reply == null) { ApplyClaimError(Tr.Get("outfitQuiz.claim.failed", "领奖核销暂未成功，请稍后再试。")); return; }

				if (reply.CurrentVoucher >= 0) _localVoucher = reply.CurrentVoucher;
				else RefreshMeta();

				if (reply.Ok || reply.Duplicate) _claimedToday = true;

				string msg = FormatClaimReplyMessage(reply);
				bool success = reply.Ok && !reply.Duplicate;
				_claimResultText = msg;
				_claimResultOk = success;
				SetFeedback(msg, success);
				Game1.playSound(success ? "reward" : "cancel");
				_layoutDirty = true;
			});
		}
		catch (Exception ex)
		{
			_claimingReward = false;
			Ctx.Log.Debug($"看衣猜人领奖核销异常：{ex.Message}");
			ApplyClaimError(Tr.Get("outfitQuiz.claim.failed", "领奖核销暂未成功，请稍后再试。"));
		}
	}

	private void ApplyClaimError(string message)
	{
		_claimResultText = message;
		_claimResultOk = false;
		SetFeedback(message, ok: false);
		Game1.playSound("cancel");
		_layoutDirty = true;
	}

	private static string FormatClaimReplyMessage(QuizClaimReply reply)
	{
		if (!string.IsNullOrWhiteSpace(reply.Message)) return ShellText.Clean(reply.Message);
		if (reply.Duplicate) return Tr.Get("outfitQuiz.claim.duplicate", "今天已经领过「看衣猜人」赏金啦，明天再来挑战吧！");
		if (!reply.Ok) return Tr.Get("outfitQuiz.claim.failed", "领奖核销暂未成功，请稍后再试。");
		if (reply.PaidDownTab > 0 && reply.AddedVoucher > 0)
			return Tr.Get("outfitQuiz.claim.both", "领奖成功！已抵扣酒账 {{tab}}g，余款 {{voucher}}g 已存入酒馆抵用券（当前余额 {{total}}g）。", ("tab", reply.PaidDownTab), ("voucher", reply.AddedVoucher), ("total", reply.CurrentVoucher));
		if (reply.PaidDownTab > 0)
			return Tr.Get("outfitQuiz.claim.tabOnly", "领奖成功！已为你抵扣星落餐吧酒账 {{tab}}g。", ("tab", reply.PaidDownTab));
		if (reply.AddedVoucher > 0)
			return Tr.Get("outfitQuiz.claim.voucherOnly", "领奖成功！{{voucher}}g 已记入星落餐吧抵用券（当前余额 {{total}}g）。", ("voucher", reply.AddedVoucher), ("total", reply.CurrentVoucher));
		return Tr.Get("outfitQuiz.claim.okGeneric", "赏金已核销入账！");
	}

	// ================= 数据读取与 AI 线索预热 =================

	private void RefreshPoolAndMeta() { RefreshBanner(); RefreshMeta(); RefreshPool(); }

	private void RefreshBanner()
	{
		try { _banner = Ctx.MasqueradeBanner?.Invoke() ?? MasqueradeBannerDto.Empty; }
		catch { _banner = MasqueradeBannerDto.Empty; }
	}

	private void RefreshMeta()
	{
		try { _localVoucher = Math.Max(0, Ctx.GetLocalSaloonVoucher?.Invoke() ?? _localVoucher); } catch { }
		try { if (Ctx.HasClaimedOutfitQuizToday != null) _claimedToday = Ctx.HasClaimedOutfitQuizToday(); } catch { }
	}

	private void RefreshPool()
	{
		try { _pool = Ctx.OutfitQuizPool?.Invoke() ?? Array.Empty<OutfitQuizCandidate>(); }
		catch { _pool = Array.Empty<OutfitQuizCandidate>(); }

		HashSet<string> distinct = new(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < _pool.Count; i++)
		{
			OutfitQuizCandidate? c = _pool[i];
			if (c != null && !string.IsNullOrWhiteSpace(c.NpcName)) distinct.Add(c.NpcName.Trim());
		}
		_distinctPoolCount = distinct.Count;
		_canStart = _distinctPoolCount >= 2;
	}

	private List<string> CollectVillagerPool()
	{
		List<string> list = new(32);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		try
		{
			foreach (NPC n in Utility.getAllVillagers())
			{
				if (n != null
					&& n.IsVillager
					&& n.CanSocialize
					&& !NpcBusy.IsStandIn(n)
					&& !ChildSafety.IsChild(n.Name, n.Age)
					&& Ctx.Npcs.IsEnabled(n)
					&& seen.Add(n.Name))
				{
					list.Add(n.Name);
				}
			}
		}
		catch { }
		return list;
	}

	private void TryRequestAiClues()
	{
		if (_aiCluesRequested) return;
		bool hasBundle = Ctx.RequestOutfitQuizAiBundle != null;
		bool hasLegacy = Ctx.RequestOutfitQuizAiClues != null;
		if (!hasBundle && !hasLegacy) return;

		_aiCluesRequested = true;
		_aiCluesLoading = true;
		_layoutDirty = true;
		try
		{
			if (hasBundle)
			{
				Ctx.RequestOutfitQuizAiBundle!(entries =>
				{
					if (_closed) return;
					_aiCluesLoading = false;
					if (entries != null && entries.Count > 0)
					{
						Dictionary<string, string> clueCopy = new(StringComparer.OrdinalIgnoreCase);
						Dictionary<string, string> quoteCopy = new(StringComparer.OrdinalIgnoreCase);
						foreach (KeyValuePair<string, OutfitQuizAiEntry> kv in entries)
						{
							if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
							string key = kv.Key.Trim();
							if (!string.IsNullOrWhiteSpace(kv.Value.Clue)) clueCopy[key] = kv.Value.Clue.Trim();
							if (!string.IsNullOrWhiteSpace(kv.Value.RevealQuote)) quoteCopy[key] = kv.Value.RevealQuote.Trim();
						}
						if (clueCopy.Count > 0) _aiClues = clueCopy;
						if (quoteCopy.Count > 0) _aiRevealQuotes = quoteCopy;
						ApplyAiBundleToCurrentRound();
					}
					_layoutDirty = true;
				});
			}
			else
			{
				Ctx.RequestOutfitQuizAiClues!(clues =>
				{
					if (_closed) return;
					_aiCluesLoading = false;
					if (clues != null && clues.Count > 0)
					{
						Dictionary<string, string> copy = new(StringComparer.OrdinalIgnoreCase);
						foreach (KeyValuePair<string, string> kv in clues)
						{
							if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
								copy[kv.Key.Trim()] = kv.Value.Trim();
						}
						if (copy.Count > 0)
						{
							_aiClues = copy;
							ApplyAiBundleToCurrentRound();
						}
					}
					_layoutDirty = true;
				});
			}
		}
		catch (Exception ex)
		{
			_aiCluesLoading = false;
			_layoutDirty = true;
			Ctx.Log.Debug($"请求看衣猜人 AI 线索异常：{ex.Message}");
		}
	}

	private void ApplyAiBundleToCurrentRound()
	{
		if (_phase != QuizPhase.Quiz || _round.Count == 0) return;
		int startIdx = _picked == null ? _index : _index + 1;
		for (int i = Math.Max(0, startIdx); i < _round.Count; i++)
		{
			OutfitQuizQuestion cur = _round[i];
			string nextClue = _aiClues != null ? OutfitQuizRules.ResolveClueLine(cur.Subject, cur.IsBorrowedTrick, _aiClues) : cur.ClueLine;
			string? nextQuote = ResolveAiRevealQuote(cur.Subject.NpcName) ?? cur.RevealQuote;
			_round[i] = cur with { ClueLine = nextClue, RevealQuote = nextQuote };
		}
		if (_picked != null && _index >= 0 && _index < _round.Count)
		{
			OutfitQuizQuestion cur = _round[_index];
			if (string.IsNullOrWhiteSpace(cur.RevealQuote))
			{
				string? lateQuote = ResolveAiRevealQuote(cur.Subject.NpcName);
				if (!string.IsNullOrWhiteSpace(lateQuote)) _round[_index] = cur with { RevealQuote = lateQuote };
			}
		}
	}

	private string? ResolveAiRevealQuote(string npcName)
	{
		if (_aiRevealQuotes == null || string.IsNullOrWhiteSpace(npcName)) return null;
		return _aiRevealQuotes.TryGetValue(npcName, out string? raw) ? OutfitQuizRules.SanitizeRevealQuote(raw) : null;
	}

	// ================= 布局与多语言安全缓存（12 语长词防爆框） =================

	private void EnsureLayoutCache(int areaW, int contentW, bool compact)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (!_layoutDirty && _cachedAreaW == areaW && _cachedContentW == contentW && _cachedCompact == compact && _cachedLang == lang) return;
		_layoutDirty = false;
		_cachedAreaW = areaW;
		_cachedContentW = contentW;
		_cachedCompact = compact;
		_cachedLang = lang;

		_shownFeedbackText = _feedbackText.Length > 0 ? Hearth.Truncate(_feedbackText, Math.Max(60, contentW - 24), 0.76f) : "";
		CacheMasqueradeBanner(contentW, compact);
		CacheIntro(contentW, compact);
		CacheQuiz(contentW, compact);
		CacheFinish(contentW, compact);
	}

	private void CacheMasqueradeBanner(int contentW, bool compact)
	{
		string rawPhase = !string.IsNullOrWhiteSpace(_banner.PhaseLabel) ? ShellText.Clean(_banner.PhaseLabel)
			: _banner.IsLive ? Tr.Get("outfitQuiz.ball.liveBadge", "舞会进行中")
			: _banner.IsTonight ? Tr.Get("outfitQuiz.ball.tonightBadge", "今晚开场")
			: Tr.Get("outfitQuiz.ball.scheduleBadge", "双周周五舞会");
		_bannerPhaseTag = Hearth.Truncate(rawPhase, Math.Max(70, contentW / 3), 0.70f);

		_showBannerBtn = _banner.IsLive && _banner.CanEnterRunway && Ctx.MasqueradeEnterRunway != null;
		string rawAction = _enteringRunway ? Tr.Get("outfitQuiz.ball.enteringBtn", "登台中…")
			: !string.IsNullOrWhiteSpace(_banner.ActionLabel) ? ShellText.Clean(_banner.ActionLabel)
			: Tr.Get("outfitQuiz.ball.enterBtn", "登台走秀 PK");
		float btnScale = compact ? 0.72f : 0.76f;
		_bannerBtnLabel = rawAction;
		_bannerBtnW = _showBannerBtn
			? Math.Clamp((int)Hearth.Measure(rawAction, btnScale).X + 28, compact ? 110 : 124, compact ? contentW : Math.Max(140, contentW / 3))
			: 0;

		int rightReserve = (!compact && _showBannerBtn) ? _bannerBtnW + 12 : 0;
		int phaseW = Hearth.TagWidth(_bannerPhaseTag, 0.70f) + 8;

		string rawVenue = ShellText.Clean(_banner.VenueLabel);
		_bannerVenueTag = rawVenue.Length > 0 ? Hearth.Truncate(rawVenue, Math.Max(60, contentW / 4), 0.68f) : "";

		string rawTheme = !string.IsNullOrWhiteSpace(_banner.ThemeTitle)
			? ShellText.Clean(_banner.ThemeTitle)
			: Tr.Get("outfitQuiz.ball.defaultTitle", "星落餐吧换装舞会");
		_bannerHeadline = Hearth.Truncate(rawTheme, Math.Max(80, contentW - rightReserve - phaseW - 8), 0.84f);

		string rawStatus = _banner.IsLive || _banner.IsTonight
			? (!string.IsNullOrWhiteSpace(_banner.StatusLine) ? ShellText.Clean(_banner.StatusLine) : Tr.Get("outfitQuiz.ball.tonightFallback", "今晚 19:00 星落餐吧盛装开场，盛装出席可登台走秀 PK！"))
			: !string.IsNullOrWhiteSpace(_banner.WinnerSummary) ? ShellText.Clean(_banner.WinnerSummary)
			: !string.IsNullOrWhiteSpace(_banner.StatusLine) ? ShellText.Clean(_banner.StatusLine)
			: Tr.Get("outfitQuiz.ball.scheduleHint", "每逢双周周五 19:00 在星落餐吧开场，欢迎盛装登台走秀！");
		_bannerStatusLine = Hearth.Truncate(rawStatus, Math.Max(100, contentW - rightReserve), 0.72f);

		_bannerLeaderLine = "";
		if (_banner.IsLive && _banner.Leaderboard is { Count: > 0 } board)
		{
			string built = BuildCompactLeaderboardText(board);
			if (built.Length > 0) _bannerLeaderLine = Hearth.Truncate(built, Math.Max(100, contentW - rightReserve), 0.70f);
		}
	}

	private static string BuildCompactLeaderboardText(IReadOnlyList<MasqueradeScoreDto> board)
	{
		int take = Math.Min(3, board.Count);
		string text = Tr.Get("outfitQuiz.ball.leaderPrefix", "当前领先：");
		int added = 0;
		for (int i = 0; i < take; i++)
		{
			MasqueradeScoreDto row = board[i];
			if (row == null) continue;
			string name = string.IsNullOrWhiteSpace(row.DisplayName) ? row.ActorId : ShellText.Clean(row.DisplayName);
			if (name.Length == 0) continue;
			if (added > 0) text += " · ";
			text += $"#{(row.Rank > 0 ? row.Rank : i + 1)} {name}({row.Score})";
			added++;
		}
		return added > 0 ? text : "";
	}

	private void CacheIntro(int contentW, bool compact)
	{
		int innerW = Math.Max(140, contentW - (compact ? 28 : 40));
		_introHeadline = Hearth.Truncate(Tr.Get("outfitQuiz.intro.headline", "这身穿搭是谁的？"), innerW, 1.08f);
		_introDescLines.Clear();
		_introDescLines.AddRange(Hearth.WrapLines(Tr.Get("outfitQuiz.intro.desc", "根据暖棕剪影、实装帽饰与服饰配件条，从四位村民里猜出真身；小心隐藏其中的互借衣橱彩蛋！答对 2 题起即可领取酒账抵扣或酒馆抵用券。"), innerW, 0.76f));

		string rawPool = _canStart
			? Tr.Get("outfitQuiz.intro.poolReady", "今日题库就绪：{{count}} 位村民造型", ("count", _distinctPoolCount))
			: Tr.Get("outfitQuiz.intro.poolFew", "今日镇上换装造型还不够出题，先去逛逛或等明天吧");
		_introPoolTag = Hearth.Truncate(rawPool, innerW - 18, 0.72f);
		_introVoucherTag = Hearth.Truncate(Tr.Get("outfitQuiz.voucher.balance", "酒馆抵用券：{{gold}}g", ("gold", _localVoucher)), innerW - 18, 0.72f);
		_introDailyTag = Hearth.Truncate(
			_claimedToday ? Tr.Get("outfitQuiz.claim.doneBadge", "今日赏金已领取") : Tr.Get("outfitQuiz.claim.upToBadge", "今日最高可领 {{gold}}g", ("gold", OutfitQuizRules.MaxDailyReward)),
			innerW - 18, 0.72f);
		_introPillsH = ComputeThreePillsHeight(innerW, _introPoolTag, _introVoucherTag, _introDailyTag, Hearth.LineHeight(0.72f) + 10);

		_introTierLines.Clear();
		_introTierLines.AddRange(Hearth.WrapLines(Tr.Get("outfitQuiz.intro.tiers", "档位奖励：答对 2 题 100g · 3 题 180g · 4 题 260g · 全对 350g（每日限领 1 次，优先抵扣星落餐吧酒账，余款转存抵用券）"), innerW, 0.72f));

		_startBtnLabel = Tr.Get("outfitQuiz.btn.start", "开始一轮");
		_startBtnW = Math.Clamp((int)Hearth.Measure(_startBtnLabel, 0.86f).X + 44, 160, innerW);
	}

	private void CacheQuiz(int contentW, bool compact)
	{
		_clueLines.Clear();
		_revealLines.Clear();
		_revealQuoteLines.Clear();
		_quizChoiceCols = contentW >= 460 ? 2 : 1;

		_clueHeadingText = Tr.Get("outfitQuiz.clue.heading", "穿搭线索");
		_clueHeadingW = (int)Hearth.Width(_clueHeadingText, 0.76f);
		_ribbonMysteryText = Hearth.Truncate(Tr.Get("outfitQuiz.ribbon.mystery", "猜猜是谁？"), PreviewFrameW - 10, 0.68f);
		_ribbonRightText = Hearth.Truncate(Tr.Get("outfitQuiz.ribbon.right", "猜中啦！"), PreviewFrameW - 10, 0.68f);
		_ribbonWrongText = Hearth.Truncate(Tr.Get("outfitQuiz.ribbon.wrong", "猜偏了"), PreviewFrameW - 10, 0.68f);
		_markRightText = Tr.Get("outfitQuiz.mark.right", "对");
		_markWrongText = Tr.Get("outfitQuiz.mark.wrong", "错");
		_markReserveW = (int)MathF.Max(Hearth.Width(_markRightText, 0.88f), Hearth.Width(_markWrongText, 0.88f)) + 16;

		if (_phase != QuizPhase.Quiz || _index < 0 || _index >= _round.Count) return;

		OutfitQuizQuestion q = _round[_index];
		_progressText = Hearth.Truncate(
			Tr.Get("outfitQuiz.progress", "第 {{n}} / {{total}} 题 · 答对 {{right}}", ("n", _index + 1), ("total", _round.Count), ("right", _right)),
			Math.Max(120, contentW - (!compact && contentW >= 460 ? 176 : 0)), 0.76f);

		int innerW = Math.Max(160, contentW - (compact ? 24 : 32));
		int rightW = contentW >= 480 ? Math.Max(140, innerW - PreviewFrameW - 18) : innerW;
		_clueHeadingText = Hearth.Truncate(_clueHeadingText, rightW, 0.76f);
		_clueHeadingW = (int)Hearth.Width(_clueHeadingText, 0.76f);

		_aiLoadingBadgeText = Hearth.Truncate(Tr.Get("outfitQuiz.ai.loadingBadge", "AI 搜集线索中…"), Math.Max(80, rightW - 18), 0.66f);
		_aiLoadingBadgeInline = _clueHeadingW + 8 + Hearth.TagWidth(_aiLoadingBadgeText, 0.66f) <= rightW;

		OutfitQuizSourceKind displaySource = q.IsBorrowedTrick && q.Subject.SourceKind == OutfitQuizSourceKind.BorrowedTrick
			? OutfitQuizSourceKind.DailyWardrobe
			: q.Subject.SourceKind;
		_sourceTagText = Hearth.Truncate(OutfitQuizRules.SourceLabel(displaySource), Math.Max(80, rightW - 18), 0.70f);
		_borrowedBadgeText = q.IsBorrowedTrick ? Hearth.Truncate(Tr.Get("outfitQuiz.badge.borrowed", "互借衣橱彩蛋"), Math.Max(80, rightW - 18), 0.70f) : "";

		_clueLines.AddRange(Hearth.WrapLines(ShellText.Clean(q.ClueLine), rightW, 0.84f));
		if (_picked != null)
		{
			_revealLines.AddRange(Hearth.WrapLines(ShellText.Clean(q.RevealLine), Math.Max(100, rightW - 20), 0.74f));
			if (!string.IsNullOrWhiteSpace(q.RevealQuote))
			{
				string formattedQuote = FormatRevealQuote(q.RevealQuote);
				if (formattedQuote.Length > 0)
					_revealQuoteLines.AddRange(Hearth.WrapLines(formattedQuote, Math.Max(90, rightW - 30), 0.74f));
			}
		}

		int cw = (contentW - 10 * (_quizChoiceCols - 1)) / _quizChoiceCols;
		int maxNameW = Math.Max(48, cw - 70 - _markReserveW - 12);
		int count = Math.Min(q.Choices.Count, OutfitQuizRules.ChoicesPerQuestion);
		for (int i = 0; i < count; i++)
		{
			string npc = q.Choices[i];
			string display = Ctx.Display(npc);
			_shownChoices[i] = Hearth.Truncate(ShellText.Clean(string.IsNullOrWhiteSpace(display) ? npc : display), maxNameW, 0.88f);
		}

		_nextBtnLabel = _index + 1 < _round.Count ? Tr.Get("outfitQuiz.btn.next", "下一题") : Tr.Get("outfitQuiz.btn.result", "看结果");
		_nextBtnW = Math.Clamp((int)Hearth.Measure(_nextBtnLabel, 0.84f).X + 40, 148, contentW);

		CacheProbeSection(contentW, compact);
	}

	private static string FormatRevealQuote(string raw)
	{
		string clean = ShellText.Clean(raw).Trim();
		if (clean.Length == 0) return "";
		bool alreadyQuoted = (clean[0] == '“' || clean[0] == '"' || clean[0] == '「' || clean[0] == '『')
			&& (clean[^1] == '”' || clean[^1] == '"' || clean[^1] == '」' || clean[^1] == '』');
		return alreadyQuoted ? clean : Tr.Get("outfitQuiz.reveal.quoteFmt", "“{{quote}}”", ("quote", clean));
	}

	private void CacheFinish(int contentW, bool compact)
	{
		int innerW = Math.Max(160, contentW - (compact ? 28 : 40));
		int total = _round.Count;
		int earned = OutfitQuizRules.ComputeRewardAmount(_right, total);

		_finishScoreText = Hearth.Truncate(Tr.Get("outfitQuiz.finish.score", "本轮答对 {{right}} / {{total}} 题", ("right", _right), ("total", total)), innerW, 1.18f);
		_verdictLines.Clear();
		_verdictLines.AddRange(Hearth.WrapLines(OutfitQuizRules.Verdict(_right, total), innerW, 0.82f));

		_earnedLines.Clear();
		string earnedStr = earned > 0
			? (_claimedToday
				? Tr.Get("outfitQuiz.finish.alreadyClaimed", "本轮达成 {{gold}}g 档位（今日「看衣猜人」赏金已领取，明天可再领！）", ("gold", earned))
				: Tr.Get("outfitQuiz.finish.earned", "本轮赏金档位：{{gold}}g（优先抵扣星落餐吧酒账，余款转存抵用券）", ("gold", earned)))
			: Tr.Get("outfitQuiz.finish.noReward", "本轮未达领奖档位（答对至少 2 题可领 100g–350g 酒账抵扣 / 抵用券）");
		_earnedLines.AddRange(Hearth.WrapLines(earnedStr, Math.Max(120, innerW - 24), 0.76f));

		_finishVoucherLine = Hearth.Truncate(Tr.Get("outfitQuiz.voucher.balance", "酒馆抵用券：{{gold}}g", ("gold", _localVoucher)), Math.Max(100, innerW - 24), 0.76f);

		_claimResultLines.Clear();
		if (_claimResultText.Length > 0) _claimResultLines.AddRange(Hearth.WrapLines(_claimResultText, Math.Max(100, innerW - 44), 0.74f));

		_claimBtnLabel = _claimingReward
			? Tr.Get("outfitQuiz.btn.claiming", "核销入账中…")
			: Tr.Get("outfitQuiz.btn.claim", "领取 {{gold}}g 酒账抵扣 / 抵用券", ("gold", earned));
		_againBtnLabel = Tr.Get("outfitQuiz.btn.again", "再来一轮");

		_claimBtnW = Math.Clamp((int)Hearth.Measure(_claimBtnLabel, 0.82f).X + 36, 180, innerW);
		_againBtnW = Math.Clamp((int)Hearth.Measure(_againBtnLabel, 0.84f).X + 36, 138, innerW);
		_finishButtonsStacked = _claimBtnW + 14 + _againBtnW > innerW;
	}

	// ================= 手柄焦点链与通用小工具 =================

	private void AddFocus(int id, Rectangle bounds, string name, Rectangle? clip = null)
	{
		if (clip.HasValue && !clip.Value.Contains(bounds.Center)) return;
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count) { cc = _focusPool[_focusPoolCursor]; cc.bounds = bounds; cc.name = name; }
		else { cc = new ClickableComponent(bounds, name); _focusPool.Add(cc); }
		_focusPoolCursor++;
		cc.myID = id;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = cc.leftNeighborID = cc.rightNeighborID = -1;
		_focusTargets.Add(cc);
	}

	private void RebuildFocusChain()
	{
		if (_focusTargets.Count == 0) return;

		ClickableComponent? bannerBtn = FindFocusById(MasqueradeBtnFocusId);
		int topNeighbor = _scroll.Offset > 0 ? -1 : (bannerBtn?.myID ?? ClickableComponent.SNAP_AUTOMATIC);
		if (bannerBtn != null)
		{
			bannerBtn.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
			bannerBtn.leftNeighborID = bannerBtn.rightNeighborID = bannerBtn.downNeighborID = -1;
		}

		if (_phase == QuizPhase.Intro)
		{
			ClickableComponent? startBtn = FindFocusById(IntroStartFocusId);
			if (startBtn != null)
			{
				startBtn.upNeighborID = topNeighbor;
				if (bannerBtn != null) bannerBtn.downNeighborID = startBtn.myID;
			}
			return;
		}

		if (_phase == QuizPhase.Quiz)
		{
			RebuildQuizFocusChain(bannerBtn, topNeighbor);
			return;
		}

		ClickableComponent? claimBtn = FindFocusById(ClaimBtnFocusId);
		ClickableComponent? againBtn = FindFocusById(AgainBtnFocusId);
		if (claimBtn != null && againBtn != null)
		{
			if (_finishButtonsStacked)
			{
				claimBtn.upNeighborID = topNeighbor;
				claimBtn.downNeighborID = againBtn.myID;
				againBtn.upNeighborID = claimBtn.myID;
			}
			else
			{
				claimBtn.upNeighborID = againBtn.upNeighborID = topNeighbor;
				claimBtn.rightNeighborID = againBtn.myID;
				againBtn.leftNeighborID = claimBtn.myID;
			}
			if (bannerBtn != null) bannerBtn.downNeighborID = claimBtn.myID;
		}
		else if (againBtn != null)
		{
			againBtn.upNeighborID = topNeighbor;
			if (bannerBtn != null) bannerBtn.downNeighborID = againBtn.myID;
		}
	}

	private ClickableComponent? FindFocusById(int id)
	{
		for (int i = 0; i < _focusTargets.Count; i++) if (_focusTargets[i].myID == id) return _focusTargets[i];
		return null;
	}

	private void ApplyRailDrag(int mouseY)
	{
		if (_scroll.Max <= 0 || _scrollTrackRect.Height <= 40) return;
		float t = Math.Clamp((mouseY - (_scrollTrackRect.Y + 20)) / (float)(_scrollTrackRect.Height - 40), 0f, 1f);
		_scroll.By((int)MathF.Round(t * _scroll.Max) - _scroll.Offset);
	}

	private void SetFeedback(string message, bool ok)
	{
		_feedbackText = ShellText.Clean(message);
		_shownFeedbackText = _cachedContentW > 0 ? Hearth.Truncate(_feedbackText, Math.Max(60, _cachedContentW - 24), 0.76f) : _feedbackText;
		_feedbackOk = ok;
		_feedbackUntilTicks = Game1.ticks + 300;
	}

	private bool HasFeedback() => _feedbackText.Length > 0 && Game1.ticks <= _feedbackUntilTicks;

	private void DisposePreviewTextures()
	{
		DisposeOwnedTexture(ref _texSilhouette);
		DisposeOwnedTexture(ref _texReveal);
		DisposeOwnedTexture(ref _texAccessories);
	}

	private static void DisposeOwnedTexture(ref Texture2D? tex)
	{
		if (tex != null && !tex.IsDisposed)
		{
			try { tex.Dispose(); } catch { }
		}
		tex = null;
	}

	private static int ComputeContentX(Rectangle rect, int contentW, bool compact)
	{
		int padLeft = compact ? 10 : 22;
		int padRight = compact ? 26 : 30;
		return rect.X + (rect.Width - padLeft - padRight >= 900 ? (rect.Width - contentW) / 2 : padLeft);
	}

	private static int ComputeTwoTagsHeight(int maxW, string first, string second, int tagH)
		=> second.Length == 0 ? tagH : (Hearth.TagWidth(first, 0.70f) + 8 + Hearth.TagWidth(second, 0.70f) <= maxW ? tagH : tagH * 2 + 6);

	private static int ComputeThreePillsHeight(int maxW, string a, string b, string c, int tagH)
	{
		int rowX = Hearth.TagWidth(a, 0.72f), rows = 1;
		int wb = Hearth.TagWidth(b, 0.72f);
		if (rowX + 8 + wb > maxW) { rows++; rowX = wb; } else rowX += 8 + wb;
		if (rowX + 8 + Hearth.TagWidth(c, 0.72f) > maxW) rows++;
		return rows * tagH + (rows - 1) * 6;
	}

	private static int DrawThreeWrappedPills(
		SpriteBatch sb, int x, int y, int maxW, int tagH,
		string a, Color fillA, Color inkA,
		string b, Color fillB, Color inkB,
		string c, Color fillC, Color inkC)
	{
		int cx = x, cy = y;
		DrawWrappedPill(sb, x, maxW, tagH, ref cx, ref cy, a, fillA, inkA);
		DrawWrappedPill(sb, x, maxW, tagH, ref cx, ref cy, b, fillB, inkB);
		DrawWrappedPill(sb, x, maxW, tagH, ref cx, ref cy, c, fillC, inkC);
		return cy + tagH;
	}

	private static void DrawWrappedPill(SpriteBatch sb, int lineX, int maxW, int tagH, ref int cx, ref int cy, string text, Color fill, Color ink)
	{
		int w = Hearth.TagWidth(text, 0.72f);
		if (cx > lineX && cx + w > lineX + maxW) { cx = lineX; cy += tagH + 6; }
		Hearth.Tag(sb, new Vector2(cx, cy), text, fill, ink, 0.72f);
		cx += w + 8;
	}
}
