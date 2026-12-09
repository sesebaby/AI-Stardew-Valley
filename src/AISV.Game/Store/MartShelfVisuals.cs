using System;
using System.Collections.Generic;
using AISV.Core.Store;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>
/// 货架纯像素可视化与悬停面板：
/// 1) 货架格子四角微像素标（冷鲜雪花、热卖金星、临期/过期警示、锁定金挂锁），零漂浮文字；
/// 2) RenderedHud 复古羊皮纸/木框悬停面板（仅在玩家距有货货架 &lt;= 2 格或按住 Tab/右扳机时显示，稳态零字符串堆分配）。
/// </summary>
public static class MartShelfVisuals
{
	public const int BadgeCold = 0;
	public const int BadgeHot = 1;
	public const int BadgeNear = 2;
	public const int BadgeExpired = 3;
	public const int BadgeLocked = 4;
	public const int BadgeProtected = 5;

	private const int BadgeSize = 8;
	private const int BadgeCount = 6;
	private const float ReachPixels = 128f;

	private static Texture2D? _badgeAtlas;
	private static GraphicsDevice? _badgeDevice;
	private static Color[]? _badgePixels;

	// 悬停提示缓存（仅当目标槽位或关键属性变化时重建字符串，稳态每帧零分配）
	private static Furniture? _lastShelf;
	private static int _lastSlot = -1;
	private static string _lastItemId = "";
	private static int _lastStack = -1;
	private static int _lastQuality = -1;
	private static int _lastPrice = -1;
	private static string _lastStage = "";
	private static bool _lastLocked;
	private static bool _lastProtected;
	private static bool _lastHot;
	private static bool _lastCold;
	private static bool _lastWrongTemp;
	private static int _lastStars = -1;
	private static int _lastStockedCount = -1;
	private static int _lastStockedOrdinal = -1;
	private static int _lastMaxPanelW = -1;
	private static LocalizedContentManager.LanguageCode _lastLang;

	private static string _cachedTitle = "";
	private static string _cachedMeta = "";
	private static string _cachedPrice = "";
	private static string _cachedStarTag = "";
	private static string _cachedSlotIndex = "";
	private static int _cachedPanelW;
	private static int _cachedPanelH;
	private static int _cachedBadgeCount;
	private static readonly int[] _cachedBadges = new int[4];
	private static ParsedItemData? _cachedItemData;
	private static int _cachedParentSheetIndex;

	private static readonly Rectangle CoinSrc = new Rectangle(193, 373, 9, 10);

	private static readonly Color BarkBorder = new Color(78, 42, 20);
	private static readonly Color TimberEdge = new Color(162, 106, 54);
	private static readonly Color ParchmentFill = new Color(252, 238, 204);
	private static readonly Color ParchmentTop = new Color(255, 248, 226);
	private static readonly Color InkMain = new Color(72, 32, 14);
	private static readonly Color InkSoft = new Color(118, 72, 38);
	private static readonly Color FreshGreen = new Color(56, 118, 36);
	private static readonly Color NearAmber = new Color(188, 102, 18);
	private static readonly Color ExpiredRed = new Color(186, 46, 46);

	/// <summary>创建货架冷鲜雪花微像素标。</summary>
	public static TemporaryAnimatedSprite CreateColdBadge(Vector2 worldPos, float layerDepth, int spriteId, float scale = 2f)
		=> new MicroBadgeSprite(BadgeCold, worldPos, layerDepth, spriteId, pulseMode: 0, scale);

	/// <summary>创建货架热卖金色小星标。</summary>
	public static TemporaryAnimatedSprite CreateHotBadge(Vector2 worldPos, float layerDepth, int spriteId, float scale = 2f)
		=> new MicroBadgeSprite(BadgeHot, worldPos, layerDepth, spriteId, pulseMode: 1, scale);

	/// <summary>创建货架临期（琥珀）/ 过期（绯红）警示微像素标。</summary>
	public static TemporaryAnimatedSprite CreateExpiryBadge(Vector2 worldPos, bool expired, float layerDepth, int spriteId, float scale = 2f)
		=> new MicroBadgeSprite(expired ? BadgeExpired : BadgeNear, worldPos, layerDepth, spriteId, pulseMode: expired ? 3 : 2, scale);

