using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Compat;
using AISV.Core.Social.Personality;
using AISV.Core.World.Ledger;

namespace AISV.Core.Auction;

/// <summary>
/// 鹈鹕镇拍卖会纯核心规则：排期、估价与最低加价、NPC 心理上限（MaxWTP 与月生活费保底）、
/// 竞价节奏、赃物查封与佣金结算、OpenApi 拍品适配。
/// </summary>
public static class AuctionRules
{
	public const double StandardCommissionRate = 0.10;
	public const double FriendCommissionRate = 0.05;
	public const double UndergroundCommissionRate = 0.15;
	public const int FriendDiscountMinHearts = 6;
	public const int DefaultNpcBidCooldownTicks = 90;

	/// <summary>
	/// 确定性判断当天是否举办拍卖会及其场次类型、时间窗口、场地与主持人。
	/// 周六晚（2000..2330）举办社区沙龙（CommunityGrand）或星之果实餐吧专场（SaloonShowcase）；
	/// 周三/周五晚（2100..2350）若开启地下暗拍（auctionUndergroundOn）举办地下拍卖（UndergroundMidnight）；
	/// 节日当天永不开拍。
	/// </summary>
	public static AuctionSchedulePlan EvaluateSchedule(
		bool auctionOn,
		bool auctionUndergroundOn,
		int dayOfMonth,
		bool isFestivalDay,
		bool isCommunityCenterComplete,
		bool isJojaRoute)
	{
		if (!auctionOn)
		{
			return new AuctionSchedulePlan(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "disabled");
		}
		if (isFestivalDay)
		{
			return new AuctionSchedulePlan(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "festival_excluded");
		}
		if (dayOfMonth < 1 || dayOfMonth > 28)
		{
			return new AuctionSchedulePlan(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "invalid_day");
		}

		// Stardew 星期换算：(dayOfMonth - 1) % 7 => 0=Mon, 2=Wed, 4=Fri, 5=Sat
		int weekday = (dayOfMonth - 1) % 7;
		if (weekday == 5)
		{
			bool grand = isCommunityCenterComplete && !isJojaRoute;
			AuctionKind kind = grand ? AuctionKind.CommunityGrand : AuctionKind.SaloonShowcase;
			string venue = grand ? "CommunityCenter" : "Saloon";
			string auctioneer = isJojaRoute ? "Morris" : "Lewis";
			return new AuctionSchedulePlan(
				true,
				kind,
				AuctionContracts.SaturdayStartTime,
				AuctionContracts.SaturdayEndTime,
				venue,
				auctioneer,
				grand ? "saturday_community_grand" : "saturday_saloon_showcase");
		}

		if (auctionUndergroundOn && weekday is 2 or 4)
		{
			return new AuctionSchedulePlan(
				true,
				AuctionKind.UndergroundMidnight,
				AuctionContracts.UndergroundStartTime,
				AuctionContracts.UndergroundEndTime,
				"Sewer",
				"Krobus",
				weekday == 2 ? "wednesday_underground" : "friday_underground");
		}

		return new AuctionSchedulePlan(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "off_day");
	}

	/// <summary>判断当前游戏时间是否处于排期时间窗内。</summary>
	public static bool IsWithinWindow(AuctionSchedulePlan plan, int timeOfDay)
		=> plan.ShouldRun && timeOfDay >= plan.StartTime && timeOfDay <= plan.EndTime;

