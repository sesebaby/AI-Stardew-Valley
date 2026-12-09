using System;
using System.Collections.Generic;
using System.Linq;

namespace AISV.Core.Auction;

/// <summary>CAS 抢拍仲裁状态码。</summary>
public enum BidCasStatus
{
	Accepted = 0,
	StaleVersion = 1,
	LotNotFound = 2,
	LotClosed = 3,
	SelfOutbid = 4,
	BidTooLow = 5,
	InsufficientEscrow = 6,
	InvalidAmount = 7
}

/// <summary>单次 CAS 出价请求结果（含版本号、当前价、玩家冻结保证金及被反超退还金额）。</summary>
public sealed record BidCasResult(
	bool Accepted,
	BidCasStatus Status,
	long NewVersion,
	int CurrentBid,
	string HighestBidderId,
	int FrozenEscrowTotal,
	int RefundedEscrow,
	long RefundedFarmerId,
	BidRecord? AppliedBid,
	string Reason);

/// <summary>单农夫在拍卖结算后的资金净变动（需扣款 / 释放 / 退还保证金）。</summary>
public sealed record EscrowSettlementDelta(
	long FarmerId,
	int EscrowHeld,
	int ChargedAmount,
	int RefundedAmount);

/// <summary>
/// 房主单线程线程安全的 CAS 拍卖仲裁账本：
/// 严格校对 <see cref="AuctionRoundState.Version"/>，原子拒绝过期并发出价、同价/低价出价与自己抬自己，
/// 实时冻结与释放客机玩家保证金（Escrow），并保证单件拍品按 settlementId 幂等结算。
/// </summary>
public sealed class AuctionCasBook
{
	public const int DefaultAntiSnipeExtensionTicks = 180;
	public const int DefaultSettlementPauseTicks = 120;

	private readonly object _gate = new object();

	private AuctionRoundState _round = new AuctionRoundState();

	public long Version
	{
		get
		{
			lock (_gate)
			{
				return _round.Version;
			}
		}
	}

	/// <summary>当前阶段剩余倒计时 tick 数（无堆分配快速读取，用于主机每帧 HUD 同步）。</summary>
	public int PhaseTicksRemaining
	{
		get
		{
			lock (_gate)
			{
				return _round.PhaseTicksRemaining;
			}
		}
	}

	/// <summary>开启一轮新的拍卖并重置内存态 CAS 账本。</summary>
	public void StartRound(AuctionRoundState state)
	{
		if (state == null)
		{
			throw new ArgumentNullException(nameof(state));
		}
		lock (_gate)
		{
			state.Lots ??= new List<AuctionLot>();
			state.Bids ??= new List<BidRecord>();
			state.Settlements ??= new List<AuctionSettlement>();
			state.PlayerEscrow ??= new Dictionary<long, int>();
			state.SettledLotIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			state.SettledIds ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			_round = state;
			if (_round.Lots.Count > 0 && _round.CurrentLotIndex < 0)
			{
				_round.CurrentLotIndex = 0;
				_round.Phase = LotPhase.OpeningCall;
			}
			_round.Version = Math.Max(1, _round.Version);
		}
	}

	/// <summary>切换到指定拍品索引并重置当前拍品的叫价状态。</summary>
	public bool TrySelectLot(int lotIndex, int phaseTicksRemaining = 600)
	{
		lock (_gate)
		{
			if (lotIndex < 0 || lotIndex >= _round.Lots.Count || _round.Lots[lotIndex] == null)
			{
				return false;
			}
			_round.CurrentLotIndex = lotIndex;
			_round.Phase = LotPhase.OpeningCall;
			_round.CurrentBid = 0;
			_round.HighestBidderId = "";
			_round.HighestBidderIsPlayer = false;
			_round.HighestBidderFarmerId = 0;
			_round.ExtensionCount = 0;
			_round.PlayerEscrow.Clear();
			_round.PhaseTicksRemaining = Math.Max(0, phaseTicksRemaining);
			_round.Version++;
			return true;
		}
	}

	/// <summary>取消当前拍卖轮次，清空玩家冻结保证金与当前叫价状态。</summary>
	public void CancelRound()
	{
		lock (_gate)
		{
			_round.Phase = LotPhase.Cancelled;
			_round.CurrentLotIndex = -1;
			_round.PhaseTicksRemaining = 0;
			_round.PlayerEscrow.Clear();
			_round.CurrentBid = 0;
			_round.HighestBidderId = "";
			_round.HighestBidderIsPlayer = false;
			_round.HighestBidderFarmerId = 0;
			_round.ExtensionCount = 0;
			_round.Version++;
		}
	}

