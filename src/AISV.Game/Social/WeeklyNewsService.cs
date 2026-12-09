using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.News;
using AISV.Core.Persona;
using AISV.Core.Social.Gossip;
using AISV.Core.Storage;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Core.World.Commissions;
using AISV.Core.World.Market;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Store;
using AISV.Game.World;
using StardewModdingAPI;
using StardewValley;
using StardewValley.TokenizableStrings;

namespace AISV.Game.Social;

/// <summary>
/// 《鹈鹕镇周报》：每月 7、14、21、28 日晚上出刊。行情和委托栏当晚抄下；新闻栏等晚上的八卦整理完再让 AI 写，
/// 出刊前按句子做事实校验。第二天早上把摘要寄到信箱，全文在"世界 → 周报"。只在主机上。
/// </summary>
public sealed class WeeklyNewsService
{
	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly SocialSystem _social;

	private readonly MarketService _market;

	private readonly CommissionService _commissions;

	private readonly ILog _log;

	private (GameDate Day, WeeklyColumns Columns)? _pending;

	public WeeklyNewsService(Func<ModConfig> config, Func<DocumentStore?> store, SocialSystem social, MarketService market, CommissionService commissions, ILog log, Func<string, bool>? npcEnabled = null)
	{
		_config = config;
		_store = store;
		_social = social;
		_market = market;
		_commissions = commissions;
		_log = log;
		NpcEnabled = npcEnabled;
		_social.NightSettled += OnNightSettled;
	}

	public Func<string, bool>? NpcEnabled { get; set; }

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	/// <summary>第几期 → 这期"山谷之外"的标题和正文（不登时为空）。</summary>
	public Func<int, (string Title, string Text)?>? Beyond { get; set; }

	/// <summary>"本周钱事"的几句。</summary>
	public Func<IReadOnlyList<string>>? Money { get; set; }

	/// <summary>界面上显不显示"山谷之外"（关掉推广后旧报纸里的也不显示）。</summary>
	public Func<bool>? ShowBeyond { get; set; }

	/// <summary>出刊总天数 → 当周精选头版实拍图（纹理键、图注、摄影师署名；无图时为空）。</summary>
	public Func<int, (string Key, string Caption, string Credit)?>? LeadPhotoProvider { get; set; }

	public int Version { get; private set; }

	public NetSync? Net { get; set; }

	/// <summary>调试命令触发周六采访的回调。</summary>
	public Func<string>? TriggerDebugInterview { get; set; }

	public bool Enabled
	{
		get
		{
			ModConfig c = _config();
			return c.ModOn && c.GazetteOn;
		}
	}

	private List<WeeklyNews>? Book => _store()?.Get(WeeklyNewsBook.Path, WeeklyNewsBook.Doc);

	public WeeklyNewsDeskData? DeskData
	{
		get
		{
			DocumentStore? store = _store();
			if (store == null)
			{
				return null;
			}
			WeeklyNewsDeskData data = store.Get(WeeklyNewsDesk.Path, WeeklyNewsDesk.Doc);
			WeeklyNewsDesk.Tidy(data);
			return data;
		}
	}

	public bool HasActiveMartAdBoost => Enabled && DeskData is { } d && GameState.Today.TotalDays <= d.MartAdBoostUntilDay;

	public void Touch() => Version++;

	public void WireNet(NetSync net)
	{
		Net = net;
		net.On<NetOps.NewsAdRequest>(NetOps.NewsAd, (_, req) => Context.IsMainPlayer ? HandleRemoteAd(req) : null);
		net.On<NetOps.NewsSubmitRequest>(NetOps.NewsSubmit, (_, req) => Context.IsMainPlayer ? HandleRemoteSubmission(req) : null);
		net.Synced += Touch;
	}

	public IReadOnlyList<WeeklyNews> Editions()
	{
		List<WeeklyNews> list = WeeklyNewsRules.Newest(Book ?? new List<WeeklyNews>());
		foreach (WeeklyNews n in list)
		{
			WeeklyNewsRules.Tidy(n);
		}
		return list;
	}

	public WeeklyNews? Latest => Editions().FirstOrDefault();

	public void OnSaveLoaded() => _pending = null;

	public void OnReturnedToTitle() => _pending = null;

