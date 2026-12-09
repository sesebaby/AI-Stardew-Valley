using System;
using System.Collections.Generic;
using AISV.Core.Text;
using AISV.Core.World.Market;
using AISV.Game.Dialogue;
using AISV.Game.World;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.UI.Shell;

/// <summary>世界 · 市场：今天出货箱的行情（红涨绿跌、节日溢价、倾销预警、7 日迷你折线）。</summary>
internal sealed class MarketPage : ShellPage
{
	private readonly struct RowView
	{
		public readonly MarketRow Row;
		public readonly string PriceText;
		public readonly string BaseText;
		public readonly string ChangeText;
		public readonly string FestivalTag;
		public readonly string SoldTag;

		public RowView(MarketRow row, string priceText, string baseText, string changeText, string festivalTag, string soldTag)
		{
			Row = row;
			PriceText = priceText;
			BaseText = baseText;
			ChangeText = changeText;
			FestivalTag = festivalTag;
			SoldTag = soldTag;
		}
	}

	private static Color Up => Hearth.Berry;
	private static Color UpSoft => Hearth.RosePale;
	private static Color Down => Hearth.LeafDeep;
	private static Color DownSoft => Hearth.LeafPale;
	private static Color GraphPaper => Hearth.Slip;

	private const int RowHeight = 96;

	private readonly Scroller _scroll = new Scroller();
	private readonly List<RowView> _views = new List<RowView>();
	private readonly List<string> _footLines = new List<string>();
	private readonly List<string> _hot = new List<string>();

	private string _hotLine = "";
	private string _footer = "";
	private string _titleText = "";
	private string _subtitleText = "";
	private string _emptyText = "";
	private string _disabledText = "";
	private string _tagHot = "";
	private string _tagOffSeason = "";
	private string _tagDumping = "";
	private string _tagGlut = "";
	private string _tagYouHave = "";
	private int _footWrapW = -1;
	private string _cachedFestId = "";
	private string _festBanner = "";
	private Rectangle _list;

	public MarketPage(ShellContext ctx) : base(ctx)
	{
	}

	private MarketService? Market => Ctx.Market;

	public override void Reload()
	{
		_views.Clear();
		_hot.Clear();
		_hotLine = "";
		_footWrapW = -1;
		_cachedFestId = "";
		_festBanner = "";
		EnsureLabels();

		MarketService? m = Market;
		if (m?.Enabled != true || m.State is not MarketState s)
		{
			_footer = "";
			return;
		}
		IReadOnlyList<MarketRow> rows = m.BoardRows();
		string flatText = Tr.Get("market.flat", "持平");
		for (int i = 0; i < rows.Count; i++)
		{
			MarketRow row = rows[i];
			bool up = row.ChangePercent > 0.05f, down = row.ChangePercent < -0.05f;
			string change = up
				? "+" + row.ChangePercent.ToString("0.0") + "%"
				: down
					? "-" + (-row.ChangePercent).ToString("0.0") + "%"
					: flatText;
			string price = row.TodayPrice + "g";
			string basis = Tr.Get("market.base", "原价 {{gold}}g", ("gold", row.BasePrice));
			string festTag = row.FestivalSurge
				? Tr.Get("market.tag.festival", "节日 +{{pct}}%", ("pct", (int)Math.Round(row.FestivalBonus * 100f)))
				: "";
			string soldTag = row.PlayerSold > 0
				? Tr.Get("market.tag.youSold", "你昨天卖了 {{count}}", ("count", row.PlayerSold))
				: "";
			_views.Add(new RowView(row, price, basis, change, festTag, soldTag));
		}

		IReadOnlyList<string> hots = m.HotNames();
		for (int i = 0; i < hots.Count; i++)
		{
			_hot.Add(hots[i]);
		}
		if (_hot.Count > 0)
		{
			_hotLine = Tr.Get("market.hotThisWeek", "本周镇上想要：") + string.Join("、", _hot);
		}

		List<string> parts = new List<string>();
		int gold = m.LastNightGold(s);
		if (gold != 0)
		{
			parts.Add(gold > 0
				? Tr.Get("market.lastNightMore", "昨晚出货按行情比平常多拿了 {{gold}}g。", ("gold", gold))
				: Tr.Get("market.lastNightLess", "昨晚出货按行情比平常少拿了 {{gold}}g。", ("gold", -gold)));
		}
		IReadOnlyList<string> sales = m.NpcSalesLines();
		if (sales.Count > 0)
		{
			parts.Add(Tr.Get("market.npcSales", "昨天镇上也有人出货：") + string.Join("、", sales));
		}
		if (parts.Count == 0)
		{
			parts.Add(Tr.Get("market.footerNote", "价格只影响出货箱结算；直接卖给商店还是原价。"));
		}
		_footer = string.Join("\n", parts);
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _list.Height - 80);

