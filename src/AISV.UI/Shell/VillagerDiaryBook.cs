using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Social;
using AISV.Core.Social.Personality;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.UI.Apps;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>村民日记：左页是这位村民和目录，右页是一章内容，长了往后翻。</summary>
internal sealed class VillagerDiaryBook : ShellPage
{
	private sealed record TimelineCard(
		TimelineNode Node,
		string Header,
		string? Badge,
		List<string> BodyLines,
		int Height);

	private static readonly VillagerChapter[] Chapters = Enum.GetValues<VillagerChapter>();

	private static Color WarmInk => Hearth.LeafDeep;

	private static Color SpineInk => Hearth.QuillSoft;

	private static Color GrudgeRed => Hearth.Berry;

	private static Color GoldBorder => Hearth.Amber;

	private static Color GoldFill => Hearth.Honey;

	private static Color NegativeDrift => Hearth.QuillPale;

	private static Color WarmOchre => Hearth.Amber;

	private static Color EffectiveTick => Hearth.Quill;

	private readonly string _npc;

	private VillagerFacts? _facts;

	private VillagerChapter _chapter = VillagerChapter.Timeline;

	private List<DiaryLine> _lines = new List<DiaryLine>();

	private List<List<(string Text, DiaryInk Ink)>> _pages = new List<List<(string, DiaryInk)>>();

	private List<TimelineNode> _timelineNodes = new List<TimelineNode>();

	private List<List<TimelineCard>> _timelinePages = new List<List<TimelineCard>>();

	private string _timelineSig = "";

	private string _driftSig = "";

	private Rectangle _builtForText;

	private readonly Scroller _tocScroll = new Scroller();

	private Rectangle _tocRect;

	private bool _narrowShowChapter;

	private int _narrowTick = -10;

	private int _page;

	private int _lineH;

	public VillagerDiaryBook(ShellContext ctx, string npc) : base(ctx)
	{
		_npc = npc;
	}

	public override string Title => Tr.Get("vdiary.title", "{{name}}的日记", ("name", Ctx.Display(_npc)));

	public override void Reload()
	{
		VillagerFacts baseFacts = AppData.VillagerFacts(Ctx, _npc);
		_facts = EnrichFacts(baseFacts);
		if (_chapter == VillagerChapter.Timeline)
		{
			List<TimelineNode> nodes = VillagerDiary.BuildTimeline(_facts);
			string sig = TimelineSignature(nodes);
			if (sig != _timelineSig)
			{
				_timelineSig = sig;
				_timelineNodes = nodes;
				_builtForText = Rectangle.Empty;
			}
			return;
		}
		List<DiaryLine> lines = VillagerDiary.Write(_chapter, _facts);
		string driftSig = DriftSignature(_facts.DriftBars);
		if (!lines.SequenceEqual(_lines) || (_chapter == VillagerChapter.Changes && driftSig != _driftSig))
		{
			_lines = lines;
			_driftSig = driftSig;
			_builtForText = Rectangle.Empty;
		}
	}

	private VillagerFacts EnrichFacts(VillagerFacts f)
	{
		IReadOnlyList<EventLedgerEntry>? ledger = f.LedgerEntries ?? Ctx.Social.Ledger?.RecentForNpc(_npc);
		IReadOnlyList<PinnedHighlight>? highlights = f.Highlights ?? Ctx.Social.Ledger?.HighlightsOf(_npc);
		IReadOnlyList<PersonalityBarSnapshot>? drift = f.DriftBars ?? Ctx.Social.Personality.GetDriftBars(_npc);
		IReadOnlyList<(string Text, int DaysLeft)>? grudges = f.TimedGrudges;
		GameDate? firstDate = f.FirstMeetingDate;
		string? firstSummary = f.FirstMeetingSummary;
		if (firstDate == null)
		{
			RelationshipMilestone? firstMilestone = Ctx.Social.Milestones.For(_npc).FirstOrDefault(m => string.Equals(m.Kind, "first_conversation", StringComparison.OrdinalIgnoreCase));
			if (firstMilestone != null)
			{
				firstDate = new GameDate(firstMilestone.Day, firstMilestone.Season, firstMilestone.Year);
				firstSummary ??= MilestoneBook.Describe(firstMilestone);
			}
			else
			{
				ConversationEntry? firstConv = Ctx.Conversations.Recent(_npc, int.MaxValue).FirstOrDefault();
				if (firstConv != null)
				{
					firstDate = new GameDate(firstConv.Day, firstConv.Season, firstConv.Year);
					firstSummary ??= ShellText.Clean(firstConv.Opener);
				}
			}
		}
		string? moodText = f.CurrentMoodText;
		if (string.IsNullOrWhiteSpace(moodText) && Ctx.Social.Moods.Get(_npc) is { } mood)
		{
			string word = MoodBook.MoodWord(mood.Temper);
			string because = ShellText.Clean(mood.Because);
			moodText = string.IsNullOrWhiteSpace(because) ? word : word + " · " + because;
		}
		return new VillagerFacts
		{
			Npc = f.Npc,
			Name = f.Name,
			Today = f.Today,
			AfterwordDays = f.AfterwordDays,
			Profile = f.Profile,
			Noticing = f.Noticing,
			Favors = f.Favors,
			ItemRequests = f.ItemRequests,
			Arcs = f.Arcs,
			Edges = f.Edges,
			Personality = f.Personality,
			Rumors = f.Rumors,
			Opinions = f.Opinions,
			Display = f.Display,
			LedgerEntries = ledger,
			Highlights = highlights,
			DriftBars = drift,
			TimedGrudges = grudges,
			FirstMeetingSummary = firstSummary,
			FirstMeetingDate = firstDate,
			CurrentMoodText = moodText
		};
	}

