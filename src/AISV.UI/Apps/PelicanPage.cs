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

/// <summary>鹈鹕图：镇上的照片墙。上面一排发帖人的头像，下面一条条帖子（照片、点赞、配文、标签、两条评论）。</summary>
internal sealed class PelicanPage : ShellPage
{
	// 这次开游戏点过的赞。
	private static readonly HashSet<string> Liked = new HashSet<string>(StringComparer.Ordinal);

	private readonly Scroller _scroll = new Scroller();

	private readonly Dictionary<int, int> _postTops = new Dictionary<int, int>();

	private IReadOnlyList<PelicanPost> _posts = Array.Empty<PelicanPost>();

	private bool _loaded;

	private Rectangle _view;

	public PelicanPage(ShellContext ctx) : base(ctx)
	{
	}

	public override string Title => Tr.Get("pelican.title", "鹈鹕图");

	public override void Reload()
	{
		if (!_loaded)
		{
			_loaded = true;
			_posts = AppData.Posts(Ctx);
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction, 120);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		Hearth.Fill(b, area, Hearth.Parchment);
		if (_posts.Count == 0)
		{
			Kit.Empty(b, new Rectangle(area.X, area.Y + area.Height / 3, area.Width, 80), Tr.Get("pelican.empty", "还没有人发帖"), Tr.Get("pelican.emptyHint", "等镇上有点新鲜事，大家就会来晒了。"));
			return;
		}
		int colW = Math.Min(660, area.Width - 60);
		int x = area.Center.X - colW / 2;
		Hearth.BeginClip(b, area);
		int y = area.Y + 20 - _scroll.Offset;
		y = Stories(b, x, y, colW, hits) + 20;
		for (int i = 0; i < _posts.Count; i++)
		{
			_postTops[i] = y + _scroll.Offset - area.Y;
			y = Post(b, _posts[i], x, y, colW, hits) + 24;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y, 12);
	}

	/// <summary>发帖人头像一排（带彩色圈），点一下跳到这人的第一条。</summary>
	private int Stories(SpriteBatch b, int x, int y, int w, Hits hits)
	{
		List<string> posters = _posts.Select(p => p.Npc).Distinct(StringComparer.OrdinalIgnoreCase).Take(Math.Max(1, w / 92)).ToList();
		int cx = x;
		foreach (string npc in posters)
		{
			Rectangle ring = new Rectangle(cx, y, 76, 76);
			Hearth.FillRounded(b, ring, new Color(232, 96, 140), 22);
			Hearth.FillRounded(b, new Rectangle(ring.X, ring.Y, ring.Width, ring.Height / 2), new Color(250, 176, 60), 22);
			Hearth.FillRounded(b, Hearth.Inflate(ring, -4), Hearth.Slip, 18);
			Kit.Avatar(b, Hearth.Inflate(ring, -8), Ctx, npc);
			string name = Hearth.Truncate(Ctx.Display(npc), 88, 0.6f);
			Hearth.Ink(b, name, new Vector2(ring.Center.X - Hearth.Width(name, 0.6f) / 2f, ring.Bottom + 6), Hearth.QuillSoft, 0.6f);
			int first = _posts.ToList().FindIndex(p => string.Equals(p.Npc, npc, StringComparison.OrdinalIgnoreCase));
			hits.Add(ring, () =>
			{
				if (_postTops.TryGetValue(first, out int top))
				{
					_scroll.By(top - 10 - _scroll.Offset);
					Game1.playSound("shwip");
				}
			}, _view);
			cx += 92;
		}
		return y + 76 + 34;
	}

