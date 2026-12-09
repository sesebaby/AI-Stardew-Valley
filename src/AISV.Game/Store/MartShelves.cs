using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Store;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Locations;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>
/// 货架：每张货架有几个格子，格子里的货存在存档的共享库存里（卸掉 mod 货也还在）；
/// 每样货记着哪天上架、从哪来、标价几成。店里的货用临时贴图画在货架上（跟着游戏的前后遮挡）。
/// </summary>
public static class MartShelves
{
	public const string GuidKey = "AIStardewValley.Core/ShelfId";

	public const string StockedKey = "AIStardewValley.Core/Stocked";

	public const string OriginKey = "AIStardewValley.Core/Origin";

	public const string PriceKey = "AIStardewValley.Core/PricePct";

	public const string LockedKey = "aisv.mart.locked";

	public const string StockroomId = "AIStardewValley.Core/MartStock";

	private const int DisplayId = 77_310_000;

	/// <summary>可选的热卖/主打品类判定钩子（未设置时默认读取当日行情热门与季节大促品类）。</summary>
	public static Func<string, bool>? IsHotGroupHook { get; set; }

	/// <summary>家具 ID → 货架种类。</summary>
	public static readonly IReadOnlyDictionary<string, ShelfKind> Kinds = new Dictionary<string, ShelfKind>
	{
		[MartContent.ShelfQualified] = ShelfKinds.Shelf,
		["(F)" + MartContent.SmallId] = ShelfKinds.Small,
		["(F)" + MartContent.ColdId] = ShelfKinds.Cold,
		["(F)" + MartContent.WarmId] = ShelfKinds.Warm,
		["(F)" + MartContent.BinId] = ShelfKinds.Bin,
		["(F)" + MartContent.CabinetId] = ShelfKinds.Cabinet
	};

	public static ShelfKind? Kind(Furniture f) => Kinds.TryGetValue(f.QualifiedItemId, out ShelfKind? k) ? k : null;

	public static bool IsShelf(Furniture f) => Kinds.ContainsKey(f.QualifiedItemId);

	private static int Today => Game1.Date.TotalDays;

	/// <summary>这张货架的格子（长度固定为种类的格子数，空格是 null）。</summary>
	public static Inventory Slots(Furniture f)
	{
		if (!f.modData.TryGetValue(GuidKey, out string? id))
		{
			id = Guid.NewGuid().ToString("N");
			f.modData[GuidKey] = id;
		}
		Inventory inv = Game1.player.team.GetOrCreateGlobalInventory("AIStardewValley.Core/Shelf/" + id);
		int want = Kind(f)?.Slots ?? 1;
		while (inv.Count < want)
		{
			inv.Add(null);
		}
		// 旧版陈列台是桌子：放在上面的一样货搬进第一个格子。
		if (f.heldObject.Value is SObject old)
		{
			f.heldObject.Value = null;
			Tag(old, Origins.Farm);
			int free = Enumerable.Range(0, inv.Count).FirstOrDefault(i => inv[i] == null, -1);
			if (free >= 0)
			{
				inv[free] = old;
			}
			else
			{
				Stockroom().Add(old);
			}
		}
		return inv;
	}

	public static Inventory Stockroom() => Game1.player.team.GetOrCreateGlobalInventory(StockroomId);

	public static IEnumerable<SObject> Goods(Furniture f) => Slots(f).OfType<SObject>().Where(o => o.Stack > 0);

	/// <summary>这样货能不能当商品：能出货的普通物品，或者熟食、手工品、文物、矿石、盲盒。不收家具、工具、大件机器。</summary>
	public static bool Sellable(Item? item) => item is SObject o && item is not Furniture && !o.bigCraftable.Value && (BlindBoxContent.IsBox(item) || o.canBeShipped() || o.Category is SObject.CookingCategory or SObject.artisanGoodsCategory || o.Type == "Arch" || o.Type == "Minerals");

	public static string Group(Item? item)
	{
		if (item == null)
		{
			return AISV.Core.Store.Goods.General;
		}
		if (item is SObject o)
		{
			return Group(o);
		}
		return ItemTagClassifier.Default.Classify(SafeTags(item), item.Category, isArtifact: false);
	}

	public static string Group(SObject o)
	{
		if (o == null)
		{
			return AISV.Core.Store.Goods.General;
		}
		return ItemTagClassifier.Default.Classify(SafeTags(o), o.Category, o.Type == "Arch");
	}

	public static (string Group, string Source) ClassifyItem(SObject o)
	{
		if (o == null)
		{
			return (AISV.Core.Store.Goods.General, ItemTagClassifier.LayerFallback);
		}
		return ItemTagClassifier.Default.ClassifyWithSource(SafeTags(o), o.Category, o.Type == "Arch");
	}

	public static bool IsLocked(Item? item) => item?.modData.ContainsKey(LockedKey) == true && item.modData[LockedKey] == "1";

