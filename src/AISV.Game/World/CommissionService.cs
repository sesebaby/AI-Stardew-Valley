using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Core.World.Commissions;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.World;

/// <summary>
/// 委托：村民每天早上在委托板上贴委托，你在世界页的委托板上接下或放弃。
/// 送物品、采集、挖矿：拿着东西对发布者按动作键交付；拜访：白天去他家，他在家就算完成。
/// 板上的话由 AI 用发布者的口吻写，失败用模板。
/// </summary>
public sealed class CommissionService
{
	public const string NoteRequest = "quest_text";

	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly Ecosystem _eco;

	private readonly MarketService _market;

	private readonly Func<string, bool> _npcEnabled;

	private readonly ILog _log;

	private readonly HashSet<string> _visitHintShown = new HashSet<string>(StringComparer.Ordinal);

	private readonly HashSet<string> _completedLocally = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	public CommissionService(Func<ModConfig> config, Func<DocumentStore?> store, Ecosystem eco, MarketService market, Func<string, bool> npcEnabled, ILog log)
	{
		_config = config;
		_store = store;
		_eco = eco;
		_market = market;
		_npcEnabled = npcEnabled;
		_log = log;
	}

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	public Func<string, string>? Personality { get; set; }

	/// <summary>村民说一段不走 AI 流程的话。</summary>
	public Action<NPC, string>? Say { get; set; }

	private void Speak(NPC npc, string text)
	{
		if (Say != null)
		{
			Say(npc, text);
			return;
		}
		npc.CurrentDialogue.Push(new StardewValley.Dialogue(npc, null, text));
		Game1.drawDialogue(npc);
	}

	public int Version { get; private set; }

	/// <summary>一张委托交付了，发布者付了酬劳。</summary>
	public Action<Commission>? Paid { get; set; }

	public bool Enabled
	{
		get
		{
			ModConfig c = _config();
			return c.ModOn && c.WorldModuleOn && c.JobBoardOn;
		}
	}

	private CommissionLog? Log => _store()?.Get(CommissionLog.Path, CommissionLog.Doc);

	private static int Today => Game1.Date?.TotalDays ?? 0;

	public IReadOnlyList<Commission> All() => Log?.Items.ToList() ?? new List<Commission>();

	public IReadOnlyList<Commission> Open() => All().Where(c => c.State == CommissionStates.Open).ToList();

	/// <summary>我接下的（联机时别的农夫接的不算）。</summary>
	public IReadOnlyList<Commission> Active() => All().Where(c => c.State == CommissionStates.Active && Mine(c)).ToList();

	private static long Me => Game1.player?.UniqueMultiplayerID ?? 0;

	private bool Mine(Commission c) => !_completedLocally.Contains(c.Id) && (c.Taker == Me || c.Taker == 0 && Context.IsMainPlayer);

	/// <summary>联机：农场帮手接、放弃、交付都告诉房主；房主把过期的扣分发给接下的人。</summary>
	public AISV.Game.Net.NetSync? Net { get; set; }

	public const string AcceptOp = "commission.accept";

	public const string AbandonOp = "commission.abandon";

	public const string DoneOp = "commission.done";

	public const string ExpiredOp = "commission.expired";

	public sealed record Request(string Id);

	public sealed record Answer(bool Ok, string Code);

	/// <summary>房主上的同步数据换了：界面重画。</summary>
	public void Touch()
	{
		PruneCompletedLocally();
		Version++;
	}

	private void PruneCompletedLocally()
	{
		if (_completedLocally.Count == 0)
		{
			return;
		}
		_completedLocally.RemoveWhere(id => Find(id)?.State != CommissionStates.Active);
	}

	public void WireNet(AISV.Game.Net.NetSync net)
	{
		Net = net;
		net.On<Request>(AcceptOp, (from, r) => Context.IsMainPlayer ? TryAccept(r.Id, from) : null);
		net.On<Request>(AbandonOp, (from, r) => Context.IsMainPlayer ? TryAbandon(r.Id, from) : null);
		net.On<Request>(DoneOp, (from, r) =>
		{
			if (Context.IsMainPlayer && Find(r.Id) is Commission c && c.State == CommissionStates.Active && c.Taker == from)
			{
				c.State = CommissionStates.Done;
				c.ClosedDay = Today;
				Paid?.Invoke(c);
				AdvanceChainOnHost(c, showHud: false);
				Changed();
				_log.Info($"{Game1.GetPlayer(from)?.Name} 完成委托 {c.Id}（{c.Kind}，{c.Poster}）。");
			}
		});
		net.On<Request>(ExpiredOp, (_, r) =>
		{
			if (Find(r.Id) is Commission c)
			{
				Expired(c);
			}
		});
		net.Synced += Touch;
	}

	public Commission? Find(string id) => All().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

	public static int DaysLeft(Commission c) => c.LastDay - Today;

	// ---------------- 生命周期 ----------------

	/// <summary>物品或发布者没了的（mod 删了）直接下架，不扣好感。</summary>
	public void OnSaveLoaded()
	{
		_visitHintShown.Clear();
		_completedLocally.Clear();
		if (Context.IsMainPlayer)
		{
			foreach (Commission c in All().Where(c => CommissionStates.IsOpenOrActive(c.State) && !StillValid(c)))
			{
				c.State = CommissionStates.Withdrawn;
				c.ClosedDay = Today;
				MarkDirty();
				_log.Info($"委托 {c.Id} 下架了（{c.Poster} 或 {c.ItemId} 不在了）。");
			}
		}
		Version++;
	}

