using System;
using System.Collections.Generic;
using AISV.Core.Life;
using AISV.Core.Social.Conflicts;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>
/// 小镇大事记回放与心愿/救场/永久地标面板（供 VillageMapPage Mode 1 与 Mode 2 复用，零稳态 GC）。
/// </summary>
internal sealed class LifeChroniclePanel
{
	private static readonly Color GoldColor = new(218, 165, 58);
	private static readonly Color RoseColor = new(224, 104, 146);
	private static readonly TownConflictBook EmptyConflictBook = new();

	private static readonly string[] FilterKeys = { "all", "wish", "romance", "conflict" };

	private sealed class ChronicleCardCache
	{
		public LifeChronicleItem Item = null!;
		public string DateLabel = "";
		public string KindLabel = "";
		public string CleanTitle = "";
		public string CleanSummary = "";
		public Color BadgeColor;
		public List<string> SummaryLines { get; } = new(4);
		public int CachedWrapW;
	}

	private sealed class SetbackCardCache
	{
		public LifeGoal Goal = null!;
		public LifeGoalDef Def = null!;
		public LifeSetbackDef Setback = null!;
		public string NpcDisplay = "";
		public string GoalTitle = "";
		public string DisplayHeader = "";
		public string SetbackTitle = "";
		public string SetbackPrompt = "";
		public string GoldBtnLabel = "";
		public string ItemBtnLabel = "";
		public string ItemReqHint = "";
		public bool HasItemOption;
		public Action RescueByGold = static () => { };
		public Action RescueByItem = static () => { };
		public List<string> PromptLines { get; } = new(4);
		public int CachedWrapW;
	}

	private sealed class ActiveGoalCache
	{
		public LifeGoal Goal = null!;
		public LifeGoalDef Def = null!;
		public string NpcDisplay = "";
		public string GoalTitle = "";
		public string DisplayHeader = "";
		public string StepText = "";
		public string ProgressLabel = "";
		public float ProgressRatio;
		public bool WaitingHelp;
		public List<string> StepLines { get; } = new(3);
		public int CachedWrapW;
	}

	private sealed class CompletedGoalCache
	{
		public LifeGoal Goal = null!;
		public LifeGoalDef Def = null!;
		public string NpcDisplay = "";
		public string GoalTitle = "";
		public string DisplayHeader = "";
		public string BenefitTitle = "";
		public string BenefitSummary = "";
		public string LandmarkBadge = "";
		public bool HasLandmark;
		public List<string> SummaryLines { get; } = new(3);
		public int CachedWrapW;
	}

	private readonly Scroller _chronicleScroll = new();
	private readonly Scroller _wishesScroll = new();

	private readonly List<ChronicleCardCache> _chronicleCards = new(64);
	private readonly List<SetbackCardCache> _setbacks = new(8);
	private readonly List<ActiveGoalCache> _activeGoals = new(8);
	private readonly List<CompletedGoalCache> _completedGoals = new(36);
	private readonly List<string> _benefitStripItems = new(16);

	private readonly Dictionary<string, LifeGoalDef> _defsById = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Point> _landmarksByGoal = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _marriedPairs = new(StringComparer.OrdinalIgnoreCase);
	private readonly string[] _filterLabels = new string[4];
	private readonly Action[] _filterActions = new Action[4];

	private ShellContext? _lastCtx;
	private string _kindFilter = "all";
	private string? _npcFilter;
	private string _npcFilterLabel = "";
	private string _chronicleStatsLabel = "";
	private string _highlightLabel = "";
	private string _setbackBadgeLabel = "";
	private string _waitingHelpLabel = "";
	private string _wishesSummaryBar = "";
	private string _benefitsStripLine = "";

