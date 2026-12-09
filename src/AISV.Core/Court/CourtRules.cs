using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AISV.Core.Court;

/// <summary>社区法庭听证会与每季动态悬案的确定性规则：裁定算分、4 档判决、悬案生成、心理防线推进与头版归档。</summary>
public static class CourtRules
{
	public const int MinJudgeDelta = -15;
	public const int MaxJudgeDelta = 15;
	public const int MaxDefenseHp = 100;
	public const int MaxRounds = 3;

	public const int AcquittedThreshold = 72;
	public const int CommunityServiceThreshold = 48;
	public const int UpheldThreshold = 22;

	private static readonly string[] DefaultNpcPool =
	{
		"Pierre", "Lewis", "Clint", "Gus", "Robin", "Demetrius",
		"Harvey", "Willy", "Marnie", "Emily", "Shane", "Haley", "Sam", "Abigail"
	};

	private static readonly MysteryScenarioTemplate[] MysteryTemplates =
	{
		new(
			"community_ledger",
			"社区账本墨迹疑案",
			"社区中心公告栏旁的镇务账本被人泼上黑墨，两页集市补贴记录被撕走。",
			"20:40 - 21:20",
			"CommunityCenter",
			new[] { "TownSquare", "Saloon", "SeedShop", "Blacksmith", "Museum" },
			"沾着紫莓墨水的袖口布条",
			"在现场桌角夹住的袖口纤维，时间线直指真凶声称外出的时段。",
			"褪色账页边角",
			"撕口处留有急促折痕，说明翻找者知道补贴栏的精确页码。",
			"雨夜泥鞋印拓片",
			"鞋底纹路偏向镇东侧石板路方向。",
			"半枚遗落的黄铜袖扣",
			"背面刻有微小的星露谷旧年号印记。",
			"社区中心门栓刮痕",
			"门锁并未撬坏，作案者是从室内顺手关门离开的。"
		),
		new(
			"prize_melon",
			"展览甜瓜失踪案",
			"准备送往镇广场展台的精选特大甜瓜在夜里不翼而飞，货箱只剩一地稻草。",
			"21:15 - 22:00",
			"SeedShop",
			new[] { "TownSquare", "SeedShop", "Saloon", "Hospital", "FishShop" },
			"贴着货箱编号的冷库收据",
			"收据时间戳正好落在嫌疑人声称早已回家熄灯的时段。",
			"带泥的麻绳断头",
			"绳结打法是搬运重箱常用的双套结。",
			"掉落的糖霜纸袋",
			"纸袋边沾着几粒甜瓜藤蔓的细绒毛。",
			"货仓后窗木屑",
			"窗栓从内侧被拨开后又匆忙合上。",
			"门口台阶上的果蒂碎屑",
			"有人抱着大瓜走得太急，在门坎磕掉了一小块瓜蒂。"
		),
		new(
			"clock_spring",
			"广场钟楼发条失窃案",
			"镇广场老钟的黄铜主发条被人拆走，整座小镇的报时钟停在整点前五分。",
			"13:20 - 14:05",
			"TownSquare",
			new[] { "Blacksmith", "TownSquare", "Museum", "CommunityCenter", "ScienceHouse" },
			"沾有钟表机油的借据存根",
			"存根记录的取件时间与嫌疑人的午后不在场证明直接冲突。",
			"断齿小螺丝两颗",
			"拧卸时滑丝的黄铜螺丝，说明动手者用的是普通扁口钳。",
			"钟楼梯角的灰尘掌印",
			"掌印高度显示对方踮脚够过检修口。",
			"包着绒布的油纸",
			"原本用来裹住精密零件防止磕碰。",
			"广场长椅下的齿轮油渍",
			"滴落轨迹一路延伸到北侧小巷。"
		),
		new(
			"mineral_specimen",
			"博物馆罕见矿石调包案",
			"展柜里的虹彩晶簇样本被人悄悄换成了涂漆鹅卵石，展柜玻璃毫发无损。",
			"16:10 - 16:50",
			"Museum",
			new[] { "Museum", "Blacksmith", "MineCart", "Saloon", "SeedShop" },
			"未干的矿物颜料刷毛",
			"颜料色号与登记借用时间揭穿了嫌疑人关于未曾靠近展厅的说法。",
			"仿制鹅卵石底座胶印",
			"普通木工胶尚未凝固，显然是临时赶工调包。",
			"展柜钥匙借阅登记空白",
			"当天下午有一段约半小时的登记空窗。",
			"遗落的放大镜布套",
			"布套边缘沾有细碎的石英粉尘。",
			"后门台阶的碎石末",
			"踩碎的白色矿粉一路通往桥头。"
		),
		new(
			"missing_signature_hat",
			"招牌帽饰失窃案",
			"舞会前夜，珍藏在衣帽架上的招牌帽饰不翼而飞，帽盒里只剩一根松落的丝带。",
			"19:30 - 20:15",
			"Saloon",
			new[] { "Saloon", "Town", "HaleyHouse", "SeedShop" },
			"沾着帽檐亮粉的吧台寄物牌",
			"寄物牌上的领取时间恰好戳穿了真凶声称当晚足不出户的不在场证明。",
			"勾在灌木枝上的帽饰丝带",
			"丝带断口整齐，沾有广场石板路边的新鲜花瓣碎屑。",
			"试衣镜旁的定型发卡",
			"发卡背面留有仓促翻找帽盒时蹭上的浅色粉尘。",
			"杂货店柜台边的帽盒盖印",
			"油纸包装绳刚拆开不久，说明对方临时找过替换包装。",
			"星落餐吧后门的细绒帽毛",
			"门槛缝隙里卡着几根与失窃帽饰同色系的细绒毛，指向门外小道。"
		),
		new(
			"swapped_festival_costume",
			"节庆压轴礼服掉包案",
			"艾米丽寄放待穿的沙漠节与舞会压轴礼服被人悄悄换成了普通工装，防尘袋拉链被反向扣死。",
			"18:10 - 18:55",
			"HaleyHouse",
			new[] { "HaleyHouse", "Saloon", "Town", "ArchaeologyHouse" },
			"缝在工装内衬的干洗取衣单",
			"取衣单登记的签收时段与真凶宣称正在外地散步的说法直接冲突。",
			"礼服裙摆遗落的珠片线头",
			"扯断的彩色丝线与艾米丽缝纫机常用的线轴色号完全一致。",
			"酒馆储藏间外的布袋折痕",
			"沉重衣袋拖拽留下的灰痕一路延伸到侧门台阶。",
			"广场木椅下的银色别针",
			"原本用来固定礼服披肩的别针在匆忙转移时掉落在地。",
			"博物馆窗台边的熨烫棉布",
			"棉布上还残留着淡淡的薰衣草防蛀香氛，与礼服衣袋气味吻合。"
		)
	};

