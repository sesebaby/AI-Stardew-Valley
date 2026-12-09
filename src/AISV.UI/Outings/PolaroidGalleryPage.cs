using System;
using System.Collections.Generic;
using System.Reflection;
using AISV.Core.Romance;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Outings;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Outings;

/// <summary>
/// 拍立得回忆墙画廊页面（软木板网格 + 最多 36 张奶油相纸拍立得 + 农舍墙面 4 槽钉选开关 + 放大灯箱预览）。
/// 渲染路径严格零每帧堆分配，适配 1280x800 与多语言长文本截断。
/// </summary>
internal sealed class PolaroidGalleryPage : ShellPage, IDisposable
{
	private const int MinCardWidth = 216;
	private const int CardGap = 14;

	private static readonly Color CorkBase = new Color(198, 152, 102);
	private static readonly Color CorkDark = new Color(176, 130, 82);
	private static readonly Color CorkLight = new Color(214, 170, 118);
	private static readonly Color WellDark = new Color(40, 28, 22);

	private sealed class CardMeta
	{
		public PolaroidEntry Entry = null!;
		public string DateText = "";
		public string VenueText = "";
		public string CaptionText = "";
		public string PartnerName = "";
		public string SlotBadge = "";
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly List<CardMeta> _cards = new List<CardMeta>(PolaroidBook.MaxEntries);
	private readonly FormalDateService? _dates;

	private PolaroidArchiveData _archive = new PolaroidArchiveData();
	private PolaroidCapture? _fallbackCapture;
	private PolaroidEntry? _lightboxEntry;
	private int _pinnedCount;
	private Rectangle _view;

	public PolaroidGalleryPage(ShellContext ctx, FormalDateService? dates = null) : base(ctx)
	{
		_dates = dates ?? ResolveFormalDatesFromContext(ctx);
		Reload();
	}

	public override string Title => Tr.Get("date.gallery.title", "拍立得回忆墙");

	public override void Reload()
	{
		if (_dates != null)
		{
			_archive = _dates.GetArchive();
		}
		else if (Ctx.Store() is { } store)
		{
			_archive = store.Get(PolaroidBook.Path, PolaroidBook.Doc);
			PolaroidBook.Tidy(_archive);
		}
		else
		{
			_archive = new PolaroidArchiveData();
		}

		IReadOnlyList<PolaroidEntry> recent = PolaroidBook.GetRecent(_archive);
		_cards.Clear();
		_pinnedCount = 0;

		PolaroidEntry? refreshedLightbox = null;
		int limit = Math.Min(recent.Count, PolaroidBook.MaxEntries);
		for (int i = 0; i < limit; i++)
		{
			PolaroidEntry entry = recent[i];
			if (entry == null)
			{
				continue;
			}
			if (entry.PinnedSlot >= 0 && entry.PinnedSlot < PolaroidBook.MaxPinned)
			{
				_pinnedCount++;
			}
			if (_lightboxEntry != null && string.Equals(entry.Id, _lightboxEntry.Id, StringComparison.OrdinalIgnoreCase))
			{
				refreshedLightbox = entry;
			}
			string partner = !string.IsNullOrWhiteSpace(entry.NpcDisplay)
				? entry.NpcDisplay
				: Ctx.Display(entry.NpcName);
			string caption = string.IsNullOrWhiteSpace(entry.Caption)
				? FormalDateRules.DefaultVenueCaption(entry.Venue)
				: entry.Caption;
			string slotBadge = entry.PinnedSlot >= 0
				? Tr.Get("date.gallery.slotTag", "墙面 #{{slot}}", ("slot", entry.PinnedSlot + 1))
				: "";

			_cards.Add(new CardMeta
			{
				Entry = entry,
				DateText = ShellText.Date(entry.Day, entry.Season, entry.Year),
				VenueText = FormalDateRules.VenueTitle(entry.Venue),
				CaptionText = caption,
				PartnerName = partner,
				SlotBadge = slotBadge
			});
		}

		if (_lightboxEntry != null)
		{
			_lightboxEntry = refreshedLightbox;
		}
	}

	public override void Closed()
	{
		_fallbackCapture?.DisposeAll();
		_fallbackCapture = null;
	}

	public void Dispose() => Closed();

	public override bool StepBack()
	{
		if (_lightboxEntry == null)
		{
			return false;
		}
		_lightboxEntry = null;
		Game1.playSound("smallDeSelect");
		return true;
	}

	public override void Scroll(int direction)
	{
		if (_lightboxEntry == null)
		{
			_scroll.Wheel(direction);
		}
	}

