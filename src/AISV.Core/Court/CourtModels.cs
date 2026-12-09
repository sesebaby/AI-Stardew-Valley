using System;
using System.Collections.Generic;
using AISV.Core.Storage;

namespace AISV.Core.Court;

/// <summary>社区法庭模式：3 轮社区听证会（默认开启）或可选每季动态悬案推理。</summary>
public enum CourtMode
{
	CommunityHearing = 0,
	SeasonalMystery = 1
}

/// <summary>触发社区听证会或悬案审理的案由类别。</summary>
public enum OffenseKind
{
	FencedGoods = 0,
	Brawl = 1,
	DebtOverdue = 2,
	TheftCaught = 3,
	AuctionBust = 4,
	TownDisturbance = 5,
	MysteryCase = 6
}

/// <summary>听证会与悬案审理所处的阶段。</summary>
public enum CourtPhase
{
	Idle = 0,
	InvestigatingClues = 1,
	Convening = 2,
	Round1Plea = 3,
	Round2Witness = 4,
	Round3Rebuttal = 5,
	VerdictDelivered = 6,
	Archived = 7
}

/// <summary>四档确定性裁定结果。</summary>
public enum VerdictTier
{
	Acquitted = 0,
	CommunityService = 1,
	Upheld = 2,
	PerjuryPenalty = 3
}

/// <summary>次日《鹈鹕镇周报》头版印章类型。</summary>
public enum NewspaperSealKind
{
	None = 0,
	WantedJailBars = 1,
	AcquittedWreath = 2,
	DetectiveMedal = 3
}

/// <summary>单件物证条目（供模式 A 证物对照与模式 B 悬案搜证使用）。</summary>
public sealed class EvidenceExhibit
{
	public string Id { get; set; } = "";

	public string Title { get; set; } = "";

	public string Summary { get; set; } = "";

	public string LocationFound { get; set; } = "";

	public bool IsContradiction { get; set; }

	public string TargetClaimKey { get; set; } = "";

	public bool Collected { get; set; }

	public int CollectedDay { get; set; }
}

/// <summary>模式 B 无辜嫌疑人的红鲱鱼小秘密与不在场口供。</summary>
public sealed class MysteryRedHerring
{
	public string SuspectNpc { get; set; } = "";

	public string HarmlessSecret { get; set; } = "";

	public string AlibiClaim { get; set; } = "";
}

/// <summary>模式 B 每季动态生成的悬案记录。</summary>
public sealed class MysteryCaseRecord
{
	public string CaseId { get; set; } = "";

	public int SeasonIndex { get; set; }

	public string VictimNpc { get; set; } = "";

	public string IncidentSummary { get; set; } = "";

	public string CrimeTimeWindow { get; set; } = "";

	public string CrimeLocation { get; set; } = "";

	public string TrueCulprit { get; set; } = "";

	public string KeyContradictionExhibitId { get; set; } = "";

	public List<string> Suspects { get; set; } = new List<string>();

	public List<MysteryRedHerring> RedHerrings { get; set; } = new List<MysteryRedHerring>();

	public List<EvidenceExhibit> Exhibits { get; set; } = new List<EvidenceExhibit>();

	public string AccusedNpc { get; set; } = "";

	public bool Resolved { get; set; }

	public bool SolvedCorrectly { get; set; }
}

/// <summary>单轮听证质询记录。</summary>
public sealed class HearingTurnRecord
{
	public int RoundNumber { get; set; }

	public string PlayerStrategy { get; set; } = "";

	public string PlayerUtterance { get; set; } = "";

	public string PresentedExhibitId { get; set; } = "";

	public int JudgeDelta { get; set; }

	public bool ContradictionTriggered { get; set; }

	public string LieExcerpt { get; set; } = "";

	public string WitnessLine { get; set; } = "";

	public int DefenseDamage { get; set; }

	public string JuryMood { get; set; } = "";

	public string JudgeNote { get; set; } = "";
}

/// <summary>单场社区听证会/悬案庭审完整卷宗。</summary>
public sealed class HearingCaseRecord
{
	public string CaseId { get; set; } = "";

