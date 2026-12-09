using System;
using System.Collections.Generic;
using AISV.Core.Config;
using AISV.Core.Text;
using AISV.UI.Apps;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>
/// 三档玩法预设：像委托板上三张告示，写着开了什么、token 大概用多少，点“就这个”一次设好。
/// 第一次进存档会自动打开（firstRun），多一个“保持现在的设置”。
/// </summary>
internal sealed class PresetPage : ShellPage
{
	private static readonly PlayPreset[] All = { PlayPreset.Pure, PlayPreset.Social, PlayPreset.Full };

	private readonly Scroller _scroll = new Scroller();

	private readonly bool _firstRun;

	private Rectangle _view;

	public PresetPage(ShellContext ctx, bool firstRun = false) : base(ctx)
	{
		_firstRun = firstRun;
	}

	public override string Title => Tr.Get("preset.title", "玩法预设");

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	private static PixelArt Icon(PlayPreset p) => p switch
	{
		PlayPreset.Pure => AppIcons.Messenger,
		PlayPreset.Social => AppIcons.Gossip,
		_ => AppIcons.Rainbow
	};

	private static Color Tone(PlayPreset p) => p switch
	{
		PlayPreset.Pure => Hearth.Leaf,
		PlayPreset.Social => Hearth.Amber,
		_ => Hearth.Rose
	};

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		ModConfig c = Ctx.Config();
		PlayPreset? current = PlayPresets.Matching(c);
		int pad = area.Width < 900 ? 16 : 28;
		int w = Math.Min(area.Width - pad * 2 - 12, 1100), x = area.X + (area.Width - w) / 2;
		Hearth.BeginClip(b, area);
		int y = area.Y + 18 - _scroll.Offset;
		string head = _firstRun ? Tr.Get("preset.welcome", "先挑一种玩法吧") : Tr.Get("preset.title", "玩法预设");
		Hearth.InkBold(b, head, new Vector2(x + 4, y), Hearth.Quill, 1.05f);
		y += Hearth.LineHeight(1.05f) + 6;
		foreach (string line in Hearth.WrapLines(Tr.Get("preset.intro", "一次设好开哪些功能。选完以后单项开关照样能改，这里也随时能换（设置 > 常用 > 玩法预设）。"), w - 8, 0.78f))
		{
			Hearth.Ink(b, line, new Vector2(x + 4, y), Hearth.QuillSoft, 0.78f);
			y += Hearth.LineHeight(0.78f);
		}
		y += 26;
		// 宽屏三栏并排；窄屏（界面放大、德语这种长字）一张一行。
		bool columns = w >= 900;
		int gap = columns ? 18 : 30;
		int cardW = columns ? (w - gap * 2) / 3 : w;
		int cardH = 0;
		foreach (PlayPreset p in All)
		{
			cardH = Math.Max(cardH, CardHeight(c, p, cardW));
		}
		for (int i = 0; i < All.Length; i++)
		{
			PlayPreset p = All[i];
			int cx = columns ? x + i * (cardW + gap) : x;
			int cy = columns ? y : y + i * (cardH + gap);
			DrawCard(b, hits, c, p, current == p, new Rectangle(cx, cy, cardW, columns ? cardH : CardHeight(c, p, cardW)));
		}
		y += columns ? cardH : SumHeights(c, cardW, gap);
		y += 18;
		if (_firstRun)
		{
			string keep = Tr.Get("preset.keep", "保持现在的设置");
			Rectangle btn = new Rectangle(x + (w - 300) / 2, y, 300, 48);
			Hearth.PressPlate(b, btn, keep, hover: Hearth.Hover(btn, _view));
			hits.Add(btn, () => Choose(null), _view);
			y += 60;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 12);
	}

	private static int SumHeights(ModConfig c, int cardW, int gap)
	{
		int total = 0;
		foreach (PlayPreset p in All)
		{
			total += CardHeight(c, p, cardW) + gap;
		}
		return total - gap;
	}

	private const int Inner = 20, IconSize = 60, ButtonH = 46;

	private static int CardHeight(ModConfig c, PlayPreset p, int cardW)
	{
		int lines = 0;
		foreach (string item in PlayPresets.Includes(p))
		{
			lines += Hearth.WrapLines(item, cardW - Inner * 2 - 18, 0.78f).Count;
		}
		List<string> warn = Warning(c, p, cardW);
		int warnH = warn.Count > 0 ? 8 + warn.Count * Hearth.LineHeight(0.72f) : 0;
		return Inner * 2 + IconSize + 12 + Hearth.LineHeight(0.74f) + 12 + lines * Hearth.LineHeight(0.78f) + PlayPresets.Includes(p).Count * 4 + warnH + 16 + ButtonH;
	}

	/// <summary>选这一档会停掉哪些正在用、有存档进度的功能（老存档升级上来时默认全开，先写清楚再让人选）。</summary>
	private static List<string> Warning(ModConfig c, PlayPreset p, int cardW)
	{
		IReadOnlyList<string> off = PlayPresets.WouldTurnOff(c, p);
		return off.Count == 0
			? new List<string>()
			: Hearth.WrapLines(Tr.Get("preset.turnsOff", "会停掉你在用的：{{list}}", ("list", string.Join(Tr.Get("preset.listSep", "、"), off))), cardW - Inner * 2, 0.72f);
	}

	private void DrawCard(SpriteBatch b, Hits hits, ModConfig c, PlayPreset p, bool current, Rectangle r)
	{
		Color tone = Tone(p);
		Hearth.Bordered(b, r, current ? Hearth.AmberPale : Hearth.Slip, current ? Hearth.Amber : Hearth.SlipEdge, 12, current ? 3 : 2);
		// 告示上方一枚图钉。
		Hearth.FillRounded(b, new Rectangle(r.Center.X - 7, r.Y - 5, 14, 14), tone, 7);
		int ty = r.Y + Inner;
		Rectangle icon = new Rectangle(r.X + Inner, ty, IconSize, IconSize);
		Hearth.Bordered(b, icon, Hearth.Slip, tone * 0.6f, 10);
		Icon(p).DrawIn(b, Hearth.Inflate(icon, -6));
		int nx = icon.Right + 14;
		string name = PlayPresets.Name(p);
		Hearth.InkBold(b, Hearth.Truncate(name, r.Right - Inner - nx, 0.95f), new Vector2(nx, ty + 2), Hearth.Quill, 0.95f);
		// “推荐”“现在用的”骑在告示上沿，不和名字、星星抢地方（德语、俄语名字长）。
		if (p == PlayPreset.Social)
		{
			Hearth.Tag(b, new Vector2(r.X + Inner, r.Y - 12), Tr.Get("preset.recommended", "推荐"), Hearth.LeafDeep, Hearth.Slip, 0.6f);
		}
		if (current)
		{
			string now = Tr.Get("preset.current", "现在用的");
			Hearth.Tag(b, new Vector2(r.Right - Inner - Hearth.TagWidth(now, 0.6f), r.Y - 12), now, Hearth.Amber, Hearth.Slip, 0.6f);
		}
		// token 用量：几颗星，字太长就截短给星星留地方。
		const int starStep = 20;
		int sy = ty + Hearth.LineHeight(0.95f) + 6;
		string cost = Hearth.Truncate(Tr.Get("preset.cost", "token 用量"), r.Right - Inner - nx - starStep * 3 - 8, 0.7f);
		Hearth.Ink(b, cost, new Vector2(nx, sy), Hearth.QuillSoft, 0.7f);
		int sx = nx + (int)Hearth.Width(cost, 0.7f) + 8;
		for (int i = 0; i < 3; i++)
		{
			(i < PlayPresets.Stars(p) ? AppIcons.Reviews : AppIcons.StarEmpty).Draw(b, sx + i * starStep, sy + 2, 1);
		}
		ty += IconSize + 12;
		Hearth.Ink(b, Tr.Get("preset.includes", "开了这些："), new Vector2(r.X + Inner, ty), Hearth.QuillPale, 0.74f);
		ty += Hearth.LineHeight(0.74f) + 12;
		foreach (string item in PlayPresets.Includes(p))
		{
			Hearth.FillRounded(b, new Rectangle(r.X + Inner + 2, ty + 9, 6, 6), tone, 3);
			foreach (string line in Hearth.WrapLines(item, r.Width - Inner * 2 - 18, 0.78f))
			{
				Hearth.Ink(b, line, new Vector2(r.X + Inner + 18, ty), Hearth.Quill, 0.78f);
				ty += Hearth.LineHeight(0.78f);
			}
			ty += 4;
		}
		List<string> warn = Warning(c, p, r.Width);
		if (warn.Count > 0)
		{
			ty += 8;
			foreach (string line in warn)
			{
				Hearth.Ink(b, line, new Vector2(r.X + Inner, ty), Hearth.Rose, 0.72f);
				ty += Hearth.LineHeight(0.72f);
			}
		}
		Rectangle btn = new Rectangle(r.X + Inner, r.Bottom - Inner - ButtonH, r.Width - Inner * 2, ButtonH);
		Hearth.PressPlate(b, btn, current ? Tr.Get("preset.chosen", "正在用") : Tr.Get("preset.choose", "就这个"), primary: !current, hover: Hearth.Hover(btn, _view), disabled: current && !_firstRun);
		if (!current || _firstRun)
		{
			hits.Add(btn, () => Choose(p), _view);
		}
	}

	private void Choose(PlayPreset? p)
	{
		ModConfig c = Ctx.Config();
		if (p is PlayPreset preset)
		{
			PlayPresets.Apply(c, preset);
			Game1.playSound("newArtifact");
			Host.Notice(Tr.Get("preset.applied", "换成“{{name}}”了。", ("name", PlayPresets.Name(preset))));
		}
		else
		{
			c.PlayPreset = "keep";
			Game1.playSound("smallSelect");
		}
		Ctx.SaveConfig(c);
		if (_firstRun)
		{
			Host.Back();
		}
	}
}
