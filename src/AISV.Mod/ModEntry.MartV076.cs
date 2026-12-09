using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AISV.Core.Dialogue;
using AISV.Core.Social;
using AISV.Core.Store;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Mod;

/// <summary>v0.7.6 农夫小超市经营深度接线：标签规则热重载、装潢与气泡渲染、记忆心愿单、热卖判定与调试命令。</summary>
public sealed partial class ModEntry
{
	private const string TagRulesAssetFile = "supermarket_tag_rules.json";

	private static readonly (string Group, string[] Keywords)[] MemoryGroupKeywords =
	{
		(Goods.Vegetable, new[] { "蔬菜", "青菜", "防风草", "土豆", "番茄", "南瓜", "玉米", "菜", "vegetable", "parsnip", "potato", "pumpkin", "tomato" }),
		(Goods.Fruit, new[] { "水果", "草莓", "蓝莓", "蔓越莓", "甜瓜", "苹果", "葡萄", "桃", "果", "fruit", "strawberry", "blueberry", "melon", "apple" }),
		(Goods.Flower, new[] { "鲜花", "郁金香", "玫瑰", "向日葵", "番红花", "花", "flower", "tulip", "rose", "sunflower", "poppy" }),
		(Goods.Fish, new[] { "海鲜", "钓鱼", "鲑鱼", "鳟鱼", "鲶鱼", "金枪鱼", "鱼", "fish", "salmon", "trout", "catfish", "tuna" }),
		(Goods.Animal, new[] { "牛奶", "羊奶", "蛋奶", "松露", "羊毛", "鸡蛋", "蛋", "奶", "milk", "egg", "truffle", "wool", "dairy" }),
		(Goods.Artisan, new[] { "果酒", "奶酪", "蜂蜜", "果酱", "蛋黄酱", "啤酒", "咖啡", "腌菜", "酒", "wine", "cheese", "honey", "jelly", "jam", "pickles", "artisan" }),
		(Goods.Food, new[] { "料理", "做饭", "蛋糕", "披萨", "甜点", "面包", "浓汤", "熟食", "salad", "pizza", "cake", "pie", "soup", "bread", "cooking" }),
		(Goods.Forage, new[] { "野货", "蘑菇", "黑莓", "野山葵", "蒲公英", "采集", "forage", "mushroom", "blackberry", "leek", "hazelnut" }),
		(Goods.Mineral, new[] { "矿石", "宝石", "水晶", "紫水晶", "钻石", "祖母绿", "石英", "mineral", "gem", "amethyst", "diamond", "quartz", "ruby" }),
		(Goods.Artifact, new[] { "文物", "古物", "化石", "古董", "博物馆", "artifact", "fossil", "relic", "bone" })
	};

	private static readonly (string ItemId, string FallbackName, int UnitPrice, int MarketPrice)[] SeedSaleTemplates =
	{
		("(O)24", "防风草", 70, 70),
		("(O)400", "草莓", 260, 240),
		("(O)591", "郁金香", 70, 60),
		("(O)145", "太阳鱼", 70, 60),
		("(O)184", "牛奶", 260, 250),
		("(O)424", "奶酪", 480, 460),
		("(O)206", "披萨", 620, 600),
		("(O)348", "果酒", 750, 700)
	};

	private static readonly string[] SeedBuyers =
	{
		"Haley", "Abigail", "Linus", "Penny", "Robin", "Emily", "Gus", "Leah"
	};

	private static readonly string[] CrowdCandidates =
	{
		"Haley", "Abigail", "Linus", "Penny", "Emily", "Robin", "Leah", "Maru", "Harvey", "Elliott"
	};