	private void EnsureLabels()
	{
		_titleText = Tr.Get("market.title", "市场行情");
		_subtitleText = Tr.Get("market.subtitle", "出货箱结算价 · 每天早上更新 · 涨跌和昨天比");
		_emptyText = Tr.Get("market.empty", "今天还没有行情。睡一觉，明天早上就有了。");
		_disabledText = Tr.Get("market.disabled", "市场已关闭，出货按原价结算。可以在设置的“世界”里打开。");
		_tagHot = Tr.Get("market.tag.hot", "热门");
		_tagOffSeason = Tr.Get("market.tag.offSeason", "反季");
		_tagDumping = Tr.Get("market.tag.dumping", "倾销压价");
		_tagGlut = Tr.Get("market.tag.glut", "供应多");
		_tagYouHave = Tr.Get("market.tag.youHave", "背包里有");
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (_titleText.Length == 0)
		{
			EnsureLabels();
		}
		const float footScale = 0.72f;
		int footWrapW = Math.Max(120, area.Width - 76);
		if (_footWrapW != footWrapW)
		{
			_footWrapW = footWrapW;
			_footLines.Clear();
			if (_footer.Length > 0)
			{
				_footLines.AddRange(Hearth.WrapLines(_footer, footWrapW, footScale));
			}
		}
		int footH = _footer.Length == 0 ? 0 : 20 + _footLines.Count * Hearth.LineHeight(footScale);

		MarketFestivalInfo? fest = Market?.Enabled == true ? Market.TodayFestival : null;
		EnsureFestivalBanner(fest);

		bool narrow = area.Width < 760;
		int headerH = narrow && fest != null
			? (_hot.Count > 0 ? 140 : 112)
			: (_hot.Count > 0 || fest != null ? 104 : 72);
		Rectangle header = new Rectangle(area.X, area.Y, area.Width, headerH);
		Rectangle footer = new Rectangle(area.X, area.Bottom - footH, area.Width, footH);
		_list = new Rectangle(area.X, header.Bottom, area.Width, footer.Y - header.Bottom);

		DrawHeader(b, header, fest != null, narrow);
		DrawList(b);
		if (footH == 0)
		{
			return;
		}
		Hearth.HLine(b, footer.X, footer.Y, footer.Width, Hearth.Seam);
		int fy = footer.Y + 10;
		int footLh = Hearth.LineHeight(footScale);
		for (int i = 0; i < _footLines.Count; i++)
		{
			Hearth.Ink(b, _footLines[i], new Vector2(footer.X + 38, fy), Hearth.QuillSoft, footScale);
			fy += footLh;
		}
	}

	private void EnsureFestivalBanner(MarketFestivalInfo? fest)
	{
		string id = fest?.Id ?? "";
		if (_cachedFestId == id && (fest == null || _festBanner.Length > 0))
		{
			return;
		}
		_cachedFestId = id;
		if (fest == null)
		{
			_festBanner = "";
			return;
		}
		int pct = (int)Math.Round(fest.Bonus * 100f);
		string desc = fest.Id switch
		{
			"flower_dance" => Tr.Get("market.festDesc.flower", "鲜花出货 +{{pct}}%", ("pct", pct)),
			"spirits_eve" => Tr.Get("market.festDesc.pumpkin", "南瓜与山药出货 +{{pct}}%", ("pct", pct)),
			"winter_star" => Tr.Get("market.festDesc.artisan", "加工品出货 +{{pct}}%", ("pct", pct)),
			_ => Tr.Get("market.festDesc.generic", "节日精选 +{{pct}}%", ("pct", pct))
		};
		_festBanner = fest.Name + "：" + desc;
	}

