using System;
using System.Collections.Generic;
using AISV.Core.News;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.UI.Shell;

/// <summary>世界 · 周报：复古双栏报纸、0.3s 纸张折角翻页动画、以及右上角“投稿 / 广告”编辑部抽屉。</summary>
internal sealed class NewsPage : ShellPage
{
	private static Color Paper => Hearth.Slip;
	private static Color PaperDeep => Hearth.ParchmentDeep;
	private static Color Ink => Hearth.Quill;
	private static Color InkSoft => Hearth.QuillSoft;
	private static Color Rule => Hearth.Seam;
	private static Color Red => Hearth.Berry;
	private static Color Up => Hearth.Berry;
	private static Color Down => Hearth.LeafDeep;
	private static Color UpSoft => Hearth.RosePale;
	private static Color GourmetGold => Hearth.Amber;
	private static Color GourmetGoldInk => Hearth.QuillSoft;
	private static Color GourmetGoldFill => Hearth.AmberPale;
	private static Color GourmetPaper => Hearth.Parchment;
	private static readonly Rectangle StarSrc = new Rectangle(346, 400, 8, 8);

	private const float BodyScale = 0.82f;
	private const float LeadScale = 0.95f;
	private const float TurnDuration = 0.30f;
	private const float ToastDuration = 4.0f;

	private static WeakReference<NewsPage>? _lastActive;

	private readonly Scroller _scroll = new Scroller(), _deskScroll = new Scroller();
	private readonly FieldSet _adFields = new FieldSet(), _subFields = new FieldSet();
	private readonly TextArea _adHeadline, _adBody, _subTitle, _subBody;
	private readonly Action _onPrev, _onNext, _onToggleDesk, _onCloseDesk, _onNoop;
	private readonly Action _onPickMart, _onPickFarm, _onFocusAdHead, _onFocusAdBody, _onBuyAd;
	private readonly Action _onFocusSubTitle, _onFocusSubBody, _onSubmitNews;
	private readonly Action[] _onDeskTabs, _onPickPresets;

	private IReadOnlyList<WeeklyNews> _editions = Array.Empty<WeeklyNews>();
	private int _index, _version = -1;
	private Rectangle _body;
	private float _turnTimer, _toastTimer;
	private int _turnDir, _deskTab, _toastWrapW = -1, _emptyWrapW = -1;
	private bool _deskOpen, _adPrefilled, _subPrefilled, _toastError;
	private string _adKind = "mart", _toast = "";

	private string _cacheKey = "", _cacheIssue = "", _cacheDate = "", _cachePage = "", _cacheWeekly = "", _cacheToggleBtn = "";
	private string _cacheAdStamp = "", _cacheIvHeader = "", _cacheSubStamp = "", _cacheStmtStamp = "", _cacheFarTitle = "";
	private string _cacheGourmetStamp = "", _cacheGourmetScore = "";
	private string _cacheLeadPhotoKey = "", _cacheLeadPhotoStamp = "", _cacheLeadPhotoCredit = "";
	private bool _hasGourmetColumn;
	private int _cacheVersion = -1, _cacheLeftW = -1, _cacheRightW = -1, _cacheToday = -1, _deskCacheVersion = -1, _deskCacheW = -1;

	private readonly List<string> _toastLines = new List<string>(), _emptyLines = new List<string>(), _quietLines = new List<string>();
	private readonly List<string> _marketNoteLines = new List<string>(), _commissionsNoteLines = new List<string>();
	private readonly List<string> _adHeadlineLines = new List<string>(), _adBodyLines = new List<string>();
	private readonly List<string> _gourmetTitleLines = new List<string>(), _gourmetMetaLines = new List<string>();
	private readonly List<string> _gourmetQuoteLines = new List<string>(), _gourmetBuzzLines = new List<string>(), _leadPhotoCaptionLines = new List<string>();
	private readonly List<string> _ivQuestionLines = new List<string>(), _ivQuoteLines = new List<string>();
	private readonly List<string> _subTitleLines = new List<string>(), _subBodyLines = new List<string>(), _farBodyLines = new List<string>();
	private readonly List<string> _marketPriceTexts = new List<string>(), _marketChangeTexts = new List<string>(), _jobDueTexts = new List<string>();
	private readonly List<Color> _jobDueColors = new List<Color>();
	private readonly List<List<string>> _storyLines = new List<List<string>>(), _stmtTitleLines = new List<List<string>>();
	private readonly List<List<string>> _stmtBodyLines = new List<List<string>>(), _jobTaskLines = new List<List<string>>(), _purseLines = new List<List<string>>();
	private readonly List<(string Title, string Body)> _presets = new List<(string, string)>();
	private readonly List<string> _presetLabels = new List<string>();
	private readonly List<(string Tag, Color Fill, Color Ink, string Title, List<string> Body, string Meta)> _queueItems = new List<(string, Color, Color, string, List<string>, string)>();

	public NewsPage(ShellContext ctx) : base(ctx)
	{
		_adHeadline = _adFields.Add(40, Tr.Get("news.desk.adHeadlinePh", "头版广告标题（可选）"), singleLine: true);
		_adBody = _adFields.Add(120, Tr.Get("news.desk.adBodyPh", "广告正文（最多 120 字）"), singleLine: false);
		_subTitle = _subFields.Add(WeeklyNewsDesk.MaxSubmissionChars, Tr.Get("news.desk.subTitlePh", "短讯标题"), singleLine: true);
		_subBody = _subFields.Add(WeeklyNewsDesk.MaxSubmissionChars, Tr.Get("news.desk.subBodyPh", "短讯正文（最多 80 字）"), singleLine: false);

		_onPrev = () => Go(_index + 1);
		_onNext = () => Go(_index - 1);
		_onToggleDesk = ToggleDesk;
		_onCloseDesk = CloseDesk;
		_onNoop = BlurFields;
		_onDeskTabs = new Action[] { () => SelectDeskTab(0), () => SelectDeskTab(1), () => SelectDeskTab(2) };
		_onPickMart = () => { BlurFields(); SelectAdKind("mart", forceFill: true); };
		_onPickFarm = () => { BlurFields(); SelectAdKind("farm", forceFill: true); };
		_onFocusAdHead = () => _adFields.Focus(_adHeadline);
		_onFocusAdBody = () => _adFields.Focus(_adBody);
		_onBuyAd = SubmitAd;
		_onFocusSubTitle = () => _subFields.Focus(_subTitle);
		_onFocusSubBody = () => _subFields.Focus(_subBody);
		_onSubmitNews = SubmitFarm;
		_onPickPresets = new Action[] { () => { BlurFields(); ApplyPreset(0); }, () => { BlurFields(); ApplyPreset(1); }, () => { BlurFields(); ApplyPreset(2); } };
	}

	private WeeklyNewsService? News => Ctx.News;
	private FieldSet? ActiveFields => !_deskOpen ? null : _deskTab == 0 ? _adFields : _deskTab == 1 ? _subFields : null;
	public override bool CapturesKeys => _deskOpen && ActiveFields?.Typing == true;

	public static bool TryTriggerActiveTurn(float progress = 0.40f)
	{
		if (Game1.activeClickableMenu is ShellMenu
			&& _lastActive != null
			&& _lastActive.TryGetTarget(out NewsPage? page)
			&& page._editions.Count > 1)
		{
			page.TriggerPreviewTurn(progress);
			return true;
		}
		return false;
	}

	internal void TriggerPreviewTurn(float progress = 0.40f)
	{
		_turnDir = -1;
		_turnTimer = TurnDuration * Math.Clamp(1f - progress, 0.05f, 0.95f);
	}

	public override void Reload()
	{
		WeeklyNewsService? news = News;
		if (news == null) { _editions = Array.Empty<WeeklyNews>(); return; }
		if (news.Version == _version && _editions.Count > 0) return;
		string? shown = _index < _editions.Count ? Key(_editions[_index]) : null;
		_version = news.Version;
		_editions = news.Editions();
		_index = 0;
		for (int i = 0; shown != null && i < _editions.Count; i++)
		{
			if (Key(_editions[i]) == shown) _index = i;
		}
		_cacheVersion = -1;
		_deskCacheVersion = -1;
		_presets.Clear();
	}

	private static string Key(WeeklyNews n) => n.Year + "." + n.Season + "." + n.Day;
	public override void Scroll(int direction) => (_deskOpen ? _deskScroll : _scroll).Wheel(direction);

	public override void Update()
	{
		if (_deskOpen) ActiveFields?.Update();
		float dt = Math.Min(0.05f, (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? 0.0167));
		if (_turnTimer > 0f) _turnTimer = Math.Max(0f, _turnTimer - dt);
		if (_toastTimer > 0f)
		{
			_toastTimer = Math.Max(0f, _toastTimer - dt);
			if (_toastTimer == 0f) _toast = "";
		}
	}

	public override bool StepBack()
	{
		if (!_deskOpen) return false;
		CloseDesk();
		return true;
	}

	public override void Closed()
	{
		base.Closed();
		_deskOpen = false;
		BlurFields();
		if (_lastActive != null && _lastActive.TryGetTarget(out NewsPage? active) && ReferenceEquals(active, this))
		{
			_lastActive = null;
		}
	}

	public override bool KeyPress(Keys key)
	{
		if (_deskOpen)
		{
			if (ActiveFields?.KeyPress(key) == true) return true;
			if (key == Keys.Escape) { CloseDesk(); return true; }
			if (key == Keys.Enter && (_deskTab == 0 || _deskTab == 1))
			{
				if (_deskTab == 0) SubmitAd(); else SubmitFarm();
				return true;
			}
			return _deskScroll.PageKeys(key, 240);
		}
		if (key == Keys.Left && _index + 1 < _editions.Count) { Go(_index + 1); return true; }
		if (key == Keys.Right && _index > 0) { Go(_index - 1); return true; }
		return _scroll.PageKeys(key, _body.Height - 80);
	}

