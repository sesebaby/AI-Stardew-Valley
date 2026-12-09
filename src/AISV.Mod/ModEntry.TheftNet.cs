using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Compat;
using AISV.Game.Awareness;
using AISV.Game.Consequences;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.UI.Theme;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>联机偷盗同步、农场帮手目击回应与同图头顶气泡广播。</summary>
public sealed partial class ModEntry
{
	private readonly HashSet<string> _handledRemoteTheftIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private void WireTheftAndBubbleNet()
	{
		_consequences.WireNet(_net);

		_thief.Recorded = OnThiefRecordedLocal;
		_thief.CaughtBy = OnThiefCaughtLocal;
		_thief.NoticedLoss = OnTheftNoticedLocal;
		_thief.Reported = OnThiefReportedLocal;

		_approaches.RequestHostApproach = OnFarmhandRequestHostApproach;
		HeadBubbles.OnBubbleShown = OnLocalBubbleShown;

		_net.On<NetOps.TheftReportPayload>(NetOps.TheftReport, OnHostTheftReportReceived);
		_net.On<NetOps.SpeechBubblePayload>(NetOps.SpeechBubble, OnSpeechBubbleReceived);
		_net.On<NetOps.WitnessApproachPayload>(NetOps.WitnessApproach, OnHostWitnessApproachReceived);
		_net.ReturnedToTitle += () => _handledRemoteTheftIds.Clear();
	}

	// ---------------- 偷盗本地 / 联机分流 ----------------

	private void OnThiefRecordedLocal(TheftRecord r)
	{
		if (_net.Linked)
		{
			return;
		}
		_ledger.OnTheft(r);
	}

