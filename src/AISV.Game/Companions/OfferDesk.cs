using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using AISV.Core.Dialogue;
using AISV.Core.Group;
using AISV.Core.Text;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Social;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Companions;

/// <summary>聊天里等你回答的一条：日子、时间、地点都算好并检查过。Task 不空就是上门帮工。</summary>
public sealed record ChatOffer(string Channel, string Npc, int Day, int Time, string Place, string Summary, string ProposalId, bool Shifted, string Task = "", int Price = 0)
{
	public bool IsFarmHelp => Task.Length > 0;
}

/// <summary>
/// 提议的入口：当面说的过规则层后分给同伴或约见；信使和居民群里说的，排得上就在聊天里放一张卡片，
/// 排不上就把村民那句换成婉拒，免得嘴上答应了人却不来。
/// </summary>
public sealed class OfferDesk
{
	public const string GroupChannel = "group";

	public const string ResolveChatOp = "offer.resolve_chat";

	public const string ConfirmOp = "offer.confirm";

	public sealed record ResolveChatAsk(string Channel, PendingOffer Offer);

	public sealed record ResolveChatReply(bool Ok, ChatOffer? Offer = null, string? DeclineLine = null, string? Reason = null);

	public sealed record ConfirmOfferAsk(ChatOffer Offer, int PlayerGold);

	public sealed record ConfirmOfferReply(bool Ok, bool Arranged, int PriceToDeduct = 0, string Text = "", bool IsError = false);

	private const int MaxTextSummary = 100;

	private readonly Func<ModConfig> _config;

	private readonly MeetupService _meetups;

	private readonly FarmHelpService _help;

	private readonly ILog _log;

	private readonly Dictionary<string, ChatOffer> _offers = new Dictionary<string, ChatOffer>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _pendingConfirm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private NetSync? _net;

	private Func<bool>? _parityOn;

	private bool _rpcWired;

	private int _epoch;

	public OfferDesk(Func<ModConfig> config, MeetupService meetups, FarmHelpService help, Func<string, int> hearts, ILog log)
	{
		_config = config;
		_meetups = meetups;
		_help = help;
		Hearts = hearts;
		_log = log;
		_meetups.ResolveOffer = Ledger.Resolve;
		_help.ResolveOffer = Ledger.Resolve;
	}

	public OfferLedger Ledger { get; } = new OfferLedger();

	public Func<string, int> Hearts { get; }

	public int Version { get; private set; }

	private ICrew? Crew => _help.Crew;

	private bool CrewReady => Crew?.IsAvailable == true;

	private bool ParityLinked => (_net?.Linked ?? false) && (_parityOn?.Invoke() ?? true);

	private bool HostParityAllowed => Context.IsMainPlayer && (_parityOn?.Invoke() ?? true);

	private bool CanChatProposals => Context.IsMainPlayer || ParityLinked;

	/// <summary>村民会提出约见、上门帮工（联机的农场帮手当面聊或开启联机对等时交给房主排）。</summary>
	private bool ProposalsOn => _config().VillagersOfferHelp && _meetups.Enabled && (Context.IsMainPlayer || CompanionNet.Remote || ParityLinked);

	public void AttachNet(NetSync net, Func<bool>? parityOn = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_parityOn = parityOn;
		WireHostRpc(net);
	}

	public void WireHostRpc(NetSync net)
	{
		if (net == null || _rpcWired)
		{
			return;
		}
		_rpcWired = true;
		net.On<ResolveChatAsk>(ResolveChatOp, (from, req) => Context.IsMainPlayer ? HandleRemoteResolveChat(from, req) : null);
		net.On<ConfirmOfferAsk>(ConfirmOp, (from, req) => Context.IsMainPlayer ? HandleRemoteConfirm(from, req) : null);
	}

	private static int Today => Game1.Date?.TotalDays ?? 0;

	public static string MessengerChannel(string npc) => "messenger:" + npc;

	public void OnSaveLoaded() => Clear();

	public void OnReturnedToTitle() => Clear();

	public void OnDayStarted()
	{
		_epoch++;
		_pendingConfirm.Clear();
		_offers.Clear();
	}

