using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Store;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.UI.Apps;

/// <summary>
/// 小超市应用：概况（营业额、钱箱、星级、等级、店型、今天的行情、货架、对手）、进货、宣传、店员、评价、开店说明。
/// </summary>
internal sealed partial class FarmerMartPage : ShellPage
{
	private enum Tab
	{
		Overview,
		Supply,
		Promo,
		Vip,
		Staff,
		Reviews,
		Boxes,
		Guide
	}

	private static readonly Tab[] TabsWithBoxes = { Tab.Overview, Tab.Supply, Tab.Promo, Tab.Vip, Tab.Staff, Tab.Reviews, Tab.Boxes, Tab.Guide };

	private static readonly Tab[] TabsNoBoxes = { Tab.Overview, Tab.Supply, Tab.Promo, Tab.Vip, Tab.Staff, Tab.Reviews, Tab.Guide };

	private static readonly Tab[] TabsGuideOnly = { Tab.Guide };

	private static readonly RestockMode[] SmartRestockModes =
	{
		RestockMode.ZoneTemp,
		RestockMode.FifoFresh,
		RestockMode.PromoVip,
		RestockMode.HighMargin
	};

	private static readonly int[] QtyChoices = { 1, 5, 10, 20 };

	private static readonly int[] DayChoices = { 7, 28 };

	private readonly Scroller _scroll = new Scroller();

	private Tab _tab;

	private string _supplier = "Pierre";

	private string _role = AISV.Core.Store.Staff.Cashier;

	private int _days = 7;

	private int _qty = 5;

	private Rectangle _view;

	public FarmerMartPage(ShellContext ctx, bool guide = false) : base(ctx)
	{
		_tab = guide ? Tab.Guide : Tab.Overview;
	}

