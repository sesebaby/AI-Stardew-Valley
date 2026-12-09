using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Store;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Menus;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.UI.Store;

/// <summary>
/// 货架：上面是货架的格子（每格一样货，看新鲜度、温度、来路、标价、锁定与保护徽标），
/// 中间有 4 档预设价标签、4 轴价格安全感实时指示器、微调/锁定/整架同价与本架快捷补货，
/// 下面是背包——点背包里的东西上架（右键只放一个），高价值/珍稀品需 2 次点击确认。
/// </summary>
public sealed class ShelfMenu : IClickableMenu
{
	private const int IdSlotBase = 1000;
	private const int IdMinus = 1100;
	private const int IdPlus = 1101;
	private const int IdPresetBase = 1110;
	private const int IdLock = 1120;
	private const int IdTake = 1130;
	private const int IdAll = 1131;
	private const int IdRestock = 1140;
	private const int IdClose = 1141;
	private const int IdDone = 1200;

	private const int BadgeSize = 8;
	private const double ProtectConfirmWindowSec = 4.0;
	private const double FeedbackDurationSec = 3.5;

	private static readonly int[] Presets = { 80, 100, 115, 130 };

	private static Texture2D? _badgeAtlas;
	private static GraphicsDevice? _badgeDevice;
	private static Color[]? _badgePixels;

	private readonly Furniture _shelf;
	private readonly ShelfKind _kind;
	private readonly MartService? _mart;

	private InventoryMenu _bag = null!;
	private Rectangle _panel, _restock, _minus, _plus, _lock, _take, _all, _safetyRect, _bannerRect, _done;
	private Rectangle[] _slots = Array.Empty<Rectangle>();
	private readonly Rectangle[] _presets = new Rectangle[Presets.Length];

	private int _padX = 40, _titleY, _infoY, _detailY, _bagHintX, _bagHintY, _bagHintMaxW;
	private int _slotLabelLineH = 24, _slotLabelLine2Offset = 25;
	private int _selected;
	private string _hover = "";

	private int _pendingProtectSlot = -1;
	private string _pendingProtectItemId = "";
	private double _pendingProtectTime;

	private string _feedback = "";
	private bool _feedbackWarn;
	private double _feedbackUntil;

	public ShelfMenu(Furniture shelf) : this(shelf, null)
	{
	}

	public ShelfMenu(Furniture shelf, MartService? mart)
	{
		_shelf = shelf;
		_mart = mart;
		_kind = MartShelves.Kind(shelf) ?? ShelfKinds.Shelf;
		Layout();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	private void Layout()
	{
		int w = Math.Max(780, Math.Min(980, Game1.uiViewport.Width - 24));
		int h = Math.Max(520, Math.Min(776, Game1.uiViewport.Height - 24));
		_panel = new Rectangle((Game1.uiViewport.Width - w) / 2, (Game1.uiViewport.Height - h) / 2, w, h);
		xPositionOnScreen = _panel.X;
		yPositionOnScreen = _panel.Y;
		width = w;
		height = h;

		bool compact = h < 740;
		bool tight = h < 660;
		_padX = w < 900 ? 24 : 40;
		int innerW = w - _padX * 2;
		int x0 = _panel.X + _padX;

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 46, _panel.Y + (tight ? 8 : compact ? 10 : 12), 36, 36),
			Game1.mouseCursors,
			new Rectangle(337, 494, 12, 12),
			3f)
		{
			myID = IdClose
		};

		string restockLabel = Tr.Get("mart.restockShelf", "本架补货");
		int restockW = Math.Clamp((int)Hearth.Width(restockLabel, 0.78f) + 28, 116, 210);
		int restockH = tight ? 30 : compact ? 34 : 38;
		_restock = new Rectangle(upperRightCloseButton.bounds.X - 10 - restockW, _panel.Y + (tight ? 8 : compact ? 10 : 12), restockW, restockH);

		_titleY = _panel.Y + (tight ? 10 : compact ? 14 : 18);
		_infoY = _titleY + (tight ? 24 : compact ? 26 : 30);

		int gap = tight ? 8 : compact ? 10 : 12;
		int maxSlotSize = tight ? 52 : compact ? 62 : 76;
		int size = Math.Min(maxSlotSize, (innerW - gap * Math.Max(0, _kind.Slots - 1)) / Math.Max(1, _kind.Slots));
		int rowW = _kind.Slots * (size + gap) - gap;
		int sx = _panel.X + (w - rowW) / 2;
		int slotsTop = _infoY + (tight ? 22 : compact ? 26 : 30);
		_slots = Enumerable.Range(0, _kind.Slots).Select(i => new Rectangle(sx + i * (size + gap), slotsTop, size, size)).ToArray();

		int doneW = Math.Max(120, (int)Hearth.Width(Tr.Get("mart.done", "好")) + 36);
		int btnH = tight ? 34 : compact ? 42 : 48;
		_done = new Rectangle(_panel.Right - _padX - doneW, _panel.Bottom - (tight ? 10 : compact ? 12 : 16) - btnH, doneW, btnH);
		int bagW = 12 * 64;
		int bagY = _done.Y - 3 * 64 - (tight ? 8 : compact ? 14 : 20);
		_bag = new InventoryMenu(_panel.X + (w - bagW) / 2, bagY, playerInventory: true, highlightMethod: CanStock);

		_slotLabelLineH = tight ? 22 : 24;
		_slotLabelLine2Offset = tight ? 22 : 25;
		int labelH = tight ? 48 : 54;
		_detailY = _slots[0].Bottom + labelH + (tight ? 2 : 4);
		int rowH = tight ? 32 : compact ? 36 : 40;
		int priceRowY = _detailY + (tight ? 24 : compact ? 26 : 30);

