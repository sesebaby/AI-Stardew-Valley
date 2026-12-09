using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Dialogue;
using AISV.Core.Social.Personality;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using SObject = StardewValley.Object;

namespace AISV.Game.Auction;

/// <summary>拍卖实时竞价主循环、NPC AI 竞价节奏、保证金结算与四向冷幽默/查封处理。</summary>
public sealed partial class AuctionService
{
	private int _aiEvaluateCountdownTicks = 45;

	private void TickHostAuction()
	{
		AuctionRoundState snap = GetRoundSnapshot();
		if (snap.CurrentLot is not AuctionLot lot)
		{
			ConcludeAuction(cancelled: false);
			return;
		}

		// 若本轮当前拍品已结算（Hammered / Unsold / ConfiscatedBust），短暂停顿倒计时归零后切下一件拍品
		if (snap.Phase is LotPhase.Hammered or LotPhase.Unsold or LotPhase.ConfiscatedBust)
		{
			int settleRemaining = _cas.TickPhaseCountdown();
			if (settleRemaining <= 0)
			{
				AdvanceToNextLotOrConclude(GetRoundSnapshot());
			}
			else if (settleRemaining % 30 == 0)
			{
				_stateDirtyForSync = true;
			}
			MaybeBroadcastSnapshot();
			return;
		}

		// 推进阶段倒计时（直接递减 CAS 账本，确保 HUD 与联机同步平滑倒数）
		int remaining = _cas.TickPhaseCountdown();
		if (remaining <= 0)
		{
			LotPhase next = _cas.AdvancePhase(NextPhaseDuration(snap.Phase));
			_stateDirtyForSync = true;
			if (next == LotPhase.GoingOnce)
			{
				_dryHumorTicker = Tr.Get("auction.ticker.goingOnce", "第一次叫价！还有加价的吗？");
				EmitStageVfx(AuctionVfxCue.GavelHammer, _stageAnchorTile);
			}
			else if (next == LotPhase.GoingTwice)
			{
				_dryHumorTicker = Tr.Get("auction.ticker.goingTwice", "最后一次机会，即将落槌！");
				EmitStageVfx(AuctionVfxCue.GavelHammer, _stageAnchorTile);
			}
			else if (next is LotPhase.Hammered or LotPhase.Unsold)
			{
				SettleCurrentLot(lot, GetRoundSnapshot());
				MaybeBroadcastSnapshot();
				return;
			}
		}
		else if (remaining % 30 == 0)
		{
			_stateDirtyForSync = true;
		}

		// NPC 竞价决策节拍（每 ~45 ticks 评估一位合适 NPC，遵守 90 ticks 冷却与 MaxWTP）
		if (--_aiEvaluateCountdownTicks <= 0)
		{
			_aiEvaluateCountdownTicks = 40 + _random.Next(25);
			EvaluateHostNpcBidStep(lot);
		}

		MaybeBroadcastSnapshot();
	}

	private static int NextPhaseDuration(LotPhase prev) => prev switch
	{
		LotPhase.OpeningCall => PhaseLiveTicks,
		LotPhase.LiveBidding => PhaseGoingOnceTicks,
		LotPhase.GoingOnce => PhaseGoingTwiceTicks,
		LotPhase.GoingTwice => AuctionCasBook.DefaultSettlementPauseTicks,
		_ => PhaseLiveTicks
	};

