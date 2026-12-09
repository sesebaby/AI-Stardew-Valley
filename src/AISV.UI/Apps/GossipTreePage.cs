using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Social.Gossip;
using AISV.Core.Text;
using AISV.Game.Social;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>左栏列出八卦，右栏是原话、传开后的版本和变味多少，下面画传播路线与干预按钮；点人名高亮他听到这话的那条路。</summary>
internal sealed class GossipTreePage : ShellPage
{
	private static readonly Color CrimsonCard = new Color(252, 224, 220);
	private static readonly Color CrimsonAccent = new Color(214, 62, 54);
	private static readonly Color CrimsonBorder = new Color(192, 68, 52);
	private static readonly Color TimberOutline = new Color(66, 44, 28);
	private static readonly Color VividCrimsonLine = new Color(224, 52, 46);

	private static readonly PixelArt GoldStar = PixelArt.Of(
		PixelArt.Inks(('g', new Color(246, 198, 48)), ('o', new Color(142, 92, 16))),
		"......o......",
		".....ogo.....",
		"....ogggo....",
		"....ogggo....",
		"oooogggggoooo",
		"ogggggggggggo",
		".ogggggggggo.",
		"..ogggggggo..",
		"...ogggggo...",
		"..ogggogggo..",
		"..oggo.oggo..",
		".ogoo...oogo.",
		".oo.......oo.");

	private static readonly PixelArt Megaphone = PixelArt.Of(
		PixelArt.Inks(('o', new Color(136, 30, 26)), ('r', new Color(224, 62, 54)), ('h', new Color(255, 224, 212))),
		"........oo..",
		"......ooro..",
		"....oorhro..",
		"..oorrhhro..",
		"oorrrrrrro..",
		"orrrrrrrro..",
		"oorrrrrrro..",
		"..oorrrrro..",
		"...oroo.....",
		"...oro......",
		"...oo.......",
		"............");

	private sealed class NodeCache
	{
		public string Name = "";
		public string Chip = "";
		public string How = "";
		public int ChipWidth;
		public int NameWidth;
		public bool FirstHand;
		public Color ChipFill;
		public Color ChipInk;
		public string DrawChip = "";
		public int DrawChipWidth;
		public int CachedAvailRow = -1;
		public string TruncatedHow = "";
		public string TruncatedName = "";
		public int CachedAvailHow = -1;
		public int CachedAvailName = -1;
		public Action? Click;
	}

	private sealed class CaseCache
	{
		public string Key = "";
		public string Date = "";
		public string TruncDate = "";
		public string Known = "";
		public string TruncKnown = "";
		public float KnownWidth;
		public float TruncKnownWidth;
		public Color PipColor;
		public string Spread = "";
		public float SpreadWidth;
		public string? MostDistortedNpc;
		public int MaxDepth;
		public Action? SelectClick;
		public Action? ClarifyClick;
		public Action? StatementClick;
		public Action? CounterMartClick;
		public Action? CounterPierreClick;
		public Action? CounterShiftClick;
		public List<string> ListLines = new List<string>();
		public List<string> FactLines = new List<string>();
		public List<string> ToldLines = new List<string>();
		public List<NodeCache> Nodes = new List<NodeCache>();
	}

	private readonly Scroller _listScroll = new Scroller();
	private readonly Scroller _treeScroll = new Scroller();
	private readonly Flip _flip = new Flip();
	private readonly HashSet<TrailNode> _path = new HashSet<TrailNode>();
	private readonly Dictionary<TrailNode, Point> _anchors = new Dictionary<TrailNode, Point>();
	private readonly List<CaseCache> _caseCache = new List<CaseCache>();
	private readonly List<string> _chainLines = new List<string>();
	private readonly List<string> _approxLines = new List<string>();
	private readonly List<string> _toastLines = new List<string>();

	private List<GossipCase> _cases = new List<GossipCase>();
	private int _index;
	private string? _focus;
	private bool _loaded;
	private int _seenVersion = -1;
	private bool _counterOpen;
	private string _toast = "";
	private float _toastTimer;

	private Rectangle _list;
	private Rectangle _tree;

	private int _cachedListWidth = -1;
	private int _cachedStoryWidth = -1;
	private bool _cachedStoryCompact;
	private int _cachedTreeWidth = -1;
	private int _cachedToastWidth = -1;
	private string _cachedToastText = "";
	private int _cachedChainIndex = -1;
	private string? _cachedChainFocus;
	private int _cachedChainWidth = -1;
	private readonly Action _toggleCounterClick;

	private string _lblEmpty = "";
	private string _lblEmptyHint = "";
	private string _lblFact = "";
	private string _lblTold = "";
	private string _lblMeterHint = "";
	private float _lblMeterHintW;
	private string _lblFaithful = "";
	private string _lblStretched = "";
	private string _lblDistorted = "";
	private float _lblStretchedW;
	private float _lblDistortedW;
	private string _lblTreeTitle = "";
	private string _lblVillage = "";
	private string _lblStatusClarified = "";
	private string _lblStatusStatement = "";
	private string _lblStatusCountered = "";
	private string _lblStatusBackfired = "";
	private string _btnClarify = "";
	private string _btnStatement = "";
	private string _btnCounter = "";
	private string _btnCounterMart = "";
	private string _btnCounterPierre = "";
	private string _btnCounterShift = "";

	public GossipTreePage(ShellContext ctx) : base(ctx)
	{
		_toggleCounterClick = () =>
		{
			_counterOpen = !_counterOpen;
			Game1.playSound("smallSelect");
		};
	}

	public override string Title => Tr.Get("gtree.title", "八卦树");

	public override void Reload()
	{
		int ver = Ctx.GossipIntervention?.Version ?? 0;
		if (_loaded && ver == _seenVersion)
		{
			return;
		}
		Reload(keepSelection: _loaded);
	}

