using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Persona;
using AISV.UI.Persona;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>外壳：今日 / 社交 / 世界 / 设置。社交下面分信件、信使、村民、居民群、日记、八卦、小剧场、出游，世界下面分村民之间、市场；推进来的页面上面是"‹ 返回"。</summary>
public sealed partial class ShellMenu : IClickableMenu, IShellHost
{
	public enum Tab
	{
		Today,
		Social,
		World,
		Apps,
		Settings,
		Desk
	}

	public enum SocialTab
	{
		Letters,
		Messenger,
		Contacts,
		Residents,
		Diary,
		Gossip,
		Arcs,
		Outings,
		Partners
	}

	public enum WorldTab
	{
		Village,
		Market,
		Commissions,
		Ledger,
		Help,
		News
	}

	private static readonly Tab[] Tabs = { Tab.Today, Tab.Social, Tab.World, Tab.Apps, Tab.Settings };

	private static readonly string[] ShellTabFocusNames =
	{
		"shell_tab_0", "shell_tab_1", "shell_tab_2", "shell_tab_3", "shell_tab_4"
	};

	private static readonly string[] ShellSubFocusNames =
	{
		"shell_sub_0", "shell_sub_1", "shell_sub_2", "shell_sub_3", "shell_sub_4", "shell_sub_5",
		"shell_sub_6", "shell_sub_7", "shell_sub_8", "shell_sub_9", "shell_sub_10", "shell_sub_11"
	};

	private static readonly SocialTab[] SocialTabs = { SocialTab.Letters, SocialTab.Messenger, SocialTab.Contacts, SocialTab.Residents, SocialTab.Diary, SocialTab.Gossip, SocialTab.Arcs, SocialTab.Outings };

	public static bool ViewingResidents => ResidentsPage.Viewing;

	public static string? ViewingMessenger => MessengerPage.ViewingNpc;

	public static void PreselectChat(string npc) => MessengerPage.Preselect(npc);

	public static bool TryTriggerNewsTurn(float progress = 0.40f) => NewsPage.TryTriggerActiveTurn(progress);

	private static Tab _lastTab;

	private static SocialTab _lastSocial;

	private static WorldTab _lastWorld;

	private readonly ShellContext _ctx;

	private readonly Dictionary<(Tab, int), Stack<ShellPage>> _stacks = new Dictionary<(Tab, int), Stack<ShellPage>>();

	private readonly Hits _hits = new Hits();

	private readonly List<Rectangle> _signs = new List<Rectangle>();

	private Tab _tab;

	private SocialTab _social;

	private WorldTab _world;

	private Rectangle _frame;

	private Rectangle _paper;

	private Rectangle _strip;

	private Rectangle _returnBox;

	private Rectangle _crossBox;

	private Rectangle _syncDotBounds;

	private string _notice = "";

	private int _noticeUntil;

	private int _sizePercent;

	private bool _compact;

	private float _subScale = 1f;

	private bool _pillImmersion;

	private NoticeDndMode _pillDnd;

	private LocalizedContentManager.LanguageCode _pillLang;

	private string _pillText = "";

	private readonly List<(Rectangle Bounds, string Label, bool Selected, Action Select)> _subTabsCache = new List<(Rectangle, string, bool, Action)>(10);

	private readonly List<(string Label, bool Selected, Action Select)> _subTabScratch = new List<(string, bool, Action)>(10);

	private readonly List<WorldTab> _worldTabsScratch = new List<WorldTab>(6);

	private readonly List<SocialTab> _socialTabsScratch = new List<SocialTab>(9);

	private readonly List<int> _subTabWidths = new List<int>(10);

	private Tab _subCacheTab = (Tab)(-1);

	private SocialTab _subCacheSocial = (SocialTab)(-1);

	private WorldTab _subCacheWorld = (WorldTab)(-1);

	private Rectangle _subCacheStrip;

	private LocalizedContentManager.LanguageCode _subCacheLang = (LocalizedContentManager.LanguageCode)(-1);

	private int _subCacheSig = int.MinValue;

	public ShellMenu(ShellContext ctx, Tab? tab = null, SocialTab? social = null, WorldTab? world = null, Device device = Device.Window)
	{
		_ctx = ctx;
		_device = device;
		_tab = tab ?? (OnDevice ? Tab.Desk : _lastTab);
		_social = social ?? _lastSocial;
		_world = world ?? _lastWorld;
		if (!WorldTabs().Contains(_world))
		{
			_world = WorldTab.Village;
		}
		if (!SocialTabsNow().Contains(_social))
		{
			_social = SocialTab.Letters;
		}
		Layout();
		StartBoot();
		ReloadPage(Page);
		AISV.Core.Ai.UsageNote.Note("device." + (device == Device.Window ? "shell" : device.ToString()));
		NoteTab();
	}

	private void ReloadPage(ShellPage page)
	{
		string prevSkin = Hearth.PushSkin(_ctx.Config().ShellSkin);
		try
		{
			page.Reload();
		}
		finally
		{
			Hearth.UseSkin(prevSkin);
		}
	}

	private void NoteTab() => AISV.Core.Ai.UsageNote.Note("tab." + (_tab switch { Tab.Social => "social." + _social, Tab.World => "world." + _world, _ => _tab.ToString() }));

	private Stack<ShellPage> Stack
	{
		get
		{
			(Tab, int) key = (_tab, _tab switch { Tab.Social => (int)_social, Tab.World => (int)_world, _ => 0 });
			if (!_stacks.TryGetValue(key, out Stack<ShellPage>? s))
			{
				s = new Stack<ShellPage>();
				ShellPage root = Root();
				root.Host = this;
				s.Push(root);
				_stacks[key] = s;
			}
			return s;
		}
	}

	private ShellPage Page => Stack.Peek();

	private bool Pushed => Stack.Count > 1;

	private bool HasSubBar => !OnDevice && !Pushed && SubTabs().Count > 1;