		int stepW = compact ? 64 : 72;
		int priceBoxW = Math.Clamp(innerW >= 820 ? 154 : 130, 120, 160);
		int presetW = compact ? 54 : 62;
		int presetGap = 6;
		int lockW = Math.Clamp(
			(int)Math.Max(Hearth.Width(Tr.Get("mart.lockSlot", "锁定"), 0.78f), Hearth.Width(Tr.Get("mart.unlockSlot", "解锁"), 0.78f)) + 32,
			96,
			156);

		_minus = new Rectangle(x0, priceRowY, stepW, rowH);
		_plus = new Rectangle(_minus.Right + priceBoxW, priceRowY, stepW, rowH);
		int px = _plus.Right + (compact ? 10 : 14);
		for (int i = 0; i < Presets.Length; i++)
		{
			_presets[i] = new Rectangle(px + i * (presetW + presetGap), priceRowY, presetW, rowH);
		}
		_lock = new Rectangle(_panel.Right - _padX - lockW, priceRowY, lockW, rowH);

		int actionRowY = priceRowY + rowH + (tight ? 4 : compact ? 6 : 8);
		int allW = Math.Clamp((int)Hearth.Width(Tr.Get("mart.priceAll", "整架都按这个价"), 0.75f) + 24, 130, 248);
		int takeW = Math.Clamp((int)Hearth.Width(Tr.Get("mart.takeBack", "取下"), 0.78f) + 24, 84, 142);
		_all = new Rectangle(_panel.Right - _padX - allW, actionRowY, allW, rowH);
		_take = new Rectangle(_all.X - 10 - takeW, actionRowY, takeW, rowH);
		_safetyRect = new Rectangle(x0, actionRowY, Math.Max(180, _take.X - x0 - 12), rowH);

		// 提示文字放在背包上沿避开快捷键编号；超矮视口（如 1280×800@150%）若上方会撞到操作行，则放到左下角与"好"按钮同行。
		int actionRowBottom = actionRowY + rowH;
		int preferredHintY = _bag.yPositionOnScreen - (tight ? 54 : 68);
		if (preferredHintY >= actionRowBottom + 6)
		{
			_bagHintX = _bag.xPositionOnScreen;
			_bagHintY = preferredHintY;
			_bagHintMaxW = Math.Max(120, _panel.Right - _padX - _bagHintX);
		}
		else
		{
			_bagHintX = x0;
			_bagHintY = _done.Y + Math.Max(0, (_done.Height - Hearth.LineHeight(0.7f)) / 2);
			_bagHintMaxW = Math.Max(120, _done.X - x0 - 12);
		}

		int bannerY = actionRowBottom + (compact ? 4 : 8);
		int bannerMaxBottom = preferredHintY >= actionRowBottom + 6 ? _bagHintY - 4 : _bag.yPositionOnScreen - 28;
		int bannerH = Math.Min(compact ? 30 : 34, Math.Max(0, bannerMaxBottom - bannerY));
		_bannerRect = new Rectangle(x0, bannerY, innerW, bannerH);

		RebuildFocusChain();
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		allClickableComponents = new List<ClickableComponent>();

		ClickableComponent restockComp = new ClickableComponent(_restock, "restock") { myID = IdRestock };
		ClickableComponent closeComp = upperRightCloseButton!;
		closeComp.myID = IdClose;
		List<ClickableComponent> headerComps = new List<ClickableComponent> { restockComp, closeComp };

		List<ClickableComponent> slotComps = new List<ClickableComponent>(_slots.Length);
		for (int i = 0; i < _slots.Length; i++)
		{
			slotComps.Add(new ClickableComponent(_slots[i], "shelf_" + i) { myID = IdSlotBase + i });
		}

		List<ClickableComponent> priceRowComps = new List<ClickableComponent>();
		List<ClickableComponent> actionRowComps = new List<ClickableComponent>();
		if (Selected != null)
		{
			priceRowComps.Add(new ClickableComponent(_minus, "minus") { myID = IdMinus });
			priceRowComps.Add(new ClickableComponent(_plus, "plus") { myID = IdPlus });
			for (int i = 0; i < _presets.Length; i++)
			{
				priceRowComps.Add(new ClickableComponent(_presets[i], "preset_" + Presets[i]) { myID = IdPresetBase + i });
			}
			priceRowComps.Add(new ClickableComponent(_lock, "lock") { myID = IdLock });

			actionRowComps.Add(new ClickableComponent(_take, "take") { myID = IdTake });
			actionRowComps.Add(new ClickableComponent(_all, "all") { myID = IdAll });
		}

		List<ClickableComponent> bag = _bag.inventory;
		List<ClickableComponent> bagTop = bag.Take(12).ToList();
		List<ClickableComponent> bagBottom = bag.Count >= 36 ? bag.Skip(24).Take(12).ToList() : bag.Skip(Math.Max(0, bag.Count - 12)).ToList();
		ClickableComponent doneComp = new ClickableComponent(_done, "done") { myID = IdDone };

		restockComp.leftNeighborID = slotComps.Count > 0 ? slotComps[slotComps.Count - 1].myID : -1;
		restockComp.rightNeighborID = closeComp.myID;
		restockComp.upNeighborID = -1;
		restockComp.downNeighborID = slotComps.Count > 0 ? ClosestByX(slotComps, restockComp.bounds.Center.X).myID : IdDone;

		closeComp.leftNeighborID = restockComp.myID;
		closeComp.rightNeighborID = -1;
		closeComp.upNeighborID = -1;
		closeComp.downNeighborID = slotComps.Count > 0 ? ClosestByX(slotComps, closeComp.bounds.Center.X).myID : IdDone;

		for (int i = 0; i < slotComps.Count; i++)
		{
			slotComps[i].leftNeighborID = i > 0 ? slotComps[i - 1].myID : -1;
			slotComps[i].rightNeighborID = i + 1 < slotComps.Count ? slotComps[i + 1].myID : IdRestock;
			slotComps[i].upNeighborID = ClosestByX(headerComps, slotComps[i].bounds.Center.X).myID;
			slotComps[i].downNeighborID = priceRowComps.Count > 0
				? ClosestByX(priceRowComps, slotComps[i].bounds.Center.X).myID
				: (bagTop.Count > 0 ? ClosestByX(bagTop, slotComps[i].bounds.Center.X).myID : IdDone);
		}