	/// <summary>计算保留底价：最低 >= 10g，相对基础估值温和钳位，并支持流拍降价转拍（每轮 7 折）。</summary>
	public static int ComputeReservePrice(int baseValue, int explicitReserve = 0, int carryoverCount = 0)
	{
		int cleanBase = Math.Max(0, baseValue);
		int reserve;
		if (cleanBase <= 0)
		{
			reserve = Math.Max(AuctionContracts.MinReservePrice, explicitReserve > 0 ? explicitReserve : 100);
		}
		else if (explicitReserve > 0)
		{
			int minBound = Math.Max(AuctionContracts.MinReservePrice, cleanBase / 2);
			long maxBound = Math.Max((long)minBound, cleanBase * 4L);
			reserve = (int)Math.Clamp((long)explicitReserve, minBound, Math.Min(int.MaxValue, maxBound));
		}
		else
		{
			reserve = Math.Max(AuctionContracts.MinReservePrice, (int)Math.Round(cleanBase * 0.85));
		}

		if (carryoverCount > 0)
		{
			int steps = Math.Min(3, carryoverCount);
			double discounted = reserve * Math.Pow(0.7, steps);
			reserve = Math.Max(AuctionContracts.MinReservePrice, (int)Math.Round(discounted));
		}

		return Math.Max(AuctionContracts.MinReservePrice, reserve);
	}

	/// <summary>最低加价幅度：Math.Max(10, Math.Max(5, reserve / 10))。</summary>
	public static int ComputeMinIncrement(int reservePrice)
		=> Math.Max(10, Math.Max(5, Math.Max(0, reservePrice) / 10));

	/// <summary>计算拍卖行评估价（考虑数量、品质、来源及流拍折价）。</summary>
	public static int ComputeAppraisalValue(AuctionLot lot)
	{
		if (lot == null)
		{
			return AuctionContracts.MinReservePrice;
		}
		int unitBase = Math.Max(AuctionContracts.MinReservePrice, Math.Max(lot.BaseValue, lot.ReservePrice));
		int stack = Math.Clamp(lot.Stack, 1, 999);
		double qualityMult = lot.Quality switch
		{
			1 => 1.25,
			2 => 1.50,
			>= 4 => 2.00,
			_ => 1.00
		};
		double sourceMult = lot.Source switch
		{
			LotSource.NpcHeirloom => 1.25,
			LotSource.UnknownMysteryBox => 1.15,
			LotSource.OpenApiModLot => 1.15,
			LotSource.StolenContraband => 0.90,
			LotSource.FarmerMartSurplus => 0.95,
			_ => 1.00
		};
		long raw = (long)Math.Round(unitBase * (double)stack * qualityMult * sourceMult);
		return (int)Math.Clamp(raw, AuctionContracts.MinReservePrice, LedgerRules.MaxGold);
	}

