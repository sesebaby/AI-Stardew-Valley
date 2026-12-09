using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Social;
using AISV.Core.Social.Gossip;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Core.World.Market;
using AISV.Game.Store;
using AISV.Game.World;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>手机和电脑的桌面：手机为三层精简主屏，农场电脑为三栏分析工作台，关掉精简开关时回到传统平铺桌面。</summary>
internal sealed class DeskPage : ShellPage
{
	private sealed record EntryTile(ShellEntrySpec Spec, string Label, PixelArt Icon, Color Tint);

	private const int Tile = 72;

	private const int CellW = 108;

	private const int CellH = 118;

	private const int DeskFocusBase = 95000;

	private static readonly string[] SkinOrder = { "cottage", "forest", "starry" };
	private static readonly string[] TileFocusNames = BuildFocusNames("desk_tile_", 48);
	private static readonly string[] ClassicFocusNames = BuildFocusNames("desk_classic_", 64);

	private readonly Func<List<(string Label, PixelArt Icon, Color Tint, Action Open)>> _sections;
	private readonly Scroller _scroll = new Scroller();
	private readonly List<EntryTile> _primaryTiles = new List<EntryTile>(8);
	private readonly List<EntryTile> _townTiles = new List<EntryTile>(24);
	private readonly List<EntryTile> _utilTiles = new List<EntryTile>(16);
	private readonly List<ClickableComponent> _focusTargets = new List<ClickableComponent>(32);
	private readonly List<ClickableComponent> _focusPool = new List<ClickableComponent>(64);
	private int _focusPoolCursor;
	private int _classicFocusSeq;
	private readonly List<string> _card1Lines = new List<string>(5);
	private readonly List<string> _card2Lines = new List<string>(5);
	private readonly List<string> _card3Lines = new List<string>(5);
	private readonly List<MarketRow> _topGainers = new List<MarketRow>(3);
	private readonly Dictionary<(string Label, int MaxW, LocalizedContentManager.LanguageCode Lang), (string Line1, string? Line2)> _tileLabelCache = new(32);

	private AppsPage? _apps;
	private Dictionary<string, AppsPage.App>? _appById;
	private Rectangle _view;
	private ShellMenu.Device _device = ShellMenu.Device.Window;
	private ShellFolder? _openFolder;
	private ShellFolder _computerFolder = ShellFolder.Primary;
	private int _entrySig = int.MinValue;
	private LocalizedContentManager.LanguageCode _entryLang = (LocalizedContentManager.LanguageCode)(-1);
	private DateTime _wbAt = DateTime.MinValue;
	private int _wbDay = -1, _wbGold = -1, _wbStrong = -1, _wbColW = -1;
	private LocalizedContentManager.LanguageCode _wbLang = (LocalizedContentManager.LanguageCode)(-1);
	private string _card1Title = "", _card1Alert = "", _card2Title = "", _card3Title = "", _card3Unread = "";
	private bool _card3HasUnread;

	public DeskPage(ShellContext ctx, Func<List<(string, PixelArt, Color, Action)>> sections) : base(ctx)
	{
		_sections = sections;
	}

	internal void SetDevice(ShellMenu.Device device) => _device = device;

	private bool IsPhone => _device == ShellMenu.Device.Phone || (_device == ShellMenu.Device.Window && _view.Width < 760);

	public override string Title => _openFolder switch
	{
		ShellFolder.TownLife => Tr.Get("shell.folder.townLife", "镇上生活"),
		ShellFolder.UtilityBox => Tr.Get("shell.folder.utilityBox", "实用工具箱"),
		_ => Tr.Get("desk.start", "主屏")
	};

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool StepBack()
	{
		if (_openFolder == null)
		{
			return false;
		}
		_openFolder = null;
		_scroll.Reset();
		Game1.playSound("shwip");
		return true;
	}

	public override bool KeyPress(Keys key)
	{
		if (key == Keys.Back && StepBack())
		{
			return true;
		}
		return _scroll.PageKeys(key, _view.Height - 80);
	}

	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;

	public override void Reload()
	{
		EnsureEntries(Ctx.Config());
		_wbAt = DateTime.MinValue;
	}

	private AppsPage Apps
	{
		get
		{
			_apps ??= new AppsPage(Ctx);
			_apps.Host = Host;
			return _apps;
		}
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		_focusTargets.Clear();
		_focusPoolCursor = 0;
		_classicFocusSeq = 0;
		ModConfig config = Ctx.Config();
		EnsureEntries(config);
		if (!config.CompactShell)
		{
			_openFolder = null;
			DrawClassic(b, area, hits, config);
			return;
		}
		if (IsPhone)
		{
			DrawPhoneCompact(b, area, hits, config);
		}
		else
		{
			_openFolder = null;
			DrawComputerWorkbench(b, area, hits, config);
		}
	}