	private void Go(int index)
	{
		int target = Math.Clamp(index, 0, Math.Max(0, _editions.Count - 1));
		if (_editions.Count > 1 && target != _index)
		{
			_turnDir = target > _index ? -1 : 1;
			_turnTimer = TurnDuration;
		}
		Game1.playSound("shwip");
		_index = target;
		_scroll.Reset();
	}

	private void BlurFields() { _adFields.BlurAll(); _subFields.BlurAll(); }

	private void ToggleDesk()
	{
		if (_deskOpen) { CloseDesk(); return; }
		_deskOpen = true;
		_deskScroll.Reset();
		Game1.playSound("bigSelect");
		EnsurePresets();
		if (!_adPrefilled) { SelectAdKind(_adKind, forceFill: true); _adPrefilled = true; }
		PrefillSubmission();
	}

	private void CloseDesk() { _deskOpen = false; BlurFields(); Game1.playSound("bigDeSelect"); }

	private void SelectDeskTab(int tab)
	{
		if (_deskTab == tab) return;
		BlurFields();
		_deskTab = tab;
		_deskScroll.Reset();
		Game1.playSound("smallSelect");
		if (tab == 1) { EnsurePresets(); PrefillSubmission(); }
	}

	private void PrefillSubmission()
	{
		if (!_subPrefilled && _presets.Count > 0 && _subTitle.Text.Length == 0 && _subBody.Text.Length == 0)
		{
			_subTitle.Text = _presets[0].Title;
			_subBody.Text = _presets[0].Body;
			_subPrefilled = true;
		}
	}

	private void SelectAdKind(string kind, bool forceFill)
	{
		bool changed = _adKind != kind;
		_adKind = kind;
		if (changed) Game1.playSound("smallSelect");
		if (!forceFill && !changed) return;
		string farmRaw = Game1.player?.farmName.Value?.Trim() ?? "";
		string farm = string.IsNullOrEmpty(farmRaw) ? Tr.Get("news.preset.defaultFarm", "星露") : WeeklyNewsRules.CleanForPaper(farmRaw);
		if (kind == "mart")
		{
			_adHeadline.Text = Tr.Get("news.desk.martAdTitle", "{{farm}}小超市大促 · 限时 3 天客流旺！", ("farm", farm));
			_adBody.Text = Tr.Get("news.desk.martAdBody", "本周精选鲜货与礼盒齐上架，凭周报宣传单享热销气氛（出刊起 +20% 客流 3 天）。", ("farm", farm));
		}
		else
		{
			_adHeadline.Text = Tr.Get("news.desk.farmAdTitle", "{{farm}}农场直供精品预告", ("farm", farm));
			_adBody.Text = Tr.Get("news.desk.farmAdBody", "新鲜蔬果与手作特产每日整装出货，欢迎乡邻关注本周行情与直供好货！", ("farm", farm));
		}
	}

	private void ApplyPreset(int idx)
	{
		EnsurePresets();
		if (idx < 0 || idx >= _presets.Count) return;
		_subTitle.Text = _presets[idx].Title;
		_subBody.Text = _presets[idx].Body;
		Game1.playSound("smallSelect");
	}

	private void SubmitAd()
	{
		if (News == null) { ShowToast(Tr.Get("news.ad.disabled", "《鹈鹕镇周报》未开启。"), true); return; }
		BlurFields();
		string? err = News.BuyFrontPageAd(_adKind, _adHeadline.Text, _adBody.Text);
		if (err != null) { ShowToast(err, true); return; }
		_deskCacheVersion = -1; _deskTab = 2; _deskScroll.Reset();
		Game1.playSound("purchase");
		ShowToast(Tr.Get("news.desk.adQueued", "已付 400g 预订下期头版广告，周日出刊登出！"), false);
	}

	private void SubmitFarm()
	{
		if (News == null) { ShowToast(Tr.Get("news.submit.disabled", "《鹈鹕镇周报》未开启。"), true); return; }
		BlurFields();
		string? err = News.SubmitFarmNews(_subTitle.Text, _subBody.Text);
		if (err != null) { ShowToast(err, true); return; }
		_deskCacheVersion = -1; _deskTab = 2; _deskScroll.Reset();
		Game1.playSound("newArtifact");
		ShowToast(Tr.Get("news.desk.subQueued", "农场短讯已送达编辑部，周日出刊见报！"), false);
	}

	private void ShowToast(string text, bool error)
	{
		_toast = text; _toastError = error; _toastTimer = ToastDuration; _toastWrapW = -1;
		if (error) Game1.playSound("cancel");
	}

	private void EnsurePresets()
	{
		if (News == null) return;
		IReadOnlyList<(string Title, string Body)> items = News.SuggestedSubmissions();
		_presets.Clear(); _presetLabels.Clear();
		for (int i = 0; i < items.Count; i++)
		{
			_presets.Add(items[i]);
			_presetLabels.Add(Tr.Get("news.desk.presetBtn", "模板{{n}}：{{title}}", ("n", i + 1), ("title", items[i].Title)));
		}
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (_lastActive == null || !_lastActive.TryGetTarget(out NewsPage? active) || !ReferenceEquals(active, this))
		{
			_lastActive = new WeakReference<NewsPage>(this);
		}
		Hearth.Fill(b, area, Paper);
		Rectangle mast = new Rectangle(area.X, area.Y, area.Width, 124);
		if (_editions.Count == 0)
		{
			_body = new Rectangle(area.X, mast.Bottom, area.Width, area.Bottom - mast.Bottom);
			DrawMasthead(b, mast, null, hits);
			Rectangle rest = new Rectangle(area.X + 60, mast.Bottom, area.Width - 120, area.Bottom - mast.Bottom);
			if (_emptyWrapW != rest.Width)
			{
				_emptyWrapW = rest.Width;
				Rewrap(_emptyLines, Tr.Get("news.none", "第一期《鹈鹕镇周报》会在本月 7 日晚上出刊，第二天早上送到你的信箱。"), Math.Max(80, rest.Width), 0.85f);
			}
			int ey = rest.Center.Y - _emptyLines.Count * Hearth.LineHeight(0.85f) / 2 - 20;
			for (int i = 0; i < _emptyLines.Count; i++)
			{
				Hearth.Ink(b, _emptyLines[i], new Vector2(rest.Center.X - Hearth.Width(_emptyLines[i], 0.85f) / 2, ey), InkSoft, 0.85f);
				ey += Hearth.LineHeight(0.85f);
			}
			if (_deskOpen) DrawDeskDrawer(b, _body, hits);
			DrawToast(b, area);
			return;
		}
		WeeklyNews n = _editions[Math.Clamp(_index, 0, _editions.Count - 1)];
		Rectangle nav = new Rectangle(area.X, area.Bottom - 58, area.Width, 58);
		_body = new Rectangle(area.X, mast.Bottom, area.Width, nav.Y - mast.Bottom);
		bool narrow = _body.Width < 760;
		const int pad = 32, gap = 36;
		int inner = Math.Max(200, _body.Width - pad * 2);
		int leftW = narrow ? inner : (inner - gap) * 56 / 100;
		int rightW = narrow ? inner : inner - gap - leftW;
		EnsureEditionCache(n, leftW, rightW);
		DrawMasthead(b, mast, n, hits);
		DrawBody(b, n, narrow, pad, gap, leftW, rightW);
		DrawNav(b, nav, hits);
		if (_turnTimer > 0f) DrawPageTurn(b, area);
		if (_deskOpen) DrawDeskDrawer(b, _body, hits);
		DrawToast(b, area);
	}

	private static void Rewrap(List<string> dst, string text, int w, float scale)
	{
		dst.Clear();
		if (text.Length > 0) dst.AddRange(Hearth.WrapLines(text, w, scale));
	}

