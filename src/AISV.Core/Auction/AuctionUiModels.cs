using System;
using System.Collections.Generic;

namespace AISV.Core.Auction;

/// <summary>拍卖沙龙 HUD 实时横幅的只读快照（AISV.Game -> AISV.UI 解耦传输）。</summary>
public sealed record AuctionHudSnapshot(
	bool IsActive,
	bool IsPlayerTurnPending,
	string PhaseLabel,
	string LotTitle,
	string LotSourceTag,
	string StoryHint,
	string QualifiedItemId,
	int CurrentBid,
	int MinimumNextBid,
	string HighestBidderName,
	float SecondsRemaining,
	bool ReserveMet,
	bool IsStolenWhisper,
	bool IsUnderground,
	int PlayerMoney,
	bool PlayerHasEscrow,
	string DryHumorTicker,
	string BiddersSummary)
{
	public static AuctionHudSnapshot Empty { get; } = new(
		IsActive: false,
		IsPlayerTurnPending: false,
		PhaseLabel: "",
		LotTitle: "",
		LotSourceTag: "",
		StoryHint: "",
		QualifiedItemId: "",
		CurrentBid: 0,
		MinimumNextBid: 0,
		HighestBidderName: "",
		SecondsRemaining: 0f,
		ReserveMet: false,
		IsStolenWhisper: false,
		IsUnderground: false,
		PlayerMoney: 0,
		PlayerHasEscrow: false,
		DryHumorTicker: "",
		BiddersSummary: "");
}

/// <summary>拍品预展清单中的单件拍品展示模型。</summary>
public sealed record AuctionCatalogRowDto(
	string LotId,
	string QualifiedItemId,
	string Title,
	string OwnerName,
	string SourceTag,
	int AppraisalValue,
	int ReservePrice,
	IReadOnlyList<string> TopInterestNpcs,
	string WhisperBadge,
	string StoryHint,
	string StatusTag,
	int WinningPrice);

/// <summary>玩家背包中可提交委托寄拍的候选物品模型。</summary>
public sealed record AuctionConsignCandidateDto(
	int InventorySlot,
	string QualifiedItemId,
	string DisplayName,
	int Stack,
	int SuggestedReserve,
	int MinReserve,
	int MaxReserve,
	bool IsStolen,
	bool IsHeirloom,
	string SourceHint);

/// <summary>拍卖沙龙成交档案中的单条历史记录模型。</summary>
public sealed record AuctionHistoryRowDto(
	string DayLabel,
	string LotTitle,
	string VenueName,
	string WinnerName,
	int HammerPrice,
	string OutcomeTag,
	string DryHumorNote,
	bool IsBust,
	bool IsUnsold);

/// <summary>手机与电脑拍卖沙龙应用页的综合总览快照。</summary>
public sealed record AuctionAppOverviewDto(
	bool IsAuctionLive,
	string NextScheduleLabel,
	string VenueName,
	IReadOnlyList<AuctionCatalogRowDto> Catalog,
	IReadOnlyList<AuctionConsignCandidateDto> ConsignCandidates,
	IReadOnlyList<AuctionHistoryRowDto> History,
	int TotalAuctions,
	int TotalCommission,
	bool CanTriggerConsign)
{
	public static AuctionAppOverviewDto Empty { get; } = new(
		IsAuctionLive: false,
		NextScheduleLabel: "",
		VenueName: "",
		Catalog: Array.Empty<AuctionCatalogRowDto>(),
		ConsignCandidates: Array.Empty<AuctionConsignCandidateDto>(),
		History: Array.Empty<AuctionHistoryRowDto>(),
		TotalAuctions: 0,
		TotalCommission: 0,
		CanTriggerConsign: false);
}

/// <summary>拍卖出价或寄拍操作的结果反馈。</summary>
public sealed record AuctionBidActionResult(bool Ok, string Message);

/// <summary>拍卖沙龙 UI 与底层游戏服务之间的可选桥接接口。</summary>
public interface IAuctionUiBridge
{
	AuctionAppOverviewDto GetOverview();

	AuctionHudSnapshot GetHudSnapshot();

	AuctionBidActionResult PlaceQuickBid(int incrementPercent);

	void PassTurn();

	AuctionBidActionResult ConsignItem(int inventorySlot, int reservePrice);

	AuctionBidActionResult StartManualPreviewOrJoin();
}
