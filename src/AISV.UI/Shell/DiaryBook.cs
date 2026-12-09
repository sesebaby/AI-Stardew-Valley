using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Social.Diary;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>日记本：皮面、两页横线纸，一页页往后翻。打开时停在最新的一页。</summary>
internal sealed class DiaryBook : ShellPage
{
	private enum Kind
	{
		Text,
		Date,
		Note,
		CoSigners
	}

	private sealed record PageRow(string Text, Kind Kind, IReadOnlyList<DiaryPage.CoSignerChip>? CoSigners = null);

	internal static readonly Color Cover = new Color(120, 66, 42);

	internal static Color Paper => Hearth.Slip;

	internal static Color PaperEdge => Hearth.Seam;

	internal static Color Rule => Hearth.Seam * 0.45f;

	internal static Color Margin => Hearth.Berry * 0.55f;

	internal static Color Ink => Hearth.Quill;

	internal static Color DateInk => Hearth.SlipEdge;

	internal static Color Faded => Hearth.QuillPale;

	internal static Color Ribbon => Hearth.Berry;

	private static readonly Rectangle FrameSource = new Rectangle(403, 373, 9, 9);

	internal static readonly Rectangle LeftArrow = new Rectangle(352, 495, 12, 11);

	internal static readonly Rectangle RightArrow = new Rectangle(365, 495, 12, 11);

	private List<DiaryEntry> _entries = new List<DiaryEntry>();

	private List<List<PageRow>> _pages = new List<List<PageRow>>();

	private Rectangle _builtFor;

	private int _spread = int.MaxValue;

	private int _lineH;

	private int _coPrefixW;

	private bool _coNarrow;

	private bool _album;

	/// <summary>相册里的一张：信使的照片、夹在日记里的画或自创村民立绘卡，按日期排。</summary>
	private sealed record AlbumItem(int TotalDay, Func<Texture2D?> Image, string Caption, bool Taped, string? FallbackNpc = null);

	private List<AlbumItem> _items = new List<AlbumItem>();

	private int _photoCount;

	private const int PhotosPerPage = 2;

	private GameDate? _focusDate;

	public DiaryBook(ShellContext ctx, GameDate? focusDate = null) : base(ctx)
	{
		_focusDate = focusDate;
	}

	public override string Title => Tr.Get("shell.book.title", "日记本");

	private int PageCount => _album ? Math.Max(1, (_items.Count + PhotosPerPage - 1) / PhotosPerPage) : _pages.Count;

	private int LastSpread => Math.Max(0, (PageCount + 1) / 2 - 1);

	public override void Reload()
	{
		List<DiaryEntry> entries = Ctx.Social.Diary.All();
		bool newText = entries.Count != _entries.Count
			|| !entries.Select(e => e.Text).SequenceEqual(_entries.Select(e => e.Text))
			|| !entries.Select(e => e.CoSigners.Count).SequenceEqual(_entries.Select(e => e.CoSigners.Count));
		int photoCount = Ctx.Messenger?.Photos.All().Count ?? 0;
		if (newText || photoCount != _photoCount || _items.Count == 0)
		{
			_photoCount = photoCount;
			ReadAlbum(entries);
		}
		if (newText)
		{
			_entries = entries;
			_builtFor = Rectangle.Empty;
		}
	}

	private void ReadAlbum(List<DiaryEntry> entries)
	{
		IEnumerable<AlbumItem> photos = (Ctx.Messenger?.Photos.All() ?? Array.Empty<AISV.Core.Messenger.PhotoRecord>())
			.Select(r => new AlbumItem(new AISV.Core.Dialogue.GameDate(r.Day, r.Season, r.Year).TotalDays, () => Ctx.Messenger?.Photos.Image(r.Id), DiaryPictures.PhotoCaption(Ctx, r), true));
		IEnumerable<AlbumItem> sketches = DiarySketches.Pin(entries, Ctx.Display, DiaryPictures.SketchesFor(Ctx))
			.Select(p => new AlbumItem(
				new AISV.Core.Dialogue.GameDate(p.Entry.Day, p.Entry.Season, p.Entry.Year).TotalDays,
				DiaryPictures.IsPortraitFallback(p.Sketch.File) ? () => null : () => DiaryPictures.Sketch(Ctx, p.Sketch.File),
				DiaryPictures.SketchCaption(Ctx, p),
				false,
				p.Sketch.Npc));
		_items = photos.Concat(sketches).OrderBy(i => i.TotalDay).ToList();
	}