	private Rectangle Content
	{
		get
		{
			if (OnDevice)
			{
				return DeviceContent;
			}
			int stripGap = _compact ? 4 : 6;
			int bottomMargin = _compact ? 8 : 14;
			return HasSubBar || Pushed
				? new Rectangle(_strip.X, _strip.Bottom + stripGap, _strip.Width, _paper.Bottom - bottomMargin - (_strip.Bottom + stripGap))
				: new Rectangle(_strip.X, _strip.Y, _strip.Width, _paper.Bottom - bottomMargin - _strip.Y);
		}
	}

	private ShellPage Root() => _tab switch
	{
		Tab.Social => _social switch
		{
			SocialTab.Messenger => new MessengerPage(_ctx),
			SocialTab.Contacts => new VillagersPage(_ctx),
			SocialTab.Residents => new ResidentsPage(_ctx),
			SocialTab.Diary => new DiaryPage(_ctx),
			SocialTab.Gossip => new GossipPage(_ctx),
			SocialTab.Arcs => new ArcsPage(_ctx),
			SocialTab.Outings => new OutingsPage(_ctx),
			SocialTab.Partners => new PartnersPage(_ctx),
			_ => new LettersPage(_ctx)
		},
		Tab.World => _world switch
		{
			WorldTab.Market => new MarketPage(_ctx),
			WorldTab.Commissions => new CommissionsPage(_ctx),
			WorldTab.Ledger => new TownLedgerPage(_ctx),
			WorldTab.Help => new FarmHelpPage(_ctx),
			WorldTab.News => new NewsPage(_ctx),
			_ => new WorldPage(_ctx)
		},
		Tab.Apps => new AISV.UI.Apps.AppsPage(_ctx),
		Tab.Desk => new AISV.UI.Apps.DeskPage(_ctx, DeskSections),
		Tab.Settings => new SettingsPage(_ctx),
		_ => new TodayPage(_ctx)
	};

	private const int BoardH = 86;

	private const int CompactBoardH = 68;

	private int TopBoardHeight => _compact ? CompactBoardH : BoardH;

	private static int SeasonIndex() => Game1.currentSeason switch
	{
		"summer" => 1,
		"fall" => 2,
		"winter" => 3,
		_ => 0
	};

	private int _dateRoom;

	private bool _signIcons;

	private readonly string[] _signLabels = new string[Tabs.Length];

	private readonly int[] _signWordWidths = new int[Tabs.Length];

	private LocalizedContentManager.LanguageCode _signLang = (LocalizedContentManager.LanguageCode)(-1);

	private int _hangMoneyW;

	private int _hangDateW;

	private readonly List<ClickableComponent> _chromeFocusPool = new List<ClickableComponent>(20);

	private int _chromeFocusCursor;

	private void Layout()
	{
		int vw = Game1.uiViewport.Width, vh = Game1.uiViewport.Height;
		xPositionOnScreen = 0;
		yPositionOnScreen = 0;
		width = vw;
		height = vh;
		ModConfig cfg = _ctx.Config();
		_sizePercent = cfg.WindowPercent;
		_compact = cfg.CompactShell;
		_syncDotBounds = Rectangle.Empty;
		if (OnDevice)
		{
			LayoutDevice(vw, vh);
			return;
		}
		int margin = _compact ? 24 : 40;
		Point size = new Point(Math.Min(vw - margin, 1480 * _sizePercent / 100), Math.Min(vh - margin, 960 * _sizePercent / 100));
		_frame = new Rectangle(new Point((vw - size.X) / 2, (vh - size.Y) / 2), size);
		_paper = Hearth.Inflate(_frame, -Hearth.WindowBorder);
		Rectangle board = new Rectangle(_paper.X, _paper.Y, _paper.Width, TopBoardHeight);
		int crossSize = _compact ? 42 : 46;
		_crossBox = new Rectangle(board.Right - crossSize - 16, board.Center.Y - crossSize / 2, crossSize, crossSize);
		int stripSide = _compact ? 8 : 10;
		int stripTopGap = _compact ? 4 : 8;
		int stripH = _compact ? 44 : 50;
		_strip = new Rectangle(board.X + stripSide, board.Bottom + stripTopGap, board.Width - stripSide * 2, stripH);
		HangSigns(board);
	}

	/// <summary>页签按字数排开，夹在日期牌和金币牌之间；放不下就不要图标，再挤就缩留白并按比例截短。</summary>
	private void HangSigns(Rectangle board)
	{
		string moneyStr = Utility.getNumberWithCommas(Game1.player?.Money ?? 0);
		_hangMoneyW = (int)Math.Ceiling(Math.Max(Hearth.Width("9,999,999"), Hearth.Width(moneyStr)));
		_signLang = LocalizedContentManager.CurrentLanguageCode;
		int wordsSum = 0;
		for (int i = 0; i < Tabs.Length; i++)
		{
			string lbl = TabLabel(Tabs[i]);
			_signLabels[i] = lbl;
			int w = (int)Hearth.Width(lbl);
			_signWordWidths[i] = w;
			wordsSum += w;
		}
		int baseDateRoom = Math.Clamp(board.Width / 4, 170, 320);
		int to = _crossBox.X - 12 - (_hangMoneyW + 62) - 24;
		int totalSpan = to - (board.X + 16 + 8);
		int pad = 30;
		int bare = wordsSum + Tabs.Length * pad;
		int minSignGaps = (Tabs.Length - 1) * 4;
		int withIconsFree = Math.Max(baseDateRoom, totalSpan - (bare + Tabs.Length * 38 + minSignGaps));
		int bareFree = Math.Max(baseDateRoom, totalSpan - (bare + minSignGaps));
		string topLine = ShellText.TopLine();
		_hangDateW = (int)Math.Ceiling(Hearth.Width(topLine, 0.82f)) + 34;
		int availFree = _hangDateW <= withIconsFree ? withIconsFree : bareFree;
		_dateRoom = Math.Clamp(Math.Max(baseDateRoom, Math.Min(_hangDateW, Math.Min(420, availFree))), 170, 420);
		int from = board.X + 16 + _dateRoom + 8;
		int avail = Math.Max(Tabs.Length * 44, to - from);
		_signIcons = bare + Tabs.Length * 38 <= avail;
		if (!_signIcons && bare > avail)
		{
			pad = Math.Clamp((avail - wordsSum) / Tabs.Length, 10, 30);
			int minGaps = (Tabs.Length - 1) * 2;
			if (wordsSum + Tabs.Length * pad + minGaps > avail)
			{
				int targetTextTotal = Math.Max(Tabs.Length * 24, avail - minGaps - Tabs.Length * pad);
				int origSum = Math.Max(1, wordsSum);
				wordsSum = 0;
				for (int i = 0; i < Tabs.Length; i++)
				{
					int maxWordW = Math.Max(24, _signWordWidths[i] * targetTextTotal / origSum);
					string truncated = Hearth.Truncate(_signLabels[i], maxWordW);
					_signLabels[i] = truncated;
					int tw = (int)Hearth.Width(truncated);
					_signWordWidths[i] = tw;
					wordsSum += tw;
				}
			}
		}
		int total = wordsSum + Tabs.Length * pad + (_signIcons ? Tabs.Length * 38 : 0);
		int gap = Math.Clamp((avail - total) / (Tabs.Length + 1), 2, 22);
		int x = from + Math.Max(0, (avail - total - gap * (Tabs.Length - 1)) / 2);
		int signY = board.Y + (_compact ? 12 : 17);
		int signH = _compact ? 44 : 52;
		_signs.Clear();
		for (int i = 0; i < Tabs.Length; i++)
		{
			int wide = _signWordWidths[i] + pad + (_signIcons ? 38 : 0);
			_signs.Add(new Rectangle(x, signY, wide, signH));
			x += wide + gap;
		}
	}

