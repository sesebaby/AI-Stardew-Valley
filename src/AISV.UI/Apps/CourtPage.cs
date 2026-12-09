using System;
using System.Collections.Generic;
using AISV.Core.Court;
using AISV.Core.Text;
using AISV.UI.Court;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 鹈鹕镇民法庭与社区听证应用页（3 页签 Warm Hearth 手账风）：
/// Tab 0 听证案卷、Tab 1 悬案物证、Tab 2 判决与周报。
/// 严格使用 Warm Hearth 色系，稳态 Draw 零托管堆分配，适配 Steam Deck 1280x800、手机窄屏与手柄焦点链。
/// </summary>
internal sealed class CourtPage : ShellPage
{
	private const int TabFocusBase = 96000;
	private const int HeaderFocusBase = 96050;
	private const int BodyFocusBase = 96100;

	private static readonly string[] TabFocusNames = { "court_tab_0", "court_tab_1", "court_tab_2" };
	private static readonly string[] PositiveSealTokens =
	{
		"无罪", "神探", "平反",
		"Acquitted", "Detective", "Sleuth",
		"Freispruch", "Meisterdetektiv",
		"acquittement", "enquête",
		"absolución", "detective",
		"assoluzione",
		"Felmentő", "Mesterdetektív",
		"무죄", "명탐정",
		"無罪", "名探偵",
		"оправдан", "сыщик",
		"absolvição", "detetive",
		"Beraat", "Dedektif"
	};
	private static readonly List<string> SuspectFocusNames = new(16);
	private static readonly List<string> HistoryFocusNames = new(24);

	private sealed class ExhibitCache
	{
		public CourtExhibitRowDto Data = null!;
		public string ShownTitle = "";
		public string StatusTag = "";
		public string LocationTag = "";
		public readonly List<string> SummaryLines = new(4);
	}

	private sealed class SuspectCache
	{
		public string NpcId = "";
		public string DisplayName = "";
		public string ShownName = "";
		public string HintText = "";
		public readonly List<string> HintLines = new(3);
		public Action AccuseAction = null!;
	}

	private sealed class HistoryCache
	{
		public CourtHistoryRowDto Data = null!;
		public string ShownTitle = "";
		public string DayTag = "";
		public string VerdictTag = "";
		public string SealTag = "";
		public bool IsPositive;
		public readonly List<string> NoteLines = new(4);
		public Action OpenNewspaperAction = null!;
	}

	private readonly Scroller _scroll = new();
	private readonly List<ExhibitCache> _exhibits = new(8);
	private readonly List<SuspectCache> _suspects = new(8);
	private readonly List<HistoryCache> _history = new(16);

	private readonly List<ClickableComponent> _focusTargets = new(48);
	private readonly List<ClickableComponent> _focusPool = new(48);
	private int _focusPoolCursor;

	private readonly Action[] _tabActions = new Action[3];
	private readonly Action _headerAction;
	private readonly Action _openHearingAction;
	private readonly Action _openLatestNewsAction;

	private CourtOverviewDto _overview = CourtOverviewDto.Empty;
	private int _tab;
	private Rectangle _bodyRect;

	private string _feedbackText = "";
	private string _shownFeedbackText = "";
	private bool _feedbackOk = true;
	private int _feedbackUntilTicks;