	/// <summary>天黑：今天出刊就把行情和委托抄下来；没开 AI 或八卦时直接出刊，避免付费专栏和采访滞留。</summary>
	public void OnDayEnding()
	{
		_pending = null;
		ModConfig c = _config();
		if (!Enabled || !Context.IsMainPlayer || _store() == null || !WeeklyNewsRules.IsIssueDay(Game1.dayOfMonth))
		{
			return;
		}
		WeeklyColumns columns = CaptureColumns();
		if (!c.AiOn || !c.RumorsOn)
		{
			Publish(null, "", columns, GameState.Today, new List<GossipEntry>());
			return;
		}
		_pending = (GameState.Today, columns);
	}

	private void OnNightSettled(GameDate day)
	{
		if (_pending is not { } p || !p.Day.SameDay(day.Day, day.Season, day.Year))
		{
			return;
		}
		_pending = null;
		Write(p.Day, p.Columns);
	}

	/// <summary>让 AI 写新闻栏（没八卦时不问 AI），回来后出刊。</summary>
	private void Write(GameDate day, WeeklyColumns columns)
	{
		List<GossipEntry> entries = _social.Gossip.FeedForAi();
		string facts = WeeklyNewsRules.Facts(entries);
		IAiSender? ai = entries.Count > 0 ? Ai : null;
		string system = WeeklyNewsRules.System(Language?.Invoke() ?? "中文", facts);
		if (ai != null)
		{
			_log.Info("周报：在写镇上新闻……");
		}
		_social.Enqueue("写周报", async ct =>
		{
			List<WeeklyNewsEntry>? articles = null;
			if (ai != null)
			{
				AiResult r = await ai.SendAsync(new ChatRequest(WeeklyNewsRules.RequestName, system, WeeklyNewsRules.User, WeeklyNewsRules.MaxOutputTokens, WeeklyNewsRules.Temperature), ct).ConfigureAwait(false);
				articles = r.Ok ? WeeklyNewsRules.Parse(r.Text) : null;
				if (articles == null)
				{
					_log.Warn("周报：AI 没写出能用的新闻，这期只登行情和委托。");
				}
			}
			return () => Publish(articles, facts, columns, day, entries);
		}, onFailed: () => Publish(null, facts, columns, day, entries));
	}