	private void EnsureEditionCache(WeeklyNews n, int leftW, int rightW)
	{
		string key = Key(n);
		int ver = News?.Version ?? 0, today = Game1.Date.TotalDays;
		if (_cacheKey == key && _cacheVersion == ver && _cacheLeftW == leftW && _cacheRightW == rightW && _cacheToday == today) return;
		_cacheKey = key; _cacheVersion = ver; _cacheLeftW = leftW; _cacheRightW = rightW; _cacheToday = today;

		_cacheIssue = Tr.Get("news.issue", "第{{issue}}期", ("issue", n.Edition));
		_cacheDate = Tr.Get("news.date", "第{{year}}年{{season}}{{day}}日", ("year", n.Year), ("season", ShellText.Season(n.Season)), ("day", n.Day));
		_cacheWeekly = Tr.Get("news.weekly", "每周日出刊");
		_cachePage = Tr.Get("news.page", "往期 {{n}} / {{total}}", ("n", _editions.Count - _index), ("total", _editions.Count));
		_cacheToggleBtn = Tr.Get("news.desk.toggle", "投稿 / 广告");
		_cacheAdStamp = Tr.Get("news.frontAd.stamp", "头版广告");
		_cacheSubStamp = Tr.Get("news.submission.stamp", "农场来稿");
		_cacheStmtStamp = Tr.Get("news.statement.stamp", "澄清启事");

		_storyLines.Clear();
		for (int i = 0; i < n.Stories.Count; i++) _storyLines.Add(Hearth.WrapLines(ShellText.Clean(n.Stories[i].Text), leftW, i == 0 ? LeadScale : BodyScale));

		_cacheLeadPhotoKey = (n.LeadPhotoKey ?? "").Trim();
		_leadPhotoCaptionLines.Clear();
		if (_cacheLeadPhotoKey.Length > 0)
		{
			int photoTextW = Math.Max(80, leftW - 32);
			_cacheLeadPhotoStamp = Hearth.Truncate(Tr.Get("news.leadPhoto.stamp", "头版实拍"), Math.Max(60, photoTextW - 18), 0.58f);
			string cleanCaption = ShellText.Clean(n.LeadPhotoCaption);
			if (cleanCaption.Length > 0) Rewrap(_leadPhotoCaptionLines, cleanCaption, photoTextW, 0.72f);
			string cleanCredit = ShellText.Clean(n.LeadPhotoCredit);
			_cacheLeadPhotoCredit = cleanCredit.Length > 0 ? Hearth.Truncate(Tr.Get("news.leadPhoto.credit", "摄影 · {{credit}}", ("credit", cleanCredit)), photoTextW, 0.64f) : "";
		}
		else
		{
			_cacheLeadPhotoStamp = "";
			_cacheLeadPhotoCredit = "";
		}

		int boxW = Math.Max(120, leftW - 36);
		_hasGourmetColumn = n.GourmetColumn != null;
		_gourmetTitleLines.Clear(); _gourmetMetaLines.Clear(); _gourmetQuoteLines.Clear(); _gourmetBuzzLines.Clear();
		if (n.GourmetColumn is GourmetColumn gc)
		{
			_cacheGourmetStamp = Tr.Get("news.gourmet.stamp", "美食探店特刊");
			_cacheGourmetScore = Tr.Get("news.gourmet.score", "评分 {{score}}/100", ("score", gc.Score));
			string critic = gc.CriticName.Length > 0 ? ShellText.Clean(gc.CriticName) : Tr.Get("news.gourmet.defaultCritic", "美食家");
			string item = gc.ItemName.Length > 0 ? ShellText.Clean(gc.ItemName) : Tr.Get("news.gourmet.defaultItem", "特选风味");
			string gourmetTitle = gc.Title.Length > 0
				? ShellText.Clean(gc.Title)
				: Tr.Get("news.gourmet.defaultTitle", "{{critic}}盛赞「{{item}}」", ("critic", critic), ("item", item));
			Rewrap(_gourmetTitleLines, gourmetTitle, boxW, 0.9f);
			string groupLabel = gc.Group.Length > 0 ? MartNames.Group(gc.Group) : "";
			string itemLabel = groupLabel.Length > 0
				? Tr.Get("news.gourmet.itemGroup", "{{item}}（{{group}}）", ("item", item), ("group", groupLabel))
				: item;
			string meta = Tr.Get(
				"news.gourmet.metaLine",
				"食评人：{{critic}} · 评分 {{score}}/100 · {{item}} · 成交价 {{gold}}g",
				("critic", critic),
				("score", gc.Score),
				("item", itemLabel),
				("gold", gc.SoldGold));
			Rewrap(_gourmetMetaLines, meta, boxW, 0.74f);
			if (gc.PlayerQuote.Length > 0)
			{
				Rewrap(_gourmetQuoteLines, "「" + ShellText.Clean(gc.PlayerQuote) + "」", Math.Max(100, boxW - 18), BodyScale);
			}
			if (gc.TownBuzz.Length > 0)
			{
				Rewrap(_gourmetBuzzLines, Tr.Get("news.gourmet.buzzLine", "镇上热议：{{buzz}}", ("buzz", ShellText.Clean(gc.TownBuzz))), boxW, 0.76f);
			}
		}
		else
		{
			_cacheGourmetStamp = "";
			_cacheGourmetScore = "";
		}

		Rewrap(_adHeadlineLines, n.FrontAd != null ? ShellText.Clean(n.FrontAd.Headline) : "", boxW, 0.9f);
		Rewrap(_adBodyLines, n.FrontAd != null ? ShellText.Clean(n.FrontAd.Body) : "", boxW, BodyScale);

		_ivQuestionLines.Clear(); _ivQuoteLines.Clear();
		string ivBase = Tr.Get("news.interview.title", "周六街头专访");
		_cacheIvHeader = n.Interview != null && n.Interview.ReporterName.Length > 0 ? ivBase + " · " + ShellText.Clean(n.Interview.ReporterName) : ivBase;
		if (n.Interview != null)
		{
			int ivW = Math.Max(100, leftW - 100);
			Rewrap(_ivQuestionLines, ShellText.Clean(n.Interview.Question), ivW, 0.76f);
			string who = n.Interview.PlayerName.Length > 0 ? ShellText.Clean(n.Interview.PlayerName) : ShellText.Clean(Game1.player?.Name ?? "");
			Rewrap(_ivQuoteLines, "「" + ShellText.Clean(n.Interview.Quote) + "」 —— " + who, ivW, BodyScale);
		}

		Rewrap(_subTitleLines, n.Submission != null ? ShellText.Clean(n.Submission.Title) : "", boxW, 0.88f);
		Rewrap(_subBodyLines, n.Submission != null ? ShellText.Clean(n.Submission.Body) : "", boxW, BodyScale);

		_stmtTitleLines.Clear(); _stmtBodyLines.Clear();
		for (int i = 0; i < n.Statements.Count; i++)
		{
			_stmtTitleLines.Add(n.Statements[i].Title.Length > 0 ? Hearth.WrapLines(ShellText.Clean(n.Statements[i].Title), boxW, 0.86f) : new List<string>());
			_stmtBodyLines.Add(n.Statements[i].Body.Length > 0 ? Hearth.WrapLines(ShellText.Clean(n.Statements[i].Body), boxW, BodyScale) : new List<string>());
		}

		_cacheFarTitle = n.FarTitle.Trim().Length > 0 ? ShellText.Clean(n.FarTitle) : Tr.Get("news.beyond", "山谷之外");
		Rewrap(_farBodyLines, ShellText.Clean(n.FarBody), Math.Max(100, leftW - 40), BodyScale);
		Rewrap(_quietLines, Tr.Get("news.quiet", "这周镇上风平浪静，没什么新闻。"), leftW, BodyScale);
		Rewrap(_marketNoteLines, Tr.Get("news.marketNote", "出货箱结算价，出刊那天的；涨跌和一周前比。"), rightW, 0.66f);
		Rewrap(_commissionsNoteLines, Tr.Get("news.commissionsNote", "接委托请到外壳“世界”里的“委托”。"), rightW, 0.66f);

		_marketPriceTexts.Clear(); _marketChangeTexts.Clear();
		for (int i = 0; i < n.Prices.Count; i++)
		{
			_marketPriceTexts.Add(n.Prices[i].Price + "g");
			_marketChangeTexts.Add(WeeklyNewsRules.ShortChange(n.Prices[i].WeekChange));
		}

		_jobTaskLines.Clear(); _jobDueTexts.Clear(); _jobDueColors.Clear();
		int jobTw = Math.Max(80, rightW - 66);
		for (int i = 0; i < n.Jobs.Count; i++)
		{
			WeeklyCommissionLine c = n.Jobs[i];
			_jobTaskLines.Add(Hearth.WrapLines(ShellText.Clean(c.Task), jobTw, 0.72f));
			int left = c.LastDay - today;
			string due = left > 0 ? Tr.Get("news.daysLeft", "{{days}} 天内有效", ("days", left)) : left == 0 ? Tr.Get("news.dueToday", "今天截止") : Tr.Get("news.expired", "已截止");
			_jobDueTexts.Add(Tr.Get("news.reward", "酬劳 {{gold}}g", ("gold", c.RewardGold)) + " · " + due);
			_jobDueColors.Add(left <= 0 ? Up : Hearth.Amber);
		}

		_purseLines.Clear();
		for (int i = 0; i < n.Purse.Count; i++) _purseLines.Add(Hearth.WrapLines("· " + ShellText.Clean(n.Purse[i]), rightW, BodyScale));
	}

	private void DrawMasthead(SpriteBatch b, Rectangle r, WeeklyNews? n, Hits hits)
	{
		const int pad = 32;
		string toggleLabel = _cacheToggleBtn.Length > 0 ? _cacheToggleBtn : Tr.Get("news.desk.toggle", "投稿 / 广告");
		int btnW = (int)Hearth.Width(toggleLabel, 0.74f) + 28;
		Rectangle toggleBtn = new Rectangle(r.Right - pad - btnW, r.Y + 12, btnW, 36);
		Hearth.Bordered(b, toggleBtn, _deskOpen ? Red : Hearth.Hover(toggleBtn) ? PaperDeep : Paper, _deskOpen ? Red : Ink, 8, 2);
		Hearth.InkMiddle(b, toggleLabel, toggleBtn, _deskOpen ? Paper : Ink, 0.74f);
		hits.Add(toggleBtn, _onToggleDesk);

		int availTitleW = Math.Max(100, toggleBtn.X - (r.X + pad) - 20);
		string title = Tr.Get("news.paperTitle", "鹈鹕镇周报");
		SpriteFont font = Game1.dialogueFont;
		float ts = 1f;
		if (font.LineSpacing * 2 <= 74 && Hearth.Measure(title, 2f, font).X <= availTitleW)
		{
			ts = 2f;
		}
		else if (Hearth.Measure(title, 1f, font).X > availTitleW)
		{
			font = Game1.smallFont;
			title = Hearth.Truncate(title, availTitleW, 1f);
		}
		Vector2 size = Hearth.Measure(title, ts, font);
		int ruleY = r.Bottom - 44;
		float titleX = Math.Max(r.X + pad, Math.Min(r.Center.X - size.X / 2f, toggleBtn.X - size.X - 20));
		Vector2 tp = new Vector2(titleX, r.Y + Math.Max(4, (ruleY - r.Y - (int)size.Y) / 2));
		Hearth.Ink(b, title, tp + new Vector2(2f, 2f), Rule, ts, font);
		Hearth.Ink(b, title, tp, Ink, ts, font);

		int leftSpace = (int)tp.X - (r.X + pad) - 24;
		int rightSpace = Math.Min(toggleBtn.X, r.Right - pad) - (int)(tp.X + size.X) - 36;
		int wing = Math.Min(160, Math.Min(leftSpace, rightSpace));
		if (wing > 40)
		{
			int wy = (int)(tp.Y + size.Y / 2);
			Hearth.HLine(b, (int)tp.X - 20 - wing, wy - 3, wing, Ink, 2);
			Hearth.HLine(b, (int)tp.X - 20 - wing, wy + 2, wing, Ink, 1);
			Hearth.HLine(b, (int)(tp.X + size.X) + 20, wy - 3, wing, Ink, 2);
			Hearth.HLine(b, (int)(tp.X + size.X) + 20, wy + 2, wing, Ink, 1);
		}

		Hearth.HLine(b, r.X + pad, ruleY, r.Width - pad * 2, Ink, 3);
		Hearth.HLine(b, r.X + pad, ruleY + 6, r.Width - pad * 2, Ink, 1);
		Hearth.HLine(b, r.X + pad, r.Bottom - 6, r.Width - pad * 2, Ink, 1);
		const float s = 0.7f;
		int ty = ruleY + 11;
		int leftEdge = r.X + pad + 4;
		int rightEdge = r.Right - pad - 4;
		if (n != null)
		{
			Hearth.InkBold(b, _cacheIssue, new Vector2(leftEdge, ty), Ink, s);
			leftEdge += (int)Hearth.Width(_cacheIssue, s) + 10;
		}
		string weekly = _cacheWeekly.Length > 0 ? _cacheWeekly : Tr.Get("news.weekly", "每周日出刊");
		bool showWeekly = r.Width >= 700;
		if (showWeekly)
		{
			float weeklyW = Hearth.Width(weekly, s);
			if (rightEdge - weeklyW > leftEdge + 10)
			{
				Hearth.Ink(b, weekly, new Vector2(rightEdge - weeklyW, ty), InkSoft, s);
				rightEdge -= (int)weeklyW + 12;
			}
		}
		if (n != null && rightEdge > leftEdge + 10)
		{
			string dateShown = Hearth.Truncate(_cacheDate, rightEdge - leftEdge, s);
			float dateW = Hearth.Width(dateShown, s);
			float dateX = showWeekly
				? Math.Clamp(r.Center.X - dateW / 2f, leftEdge, Math.Max(leftEdge, rightEdge - dateW))
				: Math.Max(leftEdge, rightEdge - dateW);
			Hearth.Ink(b, dateShown, new Vector2(dateX, ty), Ink, s);
		}
	}

