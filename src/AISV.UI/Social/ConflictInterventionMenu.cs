using System;
using System.Collections.Generic;
using AISV.Core.Social.Conflicts;
using AISV.Core.Social.Web;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Social;

/// <summary>
/// 村民冷战/争吵/街头斗殴介入弹窗（Warm Hearth 木框羊皮纸风格）。
/// 支持劝架调解、站队偏帮、袖手看热闹 4 种交互，并兼容 1280x800@150% 缩放与 Steam Deck 手柄焦点链。
/// </summary>
public sealed class ConflictInterventionMenu : IClickableMenu
{
	private const int IdClose = 100;
	private const int IdActionBase = 200;
	private const int IdResultClose = 300;
	private const int InputCooldownTicks = 6;

	private readonly NpcConflictService _conflicts;
	private readonly NpcConflictRecord _record;
	private readonly Func<string, string> _display;
	private readonly string _nameA;
	private readonly string _nameB;
	private readonly NPC? _npcA;
	private readonly NPC? _npcB;

	private readonly Rectangle[] _actionCards = new Rectangle[4];
	private readonly Rectangle[] _actionButtons = new Rectangle[4];
	private readonly string[] _actionKinds =
	{
		InterventionKinds.Mediate,
		InterventionKinds.SideA,
		InterventionKinds.SideB,
		InterventionKinds.Watch
	};
	private readonly string[] _actionLabels = new string[4];
	private readonly string[] _actionHints = new string[4];
	private readonly List<string>[] _hintLines =
	{
		new List<string>(2),
		new List<string>(2),
		new List<string>(2),
		new List<string>(2)
	};
	private int _cachedHintWidth;

	private readonly List<string> _reasonLines = new(4);
	private string _cachedReasonSrc = "";
	private int _cachedReasonWidth;

	private readonly List<string> _outcomeLines = new(6);
	private string _cachedOutcomeSrc = "";
	private int _cachedOutcomeWidth;

	private Rectangle _panel;
	private Rectangle _page;
	private Rectangle _headerRect;
	private Rectangle _matchupCard;
	private Rectangle _portraitA;
	private Rectangle _portraitB;
	private Rectangle _outcomeBanner;
	private Rectangle _outcomeCloseBtn;

	private bool _resolved;
	private bool _resolveSucceeded;
	private bool _holding;
	private int _age;
	private string _outcomeSummary = "";

	public ConflictInterventionMenu(NpcConflictService conflicts, NpcConflictRecord record, Func<string, string>? display = null)
	{
		_conflicts = conflicts ?? throw new ArgumentNullException(nameof(conflicts));
		_record = record ?? throw new ArgumentNullException(nameof(record));
		_display = display ?? conflicts.Display ?? (n => n);
		_nameA = _display(record.NpcA);
		_nameB = _display(record.NpcB);
		_npcA = SafeFindNpc(record.NpcA);
		_npcB = SafeFindNpc(record.NpcB);
		_holding = record.IsActive;

		InitActions();
		Layout();

		if (Game1.options?.gamepadControls == true && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("smallSelect");
	}

	public bool IsHolding => _holding;

	public bool IsResolved => _resolved;

	/// <summary>测试/演示辅助：按介入类型（mediate / side_a / side_b / watch）触发一次介入结算。</summary>
	public bool SelectActionForDemo(string interventionKind)
	{
		string normalized = (interventionKind ?? "").Trim().ToLowerInvariant() switch
		{
			InterventionKinds.Mediate => InterventionKinds.Mediate,
			InterventionKinds.SideA => InterventionKinds.SideA,
			InterventionKinds.SideB => InterventionKinds.SideB,
			_ => InterventionKinds.Watch
		};
		return ResolveWithKind(normalized);
	}

	private void InitActions()
	{
		_actionLabels[0] = Tr.Get("conflict.act.mediate", "劝架调解");
		_actionHints[0] = Tr.Get("conflict.hint.mediate", "缓和双方矛盾与冷战");

		_actionLabels[1] = Tr.Get("conflict.act.side", "支持 {{name}}", ("name", _nameA));
		_actionHints[1] = Tr.Get("conflict.hint.side", "偏袒站队，写进八卦与周报");

		_actionLabels[2] = Tr.Get("conflict.act.side", "支持 {{name}}", ("name", _nameB));
		_actionHints[2] = Tr.Get("conflict.hint.side", "偏袒站队，写进八卦与周报");

		_actionLabels[3] = Tr.Get("conflict.act.watch", "袖手看热闹");
		_actionHints[3] = Tr.Get("conflict.hint.watch", "旁观起哄，八卦热议");
	}

	private void Layout()
	{
		int vw = Math.Max(480, Game1.uiViewport.Width);
		int vh = Math.Max(360, Game1.uiViewport.Height);
		int w = Math.Min(740, Math.Max(420, vw - 60));
		int h = Math.Min(520, Math.Max(340, vh - 40));
		xPositionOnScreen = (vw - w) / 2;
		yPositionOnScreen = (vh - h) / 2;
		width = w;
		height = h;

		_panel = new Rectangle(xPositionOnScreen, yPositionOnScreen, w, h);
		_page = Hearth.Inflate(_panel, -Hearth.WindowBorder);

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 46, _panel.Y + 12, 36, 36),
			Game1.mouseCursors,
			new Rectangle(337, 494, 12, 12),
			3f)
		{
			myID = IdClose
		};