	public override string Title => Tr.Get("apps.mart", "小超市");

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key)
	{
		if (_scroll.PageKeys(key, _view.Height - 80))
		{
			return true;
		}
		if (Mart?.HasShop == true && key is Keys.Left or Keys.Right)
		{
			Tab[] tabs = Ctx.Boxes?.On == true ? TabsWithBoxes : TabsNoBoxes;
			int idx = Array.IndexOf(tabs, _tab);
			if (idx >= 0)
			{
				int next = (idx + (key == Keys.Right ? 1 : -1) + tabs.Length) % tabs.Length;
				_tab = tabs[next];
				_scroll.Reset();
				InvalidateCache();
				return true;
			}
		}
		return false;
	}

	private MartService? Mart => Ctx.Mart;

	public static string Summary(ShellContext ctx)
	{
		if (ctx.Mart is not MartService m || !m.HasShop)
		{
			return Tr.Get("mart.summaryNone", "去 Robin 那里建一间吧");
		}
		int today = m.Sales.On(Game1.Date.TotalDays, StoreSale.Ours).Sum(s => s.Total);
		return Tr.Get("mart.summary", "今天卖了 {{gold}}g", ("gold", today));
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		int pad = area.Width < 900 ? 16 : 32;
		int x = area.X + pad, w = area.Width - pad * 2 - 12;
		Hearth.BeginClip(b, area);
		int y = area.Y + 14 - _scroll.Offset;
		bool has = Mart?.HasShop == true;
		Tab[] tabs = !has ? TabsGuideOnly : Ctx.Boxes?.On == true ? TabsWithBoxes : TabsNoBoxes;
		if (!has)
		{
			_tab = Tab.Guide;
		}
		int tx = x;
		for (int ti = 0; ti < tabs.Length; ti++)
		{
			Tab t = tabs[ti];
			string label = TabName(t);
			int tw = Math.Min(w, (int)Hearth.Width(label, 0.8f) + 28);
			if (tx > x && tx + tw > x + w)
			{
				tx = x;
				y += 48;
			}
			Rectangle r = new Rectangle(tx, y, tw, 42);
			Hearth.PaperTab(b, r, Hearth.Truncate(label, tw - 14, 0.8f), t == _tab, Hearth.Hover(r, area), 0.8f);
			Tab pick = t;
			hits.Add(r, () =>
			{
				_tab = pick;
				_scroll.Reset();
				InvalidateCache();
			}, area);
			tx = r.Right + 6;
		}
		y += 58;
		if (Mart is MartService m && has)
		{
			y = _tab switch
			{
				Tab.Overview => Overview(b, hits, m, x, y, w),
				Tab.Supply => Supply(b, hits, m, x, y, w),
				Tab.Promo => Promo(b, hits, m, x, y, w),
				Tab.Vip => VipTab(b, hits, m, x, y, w),
				Tab.Staff => Staff(b, hits, m, x, y, w),
				Tab.Reviews => Reviews(b, m, x, y, w),
				Tab.Boxes when Ctx.Boxes is BlindBoxService boxes => Boxes(b, boxes, x, y, w),
				_ => Guide(b, x, y, w)
			};
		}
		else
		{
			y = Guide(b, x, y, w);
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 12, 12);
	}

	private static string TabName(Tab t) => t switch
	{
		Tab.Overview => Tr.Get("mart.tab.overview", "概况"),
		Tab.Supply => Tr.Get("mart.tab.supply", "进货"),
		Tab.Promo => Tr.Get("mart.tab.promo", "宣传"),
		Tab.Vip => Tr.Get("mart.tab.vip", "熟客"),
		Tab.Staff => Tr.Get("mart.tab.staff", "店员"),
		Tab.Reviews => Tr.Get("mart.tab.reviews", "评价"),
		Tab.Boxes => Tr.Get("mart.tab.boxes", "盲盒"),
		_ => Tr.Get("mart.tab.guide", "说明")
	};

	private static int Text(SpriteBatch b, string text, int x, int y, int w, Color color, float scale = 0.78f)
	{
		foreach (string line in Hearth.WrapLines(text, w, scale, paragraphGap: true))
		{
			Hearth.Ink(b, line, new Vector2(x, y), color, scale);
			y += Hearth.LineHeight(scale);
		}
		return y;
	}

	private int Heading(SpriteBatch b, string text, int x, int y)
	{
		Hearth.InkBold(b, text, new Vector2(x, y), Hearth.Quill, 0.9f);
		return y + 38;
	}

	private bool Button(SpriteBatch b, Hits hits, Rectangle r, string label, Action act, bool disabled = false, bool primary = false)
	{
		Hearth.PressPlate(b, r, label, primary: primary, hover: Hearth.Hover(r, _view), disabled: disabled, scale: 0.75f);
		if (!disabled)
		{
			hits.Add(r, act, _view);
		}
		return true;
	}

	private static Rectangle Fit(int right, int y, string label, int h = 40) => new Rectangle(right - (int)Hearth.Width(label, 0.75f) - 40, y, (int)Hearth.Width(label, 0.75f) + 40, h);

	/// <summary>画几颗星（原版的品质星）。</summary>
	private static void Stars(SpriteBatch b, int x, int y, double stars, float scale = 3f)
	{
		for (int i = 0; i < 5; i++)
		{
			float fill = (float)Math.Clamp(stars - i, 0, 1);
			b.Draw(Game1.mouseCursors, new Vector2(x + i * 9 * scale, y), new Rectangle(346, 400, 8, 8), Color.Black * 0.25f, 0, Vector2.Zero, scale, SpriteEffects.None, 1);
			if (fill > 0)
			{
				b.Draw(Game1.mouseCursors, new Vector2(x + i * 9 * scale, y), new Rectangle(346, 400, (int)Math.Ceiling(8 * fill), 8), Color.White, 0, Vector2.Zero, scale, SpriteEffects.None, 1);
			}
		}
	}

	private static int DrawWrapped(SpriteBatch b, List<string> lines, int x, int y, Color color, float scale = 0.78f, bool bold = false)
	{
		int lh = Hearth.LineHeight(scale);
		for (int i = 0; i < lines.Count; i++)
		{
			if (bold) Hearth.InkBold(b, lines[i], new Vector2(x, y), color, scale);
			else Hearth.Ink(b, lines[i], new Vector2(x, y), color, scale);
			y += lh;
		}
		return y;
	}

	private static void RefillWrapped(List<string> dest, string text, int w, float scale, bool paragraphGap = false)
	{
		dest.Clear();
		if (!string.IsNullOrEmpty(text))
		{
			dest.AddRange(Hearth.WrapLines(text, w, scale, paragraphGap));
		}
	}

	private sealed class RivalRowCache
	{
		public string Rival = "";
		public string ShopName = "";
		public int InvestCost;
		public bool Partner;
		public int Health;
		public string Line = "";
		public string InvestLabel = "";
	}

	private static readonly Color SurgeCardFill = new Color(255, 240, 198);
	private static readonly Color SurgeAccent = new Color(196, 114, 24);
	private static readonly Color SnipeCardFill = new Color(254, 232, 232);
	private static readonly Color PlaqueGoldFill = new Color(255, 244, 208);
	private static readonly Rectangle StarSrc = new Rectangle(346, 400, 8, 8);

	private int _gourmetStatusSig = -1;
	private int _gourmetWrapW = -1;
	private LocalizedContentManager.LanguageCode _gourmetLang;
	private bool _surgeActive;
	private int _surgeMissStreak;
	private string _surgeBadge = "";
	private string _surgeTitle = "";
	private string _surgeDetailText = "";
	private string _surgeStreakText = "";
	private readonly List<string> _surgeTitleWrapped = new List<string>();
	private readonly List<string> _surgeDetailWrapped = new List<string>();
	private readonly List<string> _surgeStreakWrapped = new List<string>();
	private bool _snipeActive;
	private string _snipeBadge = "";
	private string _snipeTitle = "";
	private string _snipeDetailText = "";
	private readonly List<string> _snipeTitleWrapped = new List<string>();
	private readonly List<string> _snipeDetailWrapped = new List<string>();
	private int _plaqueCount;
	private string _plaqueTitle = "";
	private string _plaqueCountBadge = "";
	private string _plaqueSummaryText = "";
	private string _plaqueQuoteText = "";
	private readonly List<string> _plaqueSummaryWrapped = new List<string>();
	private readonly List<string> _plaqueQuoteWrapped = new List<string>();

	private readonly RivalRowCache _pierreRivalCache = new RivalRowCache { Rival = Competition.Pierre, InvestCost = 5000 };
	private readonly RivalRowCache _jojaRivalCache = new RivalRowCache { Rival = Competition.Joja, InvestCost = 10000 };

	private void RebuildOverviewCache(MartService m)
	{
		MartState? s = m.State;
		bool open = m.IsOpen(Game1.timeOfDay);
		_overviewStatusText = open
			? Tr.Get("mart.openNow", "营业中")
			: m.Suspended
				? Tr.Get("mart.suspendedLabel", "停业整顿")
				: Tr.Get("mart.closedLabel", "打烊了");
		_overviewStatusColor = open ? Hearth.LeafDeep : m.Suspended ? Hearth.Ember : Hearth.QuillSoft;
		_overviewTodayText = Tr.Get("mart.todayLine", "今天卖了 {{gold}}g · 钱箱里 {{cash}}g · 口碑 {{rep}}", ("gold", _todayRevenue), ("cash", s?.Cashbox ?? 0), ("rep", s?.Reputation ?? 0));
		_overviewStarsText = Tr.Get("mart.starsLine", "{{stars}} 星（最近 {{n}} 条评价）", ("stars", m.Stars.ToString("0.0")), ("n", Math.Min(20, m.Reviews.Count)));

		int level = m.Level, xp = s?.Xp ?? 0, next = ShopTypes.NextLevelXp(level);
		_overviewLevelText = Tr.Get("mart.levelLine", "{{type}} · {{level}} 级（累计营业额 {{xp}}g{{next}}）", ("type", MartNames.ShopType(m.Type.Id)), ("level", level), ("xp", xp), ("next", level >= 10 ? "" : Tr.Get("mart.levelNext", "，{{n}}g 升级", ("n", next))));
		_overviewGaugeRatio = level >= 10 ? 1f : (float)Math.Clamp((double)xp / Math.Max(1, next), 0, 1);

		MarketDay md = m.TodayMarket;
		_marketLineText = Tr.Get("mart.marketLine", "{{hot}}紧俏（需求 ×{{h}}），{{cold}}卖不动（×{{c}}）。紧俏的货多摆、价格可以高一点。", ("hot", MartNames.Group(md.Hot)), ("h", md.Of(md.Hot).ToString("0.0")), ("cold", MartNames.Group(md.Cold)), ("c", md.Of(md.Cold).ToString("0.0")));
		_marketWrapW = -1;

		_shopTypeNoteText = MartNames.ShopTypeNote(m.Type.Id);
		int wait = m.DaysUntilTypeChange;
		_shopTypeWaitText = wait > 0 ? Tr.Get("mart.typeWait", "{{n}} 天后才能再换店型。", ("n", wait)) : "";
		_shopTypeWrapW = -1;
		if (_shopTypeNames.Length != ShopTypes.All.Length)
		{
			_shopTypeNames = new string[ShopTypes.All.Length];
		}
		for (int i = 0; i < ShopTypes.All.Length; i++)
		{
			_shopTypeNames[i] = MartNames.ShopType(ShopTypes.All[i].Id);
		}

		FillRivalCache(m, _pierreRivalCache, Competition.Pierre, Tr.Get("mart.pierreShop", "皮埃尔的杂货店"), 5000);
		FillRivalCache(m, _jojaRivalCache, Competition.Joja, Tr.Get("mart.jojaShop", "Joja 超市"), 10000);

		PierreWarOutcome war = m.GetPierreStatus();
		_pierreTrust = s?.PierreTrust ?? 0;
		_pierreHostility = s?.PierreHostility ?? 0;
		_pierreTitle = Tr.Get("mart.pierre.boardTitle", "皮埃尔商战看板");
		(_pierreBadgeLabel, _pierreBadgeFill, _pierreBadgeInk) = PierreEndingBadge(war.Ending);
		_pierreTrustLabel = Tr.Get("mart.pierre.trustLabel", "信任度 {{val}}/100", ("val", _pierreTrust));
		_pierreHostilityLabel = Tr.Get("mart.pierre.hostilityLabel", "敌意度 {{val}}/100", ("val", _pierreHostility));
		_pierreNegLabel = Tr.Get("mart.pierre.negotiateBtn", "周中谈判");
		_pierreSummaryText = war.Summary;
		_pierreModsText = BuildPierreModifiersText(war);
		_pierreSupplyNoteText = Tr.Get("mart.pierreSupplyNote", "从 Pierre 那里进货也算照顾他的生意。");
		_pierreWrapW = -1;

		RebuildGourmetStatusCache(m, Game1.Date.TotalDays);
	}

	private static int ComputeGourmetStatusSig(MartState? s, int today)
	{
		int h = today * 397;
		if (s == null) return h;
		h = unchecked(h * 31 + s.SurgeDay);
		h = unchecked(h * 31 + (s.SurgeGroup?.GetHashCode() ?? 0));
		h = unchecked(h * 31 + (s.SurgeItemName?.GetHashCode() ?? 0));
		h = unchecked(h * 31 + (int)Math.Round(s.SurgeTrafficMult * 100));
		h = unchecked(h * 31 + (int)Math.Round(s.SurgePremiumBonus * 100));
		h = unchecked(h * 31 + s.SurgeMissStreak * 13 + (s.SurgeCollapsed ? 1 : 0));
		h = unchecked(h * 31 + s.PierreSnipeDay);
		int plaqueCount = s.Plaques?.Count ?? 0;
		h = unchecked(h * 31 + plaqueCount);
		if (plaqueCount > 0)
		{
			GourmetPlaque last = s.Plaques![plaqueCount - 1];
			h = unchecked(h * 31 + (last.Id?.GetHashCode() ?? 0) + last.Score * 7 + last.SoldGold);
		}
		return h;
	}

	private void EnsureGourmetStatusCache(MartService m)
	{
		int today = Game1.Date.TotalDays;
		int sig = ComputeGourmetStatusSig(m.State, today);
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_gourmetStatusSig == sig && _gourmetLang == lang) return;
		RebuildGourmetStatusCache(m, today);
	}

	private void RebuildGourmetStatusCache(MartService m, int today)
	{
		MartState? s = m.State;
		_gourmetStatusSig = ComputeGourmetStatusSig(s, today);
		_gourmetLang = LocalizedContentManager.CurrentLanguageCode;
		_gourmetWrapW = -1;

		_surgeActive = SurgeRules.IsActive(s, today);
		if (_surgeActive && s != null)
		{
			string groupName = MartNames.Group(s.SurgeGroup);
			int daysLeft = Math.Max(1, s.SurgeDay + SurgeRules.SurgeDurationDays - today);
			int trafficPct = Math.Max(0, (int)Math.Round((s.SurgeTrafficMult - 1.0) * 100));
			int premiumPct = Math.Max(0, (int)Math.Round(s.SurgePremiumBonus * 100));
			_surgeMissStreak = Math.Clamp(s.SurgeMissStreak, 0, SurgeRules.CollapseMissLimit);
			_surgeBadge = Tr.Get("mart.surge.badge", "探店爆单日");
			_surgeTitle = !string.IsNullOrWhiteSpace(s.SurgeItemName)
				? Tr.Get("mart.surge.titleItem", "{{item}}（{{group}}）热卖风潮 · 余 {{days}} 天", ("item", ShellText.Clean(s.SurgeItemName)), ("group", groupName), ("days", daysLeft))
				: Tr.Get("mart.surge.titleGroup", "{{group}}热卖风潮 · 余 {{days}} 天", ("group", groupName), ("days", daysLeft));
			_surgeDetailText = Tr.Get("mart.surge.detail", "客流 +{{traffic}}% · 溢价容忍 +{{premium}}% · 请保持「{{group}}」货架不断货", ("traffic", trafficPct), ("premium", premiumPct), ("group", groupName));
			_surgeStreakText = _surgeMissStreak > 0
				? Tr.Get("mart.surge.missWarn", "缺货警告：已连续断货 {{cur}}/{{max}} 次（满 {{max}} 次将崩盘并触发皮埃尔狙击！）", ("cur", _surgeMissStreak), ("max", SurgeRules.CollapseMissLimit))
				: Tr.Get("mart.surge.missSafe", "连续断货计数：{{cur}}/{{max}}（满 {{max}} 次将崩盘并触发皮埃尔狙击）", ("cur", _surgeMissStreak), ("max", SurgeRules.CollapseMissLimit));
		}
		else
		{
			_surgeMissStreak = 0;
			_surgeBadge = _surgeTitle = _surgeDetailText = _surgeStreakText = "";
		}

		_snipeActive = s != null && s.PierreSnipeDay == today;
		if (_snipeActive)
		{
			_snipeBadge = Tr.Get("mart.snipe.badge", "皮埃尔 8 折狙击");
			_snipeTitle = Tr.Get("mart.snipe.title", "今日竞争优势回落 · 客流与购买意愿 -20%");
			_snipeDetailText = Tr.Get("mart.snipe.detail", "因探店风潮期间连续断货引发口碑受挫，皮埃尔今日打出 8 折促销抢客（仅今日生效，明日恢复），本店对镇上商战的竞争压力暂时下降。请补齐货架、保持公道定价。");
		}
		else
		{
			_snipeBadge = _snipeTitle = _snipeDetailText = "";
		}

		_plaqueCount = s?.Plaques?.Count ?? 0;
		_plaqueTitle = Tr.Get("mart.plaque.title", "鎏金荣誉木匾");
		_plaqueCountBadge = Tr.Get("mart.plaque.countBadge", "共 {{count}} 块", ("count", _plaqueCount));
		if (_plaqueCount > 0 && s?.Plaques is { Count: > 0 } plaques)
		{
			GourmetPlaque latest = plaques[plaques.Count - 1];
			string critic = !string.IsNullOrWhiteSpace(latest.CriticName) ? ShellText.Clean(latest.CriticName) : Tr.Get("mart.plaque.defaultCritic", "外地美食家");
			string item = !string.IsNullOrWhiteSpace(latest.ItemName) ? ShellText.Clean(latest.ItemName) : Tr.Get("mart.plaque.defaultItem", "镇店珍品");
			_plaqueSummaryText = Tr.Get("mart.plaque.latestLine", "最新授匾：{{critic}} · 品鉴「{{item}}」· 评分 {{score}}/100 · 成交 {{gold}}g", ("critic", critic), ("item", item), ("score", latest.Score), ("gold", latest.SoldGold));
			string cleanQuote = ShellText.Clean(latest.Quote);
			_plaqueQuoteText = cleanQuote.Length > 0 ? Tr.Get("mart.plaque.quoteLine", "「{{quote}}」", ("quote", cleanQuote)) : "";
		}
		else
		{
			_plaqueSummaryText = Tr.Get("mart.plaque.empty", "暂无荣誉木匾。接待挑剔熟客或外地美食家大单并议价大成功，即可获赠鎏金木匾。");
			_plaqueQuoteText = "";
		}
	}

	private void EnsureGourmetWrapped(int innerW)
	{
		if (_gourmetWrapW == innerW)
		{
			return;
		}
		_gourmetWrapW = innerW;
		RefillWrapped(_surgeTitleWrapped, _surgeTitle, innerW, 0.8f);
		RefillWrapped(_surgeDetailWrapped, _surgeDetailText, innerW, 0.74f);
		RefillWrapped(_surgeStreakWrapped, _surgeStreakText, innerW, 0.72f);
		RefillWrapped(_snipeTitleWrapped, _snipeTitle, innerW, 0.78f);
		RefillWrapped(_snipeDetailWrapped, _snipeDetailText, innerW, 0.73f);
		RefillWrapped(_plaqueSummaryWrapped, _plaqueSummaryText, innerW, 0.74f);
		RefillWrapped(_plaqueQuoteWrapped, _plaqueQuoteText, Math.Max(80, innerW - 14), 0.74f);
	}

	private static void FillRivalCache(MartService m, RivalRowCache cache, string rival, string name, int invest)
	{
		bool partner = m.State?.Rivals.TryGetValue(rival, out RivalState? r) == true && r!.Partner;
		int health = m.Health(rival);
		string state = partner ? Tr.Get("mart.partner", "已入股，不再抢生意") : MartService.HealthName(health);
		cache.Rival = rival;
		cache.ShopName = name;
		cache.InvestCost = invest;
		cache.Partner = partner;
		cache.Health = health;
		cache.Line = Tr.Get("mart.rivalLine", "{{shop}}：{{state}} · 生意剩 {{pct}}%", ("shop", name), ("state", state), ("pct", (int)(m.ShareLeft(rival) * 100)));
		cache.InvestLabel = Tr.Get("mart.invest", "投资入股 {{gold}}g", ("gold", invest));
	}

	private void RebuildShelvesAndPromoGoodsCache()
	{
		_shelfRowsCache.Clear();
		_promoGoodsCache.Clear();
		_seenPromoIds.Clear();

		string sep = Tr.Get("list.sep", "、");
		string emptyLabel = Tr.Get("mart.stockEmpty", "（空着）");
		Farm? farm = Game1.getFarm();
		if (farm != null)
		{
			System.Text.StringBuilder sb = new System.Text.StringBuilder(96);
			foreach (StardewValley.Buildings.Building b in farm.buildings)
			{
				if (b.buildingType.Value != MartContent.BuildingId || b.isUnderConstruction())
				{
					continue;
				}
				if (b.GetIndoors() is not GameLocation loc)
				{
					continue;
				}
				foreach (Furniture f in loc.furniture)
				{
					if (!MartShelves.IsShelf(f))
					{
						continue;
					}
					StardewValley.Inventories.Inventory slots = MartShelves.Slots(f);
					int count = 0, near = 0, expired = 0;
					sb.Clear();
					for (int i = 0; i < slots.Count; i++)
					{
						if (slots[i] is not SObject o || o.Stack <= 0)
						{
							continue;
						}
						if (_promoGoodsCache.Count < 16 && o.QualifiedItemId != null && _seenPromoIds.Add(o.QualifiedItemId))
						{
							_promoGoodsCache.Add(o);
						}
						string stage = MartShelves.Stage(f, o);
						if (stage == Freshness.Near) near++;
						else if (stage == Freshness.Expired) expired++;
						if (count < 5)
						{
							if (count > 0) sb.Append(sep);
							sb.Append(o.DisplayName).Append('×').Append(o.Stack);
						}
						count++;
					}
					string list = count == 0 ? emptyLabel : (count > 5 ? sb.Append("……").ToString() : sb.ToString());
					string nearWarn = near > 0 ? Tr.Get("mart.nearCount", " · 临期 {{n}}", ("n", near)) : "";
					string expWarn = expired > 0 ? Tr.Get("mart.expiredCount", " · 过期 {{n}}", ("n", expired)) : "";
					_shelfRowsCache.Add(new ShelfRowCache
					{
						Line = $"· {MartService.ShelfName(f)}：{list}{nearWarn}{expWarn}",
						Color = expired > 0 ? Hearth.Berry : Hearth.Quill
					});
				}
			}
		}

		int stock = 0;
		StardewValley.Inventories.Inventory stockroom = MartShelves.Stockroom();
		for (int i = 0; i < stockroom.Count; i++)
		{
			if (stockroom[i] != null)
			{
				stock += stockroom[i].Stack;
			}
		}
		_stockroomLine = Tr.Get("mart.stockroomLine", "库房里还有 {{n}} 件（进的货送到这里；店里右下角的大箱子）。", ("n", stock));
		_smartRestockLabel = Tr.Get("mart.restock.smartLabel", "一键智能补货（自动保留已锁定货架与格子）：");
		for (int i = 0; i < SmartRestockModes.Length; i++)
		{
			_smartRestockModeNames[i] = RestockModeName(SmartRestockModes[i]);
		}
	}

	private void RebuildPromosCache(MartService m, int today)
	{
		_activePostersCache.Clear();
		_activePosterGroups.Clear();
		_cachedWindowItem = null;

		List<Promotion>? list = m.State?.Promotions;
		if (list != null)
		{
			for (int i = 0; i < list.Count; i++)
			{
				Promotion p = list[i];
				if (p.Until < today)
				{
					continue;
				}
				if (p.Kind == Promotion.Poster)
				{
					_activePosterGroups.Add(p.Target);
					_activePostersCache.Add(Tr.Get("mart.posterActive", "· 正在主推{{group}}，还剩 {{n}} 天", ("group", MartNames.Group(p.Target)), ("n", p.Until - today + 1)));
				}
				else if (p.Kind == Promotion.Window && _cachedWindowItem == null)
				{
					_cachedWindowItem = p.Target;
				}
			}
		}

		if (_promoGroupNames.Length != Goods.All.Length)
		{
			_promoGroupNames = new string[Goods.All.Length];
		}
		for (int i = 0; i < Goods.All.Length; i++)
		{
			_promoGroupNames[i] = MartNames.Group(Goods.All[i]);
		}
	}

	private void RebuildReviewsCache(MartService m)
	{
		_reviewsCache.Clear();
		_reviewHeaderStarsText = m.Stars.ToString("0.0");
		IReadOnlyList<Review> list = m.Reviews;
		for (int i = list.Count - 1; i >= 0 && _reviewsCache.Count < 30; i--)
		{
			Review r = list[i];
			_reviewsCache.Add(new ReviewRowCache
			{
				Stars = r.Stars,
				DisplayNpc = Ctx.Display(r.Npc),
				Text = r.Text,
				ItemsLine = r.Items.Length > 0 ? Tr.Get("mart.reviewItems", "买了：{{items}}", ("items", r.Items)) : ""
			});
		}
	}

	// ---------------- 概况 ----------------

	private int Overview(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		EnsureCache(m);
		EnsureGourmetStatusCache(m);
		int statusW = (int)Hearth.Width(_overviewStatusText) + 18;
		Hearth.InkBold(b, _overviewStatusText, new Vector2(x, y), _overviewStatusColor);
		if (w - statusW >= 240)
		{
			Hearth.Ink(b, Hearth.Truncate(_overviewTodayText, w - statusW, 0.85f), new Vector2(x + statusW, y + 2), Hearth.Quill, 0.85f);
			y += 44;
		}
		else
		{
			y += Hearth.LineHeight() + 4;
			Hearth.Ink(b, Hearth.Truncate(_overviewTodayText, w, 0.85f), new Vector2(x, y), Hearth.Quill, 0.85f);
			y += 40;
		}
		Stars(b, x, y + 2, m.Stars);
		Hearth.Ink(b, Hearth.Truncate(_overviewStarsText, Math.Max(120, w - 148), 0.78f), new Vector2(x + 148, y), Hearth.QuillSoft, 0.78f);
		y += 40;
		Hearth.Ink(b, Hearth.Truncate(_overviewLevelText, w, 0.8f), new Vector2(x, y), Hearth.Quill, 0.8f);
		y += 32;
		Hearth.Gauge(b, new Rectangle(x, y, Math.Min(420, w), 14), _overviewGaugeRatio);
		y += 30;
		if (_surgeActive)
		{
			y = DrawSurgeBanner(b, x, y, w) + 12;
		}
		if (_snipeActive)
		{
			y = DrawPierreSnipeAlert(b, x, y, w) + 12;
		}
		y = DrawLedgerCharts(b, hits, x, y, w) + 16;
		y = Market(b, x, y, w) + 14;
		y = DrawSeasonalPromoCard(b, m, x, y, w) + 14;
		y = DrawGourmetPlaqueCard(b, x, y, w) + 14;
		y = ShopType(b, hits, m, x, y, w) + 14;
		y = Shelves(b, hits, m, x, y, w) + 14;
		return Rivals(b, hits, m, x, y, w);
	}

	private int DrawSurgeBanner(SpriteBatch b, int x, int y, int w)
	{
		int innerW = Math.Max(120, w - 34);
		EnsureGourmetWrapped(innerW);
		int tagH = Hearth.LineHeight(0.68f) + 10;
		int cardH = 14 + tagH + 6 + _surgeTitleWrapped.Count * Hearth.LineHeight(0.8f) + 4 + _surgeDetailWrapped.Count * Hearth.LineHeight(0.74f) + 4 + _surgeStreakWrapped.Count * Hearth.LineHeight(0.72f) + 12;

		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CardSlip(b, card, highlight: true, fill: SurgeCardFill);
		Hearth.Fill(b, new Rectangle(card.X + 4, card.Y + 6, 4, card.Height - 12), SurgeAccent);

		int cy = card.Y + 14, tx = card.X + 18;
		Hearth.Tag(b, new Vector2(tx, cy), _surgeBadge, SurgeAccent, Hearth.Slip, 0.68f);

		const int pipW = 14;
		int pipsTotalW = SurgeRules.CollapseMissLimit * (pipW + 4) - 4;
		if (tx + Hearth.TagWidth(_surgeBadge, 0.68f) + 12 + pipsTotalW <= card.Right - 14)
		{
			int px = card.Right - 16 - pipsTotalW, py = cy + (tagH - 10) / 2;
			for (int i = 0; i < SurgeRules.CollapseMissLimit; i++)
			{
				Hearth.Fill(b, new Rectangle(px + i * (pipW + 4), py, pipW, 10), i < _surgeMissStreak ? LossAccentColor : Hearth.Seam * 0.55f);
			}
		}

		cy = DrawWrapped(b, _surgeTitleWrapped, tx, cy + tagH + 6, Hearth.Quill, 0.8f, bold: true);
		cy = DrawWrapped(b, _surgeDetailWrapped, tx, cy + 4, Hearth.LeafDeep, 0.74f);
		DrawWrapped(b, _surgeStreakWrapped, tx, cy + 4, _surgeMissStreak > 0 ? LossAccentColor : Hearth.QuillSoft, 0.72f);
		return card.Bottom;
	}

	private int DrawPierreSnipeAlert(SpriteBatch b, int x, int y, int w)
	{
		int innerW = Math.Max(120, w - 34);
		EnsureGourmetWrapped(innerW);
		int tagH = Hearth.LineHeight(0.68f) + 10;
		int cardH = 14 + tagH + 6 + _snipeTitleWrapped.Count * Hearth.LineHeight(0.78f) + 4 + _snipeDetailWrapped.Count * Hearth.LineHeight(0.73f) + 12;

		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CardSlip(b, card, fill: SnipeCardFill);
		Hearth.Fill(b, new Rectangle(card.X + 4, card.Y + 6, 4, card.Height - 12), LossAccentColor);

		int cy = card.Y + 14, tx = card.X + 18;
		Hearth.Tag(b, new Vector2(tx, cy), _snipeBadge, LossAccentColor, Hearth.Slip, 0.68f);
		cy = DrawWrapped(b, _snipeTitleWrapped, tx, cy + tagH + 6, LossAccentColor, 0.78f, bold: true);
		DrawWrapped(b, _snipeDetailWrapped, tx, cy + 4, Hearth.Quill, 0.73f);
		return card.Bottom;
	}

	private int DrawGourmetPlaqueCard(SpriteBatch b, int x, int y, int w)
	{
		int innerW = Math.Max(120, w - 34);
		EnsureGourmetWrapped(innerW);

		int badgeW = Hearth.TagWidth(_plaqueCountBadge, 0.68f);
		int tagH = Hearth.LineHeight(0.68f) + 10, titleLh = Hearth.LineHeight(0.84f), lhSum = Hearth.LineHeight(0.74f);
		bool sameRow = 22 + (int)Hearth.Width(_plaqueTitle, 0.84f) + badgeW + 14 <= innerW;
		int headerH = sameRow ? Math.Max(titleLh, tagH) : titleLh + 6 + tagH;
		int quoteH = _plaqueQuoteWrapped.Count * lhSum;
		int cardH = 14 + headerH + 6 + _plaqueSummaryWrapped.Count * lhSum + (quoteH > 0 ? 6 + quoteH + 6 : 0) + 12;

		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CardSlip(b, card, highlight: _plaqueCount > 0, fill: _plaqueCount > 0 ? PlaqueGoldFill : null);
		if (_plaqueCount > 0) Hearth.Fill(b, new Rectangle(card.X + 4, card.Y + 6, 4, card.Height - 12), GoldBadgeInk);

		int cy = card.Y + 14, tx = card.X + 18;
		b.Draw(Game1.mouseCursors, new Vector2(tx, cy + 4), StarSrc, _plaqueCount > 0 ? Color.White : Color.Black * 0.25f, 0f, Vector2.Zero, 2f, SpriteEffects.None, 1f);
		int titleMaxW = Math.Max(60, innerW - (sameRow ? badgeW + 36 : 24));
		Hearth.InkBold(b, Hearth.Truncate(_plaqueTitle, titleMaxW, 0.84f), new Vector2(tx + 22, cy), Hearth.Quill, 0.84f);
		Vector2 badgePos = sameRow ? new Vector2(card.Right - 16 - badgeW, cy - 2) : new Vector2(tx, cy + titleLh + 4);
		Hearth.Tag(b, badgePos, _plaqueCountBadge, GoldBadgeFill, GoldBadgeInk, 0.68f);

		cy = DrawWrapped(b, _plaqueSummaryWrapped, tx, cy + headerH + 6, _plaqueCount > 0 ? Hearth.Quill : Hearth.QuillSoft, 0.74f);
		if (quoteH > 0)
		{
			Hearth.Fill(b, new Rectangle(tx, cy + 6, 3, quoteH + 4), GoldBadgeInk * 0.65f);
			DrawWrapped(b, _plaqueQuoteWrapped, tx + 12, cy + 8, GoldBadgeInk, 0.74f);
		}
		return card.Bottom;
	}

	private int Market(SpriteBatch b, int x, int y, int w)
	{
		y = Heading(b, Tr.Get("mart.market", "今天的行情"), x, y);
		if (_marketWrapW != w)
		{
			_marketWrapW = w;
			RefillWrapped(_marketWrapped, _marketLineText, w, 0.78f, paragraphGap: true);
		}
		return DrawWrapped(b, _marketWrapped, x, y, Hearth.Quill, 0.78f);
	}

	private int ShopType(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		y = Heading(b, Tr.Get("mart.shopType", "店型"), x, y);
		if (_shopTypeWrapW != w)
		{
			_shopTypeWrapW = w;
			RefillWrapped(_shopTypeNoteWrapped, _shopTypeNoteText, w, 0.75f, paragraphGap: true);
			RefillWrapped(_shopTypeWaitWrapped, _shopTypeWaitText, w, 0.72f, paragraphGap: true);
		}
		y = DrawWrapped(b, _shopTypeNoteWrapped, x, y, Hearth.QuillSoft, 0.75f) + 6;
		if (m.DaysUntilTypeChange > 0)
		{
			return DrawWrapped(b, _shopTypeWaitWrapped, x, y, Hearth.QuillPale, 0.72f);
		}
		int bx = x;
		for (int i = 0; i < ShopTypes.All.Length; i++)
		{
			ShopType t = ShopTypes.All[i];
			string label = i < _shopTypeNames.Length ? _shopTypeNames[i] : MartNames.ShopType(t.Id);
			int bw = (int)Hearth.Width(label, 0.75f) + 36;
			if (bx > x && bx + bw > x + w)
			{
				bx = x;
				y += 48;
			}
			Rectangle r = new Rectangle(bx, y, bw, 40);
			string id = t.Id;
			Button(b, hits, r, label, () =>
			{
				if (m.SetShopType(id))
				{
					InvalidateCache();
					Host.Notice(Tr.Get("mart.typeSet", "改成了{{type}}。一周后才能再换。", ("type", MartNames.ShopType(id))));
				}
			}, disabled: t == m.Type, primary: t == m.Type);
			bx += bw + 8;
		}
		return y + 50;
	}

	private int Shelves(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		y = Heading(b, Tr.Get("mart.stock", "货架"), x, y);
		if (_shelvesWrapW != w)
		{
			_shelvesWrapW = w;
			for (int i = 0; i < _shelfRowsCache.Count; i++)
			{
				RefillWrapped(_shelfRowsCache[i].Wrapped, _shelfRowsCache[i].Line, w, 0.75f, paragraphGap: true);
			}
			RefillWrapped(_stockroomWrapped, _stockroomLine, w, 0.72f, paragraphGap: true);
			RefillWrapped(_smartRestockLabelWrapped, _smartRestockLabel, w, 0.74f, paragraphGap: true);
		}
		for (int i = 0; i < _shelfRowsCache.Count; i++)
		{
			ShelfRowCache row = _shelfRowsCache[i];
			y = DrawWrapped(b, row.Wrapped, x, y, row.Color, 0.75f) + 2;
		}
		y = DrawWrapped(b, _stockroomWrapped, x, y + 6, Hearth.QuillSoft, 0.72f) + 8;
		y = DrawWrapped(b, _smartRestockLabelWrapped, x, y, Hearth.Quill, 0.74f) + 6;
		int bx = x;
		for (int i = 0; i < SmartRestockModes.Length; i++)
		{
			RestockMode mode = SmartRestockModes[i];
			string label = _smartRestockModeNames[i];
			int bw = Math.Min(w, (int)Hearth.Width(label, 0.74f) + 34);
			if (bx > x && bx + bw > x + w)
			{
				bx = x;
				y += 48;
			}
			Rectangle r = new Rectangle(bx, y, bw, 40);
			Button(b, hits, r, Hearth.Truncate(label, bw - 14, 0.74f), () =>
			{
				RestockReport report = m.RestockSmart(mode);
				InvalidateCache();
				if (StardewModdingAPI.Context.IsMainPlayer)
				{
					Host.Notice(Tr.Get(
						"mart.restock.toast",
						"{{mode}}：补上 {{placed}} 件，整理 {{shelves}} 个货架（跳过锁定 {{locked}} 处）。",
						("mode", label),
						("placed", report.Placed),
						("shelves", report.ShelvesTouched),
						("locked", report.SkippedLocked)));
				}
			}, primary: mode == RestockMode.ZoneTemp);
			bx += bw + 8;
		}
		return y + 50;
	}

	private static string RestockModeName(RestockMode mode) => mode switch
	{
		RestockMode.FifoFresh => Tr.Get("mart.restock.fifoFresh", "先进先出"),
		RestockMode.PromoVip => Tr.Get("mart.restock.promoVip", "大促/熟客优先"),
		RestockMode.HighMargin => Tr.Get("mart.restock.highMargin", "高毛利优先"),
		_ => Tr.Get("mart.restock.zoneTemp", "按温区保鲜")
	};

	private int Rivals(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		if (!Ctx.Config().MartCompetition)
		{
			return y;
		}
		y = Heading(b, Tr.Get("mart.rivals", "镇上的商店"), x, y);
		y = DrawRivalRow(b, hits, m, x, y, w, _pierreRivalCache);
		if (MartService.JojaOpen)
		{
			y = DrawRivalRow(b, hits, m, x, y, w, _jojaRivalCache);
		}
		y = DrawPierreDashboard(b, hits, m, x, y + 4, w) + 10;
		return DrawWrapped(b, _pierreSupplyNoteWrapped, x, y, Hearth.QuillPale, 0.7f);
	}

	private int DrawRivalRow(SpriteBatch b, Hits hits, MartService m, int x, int y, int w, RivalRowCache cache)
	{
		if (cache.Partner)
		{
			return Text(b, cache.Line, x, y + 6, w, Hearth.Quill, 0.8f) + 12;
		}
		Rectangle btn = Fit(x + w, y, cache.InvestLabel);
		int textMaxW = Math.Max(120, btn.X - x - 12);
		Hearth.Ink(b, Hearth.Truncate(cache.Line, textMaxW, 0.8f), new Vector2(x, y + 8), cache.Health >= Competition.Losing ? Hearth.Rust : Hearth.Quill, 0.8f);
		string rival = cache.Rival;
		string shopName = cache.ShopName;
		int invest = cache.InvestCost;
		Button(b, hits, btn, cache.InvestLabel, () =>
		{
			if (m.Invest(rival, invest))
			{
				InvalidateCache();
				Host.Notice(Tr.Get("mart.investDone", "入股了 {{shop}}，两家店不再抢生意。", ("shop", shopName)));
			}
		}, disabled: Game1.player.Money < invest);
		return y + 50;
	}

	private int DrawPierreDashboard(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		int innerW = w - 32;
		if (_pierreWrapW != w)
		{
			_pierreWrapW = w;
			RefillWrapped(_pierreSummaryWrapped, _pierreSummaryText, innerW, 0.74f);
			RefillWrapped(_pierreModsWrapped, _pierreModsText, innerW, 0.7f);
			RefillWrapped(_pierreSupplyNoteWrapped, _pierreSupplyNoteText, w, 0.7f, paragraphGap: true);
		}
		bool twoCol = w >= 660;
		int gaugeBlockH = twoCol ? 52 : 96;
		int lhSum = Hearth.LineHeight(0.74f);
		int lhMod = Hearth.LineHeight(0.7f);
		int cardH = 50 + gaugeBlockH + _pierreSummaryWrapped.Count * lhSum + _pierreModsWrapped.Count * lhMod + 58;

		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CardSlip(b, card);

		int cy = card.Y + 12;
		int badgeW = Hearth.TagWidth(_pierreBadgeLabel, 0.72f);
		Hearth.InkBold(b, Hearth.Truncate(_pierreTitle, Math.Max(80, innerW - badgeW - 14), 0.84f), new Vector2(card.X + 16, cy), Hearth.Quill, 0.84f);
		Hearth.Tag(b, new Vector2(card.Right - 16 - badgeW, cy - 2), _pierreBadgeLabel, _pierreBadgeFill, _pierreBadgeInk, 0.72f);
		cy += 38;

		// 信任度 vs 敌意度双进度条
		if (twoCol)
		{
			int gw = (innerW - 20) / 2;
			Hearth.Ink(b, _pierreTrustLabel, new Vector2(card.X + 16, cy), Hearth.LeafDeep, 0.72f);
			Hearth.Gauge(b, new Rectangle(card.X + 16, cy + 26, gw, 14), _pierreTrust / 100f, Hearth.Leaf);
			int rx = card.X + 16 + gw + 20;
			Hearth.Ink(b, _pierreHostilityLabel, new Vector2(rx, cy), Hearth.Berry, 0.72f);
			Hearth.Gauge(b, new Rectangle(rx, cy + 26, innerW - gw - 20, 14), _pierreHostility / 100f, Hearth.Berry);
		}
		else
		{
			Hearth.Ink(b, _pierreTrustLabel, new Vector2(card.X + 16, cy), Hearth.LeafDeep, 0.72f);
			Hearth.Gauge(b, new Rectangle(card.X + 16, cy + 24, innerW, 14), _pierreTrust / 100f, Hearth.Leaf);
			Hearth.Ink(b, _pierreHostilityLabel, new Vector2(card.X + 16, cy + 44), Hearth.Berry, 0.72f);
			Hearth.Gauge(b, new Rectangle(card.X + 16, cy + 68, innerW, 14), _pierreHostility / 100f, Hearth.Berry);
		}
		cy += gaugeBlockH;

		for (int i = 0; i < _pierreSummaryWrapped.Count; i++)
		{
			Hearth.Ink(b, _pierreSummaryWrapped[i], new Vector2(card.X + 16, cy), Hearth.Quill, 0.74f);
			cy += lhSum;
		}
		for (int i = 0; i < _pierreModsWrapped.Count; i++)
		{
			Hearth.Ink(b, _pierreModsWrapped[i], new Vector2(card.X + 16, cy), Hearth.QuillSoft, 0.7f);
			cy += lhMod;
		}
		cy += 8;

		int negW = Math.Min(innerW, (int)Hearth.Width(_pierreNegLabel, 0.75f) + 42);
		Rectangle negBtn = new Rectangle(card.X + 16, cy, negW, 40);
		Button(b, hits, negBtn, _pierreNegLabel, () =>
		{
			m.NegotiateWithPierre(out string msg);
			InvalidateCache();
			if (!string.IsNullOrEmpty(msg))
			{
				Host.Notice(msg);
			}
		}, primary: true);
		return card.Bottom;
	}

	private static (string Label, Color Fill, Color Ink) PierreEndingBadge(string ending) => ending switch
	{
		PierreEndings.DirectSupply => (Tr.Get("mart.pierre.endingBadge.direct_supply", "直供协议"), Hearth.LeafPale, Hearth.LeafDeep),
		PierreEndings.JointTourism => (Tr.Get("mart.pierre.endingBadge.joint_tourism", "联名文旅"), GoldBadgeFill, GoldBadgeInk),
		PierreEndings.MonopolyPolarized => (Tr.Get("mart.pierre.endingBadge.monopoly", "一家独大"), Hearth.AmberPale, Hearth.Rust),
		PierreEndings.GuildBoycott => (Tr.Get("mart.pierre.endingBadge.boycott", "行业抵制"), Hearth.RosePale, Hearth.Berry),
		_ => (Tr.Get("mart.pierre.endingBadge.none", "正常较劲"), Hearth.ParchmentDeep, Hearth.QuillSoft)
	};

	private static string BuildPierreModifiersText(PierreWarOutcome war)
	{
		string sep = Tr.Get("list.sep", "、");
		List<string> parts = new List<string>(4);
		if (Math.Abs(war.SupplierMultiplier - 1.0) > 0.001)
		{
			parts.Add(Tr.Get("mart.pierre.modSupplier", "皮埃尔进货价 {{pct}}%", ("pct", (int)Math.Round(war.SupplierMultiplier * 100))));
		}
		if (Math.Abs(war.TrafficBonus) > 0.001)
		{
			int pct = (int)Math.Round(war.TrafficBonus * 100);
			parts.Add(Tr.Get("mart.pierre.modTraffic", "店铺客流 {{val}}%", ("val", pct > 0 ? "+" + pct : pct.ToString())));
		}
		if (Math.Abs(war.WeekendTrafficBonus) > 0.001)
		{
			int pct = (int)Math.Round(war.WeekendTrafficBonus * 100);
			parts.Add(Tr.Get("mart.pierre.modWeekend", "周末客流 {{val}}%", ("val", pct > 0 ? "+" + pct : pct.ToString())));
		}
		if (Math.Abs(war.TrustFactor) > 0.001)
		{
			int pct = (int)Math.Round(war.TrustFactor * 100);
			parts.Add(Tr.Get("mart.pierre.modTrust", "购买意愿 {{val}}%", ("val", pct > 0 ? "+" + pct : pct.ToString())));
		}
		return parts.Count == 0
			? Tr.Get("mart.pierre.modNone", "当前无额外商战修正")
			: string.Join(sep, parts);
	}

	// ---------------- 进货 ----------------

	private int Supply(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		y = Text(b, Tr.Get("mart.supplyNote", "今天下单、现在付钱，明早 6 点送到店里的库房（右下角的大箱子）。进价是出货价的 1.4 倍，赚头没有自己种的多；进的货标着“进的货”，顾客不会多给钱。"), x, y, w, Hearth.QuillSoft, 0.74f) + 8;
		int bx = x;
		foreach (Supplier sup in Suppliers.All)
		{
			string label = Ctx.Display(sup.Npc) + " · " + MartNames.Group(sup.Group);
			int bw = (int)Hearth.Width(label, 0.75f) + 36;
			if (bx + bw > x + w)
			{
				bx = x;
				y += 48;
			}
			Rectangle r = new Rectangle(bx, y, bw, 40);
			Hearth.PaperTab(b, r, label, sup.Npc == _supplier, Hearth.Hover(r, _view), 0.75f);
			string npc = sup.Npc;
			hits.Add(r, () => _supplier = npc, _view);
			bx += bw + 8;
		}
		y += 56;
		Hearth.Ink(b, Tr.Get("mart.qty", "每次订"), new Vector2(x, y + 10), Hearth.QuillSoft, 0.78f);
		int qx = x + 100;
		foreach (int q in QtyChoices)
		{
			Rectangle r = new Rectangle(qx, y, 64, 40);
			Hearth.PaperTab(b, r, q.ToString(), q == _qty, Hearth.Hover(r, _view), 0.75f);
			int pick = q;
			hits.Add(r, () => _qty = pick, _view);
			qx += 72;
		}
		y += 56;
		IReadOnlyList<(string ItemId, string Name, int Cost)> items = m.SupplierItems(_supplier);
		if (items.Count == 0)
		{
			y = Text(b, Tr.Get("mart.noSupply", "这一季没有货。"), x, y, w, Hearth.QuillPale);
		}
		foreach ((string id, string name, int cost) in items)
		{
			if (ItemRegistry.Create(id, allowNull: true) is Item icon)
			{
				icon.drawInMenu(b, new Vector2(x - 6, y - 10), 0.7f);
			}
			Hearth.Ink(b, Tr.Get("mart.supplyLine", "{{item}} · 进价 {{cost}}g · 卖价约 {{retail}}g", ("item", name), ("cost", cost), ("retail", ItemRegistry.Create(id) is SObject o ? MartService.BasePrice(o) : 0)), new Vector2(x + 56, y + 8), Hearth.Quill, 0.78f);
			string label = Tr.Get("mart.orderBtn", "订 {{n}} 个（{{gold}}g）", ("n", _qty), ("gold", cost * _qty));
			string item = id;
			Button(b, hits, Fit(x + w, y, label), label, () =>
			{
				if (m.PlaceOrder(_supplier, item, _qty))
				{
					Host.Notice(Tr.Get("mart.ordered", "订好了，明早送到库房。"));
				}
			}, disabled: Game1.player.Money < cost * _qty);
			y += 52;
		}
		List<Order> orders = m.State?.Orders ?? new List<Order>();
		if (orders.Count > 0)
		{
			y = Heading(b, Tr.Get("mart.pending", "明早送到"), x, y + 10);
			foreach (Order o in orders)
			{
				string name = ItemRegistry.Create(o.ItemId, allowNull: true)?.DisplayName ?? o.ItemId;
				y = Text(b, $"· {Ctx.Display(o.Supplier)}：{name} ×{o.Qty}（{o.Cost}g）", x, y, w, Hearth.Quill, 0.75f);
			}
		}
		return y;
	}

	// ---------------- 宣传 ----------------

	private int Promo(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		EnsureCache(m);
		if (_promoWrapW != w)
		{
			_promoWrapW = w;
			RefillWrapped(_posterNoteWrapped, Tr.Get("mart.posterNote", "主推一类货：这类货更好卖（×1.4），来的人也多一成半。店里墙上会挂一条横幅。"), w, 0.74f, paragraphGap: true);
			RefillWrapped(_windowNoteWrapped, Tr.Get("mart.windowNote", "挑一样货放进橱窗：进门的人最先看到它，更好卖（×1.8）。一次只能放一样。"), w, 0.74f, paragraphGap: true);
			RefillWrapped(_megaphoneNoteWrapped, Tr.Get("mart.megaphoneNote", "在门口吆喝一声：接下来半小时左右陆续来三位客人。只在营业时间能用。"), w, 0.74f, paragraphGap: true);
			_activePostersWrapped.Clear();
			for (int i = 0; i < _activePostersCache.Count; i++)
			{
				List<string> wrapped = new List<string>();
				RefillWrapped(wrapped, _activePostersCache[i], w, 0.78f, paragraphGap: true);
				_activePostersWrapped.Add(wrapped);
			}
		}

		y = Heading(b, Tr.Get("mart.poster", "海报（{{gold}}g，贴一周）", ("gold", Promotions.PosterCost)), x, y);
		y = DrawWrapped(b, _posterNoteWrapped, x, y, Hearth.QuillSoft, 0.74f) + 6;
		for (int i = 0; i < _activePostersWrapped.Count; i++)
		{
			y = DrawWrapped(b, _activePostersWrapped[i], x, y, Hearth.LeafDeep, 0.78f);
		}
		int bx = x;
		for (int i = 0; i < Goods.All.Length; i++)
		{
			string g = Goods.All[i];
			if (g == Goods.General)
			{
				continue;
			}
			string label = i < _promoGroupNames.Length ? _promoGroupNames[i] : MartNames.Group(g);
			int bw = (int)Hearth.Width(label, 0.75f) + 36;
			if (bx + bw > x + w)
			{
				bx = x;
				y += 48;
			}
			Rectangle r = new Rectangle(bx, y + 4, bw, 40);
			string group = g;
			Button(b, hits, r, label, () =>
			{
				if (m.StartPoster(group))
				{
					InvalidateCache();
					Host.Notice(Tr.Get("mart.posterDone", "海报贴好了：主推{{group}}。", ("group", MartNames.Group(group))));
				}
			}, disabled: Game1.player.Money < Promotions.PosterCost || _activePosterGroups.Contains(g));
			bx += bw + 8;
		}
		y += 64;
		y = Heading(b, Tr.Get("mart.window", "橱窗（不要钱）"), x, y);
		y = DrawWrapped(b, _windowNoteWrapped, x, y, Hearth.QuillSoft, 0.74f) + 6;
		string? window = _cachedWindowItem;
		if (_promoGoodsCache.Count == 0)
		{
			y = Text(b, Tr.Get("mart.windowEmpty", "货架上还没有货。"), x, y, w, Hearth.QuillPale, 0.75f);
		}
		bx = x;
		for (int i = 0; i < _promoGoodsCache.Count; i++)
		{
			SObject o = _promoGoodsCache[i];
			Rectangle r = new Rectangle(bx, y, 72, 72);
			Hearth.CardSlip(b, r, highlight: o.QualifiedItemId == window);
			o.drawInMenu(b, new Vector2(r.X + 4, r.Y + 4), 1f, 1f, 0.9f, StackDrawType.Hide);
			string id = o.QualifiedItemId;
			hits.Add(r, () =>
			{
				m.SetWindow(id == window ? "" : id);
				InvalidateCache();
			}, _view);
			bx += 80;
			if (bx + 72 > x + w)
			{
				bx = x;
				y += 80;
			}
		}
		y += 92;
		y = Heading(b, Tr.Get("mart.megaphone", "喇叭（{{gold}}g，一天一次）", ("gold", Promotions.MegaphoneCost)), x, y);
		y = DrawWrapped(b, _megaphoneNoteWrapped, x, y, Hearth.QuillSoft, 0.74f) + 6;
		string shout = m.MegaphoneUsed ? Tr.Get("mart.megaphoneUsed", "今天喊过了") : Tr.Get("mart.megaphoneBtn", "吆喝");
		Button(b, hits, new Rectangle(x, y, (int)Hearth.Width(shout, 0.75f) + 40, 40), shout, () =>
		{
			if (m.Megaphone())
			{
				InvalidateCache();
				Host.Notice(Tr.Get("mart.megaphoneDone", "“新鲜货上架啦！”——客人马上就来。"));
			}
		}, disabled: m.MegaphoneUsed || Game1.player.Money < Promotions.MegaphoneCost || !m.IsOpen(Game1.timeOfDay));
		return y + 56;
	}

	// ---------------- 评价 ----------------

	private int Reviews(SpriteBatch b, MartService m, int x, int y, int w)
	{
		EnsureCache(m);
		if (_reviewsWrapW != w)
		{
			_reviewsWrapW = w;
			RefillWrapped(_reviewNoteWrapped, Tr.Get("mart.reviewNote", "顾客走的时候会打分：价格、新鲜度、品质、该冷藏的放没放冷柜、排队久不久、店里布置、店员热不热情、找零对不对。星级越高客人越多。"), w, 0.72f, paragraphGap: true);
			int rowWrapW = Math.Max(80, w - 12);
			for (int i = 0; i < _reviewsCache.Count; i++)
			{
				ReviewRowCache row = _reviewsCache[i];
				RefillWrapped(row.WrappedText, row.Text, rowWrapW, 0.74f, paragraphGap: true);
				RefillWrapped(row.WrappedItems, row.ItemsLine, rowWrapW, 0.64f, paragraphGap: true);
			}
		}

		Stars(b, x, y + 2, m.Stars, 4f);
		Hearth.InkBold(b, _reviewHeaderStarsText, new Vector2(x + 200, y), Hearth.Quill);
		y += 48;
		y = DrawWrapped(b, _reviewNoteWrapped, x, y, Hearth.QuillSoft, 0.72f) + 10;
		if (_reviewsCache.Count == 0)
		{
			return Text(b, Tr.Get("mart.noReviews", "还没有评价。"), x, y, w, Hearth.QuillPale);
		}
		for (int i = 0; i < _reviewsCache.Count; i++)
		{
			ReviewRowCache row = _reviewsCache[i];
			Stars(b, x, y + 4, row.Stars, 2f);
			Hearth.Ink(b, row.DisplayNpc, new Vector2(x + 100, y), Hearth.Quill, 0.78f);
			y += 28;
			y = DrawWrapped(b, row.WrappedText, x + 12, y, Hearth.QuillSoft, 0.74f);
			if (row.WrappedItems.Count > 0)
			{
				y = DrawWrapped(b, row.WrappedItems, x + 12, y, Hearth.QuillPale, 0.64f);
			}
			y += 10;
		}
		return y;
	}

	// ---------------- 说明 ----------------

	private int Guide(SpriteBatch b, int x, int y, int w)
	{
		string lang = LocalizedContentManager.CurrentLanguageCode.ToString();
		if (_guideWrapW != w || _guideLang != lang)
		{
			_guideWrapW = w;
			_guideLang = lang;
			string text = Tr.Get("mart.guide2", "【在哪里建】去 Robin 的木匠铺（镇子北边、山脚下），点柜台 > 建造农场建筑 > 选“农夫小超市”（15000g、木材 300、石头 200），在农场上挑个空地放下，两天后建好，从正面的门进去。和 Farmer's Store 的分店不是一回事，两家可以同时开。\n【店里】照皮埃尔杂货店的样子：左上角是柜台和收银机，已经摆好两张白货架、一个玻璃冷柜、一个木柜、一个促销桶，右下角的大箱子是库房。想要更多货架（还有保温柜、窄货架），去 Robin 店里买。\n【上架】拿着东西点货架就放上去；空手点货架打开货架窗口：下面是背包，点东西上架（右键只放一个），点格子可以改价、取下。每种货架能放的东西不一样：鱼和蛋奶放冷柜坏得慢，熟食放保温柜，促销桶最显眼。\n【新鲜度】货从上架那天算：当日上架 > 新鲜 > 正常 > 临期 > 过期。过期的基本没人买，还会被差评。矿石、手工品、文物不会坏。\n【营业】默认 9:00 - 17:00。你在店里时，村民进门、挑货、到柜台排队，点柜台开始收银：一样样扫进袋子，再用硬币凑出找零。又快又对有小费。没人收银等太久，顾客会放下东西走掉。你不在时也照样卖，钱放进钱箱，点柜台取出。\n【经营】手机 > 小超市：选店型（主打哪类货）、看今天的行情（哪类紧俏）、进货（明早送到库房）、贴海报、放橱窗、吆喝、雇店员（收银 / 理货 / 迎宾，签 7 天或 28 天）、看评价。\n【竞争】卖得越好，Pierre 和 Joja 的生意越差：会吃紧、亏损，甚至停业整顿（只影响 AI星露谷 的经济，种子一定买得到）。亏损以后他们可能上门理论。\n【注意】偷来的东西放在店里卖，失主和熟人可能认出来。");
			RefillWrapped(_guideWrapped, text, w, 0.78f, paragraphGap: true);
		}
		return DrawWrapped(b, _guideWrapped, x, y, Hearth.Quill, 0.78f);
	}
}