	/// <summary>创建货架锁定金挂锁微像素标。</summary>
	public static TemporaryAnimatedSprite CreateLockedBadge(Vector2 worldPos, float layerDepth, int spriteId, float scale = 2f)
		=> new MicroBadgeSprite(BadgeLocked, worldPos, layerDepth, spriteId, pulseMode: 0, scale);

	/// <summary>在 HUD 层绘制货架商品轻量复古悬停卡（<= 2 格靠近有货货架，或按住 Tab / 手柄右扳机）。</summary>
	public static void DrawHoverTooltip(SpriteBatch b, GameLocation shop, int starRating = 1)
	{
		if (b == null || shop == null || !Context.IsWorldReady || Game1.currentLocation != shop
			|| Game1.activeClickableMenu != null || Game1.eventUp || Game1.player == null
			|| Game1.smallFont == null || Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}

		bool shortcutHeld = IsShortcutHeld();
		Vector2 playerCenter = Game1.player.GetBoundingBox().Center.ToVector2();
		Vector2 worldMouse = new Vector2(Game1.getMouseX(ui_scale: false) + Game1.viewport.X, Game1.getMouseY(ui_scale: false) + Game1.viewport.Y);

		if (!TryFindTargetShelfAndSlot(shop, playerCenter, worldMouse, shortcutHeld,
			out Furniture? shelf, out int slot, out SObject? item, out Rectangle anchorWorldRect,
			out int stockedCount, out int stockedOrdinal, out bool byMouse)
			|| shelf == null || item == null)
		{
			return;
		}

		ShelfKind? kind = MartShelves.Kind(shelf);
		if (kind == null)
		{
			return;
		}

		string group = MartShelves.Group(item);
		string stage = MartShelves.Stage(shelf, item);
		int price = MartShelves.UnitPrice(item);
		bool locked = MartShelves.IsLocked(item);
		bool autoProtected = MartShelves.IsAutoProtected(item);
		bool isHot = MartShelves.IsHotGroup(group);
		bool isCold = MartShelves.IsChilledShelf(kind);
		bool wrongTemp = MartShelves.WrongTemp(shelf, item);
		int clampedStars = Math.Clamp(starRating, 0, 5);

		int viewW = Game1.uiViewport.Width;
		int viewH = Game1.uiViewport.Height;
		if (viewW < 64 || viewH < 64)
		{
			return;
		}

		int maxPanelW = Math.Max(210, viewW - 24);
		EnsureTooltipCache(
			shelf, slot, item, group, stage, price,
			locked, autoProtected, isHot, isCold, wrongTemp,
			clampedStars, stockedCount, stockedOrdinal, maxPanelW);

		int w = Math.Min(_cachedPanelW, viewW - 24);
		int h = _cachedPanelH;

		int x;
		int y;
		if (byMouse)
		{
			x = Game1.getMouseX(ui_scale: true) + 20;
			y = Game1.getMouseY(ui_scale: true) - h - 12;
			if (y < 12)
			{
				y = Game1.getMouseY(ui_scale: true) + 24;
			}
		}
		else
		{
			Vector2 topCenterWorld = new Vector2(anchorWorldRect.Center.X, anchorWorldRect.Top - 10);
			Vector2 uiAnchor = Utility.ModifyCoordinatesForUIScale(Game1.GlobalToLocal(Game1.viewport, topCenterWorld));
			x = (int)MathF.Round(uiAnchor.X - w * 0.5f);
			y = (int)MathF.Round(uiAnchor.Y - h);
			if (y < 12)
			{
				Vector2 botCenterWorld = new Vector2(anchorWorldRect.Center.X, anchorWorldRect.Bottom + 10);
				Vector2 botUi = Utility.ModifyCoordinatesForUIScale(Game1.GlobalToLocal(Game1.viewport, botCenterWorld));
				y = (int)MathF.Round(botUi.Y);
			}
		}

		x = Math.Clamp(x, 12, Math.Max(12, viewW - w - 12));
		y = Math.Clamp(y, 12, Math.Max(12, viewH - h - 12));

		if (Game1.dayTimeMoneyBox != null)
		{
			int hudX = (int)Game1.dayTimeMoneyBox.position.X - 8;
			if (hudX <= 0 || hudX >= viewW)
			{
				hudX = Math.Max(0, viewW - 320);
			}
			Rectangle hudBox = new Rectangle(hudX, 0, Math.Max(316, viewW - hudX + 16), 252);
			Rectangle tipRect = new Rectangle(x, y, w, h);
			if (tipRect.Intersects(hudBox))
			{
				int shiftedX = hudBox.Left - w - 8;
				if (shiftedX >= 12)
				{
					x = shiftedX;
				}
				else
				{
					y = hudBox.Bottom + 8;
				}
				x = Math.Clamp(x, 12, Math.Max(12, viewW - w - 12));
				y = Math.Clamp(y, 12, Math.Max(12, viewH - h - 12));
			}
		}

		DrawTooltipCard(b, x, y, w, h, stage, wrongTemp);
	}

