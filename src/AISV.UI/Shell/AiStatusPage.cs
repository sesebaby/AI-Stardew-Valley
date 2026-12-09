using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.UI.Dialogue;
using AISV.UI.Persona;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>AI 状态：现在好不好用、连的是哪、今天用了多少、最近为什么失败，可以当场测试。</summary>
internal sealed class AiStatusPage : ShellPage
{
	private static Color GraphPaper => Hearth.Slip;

	private static Color GraphGrid => Hearth.Seam;

	private static Color MarginRule => Hearth.Berry;

	private static Color LedgerInk => Hearth.Quill;

	private static Color TierFast => Hearth.Leaf;

	private static Color TierStandard => Hearth.Amber;

	private static Color TierStory => Hearth.Rose;

	private readonly Scroller _scroll = new Scroller();

	private readonly SelfCheckPanel _selfCheckPanel = new SelfCheckPanel();

	private readonly List<ClickableComponent> _selfCheckFocusTargets = new List<ClickableComponent>(16);

	private readonly ClickableComponent _testFocus = new ClickableComponent(Rectangle.Empty, "aistatus_test") { myID = 92200 };

	private readonly ClickableComponent _checkFocus = new ClickableComponent(Rectangle.Empty, "aistatus_check") { myID = 92201 };

	private readonly ClickableComponent _saverFocus = new ClickableComponent(Rectangle.Empty, "aistatus_saver") { myID = 92202 };

	private readonly Action _testAction;

	private readonly Action _checkAction;

	private readonly Action _toggleSaverAction;

	private readonly Action<string> _navigateRouteAction;

	private Rectangle _view;

	private bool _testing;

	private bool? _testOk;

	private string _testText = "";

	private bool _checking;

	private string _checkText = "";

	private bool _checkOk;

	private LocalizedContentManager.LanguageCode _healthLang = (LocalizedContentManager.LanguageCode)(-1);
	private (bool AiOn, bool IsSetUp, bool Offline, int Ok, int Fail, bool? TestOk, bool Testing, bool Checking, bool CheckOk, int Width) _healthKey;
	private string _healthTestKey = "";
	private string _healthCheckKey = "";
	private AiHealth _cachedHealth = null!;
	private List<string> _cachedHealthHintLines = new List<string>();
	private readonly List<(string Text, Color Color)> _cachedHealthResults = new List<(string, Color)>();
	private string _cachedTestLabel = "";
	private string _cachedCheckLabel = "";
	private int _cachedTestW;
	private int _cachedCheckW;
	private bool _cachedHealthInline;
	private bool _cachedHealthStack;
	private int _cachedHealthButtonsTop;
	private int _cachedHealthHeaderH;

	private LocalizedContentManager.LanguageCode _connLang = (LocalizedContentManager.LanguageCode)(-1);
	private (bool AiOn, bool FallbackLines) _connKey;
	private string _connUrl = "";
	private string _connApiKey = "";
	private string _connModel = "";
	private string _connBackup = "";
	private readonly List<(string Label, string Value)> _connRows = new List<(string, string)>();
	private int _connValueX;

	private LocalizedContentManager.LanguageCode _todayLang = (LocalizedContentManager.LanguageCode)(-1);
	private (int Ok, int Fail, int Used, int Skipped, int Limit, long TokensSession) _todayKey;
	private readonly List<(string Label, string Value)> _todayRows = new List<(string, string)>();
	private int _todayValueX;

	private bool _ledgerDirty = true;
	private LocalizedContentManager.LanguageCode _ledgerLang = (LocalizedContentManager.LanguageCode)(-1);
	private (int Ok, int Fail, long TokensToday, long Prompt, long Cached, long Completion, long Baseline, float RawHit, int TierCount, bool SaverMode, int DailyBudget, int Width) _ledgerKey;
	private string _ledgerTitle = "";
	private string _ledgerSaverLabel = "";
	private int _ledgerPillW;
	private bool _ledgerInlineHeader;
	private int _ledgerHeaderH;
	private long _ledgerTotal;
	private long _ledgerBaseline;
	private float _ledgerHitFrac;
	private int _ledgerContentW;
	private bool _ledgerWideBill;
	private int _ledgerRow1H;
	private int _ledgerRow2H;
	private int _ledgerRow3H;
	private int _ledgerCardH;
	private string _ledgerBillTitle = "";
	private string _ledgerBillSub = "";
	private string? _ledgerBaselineCmp;
	private bool _ledgerBaselinePositive;
	private string _ledgerHitLabel = "";
	private long _ledgerFastTok;
	private long _ledgerStdTok;
	private long _ledgerStoryTok;
	private long _ledgerTierSum;
	private string _ledgerFastText = "";
	private string _ledgerStdText = "";
	private string _ledgerStoryText = "";
	private bool _ledgerThreeCol;
	private string _ledgerTierTitle = "";
	private bool _ledgerHasBudget;
	private float _ledgerBudgetRatio;
	private string _ledgerBudgetLabel = "";
	private string _ledgerBudgetUnlimited = "";

	private LocalizedContentManager.LanguageCode _tokenLang = (LocalizedContentManager.LanguageCode)(-1);
	private (long TokensToday, int Count, int Ok, int Fail) _tokenKey;
	private readonly List<(string Label, string Value)> _tokenRows = new List<(string, string)>();
	private int _tokenValueX;

	private LocalizedContentManager.LanguageCode _tallyLang = (LocalizedContentManager.LanguageCode)(-1);
	private (int Count, int CallsSum, int Ok, int Fail) _tallyKey;
	private readonly List<(string Label, string Value)> _tallyRows = new List<(string, string)>();
	private int _tallyValueX;

	private LocalizedContentManager.LanguageCode _busyLang = (LocalizedContentManager.LanguageCode)(-1);
	private (string Speaker, int Seconds, bool Night, int Pending, int Width) _busyKey;
	private string _busyTitle = "";
	private readonly List<(string Text, Color Color)> _busyRows = new List<(string, Color)>();

	private LocalizedContentManager.LanguageCode _failLang = (LocalizedContentManager.LanguageCode)(-1);
	private (int Count, int Width) _failKey;
	private string _failLastWhen = "";
	private string _failTitle = "";
	private readonly List<(string Text, Color Color)> _failRows = new List<(string, Color)>();