		_headerRect = new Rectangle(_page.X + 10, _page.Y + 4, _page.Width - 54, 42);
		bool compact = _page.Height < 430;
		int matchupH = compact ? 118 : 136;
		_matchupCard = new Rectangle(_page.X + 10, _headerRect.Bottom + 6, _page.Width - 20, matchupH);

		int portraitSize = 64;
		int portraitY = _matchupCard.Y + (compact ? 8 : 14);
		_portraitA = new Rectangle(_matchupCard.X + 20, portraitY, portraitSize, portraitSize);
		_portraitB = new Rectangle(_matchupCard.Right - 20 - portraitSize, portraitY, portraitSize, portraitSize);

		int bodyTop = _matchupCard.Bottom + 8;
		int bodyH = Math.Max(120, _page.Bottom - 8 - bodyTop);

		const int colGap = 12;
		const int rowGap = 10;
		int cellW = (_page.Width - 20 - colGap) / 2;
		int cellH = Math.Min(120, Math.Max(78, (bodyH - rowGap) / 2));
		int btnH = compact ? 36 : 42;

		for (int i = 0; i < 4; i++)
		{
			int col = i % 2;
			int row = i / 2;
			int cx = _page.X + 10 + col * (cellW + colGap);
			int cy = bodyTop + row * (cellH + rowGap);
			Rectangle card = new Rectangle(cx, cy, col == 1 ? _page.Right - 10 - cx : cellW, cellH);
			_actionCards[i] = card;
			_actionButtons[i] = new Rectangle(card.X + 10, card.Y + 8, card.Width - 20, btnH);
		}

		int closeBtnW = Math.Min(220, _page.Width - 40);
		int closeBtnH = 46;
		_outcomeCloseBtn = new Rectangle(_page.Center.X - closeBtnW / 2, _page.Bottom - 12 - closeBtnH, closeBtnW, closeBtnH);
		_outcomeBanner = new Rectangle(_page.X + 10, bodyTop, _page.Width - 20, Math.Max(80, _outcomeCloseBtn.Y - 12 - bodyTop));

		_cachedReasonSrc = "";
		_cachedOutcomeSrc = "";
		_cachedHintWidth = 0;
		RebuildFocusChain();
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		allClickableComponents ??= new List<ClickableComponent>(8);
		allClickableComponents.Clear();

		if (upperRightCloseButton != null)
		{
			upperRightCloseButton.leftNeighborID = -1;
			upperRightCloseButton.rightNeighborID = -1;
			upperRightCloseButton.upNeighborID = -1;
			upperRightCloseButton.downNeighborID = _resolved ? IdResultClose : IdActionBase + 1;
			allClickableComponents.Add(upperRightCloseButton);
		}

