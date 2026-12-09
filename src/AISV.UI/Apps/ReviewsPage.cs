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

/// <summary>评价：左边总评（平均星数、各星级多少条，点一行只看这一档），右边每位村民写给农夫的一条评价，点开看四项声望。</summary>
internal sealed class ReviewsPage : ShellPage
{
	private sealed class CardCache
	{
		public readonly ReviewEntry Entry;

		public readonly string Title;

		public readonly string[] BodyRaw;

		public readonly string? MemoryRaw;

		public readonly string Verified;

		public readonly string Helpful;

		public int WrapWidth = -1;

		public string TruncatedTitle = "";

		public readonly List<string> WrappedBody = new List<string>();

		public readonly List<string> WrappedMemory = new List<string>();

		public CardCache(ReviewEntry entry, string title, string[] bodyRaw, string? memoryRaw, string verified, string helpful)
		{
			Entry = entry;
			Title = title;
			BodyRaw = bodyRaw;
			MemoryRaw = memoryRaw;
			Verified = verified;
			Helpful = helpful;
		}
	}

	private static readonly Color AxisGenerosityColor = new Color(214, 104, 140);

	private static readonly Color AxisReliabilityColor = new Color(54, 150, 140);

	private static readonly Color AxisCharismaColor = new Color(84, 140, 214);

	private static readonly Color AxisMysteryColor = new Color(146, 100, 200);

	private readonly Scroller _scroll = new Scroller();

	private readonly HashSet<string> _open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly int[] _fill = new int[5];

	private readonly List<CardCache> _cards = new List<CardCache>();

	private readonly string[] _starLabels = new string[5];

	private readonly string[] _distTexts = new string[5];

	private readonly List<string> _subLines = new List<string>();

	private List<ReviewEntry> _all = new List<ReviewEntry>();

	private string _subRaw = "";

	private int _subWrapWidth = -1;

	private string _avgText = "0.0";

	private int[] _avgFill = new int[5];

	private string _countText = "";

	private int[] _dist = new int[5];

	private int _maxDist = 1;

	private int _filter;

	private bool _loaded;

	private Rectangle _view;

	public ReviewsPage(ShellContext ctx) : base(ctx)
	{
	}

	public override string Title => Tr.Get("review.title", "评价");

	public override void Reload()
	{
		if (!_loaded)
		{
			_loaded = true;
			_all = AppData.Reviews(Ctx);
			RebuildCache();
		}
	}