	private void DrawHeader(SpriteBatch b, Rectangle r, bool hasFest, bool narrow)
	{
		Hearth.Fill(b, r, Hearth.ParchmentDeep);
		Hearth.HLine(b, r.X, r.Bottom - 2, r.Width, Hearth.Seam);
		string title = _titleText.Length > 0 ? _titleText : Tr.Get("market.title", "市场行情");
		string subtitle = _subtitleText.Length > 0 ? _subtitleText : Tr.Get("market.subtitle", "出货箱结算价 · 每天早上更新 · 涨跌和昨天比");
		Hearth.InkBold(b, title, new Vector2(r.X + 20, r.Y + 12), Hearth.Quill, 1.15f);

		int subMaxW = r.Width - 40;
		if (hasFest && _festBanner.Length > 0)
		{
			float textW = Hearth.Width(_festBanner, 0.7f);
			int maxPillW = narrow ? r.Width - 40 : Math.Max(180, r.Width - 40 - (int)Hearth.Width(title, 1.15f) - 24);
			int pillW = Math.Min(maxPillW, (int)textW + 34);
			Rectangle banner = narrow
				? new Rectangle(r.X + 20, r.Y + 76, pillW, 28)
				: new Rectangle(r.Right - 20 - pillW, r.Y + 14, pillW, 30);
			Hearth.Bordered(b, banner, Hearth.AmberPale, Hearth.Amber, 8, 2);
			DrawPixelStar(b, banner.X + 10, banner.Center.Y - 4, Hearth.Amber);
			string shown = Hearth.Truncate(_festBanner, banner.Width - 30, 0.7f);
			Hearth.InkBold(b, shown, new Vector2(banner.X + 24, banner.Center.Y - Hearth.LineHeight(0.7f) / 2 + 1), Hearth.Quill, 0.7f);
		}

		Hearth.Ink(b, Hearth.Truncate(subtitle, subMaxW, 0.7f), new Vector2(r.X + 20, r.Y + 46), Hearth.QuillPale, 0.7f);
		if (_hotLine.Length > 0)
		{
			int hotY = narrow && hasFest ? r.Y + 112 : r.Y + 72;
			Hearth.Ink(b, Hearth.Truncate(_hotLine, r.Width - 40, 0.72f), new Vector2(r.X + 20, hotY), Hearth.Amber, 0.72f);
		}
	}

	private void DrawList(SpriteBatch b)
	{
		if (_views.Count == 0)
		{
			string empty = Market?.Enabled == true
				? (_emptyText.Length > 0 ? _emptyText : Tr.Get("market.empty", "今天还没有行情。睡一觉，明天早上就有了。"))
				: (_disabledText.Length > 0 ? _disabledText : Tr.Get("market.disabled", "市场已关闭，出货按原价结算。可以在设置的“世界”里打开。"));
			Hearth.InkMiddle(b, empty, _list, Hearth.QuillPale, 0.85f);
			return;
		}
		Hearth.BeginClip(b, _list);
		int x = _list.X + 24, w = _list.Width - 48;
		int y = _list.Y + 14 - _scroll.Offset;
		for (int i = 0; i < _views.Count; i++)
		{
			if (y + RowHeight >= _list.Y && y <= _list.Bottom)
			{
				RowView view = _views[i];
				DrawRow(b, in view, new Rectangle(x, y, w, RowHeight));
			}
			y += RowHeight + 10;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, _list, y + 4);
	}