	private void DrawBody(SpriteBatch b, WeeklyNews n, bool narrow, int pad, int gap, int leftW, int rightW)
	{
		int leftX = _body.X + pad, top = _body.Y + 10 - _scroll.Offset;
		Hearth.BeginClip(b, _body);
		int bottom;
		if (narrow)
		{
			int y = DrawNewsColumn(b, n, leftX, top, leftW);
			y = DrawMarket(b, n, leftX, y + 22, rightW);
			y = DrawCommissions(b, n, leftX, y + 22, rightW);
			bottom = DrawPurse(b, n, leftX, y, rightW);
		}
		else
		{
			int rightX = leftX + leftW + gap;
			int leftBottom = DrawNewsColumn(b, n, leftX, top, leftW);
			int rightBottom = DrawMarket(b, n, rightX, top, rightW);
			rightBottom = DrawCommissions(b, n, rightX, rightBottom + 22, rightW);
			rightBottom = DrawPurse(b, n, rightX, rightBottom, rightW);
			bottom = Math.Max(leftBottom, rightBottom);
			Hearth.VLine(b, leftX + leftW + gap / 2, top + 4, bottom - top - 8, Rule, 1);
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, _body, bottom + 16, 10);
	}

	private int DrawPurse(SpriteBatch b, WeeklyNews n, int x, int y, int w)
	{
		if (n.Purse.Count == 0) return y;
		y = Column(b, Tr.Get("news.money", "本周钱事"), x, y + 22, w);
		for (int i = 0; i < _purseLines.Count; i++) y = DrawLines(b, _purseLines[i], x, y, Ink);
		return y;
	}

	private int DrawNewsColumn(SpriteBatch b, WeeklyNews n, int x, int y, int w)
	{
		if (n.GourmetColumn != null && _hasGourmetColumn) y = DrawGourmetColumnBox(b, x, y, w) + 12;
		if (n.FrontAd != null) y = DrawFrontAdBox(b, x, y, w) + 12;
		y = Column(b, Tr.Get("news.town", "镇上新闻"), x, y, w);
		if (n.Stories.Count == 0) y = DrawLines(b, _quietLines, x, y, InkSoft);
		for (int i = 0; i < _storyLines.Count; i++)
		{
			if (i > 0) { Ornament(b, x + w / 2, y + 1); y += 12; }
			y = DrawLines(b, _storyLines[i], x, y, Ink, i == 0 ? LeadScale : BodyScale, bold: i == 0);
			if (i == 0) y = DrawLeadPhotoBox(b, x, y, w);
		}
		if (_storyLines.Count == 0) y = DrawLeadPhotoBox(b, x, y, w);
		if (n.Interview != null) y = DrawInterviewBox(b, n.Interview, x, y + 10, w);
		if (n.Submission != null) y = DrawBoxNote(b, x, y + 14, w, Paper, InkSoft, false, _cacheSubStamp, PaperDeep, Ink, ShellText.Clean(n.Submission.Author), _subTitleLines, 0.88f, _subBodyLines);
		for (int i = 0; i < n.Statements.Count; i++) y = DrawBoxNote(b, x, y + 14, w, PaperDeep, Rule, true, _cacheStmtStamp, UpSoft, Red, "", _stmtTitleLines[i], 0.86f, _stmtBodyLines[i]);
		if (News?.BeyondShown == true && _farBodyLines.Count > 0)
		{
			y += 18;
			int h = 28 + Hearth.LineHeight(0.9f) + _farBodyLines.Count * Hearth.LineHeight(BodyScale) + 18;
			Rectangle box = new Rectangle(x, y, w, h);
			Frame(b, box, PaperDeep, Rule, 1);
			Hearth.HLine(b, box.X, box.Y, box.Width, Ink, 2);
			Hearth.HLine(b, box.X, box.Bottom - 1, box.Width, Ink, 1);
			int ty = box.Y + 18;
			Hearth.InkBold(b, _cacheFarTitle, new Vector2(box.X + 20, ty), Red, 0.9f);
			DrawLines(b, _farBodyLines, box.X + 20, ty + Hearth.LineHeight(0.9f) + 10, Ink);
			y = box.Bottom + 6;
		}
		return y;
	}

	private int DrawLeadPhotoBox(SpriteBatch b, int x, int y, int w)
	{
		if (_cacheLeadPhotoKey.Length == 0) return y;
		Texture2D? tex = Ctx.ResolvePhotoTexture?.Invoke(_cacheLeadPhotoKey);
		if (tex == null || tex.IsDisposed || tex.Width <= 0 || tex.Height <= 0) return y;

		const int padX = 12, padTop = 10, padBottom = 10;
		int wellW = Math.Max(80, w - padX * 2);
		int maxWellH = Math.Clamp(wellW * 9 / 16, 130, 224);
		float fit = Math.Min(wellW / (float)tex.Width, maxWellH / (float)tex.Height);
		int imgW = Math.Max(1, (int)MathF.Round(tex.Width * fit));
		int imgH = Math.Max(1, (int)MathF.Round(tex.Height * fit));
		int wellH = Math.Max(imgH + 8, Math.Min(maxWellH, 140));

		int textW = Math.Max(60, w - (padX + 4) * 2);
		int tagH = Hearth.LineHeight(0.58f) + 10;
		int creditLh = Hearth.LineHeight(0.64f);
		bool hasCredit = _cacheLeadPhotoCredit.Length > 0;
		int stampW = Hearth.TagWidth(_cacheLeadPhotoStamp, 0.58f);
		int creditW = hasCredit ? (int)Hearth.Width(_cacheLeadPhotoCredit, 0.64f) : 0;
		bool creditSameRow = hasCredit && stampW + creditW + 12 <= textW;
		int headerH = creditSameRow ? Math.Max(tagH, creditLh) : (hasCredit ? tagH + 4 + creditLh : tagH);

		int capLh = Hearth.LineHeight(0.72f);
		int capH = _leadPhotoCaptionLines.Count * capLh;
		int boxH = padTop + wellH + 10 + headerH + (capH > 0 ? 6 + capH : 0) + padBottom;
		Rectangle box = new Rectangle(x, y + 4, w, boxH);
		if (box.Bottom >= _body.Y - 20 && box.Y <= _body.Bottom + 20)
		{
			Hearth.Fill(b, new Rectangle(box.X + 3, box.Y + 4, box.Width, box.Height), Color.Black * 0.14f);
			Frame(b, box, new Color(255, 250, 238), InkSoft, 1);
			DrawCornerBrackets(b, box, InkSoft);

			Rectangle well = new Rectangle(box.X + padX, box.Y + padTop, wellW, wellH);
			Frame(b, well, new Color(46, 36, 28), Rule, 1);
			b.Draw(tex, new Rectangle(well.Center.X - imgW / 2, well.Center.Y - imgH / 2, imgW, imgH), new Color(252, 245, 232));

			int tx = box.X + padX + 4;
			int ty = well.Bottom + 10;
			Hearth.Tag(b, new Vector2(tx, ty), _cacheLeadPhotoStamp, PaperDeep, Ink, 0.58f);
			if (hasCredit)
			{
				int cx = creditSameRow ? box.Right - padX - 4 - creditW : tx;
				int cy = creditSameRow ? ty + Math.Max(0, (tagH - creditLh) / 2) : ty + tagH + 4;
				Hearth.Ink(b, _cacheLeadPhotoCredit, new Vector2(cx, cy), InkSoft, 0.64f);
			}
			ty += headerH;
			if (_leadPhotoCaptionLines.Count > 0)
			{
				ty += 6;
				for (int i = 0; i < _leadPhotoCaptionLines.Count; i++)
				{
					Hearth.Ink(b, _leadPhotoCaptionLines[i], new Vector2(tx, ty), Ink, 0.72f);
					ty += capLh;
				}
			}
		}
		return box.Bottom + 10;
	}

