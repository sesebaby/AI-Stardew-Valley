using System;
using System.Collections.Generic;
using AISV.Core.Election;
using AISV.Core.Text;
using AISV.UI.Election;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 镇长竞选与市政议会应用页（3 页签 Warm Hearth 手账风）：
/// Tab 0 竞选辩论、Tab 1 市政议会、Tab 2 民意开票。
/// 严格使用 Warm Hearth 色系，稳态 Draw 零托管堆分配，适配 Steam Deck 1280x800、手机窄屏与手柄焦点链。
/// </summary>
internal sealed class ElectionPage : ShellPage
{
	private const int TabFocusBase = 95000;
	private const int HeaderFocusBase = 95050;
	private const int BodyFocusBase = 95100;

	private static readonly Color ChalkboardSlate = new Color(38, 48, 42);
	private static readonly Color ChalkboardInner = new Color(46, 58, 50);
	private static readonly Color ChalkWhite = new Color(246, 242, 228);
	private static readonly Color ChalkMuted = new Color(204, 212, 194);
	private static readonly Color ChalkGold = new Color(255, 224, 134);

	private static readonly string[] TabFocusNames = { "elec_tab_0", "elec_tab_1", "elec_tab_2" };
	private static readonly List<string> PolicyFocusNames = new List<string>(16);

	private sealed class CandidateCache
	{
		public ElectionCandidateRowDto Data = null!;
		public string Name = "";
		public string ShownName = "";
		public string Initial = "?";
		public string SupportTag = "";
		public string BuffTag = "";
		public string StatusTag = "";
		public readonly List<string> PlatformLines = new List<string>(4);
	}

	private sealed class PolicyCache
	{
		public ElectionPolicyRowDto Data = null!;
		public string Title = "";
		public string ShownTitle = "";
		public string CostTag = "";
		public string StatusTag = "";
		public readonly List<string> EffectLines = new List<string>(4);
		public Action EnactAction = null!;
	}

	private sealed class TallyCandidateCache
	{
		public string Name = "";
		public string VoteLabel = "";
		public bool IsWinner;
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly List<CandidateCache> _candidates = new List<CandidateCache>(8);
	private readonly List<PolicyCache> _policies = new List<PolicyCache>(8);
	private readonly List<TallyCandidateCache> _tallyRows = new List<TallyCandidateCache>(8);
	private readonly List<string> _tallyVoterLines = new List<string>(16);
	private readonly List<List<string>> _debateNotesWrapped = new List<List<string>>(12);

	private readonly List<ClickableComponent> _focusTargets = new List<ClickableComponent>(48);
	private readonly List<ClickableComponent> _focusPool = new List<ClickableComponent>(48);
	private int _focusPoolCursor;

	private readonly Action[] _tabActions = new Action[3];
	private readonly Action _headerAction;
	private readonly Action _registerAction;
	private readonly Action _startDebateAction;
	private readonly Action _openBallotAction;

	private ElectionOverviewDto _overview = ElectionOverviewDto.Empty;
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
	private string _shownHeaderMayor = "";
	private bool _showDesktopMayor = true;
	private bool _hasHeaderBtn;
	private string _headerBtnLabel = "";
	private int _headerBtnW = 120;

	private string _campaignCardTitle = "";
	private string _shownMayorLabel = "";
	private string _shownBuffTitle = "";
	private readonly List<string> _activeBuffLines = new List<string>(3);
	private string _shownCountdown = "";
	private string _registerBtnLabel = "";
	private int _registerBtnW = 120;
	private string _startDebateBtnLabel = "";
	private int _startDebateBtnW = 120;
	private string _rosterSectionTitle = "";

	private string _councilModeTitle = "";
	private string _councilModeBadge = "";
	private string _brokenPromiseTag = "";
	private readonly List<string> _councilModeLines = new List<string>(3);
	private string _protestTitle = "";
	private readonly List<string> _protestLines = new List<string>(3);
	private string _enactBtnLabel = "";
	private int _enactBtnW = 112;

	private string _buffInspectorTitle = "";
	private string _openBallotBtnLabel = "";
	private int _openBallotBtnW = 150;
	private string _tallyBoardTitle = "";
	private string _tallyWinnerLine = "";
	private string _debateNotesTitle = "";

	private string _emptyCandTitle = "";
	private readonly List<string> _emptyCandHint = new List<string>(3);
	private string _emptyPolicyTitle = "";
	private readonly List<string> _emptyPolicyHint = new List<string>(3);
	private string _emptyTallyTitle = "";
	private readonly List<string> _emptyTallyHint = new List<string>(3);

	public ElectionPage(ShellContext ctx, int initialTab = 0) : base(ctx)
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
		_registerAction = TriggerRegister;
		_startDebateAction = TriggerStartDebate;
		_openBallotAction = TriggerOpenBallot;
		Reload();
	}

	public override string Title => Tr.Get("apps.election", "镇长竞选");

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
		ElectionOverviewDto ov;
		try
		{
			ov = Ctx.ElectionOverview?.Invoke() ?? ElectionOverviewDto.Empty;
		}
		catch (Exception)
		{
			ov = ElectionOverviewDto.Empty;
		}
		_overview = ov;

		_candidates.Clear();
		IReadOnlyList<ElectionCandidateRowDto> rawCands = ov.Candidates ?? Array.Empty<ElectionCandidateRowDto>();
		for (int i = 0; i < rawCands.Count; i++)
		{
			ElectionCandidateRowDto c = rawCands[i];
			if (c == null) continue;
			string name = string.IsNullOrWhiteSpace(c.Name) ? ShellText.Clean(c.Id) : ShellText.Clean(c.Name);
			string status = c.IsWinner
				? Tr.Get("election.cand.winner", "胜选")
				: !c.IsUnlocked
					? Tr.Get("election.cand.locked", "未解锁")
					: c.IsIncumbent
						? Tr.Get("election.cand.incumbent", "现任")
						: c.IsPlayer
							? Tr.Get("election.cand.player", "我方")
							: "";
			_candidates.Add(new CandidateCache
			{
				Data = c,
				Name = name,
				ShownName = name,
				Initial = name.Length > 0 ? name.Substring(0, 1) : "?",
				SupportTag = Tr.Get("election.cand.support", "支持率 {{p}}%", ("p", Math.Clamp(c.SupportPct, 0, 100))),
				BuffTag = string.IsNullOrWhiteSpace(c.BuffFocusTag) ? "" : ShellText.Clean(c.BuffFocusTag),
				StatusTag = status
			});
		}