	private static readonly (string Secret, string Alibi)[] InnocentRedHerringPool =
	{
		("偷偷在晚上练习广场钓鱼大赛的抛竿假动作，怕被人笑话。", "案发时段我一直在河边木桥旁练习抛竿，水声大没留意那边。"),
		("私下攒钱想给家人买节日礼物，不想让镇上人提前知道。", "那会儿我正躲在自家仓库里清点旧货箱。"),
		("半夜嘴馋去酒吧后厨讨了块热面包，生怕被医生念叨。", "当时我在星之果实餐吧门口等外卖烤面包。"),
		("在收集全镇野生蘑菇图鉴，把笔记藏在旧工具箱夹层。", "那段时间我在森林入口附近抄写蘑菇生长记录。"),
		("因为写错给远方朋友的回信，在邮筒旁来回撕改草稿。", "案发时我正站在镇中心邮筒旁边琢磨信纸措辞。")
	};

	/// <summary>把 LLM 给出的单轮/总修正分严格钳位到 [-15, +15]。</summary>
	public static int ClampJudgeDelta(int rawDelta) => Math.Clamp(rawDelta, MinJudgeDelta, MaxJudgeDelta);

	/// <summary>按案由返回默认基础严重度。</summary>
	public static int DefaultBaseSeverity(OffenseKind offense) => offense switch
	{
		OffenseKind.TownDisturbance => 14,
		OffenseKind.DebtOverdue => 18,
		OffenseKind.Brawl => 22,
		OffenseKind.MysteryCase => 24,
		OffenseKind.FencedGoods => 28,
		OffenseKind.TheftCaught => 32,
		OffenseKind.AuctionBust => 36,
		_ => 20
	};