	/// <summary>推进一次当前阶段剩余倒计时 tick（不递增 CAS Version，避免干扰并发出价乐观锁），返回递减后的剩余 tick 数。</summary>
	public int TickPhaseCountdown(int deltaTicks = 1)
	{
		lock (_gate)
		{
			if (deltaTicks <= 0)
			{
				return _round.PhaseTicksRemaining;
			}
			int next = Math.Max(0, _round.PhaseTicksRemaining - deltaTicks);
			_round.PhaseTicksRemaining = next;
			return next;
		}
	}

	/// <summary>直接设定当前阶段的剩余倒计时 tick 数（例如结算展示短暂停顿窗口）。</summary>
	public void SetPhaseTicksRemaining(int ticks)
	{
		lock (_gate)
		{
			_round.PhaseTicksRemaining = Math.Max(0, ticks);
		}
	}

	/// <summary>推进当前拍品倒计时阶段（仅在当前阶段仍处于活跃态时生效）。</summary>
	public LotPhase AdvancePhase(int nextPhaseTicks = 300)
	{
		lock (_gate)
		{
			AuctionLot? lot = _round.CurrentLot;
			if (lot == null)
			{
				return _round.Phase;
			}
			bool hasValidBid = !string.IsNullOrWhiteSpace(_round.HighestBidderId)
				&& _round.CurrentBid >= Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
			LotPhase next = AuctionRules.NextTimeoutPhase(_round.Phase, hasValidBid);
			if (next != _round.Phase)
			{
				_round.Phase = next;
				_round.PhaseTicksRemaining = Math.Max(0, nextPhaseTicks);
				_round.Version++;
			}
			return _round.Phase;
		}
	}

	/// <summary>
	/// 原子 CAS 出价入口：校验版本号、拍品状态、最低加价、防自己抬自己与玩家保证金后更新最高出价。
	/// </summary>
	public bool TryApplyBidCas(
		string lotId,
		long expectedVersion,
		string bidderId,
		int amount,
		int nowTick,
		out BidCasResult result,
		bool isPlayer = false,
		long farmerId = 0,
		string bidderDisplay = "",
		string callout = "",
		int availablePlayerGold = int.MaxValue,
		bool isSyndicate = false,
		IReadOnlyList<string>? poolMembers = null)
	{
		lock (_gate)
		{
			AuctionLot? lot = _round.CurrentLot;
			if (lot == null || !string.Equals(lot.LotId, lotId, StringComparison.OrdinalIgnoreCase))
			{
				result = Reject(BidCasStatus.LotNotFound, "lot_not_found");
				return false;
			}

			if (_round.Phase is not (LotPhase.OpeningCall or LotPhase.LiveBidding or LotPhase.GoingOnce or LotPhase.GoingTwice))
			{
				result = Reject(BidCasStatus.LotClosed, "lot_closed");
				return false;
			}

			if (expectedVersion != _round.Version)
			{
				result = Reject(BidCasStatus.StaleVersion, "stale_version");
				return false;
			}

			string cleanBidder = string.IsNullOrWhiteSpace(bidderId) ? "" : bidderId.Trim();
			if (cleanBidder.Length == 0 || amount <= 0)
			{
				result = Reject(BidCasStatus.InvalidAmount, "invalid_bid_or_bidder");
				return false;
			}

			bool isSelfOutbid = (isPlayer && _round.HighestBidderIsPlayer && _round.HighestBidderFarmerId == farmerId)
				|| (_round.HighestBidderIsPlayer == isPlayer
					&& string.Equals(_round.HighestBidderId, cleanBidder, StringComparison.OrdinalIgnoreCase));
			if (isSelfOutbid)
			{
				result = Reject(BidCasStatus.SelfOutbid, "self_outbid");
				return false;
			}

			int minIncrement = Math.Max(AuctionContracts.MinReservePrice, lot.MinIncrement);
			int reserve = Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
			long requiredMin = _round.CurrentBid <= 0 ? reserve : (long)_round.CurrentBid + minIncrement;
			if (requiredMin > int.MaxValue || amount < requiredMin)
			{
				int displayMin = (int)Math.Min(int.MaxValue, requiredMin);
				result = Reject(BidCasStatus.BidTooLow, $"bid_below_{displayMin}");
				return false;
			}

			// 计算玩家保证金冻结与前任玩家保证金解冻
			int currentFarmerHeld = isPlayer && _round.PlayerEscrow.TryGetValue(farmerId, out int held) ? Math.Max(0, held) : 0;
			if (isPlayer)
			{
				long additionalNeeded = Math.Max(0L, (long)amount - currentFarmerHeld);
				if (additionalNeeded > Math.Max(0, availablePlayerGold))
				{
					result = Reject(BidCasStatus.InsufficientEscrow, "insufficient_player_gold");
					return false;
				}
			}

			int refundedEscrow = 0;
			long refundedFarmerId = 0;
			if (_round.HighestBidderIsPlayer && (!_round.HighestBidderFarmerId.Equals(farmerId) || !isPlayer))
			{
				long prevFarmer = _round.HighestBidderFarmerId;
				if (_round.PlayerEscrow.TryGetValue(prevFarmer, out int prevHeld) && prevHeld > 0)
				{
					refundedEscrow = prevHeld;
					refundedFarmerId = prevFarmer;
					_round.PlayerEscrow.Remove(prevFarmer);
				}
			}

			if (isPlayer)
			{
				_round.PlayerEscrow[farmerId] = amount;
			}

			// 反偷拍延长时间窗（最多 3 次）
			if (AuctionRules.CanExtendAntiSniping(_round.Phase, _round.ExtensionCount))
			{
				_round.ExtensionCount++;
				_round.Phase = LotPhase.LiveBidding;
				_round.PhaseTicksRemaining = Math.Max(_round.PhaseTicksRemaining, DefaultAntiSnipeExtensionTicks);
			}
			else if (_round.Phase == LotPhase.OpeningCall)
			{
				_round.Phase = LotPhase.LiveBidding;
			}

			_round.Version++;
			_round.CurrentBid = amount;
			_round.HighestBidderId = cleanBidder;
			_round.HighestBidderIsPlayer = isPlayer;
			_round.HighestBidderFarmerId = isPlayer ? farmerId : 0;
			_round.LastVfxCue = AuctionVfxCue.BidderSpark;

			BidRecord record = new BidRecord
			{
				Version = _round.Version,
				LotId = lot.LotId,
				BidderId = cleanBidder,
				BidderDisplay = string.IsNullOrWhiteSpace(bidderDisplay) ? cleanBidder : bidderDisplay.Trim(),
				IsPlayer = isPlayer,
				FarmerId = isPlayer ? farmerId : 0,
				Amount = amount,
				HostTick = nowTick,
				Callout = callout ?? "",
				IsSyndicate = isSyndicate,
				PoolMembers = poolMembers != null ? poolMembers.ToList() : new List<string>()
			};
			_round.Bids.Add(record);

			result = new BidCasResult(
				Accepted: true,
				Status: BidCasStatus.Accepted,
				NewVersion: _round.Version,
				CurrentBid: _round.CurrentBid,
				HighestBidderId: _round.HighestBidderId,
				FrozenEscrowTotal: SumEscrowClamped(),
				RefundedEscrow: refundedEscrow,
				RefundedFarmerId: refundedFarmerId,
				AppliedBid: record,
				Reason: "accepted");
			return true;
		}
	}