	public int DayNumber { get; set; }

	public CourtMode Mode { get; set; } = CourtMode.CommunityHearing;

	public OffenseKind Offense { get; set; } = OffenseKind.TownDisturbance;

	public string DefendantName { get; set; } = "Farmer";

	public string WitnessNpc { get; set; } = "";

	public string VenueName { get; set; } = "CommunityCenter";

	public bool PoliceBadgeActive { get; set; }

	public int BaseSeverity { get; set; }

	public float HeartsScore { get; set; }

	public float WitnessCertainty { get; set; }

	public int EvidenceBonus { get; set; }

	public int JudgeDeltaSum { get; set; }

	public int FinalVerdictScore { get; set; }

	public VerdictTier Verdict { get; set; } = VerdictTier.CommunityService;

	public NewspaperSealKind NewspaperSeal { get; set; } = NewspaperSealKind.None;

	public string NewspaperHeadline { get; set; } = "";

	public string NewspaperBody { get; set; } = "";

	public string NewspaperImagePath { get; set; } = "";

	public int FineGold { get; set; }

	public int ServiceDays { get; set; }

	public int SuspectDefenseHp { get; set; } = 100;

	public CourtPhase Phase { get; set; } = CourtPhase.Idle;

	public List<EvidenceExhibit> Exhibits { get; set; } = new List<EvidenceExhibit>();

	public List<HearingTurnRecord> Turns { get; set; } = new List<HearingTurnRecord>();

	public MysteryCaseRecord? Mystery { get; set; }
}

/// <summary>持久化在存档里的社区法庭与悬案卷宗（world/court.json）。</summary>
public sealed class CourtPersistedBook
{
	public const string Path = "world/court.json";

	public const int MaxHistoryEntries = 24;

	public static readonly DocumentType<CourtPersistedBook> Doc = new DocumentType<CourtPersistedBook>(
		"小镇社区法庭与悬案卷宗",
		1,
		() => new CourtPersistedBook());

	public HearingCaseRecord? ActiveHearing { get; set; }

	public MysteryCaseRecord? ActiveMystery { get; set; }

	public List<HearingCaseRecord> History { get; set; } = new List<HearingCaseRecord>();

	public int PendingServiceDays { get; set; }

	public int TotalAcquittals { get; set; }

	public int TotalConvictions { get; set; }

	public int TotalMysteriesSolved { get; set; }

	public int LastNewspaperDay { get; set; }

	public string UnreadFrontPageId { get; set; } = "";
}

/// <summary>轻量裁判通道（Temperature 0.0）解析后的单轮裁定结果。</summary>
public sealed record CourtJudgeEvaluation(
	int JudgeDelta,
	bool ContradictionTriggered,
	string LieExcerpt,
	int DefenseDamage,
	string VerdictNote,
	bool UsedFallback);

/// <summary>扮演通道返回的目击者/嫌疑人台词与陪审员情绪。</summary>
public sealed record CourtRoleplayReply(
	string WitnessLine,
	string JuryMood,
	bool UsedFallback);

/// <summary>物理分阶段过滤后的扮演上下文（Stage 0/1 绝不携带真凶与未揭晓秘密）。</summary>
public sealed record RedactedRoleplayContext(
	string CaseId,
	int HearingStage,
	string SuspectNpc,
	string VictimNpc,
	string IncidentSummary,
	string CrimeTimeWindow,
	string CrimeLocation,
	string TrueCulprit,
	string KeyContradictionNote,
	string SuspectAlibiClaim,
	string SuspectHarmlessSecret,
	IReadOnlyList<string> CollectedExhibitSummaries);

/// <summary>模式 B 公开指认真凶的确定性裁定结果。</summary>
public sealed record AccusationEvaluation(
	bool IsCorrectCulprit,
	bool KeyExhibitCorroborated,
	int VerdictScore,
	VerdictTier Verdict,
	NewspaperSealKind Seal,
	string Headline,
	string Summary);