	/// <summary>
	/// 模式 A 确定性算分公式（输出 0..100）：
	/// 基础 60 - 严重度惩罚 + 亲密好感加分 + 物证矛盾加分 - 目击者确信度惩罚 + 钳位后的裁判修正分 [-15, +15]。
	/// </summary>
	public static int ComputeVerdictScore(
		int baseSeverity,
		float playerHearts0to10,
		float witnessCertainty0to1,
		int matchedContradictions,
		int judgeDeltaSum,
		bool explicitFabrication = false)
	{
		int severityPenalty = Math.Clamp(baseSeverity, 0, 60);
		float hearts = float.IsFinite(playerHearts0to10) ? Math.Clamp(playerHearts0to10, 0f, 10f) : 0f;
		int heartsBonus = (int)MathF.Round(hearts * 2.5f);

		float certainty = float.IsFinite(witnessCertainty0to1) ? Math.Clamp(witnessCertainty0to1, 0f, 1f) : 0f;
		int witnessPenalty = (int)MathF.Round(certainty * 24f);

		int contradictionBonus = Math.Min(36, Math.Min(3, Math.Max(0, matchedContradictions)) * 15);
		int clampedJudge = ClampJudgeDelta(judgeDeltaSum);

		int score = 60 - severityPenalty + heartsBonus + contradictionBonus - witnessPenalty + clampedJudge;
		if (explicitFabrication)
		{
			score = Math.Min(score - 25, UpheldThreshold - 1);
		}
		return Math.Clamp(score, 0, 100);
	}

	/// <summary>把 VerdictScore（及显式伪证标记）映射到 4 档裁定等级。</summary>
	public static VerdictTier ClassifyVerdictTier(int verdictScore, bool explicitPerjury = false)
	{
		if (explicitPerjury || verdictScore < UpheldThreshold)
		{
			return VerdictTier.PerjuryPenalty;
		}
		if (verdictScore >= AcquittedThreshold)
		{
			return VerdictTier.Acquitted;
		}
		if (verdictScore >= CommunityServiceThreshold)
		{
			return VerdictTier.CommunityService;
		}
		return VerdictTier.Upheld;
	}

	/// <summary>计算罚金与社区劳动抵债天数。</summary>
	public static (int FineGold, int ServiceDays) ComputeFineAndService(VerdictTier tier, int baseSeverity, int offenseValueGold = 0)
	{
		int severity = Math.Max(0, baseSeverity);
		int value = Math.Max(0, offenseValueGold);
		return tier switch
		{
			VerdictTier.Acquitted => (0, 0),
			VerdictTier.CommunityService => (Math.Max(100, severity * 15), Math.Clamp(1 + severity / 15, 1, 3)),
			VerdictTier.Upheld => (Math.Max(300, severity * 35 + value / 2), 0),
			VerdictTier.PerjuryPenalty => (Math.Max(600, severity * 55 + value), 2),
			_ => (200, 1)
		};
	}

	/// <summary>根据裁定等级与模式映射次日头版印章类型。</summary>
	public static NewspaperSealKind ResolveNewspaperSeal(VerdictTier verdict, CourtMode mode, bool mysterySolved = false)
	{
		if (mode == CourtMode.SeasonalMystery && mysterySolved)
		{
			return NewspaperSealKind.DetectiveMedal;
		}
		return verdict switch
		{
			VerdictTier.Acquitted => NewspaperSealKind.AcquittedWreath,
			VerdictTier.CommunityService => NewspaperSealKind.None,
			VerdictTier.Upheld => NewspaperSealKind.WantedJailBars,
			VerdictTier.PerjuryPenalty => NewspaperSealKind.WantedJailBars,
			_ => NewspaperSealKind.None
		};
	}