	/// <summary>有伴侣才显示"伴侣"。</summary>
	private void FillSocialTabs(List<SocialTab> dest)
	{
		dest.Clear();
		for (int i = 0; i < SocialTabs.Length; i++)
		{
			dest.Add(SocialTabs[i]);
		}
		if (_ctx.Stories?.Partners().Count > 0)
		{
			dest.Add(SocialTab.Partners);
		}
	}

	private SocialTab[] SocialTabsNow()
	{
		FillSocialTabs(_socialTabsScratch);
		return _socialTabsScratch.ToArray();
	}

	/// <summary>市场、委托、同伴模块关着时对应的子页签不显示。</summary>
	private void FillWorldTabs(List<WorldTab> dest)
	{
		dest.Clear();
		dest.Add(WorldTab.Village);
		if (_ctx.Market?.Enabled == true)
		{
			dest.Add(WorldTab.Market);
		}
		if ((_ctx.Commissions?.Enabled == true || _ctx.Errands?.Enabled == true) && (StardewModdingAPI.Context.IsMainPlayer || _ctx.Commissions?.Net?.Linked == true))
		{
			dest.Add(WorldTab.Commissions);
		}
		if (_ctx.Ledger?.Usable == true)
		{
			dest.Add(WorldTab.Ledger);
		}
		if (_ctx.FarmHelp?.Usable == true || _ctx.FarmHelp?.Enabled == true && _ctx.Meetups?.Upcoming().Count > 0)
		{
			dest.Add(WorldTab.Help);
		}
		if (_ctx.News?.Enabled == true)
		{
			dest.Add(WorldTab.News);
		}
	}

	private WorldTab[] WorldTabs()
	{
		FillWorldTabs(_worldTabsScratch);
		return _worldTabsScratch.ToArray();
	}

	private bool WorldTabEnabled(WorldTab world)
	{
		FillWorldTabs(_worldTabsScratch);
		for (int i = 0; i < _worldTabsScratch.Count; i++)
		{
			if (_worldTabsScratch[i] == world)
			{
				return true;
			}
		}
		return false;
	}

	private int SubTabSig()
	{
		if (_tab == Tab.Social)
		{
			FillSocialTabs(_socialTabsScratch);
			return 100 + _socialTabsScratch.Count;
		}
		if (_tab == Tab.World)
		{
			FillWorldTabs(_worldTabsScratch);
			int mask = 0;
			for (int i = 0; i < _worldTabsScratch.Count; i++)
			{
				mask |= 1 << (int)_worldTabsScratch[i];
			}
			return 200 + mask;
		}
		return 0;
	}

	/// <summary>当前大页签下面的子页签：位置、名字、选没选中、切过去。</summary>
	private List<(Rectangle Bounds, string Label, bool Selected, Action Select)> SubTabs()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		int sig = SubTabSig();
		if (_subCacheTab == _tab && _subCacheSocial == _social && _subCacheWorld == _world && _subCacheStrip == _strip && _subCacheLang == lang && _subCacheSig == sig)
		{
			return _subTabsCache;
		}
		_subCacheTab = _tab;
		_subCacheSocial = _social;
		_subCacheWorld = _world;
		_subCacheStrip = _strip;
		_subCacheLang = lang;
		_subCacheSig = sig;
		_subTabsCache.Clear();

