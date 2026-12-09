using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>分类广告：软木板上钉着村民登的纸条，卖掉的盖倾斜像素红章；有实物的可以直接买下。</summary>
internal sealed class ClassifiedsPage : ShellPage
{
	private const float StampAngle = -0.244f;
	private static readonly float StampCos = MathF.Cos(StampAngle);
	private static readonly float StampSin = MathF.Sin(StampAngle);
	private static Color Cork => Hearth.Sapling;
	private static Color CorkDark => Hearth.Timber;
	private static Color PaperOf(int index) => (index % 4) switch { 0 => Hearth.Slip, 1 => Hearth.Parchment, 2 => Hearth.LeafPale, _ => Hearth.AmberPale };
	private static readonly Color StampCrimson = new Color(204, 38, 34);
	private static Color StampWash => Hearth.RosePale * 0.72f;

	private sealed class AdView
	{
		public Ad Ad = null!;
		public Item? Item;
		public bool Buyable;
		public string Title = "", PriceTag = "", ByText = "", BuyLabel = "", StampRaw = "", StampFixed = "", TruncTitle = "", TruncBy = "";
		public int BuyBtnW;
		public Vector2 StampSize;
		public float StampScale = 1f, StampBoxW, StampBoxH, StampHalfRotW, StampHalfRotH;
		public Action? BuyClick;
		public readonly List<string> Lines = new List<string>();
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly int[] _colY = new int[3];
	private readonly List<AdView> _views = new List<AdView>();
	private readonly List<string> _noticeLines = new List<string>();
	private Rectangle _view;
	private string _notice = "", _cachedNoticeText = "", _lblOff = "", _lblOffHint = "", _lblEmpty = "", _lblEmptyHint = "", _lblBought = "";
	private float _noticeTimer;
	private bool _loaded;
	private int _seenVersion = -1, _seenToday = -1, _cachedCw = -1, _cachedNoticeW = -1;

	public ClassifiedsPage(ShellContext ctx) : base(ctx) { }

	public override string Title => Tr.Get("ads.page", "分类广告");

	public override void Reload() => Reload(force: false);

	private void Reload(bool force)
	{
		int today = AppData.Today;
		int ver = Ctx.Ledger?.Version ?? -1;
		if (!force && _loaded && ver == _seenVersion && today == _seenToday)
		{
			return;
		}
		_loaded = true;
		_seenVersion = ver;
		_seenToday = today;
		_lblOff = Tr.Get("townLedger.off", "村民账本没开。");
		_lblOffHint = Tr.Get("townLedger.offHint", "在设置 > 世界里打开。");
		_lblEmpty = Tr.Get("ads.empty", "公告栏上空空的。");
		_lblEmptyHint = Tr.Get("ads.emptyHint", "手头紧的村民会在这里登广告。");
		_lblBought = Tr.Get("ads.bought", "买下了，东西放进了背包。");

		List<Ad> ads = (Ctx.Ledger?.Ads() ?? new List<Ad>())
			.Where(a => Ctx.Npcs.IsEnabled(a.Npc))
			.OrderBy(a => a.SoldDay >= 0 || today > a.ExpiresDay)
			.ThenByDescending(a => a.Day)
			.ToList();

		_views.Clear();
		string todayLabel = Tr.Get("townLedger.today", "今天");
		for (int i = 0; i < ads.Count; i++)
		{
			Ad ad = ads[i];
			Item? item = ad.ItemId.Length > 0 ? ItemRegistry.Create(ad.ItemId, 1, ad.Quality, allowNull: true) : null;
			string ago = today - ad.Day <= 0 ? todayLabel : Tr.Get("townLedger.ago", "{{n}} 天前", ("n", today - ad.Day));
			string buyLabel = Tr.Get("ads.buy", "买下（{{price}}g）", ("price", ad.Price));
			string stampKind = ClassifiedRules.StampKind(ad, today);
			string stampRaw = stampKind.Length > 0 ? StampLabel(stampKind) : "";
			string stampFixed = stampRaw.Length > 0 ? Glyphs.Fix(stampRaw) : "";
			Vector2 stampSize = stampFixed.Length > 0 && Game1.smallFont != null ? Game1.smallFont.MeasureString(stampFixed) : Vector2.Zero;
			bool buyable = ad.Kind == AdKinds.Sell && ad.ItemId.Length > 0 && ad.Price > 0 && ClassifiedRules.Open(ad, today);
			string id = ad.Id;
			_views.Add(new AdView
			{
				Ad = ad,
				Item = item,
				Buyable = buyable,
				Title = ClassifiedRules.Title(ad),
				PriceTag = ad.Price > 0 ? $"{ad.Price:N0}g" : "",
				ByText = $"{Ctx.Display(ad.Npc)} · {ago}",
				BuyLabel = buyLabel,
				BuyBtnW = (int)Hearth.Width(buyLabel, 0.78f) + 40,
				StampRaw = stampRaw,
				StampFixed = stampFixed,
				StampSize = stampSize,
				BuyClick = buyable ? () => Ctx.Ledger?.BuyAd(id, problem =>
				{
					Game1.playSound(problem == null ? "purchaseClick" : "cancel");
					_notice = problem ?? _lblBought;
					_noticeTimer = 4f;
					_cachedNoticeW = -1;
					Reload(force: true);
				}) : null
			});
		}
		_cachedCw = -1;
	}