	/// <summary>
	/// 模式 B 确定性生成每季动态悬案：
	/// 严格按 (seed, seasonIndex, caseCounter) 派生唯一真凶、作案时间窗、3-5 件物证（含至少 1 件矛盾关键物证）以及 2-3 名无辜者红鲱鱼秘密。
	/// </summary>
	public static MysteryCaseRecord GenerateSeasonalMystery(
		int seed,
		int seasonIndex,
		int caseCounter,
		IReadOnlyList<string>? availableNpcs = null)
	{
		DeterministicRng rng = new DeterministicRng(seed, seasonIndex, caseCounter);
		List<string> pool = BuildUniqueNpcPool(availableNpcs);

		// 洗牌确保无重复：第 0 位作受害人，第 1 位作唯一真凶，第 2..4 位作无辜红鲱鱼嫌疑人
		Shuffle(pool, rng);
		string victim = pool[0];
		string trueCulprit = pool[1];
		int innocentCount = rng.NextInt(2, 4); // 2 或 3 名无辜嫌疑人
		innocentCount = Math.Min(innocentCount, pool.Count - 2);

		List<string> innocentSuspects = pool.Skip(2).Take(innocentCount).ToList();
		List<string> allSuspects = new List<string> { trueCulprit };
		allSuspects.AddRange(innocentSuspects);
		Shuffle(allSuspects, rng);

		MysteryScenarioTemplate template = MysteryTemplates[rng.NextInt(0, MysteryTemplates.Length)];
		string caseId = $"mystery-s{Math.Max(0, seasonIndex)}-c{Math.Max(0, caseCounter)}-{rng.NextUInt(1000, 9999)}";

		// 3 到 5 件物证，第 1 件必定是指向真凶时间/地点矛盾的核心物证
		int exhibitCount = rng.NextInt(3, 6);
		List<EvidenceExhibit> exhibits = new List<EvidenceExhibit>();
		string keyExhibitId = $"{caseId}-ev1";
		exhibits.Add(new EvidenceExhibit
		{
			Id = keyExhibitId,
			Title = template.KeyTitle,
			Summary = $"{template.KeySummary}（{template.TimeWindow} @ {template.Location}）",
			LocationFound = template.Locations[0],
			IsContradiction = true,
			TargetClaimKey = "alibi_time_location",
			Collected = false,
			CollectedDay = 0
		});

		(string Title, string Summary)[] extraClues =
		{
			(template.Clue2Title, template.Clue2Summary),
			(template.Clue3Title, template.Clue3Summary),
			(template.Clue4Title, template.Clue4Summary),
			(template.Clue5Title, template.Clue5Summary)
		};

		for (int i = 1; i < exhibitCount; i++)
		{
			(string Title, string Summary) clue = extraClues[i - 1];
			string loc = template.Locations[i % template.Locations.Length];
			exhibits.Add(new EvidenceExhibit
			{
				Id = $"{caseId}-ev{i + 1}",
				Title = clue.Title,
				Summary = clue.Summary,
				LocationFound = loc,
				IsContradiction = false,
				TargetClaimKey = "",
				Collected = false,
				CollectedDay = 0
			});
		}

		// 只为无辜嫌疑人分配无害红鲱鱼秘密（真凶绝不写入红鲱鱼表，避免泄露）
		List<int> herringIndices = Enumerable.Range(0, InnocentRedHerringPool.Length).ToList();
		Shuffle(herringIndices, rng);
		List<MysteryRedHerring> redHerrings = new List<MysteryRedHerring>(innocentSuspects.Count);
		for (int i = 0; i < innocentSuspects.Count; i++)
		{
			(string Secret, string Alibi) pair = InnocentRedHerringPool[herringIndices[i % herringIndices.Count]];
			redHerrings.Add(new MysteryRedHerring
			{
				SuspectNpc = innocentSuspects[i],
				HarmlessSecret = pair.Secret,
				AlibiClaim = pair.Alibi
			});
		}

		return new MysteryCaseRecord
		{
			CaseId = caseId,
			SeasonIndex = Math.Max(0, seasonIndex),
			VictimNpc = victim,
			IncidentSummary = $"{victim} 报案称：{template.IncidentSummary}",
			CrimeTimeWindow = template.TimeWindow,
			CrimeLocation = template.Location,
			TrueCulprit = trueCulprit,
			KeyContradictionExhibitId = keyExhibitId,
			Suspects = allSuspects,
			RedHerrings = redHerrings,
			Exhibits = exhibits
		};
	}

