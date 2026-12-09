using System;
using System.Collections.Generic;
using AISV.Core.Auction;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 拍卖沙龙应用页（3 页签 Warm Hearth 手账风）：
/// Tab 0 拍品预展、Tab 1 委托寄拍、Tab 2 成交档案。
/// 严格使用 Warm Hearth 色系，稳态 Draw 零托管堆分配，适配 Steam Deck 1280x800、手机窄屏与手柄焦点链。
/// </summary>
internal sealed class AuctionPage : ShellPage
{
	private const int TabFocusBase = 94000;
	private const int HeaderFocusBase = 94050;
	private const int BodyFocusBase = 94100;

	private static readonly string[] TabFocusNames = { "auc_tab_0", "auc_tab_1", "auc_tab_2" };
	private static readonly List<string> DecFocusNames = new List<string>(48);
	private static readonly List<string> IncFocusNames = new List<string>(48);
	private static readonly List<string> SubFocusNames = new List<string>(48);

	private sealed class CatalogCache
	{
		public AuctionCatalogRowDto Data = null!;
		public string Title = "";
		public string ShownTitle = "";
		public string MetaLine = "";
		public string ShownMetaLine = "";
		public string AppraisalPill = "";
		public string ReservePill = "";
		public string StatusPill = "";
		public string WhisperText = "";
		public string ShownWhisperText = "";
		public readonly List<string> InterestNpcs = new List<string>(3);
		public readonly List<string> StoryLines = new List<string>(4);
	}

	private sealed class ConsignCache
	{
		public AuctionConsignCandidateDto Data = null!;
		public string Name = "";
		public string ShownName = "";
		public string StackBadge = "";
		public string SourceLine = "";
		public string ShownSourceLine = "";
		public string SpecialBadge = "";
		public int ReservePrice;
		public string ReserveText = "";
		public int ReserveBoxW = 92;
		public string PayoutPreview = "";
		public readonly List<string> PayoutLines = new List<string>(2);
		public Action DecAction = null!;
		public Action IncAction = null!;
		public Action SubmitAction = null!;
	}

	private sealed class HistoryCache
	{
		public AuctionHistoryRowDto Data = null!;
		public string Title = "";
		public string ShownTitle = "";
		public string MetaLine = "";
		public string ShownMetaLine = "";
		public string OutcomeText = "";
		public string PriceText = "";
		public bool ShowOutcomePill;
		public readonly List<string> NoteLines = new List<string>(4);
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly List<CatalogCache> _catalog = new List<CatalogCache>(24);
	private readonly List<ConsignCache> _candidates = new List<ConsignCache>(36);
	private readonly List<HistoryCache> _history = new List<HistoryCache>(40);

	private readonly Dictionary<string, Item?> _itemCache = new Dictionary<string, Item?>(StringComparer.Ordinal);
	private readonly Dictionary<int, int> _selectedReserves = new Dictionary<int, int>();

	private readonly List<ClickableComponent> _focusTargets = new List<ClickableComponent>(48);
	private readonly List<ClickableComponent> _focusPool = new List<ClickableComponent>(48);
	private int _focusPoolCursor;

	private const int JoinOrStartPreviewCode = 0;

	private readonly Action[] _tabActions = new Action[3];
	private readonly Action _headerCtaAction;

	private AuctionAppOverviewDto _overview = AuctionAppOverviewDto.Empty;
	private bool _atLiveStage;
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
	private string _shownHeaderVenueText = "";
	private string _shownHeaderStatsText = "";
	private bool _showDesktopStats = true;
	private bool _hasHeaderCta;
	private int _quickBidBtnW = 120;
	private string _quickBidLabel = "";
	private string _consignGuideTitle = "";
	private readonly List<string> _consignGuideLines = new List<string>(3);
	private string _submitBtnLabel = "";
	private int _submitBtnW = 112;
	private string _emptyCatalogTitle = "";
	private readonly List<string> _emptyCatalogHint = new List<string>(3);
	private string _emptyConsignTitle = "";
	private readonly List<string> _emptyConsignHint = new List<string>(3);
	private string _emptyHistoryTitle = "";
	private readonly List<string> _emptyHistoryHint = new List<string>(3);

	public AuctionPage(ShellContext ctx, int initialTab = 0) : base(ctx)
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
		_headerCtaAction = TriggerHeaderCta;
		Reload();
	}

	public override string Title => Tr.Get("apps.auction", "拍卖沙龙");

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
		AuctionAppOverviewDto ov;
		try
		{
			ov = Ctx.AuctionOverview?.Invoke() ?? AuctionAppOverviewDto.Empty;
		}
		catch (Exception)
		{
			ov = AuctionAppOverviewDto.Empty;
		}
		_overview = ov;
		_atLiveStage = ov.IsAuctionLive && (Ctx.AuctionHud?.Invoke().IsActive == true);