	private int Post(SpriteBatch b, PelicanPost p, int x, int y, int w, Hits hits)
	{
		const int pad = 20;
		int photoH = Math.Min(w * 3 / 4, Math.Max(300, _view.Height * 3 / 5));
		List<string> caption = Hearth.WrapLines(Ctx.Display(p.Npc) + "  " + p.Caption, w - pad * 2, 0.76f);
		int h = 76 + photoH + 60 + caption.Count * Hearth.LineHeight(0.76f) + 34 + p.Comments.Count * 32 + 20;
		Rectangle card = new Rectangle(x, y, w, h);
		if (card.Bottom < _view.Y || card.Y > _view.Bottom)
		{
			return card.Bottom;
		}
		Hearth.CardSlip(b, card);
		Rectangle av = new Rectangle(x + pad, y + 16, 44, 44);
		Hearth.FillRounded(b, Hearth.Inflate(av, 3), new Color(232, 96, 140), 12);
		Kit.Avatar(b, av, Ctx, p.Npc);
		Hearth.InkBold(b, Ctx.Display(p.Npc), new Vector2(av.Right + 14, y + 16), Hearth.Quill, 0.8f);
		string sub = ShellText.Date(p.Day, p.Season, p.Year) + (p.Source == PostSource.Promo ? " · " + Tr.Get("pelican.sponsored", "来自祖祖城") : p.Source == PostSource.Photo ? " · " + Tr.Get("pelican.photo.sub", "小镇实拍") : "");
		Hearth.Ink(b, Hearth.Truncate(sub, Math.Max(60, w - pad * 2 - 58), 0.6f), new Vector2(av.Right + 14, y + 42), Hearth.QuillPale, 0.6f);
		Rectangle photo = new Rectangle(x, y + 76, w, photoH);
		Photo(b, photo, p);
		int ay = photo.Bottom + 14;
		string key = Key(p);
		bool liked = Liked.Contains(key);
		Rectangle heart = new Rectangle(x + pad - 4, ay - 4, 40, 40);
		HeartIcon(b, new Rectangle(heart.X + 6, heart.Y + 8, 28, 24), liked);
		hits.Add(heart, () =>
		{
			Game1.playSound(liked ? "smallSelect" : "dwop");
			if (!Liked.Remove(key))
			{
				Liked.Add(key);
			}
		}, _view);
		Bubble(b, new Rectangle(heart.Right + 14, ay + 4, 28, 24));
		string likes = Tr.Get("pelican.likes", "♥ {{count}}", ("count", p.Likes + (liked ? 1 : 0)));
		Hearth.InkBold(b, likes, new Vector2(x + w - pad - Hearth.Width(likes, 0.74f), ay + 4), Hearth.Quill, 0.74f);
		int ly = ay + 46;
		string poster = Ctx.Display(p.Npc);
		for (int i = 0; i < caption.Count; i++)
		{
			string line = caption[i];
			if (i == 0 && line.StartsWith(poster))
			{
				Hearth.InkBold(b, poster, new Vector2(x + pad, ly), Hearth.Quill, 0.76f);
				Hearth.Ink(b, line.Substring(poster.Length), new Vector2(x + pad + Hearth.Width(poster, 0.76f), ly), Hearth.Quill, 0.76f);
			}
			else
			{
				Hearth.Ink(b, line, new Vector2(x + pad, ly), Hearth.Quill, 0.76f);
			}
			ly += Hearth.LineHeight(0.76f);
		}
		Hearth.Ink(b, Hearth.Truncate(p.Hashtag, Math.Max(60, w - pad * 2), 0.72f), new Vector2(x + pad, ly + 4), Hearth.LeafDeep, 0.72f);
		ly += 38;
		foreach (PostComment c in p.Comments)
		{
			string who = Ctx.Display(c.Npc);
			Hearth.InkBold(b, who, new Vector2(x + pad, ly), Hearth.Quill, 0.68f);
			Hearth.Ink(b, Hearth.Truncate(c.Text, w - pad * 2 - Hearth.Width(who, 0.68f) - 12, 0.68f), new Vector2(x + pad + Hearth.Width(who, 0.68f) + 12, ly), Hearth.QuillSoft, 0.68f);
			ly += 32;
		}
		return card.Bottom;
	}