	private static string TimelineSignature(List<TimelineNode> nodes)
	{
		if (nodes.Count == 0)
		{
			return "";
		}
		return string.Join("|", nodes.Select(n => $"{(int)n.Kind}:{n.DateLabel}:{n.Title}:{n.Body}:{n.DaysLeft}:{n.Pinned}:{n.EntryId}:{n.HighlightId}"));
	}

	private static string DriftSignature(IReadOnlyList<PersonalityBarSnapshot>? bars)
	{
		if (bars == null || bars.Count == 0)
		{
			return "";
		}
		return string.Join("|", bars.Select(b => $"{b.TraitKey}:{b.Level:0.00}:{b.EffectiveBaseline:0.00}:{b.InnateBaseline:0.00}"));
	}

	private int CurrentPageCount => _chapter == VillagerChapter.Timeline ? _timelinePages.Count : _pages.Count;

	private void Choose(VillagerChapter chapter)
	{
		_narrowShowChapter = true;
		if (chapter == _chapter)
		{
			return;
		}
		_chapter = chapter;
		_page = 0;
		_builtForText = Rectangle.Empty;
		Game1.playSound("shwip");
		Reload();
	}

	public override bool StepBack()
	{
		bool was = _narrowShowChapter && Game1.ticks - _narrowTick <= 2;
		_narrowShowChapter &= !was;
		return was;
	}

	private void Turn(int delta)
	{
		int next = Math.Clamp(_page + delta, 0, Math.Max(0, CurrentPageCount - 1));
		if (next != _page)
		{
			_page = next;
			Game1.playSound("shwip");
		}
	}