	public static void SetLocked(Item? item, bool locked)
	{
		if (item == null)
		{
			return;
		}
		if (locked)
		{
			item.modData[LockedKey] = "1";
		}
		else
		{
			item.modData.Remove(LockedKey);
		}
	}

	/// <summary>高价物、传奇鱼、稀有品、未捐赠博物馆藏品与银河/无限武器防误卖保护。</summary>
	public static bool IsAutoProtected(Item? item)
	{
		if (item == null)
		{
			return false;
		}
		string qid = item.QualifiedItemId ?? "";
		if (AntiMisSellRules.ProtectedIds.Contains(qid) || IsGalaxyOrInfinityWeapon(item, qid))
		{
			return true;
		}
		int sellStore = SafeInt(() => item.sellToStorePrice(-1L));
		int salePrice = SafeInt(() => item.salePrice());
		int rawPrice = item is SObject so ? so.Price : 0;
		int effectiveSell = Math.Max(sellStore, salePrice);
		if (effectiveSell >= 1000)
		{
			return true;
		}
		if (item is SObject arch && arch.Type == "Arch" && Math.Max(effectiveSell, rawPrice) >= 500)
		{
			return true;
		}
		HashSet<string>? tags = SafeTags(item);
		if (HasProtectedTag(tags))
		{
			return true;
		}
		bool isUnDonated = Context.IsWorldReady && !string.IsNullOrEmpty(qid)
			&& item is SObject don && (don.Type == "Arch" || don.Type == "Minerals")
			&& SafeBool(() => LibraryMuseum.IsItemSuitableForDonation(qid, checkDonatedItems: true));
		int basePrice = item is SObject bpObj ? SafeInt(() => MartService.BasePrice(bpObj), effectiveSell) : effectiveSell;
		return AntiMisSellRules.IsAutoProtected(qid, tags, isUnDonated, basePrice);
	}

