using System;
using System.Collections.Generic;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Dialogue;

/// <summary>
/// 点配偶时头顶弹出的小圆盘（样子像原版的表情圆盘）：几个圆钮横排在头顶，点一个就关掉并执行。
/// ESC、右键或点到外面就关掉什么也不做。手柄左右选、A 确认；刚弹出来的几帧不收按键，免得开窗那一下就点上了。
/// </summary>
public sealed class InteractChoiceMenu : IClickableMenu
{
	public enum Icon
	{
		Talk,
		Heart,
		Hug,
		Sword,
		Backpack
	}

	private static readonly PixelArt SwordArt = PixelArt.Of(
		PixelArt.Inks(),
		".........kkk",
		"........kwwk",
		".......kwWgk",
		"......kwWgk.",
		".....kwWgk..",
		"..kkkwWgk...",
		"..kYYygk....",
		"...kCyYk....",
		"..kCkkYyk...",
		".kYyk..kk...",
		".kYk........",
		"..kk........");

	private static readonly PixelArt BackpackArt = PixelArt.Of(
		PixelArt.Inks(('t', new Color(196, 138, 78))),
		"....kkkk....",
		"...kC..Ck...",
		"..kkkkkkkk..",
		".kttttttttk.",
		".ktccccccck.",
		".kcckYYkcck.",
		".kCckyykcCk.",
		".kCccccccCk.",
		".kCcCttCcCk.",
		".kCcCccCcCk.",
		".kCCCCCCCCk.",
		"..kkkkkkkk..");

	public sealed record Choice(string Label, Icon Icon, Action Pick);

	private const int Size = 72;

	private const int Gap = 20;

	private const int MaxTagWidth = 156;

	private const int TagGap = 10;

	private const int ViewportMargin = 16;

	private const int InputCooldownTicks = 10;

	private readonly NPC _npc;

	private readonly List<Choice> _choices;

	private readonly string? _hint;

	private readonly List<Rectangle> _buttons = new List<Rectangle>();

	private readonly List<Rectangle> _tags = new List<Rectangle>();

	private readonly string[] _shownLabels;

	private readonly int[] _tagWidths;

	private LocalizedContentManager.LanguageCode _labelLang = (LocalizedContentManager.LanguageCode)(-1);

	private int _selected;

	private int _age;

	private bool _done;

	public InteractChoiceMenu(NPC npc, List<Choice> choices, string? hint = null)
	{
		_npc = npc;
		_choices = choices;
		_hint = hint;
		_shownLabels = new string[_choices.Count];
		_tagWidths = new int[_choices.Count];
		HeadBubbles.Dismiss(npc);
		Layout();
		Game1.playSound("shwip");
	}