	private static void DrawTooltipCard(SpriteBatch b, int x, int y, int w, int h, string stage, bool wrongTemp)
	{
		Texture2D px = Game1.staminaRect;
		Texture2D atlas = EnsureAtlas(b.GraphicsDevice);
		SpriteFont font = Game1.smallFont;

		// 阴影 + 复古木框 + 羊皮纸底
		b.Draw(px, new Rectangle(x + 3, y + 3, w, h), Color.Black * 0.28f);
		b.Draw(px, new Rectangle(x, y, w, h), BarkBorder);
		b.Draw(px, new Rectangle(x + 2, y + 2, w - 4, h - 4), TimberEdge);
		b.Draw(px, new Rectangle(x + 4, y + 4, w - 8, h - 8), ParchmentFill);
		b.Draw(px, new Rectangle(x + 4, y + 4, w - 8, 2), ParchmentTop);

		const int padX = 12;
		const int padY = 10;
		const float titleScale = 0.85f;
		const float metaScale = 0.72f;
		const float priceScale = 0.76f;

		int curY = y + padY;
		int textX = x + padX;

		// 物品小图标
		if (_cachedItemData != null)
		{
			Texture2D itemTex = _cachedItemData.GetTexture();
			Rectangle itemSrc = _cachedItemData.GetSourceRect(0, _cachedParentSheetIndex);
			b.Draw(itemTex, new Rectangle(textX, curY + 1, 24, 24), itemSrc, Color.White);
			textX += 30;
		}

		// 右侧微像素徽章（锁 / 保护 / 热卖 / 冷鲜）
		int rightEdge = x + w - padX;
		for (int i = 0; i < _cachedBadgeCount; i++)
		{
			int bx = rightEdge - (_cachedBadgeCount - i) * 18 + 2;
			int idx = _cachedBadges[i];
			b.Draw(atlas, new Rectangle(bx, curY + 4, 16, 16), BadgeRect(idx), Color.White);
		}

		// 第一行：物品名称 (+ 堆叠/槽位计数，已在缓存重建时完成截断与字形修复)
		b.DrawString(font, _cachedTitle, new Vector2(textX, curY), InkMain, 0f, Vector2.Zero, titleScale, SpriteEffects.None, 0f);
		curY += 28;

		// 第二行：品类 · 新鲜度（按状态着色）
		Color metaColor = wrongTemp
			? NearAmber
			: stage switch
			{
				Freshness.Expired => ExpiredRed,
				Freshness.Near => NearAmber,
				Freshness.SameDay or Freshness.Fresh => FreshGreen,
				_ => InkSoft
			};
		b.DrawString(font, _cachedMeta, new Vector2(x + padX, curY), metaColor, 0f, Vector2.Zero, metaScale, SpriteEffects.None, 0f);
		curY += 23;

		// 第三行：原版金币图标 + 单价（成数） + 槽位序号 / 星级
		b.Draw(Game1.mouseCursors, new Rectangle(x + padX, curY + 2, 18, 20), CoinSrc, Color.White);
		b.DrawString(font, _cachedPrice, new Vector2(x + padX + 23, curY), InkMain, 0f, Vector2.Zero, priceScale, SpriteEffects.None, 0f);

		string rightTag = _cachedSlotIndex.Length > 0 ? _cachedSlotIndex : _cachedStarTag;
		if (rightTag.Length > 0)
		{
			Vector2 tagSize = font.MeasureString(rightTag) * 0.68f;
			b.DrawString(font, rightTag, new Vector2(rightEdge - tagSize.X, curY + 2), InkSoft, 0f, Vector2.Zero, 0.68f, SpriteEffects.None, 0f);
		}
	}