	private bool Publish(IReadOnlyList<WeeklyNewsEntry>? articles, string facts, WeeklyColumns columns, GameDate day, List<GossipEntry> entries)
	{
		if (Book is not List<WeeklyNews> book)
		{
			return false;
		}
		WeeklyNewsDeskData? desk = DeskData;
		(WeeklyFrontAd? Ad, WeeklySubmission? Submission, List<WeeklyStatement> Statements, WeeklyInterview? Interview) consumed = desk != null
			? WeeklyNewsDesk.ConsumeForIssue(desk, day.TotalDays)
			: (null, null, new List<WeeklyStatement>(), null);
		List<string> farmerNames = new List<string>();
		if (_config().MultiFarmerRpOn)
		{
			IEnumerable<Farmer>? allFarmers = Game1.getAllFarmers();
			if (allFarmers != null)
			{
				foreach (Farmer f in allFarmers)
				{
					if (f != null && !string.IsNullOrWhiteSpace(f.Name) && !farmerNames.Contains(f.Name.Trim(), StringComparer.OrdinalIgnoreCase))
					{
						farmerNames.Add(f.Name.Trim());
					}
				}
			}
		}
		if (Game1.player != null && !string.IsNullOrWhiteSpace(Game1.player.Name) && !farmerNames.Contains(Game1.player.Name.Trim(), StringComparer.OrdinalIgnoreCase))
		{
			farmerNames.Add(Game1.player.Name.Trim());
		}
		string checkFacts = facts + "\n" + string.Join(" ", farmerNames) + " " + (Game1.player?.farmName.Value ?? "");
		List<string> removed = new List<string>();
		IReadOnlyList<string[]> baseNames = KnownNameGroups();
		List<string[]> names = baseNames.ToList();
		foreach (string fn in farmerNames)
		{
			if (WeeklyNewsRules.UsableName(fn))
			{
				names.Add(new[] { fn });
			}
		}
		string playerName = Game1.player?.Name ?? "";
		List<string[]> rumorNames = baseNames.ToList();
		foreach (string fn in farmerNames)
		{
			if (!string.Equals(fn, playerName, StringComparison.OrdinalIgnoreCase) && WeeklyNewsRules.UsableName(fn))
			{
				rumorNames.Add(new[] { fn });
			}
		}
		string[] primaryAliases = new[] { playerName, "农夫" }.Where(WeeklyNewsRules.UsableName).ToArray();
		if (primaryAliases.Length > 0)
		{
			rumorNames.Add(primaryAliases);
		}
		WeeklyNews? issue = WeeklyNewsRules.Publish(
			articles,
			checkFacts,
			names,
			columns,
			day.Day,
			day.Season,
			day.Year,
			null,
			removed,
			WeeklyNewsRules.Rumors(entries, rumorNames),
			consumed.Ad,
			consumed.Submission,
			consumed.Statements,
			consumed.Interview);
		foreach (string s in removed)
		{
			_log.Debug("周报：删掉一句和八卦对不上的：" + s);
		}
		if (issue == null)
		{
			if (desk != null)
			{
				_store()?.MarkDirty(WeeklyNewsDesk.Path);
				_store()?.Commit(new[] { WeeklyNewsDesk.Path });
			}
			_log.Info("周报：这期没有能登的内容，不出刊。");
			return false;
		}
		if (consumed.Submission != null)
		{
			string subNote = Tr.Get(
				"news.submission.gossip",
				"{{author}}在《鹈鹕镇周报》发表了一则短讯《{{title}}》：{{body}}",
				("author", string.IsNullOrWhiteSpace(consumed.Submission.Author) ? (Game1.player?.Name ?? "农夫") : consumed.Submission.Author),
				("title", consumed.Submission.Title),
				("body", consumed.Submission.Body));
			string speaker = PickSafeAdultSpeaker(consumed.Interview?.Reporter);
			if (!string.IsNullOrEmpty(speaker))
			{
				_social.Gossip.AddAuthored(subNote, subNote, speaker, "farm_submission", $"sub_{day.TotalDays}", 5, day);
			}
		}
		if (Beyond?.Invoke(issue.Edition) is { } beyond && beyond.Text.Trim().Length > 0)
		{
			issue.FarTitle = WeeklyNewsRules.CleanForPaper(beyond.Title);
			issue.FarBody = WeeklyNewsRules.CleanForPaper(beyond.Text);
		}
		try
		{
			if (LeadPhotoProvider?.Invoke(day.TotalDays) is { } leadPhoto && !string.IsNullOrWhiteSpace(leadPhoto.Key))
			{
				issue.LeadPhotoKey = leadPhoto.Key.Trim();
				issue.LeadPhotoCaption = WeeklyNewsRules.CleanForPaper(leadPhoto.Caption);
				issue.LeadPhotoCredit = WeeklyNewsRules.CleanForPaper(leadPhoto.Credit);
			}
		}
		catch (Exception ex)
		{
			_log.Warn("周报：头版实拍图读取失败：" + ex.Message);
		}
		issue.Purse = columns.Money.ToList();
		WeeklyNewsRules.Store(book, issue);
		_store()?.MarkDirty(WeeklyNewsBook.Path);
		if (desk != null)
		{
			_store()?.MarkDirty(WeeklyNewsDesk.Path);
		}
		_store()?.Commit(new[] { WeeklyNewsBook.Path, WeeklyNewsDesk.Path });
		Version++;
		_log.Info($"周报第 {issue.Edition} 期出刊：新闻 {issue.Stories.Count} 条、行情 {issue.Prices.Count} 行、委托 {issue.Jobs.Count} 条，事实校验删了 {issue.CutLines} 句。");
		Notices.Queue(Tr.Get("news.generated", "新一期《鹈鹕镇周报》出刊了，去信箱看看吧。"));
		TryDeliverMail();
		return true;
	}

	/// <summary>即时刊出美食家探店号外并投递当日/次日信箱与提示。</summary>
	public bool PublishGourmetExtra(GourmetColumn column)
	{
		if (column == null)
		{
			return false;
		}
		GameDate today = GameState.Today;
		int day = column.Day > 0 ? column.Day : today.Day;
		string season = !string.IsNullOrWhiteSpace(column.Season) ? column.Season : today.Season;
		int year = column.Year > 0 ? column.Year : today.Year;
		return PublishGourmetExtra(column, day, season, year);
	}

