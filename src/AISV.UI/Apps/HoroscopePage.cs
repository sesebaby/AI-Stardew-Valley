using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>星座：最上面一张大卡给最在意的那位（点下面的卡片可以换），下面是全村今天的运势。</summary>
internal sealed class HoroscopePage : ShellPage
{
	private readonly Scroller _scroll = new Scroller();

	private List<Fortune> _all = new List<Fortune>();

	private string _focus = "";

	private Rectangle _view;

	public HoroscopePage(ShellContext ctx, string? npc = null) : base(ctx)
	{
		_focus = npc ?? "";
	}

	public override string Title => Tr.Get("horo.title", "星座");

	public override void Reload()
	{
		_all = AppData.Fortunes(Ctx).OrderByDescending(f => Ctx.Relationships.EffectiveHearts(f.Npc)).ThenBy(f => Ctx.Display(f.Npc), StringComparer.CurrentCulture).ToList();
		if (_all.Count > 0 && !_all.Any(f => f.Npc.Equals(_focus, StringComparison.OrdinalIgnoreCase)))
		{
			_focus = AppData.Closest(Ctx, _all.Select(f => f.Npc)) ?? _all[0].Npc;
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		if (_all.Count == 0)
		{
			Kit.Empty(b, new Rectangle(area.X, area.Y + area.Height / 3, area.Width, 80), Tr.Get("horo.empty", "今天的星象还没排出来。"), "");
			return;
		}
		int pad = area.Width < 900 ? 16 : 32;
		int x = area.X + pad, w = area.Width - pad * 2 - 12;
		Hearth.BeginClip(b, area);
		int y = area.Y + 20 - _scroll.Offset;
		Fortune focus = _all.First(f => f.Npc.Equals(_focus, StringComparison.OrdinalIgnoreCase));
		y = Big(b, focus, x, y, w) + 26;
		Kit.SectionTitle(b, Tr.Get("horo.everyone", "全村今天"), x, y);
		y += Hearth.LineHeight(0.85f) + 12;
		int cols = w >= 1100 ? 3 : w >= 700 ? 2 : 1;
		const int gap = 16, h = 132;
		int cw = (w - gap * (cols - 1)) / cols;
		for (int i = 0; i < _all.Count; i++)
		{
			Rectangle r = new Rectangle(x + i % cols * (cw + gap), y + i / cols * (h + gap), cw, h);
			if (r.Bottom >= area.Y && r.Y <= area.Bottom)
			{
				Small(b, _all[i], r, Hearth.Hover(r, area), _all[i].Npc == focus.Npc);
				string npc = _all[i].Npc;
				hits.Add(r, () =>
				{
					Game1.playSound("smallSelect");
					_focus = npc;
					_scroll.Reset();
				}, area);
			}
		}
		y += (_all.Count + cols - 1) / cols * (h + gap);
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 8);
	}

	private int Big(SpriteBatch b, Fortune f, int x, int y, int w)
	{
		int lineH = Hearth.LineHeight(1f);
		int tagH = lineH + 10;
		int row1Y = y + 20;
		int signTop = row1Y + tagH + 8;
		int adviceY = signTop + tagH + 8;
		string advice = Horoscope.Advice(f);
		int lineY = advice.Length > 0 ? adviceY + lineH + 6 : adviceY;
		int cardH = Math.Max(210, lineY + lineH + 18 - y);
		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CastShadow(b, card, 16, 5);
		Hearth.Bordered(b, card, Hearth.Bark, Hearth.Wood, 16, 3);
		for (int i = 0; i < 28; i++)
		{
			int sx = card.X + 20 + Horoscope.Roll(7, i, f.Npc, 11, card.Width - 40);
			int sy = card.Y + 12 + Horoscope.Roll(7, i, f.Npc, 12, card.Height - 24);
			int size = 2 + Horoscope.Roll(7, i, f.Npc, 13, 3);
			Hearth.Fill(b, new Rectangle(sx, sy, size, size), Hearth.Honey * (0.35f + 0.15f * size));
		}
		Kit.Avatar(b, new Rectangle(card.X + 28, card.Y + (card.Height - 96) / 2, 96, 96), Ctx, f.Npc);
		int tx = card.X + 148;
		int rightEdge = card.Right - 24;
		int contentW = Math.Max(160, rightEdge - tx);
		string luckyRaw = Tr.Get("horo.lucky", "幸运时刻 {{time}}", ("time", Agenda.Clock(900 + f.LuckyIndex % 12 * 100)));
		string lucky = Hearth.Truncate(luckyRaw, Math.Max(96, contentW - 138), 0.66f);
		int luckyW = Hearth.TagWidth(lucky, 0.66f);
		int luckyX = rightEdge - luckyW;
		int nameMaxW = Math.Max(80, luckyX - tx - 18);
		Hearth.InkBold(b, Hearth.Truncate(Ctx.Display(f.Npc), nameMaxW, 1.1f), new Vector2(tx, row1Y + 5), Hearth.Parchment, 1.1f);
		Hearth.Tag(b, new Vector2(luckyX, row1Y), lucky, Hearth.Wood, Hearth.Honey, 0.66f);
		Rectangle signTag = Hearth.Tag(b, new Vector2(tx, signTop), Horoscope.Signs[f.Sign], Hearth.Honey, Hearth.Bark, 0.72f);
		Stars(b, signTag.Right + 18, signTag.Y + (signTag.Height - 32) / 2, f.Stars, 2);
		if (advice.Length > 0)
		{
			Hearth.InkBold(b, Hearth.Truncate(advice, contentW, 0.92f), new Vector2(tx, adviceY), Hearth.Honey, 0.92f);
		}
		Hearth.Ink(b, Hearth.Truncate(f.Line, contentW, 0.78f), new Vector2(tx, lineY), Hearth.Parchment, 0.78f);
		return card.Bottom;
	}

	private void Small(SpriteBatch b, Fortune f, Rectangle r, bool hover, bool focus)
	{
		Hearth.Bordered(b, r, focus ? Hearth.Honey : hover ? Hearth.ParchmentDeep : Hearth.Slip, focus ? Hearth.Amber : Hearth.SlipEdge, 12, focus ? 3 : 2);
		Kit.Avatar(b, new Rectangle(r.X + 14, r.Y + 14, 48, 48), Ctx, f.Npc);
		int tx = r.X + 74;
		Hearth.InkBold(b, Hearth.Truncate(Ctx.Display(f.Npc), r.Right - tx - 110, 0.8f), new Vector2(tx, r.Y + 12), Hearth.Quill, 0.8f);
		Stars(b, r.Right - 100, r.Y + 16, f.Stars, 1);
		Hearth.Ink(b, Horoscope.Signs[f.Sign], new Vector2(tx, r.Y + 40), Hearth.QuillPale, 0.64f);
		string advice = Horoscope.Advice(f);
		Hearth.Ink(b, Hearth.Truncate(advice.Length > 0 ? advice : f.Line, r.Width - 28, 0.7f), new Vector2(r.X + 14, r.Y + 72), Hearth.Quill, 0.7f);
		Hearth.Ink(b, Hearth.Truncate(f.Line, r.Width - 28, 0.64f), new Vector2(r.X + 14, r.Y + 100), Hearth.QuillSoft, 0.64f);
	}

	private static void Stars(SpriteBatch b, int x, int y, int stars, int scale)
	{
		int step = 18 * scale;
		for (int i = 0; i < 5; i++)
		{
			(i < stars ? AppIcons.Reviews : AppIcons.StarEmpty).Draw(b, x + i * step, y, scale);
		}
	}
}