	private void RebuildCache()
	{
		_cards.Clear();
		string farmer = ShellText.Clean(Game1.player?.Name ?? "");
		_subRaw = Tr.Get("review.sub", "山谷怎么看{{farmer}}", ("farmer", farmer));
		_subWrapWidth = -1;
		float avg = FarmerReviews.Average(_all.Select(e => e.Review.Stars));
		_avgText = avg.ToString("0.0");
		_avgFill = FarmerReviews.StarFill(avg);
		_countText = Tr.Get("review.count", "收到 {{count}} 句评语", ("count", _all.Count));
		_dist = FarmerReviews.Distribution(_all.Select(e => e.Review.Stars));
		_maxDist = 1;
		for (int i = 0; i < 5; i++)
		{
			if (_dist[i] > _maxDist)
			{
				_maxDist = _dist[i];
			}
			_starLabels[i] = Tr.Get("review.starN", "{{n}} 星", ("n", i + 1));
			_distTexts[i] = _dist[i].ToString();
		}
		for (int i = 0; i < _all.Count; i++)
		{
			ReviewEntry e = _all[i];
			Review rv = e.Review;
			uint hash = FarmerReviews.StableHash(e.Npc);
			string title = Line(rv.Title, hash);
			string[] bodyRaw = new string[rv.Body.Count];
			for (int j = 0; j < rv.Body.Count; j++)
			{
				bodyRaw[j] = Line(rv.Body[j], hash);
			}
			string? memoryRaw = rv.Memory == null ? null : Line(rv.Memory, hash);
			string verified = e.Input.IsStranger ? Tr.Get("review.unverified", "还没打过交道") : Tr.Get("review.verified", "认证邻居 · 聊了 {{talks}} 次 · 送了 {{gifts}} 份礼", ("talks", e.Input.Talks), ("gifts", e.Input.Gifts));
			string helpful = rv.Helpful == 0 ? Tr.Get("review.helpful.none", "还没人觉得有用") : Tr.Get("review.helpful", "{{count}} 位村民点头", ("count", rv.Helpful));
			_cards.Add(new CardCache(e, title, bodyRaw, memoryRaw, verified, helpful));
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (_all.Count == 0)
		{
			Kit.Empty(b, new Rectangle(area.X, area.Y + area.Height / 3, area.Width, 80), Tr.Get("review.empty", "还没有人写评价"), Tr.Get("review.emptyHint", "先去和镇上的人打打招呼吧。"));
			return;
		}
		Rectangle side = new Rectangle(area.X + 16, area.Y + 16, 340, area.Height - 32);
		Summary(b, side, hits);
		_view = new Rectangle(side.Right + 20, area.Y + 8, area.Right - 8 - side.Right - 20, area.Height - 16);
		Cards(b, hits);
	}

	private void Summary(SpriteBatch b, Rectangle r, Hits hits)
	{
		Hearth.CardSlip(b, r);
		int x = r.X + 26, w = r.Width - 52;
		int y = r.Y + 24;
		if (_subWrapWidth != w)
		{
			_subWrapWidth = w;
			_subLines.Clear();
			_subLines.AddRange(Hearth.WrapLines(_subRaw, w, 0.82f));
		}
		for (int i = 0; i < _subLines.Count; i++)
		{
			Hearth.InkBold(b, _subLines[i], new Vector2(x, y), Hearth.Quill, 0.82f);
			y += Hearth.LineHeight(0.82f);
		}
		y += 14;
		Hearth.Ink(b, _avgText, new Vector2(x, y), Hearth.Quill, 1.6f, Game1.dialogueFont);
		int bw = (int)Hearth.Measure(_avgText, 1.6f, Game1.dialogueFont).X;
		Hearth.Ink(b, "/ 5", new Vector2(x + bw + 10, y + 42), Hearth.QuillPale, 0.8f);
		y += 92;
		Stars(b, x, y, _avgFill, 2);
		y += 44;
		Hearth.Ink(b, _countText, new Vector2(x, y), Hearth.QuillSoft, 0.74f);
		y += 46;
		for (int s = 5; s >= 1; s--)
		{
			Rectangle row = new Rectangle(x - 10, y - 6, w + 20, 40);
			bool on = _filter == s;
			if (on)
			{
				Hearth.FillRounded(b, row, Hearth.AmberPale, 10);
			}
			else if (Hearth.Hover(row))
			{
				Hearth.FillRounded(b, row, Hearth.ParchmentDeep, 10);
			}
			Hearth.Ink(b, _starLabels[s - 1], new Vector2(x, y), Hearth.Quill, 0.72f);
			Rectangle track = new Rectangle(x + 60, y + 9, w - 60 - 40, 12);
			Hearth.FillRounded(b, track, Hearth.Seam, 6);
			if (_dist[s - 1] > 0)
			{
				Hearth.FillRounded(b, new Rectangle(track.X, track.Y, Math.Max(12, track.Width * _dist[s - 1] / _maxDist), track.Height), Hearth.Amber, 6);
			}
			string n = _distTexts[s - 1];
			Hearth.Ink(b, n, new Vector2(x + w - Hearth.Width(n, 0.7f), y), Hearth.QuillSoft, 0.7f);
			int k = s;
			hits.Add(row, () =>
			{
				Game1.playSound("smallSelect");
				_filter = _filter == k ? 0 : k;
				_scroll.Reset();
			});
			y += 44;
		}
		if (_filter != 0)
		{
			y += 6;
			string all = Tr.Get("review.showAll", "看全部");
			Rectangle btn = new Rectangle(x, y, (int)Hearth.Width(all, 0.8f) + 40, 42);
			Hearth.PressPlate(b, btn, all, hover: Hearth.Hover(btn), scale: 0.8f);
			hits.Add(btn, () =>
			{
				_filter = 0;
				_scroll.Reset();
			});
		}
	}

	private static void Stars(SpriteBatch b, int x, int y, int[] fill, int scale)
	{
		int step = 16 * scale + 4 * scale;
		for (int i = 0; i < 5; i++)
		{
			AppIcons.StarEmpty.Draw(b, x + i * step, y, scale);
			if (fill[i] > 0)
			{
				AppIcons.Reviews.Draw(b, x + i * step, y, scale, columns: fill[i] == 2 ? 16 : 8);
			}
		}
	}

	private void Cards(SpriteBatch b, Hits hits)
	{
		Hearth.BeginClip(b, _view);
		int x = _view.X + 8, w = _view.Width - 32;
		int y = _view.Y + 8 - _scroll.Offset;
		for (int i = 0; i < _cards.Count; i++)
		{
			CardCache c = _cards[i];
			if (_filter != 0 && c.Entry.Review.Stars != _filter)
			{
				continue;
			}
			y = Card(b, c, x, y, w, hits) + 14;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, _view, y, 8);
	}

	private int Card(SpriteBatch b, CardCache c, int x, int y, int w, Hits hits)
	{
		ReviewEntry e = c.Entry;
		Review rv = e.Review;
		bool open = _open.Contains(e.Npc);
		int tx = x + 24 + 64 + 18, tw = x + w - 24 - tx;
		if (c.WrapWidth != tw)
		{
			c.WrapWidth = tw;
			c.TruncatedTitle = Hearth.Truncate(c.Title, tw, 0.84f);
			c.WrappedBody.Clear();
			for (int i = 0; i < c.BodyRaw.Length; i++)
			{
				c.WrappedBody.AddRange(Hearth.WrapLines(c.BodyRaw[i], tw, 0.76f));
			}
			c.WrappedMemory.Clear();
			if (c.MemoryRaw != null)
			{
				c.WrappedMemory.AddRange(Hearth.WrapLines(c.MemoryRaw, tw - 36, 0.7f));
			}
		}
		List<string> body = c.WrappedBody;
		List<string> memLines = c.WrappedMemory;
		int h = 24 + 34 + 36 + body.Count * Hearth.LineHeight(0.76f) + (memLines.Count > 0 ? 16 + memLines.Count * Hearth.LineHeight(0.7f) + 20 : 0) + 18 + 30 + (open ? 150 : 0) + 16;
		Rectangle r = new Rectangle(x, y, w, h);
		if (r.Bottom < _view.Y || r.Y > _view.Bottom)
		{
			return r.Bottom;
		}
		bool hover = Hearth.Hover(r, _view);
		Hearth.Bordered(b, r, Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 14);
		Kit.Avatar(b, new Rectangle(x + 24, y + 24, 64, 64), Ctx, e.Npc);
		Hearth.InkBold(b, e.Name, new Vector2(tx, y + 22), Hearth.Quill, 0.88f);
		for (int i = 0; i < 5; i++)
		{
			_fill[i] = i < rv.Stars ? 2 : 0;
		}
		Stars(b, (int)(tx + Hearth.Width(e.Name, 0.88f) + 16), y + 26, _fill, 1);
		int ly = y + 58;
		Hearth.InkBold(b, c.TruncatedTitle, new Vector2(tx, ly), Hearth.Quill, 0.84f);
		ly += 36;
		for (int i = 0; i < body.Count; i++)
		{
			Hearth.Ink(b, body[i], new Vector2(tx, ly), Hearth.QuillSoft, 0.76f);
			ly += Hearth.LineHeight(0.76f);
		}
		if (memLines.Count > 0)
		{
			ly += 16;
			Rectangle q = new Rectangle(tx, ly - 8, tw, memLines.Count * Hearth.LineHeight(0.7f) + 16);
			Hearth.FillRounded(b, q, Hearth.ParchmentDeep, 10);
			Hearth.FillRounded(b, new Rectangle(q.X, q.Y, 4, q.Height), Hearth.Amber, 2);
			for (int i = 0; i < memLines.Count; i++)
			{
				Hearth.Ink(b, memLines[i], new Vector2(q.X + 20, ly), Hearth.Quill, 0.7f);
				ly += Hearth.LineHeight(0.7f);
			}
			ly += 20;
		}
		ly += 18;
		Hearth.HLine(b, tx, ly - 8, tw, Hearth.Seam);
		Hearth.Ink(b, c.Verified, new Vector2(tx, ly), e.Input.IsStranger ? Hearth.QuillPale : Hearth.LeafDeep, 0.64f);
		string more = open ? Tr.Get("review.less", "收起") : Tr.Get("review.more", "看声望");
		float mw = Hearth.Width(more, 0.64f);
		Hearth.Ink(b, more, new Vector2(tx + tw - mw, ly), Hearth.Leaf, 0.64f);
		Hearth.Ink(b, c.Helpful, new Vector2(tx + tw - mw - 24 - Hearth.Width(c.Helpful, 0.64f), ly), Hearth.QuillPale, 0.64f);
		if (open)
		{
			Axes(b, rv.Axes, e.Name, tx, ly + 36, tw);
		}
		string npc = e.Npc;
		hits.Add(r, () =>
		{
			Game1.playSound("smallSelect");
			if (!_open.Remove(npc))
			{
				_open.Add(npc);
			}
		}, _view);
		return r.Bottom;
	}

	private static void Axes(SpriteBatch b, ReviewAxes a, string name, int x, int y, int w)
	{
		Hearth.InkBold(b, Tr.Get("review.axes", "在{{name}}眼里", ("name", name)), new Vector2(x, y), Hearth.Quill, 0.72f);
		y += 32;
		int colW = (w - 20) / 2;
		AxisBar(b, Tr.Get("review.axis.generosity", "大方"), a.Generosity, AxisGenerosityColor, x, y, colW);
		AxisBar(b, Tr.Get("review.axis.reliability", "靠得住"), a.Reliability, AxisReliabilityColor, x + colW + 20, y, colW);
		AxisBar(b, Tr.Get("review.axis.charisma", "讨人喜欢"), a.Charisma, AxisCharismaColor, x, y + 50, colW);
		AxisBar(b, Tr.Get("review.axis.mystery", "神秘"), a.Mystery, AxisMysteryColor, x + colW + 20, y + 50, colW);
	}

	private static void AxisBar(SpriteBatch b, string label, float? value, Color tint, int bx, int by, int colW)
	{
		Hearth.Ink(b, label, new Vector2(bx, by), Hearth.QuillSoft, 0.66f);
		Rectangle track = new Rectangle(bx, by + 26, colW, 10);
		Hearth.FillRounded(b, track, Hearth.Seam, 5);
		if (value is float v)
		{
			Hearth.FillRounded(b, new Rectangle(track.X, track.Y, Math.Max(10, (int)(track.Width * v / 100f)), track.Height), tint, 5);
		}
		else
		{
			string none = Tr.Get("review.axis.none", "没数据");
			Hearth.Ink(b, none, new Vector2(bx + colW - Hearth.Width(none, 0.6f), by), Hearth.QuillPale, 0.6f);
		}
	}

	/// <summary>评价里一句话的文字（值填进 {{…}}）。</summary>
	private static string Line(ReviewLine line, uint hash)
	{
		string text = Template(line.Key, hash);
		foreach ((string name, string value) in line.Values)
		{
			text = text.Replace("{{" + name + "}}", value);
		}
		return text;
	}

	private static string Template(string key, uint hash) => key switch
	{
		"stranger.title" => (int)(hash % 6u) switch
		{
			0 => Tr.Get("review.stranger.title", "好像没见过？"),
			1 => Tr.Get("review.stranger.title.1", "刚搬来的那位？"),
			2 => Tr.Get("review.stranger.title.2", "还没说上话"),
			3 => Tr.Get("review.stranger.title.3", "擦肩而过的新邻居"),
			4 => Tr.Get("review.stranger.title.4", "只闻其名，未见其人"),
			_ => Tr.Get("review.stranger.title.5", "远远打过个照面")
		},
		"stranger.body" => (int)((hash >> 3) % 6u) switch
		{
			0 => Tr.Get("review.stranger.body", "只远远见过一回，扛着锄头经过。先给三星，暂时挑不出毛病。"),
			1 => Tr.Get("review.stranger.body.1", "镇上都在说新来的农夫搬进老农场了，还没正式聊过，先给个三星。"),
			2 => Tr.Get("review.stranger.body.2", "在广场边上见过背影，看着挺勤快的。还不熟，先留个中间分。"),
			3 => Tr.Get("review.stranger.body.3", "听说每天早出晚归忙得很，一直没碰上。等说上话了再来改分。"),
			4 => Tr.Get("review.stranger.body.4", "皮埃尔那边提过几嘴，不过本人还没打过照面，三星算是见面礼。"),
			_ => Tr.Get("review.stranger.body.5", "还没坐下来聊过天，好坏说不上来，先按镇上的规矩给三星吧。")
		},
		"title.5a" => Tr.Get("review.title.5a", "山谷第一好农夫！"),
		"title.5b" => Tr.Get("review.title.5b", "五星不够，想给十星"),
		"title.5c" => Tr.Get("review.title.5c", "全镇的门面担当"),
		"title.5d" => Tr.Get("review.title.5d", "无可挑剔的好邻居"),
		"title.4a" => Tr.Get("review.title.4a", "挺好，差一点就完美"),
		"title.4b" => Tr.Get("review.title.4b", "靠得住的邻居"),
		"title.4c" => Tr.Get("review.title.4c", "相处很舒心"),
		"title.4d" => Tr.Get("review.title.4d", "口碑一直不错"),
		"title.3a" => Tr.Get("review.title.3a", "还凑合"),
		"title.3b" => Tr.Get("review.title.3b", "中规中矩的农夫"),
		"title.3c" => Tr.Get("review.title.3c", "不功不过吧"),
		"title.3d" => Tr.Get("review.title.3d", "普普通通的邻居"),
		"title.2a" => Tr.Get("review.title.2a", "还有很大进步空间"),
		"title.2b" => Tr.Get("review.title.2b", "不太行"),
		"title.2c" => Tr.Get("review.title.2c", "稍微有点扣分"),
		"title.2d" => Tr.Get("review.title.2d", "离期待差了点"),
		"title.1a" => Tr.Get("review.title.1a", "见了绕道走"),
		"title.1b" => Tr.Get("review.title.1b", "能打零星就好了"),
		"title.1c" => Tr.Get("review.title.1c", "彻底拉黑了"),
		"title.1d" => Tr.Get("review.title.1d", "全镇最让人头疼"),
		"open.5" => (int)((hash >> 6) % 3u) switch
		{
			0 => Tr.Get("review.open.5", "全镇我都会推荐。"),
			1 => Tr.Get("review.open.5.1", "有这样的邻居，真是鹈鹕镇的福气。"),
			_ => Tr.Get("review.open.5.2", "每次碰见都让人心里踏实，挑不出一点毛病。")
		},
		"open.4" => (int)((hash >> 6) % 3u) switch
		{
			0 => Tr.Get("review.open.4", "常来看我，人也好，就一点小意见。"),
			1 => Tr.Get("review.open.4.1", "相处起来挺舒服的，镇上少有的好人缘。"),
			_ => Tr.Get("review.open.4.2", "平时挺照顾大家的，再多走动就满分了。")
		},
		"open.3" => (int)((hash >> 6) % 3u) switch
		{
			0 => Tr.Get("review.open.3", "没什么特别的，也不算差。"),
			1 => Tr.Get("review.open.3.1", "平常碰见会点点头，说不上多熟，也不讨人厌。"),
			_ => Tr.Get("review.open.3.2", "普普通通的一位邻居，中规中矩吧。")
		},
		"open.2" => (int)((hash >> 6) % 3u) switch
		{
			0 => Tr.Get("review.open.2", "原本以为这位农夫会更好些。"),
			1 => Tr.Get("review.open.2.1", "相处下来有点让人失望，希望以后能改改。"),
			_ => Tr.Get("review.open.2.2", "不是我挑刺，这阵子确实让人不太舒心。")
		},
		"open.1" => (int)((hash >> 6) % 3u) switch
		{
			0 => Tr.Get("review.open.1", "写这条，是为了让后来的人少受点罪。"),
			1 => Tr.Get("review.open.1.1", "真不想说重话，但这次实在忍不下去了。"),
			_ => Tr.Get("review.open.1.2", "要不是系统非得选颗星，我连这一颗都不想给。")
		},
		"rel.married" => Tr.Get("review.rel.married", "我们结婚了，照规矩我得在这儿说好话。"),
		"rel.engaged" => Tr.Get("review.rel.engaged", "我们订婚了！退货期还没过呢。"),
		"rel.dating" => Tr.Get("review.rel.dating", "我们在交往，难免有点偏心。"),
		"rel.divorced" => Tr.Get("review.rel.divorced", "我们离过婚。别问了。"),
		"promise.broken" => Tr.Get("review.promise.broken", "答应我的事没做到，老毛病了。"),
		"talk.hurt" => Tr.Get("review.talk.hurt", "前阵子说了句挺伤人的话。"),
		"gift.hated" => Tr.Get("review.gift.hated", "送过我{{item}}。我实在想不通。"),
		"gift.many" => (int)((hash >> 9) % 3u) switch
		{
			0 => Tr.Get("review.gift.many", "送的礼多到架子都摆不下了。"),
			1 => Tr.Get("review.gift.many.1", "隔三差五就带东西来看我，大方得有点不好意思。"),
			_ => Tr.Get("review.gift.many.2", "手头好东西总想着分我一份，家里都快堆成小山了。")
		},
		"gift.loved" => (int)((hash >> 11) % 3u) switch
		{
			0 => Tr.Get("review.gift.loved", "送过我{{item}}，太懂我了。"),
			1 => Tr.Get("review.gift.loved.1", "居然记得我最爱{{item}}，这份心意真难得。"),
			_ => Tr.Get("review.gift.loved.2", "上次收到{{item}}的时候，我乐了整整一下午。")
		},
		"gift.none" => (int)((hash >> 13) % 3u) switch
		{
			0 => Tr.Get("review.gift.none", "连一朵野花都没送过我。"),
			1 => Tr.Get("review.gift.none.1", "虽说礼轻情意重，不过至今还没收到过对方一点小东西。"),
			_ => Tr.Get("review.gift.none.2", "平时照面不少，就是从来两手空空。")
		},
		"gift.birthday" => (int)((hash >> 15) % 3u) switch
		{
			0 => Tr.Get("review.gift.birthday", "记得我的生日，比好些人强。"),
			1 => Tr.Get("review.gift.birthday.1", "生日那天专门记挂着我，心里暖洋洋的。"),
			_ => Tr.Get("review.gift.birthday.2", "能把我的生日放在心上，这份细心挺加分的。")
		},
		"talk.great" => (int)((hash >> 17) % 3u) switch
		{
			0 => Tr.Get("review.talk.great", "和这人说上几句，一整天都轻快。"),
			1 => Tr.Get("review.talk.great.1", "聊起天来特别投缘，每次都不知不觉说好久。"),
			_ => Tr.Get("review.talk.great.2", "说话温和又真诚，跟对方待一块儿很放松。")
		},
		"talk.awkward" => Tr.Get("review.talk.awkward", "我们聊天嘛……不太好形容。"),
		"talk.often" => (int)((hash >> 19) % 3u) switch
		{
			0 => Tr.Get("review.talk.often", "我们聊了 {{talks}} 次，对方的事我差不多都知道了。"),
			1 => Tr.Get("review.talk.often.1", "前前后后聊过 {{talks}} 回，早就像老熟人一样了。"),
			_ => Tr.Get("review.talk.often.2", "算下来已经谈了 {{talks}} 次心，彼此脾气都摸透了。")
		},
		"talk.rare" => (int)((hash >> 21) % 3u) switch
		{
			0 => Tr.Get("review.talk.rare", "话少得可怜，怕是记不住我的名字。"),
			1 => Tr.Get("review.talk.rare.1", "碰面大多匆匆点头就过，还没正经聊过几句。"),
			_ => Tr.Get("review.talk.rare.2", "平时挺少搭话的，总觉得隔着一层客气。")
		},
		"trust.high" => (int)((hash >> 23) % 3u) switch
		{
			0 => Tr.Get("review.trust.high", "家里钥匙交给对方我都放心。"),
			1 => Tr.Get("review.trust.high.1", "遇上难处第一个想到的就是对方，特别靠得住。"),
			_ => Tr.Get("review.trust.high.2", "这份交情经得起考验，说什么我都信得过。")
		},
		"trust.low" => Tr.Get("review.trust.low", "每回来过，我都得清点一下东西。"),
		"quiet.friend" => (int)((hash >> 25) % 3u) switch
		{
			0 => Tr.Get("review.quiet.friend", "不用刻意客套，光是在镇上碰见就觉得亲切。"),
			1 => Tr.Get("review.quiet.friend.1", "虽说平时各忙各的，这份默契的老交情一直都在。"),
			_ => Tr.Get("review.quiet.friend.2", "不必常把客气挂在嘴边，处久了心里自然踏实。")
		},
		"memory" => Tr.Get("review.memory", "还记得：“{{memory}}”"),
		_ => key
	};
}
