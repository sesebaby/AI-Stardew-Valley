using System;
using System.Collections.Generic;
using AISV.Core.Storage;

namespace AISV.Core.Election;

/// <summary>镇长竞选与市政模式：轻快 3 分钟广场辩论（默认推荐）或 14 天深度市政议会。</summary>
public enum ElectionMode
{
	LightDebate = 0,
	DeepCouncil = 1
}

/// <summary>镇政关注轴向：医疗、基建、商贸、民生。</summary>
public enum CivicAxis
{
	Medical = 0,
	Infra = 1,
	Commerce = 2,
	Welfare = 3
}

/// <summary>轻快模式胜出后解锁的 3 选 1 镇政 Buff。</summary>
public enum TownBuffKind
{
	None = 0,
	SeedTaxWaiver = 1,
	PavedLampsSpeed = 2,
	CivicMedicalAid = 3
}

/// <summary>深度市政议会可表决的 6 项金币回收与镇政法案。</summary>
public enum CouncilPolicyKind
{
	PavedRoadsLamps = 0,
	FreeBus = 1,
	HarveyMedical = 2,
	PovertyStipend = 3,
	TradeTaxAdjust = 4,
	NewCivicFestival = 5
}

/// <summary>单届镇长竞选与执政周期所处阶段。</summary>
public enum ElectionPhase
{
	Idle = 0,
	Campaigning = 1,
	Debating = 2,
	BallotTally = 3,
	BuffSelection = 4,
	InOffice = 5
}

/// <summary>四维市政利益权重向量（各轴 0..1）。</summary>
public sealed record CivicVector(
	float Medical = 0f,
	float Infra = 0f,
	float Commerce = 0f,
	float Welfare = 0f)
{
	public CivicVector Clamped() => new CivicVector(
		Clamp01(Medical),
		Clamp01(Infra),
		Clamp01(Commerce),
		Clamp01(Welfare));

	public float AxisWeight(CivicAxis axis) => axis switch
	{
		CivicAxis.Medical => Clamp01(Medical),
		CivicAxis.Infra => Clamp01(Infra),
		CivicAxis.Commerce => Clamp01(Commerce),
		CivicAxis.Welfare => Clamp01(Welfare),
		_ => 0f
	};

	public float Dot(CivicVector? other)
	{
		if (other == null)
		{
			return 0f;
		}
		CivicVector a = Clamped();
		CivicVector b = other.Clamped();
		return a.Medical * b.Medical
			+ a.Infra * b.Infra
			+ a.Commerce * b.Commerce
			+ a.Welfare * b.Welfare;
	}

	public float Magnitude()
	{
		CivicVector a = Clamped();
		return MathF.Sqrt(a.Medical * a.Medical + a.Infra * a.Infra + a.Commerce * a.Commerce + a.Welfare * a.Welfare);
	}

	public float CosineSimilarity(CivicVector? other)
	{
		if (other == null)
		{
			return 0f;
		}
		float magA = Magnitude();
		float magB = other.Magnitude();
		if (magA <= 1e-5f || magB <= 1e-5f)
		{
			return 0f;
		}
		return Math.Clamp(Dot(other) / (magA * magB), 0f, 1f);
	}

	public CivicAxis DominantAxis()
	{
		CivicVector a = Clamped();
		CivicAxis best = CivicAxis.Medical;
		float bestVal = a.Medical;
		if (a.Infra > bestVal)
		{
			best = CivicAxis.Infra;
			bestVal = a.Infra;
		}
		if (a.Commerce > bestVal)
		{
			best = CivicAxis.Commerce;
			bestVal = a.Commerce;
		}
		if (a.Welfare > bestVal)
		{
			best = CivicAxis.Welfare;
		}
		return best;
	}

	public static CivicVector FromAxis(CivicAxis axis, float primary = 1f, float secondary = 0.15f)
	{
		float p = Clamp01(primary);
		float s = Clamp01(secondary);
		return axis switch
		{
			CivicAxis.Medical => new CivicVector(p, s, s * 0.5f, s),
			CivicAxis.Infra => new CivicVector(s * 0.5f, p, s, s * 0.5f),
			CivicAxis.Commerce => new CivicVector(s * 0.5f, s, p, s * 0.5f),
			CivicAxis.Welfare => new CivicVector(s, s * 0.5f, s * 0.5f, p),
			_ => new CivicVector(0.5f, 0.5f, 0.5f, 0.5f)
		};
	}

	private static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}

/// <summary>参选人资料与竞选表现。</summary>
public sealed class ElectionCandidate
{
	public string Id { get; set; } = "";

	public string DisplayName { get; set; } = "";

	public string PlatformSummary { get; set; } = "";

	public CivicVector PlatformVector { get; set; } = new CivicVector();

	public bool IsPlayer { get; set; }

	public bool Unlocked { get; set; }

	public float SupportEstimate { get; set; }

	public int StanceScoreSum { get; set; }

