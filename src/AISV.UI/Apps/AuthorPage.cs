using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Promo;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>
/// 作者轶事：作者介绍、作品（有资料时放最上面，只介绍不带链接）、镇上的人在委托板上问的一题，和开发手记。
/// 介绍、手记、截图、问答都从 assets/author/anecdotes.json 来（见 <see cref="AuthorCorner"/>），这里只管怎么画。
/// </summary>
internal sealed class AuthorPage : ShellPage
{
	private readonly Scroller _scroll = new Scroller();

	private readonly AuthorCorner _corner;

	private readonly IReadOnlyList<AuthorNote> _notes;

	private Rectangle _view;

	private string _answerLine = "";

	private bool _answerRight;

	private bool _toQuestion;

	private int _questionY = -1;

	private int _jumped;

	private int _steady;

	public AuthorPage(ShellContext ctx, bool toQuestion = false) : base(ctx)
	{
		_toQuestion = toQuestion;
		_corner = ctx.Promo?.Corner ?? AuthorCorner.Empty;
		_notes = _corner.Notes();
	}

	public override string Title => Tr.Get("apps.author", "作者轶事");

	/// <summary>应用格子下面那一行。</summary>
	public static string Summary(ShellContext ctx)
	{
		AuthorQuestion? q = ctx.Promo?.OpenQuestion();
		if (q != null)
		{
			return Tr.Get("author.summaryAsk", "{{npc}}有个问题想问你", ("npc", ctx.Display(q.Asker)));
		}
		PromoCampaign? c = ctx.Promo?.Content.Available == true ? ctx.Promo.Content.Campaign : null;
		return c?.HasGame == true ? Tr.Get("author.summaryGame", "新作品《{{game}}》", ("game", c.Game)) : Tr.Get("author.summary", "作者和这个 mod 的故事");
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		int pad = area.Width < 900 ? 16 : 32;
		int w = Math.Min(area.Width - pad * 2 - 12, 900), x = area.X + (area.Width - w) / 2;
		Hearth.BeginClip(b, area);
		int y = area.Y + 20 - _scroll.Offset;
		y = DrawAuthor(b, x, y, w) + 18;
		y = DrawWork(b, x, y, w) + 18;
		int questionTop = y + _scroll.Offset - area.Y - 20;
		y = DrawQuestion(b, hits, x, y, w);
		if (_notes.Count > 0)
		{
			y = DrawSection(b, Tr.Get("author.notesTitle", "开发手记"), x, y, w);
		}
		foreach (AuthorNote note in _notes)
		{
			y = DrawNote(b, note, x, y, w) + 14;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 12);
		if (_toQuestion)
		{
			// 从委托板点进来：滚到那一题（Finish 之后 Max 才是对的）。封面图晚几帧才加载好会把题目往下推，
			// 所以位置变了就再跳一次，连续几帧不变才停；玩家自己滚了也停。
			if (_questionY >= 0 && _scroll.Offset != _jumped)
			{
				_toQuestion = false;
			}
			else if (questionTop != _questionY)
			{
				_questionY = questionTop;
				_steady = 0;
				_scroll.By(_questionY - _scroll.Offset);
				_jumped = _scroll.Offset;
			}
			else if (++_steady > 30)
			{
				_toQuestion = false;
			}
		}
	}

	private int DrawAuthor(SpriteBatch b, int x, int y, int w)
	{
		const int inner = 22, face = 96;
		int tx = x + inner + face + 20, tw = Math.Max(80, x + w - inner - tx);
		string name = Campaign()?.Author is { Length: > 0 } campaignAuthor ? campaignAuthor : _corner.AuthorName is { Length: > 0 } own ? own : PromoCampaign.DefaultAuthor;
		string badge = Tr.Get("author.tag", "本 mod 作者");
		int badgeW = Hearth.TagWidth(badge, 0.62f);
		int badgeH = Hearth.LineHeight(0.62f) + 10;
		bool badgeInline = tw >= badgeW + 80;
		int headerH = Hearth.LineHeight(1.05f) + (badgeInline ? 12 : badgeH + 14);
		List<string> intro = Hearth.WrapLines(_corner.Intro, tw, 0.8f);
		int lh = Hearth.LineHeight(0.8f);
		int h = Math.Max(face + inner * 2, inner * 2 + headerH + 10 + intro.Count * lh);
		Rectangle r = new Rectangle(x, y, w, h);
		Hearth.CardSlip(b, r, fill: Hearth.Honey);
		Rectangle avatar = new Rectangle(x + inner, y + inner, face, face);
		Hearth.Bordered(b, avatar, Hearth.Slip, Hearth.QuillPale, 12);
		if (Image(_corner.Avatar) is Texture2D photo && photo.Width > 0 && photo.Height > 0)
		{
			Rectangle frame = Hearth.Inflate(avatar, -6);
			float scale = Math.Min(frame.Width / (float)photo.Width, frame.Height / (float)photo.Height);
			int dw = Math.Max(1, (int)Math.Round(photo.Width * scale));
			int dh = Math.Max(1, (int)Math.Round(photo.Height * scale));
			Rectangle dest = new Rectangle(frame.X + (frame.Width - dw) / 2, frame.Y + (frame.Height - dh) / 2, dw, dh);
			b.Draw(photo, dest, Color.White);
		}
		else
		{
			AppIcons.Author.DrawIn(b, Hearth.Inflate(avatar, -4));
		}
		if (badgeInline)
		{
			int nameRoom = Math.Max(40, tw - badgeW - 14);
			string shownName = Hearth.Truncate(name, nameRoom, 1.05f);
			Hearth.InkBold(b, shownName, new Vector2(tx, y + inner), Hearth.Quill, 1.05f);
			Hearth.Tag(b, new Vector2(tx + Hearth.Width(shownName, 1.05f) + 14, y + inner + 6), badge, Hearth.LeafPale, Hearth.LeafDeep, 0.62f);
		}
		else
		{
			Hearth.InkBold(b, Hearth.Truncate(name, tw, 1.05f), new Vector2(tx, y + inner), Hearth.Quill, 1.05f);
			Hearth.Tag(b, new Vector2(tx, y + inner + Hearth.LineHeight(1.05f) + 4), badge, Hearth.LeafPale, Hearth.LeafDeep, 0.62f);
		}
		int ty = y + inner + headerH;
		foreach (string line in intro)
		{
			Hearth.Ink(b, line, new Vector2(tx, ty), Hearth.QuillSoft, 0.8f);
			ty += lh;
		}
		return r.Bottom;
	}