	/// <summary>
	/// 计算 NPC 单品最高心理出价（MaxWTP）拆解：
	/// 1. 读取 wallet.Gold + wallet.Savings；
	/// 2. 强制扣除 <see cref="LedgerRules.MonthlyLivingReserve"/>，保证成交后总资金永不低于月生活保留金；
	/// 3. 叠加 <see cref="PersonalityRules.RiskAppetite"/> 存款动用比例；
	/// 4. 叠加好感/故事契合度加成（1.0x..1.65x）、盲盒悬念溢价、宿敌抬价与防大户软上限。
	/// </summary>
	public static AuctionWtpBreakdown ComputeWtpBreakdown(
		string npcName,
		NpcWallet wallet,
		Occupation occupation,
		AuctionLot lot,
		int hearts = 0,
		bool storyMatch = false,
		bool isRivalPresent = false,
		NpcPersonalityState? personalityState = null)
	{
		ArgumentNullException.ThrowIfNull(lot);
		int gold = Math.Max(0, wallet?.Gold ?? 0);
		int savings = Math.Max(0, wallet?.Savings ?? 0);
		int totalFunds = (int)Math.Min(LedgerRules.MaxGold, (long)gold + savings);
		int monthlyReserve = LedgerRules.MonthlyLivingReserve(occupation);
		float riskAppetite = personalityState != null
			? PersonalityRules.RiskAppetite(personalityState, npcName)
			: PersonalityRules.RiskAppetite(npcName);
		riskAppetite = Math.Clamp(riskAppetite, PersonalityRules.MinRiskAppetite, PersonalityRules.MaxRiskAppetite);

		// 可动用流动资金 = 现金 + 存款 * 风险偏好，同时双重约束确保不会跌破月生活保留金
		int liquidCash = (int)Math.Min(LedgerRules.MaxGold, (long)gold + (long)Math.Floor(savings * riskAppetite));
		int spendableCeiling = Math.Max(0, totalFunds - monthlyReserve);
		int hardCap = Math.Clamp(liquidCash - monthlyReserve, 0, spendableCeiling);
		bool isInsolvent = hardCap <= 0 || totalFunds <= monthlyReserve;

		// 好感与故事契合度加成严格落在 [1.0x, 1.65x]
		double heartFactor = Math.Clamp(hearts, 0, 10) / 10.0 * 0.40;
		double storyFactor = storyMatch ? 0.25 : 0.0;
		double affinityMult = Math.Clamp(1.0 + heartFactor + storyFactor, 1.0, 1.65);

		double mysteryHype = lot.IsUnknownBox ? 1.0 + riskAppetite * 0.45 : 1.0;
		double rivalPush = isRivalPresent ? 1.20 + Math.Clamp(riskAppetite - 0.15f, 0f, 0.50f) * 0.30 : 1.0;
		double riskDesire = 0.85 + riskAppetite * 0.60;

		int anchor = Math.Max(
			AuctionContracts.MinReservePrice,
			lot.AppraisalValue > 0 ? lot.AppraisalValue : Math.Max(lot.BaseValue, lot.ReservePrice));
		long desiredRaw = (long)Math.Round(anchor * affinityMult * mysteryHype * rivalPush * riskDesire);

		// 防大户软上限：即便亿万富翁 NPC 也不会对普通拍品喊出脱离市场估值数倍的天价
		double antiWhaleMult = isRivalPresent ? 2.25 : 1.95;
		int antiWhaleCap = (int)Math.Clamp((long)Math.Round(anchor * antiWhaleMult), AuctionContracts.MinReservePrice, LedgerRules.MaxGold);
		int desiredPrice = (int)Math.Clamp(desiredRaw, AuctionContracts.MinReservePrice, antiWhaleCap);

		int maxWtp = isInsolvent ? 0 : Math.Min(hardCap, desiredPrice);
		return new AuctionWtpBreakdown(
			TotalFunds: totalFunds,
			LiquidCash: liquidCash,
			MonthlyReserve: monthlyReserve,
			HardCap: hardCap,
			DesiredPrice: desiredPrice,
			MaxWtp: maxWtp,
			RiskAppetite: riskAppetite,
			IsInsolvent: isInsolvent);
	}

	/// <summary>便捷方法：直接返回 NPC 的最高心理出价上限。</summary>
	public static int ComputeMaxWillingToPay(
		string npcName,
		NpcWallet wallet,
		Occupation occupation,
		AuctionLot lot,
		int hearts = 0,
		bool storyMatch = false,
		bool isRivalPresent = false,
		NpcPersonalityState? personalityState = null)
		=> ComputeWtpBreakdown(npcName, wallet, occupation, lot, hearts, storyMatch, isRivalPresent, personalityState).MaxWtp;