		for (int i = 0; i < priceRowComps.Count; i++)
		{
			priceRowComps[i].leftNeighborID = i > 0 ? priceRowComps[i - 1].myID : -1;
			priceRowComps[i].rightNeighborID = i + 1 < priceRowComps.Count ? priceRowComps[i + 1].myID : -1;
			priceRowComps[i].upNeighborID = ClosestByX(slotComps, priceRowComps[i].bounds.Center.X).myID;
			priceRowComps[i].downNeighborID = actionRowComps.Count > 0
				? ClosestByX(actionRowComps, priceRowComps[i].bounds.Center.X).myID
				: (bagTop.Count > 0 ? ClosestByX(bagTop, priceRowComps[i].bounds.Center.X).myID : IdDone);
		}

		for (int i = 0; i < actionRowComps.Count; i++)
		{
			actionRowComps[i].leftNeighborID = i > 0 ? actionRowComps[i - 1].myID : -1;
			actionRowComps[i].rightNeighborID = i + 1 < actionRowComps.Count ? actionRowComps[i + 1].myID : -1;
			actionRowComps[i].upNeighborID = ClosestByX(priceRowComps, actionRowComps[i].bounds.Center.X).myID;
			actionRowComps[i].downNeighborID = bagTop.Count > 0 ? ClosestByX(bagTop, actionRowComps[i].bounds.Center.X).myID : IdDone;
		}

		foreach (ClickableComponent b in bagTop)
		{
			b.upNeighborID = actionRowComps.Count > 0
				? ClosestByX(actionRowComps, b.bounds.Center.X).myID
				: ClosestByX(slotComps, b.bounds.Center.X).myID;
		}
		foreach (ClickableComponent b in bagBottom)
		{
			b.downNeighborID = IdDone;
		}

		doneComp.leftNeighborID = -1;
		doneComp.rightNeighborID = -1;
		doneComp.upNeighborID = bagBottom.Count > 0 ? ClosestByX(bagBottom, doneComp.bounds.Center.X).myID : -1;
		doneComp.downNeighborID = -1;

		allClickableComponents.AddRange(headerComps);
		allClickableComponents.AddRange(slotComps);
		allClickableComponents.AddRange(priceRowComps);
		allClickableComponents.AddRange(actionRowComps);
		allClickableComponents.AddRange(bag);
		allClickableComponents.Add(doneComp);