	private void Paginate(Rectangle text)
	{
		int rows = Math.Max(3, text.Height / _lineH);
		string coPrefix = Tr.Get("shell.diary.coSigners", "联名：");
		int coPrefixW = (int)Hearth.Width(coPrefix, 0.66f) + 6;
		_coPrefixW = coPrefixW;
		bool narrow = text.Width < 190;
		_coNarrow = narrow;
		int chipAvail = Math.Max(40, text.Width - (narrow ? 0 : coPrefixW));
		List<(string Line, Kind Kind, int TotalDay, IReadOnlyList<DiaryPage.CoSignerChip>? Signers)> flow = new List<(string, Kind, int, IReadOnlyList<DiaryPage.CoSignerChip>?)>();
		foreach (DiaryEntry e in _entries.AsEnumerable().Reverse())
		{
			int totalDay = new GameDate(e.Day, e.Season, e.Year).TotalDays;
			string weather = ShellText.DiaryWeather(e.Sky);
			flow.Add((ShellText.Date(e.Day, e.Season, e.Year) + (weather.Length > 0 ? "（" + weather + "）" : ""), Kind.Date, totalDay, null));
			flow.AddRange(Hearth.WrapLines(ShellText.Clean(e.Text), text.Width, 1f, paragraphGap: true).Select(l => (l, Kind.Text, totalDay, (IReadOnlyList<DiaryPage.CoSignerChip>?)null)));
			if (e.CoSigners.Count > 0)
			{
				List<List<DiaryPage.CoSignerChip>> chipRows = DiaryPage.BuildCoSignerRows(e.CoSigners, chipAvail, 0.66f);
				if (narrow && chipRows.Count > 0)
				{
					flow.Add((coPrefix, Kind.CoSigners, totalDay, null));
				}
				for (int i = 0; i < chipRows.Count; i++)
				{
					flow.Add((!narrow && i == 0 ? coPrefix : "", Kind.CoSigners, totalDay, chipRows[i]));
				}
			}
			flow.Add(("", Kind.Text, totalDay, null));
		}
		if (flow.Count == 0)
		{
			flow.Add((Tr.Get("shell.book.empty", "还没有写下任何一天。"), Kind.Note, 0, null));
		}
		_pages = new List<List<PageRow>> { new List<PageRow>() };
		List<(int TotalDay, int PageIndex)> entryPages = new List<(int, int)>();
		foreach ((string line, Kind kind, int totalDay, IReadOnlyList<DiaryPage.CoSignerChip>? signers) in flow)
		{
			List<PageRow> page = _pages[^1];
			bool full = page.Count >= rows || kind == Kind.Date && page.Count >= rows - 1;
			if (full)
			{
				page = new List<PageRow>();
				_pages.Add(page);
			}
			if (page.Count == 0 && kind != Kind.CoSigners && line.Length == 0)
			{
				continue;
			}
			if (kind == Kind.Date && totalDay > 0)
			{
				entryPages.Add((totalDay, _pages.Count - 1));
			}
			page.Add(new PageRow(line, kind, signers));
		}
		if (_focusDate is GameDate focus && entryPages.Count > 0)
		{
			int targetDay = focus.TotalDays;
			(int TotalDay, int PageIndex) best = entryPages[0];
			int bestDist = Math.Abs(best.TotalDay - targetDay);
			for (int i = 1; i < entryPages.Count; i++)
			{
				int dist = Math.Abs(entryPages[i].TotalDay - targetDay);
				if (dist < bestDist)
				{
					bestDist = dist;
					best = entryPages[i];
				}
			}
			_spread = Math.Clamp(best.PageIndex / 2, 0, LastSpread);
			_focusDate = null;
		}
		else
		{
			_spread = Math.Clamp(_spread, 0, LastSpread);
		}
	}