	/// <summary>
	/// 评估某位 NPC 在当前拍品与当前叫价下的出价决策：
	/// 拒绝自己抬自己、遵守反刷屏冷却、支持亲友拼单、并在囊中羞涩时触发冷幽默叹气表现。
	/// </summary>
	public static NpcBidDecision EvaluateNextNpcBid(
		AuctionLot lot,
		int currentBid,
		string highestBidderId,
		string npcName,
		NpcWallet wallet,
		Occupation occupation,
		int nowTick,
		int lastBidTick = -1,
		int cooldownTicks = DefaultNpcBidCooldownTicks,
		int hearts = 0,
		bool storyMatch = false,
		bool isRivalPresent = false,
		NpcPersonalityState? personalityState = null,
		IReadOnlyList<(string NpcName, NpcWallet Wallet, Occupation Occupation)>? poolPartners = null)
	{
		if (lot == null || string.IsNullOrWhiteSpace(npcName))
		{
			return NoBid("none", AuctionVfxCue.None, false);
		}
		if (string.Equals(highestBidderId, npcName, StringComparison.OrdinalIgnoreCase))
		{
			return NoBid("self_leading", AuctionVfxCue.None, false);
		}
		if (lastBidTick >= 0 && nowTick - lastBidTick < Math.Max(0, cooldownTicks))
		{
			return NoBid("cooldown", AuctionVfxCue.None, false);
		}

		int increment = Math.Max(AuctionContracts.MinReservePrice, lot.MinIncrement);
		int reserve = Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
		long nextMinBid = currentBid <= 0 ? reserve : (long)currentBid + increment;

		AuctionWtpBreakdown wtp = ComputeWtpBreakdown(npcName, wallet, occupation, lot, hearts, storyMatch, isRivalPresent, personalityState);

		if (wtp.IsInsolvent || wtp.MaxWtp < nextMinBid)
		{
			// 尝试亲友团拼单：合算各自保留生活费后的硬上限
			if (!wtp.IsInsolvent && nextMinBid <= int.MaxValue && poolPartners != null && poolPartners.Count > 0)
			{
				List<string> contributors = new List<string> { npcName };
				HashSet<string> seenPartners = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { npcName.Trim() };
				long combinedWtp = wtp.MaxWtp;
				foreach ((string partnerName, NpcWallet partnerWallet, Occupation partnerOcc) in poolPartners)
				{
					if (string.IsNullOrWhiteSpace(partnerName)
						|| string.Equals(partnerName, highestBidderId, StringComparison.OrdinalIgnoreCase)
						|| !seenPartners.Add(partnerName.Trim()))
					{
						continue;
					}
					AuctionWtpBreakdown partnerWtp = ComputeWtpBreakdown(partnerName, partnerWallet, partnerOcc, lot, hearts: 4, storyMatch: false, isRivalPresent: false);
					if (!partnerWtp.IsInsolvent && partnerWtp.MaxWtp > 0)
					{
						combinedWtp += partnerWtp.MaxWtp;
						contributors.Add(partnerName.Trim());
						if (combinedWtp >= nextMinBid)
						{
							int poolBid = (int)Math.Min(combinedWtp, nextMinBid);
							return new NpcBidDecision(
								ShouldBid: true,
								BidAmount: poolBid,
								Tone: "syndicate",
								CalloutKey: "auction.callout.groupPool",
								VfxCue: AuctionVfxCue.BidderSpark,
								IsInsolventSigh: false,
								IsRivalPush: false,
								IsGroupPool: true,
								PoolContributors: contributors);
						}
					}
				}
			}

			// 预算不足以覆盖最低出价（含钱包见底）时发出倒扣钱袋冷幽默叹气；高净值婉拒溢价时不误报破产
			bool showSigh = wtp.IsInsolvent || wtp.HardCap < nextMinBid;
			return showSigh
				? new NpcBidDecision(
					ShouldBid: false,
					BidAmount: 0,
					Tone: "broke",
					CalloutKey: "auction.callout.bankruptSigh",
					VfxCue: AuctionVfxCue.LedgerBankruptSigh,
					IsInsolventSigh: true,
					IsRivalPush: false,
					IsGroupPool: false,
					PoolContributors: Array.Empty<string>())
				: NoBid("budget_passed", AuctionVfxCue.None, false);
		}

		// 根据性格与宿敌关系选叫价档位（+1 / +2 / +3 步长），永不越过 MaxWtp
		int steps = 1;
		string tone;
		string calloutKey;
		if (isRivalPresent && wtp.MaxWtp >= nextMinBid + increment)
		{
			steps = wtp.MaxWtp >= nextMinBid + increment * 2L && wtp.RiskAppetite >= 0.45f ? 3 : 2;
			tone = "rival";
			calloutKey = "auction.callout.rivalPush";
		}
		else if (lot.IsUnknownBox && wtp.RiskAppetite >= 0.42f && wtp.MaxWtp >= nextMinBid + increment)
		{
			steps = 2;
			tone = "impulsive";
			calloutKey = "auction.callout.mysteryHype";
		}
		else if (wtp.RiskAppetite <= 0.25f)
		{
			tone = "frugal";
			calloutKey = "auction.callout.frugalTap";
		}
		else if (storyMatch)
		{
			tone = "collector";
			calloutKey = "auction.callout.storyMatch";
		}
		else
		{
			tone = "steady";
			calloutKey = "auction.callout.normalBid";
		}

		long targetBid = nextMinBid + (long)increment * (steps - 1);
		int bidAmount = (int)Math.Min(wtp.MaxWtp, targetBid);
		if (bidAmount < nextMinBid)
		{
			bidAmount = (int)nextMinBid;
		}

		return new NpcBidDecision(
			ShouldBid: true,
			BidAmount: bidAmount,
			Tone: tone,
			CalloutKey: calloutKey,
			VfxCue: AuctionVfxCue.BidderSpark,
			IsInsolventSigh: false,
			IsRivalPush: isRivalPresent,
			IsGroupPool: false,
			PoolContributors: Array.Empty<string>());
	}

