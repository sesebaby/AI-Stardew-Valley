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
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Store;

/// <summary>
/// 盲盒打包台：上面 12 个格子放奖品（点背包里的东西放进来，整摞算一件，右键只放一个；点格子拿回去），
/// 中间定每盒的价、看这一批会打成哪种盒子（福袋、一番赏、黑心）、为什么，下面是背包。打包后每件是一盒，盒子进背包。
/// </summary>
public sealed class PackingMenu : IClickableMenu
{
	private static readonly int[] Steps = { -100, -10, 10, 100 };

	private const int IdSlotBase = 1000, IdStepBase = 1100, IdEven = 1110, IdPack = 1200, IdDone = 1201;

	private readonly BlindBoxService _boxes;

	private readonly List<Item> _prizes = new List<Item>();

	private InventoryMenu _bag = null!;

	private Rectangle _panel, _pack, _done, _even;

	private Rectangle[] _slots = Array.Empty<Rectangle>();

	private Rectangle[] _steps = Array.Empty<Rectangle>();

	private List<string> _howtoLines = new List<string>();

	private int _padX = 40, _titleY, _stockY, _howtoY, _statsY, _verdictY, _bagHintY;

	private int _price;

	private bool _priced;

	private string _hover = "";

	public PackingMenu(BlindBoxService boxes)
	{
		_boxes = boxes;
		Layout();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	private void Layout()
	{
		int w = Math.Max(780, Math.Min(1000, Game1.uiViewport.Width - 24));
		int h = Math.Max(520, Math.Min(800, Game1.uiViewport.Height - 24));
		_panel = new Rectangle((Game1.uiViewport.Width - w) / 2, (Game1.uiViewport.Height - h) / 2, w, h);
		xPositionOnScreen = _panel.X;
		yPositionOnScreen = _panel.Y;
		width = w;
		height = h;

		bool compact = h < 700;
		_padX = w < 900 ? 24 : 40;
		int innerW = w - _padX * 2;
		int lineH = Math.Max(22, Hearth.LineHeight(0.72f));

		// 标题与库存分成两行，避免德/俄语撞车；说明按宽折行并限制行数。
		_titleY = _panel.Y + (compact ? 16 : 22);
		_stockY = _titleY + (compact ? 26 : 32);
		_howtoY = _stockY + (compact ? 22 : 26);
		List<string> rawHowto = Hearth.WrapLines(Tr.Get("blindbox.howto", "点背包里的东西放进来，一件一盒（整摞算一件，右键只放一个），定好每盒的价再打包。"), innerW, 0.72f);
		int maxHowto = compact ? 1 : 2;
		_howtoLines = ClampLines(rawHowto, maxHowto, innerW, 0.72f);
		int howtoBottom = _howtoY + _howtoLines.Count * lineH;

		// 奖品槽位。
		int gap = compact ? 6 : 8;
		int size = Math.Clamp((innerW - gap * (BoxRules.MaxPrizes - 1)) / BoxRules.MaxPrizes, 44, compact ? 58 : 66);
		int rowW = BoxRules.MaxPrizes * (size + gap) - gap;
		int sx = _panel.X + (w - rowW) / 2;
		int slotsTop = howtoBottom + (compact ? 6 : 10);
		_slots = Enumerable.Range(0, BoxRules.MaxPrizes).Select(i => new Rectangle(sx + i * (size + gap), slotsTop, size, size)).ToArray();

		// 底部按钮与背包自底向上排，提示文字留出 >= 68px 净空，绝不撞上 InventoryMenu 顶行红色数字 1 2 3 4。
		int doneW = Math.Max(120, (int)Hearth.Width(Tr.Get("mart.done", "好")) + 36);
		int packW = Math.Max(150, (int)Hearth.Width(Tr.Get("blindbox.pack", "打包")) + 36);
		int btnH = compact ? 44 : 48;
		_done = new Rectangle(_panel.Right - _padX - doneW, _panel.Bottom - 16 - btnH, doneW, btnH);
		_pack = new Rectangle(_done.X - 12 - packW, _done.Y, packW, btnH);
		int bagW = 12 * 64;
		int bagY = _done.Y - 3 * 64 - 22;
		_bag = new InventoryMenu(_panel.X + (w - bagW) / 2, bagY, playerInventory: true, highlightMethod: BlindBoxService.Packable);
		_bagHintY = _bag.yPositionOnScreen - 68;

		// 中部统计、调价与判定区按可用高度排版。
		_statsY = _slots[0].Bottom + (compact ? 6 : 10);
		int priceBtnH = compact ? 40 : 46;
		int row = _statsY + (compact ? 26 : 32);
		int stepBig = compact ? 72 : 80;
		int stepSmall = compact ? 64 : 72;
		int evenDesired = Math.Max(120, (int)Hearth.Width(Tr.Get("blindbox.fairPrice", "按均价"), 0.75f) + 32);
		int priceReadoutW = Math.Clamp(innerW - (stepBig + stepSmall) * 2 - Math.Min(220, evenDesired) - 36, 148, 210);
		int x0 = _panel.X + _padX;
		_steps = new[]
		{
			new Rectangle(x0, row, stepBig, priceBtnH),
			new Rectangle(x0 + stepBig + 6, row, stepSmall, priceBtnH),
			new Rectangle(x0 + stepBig + 6 + stepSmall + priceReadoutW, row, stepSmall, priceBtnH),
			new Rectangle(x0 + stepBig + 6 + stepSmall + priceReadoutW + stepSmall + 6, row, stepBig, priceBtnH)
		};
		int evenX = _steps[3].Right + 14;
		int evenRoom = Math.Max(84, _panel.Right - _padX - evenX);
		int evenW = Math.Min(220, Math.Min(evenRoom, Math.Max(120, evenDesired)));
		if (evenW > evenRoom)
		{
			evenW = evenRoom;
		}
		_even = new Rectangle(evenX, row, evenW, priceBtnH);
		_verdictY = row + priceBtnH + (compact ? 6 : 10);

		RebuildFocusChain();
	}

	private static List<string> ClampLines(List<string> lines, int maxLines, int maxWidth, float scale)
	{
		if (lines.Count <= maxLines)
		{
			return lines;
		}
		List<string> res = lines.Take(maxLines - 1).ToList();
		string tail = string.Join(" ", lines.Skip(maxLines - 1));
		res.Add(Hearth.Truncate(tail, maxWidth, scale));
		return res;
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		allClickableComponents = new List<ClickableComponent>();

		List<ClickableComponent> slotComps = new List<ClickableComponent>(_slots.Length);
		for (int i = 0; i < _slots.Length; i++)
		{
			slotComps.Add(new ClickableComponent(_slots[i], "prize_" + i) { myID = IdSlotBase + i });
		}

		List<ClickableComponent> priceComps = new List<ClickableComponent>();
		if (_prizes.Count > 0)
		{
			for (int i = 0; i < _steps.Length; i++)
			{
				priceComps.Add(new ClickableComponent(_steps[i], "step_" + i) { myID = IdStepBase + i });
			}
			priceComps.Add(new ClickableComponent(_even, "even") { myID = IdEven });
		}

		List<ClickableComponent> bag = _bag.inventory;
		List<ClickableComponent> bagTop = bag.Take(12).ToList();
		List<ClickableComponent> bagBottom = bag.Count >= 36 ? bag.Skip(24).Take(12).ToList() : bag.Skip(Math.Max(0, bag.Count - 12)).ToList();

		ClickableComponent packComp = new ClickableComponent(_pack, "pack") { myID = IdPack };
		ClickableComponent doneComp = new ClickableComponent(_done, "done") { myID = IdDone };
		List<ClickableComponent> bottomComps = new List<ClickableComponent> { packComp, doneComp };

		// 奖品格横向 + 向下连接。
		for (int i = 0; i < slotComps.Count; i++)
		{
			slotComps[i].leftNeighborID = i > 0 ? slotComps[i - 1].myID : -1;
			slotComps[i].rightNeighborID = i + 1 < slotComps.Count ? slotComps[i + 1].myID : -1;
			slotComps[i].upNeighborID = -1;
			slotComps[i].downNeighborID = priceComps.Count > 0
				? ClosestByX(priceComps, slotComps[i].bounds.Center.X).myID
				: (bagTop.Count > 0 ? ClosestByX(bagTop, slotComps[i].bounds.Center.X).myID : IdPack);
		}

		// 调价行横向 + 上下连接。
		for (int i = 0; i < priceComps.Count; i++)
		{
			priceComps[i].leftNeighborID = i > 0 ? priceComps[i - 1].myID : -1;
			priceComps[i].rightNeighborID = i + 1 < priceComps.Count ? priceComps[i + 1].myID : -1;
			priceComps[i].upNeighborID = ClosestByX(slotComps, priceComps[i].bounds.Center.X).myID;
			priceComps[i].downNeighborID = bagTop.Count > 0 ? ClosestByX(bagTop, priceComps[i].bounds.Center.X).myID : IdPack;
		}

		// 背包顶行向上连调价行（或奖品格），底行向下连打包/完成。
		foreach (ClickableComponent b in bagTop)
		{
			b.upNeighborID = priceComps.Count > 0
				? ClosestByX(priceComps, b.bounds.Center.X).myID
				: ClosestByX(slotComps, b.bounds.Center.X).myID;
		}
		foreach (ClickableComponent b in bagBottom)
		{
			b.downNeighborID = ClosestByX(bottomComps, b.bounds.Center.X).myID;
		}

		// 打包与完成按钮。
		packComp.leftNeighborID = -1;
		packComp.rightNeighborID = IdDone;
		packComp.upNeighborID = bagBottom.Count > 0 ? ClosestByX(bagBottom, packComp.bounds.Center.X).myID : -1;
		packComp.downNeighborID = -1;
		doneComp.leftNeighborID = IdPack;
		doneComp.rightNeighborID = -1;
		doneComp.upNeighborID = bagBottom.Count > 0 ? ClosestByX(bagBottom, doneComp.bounds.Center.X).myID : -1;
		doneComp.downNeighborID = -1;

		allClickableComponents.AddRange(slotComps);
		allClickableComponents.AddRange(priceComps);
		allClickableComponents.AddRange(bag);
		allClickableComponents.AddRange(bottomComps);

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

	private List<BoxPrize> Prizes => _prizes.Select(BlindBoxService.PrizeOf).ToList();

	/// <summary>照均价定一个整十的价（良心福袋），钳制在合法价位内。</summary>
	private int Suggested => _prizes.Count == 0
		? 100
		: Math.Clamp((int)Math.Round(Prizes.Average(p => p.Value) / 10.0) * 10, BoxRules.MinPrice, BoxRules.MaxPrice);

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds) => Layout();

	public override void receiveLeftClick(int x, int y, bool playSound = true) => Click(x, y, all: true);

	public override void receiveRightClick(int x, int y, bool playSound = true) => Click(x, y, all: false);

	private void Click(int x, int y, bool all)
	{
		for (int i = 0; i < _slots.Length; i++)
		{
			if (_slots[i].Contains(x, y) && i < _prizes.Count)
			{
				Return(_prizes[i]);
				_prizes.RemoveAt(i);
				if (_prizes.Count == 0)
				{
					RebuildFocusChain();
				}
				Game1.playSound("pickUpItem");
				return;
			}
		}
		if (_bag.getItemAt(x, y) is Item item && BlindBoxService.Packable(item))
		{
			if (_prizes.Count >= BoxRules.MaxPrizes)
			{
				Game1.playSound("cancel");
				Hints.Hud(Tr.Get("blindbox.full", "一批最多 {{n}} 件。", ("n", BoxRules.MaxPrizes)));
				return;
			}
			bool wasEmpty = _prizes.Count == 0;
			Item one = all ? item : item.getOne();
			if (all || item.Stack <= 1)
			{
				Game1.player.removeItemFromInventory(item);
			}
			else
			{
				item.Stack--;
			}
			_prizes.Add(one);
			if (!_priced)
			{
				_price = Suggested;
			}
			if (wasEmpty)
			{
				RebuildFocusChain();
			}
			Game1.playSound("woodyStep");
			return;
		}
		if (_prizes.Count > 0)
		{
			for (int i = 0; i < _steps.Length; i++)
			{
				if (_steps[i].Contains(x, y))
				{
					_price = Math.Clamp((_price <= 0 ? Suggested : _price) + Steps[i], BoxRules.MinPrice, BoxRules.MaxPrice);
					_priced = true;
					Game1.playSound("smallSelect");
					return;
				}
			}
		}
		if (_even.Contains(x, y) && _prizes.Count > 0)
		{
			_price = Suggested;
			_priced = true;
			Game1.playSound("smallSelect");
		}
		else if (_pack.Contains(x, y) && _prizes.Count > 0)
		{
			int price = Math.Clamp(_price <= 0 ? Suggested : _price, BoxRules.MinPrice, BoxRules.MaxPrice);
			_price = price;
			string kind = _boxes.Pack(_prizes.ToList(), price);
			if (string.IsNullOrEmpty(kind))
			{
				Game1.playSound("cancel");
				return;
			}
			Hints.Hud(Tr.Get("blindbox.packed", "打好了 {{n}} 盒{{box}}，每盒 {{price}}g，放进了背包。拿去小超市的货架上卖吧。", ("n", _prizes.Count), ("box", BlindBoxContent.Name(kind)), ("price", price)));
			_prizes.Clear();
			_priced = false;
			RebuildFocusChain();
			Game1.playSound("Ship");
		}
		else if (_done.Contains(x, y) || !_panel.Contains(x, y))
		{
			exitThisMenu();
		}
	}

	private static void Return(Item item)
	{
		if (!Game1.player.addItemToInventoryBool(item))
		{
			Game1.createItemDebris(item, Game1.player.getStandingPosition(), -1);
		}
	}

	/// <summary>关掉时还没打包的东西放回背包。</summary>
	protected override void cleanupBeforeExit()
	{
		foreach (Item i in _prizes)
		{
			Return(i);
		}
		_prizes.Clear();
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
			Click(_steps[1].Center.X, _steps[1].Center.Y, true);
		}
		else if (key is Keys.Right or Keys.D)
		{
			Click(_steps[2].Center.X, _steps[2].Center.Y, true);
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
			Click(_steps[1].Center.X, _steps[1].Center.Y, true);
		}
		else if (b == Buttons.RightShoulder)
		{
			Click(_steps[2].Center.X, _steps[2].Center.Y, true);
		}
	}