		_catalog.Clear();
		IReadOnlyList<AuctionCatalogRowDto> rawCatalog = ov.Catalog ?? Array.Empty<AuctionCatalogRowDto>();
		for (int i = 0; i < rawCatalog.Count; i++)
		{
			AuctionCatalogRowDto row = rawCatalog[i];
			if (row == null) continue;
			string title = string.IsNullOrWhiteSpace(row.Title) ? Tr.Get("auction.lot.untitled", "匿名拍品") : ShellText.Clean(row.Title);
			string owner = string.IsNullOrWhiteSpace(row.OwnerName) ? Tr.Get("auction.owner.town", "镇上委托") : ShellText.Clean(row.OwnerName);
			string src = string.IsNullOrWhiteSpace(row.SourceTag) ? "" : ShellText.Clean(row.SourceTag);
			string meta = src.Length > 0 ? owner + " · " + src : owner;
			string status = string.IsNullOrWhiteSpace(row.StatusTag)
				? (row.WinningPrice > 0
					? Tr.Get("auction.status.soldPrice", "成交 {{g}}g", ("g", row.WinningPrice.ToString("N0")))
					: Tr.Get("auction.status.upcoming", "待拍"))
				: ShellText.Clean(row.StatusTag);

			CatalogCache cc = new CatalogCache
			{
				Data = row,
				Title = title,
				ShownTitle = title,
				MetaLine = meta,
				ShownMetaLine = meta,
				AppraisalPill = Tr.Get("auction.appraisal", "估价 {{g}}g", ("g", row.AppraisalValue.ToString("N0"))),
				ReservePill = Tr.Get("auction.reserve", "保留 {{g}}g", ("g", row.ReservePrice.ToString("N0"))),
				StatusPill = status,
				WhisperText = string.IsNullOrWhiteSpace(row.WhisperBadge) ? "" : ShellText.Clean(row.WhisperBadge),
				ShownWhisperText = ""
			};
			if (row.TopInterestNpcs != null)
			{
				for (int n = 0; n < row.TopInterestNpcs.Count && n < 3; n++)
				{
					string npc = ShellText.Clean(row.TopInterestNpcs[n]);
					if (npc.Length > 0)
					{
						cc.InterestNpcs.Add(npc);
					}
				}
			}
			PreloadItem(row.QualifiedItemId);
			_catalog.Add(cc);
		}

		_candidates.Clear();
		IReadOnlyList<AuctionConsignCandidateDto> rawCandidates = ov.ConsignCandidates ?? Array.Empty<AuctionConsignCandidateDto>();
		for (int i = 0; i < rawCandidates.Count; i++)
		{
			AuctionConsignCandidateDto c = rawCandidates[i];
			if (c == null) continue;
			int minR = Math.Max(10, c.MinReserve);
			int maxR = Math.Max(minR, c.MaxReserve);
			int defR = Math.Clamp(c.SuggestedReserve > 0 ? c.SuggestedReserve : minR, minR, maxR);
			if (!_selectedReserves.TryGetValue(c.InventorySlot, out int reserve))
			{
				reserve = defR;
				_selectedReserves[c.InventorySlot] = reserve;
			}
			else
			{
				reserve = Math.Clamp(reserve, minR, maxR);
				_selectedReserves[c.InventorySlot] = reserve;
			}

			string name = string.IsNullOrWhiteSpace(c.DisplayName) ? c.QualifiedItemId : ShellText.Clean(c.DisplayName);
			string special = c.IsStolen
				? Tr.Get("auction.tag.stolen", "暗市来路")
				: c.IsHeirloom
					? Tr.Get("auction.tag.heirloom", "镇上珍藏")
					: "";
			ConsignCache cc = new ConsignCache
			{
				Data = c,
				Name = name,
				ShownName = name,
				StackBadge = c.Stack > 1 ? "x" + c.Stack : "",
				SourceLine = string.IsNullOrWhiteSpace(c.SourceHint) ? Tr.Get("auction.consign.defaultHint", "可提交周末沙龙托管寄拍") : ShellText.Clean(c.SourceHint),
				ShownSourceLine = "",
				SpecialBadge = special,
				ReservePrice = reserve
			};
			UpdateReserveText(cc);
			int slot = c.InventorySlot;
			int step = CalcStep(minR, maxR);
			cc.DecAction = () => AdjustReserve(cc, slot, minR, maxR, -step);
			cc.IncAction = () => AdjustReserve(cc, slot, minR, maxR, step);
			cc.SubmitAction = () => SubmitConsign(cc);
			PreloadItem(c.QualifiedItemId);
			_candidates.Add(cc);
		}
		EnsureConsignFocusNames(_candidates.Count);