		_subTabScratch.Clear();
		if (_tab == Tab.Social)
		{
			FillSocialTabs(_socialTabsScratch);
			for (int i = 0; i < _socialTabsScratch.Count; i++)
			{
				SocialTab t = _socialTabsScratch[i];
				_subTabScratch.Add((SubLabel(t), t == _social, () => Switch(Tab.Social, t, _world)));
			}
		}
		else if (_tab == Tab.World)
		{
			FillWorldTabs(_worldTabsScratch);
			for (int i = 0; i < _worldTabsScratch.Count; i++)
			{
				WorldTab t = _worldTabsScratch[i];
				_subTabScratch.Add((WorldLabel(t), t == _world, () => Switch(Tab.World, _social, t)));
			}
		}
		if (_subTabScratch.Count == 0)
		{
			return _subTabsCache;
		}
		// 放不下时（比如英文）先缩留白，再缩字。整排居中。
		const int gap = 6;
		float textW = 0f;
		for (int i = 0; i < _subTabScratch.Count; i++)
		{
			textW += Hearth.Width(_subTabScratch[i].Label);
		}
		int room = _strip.Width - 12 - _subTabScratch.Count * gap;
		int pad = Math.Clamp((room - (int)textW) / _subTabScratch.Count, 16, 40);
		_subScale = Math.Clamp((room - pad * _subTabScratch.Count) / Math.Max(1f, textW), 0.6f, 1f);
		_subTabWidths.Clear();
		int totalW = 0;
		for (int i = 0; i < _subTabScratch.Count; i++)
		{
			int w = (int)(Hearth.Width(_subTabScratch[i].Label) * _subScale) + pad;
			_subTabWidths.Add(w);
			totalW += w;
		}
		int x = _strip.X + (_strip.Width - totalW - gap * Math.Max(0, _subTabWidths.Count - 1)) / 2;
		for (int i = 0; i < _subTabScratch.Count; i++)
		{
			_subTabsCache.Add((new Rectangle(x, _strip.Y, _subTabWidths[i], _strip.Height - 2), _subTabScratch[i].Label, _subTabScratch[i].Selected, _subTabScratch[i].Select));
			x += _subTabWidths[i] + gap;
		}
		return _subTabsCache;
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void update(GameTime time)
	{
		base.update(time);
		ModConfig cfg = _ctx.Config();
		if (_bootLeft > 0)
		{
			_bootLeft -= time.ElapsedGameTime.TotalSeconds;
			if (_bootLeft <= 0)
			{
				Game1.playSound("crystal");
			}
			return;
		}
		if (cfg.WindowPercent != _sizePercent || cfg.CompactShell != _compact)
		{
			Layout();
		}
		Page.Tick();
	}