	private void Turn(int delta)
	{
		int next = Math.Clamp(_spread + delta, 0, LastSpread);
		if (next != _spread)
		{
			_spread = next;
			Game1.playSound("shwip");
		}
	}

	public override void Scroll(int direction) => Turn(direction > 0 ? -1 : 1);

	public override bool KeyPress(Keys key)
	{
		switch (key)
		{
		case Keys.Left:
		case Keys.PageUp:
			Turn(-1);
			return true;
		case Keys.Right:
		case Keys.PageDown:
			Turn(1);
			return true;
		case Keys.Home:
			Turn(-_spread);
			return true;
		case Keys.End:
			Turn(LastSpread - _spread);
			return true;
		default:
			return false;
		}
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_lineH = Hearth.LineHeight() + 6;
		(Rectangle cover, Rectangle left, Rectangle right) = Layout(area);
		Rectangle leftText = TextArea(left), rightText = TextArea(right);
		if (_builtFor != cover)
		{
			_builtFor = cover;
			Paginate(leftText);
		}
		Bookmarks(b, cover, hits);
		DrawCover(b, cover);
		if (_album)
		{
			DrawAlbumPage(b, left, _spread * 2, isLeft: true);
			DrawAlbumPage(b, right, _spread * 2 + 1, isLeft: false);
		}
		else
		{
			DrawPage(b, left, leftText, _spread * 2, isLeft: true);
			DrawPage(b, right, rightText, _spread * 2 + 1, isLeft: false);
		}
		DrawSpine(b, cover, left);
		DrawRibbon(b, right.X + 34, cover.Y + 4, Math.Min(130, right.Height / 4));
		if (_spread > 0)
		{
			Arrow(b, new Rectangle(left.X + 16, left.Bottom - 50, 48, 44), LeftArrow, hits, () => Turn(-1));
		}
		if (_spread < LastSpread)
		{
			Arrow(b, new Rectangle(right.Right - 64, right.Bottom - 50, 48, 44), RightArrow, hits, () => Turn(1));
		}
	}

	/// <summary>封面顶上的两张书签：日记 / 相册。</summary>
	private void Bookmarks(SpriteBatch b, Rectangle cover, Hits hits)
	{
		(string Label, bool Album)[] tabs = { (Tr.Get("shell.book.diaryTab", "日记"), false), (Tr.Get("shell.book.albumTab", "相册"), true) };
		int x = cover.X + 60;
		foreach ((string label, bool album) in tabs)
		{
			int w = (int)Hearth.Width(label, 0.8f) + 36;
			bool on = _album == album;
			Rectangle tab = new Rectangle(x, cover.Y - (on ? 40 : 32), w, 48);
			Hearth.FillRounded(b, tab, on ? Paper : PaperEdge, 8);
			Hearth.InkMiddle(b, label, new Rectangle(tab.X, tab.Y + 2, tab.Width, 36), on ? DateInk : Faded, 0.8f);
			if (!on)
			{
				hits.Add(tab, () =>
				{
					_album = album;
					_spread = LastSpread;
					Game1.playSound("shwip");
				});
			}
			x = tab.Right + 8;
		}
	}