	private string _rescueFeedback = "";
	private bool _rescueSuccess;
	private int _rescueFeedbackUntilTick;
	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);
	private bool _dirty = true;
	private Rectangle _lastView;

	public LifeChroniclePanel()
	{
		for (int i = 0; i < FilterKeys.Length; i++)
		{
			string key = FilterKeys[i];
			_filterActions[i] = () => SetFilterKind(key);
		}
		_clearNpcFilterAction = ClearNpcFilter;
	}

	private readonly Action _clearNpcFilterAction;

	public int ActiveSetbackCount => _setbacks.Count;

	public void MarkDirty() => _dirty = true;

	public void SetNpcFilter(string? npc, ShellContext ctx)
	{
		string? trimmed = string.IsNullOrWhiteSpace(npc) ? null : npc.Trim();
		if (!string.Equals(_npcFilter, trimmed, StringComparison.OrdinalIgnoreCase))
		{
			_npcFilter = trimmed;
			_chronicleScroll.Reset();
			_dirty = true;
		}
		_lastCtx = ctx;
	}

	private void SetFilterKind(string kind)
	{
		if (!string.Equals(_kindFilter, kind, StringComparison.OrdinalIgnoreCase))
		{
			_kindFilter = kind;
			_chronicleScroll.Reset();
			Game1.playSound("smallSelect");
			if (_lastCtx != null)
			{
				RebuildSnapshots(_lastCtx);
			}
			else
			{
				_dirty = true;
			}
		}
	}

	private void ClearNpcFilter()
	{
		if (_npcFilter != null)
		{
			_npcFilter = null;
			_chronicleScroll.Reset();
			Game1.playSound("smallSelect");
			if (_lastCtx != null)
			{
				RebuildSnapshots(_lastCtx);
			}
			else
			{
				_dirty = true;
			}
		}
	}

	public bool CanScrollUp(int mode) => mode == 1 ? _chronicleScroll.Offset > 0 : mode == 2 && _wishesScroll.Offset > 0;

	public bool CanScrollDown(int mode) => mode == 1 ? _chronicleScroll.Offset < _chronicleScroll.Max : mode == 2 && _wishesScroll.Offset < _wishesScroll.Max;

	public void Scroll(int mode, int direction)
	{
		if (mode == 1)
		{
			_chronicleScroll.Wheel(direction);
		}
		else if (mode == 2)
		{
			_wishesScroll.Wheel(direction);
		}
	}

	public bool KeyPress(int mode, Keys key)
	{
		int pageH = Math.Max(160, _lastView.Height - 80);
		if (mode == 1)
		{
			return _chronicleScroll.PageKeys(key, pageH);
		}
		if (mode == 2)
		{
			return _wishesScroll.PageKeys(key, pageH);
		}
		return false;
	}

	public void RebuildSnapshots(ShellContext ctx)
	{
		_lastCtx = ctx;
		_dirty = false;
		_cachedLang = LocalizedContentManager.CurrentLanguageCode;

		_filterLabels[0] = Tr.Get("life.chronicle.filterAll", "全部");
		_filterLabels[1] = Tr.Get("life.chronicle.filterWish", "心愿");
		_filterLabels[2] = Tr.Get("life.chronicle.filterRomance", "恋爱婚后");
		_filterLabels[3] = Tr.Get("life.chronicle.filterConflict", "争吵斗殴");
		_highlightLabel = Tr.Get("life.chronicle.highlight", "高光");
		_setbackBadgeLabel = Tr.Get("life.ui.setbackBadge", "中途遇挫");
		_waitingHelpLabel = Tr.Get("life.ui.waitingHelp", "等农夫搭把手");

		IReadOnlyList<LifeGoal> goals = ctx.Life?.GoalSnapshots() ?? Array.Empty<LifeGoal>();
		IReadOnlyList<LifeGoalDef> catalogGoals = ctx.Life?.CatalogGoals() ?? Array.Empty<LifeGoalDef>();
		IReadOnlyList<Couple> couples = ctx.Life?.CoupleSnapshots() ?? Array.Empty<Couple>();
		TownConflictBook conflicts = ctx.Conflicts?.Book ?? EmptyConflictBook;

		_defsById.Clear();
		for (int i = 0; i < catalogGoals.Count; i++)
		{
			LifeGoalDef d = catalogGoals[i];
			if (!string.IsNullOrWhiteSpace(d.Id))
			{
				_defsById[d.Id] = d;
			}
		}

		_marriedPairs.Clear();
		int cohabitCount = 0;
		for (int i = 0; i < couples.Count; i++)
		{
			Couple c = couples[i];
			if (c != null && string.Equals(c.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase))
			{
				_marriedPairs.Add(PairKey(c.A, c.B));
				if (!string.IsNullOrWhiteSpace(c.SharedHome))
				{
					cohabitCount++;
				}
			}
		}

		_landmarksByGoal.Clear();
		if (ctx.Landmarks != null)
		{
			IReadOnlyList<(string GoalId, string Title, Point Tile)> landmarks = ctx.Landmarks.ResolvedLandmarks();
			for (int i = 0; i < landmarks.Count; i++)
			{
				(string goalId, _, Point tile) = landmarks[i];
				if (!string.IsNullOrWhiteSpace(goalId))
				{
					_landmarksByGoal[goalId] = tile;
				}
			}
		}

		RebuildChronicleCache(ctx, goals, couples, conflicts);
		RebuildWishesCache(ctx, goals, catalogGoals, cohabitCount);
	}

	private void RebuildChronicleCache(
		ShellContext ctx,
		IReadOnlyList<LifeGoal> goals,
		IReadOnlyList<Couple> couples,
		TownConflictBook conflicts)
	{
		_chronicleCards.Clear();
		List<LifeChronicleItem> projected = NpcConflictRules.BuildChronicle(
			goals,
			_defsById,
			couples,
			conflicts,
			_kindFilter,
			_npcFilter);

		for (int i = 0; i < projected.Count; i++)
		{
			LifeChronicleItem item = projected[i];
			bool isConflict = string.Equals(item.Kind, "conflict", StringComparison.OrdinalIgnoreCase);
			bool isWish = string.Equals(item.Kind, "wish", StringComparison.OrdinalIgnoreCase);
			bool isMarriage = !isConflict && !isWish && IsMarriageItem(item);

			Color badge = isConflict ? Hearth.Berry : (isWish || isMarriage) ? GoldColor : RoseColor;
			string kindLabel = isConflict
				? Tr.Get("life.chronicle.kindConflict", "冲突")
				: isMarriage
					? Tr.Get("life.chronicle.kindMarried", "婚后")
					: isWish
						? Tr.Get("life.chronicle.kindWish", "心愿")
						: Tr.Get("life.chronicle.kindRomance", "恋情");

			_chronicleCards.Add(new ChronicleCardCache
			{
				Item = item,
				DateLabel = FormatChronicleDate(item.Day, isConflict),
				KindLabel = kindLabel,
				CleanTitle = LocalizeNames(item.Title, ctx, item.NpcA, item.NpcB),
				CleanSummary = LocalizeNames(item.Summary, ctx, item.NpcA, item.NpcB),
				BadgeColor = badge
			});
		}

		_chronicleStatsLabel = Tr.Get("life.chronicle.count", "共 {{count}} 条大事记", ("count", _chronicleCards.Count));
		_npcFilterLabel = string.IsNullOrWhiteSpace(_npcFilter)
			? ""
			: Tr.Get("life.chronicle.npcFilter", "仅看：{{name}} ×", ("name", ctx.Display(_npcFilter)));
	}

	private void RebuildWishesCache(
		ShellContext ctx,
		IReadOnlyList<LifeGoal> goals,
		IReadOnlyList<LifeGoalDef> catalogGoals,
		int cohabitCount)
	{
		_setbacks.Clear();
		_activeGoals.Clear();
		_completedGoals.Clear();
		_benefitStripItems.Clear();

		int doneCount = 0;
		int activeCount = 0;

		for (int i = 0; i < goals.Count; i++)
		{
			LifeGoal g = goals[i];
			if (g == null || string.IsNullOrWhiteSpace(g.Npc))
			{
				continue;
			}
			_defsById.TryGetValue(g.Id, out LifeGoalDef? def);
			string npcDisp = ctx.Display(g.Npc);
			string goalTitle = def != null && !string.IsNullOrWhiteSpace(def.Goal) ? ShellText.Clean(def.Goal) : g.Id;
			string displayHeader = npcDisp + " · " + goalTitle;

			if (g.Active)
			{
				activeCount++;
				if (g.SetbackActive && def != null)
				{
					LifeSetbackDef s = LifeRules.ResolveSetbackDef(def);
					int cost = Math.Max(1, s.RescueCost > 0 ? s.RescueCost : 250);
					bool hasItem = !string.IsNullOrWhiteSpace(s.RescueItem);
					string itemName = hasItem ? ResolveItemName(s.RescueItem) : "";
					int need = Math.Max(1, s.RescueAmount);
					string goalId = g.Id;

					_setbacks.Add(new SetbackCardCache
					{
						Goal = g,
						Def = def,
						Setback = s,
						NpcDisplay = npcDisp,
						GoalTitle = goalTitle,
						DisplayHeader = displayHeader,
						SetbackTitle = ShellText.Clean(!string.IsNullOrWhiteSpace(g.SetbackTitle) ? g.SetbackTitle : s.Title),
						SetbackPrompt = ShellText.Clean(!string.IsNullOrWhiteSpace(g.SetbackPrompt) ? g.SetbackPrompt : s.Prompt),
						GoldBtnLabel = Tr.Get("life.ui.rescueGold", "花 {{cost}}G 救场", ("cost", cost)),
						ItemBtnLabel = Tr.Get("life.ui.rescueItem", "送物资救场"),
						ItemReqHint = hasItem
							? Tr.Get("life.ui.rescueItemNeed", "需 {{item}} × {{count}}", ("item", itemName), ("count", need))
							: Tr.Get("life.ui.rescueGoldOnly", "此波折仅支持金币支援"),
						HasItemOption = hasItem,
						RescueByGold = () => TriggerRescue(ctx, goalId, byGold: true),
						RescueByItem = () => TriggerRescue(ctx, goalId, byGold: false)
					});
				}

				int totalSteps = Math.Max(1, def?.Steps.Count ?? 1);
				int curStep = Math.Clamp(g.Stage, 0, totalSteps);
				string stepText = def != null && curStep > 0 && curStep <= def.Steps.Count
					? ShellText.Clean(def.Steps[curStep - 1])
					: def != null && def.Steps.Count > 0
						? ShellText.Clean(def.Steps[0])
						: Tr.Get("life.ui.justStarted", "刚刚立下心愿。");

				_activeGoals.Add(new ActiveGoalCache
				{
					Goal = g,
					Def = def ?? new LifeGoalDef { Id = g.Id, Npc = g.Npc, Goal = goalTitle },
					NpcDisplay = npcDisp,
					GoalTitle = goalTitle,
					DisplayHeader = displayHeader,
					StepText = stepText,
					ProgressLabel = Tr.Get("life.ui.stepRatio", "第 {{cur}}/{{total}} 步", ("cur", curStep), ("total", totalSteps)),
					ProgressRatio = Math.Clamp(curStep / (float)totalSteps, 0f, 1f),
					WaitingHelp = !string.IsNullOrWhiteSpace(g.HelpRequest)
				});
			}
			else if (string.Equals(g.Outcome, "done", StringComparison.OrdinalIgnoreCase))
			{
				doneCount++;
				LifeBenefitDef benefit = def != null
					? LifeRules.ResolveBenefitDef(def)
					: new LifeBenefitDef { Title = goalTitle, Summary = Tr.Get("life.ui.doneFallback", "心愿已圆满达成。") };
				bool hasLandmark = _landmarksByGoal.TryGetValue(g.Id, out Point tile);
				string landmarkBadge = hasLandmark
					? Tr.Get("life.ui.landmarkTile", "镇上地标 ({{x}}, {{y}})", ("x", tile.X), ("y", tile.Y))
					: "";

				if (g.BenefitActive && !string.IsNullOrWhiteSpace(benefit.Title))
				{
					_benefitStripItems.Add(ShellText.Clean(benefit.Title));
				}

				_completedGoals.Add(new CompletedGoalCache
				{
					Goal = g,
					Def = def ?? new LifeGoalDef { Id = g.Id, Npc = g.Npc, Goal = goalTitle },
					NpcDisplay = npcDisp,
					GoalTitle = goalTitle,
					DisplayHeader = displayHeader,
					BenefitTitle = ShellText.Clean(benefit.Title),
					BenefitSummary = ShellText.Clean(benefit.Summary),
					LandmarkBadge = landmarkBadge,
					HasLandmark = hasLandmark
				});
			}
		}

		int totalCatalog = catalogGoals.Count > 0 ? catalogGoals.Count : 34;
		int landmarkCount = _landmarksByGoal.Count;
		_wishesSummaryBar = Tr.Get(
			"life.ui.summaryBar",
			"已完成 {{done}} / {{total}} 位心愿 · 进行中 {{active}} · 婚后同居 {{cohabit}} 对 · 镇上地标 {{landmarks}} 处",
			("done", doneCount),
			("total", totalCatalog),
			("active", activeCount),
			("cohabit", cohabitCount),
			("landmarks", landmarkCount));

		_benefitsStripLine = _benefitStripItems.Count > 0
			? Tr.Get("life.ui.activeBenefits", "已生效长期回馈：{{list}}", ("list", string.Join(" · ", _benefitStripItems)))
			: "";
	}

	private void TriggerRescue(ShellContext ctx, string goalId, bool byGold)
	{
		if (ctx.Life == null)
		{
			_rescueSuccess = false;
			_rescueFeedback = Tr.Get("life.rescue.notReady", "当前无法补救心愿波折。");
			_rescueFeedbackUntilTick = Game1.ticks + 300;
			Game1.playSound("cancel");
			return;
		}
		bool ok = ctx.Life.TryRescueSetback(goalId, byGold, out string feedback);
		_rescueSuccess = ok;
		_rescueFeedback = ShellText.Clean(feedback);
		_rescueFeedbackUntilTick = Game1.ticks + 360;
		Game1.playSound(ok ? "coin" : "cancel");
		RebuildSnapshots(ctx);
	}

	public void DrawChronicle(SpriteBatch b, Rectangle area, Hits hits, ShellContext ctx, Action<int, Rectangle, string> addFocus)
	{
		if (_dirty || _cachedLang != LocalizedContentManager.CurrentLanguageCode || !ReferenceEquals(_lastCtx, ctx))
		{
			RebuildSnapshots(ctx);
		}

		int pad = 14;
		int barW = area.Width - pad * 2;
		bool narrowBar = barW < 560;
		Rectangle bar = new Rectangle(area.X + pad, area.Y + 8, barW, 42);

		int statsW = narrowBar
			? Math.Min(barW, (int)Hearth.Width(_chronicleStatsLabel, 0.7f) + 20)
			: Math.Min(220, Math.Min(barW / 3, (int)Hearth.Width(_chronicleStatsLabel, 0.7f) + 20));
		Rectangle statsRect = narrowBar
			? new Rectangle(bar.Right - statsW, bar.Bottom + 5, statsW, 32)
			: new Rectangle(bar.Right - statsW, bar.Y + 5, statsW, 32);

		int pillsMaxRight = narrowBar ? bar.Right : statsRect.X - 8;
		int availPillsW = Math.Max(180, pillsMaxRight - bar.X);
		int gapTotal = (FilterKeys.Length - 1) * 8;
		int naturalSum = gapTotal;
		for (int i = 0; i < FilterKeys.Length; i++)
		{
			naturalSum += Math.Clamp((int)Hearth.Width(_filterLabels[i], 0.76f) + 28, 72, 160);
		}
		int maxPillW = naturalSum <= availPillsW
			? 160
			: Math.Max(48, (availPillsW - gapTotal) / FilterKeys.Length);

		int fx = bar.X;
		for (int i = 0; i < FilterKeys.Length; i++)
		{
			string label = _filterLabels[i];
			int w = Math.Min(maxPillW, Math.Clamp((int)Hearth.Width(label, 0.76f) + 28, 48, 160));
			if (i == FilterKeys.Length - 1 && fx + w > pillsMaxRight)
			{
				w = Math.Max(44, pillsMaxRight - fx);
			}
			Rectangle pill = new Rectangle(fx, bar.Y + 3, w, 36);
			bool sel = string.Equals(_kindFilter, FilterKeys[i], StringComparison.OrdinalIgnoreCase);
			bool hover = Hearth.Hover(pill);
			Hearth.Bordered(b, pill, sel ? Hearth.Honey : hover ? Hearth.PlankLit : Hearth.ParchmentDeep, sel ? Hearth.Amber : Hearth.Seam, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(label, Math.Max(16, pill.Width - 12), 0.76f), pill, sel ? Hearth.Quill : Hearth.QuillSoft, 0.76f);
			hits.Add(pill, _filterActions[i]);
			addFocus(86400 + i, pill, "chronicle_filter_" + FilterKeys[i]);
			fx = pill.Right + 8;
		}

		if (narrowBar)
		{
			int strip2Y = bar.Bottom + 4;
			if (_npcFilterLabel.Length > 0)
			{
				int nw = Math.Min(210, (int)Hearth.Width(_npcFilterLabel, 0.72f) + 22);
				int maxNpcW = Math.Max(84, barW - Math.Min(statsW, barW / 2) - 8);
				nw = Math.Min(nw, maxNpcW);
				Rectangle npcPill = new Rectangle(bar.X, strip2Y, nw, 34);
				bool hover = Hearth.Hover(npcPill);
				Hearth.Bordered(b, npcPill, hover ? Hearth.AmberPale : Hearth.RosePale, Hearth.Rose, 8, 2);
				Hearth.InkMiddle(b, Hearth.Truncate(_npcFilterLabel, Math.Max(16, nw - 12), 0.72f), npcPill, Hearth.Quill, 0.72f);
				hits.Add(npcPill, _clearNpcFilterAction);
				addFocus(86410, npcPill, "chronicle_npc_clear");

				int remStatsW = Math.Min(statsW, Math.Max(70, bar.Right - npcPill.Right - 8));
				statsRect = new Rectangle(bar.Right - remStatsW, strip2Y + 1, remStatsW, 32);
			}
			else
			{
				statsRect = new Rectangle(bar.Right - statsW, strip2Y + 1, statsW, 32);
			}
		}
		else if (_npcFilterLabel.Length > 0)
		{
			int availNpc = statsRect.X - 8 - fx;
			if (availNpc >= 84)
			{
				int nw = Math.Min(210, Math.Min(availNpc, (int)Hearth.Width(_npcFilterLabel, 0.72f) + 22));
				Rectangle npcPill = new Rectangle(fx, bar.Y + 4, nw, 34);
				bool hover = Hearth.Hover(npcPill);
				Hearth.Bordered(b, npcPill, hover ? Hearth.AmberPale : Hearth.RosePale, Hearth.Rose, 8, 2);
				Hearth.InkMiddle(b, Hearth.Truncate(_npcFilterLabel, Math.Max(16, nw - 12), 0.72f), npcPill, Hearth.Quill, 0.72f);
				hits.Add(npcPill, _clearNpcFilterAction);
				addFocus(86410, npcPill, "chronicle_npc_clear");
			}
		}

		Hearth.FillRounded(b, statsRect, Hearth.ParchmentDeep, 8);
		Hearth.InkMiddle(b, Hearth.Truncate(_chronicleStatsLabel, Math.Max(16, statsRect.Width - 12), 0.7f), statsRect, Hearth.QuillSoft, 0.7f);

		int viewTop = (narrowBar ? statsRect.Bottom : bar.Bottom) + 8;
		Rectangle view = new Rectangle(area.X + pad, viewTop, barW, Math.Max(80, area.Bottom - viewTop - 8));
		_lastView = view;

		if (_chronicleCards.Count == 0)
		{
			Kit.Empty(
				b,
				new Rectangle(view.X, view.Y + view.Height / 4, view.Width, 100),
				Tr.Get("life.chronicle.empty", "还没有收录小镇大事记"),
				Tr.Get("life.chronicle.emptyHint", "等村民们许下心愿、谈起恋爱或闹出风波，这里会逐条记下来。"));
			return;
		}

		Hearth.BeginClip(b, view);
		int cardW = view.Width - 20;
		int y = view.Y + 4 - _chronicleScroll.Offset;
		int lh = Hearth.LineHeight(0.74f);

		int tagH = Hearth.LineHeight(0.66f) + 10;
		int titleRelY = Math.Max(50, 10 + tagH + 4);
		int summaryRelY = titleRelY + Hearth.LineHeight(0.84f) + 4;

		for (int i = 0; i < _chronicleCards.Count; i++)
		{
			ChronicleCardCache c = _chronicleCards[i];
			bool hasNpcA = !string.IsNullOrWhiteSpace(c.Item.NpcA);
			bool hasNpcB = !string.IsNullOrWhiteSpace(c.Item.NpcB);
			int avatarBandW = hasNpcB ? 104 : (hasNpcA ? 56 : 0);
			int textW = Math.Max(140, cardW - 74 - avatarBandW - 22);

			if (c.CachedWrapW != textW)
			{
				c.CachedWrapW = textW;
				c.SummaryLines.Clear();
				c.SummaryLines.AddRange(Hearth.WrapLines(c.CleanSummary, textW, 0.74f));
			}

			int cardH = Math.Max(98, summaryRelY + c.SummaryLines.Count * lh + 16);
			Rectangle card = new Rectangle(view.X, y, cardW, cardH);

			if (card.Bottom >= view.Y && card.Y <= view.Bottom)
			{
				Hearth.CardSlip(b, card, highlight: c.Item.Highlight);

				// Left milestone color strip & badge
				Hearth.FillRounded(b, new Rectangle(card.X + 8, card.Y + 12, 6, card.Height - 24), c.BadgeColor, 3);
				Rectangle badge = new Rectangle(card.X + 24, card.Y + 18, 28, 28);
				Hearth.Bordered(b, badge, c.BadgeColor, Hearth.Bark, 8, 2);
				Hearth.FillRounded(b, new Rectangle(badge.Center.X - 4, badge.Center.Y - 4, 8, 8), Hearth.Slip, 4);

				int tx = badge.Right + 14;
				int metaX = tx;
				Rectangle kindTag = Hearth.Tag(b, new Vector2(metaX, card.Y + 10), c.KindLabel, Color.Lerp(c.BadgeColor, Hearth.Slip, 0.78f), Hearth.Quill, 0.66f);
				metaX = kindTag.Right + 8;

				if (c.Item.Highlight)
				{
					Rectangle hiTag = Hearth.Tag(b, new Vector2(metaX, card.Y + 10), _highlightLabel, Hearth.AmberPale, Hearth.Quill, 0.66f);
					metaX = hiTag.Right + 8;
				}

				int dateMaxW = Math.Max(40, card.Right - avatarBandW - 18 - metaX);
				Hearth.Ink(b, Hearth.Truncate(c.DateLabel, dateMaxW, 0.68f), new Vector2(metaX, card.Y + 14), Hearth.QuillPale, 0.68f);

				Hearth.InkBold(b, Hearth.Truncate(c.CleanTitle, textW, 0.84f), new Vector2(tx, card.Y + titleRelY), Hearth.Quill, 0.84f);

				int sy = card.Y + summaryRelY;
				for (int k = 0; k < c.SummaryLines.Count; k++)
				{
					Hearth.Ink(b, c.SummaryLines[k], new Vector2(tx, sy), Hearth.QuillSoft, 0.74f);
					sy += lh;
				}

				if (hasNpcA)
				{
					int ax = card.Right - 16 - (hasNpcB ? 92 : 44);
					Kit.Avatar(b, new Rectangle(ax, card.Y + 16, 44, 44), ctx, c.Item.NpcA);
					if (hasNpcB)
					{
						Kit.Avatar(b, new Rectangle(ax + 48, card.Y + 16, 44, 44), ctx, c.Item.NpcB);
					}
				}
			}

			y = card.Bottom + 10;
		}

		Hearth.EndClip(b);
		_chronicleScroll.Finish(b, view, y, 8);
	}

	public void DrawWishes(SpriteBatch b, Rectangle area, Hits hits, ShellContext ctx, Action<int, Rectangle, string> addFocus)
	{
		if (_dirty || _cachedLang != LocalizedContentManager.CurrentLanguageCode || !ReferenceEquals(_lastCtx, ctx))
		{
			RebuildSnapshots(ctx);
		}

		int pad = 14;
		int summaryH = _benefitsStripLine.Length > 0 ? 68 : 42;
		Rectangle summaryBox = new Rectangle(area.X + pad, area.Y + 8, area.Width - pad * 2, summaryH);
		Hearth.Bordered(b, summaryBox, Hearth.ParchmentDeep, Hearth.Seam, 10, 2);
		Hearth.InkBold(b, Hearth.Truncate(_wishesSummaryBar, summaryBox.Width - 28, 0.78f), new Vector2(summaryBox.X + 14, summaryBox.Y + 10), Hearth.Quill, 0.78f);
		if (_benefitsStripLine.Length > 0)
		{
			Hearth.Ink(b, Hearth.Truncate(_benefitsStripLine, summaryBox.Width - 28, 0.7f), new Vector2(summaryBox.X + 14, summaryBox.Y + 38), Hearth.LeafDeep, 0.7f);
		}

		int topY = summaryBox.Bottom + 8;
		if (_rescueFeedback.Length > 0 && Game1.ticks < _rescueFeedbackUntilTick)
		{
			Rectangle toast = new Rectangle(area.X + pad, topY, area.Width - pad * 2, 38);
			Hearth.Bordered(b, toast, _rescueSuccess ? Hearth.LeafPale : Hearth.RosePale, _rescueSuccess ? Hearth.Leaf : Hearth.Berry, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(_rescueFeedback, toast.Width - 24, 0.76f), toast, Hearth.Quill, 0.76f);
			topY = toast.Bottom + 8;
		}

		Rectangle view = new Rectangle(area.X + pad, topY, area.Width - pad * 2, Math.Max(80, area.Bottom - topY - 8));
		_lastView = view;

		Hearth.BeginClip(b, view);
		int cardW = view.Width - 20;
		int y = view.Y + 6 - _wishesScroll.Offset;

		// Section 1: Active Setback Cards
		if (_setbacks.Count > 0)
		{
			Kit.SectionTitle(b, Tr.Get("life.ui.setbacksSection", "急需救场的心愿波折"), view.X + 4, y);
			y += 40;
			int lh = Hearth.LineHeight(0.74f);
			int badgeH = Hearth.LineHeight(0.68f) + 10;
			int setbackTitleRelY = Math.Max(52, 12 + badgeH + 4);
			int promptRelY = setbackTitleRelY + Hearth.LineHeight(0.8f) + 4;
			int focusIdx = 0;

			for (int i = 0; i < _setbacks.Count; i++)
			{
				SetbackCardCache s = _setbacks[i];
				int textW = Math.Max(140, cardW - 104);
				if (s.CachedWrapW != textW)
				{
					s.CachedWrapW = textW;
					s.PromptLines.Clear();
					s.PromptLines.AddRange(Hearth.WrapLines(s.SetbackPrompt, textW, 0.74f));
				}

				int btnRelY = promptRelY + s.PromptLines.Count * lh + 10;
				int cardH = btnRelY + 40 + 12;
				Rectangle card = new Rectangle(view.X, y, cardW, cardH);

				if (card.Bottom >= view.Y && card.Y <= view.Bottom)
				{
					Hearth.Bordered(b, card, Hearth.AmberPale, Hearth.Amber, 12, 3);
					Hearth.Fill(b, new Rectangle(card.X + 8, card.Y + 4, card.Width - 16, 4), Hearth.Honey);

					Kit.Avatar(b, new Rectangle(card.X + 16, card.Y + 16, 56, 56), ctx, s.Goal.Npc);
					int tx = card.X + 86;
					Rectangle badge = Hearth.Tag(b, new Vector2(tx, card.Y + 12), _setbackBadgeLabel, Hearth.Rust, Hearth.Slip, 0.68f);
					Hearth.InkBold(b, Hearth.Truncate(s.DisplayHeader, Math.Max(60, card.Right - badge.Right - 24), 0.82f), new Vector2(badge.Right + 10, card.Y + 14), Hearth.Quill, 0.82f);
					Hearth.InkBold(b, Hearth.Truncate(s.SetbackTitle, textW, 0.8f), new Vector2(tx, card.Y + setbackTitleRelY), Hearth.Berry, 0.8f);

					int py = card.Y + promptRelY;
					for (int k = 0; k < s.PromptLines.Count; k++)
					{
						Hearth.Ink(b, s.PromptLines[k], new Vector2(tx, py), Hearth.QuillSoft, 0.74f);
						py += lh;
					}

					int btnY = card.Y + btnRelY;
					int btnW = Math.Min(Math.Clamp((cardW - 110) / 3, 148, 210), Math.Max(90, (card.Right - tx - 24) / 2));
					Rectangle goldBtn = new Rectangle(tx, btnY, btnW, 40);
					Rectangle itemBtn = new Rectangle(goldBtn.Right + 12, btnY, btnW, 40);

					Hearth.PressPlate(b, goldBtn, s.GoldBtnLabel, primary: true, hover: Hearth.Hover(goldBtn, view), scale: 0.74f);
					hits.Add(goldBtn, s.RescueByGold, view);

					Hearth.PressPlate(b, itemBtn, s.ItemBtnLabel, primary: false, hover: s.HasItemOption && Hearth.Hover(itemBtn, view), disabled: !s.HasItemOption, scale: 0.74f);
					if (s.HasItemOption)
					{
						hits.Add(itemBtn, s.RescueByItem, view);
					}

					int hintX = itemBtn.Right + 12;
					if (card.Right - hintX > 80)
					{
						Hearth.Ink(b, Hearth.Truncate(s.ItemReqHint, card.Right - hintX - 12, 0.68f), new Vector2(hintX, btnY + 10), Hearth.QuillSoft, 0.68f);
					}

					if (goldBtn.Bottom >= view.Y && goldBtn.Y <= view.Bottom)
					{
						addFocus(86500 + focusIdx++, goldBtn, "setback_gold_" + i);
						if (s.HasItemOption)
						{
							addFocus(86500 + focusIdx++, itemBtn, "setback_item_" + i);
						}
					}
				}

				y = card.Bottom + 12;
			}
			y += 8;
		}

		// Section 2: Active Goals
		Kit.SectionTitle(b, Tr.Get("life.ui.activeSection", "正在推进的心愿"), view.X + 4, y);
		y += 40;
		if (_activeGoals.Count == 0)
		{
			Rectangle empty = new Rectangle(view.X, y, cardW, 56);
			if (empty.Bottom >= view.Y && empty.Y <= view.Bottom)
			{
				Hearth.FillRounded(b, empty, Hearth.ParchmentDeep, 10);
				Hearth.InkMiddle(b, Tr.Get("life.ui.noActive", "眼下没有正在推进的村民心愿。"), empty, Hearth.QuillPale, 0.74f);
			}
			y = empty.Bottom + 16;
		}
		else
		{
			int lh = Hearth.LineHeight(0.74f);
			for (int i = 0; i < _activeGoals.Count; i++)
			{
				ActiveGoalCache a = _activeGoals[i];
				int textW = Math.Max(140, cardW - 102);
				if (a.CachedWrapW != textW)
				{
					a.CachedWrapW = textW;
					a.StepLines.Clear();
					a.StepLines.AddRange(Hearth.WrapLines(a.StepText, textW, 0.74f));
				}

				int cardH = 82 + a.StepLines.Count * lh;
				Rectangle card = new Rectangle(view.X, y, cardW, cardH);

				if (card.Bottom >= view.Y && card.Y <= view.Bottom)
				{
					Hearth.CardSlip(b, card);
					Kit.Avatar(b, new Rectangle(card.X + 16, card.Y + 14, 52, 52), ctx, a.Goal.Npc);

					int tx = card.X + 82;
					int rightMetaW = (int)Hearth.Width(a.ProgressLabel, 0.7f) + 12;
					int titleMaxW = Math.Max(80, card.Right - tx - rightMetaW - 16);
					if (a.WaitingHelp)
					{
						int waitW = Hearth.TagWidth(_waitingHelpLabel, 0.66f) + 8;
						titleMaxW = Math.Max(60, titleMaxW - waitW);
					}

					Hearth.InkBold(b, Hearth.Truncate(a.DisplayHeader, titleMaxW, 0.82f), new Vector2(tx, card.Y + 14), Hearth.Quill, 0.82f);
					Hearth.Ink(b, a.ProgressLabel, new Vector2(card.Right - 16 - Hearth.Width(a.ProgressLabel, 0.7f), card.Y + 16), Hearth.QuillSoft, 0.7f);

					if (a.WaitingHelp)
					{
						int tagW = Hearth.TagWidth(_waitingHelpLabel, 0.66f);
						Hearth.Tag(b, new Vector2(card.Right - 16 - rightMetaW - tagW, card.Y + 12), _waitingHelpLabel, Hearth.AmberPale, Hearth.Quill, 0.66f);
					}

					Rectangle bar = new Rectangle(tx, card.Y + 44, Math.Max(100, card.Right - tx - 20), 14);
					Hearth.Gauge(b, bar, a.ProgressRatio, Hearth.Leaf);

					int sy = bar.Bottom + 10;
					for (int k = 0; k < a.StepLines.Count; k++)
					{
						Hearth.Ink(b, a.StepLines[k], new Vector2(tx, sy), Hearth.QuillSoft, 0.74f);
						sy += lh;
					}
				}

				y = card.Bottom + 10;
			}
			y += 8;
		}

		// Section 3: Completed Goals & Permanent Town Landmarks / Ongoing Benefits
		Kit.SectionTitle(b, Tr.Get("life.ui.doneSection", "已达成心愿与永久地标"), view.X + 4, y);
		y += 40;
		if (_completedGoals.Count == 0)
		{
			Rectangle empty = new Rectangle(view.X, y, cardW, 56);
			if (empty.Bottom >= view.Y && empty.Y <= view.Bottom)
			{
				Hearth.FillRounded(b, empty, Hearth.ParchmentDeep, 10);
				Hearth.InkMiddle(b, Tr.Get("life.ui.noDone", "还没有已达成的心愿，随着时间推移会留下永久回馈与镇上地标。"), empty, Hearth.QuillPale, 0.74f);
			}
			y = empty.Bottom + 14;
		}
		else
		{
			int lh = Hearth.LineHeight(0.74f);
			for (int i = 0; i < _completedGoals.Count; i++)
			{
				CompletedGoalCache d = _completedGoals[i];
				int textW = Math.Max(140, cardW - 102);
				if (d.CachedWrapW != textW)
				{
					d.CachedWrapW = textW;
					d.SummaryLines.Clear();
					d.SummaryLines.AddRange(Hearth.WrapLines(d.BenefitSummary, textW, 0.74f));
				}

				int cardH = 78 + d.SummaryLines.Count * lh;
				Rectangle card = new Rectangle(view.X, y, cardW, cardH);

				if (card.Bottom >= view.Y && card.Y <= view.Bottom)
				{
					Hearth.CardSlip(b, card, highlight: d.HasLandmark);
					Kit.Avatar(b, new Rectangle(card.X + 16, card.Y + 14, 52, 52), ctx, d.Goal.Npc);

					int tx = card.X + 82;
					int badgesX = card.Right - 16;
					if (d.HasLandmark)
					{
						int lw = Hearth.TagWidth(d.LandmarkBadge, 0.66f);
						badgesX -= lw;
						Hearth.Tag(b, new Vector2(badgesX, card.Y + 12), d.LandmarkBadge, Hearth.Honey, Hearth.Quill, 0.66f);
						badgesX -= 8;
					}
					if (d.BenefitTitle.Length > 0)
					{
						int bw = Hearth.TagWidth(d.BenefitTitle, 0.66f);
						if (badgesX - bw > tx + 110)
						{
							badgesX -= bw;
							Hearth.Tag(b, new Vector2(badgesX, card.Y + 12), d.BenefitTitle, Hearth.LeafPale, Hearth.LeafDeep, 0.66f);
							badgesX -= 8;
						}
					}

					Hearth.InkBold(b, Hearth.Truncate(d.DisplayHeader, Math.Max(80, badgesX - tx), 0.82f), new Vector2(tx, card.Y + 14), Hearth.Quill, 0.82f);

					int sy = card.Y + 48;
					for (int k = 0; k < d.SummaryLines.Count; k++)
					{
						Hearth.Ink(b, d.SummaryLines[k], new Vector2(tx, sy), Hearth.QuillSoft, 0.74f);
						sy += lh;
					}
				}

				y = card.Bottom + 10;
			}
		}

		Hearth.EndClip(b);
		_wishesScroll.Finish(b, view, y, 8);
	}

	private bool IsMarriageItem(LifeChronicleItem item)
	{
		if (_marriedPairs.Contains(PairKey(item.NpcA, item.NpcB)))
		{
			return item.Title.Contains("喜结连理", StringComparison.Ordinal)
				|| item.Title.Contains("婚礼", StringComparison.Ordinal)
				|| item.Highlight;
		}
		return false;
	}

	private static string PairKey(string a, string b)
	{
		string x = (a ?? "").Trim();
		string y = (b ?? "").Trim();
		return string.Compare(x, y, StringComparison.OrdinalIgnoreCase) <= 0 ? x + "|" + y : y + "|" + x;
	}

	private static string FormatChronicleDate(int rawDay, bool isConflict)
	{
		int total1Based = isConflict ? Math.Max(1, rawDay) : Math.Max(1, rawDay + 1);
		int d0 = Math.Max(0, total1Based - 1);
		int year = d0 / 112 + 1;
		int rem = d0 % 112;
		string season = (rem / 28) switch
		{
			1 => "summer",
			2 => "fall",
			3 => "winter",
			_ => "spring"
		};
		int day = rem % 28 + 1;
		return ShellText.Date(day, season, year);
	}

	private static string LocalizeNames(string text, ShellContext ctx, string npcA, string npcB)
	{
		string res = ShellText.Clean(text);
		if (!string.IsNullOrWhiteSpace(npcA))
		{
			string dispA = ctx.Display(npcA);
			if (!string.IsNullOrWhiteSpace(dispA) && !string.Equals(dispA, npcA, StringComparison.Ordinal))
			{
				res = res.Replace(npcA, dispA, StringComparison.OrdinalIgnoreCase);
			}
		}
		if (!string.IsNullOrWhiteSpace(npcB))
		{
			string dispB = ctx.Display(npcB);
			if (!string.IsNullOrWhiteSpace(dispB) && !string.Equals(dispB, npcB, StringComparison.Ordinal))
			{
				res = res.Replace(npcB, dispB, StringComparison.OrdinalIgnoreCase);
			}
		}
		return res;
	}

	private static string ResolveItemName(string id)
	{
		try
		{
			return ItemRegistry.GetData(id)?.DisplayName ?? id;
		}
		catch
		{
			return id;
		}
	}
}