	public override bool KeyPress(Keys key)
	{
		if (_lightboxEntry != null)
		{
			if (key == Keys.Escape)
			{
				_lightboxEntry = null;
				Game1.playSound("smallDeSelect");
				return true;
			}
			return true;
		}
		return _scroll.PageKeys(key, Math.Max(80, _view.Height - 80));
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		Rectangle header = new Rectangle(area.X, area.Y, area.Width, 64);
		string countText = Tr.Get("date.gallery.count", "{{n}}/{{max}} 张", ("n", _cards.Count), ("max", PolaroidBook.MaxEntries));
		Kit.Header(b, header, Title, countText, null, hits, null);

		string pinnedLabel = Tr.Get("date.gallery.pinnedPill", "已钉 {{pinned}}/{{max}}", ("pinned", _pinnedCount), ("max", PolaroidBook.MaxPinned));
		float pillScale = 0.78f;
		int fullPillW = (int)Hearth.Width(pinnedLabel, pillScale) + 28;
		int titleCountRight = header.X + 36 + (int)Hearth.Width(Title, 1.15f) + (countText.Length > 0 ? (int)Hearth.Width(countText, 0.75f) + 16 : 0);
		int widePillW = Math.Min(Math.Max(110, area.Width / 3), fullPillW);
		bool splitHeader = header.Width < 680 || header.Right - widePillW - 18 < titleCountRight + 12;

		Rectangle pinnedPill;
		int viewTop;
		if (splitHeader)
		{
			int pillW = Math.Min(Math.Max(96, area.Width - 28), fullPillW);
			pinnedPill = new Rectangle(header.Right - pillW - 14, header.Bottom + 6, pillW, 32);
			viewTop = pinnedPill.Bottom + 2;
		}
		else
		{
			pinnedPill = new Rectangle(header.Right - widePillW - 18, header.Y + 14, widePillW, 36);
			viewTop = header.Bottom;
		}
		Hearth.Bordered(b, pinnedPill, _pinnedCount >= PolaroidBook.MaxPinned ? Hearth.AmberPale : Hearth.Honey, Hearth.SlipEdge, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(pinnedLabel, pinnedPill.Width - 14, pillScale), pinnedPill, Hearth.Quill, pillScale);

		_view = new Rectangle(area.X, viewTop, area.Width, area.Bottom - viewTop);
		Rectangle boardRect = new Rectangle(_view.X + 12, _view.Y + 10, Math.Max(80, _view.Width - 24), Math.Max(80, _view.Height - 20));
		DrawCorkboard(b, boardRect);

		if (_cards.Count == 0)
		{
			Kit.Empty(b, boardRect,
				Tr.Get("date.gallery.empty", "相册里还没有拍立得照片。"),
				Tr.Get("date.gallery.emptyHint", "邀请心仪的村民进行一次正式约会，或在夜色下回应反向求婚，美好瞬间就会留在这里。"));
			return;
		}

		Rectangle gridView = Hearth.Inflate(boardRect, -8);
		Hearth.BeginClip(b, gridView);

		int availW = Math.Max(MinCardWidth, gridView.Width - 36);
		int cols = Math.Max(1, (availW + CardGap) / (MinCardWidth + CardGap));
		if (cols > 4)
		{
			cols = 4;
		}
		int cardW = Math.Max(180, (availW - CardGap * (cols - 1)) / cols);
		int photoH = Math.Max(112, (cardW - 22) * 224 / 320);
		int cardH = photoH + 110;

		int startX = gridView.X + (gridView.Width - 16 - (cols * cardW + (cols - 1) * CardGap)) / 2;
		int startY = gridView.Y + 12 - _scroll.Offset;

		for (int i = 0; i < _cards.Count; i++)
		{
			int col = i % cols;
			int row = i / cols;
			Rectangle cardRect = new Rectangle(startX + col * (cardW + CardGap), startY + row * (cardH + CardGap), cardW, cardH);
			if (cardRect.Bottom >= gridView.Y - 20 && cardRect.Y <= gridView.Bottom + 20)
			{
				DrawPolaroidCard(b, _cards[i], cardRect, photoH, gridView, hits);
			}
		}

		int rowsCount = (_cards.Count + cols - 1) / cols;
		int contentBottom = startY + rowsCount * (cardH + CardGap);
		Hearth.EndClip(b);
		_scroll.Finish(b, gridView, contentBottom, 12);

		if (_lightboxEntry != null)
		{
			DrawLightbox(b, area, hits);
		}
	}

