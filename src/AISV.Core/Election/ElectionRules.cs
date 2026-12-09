using System;
using System.Collections.Generic;
using System.Linq;

namespace AISV.Core.Election;

/// <summary>镇长竞选与市政议会的全部确定性规则：双季排期、候选人解锁、固定利益画像、40/40/20 算票与抗议触发。</summary>
public static class ElectionRules
{
	public const int TargetDebateDay = 14;
	public const int DefaultTermDays = 56;
	public const int BrokenPromiseProtestThreshold = 2;

	private static readonly int[] CandidateDebateDays = { 14, 15, 13, 16, 12 };

	private static readonly string[] DefaultProtestPool = { "Pam", "Linus", "Penny", "Shane", "George", "Harvey", "Robin" };

	private static readonly IReadOnlyDictionary<string, CivicVector> FixedInterestMap =
		new Dictionary<string, CivicVector>(StringComparer.OrdinalIgnoreCase)
		{
			// 医疗派
			["Harvey"] = new CivicVector(0.95f, 0.15f, 0.10f, 0.35f),
			["Maru"] = new CivicVector(0.75f, 0.55f, 0.10f, 0.25f),

			// 基建派
			["Robin"] = new CivicVector(0.15f, 0.95f, 0.25f, 0.20f),
			["Demetrius"] = new CivicVector(0.30f, 0.85f, 0.15f, 0.20f),
			["Willy"] = new CivicVector(0.15f, 0.78f, 0.35f, 0.30f),
			["Clint"] = new CivicVector(0.15f, 0.80f, 0.45f, 0.15f),
			["Sebastian"] = new CivicVector(0.15f, 0.72f, 0.15f, 0.35f),

			// 商贸派
			["Pierre"] = new CivicVector(0.10f, 0.25f, 0.95f, 0.10f),
			["Morris"] = new CivicVector(0.05f, 0.35f, 0.98f, 0.05f),
			["Gus"] = new CivicVector(0.20f, 0.30f, 0.82f, 0.40f),
			["Haley"] = new CivicVector(0.15f, 0.30f, 0.78f, 0.25f),
			["Caroline"] = new CivicVector(0.30f, 0.25f, 0.68f, 0.35f),
			["Sandy"] = new CivicVector(0.15f, 0.30f, 0.85f, 0.20f),
			["Lewis"] = new CivicVector(0.25f, 0.50f, 0.62f, 0.30f),

			// 民生派
			["Pam"] = new CivicVector(0.30f, 0.35f, 0.10f, 0.90f),
			["Linus"] = new CivicVector(0.25f, 0.10f, 0.05f, 0.95f),
			["Penny"] = new CivicVector(0.35f, 0.25f, 0.10f, 0.92f),
			["Shane"] = new CivicVector(0.40f, 0.15f, 0.15f, 0.85f),
			["Vincent"] = new CivicVector(0.25f, 0.20f, 0.15f, 0.80f),
			["Jas"] = new CivicVector(0.25f, 0.20f, 0.15f, 0.80f),
			["Leo"] = new CivicVector(0.25f, 0.20f, 0.10f, 0.85f),

			// 其他原版村民均衡侧重
			["George"] = new CivicVector(0.65f, 0.40f, 0.15f, 0.55f),
			["Evelyn"] = new CivicVector(0.55f, 0.35f, 0.20f, 0.65f),
			["Alex"] = new CivicVector(0.25f, 0.55f, 0.40f, 0.40f),
			["Elliott"] = new CivicVector(0.20f, 0.45f, 0.35f, 0.50f),
			["Leah"] = new CivicVector(0.25f, 0.40f, 0.35f, 0.55f),
			["Emily"] = new CivicVector(0.30f, 0.30f, 0.45f, 0.60f),
			["Abigail"] = new CivicVector(0.25f, 0.45f, 0.40f, 0.45f),
			["Sam"] = new CivicVector(0.20f, 0.50f, 0.45f, 0.45f),
			["Jodi"] = new CivicVector(0.45f, 0.30f, 0.45f, 0.55f),
			["Kent"] = new CivicVector(0.55f, 0.45f, 0.20f, 0.50f),
			["Marnie"] = new CivicVector(0.30f, 0.40f, 0.55f, 0.50f),
			["Wizard"] = new CivicVector(0.35f, 0.50f, 0.15f, 0.40f),
			["Krobus"] = new CivicVector(0.25f, 0.45f, 0.40f, 0.55f),
			["Dwarf"] = new CivicVector(0.20f, 0.50f, 0.60f, 0.25f),
			["Gunther"] = new CivicVector(0.20f, 0.60f, 0.45f, 0.35f)
		};

