using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;
using AISV.UI.Apps;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>外壳的另外两种样子：手机和农场电脑。里面是同样的页面，入口换成桌面上的图标。</summary>
public sealed partial class ShellMenu
{
	public enum Device
	{
		Window,
		Phone,
		Computer
	}

	private const int StatusH = 40;

	private const int NavH = 56;

	private const double FirstBootSeconds = 2.6;

	private const double QuickBootSeconds = 0.5;

	private static int _bootedOnDay = -1;

	private readonly Device _device;

	private Rectangle _home;

	private double _bootLeft;

	private double _bootTotal = 1;

	private bool _layoutCompact;

	private bool OnDevice => _device != Device.Window;

	private bool OnDesk => _tab == Tab.Desk && !Pushed;

	private bool CanGoBack => Pushed || OnDevice && _tab != Tab.Desk;

	private int DeviceStatusH => _ctx.Config().CompactShell ? 38 : StatusH;

	private int DeviceNavH => _ctx.Config().CompactShell ? 46 : NavH;

	private int DeviceStripH => _ctx.Config().CompactShell ? 42 : 48;

	private void StartBoot()
	{
		if (_device != Device.Computer)
		{
			return;
		}
		int today = Game1.Date?.TotalDays ?? 0;
		_bootLeft = _bootTotal = _bootedOnDay == today ? QuickBootSeconds : FirstBootSeconds;
		_bootedOnDay = today;
		Game1.playSound("select");
	}

	private void LayoutDevice(int vw, int vh)
	{
		bool compact = _ctx.Config().CompactShell;
		_layoutCompact = compact;
		int statusH = DeviceStatusH;
		int navH = DeviceNavH;
		int stripH = DeviceStripH;
		_signs.Clear();
		if (_device == Device.Phone)
		{
			int w = Math.Min(vw - (compact ? 24 : 32), 540);
			int h = Math.Min(vh - (compact ? 18 : 24), 900);
			_frame = new Rectangle((vw - w) / 2, (vh - h) / 2, w, h);
			int padX = compact ? 12 : 16;
			int padY = compact ? 24 : 30;
			_paper = new Rectangle(_frame.X + padX, _frame.Y + padY, w - padX * 2, h - padY * 2);
			int crossSize = compact ? 32 : 36;
			_crossBox = new Rectangle(_paper.Right - crossSize - 4, _paper.Y + Math.Max(1, (statusH - crossSize) / 2), crossSize, crossSize);
			_strip = new Rectangle(_paper.X, _paper.Y + statusH, _paper.Width, stripH);
		}
		else
		{
			int w = Math.Min(vw - (compact ? 32 : 48), 1320);
			int h = Math.Min(vh - (compact ? 48 : 72), 860);
			_frame = new Rectangle((vw - w) / 2, (vh - h) / 2 - (compact ? 6 : 12), w, h);
			int padX = compact ? 18 : 26;
			int padTop = compact ? 18 : 24;
			int padBot = compact ? 50 : 70;
			_paper = new Rectangle(_frame.X + padX, _frame.Y + padTop, w - padX * 2, h - padBot);
			int crossSize = compact ? 34 : 40;
			_crossBox = new Rectangle(_paper.Right - crossSize - 6, _paper.Bottom - navH + (navH - crossSize) / 2, crossSize, crossSize);
			_strip = new Rectangle(_paper.X, _paper.Y, _paper.Width, stripH);
		}
		if (_device == Device.Phone)
		{
			_home = new Rectangle(_paper.Center.X - (compact ? 28 : 30), _paper.Bottom - navH + (compact ? 6 : 8), compact ? 56 : 60, compact ? 34 : 40);
		}
		else
		{
			int homeW = Math.Clamp((int)Hearth.Width(Tr.Get("desk.start", "主屏"), 0.78f) + 22, 96, 148);
			_home = new Rectangle(_paper.X + 8, _paper.Bottom - navH + (compact ? 5 : 8), homeW, compact ? 36 : 40);
		}
	}

	private Rectangle DeviceContent
	{
		get
		{
			int top = OnDesk ? (_device == Device.Phone ? _paper.Y + DeviceStatusH : _paper.Y) : _strip.Bottom;
			return new Rectangle(_paper.X, top, _paper.Width, _paper.Bottom - DeviceNavH - top);
		}
	}