	private static bool IsGalaxyOrInfinityWeapon(Item item, string qid)
	{
		if (qid is "(W)4" or "(W)23" or "(W)29" or "(W)34" or "(W)62" or "(W)63" or "(W)64")
		{
			return true;
		}
		if (!qid.StartsWith("(W)", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string name = item.Name ?? "";
		return name.Contains("Galaxy", StringComparison.OrdinalIgnoreCase) || name.Contains("Infinity", StringComparison.OrdinalIgnoreCase);
	}

	private static bool HasProtectedTag(HashSet<string>? tags)
	{
		if (tags == null || tags.Count == 0)
		{
			return false;
		}
		foreach (string tag in tags)
		{
			if (string.IsNullOrEmpty(tag))
			{
				continue;
			}
			if (tag.Contains("fish_legendary", StringComparison.OrdinalIgnoreCase)
				|| tag.Contains("aisv_rare", StringComparison.OrdinalIgnoreCase)
				|| tag.Contains("ancient", StringComparison.OrdinalIgnoreCase)
				|| tag.Equals("quest_item", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static HashSet<string>? SafeTags(Item item)
	{
		try
		{
			return item.GetContextTags();
		}
		catch
		{
			return null;
		}
	}

	private static int SafeInt(Func<int> f, int fallback = 0)
	{
		try
		{
			return f();
		}
		catch
		{
			return fallback;
		}
	}

	private static bool SafeBool(Func<bool> f)
	{
		try
		{
			return f();
		}
		catch
		{
			return false;
		}
	}

	/// <summary>记上：哪天上架、从哪来。已经有的不改（进货的货在库房里就带着来路）。</summary>
	public static void Tag(SObject o, string origin)
	{
		if (!o.modData.ContainsKey(StockedKey))
		{
			o.modData[StockedKey] = Today.ToString();
		}
		if (!o.modData.ContainsKey(OriginKey))
		{
			o.modData[OriginKey] = origin;
		}
	}

	/// <summary>拿回背包前去掉我们的标记，好和身上的同样东西叠在一起。</summary>
	public static void Untag(Item o)
	{
		o.modData.Remove(StockedKey);
		o.modData.Remove(OriginKey);
		o.modData.Remove(PriceKey);
		o.modData.Remove(LockedKey);
	}

	public static int StockedDay(SObject o) => o.modData.TryGetValue(StockedKey, out string? v) && int.TryParse(v, out int d) ? d : Today;

	public static string Origin(SObject o) => o.modData.TryGetValue(OriginKey, out string? v) ? v : Origins.Farm;

	public static int Percent(SObject o) => o.modData.TryGetValue(PriceKey, out string? v) && int.TryParse(v, out int p) ? Math.Clamp(p, 50, 200) : 100;

	public static void SetPercent(SObject o, int pct) => o.modData[PriceKey] = Math.Clamp(pct, 50, 200).ToString();

	/// <summary>放在这张货架上的这样货现在是哪个新鲜度。</summary>
	public static string Stage(Furniture f, SObject o, bool longerChilled = false)
	{
		int life = Freshness.Life(Group(o), Kind(f)?.Temp ?? Temps.Ambient, longerChilled);
		return Freshness.Stage(life, Today - StockedDay(o));
	}

	/// <summary>温度不对：该冷藏的放常温、熟食不在保温柜。</summary>
	public static bool WrongTemp(Furniture f, SObject o)
	{
		string want = AISV.Core.Store.Goods.Prefers(Group(o));
		return want != Temps.Ambient && (Kind(f)?.Temp ?? Temps.Ambient) != want;
	}

	/// <summary>
	/// 把一样货放上货架：先叠到同一天上架、同样东西的格子，再放空格；货架不收这类货返回 -1。返回放上去几件。
	/// </summary>
	public static int Add(Furniture f, SObject item, int qty, string origin)
	{
		ShelfKind? kind = Kind(f);
		if (kind == null || !Sellable(item))
		{
			return 0;
		}
		if (!kind.Allows(Group(item)))
		{
			return -1;
		}
		Inventory slots = Slots(f);
		SObject one = (SObject)item.getOne();
		Tag(one, item.modData.TryGetValue(OriginKey, out string? o) ? o : origin);
		if (item.modData.TryGetValue(StockedKey, out string? stocked))
		{
			one.modData[StockedKey] = stocked;
		}
		if (item.modData.TryGetValue(PriceKey, out string? pct))
		{
			one.modData[PriceKey] = pct;
		}
		int left = qty;
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (slots[i] is SObject s && s.canStackWith(one) && StockedDay(s) == StockedDay(one) && s.Stack < kind.PerSlot)
			{
				int n = Math.Min(left, kind.PerSlot - s.Stack);
				s.Stack += n;
				left -= n;
			}
		}
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (slots[i] == null)
			{
				SObject s = (SObject)one.getOne();
				foreach (var kv in one.modData.Pairs)
				{
					s.modData[kv.Key] = kv.Value;
				}
				s.Stack = Math.Min(left, kind.PerSlot);
				if (!s.modData.ContainsKey(PriceKey))
				{
					SetPercent(s, 100);
				}
				slots[i] = s;
				left -= s.Stack;
			}
		}
		return qty - left;
	}

	/// <summary>从格子里拿走几件（卖掉或取下），返回拿下来的那一份。</summary>
	public static SObject? Take(Furniture f, int slot, int qty)
	{
		Inventory slots = Slots(f);
		if (slot < 0 || slot >= slots.Count || slots[slot] is not SObject s || qty <= 0)
		{
			return null;
		}
		SObject taken = (SObject)s.getOne();
		foreach (var kv in s.modData.Pairs)
		{
			taken.modData[kv.Key] = kv.Value;
		}
		taken.Stack = Math.Min(qty, s.Stack);
		s.Stack -= taken.Stack;
		if (s.Stack <= 0)
		{
			slots[slot] = null;
		}
		return taken;
	}

	/// <summary>标价：原价 × 标价几成。</summary>
	public static int UnitPrice(SObject o) => Math.Max(1, MartService.BasePrice(o) * Percent(o) / 100);

	// ---------------- 画在货架上 ----------------

	internal static bool IsChilledShelf(ShelfKind? kind)
	{
		if (kind == null)
		{
			return false;
		}
		return string.Equals(kind.Temp, Temps.Chilled, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind.Temp, "cold", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind.Temp, "frozen", StringComparison.OrdinalIgnoreCase);
	}

	internal static bool IsHotGroup(string group, Func<string, bool>? isHotGroup = null)
	{
		if (string.IsNullOrEmpty(group))
		{
			return false;
		}
		Func<string, bool>? hook = isHotGroup ?? IsHotGroupHook;
		if (hook != null)
		{
			return hook(group);
		}
		if (!Context.IsWorldReady)
		{
			return false;
		}
		MarketDay market = Market.For(Today, Game1.seasonIndex, Game1.isRaining);
		if (string.Equals(market.Hot, group, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return SeasonalPromoRules.DemandBoost(Game1.currentSeason ?? "spring", Game1.dayOfMonth, group) > 1.0;
	}

	/// <summary>每种货架上，每个格子摆在哪（贴图像素坐标，左上角）、画多大（像素）、摆几个（无分配值类型查询）。</summary>
	private static bool TryGetPrimaryLayout(string kind, int slot, out Vector2 at, out int size, out int count, out int step)
	{
		switch (kind)
		{
			case "shelf" when slot is >= 0 and < 3:
				at = new Vector2(2 + slot * 16, 10); size = 12; count = 1; step = 0; return true;
			case "shelf" when slot == 3:
				at = new Vector2(4, 22); size = 8; count = 5; step = 8; return true;
			case "shelf" when slot == 4:
				at = new Vector2(4, 30.5f); size = 8; count = 5; step = 8; return true;
			case "shelf" when slot == 5:
				at = new Vector2(4, 39); size = 8; count = 5; step = 8; return true;
			case "shelf_small" when slot is >= 0 and < 2:
				at = new Vector2(2 + slot * 16, 10); size = 12; count = 1; step = 0; return true;
			case "shelf_small" when slot == 2:
				at = new Vector2(4, 22); size = 8; count = 3; step = 8; return true;
			case "shelf_small" when slot == 3:
				at = new Vector2(4, 30.5f); size = 8; count = 3; step = 8; return true;
			case "cold_case" when slot >= 0:
				at = new Vector2(6 + slot % 2 * 32, 18 + slot / 2 * 8.5f); size = 8; count = 3; step = 7; return true;
			case "warm_case" when slot >= 0:
				at = new Vector2(6 + slot % 2 * 32, 20 + slot / 2 * 11); size = 10; count = 3; step = 9; return true;
			case "promo_bin" when slot >= 0:
				at = new Vector2(7, 3); size = 10; count = 3; step = 6; return true;
			case "cabinet" when slot >= 0:
				at = new Vector2(5 + slot % 2 * 20, 15 + slot / 2 * 11); size = 10; count = 2; step = 8; return true;
			default:
				at = Vector2.Zero; size = 0; count = 0; step = 0; return false;
		}
	}

	/// <summary>获取货架指定格子在世界坐标系中的展示矩形（零堆分配，供微像素标与悬停面板共用）。</summary>
	public static bool TryGetSlotDisplayRect(Furniture f, int slot, out Rectangle worldRect)
	{
		ShelfKind? kind = Kind(f);
		if (kind == null || !TryGetPrimaryLayout(kind.Id, slot, out Vector2 at, out int size, out int count, out int step))
		{
			worldRect = Rectangle.Empty;
			return false;
		}
		Rectangle box = f.GetBoundingBox();
		Vector2 origin = new Vector2(box.X, box.Bottom - f.sourceRect.Height * 4);
		int x = (int)(origin.X + at.X * 4f);
		int y = (int)(origin.Y + at.Y * 4f);
		int w = (size + Math.Max(0, count - 1) * step) * 4;
		int h = size * 4;
		worldRect = new Rectangle(x, y, w, h);
		return true;
	}

	private static string _signature = "";
	private static readonly System.Text.StringBuilder _sigBuilder = new System.Text.StringBuilder(512);

	/// <summary>
	/// 你在店里时每半秒看一眼：货变了（上下架、卖掉、过了一天、锁定变化）或者贴图被游戏清掉了（换地图、重进），就重画。
	/// 返回 true 表示重画了。
	/// </summary>
	public static bool EnsureDisplay(GameLocation shop)
	{
		System.Text.StringBuilder sb = _sigBuilder;
		sb.Clear();
		bool hasStock = false;
		int fCount = shop.furniture.Count;
		for (int fi = 0; fi < fCount; fi++)
		{
			Furniture f = shop.furniture[fi];
			if (!IsShelf(f))
			{
				continue;
			}
			sb.Append((int)f.TileLocation.X).Append(',').Append((int)f.TileLocation.Y).Append(':');
			Inventory slots = Slots(f);
			for (int si = 0; si < slots.Count; si++)
			{
				if (slots[si] is SObject o)
				{
					hasStock = true;
					sb.Append(o.QualifiedItemId)
					  .Append('x').Append(o.Stack)
					  .Append('@').Append(UnitPrice(o))
					  .Append('/').Append(Stage(f, o))
					  .Append('/').Append(IsLocked(o) ? 'L' : '-')
					  .Append(IsHotGroup(Group(o)) ? 'H' : '-')
					  .Append(',');
				}
				else
				{
					sb.Append("-,");
				}
			}
		}

		bool hasDisplaySprite = false;
		var sprites = shop.temporarySprites.AnimatedSprites;
		for (int ti = 0; ti < sprites.Count; ti++)
		{
			if (sprites[ti].id == DisplayId)
			{
				hasDisplaySprite = true;
				break;
			}
		}

		bool missing = hasStock && !hasDisplaySprite;
		if (!missing && EqualsBuilder(sb, _signature))
		{
			return false;
		}
		_signature = sb.ToString();
		RefreshDisplay(shop);
		return true;
	}

	private static bool EqualsBuilder(System.Text.StringBuilder sb, string s)
	{
		if (sb.Length != s.Length)
		{
			return false;
		}
		for (int i = 0; i < s.Length; i++)
		{
			if (sb[i] != s[i])
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>店里所有货架重新画一遍货（上下架、卖掉、进店时调用）。</summary>
	public static void RefreshDisplay(GameLocation shop) => RefreshDisplay(shop, IsHotGroupHook);

	/// <summary>店里所有货架重新画一遍货并叠加纯像素状态微标（冷鲜雪花 / 热卖金星 / 临期警告 / 锁定金挂锁）。</summary>
	public static void RefreshDisplay(GameLocation shop, Func<string, bool>? isHotGroup)
	{
		shop.temporarySprites.AnimatedSprites.RemoveAll(t => t.id == DisplayId);
		foreach (Furniture f in shop.furniture.Where(IsShelf))
		{
			ShelfKind kind = Kind(f)!;
			bool chilledShelf = IsChilledShelf(kind);
			Rectangle box = f.GetBoundingBox();
			Vector2 origin = new Vector2(box.X, box.Bottom - f.sourceRect.Height * 4);
			float depth = (box.Bottom - 8) / 10000f;
			Inventory slots = Slots(f);
			int boxCount = 0;
			int boxPrice = 0;
			bool hasLuckyPrice = false;
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is not SObject o || o.Stack <= 0)
				{
					continue;
				}
				string? boxKind = BlindBoxContent.KindOf(o);
				if (boxKind != null)
				{
					boxCount += o.Stack;
					int unit = UnitPrice(o);
					if (boxKind == BoxKinds.Lucky)
					{
						boxPrice = unit;
						hasLuckyPrice = true;
					}
					else if (!hasLuckyPrice && boxPrice == 0)
					{
						boxPrice = unit;
					}
				}
				ParsedItemData data = ItemRegistry.GetDataOrErrorItem(o.QualifiedItemId);
				Texture2D tex = data.GetTexture();
				Rectangle src = data.GetSourceRect(0, o.ParentSheetIndex);
				string stage = Stage(f, o);
				Color tint = stage == Freshness.Expired ? new Color(150, 140, 120) : stage == Freshness.Near ? new Color(225, 215, 190) : Color.White;
				int per = Math.Max(1, (o.Stack + kind.PerSlot / 5) / Math.Max(1, kind.PerSlot / 5));
				if (!TryGetPrimaryLayout(kind.Id, i, out Vector2 at, out int size, out int count, out int step))
				{
					continue;
				}
				int n = Math.Min(count, per);
				AddSlotItemSprites(shop, boxKind, tex, src, origin, at, size, n, step, depth, i, tint);
				if (kind.Id == "promo_bin")
				{
					AddSlotItemSprites(shop, boxKind, tex, src, origin, new Vector2(10, 8), 10, Math.Min(2, per), 6, depth, i + 1, tint);
				}

				Vector2 slotTopLeft = origin + at * 4f;
				float slotW = (size + Math.Max(0, n - 1) * step) * 4f;
				float slotH = size * 4f;
				int orderBase = kind.Id == "promo_bin" ? (i + 1) * 4 + 2 : i * 4 + n + 1;
				float badgeDepth = depth + 0.00001f * orderBase + 0.000006f;

				bool compactSlot = size <= 8;
				float badgeScale = compactSlot ? 1.5f : 2f;
				float badgePx = 8f * badgeScale;
				float margin = 2f;

				if (chilledShelf)
				{
					shop.temporarySprites.Add(MartShelfVisuals.CreateColdBadge(new Vector2(slotTopLeft.X + margin, slotTopLeft.Y + margin), badgeDepth, DisplayId, badgeScale));
				}
				if (IsHotGroup(Group(o), isHotGroup))
				{
					shop.temporarySprites.Add(MartShelfVisuals.CreateHotBadge(new Vector2(slotTopLeft.X + slotW - badgePx - margin, slotTopLeft.Y + margin), badgeDepth + 0.000001f, DisplayId, badgeScale));
				}
				if (stage is Freshness.Near or Freshness.Expired)
				{
					shop.temporarySprites.Add(MartShelfVisuals.CreateExpiryBadge(new Vector2(slotTopLeft.X + margin, slotTopLeft.Y + slotH - badgePx - margin), stage == Freshness.Expired, badgeDepth + 0.000002f, DisplayId, badgeScale));
				}
				if (IsLocked(o))
				{
					shop.temporarySprites.Add(MartShelfVisuals.CreateLockedBadge(new Vector2(slotTopLeft.X + slotW - badgePx - margin, slotTopLeft.Y + slotH - badgePx - margin), badgeDepth + 0.000003f, DisplayId, badgeScale));
				}
			}
			if (boxCount > 0 && boxPrice > 0)
			{
				shop.temporarySprites.Add(new BlindBoxSignSprite(new Vector2(box.Right - 4, box.Bottom - 4), box.Width, boxPrice, boxCount, depth + 0.0005f, DisplayId));
			}
		}
	}

	private static void AddSlotItemSprites(
		GameLocation shop,
		string? boxKind,
		Texture2D tex,
		Rectangle src,
		Vector2 origin,
		Vector2 at,
		int size,
		int n,
		int step,
		float depth,
		int slotOrder,
		Color tint)
	{
		for (int k = 0; k < n; k++)
		{
			TemporaryAnimatedSprite sprite = boxKind == BoxKinds.Lucky ? new LuckyBoxSprite(size * 4) : new TemporaryAnimatedSprite();
			sprite.texture = tex;
			sprite.sourceRect = src;
			sprite.sourceRectStartingPos = new Vector2(src.X, src.Y);
			sprite.position = origin + (at + new Vector2(k * step, 0)) * 4;
			sprite.scale = size * 4f / src.Width;
			sprite.interval = 999_999f;
			sprite.animationLength = 1;
			sprite.totalNumberOfLoops = 999_999;
			sprite.layerDepth = depth + 0.00001f * (slotOrder * 4 + k + 1);
			sprite.color = tint;
			sprite.id = DisplayId;
			shop.temporarySprites.Add(sprite);
		}
	}

	/// <summary>货架上的铱星紫金匣：每 2 秒在盒面上扫过一条柔和半透明对角白光（约 0.35s，零堆分配）。</summary>
	private sealed class LuckyBoxSprite : TemporaryAnimatedSprite
	{
		private const double CycleSeconds = 2.0;

		private const double SweepSeconds = 0.35;

		private const int Slices = 6;

		private static readonly Color SheenColor = new Color(255, 250, 236);

		private readonly int _boxPx;

		public LuckyBoxSprite(int boxPx)
		{
			_boxPx = boxPx;
		}

		public override bool update(GameTime time) => false;

		public override void draw(SpriteBatch spriteBatch, bool localPosition = false, int xOffset = 0, int yOffset = 0, float extraAlpha = 1f)
		{
			base.draw(spriteBatch, localPosition, xOffset, yOffset, extraAlpha);
			GameTime? gt = Game1.currentGameTime;
			if (gt == null)
			{
				return;
			}
			double phase = gt.TotalGameTime.TotalSeconds % CycleSeconds;
			if (phase >= SweepSeconds)
			{
				return;
			}
			float t = (float)(phase / SweepSeconds);
			float fade = MathF.Sin(t * MathF.PI) * extraAlpha;
			if (fade <= 0.01f)
			{
				return;
			}
			Vector2 screen = localPosition ? position : Game1.GlobalToLocal(Game1.viewport, position);
			int inset = Math.Max(2, _boxPx / 8);
			int inner = Math.Max(4, _boxPx - inset * 2);
			int x0 = (int)screen.X + xOffset + inset;
			int y0 = (int)screen.Y + yOffset + inset;
			float center = t * (inner * 2f);
			float halfW = inner * 0.22f;
			Color c = SheenColor * (fade * 0.42f);
			float shineDepth = layerDepth + 0.000004f;
			for (int s = 0; s < Slices; s++)
			{
				int ry0 = s * inner / Slices;
				int ry1 = (s + 1) * inner / Slices;
				int rh = Math.Max(1, ry1 - ry0);
				float xMid = center - (ry0 + rh * 0.5f);
				int rx0 = Math.Max(0, (int)(xMid - halfW));
				int rx1 = Math.Min(inner, (int)(xMid + halfW));
				if (rx1 > rx0)
				{
					spriteBatch.Draw(Game1.staminaRect, new Rectangle(x0 + rx0, y0 + ry0, rx1 - rx0, rh), null, c, 0f, Vector2.Zero, SpriteEffects.None, shineDepth);
				}
			}
			if (fade > 0.55f)
			{
				int glint = Math.Max(2, _boxPx / 12);
				spriteBatch.Draw(Game1.staminaRect, new Rectangle(x0 + inner - glint * 2, y0 + glint, glint, glint), null, Color.White * (fade * 0.65f), 0f, Vector2.Zero, SpriteEffects.None, shineDepth + 0.000001f);
			}
		}
	}

	/// <summary>盲盒货架右下角紧凑像素小木牌：原版金币图标 + 单盒售价 + 剩余数（零长文本，12 语言不爆框，零每帧分配）。</summary>
	private sealed class BlindBoxSignSprite : TemporaryAnimatedSprite
	{
		private static readonly Rectangle CoinSrc = new Rectangle(193, 373, 9, 10);

		private static readonly Color BorderColor = new Color(74, 42, 22);

		private static readonly Color WoodFill = new Color(214, 168, 108);

		private static readonly Color WoodLight = new Color(238, 202, 146);

		private static readonly Color WoodShade = new Color(168, 118, 64);

		private static readonly Color PriceInk = new Color(58, 28, 14);

		private static readonly Color CountInk = new Color(122, 60, 22);

		private readonly string _priceText;

		private readonly string _countText;

		private readonly float _textScale;

		private readonly int _width;

		private readonly int _height;

		private readonly int _coinW;

		private readonly int _coinH;

		private readonly int _coinX;

		private readonly int _coinY;

		private readonly int _priceX;

		private readonly int _countX;

		private readonly int _textY;

		public BlindBoxSignSprite(Vector2 bottomRight, int shelfWidth, int price, int count, float depth, int spriteId)
		{
			position = bottomRight;
			layerDepth = depth;
			id = spriteId;
			interval = 999_999f;
			animationLength = 1;
			totalNumberOfLoops = 999_999;
			_priceText = price.ToString();
			_countText = Glyphs.Fix("×" + count);
			SpriteFont font = Game1.smallFont;
			float scale = 0.54f;
			int coinScale = 2;
			int padX = 6;
			int gapCoin = 3;
			int gapCount = 5;
			Vector2 ps = font.MeasureString(_priceText);
			Vector2 cs = font.MeasureString(_countText);
			int maxW = Math.Max(84, shelfWidth - 8);
			float contentW = CoinSrc.Width * coinScale + gapCoin + ps.X * scale + gapCount + cs.X * scale + padX * 2;
			if (contentW > maxW)
			{
				float avail = Math.Max(32f, maxW - padX * 2 - CoinSrc.Width * coinScale - gapCoin - gapCount);
				scale = Math.Clamp(avail / Math.Max(1f, ps.X + cs.X), 0.38f, scale);
			}
			_textScale = scale;
			_coinW = CoinSrc.Width * coinScale;
			_coinH = CoinSrc.Height * coinScale;
			int pw = (int)MathF.Ceiling(ps.X * scale);
			int cw = (int)MathF.Ceiling(cs.X * scale);
			int th = (int)MathF.Ceiling(Math.Max(ps.Y, cs.Y) * scale);
			_width = padX + _coinW + gapCoin + pw + gapCount + cw + padX;
			_height = Math.Max(26, Math.Max(_coinH, th) + 8);
			_coinX = padX;
			_coinY = (_height - _coinH) / 2;
			_priceX = _coinX + _coinW + gapCoin;
			_countX = _priceX + pw + gapCount;
			_textY = (_height - th) / 2 + 1;
		}

		public override bool update(GameTime time) => false;

		public override void draw(SpriteBatch spriteBatch, bool localPosition = false, int xOffset = 0, int yOffset = 0, float extraAlpha = 1f)
		{
			Vector2 br = localPosition ? position : Game1.GlobalToLocal(Game1.viewport, position);
			int x = (int)br.X + xOffset - _width;
			int y = (int)br.Y + yOffset - _height;
			float d = layerDepth;
			// 投影 + 暗棕边框 + 原版暖木板底 + 高光/阴影倒角。
			spriteBatch.Draw(Game1.staminaRect, new Rectangle(x + 2, y + 2, _width, _height), null, Color.Black * (0.28f * extraAlpha), 0f, Vector2.Zero, SpriteEffects.None, d);
			spriteBatch.Draw(Game1.staminaRect, new Rectangle(x, y, _width, _height), null, BorderColor * extraAlpha, 0f, Vector2.Zero, SpriteEffects.None, d + 0.00001f);
			spriteBatch.Draw(Game1.staminaRect, new Rectangle(x + 2, y + 2, _width - 4, _height - 4), null, WoodFill * extraAlpha, 0f, Vector2.Zero, SpriteEffects.None, d + 0.00002f);
			spriteBatch.Draw(Game1.staminaRect, new Rectangle(x + 2, y + 2, _width - 4, 2), null, WoodLight * extraAlpha, 0f, Vector2.Zero, SpriteEffects.None, d + 0.00003f);
			spriteBatch.Draw(Game1.staminaRect, new Rectangle(x + 2, y + _height - 4, _width - 4, 2), null, WoodShade * extraAlpha, 0f, Vector2.Zero, SpriteEffects.None, d + 0.00003f);
			// 金币图标 + 售价 + 剩余数。
			spriteBatch.Draw(Game1.mouseCursors, new Rectangle(x + _coinX, y + _coinY, _coinW, _coinH), CoinSrc, Color.White * extraAlpha, 0f, Vector2.Zero, SpriteEffects.None, d + 0.00004f);
			SpriteFont font = Game1.smallFont;
			spriteBatch.DrawString(font, _priceText, new Vector2(x + _priceX, y + _textY), PriceInk * extraAlpha, 0f, Vector2.Zero, _textScale, SpriteEffects.None, d + 0.00005f);
			spriteBatch.DrawString(font, _countText, new Vector2(x + _countX, y + _textY), CountInk * extraAlpha, 0f, Vector2.Zero, _textScale, SpriteEffects.None, d + 0.00005f);
		}
	}

	// ---------------- 贴图 ----------------

	/// <summary>拼货架贴图：从原版室内图块里裁皮埃尔的白货架、Joja 的冷柜和促销桶、酒馆的木柜，把上面画好的货抹掉。</summary>
	public static Texture2D Compose(IModHelper helper)
	{
		Texture2D src = helper.GameContent.Load<Texture2D>("Maps/townInterior");
		Color[] all = new Color[src.Width * src.Height];
		src.GetData(all);
		Color[] Crop(int tx, int ty, int tw, int th)
		{
			Color[] px = new Color[tw * 16 * th * 16];
			for (int y = 0; y < th * 16; y++)
			{
				Array.Copy(all, (ty * 16 + y) * src.Width + tx * 16, px, y * tw * 16, tw * 16);
			}
			return px;
		}
		const int W = 256, H = 112;
		Color[] sheet = new Color[W * H];
		void Paste(Color[] px, int w, int h, int tx, int ty)
		{
			for (int y = 0; y < h; y++)
			{
				Array.Copy(px, y * w, sheet, (ty * 16 + y) * W + tx * 16, w);
			}
		}
		// 皮埃尔的白货架（6 格宽）：抹掉货，顶面铺成浅色，再截成 3 格、2 格两种宽度。
		Color[] shelf = Crop(26, 29, 6, 3);
		HashSet<Color> lilac = new HashSet<Color> { Hex(0x67529e), Hex(0x8975b9), Hex(0x9792c9), Hex(0xbcbee6), Hex(0xe0e1ff), Hex(0xf1f2ff), Hex(0x49387a), Hex(0x7c3928) };
		Empty(shelf, 96, 48, lilac, 3, clearAbove: 9);
		for (int y = 10; y <= 22; y++)
		{
			for (int x = 3; x < 93; x++)
			{
				shelf[y * 96 + x] = shelf[y * 96 + 93];
			}
		}
		Paste(Narrow(shelf, 96, 48, 24, 24), 48, 48, 0, 0);
		Paste(Narrow(shelf, 96, 48, 16, 16), 32, 48, 3, 0);
		// Joja 的冷柜（6 格宽，三扇门）截成两扇门；保温柜是同一个柜子换成暖色。
		Color[] cold = Narrow(Crop(14, 61, 6, 3), 96, 48, 32, 32);
		Paste(cold, 64, 48, 5, 0);
		Color[] warm = (Color[])cold.Clone();
		for (int i = 0; i < warm.Length; i++)
		{
			Color c = warm[i];
			if (c.A > 0 && c.B > c.R)
			{
				warm[i] = new Color(c.B, (int)(c.G * 0.85f), (int)(c.R * 0.8f), c.A);
			}
		}
		Paste(warm, 64, 48, 9, 0);
		// Joja 的空促销桶。
		Paste(Crop(8, 64, 2, 2), 32, 32, 13, 0);
		// 酒馆的木柜（8 格宽 4 格高）：抹掉酒瓶，截成 3 格宽。
		Color[] cab = Crop(13, 26, 8, 4);
		HashSet<Color> wood = new HashSet<Color>();
		for (int y = 0; y < 64; y++)
		{
			for (int x = 0; x < 6; x++)
			{
				if (cab[y * 128 + x].A > 0)
				{
					wood.Add(cab[y * 128 + x]);
				}
			}
		}
		Empty(cab, 128, 64, wood, 4, clearAbove: 0);
		Paste(Narrow(cab, 128, 64, 24, 24), 48, 64, 0, 3);
		Texture2D tex = new Texture2D(Game1.graphics.GraphicsDevice, W, H);
		tex.SetData(sheet);
		return tex;
	}

	private static Color Hex(int rgb) => new Color((rgb >> 16) & 0xff, (rgb >> 8) & 0xff, rgb & 0xff);

	/// <summary>每一行：在架子本身的颜色里取出现最多的那个铺满（左右边框留着），画在上面的货就没了。</summary>
	private static void Empty(Color[] px, int w, int h, HashSet<Color> palette, int edge, int clearAbove)
	{
		for (int y = 0; y < h; y++)
		{
			if (y < clearAbove)
			{
				for (int x = 0; x < w; x++)
				{
					px[y * w + x] = Color.Transparent;
				}
				continue;
			}
			Dictionary<Color, int> count = new Dictionary<Color, int>();
			for (int x = edge; x < w - edge; x++)
			{
				Color c = px[y * w + x];
				if (c.A == 0 || palette.Contains(c))
				{
					count[c] = count.TryGetValue(c, out int n) ? n + 1 : 1;
				}
			}
			if (count.Count == 0)
			{
				continue;
			}
			Color fill = count.OrderByDescending(p => p.Value).First().Key;
			for (int x = edge; x < w - edge; x++)
			{
				px[y * w + x] = fill;
			}
		}
	}

	/// <summary>留左边几列、右边几列，中间截掉（货架变窄）。</summary>
	private static Color[] Narrow(Color[] px, int w, int h, int left, int right)
	{
		int nw = left + right;
		Color[] result = new Color[nw * h];
		for (int y = 0; y < h; y++)
		{
			Array.Copy(px, y * w, result, y * nw, left);
			Array.Copy(px, y * w + w - right, result, y * nw + left, right);
		}
		return result;
	}
}
