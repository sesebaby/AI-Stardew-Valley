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
using StardewValley;
using SObject = StardewValley.Object;

namespace AISV.UI.Apps;

internal sealed partial class FarmerMartPage
{
	// 复古方格账本纸配色
	private static Color GraphPaperFill => Hearth.Slip;
	private static Color GraphGridLine => Hearth.ParchmentDeep;
	private static Color GraphBorder => Hearth.Bark;
	private static Color GraphInk => Hearth.Quill;

	private static readonly Color LineRevenueColor = new Color(196, 130, 24);
	private static readonly Color LineProfitColor = new Color(44, 114, 52);
	private static readonly Color LossAccentColor = new Color(178, 56, 44);

	private static readonly Color[] CategoryBarColors =
	{
		new Color(102, 152, 62),  // 蔬果
		new Color(204, 108, 128), // 花卉
		new Color(64, 136, 174),  // 水产
		new Color(184, 124, 48),  // 工匠品
		new Color(210, 102, 58),  // 熟食
		new Color(138, 114, 88)   // 其他
	};

	// 三源心愿单标签配色
	private static readonly Color SrcPersonaFill = new Color(246, 220, 198);
	private static readonly Color SrcPersonaInk = new Color(140, 62, 24);
	private static readonly Color SrcSeasonFill = new Color(216, 236, 198);
	private static readonly Color SrcSeasonInk = new Color(44, 100, 32);
	private static Color SrcMemoryFill => Hearth.HeaderTint;
	private static Color SrcMemoryInk => Hearth.Quill;

	// 熟客等级徽章配色
	private static Color GoldBadgeFill => Hearth.Honey;
	private static Color GoldBadgeInk => Hearth.Wood;
	private static Color SilverBadgeFill => Hearth.ParchmentDeep;
	private static Color SilverBadgeInk => Hearth.QuillSoft;

	private readonly struct StockoutRowCache
	{
		public readonly string Name;
		public readonly string RightText;
		public readonly int LostGold;

		public StockoutRowCache(string name, string rightText, int lostGold)
		{
			Name = name;
			RightText = rightText;
			LostGold = lostGold;
		}
	}

	private readonly struct WishlistPillCache
	{
		public readonly string Text;
		public readonly Color Fill;
		public readonly Color Ink;

		public WishlistPillCache(string text, Color fill, Color ink)
		{
			Text = text;
			Fill = fill;
			Ink = ink;
		}
	}

	private sealed class VipRowCache
	{
		public string Npc = "";
		public string DisplayName = "";
		public VipTier Tier;
		public string TierLabel = "";
		public Color BadgeFill;
		public Color BadgeInk;
		public string StatsLine = "";
		public string PerksLine = "";
		public string MissLine = "";
		public List<WishlistPillCache> Wishlist = new List<WishlistPillCache>(4);
	}

	private sealed class StaffLogRowCache
	{
		public string Line = "";
		public List<string> Wrapped = new List<string>();
	}

	private sealed class SeasonalRowCache
	{
		public string Line = "";
		public List<string> Wrapped = new List<string>();
	}

	private sealed class ShelfRowCache
	{
		public string Line = "";
		public Color Color;
		public List<string> Wrapped = new List<string>();
	}

	private sealed class ReviewRowCache
	{
		public double Stars;
		public string DisplayNpc = "";
		public string Text = "";
		public string ItemsLine = "";
		public List<string> WrappedText = new List<string>();
		public List<string> WrappedItems = new List<string>();
	}

	private readonly Dictionary<string, string> _itemGroupCache = new Dictionary<string, string>(StringComparer.Ordinal);
	private readonly List<StockoutRowCache> _stockoutTop = new List<StockoutRowCache>(6);
	private readonly List<VipRowCache> _vipCache = new List<VipRowCache>();
	private readonly List<StaffLogRowCache> _staffLogsCache = new List<StaffLogRowCache>(20);
	private readonly List<SeasonalRowCache> _upcomingPromosCache = new List<SeasonalRowCache>(4);
	private readonly List<ShelfRowCache> _shelfRowsCache = new List<ShelfRowCache>();
	private readonly List<SObject> _promoGoodsCache = new List<SObject>(16);
	private readonly HashSet<string> _seenPromoIds = new HashSet<string>(StringComparer.Ordinal);
	private readonly List<string> _activePostersCache = new List<string>();
	private readonly List<List<string>> _activePostersWrapped = new List<List<string>>();
	private readonly HashSet<string> _activePosterGroups = new HashSet<string>(StringComparer.Ordinal);
	private readonly List<ReviewRowCache> _reviewsCache = new List<ReviewRowCache>(30);
	private readonly List<string> _marketWrapped = new List<string>();
	private readonly List<string> _shopTypeNoteWrapped = new List<string>();
	private readonly List<string> _shopTypeWaitWrapped = new List<string>();
	private readonly List<string> _stockroomWrapped = new List<string>();
	private readonly List<string> _smartRestockLabelWrapped = new List<string>();
	private readonly List<string> _pierreSummaryWrapped = new List<string>();
	private readonly List<string> _pierreModsWrapped = new List<string>();
	private readonly List<string> _pierreSupplyNoteWrapped = new List<string>();
	private readonly List<string> _posterNoteWrapped = new List<string>();
	private readonly List<string> _windowNoteWrapped = new List<string>();
	private readonly List<string> _megaphoneNoteWrapped = new List<string>();
	private readonly List<string> _reviewNoteWrapped = new List<string>();
	private readonly List<string> _guideWrapped = new List<string>();
	private readonly string[] _smartRestockModeNames = new string[4];
	private string[] _shopTypeNames = Array.Empty<string>();
	private string[] _promoGroupNames = Array.Empty<string>();

	private int _chartDays = 7;
	private int _vipTierFilter = -1; // -1=全部, 0..3 对应 VipTier
	private bool _cacheDirty = true;
	private int _cachedDay = -1;
	private int _cachedDaysWindow = -1;
	private int _cachedSalesCount = -1;
	private int _cachedStockoutSig = -1;
	private int _cachedVipSig = -1;
	private int _cachedStaffSig = -1;
	private int _cachedOverviewSig = -1;
	private int _cachedShelvesSig = -1;
	private int _cachedPromosSig = -1;
	private int _cachedReviewsSig = -1;
	private string _cachedLang = "";

	private int _todayRevenue;
	private string _overviewStatusText = "";
	private Color _overviewStatusColor;
	private string _overviewTodayText = "";
	private string _overviewStarsText = "";
	private string _overviewLevelText = "";
	private float _overviewGaugeRatio;
	private string _marketLineText = "";
	private int _marketWrapW = -1;
	private string _shopTypeNoteText = "";
	private string _shopTypeWaitText = "";
	private int _shopTypeWrapW = -1;
	private string _stockroomLine = "";
	private string _smartRestockLabel = "";
	private int _shelvesWrapW = -1;
	private int _pierreTrust;
	private int _pierreHostility;
	private string _pierreTitle = "";
	private string _pierreBadgeLabel = "";
	private Color _pierreBadgeFill;
	private Color _pierreBadgeInk;
	private string _pierreTrustLabel = "";
	private string _pierreHostilityLabel = "";
	private string _pierreNegLabel = "";
	private string _pierreSummaryText = "";
	private string _pierreModsText = "";
	private string _pierreSupplyNoteText = "";
	private int _pierreWrapW = -1;
	private string? _cachedWindowItem;
	private int _promoWrapW = -1;
	private string _reviewHeaderStarsText = "";
	private int _reviewsWrapW = -1;
	private int _guideWrapW = -1;
	private string _guideLang = "";