	private static readonly HashSet<string> FarAwayCrowdNpcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"Dwarf", "Krobus", "Sandy", "Leo", "Wizard", "Bouncer", "Gunther", "Marlon", "Henchman", "Mister Qi", "Birdie", "Fizz", "Gil"
	};

	private ConversationLog? _talkLog;

	private int _hotMarketDay = -1;
	private MarketDay? _hotMarketCache;

	private void InitMartV076(IModHelper helper, ConversationLog talkLog)
	{
		_talkLog = talkLog;
		ReloadMartTagRules();

		_mart.MemoryWishlistSource = ExtractMemoryWishlistGroups;
		MartShelves.IsHotGroupHook = IsMartHotGroup;

		helper.Events.Display.RenderedWorld += OnMartRenderedWorld;
		helper.Events.Display.RenderedHud += OnMartRenderedHud;
		helper.Events.Content.AssetsInvalidated += OnMartAssetsInvalidated;

		helper.ConsoleCommands.Add(
			"aisv_v076_seed",
			"在内存中填充 v0.7.6 农夫小超市经营深度全功能测试数据。\n用法：aisv_v076_seed [star 1-5]",
			(_, args) => SeedV076MartCommand(args));
		helper.ConsoleCommands.Add(
			"aisv_v076_crowd",
			"在农夫小超市内立即生成顾客队列与多态气泡（浏览 / 缺货 / 4人排队沙漏）。\n用法：aisv_v076_crowd",
			(_, _) => CrowdV076MartCommand());
	}

	private void ReloadMartTagRules()
	{
		string path = Path.Combine(Helper.DirectoryPath, "assets", "store", TagRulesAssetFile);
		if (ItemTagClassifier.Default.TryLoadFromFile(path, out string? error))
		{
			_log.Debug($"已加载小超市商品标签规则：{path}");
		}
		else
		{
			_log.Warn($"小超市商品标签规则加载失败（保留当前规则）：{error}");
		}
	}

	private void OnMartAssetsInvalidated(object? sender, AssetsInvalidatedEventArgs e)
	{
		foreach (IAssetName name in e.NamesWithoutLocale)
		{
			if (name.Name.Contains("supermarket_tag_rules", StringComparison.OrdinalIgnoreCase))
			{
				ReloadMartTagRules();
				if (Context.IsWorldReady && Game1.currentLocation is GameLocation loc && !loc.IsOutdoors && MartService.IsShop(loc))
				{
					MartShelves.RefreshDisplay(loc);
				}
				break;
			}
		}
	}

	private void OnMartRenderedWorld(object? sender, RenderedWorldEventArgs e)
	{
		if (!Context.IsWorldReady || !_config.FarmerMart || _saveData.Current == null || _mart == null || Game1.eventUp)
		{
			return;
		}
		GameLocation? loc = Game1.currentLocation;
		if (loc == null || loc.IsOutdoors || !MartService.IsShop(loc))
		{
			return;
		}

		double timeSeconds = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		int stars = _mart.StarLevel;
		MartDecorRenderer.DrawShopDecor(e.SpriteBatch, loc, stars, timeSeconds);

		IReadOnlyList<CustomerVisualSnapshot> visuals = _mart.CustomerVisuals;
		for (int i = 0; i < visuals.Count; i++)
		{
			CustomerVisualSnapshot v = visuals[i];
			if (!v.IsStockout && (v.MicroEmote != BargainMicroEmote.None || v.IsGourmetCritic || v.IsBargainReady))
			{
				continue;
			}
			MartDecorRenderer.DrawCustomerBubble(
				e.SpriteBatch,
				v.WorldPixelPos,
				v.WantGroup,
				v.IsStockout,
				v.StockoutTicksLeft,
				v.ShowQueueHourglass,
				timeSeconds);
		}
	}

	private void OnMartRenderedHud(object? sender, RenderedHudEventArgs e)
	{
		if (!Context.IsWorldReady || !_config.FarmerMart || _saveData.Current == null || _mart == null
			|| _config.ImmersionMode || !Game1.displayHUD
			|| Game1.activeClickableMenu != null || Game1.eventUp)
		{
			return;
		}
		GameLocation? loc = Game1.currentLocation;
		if (loc == null || loc.IsOutdoors || !MartService.IsShop(loc))
		{
			return;
		}

		MartShelfVisuals.DrawHoverTooltip(e.SpriteBatch, loc, _mart.StarLevel);
	}

	private IReadOnlyList<string> ExtractMemoryWishlistGroups(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc) || !Context.IsWorldReady || _saveData.Current == null || _social == null)
		{
			return Array.Empty<string>();
		}

		List<string> snippets = new List<string>();
		foreach (EventLedgerEntry entry in _social.Ledger.RecentForNpc(npc).Take(10))
		{
			if (!string.IsNullOrWhiteSpace(entry.Summary))
			{
				snippets.Add(entry.Summary);
			}
		}

		EmotionalProfile? profile = _social.Feelings.Find(npc);
		if (profile?.Recollections != null)
		{
			for (int i = 0; i < profile.Recollections.Count && i < 5; i++)
			{
				if (!string.IsNullOrWhiteSpace(profile.Recollections[i]))
				{
					snippets.Add(profile.Recollections[i]);
				}
			}
		}

		if (_talkLog != null)
		{
			foreach (ConversationEntry turn in _talkLog.Recent(npc, 6))
			{
				if (!string.IsNullOrWhiteSpace(turn.FarmerReply))
				{
					snippets.Add(turn.FarmerReply);
				}
				if (!string.IsNullOrWhiteSpace(turn.Comeback))
				{
					snippets.Add(turn.Comeback);
				}
				if (!string.IsNullOrWhiteSpace(turn.Opener))
				{
					snippets.Add(turn.Opener);
				}
			}
		}

		if (snippets.Count == 0)
		{
			return Array.Empty<string>();
		}

		List<string> result = new List<string>();
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string text in snippets)
		{
			foreach ((string group, string[] keywords) in MemoryGroupKeywords)
			{
				if (seen.Contains(group))
				{
					continue;
				}
				for (int k = 0; k < keywords.Length; k++)
				{
					if (text.Contains(keywords[k], StringComparison.OrdinalIgnoreCase))
					{
						seen.Add(group);
						result.Add(group);
						break;
					}
				}
			}
		}
		return result;
	}

	private bool IsMartHotGroup(string group)
	{
		if (string.IsNullOrWhiteSpace(group) || !Context.IsWorldReady)
		{
			return false;
		}

		int today = Game1.Date.TotalDays;
		if (_hotMarketDay != today || _hotMarketCache == null)
		{
			_hotMarketDay = today;
			_hotMarketCache = Market.For(today, Game1.seasonIndex, Game1.isRaining);
		}

		if (string.Equals(_hotMarketCache.Hot, group, StringComparison.OrdinalIgnoreCase)
			|| _hotMarketCache.Of(group) >= 1.15)
		{
			return true;
		}

		if (SeasonalPromoRules.DemandBoost(Game1.currentSeason ?? "spring", Game1.dayOfMonth, group) > 1.0)
		{
			return true;
		}

		if (_mart != null)
		{
			foreach (Promotion promo in _mart.ActivePromotions)
			{
				if (promo.Kind == Promotion.Poster && string.Equals(promo.Target, group, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
		}

		return false;
	}

	private GameLocation? EnsureMartShopForTest()
	{
		foreach (Building b in MartService.Buildings())
		{
			if (b.isUnderConstruction())
			{
				b.daysOfConstructionLeft.Value = 0;
				b.FinishConstruction();
			}
		}

		GameLocation? shop = MartService.Shops().FirstOrDefault();
		if (shop != null)
		{
			return shop;
		}

		_mart.DebugBuild(58, 20);
		shop = MartService.Shops().FirstOrDefault();
		if (shop != null)
		{
			return shop;
		}

		for (int y = 12; y <= 46 && shop == null; y += 3)
		{
			for (int x = 14; x <= 70 && shop == null; x += 4)
			{
				_mart.DebugBuild(x, y);
				shop = MartService.Shops().FirstOrDefault();
			}
		}
		return shop;
	}

	private void SeedV076MartCommand(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _mart == null || _social == null)
		{
			_log.Info("先进存档。");
			return;
		}

		int star = args.Length > 0 && int.TryParse(args[0], out int parsedStar) ? Math.Clamp(parsedStar, 1, 5) : 5;
		GameLocation? shop = EnsureMartShopForTest();
		if (shop == null || _mart.State is not MartState s)
		{
			_log.Warn("[v076_seed] 未能在农场创建农夫小超市。");
			return;
		}

		int today = Game1.Date.TotalDays;
		MartState.Tidy(s);
		s.ClosedUntil = -1;
		s.ArrestPending = false;
		s.DecorStarOverride = star;
		s.Reputation = Math.Max(s.Reputation, 64);
		s.Xp = Math.Max(s.Xp, 6400);

		if (!s.Promotions.Any(p => p.Kind == Promotion.Poster && p.Target == Goods.Fruit && p.Until >= today))
		{
			s.Promotions.Add(new Promotion { Kind = Promotion.Poster, Target = Goods.Fruit, From = today, Until = today + 6 });
		}
		if (!s.Promotions.Any(p => p.Kind == Promotion.Window && p.Until >= today))
		{
			s.Promotions.Add(new Promotion { Kind = Promotion.Window, Target = "(O)400", From = today, Until = today + 30 });
		}

		SeedV076Sales(today);
		SeedV076Stockouts(s, today);
		SeedV076Vips(s, today);
		SeedV076Staff(s, today);
		SeedV076PierreWar(s);
		SeedV076Reviews(s, today);
		SeedV076Shelves(shop, today);

		_saveData.Current.MarkDirty(MartState.Path);
		MartShelves.RefreshDisplay(shop);

		PierreWarOutcome war = _mart.GetPierreStatus();
		_log.Info($"[v076_seed] 已填充 v0.7.6 验收数据：星级={_mart.StarLevel}★(覆盖={star})，成交={_mart.Sales.All.Count}笔，缺货={s.Stockouts.Count}条，VIP={s.Vips.Count}人，店员={s.Clerks.Count}人，日志={s.StaffLogs.Count}条，皮埃尔信任={s.PierreTrust}/敌意={s.PierreHostility}({war.Ending})。");
	}

	private void SeedV076Sales(int today)
	{
		for (int d = 27; d >= 0; d--)
		{
			int saleDay = today - d;
			(string idA, string nameA, int priceA, int marketA) = SeedSaleTemplates[(d * 2) % SeedSaleTemplates.Length];
			(string idB, string nameB, int priceB, int marketB) = SeedSaleTemplates[(d * 2 + 3) % SeedSaleTemplates.Length];

			_mart.Sales.Record(new StoreSale
			{
				Source = StoreSale.Ours,
				TxId = $"v076-seed-{d}-a",
				Buyer = SeedBuyers[d % SeedBuyers.Length],
				ItemId = idA,
				ItemName = ItemDisplayName(idA, nameA),
				Qty = 1 + (d % 3),
				Quality = d % 3 == 0 ? 2 : 0,
				UnitPrice = priceA,
				MarketPrice = marketA,
				Day = saleDay,
				Time = 1030 + (d % 4) * 100
			});

			_mart.Sales.Record(new StoreSale
			{
				Source = StoreSale.Ours,
				TxId = $"v076-seed-{d}-b",
				Buyer = SeedBuyers[(d + 3) % SeedBuyers.Length],
				ItemId = idB,
				ItemName = ItemDisplayName(idB, nameB),
				Qty = 1 + ((d + 1) % 2),
				Quality = d % 4 == 0 ? 1 : 0,
				UnitPrice = priceB,
				MarketPrice = marketB,
				Day = saleDay,
				Time = 1400 + (d % 3) * 100
			});
		}
	}

	private static void SeedV076Stockouts(MartState s, int today)
	{
		void AddStockout(string itemId, string fallback, string group, int count, int lostGold, int day)
		{
			if (s.Stockouts.Any(r => r.Group.Equals(group, StringComparison.OrdinalIgnoreCase) && r.ItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase)))
			{
				return;
			}
			s.Stockouts.Add(new StockoutRecord
			{
				ItemId = itemId,
				ItemName = ItemDisplayName(itemId, fallback),
				Group = group,
				Count = count,
				LostGold = lostGold,
				LastDay = day
			});
		}

		AddStockout("(O)400", "草莓", Goods.Fruit, 5, 720, today);
		AddStockout("(O)424", "奶酪", Goods.Artisan, 3, 540, today - 1);
		AddStockout("(O)145", "太阳鱼", Goods.Fish, 2, 240, today - 2);
	}

	private void SeedV076Vips(MartState s, int today)
	{
		int week = today / 7;

		void UpsertVip(string npc, int visits, int spent, int buys, int lastDay, params (string Group, string Source)[] wishlist)
		{
			s.Vips[npc] = new VipProfile
			{
				Npc = npc,
				Visits = visits,
				TotalSpent = spent,
				ConsecutiveBuys = buys,
				ConsecutiveMisses = 0,
				LastVisitDay = lastDay,
				ListWeek = week,
				Wishlist = wishlist.Select(w => new WishlistGroup { Group = w.Group, Source = w.Source }).ToList()
			};
		}

		UpsertVip(
			"Haley", 18, 9400, 4, today,
			(Goods.Flower, MartVipRules.SourcePersona),
			(Goods.Fruit, MartVipRules.SourceSeason),
			(Goods.Artisan, MartVipRules.SourceMemory));

		UpsertVip(
			"Abigail", 10, 3400, 2, today - 1,
			(Goods.Mineral, MartVipRules.SourcePersona),
			(Goods.Food, MartVipRules.SourceSeason),
			(Goods.Flower, MartVipRules.SourceMemory));

		UpsertVip(
			"Linus", 4, 620, 1, today - 2,
			(Goods.Forage, MartVipRules.SourcePersona),
			(Goods.Fish, MartVipRules.SourceSeason),
			(Goods.Vegetable, MartVipRules.SourceMemory));

		if (_social.Ledger.RecentForNpc("Haley").Count == 0)
		{
			_social.Ledger.Record("talk", "和海莉聊起最近特别想吃草莓水果沙拉和果酒", new[] { "Haley" }, null, GameState.Today, 0.6f);
		}
	}

	private static void SeedV076Staff(MartState s, int today)
	{
		s.Clerks.RemoveAll(c => c.Npc.Equals("Sam", StringComparison.OrdinalIgnoreCase) || c.Npc.Equals("Shane", StringComparison.OrdinalIgnoreCase));
		while (s.Clerks.Count > Math.Max(0, Staff.MaxStaff - 2))
		{
			s.Clerks.RemoveAt(0);
		}

		s.Clerks.Add(new Clerk
		{
			Npc = "Sam",
			Role = Staff.Stocker,
			Wage = 120,
			HiredDay = today - 5,
			Until = today + 21,
			CashierXp = 55,
			StockerXp = 240,
			ServiceXp = 125,
			SecurityXp = 65,
			LastEventDay = today
		});

		s.Clerks.Add(new Clerk
		{
			Npc = "Shane",
			Role = Staff.Greeter,
			Wage = 110,
			HiredDay = today - 4,
			Until = today + 21,
			CashierXp = 45,
			StockerXp = 70,
			ServiceXp = 235,
			SecurityXp = 135,
			LastEventDay = today
		});

		void AddLogIfMissing(string npc, string role, int dayOffset)
		{
			int logDay = today - dayOffset;
			if (s.StaffLogs.Any(l => l.Npc.Equals(npc, StringComparison.OrdinalIgnoreCase) && l.Day == logDay))
			{
				return;
			}
			StaffEvent ev = StaffGrowthRules.RollWorkplaceEvent(npc, role, logDay, Game1.uniqueIDForThisGame);
			s.StaffLogs.Add(new StaffEventLog
			{
				Day = logDay,
				Npc = npc,
				Role = role,
				Text = ev.Line
			});
		}

		AddLogIfMissing("Sam", Staff.Stocker, 0);
		AddLogIfMissing("Shane", Staff.Greeter, 1);
	}

	private void SeedV076PierreWar(MartState s)
	{
		s.PierreTrust = 68;
		s.PierreHostility = 24;
		s.BoycottUntil = -1;
		if (!s.Rivals.TryGetValue(Competition.Pierre, out RivalState? pierre))
		{
			pierre = new RivalState();
			s.Rivals[Competition.Pierre] = pierre;
		}
		pierre.Health = Competition.Tight;
		pierre.Partner = false;
		s.PierreEnding = _mart.GetPierreStatus().Ending;
	}

	private static void SeedV076Reviews(MartState s, int today)
	{
		if (s.Reviews.Count >= 4)
		{
			return;
		}
		s.Reviews.Add(new Review { Day = today, Time = 1100, Npc = "Haley", Stars = 5, Reason = "fresh", Text = "草莓和果酒都新鲜得很，店里灯串也好看。", Items = "草莓、果酒" });
		s.Reviews.Add(new Review { Day = today - 1, Time = 1330, Npc = "Abigail", Stars = 5, Reason = "cozy", Text = "橱窗和木柜布置得很舒服，下次还来逛。", Items = "披萨" });
		s.Reviews.Add(new Review { Day = today - 1, Time = 1520, Npc = "Linus", Stars = 4, Reason = "cheap", Text = "价格实在，山野货也很干净。", Items = "防风草" });
		s.Reviews.Add(new Review { Day = today - 2, Time = 1600, Npc = "Penny", Stars = 5, Reason = "friendly", Text = "店员很热情，结账也很利索。", Items = "牛奶、奶酪" });
	}

	private static void SeedV076Shelves(GameLocation shop, int today)
	{
		List<Furniture> shelves = MartService.Shelves(shop).ToList();
		Furniture? cold = shelves.FirstOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Cold.Id);
		Furniture? bin = shelves.LastOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Bin.Id);
		Furniture? cabinet = shelves.LastOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Cabinet.Id);
		Furniture? regular = shelves.FirstOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Shelf.Id);
		Furniture? secondRegular = shelves.Where(f => MartShelves.Kind(f)?.Id == ShelfKinds.Shelf.Id).Skip(1).FirstOrDefault() ?? regular;

		static void PlaceItem(Furniture? shelf, string itemId, int qty, int stockedDay, bool locked = false)
		{
			if (shelf == null || ItemRegistry.Create(itemId, qty, allowNull: true) is not SObject obj)
			{
				return;
			}
			obj.modData[MartShelves.StockedKey] = stockedDay.ToString();
			Inventory slots = MartShelves.Slots(shelf);
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is SObject existing && existing.QualifiedItemId == obj.QualifiedItemId)
				{
					existing.modData[MartShelves.StockedKey] = stockedDay.ToString();
					if (locked)
					{
						MartShelves.SetLocked(existing, true);
					}
					return;
				}
			}
			int added = MartShelves.Add(shelf, obj, qty, Origins.Farm);
			if (added > 0 && locked)
			{
				for (int i = 0; i < slots.Count; i++)
				{
					if (slots[i] is SObject placed && placed.QualifiedItemId == obj.QualifiedItemId)
					{
						MartShelves.SetLocked(placed, true);
						break;
					}
				}
			}
		}

		// 冷柜：冷藏牛奶与奶酪（触发冷鲜雪花标）
		PlaceItem(cold ?? regular, "(O)184", 6, today);
		PlaceItem(cold ?? regular, "(O)424", 4, today);

		// 促销桶：热卖/季节大促草莓（触发热卖金星）；若槽 0 已有未锁定占位品（如 DebugBuild 放的土豆），先替换以确保草莓上架。
		if (bin != null)
		{
			Inventory binSlots = MartShelves.Slots(bin);
			if (binSlots.Count > 0 && binSlots[0] is SObject existingBinItem
				&& existingBinItem.QualifiedItemId != "(O)400"
				&& !MartShelves.IsLocked(existingBinItem)
				&& !bin.modData.ContainsKey($"{MartService.ShelfLockKey}.0"))
			{
				binSlots[0] = null;
			}
		}
		PlaceItem(bin ?? regular, "(O)400", 10, today);

		// 白货架：当日新鲜蔬菜 + 临期（stage >= 2）四季豆（触发临期琥珀微标）
		PlaceItem(regular, "(O)24", 8, today);
		PlaceItem(secondRegular, "(O)188", 4, today - 4);

		// 木柜：锁定防误卖五彩碎片（触发锁定金挂锁与保护徽章）
		PlaceItem(cabinet ?? regular, "(O)74", 1, today, locked: true);

		// 库房补货测试库存
		Inventory stockroom = MartShelves.Stockroom();
		if (stockroom.Count(i => i != null) < 3)
		{
			if (ItemRegistry.Create("(O)190", 6, allowNull: true) is SObject cauli)
			{
				MartShelves.Tag(cauli, Origins.Farm);
				stockroom.Add(cauli);
			}
			if (ItemRegistry.Create("(O)176", 6, allowNull: true) is SObject egg)
			{
				MartShelves.Tag(egg, Origins.Farm);
				stockroom.Add(egg);
			}
			if (ItemRegistry.Create("(O)145", 4, allowNull: true) is SObject fish)
			{
				MartShelves.Tag(fish, Origins.Farm);
				stockroom.Add(fish);
			}
		}
	}

	private static string ItemDisplayName(string itemId, string fallback)
		=> ItemRegistry.GetData(itemId)?.DisplayName is { Length: > 0 } name ? name : fallback;

	private void CrowdV076MartCommand()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _mart == null)
		{
			_log.Info("先进存档。");
			return;
		}

		GameLocation? shop = EnsureMartShopForTest();
		if (shop == null)
		{
			_log.Warn("[v076_crowd] 找不到或无法创建农夫小超市。");
			return;
		}

		List<Furniture> shelves = MartService.Shelves(shop).ToList();
		if (shelves.Count == 0)
		{
			_log.Warn("[v076_crowd] 农夫小超市内没有货架。");
			return;
		}

		if (_mart.State is MartState st)
		{
			st.ClosedUntil = -1;
		}
		if (!_mart.IsOpen(Game1.timeOfDay))
		{
			Game1.timeOfDay = Math.Clamp(_mart.OpenAt + 100, 600, 2400);
		}

		_mart.CleanupVisits();

		Type martType = typeof(MartService);
		const BindingFlags PrivateInst = BindingFlags.Instance | BindingFlags.NonPublic;
		const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
		MethodInfo? startVisit = martType.GetMethod("StartVisit", PrivateInst);
		MethodInfo? joinQueue = martType.GetMethod("JoinQueue", PrivateInst);
		MethodInfo? walk = martType.GetMethod("Walk", PrivateStatic);
		MethodInfo? refreshSnapshots = martType.GetMethod("RefreshVisualSnapshots", PrivateInst);
		FieldInfo? visitsField = martType.GetField("_visits", PrivateInst);

		if (startVisit == null || joinQueue == null || walk == null || refreshSnapshots == null || visitsField == null
			|| visitsField.GetValue(_mart) is not IList visitsList)
		{
			_log.Warn("[v076_crowd] MartService 内部访客结构不可用。");
			return;
		}

		Type? visitType = martType.GetNestedType("Visit", PrivateInst);
		Type? stageType = martType.GetNestedType("Stage", PrivateInst);
		if (visitType == null || stageType == null)
		{
			_log.Warn("[v076_crowd] 未找到 MartService 访客状态类型。");
			return;
		}

		object stageBrowse = Enum.Parse(stageType, "Browse");
		object stageWaiting = Enum.Parse(stageType, "Waiting");
		object stageLeave = Enum.Parse(stageType, "Leave");

		FieldInfo? fClone = visitType.GetField("Clone");
		FieldInfo? fLines = visitType.GetField("Lines");
		FieldInfo? fStage = visitType.GetField("Stage");
		FieldInfo? fArrived = visitType.GetField("Arrived");
		FieldInfo? fWait = visitType.GetField("Wait");
		FieldInfo? fQueued = visitType.GetField("Queued");
		FieldInfo? fServing = visitType.GetField("Serving");
		FieldInfo? fSpot = visitType.GetField("Spot");
		FieldInfo? fWantGroup = visitType.GetField("WantGroup");
		FieldInfo? fIsStockout = visitType.GetField("IsStockout");
		FieldInfo? fStockoutTicks = visitType.GetField("StockoutTicksLeft");

		List<NPC> pool = new List<NPC>(24);
		foreach (string name in CrowdCandidates)
		{
			if (Game1.getCharacterFromName(name) is NPC npc && !npc.IsInvisible && !NpcBusy.Is(npc.Name))
			{
				pool.Add(npc);
			}
		}
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc.CanSocialize && !npc.IsInvisible && !Kids.IsChild(npc) && _npcs.IsEnabled(npc)
				&& npc.Name != "Pierre" && npc.Name != "Morris" && !FarAwayCrowdNpcs.Contains(npc.Name)
				&& !NpcBusy.Is(npc.Name) && !pool.Contains(npc))
			{
				pool.Add(npc);
			}
		}

		int spawned = 0;
		for (int i = 0; i < pool.Count && visitsList.Count < 6; i++)
		{
			if (startVisit.Invoke(_mart, new object[] { pool[i], shop }) is true)
			{
				spawned++;
			}
		}

		if (visitsList.Count == 0)
		{
			_log.Warn("[v076_crowd] 未能生成任何进店顾客。");
			return;
		}

		int queuedCount = 0;
		int browsingCount = 0;
		int stockoutCount = 0;
		int targetQueued = Math.Min(4, Math.Max(1, visitsList.Count - 2));

		for (int i = 0; i < visitsList.Count; i++)
		{
			object? v = visitsList[i];
			if (v == null || fClone?.GetValue(v) is not NPC clone)
			{
				continue;
			}

			if (queuedCount < targetQueued)
			{
				if (fLines?.GetValue(v) is List<Line> lines && lines.Count == 0
					&& ItemRegistry.Create("(O)24", 1, allowNull: true) is SObject fallbackItem)
				{
					lines.Add(new Line
					{
						Shelf = shelves[0],
						Item = fallbackItem,
						Price = MartService.BasePrice(fallbackItem),
						Stage = Freshness.Fresh
					});
				}
				joinQueue.Invoke(_mart, new[] { v });
				Point spot = fSpot?.GetValue(v) is Point p && p != Point.Zero
					? p
					: MartInterior.Queue[Math.Min(queuedCount, MartInterior.Queue.Length - 1)];
				clone.controller = null;
				clone.setTileLocation(spot.ToVector2());
				clone.faceDirection(0);
				ClearCrowdNpcSpeechAndEmote(clone);
				fArrived?.SetValue(v, true);
				fStage?.SetValue(v, stageWaiting);
				fQueued?.SetValue(v, 65);
				fServing?.SetValue(v, false);
				fIsStockout?.SetValue(v, false);
				fStockoutTicks?.SetValue(v, 0);
				fWantGroup?.SetValue(v, "");
				queuedCount++;
			}
			else if (browsingCount == 0)
			{
				Furniture browseShelf = shelves.FirstOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Cold.Id) ?? shelves[0];
				Rectangle box = browseShelf.GetBoundingBox();
				Point front = new Point(box.Center.X / 64, box.Bottom / 64);
				clone.controller = null;
				clone.setTileLocation(front.ToVector2());
				clone.faceDirection(0);
				ClearCrowdNpcSpeechAndEmote(clone);
				fArrived?.SetValue(v, true);
				fStage?.SetValue(v, stageBrowse);
				fWait?.SetValue(v, 600);
				fIsStockout?.SetValue(v, false);
				fStockoutTicks?.SetValue(v, 0);
				string wantGroup = MartShelves.Kind(browseShelf)?.Id == ShelfKinds.Cold.Id ? Goods.Animal : Goods.Fruit;
				fWantGroup?.SetValue(v, wantGroup);
				browsingCount++;
			}
			else
			{
				clone.controller = null;
				clone.setTileLocation(new Vector2(10, 11));
				clone.faceDirection(2);
				ClearCrowdNpcSpeechAndEmote(clone);
				fStage?.SetValue(v, stageLeave);
				fArrived?.SetValue(v, false);
				fIsStockout?.SetValue(v, true);
				fStockoutTicks?.SetValue(v, 300);
				fWantGroup?.SetValue(v, Goods.Fish);
				walk.Invoke(null, new object[] { v, MartService.Entry(shop), 2 });
				stockoutCount++;
			}
		}

		HeadBubbles.Clear();
		foreach (NPC ch in shop.characters)
		{
			ClearCrowdNpcSpeechAndEmote(ch);
		}

		refreshSnapshots.Invoke(_mart, null);
		if (Game1.currentLocation == shop)
		{
			MartShelves.RefreshDisplay(shop);
		}

		_log.Info($"[v076_crowd] 已在 {shop.NameOrUniqueName} 生成 {spawned} 位顾客：排队沙漏={queuedCount}，挑货云气泡={browsingCount}，缺货红叹号={stockoutCount}（快照数={_mart.CustomerVisuals.Count}）。");
	}

	private void ClearCrowdNpcSpeechAndEmote(NPC npc)
	{
		npc.IsEmoting = false;
		Helper.Reflection.GetField<string?>(npc, "textAboveHead", required: false)?.SetValue(null);
		Helper.Reflection.GetField<int>(npc, "textAboveHeadTimer", required: false)?.SetValue(0);
		Helper.Reflection.GetField<int>(npc, "textAboveHeadPreTimer", required: false)?.SetValue(0);
	}
}