		_history.Clear();
		IReadOnlyList<AuctionHistoryRowDto> rawHistory = ov.History ?? Array.Empty<AuctionHistoryRowDto>();
		for (int i = 0; i < rawHistory.Count; i++)
		{
			AuctionHistoryRowDto h = rawHistory[i];
			if (h == null) continue;
			string day = string.IsNullOrWhiteSpace(h.DayLabel) ? Tr.Get("auction.history.recent", "近期场次") : ShellText.Clean(h.DayLabel);
			string venue = string.IsNullOrWhiteSpace(h.VenueName) ? Tr.Get("auction.venue.default", "社区中心沙龙") : ShellText.Clean(h.VenueName);
			string title = string.IsNullOrWhiteSpace(h.LotTitle) ? Tr.Get("auction.lot.untitled", "匿名拍品") : ShellText.Clean(h.LotTitle);
			string winner = string.IsNullOrWhiteSpace(h.WinnerName) ? "" : ShellText.Clean(h.WinnerName);
			string meta = winner.Length > 0 ? day + " · " + venue + " · " + winner : day + " · " + venue;
			string outcome = !string.IsNullOrWhiteSpace(h.OutcomeTag)
				? ShellText.Clean(h.OutcomeTag)
				: h.IsBust
					? Tr.Get("auction.outcome.bust", "查封没收")
					: h.IsUnsold
						? Tr.Get("auction.outcome.unsold", "流拍")
						: Tr.Get("auction.outcome.sold", "成交");
			string price = h.IsBust
				? Tr.Get("auction.outcome.bust", "查封没收")
				: h.IsUnsold
					? Tr.Get("auction.outcome.unsold", "流拍")
					: h.HammerPrice.ToString("N0") + "g";

			_history.Add(new HistoryCache
			{
				Data = h,
				Title = title,
				ShownTitle = title,
				MetaLine = meta,
				ShownMetaLine = meta,
				OutcomeText = outcome,
				PriceText = price
			});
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
			DrawPreviewTab(b, _bodyRect, contentW, compact, hits);
		}
		else if (_tab == 1)
		{
			DrawConsignTab(b, _bodyRect, contentW, compact, hits);
		}
		else
		{
			DrawHistoryTab(b, _bodyRect, contentW, compact, hits);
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
			Hearth.InkBold(b, _shownHeaderVenueText, new Vector2(x, bar.Y + 6), Hearth.Quill, 0.78f);
			if (_hasHeaderCta && _quickBidBtnW > 0)
			{
				int bw = _quickBidBtnW;
				Rectangle btn = new Rectangle(right - bw, bar.Y + 36, bw, 34);
				Hearth.PressPlate(b, btn, _quickBidLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.72f);
				hits.Add(btn, _headerCtaAction, bar);
				AddFocus(HeaderFocusBase, btn, "auc_quick_bid", bar);
				Hearth.Ink(b, _shownHeaderStatsText, new Vector2(x, bar.Y + 40), Hearth.QuillSoft, 0.72f);
			}
			else
			{
				Hearth.Ink(b, _shownHeaderStatsText, new Vector2(x, bar.Y + 40), Hearth.QuillSoft, 0.72f);
			}
			return h;
		}

		int rightUsed = 0;
		if (_hasHeaderCta && _quickBidBtnW > 0)
		{
			int bw = _quickBidBtnW;
			Rectangle btn = new Rectangle(right - bw, bar.Center.Y - 18, bw, 36);
			Hearth.PressPlate(b, btn, _quickBidLabel, primary: true, hover: Hearth.Hover(btn, bar), scale: 0.76f);
			hits.Add(btn, _headerCtaAction, bar);
			AddFocus(HeaderFocusBase, btn, "auc_quick_bid", bar);
			rightUsed = bw + 10;
		}

		if (_showDesktopStats)
		{
			int statsW = Hearth.TagWidth(_shownHeaderStatsText, 0.72f);
			int statsY = bar.Center.Y - (Hearth.LineHeight(0.72f) + 10) / 2;
			Hearth.Tag(b, new Vector2(right - rightUsed - statsW, statsY), _shownHeaderStatsText, Hearth.Parchment, Hearth.QuillSoft, 0.72f);
		}

		Color venueFill = _overview.IsAuctionLive ? Hearth.LeafPale : Hearth.Honey;
		Color venueInk = _overview.IsAuctionLive ? Hearth.LeafDeep : Hearth.Quill;
		int tagH = Hearth.LineHeight(0.76f) + 10;
		Hearth.Tag(b, new Vector2(x, bar.Center.Y - tagH / 2), _shownHeaderVenueText, venueFill, venueInk, 0.76f);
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