	private int[] _revSeries = Array.Empty<int>();
	private int[] _profitSeries = Array.Empty<int>();
	private string[] _dayLabels = Array.Empty<string>();
	private int[] _catTotals = new int[6];
	private string[] _catLabels = new string[6];
	private string[] _catValueLabels = new string[6];
	private int _catMax = 1;
	private int _chartMax = 1;
	private string _yMaxLabel = "0g";
	private string _yMidLabel = "0g";
	private string _revLegendText = "";
	private string _profitLegendText = "";
	private string _catTitleText = "";
	private string _stockoutSummaryText = "";
	private int _stockoutMaxLost = 1;
	private int _totalRev;
	private int _totalProfit;

	private int _lastHoverIdx = -1;
	private int _lastHoverDays = -1;
	private string _hoverTipText = "";

	private string _activeSeasonalTitle = "";
	private string _activeSeasonalDetail = "";
	private bool _hasActiveSeasonal;
	private int _seasonalWrapW = -1;
	private readonly List<string> _activeSeasonalWrapped = new List<string>();
	private readonly List<string> _noneSeasonalWrapped = new List<string>();
	private int _staffLogWrapW = -1;

	private string _vipCountsSummary = "";

	public override void Reload()
	{
		_cacheDirty = true;
		_lastHoverIdx = -1;
		if (Mart is MartService m && m.HasShop)
		{
			EnsureCache(m);
		}
	}

	private void InvalidateCache()
	{
		_cacheDirty = true;
		_lastHoverIdx = -1;
	}

	private string GroupOfItemId(string itemId)
	{
		if (string.IsNullOrWhiteSpace(itemId))
		{
			return Goods.General;
		}
		if (_itemGroupCache.TryGetValue(itemId, out string? cached))
		{
			return cached;
		}
		string resolved = ItemRegistry.Create(itemId, allowNull: true) is SObject obj
			? MartShelves.Group(obj)
			: Goods.General;
		_itemGroupCache[itemId] = resolved;
		return resolved;
	}

	private void EnsureCache(MartService m)
	{
		int today = Game1.Date.TotalDays;
		int salesCount = m.Sales.All.Count;
		int stockoutSig = ComputeStockoutSig(m.State?.Stockouts);
		int vipSig = ComputeVipSig(m.State?.Vips);
		int staffSig = ComputeStaffSig(m.State?.Clerks, m.State?.StaffLogs);
		int overviewSig = ComputeOverviewSig(m, today);
		int shelvesSig = ComputeShelvesSig();
		int promosSig = ComputePromosSig(m, today);
		int reviewsSig = ComputeReviewsSig(m.Reviews);
		string lang = LocalizedContentManager.CurrentLanguageCode.ToString();

		bool langChanged = _cachedLang != lang;
		bool chartDirty = _cacheDirty || _cachedDay != today || _cachedDaysWindow != _chartDays || _cachedSalesCount != salesCount || _cachedStockoutSig != stockoutSig || langChanged;
		bool seasonalDirty = _cacheDirty || _cachedDay != today || langChanged;
		bool vipDirty = _cacheDirty || _cachedVipSig != vipSig || langChanged;
		bool staffDirty = _cacheDirty || _cachedStaffSig != staffSig || langChanged;
		bool overviewDirty = _cacheDirty || chartDirty || _cachedOverviewSig != overviewSig || langChanged;
		bool shelvesDirty = _cacheDirty || _cachedDay != today || _cachedShelvesSig != shelvesSig || langChanged;
		bool promosDirty = _cacheDirty || _cachedDay != today || _cachedPromosSig != promosSig || langChanged;
		bool reviewsDirty = _cacheDirty || _cachedReviewsSig != reviewsSig || langChanged;

		if (!chartDirty && !seasonalDirty && !vipDirty && !staffDirty && !overviewDirty && !shelvesDirty && !promosDirty && !reviewsDirty)
		{
			return;
		}

		_cacheDirty = false;
		_cachedDay = today;
		_cachedDaysWindow = _chartDays;
		_cachedSalesCount = salesCount;
		_cachedStockoutSig = stockoutSig;
		_cachedVipSig = vipSig;
		_cachedStaffSig = staffSig;
		_cachedOverviewSig = overviewSig;
		_cachedShelvesSig = shelvesSig;
		_cachedPromosSig = promosSig;
		_cachedReviewsSig = reviewsSig;
		_cachedLang = lang;
		_lastHoverIdx = -1;

		if (chartDirty)
		{
			RebuildChartCache(m, today);
		}
		if (seasonalDirty)
		{
			RebuildSeasonalCache(m);
			_seasonalWrapW = -1;
		}
		if (vipDirty)
		{
			RebuildVipCache(m);
		}
		if (staffDirty)
		{
			RebuildStaffLogsCache(m);
			_staffLogWrapW = -1;
		}
		if (overviewDirty)
		{
			RebuildOverviewCache(m);
		}
		if (shelvesDirty)
		{
			RebuildShelvesAndPromoGoodsCache();
			_shelvesWrapW = -1;
		}
		if (promosDirty || langChanged)
		{
			RebuildPromosCache(m, today);
			_promoWrapW = -1;
		}
		if (reviewsDirty)
		{
			RebuildReviewsCache(m);
			_reviewsWrapW = -1;
		}
	}

	private static int ComputeOverviewSig(MartService m, int today)
	{
		MartState? s = m.State;
		int h = today * 397;
		h = unchecked(h * 31 + (m.IsOpen(Game1.timeOfDay) ? 1 : 0));
		h = unchecked(h * 31 + (m.Suspended ? 1 : 0));
		h = unchecked(h * 31 + (s?.Cashbox ?? 0));
		h = unchecked(h * 31 + (s?.Reputation ?? 0));
		h = unchecked(h * 31 + (s?.Xp ?? 0));
		h = unchecked(h * 31 + (int)Math.Round(m.Stars * 10));
		h = unchecked(h * 31 + m.Reviews.Count);
		h = unchecked(h * 31 + (m.Type.Id?.GetHashCode() ?? 0));
		h = unchecked(h * 31 + m.DaysUntilTypeChange);
		h = unchecked(h * 31 + Game1.seasonIndex * 7 + (Game1.isRaining ? 1 : 0));
		h = unchecked(h * 31 + (s?.PierreTrust ?? 0) * 13 + (s?.PierreHostility ?? 0) * 17);
		h = unchecked(h * 31 + (s?.BoycottUntil ?? -1));
		h = unchecked(h * 31 + (MartService.JojaOpen ? 1 : 0));
		h = unchecked(h * 31 + m.Health(Competition.Pierre) * 7 + (int)(m.ShareLeft(Competition.Pierre) * 100));
		h = unchecked(h * 31 + m.Health(Competition.Joja) * 11 + (int)(m.ShareLeft(Competition.Joja) * 100));
		if (s?.Rivals != null)
		{
			if (s.Rivals.TryGetValue(Competition.Pierre, out RivalState? pr) && pr.Partner) h = unchecked(h * 31 + 101);
			if (s.Rivals.TryGetValue(Competition.Joja, out RivalState? jr) && jr.Partner) h = unchecked(h * 31 + 203);
		}
		return h;
	}