	/// <summary>即时刊出美食家探店号外（指定日期），标脏提交并投递信箱与提示。</summary>
	public bool PublishGourmetExtra(GourmetColumn column, int day, string season, int year)
	{
		if (!Enabled || !Context.IsMainPlayer || column == null || Book is not List<WeeklyNews> book)
		{
			return false;
		}
		WeeklyNews issue = WeeklyNewsRules.PublishGourmetExtra(book, column, day, season, year, () => { Version++; });
		_store()?.MarkDirty(WeeklyNewsBook.Path);
		_store()?.Commit(new[] { WeeklyNewsBook.Path });
		DeliverMailForIssue(issue);
		Notices.Queue(Tr.Get("news.gourmet.published", "《鹈鹕镇周报》美食探店特刊出刊了，去信箱或周报看看吧。"));
		_log.Info($"周报第 {issue.Edition} 期美食探店号外出刊：{issue.GourmetColumn?.Title}");
		return true;
	}

	/// <summary>将小超市的美食专栏草稿转为周报专栏并即时出刊号外。</summary>
	public bool PublishGourmetExtra(GourmetColumnRecord record, string season, int day, int year)
	{
		if (record == null)
		{
			return false;
		}
		GourmetColumn column = new GourmetColumn
		{
			Title = record.Title,
			CriticName = record.CriticName,
			ItemName = record.ItemName,
			Group = record.Group,
			Score = record.Score,
			SoldGold = record.SoldGold,
			PlayerQuote = record.PlayerQuote,
			TownBuzz = record.TownBuzz,
			Day = day,
			Season = season,
			Year = year
		};
		return PublishGourmetExtra(column, day, season, year);
	}

	/// <summary>预订下期周报头版广告（400g）。成功返回 null，失败返回提示文本。</summary>
	public string? BuyFrontPageAd(string kind, string headline, string body)
	{
		if (!Enabled)
		{
			return Tr.Get("news.ad.disabled", "《鹈鹕镇周报》未开启。");
		}
		if (!Context.IsMainPlayer && Net?.Linked != true)
		{
			return Net?.LocalOnlyReason ?? Tr.Get("net.noMod", "房主没有装 AI 星露谷，这边的功能只在你自己这里。");
		}
		if (_store() == null || Game1.player == null || DeskData is not { } desk)
		{
			return Tr.Get("news.ad.noSave", "当前不在存档中。");
		}
		if (desk.PendingAd != null)
		{
			return Tr.Get("news.ad.alreadyPending", "本期头版广告位已经有人预订了。");
		}
		string cleanKind = string.Equals(kind, "mart", StringComparison.OrdinalIgnoreCase) ? "mart" : "farm";
		string cleanHeadline = TruncateClean(headline, 40);
		string cleanBody = TruncateClean(body, 120);
		if (cleanHeadline.Length == 0 && cleanBody.Length == 0)
		{
			return Tr.Get("news.ad.empty", "请填写头版广告的标题或内容。");
		}
		if (Game1.player.Money < WeeklyNewsDesk.FrontAdCost)
		{
			return Tr.Get("news.ad.noGold", "金币不足，预订头版广告需要 {{cost}}g。", ("cost", WeeklyNewsDesk.FrontAdCost));
		}
		if (!Context.IsMainPlayer && Net?.Linked == true)
		{
			Game1.player.Money -= WeeklyNewsDesk.FrontAdCost;
			Net.Ask<NetOps.NewsAdRequest, NetOps.NewsRpcReply>(
				NetOps.NewsAd,
				new NetOps.NewsAdRequest(cleanKind, cleanHeadline, cleanBody, Game1.player.Money + WeeklyNewsDesk.FrontAdCost),
				reply =>
				{
					if (reply is not { Ok: true })
					{
						if (Game1.player != null)
						{
							Game1.player.Money += WeeklyNewsDesk.FrontAdCost;
						}
						Notices.ShowNow(reply?.Error ?? Tr.Get("news.net.noHost", "房主未响应，费用已退回。"), Notices.Warning);
					}
					else
					{
						Touch();
					}
				});
			return null;
		}
		Game1.player.Money -= WeeklyNewsDesk.FrontAdCost;
		ApplyFrontPageAd(desk, cleanKind, cleanHeadline, cleanBody, WeeklyNewsDesk.FrontAdCost);
		return null;
	}