	/// <summary>相册的一页：两张照片或画，下面手写说明。</summary>
	private void DrawAlbumPage(SpriteBatch b, Rectangle page, int index, bool isLeft)
	{
		Sheet(b, page, isLeft);
		if (_items.Count == 0)
		{
			if (index == 0)
			{
				Hearth.Ink(b, Tr.Get("shell.book.albumEmpty", "还没有照片。在信使里找人要一张吧。"), new Vector2(page.X + 40, page.Y + 60), Faded);
			}
			return;
		}
		int slotH = (page.Height - 80) / PhotosPerPage;
		for (int k = 0; k < PhotosPerPage; k++)
		{
			int i = index * PhotosPerPage + k;
			if (i >= _items.Count)
			{
				break;
			}
			AlbumItem item = _items[i];
			Texture2D? image = item.Image();
			if (image is { IsDisposed: true })
			{
				image = null;
			}
			Texture2D? portrait = image == null && !string.IsNullOrWhiteSpace(item.FallbackNpc)
				? DiaryPictures.PortraitOf(item.FallbackNpc)
				: null;
			bool usePortraitCard = image == null && portrait != null;
			int maxW = page.Width - 120, maxH = slotH - 70;
			int w = maxW, h = w * 9 / 16;
			if (usePortraitCard)
			{
				int side = Math.Max(64, Math.Min(maxW, maxH));
				w = side;
				h = side;
			}
			else
			{
				if (image != null)
				{
					h = (int)(w * (image.Height / (float)Math.Max(1, image.Width)));
				}
				if (h > maxH)
				{
					w = (int)(w * maxH / (float)h);
					h = maxH;
				}
			}
			int px = page.Center.X - w / 2 + (k % 2 == 0 ? -10 : 10), py = page.Y + 36 + k * slotH;
			Rectangle frame = new Rectangle(px - 10, py - 10, w + 20, h + 20);
			Hearth.Fill(b, new Rectangle(frame.X + 4, frame.Y + 5, frame.Width, frame.Height), Color.Black * 0.12f);
			if (usePortraitCard)
			{
				DiaryPictures.DrawPortraitCard(b, frame, portrait, PaperEdge);
			}
			else
			{
				Hearth.Fill(b, frame, Hearth.Slip);
				if (image != null)
				{
					b.Draw(image, new Rectangle(px, py, w, h), Color.White);
				}
				else
				{
					Hearth.Fill(b, new Rectangle(px, py, w, h), PaperEdge);
				}
			}
			if (item.Taped)
			{
				Hearth.Fill(b, new Rectangle(frame.X - 12, frame.Y - 6, 44, 16), Hearth.Honey * 0.85f);
				Hearth.Fill(b, new Rectangle(frame.Right - 32, frame.Y - 6, 44, 16), Hearth.Honey * 0.85f);
			}
			string caption = item.Caption;
			Hearth.Ink(b, Hearth.Truncate(caption, page.Width - 80, 0.82f), new Vector2(page.Center.X - Math.Min(page.Width - 80, Hearth.Width(caption, 0.82f)) / 2f, frame.Bottom + 10), Ink, 0.82f);
		}
		string number = (index + 1).ToString();
		Hearth.Ink(b, number, new Vector2(page.Center.X - Hearth.Width(number) / 2f, page.Bottom - 40), Faded);
	}

	/// <summary>一页纸：边线和靠书脊的阴影。</summary>
	internal static void Sheet(SpriteBatch b, Rectangle page, bool isLeft)
	{
		Hearth.Fill(b, page, Paper);
		Hearth.HLine(b, page.X, page.Y, page.Width, PaperEdge);
		Hearth.HLine(b, page.X, page.Bottom - 2, page.Width, PaperEdge);
		Hearth.VLine(b, page.X, page.Y, page.Height, PaperEdge);
		Hearth.VLine(b, page.Right - 2, page.Y, page.Height, PaperEdge);
		for (int i = 0; i < 6; i++)
		{
			int x = isLeft ? page.Right - (i + 1) * 4 : page.X + i * 4;
			Hearth.Fill(b, new Rectangle(x, page.Y, 4, page.Height), Color.Black * (0.07f - i * 0.011f));
		}
	}