	private static void EnsureTooltipCache(
		Furniture shelf,
		int slot,
		SObject item,
		string group,
		string stage,
		int price,
		bool locked,
		bool autoProtected,
		bool isHot,
		bool isCold,
		bool wrongTemp,
		int stars,
		int stockedCount,
		int stockedOrdinal,
		int maxPanelW)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		string qid = item.QualifiedItemId ?? "";
		if (ReferenceEquals(_lastShelf, shelf)
			&& _lastSlot == slot
			&& string.Equals(_lastItemId, qid, StringComparison.Ordinal)
			&& _lastStack == item.Stack
			&& _lastQuality == item.Quality
			&& _lastPrice == price
			&& string.Equals(_lastStage, stage, StringComparison.Ordinal)
			&& _lastLocked == locked
			&& _lastProtected == autoProtected
			&& _lastHot == isHot
			&& _lastCold == isCold
			&& _lastWrongTemp == wrongTemp
			&& _lastStars == stars
			&& _lastStockedCount == stockedCount
			&& _lastStockedOrdinal == stockedOrdinal
			&& _lastMaxPanelW == maxPanelW
			&& _lastLang == lang)
		{
			return;
		}

		_lastShelf = shelf;
		_lastSlot = slot;
		_lastItemId = qid;
		_lastStack = item.Stack;
		_lastQuality = item.Quality;
		_lastPrice = price;
		_lastStage = stage;
		_lastLocked = locked;
		_lastProtected = autoProtected;
		_lastHot = isHot;
		_lastCold = isCold;
		_lastWrongTemp = wrongTemp;
		_lastStars = stars;
		_lastStockedCount = stockedCount;
		_lastStockedOrdinal = stockedOrdinal;
		_lastMaxPanelW = maxPanelW;
		_lastLang = lang;

		_cachedItemData = ItemRegistry.GetDataOrErrorItem(qid);
		_cachedParentSheetIndex = item.ParentSheetIndex;

		string rawName = Glyphs.Fix(item.DisplayName ?? qid);
		string rawTitle = item.Stack > 1 ? Glyphs.Fix(rawName + " ×" + item.Stack) : rawName;

		string groupLabel = MartNames.Group(group);
		string stageLabel = MartNames.Stage(stage);
		string rawMeta = wrongTemp
			? Glyphs.Fix(groupLabel + " · " + stageLabel + " · " + MartNames.Temp(Goods.Prefers(group)))
			: Glyphs.Fix(groupLabel + " · " + stageLabel);

		int pct = MartShelves.Percent(item);
		string rawPrice = Glyphs.Fix(Tr.Get("mart.pricePct", "{{price}}g（{{pct}}%）", ("price", price), ("pct", pct)));
		string rawStarTag = stars > 0 ? Glyphs.Fix(Tr.Get("review.starN", "{{n}} 星", ("n", stars))) : "";
		string rawSlotIndex = stockedCount > 1 ? $"{stockedOrdinal}/{stockedCount}" : "";

		int count = 0;
		if (locked && count < 4)
		{
			_cachedBadges[count++] = BadgeLocked;
		}
		if (autoProtected && count < 4)
		{
			_cachedBadges[count++] = BadgeProtected;
		}
		if (isHot && count < 4)
		{
			_cachedBadges[count++] = BadgeHot;
		}
		if (isCold && count < 4)
		{
			_cachedBadges[count++] = BadgeCold;
		}
		_cachedBadgeCount = count;

