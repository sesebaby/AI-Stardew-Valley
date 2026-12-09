using System;
using AISV.Core.Auction;
using AISV.Core.Text;
using AISV.UI.Apps;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Auction;

/// <summary>
/// 拍卖沙龙左上角实时竞拍木牌横幅（默认 X=16, Y=16；顶部工具栏占顶时自动下移避让，W=clamp(0.42*VW, 420..560)）。
/// 完全避让右上角星露谷时钟与金币 HUD，采用 Warm Hearth 双层木框黄铜铆钉卡片与零堆分配缓存。
/// </summary>
public sealed class AuctionHudOverlay
{
	public const int AnchorX = 16;
	public const int AnchorY = 16;

	private static readonly int[] BidPercents = { 10, 25, 50 };

	private readonly Rectangle[] _buttonRects = new Rectangle[4];
	private readonly bool[] _buttonDisabled = new bool[4];
	private readonly string[] _buttonLabels = new string[4];

	private AuctionHudSnapshot _snapshot = AuctionHudSnapshot.Empty;
	private Rectangle _outerBounds;
	private Rectangle _innerBounds;

	private string _cachedItemId = "";
	private Item? _cachedItem;

	private string _cachedLotTitle = "";
	private string _cachedLotItemId = "";
	private float _maxSecondsObserved = 15f;