	private void DrawClassic(SpriteBatch b, Rectangle area, Hits hits, ModConfig config)
	{
		Hearth.BeginClip(b, area);
		int x = area.X + 16, w = area.Width - 44;
		int y = DrawClock(b, x, area.Y + 14 - _scroll.Offset, w);
		y = Row(b, hits, Tr.Get("desk.town", "小镇"), _sections(), x, y, w);
		List<(string, PixelArt, Color, Action)> apps = Apps.All
			.Where(a => !AppShelf.IsHidden(config, a.Id) && (config.CustomNpcStudioOn || !string.Equals(a.Id, "studio", StringComparison.OrdinalIgnoreCase)))
			.Select(a => (a.Name, a.Icon, a.Tint, a.Open)).ToList();
		y = Row(b, hits, Tr.Get("shell.tab.apps", "应用"), apps, x, y, w);
		List<(string, PixelArt, Color, Action)> own = new List<(string, PixelArt, Color, Action)> { (Tr.Get("desk.look", "个性化"), DeskIcons.Look, Hearth.RosePale, () => Host.Push(new DeskLookPage(Ctx))) };
		y = Row(b, hits, Tr.Get("desk.system", "这台机器"), own, x, y, w);
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 8);
	}

	private void DrawPhoneCompact(SpriteBatch b, Rectangle area, Hits hits, ModConfig config)
	{
		Hearth.BeginClip(b, area);
		int pad = 12;
		int x = area.X + pad;
		int w = area.Width - pad * 2;
		int y = area.Y + 10 - _scroll.Offset;

		if (_openFolder != null)
		{
			ShellFolder folder = _openFolder.Value;
			List<EntryTile> items = folder == ShellFolder.TownLife ? _townTiles : _utilTiles;
			y = DrawPhoneFolderHeader(b, hits, folder, items.Count, x, y, w);
			y = DrawTileGrid(b, hits, items, x, y, w, cols: w >= 420 ? 3 : 2, cellH: 108, tileSize: 64, showBadges: false, centerLastRow: true, focusBaseId: DeskFocusBase + 100);
			Hearth.EndClip(b);
			_scroll.Finish(b, area, y + 10);
			return;
		}

		y = DrawPhoneHeader(b, hits, config, x, y, w);
		y += 10;

		string primaryHeader = Tr.Get("shell.folder.primary", "核心高频");
		Vector2 primaryPos = new Vector2(x + 4, y);
		Hearth.Ink(b, primaryHeader, primaryPos + new Vector2(2, 2), Color.Black * 0.72f, 0.78f);
		Hearth.Ink(b, primaryHeader, primaryPos, Color.White, 0.78f);
		y += 28;
		bool compact4x2 = w >= 440 && _primaryTiles.Count >= 7;
		int cols = compact4x2 ? 4 : (w >= 360 ? 3 : 2);
		int cellH = compact4x2 ? 96 : 108;
		int tileSize = compact4x2 ? 56 : 64;
		int? fixedGap = compact4x2 ? 12 : null;
		y = DrawTileGrid(b, hits, _primaryTiles, x, y, w, cols, cellH, tileSize, showBadges: true, fixedGap: fixedGap, centerLastRow: true, focusBaseId: DeskFocusBase + 100);
		y += 4;

		string foldersHeader = Tr.Get("desk.folders", "全部频道与工具");
		Vector2 foldersPos = new Vector2(x + 4, y);
		Hearth.Ink(b, foldersHeader, foldersPos + new Vector2(2, 2), Color.Black * 0.72f, 0.78f);
		Hearth.Ink(b, foldersHeader, foldersPos, Color.White, 0.78f);
		y += 28;
		y = DrawFolderCard(b, hits, ShellFolder.TownLife, DeskIcons.Village, Hearth.LeafPale,
			Tr.Get("shell.folder.townLife", "镇上生活"),
			Tr.Get("desk.folder.townSub", "鹈鹕图 · 心情 · 八卦 · 市场 · 出游"),
			_townTiles.Count, x, y, w);
		y += 8;
		y = DrawFolderCard(b, hits, ShellFolder.UtilityBox, AppIcons.Todo, Hearth.AmberPale,
			Tr.Get("shell.folder.utilityBox", "实用工具箱"),
			Tr.Get("desk.folder.utilSub", "日程 · 星座 · 完美度 · 待办 · 设置"),
			_utilTiles.Count, x, y, w);
		y += 12;

		int btnGap = 10;
		int btnW = (w - btnGap) / 2;
		Rectangle manageBtn = new Rectangle(x, y, btnW, 42);
		Rectangle lookBtn = new Rectangle(manageBtn.Right + btnGap, y, btnW, 42);
		Hearth.PressPlate(b, manageBtn, Tr.Get("apps.manage", "管理应用"), hover: Hearth.Hover(manageBtn, _view), scale: 0.76f);
		Hearth.PressPlate(b, lookBtn, Tr.Get("desk.look", "个性化"), hover: Hearth.Hover(lookBtn, _view), scale: 0.76f);
		hits.Add(manageBtn, () => Host.Push(new AppShelfPage(Ctx)), _view);
		hits.Add(lookBtn, () => Host.Push(new DeskLookPage(Ctx)), _view);
		AddFocus(DeskFocusBase + 210, manageBtn, "desk_manage");
		AddFocus(DeskFocusBase + 211, lookBtn, "desk_look");
		y += 50;

		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 6);
	}

	private int DrawPhoneHeader(SpriteBatch b, Hits hits, ModConfig config, int x, int y, int w)
	{
		Rectangle card = new Rectangle(x, y, w, 90);
		Color cardBg = Color.Lerp(Hearth.Bark, Color.Black, 0.45f) * 0.76f;
		Hearth.Bordered(b, card, cardBg, Hearth.AccentSilver * 0.4f, 12, 2);

		string time = Game1.getTimeOfDayString(Game1.timeOfDay);
		Hearth.InkBold(b, time, new Vector2(card.X + 14, card.Y + 10), Hearth.FrameInk, 1.05f);

		string skinLabel = Tr.Get("desk.btn.skin", "换肤");
		string immLabel = Tr.Get("desk.btn.immersion", "沉浸");
		int skinW = Math.Max(68, (int)Hearth.Width(skinLabel, 0.7f) + 22);
		int immW = Math.Max(68, (int)Hearth.Width(immLabel, 0.7f) + 22);
		Rectangle skinBtn = new Rectangle(card.Right - 10 - skinW, card.Y + 8, skinW, 34);
		Rectangle immBtn = new Rectangle(skinBtn.X - 8 - immW, card.Y + 8, immW, 34);
		Hearth.PressPlate(b, immBtn, immLabel, primary: config.ImmersionMode, hover: Hearth.Hover(immBtn, _view), scale: 0.7f);
		Hearth.PressPlate(b, skinBtn, skinLabel, hover: Hearth.Hover(skinBtn, _view), scale: 0.7f);
		hits.Add(immBtn, ToggleImmersionAction, _view);
		hits.Add(skinBtn, CycleSkinAction, _view);
		AddFocus(DeskFocusBase + 1, immBtn, "desk_immersion");
		AddFocus(DeskFocusBase + 2, skinBtn, "desk_skin");

		int strong = GetStrongUnreadCount();
		string badgeText = strong > 0
			? Tr.Get("desk.strongUnread", "强提醒 {{count}}", ("count", strong))
			: Tr.Get("desk.strongClear", "无未读");
		int badgeW = (int)Hearth.Width(badgeText, 0.68f) + 18;
		Rectangle badgeRect = new Rectangle(card.Right - 10 - badgeW, card.Y + 48, badgeW, 32);
		Color badgeFill = strong > 0 ? Hearth.Berry : Hearth.Card * 0.2f;
		Color badgeInk = strong > 0 ? Color.White : Hearth.FrameInk * 0.85f;
		Hearth.FillRounded(b, badgeRect, badgeFill, 8);
		Hearth.InkMiddle(b, badgeText, badgeRect, badgeInk, 0.68f);
		if (strong > 0)
		{
			hits.Add(badgeRect, OpenFirstUnreadTarget, _view);
			AddFocus(DeskFocusBase + 3, badgeRect, "desk_unread");
		}

		string dateOnly = ShellText.Clean(Utility.getDateString());
		string dateWithWeather = dateOnly + " · " + ShellText.Weather();
		int dateMaxW = Math.Max(80, badgeRect.X - card.X - 24);
		string dateShown = Hearth.Width(dateWithWeather, 0.72f) <= dateMaxW
			? dateWithWeather
			: Hearth.Truncate(dateOnly, dateMaxW, 0.72f);
		Hearth.Ink(b, dateShown, new Vector2(card.X + 14, card.Y + 52), Hearth.Honey, 0.72f);
		return card.Bottom;
	}

	private int DrawPhoneFolderHeader(SpriteBatch b, Hits hits, ShellFolder folder, int count, int x, int y, int w)
	{
		Rectangle bar = new Rectangle(x, y, w, 50);
		Hearth.FillRounded(b, bar, Color.Lerp(Hearth.Bark, Color.Black, 0.42f) * 0.74f, 10);
		string backLabel = "‹ " + Tr.Get("desk.backHome", "返回主页");
		int bw = Math.Max(104, (int)Hearth.Width(backLabel, 0.74f) + 26);
		Rectangle backBtn = new Rectangle(bar.X + 8, bar.Y + 7, bw, 36);
		Hearth.PressPlate(b, backBtn, backLabel, hover: Hearth.Hover(backBtn, _view), scale: 0.74f);
		hits.Add(backBtn, () => StepBack(), _view);
		AddFocus(DeskFocusBase + 5, backBtn, "desk_folder_back");

		string title = folder == ShellFolder.TownLife
			? Tr.Get("shell.folder.townLife", "镇上生活")
			: Tr.Get("shell.folder.utilityBox", "实用工具箱");
		string countText = Tr.Get("desk.folderCount", "{{count}} 项", ("count", count));
		int cw = (int)Hearth.Width(countText, 0.68f) + 18;
		Rectangle pill = new Rectangle(bar.Right - 10 - cw, bar.Y + 9, cw, 32);
		Hearth.FillRounded(b, pill, Hearth.Card * 0.22f, 8);
		Hearth.InkMiddle(b, countText, pill, Hearth.Honey, 0.68f);

		int titleX = backBtn.Right + 12;
		int titleMaxW = Math.Max(60, pill.X - titleX - 8);
		Hearth.InkBold(b, Hearth.Truncate(title, titleMaxW, 0.88f), new Vector2(titleX, bar.Y + 12), Hearth.FrameInk, 0.88f);
		return bar.Bottom + 12;
	}

	private int DrawFolderCard(SpriteBatch b, Hits hits, ShellFolder folder, PixelArt icon, Color tint, string title, string sub, int count, int x, int y, int w)
	{
		Rectangle card = new Rectangle(x, y, w, 72);
		bool hover = Hearth.Hover(card, _view);
		if (hover)
		{
			card.Y -= 2;
		}
		Hearth.CardSlip(b, card, hover);
		Rectangle well = new Rectangle(card.X + 12, card.Center.Y - 24, 48, 48);
		Hearth.Bordered(b, well, tint, Hearth.Bark, 8, 3);
		icon.Draw(b, well.Center.X - 16, well.Center.Y - 16, 2);

		string pillText = Tr.Get("desk.folderCount", "{{count}} 项", ("count", count));
		int pw = (int)Hearth.Width(pillText, 0.7f) + 18;
		Rectangle pill = new Rectangle(card.Right - 36 - pw, card.Center.Y - 16, pw, 32);
		Hearth.FillRounded(b, pill, Hearth.HeaderTint, 8);
		Hearth.InkMiddle(b, pillText, pill, Hearth.Quill, 0.7f);
		Hearth.Chevron(b, new Vector2(card.Right - 18, card.Center.Y), left: false, hover ? Hearth.LeafDeep : Hearth.QuillSoft);

		int tx = well.Right + 14;
		int maxW = Math.Max(80, pill.X - tx - 10);
		Hearth.InkBold(b, Hearth.Truncate(title, maxW, 0.9f), new Vector2(tx, card.Y + 12), Hearth.Quill, 0.9f);
		Hearth.Ink(b, Hearth.Truncate(sub, maxW, 0.68f), new Vector2(tx, card.Y + 42), Hearth.QuillSoft, 0.68f);

		hits.Add(card, () =>
		{
			Game1.playSound("smallSelect");
			_openFolder = folder;
			_scroll.Reset();
		}, _view);
		AddFocus(DeskFocusBase + (folder == ShellFolder.TownLife ? 200 : 201), card, folder == ShellFolder.TownLife ? "desk_folder_town" : "desk_folder_util");
		return card.Bottom;
	}

	private void DrawComputerWorkbench(SpriteBatch b, Rectangle area, Hits hits, ModConfig config)
	{
		Hearth.BeginClip(b, area);
		int x = area.X + 18;
		int w = area.Width - 46;
		int y = area.Y + 12 - _scroll.Offset;

		y = DrawWorkbenchHeader(b, hits, config, x, y, w);
		y += 12;

		const int colGap = 14;
		int colW = Math.Max(220, (w - colGap * 2) / 3);
		EnsureWorkbenchCache(colW - 28);
		const int cardH = 260;
		Rectangle c1 = new Rectangle(x, y, colW, cardH);
		Rectangle c2 = new Rectangle(c1.Right + colGap, y, colW, cardH);
		Rectangle c3 = new Rectangle(c2.Right + colGap, y, w - colW * 2 - colGap * 2, cardH);

		DrawFinanceCard(b, hits, c1);
		DrawMarketCard(b, hits, c2);
		DrawTownPulseCard(b, hits, c3);
		y += cardH + 14;

		y = DrawComputerLauncherBar(b, hits, x, y, w);
		y += 10;

		List<EntryTile> activeTiles = _computerFolder switch
		{
			ShellFolder.TownLife => _townTiles,
			ShellFolder.UtilityBox => _utilTiles,
			_ => _primaryTiles
		};
		int cols = _computerFolder == ShellFolder.Primary
			? (activeTiles.Count >= 7 ? 4 : Math.Clamp(w / 140, 3, 6))
			: Math.Max(4, w / 128);
		y = DrawTileGrid(b, hits, activeTiles, x, y, w, cols, cellH: 108, tileSize: 64, showBadges: _computerFolder == ShellFolder.Primary, centerLastRow: _computerFolder == ShellFolder.Primary, focusBaseId: DeskFocusBase + 100);

		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 8);
	}

	private int DrawWorkbenchHeader(SpriteBatch b, Hits hits, ModConfig config, int x, int y, int w)
	{
		Rectangle bar = new Rectangle(x, y, w, 68);
		Color barBg = Color.Lerp(Hearth.Wood, Color.Black, 0.45f) * 0.84f;
		Hearth.Bordered(b, bar, barBg, Hearth.AccentSilver * 0.42f, 12, 2);
		FrameDecor.SeasonCrop(b, bar.X + 14, bar.Y + 10, 48);

		string exportLabel = Tr.Get("desk.exportReport", "导出农庄报告 .md");
		string skinLabel = Tr.Get("desk.btn.skin", "换肤");
		string immLabel = Tr.Get("desk.btn.immersion", "沉浸");
		int ew = Math.Max(164, (int)Hearth.Width(exportLabel, 0.76f) + 28);
		int sw = Math.Max(72, (int)Hearth.Width(skinLabel, 0.72f) + 22);
		int iw = Math.Max(72, (int)Hearth.Width(immLabel, 0.72f) + 22);

		Rectangle exportBtn = new Rectangle(bar.Right - 14 - ew, bar.Y + 14, ew, 40);
		Rectangle skinBtn = new Rectangle(exportBtn.X - 8 - sw, bar.Y + 14, sw, 40);
		Rectangle immBtn = new Rectangle(skinBtn.X - 8 - iw, bar.Y + 14, iw, 40);

		Hearth.PressPlate(b, immBtn, immLabel, primary: config.ImmersionMode, hover: Hearth.Hover(immBtn, _view), scale: 0.72f);
		Hearth.PressPlate(b, skinBtn, skinLabel, hover: Hearth.Hover(skinBtn, _view), scale: 0.72f);
		Hearth.PressPlate(b, exportBtn, exportLabel, primary: true, hover: Hearth.Hover(exportBtn, _view), scale: 0.76f);

		hits.Add(immBtn, ToggleImmersionAction, _view);
		hits.Add(skinBtn, CycleSkinAction, _view);
		hits.Add(exportBtn, ExportReportAction, _view);
		AddFocus(DeskFocusBase + 1, immBtn, "desk_immersion");
		AddFocus(DeskFocusBase + 2, skinBtn, "desk_skin");
		AddFocus(DeskFocusBase + 3, exportBtn, "desk_export");

		int tx = bar.X + 74;
		int maxW = Math.Max(140, immBtn.X - tx - 14);
		Hearth.InkBold(b, Hearth.Truncate(Tr.Get("desk.workbench.title", "农场电脑工作台"), maxW, 1.0f), new Vector2(tx, bar.Y + 8), Hearth.FrameInk, 1.0f);
		string sub = Game1.getTimeOfDayString(Game1.timeOfDay) + " · " + ShellText.Clean(Utility.getDateString()) + " · " + ShellText.Weather();
		Hearth.Ink(b, Hearth.Truncate(sub, maxW, 0.74f), new Vector2(tx, bar.Y + 39), Hearth.Honey, 0.74f);
		return bar.Bottom;
	}

	private void DrawFinanceCard(SpriteBatch b, Hits hits, Rectangle card)
	{
		DrawCardShell(b, card, _card1Title, Hearth.HeaderTint);
		int y = card.Y + 46;
		int lh = Hearth.LineHeight(0.72f);
		if (_card1Alert.Length > 0)
		{
			Rectangle pill = new Rectangle(card.X + 14, y, card.Width - 28, 32);
			Hearth.FillRounded(b, pill, Hearth.AmberPale, 6);
			int pillTextY = pill.Y + Math.Max(2, (pill.Height - Hearth.LineHeight(0.7f)) / 2 + 1);
			Hearth.Ink(b, Hearth.Truncate(_card1Alert, pill.Width - 16, 0.7f), new Vector2(pill.X + 8, pillTextY), Hearth.Ember, 0.7f);
			y += 38;
		}
		for (int i = 0; i < _card1Lines.Count && y + lh <= card.Bottom - 50; i++)
		{
			Hearth.Ink(b, _card1Lines[i], new Vector2(card.X + 14, y), i == 0 ? Hearth.Quill : Hearth.QuillSoft, 0.72f);
			y += lh;
		}
		Rectangle btn = new Rectangle(card.X + 14, card.Bottom - 46, card.Width - 28, 36);
		Hearth.PressPlate(b, btn, Tr.Get("desk.btn.enterMart", "进入小超市"), primary: true, hover: Hearth.Hover(btn, _view), scale: 0.74f);
		hits.Add(btn, () => { Game1.playSound("smallSelect"); OpenById("mart"); }, _view);
		AddFocus(DeskFocusBase + 20, btn, "desk_enter_mart");
	}

	private void DrawMarketCard(SpriteBatch b, Hits hits, Rectangle card)
	{
		DrawCardShell(b, card, _card2Title, Hearth.LeafPale);
		int y = card.Y + 46;
		int lh = Hearth.LineHeight(0.72f);
		for (int i = 0; i < _card2Lines.Count && y + lh <= card.Bottom - 50; i++)
		{
			Color ink = i == 1 && _topGainers.Count > 0 ? Hearth.Ember : Hearth.QuillSoft;
			Hearth.Ink(b, _card2Lines[i], new Vector2(card.X + 14, y), ink, 0.72f);
			y += lh;
		}
		Rectangle btn = new Rectangle(card.X + 14, card.Bottom - 46, card.Width - 28, 36);
		Hearth.PressPlate(b, btn, Tr.Get("desk.btn.openMarket", "打开行情"), hover: Hearth.Hover(btn, _view), scale: 0.74f);
		hits.Add(btn, () => { Game1.playSound("smallSelect"); Host.Open(ShellMenu.Tab.World, world: ShellMenu.WorldTab.Market); }, _view);
		AddFocus(DeskFocusBase + 21, btn, "desk_open_market");
	}

	private void DrawTownPulseCard(SpriteBatch b, Hits hits, Rectangle card)
	{
		DrawCardShell(b, card, _card3Title, Hearth.RosePale);
		int y = card.Y + 46;
		int lh = Hearth.LineHeight(0.72f);
		Rectangle unreadPill = new Rectangle(card.X + 14, y, card.Width - 28, 32);
		Hearth.FillRounded(b, unreadPill, _card3HasUnread ? Hearth.RosePale : Hearth.ParchmentDeep * 0.65f, 6);
		int pillTextY = unreadPill.Y + Math.Max(2, (unreadPill.Height - Hearth.LineHeight(0.7f)) / 2 + 1);
		Hearth.Ink(b, Hearth.Truncate(_card3Unread, unreadPill.Width - 16, 0.7f), new Vector2(unreadPill.X + 8, pillTextY), _card3HasUnread ? Hearth.Berry : Hearth.QuillSoft, 0.7f);
		y += 38;
		for (int i = 0; i < _card3Lines.Count && y + lh <= card.Bottom - 50; i++)
		{
			Hearth.Ink(b, _card3Lines[i], new Vector2(card.X + 14, y), Hearth.QuillSoft, 0.72f);
			y += lh;
		}
		int gap = 8, bw = (card.Width - 28 - gap) / 2;
		Rectangle gossipBtn = new Rectangle(card.X + 14, card.Bottom - 46, bw, 36);
		Rectangle newsBtn = new Rectangle(gossipBtn.Right + gap, card.Bottom - 46, card.Width - 28 - bw - gap, 36);
		Hearth.PressPlate(b, gossipBtn, Tr.Get("desk.btn.gossip", "八卦树"), hover: Hearth.Hover(gossipBtn, _view), scale: 0.72f);
		Hearth.PressPlate(b, newsBtn, Tr.Get("desk.btn.news", "周报"), hover: Hearth.Hover(newsBtn, _view), scale: 0.72f);
		hits.Add(gossipBtn, () => { Game1.playSound("smallSelect"); OpenById("gossip"); }, _view);
		hits.Add(newsBtn, () => { Game1.playSound("smallSelect"); Host.Open(ShellMenu.Tab.World, world: ShellMenu.WorldTab.News); }, _view);
		AddFocus(DeskFocusBase + 22, gossipBtn, "desk_gossip");
		AddFocus(DeskFocusBase + 23, newsBtn, "desk_news");
	}

	private static void DrawCardShell(SpriteBatch b, Rectangle card, string title, Color stripe)
	{
		Hearth.CardSlip(b, card);
		Rectangle head = new Rectangle(card.X + 4, card.Y + 4, card.Width - 8, 36);
		Hearth.Fill(b, head, stripe);
		Hearth.HLine(b, head.X, head.Bottom, head.Width, Hearth.Seam);
		Hearth.InkBold(b, Hearth.Truncate(title, head.Width - 20, 0.82f), new Vector2(head.X + 10, head.Y + 7), Hearth.Quill, 0.82f);
	}

	private int DrawComputerLauncherBar(SpriteBatch b, Hits hits, int x, int y, int w)
	{
		string coreLabel = Tr.Get("desk.tab.primary", "核心常用 ({{n}})", ("n", _primaryTiles.Count));
		string townLabel = Tr.Get("desk.tab.town", "镇上生活 ({{n}})", ("n", _townTiles.Count));
		string utilLabel = Tr.Get("desk.tab.util", "实用工具箱 ({{n}})", ("n", _utilTiles.Count));
		string setLabel = Tr.Get("desk.btn.lookSettings", "外观与设置");
		string mgrLabel = Tr.Get("apps.manage", "管理应用");

		int coreW = Math.Max(110, (int)Hearth.Width(coreLabel, 0.72f) + 24);
		int townW = Math.Max(110, (int)Hearth.Width(townLabel, 0.72f) + 24);
		int utilW = Math.Max(110, (int)Hearth.Width(utilLabel, 0.72f) + 24);
		int setW = Math.Max(110, (int)Hearth.Width(setLabel, 0.72f) + 22);
		int mgrW = Math.Max(94, (int)Hearth.Width(mgrLabel, 0.72f) + 22);

		const int padX = 8;
		const int gap = 8;
		int tabsTotalW = coreW + townW + utilW + gap * 2;
		int btnsTotalW = mgrW + setW + gap;
		bool twoRows = tabsTotalW + btnsTotalW + gap * 2 > w - 24;

		Rectangle bar = new Rectangle(x, y, w, twoRows ? 88 : 46);
		Hearth.FillRounded(b, bar, Color.Lerp(Hearth.Bark, Color.Black, 0.4f) * 0.65f, 10);

		int availRow = Math.Max(120, bar.Width - padX * 2);
		if (tabsTotalW > availRow)
		{
			int usable = Math.Max(90, availRow - gap * 2);
			float ratio = usable / (float)(coreW + townW + utilW);
			coreW = Math.Max(60, (int)(coreW * ratio));
			townW = Math.Max(60, (int)(townW * ratio));
			utilW = Math.Max(60, usable - coreW - townW);
		}
		if (btnsTotalW > availRow)
		{
			int usable = Math.Max(80, availRow - gap);
			float ratio = usable / (float)(mgrW + setW);
			mgrW = Math.Max(50, (int)(mgrW * ratio));
			setW = Math.Max(50, usable - mgrW);
		}

		int row1Y = bar.Y + 5;
		int bx = bar.X + padX;
		bx = DrawFolderTab(b, hits, ShellFolder.Primary, coreLabel, bx, row1Y, coreW);
		bx = DrawFolderTab(b, hits, ShellFolder.TownLife, townLabel, bx, row1Y, townW);
		DrawFolderTab(b, hits, ShellFolder.UtilityBox, utilLabel, bx, row1Y, utilW);

		int row2Y = twoRows ? bar.Y + 47 : bar.Y + 5;
		Rectangle setBtn = new Rectangle(bar.Right - padX - setW, row2Y, setW, 36);
		Rectangle mgrBtn = new Rectangle(setBtn.X - gap - mgrW, row2Y, mgrW, 36);
		Hearth.PressPlate(b, mgrBtn, Hearth.Truncate(mgrLabel, mgrW - 14, 0.72f), hover: Hearth.Hover(mgrBtn, _view), scale: 0.72f);
		Hearth.PressPlate(b, setBtn, Hearth.Truncate(setLabel, setW - 14, 0.72f), hover: Hearth.Hover(setBtn, _view), scale: 0.72f);
		hits.Add(mgrBtn, () => Host.Push(new AppShelfPage(Ctx)), _view);
		hits.Add(setBtn, () => Host.Push(new DeskLookPage(Ctx)), _view);
		AddFocus(DeskFocusBase + 53, mgrBtn, "desk_manage");
		AddFocus(DeskFocusBase + 54, setBtn, "desk_look");
		return bar.Bottom;
	}

	private int DrawFolderTab(SpriteBatch b, Hits hits, ShellFolder folder, string label, int x, int y, int tw)
	{
		Rectangle r = new Rectangle(x, y, tw, 36);
		bool active = _computerFolder == folder;
		Hearth.PressPlate(b, r, Hearth.Truncate(label, tw - 14, 0.72f), primary: active, hover: Hearth.Hover(r, _view), scale: 0.72f);
		hits.Add(r, () =>
		{
			if (_computerFolder != folder)
			{
				Game1.playSound("smallSelect");
				_computerFolder = folder;
				_scroll.Reset();
			}
		}, _view);
		string tabName = folder switch
		{
			ShellFolder.Primary => "desk_tab_primary",
			ShellFolder.TownLife => "desk_tab_town",
			_ => "desk_tab_util"
		};
		AddFocus(DeskFocusBase + 50 + (int)folder, r, tabName);
		return r.Right + 8;
	}

	private int DrawTileGrid(SpriteBatch b, Hits hits, List<EntryTile> items, int x, int y, int w, int cols, int cellH, int tileSize, bool showBadges, int? fixedGap = null, bool centerLastRow = false, int focusBaseId = DeskFocusBase + 100)
	{
		cols = Math.Max(1, cols);
		int gap;
		int cellW;
		if (fixedGap.HasValue)
		{
			gap = fixedGap.Value;
			cellW = Math.Max(48, (w - gap * (cols - 1)) / cols);
		}
		else
		{
			cellW = Math.Min(132, w / cols);
			gap = cols > 1 ? Math.Max(0, (w - cols * cellW) / (cols - 1)) : 0;
		}
		int totalRows = (items.Count + cols - 1) / cols;
		int lastRowCount = items.Count % cols;
		if (lastRowCount == 0) lastRowCount = cols;
		int borderThickness = tileSize <= 56 ? 3 : 4;
		int tileRadius = tileSize <= 56 ? 10 : 12;
		int maxLabelW = Math.Max(32, cellW - 4);
		int labelLh = Hearth.LineHeight(0.68f);
		int lineStep = Math.Max(20, labelLh - 6);
		bool anyWrapped = false;
		for (int i = 0; i < items.Count; i++)
		{
			if (WrapTileLabel(items[i].Label, maxLabelW, 0.68f).Line2 != null)
			{
				anyWrapped = true;
				break;
			}
		}
		int labelGap = tileSize <= 56 ? (anyWrapped ? 2 : 4) : 6;
		int effectiveCellH = anyWrapped
			? Math.Max(cellH, Math.Min(tileSize <= 56 ? 120 : 132, tileSize + 4 + labelGap + lineStep + labelLh))
			: cellH;
		for (int i = 0; i < items.Count; i++)
		{
			EntryTile item = items[i];
			int rowIdx = i / cols;
			int colIdx = i % cols;
			int rowStartX = x;
			if (centerLastRow && rowIdx == totalRows - 1 && lastRowCount < cols)
			{
				int rowW = lastRowCount * cellW + Math.Max(0, lastRowCount - 1) * gap;
				rowStartX = x + Math.Max(0, (w - rowW) / 2);
			}
			int cx = rowStartX + colIdx * (cellW + gap);
			int cy = y + rowIdx * effectiveCellH;
			Rectangle cell = new Rectangle(cx, cy, cellW, effectiveCellH);
			if (cell.Bottom < _view.Y || cell.Y > _view.Bottom)
			{
				continue;
			}
			Rectangle tile = new Rectangle(cell.Center.X - tileSize / 2, cell.Y + 4, tileSize, tileSize);
			bool hover = Hearth.Hover(cell, _view);
			if (hover)
			{
				tile.Y -= 3;
			}
			Hearth.FillRounded(b, new Rectangle(tile.X + 3, tile.Y + 5, tile.Width, tile.Height), Color.Black * 0.3f, tileRadius);
			Hearth.Bordered(b, tile, item.Tint, Hearth.Bark, tileRadius, borderThickness);
			const int iconDrawSize = 48;
			item.Icon.Draw(b, tile.Center.X - iconDrawSize / 2, tile.Center.Y - iconDrawSize / 2, 3);

			if (showBadges)
			{
				int unread = TileBadgeCount(item.Spec.Id);
				if (unread > 0)
				{
					string badge = unread > 9 ? "9+" : unread.ToString();
					int bw = unread > 9 ? 26 : 22;
					Rectangle dot = new Rectangle(tile.Right - bw + 6, tile.Y - 4, bw, 22);
					Hearth.Bordered(b, dot, Hearth.Berry, Color.White, 10, 2);
					Hearth.InkMiddle(b, badge, dot, Color.White, 0.65f);
				}
			}

			(string line1, string? line2) = WrapTileLabel(item.Label, maxLabelW, 0.68f);
			int textY = tile.Bottom + labelGap;
			Vector2 at1 = new Vector2(cell.Center.X - Hearth.Width(line1, 0.68f) / 2f, textY);
			Hearth.Ink(b, line1, at1 + new Vector2(2, 2), Color.Black * 0.72f, 0.68f);
			Hearth.Ink(b, line1, at1, Color.White, 0.68f);
			if (line2 != null)
			{
				Vector2 at2 = new Vector2(cell.Center.X - Hearth.Width(line2, 0.68f) / 2f, textY + lineStep);
				Hearth.Ink(b, line2, at2 + new Vector2(2, 2), Color.Black * 0.72f, 0.68f);
				Hearth.Ink(b, line2, at2, Color.White, 0.68f);
			}
			hits.Add(cell, () =>
			{
				Game1.playSound("smallSelect");
				OpenSpec(item.Spec);
			}, _view);
			AddFocus(focusBaseId + i, cell, i < TileFocusNames.Length ? TileFocusNames[i] : "desk_tile");
		}
		return y + totalRows * effectiveCellH + 4;
	}

	private (string Line1, string? Line2) WrapTileLabel(string label, int maxW, float scale)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (label, maxW, lang);
		if (_tileLabelCache.TryGetValue(key, out var cached))
		{
			return cached;
		}
		if (_tileLabelCache.Count >= 96)
		{
			_tileLabelCache.Clear();
		}
		(string Line1, string? Line2) res;
		if (Hearth.Width(label, scale) <= maxW)
		{
			res = (label, null);
		}
		else
		{
			string wrapped = Hearth.WrapHard(label, maxW, scale).Replace("\r", "").TrimStart('\n');
			int nl = wrapped.IndexOf('\n');
			if (nl <= 0)
			{
				res = (Hearth.Truncate(wrapped, maxW, scale), null);
			}
			else
			{
				string line1 = wrapped.Substring(0, nl).Trim();
				string rawRest = wrapped.Substring(nl + 1);
				string rest = (label.IndexOf(' ') < 0 ? rawRest.Replace("\n", "") : rawRest.Replace('\n', ' ')).Trim();
				if (line1.Length == 0)
				{
					res = (Hearth.Truncate(rest, maxW, scale), null);
				}
				else
				{
					res = rest.Length == 0
						? (Hearth.Truncate(line1, maxW, scale), null)
						: (Hearth.Truncate(line1, maxW, scale), Hearth.Truncate(rest, maxW, scale));
				}
			}
		}
		_tileLabelCache[key] = res;
		return res;
	}

	private void EnsureWorkbenchCache(int wrapW)
	{
		wrapW = Math.Max(140, wrapW);
		int today = Game1.Date?.TotalDays ?? 0;
		int gold = Game1.player?.Money ?? 0;
		int strong = GetStrongUnreadCount();
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		bool timerDue = (DateTime.UtcNow - _wbAt).TotalSeconds >= 30;
		if (!timerDue && _wbDay == today && _wbGold == gold && _wbStrong == strong && _wbColW == wrapW && _wbLang == lang)
		{
			return;
		}
		_wbAt = DateTime.UtcNow;
		_wbDay = today;
		_wbGold = gold;
		_wbStrong = strong;
		_wbColW = wrapW;
		_wbLang = lang;

		BuildFinanceCache(today, gold, wrapW);
		BuildMarketCache(wrapW);
		BuildTownPulseCache(strong, wrapW);
	}

	private void BuildFinanceCache(int today, int gold, int wrapW)
	{
		_card1Title = Tr.Get("desk.wb.finance", "农庄与小超市财报");
		_card1Alert = "";
		_card1Lines.Clear();
		AddWrapped(_card1Lines, Tr.Get("desk.wb.farmGold", "农庄资金：{{gold}}g", ("gold", Utility.getNumberWithCommas(gold))), wrapW, 2);

		if (Ctx.Mart is not MartService m || !m.HasShop)
		{
			AddWrapped(_card1Lines, Tr.Get("desk.wb.noMart", "小超市：尚未开业（可在 Robin 处建造）"), wrapW, 2);
			return;
		}
		int[] revSeries = m.Sales.Revenue(today, 7);
		int rev7 = 0;
		for (int i = 0; i < revSeries.Length; i++) rev7 += revSeries[i];
		AddWrapped(_card1Lines, Tr.Get("desk.wb.martStats", "小超市评分 {{stars}} · 7日营收 {{rev}}g", ("stars", m.Stars.ToString("0.0")), ("rev", Utility.getNumberWithCommas(rev7))), wrapW, 2);
		if (m.State is MartState ms && SurgeRules.IsActive(ms, today))
		{
			int daysLeft = Math.Max(1, ms.SurgeDay + SurgeRules.SurgeDurationDays - today);
			_card1Alert = Tr.Get("desk.wb.surgeBanner", "热卖风潮：{{group}}（余 {{days}} 天）", ("group", MartNames.Group(ms.SurgeGroup)), ("days", daysLeft));
		}
		else
		{
			MarketDay md = m.TodayMarket;
			AddWrapped(_card1Lines, Tr.Get("desk.wb.martDemand", "今日紧俏：{{hot}} ×{{mult}}", ("hot", MartNames.Group(md.Hot)), ("mult", md.Of(md.Hot).ToString("0.0"))), wrapW, 2);
		}
	}

	private void BuildMarketCache(int wrapW)
	{
		_card2Title = Tr.Get("desk.wb.market", "今日行情速览");
		_card2Lines.Clear();
		_topGainers.Clear();

		MarketService? market = Ctx.Market;
		if (market?.Enabled != true || market.State is not MarketState s)
		{
			AddWrapped(_card2Lines, Tr.Get("desk.wb.marketOff", "市场行情暂未开启，或明日早间更新。"), wrapW, 3);
			return;
		}
		IReadOnlyList<string> hots = market.HotNames();
		AddWrapped(_card2Lines, hots.Count > 0
			? Tr.Get("desk.wb.marketHot", "本周热需：{{items}}", ("items", string.Join("、", hots.Take(3))))
			: Tr.Get("desk.wb.marketNormal", "本周行情平稳，暂无特别指定热需"), wrapW, 2);

		IReadOnlyList<MarketRow> rows = market.BoardRows(8);
		for (int i = 0; i < rows.Count; i++)
		{
			if (rows[i].ChangePercent > 0.05f) InsertTopGainer(rows[i]);
		}
		if (_topGainers.Count > 0)
		{
			MarketRow top = _topGainers[0];
			string gainerText = _topGainers.Count > 1
				? Tr.Get("desk.wb.gainers2", "领涨：{{a}} +{{pa}}% · {{b}} +{{pb}}%", ("a", top.DisplayName), ("pa", top.ChangePercent.ToString("0.0")), ("b", _topGainers[1].DisplayName), ("pb", _topGainers[1].ChangePercent.ToString("0.0")))
				: Tr.Get("desk.wb.gainer1", "领涨：{{a}} +{{pa}}%（{{price}}g）", ("a", top.DisplayName), ("pa", top.ChangePercent.ToString("0.0")), ("price", top.TodayPrice));
			AddWrapped(_card2Lines, gainerText, wrapW, 2);
		}
		int diff = market.LastNightGold(s);
		if (diff != 0)
		{
			AddWrapped(_card2Lines, diff > 0
				? Tr.Get("desk.wb.shippedUp", "昨晚出货顺行情多赚 {{gold}}g", ("gold", diff))
				: Tr.Get("desk.wb.shippedDown", "昨晚出货受行情影响少 {{gold}}g", ("gold", -diff)), wrapW, 1);
		}
	}

	private void InsertTopGainer(MarketRow row)
	{
		for (int i = 0; i < _topGainers.Count; i++)
		{
			if (row.ChangePercent > _topGainers[i].ChangePercent)
			{
				_topGainers.Insert(i, row);
				if (_topGainers.Count > 2) _topGainers.RemoveAt(2);
				return;
			}
		}
		if (_topGainers.Count < 2) _topGainers.Add(row);
	}

	private void BuildTownPulseCache(int strong, int wrapW)
	{
		_card3Title = Tr.Get("desk.wb.town", "全镇关系与八卦动向");
		_card3Lines.Clear();
		_card3HasUnread = strong > 0;
		int msgUnread = Ctx.Messenger?.Unread.Count ?? 0, resUnread = Ctx.Residents?.Unread ?? 0;
		_card3Unread = strong > 0
			? Tr.Get("desk.wb.unreadAlert", "未读提醒 {{total}}（私聊 {{m}} · 群聊 {{r}}）", ("total", strong), ("m", msgUnread), ("r", resUnread))
			: Tr.Get("desk.wb.unreadNone", "强提醒已清空（私聊与居民群均已读）");

		IReadOnlyList<GossipEntry> feed = Ctx.Social.Gossip.Feed();
		string? g1 = null;
		string? g2 = null;
		for (int i = 0; i < feed.Count && g2 == null; i++)
		{
			GossipView v = GossipView.Resolve(feed[i], Ctx.Display);
			if (string.IsNullOrWhiteSpace(v.Text))
			{
				continue;
			}
			if (g1 == null) g1 = "- " + v.Text;
			else g2 = "- " + v.Text;
		}
		string? milestoneLine = null;
		foreach ((string npc, RelationshipMilestone milestone) in Ctx.Social.Milestones.Everything().OrderByDescending(x => x.Milestone.Year * 112 + x.Milestone.Day).Take(1))
		{
			if (!string.IsNullOrWhiteSpace(milestone.Note))
			{
				milestoneLine = Tr.Get("desk.wb.milestone", "[里程碑] {{npc}}：{{note}}", ("npc", Ctx.Display(npc)), ("note", milestone.Note));
			}
		}
		if (g1 != null && g2 != null && milestoneLine != null)
		{
			_card3Lines.Add(Hearth.Truncate(g1, wrapW, 0.72f));
			_card3Lines.Add(Hearth.Truncate(g2, wrapW, 0.72f));
			AddWrapped(_card3Lines, milestoneLine, wrapW, 2);
		}
		else
		{
			if (g1 != null) AddWrapped(_card3Lines, g1, wrapW, 2);
			if (g2 != null) AddWrapped(_card3Lines, g2, wrapW, 2);
			if (milestoneLine != null && _card3Lines.Count < 4) AddWrapped(_card3Lines, milestoneLine, wrapW, 2);
		}
		if (_card3Lines.Count == 0)
			AddWrapped(_card3Lines, Tr.Get("desk.wb.townQuiet", "镇上最近风平浪静，多和村民聊聊或逛逛集市吧。"), wrapW, 2);
	}

	private static void AddWrapped(List<string> dest, string text, int wrapW, int maxLines)
	{
		List<string> lines = Hearth.WrapLines(text, wrapW, 0.72f);
		for (int i = 0; i < lines.Count && i < maxLines; i++) dest.Add(lines[i]);
	}

	private static int ComputeHiddenSig(IReadOnlyList<string> hidden)
	{
		int h = hidden.Count * 397;
		for (int i = 0; i < hidden.Count; i++) h = unchecked(h * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(hidden[i] ?? ""));
		return h;
	}

	private void EnsureEntries(ModConfig config)
	{
		int sig = unchecked(ComputeHiddenSig(config.HiddenApps) * 31 + (config.CustomNpcStudioOn ? 1 : 0));
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_entrySig == sig && _entryLang == lang && (_primaryTiles.Count > 0 || _townTiles.Count > 0 || _utilTiles.Count > 0)) return;
		_entrySig = sig;
		_entryLang = lang;
		if (_appById == null)
		{
			_appById = new Dictionary<string, AppsPage.App>(StringComparer.OrdinalIgnoreCase);
			IReadOnlyList<AppsPage.App> all = Apps.All;
			for (int i = 0; i < all.Count; i++) _appById[all[i].Id] = all[i];
		}
		FillFolderTiles(_primaryTiles, ShellLayout.PrimaryEntries, config);
		FillFolderTiles(_townTiles, ShellLayout.TownLifeEntries, config);
		FillFolderTiles(_utilTiles, ShellLayout.UtilityBoxEntries, config);
	}

	private void FillFolderTiles(List<EntryTile> dest, IReadOnlyList<ShellEntrySpec> specs, ModConfig config)
	{
		dest.Clear();
		for (int i = 0; i < specs.Count; i++)
		{
			ShellEntrySpec spec = specs[i];
			if (AppShelf.IsHidden(config, spec.Id))
			{
				continue;
			}
			if (string.Equals(spec.Id, "studio", StringComparison.OrdinalIgnoreCase) && !config.CustomNpcStudioOn)
			{
				continue;
			}
			(string label, PixelArt icon, Color tint) = ResolveVisual(spec);
			dest.Add(new EntryTile(spec, label, icon, tint));
		}
	}

	private (string Label, PixelArt Icon, Color Tint) ResolveVisual(ShellEntrySpec spec)
	{
		if (spec.Kind == ShellEntryKind.App && _appById != null && _appById.TryGetValue(spec.RouteArg, out AppsPage.App? app))
		{
			return (app.Name, app.Icon, app.Tint);
		}
		return spec.Id switch
		{
			"residents" => (Tr.Get("shell.sub.residents", "居民群"), DeskIcons.Residents, DeskIcons.TintOf(ShellMenu.SocialTab.Residents)),
			"today" => (Tr.Get("shell.tab.today", "今日"), DeskIcons.Today, Hearth.Honey),
			"news" => (Tr.Get("shell.sub.news", "周报"), DeskIcons.News, DeskIcons.TintOf(ShellMenu.WorldTab.News)),
			"aistatus" => (Tr.Get("desk.aistatus", "AI 状态"), AppIcons.Rainbow, Hearth.Honey),
			"outings" => (Tr.Get("shell.sub.outings", "出游"), DeskIcons.Outings, DeskIcons.TintOf(ShellMenu.SocialTab.Outings)),
			"arcs" => (Tr.Get("shell.sub.arcs", "小剧场"), DeskIcons.Arcs, DeskIcons.TintOf(ShellMenu.SocialTab.Arcs)),
			"diary" => (Tr.Get("shell.sub.diary", "日记"), DeskIcons.Diary, DeskIcons.TintOf(ShellMenu.SocialTab.Diary)),
			"letters" => (Tr.Get("shell.sub.letters", "信件"), DeskIcons.Letter, DeskIcons.TintOf(ShellMenu.SocialTab.Letters)),
			"messenger" => (Tr.Get("shell.sub.messenger", "信使"), DeskIcons.Of(ShellMenu.SocialTab.Messenger), DeskIcons.TintOf(ShellMenu.SocialTab.Messenger)),
			"contacts" => (Tr.Get("shell.sub.villagers", "村民"), DeskIcons.Villagers, DeskIcons.TintOf(ShellMenu.SocialTab.Contacts)),
			"market" => (Tr.Get("shell.sub.market", "市场"), DeskIcons.Market, DeskIcons.TintOf(ShellMenu.WorldTab.Market)),
			"commissions" => (Tr.Get("shell.sub.commissions", "委托"), DeskIcons.Commissions, DeskIcons.TintOf(ShellMenu.WorldTab.Commissions)),
			"ledger" => (Tr.Get("shell.sub.ledger", "账本"), DeskIcons.Ledger, DeskIcons.TintOf(ShellMenu.WorldTab.Ledger)),
			"look" => (Tr.Get("desk.look", "个性化"), DeskIcons.Look, Hearth.RosePale),
			"settings" => (Tr.Get("shell.tab.settings", "设置"), DeskIcons.Settings, Hearth.Parchment),
			_ => (spec.Id, DeskIcons.Today, Hearth.Slip)
		};
	}

	private void OpenSpec(ShellEntrySpec spec)
	{
		switch (spec.Kind)
		{
			case ShellEntryKind.App: OpenById(spec.RouteArg); break;
			case ShellEntryKind.SocialTab:
				if (Enum.TryParse<ShellMenu.SocialTab>(spec.RouteArg, ignoreCase: true, out var st)) Host.Open(ShellMenu.Tab.Social, st);
				break;
			case ShellEntryKind.WorldTab:
				if (Enum.TryParse<ShellMenu.WorldTab>(spec.RouteArg, ignoreCase: true, out var wt)) Host.Open(ShellMenu.Tab.World, world: wt);
				break;
			case ShellEntryKind.ShellTab:
				if (Enum.TryParse<ShellMenu.Tab>(spec.RouteArg, ignoreCase: true, out var tab)) Host.Open(tab);
				break;
			case ShellEntryKind.Action:
				if (string.Equals(spec.RouteArg, "aistatus", StringComparison.OrdinalIgnoreCase)) Host.Push(new AiStatusPage(Ctx));
				else if (string.Equals(spec.RouteArg, "look", StringComparison.OrdinalIgnoreCase)) Host.Push(new DeskLookPage(Ctx));
				break;
		}
	}

	private void OpenById(string id)
	{
		if (!Apps.OpenById(id) && ShellLayout.EntryOf(id) is ShellEntrySpec spec)
		{
			OpenSpec(spec);
		}
	}

	private int GetStrongUnreadCount()
	{
		if (Ctx.StrongUnreadCount != null)
		{
			return Ctx.StrongUnreadCount();
		}
		int msg = Ctx.Messenger?.Unread.Count ?? 0;
		int res = (Ctx.Residents?.Unread ?? 0) > 0 ? 1 : 0;
		return msg + res;
	}

	private int TileBadgeCount(string id) => id switch
	{
		"messenger" => Ctx.Messenger?.Unread.Count ?? 0,
		"residents" => Ctx.Residents?.Unread ?? 0,
		_ => 0
	};

	private void OpenFirstUnreadTarget()
	{
		Game1.playSound("smallSelect");
		if ((Ctx.Messenger?.Unread.Count ?? 0) > 0)
		{
			Host.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Messenger);
			return;
		}
		if ((Ctx.Residents?.Unread ?? 0) > 0)
		{
			Host.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Residents);
		}
	}

	private void ToggleImmersionAction()
	{
		Game1.playSound("drumkit6");
		ModConfig c = Ctx.Config();
		bool next = !c.ImmersionMode;
		if (Ctx.ToggleImmersion != null)
		{
			Ctx.ToggleImmersion(next);
		}
		else
		{
			c.ImmersionMode = next;
			Ctx.SaveConfig(c.Normalize());
		}
		Host.Notice(next
			? Tr.Get("desk.immersion.on", "已开启沉浸模式（仅保留必要气泡与对话）")
			: Tr.Get("desk.immersion.off", "已退出沉浸模式"));
	}

	private void CycleSkinAction()
	{
		Game1.playSound("drumkit6");
		ModConfig c = Ctx.Config();
		int idx = Array.IndexOf(SkinOrder, c.ShellSkin);
		string next = SkinOrder[(idx + 1 + SkinOrder.Length) % SkinOrder.Length];
		string? feedback = Ctx.ApplySkin?.Invoke(next);
		if (feedback == null)
		{
			c.ShellSkin = next;
			Ctx.SaveConfig(c.Normalize());
			feedback = Tr.Get("desk.skinChanged", "界面外观已切换为：{{skin}}", ("skin", SkinDisplayName(next)));
		}
		Host.Notice(feedback);
	}

	private void ExportReportAction()
	{
		Game1.playSound("smallSelect");
		string? path = Ctx.ExportFarmReport?.Invoke();
		if (!string.IsNullOrWhiteSpace(path))
		{
			Host.Notice(Tr.Get("desk.exportOk", "已导出农庄报告：{{file}}", ("file", Path.GetFileName(path))));
		}
		else
		{
			Host.Notice(Tr.Get("desk.exportFail", "暂无法导出农庄报告（请先进入存档）"));
		}
	}

	internal static string SkinDisplayName(string id) => id switch
	{
		"forest" => Tr.Get("desk.skin.forest", "森林"),
		"starry" => Tr.Get("desk.skin.starry", "星夜"),
		_ => Tr.Get("desk.skin.cottage", "木屋")
	};

	private static int DrawClock(SpriteBatch b, int x, int y, int w)
	{
		Rectangle card = new Rectangle(x, y, w, 96);
		Hearth.FillRounded(b, card, Color.Lerp(Hearth.Bark, Color.Black, 0.45f) * 0.76f, 12);
		Hearth.InkBold(b, Game1.getTimeOfDayString(Game1.timeOfDay), new Vector2(card.X + 22, card.Y + 12), Hearth.FrameInk, 1.35f);
		Hearth.Ink(b, Hearth.Truncate(ShellText.Clean(Utility.getDateString()) + " · " + ShellText.Weather(), w - 120, 0.76f), new Vector2(card.X + 22, card.Y + 58), Hearth.Honey, 0.76f);
		FrameDecor.SeasonCrop(b, card.Right - 76, card.Y + 16, 64);
		return card.Bottom + 12;
	}

	private int Row(SpriteBatch b, Hits hits, string title, List<(string Label, PixelArt Icon, Color Tint, Action Open)> items, int x, int y, int w)
	{
		Hearth.Ribbon(b, title, x + 8, y);
		y += 44;
		int cols = Math.Max(1, w / CellW), gap = (w - cols * CellW) / Math.Max(1, cols);
		for (int i = 0; i < items.Count; i++)
		{
			(string label, PixelArt icon, Color tint, Action open) = items[i];
			Rectangle cell = new Rectangle(x + i % cols * (CellW + gap), y + i / cols * CellH, CellW, CellH);
			Rectangle tile = new Rectangle(cell.Center.X - Tile / 2, cell.Y + (Hearth.Hover(cell, _view) ? 0 : 4), Tile, Tile);
			Hearth.FillRounded(b, new Rectangle(tile.X + 3, tile.Y + 5, tile.Width, tile.Height), Color.Black * 0.3f, 12);
			Hearth.Bordered(b, tile, tint, Hearth.Bark, 12, 4);
			icon.Draw(b, tile.X + 12, tile.Y + 12, 3);
			string text = Hearth.Truncate(label, CellW - 4, 0.68f);
			Vector2 at = new Vector2(cell.Center.X - Hearth.Width(text, 0.68f) / 2f, cell.Y + Tile + 10);
			Hearth.Ink(b, text, at + new Vector2(2, 2), Color.Black * 0.7f, 0.68f);
			Hearth.Ink(b, text, at, Color.White, 0.68f);
			hits.Add(cell, () => open(), _view);
			int idx = _classicFocusSeq++;
			AddFocus(DeskFocusBase + 300 + idx, cell, idx < ClassicFocusNames.Length ? ClassicFocusNames[idx] : "desk_classic");
		}
		return y + (items.Count + cols - 1) / cols * CellH + 6;
	}

	private void AddFocus(int id, Rectangle bounds, string name)
	{
		if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.Bottom < _view.Y || bounds.Y > _view.Bottom)
		{
			return;
		}
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count)
		{
			cc = _focusPool[_focusPoolCursor];
			cc.bounds = bounds;
			cc.name = name;
		}
		else
		{
			cc = new ClickableComponent(bounds, name);
			_focusPool.Add(cc);
		}
		_focusPoolCursor++;
		cc.myID = id;
		cc.upNeighborID = cc.downNeighborID = cc.leftNeighborID = cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		_focusTargets.Add(cc);
	}

	private static string[] BuildFocusNames(string prefix, int count)
	{
		string[] arr = new string[count];
		for (int i = 0; i < count; i++) arr[i] = prefix + i;
		return arr;
	}
}