		SpriteFont font = Game1.smallFont;
		float titleW = font.MeasureString(rawTitle).X * 0.85f + 30 + (count > 0 ? count * 18 + 6 : 0);
		float metaW = font.MeasureString(rawMeta).X * 0.72f;
		string rightTag = rawSlotIndex.Length > 0 ? rawSlotIndex : rawStarTag;
		float rightW = rightTag.Length > 0 ? font.MeasureString(rightTag).X * 0.68f + 14 : 0;
		float priceW = 24 + font.MeasureString(rawPrice).X * 0.76f + rightW;

		int contentW = (int)MathF.Ceiling(Math.Max(titleW, Math.Max(metaW, priceW)));
		_cachedPanelW = Math.Clamp(contentW + 24, 210, 380);
		_cachedPanelH = 92;

		const int padX = 12;
		int effectiveW = Math.Min(_cachedPanelW, maxPanelW);
		int rightEdge = effectiveW - padX;
		int textStart = padX + (_cachedItemData != null ? 30 : 0);
		int badgesWidth = count > 0 ? count * 18 - 2 : 0;
		int titleMaxW = Math.Max(40, rightEdge - badgesWidth - textStart - 6);
		int metaMaxW = Math.Max(40, effectiveW - padX * 2);
		int rightTagReserve = rightTag.Length > 0 ? (int)MathF.Ceiling(font.MeasureString(rightTag).X * 0.68f) + 8 : 0;
		int priceMaxW = Math.Max(40, effectiveW - padX * 2 - 24 - rightTagReserve);