	private void EvaluateHostNpcBidStep(AuctionLot lot)
	{
		AuctionRoundState snap = GetRoundSnapshot();
		if (snap.Phase is not (LotPhase.OpeningCall or LotPhase.LiveBidding or LotPhase.GoingOnce or LotPhase.GoingTwice))
		{
			return;
		}

		string auctioneer = snap.Auctioneer;
		List<StageActor> bidders = _stageClones
			.Where(a => !string.Equals(a.NpcName, auctioneer, StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(a.NpcName, lot.OwnerId, StringComparison.OrdinalIgnoreCase))
			.OrderBy(_ => _random.Next())
			.ToList();

		if (bidders.Count == 0)
		{
			return;
		}

		bool rivalInRoom = bidders.Any(b => b.NpcName.Equals("Pierre", StringComparison.OrdinalIgnoreCase))
			&& bidders.Any(b => b.NpcName.Equals("Morris", StringComparison.OrdinalIgnoreCase));

		int nowTick = Game1.ticks;
		List<(string NpcName, NpcWallet Wallet, Occupation Occupation)> poolPartners = new();
		foreach (StageActor b in bidders)
		{
			if (_ledger.Wallet(b.NpcName) is NpcWallet pw)
			{
				poolPartners.Add((b.NpcName, pw, _ledger.Job(b.NpcName)));
			}
		}

		foreach (StageActor actor in bidders)
		{
			if (_ledger.Wallet(actor.NpcName) is not NpcWallet wallet)
			{
				continue;
			}
			int hearts = _relationships.EffectiveHearts(actor.NpcName);
			bool storyMatch = !string.IsNullOrWhiteSpace(lot.OwnerId) && string.Equals(lot.OwnerId, actor.NpcName, StringComparison.OrdinalIgnoreCase);
			bool isRival = rivalInRoom && actor.NpcName is "Pierre" or "Morris";
			NpcPersonalityState? pState = _social.Personality.Find(actor.NpcName);

			NpcBidDecision decision = AuctionRules.EvaluateNextNpcBid(
				lot: lot,
				currentBid: snap.CurrentBid,
				highestBidderId: snap.HighestBidderId,
				npcName: actor.NpcName,
				wallet: wallet,
				occupation: _ledger.Job(actor.NpcName),
				nowTick: nowTick,
				lastBidTick: actor.LastBidTick,
				cooldownTicks: AuctionRules.DefaultNpcBidCooldownTicks,
				hearts: hearts,
				storyMatch: storyMatch,
				isRivalPresent: isRival,
				personalityState: pState,
				poolPartners: poolPartners);

			if (decision.IsInsolventSigh && !actor.SighedThisLot)
			{
				actor.SighedThisLot = true;
				string sighLine = Tr.Get("auction.bubble.bankruptSigh", "生活费红线保住了…");
				NpcSpeech.Say(actor.Clone, sighLine, 2600);
				actor.Clone.doEmote(28);
				_dryHumorTicker = $"{Display(actor.NpcName)}：{sighLine}";
				EmitStageVfx(AuctionVfxCue.LedgerBankruptSigh, actor.Clone.TilePoint);
				return;
			}

			if (!decision.ShouldBid || decision.BidAmount <= 0)
			{
				continue;
			}

			if (_cas.TryApplyBidCas(
				lotId: lot.LotId,
				expectedVersion: snap.Version,
				bidderId: actor.NpcName,
				amount: decision.BidAmount,
				nowTick: nowTick,
				out BidCasResult res,
				isPlayer: false,
				farmerId: 0,
				bidderDisplay: Display(actor.NpcName),
				callout: decision.CalloutKey,
				isSyndicate: decision.IsGroupPool,
				poolMembers: decision.PoolContributors))
			{
				actor.LastBidTick = nowTick;
				_stateDirtyForSync = true;

				if (res.RefundedEscrow > 0)
				{
					DispatchOutbidRefund(res.RefundedFarmerId, res.RefundedEscrow, lot.LotId, snap.AuctionId, res.NewVersion);
				}

				string line = FormatNpcBidCallout(actor.NpcName, decision, lot);
				NpcSpeech.Say(actor.Clone, line, 2800);
				if (decision.IsRivalPush)
				{
					actor.Clone.doEmote(12);
				}
				_dryHumorTicker = $"{Display(actor.NpcName)}：{decision.BidAmount}g — {line}";
				EmitStageVfx(AuctionVfxCue.BidderSpark, actor.Clone.TilePoint);
				SyncStageFromState(GetRoundSnapshot());
				return;
			}
		}
	}

	private AuctionBidActionResult ApplyHostPlayerBid(
		long farmerId,
		string farmerName,
		string lotId,
		long expectedVersion,
		int targetBid,
		bool isLocalHost,
		int availableGoldOverride = -1)
	{
		if (!_auctionActive)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.notLive", "当前没有进行中的拍品。"));
		}

		int heldBefore = _cas.GetHeldEscrow(farmerId);
		int availableGold = availableGoldOverride >= 0
			? availableGoldOverride
			: ((Game1.player?.Money ?? 0) + heldBefore);

		if (isLocalHost)
		{
			int additionalNeeded = Math.Max(0, targetBid - _localHostEscrowHeld);
			if (Game1.player == null || Game1.player.Money < additionalNeeded)
			{
				return new AuctionBidActionResult(false, Tr.Get("auction.bid.noGold", "手头金币不足以冻结本次出价保证金。"));
			}
			availableGold = Game1.player.Money + _localHostEscrowHeld;
		}

		if (!_cas.TryApplyBidCas(
			lotId: lotId,
			expectedVersion: expectedVersion,
			bidderId: farmerName,
			amount: targetBid,
			nowTick: Game1.ticks,
			out BidCasResult res,
			isPlayer: true,
			farmerId: farmerId,
			bidderDisplay: farmerName,
			callout: "player",
			availablePlayerGold: availableGold))
		{
			return new AuctionBidActionResult(false, TranslateCasFailure(res.Status, res.Reason));
		}

		if (isLocalHost && Game1.player != null)
		{
			int additionalDeduct = Math.Max(0, targetBid - _localHostEscrowHeld);
			if (additionalDeduct > 0)
			{
				Game1.player.Money -= additionalDeduct;
			}
			_localHostEscrowLotId = lotId;
			_localHostEscrowHeld = targetBid;
		}

		AuctionRoundState updatedSnap = GetRoundSnapshot();
		if (res.RefundedEscrow > 0 && res.RefundedFarmerId != farmerId)
		{
			DispatchOutbidRefund(res.RefundedFarmerId, res.RefundedEscrow, lotId, updatedSnap.AuctionId, res.NewVersion);
		}

		_stateDirtyForSync = true;
		_dryHumorTicker = Tr.Get("auction.ticker.playerBid", "{{name}}举牌 {{gold}}g！", ("name", farmerName), ("gold", targetBid));
		EmitStageVfx(AuctionVfxCue.BidderSpark, _stageAnchorTile + new Point(0, 2));
		SyncStageFromState(updatedSnap);
		MaybeBroadcastSnapshot(force: true);
		return new AuctionBidActionResult(true, Tr.Get("auction.bid.ok", "已出价 {{gold}}g！", ("gold", targetBid)));
	}