	private void EnsureLabelMetrics()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_labelLang == lang)
		{
			return;
		}
		_labelLang = lang;
		for (int i = 0; i < _choices.Count; i++)
		{
			string raw = (i + 1) + " " + _choices[i].Label;
			string shown = Hearth.Truncate(raw, MaxTagWidth - 16, 0.8f);
			_shownLabels[i] = shown;
			_tagWidths[i] = Math.Min(MaxTagWidth, (int)Math.Ceiling(Hearth.Width(shown, 0.8f)) + 18);
		}
	}

	private void Layout()
	{
		_buttons.Clear();
		_tags.Clear();
		if (_choices.Count == 0)
		{
			return;
		}
		EnsureLabelMetrics();
		int maxTagW = 0;
		for (int i = 0; i < _tagWidths.Length; i++)
		{
			if (_tagWidths[i] > maxTagW)
			{
				maxTagW = _tagWidths[i];
			}
		}
		int vpW = Math.Max(ViewportMargin * 2 + Size, Game1.uiViewport.Width);
		int vpH = Math.Max(ViewportMargin * 2 + Size + 80, Game1.uiViewport.Height);
		int slotW = Math.Max(Size + Gap, maxTagW + TagGap);
		int leftHalf = Math.Max(Size, _tagWidths[0]) / 2;
		int rightHalf = Math.Max(Size, _tagWidths[_choices.Count - 1]) / 2;
		int totalW = (_choices.Count - 1) * slotW + leftHalf + rightHalf;
		int maxRowW = vpW - ViewportMargin * 2;
		if (totalW > maxRowW && _choices.Count > 1)
		{
			slotW = Math.Max(Size + 4, (maxRowW - leftHalf - rightHalf) / (_choices.Count - 1));
			totalW = (_choices.Count - 1) * slotW + leftHalf + rightHalf;
		}
		Vector2 head = Game1.GlobalToLocal(Game1.viewport, _npc.Position + new Vector2(32f, -_npc.Sprite.SpriteHeight * 4f * _npc.Scale + 8f));
		head = Utility.ModifyCoordinatesForUIScale(head);
		int rowLeft = Math.Clamp((int)head.X - totalW / 2, ViewportMargin, Math.Max(ViewportMargin, vpW - totalW - ViewportMargin));
		int y = Math.Clamp((int)head.Y - Size - 40, ViewportMargin, Math.Max(ViewportMargin, vpH - Size - 84));
		int firstCx = rowLeft + leftHalf;
		for (int i = 0; i < _choices.Count; i++)
		{
			int cx = firstCx + i * slotW;
			int tagW = Math.Min(_tagWidths[i], Math.Max(Size, slotW - TagGap));
			Rectangle btn = new Rectangle(cx - Size / 2, y, Size, Size);
			_buttons.Add(btn);
			_tags.Add(new Rectangle(cx - tagW / 2, btn.Bottom + 6, tagW, 30));
		}
		xPositionOnScreen = rowLeft - 8;
		yPositionOnScreen = y - 8;
		width = totalW + 16;
		height = Size + 80;
	}

	public override void update(GameTime time)
	{
		base.update(time);
		_age++;
		Layout();
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		for (int i = 0; i < _buttons.Count; i++)
		{
			if (_buttons[i].Contains(mx, my) || (i < _tags.Count && _tags[i].Contains(mx, my)))
			{
				_selected = i;
			}
		}
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		for (int i = 0; i < _buttons.Count; i++)
		{
			if (_buttons[i].Contains(x, y) || (i < _tags.Count && _tags[i].Contains(x, y)))
			{
				Pick(i);
				return;
			}
		}
		Close();
	}

	public override void receiveRightClick(int x, int y, bool playSound = true) => Close();

	public override void receiveKeyPress(Keys key)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		if (key == Keys.Escape || Game1.options.doesInputListContain(Game1.options.menuButton, key))
		{
			Close();
		}
		else if (key is Keys.Left or Keys.A)
		{
			Move(-1);
		}
		else if (key is Keys.Right or Keys.D)
		{
			Move(1);
		}
		else if (key is Keys.Enter or Keys.Space)
		{
			Pick(_selected);
		}
		else if (key >= Keys.D1 && key <= Keys.D9 && key - Keys.D1 < _choices.Count)
		{
			Pick(key - Keys.D1);
		}
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (_age < InputCooldownTicks)
		{
			return;
		}
		switch (button)
		{
			case Buttons.DPadLeft:
			case Buttons.LeftThumbstickLeft:
				Move(-1);
				break;
			case Buttons.DPadRight:
			case Buttons.LeftThumbstickRight:
				Move(1);
				break;
			case Buttons.A:
				Pick(_selected);
				break;
			case Buttons.B:
				Close();
				break;
		}
	}

	private void Move(int by)
	{
		_selected = (_selected + by + _choices.Count) % _choices.Count;
		Game1.playSound("shiny4");
	}

	private void Pick(int index)
	{
		if (_done || index < 0 || index >= _choices.Count)
		{
			return;
		}
		_done = true;
		Game1.playSound("smallSelect");
		exitThisMenu(playSound: false);
		_choices[index].Pick();
	}

	private void Close()
	{
		if (_done)
		{
			return;
		}
		_done = true;
		exitThisMenu();
	}

	public override void draw(SpriteBatch b)
	{
		for (int i = 0; i < _buttons.Count; i++)
		{
			Rectangle r = _buttons[i];
			bool on = i == _selected;
			Hearth.CastShadow(b, r, Size / 2);
			Hearth.Bordered(b, r, on ? Hearth.Honey : Hearth.Slip, on ? Hearth.Amber : Hearth.SlipEdge, Size / 2, on ? 3 : 2);
			Rectangle icon = new Rectangle(r.Center.X - 18, r.Center.Y - 18, 36, 36);
			switch (_choices[i].Icon)
			{
				case Icon.Heart:
					Hearth.Heart(b, new Rectangle(icon.X + 2, icon.Y + 4, 32, 28));
					break;
				case Icon.Hug:
					Hearth.Heart(b, new Rectangle(icon.X - 2, icon.Y + 8, 22, 20));
					Hearth.Heart(b, new Rectangle(icon.X + 16, icon.Y + 8, 22, 20));
					break;
				case Icon.Sword:
					SwordArt.DrawIn(b, icon);
					break;
				case Icon.Backpack:
					BackpackArt.DrawIn(b, icon);
					break;
				default:
					Hearth.Glyph(b, icon, Hearth.LeafPale, "…");
					break;
			}
			Rectangle tag = _tags[i];
			string label = Hearth.Truncate(_shownLabels[i], Math.Max(24, tag.Width - 16), 0.8f);
			Hearth.Bordered(b, tag, Hearth.Slip, on ? Hearth.Amber : Hearth.SlipEdge, 10);
			Hearth.InkMiddle(b, label, tag, on ? Hearth.Quill : Hearth.QuillSoft, 0.8f);
		}
		if (!string.IsNullOrWhiteSpace(_hint) && _buttons.Count > 0)
		{
			int maxHintW = Math.Max(80, Game1.uiViewport.Width - ViewportMargin * 2 - 20);
			string hintShown = Hearth.Truncate(_hint!, maxHintW, 0.7f);
			int hw = (int)Math.Ceiling(Hearth.Width(hintShown, 0.7f)) + 20;
			int cx = (_buttons[0].Center.X + _buttons[_buttons.Count - 1].Center.X) / 2;
			int hx = Math.Clamp(cx - hw / 2, ViewportMargin, Math.Max(ViewportMargin, Game1.uiViewport.Width - hw - ViewportMargin));
			Rectangle r = new Rectangle(hx, _buttons[0].Bottom + 44, hw, 28);
			Hearth.Bordered(b, r, Hearth.LeafPale, Hearth.Leaf, 10);
			Hearth.InkMiddle(b, hintShown, r, Hearth.LeafDeep, 0.7f);
		}
		drawMouse(b);
	}
}