	public void OnReturnedToTitle()
	{
		_visitHintShown.Clear();
		_completedLocally.Clear();
	}

	public void OnDayStarted()
	{
		if (Log is not CommissionLog log || !Enabled || !Context.IsMainPlayer)
		{
			return;
		}
		try
		{
			ExpireOverdue(log);
			if (log.LastPostedDay != Today)
			{
				log.LastPostedDay = Today;
				PostNew(Math.Clamp(_config().JobsPostedDaily, 0, CommissionRules.MaxOpen), null, null);
			}
			log.Items.RemoveAll(c => !CommissionStates.IsOpenOrActive(c.State) && c.ClosedDay >= 0 && Today - c.ClosedDay > CommissionRules.ClosedKeepDays);
			MarkDirty();
		}
		catch (Exception ex)
		{
			_log.Warn("委托：早上更新出错：" + ex);
		}
	}

	/// <summary>每 10 分钟：拜访的委托，你在他家里、他也在就完成。</summary>
	public void CheckVisits()
	{
		if (Log == null || !Enabled || Game1.player?.currentLocation is not GameLocation here)
		{
			return;
		}
		foreach (Commission c in Active().Where(c => c.Kind == CommissionKinds.Visit && !_completedLocally.Contains(c.Id) && string.Equals(c.Location, here.NameOrUniqueName, StringComparison.OrdinalIgnoreCase)))
		{
			if (Game1.timeOfDay < CommissionRules.VisitStartTime || Game1.timeOfDay > CommissionRules.VisitEndTime)
			{
				continue;
			}
			NPC? npc = here.characters.FirstOrDefault(n => n.Name == c.Poster);
			if (npc == null)
			{
				if (_visitHintShown.Add(c.Id))
				{
					Game1.addHUDMessage(new HUDMessage(Tr.Get("commission.visitNotHome", "{{npc}}不在家，晚点再来吧。", ("npc", NpcName(c.Poster))), HUDMessage.newQuest_type));
				}
				continue;
			}
			Complete(c);
			npc.doEmote(20);
		}
	}

	// ---------------- 玩家 ----------------

	/// <summary>接下或放弃（联机的农场帮手要等房主回话）。done(成没成, 给玩家看的话)。</summary>
	public void Accept(string id, Action<bool, string> done) => Ask(AcceptOp, id, done, TryAccept);

	public void Abandon(string id, Action<bool, string> done)
	{
		string poster = Find(id)?.Poster ?? "";
		Ask(AbandonOp, id, (ok, message) =>
		{
			if (ok && Net?.Linked == true)
			{
				ChangeFriendship(poster, -CommissionRules.AbandonPenalty);
			}
			done(ok, message);
		}, TryAbandon);
	}

	private void Ask(string op, string id, Action<bool, string> done, Func<string, long, Answer> local)
	{
		string poster = Find(id)?.Poster ?? "";
		Action<Answer?> reply = a => done(a?.Ok == true, Message(a?.Code ?? "noHost", poster));
		if (Net?.Linked == true)
		{
			Net.Ask<Request, Answer>(op, new Request(id), reply);
			return;
		}
		reply(local(id, Me));
	}

	private static string Message(string code, string poster) => code switch
	{
		"accepted" => Tr.Get("commission.accepted", "接下了{{npc}}的委托。", ("npc", NpcName(poster))),
		"abandoned" => Tr.Get("commission.abandoned", "放弃了{{npc}}的委托。{{npc}}有点失望。", ("npc", NpcName(poster))),
		"tooMany" => Tr.Get("commission.tooMany", "你手上已经有 {{count}} 条委托了，先做完再接。", ("count", CommissionRules.MaxActive)),
		"noHost" => Tr.Get("commission.noHost", "房主那边没有回话，等一会儿再试。"),
		_ => Tr.Get("commission.gone", "这条委托已经不在了。")
	};

	private Answer TryAccept(string id, long farmer)
	{
		Commission? c = Find(id);
		if (c == null || c.State != CommissionStates.Open)
		{
			return new Answer(false, "gone");
		}
		long taker = farmer == Game1.MasterPlayer.UniqueMultiplayerID ? 0 : farmer;
		if (All().Count(a => a.State == CommissionStates.Active && a.Taker == taker) >= CommissionRules.MaxActive)
		{
			return new Answer(false, "tooMany");
		}
		c.State = CommissionStates.Active;
		c.AcceptedDay = Today;
		c.Taker = taker;
		Changed();
		_log.Info($"{Game1.GetPlayer(farmer)?.Name} 接下委托 {c.Id}（{c.Kind} {c.ItemId}×{c.Count}，{c.Poster}）。");
		return new Answer(true, "accepted");
	}

	private Answer TryAbandon(string id, long farmer)
	{
		Commission? c = Find(id);
		long taker = farmer == Game1.MasterPlayer.UniqueMultiplayerID ? 0 : farmer;
		if (c == null || c.State != CommissionStates.Active || c.Taker != taker)
		{
			return new Answer(false, "gone");
		}
		c.State = CommissionStates.Abandoned;
		c.ClosedDay = Today;
		c.PenaltyPoints = CommissionRules.AbandonPenalty;
		if (taker == 0)
		{
			ChangeFriendship(c.Poster, -CommissionRules.AbandonPenalty);
		}
		Changed();
		_log.Info($"{Game1.GetPlayer(farmer)?.Name} 放弃委托 {c.Id}（{c.Poster} -{CommissionRules.AbandonPenalty}）。");
		return new Answer(true, "abandoned");
	}

