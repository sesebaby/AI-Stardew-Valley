using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Text;
using AISV.UI.Persona;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>应用：读取 AI 与村庄数据的小应用集合；精简模式下按三层文件夹折叠展示。</summary>
internal sealed class AppsPage : ShellPage
{
	internal sealed record App(string Id, PixelArt Icon, Color Tint, string Name, Func<string> Summary, Action Open);

	private sealed class WrappedCache
	{
		public string Raw = "";
		public int Width;
		public readonly List<string> Lines = new List<string>(2);
	}

	private readonly Scroller _scroll = new Scroller();

	private readonly List<App> _apps;

	private readonly List<App> _coreApps;

	private readonly List<App> _visiblePrimary = new List<App>(8);

	private readonly List<App> _visibleTown = new List<App>(16);

	private readonly List<App> _visibleUtil = new List<App>(16);

	private readonly List<App> _visibleFlat = new List<App>(28);

	private readonly Dictionary<string, string> _summaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, WrappedCache> _wrapped = new Dictionary<string, WrappedCache>(StringComparer.OrdinalIgnoreCase);

	private Rectangle _view;

	private DateTime _refreshed = DateTime.MinValue;

	private bool _coreOpen = true;

	private bool _townOpen;

	private bool _utilOpen;

	private int _hiddenSig = int.MinValue;

	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);

	private int _subWrapW = -1;

	private LocalizedContentManager.LanguageCode _subWrapLang = (LocalizedContentManager.LanguageCode)(-1);

	private readonly List<string> _subLines = new List<string>(2);

	public AppsPage(ShellContext ctx) : base(ctx)
	{
		_apps = new List<App>
		{
			new App("messenger", AppIcons.Messenger, Hearth.LeafPale, Tr.Get("apps.messenger", "信使"), MessengerSummary, () => Host.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Messenger)),
			new App("where", AppIcons.Where, Hearth.Parchment, Tr.Get("apps.where", "大家都在哪"), WhereSummary, () => Host.Push(new WhereaboutsPage(Ctx))),
			new App("mood", AppIcons.Mood, Hearth.Honey, Tr.Get("apps.mood", "心情预报"), MoodSummary, () => Host.Push(new MoodForecastPage(Ctx))),
			new App("pelican", AppIcons.Pelican, Hearth.RosePale, Tr.Get("apps.pelican", "鹈鹕图"), PelicanSummary, () => Host.Push(new PelicanPage(Ctx))),
			new App("gossip", AppIcons.Gossip, Hearth.LeafPale, Tr.Get("apps.gossip", "八卦树"), GossipSummary, () => Host.Push(new GossipTreePage(Ctx))),
			new App("web", AppIcons.Web, Hearth.RosePale, Tr.Get("apps.web", "村庄关系网"), WebSummary, () => Host.Push(new VillageMapPage(Ctx))),
			new App("family", AppIcons.Family, Hearth.LeafPale, Tr.Get("apps.family", "家谱"), FamilySummary, () => Host.Push(new KinshipPage(Ctx))),
			new App("family_journal", AppIcons.FamilyJournal, Hearth.RosePale, Tr.Get("apps.familyJournal", "家庭成长手账"), FamilyJournalSummary, () => Host.Push(new FamilyJournalPage(Ctx))),
			new App("reviews", AppIcons.Reviews, Hearth.Slip, Tr.Get("apps.reviews", "评价"), ReviewsSummary, () => Host.Push(new ReviewsPage(Ctx))),
			new App("year", AppIcons.Year, Hearth.AmberPale, Tr.Get("apps.year", "年度回顾"), YearSummaryLine, () => Host.Push(new YearReviewPage(Ctx))),
			new App("auction", AppIcons.Auction, Hearth.Honey, Tr.Get("apps.auction", "拍卖沙龙"), AuctionSummary, () => Host.Push(new AuctionPage(Ctx))),
			new App("election", AppIcons.Election, Hearth.Honey, Tr.Get("apps.election", "镇长竞选"), ElectionSummary, () => Host.Push(new ElectionPage(Ctx))),
			new App("court", AppIcons.Court, Hearth.RosePale, Tr.Get("apps.court", "镇民法庭"), CourtSummary, () => Host.Push(new CourtPage(Ctx))),
			new App("agenda", AppIcons.Agenda, Hearth.HeaderTint, Tr.Get("apps.agenda", "日程"), AgendaSummary, () => Host.Push(new AgendaPage(Ctx))),
			new App("horoscope", AppIcons.Horoscope, Hearth.Honey, Tr.Get("apps.horoscope", "星座"), HoroscopeSummary, () => Host.Push(new HoroscopePage(Ctx))),
			new App("sky", AppIcons.Telescope, Hearth.HeaderTint, Tr.Get("apps.sky", "天文台"), SkySummary, () => Host.Push(new ObservatoryPage(Ctx))),
			new App("mart", AppIcons.Board, Hearth.AmberPale, Tr.Get("apps.mart", "小超市"), () => FarmerMartPage.Summary(Ctx), () => Host.Push(new FarmerMartPage(Ctx))),
			new App("help", AppIcons.Cookbook, Hearth.Parchment, Tr.Get("apps.help", "使用帮助"), HelpPage.Summary, () => Host.Push(new HelpPage(Ctx))),
			new App("chores", AppIcons.Todo, Hearth.LeafPale, Tr.Get("apps.chores", "家务安排"), () => ChoresPage.Summary(Ctx), () => Host.Push(new ChoresPage(Ctx))),
			new App("ads", AppIcons.Board, Hearth.Parchment, Tr.Get("apps.ads", "分类广告"), AdsSummary, () => Host.Push(new ClassifiedsPage(Ctx))),
			new App("whosaid", AppIcons.Quote, Hearth.Slip, Tr.Get("apps.whosaid", "谁说的"), WhoSummary, () => Host.Push(new WhoSaidItPage(Ctx))),
			new App("outfitguess", AppIcons.OutfitGuess, Hearth.RosePale, Tr.Get("apps.outfitguess", "看衣猜人"), OutfitGuessSummary, () => Host.Push(new OutfitGuessPage(Ctx))),
			new App("junimo", AppIcons.Junimo, Hearth.LeafPale, Tr.Get("apps.junimo", "Junimo 宠物"), JunimoSummary, () => Host.Push(new JunimoPage(Ctx))),
			new App("perfection", AppIcons.Perfection, Hearth.Honey, Tr.Get("tools.perfection", "完美度"), () => PerfectionPage.Score().ToString("0.0") + "%", () => Host.Push(new PerfectionPage(Ctx))),
			new App("todo", AppIcons.Todo, Hearth.Parchment, Tr.Get("tools.todo", "待办"), TodoSummary, () => Host.Push(new TodoPage(Ctx))),
			new App("focus", AppIcons.Focus, Hearth.RosePale, Tr.Get("tools.focus", "番茄钟"), () => Tr.Get("tools.focus.line", "专心 25 分钟，歇 5 分钟"), () => Host.Push(new FocusPage(Ctx))),
			new App("birthdays", AppIcons.Birthdays, Hearth.RosePale, Tr.Get("tools.birthdays", "生日"), () => Tr.Get("tools.birthdays.line", "这一季谁过生日，一看就知道"), () => Host.Push(new BirthdaysPage(Ctx))),
			new App("aquarium", AppIcons.Aquarium, Hearth.HeaderTint, Tr.Get("tools.aquarium", "鱼缸"), () => Tr.Get("tools.aquarium.line", "钓到过的鱼都在这儿游"), () => Host.Push(new CollectionPage(Ctx, Tr.Get("tools.aquarium", "鱼缸"), Tr.Get("tools.aquarium.lead", "你钓到过的鱼。"), CollectionPage.Fish, tank: true))),
			new App("cookbook", AppIcons.Cookbook, Hearth.HeaderTint, Tr.Get("tools.cookbook", "食谱"), () => Tr.Get("tools.cookbook.line", "学会了哪些菜，做过哪些"), () => Host.Push(new CollectionPage(Ctx, Tr.Get("tools.cookbook", "食谱"), Tr.Get("tools.cookbook.lead", "彩色的是做过的。"), CollectionPage.Recipes))),
			new App("museum", AppIcons.Museum, Hearth.Parchment, Tr.Get("tools.museum", "博物馆"), () => Tr.Get("tools.museum.line", "捐了什么，还差什么"), () => Host.Push(new CollectionPage(Ctx, Tr.Get("tools.museum", "博物馆"), Tr.Get("tools.museum.lead", "彩色的是已经捐出去的。"), CollectionPage.Museum))),
			new App("author", AppIcons.Author, Hearth.AmberPale, Tr.Get("apps.author", "作者轶事"), () => AuthorPage.Summary(Ctx), () => Host.Push(new AuthorPage(Ctx))),
			new App("thanks", AppIcons.Thanks, Hearth.RosePale, Tr.Get("apps.thanks", "致谢"), () => Tr.Get("apps.thanks.line", "谢谢每一位帮过这个 mod 的老乡"), () => Host.Push(new ThanksPage(Ctx))),
			new App("studio", DeskIcons.Studio, Hearth.AmberPale, Tr.Get("app.studio.name", "捏人工作台"), StudioSummary, () =>
			{
				if (!Ctx.Config().CustomNpcStudioOn)
				{
					Host.Notice(Tr.Get("studio.disabledNotice", "可视化捏人工作台已在设置中关闭。"));
					return;
				}
				if (Host is ShellMenu shell)
				{
					shell.OpenPersonaStudio();
				}
				else if (Ctx.OpenPersonaStudio != null)
				{
					Ctx.OpenPersonaStudio();
				}
				else
				{
					Host.Push(new PersonaStudioPage(Ctx));
				}
			})
		};
		_apps = _apps.Select(a => a with { Open = () => { AISV.Core.Ai.UsageNote.Note("app." + a.Id); a.Open(); } }).ToList();

		App messenger = _apps.First(a => a.Id == "messenger");
		App mart = _apps.First(a => a.Id == "mart");
		App studio = _apps.First(a => a.Id == "studio");
		_coreApps = new List<App>
		{
			messenger,
			new App("residents", DeskIcons.Residents, DeskIcons.TintOf(ShellMenu.SocialTab.Residents), Tr.Get("shell.sub.residents", "居民群"), ResidentsSummary, () =>
			{
				AISV.Core.Ai.UsageNote.Note("app.residents");
				Host.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Residents);
			}),
			new App("today", DeskIcons.Today, Hearth.Honey, Tr.Get("shell.tab.today", "今日"), TodaySummary, () =>
			{
				AISV.Core.Ai.UsageNote.Note("app.today");
				Host.Open(ShellMenu.Tab.Today);
			}),
			mart,
			new App("news", DeskIcons.News, DeskIcons.TintOf(ShellMenu.WorldTab.News), Tr.Get("shell.sub.news", "周报"), NewsSummary, () =>
			{
				AISV.Core.Ai.UsageNote.Note("app.news");
				Host.Open(ShellMenu.Tab.World, world: ShellMenu.WorldTab.News);
			}),
			new App("contacts", DeskIcons.Villagers, DeskIcons.TintOf(ShellMenu.SocialTab.Contacts), Tr.Get("shell.sub.villagers", "村民"), ContactsSummary, () =>
			{
				AISV.Core.Ai.UsageNote.Note("app.contacts");
				Host.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Contacts);
			}),
			studio,
			new App("aistatus", AppIcons.Rainbow, Hearth.Honey, Tr.Get("desk.aistatus", "AI 状态"), AiStatusSummary, () =>
			{
				AISV.Core.Ai.UsageNote.Note("app.aistatus");
				Host.Push(new AiStatusPage(Ctx));
			})
		};
	}

	public IReadOnlyList<App> All => _apps;

	private static int ComputeHiddenSig(IReadOnlyList<string> hidden)
	{
		int h = hidden.Count * 397;
		for (int i = 0; i < hidden.Count; i++)
		{
			h = unchecked(h * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(hidden[i] ?? ""));
		}
		return h;
	}

	private void EnsureBuckets(ModConfig config)
	{
		int sig = unchecked(ComputeHiddenSig(config.HiddenApps) * 31 + (config.CustomNpcStudioOn ? 1 : 0));
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_hiddenSig == sig && _cachedLang == lang && _visibleFlat.Count > 0)
		{
			return;
		}
		_hiddenSig = sig;
		_cachedLang = lang;
		_visibleFlat.Clear();
		_visiblePrimary.Clear();
		_visibleTown.Clear();
		_visibleUtil.Clear();
		for (int i = 0; i < _apps.Count; i++)
		{
			App app = _apps[i];
			if (AppShelf.IsHidden(config, app.Id) || (string.Equals(app.Id, "studio", StringComparison.OrdinalIgnoreCase) && !config.CustomNpcStudioOn))
			{
				continue;
			}
			_visibleFlat.Add(app);
			ShellFolder folder = AppShelf.FolderOf(app.Id);
			if (folder == ShellFolder.TownLife)
			{
				_visibleTown.Add(app);
			}
			else if (folder == ShellFolder.UtilityBox)
			{
				_visibleUtil.Add(app);
			}
		}
		for (int i = 0; i < _coreApps.Count; i++)
		{
			App app = _coreApps[i];
			if (AppShelf.IsHidden(config, app.Id) || (string.Equals(app.Id, "studio", StringComparison.OrdinalIgnoreCase) && !config.CustomNpcStudioOn))
			{
				continue;
			}
			_visiblePrimary.Add(app);
		}
	}

	/// <summary>调试用：按名字打开一个应用。</summary>
	public bool OpenById(string id)
	{
		if (id.StartsWith("help:", StringComparison.OrdinalIgnoreCase))
		{
			Host.Push(new HelpPage(Ctx, id[5..]));
			return true;
		}
		App? app = _apps.FirstOrDefault(a => a.Id == id) ?? _coreApps.FirstOrDefault(a => a.Id == id);
		app?.Open();
		return app != null;
	}

	/// <summary>摘要要读不少存档数据，半分钟最多刷新一次。</summary>
	public override void Reload()
	{
		EnsureBuckets(Ctx.Config());
		bool stale = (DateTime.UtcNow - _refreshed).TotalSeconds >= 30;
		if (stale)
		{
			_refreshed = DateTime.UtcNow;
		}
		RefreshSummaryList(_visibleFlat, stale);
		RefreshSummaryList(_visiblePrimary, stale);
	}

	private void RefreshSummaryList(List<App> list, bool stale)
	{
		for (int i = 0; i < list.Count; i++)
		{
			App app = list[i];
			if (!stale && _summaries.ContainsKey(app.Id))
			{
				continue;
			}
			try
			{
				_summaries[app.Id] = app.Summary();
			}
			catch (Exception ex)
			{
				_summaries[app.Id] = "";
				Ctx.Log.Warn($"应用 {app.Id} 的摘要没读出来：{ex.Message}");
			}
		}
	}

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		ModConfig config = Ctx.Config();
		EnsureBuckets(config);

		const int pad = 32;
		int x = area.X + pad, w = area.Width - pad * 2;
		Hearth.BeginClip(b, area);
		int y = area.Y + 24 - _scroll.Offset;

		string titleLabel = Tr.Get("apps.title", "应用");
		int titleW = (int)Hearth.Width(titleLabel, 1.25f);
		string manageLabel = Tr.Get("apps.manage", "管理应用");
		int mw = (int)Hearth.Width(manageLabel, 0.76f) + 36;

		bool allOpen = _coreOpen && _townOpen && _utilOpen;
		string toggleAllLabel = allOpen
			? Tr.Get("apps.folder.collapseAll", "全部收起")
			: Tr.Get("apps.folder.expandAll", "全部展开");
		int twAll = config.CompactShell ? (int)Hearth.Width(toggleAllLabel, 0.76f) + 32 : 0;
		bool stackToggle = config.CompactShell && (area.Width < titleW + mw + twAll + 32 || w < titleW + mw + twAll + 22);

		int titleMaxW = Math.Max(60, w - mw - (config.CompactShell && !stackToggle ? twAll + 24 : 12));
		Hearth.InkBold(b, Hearth.Truncate(titleLabel, titleMaxW, 1.25f), new Vector2(x, y), Hearth.Quill, 1.25f);
		Rectangle manage = new Rectangle(x + w - mw, y, mw, 42);
		Hearth.PressPlate(b, manage, manageLabel, hover: Hearth.Hover(manage, area), scale: 0.76f);
		hits.Add(manage, () => Host.Push(new AppShelfPage(Ctx)), area);

		if (config.CompactShell)
		{
			Rectangle toggleAll = stackToggle
				? new Rectangle(x, y + 48, Math.Min(twAll, w), 42)
				: new Rectangle(manage.X - 10 - twAll, y, twAll, 42);
			Hearth.PressPlate(b, toggleAll, Hearth.Truncate(toggleAllLabel, toggleAll.Width - 16, 0.76f), hover: Hearth.Hover(toggleAll, area), scale: 0.76f);
			hits.Add(toggleAll, () =>
			{
				Game1.playSound("smallSelect");
				if (allOpen)
				{
					_townOpen = false;
					_utilOpen = false;
				}
				else
				{
					_coreOpen = true;
					_townOpen = true;
					_utilOpen = true;
				}
			}, area);
		}

		y += stackToggle ? 98 : 48;
		int subW = Math.Max(120, w - 4);
		LocalizedContentManager.LanguageCode subLang = LocalizedContentManager.CurrentLanguageCode;
		if (_subWrapW != subW || _subWrapLang != subLang)
		{
			_subWrapW = subW;
			_subWrapLang = subLang;
			_subLines.Clear();
			_subLines.AddRange(Hearth.WrapLines(Tr.Get("apps.sub", "从别的角度看看山谷：心情、日程、星象、八卦、关系、口碑和这一年。"), subW, 0.78f));
		}
		int subLh = Hearth.LineHeight(0.78f);
		for (int i = 0; i < _subLines.Count; i++)
		{
			Hearth.Ink(b, Hearth.Truncate(_subLines[i], subW, 0.78f), new Vector2(x + 2, y), Hearth.QuillSoft, 0.78f);
			y += subLh;
		}
		y += 14;

		int cols = w >= 1180 ? 3 : w >= 720 ? 2 : 1;
		const int gap = 22, h = 150;
		int tw = (w - gap * (cols - 1)) / cols;

		int bottom;
		if (!config.CompactShell)
		{
			y = DrawGrid(b, area, hits, _visibleFlat, x, y, cols, tw, h, gap);
			bottom = y + 8;
		}
		else
		{
			y = DrawFolderSection(b, area, hits, Tr.Get("shell.folder.primary", "核心高频"), _visiblePrimary, _coreOpen, () => _coreOpen = !_coreOpen, x, y, w, cols, tw, h, gap);
			y = DrawFolderSection(b, area, hits, Tr.Get("shell.folder.townLife", "镇上生活"), _visibleTown, _townOpen, () => _townOpen = !_townOpen, x, y, w, cols, tw, h, gap);
			y = DrawFolderSection(b, area, hits, Tr.Get("shell.folder.utilityBox", "实用工具箱"), _visibleUtil, _utilOpen, () => _utilOpen = !_utilOpen, x, y, w, cols, tw, h, gap);
			bottom = y + 8;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, bottom, 12);
	}

	private int DrawFolderSection(SpriteBatch b, Rectangle area, Hits hits, string title, List<App> apps, bool expanded, Action toggle, int x, int y, int w, int cols, int tw, int h, int gap)
	{
		if (apps.Count == 0)
		{
			return y;
		}
		const int headerH = 54;
		Rectangle bar = new Rectangle(x, y, w, headerH);
		bool hover = Hearth.Hover(bar, area);
		if (bar.Bottom >= area.Y && bar.Y <= area.Bottom)
		{
			Hearth.Bordered(b, bar, hover ? Hearth.Honey : Hearth.HeaderTint, Hearth.SlipEdge, 10, 3);
			string actionLabel = expanded
				? Tr.Get("apps.folder.collapse", "收起 ({{count}}款)", ("count", apps.Count))
				: Tr.Get("apps.folder.expand", "展开 ({{count}}款)", ("count", apps.Count));
			float aw = Hearth.Width(actionLabel, 0.74f);
			int actionX = (int)(bar.Right - 44 - aw);
			int actionY = bar.Y + (bar.Height - Hearth.LineHeight(0.74f)) / 2 + 1;
			Hearth.Ink(b, actionLabel, new Vector2(actionX, actionY), expanded ? Hearth.QuillSoft : Hearth.LeafDeep, 0.74f);
			Hearth.Chevron(b, new Vector2(bar.Right - 22, bar.Center.Y), left: !expanded, hover ? Hearth.LeafDeep : Hearth.QuillSoft);

			int titleMaxW = Math.Max(60, actionX - (bar.X + 20) - 12);
			string shownTitle = Hearth.Truncate(title, titleMaxW, 0.92f);
			int titleY = bar.Y + (bar.Height - Hearth.LineHeight(0.92f)) / 2 + 1;
			Hearth.InkBold(b, shownTitle, new Vector2(bar.X + 20, titleY), Hearth.Quill, 0.92f);

			string badge = Tr.Get("apps.folder.count", "{{count}} 款", ("count", apps.Count));
			int badgeW = Hearth.TagWidth(badge, 0.72f);
			int badgeX = bar.X + 34 + (int)Hearth.Width(shownTitle, 0.92f);
			if (badgeX + badgeW <= actionX - 12)
			{
				int tagH = Hearth.LineHeight(0.72f) + 10;
				int tagY = bar.Y + (bar.Height - tagH) / 2;
				Hearth.Tag(b, new Vector2(badgeX, tagY), badge, Hearth.Card, Hearth.QuillSoft, 0.72f);
			}
			hits.Add(bar, () =>
			{
				Game1.playSound("smallSelect");
				toggle();
			}, area);
		}
		y += headerH + 14;
		if (!expanded)
		{
			return y;
		}
		y = DrawGrid(b, area, hits, apps, x, y, cols, tw, h, gap);
		return y + 10;
	}

	private int DrawGrid(SpriteBatch b, Rectangle area, Hits hits, List<App> apps, int x, int y, int cols, int tw, int h, int gap)
	{
		for (int i = 0; i < apps.Count; i++)
		{
			Rectangle r = new Rectangle(x + i % cols * (tw + gap), y + i / cols * (h + gap), tw, h);
			if (r.Bottom >= area.Y && r.Y <= area.Bottom)
			{
				App app = apps[i];
				Tile(b, r, app, Hearth.Hover(r, area));
				hits.Add(r, () =>
				{
					Game1.playSound("smallSelect");
					app.Open();
				}, area);
			}
		}
		return y + (apps.Count + cols - 1) / cols * (h + gap);
	}

	private void Tile(SpriteBatch b, Rectangle r, App app, bool hover)
	{
		Rectangle card = hover ? new Rectangle(r.X, r.Y - 3, r.Width, r.Height) : r;
		Hearth.CardSlip(b, card, hover);
		Rectangle well = new Rectangle(card.X + 22, card.Center.Y - 50, 100, 100);
		Hearth.Bordered(b, well, app.Tint, Hearth.Bark, 8, 4);
		Hearth.Fill(b, new Rectangle(well.X + 8, well.Y + 8, well.Width - 16, 4), Hearth.Slip * 0.65f);
		app.Icon.Draw(b, well.Center.X - 32, well.Center.Y - 32, 4);
		int tx = well.Right + 22, tr = card.Right - 44;
		Hearth.InkBold(b, Hearth.Truncate(app.Name, tr - tx, 1.0f), new Vector2(tx, card.Y + 30), Hearth.Quill, 1.0f);
		string summary = _summaries.TryGetValue(app.Id, out string? s) ? s : "";
		if (summary.Length == 0)
		{
			summary = Tr.Get("apps.nothing", "还没什么可看的");
		}
		int wrapW = Math.Max(80, tr - tx);
		if (!_wrapped.TryGetValue(app.Id, out WrappedCache? cache))
		{
			cache = new WrappedCache();
			_wrapped[app.Id] = cache;
		}
		if (!string.Equals(cache.Raw, summary, StringComparison.Ordinal) || cache.Width != wrapW)
		{
			cache.Raw = summary;
			cache.Width = wrapW;
			cache.Lines.Clear();
			List<string> wrapped = Hearth.WrapLines(summary, wrapW, 0.74f);
			for (int i = 0; i < wrapped.Count && i < 2; i++)
			{
				cache.Lines.Add(wrapped[i]);
			}
		}
		int ly = card.Y + 72;
		int lh = Hearth.LineHeight(0.74f);
		for (int i = 0; i < cache.Lines.Count; i++)
		{
			Hearth.Ink(b, cache.Lines[i], new Vector2(tx, ly), Hearth.QuillSoft, 0.74f);
			ly += lh;
		}
		Hearth.Chevron(b, new Vector2(card.Right - 26, card.Center.Y), left: false, hover ? Hearth.LeafDeep : Hearth.QuillPale);
	}

	private string ResidentsSummary()
	{
		int unread = Ctx.Residents?.Unread ?? 0;
		return unread > 0
			? Tr.Get("apps.residents.unread", "{{count}} 条群聊未读消息", ("count", unread))
			: Tr.Get("apps.residents.none", "镇上大家在群里聊些什么");
	}

	private static string TodaySummary() => Tr.Get("apps.today.line", "今天的好友生日、信件、待办与镇上动向");

	private static string NewsSummary() => Tr.Get("apps.news.line", "翻看本周《鹈鹕镇周报》与农场专栏");

	private string ContactsSummary()
	{
		int count = Utility.getAllVillagers().Count(n => n != null && n.IsVillager && n.CanSocialize && Ctx.Npcs.IsEnabled(n));
		return count > 0
			? Tr.Get("apps.contacts.line", "镇上共 {{count}} 位村民档案与好感", ("count", count))
			: Tr.Get("apps.contacts.empty", "查看村民档案、心情、角色卡与送礼记录");
	}

	private string AiStatusSummary() => Ctx.Ai is AISV.Core.Ai.AiService ai
		? Tr.Get("apps.aistatus.line", "今日已成功 {{ok}} 次 · Tokens {{tok}}", ("ok", ai.SucceededToday), ("tok", ai.TokensToday.ToString("N0")))
		: Tr.Get("apps.aistatus.check", "查看 AI 连接状态、模型与今日用量");

	private string MessengerSummary()
	{
		var m = Ctx.Messenger;
		if (m == null)
		{
			return "";
		}
		int unread = m.Unread.Count;
		return unread > 0 ? Tr.Get("apps.messenger.unread", "{{count}} 位村民有新消息", ("count", unread)) : Tr.Get("apps.messenger.none", "和村民发发消息，看看他们在忙什么");
	}

	private string WhereSummary()
	{
		List<WhereInput> inputs = AppData.WhereInputs(Ctx);
		int home = inputs.Count(w => !w.Hidden && w.Place != null && string.Equals(w.Place, w.Home, StringComparison.OrdinalIgnoreCase));
		return Tr.Get("apps.where.line", "{{out}} 位在外面，{{home}} 位在家", ("out", inputs.Count(w => !w.Hidden) - home), ("home", home));
	}

	private string MoodSummary()
	{
		List<MoodEntry> moods = AppData.Moods(Ctx);
		if (moods.Count == 0)
		{
			return Tr.Get("apps.mood.none", "天亮后才有今天的预报");
		}
		MoodSky village = MoodForecast.Village(moods.Select(m => m.Mood.Level));
		int bright = moods.Count(m => MoodForecast.IsBright(m.Sky));
		return Tr.Get("apps.mood.line", "全村今天{{sky}}，{{count}} 人心情不错", ("sky", MoodText.SkyName(village)), ("count", bright));
	}

	private string PelicanSummary()
	{
		IReadOnlyList<PelicanPost> posts = AppData.Posts(Ctx);
		if (posts.Count == 0)
		{
			return "";
		}
		PelicanPost top = posts[0];
		return Tr.Get("apps.pelican.line", "{{count}} 条帖子，最新一条来自{{name}}", ("count", posts.Count), ("name", Ctx.Display(top.Npc)));
	}

	private string GossipSummary()
	{
		int count = Ctx.Social.Gossip.Feed().Count;
		return count == 0 ? "" : Tr.Get("apps.gossip.line", "{{count}} 条八卦，看看是谁传给谁的", ("count", Math.Min(count, AppData.MaxStories)));
	}

	private string WebSummary()
	{
		MapModel map = AppData.Map(Ctx);
		if (map.IsEmpty)
		{
			return "";
		}
		Tie? best = map.TopBonds.FirstOrDefault();
		return best == null
			? Tr.Get("apps.web.count", "牵着 {{count}} 个人", ("count", map.Ties.Count))
			: Tr.Get("apps.web.line", "{{count}} 段关系，最要好的是{{a}}和{{b}}", ("count", map.Ties.Count), ("a", Ctx.Display(best.A)), ("b", Ctx.Display(best.B)));
	}

	private string TodoSummary()
	{
		int open = new TodoPad(Ctx.Store).InOrder().Count(n => !n.Ticked);
		return open == 0 ? Tr.Get("tools.todo.line", "把要做的事记下来") : Tr.Get("tools.todo.open", "还有 {{n}} 件没做", ("n", open));
	}

	private string FamilySummary()
	{
		return Tr.Get("apps.family.line", "镇上有 {{count}} 家人", ("count", AppData.Kin(Ctx).Trees.Count(t => !t.IsFarmers)));
	}

	private string FamilyJournalSummary()
	{
		int kids = Ctx.FamilyKids?.Invoke().Count ?? 0;
		int milestones = Ctx.FamilyMilestones?.Invoke().Count ?? 0;
		if (kids > 0 || milestones > 0)
		{
			return Tr.Get("apps.familyJournal.line", "{{kids}} 位孩子 · {{events}} 条家庭记忆", ("kids", kids), ("events", milestones));
		}
		return Tr.Get("apps.familyJournal.tag", "孩子专长、四表情与家庭记忆");
	}

	private string AuctionSummary()
	{
		if (!Ctx.Config().AuctionOn)
		{
			return Tr.Get("apps.auction.off", "拍卖沙龙已在设置中关闭");
		}
		if (Ctx.AuctionOverview?.Invoke() is { } ov)
		{
			if (ov.IsAuctionLive)
			{
				return Tr.Get("apps.auction.live", "今日正在开拍 · {{count}} 件拍品", ("count", ov.Catalog.Count));
			}
			if (!string.IsNullOrWhiteSpace(ov.NextScheduleLabel))
			{
				return ov.Catalog.Count > 0
					? Tr.Get("apps.auction.nextCount", "{{when}} · {{count}} 件拍品待拍", ("when", ov.NextScheduleLabel), ("count", ov.Catalog.Count))
					: ov.NextScheduleLabel;
			}
		}
		return Tr.Get("apps.auction.line", "周六 20:00 镇上拍卖沙龙 · 竞拍与寄拍");
	}

	private string ElectionSummary()
	{
		if (!Ctx.Config().ElectionOn)
		{
			return Tr.Get("apps.election.off", "镇长竞选已在设置中关闭");
		}
		if (Ctx.ElectionOverview?.Invoke() is { } ov)
		{
			if (ov.IsDebateLive)
			{
				return Tr.Get("apps.election.live", "镇广场辩论进行中 · 现任 {{mayor}}", ("mayor", ov.CurrentMayorName));
			}
			if (!string.IsNullOrWhiteSpace(ov.CurrentMayorName))
			{
				string sched = string.IsNullOrWhiteSpace(ov.NextDebateDayLabel)
					? Tr.Get("apps.election.defaultSched", "夏14 / 冬14")
					: ov.NextDebateDayLabel;
				return Tr.Get("apps.election.mayorLine", "现任镇长：{{mayor}} · {{when}}", ("mayor", ov.CurrentMayorName), ("when", sched));
			}
		}
		return Tr.Get("apps.election.line", "夏 14 / 冬 14 广场辩论 · 黑板开票与市政议会");
	}

	private string CourtSummary()
	{
		ModConfig cfg = Ctx.Config();
		if (!cfg.CourtHearingOn && !cfg.CourtMysteryOn)
		{
			return Tr.Get("apps.court.off", "社区听证与悬案已在设置中关闭");
		}
		if (Ctx.CourtOverview?.Invoke() is { } ov)
		{
			if (ov.HasActiveHearing)
			{
				return Tr.Get("apps.court.activeHearing", "听证开庭中 · 呈证质证与当庭裁决");
			}
			if (ov.HasActiveMystery && !string.IsNullOrWhiteSpace(ov.ActiveMysteryTitle))
			{
				return Tr.Get("apps.court.activeMystery", "悬案在查：{{title}}", ("title", ShellText.Clean(ov.ActiveMysteryTitle)));
			}
			if (ov.PendingServiceDays > 0)
			{
				return Tr.Get("apps.court.serviceDays", "待履行社区劳动：剩余 {{days}} 天", ("days", ov.PendingServiceDays));
			}
			if (!string.IsNullOrWhiteSpace(ov.SummaryBanner))
			{
				return ShellText.Clean(ov.SummaryBanner);
			}
		}
		return Tr.Get("apps.court.line", "社区听证质证 · 悬案搜证与《鹈鹕镇周报》");
	}

	private string ReviewsSummary()
	{
		List<ReviewEntry> reviews = AppData.Reviews(Ctx);
		if (reviews.Count == 0)
		{
			return "";
		}
		return Tr.Get("apps.reviews.line", "平均 {{avg}} 星，共 {{count}} 条", ("avg", FarmerReviews.Average(reviews.Select(r => r.Review.Stars)).ToString("0.0")), ("count", reviews.Count));
	}

	private string YearSummaryLine()
	{
		YearFacts facts = AppData.Year(Ctx);
		int year = Math.Max(1, Game1.year);
		YearSummary s = YearReview.Summarize(facts, year);
		return Tr.Get("apps.year.line", "第 {{year}} 年：聊了 {{talks}} 次，送了 {{gifts}} 份礼", ("year", year), ("talks", s.TalkCount), ("gifts", s.GiftCount));
	}

	private string AgendaSummary()
	{
		Dictionary<string, List<AgendaStop>> stops = new Dictionary<string, List<AgendaStop>>(StringComparer.OrdinalIgnoreCase);
		var people = AppData.Agenda(Ctx, stops);
		string? npc = AppData.Closest(Ctx, people.Select(p => p.Npc));
		return npc == null ? "" : Agenda.Next(Ctx.Display(npc), stops.TryGetValue(npc, out List<AgendaStop>? s) ? s : new List<AgendaStop>(), Game1.timeOfDay);
	}

	private string HoroscopeSummary()
	{
		List<Fortune> all = AppData.Fortunes(Ctx);
		string? npc = AppData.Closest(Ctx, all.Select(f => f.Npc));
		Fortune? f = all.FirstOrDefault(x => x.Npc == npc);
		return f == null ? "" : Tr.Get("apps.horoscope.line", "{{name}}：{{advice}}", ("name", Ctx.Display(f.Npc)), ("advice", Horoscope.Advice(f) is { Length: > 0 } a ? a : f.Line));
	}

	private string SkySummary() => Ctx.Apps?.Tonight().Summary ?? "";

	private string AdsSummary()
	{
		int today = AppData.Today;
		int open = Ctx.Ledger?.Ads().Count(a => AISV.Core.World.Ledger.ClassifiedRules.Open(a, today)) ?? 0;
		return open == 0 ? "" : Tr.Get("apps.ads.line", "公告栏上有 {{count}} 条广告", ("count", open));
	}

	private string WhoSummary()
	{
		int n = AppData.Quotes(Ctx).Count;
		return n < 3 ? "" : Tr.Get("apps.whosaid.line", "攒了 {{count}} 句话，猜猜是谁说的", ("count", n));
	}

	private string OutfitGuessSummary()
	{
		if (!Ctx.Config().EnableFashionEcosystem)
		{
			return Tr.Get("apps.outfitguess.off", "小镇风尚功能已在设置中关闭");
		}
		if (Ctx.MasqueradeBanner?.Invoke() is { IsLive: true } banner)
		{
			string theme = string.IsNullOrWhiteSpace(banner.ThemeTitle)
				? Tr.Get("apps.outfitguess.masqueradeDefaultTheme", "主题走秀")
				: ShellText.Clean(banner.ThemeTitle);
			return Tr.Get("apps.outfitguess.masqueradeLive", "今晚酒馆换装舞会进行中 · {{theme}}", ("theme", theme));
		}
		int voucher = Math.Max(0, Ctx.GetLocalSaloonVoucher?.Invoke() ?? 0);
		if (voucher > 0)
		{
			return Tr.Get("apps.outfitguess.voucher", "持有 {{gold}}g 酒馆抵用券 · 猜衣赢抵扣", ("gold", voucher));
		}
		int poolCount = Ctx.OutfitQuizPool?.Invoke()?.Count ?? 0;
		if (poolCount > 0)
		{
			return Tr.Get("apps.outfitguess.pool", "今日 {{count}} 套居民行头待猜 · 赢酒馆酒账抵扣", ("count", poolCount));
		}
		return Tr.Get("apps.outfitguess.line", "猜猜今日谁戴了这身行头 · 赢酒馆酒账抵扣");
	}

	private string StudioSummary()
	{
		int count = Ctx.LoadCustomNpcDrafts?.Invoke().Count ?? 0;
		return count > 0
			? Tr.Get("app.studio.summaryCount", "已保存 {{count}} 位自创村民，可继续编辑或导出", ("count", count))
			: Tr.Get("app.studio.summary", "捏脸配色、写人设、试聊并导出居民身份证与内容包");
	}

	private string JunimoSummary()
	{
		var s = Ctx.Apps?.Junimo;
		return s is not { Adopted: true } ? Tr.Get("apps.junimo.none", "家里还没有 Junimo") : Tr.Get("apps.junimo.line", "{{name}}{{mood}}", ("name", s.Name), ("mood", JunimoRules.MoodLabel(JunimoRules.Mood(s))));
	}
}