	public static readonly IReadOnlyList<TownBuffSpec> TownBuffCatalog = new[]
	{
		new TownBuffSpec(
			TownBuffKind.SeedTaxWaiver,
			"免种子税与农资补贴",
			"本季购入种子享镇政税费减免，减轻春耕夏种成本。",
			CivicAxis.Commerce),
		new TownBuffSpec(
			TownBuffKind.PavedLampsSpeed,
			"镇道整修与夜间路灯",
			"铺装镇道行走提速，夜幕降临后自动亮起暖黄路灯。",
			CivicAxis.Infra),
		new TownBuffSpec(
			TownBuffKind.CivicMedicalAid,
			"社区医保与贫困账本资助",
			"农夫晕倒诊疗费用减免，并为镇上困难居民账本提供补贴。",
			CivicAxis.Medical)
	};

	public static readonly IReadOnlyList<CouncilPolicySpec> CouncilPolicyCatalog = new[]
	{
		new CouncilPolicySpec(
			CouncilPolicyKind.PavedRoadsLamps,
			"镇道翻新与暖黄路灯",
			"一次性修缮小镇主路并加装夜间暖黄路灯与花坛。",
			CostGold: 50_000,
			SeasonalUpkeep: 0,
			CivicAxis.Infra,
			new[] { "Robin", "George", "Evelyn", "Demetrius" }),
		new CouncilPolicySpec(
			CouncilPolicyKind.FreeBus,
			"镇政免费巴士",
			"由镇财政全额承担沙漠巴士车费，每季续费维护。",
			CostGold: 30_000,
			SeasonalUpkeep: 30_000,
			CivicAxis.Infra,
			new[] { "Pam", "Sandy", "Emily", "Penny" }),
		new CouncilPolicySpec(
			CouncilPolicyKind.HarveyMedical,
			"哈维社区全民医保",
			"补贴诊所诊疗耗材与急救出诊，减轻晕倒及住院开支。",
			CostGold: 40_000,
			SeasonalUpkeep: 40_000,
			CivicAxis.Medical,
			new[] { "Harvey", "Maru", "George", "Kent" }),
		new CouncilPolicySpec(
			CouncilPolicyKind.PovertyStipend,
			"低保账本生活资助",
			"向镇上收入微薄或手头紧的居民发放专项生活津贴。",
			CostGold: 80_000,
			SeasonalUpkeep: 0,
			CivicAxis.Welfare,
			new[] { "Linus", "Pam", "Penny", "Shane" }),
		new CouncilPolicySpec(
			CouncilPolicyKind.TradeTaxAdjust,
			"商贸税率平衡法案",
			"零预算调整皮埃尔杂货店与合作小摊商税率，平抑物价。",
			CostGold: 0,
			SeasonalUpkeep: 0,
			CivicAxis.Commerce,
			new[] { "Pierre", "Gus", "Morris", "Willy" }),
		new CouncilPolicySpec(
			CouncilPolicyKind.NewCivicFestival,
			"创办小镇公民日庆典",
			"筹办全新镇广场公民集市与演出，提振邻里凝聚力。",
			CostGold: 60_000,
			SeasonalUpkeep: 0,
			CivicAxis.Welfare,
			new[] { "Lewis", "Haley", "Sam", "Abigail" })
	};

