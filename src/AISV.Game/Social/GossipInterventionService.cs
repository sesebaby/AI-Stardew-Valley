using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.News;
using AISV.Core.Persona;
using AISV.Core.Social.Drama;
using AISV.Core.Social.Gossip;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.TokenizableStrings;

namespace AISV.Game.Social;

/// <summary>
/// 八卦干预服务：当面澄清、花 500g 在《鹈鹕镇周报》发声明、借流言反击（每日限 1 次）。
/// 所有持久化文档每次动态经 <c>_store()?.Get(...)</c> 读取，不在实例字段缓存；联机时由房主权威结算。
/// </summary>
public sealed class GossipInterventionService
{
	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly SocialSystem _social;

	private readonly ILog _log;

	private readonly Action<string>? _notify;

	private readonly Action<string, StardustKind>? _spark;

	private readonly Func<string, bool> _npcEnabled;

	public GossipInterventionService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		SocialSystem social,
		ILog log,
		Action<string>? notify = null,
		Action<string, StardustKind>? spark = null,
		Func<string, bool>? npcEnabled = null)
	{
		_config = config;
		_store = store;
		_social = social;
		_log = log;
		_notify = notify;
		_spark = spark;
		_npcEnabled = npcEnabled ?? (_ => true);
	}

	public NetSync? Net { get; set; }

	public int Version { get; private set; }

	public bool Enabled => _config() is { ModOn: true, RumorsOn: true };

	public WeeklyNewsDeskData? Desk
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

	public void Touch() => Version++;

	public void WireNet(NetSync net)
	{
		Net = net;
		net.On<NetOps.GossipInterveneRequest>(NetOps.GossipIntervene, (_, req) => Context.IsMainPlayer ? HandleRemote(req) : null);
		net.Synced += Touch;
	}

	/// <summary>返回八卦条目的稳定键值（优先用已有 Key/Topic，普通日常八卦按出生日与内容生成确定性键）。</summary>
	public static string KeyOf(GossipEntry e)
	{
		if (!string.IsNullOrWhiteSpace(e.Key))
		{
			return e.Key.Trim();
		}
		if (!string.IsNullOrWhiteSpace(e.Topic))
		{
			return e.Topic.Trim();
		}
		uint hash = StableHash($"{e.Year}|{e.Season}|{e.Day}|{e.StartedBy}|{e.Fact}");
		return $"daily:{e.Year}-{e.Season}-{e.Day}:{hash:X8}";
	}

	/// <summary>在 PromptList 与 FeedList 中查找指定键对应的八卦条目。</summary>
	public GossipEntry? FindEntry(string key)
	{
		if (string.IsNullOrWhiteSpace(key) || _store() == null)
		{
			return null;
		}
		string trimmed = key.Trim();
		IReadOnlyList<GossipEntry> feed = _social.Gossip.Feed();
		IReadOnlyList<GossipEntry> prompt = _social.Gossip.PromptEntries;
		return FindIn(feed, trimmed) ?? FindIn(prompt, trimmed);
	}

	public bool CanClarify(GossipEntry entry, string? targetNpc, out string reason)
	{
		if (!Enabled)
		{
			reason = Tr.Get("gossip.intervene.disabled", "八卦功能未开启。");
			return false;
		}
		if (entry == null || _store() == null || Game1.player == null)
		{
			reason = Tr.Get("gossip.intervene.notFound", "找不到这条八卦。");
			return false;
		}
		if (string.IsNullOrWhiteSpace(targetNpc))
		{
			reason = Tr.Get("gossip.intervene.noTarget", "请先选择一位要当面澄清的村民。");
			return false;
		}
		string npc = targetNpc.Trim();
		if (!_npcEnabled(npc))
		{
			reason = Tr.Get("gossip.intervene.noTarget", "请先选择一位要当面澄清的村民。");
			return false;
		}
		if (string.Equals(entry.Intervened, "statement", StringComparison.OrdinalIgnoreCase))
		{
			reason = Tr.Get("gossip.intervene.alreadyStatement", "这条八卦已经向周报递交过澄清声明了。");
			return false;
		}
		if (entry.ClarifiedNpcs != null && entry.ClarifiedNpcs.Any(n => string.Equals(n, npc, StringComparison.OrdinalIgnoreCase)))
		{
			reason = Tr.Get("gossip.intervene.alreadyClarified", "已经向{{npc}}当面澄清过这件事了。", ("npc", Display(npc)));
			return false;
		}
		reason = "";
		return true;
	}

	public bool CanBuyStatement(GossipEntry entry, out string reason)
	{
		if (!Enabled)
		{
			reason = Tr.Get("gossip.intervene.disabled", "八卦功能未开启。");
			return false;
		}
		if (!_config().GazetteOn)
		{
			reason = Tr.Get("gossip.intervene.gazetteOff", "《鹈鹕镇周报》未开启，无法刊登声明。");
			return false;
		}
		if (entry == null || Desk is not { } desk || Game1.player == null)
		{
			reason = Tr.Get("gossip.intervene.notFound", "找不到这条八卦。");
			return false;
		}
		string key = KeyOf(entry);
		bool already = string.Equals(entry.Intervened, "statement", StringComparison.OrdinalIgnoreCase)
			|| desk.PendingStatements.Any(s => string.Equals(s.GossipKey, key, StringComparison.OrdinalIgnoreCase));
		if (already)
		{
			reason = Tr.Get("gossip.intervene.alreadyStatement", "这条八卦已经向周报递交过澄清声明了。");
			return false;
		}
		if (Game1.player.Money < GossipIntervention.StatementCost)
		{
			reason = Tr.Get("gossip.intervene.noGold", "手头金币不够，刊登澄清声明需要 {{cost}}g。", ("cost", GossipIntervention.StatementCost));
			return false;
		}
		reason = "";
		return true;
	}

	public bool CanCounterRumor(GossipEntry entry, out string reason)
	{
		if (!Enabled)
		{
			reason = Tr.Get("gossip.intervene.disabled", "八卦功能未开启。");
			return false;
		}
		if (entry == null || Desk is not { } desk || Game1.player == null)
		{
			reason = Tr.Get("gossip.intervene.notFound", "找不到这条八卦。");
			return false;
		}
		int today = GameState.Today.TotalDays;
		if (desk.RecentCounterDays.Count(d => d == today) >= GossipIntervention.MaxCounterPerDay)
		{
			reason = Tr.Get("gossip.intervene.dailyCap", "今天已经借流言反击过一次了，明天再找机会吧。");
			return false;
		}
		if (entry.Intervened is "statement" or "countered" or "backfired")
		{
			reason = Tr.Get("gossip.intervene.alreadyCountered", "这条八卦已经处理过了，换一条再借势吧。");
			return false;
		}
		reason = "";
		return true;
	}

	/// <summary>向指定村民当面澄清一条八卦（按好感、在场与失真度掷骰）。</summary>
	public GossipInterventionOutcome Clarify(string gossipKey, string? targetNpc)
	{
		if (FindEntry(gossipKey) is not { } entry)
		{
			return Fail("not_found", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		if (!CanClarify(entry, targetNpc, out string reason))
		{
			return Fail("cannot_clarify", reason);
		}
		string npc = targetNpc!.Trim();
		int hearts = Math.Max(0, Game1.player?.getFriendshipHeartLevelForNPC(npc) ?? Relationships.RawHearts(npc));
		bool nearby = IsNpcNearby(npc);
		string key = KeyOf(entry);

		if (!Context.IsMainPlayer && Net?.Linked == true)
		{
			GossipInterventionOutcome predicted = GossipIntervention.ResolveClarify(key, hearts, nearby, GetRumorWarp(key, entry), GameState.Today.TotalDays, Game1.uniqueIDForThisGame, Display(npc));
			int appliedDelta = predicted.Ok ? predicted.FriendshipDelta : 0;
			if (appliedDelta != 0 && Game1.player != null)
			{
				Relationships.ChangeFriendship(Game1.player, npc, appliedDelta);
			}
			if (predicted.Ok)
			{
				Spark(npc, StardustKind.Bond);
			}
			Notify(predicted.Summary);
			Net.Ask<NetOps.GossipInterveneRequest, GossipInterventionOutcome>(
				NetOps.GossipIntervene,
				new NetOps.GossipInterveneRequest("clarify", key, npc, null, "", hearts, nearby, Game1.player?.Money ?? 0, Game1.player?.Name ?? ""),
				reply =>
				{
					int expectedDelta = reply is { Ok: true } ? reply.FriendshipDelta : 0;
					if (expectedDelta != appliedDelta && Game1.player != null)
					{
						Relationships.ChangeFriendship(Game1.player, npc, expectedDelta - appliedDelta);
					}
					if (!predicted.Ok && reply is { Ok: true })
					{
						Spark(npc, StardustKind.Bond);
					}
					if (reply != null && !string.Equals(reply.Summary, predicted.Summary, StringComparison.Ordinal))
					{
						Notify(reply.Summary);
					}
					Touch();
				});
			return predicted;
		}

		return ExecuteClarify(entry, key, npc, hearts, nearby, applyLocalPlayerEffects: true);
	}

	/// <summary>花 500g 在下期《鹈鹕镇周报》刊登八卦澄清声明，立刻大幅降温并停止继续传播。</summary>
	public GossipInterventionOutcome BuyPressStatement(string gossipKey, string customBody = "")
	{
		if (FindEntry(gossipKey) is not { } entry)
		{
			return Fail("not_found", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		if (!CanBuyStatement(entry, out string reason))
		{
			return Fail("cannot_statement", reason);
		}
		string key = KeyOf(entry);
		int gold = Game1.player?.Money ?? 0;

		if (!Context.IsMainPlayer && Net?.Linked == true)
		{
			GossipInterventionOutcome predicted = GossipIntervention.ResolvePressStatement(key, gold, IsStatementQueued(entry, key));
			if (!predicted.Ok)
			{
				Notify(predicted.Summary);
				return predicted;
			}
			if (Game1.player != null && predicted.GoldDelta != 0)
			{
				Game1.player.Money = Math.Max(0, Game1.player.Money + predicted.GoldDelta);
			}
			Notify(predicted.Summary);
			Net.Ask<NetOps.GossipInterveneRequest, GossipInterventionOutcome>(
				NetOps.GossipIntervene,
				new NetOps.GossipInterveneRequest("statement", key, null, null, customBody ?? "", 0, false, gold, Game1.player?.Name ?? ""),
				reply =>
				{
					if (reply is not { Ok: true })
					{
						if (Game1.player != null && predicted.GoldDelta < 0)
						{
							Game1.player.Money -= predicted.GoldDelta;
						}
						Notify(reply?.Summary ?? Tr.Get("news.net.noHost", "房主未响应，费用已退回。"));
					}
					Touch();
				});
			return predicted;
		}

		return ExecuteStatement(entry, key, customBody, gold, applyLocalGoldDeduction: true);
	}

	/// <summary>借镇上流言顺势反击（每天限 1 次）：可能替小超市造势，也可能翻车掉好感并留下一条新流言。</summary>
	public GossipInterventionOutcome CounterRumor(string gossipKey, CounterRumorAngle angle, string customLine = "")
	{
		if (FindEntry(gossipKey) is not { } entry)
		{
			return Fail("not_found", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		if (!CanCounterRumor(entry, out string reason))
		{
			return Fail("cannot_counter", reason);
		}
		string key = KeyOf(entry);
		string targetNpc = ResolveCounterTarget(entry, angle);
		int carrierHearts = Math.Max(0, Relationships.RawHearts(!string.IsNullOrWhiteSpace(entry.ToldBy) ? entry.ToldBy : targetNpc));

		if (!Context.IsMainPlayer && Net?.Linked == true)
		{
			WeeklyNewsDeskData? desk = Desk;
			int today = GameState.Today.TotalDays;
			int countersToday = desk?.RecentCounterDays.Count(d => d == today) ?? 0;
			int recentCounters = desk != null ? WeeklyNewsDesk.CountRecentCounters(desk, today, 7) : 0;
			bool fastAware = HasFastSpreaderAware(entry);
			GossipInterventionOutcome predicted = GossipIntervention.ResolveCounterRumor(key, angle, fastAware, recentCounters, carrierHearts, countersToday, today, Game1.uniqueIDForThisGame, Display(targetNpc));
			int appliedDelta = predicted.Backfired ? predicted.FriendshipDelta : 0;
			if (appliedDelta != 0 && Game1.player != null && !string.IsNullOrEmpty(targetNpc))
			{
				Relationships.ChangeFriendship(Game1.player, targetNpc, appliedDelta);
			}
			else if (predicted.Ok && !string.IsNullOrEmpty(targetNpc))
			{
				Spark(targetNpc, StardustKind.Bond);
			}
			Notify(predicted.Summary);
			Net.Ask<NetOps.GossipInterveneRequest, GossipInterventionOutcome>(
				NetOps.GossipIntervene,
				new NetOps.GossipInterveneRequest("counter", key, targetNpc, angle, customLine ?? "", carrierHearts, false, Game1.player?.Money ?? 0, Game1.player?.Name ?? ""),
				reply =>
				{
					int expectedDelta = reply is { Backfired: true } ? reply.FriendshipDelta : 0;
					if (expectedDelta != appliedDelta && Game1.player != null && !string.IsNullOrEmpty(targetNpc))
					{
						Relationships.ChangeFriendship(Game1.player, targetNpc, expectedDelta - appliedDelta);
					}
					if (!predicted.Ok && reply is { Ok: true } && !string.IsNullOrEmpty(targetNpc))
					{
						Spark(targetNpc, StardustKind.Bond);
					}
					if (reply != null && !string.Equals(reply.Summary, predicted.Summary, StringComparison.Ordinal))
					{
						Notify(reply.Summary);
					}
					Touch();
				});
			return predicted;
		}

		return ExecuteCounter(entry, key, angle, targetNpc, customLine, carrierHearts, Game1.player?.Name ?? "农夫", applyLocalPlayerEffects: true);
	}

	// ---------------- 房主端统一结算 ----------------

	private GossipInterventionOutcome HandleRemote(NetOps.GossipInterveneRequest req)
	{
		if (FindEntry(req.GossipKey) is not { } entry)
		{
			return Fail("not_found", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		string key = KeyOf(entry);
		switch ((req.Action ?? "").ToLowerInvariant())
		{
			case "clarify":
				if (!CanClarify(entry, req.TargetNpc, out string clarifyErr))
				{
					return Fail("cannot_clarify", clarifyErr);
				}
				return ExecuteClarify(entry, key, req.TargetNpc!.Trim(), req.Hearts, req.Nearby, applyLocalPlayerEffects: false);
			case "statement":
				return ExecuteStatement(entry, key, req.CustomText, req.PlayerGold, applyLocalGoldDeduction: false);
			case "counter":
				if (!CanCounterRumor(entry, out string counterErr))
				{
					return Fail("cannot_counter", counterErr);
				}
				CounterRumorAngle angle = req.Angle ?? CounterRumorAngle.ShiftFocus;
				string targetNpc = string.IsNullOrWhiteSpace(req.TargetNpc) || !IsSafeAdultTarget(req.TargetNpc)
					? ResolveCounterTarget(entry, angle)
					: req.TargetNpc.Trim();
				return ExecuteCounter(entry, key, angle, targetNpc, req.CustomText, req.Hearts, string.IsNullOrWhiteSpace(req.FarmerName) ? "农夫" : req.FarmerName, applyLocalPlayerEffects: false);
			default:
				return Fail("unknown_action", "未知的八卦干预操作。");
		}
	}

	private GossipInterventionOutcome ExecuteClarify(GossipEntry entry, string key, string npc, int hearts, bool nearby, bool applyLocalPlayerEffects)
	{
		int today = GameState.Today.TotalDays;
		float warp = GetRumorWarp(key, entry);
		GossipInterventionOutcome outcome = GossipIntervention.ResolveClarify(key, hearts, nearby, warp, today, Game1.uniqueIDForThisGame, Display(npc));
		if (outcome.Ok)
		{
			MutateMatchingEntries(entry, e =>
			{
				e.ClarifiedNpcs ??= new List<string>();
				if (!e.ClarifiedNpcs.Any(n => string.Equals(n, npc, StringComparison.OrdinalIgnoreCase)))
				{
					e.ClarifiedNpcs.Add(npc);
				}
				if (string.IsNullOrWhiteSpace(e.Intervened))
				{
					e.Intervened = "clarified";
					e.IntervenedDay = today;
				}
			});
			CoolMatchingRumor(key, entry, heatMult: 0.65f, warpMult: 0.70f, believabilityMult: 0.75f, opinionRecovery: 4);
			if (applyLocalPlayerEffects && outcome.FriendshipDelta != 0 && Game1.player != null)
			{
				Relationships.ChangeFriendship(Game1.player, npc, outcome.FriendshipDelta);
			}
			_social.RecordLedgerEvent("gossip_clarify", outcome.Summary, new[] { npc }, null, GameState.Today, importance: 0.55f);
			if (applyLocalPlayerEffects)
			{
				Spark(npc, StardustKind.Bond);
			}
		}
		if (applyLocalPlayerEffects)
		{
			Notify(outcome.Summary);
		}
		Version++;
		return outcome;
	}

	private GossipInterventionOutcome ExecuteStatement(GossipEntry entry, string key, string customBody, int playerGold, bool applyLocalGoldDeduction)
	{
		if (!Enabled || !_config().GazetteOn)
		{
			return Fail("disabled", Tr.Get("gossip.intervene.gazetteOff", "《鹈鹕镇周报》未开启，无法刊登声明。"));
		}
		if (Desk is not { } desk)
		{
			return Fail("no_save", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		int today = GameState.Today.TotalDays;
		GossipInterventionOutcome outcome = GossipIntervention.ResolvePressStatement(key, playerGold, IsStatementQueued(entry, key));
		if (!outcome.Ok)
		{
			if (applyLocalGoldDeduction)
			{
				Notify(outcome.Summary);
			}
			return outcome;
		}
		if (applyLocalGoldDeduction && Game1.player != null && outcome.GoldDelta != 0)
		{
			Game1.player.Money = Math.Max(0, Game1.player.Money + outcome.GoldDelta);
		}
		string snippet = TrimText(string.IsNullOrWhiteSpace(entry.Rumor) ? entry.Fact : entry.Rumor, 48);
		string title = !string.IsNullOrWhiteSpace(entry.StartedBy)
			? Tr.Get("news.statement.titleWithNpc", "关于{{npc}}近况的澄清声明", ("npc", Display(entry.StartedBy)))
			: Tr.Get("news.statement.title", "关于近期传闻的澄清声明");
		string body = !string.IsNullOrWhiteSpace(customBody)
			? WeeklyNewsRules.CleanForPaper(customBody.Trim())
			: Tr.Get("news.statement.defaultBody", "针对近日镇上流传的“{{fact}}”，特此在《鹈鹕镇周报》声明：传闻与事实存在出入，望各位乡邻勿再以讹传讹。", ("fact", snippet));
		desk.PendingStatements.Add(new WeeklyStatement
		{
			GossipKey = key,
			Title = WeeklyNewsRules.CleanForPaper(title),
			Body = body,
			PaidGold = GossipIntervention.StatementCost,
			QueuedDay = today
		});
		_store()?.MarkDirty(WeeklyNewsDesk.Path);

		MutateMatchingEntries(entry, e =>
		{
			e.Intervened = "statement";
			e.IntervenedDay = today;
			e.HopsLeft = 0;
		});
		CoolMatchingRumor(key, entry, heatMult: 0.25f, warpMult: 0.30f, believabilityMult: 0.30f, opinionRecovery: 10);

		List<string> who = entry.Involved.Where(n => !string.IsNullOrWhiteSpace(n) && _npcEnabled(n.Trim())).Select(n => n.Trim()).ToList();
		if (who.Count == 0 && !string.IsNullOrWhiteSpace(entry.StartedBy) && _npcEnabled(entry.StartedBy.Trim()))
		{
			who.Add(entry.StartedBy.Trim());
		}
		if (who.Count == 0)
		{
			string fallback = PickSafeAdultFallback();
			if (!string.IsNullOrEmpty(fallback))
			{
				who.Add(fallback);
			}
		}
		_social.RecordLedgerEvent("gossip_statement", outcome.Summary, who, null, GameState.Today, importance: 0.65f);

		Version++;
		if (applyLocalGoldDeduction)
		{
			Notify(outcome.Summary);
		}
		return outcome;
	}

	private GossipInterventionOutcome ExecuteCounter(
		GossipEntry entry,
		string key,
		CounterRumorAngle angle,
		string targetNpc,
		string customLine,
		int carrierHearts,
		string farmerName,
		bool applyLocalPlayerEffects)
	{
		if (Desk is not { } desk)
		{
			return Fail("no_save", Tr.Get("gossip.intervene.notFound", "找不到这条八卦。"));
		}
		GameDate date = GameState.Today;
		int today = date.TotalDays;
		int countersToday = desk.RecentCounterDays.Count(d => d == today);
		int recentCounters = WeeklyNewsDesk.CountRecentCounters(desk, today, 7);
		bool fastAware = HasFastSpreaderAware(entry);
		GossipInterventionOutcome outcome = GossipIntervention.ResolveCounterRumor(
			key,
			angle,
			fastAware,
			recentCounters,
			carrierHearts,
			countersToday,
			today,
			Game1.uniqueIDForThisGame,
			Display(targetNpc));

		if (outcome.Code == "daily_cap")
		{
			if (applyLocalPlayerEffects)
			{
				Notify(outcome.Summary);
			}
			return outcome;
		}

		WeeklyNewsDesk.RecordCounterDay(desk, today);

		if (outcome.Ok)
		{
			MutateMatchingEntries(entry, e =>
			{
				e.Intervened = "countered";
				e.IntervenedDay = today;
			});
			CoolMatchingRumor(key, entry, heatMult: 0.55f, warpMult: 0.80f, believabilityMult: 0.70f, opinionRecovery: 3);

			string line = !string.IsNullOrWhiteSpace(customLine)
				? customLine.Trim()
				: DefaultCounterLine(angle, Display(targetNpc), farmerName);
			string speaker = IsSafeAdultTarget(targetNpc) ? targetNpc.Trim() : PickSafeAdultFallback();
			if (!string.IsNullOrEmpty(speaker))
			{
				_social.Gossip.AddAuthored(line, line, speaker, "counter_rumor", key, lifetimeDays: 5, date);
			}

			if (angle == CounterRumorAngle.PromoteMart)
			{
				desk.MartAdBoostUntilDay = Math.Max(desk.MartAdBoostUntilDay, today + 2);
			}
			if (!string.IsNullOrEmpty(speaker))
			{
				_social.RecordLedgerEvent("gossip_counter", outcome.Summary, new[] { speaker }, null, date, importance: 0.6f);
				if (applyLocalPlayerEffects)
				{
					Spark(speaker, StardustKind.Bond);
				}
			}
		}
		else if (outcome.Backfired)
		{
			MutateMatchingEntries(entry, e =>
			{
				e.Intervened = "backfired";
				e.IntervenedDay = today;
			});
			string backfireLine = Tr.Get("gossip.intervene.backfireGossip", "听说{{farmer}}想借着镇上的传闻顺水推舟，结果露了马脚。", ("farmer", farmerName));
			string speaker = IsSafeAdultTarget(targetNpc) ? targetNpc.Trim() : PickSafeAdultFallback();
			if (!string.IsNullOrEmpty(speaker))
			{
				_social.Gossip.AddAuthored(backfireLine, backfireLine, speaker, "counter_backfire", key, lifetimeDays: 5, date);
				if (applyLocalPlayerEffects && outcome.FriendshipDelta != 0 && Game1.player != null)
				{
					Relationships.ChangeFriendship(Game1.player, speaker, outcome.FriendshipDelta);
				}
				_social.Drama.ApplyCounterBackfire(speaker, entry.Fact, today);
				_social.RecordLedgerEvent("gossip_backfire", outcome.Summary, new[] { speaker }, null, date, importance: 0.65f);
			}
		}

		_store()?.MarkDirty(WeeklyNewsDesk.Path);
		Version++;
		if (applyLocalPlayerEffects)
		{
			Notify(outcome.Summary);
		}
		return outcome;
	}

	// ---------------- 工具方法 ----------------

	private bool IsStatementQueued(GossipEntry entry, string key) =>
		string.Equals(entry.Intervened, "statement", StringComparison.OrdinalIgnoreCase)
		|| (Desk?.PendingStatements.Any(s => string.Equals(s.GossipKey, key, StringComparison.OrdinalIgnoreCase)) ?? false);

	private void MutateMatchingEntries(GossipEntry template, Action<GossipEntry> mutate)
	{
		string key = KeyOf(template);
		bool changed = false;
		HashSet<GossipEntry> visited = new HashSet<GossipEntry>(ReferenceEqualityComparer.Instance);
		foreach (GossipEntry e in _social.Gossip.PromptEntries)
		{
			if (visited.Add(e) && (ReferenceEquals(e, template) || SameEntry(e, template, key)))
			{
				mutate(e);
				changed = true;
			}
		}
		foreach (GossipEntry e in _social.Gossip.Feed())
		{
			if (visited.Add(e) && (ReferenceEquals(e, template) || SameEntry(e, template, key)))
			{
				mutate(e);
				changed = true;
			}
		}
		if (changed && _store() is { } store)
		{
			store.MarkDirty(GossipBook.PromptPath);
			store.MarkDirty(GossipBook.FeedPath);
		}
	}

	private static GossipEntry? FindIn(IReadOnlyList<GossipEntry> list, string key)
	{
		foreach (GossipEntry e in list)
		{
			if (e.HasKey(key) || string.Equals(KeyOf(e), key, StringComparison.OrdinalIgnoreCase))
			{
				return e;
			}
		}
		return null;
	}

	private static bool SameEntry(GossipEntry candidate, GossipEntry template, string key)
	{
		if (candidate.HasKey(key) || string.Equals(KeyOf(candidate), key, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return candidate.Year == template.Year
			&& candidate.Day == template.Day
			&& string.Equals(candidate.Season, template.Season, StringComparison.OrdinalIgnoreCase)
			&& string.Equals(candidate.Fact, template.Fact, StringComparison.Ordinal);
	}

	private float GetRumorWarp(string key, GossipEntry entry)
	{
		IReadOnlyList<Rumor> rumors = _social.Drama.Data.Rumors;
		float maxWarp = 0f;
		foreach (Rumor r in rumors)
		{
			if (MatchesRumor(r, key, entry.Fact) && r.Warp > maxWarp)
			{
				maxWarp = r.Warp;
			}
		}
		return maxWarp;
	}

	private void CoolMatchingRumor(string key, GossipEntry entry, float heatMult, float warpMult, float believabilityMult, int opinionRecovery)
	{
		int hit = _social.Drama.CoolRumor(key, heatMult, warpMult, believabilityMult, opinionRecovery);
		if (hit == 0 && !string.IsNullOrWhiteSpace(entry.Fact))
		{
			_social.Drama.CoolRumor(entry.Fact, heatMult, warpMult, believabilityMult, opinionRecovery);
		}
	}

	private static bool MatchesRumor(Rumor r, string key, string fact)
	{
		if (string.Equals(r.Id, key, StringComparison.OrdinalIgnoreCase) || string.Equals(r.ComesFrom, key, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		if (!string.IsNullOrWhiteSpace(fact) && (string.Equals(r.Subject, fact, StringComparison.OrdinalIgnoreCase) || r.Subject.Contains(fact, StringComparison.OrdinalIgnoreCase)))
		{
			return true;
		}
		return false;
	}

	private static bool HasFastSpreaderAware(GossipEntry entry) =>
		entry.KnownTo != null && entry.KnownTo.Any(n => GossipTrail.DefaultFastSpreaders.Any(f => string.Equals(f, n, StringComparison.OrdinalIgnoreCase)));

	private bool IsSafeAdultTarget(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		string trimmed = name.Trim();
		if (!_npcEnabled(trimmed))
		{
			return false;
		}
		NPC? npc = GameState.FindNpc(trimmed);
		return !ChildSafety.IsChild(trimmed, npc?.Age);
	}

	private string PickSafeAdultFallback()
	{
		if (IsSafeAdultTarget("Lewis"))
		{
			return "Lewis";
		}
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc != null && npc.IsVillager && !NpcBusy.IsStandIn(npc) && IsSafeAdultTarget(npc.Name))
			{
				return npc.Name;
			}
		}
		foreach (string name in BuiltInPersonas.VanillaNames)
		{
			if (IsSafeAdultTarget(name))
			{
				return name;
			}
		}
		return "";
	}

	private string ResolveCounterTarget(GossipEntry entry, CounterRumorAngle angle)
	{
		if (angle == CounterRumorAngle.UndercutPierre && IsSafeAdultTarget("Pierre"))
		{
			return "Pierre";
		}
		if (IsSafeAdultTarget(entry.StartedBy))
		{
			return entry.StartedBy!.Trim();
		}
		string? involved = entry.Involved?.FirstOrDefault(IsSafeAdultTarget);
		if (!string.IsNullOrWhiteSpace(involved))
		{
			return involved.Trim();
		}
		if (IsSafeAdultTarget(entry.ToldBy))
		{
			return entry.ToldBy!.Trim();
		}
		string? knower = entry.KnownTo?.FirstOrDefault(IsSafeAdultTarget);
		if (!string.IsNullOrWhiteSpace(knower))
		{
			return knower.Trim();
		}
		return PickSafeAdultFallback();
	}

	private static string DefaultCounterLine(CounterRumorAngle angle, string targetDisplay, string farmerName) => angle switch
	{
		CounterRumorAngle.PromoteMart => Tr.Get("gossip.intervene.lineMart", "最近{{farmer}}顺着镇上的风声夸了自家小超市一把，不少人打算去逛逛。", ("farmer", farmerName)),
		CounterRumorAngle.UndercutPierre => Tr.Get("gossip.intervene.linePierre", "{{farmer}}跟乡邻闲聊时顺嘴提了皮埃尔的标价，大家都拿两家货架做起了比较。", ("farmer", farmerName)),
		_ => Tr.Get("gossip.intervene.lineShift", "{{farmer}}把围着{{target}}转的话题轻轻岔开，镇上很快聊起了别的新鲜事。", ("farmer", farmerName), ("target", targetDisplay))
	};

	private static bool IsNpcNearby(string npc)
	{
		if (Game1.currentLocation == null || Game1.player == null)
		{
			return false;
		}
		foreach (NPC c in Game1.currentLocation.characters)
		{
			if (c != null && string.Equals(c.Name, npc, StringComparison.OrdinalIgnoreCase))
			{
				return Vector2.Distance(c.Tile, Game1.player.Tile) <= 8f;
			}
		}
		return false;
	}

	private static string Display(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return "";
		}
		if (Game1.getCharacterFromName(npc) is { } live && !string.IsNullOrWhiteSpace(live.displayName))
		{
			return live.displayName;
		}
		if (Game1.characterData != null && Game1.characterData.TryGetValue(npc, out var data) && !string.IsNullOrWhiteSpace(data?.DisplayName))
		{
			try
			{
				string parsed = TokenParser.ParseText(data.DisplayName);
				if (!string.IsNullOrWhiteSpace(parsed))
				{
					return parsed.Trim();
				}
			}
			catch
			{
			}
		}
		return npc;
	}

	private void Notify(string message)
	{
		if (string.IsNullOrWhiteSpace(message))
		{
			return;
		}
		if (_notify != null)
		{
			_notify(message);
		}
		else
		{
			Notices.ShowNow(message);
		}
	}

	private void Spark(string npc, StardustKind kind)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		if (_spark != null)
		{
			_spark(npc, kind);
			return;
		}
		if (Game1.currentLocation == null)
		{
			return;
		}
		NPC? npcObj = Game1.getCharacterFromName(npc);
		if (npcObj != null && npcObj.currentLocation == Game1.currentLocation)
		{
			_social.Stardust.Spawn(npcObj, kind);
		}
	}

	private GossipInterventionOutcome Fail(string code, string summary)
	{
		_log.Debug($"八卦干预[{code}]：{summary}");
		return new GossipInterventionOutcome(false, false, code, summary, 0, 0, 0f);
	}

	private static string TrimText(string text, int max)
	{
		string clean = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
		return clean.Length <= max ? clean : clean.Substring(0, Math.Max(1, max - 1)) + "…";
	}

	private static uint StableHash(string text)
	{
		uint hash = 2166136261u;
		foreach (char ch in text ?? "")
		{
			hash = (hash ^ ch) * 16777619u;
		}
		return hash;
	}
}