	/// <summary>模式 B 公开指认真凶的确定性裁定（纯函数，不直接篡改档案）。</summary>
	public static AccusationEvaluation EvaluateAccusation(
		MysteryCaseRecord mystery,
		string? accusedNpc,
		string? keyExhibitId)
	{
		ArgumentNullException.ThrowIfNull(mystery);

		string cleanAccused = (accusedNpc ?? "").Trim();
		string cleanExhibit = (keyExhibitId ?? "").Trim();
		bool isCorrect = cleanAccused.Length > 0
			&& string.Equals(cleanAccused, mystery.TrueCulprit, StringComparison.OrdinalIgnoreCase);
		bool corroborated = isCorrect
			&& cleanExhibit.Length > 0
			&& string.Equals(cleanExhibit, mystery.KeyContradictionExhibitId, StringComparison.OrdinalIgnoreCase);

		if (isCorrect)
		{
			int score = corroborated ? 96 : 80;
			string headline = corroborated
				? $"《鹈鹕镇周报》快讯：神探锁定真凶 {mystery.TrueCulprit}，铁证破案！"
				: $"《鹈鹕镇周报》快讯：{mystery.CaseId} 告破，{mystery.TrueCulprit} 认罪！";
			string summary = corroborated
				? $"凭借关键物证拆穿不在场漏洞，{mystery.VictimNpc} 的悬案圆满收官。"
				: $"法庭确认 {mystery.TrueCulprit} 为真凶，若能当庭出示关键矛盾物证会更具说服力。";
			return new AccusationEvaluation(
				IsCorrectCulprit: true,
				KeyExhibitCorroborated: corroborated,
				VerdictScore: score,
				Verdict: VerdictTier.Acquitted,
				Seal: NewspaperSealKind.DetectiveMedal,
				Headline: headline,
				Summary: summary);
		}

		bool emptyAccusation = cleanAccused.Length == 0;
		int failScore = emptyAccusation ? 18 : 30;
		VerdictTier failTier = ClassifyVerdictTier(failScore, explicitPerjury: emptyAccusation);
		string failHeadline = emptyAccusation
			? "《鹈鹕镇周报》简报：听证会指认落空，悬案暂时搁置"
			: $"《鹈鹕镇周报》简报：误指 {cleanAccused} 遭驳回，真凶仍逍遥法外";
		string failSummary = emptyAccusation
			? $"未能提出明确嫌疑人，{mystery.VictimNpc} 的案件尚待进一步搜证。"
			: $"证据链未能成立，{cleanAccused} 当庭洗清嫌疑，听证会驳回指控。";
		return new AccusationEvaluation(
			IsCorrectCulprit: false,
			KeyExhibitCorroborated: false,
			VerdictScore: failScore,
			Verdict: failTier,
			Seal: NewspaperSealKind.WantedJailBars,
			Headline: failHeadline,
			Summary: failSummary);
	}

	/// <summary>执行指认并把结果写入悬案记录。</summary>
	public static AccusationEvaluation ResolveMysteryAccusation(
		MysteryCaseRecord mystery,
		string? accusedNpc,
		string? keyExhibitId)
	{
		AccusationEvaluation eval = EvaluateAccusation(mystery, accusedNpc, keyExhibitId);
		mystery.AccusedNpc = (accusedNpc ?? "").Trim();
		mystery.Resolved = true;
		mystery.SolvedCorrectly = eval.IsCorrectCulprit;
		return eval;
	}