	private void SettleCurrentLot(AuctionLot lot, AuctionRoundState snap)
	{
		string settlementId = $"{snap.AuctionId}:{lot.LotId}";
		bool isVictimPresent = !string.IsNullOrWhiteSpace(lot.StolenVictim)
			&& _stageClones.Any(a => string.Equals(a.NpcName, lot.StolenVictim, StringComparison.OrdinalIgnoreCase));
		bool isInspectorPresent = snap.Kind != AuctionKind.UndergroundMidnight
			&& _stageClones.Any(a => a.NpcName is "Lewis" or "Morris");
		int sellerHearts = !string.IsNullOrWhiteSpace(lot.OwnerId) && Game1.getCharacterFromName(lot.OwnerId) != null
			? _relationships.EffectiveHearts(lot.OwnerId)
			: 0;
		int unsoldStreak = Book?.UnsoldStreak ?? 0;

		if (!_cas.TrySettleLot(
			lotId: lot.LotId,
			settlementId: settlementId,
			computeSettlement: (l, st) => AuctionRules.ComputeSettlement(
				settlementId: settlementId,
				lot: l,
				kind: st.Kind,
				totalDay: st.TotalDay,
				hammerPrice: st.CurrentBid,
				winnerId: st.HighestBidderId,
				isPlayerWin: st.HighestBidderIsPlayer,
				winnerFarmerId: st.HighestBidderFarmerId,
				sellerHearts: sellerHearts,
				isVictimPresent: isVictimPresent,
				isInspectorPresent: isInspectorPresent,
				detectionRoll: _random.NextDouble(),
				priorSeasonBustStrikes: Book?.TotalBustsCaught ?? 0,
				unsoldStreak: unsoldStreak),
			out AuctionSettlement? settlement,
			out bool alreadySettled,
			out IReadOnlyList<EscrowSettlementDelta> deltas) || settlement == null || alreadySettled)
		{
			return;
		}

		// 归档至持久化账本
		if (Book is AuctionPersistedBook book)
		{
			AuctionRules.RecordSettlement(book, settlement);
			book.PendingConsignments.RemoveAll(p => string.Equals(p.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase));
			Dirty();
		}

		// 处理保证金退赔 / 物品交付 / 查封罚金
		DispatchEscrowDeltas(deltas, settlement, lot);

		AuctionRoundState updatedSnap = GetRoundSnapshot();
		if (settlement.IsBust)
		{
			ApplyHostBustConsequences(lot, settlement, updatedSnap);
		}
		else if (settlement.WasUnsold)
		{
			ApplyHostUnsoldConsequences(lot, settlement);
		}
		else if (settlement.FinalPhase == LotPhase.Hammered)
		{
			ApplyHostHammeredConsequences(lot, settlement, updatedSnap);
		}

		_cas.SetPhaseTicksRemaining(AuctionCasBook.DefaultSettlementPauseTicks);
		_stateDirtyForSync = true;
		SyncStageFromState(GetRoundSnapshot());
		MaybeBroadcastSnapshot(force: true);
	}

