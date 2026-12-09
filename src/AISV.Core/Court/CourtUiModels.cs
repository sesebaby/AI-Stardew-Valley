using System;
using System.Collections.Generic;

namespace AISV.Core.Court;

/// <summary>听证质证与镇上悬案单件物证视图模型。</summary>
public sealed record CourtExhibitRowDto(
	string Id,
	string Title,
	string Summary,
	string LocationFound,
	bool IsContradiction,
	bool Collected);

/// <summary>鹈鹕镇社区听证与质证剧场实时状态快照。</summary>
public sealed record CourtHearingStateDto(
	bool IsActive,
	string CaseId,
	string Title,
	string OffenseTag,
	string PhaseLabel,
	int RoundNumber,
	int MaxRounds,
	string SuspectNpc,
	string SuspectDisplay,
	string WitnessNpc,
	string WitnessDisplay,
	string WitnessTestimony,
	string LieExcerpt,
	bool ContradictionStruck,
	string ContradictionBadgeText,
	int SuspectDefenseHp,
	int VerdictScore,
	bool PoliceTrimActive,
	IReadOnlyList<CourtExhibitRowDto> Exhibits,
	List<string> QuickArguments,
	bool IsAwaitingAi,
	bool IsCompleted,
	string OutcomeHeadline,
	string OutcomeSummary,
	string VerdictBadge,
	bool HasNewspaperReady)
{
	public static CourtHearingStateDto Empty { get; } = new(
		IsActive: false,
		CaseId: "",
		Title: "",
		OffenseTag: "",
		PhaseLabel: "",
		RoundNumber: 0,
		MaxRounds: 3,
		SuspectNpc: "",
		SuspectDisplay: "",
		WitnessNpc: "",
		WitnessDisplay: "",
		WitnessTestimony: "",
		LieExcerpt: "",
		ContradictionStruck: false,
		ContradictionBadgeText: "",
		SuspectDefenseHp: 100,
		VerdictScore: 0,
		PoliceTrimActive: false,
		Exhibits: Array.Empty<CourtExhibitRowDto>(),
		QuickArguments: new List<string>(),
		IsAwaitingAi: false,
		IsCompleted: false,
		OutcomeHeadline: "",
		OutcomeSummary: "",
		VerdictBadge: "",
		HasNewspaperReady: false);
}

/// <summary>《鹈鹕镇周报》头版特刊弹窗数据模型。</summary>
public sealed record CourtNewspaperDto(
	string CaseId,
	string IssueTitle,
	string Headline,
	string Subhead,
	string BodyParagraph,
	int SealKindInt,
	string SealTag,
	string ImagePath)
{
	public static CourtNewspaperDto Empty { get; } = new(
		CaseId: "",
		IssueTitle: "",
		Headline: "",
		Subhead: "",
		BodyParagraph: "",
		SealKindInt: 0,
		SealTag: "",
		ImagePath: "");
}

/// <summary>历史裁决与往期周报档案单行视图模型。</summary>
public sealed record CourtHistoryRowDto(
	string DayLabel,
	string CaseTitle,
	string VerdictTag,
	string SealTag,
	string SummaryNote,
	string NewspaperImagePath,
	string NewspaperHeadline);

/// <summary>手机与电脑「镇民法庭」应用页总览快照。</summary>
public sealed record CourtOverviewDto(
	bool HasActiveHearing,
	bool HasActiveMystery,
	string ActiveMysteryTitle,
	int PendingServiceDays,
	bool PoliceCompatActive,
	string SummaryBanner,
	IReadOnlyList<CourtExhibitRowDto> ActiveExhibits,
	IReadOnlyList<string> SuspectsList,
	IReadOnlyList<CourtHistoryRowDto> History,
	CourtNewspaperDto? LatestNewspaper)
{
	public static CourtOverviewDto Empty { get; } = new(
		HasActiveHearing: false,
		HasActiveMystery: false,
		ActiveMysteryTitle: "",
		PendingServiceDays: 0,
		PoliceCompatActive: false,
		SummaryBanner: "",
		ActiveExhibits: Array.Empty<CourtExhibitRowDto>(),
		SuspectsList: Array.Empty<string>(),
		History: Array.Empty<CourtHistoryRowDto>(),
		LatestNewspaper: null);
}

/// <summary>听证质证、悬案指认与周报操作的结果反馈。</summary>
public sealed record CourtActionResult(bool Ok, string Message, bool OpenedNewspaper = false);

/// <summary>镇民法庭 UI 与底层服务之间的解耦桥接契约。</summary>
public interface ICourtUiBridge
{
	CourtOverviewDto GetOverview();

	CourtHearingStateDto GetHearingState();

	CourtActionResult StartOrResumeHearing();

	CourtActionResult SubmitHearingTurn(string argument, string? exhibitId = null);

	CourtActionResult InspectMysteryClue(string exhibitId);

	CourtActionResult AccuseMysterySuspect(string suspectNpc);

	CourtNewspaperDto? GetLatestNewspaper();
}
