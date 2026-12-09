using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Life;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 村庄关系网（Mode 0 关系网 / Mode 1 大事记回放 / Mode 2 心愿与救场）。
/// 支持结婚金线/恋情粉线/冲突红锯齿动画、悬浮提示卡、查看大事记跳转及 Steam Deck 手柄焦点链。
/// </summary>
internal sealed class VillageMapPage : ShellPage
{
	private static readonly Color MarriedGoldColor = new(218, 165, 58);
	private static readonly Color MarriedShimmerColor = new(255, 232, 134);
	private static readonly Color RomancePinkColor = new(224, 104, 146);
	private static readonly Color RomanceBeadColor = new(255, 196, 212);

	private readonly Scroller _listScroll = new();
	private readonly Scroller _overviewScroll = new();
	private readonly Scroller _personScroll = new();
	private readonly Scroller _detailScroll = new();
	private readonly Flip _flip = new();
	private readonly LifeChroniclePanel _chronicle = new();

	private readonly List<(Tie Tie, Rectangle Box)> _graphNodes = new(32);
	private readonly List<Tie> _personTies = new(32);
	private readonly HashSet<string> _setbackNpcs = new(StringComparer.OrdinalIgnoreCase);

	private readonly List<ClickableComponent> _focusTargets = new(64);
	private readonly List<ClickableComponent> _focusPool = new(64);
	private int _focusPoolCursor;
	private readonly Action<int, Rectangle, string> _addFocusDelegate;

	private readonly Action[] _modeActions = new Action[3];
	private readonly Dictionary<string, Action> _pickPersonActions = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Action> _pickOtherActions = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<Tie, Action> _pairCardActions = new();
	private readonly Action _pickFocusAction;
	private readonly Action _viewChronicleAction;

	private readonly List<string> _detailHintLines = new(4);
	private readonly List<List<string>> _detailMemoryLines = new(4);
	private Tie? _cachedDetailTie;
	private int _cachedDetailWidth;

	private MapModel _model = new();
	private int _mode;

	/// <summary>为空时显示焦点。</summary>
	private string? _person;
	private string? _other;

	private Rectangle _list;
	private Rectangle _right;
	private Rectangle _detailRect;
	private Rectangle _lastArea;

	private Tie? _hoverTie;
	private string? _hoverNpc;

	public VillageMapPage(ShellContext ctx) : base(ctx)
	{
		_addFocusDelegate = AddFocus;
		_pickFocusAction = () => Pick(null);
		_viewChronicleAction = () =>
		{
			Game1.playSound("smallSelect");
			SetMode(1, _person);
		};
		for (int i = 0; i < 3; i++)
		{
			int modeIdx = i;
			_modeActions[i] = () =>
			{
				Game1.playSound("smallSelect");
				SetMode(modeIdx);
			};
		}
	}

	public override string Title => Tr.Get("web.title", "村庄关系网");

	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;