		_policies.Clear();
		IReadOnlyList<ElectionPolicyRowDto> rawPolicies = ov.Policies ?? Array.Empty<ElectionPolicyRowDto>();
		for (int i = 0; i < rawPolicies.Count; i++)
		{
			ElectionPolicyRowDto p = rawPolicies[i];
			if (p == null) continue;
			int kindInt = p.KindInt;
			string status = !string.IsNullOrWhiteSpace(p.StatusTag)
				? ShellText.Clean(p.StatusTag)
				: (p.IsEnacted ? Tr.Get("election.policy.enacted", "已生效") : Tr.Get("election.policy.open", "待表决"));
			_policies.Add(new PolicyCache
			{
				Data = p,
				Title = ShellText.Clean(p.Title),
				ShownTitle = ShellText.Clean(p.Title),
				CostTag = string.IsNullOrWhiteSpace(p.CostLabel) ? Tr.Get("election.policy.free", "市政拨款") : ShellText.Clean(p.CostLabel),
				StatusTag = status,
				EnactAction = () => EnactPolicy(kindInt)
			});
		}
		EnsurePolicyFocusNames(_policies.Count);

		_tallyRows.Clear();
		if (ov.LastTally != null && ov.LastTally.Candidates != null)
		{
			Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			IReadOnlyList<ElectionBallotTokenDto> tokens = ov.LastTally.BallotTokens ?? Array.Empty<ElectionBallotTokenDto>();
			for (int i = 0; i < tokens.Count; i++)
			{
				ElectionBallotTokenDto t = tokens[i];
				if (t == null || string.IsNullOrWhiteSpace(t.CandidateId)) continue;
				counts[t.CandidateId] = counts.GetValueOrDefault(t.CandidateId) + Math.Max(1, t.WeightScore);
			}
			for (int i = 0; i < ov.LastTally.Candidates.Count; i++)
			{
				ElectionCandidateRowDto c = ov.LastTally.Candidates[i];
				if (c == null) continue;
				int votes = counts.TryGetValue(c.Id, out int v) ? v : c.SupportPct;
				_tallyRows.Add(new TallyCandidateCache
				{
					Name = ShellText.Clean(c.Name),
					VoteLabel = Tr.Get("election.ballot.voteCount", "{{n}} 票", ("n", votes)),
					IsWinner = string.Equals(c.Id, ov.LastTally.WinnerId, StringComparison.OrdinalIgnoreCase)
				});
			}
		}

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
		Rectangle tabBar = new Rectangle(area.X, area.Y + headerH, area.Width, tabBarH);
		_bodyRect = new Rectangle(area.X, tabBar.Bottom, area.Width, Math.Max(80, area.Bottom - tabBar.Bottom));

		DrawTabBar(b, tabBar, hits, compact);
		Hearth.Paper(b, _bodyRect);