	private void DrawRow(SpriteBatch b, in RowView view, Rectangle r)
	{
		MarketRow row = view.Row;
		Hearth.CardSlip(b, r);
		Rectangle icon = new Rectangle(r.X + 14, r.Center.Y - 28, 56, 56);
		try
		{
			ParsedItemData? data = ItemRegistry.GetData(row.ItemId);
			if (data != null)
			{
				b.Draw(data.GetTexture(), icon, data.GetSourceRect(), Color.White);
			}
		}
		catch
		{
		}

		bool up = row.ChangePercent > 0.05f, down = row.ChangePercent < -0.05f;
		Color tone = up ? Up : down ? Down : Hearth.QuillPale;
		float changeTextW = Hearth.Width(view.ChangeText, 0.72f);
		int pillW = Math.Max(112, (int)changeTextW + (up || down ? 34 : 24));
		Rectangle pill = new Rectangle(r.Right - 14 - pillW, r.Center.Y - 18, pillW, 36);
		Hearth.FillRounded(b, pill, up ? UpSoft : down ? DownSoft : Hearth.Seam, 10);
		if (up || down)
		{
			int contentW = 9 + 6 + (int)changeTextW;
			int sx = pill.Center.X - contentW / 2;
			DrawTrendArrow(b, sx + 4, pill.Center.Y, up, tone);
			Vector2 sz = Hearth.Measure(view.ChangeText, 0.72f);
			Hearth.Ink(b, view.ChangeText, new Vector2(sx + 15, (int)(pill.Center.Y - sz.Y / 2f) + 2), tone, 0.72f);
		}
		else
		{
			Hearth.InkMiddle(b, view.ChangeText, pill, tone, 0.72f);
		}

		float pw = Hearth.Width(view.PriceText), bw = Hearth.Width(view.BaseText, 0.62f);
		int priceRight = pill.X - 14;
		Hearth.InkBold(b, view.PriceText, new Vector2(priceRight - pw, r.Y + 12), up || down ? tone : Hearth.Quill);
		Hearth.Ink(b, view.BaseText, new Vector2(priceRight - bw, r.Bottom - 38), Hearth.QuillPale, 0.62f);

		int tx = icon.Right + 14;
		int sparkW = Math.Min(140, r.Width / 6);
		int sparkRight = priceRight - (int)Math.Max(pw, bw) - 18;
		bool showSpark = sparkW >= 60 && sparkRight - sparkW - 12 - tx >= 150;
		if (showSpark)
		{
			Sparkline(b, new Rectangle(sparkRight - sparkW, r.Y + 14, sparkW, r.Height - 28), row.History, tone);
		}

		int infoRight = showSpark ? sparkRight - sparkW - 12 : sparkRight;
		Hearth.InkBold(b, Hearth.Truncate(row.DisplayName, Math.Max(40, infoRight - tx), 0.92f), new Vector2(tx, r.Y + 12), Hearth.Quill, 0.92f);

		float cx = tx;
		int chipY = r.Bottom - 44;
		if (row.FestivalSurge && view.FestivalTag.Length > 0)
		{
			cx = DrawChip(b, cx, chipY, infoRight, view.FestivalTag, Hearth.AmberPale, Up);
		}
		if (row.Hot)
		{
			cx = DrawChip(b, cx, chipY, infoRight, _tagHot, UpSoft, Up);
		}
		if (row.OutOfSeason)
		{
			cx = DrawChip(b, cx, chipY, infoRight, _tagOffSeason, Hearth.AmberPale, Hearth.Amber);
		}
		if (row.Dumping)
		{
			cx = DrawChip(b, cx, chipY, infoRight, _tagDumping, DownSoft, Hearth.LeafDeep);
		}
		else if (row.Oversupplied)
		{
			cx = DrawChip(b, cx, chipY, infoRight, _tagGlut, DownSoft, Down);
		}
		if (row.PlayerHas)
		{
			cx = DrawChip(b, cx, chipY, infoRight, _tagYouHave, Hearth.LeafPale, Hearth.LeafDeep);
		}
		if (row.PlayerSold > 0 && view.SoldTag.Length > 0)
		{
			DrawChip(b, cx, chipY, infoRight, view.SoldTag, Hearth.Seam, Hearth.QuillSoft);
		}
	}

	private static float DrawChip(SpriteBatch b, float cx, int y, int maxRight, string text, Color fill, Color ink)
	{
		if (cx + Hearth.TagWidth(text, 0.62f) > maxRight)
		{
			return cx;
		}
		return Hearth.Tag(b, new Vector2(cx, y), text, fill, ink, 0.62f).Right + 6;
	}

