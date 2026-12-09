using System;
using AISV.Core.Dialogue;
using AISV.Core.Net;
using AISV.Core.Persona;
using AISV.Core.Social.Personality;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using StardewModdingAPI;
using StardewValley;

namespace AISV.UI.Dialogue;

/// <summary>联机对话防冲突占用标记（BusyTalk）与农场帮手状态提案提交。</summary>
public sealed partial class ConversationController
{
	private StateProposalService? _stateProposals;

	private string? _busyTalkNpc;

	private int _lastBusyHudTick = -1000;

	private string? _lastBusyHudNpc;

	/// <summary>联机状态提案与对话占用标记服务（由 ModEntry 注入）。</summary>
	public StateProposalService? StateProposals
	{
		get => _stateProposals;
		set => _stateProposals = value;
	}

	/// <summary>当前是否处于已连接同版本房主的联机客机。</summary>
	public Func<bool>? IsRemoteLinked { get; set; }

	/// <summary>检查 NPC 当前是否正在被另一位联机农夫占用交谈。</summary>
	public static bool IsBusyWithOtherFarmer(NPC? npc, out string holderName)
	{
		holderName = "";
		if (npc == null || !npc.modData.TryGetValue(BusyTalkTag.ModDataKey, out string? raw))
		{
			return false;
		}
		if (!BusyTalkTag.TryDecode(raw, out long holderId, out string decodedName))
		{
			return false;
		}
		long myId = Game1.player?.UniqueMultiplayerID ?? 0;
		if (holderId == myId)
		{
			return false;
		}
		holderName = string.IsNullOrWhiteSpace(decodedName) ? Tr.Get("bubble.someone", "他人") : decodedName;
		return true;
	}

	private bool TryBlockBusyNpc(NPC? npc)
	{
		if (npc == null || !_config().MultiplayerBusyBubbleOn || !IsBusyWithOtherFarmer(npc, out string holderName))
		{
			return false;
		}
		int now = Game1.ticks;
		if (now - _lastBusyHudTick >= 90 || !string.Equals(_lastBusyHudNpc, npc.Name, StringComparison.OrdinalIgnoreCase))
		{
			_lastBusyHudTick = now;
			_lastBusyHudNpc = npc.Name;
			string npcDisplay = _npcs.Names.Display(npc.Name);
			string text = Tr.Get("dialogue.busyWithOtherFarmer", "{{npc}}正忙着和{{farmer}}聊着，等会儿再打招呼吧。", ("npc", npcDisplay), ("farmer", holderName));
			Game1.addHUDMessage(new HUDMessage(text, HUDMessage.newQuest_type));
		}
		return true;
	}

	private void BeginBusyTalk(NPC? npc)
	{
		if (npc == null || string.IsNullOrWhiteSpace(npc.Name))
		{
			return;
		}
		if (_busyTalkNpc != null && !string.Equals(_busyTalkNpc, npc.Name, StringComparison.OrdinalIgnoreCase))
		{
			EndBusyTalk();
		}
		_busyTalkNpc = npc.Name;
		_stateProposals?.TrySetLocalBusyTalk(npc.Name, true);
	}

	private void EndBusyTalk(string? npcName = null)
	{
		if (!string.IsNullOrWhiteSpace(npcName))
		{
			_stateProposals?.TrySetLocalBusyTalk(npcName, false);
			if (string.Equals(_busyTalkNpc, npcName, StringComparison.OrdinalIgnoreCase))
			{
				_busyTalkNpc = null;
			}
			return;
		}
		if (_busyTalkNpc != null)
		{
			string prev = _busyTalkNpc;
			_busyTalkNpc = null;
			_stateProposals?.TrySetLocalBusyTalk(prev, false);
		}
	}