	private static NpcBidDecision NoBid(string tone, AuctionVfxCue cue, bool sigh)
		=> new NpcBidDecision(false, 0, tone, "", cue, sigh, false, false, Array.Empty<string>());

	/// <summary>计算手续费率：地下暗拍 15%，普通场 >= 6 心好友 5%，其余 10%。</summary>
	public static double CommissionRateFor(AuctionKind kind, int sellerHearts)
	{
		if (kind == AuctionKind.UndergroundMidnight)
		{
			return UndergroundCommissionRate;
		}
		return sellerHearts >= FriendDiscountMinHearts ? FriendCommissionRate : StandardCommissionRate;
	}

	/// <summary>
	/// 确定性结算单件拍品：支持赃物查封没收（<see cref="StolenItemContract"/>）、流拍冷幽默与风滚草连击、
	/// 佣金抽成及情绪变化。
	/// </summary>
	public static AuctionSettlement ComputeSettlement(
		string settlementId,
		AuctionLot lot,
		AuctionKind kind,
		int totalDay,
		int hammerPrice,
		string winnerId,
		bool isPlayerWin,
		long winnerFarmerId,
		int sellerHearts = 0,
		bool isVictimPresent = false,
		bool isInspectorPresent = false,
		double? detectionRoll = null,
		int priorSeasonBustStrikes = 0,
		int unsoldStreak = 0)
	{
		ArgumentNullException.ThrowIfNull(lot);
		string cleanId = string.IsNullOrWhiteSpace(settlementId)
			? $"{totalDay}-{lot.LotId}"
			: settlementId.Trim();

		// 1. 赃物查封判定
		if (lot.IsStolen)
		{
			bool publicVenue = kind != AuctionKind.UndergroundMidnight;
			double detectProb = StolenItemContract.ComputeDetectProbability(isVictimPresent, publicVenue, lot.HasDisguiseWrap);
			bool caught = isInspectorPresent || (detectionRoll.HasValue && detectionRoll.Value < detectProb);
			if (caught)
			{
				int appraisalAnchor = Math.Max(AuctionContracts.MinReservePrice, Math.Max(lot.AppraisalValue, lot.BaseValue));
				int fine = (int)Math.Round(appraisalAnchor * 1.5);
				int friendshipPenalty = -50 * Math.Max(1, priorSeasonBustStrikes + 1);
				string victimText = string.IsNullOrWhiteSpace(lot.StolenVictim) ? "镇民" : lot.StolenVictim;
				return new AuctionSettlement
				{
					SettlementId = cleanId,
					LotId = lot.LotId,
					FinalPhase = LotPhase.ConfiscatedBust,
					WinnerId = "",
					IsPlayerWin = false,
					WinnerFarmerId = 0,
					HammerPrice = 0,
					SellerPayout = 0,
					HouseFee = 0,
					IsBust = true,
					WasUnsold = false,
					ThiefFine = fine,
					BustFriendshipPenalty = friendshipPenalty,
					NpcMoodDelta = -15,
					VfxCue = AuctionVfxCue.SheriffBustConfiscate,
					Headline = $"【查封】拍品「{lot.Title}」被认出系 {victimText} 失窃物，当场没收并处罚金 {fine}g。",
					TotalDay = totalDay,
					Kind = kind
				};
			}
		}

		// 2. 流拍判定
		bool hasValidBid = !string.IsNullOrWhiteSpace(winnerId) && hammerPrice >= Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
		if (!hasValidBid)
		{
			AuctionVfxCue unsoldCue = unsoldStreak >= 1 ? AuctionVfxCue.TumbleweedSkip : AuctionVfxCue.DryHumorUnsold;
			return new AuctionSettlement
			{
				SettlementId = cleanId,
				LotId = lot.LotId,
				FinalPhase = LotPhase.Unsold,
				WinnerId = "",
				IsPlayerWin = false,
				WinnerFarmerId = 0,
				HammerPrice = 0,
				SellerPayout = 0,
				HouseFee = 0,
				IsBust = false,
				WasUnsold = true,
				ThiefFine = 0,
				BustFriendshipPenalty = 0,
				NpcMoodDelta = -3,
				VfxCue = unsoldCue,
				Headline = unsoldStreak >= 1
					? $"【流拍】风滚草滚过红毯，「{lot.Title}」无人应价。"
					: $"【流拍】「{lot.Title}」叫价落空，全场沉默。",
				TotalDay = totalDay,
				Kind = kind
			};
		}

		// 3. 正常落槌成交
		double feeRate = CommissionRateFor(kind, sellerHearts);
		int houseFee = Math.Max(0, (int)Math.Round(hammerPrice * feeRate));
		int sellerPayout = Math.Max(0, hammerPrice - houseFee);
		int moodDelta = lot.IsUnknownBox ? 10 : 8;
		return new AuctionSettlement
		{
			SettlementId = cleanId,
			LotId = lot.LotId,
			FinalPhase = LotPhase.Hammered,
			WinnerId = winnerId,
			IsPlayerWin = isPlayerWin,
			WinnerFarmerId = isPlayerWin ? winnerFarmerId : 0,
			HammerPrice = hammerPrice,
			SellerPayout = sellerPayout,
			HouseFee = houseFee,
			IsBust = false,
			WasUnsold = false,
			ThiefFine = 0,
			BustFriendshipPenalty = 0,
			NpcMoodDelta = moodDelta,
			VfxCue = AuctionVfxCue.GavelHammer,
			Headline = $"【成交】{winnerId} 以 {hammerPrice}g 拍下「{lot.Title}」。",
			TotalDay = totalDay,
			Kind = kind
		};
	}

