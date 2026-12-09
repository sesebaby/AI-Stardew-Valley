using System;
using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Text;
using AISV.Game.Net;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using SObject = StardewValley.Object;

namespace AISV.Game.Auction;

/// <summary>
/// 拍卖沙龙联机仲裁服务：
/// - 客机通过 NetSync.Ask 发送出价/寄拍/跳过请求至房主，房主单线程执行 AuctionCasBook 原子校验；
/// - 客机出价前本地冻结保证金增量，被反超、流拍、查封或超时失败立即解冻退回，按 SettlementId 幂等核销；
/// - 房主通过 Channel + 实时状态推送向联机同伴同步当前轮次快照与舞台演出脉冲。
/// </summary>
public sealed class AuctionNetService
{
	public const string BidOp = "auction.bid";
	public const string ConsignOp = "auction.consign";
	public const string PassOp = "auction.pass";
	public const string StartOp = "auction.start";
	public const string EscrowDeltaOp = "auction.escrow_delta";
	public const string StageVfxOp = "auction.stage_vfx";
	public const string StatePushOp = "auction.state_push";
	public const string StateChannel = "auction.state";
	public const string PendingAckOp = "auction.pending_ack";
	public const string PendingChannel = "auction.pending";

	private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

	public sealed record BidRequest(string LotId, long ExpectedVersion, int Amount, int AvailableGold, string FarmerName);

	public sealed record BidReply(
		bool Ok,
		BidCasStatus Status,
		long NewVersion,
		int CurrentBid,
		string HighestBidderId,
		int FrozenEscrow,
		int RefundedEscrow,
		string Message);

	public sealed record ConsignRequest(
		string QualifiedItemId,
		int Stack,
		int Quality,
		int ReservePrice,
		bool IsStolen,
		string StolenVictim,
		bool HasDisguiseWrap,
		string OwnerId,
		string Title,
		string StoryHint,
		string FarmerName,
		int StolenDay = 0,
		bool IsHeirloom = false,
		string HeirloomOwner = "",
		string HeirloomTitle = "",
		string HeirloomStory = "",
		string HeirloomLotId = "");

	public sealed record ConsignReply(bool Ok, string LotId, string Message);

	public sealed record PassRequest(string LotId, string FarmerName);

	public sealed record StartRequest(string Mode, string FarmerName);

	public sealed record StartReply(bool Ok, string Message);

	public sealed record EscrowDeltaNotice(
		string SettlementId,
		long FarmerId,
		int RefundGold,
		int FineGold,
		bool ResetEscrow,
		string AwardQualifiedItemId,
		int AwardStack,
		int AwardQuality,
		string AwardOwner,
		string AwardTitle,
		string AwardStory,
		bool AwardIsStolen,
		string AwardStolenVictim,
		string HudMessage,
		string SoundName,
		int AwardStolenDay = 0,
		bool AwardIsHeirloom = false,
		string AwardHeirloomLotId = "",
		bool IsEscrowReturn = false,
		string BustVictim = "",
		int BustFriendshipPenalty = 0,
		string AuctionId = "");

	public sealed record PendingAck(List<string> SettlementIds);

	public sealed record StageVfxNotice(AuctionVfxCue Cue, int TileX, int TileY, string Venue);

	private readonly NetSync _net;
	private readonly AuctionService _auction;
	private readonly Func<ModConfig> _config;
	private readonly ILog _log;
	private readonly HashSet<string> _appliedSettlements = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<long, List<EscrowDeltaNotice>> _pendingNoticesByFarmer = new();

	private AuctionRoundState? _remoteState;
	private int _localEscrowHeld;
	private string _localEscrowLotId = "";
	private string _localEscrowAuctionId = "";
	private int _dayEndLocalRefundCredit;
	private string _dayEndLocalRefundedAuctionId = "";
	private bool _bidInFlight;
	private bool _wired;

