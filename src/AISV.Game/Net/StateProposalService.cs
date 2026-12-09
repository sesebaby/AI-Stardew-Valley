using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Net;
using AISV.Core.Social;
using AISV.Core.Social.Gossip;
using AISV.Core.Social.Personality;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Net;

/// <summary>
/// 联机对话状态提案仲裁与 NPC 对话占用标记（BusyTalk）服务。
/// 农场帮手将对话产生的状态变更提案与占用标记发往房主，由房主权威裁定并写盘同步，避免双端写盘冲突与八卦/周报重复生成。
/// </summary>
public sealed class StateProposalService
{
	public const string StateProposalOp = "social.state_proposal";

	public const string BusyTalkOp = "social.busy_talk";

	public sealed record BusyTalkRequest(string NpcName, bool Active, long FarmerId, string FarmerName, bool Force = false);

	private readonly SocialSystem _social;

	private readonly Func<ModConfig> _config;

	private readonly ILog? _log;

	private readonly HashSet<string> _seenProposalIds = new HashSet<string>(StringComparer.Ordinal);

	private readonly Queue<string> _seenProposalOrder = new Queue<string>();

	private readonly Dictionary<string, int> _pairDailyCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private readonly Queue<string> _pairDailyOrder = new Queue<string>();

	private NetSync? _net;

	private NetSync? _attachedLifecycleNet;

	private int _currentDay = -1;

	public StateProposalService(NetSync net, SocialSystem social, Func<ModConfig> config, ILog? log = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log;
	}

	public StateProposalService(SocialSystem social, Func<ModConfig> config, ILog? log = null)
	{
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log;
	}

	/// <summary>挂载联机消息处理与断线/换天/回标题清理。</summary>
	public void AttachNet(NetSync net)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		net.On<DialogueStateProposal>(StateProposalOp, (from, proposal) =>
		{
			if (!Context.IsMainPlayer)
			{
				return new StateProposalAck(false, "not_host", 0, 0f);
			}
			return ApplyHostProposal(from, proposal);
		});
		net.On<BusyTalkRequest>(BusyTalkOp, (from, req) =>
		{
			if (!Context.IsMainPlayer)
			{
				return;
			}
			ApplyHostBusyTalk(from, req);
		});