	/// <summary>切换子视图（0 = 关系网，1 = 大事记回放，2 = 心愿与救场），可选聚焦某位村民。</summary>
	public void SetMode(int mode, string? person = null)
	{
		_mode = Math.Clamp(mode, 0, 2);
		if (_mode == 0 && !string.IsNullOrWhiteSpace(person))
		{
			string trimmed = person.Trim();
			if (_model.People.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
			{
				Pick(trimmed, playSound: false);
			}
		}
		else if (_mode == 1)
		{
			_chronicle.SetNpcFilter(person, Ctx);
		}
		_chronicle.RebuildSnapshots(Ctx);
	}

	public override void Reload()
	{
		_model = AppData.Map(Ctx);
		RebuildModelCaches();
		if (_person != null && !_model.People.Contains(_person, StringComparer.OrdinalIgnoreCase))
		{
			_person = null;
		}
		RefreshPersonTies();
		_chronicle.RebuildSnapshots(Ctx);
	}

	private void RebuildModelCaches()
	{
		_pickPersonActions.Clear();
		_pickOtherActions.Clear();
		_pairCardActions.Clear();

		for (int i = 0; i < _model.People.Count; i++)
		{
			string p = _model.People[i];
			_pickPersonActions[p] = () => Pick(p);
			_pickOtherActions[p] = () =>
			{
				Game1.playSound("smallSelect");
				_other = p;
			};
		}
		for (int i = 0; i < _model.Ties.Count; i++)
		{
			Tie t = _model.Ties[i];
			_pairCardActions[t] = () =>
			{
				Game1.playSound("smallSelect");
				_person = t.A;
				_other = t.B;
				RefreshPersonTies();
			};
		}

		_setbackNpcs.Clear();
		IReadOnlyList<LifeGoal> goals = Ctx.Life?.GoalSnapshots() ?? Array.Empty<LifeGoal>();
		for (int i = 0; i < goals.Count; i++)
		{
			LifeGoal g = goals[i];
			if (g != null && g.Active && g.SetbackActive && !string.IsNullOrWhiteSpace(g.Npc))
			{
				_setbackNpcs.Add(g.Npc.Trim());
			}
		}
	}

	private void RefreshPersonTies()
	{
		_personTies.Clear();
		if (_person != null)
		{
			IReadOnlyList<Tie> ties = VillageMap.TiesOf(_model, _person);
			for (int i = 0; i < ties.Count; i++)
			{
				_personTies.Add(ties[i]);
			}
		}
		_detailScroll.Reset();
		_cachedDetailTie = null;
	}

	public override void Scroll(int direction)
	{
		if (_mode != 0)
		{
			_chronicle.Scroll(_mode, direction);
			return;
		}
		if (Hearth.Hover(_list))
		{
			_listScroll.Wheel(direction);
		}
		else if (_person == null)
		{
			_overviewScroll.Wheel(direction);
		}
		else if (_right.Width >= 700 && _right.Height >= 360 && Hearth.Hover(_detailRect))
		{
			_detailScroll.Wheel(direction);
		}
		else
		{
			_personScroll.Wheel(direction);
		}
	}

	internal override bool OnGamepadButton(Buttons b)
	{
		if (_mode == 0)
		{
			return false;
		}
		if (b is Buttons.DPadDown or Buttons.LeftThumbstickDown)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if ((snapped == null || snapped.downNeighborID < 0) && _chronicle.CanScrollDown(_mode))
			{
				_chronicle.Scroll(_mode, -1);
				return true;
			}
		}
		else if (b is Buttons.DPadUp or Buttons.LeftThumbstickUp)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if ((snapped == null || snapped.downNeighborID < 0) && _chronicle.CanScrollUp(_mode))
			{
				_chronicle.Scroll(_mode, 1);
				return true;
			}
		}
		else if (b == Buttons.RightThumbstickDown && _chronicle.CanScrollDown(_mode))
		{
			_chronicle.Scroll(_mode, -1);
			return true;
		}
		else if (b == Buttons.RightThumbstickUp && _chronicle.CanScrollUp(_mode))
		{
			_chronicle.Scroll(_mode, 1);
			return true;
		}
		return false;
	}

	public override bool KeyPress(Keys key)
	{
		if (_mode != 0)
		{
			return _chronicle.KeyPress(_mode, key);
		}
		if (key is Keys.Up or Keys.Down && _model.People.Count > 0)
		{
			int i = _person == null ? -1 : IndexOfPerson(_person);
			i = Math.Clamp(i + (key == Keys.Down ? 1 : -1), -1, _model.People.Count - 1);
			Pick(i < 0 ? null : _model.People[i]);
			return true;
		}
		return false;
	}

	private int IndexOfPerson(string target)
	{
		for (int i = 0; i < _model.People.Count; i++)
		{
			if (Same(_model.People[i], target))
			{
				return i;
			}
		}
		return -1;
	}

	private void Pick(string? person, bool playSound = true)
	{
		_person = person;
		RefreshPersonTies();
		_other = person == null ? null : _personTies.FirstOrDefault()?.Other(person);
		if (playSound)
		{
			Game1.playSound("smallSelect");
		}
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_lastArea = area;
		_focusTargets.Clear();
		_focusPoolCursor = 0;
		_hoverTie = null;
		_hoverNpc = null;

		Rectangle strip = new Rectangle(area.X + 12, area.Y + 6, area.Width - 24, 42);
		DrawModeStrip(b, strip, hits);

		Rectangle body = new Rectangle(area.X, strip.Bottom + 4, area.Width, Math.Max(100, area.Bottom - strip.Bottom - 4));
		if (_mode == 1)
		{
			_chronicle.DrawChronicle(b, body, hits, Ctx, _addFocusDelegate);
			RebuildFocusChain();
			return;
		}
		if (_mode == 2)
		{
			_chronicle.DrawWishes(b, body, hits, Ctx, _addFocusDelegate);
			RebuildFocusChain();
			return;
		}

		if (_model.IsEmpty)
		{
			Kit.Empty(
				b,
				new Rectangle(body.X, body.Y + body.Height / 3, body.Width, 80),
				Tr.Get("web.empty", "村民之间还没什么来往"),
				Tr.Get("web.emptyHint", "在镇上过几天，等他们碰过几次面再来看。"));
			RebuildFocusChain();
			return;
		}

		if (Flip.Applies(body))
		{
			_flip.Draw(b, body, hits, r =>
			{
				_list = Hearth.Inflate(r, -12);
				_right = Rectangle.Empty;
				List(b, hits);
			}, r =>
			{
				_list = Rectangle.Empty;
				_right = Hearth.Inflate(r, -12);
				Chosen(b, hits);
			});
		}
		else
		{
			_list = new Rectangle(body.X + 12, body.Y + 8, 290, body.Height - 20);
			_right = new Rectangle(_list.Right + 16, body.Y + 8, body.Right - 12 - _list.Right - 16, body.Height - 20);
			List(b, hits);
			Chosen(b, hits);
		}

		DrawHoverTooltip(b);
		RebuildFocusChain();
	}

	private void DrawModeStrip(SpriteBatch b, Rectangle strip, Hits hits)
	{
		string m0 = Tr.Get("web.mode.web", "关系网");
		string m1 = Tr.Get("web.mode.chronicle", "大事记回放");
		int setbacks = _chronicle.ActiveSetbackCount;
		string m2 = setbacks > 0
			? Tr.Get("web.mode.wishesAlert", "心愿与救场 ({{count}})", ("count", setbacks))
			: Tr.Get("web.mode.wishes", "心愿与救场");

		int tabGap = 8;
		int maxTabW = Math.Max(100, (strip.Width - tabGap * 2) / 3);
		int x = strip.X;
		for (int i = 0; i < 3; i++)
		{
			string label = i == 0 ? m0 : i == 1 ? m1 : m2;
			bool sel = _mode == i;
			bool hasDot = i == 2 && setbacks > 0 && !sel;
			int dotPad = hasDot ? 18 : 0;
			int w = Math.Clamp((int)Hearth.Width(label, 0.8f) + 34 + dotPad, 108, maxTabW);
			Rectangle tabRect = new Rectangle(x, strip.Y, w, strip.Height);
			Hearth.PaperTab(b, tabRect, Hearth.Truncate(label, Math.Max(20, w - 16 - dotPad), 0.8f), sel, Hearth.Hover(tabRect), 0.8f);
			if (hasDot)
			{
				Hearth.FillRounded(b, new Rectangle(tabRect.Right - 14, tabRect.Y + 8, 8, 8), Hearth.Rust, 4);
			}
			hits.Add(tabRect, _modeActions[i]);
			AddFocus(86000 + i, tabRect, "web_mode_" + i);
			x = tabRect.Right + tabGap;
		}
		Hearth.HLine(b, strip.X, strip.Bottom, strip.Width, Hearth.Seam);
	}

	public override bool StepBack() => _mode == 0 && _flip.StepBack();

	private void Chosen(SpriteBatch b, Hits hits)
	{
		if (_person == null)
		{
			Overview(b, hits);
		}
		else
		{
			Person(b, _person, hits);
		}
	}

	private void List(SpriteBatch b, Hits hits)
	{
		Hearth.Bordered(b, _list, Hearth.ParchmentDeep, Hearth.Seam, 12);
		Rectangle view = Hearth.Inflate(_list, -6);
		Hearth.BeginClip(b, view);
		int y = view.Y + 4 - _listScroll.Offset;
		Rectangle focus = new Rectangle(view.X + 4, y, view.Width - 18, 60);
		if (focus.Bottom >= view.Y && focus.Y <= view.Bottom)
		{
			Row(b, focus, null, Tr.Get("web.focus", "焦点"), Tr.Get("web.focusSub", "最亲和最僵的几对"), hits, view, _pickFocusAction, 86100);
		}
		y = focus.Bottom + 10;
		Hearth.HLine(b, view.X + 14, y, view.Width - 40, Hearth.Seam);
		y += 12;
		for (int i = 0; i < _model.People.Count; i++)
		{
			string p = _model.People[i];
			Rectangle r = new Rectangle(view.X + 4, y, view.Width - 18, 60);
			if (r.Bottom >= view.Y && r.Y <= view.Bottom)
			{
				int n = CountTiesFor(p);
				Action act = _pickPersonActions.TryGetValue(p, out Action? cached) ? cached : _pickFocusAction;
				Row(b, r, p, Ctx.Display(p), Tr.Get("web.ties", "牵着 {{count}} 个人", ("count", n)), hits, view, act, 86101 + i);
			}
			y += 64;
		}
		Hearth.EndClip(b);
		_listScroll.Finish(b, view, y, 6);
	}

	private int CountTiesFor(string person)
	{
		int count = 0;
		for (int i = 0; i < _model.Ties.Count; i++)
		{
			if (_model.Ties[i].Involves(person))
			{
				count++;
			}
		}
		return count;
	}

	private void Row(SpriteBatch b, Rectangle r, string? npc, string name, string sub, Hits hits, Rectangle clip, Action onClick, int focusId)
	{
		bool selected = Same(npc, _person);
		if (selected)
		{
			Hearth.FillRounded(b, r, Hearth.Slip, 10);
			Hearth.FillRounded(b, new Rectangle(r.X, r.Y + 12, 4, r.Height - 24), Hearth.Leaf, 2);
		}
		else if (Hearth.Hover(r, clip))
		{
			Hearth.FillRounded(b, r, Hearth.Slip * 0.6f, 10);
		}
		Rectangle icon = new Rectangle(r.X + 12, r.Y + 8, 44, 44);
		if (npc == null)
		{
			Hearth.FillRounded(b, icon, Hearth.RosePale, 10);
			AppIcons.Web.Draw(b, icon.X + 6, icon.Y + 6, 2);
		}
		else
		{
			Kit.Avatar(b, icon, Ctx, npc);
		}
		Hearth.InkBold(b, Hearth.Truncate(name, r.Right - icon.Right - 22, 0.82f), new Vector2(icon.Right + 12, r.Y + 8), Hearth.Quill, 0.82f);
		Hearth.Ink(b, Hearth.Truncate(sub, r.Right - icon.Right - 22, 0.66f), new Vector2(icon.Right + 12, r.Y + 34), Hearth.QuillPale, 0.66f);
		hits.Add(r, onClick, clip);
		if (r.Y >= clip.Y - 4 && r.Bottom <= clip.Bottom + 4)
		{
			AddFocus(focusId, r, npc ?? "web_focus");
		}
	}

	private void Overview(SpriteBatch b, Hits hits)
	{
		Hearth.BeginClip(b, _right);
		int x = _right.X + 12;
		int w = _right.Width - 36;
		int y = _right.Y + 8 - _overviewScroll.Offset;
		Hearth.Ink(b, Tr.Get("web.caption", "亲疏远近、恩怨暗恋，都画在这张图上。"), new Vector2(x, y), Hearth.QuillSoft, 0.78f);
		y += 44;
		int focusSeq = 0;
		y = Section(b, Tr.Get("web.topBonds", "最要好的"), _model.TopBonds, Tr.Get("web.noBonds", "还没有特别要好的朋友或情侣。"), x, y, w, hits, ref focusSeq);
		y += 18;
		y = Section(b, Tr.Get("web.topFeuds", "最僵的"), _model.TopFeuds, Tr.Get("web.noFeuds", "镇上一团和气，眼下没人闹别扭。"), x, y, w, hits, ref focusSeq);
		Hearth.EndClip(b);
		_overviewScroll.Finish(b, _right, y, 4);
	}

	private int Section(SpriteBatch b, string title, IReadOnlyList<Tie> ties, string empty, int x, int y, int w, Hits hits, ref int focusSeq)
	{
		Kit.SectionTitle(b, title, x, y);
		y += 40;
		if (ties.Count == 0)
		{
			Rectangle r = new Rectangle(x, y, w, 64);
			Hearth.FillRounded(b, r, Hearth.ParchmentDeep, 12);
			Hearth.InkMiddle(b, empty, r, Hearth.QuillPale, 0.76f);
			return r.Bottom;
		}
		for (int i = 0; i < ties.Count; i++)
		{
			Tie t = ties[i];
			Rectangle r = new Rectangle(x, y, w, 112);
			PairCard(b, r, t, hits, 86200 + focusSeq++);
			y = r.Bottom + 12;
		}
		return y;
	}

	private void PairCard(SpriteBatch b, Rectangle r, Tie t, Hits hits, int focusId)
	{
		Color c = StyleColor(t);
		bool hover = Hearth.Hover(r, _right);
		if (hover)
		{
			_hoverTie = t;
			_hoverNpc = null;
		}
		Hearth.Bordered(b, r, Hearth.Slip, hover ? c : Hearth.SlipEdge, 14);
		Rectangle a = new Rectangle(r.X + 20, r.Y + 20, 72, 72);
		Rectangle bb = new Rectangle(r.X + 20 + 72 + 80, r.Y + 20, 72, 72);
		Hearth.Line(b, new Vector2(a.Right + 4, a.Center.Y), new Vector2(bb.X - 4, bb.Center.Y), c, 4f);
		Rectangle knot = new Rectangle((a.Right + bb.X) / 2 - 12, a.Center.Y - 12, 24, 24);
		Hearth.FillRounded(b, knot, c, 12);
		if (VillageMap.IsRomantic(t.Bond))
		{
			Hearth.Heart(b, new Rectangle(knot.X + 5, knot.Y + 6, 14, 12));
		}
		Kit.Avatar(b, a, Ctx, t.A);
		Kit.Avatar(b, bb, Ctx, t.B);
		int tx = bb.Right + 28;
		Hearth.InkBold(b, Hearth.Truncate(Ctx.Display(t.A) + " · " + Ctx.Display(t.B), r.Right - tx - 160, 0.88f), new Vector2(tx, r.Y + 18), Hearth.Quill, 0.88f);
		Hearth.Tag(b, new Vector2(tx, r.Y + 54), BondName(t.Bond), Color.Lerp(c, Hearth.Slip, 0.8f), Color.Lerp(c, Hearth.Quill, 0.4f), 0.7f);
		string memory = t.Memories.Count > 0 ? t.Memories[0].Summary : BondHint(t.Bond);
		int chipW = Hearth.TagWidth(BondName(t.Bond), 0.7f);
		Hearth.Ink(b, Hearth.Truncate(ShellText.Clean(memory), r.Right - tx - chipW - 30, 0.68f), new Vector2(tx + chipW + 12, r.Y + 58), Hearth.QuillSoft, 0.68f);
		string pct = VillageMap.IsFeud(t.Bond)
			? Tr.Get("web.tensionPct", "紧张 {{value}}%", ("value", (int)Math.Round(t.Tension * 100)))
			: Tr.Get("web.warmthPct", "亲近 {{value}}%", ("value", (int)Math.Round(t.Warmth * 100)));
		Hearth.Ink(b, pct, new Vector2(r.Right - 24 - Hearth.Width(pct, 0.72f), r.Y + 20), c, 0.72f);

		if (_pairCardActions.TryGetValue(t, out Action? act))
		{
			hits.Add(r, act, _right);
		}
		if (r.Bottom >= _right.Y && r.Y <= _right.Bottom)
		{
			AddFocus(focusId, r, "tie_" + t.A + "_" + t.B);
		}
	}

	private void Person(SpriteBatch b, string npc, Hits hits)
	{
		int detailW = Math.Clamp(_right.Width * 2 / 5, 340, 460);
		bool stacked = _right.Width < 700 || _right.Height < 360;
		if (stacked)
		{
			Hearth.BeginClip(b, _right);
		}
		Rectangle graph = stacked
			? new Rectangle(_right.X, _right.Y - _personScroll.Offset, _right.Width - 20, 380)
			: new Rectangle(_right.X, _right.Y, _right.Width - detailW - 16, _right.Height);
		Rectangle detail = stacked
			? new Rectangle(_right.X, graph.Bottom + 16, _right.Width - 20, 560)
			: new Rectangle(graph.Right + 16, _right.Y, detailW, _right.Height);
		_detailRect = detail;

		Hearth.Bordered(b, graph, Hearth.Slip, Hearth.Seam, 14);
		if (graph.Width > 0 && graph.Height > 0)
		{
			Hearth.BeginClip(b, graph);
			Graph(b, graph, npc, _personTies, hits);
			Hearth.EndClip(b);
		}

		Tie? sel = null;
		for (int i = 0; i < _personTies.Count; i++)
		{
			if (Same(_personTies[i].Other(npc), _other))
			{
				sel = _personTies[i];
				break;
			}
		}
		sel ??= _personTies.Count > 0 ? _personTies[0] : null;

		if (sel != null)
		{
			Detail(b, detail, npc, sel, hits);
		}
		else
		{
			Hearth.CardSlip(b, detail);
			Hearth.InkMiddle(b, Tr.Get("web.noTies", "还没和谁有来往。"), detail, Hearth.QuillPale, 0.8f);
		}

		if (stacked)
		{
			Hearth.EndClip(b);
			_personScroll.Finish(b, _right, detail.Bottom + 8);
		}
	}

	private void Graph(SpriteBatch b, Rectangle r, string npc, IReadOnlyList<Tie> ties, Hits hits)
	{
		Point c = r.Center;
		int n = ties.Count;
		int node = n <= 10 ? 60 : n <= 18 ? 48 : 38;
		int radius = Math.Max(80, Math.Min(r.Width, r.Height) / 2 - node / 2 - 42);
		_graphNodes.Clear();
		for (int i = 0; i < n; i++)
		{
			double angle = -Math.PI / 2 + i * 2 * Math.PI / Math.Max(1, n);
			int nx = c.X + (int)(Math.Cos(angle) * radius);
			int ny = c.Y + (int)(Math.Sin(angle) * radius);
			_graphNodes.Add((ties[i], new Rectangle(nx - node / 2, ny - node / 2, node, node)));
		}

		double timeSec = Game1.currentGameTime != null ? Game1.currentGameTime.TotalGameTime.TotalSeconds : 0.0;
		Vector2 centerVec = new Vector2(c.X, c.Y);
		for (int i = 0; i < _graphNodes.Count; i++)
		{
			(Tie t, Rectangle box) = _graphNodes[i];
			bool sel = Same(t.Other(npc), _other);
			DrawStyledEdge(b, centerVec, new Vector2(box.Center.X, box.Center.Y), t, sel, timeSec, i);
		}

		Rectangle center = new Rectangle(c.X - 50, c.Y - 50, 100, 100);
		Hearth.FillRounded(b, Hearth.Inflate(center, 6), Hearth.Slip, 16);
		Kit.Avatar(b, center, Ctx, npc);
		string cn = Ctx.Display(npc);
		Rectangle tag = new Rectangle(c.X - (int)Hearth.Width(cn, 0.8f) / 2 - 12, center.Bottom + 8, (int)Hearth.Width(cn, 0.8f) + 24, 32);
		Hearth.FillRounded(b, tag, Hearth.Quill * 0.85f, 16);
		Hearth.InkMiddle(b, cn, tag, Hearth.Slip, 0.8f);

		for (int i = 0; i < _graphNodes.Count; i++)
		{
			(Tie t, Rectangle box) = _graphNodes[i];
			string other = t.Other(npc);
			bool sel = Same(other, _other);
			Color color = StyleColor(t);
			Rectangle hitRect = Hearth.Inflate(box, 6);
			bool hover = Hearth.Hover(hitRect);
			if (hover)
			{
				_hoverTie = t;
				_hoverNpc = other;
			}

			Hearth.FillRounded(b, Hearth.Inflate(box, sel || hover ? 5 : 3), sel || hover ? color : Hearth.Slip, 12);
			Kit.Avatar(b, box, Ctx, other);
			string name = Hearth.Truncate(Ctx.Display(other), node + 50, 0.62f);
			float nw = Hearth.Width(name, 0.62f);
			Hearth.Ink(b, name, new Vector2(box.Center.X - nw / 2f, box.Bottom + 6), sel ? Hearth.Quill : Hearth.QuillSoft, 0.62f);

			if (_pickOtherActions.TryGetValue(other, out Action? act))
			{
				hits.Add(hitRect, act, r);
			}
			AddFocus(86200 + i, hitRect, "node_" + other);
		}

		DrawGraphLegend(b, r);
	}

	private static void DrawStyledEdge(SpriteBatch b, Vector2 from, Vector2 to, Tie t, bool selected, double timeSec, int index)
	{
		Vector2 d = to - from;
		float len = d.Length();
		if (len < 1f)
		{
			return;
		}
		Vector2 perp = new Vector2(-d.Y / len, d.X / len);
		float alpha = selected ? 1f : 0.78f;

		switch (t.Style)
		{
			case LinkStyle.MarriedGold:
			{
				Color gold = MarriedGoldColor * alpha;
				float thick = selected ? 3.2f : 2.4f;
				Vector2 offset = perp * 2.8f;
				Hearth.Line(b, from + offset, to + offset, gold, thick);
				Hearth.Line(b, from - offset, to - offset, gold, thick);

				float u = (float)((timeSec * 0.45 + index * 0.19) % 1.0);
				Vector2 shimmer = Vector2.Lerp(from, to, u);
				Hearth.FillRounded(b, new Rectangle((int)shimmer.X - 4, (int)shimmer.Y - 4, 8, 8), MarriedShimmerColor, 4);
				break;
			}
			case LinkStyle.RomancePink:
			{
				Color pink = RomancePinkColor * alpha;
				float thick = 2.5f + t.Intensity * 4.2f + (selected ? 2f : 0f);
				Hearth.Line(b, from, to, pink, thick);

				float u = (float)((timeSec * 0.35 + index * 0.27) % 1.0);
				float pulse = 0.85f + 0.25f * MathF.Sin((float)timeSec * 4.5f + index);
				int sz = Math.Max(5, (int)(7 * pulse));
				Vector2 bead = Vector2.Lerp(from, to, u);
				Hearth.FillRounded(b, new Rectangle((int)bead.X - sz / 2, (int)bead.Y - sz / 2, sz, sz), RomanceBeadColor, 4);
				break;
			}
			case LinkStyle.ConflictRed:
			{
				const int segs = 7;
				float thick = 2.2f + t.Intensity * 3.5f + (selected ? 1.5f : 0f);
				float amp = (selected ? 6.5f : 5.0f) * (0.85f + 0.2f * MathF.Sin((float)timeSec * 5.2f + index));
				Vector2 prev = from;
				for (int k = 1; k <= segs; k++)
				{
					Vector2 next = k == segs
						? to
						: Vector2.Lerp(from, to, k / (float)segs) + perp * ((k & 1) == 1 ? amp : -amp);
					Color segColor = ((k & 1) == 1 ? Hearth.Berry : Hearth.Rust) * alpha;
					Hearth.Line(b, prev, next, segColor, thick);
					prev = next;
				}
				break;
			}
			default:
			{
				Color color = BondColor(t.Bond) * (selected ? 1f : 0.7f);
				float thick = 2f + t.Intensity * 5f + (selected ? 2f : 0f);
				Hearth.Line(b, from, to, color, thick);
				break;
			}
		}
	}

	private static void DrawGraphLegend(SpriteBatch b, Rectangle r)
	{
		int lx = r.X + 14;
		int ly = r.Bottom - 32;
		DrawLegendEntry(b, ref lx, ly, r.Right - 14, MarriedGoldColor, Tr.Get("web.legend.married", "已婚"));
		DrawLegendEntry(b, ref lx, ly, r.Right - 14, RomancePinkColor, Tr.Get("web.legend.romance", "恋爱"));
		DrawLegendEntry(b, ref lx, ly, r.Right - 14, Hearth.Berry, Tr.Get("web.legend.conflict", "冲突"));
		DrawLegendEntry(b, ref lx, ly, r.Right - 14, Hearth.Leaf, Tr.Get("web.legend.friends", "好友"));
	}

	private static void DrawLegendEntry(SpriteBatch b, ref int lx, int ly, int maxRight, Color color, string label)
	{
		int need = 18 + (int)Hearth.Width(label, 0.62f) + 16;
		if (lx + need > maxRight)
		{
			return;
		}
		Hearth.FillRounded(b, new Rectangle(lx, ly + 6, 12, 12), color, 4);
		Hearth.Ink(b, label, new Vector2(lx + 17, ly), Hearth.QuillSoft, 0.62f);
		lx += need;
	}

	private void Detail(SpriteBatch b, Rectangle r, string npc, Tie t, Hits hits)
	{
		Color c = StyleColor(t);
		Hearth.CardSlip(b, r);
		Rectangle head = new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, 120);
		Hearth.FillRounded(b, head, Color.Lerp(c, Hearth.Slip, 0.84f), 12);
		Hearth.Fill(b, new Rectangle(head.X, head.Bottom - 12, head.Width, 12), Color.Lerp(c, Hearth.Slip, 0.84f));
		string other = t.Other(npc);
		Rectangle a = new Rectangle(r.X + 22, r.Y + 22, 64, 64);
		Rectangle o = new Rectangle(a.Right + 40, r.Y + 22, 64, 64);
		Hearth.Line(b, new Vector2(a.Right, a.Center.Y), new Vector2(o.X, o.Center.Y), c, 4f);
		Kit.Avatar(b, a, Ctx, npc);
		Kit.Avatar(b, o, Ctx, other);
		int tx = o.Right + 18;
		Hearth.InkBold(b, Hearth.Truncate(Ctx.Display(other), r.Right - tx - 16, 0.95f), new Vector2(tx, r.Y + 24), Hearth.Quill, 0.95f);
		Hearth.Tag(b, new Vector2(tx, r.Y + 60), BondName(t.Bond), c, Hearth.Slip, 0.7f);

		Rectangle footerBtn = new Rectangle(r.X + 20, r.Bottom - 54, r.Width - 40, 40);
		Rectangle scrollView = new Rectangle(r.X, head.Bottom, r.Width, Math.Max(40, footerBtn.Y - 8 - head.Bottom));

		int x = r.X + 24;
		int w = r.Width - 48;
		EnsureDetailWrapCache(t, w - 24);

		Hearth.BeginClip(b, scrollView);
		int y = head.Bottom + 14 - _detailScroll.Offset;
		int hintLh = Hearth.LineHeight(0.78f);
		for (int i = 0; i < _detailHintLines.Count; i++)
		{
			Hearth.Ink(b, _detailHintLines[i], new Vector2(x, y), Hearth.QuillSoft, 0.78f);
			y += hintLh;
		}
		y += 14;
		Meter(b, x, ref y, w, Tr.Get("web.affinity", "好感"), t.Affinity, RomancePinkColor);
		Meter(b, x, ref y, w, Tr.Get("web.trust", "信任"), t.Trust, Hearth.Leaf);
		Meter(b, x, ref y, w, Tr.Get("web.tension", "紧张"), t.Tension, Hearth.Berry);

		string meta = Tr.Get("web.encounters", "碰过 {{count}} 次面", ("count", t.Encounters));
		if (t.LastTotalDay > 0)
		{
			int ago = Math.Max(0, AppData.Today - t.LastTotalDay);
			meta += " · " + (ago == 0 ? Tr.Get("web.today", "今天") : ago == 1 ? Tr.Get("web.yesterday", "昨天") : Tr.Get("web.daysAgo", "{{count}} 天前", ("count", ago)));
		}
		Hearth.Ink(b, meta, new Vector2(x, y + 2), Hearth.QuillPale, 0.68f);
		y += 40;
		Kit.SectionTitle(b, Tr.Get("web.memories", "一起经历的事"), x, y);
		y += 36;
		if (t.Memories.Count == 0)
		{
			Hearth.Ink(b, Tr.Get("web.noMemories", "还没有一起经历过什么。"), new Vector2(x, y), Hearth.QuillPale, 0.72f);
			y += 28;
		}
		else
		{
			int memLh = Hearth.LineHeight(0.72f);
			for (int i = 0; i < t.Memories.Count && i < _detailMemoryLines.Count; i++)
			{
				PairMemory m = t.Memories[i];
				List<string> lines = _detailMemoryLines[i];
				Color tone = VillageMap.ToneOf(m.Tone) switch
				{
					MemoryTone.Warm => RomancePinkColor,
					MemoryTone.Playful => Hearth.Amber,
					MemoryTone.Tense => Hearth.Berry,
					_ => Hearth.QuillPale
				};
				Hearth.FillRounded(b, new Rectangle(x, y + 2, 4, Math.Max(12, lines.Count * memLh - 4)), tone, 2);
				for (int k = 0; k < lines.Count; k++)
				{
					Hearth.Ink(b, lines[k], new Vector2(x + 16, y), Hearth.Quill, 0.72f);
					y += memLh;
				}
				y += 10;
			}
		}
		Hearth.EndClip(b);
		_detailScroll.Finish(b, scrollView, y, 8);

		Hearth.PressPlate(b, footerBtn, Tr.Get("web.viewChronicle", "查看大事记"), primary: false, hover: Hearth.Hover(footerBtn), scale: 0.78f);
		hits.Add(footerBtn, _viewChronicleAction);
		AddFocus(86300, footerBtn, "web_view_chronicle");
	}

	private void EnsureDetailWrapCache(Tie t, int memWrapW)
	{
		int w = Math.Max(80, memWrapW);
		if (ReferenceEquals(_cachedDetailTie, t) && _cachedDetailWidth == w)
		{
			return;
		}
		_cachedDetailTie = t;
		_cachedDetailWidth = w;
		_detailHintLines.Clear();
		_detailHintLines.AddRange(Hearth.WrapLines(BondHint(t.Bond), w + 24, 0.78f));

		_detailMemoryLines.Clear();
		for (int i = 0; i < t.Memories.Count; i++)
		{
			_detailMemoryLines.Add(Hearth.WrapLines(ShellText.Clean(t.Memories[i].Summary), w, 0.72f));
		}
	}

	private void DrawHoverTooltip(SpriteBatch b)
	{
		if (_hoverTie == null)
		{
			return;
		}
		Tie t = _hoverTie;
		string title = _hoverNpc != null
			? Ctx.Display(_hoverNpc)
			: Ctx.Display(t.A) + " · " + Ctx.Display(t.B);
		string bondLine = BondName(t.Bond);

		bool hasConflict = t.HasActiveConflict || t.Style == LinkStyle.ConflictRed;
		bool hasSetback = _hoverNpc != null
			? _setbackNpcs.Contains(_hoverNpc)
			: (_setbackNpcs.Contains(t.A) || _setbackNpcs.Contains(t.B));

		string badgeLine = "";
		if (t.MilestoneCount > 0)
		{
			badgeLine = Tr.Get("web.tip.milestones", "共同里程碑 {{count}} 项", ("count", t.MilestoneCount));
		}
		if (hasConflict)
		{
			string cText = Tr.Get("web.tip.conflict", "冲突/冷战中");
			badgeLine = badgeLine.Length > 0 ? badgeLine + " · " + cText : cText;
		}
		if (hasSetback)
		{
			string sText = Tr.Get("web.tip.setback", "心愿遇挫待救场");
			badgeLine = badgeLine.Length > 0 ? badgeLine + " · " + sText : sText;
		}

		int textW = (int)MathF.Max(Hearth.Width(title, 0.78f), Hearth.Width(bondLine, 0.7f));
		if (badgeLine.Length > 0)
		{
			textW = (int)MathF.Max(textW, Hearth.Width(badgeLine, 0.66f));
		}
		int tipW = Math.Clamp(textW + 32, 170, 340);
		int tipH = badgeLine.Length > 0 ? 94 : 68;

		int mx = Game1.getMouseX() + 18;
		int my = Game1.getMouseY() + 18;
		int maxW = Math.Min(_lastArea.Right, Game1.uiViewport.Width - 12);
		int maxH = Math.Min(_lastArea.Bottom, Game1.uiViewport.Height - 12);
		if (mx + tipW > maxW)
		{
			mx = Math.Max(12, Game1.getMouseX() - tipW - 12);
		}
		if (my + tipH > maxH)
		{
			my = Math.Max(12, Game1.getMouseY() - tipH - 12);
		}

		Rectangle tip = new Rectangle(mx, my, tipW, tipH);
		Hearth.CastShadow(b, tip, 8, 3);
		Hearth.Bordered(b, tip, Hearth.Slip, hasConflict ? Hearth.Berry : Hearth.Amber, 8, 2);
		Hearth.InkBold(b, Hearth.Truncate(title, tipW - 24, 0.78f), new Vector2(tip.X + 12, tip.Y + 10), Hearth.Quill, 0.78f);
		Hearth.Ink(b, Hearth.Truncate(bondLine, tipW - 24, 0.7f), new Vector2(tip.X + 12, tip.Y + 36), StyleColor(t), 0.7f);
		if (badgeLine.Length > 0)
		{
			Hearth.Ink(b, Hearth.Truncate(badgeLine, tipW - 24, 0.66f), new Vector2(tip.X + 12, tip.Y + 60), hasConflict ? Hearth.Berry : Hearth.Rust, 0.66f);
		}
	}

	private void AddFocus(int id, Rectangle bounds, string name)
	{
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
		cc.myID = id;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		_focusTargets.Add(cc);
	}

	private void RebuildFocusChain()
	{
		int count = _focusTargets.Count;
		for (int i = 0; i < count; i++)
		{
			ClickableComponent a = _focusTargets[i];
			int ax = a.bounds.Center.X;
			int ay = a.bounds.Center.Y;
			int bestLeft = -1, bestRight = -1, bestUp = ClickableComponent.SNAP_AUTOMATIC, bestDown = -1;
			int bestLeftScore = int.MaxValue, bestRightScore = int.MaxValue, bestUpScore = int.MaxValue, bestDownScore = int.MaxValue;
			for (int j = 0; j < count; j++)
			{
				if (i == j)
				{
					continue;
				}
				ClickableComponent b = _focusTargets[j];
				int dx = b.bounds.Center.X - ax;
				int dy = b.bounds.Center.Y - ay;
				int adx = Math.Abs(dx);
				int ady = Math.Abs(dy);
				bool overlapY = b.bounds.Top < a.bounds.Bottom && b.bounds.Bottom > a.bounds.Top;
				bool overlapX = b.bounds.Left < a.bounds.Right && b.bounds.Right > a.bounds.Left;

				if (dx < -4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestLeftScore) { bestLeftScore = score; bestLeft = b.myID; }
				}
				if (dx > 4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestRightScore) { bestRightScore = score; bestRight = b.myID; }
				}
				if (dy < -4 && (overlapX || ady >= adx / 2))
				{
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestUpScore) { bestUpScore = score; bestUp = b.myID; }
				}
				if (dy > 4 && (overlapX || ady >= adx / 2))
				{
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestDownScore) { bestDownScore = score; bestDown = b.myID; }
				}
			}
			a.leftNeighborID = bestLeft;
			a.rightNeighborID = bestRight;
			a.upNeighborID = bestUp;
			a.downNeighborID = bestDown;
		}
	}

	private static void Meter(SpriteBatch b, int x, ref int y, int w, string label, float value, Color color)
	{
		Hearth.Ink(b, label, new Vector2(x, y), Hearth.Quill, 0.72f);
		string pct = (int)Math.Round(value * 100) + "%";
		Hearth.Ink(b, pct, new Vector2(x + w - Hearth.Width(pct, 0.68f), y), Hearth.QuillSoft, 0.68f);
		Rectangle track = new Rectangle(x + 70, y + 9, w - 70 - 60, 12);
		Hearth.FillRounded(b, track, Hearth.Seam, 6);
		Hearth.FillRounded(b, new Rectangle(track.X, track.Y, Math.Max(12, (int)(track.Width * value)), track.Height), color, 6);
		y += 36;
	}

	private static Color StyleColor(Tie t) => t.Style switch
	{
		LinkStyle.MarriedGold => MarriedGoldColor,
		LinkStyle.RomancePink => RomancePinkColor,
		LinkStyle.ConflictRed => Hearth.Berry,
		_ => BondColor(t.Bond)
	};

	public static Color BondColor(Bond b) => b switch
	{
		Bond.Couple => RomancePinkColor,
		Bond.Crush => new Color(236, 140, 176),
		Bond.BestFriends => Hearth.LeafDeep,
		Bond.OddFriends => new Color(186, 118, 56),
		Bond.Friends => Hearth.Leaf,
		Bond.Acquaintances => new Color(172, 160, 140),
		Bond.Awkward => Hearth.Amber,
		Bond.Tense => Hearth.Rust,
		Bond.Rivals => Hearth.Berry,
		_ => Hearth.QuillPale
	};

	private static readonly Dictionary<Bond, (Func<string> Name, Func<string> Hint)> BondWords = new()
	{
		[Bond.Couple] = (() => Tr.Get("web.bond.couple", "情侣"), () => Tr.Get("web.hint.couple", "一对恋人，全镇都知道。")),
		[Bond.Crush] = (() => Tr.Get("web.bond.crush", "暗生情愫"), () => Tr.Get("web.hint.crush", "两人之间有点说不清的意思……")),
		[Bond.BestFriends] = (() => Tr.Get("web.bond.best", "至交"), () => Tr.Get("web.hint.best", "又亲近又信得过，有事一定互相帮。")),
		[Bond.OddFriends] = (() => Tr.Get("web.bond.odd", "奇妙的友谊"), () => Tr.Get("web.hint.odd", "谁都没想到这两人会走到一块。")),
		[Bond.Friends] = (() => Tr.Get("web.bond.friends", "朋友"), () => Tr.Get("web.hint.friends", "处得挺好。")),
		[Bond.Acquaintances] = (() => Tr.Get("web.bond.acquaintances", "点头之交"), () => Tr.Get("web.hint.acquaintances", "见面打个招呼，也就这样。")),
		[Bond.Awkward] = (() => Tr.Get("web.bond.awkward", "有点别扭"), () => Tr.Get("web.hint.awkward", "最近见面有点不自在。")),
		[Bond.Tense] = (() => Tr.Get("web.bond.tense", "关系紧张"), () => Tr.Get("web.hint.tense", "两人眼下有点疙瘩。")),
		[Bond.Rivals] = (() => Tr.Get("web.bond.rivals", "死对头"), () => Tr.Get("web.hint.rivals", "较劲较到全镇都看得出来。")),
		[Bond.Strangers] = (() => Tr.Get("web.bond.strangers", "不太熟"), () => Tr.Get("web.hint.strangers", "几乎没打过交道。"))
	};

	public static string BondName(Bond b) => BondWords.TryGetValue(b, out var words) ? words.Name() : BondWords[Bond.Strangers].Name();

	private static string BondHint(Bond b) => BondWords.TryGetValue(b, out var words) ? words.Hint() : BondWords[Bond.Strangers].Hint();

	private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