	/// <summary>判断并推进半自动叫价阶段（OpeningCall -> LiveBidding -> GoingOnce -> GoingTwice -> Hammered / Unsold）。</summary>
	public static LotPhase NextTimeoutPhase(LotPhase current, bool hasValidBid) => current switch
	{
		LotPhase.Previewing => LotPhase.OpeningCall,
		LotPhase.OpeningCall => hasValidBid ? LotPhase.LiveBidding : LotPhase.GoingOnce,
		LotPhase.LiveBidding => LotPhase.GoingOnce,
		LotPhase.GoingOnce => LotPhase.GoingTwice,
		LotPhase.GoingTwice => hasValidBid ? LotPhase.Hammered : LotPhase.Unsold,
		_ => current
	};

	/// <summary>反偷拍加时判断：仅在 GoingOnce / GoingTwice 阶段且未达到上限（3 次）时允许加时。</summary>
	public static bool CanExtendAntiSniping(LotPhase phase, int currentExtensionCount)
		=> (phase is LotPhase.GoingOnce or LotPhase.GoingTwice)
		&& currentExtensionCount < AuctionContracts.MaxAntiSnipeExtensions;

	/// <summary>将开放 API（<see cref="OpenApiRegistry"/>）注册的第三方拍品确定性转换为内部 <see cref="AuctionLot"/> 并去重合并。</summary>
	public static List<AuctionLot> MergeOpenApiLots(
		IEnumerable<AuctionLot>? existingLots,
		IReadOnlyList<AuctionLotEntry>? apiEntries,
		int maxLots = OpenApiRegistry.MaxAuctionLots)
	{
		List<AuctionLot> merged = new List<AuctionLot>();
		HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		if (existingLots != null)
		{
			foreach (AuctionLot lot in existingLots)
			{
				if (lot == null || string.IsNullOrWhiteSpace(lot.LotId))
				{
					continue;
				}
				if (seenIds.Add(lot.LotId))
				{
					merged.Add(lot);
				}
			}
		}

		if (apiEntries == null || apiEntries.Count == 0)
		{
			return merged;
		}

		int cap = maxLots <= 0 ? int.MaxValue : maxLots;
		foreach (AuctionLotEntry entry in apiEntries)
		{
			if (merged.Count >= cap)
			{
				break;
			}
			if (entry == null || string.IsNullOrWhiteSpace(entry.OwnerModId) || string.IsNullOrWhiteSpace(entry.ItemQualifiedId))
			{
				continue;
			}
			string lotId = $"openapi:{entry.OwnerModId.Trim()}:{entry.ItemQualifiedId.Trim()}";
			if (!seenIds.Add(lotId))
			{
				continue;
			}
			int reserve = ComputeReservePrice(0, entry.ReservePrice);
			AuctionLot converted = new AuctionLot
			{
				LotId = lotId,
				QualifiedItemId = entry.ItemQualifiedId.Trim(),
				Title = string.IsNullOrWhiteSpace(entry.Title) ? entry.ItemQualifiedId.Trim() : entry.Title.Trim(),
				StoryHint = entry.StoryHint ?? "",
				OwnerId = entry.OwnerModId.Trim(),
				Source = LotSource.OpenApiModLot,
				BaseValue = reserve,
				ReservePrice = reserve,
				MinIncrement = ComputeMinIncrement(reserve),
				Tags = new List<string> { "openapi", entry.OwnerModId.Trim() }
			};
			converted.AppraisalValue = ComputeAppraisalValue(converted);
			merged.Add(converted);
		}

		return merged;
	}