	private int DrawGourmetColumnBox(SpriteBatch b, int x, int y, int w)
	{
		int tagH = Hearth.LineHeight(0.6f) + 10;
		int badgeW = 10 + 16 + 6 + (int)Hearth.Width(_cacheGourmetScore, 0.62f) + 10;
		int badgeH = Math.Max(tagH, Hearth.LineHeight(0.62f) + 10);
		int stampW = Hearth.TagWidth(_cacheGourmetStamp, 0.6f);
		bool badgeSameRow = stampW + badgeW + 12 <= w - 36;
		int headerH = badgeSameRow ? Math.Max(tagH, badgeH) : tagH + 6 + badgeH;

		int titleH = _gourmetTitleLines.Count * Hearth.LineHeight(0.9f);
		int metaH = _gourmetMetaLines.Count * Hearth.LineHeight(0.74f);
		int quoteH = _gourmetQuoteLines.Count * Hearth.LineHeight(BodyScale);
		int buzzH = _gourmetBuzzLines.Count * Hearth.LineHeight(0.76f);

		int contentH = headerH;
		if (titleH > 0) contentH += 8 + titleH;
		if (metaH > 0) contentH += 4 + metaH;
		if (quoteH > 0) contentH += 8 + quoteH + 8;
		if (buzzH > 0) contentH += 6 + buzzH;

		Rectangle box = new Rectangle(x, y, w, 14 + contentH + 14);
		Frame(b, box, GourmetPaper, InkSoft, 1);
		Rectangle inner = Hearth.Inflate(box, -3);
		Hearth.HLine(b, inner.X, inner.Y, inner.Width, GourmetGold, 1);
		Hearth.HLine(b, inner.X, inner.Bottom - 1, inner.Width, GourmetGold, 1);
		Hearth.VLine(b, inner.X, inner.Y, inner.Height, GourmetGold, 1);
		Hearth.VLine(b, inner.Right - 1, inner.Y, inner.Height, GourmetGold, 1);

		int ty = box.Y + 14;
		int tx = box.X + 18;
		Hearth.Tag(b, new Vector2(tx, ty), _cacheGourmetStamp, GourmetGold, Paper, 0.6f);

		int badgeX = badgeSameRow ? box.Right - 18 - badgeW : tx;
		int badgeY = badgeSameRow ? ty : ty + tagH + 6;
		Rectangle badgeRect = new Rectangle(badgeX, badgeY, badgeW, badgeH);
		Hearth.Bordered(b, badgeRect, GourmetGoldFill, GourmetGold, 6, 1);
		b.Draw(Game1.mouseCursors, new Vector2(badgeRect.X + 8, badgeRect.Center.Y - 8), StarSrc, Color.White, 0f, Vector2.Zero, 2f, SpriteEffects.None, 1f);
		Rectangle badgeTextRect = new Rectangle(badgeRect.X + 26, badgeRect.Y, badgeRect.Width - 32, badgeRect.Height);
		Hearth.InkMiddle(b, _cacheGourmetScore, badgeTextRect, GourmetGoldInk, 0.62f);
		Hearth.InkMiddle(b, _cacheGourmetScore, new Rectangle(badgeTextRect.X + 1, badgeTextRect.Y, badgeTextRect.Width, badgeTextRect.Height), GourmetGoldInk, 0.62f);

		ty += headerH;
		if (_gourmetTitleLines.Count > 0)
		{
			ty += 8;
			ty = DrawLines(b, _gourmetTitleLines, tx, ty, Ink, 0.9f, bold: true) - 6;
		}
		if (_gourmetMetaLines.Count > 0)
		{
			ty += 4;
			ty = DrawLines(b, _gourmetMetaLines, tx, ty, GourmetGoldInk, 0.74f) - 6;
		}
		if (_gourmetQuoteLines.Count > 0)
		{
			ty += 8;
			Rectangle quoteBox = new Rectangle(tx, ty, Math.Max(40, box.Width - 36), quoteH + 8);
			Hearth.Fill(b, quoteBox, Paper * 0.72f);
			Hearth.Fill(b, new Rectangle(quoteBox.X, quoteBox.Y, 3, quoteBox.Height), GourmetGold);
			DrawLines(b, _gourmetQuoteLines, quoteBox.X + 12, quoteBox.Y + 4, GourmetGoldInk, BodyScale);
			ty = quoteBox.Bottom;
		}
		if (_gourmetBuzzLines.Count > 0)
		{
			ty += 6;
			DrawLines(b, _gourmetBuzzLines, tx, ty, InkSoft, 0.76f);
		}
		return box.Bottom;
	}

	private int DrawFrontAdBox(SpriteBatch b, int x, int y, int w)
	{
		int tagH = Hearth.LineHeight(0.6f) + 10, headH = _adHeadlineLines.Count * Hearth.LineHeight(0.9f), bodyH = _adBodyLines.Count * Hearth.LineHeight(BodyScale);
		Rectangle box = new Rectangle(x, y, w, 12 + tagH + 6 + headH + (headH > 0 && bodyH > 0 ? 4 : 0) + bodyH + 12);
		Frame(b, box, Paper, Ink, 2);
		Frame(b, Hearth.Inflate(box, -4), PaperDeep, Ink, 1);
		DrawCornerBrackets(b, box, Red);
		int ty = box.Y + 12;
		Hearth.Tag(b, new Vector2(box.X + 18, ty), _cacheAdStamp, Red, Paper, 0.6f);
		ty += tagH + 6;
		DrawLines(b, _adHeadlineLines, box.X + 18, ty, Ink, 0.9f, bold: true);
		DrawLines(b, _adBodyLines, box.X + 18, ty + headH + (headH > 0 && bodyH > 0 ? 4 : 0), Ink);
		return box.Bottom;
	}

	private int DrawInterviewBox(SpriteBatch b, WeeklyInterview iv, int x, int y, int w)
	{
		int qH = _ivQuestionLines.Count * Hearth.LineHeight(0.76f), quoteH = _ivQuoteLines.Count * Hearth.LineHeight(BodyScale);
		Rectangle box = new Rectangle(x, y, w, Math.Max(76, 26 + Hearth.LineHeight(0.76f) + 6 + qH + (qH > 0 ? 6 : 0) + quoteH));
		Frame(b, box, PaperDeep, Rule, 1);
		Hearth.Fill(b, new Rectangle(box.X, box.Y, 4, box.Height), Red);
		Rectangle face = new Rectangle(box.X + 14, box.Y + 14, 52, 52);
		Mugshot(b, face, iv.Reporter);
		int tx = face.Right + 12, ty = box.Y + 14;
		Hearth.InkBold(b, _cacheIvHeader, new Vector2(tx, ty), Red, 0.76f);
		ty += Hearth.LineHeight(0.76f) + 6;
		DrawLines(b, _ivQuestionLines, tx, ty, InkSoft, 0.76f);
		DrawLines(b, _ivQuoteLines, tx, ty + qH + (qH > 0 ? 6 : 0), Ink, BodyScale, bold: true);
		return box.Bottom;
	}

	private static int DrawBoxNote(SpriteBatch b, int x, int y, int w, Color fill, Color border, bool redDoubleTop, string stamp, Color stampFill, Color stampInk, string meta, List<string> titles, float titleScale, List<string> bodies)
	{
		int tagH = Hearth.LineHeight(0.6f) + 10, titleH = titles.Count * Hearth.LineHeight(titleScale), bodyH = bodies.Count * Hearth.LineHeight(BodyScale);
		Rectangle box = new Rectangle(x, y, w, 14 + tagH + 6 + titleH + (titleH > 0 && bodyH > 0 ? 4 : 0) + bodyH + 14);
		Frame(b, box, fill, border, 1);
		if (redDoubleTop) { Hearth.HLine(b, box.X, box.Y, box.Width, Red, 2); Hearth.HLine(b, box.X, box.Y + 4, box.Width, Red, 1); }
		int ty = box.Y + (redDoubleTop ? 14 : 12);
		Rectangle tag = Hearth.Tag(b, new Vector2(box.X + 16, ty), stamp, stampFill, stampInk, 0.6f);
		if (meta.Length > 0) Hearth.Ink(b, meta, new Vector2(tag.Right + 10, ty + 3), InkSoft, 0.68f);
		ty += tagH + 6;
		DrawLines(b, titles, box.X + 16, ty, Ink, titleScale, bold: true);
		DrawLines(b, bodies, box.X + 16, ty + titleH + (titleH > 0 && bodyH > 0 ? 4 : 0), Ink);
		return box.Bottom;
	}

	private int DrawMarket(SpriteBatch b, WeeklyNews n, int x, int y, int w)
	{
		y = Column(b, Tr.Get("news.market", "本周行情"), x, y, w);
		if (n.Prices.Count == 0) return Paragraph(b, Tr.Get("news.noMarket", "这周没有登行情。"), x, y, w, InkSoft);
		y = DrawLines(b, _marketNoteLines, x, y, InkSoft, 0.66f);
		string hotLabel = Tr.Get("market.tag.hot", "热门");
		for (int i = 0; i < n.Prices.Count; i++)
		{
			WeeklyMarketLine line = n.Prices[i];
			Rectangle row = new Rectangle(x, y, w, 46), icon = new Rectangle(row.X, row.Y + 5, 36, 36);
			try { if (ItemRegistry.GetData(line.ItemId) is { } data) b.Draw(data.GetTexture(), icon, data.GetSourceRect(), Color.White); } catch { }
			int textY = row.Y + 12;
			string change = i < _marketChangeTexts.Count ? _marketChangeTexts[i] : "";
			Color tone = line.WeekChange > 0.05f ? Up : line.WeekChange < -0.05f ? Down : InkSoft;
			float changeW = Math.Max(Hearth.Width(change, 0.7f), Hearth.Width("+00.0%", 0.7f));
			Hearth.Ink(b, change, new Vector2(row.Right - Hearth.Width(change, 0.7f), textY + 1), tone, 0.7f);
			string price = i < _marketPriceTexts.Count ? _marketPriceTexts[i] : "";
			float priceX = row.Right - changeW - 14 - Hearth.Width(price, 0.82f);
			Hearth.InkBold(b, price, new Vector2(priceX, textY), Ink, 0.82f);
			int nameX = icon.Right + 10;
			string name = Hearth.Truncate(line.Name, priceX - 24 - nameX - (line.Hot ? Hearth.TagWidth(hotLabel, 0.56f) + 8 : 0), 0.8f);
			Hearth.InkBold(b, name, new Vector2(nameX, textY), Ink, 0.8f);
			float after = nameX + Hearth.Width(name, 0.8f) + 8;
			if (line.Hot) after = Hearth.Tag(b, new Vector2(after, textY + 1), hotLabel, UpSoft, Up, 0.56f).Right + 8;
			Leader(b, (int)after, (int)priceX - 8, textY + (int)(Hearth.LineHeight(0.8f) * 0.7f));
			y = row.Bottom;
		}
		return y + 4;
	}