	private void Reload(bool keepSelection)
	{
		string? prevKey = keepSelection && _index >= 0 && _index < _cases.Count
			? GossipInterventionService.KeyOf(_cases[_index].Entry)
			: null;

		_loaded = true;
		_seenVersion = Ctx.GossipIntervention?.Version ?? 0;
		_cases = AppData.Gossip(Ctx);
		RefreshStaticLabels();

		if (prevKey != null)
		{
			int found = -1;
			for (int i = 0; i < _cases.Count; i++)
			{
				if (string.Equals(GossipInterventionService.KeyOf(_cases[i].Entry), prevKey, StringComparison.OrdinalIgnoreCase))
				{
					found = i;
					break;
				}
			}
			_index = found >= 0 ? found : Math.Clamp(_index, 0, Math.Max(0, _cases.Count - 1));
		}
		else
		{
			_index = 0;
			_focus = null;
			_counterOpen = false;
			_treeScroll.Reset();
		}

		RebuildCaseCache();
		_cachedListWidth = -1;
		_cachedStoryWidth = -1;
		_cachedTreeWidth = -1;
		_cachedChainIndex = -1;
	}

	public override void Update()
	{
		if (Ctx.GossipIntervention is { } gi && gi.Version != _seenVersion)
		{
			Reload(keepSelection: true);
		}
		if (_toastTimer > 0f)
		{
			float dt = (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
			_toastTimer -= Math.Clamp(dt, 0f, 0.1f);
			if (_toastTimer <= 0f)
			{
				_toastTimer = 0f;
				_toast = "";
			}
		}
	}

	private void RefreshStaticLabels()
	{
		_lblEmpty = Tr.Get("gtree.empty", "山谷里还没人说八卦");
		_lblEmptyHint = Tr.Get("gtree.emptyHint", "过一两天，等村里有了新鲜事再来看。");
		_lblFact = Tr.Get("gtree.fact", "发生了什么");
		_lblTold = Tr.Get("gtree.told", "镇上是这么传的");
		_lblMeterHint = Tr.Get("gtree.meterHint", "最走样的版本离事实有多远");
		_lblMeterHintW = Hearth.Width(_lblMeterHint, 0.62f);
		_lblFaithful = FidelityName(Fidelity.Faithful);
		_lblStretched = FidelityName(Fidelity.Stretched);
		_lblDistorted = FidelityName(Fidelity.Distorted);
		_lblStretchedW = Hearth.Width(_lblStretched, 0.6f);
		_lblDistortedW = Hearth.Width(_lblDistorted, 0.6f);
		_lblTreeTitle = Tr.Get("gtree.tree", "谁告诉了谁");
		_lblVillage = Tr.Get("gtree.village", "全村");
		_lblStatusClarified = Tr.Get("gtree.status.clarified", "已澄清");
		_lblStatusStatement = Tr.Get("gtree.status.statement", "声明已排队");
		_lblStatusCountered = Tr.Get("gtree.status.countered", "已反向放风");
		_lblStatusBackfired = Tr.Get("gtree.status.backfired", "放风被识破");
		_btnClarify = Tr.Get("gtree.btn.clarify", "当面澄清");
		_btnStatement = Tr.Get("gtree.btn.statement", "周报声明 {{cost}}g", ("cost", GossipIntervention.StatementCost));
		_btnCounter = Tr.Get("gtree.btn.counter", "反向放风");
		_btnCounterMart = Tr.Get("gtree.counter.mart", "超市造势");
		_btnCounterPierre = Tr.Get("gtree.counter.pierre", "商战放风");
		_btnCounterShift = Tr.Get("gtree.counter.shift", "转移焦点");
	}

	private void RebuildCaseCache()
	{
		_caseCache.Clear();
		string firstHandChip = Tr.Get("gtree.firsthand", "第一手");
		for (int i = 0; i < _cases.Count; i++)
		{
			GossipCase g = _cases[i];
			Trail t = g.Trail;
			string known = Tr.Get("gtree.knownBy", "传到了 {{count}} 人耳朵里", ("count", t.KnownBy));
			string spread = t.Steps == 0
				? Tr.Get("gtree.sameDay", "{{count}} 人知道，都是当天听说的", ("count", t.KnownBy))
				: Tr.Get("gtree.days", "{{count}} 人听过，走了 {{days}} 天", ("count", t.KnownBy), ("days", t.Steps));

			string? worstNpc = null;
			float worstDrift = -1f;
			int maxDepth = 0;
			List<NodeCache> nodes = new List<NodeCache>(t.Rows.Count);
			for (int j = 0; j < t.Rows.Count; j++)
			{
				TrailNode n = t.Rows[j];
				if (n.Depth > maxDepth)
				{
					maxDepth = n.Depth;
				}
				if (n.Npc.Length > 0 && n.Drift > worstDrift)
				{
					worstDrift = n.Drift;
					worstNpc = n.Npc;
				}
				string name = n.Npc.Length > 0 ? Ctx.Display(n.Npc) : _lblVillage;
				bool firstHand = n.How is HeardHow.Origin or HeardHow.Witness;
				string chip = firstHand ? firstHandChip : FidelityName(n.Fidelity);
				Color cc = firstHand ? Hearth.LeafDeep : FidelityColor(n.Fidelity);
				string nodeNpc = n.Npc;
				nodes.Add(new NodeCache
				{
					Name = name,
					Chip = chip,
					How = HowText(n),
					ChipWidth = Hearth.TagWidth(chip, 0.62f),
					NameWidth = (int)Hearth.Width(name, 0.76f),
					FirstHand = firstHand,
					ChipFill = Color.Lerp(cc, Color.White, 0.8f),
					ChipInk = Color.Lerp(cc, Hearth.Quill, 0.3f),
					Click = nodeNpc.Length > 0 ? () =>
					{
						Game1.playSound("smallSelect");
						_focus = Same(_focus, nodeNpc) ? null : nodeNpc;
					} : null
				});
			}

			int caseIdx = i;
			string key = GossipInterventionService.KeyOf(g.Entry);
			string? worstTarget = worstNpc;
			_caseCache.Add(new CaseCache
			{
				Key = key,
				Date = ShellText.Date(g.Entry.Day, g.Entry.Season, g.Entry.Year),
				Known = known,
				KnownWidth = Hearth.Width(known, 0.62f),
				PipColor = FidelityColor(GossipTrail.FidelityOf(t.MaxDrift)),
				Spread = spread,
				SpreadWidth = Hearth.Width(spread, 0.72f),
				MostDistortedNpc = worstNpc,
				MaxDepth = maxDepth,
				SelectClick = () => Select(caseIdx),
				ClarifyClick = () =>
				{
					if (Ctx.GossipIntervention is { } svc)
					{
						string? target = !string.IsNullOrWhiteSpace(_focus) ? _focus : worstTarget;
						if (target != null)
						{
							RunOutcome(svc.Clarify(key, target));
						}
					}
				},
				StatementClick = () =>
				{
					if (Ctx.GossipIntervention is { } svc)
					{
						RunOutcome(svc.BuyPressStatement(key));
					}
				},
				CounterMartClick = () =>
				{
					_counterOpen = false;
					if (Ctx.GossipIntervention is { } svc)
					{
						RunOutcome(svc.CounterRumor(key, CounterRumorAngle.PromoteMart));
					}
				},
				CounterPierreClick = () =>
				{
					_counterOpen = false;
					if (Ctx.GossipIntervention is { } svc)
					{
						RunOutcome(svc.CounterRumor(key, CounterRumorAngle.UndercutPierre));
					}
				},
				CounterShiftClick = () =>
				{
					_counterOpen = false;
					if (Ctx.GossipIntervention is { } svc)
					{
						RunOutcome(svc.CounterRumor(key, CounterRumorAngle.ShiftFocus));
					}
				},
				Nodes = nodes
			});
		}
	}

	private void EnsureListLines(int width)
	{
		if (_cachedListWidth == width)
		{
			return;
		}
		_cachedListWidth = width;
		int cardW = width + 28;
		int maxKnownW = Math.Max(60, cardW - 36 - 20 - 64);
		for (int i = 0; i < _cases.Count; i++)
		{
			GossipCase g = _cases[i];
			CaseCache cc = _caseCache[i];
			cc.TruncKnown = cc.KnownWidth <= maxKnownW ? cc.Known : Hearth.Truncate(cc.Known, maxKnownW, 0.62f);
			cc.TruncKnownWidth = cc.KnownWidth <= maxKnownW ? cc.KnownWidth : Hearth.Width(cc.TruncKnown, 0.62f);
			int availDateW = Math.Max(40, cardW - 36 - (int)cc.TruncKnownWidth - 20);
			cc.TruncDate = Hearth.Truncate(cc.Date, availDateW, 0.62f);
			List<string> dst = cc.ListLines;
			dst.Clear();
			string headline = g.Told.Length > 0 ? g.Told : g.Fact;
			List<string> wrapped = Hearth.WrapLines(headline, width, 0.74f);
			int take = Math.Min(2, wrapped.Count);
			for (int k = 0; k < take; k++)
			{
				dst.Add(wrapped[k]);
			}
		}
	}

	private void EnsureStoryLines(int width, bool compact)
	{
		if (_cachedStoryWidth == width && _cachedStoryCompact == compact)
		{
			return;
		}
		_cachedStoryWidth = width;
		_cachedStoryCompact = compact;
		int maxFact = compact ? 2 : 4;
		int maxTold = compact ? 2 : 3;
		for (int i = 0; i < _cases.Count; i++)
		{
			GossipCase g = _cases[i];
			CaseCache cc = _caseCache[i];
			cc.FactLines.Clear();
			List<string> fact = Hearth.WrapLines(g.Fact, width, 0.8f);
			int takeFact = Math.Min(maxFact, fact.Count);
			for (int k = 0; k < takeFact; k++)
			{
				cc.FactLines.Add(fact[k]);
			}
			cc.ToldLines.Clear();
			if (g.Told.Length > 0)
			{
				List<string> told = Hearth.WrapLines("“" + g.Told + "”", width, 0.76f);
				int takeTold = Math.Min(maxTold, told.Count);
				for (int k = 0; k < takeTold; k++)
				{
					cc.ToldLines.Add(told[k]);
				}
			}
		}
	}

	private void EnsureApproxLines(int width)
	{
		if (_cachedTreeWidth == width)
		{
			return;
		}
		_cachedTreeWidth = width;
		_approxLines.Clear();
		_approxLines.AddRange(Hearth.WrapLines(Tr.Get("gtree.approx", "有几步是推出来的：旧八卦、合并过的八卦，村里记不清每一步是谁传给谁。"), width, 0.64f));
	}

	private void EnsureChainLines(TrailNode? focus, int width)
	{
		if (_cachedChainIndex == _index && Same(_cachedChainFocus, _focus) && _cachedChainWidth == width)
		{
			return;
		}
		_cachedChainIndex = _index;
		_cachedChainFocus = _focus;
		_cachedChainWidth = width;
		_chainLines.Clear();
		if (focus == null || focus.Teller == null)
		{
			return;
		}
		string chain = string.Join(" › ", focus.PathFromRoot().Select(n => n.Npc.Length > 0 ? Ctx.Display(n.Npc) : _lblVillage));
		_chainLines.AddRange(Hearth.WrapLines(Tr.Get("gtree.chain", "传话的路：{{chain}}", ("chain", chain)), width, 0.7f));
	}

	public override void Scroll(int direction)
	{
		if (Hearth.Hover(_list))
		{
			_listScroll.Wheel(direction);
		}
		else
		{
			_treeScroll.Wheel(direction);
		}
	}

	public override bool KeyPress(Keys key)
	{
		if (key is Keys.Up or Keys.Down && _cases.Count > 0)
		{
			Select(Math.Clamp(_index + (key == Keys.Down ? 1 : -1), 0, _cases.Count - 1));
			return true;
		}
		return _treeScroll.PageKeys(key, _tree.Height - 60);
	}

	private void Select(int i)
	{
		if (i != _index)
		{
			_index = i;
			_focus = null;
			_counterOpen = false;
			_treeScroll.Reset();
			Game1.playSound("smallSelect");
		}
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (!_loaded)
		{
			Reload();
		}
		if (_cases.Count == 0)
		{
			Kit.Empty(b, new Rectangle(area.X, area.Y + area.Height / 3, area.Width, 80), _lblEmpty, _lblEmptyHint);
			return;
		}
		if (Flip.Applies(area))
		{
			_flip.Draw(b, area, hits, r =>
			{
				_list = Hearth.Inflate(r, -12);
				List(b, hits);
			}, r =>
			{
				_list = Rectangle.Empty;
				Story(b, Hearth.Inflate(r, -12), _cases[_index], _caseCache[_index], hits);
			});
			return;
		}
		_list = new Rectangle(area.X + 12, area.Y + 12, Math.Clamp(area.Width / 3, 300, 400), area.Height - 24);
		List(b, hits);
		Rectangle right = new Rectangle(_list.Right + 18, area.Y + 12, area.Right - 12 - _list.Right - 18, area.Height - 24);
		Story(b, right, _cases[_index], _caseCache[_index], hits);
	}

	public override bool StepBack() => _flip.StepBack();

	private void List(SpriteBatch b, Hits hits)
	{
		Hearth.Bordered(b, _list, Hearth.ParchmentDeep, Hearth.Seam, 12);
		Rectangle view = Hearth.Inflate(_list, -6);
		EnsureListLines(view.Width - 46);
		Hearth.BeginClip(b, view);
		int y = view.Y + 4 - _listScroll.Offset;
		int lh = Hearth.LineHeight(0.74f);
		for (int i = 0; i < _cases.Count; i++)
		{
			CaseCache cc = _caseCache[i];
			int h = 44 + cc.ListLines.Count * lh + 10;
			Rectangle r = new Rectangle(view.X + 4, y, view.Width - 18, h);
			if (r.Bottom >= view.Y && r.Y <= view.Bottom)
			{
				bool sel = i == _index;
				if (sel)
				{
					Hearth.FillRounded(b, r, Hearth.Slip, 10);
					Hearth.FillRounded(b, new Rectangle(r.X, r.Y + 10, 4, r.Height - 20), Hearth.Leaf, 2);
				}
				else if (Hearth.Hover(r, view))
				{
					Hearth.FillRounded(b, r, Hearth.Slip * 0.6f, 10);
				}
				Hearth.Ink(b, cc.TruncDate, new Vector2(r.X + 16, r.Y + 10), Hearth.QuillPale, 0.62f);
				Hearth.Ink(b, cc.TruncKnown, new Vector2(r.Right - 14 - cc.TruncKnownWidth, r.Y + 10), Hearth.QuillSoft, 0.62f);
				Hearth.FillRounded(b, new Rectangle((int)(r.Right - 14 - cc.TruncKnownWidth - 16), r.Y + 15, 10, 10), cc.PipColor, 5);
				int ly = r.Y + 36;
				for (int k = 0; k < cc.ListLines.Count; k++)
				{
					Hearth.Ink(b, cc.ListLines[k], new Vector2(r.X + 16, ly), sel ? Hearth.Quill : Hearth.QuillSoft, 0.74f);
					ly += lh;
				}
				if (cc.SelectClick != null)
				{
					hits.Add(r, cc.SelectClick, view);
				}
			}
			y += h + 6;
		}
		Hearth.EndClip(b);
		_listScroll.Finish(b, view, y, 6);
	}

	private void Story(SpriteBatch b, Rectangle r, GossipCase g, CaseCache cc, Hits hits)
	{
		int x = r.X, w = r.Width;
		int y = r.Y;
		bool compact = r.Height < 640;
		EnsureStoryLines(w - 60, compact);

		int noteTop = compact ? 40 : 44;
		int notePad = compact ? 10 : 16;
		int gap = compact ? 6 : 10;
		Rectangle note = new Rectangle(x, y, w, noteTop + cc.FactLines.Count * Hearth.LineHeight(0.8f) + notePad);
		Hearth.Bordered(b, note, new Color(255, 250, 230), new Color(232, 214, 160), 12);
		Hearth.InkBold(b, _lblFact, new Vector2(note.X + 24, note.Y + (compact ? 12 : 14)), Hearth.Amber, 0.75f);
		DrawStatusPill(b, g.Entry.Intervened, note);
		int ly = note.Y + noteTop;
		int factLh = Hearth.LineHeight(0.8f);
		for (int i = 0; i < cc.FactLines.Count; i++)
		{
			Hearth.Ink(b, cc.FactLines[i], new Vector2(note.X + 24, ly), Hearth.Quill, 0.8f);
			ly += factLh;
		}
		y = note.Bottom + gap;

		if (cc.ToldLines.Count > 0)
		{
			int toldLh = Hearth.LineHeight(0.76f);
			int bubbleTop = compact ? 36 : 40;
			int bubblePad = compact ? 10 : 14;
			Rectangle bubble = new Rectangle(x, y, w, bubbleTop + cc.ToldLines.Count * toldLh + bubblePad);
			Hearth.Bordered(b, bubble, Hearth.RosePale, Hearth.Rose * 0.5f, 12);
			Hearth.InkBold(b, _lblTold, new Vector2(bubble.X + 24, bubble.Y + (compact ? 10 : 12)), Hearth.Rose, 0.72f);
			ly = bubble.Y + bubbleTop;
			for (int i = 0; i < cc.ToldLines.Count; i++)
			{
				Hearth.Ink(b, cc.ToldLines[i], new Vector2(bubble.X + 24, ly), Hearth.Quill, 0.76f);
				ly += toldLh;
			}
			y = bubble.Bottom + gap;
		}

		y = Meter(b, g.Trail, cc, x, y, w) + (compact ? 6 : 8);
		y = InterventionBar(b, g, cc, x, y, w, hits) + (compact ? 8 : 10);
		_tree = new Rectangle(x, y, w, Math.Max(160, r.Bottom - y));
		Tree(b, g, cc, hits, compact);
		DrawToast(b, r);
	}

	private void DrawStatusPill(SpriteBatch b, string intervened, Rectangle note)
	{
		if (string.IsNullOrWhiteSpace(intervened))
		{
			return;
		}
		string label;
		Color fill;
		Color ink;
		switch (intervened.Trim().ToLowerInvariant())
		{
			case "clarified":
				label = _lblStatusClarified;
				fill = Hearth.LeafPale;
				ink = Hearth.LeafDeep;
				break;
			case "statement":
				label = _lblStatusStatement;
				fill = Hearth.AmberPale;
				ink = new Color(146, 94, 10);
				break;
			case "countered":
				label = _lblStatusCountered;
				fill = new Color(255, 232, 196);
				ink = Hearth.Rust;
				break;
			case "backfired":
				label = _lblStatusBackfired;
				fill = CrimsonCard;
				ink = new Color(180, 42, 38);
				break;
			default:
				return;
		}
		int pw = Hearth.TagWidth(label, 0.64f);
		Hearth.Tag(b, new Vector2(note.Right - 16 - pw, note.Y + 8), label, fill, ink, 0.64f);
	}

	/// <summary>走样表：绿→金→红的条，标出传得最走样的那个版本。</summary>
	private int Meter(SpriteBatch b, Trail t, CaseCache cc, int x, int y, int w)
	{
		Hearth.Ink(b, cc.Spread, new Vector2(x + 4, y), Hearth.QuillSoft, 0.72f);
		if (cc.SpreadWidth + _lblMeterHintW + 24 <= w)
		{
			Hearth.Ink(b, _lblMeterHint, new Vector2(x + w - _lblMeterHintW - 4, y + 4), Hearth.QuillPale, 0.62f);
		}
		Rectangle bar = new Rectangle(x + 4, y + 32, w - 8, 14);
		const int steps = 48;
		for (int i = 0; i < steps; i++)
		{
			float f = i / (float)(steps - 1);
			Color c = f < 0.5f ? Color.Lerp(FidelityColor(Fidelity.Faithful), FidelityColor(Fidelity.Stretched), f * 2) : Color.Lerp(FidelityColor(Fidelity.Stretched), FidelityColor(Fidelity.Distorted), (f - 0.5f) * 2);
			Hearth.Fill(b, new Rectangle(bar.X + bar.Width * i / steps, bar.Y, bar.Width / steps + 1, bar.Height), c * 0.85f);
		}
		int mx = bar.X + (int)(bar.Width * Math.Clamp(t.MaxDrift, 0f, 1f));
		Hearth.Bordered(b, new Rectangle(mx - 9, bar.Center.Y - 13, 18, 26), Hearth.Slip, Hearth.Quill, 6, 3);
		Hearth.Ink(b, _lblFaithful, new Vector2(bar.X, bar.Bottom + 6), Hearth.QuillPale, 0.6f);
		Hearth.Ink(b, _lblStretched, new Vector2(bar.Center.X - _lblStretchedW / 2f, bar.Bottom + 6), Hearth.QuillPale, 0.6f);
		Hearth.Ink(b, _lblDistorted, new Vector2(bar.Right - _lblDistortedW, bar.Bottom + 6), Hearth.QuillPale, 0.6f);
		return bar.Bottom + 32;
	}

	private int InterventionBar(SpriteBatch b, GossipCase g, CaseCache cc, int x, int y, int w, Hits hits)
	{
		GossipInterventionService? svc = Ctx.GossipIntervention;
		string key = cc.Key;
		string? clarifyTarget = !string.IsNullOrWhiteSpace(_focus) ? _focus : cc.MostDistortedNpc;
		bool canClarify = svc != null && clarifyTarget != null && svc.CanClarify(g.Entry, clarifyTarget, out _);
		bool alreadyStatement = string.Equals(g.Entry.Intervened, "statement", StringComparison.OrdinalIgnoreCase);
		bool lowGold = (Game1.player?.Money ?? 0) < GossipIntervention.StatementCost;
		bool canStatement = svc != null && !alreadyStatement && !lowGold && svc.CanBuyStatement(g.Entry, out _);
		bool canCounter = svc != null && svc.CanCounterRumor(g.Entry, out _);
		if (!canCounter)
		{
			_counterOpen = false;
		}

		const int btnH = 38;
		const int gap = 8;
		bool forceTwoRows = w < 680;
		int bx = x;
		int by = y;

		int w1 = Math.Min(w, (int)Hearth.Width(_btnClarify, 0.74f) + 28);
		int w2 = Math.Min(w, (int)Hearth.Width(_btnStatement, 0.74f) + 28);
		int w3 = Math.Min(w, (int)Hearth.Width(_btnCounter, 0.74f) + 28);

		Rectangle r1 = new Rectangle(bx, by, w1, btnH);
		Hearth.PressPlate(b, r1, _btnClarify, primary: canClarify, hover: Hearth.Hover(r1), disabled: !canClarify, scale: 0.74f);
		if (svc != null && clarifyTarget != null && cc.ClarifyClick != null)
		{
			hits.Add(r1, cc.ClarifyClick);
		}
		bx += w1 + gap;

		if (bx + w2 > x + w)
		{
			bx = x;
			by += btnH + 6;
		}
		Rectangle r2 = new Rectangle(bx, by, w2, btnH);
		Hearth.PressPlate(b, r2, _btnStatement, primary: false, hover: Hearth.Hover(r2), disabled: !canStatement, scale: 0.74f);
		if (svc != null && !alreadyStatement && !lowGold && cc.StatementClick != null)
		{
			hits.Add(r2, cc.StatementClick);
		}
		bx += w2 + gap;

		if (forceTwoRows || bx + w3 > x + w)
		{
			bx = x;
			by += btnH + 6;
		}
		Rectangle r3 = new Rectangle(bx, by, w3, btnH);
		Hearth.PressPlate(b, r3, _btnCounter, primary: _counterOpen && canCounter, hover: Hearth.Hover(r3), disabled: !canCounter, scale: 0.74f);
		if (canCounter)
		{
			hits.Add(r3, _toggleCounterClick);
		}

		int bottom = by + btnH;
		if (_counterOpen && canCounter && svc != null)
		{
			int cy = bottom + 6;
			int cx = x;
			const int subH = 34;
			DrawCounterChoice(b, hits, _btnCounterMart, cc.CounterMartClick, x, w, ref cx, ref cy, subH, gap);
			DrawCounterChoice(b, hits, _btnCounterPierre, cc.CounterPierreClick, x, w, ref cx, ref cy, subH, gap);
			DrawCounterChoice(b, hits, _btnCounterShift, cc.CounterShiftClick, x, w, ref cx, ref cy, subH, gap);
			bottom = cy + subH;
		}
		return bottom;
	}

	private static void DrawCounterChoice(SpriteBatch b, Hits hits, string label, Action? click, int rowX, int rowW, ref int cx, ref int cy, int subH, int gap)
	{
		int cw = Math.Min(rowW, (int)Hearth.Width(label, 0.7f) + 24);
		if (cx > rowX && cx + cw > rowX + rowW)
		{
			cx = rowX;
			cy += subH + 6;
		}
		Rectangle r = new Rectangle(cx, cy, cw, subH);
		Hearth.PressPlate(b, r, label, primary: false, hover: Hearth.Hover(r), scale: 0.7f);
		if (click != null)
		{
			hits.Add(r, click);
		}
		cx += cw + gap;
	}

	private void RunOutcome(GossipInterventionOutcome outcome)
	{
		Game1.playSound(outcome.Ok ? "purchaseClick" : "cancel");
		_toast = outcome.Summary;
		_toastTimer = 4f;
		_cachedToastWidth = -1;
		Reload(keepSelection: true);
	}

	private void Tree(SpriteBatch b, GossipCase g, CaseCache cc, Hits hits, bool compact)
	{
		Trail t = g.Trail;
		Hearth.Bordered(b, _tree, Hearth.Slip, Hearth.SlipEdge, 12);
		Rectangle view = new Rectangle(_tree.X + 4, _tree.Y + 4, _tree.Width - 8, _tree.Height - 8);
		TrailNode? focus = _focus == null ? null : t.Find(_focus);
		_path.Clear();
		for (TrailNode? p = focus; p != null; p = p.Teller)
		{
			_path.Add(p);
		}

		EnsureChainLines(focus, view.Width - 40);
		EnsureApproxLines(view.Width - 40);

		Hearth.BeginClip(b, view);
		int y = view.Y + (compact ? 8 : 12) - _treeScroll.Offset;
		Hearth.InkBold(b, _lblTreeTitle, new Vector2(view.X + 20, y), Hearth.LeafDeep, 0.8f);
		y += compact ? 28 : 34;
		if (_chainLines.Count > 0)
		{
			int clh = Hearth.LineHeight(0.7f);
			for (int i = 0; i < _chainLines.Count; i++)
			{
				Hearth.Ink(b, _chainLines[i], new Vector2(view.X + 20, y), Hearth.Leaf, 0.7f);
				y += clh;
			}
			y += 6;
		}

		const int rowH = 64, av = 40;
		int maxIndentW = Math.Max(80, view.Width - 260);
		int indent = cc.MaxDepth > 0 ? Math.Min(46, Math.Max(14, maxIndentW / cc.MaxDepth)) : 46;
		_anchors.Clear();
		int top = y;
		for (int i = 0; i < t.Rows.Count; i++)
		{
			TrailNode n = t.Rows[i];
			int nx = view.X + 20 + n.Depth * indent;
			_anchors[n] = new Point(nx + av / 2, y + 8 + av);
			y += rowH;
		}

		bool neutralized = string.Equals(g.Entry.Intervened, "clarified", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(g.Entry.Intervened, "statement", StringComparison.OrdinalIgnoreCase);

		// 第一遍画未高亮连线，第二遍再画高亮链路以保证描边压在上面。
		DrawConnectors(b, t, view, top, rowH, indent, av, highlightedPass: false, neutralized);
		DrawConnectors(b, t, view, top, rowH, indent, av, highlightedPass: true, neutralized);

		double seconds = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		double phase = seconds * 16.0;
		int shakeX = (int)Math.Round(Math.Sin(phase) * 2.0);
		int shakeY = (int)Math.Round(Math.Cos(phase * 1.3) * 1.0);
		float pulse1 = 0.45f + 0.55f * (float)(0.5 + 0.5 * Math.Sin(phase * 0.7));
		float pulse2 = 0.45f + 0.55f * (float)(0.5 + 0.5 * Math.Sin(phase * 0.7 - 1.2));

		y = top;
		for (int i = 0; i < t.Rows.Count; i++)
		{
			TrailNode n = t.Rows[i];
			NodeCache nc = cc.Nodes[i];
			int nx = view.X + 20 + n.Depth * indent;
			Rectangle row = new Rectangle(nx - 6, y + 2, view.Right - 14 - (nx - 6), rowH - 4);
			if (row.Bottom >= view.Y && row.Y <= view.Bottom)
			{
				bool on = _path.Contains(n);
				bool distorted = n.Fidelity == Fidelity.Distorted && !neutralized;
				if (distorted)
				{
					if (on)
					{
						Hearth.Bordered(b, row, CrimsonCard, CrimsonBorder, 10, 2);
					}
					else
					{
						Color wash = Hearth.Hover(row, view) ? Color.Lerp(CrimsonCard, Hearth.Honey, 0.25f) : CrimsonCard;
						Hearth.FillRounded(b, row, wash, 10);
					}
					Hearth.FillRounded(b, new Rectangle(row.X, row.Y + 8, 4, row.Height - 16), CrimsonAccent, 2);
				}
				else if (on)
				{
					Hearth.FillRounded(b, row, Hearth.Honey, 10);
				}
				else if (Hearth.Hover(row, view))
				{
					Hearth.FillRounded(b, row, Hearth.ParchmentDeep, 10);
				}

				Rectangle a = new Rectangle(nx, y + 8, av, av);
				if (n.Npc.Length > 0)
				{
					Kit.Avatar(b, a, Ctx, n.Npc);
				}
				else
				{
					Hearth.Glyph(b, a, Hearth.QuillPale, "?");
				}

				int tx = a.Right + 12;
				int totalInnerW = Math.Max(0, row.Right - 10 - tx);
				int rightReserve = distorted ? 38 : 6;
				int starReserve = n.How == HeardHow.Origin ? 32 : 0;
				int rowKey = (totalInnerW << 1) | (distorted ? 1 : 0);
				if (nc.CachedAvailRow != rowKey)
				{
					nc.CachedAvailRow = rowKey;
					int maxChipW = Math.Max(44, totalInnerW - 60 - rightReserve);
					if (totalInnerW < rightReserve + 48)
					{
						nc.DrawChip = "";
						nc.DrawChipWidth = 0;
					}
					else if (nc.ChipWidth <= maxChipW)
					{
						nc.DrawChip = nc.Chip;
						nc.DrawChipWidth = nc.ChipWidth;
					}
					else
					{
						nc.DrawChip = Hearth.Truncate(nc.Chip, Math.Max(16, maxChipW - 18), 0.62f);
						nc.DrawChipWidth = Hearth.TagWidth(nc.DrawChip, 0.62f);
					}
				}

				int tagX = row.Right - 10 - nc.DrawChipWidth;
				int availNoStar = Math.Max(0, tagX - tx - rightReserve);
				bool showStar = n.How == HeardHow.Origin && (availNoStar - starReserve) >= 28;
				int availName = Math.Max(0, availNoStar - (showStar ? starReserve : 0));
				if (nc.CachedAvailName != availName)
				{
					nc.CachedAvailName = availName;
					nc.TruncatedName = availName >= 16
						? (nc.NameWidth <= availName ? nc.Name : Hearth.Truncate(nc.Name, availName, 0.76f))
						: "";
				}
				if (nc.TruncatedName.Length > 0)
				{
					Hearth.InkBold(b, nc.TruncatedName, new Vector2(tx, y + 8), Hearth.Quill, 0.76f);
				}

				if (showStar)
				{
					int drawnNameW = Math.Min(nc.NameWidth, availName);
					GoldStar.Draw(b, tx + drawnNameW + 6, y + 6, 2);
				}

				if (nc.DrawChipWidth > 0)
				{
					Hearth.Tag(b, new Vector2(tagX, y + 16), nc.DrawChip, nc.ChipFill, nc.ChipInk, 0.62f);
				}

				if (distorted && tagX - 36 >= a.Right + 4)
				{
					int megaX = tagX - 36 + shakeX;
					int megaY = y + 12 + shakeY;
					Megaphone.Draw(b, megaX, megaY, 2);
					int waveX = megaX + 22;
					int waveCenterY = megaY + 11;
					Hearth.Fill(b, new Rectangle(waveX, waveCenterY - 2, 2, 4), CrimsonAccent * pulse1);
					Hearth.Fill(b, new Rectangle(waveX + 4, waveCenterY - 3, 2, 6), CrimsonAccent * pulse2);
				}

				int availHow = Math.Max(0, tagX - (distorted ? 40 : 10) - tx);
				if (nc.CachedAvailHow != availHow)
				{
					nc.CachedAvailHow = availHow;
					nc.TruncatedHow = availHow >= 20 ? Hearth.Truncate(nc.How, availHow, 0.64f) : "";
				}
				if (nc.TruncatedHow.Length > 0)
				{
					Hearth.Ink(b, nc.TruncatedHow, new Vector2(tx, y + 34), Hearth.QuillSoft, 0.64f);
				}

				if (nc.Click != null)
				{
					hits.Add(row, nc.Click, view);
				}
			}
			y += rowH;
		}

		y += 10;
		if (t.Approximate)
		{
			int alh = Hearth.LineHeight(0.64f);
			for (int i = 0; i < _approxLines.Count; i++)
			{
				Hearth.Ink(b, _approxLines[i], new Vector2(view.X + 20, y), Hearth.QuillPale, 0.64f);
				y += alh;
			}
		}
		Hearth.EndClip(b);
		_treeScroll.Finish(b, view, y + 12, 8);
	}

	private void DrawConnectors(SpriteBatch b, Trail t, Rectangle view, int top, int rowH, int indent, int av, bool highlightedPass, bool neutralized)
	{
		if (!highlightedPass)
		{
			int y = top;
			for (int i = 0; i < t.Rows.Count; i++)
			{
				TrailNode n = t.Rows[i];
				if (n.Teller != null && !_path.Contains(n) && _anchors.TryGetValue(n.Teller, out Point from))
				{
					int nx = view.X + 20 + n.Depth * indent;
					int cy = y + 8 + av / 2;
					int vLen = Math.Max(0, cy - from.Y);
					int hLen = Math.Max(0, nx - from.X);
					Hearth.Fill(b, new Rectangle(from.X - 1, from.Y, 2, vLen), Hearth.Seam);
					if (hLen > 0)
					{
						Hearth.Fill(b, new Rectangle(from.X - 1, cy - 1, hLen, 2), Hearth.Seam);
					}
				}
				y += rowH;
			}
			return;
		}

		// 高亮链路分两层画：先画全部深棕外框与拐点底托，再画纯白/亮红内线与 5×5 拐点亮斑。
		int outlineY = top;
		for (int i = 0; i < t.Rows.Count; i++)
		{
			TrailNode n = t.Rows[i];
			if (n.Teller != null && _path.Contains(n) && _anchors.TryGetValue(n.Teller, out Point from))
			{
				int nx = view.X + 20 + n.Depth * indent;
				int cy = outlineY + 8 + av / 2;
				int vLen = Math.Max(0, cy - from.Y);
				int hLen = Math.Max(0, nx - from.X);
				Hearth.Fill(b, new Rectangle(from.X - 2, from.Y, 5, vLen + 3), TimberOutline);
				if (hLen > 0)
				{
					Hearth.Fill(b, new Rectangle(from.X - 2, cy - 2, hLen + 2, 5), TimberOutline);
				}
				Hearth.Fill(b, new Rectangle(from.X - 3, cy - 3, 7, 7), TimberOutline);
			}
			outlineY += rowH;
		}

		int innerY = top;
		for (int i = 0; i < t.Rows.Count; i++)
		{
			TrailNode n = t.Rows[i];
			if (n.Teller != null && _path.Contains(n) && _anchors.TryGetValue(n.Teller, out Point from))
			{
				int nx = view.X + 20 + n.Depth * indent;
				int cy = innerY + 8 + av / 2;
				int vLen = Math.Max(0, cy - from.Y);
				int hLen = Math.Max(0, nx - from.X);
				bool pathDistorted = n.Fidelity == Fidelity.Distorted && !neutralized;
				Color inner = pathDistorted ? VividCrimsonLine : Color.White;
				Hearth.Fill(b, new Rectangle(from.X - 1, from.Y, 3, vLen + 2), inner);
				if (hLen > 0)
				{
					Hearth.Fill(b, new Rectangle(from.X - 1, cy - 1, hLen + 1, 3), inner);
				}
				Hearth.Fill(b, new Rectangle(from.X - 2, cy - 2, 5, 5), Color.White);
			}
			innerY += rowH;
		}
	}

	private void DrawToast(SpriteBatch b, Rectangle pane)
	{
		if (_toast.Length == 0 || _toastTimer <= 0f)
		{
			return;
		}
		int maxW = Math.Max(220, Math.Min(pane.Width - 20, 560));
		if (_cachedToastWidth != maxW || !string.Equals(_cachedToastText, _toast, StringComparison.Ordinal))
		{
			_cachedToastWidth = maxW;
			_cachedToastText = _toast;
			_toastLines.Clear();
			float singleW = Hearth.Width(_toast, 0.76f);
			if (!_toast.Contains('\n') && (int)Math.Ceiling(singleW) <= maxW - 32)
			{
				_toastLines.Add(_toast);
			}
			else
			{
				List<string> wrapped = Hearth.WrapLines(_toast, maxW - 44, 0.76f);
				if (wrapped.Count == 2 && wrapped[1].Trim().Length <= 4)
				{
					int balancedW = Math.Max(180, (int)Math.Ceiling(singleW * 0.62f));
					List<string> balanced = Hearth.WrapLines(_toast, balancedW, 0.76f);
					if (balanced.Count == 2 && balanced[1].Trim().Length > wrapped[1].Trim().Length)
					{
						wrapped = balanced;
					}
				}
				int take = Math.Min(3, wrapped.Count);
				for (int i = 0; i < take; i++)
				{
					_toastLines.Add(wrapped[i]);
				}
			}
		}
		int lh = Hearth.LineHeight(0.76f);
		int widest = 0;
		for (int i = 0; i < _toastLines.Count; i++)
		{
			widest = Math.Max(widest, (int)Math.Ceiling(Hearth.Width(_toastLines[i], 0.76f)));
		}
		int boxW = Math.Clamp(widest + 48, 220, maxW);
		int boxH = Math.Max(44, 18 + _toastLines.Count * lh);
		Rectangle tip = new Rectangle(pane.Center.X - boxW / 2, pane.Bottom - boxH - 4, boxW, boxH);
		Hearth.CastShadow(b, tip, 12, 3);
		Hearth.Bordered(b, tip, Hearth.Slip, Hearth.SlipEdge, 12);
		int ty = tip.Y + (tip.Height - _toastLines.Count * lh) / 2 + 2;
		for (int i = 0; i < _toastLines.Count; i++)
		{
			float lw = Hearth.Width(_toastLines[i], 0.76f);
			Hearth.Ink(b, _toastLines[i], new Vector2(tip.Center.X - lw / 2f, ty), Hearth.Quill, 0.76f);
			ty += lh;
		}
	}

	private string HowText(TrailNode n)
	{
		string teller = n.Teller == null || n.Teller.Npc.Length == 0 ? Tr.Get("gtree.someone", "有人") : Ctx.Display(n.Teller.Npc);
		string how = n.How switch
		{
			HeardHow.Origin => n.Npc.Length > 0 ? Tr.Get("gtree.how.origin", "最早说起的人") : Tr.Get("gtree.how.originUnknown", "不知道是谁先说的"),
			HeardHow.Witness => Tr.Get("gtree.how.witness", "亲眼看见的"),
			HeardHow.Mentioned => Tr.Get("gtree.how.mentioned", "这话本来就在说他"),
			HeardHow.Close => Tr.Get("gtree.how.close", "最先听说，是{{name}}讲的", ("name", teller)),
			HeardHow.Spread => n.Step == 1 ? Tr.Get("gtree.how.nextDay", "隔天从{{name}}那儿得知", ("name", teller)) : Tr.Get("gtree.how.later", "过了 {{days}} 天，{{name}}才提起", ("days", n.Step), ("name", teller)),
			_ => Tr.Get("gtree.how.unclear", "知道这事，不过没人看见是谁讲的")
		};
		if (n.How is HeardHow.Origin or HeardHow.Witness)
		{
			return how;
		}
		int pct = (int)Math.Round(n.Drift * 100);
		string drift = n.Fidelity switch
		{
			Fidelity.Faithful => Tr.Get("gtree.hint.faithful", "和事实差不多（走样 {{percent}}%）", ("percent", pct)),
			Fidelity.Stretched => Tr.Get("gtree.hint.stretched", "大体是真的，路上多了点戏（走样 {{percent}}%）", ("percent", pct)),
			_ => Tr.Get("gtree.hint.distorted", "转了太多手，早不是那么回事了（走样 {{percent}}%）", ("percent", pct))
		};
		return how + " · " + drift;
	}

	private static string FidelityName(Fidelity f) => f switch
	{
		Fidelity.Faithful => Tr.Get("gtree.ver.faithful", "八九不离十"),
		Fidelity.Stretched => Tr.Get("gtree.ver.stretched", "添油加醋"),
		_ => Tr.Get("gtree.ver.distorted", "传走样了")
	};

	private static Color FidelityColor(Fidelity f) => f switch
	{
		Fidelity.Faithful => new Color(96, 168, 64),
		Fidelity.Stretched => new Color(222, 166, 50),
		_ => new Color(214, 76, 60)
	};

	private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