	public AiStatusPage(ShellContext ctx) : base(ctx)
	{
		_testAction = Test;
		_checkAction = Check;
		_navigateRouteAction = NavigateFromSelfCheckRoute;
		_toggleSaverAction = () =>
		{
			Game1.playSound("drumkit6");
			ModConfig cfg = Ctx.Config();
			cfg.TokenSaverMode = !cfg.TokenSaverMode;
			ModConfig normalized = cfg.Normalize();
			Ctx.SaveConfig(normalized);
			Ctx.OnTokenSaverToggled?.Invoke(normalized);
			_ledgerDirty = true;
		};
	}

	public override string Title => Tr.Get("shell.settings.aiStatus", "AI 状态");

	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _selfCheckFocusTargets;

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key) => _scroll.PageKeys(key, _view.Height - 80);

	internal void RunSelfCheckNow() => _selfCheckPanel.TriggerCheck(Ctx);

	private void NavigateFromSelfCheckRoute(string route)
	{
		if (string.IsNullOrWhiteSpace(route))
		{
			return;
		}
		switch (route.Trim().ToLowerInvariant())
		{
		case "gateway":
			Host.Push(new GatewayPage(Ctx));
			break;
		case "settings":
			Host.Open(ShellMenu.Tab.Settings);
			break;
		case "cards":
			Host.Push(new CardsPage(Ctx));
			break;
		case "npccompat":
			Host.Push(new NpcCompatPage(Ctx));
			break;
		case "studio":
			Host.Push(new PersonaStudioPage(Ctx));
			break;
		default:
			Host.Open(ShellMenu.Tab.Settings);
			break;
		}
	}

	private void Test()
	{
		if (_testing || Ctx.Ai == null)
		{
			return;
		}
		_testing = true;
		_testText = "";
		ConnectionTest.Run(Ctx.Ai, (ok, text) =>
		{
			_testing = false;
			_testOk = ok;
			_testText = text;
		});
	}

	private void Check()
	{
		if (_checking || Ctx.SelfCheck == null)
		{
			return;
		}
		_checking = true;
		_checkText = "";
		Ctx.SelfCheck((ok, bad) =>
		{
			_checking = false;
			_checkOk = bad == 0;
			_checkText = Tr.Get("aistatus.selfcheckDone", "自检完了：{{ok}} 项正常，{{bad}} 项要看看。结果在 mod 文件夹的 debug/selfcheck.txt，报问题时把它一起发过来。", ("ok", ok), ("bad", bad));
			Game1.playSound(bad == 0 ? "newArtifact" : "cancel");
		});
	}

	private bool IsSetUp(ModConfig c) => !string.IsNullOrWhiteSpace(c.CustomLlmBaseUrl) && SlotRouter.Models(c, AiSlot.Dialogue, false).Count > 0;

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_view = area;
		AiService? ai = Ctx.Ai;
		ModConfig c = Ctx.Config();
		Hearth.BeginClip(b, area);
		int pad = area.Width < 600 ? 16 : 32;
		int w = Math.Min(area.Width - pad * 2, 820), x = area.X + (area.Width - w) / 2;
		int y = area.Y + 20 - _scroll.Offset;
		_selfCheckFocusTargets.Clear();
		int selfCheckH = _selfCheckPanel.MeasureHeight(w, Ctx);
		y = _selfCheckPanel.Draw(b, new Rectangle(x, y, w, selfCheckH), Ctx, hits, _view, _navigateRouteAction, _selfCheckFocusTargets) + 16;
		if (ai != null)
		{
			y = DrawHealth(b, c, ai, x, y, w, hits) + 16;
			y = DrawConnection(b, c, ai, x, y, w) + 16;
			y = DrawToday(b, ai, x, y, w) + 16;
			y = DrawTokenLedgerCard(b, c, ai, x, y, w, hits) + 16;
			y = DrawTokensWhere(b, ai, x, y, w);
			y = DrawTallies(b, ai, x, y, w);
			y = DrawBusy(b, x, y, w) + 16;
			y = DrawFailures(b, ai, x, y, w);
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, area, y + 12);
		RebuildFocusNeighbors();
	}

	private void RebuildFocusNeighbors()
	{
		for (int i = 0; i < _selfCheckFocusTargets.Count; i++)
		{
			ClickableComponent cc = _selfCheckFocusTargets[i];
			cc.upNeighborID = i > 0 ? _selfCheckFocusTargets[i - 1].myID : ClickableComponent.SNAP_AUTOMATIC;
			cc.downNeighborID = i + 1 < _selfCheckFocusTargets.Count ? _selfCheckFocusTargets[i + 1].myID : -1;
			cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
			cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		}
	}

	private int DrawConnection(SpriteBatch b, ModConfig c, AiService ai, int x, int y, int w)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		string url = c.CustomLlmBaseUrl ?? "";
		string apiKey = c.CustomLlmApiKey ?? "";
		string model = c.CustomLlmModel ?? "";
		string backup = c.ChatBackupModels ?? "";
		var key = (c.AiOn, c.GameLinesWhenAiDown);
		if (_connLang != lang || _connKey != key
			|| !string.Equals(_connUrl, url, StringComparison.Ordinal) || !string.Equals(_connApiKey, apiKey, StringComparison.Ordinal)
			|| !string.Equals(_connModel, model, StringComparison.Ordinal) || !string.Equals(_connBackup, backup, StringComparison.Ordinal))
		{
			_connLang = lang;
			_connKey = key;
			_connUrl = url;
			_connApiKey = apiKey;
			_connModel = model;
			_connBackup = backup;
			_connRows.Clear();
			FillConnectionRows(c, _connRows);
			_connValueX = MeasureLabelColumnWidth(_connRows);
		}
		return DrawFacts(b, Tr.Get("aistatus.connection", "连接"), _connRows, _connValueX, x, y, w);
	}

	private int DrawToday(SpriteBatch b, AiService ai, int x, int y, int w)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		(int used, int skipped) = ai.BackgroundUsage;
		var key = (ai.SucceededToday, ai.FailedToday, used, skipped, ai.BackgroundDailyLimit, ai.TokensSession);
		if (_todayLang != lang || _todayKey != key)
		{
			_todayLang = lang;
			_todayKey = key;
			_todayRows.Clear();
			string limit = ai.BackgroundDailyLimit == 0 ? Tr.Get("aistatus.noLimit", "不限") : ai.BackgroundDailyLimit.ToString();
			_todayRows.Add((Tr.Get("aistatus.succeeded", "成功"), ai.SucceededToday.ToString()));
			_todayRows.Add((Tr.Get("aistatus.failed", "失败"), ai.FailedToday.ToString()));
			_todayRows.Add((Tr.Get("aistatus.background", "后台任务"), skipped > 0 ? Tr.Get("aistatus.backgroundSkipped", "{{used}} / {{limit}}，跳过 {{skipped}} 次", ("used", used), ("limit", limit), ("skipped", skipped)) : $"{used} / {limit}"));
			_todayRows.Add((Tr.Get("aistatus.tokensSession", "这次开游戏以来"), ai.TokensSession.ToString("N0")));
			_todayValueX = MeasureLabelColumnWidth(_todayRows);
		}
		return DrawFacts(b, Tr.Get("aistatus.today", "今天"), _todayRows, _todayValueX, x, y, w);
	}

	private int DrawTokensWhere(SpriteBatch b, AiService ai, int x, int y, int w)
	{
		IReadOnlyList<TokenTally> tokens = ai.TokensByRequest;
		if (tokens.Count == 0)
		{
			return y;
		}
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (ai.TokensToday, tokens.Count, ai.SucceededToday, ai.FailedToday);
		if (_tokenLang != lang || _tokenKey != key)
		{
			_tokenLang = lang;
			_tokenKey = key;
			_tokenRows.Clear();
			long dialogue = 0, background = 0;
			for (int i = 0; i < tokens.Count; i++)
			{
				if (tokens[i].Slot == AiSlot.Dialogue)
				{
					dialogue += tokens[i].Total;
				}
				else if (tokens[i].Slot == AiSlot.Background)
				{
					background += tokens[i].Total;
				}
			}
			_tokenRows.Add((Tr.Get("aistatus.tokensDialogue", "聊天（你在等的）"), dialogue.ToString("N0")));
			_tokenRows.Add((Tr.Get("aistatus.tokensBackground", "后台（八卦、来信、周报……）"), background.ToString("N0")));
			int count = Math.Min(10, tokens.Count);
			for (int i = 0; i < count; i++)
			{
				TokenTally t = tokens[i];
				_tokenRows.Add((TokenLedger.Label(t.Name), Tr.Get("aistatus.tokenRow", "{{total}}：{{calls}} 次，每次读 {{avg}}、写 {{out}}",
					("total", t.Total.ToString("N0")), ("calls", t.Calls), ("avg", t.AveragePrompt.ToString("N0")), ("out", (t.Completion / Math.Max(1, t.Calls)).ToString("N0")))));
			}
			_tokenValueX = MeasureLabelColumnWidth(_tokenRows);
		}
		return DrawFacts(b, Tr.Get("aistatus.tokensWhere", "今天的 token 花在哪"), _tokenRows, _tokenValueX, x, y, w) + 16;
	}

	private int DrawTallies(SpriteBatch b, AiService ai, int x, int y, int w)
	{
		IReadOnlyList<RequestTally> tallies = ai.Tallies;
		if (tallies.Count == 0)
		{
			return y;
		}
		int callsSum = 0;
		for (int i = 0; i < tallies.Count; i++)
		{
			callsSum += tallies[i].Calls + tallies[i].Failures;
		}
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (tallies.Count, callsSum, ai.SucceededToday, ai.FailedToday);
		if (_tallyLang != lang || _tallyKey != key)
		{
			_tallyLang = lang;
			_tallyKey = key;
			_tallyRows.Clear();
			int count = Math.Min(12, tallies.Count);
			for (int i = 0; i < count; i++)
			{
				RequestTally t = tallies[i];
				_tallyRows.Add((t.Name, Tr.Get("aistatus.tally", "{{calls}} 次，失败 {{failed}} 次，平均 {{sec}} 秒",
					("calls", t.Calls), ("failed", t.Failures), ("sec", t.AverageSeconds.ToString("0.0")))));
			}
			_tallyValueX = MeasureLabelColumnWidth(_tallyRows);
		}
		return DrawFacts(b, Tr.Get("aistatus.byRequest", "调试统计：各类请求（这次开游戏以来）"), _tallyRows, _tallyValueX, x, y, w) + 16;
	}

	private static int MeasureLabelColumnWidth(List<(string Label, string Value)> rows)
	{
		int max = 0;
		for (int i = 0; i < rows.Count; i++)
		{
			int w = (int)Hearth.Width(rows[i].Label, 0.8f);
			if (w > max)
			{
				max = w;
			}
		}
		return max;
	}

	private void FillConnectionRows(ModConfig c, List<(string, string)> rows)
	{
		rows.Add((Tr.Get("aistatus.aiSwitch", "AI 功能"), c.AiOn ? Tr.Get("aistatus.on", "开") : Tr.Get("aistatus.offWord", "关")));
		rows.Add((Tr.Get("aistatus.url", "网关地址"), string.IsNullOrWhiteSpace(c.CustomLlmBaseUrl) ? Tr.Get("aistatus.notFilled", "没填") : c.CustomLlmBaseUrl.Trim()));
		rows.Add((Tr.Get("aistatus.key", "密钥"), KeyRing.Split(c.CustomLlmApiKey).Count switch
		{
			0 => Tr.Get("aistatus.notFilled", "没填"),
			1 => Tr.Get("aistatus.filled", "已填"),
			int n => Tr.Get("aistatus.filledMany", "已填 {{n}} 把，自动轮换", ("n", n))
		}));
		IReadOnlyList<string> models = SlotRouter.Models(c, AiSlot.Dialogue, false);
		rows.Add((Tr.Get("aistatus.model", "对话模型"), models.Count > 0 ? models[0] : Tr.Get("aistatus.notFilled", "没填")));
		rows.Add((Tr.Get("aistatus.fallback", "AI 没回话时"), c.GameLinesWhenAiDown ? Tr.Get("aistatus.fallbackLines", "说游戏原来的台词") : Tr.Get("aistatus.fallbackQuiet", "不说话，只弹提示")));
	}

	private int DrawHealth(SpriteBatch b, ModConfig c, AiService ai, int x, int y, int w, Hits hits)
	{
		bool isSetUp = IsSetUp(c);
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (c.AiOn, isSetUp, ai.IsGatewayOffline, ai.SucceededToday, ai.FailedToday, _testOk, _testing, _checking, _checkOk, w);
		int lh = Hearth.LineHeight(0.74f);
		if (_healthLang != lang || _healthKey != key || !string.Equals(_healthTestKey, _testText, StringComparison.Ordinal) || !string.Equals(_healthCheckKey, _checkText, StringComparison.Ordinal))
		{
			_healthLang = lang;
			_healthKey = key;
			_healthTestKey = _testText;
			_healthCheckKey = _checkText;
			_cachedHealth = AiHealthRules.Evaluate(new AiHealthFacts(c.AiOn, isSetUp, ai.IsGatewayOffline, ai.SucceededToday, ai.FailedToday, _testOk));
			_cachedHealthResults.Clear();
			if (_testText.Length > 0)
			{
				Color tc = _testOk == true ? Hearth.LeafDeep : Hearth.Ember;
				List<string> lines = Hearth.WrapLines(ShellText.Clean(_testText), w - 48, 0.74f);
				for (int i = 0; i < lines.Count; i++)
				{
					_cachedHealthResults.Add((lines[i], tc));
				}
			}
			if (_checkText.Length > 0)
			{
				Color cc = _checkOk ? Hearth.LeafDeep : Hearth.Amber;
				List<string> lines = Hearth.WrapLines(_checkText, w - 48, 0.74f);
				for (int i = 0; i < lines.Count; i++)
				{
					_cachedHealthResults.Add((lines[i], cc));
				}
			}
			_cachedTestLabel = _testing ? Tr.Get("gateway.testing", "正在测试……") : Tr.Get("gateway.test", "测试连接");
			_cachedCheckLabel = _checking ? Tr.Get("aistatus.selfchecking", "自检中……") : Tr.Get("aistatus.selfcheck", "自检");
			int maxBtnW = Math.Max(120, w - 48);
			_cachedTestW = Math.Min(maxBtnW, Math.Max(160, (int)Hearth.Width(_cachedTestLabel) + 40));
			_cachedCheckW = Math.Min(maxBtnW, Math.Max(136, (int)Hearth.Width(_cachedCheckLabel) + 40));
			int titleW = (int)Hearth.Width(_cachedHealth.Title, 1.05f);
			int inlineRoom = w - 44 - (_cachedTestW + 12 + _cachedCheckW);
			_cachedHealthInline = inlineRoom >= Math.Max(220, titleW + 16);
			_cachedHealthHintLines = _cachedHealthInline ? new List<string>() : Hearth.WrapLines(_cachedHealth.Hint, Math.Max(120, w - 48), 0.74f);
			_cachedHealthStack = !_cachedHealthInline && _cachedTestW + 12 + _cachedCheckW > w - 48;
			_cachedHealthButtonsTop = _cachedHealthInline ? 26 : 56 + Math.Max(1, _cachedHealthHintLines.Count) * lh + 10;
			int buttonsBlockH = _cachedHealthStack ? 48 + 10 + 48 : 48;
			_cachedHealthHeaderH = _cachedHealthInline ? 94 : _cachedHealthButtonsTop + buttonsBlockH + 14;
		}
		AiHealth health = _cachedHealth;
		Color fill = health.Level switch
		{
			AiHealthLevel.Good => Hearth.LeafPale,
			AiHealthLevel.Warning => Hearth.AmberPale,
			AiHealthLevel.Bad => Hearth.RosePale,
			_ => Hearth.ParchmentDeep
		};
		Color ink = health.Level switch
		{
			AiHealthLevel.Good => Hearth.LeafDeep,
			AiHealthLevel.Warning => Hearth.Amber,
			AiHealthLevel.Bad => Hearth.Ember,
			_ => Hearth.QuillSoft
		};
		Rectangle card = new Rectangle(x, y, w, _cachedHealthHeaderH + _cachedHealthResults.Count * lh + (_cachedHealthResults.Count > 0 ? 12 : 6));
		Hearth.Bordered(b, card, fill, ink * 0.5f);

		Rectangle test, check;
		if (_cachedHealthInline)
		{
			test = new Rectangle(card.Right - 20 - _cachedTestW, card.Y + 26, _cachedTestW, 48);
			check = new Rectangle(test.X - 12 - _cachedCheckW, test.Y, _cachedCheckW, 48);
			int textRoom = Math.Max(80, check.X - card.X - 36);
			Hearth.InkBold(b, Hearth.Truncate(health.Title, textRoom, 1.05f), new Vector2(card.X + 24, card.Y + 18), ink, 1.05f);
			Hearth.Ink(b, Hearth.Truncate(health.Hint, textRoom, 0.74f), new Vector2(card.X + 24, card.Y + 58), Hearth.QuillSoft, 0.74f);
		}
		else
		{
			Hearth.InkBold(b, Hearth.Truncate(health.Title, Math.Max(80, w - 48), 1.05f), new Vector2(card.X + 24, card.Y + 18), ink, 1.05f);
			int hy = card.Y + 56;
			for (int i = 0; i < _cachedHealthHintLines.Count; i++)
			{
				Hearth.Ink(b, _cachedHealthHintLines[i], new Vector2(card.X + 24, hy), Hearth.QuillSoft, 0.74f);
				hy += lh;
			}
			int by = card.Y + _cachedHealthButtonsTop;
			if (_cachedHealthStack)
			{
				test = new Rectangle(card.X + 24, by, _cachedTestW, 48);
				check = new Rectangle(card.X + 24, by + 58, _cachedCheckW, 48);
			}
			else
			{
				check = new Rectangle(card.X + 24, by, _cachedCheckW, 48);
				test = new Rectangle(check.Right + 12, by, _cachedTestW, 48);
			}
		}
		Hearth.PressPlate(b, test, Hearth.Truncate(_cachedTestLabel, test.Width - 16), primary: true, hover: Hearth.Hover(test, _view), disabled: _testing);
		hits.Add(test, _testAction, _view);
		Hearth.PressPlate(b, check, Hearth.Truncate(_cachedCheckLabel, check.Width - 16), primary: false, hover: Hearth.Hover(check, _view), disabled: _checking || Ctx.SelfCheck == null);
		hits.Add(check, _checkAction, _view);
		if (test.Bottom >= _view.Y && test.Y <= _view.Bottom)
		{
			_testFocus.bounds = test;
			_selfCheckFocusTargets.Add(_testFocus);
		}
		if (check.Bottom >= _view.Y && check.Y <= _view.Bottom)
		{
			_checkFocus.bounds = check;
			_selfCheckFocusTargets.Add(_checkFocus);
		}
		int ry = card.Y + _cachedHealthHeaderH;
		for (int i = 0; i < _cachedHealthResults.Count; i++)
		{
			(string line, Color color) = _cachedHealthResults[i];
			Hearth.Ink(b, line, new Vector2(card.X + 24, ry), color, 0.74f);
			ry += lh;
		}
		return card.Bottom;
	}

	private int DrawTokenLedgerCard(SpriteBatch b, ModConfig c, AiService ai, int x, int y, int w, Hits hits)
	{
		int lh = Hearth.LineHeight(0.8f);
		(long prompt, long cached, long completion) = ai.TokenTotals;
		long baseline = ai.TokensBaseline;
		float rawHit = ai.CacheHitRate;
		IReadOnlyList<TierBreakdown> tiers = ai.TokensByTier;
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (ai.SucceededToday, ai.FailedToday, ai.TokensToday, prompt, cached, completion, baseline, rawHit, tiers.Count, c.TokenSaverMode, c.DailyTokenBudget, w);
		if (_ledgerDirty || _ledgerLang != lang || _ledgerKey != key)
		{
			_ledgerDirty = false;
			_ledgerLang = lang;
			_ledgerKey = key;
			_ledgerTitle = Tr.Get("aistatus.ledgerTitle", "Token 账本");
			_ledgerSaverLabel = c.TokenSaverMode
				? Tr.Get("aistatus.tokenSaverOn", "一键省流模式：开")
				: Tr.Get("aistatus.tokenSaverOff", "一键省流模式：关");
			_ledgerPillW = Math.Min(Math.Max(80, w - 64), (int)Hearth.Width(_ledgerSaverLabel, 0.78f) + 32);
			int titleW = (int)Hearth.Width(_ledgerTitle, 1.0f);
			_ledgerInlineHeader = w - 76 >= titleW + _ledgerPillW + 20;
			_ledgerHeaderH = _ledgerInlineHeader ? Math.Max(48, lh + 20) : lh + 16 + 40 + 12;

			_ledgerTotal = prompt + completion > 0 ? prompt + completion : ai.TokensToday;
			_ledgerBaseline = baseline;
			_ledgerHitFrac = rawHit > 1.001f ? Math.Clamp(rawHit / 100f, 0f, 1f) : Math.Clamp(rawHit, 0f, 1f);
			_ledgerContentW = Math.Max(160, w - 72);
			_ledgerWideBill = _ledgerContentW >= 540;
			_ledgerRow1H = (_ledgerWideBill ? lh * 2 + 12 : lh * 3 + 28) + (baseline > 0 ? lh + 4 : 0);

			_ledgerBillTitle = Tr.Get("aistatus.ledgerBill", "今日总计：{{total}} token", ("total", _ledgerTotal.ToString("N0")));
			_ledgerBillSub = Tr.Get("aistatus.ledgerSplit", "输入 {{prompt}} · 缓存 {{cached}} · 输出 {{comp}}",
				("prompt", prompt.ToString("N0")), ("cached", cached.ToString("N0")), ("comp", completion.ToString("N0")));
			if (baseline > 0)
			{
				long saved = baseline - _ledgerTotal;
				_ledgerBaselinePositive = saved >= 0;
				_ledgerBaselineCmp = saved >= 0
					? Tr.Get("aistatus.ledgerSaved", "较常规估算省下 {{saved}}（{{pct}}%）", ("saved", saved.ToString("N0")), ("pct", ((int)Math.Round(saved * 100.0 / baseline)).ToString()))
					: Tr.Get("aistatus.ledgerBaseline", "常规估算基准：{{base}}", ("base", baseline.ToString("N0")));
			}
			else
			{
				_ledgerBaselineCmp = null;
			}
			_ledgerHitLabel = Tr.Get("aistatus.cacheHit", "提示词缓存命中：{{pct}}%", ("pct", (_ledgerHitFrac * 100f).ToString("0.0")));

			int fastCalls = 0, stdCalls = 0, storyCalls = 0;
			long fastTok = 0, stdTok = 0, storyTok = 0;
			for (int i = 0; i < tiers.Count; i++)
			{
				TierBreakdown tb = tiers[i];
				long tok = tb.Prompt + tb.Completion;
				switch (tb.Tier)
				{
				case AiTier.Fast:
					fastCalls += tb.Calls;
					fastTok += tok;
					break;
				case AiTier.Story:
					storyCalls += tb.Calls;
					storyTok += tok;
					break;
				default:
					stdCalls += tb.Calls;
					stdTok += tok;
					break;
				}
			}
			_ledgerFastTok = fastTok;
			_ledgerStdTok = stdTok;
			_ledgerStoryTok = storyTok;
			_ledgerTierSum = fastTok + stdTok + storyTok;
			_ledgerFastText = FormatTierLegend(Tr.Get("aistatus.tierFast", "轻量"), fastCalls, fastTok, _ledgerTierSum);
			_ledgerStdText = FormatTierLegend(Tr.Get("aistatus.tierStandard", "标准"), stdCalls, stdTok, _ledgerTierSum);
			_ledgerStoryText = FormatTierLegend(Tr.Get("aistatus.tierStory", "剧情"), storyCalls, storyTok, _ledgerTierSum);
			_ledgerTierTitle = Tr.Get("aistatus.tierRouting", "三级路由分布");
			int maxLegendW = Math.Max((int)Hearth.Width(_ledgerFastText, 0.74f), Math.Max((int)Hearth.Width(_ledgerStdText, 0.74f), (int)Hearth.Width(_ledgerStoryText, 0.74f))) + 22;
			_ledgerThreeCol = maxLegendW * 3 + 16 <= _ledgerContentW;
			_ledgerRow2H = lh + 8 + 18 + 10 + (_ledgerThreeCol ? lh + 6 : lh * 3 + 14);

			_ledgerHasBudget = c.DailyTokenBudget > 0;
			if (_ledgerHasBudget)
			{
				_ledgerBudgetRatio = (float)(_ledgerTotal / (double)c.DailyTokenBudget);
				int pct = (int)Math.Round(_ledgerBudgetRatio * 100f);
				_ledgerBudgetLabel = Tr.Get("aistatus.budgetProgress", "今日预算：{{used}} / {{limit}}（{{pct}}%）",
					("used", _ledgerTotal.ToString("N0")), ("limit", c.DailyTokenBudget.ToString("N0")), ("pct", pct));
			}
			else
			{
				_ledgerBudgetUnlimited = Tr.Get("aistatus.budgetUnlimited", "每日预算：未设上限（可在设置中设定预算预警）");
			}
			_ledgerRow3H = _ledgerHasBudget ? lh * 2 + 28 : lh + 10;
			_ledgerCardH = 18 + _ledgerHeaderH + 14 + _ledgerRow1H + 18 + _ledgerRow2H + 18 + _ledgerRow3H + 18;
		}

		int contentX = x + 52;
		int contentW = _ledgerContentW;
		Rectangle card = new Rectangle(x, y, w, _ledgerCardH);
		Rectangle cardClip = Rectangle.Intersect(_view, card);

		// 泛黄方格账本纸 + 16px 格线 + 左侧双红竖线（内层 BeginClip 保护格线与条形不越界）
		Hearth.CastShadow(b, card, 8, 4);
		Hearth.BeginClip(b, card);
		Hearth.Fill(b, card, GraphPaper);
		for (int gx = card.X + 16; gx < card.Right; gx += 16)
		{
			Hearth.VLine(b, gx, card.Y + 2, card.Height - 4, GraphGrid * 0.45f, 1);
		}
		for (int gy = card.Y + 16; gy < card.Bottom; gy += 16)
		{
			Hearth.HLine(b, card.X + 2, gy, card.Width - 4, GraphGrid * 0.45f, 1);
		}
		Hearth.VLine(b, card.X + 34, card.Y + 4, card.Height - 8, MarginRule * 0.75f, 2);
		Hearth.VLine(b, card.X + 40, card.Y + 4, card.Height - 8, MarginRule * 0.75f, 2);
		Hearth.HLine(b, card.X, card.Y, card.Width, Hearth.Bark * 0.65f, 2);
		Hearth.HLine(b, card.X, card.Bottom - 2, card.Width, Hearth.Bark * 0.65f, 2);
		Hearth.VLine(b, card.X, card.Y, card.Height, Hearth.Bark * 0.65f, 2);
		Hearth.VLine(b, card.Right - 2, card.Y, card.Height, Hearth.Bark * 0.65f, 2);

		int cy = card.Y + 16;
		Hearth.InkBold(b, Hearth.Truncate(_ledgerTitle, contentW, 1.0f), new Vector2(contentX, cy + 4), LedgerInk, 1.0f);
		Rectangle saverBtn = _ledgerInlineHeader
			? new Rectangle(card.Right - 20 - _ledgerPillW, cy, _ledgerPillW, 38)
			: new Rectangle(contentX, cy + lh + 10, _ledgerPillW, 38);
		bool saverHover = Hearth.Hover(saverBtn, cardClip);
		Color pillFill = c.TokenSaverMode ? (saverHover ? Hearth.PlankLeaf : TierFast) : (saverHover ? Hearth.PlankLit : Hearth.ParchmentDeep);
		Color pillBorder = c.TokenSaverMode ? Hearth.LeafDeep : Hearth.Bark * 0.7f;
		Color pillInk = c.TokenSaverMode ? Hearth.Slip : LedgerInk;
		Hearth.Bordered(b, saverBtn, pillFill, pillBorder, 10, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(_ledgerSaverLabel, saverBtn.Width - 16, 0.78f), saverBtn, pillInk, 0.78f);
		hits.Add(saverBtn, _toggleSaverAction, cardClip);
		if (saverBtn.Bottom >= cardClip.Y && saverBtn.Y <= cardClip.Bottom && cardClip.Height > 0)
		{
			_saverFocus.bounds = saverBtn;
			_selfCheckFocusTargets.Add(_saverFocus);
		}

		int underlineY = card.Y + 16 + _ledgerHeaderH - 4;
		Hearth.HLine(b, contentX, underlineY, contentW, LedgerInk * 0.45f, 2);
		cy = underlineY + 14;

		// Row 1: 今日账单 & Prompt Cache 命中率
		if (_ledgerWideBill)
		{
			int leftW = contentW * 58 / 100;
			int gaugeAreaX = contentX + leftW + 16;
			int gaugeAreaW = contentW - leftW - 16;
			Hearth.InkBold(b, Hearth.Truncate(_ledgerBillTitle, leftW, 0.85f), new Vector2(contentX, cy), LedgerInk, 0.85f);
			Hearth.Ink(b, Hearth.Truncate(_ledgerBillSub, leftW, 0.74f), new Vector2(contentX, cy + lh + 2), Hearth.QuillSoft, 0.74f);
			if (_ledgerBaselineCmp != null)
			{
				Hearth.Ink(b, Hearth.Truncate(_ledgerBaselineCmp, leftW, 0.72f), new Vector2(contentX, cy + lh * 2 + 4), _ledgerBaselinePositive ? Hearth.LeafDeep : Hearth.QuillSoft, 0.72f);
			}
			Hearth.Ink(b, Hearth.Truncate(_ledgerHitLabel, gaugeAreaW, 0.76f), new Vector2(gaugeAreaX, cy), LedgerInk, 0.76f);
			DrawLedgerGauge(b, new Rectangle(gaugeAreaX, cy + lh + 4, gaugeAreaW, 14), _ledgerHitFrac, TierStandard);
		}
		else
		{
			Hearth.InkBold(b, Hearth.Truncate(_ledgerBillTitle, contentW, 0.85f), new Vector2(contentX, cy), LedgerInk, 0.85f);
			Hearth.Ink(b, Hearth.Truncate(_ledgerBillSub, contentW, 0.74f), new Vector2(contentX, cy + lh + 2), Hearth.QuillSoft, 0.74f);
			int gy = cy + lh * 2 + 4;
			if (_ledgerBaselineCmp != null)
			{
				Hearth.Ink(b, Hearth.Truncate(_ledgerBaselineCmp, contentW, 0.72f), new Vector2(contentX, gy), _ledgerBaselinePositive ? Hearth.LeafDeep : Hearth.QuillSoft, 0.72f);
				gy += lh + 4;
			}
			Hearth.Ink(b, Hearth.Truncate(_ledgerHitLabel, contentW, 0.76f), new Vector2(contentX, gy), LedgerInk, 0.76f);
			DrawLedgerGauge(b, new Rectangle(contentX, gy + lh + 2, contentW, 12), _ledgerHitFrac, TierStandard);
		}
		cy += _ledgerRow1H + 8;
		Hearth.HLine(b, contentX, cy, contentW, GraphGrid, 2);
		cy += 10;

		// Row 2: 三级路由分布 (Fast / Standard / Story)
		Hearth.InkBold(b, Hearth.Truncate(_ledgerTierTitle, contentW, 0.82f), new Vector2(contentX, cy), LedgerInk, 0.82f);
		cy += lh + 6;
		Rectangle stacked = new Rectangle(contentX, cy, contentW, 16);
		Hearth.Fill(b, stacked, Hearth.Bark * 0.2f);
		if (_ledgerTierSum > 0)
		{
			int wFast = (int)Math.Round(stacked.Width * (_ledgerFastTok / (double)_ledgerTierSum));
			int wStd = (int)Math.Round(stacked.Width * (_ledgerStdTok / (double)_ledgerTierSum));
			if (_ledgerFastTok > 0 && wFast < 4)
			{
				wFast = 4;
			}
			if (_ledgerStdTok > 0 && wStd < 4)
			{
				wStd = 4;
			}
			wFast = Math.Min(stacked.Width, wFast);
			wStd = Math.Min(stacked.Width - wFast, wStd);
			int wStory = Math.Max(0, stacked.Width - wFast - wStd);
			if (wFast > 0)
			{
				Hearth.Fill(b, new Rectangle(stacked.X, stacked.Y + 1, wFast, stacked.Height - 2), TierFast);
			}
			if (wStd > 0)
			{
				Hearth.Fill(b, new Rectangle(stacked.X + wFast, stacked.Y + 1, wStd, stacked.Height - 2), TierStandard);
			}
			if (wStory > 0)
			{
				Hearth.Fill(b, new Rectangle(stacked.X + wFast + wStd, stacked.Y + 1, wStory, stacked.Height - 2), TierStory);
			}
		}
		else
		{
			Hearth.Fill(b, new Rectangle(stacked.X + 1, stacked.Y + 1, stacked.Width - 2, stacked.Height - 2), Hearth.ParchmentDeep);
		}
		cy += 24;
		if (_ledgerThreeCol)
		{
			int colW = contentW / 3;
			DrawTierLegendItem(b, contentX, cy, colW - 6, TierFast, _ledgerFastText);
			DrawTierLegendItem(b, contentX + colW, cy, colW - 6, TierStandard, _ledgerStdText);
			DrawTierLegendItem(b, contentX + colW * 2, cy, colW, TierStory, _ledgerStoryText);
			cy += lh + 6;
		}
		else
		{
			DrawTierLegendItem(b, contentX, cy, contentW, TierFast, _ledgerFastText);
			cy += lh + 2;
			DrawTierLegendItem(b, contentX, cy, contentW, TierStandard, _ledgerStdText);
			cy += lh + 2;
			DrawTierLegendItem(b, contentX, cy, contentW, TierStory, _ledgerStoryText);
			cy += lh + 4;
		}
		cy += 6;
		Hearth.HLine(b, contentX, cy, contentW, GraphGrid, 2);
		cy += 10;

		// Row 3: 每日预算预警条 (80% 虚线预警，>=80% 琥珀色，>=100% 锈红色)
		if (_ledgerHasBudget)
		{
			Color barColor = _ledgerBudgetRatio >= 1f ? Hearth.Rust : _ledgerBudgetRatio >= 0.8f ? Hearth.Amber : TierFast;
			Hearth.Ink(b, Hearth.Truncate(_ledgerBudgetLabel, contentW, 0.8f), new Vector2(contentX, cy), _ledgerBudgetRatio >= 1f ? Hearth.Rust : LedgerInk, 0.8f);
			cy += lh + 6;
			Rectangle budgetBar = new Rectangle(contentX, cy, contentW, 16);
			DrawLedgerGauge(b, budgetBar, Math.Clamp(_ledgerBudgetRatio, 0f, 1f), barColor);
			Color warnCrimson = Hearth.Berry;
			int warnX = budgetBar.X + (int)(budgetBar.Width * 0.8f);
			for (int py = budgetBar.Y - 3; py < budgetBar.Bottom + 3; py += 5)
			{
				Hearth.VLine(b, warnX - 1, py, Math.Min(3, budgetBar.Bottom + 3 - py), warnCrimson, 2);
			}
			const string warnText = "80%";
			int warnLabelW = (int)Hearth.Width(warnText, 1f);
			int warnLabelX = Math.Clamp(warnX - warnLabelW / 2, contentX, contentX + contentW - warnLabelW);
			Hearth.InkBold(b, warnText, new Vector2(warnLabelX, budgetBar.Bottom + 3), warnCrimson, 1f);
		}
		else
		{
			Hearth.Ink(b, Hearth.Truncate(_ledgerBudgetUnlimited, contentW, 0.78f), new Vector2(contentX, cy), Hearth.QuillSoft, 0.78f);
		}
		Hearth.EndClip(b);
		return card.Bottom;
	}

	private static string FormatTierLegend(string name, int calls, long tokens, long total)
	{
		int pct = total > 0 ? (int)Math.Round(tokens * 100.0 / total) : 0;
		return Tr.Get("aistatus.tierLegend", "{{tier}} {{calls}}次 · {{pct}}% · {{tokens}}",
			("tier", name), ("calls", calls), ("pct", pct), ("tokens", tokens.ToString("N0")));
	}

	private static void DrawTierLegendItem(SpriteBatch b, int x, int y, int maxW, Color swatch, string text)
	{
		Hearth.Fill(b, new Rectangle(x, y + 6, 12, 12), swatch);
		Hearth.Ink(b, Hearth.Truncate(text, Math.Max(40, maxW - 18), 0.74f), new Vector2(x + 18, y), LedgerInk, 0.74f);
	}

	private static void DrawLedgerGauge(SpriteBatch b, Rectangle bar, float frac, Color fill)
	{
		Hearth.Fill(b, bar, Hearth.Bark * 0.3f);
		Rectangle inner = new Rectangle(bar.X + 2, bar.Y + 2, Math.Max(0, bar.Width - 4), Math.Max(0, bar.Height - 4));
		Hearth.Fill(b, inner, Hearth.ParchmentDeep);
		int fw = (int)(inner.Width * Math.Clamp(frac, 0f, 1f));
		if (fw > 0)
		{
			Hearth.Fill(b, new Rectangle(inner.X, inner.Y, fw, inner.Height), fill);
		}
	}

	private static int DrawFacts(SpriteBatch b, string title, List<(string Label, string Value)> rows, int maxLabelW, int x, int y, int w)
	{
		const int rowH = 44;
		Rectangle card = new Rectangle(x, y, w, 56 + rows.Count * rowH + 8);
		Hearth.CardSlip(b, card);
		Kit.SectionTitle(b, title, x + 20, y + 18);
		int ry = y + 56;
		// 左栏按最长的标签留宽（别的语言标签比中文长），最多占一半。
		int valueX = Math.Min(w / 2, Math.Max(186, rows.Count == 0 ? 0 : maxLabelW + 24));
		for (int i = 0; i < rows.Count; i++)
		{
			(string label, string value) = rows[i];
			Hearth.Ink(b, Hearth.Truncate(label, valueX - 12, 0.8f), new Vector2(x + 24, ry + 8), Hearth.QuillSoft, 0.8f);
			Hearth.Ink(b, Hearth.Truncate(ShellText.Clean(value), w - valueX - 54, 0.82f), new Vector2(x + 24 + valueX, ry + 8), Hearth.Quill, 0.82f);
			ry += rowH;
		}
		return card.Bottom;
	}

	private int DrawBusy(SpriteBatch b, int x, int y, int w)
	{
		GenerationStatus.Snapshot? talk = GenerationStatus.Current;
		string speaker = talk?.DisplayName ?? "";
		int seconds = talk != null ? (int)talk.Elapsed.TotalSeconds : -1;
		bool night = Ctx.Social.IsAnalysisRunning;
		int pending = Ctx.Messenger?.PendingCount is > 0 and int p ? p : 0;
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (speaker, seconds, night, pending, w);
		if (_busyLang != lang || _busyKey != key)
		{
			_busyLang = lang;
			_busyKey = key;
			_busyTitle = Tr.Get("aistatus.busy", "正在进行");
			_busyRows.Clear();
			if (talk != null)
			{
				AppendWrappedRows(_busyRows, Tr.Get("aistatus.jobTalk", "{{name}}在想怎么回你（{{n}} 秒）", ("name", talk.DisplayName), ("n", seconds)), w - 48, 0.8f, Hearth.Quill);
			}
			if (night)
			{
				AppendWrappedRows(_busyRows, Tr.Get("aistatus.jobNight", "整理八卦和日记"), w - 48, 0.8f, Hearth.Quill);
			}
			if (pending > 0)
			{
				AppendWrappedRows(_busyRows, Tr.Get("aistatus.jobTexts", "信使有 {{n}} 条在等回复", ("n", pending)), w - 48, 0.8f, Hearth.Quill);
			}
			if (_busyRows.Count == 0)
			{
				_busyRows.Add((Tr.Get("aistatus.idle", "现在没有在等 AI。"), Hearth.QuillPale));
			}
		}
		return DrawCachedList(b, _busyTitle, _busyRows, x, y, w);
	}

	private int DrawFailures(SpriteBatch b, AiService ai, int x, int y, int w)
	{
		IReadOnlyList<AiFailureNote> failures = ai.RecentFailures;
		string lastWhen = failures.Count > 0 ? failures[^1].When : "";
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		var key = (failures.Count, w);
		if (_failLang != lang || _failKey != key || !string.Equals(_failLastWhen, lastWhen, StringComparison.Ordinal))
		{
			_failLang = lang;
			_failKey = key;
			_failLastWhen = lastWhen;
			_failTitle = Tr.Get("aistatus.failures", "最近的失败");
			_failRows.Clear();
			for (int i = 0; i < failures.Count; i++)
			{
				AiFailureNote note = failures[i];
				AppendWrappedRows(_failRows, note.When + "  " + ShellText.Clean(FailureText.Describe(note.Kind, note.Message)), w - 48, 0.8f, Hearth.Rust);
			}
			if (_failRows.Count == 0)
			{
				_failRows.Add((Tr.Get("aistatus.noFailures", "这次开游戏以来没有失败。"), Hearth.QuillPale));
			}
		}
		return DrawCachedList(b, _failTitle, _failRows, x, y, w);
	}

	private static void AppendWrappedRows(List<(string Text, Color Color)> target, string item, int wrapW, float scale, Color color)
	{
		List<string> lines = Hearth.WrapLines(item, wrapW, scale);
		for (int i = 0; i < lines.Count; i++)
		{
			target.Add((lines[i], color));
		}
	}

	private static int DrawCachedList(SpriteBatch b, string title, List<(string Text, Color Color)> rows, int x, int y, int w)
	{
		const float scale = 0.8f;
		int lh = Hearth.LineHeight(scale);
		Rectangle card = new Rectangle(x, y, w, 56 + rows.Count * lh + 16);
		Hearth.CardSlip(b, card);
		Kit.SectionTitle(b, title, x + 20, y + 18);
		int ry = y + 56;
		for (int i = 0; i < rows.Count; i++)
		{
			(string text, Color ink) = rows[i];
			Hearth.Ink(b, text, new Vector2(x + 24, ry), ink, scale);
			ry += lh;
		}
		return card.Bottom;
	}
}