	private void ApplyHostBustConsequences(AuctionLot lot, AuctionSettlement settlement, AuctionRoundState roundSnap)
	{
		string victim = string.IsNullOrWhiteSpace(lot.StolenVictim) ? "Lewis" : lot.StolenVictim;
		_ledger.RecordAuctionBustReclaim(victim, lot.QualifiedItemId, lot.Stack, lot.Quality, lot.Title);
		_social.Moods.Adjust(victim, settlement.NpcMoodDelta);
		if (Game1.player != null && lot.ConsignorFarmerId == Game1.player.UniqueMultiplayerID)
		{
			if (Game1.getCharacterFromName(victim) is NPC victimNpc)
			{
				Game1.player.changeFriendship(settlement.BustFriendshipPenalty, victimNpc);
			}
			_mart.ApplyAuctionBustPenalty(reputationDrop: 12);
		}
		else if (MartService.IsMartPulledLot(lot))
		{
			_mart.ApplyAuctionBustPenalty(reputationDrop: 12);
		}
		foreach (StageActor actor in _stageClones)
		{
			actor.Clone.doEmote(16);
		}
		_dryHumorTicker = settlement.Headline;
		EmitStageVfx(AuctionVfxCue.SheriffBustConfiscate, _stageAnchorTile);
		PostAuctionSocialAndNews(settlement.Headline, new[] { victim, roundSnap.Auctioneer });
	}

	private void ApplyHostUnsoldConsequences(AuctionLot lot, AuctionSettlement settlement)
	{
		foreach (StageActor actor in _stageClones)
		{
			actor.Clone.doEmote(40);
		}
		_dryHumorTicker = settlement.Headline;
		EmitStageVfx(settlement.VfxCue, _stageAnchorTile);

		if (MartService.IsMartPulledLot(lot) && _mart.HasShop)
		{
			_mart.ReturnUnsoldLotToMart(lot);
			MartService.MarkMartLotReturned(lot);
			return;
		}

		// 流拍自动折价续拍或回流小超市货架
		if (lot.UnsoldCarryoverCount < 1 && Book is AuctionPersistedBook book)
		{
			lot.UnsoldCarryoverCount++;
			lot.ReservePrice = AuctionRules.ComputeReservePrice(lot.BaseValue, lot.ReservePrice, carryoverCount: lot.UnsoldCarryoverCount);
			lot.MinIncrement = AuctionRules.ComputeMinIncrement(lot.ReservePrice);
			book.PendingConsignments.Add(lot);
			Dirty();
		}
		else if (_mart.HasShop)
		{
			_mart.ReturnUnsoldLotToMart(lot);
		}
	}

