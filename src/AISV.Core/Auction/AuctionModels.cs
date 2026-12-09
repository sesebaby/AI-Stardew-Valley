using System;
using System.Collections.Generic;
using AISV.Core.Storage;

namespace AISV.Core.Auction;

/// <summary>拍卖会场次类型。</summary>
public enum AuctionKind
{
	SaloonShowcase = 0,
	CommunityGrand = 1,
	UndergroundMidnight = 2
}

/// <summary>拍品来源。</summary>
public enum LotSource
{
	NpcHeirloom = 0,
	PlayerConsignment = 1,
	OpenApiModLot = 2,
	UnknownMysteryBox = 3,
	StolenContraband = 4,
	FarmerMartSurplus = 5
}

/// <summary>单件拍品的流程阶段。</summary>
public enum LotPhase
{
	Scheduled = 0,
	Previewing = 1,
	OpeningCall = 2,
	LiveBidding = 3,
	GoingOnce = 4,
	GoingTwice = 5,
	Hammered = 6,
	Unsold = 7,
	ConfiscatedBust = 8,
	Cancelled = 9
}

/// <summary>舞台视觉/演出提示（供 AISV.Game / UI 消费，纯枚举无贴图依赖）。</summary>
public enum AuctionVfxCue
{
	None = 0,
	GavelHammer = 1,
	BidderSpark = 2,
	DryHumorUnsold = 3,
	TumbleweedSkip = 4,
	SheriffBustConfiscate = 5,
	LedgerBankruptSigh = 6,
	AuctioneerHitstop = 7
}

/// <summary>拍卖会静态契约常量与标签辅助（严禁使用 aisv_ 上下文标签，避免与盲盒打包冲突）。</summary>
public static class AuctionContracts
{
	/// <summary>NPC 传家宝/私货 modData 前缀（绝不使用 aisv_*）。</summary>
	public const string HeirloomModDataPrefix = "AIStardewValley.Core/Heirloom";
	public const string HeirloomOwnerKey = HeirloomModDataPrefix + "/Owner";
	public const string HeirloomTitleKey = HeirloomModDataPrefix + "/Title";
	public const string HeirloomStoryKey = HeirloomModDataPrefix + "/Story";
	public const string HeirloomLotIdKey = HeirloomModDataPrefix + "/LotId";

	public const int MinReservePrice = 10;
	public const int MaxAntiSnipeExtensions = 3;
	public const int SaturdayStartTime = 2000;
	public const int SaturdayEndTime = 2330;
	public const int UndergroundStartTime = 2100;
	public const int UndergroundEndTime = 2350;

	public static bool IsHeirloomModDataKey(string? key)
		=> !string.IsNullOrWhiteSpace(key)
		&& key.StartsWith(HeirloomModDataPrefix, StringComparison.OrdinalIgnoreCase);

	public static Dictionary<string, string> BuildHeirloomTags(string ownerId, string title, string storyHint = "", string lotId = "")
	{
		Dictionary<string, string> tags = new Dictionary<string, string>(StringComparer.Ordinal);
		if (!string.IsNullOrWhiteSpace(ownerId))
		{
			tags[HeirloomOwnerKey] = ownerId.Trim();
		}
		if (!string.IsNullOrWhiteSpace(title))
		{
			tags[HeirloomTitleKey] = title.Trim();
		}
		if (!string.IsNullOrWhiteSpace(storyHint))
		{
			tags[HeirloomStoryKey] = storyHint.Trim();
		}
		if (!string.IsNullOrWhiteSpace(lotId))
		{
			tags[HeirloomLotIdKey] = lotId.Trim();
		}
		return tags;
	}
}

/// <summary>单件拍品描述与估值信息。</summary>
public sealed class AuctionLot
{
	public string LotId { get; set; } = "";

	public string QualifiedItemId { get; set; } = "";

	public string Title { get; set; } = "";

	public string StoryHint { get; set; } = "";

	public string OwnerId { get; set; } = "";

	public LotSource Source { get; set; } = LotSource.NpcHeirloom;

	public int BaseValue { get; set; }

	public int AppraisalValue { get; set; }

	public int ReservePrice { get; set; } = AuctionContracts.MinReservePrice;

	public int MinIncrement { get; set; } = AuctionContracts.MinReservePrice;

	public bool IsUnknownBox { get; set; }

	public bool IsStolen { get; set; }

	public string StolenVictim { get; set; } = "";

	public List<string> Tags { get; set; } = new List<string>();

	public int Stack { get; set; } = 1;

	public int Quality { get; set; }

	public bool HasDisguiseWrap { get; set; }

	public long ConsignorFarmerId { get; set; }

	public string MysteryClue1 { get; set; } = "";

	public string MysteryClue2 { get; set; } = "";

	public int UnsoldCarryoverCount { get; set; }
}

/// <summary>单次有效竞价记录。</summary>
public sealed class BidRecord
{
	public long Version { get; set; }

	public string LotId { get; set; } = "";