	private void DrawPreviewTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		if (_catalog.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyCatalogTitle, _emptyCatalogHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		int wellSize = compact ? 52 : 60;
		int lhStory = Hearth.LineHeight(0.74f);
		int pillRowH = Hearth.LineHeight(0.72f) + 12;
		int metaOffset = 30;
		int topH = Math.Max(wellSize, Math.Max(pillRowH - 2, metaOffset + Hearth.LineHeight(0.72f)));

		for (int i = 0; i < _catalog.Count; i++)
		{
			CatalogCache row = _catalog[i];
			int badgeRowH = (row.InterestNpcs.Count > 0 || row.WhisperText.Length > 0) ? pillRowH : 0;
			int priceRowH = pillRowH;
			int storyH = row.StoryLines.Count > 0 ? 8 + row.StoryLines.Count * lhStory : 0;
			int cardH = 14 + topH + 10 + priceRowH + (badgeRowH > 0 ? badgeRowH + 6 : 0) + storyH + 12;

			Rectangle card = new Rectangle(x, y, contentW, cardH);
			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				bool hover = Hearth.Hover(card, body);
				Hearth.CardSlip(b, card, hover);

				Rectangle well = new Rectangle(card.X + 14, card.Y + 14, wellSize, wellSize);
				Hearth.Bordered(b, well, Hearth.ParchmentDeep, Hearth.SlipEdge, 8, 2);
				DrawItemIcon(b, row.Data.QualifiedItemId, well);

				int tx = well.Right + 14;
				int tr = card.Right - 14;
				int statusW = Hearth.TagWidth(row.StatusPill, 0.72f);
				Color stFill = row.Data.WinningPrice > 0 ? Hearth.LeafPale : Hearth.Honey;
				Color stInk = row.Data.WinningPrice > 0 ? Hearth.LeafDeep : Hearth.Quill;
				Hearth.Tag(b, new Vector2(tr - statusW, card.Y + 14), row.StatusPill, stFill, stInk, 0.72f);

				Hearth.InkBold(b, row.ShownTitle, new Vector2(tx, card.Y + 14), Hearth.Quill, 0.90f);
				Hearth.Ink(b, row.ShownMetaLine, new Vector2(tx, card.Y + 14 + metaOffset), Hearth.QuillSoft, 0.72f);

				int rowY = card.Y + 14 + topH + 10;
				Rectangle appTag = Hearth.Tag(b, new Vector2(card.X + 14, rowY), row.AppraisalPill, Hearth.ParchmentDeep, Hearth.Quill, 0.72f);
				Rectangle resTag = Hearth.Tag(b, new Vector2(appTag.Right + 8, rowY), row.ReservePill, Hearth.Honey, Hearth.Quill, 0.72f);
				int curX = resTag.Right + 8;

				bool whisperInline = row.ShownWhisperText.Length > 0 && curX + Hearth.TagWidth(row.ShownWhisperText, 0.72f) <= tr;
				if (whisperInline)
				{
					Hearth.Tag(b, new Vector2(curX, rowY), row.ShownWhisperText, Hearth.RosePale, Hearth.Berry, 0.72f);
				}

				if (badgeRowH > 0)
				{
					rowY += priceRowH + 6;
					int bx = card.X + 14;
					if (row.ShownWhisperText.Length > 0 && !whisperInline)
					{
						Rectangle wTag = Hearth.Tag(b, new Vector2(bx, rowY), row.ShownWhisperText, Hearth.RosePale, Hearth.Berry, 0.70f);
						bx = wTag.Right + 6;
					}
					for (int n = 0; n < row.InterestNpcs.Count; n++)
					{
						string npc = row.InterestNpcs[n];
						int nw = Hearth.TagWidth(npc, 0.70f);
						if (bx + nw > tr) break;
						Rectangle nTag = Hearth.Tag(b, new Vector2(bx, rowY), npc, Hearth.LeafPale, Hearth.LeafDeep, 0.70f);
						bx = nTag.Right + 6;
					}
				}

				if (row.StoryLines.Count > 0)
				{
					int sy = card.Y + 14 + topH + 10 + priceRowH + (badgeRowH > 0 ? badgeRowH + 6 : 0) + 8;
					Hearth.Dotted(b, card.X + 14, sy - 6, card.Width - 28);
					for (int s = 0; s < row.StoryLines.Count; s++)
					{
						Hearth.Ink(b, row.StoryLines[s], new Vector2(card.X + 14, sy), Hearth.QuillSoft, 0.74f);
						sy += lhStory;
					}
				}
			}
			y += cardH + 14;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawConsignTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		// 顶部托管与抽成规则卡片
		int guideLh = Hearth.LineHeight(0.74f);
		int guideH = 16 + Hearth.LineHeight(0.86f) + 6 + _consignGuideLines.Count * guideLh + 12;
		Rectangle guideCard = new Rectangle(x, y, contentW, guideH);
		if (guideCard.Bottom >= body.Y && guideCard.Y <= body.Bottom)
		{
			Hearth.CardSlip(b, guideCard, fill: Hearth.ParchmentDeep);
			Hearth.InkBold(b, _consignGuideTitle, new Vector2(guideCard.X + 14, guideCard.Y + 12), Hearth.Quill, 0.86f);
			int gy = guideCard.Y + 12 + Hearth.LineHeight(0.86f) + 4;
			for (int i = 0; i < _consignGuideLines.Count; i++)
			{
				Hearth.Ink(b, _consignGuideLines[i], new Vector2(guideCard.X + 14, gy), Hearth.QuillSoft, 0.74f);
				gy += guideLh;
			}
		}
		y += guideH + 12;

		if (HasFeedback())
		{
			y = DrawFeedbackBanner(b, x, y, contentW);
		}

		if (_candidates.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyConsignTitle, _emptyConsignHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		int wellSize = compact ? 52 : 58;
		int pillH = Hearth.LineHeight(0.72f) + 12;
		int payoutLh = Hearth.LineHeight(0.72f);
		int topH = Math.Max(wellSize, Math.Max(pillH - 2, 28 + Hearth.LineHeight(0.72f)));
		bool canConsign = _overview.CanTriggerConsign;

		for (int i = 0; i < _candidates.Count; i++)
		{
			ConsignCache cand = _candidates[i];
			int reserveAreaW = 38 + 6 + cand.ReserveBoxW + 6 + 38;
			bool submitInline = reserveAreaW + 12 + _submitBtnW <= contentW - 28;
			int payoutH = cand.PayoutLines.Count > 0 ? cand.PayoutLines.Count * payoutLh : 0;
			int submitOffsetY = cand.PayoutLines.Count > 0 ? 46 + payoutH + 8 : 46;
			int ctrlRowH = submitInline
				? (cand.PayoutLines.Count > 0 ? 46 + payoutH : 40)
				: submitOffsetY + 40;
			int cardH = 14 + topH + 12 + ctrlRowH + 14;

			Rectangle card = new Rectangle(x, y, contentW, cardH);
			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, card);

				Rectangle well = new Rectangle(card.X + 14, card.Y + 14, wellSize, wellSize);
				Hearth.Bordered(b, well, Hearth.ParchmentDeep, Hearth.SlipEdge, 8, 2);
				DrawItemIcon(b, cand.Data.QualifiedItemId, well);

				int tx = well.Right + 14;
				int tr = card.Right - 14;
				int badgeRight = tr;
				if (cand.StackBadge.Length > 0)
				{
					int sw = Hearth.TagWidth(cand.StackBadge, 0.72f);
					Hearth.Tag(b, new Vector2(badgeRight - sw, card.Y + 14), cand.StackBadge, Hearth.ParchmentDeep, Hearth.Quill, 0.72f);
					badgeRight -= sw + 6;
				}
				if (cand.SpecialBadge.Length > 0)
				{
					int spW = Hearth.TagWidth(cand.SpecialBadge, 0.72f);
					Color spFill = cand.Data.IsStolen ? Hearth.RosePale : Hearth.AmberPale;
					Color spInk = cand.Data.IsStolen ? Hearth.Berry : Hearth.Quill;
					Hearth.Tag(b, new Vector2(badgeRight - spW, card.Y + 14), cand.SpecialBadge, spFill, spInk, 0.72f);
				}

				Hearth.InkBold(b, cand.ShownName, new Vector2(tx, card.Y + 14), Hearth.Quill, 0.88f);
				Hearth.Ink(b, cand.ShownSourceLine, new Vector2(tx, card.Y + 42), Hearth.QuillSoft, 0.72f);

				int cy = card.Y + 14 + topH + 12;
				Hearth.Dotted(b, card.X + 14, cy - 6, card.Width - 28);

				Rectangle decBtn = new Rectangle(card.X + 14, cy, 38, 36);
				int resBoxW = cand.ReserveBoxW;
				Rectangle resBox = new Rectangle(decBtn.Right + 6, cy, resBoxW, 36);
				Rectangle incBtn = new Rectangle(resBox.Right + 6, cy, 38, 36);

				Hearth.PressPlate(b, decBtn, "-", hover: Hearth.Hover(decBtn, body), scale: 0.85f);
				Hearth.Bordered(b, resBox, Hearth.Parchment, Hearth.SlipEdge, 6, 2);
				Hearth.InkMiddle(b, cand.ReserveText, resBox, Hearth.Quill, 0.78f);
				Hearth.PressPlate(b, incBtn, "+", hover: Hearth.Hover(incBtn, body), scale: 0.85f);

				hits.Add(decBtn, cand.DecAction, body);
				hits.Add(incBtn, cand.IncAction, body);
				AddFocus(BodyFocusBase + i * 3, decBtn, DecFocusNames[i], body);
				AddFocus(BodyFocusBase + i * 3 + 1, incBtn, IncFocusNames[i], body);

				int payoutY = cy + 46;
				for (int p = 0; p < cand.PayoutLines.Count; p++)
				{
					Hearth.Ink(b, cand.PayoutLines[p], new Vector2(card.X + 14, payoutY), Hearth.QuillSoft, 0.72f);
					payoutY += payoutLh;
				}

				Rectangle submitBtn = submitInline
					? new Rectangle(tr - _submitBtnW, cy, _submitBtnW, 36)
					: new Rectangle(card.X + 14, cy + submitOffsetY, Math.Min(_submitBtnW + 16, card.Width - 28), 36);
				Hearth.PressPlate(b, submitBtn, _submitBtnLabel, primary: canConsign, hover: canConsign && Hearth.Hover(submitBtn, body), disabled: !canConsign, scale: 0.76f);
				hits.Add(submitBtn, cand.SubmitAction, body);
				AddFocus(BodyFocusBase + i * 3 + 2, submitBtn, SubFocusNames[i], body);
			}
			y += cardH + 14;
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12);
	}

	private void DrawHistoryTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = ComputeContentX(body, contentW, compact);
		int y = body.Y + (compact ? 12 : 16) - _scroll.Offset;

		if (_history.Count == 0)
		{
			y = DrawEmptyState(b, x, y, contentW, _emptyHistoryTitle, _emptyHistoryHint);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, y + 12);
			return;
		}

		int lhNote = Hearth.LineHeight(0.74f);
		int badgeRowH = Hearth.LineHeight(0.72f) + 12;
		int metaOffset = 30;
		int headerBlockH = Math.Max(badgeRowH, metaOffset + Hearth.LineHeight(0.72f));
		for (int i = 0; i < _history.Count; i++)
		{
			HistoryCache row = _history[i];
			int noteH = row.NoteLines.Count > 0 ? 10 + row.NoteLines.Count * lhNote : 0;
			int cardH = 14 + headerBlockH + noteH + 12;
			Rectangle card = new Rectangle(x, y, contentW, cardH);
			if (card.Bottom >= body.Y && card.Y <= body.Bottom)
			{
				Hearth.CardSlip(b, card);

				int tx = card.X + 14;
				int tr = card.Right - 14;
				int priceW = Hearth.TagWidth(row.PriceText, 0.74f);
				int outcomeW = Hearth.TagWidth(row.OutcomeText, 0.72f);

				(Color badgeFill, Color badgeInk) = row.Data.IsBust
					? (Hearth.RosePale, Hearth.Berry)
					: row.Data.IsUnsold
						? (Hearth.ParchmentDeep, Hearth.QuillSoft)
						: (Hearth.LeafPale, Hearth.LeafDeep);

				Hearth.Tag(b, new Vector2(tr - priceW, card.Y + 12), row.PriceText, badgeFill, badgeInk, 0.74f);
				if (row.ShowOutcomePill)
				{
					Hearth.Tag(b, new Vector2(tr - priceW - 6 - outcomeW, card.Y + 12), row.OutcomeText, Hearth.Honey, Hearth.Quill, 0.72f);
				}

				Hearth.InkBold(b, row.ShownTitle, new Vector2(tx, card.Y + 14), Hearth.Quill, 0.88f);
				Hearth.Ink(b, row.ShownMetaLine, new Vector2(tx, card.Y + 14 + metaOffset), Hearth.QuillSoft, 0.72f);

				if (row.NoteLines.Count > 0)
				{
					int ny = card.Y + 14 + headerBlockH + 10;
					Hearth.Dotted(b, tx, ny - 6, card.Width - 28);
					for (int n = 0; n < row.NoteLines.Count; n++)
					{
						Hearth.Ink(b, row.NoteLines[n], new Vector2(tx, ny), Hearth.QuillSoft, 0.74f);
						ny += lhNote;
					}
				}
			}
			y += cardH + 14;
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

	private void DrawItemIcon(SpriteBatch b, string? qualifiedId, Rectangle well)
	{
		if (!string.IsNullOrWhiteSpace(qualifiedId) && _itemCache.TryGetValue(qualifiedId, out Item? item) && item != null)
		{
			float scale = well.Width < 56 ? 0.70f : 0.80f;
			item.drawInMenu(b, new Vector2(well.X + (well.Width - 64) / 2f, well.Y + (well.Height - 64) / 2f), scale, 1f, 0.9f, StackDrawType.Hide, Color.White, drawShadow: false);
			return;
		}
		AppIcons.Auction.DrawIn(b, Hearth.Inflate(well, -6));
	}

	private void PreloadItem(string? qualifiedId)
	{
		if (string.IsNullOrWhiteSpace(qualifiedId) || _itemCache.ContainsKey(qualifiedId))
		{
			return;
		}
		try
		{
			_itemCache[qualifiedId] = ItemRegistry.Create(qualifiedId, allowNull: true);
		}
		catch (Exception)
		{
			_itemCache[qualifiedId] = null;
		}
	}

	private static int CalcStep(int minR, int maxR)
	{
		int span = Math.Max(50, maxR - minR);
		int raw = Math.Max(10, span / 12);
		return Math.Max(10, (raw / 10) * 10);
	}

	private void AdjustReserve(ConsignCache cc, int slot, int minR, int maxR, int delta)
	{
		int next = Math.Clamp(cc.ReservePrice + delta, minR, maxR);
		if (next == cc.ReservePrice)
		{
			Game1.playSound("cancel");
			return;
		}
		cc.ReservePrice = next;
		_selectedReserves[slot] = next;
		UpdateReserveText(cc);
		if (_cachedContentW > 0)
		{
			UpdatePayoutLines(cc, _cachedContentW);
		}
		Game1.playSound("shiny4");
	}

	private void UpdateReserveText(ConsignCache cc)
	{
		cc.ReserveText = cc.ReservePrice.ToString("N0") + "g";
		cc.ReserveBoxW = Math.Clamp((int)Hearth.Width(cc.ReserveText, 0.78f) + 22, 92, 148);
		int commission = Math.Max(1, (int)MathF.Round(cc.ReservePrice * 0.10f));
		int net = Math.Max(0, cc.ReservePrice - commission);
		cc.PayoutPreview = Tr.Get("auction.consign.payout", "10% 佣金约 {{fee}}g · 保底实收 {{net}}g", ("fee", commission.ToString("N0")), ("net", net.ToString("N0")));
	}

	private static void UpdatePayoutLines(ConsignCache cc, int contentW)
	{
		cc.PayoutLines.Clear();
		if (string.IsNullOrWhiteSpace(cc.PayoutPreview))
		{
			return;
		}
		int wrapW = Math.Max(120, contentW - 28);
		cc.PayoutLines.AddRange(Hearth.WrapLines(cc.PayoutPreview, wrapW, 0.72f));
	}

	private static void EnsureConsignFocusNames(int count)
	{
		while (DecFocusNames.Count < count)
		{
			int idx = DecFocusNames.Count;
			DecFocusNames.Add("auc_dec_" + idx);
			IncFocusNames.Add("auc_inc_" + idx);
			SubFocusNames.Add("auc_sub_" + idx);
		}
	}

	private void SubmitConsign(ConsignCache cc)
	{
		if (!_overview.CanTriggerConsign || Ctx.AuctionConsign == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("auction.consign.unavailable", "当前时段暂未开放寄拍提交"), ok: false);
			return;
		}
		AuctionBidActionResult res = Ctx.AuctionConsign(cc.Data.InventorySlot, cc.ReservePrice);
		Game1.playSound(res.Ok ? "coin" : "cancel");
		SetFeedback(string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("auction.consign.okFallback", "已提交沙龙寄拍托管！") : Tr.Get("auction.consign.fail", "寄拍提交失败"))
			: res.Message, res.Ok);
		if (res.Ok)
		{
			Reload();
		}
	}

	private void TriggerHeaderCta()
	{
		if (_overview.IsAuctionLive && _atLiveStage)
		{
			TriggerQuickBid();
			return;
		}
		TriggerJoinOrStartPreview();
	}

	private void TriggerJoinOrStartPreview()
	{
		if (Ctx.AuctionPlaceBid == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("auction.start.fail", "当前缺少有效场地或可用拍品。"), ok: false);
			return;
		}
		AuctionBidActionResult res = Ctx.AuctionPlaceBid(JoinOrStartPreviewCode);
		Game1.playSound(res.Ok ? "bigSelect" : "cancel");
		if (!res.Ok)
		{
			SetFeedback(string.IsNullOrWhiteSpace(res.Message)
				? Tr.Get("auction.start.fail", "当前缺少有效场地或可用拍品。")
				: res.Message, ok: false);
			Reload();
		}
		else if (Game1.activeClickableMenu is ShellMenu)
		{
			SetFeedback(res.Message, ok: true);
			Reload();
		}
	}

	private void TriggerQuickBid()
	{
		if (!_overview.IsAuctionLive || Ctx.AuctionPlaceBid == null)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("auction.bid.notLive", "当前没有正在进行中的拍卖轮次"), ok: false);
			return;
		}
		AuctionBidActionResult res = Ctx.AuctionPlaceBid(10);
		Game1.playSound(res.Ok ? "coin" : "cancel");
		SetFeedback(string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("auction.bid.okFallback", "已送出 +10% 快速出价！") : Tr.Get("auction.bid.fail", "暂无法完成出价"))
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
		_shownTabs[0] = Hearth.Truncate(Tr.Get("auction.tab.preview", "拍品预展"), tabW - 14, tabScale);
		_shownTabs[1] = Hearth.Truncate(Tr.Get("auction.tab.consign", "委托寄拍"), tabW - 14, tabScale);
		_shownTabs[2] = Hearth.Truncate(Tr.Get("auction.tab.history", "成交档案"), tabW - 14, tabScale);

		string venue = string.IsNullOrWhiteSpace(_overview.VenueName) ? Tr.Get("auction.venue.default", "社区中心沙龙") : ShellText.Clean(_overview.VenueName);
		string sched = string.IsNullOrWhiteSpace(_overview.NextScheduleLabel)
			? Tr.Get("auction.schedule.default", "周六 20:00")
			: ShellText.Clean(_overview.NextScheduleLabel);
		string rawVenue = _overview.IsAuctionLive
			? Tr.Get("auction.header.live", "今日进行中 · {{venue}}", ("venue", venue))
			: sched + " · " + venue;
		string rawStats = Tr.Get("auction.header.stats", "累计 {{n}} 场 · 抽成 {{c}}g", ("n", _overview.TotalAuctions), ("c", _overview.TotalCommission.ToString("N0")));
		_hasHeaderCta = Ctx.AuctionPlaceBid != null;
		_quickBidLabel = _overview.IsAuctionLive
			? (_atLiveStage
				? Tr.Get("auction.header.quickBid", "快速出价 +10%")
				: Tr.Get("auction.phase.live", "热拍竞价"))
			: Tr.Get("auction.phase.preview", "开场预展");

		if (compact)
		{
			_shownHeaderVenueText = Hearth.Truncate(rawVenue, Math.Max(80, contentW), 0.78f);
			if (_hasHeaderCta)
			{
				_quickBidBtnW = Math.Clamp((int)Hearth.Width(_quickBidLabel, 0.72f) + 28, 96, Math.Max(96, contentW / 2 - 8));
				_shownHeaderStatsText = Hearth.Truncate(rawStats, Math.Max(60, contentW - _quickBidBtnW - 10), 0.72f);
			}
			else
			{
				_quickBidBtnW = 0;
				_shownHeaderStatsText = Hearth.Truncate(rawStats, Math.Max(80, contentW), 0.72f);
			}
			_showDesktopStats = false;
		}
		else
		{
			_quickBidBtnW = _hasHeaderCta ? Math.Clamp((int)Hearth.Width(_quickBidLabel, 0.76f) + 28, 120, 180) : 0;
			int rightUsed = _quickBidBtnW > 0 ? _quickBidBtnW + 10 : 0;
			int statsMaxTextW = Math.Max(60, contentW - rightUsed - 160 - 18);
			_shownHeaderStatsText = Hearth.Truncate(rawStats, statsMaxTextW, 0.72f);
			int statsW = Hearth.TagWidth(_shownHeaderStatsText, 0.72f);
			_showDesktopStats = contentW - rightUsed - statsW > 140;
			if (_showDesktopStats)
			{
				rightUsed += statsW + 10;
			}
			int venueAvailW = Math.Max(100, contentW - rightUsed - 8);
			_shownHeaderVenueText = Hearth.Truncate(rawVenue, Math.Max(60, venueAvailW - 18), 0.76f);
		}

		_consignGuideTitle = Hearth.Truncate(Tr.Get("auction.consign.guideTitle", "寄拍托管与佣金说明"), contentW - 28, 0.86f);
		string guideBody = _overview.CanTriggerConsign
			? Tr.Get("auction.consign.guideOpen", "提交的物品将在开拍前暂存于拍卖行托管；成交扣除 10% 沙龙佣金，流拍后自动退回。")
			: Tr.Get("auction.consign.guideClosed", "当前沙龙托管窗口尚未开启或已在筹备中，请于开拍前完成委托寄拍。");
		_consignGuideLines.Clear();
		_consignGuideLines.AddRange(Hearth.WrapLines(guideBody, Math.Max(120, contentW - 28), 0.74f));

		_submitBtnLabel = Tr.Get("auction.consign.submit", "提交寄拍");
		_submitBtnW = Math.Clamp((int)Hearth.Width(_submitBtnLabel, 0.76f) + 26, 98, 160);

		_emptyCatalogTitle = Hearth.Truncate(Tr.Get("auction.empty.previewTitle", "本期拍品清单暂未上架"), contentW - 36, 0.92f);
		_emptyCatalogHint.Clear();
		_emptyCatalogHint.AddRange(Hearth.WrapLines(
			Tr.Get("auction.empty.previewHint", "每周六 20:00 镇上将在社区中心（未修复时改于星落餐吧）举行沙龙拍卖，届时可查看村民与玩家寄拍的珍品。"),
			Math.Max(120, contentW - 36), 0.76f));

		_emptyConsignTitle = Hearth.Truncate(Tr.Get("auction.empty.consignTitle", "背包里暂时没有可寄拍的物品"), contentW - 36, 0.92f);
		_emptyConsignHint.Clear();
		_emptyConsignHint.AddRange(Hearth.WrapLines(
			Tr.Get("auction.empty.consignHint", "把矿物、古物、手工酿造或稀有作物带在身上再来此页，即可设定保留价委托沙龙寄拍。"),
			Math.Max(120, contentW - 36), 0.76f));

		_emptyHistoryTitle = Hearth.Truncate(Tr.Get("auction.empty.historyTitle", "尚无成交档案记录"), contentW - 36, 0.92f);
		_emptyHistoryHint.Clear();
		_emptyHistoryHint.AddRange(Hearth.WrapLines(
			Tr.Get("auction.empty.historyHint", "历届拍卖的落槌成交、流拍退还与突发治安风波，都会在这里记成一本小账。"),
			Math.Max(120, contentW - 36), 0.76f));

		int wellSize = compact ? 52 : 60;
		int storyWrapW = Math.Max(120, contentW - 28);

		for (int i = 0; i < _catalog.Count; i++)
		{
			CatalogCache row = _catalog[i];
			int statusW = Hearth.TagWidth(row.StatusPill, 0.72f);
			int availTextW = Math.Max(70, contentW - wellSize - 42 - statusW - 12);
			row.ShownTitle = Hearth.Truncate(row.Title, availTextW, 0.90f);
			row.ShownMetaLine = Hearth.Truncate(row.MetaLine, availTextW, 0.72f);
			row.ShownWhisperText = row.WhisperText.Length > 0 ? Hearth.Truncate(row.WhisperText, Math.Max(70, contentW / 3), 0.72f) : "";
			row.StoryLines.Clear();
			if (!string.IsNullOrWhiteSpace(row.Data.StoryHint))
			{
				row.StoryLines.AddRange(Hearth.WrapLines(ShellText.Clean(row.Data.StoryHint), storyWrapW, 0.74f));
			}
		}

		int consignWellSize = compact ? 52 : 58;
		for (int i = 0; i < _candidates.Count; i++)
		{
			ConsignCache cand = _candidates[i];
			int badgeW = (cand.StackBadge.Length > 0 ? Hearth.TagWidth(cand.StackBadge, 0.72f) + 6 : 0)
				+ (cand.SpecialBadge.Length > 0 ? Hearth.TagWidth(cand.SpecialBadge, 0.72f) + 6 : 0);
			int availTextW = Math.Max(70, contentW - consignWellSize - 42 - badgeW);
			cand.ShownName = Hearth.Truncate(cand.Name, availTextW, 0.88f);
			cand.ShownSourceLine = Hearth.Truncate(cand.SourceLine, availTextW, 0.72f);
			UpdatePayoutLines(cand, contentW);
		}

		for (int i = 0; i < _history.Count; i++)
		{
			HistoryCache row = _history[i];
			int priceW = Hearth.TagWidth(row.PriceText, 0.74f);
			int outcomeW = Hearth.TagWidth(row.OutcomeText, 0.72f);
			row.ShowOutcomePill = !row.Data.IsBust && !row.Data.IsUnsold && (contentW - 28 - priceW - 6 - outcomeW > 110);
			int rightPillsW = priceW + (row.ShowOutcomePill ? 6 + outcomeW : 0);
			int availTextW = Math.Max(70, contentW - 28 - rightPillsW - 10);
			row.ShownTitle = Hearth.Truncate(row.Title, availTextW, 0.88f);
			row.ShownMetaLine = Hearth.Truncate(row.MetaLine, availTextW, 0.72f);
			row.NoteLines.Clear();
			if (!string.IsNullOrWhiteSpace(row.Data.DryHumorNote))
			{
				row.NoteLines.AddRange(Hearth.WrapLines(ShellText.Clean(row.Data.DryHumorNote), storyWrapW, 0.74f));
			}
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