		_cachedTitle = TruncateToWidth(font, rawTitle, 0.85f, titleMaxW);
		_cachedMeta = TruncateToWidth(font, rawMeta, 0.72f, metaMaxW);
		_cachedPrice = TruncateToWidth(font, rawPrice, 0.76f, priceMaxW);
		_cachedStarTag = TruncateToWidth(font, rawStarTag, 0.68f, Math.Max(40, effectiveW - padX * 2));
		_cachedSlotIndex = rawSlotIndex;
	}

	private static bool TryFindTargetShelfAndSlot(
		GameLocation shop,
		Vector2 playerCenter,
		Vector2 worldMouse,
		bool shortcutHeld,
		out Furniture? bestShelf,
		out int bestSlot,
		out SObject? bestItem,
		out Rectangle anchorWorldRect,
		out int stockedCount,
		out int stockedOrdinal,
		out bool byMouse)
	{
		bestShelf = null;
		bestSlot = -1;
		bestItem = null;
		anchorWorldRect = Rectangle.Empty;
		stockedCount = 0;
		stockedOrdinal = 0;
		byMouse = false;

		Vector2 facingDir = Game1.player.FacingDirection switch
		{
			0 => new Vector2(0f, -1f),
			1 => new Vector2(1f, 0f),
			2 => new Vector2(0f, 1f),
			_ => new Vector2(-1f, 0f)
		};

		float bestScore = float.MaxValue;
		foreach (Furniture f in shop.furniture)
		{
			if (!MartShelves.IsShelf(f))
			{
				continue;
			}
			Inventory slots = MartShelves.Slots(f);
			int firstStocked = -1;
			int count = 0;
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is SObject so && so.Stack > 0)
				{
					if (firstStocked < 0)
					{
						firstStocked = i;
					}
					count++;
				}
			}
			if (firstStocked < 0)
			{
				continue;
			}

			Rectangle box = f.GetBoundingBox();
			int visualTop = Math.Min(box.Top, box.Bottom - f.sourceRect.Height * 4);
			Rectangle visualBox = new Rectangle(box.X - 6, visualTop - 6, box.Width + 12, box.Bottom - visualTop + 12);
			float dist = DistanceToRect(playerCenter, box);
			bool mouseOverShelf = visualBox.Contains((int)worldMouse.X, (int)worldMouse.Y);

			if (mouseOverShelf && (shortcutHeld || dist <= ReachPixels))
			{
				int chosenSlot = firstStocked;
				int chosenOrdinal = 1;
				Rectangle chosenRect = box;
				int ord = 0;
				for (int i = 0; i < slots.Count; i++)
				{
					if (slots[i] is not SObject so || so.Stack <= 0)
					{
						continue;
					}
					ord++;
					if (MartShelves.TryGetSlotDisplayRect(f, i, out Rectangle sr))
					{
						Rectangle hit = new Rectangle(sr.X - 6, sr.Y - 6, sr.Width + 12, sr.Height + 12);
						if (i == firstStocked)
						{
							chosenRect = sr;
						}
						if (hit.Contains((int)worldMouse.X, (int)worldMouse.Y))
						{
							chosenSlot = i;
							chosenOrdinal = ord;
							chosenRect = sr;
							break;
						}
					}
				}
				bestShelf = f;
				bestSlot = chosenSlot;
				bestItem = slots[chosenSlot] as SObject;
				anchorWorldRect = chosenRect;
				stockedCount = count;
				stockedOrdinal = chosenOrdinal;
				byMouse = true;
				return bestItem != null;
			}

			if (!shortcutHeld && dist > ReachPixels)
			{
				continue;
			}

			Vector2 toShelf = box.Center.ToVector2() - playerCenter;
			float len = toShelf.Length();
			float facingBonus = len > 1f ? Math.Max(0f, Vector2.Dot(toShelf / len, facingDir)) * 36f : 0f;
			float score = dist - facingBonus;
			if (score < bestScore)
			{
				bestScore = score;
				bestShelf = f;
				bestSlot = firstStocked;
				bestItem = slots[firstStocked] as SObject;
				anchorWorldRect = MartShelves.TryGetSlotDisplayRect(f, firstStocked, out Rectangle firstRect) ? firstRect : visualBox;
				stockedCount = count;
				stockedOrdinal = 1;
				byMouse = false;
			}
		}

		return bestShelf != null && bestItem != null;
	}

	private static bool IsShortcutHeld()
	{
		if (Keyboard.GetState().IsKeyDown(Keys.Tab))
		{
			return true;
		}
		if (Game1.options.gamepadControls)
		{
			GamePadState pad = GamePad.GetState(Game1.playerOneIndex);
			if (pad.IsConnected && pad.Triggers.Right > 0.35f)
			{
				return true;
			}
		}
		return false;
	}

	private static float DistanceToRect(Vector2 p, Rectangle r)
	{
		float cx = Math.Clamp(p.X, r.Left, r.Right);
		float cy = Math.Clamp(p.Y, r.Top, r.Bottom);
		float dx = p.X - cx;
		float dy = p.Y - cy;
		return MathF.Sqrt(dx * dx + dy * dy);
	}

	private static string TruncateToWidth(SpriteFont font, string text, float scale, int maxWidth)
	{
		if (string.IsNullOrEmpty(text) || font.MeasureString(text).X * scale <= maxWidth)
		{
			return text;
		}
		const string ellipsis = "...";
		int end = text.Length;
		while (end > 1 && font.MeasureString(text.Substring(0, end) + ellipsis).X * scale > maxWidth)
		{
			end--;
		}
		return text.Substring(0, end) + ellipsis;
	}

	private static Rectangle BadgeRect(int badgeIndex)
		=> new Rectangle(Math.Clamp(badgeIndex, 0, BadgeCount - 1) * BadgeSize, 0, BadgeSize, BadgeSize);

	private static Texture2D EnsureAtlas(GraphicsDevice gd)
	{
		if (_badgeAtlas != null && !_badgeAtlas.IsDisposed && ReferenceEquals(_badgeDevice, gd))
		{
			return _badgeAtlas;
		}
		_badgeAtlas?.Dispose();
		_badgePixels ??= BuildBadgeAtlasPixels();
		Texture2D tex = new Texture2D(gd, BadgeSize * BadgeCount, BadgeSize);
		tex.SetData(_badgePixels);
		_badgeAtlas = tex;
		_badgeDevice = gd;
		return tex;
	}

	private static Color[] BuildBadgeAtlasPixels()
	{
		int w = BadgeSize * BadgeCount;
		Color[] px = new Color[w * BadgeSize];

		// 0: 冷鲜雪花（冰蓝 + 霜白 + 深蓝描边）
		Blit8x8(px, w, 0, new Dictionary<char, Color>
		{
			['d'] = new Color(36, 76, 128),
			['b'] = new Color(118, 206, 255),
			['w'] = new Color(242, 252, 255)
		},
		"...dd...",
		".d.bw.d.",
		"ddbwbbdd",
		"dwbwwbwd",
		"dwbwwbwd",
		"ddbwbbdd",
		".d.bw.d.",
		"...dd...");

		// 1: 热卖金星（暖金 + 乳白高光 + 深琥珀描边）
		Blit8x8(px, w, 1, new Dictionary<char, Color>
		{
			['d'] = new Color(128, 60, 12),
			['g'] = new Color(255, 198, 44),
			['y'] = new Color(255, 244, 156)
		},
		"...dd...",
		"..dygd..",
		"dddygddd",
		"dyyggggd",
		".dygggd.",
		".dgddgd.",
		"dgd..dgd",
		"dd....dd");

		// 2: 临期琥珀警告三角（!）
		Blit8x8(px, w, 2, new Dictionary<char, Color>
		{
			['d'] = new Color(96, 38, 12),
			['a'] = new Color(246, 166, 36),
			['y'] = new Color(255, 224, 108),
			['w'] = new Color(255, 250, 232)
		},
		"...dd...",
		"..daad..",
		".dawwad.",
		"daywwaad",
		"daawwaad",
		"daaaaaad",
		"daawwaad",
		"dddddddd");

		// 3: 过期绯红警告三角（!）
		Blit8x8(px, w, 3, new Dictionary<char, Color>
		{
			['d'] = new Color(86, 16, 20),
			['a'] = new Color(218, 56, 56),
			['y'] = new Color(246, 124, 112),
			['w'] = new Color(255, 246, 242)
		},
		"...dd...",
		"..daad..",
		".dawwad.",
		"daywwaad",
		"daawwaad",
		"daaaaaad",
		"daawwaad",
		"dddddddd");

		// 4: 锁定金挂锁
		Blit8x8(px, w, 4, new Dictionary<char, Color>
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

		// 5: 自动保护盾牌（防误卖）
		Blit8x8(px, w, 5, new Dictionary<char, Color>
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

	/// <summary>货架微像素标精灵：自动绑定缓存贴图、抗图形设备重置、稳态零堆分配。</summary>
	private sealed class MicroBadgeSprite : TemporaryAnimatedSprite
	{
		private readonly int _badgeIndex;
		private readonly int _pulseMode;

		public MicroBadgeSprite(int badgeIndex, Vector2 worldPos, float depth, int spriteId, int pulseMode, float badgeScale = 2f)
		{
			_badgeIndex = badgeIndex;
			_pulseMode = pulseMode;
			position = worldPos;
			layerDepth = depth;
			id = spriteId;
			scale = badgeScale;
			interval = 999_999f;
			animationLength = 1;
			totalNumberOfLoops = 999_999;
			sourceRect = BadgeRect(badgeIndex);
			sourceRectStartingPos = new Vector2(sourceRect.X, sourceRect.Y);
		}

		public override bool update(GameTime time) => false;

		public override void draw(SpriteBatch spriteBatch, bool localPosition = false, int xOffset = 0, int yOffset = 0, float extraAlpha = 1f)
		{
			Texture2D atlas = EnsureAtlas(spriteBatch.GraphicsDevice);
			float alpha = extraAlpha;
			double sec = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
			if (_pulseMode == 1)
			{
				alpha *= 0.86f + 0.14f * MathF.Sin((float)(sec * 4.0 + position.X * 0.05));
			}
			else if (_pulseMode == 2)
			{
				alpha *= 0.80f + 0.20f * MathF.Cos((float)(sec * 4.5 + position.X * 0.04));
			}
			else if (_pulseMode == 3)
			{
				alpha *= 0.72f + 0.28f * MathF.Sin((float)(sec * 6.5));
			}

			Vector2 screen = localPosition ? position : Game1.GlobalToLocal(Game1.viewport, position);
			spriteBatch.Draw(
				atlas,
				new Vector2(MathF.Round(screen.X + xOffset), MathF.Round(screen.Y + yOffset)),
				BadgeRect(_badgeIndex),
				Color.White * alpha,
				0f,
				Vector2.Zero,
				scale,
				SpriteEffects.None,
				layerDepth);
		}
	}
}
