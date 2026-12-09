using System;
using System.Collections.Generic;
using AISV.Core.Ai;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>
/// AI 与系统健康自检面板（Warm Hearth 风格）：展示总体红绿灯胶囊、一键自检、脱敏报告复制，
/// 以及 6 项结构化诊断卡片（10x10 像素指示灯+光晕、延迟胶囊、摘要、修复提示与快捷跳转胶囊）。
/// 渲染路径通过缓存折行与复用列表实现零每帧堆分配。
/// </summary>
public sealed class SelfCheckPanel
{
	private sealed class RowCache
	{
		public SelfCheckItem Item = null!;
		public string LatencyLabel = "";
		public int LatencyW;
		public string RouteLabel = "";
		public int RouteW;
		public string RouteFocusName = "";
		public Action? RouteAction;
		public readonly List<string> SummaryLines = new();
		public readonly List<string> HintLines = new();
		public int CardHeight;
	}

	private readonly struct ClickTarget
	{
		public readonly Rectangle Bounds;
		public readonly Action Action;
		public ClickTarget(Rectangle bounds, Action action) { Bounds = bounds; Action = action; }
	}

	private const int FocusIdBase = 92100;
	private const float TitleScale = 0.94f;
	private const float PillScale = 0.72f;
	private const float BtnScale = 0.78f;
	private const float RowTitleScale = 0.82f;
	private const float BodyScale = 0.74f;
	private const float HintScale = 0.70f;

	private readonly List<RowCache> _rows = new(8);
	private readonly List<ClickTarget> _clickTargets = new(12);
	private readonly List<string> _emptyLines = new(4);
	private readonly List<ClickableComponent> _focusPool = new(12);
	private int _focusPoolCursor;

	private ShellContext? _actionCtx;
	private Action? _runAction;
	private SelfCheckSnapshot? _actionSnap;
	private Action? _copyAction;
	private Action<string>? _cachedNavigateHandler;