	/// <summary>解析双季选举日（夏 14 / 冬 14，即 seasonIndex % 2 == 1），遇节日顺延 +1 或回退 -1。</summary>
	public static int ResolveDebateDay(int seasonIndex, Func<int, bool>? isFestivalDay = null)
	{
		if (seasonIndex < 0 || seasonIndex % 2 != 1)
		{
			return -1;
		}
		if (isFestivalDay == null)
		{
			return TargetDebateDay;
		}
		foreach (int candidateDay in CandidateDebateDays)
		{
			if (!isFestivalDay(candidateDay))
			{
				return candidateDay;
			}
		}
		for (int day = 1; day <= 28; day++)
		{
			if (!isFestivalDay(day))
			{
				return day;
			}
		}
		return -1;
	}

	/// <summary>评估指定季节与日期的竞选排期（支持自定义节日判定回调）。</summary>
	public static ElectionSchedulePlan EvaluateDebateSchedule(
		int seasonIndex,
		int dayOfMonth,
		Func<int, bool>? isFestivalDay = null,
		bool votedThisSeason = false,
		ElectionMode mode = ElectionMode.LightDebate)
	{
		if (seasonIndex < 0 || seasonIndex % 2 != 1)
		{
			return new ElectionSchedulePlan(false, -1, false, false, "off_season");
		}
		if (dayOfMonth < 1 || dayOfMonth > 28)
		{
			return new ElectionSchedulePlan(false, -1, false, false, "invalid_day");
		}
		int scheduledDay = ResolveDebateDay(seasonIndex, isFestivalDay);
		if (scheduledDay < 1)
		{
			return new ElectionSchedulePlan(false, -1, false, false, "no_available_day");
		}
		bool shifted = scheduledDay != TargetDebateDay;
		if (votedThisSeason)
		{
			return new ElectionSchedulePlan(false, scheduledDay, shifted, false, "already_voted");
		}
		bool isDebateDay = dayOfMonth == scheduledDay;
		bool campaignStart = mode == ElectionMode.DeepCouncil && dayOfMonth >= 1 && dayOfMonth < scheduledDay;
		string reason = isDebateDay
			? (shifted ? "debate_day_shifted" : "debate_day")
			: (shifted && dayOfMonth == TargetDebateDay ? "festival_shifted" : "not_debate_day");
		return new ElectionSchedulePlan(isDebateDay, scheduledDay, shifted, campaignStart, reason);
	}

	/// <summary>仅已知当天是否为节日时的便捷排期判定（若第 14 天遇节日则顺延至第 15 天）。</summary>
	public static ElectionSchedulePlan EvaluateDebateSchedule(
		int seasonIndex,
		int dayOfMonth,
		bool isTodayFestival,
		bool votedThisSeason = false,
		ElectionMode mode = ElectionMode.LightDebate)
	{
		return EvaluateDebateSchedule(
			seasonIndex,
			dayOfMonth,
			day => day == dayOfMonth && isTodayFestival,
			votedThisSeason,
			mode);
	}