/// <summary>个性化：换壁纸和界面外观。</summary>
internal sealed class DeskLookPage : ShellPage
{
	private readonly Scroller _scroll = new Scroller();
	private Rectangle _view;

	public DeskLookPage(ShellContext ctx) : base(ctx) { }
	public override string Title => Tr.Get("desk.look", "个性化");
	public override void Scroll(int direction) => _scroll.Wheel(direction);

	private static string WallName(string id) => id switch
	{
		"forest" => Tr.Get("desk.wall.forest", "林间黄昏"),
		"night" => Tr.Get("desk.wall.night", "星空小屋"),
		_ => Tr.Get("desk.wall.meadow", "春日草地")
	};

	private void Save(Action<ModConfig> edit)
	{
		Game1.playSound("drumkit6");
		ModConfig c = Ctx.Config();
		edit(c);
		Ctx.SaveConfig(c.Normalize());
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		Hearth.BeginClip(b, area);
		int x = area.X + 32, w = area.Width - 76, y = area.Y + 22 - _scroll.Offset;
		ModConfig c = Ctx.Config();
		Hearth.Ribbon(b, Tr.Get("desk.walls", "壁纸"), x, y);
		y += 48;
		int tw = Math.Clamp((w - 32) / 3, 130, 280), th = tw * 2 / 3;
		int cols = Math.Max(1, (w + 16) / (tw + 16));
		for (int i = 0; i < Wallpaper.Names.Length; i++)
		{
			string id = Wallpaper.Names[i];
			Rectangle r = new Rectangle(x + i % cols * (tw + 16), y + i / cols * (th + 52), tw, th);
			bool on = c.DeskWallpaper == id;
			Hearth.Bordered(b, Hearth.Inflate(r, 6), on ? Hearth.Honey : Hearth.Slip, on ? Hearth.Leaf : Hearth.SlipEdge, 8, 4);
			Wallpaper.Draw(b, r, id);
			Hearth.InkMiddle(b, WallName(id), new Rectangle(r.X, r.Bottom + 8, r.Width, 30), Hearth.Quill, 0.76f);
			hits.Add(r, () => Save(m => m.DeskWallpaper = id), _view);
		}
		y += (Wallpaper.Names.Length + cols - 1) / cols * (th + 52) + 12;
		Hearth.Ribbon(b, Tr.Get("desk.skins", "界面外观"), x, y);
		y += 48;
		Hearth.Ink(b, Tr.Get("desk.skinsNote", "外壳、对话框、群聊的配色都会跟着变。"), new Vector2(x, y), Hearth.QuillSoft, 0.74f);
		y += 36;
		int bx = x;
		foreach (string id in new[] { "cottage", "forest", "starry" })
		{
			Rectangle r = new Rectangle(bx, y, 130, 52);
			Hearth.PressPlate(b, r, DeskPage.SkinDisplayName(id), primary: c.ShellSkin == id, hover: Hearth.Hover(r, _view), scale: 0.85f);
			hits.Add(r, () => Save(m => m.ShellSkin = id), _view);
			bx = r.Right + 12;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 76);
	}
}