	private SelfCheckSnapshot? _cachedSnap;
	private int _cachedWidth = -1;
	private bool _cachedChecking;
	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);

	private string _headerTitle = "";
	private string _pillText = "";
	private int _pillW;
	private string _runLabel = "";
	private int _runBtnW;
	private string _copyLabel = "";
	private int _copyBtnW;
	private bool _headerInline;
	private bool _pillStacked;
	private int _headerHeight;
	private int _totalHeight;

	private bool _checking;
	private string _toastText = "";
	private int _toastUntilTick;

	public bool IsChecking => _checking;

	public void TriggerCheck(ShellContext ctx)
	{
		if (_checking || ctx.RunTrafficLightCheck == null) return;
		_checking = true;
		_cachedChecking = !_checking;
		Game1.playSound("smallSelect");
		ctx.RunTrafficLightCheck(snapshot =>
		{
			_checking = false;
			if (snapshot != null)
			{
				ctx.LastSelfCheck = snapshot;
				Game1.playSound(snapshot.RedCount == 0 ? "newArtifact" : "cancel");
			}
			else
			{
				Game1.playSound("cancel");
			}
		});
	}

	public int MeasureHeight(int width, ShellContext ctx)
	{
		EnsureCache(Math.Max(220, width), ctx);
		return _totalHeight;
	}

	public bool HandleClick(int x, int y)
	{
		for (int i = _clickTargets.Count - 1; i >= 0; i--)
		{
			if (_clickTargets[i].Bounds.Contains(x, y))
			{
				_clickTargets[i].Action();
				return true;
			}
		}
		return false;
	}

	internal void RegisterHits(Hits hits, Rectangle? clip = null)
	{
		for (int i = 0; i < _clickTargets.Count; i++)
			hits.Add(_clickTargets[i].Bounds, _clickTargets[i].Action, clip);
	}

	internal int Draw(SpriteBatch b, Rectangle area, ShellContext ctx, Hits hits, Rectangle? clip = null,
		Action<string>? onNavigateRoute = null, List<ClickableComponent>? focusTargets = null)
	{
		int bottom = Draw(b, area, ctx, Game1.getMouseX(), Game1.getMouseY(), onNavigateRoute, focusTargets);
		RegisterHits(hits, clip);
		return bottom;
	}

	public int Draw(SpriteBatch b, Rectangle area, ShellContext ctx, int mx, int my,
		Action<string>? onNavigateRoute, List<ClickableComponent>? focusTargets)
	{
		_clickTargets.Clear();
		_focusPoolCursor = 0;
		if (!ReferenceEquals(_actionCtx, ctx))
		{
			_actionCtx = ctx;
			_runAction = () => { if (_actionCtx != null) TriggerCheck(_actionCtx); };
		}
		_copyAction ??= () => { if (_actionSnap != null) CopyRedactedReport(_actionSnap); };
		int w = Math.Max(220, area.Width);
		EnsureCache(w, ctx);

		SelfCheckSnapshot? snap = ctx.LastSelfCheck;
		_actionSnap = snap;
		Rectangle card = new Rectangle(area.X, area.Y, w, _totalHeight);
		Hearth.CardSlip(b, card);

		int pad = w < 520 ? 14 : 20;
		int innerX = card.X + pad;
		int innerW = w - pad * 2;
		int cy = card.Y + 16;

		int titleMaxW = _headerInline
			? Math.Max(100, innerW - _pillW - _runBtnW - _copyBtnW - 36)
			: _pillStacked
				? innerW
				: Math.Max(100, innerW - _pillW - 14);
		Hearth.InkBold(b, Hearth.Truncate(_headerTitle, titleMaxW, TitleScale), new Vector2(innerX, cy + 4), Hearth.Quill, TitleScale);

		(Color pillFill, Color pillBorder, Color pillInk) = ResolveOverallColors(snap);
		int pillX = _headerInline
			? Math.Min(card.Right - pad - _runBtnW - _copyBtnW - _pillW - 20, innerX + (int)Hearth.Width(_headerTitle, TitleScale) + 14)
			: _pillStacked
				? innerX
				: card.Right - pad - _pillW;
		pillX = Math.Max(innerX, pillX);
		int pillY = _pillStacked ? cy + 36 : cy + 2;
		Rectangle pillRect = new Rectangle(pillX, pillY, Math.Min(_pillW, innerW), 34);
		Hearth.Bordered(b, pillRect, pillFill, pillBorder, 10, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(_pillText, pillRect.Width - 12, PillScale), pillRect, pillInk, PillScale);

		Rectangle runRect, copyRect;
		if (_headerInline)
		{
			copyRect = new Rectangle(card.Right - pad - _copyBtnW, cy, _copyBtnW, 38);
			runRect = new Rectangle(copyRect.X - 10 - _runBtnW, cy, _runBtnW, 38);
		}
		else
		{
			int btnY = _pillStacked ? cy + 76 : cy + 44;
			if (_runBtnW + 10 + _copyBtnW <= innerW)
			{
				runRect = new Rectangle(innerX, btnY, _runBtnW, 38);
				copyRect = new Rectangle(runRect.Right + 10, btnY, _copyBtnW, 38);
			}
			else
			{
				runRect = new Rectangle(innerX, btnY, innerW, 38);
				copyRect = new Rectangle(innerX, btnY + 46, innerW, 38);
			}
		}

		bool runDisabled = _checking || ctx.RunTrafficLightCheck == null;
		bool copyDisabled = snap == null || string.IsNullOrWhiteSpace(snap.RedactedReportText);

		Hearth.PressPlate(b, runRect, Hearth.Truncate(_runLabel, runRect.Width - 14, BtnScale), primary: true, hover: !runDisabled && runRect.Contains(mx, my), disabled: runDisabled, scale: BtnScale);
		if (!runDisabled && _runAction != null) _clickTargets.Add(new ClickTarget(runRect, _runAction));

		Hearth.PressPlate(b, copyRect, Hearth.Truncate(_copyLabel, copyRect.Width - 14, BtnScale), primary: false, hover: !copyDisabled && copyRect.Contains(mx, my), disabled: copyDisabled, scale: BtnScale);
		if (!copyDisabled && _copyAction != null) _clickTargets.Add(new ClickTarget(copyRect, _copyAction));

		AddFocusTarget(focusTargets, runRect, "selfcheck_run", 0);
		AddFocusTarget(focusTargets, copyRect, "selfcheck_copy", 1);

		int sepY = card.Y + _headerHeight;
		Hearth.HLine(b, innerX, sepY, innerW, Hearth.Seam, 2);
		int ry = sepY + 12;

		if (snap == null || _rows.Count == 0)
		{
			int emptyH = Math.Max(58, _emptyLines.Count * Hearth.LineHeight(BodyScale) + 24);
			Rectangle emptyBox = new Rectangle(innerX, ry, innerW, emptyH);
			Hearth.Bordered(b, emptyBox, Hearth.Parchment, Hearth.Seam, 10, 2);
			int ly = emptyBox.Y + 12;
			int lh = Hearth.LineHeight(BodyScale);
			for (int i = 0; i < _emptyLines.Count; i++)
			{
				Hearth.Ink(b, _emptyLines[i], new Vector2(emptyBox.X + 16, ly), Hearth.QuillSoft, BodyScale);
				ly += lh;
			}
		}
		else
		{
			if (!ReferenceEquals(_cachedNavigateHandler, onNavigateRoute))
			{
				_cachedNavigateHandler = onNavigateRoute;
				for (int i = 0; i < _rows.Count; i++) _rows[i].RouteAction = null;
			}
			for (int i = 0; i < _rows.Count; i++)
			{
				RowCache row = _rows[i];
				Rectangle rowRect = new Rectangle(innerX, ry, innerW, row.CardHeight);
				DrawItemRow(b, rowRect, row, mx, my, onNavigateRoute, focusTargets, i);
				ry += row.CardHeight + 10;
			}
		}

		if (_toastText.Length > 0 && Game1.ticks < _toastUntilTick)
		{
			string shown = Hearth.Truncate(_toastText, Math.Max(140, innerW - 20), 0.76f);
			int tw = (int)Hearth.Width(shown, 0.76f) + 32;
			Rectangle toast = new Rectangle(card.Right - pad - tw, sepY + 6, tw, 36);
			Hearth.Plate(b, toast, Hearth.Honey);
			Hearth.InkMiddle(b, shown, toast, Hearth.Quill, 0.76f);
		}

		return card.Bottom;
	}

	private void DrawItemRow(SpriteBatch b, Rectangle rowRect, RowCache row, int mx, int my,
		Action<string>? onNavigateRoute, List<ClickableComponent>? focusTargets, int index)
	{
		SelfCheckItem item = row.Item;
		Color lampColor = item.Light switch { TrafficLight.Green => Hearth.Leaf, TrafficLight.Yellow => Hearth.Amber, _ => Hearth.Berry };
		Color fill = item.Light switch
		{
			TrafficLight.Green => Hearth.Slip,
			TrafficLight.Yellow => Color.Lerp(Hearth.Slip, Hearth.AmberPale, 0.35f),
			_ => Color.Lerp(Hearth.Slip, Hearth.RosePale, 0.48f)
		};
		Color border = item.Light switch
		{
			TrafficLight.Green => Hearth.Seam,
			TrafficLight.Yellow => Hearth.Amber * 0.75f,
			_ => Hearth.Berry * 0.75f
		};
		Hearth.Bordered(b, rowRect, fill, border, 10, 2);

		// 10x10 像素指示灯 + 柔光光晕
		int dotX = rowRect.X + 16, dotY = rowRect.Y + 14;
		Hearth.FillRounded(b, new Rectangle(dotX - 3, dotY - 3, 16, 16), lampColor * 0.28f, 4);
		Hearth.Fill(b, new Rectangle(dotX, dotY, 10, 10), lampColor);
		Hearth.Fill(b, new Rectangle(dotX + 2, dotY + 2, 3, 3), Hearth.FrameInk * 0.5f);

		bool hasRoute = !string.IsNullOrWhiteSpace(item.ActionRoute) && onNavigateRoute != null;
		bool routeInline = hasRoute && rowRect.Width >= 500;
		int rightReserve = 14 + (routeInline ? row.RouteW + 10 : 0) + (row.LatencyW > 0 ? row.LatencyW + 8 : 0);

		int titleX = dotX + 18;
		int titleMaxW = Math.Max(80, rowRect.Right - titleX - rightReserve);
		Hearth.InkBold(b, Hearth.Truncate(item.Title, titleMaxW, RowTitleScale), new Vector2(titleX, rowRect.Y + 9), Hearth.Quill, RowTitleScale);

		int curRight = rowRect.Right - 14;
		if (routeInline)
		{
			Rectangle routeBtn = new Rectangle(curRight - row.RouteW, rowRect.Y + 7, row.RouteW, 34);
			DrawRouteButton(b, routeBtn, row, mx, my, onNavigateRoute!, focusTargets, index);
			curRight = routeBtn.X - 8;
		}
		if (row.LatencyW > 0)
		{
			Rectangle latRect = new Rectangle(curRight - row.LatencyW, rowRect.Y + 10, row.LatencyW, 26);
			Hearth.Bordered(b, latRect, Hearth.Honey, Hearth.Amber * 0.65f, 8, 1);
			Hearth.InkMiddle(b, row.LatencyLabel, latRect, Hearth.Quill, 0.66f);
		}

		int ty = rowRect.Y + 40;
		int bodyLh = Hearth.LineHeight(BodyScale);
		for (int i = 0; i < row.SummaryLines.Count; i++)
		{
			Hearth.Ink(b, row.SummaryLines[i], new Vector2(titleX, ty), Hearth.Quill, BodyScale);
			ty += bodyLh;
		}

		if (row.HintLines.Count > 0)
		{
			ty += 3;
			int hintLh = Hearth.LineHeight(HintScale);
			Color hintColor = item.Light == TrafficLight.Red ? Hearth.Berry : Hearth.QuillSoft;
			for (int i = 0; i < row.HintLines.Count; i++)
			{
				Hearth.Ink(b, row.HintLines[i], new Vector2(titleX, ty), hintColor, HintScale);
				ty += hintLh;
			}
		}

		if (hasRoute && !routeInline)
		{
			Rectangle routeBtn = new Rectangle(titleX, rowRect.Bottom - 42, Math.Min(row.RouteW, rowRect.Width - 44), 34);
			DrawRouteButton(b, routeBtn, row, mx, my, onNavigateRoute!, focusTargets, index);
		}
	}

	private void DrawRouteButton(SpriteBatch b, Rectangle btn, RowCache row, int mx, int my,
		Action<string> onNavigateRoute, List<ClickableComponent>? focusTargets, int index)
	{
		Hearth.PressPlate(b, btn, Hearth.Truncate(row.RouteLabel, btn.Width - 12, 0.72f), primary: false, hover: btn.Contains(mx, my), scale: 0.72f);
		if (row.RouteAction == null)
		{
			string captured = row.Item.ActionRoute!;
			row.RouteAction = () => { Game1.playSound("smallSelect"); onNavigateRoute(captured); };
		}
		_clickTargets.Add(new ClickTarget(btn, row.RouteAction));
		AddFocusTarget(focusTargets, btn, row.RouteFocusName, 2 + index);
	}

	private void CopyRedactedReport(SelfCheckSnapshot snap)
	{
		if (DesktopClipboard.SetText(snap.RedactedReportText))
		{
			Game1.playSound("coin");
			_toastText = Tr.Get("selfcheck.copiedToast", "已复制脱敏报告");
		}
		else
		{
			Game1.playSound("cancel");
			_toastText = Tr.Get("selfcheck.copyFailed", "剪贴板不可用");
		}
		_toastUntilTick = Game1.ticks + 150;
	}

	private void EnsureCache(int w, ShellContext ctx)
	{
		SelfCheckSnapshot? snap = ctx.LastSelfCheck;
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (ReferenceEquals(snap, _cachedSnap) && w == _cachedWidth && _checking == _cachedChecking && lang == _cachedLang) return;

		_cachedSnap = snap;
		_cachedWidth = w;
		_cachedChecking = _checking;
		_cachedLang = lang;

		_headerTitle = Tr.Get("selfcheck.title", "AI 与系统健康自检");
		_pillText = snap == null
			? Tr.Get("selfcheck.pillPending", "待自检")
			: Tr.Get("selfcheck.pillCounts", "绿灯 {{g}} · 黄灯 {{y}} · 红灯 {{r}}", ("g", snap.GreenCount), ("y", snap.YellowCount), ("r", snap.RedCount));
		_pillW = (int)Hearth.Width(_pillText, PillScale) + 24;

		_runLabel = _checking ? Tr.Get("selfcheck.running", "自检中……") : Tr.Get("selfcheck.runBtn", "一键自检");
		_copyLabel = Tr.Get("selfcheck.copyBtn", "复制脱敏报告");

		int pad = w < 520 ? 14 : 20;
		int innerW = w - pad * 2;
		_runBtnW = Math.Min(innerW, Math.Max(124, (int)Hearth.Width(_runLabel, BtnScale) + 28));
		_copyBtnW = Math.Min(innerW, Math.Max(148, (int)Hearth.Width(_copyLabel, BtnScale) + 28));

		int titleW = (int)Hearth.Width(_headerTitle, TitleScale);
		_headerInline = titleW + _pillW + _runBtnW + _copyBtnW + 44 <= innerW;
		_pillStacked = !_headerInline && (innerW - _pillW - 14 < 120);
		int btnBlockH = _runBtnW + 10 + _copyBtnW > innerW ? 88 : 44;
		_headerHeight = _headerInline
			? 64
			: (_pillStacked ? 16 + 36 + 40 + btnBlockH + 8 : 16 + 44 + btnBlockH + 4);

		_rows.Clear();
		_emptyLines.Clear();
		int bodyLh = Hearth.LineHeight(BodyScale), hintLh = Hearth.LineHeight(HintScale), contentH = 0;

		if (snap == null || snap.Items.Count == 0)
		{
			string msg = _checking
				? Tr.Get("selfcheck.emptyChecking", "正在检测 AI 连通性、存档完整性、补丁与预算，请稍候……")
				: Tr.Get("selfcheck.emptyHint", "尚未运行健康自检。点击上方「一键自检」查看 6 项红绿灯状态与排查建议。");
			_emptyLines.AddRange(Hearth.WrapLines(msg, Math.Max(120, innerW - 32), BodyScale));
			contentH = Math.Max(58, _emptyLines.Count * bodyLh + 24);
		}
		else
		{
			int textW = Math.Max(100, innerW - 50);
			bool routeInline = innerW >= 500;
			for (int i = 0; i < snap.Items.Count; i++)
			{
				SelfCheckItem item = snap.Items[i];
				RowCache rc = new RowCache
				{
					Item = item,
					LatencyLabel = item.LatencyMs is int ms ? $"{ms} ms" : "",
					RouteLabel = ResolveRouteLabel(item.ActionRoute),
					RouteFocusName = "selfcheck_route_" + i
				};
				rc.LatencyW = rc.LatencyLabel.Length > 0 ? (int)Hearth.Width(rc.LatencyLabel, 0.66f) + 18 : 0;
				rc.RouteW = rc.RouteLabel.Length > 0 ? Math.Max(92, (int)Hearth.Width(rc.RouteLabel, 0.72f) + 24) : 0;
				if (!string.IsNullOrWhiteSpace(item.Summary)) rc.SummaryLines.AddRange(Hearth.WrapLines(item.Summary, textW, BodyScale));
				if (!string.IsNullOrWhiteSpace(item.FixHint)) rc.HintLines.AddRange(Hearth.WrapLines(item.FixHint, textW, HintScale));

				int h = 42 + Math.Max(1, rc.SummaryLines.Count) * bodyLh;
				if (rc.HintLines.Count > 0) h += 3 + rc.HintLines.Count * hintLh;
				if (!string.IsNullOrWhiteSpace(item.ActionRoute) && !routeInline) h += 42;
				rc.CardHeight = Math.Max(64, h + 12);
				_rows.Add(rc);
				contentH += rc.CardHeight + (i < snap.Items.Count - 1 ? 10 : 0);
			}
		}

		_totalHeight = _headerHeight + 12 + contentH + 16;
	}

	private static (Color Fill, Color Border, Color Ink) ResolveOverallColors(SelfCheckSnapshot? snap) => snap == null
		? (Hearth.ParchmentDeep, Hearth.SlipEdge, Hearth.QuillSoft)
		: snap.OverallLight switch
		{
			TrafficLight.Green => (Hearth.LeafPale, Hearth.LeafDeep, Hearth.LeafDeep),
			TrafficLight.Yellow => (Hearth.AmberPale, Hearth.Amber, Hearth.Quill),
			_ => (Hearth.RosePale, Hearth.Berry, Hearth.Berry)
		};

	private static string ResolveRouteLabel(string? route) => string.IsNullOrWhiteSpace(route) ? "" : route.Trim() switch
	{
		"settings" => Tr.Get("selfcheck.route.settings", "查看设置"),
		"gateway" => Tr.Get("selfcheck.route.gateway", "网关设置"),
		"npcCompat" => Tr.Get("selfcheck.route.npcCompat", "兼容设置"),
		_ => Tr.Get("selfcheck.route.open", "前往处理")
	};

	private void AddFocusTarget(List<ClickableComponent>? targets, Rectangle bounds, string name, int offset)
	{
		if (targets == null) return;
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count)
		{
			cc = _focusPool[_focusPoolCursor];
			cc.bounds = bounds;
			cc.name = name;
		}
		else
		{
			cc = new ClickableComponent(bounds, name);
			_focusPool.Add(cc);
		}
		_focusPoolCursor++;
		cc.myID = FocusIdBase + offset;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		targets.Add(cc);
	}
}