	private void ApplyHostHammeredConsequences(AuctionLot lot, AuctionSettlement settlement, AuctionRoundState roundSnap)
	{
		EmitStageVfx(AuctionVfxCue.AuctioneerHitstop, _stageAnchorTile);
		_dryHumorTicker = settlement.Headline;

		// 买方是 NPC：扣账并加好感/心情（若为亲友拼单则按可用余额比例共同分摊）
		if (!settlement.IsPlayerWin && !string.IsNullOrWhiteSpace(settlement.WinnerId))
		{
			BidRecord? winningBid = roundSnap.Bids.LastOrDefault(b =>
				string.Equals(b.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase)
				&& !b.IsPlayer
				&& b.Amount == settlement.HammerPrice
				&& string.Equals(b.BidderId, settlement.WinnerId, StringComparison.OrdinalIgnoreCase));
			IReadOnlyList<string>? poolMembers = winningBid is { IsSyndicate: true, PoolMembers.Count: > 1 }
				? winningBid.PoolMembers
				: null;

			_ledger.RecordAuctionPurchase(
				settlement.WinnerId,
				lot.QualifiedItemId,
				lot.Title,
				lot.Stack,
				lot.Quality,
				settlement.HammerPrice,
				lot.OwnerId,
				poolMembers);
			_social.Moods.Adjust(settlement.WinnerId, settlement.NpcMoodDelta);
		}

		// 卖方是玩家（寄拍或小超市滞销品）则打款；卖方是 NPC 则进 NPC 钱包
		if (lot.ConsignorFarmerId != 0)
		{
			if (settlement.SellerPayout > 0)
			{
				Net?.SendEscrowDeltaToFarmer(lot.ConsignorFarmerId, new AuctionNetService.EscrowDeltaNotice(
					SettlementId: $"{settlement.SettlementId}:seller",
					FarmerId: lot.ConsignorFarmerId,
					RefundGold: settlement.SellerPayout,
					FineGold: 0,
					ResetEscrow: false,
					AwardQualifiedItemId: "",
					AwardStack: 0,
					AwardQuality: 0,
					AwardOwner: "",
					AwardTitle: "",
					AwardStory: "",
					AwardIsStolen: false,
					AwardStolenVictim: "",
					HudMessage: Tr.Get("auction.seller.payout", "寄拍「{{item}}」成交，税后进账 {{gold}}g！", ("item", lot.Title), ("gold", settlement.SellerPayout)),
					SoundName: "purchaseRepeat",
					IsEscrowReturn: false,
					AuctionId: roundSnap.AuctionId));
			}
		}
		else if (!string.IsNullOrWhiteSpace(lot.OwnerId) && Game1.getCharacterFromName(lot.OwnerId) != null)
		{
			_ledger.RecordAuctionSaleProceeds(lot.OwnerId, settlement.SellerPayout, lot.Title);
			_social.Moods.Adjust(lot.OwnerId, 6);
		}

		List<string> who = new();
		if (!settlement.IsPlayerWin && !string.IsNullOrWhiteSpace(settlement.WinnerId))
		{
			who.Add(settlement.WinnerId);
		}
		if (!string.IsNullOrWhiteSpace(lot.OwnerId) && Game1.getCharacterFromName(lot.OwnerId) != null)
		{
			who.Add(lot.OwnerId);
		}
		PostAuctionSocialAndNews(settlement.Headline, who);
	}