	/// <summary>幂等结算指定拍品：同一 lotId 或 settlementId 仅执行一次结算，防止双扣与重复发奖。</summary>
	public bool TrySettleLot(
		string lotId,
		string settlementId,
		Func<AuctionLot, AuctionRoundState, AuctionSettlement> computeSettlement,
		out AuctionSettlement? settlement,
		out bool alreadySettled,
		out IReadOnlyList<EscrowSettlementDelta> escrowDeltas)
	{
		if (computeSettlement == null)
		{
			throw new ArgumentNullException(nameof(computeSettlement));
		}
		if (string.IsNullOrWhiteSpace(lotId))
		{
			settlement = null;
			alreadySettled = false;
			escrowDeltas = Array.Empty<EscrowSettlementDelta>();
			return false;
		}

		lock (_gate)
		{
			AuctionLot? lot = _round.Lots.FirstOrDefault(l => l != null && string.Equals(l.LotId, lotId, StringComparison.OrdinalIgnoreCase));
			if (lot == null)
			{
				settlement = null;
				alreadySettled = false;
				escrowDeltas = Array.Empty<EscrowSettlementDelta>();
				return false;
			}

			string cleanSettlementId = string.IsNullOrWhiteSpace(settlementId)
				? $"{_round.AuctionId}:{lot.LotId}"
				: settlementId.Trim();

			if (_round.SettledLotIds.Contains(lot.LotId) || _round.SettledIds.Contains(cleanSettlementId))
			{
				settlement = _round.Settlements.FirstOrDefault(s => s != null && (
					string.Equals(s.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(s.SettlementId, cleanSettlementId, StringComparison.OrdinalIgnoreCase)));
				alreadySettled = true;
				escrowDeltas = Array.Empty<EscrowSettlementDelta>();
				return settlement != null;
			}

			AuctionSettlement? computed = computeSettlement(lot, _round);
			if (computed == null)
			{
				settlement = null;
				alreadySettled = false;
				escrowDeltas = Array.Empty<EscrowSettlementDelta>();
				return false;
			}
			computed.SettlementId = cleanSettlementId;
			computed.LotId = lot.LotId;

			bool isCurrentLot = _round.CurrentLot != null
				&& string.Equals(_round.CurrentLot.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase);

			List<EscrowSettlementDelta> deltas = new List<EscrowSettlementDelta>();
			if (isCurrentLot)
			{
				foreach (KeyValuePair<long, int> kv in _round.PlayerEscrow.ToList())
				{
					long fId = kv.Key;
					int held = Math.Max(0, kv.Value);
					bool winnerMatch = computed.FinalPhase == LotPhase.Hammered
						&& computed.IsPlayerWin
						&& computed.WinnerFarmerId == fId;
					int charged = winnerMatch ? Math.Min(held, computed.HammerPrice) : 0;
					int refunded = Math.Max(0, held - charged);
					deltas.Add(new EscrowSettlementDelta(fId, held, charged, refunded));
				}

				_round.PlayerEscrow.Clear();
				_round.Phase = computed.FinalPhase;
				_round.PhaseTicksRemaining = DefaultSettlementPauseTicks;
				_round.LastVfxCue = computed.VfxCue;
			}

			_round.SettledLotIds.Add(lot.LotId);
			_round.SettledIds.Add(cleanSettlementId);
			_round.Settlements.Add(computed);
			_round.Version++;

			settlement = computed;
			alreadySettled = false;
			escrowDeltas = deltas;
			return true;
		}
	}

	/// <summary>查询某位农夫当前被冻结的保证金。</summary>
	public int GetHeldEscrow(long farmerId)
	{
		lock (_gate)
		{
			return _round.PlayerEscrow.TryGetValue(farmerId, out int held) ? held : 0;
		}
	}

	/// <summary>查询全场玩家当前被冻结的保证金总额。</summary>
	public int GetTotalHeldEscrow()
	{
		lock (_gate)
		{
			return SumEscrowClamped();
		}
	}

	/// <summary>释放全部玩家冻结保证金（如流拍清场或异常中断时调用），返回每位农夫需退还的明细。</summary>
	public IReadOnlyList<EscrowSettlementDelta> ReleaseAllEscrow()
	{
		lock (_gate)
		{
			List<EscrowSettlementDelta> deltas = _round.PlayerEscrow
				.Select(kv => new EscrowSettlementDelta(kv.Key, kv.Value, 0, Math.Max(0, kv.Value)))
				.ToList();
			if (deltas.Count > 0)
			{
				_round.PlayerEscrow.Clear();
				_round.Version++;
			}
			return deltas;
		}
	}

	/// <summary>读取当前账本状态的安全只读快照（用于跨线程 UI 渲染与联机同步广播）。</summary>
	public AuctionRoundState GetSnapshot()
	{
		lock (_gate)
		{
			return new AuctionRoundState
			{
				AuctionId = _round.AuctionId,
				TotalDay = _round.TotalDay,
				Kind = _round.Kind,
				Venue = _round.Venue,
				Auctioneer = _round.Auctioneer,
				CurrentLotIndex = _round.CurrentLotIndex,
				Phase = _round.Phase,
				Version = _round.Version,
				CurrentBid = _round.CurrentBid,
				HighestBidderId = _round.HighestBidderId,
				HighestBidderIsPlayer = _round.HighestBidderIsPlayer,
				HighestBidderFarmerId = _round.HighestBidderFarmerId,
				PhaseTicksRemaining = _round.PhaseTicksRemaining,
				ExtensionCount = _round.ExtensionCount,
				Lots = _round.Lots.ToList(),
				Bids = _round.Bids.ToList(),
				Settlements = _round.Settlements.ToList(),
				PlayerEscrow = new Dictionary<long, int>(_round.PlayerEscrow),
				SettledLotIds = new HashSet<string>(_round.SettledLotIds, StringComparer.OrdinalIgnoreCase),
				SettledIds = new HashSet<string>(_round.SettledIds, StringComparer.OrdinalIgnoreCase),
				LastVfxCue = _round.LastVfxCue
			};
		}
	}

	private int SumEscrowClamped()
	{
		long total = _round.PlayerEscrow.Values.Sum(v => (long)v);
		return (int)Math.Clamp(total, 0L, int.MaxValue);
	}

	private BidCasResult Reject(BidCasStatus status, string reason) => new(
		Accepted: false,
		Status: status,
		NewVersion: _round.Version,
		CurrentBid: _round.CurrentBid,
		HighestBidderId: _round.HighestBidderId,
		FrozenEscrowTotal: SumEscrowClamped(),
		RefundedEscrow: 0,
		RefundedFarmerId: 0,
		AppliedBid: null,
		Reason: reason);
}