	private Texture2D? Image(string path) => path.Length > 0 ? Ctx.Promo?.CornerImages?.Get(path) : null;

	private PromoCampaign? Campaign() => Ctx.Promo?.Content.Available == true ? Ctx.Promo.Content.Campaign : null;

	/// <summary>作品：有资料时显示名字、一句话和封面；没有时说一句新作品的消息会放在这里。不放链接。</summary>
	private int DrawWork(SpriteBatch b, int x, int y, int w)
	{
		const int inner = 20;
		PromoCampaign? c = Campaign();
		int tw = w - inner * 2;
		if (c?.HasGame != true)
		{
			List<string> lines = Hearth.WrapLines(Tr.Get("author.noWork", "新作品有消息时会放在这里。"), tw, 0.78f);
			int h0 = inner * 2 + Hearth.LineHeight(0.95f) + 8 + lines.Count * Hearth.LineHeight(0.78f);
			Hearth.CardSlip(b, new Rectangle(x, y, w, h0));
			Hearth.InkBold(b, Tr.Get("author.worksTitle", "作品"), new Vector2(x + inner, y + inner), Hearth.LeafDeep, 0.95f);
			int ly = y + inner + Hearth.LineHeight(0.95f) + 8;
			foreach (string line in lines)
			{
				Hearth.Ink(b, line, new Vector2(x + inner, ly), Hearth.QuillPale, 0.78f);
				ly += Hearth.LineHeight(0.78f);
			}
			return y + h0;
		}
		Texture2D? cover = c.Image.Length > 0 ? Ctx.Promo!.Content.Texture(c.Image) : null;
		int coverH = cover == null ? 0 : Math.Min(360, (int)(tw * (cover.Height / (float)Math.Max(1, cover.Width))));
		List<string> line1 = c.Line.Length > 0 ? Hearth.WrapLines(ShellText.Clean(c.Line), tw, 0.8f) : new List<string>();
		int h = inner * 2 + Hearth.LineHeight(0.95f) + 8 + Hearth.LineHeight(1.05f) + 6 + line1.Count * Hearth.LineHeight(0.8f) + (coverH > 0 ? coverH + 14 : 0);
		Hearth.CardSlip(b, new Rectangle(x, y, w, h));
		int ty = y + inner;
		Hearth.InkBold(b, Tr.Get("author.worksTitle", "作品"), new Vector2(x + inner, ty), Hearth.LeafDeep, 0.95f);
		ty += Hearth.LineHeight(0.95f) + 8;
		if (cover != null)
		{
			int coverW = (int)(coverH * (cover.Width / (float)Math.Max(1, cover.Height)));
			b.Draw(cover, new Rectangle(x + inner, ty, coverW, coverH), Color.White);
			ty += coverH + 14;
		}
		Hearth.InkBold(b, "《" + c.Game + "》", new Vector2(x + inner, ty), Hearth.Quill, 1.05f);
		ty += Hearth.LineHeight(1.05f) + 6;
		foreach (string line in line1)
		{
			Hearth.Ink(b, line, new Vector2(x + inner, ty), Hearth.QuillSoft, 0.8f);
			ty += Hearth.LineHeight(0.8f);
		}
		return y + h;
	}