	private void DispatchOutbidRefund(long farmerId, int refundedGold, string lotId, string auctionId, long version)
	{
		if (farmerId == 0 || refundedGold <= 0)
		{
			return;
		}
		if (Game1.player != null && farmerId == Game1.player.UniqueMultiplayerID)
		{
			Game1.player.Money += refundedGold;
			_localHostEscrowHeld = Math.Max(0, _localHostEscrowHeld - refundedGold);
			if (_localHostEscrowHeld == 0)
			{
				_localHostEscrowLotId = "";
			}
			return;
		}
		Net?.SendEscrowDeltaToFarmer(farmerId, new AuctionNetService.EscrowDeltaNotice(
			SettlementId: $"outbid:{auctionId}:{lotId}:{farmerId}:{version}",
			FarmerId: farmerId,
			RefundGold: refundedGold,
			FineGold: 0,
			ResetEscrow: false,
			AwardQualifiedItemId: "",
			AwardStack: 0,
			AwardQuality: 0,
			AwardOwner: "",
			AwardTitle: "",
			AwardStory: "",
			AwardIsStolen: false,
			AwardStolenVictim: "",
			HudMessage: Tr.Get("auction.outbid.refund", "出价被反超，已解冻退回 {{gold}}g。", ("gold", refundedGold)),
			SoundName: "",
			IsEscrowReturn: true,
			AuctionId: auctionId));
	}

	private void DispatchEscrowDeltas(IReadOnlyList<EscrowSettlementDelta> deltas, AuctionSettlement? settlement, AuctionLot? lot)
	{
		AuctionRoundState roundSnap = GetRoundSnapshot();
		string auctionId = roundSnap.AuctionId ?? "";

		if (deltas != null)
		{
			foreach (EscrowSettlementDelta d in deltas)
			{
				bool isWinner = settlement != null && settlement.FinalPhase == LotPhase.Hammered && settlement.IsPlayerWin && settlement.WinnerFarmerId == d.FarmerId;
				string hud = isWinner && lot != null
					? Tr.Get("auction.win.hud", "成功拍下「{{item}}」（{{gold}}g）！", ("item", lot.Title), ("gold", settlement!.HammerPrice))
					: (d.RefundedAmount > 0 ? Tr.Get("auction.refund.hud", "已退回冻结保证金 {{gold}}g。", ("gold", d.RefundedAmount)) : "");

				if (Game1.player != null && d.FarmerId == Game1.player.UniqueMultiplayerID)
				{
					if (d.RefundedAmount > 0)
					{
						Game1.player.Money += d.RefundedAmount;
					}
					_localHostEscrowHeld = 0;
					_localHostEscrowLotId = "";
					if (isWinner && lot != null)
					{
						DeliverWonLotToLocalHost(lot);
					}
					if (!string.IsNullOrEmpty(hud))
					{
						Game1.addHUDMessage(new HUDMessage(hud, HUDMessage.newQuest_type));
					}
					continue;
				}

				string hOwner = "";
				string hTitle = "";
				string hStory = "";
				string hLotId = "";
				bool isHeirloom = isWinner && lot != null && TryExtractHeirloomMetadata(lot, out hOwner, out hTitle, out hStory, out hLotId);
				if (!isHeirloom)
				{
					hOwner = lot?.OwnerId ?? "";
					hTitle = lot?.Title ?? "";
					hStory = lot?.StoryHint ?? "";
					hLotId = "";
				}
				int stolenDay = isWinner && lot != null && lot.IsStolen ? ExtractStolenDay(lot) : 0;
				string settlementId = settlement != null
					? $"{settlement.SettlementId}:{d.FarmerId}"
					: $"cancel:{auctionId}:{d.FarmerId}:{d.RefundedAmount}";

				Net?.SendEscrowDeltaToFarmer(d.FarmerId, new AuctionNetService.EscrowDeltaNotice(
					SettlementId: settlementId,
					FarmerId: d.FarmerId,
					RefundGold: d.RefundedAmount,
					FineGold: 0,
					ResetEscrow: true,
					AwardQualifiedItemId: isWinner && lot != null ? lot.QualifiedItemId : "",
					AwardStack: isWinner && lot != null ? lot.Stack : 0,
					AwardQuality: isWinner && lot != null ? lot.Quality : 0,
					AwardOwner: isWinner && lot != null ? hOwner : "",
					AwardTitle: isWinner && lot != null ? hTitle : "",
					AwardStory: isWinner && lot != null ? hStory : "",
					AwardIsStolen: isWinner && lot != null && lot.IsStolen,
					AwardStolenVictim: isWinner && lot != null ? lot.StolenVictim : "",
					HudMessage: hud,
					SoundName: isWinner ? "getNewSpecialItem" : "",
					AwardStolenDay: stolenDay,
					AwardIsHeirloom: isHeirloom,
					AwardHeirloomLotId: hLotId,
					IsEscrowReturn: d.RefundedAmount > 0,
					AuctionId: auctionId));
			}
		}

		// 若被查封且寄拍人是农夫，扣缴罚金并同步客机好感惩罚
		if (settlement is { IsBust: true } && lot is { ConsignorFarmerId: > 0 })
		{
			if (Game1.player != null && lot.ConsignorFarmerId == Game1.player.UniqueMultiplayerID)
			{
				if (settlement.ThiefFine > 0)
				{
					Game1.player.Money = Math.Max(0, Game1.player.Money - settlement.ThiefFine);
				}
			}
			else if (settlement.ThiefFine > 0 || settlement.BustFriendshipPenalty != 0)
			{
				string victim = string.IsNullOrWhiteSpace(lot.StolenVictim) ? "Lewis" : lot.StolenVictim;
				Net?.SendEscrowDeltaToFarmer(lot.ConsignorFarmerId, new AuctionNetService.EscrowDeltaNotice(
					SettlementId: $"{settlement.SettlementId}:fine",
					FarmerId: lot.ConsignorFarmerId,
					RefundGold: 0,
					FineGold: settlement.ThiefFine,
					ResetEscrow: true,
					AwardQualifiedItemId: "",
					AwardStack: 0,
					AwardQuality: 0,
					AwardOwner: "",
					AwardTitle: "",
					AwardStory: "",
					AwardIsStolen: false,
					AwardStolenVictim: "",
					HudMessage: settlement.Headline,
					SoundName: "cancel",
					IsEscrowReturn: false,
					BustVictim: victim,
					BustFriendshipPenalty: settlement.BustFriendshipPenalty,
					AuctionId: auctionId));
			}
		}
	}