	/// <summary>照片：优先加载实景实拍（暖白拍立得相框 + 等比居中），其次作品海报，否则按季节画小风景。</summary>
	private void Photo(SpriteBatch b, Rectangle r, PelicanPost p)
	{
		if (!string.IsNullOrWhiteSpace(p.Image))
		{
			Texture2D? realTex = Ctx.ResolvePhotoTexture?.Invoke(p.Image);
			if (realTex != null && !realTex.IsDisposed && realTex.Width > 0 && realTex.Height > 0)
			{
				DrawPolaroidPhoto(b, r, realTex, p);
				return;
			}
			Texture2D? promoTex = Ctx.Promo?.Content.Texture(p.Image);
			if (promoTex != null && !promoTex.IsDisposed && promoTex.Width > 0 && promoTex.Height > 0)
			{
				Hearth.Fill(b, r, Hearth.Bark);
				float scale = Math.Min(r.Width / (float)promoTex.Width, r.Height / (float)promoTex.Height);
				int iw = Math.Max(1, (int)MathF.Round(promoTex.Width * scale)), ih = Math.Max(1, (int)MathF.Round(promoTex.Height * scale));
				b.Draw(promoTex, new Rectangle(r.Center.X - iw / 2, r.Center.Y - ih / 2, iw, ih), Color.White);
				return;
			}
		}
		(Color sky, Color skyLow, Color ground, Color speck) = SeasonColors(p.Season);
		int horizon = r.Y + r.Height * 7 / 10;
		const int bands = 12;
		for (int i = 0; i < bands; i++)
		{
			int by = r.Y + (horizon - r.Y) * i / bands;
			Hearth.Fill(b, new Rectangle(r.X, by, r.Width, (horizon - r.Y) / bands + 1), Color.Lerp(sky, skyLow, i / (float)bands));
		}
		Hearth.Fill(b, new Rectangle(r.X, horizon, r.Width, r.Bottom - horizon), ground);
		Hearth.Fill(b, new Rectangle(r.X, horizon, r.Width, 6), Color.Lerp(ground, Color.Black, 0.12f));
		uint seed = FarmerReviews.StableHash(p.Caption);
		Hearth.FillRounded(b, new Rectangle(r.Right - 120 - (int)(seed % 80), r.Y + 34, 56, 56), new Color(255, 236, 160), 28);
		for (int i = 0; i < 3; i++)
		{
			int cx = r.X + 40 + (int)((seed >> (i * 5)) % (uint)Math.Max(1, r.Width - 220));
			int cy = r.Y + 40 + i * 34 + (int)((seed >> (i * 3)) % 20);
			Hearth.FillRounded(b, new Rectangle(cx, cy, 110, 26), Color.White * 0.8f, 13);
			Hearth.FillRounded(b, new Rectangle(cx + 24, cy - 14, 56, 30), Color.White * 0.8f, 15);
		}
		for (int i = 0; i < 26; i++)
		{
			uint h = FarmerReviews.StableHash(p.Caption + i);
			int sx = r.X + (int)(h % (uint)r.Width), sy = r.Y + (int)((h >> 10) % (uint)r.Height);
			Hearth.FillRounded(b, new Rectangle(sx, sy, 6, 6), speck * 0.8f, 3);
		}
		NPC? npc = ShellText.Npc(p.Npc);
		Texture2D? portrait = null;
		try
		{
			portrait = npc?.Portrait;
		}
		catch
		{
		}
		if (portrait != null && !portrait.IsDisposed)
		{
			int size = Math.Min(r.Height - 40, 256);
			Rectangle frame = new Rectangle(r.Center.X - size / 2, r.Bottom - size - 10, size, size);
			int col = p.Expression % Math.Max(1, portrait.Width / 64);
			b.Draw(portrait, frame, new Rectangle(col * 64, 0, 64, 64), Color.White);
		}
		else if (npc?.Sprite?.Texture != null)
		{
			Rectangle frame = new Rectangle(r.Center.X - 64, horizon - 160, 128, 256);
			b.Draw(npc.Sprite.Texture, frame, new Rectangle(0, 0, 16, 32), Color.White);
		}
	}