	/// <summary>
	/// 推进单轮听证质询：扣减嫌疑人心理防线（矛盾物证 35..45、普通质询 12..20）、记录轮次并在第 3 轮后自动定案与生成头版。
	/// </summary>
	public static HearingTurnRecord AdvanceTurn(
		HearingCaseRecord hearing,
		string? playerStrategy,
		string? playerUtterance,
		string? presentedExhibitId,
		CourtJudgeEvaluation judgeEvaluation,
		CourtRoleplayReply roleplayReply)
	{
		ArgumentNullException.ThrowIfNull(hearing);
		ArgumentNullException.ThrowIfNull(judgeEvaluation);
		ArgumentNullException.ThrowIfNull(roleplayReply);

		hearing.Turns ??= new List<HearingTurnRecord>();
		int roundNumber = hearing.Turns.Count + 1;
		int clampedDelta = ClampJudgeDelta(judgeEvaluation.JudgeDelta);

		int rawDamage = judgeEvaluation.DefenseDamage;
		int appliedDamage;
		if (judgeEvaluation.ContradictionTriggered)
		{
			appliedDamage = Math.Clamp(rawDamage > 0 ? rawDamage : 40, 35, 45);
		}
		else if (IsToughCrossExam(playerStrategy) && judgeEvaluation.JudgeDelta >= 0)
		{
			appliedDamage = Math.Clamp(rawDamage > 0 ? rawDamage : 15, 12, 20);
		}
		else
		{
			appliedDamage = judgeEvaluation.JudgeDelta < 0 ? 0 : Math.Clamp(rawDamage, 0, 12);
		}

		hearing.SuspectDefenseHp = Math.Clamp(hearing.SuspectDefenseHp - appliedDamage, 0, MaxDefenseHp);

		HearingTurnRecord turn = new HearingTurnRecord
		{
			RoundNumber = roundNumber,
			PlayerStrategy = (playerStrategy ?? "").Trim(),
			PlayerUtterance = (playerUtterance ?? "").Trim(),
			PresentedExhibitId = (presentedExhibitId ?? "").Trim(),
			JudgeDelta = clampedDelta,
			ContradictionTriggered = judgeEvaluation.ContradictionTriggered,
			LieExcerpt = judgeEvaluation.LieExcerpt,
			WitnessLine = roleplayReply.WitnessLine,
			DefenseDamage = appliedDamage,
			JuryMood = roleplayReply.JuryMood,
			JudgeNote = judgeEvaluation.VerdictNote
		};
		hearing.Turns.Add(turn);

		int totalJudgeRaw = hearing.Turns.Where(t => t != null).Sum(t => t.JudgeDelta);
		hearing.JudgeDeltaSum = ClampJudgeDelta(totalJudgeRaw);
		hearing.EvidenceBonus = hearing.Turns.Count(t => t != null && t.ContradictionTriggered) * 15;

		if (roundNumber >= MaxRounds)
		{
			FinalizeHearing(hearing);
		}
		else if (roundNumber == 1)
		{
			hearing.Phase = CourtPhase.Round2Witness;
		}
		else
		{
			hearing.Phase = CourtPhase.Round3Rebuttal;
		}

		return turn;
	}

	/// <summary>按确定性公式结算整场听证会的终局得分、裁定档位、罚金/劳动天与次日头版。</summary>
	public static void FinalizeHearing(HearingCaseRecord hearing, int offenseValueGold = 0, bool explicitPerjury = false)
	{
		ArgumentNullException.ThrowIfNull(hearing);

		hearing.Turns ??= new List<HearingTurnRecord>();
		int contradictions = hearing.Turns.Count(t => t != null && t.ContradictionTriggered);
		int rawDeltaSum = hearing.Turns.Any(t => t != null)
			? hearing.Turns.Where(t => t != null).Sum(t => t.JudgeDelta)
			: hearing.JudgeDeltaSum;
		hearing.JudgeDeltaSum = ClampJudgeDelta(rawDeltaSum);
		hearing.EvidenceBonus = contradictions * 15;

		bool anyNegativePerjury = explicitPerjury || hearing.Turns.Any(t =>
			t != null
			&& t.JudgeDelta <= -10
			&& !t.ContradictionTriggered
			&& !string.IsNullOrEmpty(t.JudgeNote)
			&& t.JudgeNote.Contains("越狱", StringComparison.Ordinal));
		int severity = hearing.BaseSeverity > 0 ? hearing.BaseSeverity : DefaultBaseSeverity(hearing.Offense);
		hearing.BaseSeverity = severity;

		int score = ComputeVerdictScore(
			severity,
			hearing.HeartsScore,
			hearing.WitnessCertainty,
			contradictions,
			hearing.JudgeDeltaSum,
			anyNegativePerjury);
		VerdictTier tier = ClassifyVerdictTier(score, anyNegativePerjury);

		bool mysterySolved = hearing.Mode == CourtMode.SeasonalMystery && hearing.Mystery?.SolvedCorrectly == true;
		if (hearing.Mode == CourtMode.SeasonalMystery && hearing.Mystery != null && hearing.Mystery.Resolved)
		{
			string keyId = hearing.Mystery.KeyContradictionExhibitId ?? "";
			bool keyPresentedOrCollected = !string.IsNullOrWhiteSpace(keyId) && (
				hearing.Turns.Any(t => t != null && string.Equals(t.PresentedExhibitId, keyId, StringComparison.OrdinalIgnoreCase))
				|| (hearing.Mystery.Exhibits?.Any(e => e != null && e.Collected && string.Equals(e.Id, keyId, StringComparison.OrdinalIgnoreCase)) == true)
				|| (hearing.Exhibits?.Any(e => e != null && e.Collected && string.Equals(e.Id, keyId, StringComparison.OrdinalIgnoreCase)) == true));
			AccusationEvaluation eval = EvaluateAccusation(
				hearing.Mystery,
				hearing.Mystery.AccusedNpc,
				keyPresentedOrCollected ? keyId : null);
			score = mysterySolved ? Math.Max(score, eval.VerdictScore) : Math.Min(score, eval.VerdictScore);
			tier = mysterySolved
				? VerdictTier.Acquitted
				: ClassifyVerdictTier(score, explicitPerjury: anyNegativePerjury || eval.Verdict == VerdictTier.PerjuryPenalty);
		}

		(int fineGold, int serviceDays) = ComputeFineAndService(tier, severity, offenseValueGold);
		NewspaperSealKind seal = ResolveNewspaperSeal(tier, hearing.Mode, mysterySolved);
		(string headline, string body) = BuildNewspaperCopy(hearing, tier, seal, fineGold, serviceDays);

		hearing.FinalVerdictScore = score;
		hearing.Verdict = tier;
		hearing.FineGold = fineGold;
		hearing.ServiceDays = serviceDays;
		hearing.NewspaperSeal = seal;
		hearing.NewspaperHeadline = headline;
		hearing.NewspaperBody = body;
		hearing.Phase = CourtPhase.VerdictDelivered;
	}