	private void DrawCorkboard(SpriteBatch b, Rectangle r)
	{
		Hearth.Bordered(b, r, CorkBase, Hearth.SlipEdge, 10, 4);
		Rectangle inner = Hearth.Inflate(r, -6);
		Hearth.Bordered(b, inner, CorkBase, CorkDark, 6, 2);

		const int tile = 16;
		for (int y = inner.Y + 4; y + 4 < inner.Bottom; y += tile)
		{
			for (int x = inner.X + 4; x + 4 < inner.Right; x += tile)
			{
				int h = Hearth.Speckle(x / tile, y / tile);
				if ((h & 7) == 0)
				{
					Hearth.Fill(b, new Rectangle(x, y, 4, 4), (h & 16) == 0 ? CorkDark * 0.45f : CorkLight * 0.55f);
				}
			}
		}
	}

	private void DrawPolaroidCard(SpriteBatch b, CardMeta meta, Rectangle card, int photoH, Rectangle clip, Hits hits)
	{
		PolaroidEntry entry = meta.Entry;
		bool pinned = entry.PinnedSlot >= 0;
		bool hoverCard = _lightboxEntry == null && Hearth.Hover(card, clip);

		Hearth.Fill(b, new Rectangle(card.X + 3, card.Y + 4, card.Width, card.Height), Color.Black * 0.24f);
		Hearth.Bordered(b, card, Hearth.Slip, hoverCard ? Hearth.Amber : (pinned ? Hearth.SlipEdge : Hearth.Seam), 6, 3);

		// 顶部中央黄铜图钉
		int tackX = card.Center.X - 6;
		int tackY = card.Y - 3;
		Hearth.Fill(b, new Rectangle(tackX, tackY, 12, 10), pinned ? Hearth.SlipEdge : Hearth.Seam);
		Hearth.Fill(b, new Rectangle(tackX + 2, tackY + 2, 8, 6), pinned ? Hearth.Honey : Hearth.Slip);

		Rectangle well = new Rectangle(card.X + 11, card.Y + 13, card.Width - 22, photoH);
		DrawPhotoWell(b, entry, well);

		if (pinned && meta.SlotBadge.Length > 0)
		{
			int badgeW = Math.Min(well.Width - 10, (int)Hearth.Width(meta.SlotBadge, 0.65f) + 14);
			Rectangle slotRect = new Rectangle(well.X + 5, well.Y + 5, badgeW, 22);
			Hearth.Bordered(b, slotRect, Hearth.Honey, Hearth.Amber, 6, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(meta.SlotBadge, slotRect.Width - 8, 0.65f), slotRect, Hearth.Quill, 0.65f);
		}

		if (entry.IsProposal)
		{
			Rectangle heartRect = new Rectangle(well.Right - 22, well.Bottom - 20, 16, 14);
			Hearth.Fill(b, Hearth.Inflate(heartRect, 2), Hearth.Slip * 0.85f);
			Hearth.Heart(b, heartRect);
		}

		int textLeft = card.X + 12;
		int textW = card.Width - 24;
		string lineMeta = meta.DateText + " · " + meta.PartnerName;
		Hearth.Ink(b, Hearth.Truncate(lineMeta, textW, 0.68f), new Vector2(textLeft, well.Bottom + 6), Hearth.QuillSoft, 0.68f);
		Hearth.InkBold(b, Hearth.Truncate(meta.CaptionText, textW, 0.78f), new Vector2(textLeft, well.Bottom + 27), Hearth.Quill, 0.78f);

		Rectangle pinBtn = new Rectangle(card.X + 12, card.Bottom - 40, card.Width - 24, 32);
		string pinLabel = pinned
			? Tr.Get("date.gallery.unpinFromWall", "取下")
			: Tr.Get("date.gallery.pinToWall", "钉在农舍墙上");
		bool hoverBtn = _lightboxEntry == null && Hearth.Hover(pinBtn, clip);
		Hearth.PressPlate(b, pinBtn, pinLabel, primary: !pinned, hover: hoverBtn, scale: 0.72f);

		hits.Add(card, () => OpenLightbox(entry), clip);
		hits.Add(pinBtn, () => TogglePin(meta), clip);
	}