	public List<string> Promises { get; set; } = new List<string>();
}

/// <summary>广场辩论单轮发言与裁定记录。</summary>
public sealed class DebateTurnRecord
{
	public int TurnIndex { get; set; }

	public string SpeakerId { get; set; } = "";

	public string PitchText { get; set; } = "";

	public CivicAxis FocusAxis { get; set; }

	public int ClampedStanceScore { get; set; }

	public CivicVector InferredVector { get; set; } = new CivicVector();

	public string ModeratorReaction { get; set; } = "";

	public string RivalRebuttal { get; set; } = "";
}

/// <summary>单个村民的选票拆解与投票归属。</summary>
public sealed class BallotVoteEntry
{
	public string VoterNpc { get; set; } = "";

	public string CandidateId { get; set; } = "";

	public float FriendshipPart { get; set; }

	public float InterestPart { get; set; }

	public float ReputationPart { get; set; }

	public float TotalScore { get; set; }

	public int IconVariant { get; set; }
}

/// <summary>黑板开票结果与最后 3 票悬念排序。</summary>
public sealed class ElectionTallyResult
{
	public List<BallotVoteEntry> OrderedVotes { get; set; } = new List<BallotVoteEntry>();

	public Dictionary<string, int> CountsByCandidate { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	public string WinnerId { get; set; } = "";

	public int Margin { get; set; }

	public bool UsedSuspenseLastThree { get; set; }
}

/// <summary>市政议会单条法案状态。</summary>
public sealed class CouncilPolicyState
{
	public CouncilPolicyKind Kind { get; set; }

	public bool IsEnacted { get; set; }

	public int CostGold { get; set; }

	public int SeasonalUpkeep { get; set; }

	public bool PromisesKept { get; set; }

	public int LastEnactedDay { get; set; } = -1;
}

/// <summary>持久化在存档里的竞选与市政账本（world/election.json）。</summary>
public sealed class ElectionPersistedBook
{
	public const string Path = "world/election.json";

	public static readonly DocumentType<ElectionPersistedBook> Doc = new DocumentType<ElectionPersistedBook>(
		"小镇镇长竞选与市政",
		1,
		() => new ElectionPersistedBook());

	public int CycleId { get; set; }

	public int SeasonIndex { get; set; }

	public ElectionMode Mode { get; set; } = ElectionMode.LightDebate;

	public ElectionPhase Phase { get; set; } = ElectionPhase.Idle;

	public string CurrentMayorId { get; set; } = "Lewis";

	public TownBuffKind ActiveBuff { get; set; } = TownBuffKind.None;

	public int MayorTermEndDay { get; set; } = -1;

	public int BrokenPromiseCount { get; set; }

	public bool ProtestActive { get; set; }

	public List<string> ProtestingNpcs { get; set; } = new List<string>();

	public List<ElectionCandidate> Candidates { get; set; } = new List<ElectionCandidate>();

	public List<DebateTurnRecord> DebateHistory { get; set; } = new List<DebateTurnRecord>();

	public ElectionTallyResult? LastTally { get; set; }

	public List<CouncilPolicyState> Policies { get; set; } = new List<CouncilPolicyState>();

	public bool VotedThisSeason { get; set; }
}

/// <summary>双季选举日排期判定结果。</summary>
public sealed record ElectionSchedulePlan(
	bool IsDebateDay,
	int ScheduledDayOfMonth,
	bool ShiftedFromFestival,
	bool ShouldTriggerCampaignStart,
	string Reason);

/// <summary>候选人解锁输入条件。</summary>
public sealed record CandidateUnlockContext(
	bool PlayerRegistered = true,
	int PierreHearts = 0,
	bool MartSuccess = false,
	int RobinHearts = 0,
	int FarmBuildingsCount = 0,
	bool JojaPath = false,
	int MartRevenue = 0,
	int MorrisHearts = 0,
	string PlayerName = "Farmer");

/// <summary>单个投票者对某个候选人的评估输入。</summary>
public sealed record VoterBallotInput(
	string VoterNpc,
	IReadOnlyDictionary<string, float> CandidateAffinityHearts,
	IReadOnlyDictionary<string, int> CandidateStanceScores,
	IReadOnlyDictionary<string, float> CandidateReputation01,
	IReadOnlyDictionary<string, float>? CandidateRumorDelta = null,
	int BrokenPromiseCount = 0);

/// <summary>3 选 1 镇政 Buff 规格说明。</summary>
public sealed record TownBuffSpec(
	TownBuffKind Kind,
	string Title,
	string Summary,
	CivicAxis Axis);

/// <summary>6 项市政议会法案规格说明。</summary>
public sealed record CouncilPolicySpec(
	CouncilPolicyKind Kind,
	string Title,
	string Summary,
	int CostGold,
	int SeasonalUpkeep,
	CivicAxis Axis,
	IReadOnlyList<string> Beneficiaries);
