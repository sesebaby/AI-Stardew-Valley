using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Dialogue;
using AISV.Core.News;
using AISV.Core.Persona;
using AISV.Core.Social.Gossip;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Core.World.Commissions;
using AISV.Core.World.Market;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using AISV.Game.World;
using AISV.UI.Apps;
using AISV.UI.Shell;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>v0.7.5（Module 14）：八卦干预、周六街头采访、周报新栏目、节日市场与连环委托接线及调试命令。</summary>
public sealed partial class ModEntry
{
	private GossipInterventionService _gossipIntervention = null!;

	private ReporterInterviewService _reporter = null!;

	private void InitModule14(IModHelper helper, Func<DocumentStore?> store)
	{
		_gossipIntervention = new GossipInterventionService(
			() => _config,
			store,
			_social,
			_log,
			notify: msg => Notices.Queue(msg),
			spark: SparkStardustByName,
			npcEnabled: _npcs.IsEnabled);
		_news.NpcEnabled = _npcs.IsEnabled;
		_reporter = new ReporterInterviewService(() => _config, store, _npcs, _log)
		{
			InterviewSaved = () => _news?.Touch()
		};

		_shell.GossipIntervention = _gossipIntervention;
		_shell.Reporter = _reporter;

		_gossipIntervention.WireNet(_net);
		_news.WireNet(_net);
		// _ledger.WireNet(_net) 已在 _net 创建后接线，这里不再重复注册。

		_mart.FrontPageAdBoost = () => _news?.HasActiveMartAdBoost == true;
		_news.TriggerDebugInterview = () => _reporter.ForceOfferNow();

		Func<NPC, bool>? existingBeat = _conversations.StoryBeat;
		_conversations.StoryBeat = npc => _reporter.TryStartInterview(npc) || (existingBeat?.Invoke(npc) ?? false);

		helper.ConsoleCommands.Add(
			"aisv_v075_seed",
			"在内存中填充 v0.7.5（Module 14）全功能实时验收数据（不写盘）。",
			(_, args) => SeedV075Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v075_turn",
			"触发当前已打开周报页面的纸张折角翻页预览。\n用法：aisv_v075_turn [0.05-0.95]",
			(_, args) => TurnV075Command(args));
	}

	private void OnModule14SaveLoaded() => _reporter?.OnSaveLoaded();

	private void OnModule14DayStarted() => _reporter?.OnDayStarted();

	private void OnModule14ReturnedToTitle() => _reporter?.OnReturnedToTitle();

	private void OnModule14UpdateTicked() => _reporter?.UpdateTicked();

	private void OnModule14Warped(GameLocation? loc) => _reporter?.RefreshForLocation(loc);

	private void DrawModule14World(SpriteBatch b) => _reporter?.DrawWorldCue(b);

	private void SparkStardustByName(string npc, StardustKind kind)
	{
		if (string.IsNullOrWhiteSpace(npc) || _social == null || Game1.currentLocation == null)
		{
			return;
		}
		NPC? npcObj = Game1.getCharacterFromName(npc);
		if (npcObj != null && npcObj.currentLocation == Game1.currentLocation)
		{
			_social.Stardust.Spawn(npcObj, kind, bypassCooldown: true);
		}
	}