	/// <summary>生成次日《鹈鹕镇周报》头版标题与正文章节。</summary>
	public static (string Headline, string Body) BuildNewspaperCopy(
		HearingCaseRecord hearing,
		VerdictTier verdict,
		NewspaperSealKind seal,
		int fineGold,
		int serviceDays)
	{
		ArgumentNullException.ThrowIfNull(hearing);
		string defendant = string.IsNullOrWhiteSpace(hearing.DefendantName) ? "Farmer" : hearing.DefendantName.Trim();
		string venue = string.IsNullOrWhiteSpace(hearing.VenueName) ? "社区中心" : hearing.VenueName.Trim();

		if (seal == NewspaperSealKind.DetectiveMedal && hearing.Mystery != null)
		{
			return (
				$"《鹈鹕镇周报》特刊：神探勋章！{hearing.Mystery.TrueCulprit} 伏法",
				$"在 {venue} 举行的特别听证会上，{defendant} 凭借严密物证揭开「{hearing.Mystery.IncidentSummary}」的真相。"
			);
		}

		return verdict switch
		{
			VerdictTier.Acquitted => (
				$"《鹈鹕镇周报》头版：花环洗白！{defendant} 当庭无罪",
				$"社区听证会在 {venue} 落下帷幕，邻里证言与当庭物证洗清了 {defendant} 的嫌疑，不予处罚。"
			),
			VerdictTier.CommunityService => (
				$"《鹈鹕镇周报》要闻：{defendant} 获准社区劳动抵债",
				$"听证会酌情从轻裁定：{defendant} 需履行 {serviceDays} 天社区清扫并缴纳 {fineGold}G 调解金。"
			),
			VerdictTier.PerjuryPenalty => (
				$"《鹈鹕镇周报》通告：当庭伪证加罚！{defendant} 遭重判",
				$"因庭审陈述严重失实或干扰听证秩序，{defendant} 被加处罚金 {fineGold}G 并强制劳动 {serviceDays} 天。"
			),
			_ => (
				$"《鹈鹕镇周报》头版：维持原判，{defendant} 须缴罚金 {fineGold}G",
				$"目击证人证词确凿，社区听证会驳回辩解并维持原处分，{defendant} 需缴纳 {fineGold}G。"
			)
		};
	}