	private static void DeliverWonLotToLocalHost(AuctionLot lot)
	{
		if (Game1.player == null || string.IsNullOrWhiteSpace(lot.QualifiedItemId))
		{
			return;
		}
		Item? item = ItemRegistry.Create(lot.QualifiedItemId, Math.Max(1, lot.Stack), Math.Clamp(lot.Quality, 0, 4), allowNull: true);
		if (item == null)
		{
			return;
		}
		item.Stack = Math.Max(1, lot.Stack);
		if (item is SObject o)
		{
			o.Quality = Math.Clamp(lot.Quality, 0, 4);
		}
		ApplyLotModDataTags(item, lot);
		if (!Game1.player.addItemToInventoryBool(item))
		{
			Game1.createItemDebris(item, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
		}
		Game1.playSound("getNewSpecialItem");
	}

	private void AdvanceToNextLotOrConclude(AuctionRoundState snap)
	{
		int nextIdx = snap.CurrentLotIndex + 1;
		if (nextIdx >= snap.Lots.Count)
		{
			ConcludeAuction(cancelled: false);
			return;
		}
		if (_cas.TrySelectLot(nextIdx, PhaseOpeningTicks))
		{
			_stateDirtyForSync = true;
			foreach (StageActor actor in _stageClones)
			{
				actor.SighedThisLot = false;
			}
			AuctionLot nextLot = snap.Lots[nextIdx];
			_dryHumorTicker = Tr.Get("auction.ticker.next", "下一件拍品上台：「{{item}}」（起拍 {{reserve}}g）",
				("item", nextLot.IsUnknownBox ? Tr.Get("auction.mystery.title", "封缄神秘拍品匣") : nextLot.Title),
				("reserve", nextLot.ReservePrice));
			SyncStageFromState(GetRoundSnapshot());
			MaybeBroadcastSnapshot(force: true);
		}
		else
		{
			ConcludeAuction(cancelled: false);
		}
	}

	private void ConcludeAuction(bool cancelled)
	{
		if (Context.IsMainPlayer)
		{
			AuctionRoundState snap = GetRoundSnapshot();
			foreach (AuctionLot lot in snap.Lots)
			{
				if (!snap.SettledLotIds.Contains(lot.LotId) && MartService.IsMartPulledLot(lot) && _mart.HasShop)
				{
					_mart.ReturnUnsoldLotToMart(lot);
					MartService.MarkMartLotReturned(lot);
				}
			}
			if (Book is AuctionPersistedBook book && !cancelled)
			{
				book.TotalAuctionsHosted++;
				Dirty();
			}
		}
		ForceCleanupAll();
		if (Context.IsMainPlayer)
		{
			MaybeBroadcastSnapshot(force: true);
			if (Book != null)
			{
				RefreshPreviewCatalog();
			}
			if (!cancelled)
			{
				Notices.Queue(Tr.Get("auction.notice.ended", "今晚的拍卖沙龙顺利落槌收官！"));
			}
		}
	}

	private void PostAuctionSocialAndNews(string headline, IReadOnlyList<string> who)
	{
		if (string.IsNullOrWhiteSpace(headline))
		{
			return;
		}
		GameDate date = GameState.Today;
		_social.Gossip.AddVillageMoment(date.Day, date.Season, date.Year, headline, headline, who);
		if (who.Count > 0)
		{
			_social.RecordLedgerEvent("auction", headline, who, who, date, 0.7f);
		}
		NewsHeadlineSink?.Invoke(headline);
	}

	private void EmitStageVfx(AuctionVfxCue cue, Point tile)
	{
		Stage.TriggerCue(cue, new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f));
		Net?.BroadcastStageVfx(cue, tile, _stageVenue);
	}