	private int DrawCommissions(SpriteBatch b, WeeklyNews n, int x, int y, int w)
	{
		y = Column(b, Tr.Get("news.commissions", "新委托"), x, y, w);
		if (n.Jobs.Count == 0) return Paragraph(b, Tr.Get("news.noCommissions", "出刊时委托板上没有等人接的委托。"), x, y, w, InkSoft);
		for (int k = 0; k < n.Jobs.Count; k++)
		{
			WeeklyCommissionLine c = n.Jobs[k];
			if (k > 0) { Hearth.HLine(b, x, y, w, Rule, 1); y += 10; }
			Rectangle face = new Rectangle(x, y + 2, 52, 52);
			Mugshot(b, face, c.Poster);
			int tx = face.Right + 14, tw = w - (tx - x);
			string who = c.PosterName.Length > 0 ? c.PosterName : Ctx.Display(c.Poster);
			string headline = c.Headline.Length > 0 ? Hearth.Truncate(c.Headline, tw, 0.78f) : "";
			float hw = headline.Length > 0 ? Hearth.Width(headline, 0.78f) + 8 : 0;
			if (headline.Length > 0) Hearth.InkBold(b, headline, new Vector2(tx, y), Red, 0.78f);
			if (tw - hw > 36) Hearth.Ink(b, Hearth.Truncate(who, tw - hw, 0.74f), new Vector2(tx + hw, y + 1), InkSoft, 0.74f);
			int ty = y + Hearth.LineHeight(0.78f) + 2;
			if (k < _jobTaskLines.Count)
			{
				for (int j = 0; j < _jobTaskLines[k].Count; j++) { Hearth.Ink(b, _jobTaskLines[k][j], new Vector2(tx, ty), Ink, 0.72f); ty += Hearth.LineHeight(0.72f); }
			}
			if (k < _jobDueTexts.Count) Hearth.Ink(b, _jobDueTexts[k], new Vector2(tx, ty + 2), _jobDueColors[k], 0.68f);
			y = Math.Max(face.Bottom, ty + 2 + Hearth.LineHeight(0.68f)) + 12;
		}
		return DrawLines(b, _commissionsNoteLines, x, y + 4, InkSoft, 0.66f);
	}

	private void DrawNav(SpriteBatch b, Rectangle r, Hits hits)
	{
		Hearth.HLine(b, r.X + 32, r.Y, r.Width - 64, Ink, 1);
		bool hasPrev = _index + 1 < _editions.Count, hasNext = _index > 0;
		Rectangle prev = new Rectangle(r.X + 28, r.Y + 8, 150, 42), next = new Rectangle(r.Right - 178, r.Y + 8, 150, 42);
		NavLink(b, prev, Tr.Get("news.prev", "‹ 上一期"), hasPrev, false);
		NavLink(b, next, Tr.Get("news.next", "下一期 ›"), hasNext, true);
		if (hasPrev) hits.Add(prev, _onPrev);
		if (hasNext) hits.Add(next, _onNext);
		Hearth.InkMiddle(b, _cachePage, r, InkSoft, 0.72f);
	}

	private static void NavLink(SpriteBatch b, Rectangle r, string label, bool enabled, bool right)
	{
		bool hover = enabled && Hearth.Hover(r);
		if (hover) Hearth.FillRounded(b, r, PaperDeep, 8);
		Color c = enabled ? hover ? Red : Ink : Rule;
		Hearth.InkBold(b, label, new Vector2(right ? r.Right - 12 - Hearth.Width(label, 0.82f) : r.X + 12, r.Center.Y - Hearth.LineHeight(0.82f) / 2), c, 0.82f);
	}

	/// <summary>0.3s 1px 精度纸张折角翻页动画：零分配，底层露出下一页纸面与模拟排版线，上层折回背面渐变、纸边线与折痕阴影。</summary>
	private void DrawPageTurn(SpriteBatch b, Rectangle area)
	{
		float t = 1f - (_turnTimer / TurnDuration);
		float k = MathF.Sin(MathF.PI * Math.Clamp(t * 0.85f + 0.15f, 0.1f, 0.95f));
		int maxW = Math.Max(20, Math.Min(area.Width - 24, (int)(area.Width * 0.34f)));
		int maxH = Math.Max(20, Math.Min((area.Height - 24) / 2, 200));
		int foldW = Math.Clamp((int)(area.Width * 0.26f * k), 14, maxW);
		int foldH = Math.Clamp((int)(area.Height * 0.30f * k), 14, maxH);
		bool rightCorner = _turnDir > 0;
		int cornerX = rightCorner ? area.Right : area.X;
		int cornerY = area.Bottom;
		Hearth.BeginClip(b, area);

		for (int dy = 0; dy < foldH; dy++)
		{
			int y = cornerY - foldH + dy;
			float vp = foldH - 0.5f - dy;
			int uCrease = Math.Clamp((int)MathF.Round(foldW * (1f - vp / foldH)), 1, foldW);
			Hearth.Fill(b, new Rectangle(rightCorner ? cornerX - uCrease : cornerX, y, uCrease, 1), Paper);
			int sw = Math.Min(4, uCrease);
			if (sw > 0)
			{
				Hearth.Fill(b, new Rectangle(rightCorner ? cornerX - uCrease : cornerX + uCrease - sw, y, sw, 1), Color.Black * 0.14f);
			}
		}

		for (int line = 0; line < 4; line++)
		{
			int vLine = 16 + line * 28;
			if (vLine + 2 >= foldH) break;
			int uCrease = (int)(foldW * (1f - (vLine + 1f) / foldH));
			int maxSpan = (int)(foldW * (line == 3 ? 0.48f : line == 1 ? 0.62f : 0.74f));
			int span = Math.Min(uCrease - 12, maxSpan);
			if (span > 12)
			{
				int lx = rightCorner ? cornerX - 8 - span : cornerX + 8;
				Hearth.Fill(b, new Rectangle(lx, cornerY - vLine - 2, span, 2), Rule * 0.45f);
			}
		}

		float fw = foldW, fh = foldH, denom = fw * fw + fh * fh;
		float uTip = 2f * fw * fh * fh / denom, vTip = 2f * fw * fw * fh / denom;
		float tipDist = fw * uTip + fh * vTip - fw * fh;
		int maxV = Math.Clamp((int)MathF.Ceiling(Math.Max(fh, vTip)), 1, area.Height - 2);
		float slopeAC = vTip > 0.5f ? (uTip - fw) / vTip : 0f;
		float slopeBC = MathF.Abs(vTip - fh) > 0.5f ? uTip / (vTip - fh) : 0f;
		Color edgeInk = InkSoft * 0.65f;

		for (int v = 0; v < maxV; v++)
		{
			int y = cornerY - 1 - v;
			if (y < area.Y) break;
			float vp = v + 0.5f;
			float uLo, uHi;
			bool loIsCrease;
			if (vp <= Math.Min(fh, vTip))
			{
				uLo = fw * (1f - vp / fh);
				uHi = fw + slopeAC * vp;
				loIsCrease = true;
			}
			else if (vTip > fh)
			{
				uLo = slopeBC * (vp - fh);
				uHi = fw + slopeAC * vp;
				loIsCrease = false;
			}
			else
			{
				uLo = fw * (1f - vp / fh);
				uHi = slopeBC * (vp - fh);
				loIsCrease = true;
			}
			int xLo = (int)MathF.Round(uLo), xHi = (int)MathF.Round(uHi);
			int wSpan = Math.Max(1, xHi - xLo);
			float uMid = 0.5f * (uLo + uHi);
			float grad = tipDist > 1f ? Math.Clamp((fw * uMid + fh * vp - fw * fh) / tipDist, 0f, 1f) : 0.5f;
			Hearth.Fill(b, new Rectangle(rightCorner ? cornerX - xHi : cornerX + xLo, y, wSpan, 1), Color.Lerp(PaperDeep, Rule, grad * 0.85f));

			if (!loIsCrease)
			{
				int edgeA = Math.Min(wSpan, Math.Max(1, (int)MathF.Ceiling(MathF.Abs(slopeBC))));
				Hearth.Fill(b, new Rectangle(rightCorner ? cornerX - xLo - edgeA : cornerX + xLo, y, edgeA, 1), edgeInk);
			}
			float slopeHi = (vp <= Math.Min(fh, vTip) || vTip > fh) ? slopeAC : slopeBC;
			int edgeB = Math.Min(wSpan, Math.Max(1, (int)MathF.Ceiling(MathF.Abs(slopeHi))));
			Hearth.Fill(b, new Rectangle(rightCorner ? cornerX - xHi : cornerX + xHi - edgeB, y, edgeB, 1), edgeInk);
		}

		int creaseThick = Math.Max(2, (int)MathF.Ceiling(fw / Math.Max(1f, fh)) + 1);
		for (int dy = 0; dy < foldH; dy++)
		{
			int y = cornerY - foldH + dy;
			float vp = foldH - 0.5f - dy;
			int uCrease = (int)MathF.Round(fw * (1f - vp / fh));
			int cx = rightCorner ? cornerX - uCrease - creaseThick / 2 : cornerX + uCrease - creaseThick / 2;
			Hearth.Fill(b, new Rectangle(cx, y, creaseThick, 1), InkSoft);
		}
		Hearth.EndClip(b);
	}