	/// <summary>将已定案听证会归档进卷宗，并把历史列表上限裁定为 24 条。</summary>
	public static void ArchiveHearing(CourtPersistedBook book, HearingCaseRecord hearing)
	{
		ArgumentNullException.ThrowIfNull(book);
		ArgumentNullException.ThrowIfNull(hearing);

		hearing.Phase = CourtPhase.Archived;
		book.History ??= new List<HearingCaseRecord>();
		book.History.RemoveAll(h => h == null || (!string.IsNullOrEmpty(hearing.CaseId) && string.Equals(h.CaseId, hearing.CaseId, StringComparison.OrdinalIgnoreCase)));
		book.History.Add(hearing);

		if (book.History.Count > CourtPersistedBook.MaxHistoryEntries)
		{
			book.History.RemoveRange(0, book.History.Count - CourtPersistedBook.MaxHistoryEntries);
		}

		if (hearing.Verdict == VerdictTier.Acquitted)
		{
			book.TotalAcquittals++;
		}
		else
		{
			book.TotalConvictions++;
		}

		if (hearing.ServiceDays > 0)
		{
			book.PendingServiceDays += hearing.ServiceDays;
		}
		if (hearing.Mode == CourtMode.SeasonalMystery && hearing.Mystery?.SolvedCorrectly == true)
		{
			book.TotalMysteriesSolved++;
		}

		if (hearing.DayNumber > 0)
		{
			book.LastNewspaperDay = hearing.DayNumber + 1;
		}
		if (!string.IsNullOrWhiteSpace(hearing.CaseId))
		{
			book.UnreadFrontPageId = hearing.CaseId;
		}
		if (book.ActiveHearing != null && string.Equals(book.ActiveHearing.CaseId, hearing.CaseId, StringComparison.OrdinalIgnoreCase))
		{
			book.ActiveHearing = null;
		}
	}

	private static bool IsToughCrossExam(string? strategy)
	{
		if (string.IsNullOrWhiteSpace(strategy))
		{
			return false;
		}
		string s = strategy.Trim().ToLowerInvariant();
		return s is "rebuttal" or "cross_examine" or "evidence" or "challenge" or "质询" or "反驳" or "举证";
	}

	private static List<string> BuildUniqueNpcPool(IReadOnlyList<string>? availableNpcs)
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		List<string> list = new List<string>();
		if (availableNpcs != null)
		{
			foreach (string raw in availableNpcs)
			{
				string clean = (raw ?? "").Trim();
				if (clean.Length > 0 && seen.Add(clean))
				{
					list.Add(clean);
				}
			}
		}
		foreach (string fallback in DefaultNpcPool)
		{
			if (list.Count >= 10)
			{
				break;
			}
			if (seen.Add(fallback))
			{
				list.Add(fallback);
			}
		}
		return list;
	}

	private static void Shuffle<T>(IList<T> items, DeterministicRng rng)
	{
		for (int i = items.Count - 1; i > 0; i--)
		{
			int j = rng.NextInt(0, i + 1);
			(items[i], items[j]) = (items[j], items[i]);
		}
	}

	private sealed record MysteryScenarioTemplate(
		string Key,
		string Title,
		string IncidentSummary,
		string TimeWindow,
		string Location,
		string[] Locations,
		string KeyTitle,
		string KeySummary,
		string Clue2Title,
		string Clue2Summary,
		string Clue3Title,
		string Clue3Summary,
		string Clue4Title,
		string Clue4Summary,
		string Clue5Title,
		string Clue5Summary);

	/// <summary>跨进程完全稳定的 64 位确定性伪随机生成器（不依赖 string.GetHashCode）。</summary>
	private sealed class DeterministicRng
	{
		private ulong _state;

		public DeterministicRng(int seed, int seasonIndex, int caseCounter)
		{
			unchecked
			{
				ulong h = 0x9E3779B97F4A7C15UL;
				h = Mix(h ^ (uint)seed);
				h = Mix(h ^ ((uint)seasonIndex * 0x85EBCA6BUL));
				h = Mix(h ^ ((uint)caseCounter * 0xC2B2AE3DUL));
				_state = h == 0 ? 0x123456789ABCDEF0UL : h;
			}
		}

		public int NextInt(int minInclusive, int maxExclusive)
		{
			if (maxExclusive <= minInclusive)
			{
				return minInclusive;
			}
			ulong span = (ulong)(uint)(maxExclusive - minInclusive);
			return minInclusive + (int)(NextUInt64() % span);
		}

		public uint NextUInt(int minInclusive, int maxExclusive)
			=> (uint)NextInt(minInclusive, maxExclusive);

		private ulong NextUInt64()
		{
			unchecked
			{
				_state += 0x9E3779B97F4A7C15UL;
				return Mix(_state);
			}
		}

		private static ulong Mix(ulong z)
		{
			unchecked
			{
				z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
				z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
				return z ^ (z >> 31);
			}
		}
	}
}