	private void OnThiefCaughtLocal(string npc)
	{
		if (_net.Linked || string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		_consequences.TheftCaught(npc, Game1.player?.UniqueMultiplayerID ?? 0, Game1.player?.Name);
	}

	private void OnTheftNoticedLocal(TheftRecord r, string place)
	{
		if (_net.Linked)
		{
			return;
		}
		OnTheftNoticed(r, place);
	}

	private void OnThiefReportedLocal(TheftRecord r, string placeDisplay, IReadOnlyList<string> witnesses)
	{
		if (!_net.Linked || Context.IsMainPlayer || r == null)
		{
			return;
		}
		string caughtNpc = r.Caught
			? (r.Kind == TheftRecord.Pickpocket ? (r.Victims.FirstOrDefault() ?? r.CaughtBy) : r.CaughtBy)
			: "";
		_net.ToHost(NetOps.TheftReport, new NetOps.TheftReportPayload(
			Record: r,
			FarmerId: Game1.player?.UniqueMultiplayerID ?? 0,
			FarmerName: AwarenessSystem.PlayerName,
			PlaceDisplay: string.IsNullOrWhiteSpace(placeDisplay) ? r.Location : placeDisplay,
			Witnesses: witnesses?.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? new List<string>(),
			LossNoticed: TheftRules.LossNoticed(r),
			CaughtNpc: caughtNpc ?? ""));
	}

	private void OnHostTheftReportReceived(long from, NetOps.TheftReportPayload p)
	{
		if (!Context.IsMainPlayer || p?.Record == null)
		{
			return;
		}
		TheftRecord r = p.Record;
		if (string.IsNullOrWhiteSpace(r.Id))
		{
			r.Id = $"t{r.Day}-{r.Time}-{Guid.NewGuid().ToString("N")[..6]}";
		}
		if (!_handledRemoteTheftIds.Add(r.Id))
		{
			return;
		}
		if (_handledRemoteTheftIds.Count > 400)
		{
			_handledRemoteTheftIds.Clear();
			_handledRemoteTheftIds.Add(r.Id);
		}

		long farmerId = from != 0 ? from : p.FarmerId;
		Farmer? offender = farmerId != 0 ? Game1.GetPlayer(farmerId) : null;
		string farmerName = !string.IsNullOrWhiteSpace(p.FarmerName)
			? p.FarmerName.Trim()
			: (!string.IsNullOrWhiteSpace(offender?.Name) ? offender.Name : "农夫");
		string placeDisplay = !string.IsNullOrWhiteSpace(p.PlaceDisplay) ? p.PlaceDisplay : r.Location;

		if (!_thief.Log.All.Any(existing => string.Equals(existing.Id, r.Id, StringComparison.OrdinalIgnoreCase)))
		{
			_thief.Log.Add(r);
		}
		_ledger.OnTheft(r);

		List<string> victimsList = r.Victims ?? new List<string>();
		bool lossNoticed = p.LossNoticed || TheftRules.LossNoticed(r);
		if (lossNoticed)
		{
			OnTheftNoticed(r, placeDisplay);
		}
		else
		{
			List<string> knowers = (p.Witnesses ?? new List<string>())
				.Concat(string.IsNullOrWhiteSpace(p.CaughtNpc) ? Array.Empty<string>() : new[] { p.CaughtNpc })
				.Concat(victimsList)
				.Where(n => !string.IsNullOrWhiteSpace(n) && _npcs.IsEnabled(n))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			if (knowers.Count > 0)
			{
				string loot = TheftText.Loot(r.Items, r.Coins);
				string victims = victimsList.Count > 0
					? string.Join("、", victimsList.Select(_npcs.Names.Display))
					: placeDisplay;
				string gossip = r.Caught
					? $"{farmerName}偷{victims}的东西时被当场抓住了。"
					: $"有人看见{farmerName}在{placeDisplay}偷拿了{victims}的{(loot.Length > 0 ? loot : "东西")}。";
				_social.Gossip.AddLowKey(gossip, knowers, "stardew_thief", r.Id, GameState.Today);
				int moodDrop = r.Caught ? -6 : -4;
				foreach (string witness in knowers)
				{
					_social.Moods.Adjust(witness, moodDrop);
					_dialogue.Invalidate(witness);
				}
			}
		}

		string caughtNpc = r.Caught
			? (!string.IsNullOrWhiteSpace(p.CaughtNpc)
				? p.CaughtNpc
				: (r.Kind == TheftRecord.Pickpocket ? (victimsList.FirstOrDefault() ?? r.CaughtBy) : r.CaughtBy))
			: "";
		bool isBurglary = string.Equals(r.Kind, TheftRecord.Burglary, StringComparison.OrdinalIgnoreCase);
		string reactionLine = ConsequenceService.TheftReactionLine(r.Caught, isBurglary);

		if (farmerId != 0 && farmerId != (Game1.player?.UniqueMultiplayerID ?? 0))
		{
			TriggerHostTheftWitnessReaction(r, p, caughtNpc, farmerId, offender, reactionLine);
		}

		if (r.Caught && !string.IsNullOrWhiteSpace(caughtNpc))
		{
			_consequences.TheftCaught(caughtNpc, farmerId, farmerName, reactionLine);
		}

		_log.Debug($"联机偷窃同步：{farmerName}({farmerId}) {r.Kind} @ {placeDisplay}，caught={r.Caught}，witnesses={p.Witnesses?.Count ?? 0}。");
	}

	/// <summary>房主权威目击回应：即使农场帮手未开 AI，也在房主端播头顶气泡（同图广播至房主与农场帮手）并安排权威走过去。</summary>
	private void TriggerHostTheftWitnessReaction(
		TheftRecord r,
		NetOps.TheftReportPayload p,
		string caughtNpc,
		long farmerId,
		Farmer? offender,
		string reactionLine)
	{
		string? primaryName = !string.IsNullOrWhiteSpace(caughtNpc)
			? caughtNpc
			: p.Witnesses?.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
		if (string.IsNullOrWhiteSpace(primaryName))
		{
			return;
		}
		NPC? npc = Game1.getCharacterFromName(primaryName);
		if (npc?.currentLocation == null)
		{
			return;
		}
		bool sameLocationAsOffender = offender?.currentLocation != null && npc.currentLocation == offender.currentLocation;
		bool sameLocationAsTheft = string.Equals(npc.currentLocation.NameOrUniqueName, r.Location, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(npc.currentLocation.Name, r.Location, StringComparison.OrdinalIgnoreCase);
		if (!sameLocationAsOffender && !sameLocationAsTheft)
		{
			return;
		}

		int emote = r.Caught ? 12 : 16;
		if (sameLocationAsOffender && offender != null)
		{
			npc.faceTowardFarmerForPeriod(4500, 12, false, offender);
		}
		npc.doEmote(emote);
		NpcSpeech.Say(npc, reactionLine, 4500);
		if (sameLocationAsOffender || _config.SeekIndoors)
		{
			_approaches.EnqueueRemoteWalk(npc.Name, npc.currentLocation.NameOrUniqueName, farmerId, emote, urgent: true, mayEnter: _config.SeekIndoors);
		}
	}

	// ---------------- 农场帮手目击走过来同步 ----------------

	private void OnFarmhandRequestHostApproach(string npcName, string locationName, int emote, bool urgent, bool mayEnter)
	{
		if (Context.IsMainPlayer || !_net.Linked || string.IsNullOrWhiteSpace(npcName) || Game1.player == null)
		{
			return;
		}
		_net.ToHost(NetOps.WitnessApproach, new NetOps.WitnessApproachPayload(
			NpcName: npcName,
			LocationName: locationName ?? "",
			TargetFarmerId: Game1.player.UniqueMultiplayerID,
			Emote: emote,
			Urgent: urgent,
			MayEnter: mayEnter));
	}

	private void OnHostWitnessApproachReceived(long from, NetOps.WitnessApproachPayload p)
	{
		if (!Context.IsMainPlayer || p == null || string.IsNullOrWhiteSpace(p.NpcName))
		{
			return;
		}
		long targetFarmerId = from != 0 ? from : p.TargetFarmerId;
		_approaches.EnqueueRemoteWalk(p.NpcName, p.LocationName, targetFarmerId, p.Emote, p.Urgent, p.MayEnter);
	}

	// ---------------- 同图头顶气泡广播 ----------------

	private void OnLocalBubbleShown(string npcName, string locationName, string text, int durationMs)
	{
		if (!Context.IsWorldReady || !Context.IsMultiplayer || Game1.eventUp
			|| string.IsNullOrWhiteSpace(npcName) || string.IsNullOrWhiteSpace(locationName) || string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		NetOps.SpeechBubblePayload payload = new NetOps.SpeechBubblePayload(npcName, locationName, text, durationMs);
		if (Context.IsMainPlayer)
		{
			BroadcastBubbleToSameLocationPeers(payload, excludeFarmerId: 0);
		}
		else if (_net.Linked)
		{
			_net.ToHost(NetOps.SpeechBubble, payload);
		}
	}

	private void OnSpeechBubbleReceived(long from, NetOps.SpeechBubblePayload p)
	{
		if (!Context.IsWorldReady || p == null || Game1.eventUp)
		{
			return;
		}
		HeadBubbles.ShowRemote(p.NpcName, p.LocationName, p.Text, p.DurationMs);
		if (Context.IsMainPlayer)
		{
			BroadcastBubbleToSameLocationPeers(p, excludeFarmerId: from);
		}
	}

	private void BroadcastBubbleToSameLocationPeers(NetOps.SpeechBubblePayload p, long excludeFarmerId)
	{
		if (_net.Peers.Count == 0)
		{
			return;
		}
		foreach (long peerId in _net.Peers)
		{
			if (peerId == excludeFarmerId)
			{
				continue;
			}
			GameLocation? peerLoc = Game1.GetPlayer(peerId)?.currentLocation;
			if (peerLoc != null && (string.Equals(peerLoc.NameOrUniqueName, p.LocationName, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(peerLoc.Name, p.LocationName, StringComparison.OrdinalIgnoreCase)))
			{
				_net.ToFarmer(peerId, NetOps.SpeechBubble, p);
			}
		}
	}
}