		if (prevId >= 0)
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	private static ClickableComponent ClosestByX(List<ClickableComponent> row, int centerX)
	{
		ClickableComponent best = row[0];
		int bestDist = Math.Abs(best.bounds.Center.X - centerX);
		for (int i = 1; i < row.Count; i++)
		{
			int d = Math.Abs(row[i].bounds.Center.X - centerX);
			if (d < bestDist)
			{
				best = row[i];
				bestDist = d;
			}
		}
		return best;
	}

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			return;
		}
		currentlySnappedComponent = (_bag.inventory.Count > 0 ? _bag.inventory[0] : null) ?? allClickableComponents[0];
		snapCursorToCurrentSnappedComponent();
	}

	public override void applyMovementKey(int direction)
	{
		base.applyMovementKey(direction);
		performHoverAction(Game1.getMouseX(), Game1.getMouseY());
	}

	private bool CanStock(Item item) => MartShelves.Sellable(item) && _kind.Allows(MartShelves.Group((SObject)item));

	private Inventory Slots => MartShelves.Slots(_shelf);

	private SObject? Selected => _selected >= 0 && _selected < Slots.Count ? Slots[_selected] as SObject : null;

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds) => Layout();

	public override void receiveLeftClick(int x, int y, bool playSound = true) => Click(x, y, all: true);

	public override void receiveRightClick(int x, int y, bool playSound = true) => Click(x, y, all: false);

	private static double NowSeconds() => Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? Environment.TickCount64 / 1000.0;

	private static bool IsAltHeld()
		=> Game1.oldKBState.IsKeyDown(Keys.LeftAlt)
			|| Game1.oldKBState.IsKeyDown(Keys.RightAlt)
			|| Keyboard.GetState().IsKeyDown(Keys.LeftAlt)
			|| Keyboard.GetState().IsKeyDown(Keys.RightAlt);

	private void ClearPendingProtect()
	{
		_pendingProtectSlot = -1;
		_pendingProtectItemId = "";
		_pendingProtectTime = 0;
	}

	private void SetFeedback(string text, bool warning)
	{
		_feedback = text;
		_feedbackWarn = warning;
		_feedbackUntil = NowSeconds() + FeedbackDurationSec;
	}

	private int FindBagSlot(int x, int y)
	{
		List<ClickableComponent> comps = _bag.inventory;
		for (int i = 0; i < comps.Count; i++)
		{
			if (comps[i].containsPoint(x, y) && int.TryParse(comps[i].name, out int idx) && idx >= 0 && idx < _bag.actualInventory.Count)
			{
				return idx;
			}
		}
		return -1;
	}

	private void RefreshWorldDisplay()
	{
		if (Game1.currentLocation != null)
		{
			MartShelves.RefreshDisplay(Game1.currentLocation);
		}
	}

	private void ToggleLock(SObject item)
	{
		bool next = !MartShelves.IsLocked(item);
		MartShelves.SetLocked(item, next);
		RefreshWorldDisplay();
		Game1.playSound("smallSelect");
		SetFeedback(
			next
				? Tr.Get("mart.slotLocked", "已锁定 {{item}}（自动补货不会覆盖）", ("item", item.DisplayName))
				: Tr.Get("mart.slotUnlocked", "已解锁 {{item}}", ("item", item.DisplayName)),
			warning: false);
	}

	private void RestockShelf()
	{
		if (!Context.IsMainPlayer)
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("mart.hostOnly", "联机时仅房主可操作小超市货架与店务。"), warning: true);
			return;
		}
		if (MartService.IsShelfLocked(_shelf))
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("mart.shelfLocked", "这架货架已锁定，未自动补货"), warning: true);
			return;
		}
		bool hadSel = Selected != null;
		int placed = _mart != null
			? _mart.RestockSingleShelf(_shelf, RestockMode.ZoneTemp)
			: RestockSingleShelfFromStockroom(_shelf);
		RefreshWorldDisplay();
		if (Selected == null)
		{
			int firstStocked = Enumerable.Range(0, Slots.Count).FirstOrDefault(i => Slots[i] is SObject, -1);
			if (firstStocked >= 0)
			{
				_selected = firstStocked;
			}
		}
		if ((Selected != null) != hadSel)
		{
			RebuildFocusChain();
		}
		if (placed > 0)
		{
			Game1.playSound("woodyStep");
			string msg = Tr.Get("mart.restockShelfOk", "本架已补货 {{n}} 件", ("n", placed));
			SetFeedback(msg, warning: false);
			Hints.Hud(msg, 3000);
		}
		else
		{
			Game1.playSound("cancel");
			SetFeedback(Tr.Get("mart.restockShelfNone", "库房暂无适合本架的货，或货架已放满"), warning: true);
		}
	}

	private int RestockSingleShelfFromStockroom(Furniture shelf)
	{
		Inventory room = MartShelves.Stockroom();
		Inventory slots = MartShelves.Slots(shelf);
		for (int i = 0; i < slots.Count; i++)
		{
			if (slots[i] is SObject existing
				&& !MartShelves.IsLocked(existing)
				&& !shelf.modData.ContainsKey($"{MartService.ShelfLockKey}.{i}")
				&& MartShelves.Stage(shelf, existing) == Freshness.Expired)
			{
				slots[i] = null;
				room.Add(existing);
			}
		}

		List<SObject> candidates = room.OfType<SObject>()
			.Where(o => o.Stack > 0 && MartShelves.Sellable(o) && !MartShelves.IsLocked(o))
			.OrderByDescending(o => Goods.Prefers(MartShelves.Group(o)) != Temps.Ambient ? 1 : 0)
			.ThenByDescending(MartShelves.UnitPrice)
			.ToList();

		int placed = 0;
		foreach (SObject item in candidates)
		{
			string group = MartShelves.Group(item);
			string wantTemp = Goods.Prefers(group);
			if (!_kind.Allows(group) || MartShelves.Stage(shelf, item) == Freshness.Expired)
			{
				continue;
			}
			if (wantTemp != Temps.Ambient && _kind.Temp != wantTemp)
			{
				continue;
			}
			int n = AddToUnlockedShelfSlots(shelf, item, item.Stack);
			if (n > 0)
			{
				item.Stack -= n;
				placed += n;
				if (item.Stack <= 0)
				{
					room.Remove(item);
				}
			}
		}
		room.RemoveEmptySlots();
		return placed;
	}

	private int AddToUnlockedShelfSlots(Furniture shelf, SObject item, int qty)
	{
		Inventory slots = MartShelves.Slots(shelf);
		SObject one = (SObject)item.getOne();
		MartShelves.Tag(one, item.modData.TryGetValue(MartShelves.OriginKey, out string? o) ? o : Origins.Supplier);
		if (item.modData.TryGetValue(MartShelves.StockedKey, out string? stocked))
		{
			one.modData[MartShelves.StockedKey] = stocked;
		}
		if (item.modData.TryGetValue(MartShelves.PriceKey, out string? pct))
		{
			one.modData[MartShelves.PriceKey] = pct;
		}
		int left = qty;
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (shelf.modData.ContainsKey($"{MartService.ShelfLockKey}.{i}"))
			{
				continue;
			}
			if (slots[i] is SObject s && !MartShelves.IsLocked(s) && s.canStackWith(one)
				&& MartShelves.StockedDay(s) == MartShelves.StockedDay(one) && s.Stack < _kind.PerSlot)
			{
				int n = Math.Min(left, _kind.PerSlot - s.Stack);
				s.Stack += n;
				left -= n;
			}
		}
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (slots[i] == null && !shelf.modData.ContainsKey($"{MartService.ShelfLockKey}.{i}"))
			{
				SObject s = (SObject)one.getOne();
				foreach (KeyValuePair<string, string> kv in one.modData.Pairs)
				{
					s.modData[kv.Key] = kv.Value;
				}
				s.Stack = Math.Min(left, _kind.PerSlot);
				if (!s.modData.ContainsKey(MartShelves.PriceKey))
				{
					MartShelves.SetPercent(s, 100);
				}
				slots[i] = s;
				left -= s.Stack;
			}
		}
		return qty - left;
	}

	private void ApplyPercent(SObject sel, int newPct)
	{
		MartShelves.SetPercent(sel, newPct);
		RefreshWorldDisplay();
		Game1.playSound("smallSelect");
	}

	private void Click(int x, int y, bool all)
	{
		if (all && upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y))
		{
			exitThisMenu();
			return;
		}
		if (all && _restock.Contains(x, y))
		{
			ClearPendingProtect();
			RestockShelf();
			return;
		}
		for (int i = 0; i < _slots.Length; i++)
		{
			if (_slots[i].Contains(x, y))
			{
				ClearPendingProtect();
				bool hadSel = Selected != null;
				_selected = i;
				if ((Selected != null) != hadSel)
				{
					RebuildFocusChain();
				}
				if (all && IsAltHeld() && i < Slots.Count && Slots[i] is SObject slotObj)
				{
					ToggleLock(slotObj);
				}
				else
				{
					Game1.playSound("smallSelect");
				}
				return;
			}
		}

		int bagSlot = FindBagSlot(x, y);
		if ((bagSlot >= 0 ? _bag.actualInventory[bagSlot] : _bag.getItemAt(x, y)) is SObject item && CanStock(item))
		{
			if (MartShelves.IsAutoProtected(item))
			{
				double now = NowSeconds();
				string qid = item.QualifiedItemId ?? "";
				bool confirmed = _pendingProtectSlot == bagSlot
					&& string.Equals(_pendingProtectItemId, qid, StringComparison.Ordinal)
					&& now - _pendingProtectTime <= ProtectConfirmWindowSec;
				if (!confirmed)
				{
					_pendingProtectSlot = bagSlot;
					_pendingProtectItemId = qid;
					_pendingProtectTime = now;
					Game1.playSound("cancel");
					SetFeedback(Tr.Get("mart.protectConfirm", "珍稀/高价物品，再点一次确认上架"), warning: true);
					return;
				}
			}
			ClearPendingProtect();

			int n = MartShelves.Add(_shelf, item, all ? item.Stack : 1, Origins.Farm);
			if (n > 0)
			{
				bool hadSel = Selected != null;
				item.Stack -= n;
				if (item.Stack <= 0)
				{
					Game1.player.removeItemFromInventory(item);
				}
				Game1.playSound("woodyStep");
				_selected = Math.Max(0, Enumerable.Range(0, Slots.Count).LastOrDefault(i => Slots[i] is SObject s && s.canStackWith(item)));
				if ((Selected != null) != hadSel)
				{
					RebuildFocusChain();
				}
				RefreshWorldDisplay();
			}
			else
			{
				Game1.playSound("cancel");
				string fullMsg = Tr.Get("mart.shelfFull", "{{shelf}}放满了。", ("shelf", MartService.ShelfName(_shelf)));
				SetFeedback(fullMsg, warning: true);
				Hints.Hud(fullMsg);
			}
			return;
		}

		ClearPendingProtect();
		SObject? sel = Selected;
		int pct = sel == null ? 100 : MartShelves.Percent(sel);
		if (sel != null && _minus.Contains(x, y) && pct > 50)
		{
			ApplyPercent(sel, pct - 10);
		}
		else if (sel != null && _plus.Contains(x, y) && pct < 200)
		{
			ApplyPercent(sel, pct + 10);
		}
		else if (sel != null)
		{
			for (int i = 0; i < _presets.Length; i++)
			{
				if (_presets[i].Contains(x, y))
				{
					ApplyPercent(sel, Presets[i]);
					return;
				}
			}
			if (_lock.Contains(x, y))
			{
				ToggleLock(sel);
			}
			else if (_take.Contains(x, y))
			{
				SObject? taken = MartShelves.Take(_shelf, _selected, sel.Stack);
				if (taken != null)
				{
					MartShelves.Untag(taken);
					if (!Game1.player.addItemToInventoryBool(taken))
					{
						Game1.createItemDebris(taken, Game1.player.getStandingPosition(), -1);
					}
					bool slotEmptied = Selected == null;
					if (slotEmptied && _selected >= 0 && _selected < _slots.Length)
					{
						currentlySnappedComponent = getComponentWithID(IdSlotBase + _selected);
					}
					RebuildFocusChain();
					if (slotEmptied && Game1.options.gamepadControls && Game1.options.SnappyMenus && currentlySnappedComponent != null)
					{
						snapCursorToCurrentSnappedComponent();
					}
					RefreshWorldDisplay();
					Game1.playSound("pickUpItem");
				}
			}
			else if (_all.Contains(x, y))
			{
				foreach (SObject o in MartShelves.Goods(_shelf))
				{
					MartShelves.SetPercent(o, pct);
				}
				RefreshWorldDisplay();
				Game1.playSound("smallSelect");
			}
			else if (_done.Contains(x, y) || !_panel.Contains(x, y))
			{
				exitThisMenu();
			}
		}
		else if (_done.Contains(x, y) || !_panel.Contains(x, y))
		{
			exitThisMenu();
		}
	}

	protected override void cleanupBeforeExit()
	{
		RefreshWorldDisplay();
		base.cleanupBeforeExit();
	}

	public override void receiveKeyPress(Keys key)
	{
		if (key == Keys.Escape || Game1.options.doesInputListContain(Game1.options.menuButton, key))
		{
			exitThisMenu();
		}
		else if (key is Keys.Left or Keys.A)
		{
			Click(_minus.Center.X, _minus.Center.Y, all: true);
		}
		else if (key is Keys.Right or Keys.D)
		{
			Click(_plus.Center.X, _plus.Center.Y, all: true);
		}
		else if (key == Keys.L && Selected is SObject sel)
		{
			ToggleLock(sel);
		}
		else if (key == Keys.R)
		{
			RestockShelf();
		}
	}

	public override void receiveGamePadButton(Buttons b)
	{
		if (b == Buttons.B)
		{
			exitThisMenu();
		}
		else if (b == Buttons.LeftShoulder)
		{
			bool hadSel = Selected != null;
			_selected = (_selected + _kind.Slots - 1) % _kind.Slots;
			if ((Selected != null) != hadSel)
			{
				RebuildFocusChain();
			}
			Game1.playSound("smallSelect");
		}
		else if (b == Buttons.RightShoulder)
		{
			bool hadSel = Selected != null;
			_selected = (_selected + 1) % _kind.Slots;
			if ((Selected != null) != hadSel)
			{
				RebuildFocusChain();
			}
			Game1.playSound("smallSelect");
		}
		else if ((b == Buttons.X || b == Buttons.LeftTrigger) && Selected is SObject sel)
		{
			ToggleLock(sel);
		}
		else if (b == Buttons.Y)
		{
			RestockShelf();
		}
	}

	public override void performHoverAction(int x, int y)
	{
		_hover = _bag.getItemAt(x, y) is Item i ? i.DisplayName : "";
		_bag.hover(x, y, null);
		upperRightCloseButton?.tryHover(x, y);
	}

	private (PriceSafetyResult Result, int CapPct) EvaluateSafety(SObject item)
	{
		int pct = MartShelves.Percent(item);
		string group = MartShelves.Group(item);
		string stage = MartShelves.Stage(_shelf, item);
		double demand = Market.For(Game1.Date.TotalDays, Game1.seasonIndex, Game1.isRaining).Of(group)
			* SeasonalPromoRules.DemandBoost(Game1.currentSeason ?? "spring", Game1.dayOfMonth, group);
		double tolerance = Origins.Premium(MartShelves.Origin(item), group);
		int hostility = 0;

		if (_mart?.State is MartState st)
		{
			ShopType type = ShopTypes.Get(st.ShopType);
			int level = ShopTypes.Level(st.Xp);
			tolerance += ShopTypes.Tolerance(type, group, level);
			if (_mart.ActiveSeasonalPromo() is SeasonalPromo sp && sp.BoostGroups.Contains(group))
			{
				tolerance += 0.08;
			}
			hostility = st.PierreHostility;
		}

		double toleranceCap = 1.10 + tolerance;
		PriceSafetyResult res = PriceGuardRules.Evaluate(pct, toleranceCap, stage, demand, hostility);
		return (res, (int)Math.Round(toleranceCap * 100.0));
	}

	private SObject? HoveredShelfItem(int mx, int my)
	{
		Inventory slots = Slots;
		for (int i = 0; i < _slots.Length && i < slots.Count; i++)
		{
			if (_slots[i].Contains(mx, my) && slots[i] is SObject o)
			{
				return o;
			}
		}
		return null;
	}

	public override void draw(SpriteBatch b)
	{
		double now = NowSeconds();
		if (_pendingProtectSlot >= 0 && now - _pendingProtectTime > ProtectConfirmWindowSec)
		{
			ClearPendingProtect();
		}

		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.4f);
		Hearth.WoodFrame(b, _panel);
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		int innerW = _panel.Width - _padX * 2;
		int titleMaxW = Math.Max(120, _restock.X - (_panel.X + _padX) - 12);

		Hearth.InkBold(b, Hearth.Truncate(MartService.ShelfName(_shelf), titleMaxW), new Vector2(_panel.X + _padX, _titleY), Hearth.Quill);
		Hearth.PressPlate(b, _restock, Hearth.Truncate(Tr.Get("mart.restockShelf", "本架补货"), _restock.Width - 14, 0.78f), primary: true, hover: _restock.Contains(mx, my), scale: 0.78f);
		upperRightCloseButton?.draw(b);

		string groups = _kind.Groups.Length == Goods.All.Length ? Tr.Get("mart.anyGoods", "什么都能放") : string.Join(Tr.Get("list.sep", "、"), _kind.Groups.Select(MartNames.Group));
		string info = Tr.Get("mart.shelfInfo", "{{temp}} · {{slots}} 格，每格 {{per}} 件 · {{groups}}", ("temp", MartNames.Temp(_kind.Temp)), ("slots", _kind.Slots), ("per", _kind.PerSlot), ("groups", groups));
		Hearth.Ink(b, Hearth.Truncate(info, innerW, 0.75f), new Vector2(_panel.X + _padX, _infoY), Hearth.QuillSoft, 0.75f);

		Texture2D atlas = EnsureBadgeAtlas(b.GraphicsDevice);
		Inventory slots = Slots;
		for (int i = 0; i < _slots.Length; i++)
		{
			Rectangle r = _slots[i];
			Hearth.CardSlip(b, r, highlight: i == _selected);
			if (i < slots.Count && slots[i] is SObject o)
			{
				o.drawInMenu(b, new Vector2(r.X + (r.Width - 64) / 2, r.Y + Math.Max(2, (r.Height - 64) / 2)), r.Width < 76 ? r.Width / 76f : 1f);
				if (MartShelves.IsAutoProtected(o))
				{
					b.Draw(atlas, new Rectangle(r.X + 4, r.Y + 4, 16, 16), new Rectangle(BadgeSize, 0, BadgeSize, BadgeSize), Color.White);
				}
				if (MartShelves.IsLocked(o))
				{
					b.Draw(atlas, new Rectangle(r.Right - 20, r.Y + 4, 16, 16), new Rectangle(0, 0, BadgeSize, BadgeSize), Color.White);
				}
				string stage = MartShelves.Stage(_shelf, o);
				Color c = stage == Freshness.Expired ? Hearth.Berry : stage == Freshness.Near ? Hearth.Rust : Hearth.LeafDeep;
				int labelW = r.Width + 4;
				Rectangle stageRect = new Rectangle(r.X - 2, r.Bottom + 1, labelW, _slotLabelLineH);
				Rectangle priceRect = new Rectangle(r.X - 2, r.Bottom + _slotLabelLine2Offset, labelW, _slotLabelLineH);
				Hearth.InkMiddle(b, Hearth.Truncate(MartNames.Stage(stage), labelW, 0.6f), stageRect, c, 0.6f);
				Hearth.InkMiddle(b, Hearth.Truncate(MartShelves.UnitPrice(o) + "g", labelW, 0.6f), priceRect, Hearth.QuillSoft, 0.6f);
			}
		}

		SObject? sel = Selected;
		SObject? evalItem = HoveredShelfItem(mx, my) ?? sel;
		if (sel != null)
		{
			string stage = MartShelves.Stage(_shelf, sel);
			int days = Game1.Date.TotalDays - MartShelves.StockedDay(sel);
			string temp = MartShelves.WrongTemp(_shelf, sel) ? Tr.Get("mart.wrongTemp", " · 该放{{temp}}，坏得快、评价会差", ("temp", MartNames.Temp(Goods.Prefers(MartShelves.Group(sel))))) : "";
			string slotLine = Tr.Get("mart.slotLine", "{{item}} ×{{n}} · {{origin}} · 上架 {{days}} 天（{{stage}}）{{temp}}", ("item", sel.DisplayName), ("n", sel.Stack), ("origin", MartNames.Origin(MartShelves.Origin(sel))), ("days", days), ("stage", MartNames.Stage(stage)), ("temp", temp));
			Hearth.Ink(b, Hearth.Truncate(slotLine, innerW, 0.8f), new Vector2(_panel.X + _padX, _detailY), temp.Length > 0 ? Hearth.Rust : Hearth.Quill, 0.8f);

			int pct = MartShelves.Percent(sel);
			Hearth.PressPlate(b, _minus, "-10%", hover: _minus.Contains(mx, my), disabled: pct <= 50, scale: 0.78f);
			Rectangle readout = new Rectangle(_minus.Right, _minus.Y, Math.Max(40, _plus.X - _minus.Right), _minus.Height);
			string pctText = Hearth.Truncate(Tr.Get("mart.pricePct", "{{price}}g（{{pct}}%）", ("price", MartShelves.UnitPrice(sel)), ("pct", pct)), Math.Max(40, readout.Width - 8), 0.78f);
			Hearth.InkMiddle(b, pctText, readout, pct > 130 ? Hearth.Rust : pct < 90 ? Hearth.LeafDeep : Hearth.Quill, 0.78f);
			Hearth.PressPlate(b, _plus, "+10%", hover: _plus.Contains(mx, my), disabled: pct >= 200, scale: 0.78f);

			for (int i = 0; i < Presets.Length; i++)
			{
				bool active = pct == Presets[i];
				Hearth.PressPlate(b, _presets[i], Presets[i] + "%", primary: active, hover: _presets[i].Contains(mx, my), scale: 0.72f);
			}

			bool locked = MartShelves.IsLocked(sel);
			string lockLabel = locked ? Tr.Get("mart.unlockSlot", "解锁") : Tr.Get("mart.lockSlot", "锁定");
			Hearth.PressPlate(b, _lock, Hearth.Truncate(lockLabel, _lock.Width - 14, 0.75f), primary: locked, hover: _lock.Contains(mx, my), scale: 0.75f);

			Hearth.PressPlate(b, _take, Hearth.Truncate(Tr.Get("mart.takeBack", "取下"), _take.Width - 14, 0.78f), hover: _take.Contains(mx, my), scale: 0.78f);
			Hearth.PressPlate(b, _all, Hearth.Truncate(Tr.Get("mart.priceAll", "整架都按这个价"), _all.Width - 14, 0.75f), hover: _all.Contains(mx, my), scale: 0.75f);
		}
		else
		{
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("mart.slotEmpty", "空格子。点下面背包里的东西上架（右键只放一个）。"), innerW, 0.8f), new Vector2(_panel.X + _padX, _detailY), Hearth.QuillSoft, 0.8f);
		}

		if (evalItem != null)
		{
			Rectangle badgeBox = sel != null
				? _safetyRect
				: new Rectangle(_panel.X + _padX, _safetyRect.Y, innerW, _safetyRect.Height);
			DrawSafetyIndicator(b, badgeBox, evalItem);
		}

		DrawBanner(b, now);

		Hearth.Ink(b, Hearth.Truncate(Tr.Get("mart.bagHint", "背包（亮着的是这个货架能放的）"), _bagHintMaxW, 0.7f), new Vector2(_bagHintX, _bagHintY), Hearth.QuillSoft, 0.7f);
		_bag.draw(b);
		DrawBagProtections(b, atlas);

		Hearth.PressPlate(b, _done, Hearth.Truncate(Tr.Get("mart.done", "好"), _done.Width - 16), primary: true, hover: _done.Contains(mx, my));
		if (_hover.Length > 0)
		{
			drawHoverText(b, _hover, Game1.smallFont);
		}
		drawMouse(b);
	}

	private void DrawSafetyIndicator(SpriteBatch b, Rectangle area, SObject item)
	{
		if (area.Width < 120 || area.Height < 24)
		{
			return;
		}
		(PriceSafetyResult safety, int capPct) = EvaluateSafety(item);
		int pct = MartShelves.Percent(item);

		string tierText;
		Color tierFill;
		Color tierInk;
		int activeSegment;
		if (safety.Level >= 2)
		{
			tierText = Tr.Get("mart.safety.danger", "暴利劝退");
			tierFill = new Color(254, 224, 218);
			tierInk = Hearth.Berry;
			activeSegment = 3;
		}
		else if (safety.Level == 1)
		{
			tierText = Tr.Get("mart.safety.high", "偏贵滞销");
			tierFill = Hearth.AmberPale;
			tierInk = new Color(172, 92, 12);
			activeSegment = 2;
		}
		else if (pct <= 90)
		{
			tierText = Tr.Get("mart.safety.promo", "特惠促流");
			tierFill = Hearth.LeafPale;
			tierInk = Hearth.LeafDeep;
			activeSegment = 0;
		}
		else
		{
			tierText = Tr.Get("mart.safety.fair", "公道热销");
			tierFill = Hearth.LeafPale;
			tierInk = Hearth.LeafDeep;
			activeSegment = 1;
		}

		Hearth.Bordered(b, area, Hearth.Slip, Hearth.SlipEdge, radius: 6, thickness: 2);

		int pillW = Math.Min(area.Width - 12, Hearth.TagWidth(tierText, 0.72f));
		Rectangle pill = new Rectangle(area.X + 6, area.Y + (area.Height - (Hearth.LineHeight(0.72f) + 6)) / 2, pillW, Hearth.LineHeight(0.72f) + 6);
		Hearth.FillRounded(b, pill, tierFill, 6);
		Hearth.InkMiddle(b, tierText, pill, tierInk, 0.72f);

		int meterX = pill.Right + 8;
		int segW = 10;
		int segGap = 3;
		int meterW = segW * 4 + segGap * 3;
		if (meterX + meterW + 8 <= area.Right)
		{
			int segY = area.Center.Y - 4;
			Color[] segColors =
			{
				Hearth.Leaf,
				Hearth.Leaf,
				Hearth.Amber,
				Hearth.Berry
			};
			for (int s = 0; s < 4; s++)
			{
				Color sc = s == activeSegment ? segColors[s] : segColors[s] * 0.28f;
				Hearth.Fill(b, new Rectangle(meterX + s * (segW + segGap), segY, segW, 8), sc);
			}
			meterX += meterW + 10;
		}

		int textAvail = area.Right - meterX - 8;
		if (textAvail >= 48)
		{
			string info = Tr.Get("mart.safety.tolLine", "容忍 <={{cap}}% · {{summary}}", ("cap", capPct), ("summary", safety.Summary));
			float textScale = 0.68f;
			while (textScale > 0.56f && Hearth.Width(info, textScale) > textAvail)
			{
				textScale -= 0.02f;
			}
			Hearth.Ink(b, Hearth.Truncate(info, textAvail, textScale), new Vector2(meterX, area.Center.Y - Hearth.LineHeight(textScale) / 2), tierInk, textScale);
		}
	}

	private void DrawBanner(SpriteBatch b, double now)
	{
		if (_bannerRect.Height < 22)
		{
			return;
		}
		if (_pendingProtectSlot >= 0)
		{
			Hearth.Bordered(b, _bannerRect, new Color(254, 224, 218), Hearth.Berry, radius: 6, thickness: 2);
			Hearth.InkMiddle(b, Hearth.Truncate(Tr.Get("mart.protectConfirm", "珍稀/高价物品，再点一次确认上架"), _bannerRect.Width - 16, 0.76f), _bannerRect, Hearth.Berry, 0.76f);
			return;
		}
		if (_feedback.Length > 0 && now <= _feedbackUntil)
		{
			Color bg = _feedbackWarn ? Hearth.AmberPale : Hearth.LeafPale;
			Color border = _feedbackWarn ? Hearth.Rust : Hearth.LeafDeep;
			Hearth.Bordered(b, _bannerRect, bg, border, radius: 6, thickness: 2);
			Hearth.InkMiddle(b, Hearth.Truncate(_feedback, _bannerRect.Width - 16, 0.74f), _bannerRect, border, 0.74f);
			return;
		}
		string hint = Tr.Get("mart.shelfQuickHint", "Alt+左键 挂锁防补货覆盖 · 右键单件上架");
		Hearth.Ink(b, Hearth.Truncate(hint, _bannerRect.Width, 0.68f), new Vector2(_bannerRect.X, _bannerRect.Center.Y - Hearth.LineHeight(0.68f) / 2), Hearth.QuillPale, 0.68f);
	}

	private void DrawBagProtections(SpriteBatch b, Texture2D atlas)
	{
		List<ClickableComponent> comps = _bag.inventory;
		for (int i = 0; i < comps.Count; i++)
		{
			if (!int.TryParse(comps[i].name, out int idx) || idx < 0 || idx >= _bag.actualInventory.Count)
			{
				continue;
			}
			if (_bag.actualInventory[idx] is not SObject item || !CanStock(item) || !MartShelves.IsAutoProtected(item))
			{
				continue;
			}
			Rectangle r = comps[i].bounds;
			b.Draw(atlas, new Rectangle(r.Right - 18, r.Y + 2, 16, 16), new Rectangle(BadgeSize, 0, BadgeSize, BadgeSize), Color.White);
			if (_pendingProtectSlot == idx)
			{
				Hearth.HLine(b, r.X + 2, r.Y + 2, r.Width - 4, Hearth.Berry, 2);
				Hearth.HLine(b, r.X + 2, r.Bottom - 4, r.Width - 4, Hearth.Berry, 2);
				Hearth.VLine(b, r.X + 2, r.Y + 2, r.Height - 4, Hearth.Berry, 2);
				Hearth.VLine(b, r.Right - 4, r.Y + 2, r.Height - 4, Hearth.Berry, 2);
			}
		}
	}

	private static Texture2D EnsureBadgeAtlas(GraphicsDevice gd)
	{
		if (_badgeAtlas != null && !_badgeAtlas.IsDisposed && ReferenceEquals(_badgeDevice, gd))
		{
			return _badgeAtlas;
		}
		_badgeAtlas?.Dispose();
		_badgePixels ??= BuildBadgeAtlasPixels();
		Texture2D tex = new Texture2D(gd, BadgeSize * 2, BadgeSize);
		tex.SetData(_badgePixels);
		_badgeAtlas = tex;
		_badgeDevice = gd;
		return tex;
	}

	private static Color[] BuildBadgeAtlasPixels()
	{
		const int w = BadgeSize * 2;
		Color[] px = new Color[w * BadgeSize];

		// 0: 金挂锁
		Blit8x8(px, w, 0, new Dictionary<char, Color>
		{
			['d'] = new Color(78, 42, 16),
			['s'] = new Color(244, 232, 206),
			['g'] = new Color(242, 188, 48),
			['y'] = new Color(255, 236, 132),
			['k'] = new Color(64, 32, 14)
		},
		"..dddd..",
		".dssssd.",
		".ds..sd.",
		"dddddddd",
		"dygggggd",
		"dggkkggd",
		"dggkkggd",
		"dddddddd");

		// 1: 银金防误卖保护盾牌
		Blit8x8(px, w, 1, new Dictionary<char, Color>
		{
			['d'] = new Color(88, 46, 18),
			['b'] = new Color(236, 178, 62),
			['w'] = new Color(255, 242, 198),
			['g'] = new Color(246, 200, 74)
		},
		".dddddd.",
		"dwwbbbbd",
		"dwggggbd",
		"dwgbbgbd",
		"dbbbbbbd",
		".dbbbbd.",
		"..dbbd..",
		"...dd...");

		return px;
	}

	private static void Blit8x8(Color[] dest, int atlasWidth, int index, Dictionary<char, Color> palette, params string[] rows)
	{
		int x0 = index * BadgeSize;
		for (int y = 0; y < BadgeSize && y < rows.Length; y++)
		{
			string row = rows[y];
			for (int x = 0; x < BadgeSize && x < row.Length; x++)
			{
				if (palette.TryGetValue(row[x], out Color c))
				{
					dest[y * atlasWidth + x0 + x] = c;
				}
			}
		}
	}
}