	private int _cachedAreaW = -1;
	private int _cachedContentW = -1;
	private bool _cachedCompact;
	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);
	private bool _layoutDirty = true;

	private readonly string[] _shownTabs = new string[3];
	private string _shownHeaderLeft = "";
	private string _shownHeaderRight = "";
	private bool _showDesktopRight = true;
	private bool _hasHeaderBtn;
	private string _headerBtnLabel = "";
	private int _headerBtnW = 128;

	// Tab 0 caches
	private string _docketTitle = "";
	private string _hearingStatusBadge = "";
	private string _policeBadge = "";
	private string _servicePill = "";
	private readonly List<string> _summaryLines = new(4);
	private string _openHearingBtnLabel = "";
	private int _openHearingBtnW = 148;
	private string _guideTitle = "";
	private readonly List<string> _guideLines = new(6);

	// Tab 1 caches
	private string _mysteryCardTitle = "";
	private string _mysteryModeBadge = "";
	private readonly List<string> _mysteryModeLines = new(4);
	private string _exhibitSectionTitle = "";
	private string _suspectSectionTitle = "";
	private string _accuseBtnLabel = "";
	private int _accuseBtnW = 124;
	private string _emptyExhibitsTitle = "";
	private readonly List<string> _emptyExhibitsHint = new(3);

	// Tab 2 caches
	private string _latestNewsCardTitle = "";
	private string _latestNewsHeadline = "";
	private string _openNewsBtnLabel = "";
	private int _openNewsBtnW = 144;
	private string _historySectionTitle = "";
	private string _emptyHistoryTitle = "";
	private readonly List<string> _emptyHistoryHint = new(3);

	public CourtPage(ShellContext ctx, int initialTab = 0) : base(ctx)
	{
		_tab = Math.Clamp(initialTab, 0, 2);
		for (int i = 0; i < 3; i++)
		{
			int idx = i;
			_tabActions[i] = () =>
			{
				Game1.playSound("smallSelect");
				SetTab(idx);
			};
		}
		_headerAction = TriggerHeaderAction;
		_openHearingAction = TriggerOpenHearing;
		_openLatestNewsAction = TriggerOpenLatestNewspaper;
		Reload();
	}

	public override string Title => Tr.Get("apps.court", "镇民法庭");

	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;

	public void SetTab(int tab)
	{
		_tab = Math.Clamp(tab, 0, 2);
		_scroll.Reset();
		_layoutDirty = true;
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, Math.Max(80, _bodyRect.Height - 80));

	internal override bool OnGamepadButton(Buttons b)
	{
		if (b == Buttons.RightThumbstickDown && _scroll.Offset < _scroll.Max)
		{
			_scroll.Wheel(-1);
			return true;
		}
		if (b == Buttons.RightThumbstickUp && _scroll.Offset > 0)
		{
			_scroll.Wheel(1);
			return true;
		}
		if (b is Buttons.DPadDown or Buttons.LeftThumbstickDown)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if (snapped != null && snapped.myID >= TabFocusBase && snapped.myID != HeaderFocusBase && snapped.downNeighborID == -1 && _scroll.Offset < _scroll.Max)
			{
				_scroll.Wheel(-1);
				return true;
			}
		}
		else if (b is Buttons.DPadUp or Buttons.LeftThumbstickUp)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if (snapped != null && snapped.myID >= TabFocusBase && snapped.myID != HeaderFocusBase && snapped.upNeighborID == -1 && _scroll.Offset > 0)
			{
				_scroll.Wheel(1);
				return true;
			}
		}
		return false;
	}

	public override void Reload()
	{
		CourtOverviewDto ov;
		try
		{
			ov = Ctx.CourtOverview?.Invoke() ?? CourtOverviewDto.Empty;
		}
		catch (Exception)
		{
			ov = CourtOverviewDto.Empty;
		}
		_overview = ov;

		_exhibits.Clear();
		IReadOnlyList<CourtExhibitRowDto> rawEx = ov.ActiveExhibits ?? Array.Empty<CourtExhibitRowDto>();
		for (int i = 0; i < rawEx.Count; i++)
		{
			CourtExhibitRowDto ex = rawEx[i];
			if (ex == null) continue;
			string status = !ex.Collected
				? Tr.Get("court.exhibit.undiscovered", "待调查线索")
				: (ex.IsContradiction ? Tr.Get("court.exhibit.contradiction", "关键矛盾") : Tr.Get("court.exhibit.collected", "已收录物证"));
			_exhibits.Add(new ExhibitCache
			{
				Data = ex,
				ShownTitle = ex.Collected ? ShellText.Clean(ex.Title) : Tr.Get("court.exhibit.maskedTitle", "未查明线索"),
				StatusTag = status,
				LocationTag = ShellText.Clean(ex.LocationFound)
			});
		}

		_suspects.Clear();
		IReadOnlyList<string> rawSus = ov.SuspectsList ?? Array.Empty<string>();
		for (int i = 0; i < rawSus.Count; i++)
		{
			string entry = rawSus[i] ?? "";
			if (string.IsNullOrWhiteSpace(entry)) continue;
			string[] parts = entry.Split('|', 3);
			string npcId = parts[0].Trim();
			string display = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1])
				? ShellText.Clean(parts[1])
				: Ctx.Display(npcId);
			if (string.IsNullOrWhiteSpace(display))
			{
				display = npcId;
			}
			string hint = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2])
				? ShellText.Clean(parts[2])
				: Tr.Get("court.suspect.defaultHint", "目击记录显示其近期在相关地点露面，可在听证席上进一步核对不在场证明。");
			string capturedId = npcId;
			_suspects.Add(new SuspectCache
			{
				NpcId = capturedId,
				DisplayName = display,
				ShownName = display,
				HintText = hint,
				AccuseAction = () => TriggerAccuse(capturedId)
			});
		}
		EnsureNamePool(SuspectFocusNames, "court_accuse_", _suspects.Count);

		_history.Clear();
		IReadOnlyList<CourtHistoryRowDto> rawHist = ov.History ?? Array.Empty<CourtHistoryRowDto>();
		for (int i = 0; i < rawHist.Count; i++)
		{
			CourtHistoryRowDto row = rawHist[i];
			if (row == null) continue;
			CourtHistoryRowDto captured = row;
			_history.Add(new HistoryCache
			{
				Data = captured,
				ShownTitle = ShellText.Clean(captured.CaseTitle),
				DayTag = ShellText.Clean(captured.DayLabel),
				VerdictTag = ShellText.Clean(captured.VerdictTag),
				SealTag = ShellText.Clean(captured.SealTag),
				IsPositive = IsPositiveOutcome(captured),
				OpenNewspaperAction = () => OpenHistoryNewspaper(captured)
			});
		}
		EnsureNamePool(HistoryFocusNames, "court_news_", _history.Count);

		_layoutDirty = true;
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_focusTargets.Clear();
		_focusPoolCursor = 0;

		bool compact = area.Width < 720 || area.Height < 360;
		int padLeft = compact ? 10 : 22;
		int padRight = compact ? 26 : 30;
		int contentW = Math.Max(200, Math.Min(area.Width - padLeft - padRight, 940));
		EnsureLayoutCache(area.Width, contentW, compact);

		int headerH = DrawHeaderStrip(b, area, contentW, compact, hits);
		int tabBarH = compact ? 46 : 52;
		Rectangle tabBar = new(area.X, area.Y + headerH, area.Width, tabBarH);
		_bodyRect = new Rectangle(area.X, tabBar.Bottom, area.Width, Math.Max(80, area.Bottom - tabBar.Bottom));

		DrawTabBar(b, tabBar, hits, compact);
		Hearth.Paper(b, _bodyRect);

		if (_tab == 0)
		{
			DrawDocketTab(b, _bodyRect, contentW, compact, hits);
		}
		else if (_tab == 1)
		{
			DrawMysteryTab(b, _bodyRect, contentW, compact, hits);
		}
		else
		{
			DrawVerdictsTab(b, _bodyRect, contentW, compact, hits);
		}

		RebuildFocusChain();
	}

	private static int ComputeContentX(Rectangle rect, int contentW, bool compact)
	{
		int padLeft = compact ? 10 : 22;
		int padRight = compact ? 26 : 30;
		return rect.X + (rect.Width - padLeft - padRight >= 940 ? (rect.Width - contentW) / 2 : padLeft);
	}

	private int DrawHeaderStrip(SpriteBatch b, Rectangle area, int contentW, bool compact, Hits hits)
	{
		int h = compact ? 80 : 56;
		Rectangle bar = new(area.X, area.Y, area.Width, h);
		Hearth.Fill(b, bar, Hearth.HeaderTint);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 2, bar.Width, 2), Hearth.Seam);

		int x = ComputeContentX(area, contentW, compact);
		int right = x + contentW;

		if (compact)
		{
			Hearth.InkBold(b, _shownHeaderLeft, new Vector2(x, bar.Y + 6), Hearth.Quill, 0.78f);
			if (_hasHeaderBtn)
			{
				Rectangle btn = new(right - _headerBtnW, bar.Y + 36, _headerBtnW, 34);
				Hearth.PressPlate(b, btn, _headerBtnLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.72f);
				hits.Add(btn, _headerAction, bar);
				AddFocus(HeaderFocusBase, btn, "court_header_btn", bar);
			}
			Hearth.Ink(b, _shownHeaderRight, new Vector2(x, bar.Y + 40), Hearth.QuillSoft, 0.72f);
			return h;
		}

		int rightUsed = 0;
		if (_hasHeaderBtn)
		{
			Rectangle btn = new(right - _headerBtnW, bar.Center.Y - 18, _headerBtnW, 36);
			Hearth.PressPlate(b, btn, _headerBtnLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.76f);
			hits.Add(btn, _headerAction, bar);
			AddFocus(HeaderFocusBase, btn, "court_header_btn", bar);
			rightUsed = _headerBtnW + 10;
		}

		if (_showDesktopRight)
		{
			int rw = Hearth.TagWidth(_shownHeaderRight, 0.72f);
			int ry = bar.Center.Y - (Hearth.LineHeight(0.72f) + 10) / 2;
			Color rFill = _overview.PendingServiceDays > 0 ? Hearth.RosePale : Hearth.Parchment;
			Color rInk = _overview.PendingServiceDays > 0 ? Hearth.Berry : Hearth.QuillSoft;
			Hearth.Tag(b, new Vector2(right - rightUsed - rw, ry), _shownHeaderRight, rFill, rInk, 0.72f);
		}

		Color lFill = _overview.HasActiveHearing ? Hearth.RosePale : (_overview.HasActiveMystery ? Hearth.Honey : Hearth.LeafPale);
		Color lInk = _overview.HasActiveHearing ? Hearth.Berry : (_overview.HasActiveMystery ? Hearth.Quill : Hearth.LeafDeep);
		int tagH = Hearth.LineHeight(0.76f) + 10;
		Hearth.Tag(b, new Vector2(x, bar.Center.Y - tagH / 2), _shownHeaderLeft, lFill, lInk, 0.76f);
		return h;
	}

	private void DrawTabBar(SpriteBatch b, Rectangle bar, Hits hits, bool compact)
	{
		Hearth.Fill(b, bar, Hearth.ParchmentDeep);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 4, bar.Width, 4), Hearth.Bark * 0.5f);

		int pad = compact ? 8 : 16;
		int gap = compact ? 6 : 10;
		int usableW = Math.Max(180, bar.Width - pad * 2);
		int tabW = (usableW - gap * 2) / 3;
		int tabH = bar.Height - 10;
		int y = bar.Y + 5;
		float scale = compact ? 0.72f : 0.82f;

		for (int i = 0; i < 3; i++)
		{
			Rectangle tabRect = new(bar.X + pad + i * (tabW + gap), y, tabW, tabH);
			bool selected = _tab == i;
			bool hover = Hearth.Hover(tabRect, bar);
			Hearth.PaperTab(b, tabRect, _shownTabs[i], selected, hover, scale);
			hits.Add(tabRect, _tabActions[i], bar);
			AddFocus(TabFocusBase + i, tabRect, TabFocusNames[i], bar);
		}
	}

	private void DrawDocketTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		int sumLh = Hearth.LineHeight(0.76f);
		int pillH = Hearth.LineHeight(0.70f) + 12;
		int sumCardH = 14 + Math.Max(pillH, Hearth.LineHeight(0.88f)) + 10 + Math.Max(1, _summaryLines.Count) * sumLh + 12 + pillH + 14 + 40 + 14;
		Rectangle sumCard = new(x, y, contentW, sumCardH);
		if (sumCard.Bottom >= body.Y && sumCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, sumCard, highlight: _overview.HasActiveHearing);
			int cx = sumCard.X + 14;
			int cr = sumCard.Right - 14;
			int cy = sumCard.Y + 14;

			int stW = Hearth.TagWidth(_hearingStatusBadge, 0.70f);
			Color stFill = _overview.HasActiveHearing ? Hearth.RosePale : Hearth.LeafPale;
			Color stInk = _overview.HasActiveHearing ? Hearth.Berry : Hearth.LeafDeep;
			Hearth.Tag(b, new Vector2(cr - stW, cy - 2), _hearingStatusBadge, stFill, stInk, 0.70f);
			if (_policeBadge.Length > 0)
			{
				int pW = Hearth.TagWidth(_policeBadge, 0.70f);
				Hearth.Tag(b, new Vector2(cr - stW - 6 - pW, cy - 2), _policeBadge, Hearth.Honey, Hearth.Quill, 0.70f);
			}
			Hearth.InkBold(b, _docketTitle, new Vector2(cx, cy), Hearth.Quill, 0.88f);
			cy += Math.Max(pillH, Hearth.LineHeight(0.88f)) + 10;

			for (int i = 0; i < _summaryLines.Count; i++)
			{
				Hearth.Ink(b, _summaryLines[i], new Vector2(cx, cy), Hearth.QuillSoft, 0.76f);
				cy += sumLh;
			}
			cy += 10;

			Color svcFill = _overview.PendingServiceDays > 0 ? Hearth.RosePale : Hearth.ParchmentDeep;
			Color svcInk = _overview.PendingServiceDays > 0 ? Hearth.Berry : Hearth.QuillSoft;
			Hearth.Tag(b, new Vector2(cx, cy), _servicePill, svcFill, svcInk, 0.72f);

			int btnY = sumCard.Bottom - 14 - 40;
			Hearth.Dotted(b, cx, btnY - 6, sumCard.Width - 28);
			Rectangle hearBtn = new(cx, btnY, Math.Min(_openHearingBtnW, sumCard.Width - 28), 40);
			bool canHear = _overview.HasActiveHearing || Ctx.CourtOpenHearing != null || Ctx.CourtGetHearing != null;
			Hearth.PressPlate(b, hearBtn, _openHearingBtnLabel, primary: true, hover: canHear && Hearth.Hover(hearBtn, body), disabled: !canHear, scale: 0.78f);
			hits.Add(hearBtn, _openHearingAction, body);
			AddFocus(BodyFocusBase, hearBtn, "court_open_hearing", body);
		}
		y += sumCardH + 14;

		// 社区听证与劳动指南卡
		int gLh = Hearth.LineHeight(0.74f);
		int guideH = 14 + Hearth.LineHeight(0.84f) + 8 + _guideLines.Count * gLh + 14;
		Rectangle guideCard = new(x, y, contentW, guideH);
		if (guideCard.Bottom >= body.Y && guideCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, guideCard, fill: Hearth.ParchmentDeep);
			Hearth.InkBold(b, _guideTitle, new Vector2(guideCard.X + 14, guideCard.Y + 14), Hearth.Quill, 0.84f);
			int gy = guideCard.Y + 14 + Hearth.LineHeight(0.84f) + 8;
			for (int i = 0; i < _guideLines.Count; i++)
			{
				Hearth.Ink(b, _guideLines[i], new Vector2(guideCard.X + 14, gy), Hearth.QuillSoft, 0.74f);
				gy += gLh;
			}
		}
		y += guideH + 14;

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawMysteryTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		// 模式 B 状态说明卡
		int mLh = Hearth.LineHeight(0.74f);
		int modeH = 14 + Hearth.LineHeight(0.86f) + 8 + _mysteryModeLines.Count * mLh + 14;
		Rectangle modeCard = new(x, y, contentW, modeH);
		if (modeCard.Bottom >= body.Y && modeCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, modeCard, fill: Hearth.ParchmentDeep);
			int badgeW = Hearth.TagWidth(_mysteryModeBadge, 0.70f);
			bool modeOn = Ctx.Config().CourtMysteryOn;
			Hearth.Tag(b, new Vector2(modeCard.Right - 14 - badgeW, modeCard.Y + 12), _mysteryModeBadge, modeOn ? Hearth.LeafPale : Hearth.Honey, modeOn ? Hearth.LeafDeep : Hearth.Quill, 0.70f);
			Hearth.InkBold(b, _mysteryCardTitle, new Vector2(modeCard.X + 14, modeCard.Y + 14), Hearth.Quill, 0.86f);
			int my = modeCard.Y + 14 + Hearth.LineHeight(0.86f) + 8;
			for (int i = 0; i < _mysteryModeLines.Count; i++)
			{
				Hearth.Ink(b, _mysteryModeLines[i], new Vector2(modeCard.X + 14, my), Hearth.QuillSoft, 0.74f);
				my += mLh;
			}
		}
		y += modeH + 14;

		// 物证陈列区（3~5 张收集/未收集卡片）
		Hearth.InkBold(b, _exhibitSectionTitle, new Vector2(x + 2, y), Hearth.Quill, 0.84f);
		y += Hearth.LineHeight(0.84f) + 8;

		if (_exhibits.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyExhibitsTitle, _emptyExhibitsHint);
		}
		else
		{
			int sumLh = Hearth.LineHeight(0.74f);
			int pillH = Hearth.LineHeight(0.70f) + 12;
			for (int i = 0; i < _exhibits.Count; i++)
			{
				ExhibitCache ex = _exhibits[i];
				int linesH = Math.Max(1, ex.SummaryLines.Count) * sumLh;
				int cardH = 14 + Math.Max(pillH, Hearth.LineHeight(0.84f)) + 8 + linesH + (ex.LocationTag.Length > 0 ? 8 + pillH : 0) + 14;
				Rectangle card = new(x, y, contentW, cardH);

				if (card.Bottom >= body.Y && card.Y <= body.Bottom)
				{
					Color cardFill = ex.Data.Collected ? (ex.Data.IsContradiction ? Hearth.AmberPale : Hearth.Slip) : Hearth.ParchmentDeep;
					Hearth.CardSlip(b, card, fill: cardFill);
					int cx = card.X + 14;
					int cr = card.Right - 14;
					int cy = card.Y + 14;

					int stW = Hearth.TagWidth(ex.StatusTag, 0.70f);
					Color stFill = !ex.Data.Collected ? Hearth.Parchment : (ex.Data.IsContradiction ? Hearth.RosePale : Hearth.LeafPale);
					Color stInk = !ex.Data.Collected ? Hearth.QuillPale : (ex.Data.IsContradiction ? Hearth.Berry : Hearth.LeafDeep);
					Hearth.Tag(b, new Vector2(cr - stW, cy - 2), ex.StatusTag, stFill, stInk, 0.70f);
					Hearth.InkBold(b, ex.ShownTitle, new Vector2(cx, cy), ex.Data.Collected ? Hearth.Quill : Hearth.QuillSoft, 0.84f);

					cy += Math.Max(pillH, Hearth.LineHeight(0.84f)) + 8;
					for (int l = 0; l < ex.SummaryLines.Count; l++)
					{
						Hearth.Ink(b, ex.SummaryLines[l], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
						cy += sumLh;
					}
					if (ex.LocationTag.Length > 0)
					{
						cy += 8;
						Hearth.Tag(b, new Vector2(cx, cy), ex.LocationTag, Hearth.Parchment, Hearth.QuillSoft, 0.70f);
					}
				}
				y += cardH + 10;
			}
		}

		// 嫌疑人与无害暗线提示 + 指认真凶按钮
		if (_suspects.Count > 0)
		{
			y += 6;
			Hearth.InkBold(b, _suspectSectionTitle, new Vector2(x + 2, y), Hearth.Quill, 0.84f);
			y += Hearth.LineHeight(0.84f) + 8;

			int avatarSize = compact ? 48 : 54;
			int hintLh = Hearth.LineHeight(0.74f);
			for (int i = 0; i < _suspects.Count; i++)
			{
				SuspectCache s = _suspects[i];
				int textH = Hearth.LineHeight(0.86f) + 6 + Math.Max(1, s.HintLines.Count) * hintLh;
				int topH = Math.Max(avatarSize, textH);
				int cardH = 14 + topH + 12 + 38 + 14;
				Rectangle card = new(x, y, contentW, cardH);

				if (card.Bottom >= body.Y && card.Y <= body.Bottom)
				{
					Hearth.CardSlip(b, card);
					Rectangle av = new(card.X + 14, card.Y + 14, avatarSize, avatarSize);
					Kit.Avatar(b, av, Ctx, s.NpcId);

					int tx = av.Right + 14;
					int ty = card.Y + 14;
					Hearth.InkBold(b, s.ShownName, new Vector2(tx, ty), Hearth.Quill, 0.86f);
					ty += Hearth.LineHeight(0.86f) + 6;
					for (int l = 0; l < s.HintLines.Count; l++)
					{
						Hearth.Ink(b, s.HintLines[l], new Vector2(tx, ty), Hearth.QuillSoft, 0.74f);
						ty += hintLh;
					}

					int btnY = card.Bottom - 14 - 38;
					Hearth.Dotted(b, card.X + 14, btnY - 6, card.Width - 28);
					Rectangle accBtn = new(card.Right - 14 - _accuseBtnW, btnY, _accuseBtnW, 38);
					bool canAccuse = Ctx.CourtAccuse != null;
					Hearth.PressPlate(b, accBtn, _accuseBtnLabel, primary: true, hover: canAccuse && Hearth.Hover(accBtn, body), disabled: !canAccuse, scale: 0.76f);
					hits.Add(accBtn, s.AccuseAction, body);
					AddFocus(BodyFocusBase + i, accBtn, SuspectFocusNames[i], body);
				}
				y += cardH + 12;
			}
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawVerdictsTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		// 最新一期周报快捷卡
		int newsCardH = 14 + Hearth.LineHeight(0.86f) + 8 + Hearth.LineHeight(0.76f) + 14 + 38 + 14;
		Rectangle newsCard = new(x, y, contentW, newsCardH);
		if (newsCard.Bottom >= body.Y && newsCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, newsCard, highlight: _overview.LatestNewspaper != null);
			int cx = newsCard.X + 14;
			int cy = newsCard.Y + 14;
			Hearth.InkBold(b, _latestNewsCardTitle, new Vector2(cx, cy), Hearth.Quill, 0.86f);
			cy += Hearth.LineHeight(0.86f) + 8;
			Hearth.Ink(b, _latestNewsHeadline, new Vector2(cx, cy), Hearth.QuillSoft, 0.76f);

			int btnY = newsCard.Bottom - 14 - 38;
			Hearth.Dotted(b, cx, btnY - 6, newsCard.Width - 28);
			Rectangle openBtn = new(cx, btnY, Math.Min(_openNewsBtnW, newsCard.Width - 28), 38);
			bool hasNews = _overview.LatestNewspaper != null || Ctx.CourtOpenNewspaper != null || Ctx.CourtLatestNewspaper != null;
			Hearth.PressPlate(b, openBtn, _openNewsBtnLabel, primary: true, hover: hasNews && Hearth.Hover(openBtn, body), disabled: !hasNews, scale: 0.76f);
			hits.Add(openBtn, _openLatestNewsAction, body);
			AddFocus(BodyFocusBase, openBtn, "court_open_latest_news", body);
		}
		y += newsCardH + 14;

		Hearth.InkBold(b, _historySectionTitle, new Vector2(x + 2, y), Hearth.Quill, 0.84f);
		y += Hearth.LineHeight(0.84f) + 8;

		if (_history.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyHistoryTitle, _emptyHistoryHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		int noteLh = Hearth.LineHeight(0.74f);
		int pillH = Hearth.LineHeight(0.70f) + 12;
		for (int i = 0; i < _history.Count; i++)
		{
			HistoryCache h = _history[i];
			int noteH = Math.Max(1, h.NoteLines.Count) * noteLh;
			int cardH = 14 + Math.Max(pillH, Hearth.LineHeight(0.86f)) + 8 + pillH + 10 + noteH + 12 + 38 + 14;
			Rectangle card = new(x, y, contentW, cardH);

			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, card);
				int cx = card.X + 14;
				int cr = card.Right - 14;
				int cy = card.Y + 14;

				if (h.DayTag.Length > 0)
				{
					int dw = Hearth.TagWidth(h.DayTag, 0.70f);
					Hearth.Tag(b, new Vector2(cr - dw, cy - 2), h.DayTag, Hearth.ParchmentDeep, Hearth.QuillSoft, 0.70f);
				}
				Hearth.InkBold(b, h.ShownTitle, new Vector2(cx, cy), Hearth.Quill, 0.86f);
				cy += Math.Max(pillH, Hearth.LineHeight(0.86f)) + 8;

				int px = cx;
				if (h.VerdictTag.Length > 0)
				{
					Rectangle vr = Hearth.Tag(b, new Vector2(px, cy), h.VerdictTag, Hearth.Honey, Hearth.Quill, 0.70f);
					px = vr.Right + 6;
				}
				if (h.SealTag.Length > 0)
				{
					Hearth.Tag(b, new Vector2(px, cy), h.SealTag, h.IsPositive ? Hearth.LeafPale : Hearth.RosePale, h.IsPositive ? Hearth.LeafDeep : Hearth.Berry, 0.70f);
				}
				cy += pillH + 10;

				for (int l = 0; l < h.NoteLines.Count; l++)
				{
					Hearth.Ink(b, h.NoteLines[l], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
					cy += noteLh;
				}

				int btnY = card.Bottom - 14 - 38;
				Hearth.Dotted(b, cx, btnY - 6, card.Width - 28);
				Rectangle btn = new(cr - _openNewsBtnW, btnY, _openNewsBtnW, 38);
				Hearth.PressPlate(b, btn, _openNewsBtnLabel, primary: false, hover: Hearth.Hover(btn, body), scale: 0.76f);
				hits.Add(btn, h.OpenNewspaperAction, body);
				AddFocus(BodyFocusBase + 1 + i, btn, HistoryFocusNames[i], body);
			}
			y += cardH + 12;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private int DrawFeedbackBanner(SpriteBatch b, int x, int y, int w)
	{
		int h = Hearth.LineHeight(0.76f) + 18;
		Rectangle r = new(x, y, w, h);
		Hearth.CardSlip(b, r, fill: _feedbackOk ? Hearth.LeafPale : Hearth.RosePale);
		Hearth.InkMiddle(b, _shownFeedbackText, r, _feedbackOk ? Hearth.LeafDeep : Hearth.Berry, 0.76f);
		return y + h + 10;
	}

	private static int DrawEmptyState(SpriteBatch b, int x, int y, int w, string title, List<string> hintLines)
	{
		int lh = Hearth.LineHeight(0.76f);
		int h = 24 + Hearth.LineHeight(0.92f) + 10 + hintLines.Count * lh + 20;
		Rectangle card = new(x, y, w, h);
		Hearth.CardSlip(b, card, fill: Hearth.Parchment);
		Hearth.InkBold(b, title, new Vector2(card.X + 18, card.Y + 18), Hearth.Quill, 0.92f);
		int ly = card.Y + 18 + Hearth.LineHeight(0.92f) + 8;
		for (int i = 0; i < hintLines.Count; i++)
		{
			Hearth.Ink(b, hintLines[i], new Vector2(card.X + 18, ly), Hearth.QuillSoft, 0.76f);
			ly += lh;
		}
		return y + h + 12;
	}

	private void TriggerHeaderAction()
	{
		if (_overview.HasActiveHearing)
		{
			TriggerOpenHearing();
		}
		else
		{
			TriggerOpenLatestNewspaper();
		}
	}

	private void TriggerOpenHearing()
	{
		if (Ctx.CourtOpenHearing != null)
		{
			CourtActionResult res = Ctx.CourtOpenHearing();
			Game1.playSound(res.Ok ? "bigSelect" : "cancel");
			if (!string.IsNullOrWhiteSpace(res.Message))
			{
				SetFeedback(res.Message, res.Ok);
			}
			else if (!res.Ok)
			{
				SetFeedback(Tr.Get("court.hearing.unavailable", "当前暂无正在进行的社区听证会"), ok: false);
			}
			Reload();
			return;
		}
		if (Ctx.CourtGetHearing != null)
		{
			Game1.playSound("bigSelect");
			Game1.activeClickableMenu = new CourtHearingMenu(
				Ctx.CourtGetHearing,
				(arg, exId) => Ctx.CourtSubmitTurn?.Invoke(arg, exId) ?? new CourtActionResult(false, ""),
				Ctx.CourtLatestNewspaper,
				Ctx.CourtLoadNewspaperTex,
				Ctx.CourtOpenNewspaper);
			return;
		}
		Game1.playSound("cancel");
		SetFeedback(Tr.Get("court.hearing.serviceMissing", "听证法庭服务尚未就绪"), ok: false);
	}

	private void TriggerAccuse(string npcId)
	{
		if (Ctx.CourtAccuse == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("court.accuse.unavailable", "悬案指认服务尚未就绪"), ok: false);
			return;
		}
		CourtActionResult res = Ctx.CourtAccuse(npcId);
		Game1.playSound(res.Ok ? "bigSelect" : "cancel");
		SetFeedback(string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("court.accuse.ok", "已提交指认并移交听证席质证！") : Tr.Get("court.accuse.fail", "当前线索不足或无法指认"))
			: res.Message, res.Ok);
		Reload();
		if (res.OpenedNewspaper)
		{
			TriggerOpenLatestNewspaper();
		}
	}

	private void TriggerOpenLatestNewspaper()
	{
		if (Ctx.CourtOpenNewspaper != null)
		{
			Game1.playSound("bigSelect");
			Ctx.CourtOpenNewspaper();
			return;
		}
		CourtNewspaperDto? latest = _overview.LatestNewspaper ?? Ctx.CourtLatestNewspaper?.Invoke();
		if (latest != null)
		{
			Game1.playSound("bigSelect");
			Game1.activeClickableMenu = new FrontPageNewspaperMenu(latest, Ctx.CourtLoadNewspaperTex);
			return;
		}
		Game1.playSound("cancel");
		SetFeedback(Tr.Get("court.newspaper.none", "尚无可供查阅的《鹈鹕镇周报》头版"), ok: false);
	}

	private void OpenHistoryNewspaper(CourtHistoryRowDto row)
	{
		Game1.playSound("bigSelect");
		CourtNewspaperDto? latest = _overview.LatestNewspaper ?? Ctx.CourtLatestNewspaper?.Invoke();
		if (latest != null
			&& (!string.IsNullOrWhiteSpace(row.NewspaperImagePath) && string.Equals(latest.ImagePath, row.NewspaperImagePath, StringComparison.Ordinal)
				|| !string.IsNullOrWhiteSpace(row.NewspaperHeadline) && string.Equals(latest.Headline, row.NewspaperHeadline, StringComparison.Ordinal)))
		{
			Game1.activeClickableMenu = new FrontPageNewspaperMenu(latest, Ctx.CourtLoadNewspaperTex);
			return;
		}

		CourtNewspaperDto dto = new(
			CaseId: "",
			IssueTitle: string.IsNullOrWhiteSpace(row.DayLabel) ? Tr.Get("court.newspaper.archiveIssue", "《鹈鹕镇周报》往期档案") : row.DayLabel,
			Headline: string.IsNullOrWhiteSpace(row.NewspaperHeadline) ? row.CaseTitle : row.NewspaperHeadline,
			Subhead: string.IsNullOrWhiteSpace(row.VerdictTag) ? row.CaseTitle : row.CaseTitle + " · " + row.VerdictTag,
			BodyParagraph: row.SummaryNote,
			SealKindInt: 0,
			SealTag: row.SealTag,
			ImagePath: row.NewspaperImagePath);
		Game1.activeClickableMenu = new FrontPageNewspaperMenu(dto, Ctx.CourtLoadNewspaperTex);
	}

	private void SetFeedback(string message, bool ok)
	{
		_feedbackText = ShellText.Clean(message);
		_shownFeedbackText = _cachedContentW > 0
			? Hearth.Truncate(_feedbackText, Math.Max(60, _cachedContentW - 24), 0.76f)
			: _feedbackText;
		_feedbackOk = ok;
		_feedbackUntilTicks = Game1.ticks + 240;
	}

	private bool HasFeedback() => _feedbackText.Length > 0 && Game1.ticks <= _feedbackUntilTicks;

	private void EnsureLayoutCache(int areaW, int contentW, bool compact)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (!_layoutDirty && _cachedAreaW == areaW && _cachedContentW == contentW && _cachedCompact == compact && _cachedLang == lang)
		{
			return;
		}
		_layoutDirty = false;
		_cachedAreaW = areaW;
		_cachedContentW = contentW;
		_cachedCompact = compact;
		_cachedLang = lang;

		_shownFeedbackText = _feedbackText.Length > 0
			? Hearth.Truncate(_feedbackText, Math.Max(60, contentW - 24), 0.76f)
			: "";

		int tabPad = compact ? 8 : 16;
		int tabGap = compact ? 6 : 10;
		int tabW = Math.Max(48, (Math.Max(180, areaW - tabPad * 2) - tabGap * 2) / 3);
		float tabScale = compact ? 0.72f : 0.82f;
		_shownTabs[0] = Hearth.Truncate(Tr.Get("court.tab.docket", "听证案卷"), tabW - 14, tabScale);
		_shownTabs[1] = Hearth.Truncate(Tr.Get("court.tab.mystery", "悬案物证"), tabW - 14, tabScale);
		_shownTabs[2] = Hearth.Truncate(Tr.Get("court.tab.verdicts", "判决与周报"), tabW - 14, tabScale);

		string rawLeft = _overview.HasActiveHearing
			? Tr.Get("court.header.hearingLive", "社区听证开庭中")
			: (_overview.HasActiveMystery
				? Tr.Get("court.header.mysteryOpen", "镇上悬案侦查中")
				: Tr.Get("court.header.calm", "鹈鹕镇治安平稳"));
		string rawRight = _overview.PendingServiceDays > 0
			? Tr.Get("court.header.serviceDays", "社区劳动：余 {{days}} 天", ("days", _overview.PendingServiceDays))
			: Tr.Get("court.header.serviceClear", "无待履行劳动");

		_hasHeaderBtn = _overview.HasActiveHearing || _overview.LatestNewspaper != null;
		_headerBtnLabel = _overview.HasActiveHearing
			? Tr.Get("court.header.btnHearing", "前往质证")
			: Tr.Get("court.header.btnNews", "最新周报");

		if (compact)
		{
			_headerBtnW = _hasHeaderBtn ? Math.Clamp((int)Hearth.Width(_headerBtnLabel, 0.72f) + 24, 92, Math.Max(92, contentW / 2 - 8)) : 0;
			_shownHeaderLeft = Hearth.Truncate(rawLeft, Math.Max(80, contentW), 0.78f);
			_shownHeaderRight = Hearth.Truncate(rawRight, Math.Max(60, contentW - (_hasHeaderBtn ? _headerBtnW + 10 : 0)), 0.72f);
			_showDesktopRight = false;
		}
		else
		{
			_headerBtnW = _hasHeaderBtn ? Math.Clamp((int)Hearth.Width(_headerBtnLabel, 0.76f) + 26, 108, 172) : 0;
			int rightUsed = _headerBtnW > 0 ? _headerBtnW + 10 : 0;
			int rMaxW = Math.Max(60, contentW - rightUsed - 160 - 18);
			_shownHeaderRight = Hearth.Truncate(rawRight, rMaxW, 0.72f);
			int rTagW = Hearth.TagWidth(_shownHeaderRight, 0.72f);
			_showDesktopRight = contentW - rightUsed - rTagW > 140;
			if (_showDesktopRight)
			{
				rightUsed += rTagW + 10;
			}
			_shownHeaderLeft = Hearth.Truncate(rawLeft, Math.Max(80, contentW - rightUsed - 24), 0.76f);
		}

		// Tab 0 caches
		_hearingStatusBadge = _overview.HasActiveHearing
			? Tr.Get("court.docket.active", "待质证开庭")
			: Tr.Get("court.docket.idle", "休庭待命");
		_policeBadge = _overview.PoliceCompatActive ? Tr.Get("court.docket.policeCompat", "治安模组协同") : "";
		int badgeReserve = Hearth.TagWidth(_hearingStatusBadge, 0.70f) + (_policeBadge.Length > 0 ? Hearth.TagWidth(_policeBadge, 0.70f) + 12 : 0) + 12;
		_docketTitle = Hearth.Truncate(Tr.Get("court.docket.title", "社区听证与违规案卷"), Math.Max(80, contentW - 28 - badgeReserve), 0.88f);

		_summaryLines.Clear();
		string banner = string.IsNullOrWhiteSpace(_overview.SummaryBanner)
			? Tr.Get("court.docket.defaultSummary", "当广场或镇内发生纠纷与违规事件时，镇长与治安人员会召集公开听证，你可以当庭呈交物证反驳证言。")
			: ShellText.Clean(_overview.SummaryBanner);
		_summaryLines.AddRange(Hearth.WrapLines(banner, Math.Max(120, contentW - 28), 0.76f));

		_servicePill = _overview.PendingServiceDays > 0
			? Tr.Get("court.docket.servicePending", "待履行社区劳动：剩余 {{days}} 天（清扫广场 / 清理杂草抵扣）", ("days", _overview.PendingServiceDays))
			: Tr.Get("court.docket.serviceNone", "当前无待履行社区劳动记录");
		_servicePill = Hearth.Truncate(_servicePill, Math.Max(80, contentW - 36), 0.72f);

		_openHearingBtnLabel = Tr.Get("court.docket.openHearing", "前往开庭质证");
		_openHearingBtnW = Math.Clamp((int)Hearth.Width(_openHearingBtnLabel, 0.78f) + 32, 138, 210);

		_guideTitle = Hearth.Truncate(Tr.Get("court.docket.guideTitle", "听证质证与社区裁决规则"), contentW - 28, 0.84f);
		_guideLines.Clear();
		_guideLines.AddRange(Hearth.WrapLines(
			Tr.Get("court.docket.guideBody", "1. 听证开庭时，顶部羊皮纸卷轴会展示证人当庭证言，选中相悖物证并发言可划除谎言并动摇对方心防。\n2. 裁决结果分为无罪平反、罚金和解或社区劳动（前往广场清理杂草或杂物即可每日消减刑期）。"),
			Math.Max(120, contentW - 28), 0.74f));

		// Tab 1 caches
		bool mysteryOn = Ctx.Config().CourtMysteryOn;
		_mysteryModeBadge = mysteryOn ? Tr.Get("court.mystery.modeOn", "悬案模式已开启") : Tr.Get("court.mystery.modeOff", "悬案模式未开启");
		_mysteryCardTitle = Hearth.Truncate(
			_overview.HasActiveMystery && !string.IsNullOrWhiteSpace(_overview.ActiveMysteryTitle)
				? ShellText.Clean(_overview.ActiveMysteryTitle)
				: Tr.Get("court.mystery.cardTitle", "鹈鹕镇悬案物证板"),
			Math.Max(80, contentW - 28 - Hearth.TagWidth(_mysteryModeBadge, 0.70f) - 12), 0.86f);
		_mysteryModeLines.Clear();
		string mysteryExplain = mysteryOn
			? Tr.Get("court.mystery.activeNote", "在全镇各处查访并收集 3~5 件关键物证，随后对比嫌疑人的无害私密行踪线索并指认真凶！")
			: Tr.Get("court.mystery.offNote", "当前未开启「小镇悬案物证调查」（模式 B）。可在设置 -> 社区听证与悬案中随时启用。");
		_mysteryModeLines.AddRange(Hearth.WrapLines(mysteryExplain, Math.Max(120, contentW - 28), 0.74f));

		_exhibitSectionTitle = Hearth.Truncate(Tr.Get("court.mystery.exhibitsTitle", "案发现场物证清单"), contentW, 0.84f);
		for (int i = 0; i < _exhibits.Count; i++)
		{
			ExhibitCache ex = _exhibits[i];
			int stW = Hearth.TagWidth(ex.StatusTag, 0.70f);
			string baseTitle = ex.Data.Collected ? ShellText.Clean(ex.Data.Title) : Tr.Get("court.exhibit.maskedTitle", "未查明线索");
			ex.ShownTitle = Hearth.Truncate(baseTitle, Math.Max(60, contentW - 28 - stW - 12), 0.84f);
			ex.SummaryLines.Clear();
			string desc = ex.Data.Collected
				? ShellText.Clean(ex.Data.Summary)
				: Tr.Get("court.exhibit.undiscoveredHint", "尚未取得该物证，请留意下方提示地点前去实地调查。");
			ex.SummaryLines.AddRange(Hearth.WrapLines(desc, Math.Max(120, contentW - 28), 0.74f));
		}

		_suspectSectionTitle = Hearth.Truncate(Tr.Get("court.mystery.suspectsTitle", "涉案人员与行踪排查"), contentW, 0.84f);
		_accuseBtnLabel = _overview.HasActiveHearing
			? Tr.Get("court.mystery.btnSubmitCross", "提交质证")
			: Tr.Get("court.mystery.btnAccuse", "指认真凶");
		_accuseBtnW = Math.Clamp((int)Hearth.Width(_accuseBtnLabel, 0.76f) + 32, 118, 178);

		int avSize = compact ? 48 : 54;
		int suspectTextW = Math.Max(100, contentW - 28 - avSize - 14);
		for (int i = 0; i < _suspects.Count; i++)
		{
			SuspectCache s = _suspects[i];
			s.ShownName = Hearth.Truncate(s.DisplayName, suspectTextW, 0.86f);
			s.HintLines.Clear();
			s.HintLines.AddRange(Hearth.WrapLines(s.HintText, suspectTextW, 0.74f));
		}

		_emptyExhibitsTitle = Hearth.Truncate(Tr.Get("court.mystery.emptyTitle", "暂未立案的小镇悬案"), contentW - 36, 0.92f);
		_emptyExhibitsHint.Clear();
		_emptyExhibitsHint.AddRange(Hearth.WrapLines(
			Tr.Get("court.mystery.emptyHint", "开启「小镇悬案物证调查」后，全镇会在恰当时机出现离奇失窃或误会案件与 3~5 件可搜集物证。"),
			Math.Max(120, contentW - 36), 0.76f));

		// Tab 2 caches
		_latestNewsCardTitle = Hearth.Truncate(Tr.Get("court.verdicts.latestTitle", "最新一期《鹈鹕镇周报》头版"), contentW - 28, 0.86f);
		_latestNewsHeadline = _overview.LatestNewspaper != null && !string.IsNullOrWhiteSpace(_overview.LatestNewspaper.Headline)
			? Hearth.Truncate(ShellText.Clean(_overview.LatestNewspaper.Headline), contentW - 28, 0.76f)
			: Hearth.Truncate(Tr.Get("court.verdicts.noLatestNews", "待本次听证或悬案结案后自动加印头版特刊"), contentW - 28, 0.76f);
		_openNewsBtnLabel = Tr.Get("court.verdicts.openNews", "查看周报头版");
		_openNewsBtnW = Math.Clamp((int)Hearth.Width(_openNewsBtnLabel, 0.76f) + 30, 134, 198);

		_historySectionTitle = Hearth.Truncate(Tr.Get("court.verdicts.historyTitle", "历史裁决与归档卷宗"), contentW, 0.84f);
		for (int i = 0; i < _history.Count; i++)
		{
			HistoryCache h = _history[i];
			int dw = h.DayTag.Length > 0 ? Hearth.TagWidth(h.DayTag, 0.70f) + 12 : 0;
			h.ShownTitle = Hearth.Truncate(ShellText.Clean(h.Data.CaseTitle), Math.Max(70, contentW - 28 - dw), 0.86f);
			h.NoteLines.Clear();
			string note = string.IsNullOrWhiteSpace(h.Data.SummaryNote)
				? Tr.Get("court.verdicts.noteFallback", "已按程序归档该次裁决结果与小镇舆情纪要。")
				: ShellText.Clean(h.Data.SummaryNote);
			h.NoteLines.AddRange(Hearth.WrapLines(note, Math.Max(120, contentW - 28), 0.74f));
		}

		_emptyHistoryTitle = Hearth.Truncate(Tr.Get("court.verdicts.emptyTitle", "尚无历史裁决档案"), contentW - 36, 0.92f);
		_emptyHistoryHint.Clear();
		_emptyHistoryHint.AddRange(Hearth.WrapLines(
			Tr.Get("court.verdicts.emptyHint", "每次社区听证或悬案宣判结案后，裁决明账与复古《鹈鹕镇周报》头版均会留档在此。"),
			Math.Max(120, contentW - 36), 0.76f));
	}

	private static bool IsPositiveOutcome(CourtHistoryRowDto row)
	{
		string seal = row.SealTag ?? "";
		string verdict = row.VerdictTag ?? "";
		if (string.Equals(seal, Tr.Get("court.seal.acquitted", "无罪橄榄花环"), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(seal, Tr.Get("court.seal.detective", "神探破案勋章"), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(verdict, Tr.Get("court.verdict.acquitted", "当庭无罪"), StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		for (int i = 0; i < PositiveSealTokens.Length; i++)
		{
			string tok = PositiveSealTokens[i];
			if (seal.Contains(tok, StringComparison.OrdinalIgnoreCase)
				|| verdict.Contains(tok, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static void EnsureNamePool(List<string> pool, string prefix, int count)
	{
		while (pool.Count < count)
		{
			pool.Add(prefix + pool.Count);
		}
	}

	private void AddFocus(int id, Rectangle bounds, string name, Rectangle? clip = null)
	{
		if (clip.HasValue && !clip.Value.Contains(bounds.Center))
		{
			return;
		}
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count)
		{
			cc = _focusPool[_focusPoolCursor];
			cc.bounds = bounds;
			cc.name = name;
		}
		else
		{
			cc = new ClickableComponent(bounds, name);
			_focusPool.Add(cc);
		}
		_focusPoolCursor++;
		cc.myID = id;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		_focusTargets.Add(cc);
	}

	private void RebuildFocusChain()
	{
		int count = _focusTargets.Count;
		bool hasBodyFocus = false;
		for (int i = 0; i < count; i++)
		{
			if (_focusTargets[i].myID >= BodyFocusBase)
			{
				hasBodyFocus = true;
				break;
			}
		}

		for (int i = 0; i < count; i++)
		{
			ClickableComponent a = _focusTargets[i];
			int ax = a.bounds.Center.X;
			int ay = a.bounds.Center.Y;
			bool blockHeaderSnapWhileScrolled = _scroll.Offset > 0
				&& (a.myID >= BodyFocusBase || (!hasBodyFocus && a.myID >= TabFocusBase && a.myID < HeaderFocusBase));
			int bestLeft = -1, bestRight = -1;
			int bestUp = blockHeaderSnapWhileScrolled ? -1 : ClickableComponent.SNAP_AUTOMATIC;
			int bestDown = -1;
			int bestLeftScore = int.MaxValue, bestRightScore = int.MaxValue, bestUpScore = int.MaxValue, bestDownScore = int.MaxValue;
			for (int j = 0; j < count; j++)
			{
				if (i == j)
				{
					continue;
				}
				ClickableComponent b = _focusTargets[j];
				int dx = b.bounds.Center.X - ax;
				int dy = b.bounds.Center.Y - ay;
				int adx = Math.Abs(dx);
				int ady = Math.Abs(dy);
				bool overlapY = b.bounds.Top < a.bounds.Bottom && b.bounds.Bottom > a.bounds.Top;
				bool overlapX = b.bounds.Left < a.bounds.Right && b.bounds.Right > a.bounds.Left;

				if (dx < -4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestLeftScore) { bestLeftScore = score; bestLeft = b.myID; }
				}
				if (dx > 4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestRightScore) { bestRightScore = score; bestRight = b.myID; }
				}
				if (dy < -4 && (overlapX || ady >= adx / 2))
				{
					if (blockHeaderSnapWhileScrolled && (a.myID < BodyFocusBase || b.myID < BodyFocusBase))
					{
						continue;
					}
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestUpScore) { bestUpScore = score; bestUp = b.myID; }
				}
				if (dy > 4 && (overlapX || ady >= adx / 2))
				{
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestDownScore) { bestDownScore = score; bestDown = b.myID; }
				}
			}
			a.leftNeighborID = bestLeft;
			a.rightNeighborID = bestRight;
			a.upNeighborID = bestUp;
			a.downNeighborID = bestDown;
		}
	}
}