	/// <summary>向周报投一篇农场短讯（每期 1 篇，标题与正文均限制在 80 字内）。成功返回 null，失败返回提示文本。</summary>
	public string? SubmitFarmNews(string title, string body)
	{
		if (!Enabled)
		{
			return Tr.Get("news.submit.disabled", "《鹈鹕镇周报》未开启。");
		}
		if (!Context.IsMainPlayer && Net?.Linked != true)
		{
			return Net?.LocalOnlyReason ?? Tr.Get("net.noMod", "房主没有装 AI 星露谷，这边的功能只在你自己这里。");
		}
		if (_store() == null || Game1.player == null || DeskData is not { } desk)
		{
			return Tr.Get("news.submit.noSave", "当前不在存档中。");
		}
		if (desk.PendingSubmission != null)
		{
			return Tr.Get("news.submit.alreadyPending", "本期已经收到一份农场投稿了，等下期再投吧。");
		}
		string cleanTitle = TruncateClean(title, WeeklyNewsDesk.MaxSubmissionChars);
		string cleanBody = TruncateClean(body, WeeklyNewsDesk.MaxSubmissionChars);
		if (cleanTitle.Length == 0 || cleanBody.Length == 0)
		{
			return Tr.Get("news.submit.empty", "投稿的标题和正文不能为空。");
		}
		string author = WeeklyNewsRules.CleanForPaper(Game1.player.Name ?? "农夫");
		if (!Context.IsMainPlayer && Net?.Linked == true)
		{
			Net.Ask<NetOps.NewsSubmitRequest, NetOps.NewsRpcReply>(
				NetOps.NewsSubmit,
				new NetOps.NewsSubmitRequest(cleanTitle, cleanBody, author),
				reply =>
				{
					if (reply is not { Ok: true })
					{
						Notices.ShowNow(reply?.Error ?? Tr.Get("news.net.noHostSubmit", "房主未响应，投稿未送达。"), Notices.Warning);
					}
					else
					{
						Touch();
					}
				});
			return null;
		}
		ApplySubmission(desk, cleanTitle, cleanBody, author);
		return null;
	}

	/// <summary>把一条八卦澄清声明排入下期周报编辑部队列（仅房主）。</summary>
	internal string? QueueStatement(string gossipKey, string title, string body, bool chargeGold = true)
	{
		if (!Context.IsMainPlayer)
		{
			return "仅房主可直接排入澄清声明。";
		}
		if (!Enabled)
		{
			return Tr.Get("news.statement.disabled", "《鹈鹕镇周报》未开启。");
		}
		if (_store() == null || DeskData is not { } desk)
		{
			return Tr.Get("news.statement.noSave", "当前不在存档中。");
		}
		string cleanKey = (gossipKey ?? "").Trim();
		if (cleanKey.Length > 0 && desk.PendingStatements.Any(s => string.Equals(s.GossipKey, cleanKey, StringComparison.OrdinalIgnoreCase)))
		{
			return Tr.Get("gossip.intervene.alreadyStatement", "这条八卦已经向周报递交过澄清声明了。");
		}
		string cleanTitle = TruncateClean(title, 48);
		string cleanBody = TruncateClean(body, 140);
		if (cleanTitle.Length == 0 && cleanBody.Length == 0)
		{
			return Tr.Get("news.statement.empty", "声明内容不能为空。");
		}
		if (chargeGold)
		{
			if (Game1.player == null || Game1.player.Money < WeeklyNewsDesk.StatementCost)
			{
				return Tr.Get("gossip.intervene.noGold", "手头金币不够，刊登澄清声明需要 {{cost}}g。", ("cost", WeeklyNewsDesk.StatementCost));
			}
			Game1.player.Money -= WeeklyNewsDesk.StatementCost;
		}
		desk.PendingStatements.Add(new WeeklyStatement
		{
			GossipKey = cleanKey,
			Title = cleanTitle,
			Body = cleanBody,
			PaidGold = WeeklyNewsDesk.StatementCost,
			QueuedDay = GameState.Today.TotalDays
		});
		_store()?.MarkDirty(WeeklyNewsDesk.Path);
		Version++;
		return null;
	}