	/// <summary>生成本届候选人名单并按确定性门槛标记解锁状态。</summary>
	public static List<ElectionCandidate> BuildCandidates(CandidateUnlockContext? context = null)
	{
		CandidateUnlockContext ctx = context ?? new CandidateUnlockContext();
		string playerName = string.IsNullOrWhiteSpace(ctx.PlayerName) ? "Farmer" : ctx.PlayerName.Trim();
		bool pierreUnlocked = ctx.PierreHearts >= 4 || ctx.MartSuccess;
		bool robinUnlocked = ctx.RobinHearts >= 4 || ctx.FarmBuildingsCount >= 3;
		bool morrisUnlocked = ctx.JojaPath || ctx.MartRevenue >= 10_000 || ctx.MorrisHearts >= 4;

		return new List<ElectionCandidate>
		{
			new ElectionCandidate
			{
				Id = "Lewis",
				DisplayName = "Lewis",
				PlatformSummary = "维持传统秩序、稳步兼顾商业与镇道维护。",
				PlatformVector = new CivicVector(0.30f, 0.55f, 0.60f, 0.35f),
				IsPlayer = false,
				Unlocked = true
			},
			new ElectionCandidate
			{
				Id = "Player",
				DisplayName = playerName,
				PlatformSummary = "倾听邻里真实诉求，用农场实绩带动小镇更新。",
				PlatformVector = new CivicVector(0.50f, 0.50f, 0.50f, 0.50f),
				IsPlayer = true,
				Unlocked = ctx.PlayerRegistered
			},
			new ElectionCandidate
			{
				Id = "Pierre",
				DisplayName = "Pierre",
				PlatformSummary = "扶持本地集市与农产商贸，降低杂货流通税负。",
				PlatformVector = new CivicVector(0.15f, 0.30f, 0.95f, 0.15f),
				IsPlayer = false,
				Unlocked = pierreUnlocked
			},
			new ElectionCandidate
			{
				Id = "Robin",
				DisplayName = "Robin",
				PlatformSummary = "翻修镇道、加装夜间路灯与公共木作设施。",
				PlatformVector = new CivicVector(0.20f, 0.95f, 0.25f, 0.25f),
				IsPlayer = false,
				Unlocked = robinUnlocked
			},
			new ElectionCandidate
			{
				Id = "Morris",
				DisplayName = "Morris",
				PlatformSummary = "推动商业效率与超市供应链扩张，重整市场秩序。",
				PlatformVector = new CivicVector(0.10f, 0.40f, 0.98f, 0.05f),
				IsPlayer = false,
				Unlocked = morrisUnlocked
			}
		};
	}

	/// <summary>返回所有已解锁的参选人。</summary>
	public static List<ElectionCandidate> EligibleCandidates(IEnumerable<ElectionCandidate>? candidates)
		=> (candidates ?? Array.Empty<ElectionCandidate>())
			.Where(c => c != null && c.Unlocked && !string.IsNullOrWhiteSpace(c.Id))
			.ToList();

	/// <summary>查询村民固定利益权重向量；未知/模组 NPC 按名称稳定哈希生成均衡向量。</summary>
	public static CivicVector InterestVectorFor(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return new CivicVector(0.45f, 0.45f, 0.45f, 0.45f);
		}
		string key = npcName.Trim();
		if (FixedInterestMap.TryGetValue(key, out CivicVector? known))
		{
			return known;
		}