		if (_tab == 0)
		{
			DrawCampaignTab(b, _bodyRect, contentW, compact, hits);
		}
		else if (_tab == 1)
		{
			DrawCouncilTab(b, _bodyRect, contentW, compact, hits);
		}
		else
		{
			DrawTallyTab(b, _bodyRect, contentW, compact, hits);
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
		Rectangle bar = new Rectangle(area.X, area.Y, area.Width, h);
		Hearth.Fill(b, bar, Hearth.HeaderTint);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 2, bar.Width, 2), Hearth.Seam);

		int x = ComputeContentX(area, contentW, compact);
		int right = x + contentW;

		if (compact)
		{
			Hearth.InkBold(b, _shownHeaderLeft, new Vector2(x, bar.Y + 6), Hearth.Quill, 0.78f);
			if (_hasHeaderBtn)
			{
				int bw = _headerBtnW;
				Rectangle btn = new Rectangle(right - bw, bar.Y + 36, bw, 34);
				Hearth.PressPlate(b, btn, _headerBtnLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.72f);
				hits.Add(btn, _headerAction, bar);
				AddFocus(HeaderFocusBase, btn, "elec_header_btn", bar);
			}
			Hearth.Ink(b, _shownHeaderMayor, new Vector2(x, bar.Y + 40), Hearth.QuillSoft, 0.72f);
			return h;
		}

		int rightUsed = 0;
		if (_hasHeaderBtn)
		{
			int bw = _headerBtnW;
			Rectangle btn = new Rectangle(right - bw, bar.Center.Y - 18, bw, 36);
			Hearth.PressPlate(b, btn, _headerBtnLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.76f);
			hits.Add(btn, _headerAction, bar);
			AddFocus(HeaderFocusBase, btn, "elec_header_btn", bar);
			rightUsed = bw + 10;
		}

		if (_showDesktopMayor)
		{
			int mayorW = Hearth.TagWidth(_shownHeaderMayor, 0.72f);
			int mayorY = bar.Center.Y - (Hearth.LineHeight(0.72f) + 10) / 2;
			Hearth.Tag(b, new Vector2(right - rightUsed - mayorW, mayorY), _shownHeaderMayor, Hearth.Parchment, Hearth.QuillSoft, 0.72f);
		}

		Color phaseFill = _overview.IsDebateLive || _overview.IsDebateToday ? Hearth.LeafPale : Hearth.Honey;
		Color phaseInk = _overview.IsDebateLive || _overview.IsDebateToday ? Hearth.LeafDeep : Hearth.Quill;
		int tagH = Hearth.LineHeight(0.76f) + 10;
		Hearth.Tag(b, new Vector2(x, bar.Center.Y - tagH / 2), _shownHeaderLeft, phaseFill, phaseInk, 0.76f);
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
			Rectangle tabRect = new Rectangle(bar.X + pad + i * (tabW + gap), y, tabW, tabH);
			bool selected = _tab == i;
			bool hover = Hearth.Hover(tabRect, bar);
			Hearth.PaperTab(b, tabRect, _shownTabs[i], selected, hover, scale);
			hits.Add(tabRect, _tabActions[i], bar);
			AddFocus(TabFocusBase + i, tabRect, TabFocusNames[i], bar);
		}
	}

	private void DrawCampaignTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		// 顶部竞选总览与行动卡
		int buffLh = Hearth.LineHeight(0.74f);
		int titleLh = Hearth.LineHeight(0.88f);
		int subLh = Hearth.LineHeight(0.76f);
		bool inlineActions = _registerBtnW + 10 + _startDebateBtnW <= contentW - 28;
		int actionH = inlineActions ? 40 : 88;
		int summaryH = 14 + titleLh + 8 + subLh + 8 + subLh + (_activeBuffLines.Count > 0 ? 4 + _activeBuffLines.Count * buffLh : 0) + 12 + subLh + 12 + actionH + 14;
		Rectangle sumCard = new Rectangle(x, y, contentW, summaryH);
		if (sumCard.Bottom >= body.Y && sumCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, sumCard, fill: Hearth.Parchment);
			int cx = sumCard.X + 14;
			int cr = sumCard.Right - 14;
			int cy = sumCard.Y + 14;

			Hearth.InkBold(b, _campaignCardTitle, new Vector2(cx, cy), Hearth.Quill, 0.88f);
			int modeW = Hearth.TagWidth(_councilModeBadge, 0.70f);
			Hearth.Tag(b, new Vector2(cr - modeW, cy - 2), _councilModeBadge, Hearth.Honey, Hearth.Quill, 0.70f);
			cy += titleLh + 8;

			Hearth.Ink(b, _shownMayorLabel, new Vector2(cx, cy), Hearth.Quill, 0.76f);
			cy += subLh + 8;

			Hearth.InkBold(b, _shownBuffTitle, new Vector2(cx, cy), Hearth.LeafDeep, 0.76f);
			cy += subLh + 4;
			for (int l = 0; l < _activeBuffLines.Count; l++)
			{
				Hearth.Ink(b, _activeBuffLines[l], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
				cy += buffLh;
			}
			cy += 8;

			Color cdFill = _overview.IsDebateToday || _overview.IsDebateLive ? Hearth.LeafPale : Hearth.ParchmentDeep;
			Color cdInk = _overview.IsDebateToday || _overview.IsDebateLive ? Hearth.LeafDeep : Hearth.QuillSoft;
			Hearth.Tag(b, new Vector2(cx, cy), _shownCountdown, cdFill, cdInk, 0.74f);
			cy += Hearth.LineHeight(0.74f) + 16;

			Hearth.Dotted(b, cx, cy - 6, sumCard.Width - 28);

			bool canRegister = !_overview.HasPlayerRegistered && Ctx.ElectionRegister != null;
			bool canDebate = Ctx.ElectionStartDebate != null;

			Rectangle regBtn = new Rectangle(cx, cy, _registerBtnW, 38);
			Rectangle debBtn = inlineActions
				? new Rectangle(regBtn.Right + 10, cy, _startDebateBtnW, 38)
				: new Rectangle(cx, cy + 46, Math.Min(_startDebateBtnW + 24, sumCard.Width - 28), 38);

			Hearth.PressPlate(b, regBtn, _registerBtnLabel, primary: false, hover: canRegister && Hearth.Hover(regBtn, body), disabled: !canRegister, scale: 0.76f);
			Hearth.PressPlate(b, debBtn, _startDebateBtnLabel, primary: true, hover: canDebate && Hearth.Hover(debBtn, body), disabled: !canDebate, scale: 0.76f);

			hits.Add(regBtn, _registerAction, body);
			hits.Add(debBtn, _startDebateAction, body);
			AddFocus(BodyFocusBase, regBtn, "elec_register", body);
			AddFocus(BodyFocusBase + 1, debBtn, "elec_start_debate", body);
		}
		y += summaryH + 14;

		if (_candidates.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyCandTitle, _emptyCandHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		Hearth.InkBold(b, _rosterSectionTitle, new Vector2(x + 2, y), Hearth.Quill, 0.84f);
		y += Hearth.LineHeight(0.84f) + 8;

		int avatarSize = compact ? 48 : 56;
		int platLh = Hearth.LineHeight(0.74f);
		int pillH = Hearth.LineHeight(0.70f) + 12;

		for (int i = 0; i < _candidates.Count; i++)
		{
			CandidateCache c = _candidates[i];
			int platH = c.PlatformLines.Count > 0 ? 8 + c.PlatformLines.Count * platLh : 0;
			int topH = Math.Max(avatarSize, 32 + 10 + 10);
			int cardH = 14 + topH + 10 + pillH + platH + 12;
			Rectangle card = new Rectangle(x, y, contentW, cardH);

			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, card, highlight: c.Data.IsWinner);
				Rectangle av = new Rectangle(card.X + 14, card.Y + 14, avatarSize, avatarSize);
				if (c.Data.IsPlayer)
				{
					Hearth.Bordered(b, av, Hearth.Honey, Hearth.Bark, 8, 2);
					AppIcons.Election.DrawIn(b, Hearth.Inflate(av, -6));
				}
				else
				{
					Kit.Avatar(b, av, Ctx, c.Data.Id);
				}

				int tx = av.Right + 14;
				int tr = card.Right - 14;
				int supW = Hearth.TagWidth(c.SupportTag, 0.72f);
				Hearth.Tag(b, new Vector2(tr - supW, card.Y + 14), c.SupportTag, Hearth.LeafPale, Hearth.LeafDeep, 0.72f);

				Hearth.InkBold(b, c.ShownName, new Vector2(tx, card.Y + 14), Hearth.Quill, 0.88f);
				Rectangle gauge = new Rectangle(tx, card.Y + 46, Math.Max(60, tr - tx), 10);
				Hearth.Gauge(b, gauge, Math.Clamp(c.Data.SupportPct, 0, 100) / 100f, c.Data.IsPlayer ? Hearth.Amber : Hearth.Leaf);

				int py = card.Y + 14 + topH + 10;
				int px = card.X + 14;
				if (c.StatusTag.Length > 0)
				{
					Color stFill = c.Data.IsWinner ? Hearth.Honey : (!c.Data.IsUnlocked ? Hearth.ParchmentDeep : Hearth.AmberPale);
					Color stInk = !c.Data.IsUnlocked ? Hearth.QuillSoft : Hearth.Quill;
					Rectangle stRect = Hearth.Tag(b, new Vector2(px, py), c.StatusTag, stFill, stInk, 0.70f);
					px = stRect.Right + 6;
				}
				if (c.BuffTag.Length > 0)
				{
					Hearth.Tag(b, new Vector2(px, py), c.BuffTag, Hearth.ParchmentDeep, Hearth.QuillSoft, 0.70f);
				}

				if (c.PlatformLines.Count > 0)
				{
					int ly = py + pillH + 8;
					Hearth.Dotted(b, card.X + 14, ly - 5, card.Width - 28);
					for (int l = 0; l < c.PlatformLines.Count; l++)
					{
						Hearth.Ink(b, c.PlatformLines[l], new Vector2(card.X + 14, ly), Hearth.QuillSoft, 0.74f);
						ly += platLh;
					}
				}
			}
			y += cardH + 12;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawCouncilTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		// 模式说明卡
		int modeLh = Hearth.LineHeight(0.74f);
		int modeH = 14 + Hearth.LineHeight(0.86f) + 8 + _councilModeLines.Count * modeLh + 14;
		Rectangle modeCard = new Rectangle(x, y, contentW, modeH);
		if (modeCard.Bottom >= body.Y && modeCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, modeCard, fill: Hearth.ParchmentDeep);
			Hearth.InkBold(b, _councilModeTitle, new Vector2(modeCard.X + 14, modeCard.Y + 12), Hearth.Quill, 0.86f);
			int rx = modeCard.Right - 14;
			int badgeW = Hearth.TagWidth(_councilModeBadge, 0.70f);
			Hearth.Tag(b, new Vector2(rx - badgeW, modeCard.Y + 10), _councilModeBadge, _overview.IsDeepCouncil ? Hearth.LeafPale : Hearth.Honey, _overview.IsDeepCouncil ? Hearth.LeafDeep : Hearth.Quill, 0.70f);
			if (_brokenPromiseTag.Length > 0)
			{
				int bpW = Hearth.TagWidth(_brokenPromiseTag, 0.70f);
				Hearth.Tag(b, new Vector2(rx - badgeW - 6 - bpW, modeCard.Y + 10), _brokenPromiseTag, Hearth.RosePale, Hearth.Berry, 0.70f);
			}

			int my = modeCard.Y + 14 + Hearth.LineHeight(0.86f) + 4;
			for (int i = 0; i < _councilModeLines.Count; i++)
			{
				Hearth.Ink(b, _councilModeLines[i], new Vector2(modeCard.X + 14, my), Hearth.QuillSoft, 0.74f);
				my += modeLh;
			}
		}
		y += modeH + 12;

		if (_overview.ProtestActive)
		{
			int prLh = Hearth.LineHeight(0.74f);
			int prH = 14 + Hearth.LineHeight(0.84f) + 6 + Math.Max(1, _protestLines.Count) * prLh + 12;
			Rectangle prCard = new Rectangle(x, y, contentW, prH);
			if (prCard.Bottom >= body.Y && prCard.Y <= body.Bottom)
			{
				Hearth.Bordered(b, prCard, Hearth.RosePale, Hearth.Berry, 8, 3);
				Hearth.InkBold(b, _protestTitle, new Vector2(prCard.X + 14, prCard.Y + 12), Hearth.Berry, 0.84f);
				int py = prCard.Y + 14 + Hearth.LineHeight(0.84f) + 4;
				for (int i = 0; i < _protestLines.Count; i++)
				{
					Hearth.Ink(b, _protestLines[i], new Vector2(prCard.X + 14, py), Hearth.Quill, 0.74f);
					py += prLh;
				}
			}
			y += prH + 12;
		}

		if (_policies.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyPolicyTitle, _emptyPolicyHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		int effLh = Hearth.LineHeight(0.74f);
		int pillH = Hearth.LineHeight(0.70f) + 12;
		for (int i = 0; i < _policies.Count; i++)
		{
			PolicyCache p = _policies[i];
			int effH = p.EffectLines.Count > 0 ? p.EffectLines.Count * effLh : 0;
			int cardH = 14 + Math.Max(pillH, Hearth.LineHeight(0.88f)) + 8 + effH + 14 + 38 + 14;
			Rectangle card = new Rectangle(x, y, contentW, cardH);

			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, card, highlight: p.Data.IsEnacted);
				int cx = card.X + 14;
				int cr = card.Right - 14;
				int cy = card.Y + 14;

				int stW = Hearth.TagWidth(p.StatusTag, 0.70f);
				Color stFill = p.Data.IsEnacted ? Hearth.LeafPale : Hearth.Honey;
				Color stInk = p.Data.IsEnacted ? Hearth.LeafDeep : Hearth.Quill;
				Hearth.Tag(b, new Vector2(cr - stW, cy - 2), p.StatusTag, stFill, stInk, 0.70f);
				Hearth.InkBold(b, p.ShownTitle, new Vector2(cx, cy), Hearth.Quill, 0.88f);

				cy += Math.Max(pillH, Hearth.LineHeight(0.88f)) + 8;
				for (int l = 0; l < p.EffectLines.Count; l++)
				{
					Hearth.Ink(b, p.EffectLines[l], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
					cy += effLh;
				}

				int footerY = card.Bottom - 14 - 38;
				Hearth.Dotted(b, cx, footerY - 6, card.Width - 28);
				Hearth.Tag(b, new Vector2(cx, footerY + 2), p.CostTag, Hearth.ParchmentDeep, p.Data.CanAfford ? Hearth.Quill : Hearth.Berry, 0.72f);

				bool enabled = _overview.IsDeepCouncil && !p.Data.IsEnacted && p.Data.CanAfford && Ctx.ElectionEnactPolicy != null;
				Rectangle enactBtn = new Rectangle(cr - _enactBtnW, footerY, _enactBtnW, 38);
				Hearth.PressPlate(b, enactBtn, _enactBtnLabel, primary: enabled, hover: enabled && Hearth.Hover(enactBtn, body), disabled: !enabled, scale: 0.76f);
				hits.Add(enactBtn, p.EnactAction, body);
				AddFocus(BodyFocusBase + i, enactBtn, PolicyFocusNames[i], body);
			}
			y += cardH + 12;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawTallyTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		// 生效 Buff 与违约追踪 + 打开开票黑板按钮
		int buffLh = Hearth.LineHeight(0.74f);
		int topCardH = 14 + Hearth.LineHeight(0.86f) + 8 + Hearth.LineHeight(0.78f) + (_activeBuffLines.Count > 0 ? 4 + _activeBuffLines.Count * buffLh : 0) + 14 + 38 + 14;
		Rectangle topCard = new Rectangle(x, y, contentW, topCardH);
		if (topCard.Bottom >= body.Y && topCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, topCard);
			int cx = topCard.X + 14;
			int cr = topCard.Right - 14;
			int cy = topCard.Y + 14;

			Hearth.InkBold(b, _buffInspectorTitle, new Vector2(cx, cy), Hearth.Quill, 0.86f);
			if (_brokenPromiseTag.Length > 0)
			{
				int bpW = Hearth.TagWidth(_brokenPromiseTag, 0.70f);
				Hearth.Tag(b, new Vector2(cr - bpW, cy - 2), _brokenPromiseTag, Hearth.RosePale, Hearth.Berry, 0.70f);
			}
			cy += Hearth.LineHeight(0.86f) + 8;

			Hearth.InkBold(b, _shownBuffTitle, new Vector2(cx, cy), Hearth.LeafDeep, 0.78f);
			cy += Hearth.LineHeight(0.78f) + 4;
			for (int l = 0; l < _activeBuffLines.Count; l++)
			{
				Hearth.Ink(b, _activeBuffLines[l], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
				cy += buffLh;
			}

			int btnY = topCard.Bottom - 14 - 38;
			Hearth.Dotted(b, cx, btnY - 6, topCard.Width - 28);
			Rectangle openBtn = new Rectangle(cx, btnY, Math.Min(_openBallotBtnW, topCard.Width - 28), 38);
			bool canOpen = _overview.LastTally != null || Ctx.ElectionOpenBallot != null;
			Hearth.PressPlate(b, openBtn, _openBallotBtnLabel, primary: true, hover: canOpen && Hearth.Hover(openBtn, body), disabled: !canOpen, scale: 0.76f);
			hits.Add(openBtn, _openBallotAction, body);
			AddFocus(BodyFocusBase, openBtn, "elec_open_ballot", body);
		}
		y += topCardH + 14;

		// 最近一次黑板开票摘要
		if (_tallyRows.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyTallyTitle, _emptyTallyHint);
		}
		else
		{
			int rowLh = Hearth.LineHeight(0.78f) + 8;
			int voterLh = Hearth.LineHeight(0.72f);
			int boardH = 14 + Hearth.LineHeight(0.86f) + 8 + Hearth.LineHeight(0.76f) + 10 + _tallyRows.Count * rowLh + (_tallyVoterLines.Count > 0 ? 12 + _tallyVoterLines.Count * voterLh : 0) + 18;
			Rectangle board = new Rectangle(x, y, contentW, boardH);
			if (board.Bottom >= body.Y && board.Y <= body.Bottom)
			{
				Hearth.Bordered(b, board, ChalkboardSlate, Hearth.Bark, 8, 4);
				int bx = board.X + 16;
				int by = board.Y + 14;
				Hearth.InkBold(b, _tallyBoardTitle, new Vector2(bx, by), ChalkWhite, 0.86f);
				by += Hearth.LineHeight(0.86f) + 6;
				Hearth.Ink(b, _tallyWinnerLine, new Vector2(bx, by), ChalkGold, 0.76f);
				by += Hearth.LineHeight(0.76f) + 8;
				Hearth.Fill(b, new Rectangle(bx, by - 4, board.Width - 32, 2), ChalkboardInner);

				for (int i = 0; i < _tallyRows.Count; i++)
				{
					TallyCandidateCache tr = _tallyRows[i];
					Color col = tr.IsWinner ? ChalkGold : ChalkWhite;
					Hearth.InkBold(b, tr.Name, new Vector2(bx, by), col, 0.78f);
					int vw = (int)Hearth.Width(tr.VoteLabel, 0.78f);
					Hearth.Ink(b, tr.VoteLabel, new Vector2(board.Right - 16 - vw, by), ChalkGold, 0.78f);
					by += rowLh;
				}

				if (_tallyVoterLines.Count > 0)
				{
					by += 6;
					Hearth.Fill(b, new Rectangle(bx, by - 4, board.Width - 32, 1), ChalkboardInner);
					for (int i = 0; i < _tallyVoterLines.Count; i++)
					{
						Hearth.Ink(b, _tallyVoterLines[i], new Vector2(bx, by), ChalkMuted, 0.72f);
						by += voterLh;
					}
				}
			}
			y += boardH + 14;
		}

		// 近期广场辩论摘录
		if (_debateNotesWrapped.Count > 0)
		{
			int noteLh = Hearth.LineHeight(0.74f);
			int totalLines = 0;
			for (int i = 0; i < _debateNotesWrapped.Count; i++)
			{
				totalLines += _debateNotesWrapped[i].Count;
			}
			int notesH = 14 + Hearth.LineHeight(0.86f) + 10 + totalLines * noteLh + Math.Max(0, _debateNotesWrapped.Count - 1) * 6 + 14;
			Rectangle notesCard = new Rectangle(x, y, contentW, notesH);
			if (notesCard.Bottom >= body.Y && notesCard.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, notesCard);
				int nx = notesCard.X + 14;
				int ny = notesCard.Y + 14;
				Hearth.InkBold(b, _debateNotesTitle, new Vector2(nx, ny), Hearth.Quill, 0.86f);
				ny += Hearth.LineHeight(0.86f) + 8;
				for (int i = 0; i < _debateNotesWrapped.Count; i++)
				{
					List<string> lines = _debateNotesWrapped[i];
					for (int l = 0; l < lines.Count; l++)
					{
						Hearth.Ink(b, lines[l], new Vector2(nx, ny), Hearth.QuillSoft, 0.74f);
						ny += noteLh;
					}
					ny += 6;
				}
			}
			y += notesH + 14;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private int DrawFeedbackBanner(SpriteBatch b, int x, int y, int w)
	{
		int h = Hearth.LineHeight(0.76f) + 18;
		Rectangle r = new Rectangle(x, y, w, h);
		Color fill = _feedbackOk ? Hearth.LeafPale : Hearth.RosePale;
		Color ink = _feedbackOk ? Hearth.LeafDeep : Hearth.Berry;
		Hearth.CardSlip(b, r, fill: fill);
		Hearth.InkMiddle(b, _shownFeedbackText, r, ink, 0.76f);
		return y + h + 10;
	}

	private static int DrawEmptyState(SpriteBatch b, int x, int y, int w, string title, List<string> hintLines)
	{
		int lh = Hearth.LineHeight(0.76f);
		int h = 24 + Hearth.LineHeight(0.92f) + 10 + hintLines.Count * lh + 20;
		Rectangle card = new Rectangle(x, y, w, h);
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

	private static void EnsurePolicyFocusNames(int count)
	{
		while (PolicyFocusNames.Count < count)
		{
			PolicyFocusNames.Add("elec_policy_" + PolicyFocusNames.Count);
		}
	}

	private void TriggerHeaderAction()
	{
		if (_overview.IsDebateLive)
		{
			TriggerStartDebate();
		}
		else
		{
			TriggerOpenBallot();
		}
	}

	private void TriggerRegister()
	{
		if (_overview.HasPlayerRegistered || Ctx.ElectionRegister == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("election.register.unavailable", "当前无需重复报名"), ok: false);
			return;
		}
		ElectionActionResult res = Ctx.ElectionRegister();
		Game1.playSound(res.Ok ? "coin" : "cancel");
		SetFeedback(string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("election.register.ok", "已正式登记参选鹈鹕镇镇长！") : Tr.Get("election.register.fail", "暂时无法报名参选"))
			: res.Message, res.Ok);
		Reload();
	}

	private void TriggerStartDebate()
	{
		if (Ctx.ElectionStartDebate == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("election.debate.unavailable", "广场辩论服务尚未就绪"), ok: false);
			return;
		}
		ElectionActionResult res = Ctx.ElectionStartDebate();
		Game1.playSound(res.Ok ? "bigSelect" : "cancel");
		if (!string.IsNullOrWhiteSpace(res.Message))
		{
			SetFeedback(res.Message, res.Ok);
		}
		else if (!res.Ok)
		{
			SetFeedback(Tr.Get("election.debate.notReady", "当前时段暂未开启广场辩论"), ok: false);
		}
		Reload();
	}

	private void TriggerOpenBallot()
	{
		if (Ctx.ElectionOpenBallot != null)
		{
			Game1.playSound("bigSelect");
			Ctx.ElectionOpenBallot();
			return;
		}
		if (_overview.LastTally != null)
		{
			Game1.playSound("bigSelect");
			ElectionBallotStateDto snapshot = _overview.LastTally;
			Game1.activeClickableMenu = new ElectionBallotMenu(
				() => Ctx.ElectionOverview?.Invoke().LastTally ?? snapshot,
				buff => Ctx.ElectionPickBuff?.Invoke(buff) ?? new ElectionActionResult(false, ""));
			return;
		}
		Game1.playSound("cancel");
		SetFeedback(Tr.Get("election.ballot.unavailable", "尚无可供查看的黑板开票数据"), ok: false);
	}

	private void EnactPolicy(int kindInt)
	{
		if (!_overview.IsDeepCouncil)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("election.council.lightNote", "当前为轻快竞选模式：可在设置中开启「深度市政议会模式」，解锁 14 天执政周期与 6 项金币回收法案表决。"), ok: false);
			return;
		}
		if (Ctx.ElectionEnactPolicy == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("election.policy.unavailable", "市政议会拨款服务暂未开启"), ok: false);
			return;
		}
		ElectionActionResult res = Ctx.ElectionEnactPolicy(kindInt);
		Game1.playSound(res.Ok ? "coin" : "cancel");
		SetFeedback(string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("election.policy.okFallback", "法案表决通过并已完成拨款！") : Tr.Get("election.policy.fail", "市政法案表决未能通过。"))
			: res.Message, res.Ok);
		Reload();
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
		_shownTabs[0] = Hearth.Truncate(Tr.Get("election.tab.campaign", "竞选辩论"), tabW - 14, tabScale);
		_shownTabs[1] = Hearth.Truncate(Tr.Get("election.tab.council", "市政议会"), tabW - 14, tabScale);
		_shownTabs[2] = Hearth.Truncate(Tr.Get("election.tab.tally", "民意开票"), tabW - 14, tabScale);

		string phase = string.IsNullOrWhiteSpace(_overview.PhaseLabel) ? Tr.Get("election.phase.default", "日常市政期") : ShellText.Clean(_overview.PhaseLabel);
		string sched = string.IsNullOrWhiteSpace(_overview.NextDebateDayLabel) ? Tr.Get("election.sched.default", "夏 14 / 冬 14") : ShellText.Clean(_overview.NextDebateDayLabel);
		string mayorName = string.IsNullOrWhiteSpace(_overview.CurrentMayorName) ? Tr.Get("election.mayor.default", "刘易斯") : ShellText.Clean(_overview.CurrentMayorName);
		string rawLeft = _overview.IsDebateLive ? Tr.Get("election.header.live", "镇广场辩论进行中") : phase + " · " + sched;
		string rawMayor = Tr.Get("election.header.mayor", "现任镇长：{{name}}", ("name", mayorName));

		_hasHeaderBtn = _overview.IsDebateLive || (_overview.LastTally != null && _overview.LastTally.Candidates.Count > 0);
		_headerBtnLabel = _overview.IsDebateLive
			? Tr.Get("election.header.joinDebate", "进入辩论")
			: Tr.Get("election.header.openBallot", "开票黑板");

		if (compact)
		{
			_headerBtnW = _hasHeaderBtn ? Math.Clamp((int)Hearth.Width(_headerBtnLabel, 0.72f) + 24, 88, Math.Max(88, contentW / 2 - 8)) : 0;
			_shownHeaderLeft = Hearth.Truncate(rawLeft, Math.Max(80, contentW), 0.78f);
			_shownHeaderMayor = Hearth.Truncate(rawMayor, Math.Max(60, contentW - (_hasHeaderBtn ? _headerBtnW + 10 : 0)), 0.72f);
			_showDesktopMayor = false;
		}
		else
		{
			_headerBtnW = _hasHeaderBtn ? Math.Clamp((int)Hearth.Width(_headerBtnLabel, 0.76f) + 26, 106, 168) : 0;
			int rightUsed = _headerBtnW > 0 ? _headerBtnW + 10 : 0;
			int mayorMaxW = Math.Max(60, contentW - rightUsed - 160 - 18);
			_shownHeaderMayor = Hearth.Truncate(rawMayor, mayorMaxW, 0.72f);
			int mayorTagW = Hearth.TagWidth(_shownHeaderMayor, 0.72f);
			_showDesktopMayor = contentW - rightUsed - mayorTagW > 140;
			if (_showDesktopMayor)
			{
				rightUsed += mayorTagW + 10;
			}
			_shownHeaderLeft = Hearth.Truncate(rawLeft, Math.Max(80, contentW - rightUsed - 24), 0.76f);
		}

		// Tab 0 caches
		_councilModeBadge = string.IsNullOrWhiteSpace(_overview.ModeLabel)
			? (_overview.IsDeepCouncil ? Tr.Get("election.mode.deep", "深度市政议会") : Tr.Get("election.mode.light", "轻快广场辩论"))
			: ShellText.Clean(_overview.ModeLabel);
		_campaignCardTitle = Hearth.Truncate(Tr.Get("election.campaign.overview", "本届镇长竞选概览"), Math.Max(80, contentW - 28 - Hearth.TagWidth(_councilModeBadge, 0.70f) - 10), 0.88f);
		_shownMayorLabel = Hearth.Truncate(Tr.Get("election.campaign.mayor", "现任镇长：{{name}}", ("name", mayorName)), contentW - 28, 0.76f);

		string buffTitle = string.IsNullOrWhiteSpace(_overview.ActiveBuffTitle)
			? Tr.Get("election.buff.noneTitle", "生效镇政 Buff：暂无")
			: Tr.Get("election.buff.activeTitle", "生效镇政 Buff：{{title}}", ("title", ShellText.Clean(_overview.ActiveBuffTitle)));
		_shownBuffTitle = Hearth.Truncate(buffTitle, contentW - 28, 0.76f);
		_activeBuffLines.Clear();
		string buffDesc = string.IsNullOrWhiteSpace(_overview.ActiveBuffDesc)
			? Tr.Get("election.buff.noneDesc", "在双季镇长竞选胜出后即可从 3 项市政 Buff 中任选 1 项。")
			: ShellText.Clean(_overview.ActiveBuffDesc);
		_activeBuffLines.AddRange(Hearth.WrapLines(buffDesc, Math.Max(120, contentW - 28), 0.74f));

		_shownCountdown = Hearth.Truncate(Tr.Get("election.campaign.countdown", "下场辩论：{{when}}", ("when", sched)), contentW - 36, 0.74f);
		_registerBtnLabel = _overview.HasPlayerRegistered ? Tr.Get("election.btn.registered", "已报名参选") : Tr.Get("election.btn.register", "报名参选");
		_registerBtnW = Math.Clamp((int)Hearth.Width(_registerBtnLabel, 0.76f) + 28, 114, 178);
		_startDebateBtnLabel = _overview.IsDebateLive ? Tr.Get("election.btn.enterDebate", "进入辩论") : Tr.Get("election.btn.startDebate", "立即开辩");
		_startDebateBtnW = Math.Clamp((int)Hearth.Width(_startDebateBtnLabel, 0.76f) + 28, 114, 178);
		_rosterSectionTitle = Hearth.Truncate(Tr.Get("election.campaign.roster", "本届参选阵容与民意支持"), contentW, 0.84f);

		int avatarSize = compact ? 48 : 56;
		int platWrapW = Math.Max(120, contentW - 28);
		for (int i = 0; i < _candidates.Count; i++)
		{
			CandidateCache c = _candidates[i];
			int supW = Hearth.TagWidth(c.SupportTag, 0.72f);
			int availNameW = Math.Max(70, contentW - avatarSize - 42 - supW - 10);
			c.ShownName = Hearth.Truncate(c.Name, availNameW, 0.88f);
			c.PlatformLines.Clear();
			if (!string.IsNullOrWhiteSpace(c.Data.Platform))
			{
				c.PlatformLines.AddRange(Hearth.WrapLines(ShellText.Clean(c.Data.Platform), platWrapW, 0.74f));
			}
		}

		// Tab 1 caches
		_brokenPromiseTag = _overview.BrokenPromiseCount > 0
			? Tr.Get("election.council.brokenPromises", "爽约记录 {{n}} 次", ("n", _overview.BrokenPromiseCount))
			: "";
		int modeTitleMaxW = Math.Max(80, contentW - 28 - Hearth.TagWidth(_councilModeBadge, 0.70f) - (_brokenPromiseTag.Length > 0 ? Hearth.TagWidth(_brokenPromiseTag, 0.70f) + 12 : 0) - 10);
		_councilModeTitle = Hearth.Truncate(Tr.Get("election.council.title", "鹈鹕镇市政议会"), modeTitleMaxW, 0.86f);
		_councilModeLines.Clear();
		string modeExplain = _overview.IsDeepCouncil
			? Tr.Get("election.council.deepNote", "当前为 14 天深度市政议会模式：可使用农庄金币表决 6 项城镇法案，未履约承诺会招致镇民抗议。")
			: Tr.Get("election.council.lightNote", "当前为轻快竞选模式：可在设置中开启「深度市政议会模式」，解锁 14 天执政周期与 6 项金币回收法案表决。");
		_councilModeLines.AddRange(Hearth.WrapLines(modeExplain, Math.Max(120, contentW - 28), 0.74f));

		_protestTitle = Hearth.Truncate(Tr.Get("election.council.protestTitle", "镇民抗议风波进行中"), contentW - 28, 0.84f);
		_protestLines.Clear();
		if (_overview.ProtestActive)
		{
			string pSummary = string.IsNullOrWhiteSpace(_overview.ProtestersSummary)
				? Tr.Get("election.council.protestFallback", "部分镇民对未兑现的市政承诺表达不满，正举牌聚集广场。")
				: ShellText.Clean(_overview.ProtestersSummary);
			_protestLines.AddRange(Hearth.WrapLines(pSummary, Math.Max(120, contentW - 28), 0.74f));
		}

		_enactBtnLabel = _overview.IsDeepCouncil
			? Tr.Get("election.policy.enact", "表决拨款")
			: Tr.Get("election.cand.locked", "未解锁");
		_enactBtnW = Math.Clamp((int)Hearth.Width(_enactBtnLabel, 0.76f) + 28, 104, 184);
		for (int i = 0; i < _policies.Count; i++)
		{
			PolicyCache p = _policies[i];
			int stW = Hearth.TagWidth(p.StatusTag, 0.70f);
			p.ShownTitle = Hearth.Truncate(p.Title, Math.Max(70, contentW - 28 - stW - 10), 0.88f);
			p.EffectLines.Clear();
			if (!string.IsNullOrWhiteSpace(p.Data.EffectSummary))
			{
				p.EffectLines.AddRange(Hearth.WrapLines(ShellText.Clean(p.Data.EffectSummary), Math.Max(120, contentW - 28), 0.74f));
			}
		}

		// Tab 2 caches
		_buffInspectorTitle = Hearth.Truncate(Tr.Get("election.tally.buffTitle", "执政特权与黑板开票"), Math.Max(80, contentW - 28 - (_brokenPromiseTag.Length > 0 ? Hearth.TagWidth(_brokenPromiseTag, 0.70f) + 10 : 0)), 0.86f);
		_openBallotBtnLabel = Tr.Get("election.tally.openBoard", "查看开票黑板");
		_openBallotBtnW = Math.Clamp((int)Hearth.Width(_openBallotBtnLabel, 0.76f) + 32, 136, 210);

		_tallyBoardTitle = Hearth.Truncate(Tr.Get("election.tally.boardTitle", "上届开票黑板记录"), contentW - 32, 0.86f);
		string winnerName = _overview.LastTally != null && !string.IsNullOrWhiteSpace(_overview.LastTally.WinnerName)
			? ShellText.Clean(_overview.LastTally.WinnerName)
			: mayorName;
		int totalTokens = _overview.LastTally?.BallotTokens?.Count ?? 0;
		_tallyWinnerLine = Hearth.Truncate(
			totalTokens > 0
				? Tr.Get("election.tally.winnerSummary", "胜选者：{{name}} · 共计 {{n}} 张镇民选票", ("name", winnerName), ("n", totalTokens))
				: Tr.Get("election.tally.winnerSimple", "胜选者：{{name}}", ("name", winnerName)),
			contentW - 32, 0.76f);

		_tallyVoterLines.Clear();
		if (_overview.LastTally?.BallotTokens is { Count: > 0 } ballotTokens)
		{
			Dictionary<string, List<string>> grouped = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < ballotTokens.Count; i++)
			{
				ElectionBallotTokenDto tok = ballotTokens[i];
				if (tok == null || string.IsNullOrWhiteSpace(tok.CandidateId)) continue;
				if (!grouped.TryGetValue(tok.CandidateId, out List<string>? voters))
				{
					voters = new List<string>(16);
					grouped[tok.CandidateId] = voters;
				}
				string voter = Ctx.Display(tok.VoterNpc);
				voters.Add(string.IsNullOrWhiteSpace(voter) ? ShellText.Clean(tok.VoterNpc) : voter);
			}
			foreach (ElectionCandidateRowDto cand in _overview.LastTally.Candidates)
			{
				if (grouped.TryGetValue(cand.Id, out List<string>? voters) && voters.Count > 0)
				{
					string line = ShellText.Clean(cand.Name) + "：" + string.Join("、", voters);
					_tallyVoterLines.AddRange(Hearth.WrapLines(line, Math.Max(120, contentW - 32), 0.72f));
				}
			}
		}

		_debateNotesTitle = Hearth.Truncate(Tr.Get("election.tally.notesTitle", "近期广场辩论摘录"), contentW - 28, 0.86f);
		_debateNotesWrapped.Clear();
		IReadOnlyList<string> rawNotes = _overview.RecentDebateNotes ?? Array.Empty<string>();
		for (int i = 0; i < rawNotes.Count; i++)
		{
			string clean = ShellText.Clean(rawNotes[i]);
			if (clean.Length > 0)
			{
				_debateNotesWrapped.Add(Hearth.WrapLines("· " + clean, Math.Max(120, contentW - 28), 0.74f));
			}
		}

		// Empty state caches
		_emptyCandTitle = Hearth.Truncate(Tr.Get("election.empty.candTitle", "本届候选人尚未集结"), contentW - 36, 0.92f);
		_emptyCandHint.Clear();
		_emptyCandHint.AddRange(Hearth.WrapLines(
			Tr.Get("election.empty.candHint", "每逢夏 14 与冬 14 举行镇广场三轮辩论；点击上方「报名参选」即可作为农庄代表加入角逐。"),
			Math.Max(120, contentW - 36), 0.76f));

		_emptyPolicyTitle = Hearth.Truncate(Tr.Get("election.empty.policyTitle", "当前暂无可表决的议会法案"), contentW - 36, 0.92f);
		_emptyPolicyHint.Clear();
		_emptyPolicyHint.AddRange(Hearth.WrapLines(
			Tr.Get("election.empty.policyHint", "请在设置中启用「深度市政议会模式」或推进到执政期，即可表决铺路路灯、免费公交与医保补助等 6 项法案。"),
			Math.Max(120, contentW - 36), 0.76f));

		_emptyTallyTitle = Hearth.Truncate(Tr.Get("election.empty.tallyTitle", "尚无历史开票记录"), contentW - 36, 0.92f);
		_emptyTallyHint.Clear();
		_emptyTallyHint.AddRange(Hearth.WrapLines(
			Tr.Get("election.empty.tallyHint", "每次镇广场辩论结束并在黑板揭晓全部镇民选票后，计票明账都会留档在此。"),
			Math.Max(120, contentW - 36), 0.76f));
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