	public override void Scroll(int direction)
	{
		if (_tocRect != Rectangle.Empty && _tocRect.Contains(Game1.getMouseX(), Game1.getMouseY()))
		{
			_tocScroll.Wheel(direction, 40);
			return;
		}
		Turn(direction > 0 ? -1 : 1);
	}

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
		case Keys.Up:
			Choose(Chapters[Math.Max(0, Array.IndexOf(Chapters, _chapter) - 1)]);
			return true;
		case Keys.Down:
			Choose(Chapters[Math.Min(Chapters.Length - 1, Array.IndexOf(Chapters, _chapter) + 1)]);
			return true;
		default:
			return false;
		}
	}

	private void Paginate(Rectangle text)
	{
		if (_chapter == VillagerChapter.Timeline)
		{
			PaginateTimeline(text);
			return;
		}
		int rows = Math.Max(3, text.Height / _lineH);
		int firstPageDriftH = _chapter == VillagerChapter.Changes && _facts?.DriftBars is { Count: > 0 } bars
			? MeasureDriftBarsHeight(bars.Count, text.Width) + 12
			: 0;
		int remainH = text.Height - firstPageDriftH;
		int firstPageRows = firstPageDriftH > 0 ? (remainH >= _lineH ? remainH / _lineH : 0) : rows;
		_pages = new List<List<(string, DiaryInk)>> { new List<(string, DiaryInk)>() };
		foreach (DiaryLine line in _lines)
		{
			List<string> wrapped = Hearth.WrapLines(ShellText.Clean(line.Text), text.Width);
			int pageLimit = _pages.Count == 1 ? firstPageRows : rows;
			if (line.Ink == DiaryInk.Heading && _pages[^1].Count + 2 > pageLimit)
			{
				_pages.Add(new List<(string, DiaryInk)>());
			}
			foreach (string row in wrapped)
			{
				pageLimit = _pages.Count == 1 ? firstPageRows : rows;
				if (_pages[^1].Count >= pageLimit)
				{
					_pages.Add(new List<(string, DiaryInk)>());
				}
				_pages[^1].Add((row, line.Ink));
			}
		}
		_page = Math.Clamp(_page, 0, Math.Max(0, _pages.Count - 1));
	}

	private void PaginateTimeline(Rectangle text)
	{
		_timelinePages = new List<List<TimelineCard>>();
		if (_timelineNodes.Count == 0)
		{
			_page = 0;
			return;
		}
		int bodyLh = Hearth.LineHeight(0.84f);
		int headLh = Hearth.LineHeight(0.82f);
		int cardW = Math.Max(140, text.Width - 30);
		List<TimelineCard> all = new List<TimelineCard>(_timelineNodes.Count);
		foreach (TimelineNode node in _timelineNodes)
		{
			string? badge = node.Kind == TimelineNodeKind.Grudge
				? (node.DaysLeft > 0 ? Tr.Get("vdiary.timeline.daysLeft", "剩余 {{n}} 天", ("n", node.DaysLeft)) : Tr.Get("vdiary.timeline.lingering", "尚未释怀"))
				: null;
			int reserveRight = (node.CanPin ? 38 : 0) + (badge != null ? (int)Hearth.Width(badge, 0.72f) + 24 : 0);
			string headerRaw = node.DateLabel.Length > 0 ? $"{node.DateLabel} · {node.Title}" : node.Title;
			string header = Hearth.Truncate(ShellText.Clean(headerRaw), Math.Max(80, cardW - 24 - reserveRight), 0.82f);
			int bodyWrapW = Math.Max(80, cardW - 24);
			if (badge != null)
			{
				int badgeBw = (int)Hearth.Width(badge, 0.72f) + 14;
				int badgeXRel = cardW - 10 - (node.CanPin ? 36 : 0) - badgeBw;
				bodyWrapW = Math.Max(60, Math.Min(bodyWrapW, badgeXRel - 12 - 8));
			}
			List<string> bodyLines = Hearth.WrapLines(ShellText.Clean(node.Body), bodyWrapW, 0.84f);
			if (bodyLines.Count == 0)
			{
				bodyLines.Add("");
			}
			int h = 10 + headLh + 4 + bodyLines.Count * bodyLh + 10;
			all.Add(new TimelineCard(node, header, badge, bodyLines, h));
		}
		List<TimelineCard> current = new List<TimelineCard>();
		int usedH = 0;
		const int gap = 10;
		foreach (TimelineCard card in all)
		{
			if (current.Count > 0 && usedH + gap + card.Height > text.Height)
			{
				_timelinePages.Add(current);
				current = new List<TimelineCard>();
				usedH = 0;
			}
			current.Add(card);
			usedH += (current.Count > 1 ? gap : 0) + card.Height;
		}
		if (current.Count > 0)
		{
			_timelinePages.Add(current);
		}
		_page = Math.Clamp(_page, 0, Math.Max(0, _timelinePages.Count - 1));
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_lineH = Hearth.LineHeight() + 6;
		_tocRect = Rectangle.Empty;
		if (area.Width < 760)
		{
			_narrowTick = Game1.ticks;
			int w = Math.Max(260, area.Width - 28), h = Math.Max(260, area.Height - 24);
			Rectangle cover = new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
			Rectangle page = new Rectangle(cover.X + 14, cover.Y + 14, cover.Width - 28, cover.Height - 28);
			DiaryBook.DrawCover(b, cover);
			DiaryBook.Sheet(b, page, isLeft: false);

			int tabW = (page.Width - 24) / 2;
			Rectangle tocTab = new Rectangle(page.X + 12, page.Y + 10, tabW, 38);
			Rectangle chTab = new Rectangle(tocTab.Right, page.Y + 10, page.Width - 24 - tabW, 38);
			Hearth.PaperTab(b, tocTab, Hearth.Truncate(Tr.Get("shell.settings.allGroups", "所有分类"), tocTab.Width - 14, 0.78f), !_narrowShowChapter, Hearth.Hover(tocTab), 0.78f);
			Hearth.PaperTab(b, chTab, Hearth.Truncate(VillagerDiary.ChapterTitle(_chapter), chTab.Width - 14, 0.78f), _narrowShowChapter, Hearth.Hover(chTab), 0.78f);
			hits.Add(tocTab, () =>
			{
				if (_narrowShowChapter)
				{
					_narrowShowChapter = false;
					Game1.playSound("shwip");
				}
			});
			hits.Add(chTab, () =>
			{
				if (!_narrowShowChapter)
				{
					_narrowShowChapter = true;
					Game1.playSound("shwip");
				}
			});

			Rectangle body = new Rectangle(page.X, tocTab.Bottom + 4, page.Width, Math.Max(120, page.Bottom - (tocTab.Bottom + 4)));
			if (!_narrowShowChapter)
			{
				DrawContents(b, body, hits);
			}
			else
			{
				Rectangle text = new Rectangle(body.X + 42, body.Y + 40 + _lineH, Math.Max(100, body.Width - 42 - 18), Math.Max(_lineH, (body.Height - 96 - _lineH) / _lineH * _lineH));
				if (_builtForText != text)
				{
					_builtForText = text;
					Paginate(text);
				}
				DrawChapter(b, body, text, hits, drawSheet: false);
			}
			return;
		}
		{
			(Rectangle cover, Rectangle left, Rectangle right) = DiaryBook.Layout(area);
			Rectangle text = new Rectangle(right.X + 58, right.Y + 40 + _lineH, right.Width - 58 - 26, Math.Max(_lineH, (right.Height - 96 - _lineH) / _lineH * _lineH));
			if (_builtForText != text)
			{
				_builtForText = text;
				Paginate(text);
			}
			DiaryBook.DrawCover(b, cover);
			DiaryBook.Sheet(b, left, isLeft: true);
			DrawContents(b, left, hits);
			DrawChapter(b, right, text, hits, drawSheet: true);
			DiaryBook.DrawSpine(b, cover, left);
		}
	}

	private void DrawContents(SpriteBatch b, Rectangle page, Hits hits)
	{
		NPC? npc = ShellText.Npc(_npc);
		int faceSize = page.Width < 340 ? 64 : 80;
		int facePad = page.Width < 340 ? 20 : 32;
		Rectangle face = new Rectangle(page.X + facePad, page.Y + 20, faceSize, faceSize);
		Hearth.Cameo(b, face, npc);
		int tx = face.Right + 16, width = Math.Max(60, page.Right - 20 - tx);
		int nameY = face.Y;
		Hearth.InkBold(b, Hearth.Truncate(Ctx.Display(_npc), width, 1.1f), new Vector2(tx, nameY), DiaryBook.Ink, 1.1f);
		int hearts = Ctx.Relationships.EffectiveHearts(_npc);
		int relY = nameY + Math.Max(32, Hearth.LineHeight(1.1f));
		Hearth.Ink(b, Hearth.Truncate(Relation(hearts), width, 0.78f), new Vector2(tx, relY), DiaryBook.DateInk, 0.78f);
		string mood = Ctx.Social.Moods.Get(_npc) is { } m ? Tr.Get("vdiary.mood", "今天心情：{{word}}", ("word", MoodBook.MoodWord(m.Temper))) : "";
		if (npc?.isBirthday() == true)
		{
			mood = Tr.Get("vdiary.birthday", "今天过生日！");
		}
		int moodY = relY + Math.Max(28, Hearth.LineHeight(0.85f) - 2);
		Hearth.Ink(b, Hearth.Truncate(mood, width, 0.78f), new Vector2(tx, moodY), DiaryBook.Faded, 0.78f);
		int y = Math.Max(face.Bottom, moodY + Hearth.LineHeight(0.78f)) + 10;
		Hearth.Fill(b, new Rectangle(page.X + facePad, y, page.Width - facePad * 2, 2), DiaryBook.PaperEdge);
		y += 8;

		int listBottom = page.Bottom - 14;
		int availH = Math.Max(60, listBottom - y);
		int minRowH = Hearth.LineHeight() + 2;
		int singleRowH = availH / Chapters.Length;
		if (singleRowH >= minRowH)
		{
			int rowH = Math.Min(44, singleRowH);
			foreach (VillagerChapter chapter in Chapters)
			{
				Rectangle row = new Rectangle(page.X + 24, y, page.Width - 48, rowH - 2);
				DrawTocRow(b, row, chapter, hits, null);
				y += rowH;
			}
			return;
		}

		int rowsPerCol = (Chapters.Length + 1) / 2;
		if (page.Width >= 340 && availH / rowsPerCol >= minRowH)
		{
			int rowH = Math.Min(42, availH / rowsPerCol);
			const int colGap = 10;
			int colW = (page.Width - 48 - colGap) / 2;
			for (int i = 0; i < Chapters.Length; i++)
			{
				int col = i / rowsPerCol;
				int rIdx = i % rowsPerCol;
				Rectangle row = new Rectangle(page.X + 24 + col * (colW + colGap), y + rIdx * rowH, colW, rowH - 2);
				DrawTocRow(b, row, Chapters[i], hits, null);
			}
			return;
		}

		int scrollRowH = Math.Max(minRowH + 4, 34);
		Rectangle tocRect = new Rectangle(page.X + 18, y, page.Width - 36, availH);
		_tocRect = tocRect;
		Hearth.BeginClip(b, tocRect);
		int sy = tocRect.Y - _tocScroll.Offset;
		foreach (VillagerChapter chapter in Chapters)
		{
			Rectangle row = new Rectangle(tocRect.X + 4, sy, tocRect.Width - 20, scrollRowH - 2);
			if (row.Bottom >= tocRect.Y && row.Y <= tocRect.Bottom)
			{
				DrawTocRow(b, row, chapter, hits, tocRect);
			}
			sy += scrollRowH;
		}
		Hearth.EndClip(b);
		_tocScroll.Finish(b, tocRect, sy, 6);
	}

	private void DrawTocRow(SpriteBatch b, Rectangle row, VillagerChapter chapter, Hits hits, Rectangle? clip)
	{
		bool on = chapter == _chapter;
		if (on || Hearth.Hover(row, clip))
		{
			Hearth.FillRounded(b, row, (on ? DiaryBook.DateInk : DiaryBook.Faded) * 0.14f, 8);
		}
		string label = Hearth.Truncate(VillagerDiary.ChapterTitle(chapter), Math.Max(40, row.Width - 20), 0.9f);
		Hearth.Ink(b, label, new Vector2(row.X + 10, row.Center.Y - Hearth.LineHeight(0.9f) / 2), on ? DiaryBook.DateInk : DiaryBook.Ink, 0.9f);
		hits.Add(row, () => Choose(chapter), clip);
	}

	private string Relation(int hearts)
	{
		Friendship? f = Game1.player != null && Game1.player.friendshipData.TryGetValue(_npc, out Friendship? got) ? got : null;
		string state = f == null ? Tr.Get("vdiary.status.stranger", "还没见过面")
			: f.IsRoommate() ? Tr.Get("shell.villagers.roommate", "室友")
			: f.IsMarried() ? Tr.Get("shell.villagers.spouse", "配偶")
			: f.IsEngaged() ? Tr.Get("shell.villagers.engaged", "订婚了")
			: f.IsDivorced() ? Tr.Get("vdiary.status.divorced", "离过婚")
			: f.IsDating() ? Tr.Get("shell.villagers.dating", "在约会")
			: Tr.Get("shell.villagers.friend", "朋友");
		return state + " · " + Tr.Get("shell.villagers.hearts", "{{n}} 心", ("n", hearts));
	}

	private void DrawChapter(SpriteBatch b, Rectangle page, Rectangle text, Hits hits, bool drawSheet)
	{
		if (drawSheet)
		{
			DiaryBook.Sheet(b, page, isLeft: false);
		}
		for (int y = text.Y + _lineH - 4; y <= text.Bottom; y += _lineH)
		{
			Hearth.Fill(b, new Rectangle(page.X + 10, y, page.Width - 20, 2), DiaryBook.Rule);
		}
		Hearth.Fill(b, new Rectangle(text.X - 16, page.Y + 6, 2, page.Height - 12), DiaryBook.Margin);
		string title = VillagerDiary.ChapterTitle(_chapter);
		Hearth.InkBold(b, Hearth.Truncate(title, text.Width, 1.05f), new Vector2(text.X, page.Y + 28), DiaryBook.DateInk, 1.05f);
		if (_chapter == VillagerChapter.Timeline)
		{
			DrawTimeline(b, text, hits);
		}
		else
		{
			int lineStartY = text.Y;
			if (_chapter == VillagerChapter.Changes && _page == 0 && _facts?.DriftBars is { Count: > 0 } driftBars)
			{
				Hearth.BeginClip(b, new Rectangle(text.X - 6, text.Y - 4, text.Width + 12, text.Height + 8));
				lineStartY = DrawDriftBars(b, driftBars, text.X, text.Y, text.Width, DiaryBook.Ink, DiaryBook.Faded, diaryStyle: true) + 12;
				Hearth.EndClip(b);
			}
			int row = 0;
			if (_page < _pages.Count)
			{
				foreach ((string line, DiaryInk ink) in _pages[_page])
				{
					int ly = lineStartY + row * _lineH + 2;
					if (ly + _lineH > text.Bottom + 6)
					{
						break;
					}
					Hearth.Ink(b, line, new Vector2(text.X, ly), ink switch
					{
						DiaryInk.Heading => DiaryBook.DateInk,
						DiaryInk.Faint => DiaryBook.Faded,
						DiaryInk.Warm => WarmInk,
						DiaryInk.Sore => DiaryBook.Ribbon,
						_ => DiaryBook.Ink
					});
					row++;
				}
			}
		}
		int totalPages = CurrentPageCount;
		if (totalPages > 1)
		{
			string number = $"{_page + 1} / {totalPages}";
			Hearth.Ink(b, number, new Vector2(page.Center.X - Hearth.Width(number) / 2f, page.Bottom - 44), DiaryBook.Faded);
		}
		if (_page > 0)
		{
			Arrow(b, new Rectangle(page.X + 24, page.Bottom - 50, 48, 44), DiaryBook.LeftArrow, hits, () => Turn(-1));
		}
		if (_page < totalPages - 1)
		{
			Arrow(b, new Rectangle(page.Right - 64, page.Bottom - 50, 48, 44), DiaryBook.RightArrow, hits, () => Turn(1));
		}
	}

	private void DrawTimeline(SpriteBatch b, Rectangle text, Hits hits)
	{
		if (_timelinePages.Count == 0 || _page >= _timelinePages.Count)
		{
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("vdiary.timeline.empty", "和{{name}}之间，还没有记下足够的故事。", ("name", _facts?.Name ?? Ctx.Display(_npc))), text.Width), new Vector2(text.X, text.Y + 6), DiaryBook.Faded);
			return;
		}
		List<TimelineCard> cards = _timelinePages[_page];
		int spineX = text.X + 12;
		int cardX = spineX + 18;
		int cardW = Math.Max(120, text.Right - cardX);
		int cy = text.Y;
		const int gap = 10;
		Rectangle clip = new Rectangle(text.X - 4, text.Y - 4, text.Width + 8, text.Height + 8);
		Hearth.BeginClip(b, clip);
		for (int i = 0; i < cards.Count; i++)
		{
			TimelineCard card = cards[i];
			Rectangle box = new Rectangle(cardX, cy, cardW, card.Height);
			int markerY = cy + 18;
			if (i + 1 < cards.Count)
			{
				int nextMarkerY = cy + card.Height + gap + 18;
				bool grudgeSegment = cards[i + 1].Node.Kind == TimelineNodeKind.Grudge;
				if (grudgeSegment)
				{
					DrawDashedVLine(b, spineX - 1, markerY, nextMarkerY - markerY, GrudgeRed, 2, 6, 4);
				}
				else
				{
					Hearth.VLine(b, spineX - 1, markerY, nextMarkerY - markerY, SpineInk, 2);
				}
			}
			DrawTimelineCard(b, card, box, spineX, markerY, clip, hits);
			cy += card.Height + gap;
		}
		Hearth.EndClip(b);
	}

	private void DrawTimelineCard(SpriteBatch b, TimelineCard card, Rectangle box, int spineX, int markerY, Rectangle clip, Hits hits)
	{
		TimelineNode node = card.Node;
		bool hovered = Hearth.Hover(box, clip);
		bool canOpenDiary = node.Kind == TimelineNodeKind.Highlight && node.Date != null;
		switch (node.Kind)
		{
		case TimelineNodeKind.Highlight:
			Hearth.FillRounded(b, box, (hovered && canOpenDiary ? Hearth.AmberPale : Hearth.Honey) * 0.72f, 8);
			DrawSolidBorder(b, box, GoldBorder, 2);
			break;
		case TimelineNodeKind.Grudge:
			Hearth.FillRounded(b, box, Hearth.RosePale * 0.65f, 8);
			DrawDashedBorder(b, box, GrudgeRed, 2, 6, 4);
			break;
		case TimelineNodeKind.TurningPoint:
			Hearth.FillRounded(b, box, Hearth.AmberPale * 0.6f, 8);
			DrawSolidBorder(b, box, Hearth.Amber * 0.65f, 1);
			break;
		case TimelineNodeKind.FirstMeeting:
			Hearth.FillRounded(b, box, Hearth.LeafPale * 0.65f, 8);
			DrawSolidBorder(b, box, Hearth.Leaf * 0.55f, 1);
			break;
		case TimelineNodeKind.CurrentMood:
			Hearth.FillRounded(b, box, Hearth.RosePale * 0.65f, 8);
			DrawSolidBorder(b, box, Hearth.Rose * 0.65f, 1);
			break;
		default:
			Hearth.FillRounded(b, box, Hearth.Slip * 0.7f, 8);
			DrawSolidBorder(b, box, DiaryBook.PaperEdge, 1);
			break;
		}
		DrawNodeMarker(b, spineX, markerY, node.Kind);
		int rightCursor = box.Right - 10;
		Rectangle pinRect = Rectangle.Empty;
		if (node.CanPin)
		{
			pinRect = new Rectangle(rightCursor - 30, box.Y + 6, 30, 26);
			rightCursor = pinRect.X - 6;
		}
		if (card.Badge != null)
		{
			int bw = (int)Hearth.Width(card.Badge, 0.72f) + 14;
			int bh = Hearth.LineHeight(0.72f) + 4;
			Rectangle badgeRect = new Rectangle(rightCursor - bw, box.Y + 7, bw, bh);
			Hearth.FillRounded(b, badgeRect, GrudgeRed, 6);
			Hearth.InkMiddle(b, card.Badge, badgeRect, Hearth.Slip, 0.72f);
		}
		if (canOpenDiary)
		{
			GameDate targetDate = node.Date!.Value;
			hits.Add(box, () =>
			{
				Game1.playSound("shwip");
				Host.Push(new DiaryBook(Ctx, targetDate));
			}, clip);
		}
		if (node.CanPin)
		{
			bool pinHover = Hearth.Hover(pinRect, clip);
			Hearth.FillRounded(b, pinRect, pinHover ? GoldFill : (node.Pinned ? GoldFill * 0.5f : DiaryBook.PaperEdge * 0.35f), 6);
			DrawPixelStar(b, pinRect.Center.X, pinRect.Center.Y, filled: node.Pinned, node.Pinned ? GoldBorder : DiaryBook.Faded);
			TimelineNode captured = node;
			hits.Add(pinRect, () => TogglePin(captured), clip);
		}
		Color titleColor = node.Kind switch
		{
			TimelineNodeKind.Grudge => GrudgeRed,
			TimelineNodeKind.Highlight => Hearth.Rust,
			TimelineNodeKind.TurningPoint => DiaryBook.DateInk,
			TimelineNodeKind.FirstMeeting => WarmInk,
			TimelineNodeKind.CurrentMood => Hearth.Rose,
			_ => DiaryBook.DateInk
		};
		Hearth.InkBold(b, card.Header, new Vector2(box.X + 12, box.Y + 8), titleColor, 0.82f);
		int bodyY = box.Y + 10 + Hearth.LineHeight(0.82f) + 4;
		int bodyLh = Hearth.LineHeight(0.84f);
		Color bodyColor = node.Kind == TimelineNodeKind.Grudge ? GrudgeRed : DiaryBook.Ink;
		foreach (string line in card.BodyLines)
		{
			Hearth.Ink(b, line, new Vector2(box.X + 12, bodyY), bodyColor, 0.84f);
			bodyY += bodyLh;
		}
	}

	private void TogglePin(TimelineNode node)
	{
		if (node.Pinned)
		{
			string? targetId = !string.IsNullOrWhiteSpace(node.HighlightId) ? node.HighlightId : node.EntryId;
			if (!string.IsNullOrWhiteSpace(targetId))
			{
				Ctx.Social.UnpinHighlight(_npc, targetId);
				Game1.playSound("smallSelect");
				Host.Notice(Tr.Get("vdiary.timeline.unpinned", "已取消高光置顶"));
				Reload();
			}
			return;
		}
		if (!string.IsNullOrWhiteSpace(node.EntryId))
		{
			Ctx.Social.PinHighlight(_npc, node.EntryId);
			Reload();
			bool pinnedNow = _facts?.Highlights?.Any(h => string.Equals(h.EntryId, node.EntryId, StringComparison.OrdinalIgnoreCase)) == true;
			if (pinnedNow)
			{
				Game1.playSound("coin");
				Host.Notice(Tr.Get("vdiary.timeline.pinned", "已置顶为高光回忆"));
			}
			else
			{
				Game1.playSound("cancel");
				Host.Notice(Tr.Get("vdiary.timeline.pinFull", "手动置顶最多 2 条，先取消一条再试"));
			}
		}
	}

	private static int DriftRowHeight(int width) =>
		width >= 400 ? Math.Max(38, Hearth.LineHeight() + 10) : Hearth.LineHeight() + 38;

	internal static int MeasureDriftBarsHeight(int count, int width)
	{
		if (count <= 0)
		{
			return 0;
		}
		return count * DriftRowHeight(width);
	}

	internal static int DrawDriftBars(SpriteBatch b, IReadOnlyList<PersonalityBarSnapshot> bars, int x, int y, int width, Color textColor, Color mutedColor, bool diaryStyle)
	{
		if (bars.Count == 0)
		{
			return y;
		}
		const int trackH = 14;
		bool sideBySide = width >= 400;
		int rowH = DriftRowHeight(width);
		const int valW = 58;
		int maxLabelForTrack = Math.Max(100, width - valW - 14 - 120);
		int labelW = sideBySide ? Math.Min(maxLabelForTrack, Math.Clamp(width * 38 / 100, 130, 196)) : width - 70;
		int cy = y;
		for (int i = 0; i < bars.Count; i++)
		{
			PersonalityBarSnapshot bar = bars[i];
			string label = Hearth.Truncate(bar.Label, labelW - 6, 0.8f);
			string valText = bar.Level.ToString("+0.00;-0.00;0.00");
			Hearth.Ink(b, label, new Vector2(x, cy + (sideBySide ? 5 : 0)), textColor, 0.8f);
			Rectangle track;
			if (sideBySide)
			{
				int tx = x + labelW + 6;
				int tw = Math.Max(120, width - labelW - valW - 14);
				track = new Rectangle(tx, cy + (rowH - trackH) / 2, tw, trackH);
				float vw = Hearth.Width(valText, 0.76f);
				Hearth.Ink(b, valText, new Vector2(x + width - vw, cy + 5), mutedColor, 0.76f);
			}
			else
			{
				float vw = Hearth.Width(valText, 0.76f);
				Hearth.Ink(b, valText, new Vector2(x + width - vw, cy), mutedColor, 0.76f);
				track = new Rectangle(x, cy + Hearth.LineHeight() + 10, width, trackH);
			}
			DrawSingleDriftBar(b, bar, track, diaryStyle);
			cy += rowH;
		}
		return cy;
	}

	private static void DrawSingleDriftBar(SpriteBatch b, PersonalityBarSnapshot bar, Rectangle track, bool diaryStyle)
	{
		Color bg = Hearth.ParchmentDeep;
		Hearth.Fill(b, track, bg);
		int xMin = MapAxis(track, bar.MinCap);
		int xMax = MapAxis(track, bar.MaxCap);
		if (xMin > track.X)
		{
			Hearth.Fill(b, new Rectangle(track.X, track.Y, xMin - track.X, track.Height), Color.Black * 0.12f);
		}
		if (xMax < track.Right)
		{
			Hearth.Fill(b, new Rectangle(xMax, track.Y, track.Right - xMax, track.Height), Color.Black * 0.12f);
		}
		int xZero = MapAxis(track, 0f);
		Hearth.Fill(b, new Rectangle(xZero, track.Y + 1, 1, track.Height - 2), Hearth.Bark * 0.28f);
		int xEff = MapAxis(track, bar.EffectiveBaseline);
		int xLevel = MapAxis(track, bar.Level);
		if (xLevel > xEff)
		{
			Hearth.Fill(b, new Rectangle(xEff, track.Y + 2, Math.Max(2, xLevel - xEff), track.Height - 4), WarmOchre);
		}
		else if (xLevel < xEff)
		{
			Hearth.Fill(b, new Rectangle(xLevel, track.Y + 2, Math.Max(2, xEff - xLevel), track.Height - 4), NegativeDrift);
		}
		DrawSolidBorder(b, track, Hearth.Bark * 0.45f, 1);
		int capTickTop = track.Y - 1;
		int capTickH = track.Bottom + 1 - capTickTop;
		DrawDashedVLine(b, Math.Clamp(xMin - 1, track.X, track.Right - 2), capTickTop, capTickH, SpineInk, 2, 4, 2);
		DrawDashedVLine(b, Math.Clamp(xMax - 1, track.X, track.Right - 2), capTickTop, capTickH, SpineInk, 2, 4, 2);
		Hearth.Fill(b, new Rectangle(xEff - 1, track.Y - 2, 2, track.Height + 4), EffectiveTick);
		if (Math.Abs(bar.EffectiveBaseline - bar.InnateBaseline) >= 0.01f)
		{
			int xInnate = MapAxis(track, bar.InnateBaseline);
			int dy = track.Y - 6;
			DrawDiamond(b, xInnate, dy, GoldBorder);
			Hearth.Fill(b, new Rectangle(xInnate - 1, dy - 1, 2, 2), GoldFill);
		}
	}

	private static int MapAxis(Rectangle track, float val) =>
		track.X + (int)MathF.Round((Math.Clamp(val, -1f, 1f) + 1f) * 0.5f * track.Width);

	private static void DrawNodeMarker(SpriteBatch b, int cx, int cy, TimelineNodeKind kind)
	{
		switch (kind)
		{
		case TimelineNodeKind.FirstMeeting:
			Hearth.FillRounded(b, new Rectangle(cx - 6, cy - 6, 12, 12), Hearth.Leaf, 4);
			Hearth.Fill(b, new Rectangle(cx - 2, cy - 2, 4, 4), Hearth.LeafPale);
			Hearth.Fill(b, new Rectangle(cx, cy - 9, 4, 3), Hearth.LeafDeep);
			break;
		case TimelineNodeKind.TurningPoint:
			DrawDiamond(b, cx, cy, Hearth.Amber);
			break;
		case TimelineNodeKind.Highlight:
			DrawPixelStar(b, cx, cy, filled: true, GoldBorder);
			break;
		case TimelineNodeKind.Grudge:
			DrawDiamond(b, cx, cy, GrudgeRed);
			Hearth.Fill(b, new Rectangle(cx - 1, cy - 1, 2, 2), Hearth.Slip);
			break;
		case TimelineNodeKind.CurrentMood:
			Hearth.FillRounded(b, new Rectangle(cx - 5, cy - 5, 10, 10), Hearth.Rose, 4);
			Hearth.Fill(b, new Rectangle(cx - 2, cy - 2, 3, 3), Hearth.RosePale);
			break;
		default:
			Hearth.Fill(b, new Rectangle(cx - 4, cy - 4, 8, 8), SpineInk);
			Hearth.Fill(b, new Rectangle(cx - 2, cy - 2, 4, 4), DiaryBook.Paper);
			break;
		}
	}

	private static void DrawDiamond(SpriteBatch b, int cx, int cy, Color c)
	{
		Hearth.Fill(b, new Rectangle(cx - 1, cy - 5, 2, 10), c);
		Hearth.Fill(b, new Rectangle(cx - 3, cy - 3, 6, 6), c);
		Hearth.Fill(b, new Rectangle(cx - 5, cy - 1, 10, 2), c);
	}

	private static void DrawPixelStar(SpriteBatch b, int cx, int cy, bool filled, Color c)
	{
		if (filled)
		{
			Hearth.Fill(b, new Rectangle(cx - 1, cy - 6, 2, 12), c);
			Hearth.Fill(b, new Rectangle(cx - 6, cy - 1, 12, 2), c);
			Hearth.Fill(b, new Rectangle(cx - 3, cy - 3, 6, 6), c);
			Hearth.Fill(b, new Rectangle(cx - 1, cy - 1, 2, 2), GoldFill);
		}
		else
		{
			Hearth.Fill(b, new Rectangle(cx - 1, cy - 6, 2, 3), c);
			Hearth.Fill(b, new Rectangle(cx - 1, cy + 3, 2, 3), c);
			Hearth.Fill(b, new Rectangle(cx - 6, cy - 1, 3, 2), c);
			Hearth.Fill(b, new Rectangle(cx + 3, cy - 1, 3, 2), c);
			Hearth.Fill(b, new Rectangle(cx - 3, cy - 3, 2, 2), c);
			Hearth.Fill(b, new Rectangle(cx + 1, cy - 3, 2, 2), c);
			Hearth.Fill(b, new Rectangle(cx - 3, cy + 1, 2, 2), c);
			Hearth.Fill(b, new Rectangle(cx + 1, cy + 1, 2, 2), c);
		}
	}

	private static void DrawSolidBorder(SpriteBatch b, Rectangle r, Color c, int t)
	{
		Hearth.HLine(b, r.X, r.Y, r.Width, c, t);
		Hearth.HLine(b, r.X, r.Bottom - t, r.Width, c, t);
		Hearth.VLine(b, r.X, r.Y, r.Height, c, t);
		Hearth.VLine(b, r.Right - t, r.Y, r.Height, c, t);
	}

	private static void DrawDashedBorder(SpriteBatch b, Rectangle r, Color c, int t, int dash, int gap)
	{
		int step = dash + gap;
		for (int px = r.X; px < r.Right; px += step)
		{
			int w = Math.Min(dash, r.Right - px);
			Hearth.HLine(b, px, r.Y, w, c, t);
			Hearth.HLine(b, px, r.Bottom - t, w, c, t);
		}
		for (int py = r.Y; py < r.Bottom; py += step)
		{
			int h = Math.Min(dash, r.Bottom - py);
			Hearth.VLine(b, r.X, py, h, c, t);
			Hearth.VLine(b, r.Right - t, py, h, c, t);
		}
	}

	private static void DrawDashedVLine(SpriteBatch b, int x, int y, int height, Color c, int thickness, int dash, int gap)
	{
		int step = dash + gap;
		for (int py = y; py < y + height; py += step)
		{
			int h = Math.Min(dash, y + height - py);
			Hearth.VLine(b, x, py, h, c, thickness);
		}
	}

	private static void Arrow(SpriteBatch b, Rectangle r, Rectangle source, Hits hits, Action onClick)
	{
		b.Draw(Game1.mouseCursors, Hearth.Hover(r) ? Hearth.Inflate(r, 2) : r, source, Color.White);
		hits.Add(r, onClick);
	}
}