	private void DrawDeskDrawer(SpriteBatch b, Rectangle host, Hits hits)
	{
		Hearth.Fill(b, host, Color.Black * 0.28f);
		hits.Add(host, _onCloseDesk);
		int w = Math.Min(740, Math.Max(320, host.Width - 40)), h = Math.Min(500, Math.Max(300, host.Height - 24));
		Rectangle card = new Rectangle(host.Center.X - w / 2, host.Center.Y - h / 2, w, h);
		hits.Add(card, _onNoop);
		Hearth.CastShadow(b, card, 10, 5);
		Frame(b, card, Paper, Ink, 2);

		const int pad = 20;
		Rectangle closeBtn = new Rectangle(card.Right - pad - 68, card.Y + 12, 68, 32);
		Hearth.Bordered(b, closeBtn, Hearth.Hover(closeBtn) ? PaperDeep : Paper, InkSoft, 6, 2);
		Hearth.InkMiddle(b, Tr.Get("news.desk.close", "关闭"), closeBtn, Ink, 0.7f);
		hits.Add(closeBtn, _onCloseDesk);

		int tx = card.X + pad, tabY = card.Y + 12, maxTabW = closeBtn.X - tx - 10;
		for (int i = 0; i < 3; i++)
		{
			string label = i == 0 ? Tr.Get("news.desk.tabAd", "头版广告 (400g)") : i == 1 ? Tr.Get("news.desk.tabSub", "农场投稿 (免费)") : Tr.Get("news.desk.tabQueue", "本期队列");
			int tw = Math.Min((int)Hearth.Width(label, 0.72f) + 22, Math.Max(90, maxTabW / 3 - 6));
			Rectangle tab = new Rectangle(tx, tabY, tw, 34);
			bool sel = _deskTab == i;
			Hearth.Bordered(b, tab, sel ? Ink : Hearth.Hover(tab) ? PaperDeep : Paper, sel ? Ink : Rule, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(label, tw - 10, 0.72f), tab, sel ? Paper : Ink, 0.72f);
			hits.Add(tab, _onDeskTabs[i]);
			tx = tab.Right + 8;
		}
		Hearth.HLine(b, card.X + pad, tabY + 42, card.Width - pad * 2, Ink, 2);

		Rectangle content = new Rectangle(card.X + pad, tabY + 52, card.Width - pad * 2, card.Bottom - (tabY + 52) - 16);
		if (_deskTab == 2) { DrawDeskQueueTab(b, content); return; }
		DrawDeskFormTab(b, content, hits, isAd: _deskTab == 0);
	}

	private void DrawDeskFormTab(SpriteBatch b, Rectangle r, Hits hits, bool isAd)
	{
		if (!isAd && _presets.Count == 0) EnsurePresets();
		int btnW = isAd ? 200 : 170;
		Rectangle submit = new Rectangle(r.Right - btnW, r.Bottom - 46, btnW, 44);
		Rectangle formView = new Rectangle(r.X, r.Y, r.Width, Math.Max(80, submit.Y - 8 - r.Y));
		bool compact = r.Height < 360;
		int lhLabel = Hearth.LineHeight(0.7f);
		int choiceH = compact ? 32 : 38;
		int choiceStep = compact ? 38 : 48;
		int presetH = compact ? 32 : 36;
		int presetStep = compact ? 38 : 46;
		int headlineH = compact ? 42 : 46;
		int fieldGap = compact ? 4 : 8;

		bool pending = isAd ? News?.DeskData?.PendingAd != null : News?.DeskData?.PendingSubmission != null;
		int pendingH = pending ? lhLabel + (compact ? 12 : 16) : 0;
		int topUsed = pendingH + (isAd ? choiceStep : presetStep) + (lhLabel + 4 + headlineH + fieldGap) + (lhLabel + 4);
		int availBody = formView.Height - topUsed - 4;
		int bodyH = compact ? Math.Max(48, Math.Min(88, availBody)) : Math.Max(68, availBody);
		bool needScroll = topUsed + bodyH + 4 > formView.Height;
		if (!needScroll) _deskScroll.Reset();
		int formW = needScroll ? Math.Max(120, formView.Width - 14) : formView.Width;

		Hearth.BeginClip(b, formView);
		int y = formView.Y - _deskScroll.Offset;
		if (pending)
		{
			string notice = isAd ? Tr.Get("news.desk.adPendingNotice", "本期头版广告已预订，等待周日出刊。") : Tr.Get("news.desk.subPendingNotice", "本期农场投稿已收到，等待周日出刊。");
			Hearth.Tag(b, new Vector2(formView.X, y), notice, UpSoft, Red, 0.7f);
			y += pendingH;
		}
		if (isAd)
		{
			int halfW = (formW - 10) / 2;
			DrawChoiceBtn(b, new Rectangle(formView.X, y, halfW, choiceH), Tr.Get("news.desk.kindMart", "农夫小超市大促 (+20% 客流 3天)"), _adKind == "mart", hits, _onPickMart, formView);
			DrawChoiceBtn(b, new Rectangle(formView.X + halfW + 10, y, formW - halfW - 10, choiceH), Tr.Get("news.desk.kindFarm", "农场直供精品预告"), _adKind != "mart", hits, _onPickFarm, formView);
			y += choiceStep;
		}
		else
		{
			const int gap = 8;
			int pw = (formW - gap * 2) / 3;
			for (int i = 0; i < 3 && i < _presetLabels.Count; i++)
			{
				Rectangle pb = new Rectangle(formView.X + i * (pw + gap), y, i == 2 ? formView.X + formW - (formView.X + i * (pw + gap)) : pw, presetH);
				Hearth.Bordered(b, pb, Hearth.Hover(pb, formView) ? Hearth.AmberPale : PaperDeep, Rule, 8, 2);
				Hearth.InkMiddle(b, Hearth.Truncate(_presetLabels[i], pb.Width - 10, 0.65f), pb, Ink, 0.65f);
				hits.Add(pb, _onPickPresets[i], formView);
			}
			y += presetStep;
		}
		y = DrawFieldBox(b, formView.X, y, formW, headlineH, fieldGap, isAd ? Tr.Get("news.desk.adHeadlineLabel", "广告标题") : Tr.Get("news.desk.subTitleLabel", "短讯标题"), isAd ? _adHeadline : _subTitle, hits, isAd ? _onFocusAdHead : _onFocusSubTitle, formView);
		y = DrawFieldBox(b, formView.X, y, formW, bodyH, 4, isAd ? Tr.Get("news.desk.adBodyLabel", "广告正文") : Tr.Get("news.desk.subBodyLabel", "短讯正文（限 80 字）"), isAd ? _adBody : _subBody, hits, isAd ? _onFocusAdBody : _onFocusSubBody, formView);
		Hearth.EndClip(b);
		if (needScroll) _deskScroll.Finish(b, formView, y, 4);

		Hearth.PressPlate(b, submit, isAd ? Tr.Get("news.desk.buyAdBtn", "付 400g 登广告") : Tr.Get("news.desk.submitBtn", "免费投稿"), primary: true, hover: Hearth.Hover(submit), disabled: pending, scale: 0.8f);
		if (!pending) hits.Add(submit, isAd ? _onBuyAd : _onSubmitNews);
	}

	private static void DrawChoiceBtn(SpriteBatch b, Rectangle r, string text, bool sel, Hits hits, Action onClick, Rectangle clip)
	{
		Hearth.Bordered(b, r, sel ? Hearth.AmberPale : Hearth.Hover(r, clip) ? PaperDeep : Paper, sel ? Hearth.Amber : Rule, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(text, r.Width - 12, 0.68f), r, sel ? Ink : InkSoft, 0.68f);
		hits.Add(r, onClick, clip);
	}

	private static int DrawFieldBox(SpriteBatch b, int x, int y, int w, int h, int gap, string label, TextArea area, Hits hits, Action onFocus, Rectangle clip)
	{
		Hearth.Ink(b, label, new Vector2(x, y), InkSoft, 0.7f);
		Rectangle box = new Rectangle(x, y + Hearth.LineHeight(0.7f) + 4, w, h);
		area.Bounds = box;
		if (box.Bottom > clip.Y && box.Y < clip.Bottom)
		{
			if (area.SingleLine)
			{
				Hearth.Field(b, box, area.Selected && !area.Locked);
				Rectangle inner = new Rectangle(box.X + 14, box.Y + 4, Math.Max(20, box.Width - 28), Math.Max(16, box.Height - 8));
				bool empty = area.Text.Length == 0;
				string shown = empty ? area.Placeholder : area.Text;
				int lineH = Hearth.LineHeight();
				float textW = Hearth.Width(shown);
				float textH = Hearth.Measure(shown).Y;
				int textY = box.Center.Y - (int)(textH > 0f ? textH : lineH) / 2 + 2;
				int textX = !empty && area.Selected && textW > inner.Width ? inner.Right - (int)textW - 4 : inner.X;
				Hearth.BeginClip(b, Rectangle.Intersect(inner, clip));
				if (!string.IsNullOrEmpty(shown))
				{
					Hearth.Ink(b, shown, new Vector2(textX, textY), empty ? Hearth.QuillPale : area.Locked ? Hearth.QuillSoft : Hearth.Quill);
				}
				if (area.Selected && !area.Locked && DateTime.UtcNow.Millisecond < 600)
				{
					int caretX = empty ? inner.X : Math.Min(inner.Right - 2, textX + (int)textW + 1);
					Hearth.Fill(b, new Rectangle(caretX, textY + 3, 2, Math.Max(12, lineH - 6)), Hearth.Quill);
				}
				Hearth.EndClip(b);
			}
			else
			{
				Hearth.BeginClip(b, box);
				area.Draw(b);
				Hearth.EndClip(b);
			}
		}
		hits.Add(box, onFocus, clip);
		return box.Bottom + gap;
	}

