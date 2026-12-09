using System;
using System.Collections.Generic;

namespace AISV.Core.Election;

/// <summary>镇长竞选候选人列表单行视图模型。</summary>
public sealed record ElectionCandidateRowDto(
	string Id,
	string Name,
	string Platform,
	int SupportPct,
	bool IsPlayer,
	bool IsIncumbent,
	bool IsUnlocked,
	bool IsWinner,
	string BuffFocusTag);

/// <summary>深度市政议会单条法案视图模型。</summary>
public sealed record ElectionPolicyRowDto(
	int KindInt,
	string Title,
	string EffectSummary,
	string CostLabel,
	bool IsEnacted,
	bool CanAfford,
	string StatusTag);

/// <summary>黑板开票中的单张选票木牌令牌。</summary>
public sealed record ElectionBallotTokenDto(
	string VoterNpc,
	string CandidateId,
	int WeightScore,
	bool IsSuspenseTail);

/// <summary>木质黑板开票与胜选三选一 Buff 弹窗快照。</summary>
public sealed record ElectionBallotStateDto(
	bool IsOpen,
	string Title,
	string Subtitle,
	IReadOnlyList<ElectionCandidateRowDto> Candidates,
	IReadOnlyList<ElectionBallotTokenDto> BallotTokens,
	int RevealedCount,
	bool IsTallyFinished,
	string WinnerId,
	string WinnerName,
	bool IsPlayerWinner,
	string SelectedBuff)
{
	public static ElectionBallotStateDto Empty { get; } = new(
		IsOpen: false,
		Title: "",
		Subtitle: "",
		Candidates: Array.Empty<ElectionCandidateRowDto>(),
		BallotTokens: Array.Empty<ElectionBallotTokenDto>(),
		RevealedCount: 0,
		IsTallyFinished: false,
		WinnerId: "",
		WinnerName: "",
		IsPlayerWinner: false,
		SelectedBuff: "");
}

/// <summary>镇广场三轮辩论剧场实时状态快照。</summary>
public sealed record ElectionDebateStateDto(
	bool IsActive,
	int RoundNumber,
	int MaxRounds,
	string OpponentName,
	string OpponentId,
	string OpponentLine,
	string ModeratorNote,
	int PlayerApproval,
	int OpponentApproval,
	string MoodTicker,
	List<string> QuickPitches,
	bool IsAwaitingAi,
	bool IsCompleted)
{
	public static ElectionDebateStateDto Empty { get; } = new(
		IsActive: false,
		RoundNumber: 0,
		MaxRounds: 3,
		OpponentName: "",
		OpponentId: "",
		OpponentLine: "",
		ModeratorNote: "",
		PlayerApproval: 50,
		OpponentApproval: 50,
		MoodTicker: "",
		QuickPitches: new List<string>(),
		IsAwaitingAi: false,
		IsCompleted: false);
}

/// <summary>手机与电脑「镇长竞选」应用页总览快照。</summary>
public sealed record ElectionOverviewDto(
	string PhaseLabel,
	string CurrentMayorName,
	string ActiveBuffTitle,
	string ActiveBuffDesc,
	string NextDebateDayLabel,
	bool IsDebateToday,
	bool IsDebateLive,
	string ModeLabel,
	bool IsDeepCouncil,
	bool HasPlayerRegistered,
	int BrokenPromiseCount,
	bool ProtestActive,
	string ProtestersSummary,
	IReadOnlyList<ElectionCandidateRowDto> Candidates,
	IReadOnlyList<ElectionPolicyRowDto> Policies,
	ElectionBallotStateDto? LastTally,
	IReadOnlyList<string> RecentDebateNotes)
{
	public static ElectionOverviewDto Empty { get; } = new(
		PhaseLabel: "",
		CurrentMayorName: "",
		ActiveBuffTitle: "",
		ActiveBuffDesc: "",
		NextDebateDayLabel: "",
		IsDebateToday: false,
		IsDebateLive: false,
		ModeLabel: "",
		IsDeepCouncil: false,
		HasPlayerRegistered: false,
		BrokenPromiseCount: 0,
		ProtestActive: false,
		ProtestersSummary: "",
		Candidates: Array.Empty<ElectionCandidateRowDto>(),
		Policies: Array.Empty<ElectionPolicyRowDto>(),
		LastTally: null,
		RecentDebateNotes: Array.Empty<string>());
}

/// <summary>竞选与议会交互操作的结果反馈。</summary>
public sealed record ElectionActionResult(bool Ok, string Message);

/// <summary>镇长竞选 UI 与底层服务之间的解耦桥接契约。</summary>
public interface IElectionUiBridge
{
	ElectionOverviewDto GetOverview();

	ElectionDebateStateDto GetDebateState();

	ElectionBallotStateDto GetBallotState();

	ElectionActionResult StartDebate();

	ElectionActionResult RegisterPlayer();

	ElectionActionResult SubmitDebatePitch(string pitch);

	ElectionActionResult PickWinnerBuff(int buffKindInt);

	ElectionActionResult EnactCouncilPolicy(int policyKindInt);
}