	private void DrawPhotoWell(SpriteBatch b, PolaroidEntry entry, Rectangle well)
	{
		Hearth.Fill(b, Hearth.Inflate(well, 1), Hearth.Seam);
		Hearth.Fill(b, well, WellDark);

		Texture2D? tex = ResolveTexture(entry);
		if (tex != null && !tex.IsDisposed && tex.Width > 0 && tex.Height > 0)
		{
			Rectangle src = AspectCropSource(tex.Width, tex.Height, well.Width / (float)Math.Max(1, well.Height));
			b.Draw(tex, well, src, Color.White);
			return;
		}

		(Color skyTop, Color skyBot, Color groundTop, Color accent) = VenueBackdropColors(entry.Venue);
		int skyH = (int)(well.Height * 0.58f);
		Hearth.Fill(b, new Rectangle(well.X, well.Y, well.Width, skyH), skyTop);
		Hearth.Fill(b, new Rectangle(well.X, well.Y + skyH / 2, well.Width, skyH - skyH / 2), skyBot);
		Hearth.Fill(b, new Rectangle(well.X, well.Y + skyH, well.Width, well.Height - skyH), groundTop);
		Hearth.Fill(b, new Rectangle(well.X + 8, well.Y + skyH - 4, Math.Max(8, well.Width - 16), 4), accent * 0.7f);

		int cameoSize = Math.Clamp(Math.Min(well.Width, well.Height) - 18, 40, 128);
		Rectangle cameoRect = new Rectangle(well.Center.X - cameoSize / 2, well.Center.Y - cameoSize / 2 + 4, cameoSize, cameoSize);
		Hearth.Cameo(b, cameoRect, ShellText.Npc(entry.NpcName), string.IsNullOrWhiteSpace(entry.NpcDisplay) ? "?" : entry.NpcDisplay[..1]);
	}