	public static int CountInInventory(Farmer player, string itemId) => player.Items.Where(i => i != null && i.QualifiedItemId == itemId && i is not Tool).Sum(i => i.Stack);

	/// <summary>拿着东西对他按动作键：这个人有没有等着这样东西的委托。</summary>
	public Commission? WaitingFor(NPC npc, Item? held) =>
		held == null || !Enabled ? null : Active().FirstOrDefault(c => !_completedLocally.Contains(c.Id) && CommissionKinds.NeedsItems(c.Kind) && c.ItemId == held.QualifiedItemId && string.Equals(c.Poster, npc.Name, StringComparison.OrdinalIgnoreCase));

	/// <summary>交付：先扣品质低的，付钱、加好感，他回一句谢谢。东西不够返回 false。</summary>
	public bool Deliver(Commission c, Farmer player, NPC npc)
	{
		if (c.State != CommissionStates.Active || _completedLocally.Contains(c.Id) || !CommissionKinds.NeedsItems(c.Kind) || CountInInventory(player, c.ItemId) < c.Count)
		{
			return false;
		}
		int left = c.Count;
		foreach (Item item in player.Items.Where(i => i != null && i.QualifiedItemId == c.ItemId).OrderBy(i => i.Quality).ToList())
		{
			int take = Math.Min(left, item.Stack);
			item.Stack -= take;
			left -= take;
			if (item.Stack <= 0)
			{
				player.removeItemFromInventory(item);
			}
			if (left <= 0)
			{
				break;
			}
		}
		string itemName = ItemName(c);
		Complete(c);
		player.completelyStopAnimatingOrDoingAction();
		npc.currentLocation?.localSound("give_gift");
		npc.faceTowardFarmerForPeriod(3000, 4, faceAway: false, player);
		Speak(npc, TextTools.CleanForGame(c.Thanks.Length > 0 ? c.Thanks : Tr.Get("commission.thanks", "谢谢你！这些{{item}}正是我需要的，说好的酬劳给你。", ("item", itemName))));
		return true;
	}