	public string BidderId { get; set; } = "";

	public string BidderDisplay { get; set; } = "";

	public bool IsPlayer { get; set; }

	public long FarmerId { get; set; }

	public int Amount { get; set; }

	public int HostTick { get; set; }

	public string Callout { get; set; } = "";

	public bool IsSyndicate { get; set; }

	public List<string> PoolMembers { get; set; } = new List<string>();
}

/// <summary>单件拍品落槌/流拍/查封的幂等结算结果。</summary>
public sealed class AuctionSettlement
{
	public string SettlementId { get; set; } = "";

	public string LotId { get; set; } = "";

	public LotPhase FinalPhase { get; set; }

	public string WinnerId { get; set; } = "";

	public bool IsPlayerWin { get; set; }

	public long WinnerFarmerId { get; set; }

	public int HammerPrice { get; set; }

	public int SellerPayout { get; set; }

	public int HouseFee { get; set; }

	public bool IsBust { get; set; }

	public bool WasUnsold { get; set; }

	public int ThiefFine { get; set; }

	public int BustFriendshipPenalty { get; set; }

	public int NpcMoodDelta { get; set; }

	public AuctionVfxCue VfxCue { get; set; }

	public string Headline { get; set; } = "";

	public int TotalDay { get; set; }

	public AuctionKind Kind { get; set; }
}

/// <summary>当前正在进行的拍卖轮次内存状态（由房主 CAS 账本仲裁）。</summary>
public sealed class AuctionRoundState
{
	public string AuctionId { get; set; } = "";

	public int TotalDay { get; set; }

	public AuctionKind Kind { get; set; } = AuctionKind.SaloonShowcase;

	public string Venue { get; set; } = "Saloon";

	public string Auctioneer { get; set; } = "Lewis";

	public int CurrentLotIndex { get; set; } = -1;

	public LotPhase Phase { get; set; } = LotPhase.Scheduled;

	public long Version { get; set; }

	public int CurrentBid { get; set; }

	public string HighestBidderId { get; set; } = "";

	public bool HighestBidderIsPlayer { get; set; }

	public long HighestBidderFarmerId { get; set; }

	public int PhaseTicksRemaining { get; set; }

	public int ExtensionCount { get; set; }

	public List<AuctionLot> Lots { get; set; } = new List<AuctionLot>();

	public List<BidRecord> Bids { get; set; } = new List<BidRecord>();

	public List<AuctionSettlement> Settlements { get; set; } = new List<AuctionSettlement>();

	public Dictionary<long, int> PlayerEscrow { get; set; } = new Dictionary<long, int>();

	public HashSet<string> SettledLotIds { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	public HashSet<string> SettledIds { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	public AuctionVfxCue LastVfxCue { get; set; } = AuctionVfxCue.None;

	public AuctionLot? CurrentLot => CurrentLotIndex >= 0 && CurrentLotIndex < Lots.Count ? Lots[CurrentLotIndex] : null;
}

/// <summary>持久化在存档里的拍卖行总账（town/auction_book.json）。</summary>
public sealed class AuctionPersistedBook
{
	public const string Path = "town/auction_book.json";

	public const int MaxRecentHistory = 32;

	public static readonly DocumentType<AuctionPersistedBook> Doc = new DocumentType<AuctionPersistedBook>(
		"鹈鹕镇拍卖行",
		1,
		() => new AuctionPersistedBook());

	public int DayKey { get; set; }

	public int TotalAuctionsHosted { get; set; }

	public long TotalCommissionEarned { get; set; }

	public int TotalBustsCaught { get; set; }

	public int UnsoldStreak { get; set; }

	public List<AuctionSettlement> RecentHistory { get; set; } = new List<AuctionSettlement>();

	public List<AuctionLot> ScheduledLots { get; set; } = new List<AuctionLot>();

	public List<AuctionLot> PendingConsignments { get; set; } = new List<AuctionLot>();

	public int LastUndergroundDay { get; set; } = -1;
}

/// <summary>当日拍卖排期判定结果。</summary>
public sealed record AuctionSchedulePlan(
	bool ShouldRun,
	AuctionKind Kind,
	int StartTime,
	int EndTime,
	string Venue,
	string Auctioneer,
	string Reason);

/// <summary>NPC 心理价位拆解结果（用于验证月生活保留金与防大户熔断）。</summary>
public sealed record AuctionWtpBreakdown(
	int TotalFunds,
	int LiquidCash,
	int MonthlyReserve,
	int HardCap,
	int DesiredPrice,
	int MaxWtp,
	float RiskAppetite,
	bool IsInsolvent);

/// <summary>单轮 NPC AI 竞价节拍评估结果。</summary>
public sealed record NpcBidDecision(
	bool ShouldBid,
	int BidAmount,
	string Tone,
	string CalloutKey,
	AuctionVfxCue VfxCue,
	bool IsInsolventSigh,
	bool IsRivalPush,
	bool IsGroupPool,
	IReadOnlyList<string> PoolContributors);