	public AuctionNetService(NetSync net, AuctionService auction, Func<ModConfig> config, ILog? log = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_auction = auction ?? throw new ArgumentNullException(nameof(auction));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log ?? new NullLog();
		_auction.Net = this;
		Wire();
	}

	public AuctionRoundState? RemoteState => _remoteState;

	public int LocalEscrowHeld => _localEscrowHeld;

	public bool CanCoopAuction => _config().ModOn && _config().AuctionOn && _net.Linked;

	public void Wire()
	{
		if (_wired)
		{
			return;
		}
		_wired = true;
		_net.On<BidRequest>(BidOp, (from, req) => Context.IsMainPlayer ? _auction.HandleHostRemoteBid(from, req) : null);
		_net.On<ConsignRequest>(ConsignOp, (from, req) => Context.IsMainPlayer ? _auction.HandleHostRemoteConsign(from, req) : null);
		_net.On<PassRequest>(PassOp, (from, req) =>
		{
			if (Context.IsMainPlayer)
			{
				_auction.HandleHostRemotePass(from, req);
			}
		});
		_net.On<StartRequest>(StartOp, (from, req) => Context.IsMainPlayer ? _auction.HandleHostRemoteStart(from, req) : null);
		_net.On<EscrowDeltaNotice>(EscrowDeltaOp, (_, notice) => ApplyEscrowDeltaNotice(notice));
		_net.On<StageVfxNotice>(StageVfxOp, (_, notice) => ApplyStageVfxNotice(notice));
		_net.On<AuctionRoundState>(StatePushOp, (_, state) => ApplyRemoteState(state));
		_net.On<PendingAck>(PendingAckOp, (from, ack) =>
		{
			if (Context.IsMainPlayer)
			{
				AcknowledgePendingNotices(from, ack);
			}
		});
		_net.Channel(StateChannel, ExportRoundState, ImportRoundState);
		_net.Channel(PendingChannel, ExportPendingNotices, ImportPendingNotices);
	}

	public void BroadcastStateSnapshot()
	{
		if (!Context.IsMainPlayer || !Context.IsMultiplayer || _net.Peers.Count == 0)
		{
			return;
		}
		AuctionRoundState snapshot = _auction.GetRoundSnapshot();
		foreach (long peerId in _net.Peers)
		{
			_net.ToFarmer(peerId, StatePushOp, snapshot);
		}
	}

	public void BroadcastStageVfx(AuctionVfxCue cue, Point tile, string venue)
	{
		if (!Context.IsMainPlayer || !Context.IsMultiplayer || _net.Peers.Count == 0 || cue == AuctionVfxCue.None)
		{
			return;
		}
		StageVfxNotice notice = new(cue, tile.X, tile.Y, venue ?? "");
		foreach (long peerId in _net.Peers)
		{
			_net.ToFarmer(peerId, StageVfxOp, notice);
		}
	}