	public override void draw(SpriteBatch b)
	{
		ModConfig cfg = _ctx.Config();
		string prevSkin = Hearth.PushSkin(cfg.ShellSkin);
		try
		{
			if (OnDevice)
			{
				DrawDevice(b);
				SyncGamepadFocus();
				return;
			}
			if (cfg.WindowPercent != _sizePercent || cfg.CompactShell != _compact)
			{
				Layout();
			}
			b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.45f);
			FrameDecor.DrawDrift(b, Game1.uiViewport.Width, Game1.uiViewport.Height);
			Hearth.WoodFrame(b, _frame);
			DrawTopBar(b);
			if (Pushed)
			{
				DrawPageHeader(b);
			}
			else if (HasSubBar)
			{
				DrawSubBar(b);
			}
			Rectangle content = Content;
			Hearth.Paper(b, content);
			FrameDecor.PaperMarks(b, content, cfg.CompactShell);
			_hits.Clear();
			Page.Draw(b, content, _hits);
			SyncGamepadFocus();
			double elapsed = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
			FrameDecor.DrawFrame(b, _frame, SeasonIndex(), elapsed, cfg.CompactShell);
			DrawStatusPill(b, cfg);
			DrawNotice(b, content);
			DrawSyncTooltip(b);
			drawMouse(b);
		}
		finally
		{
			Hearth.UseSkin(prevSkin);
		}
	}

	private void DrawStatusPill(SpriteBatch b, ModConfig cfg)
	{
		bool immersion = cfg.ImmersionMode;
		NoticeDndMode dnd = ShellLayout.ParseDndMode(cfg.NoticeMode);
		if (!immersion && dnd == NoticeDndMode.All)
		{
			return;
		}
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_pillText.Length == 0 || _pillImmersion != immersion || _pillDnd != dnd || _pillLang != lang)
		{
			_pillImmersion = immersion;
			_pillDnd = dnd;
			_pillLang = lang;
			string immText = immersion ? Tr.Get("shell.status.immersion", "沉浸模式") : "";
			string dndText = dnd switch
			{
				NoticeDndMode.StrongOnly => Tr.Get("shell.status.noticeStrongOnly", "提示：仅重要"),
				NoticeDndMode.Off => Tr.Get("shell.status.noticeOff", "提示：已关闭"),
				_ => ""
			};
			_pillText = immText.Length > 0 && dndText.Length > 0 ? immText + " · " + dndText : immText.Length > 0 ? immText : dndText;
		}
		if (_pillText.Length == 0)
		{
			return;
		}
		int maxW = Math.Max(120, _frame.Width - 120);
		string shown = Hearth.Truncate(_pillText, maxW - 20, 0.72f);
		int pillW = Hearth.TagWidth(shown, 0.72f) + 4;
		int pillH = Hearth.LineHeight(0.72f) + 6;
		int pillX = _frame.Right - pillW - 48;
		int pillY = Math.Min(Game1.uiViewport.Height - pillH - 4, _frame.Bottom - pillH / 2 - 4);
		Rectangle pill = new Rectangle(pillX, pillY, pillW, pillH);
		Color fill = immersion ? Hearth.LeafDeep : Hearth.Bark;
		Color edge = immersion ? Hearth.Leaf : Hearth.Amber;
		Hearth.Bordered(b, pill, fill, edge, 8, 2);
		Hearth.InkMiddle(b, shown, pill, Hearth.FrameInk, 0.72f);
	}

	/// <summary>提示挂在纸面上方，像一块临时的小木牌。</summary>
	private void DrawNotice(SpriteBatch b, Rectangle content)
	{
		if (_notice.Length == 0 || Game1.ticks >= _noticeUntil)
		{
			return;
		}
		string text = Hearth.Truncate(_notice, content.Width - 70, 0.82f);
		int wide = (int)Hearth.Width(text, 0.82f) + 40;
		Rectangle sign = new Rectangle(content.Center.X - wide / 2, content.Y + 14, wide, 46);
		Hearth.Fill(b, new Rectangle(sign.X + 12, content.Y, 4, 16), Hearth.Bark);
		Hearth.Fill(b, new Rectangle(sign.Right - 16, content.Y, 4, 16), Hearth.Bark);
		Hearth.Plate(b, sign, Hearth.AmberPale);
		Hearth.InkMiddle(b, text, sign, Hearth.Quill, 0.82f);
	}

	/// <summary>顶上是一条木板：左边日期牌，中间挂着的页签，右边金币牌和关闭按钮。</summary>
	private void DrawTopBar(SpriteBatch b)
	{
		Rectangle top = new Rectangle(_paper.X, _paper.Y, _paper.Width, TopBoardHeight);
		Hearth.Fill(b, top, Hearth.Timber);
		for (int y = top.Y, row = 0; y < top.Bottom; y += 21, row++)
		{
			Hearth.Fill(b, new Rectangle(top.X, y, top.Width, 2), Hearth.Sapling * 0.6f);
			int seamY = Math.Min(top.Bottom - 2, y + 19);
			Hearth.Fill(b, new Rectangle(top.X, seamY, top.Width, 2), Hearth.Bark * 0.7f);
			int jointH = Math.Max(0, seamY - (y + 2));
			if (jointH > 0)
			{
				for (int x = top.X + 40 + row * 137 % 180; x < top.Right; x += 260)
				{
					Hearth.Fill(b, new Rectangle(x, y + 2, 2, jointH), Hearth.Bark * 0.5f);
				}
			}
		}
		Hearth.Fill(b, new Rectangle(top.X, top.Bottom, top.Width, 4), Hearth.Bark);
		Hearth.Fill(b, new Rectangle(top.X, top.Bottom + 4, top.Width, 6), Hearth.Bark * 0.22f);
		FrameDecor.Lantern(b, top.X + 6, top.Bottom - 2);
		FrameDecor.Lantern(b, top.Right - 26, top.Bottom - 2);
		int plaqueY = top.Y + (_compact ? 12 : 18);
		int plaqueH = _compact ? 44 : 48;
		string money = Utility.getNumberWithCommas(Game1.player?.Money ?? 0);
		string topLine = ShellText.TopLine();
		int needDateW = (int)Math.Ceiling(Hearth.Width(topLine, 0.82f)) + 34;
		if (_signLang != LocalizedContentManager.CurrentLanguageCode || (int)Math.Ceiling(Hearth.Width(money)) > _hangMoneyW || needDateW > _hangDateW)
		{
			HangSigns(top);
		}
		string left = Hearth.Truncate(topLine, _dateRoom - 32, 0.82f);
		Plaque(b, new Rectangle(top.X + 16, plaqueY, (int)Hearth.Width(left, 0.82f) + 32, plaqueH), left, 0.82f);
		for (int i = 0; i < Tabs.Length; i++)
		{
			Hearth.HangingSign(b, _signs[i], _signLabels[i], Tabs[i] == _tab, Hearth.Hover(_signs[i]), _signIcons ? TabIcon(Tabs[i]) : null);
		}
		int moneyW = (int)Hearth.Width(money) + 62;
		Rectangle purse = new Rectangle(_crossBox.X - 12 - moneyW, plaqueY, moneyW, plaqueH);
		Plaque(b, purse, "", 1f);
		FrameDecor.Coin(b, purse.X + 14, purse.Center.Y - 15, 3);
		Hearth.Ink(b, money, new Vector2(purse.X + 46, purse.Center.Y - Hearth.LineHeight() / 2 + 2), new Color(120, 44, 10));
		DrawSyncDot(b, purse.X - 14, plaqueY + (plaqueH - 6) / 2);
		Hearth.CrossPlate(b, _crossBox, Hearth.Hover(_crossBox));
	}

	private static PixelArt TabIcon(Tab t) => t switch
	{
		Tab.Social => AISV.UI.Apps.DeskIcons.Villagers,
		Tab.World => AISV.UI.Apps.DeskIcons.Market,
		Tab.Apps => AISV.UI.Apps.AppIcons.Junimo,
		Tab.Settings => AISV.UI.Apps.DeskIcons.Settings,
		_ => AISV.UI.Apps.DeskIcons.Today
	};

	private static void Plaque(SpriteBatch b, Rectangle r, string text, float scale)
	{
		Hearth.Plate(b, r, new Color(255, 234, 186));
		Hearth.InkMiddle(b, text, r, Hearth.Quill, scale);
	}

	private void DrawSubBar(SpriteBatch b)
	{
		List<(Rectangle Bounds, string Label, bool Selected, Action Select)> subTabs = SubTabs();
		for (int i = 0; i < subTabs.Count; i++)
		{
			(Rectangle r, string label, bool selected, _) = subTabs[i];
			Hearth.PaperTab(b, r, label, selected, Hearth.Hover(r), _subScale);
		}
		Hearth.HLine(b, _strip.X, _strip.Bottom, _strip.Width, Hearth.Seam);
	}

	/// <summary>页头是一条面包屑：回去的木牌，后面跟着这一页的名字。</summary>
	private void DrawPageHeader(SpriteBatch b)
	{
		if (_tab == Tab.World)
		{
			FillWorldTabs(_worldTabsScratch);
		}
		string crumb = OnDevice && !Pushed ? Tr.Get("desk.start", "主屏") : _tab switch
		{
			Tab.Social => SubLabel(_social),
			Tab.World when _worldTabsScratch.Count > 1 => WorldLabel(_world),
			Tab.Desk => Tr.Get("desk.start", "主屏"),
			_ => TabLabel(_tab)
		};
		if (OnDevice)
		{
			Hearth.Fill(b, _strip, Hearth.ParchmentDeep);
		}
		int retTop = _strip.Height <= 44 ? 2 : 3;
		int retPadH = _strip.Height <= 44 ? 6 : 10;
		const int arrowPad = 24;
		int retW = Math.Min((int)Hearth.Width(crumb, 0.8f) + arrowPad + 26, Math.Max(120, _strip.Width / 2));
		_returnBox = new Rectangle(_strip.X + 4, _strip.Y + retTop, retW, _strip.Height - retPadH);
		bool retHover = Hearth.Hover(_returnBox);
		int lift = retHover ? 2 : 0;
		Hearth.PressPlate(b, _returnBox, "", hover: retHover, scale: 0.8f);
		Hearth.Chevron(b, new Vector2(_returnBox.X + 15, _returnBox.Center.Y - lift), left: true, Hearth.Quill);
		Rectangle retTextBox = new Rectangle(_returnBox.X + arrowPad, _returnBox.Y - lift, Math.Max(16, _returnBox.Width - arrowPad - 10), _returnBox.Height);
		Hearth.InkMiddle(b, Hearth.Truncate(crumb, retTextBox.Width, 0.8f), retTextBox, Hearth.Quill, 0.8f);
		int titleX = _returnBox.Right + 18;
		Hearth.InkBold(b, Hearth.Truncate(TitleNow, _strip.Right - titleX - 12, 1f), new Vector2(titleX, _strip.Center.Y - Hearth.LineHeight(1f) / 2), Hearth.Quill, 1f);
		Hearth.Dotted(b, _strip.X, _strip.Bottom - 2, _strip.Width);
	}

	private static string TabLabel(Tab t) => t switch
	{
		Tab.Social => Tr.Get("shell.tab.social", "社交"),
		Tab.World => Tr.Get("shell.tab.world", "世界"),
		Tab.Apps => Tr.Get("shell.tab.apps", "应用"),
		Tab.Settings => Tr.Get("shell.tab.settings", "设置"),
		_ => Tr.Get("shell.tab.today", "今日")
	};

	private static string SubLabel(SocialTab t) => t switch
	{
		SocialTab.Messenger => Tr.Get("shell.sub.messenger", "信使"),
		SocialTab.Contacts => Tr.Get("shell.sub.villagers", "村民"),
		SocialTab.Residents => Tr.Get("shell.sub.residents", "居民群"),
		SocialTab.Diary => Tr.Get("shell.sub.diary", "日记"),
		SocialTab.Gossip => Tr.Get("shell.sub.gossip", "八卦"),
		SocialTab.Arcs => Tr.Get("shell.sub.arcs", "小剧场"),
		SocialTab.Outings => Tr.Get("shell.sub.outings", "出游"),
		SocialTab.Partners => Tr.Get("shell.sub.partners", "伴侣"),
		_ => Tr.Get("shell.sub.letters", "信件")
	};

	private static string WorldLabel(WorldTab t) => t switch
	{
		WorldTab.Market => Tr.Get("shell.sub.market", "市场"),
		WorldTab.Commissions => Tr.Get("shell.sub.commissions", "委托"),
		WorldTab.Ledger => Tr.Get("shell.sub.ledger", "账本"),
		WorldTab.Help => Tr.Get("shell.sub.help", "帮工"),
		WorldTab.News => Tr.Get("shell.sub.news", "周报"),
		_ => Tr.Get("shell.sub.village", "村民之间")
	};

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		if (_bootLeft > 0)
		{
			_bootLeft = 0;
			Game1.playSound("crystal");
			return;
		}
		if (OnDevice && _home.Contains(x, y))
		{
			Page.StepBack();
			if (Page.CanLeave())
			{
				if (!OnDesk)
				{
					Open(Tab.Desk);
				}
				ReloadPage(Page);
			}
			return;
		}
		if (_crossBox.Contains(x, y))
		{
			if (!Page.CanLeave())
			{
				return;
			}
			Game1.playSound("bigDeSelect");
			exitThisMenu(playSound: false);
			return;
		}
		for (int i = 0; i < _signs.Count; i++)
		{
			if (_signs[i].Contains(x, y))
			{
				if (Page.CanLeave())
				{
					Switch(Tabs[i], _social, _world);
				}
				return;
			}
		}
		if (CanGoBack && _returnBox.Contains(x, y))
		{
			if (Page.StepBack())
			{
				return;
			}
			if (Page.CanLeave())
			{
				Back();
			}
			return;
		}
		if (HasSubBar)
		{
			List<(Rectangle Bounds, string Label, bool Selected, Action Select)> subTabs = SubTabs();
			for (int i = 0; i < subTabs.Count; i++)
			{
				(Rectangle r, _, _, Action select) = subTabs[i];
				if (r.Contains(x, y))
				{
					select();
					return;
				}
			}
		}
		_hits.Click(x, y);
	}

	public override void leftClickHeld(int x, int y)
	{
		base.leftClickHeld(x, y);
		if (Game1.textEntry != null || _bootLeft > 0 || Page.ModalActive)
		{
			return;
		}
		Page.OnLeftClickHeld(x, y);
	}

	public override void releaseLeftClick(int x, int y)
	{
		base.releaseLeftClick(x, y);
		Page.OnReleaseLeftClick(x, y);
	}

	public override bool overrideSnappyMenuCursorMovementBan() => true;

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (!Page.StepBack() && CanGoBack && Page.CanLeave())
		{
			Back();
		}
	}

	public override void receiveScrollWheelAction(int direction) => Page.Scroll(direction);

	public override void receiveKeyPress(Keys key)
	{
		if (Page.KeyPress(key))
		{
			return;
		}
		if (Page.CapturesKeys && key != Keys.Escape)
		{
			return;
		}
		if (key == Keys.Escape && Page.StepBack())
		{
			return;
		}
		if (key == Keys.Escape || Game1.options.doesInputListContain(Game1.options.menuButton, key))
		{
			if (!Page.CanLeave())
			{
				return;
			}
			if (CanGoBack && key == Keys.Escape)
			{
				Back();
				return;
			}
			exitThisMenu();
		}
	}

	public override void populateClickableComponentList()
	{
		allClickableComponents ??= new List<ClickableComponent>(64);
		allClickableComponents.Clear();
		_chromeFocusCursor = 0;

		ShellPage page = Page;
		IReadOnlyList<ClickableComponent>? pageFocus = page.FocusComponents;
		if (!page.ModalActive)
		{
			if (OnDevice)
			{
				if (_home != Rectangle.Empty)
				{
					allClickableComponents.Add(NextChromeComponent(85022, _home, "shell_home"));
				}
			}
			else
			{
				for (int i = 0; i < _signs.Count; i++)
				{
					allClickableComponents.Add(NextChromeComponent(85000 + i, _signs[i], i < ShellTabFocusNames.Length ? ShellTabFocusNames[i] : "shell_tab"));
				}
				if (HasSubBar)
				{
					List<(Rectangle Bounds, string Label, bool Selected, Action Select)> subTabs = SubTabs();
					for (int i = 0; i < subTabs.Count; i++)
					{
						allClickableComponents.Add(NextChromeComponent(85100 + i, subTabs[i].Bounds, i < ShellSubFocusNames.Length ? ShellSubFocusNames[i] : "shell_sub"));
					}
				}
			}
			if (CanGoBack && _returnBox != Rectangle.Empty)
			{
				allClickableComponents.Add(NextChromeComponent(85020, _returnBox, "shell_back"));
			}
			if (_crossBox != Rectangle.Empty)
			{
				allClickableComponents.Add(NextChromeComponent(85021, _crossBox, "shell_close"));
			}
		}

		if (pageFocus != null)
		{
			for (int i = 0; i < pageFocus.Count; i++)
			{
				allClickableComponents.Add(pageFocus[i]);
			}
		}
	}

	private ClickableComponent NextChromeComponent(int id, Rectangle bounds, string name)
	{
		ClickableComponent cc;
		if (_chromeFocusCursor < _chromeFocusPool.Count)
		{
			cc = _chromeFocusPool[_chromeFocusCursor];
			cc.bounds = bounds;
			cc.name = name;
		}
		else
		{
			cc = new ClickableComponent(bounds, name);
			_chromeFocusPool.Add(cc);
		}
		_chromeFocusCursor++;
		cc.myID = id;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		return cc;
	}

	private void SyncGamepadFocus()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		populateClickableComponentList();
		if (prevId >= 0)
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && allClickableComponents.Count > 0 && Game1.options.gamepadControls && Game1.options.SnappyMenus && !Game1.lastCursorMotionWasMouse)
		{
			snapToDefaultClickableComponent();
		}
	}

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			populateClickableComponentList();
		}
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			return;
		}
		IReadOnlyList<ClickableComponent>? pageFocus = Page.FocusComponents;
		currentlySnappedComponent = pageFocus is { Count: > 0 } ? pageFocus[0] : allClickableComponents[0];
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus && !Game1.lastCursorMotionWasMouse)
		{
			snapCursorToCurrentSnappedComponent();
		}
	}

	public override void applyMovementKey(int direction)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			populateClickableComponentList();
		}
		if (currentlySnappedComponent == null && allClickableComponents != null && allClickableComponents.Count > 0)
		{
			snapToDefaultClickableComponent();
			return;
		}
		base.applyMovementKey(direction);
	}

	public override void receiveGamePadButton(Buttons b)
	{
		if (Game1.textEntry != null || Page.OnGamepadButton(b))
		{
			return;
		}
		if (b == Buttons.B)
		{
			receiveKeyPress(Keys.Escape);
			return;
		}
		IReadOnlyList<ClickableComponent>? pageFocus = Page.FocusComponents;
		if (pageFocus is { Count: > 0 })
		{
			if (b is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight)
			{
				if (!Game1.options.SnappyMenus)
				{
					int dir = b switch { Buttons.DPadUp => 0, Buttons.DPadRight => 1, Buttons.DPadDown => 2, _ => 3 };
					applyMovementKey(dir);
					snapCursorToCurrentSnappedComponent();
				}
				return;
			}
			if (b == Buttons.A)
			{
				if (currentlySnappedComponent == null)
				{
					snapToDefaultClickableComponent();
				}
				else if (!Game1.lastCursorMotionWasMouse && !currentlySnappedComponent.bounds.Contains(Game1.getMouseX(), Game1.getMouseY()))
				{
					snapCursorToCurrentSnappedComponent();
				}
				return;
			}
		}
		if (b == Buttons.DPadUp)
		{
			Page.Scroll(1);
		}
		else if (b == Buttons.DPadDown)
		{
			Page.Scroll(-1);
		}
		else if (!OnDevice && !Page.ModalActive && (b == Buttons.LeftShoulder || b == Buttons.RightShoulder) && Page.CanLeave())
		{
			int i = Array.IndexOf(Tabs, _tab) + (b == Buttons.RightShoulder ? 1 : -1);
			Switch(Tabs[(i + Tabs.Length) % Tabs.Length], _social, _world);
		}
	}

	protected override void cleanupBeforeExit()
	{
		foreach (Stack<ShellPage> s in _stacks.Values)
		{
			foreach (ShellPage p in s)
			{
				p.Closed();
			}
		}
		base.cleanupBeforeExit();
	}

	private bool Switch(Tab tab, SocialTab social, WorldTab world)
	{
		if (!WorldTabEnabled(world))
		{
			world = WorldTab.Village;
		}
		if (tab == _tab && social == _social && world == _world)
		{
			return false;
		}
		Page.Closed();
		_tab = tab;
		_social = social;
		_world = world;
		if (!OnDevice)
		{
			_lastTab = tab;
			_lastSocial = social;
			_lastWorld = world;
		}
		Game1.playSound("smallSelect");
		_hits.Clear();
		ReloadPage(Page);
		NoteTab();
		return true;
	}

	private static string DisabledWorldNotice(WorldTab world) => world switch
	{
		WorldTab.Market => Tr.Get("desk.wb.marketOff", "市场行情暂未开启，或明日早间更新。"),
		WorldTab.News => Tr.Get("news.ad.disabled", "《鹈鹕镇周报》未开启。"),
		WorldTab.Commissions => Tr.Get("commissionsPage.errandsOff", "给村民发委托没开。"),
		WorldTab.Ledger => Tr.Get("townLedger.off", "村民账本没开。"),
		_ => WorldLabel(world) + " · " + Tr.Get("compat.kind.off", "你关了")
	};

	void IShellHost.Push(ShellPage page)
	{
		AISV.Core.Ai.UsageNote.Note("page." + page.GetType().Name);
		page.Host = this;
		Stack.Push(page);
		_hits.Clear();
		Game1.playSound("bigSelect");
		ReloadPage(page);
	}

	public void Back()
	{
		if (!Pushed)
		{
			if (OnDevice && _tab != Tab.Desk)
			{
				Switch(Tab.Desk, _social, _world);
			}
			return;
		}
		Stack.Pop().Closed();
		_hits.Clear();
		Game1.playSound("shwip");
		ReloadPage(Page);
	}

	/// <summary>调试用：在"应用"里打开一个应用。</summary>
	public void OpenApp(string id)
	{
		if (string.Equals(id?.Trim(), "studio", StringComparison.OrdinalIgnoreCase))
		{
			OpenPersonaStudio();
			return;
		}
		Open(Tab.Apps);
		if (Page is AISV.UI.Apps.AppsPage apps)
		{
			apps.OpenById(id!);
		}
	}

	public void Notice(string text)
	{
		_notice = ShellText.Clean(text);
		_noticeUntil = Game1.ticks + 240;
	}

	/// <summary>打开设置下的我的设定。</summary>
	public void OpenProfile(bool welcome = false)
	{
		Open(Tab.Settings);
		((IShellHost)this).Push(new ProfilePage(_ctx, welcome));
	}

	/// <summary>打开玩法预设；firstRun = 第一次进存档自动弹出（多一个“保持现在的设置”，选完退回）。</summary>
	public void OpenPreset(bool firstRun = false)
	{
		Open(Tab.Settings);
		((IShellHost)this).Push(new PresetPage(_ctx, firstRun));
	}

	public void OpenAiStatus(bool runTrafficLightCheck = false)
	{
		Open(Tab.Settings);
		AiStatusPage page = new AiStatusPage(_ctx);
		((IShellHost)this).Push(page);
		if (runTrafficLightCheck)
		{
			page.RunSelfCheckNow();
		}
	}

	public void OpenPersonaStudio(int tab = 0, bool triggerSampleTrial = false, bool triggerIdCard = false, CustomNpcDraft? initialDraft = null)
	{
		Open(Tab.Settings);
		PersonaStudioPage studio = new PersonaStudioPage(_ctx, initialDraft);
		studio.SelectTab((PersonaStudioPage.StudioTab)Math.Clamp(tab, 0, 3));
		((IShellHost)this).Push(studio);
		if (triggerSampleTrial)
		{
			studio.TriggerSampleTrialChat();
		}
		if (triggerIdCard)
		{
			studio.TriggerExportIdCard();
		}
	}

	public void OpenNpcCompat()
	{
		Open(Tab.Settings);
		((IShellHost)this).Push(new NpcCompatPage(_ctx));
	}

	/// <summary>打开村庄关系网，并切到指定模式（0=关系图谱 / 1=大事记回放 / 2=心愿与救场）与人物聚焦。</summary>
	public void OpenVillageMap(int mode = 0, string? person = null)
	{
		Open(Tab.Apps);
		if (Page is AISV.UI.Apps.AppsPage apps && !apps.OpenById("web"))
		{
			((IShellHost)this).Push(new AISV.UI.Apps.VillageMapPage(_ctx));
		}
		else if (Page is not AISV.UI.Apps.VillageMapPage)
		{
			((IShellHost)this).Push(new AISV.UI.Apps.VillageMapPage(_ctx));
		}
		if (Page is AISV.UI.Apps.VillageMapPage map)
		{
			map.SetMode(mode, person);
			ReloadPage(map);
		}
	}

	/// <summary>打开家庭成长手账，并切到指定页签（0 = 成长档案，1 = 家庭手账，2 = 亲子拍立得）。</summary>
	public void OpenFamilyJournal(int tab = 0)
	{
		Open(Tab.Apps);
		if (Page is AISV.UI.Apps.AppsPage apps && !apps.OpenById("family_journal"))
		{
			((IShellHost)this).Push(new AISV.UI.Apps.FamilyJournalPage(_ctx, tab));
		}
		else if (Page is not AISV.UI.Apps.FamilyJournalPage)
		{
			((IShellHost)this).Push(new AISV.UI.Apps.FamilyJournalPage(_ctx, tab));
		}
		if (Page is AISV.UI.Apps.FamilyJournalPage journal)
		{
			journal.SetTab(tab);
			ReloadPage(journal);
		}
	}

	public void OpenVillagerDiary(string npc)
	{
		Open(Tab.Social, SocialTab.Contacts);
		((IShellHost)this).Push(new VillagerDiaryBook(_ctx, npc));
	}

	public void OpenVillagerIdCard(string npcName, IdCardExportResult result)
	{
		VillagersPage.Focus = npcName;
		Open(Tab.Social, SocialTab.Contacts);
		if (Page is VillagersPage vp)
		{
			vp.ShowIdCardModal(npcName, result);
		}
	}

	/// <summary>打开一位村民的家当；loan 为真时直接到借钱。</summary>
	public void OpenLedger(string npc, bool loan = false)
	{
		Open(Tab.World, world: WorldTab.Ledger);
		((IShellHost)this).Push(new LedgerPage(_ctx, npc, loan ? LedgerPage.View.Loan : LedgerPage.View.Carried));
	}

	/// <summary>下次打开委托页时直接看"我发的"。</summary>
	public static void ShowMyErrands() => CommissionsPage.ShowMine = true;

	/// <summary>托一位村民办事；<paramref name="inline"/> 不为空时他当面回答。</summary>
	public void OpenErrand(string npc, Func<AISV.Core.World.Errands.Errand, AISV.Core.World.Errands.ErrandReply, bool>? inline = null)
	{
		CommissionsPage.ShowMine = true;
		Open(Tab.World, world: WorldTab.Commissions);
		((IShellHost)this).Push(new ErrandFormPage(_ctx, npc, inline));
	}

	/// <summary>最上面的委托表单还在等这件委托的当面回话。</summary>
	public bool IsAwaiting(string errandId) => Page is ErrandFormPage f && f.Awaits(errandId);

	/// <summary>调试用：打开村民角色卡。</summary>
	public void OpenCards()
	{
		Open(Tab.Settings);
		((IShellHost)this).Push(new CardsPage(_ctx));
	}

	public void Open(Tab tab, SocialTab social = SocialTab.Letters, WorldTab? world = null)
	{
		bool popped = Pushed;
		while (Pushed)
		{
			Stack.Pop().Closed();
		}
		if (tab == Tab.World && world is WorldTab requested && !WorldTabEnabled(requested))
		{
			Notice(DisabledWorldNotice(requested));
		}
		bool switched = Switch(tab, social, world ?? _world);
		if (popped && !switched)
		{
			ReloadPage(Page);
		}
	}


}