	/// <summary>生成 3 条结合当季、农场名、热门作物与小超市状态的快捷投稿模板。</summary>
	public IReadOnlyList<(string Title, string Body)> SuggestedSubmissions()
	{
		string farmRaw = Game1.player?.farmName.Value?.Trim() ?? "";
		string farm = string.IsNullOrEmpty(farmRaw) ? Tr.Get("news.preset.defaultFarm", "星露") : WeeklyNewsRules.CleanForPaper(farmRaw);
		string season = SeasonLabel(Game1.currentSeason ?? "spring");
		IReadOnlyList<string> hots = _market.Enabled ? _market.HotNames() : Array.Empty<string>();
		bool hasMart = MartService.Buildings().Any();

		(string Title, string Body) first = hots.Count > 0
			? (
				TruncateClean(Tr.Get("news.preset.hot.title", "{{farm}}农场供货快讯", ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars),
				TruncateClean(Tr.Get("news.preset.hot.body", "本周行情看涨的{{item}}已在{{farm}}农场备货，欢迎乡邻随时来选购。", ("item", hots[0]), ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars)
			)
			: (
				TruncateClean(Tr.Get("news.preset.harvest.title", "{{farm}}农场{{season}}季近况", ("farm", farm), ("season", season)), WeeklyNewsDesk.MaxSubmissionChars),
				TruncateClean(Tr.Get("news.preset.harvest.body", "{{farm}}农场{{season}}季作物长势喜人，新鲜收成正陆续装箱出货。", ("farm", farm), ("season", season)), WeeklyNewsDesk.MaxSubmissionChars)
			);

		(string Title, string Body) second = hasMart
			? (
				TruncateClean(Tr.Get("news.preset.mart.title", "{{farm}}小超市鲜货上架", ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars),
				TruncateClean(Tr.Get("news.preset.mart.body", "{{farm}}小超市本周补齐了当季货架与特色礼盒，价格公道，欢迎光临！", ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars)
			)
			: (
				TruncateClean(Tr.Get("news.preset.season.title", "{{season}}季农忙手记", ("season", season)), WeeklyNewsDesk.MaxSubmissionChars),
				TruncateClean(Tr.Get("news.preset.season.body", "趁着{{season}}季好光景在{{farm}}农场忙前忙后，欢迎大家常来牧场与田埂边走走。", ("season", season), ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars)
			);

		(string Title, string Body) third = (
			TruncateClean(Tr.Get("news.preset.town.title", "致鹈鹕镇乡邻的问候"), WeeklyNewsDesk.MaxSubmissionChars),
			TruncateClean(Tr.Get("news.preset.town.body", "感谢各位乡邻在委托板与日常里的关照，{{farm}}农场祝大家本周顺心！", ("farm", farm)), WeeklyNewsDesk.MaxSubmissionChars)
		);

		return new[] { first, second, third };
	}

	private NetOps.NewsRpcReply HandleRemoteAd(NetOps.NewsAdRequest req)
	{
		if (!Enabled)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.ad.disabled", "《鹈鹕镇周报》未开启。"));
		}
		if (DeskData is not { } desk)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.ad.noSave", "当前不在存档中。"));
		}
		if (desk.PendingAd != null)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.ad.alreadyPending", "本期头版广告位已经有人预订了。"));
		}
		if (req.PlayerGold < WeeklyNewsDesk.FrontAdCost)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.ad.noGold", "金币不足，预订头版广告需要 {{cost}}g。", ("cost", WeeklyNewsDesk.FrontAdCost)));
		}
		string cleanKind = string.Equals(req.Kind, "mart", StringComparison.OrdinalIgnoreCase) ? "mart" : "farm";
		string cleanHeadline = TruncateClean(req.Headline, 40);
		string cleanBody = TruncateClean(req.Body, 120);
		if (cleanHeadline.Length == 0 && cleanBody.Length == 0)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.ad.empty", "请填写头版广告的标题或内容。"));
		}
		ApplyFrontPageAd(desk, cleanKind, cleanHeadline, cleanBody, WeeklyNewsDesk.FrontAdCost);
		return new NetOps.NewsRpcReply(true);
	}