	/// <summary>委托板上那一题：三个答案按钮，答对发谢礼。</summary>
	private int DrawQuestion(SpriteBatch b, Hits hits, int x, int y, int w)
	{
		AuthorQuestion? q = Ctx.Promo?.OpenQuestion();
		if (q == null && _answerLine.Length == 0)
		{
			return y;
		}
		const int inner = 20;
		int tw = w - inner * 2;
		int lh = Hearth.LineHeight(0.84f);
		List<string> text = q != null ? Hearth.WrapLines(q.Text, tw, 0.84f) : new List<string>();
		List<string> result = _answerLine.Length > 0 ? Hearth.WrapLines(_answerLine, tw, 0.78f) : new List<string>();
		int buttons = q != null ? q.Choices.Count : 0;
		int h = inner * 2 + Hearth.LineHeight(0.95f) + 8 + text.Count * lh + (buttons > 0 ? 12 + buttons * 52 : 0) + (result.Count > 0 ? 10 + result.Count * Hearth.LineHeight(0.78f) : 0);
		Rectangle r = new Rectangle(x, y, w, h);
		Hearth.Bordered(b, r, Hearth.AmberPale, Hearth.Amber);
		int ty = y + inner;
		string head = q != null ? Tr.Get("author.askTitle", "{{npc}}在委托板上问", ("npc", Ctx.Display(q.Asker))) : Tr.Get("author.askDone", "委托板上的问题");
		Hearth.InkBold(b, head, new Vector2(x + inner, ty), Hearth.Quill, 0.95f);
		ty += Hearth.LineHeight(0.95f) + 8;
		foreach (string line in text)
		{
			Hearth.Ink(b, line, new Vector2(x + inner, ty), Hearth.Quill, 0.84f);
			ty += lh;
		}
		if (q != null)
		{
			ty += 12;
			for (int i = 0; i < q.Choices.Count; i++)
			{
				int choice = i;
				Rectangle btn = new Rectangle(x + inner, ty, Math.Min(tw, 420), 44);
				Hearth.PressPlate(b, btn, q.Choices[i], hover: Hearth.Hover(btn, _view));
				hits.Add(btn, () => Answer(q, choice), _view);
				ty += 52;
			}
		}
		if (result.Count > 0)
		{
			ty += 10;
			foreach (string line in result)
			{
				Hearth.Ink(b, line, new Vector2(x + inner, ty), _answerRight ? Hearth.LeafDeep : Hearth.Rose, 0.78f);
				ty += Hearth.LineHeight(0.78f);
			}
		}
		return r.Bottom + 18;
	}

	private void Answer(AuthorQuestion q, int choice)
	{
		if (Ctx.Promo == null)
		{
			return;
		}
		(bool right, string message) = Ctx.Promo.Answer(q, choice);
		if (message.Length == 0)
		{
			// 两下点得太快，第二下这题已经答过了：别把答对的那句盖掉。
			return;
		}
		_answerRight = right;
		_answerLine = message;
		if (right)
		{
			Host.Notice(message);
		}
	}

	private static int DrawSection(SpriteBatch b, string title, int x, int y, int w)
	{
		Hearth.InkBold(b, title, new Vector2(x + 4, y), Hearth.LeafDeep, 0.95f);
		return y + Hearth.LineHeight(0.95f) + 10;
	}

	/// <summary>一篇手记：标题、正文，有截图时放在正文下面（按卡片宽度等比缩，最高 320）。</summary>
	private int DrawNote(SpriteBatch b, AuthorNote note, int x, int y, int w)
	{
		const int inner = 20;
		int tw = w - inner * 2;
		List<string> body = Hearth.WrapLines(note.Body, tw, 0.78f);
		Texture2D? shot = Image(note.Image);
		int shotH = shot == null ? 0 : Math.Min(320, (int)(tw * (shot.Height / (float)Math.Max(1, shot.Width))));
		int shotW = shot == null ? 0 : (int)(shotH * (shot.Width / (float)Math.Max(1, shot.Height)));
		int h = inner * 2 + Hearth.LineHeight(0.88f) + 6 + body.Count * Hearth.LineHeight(0.78f) + (shotH > 0 ? 12 + shotH : 0);
		Rectangle r = new Rectangle(x, y, w, h);
		if (r.Bottom < _view.Y || r.Y > _view.Bottom)
		{
			return r.Bottom;
		}
		Hearth.CardSlip(b, r);
		Hearth.FillRounded(b, new Rectangle(r.X, r.Y + 14, 5, r.Height - 28), Hearth.Leaf, 2);
		int ty = y + inner;
		Hearth.InkBold(b, note.Title, new Vector2(x + inner, ty), Hearth.Quill, 0.88f);
		ty += Hearth.LineHeight(0.88f) + 6;
		foreach (string line in body)
		{
			Hearth.Ink(b, line, new Vector2(x + inner, ty), Hearth.QuillSoft, 0.78f);
			ty += Hearth.LineHeight(0.78f);
		}
		if (shot != null && shotH > 0)
		{
			Rectangle frame = new Rectangle(x + inner, ty + 12, shotW, shotH);
			Hearth.Bordered(b, Hearth.Inflate(frame, 3), Hearth.Slip, Hearth.SlipEdge, 6);
			b.Draw(shot, frame, Color.White);
		}
		return r.Bottom;
	}
}