	/// <summary>向持久化账本追加一条结算记录，自动维护成交额、流拍连击数与历史上限（32 条）。</summary>
	public static void RecordSettlement(AuctionPersistedBook book, AuctionSettlement settlement)
	{
		if (book == null || settlement == null)
		{
			return;
		}
		book.RecentHistory ??= new List<AuctionSettlement>();
		bool alreadyRecorded = !string.IsNullOrWhiteSpace(settlement.SettlementId)
			&& book.RecentHistory.Any(s => s != null && string.Equals(s.SettlementId, settlement.SettlementId, StringComparison.OrdinalIgnoreCase));

		book.DayKey = Math.Max(book.DayKey, settlement.TotalDay);
		if (!alreadyRecorded)
		{
			if (settlement.IsBust)
			{
				book.TotalBustsCaught++;
				book.UnsoldStreak = 0;
			}
			else if (settlement.WasUnsold)
			{
				book.UnsoldStreak++;
			}
			else if (settlement.FinalPhase == LotPhase.Hammered)
			{
				book.TotalCommissionEarned += Math.Max(0, settlement.HouseFee);
				book.UnsoldStreak = 0;
			}
		}

		book.RecentHistory.RemoveAll(s => s == null || (!string.IsNullOrWhiteSpace(settlement.SettlementId)
			&& string.Equals(s.SettlementId, settlement.SettlementId, StringComparison.OrdinalIgnoreCase)));
		book.RecentHistory.Insert(0, settlement);
		if (book.RecentHistory.Count > AuctionPersistedBook.MaxRecentHistory)
		{
			book.RecentHistory.RemoveRange(AuctionPersistedBook.MaxRecentHistory, book.RecentHistory.Count - AuctionPersistedBook.MaxRecentHistory);
		}
	}
}