	private NetOps.NewsRpcReply HandleRemoteSubmission(NetOps.NewsSubmitRequest req)
	{
		if (!Enabled)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.submit.disabled", "《鹈鹕镇周报》未开启。"));
		}
		if (DeskData is not { } desk)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.submit.noSave", "当前不在存档中。"));
		}
		if (desk.PendingSubmission != null)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.submit.alreadyPending", "本期已经收到一份农场投稿了，等下期再投吧。"));
		}
		string cleanTitle = TruncateClean(req.Title, WeeklyNewsDesk.MaxSubmissionChars);
		string cleanBody = TruncateClean(req.Body, WeeklyNewsDesk.MaxSubmissionChars);
		if (cleanTitle.Length == 0 || cleanBody.Length == 0)
		{
			return new NetOps.NewsRpcReply(false, Tr.Get("news.submit.empty", "投稿的标题和正文不能为空。"));
		}
		ApplySubmission(desk, cleanTitle, cleanBody, TruncateClean(string.IsNullOrWhiteSpace(req.Author) ? "农夫" : req.Author, 24));
		return new NetOps.NewsRpcReply(true);
	}

	private void ApplyFrontPageAd(WeeklyNewsDeskData desk, string kind, string headline, string body, int paidGold)
	{
		desk.PendingAd = new WeeklyFrontAd
		{
			Kind = kind,
			Headline = headline,
			Body = body,
			PaidGold = paidGold,
			QueuedDay = GameState.Today.TotalDays
		};
		_store()?.MarkDirty(WeeklyNewsDesk.Path);
		Version++;
	}

	private void ApplySubmission(WeeklyNewsDeskData desk, string title, string body, string author)
	{
		desk.PendingSubmission = new WeeklySubmission
		{
			Author = author,
			Title = title,
			Body = body,
			QueuedDay = GameState.Today.TotalDays
		};
		_store()?.MarkDirty(WeeklyNewsDesk.Path);
		Version++;
	}

	private bool IsSafeAdultSpeaker(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		string trimmed = name.Trim();
		if (NpcEnabled != null && !NpcEnabled(trimmed))
		{
			return false;
		}
		NPC? npc = GameState.FindNpc(trimmed);
		return !ChildSafety.IsChild(trimmed, npc?.Age);
	}

	private string PickSafeAdultSpeaker(string? preferred = null)
	{
		if (IsSafeAdultSpeaker(preferred))
		{
			return preferred!.Trim();
		}
		if (IsSafeAdultSpeaker("Lewis"))
		{
			return "Lewis";
		}
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc != null && npc.IsVillager && !NpcBusy.IsStandIn(npc) && IsSafeAdultSpeaker(npc.Name))
			{
				return npc.Name;
			}
		}
		foreach (string name in BuiltInPersonas.VanillaNames)
		{
			if (IsSafeAdultSpeaker(name))
			{
				return name;
			}
		}
		return "";
	}

	private static string TruncateClean(string? text, int maxChars)
	{
		string cleaned = WeeklyNewsRules.CleanForPaper(text);
		if (cleaned.Length <= maxChars)
		{
			return cleaned;
		}
		return cleaned.Substring(0, Math.Max(0, maxChars)).Trim();
	}

	private static string SeasonLabel(string season) => season.ToLowerInvariant() switch
	{
		"spring" => Tr.Get("season.spring", "春"),
		"summer" => Tr.Get("season.summer", "夏"),
		"fall" => Tr.Get("season.fall", "秋"),
		"winter" => Tr.Get("season.winter", "冬"),
		_ => season
	};

	/// <summary>出刊那晚的行情和委托板。</summary>
	public WeeklyColumns CaptureColumns()
	{
		WeeklyColumns columns = new WeeklyColumns();
		try
		{
			columns.Money.AddRange((Money?.Invoke() ?? Array.Empty<string>()).Select(WeeklyNewsRules.CleanForPaper).Where(s => s.Trim().Length > 0).Take(4));
		}
		catch (Exception ex)
		{
			_log.Warn("周报：钱事栏没抄成：" + ex.Message);
		}
		try
		{
			if (_market.Enabled)
			{
				IEnumerable<MarketRow> rows = _market.AllRows().Where(r => !r.OutOfSeason && !CommissionRules.NotTownGrown.Contains(r.ItemId));
				foreach (MarketRow r in rows.OrderByDescending(r => r.Hot).ThenByDescending(r => Math.Abs(WeeklyNewsRules.WeekChange(r.History))).ThenBy(r => r.DisplayName, StringComparer.Ordinal).Take(WeeklyNewsRules.MarketLines))
				{
					columns.Market.Add(new WeeklyMarketLine { ItemId = r.ItemId, Name = r.DisplayName, Price = r.TodayPrice, BasePrice = r.BasePrice, WeekChange = WeeklyNewsRules.WeekChange(r.History), Hot = r.Hot });
				}
			}
		}
		catch (Exception ex)
		{
			_log.Warn("周报：行情栏没抄成：" + ex.Message);
		}
		try
		{
			if (_commissions.Enabled)
			{
				foreach (Commission c in _commissions.Open().Where(c => CommissionService.DaysLeft(c) >= 1).OrderByDescending(c => c.RewardGold).Take(WeeklyNewsRules.CommissionLines))
				{
					string headline = CommissionChainRules.IsChained(c)
						? $"[{Tr.Get("news.chainTag", "连环 {{step}}/{{total}}", ("step", c.ChainStep), ("total", c.ChainTotal))}] {CommissionRules.Headline(c.Kind)}"
						: CommissionRules.Headline(c.Kind);
					columns.Commissions.Add(new WeeklyCommissionLine
					{
						Id = c.Id,
						Poster = c.Poster,
						PosterName = CommissionService.NpcName(c.Poster),
						Headline = headline,
						Task = CommissionService.TaskLine(c),
						RewardGold = c.RewardGold,
						LastDay = c.LastDay
					});
				}
			}
		}
		catch (Exception ex)
		{
			_log.Warn("周报：委托栏没抄成：" + ex.Message);
		}
		return columns;
	}

	/// <summary>所有村民的名字，每组是同一个人的内部名和显示名。</summary>
	public static IReadOnlyList<string[]> KnownNameGroups()
	{
		List<string[]> groups = new List<string[]>();
		if (Game1.characterData == null)
		{
			return groups;
		}
		foreach (KeyValuePair<string, StardewValley.GameData.Characters.CharacterData> pair in Game1.characterData)
		{
			HashSet<string> names = new HashSet<string>(StringComparer.Ordinal) { pair.Key };
			try
			{
				string? display = TokenParser.ParseText(pair.Value?.DisplayName ?? "");
				if (!string.IsNullOrWhiteSpace(display))
				{
					names.Add(display.Trim());
				}
			}
			catch
			{
			}
			string[] usable = names.Where(WeeklyNewsRules.UsableName).ToArray();
			if (usable.Length > 0)
			{
				groups.Add(usable);
			}
		}
		return groups;
	}

	// ---------------- 信 ----------------

	/// <summary>出刊后第 1～2 天放进信箱；同一期只寄一次。</summary>
	public void TryDeliverMail()
	{
		Farmer? player = Game1.player;
		if (player == null || !Context.IsWorldReady || Latest is not WeeklyNews latest || !WeeklyNewsRules.ShouldMail(latest, GameState.Today.TotalDays))
		{
			return;
		}
		DeliverMailForIssue(latest);
	}

	private void DeliverMailForIssue(WeeklyNews issue)
	{
		Farmer? player = Game1.player;
		if (player == null || !Context.IsWorldReady)
		{
			return;
		}
		string key = WeeklyNewsRules.MailKey(issue);
		if (player.mailReceived.Contains(key) || player.mailbox.Contains(key))
		{
			return;
		}
		player.mailbox.Add(key);
		try
		{
			Game1.content.Load<Dictionary<string, string>>("Data\\mail")[key] = WeeklyNewsRules.MailContent(issue);
		}
		catch (Exception ex)
		{
			_log.Debug("周报：信没补进 Data/mail：" + ex.Message);
		}
		_log.Info($"周报第 {issue.Edition} 期放进信箱了。");
	}

	public void EditMail(IDictionary<string, string> data)
	{
		foreach (WeeklyNews n in Book ?? new List<WeeklyNews>())
		{
			data[WeeklyNewsRules.MailKey(n)] = WeeklyNewsRules.MailContent(n);
		}
	}

	public bool BeyondShown => ShowBeyond?.Invoke() ?? false;

	// ---------------- 调试 ----------------

	public string Command(string[] args, Func<string, object, string> write)
	{
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "dump";
		switch (sub)
		{
			case "publish":
				Write(GameState.Today, CaptureColumns());
				return "在写这期（结果看日志）";
			case "deliver":
				TryDeliverMail();
				return "信箱：" + string.Join(",", Game1.player.mailbox.Where(m => m.Contains("WeeklyNews")));
			case "facts":
				return write("news-facts.txt", WeeklyNewsRules.Facts(_social.Gossip.FeedForAi()));
			case "clear":
				Book?.Clear();
				_store()?.MarkDirty(WeeklyNewsBook.Path);
				Version++;
				return "清空了";
			case "interview":
				return TriggerDebugInterview?.Invoke() ?? "采访服务尚未连接。";
			default:
				return write("weekly-news.json", new { enabled = Enabled, today = GameState.Today.TotalDays, pending = _pending?.Day.TotalDays, desk = DeskData, mail = Latest is { } n ? new { key = WeeklyNewsRules.MailKey(n), text = WeeklyNewsRules.MailContent(n) } : null, editions = Editions() });
		}
	}
}
