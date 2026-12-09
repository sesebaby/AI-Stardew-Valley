using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Looks;
using AISV.Core.Outings;
using AISV.Core.Persona;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Looks;
using AISV.Game.Npcs;
using AISV.Game.Outings;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>出游与正式约会：拍立得回忆墙入口、5 大正式约会地点启动卡、普通约好出游与可去地点。</summary>
internal sealed class OutingsPage : ShellPage
{
	private const int PlaceCardWidth = 300;
	private const int VenueGap = 12;
	private static readonly FormalVenueId[] FormalVenues =
	{
		FormalVenueId.SaloonBilliards, FormalVenueId.BeachSunset, FormalVenueId.WoodsPicnic, FormalVenueId.RainyMuseum, FormalVenueId.IslandGetaway
	};

	private sealed class PartnerOption
	{
		public string Name = "", Display = "", ChipLabel = "", RelationTag = "", StatusTag = "", StatsText = "";
		public int ChipWidth, Hearts;
		public bool IsCommitted, StatusReady;
	}

	private sealed class VenueCard
	{
		public FormalVenueId Venue;
		public string Title = "", Desc = "", PrimaryBadge = "", SecondaryBadge = "", PrimaryBadgeShown = "", SecondaryBadgeShown = "", BlockReason = "", TruncatedReason = "";
		public bool PrimaryPositive, SecondaryPositive, SecondaryWrapped, CanStart;
		public int CachedW = -1;
		public LocalizedContentManager.LanguageCode CachedLang = (LocalizedContentManager.LanguageCode)(-1);
		public readonly List<string> DescLines = new List<string>(3);
	}

	private sealed class PlaceCard
	{
		public string PlaceName = "", CountText = "", ToneRaw = "";
		public readonly List<string> Times = new List<string>(4);
		public int CachedW = -1;
		public LocalizedContentManager.LanguageCode CachedLang = (LocalizedContentManager.LanguageCode)(-1);
		public readonly List<string> ToneLines = new List<string>(3);
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly List<PartnerOption> _partners = new List<PartnerOption>();
	private readonly List<VenueCard> _venues = new List<VenueCard>(5);
	private readonly List<PlaceCard> _places = new List<PlaceCard>();
	private readonly List<PlaceCard> _datePlaces = new List<PlaceCard>();
	private IReadOnlyList<OutingRecord> _waiting = Array.Empty<OutingRecord>();
	private PartnerOption? _selectedPartner;
	private string? _selectedPartnerName;
	private string _headerGalleryLabel = "", _galleryMeta = "", _dressWishRaw = "", _dressWishTag = "";
	private int _museumArtifactCount, _cacheSig = int.MinValue, _dressWishCachedW = -1;
	private bool _boatUnlocked, _dressWishMatched, _dressWishBelowTag;
	private LocalizedContentManager.LanguageCode _dressWishCachedLang = (LocalizedContentManager.LanguageCode)(-1);
	private readonly List<string> _dressWishLines = new List<string>(2);
	private Rectangle _view;

	public OutingsPage(ShellContext ctx) : base(ctx)
	{
	}

	public override void Reload()
	{
		OutingService? outings = Ctx.Outings;
		if (outings != null)
		{
			_waiting = outings.Book.Waiting;
			RebuildPlaces(outings.Destinations(spouse: false), _places);
			RebuildPlaces(outings.Destinations(spouse: true), _datePlaces);
		}
		else
		{
			_waiting = Array.Empty<OutingRecord>();
			_places.Clear();
			_datePlaces.Clear();
		}
		RefreshFormalCache();
	}

	public override void Update()
	{
		if (ComputeCacheSignature() != _cacheSig)
		{
			RefreshFormalCache();
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);
	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		Rectangle header = new Rectangle(area.X, area.Y, area.Width, 64);
		string title = Tr.Get("shell.outings.title", "出游");
		string count = _waiting.Count > 0 ? Tr.Get("shell.outings.count", "约好了 {{n}} 次", ("n", _waiting.Count)) : "";
		bool showGallery = Ctx.Config().PolaroidWallOn && (Ctx.CreatePolaroidGallery != null || Ctx.OpenPolaroidGallery != null || Ctx.FormalDates != null);
		float titleRight = header.X + 36 + Hearth.Width(title, 1.15f) + (count.Length > 0 ? Hearth.Width(count, 0.75f) + 16 : 0);
		string? galleryBtnLabel = null;
		if (showGallery)
		{
			int maxBtnTextW = Math.Max(48, (int)(header.Right - 16 - titleRight - 16 - 40));
			galleryBtnLabel = Hearth.Truncate(_headerGalleryLabel, maxBtnTextW, 0.85f);
		}
		Rectangle btnRect = Kit.Header(b, header, title, count, galleryBtnLabel, hits, showGallery ? OpenGallery : null);

		string today = ShellText.TopLine();
		float todayW = Hearth.Width(today, 0.8f);
		if (btnRect == Rectangle.Empty)
		{
			if (header.Right - 24 - todayW > titleRight + 12)
			{
				Hearth.Ink(b, today, new Vector2(header.Right - 24 - todayW, header.Y + 22), Hearth.QuillPale, 0.8f);
			}
		}
		else if (btnRect.X - 18 - todayW > titleRight)
		{
			Hearth.Ink(b, today, new Vector2(btnRect.X - 18 - todayW, header.Y + 22), Hearth.QuillPale, 0.8f);
		}

		_view = new Rectangle(area.X, header.Bottom, area.Width, area.Bottom - header.Bottom);
		int w = Math.Min(_view.Width - 80, 980);
		int x = _view.X + (_view.Width - w) / 2;
		int y = _view.Y + 16 - _scroll.Offset;
		Hearth.BeginClip(b, _view);

		y = DrawFormalDatesSection(b, x, y, w, hits);
		y = DrawWaitingSection(b, x, y, w);
		y = DrawPlaces(b, Tr.Get("shell.outings.places", "能去的地方"), Tr.Get("shell.outings.placesNone", "现在没有能去的地方。"), _places, x, y, w);
		y = DrawPlaces(b, Tr.Get("shell.outings.datePlaces", "和配偶约会能去的地方"), Tr.Get("shell.outings.datePlacesNone", "现在没有能约会的地方。"), _datePlaces, x, y, w);

		Hearth.EndClip(b);
		_scroll.Finish(b, _view, y);
	}