	public override void performHoverAction(int x, int y)
	{
		int slot = Array.FindIndex(_slots, r => r.Contains(x, y));
		_hover = slot >= 0 && slot < _prizes.Count ? $"{_prizes[slot].DisplayName} ×{_prizes[slot].Stack} · {BlindBoxService.PrizeOf(_prizes[slot]).Value}g"
			: _bag.getItemAt(x, y) is Item i ? i.DisplayName : "";
		_bag.hover(x, y, null);
	}

	public override void draw(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.4f);
		Hearth.WoodFrame(b, _panel);
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		int innerW = _panel.Width - _padX * 2;
		Hearth.InkBold(b, Hearth.Truncate(Tr.Get("blindbox.table", "盲盒打包台"), innerW), new Vector2(_panel.X + _padX, _titleY), Hearth.Quill);
		string stock = string.Join(" · ", BoxKinds.All.Select(k => Tr.Get("blindbox.stock", "{{box}} 剩 {{n}} 盒", ("box", BlindBoxContent.Name(k)), ("n", _boxes.Remaining(k)))));
		Hearth.Ink(b, Hearth.Truncate(stock, innerW, 0.7f), new Vector2(_panel.X + _padX, _stockY), Hearth.QuillPale, 0.7f);
		int howtoLH = Math.Max(22, Hearth.LineHeight(0.72f));
		for (int i = 0; i < _howtoLines.Count; i++)
		{
			Hearth.Ink(b, _howtoLines[i], new Vector2(_panel.X + _padX, _howtoY + i * howtoLH), Hearth.QuillSoft, 0.72f);
		}
		for (int i = 0; i < _slots.Length; i++)
		{
			Rectangle r = _slots[i];
			Hearth.CardSlip(b, r, highlight: r.Contains(mx, my) && i < _prizes.Count);
			if (i < _prizes.Count)
			{
				_prizes[i].drawInMenu(b, new Vector2(r.X + (r.Width - 64) / 2, r.Y + (r.Height - 64) / 2), r.Width / 72f);
			}
		}
		List<BoxPrize> prizes = Prizes;
		if (prizes.Count == 0)
		{
			Hearth.Ink(b, Hearth.Truncate(Tr.Get("blindbox.emptyBatch", "还没放东西。"), innerW, 0.8f), new Vector2(_panel.X + _padX, _statsY), Hearth.QuillPale, 0.8f);
		}
		else
		{
			BoxPrize top = prizes.OrderByDescending(p => p.Value).First();
			string stats = Tr.Get("blindbox.stats", "{{n}} 件 · 均价 {{avg}}g · 最贵的是{{item}}（{{max}}g）", ("n", prizes.Count), ("avg", (int)prizes.Average(p => p.Value)), ("item", top.Name), ("max", top.Value));
			Hearth.Ink(b, Hearth.Truncate(stats, innerW, 0.8f), new Vector2(_panel.X + _padX, _statsY), Hearth.Quill, 0.8f);
			DrawPrice(b, mx, my);
			DrawVerdict(b, prizes, _verdictY, _bagHintY - 6);
		}
		Hearth.Ink(b, Hearth.Truncate(Tr.Get("blindbox.bagHint", "背包（亮着的能装进盒子）"), Math.Max(120, _panel.Right - _padX - _bag.xPositionOnScreen), 0.7f), new Vector2(_bag.xPositionOnScreen, _bagHintY), Hearth.QuillSoft, 0.7f);
		_bag.draw(b);
		Hearth.PressPlate(b, _pack, Hearth.Truncate(Tr.Get("blindbox.pack", "打包"), _pack.Width - 16), primary: true, hover: _pack.Contains(mx, my), disabled: _prizes.Count == 0);
		Hearth.PressPlate(b, _done, Hearth.Truncate(Tr.Get("mart.done", "好"), _done.Width - 16), hover: _done.Contains(mx, my));
		if (_hover.Length > 0)
		{
			drawHoverText(b, _hover, Game1.smallFont);
		}
		drawMouse(b);
	}

	private void DrawPrice(SpriteBatch b, int mx, int my)
	{
		for (int i = 0; i < _steps.Length; i++)
		{
			string label = (Steps[i] > 0 ? "+" : "") + Steps[i];
			bool off = Steps[i] < 0 ? _price <= BoxRules.MinPrice : _price >= BoxRules.MaxPrice;
			Hearth.PressPlate(b, _steps[i], label, hover: _steps[i].Contains(mx, my), disabled: off, scale: 0.75f);
		}
		Rectangle readout = new Rectangle(_steps[1].Right, _steps[1].Y, Math.Max(40, _steps[2].X - _steps[1].Right), _steps[1].Height);
		string priceText = Hearth.Truncate(Tr.Get("blindbox.price", "每盒 {{price}}g", ("price", _price)), Math.Max(40, readout.Width - 8), 0.85f);
		Hearth.InkMiddle(b, priceText, readout, Hearth.Quill, 0.85f);
		Hearth.PressPlate(b, _even, Hearth.Truncate(Tr.Get("blindbox.fairPrice", "按均价"), _even.Width - 14, 0.75f), hover: _even.Contains(mx, my), scale: 0.75f);
	}

	/// <summary>这一批会打成哪种盒子、为什么；这种盒子已经有的，会一起改成这个价。</summary>
	private void DrawVerdict(SpriteBatch b, List<BoxPrize> prizes, int y, int bottomLimit)
	{
		if (y >= bottomLimit - 16)
		{
			return;
		}
		string kind = BoxRules.Classify(prizes, _price);
		int pct = (int)Math.Round(prizes.Average(p => p.Value) * 100.0 / Math.Max(1, _price));
		BoxPrize top = prizes.OrderByDescending(p => p.Value).First();
		(string text, Color color) = kind switch
		{
			BoxKinds.Lucky => (Tr.Get("blindbox.verdictLucky", "头奖是{{item}}，值每盒价钱的 {{x}} 倍。爱刺激的人抢着买，抽走了镇上会传开。", ("item", top.Name), ("x", (top.Value / (double)Math.Max(1, _price)).ToString("0.0"))), Hearth.Amber),
			BoxKinds.Shady => (Tr.Get("blindbox.verdictShady", "{{why}}。卖出去被拆穿，口碑掉、几天没人买、镇上会传开，第二天还会被人打趣。", ("why", ShadyWhy(prizes, pct))), Hearth.Berry),
			_ when BoxRules.Honest(prizes, _price) => (Tr.Get("blindbox.verdictFair", "良心：均价是每盒价钱的 {{pct}}%，开的人基本不亏，良心指数会涨。", ("pct", pct)), Hearth.LeafDeep),
			_ => (Tr.Get("blindbox.verdictMeh", "一般：均价只有每盒价钱的 {{pct}}%，开的人多半觉得亏，卖多了良心指数会掉、客人变少。", ("pct", pct)), Hearth.Rust)
		};
		string kindName = BlindBoxContent.Name(kind);
		Hearth.Ink(b, kindName, new Vector2(_panel.X + _padX, y), color, 0.9f);
		int x = _panel.X + _padX + 10 + (int)Hearth.Width(kindName, 0.9f);
		int room = Math.Max(140, _panel.Right - _padX - x);
		int lh = Math.Max(22, Hearth.LineHeight(0.72f));

		List<(string Line, Color Ink, float Scale)> rows = new List<(string, Color, float)>();
		foreach (string line in Hearth.WrapLines(text, room, 0.72f))
		{
			rows.Add((line, Hearth.QuillSoft, 0.72f));
		}
		if (_price > 500)
		{
			foreach (string line in Hearth.WrapLines(Tr.Get("blindbox.pricey", "村民身上一般只带几百 g，太贵的盒子很少有人买得起。"), room, 0.68f))
			{
				rows.Add((line, Hearth.Rust, 0.68f));
			}
		}
		int left = _boxes.Remaining(kind);
		if (left > 0 && _boxes.Price(kind) != _price)
		{
			foreach (string line in Hearth.WrapLines(Tr.Get("blindbox.repriced", "同一种盒子一个价：已有的 {{n}} 盒{{box}}也会改成 {{price}}g。", ("n", left), ("box", kindName), ("price", _price)), room, 0.68f))
			{
				rows.Add((line, Hearth.QuillPale, 0.68f));
			}
		}
		int maxRows = Math.Max(1, (bottomLimit - y) / lh);
		int drawCount = Math.Min(rows.Count, maxRows);
		for (int i = 0; i < drawCount; i++)
		{
			(string line, Color ink, float scale) = rows[i];
			if (i == drawCount - 1 && rows.Count > drawCount)
			{
				line = Hearth.Truncate(line + "…", room, scale);
			}
			Hearth.Ink(b, line, new Vector2(x, y + 2), ink, scale);
			y += lh;
		}
	}

	private static string ShadyWhy(List<BoxPrize> prizes, int pct)
	{
		if (prizes.Any(p => p.Stolen))
		{
			return Tr.Get("blindbox.whyStolen", "里面有偷来的东西");
		}
		return prizes.Any(p => p.Junk)
			? Tr.Get("blindbox.whyJunk", "里面有垃圾、树液、石头这类不值钱的东西")
			: Tr.Get("blindbox.whyCheap", "均价只有每盒价钱的 {{pct}}%", ("pct", pct));
	}
}