		if (!ReferenceEquals(_attachedLifecycleNet, net))
		{
			_attachedLifecycleNet = net;
			net.PeerDisconnected += OnPeerDisconnected;
			net.ReturnedToTitle += OnReturnedToTitle;
			net.Helper.Events.GameLoop.DayEnding += (_, _) => OnDayEnding();
			net.Helper.Events.GameLoop.DayStarted += (_, _) => ResetDaily(Context.IsWorldReady ? Game1.Date.TotalDays : -1);
		}
	}

	/// <summary>每日重置状态提案去重与计数窗口。</summary>
	public void ResetDaily(int today)
	{
		_seenProposalIds.Clear();
		_seenProposalOrder.Clear();
		_pairDailyCounts.Clear();
		_pairDailyOrder.Clear();
		_currentDay = today;
	}

	/// <summary>农场帮手将一次对话状态提案发往房主裁定。</summary>
	public void SubmitFromClient(DialogueStateProposal proposal, Action<StateProposalAck?>? reply = null, int seconds = 15)
	{
		if (proposal == null || _net == null || !_net.Linked)
		{
			reply?.Invoke(null);
			return;
		}
		if (Context.IsWorldReady && Game1.player != null)
		{
			if (proposal.FarmerId == 0)
			{
				proposal.FarmerId = Game1.player.UniqueMultiplayerID;
			}
			if (string.IsNullOrWhiteSpace(proposal.FarmerName))
			{
				proposal.FarmerName = Game1.player.Name ?? "农夫";
			}
			if (proposal.Day <= 0 && Game1.Date != null)
			{
				proposal.Day = Game1.Date.TotalDays;
			}
		}
		_net.Ask<DialogueStateProposal, StateProposalAck>(StateProposalOp, proposal, ack => reply?.Invoke(ack), seconds);
	}

	/// <summary>设置或清除本地农夫对指定 NPC 的对话占用标记（单人/房主直接写 modData，联机客机转交房主）。</summary>
	public bool TrySetLocalBusyTalk(string npcName, bool active)
	{
		if (!Context.IsWorldReady || Game1.player == null || string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		NPC? npc = Game1.getCharacterFromName(npcName.Trim(), mustBeVillager: false);
		if (npc == null)
		{
			return false;
		}
		long myId = Game1.player.UniqueMultiplayerID;
		string myName = Game1.player.Name ?? "农夫";

		if (npc.modData.TryGetValue(BusyTalkTag.ModDataKey, out string? existing)
			&& BusyTalkTag.TryDecode(existing, out long ownerId, out _)
			&& ownerId != myId)
		{
			return false;
		}

		if (Context.IsMainPlayer || _net == null || !_net.Linked)
		{
			if (active)
			{
				npc.modData[BusyTalkTag.ModDataKey] = BusyTalkTag.Encode(myId, myName);
			}
			else
			{
				npc.modData.Remove(BusyTalkTag.ModDataKey);
			}
			return true;
		}

		_net.ToHost(BusyTalkOp, new BusyTalkRequest(npc.Name, active, myId, myName));
		return true;
	}

	/// <summary>房主：在某位农场帮手断线时清理其持有的对话占用标记。</summary>
	public void OnPeerDisconnected(long farmerId)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		ClearBusyTalkForFarmer(farmerId);
	}

	/// <summary>换天结束时清理所有对话占用标记。</summary>
	public void OnDayEnding()
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (Context.IsMainPlayer || _net == null || !_net.Linked)
		{
			ClearAllBusyTalk();
		}
		else if (Game1.player != null)
		{
			ClearBusyTalkForFarmer(Game1.player.UniqueMultiplayerID);
		}
	}

	/// <summary>回标题时清理占用标记与每日去重缓存。</summary>
	public void OnReturnedToTitle()
	{
		ClearAllBusyTalk();
		ResetDaily(-1);
	}

	private StateProposalAck ApplyHostProposal(long fromFarmerId, DialogueStateProposal? proposal)
	{
		int authoritativeToday = Context.IsWorldReady && Game1.Date != null ? Game1.Date.TotalDays : _currentDay;
		if (authoritativeToday > _currentDay)
		{
			ResetDaily(authoritativeToday);
		}
		if (proposal != null)
		{
			if (fromFarmerId != 0)
			{
				proposal.FarmerId = fromFarmerId;
			}
			if (string.IsNullOrWhiteSpace(proposal.FarmerName) && Context.IsWorldReady)
			{
				proposal.FarmerName = Game1.GetPlayer(proposal.FarmerId)?.Name ?? "农夫";
			}
			if (proposal.Day <= 0 && authoritativeToday > 0)
			{
				proposal.Day = authoritativeToday;
			}
		}

		StateProposalAck ack = StateProposalRules.Arbitrate(
			proposal,
			_seenProposalIds,
			_pairDailyCounts,
			authoritativeToday,
			_seenProposalOrder,
			_pairDailyOrder);
		if (!ack.Accepted || proposal == null)
		{
			return ack;
		}

		string rawNpc = proposal.NpcName.Trim();
		NPC? npc = Context.IsWorldReady ? Game1.getCharacterFromName(rawNpc, mustBeVillager: false) : null;
		string canonicalNpc = npc?.Name ?? rawNpc;
		string farmerName = string.IsNullOrWhiteSpace(proposal.FarmerName) ? "农夫" : proposal.FarmerName.Trim();
		string kind = string.IsNullOrWhiteSpace(proposal.Kind) ? "talk" : proposal.Kind.Trim().ToLowerInvariant();
		string summary = TextTools.Truncate(proposal.Summary.Trim(), StateProposalRules.MaxSummaryChars);
		GameDate today = GameState.Today;

		if (ack.AppliedMoodDelta != 0)
		{
			_social.Moods.Adjust(canonicalNpc, ack.AppliedMoodDelta);
		}

		if (Math.Abs(ack.AppliedPersonalityDelta) >= 0.0001f)
		{
			string traitKey = !string.IsNullOrWhiteSpace(proposal.PersonalityTrait)
				? proposal.PersonalityTrait.Trim()
				: (proposal.RomanceTarget || kind == "proposal" ? PersonalityAnchors.RomanticOpenness : PersonalityAnchors.Openness);
			string reason = string.IsNullOrWhiteSpace(summary) ? $"{farmerName}与{canonicalNpc}的互动" : summary;
			_social.Personality.RecordTurningPoint(canonicalNpc, traitKey, ack.AppliedPersonalityDelta, reason, today, isPrivate: proposal.KeepSecret);
		}

		if (!proposal.KeepSecret && !string.IsNullOrWhiteSpace(summary))
		{
			bool isProposal = kind == "proposal" || proposal.RomanceTarget;
			_social.RecordLedgerEvent(
				kind,
				$"{farmerName}与{canonicalNpc}：{summary}",
				new[] { canonicalNpc },
				null,
				today,
				importance: isProposal ? 0.85f : 0.5f,
				autoPinMilestone: isProposal);

			int hearts = Context.IsWorldReady ? (Game1.GetPlayer(proposal.FarmerId)?.getFriendshipLevelForNPC(canonicalNpc) ?? 0) / 250 : 0;
			NpcReaction reaction = new NpcReaction
			{
				Emotion = string.IsNullOrWhiteSpace(proposal.Emotion) ? Emotion.Neutral : proposal.Emotion,
				FriendshipPoints = proposal.FriendshipPoints,
				Reaction = summary
			};
			_social.Drama.RecordInfluence(canonicalNpc, summary, hearts, reaction, today.TotalDays);

			_social.Gossip.AddRemote(new DailyInteraction
			{
				Npc = canonicalNpc,
				Farmer = farmerName,
				Opener = summary,
				Reply = summary,
				Comeback = "",
				Face = string.IsNullOrWhiteSpace(proposal.Emotion) ? Emotion.Neutral : proposal.Emotion
			});
		}

		_ = _config();
		_log?.Debug($"联机提案：{farmerName} -> {canonicalNpc}（{kind}，心情 {ack.AppliedMoodDelta:+#;-#;0}，性格 {ack.AppliedPersonalityDelta:+0.00;-0.00;0.00}）。");
		return ack;
	}

	private void ApplyHostBusyTalk(long fromFarmerId, BusyTalkRequest req)
	{
		if (string.IsNullOrWhiteSpace(req.NpcName) || !Context.IsWorldReady)
		{
			return;
		}
		NPC? npc = Game1.getCharacterFromName(req.NpcName.Trim(), mustBeVillager: false);
		if (npc == null)
		{
			return;
		}
		long ownerId = fromFarmerId != 0 ? fromFarmerId : req.FarmerId;
		string ownerName = string.IsNullOrWhiteSpace(req.FarmerName)
			? (Game1.GetPlayer(ownerId)?.Name ?? "农夫")
			: req.FarmerName;

		if (req.Active)
		{
			if (!req.Force
				&& npc.modData.TryGetValue(BusyTalkTag.ModDataKey, out string? existing)
				&& BusyTalkTag.TryDecode(existing, out long currentOwner, out _)
				&& currentOwner != ownerId)
			{
				return;
			}
			npc.modData[BusyTalkTag.ModDataKey] = BusyTalkTag.Encode(ownerId, ownerName);
			return;
		}

		if (!req.Force
			&& npc.modData.TryGetValue(BusyTalkTag.ModDataKey, out string? current)
			&& BusyTalkTag.TryDecode(current, out long currentHolder, out _)
			&& currentHolder != ownerId)
		{
			return;
		}
		npc.modData.Remove(BusyTalkTag.ModDataKey);
	}

	private static void ClearBusyTalkForFarmer(long farmerId) => ClearBusyTalk(farmerId);

	private static void ClearAllBusyTalk() => ClearBusyTalk(null);

	private static void ClearBusyTalk(long? farmerId)
	{
		if (Game1.locations == null)
		{
			return;
		}
		Utility.ForEachLocation(loc =>
		{
			if (loc?.characters == null)
			{
				return true;
			}
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC? npc = loc.characters[i];
				if (npc == null)
				{
					continue;
				}
				if (farmerId is not long targetId)
				{
					npc.modData.Remove(BusyTalkTag.ModDataKey);
					continue;
				}
				if (!npc.modData.TryGetValue(BusyTalkTag.ModDataKey, out string? raw))
				{
					continue;
				}
				if (!BusyTalkTag.TryDecode(raw, out long ownerId, out _) || ownerId == targetId)
				{
					npc.modData.Remove(BusyTalkTag.ModDataKey);
				}
			}
			return true;
		}, includeInteriors: true, includeGenerated: true);
	}
}