	private void DrawLightbox(SpriteBatch b, Rectangle area, Hits hits)
	{
		PolaroidEntry? entry = _lightboxEntry;
		if (entry == null)
		{
			return;
		}

		b.Draw(Game1.fadeToBlackRect, area, Color.Black * 0.62f);
		hits.Add(area, () =>
		{
			_lightboxEntry = null;
			Game1.playSound("smallDeSelect");
		});

		int cardW = Math.Min(480, Math.Max(300, area.Width - 64));
		int wellH = Math.Min(290, Math.Max(150, (cardW - 36) * 224 / 320));
		int cardH = Math.Min(area.Height - 40, wellH + 148);
		if (wellH + 148 > cardH)
		{
			wellH = Math.Max(120, cardH - 148);
		}
		Rectangle card = new Rectangle(area.Center.X - cardW / 2, area.Center.Y - cardH / 2, cardW, cardH);
		hits.Add(card, () => { });

		Hearth.Fill(b, new Rectangle(card.X + 5, card.Y + 6, card.Width, card.Height), Color.Black * 0.35f);
		Hearth.Bordered(b, card, Hearth.Slip, Hearth.SlipEdge, 8, 4);

		Rectangle well = new Rectangle(card.X + 18, card.Y + 18, card.Width - 36, wellH);
		DrawPhotoWell(b, entry, well);

		string partner = !string.IsNullOrWhiteSpace(entry.NpcDisplay) ? entry.NpcDisplay : Ctx.Display(entry.NpcName);
		string metaLine = ShellText.Date(entry.Day, entry.Season, entry.Year) + " · " + FormalDateRules.VenueTitle(entry.Venue) + " · " + partner;
		string caption = string.IsNullOrWhiteSpace(entry.Caption) ? FormalDateRules.DefaultVenueCaption(entry.Venue) : entry.Caption;

		int textW = card.Width - 36;
		Hearth.Ink(b, Hearth.Truncate(metaLine, textW, 0.76f), new Vector2(card.X + 18, well.Bottom + 10), Hearth.QuillSoft, 0.76f);
		Hearth.InkBold(b, Hearth.Truncate(caption, textW, 0.96f), new Vector2(card.X + 18, well.Bottom + 36), Hearth.Quill, 0.96f);

		if (entry.IsProposal)
		{
			string propTag = Hearth.Truncate(Tr.Get("date.gallery.proposalTag", "求婚留念"), Math.Max(40, well.Width - 24), 0.7f);
			int tagW = Hearth.TagWidth(propTag, 0.7f);
			Hearth.Tag(b, new Vector2(well.Right - tagW - 8, well.Y + 8), propTag, Hearth.RosePale, Hearth.Berry, 0.7f);
		}

		bool pinned = entry.PinnedSlot >= 0;
		int btnGap = 12;
		int btnW = (textW - btnGap) / 2;
		int btnY = card.Bottom - 54;
		Rectangle pinBtn = new Rectangle(card.X + 18, btnY, btnW, 40);
		Rectangle closeBtn = new Rectangle(pinBtn.Right + btnGap, btnY, textW - btnW - btnGap, 40);

		string pinLabel = pinned ? Tr.Get("date.gallery.unpinFromWall", "取下") : Tr.Get("date.gallery.pinToWall", "钉在农舍墙上");
		Hearth.PressPlate(b, pinBtn, pinLabel, primary: !pinned, hover: Hearth.Hover(pinBtn), scale: 0.8f);
		Hearth.PressPlate(b, closeBtn, Tr.Get("date.gallery.closeLightbox", "关闭"), primary: false, hover: Hearth.Hover(closeBtn), scale: 0.8f);

		CardMeta? matched = null;
		for (int i = 0; i < _cards.Count; i++)
		{
			if (string.Equals(_cards[i].Entry.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
			{
				matched = _cards[i];
				break;
			}
		}

		hits.Add(pinBtn, () =>
		{
			if (matched != null)
			{
				TogglePin(matched);
			}
		});
		hits.Add(closeBtn, () =>
		{
			_lightboxEntry = null;
			Game1.playSound("smallDeSelect");
		});
	}

	private void OpenLightbox(PolaroidEntry entry)
	{
		_lightboxEntry = entry;
		Game1.playSound("bigSelect");
	}

	private void TogglePin(CardMeta meta)
	{
		bool nowPinned;
		if (_dates != null)
		{
			nowPinned = _dates.TogglePin(meta.Entry.Id);
		}
		else
		{
			nowPinned = PolaroidBook.TogglePin(_archive, meta.Entry.Id);
			Ctx.Store()?.MarkDirty(PolaroidBook.Path);
		}
		Reload();
		Game1.playSound(nowPinned ? "smallSelect" : "smallDeSelect");
		Host?.Notice(nowPinned
			? Tr.Get("date.gallery.pinnedNotice", "已将《{{caption}}》钉在农舍回忆墙上。", ("caption", meta.CaptionText))
			: Tr.Get("date.gallery.unpinnedNotice", "已将《{{caption}}》从农舍墙面取下。", ("caption", meta.CaptionText)));
	}

	private Texture2D? ResolveTexture(PolaroidEntry entry)
	{
		if (_dates != null)
		{
			return _dates.GetTexture(entry);
		}
		if (string.IsNullOrWhiteSpace(entry.FileName) || string.IsNullOrWhiteSpace(Ctx.ModFolder))
		{
			return null;
		}
		_fallbackCapture ??= new PolaroidCapture(Ctx.ModFolder, Ctx.Log);
		return _fallbackCapture.GetTexture(entry.FileName);
	}

	private static FormalDateService? ResolveFormalDatesFromContext(ShellContext ctx)
	{
		PropertyInfo? prop = typeof(ShellContext).GetProperty("FormalDates", BindingFlags.Instance | BindingFlags.Public);
		return prop?.GetValue(ctx) as FormalDateService;
	}

	private static Rectangle AspectCropSource(int texW, int texH, float targetAspect)
	{
		if (texW <= 0 || texH <= 0 || targetAspect <= 0f)
		{
			return new Rectangle(0, 0, Math.Max(1, texW), Math.Max(1, texH));
		}
		float texAspect = texW / (float)texH;
		if (texAspect > targetAspect)
		{
			int cropW = Math.Max(1, (int)MathF.Round(texH * targetAspect));
			return new Rectangle((texW - cropW) / 2, 0, cropW, texH);
		}
		int cropH = Math.Max(1, (int)MathF.Round(texW / targetAspect));
		return new Rectangle(0, (texH - cropH) / 2, texW, cropH);
	}

	private static (Color SkyTop, Color SkyBot, Color GroundTop, Color Accent) VenueBackdropColors(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => (new Color(74, 41, 29), new Color(138, 76, 44), new Color(46, 112, 68), new Color(255, 206, 120)),
		FormalVenueId.BeachSunset => (new Color(122, 74, 134), new Color(244, 146, 98), new Color(48, 108, 168), new Color(255, 224, 142)),
		FormalVenueId.WoodsPicnic => (new Color(44, 96, 62), new Color(118, 174, 96), new Color(72, 136, 64), new Color(246, 236, 168)),
		FormalVenueId.RainyMuseum => (new Color(68, 84, 108), new Color(116, 138, 164), new Color(144, 102, 64), new Color(238, 212, 148)),
		FormalVenueId.IslandGetaway => (new Color(52, 168, 214), new Color(152, 224, 236), new Color(36, 148, 172), new Color(255, 236, 160)),
		_ => (new Color(122, 74, 134), new Color(244, 146, 98), new Color(48, 108, 168), new Color(255, 224, 142))
	};
}