	private int _cachedW = -1;
	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);
	private string _cachedPhaseRaw = "";
	private string _cachedPhaseText = "";
	private string _cachedReserveText = "";
	private bool _cachedReserveMet;
	private string _cachedWhisperText = "";
	private bool _cachedIsStolen;
	private bool _cachedIsUnderground;

	private int _cachedPlayerMoney = -1;
	private bool _cachedEscrow;
	private string _cachedMoneyText = "";

	private string _cachedTitleRaw = "";
	private string _cachedTitleText = "";
	private int _cachedCurBid = -1;
	private int _cachedMinBid = -1;
	private string _cachedCurBidText = "";
	private string _cachedBidderRaw = "";
	private string _cachedSourceRaw = "";
	private string _cachedBidderLine = "";

	private int _cachedTenths = -1;
	private string _cachedSecondsText = "0.0s";

	private string _cachedTickerRaw = "";
	private string _cachedBiddersRaw = "";
	private string _cachedStoryRaw = "";
	private string _cachedTickerText = "";

	private string _feedbackText = "";
	private bool _feedbackOk = true;
	private float _feedbackRemaining;

	private int _selectedButton = -1;

	public AuctionHudOverlay(
		Func<AuctionHudSnapshot>? getSnapshot = null,
		Func<int, AuctionBidActionResult>? onPlaceBid = null,
		Action? onPass = null)
	{
		GetSnapshot = getSnapshot;
		OnPlaceBid = onPlaceBid;
		OnPass = onPass;
	}

	public Func<AuctionHudSnapshot>? GetSnapshot { get; set; }

	public Func<int, AuctionBidActionResult>? OnPlaceBid { get; set; }

	public Action? OnPass { get; set; }

	public bool IsActive => _snapshot.IsActive;

	public Rectangle Bounds => _outerBounds;

	public void SetSnapshot(AuctionHudSnapshot? snapshot)
	{
		AuctionHudSnapshot next = snapshot ?? AuctionHudSnapshot.Empty;
		string nextTitle = next.LotTitle ?? "";
		string nextItemId = next.QualifiedItemId ?? "";
		if (!string.Equals(_cachedLotTitle, nextTitle, StringComparison.Ordinal)
			|| !string.Equals(_cachedLotItemId, nextItemId, StringComparison.Ordinal))
		{
			_cachedLotTitle = nextTitle;
			_cachedLotItemId = nextItemId;
			_maxSecondsObserved = Math.Max(10f, next.SecondsRemaining);
			_selectedButton = next.IsPlayerTurnPending ? 0 : -1;
		}
		else if (next.SecondsRemaining > _maxSecondsObserved)
		{
			_maxSecondsObserved = next.SecondsRemaining;
		}
		_snapshot = next;
		if (!next.IsActive)
		{
			_outerBounds = Rectangle.Empty;
			_innerBounds = Rectangle.Empty;
		}
	}

	public void Update(double dtSeconds, AuctionHudSnapshot? snapshot = null)
	{
		if (snapshot != null)
		{
			SetSnapshot(snapshot);
		}
		else if (GetSnapshot != null)
		{
			SetSnapshot(GetSnapshot());
		}

		float dt = dtSeconds <= 0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds)
			? 0f
			: (float)Math.Min(dtSeconds, 0.25);
		if (dt > 0f && _feedbackRemaining > 0f)
		{
			_feedbackRemaining = MathF.Max(0f, _feedbackRemaining - dt);
		}
	}

	public void Draw(SpriteBatch b) => Draw(b, null);

	public void Draw(SpriteBatch b, AuctionHudSnapshot? snapshot)
	{
		if (snapshot != null)
		{
			SetSnapshot(snapshot);
		}
		if (!_snapshot.IsActive || Game1.smallFont == null)
		{
			return;
		}

		string prevSkin = Hearth.PushSkin("cottage");
		try
		{
			int vw = Math.Max(320, Game1.uiViewport.Width);
			int cardW = Math.Clamp((int)(vw * 0.42f), 420, 560);
			int anchorY = ResolveAnchorY(cardW);
			EnsureCachedStrings(cardW);

			int headerH = Math.Max(42, Hearth.LineHeight(0.72f) + 10);
			int wellSize = 52;
			int line2OffsetY = Math.Max(34, Hearth.LineHeight(0.86f) + 2);
			int barOffsetY = 10 + Math.Max(wellSize, line2OffsetY + 30) + 8;
			int barH = 12;
			int secTextBottomOffsetY = barOffsetY - 4 + Hearth.LineHeight(0.72f);
			int tickerOffsetY = Math.Max(barOffsetY + barH, secTextBottomOffsetY) + 6;
			int tickerH = Hearth.LineHeight(0.72f);
			int innerH = tickerOffsetY + tickerH + 10;
			int btnRowH = 40;
			int cardH = 11 + headerH + 6 + innerH + 8 + btnRowH + 11;

			_outerBounds = new Rectangle(AnchorX, anchorY, cardW, cardH);
			_innerBounds = new Rectangle(AnchorX + 12, anchorY + 11 + headerH + 6, cardW - 24, innerH);

			// 1. 投影与双层木框黄铜铆钉外框
			Hearth.CastShadow(b, _outerBounds, 10, 4);
			Hearth.Bordered(b, _outerBounds, Hearth.Wood, Hearth.Bark, 10, 4);

			Rectangle brassRim = Hearth.Inflate(_outerBounds, -5);
			Color trimColor = Hearth.Amber * 0.85f;
			Hearth.Fill(b, new Rectangle(brassRim.X, brassRim.Y, brassRim.Width, 2), trimColor);
			Hearth.Fill(b, new Rectangle(brassRim.X, brassRim.Bottom - 2, brassRim.Width, 2), trimColor);
			Hearth.Fill(b, new Rectangle(brassRim.X, brassRim.Y, 2, brassRim.Height), trimColor);
			Hearth.Fill(b, new Rectangle(brassRim.Right - 2, brassRim.Y, 2, brassRim.Height), trimColor);

			DrawCornerRivet(b, _outerBounds.X + 7, _outerBounds.Y + 7);
			DrawCornerRivet(b, _outerBounds.Right - 11, _outerBounds.Y + 7);
			DrawCornerRivet(b, _outerBounds.X + 7, _outerBounds.Bottom - 11);
			DrawCornerRivet(b, _outerBounds.Right - 11, _outerBounds.Bottom - 11);

			// 2. 顶部状态栏（阶段标签 / 暗市标签 / 保留价状态 / 玩家金币）
			int hy = _outerBounds.Y + 10;
			int hx = _outerBounds.X + 12;
			int rightEdge = _outerBounds.Right - 12;
			int moneyW = Hearth.TagWidth(_cachedMoneyText, 0.70f);
			int moneyX = rightEdge - moneyW;

			Rectangle phaseTag = Hearth.Tag(b, new Vector2(hx, hy), _cachedPhaseText, Hearth.Honey, Hearth.Quill, 0.70f);
			hx = phaseTag.Right + 6;

			if (_cachedWhisperText.Length > 0 && hx + Hearth.TagWidth(_cachedWhisperText, 0.70f) + 6 <= moneyX)
			{
				Color whisperFill = _snapshot.IsStolenWhisper ? Hearth.Berry : Hearth.Rust;
				Rectangle wTag = Hearth.Tag(b, new Vector2(hx, hy), _cachedWhisperText, whisperFill, Hearth.Slip, 0.70f);
				hx = wTag.Right + 6;
			}

			int reserveW = Hearth.TagWidth(_cachedReserveText, 0.70f);
			Hearth.Tag(b, new Vector2(moneyX, hy), _cachedMoneyText, Hearth.Parchment, Hearth.Quill, 0.70f);
			if (moneyX - 6 - reserveW >= hx)
			{
				Color resFill = _snapshot.ReserveMet ? Hearth.LeafPale : Hearth.ParchmentDeep;
				Color resInk = _snapshot.ReserveMet ? Hearth.LeafDeep : Hearth.QuillSoft;
				Hearth.Tag(b, new Vector2(moneyX - 6 - reserveW, hy), _cachedReserveText, resFill, resInk, 0.70f);
			}

			// 3. 内嵌羊皮纸拍品主卡片
			Hearth.CardSlip(b, _innerBounds, fill: Hearth.Slip);
			Rectangle well = new Rectangle(_innerBounds.X + 10, _innerBounds.Y + 10, wellSize, wellSize);
			Hearth.Bordered(b, well, Hearth.ParchmentDeep, Hearth.SlipEdge, 8, 2);
			DrawLotIcon(b, well);

			int tx = well.Right + 10;
			int tr = _innerBounds.Right - 10;
			int curBidW = Hearth.TagWidth(_cachedCurBidText, 0.74f);
			Hearth.InkBold(b, _cachedTitleText, new Vector2(tx, well.Y + 2), Hearth.Quill, 0.86f);
			Hearth.Tag(b, new Vector2(tr - curBidW, well.Y - 1), _cachedCurBidText, Hearth.AmberPale, Hearth.Quill, 0.74f);

			int line2Y = well.Y + line2OffsetY;
			Hearth.Ink(b, _cachedBidderLine, new Vector2(tx, line2Y), Hearth.QuillSoft, 0.72f);

			// 4. 平滑倒计时槽（Leaf -> Amber -> Berry）
			int barY = Math.Max(well.Bottom, line2Y + 30) + 8;
			int secW = Math.Max(46, (int)MathF.Ceiling(Hearth.Width(_cachedSecondsText, 0.72f)) + 8);
			Rectangle barRect = new Rectangle(_innerBounds.X + 10, barY, Math.Max(80, _innerBounds.Width - 20 - secW), barH);
			float ratio = Math.Clamp(_snapshot.SecondsRemaining / Math.Max(1f, _maxSecondsObserved), 0f, 1f);
			Color meterColor = ratio > 0.5f
				? Color.Lerp(Hearth.Amber, Hearth.Leaf, (ratio - 0.5f) * 2f)
				: Color.Lerp(Hearth.Berry, Hearth.Amber, ratio * 2f);
			Hearth.Gauge(b, barRect, ratio, meterColor);
			Hearth.Ink(b, _cachedSecondsText, new Vector2(barRect.Right + 8, barY - 4), ratio < 0.25f ? Hearth.Berry : Hearth.QuillSoft, 0.72f);

			// 5. 冷幽默现场播报条
			int tickerY = Math.Max(barRect.Bottom, barY - 4 + Hearth.LineHeight(0.72f)) + 6;
			Hearth.Ink(b, _cachedTickerText, new Vector2(_innerBounds.X + 10, tickerY), Hearth.QuillSoft, 0.72f);

			// 6. 底部紧凑竞拍按钮条
			int btnY = _innerBounds.Bottom + 8;
			int gap = 8;
			int btnW = (_outerBounds.Width - 24 - gap * 3) / 4;
			for (int i = 0; i < 4; i++)
			{
				Rectangle br = new Rectangle(_outerBounds.X + 12 + i * (btnW + gap), btnY, btnW, btnRowH);
				_buttonRects[i] = br;
				bool disabled = IsButtonDisabled(i);
				_buttonDisabled[i] = disabled;
				bool hover = !disabled && (Hearth.Hover(br) || _selectedButton == i);
				Hearth.PressPlate(b, br, _buttonLabels[i], primary: i == 0 && !disabled, hover: hover, disabled: disabled, scale: 0.74f);
				if (_selectedButton == i && !disabled)
				{
					Rectangle focusRing = Hearth.Inflate(br, 2);
					Hearth.Fill(b, new Rectangle(focusRing.X, focusRing.Y, focusRing.Width, 2), Hearth.AmberPale);
					Hearth.Fill(b, new Rectangle(focusRing.X, focusRing.Bottom - 2, focusRing.Width, 2), Hearth.AmberPale);
				}
			}

			// 7. 临时操作反馈条
			if (_feedbackRemaining > 0f && _feedbackText.Length > 0)
			{
				float alpha = Math.Clamp(_feedbackRemaining / 0.35f, 0f, 1f);
				Rectangle fbRect = new Rectangle(AnchorX, _outerBounds.Bottom + 6, Math.Min(cardW, Math.Max(220, (int)Hearth.Width(_feedbackText, 0.74f) + 28)), Hearth.LineHeight(0.74f) + 14);
				Color fill = (_feedbackOk ? Hearth.LeafPale : Hearth.RosePale) * alpha;
				Color ink = (_feedbackOk ? Hearth.LeafDeep : Hearth.Berry) * alpha;
				Hearth.Bordered(b, fbRect, fill, Hearth.Bark * alpha, 8, 2);
				Hearth.InkMiddle(b, _feedbackText, fbRect, ink, 0.74f);
			}
		}
		finally
		{
			Hearth.UseSkin(prevSkin);
		}
	}

	public bool TryClick(int mouseX, int mouseY)
	{
		if (!_snapshot.IsActive || !_outerBounds.Contains(mouseX, mouseY))
		{
			return false;
		}
		for (int i = 0; i < 4; i++)
		{
			if (_buttonRects[i].Contains(mouseX, mouseY))
			{
				ActivateButton(i);
				return true;
			}
		}
		return true;
	}

	public bool HandleKeyPress(Keys key)
	{
		if (!_snapshot.IsActive || !_snapshot.IsPlayerTurnPending)
		{
			return false;
		}
		int idx = key switch
		{
			Keys.D1 or Keys.NumPad1 => 0,
			Keys.D2 or Keys.NumPad2 => 1,
			Keys.D3 or Keys.NumPad3 => 2,
			Keys.D4 or Keys.NumPad4 => 3,
			_ => -1
		};
		if (idx < 0)
		{
			return false;
		}
		ActivateButton(idx);
		return true;
	}

	public bool HandleGamepadButton(Buttons button)
	{
		if (!_snapshot.IsActive || !_snapshot.IsPlayerTurnPending)
		{
			return false;
		}
		if (button == Buttons.DPadLeft)
		{
			_selectedButton = _selectedButton <= 0 ? 3 : _selectedButton - 1;
			Game1.playSound("shiny4");
			return true;
		}
		if (button == Buttons.DPadRight)
		{
			_selectedButton = (_selectedButton + 1) % 4;
			Game1.playSound("shiny4");
			return true;
		}
		if (button == Buttons.A && _selectedButton >= 0 && _selectedButton < 4)
		{
			ActivateButton(_selectedButton);
			return true;
		}
		return false;
	}

	private bool IsButtonDisabled(int index)
	{
		if (!_snapshot.IsActive || !_snapshot.IsPlayerTurnPending)
		{
			return true;
		}
		if (index == 3)
		{
			return false;
		}
		int needed = CalcIncrementBid(BidPercents[index]);
		return _snapshot.PlayerMoney < needed;
	}

	private int CalcIncrementBid(int percent)
	{
		int baseBid = Math.Max(_snapshot.CurrentBid, _snapshot.MinimumNextBid);
		if (_snapshot.CurrentBid <= 0)
		{
			return Math.Max(1, _snapshot.MinimumNextBid);
		}
		int step = Math.Max(1, (int)MathF.Ceiling(baseBid * (percent / 100f)));
		return Math.Max(_snapshot.MinimumNextBid, _snapshot.CurrentBid + step);
	}

	private void ActivateButton(int index)
	{
		if (IsButtonDisabled(index))
		{
			Game1.playSound("cancel");
			ShowFeedback(
				!_snapshot.IsPlayerTurnPending
					? Tr.Get("auction.hud.waitTurn", "请等待拍卖师轮到你叫价")
					: Tr.Get("auction.hud.noMoney", "手头金币不足本次加价"),
				ok: false);
			return;
		}

		if (index == 3)
		{
			Game1.playSound("smallDeSelect");
			OnPass?.Invoke();
			ShowFeedback(Tr.Get("auction.hud.passed", "本轮选择让拍观望"), ok: true);
			return;
		}

		int pct = BidPercents[index];
		AuctionBidActionResult? res = OnPlaceBid?.Invoke(pct);
		if (res == null)
		{
			Game1.playSound("coin");
			return;
		}
		Game1.playSound(res.Ok ? "coin" : "cancel");
		if (!string.IsNullOrWhiteSpace(res.Message))
		{
			ShowFeedback(res.Message, res.Ok);
		}
	}

	private void ShowFeedback(string text, bool ok)
	{
		_feedbackText = Hearth.Truncate(text, Math.Max(180, _outerBounds.Width - 28), 0.74f);
		_feedbackOk = ok;
		_feedbackRemaining = 2.2f;
	}

	private void DrawLotIcon(SpriteBatch b, Rectangle well)
	{
		string id = _snapshot.QualifiedItemId ?? "";
		if (!string.Equals(_cachedItemId, id, StringComparison.Ordinal))
		{
			_cachedItemId = id;
			_cachedItem = string.IsNullOrWhiteSpace(id) ? null : ItemRegistry.Create(id, allowNull: true);
		}
		if (_cachedItem != null)
		{
			_cachedItem.drawInMenu(b, new Vector2(well.X + (well.Width - 64) / 2f, well.Y + (well.Height - 64) / 2f), 0.72f, 1f, 0.9f, StackDrawType.Hide, Color.White, drawShadow: false);
		}
		else
		{
			AppIcons.Auction.DrawIn(b, Hearth.Inflate(well, -6));
		}
	}

	private static int ResolveAnchorY(int cardW)
	{
		int anchorY = AnchorY;
		var menus = Game1.onScreenMenus;
		if (menus == null)
		{
			return anchorY;
		}
		int halfH = Math.Max(1, Game1.uiViewport.Height) / 2;
		for (int i = 0; i < menus.Count; i++)
		{
			if (menus[i] is Toolbar toolbar && toolbar.buttons != null && toolbar.buttons.Count > 0)
			{
				Rectangle first = toolbar.buttons[0].bounds;
				if (first.Top < halfH && first.Left - 24 < AnchorX + cardW + 8)
				{
					anchorY = Math.Max(anchorY, toolbar.buttons[^1].bounds.Bottom + 40);
				}
			}
		}
		return anchorY;
	}

	private static void DrawCornerRivet(SpriteBatch b, int x, int y)
	{
		Hearth.Fill(b, new Rectangle(x, y, 4, 4), Hearth.Amber);
		Hearth.Fill(b, new Rectangle(x, y, 2, 2), Hearth.AmberPale);
	}

	private void EnsureCachedStrings(int cardW)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		bool layoutChanged = _cachedW != cardW || _cachedLang != lang;
		if (layoutChanged)
		{
			_cachedW = cardW;
			_cachedLang = lang;
			_buttonLabels[0] = "+10%";
			_buttonLabels[1] = "+25%";
			_buttonLabels[2] = Tr.Get("auction.hud.bid50", "加码 +50%");
			_buttonLabels[3] = Tr.Get("auction.hud.pass", "让拍");
		}

		bool moneyChanged = layoutChanged || _cachedPlayerMoney != _snapshot.PlayerMoney || _cachedEscrow != _snapshot.PlayerHasEscrow;
		if (moneyChanged)
		{
			_cachedPlayerMoney = _snapshot.PlayerMoney;
			_cachedEscrow = _snapshot.PlayerHasEscrow;
			string g = _snapshot.PlayerMoney.ToString("N0") + "g";
			string rawMoney = _snapshot.PlayerHasEscrow
				? g + " · " + Tr.Get("auction.hud.escrow", "托管中")
				: g;
			int maxMoneyTextW = Math.Max(80, (cardW - 24) * 44 / 100 - 18);
			_cachedMoneyText = Hearth.Truncate(rawMoney, maxMoneyTextW, 0.70f);
		}

		bool phaseChanged = layoutChanged || !string.Equals(_cachedPhaseRaw, _snapshot.PhaseLabel, StringComparison.Ordinal);
		bool whisperChanged = layoutChanged || _cachedIsStolen != _snapshot.IsStolenWhisper || _cachedIsUnderground != _snapshot.IsUnderground;
		if (phaseChanged)
		{
			_cachedPhaseRaw = _snapshot.PhaseLabel ?? "";
		}
		if (whisperChanged)
		{
			_cachedIsStolen = _snapshot.IsStolenWhisper;
			_cachedIsUnderground = _snapshot.IsUnderground;
		}
		if (phaseChanged || whisperChanged || moneyChanged)
		{
			int innerTopW = cardW - 24;
			int moneyW = Hearth.TagWidth(_cachedMoneyText, 0.70f);
			int leftBudget = Math.Max(60, innerTopW - moneyW - 6);
			string rawPhase = string.IsNullOrWhiteSpace(_cachedPhaseRaw)
				? Tr.Get("auction.hud.defaultPhase", "周末拍卖沙龙")
				: _cachedPhaseRaw;
			string rawWhisper = _cachedIsStolen
				? Tr.Get("auction.hud.stolen", "来路可疑")
				: _cachedIsUnderground
					? Tr.Get("auction.hud.underground", "暗市流转")
					: "";
			if (rawWhisper.Length > 0)
			{
				int desiredWhisperTagW = Hearth.TagWidth(rawWhisper, 0.70f);
				int reservedWhisperTagW = Math.Min(desiredWhisperTagW, Math.Max(56, leftBudget * 45 / 100));
				int phaseMaxTagW = Math.Clamp(leftBudget - 6 - reservedWhisperTagW, 56, 158);
				_cachedPhaseText = Hearth.Truncate(rawPhase, Math.Max(20, phaseMaxTagW - 18), 0.70f);
				int actualPhaseTagW = Hearth.TagWidth(_cachedPhaseText, 0.70f);
				int whisperMaxTagW = Math.Max(36, leftBudget - 6 - actualPhaseTagW);
				_cachedWhisperText = Hearth.Truncate(rawWhisper, Math.Max(14, whisperMaxTagW - 18), 0.70f);
			}
			else
			{
				int phaseMaxTagW = Math.Min(158, leftBudget);
				_cachedPhaseText = Hearth.Truncate(rawPhase, Math.Max(20, phaseMaxTagW - 18), 0.70f);
				_cachedWhisperText = "";
			}
		}

		if (layoutChanged || _cachedReserveMet != _snapshot.ReserveMet)
		{
			_cachedReserveMet = _snapshot.ReserveMet;
			_cachedReserveText = _snapshot.ReserveMet
				? Tr.Get("auction.hud.reserveMet", "已达保留价")
				: Tr.Get("auction.hud.reserveUnmet", "未达保留价");
		}

		bool curBidChanged = layoutChanged || _cachedCurBid != _snapshot.CurrentBid || _cachedMinBid != _snapshot.MinimumNextBid;
		if (curBidChanged)
		{
			_cachedCurBid = _snapshot.CurrentBid;
			_cachedMinBid = _snapshot.MinimumNextBid;
			_cachedCurBidText = _snapshot.CurrentBid > 0
				? _snapshot.CurrentBid.ToString("N0") + "g"
				: Tr.Get("auction.hud.opening", "起拍 {{g}}g", ("g", _snapshot.MinimumNextBid.ToString("N0")));
		}

		int innerW = cardW - 24;
		int curBidW = Hearth.TagWidth(_cachedCurBidText, 0.74f);
		int titleMaxW = Math.Max(80, innerW - 72 - curBidW - 18);
		if (curBidChanged || !string.Equals(_cachedTitleRaw, _snapshot.LotTitle, StringComparison.Ordinal))
		{
			_cachedTitleRaw = _snapshot.LotTitle ?? "";
			string title = string.IsNullOrWhiteSpace(_cachedTitleRaw) ? Tr.Get("auction.hud.lotFallback", "神秘拍品") : _cachedTitleRaw;
			_cachedTitleText = Hearth.Truncate(title, titleMaxW, 0.86f);
		}

		int line2OffsetY = Math.Max(34, Hearth.LineHeight(0.86f) + 2);
		int curBidTagBottomOffset = -1 + Hearth.LineHeight(0.74f) + 10;
		int bidderMaxW = line2OffsetY < curBidTagBottomOffset
			? Math.Max(90, innerW - 82 - curBidW - 8)
			: Math.Max(90, innerW - 82);
		if (curBidChanged || !string.Equals(_cachedBidderRaw, _snapshot.HighestBidderName, StringComparison.Ordinal) || !string.Equals(_cachedSourceRaw, _snapshot.LotSourceTag, StringComparison.Ordinal))
		{
			_cachedBidderRaw = _snapshot.HighestBidderName ?? "";
			_cachedSourceRaw = _snapshot.LotSourceTag ?? "";
			string bidder = string.IsNullOrWhiteSpace(_cachedBidderRaw)
				? Tr.Get("auction.hud.noBid", "暂无领先者")
				: Tr.Get("auction.hud.leading", "领先: {{who}}", ("who", _cachedBidderRaw));
			string line = string.IsNullOrWhiteSpace(_cachedSourceRaw)
				? bidder
				: bidder + " · " + _cachedSourceRaw;
			_cachedBidderLine = Hearth.Truncate(line, bidderMaxW, 0.72f);
		}

		int tenths = Math.Max(0, (int)MathF.Ceiling(_snapshot.SecondsRemaining * 10f));
		if (_cachedTenths != tenths)
		{
			_cachedTenths = tenths;
			_cachedSecondsText = $"{tenths / 10}.{tenths % 10}s";
		}

		if (layoutChanged
			|| !string.Equals(_cachedTickerRaw, _snapshot.DryHumorTicker, StringComparison.Ordinal)
			|| !string.Equals(_cachedBiddersRaw, _snapshot.BiddersSummary, StringComparison.Ordinal)
			|| !string.Equals(_cachedStoryRaw, _snapshot.StoryHint, StringComparison.Ordinal))
		{
			_cachedTickerRaw = _snapshot.DryHumorTicker ?? "";
			_cachedBiddersRaw = _snapshot.BiddersSummary ?? "";
			_cachedStoryRaw = _snapshot.StoryHint ?? "";
			string rawTicker = !string.IsNullOrWhiteSpace(_cachedTickerRaw)
				? _cachedTickerRaw
				: !string.IsNullOrWhiteSpace(_cachedBiddersRaw)
					? _cachedBiddersRaw
					: _cachedStoryRaw;
			if (rawTicker.Length == 0)
			{
				rawTicker = Tr.Get("auction.hud.defaultTicker", "沙龙灯光暖黄，大家正屏息看着拍卖台。");
			}
			_cachedTickerText = Hearth.Truncate(rawTicker, Math.Max(100, innerW - 20), 0.72f);
		}
	}
}