	private static void DrawPolaroidPhoto(SpriteBatch b, Rectangle r, Texture2D tex, PelicanPost p)
	{
		Hearth.Fill(b, r, Hearth.ParchmentDeep);
		int padX = Math.Min(16, Math.Max(6, r.Width / 28));
		int padY = Math.Min(12, Math.Max(6, r.Height / 26));
		Rectangle frame = new Rectangle(r.X + padX, r.Y + padY, Math.Max(40, r.Width - padX * 2), Math.Max(40, r.Height - padY * 2));
		Hearth.Fill(b, new Rectangle(frame.X + 3, frame.Y + 4, frame.Width, frame.Height), Color.Black * 0.16f);
		Hearth.Bordered(b, frame, new Color(255, 250, 238), Hearth.Seam, 6, 2);

		int chinH = Math.Clamp(Hearth.LineHeight(0.62f) + 10, 34, Math.Max(34, frame.Height / 4));
		Rectangle well = new Rectangle(frame.X + 10, frame.Y + 10, Math.Max(20, frame.Width - 20), Math.Max(20, frame.Height - 10 - chinH));
		Hearth.Fill(b, Hearth.Inflate(well, 1), Hearth.Seam);
		Hearth.Fill(b, well, new Color(44, 32, 24));

		float scale = Math.Min(well.Width / (float)tex.Width, well.Height / (float)tex.Height);
		int iw = Math.Max(1, (int)MathF.Round(tex.Width * scale));
		int ih = Math.Max(1, (int)MathF.Round(tex.Height * scale));
		b.Draw(tex, new Rectangle(well.Center.X - iw / 2, well.Center.Y - ih / 2, iw, ih), Color.White);

		string rawBadge = !string.IsNullOrWhiteSpace(p.Photographer)
			? Tr.Get("pelican.photo.creditBadge", "摄影 · {{name}}", ("name", p.Photographer))
			: Tr.Get("pelican.photo.liveBadge", "小镇实拍");
		int maxBadgeW = Math.Max(60, frame.Width - 24);
		string badge = Hearth.Truncate(rawBadge, Math.Max(40, maxBadgeW - 18), 0.62f);
		int bw = Math.Min(maxBadgeW, Hearth.TagWidth(badge, 0.62f));
		int bh = Math.Min(chinH - 4, Hearth.LineHeight(0.62f) + 6);
		Rectangle badgeRect = new Rectangle(frame.Right - 10 - bw, well.Bottom + Math.Max(2, (chinH - bh) / 2), bw, bh);
		Hearth.FillRounded(b, badgeRect, Hearth.Parchment, 6);
		Hearth.InkMiddle(b, badge, badgeRect, Hearth.QuillSoft, 0.62f);
	}

	private static (Color Sky, Color SkyLow, Color Ground, Color Speck) SeasonColors(string season) => (season ?? "").Trim().ToLowerInvariant() switch
	{
		"summer" => (new Color(120, 196, 250), new Color(196, 232, 255), new Color(104, 176, 66), Color.White),
		"fall" => (new Color(240, 180, 130), new Color(252, 222, 180), new Color(186, 120, 54), new Color(214, 96, 40)),
		"winter" => (new Color(172, 196, 226), new Color(220, 230, 244), new Color(238, 242, 250), Color.White),
		_ => (new Color(160, 214, 248), new Color(214, 238, 252), new Color(132, 196, 92), new Color(250, 170, 196))
	};

	private static void HeartIcon(SpriteBatch b, Rectangle r, bool filled)
	{
		Color c = filled ? new Color(232, 70, 100) : Hearth.Quill;
		int lobe = r.Width / 2 + 2;
		if (filled)
		{
			Hearth.FillRounded(b, new Rectangle(r.X, r.Y, lobe, lobe), c, lobe / 2);
			Hearth.FillRounded(b, new Rectangle(r.Right - lobe, r.Y, lobe, lobe), c, lobe / 2);
			for (int i = 0; i < r.Height - lobe / 2; i++)
			{
				int inset = i * r.Width / 2 / Math.Max(1, r.Height - lobe / 2);
				Hearth.Fill(b, new Rectangle(r.X + inset, r.Y + lobe / 2 + i, r.Width - inset * 2, 1), c);
			}
			return;
		}
		Hearth.Bordered(b, new Rectangle(r.X, r.Y, lobe, lobe), Hearth.Slip, c, lobe / 2, 3);
		Hearth.Bordered(b, new Rectangle(r.Right - lobe, r.Y, lobe, lobe), Hearth.Slip, c, lobe / 2, 3);
		Hearth.Line(b, new Vector2(r.X + 1, r.Y + lobe / 2 + 2), new Vector2(r.Center.X, r.Bottom), c, 3f);
		Hearth.Line(b, new Vector2(r.Right - 1, r.Y + lobe / 2 + 2), new Vector2(r.Center.X, r.Bottom), c, 3f);
	}

	private static void Bubble(SpriteBatch b, Rectangle r)
	{
		Hearth.Bordered(b, new Rectangle(r.X, r.Y, r.Width, r.Height - 6), Hearth.Slip, Hearth.Quill, 10, 3);
		Hearth.Line(b, new Vector2(r.X + 6, r.Bottom - 8), new Vector2(r.X + 2, r.Bottom), Hearth.Quill, 3f);
	}

	private static string Key(PelicanPost p) => $"{p.Npc}|{p.Year}|{p.Season}|{p.Day}|{FarmerReviews.StableHash(p.Caption)}";
}