	private int DrawFormalDatesSection(SpriteBatch b, int x, int y, int w, Hits hits)
	{
		string formalTitle = Tr.Get("outings.formal.title", "正式约会");
		Kit.SectionTitle(b, formalTitle, x, y);
		if (_galleryMeta.Length > 0 && Ctx.Config().PolaroidWallOn)
		{
			int titleReserve = (int)Hearth.Width(formalTitle, 0.85f) + 56;
			int metaMaxW = Math.Max(40, w - titleReserve);
			string shownMeta = Hearth.Truncate(_galleryMeta, metaMaxW, 0.72f);
			Hearth.Ink(b, shownMeta, new Vector2(x + w - Hearth.Width(shownMeta, 0.72f), y + 6), Hearth.QuillPale, 0.72f);
		}
		y += 40;
		if (!Ctx.Config().FormalDatesOn || Ctx.FormalDates == null)
		{
			Rectangle offCard = new Rectangle(x, y, w, 76);
			Hearth.CardSlip(b, offCard);
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("outings.formal.disabled", "正式约会已关闭，可在设置 -> 看到听到 -> 约出去 中开启。"), w - 40, 0.78f), new Vector2(offCard.X + 20, offCard.Y + 24), Hearth.QuillSoft, 0.78f);
			return offCard.Bottom + 24;
		}
		y = DrawPartnerPicker(b, x, y, w, hits) + 14;
		int cols = w >= 660 ? 2 : 1;
		int cardW = (w - (cols - 1) * VenueGap) / cols;
		int descLh = Hearth.LineHeight(0.72f);
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		int rowTop = y, rowHeight = 0;
		for (int i = 0; i < _venues.Count; i++)
		{
			VenueCard info = _venues[i];
			EnsureVenueWrap(info, cardW - 44, lang);
			int badgeExtraH = info.SecondaryWrapped ? 28 : 0;
			int h = 82 + badgeExtraH + Math.Max(1, info.DescLines.Count) * descLh + 76;
			if (i % cols == 0 && i > 0)
			{
				rowTop += rowHeight + VenueGap;
				rowHeight = 0;
			}
			Rectangle card = new Rectangle(x + i % cols * (cardW + VenueGap), rowTop, cardW, h);
			rowHeight = Math.Max(rowHeight, h);
			DrawVenueCard(b, info, card, descLh, hits);
		}
		return rowTop + rowHeight + 28;
	}

	private int DrawPartnerPicker(SpriteBatch b, int x, int y, int w, Hits hits)
	{
		if (_partners.Count == 0)
		{
			Rectangle empty = new Rectangle(x, y, w, 84);
			Hearth.CardSlip(b, empty);
			Hearth.InkBold(b, Tr.Get("outings.formal.pickPartner", "选择约会对象（8 心及以上）"), new Vector2(empty.X + 20, empty.Y + 14), Hearth.Quill, 0.82f);
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("outings.formal.noEligible", "还没有达到 8 心以上的成年可恋爱村民。先多聊聊天、送些心仪的礼物吧。"), w - 40, 0.74f), new Vector2(empty.X + 20, empty.Y + 46), Hearth.QuillSoft, 0.74f);
			return empty.Bottom;
		}
		int innerW = w - 40, chipRows = 1, rowX = 0;
		for (int i = 0; i < _partners.Count; i++)
		{
			int cw = _partners[i].ChipWidth;
			if (rowX > 0 && rowX + cw > innerW)
			{
				chipRows++;
				rowX = cw + 8;
			}
			else
			{
				rowX += cw + 8;
			}
		}
		bool hasWish = _selectedPartner != null && _dressWishRaw.Length > 0;
		int wishLh = Hearth.LineHeight(0.70f);
		int wishStripH = 0;
		if (hasWish)
		{
			EnsureDressWishWrap(innerW, LocalizedContentManager.CurrentLanguageCode);
			wishStripH = _dressWishBelowTag
				? 38 + Math.Max(1, _dressWishLines.Count) * wishLh + 8
				: Math.Max(34, 14 + Math.Max(1, _dressWishLines.Count) * wishLh);
		}
		int footerH = _selectedPartner == null ? 12 : hasWish ? 64 + wishStripH : 58;
		Rectangle card = new Rectangle(x, y, w, 48 + chipRows * 42 + footerH);
		Hearth.CardSlip(b, card);
		string pickTitle = Tr.Get("outings.formal.pickPartner", "选择约会对象（8 心及以上）");
		int titleMaxW = card.Width - 40;
		if (_selectedPartner != null)
		{
			int maxTagW = Math.Max(90, card.Width / 2 - 20);
			string statusTag = Hearth.Truncate(_selectedPartner.StatusTag, maxTagW, 0.7f);
			int tagW = Hearth.TagWidth(statusTag, 0.7f);
			titleMaxW = Math.Max(60, card.Width - 40 - tagW - 12);
			Hearth.Tag(b, new Vector2(card.Right - 20 - tagW, card.Y + 11), statusTag, _selectedPartner.StatusReady ? Hearth.LeafPale : Hearth.AmberPale, _selectedPartner.StatusReady ? Hearth.LeafDeep : Hearth.Rust, 0.7f);
		}
		Hearth.InkBold(b, Hearth.Truncate(pickTitle, titleMaxW, 0.84f), new Vector2(card.X + 20, card.Y + 14), Hearth.Quill, 0.84f);
		int px = card.X + 20, py = card.Y + 48;
		for (int i = 0; i < _partners.Count; i++)
		{
			PartnerOption opt = _partners[i];
			if (px > card.X + 20 && px + opt.ChipWidth > card.Right - 20)
			{
				px = card.X + 20;
				py += 42;
			}
			Rectangle pill = new Rectangle(px, py, opt.ChipWidth, 34);
			bool sel = _selectedPartner == opt;
			Hearth.Bordered(b, pill, sel ? Hearth.RosePale : Hearth.Hover(pill, _view) ? Hearth.Honey : Hearth.ParchmentDeep, sel ? Hearth.Rose : Hearth.Seam, 8, sel ? 2 : 1);
			Hearth.InkMiddle(b, opt.ChipLabel, pill, sel ? Hearth.Quill : Hearth.QuillSoft, 0.76f);
			PartnerOption pick = opt;
			hits.Add(pill, () => SelectPartner(pick), _view);
			px += opt.ChipWidth + 8;
		}
		if (_selectedPartner != null)
		{
			int sy = py + 44;
			Kit.Avatar(b, new Rectangle(card.X + 20, sy, 42, 42), Ctx, _selectedPartner.Name);
			Rectangle relTag = Hearth.Tag(b, new Vector2(card.X + 74, sy + 7), _selectedPartner.RelationTag, _selectedPartner.IsCommitted ? Hearth.RosePale : Hearth.ParchmentDeep, _selectedPartner.IsCommitted ? Hearth.Rose : Hearth.QuillSoft, 0.68f);
			Hearth.Ink(b, Hearth.Truncate(_selectedPartner.StatsText, card.Right - relTag.Right - 28, 0.74f), new Vector2(relTag.Right + 10, sy + 11), Hearth.QuillSoft, 0.74f);
			if (hasWish)
			{
				Rectangle strip = new Rectangle(card.X + 20, sy + 50, innerW, wishStripH);
				Hearth.Bordered(b, strip, _dressWishMatched ? Hearth.LeafPale : Hearth.AmberPale, _dressWishMatched ? Hearth.Leaf : Hearth.Seam, 6, 1);
				Rectangle tagRect = Hearth.Tag(b, new Vector2(strip.X + 10, strip.Y + 6), _dressWishTag, _dressWishMatched ? Hearth.Leaf : Hearth.RosePale, _dressWishMatched ? Color.White : Hearth.Rose, 0.66f);
				Color wishInk = _dressWishMatched ? Hearth.LeafDeep : Hearth.Quill;
				int wx = _dressWishBelowTag ? strip.X + 10 : tagRect.Right + 10;
				int wy = _dressWishBelowTag ? tagRect.Bottom + 4 : strip.Y + (strip.Height - Math.Max(1, _dressWishLines.Count) * wishLh) / 2;
				for (int i = 0; i < _dressWishLines.Count; i++)
				{
					Hearth.Ink(b, _dressWishLines[i], new Vector2(wx, wy + i * wishLh), wishInk, 0.70f);
				}
			}
		}
		return card.Bottom;
	}

	private void DrawVenueCard(SpriteBatch b, VenueCard info, Rectangle card, int descLh, Hits hits)
	{
		Hearth.CardSlip(b, card);
		Hearth.FillRounded(b, new Rectangle(card.X + 2, card.Y + 12, 5, card.Height - 24), info.CanStart ? Hearth.Rose : Hearth.Seam, 3);
		Hearth.InkBold(b, Hearth.Truncate(info.Title, card.Width - 36, 0.88f), new Vector2(card.X + 20, card.Y + 16), Hearth.Quill, 0.88f);
		Color pFill = info.PrimaryPositive ? Hearth.LeafPale : info.Venue == FormalVenueId.IslandGetaway ? Hearth.RosePale : info.Venue == FormalVenueId.RainyMuseum ? Hearth.AmberPale : Hearth.ParchmentDeep;
		Color pInk = info.PrimaryPositive ? Hearth.LeafDeep : info.Venue == FormalVenueId.IslandGetaway ? Hearth.Rose : info.Venue == FormalVenueId.RainyMuseum ? Hearth.Rust : Hearth.QuillSoft;
		float tx = Hearth.Tag(b, new Vector2(card.X + 20, card.Y + 48), info.PrimaryBadgeShown, pFill, pInk, 0.66f).Right + 6;
		if (info.SecondaryBadgeShown.Length > 0)
		{
			Vector2 secPos = info.SecondaryWrapped ? new Vector2(card.X + 20, card.Y + 76) : new Vector2(tx, card.Y + 48);
			Hearth.Tag(b, secPos, info.SecondaryBadgeShown, info.SecondaryPositive ? Hearth.LeafPale : Hearth.AmberPale, info.SecondaryPositive ? Hearth.LeafDeep : Hearth.Rust, 0.66f);
		}
		int dy = card.Y + 84 + (info.SecondaryWrapped ? 28 : 0);
		for (int i = 0; i < info.DescLines.Count; i++)
		{
			Hearth.Ink(b, info.DescLines[i], new Vector2(card.X + 20, dy), Hearth.QuillSoft, 0.72f);
			dy += descLh;
		}
		string btnText = info.CanStart ? Tr.Get("outings.formal.start", "去这里约会") : Tr.Get("outings.formal.unavailable", "暂不可去");
		int btnW = Math.Clamp((int)Hearth.Width(btnText, 0.76f) + 32, 122, 168);
		Rectangle btn = new Rectangle(card.Right - 18 - btnW, card.Bottom - 54, btnW, 38);
		Hearth.PressPlate(b, btn, btnText, primary: info.CanStart, hover: Hearth.Hover(btn, _view), disabled: !info.CanStart, scale: 0.76f);
		if (info.CanStart)
		{
			FormalVenueId picked = info.Venue;
			hits.Add(btn, () => StartFormalDate(picked), _view);
		}
		else if (info.TruncatedReason.Length > 0)
		{
			Hearth.Ink(b, info.TruncatedReason, new Vector2(card.X + 20, card.Bottom - 44), Hearth.QuillPale, 0.68f);
		}
	}

	private int DrawWaitingSection(SpriteBatch b, int x, int y, int w)
	{
		Kit.SectionTitle(b, Tr.Get("shell.outings.waiting", "约好的"), x, y);
		y += 40;
		if (_waiting.Count == 0)
		{
			Rectangle empty = new Rectangle(x, y, w, 104);
			Hearth.CardSlip(b, empty);
			Kit.Empty(b, new Rectangle(x, y + 14, w, 80), Tr.Get("shell.outings.none", "还没有约好的出游。"), Tr.Get("shell.outings.noneHint", "和村民聊天时打开回复框底下的“约出去”，对方答应了就会出现在这里。"));
			return empty.Bottom + 28;
		}
		for (int i = 0; i < _waiting.Count; i++)
		{
			y = DrawTicket(b, _waiting[i], new Rectangle(x, y, w, 112)) + 12;
		}
		return y + 16;
	}

	private int DrawTicket(SpriteBatch b, OutingRecord r, Rectangle card)
	{
		int today = GameState.Today.TotalDays;
		int left = Math.Max(0, r.AskedOn + OutingBook.ExpiryDays - today);
		Color accent = today - r.AskedOn < 5 ? Hearth.Leaf : left == 0 ? Hearth.Berry : Hearth.Rust;
		Hearth.CardSlip(b, card);
		Hearth.FillRounded(b, new Rectangle(card.X + 2, card.Y + 12, 6, card.Height - 24), accent, 3);
		Kit.Avatar(b, new Rectangle(card.X + 24, card.Y + 22, 68, 68), Ctx, r.Npc);
		int tx = card.X + 112;
		string place = OutingService.PlaceName(r.Place);
		string remain = left == 0 ? Tr.Get("shell.outings.lastDay", "今天是最后一天") : Tr.Get("shell.outings.daysLeft", "还剩 {{n}} 天", ("n", left));
		int remainW = (int)Hearth.Width(remain, 0.8f);
		string who = Tr.Get("shell.outings.who", "{{npc}} · {{location}}", ("npc", Ctx.Display(r.Npc)), ("location", place));
		Hearth.InkBold(b, Hearth.Truncate(who, Math.Max(80, card.Right - tx - 32 - remainW), 0.95f), new Vector2(tx, card.Y + 18), Hearth.Quill, 0.95f);
		float cx = Hearth.Tag(b, new Vector2(tx, card.Y + 52), $"{OutingService.Clock(r.FromTime)}-{OutingService.Clock(r.ToTime)}", Hearth.LeafPale, Hearth.LeafDeep, 0.7f).Right + 8;
		string tone = OutingCatalog.NormalizeType(r.Tone);
		if (tone.Length > 0)
		{
			cx = Hearth.Tag(b, new Vector2(cx, card.Y + 52), OutingAi.ToneName(tone), Hearth.AmberPale, Hearth.Amber, 0.7f).Right + 8;
		}
		if (Game1.timeOfDay >= r.FromTime && Game1.timeOfDay <= r.ToTime)
		{
			Hearth.Tag(b, new Vector2(cx, card.Y + 52), Tr.Get("shell.outings.now", "现在就能去"), Hearth.Leaf, Color.White, 0.7f);
		}
		string meta = Tr.Get("shell.outings.hint", "{{time}}之间去{{location}}，到了就会开始", ("time", $"{OutingService.Clock(r.FromTime)}-{OutingService.Clock(r.ToTime)}"), ("location", place));
		Hearth.Ink(b, Hearth.Truncate(meta, card.Right - tx - 200, 0.72f), new Vector2(tx, card.Y + 84), Hearth.QuillSoft, 0.72f);
		Hearth.InkBold(b, remain, new Vector2(card.Right - 24 - remainW, card.Y + 20), accent, 0.8f);
		return card.Bottom;
	}

	private int DrawPlaces(SpriteBatch b, string title, string none, List<PlaceCard> places, int x, int y, int w)
	{
		Kit.SectionTitle(b, title, x, y);
		y += 40;
		if (places.Count == 0)
		{
			Hearth.Ink(b, none, new Vector2(x + 4, y), Hearth.QuillSoft, 0.8f);
			return y + 52;
		}
		int columns = Math.Max(1, (w + 12) / (PlaceCardWidth + 12));
		int cardW = (w - (columns - 1) * 12) / columns;
		int lh = Hearth.LineHeight(0.72f);
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		int rowTop = y, rowHeight = 0;
		for (int i = 0; i < places.Count; i++)
		{
			PlaceCard place = places[i];
			EnsurePlaceWrap(place, cardW - 40, lang);
			int h = 90 + place.ToneLines.Count * lh + 20;
			if (i % columns == 0 && i > 0)
			{
				rowTop += rowHeight + 12;
				rowHeight = 0;
			}
			Rectangle card = new Rectangle(x + i % columns * (cardW + 12), rowTop, cardW, h);
			rowHeight = Math.Max(rowHeight, h);
			Hearth.CardSlip(b, card);
			Hearth.InkBold(b, place.PlaceName, new Vector2(card.X + 20, card.Y + 18), Hearth.Quill, 0.9f);
			Hearth.Ink(b, place.CountText, new Vector2(card.Right - 20 - Hearth.Width(place.CountText, 0.7f), card.Y + 22), Hearth.QuillPale, 0.7f);
			float cx = card.X + 20;
			for (int t = 0; t < place.Times.Count; t++)
			{
				cx = Hearth.Tag(b, new Vector2(cx, card.Y + 56), place.Times[t], Hearth.LeafPale, Hearth.LeafDeep, 0.65f).Right + 6;
			}
			int ty = card.Y + 92;
			for (int k = 0; k < place.ToneLines.Count; k++)
			{
				Hearth.Ink(b, place.ToneLines[k], new Vector2(card.X + 20, ty), Hearth.QuillSoft, 0.72f);
				ty += lh;
			}
		}
		return rowTop + rowHeight + 32;
	}

	private void SelectPartner(PartnerOption pick)
	{
		if (_selectedPartner == pick)
		{
			return;
		}
		Game1.playSound("smallSelect");
		_selectedPartner = pick;
		_selectedPartnerName = pick.Name;
		RebuildVenues(Ctx.FormalDates);
	}

	private void StartFormalDate(FormalVenueId venue)
	{
		FormalDateService? formal = Ctx.FormalDates;
		if (formal == null || _selectedPartner == null)
		{
			return;
		}
		NPC? npc = GameState.FindNpc(_selectedPartner.Name);
		if (npc == null)
		{
			Game1.playSound("cancel");
			Host.Notice(Tr.Get("date.block.invalidNpc", "当前无法与这位角色安排正式约会。"));
			Reload();
			return;
		}
		if (!formal.StartFormalDate(npc, venue, out string reason))
		{
			Game1.playSound("cancel");
			Host.Notice(reason);
			Reload();
			return;
		}
		Game1.playSound("bigSelect");
		if (Game1.activeClickableMenu is ShellMenu)
		{
			Game1.exitActiveMenu();
		}
		Ctx.OpenFormalDateMenu?.Invoke(formal, false);
	}

	private void OpenGallery()
	{
		Game1.playSound("smallSelect");
		if (Ctx.CreatePolaroidGallery != null)
		{
			Host.Push(Ctx.CreatePolaroidGallery(Ctx));
			return;
		}
		if (Ctx.OpenPolaroidGallery != null)
		{
			Ctx.OpenPolaroidGallery();
			return;
		}
		Host.Notice(Tr.Get("outings.galleryUnavailable", "拍立得回忆墙暂未就绪。"));
	}

	private void RefreshFormalCache()
	{
		_cacheSig = ComputeCacheSignature();
		_museumArtifactCount = Game1.netWorldState?.Value?.MuseumPieces?.Length ?? 0;
		_boatUnlocked = Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") ?? false;
		FormalDateService? formal = Ctx.FormalDates;
		PolaroidArchiveData archive = formal?.GetArchive() ?? new PolaroidArchiveData();
		int totalPhotos = archive.Entries.Count;
		int pinnedCount = PolaroidBook.GetPinned(archive).Count;
		string wallBase = Tr.Get("outings.polaroidWallBtn", "拍立得回忆墙");
		_headerGalleryLabel = totalPhotos > 0 ? $"{wallBase} ({totalPhotos})" : wallBase;
		_galleryMeta = totalPhotos > 0 ? Tr.Get("outings.polaroidSummary", "相册 {{total}} 张 · 已上墙 {{pinned}}/4", ("total", totalPhotos), ("pinned", pinnedCount)) : "";
		RebuildPartners(archive, GameState.Today.TotalDays);
		RebuildVenues(formal);
	}

	private void RebuildPartners(PolaroidArchiveData archive, int today)
	{
		_partners.Clear();
		Farmer? player = Game1.player;
		if (player == null)
		{
			_selectedPartner = null;
			return;
		}
		foreach (string npcName in player.friendshipData.Keys)
		{
			if (string.IsNullOrWhiteSpace(npcName) || !Ctx.Npcs.IsEnabled(npcName))
			{
				continue;
			}
			int hearts = Ctx.Relationships.EffectiveHearts(npcName);
			if (hearts < 8 || GameState.FindNpc(npcName) is not NPC npc || NpcBusy.IsStandIn(npc) || !npc.IsVillager || !npc.CanSocialize)
			{
				continue;
			}
			string personality = Ctx.Npcs.Persona(npc.Name, npc).Personality;
			if (ChildSafety.IsChildCoded(npc.Name, npc.Age, personality)
				|| !ChildSafety.AgeAllowsRomance(npc.Name, npc.Age, npc.datable.Value)
				|| string.Equals(npc.Name, "Krobus", StringComparison.OrdinalIgnoreCase)
				|| GameState.IsDivorced(npc.Name)
				|| (player.friendshipData.TryGetValue(npc.Name, out Friendship? f) && f.RoommateMarriage))
			{
				continue;
			}
			archive.Progress.TryGetValue(npc.Name, out DateProgressRecord? rec);
			int cooldown = FormalDateRules.CooldownDaysRemaining(rec?.LastFormalDateDay ?? 0, today);
			bool curfew = !FormalDateRules.CanStartAtTime(Game1.timeOfDay);
			bool isCommitted = f != null && (f.IsDating() || f.IsMarried() || f.IsEngaged());
			string display = Ctx.Display(npc.Name);
			string chip = Tr.Get("outings.formal.partnerChip", "{{name}} {{n}}心", ("name", display), ("n", hearts));
			_partners.Add(new PartnerOption { Name = npc.Name, Display = display, ChipLabel = chip, ChipWidth = Math.Max(108, (int)Hearth.Width(chip, 0.76f) + 26), Hearts = hearts, IsCommitted = isCommitted, RelationTag = f != null && f.IsMarried() ? Tr.Get("outings.formal.relSpouse", "配偶") : f != null && f.IsEngaged() ? Tr.Get("outings.formal.relEngaged", "已订婚") : f != null && f.IsDating() ? Tr.Get("outings.formal.relDating", "恋人") : Tr.Get("outings.formal.relClose", "挚友"), StatusTag = cooldown > 0 ? Tr.Get("outings.formal.cooldown", "冷却剩 {{days}} 天", ("days", cooldown)) : curfew ? Tr.Get("outings.formal.curfew", "夜深不可出发") : Tr.Get("outings.formal.ready", "今天可约"), StatusReady = cooldown == 0 && !curfew, StatsText = Tr.Get("outings.formal.stats", "正式约会 {{total}} 次 · A/S级 {{adates}} 次", ("total", rec?.TotalDates ?? 0), ("adates", rec?.ADateCount ?? 0)) });
		}
		_partners.Sort((a, b) =>
		{
			int c = b.IsCommitted.CompareTo(a.IsCommitted);
			if (c != 0) return c;
			c = b.Hearts.CompareTo(a.Hearts);
			return c != 0 ? c : string.Compare(a.Display, b.Display, StringComparison.Ordinal);
		});
		_selectedPartner = _partners.FirstOrDefault(p => string.Equals(p.Name, _selectedPartnerName, StringComparison.OrdinalIgnoreCase)) ?? _partners.FirstOrDefault();
		_selectedPartnerName = _selectedPartner?.Name;
	}

	private void RebuildVenues(FormalDateService? formal)
	{
		_venues.Clear();
		NPC? selectedNpc = _selectedPartner != null ? GameState.FindNpc(_selectedPartner.Name) : null;
		for (int i = 0; i < FormalVenues.Length; i++)
		{
			FormalVenueId venue = FormalVenues[i];
			(string pBadge, bool pPos, string sBadge, bool sPos) = VenueBadges(venue);
			bool canStart = false;
			string reason;
			if (formal != null && selectedNpc != null)
			{
				canStart = formal.CanStartFormalDate(selectedNpc, venue, out reason);
			}
			else
			{
				reason = formal == null ? Tr.Get("date.block.disabled", "正式约会功能未开启。") : Tr.Get("outings.formal.pickHint", "需有 8 心以上成年伙伴");
			}
			_venues.Add(new VenueCard { Venue = venue, Title = FormalDateRules.VenueTitle(venue), Desc = FormalDateRules.VenuePropDescription(venue), PrimaryBadge = pBadge, PrimaryPositive = pPos, SecondaryBadge = sBadge, SecondaryPositive = sPos, CanStart = canStart, BlockReason = reason });
		}
		EnsurePreviewDressWish(formal);
	}

	private void EnsurePreviewDressWish(FormalDateService? formal)
	{
		string nextRaw = "";
		bool nextMatched = false;
		var cfg = Ctx.Config();
		if (formal != null && _selectedPartner != null && cfg.ModOn && cfg.FormalDatesOn && cfg.EnableFashionEcosystem)
		{
			DateDressRequest? wish = formal.GetActiveDressRequest(_selectedPartner.Name);
			if (wish == null && _selectedPartner.StatusReady)
			{
				List<FormalVenueId>? readyVenues = null;
				for (int i = 0; i < _venues.Count; i++)
				{
					if (_venues[i].CanStart)
					{
						readyVenues ??= new List<FormalVenueId>(5);
						readyVenues.Add(_venues[i].Venue);
					}
				}
				if (readyVenues != null && readyVenues.Count > 0)
				{
					uint h = unchecked((uint)Game1.uniqueIDForThisGame ^ (uint)(GameState.Today.TotalDays * 53));
					for (int i = 0; i < _selectedPartner.Name.Length; i++)
					{
						h = unchecked(h * 31u + char.ToLowerInvariant(_selectedPartner.Name[i]));
					}
					FormalVenueId previewVenue = readyVenues[(int)(h % (uint)readyVenues.Count)];
					wish = formal.IssueDressRequest(_selectedPartner.Name, previewVenue, sendMessenger: true);
				}
			}
			if (wish != null && !string.IsNullOrWhiteSpace(wish.DisplayPrompt))
			{
				nextRaw = wish.DisplayPrompt;
				nextMatched = formal.DoesCurrentOutfitMatchDressRequest(wish);
			}
		}
		if (!string.Equals(_dressWishRaw, nextRaw, StringComparison.Ordinal) || _dressWishMatched != nextMatched)
		{
			_dressWishRaw = nextRaw;
			_dressWishMatched = nextMatched;
			_dressWishCachedW = -1;
		}
	}

	private void EnsureDressWishWrap(int stripW, LocalizedContentManager.LanguageCode lang)
	{
		if (_dressWishCachedW == stripW && _dressWishCachedLang == lang) return;
		_dressWishCachedW = stripW;
		_dressWishCachedLang = lang;
		string rawTag = _dressWishMatched
			? Tr.Get("outings.formal.dressWishMatched", "穿搭已契合")
			: Tr.Get("outings.formal.dressWishTag", "穿搭心愿");
		_dressWishTag = Hearth.Truncate(rawTag, Math.Max(60, stripW - 24), 0.66f);
		int tagW = Hearth.TagWidth(_dressWishTag, 0.66f);
		int inlineW = stripW - 20 - tagW - 10;
		_dressWishBelowTag = inlineW < 180;
		int textW = Math.Max(80, _dressWishBelowTag ? stripW - 20 : inlineW);
		_dressWishLines.Clear();
		List<string> wrapped = Hearth.WrapLines(_dressWishRaw, textW, 0.70f);
		if (wrapped.Count <= 2)
		{
			for (int i = 0; i < wrapped.Count; i++) _dressWishLines.Add(wrapped[i]);
		}
		else
		{
			_dressWishLines.Add(wrapped[0]);
			_dressWishLines.Add(Hearth.Truncate(wrapped[1] + " " + wrapped[2], textW, 0.70f));
		}
	}

	private (string Primary, bool PrimaryPos, string Secondary, bool SecondaryPos) VenueBadges(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => (Tr.Get("outings.venue.saloonTag", "星落餐吧"), false, "", false),
		FormalVenueId.BeachSunset => (Tr.Get("outings.venue.beachTag", "海滩栈桥"), false, "", false),
		FormalVenueId.WoodsPicnic => (Tr.Get("outings.venue.woodsTag", "秘密森林"), false, "", false),
		FormalVenueId.RainyMuseum => (Tr.Get("outings.museumArtifacts", "已捐藏品 {{n}} 件", ("n", _museumArtifactCount)), _museumArtifactCount > 0, Game1.isRaining ? Tr.Get("outings.museumRain", "今日雨天") : Tr.Get("outings.museumDry", "晴天需有藏品"), Game1.isRaining || _museumArtifactCount > 0),
		FormalVenueId.IslandGetaway => (_boatUnlocked ? Tr.Get("outings.boatUnlocked", "威利的船已修好") : Tr.Get("outings.boatLocked", "需修好威利的船"), _boatUnlocked, "", false),
		_ => ("", false, "", false)
	};

	private int ComputeCacheSignature()
	{
		var cfg = Ctx.Config();
		int outfitHash = cfg.EnableFashionEcosystem ? ResortAttireService.ComputeFastOutfitHash(Game1.player) : 0;
		return HashCode.Combine(Game1.Date?.TotalDays ?? 0, Game1.timeOfDay / 10, Game1.isRaining, Game1.netWorldState?.Value?.MuseumPieces?.Length ?? 0, Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") ?? false, LocalizedContentManager.CurrentLanguageCode, cfg.FormalDatesOn, HashCode.Combine(cfg.PolaroidWallOn, cfg.EnableFashionEcosystem, outfitHash, Ctx.FormalDates?.ActiveDate != null, Ctx.FormalDates?.IsProposalSession ?? false));
	}

	private static void EnsureVenueWrap(VenueCard info, int textW, LocalizedContentManager.LanguageCode lang)
	{
		if (info.CachedW == textW && info.CachedLang == lang) return;
		info.CachedW = textW;
		info.CachedLang = lang;
		info.PrimaryBadgeShown = Hearth.Truncate(info.PrimaryBadge, Math.Max(60, textW), 0.66f);
		info.SecondaryWrapped = false;
		info.SecondaryBadgeShown = "";
		if (info.SecondaryBadge.Length > 0)
		{
			int remainW = textW - Hearth.TagWidth(info.PrimaryBadgeShown, 0.66f) - 6;
			if (Hearth.TagWidth(info.SecondaryBadge, 0.66f) <= remainW)
			{
				info.SecondaryBadgeShown = info.SecondaryBadge;
			}
			else
			{
				info.SecondaryWrapped = true;
				info.SecondaryBadgeShown = Hearth.Truncate(info.SecondaryBadge, Math.Max(60, textW), 0.66f);
			}
		}
		info.DescLines.Clear();
		List<string> wrapped = Hearth.WrapLines(info.Desc, Math.Max(80, textW), 0.72f);
		for (int i = 0; i < wrapped.Count && i < 2; i++) info.DescLines.Add(wrapped[i]);
		info.TruncatedReason = info.BlockReason.Length > 0 ? Hearth.Truncate(info.BlockReason, Math.Max(40, textW - 172), 0.68f) : "";
	}

	private static void EnsurePlaceWrap(PlaceCard card, int textW, LocalizedContentManager.LanguageCode lang)
	{
		if (card.CachedW == textW && card.CachedLang == lang) return;
		card.CachedW = textW;
		card.CachedLang = lang;
		card.ToneLines.Clear();
		List<string> wrapped = Hearth.WrapLines(card.ToneRaw, Math.Max(80, textW), 0.72f);
		for (int i = 0; i < wrapped.Count; i++) card.ToneLines.Add(wrapped[i]);
	}

	private static void RebuildPlaces(IReadOnlyList<OutingDestination> rows, List<PlaceCard> dest)
	{
		dest.Clear();
		foreach (var grp in rows.GroupBy(d => d.Location, StringComparer.OrdinalIgnoreCase)
			.Select(g => (Location: g.Key, Rows: g.ToList()))
			.OrderBy(g => OutingService.PlaceName(g.Location), StringComparer.Ordinal))
		{
			PlaceCard card = new PlaceCard
			{
				PlaceName = OutingService.PlaceName(grp.Location),
				CountText = Tr.Get("shell.outings.kinds", "{{n}} 种", ("n", grp.Rows.Sum(r => r.Count))),
				ToneRaw = string.Join(" · ", grp.Rows.SelectMany(r => r.Types).Distinct().Select(OutingAi.ToneName))
			};
			foreach ((int min, int max) in Merge(grp.Rows.Select(r => (r.TimeMin, r.TimeMax))))
			{
				card.Times.Add($"{OutingService.Clock(min)}-{OutingService.Clock(max)}");
			}
			dest.Add(card);
		}
	}

	/// <summary>重叠的时间段合并成一段。</summary>
	private static List<(int Min, int Max)> Merge(IEnumerable<(int Min, int Max)> windows)
	{
		List<(int Min, int Max)> merged = new List<(int, int)>();
		foreach ((int min, int max) in windows.OrderBy(w => w.Min).ThenBy(w => w.Max))
		{
			if (merged.Count > 0 && min <= merged[^1].Max)
			{
				merged[^1] = (merged[^1].Min, Math.Max(merged[^1].Max, max));
			}
			else
			{
				merged.Add((min, max));
			}
		}
		return merged;
	}
}