	private void MaybeBroadcastSnapshot(bool force = false)
	{
		if (!Context.IsMainPlayer || Net == null)
		{
			return;
		}
		if (force || (_stateDirtyForSync && Game1.ticks - _lastBroadcastTick >= 15))
		{
			_stateDirtyForSync = false;
			_lastBroadcastTick = Game1.ticks;
			Net.BroadcastStateSnapshot();
		}
	}

	private static string FormatNpcBidCallout(string npcName, NpcBidDecision decision, AuctionLot lot)
	{
		if (decision.IsGroupPool)
		{
			return Tr.Get("auction.callout.groupPool", "我们凑份子一起喊 {{gold}}g！", ("gold", decision.BidAmount));
		}
		if (decision.IsRivalPush)
		{
			return Tr.Get("auction.callout.rivalPush", "这件绝对不能让给他，{{gold}}g！", ("gold", decision.BidAmount));
		}
		if (lot.IsUnknownBox)
		{
			return Tr.Get("auction.callout.mysteryHype", "赌一把盲盒里的手气，{{gold}}g！", ("gold", decision.BidAmount));
		}
		return decision.Tone switch
		{
			"frugal" => Tr.Get("auction.callout.frugalTap", "最多加到 {{gold}}g，不能再多了。", ("gold", decision.BidAmount)),
			"collector" => Tr.Get("auction.callout.storyMatch", "这件和我很有缘，{{gold}}g！", ("gold", decision.BidAmount)),
			_ => Tr.Get("auction.callout.normalBid", "我出 {{gold}}g。", ("gold", decision.BidAmount))
		};
	}

	private static string TranslateCasFailure(BidCasStatus status, string fallback) => status switch
	{
		BidCasStatus.StaleVersion => Tr.Get("auction.cas.stale", "慢了一步，有人刚出过更高的价。"),
		BidCasStatus.SelfOutbid => Tr.Get("auction.cas.self", "你已经是当前最高出价者，无需自己抬价。"),
		BidCasStatus.BidTooLow => Tr.Get("auction.cas.low", "出价未达到最低加价门槛。"),
		BidCasStatus.InsufficientEscrow => Tr.Get("auction.cas.noGold", "手头金币不足以冻结保证金。"),
		BidCasStatus.LotClosed => Tr.Get("auction.cas.closed", "这件拍品已进入结算。"),
		_ => fallback
	};
}