	public void SendEscrowDeltaToFarmer(long farmerId, EscrowDeltaNotice notice)
	{
		if (notice == null || farmerId == 0)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(notice.SettlementId))
		{
			notice = notice with { SettlementId = $"auto:{farmerId}:{Guid.NewGuid():N}" };
		}
		if (Game1.player != null && farmerId == Game1.player.UniqueMultiplayerID)
		{
			ApplyEscrowDeltaNotice(notice);
			return;
		}
		if (Context.IsMainPlayer)
		{
			if (!_net.ToFarmer(farmerId, EscrowDeltaOp, notice))
			{
				QueuePendingNotice(farmerId, notice);
			}
		}
	}

	/// <summary>客机或单人本机冻结增量保证金（出价前调用）。</summary>
	public bool TryHoldLocalEscrow(string lotId, int targetAmount, out int deltaHeld)
	{
		deltaHeld = 0;
		if (Game1.player == null || targetAmount <= 0)
		{
			return false;
		}
		if (!string.Equals(_localEscrowLotId, lotId, StringComparison.OrdinalIgnoreCase))
		{
			if (_localEscrowHeld > 0 && !string.IsNullOrWhiteSpace(_localEscrowLotId))
			{
				return false;
			}
			_localEscrowLotId = lotId ?? "";
			_localEscrowHeld = 0;
		}
		int needed = Math.Max(0, targetAmount - _localEscrowHeld);
		if (Game1.player.Money < needed)
		{
			return false;
		}
		if (needed > 0)
		{
			Game1.player.Money -= needed;
			_localEscrowHeld += needed;
			deltaHeld = needed;
		}
		_localEscrowAuctionId = _remoteState?.AuctionId ?? _localEscrowAuctionId;
		return true;
	}

	/// <summary>CAS 被拒绝或请求超时时立即解冻退回本地增量保证金。</summary>
	public void RollbackLocalEscrow(int deltaHeld)
	{
		if (deltaHeld <= 0 || Game1.player == null)
		{
			return;
		}
		int refund = Math.Min(deltaHeld, _localEscrowHeld);
		_localEscrowHeld = Math.Max(0, _localEscrowHeld - refund);
		if (_localEscrowHeld == 0)
		{
			_localEscrowLotId = "";
			_localEscrowAuctionId = "";
		}
		Game1.player.Money += refund;
	}

	public void ConfirmLocalEscrow(string lotId, int totalHeld)
	{
		_localEscrowLotId = lotId ?? "";
		_localEscrowHeld = Math.Max(0, totalHeld);
		if (_localEscrowHeld == 0)
		{
			_localEscrowLotId = "";
			_localEscrowAuctionId = "";
		}
	}

	public void RequestRemoteBid(
		string lotId,
		long expectedVersion,
		int amount,
		Action<BidReply?> onDone)
	{
		if (!_net.Linked || Game1.player == null)
		{
			onDone(null);
			return;
		}
		if (_bidInFlight)
		{
			onDone(new BidReply(false, BidCasStatus.StaleVersion, expectedVersion, 0, "", _localEscrowHeld, 0, Tr.Get("auction.cas.stale", "慢了一步，有人刚出过更高的价。")));
			return;
		}
		if (_localEscrowHeld > 0 && !string.IsNullOrWhiteSpace(_localEscrowLotId) && !string.Equals(_localEscrowLotId, lotId, StringComparison.OrdinalIgnoreCase))
		{
			onDone(new BidReply(false, BidCasStatus.LotClosed, expectedVersion, 0, "", _localEscrowHeld, 0, Tr.Get("auction.cas.closed", "这件拍品已进入结算。")));
			return;
		}
		if (!TryHoldLocalEscrow(lotId, amount, out int deltaHeld))
		{
			onDone(new BidReply(false, BidCasStatus.InsufficientEscrow, expectedVersion, 0, "", _localEscrowHeld, 0, Tr.Get("auction.bid.noGold", "手头金币不足以冻结本次出价保证金。")));
			return;
		}

		int availableAfterHold = Game1.player.Money;
		BidRequest req = new(lotId, expectedVersion, amount, availableAfterHold + _localEscrowHeld, Game1.player.Name ?? "Farmer");
		_bidInFlight = true;
		_net.Ask<BidRequest, BidReply>(BidOp, req, reply =>
		{
			_bidInFlight = false;
			if (reply == null || !reply.Ok)
			{
				RollbackLocalEscrow(deltaHeld);
				if (reply == null)
				{
					onDone(new BidReply(false, BidCasStatus.StaleVersion, expectedVersion, 0, "", _localEscrowHeld, 0, Tr.Get("auction.net.timeout", "房主未响应，已退回本次出价保证金。")));
					return;
				}
			}
			else
			{
				ConfirmLocalEscrow(lotId, reply.FrozenEscrow);
			}
			onDone(reply);
		}, seconds: 10);
	}

	public void RequestRemoteConsign(ConsignRequest req, Action<ConsignReply?> onDone)
	{
		if (!_net.Linked)
		{
			onDone(null);
			return;
		}
		_net.Ask<ConsignRequest, ConsignReply>(ConsignOp, req, onDone, seconds: 12);
	}

	public void RequestRemotePass(string lotId)
	{
		if (_net.Linked && Game1.player != null)
		{
			_net.ToHost(PassOp, new PassRequest(lotId, Game1.player.Name ?? "Farmer"));
		}
	}

	public void RequestRemoteStart(string mode, Action<StartReply?> onDone)
	{
		if (!_net.Linked || Game1.player == null)
		{
			onDone(null);
			return;
		}
		_net.Ask<StartRequest, StartReply>(StartOp, new StartRequest(mode, Game1.player.Name ?? "Farmer"), onDone, seconds: 12);
	}

	public void OnPeerDisconnected(long peerId)
	{
		if (Context.IsMainPlayer)
		{
			_auction.HandlePeerDisconnected(peerId);
		}
	}

	public void OnDayEnding()
	{
		_bidInFlight = false;
		if (Context.IsMainPlayer)
		{
			FlushPendingNoticesToOfflineFarmers();
		}
		else if (_localEscrowHeld > 0 && Game1.player != null)
		{
			int selfRefund = _localEscrowHeld;
			Game1.player.Money += selfRefund;
			_dayEndLocalRefundCredit += selfRefund;
			_dayEndLocalRefundedAuctionId = _localEscrowAuctionId;
		}
		_localEscrowHeld = 0;
		_localEscrowLotId = "";
		_localEscrowAuctionId = "";
	}

	public void OnReturnedToTitle()
	{
		_remoteState = null;
		_localEscrowHeld = 0;
		_localEscrowLotId = "";
		_localEscrowAuctionId = "";
		_dayEndLocalRefundCredit = 0;
		_dayEndLocalRefundedAuctionId = "";
		_bidInFlight = false;
		_appliedSettlements.Clear();
		_pendingNoticesByFarmer.Clear();
	}

	private void ApplyEscrowDeltaNotice(EscrowDeltaNotice? notice)
	{
		if (notice == null || Game1.player == null)
		{
			return;
		}
		if (!string.IsNullOrWhiteSpace(notice.SettlementId) && !_appliedSettlements.Add(notice.SettlementId))
		{
			return;
		}
		int refundToApply = Math.Max(0, notice.RefundGold);
		if (notice.IsEscrowReturn && refundToApply > 0 && _dayEndLocalRefundCredit > 0
			&& (string.IsNullOrWhiteSpace(notice.AuctionId) || string.IsNullOrWhiteSpace(_dayEndLocalRefundedAuctionId)
				|| string.Equals(notice.AuctionId, _dayEndLocalRefundedAuctionId, StringComparison.OrdinalIgnoreCase)))
		{
			int alreadyRefunded = Math.Min(refundToApply, _dayEndLocalRefundCredit);
			_dayEndLocalRefundCredit -= alreadyRefunded;
			refundToApply -= alreadyRefunded;
			if (_dayEndLocalRefundCredit <= 0)
			{
				_dayEndLocalRefundedAuctionId = "";
			}
		}
		if (refundToApply > 0)
		{
			Game1.player.Money += refundToApply;
		}
		if (notice.ResetEscrow)
		{
			_localEscrowHeld = 0;
			_localEscrowLotId = "";
			_localEscrowAuctionId = "";
		}
		else if (notice.RefundGold > 0)
		{
			_localEscrowHeld = Math.Max(0, _localEscrowHeld - notice.RefundGold);
			if (_localEscrowHeld == 0)
			{
				_localEscrowLotId = "";
				_localEscrowAuctionId = "";
			}
		}
		if (notice.FineGold > 0)
		{
			Game1.player.Money = Math.Max(0, Game1.player.Money - notice.FineGold);
		}
		if (notice.BustFriendshipPenalty != 0 && !string.IsNullOrWhiteSpace(notice.BustVictim)
			&& Game1.getCharacterFromName(notice.BustVictim) is NPC bustVictimNpc)
		{
			Game1.player.changeFriendship(notice.BustFriendshipPenalty, bustVictimNpc);
		}
		if (!string.IsNullOrWhiteSpace(notice.AwardQualifiedItemId))
		{
			Item? award = CreateAwardItem(notice);
			if (award != null)
			{
				if (!Game1.player.addItemToInventoryBool(award))
				{
					Game1.createItemDebris(award, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
				}
			}
		}
		if (!string.IsNullOrWhiteSpace(notice.SoundName))
		{
			try
			{
				Game1.playSound(notice.SoundName);
			}
			catch
			{
			}
		}
		if (!string.IsNullOrWhiteSpace(notice.HudMessage))
		{
			Game1.addHUDMessage(new HUDMessage(notice.HudMessage, notice.FineGold > 0 ? HUDMessage.error_type : HUDMessage.newQuest_type));
		}
	}

	private static Item? CreateAwardItem(EscrowDeltaNotice n)
	{
		Item? item = ItemRegistry.Create(n.AwardQualifiedItemId, Math.Max(1, n.AwardStack), Math.Clamp(n.AwardQuality, 0, 4), allowNull: true);
		if (item == null)
		{
			return null;
		}
		item.Stack = Math.Max(1, n.AwardStack);
		if (item is SObject o)
		{
			o.Quality = Math.Clamp(n.AwardQuality, 0, 4);
		}
		if (n.AwardIsHeirloom)
		{
			foreach (KeyValuePair<string, string> kv in AuctionContracts.BuildHeirloomTags(n.AwardOwner, n.AwardTitle, n.AwardStory, n.AwardHeirloomLotId))
			{
				item.modData[kv.Key] = kv.Value;
			}
		}
		if (n.AwardIsStolen)
		{
			foreach (KeyValuePair<string, string> kv in StolenItemContract.BuildTags(true, n.AwardStolenVictim, n.AwardStolenDay))
			{
				item.modData[kv.Key] = kv.Value;
			}
		}
		return item;
	}

	private void QueuePendingNotice(long farmerId, EscrowDeltaNotice notice)
	{
		if (!_pendingNoticesByFarmer.TryGetValue(farmerId, out List<EscrowDeltaNotice>? list))
		{
			list = new List<EscrowDeltaNotice>();
			_pendingNoticesByFarmer[farmerId] = list;
		}
		if (!string.IsNullOrWhiteSpace(notice.SettlementId)
			&& list.Exists(existing => string.Equals(existing.SettlementId, notice.SettlementId, StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		list.Add(notice);
	}

	private void AcknowledgePendingNotices(long fromFarmerId, PendingAck? ack)
	{
		if (ack?.SettlementIds == null || ack.SettlementIds.Count == 0
			|| !_pendingNoticesByFarmer.TryGetValue(fromFarmerId, out List<EscrowDeltaNotice>? list))
		{
			return;
		}
		HashSet<string> acked = new(ack.SettlementIds, StringComparer.OrdinalIgnoreCase);
		list.RemoveAll(n => !string.IsNullOrWhiteSpace(n.SettlementId) && acked.Contains(n.SettlementId));
		if (list.Count == 0)
		{
			_pendingNoticesByFarmer.Remove(fromFarmerId);
		}
	}

	private string ExportPendingNotices()
	{
		if (!Context.IsMainPlayer || _pendingNoticesByFarmer.Count == 0)
		{
			return "";
		}
		return JsonSerializer.Serialize(_pendingNoticesByFarmer, Json);
	}

	private void ImportPendingNotices(string raw)
	{
		if (Context.IsMainPlayer || string.IsNullOrWhiteSpace(raw) || Game1.player == null)
		{
			return;
		}
		try
		{
			Dictionary<long, List<EscrowDeltaNotice>>? all = JsonSerializer.Deserialize<Dictionary<long, List<EscrowDeltaNotice>>>(raw, Json);
			if (all == null || !all.TryGetValue(Game1.player.UniqueMultiplayerID, out List<EscrowDeltaNotice>? mine) || mine.Count == 0)
			{
				return;
			}
			List<string> ackIds = new(mine.Count);
			foreach (EscrowDeltaNotice notice in mine)
			{
				ApplyEscrowDeltaNotice(notice);
				if (!string.IsNullOrWhiteSpace(notice.SettlementId))
				{
					ackIds.Add(notice.SettlementId);
				}
			}
			if (ackIds.Count > 0 && _net.Linked)
			{
				_net.ToHost(PendingAckOp, new PendingAck(ackIds));
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"拍卖联机待结算消息同步失败：{ex.Message}");
		}
	}

	private void FlushPendingNoticesToOfflineFarmers()
	{
		if (!Context.IsMainPlayer || _pendingNoticesByFarmer.Count == 0)
		{
			return;
		}
		foreach (KeyValuePair<long, List<EscrowDeltaNotice>> kv in _pendingNoticesByFarmer)
		{
			Farmer? target = Game1.GetPlayer(kv.Key, onlyOnline: false);
			if (target == null)
			{
				continue;
			}
			foreach (EscrowDeltaNotice notice in kv.Value)
			{
				if (notice.RefundGold > 0)
				{
					target.Money += notice.RefundGold;
				}
				if (notice.FineGold > 0)
				{
					target.Money = Math.Max(0, target.Money - notice.FineGold);
				}
				if (notice.BustFriendshipPenalty != 0 && !string.IsNullOrWhiteSpace(notice.BustVictim)
					&& Game1.getCharacterFromName(notice.BustVictim) is NPC victimNpc)
				{
					target.changeFriendship(notice.BustFriendshipPenalty, victimNpc);
				}
				if (!string.IsNullOrWhiteSpace(notice.AwardQualifiedItemId))
				{
					Item? award = CreateAwardItem(notice);
					if (award != null && !target.addItemToInventoryBool(award))
					{
						target.team.returnedDonations.Add(award);
					}
				}
			}
		}
		_pendingNoticesByFarmer.Clear();
	}

	private void ApplyStageVfxNotice(StageVfxNotice? notice)
	{
		if (notice == null || Context.IsMainPlayer)
		{
			return;
		}
		if (Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, notice.Venue, StringComparison.OrdinalIgnoreCase))
		{
			_auction.Stage.TriggerCue(notice.Cue, new Vector2(notice.TileX * 64f + 32f, notice.TileY * 64f + 32f));
		}
	}

	private void ApplyRemoteState(AuctionRoundState? state)
	{
		if (state == null || Context.IsMainPlayer)
		{
			return;
		}
		if (!string.IsNullOrWhiteSpace(state.AuctionId)
			&& !string.Equals(state.AuctionId, _dayEndLocalRefundedAuctionId, StringComparison.OrdinalIgnoreCase)
			&& state.Phase is not (LotPhase.Cancelled or LotPhase.Scheduled))
		{
			_dayEndLocalRefundCredit = 0;
			_dayEndLocalRefundedAuctionId = "";
		}
		_remoteState = state;
		_auction.SyncStageFromState(state);
	}

	private string ExportRoundState()
	{
		if (!Context.IsMainPlayer)
		{
			return "";
		}
		return JsonSerializer.Serialize(_auction.GetRoundSnapshot(), Json);
	}

	private void ImportRoundState(string raw)
	{
		if (Context.IsMainPlayer || string.IsNullOrWhiteSpace(raw))
		{
			return;
		}
		try
		{
			AuctionRoundState? state = JsonSerializer.Deserialize<AuctionRoundState>(raw, Json);
			if (state != null)
			{
				ApplyRemoteState(state);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"拍卖联机状态反序列化失败：{ex.Message}");
		}
	}
}