	private void DrawDeskQueueTab(SpriteBatch b, Rectangle r)
	{
		EnsureQueueCache(r.Width - 16);
		if (_queueItems.Count == 0) { Hearth.InkMiddle(b, Tr.Get("news.desk.queueEmpty", "下期周报队列目前为空，快去预订广告或投稿吧！"), r, InkSoft, 0.8f); return; }
		Hearth.BeginClip(b, r);
		int y = r.Y + 4 - _deskScroll.Offset, w = r.Width - 14;
		for (int i = 0; i < _queueItems.Count; i++)
		{
			(string tag, Color fill, Color ink, string title, List<string> lines, string meta) = _queueItems[i];
			int bh = 28 + Hearth.LineHeight(0.6f) + (title.Length > 0 ? Hearth.LineHeight(0.82f) + 4 : 0) + lines.Count * Hearth.LineHeight(0.75f) + 12;
			Rectangle box = new Rectangle(r.X, y, w, bh);
			if (box.Bottom >= r.Y && box.Y <= r.Bottom)
			{
				Frame(b, box, PaperDeep, Rule, 1);
				Rectangle tagR = Hearth.Tag(b, new Vector2(box.X + 12, box.Y + 10), tag, fill, ink, 0.6f);
				if (meta.Length > 0) Hearth.Ink(b, meta, new Vector2(tagR.Right + 10, box.Y + 13), InkSoft, 0.65f);
				int ty = tagR.Bottom + 6;
				if (title.Length > 0) { Hearth.InkBold(b, Hearth.Truncate(title, w - 24, 0.82f), new Vector2(box.X + 12, ty), Ink, 0.82f); ty += Hearth.LineHeight(0.82f) + 4; }
				DrawLines(b, lines, box.X + 12, ty, InkSoft, 0.75f);
			}
			y = box.Bottom + 10;
		}
		Hearth.EndClip(b);
		_deskScroll.Finish(b, r, y, 8);
	}

	private void EnsureQueueCache(int wrapW)
	{
		int ver = News?.Version ?? 0;
		if (_deskCacheVersion == ver && _deskCacheW == wrapW) return;
		_deskCacheVersion = ver; _deskCacheW = wrapW;
		_queueItems.Clear();
		if (News?.DeskData is not { } desk) return;
		int innerW = Math.Max(120, wrapW - 24);
		if (desk.PendingAd != null)
		{
			string k = desk.PendingAd.Kind == "mart" ? Tr.Get("news.desk.queueMart", "小超市大促") : Tr.Get("news.desk.queueFarm", "农场预告");
			_queueItems.Add((Tr.Get("news.frontAd.stamp", "头版广告"), Red, Paper, ShellText.Clean(desk.PendingAd.Headline), Hearth.WrapLines(ShellText.Clean(desk.PendingAd.Body), innerW, 0.75f), k + " · " + Tr.Get("news.desk.paidGold", "已付 {{gold}}g", ("gold", desk.PendingAd.PaidGold))));
		}
		if (desk.PendingSubmission != null)
			_queueItems.Add((Tr.Get("news.submission.stamp", "农场来稿"), Paper, Ink, ShellText.Clean(desk.PendingSubmission.Title), Hearth.WrapLines(ShellText.Clean(desk.PendingSubmission.Body), innerW, 0.75f), ShellText.Clean(desk.PendingSubmission.Author)));
		for (int i = 0; i < desk.PendingStatements.Count; i++)
		{
			WeeklyStatement st = desk.PendingStatements[i];
			_queueItems.Add((Tr.Get("news.statement.stamp", "澄清启事"), UpSoft, Red, ShellText.Clean(st.Title), Hearth.WrapLines(ShellText.Clean(st.Body), innerW, 0.75f), Tr.Get("news.desk.paidGold", "已付 {{gold}}g", ("gold", st.PaidGold))));
		}
		if (desk.PendingInterview != null)
		{
			WeeklyInterview iv = desk.PendingInterview;
			_queueItems.Add((Tr.Get("news.interview.title", "周六街头专访"), Hearth.AmberPale, Hearth.Amber, ShellText.Clean(iv.ReporterName), Hearth.WrapLines(ShellText.Clean(iv.Question) + "\n「" + ShellText.Clean(iv.Quote) + "」", innerW, 0.75f), ""));
		}
	}

	private void DrawToast(SpriteBatch b, Rectangle area)
	{
		if (_toastTimer <= 0f || _toast.Length == 0) return;
		int maxW = Math.Min(560, area.Width - 64);
		if (_toastWrapW != maxW) { _toastWrapW = maxW; Rewrap(_toastLines, _toast, maxW - 36, 0.76f); }
		int lh = Hearth.LineHeight(0.76f);
		float maxLineW = 0f;
		for (int i = 0; i < _toastLines.Count; i++) maxLineW = Math.Max(maxLineW, Hearth.Width(_toastLines[i], 0.76f));
		int boxW = Math.Max(180, (int)maxLineW + 36), boxH = 16 + _toastLines.Count * lh;
		Rectangle box = new Rectangle(area.Center.X - boxW / 2, area.Bottom - 68 - boxH, boxW, boxH);
		Hearth.CastShadow(b, box, 10, 3);
		Hearth.Bordered(b, box, _toastError ? UpSoft : Hearth.LeafPale, _toastError ? Red : Hearth.LeafDeep, 10, 2);
		int ty = box.Y + 8;
		for (int i = 0; i < _toastLines.Count; i++)
		{
			Hearth.Ink(b, _toastLines[i], new Vector2(box.Center.X - Hearth.Width(_toastLines[i], 0.76f) / 2, ty), _toastError ? Red : Hearth.LeafDeep, 0.76f);
			ty += lh;
		}
	}

	private static void Frame(SpriteBatch b, Rectangle r, Color fill, Color border, int thickness)
	{
		Hearth.Fill(b, r, fill);
		Hearth.HLine(b, r.X, r.Y, r.Width, border, thickness);
		Hearth.HLine(b, r.X, r.Bottom - thickness, r.Width, border, thickness);
		Hearth.VLine(b, r.X, r.Y, r.Height, border, thickness);
		Hearth.VLine(b, r.Right - thickness, r.Y, r.Height, border, thickness);
	}

	private static void DrawCornerBrackets(SpriteBatch b, Rectangle r, Color c)
	{
		Hearth.Fill(b, new Rectangle(r.X + 4, r.Y + 4, 8, 2), c); Hearth.Fill(b, new Rectangle(r.X + 4, r.Y + 4, 2, 8), c);
		Hearth.Fill(b, new Rectangle(r.Right - 12, r.Y + 4, 8, 2), c); Hearth.Fill(b, new Rectangle(r.Right - 6, r.Y + 4, 2, 8), c);
		Hearth.Fill(b, new Rectangle(r.X + 4, r.Bottom - 6, 8, 2), c); Hearth.Fill(b, new Rectangle(r.X + 4, r.Bottom - 12, 2, 8), c);
		Hearth.Fill(b, new Rectangle(r.Right - 12, r.Bottom - 6, 8, 2), c); Hearth.Fill(b, new Rectangle(r.Right - 6, r.Bottom - 12, 2, 8), c);
	}

	private static int Column(SpriteBatch b, string title, int x, int y, int w)
	{
		int lh = Hearth.LineHeight(0.95f), ly = y + lh + 6;
		Hearth.Fill(b, new Rectangle(x, y + lh / 2 - 5, 10, 10), Red);
		Hearth.InkBold(b, title, new Vector2(x + 18, y), Ink, 0.95f);
		Hearth.HLine(b, x, ly, w, Ink, 2);
		return ly + 14;
	}

	private static int DrawLines(SpriteBatch b, List<string> lines, int x, int y, Color color, float scale = BodyScale, bool bold = false)
	{
		int lh = Hearth.LineHeight(scale);
		for (int i = 0; i < lines.Count; i++)
		{
			if (bold) Hearth.InkBold(b, lines[i], new Vector2(x, y), color, scale);
			else Hearth.Ink(b, lines[i], new Vector2(x, y), color, scale);
			y += lh;
		}
		return y + 6;
	}

	private static int Paragraph(SpriteBatch b, string text, int x, int y, int w, Color color, float scale = BodyScale, bool bold = false) =>
		DrawLines(b, Hearth.WrapLines(text, w, scale), x, y, color, scale, bold);

	private static void Ornament(SpriteBatch b, int cx, int y)
	{
		Hearth.HLine(b, cx - 54, y + 4, 44, Rule, 1);
		Hearth.HLine(b, cx + 10, y + 4, 44, Rule, 1);
		for (int i = 0; i < 4; i++)
		{
			Hearth.Fill(b, new Rectangle(cx - i, y + i, i * 2 + 1, 1), Rule);
			Hearth.Fill(b, new Rectangle(cx - i, y + 8 - i, i * 2 + 1, 1), Rule);
		}
	}

	private static void Leader(SpriteBatch b, int from, int to, int y)
	{
		for (int x = from + 2; x + 2 <= to; x += 7) Hearth.Fill(b, new Rectangle(x, y, 2, 2), Rule);
	}

	private void Mugshot(SpriteBatch b, Rectangle r, string npcName)
	{
		Frame(b, r, PaperDeep, Rule, 1);
		NPC? npc = ShellText.Npc(npcName);
		if (npc?.Sprite?.Texture is Texture2D tex && !tex.IsDisposed)
		{
			Rectangle src = npc.getMugShotSourceRect();
			float k = Math.Min((r.Width - 8f) / src.Width, (r.Height - 8f) / src.Height);
			int w = (int)(src.Width * k), h = (int)(src.Height * k);
			b.Draw(tex, new Rectangle(r.Center.X - w / 2, r.Bottom - 4 - h, w, h), src, Color.White);
			return;
		}
		string shown = Ctx.Display(npcName);
		Hearth.InkMiddle(b, shown.Length > 0 ? shown.Substring(0, 1) : "?", r, InkSoft, 0.9f);
	}
}