		// FNV-1a 确定性哈希（避免 .NET 运行期随机 String.GetHashCode）
		uint hash = 2166136261u;
		foreach (char ch in key.ToLowerInvariant())
		{
			hash ^= ch;
			hash *= 16777619u;
		}
		float Bucket(int shift) => 0.25f + (((hash >> shift) & 0xFFu) / 255f) * 0.45f;
		return new CivicVector(Bucket(0), Bucket(8), Bucket(16), Bucket(24));
	}

	/// <summary>确定性 40 / 40 / 20 算票公式：好感(0..40) + 利益匹配与钳位LLM立场(0..40) + 声誉失信(0..20)。</summary>
	public static BallotVoteEntry ComputeVoterScore(
		string voterNpc,
		ElectionCandidate candidate,
		float affinityHearts,
		int llmStanceScore,
		float reputation01,
		float rumorDelta = 0f,
		int brokenPromiseCount = 0)
	{
		ArgumentNullException.ThrowIfNull(candidate);
		string safeVoterNpc = string.IsNullOrWhiteSpace(voterNpc) ? "" : voterNpc.Trim();

		float safeHearts = float.IsFinite(affinityHearts) ? Math.Clamp(affinityHearts, 0f, 10f) : 0f;
		float friendshipPart = (safeHearts / 10f) * 40f;

		CivicVector voterVec = InterestVectorFor(safeVoterNpc);
		CivicVector platformVec = (candidate.PlatformVector ?? new CivicVector(0.5f, 0.5f, 0.5f, 0.5f)).Clamped();
		float vectorMatch = voterVec.CosineSimilarity(platformVec);
		int clampedLlm = Math.Clamp(llmStanceScore, -10, 10);
		float stanceSubScore = (clampedLlm + 10) * 0.5f; // 0..10
		float interestPart = Math.Clamp(vectorMatch * 30f + stanceSubScore, 0f, 40f);

		float safeRep = float.IsFinite(reputation01) ? Math.Clamp(reputation01, 0f, 1f) : 0.5f;
		float safeRumor = float.IsFinite(rumorDelta) ? Math.Clamp(rumorDelta, -10f, 10f) : 0f;
		float brokenPenalty = Math.Max(0, brokenPromiseCount) * 4f;
		float reputationPart = Math.Clamp(safeRep * 20f + safeRumor - brokenPenalty, 0f, 20f);

		float total = friendshipPart + interestPart + reputationPart;
		return new BallotVoteEntry
		{
			VoterNpc = safeVoterNpc,
			CandidateId = candidate.Id ?? "",
			FriendshipPart = MathF.Round(friendshipPart, 3),
			InterestPart = MathF.Round(interestPart, 3),
			ReputationPart = MathF.Round(reputationPart, 3),
			TotalScore = MathF.Round(total, 3),
			IconVariant = (int)voterVec.DominantAxis()
		};
	}

	/// <summary>结算全镇选票，确定唯一胜选者，并生成“最后 3 票悬念”黑板开票序列。</summary>
	public static ElectionTallyResult TallyElection(
		IEnumerable<ElectionCandidate> candidates,
		IEnumerable<VoterBallotInput> voters)
	{
		List<ElectionCandidate> eligible = EligibleCandidates(candidates)
			.OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
			.ToList();
		ElectionTallyResult result = new ElectionTallyResult();
		if (eligible.Count == 0)
		{
			return result;
		}

		foreach (ElectionCandidate c in eligible)
		{
			result.CountsByCandidate[c.Id] = 0;
		}

		List<VoterBallotInput> sortedVoters = (voters ?? Array.Empty<VoterBallotInput>())
			.Where(v => v != null && !string.IsNullOrWhiteSpace(v.VoterNpc))
			.Select(v => v with { VoterNpc = v.VoterNpc.Trim() })
			.GroupBy(v => v.VoterNpc, StringComparer.OrdinalIgnoreCase)
			.Select(g => g
				.OrderBy(v => VoterCanonicalKey(v, eligible), StringComparer.Ordinal)
				.ThenBy(v => v.VoterNpc, StringComparer.Ordinal)
				.First())
			.OrderBy(v => v.VoterNpc, StringComparer.OrdinalIgnoreCase)
			.ToList();

		List<BallotVoteEntry> rawVotes = new List<BallotVoteEntry>(sortedVoters.Count);
		Dictionary<string, float> totalScoreSums = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
		foreach (ElectionCandidate c in eligible)
		{
			totalScoreSums[c.Id] = 0f;
		}

		foreach (VoterBallotInput voter in sortedVoters)
		{
			BallotVoteEntry? bestVote = null;
			foreach (ElectionCandidate c in eligible)
			{
				float hearts = LookupOrDefault(voter.CandidateAffinityHearts, c.Id, 0f);
				int stance = LookupOrDefault(voter.CandidateStanceScores, c.Id, 0);
				float rep = LookupOrDefault(voter.CandidateReputation01, c.Id, 0.5f);
				float rumor = voter.CandidateRumorDelta != null ? LookupOrDefault(voter.CandidateRumorDelta, c.Id, 0f) : 0f;
				BallotVoteEntry entry = ComputeVoterScore(voter.VoterNpc, c, hearts, stance, rep, rumor, voter.BrokenPromiseCount);
				if (bestVote == null || CompareBallotPreference(entry, bestVote) > 0)
				{
					bestVote = entry;
				}
			}

			if (bestVote != null)
			{
				rawVotes.Add(bestVote);
				result.CountsByCandidate[bestVote.CandidateId] = result.CountsByCandidate.GetValueOrDefault(bestVote.CandidateId) + 1;
				totalScoreSums[bestVote.CandidateId] = totalScoreSums.GetValueOrDefault(bestVote.CandidateId) + bestVote.TotalScore;
			}
		}

		List<ElectionCandidate> ranked = eligible
			.OrderByDescending(c => result.CountsByCandidate.GetValueOrDefault(c.Id))
			.ThenByDescending(c => totalScoreSums.GetValueOrDefault(c.Id))
			.ThenByDescending(c => c.StanceScoreSum)
			.ThenBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
			.ToList();

		result.WinnerId = ranked[0].Id;
		int winnerVotes = result.CountsByCandidate.GetValueOrDefault(result.WinnerId);
		int runnerUpVotes = ranked.Count > 1 ? result.CountsByCandidate.GetValueOrDefault(ranked[1].Id) : 0;
		result.Margin = winnerVotes - runnerUpVotes;

		(List<BallotVoteEntry> ordered, bool suspense) = BuildSuspenseOrder(rawVotes, ranked);
		result.OrderedVotes = ordered;
		result.UsedSuspenseLastThree = suspense;
		return result;
	}

	private static (List<BallotVoteEntry> Ordered, bool UsedSuspense) BuildSuspenseOrder(
		List<BallotVoteEntry> votes,
		List<ElectionCandidate> ranked)
	{
		if (votes.Count < 3)
		{
			return (new List<BallotVoteEntry>(votes), false);
		}

		string winnerId = ranked[0].Id;
		string? runnerUpId = ranked.Count > 1 ? ranked[1].Id : null;
		int clincherIdx = votes.FindLastIndex(v => string.Equals(v.CandidateId, winnerId, StringComparison.OrdinalIgnoreCase));
		if (clincherIdx < 0)
		{
			return (new List<BallotVoteEntry>(votes), false);
		}

		List<BallotVoteEntry> remaining = new List<BallotVoteEntry>(votes);
		BallotVoteEntry clincher = remaining[clincherIdx];
		remaining.RemoveAt(clincherIdx);

		List<BallotVoteEntry> closingTwo = new List<BallotVoteEntry>(2);
		if (!string.IsNullOrEmpty(runnerUpId))
		{
			int runnerIdx = remaining.FindLastIndex(v => string.Equals(v.CandidateId, runnerUpId, StringComparison.OrdinalIgnoreCase));
			if (runnerIdx >= 0)
			{
				closingTwo.Add(remaining[runnerIdx]);
				remaining.RemoveAt(runnerIdx);
			}
		}
		while (closingTwo.Count < 2 && remaining.Count > 0)
		{
			int pickIdx = remaining.Count - 1;
			closingTwo.Insert(0, remaining[pickIdx]);
			remaining.RemoveAt(pickIdx);
		}

		List<BallotVoteEntry> ordered = new List<BallotVoteEntry>(votes.Count);
		ordered.AddRange(remaining);
		ordered.AddRange(closingTwo);
		ordered.Add(clincher);
		return (ordered, true);
	}

	/// <summary>返回轻快模式胜出后可选的 3 项镇政 Buff。</summary>
	public static IReadOnlyList<TownBuffSpec> GetTownBuffChoices() => TownBuffCatalog;

	/// <summary>选定 3 选 1 镇政 Buff 并开启执政任期。</summary>
	public static bool ApplyBuffSelection(
		ElectionPersistedBook book,
		TownBuffKind buff,
		int currentTotalDay,
		int termDays = DefaultTermDays)
	{
		if (book == null || buff == TownBuffKind.None || !TownBuffCatalog.Any(b => b.Kind == buff))
		{
			return false;
		}
		book.ActiveBuff = buff;
		book.MayorTermEndDay = currentTotalDay + Math.Max(1, termDays);
		book.Phase = ElectionPhase.InOffice;
		return true;
	}

	/// <summary>查询深度市政议会法案规格。</summary>
	public static CouncilPolicySpec GetPolicySpec(CouncilPolicyKind kind)
		=> CouncilPolicyCatalog.First(p => p.Kind == kind);

	/// <summary>周日（dayOfWeek == 0）可召开市政议会表决法案。</summary>
	public static bool IsCouncilVoteDay(int dayOfWeek) => dayOfWeek == 0;

	/// <summary>按当月日期（1..28）判断是否为星露谷周日（7、14、21、28）。</summary>
	public static bool IsCouncilVoteDayOfMonth(int dayOfMonth)
		=> dayOfMonth >= 1 && dayOfMonth <= 28 && dayOfMonth % 7 == 0;

	/// <summary>确保账本内的 6 条议会法案状态条目完整初始化。</summary>
	public static void EnsurePolicyCatalog(ElectionPersistedBook book)
	{
		if (book == null)
		{
			return;
		}
		book.Policies ??= new List<CouncilPolicyState>();
		foreach (CouncilPolicySpec spec in CouncilPolicyCatalog)
		{
			CouncilPolicyState? existing = book.Policies.FirstOrDefault(p => p != null && p.Kind == spec.Kind);
			if (existing == null)
			{
				book.Policies.Add(new CouncilPolicyState
				{
					Kind = spec.Kind,
					IsEnacted = false,
					CostGold = spec.CostGold,
					SeasonalUpkeep = spec.SeasonalUpkeep,
					PromisesKept = false,
					LastEnactedDay = -1
				});
			}
			else
			{
				existing.CostGold = spec.CostGold;
				existing.SeasonalUpkeep = spec.SeasonalUpkeep;
			}
		}
	}

	/// <summary>周日议会表决并扣除一次性或首季金币开销。</summary>
	public static bool TryEnactPolicy(
		ElectionPersistedBook book,
		CouncilPolicyKind kind,
		int availableGold,
		int currentTotalDay,
		out int remainingGold,
		out string reason)
	{
		remainingGold = availableGold;
		if (book == null)
		{
			reason = "missing_book";
			return false;
		}
		CouncilPolicySpec? spec = CouncilPolicyCatalog.FirstOrDefault(p => p.Kind == kind);
		if (spec == null)
		{
			reason = "invalid_policy";
			return false;
		}
		EnsurePolicyCatalog(book);
		CouncilPolicyState? state = book.Policies.FirstOrDefault(p => p != null && p.Kind == kind);
		if (state == null)
		{
			reason = "invalid_policy";
			return false;
		}
		if (state.IsEnacted)
		{
			reason = "already_enacted";
			return false;
		}
		if (availableGold < spec.CostGold)
		{
			reason = "insufficient_gold";
			return false;
		}
		remainingGold = availableGold - spec.CostGold;
		state.IsEnacted = true;
		state.CostGold = spec.CostGold;
		state.SeasonalUpkeep = spec.SeasonalUpkeep;
		state.PromisesKept = true;
		state.LastEnactedDay = currentTotalDay;
		reason = "enacted";
		return true;
	}

	/// <summary>记录一次竞选承诺未兑现并评估是否触发抗议。</summary>
	public static bool RecordBrokenPromise(
		ElectionPersistedBook book,
		IEnumerable<string>? affectedNpcs = null)
	{
		if (book == null)
		{
			return false;
		}
		book.BrokenPromiseCount++;
		return EvaluateProtests(book, repealedDueToDebt: false, affectedNpcs);
	}

	/// <summary>换季扣缴持续性市政法案维护费；若资金不足则废止法案、记为失信并触发酒馆/广场抗议。</summary>
	public static void ProcessSeasonalUpkeep(
		ElectionPersistedBook book,
		int availableGold,
		out int remainingGold,
		out int totalSpent,
		out List<CouncilPolicyKind> repealedPolicies)
	{
		remainingGold = availableGold;
		totalSpent = 0;
		repealedPolicies = new List<CouncilPolicyKind>();
		if (book == null)
		{
			return;
		}
		EnsurePolicyCatalog(book);
		List<string> affected = new List<string>();
		foreach (CouncilPolicyState state in book.Policies)
		{
			if (!state.IsEnacted || state.SeasonalUpkeep <= 0)
			{
				continue;
			}
			if (remainingGold >= state.SeasonalUpkeep)
			{
				remainingGold -= state.SeasonalUpkeep;
				totalSpent += state.SeasonalUpkeep;
				state.PromisesKept = true;
			}
			else
			{
				state.IsEnacted = false;
				state.PromisesKept = false;
				book.BrokenPromiseCount++;
				repealedPolicies.Add(state.Kind);
				CouncilPolicySpec? spec = CouncilPolicyCatalog.FirstOrDefault(p => p.Kind == state.Kind);
				if (spec != null)
				{
					affected.AddRange(spec.Beneficiaries);
				}
			}
		}

		if (repealedPolicies.Count > 0)
		{
			EvaluateProtests(book, repealedDueToDebt: true, affected);
		}
	}

	/// <summary>评估抗议触发条件：失信次数 &gt;= 2 或因欠费废止政策时激活抗议，并挑选 2..4 名受影响村民。</summary>
	public static bool EvaluateProtests(
		ElectionPersistedBook book,
		bool repealedDueToDebt = false,
		IEnumerable<string>? affectedNpcs = null)
	{
		if (book == null)
		{
			return false;
		}
		bool shouldProtest = book.BrokenPromiseCount >= BrokenPromiseProtestThreshold || repealedDueToDebt;
		if (!shouldProtest)
		{
			return book.ProtestActive;
		}
		book.ProtestActive = true;
		List<string> selected = new List<string>();
		void AddUnique(string? npc)
		{
			if (string.IsNullOrWhiteSpace(npc) || selected.Count >= 4)
			{
				return;
			}
			string trimmed = npc.Trim();
			if (!selected.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
			{
				selected.Add(trimmed);
			}
		}

		if (affectedNpcs != null)
		{
			foreach (string npc in affectedNpcs)
			{
				AddUnique(npc);
			}
		}
		foreach (CouncilPolicyState policy in (book.Policies ?? Enumerable.Empty<CouncilPolicyState>())
			.Where(p => p != null && !p.PromisesKept && p.LastEnactedDay >= 0))
		{
			CouncilPolicySpec? policySpec = CouncilPolicyCatalog.FirstOrDefault(p => p.Kind == policy.Kind);
			if (policySpec == null)
			{
				continue;
			}
			foreach (string beneficiary in policySpec.Beneficiaries)
			{
				AddUnique(beneficiary);
			}
		}
		foreach (string fallback in DefaultProtestPool)
		{
			if (selected.Count >= 3)
			{
				break;
			}
			AddUnique(fallback);
		}
		book.ProtestingNpcs = selected;
		return true;
	}

	private static int CompareBallotPreference(BallotVoteEntry a, BallotVoteEntry b)
	{
		int c = a.TotalScore.CompareTo(b.TotalScore);
		if (c != 0)
		{
			return c;
		}
		c = a.FriendshipPart.CompareTo(b.FriendshipPart);
		if (c != 0)
		{
			return c;
		}
		c = a.InterestPart.CompareTo(b.InterestPart);
		if (c != 0)
		{
			return c;
		}
		return StringComparer.OrdinalIgnoreCase.Compare(b.CandidateId, a.CandidateId);
	}

	private static T LookupOrDefault<T>(IReadOnlyDictionary<string, T>? map, string key, T fallback)
	{
		if (map != null && map.TryGetValue(key, out T? value))
		{
			return value;
		}
		return fallback;
	}

	private static string VoterCanonicalKey(VoterBallotInput voter, IReadOnlyList<ElectionCandidate> eligible)
	{
		System.Text.StringBuilder sb = new System.Text.StringBuilder();
		sb.Append(voter.VoterNpc).Append('|').Append(voter.BrokenPromiseCount);
		foreach (ElectionCandidate c in eligible)
		{
			float hearts = LookupOrDefault(voter.CandidateAffinityHearts, c.Id, 0f);
			int stance = LookupOrDefault(voter.CandidateStanceScores, c.Id, 0);
			float rep = LookupOrDefault(voter.CandidateReputation01, c.Id, 0.5f);
			float rumor = voter.CandidateRumorDelta != null ? LookupOrDefault(voter.CandidateRumorDelta, c.Id, 0f) : 0f;
			sb.Append('|').Append(c.Id)
				.Append(':').Append(hearts.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
				.Append(',').Append(stance.ToString(System.Globalization.CultureInfo.InvariantCulture))
				.Append(',').Append(rep.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
				.Append(',').Append(rumor.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
		}
		return sb.ToString();
	}
}