	public override void Update()
	{
		if (Ctx.Ledger is { } ledger && (ledger.Version != _seenVersion || AppData.Today != _seenToday))
		{
			Reload(force: true);
		}
		if (_noticeTimer > 0f)
		{
			float dt = (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
			_noticeTimer -= Math.Clamp(dt, 0f, 0.1f);
			if (_noticeTimer <= 0f)
			{
				_noticeTimer = 0f;
				_notice = "";
			}
		}
	}

	private void EnsureWrappedLines(int cw)
	{
		if (_cachedCw == cw)
		{
			return;
		}
		_cachedCw = cw;
		int wrapW = cw - 40;
		for (int i = 0; i < _views.Count; i++)
		{
			AdView v = _views[i];
			v.Lines.Clear();
			List<string> wrapped = Hearth.WrapLines(ShellText.Clean(v.Ad.Text), wrapW, 0.74f);
			for (int k = 0; k < Math.Min(5, wrapped.Count); k++)
			{
				v.Lines.Add(wrapped[k]);
			}
			v.TruncTitle = Hearth.Truncate(v.Title, Math.Max(40, wrapW - (v.Item != null ? 60 : 0)), 0.86f);
			v.TruncBy = Hearth.Truncate(v.ByText, Math.Max(40, cw - 80), 0.64f);
			if (v.StampRaw.Length > 0)
			{
				float maxBoxW = cw > 0 ? MathF.Max(84f, cw - 36f) : float.MaxValue;
				float maxTextW = cw > 0 ? MathF.Max(48f, maxBoxW - 36f) : float.MaxValue;
				string fitted = cw > 0 ? Hearth.Truncate(v.StampRaw, maxTextW, 1f) : v.StampRaw;
				v.StampFixed = Glyphs.Fix(fitted);
				v.StampSize = Game1.smallFont != null ? Game1.smallFont.MeasureString(v.StampFixed) : Vector2.Zero;
				v.StampScale = cw > 0 && v.StampSize.X > maxTextW && v.StampSize.X > 0f
					? MathF.Max(0.5f, maxTextW / v.StampSize.X)
					: 1f;
				float drawW = v.StampSize.X * v.StampScale;
				float drawH = v.StampSize.Y * v.StampScale;
				v.StampBoxW = MathF.Max(84f, drawW + 36f);
				v.StampBoxH = MathF.Max(38f, drawH + 20f);
				v.StampHalfRotW = v.StampBoxW * 0.5f * MathF.Abs(StampCos) + v.StampBoxH * 0.5f * MathF.Abs(StampSin);
				v.StampHalfRotH = v.StampBoxW * 0.5f * MathF.Abs(StampSin) + v.StampBoxH * 0.5f * MathF.Abs(StampCos);
			}
			else
			{
				v.StampBoxW = 0f;
				v.StampBoxH = 0f;
				v.StampHalfRotW = 0f;
				v.StampHalfRotH = 0f;
			}
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (!_loaded)
		{
			Reload();
		}
		_view = area;
		Rectangle board = new Rectangle(area.X + 12, area.Y + 12, area.Width - 24, area.Height - 24);
		Hearth.FillRounded(b, board, CorkDark, 14);
		Hearth.FillRounded(b, new Rectangle(board.X + 8, board.Y + 8, board.Width - 16, board.Height - 16), Cork, 10);
		Rectangle inner = new Rectangle(board.X + 20, board.Y + 18, board.Width - 40, board.Height - 36);
		if (Ctx.Ledger is not { Enabled: true })
		{
			Kit.Empty(b, new Rectangle(inner.X, inner.Y + inner.Height / 3, inner.Width, 80), _lblOff, _lblOffHint);
			return;
		}
		if (_views.Count == 0)
		{
			Kit.Empty(b, new Rectangle(inner.X, inner.Y + inner.Height / 3, inner.Width, 80), _lblEmpty, _lblEmptyHint);
			return;
		}
		Hearth.BeginClip(b, inner);
		int cols = inner.Width >= 1100 ? 3 : inner.Width >= 680 ? 2 : 1;
		const int gap = 18;
		int cw = (inner.Width - 12 - gap * (cols - 1)) / cols;
		EnsureWrappedLines(cw);
		int startY = inner.Y + 6 - _scroll.Offset;
		for (int c = 0; c < cols; c++)
		{
			_colY[c] = startY;
		}
		int lh = Hearth.LineHeight(0.74f);
		for (int i = 0; i < _views.Count; i++)
		{
			int c = cols == 1 ? 0 : cols == 2 ? (_colY[1] < _colY[0] ? 1 : 0) : (_colY[1] < _colY[0] ? (_colY[2] < _colY[1] ? 2 : 1) : (_colY[2] < _colY[0] ? 2 : 0));
			AdView v = _views[i];
			bool closed = v.StampFixed.Length > 0;
			int bottomPad = closed ? Math.Max(20, (int)MathF.Ceiling(v.StampHalfRotH * 2f) + 16) : 20 + (v.Buyable ? 56 : 0);
			int h = 20 + 34 + (v.Ad.Price > 0 ? 34 : 4) + v.Lines.Count * lh + 10 + 28 + bottomPad;
			Rectangle note = new Rectangle(inner.X + c * (cw + gap), _colY[c], cw, h);
			_colY[c] = note.Bottom + gap;
			if (note.Bottom >= inner.Y && note.Y <= inner.Bottom)
			{
				Note(b, note, v, hits, inner, i, lh);
			}
		}
		Hearth.EndClip(b);
		int maxBottom = cols == 1 ? _colY[0] : cols == 2 ? Math.Max(_colY[0], _colY[1]) : Math.Max(_colY[0], Math.Max(_colY[1], _colY[2]));
		_scroll.Finish(b, inner, maxBottom + 8, 6);
		DrawNotice(b, board);
	}

	private void Note(SpriteBatch b, Rectangle note, AdView v, Hits hits, Rectangle clip, int index, int lh)
	{
		Ad ad = v.Ad;
		bool closed = v.StampFixed.Length > 0;
		Hearth.Fill(b, new Rectangle(note.X + 4, note.Y + 6, note.Width, note.Height), Color.Black * 0.12f);
		Hearth.Fill(b, note, PaperOf(index) * (closed ? 0.82f : 1f));
		Hearth.FillRounded(b, new Rectangle(note.Center.X - 9, note.Y - 6, 18, 18), index % 2 == 0 ? Hearth.Rose : Hearth.Leaf, 9);

		int x = note.X + 20, y = note.Y + 20;
		if (v.Item != null)
		{
			v.Item.drawInMenu(b, new Vector2(note.Right - 76, note.Y + 12), 0.8f, closed ? 0.5f : 1f, 0.9f, StackDrawType.Hide);
		}
		Hearth.InkBold(b, v.TruncTitle, new Vector2(x, y), closed ? Hearth.QuillSoft : Hearth.Quill, 0.86f);
		y += 34;
		if (v.PriceTag.Length > 0)
		{
			Hearth.Tag(b, new Vector2(x, y), v.PriceTag, Hearth.AmberPale, Hearth.Amber, 0.66f);
		}
		y += ad.Price > 0 ? 34 : 4;
		for (int i = 0; i < v.Lines.Count; i++)
		{
			Hearth.Ink(b, v.Lines[i], new Vector2(x, y), closed ? Hearth.QuillSoft : Hearth.Quill, 0.74f);
			y += lh;
		}
		y += 10;
		Kit.Avatar(b, new Rectangle(x, y, 28, 28), Ctx, ad.Npc);
		Hearth.Ink(b, v.TruncBy, new Vector2(x + 36, y + 4), Hearth.QuillPale, 0.64f);

		if (v.Buyable)
		{
			Rectangle btn = new Rectangle(x, note.Bottom - 56, Math.Min(note.Width - 40, v.BuyBtnW), 42);
			Hearth.PressPlate(b, btn, v.BuyLabel, primary: true, hover: Hearth.Hover(btn, clip), disabled: (Game1.player?.Money ?? 0) < ad.Price, scale: 0.78f);
			if (v.BuyClick != null)
			{
				hits.Add(btn, v.BuyClick, clip);
			}
		}
		if (closed)
		{
			DrawTiltedStamp(b, note, v, index);
		}
	}

	private static void DrawTiltedStamp(SpriteBatch b, Rectangle note, AdView v, int index)
	{
		float boxW = v.StampBoxW > 0f ? v.StampBoxW : MathF.Max(84f, v.StampSize.X + 36f);
		float boxH = v.StampBoxH > 0f ? v.StampBoxH : MathF.Max(38f, v.StampSize.Y + 20f);
		float halfRotW = v.StampHalfRotW > 0f ? v.StampHalfRotW : boxW * 0.5f * MathF.Abs(StampCos) + boxH * 0.5f * MathF.Abs(StampSin);
		float halfRotH = v.StampHalfRotH > 0f ? v.StampHalfRotH : boxW * 0.5f * MathF.Abs(StampSin) + boxH * 0.5f * MathF.Abs(StampCos);
		float minCx = note.X + halfRotW + 6f;
		float maxCx = note.Right - halfRotW - 6f;
		float cx = minCx <= maxCx
			? Math.Clamp(Math.Max(note.Center.X + 10f, note.Right - halfRotW - 12f), minCx, maxCx)
			: note.Center.X;
		float minCy = v.Item != null ? note.Y + 64f + halfRotH : note.Y + halfRotH;
		float maxCy = note.Bottom - halfRotH - 4f;
		float cy = minCy <= maxCy
			? Math.Clamp(note.Bottom - halfRotH - 10f, minCy, maxCy)
			: (note.Y + note.Bottom) * 0.5f;
		Vector2 center = new Vector2(cx, cy);

		DrawRotRect(b, center, boxW - 4f, boxH - 4f, StampWash);
		DrawStampFrame(b, center, boxW, boxH, 3f);
		DrawStampFrame(b, center, boxW - 12f, boxH - 12f, 1f);

		Color speck = PaperOf(index);
		DrawRotRect(b, RotOffset(center, -boxW * 0.30f, -boxH * 0.5f + 1.5f), 3f, 2f, speck);
		DrawRotRect(b, RotOffset(center, boxW * 0.26f, boxH * 0.5f - 1.5f), 2f, 3f, speck);
		DrawRotRect(b, RotOffset(center, -boxW * 0.5f + 1.5f, boxH * 0.18f), 2f, 2f, speck);

		if (Game1.smallFont != null)
		{
			b.DrawString(Game1.smallFont, v.StampFixed, center, StampCrimson * 0.92f, StampAngle, v.StampSize * 0.5f, v.StampScale, SpriteEffects.None, 0f);
		}
	}

	private static void DrawStampFrame(SpriteBatch b, Vector2 center, float w, float h, float t)
	{
		float halfT = t * 0.5f;
		DrawRotRect(b, RotOffset(center, 0f, -h * 0.5f + halfT), w, t, StampCrimson);
		DrawRotRect(b, RotOffset(center, 0f, h * 0.5f - halfT), w, t, StampCrimson);
		DrawRotRect(b, RotOffset(center, -w * 0.5f + halfT, 0f), t, h, StampCrimson);
		DrawRotRect(b, RotOffset(center, w * 0.5f - halfT, 0f), t, h, StampCrimson);
	}

	private static Vector2 RotOffset(Vector2 center, float dx, float dy) =>
		new Vector2(center.X + dx * StampCos - dy * StampSin, center.Y + dx * StampSin + dy * StampCos);

	private static void DrawRotRect(SpriteBatch b, Vector2 pos, float w, float h, Color color) =>
		b.Draw(Game1.staminaRect, pos, null, color, StampAngle, new Vector2(0.5f, 0.5f), new Vector2(w, h), SpriteEffects.None, 0f);

	private void DrawNotice(SpriteBatch b, Rectangle board)
	{
		if (_notice.Length == 0 || _noticeTimer <= 0f)
		{
			return;
		}
		int maxW = Math.Max(240, Math.Min(500, board.Width - 32));
		if (_cachedNoticeW != maxW || !string.Equals(_cachedNoticeText, _notice, StringComparison.Ordinal))
		{
			_cachedNoticeW = maxW;
			_cachedNoticeText = _notice;
			_noticeLines.Clear();
			List<string> wrapped = Hearth.WrapLines(_notice, maxW - 36, 0.8f);
			int take = Math.Min(2, wrapped.Count);
			for (int i = 0; i < take; i++)
			{
				_noticeLines.Add(wrapped[i]);
			}
		}
		int lh = Hearth.LineHeight(0.8f);
		int boxW = _noticeLines.Count == 1 ? Math.Clamp((int)Hearth.Width(_noticeLines[0], 0.8f) + 40, 220, maxW) : maxW;
		int boxH = Math.Max(46, 18 + _noticeLines.Count * lh);
		Rectangle tip = new Rectangle(board.Center.X - boxW / 2, board.Bottom - boxH - 14, boxW, boxH);
		Hearth.CastShadow(b, tip, 12, 3);
		Hearth.Bordered(b, tip, Hearth.Slip, Hearth.SlipEdge, 12);
		int ty = tip.Y + (tip.Height - _noticeLines.Count * lh) / 2 + 2;
		for (int i = 0; i < _noticeLines.Count; i++)
		{
			float lw = Hearth.Width(_noticeLines[i], 0.8f);
			Hearth.Ink(b, _noticeLines[i], new Vector2(tip.Center.X - lw / 2f, ty), Hearth.Quill, 0.8f);
			ty += lh;
		}
	}

	private static string StampLabel(string kind) => kind switch
	{
		"expired" => Tr.Get("ads.expired", "已撤下"),
		"hired" => Tr.Get("ads.hired", "找到活了"),
		"showDone" => Tr.Get("ads.showDone", "演完了"),
		"found" => Tr.Get("ads.found", "找到了"),
		"soldYou" => Tr.Get("ads.soldYou", "已卖给你"),
		_ => Tr.Get("ads.sold", "已售出")
	};
}