		if (_resolved)
		{
			allClickableComponents.Add(new ClickableComponent(_outcomeCloseBtn, "conflict_close")
			{
				myID = IdResultClose,
				upNeighborID = IdClose,
				downNeighborID = -1,
				leftNeighborID = -1,
				rightNeighborID = -1
			});
		}
		else
		{
			for (int i = 0; i < 4; i++)
			{
				int col = i % 2;
				int row = i / 2;
				allClickableComponents.Add(new ClickableComponent(_actionButtons[i], "conflict_act_" + i)
				{
					myID = IdActionBase + i,
					leftNeighborID = col == 1 ? IdActionBase + i - 1 : -1,
					rightNeighborID = col == 0 ? IdActionBase + i + 1 : -1,
					upNeighborID = row == 1 ? IdActionBase + i - 2 : IdClose,
					downNeighborID = row == 0 ? IdActionBase + i + 2 : -1
				});
			}
		}

		if (prevId >= 0)
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && Game1.options?.gamepadControls == true)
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
		int targetId = _resolved ? IdResultClose : IdActionBase;
		currentlySnappedComponent = getComponentWithID(targetId) ?? allClickableComponents[0];
		if (Game1.options?.gamepadControls == true && !Game1.lastCursorMotionWasMouse)
		{
			snapCursorToCurrentSnappedComponent();
		}
	}

	public override void populateClickableComponentList() => RebuildFocusChain();

	public override bool overrideSnappyMenuCursorMovementBan() => true;

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void update(GameTime time)
	{
		base.update(time);
		_age++;
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y))
		{
			CloseMenu();
			return;
		}
		if (_resolved)
		{
			if (_outcomeCloseBtn.Contains(x, y))
			{
				CloseMenu();
			}
			return;
		}
		for (int i = 0; i < 4; i++)
		{
			if (_actionButtons[i].Contains(x, y) || _actionCards[i].Contains(x, y))
			{
				ResolveWithKind(_actionKinds[i]);
				return;
			}
		}
	}

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (_age >= InputCooldownTicks)
		{
			CloseMenu();
		}
	}

	public override void receiveKeyPress(Keys key)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		if (key == Keys.Escape || Game1.options.doesInputListContain(Game1.options.menuButton, key))
		{
			CloseMenu();
			return;
		}
		if (key == Keys.Enter && _resolved)
		{
			CloseMenu();
		}
	}

	public override void receiveGamePadButton(Buttons b)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		if (b == Buttons.B)
		{
			CloseMenu();
			return;
		}
		if (b is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight)
		{
			if (!Game1.options.SnappyMenus)
			{
				int dir = b switch
				{
					Buttons.DPadUp => 0,
					Buttons.DPadRight => 1,
					Buttons.DPadDown => 2,
					_ => 3
				};
				applyMovementKey(dir);
				snapCursorToCurrentSnappedComponent();
			}
			return;
		}
		if (b == Buttons.A)
		{
			int snapped = currentlySnappedComponent?.myID ?? -1;
			if (snapped == IdClose || snapped == IdResultClose)
			{
				CloseMenu();
				return;
			}
			if (!_resolved && snapped >= IdActionBase && snapped < IdActionBase + 4)
			{
				ResolveWithKind(_actionKinds[snapped - IdActionBase]);
				return;
			}
			if (_resolved)
			{
				CloseMenu();
			}
		}
	}

	public override void draw(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.55f);
		Hearth.WoodFrame(b, _panel);

		DrawHeader(b);
		DrawMatchupCard(b);

		if (_resolved)
		{
			DrawOutcomeBanner(b);
		}
		else
		{
			DrawActionGrid(b);
		}

		if (upperRightCloseButton != null)
		{
			Hearth.CrossPlate(b, upperRightCloseButton.bounds, Hearth.Hover(upperRightCloseButton.bounds));
		}

		drawMouse(b);
	}

	private void DrawHeader(SpriteBatch b)
	{
		bool isBrawl = string.Equals(_record.Stage, ConflictStages.Brawl, StringComparison.OrdinalIgnoreCase);
		string headerText = isBrawl
			? Tr.Get("conflict.ui.headerBrawl", "街头斗殴")
			: Tr.Get("conflict.ui.headerQuarrel", "争吵介入");
		Hearth.Ribbon(b, headerText, _headerRect.X + 10, _headerRect.Y + 4, 0.8f);

		int ribbonW = (int)Hearth.Width(headerText, 0.8f) + 52;
		int pillX = _headerRect.X + 10 + ribbonW + 10;
		(string stageLabel, Color stageFill, Color stageInk) = StageTagInfo();
		Rectangle stageRect = Hearth.Tag(b, new Vector2(pillX, _headerRect.Y + 5), stageLabel, stageFill, stageInk, 0.72f);
		pillX = stageRect.Right + 8;

		if (_record.FromMarriage)
		{
			string marriedBadge = Tr.Get("conflict.ui.marriedColdWar", "婚后冷战");
			int needW = Hearth.TagWidth(marriedBadge, 0.7f);
			if (pillX + needW <= _headerRect.Right)
			{
				Hearth.Tag(b, new Vector2(pillX, _headerRect.Y + 5), marriedBadge, Hearth.AmberPale, Hearth.Quill, 0.7f);
			}
		}
	}

	private void DrawMatchupCard(SpriteBatch b)
	{
		Hearth.CardSlip(b, _matchupCard);

		DrawCrispPortrait(b, _portraitA, _npcA, _nameA);
		DrawCrispPortrait(b, _portraitB, _npcB, _nameB);

		bool compact = _page.Height < 430;
		string dispA = Hearth.Truncate(_nameA, 108, 0.76f);
		float wa = Hearth.Width(dispA, 0.76f);
		Hearth.InkBold(b, dispA, new Vector2(_portraitA.Center.X - wa / 2f, _portraitA.Bottom + 4), Hearth.Quill, 0.76f);

		string dispB = Hearth.Truncate(_nameB, 108, 0.76f);
		float wb = Hearth.Width(dispB, 0.76f);
		Hearth.InkBold(b, dispB, new Vector2(_portraitB.Center.X - wb / 2f, _portraitB.Bottom + 4), Hearth.Quill, 0.76f);

		int centerX = _portraitA.Right + 22;
		int centerW = Math.Max(140, _portraitB.X - 22 - centerX);

		int y = _matchupCard.Y + (compact ? 10 : 12);
		string pairLine = Hearth.Truncate(_nameA + "  VS  " + _nameB, centerW, 0.86f);
		float pw = Hearth.Width(pairLine, 0.86f);
		Hearth.InkBold(b, pairLine, new Vector2(centerX + (centerW - pw) / 2f, y), Hearth.Berry, 0.86f);
		y += Math.Max(28, Hearth.LineHeight(0.86f));

		string locText = Places.Name(_record.Location);
		if (!string.IsNullOrWhiteSpace(locText))
		{
			string locShown = Hearth.Truncate(locText, centerW, 0.68f);
			float lw = Hearth.Width(locShown, 0.68f);
			Hearth.Ink(b, locShown, new Vector2(centerX + (centerW - lw) / 2f, y), Hearth.QuillPale, 0.68f);
			y += Math.Max(28, Hearth.LineHeight(0.68f));
		}

		string reason = !string.IsNullOrWhiteSpace(_record.Reason)
			? ShellText.Clean(_record.Reason)
			: Tr.Get("conflict.ui.defaultReason", "两人在镇上当面起了争执，互不相让。");
		EnsureWrapped(reason, centerW - 8, 0.74f, ref _cachedReasonSrc, ref _cachedReasonWidth, _reasonLines);

		int lh = Hearth.LineHeight(0.74f);
		int availReasonH = Math.Max(0, _matchupCard.Bottom - 10 - y);
		int maxLines = compact
			? (availReasonH >= lh ? 1 : 0)
			: Math.Min(2, availReasonH / Math.Max(1, lh));
		if (maxLines == 1 && _reasonLines.Count > 1)
		{
			string single = Hearth.Truncate(reason, centerW - 8, 0.74f);
			float lineW = Hearth.Width(single, 0.74f);
			Hearth.Ink(b, single, new Vector2(centerX + (centerW - lineW) / 2f, y), Hearth.QuillSoft, 0.74f);
		}
		else
		{
			int drawCount = Math.Min(maxLines, _reasonLines.Count);
			for (int i = 0; i < drawCount; i++)
			{
				string line = (i == drawCount - 1 && _reasonLines.Count > drawCount)
					? Hearth.Truncate(_reasonLines[i] + "…", centerW - 8, 0.74f)
					: _reasonLines[i];
				float lineW = Hearth.Width(line, 0.74f);
				Hearth.Ink(b, line, new Vector2(centerX + (centerW - lineW) / 2f, y), Hearth.QuillSoft, 0.74f);
				y += lh;
			}
		}
	}

	private void DrawActionGrid(SpriteBatch b)
	{
		int hintW = Math.Max(80, _actionCards[0].Width - 20);
		if (_cachedHintWidth != hintW)
		{
			_cachedHintWidth = hintW;
			for (int i = 0; i < 4; i++)
			{
				_hintLines[i].Clear();
				_hintLines[i].AddRange(Hearth.WrapLines(_actionHints[i], hintW, 0.68f));
			}
		}

		int lh = Hearth.LineHeight(0.68f);
		for (int i = 0; i < 4; i++)
		{
			Rectangle card = _actionCards[i];
			Rectangle btn = _actionButtons[i];
			bool hover = Hearth.Hover(card) || Hearth.Hover(btn);
			Hearth.Bordered(b, card, hover ? Hearth.Honey : Hearth.ParchmentDeep, hover ? Hearth.Amber : Hearth.Seam, 10, 2);
			Hearth.PressPlate(b, btn, _actionLabels[i], primary: i == 0, hover: hover, scale: 0.8f);

			int hy = btn.Bottom + 6;
			int availHintH = Math.Max(0, card.Bottom - 6 - hy);
			int maxLines = availHintH >= lh * 2 ? 2 : (availHintH >= lh ? 1 : 0);
			if (maxLines == 1 && _hintLines[i].Count > 1)
			{
				string single = Hearth.Truncate(_actionHints[i], hintW, 0.68f);
				float lw = Hearth.Width(single, 0.68f);
				Hearth.Ink(b, single, new Vector2(card.Center.X - lw / 2f, hy), Hearth.QuillSoft, 0.68f);
			}
			else
			{
				int drawCount = Math.Min(maxLines, _hintLines[i].Count);
				for (int k = 0; k < drawCount; k++)
				{
					string line = (k == drawCount - 1 && _hintLines[i].Count > drawCount)
						? Hearth.Truncate(_hintLines[i][k] + "…", hintW, 0.68f)
						: _hintLines[i][k];
					float lw = Hearth.Width(line, 0.68f);
					Hearth.Ink(b, line, new Vector2(card.Center.X - lw / 2f, hy), Hearth.QuillSoft, 0.68f);
					hy += lh;
				}
			}
		}
	}

	private void DrawOutcomeBanner(SpriteBatch b)
	{
		Color fill = _resolveSucceeded ? Hearth.LeafPale : Hearth.AmberPale;
		Color border = _resolveSucceeded ? Hearth.Leaf : Hearth.Rust;
		Hearth.Bordered(b, _outcomeBanner, fill, border, 12, 3);

		string badge = _resolveSucceeded
			? Tr.Get("conflict.ui.resolvedBadge", "介入结果")
			: Tr.Get("conflict.ui.noticeBadge", "提示");
		Hearth.Tag(b, new Vector2(_outcomeBanner.X + 18, _outcomeBanner.Y + 14), badge, border, Hearth.Slip, 0.72f);

		int textW = Math.Max(120, _outcomeBanner.Width - 36);
		EnsureWrapped(_outcomeSummary, textW, 0.82f, ref _cachedOutcomeSrc, ref _cachedOutcomeWidth, _outcomeLines);
		int y = _outcomeBanner.Y + 54;
		int lh = Hearth.LineHeight(0.82f);
		for (int i = 0; i < _outcomeLines.Count; i++)
		{
			if (y + lh > _outcomeBanner.Bottom - 10)
			{
				break;
			}
			Hearth.Ink(b, _outcomeLines[i], new Vector2(_outcomeBanner.X + 18, y), Hearth.Quill, 0.82f);
			y += lh;
		}

		Hearth.PressPlate(
			b,
			_outcomeCloseBtn,
			Tr.Get("conflict.ui.close", "关闭"),
			primary: true,
			hover: Hearth.Hover(_outcomeCloseBtn),
			scale: 0.84f);
	}

	private (string Label, Color Fill, Color Ink) StageTagInfo()
	{
		string s = (_record.Stage ?? "").Trim().ToLowerInvariant();
		return s switch
		{
			ConflictStages.Brawl => (Tr.Get("conflict.stage.brawl", "斗殴中"), Hearth.Berry, Hearth.Slip),
			ConflictStages.Quarrel => (Tr.Get("conflict.stage.quarrel", "争吵中"), Hearth.Rust, Hearth.Slip),
			ConflictStages.Resolved => (Tr.Get("conflict.stage.resolved", "已平息"), Hearth.Leaf, Hearth.Slip),
			_ => (Tr.Get("conflict.stage.coldWar", "冷战中"), Hearth.Amber, Hearth.Slip)
		};
	}

	private static void DrawCrispPortrait(SpriteBatch b, Rectangle r, NPC? npc, string displayName)
	{
		Hearth.Bordered(b, Hearth.Inflate(r, 2), Hearth.HeaderTint, Hearth.Bark, 8, 3);
		Texture2D? sheet = null;
		try
		{
			if (npc?.Portrait is { IsDisposed: false } tex)
			{
				sheet = tex;
			}
		}
		catch
		{
			sheet = null;
		}
		if (sheet != null)
		{
			Rectangle src = Rectangle.Intersect(new Rectangle(0, 0, 64, 64), sheet.Bounds);
			b.Draw(sheet, Hearth.Inflate(r, -2), src, Color.White);
			return;
		}
		if (npc?.Sprite?.Texture is { IsDisposed: false } walk)
		{
			b.Draw(walk, Hearth.Inflate(r, -4), npc.getMugShotSourceRect(), Color.White);
			return;
		}
		string glyph = !string.IsNullOrWhiteSpace(displayName) ? displayName.Substring(0, 1) : "?";
		Hearth.Glyph(b, Hearth.Inflate(r, -2), Hearth.QuillPale, glyph);
	}

	private bool ResolveWithKind(string kind)
	{
		if (_resolved)
		{
			return false;
		}
		bool ok = _conflicts.ResolveIntervention(_record.Id, kind, out string summary);
		_resolved = true;
		_resolveSucceeded = ok;
		_holding = false;
		_outcomeSummary = !string.IsNullOrWhiteSpace(summary)
			? ShellText.Clean(summary)
			: Tr.Get("conflict.ui.doneFallback", "已处理这场争执。");
		_cachedOutcomeSrc = "";
		Game1.playSound(ok ? "coin" : "smallSelect");
		if (ok && Game1.hudMessages != null)
		{
			Game1.addHUDMessage(new HUDMessage(_outcomeSummary, HUDMessage.newQuest_type));
		}
		RebuildFocusChain();
		snapToDefaultClickableComponent();
		return ok;
	}

	private void CloseMenu()
	{
		_holding = false;
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}

	private static NPC? SafeFindNpc(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		try
		{
			return Game1.locations != null ? GameState.FindNpc(name) : null;
		}
		catch
		{
			return null;
		}
	}

	private static void EnsureWrapped(string src, int width, float scale, ref string cachedSrc, ref int cachedW, List<string> target)
	{
		if (cachedW == width && string.Equals(cachedSrc, src, StringComparison.Ordinal))
		{
			return;
		}
		cachedSrc = src;
		cachedW = width;
		target.Clear();
		target.AddRange(Hearth.WrapLines(src, Math.Max(60, width), scale));
	}
}