	/// <summary>9×5 像素涨跌三角箭头。</summary>
	private static void DrawTrendArrow(SpriteBatch b, int cx, int cy, bool up, Color color)
	{
		for (int row = 0; row < 5; row++)
		{
			int w = up ? row * 2 + 1 : 9 - row * 2;
			Hearth.Fill(b, new Rectangle(cx - w / 2, cy - 2 + row, w, 1), color);
		}
	}

	/// <summary>9×9 像素五角星。</summary>
	private static void DrawPixelStar(SpriteBatch b, int x, int y, Color color)
	{
		Hearth.Fill(b, new Rectangle(x + 4, y, 1, 2), color);
		Hearth.Fill(b, new Rectangle(x + 3, y + 2, 3, 1), color);
		Hearth.Fill(b, new Rectangle(x, y + 3, 9, 1), color);
		Hearth.Fill(b, new Rectangle(x + 1, y + 4, 7, 1), color);
		Hearth.Fill(b, new Rectangle(x + 2, y + 5, 5, 2), color);
		Hearth.Fill(b, new Rectangle(x + 1, y + 7, 2, 1), color);
		Hearth.Fill(b, new Rectangle(x + 6, y + 7, 2, 1), color);
		Hearth.Fill(b, new Rectangle(x, y + 8, 1, 1), color);
		Hearth.Fill(b, new Rectangle(x + 8, y + 8, 1, 1), color);
	}

	/// <summary>7 天手绘方格纸迷你折线；虚线为 1.0× 原价基线，最新日标出描边圆点。</summary>
	private static void Sparkline(SpriteBatch b, Rectangle card, IReadOnlyList<float> history, Color tone)
	{
		Hearth.Fill(b, card, GraphPaper);
		Hearth.HLine(b, card.X, card.Y, card.Width, Hearth.Seam, 1);
		Hearth.HLine(b, card.X, card.Bottom - 1, card.Width, Hearth.Seam, 1);
		Hearth.VLine(b, card.X, card.Y, card.Height, Hearth.Seam, 1);
		Hearth.VLine(b, card.Right - 1, card.Y, card.Height, Hearth.Seam, 1);

		Rectangle inner = Hearth.Inflate(card, -6);
		if (inner.Width <= 4 || inner.Height <= 4)
		{
			return;
		}
		float step = inner.Width / (float)(MarketRules.HistoryDays - 1);
		Color grid = Color.Lerp(Hearth.Seam, Hearth.Parchment, 0.45f);
		for (int d = 1; d < MarketRules.HistoryDays - 1; d++)
		{
			Hearth.VLine(b, (int)(inner.X + d * step), card.Y + 2, card.Height - 4, grid, 1);
		}

		int count = Math.Min(history.Count, MarketRules.HistoryDays);
		int offset = history.Count - count;
		float min = 0.95f, max = 1.05f;
		for (int i = 0; i < count; i++)
		{
			float v = history[offset + i];
			if (v < min) min = v;
			if (v > max) max = v;
		}
		float span = Math.Max(0.05f, max - min);
		float Y(float v) => inner.Bottom - (v - min) / span * inner.Height;

		int baseY = Math.Clamp((int)Y(1f), inner.Y, inner.Bottom);
		for (int dx = inner.X; dx + 3 <= inner.Right; dx += 7)
		{
			Hearth.Fill(b, new Rectangle(dx, baseY, 4, 1), Hearth.Seam);
		}

		if (count == 0)
		{
			return;
		}
		float start = inner.Right - step * (count - 1);
		for (int i = 1; i < count; i++)
		{
			Hearth.Line(b, new Vector2(start + step * (i - 1), Y(history[offset + i - 1])), new Vector2(start + step * i, Y(history[offset + i])), tone, 2.5f);
		}
		for (int i = 0; i < count - 1; i++)
		{
			int px = (int)(start + step * i);
			int py = (int)Y(history[offset + i]);
			Hearth.Fill(b, new Rectangle(px - 2, py - 2, 4, 4), tone);
		}
		int lastX = (int)(start + step * (count - 1));
		int lastY = (int)Y(history[offset + count - 1]);
		Hearth.Fill(b, new Rectangle(lastX - 3, lastY - 3, 7, 7), Hearth.Quill);
		Hearth.Fill(b, new Rectangle(lastX - 2, lastY - 2, 5, 5), tone);
	}
}