	private void SeedV075Command(string[] _)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _social == null || _news == null || _market == null || _commissions == null || _ledger == null)
		{
			_log.Info("先进存档。");
			return;
		}

		GameDate today = GameState.Today;
		string playerName = Game1.player?.Name?.Trim() is { Length: > 0 } pn ? pn : "农夫";
		string farmRaw = Game1.player?.farmName.Value?.Trim() ?? "";
		string farmName = string.IsNullOrEmpty(farmRaw) ? "星露" : WeeklyNewsRules.CleanForPaper(farmRaw);

		// 1. 注入 3 条八卦（含 1 条紧凑的 Distorted 演练条目 + 1 条已澄清条目）
		(int gossipAdded, float maxDrift, int distortedCount) = SeedV075Gossip(today);

		// 2. 激活花舞节市场溢价 + 全部鲜花、2 种倾销作物及热门作物的 7 日价格曲线
		int marketCount = SeedV075Market();

		// 3. 贴出一条 3 步连环委托（若当前无进行中/开放连环委托），并确保截至日为 today + 2
		Commission? chain = SeedV075Chain(today);

		// 4. 注入 2 期《鹈鹕镇周报》（让“‹ 上一期”可用，且最新期涵盖所有新栏目）
		int editionCount = SeedV075WeeklyNews(today, playerName, farmName);

		// 5. 注入分类广告（2 条在售 + 2 条已售出）
		_ledger.DebugSeedClassifieds();
		int adsCount = _ledger.Ads().Count;

		// 6. 激活周六记者街头采访世界徽章
		string reporterMsg = _reporter.ForceOfferNow(preferTown: true);
		string reporterName = _reporter.ActiveReporterName ?? "none";
		string reporterLoc = Game1.getCharacterFromName(reporterName)?.currentLocation?.Name ?? "未知";

		_log.Info($"[v075_seed] 八卦 +{gossipAdded}（最高失真 {maxDrift:0.00}，Distorted 案例 {distortedCount}），"
			+ $"周报共 {editionCount} 期（含头版广告/采访/投稿/澄清声明/行情/连环委托），"
			+ $"市场曲线 {marketCount} 项（flower_dance），"
			+ $"连环委托 {(chain != null ? $"{chain.ChainTitle} {chain.ChainStep}/{chain.ChainTotal}" : "已存在")}，"
			+ $"分类广告 {adsCount} 条，"
			+ $"记者 {reporterName}@{reporterLoc}（{reporterMsg}）。");
	}

	private void TurnV075Command(string[] args)
	{
		float progress = 0.40f;
		if (args.Length > 0 && float.TryParse(args[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
		{
			progress = Math.Clamp(parsed, 0.05f, 0.95f);
		}
		bool ok = ShellMenu.TryTriggerNewsTurn(progress);
		_log.Info(ok
			? $"[v075_turn] 已触发周报翻页折角预览（progress={progress:0.00}）。"
			: "[v075_turn] 当前未打开《鹈鹕镇周报》页面，或没有可翻的上一期/下一期。");
	}

	private (int Added, float MaxDrift, int DistortedCount) SeedV075Gossip(GameDate today)
	{
		int added = 0;
		GameDate fourteenDaysAgo = DateFromDaysAgo(today, 14);
		GameDate twoDaysAgo = DateFromDaysAgo(today, 2);
		GameDate yesterday = DateFromDaysAgo(today, 1);

		List<string> distortedKnowers = new List<string>
		{
			"Lewis", "Caroline", "Haley", "Pierre", "Abigail", "Sam"
		};

		if (FindGossipByOriginRef("v075_seed_distorted") is { } existingDistorted)
		{
			existingDistorted.StartedBy = "Lewis";
			existingDistorted.Involved = new List<string> { "Lewis" };
			existingDistorted.KnownTo = distortedKnowers;
			existingDistorted.ToldBy = "Caroline";
			existingDistorted.BornOn = fourteenDaysAgo.TotalDays;
			existingDistorted.LastSpreadOn = today.TotalDays;
			existingDistorted.FadesOn = existingDistorted.LeavesPromptOn = Math.Max(existingDistorted.FadesOn, today.TotalDays + 14);
			_saveData.Current?.MarkDirty(GossipBook.PromptPath);
			_saveData.Current?.MarkDirty(GossipBook.FeedPath);
		}
		else
		{
			bool ok = _social.Gossip.AddAuthored(
				"镇长刘易斯前几天把一筐金星防风草错放进了玛妮牧场的运货车里。",
				"镇上都在传刘易斯偷偷给玛妮送了一整车黄金防风草，连镇务账本都差点一块搬过去！",
				"Lewis",
				"seed_v075",
				"v075_seed_distorted",
				lifetimeDays: 28,
				fourteenDaysAgo);
			if (ok && FindGossipByOriginRef("v075_seed_distorted") is { } entry1)
			{
				entry1.StartedBy = "Lewis";
				entry1.Involved = new List<string> { "Lewis" };
				entry1.KnownTo = distortedKnowers;
				entry1.ToldBy = "Caroline";
				entry1.BornOn = fourteenDaysAgo.TotalDays;
				entry1.LastSpreadOn = today.TotalDays;
				added++;
			}
		}

		if (FindGossipByOriginRef("v075_seed_clarified") == null)
		{
			bool ok = _social.Gossip.AddAuthored(
				"皮埃尔杂货店这批春季新种子早就到齐了，只是货箱暂时堆在后院库房。",
				"有人传皮埃尔的货架连防风草种子都快断货了。",
				"Pierre",
				"seed_v075",
				"v075_seed_clarified",
				lifetimeDays: 10,
				twoDaysAgo);
			if (ok && FindGossipByOriginRef("v075_seed_clarified") is { } entry2)
			{
				entry2.StartedBy = "Pierre";
				entry2.Involved = new List<string> { "Pierre", "Caroline" };
				entry2.KnownTo = new List<string> { "Pierre", "Caroline", "Abigail", "Jodi", "Gus" };
				entry2.ToldBy = "Caroline";
				entry2.BornOn = twoDaysAgo.TotalDays;
				entry2.LastSpreadOn = today.TotalDays;
				entry2.Intervened = "clarified";
				entry2.IntervenedDay = today.TotalDays;
				entry2.ClarifiedNpcs = new List<string> { "Jodi" };
				added++;
			}
		}

		if (FindGossipByOriginRef("v075_seed_fresh") == null)
		{
			bool ok = _social.Gossip.AddAuthored(
				"罗宾这两天在后山木匠铺连夜打磨一套原木展示柜，木屑落了满院子。",
				"大伙儿猜木匠铺过几天又要推出新的农舍陈列货架了。",
				"Robin",
				"seed_v075",
				"v075_seed_fresh",
				lifetimeDays: 10,
				yesterday);
			if (ok && FindGossipByOriginRef("v075_seed_fresh") is { } entry3)
			{
				entry3.StartedBy = "Robin";
				entry3.Involved = new List<string> { "Robin", "Demetrius" };
				entry3.KnownTo = new List<string> { "Robin", "Demetrius", "Maru", "Sebastian", "Lewis" };
				entry3.ToldBy = "Robin";
				entry3.BornOn = yesterday.TotalDays;
				entry3.LastSpreadOn = today.TotalDays;
				added++;
			}
		}

		if (added > 0)
		{
			_saveData.Current?.MarkDirty(GossipBook.PromptPath);
			_saveData.Current?.MarkDirty(GossipBook.FeedPath);
		}

		List<string> gossipVillagers = BuiltInPersonas.VanillaNames
			.Where(n => _npcs.IsEnabled(n))
			.Concat(Utility.getAllVillagers()
				.Where(n => n != null && n.IsVillager && !string.IsNullOrWhiteSpace(n.Name) && _npcs.IsEnabled(n))
				.Select(n => n.Name))
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		GossipWorld world = new GossipWorld(
			gossipVillagers,
			BuiltInPersonas.Relationships.Select(r => (r.A, r.B)).ToList(),
			GossipSpread.Isolated,
			GossipTrail.DefaultFastSpreaders,
			_npcs.Names.Display);
		string intensity = _config.DramaHeat;
		float maxDrift = 0f;
		int distortedCount = 0;
		foreach (GossipEntry e in _social.Gossip.Feed().Take(60))
		{
			GossipStory story = new GossipStory(
				e.StartedBy ?? "",
				e.Involved.ToList(),
				e.Fact ?? "",
				e.KnownTo.ToList(),
				e.ToldBy ?? "",
				e.BornOn > 0 ? e.BornOn : e.TotalDay,
				e.LastSpreadOn,
				e.Unsourced);
			float drift = GossipTrail.Build(story, world, intensity).MaxDrift;
			if (drift > maxDrift)
			{
				maxDrift = drift;
			}
			if (GossipTrail.FidelityOf(drift) == Fidelity.Distorted)
			{
				distortedCount++;
			}
		}
		if (!_config.RumorsOn)
		{
			_log.Info("[v075_seed] 当前八卦开关（RumorsOn）已关闭，未生成八卦（distortedCount=0）。");
		}
		else if (distortedCount == 0 && string.Equals(intensity, "Cozy", StringComparison.OrdinalIgnoreCase))
		{
			_log.Info("[v075_seed] 当前 DramaHeat 为 Cozy（低失真阈值），distortedCount=0 属预期行为；若需验收失真传播链，请切到 Normal 或 Spicy。");
		}
		else if (distortedCount == 0)
		{
			_log.Info($"[v075_seed] 当前未检测到 Distorted 级别八卦（DramaHeat={intensity}，maxDrift={maxDrift:0.00}）。");
		}
		return (added, maxDrift, distortedCount);
	}

	private GossipEntry? FindGossipByOriginRef(string originRef)
	{
		foreach (GossipEntry e in _social.Gossip.Feed())
		{
			if (string.Equals(e.KindRef, originRef, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(e.SourceRef, originRef, StringComparison.OrdinalIgnoreCase))
			{
				return e;
			}
		}
		return null;
	}

	private int SeedV075Market()
	{
		_market.DebugSetFestivalOverride("flower_dance");
		if (_market.State is not { } state)
		{
			return 0;
		}

		IReadOnlyList<CropInfo> crops = _market.MarketCrops();
		string season = Game1.currentSeason ?? "spring";
		int seeded = 0;

		static MarketEntry EnsureMarketEntry(MarketState s, string itemId)
		{
			if (!s.Items.TryGetValue(itemId, out MarketEntry? e) || e == null)
			{
				e = new MarketEntry { ItemId = itemId };
				s.Items[itemId] = e;
			}
			return e;
		}

		// 1. 所有鲜花都注入平滑 7 日上涨曲线，防止花舞节榜上任意鲜花行出现单点折线
		List<CropInfo> flowers = crops
			.Where(c => c.HarvestCategory == StardewValley.Object.flowersCategory)
			.OrderByDescending(c => c.Seasons.Contains(season))
			.ThenBy(c => c.HarvestItemId, StringComparer.OrdinalIgnoreCase)
			.ToList();
		for (int i = 0; i < flowers.Count; i++)
		{
			MarketEntry fe = EnsureMarketEntry(state, flowers[i].HarvestItemId);
			if (i == 0)
			{
				fe.History = new List<float> { 0.98f, 1.01f, 1.05f, 1.10f, 1.16f, 1.24f, 1.35f };
				fe.Yesterday = 1.24f;
				fe.Factor = 1.35f;
				fe.Volume = 16f;
				fe.NpcSold = 4;
			}
			else if (i == 1)
			{
				fe.History = new List<float> { 0.95f, 0.97f, 1.00f, 1.05f, 1.11f, 1.19f, 1.30f };
				fe.Yesterday = 1.19f;
				fe.Factor = 1.30f;
				fe.Volume = 12f;
			}
			else
			{
				float bump = (i % 3) * 0.015f;
				fe.History = new List<float>
				{
					0.96f,
					0.98f + bump * 0.3f,
					1.01f + bump * 0.5f,
					1.04f + bump * 0.7f,
					1.08f + bump * 0.8f,
					1.12f + bump,
					1.17f + bump
				};
				fe.Yesterday = fe.History[5];
				fe.Factor = fe.History[6];
				fe.Volume = 8f + (i % 4) * 2f;
			}
			seeded++;
		}

		// 2. 注入 2 种倾销/下跌作物（优先当季蔬菜），保证 Relevance ≈ 10.5 稳定排进看板前 4 行（绿下箭头 + 倾销压价）
		List<CropInfo> dumpedCrops = crops
			.Where(c => c.HarvestCategory != StardewValley.Object.flowersCategory
				&& !CommissionRules.NotTownGrown.Contains(c.HarvestItemId))
			.OrderByDescending(c => c.Seasons.Contains(season))
			.ThenByDescending(c => c.HarvestCategory == StardewValley.Object.VegetableCategory)
			.ThenBy(c => c.HarvestItemId, StringComparer.OrdinalIgnoreCase)
			.Take(2)
			.ToList();
		for (int i = 0; i < dumpedCrops.Count; i++)
		{
			MarketEntry de = EnsureMarketEntry(state, dumpedCrops[i].HarvestItemId);
			if (i == 0)
			{
				de.History = new List<float> { 1.04f, 1.00f, 0.96f, 0.92f, 0.89f, 0.86f, 0.74f };
				de.Yesterday = 0.86f;
				de.Factor = 0.74f;
				de.Volume = 280f;
				de.PlayerSold = 140;
			}
			else
			{
				de.History = new List<float> { 1.02f, 0.99f, 0.95f, 0.91f, 0.88f, 0.84f, 0.76f };
				de.Yesterday = 0.84f;
				de.Factor = 0.76f;
				de.Volume = 220f;
				de.PlayerSold = 95;
			}
			seeded++;
		}

		// 3. 热门与平稳当季作物
		HashSet<string> assigned = new HashSet<string>(flowers.Select(f => f.HarvestItemId), StringComparer.OrdinalIgnoreCase);
		foreach (CropInfo dc in dumpedCrops)
		{
			assigned.Add(dc.HarvestItemId);
		}
		List<CropInfo> remaining = crops
			.Where(c => c.Seasons.Contains(season)
				&& !CommissionRules.NotTownGrown.Contains(c.HarvestItemId)
				&& !assigned.Contains(c.HarvestItemId))
			.Take(3)
			.ToList();
		if (remaining.Count < 3)
		{
			foreach (CropInfo extra in crops.Where(c => !assigned.Contains(c.HarvestItemId)
				&& !remaining.Any(r => string.Equals(r.HarvestItemId, c.HarvestItemId, StringComparison.OrdinalIgnoreCase))))
			{
				remaining.Add(extra);
				if (remaining.Count >= 3)
				{
					break;
				}
			}
		}

		List<string> hotIds = new List<string>();
		if (remaining.Count >= 1)
		{
			MarketEntry hot1 = EnsureMarketEntry(state, remaining[0].HarvestItemId);
			hot1.History = new List<float> { 1.02f, 1.05f, 1.09f, 1.13f, 1.17f, 1.22f, 1.27f };
			hot1.Yesterday = 1.22f;
			hot1.Factor = 1.27f;
			hot1.Volume = 22f;
			hot1.NpcSold = 7;
			hotIds.Add(remaining[0].HarvestItemId);
			assigned.Add(remaining[0].HarvestItemId);
			seeded++;
		}
		if (remaining.Count >= 2)
		{
			MarketEntry hot2 = EnsureMarketEntry(state, remaining[1].HarvestItemId);
			hot2.History = new List<float> { 0.96f, 0.99f, 1.03f, 1.07f, 1.10f, 1.15f, 1.19f };
			hot2.Yesterday = 1.15f;
			hot2.Factor = 1.19f;
			hot2.Volume = 28f;
			hot2.NpcSold = 5;
			hotIds.Add(remaining[1].HarvestItemId);
			assigned.Add(remaining[1].HarvestItemId);
			seeded++;
		}
		if (remaining.Count >= 3)
		{
			MarketEntry flat = EnsureMarketEntry(state, remaining[2].HarvestItemId);
			flat.History = new List<float> { 1.00f, 1.00f, 1.01f, 0.99f, 1.00f, 1.00f, 1.00f };
			flat.Yesterday = 1.00f;
			flat.Factor = 1.00f;
			flat.Volume = 40f;
			assigned.Add(remaining[2].HarvestItemId);
			seeded++;
		}

		if (hotIds.Count > 0)
		{
			state.HotItems = hotIds;
			state.HotWeek = Game1.Date.TotalDays / 7;
		}

		// 4. 为其余活跃 HotItems 与未满 7 天的条目补齐 7 点手绘折线
		foreach (string hotId in state.HotItems)
		{
			if (assigned.Contains(hotId))
			{
				continue;
			}
			MarketEntry he = EnsureMarketEntry(state, hotId);
			if (he.History.Count < MarketRules.HistoryDays)
			{
				he.History = new List<float> { 0.99f, 1.02f, 1.05f, 1.09f, 1.13f, 1.17f, 1.21f };
				he.Yesterday = 1.17f;
				he.Factor = 1.21f;
				seeded++;
			}
		}
		foreach (MarketEntry entry in state.Items.Values)
		{
			if (entry.History.Count >= MarketRules.HistoryDays)
			{
				continue;
			}
			float end = entry.Factor > 0f ? entry.Factor : 1.0f;
			float prev = entry.Yesterday > 0f ? entry.Yesterday : end;
			float start = entry.History.Count > 0 ? entry.History[0] : 1.0f;
			List<float> filled = new List<float>(MarketRules.HistoryDays);
			for (int d = 0; d < MarketRules.HistoryDays - 2; d++)
			{
				float t = d / (float)(MarketRules.HistoryDays - 2);
				filled.Add((float)Math.Round(start + (prev - start) * t, 3));
			}
			filled.Add(prev);
			filled.Add(end);
			entry.History = filled;
			entry.Yesterday = prev;
			entry.Factor = end;
		}

		state.LastPricedDay = Game1.Date.TotalDays;
		_saveData.Current?.MarkDirty(MarketState.Path);
		return seeded;
	}

	private Commission? SeedV075Chain(GameDate today)
	{
		Commission? existing = _commissions.All().FirstOrDefault(c => CommissionStates.IsOpenOrActive(c.State) && CommissionChainRules.IsChained(c));
		if (existing != null)
		{
			if (existing.LastDay != today.TotalDays + 2)
			{
				existing.LastDay = today.TotalDays + 2;
				_saveData.Current?.MarkDirty(CommissionLog.Path);
			}
			return null;
		}
		string season = Game1.currentSeason ?? "spring";
		Commission? created = _commissions.PostChainNow(season, minSteps: 3)
			?? _commissions.PostChainNow("spring", minSteps: 3)
			?? _commissions.PostChainNow(season)
			?? _commissions.PostChainNow("spring");
		if (created != null)
		{
			created.LastDay = today.TotalDays + 2;
			_saveData.Current?.MarkDirty(CommissionLog.Path);
		}
		return created;
	}

	private int SeedV075WeeklyNews(GameDate today, string playerName, string farmName)
	{
		if (_saveData.Current == null)
		{
			return 0;
		}
		List<WeeklyNews> book = _saveData.Current.Get(WeeklyNewsBook.Path, WeeklyNewsBook.Doc);
		WeeklyColumns columns = _news.CaptureColumns();

		GameDate olderDate = today.TotalDays > 1 ? DateFromDaysAgo(today, Math.Min(7, today.TotalDays - 1)) : today;
		GameDate newerDate = today.TotalDays > 1 ? today : new GameDate(2, "spring", 1);
		int olderEdition = Math.Max(1, WeeklyNewsRules.IssueNumber(olderDate.Day, olderDate.Season, olderDate.Year));
		int newerEdition = Math.Max(olderEdition + 1, WeeklyNewsRules.IssueNumber(newerDate.Day, newerDate.Season, newerDate.Year));

		List<WeeklyMarketLine> marketLines = columns.Market.ToList();
		if (marketLines.Count == 0 && _market.Enabled)
		{
			marketLines = _market.AllRows()
				.OrderByDescending(r => r.FestivalSurge)
				.ThenByDescending(r => r.Hot)
				.Take(WeeklyNewsRules.MarketLines)
				.Select(r => new WeeklyMarketLine
				{
					ItemId = r.ItemId,
					Name = r.DisplayName,
					Price = r.TodayPrice,
					BasePrice = r.BasePrice,
					WeekChange = WeeklyNewsRules.WeekChange(r.History),
					Hot = r.Hot
				})
				.ToList();
		}

		List<WeeklyCommissionLine> jobLines = columns.Commissions.ToList();
		Commission? chain = _commissions.Open().FirstOrDefault(CommissionChainRules.IsChained)
			?? _commissions.All().FirstOrDefault(c => CommissionStates.IsOpenOrActive(c.State) && CommissionChainRules.IsChained(c));
		if (chain != null && !jobLines.Any(j => string.Equals(j.Id, chain.Id, StringComparison.OrdinalIgnoreCase)))
		{
			jobLines.Insert(0, new WeeklyCommissionLine
			{
				Id = chain.Id,
				Poster = chain.Poster,
				PosterName = CommissionService.NpcName(chain.Poster),
				Headline = $"[{Tr.Get("news.chainTag", "连环 {{step}}/{{total}}", ("step", chain.ChainStep), ("total", chain.ChainTotal))}] {CommissionRules.Headline(chain.Kind)}",
				Task = CommissionService.TaskLine(chain),
				RewardGold = chain.RewardGold,
				LastDay = chain.LastDay
			});
		}

		if (_news.DeskData is { } desk)
		{
			desk.MartAdBoostUntilDay = Math.Max(desk.MartAdBoostUntilDay, today.TotalDays + 3);
			_saveData.Current.MarkDirty(WeeklyNewsDesk.Path);
		}
		string distortedKey = FindGossipByOriginRef("v075_seed_distorted") is { } distortedEntry
			? GossipInterventionService.KeyOf(distortedEntry)
			: "v075_seed_distorted";

		List<string> purseLines = columns.Money.Count > 0
			? columns.Money.ToList()
			: new List<string>
			{
				"本周花钱最多的是山姆，一共 240g。",
				"皮埃尔的店生意最好，进账 680g。"
			};

		WeeklyNews older = new WeeklyNews
		{
			Day = olderDate.Day,
			Season = olderDate.Season,
			Year = olderDate.Year,
			Edition = olderEdition,
			Stories = new List<WeeklyNewsEntry>
			{
				new WeeklyNewsEntry { Text = "📰 广场花坛翻土换上了首批春花，艾芙琳奶奶提醒大家路过花圃时留意脚下新苗。" },
				new WeeklyNewsEntry { Text = "☕ 格斯在星之果实餐吧试制春季热汤，路过的矿工和木匠都赞不绝口。" }
			},
			Prices = marketLines.Take(3).ToList(),
			Jobs = jobLines.Take(2).ToList(),
			Purse = purseLines.Take(1).ToList()
		};

		string pennyDisplay = _npcs.Names.Display("Penny");
		WeeklyNews newer = new WeeklyNews
		{
			Day = newerDate.Day,
			Season = newerDate.Season,
			Year = newerDate.Year,
			Edition = newerEdition,
			Stories = new List<WeeklyNewsEntry>
			{
				new WeeklyNewsEntry { Text = "🌸 花舞节临近，镇上鲜花行情一路看涨，花束与当季花材成为本周焦点。" },
				new WeeklyNewsEntry { Text = "🔨 罗宾在后山木匠铺连夜打磨新展示架，不少邻居猜她正准备扩充店里的陈列样品。" },
				new WeeklyNewsEntry { Text = "🧺 镇长刘易斯清点广场集市物资时忙中出错，把一筐防风草寄放在牧场货车上，引来大伙儿一阵热议。" }
			},
			FrontAd = new WeeklyFrontAd
			{
				Kind = "mart",
				Headline = $"{farmName}农夫小超市 · 花舞节特惠周",
				Body = "当季鲜花礼盒与精选农场果蔬每日补货，价格实在、随到随选，欢迎乡邻进店逛逛！",
				PaidGold = WeeklyNewsDesk.FrontAdCost,
				QueuedDay = newerDate.TotalDays
			},
			Interview = new WeeklyInterview
			{
				Reporter = "Penny",
				ReporterName = WeeklyNewsRules.CleanForPaper(pennyDisplay),
				Question = $"{pennyDisplay}翻开采访本笑着问：『{farmName}农场这周忙得怎么样，有什么想跟乡邻分享的？』",
				PlayerName = WeeklyNewsRules.CleanForPaper(playerName),
				Quote = "春雨一下地气就活了，这周特意挑了最新鲜的作物摆上集市与小超市，多谢镇上乡邻平时照应！",
				Day = newerDate.TotalDays
			},
			Submission = new WeeklySubmission
			{
				Author = WeeklyNewsRules.CleanForPaper(playerName),
				Title = $"{farmName}农场早春收获快讯",
				Body = "首批金星防风草与鲜花已经装筐入库，欢迎各位乡邻傍晚顺路到农场与小超市挑挑鲜货。",
				QueuedDay = newerDate.TotalDays
			},
			Statements = new List<WeeklyStatement>
			{
				new WeeklyStatement
				{
					GossipKey = distortedKey,
					Title = "关于镇上防风草传闻的澄清声明",
					Body = "针对近日镇上流传的“刘易斯错放黄金防风草与账本”一事，特此登报声明：纯属收货装箱时的一场小误会，请乡邻勿再以讹传讹。",
					PaidGold = GossipIntervention.StatementCost,
					QueuedDay = newerDate.TotalDays
				}
			},
			Prices = marketLines,
			Jobs = jobLines,
			Purse = purseLines
		};

		WeeklyNewsRules.Store(book, older);
		WeeklyNewsRules.Store(book, newer);
		_saveData.Current.MarkDirty(WeeklyNewsBook.Path);
		_news.Touch();
		return book.Count;
	}
}
