using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AISV.Core.Compat;
using AISV.Core.Social;
using AISV.Core.Social.Gossip;
using AISV.Core.Dialogue;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using StardewModdingAPI;

namespace AISV.Game.Net;

/// <summary>联机消息的名字和内容，以及全村共用的那几样（心情、今天的聊天、小事八卦）怎么接到 <see cref="NetSync"/> 上。</summary>
public static class NetOps
{
	public const string Mood = "mood";

	public const string Talk = "talk";

	public const string LowKey = "lowkey";

	public const string Ledger = "ledger";

	public const string LedgerPin = "ledger_pin";

	public const string GossipIntervene = "gossip_intervene";

	public const string NewsAd = "news.ad";

	public const string NewsSubmit = "news.submit";

	public const string TheftReport = "theft.report";

	public const string TheftConsequence = "theft.consequence";

	public const string SpeechBubble = "speech.bubble";

	public const string WitnessApproach = "witness.approach";

	public sealed record MoodChange(string Npc, int Delta);

	public sealed record LowKeyGossip(string Text, List<string> Knowers, string Origin);

	public sealed record LedgerEvent(string Kind, string Summary, List<string> Participants, List<string>? Witnesses, float Importance, bool AutoPin, GameDate? Date = null);

	public sealed record GossipInterveneRequest(
		string Action,
		string GossipKey,
		string? TargetNpc,
		CounterRumorAngle? Angle,
		string CustomText,
		int Hearts,
		bool Nearby,
		int PlayerGold,
		string FarmerName);

	public sealed record NewsAdRequest(string Kind, string Headline, string Body, int PlayerGold);

	public sealed record NewsSubmitRequest(string Title, string Body, string Author);

	public sealed record NewsRpcReply(bool Ok, string? Error = null);

	public sealed record TheftReportPayload(
		TheftRecord Record,
		long FarmerId,
		string FarmerName,
		string PlaceDisplay,
		List<string> Witnesses,
		bool LossNoticed,
		string CaughtNpc);

	public sealed record TheftConsequencePayload(
		string Kind,
		string Npc,
		string Owner,
		string Item,
		int Strike,
		int Fine,
		int Friendship,
		int OwnerFriendship,
		string MailId,
		string MailText,
		string HudText,
		string DialogueNpc,
		string DialogueText,
		string ReactionStyleId,
		bool Arrest);

	public sealed record SpeechBubblePayload(
		string NpcName,
		string LocationName,
		string Text,
		int DurationMs);

	public sealed record WitnessApproachPayload(
		string NpcName,
		string LocationName,
		long TargetFarmerId,
		int Emote,
		bool Urgent,
		bool MayEnter);

	public static void SendLedger(NetSync net, string kind, string summary, IEnumerable<string> participants, IEnumerable<string>? witnesses = null, float importance = 0.5f, bool autoPin = false, GameDate? date = null)
	{
		if (net.Linked && !string.IsNullOrWhiteSpace(summary))
		{
			net.ToHost(Ledger, new LedgerEvent(kind, summary, participants.ToList(), witnesses?.ToList(), importance, autoPin, date));
		}
	}

	public static void Wire(NetSync net, SocialSystem social)
	{
		// 房主发给农场帮手：今天的心情、今天谁和谁聊过。
		net.Channel("moods", () => JsonSerializer.Serialize(social.Moods.All.OrderBy(m => m.Npc).ToList()), json => social.Moods.ReplaceAll(JsonSerializer.Deserialize<List<NpcMood>>(json) ?? new List<NpcMood>()));
		net.Channel("talks", () => JsonSerializer.Serialize(social.Gossip.TodayInteractions), json => social.Gossip.ReplaceShared(JsonSerializer.Deserialize<List<DailyInteraction>>(json) ?? new List<DailyInteraction>()));

		// 农场帮手这边的改动交给房主（自己这边也先改上，下一次同步时换成房主的）。
		social.Moods.Adjusted += (npc, delta) =>
		{
			if (net.Linked)
			{
				net.ToHost(Mood, new MoodChange(npc, delta));
			}
		};
		social.Gossip.Interacted += i =>
		{
			if (net.Linked)
			{
				net.ToHost(Talk, i);
			}
		};
		social.LedgerForwarded += e =>
		{
			if (net.Linked)
			{
				net.ToHost(Ledger, new LedgerEvent(e.Kind, e.Summary, e.Participants.ToList(), e.Witnesses?.ToList(), e.Importance, e.AutoPin, e.Date));
			}
			else
			{
				social.Ledger.Record(e.Kind, e.Summary, e.Participants, e.Witnesses, e.Date, e.Importance, e.AutoPin);
			}
		};
		social.LedgerPinForwarded += p =>
		{
			if (net.Linked)
			{
				net.ToHost(LedgerPin, p);
			}
		};

		net.On<MoodChange>(Mood, (_, m) =>
		{
			if (Context.IsMainPlayer)
			{
				social.Moods.Adjust(m.Npc, m.Delta);
			}
		});
		net.On<DailyInteraction>(Talk, (_, i) =>
		{
			if (Context.IsMainPlayer)
			{
				social.Gossip.AddRemote(i);
			}
		});
		net.On<LowKeyGossip>(LowKey, (_, g) =>
		{
			if (Context.IsMainPlayer)
			{
				GameDate today = GameState.Today;
				social.Gossip.AddLowKey(g.Text, g.Knowers, g.Origin, g.Origin + "-" + today.TotalDays + "-" + g.Text.GetHashCode(), today);
			}
		});
		net.On<LedgerEvent>(Ledger, (_, e) =>
		{
			if (Context.IsMainPlayer && !string.IsNullOrWhiteSpace(e.Summary))
			{
				social.Ledger.Record(e.Kind, e.Summary, e.Participants ?? new List<string>(), e.Witnesses, e.Date ?? GameState.Today, e.Importance, e.AutoPin);
			}
		});
		net.On<SocialSystem.LedgerPinForwardPayload>(LedgerPin, (_, p) =>
		{
			if (Context.IsMainPlayer && !string.IsNullOrWhiteSpace(p.Npc) && !string.IsNullOrWhiteSpace(p.TargetId))
			{
				if (p.Pin)
				{
					social.Ledger.PinManual(p.Npc, p.TargetId);
				}
				else
				{
					social.Ledger.Unpin(p.Npc, p.TargetId);
				}
			}
		});
	}
}