	private static int ComputeShelvesSig()
	{
		Farm? farm = Game1.getFarm();
		if (farm == null)
		{
			return 0;
		}
		int h = 17;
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
			foreach (StardewValley.Objects.Furniture f in loc.furniture)
			{
				if (!MartShelves.IsShelf(f))
				{
					continue;
				}
				StardewValley.Inventories.Inventory slots = MartShelves.Slots(f);
				h = unchecked(h * 31 + slots.Count);
				for (int i = 0; i < slots.Count; i++)
				{
					if (slots[i] is SObject o && o.Stack > 0)
					{
						h = unchecked(h * 31 + (o.QualifiedItemId?.GetHashCode() ?? 0) + o.Stack * 13 + MartShelves.StockedDay(o) * 7);
					}
				}
			}
		}
		StardewValley.Inventories.Inventory room = MartShelves.Stockroom();
		for (int i = 0; i < room.Count; i++)
		{
			if (room[i] is Item it)
			{
				h = unchecked(h * 31 + it.Stack * 3 + (it.QualifiedItemId?.GetHashCode() ?? 0));
			}
		}
		return h;
	}

	private static int ComputePromosSig(MartService m, int today)
	{
		List<Promotion>? list = m.State?.Promotions;
		int h = (m.MegaphoneUsed ? 1 : 0) * 19;
		if (list != null)
		{
			for (int i = 0; i < list.Count; i++)
			{
				Promotion p = list[i];
				if (p.Until >= today)
				{
					h = unchecked(h * 31 + (p.Kind?.GetHashCode() ?? 0) + (p.Target?.GetHashCode() ?? 0) + p.Until * 7);
				}
			}
		}
		return h;
	}

	private static int ComputeReviewsSig(IReadOnlyList<Review> reviews)
	{
		if (reviews.Count == 0)
		{
			return 0;
		}
		Review last = reviews[reviews.Count - 1];
		return unchecked(reviews.Count * 397 + last.Day * 31 + last.Time);
	}

	private static int ComputeStockoutSig(List<StockoutRecord>? list)
	{
		if (list == null || list.Count == 0)
		{
			return 0;
		}
		int h = list.Count * 397;
		for (int i = 0; i < list.Count; i++)
		{
			StockoutRecord r = list[i];
			h = unchecked(h * 31 + r.Count * 17 + r.LostGold + r.LastDay);
		}
		return h;
	}

	private static int ComputeVipSig(Dictionary<string, VipProfile>? vips)
	{
		if (vips == null || vips.Count == 0)
		{
			return 0;
		}
		int h = vips.Count * 397;
		foreach (VipProfile p in vips.Values)
		{
			h = unchecked(h * 31 + p.Visits * 13 + p.TotalSpent + p.ConsecutiveMisses * 7 + p.ListWeek);
		}
		return h;
	}

	private static int ComputeStaffSig(List<Clerk>? clerks, List<StaffEventLog>? logs)
	{
		int h = 0;
		if (clerks != null)
		{
			h = clerks.Count * 101;
			for (int i = 0; i < clerks.Count; i++)
			{
				Clerk c = clerks[i];
				h = unchecked(h * 31 + c.CashierXp + c.StockerXp * 3 + c.ServiceXp * 5 + c.SecurityXp * 7 + c.Until);
			}
		}
		if (logs != null)
		{
			h = unchecked(h * 131 + logs.Count);
			if (logs.Count > 0)
			{
				h = unchecked(h * 31 + logs[logs.Count - 1].Day);
			}
		}
		return h;
	}

	private void RebuildChartCache(MartService m, int today)
	{
		(_revSeries, _profitSeries) = m.Sales.DailySeries(today, _chartDays, StoreSale.Ours);
		int len = _revSeries.Length;
		_dayLabels = new string[len];
		int totalRev = 0, totalProfit = 0, maxVal = 1;
		for (int i = 0; i < len; i++)
		{
			int rev = _revSeries[i];
			int prof = i < _profitSeries.Length ? _profitSeries[i] : 0;
			totalRev += rev;
			totalProfit += prof;
			if (rev > maxVal) maxVal = rev;
			if (prof > maxVal) maxVal = prof;
			int ago = len - 1 - i;
			_dayLabels[i] = ago == 0
				? Tr.Get("mart.chart.today", "今天")
				: Tr.Get("mart.chart.daysAgo", "{{n}}天前", ("n", ago));
		}
		_totalRev = totalRev;
		_totalProfit = totalProfit;
		_todayRevenue = len > 0 ? _revSeries[len - 1] : 0;
		_chartMax = maxVal;
		_yMaxLabel = $"{maxVal:N0}g";
		_yMidLabel = $"{maxVal / 2:N0}g";
		_revLegendText = $"{Tr.Get("mart.chart.revenue", "营收")} {totalRev:N0}g";
		_profitLegendText = $"{Tr.Get("mart.chart.profit", "估算毛利")} {totalProfit:N0}g";

		_catTotals = m.Sales.CategoryTotals(today, _chartDays, GroupOfItemId, StoreSale.Ours);
		_catLabels[0] = Tr.Get("mart.chart.cat.produce", "蔬果");
		_catLabels[1] = Tr.Get("mart.chart.cat.flower", "花卉");
		_catLabels[2] = Tr.Get("mart.chart.cat.fish", "水产");
		_catLabels[3] = Tr.Get("mart.chart.cat.artisan", "工匠品");
		_catLabels[4] = Tr.Get("mart.chart.cat.food", "熟食");
		_catLabels[5] = Tr.Get("mart.chart.cat.other", "其他");
		_catTitleText = Tr.Get("mart.chart.catTitle", "近 {{n}} 天品类销售", ("n", _chartDays));

		int cMax = 1;
		for (int i = 0; i < 6; i++)
		{
			if (_catTotals[i] > cMax)
			{
				cMax = _catTotals[i];
			}
			_catValueLabels[i] = $"{_catTotals[i]:N0}g";
		}
		_catMax = cMax;

		_stockoutTop.Clear();
		IReadOnlyList<StockoutRecord> raw = m.GetStockouts();
		int totalCount = 0, totalLost = 0;
		List<StockoutRecord> sorted = new List<StockoutRecord>(raw.Count);
		for (int i = 0; i < raw.Count; i++)
		{
			StockoutRecord r = raw[i];
			totalCount += r.Count;
			totalLost += r.LostGold;
			sorted.Add(r);
		}
		sorted.Sort((a, b) =>
		{
			int cmp = b.LostGold.CompareTo(a.LostGold);
			return cmp != 0 ? cmp : b.Count.CompareTo(a.Count);
		});
		int take = Math.Min(5, sorted.Count);
		_stockoutMaxLost = 1;
		for (int i = 0; i < take; i++)
		{
			StockoutRecord r = sorted[i];
			if (r.LostGold > _stockoutMaxLost)
			{
				_stockoutMaxLost = r.LostGold;
			}
			string name = string.IsNullOrWhiteSpace(r.ItemName) ? MartNames.Group(r.Group) : r.ItemName;
			string right = Tr.Get("mart.chart.stockoutRow", "{{n}} 次 · -{{gold}}g", ("n", r.Count), ("gold", r.LostGold));
			_stockoutTop.Add(new StockoutRowCache(name, right, r.LostGold));
		}
		_stockoutSummaryText = Tr.Get("mart.chart.stockoutSummary", "共缺 {{count}} 次 · 约损 {{gold}}g", ("count", totalCount), ("gold", totalLost));
	}

	private void RebuildSeasonalCache(MartService m)
	{
		_upcomingPromosCache.Clear();
		SeasonalPromo? active = m.ActiveSeasonalPromo();
		string sep = Tr.Get("list.sep", "、");
		if (active != null)
		{
			_hasActiveSeasonal = true;
			_activeSeasonalTitle = SeasonalPromoRules.LocalizedTitle(active);
			string groups = JoinGroupNames(active.BoostGroups, sep);
			_activeSeasonalDetail = Tr.Get(
				"mart.seasonal.activeDetail",
				"{{title}}（第 {{start}}-{{end}} 天）· 主推：{{groups}} · 需求 ×{{mult}} · 客流 +{{traffic}}%",
				("title", _activeSeasonalTitle),
				("start", active.StartDay),
				("end", active.EndDay),
				("groups", groups),
				("mult", active.DemandMult.ToString("0.00")),
				("traffic", (int)Math.Round(active.TrafficBonus * 100)));
		}
		else
		{
			_hasActiveSeasonal = false;
			_activeSeasonalTitle = "";
			_activeSeasonalDetail = "";
		}

		IReadOnlyList<UpcomingSeasonalPromo> upcoming = m.UpcomingSeasonalPromos(7);
		for (int i = 0; i < upcoming.Count; i++)
		{
			UpcomingSeasonalPromo u = upcoming[i];
			if (u.DaysUntil <= 0)
			{
				continue;
			}
			string groups = JoinGroupNames(u.Promo.BoostGroups, sep);
			_upcomingPromosCache.Add(new SeasonalRowCache
			{
				Line = Tr.Get(
					"mart.seasonal.upcomingLine",
					"{{days}} 天后：{{title}}（{{groups}} · 需求 ×{{mult}}）",
					("days", u.DaysUntil),
					("title", SeasonalPromoRules.LocalizedTitle(u.Promo)),
					("groups", groups),
					("mult", u.Promo.DemandMult.ToString("0.00")))
			});
		}
	}

	private static string JoinGroupNames(string[] groups, string sep)
	{
		if (groups == null || groups.Length == 0)
		{
			return "";
		}
		string[] names = new string[groups.Length];
		for (int i = 0; i < groups.Length; i++)
		{
			names[i] = MartNames.Group(groups[i]);
		}
		return string.Join(sep, names);
	}

	private void RebuildVipCache(MartService m)
	{
		_vipCache.Clear();
		IReadOnlyList<VipProfile> profiles = m.GetVipProfiles();
		int gold = 0, silver = 0, regular = 0, passerby = 0;
		for (int i = 0; i < profiles.Count; i++)
		{
			VipProfile p = profiles[i];
			VipTier tier = MartVipRules.TierOf(p);
			switch (tier)
			{
				case VipTier.Gold: gold++; break;
				case VipTier.Silver: silver++; break;
				case VipTier.Regular: regular++; break;
				default: passerby++; break;
			}
			VipRowCache row = new VipRowCache
			{
				Npc = p.Npc,
				DisplayName = Ctx.Display(p.Npc),
				Tier = tier,
				TierLabel = VipTierLabel(tier),
				StatsLine = Tr.Get("mart.vip.stats", "到店 {{visits}} 次 · 累计 {{spent}}g", ("visits", p.Visits), ("spent", p.TotalSpent)),
				MissLine = p.ConsecutiveMisses >= 2 ? Tr.Get("mart.vip.misses", "连续 {{n}} 次没买到", ("n", p.ConsecutiveMisses)) : ""
			};
			(row.BadgeFill, row.BadgeInk) = VipBadgeColors(tier);
			int tolPct = (int)Math.Round(MartVipRules.ToleranceBonus(tier) * 100);
			double budMult = MartVipRules.BudgetMultiplier(tier);
			row.PerksLine = tolPct > 0 || budMult > 1.0
				? Tr.Get("mart.vip.perks", "容忍 +{{tol}}% · 预算 ×{{bud}}", ("tol", tolPct), ("bud", budMult.ToString("0.0")))
				: "";

			for (int wi = 0; wi < p.Wishlist.Count; wi++)
			{
				WishlistGroup wg = p.Wishlist[wi];
				(string srcTag, Color fill, Color ink) = WishlistSourceStyle(wg.Source);
				row.Wishlist.Add(new WishlistPillCache($"{MartNames.Group(wg.Group)} · {srcTag}", fill, ink));
			}
			_vipCache.Add(row);
		}
		_vipCountsSummary = $"{VipTierLabel(VipTier.Gold)} {gold} · {VipTierLabel(VipTier.Silver)} {silver} · {VipTierLabel(VipTier.Regular)} {regular} · {VipTierLabel(VipTier.Passerby)} {passerby}";
	}

	private void RebuildStaffLogsCache(MartService m)
	{
		_staffLogsCache.Clear();
		IReadOnlyList<StaffEventLog> logs = m.GetStaffLogs();
		for (int i = 0; i < logs.Count; i++)
		{
			StaffEventLog log = logs[i];
			string dayTag = Tr.Get("mart.staff.logDay", "第 {{day}} 天", ("day", log.Day));
			string displayName = (Ctx.Display(log.Npc) ?? "").Trim();
			string text = (log.Text ?? "").Trim();
			bool startsWithName = displayName.Length > 0
				&& text.StartsWith(displayName, StringComparison.OrdinalIgnoreCase);
			_staffLogsCache.Add(new StaffLogRowCache
			{
				Line = startsWithName || displayName.Length == 0
					? $"· {dayTag} · {text}"
					: $"· {dayTag} · {displayName}：{text}"
			});
		}
	}

	private static string VipTierLabel(VipTier tier) => tier switch
	{
		VipTier.Gold => Tr.Get("mart.vip.tier.gold", "金卡"),
		VipTier.Silver => Tr.Get("mart.vip.tier.silver", "银卡"),
		VipTier.Regular => Tr.Get("mart.vip.tier.regular", "熟客"),
		_ => Tr.Get("mart.vip.tier.passerby", "路人")
	};

	private static (Color Fill, Color Ink) VipBadgeColors(VipTier tier) => tier switch
	{
		VipTier.Gold => (GoldBadgeFill, GoldBadgeInk),
		VipTier.Silver => (SilverBadgeFill, SilverBadgeInk),
		VipTier.Regular => (Hearth.LeafPale, Hearth.LeafDeep),
		_ => (Hearth.ParchmentDeep, Hearth.QuillSoft)
	};

	private static (string Tag, Color Fill, Color Ink) WishlistSourceStyle(string source) => source switch
	{
		MartVipRules.SourceSeason => (Tr.Get("mart.vip.srcShort.season", "时令"), SrcSeasonFill, SrcSeasonInk),
		MartVipRules.SourceMemory => (Tr.Get("mart.vip.srcShort.memory", "记忆"), SrcMemoryFill, SrcMemoryInk),
		_ => (Tr.Get("mart.vip.srcShort.persona", "个性"), SrcPersonaFill, SrcPersonaInk)
	};

	// ---------------- 复古方格纸走势图、品类柱状图与缺货榜 ----------------

	private static void DrawGraphCard(SpriteBatch b, Rectangle card, int gridStep = 24)
	{
		Hearth.Fill(b, new Rectangle(card.X + 3, card.Y + 3, card.Width, card.Height), GraphBorder * 0.22f);
		Hearth.Fill(b, card, GraphPaperFill);
		for (int gx = card.X + gridStep; gx < card.Right - 2; gx += gridStep)
		{
			Hearth.Fill(b, new Rectangle(gx, card.Y + 2, 1, card.Height - 4), GraphGridLine);
		}
		for (int gy = card.Y + gridStep; gy < card.Bottom - 2; gy += gridStep)
		{
			Hearth.Fill(b, new Rectangle(card.X + 2, gy, card.Width - 4, 1), GraphGridLine);
		}
		Hearth.Fill(b, new Rectangle(card.X, card.Y, card.Width, 2), GraphBorder);
		Hearth.Fill(b, new Rectangle(card.X, card.Bottom - 2, card.Width, 2), GraphBorder);
		Hearth.Fill(b, new Rectangle(card.X, card.Y, 2, card.Height), GraphBorder);
		Hearth.Fill(b, new Rectangle(card.Right - 2, card.Y, 2, card.Height), GraphBorder);
	}

	private int DrawLedgerCharts(SpriteBatch b, Hits hits, int x, int y, int w)
	{
		y = DrawRevenueProfitChart(b, hits, x, y, w) + 14;
		if (w >= 820)
		{
			int colW = (w - 14) / 2;
			int cardH = 264;
			DrawCategoryChart(b, new Rectangle(x, y, colW, cardH));
			DrawStockoutCard(b, new Rectangle(x + colW + 14, y, w - colW - 14, cardH));
			return y + cardH;
		}
		int ch = 260;
		DrawCategoryChart(b, new Rectangle(x, y, w, ch));
		y += ch + 14;
		DrawStockoutCard(b, new Rectangle(x, y, w, ch));
		return y + ch;
	}

	private int DrawRevenueProfitChart(SpriteBatch b, Hits hits, int x, int y, int w)
	{
		const int cardH = 278;
		Rectangle card = new Rectangle(x, y, w, cardH);
		DrawGraphCard(b, card);

		string title = Tr.Get("mart.chart.title", "经营账本走势");
		string lbl7 = Tr.Get("mart.chart.days7", "7 天");
		string lbl28 = Tr.Get("mart.chart.days28", "28 天");
		int w7 = (int)Hearth.Width(lbl7, 0.72f) + 22;
		int w28 = (int)Hearth.Width(lbl28, 0.72f) + 22;
		Rectangle r28 = new Rectangle(card.Right - 12 - w28, card.Y + 8, w28, 32);
		Rectangle r7 = new Rectangle(r28.X - 6 - w7, card.Y + 8, w7, 32);

		Hearth.InkBold(b, Hearth.Truncate(title, Math.Max(60, r7.X - card.X - 20), 0.85f), new Vector2(card.X + 14, card.Y + 12), GraphInk, 0.85f);
		DrawToggleChip(b, hits, r7, lbl7, _chartDays == 7, () => { _chartDays = 7; InvalidateCache(); });
		DrawToggleChip(b, hits, r28, lbl28, _chartDays == 28, () => { _chartDays = 28; InvalidateCache(); });

		// 图例行
		int lx = card.X + 14, ly = card.Y + 46;
		Hearth.Fill(b, new Rectangle(lx, ly + 7, 14, 14), LineRevenueColor);
		Hearth.Ink(b, _revLegendText, new Vector2(lx + 20, ly), GraphInk, 0.72f);
		int pxStart = lx + 24 + (int)Hearth.Width(_revLegendText, 0.72f) + 14;
		int profitLegendW = 20 + (int)Hearth.Width(_profitLegendText, 0.72f);
		if (pxStart + profitLegendW > card.Right - 14)
		{
			pxStart = lx;
			ly += 24;
		}
		Hearth.Fill(b, new Rectangle(pxStart, ly + 7, 14, 14), LineProfitColor);
		Hearth.Ink(b, _profitLegendText, new Vector2(pxStart + 20, ly), GraphInk, 0.72f);

		int plotTop = ly + 32;
		int leftMargin = Math.Clamp((int)Hearth.Width(_yMaxLabel, 0.68f) + 20, 64, Math.Max(64, card.Width - 120));
		Rectangle plot = new Rectangle(card.X + leftMargin, plotTop, Math.Max(80, card.Width - leftMargin - 20), card.Bottom - 36 - plotTop);

		// 参考横线与 Y 轴刻度
		Hearth.Fill(b, new Rectangle(plot.X, plot.Y, plot.Width, 1), GraphBorder * 0.28f);
		Hearth.Fill(b, new Rectangle(plot.X, plot.Center.Y, plot.Width, 1), GraphBorder * 0.22f);
		Hearth.Fill(b, new Rectangle(plot.X, plot.Bottom, plot.Width, 2), GraphBorder * 0.65f);
		Hearth.Fill(b, new Rectangle(plot.X, plot.Y, 2, plot.Height), GraphBorder * 0.65f);

		DrawRightAlignedInk(b, _yMaxLabel, plot.X - 8, plot.Y - 10, GraphInk);
		DrawRightAlignedInk(b, _yMidLabel, plot.X - 8, plot.Center.Y - 12, GraphInk * 0.8f);
		DrawRightAlignedInk(b, "0g", plot.X - 8, plot.Bottom - 16, GraphInk * 0.8f);

		int n = _revSeries.Length;
		if (n == 0 || (_totalRev == 0 && _totalProfit == 0))
		{
			string empty = Tr.Get("mart.chart.noSales", "最近还没有成交记录，开店卖几件货后就能看到走势。");
			Hearth.InkMiddle(b, Hearth.Truncate(empty, plot.Width - 16, 0.72f), plot, GraphInk * 0.65f, 0.72f);
			return card.Bottom;
		}

		DrawLineSeries(b, plot, _revSeries, _chartMax, LineRevenueColor, n <= 7 ? 5 : 4);
		DrawLineSeries(b, plot, _profitSeries, _chartMax, LineProfitColor, n <= 7 ? 5 : 4);

		// X 轴标签
		int labelY = plot.Bottom + 4;
		if (n <= 7)
		{
			int step = n <= 1 ? plot.Width : plot.Width / (n - 1);
			int skip = step < 96 ? 2 : 1;
			int lastLabelRight = int.MinValue;
			int lastPx = n <= 1 ? plot.Center.X : plot.X + plot.Width - 1;
			int lastW = (int)Hearth.Width(_dayLabels[n - 1], 0.65f);
			int lastDrawX = Math.Clamp(lastPx - lastW / 2, card.X + 8, card.Right - lastW - 8);
			for (int i = 0; i < n; i++)
			{
				if (i % skip != 0 && i != n - 1)
				{
					continue;
				}
				int px = n == 1 ? plot.Center.X : plot.X + (int)Math.Round(i * (plot.Width - 1) / (double)(n - 1));
				int lw = (int)Hearth.Width(_dayLabels[i], 0.65f);
				int drawX = Math.Clamp(px - lw / 2, card.X + 8, card.Right - lw - 8);
				if (i < n - 1 && (drawX < lastLabelRight + 8 || drawX + lw + 8 > lastDrawX))
				{
					continue;
				}
				Hearth.Ink(b, _dayLabels[i], new Vector2(drawX, labelY), GraphInk * 0.82f, 0.65f);
				lastLabelRight = drawX + lw;
			}
		}
		else
		{
			int lastLabelRight = int.MinValue;
			int lastPx = plot.X + plot.Width - 1;
			int lastW = (int)Hearth.Width(_dayLabels[n - 1], 0.65f);
			int lastDrawX = Math.Clamp(lastPx - lastW / 2, card.X + 8, card.Right - lastW - 8);
			for (int i = 0; i < n - 1; i += 7)
			{
				int px = plot.X + (int)Math.Round(i * (plot.Width - 1) / (double)(n - 1));
				int lw = (int)Hearth.Width(_dayLabels[i], 0.65f);
				int drawX = Math.Clamp(px - lw / 2, card.X + 8, card.Right - lw - 8);
				if (drawX < lastLabelRight + 8 || drawX + lw + 8 > lastDrawX)
				{
					continue;
				}
				Hearth.Ink(b, _dayLabels[i], new Vector2(drawX, labelY), GraphInk * 0.82f, 0.65f);
				lastLabelRight = drawX + lw;
			}
			DrawXLabelAt(b, card, plot, n - 1, n, _dayLabels[n - 1], labelY);
		}

		// 悬停点提示框
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		Rectangle hoverZone = new Rectangle(plot.X - 6, plot.Y - 10, plot.Width + 12, plot.Height + 20);
		if (_view.Contains(mx, my) && hoverZone.Contains(mx, my))
		{
			int hoverIdx = n <= 1 ? 0 : Math.Clamp((int)Math.Round((mx - plot.X) * (n - 1) / (double)Math.Max(1, plot.Width - 1)), 0, n - 1);
			int hx = n == 1 ? plot.Center.X : plot.X + (int)Math.Round(hoverIdx * (plot.Width - 1) / (double)(n - 1));
			Hearth.Fill(b, new Rectangle(hx, plot.Y, 1, plot.Height), GraphBorder * 0.45f);

			int revY = PlotY(plot, _revSeries[hoverIdx], _chartMax);
			int profY = PlotY(plot, _profitSeries[hoverIdx], _chartMax);
			DrawHighlightMarker(b, hx, revY, LineRevenueColor);
			DrawHighlightMarker(b, hx, profY, LineProfitColor);

			if (_lastHoverIdx != hoverIdx || _lastHoverDays != _chartDays)
			{
				_lastHoverIdx = hoverIdx;
				_lastHoverDays = _chartDays;
				_hoverTipText = Tr.Get(
					"mart.chart.hoverTip",
					"{{day}}：营收 {{rev}}g · 毛利 {{profit}}g",
					("day", _dayLabels[hoverIdx]),
					("rev", _revSeries[hoverIdx]),
					("profit", _profitSeries[hoverIdx]));
			}
			int tipW = (int)Hearth.Width(_hoverTipText, 0.72f) + 20;
			int tipH = Hearth.LineHeight(0.72f) + 12;
			int tipX = Math.Clamp(hx - tipW / 2, card.X + 8, card.Right - tipW - 8);
			int tipY = Math.Max(card.Y + 6, Math.Min(revY, profY) - tipH - 10);
			Rectangle tip = new Rectangle(tipX, tipY, tipW, tipH);
			Hearth.Fill(b, tip, Hearth.Slip);
			Hearth.Fill(b, new Rectangle(tip.X, tip.Y, tip.Width, 2), GraphBorder);
			Hearth.Fill(b, new Rectangle(tip.X, tip.Bottom - 2, tip.Width, 2), GraphBorder);
			Hearth.Fill(b, new Rectangle(tip.X, tip.Y, 2, tip.Height), GraphBorder);
			Hearth.Fill(b, new Rectangle(tip.Right - 2, tip.Y, 2, tip.Height), GraphBorder);
			Hearth.InkMiddle(b, _hoverTipText, tip, GraphInk, 0.72f);
		}

		return card.Bottom;
	}

	private void DrawToggleChip(SpriteBatch b, Hits hits, Rectangle r, string label, bool active, Action onClick)
	{
		bool hover = Hearth.Hover(r, _view);
		Color fill = active ? GraphBorder : hover ? Hearth.Honey : GraphPaperFill;
		Color ink = active ? GraphPaperFill : GraphInk;
		Hearth.Fill(b, r, fill);
		Hearth.Fill(b, new Rectangle(r.X, r.Y, r.Width, 2), GraphBorder);
		Hearth.Fill(b, new Rectangle(r.X, r.Bottom - 2, r.Width, 2), GraphBorder);
		Hearth.Fill(b, new Rectangle(r.X, r.Y, 2, r.Height), GraphBorder);
		Hearth.Fill(b, new Rectangle(r.Right - 2, r.Y, 2, r.Height), GraphBorder);
		Hearth.InkMiddle(b, label, r, ink, 0.72f);
		hits.Add(r, onClick, _view);
	}

	private static int PlotY(Rectangle plot, int value, int maxVal)
	{
		double ratio = Math.Clamp((double)value / Math.Max(1, maxVal), 0.0, 1.0);
		return plot.Bottom - (int)Math.Round(ratio * Math.Max(1, plot.Height - 6));
	}

	private static void DrawLineSeries(SpriteBatch b, Rectangle plot, int[] values, int maxVal, Color color, int markerSize)
	{
		int n = values.Length;
		if (n == 0)
		{
			return;
		}
		int half = markerSize / 2;
		for (int i = 1; i < n; i++)
		{
			float x0 = plot.X + (float)((i - 1) * (plot.Width - 1) / (double)(n - 1));
			float x1 = plot.X + (float)(i * (plot.Width - 1) / (double)(n - 1));
			float y0 = PlotY(plot, values[i - 1], maxVal);
			float y1 = PlotY(plot, values[i], maxVal);
			Hearth.Line(b, new Vector2(x0, y0), new Vector2(x1, y1), color, 2.5f);
		}
		for (int i = 0; i < n; i++)
		{
			int px = n == 1 ? plot.Center.X : plot.X + (int)Math.Round(i * (plot.Width - 1) / (double)(n - 1));
			int py = PlotY(plot, values[i], maxVal);
			Hearth.Fill(b, new Rectangle(px - half, py - half, markerSize, markerSize), color);
		}
	}

	private static void DrawHighlightMarker(SpriteBatch b, int x, int y, Color fill)
	{
		Hearth.Fill(b, new Rectangle(x - 5, y - 5, 10, 10), GraphBorder);
		Hearth.Fill(b, new Rectangle(x - 3, y - 3, 6, 6), fill);
	}

	private static void DrawRightAlignedInk(SpriteBatch b, string text, int rightX, int y, Color color)
	{
		int w = (int)Hearth.Width(text, 0.68f);
		Hearth.Ink(b, text, new Vector2(rightX - w, y), color, 0.68f);
	}

	private static void DrawXLabelAt(SpriteBatch b, Rectangle card, Rectangle plot, int idx, int n, string label, int y)
	{
		int px = n <= 1 ? plot.Center.X : plot.X + (int)Math.Round(idx * (plot.Width - 1) / (double)(n - 1));
		int lw = (int)Hearth.Width(label, 0.65f);
		int drawX = Math.Clamp(px - lw / 2, card.X + 8, card.Right - lw - 8);
		Hearth.Ink(b, label, new Vector2(drawX, y), GraphInk * 0.82f, 0.65f);
	}

	private void DrawCategoryChart(SpriteBatch b, Rectangle card)
	{
		DrawGraphCard(b, card);
		Hearth.InkBold(b, Hearth.Truncate(_catTitleText, card.Width - 28, 0.8f), new Vector2(card.X + 14, card.Y + 10), GraphInk, 0.8f);

		int labelW = Math.Clamp(card.Width / 4, 82, 128);
		int valW = 48;
		for (int i = 0; i < 6; i++)
		{
			int vw = (int)Hearth.Width(_catValueLabels[i], 0.68f);
			if (vw > valW)
			{
				valW = vw;
			}
		}
		int barX = card.X + 14 + labelW + 8;
		int barMaxW = Math.Max(36, card.Right - 14 - valW - 10 - barX);
		int rowY = card.Y + 48;
		int rowStep = 34;

		for (int i = 0; i < 6; i++)
		{
			Hearth.Ink(b, Hearth.Truncate(_catLabels[i], labelW, 0.74f), new Vector2(card.X + 14, rowY + 2), GraphInk, 0.74f);
			Rectangle track = new Rectangle(barX, rowY + 7, barMaxW, 18);
			Hearth.Fill(b, track, GraphGridLine * 0.65f);
			int fillW = _catTotals[i] <= 0 ? 0 : Math.Max(4, (int)Math.Round(_catTotals[i] * (double)barMaxW / Math.Max(1, _catMax)));
			if (fillW > 0)
			{
				Rectangle bar = new Rectangle(track.X, track.Y, fillW, track.Height);
				Hearth.Fill(b, bar, CategoryBarColors[i]);
				Hearth.Fill(b, new Rectangle(bar.X, bar.Y, bar.Width, 1), GraphBorder * 0.65f);
				Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 1, bar.Width, 1), GraphBorder * 0.65f);
				Hearth.Fill(b, new Rectangle(bar.X, bar.Y, 1, bar.Height), GraphBorder * 0.65f);
				Hearth.Fill(b, new Rectangle(bar.Right - 1, bar.Y, 1, bar.Height), GraphBorder * 0.65f);
			}
			DrawRightAlignedInk(b, _catValueLabels[i], card.Right - 14, rowY + 2, GraphInk);
			rowY += rowStep;
		}
	}

	private void DrawStockoutCard(SpriteBatch b, Rectangle card)
	{
		DrawGraphCard(b, card);
		string title = Tr.Get("mart.chart.stockoutTitle", "缺货损失 TOP");
		Hearth.InkBold(b, title, new Vector2(card.X + 14, card.Y + 10), GraphInk, 0.8f);
		Hearth.Ink(b, Hearth.Truncate(_stockoutSummaryText, card.Width - 28, 0.68f), new Vector2(card.X + 14, card.Y + 38), LossAccentColor, 0.68f);

		if (_stockoutTop.Count == 0)
		{
			string empty = Tr.Get("mart.chart.stockoutEmpty", "暂无缺货记录，货架供应充足。");
			Hearth.InkMiddle(b, Hearth.Truncate(empty, card.Width - 28, 0.74f), new Rectangle(card.X, card.Y + 64, card.Width, card.Height - 72), GraphInk * 0.65f, 0.74f);
			return;
		}

		int rowY = card.Y + 72;
		int rowStep = 36;
		for (int i = 0; i < _stockoutTop.Count; i++)
		{
			StockoutRowCache row = _stockoutTop[i];
			Rectangle rankBox = new Rectangle(card.X + 14, rowY + 3, 28, 24);
			Hearth.FillRounded(b, rankBox, i == 0 ? LossAccentColor : GraphBorder, 6);
			Hearth.InkMiddle(b, $"#{i + 1}", rankBox, GraphPaperFill, 0.65f);

			int rightW = (int)Hearth.Width(row.RightText, 0.7f);
			int nameX = rankBox.Right + 8;
			int nameRoom = Math.Max(50, card.Right - 14 - rightW - 10 - nameX);
			Hearth.Ink(b, Hearth.Truncate(row.Name, nameRoom, 0.74f), new Vector2(nameX, rowY + 2), GraphInk, 0.74f);
			Hearth.Ink(b, row.RightText, new Vector2(card.Right - 14 - rightW, rowY + 2), LossAccentColor, 0.7f);

			int miniW = Math.Max(40, card.Width - 28 - 36);
			int lostW = row.LostGold <= 0 ? 0 : Math.Max(6, (int)Math.Round(row.LostGold * (double)miniW / Math.Max(1, _stockoutMaxLost)));
			Hearth.Fill(b, new Rectangle(nameX, rowY + 29, miniW, 3), GraphGridLine);
			if (lostW > 0)
			{
				Hearth.Fill(b, new Rectangle(nameX, rowY + 29, lostW, 3), LossAccentColor * 0.8f);
			}
			rowY += rowStep;
		}
	}

	// ---------------- 季节主题大促日历卡片 ----------------

	private int DrawSeasonalPromoCard(SpriteBatch b, MartService m, int x, int y, int w)
	{
		EnsureCache(m);
		string heading = Tr.Get("mart.seasonal.title", "季节主题大促");
		string activeBadge = Tr.Get("mart.seasonal.activeBadge", "大促进行中");

		int innerW = w - 32;
		if (_seasonalWrapW != innerW)
		{
			_seasonalWrapW = innerW;
			_activeSeasonalWrapped.Clear();
			if (_hasActiveSeasonal)
			{
				_activeSeasonalWrapped.AddRange(Hearth.WrapLines(_activeSeasonalDetail, innerW, 0.74f));
			}
			for (int i = 0; i < _upcomingPromosCache.Count; i++)
			{
				_upcomingPromosCache[i].Wrapped.Clear();
				_upcomingPromosCache[i].Wrapped.AddRange(Hearth.WrapLines(_upcomingPromosCache[i].Line, innerW, 0.72f));
			}
			_noneSeasonalWrapped.Clear();
			if (!_hasActiveSeasonal && _upcomingPromosCache.Count == 0)
			{
				string noneText = Tr.Get("mart.seasonal.noneUpcoming", "未来 7 天暂无季节大促（每季第 8-14 天、22-28 天开启）。");
				_noneSeasonalWrapped.AddRange(Hearth.WrapLines(noneText, innerW, 0.72f));
			}
		}

		int upcomingLinesCount = 0;
		for (int i = 0; i < _upcomingPromosCache.Count; i++)
		{
			upcomingLinesCount += _upcomingPromosCache[i].Wrapped.Count;
		}

		int lhActive = Hearth.LineHeight(0.74f);
		int lhUp = Hearth.LineHeight(0.72f);
		int cardH = 52 + _activeSeasonalWrapped.Count * lhActive + (_hasActiveSeasonal && upcomingLinesCount > 0 ? 8 : 0) + upcomingLinesCount * lhUp + _noneSeasonalWrapped.Count * lhUp + 12;

		Rectangle card = new Rectangle(x, y, w, cardH);
		Hearth.CardSlip(b, card, highlight: _hasActiveSeasonal, fill: _hasActiveSeasonal ? Hearth.AmberPale : null);

		int cy = card.Y + 12;
		if (_hasActiveSeasonal)
		{
			int badgeW = Hearth.TagWidth(activeBadge, 0.68f);
			int headingMaxW = Math.Max(80, innerW - badgeW - 14);
			string shownHeading = Hearth.Truncate(heading, headingMaxW, 0.85f);
			Hearth.InkBold(b, shownHeading, new Vector2(card.X + 16, cy), Hearth.Quill, 0.85f);
			int badgeX = Math.Min(card.Right - 16 - badgeW, card.X + 28 + (int)Hearth.Width(shownHeading, 0.85f));
			Hearth.Tag(b, new Vector2(badgeX, cy - 2), activeBadge, Hearth.Amber, Hearth.Quill, 0.68f);
		}
		else
		{
			Hearth.InkBold(b, Hearth.Truncate(heading, innerW, 0.85f), new Vector2(card.X + 16, cy), Hearth.Quill, 0.85f);
		}
		cy += 38;

		for (int i = 0; i < _activeSeasonalWrapped.Count; i++)
		{
			Hearth.Ink(b, _activeSeasonalWrapped[i], new Vector2(card.X + 16, cy), Hearth.LeafDeep, 0.74f);
			cy += lhActive;
		}
		if (_hasActiveSeasonal && upcomingLinesCount > 0)
		{
			cy += 6;
		}
		for (int i = 0; i < _upcomingPromosCache.Count; i++)
		{
			List<string> lines = _upcomingPromosCache[i].Wrapped;
			for (int li = 0; li < lines.Count; li++)
			{
				Hearth.Ink(b, lines[li], new Vector2(card.X + 16, cy), Hearth.QuillSoft, 0.72f);
				cy += lhUp;
			}
		}
		for (int i = 0; i < _noneSeasonalWrapped.Count; i++)
		{
			Hearth.Ink(b, _noneSeasonalWrapped[i], new Vector2(card.X + 16, cy), Hearth.QuillPale, 0.72f);
			cy += lhUp;
		}
		return card.Bottom;
	}

	// ---------------- 熟客档案与三源每周心愿单页签 ----------------

	private int VipTab(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		EnsureCache(m);

		// 顶部说明与三源配比图例
		string note = Tr.Get("mart.vip.note", "常来光顾的村民会累计熟客等级（容忍溢价最高 +12%、预算最高 +20%）。每周心愿单由三源按比例生成：");
		y = Text(b, note, x, y, w, Hearth.QuillSoft, 0.74f) + 6;

		int lx = x;
		DrawSourceLegendPill(b, ref lx, ref y, x, w, Tr.Get("mart.vip.srcPersona", "个性 50%"), SrcPersonaFill, SrcPersonaInk);
		DrawSourceLegendPill(b, ref lx, ref y, x, w, Tr.Get("mart.vip.srcSeason", "时令 30%"), SrcSeasonFill, SrcSeasonInk);
		DrawSourceLegendPill(b, ref lx, ref y, x, w, Tr.Get("mart.vip.srcMemory", "记忆 20%"), SrcMemoryFill, SrcMemoryInk);
		y += Hearth.LineHeight(0.68f) + 18;

		// 等级筛选按钮
		int fx = x;
		DrawVipFilterChip(b, hits, ref fx, ref y, x, w, -1, Tr.Get("mart.vip.filter.all", "全部 ({{n}})", ("n", _vipCache.Count)));
		DrawVipFilterChip(b, hits, ref fx, ref y, x, w, (int)VipTier.Gold, VipTierLabel(VipTier.Gold));
		DrawVipFilterChip(b, hits, ref fx, ref y, x, w, (int)VipTier.Silver, VipTierLabel(VipTier.Silver));
		DrawVipFilterChip(b, hits, ref fx, ref y, x, w, (int)VipTier.Regular, VipTierLabel(VipTier.Regular));
		DrawVipFilterChip(b, hits, ref fx, ref y, x, w, (int)VipTier.Passerby, VipTierLabel(VipTier.Passerby));
		y += 46;

		if (_vipCountsSummary.Length > 0)
		{
			Hearth.Ink(b, Hearth.Truncate(_vipCountsSummary, w, 0.7f), new Vector2(x, y), Hearth.QuillPale, 0.7f);
			y += 28;
		}

		if (_vipCache.Count == 0)
		{
			return Text(b, Tr.Get("mart.vip.empty", "还没有熟客档案。开店营业后，来逛店的村民就会出现在这里。"), x, y + 6, w, Hearth.QuillPale, 0.78f);
		}

		string wishHeading = Tr.Get("mart.vip.wishlistLabel", "本周心愿：");
		string wishEmpty = Tr.Get("mart.vip.wishlistEmpty", "本周心愿单尚未生成。");
		int shown = 0;

		for (int i = 0; i < _vipCache.Count; i++)
		{
			VipRowCache row = _vipCache[i];
			if (_vipTierFilter >= 0 && (int)row.Tier != _vipTierFilter)
			{
				continue;
			}
			shown++;

			int innerLeft = x + 68;
			int innerW = Math.Max(140, x + w - 16 - innerLeft);
			int pillLines = EstimatePillRows(row.Wishlist, wishHeading, innerW);
			bool hasSubLine = row.PerksLine.Length > 0 || row.MissLine.Length > 0;
			int badgeW = Hearth.TagWidth(row.TierLabel, 0.7f);
			int nameMaxW = Math.Max(60, innerW - badgeW - 14);
			int nameEnd = innerLeft + (int)Math.Min(nameMaxW, Hearth.Width(row.DisplayName, 0.85f)) + 10;
			int statsW = (int)Hearth.Width(row.StatsLine, 0.72f);
			bool statsWrapped = nameEnd + badgeW + 14 + statsW > x + w - 14;
			int cardH = 54 + (statsWrapped ? 22 : 0) + (hasSubLine ? 24 : 0) + Math.Max(1, pillLines) * 34 + 14;

			Rectangle card = new Rectangle(x, y, w, cardH);
			Hearth.CardSlip(b, card);

			Kit.Avatar(b, new Rectangle(card.X + 12, card.Y + 12, 46, 46), Ctx, row.Npc);

			Hearth.InkBold(b, Hearth.Truncate(row.DisplayName, nameMaxW, 0.85f), new Vector2(innerLeft, card.Y + 12), Hearth.Quill, 0.85f);
			Hearth.Tag(b, new Vector2(nameEnd, card.Y + 10), row.TierLabel, row.BadgeFill, row.BadgeInk, 0.7f);

			int rowY = card.Y + 14;
			if (!statsWrapped)
			{
				Hearth.Ink(b, row.StatsLine, new Vector2(card.Right - 14 - statsW, rowY), Hearth.QuillSoft, 0.72f);
				rowY = card.Y + 44;
			}
			else
			{
				rowY = card.Y + 42;
				Hearth.Ink(b, Hearth.Truncate(row.StatsLine, innerW, 0.72f), new Vector2(innerLeft, rowY), Hearth.QuillSoft, 0.72f);
				rowY += 24;
			}

			if (hasSubLine)
			{
				int sx = innerLeft;
				if (row.PerksLine.Length > 0)
				{
					Hearth.Ink(b, row.PerksLine, new Vector2(sx, rowY), Hearth.LeafDeep, 0.68f);
					sx += (int)Hearth.Width(row.PerksLine, 0.68f) + 14;
				}
				if (row.MissLine.Length > 0)
				{
					Hearth.Ink(b, row.MissLine, new Vector2(sx, rowY), LossAccentColor, 0.68f);
				}
				rowY += 24;
			}

			// 三源每周心愿单胶囊
			if (row.Wishlist.Count == 0)
			{
				Hearth.Ink(b, wishEmpty, new Vector2(innerLeft, rowY + 4), Hearth.QuillPale, 0.7f);
			}
			else
			{
				int wx = innerLeft;
				Hearth.Ink(b, wishHeading, new Vector2(wx, rowY + 4), Hearth.QuillSoft, 0.7f);
				wx += (int)Hearth.Width(wishHeading, 0.7f) + 6;
				int maxRight = card.Right - 14;
				for (int wi = 0; wi < row.Wishlist.Count; wi++)
				{
					WishlistPillCache pill = row.Wishlist[wi];
					int pw = Hearth.TagWidth(pill.Text, 0.68f);
					if (wx > innerLeft && wx + pw > maxRight)
					{
						wx = innerLeft;
						rowY += 34;
					}
					Hearth.Tag(b, new Vector2(wx, rowY), pill.Text, pill.Fill, pill.Ink, 0.68f);
					wx += pw + 6;
				}
			}
			y = card.Bottom + 10;
		}

		if (shown == 0)
		{
			y = Text(b, Tr.Get("mart.vip.empty", "还没有熟客档案。开店营业后，来逛店的村民就会出现在这里。"), x, y + 6, w, Hearth.QuillPale, 0.76f);
		}
		return y;
	}

	private static void DrawSourceLegendPill(SpriteBatch b, ref int lx, ref int y, int startX, int w, string text, Color fill, Color ink)
	{
		int pw = Hearth.TagWidth(text, 0.68f);
		if (lx > startX && lx + pw > startX + w)
		{
			lx = startX;
			y += 34;
		}
		Hearth.Tag(b, new Vector2(lx, y), text, fill, ink, 0.68f);
		lx += pw + 8;
	}

	private void DrawVipFilterChip(SpriteBatch b, Hits hits, ref int fx, ref int y, int startX, int w, int filterVal, string label)
	{
		int bw = Math.Min(w, (int)Hearth.Width(label, 0.74f) + 28);
		if (fx > startX && fx + bw > startX + w)
		{
			fx = startX;
			y += 44;
		}
		Rectangle r = new Rectangle(fx, y, bw, 36);
		Hearth.PaperTab(b, r, Hearth.Truncate(label, bw - 12, 0.74f), _vipTierFilter == filterVal, Hearth.Hover(r, _view), 0.74f);
		hits.Add(r, () => _vipTierFilter = filterVal, _view);
		fx = r.Right + 6;
	}

	private static int EstimatePillRows(List<WishlistPillCache> pills, string prefix, int availW)
	{
		if (pills.Count == 0)
		{
			return 1;
		}
		int rows = 1;
		int cx = (int)Hearth.Width(prefix, 0.7f) + 6;
		for (int i = 0; i < pills.Count; i++)
		{
			int pw = Hearth.TagWidth(pills[i].Text, 0.68f);
			if (cx > 0 && cx + pw > availW)
			{
				rows++;
				cx = 0;
			}
			cx += pw + 6;
		}
		return rows;
	}
}