	private void DrawDevice(SpriteBatch b)
	{
		bool compact = _ctx.Config().CompactShell;
		if (compact != _layoutCompact)
		{
			LayoutDevice(Game1.uiViewport.Width, Game1.uiViewport.Height);
		}
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height), Color.Black * 0.5f);
		FrameDecor.DrawDrift(b, Game1.uiViewport.Width, Game1.uiViewport.Height);
		if (_device == Device.Phone)
		{
			DrawPhoneBody(b);
		}
		else
		{
			DrawMonitor(b);
		}
		_hits.Clear();
		if (_bootLeft > 0)
		{
			_syncDotBounds = Rectangle.Empty;
			DrawBoot(b);
			drawMouse(b);
			return;
		}
		Rectangle content = DeviceContent;
		if (OnDesk)
		{
			Wallpaper.Draw(b, _paper, _ctx.Config().DeskWallpaper);
		}
		else
		{
			Hearth.Paper(b, _paper);
			DrawPageHeader(b);
			FrameDecor.PaperMarks(b, content, compact);
		}
		if (Page is DeskPage desk)
		{
			desk.SetDevice(_device);
		}
		Page.Draw(b, content, _hits);
		if (_device == Device.Phone)
		{
			DrawStatusBar(b);
		}
		DrawNavBar(b);
		DrawNotice(b, content);
		DrawSyncTooltip(b);
		drawMouse(b);
	}

	private void DrawPhoneBody(SpriteBatch b)
	{
		Color shell = Color.Lerp(Hearth.Wood, Hearth.Bark, 0.3f);
		Color bezel = Color.Lerp(Hearth.Bark, Color.Black, 0.55f);
		Hearth.FillRounded(b, new Rectangle(_frame.X + 6, _frame.Y + 8, _frame.Width, _frame.Height), Color.Black * 0.35f, 24);
		Hearth.Bordered(b, _frame, shell, Hearth.Bark, 24, 4);
		Hearth.Fill(b, new Rectangle(_frame.X + 8, _frame.Y + 14, 4, _frame.Height - 28), Hearth.AccentSilver * 0.5f);
		Hearth.FillRounded(b, new Rectangle(_frame.Center.X - 34, _frame.Y + 10, 68, 8), bezel, 4);
		Hearth.Fill(b, new Rectangle(_frame.Center.X + 46, _frame.Y + 10, 8, 8), Hearth.AccentSilver * 0.7f);
		Hearth.Fill(b, new Rectangle(_paper.X - 2, _paper.Y - 2, _paper.Width + 4, _paper.Height + 4), bezel);
		// 机身边上挂一颗星之果实，晃一晃。
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
		int swing = (int)(Math.Sin(t * 1.3) * 5);
		Hearth.Fill(b, new Rectangle(_frame.Right, _frame.Y + 70, 22, 4), Hearth.Sapling);
		Hearth.Fill(b, new Rectangle(_frame.Right + 18, _frame.Y + 70, 4, 40), Hearth.Sapling);
		FrameDecor.Item(b, 434, _frame.Right + 2 + swing, _frame.Y + 108, 40);
	}

	private void DrawMonitor(SpriteBatch b)
	{
		Color bezel = Color.Lerp(Hearth.Bark, Color.Black, 0.55f);
		Hearth.FillRounded(b, new Rectangle(_frame.Center.X - 110, _frame.Bottom, 220, 18), Hearth.Bark, 4);
		Hearth.FillRounded(b, new Rectangle(_frame.Center.X - 170, _frame.Bottom + 14, 340, 14), Hearth.Timber, 4);
		Hearth.Bordered(b, _frame, Hearth.Wood, Hearth.Bark, 16, 4);
		Hearth.Fill(b, new Rectangle(_paper.X - 4, _paper.Y - 4, _paper.Width + 8, _paper.Height + 8), bezel);
		Hearth.Fill(b, new Rectangle(_paper.X - 2, _paper.Y - 4, _paper.Width + 4, 2), Hearth.AccentSilver * 0.45f);
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
		int ledY = _frame.Bottom - (_layoutCompact ? 28 : 34);
		Hearth.FillRounded(b, new Rectangle(_frame.Right - 50, ledY, 18, 18), bezel, 8);
		Hearth.FillRounded(b, new Rectangle(_frame.Right - 46, ledY + 4, 10, 10), Hearth.Honey * (0.8f + 0.2f * (float)Math.Sin(t * 2)), 4);
		Hearth.Ink(b, Tr.Get("desk.brand", "鹈鹕牌 · 农场电脑"), new Vector2(_frame.X + 26, _frame.Bottom - (_layoutCompact ? 30 : 37)), Hearth.FrameInk * 0.85f, 0.68f);
		FrameDecor.DrawMonitorDecor(b, _frame);
	}

	private void DrawStatusBar(SpriteBatch b)
	{
		int statusH = DeviceStatusH;
		Rectangle bar = new Rectangle(_paper.X, _paper.Y, _paper.Width, statusH);
		Color barBg = Color.Lerp(Hearth.Bark, Color.Black, 0.38f) * 0.88f;
		Hearth.Fill(b, bar, barBg);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 1, bar.Width, 1), Hearth.AccentSilver * 0.3f);
		string clock = Game1.getTimeOfDayString(Game1.timeOfDay);
		int textY = bar.Y + Math.Max(1, (bar.Height - Hearth.LineHeight(0.74f)) / 2);
		Hearth.Ink(b, clock, new Vector2(bar.X + 12, textY), Hearth.FrameInk, 0.74f);
		for (int i = 0; i < 4; i++)
		{
			int h = 5 + i * 4;
			Hearth.Fill(b, new Rectangle(bar.Center.X - 16 + i * 8, bar.Bottom - 8 - h, 6, h), i < 3 ? Hearth.AccentSilver : Hearth.FrameInk * 0.3f);
		}
		DrawSyncDot(b, bar.Center.X + 20, bar.Y + (statusH - 6) / 2);
		string money = Utility.getNumberWithCommas(Game1.player?.Money ?? 0);
		float mw = Hearth.Width(money, 0.74f);
		Hearth.Ink(b, money, new Vector2(_crossBox.X - 10 - mw, textY), Hearth.Honey, 0.74f);
		FrameDecor.Coin(b, (int)(_crossBox.X - 10 - mw - 24), textY + 2, 2);
		Hearth.CrossPlate(b, _crossBox, Hearth.Hover(_crossBox));
	}

	private void DrawNavBar(SpriteBatch b)
	{
		int navH = DeviceNavH;
		Rectangle bar = new Rectangle(_paper.X, _paper.Bottom - navH, _paper.Width, navH);
		Color barBg = Color.Lerp(Hearth.Bark, Color.Black, 0.35f) * 0.9f;
		Hearth.Fill(b, bar, barBg);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Y, bar.Width, 2), Hearth.AccentSilver * 0.35f);
		if (_device == Device.Phone)
		{
			bool hover = Hearth.Hover(_home);
			Hearth.FillRounded(b, _home, Hearth.Card * (hover ? 0.34f : 0.16f), 12);
			int sq = _layoutCompact ? 16 : 20;
			Hearth.FillRounded(b, new Rectangle(_home.Center.X - sq / 2, _home.Center.Y - sq / 2, sq, sq), Hearth.FrameInk, 6);
			return;
		}
		string homeLabel = Tr.Get("desk.start", "主屏");
		int homeW = Math.Clamp((int)Hearth.Width(homeLabel, 0.78f) + 22, 96, 148);
		if (_home.Width != homeW)
		{
			_home = new Rectangle(_home.X, _home.Y, homeW, _home.Height);
		}
		Hearth.PressPlate(b, _home, homeLabel, primary: true, hover: Hearth.Hover(_home), scale: 0.78f);
		int textY = bar.Y + Math.Max(8, (navH - Hearth.LineHeight(0.74f)) / 2);
		int dotX = _crossBox.X - 12;
		string money = Utility.getNumberWithCommas(Game1.player?.Money ?? 0);
		int mw = (int)Math.Ceiling(Hearth.Width(money, 0.74f));
		const int coinW = 18;
		const int coinGap = 8;
		const int moneyGap = 22;
		int moneyBlockW = coinW + coinGap + mw + moneyGap;
		int nowRight = dotX - 16;
		int totalFree = nowRight - (_home.Right + 16) - moneyBlockW;
		int titleReserve = OnDesk ? 0 : Math.Min(160, Math.Max(0, totalFree - 200));
		int availForNow = Math.Max(0, totalFree - titleReserve);
		int nowX = nowRight;
		bool drewNow = false;
		if (availForNow >= 32)
		{
			string now = Hearth.Truncate(ShellText.TopLine(), availForNow, 0.74f);
			int nw = (int)Math.Ceiling(Hearth.Width(now, 0.74f));
			nowX = nowRight - nw;
			Hearth.Ink(b, now, new Vector2(nowX, textY), Hearth.FrameInk * 0.92f, 0.74f);
			drewNow = true;
		}
		int moneyX = (drewNow ? nowX - moneyGap : nowRight) - mw;
		int coinX = moneyX - coinGap - coinW;
		Hearth.Ink(b, money, new Vector2(moneyX, textY), Hearth.Honey, 0.74f);
		FrameDecor.Coin(b, coinX, textY + 2, 2);
		int leftOfRightChrome = coinX;
		int availForTitle = leftOfRightChrome - _home.Right - 16;
		if (!OnDesk && availForTitle >= 64)
		{
			Hearth.Ink(b, Hearth.Truncate(TitleNow, availForTitle, 0.8f), new Vector2(_home.Right + 14, textY - 1), Hearth.FrameInk, 0.8f);
		}
		DrawSyncDot(b, dotX, bar.Y + (navH - 6) / 2);
		Hearth.CrossPlate(b, _crossBox, Hearth.Hover(_crossBox));
	}

	private void DrawSyncDot(SpriteBatch b, int x, int y)
	{
		int level = _ctx.SyncHealth?.Invoke().Level ?? 0;
		Color fill = level switch
		{
			2 => Hearth.Leaf,
			1 => Hearth.Amber,
			_ => new Color(188, 178, 164)
		};
		Rectangle dot = new Rectangle(x, y, 6, 6);
		Hearth.Fill(b, dot, Hearth.Bark);
		Hearth.Fill(b, new Rectangle(dot.X + 1, dot.Y + 1, 4, 4), fill);
		_syncDotBounds = new Rectangle(dot.X - 5, dot.Y - 5, 16, 16);
	}

	private void DrawSyncTooltip(SpriteBatch b)
	{
		if (_syncDotBounds.IsEmpty || !Hearth.Hover(_syncDotBounds))
		{
			return;
		}
		(_, string label, string detail) = _ctx.SyncHealth?.Invoke() ?? (0, Tr.Get("sync.solo", "单人模式"), Tr.Get("sync.soloHint", "当前为本地单人模式"));
		string body = string.IsNullOrWhiteSpace(detail) ? label : detail;
		string title = string.IsNullOrWhiteSpace(detail) ? "" : label;
		if (title.Length > 0)
		{
			IClickableMenu.drawHoverText(b, Game1.parseText(body, Game1.smallFont, 360), Game1.smallFont, boldTitleText: title);
		}
		else
		{
			IClickableMenu.drawHoverText(b, Game1.parseText(body, Game1.smallFont, 360), Game1.smallFont);
		}
	}

	/// <summary>开机：几行自检，一条进度，祝尼魔跳两下。点一下可以跳过。</summary>
	private void DrawBoot(SpriteBatch b)
	{
		Hearth.Fill(b, _paper, new Color(22, 16, 12));
		double done = 1 - _bootLeft / _bootTotal;
		string[] lines =
		{
			Tr.Get("desk.boot.1", "鹈鹕牌农场电脑"),
			Tr.Get("desk.boot.2", "检查土壤湿度 …… 好"),
			Tr.Get("desk.boot.3", "接通镇上的电话线 …… 好"),
			Tr.Get("desk.boot.4", "叫醒祝尼魔 …… 好")
		};
		int x = _paper.X + 40, y = _paper.Y + 36, lh = Hearth.LineHeight(0.8f) + 6;
		for (int i = 0; i < lines.Length; i++)
		{
			if (done >= i * 0.2)
			{
				Hearth.Ink(b, lines[i], new Vector2(x, y + i * lh), i == 0 ? new Color(255, 226, 130) : new Color(150, 230, 130), 0.8f);
			}
		}
		int hop = (int)(Math.Abs(Math.Sin(done * Math.PI * 4)) * 26);
		AppIcons.Junimo.Draw(b, _paper.Center.X - 48, _paper.Center.Y - 80 - hop, 6);
		Rectangle track = new Rectangle(_paper.Center.X - 180, _paper.Center.Y + 40, 360, 20);
		Hearth.Fill(b, track, new Color(68, 52, 42));
		Hearth.Fill(b, new Rectangle(track.X + 4, track.Y + 4, (int)((track.Width - 8) * Math.Clamp(done, 0, 1)), track.Height - 8), new Color(124, 200, 90));
	}

	private string TitleNow => Pushed && Page.Title.Length > 0 ? Page.Title : _tab switch
	{
		Tab.Social => SubLabel(_social),
		Tab.World => WorldLabel(_world),
		Tab.Desk => Tr.Get("desk.start", "主屏"),
		_ => TabLabel(_tab)
	};

	/// <summary>桌面上的图标：页签和子页签拆开一个个放。</summary>
	private List<(string Label, PixelArt Icon, Color Tint, Action Open)> DeskSections()
	{
		List<(string, PixelArt, Color, Action)> items = new List<(string, PixelArt, Color, Action)>
		{
			(TabLabel(Tab.Today), DeskIcons.Today, new Color(255, 236, 170), () => Switch(Tab.Today, _social, _world))
		};
		foreach (SocialTab t in SocialTabsNow())
		{
			items.Add((SubLabel(t), DeskIcons.Of(t), DeskIcons.TintOf(t), () => Switch(Tab.Social, t, _world)));
		}
		foreach (WorldTab t in WorldTabs())
		{
			items.Add((WorldLabel(t), DeskIcons.Of(t), DeskIcons.TintOf(t), () => Switch(Tab.World, _social, t)));
		}
		items.Add((TabLabel(Tab.Settings), DeskIcons.Settings, Hearth.ParchmentDeep, () => Switch(Tab.Settings, _social, _world)));
		return items;
	}
}