	private void SubmitDialogueStateProposal(
		NPC npc,
		string playerText,
		string historyReaction,
		bool keepSecret,
		NpcReaction reaction,
		int clampedPoints,
		GameDate today,
		string kind = "talk",
		int? moodOverride = null,
		string? keyMemoryOverride = null,
		bool forceRomance = false)
	{
		if (_stateProposals == null || Context.IsMainPlayer || IsRemoteLinked?.Invoke() == false)
		{
			return;
		}

		int rawMood = moodOverride ?? (reaction.Emotion ?? "").ToLowerInvariant() switch
		{
			"loved" or "happy" or "excited" or "joyful" or "grateful" => Math.Max(5, reaction.FriendshipPoints * 2),
			"upset" or "angry" or "annoyed" or "frustrated" => Math.Min(-5, reaction.FriendshipPoints * 2),
			"sad" or "disappointed" or "hurt" => Math.Min(-3, -reaction.FriendshipPoints),
			"neutral" => 0,
			_ => reaction.FriendshipPoints
		};
		int moodDelta = Math.Clamp(rawMood, -StateProposalRules.MaxMoodDelta, StateProposalRules.MaxMoodDelta);

		string npcLine = string.IsNullOrWhiteSpace(historyReaction) ? reaction.Reaction : historyReaction;
		string rawSummary = string.IsNullOrWhiteSpace(playerText)
			? npcLine
			: string.IsNullOrWhiteSpace(npcLine) ? playerText : $"{playerText} - {npcLine}";
		string summary = TextTools.Truncate(rawSummary.Trim(), StateProposalRules.MaxSummaryChars);

		bool romanceTarget = false;
		try
		{
			bool datingOrMarried = forceRomance
				|| GameState.IsSpouse(npc.Name)
				|| (Game1.player?.friendshipData.TryGetValue(npc.Name, out Friendship fs) == true && (fs.IsDating() || fs.IsMarried()));
			romanceTarget = npc.datable.Value && ChildSafety.AgeAllowsRomance(npc.Name, npc.Age, npc.datable.Value) && datingOrMarried;
		}
		catch
		{
		}

		string personalityTrait = "";
		float personalityDelta = 0f;
		if (moodDelta >= 6)
		{
			personalityTrait = romanceTarget ? PersonalityAnchors.RomanticOpenness : PersonalityAnchors.Openness;
			personalityDelta = Math.Clamp(0.03f, -StateProposalRules.MaxPersonalityDelta, StateProposalRules.MaxPersonalityDelta);
		}
		else if (moodDelta <= -5)
		{
			personalityTrait = PersonalityAnchors.Resentment;
			personalityDelta = Math.Clamp(0.03f, -StateProposalRules.MaxPersonalityDelta, StateProposalRules.MaxPersonalityDelta);
		}

		string keyMemory = !string.IsNullOrWhiteSpace(keyMemoryOverride)
			? TextTools.Truncate(keyMemoryOverride.Trim(), StateProposalRules.MaxSummaryChars)
			: "";
		if (keyMemory.Length == 0)
		{
			if (reaction.ActionResponse is { Accepted: true } actionResp && !string.IsNullOrWhiteSpace(actionResp.EventDescription))
			{
				keyMemory = TextTools.Truncate(actionResp.EventDescription.Trim(), StateProposalRules.MaxSummaryChars);
			}
			else if (clampedPoints >= 30 && !string.IsNullOrWhiteSpace(summary))
			{
				keyMemory = summary;
			}
		}

		long farmerId = Game1.player?.UniqueMultiplayerID ?? 0;
		string farmerName = Game1.player?.Name ?? "农夫";
		DialogueStateProposal proposal = new DialogueStateProposal
		{
			ProposalId = $"{farmerId}-{today.TotalDays}-{npc.Name}-{Guid.NewGuid():N}",
			FarmerId = farmerId,
			FarmerName = farmerName,
			NpcName = npc.Name,
			Kind = string.IsNullOrWhiteSpace(kind) ? "talk" : kind,
			Day = today.TotalDays,
			MoodDelta = moodDelta,
			FriendshipPoints = clampedPoints,
			Emotion = string.IsNullOrWhiteSpace(reaction.Emotion) ? Emotion.Neutral : reaction.Emotion,
			Summary = summary,
			KeepSecret = keepSecret,
			PersonalityTrait = personalityTrait,
			PersonalityDelta = personalityDelta,
			KeyMemory = keyMemory,
			RomanceTarget = romanceTarget
		};

		_stateProposals.SubmitFromClient(proposal);
	}
}