	public void OnDayEnding()
	{
		_epoch++;
		_pendingConfirm.Clear();
		_offers.Clear();
	}

	private void Clear()
	{
		_epoch++;
		_pendingConfirm.Clear();
		Ledger.Clear();
		_offers.Clear();
	}

	/// <summary>回复 JSON 里的提议字段：只列这位村民眼下的交情够得着的。</summary>
	public string Json(bool texting, string npc, int hearts)
	{
		// 发消息、居民群里的提议在房主或开启联机对等连上房主时提供。
		if (!ProposalsOn || texting && !CanChatProposals)
		{
			return "";
		}
		NPC? character = Game1.getCharacterFromName(npc);
		if (character != null && ChildSafety.IsChild(npc, character.Age))
		{
			return OfferPrompts.None;
		}
		if (Ledger.ProposedToday(npc, Today))
		{
			return OfferPrompts.AlreadyToday;
		}
		return OfferPrompts.Json(CrewReady, texting, hearts, IsPartner(npc), _config().CrewMinesOn);
	}

	/// <summary>居民群这一轮的约见说明。</summary>
	public string GroupRule() => ProposalsOn && CanChatProposals ? OfferPrompts.GroupRule(CrewReady) : "";

	// ---------------- 当面 ----------------

	/// <summary>当面那句显示之前：提议过规则层，约见再看排不排得上；不行就把那句换成婉拒，行就等聊完问你。</summary>
	public void ReviewFace(NPC npc, NpcReaction reaction, int hearts)
	{
		NpcProposal? proposal = reaction.Proposal;
		if (proposal == null)
		{
			return;
		}
		reaction.Proposal = null;
		string type = (proposal.Type ?? "").Trim().ToLowerInvariant();
		bool crewType = type is OfferLedger.Follow or OfferLedger.Work;
		if (!ProposalsOn || !(type == OfferLedger.Meetup || (crewType && CrewReady)))
		{
			return;
		}
		if (type == OfferLedger.Follow && Crew!.Members().Any(m => string.Equals(m.Npc, npc.Name, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		string workTask = (proposal.Task ?? "").Trim().ToLowerInvariant();
		if (type == OfferLedger.Work && (!ChoreRunner.Supports(workTask) || (!_config().CrewMinesOn && workTask is "mine" or "fight")))
		{
			_log.Info($"{npc.Name} 的提议（work/{proposal.Task}）暂不支持，那句换成婉拒。");
			reaction.Reaction = MeetupRules.DeclineLine(FarmHelpRules.TaskReason);
			reaction.ActionResponse = null;
			return;
		}
		if (string.IsNullOrWhiteSpace(proposal.Summary))
		{
			proposal.Summary = PromptSafe((reaction.Reaction ?? "").Trim(), MaxTextSummary);
		}
		PendingOffer? offer = Ledger.Review(npc.Name, proposal, Today, hearts, IsPartner(npc.Name), ChildSafety.IsChild(npc.Name, npc.Age), out string reason);
		// 农场帮手这边排不了日程：先收下，问你之前由房主算能不能排上。
		if (offer != null && type == OfferLedger.Meetup && Context.IsMainPlayer && !_meetups.TryResolve(offer, npc, out _, out _, out _, out _, out reason))
		{
			Ledger.Resolve(offer.Id);
			offer = null;
		}
		if (offer == null)
		{
			_log.Info($"{npc.Name} 的提议（{type}）不成：{reason}，那句换成婉拒。");
			reaction.Reaction = MeetupRules.DeclineLine(reason);
			reaction.ActionResponse = null;
			return;
		}
		_log.Info($"收下 {npc.Name} 的提议：{offer.Type} {offer.Task}，{offer.Price}g，第 {offer.ExpiresDay} 天前有效。");
		reaction.Proposal = proposal;
		if (type == OfferLedger.Meetup)
		{
			_meetups.Enqueue(offer);
		}
		else
		{
			Crew!.Enqueue(offer);
		}
	}

	// ---------------- 发消息 ----------------

	/// <summary>信使的回复写进记录之前：提议过规则层，排不上就换成婉拒。</summary>
	public void ReviewText(NPC npc, NpcReaction reaction, int hearts)
		=> ReviewTextAsync(npc, reaction, hearts, onDone: null);

	/// <summary>信使的回复写进记录之前（支持农场帮手异步向房主排日程后再落盘）。</summary>
	public void ReviewTextAsync(NPC npc, NpcReaction reaction, int hearts, Action? onDone)
	{
		if (!PrepareTextProposal(npc, reaction, hearts, out PendingOffer? accepted, out string reason))
		{
			onDone?.Invoke();
			return;
		}
		string channel = MessengerChannel(npc.Name);
		if (!Context.IsMainPlayer && ParityLinked)
		{
			if (accepted == null)
			{
				reaction.Reaction = MeetupRules.DeclineLine(reason);
				reaction.ActionResponse = null;
				onDone?.Invoke();
				return;
			}
			int epoch = _epoch;
			_net!.Ask<ResolveChatAsk, ResolveChatReply>(ResolveChatOp, new ResolveChatAsk(channel, accepted), reply =>
			{
				if (epoch != _epoch || !Context.IsWorldReady)
				{
					onDone?.Invoke();
					return;
				}
				if (reply is { Ok: true, Offer: { } offer })
				{
					_offers[channel] = offer;
					Version++;
					if (offer.Shifted && offer.Day == Today)
					{
						reaction.Reaction = (reaction.Reaction ?? "").TrimEnd() + ArrivalLine(offer);
					}
				}
				else
				{
					Ledger.Resolve(accepted.Id);
					reaction.Reaction = reply?.DeclineLine ?? MeetupRules.DeclineLine(MeetupRules.NoHostReason);
					reaction.ActionResponse = null;
				}
				onDone?.Invoke();
			});
			return;
		}
		string? no = ReviewOffer(channel, npc.Name, accepted, reason);
		if (no != null)
		{
			reaction.Reaction = no;
			reaction.ActionResponse = null;
			onDone?.Invoke();
			return;
		}
		if (For(channel) is ChatOffer offer && offer.Shifted && offer.Day == Today)
		{
			reaction.Reaction = (reaction.Reaction ?? "").TrimEnd() + ArrivalLine(offer);
		}
		onDone?.Invoke();
	}

	private bool PrepareTextProposal(NPC npc, NpcReaction reaction, int hearts, out PendingOffer? accepted, out string reason)
	{
		accepted = null;
		reason = "";
		NpcProposal? p = reaction.Proposal;
		if (p == null)
		{
			return false;
		}
		reaction.Proposal = null;
		if (!_config().VillagersOfferHelp)
		{
			return false;
		}
		string type = (p.Type ?? "").Trim().ToLowerInvariant();
		bool farmTask = type == OfferLedger.Work && FarmHelpRules.Tasks.Contains((p.Task ?? "").Trim().ToLowerInvariant());
		if (type != OfferLedger.Meetup && !farmTask)
		{
			// 说"我跟你去""帮你钓鱼"：人不在身边，按约在你农场见算。
			if (type is not (OfferLedger.Follow or OfferLedger.Work))
			{
				return false;
			}
			ToFarmMeetup(p);
		}
		if (string.IsNullOrWhiteSpace(p.Summary))
		{
			p.Summary = PromptSafe((reaction.Reaction ?? "").Trim(), MaxTextSummary);
		}
		accepted = Ledger.Review(npc.Name, p, Today, hearts, IsPartner(npc.Name), ChildSafety.IsChild(npc.Name, npc.Age), out reason);
		if (accepted == null && farmTask && reason.Contains(OfferLedger.HeartsWord))
		{
			// 还不够请来帮工，但答应过来：按约在你农场见。
			ToFarmMeetup(p);
			accepted = Ledger.Review(npc.Name, p, Today, hearts, IsPartner(npc.Name), ChildSafety.IsChild(npc.Name, npc.Age), out reason);
		}
		return true;
	}

	private static void ToFarmMeetup(NpcProposal p)
	{
		p.Type = OfferLedger.Meetup;
		p.Task = "";
		if (string.IsNullOrWhiteSpace(p.Where))
		{
			p.Where = MeetupPlaces.Farm;
		}
	}

	/// <summary>居民群有人答应过来：先过规则层；排得上放卡片，排不上把他那句换成婉拒。</summary>
	public IReadOnlyList<GroupLine> ReviewGroup(GroupMeetup meetup, IReadOnlyList<GroupLine> lines)
	{
		int last = -1;
		for (int i = 0; i < lines.Count; i++)
		{
			if (string.Equals(lines[i].Speaker, meetup.Speaker, StringComparison.OrdinalIgnoreCase))
			{
				last = i;
			}
		}
		if (last < 0)
		{
			return lines;
		}
		string npc = lines[last].Speaker;
		NPC? character = Game1.getCharacterFromName(npc);
		bool work = FarmHelpRules.Tasks.Contains(meetup.Task);
		NpcProposal p = new NpcProposal
		{
			Type = work ? OfferLedger.Work : OfferLedger.Meetup,
			Task = work ? meetup.Task : "",
			Summary = meetup.Summary.Length > 0 ? meetup.Summary : lines[last].Text,
			When = meetup.When,
			Time = meetup.Time,
			Where = meetup.Where
		};
		string reason = "";
		PendingOffer? accepted = character == null ? null : Ledger.Review(npc, p, Today, Hearts(npc), IsPartner(npc), ChildSafety.IsChild(npc, character.Age), out reason);
		List<GroupLine> result = lines.ToList();
		string? no = ReviewOffer(GroupChannel, npc, accepted, reason);
		if (no != null)
		{
			result[last] = result[last] with { Text = no };
			return result;
		}
		if (For(GroupChannel) is ChatOffer offer && offer.Shifted && offer.Day == Today)
		{
			result[last] = result[last] with { Text = result[last].Text.TrimEnd() + ArrivalLine(offer) };
		}
		return result;
	}

	private string? ReviewOffer(string channel, string npcName, PendingOffer? accepted, string ledgerReason)
	{
		NPC? npc = Game1.getCharacterFromName(npcName);
		string why;
		if (!_meetups.Enabled || !CanChatProposals || npc == null)
		{
			why = MeetupRules.OffReason;
		}
		else if (accepted == null)
		{
			why = ledgerReason;
		}
		else if (!Context.IsMainPlayer && ParityLinked)
		{
			int epoch = _epoch;
			_net!.Ask<ResolveChatAsk, ResolveChatReply>(ResolveChatOp, new ResolveChatAsk(channel, accepted), reply =>
			{
				if (epoch != _epoch || !Context.IsWorldReady)
				{
					return;
				}
				if (reply is { Ok: true, Offer: { } offer })
				{
					_offers[channel] = offer;
					_log.Info($"{npc.Name} 在 {channel} 经房主排上：第 {offer.Day} 天 {offer.Time}（{offer.Place}）。");
					Version++;
				}
				else
				{
					Ledger.Resolve(accepted.Id);
					_log.Info($"{npcName} 在 {channel} 的提议经房主确认成不了（{reply?.Reason ?? MeetupRules.NoHostReason}）。");
				}
			});
			return null;
		}
		else if (accepted.Type == OfferLedger.Work)
		{
			if (_help.TryResolveChat(accepted, npc, out int hDay, out int hTime, out bool hShifted, out why))
			{
				_offers[channel] = new ChatOffer(channel, npc.Name, hDay, hTime, MeetupPlaces.Farm, accepted.Summary, accepted.Id, hShifted, accepted.Task, accepted.Price);
				_log.Info($"{npc.Name} 在 {channel} 说来帮工 {accepted.Task}：第 {hDay} 天 {hTime}（{accepted.Price}g），等你点。");
				Version++;
				return null;
			}
		}
		else if (_meetups.TryResolve(accepted, npc, out int day, out int time, out MeetupPlace place, out bool shifted, out why))
		{
			_offers[channel] = new ChatOffer(channel, npc.Name, day, time, place.Key, accepted.Summary, accepted.Id, shifted);
			_log.Info($"{npc.Name} 在 {channel} 约见：第 {day} 天 {time} 在 {place.Key}，等你点。");
			Version++;
			return null;
		}
		if (accepted != null)
		{
			Ledger.Resolve(accepted.Id);
		}
		_log.Info($"{npcName} 在 {channel} 的提议成不了（{why}），回复换成婉拒。");
		return MeetupRules.DeclineLine(why);
	}

	public ChatOffer? For(string channel) => _offers.TryGetValue(channel, out ChatOffer? o) ? o : null;

	public static string OfferYesText(ChatOffer offer) => offer.IsFarmHelp && offer.Price > 0 ? Tr.Get("meetup.yesPaid", "好（{{price}}g）", ("price", offer.Price)) : MeetupService.YesText;

	/// <summary>卡片上的整句。</summary>
	public static string OfferLabel(ChatOffer offer)
	{
		string name = MeetupService.NpcName(offer.Npc);
		string head = MeetupService.WhenText(offer.Day) + " " + Clock.Text(offer.Time);
		if (offer.IsFarmHelp)
		{
			string price = offer.Price > 0 ? Tr.Get("meetup.helpPrice", "（{{price}}g，干得少会退一部分）", ("price", offer.Price)) : Tr.Get("meetup.helpFree", "（不收钱）");
			return Tr.Get("messenger.helpOffer", "{{name}}来帮工：{{when}}", ("name", name), ("when", head + Tr.Get("meetup.helpTask", " 来农场帮你{{task}}", ("task", FarmHelpRules.TaskLabel(offer.Task))) + price));
		}
		string note = offer.Shifted ? Tr.Get("meetup.earliestNote", "（走过去最快这个点到）") : "";
		return Tr.Get("messenger.meetupOffer", "{{name}}约你见面：{{when}}", ("name", name), ("when", head + note + " · " + MeetupPlaces.Label(offer.Place, name)));
	}

	/// <summary>你点了"好"。返回说给聊天看的一句。</summary>
	public string Confirm(string channel, out bool arranged)
	{
		arranged = false;
		if (!Context.IsMainPlayer && ParityLinked)
		{
			if (!_offers.TryGetValue(channel, out ChatOffer? remoteOffer))
			{
				return "";
			}
			if (!_pendingConfirm.Add(channel))
			{
				return Tr.Get("meetup.confirming", "正在向房主确认预约……");
			}
			if (remoteOffer.IsFarmHelp && remoteOffer.Price > 0 && (Game1.player?.Money ?? 0) < remoteOffer.Price)
			{
				_pendingConfirm.Remove(channel);
				string poorMsg = Tr.Get("farmhelp.notEnoughMoney", "钱不够：要 {{price}}g。", ("price", remoteOffer.Price));
				Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(poorMsg), HUDMessage.error_type));
				return poorMsg;
			}
			arranged = true;
			int epoch = _epoch;
			_net!.Ask<ConfirmOfferAsk, ConfirmOfferReply>(ConfirmOp, new ConfirmOfferAsk(remoteOffer, Game1.player?.Money ?? 0), reply =>
			{
				_pendingConfirm.Remove(channel);
				if (epoch != _epoch || !Context.IsWorldReady)
				{
					return;
				}
				if (reply is { Arranged: true })
				{
					if (_offers.TryGetValue(channel, out ChatOffer? current) && current.ProposalId == remoteOffer.ProposalId)
					{
						_offers.Remove(channel);
					}
					Ledger.Resolve(remoteOffer.ProposalId);
					if (reply.PriceToDeduct > 0 && Game1.player != null)
					{
						Game1.player.Money = Math.Max(0, Game1.player.Money - reply.PriceToDeduct);
						Game1.playSound("purchaseClick");
					}
					else
					{
						Game1.playSound("newArtifact");
					}
					Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(reply.Text), HUDMessage.newQuest_type));
				}
				else
				{
					string err = reply?.Text is { Length: > 0 } t ? t : _meetups.CantArrangeText(remoteOffer.Npc, MeetupRules.NoHostReason);
					Game1.playSound("cancel");
					Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(err), HUDMessage.error_type));
				}
				Version++;
			});
			return Tr.Get("meetup.confirming", "正在向房主确认预约……");
		}
		if (!_offers.Remove(channel, out ChatOffer? offer))
		{
			return "";
		}
		Ledger.Resolve(offer.ProposalId);
		Version++;
		NPC? npc = Game1.getCharacterFromName(offer.Npc);
		bool poor = offer.IsFarmHelp && offer.Price > 0 && Game1.player.Money < offer.Price;
		string text;
		if (offer.IsFarmHelp)
		{
			text = npc == null ? _meetups.CantArrangeText(offer.Npc, "other") : _help.PayAndArrange(Game1.player, npc.Name, offer.Task, offer.Day, offer.Time, offer.Price, offer.Summary, out arranged);
		}
		else
		{
			int time = offer.Time;
			MeetupPlace? place = MeetupPlaces.Get(offer.Place);
			// 犹豫的这会儿时间过去了：今天的约往后推。
			if (npc != null && place != null && offer.Day == Today)
			{
				int earliest = _meetups.EarliestToday(npc, place);
				if (Clock.Minutes(time) < Clock.Minutes(earliest))
				{
					time = Math.Max(earliest, place.OpenTime);
				}
			}
			Meetup? m = null;
			string why = PlanReasons.NoVillager;
			if (npc != null && place != null)
			{
				m = _meetups.Arrange(offer.Npc, offer.Day, time, offer.Place, offer.Summary, out why);
			}
			arranged = m != null;
			text = m == null
				? _meetups.CantArrangeText(offer.Npc, why)
				: Tr.Get("meetup.arrangedWith", "和{{npc}}约好了：{{when}}，{{place}}。", ("npc", MeetupService.NpcName(offer.Npc)), ("when", MeetupService.WhenText(m.Day) + " " + Clock.Text(m.Time)), ("place", MeetupService.PlaceLabel(m)));
		}
		Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(text), poor ? HUDMessage.error_type : HUDMessage.newQuest_type));
		return text;
	}

	/// <summary>你点了"改天吧"。</summary>
	public string Decline(string channel)
	{
		_pendingConfirm.Remove(channel);
		if (!_offers.Remove(channel, out ChatOffer? offer))
		{
			return "";
		}
		Ledger.Resolve(offer.ProposalId);
		Version++;
		return Tr.Get("meetup.declinedInChat", "你跟{{npc}}说改天再约。", ("npc", MeetupService.NpcName(offer.Npc)));
	}

	private ResolveChatReply HandleRemoteResolveChat(long from, ResolveChatAsk req)
	{
		if (!HostParityAllowed || !_meetups.Enabled || !_config().VillagersOfferHelp)
		{
			return new ResolveChatReply(false, DeclineLine: MeetupRules.DeclineLine(MeetupRules.OffReason), Reason: MeetupRules.OffReason);
		}
		NPC? npc = Game1.getCharacterFromName(req.Offer.Npc);
		if (npc == null)
		{
			return new ResolveChatReply(false, DeclineLine: MeetupRules.DeclineLine(PlanReasons.NoVillager), Reason: PlanReasons.NoVillager);
		}
		if (req.Offer.Type == OfferLedger.Work)
		{
			if (_help.TryResolveChat(req.Offer, npc, out int hDay, out int hTime, out bool hShifted, out string why))
			{
				ChatOffer offer = new ChatOffer(req.Channel, npc.Name, hDay, hTime, MeetupPlaces.Farm, req.Offer.Summary, req.Offer.Id, hShifted, req.Offer.Task, req.Offer.Price);
				return new ResolveChatReply(true, offer);
			}
			return new ResolveChatReply(false, DeclineLine: MeetupRules.DeclineLine(why), Reason: why);
		}
		if (_meetups.TryResolve(req.Offer, npc, out int day, out int time, out MeetupPlace place, out bool shifted, out string mWhy, from))
		{
			ChatOffer offer = new ChatOffer(req.Channel, npc.Name, day, time, place.Key, req.Offer.Summary, req.Offer.Id, shifted);
			return new ResolveChatReply(true, offer);
		}
		return new ResolveChatReply(false, DeclineLine: MeetupRules.DeclineLine(mWhy), Reason: mWhy);
	}

	private ConfirmOfferReply HandleRemoteConfirm(long from, ConfirmOfferAsk req)
	{
		ChatOffer offer = req.Offer;
		if (!HostParityAllowed || !_meetups.Enabled)
		{
			return new ConfirmOfferReply(false, false, Text: _meetups.CantArrangeText(offer.Npc, MeetupRules.OffReason), IsError: true);
		}
		NPC? npc = Game1.getCharacterFromName(offer.Npc);
		if (npc == null)
		{
			return new ConfirmOfferReply(false, false, Text: _meetups.CantArrangeText(offer.Npc, PlanReasons.NoVillager), IsError: true);
		}
		if (offer.IsFarmHelp)
		{
			if (offer.Price > 0 && req.PlayerGold < offer.Price)
			{
				return new ConfirmOfferReply(false, false, Text: Tr.Get("farmhelp.notEnoughMoney", "钱不够：要 {{price}}g。", ("price", offer.Price)), IsError: true);
			}
			FarmHelpJob? job = _help.Arrange(npc.Name, offer.Task, offer.Day, offer.Time, offer.Price, offer.Summary, out string reason, farmer: from);
			if (job == null)
			{
				string fail = Tr.Get("farmhelp.cantArrange", "{{npc}}想了想：{{why}}，改天再说吧。", ("npc", MeetupService.NpcName(npc.Name)), ("why", FarmHelpRules.Explain(reason)));
				return new ConfirmOfferReply(false, false, Text: fail, IsError: true);
			}
			string okText = Tr.Get("farmhelp.arranged", "说好了：{{when}} {{time}}，{{npc}}来农场帮你{{task}}。", ("when", MeetupService.WhenText(offer.Day)), ("time", Clock.Text(offer.Time)), ("npc", MeetupService.NpcName(npc.Name)), ("task", FarmHelpRules.TaskLabel(offer.Task)));
			return new ConfirmOfferReply(true, true, offer.Price, okText, IsError: false);
		}
		int time = offer.Time;
		MeetupPlace? place = MeetupPlaces.Get(offer.Place);
		if (place != null && offer.Day == Today)
		{
			int earliest = _meetups.EarliestToday(npc, place, from);
			if (Clock.Minutes(time) < Clock.Minutes(earliest))
			{
				time = Math.Max(earliest, place.OpenTime);
			}
		}
		Meetup? m = null;
		string why = PlanReasons.NoVillager;
		if (place != null)
		{
			m = _meetups.Arrange(offer.Npc, offer.Day, time, offer.Place, offer.Summary, out why, farmer: from);
		}
		if (m == null)
		{
			return new ConfirmOfferReply(false, false, Text: _meetups.CantArrangeText(offer.Npc, why), IsError: true);
		}
		string meetupText = Tr.Get("meetup.arrangedWith", "和{{npc}}约好了：{{when}}，{{place}}。", ("npc", MeetupService.NpcName(offer.Npc)), ("when", MeetupService.WhenText(m.Day) + " " + Clock.Text(m.Time)), ("place", MeetupService.PlaceLabel(m)));
		return new ConfirmOfferReply(true, true, 0, meetupText, IsError: false);
	}

	private static string ArrivalLine(ChatOffer offer) => Tr.Get("meetup.arrivalLine", "（看了眼时间）路上要走一阵，大概{{time}}到。", ("time", Clock.Text(offer.Time)));

	private static string PromptSafe(string text, int max) => text.Length <= max ? text : text.Substring(0, char.IsHighSurrogate(text[max - 1]) ? max - 1 : max);

	private static bool IsPartner(string npc) => Game1.player != null && Game1.player.friendshipData.TryGetValue(npc, out Friendship? f) && (f.IsMarried() || f.IsDating() || f.IsEngaged());
}