	/// <summary>皮面、两页纸的位置。</summary>
	internal static (Rectangle Cover, Rectangle Left, Rectangle Right) Layout(Rectangle area)
	{
		int w = Math.Min(area.Width - 80, 1180), h = Math.Min(area.Height - 76, 760);
		Rectangle cover = new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2 + 18, w, h);
		int pageW = (cover.Width - 36 - 28) / 2;
		Rectangle left = new Rectangle(cover.X + 18, cover.Y + 18, pageW, cover.Height - 36);
		return (cover, left, new Rectangle(left.Right + 28, left.Y, pageW, left.Height));
	}

	internal static void DrawCover(SpriteBatch b, Rectangle cover) => IClickableMenu.drawTextureBox(b, Game1.mouseCursors, FrameSource, cover.X, cover.Y, cover.Width, cover.Height, Cover, 4f);

	internal static void DrawSpine(SpriteBatch b, Rectangle cover, Rectangle left)
	{
		Rectangle spine = new Rectangle(left.Right, cover.Y + 14, 28, cover.Height - 28);
		Hearth.Fill(b, spine, Cover * 0.9f);
		Hearth.Fill(b, new Rectangle(spine.Center.X - 1, spine.Y, 2, spine.Height), Color.Black * 0.35f);
	}

	private Rectangle TextArea(Rectangle page)
	{
		Rectangle r = new Rectangle(page.X + 58, page.Y + 40, page.Width - 58 - 26, page.Height - 40 - 56);
		return new Rectangle(r.X, r.Y, r.Width, Math.Max(_lineH, r.Height / _lineH * _lineH));
	}

	private void DrawPage(SpriteBatch b, Rectangle page, Rectangle text, int index, bool isLeft)
	{
		Sheet(b, page, isLeft);
		for (int y = text.Y + _lineH - 4; y <= text.Bottom; y += _lineH)
		{
			Hearth.Fill(b, new Rectangle(page.X + 10, y, page.Width - 20, 2), Rule);
		}
		Hearth.Fill(b, new Rectangle(text.X - 16, page.Y + 6, 2, page.Height - 12), Margin);
		if (index >= _pages.Count)
		{
			return;
		}
		int row = 0;
		List<PageRow> pageRows = _pages[index];
		for (int i = 0; i < pageRows.Count; i++)
		{
			PageRow item = pageRows[i];
			int y = text.Y + row * _lineH + 2;
			if (item.Kind == Kind.CoSigners)
			{
				if (item.Text.Length > 0)
				{
					Hearth.Ink(b, item.Text, new Vector2(text.X, y + 2), Faded, 0.66f);
				}
				if (item.CoSigners != null)
				{
					const int chipH = 32;
					int cx = _coNarrow ? text.X : text.X + _coPrefixW;
					int pillY = y + Math.Max(0, (_lineH - chipH) / 2 - 2);
					for (int j = 0; j < item.CoSigners.Count; j++)
					{
						DiaryPage.CoSignerChip chip = item.CoSigners[j];
						Rectangle pill = new Rectangle(cx, pillY, chip.Width, chipH);
						Hearth.Bordered(b, pill, chip.Fill, chip.Border, 8, 2);
						Vector2 sz = Hearth.Measure(chip.Label, 0.66f);
						Hearth.Ink(b, chip.Label, new Vector2(pill.Center.X - sz.X / 2f, pill.Y + (pill.Height - sz.Y) / 2f), chip.Ink, 0.66f);
						cx += chip.Width + 6;
					}
				}
			}
			else
			{
				Color color = item.Kind == Kind.Date ? DateInk : item.Kind == Kind.Note ? Faded : Ink;
				Hearth.Ink(b, item.Text, new Vector2(text.X, y), color);
				if (item.Kind == Kind.Date)
				{
					Hearth.Fill(b, new Rectangle(text.X, text.Y + row * _lineH + _lineH - 8, Math.Min(text.Width, (int)Hearth.Width(item.Text)), 2), DateInk * 0.6f);
				}
			}
			row++;
		}
		string number = (index + 1).ToString();
		Hearth.Ink(b, number, new Vector2(page.Center.X - Hearth.Width(number) / 2f, page.Bottom - 40), Faded);
	}

	private static void DrawRibbon(SpriteBatch b, int x, int y, int h)
	{
		Hearth.Fill(b, new Rectangle(x, y, 16, h), Ribbon);
		Hearth.Fill(b, new Rectangle(x + 12, y, 4, h), Color.Black * 0.2f);
		for (int i = 0; i < 8; i++)
		{
			Hearth.Fill(b, new Rectangle(x, y + h + i, 8 - i, 1), Ribbon);
			Hearth.Fill(b, new Rectangle(x + 8 + i, y + h + i, 8 - i, 1), Ribbon);
		}
	}

	private static void Arrow(SpriteBatch b, Rectangle r, Rectangle source, Hits hits, Action onClick)
	{
		Rectangle dest = Hearth.Hover(r) ? Hearth.Inflate(r, 2) : r;
		b.Draw(Game1.mouseCursors, dest, source, Color.White);
		hits.Add(r, onClick);
	}
}