	private void Complete(Commission c)
	{
		if (c.State != CommissionStates.Active || _completedLocally.Contains(c.Id))
		{
			return;
		}
		c.State = CommissionStates.Done;
		c.ClosedDay = Today;
		if (Net?.Linked == true)
		{
			_completedLocally.Add(c.Id);
		}
		Game1.player.Money += c.RewardGold;
		ChangeFriendship(c.Poster, c.RewardFriendship);
		if (Net?.Linked == true)
		{
			Net.ToHost(DoneOp, new Request(c.Id));
		}
		else
		{
			Paid?.Invoke(c);
			AdvanceChainOnHost(c, showHud: true);
		}
		Game1.playSound("reward");
		Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(Tr.Get("commission.done", "{{npc}}的委托完成了：+{{gold}}g", ("npc", NpcName(c.Poster)), ("gold", c.RewardGold))), HUDMessage.achievement_type));
		if (CommissionChainRules.IsChained(c))
		{
			if (c.NextSteps.Count > 0 && Net?.Linked == true)
			{
				Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(Tr.Get("commission.chain.next", "连环委托「{{title}}」推进到第 {{step}}/{{total}} 步！", ("title", c.ChainTitle), ("step", c.ChainStep + 1), ("total", c.ChainTotal))), HUDMessage.newQuest_type));
			}
			else if (c.NextSteps.Count == 0 && c.ChainStep == c.ChainTotal)
			{
				Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(Tr.Get("commission.chain.complete", "连环委托「{{title}}」全部完成！额外声望与好感 +{{bonus}}", ("title", c.ChainTitle), ("bonus", CommissionChainRules.FinaleBonusFriendship))), HUDMessage.achievement_type));
			}
		}
		Changed();
		_log.Info($"完成委托 {c.Id}（{c.Kind}，{c.Poster}）：+{c.RewardGold}g，好感 +{c.RewardFriendship}。");
	}

	private void AdvanceChainOnHost(Commission completed, bool showHud)
	{
		if (Log is not CommissionLog log || !CommissionChainRules.IsChained(completed) || completed.NextSteps.Count == 0)
		{
			return;
		}
		Commission? next = CommissionChainRules.AdvanceChain(completed, Today, log.NextNumber++);
		if (next == null)
		{
			return;
		}
		log.Items.Add(next);
		RequestText(next);
		Changed();
		_log.Info($"连环委托推进 {next.Id}（{next.ChainTitle} {next.ChainStep}/{next.ChainTotal}）：{next.Kind} {next.ItemId}×{next.Count} {next.Location}，{next.Poster}，{next.RewardGold}g。");
		if (showHud)
		{
			Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(Tr.Get("commission.chain.next", "连环委托「{{title}}」推进到第 {{step}}/{{total}} 步！", ("title", next.ChainTitle), ("step", next.ChainStep), ("total", next.ChainTotal))), HUDMessage.newQuest_type));
		}
	}

	private void ExpireOverdue(CommissionLog log)
	{
		foreach (Commission c in log.Items.Where(c => CommissionStates.IsOpenOrActive(c.State) && c.LastDay < Today))
		{
			c.ClosedDay = Today;
			if (c.State == CommissionStates.Open)
			{
				c.State = CommissionStates.Withdrawn;
				continue;
			}
			c.State = CommissionStates.Expired;
			c.PenaltyPoints = CommissionRules.ExpiryPenalty;
			if (c.Taker == 0)
			{
				Expired(c);
			}
			else
			{
				// 扣分落在接下的人身上；他不在线就算了。
				Net?.ToFarmer(c.Taker, ExpiredOp, new Request(c.Id));
			}
			_log.Info($"委托 {c.Id} 过期了（{c.Poster} -{CommissionRules.ExpiryPenalty}）。");
		}
		Version++;
	}

	private static void Expired(Commission c)
	{
		ChangeFriendship(c.Poster, -CommissionRules.ExpiryPenalty);
		Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(Tr.Get("commission.expired", "{{npc}}的委托过期了，{{npc}}有些失望。", ("npc", NpcName(c.Poster)))), HUDMessage.error_type));
	}

	private static void ChangeFriendship(string npc, int points)
	{
		if (Game1.player != null)
		{
			Relationships.ChangeFriendship(Game1.player, npc, points);
		}
	}

	// ---------------- 贴 ----------------

	/// <summary>贴新委托：最多 count 条，板上没人接的不超过 4 条。kind、poster 为空时自动挑。</summary>
	public IReadOnlyList<Commission> PostNew(int count, string? kind, string? poster, string? item = null)
	{
		List<Commission> posted = new List<Commission>();
		if (Log is not CommissionLog log)
		{
			return posted;
		}
		Random rng = new Random(unchecked((int)Game1.uniqueIDForThisGame + Today * 7919 + log.NextNumber * 31));
		for (int i = 0; i < count && Open().Count < CommissionRules.MaxOpen; i++)
		{
			Commission? c = null;
			if (kind == null && poster == null && item == null
				&& !All().Any(x => CommissionStates.IsOpenOrActive(x.State) && CommissionChainRules.IsChained(x))
				&& rng.Next(100) < CommissionChainRules.ChainChancePercent)
			{
				c = TryBuildChain(log, rng);
			}
			for (int attempt = 0; attempt < 6 && c == null; attempt++)
			{
				c = TryBuild(log, rng, kind ?? CommissionRules.PickKind(rng), poster, realistic: kind == null, item);
			}
			if (c == null)
			{
				continue;
			}
			log.Items.Add(c);
			posted.Add(c);
			_log.Info($"贴出委托 {c.Id}：{c.Kind} {c.ItemId}×{c.Count} {c.Location}，{c.Poster}，{c.RewardGold}g，到第 {c.LastDay} 天。");
			RequestText(c);
		}
		if (posted.Count > 0)
		{
			Changed();
		}
		return posted;
	}

	/// <summary>手动或调试直接贴出一条连环委托。</summary>
	public Commission? PostChainNow(string? season = null, int minSteps = 2)
	{
		if (Log is not CommissionLog log)
		{
			return null;
		}
		Random rng = new Random(unchecked((int)Game1.uniqueIDForThisGame + Today * 7919 + log.NextNumber * 31));
		Commission? c = TryBuildChain(log, rng, realistic: false, seasonOverride: season, minSteps: minSteps);
		if (c == null && minSteps > 2)
		{
			c = TryBuildChain(log, rng, realistic: false, seasonOverride: season, minSteps: 2);
		}
		if (c == null)
		{
			return null;
		}
		log.Items.Add(c);
		_log.Info($"贴出连环委托 {c.Id}（{c.ChainTitle} {c.ChainStep}/{c.ChainTotal}）：{c.Kind} {c.ItemId}×{c.Count} {c.Location}，{c.Poster}，{c.RewardGold}g，到第 {c.LastDay} 天。");
		RequestText(c);
		Changed();
		return c;
	}

	private Commission? TryBuildChain(CommissionLog log, Random rng, bool realistic = true, string? seasonOverride = null, int minSteps = 2)
	{
		string season = string.IsNullOrWhiteSpace(seasonOverride) ? (Game1.currentSeason ?? "spring") : seasonOverride.Trim().ToLowerInvariant();
		HashSet<string> busy = new HashSet<string>(All().Where(c => CommissionStates.IsOpenOrActive(c.State)).Select(c => c.Poster), StringComparer.OrdinalIgnoreCase);
		IReadOnlyList<CropInfo> crops = _market.MarketCrops();
		int depth = Game1.player?.deepestMineLevel ?? 0;
		List<(CommissionChainRules.ChainTemplate Template, string Poster, string Title)> vanillaCandidates = new();
		foreach (CommissionChainRules.ChainTemplate tmpl in CommissionChainRules.AllTemplates)
		{
			if (!TemplateMatchesSeasonAndLength(tmpl, season, seasonOverride, minSteps))
			{
				continue;
			}
			string poster = tmpl.PreferredPoster;
			NPC? npc = Game1.getCharacterFromName(poster);
			if (!IsEligibleChainPoster(npc, busy) || !ValidateChainSteps(tmpl, poster, crops, depth, realistic))
			{
				continue;
			}
			vanillaCandidates.Add((tmpl, poster, tmpl.Title));
		}

		List<(CommissionChainRules.ChainTemplate Template, string Poster, string Title)> customCandidates = new();
		List<CommissionChainRules.ChainTemplate> validFlexible = CommissionChainRules.FlexibleTemplates
			.Where(t => CommissionChainRules.IsOutdoorSafe(t)
				&& TemplateMatchesSeasonAndLength(t, season, seasonOverride, minSteps)
				&& ValidateChainSteps(t, "", crops, depth, realistic))
			.ToList();
		if (validFlexible.Count > 0)
		{
			foreach (NPC npc in Utility.getAllVillagers())
			{
				if (!IsEligibleChainPoster(npc, busy) || !IsManagedCustomNpc(npc!.Name))
				{
					continue;
				}
				string? occ = Field(npc.Name, PersonaResolver.OwnPrefix + "Occupation");
				string? role = Field(npc.Name, PersonaResolver.OwnPrefix + "Role");
				List<CommissionChainRules.ChainTemplate> matched = validFlexible
					.Where(t => t.Steps.Any(s => CommissionRules.PrefersKind(s.Kind, occ, role)))
					.ToList();
				List<CommissionChainRules.ChainTemplate> pool = matched.Count > 0 ? matched : validFlexible;
				CommissionChainRules.ChainTemplate chosen = pool[rng.Next(pool.Count)];
				string title = $"{NpcName(npc.Name)} · {CommissionRules.Headline(chosen.Steps[0].Kind)}";
				customCandidates.Add((chosen, npc.Name, title));
			}
		}

		if (vanillaCandidates.Count == 0 && customCandidates.Count == 0)
		{
			return null;
		}
		var pickedEntry = customCandidates.Count > 0 && (vanillaCandidates.Count == 0 || rng.Next(100) < 40)
			? customCandidates[rng.Next(customCandidates.Count)]
			: vanillaCandidates[rng.Next(vanillaCandidates.Count)];
		CommissionChainRules.ChainTemplate picked = pickedEntry.Template;
		string p = pickedEntry.Poster;
		string chainTitle = string.IsNullOrWhiteSpace(pickedEntry.Title)
			? $"{NpcName(p)} · {CommissionRules.Headline(picked.Steps[0].Kind)}"
			: pickedEntry.Title;
		List<CommissionStage> stages = new List<CommissionStage>(picked.Steps.Count);
		foreach (var step in picked.Steps)
		{
			string itemId = CommissionKinds.NeedsItems(step.Kind) ? (ItemRegistry.QualifyItemId(step.ItemId) ?? step.ItemId) : "";
			int count = CommissionKinds.NeedsItems(step.Kind) ? rng.Next(step.MinCount, step.MaxCount + 1) : 1;
			if (step.Kind == CommissionKinds.Gather && step.MinCount >= 15)
			{
				count = CommissionRules.RoundMaterial(count, step.MinCount);
			}
			string location = step.Kind == CommissionKinds.Visit ? (VisitLocation(p) ?? "") : "";
			int price = itemId.Length > 0 ? BasePrice(itemId) : 0;
			int gold = step.Kind switch
			{
				CommissionKinds.Deliver => CommissionRules.Reward(Math.Max(5, price) * count, 1.6, 150),
				CommissionKinds.Gather => CommissionRules.GatherReward(price, count),
				CommissionKinds.Mine => CommissionRules.MineReward(CommissionRules.MineGoods.FirstOrDefault(m => string.Equals(m.Id, itemId, StringComparison.OrdinalIgnoreCase))?.Unit ?? 20, price, count),
				CommissionKinds.Visit => CommissionRules.VisitReward(rng),
				_ => 150
			};
			string itemName = itemId.Length > 0 ? TextTools.CleanForGame(ItemRegistry.GetData(itemId)?.DisplayName ?? itemId) : "";
			stages.Add(new CommissionStage
			{
				Kind = step.Kind,
				Poster = p,
				ItemId = itemId,
				Count = count,
				Location = location,
				RewardGold = Math.Min(CommissionRules.MaxGold, gold),
				Text = !string.IsNullOrWhiteSpace(step.PromptNote) ? step.PromptNote : CommissionRules.TemplateText(step.Kind, itemName)
			});
		}
		CommissionStage s0 = stages[0];
		int days = rng.Next(3, 6);
		return new Commission
		{
			Id = "c" + log.NextNumber++,
			Kind = s0.Kind,
			Poster = s0.Poster,
			ItemId = s0.ItemId,
			Count = s0.Count,
			Location = s0.Location,
			RewardGold = s0.RewardGold,
			RewardFriendship = s0.Kind == CommissionKinds.Visit ? CommissionRules.VisitFriendship : CommissionRules.ItemFriendship,
			PostedDay = Today,
			LastDay = Today + days - 1,
			State = CommissionStates.Open,
			Text = s0.Text,
			ChainId = picked.Id,
			ChainTitle = chainTitle,
			ChainStep = 1,
			ChainTotal = stages.Count,
			NextSteps = stages.Skip(1).ToList()
		};
	}

	private static bool TemplateMatchesSeasonAndLength(CommissionChainRules.ChainTemplate tmpl, string season, string? seasonOverride, int minSteps)
	{
		if (tmpl.Steps.Count < Math.Max(2, minSteps))
		{
			return false;
		}
		if (tmpl.SeasonFilter.Length > 0)
		{
			if (Game1.dayOfMonth > 24 && string.IsNullOrEmpty(seasonOverride))
			{
				return false;
			}
			if (!string.Equals(tmpl.SeasonFilter, season, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
		}
		return true;
	}

	private bool IsEligibleChainPoster(NPC? npc, HashSet<string> busy)
		=> npc != null
		&& npc.IsVillager
		&& npc.CanSocialize
		&& !npc.IsInvisible
		&& !NpcBusy.IsStandIn(npc)
		&& _npcEnabled(npc.Name)
		&& !ChildSafety.IsChild(npc.Name, npc.Age)
		&& !CommissionRules.RemotePosters.Contains(npc.Name)
		&& !busy.Contains(npc.Name);

	private bool ValidateChainSteps(CommissionChainRules.ChainTemplate tmpl, string poster, IReadOnlyList<CropInfo> crops, int depth, bool realistic)
	{
		foreach (var step in tmpl.Steps)
		{
			if (CommissionKinds.NeedsItems(step.Kind))
			{
				StardewValley.ItemTypeDefinitions.ParsedItemData? data = ItemRegistry.GetData(step.ItemId);
				if (data == null || data.IsErrorItem)
				{
					return false;
				}
				if (realistic && step.Kind == CommissionKinds.Deliver)
				{
					string? qid = ItemRegistry.QualifyItemId(step.ItemId) ?? step.ItemId;
					CropInfo? crop = crops.FirstOrDefault(c => string.Equals(c.HarvestItemId, qid, StringComparison.OrdinalIgnoreCase));
					if (crop == null || !CommissionRules.RealisticCrop(Game1.year, Game1.dayOfMonth, crop.IsFruitTree, crop.DaysToGrow))
					{
						return false;
					}
				}
				if (realistic && step.Kind == CommissionKinds.Mine
					&& CommissionRules.MineGoods.FirstOrDefault(m => string.Equals(m.Id, step.ItemId, StringComparison.OrdinalIgnoreCase)) is MineGood mg
					&& depth < mg.Level)
				{
					return false;
				}
			}
			else if (step.Kind == CommissionKinds.Visit)
			{
				if (string.IsNullOrWhiteSpace(poster))
				{
					return false;
				}
				string? home = VisitLocation(poster);
				if (home == null || (realistic && !CanEnterHome(poster, home)))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static string? Field(string npc, string key) =>
		Game1.characterData != null && Game1.characterData.TryGetValue(npc, out var data) && data?.CustomFields != null && data.CustomFields.TryGetValue(key, out string? v) ? v : null;

	private static bool IsManagedCustomNpc(string? npc) =>
		!string.IsNullOrWhiteSpace(npc)
		&& (npc.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(Field(npc, PersonaResolver.OwnPrefix + "Managed"), "true", StringComparison.OrdinalIgnoreCase));

	/// <param name="realistic">自动贴的为 true：第一年只要到今天已经能收的作物，开档几天不会要花椰菜、樱桃。</param>
	private Commission? TryBuild(CommissionLog log, Random rng, string kind, string? forcedPoster, bool realistic, string? forcedItem = null)
	{
		string season = Game1.currentSeason ?? "spring";
		string itemId = "";
		int count = 1;
		int gold;
		switch (kind)
		{
			case CommissionKinds.Deliver:
			{
				List<string> crops = _market.MarketCrops()
					.Where(c => c.Seasons.Contains(season) && !CommissionRules.NotTownGrown.Contains(c.HarvestItemId) && (!realistic || CommissionRules.RealisticCrop(Game1.year, Game1.dayOfMonth, c.IsFruitTree, c.DaysToGrow)))
					.Select(c => c.HarvestItemId).ToList();
				if (forcedItem != null)
				{
					crops = ItemRegistry.GetData(forcedItem) != null ? new List<string> { ItemRegistry.QualifyItemId(forcedItem) } : new List<string>();
				}
				if (crops.Count == 0)
				{
					return null;
				}
				List<string> hot = (_market.State?.HotItems ?? new List<string>()).Where(crops.Contains).ToList();
				itemId = hot.Count > 0 && rng.Next(100) < 40 ? hot[rng.Next(hot.Count)] : crops[rng.Next(crops.Count)];
				int price = BasePrice(itemId);
				count = CommissionRules.DeliverCount(price);
				gold = CommissionRules.DeliverReward(price);
				break;
			}
			case CommissionKinds.Gather:
			{
				if (rng.Next(100) < 60 && CommissionRules.Forage.TryGetValue(season, out string[]? pool))
				{
					itemId = pool[rng.Next(pool.Length)];
					count = rng.Next(2, 6);
				}
				else
				{
					(string id, int min, int max) = CommissionRules.Materials[rng.Next(CommissionRules.Materials.Count)];
					itemId = id;
					count = CommissionRules.RoundMaterial(rng.Next(min, max + 1), min);
				}
				gold = CommissionRules.GatherReward(BasePrice(itemId), count);
				break;
			}
			case CommissionKinds.Mine:
			{
				int depth = Game1.player?.deepestMineLevel ?? 0;
				List<MineGood> goods = CommissionRules.MineGoods.Where(g => depth >= g.Level).ToList();
				if (goods.Count == 0)
				{
					return null;
				}
				MineGood g = goods[rng.Next(goods.Count)];
				itemId = g.Id;
				count = rng.Next(g.Min, g.Max + 1);
				gold = CommissionRules.MineReward(g.Unit, BasePrice(itemId), count);
				break;
			}
			case CommissionKinds.Visit:
				gold = CommissionRules.VisitReward(rng);
				break;
			default:
				return null;
		}
		string? poster = forcedPoster ?? PickPoster(rng, kind, realistic);
		if (poster == null)
		{
			return null;
		}
		string location = "";
		if (kind == CommissionKinds.Visit)
		{
			location = VisitLocation(poster) ?? "";
			if (location.Length == 0)
			{
				return null;
			}
		}
		if (All().Any(c => CommissionStates.IsOpenOrActive(c.State) && (c.Poster == poster || (itemId.Length > 0 && c.ItemId == itemId))))
		{
			return null;
		}
		int days = rng.Next(2, 5);
		Commission made = new Commission
		{
			Id = "c" + log.NextNumber++,
			Kind = kind,
			Poster = poster,
			ItemId = itemId,
			Count = count,
			Location = location,
			RewardGold = Math.Min(CommissionRules.MaxGold, gold),
			RewardFriendship = kind == CommissionKinds.Visit ? CommissionRules.VisitFriendship : CommissionRules.ItemFriendship,
			PostedDay = Today,
			LastDay = Today + days - 1,
			State = CommissionStates.Open
		};
		made.Text = CommissionRules.TemplateText(kind, ItemName(made));
		return made;
	}

	public static int BasePrice(string itemId) => Game1.objectData != null && Game1.objectData.TryGetValue(itemId.Replace("(O)", ""), out StardewValley.GameData.Objects.ObjectData? data) ? data.Price : 0;

	/// <summary>你进得去他家吗：法师塔要看过初见事件，单独的卧室要 2 心。</summary>
	private static bool CanEnterHome(string npc, string home)
	{
		Farmer? player = Game1.player;
		if (player == null)
		{
			return false;
		}
		if (home.Equals("WizardHouse", StringComparison.OrdinalIgnoreCase) && !player.eventsSeen.Contains("112"))
		{
			return false;
		}
		bool needsTwoHearts = home.EndsWith("Room", StringComparison.OrdinalIgnoreCase)
			|| home.Equals("LeahHouse", StringComparison.OrdinalIgnoreCase)
			|| home.Equals("ElliottHouse", StringComparison.OrdinalIgnoreCase);
		return !needsTwoHearts || (player.friendshipData.TryGetValue(npc, out Friendship? f) && f.Points >= 500);
	}

	/// <summary>开启的、能社交的成年人；偏好名单 70%（含职业/定位匹配的自创 NPC）。</summary>
	private string? PickPoster(Random rng, string kind, bool realistic)
	{
		HashSet<string> busy = new HashSet<string>(All().Where(c => CommissionStates.IsOpenOrActive(c.State)).Select(c => c.Poster), StringComparer.OrdinalIgnoreCase);
		List<string> eligible = new List<string>();
		List<string> customEligible = new List<string>();
		List<string> customPref = new List<string>();
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc == null || !npc.IsVillager || !npc.CanSocialize || npc.IsInvisible || NpcBusy.IsStandIn(npc) || CommissionRules.RemotePosters.Contains(npc.Name) || busy.Contains(npc.Name) || ChildSafety.IsChild(npc.Name, npc.Age) || !_npcEnabled(npc.Name))
			{
				continue;
			}
			if (kind == CommissionKinds.Visit && (VisitLocation(npc.Name) is not string home || (realistic && !CanEnterHome(npc.Name, home))))
			{
				continue;
			}
			eligible.Add(npc.Name);
			if (IsManagedCustomNpc(npc.Name))
			{
				customEligible.Add(npc.Name);
				if (CommissionRules.PrefersKind(kind, Field(npc.Name, PersonaResolver.OwnPrefix + "Occupation"), Field(npc.Name, PersonaResolver.OwnPrefix + "Role")))
				{
					customPref.Add(npc.Name);
				}
			}
		}
		if (eligible.Count == 0)
		{
			return null;
		}
		IReadOnlyList<string> preferred = kind switch
		{
			CommissionKinds.Mine => CommissionRules.PreferredMine,
			CommissionKinds.Gather => CommissionRules.PreferredGather,
			CommissionKinds.Deliver => CommissionRules.PreferredDeliver,
			_ => Array.Empty<string>()
		};
		List<string> pref = preferred.Where(p => eligible.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
		foreach (string cp in customPref)
		{
			if (!pref.Contains(cp, StringComparer.OrdinalIgnoreCase))
			{
				pref.Add(cp);
			}
		}
		if (pref.Count > 0 && rng.Next(100) < 70)
		{
			return customPref.Count > 0 && rng.Next(100) < 35
				? customPref[rng.Next(customPref.Count)]
				: pref[rng.Next(pref.Count)];
		}
		return customEligible.Count > 0 && rng.Next(100) < 25
			? customEligible[rng.Next(customEligible.Count)]
			: eligible[rng.Next(eligible.Count)];
	}

	/// <summary>拜访的地点：发布者的家（室内、存在、不是农舍）。</summary>
	private string? VisitLocation(string npc)
	{
		NpcHomeInfo? home = _eco.Home(npc);
		if (home == null || !home.LocationExists || home.Source == "spouse" || home.Location.Contains("FarmHouse", StringComparison.OrdinalIgnoreCase) || home.Location.Contains("WarpRoom", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		GameLocation? loc = Game1.getLocationFromName(home.Location);
		return loc == null || loc.IsOutdoors ? null : home.Location;
	}

	private static bool StillValid(Commission c)
	{
		if (!StepValid(c.Poster, c.Kind, c.ItemId, c.Location))
		{
			return false;
		}
		if (c.NextSteps != null)
		{
			foreach (CommissionStage step in c.NextSteps)
			{
				if (!StepValid(step.Poster, step.Kind, step.ItemId, step.Location))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static bool StepValid(string poster, string kind, string itemId, string location)
	{
		if (Game1.getCharacterFromName(poster) == null)
		{
			return false;
		}
		if (CommissionKinds.NeedsItems(kind))
		{
			StardewValley.ItemTypeDefinitions.ParsedItemData? data = ItemRegistry.GetData(itemId);
			return data != null && !data.IsErrorItem;
		}
		return Game1.getLocationFromName(location) != null;
	}

	// ---------------- 文字 ----------------

	public static string NpcName(string npc)
	{
		string name = TextTools.CleanForGame(Game1.getCharacterFromName(npc)?.displayName ?? "");
		return name.Length > 0 ? name : npc;
	}

	public static string ItemName(Commission c) => c.ItemId.Length == 0 ? "" : TextTools.CleanForGame(ItemRegistry.GetData(c.ItemId)?.DisplayName ?? c.ItemId);

	public static string TaskLine(Commission c) => CommissionRules.TaskLine(c, NpcName(c.Poster), ItemName(c));

	/// <summary>后台让 AI 用发布者的口吻写板上的话；原版连环委托保留编排好的故事台词，自创连环与普通委托由 AI 改写，不合格就留模板。</summary>
	private void RequestText(Commission c)
	{
		IAiSender? ai = Ai;
		bool keepFixedChainNote = CommissionChainRules.IsChained(c)
			&& !c.ChainId.StartsWith("custom_", StringComparison.OrdinalIgnoreCase)
			&& !string.IsNullOrWhiteSpace(c.Text);
		if (ai == null || !_config().AiOn || keepFixedChainNote)
		{
			return;
		}
		string id = c.Id;
		int count = c.Count;
		string system = CommissionRules.NoteSystem(Language?.Invoke() ?? "中文", NpcName(c.Poster), Personality?.Invoke(c.Poster) ?? "", Game1.currentSeason ?? "spring", c.Kind, ItemName(c), count);
		string user = CommissionRules.NoteUser(NpcName(c.Poster));
		Task.Run(async () =>
		{
			string? text = null;
			try
			{
				AiResult r = await ai.SendAsync(new ChatRequest(NoteRequest, system, user, 2048, 0.9)).ConfigureAwait(false);
				text = r.Ok ? r.Text?.Trim() : null;
			}
			catch (Exception ex)
			{
				_log.Debug("委托：AI 没写成板上的话，用模板：" + ex.Message);
			}
			(string? clean, string thanks) = CommissionRules.ParseNote(text, count);
			if (clean == null)
			{
				return;
			}
			MainThread.Run(() =>
			{
				Commission? live = Find(id);
				if (live != null && CommissionStates.IsOpenOrActive(live.State))
				{
					live.Text = clean;
					live.TextByAi = true;
					live.Thanks = thanks;
					Changed();
				}
			});
		});
	}

	public string PromptBlock(string npc)
	{
		if (Log == null || !Enabled)
		{
			return "";
		}
		return CommissionRules.PromptBlock(All().Where(c => string.Equals(c.Poster, npc, StringComparison.OrdinalIgnoreCase) && CommissionRules.InPrompt(c, Today)), Today, ItemName);
	}

	private void Changed()
	{
		Version++;
		MarkDirty();
	}

	private void MarkDirty() => _store()?.MarkDirty(CommissionLog.Path);

	// ---------------- 调试 ----------------

	public string Command(string[] args, Func<string, object, string> write)
	{
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "dump";
		switch (sub)
		{
			case "post":
			{
				IReadOnlyList<Commission> posted = PostNew(1, args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null, args.Length > 3 ? args[3] : null);
				return posted.Count == 0 ? "没贴成（板上满了或者凑不出）" : "贴了 " + string.Join("、", posted.Select(c => $"{c.Id} {c.Kind} {c.Poster} {c.ItemId}×{c.Count} {c.RewardGold}g"));
			}
			case "chain":
			{
				Commission? c = PostChainNow(args.Length > 1 ? args[1] : null);
				return c == null ? "没贴成连环委托（当前季节没有可用模板或发布者正忙）" : $"贴了连环委托 {c.Id}「{c.ChainTitle}」第 {c.ChainStep}/{c.ChainTotal} 步：{c.Kind} {c.Poster} {c.ItemId}×{c.Count} {c.RewardGold}g";
			}
			case "accept" when args.Length > 1:
				Accept(args[1], (_, message) => _log.Info("委托：" + message));
				return Net?.Linked == true ? "问房主了。" : "";
			case "abandon" when args.Length > 1:
				Abandon(args[1], (_, message) => _log.Info("委托：" + message));
				return Net?.Linked == true ? "问房主了。" : "";
			case "expire" when args.Length > 1:
			{
				Commission? c = Find(args[1]);
				if (c == null)
				{
					return "没有这条";
				}
				c.LastDay = Today - 1;
				Changed();
				return "下次换天就过期";
			}
			case "clear":
				Log?.Items.Clear();
				Changed();
				return "清空了";
			default:
				return write("commissions.json", new { enabled = Enabled, today = Today, money = Game1.player?.Money, items = All() });
		}
	}
}
