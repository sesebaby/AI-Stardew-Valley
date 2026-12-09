using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Text;

namespace AISV.Core.Apps;

/// <summary>「看衣猜人」题目来源分类。</summary>
public enum OutfitQuizSourceKind
{
	DailyWardrobe = 0,
	BorrowedTrick = 1,
	MasqueradeBall = 2,
	DesertMakeover = 3,
	FallbackWardrobe = 4
}

/// <summary>「看衣猜人」单条出题候选数据（纯 Core，零游戏依赖）。</summary>
public sealed record OutfitQuizCandidate(
	string NpcName,
	string DisplayName,
	string HatId,
	string HatName,
	string? ShirtId,
	string? PantsId,
	string StyleTag,
	string ClueHint,
	OutfitQuizSourceKind SourceKind,
	string? BorrowedFromNpc = null,
	string? BorrowedFromDisplay = null,
	string? ShirtName = null,
	string? ShirtColorHex = null,
	string? PantsName = null,
	string? PantsColorHex = null,
	string? LocationHint = null);

/// <summary>「看衣猜人」单道已组装题目（含 4 选 1 选项、防剧透线索、揭晓文案与可选 AI 本人揭晓吐槽）。</summary>
public sealed record OutfitQuizQuestion(
	OutfitQuizCandidate Subject,
	IReadOnlyList<string> Choices,
	string AnswerNpc,
	string ClueLine,
	bool IsBorrowedTrick,
	string RevealLine,
	string? RevealQuote = null);

/// <summary>AI 批量生成单条结果（开题防剧透线索 + 揭晓后角色吐槽）。</summary>
public sealed record OutfitQuizAiEntry(string Clue, string? RevealQuote = null);

/// <summary>单轮「向剪影套话追问」问答记录。</summary>
public sealed record OutfitQuizProbeTurn(string Question, string Answer, bool FromAi);

/// <summary>「向剪影套话追问」请求上下文（纯 Core DTO）。</summary>
public sealed record OutfitQuizProbeRequest(
	OutfitQuizCandidate Subject,
	IReadOnlyList<string> Choices,
	bool IsBorrowedTrick,
	string QuestionText,
	string? QuickKind,
	IReadOnlyList<OutfitQuizProbeTurn> History);

/// <summary>「向剪影套话追问」回复结果（经防剧透闸门过滤，离线自动兜底）。</summary>
public sealed record OutfitQuizProbeReply(bool Ok, string Answer, bool FromAi);

/// <summary>「看衣猜人」纯规则引擎：抽题优先级、互借彩蛋干扰项、防剧透线索合成、套话过滤与阶梯酒馆赏金。</summary>
public static class OutfitQuizRules
{
	public const int RoundsPerGame = 5;

	public const int MaxDailyReward = 350;

	public const int ChoicesPerQuestion = 4;

	public const int MaxBorrowedTricksPerRound = 2;

	public const int MaxProbesPerQuestion = 2;

	public const string ProbeKindWhere = "where";

	public const string ProbeKindHabit = "habit";

	public const string ProbeKindWhy = "why";

	private static readonly string[] RawItemPrefixes = { "(H)", "(S)", "(P)", "(O)", "(B)", "(BC)", "(F)", "(W)", "(T)" };

	private static readonly string[] BorrowedSpoilerSubstrings =
	{
		"借来", "借的", "借戴", "借穿", "借用", "互借", "借给",
		"借了", "借着", "借出", "借走", "借去", "借自",
		"borrow", "borrowed", "loaned"
	};

	private static readonly string[] BorrowedSpoilerWholeWords = { "lent", "lend", "lending" };

	/// <summary>
	/// 计算本轮「看衣猜人」酒账抵扣 / 酒馆抵用券档位：
	/// 标准 5 题局为 0–1 题 0g、2 题 100g、3 题 180g、4 题 260g、全对 350g；
	/// 少于 5 题的边界局按精确整数比例映射同一档位，绝不超过 <see cref="MaxDailyReward"/>。
	/// </summary>
	public static int ComputeRewardAmount(int correctCount, int totalRounds)
	{
		if (totalRounds <= 0 || correctCount <= 0)
		{
			return 0;
		}
		int right = Math.Clamp(correctCount, 0, totalRounds);
		if (right >= totalRounds)
		{
			return MaxDailyReward;
		}
		if (right * RoundsPerGame >= totalRounds * 4)
		{
			return 260;
		}
		if (right * RoundsPerGame >= totalRounds * 3)
		{
			return 180;
		}
		if (right * RoundsPerGame >= totalRounds * 2)
		{
			return 100;
		}
		return 0;
	}

	/// <summary>
	/// 组装一轮最多 5 道的「看衣猜人」题目：
	/// 优先抽取互借衣橱彩蛋（最多 2 题）与舞会/今日换装/沙漠节改造，不足 5 题用安全备选补齐；
	/// 互借彩蛋局强制把被借衣服的原主人加入干扰项；总候选不足 2 位时返回空列表。
	/// </summary>
	public static List<OutfitQuizQuestion> BuildRound(
		IReadOnlyList<OutfitQuizCandidate> pool,
		IReadOnlyList<string> allVillagers,
		Random rng,
		IReadOnlyDictionary<string, string>? aiClues = null,
		IReadOnlyDictionary<string, string>? aiRevealQuotes = null)
	{
		List<OutfitQuizQuestion> round = new();
		if (pool == null || pool.Count == 0)
		{
			return round;
		}
		rng ??= new Random();

		// 按 NPC 内部名去重并保留最高优先级来源，确保单轮不重复考同一位村民。
		Dictionary<string, OutfitQuizCandidate> uniqueByNpc = new(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < pool.Count; i++)
		{
			OutfitQuizCandidate? c = pool[i];
			if (c == null || string.IsNullOrWhiteSpace(c.NpcName))
			{
				continue;
			}
			string key = c.NpcName.Trim();
			string? borrowedFrom = string.IsNullOrWhiteSpace(c.BorrowedFromNpc) ? null : c.BorrowedFromNpc.Trim();
			string? borrowedDisplay = string.IsNullOrWhiteSpace(c.BorrowedFromDisplay) ? null : c.BorrowedFromDisplay.Trim();
			bool validBorrowed = !string.IsNullOrWhiteSpace(borrowedFrom)
				&& !string.Equals(borrowedFrom, key, StringComparison.OrdinalIgnoreCase);
			OutfitQuizSourceKind normalizedKind = c.SourceKind == OutfitQuizSourceKind.BorrowedTrick && !validBorrowed
				? OutfitQuizSourceKind.DailyWardrobe
				: c.SourceKind;
			OutfitQuizCandidate cleaned = c with
			{
				NpcName = key,
				DisplayName = string.IsNullOrWhiteSpace(c.DisplayName) ? key : c.DisplayName.Trim(),
				HatId = (c.HatId ?? "").Trim(),
				HatName = (c.HatName ?? "").Trim(),
				ShirtId = string.IsNullOrWhiteSpace(c.ShirtId) ? null : c.ShirtId.Trim(),
				PantsId = string.IsNullOrWhiteSpace(c.PantsId) ? null : c.PantsId.Trim(),
				StyleTag = (c.StyleTag ?? "").Trim(),
				ClueHint = (c.ClueHint ?? "").Trim(),
				SourceKind = normalizedKind,
				BorrowedFromNpc = validBorrowed ? borrowedFrom : null,
				BorrowedFromDisplay = validBorrowed ? borrowedDisplay : null,
				ShirtName = string.IsNullOrWhiteSpace(c.ShirtName) ? null : c.ShirtName.Trim(),
				ShirtColorHex = string.IsNullOrWhiteSpace(c.ShirtColorHex) ? null : c.ShirtColorHex.Trim(),
				PantsName = string.IsNullOrWhiteSpace(c.PantsName) ? null : c.PantsName.Trim(),
				PantsColorHex = string.IsNullOrWhiteSpace(c.PantsColorHex) ? null : c.PantsColorHex.Trim(),
				LocationHint = string.IsNullOrWhiteSpace(c.LocationHint) ? null : TextTools.CleanForGame(c.LocationHint).Trim()
			};
			if (!uniqueByNpc.TryGetValue(key, out OutfitQuizCandidate? existing)
				|| SourcePriority(cleaned) > SourcePriority(existing))
			{
				uniqueByNpc[key] = cleaned;
			}
		}

		if (uniqueByNpc.Count < 2)
		{
			return round;
		}

		// 构建不重复的村民选项宇宙（全镇村民 ∪ 候选主角 ∪ 互借原主人）。
		List<string> choiceUniverse = new();
		HashSet<string> universeSet = new(StringComparer.OrdinalIgnoreCase);
		if (allVillagers != null)
		{
			for (int i = 0; i < allVillagers.Count; i++)
			{
				AddUniqueName(choiceUniverse, universeSet, allVillagers[i]);
			}
		}
		foreach (OutfitQuizCandidate c in uniqueByNpc.Values)
		{
			AddUniqueName(choiceUniverse, universeSet, c.NpcName);
			AddUniqueName(choiceUniverse, universeSet, c.BorrowedFromNpc);
		}
		if (choiceUniverse.Count < 2)
		{
			return round;
		}

		List<OutfitQuizCandidate> borrowedBucket = new();
		List<OutfitQuizCandidate> primaryBucket = new();
		List<OutfitQuizCandidate> fallbackBucket = new();

		foreach (OutfitQuizCandidate c in uniqueByNpc.Values)
		{
			if (IsEffectiveBorrowedTrick(c))
			{
				borrowedBucket.Add(c);
			}
			else if (c.SourceKind == OutfitQuizSourceKind.FallbackWardrobe)
			{
				fallbackBucket.Add(c);
			}
			else
			{
				primaryBucket.Add(c);
			}
		}

		Shuffle(borrowedBucket, rng);
		Shuffle(primaryBucket, rng);
		Shuffle(fallbackBucket, rng);

		List<OutfitQuizCandidate> chosen = new(RoundsPerGame);
		int borrowedTake = Math.Min(MaxBorrowedTricksPerRound, borrowedBucket.Count);
		for (int i = 0; i < borrowedTake && chosen.Count < RoundsPerGame; i++)
		{
			chosen.Add(borrowedBucket[i]);
		}
		for (int i = 0; i < primaryBucket.Count && chosen.Count < RoundsPerGame; i++)
		{
			chosen.Add(primaryBucket[i]);
		}
		for (int i = 0; i < fallbackBucket.Count && chosen.Count < RoundsPerGame; i++)
		{
			chosen.Add(fallbackBucket[i]);
		}

		if (chosen.Count < 2)
		{
			return round;
		}

		// 将彩蛋题与常规题自然打乱顺序，避免玩家固定猜到第 1 题必是互借局。
		Shuffle(chosen, rng);

		for (int i = 0; i < chosen.Count; i++)
		{
			OutfitQuizCandidate subject = chosen[i];
			bool isBorrowed = IsEffectiveBorrowedTrick(subject);
			List<string> choices = BuildChoices(subject, isBorrowed, choiceUniverse, rng);
			if (choices.Count < 2)
			{
				continue;
			}
			string clue = ResolveClueLine(subject, isBorrowed, aiClues);
			string reveal = BuildRevealLine(subject, isBorrowed);
			string? revealQuote = SanitizeRevealQuote(LookupAiClue(aiRevealQuotes, subject.NpcName));
			round.Add(new OutfitQuizQuestion(subject, choices, subject.NpcName, clue, isBorrowed, reveal, revealQuote));
		}

		return round;
	}

	/// <summary>生成或升级单道题的防剧透线索文案（优先采纳安全 AI 润色线索，严禁泄漏原始 ID 或答案姓名）。</summary>
	public static string ResolveClueLine(
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		IReadOnlyDictionary<string, string>? aiClues = null,
		IReadOnlyList<string>? forbiddenTokens = null)
	{
		if (subject == null)
		{
			return Tr.Get("outfitQuiz.clue.fallbackGeneric", "这身行头藏着主人的小习惯，对照剪影与配件条仔细瞧瞧吧。");
		}

		string? aiText = LookupAiClue(aiClues, subject.NpcName);
		if (TryCleanSafeClue(aiText, subject, isBorrowedTrick, forbiddenTokens, out string cleanAi))
		{
			return cleanAi;
		}

		if (!isBorrowedTrick && TryCleanSafeClue(subject.ClueHint, subject, isBorrowedTrick: false, forbiddenTokens, out string cleanHint))
		{
			return AppendPersonaContextIfMissing(cleanHint, subject, isBorrowedTrick: false, forbiddenTokens);
		}

		string styleLabel = StyleLabel(subject.StyleTag);
		string safeHat = ResolveSafeItemClueName(subject.HatName, subject, forbiddenTokens);
		string safeShirt = ResolveSafeItemClueName(subject.ShirtName, subject, forbiddenTokens);
		string safePants = ResolveSafeItemClueName(subject.PantsName, subject, forbiddenTokens);
		bool hasFullClothes = safeShirt.Length > 0 && safePants.Length > 0;

		if (isBorrowedTrick)
		{
			string borrowedBase = hasFullClothes && safeHat.Length > 0
				? Tr.Get(
					"outfitQuiz.clue.borrowedFull",
					"身上穿着「{{shirt}}」配「{{pants}}」，头顶那件「{{hat}}」看着像某位老熟人的招牌款？可今天借来戴出门的，其实是另一位好友哦！",
					("shirt", safeShirt),
					("pants", safePants),
					("hat", safeHat))
				: hasFullClothes
					? Tr.Get(
						"outfitQuiz.clue.borrowedClothes",
						"身上穿着「{{shirt}}」配「{{pants}}」，头上那件配饰其实是今天跟好友借来戴出门的哦！",
						("shirt", safeShirt),
						("pants", safePants))
					: safeHat.Length > 0
						? Tr.Get("outfitQuiz.clue.borrowedWithHat", "这顶「{{hat}}」看着像某位老熟人的招牌款？可今天借来戴出门的，其实是另一位好友哦！", ("hat", safeHat))
						: Tr.Get("outfitQuiz.clue.borrowedGeneric", "这身配饰看着像某位老熟人的招牌风格？可今天偷偷借来戴出门的，其实是另一位好友！");
			return AppendPersonaContextIfMissing(borrowedBase, subject, isBorrowedTrick: true, forbiddenTokens);
		}

		string outfitBase = subject.SourceKind switch
		{
			OutfitQuizSourceKind.MasqueradeBall => BuildMasqueradeClue(safeShirt, safePants, safeHat),
			OutfitQuizSourceKind.DesertMakeover => hasFullClothes
				? Tr.Get(
					"outfitQuiz.clue.desertFull",
					"在沙漠节造型摊位刚完成大变身，换上「{{shirt}}」配「{{pants}}」，走在集市上回头率拉满！",
					("shirt", safeShirt),
					("pants", safePants))
				: styleLabel.Length > 0
					? Tr.Get("outfitQuiz.clue.desertStyle", "在沙漠节造型摊位刚完成大变身，整体偏向「{{style}}」气场，回头率拉满！", ("style", styleLabel))
					: Tr.Get("outfitQuiz.clue.desertGeneric", "在沙漠节造型摊位刚换上的新行头，走在集市上格外抢眼。"),
			OutfitQuizSourceKind.DailyWardrobe => BuildDailyStyleClue(styleLabel, safeShirt, safePants, safeHat),
			_ => BuildFallbackStyleClue(styleLabel, safeShirt, safePants, safeHat)
		};
		return AppendPersonaContextIfMissing(outfitBase, subject, isBorrowedTrick: false, forbiddenTokens);
	}

	/// <summary>清洗揭晓后的 AI 角色吐槽（揭晓后允许人名，仅过滤原始物品 ID 并限制长度）。</summary>
	public static string? SanitizeRevealQuote(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return null;
		}
		string cleaned = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (cleaned.Length < 4 || ContainsRawItemId(cleaned))
		{
			return null;
		}
		return cleaned.Length <= 88 ? cleaned : TextTools.Truncate(cleaned, 88);
	}

	/// <summary>
	/// 严格校验「向剪影套话追问」的 AI 回复：
	/// 拦截主角名、4 个候选项内部名/显示名、借衣原主人名、原始物品 ID 与互借剧透词。
	/// </summary>
	public static bool TryCleanSafeProbeReply(
		string? raw,
		OutfitQuizCandidate subject,
		IReadOnlyList<string>? forbiddenTokens,
		bool isBorrowedTrick,
		out string cleaned)
	{
		cleaned = "";
		if (subject == null || string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		string text = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (text.Length < 4 || ContainsRawItemId(text))
		{
			return false;
		}
		if (HasSpoilerLeak(text, subject, isBorrowedTrick) || ContainsAnyForbiddenToken(text, forbiddenTokens))
		{
			return false;
		}
		cleaned = text.Length <= 96 ? text : TextTools.Truncate(text, 96);
		return cleaned.Length >= 4;
	}

	/// <summary>解析单次套话追问的最终展示回复（安全 AI 回复优先，否则自动无缝回退到离线人设推理回复）。</summary>
	public static OutfitQuizProbeReply ResolveProbeReply(
		string? aiRawReply,
		OutfitQuizCandidate subject,
		IReadOnlyList<string>? forbiddenTokens,
		bool isBorrowedTrick,
		string? quickKind,
		string? questionText,
		int turnIndex)
	{
		if (TryCleanSafeProbeReply(aiRawReply, subject, forbiddenTokens, isBorrowedTrick, out string safeAi))
		{
			return new OutfitQuizProbeReply(Ok: true, Answer: safeAi, FromAi: true);
		}
		string fallback = OutfitQuizPersonaHints.BuildOfflineProbeReply(subject, isBorrowedTrick, quickKind, questionText, turnIndex, forbiddenTokens);
		return new OutfitQuizProbeReply(Ok: true, Answer: fallback, FromAi: false);
	}

	/// <summary>校验文本是否命中任意禁用村民名（含英文单词边界与无撇号所有格）。</summary>
	public static bool ContainsAnyForbiddenToken(string? text, IReadOnlyList<string>? forbiddenTokens)
	{
		if (string.IsNullOrWhiteSpace(text) || forbiddenTokens == null || forbiddenTokens.Count == 0)
		{
			return false;
		}
		for (int i = 0; i < forbiddenTokens.Count; i++)
		{
			if (ContainsNameToken(text, forbiddenTokens[i]))
			{
				return true;
			}
		}
		return false;
	}

	internal static bool HasSpoilerLeak(string text, OutfitQuizCandidate subject, bool isBorrowedTrick)
	{
		if (ContainsRawItemId(text))
		{
			return true;
		}
		if (ContainsNameToken(text, subject.NpcName) || ContainsNameToken(text, subject.DisplayName))
		{
			return true;
		}
		if (isBorrowedTrick)
		{
			if (ContainsNameToken(text, subject.BorrowedFromNpc)
				|| ContainsNameToken(text, subject.BorrowedFromDisplay)
				|| ContainsBorrowedSpoilerTerm(text))
			{
				return true;
			}
		}
		return false;
	}

	private static string AppendPersonaContextIfMissing(
		string outfitLine,
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		IReadOnlyList<string>? forbiddenTokens)
	{
		string trait = OutfitQuizPersonaHints.TryGetTraitClue(subject.NpcName);
		string loc = (subject.LocationHint ?? "").Trim();
		if (loc.Length > 0 && (HasSpoilerLeak(loc, subject, isBorrowedTrick) || ContainsAnyForbiddenToken(loc, forbiddenTokens)))
		{
			loc = "";
		}
		if (trait.Length > 0 && HasSpoilerLeak(trait, subject, isBorrowedTrick))
		{
			trait = "";
		}

		if (loc.Length > 0 && trait.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.clue.withLocAndTrait",
				"{{outfit}} 有人在「{{loc}}」附近见过 TA——{{trait}}",
				("outfit", outfitLine),
				("loc", loc),
				("trait", trait));
		}
		if (trait.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.clue.withTrait",
				"{{outfit}} 熟人透露：{{trait}}",
				("outfit", outfitLine),
				("trait", trait));
		}
		if (loc.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.clue.withLoc",
				"{{outfit}} 有人今天在「{{loc}}」附近撞见过这身打扮。",
				("outfit", outfitLine),
				("loc", loc));
		}
		return outfitLine;
	}

	/// <summary>题目来源徽章文案。</summary>
	public static string SourceLabel(OutfitQuizSourceKind kind) => kind switch
	{
		OutfitQuizSourceKind.DailyWardrobe => Tr.Get("outfitQuiz.src.daily", "今日街拍穿搭"),
		OutfitQuizSourceKind.BorrowedTrick => Tr.Get("outfitQuiz.src.borrowed", "互借衣橱彩蛋"),
		OutfitQuizSourceKind.MasqueradeBall => Tr.Get("outfitQuiz.src.masquerade", "舞会走秀造型"),
		OutfitQuizSourceKind.DesertMakeover => Tr.Get("outfitQuiz.src.desert", "沙漠节改造秀"),
		_ => Tr.Get("outfitQuiz.src.fallback", "镇上私藏衣橱")
	};

	/// <summary>结算评语。</summary>
	public static string Verdict(int right, int total)
	{
		if (total <= 0)
		{
			return "";
		}
		int clamped = Math.Clamp(right, 0, total);
		if (clamped >= total)
		{
			return Tr.Get("outfitQuiz.verdict.all", "全对！鹈鹕镇首席时尚观察员非你莫属。");
		}
		if (clamped * RoundsPerGame >= total * 4)
		{
			return Tr.Get("outfitQuiz.verdict.great", "眼力真毒，镇上谁爱戴哪顶帽子都瞒不过你。");
		}
		if (clamped * RoundsPerGame >= total * 3)
		{
			return Tr.Get("outfitQuiz.verdict.good", "相当不错，对大家的穿衣习惯已经摸得很熟啦。");
		}
		if (clamped * RoundsPerGame >= total * 2)
		{
			return Tr.Get("outfitQuiz.verdict.mid", "还差一点火候，平时在镇上多留意大家的新造型吧。");
		}
		return Tr.Get("outfitQuiz.verdict.low", "你最近是不是光顾着低头种地，没看乡亲们换新行头呀？");
	}

	/// <summary>将内部风格键转换为自然本地化风格标签（严禁泄漏英文键名）。</summary>
	public static string StyleLabel(string? styleTag)
	{
		string norm = (styleTag ?? "").Trim().ToLowerInvariant();
		return norm switch
		{
			"rain" => Tr.Get("outfitQuiz.style.rain", "雨天防雨风"),
			"winter" => Tr.Get("outfitQuiz.style.winter", "冬日保暖风"),
			"spring" => Tr.Get("outfitQuiz.style.spring", "春日轻快风"),
			"summer" => Tr.Get("outfitQuiz.style.summer", "夏日晴朗风"),
			"fall" => Tr.Get("outfitQuiz.style.fall", "秋日复古风"),
			"masquerade" => Tr.Get("outfitQuiz.style.masquerade", "舞会华丽风"),
			"desert" => Tr.Get("outfitQuiz.style.desert", "沙漠异域风"),
			"forest" => Tr.Get("outfitQuiz.style.forest", "秘境森系风"),
			"mine" => Tr.Get("outfitQuiz.style.mine", "矿洞探险风"),
			"borrowed" => Tr.Get("outfitQuiz.style.borrowed", "好友跨界风"),
			"cheerful" or "mood_happy" => Tr.Get("outfitQuiz.style.cheerful", "明快好心情"),
			"cozy" or "mood_cozy" => Tr.Get("outfitQuiz.style.cozy", "暖炉慵懒风"),
			"casual" => Tr.Get("outfitQuiz.style.casual", "小镇日常风"),
			_ => ""
		};
	}

	// ================= 内部组装与防泄漏辅助 =================

	private static bool IsEffectiveBorrowedTrick(OutfitQuizCandidate c)
	{
		if (string.IsNullOrWhiteSpace(c.BorrowedFromNpc))
		{
			return false;
		}
		if (string.Equals(c.BorrowedFromNpc.Trim(), c.NpcName.Trim(), StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		return c.SourceKind == OutfitQuizSourceKind.BorrowedTrick || !string.IsNullOrWhiteSpace(c.BorrowedFromNpc);
	}

	private static int SourcePriority(OutfitQuizCandidate c)
	{
		if (IsEffectiveBorrowedTrick(c))
		{
			return 5;
		}
		return c.SourceKind switch
		{
			OutfitQuizSourceKind.MasqueradeBall => 4,
			OutfitQuizSourceKind.DailyWardrobe => 3,
			OutfitQuizSourceKind.DesertMakeover => 2,
			_ => 1
		};
	}

	private static List<string> BuildChoices(
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		List<string> choiceUniverse,
		Random rng)
	{
		List<string> distractors = new(ChoicesPerQuestion);
		HashSet<string> used = new(StringComparer.OrdinalIgnoreCase) { subject.NpcName };

		// 互借衣橱彩蛋局：强制把被借衣服的原主人加入干扰项，制造“差点猜错主人”的反转趣味！
		if (isBorrowedTrick && !string.IsNullOrWhiteSpace(subject.BorrowedFromNpc))
		{
			string canonicalOwner = ResolveCanonical(choiceUniverse, subject.BorrowedFromNpc);
			if (used.Add(canonicalOwner))
			{
				distractors.Add(canonicalOwner);
			}
		}

		List<string> others = new(choiceUniverse.Count);
		for (int i = 0; i < choiceUniverse.Count; i++)
		{
			string candidate = choiceUniverse[i];
			if (!used.Contains(candidate))
			{
				others.Add(candidate);
			}
		}
		Shuffle(others, rng);

		int need = ChoicesPerQuestion - 1;
		for (int i = 0; i < others.Count && distractors.Count < need; i++)
		{
			if (used.Add(others[i]))
			{
				distractors.Add(others[i]);
			}
		}

		if (distractors.Count == 0)
		{
			return new List<string>();
		}

		int insertAt = rng.Next(distractors.Count + 1);
		distractors.Insert(insertAt, subject.NpcName);
		return distractors;
	}

	private static string BuildRevealLine(OutfitQuizCandidate subject, bool isBorrowedTrick)
	{
		string who = string.IsNullOrWhiteSpace(subject.DisplayName) ? subject.NpcName : subject.DisplayName;
		string cleanHat = CleanHatLabelOrEmpty(subject.HatName);
		string hat = ResolveDisplayHatName(subject.HatName, subject.HatId);
		string shirt = CleanHatLabelOrEmpty(subject.ShirtName);
		string pants = CleanHatLabelOrEmpty(subject.PantsName);
		bool hasFullClothes = shirt.Length > 0 && pants.Length > 0;
		bool hasExplicitHat = cleanHat.Length > 0;

		if (isBorrowedTrick && !string.IsNullOrWhiteSpace(subject.BorrowedFromNpc))
		{
			string owner = string.IsNullOrWhiteSpace(subject.BorrowedFromDisplay)
				? subject.BorrowedFromNpc
				: subject.BorrowedFromDisplay;
			if (hasFullClothes)
			{
				return Tr.Get(
					"outfitQuiz.reveal.borrowedFull",
					"揭晓：其实是{{who}}！身上穿着「{{shirt}}」配「{{pants}}」，头顶这件「{{hat}}」还是跟{{owner}}借来戴的呢。",
					("who", who),
					("shirt", shirt),
					("pants", pants),
					("hat", hat),
					("owner", owner));
			}
			return Tr.Get("outfitQuiz.reveal.borrowed", "揭晓：其实是{{who}}！这顶「{{hat}}」还是跟{{owner}}借来戴的呢。", ("who", who), ("hat", hat), ("owner", owner));
		}

		if (hasFullClothes)
		{
			return subject.SourceKind switch
			{
				OutfitQuizSourceKind.MasqueradeBall => hasExplicitHat
					? Tr.Get("outfitQuiz.reveal.masqueradeFull", "揭晓：这是{{who}}在星落餐吧换装舞会上的「{{shirt}}」配「{{pants}}」与「{{hat}}」走秀造型！", ("who", who), ("shirt", shirt), ("pants", pants), ("hat", hat))
					: Tr.Get("outfitQuiz.reveal.masqueradeClothes", "揭晓：这是{{who}}在星落餐吧换装舞会上的「{{shirt}}」配「{{pants}}」走秀造型！", ("who", who), ("shirt", shirt), ("pants", pants)),
				OutfitQuizSourceKind.DesertMakeover => hasExplicitHat
					? Tr.Get("outfitQuiz.reveal.desertFull", "揭晓：这是{{who}}的沙漠节改造造型，「{{shirt}}」配「{{pants}}」搭「{{hat}}」格外抢眼！", ("who", who), ("shirt", shirt), ("pants", pants), ("hat", hat))
					: Tr.Get("outfitQuiz.reveal.desertClothes", "揭晓：这是{{who}}的沙漠节改造造型，「{{shirt}}」配「{{pants}}」格外抢眼！", ("who", who), ("shirt", shirt), ("pants", pants)),
				OutfitQuizSourceKind.DailyWardrobe => hasExplicitHat
					? Tr.Get("outfitQuiz.reveal.dailyFull", "揭晓：正是{{who}}！今天换上了「{{shirt}}」配「{{pants}}」与「{{hat}}」。", ("who", who), ("shirt", shirt), ("pants", pants), ("hat", hat))
					: Tr.Get("outfitQuiz.reveal.dailyClothes", "揭晓：正是{{who}}！今天换上了「{{shirt}}」配「{{pants}}」。", ("who", who), ("shirt", shirt), ("pants", pants)),
				_ => hasExplicitHat
					? Tr.Get("outfitQuiz.reveal.fallbackFull", "揭晓：这身造型的主人正是{{who}}，「{{shirt}}」配「{{pants}}」搭「{{hat}}」很有个人风格。", ("who", who), ("shirt", shirt), ("pants", pants), ("hat", hat))
					: Tr.Get("outfitQuiz.reveal.fallbackClothes", "揭晓：这身造型的主人正是{{who}}，「{{shirt}}」配「{{pants}}」很有个人风格。", ("who", who), ("shirt", shirt), ("pants", pants))
			};
		}

		return subject.SourceKind switch
		{
			OutfitQuizSourceKind.MasqueradeBall => Tr.Get("outfitQuiz.reveal.masquerade", "揭晓：这是{{who}}在星落餐吧换装舞会上的「{{hat}}」走秀造型！", ("who", who), ("hat", hat)),
			OutfitQuizSourceKind.DesertMakeover => Tr.Get("outfitQuiz.reveal.desert", "揭晓：这是{{who}}的沙漠节改造造型，戴着「{{hat}}」格外抢眼！", ("who", who), ("hat", hat)),
			OutfitQuizSourceKind.DailyWardrobe => Tr.Get("outfitQuiz.reveal.daily", "揭晓：正是{{who}}！今天出门特意挑了「{{hat}}」来搭配。", ("who", who), ("hat", hat)),
			_ => Tr.Get("outfitQuiz.reveal.fallback", "揭晓：这身造型的主人正是{{who}}，配着「{{hat}}」很有个人风格。", ("who", who), ("hat", hat))
		};
	}

	private static string BuildMasqueradeClue(string safeShirt, string safePants, string safeHat)
	{
		if (safeShirt.Length > 0 && safePants.Length > 0 && safeHat.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.clue.masqueradeFull",
				"星落餐吧换装舞会的聚光灯下，这位嘉宾身着「{{shirt}}」配「{{pants}}」，再搭一顶「{{hat}}」登台走秀。",
				("shirt", safeShirt),
				("pants", safePants),
				("hat", safeHat));
		}
		if (safeShirt.Length > 0 && safePants.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.clue.masqueradeClothes",
				"星落餐吧换装舞会的聚光灯下，这位嘉宾特意换上「{{shirt}}」配「{{pants}}」登台走秀。",
				("shirt", safeShirt),
				("pants", safePants));
		}
		return safeHat.Length > 0
			? Tr.Get("outfitQuiz.clue.masqueradeHat", "星落餐吧换装舞会的聚光灯下，这位嘉宾特意搭了一顶「{{hat}}」登台走秀。", ("hat", safeHat))
			: Tr.Get("outfitQuiz.clue.masqueradeGeneric", "星落餐吧换装舞会上的亮眼造型，走上舞台时赢得了一片喝彩。");
	}

	private static string BuildDailyStyleClue(string styleLabel, string safeShirt, string safePants, string safeHat)
	{
		if (safeShirt.Length > 0 && safePants.Length > 0)
		{
			if (styleLabel.Length > 0 && safeHat.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.clue.dailyFull",
					"今天走的是「{{style}}」，穿着「{{shirt}}」配「{{pants}}」，还搭了一件「{{hat}}」。",
					("style", styleLabel),
					("shirt", safeShirt),
					("pants", safePants),
					("hat", safeHat));
			}
			if (safeHat.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.clue.dailyClothesHat",
					"今天换上了「{{shirt}}」配「{{pants}}」，再搭一件「{{hat}}」，在镇上格外显眼。",
					("shirt", safeShirt),
					("pants", safePants),
					("hat", safeHat));
			}
			if (styleLabel.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.clue.dailyStyleClothes",
					"今天走的是「{{style}}」，换上了「{{shirt}}」配「{{pants}}」，和气质格外合拍。",
					("style", styleLabel),
					("shirt", safeShirt),
					("pants", safePants));
			}
			return Tr.Get(
				"outfitQuiz.clue.dailyClothes",
				"今天特意换上了「{{shirt}}」配「{{pants}}」，路过的乡邻一眼就注意到了。",
				("shirt", safeShirt),
				("pants", safePants));
		}

		if (styleLabel.Length > 0 && safeHat.Length > 0)
		{
			return Tr.Get("outfitQuiz.clue.dailyStyleHat", "今天走的是「{{style}}」，头顶那件「{{hat}}」在镇上很显眼。", ("style", styleLabel), ("hat", safeHat));
		}
		if (safeHat.Length > 0)
		{
			return Tr.Get("outfitQuiz.clue.dailyHat", "今天出门特意换上了「{{hat}}」，路过的乡邻一眼就注意到了。", ("hat", safeHat));
		}
		if (styleLabel.Length > 0)
		{
			return Tr.Get("outfitQuiz.clue.dailyStyle", "今天走的是「{{style}}」，和这位居民平时的气质格外合拍。", ("style", styleLabel));
		}
		return Tr.Get("outfitQuiz.clue.dailyGeneric", "今天在镇上换了身新配饰，细看剪影轮廓就能看出端倪。");
	}

	private static string BuildFallbackStyleClue(string styleLabel, string safeShirt, string safePants, string safeHat)
	{
		if (safeShirt.Length > 0 && safePants.Length > 0)
		{
			if (safeHat.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.clue.fallbackFull",
					"衣橱里常备「{{shirt}}」配「{{pants}}」，再搭一件「{{hat}}」，结合站姿剪影猜猜是谁？",
					("shirt", safeShirt),
					("pants", safePants),
					("hat", safeHat));
			}
			return Tr.Get(
				"outfitQuiz.clue.fallbackClothes",
				"偏爱用「{{shirt}}」配「{{pants}}」出门，结合剪影猜猜这位居民是谁？",
				("shirt", safeShirt),
				("pants", safePants));
		}

		if (styleLabel.Length > 0 && safeHat.Length > 0)
		{
			return Tr.Get("outfitQuiz.clue.fallbackStyleHat", "偏爱「{{style}}」的穿搭习惯，常把「{{hat}}」当成心头好。", ("style", styleLabel), ("hat", safeHat));
		}
		if (safeHat.Length > 0)
		{
			return Tr.Get("outfitQuiz.clue.fallbackHat", "衣橱里常备着这件「{{hat}}」，结合站姿剪影猜猜是谁？", ("hat", safeHat));
		}
		return Tr.Get("outfitQuiz.clue.fallbackGeneric", "这身行头藏着主人的小习惯，对照剪影与配件条仔细瞧瞧吧。");
	}

	private static string ResolveSafeItemClueName(
		string? rawLabel,
		OutfitQuizCandidate subject,
		IReadOnlyList<string>? forbiddenTokens = null)
	{
		string clean = CleanHatLabelOrEmpty(rawLabel);
		if (clean.Length == 0)
		{
			return "";
		}
		if (ContainsNameToken(clean, subject.NpcName) || ContainsNameToken(clean, subject.DisplayName))
		{
			return "";
		}
		if (!string.IsNullOrWhiteSpace(subject.BorrowedFromNpc) && ContainsNameToken(clean, subject.BorrowedFromNpc))
		{
			return "";
		}
		if (!string.IsNullOrWhiteSpace(subject.BorrowedFromDisplay) && ContainsNameToken(clean, subject.BorrowedFromDisplay))
		{
			return "";
		}
		if (ContainsAnyForbiddenToken(clean, forbiddenTokens))
		{
			return "";
		}
		return clean;
	}

	private static string ResolveDisplayHatName(string? hatName, string? hatId)
	{
		string clean = CleanHatLabelOrEmpty(hatName);
		if (clean.Length > 0)
		{
			return clean;
		}
		return Tr.Get("outfitQuiz.item.defaultHat", "招牌帽饰");
	}

	private static string CleanHatLabelOrEmpty(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (cleaned.Length == 0 || ContainsRawItemId(cleaned))
		{
			return "";
		}
		return cleaned;
	}

	/// <summary>校验单条开题线索是否安全无剧透（拦截主角名、原主人名、全镇禁用人名、原始 ID 与互借剧透词）。</summary>
	public static bool TryCleanSafeClue(
		string? raw,
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		IReadOnlyList<string>? forbiddenTokens,
		out string cleaned)
	{
		cleaned = "";
		if (subject == null || string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		string text = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (text.Length < 4 || HasSpoilerLeak(text, subject, isBorrowedTrick) || ContainsAnyForbiddenToken(text, forbiddenTokens))
		{
			return false;
		}
		cleaned = text;
		return true;
	}

	private static bool TryCleanSafeClue(string? raw, OutfitQuizCandidate subject, bool isBorrowedTrick, out string cleaned)
		=> TryCleanSafeClue(raw, subject, isBorrowedTrick, forbiddenTokens: null, out cleaned);

	private static string? LookupAiClue(IReadOnlyDictionary<string, string>? aiClues, string npcName)
	{
		if (aiClues == null || aiClues.Count == 0 || string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		if (aiClues.TryGetValue(npcName, out string? direct) && !string.IsNullOrWhiteSpace(direct))
		{
			return direct;
		}
		foreach (KeyValuePair<string, string> kv in aiClues)
		{
			if (string.Equals(kv.Key, npcName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
			{
				return kv.Value;
			}
		}
		return null;
	}

	private static bool ContainsRawItemId(string text)
	{
		for (int i = 0; i < RawItemPrefixes.Length; i++)
		{
			if (text.Contains(RawItemPrefixes[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsBorrowedSpoilerTerm(string text)
	{
		for (int i = 0; i < BorrowedSpoilerSubstrings.Length; i++)
		{
			if (text.Contains(BorrowedSpoilerSubstrings[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		for (int i = 0; i < BorrowedSpoilerWholeWords.Length; i++)
		{
			if (ContainsToken(text, BorrowedSpoilerWholeWords[i]))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsNameToken(string text, string? token)
	{
		if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(token))
		{
			return false;
		}
		string trimmed = token.Trim();
		if (trimmed.Length == 0)
		{
			return false;
		}
		if (!IsAllAsciiAlphaNumeric(trimmed))
		{
			return text.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		bool allowPossessiveS = !trimmed.EndsWith("s", StringComparison.OrdinalIgnoreCase);
		int idx = 0;
		while (idx <= text.Length - trimmed.Length)
		{
			int hit = text.IndexOf(trimmed, idx, StringComparison.OrdinalIgnoreCase);
			if (hit < 0)
			{
				return false;
			}
			bool leftOk = hit == 0 || !IsAsciiAlphaNumeric(text[hit - 1]);
			int after = hit + trimmed.Length;
			bool rightOk = after >= text.Length
				|| !IsAsciiAlphaNumeric(text[after])
				|| (allowPossessiveS
					&& (text[after] == 's' || text[after] == 'S')
					&& (after + 1 >= text.Length || !IsAsciiAlphaNumeric(text[after + 1])));
			if (leftOk && rightOk)
			{
				return true;
			}
			idx = hit + 1;
		}
		return false;
	}

	private static bool ContainsToken(string text, string? token)
	{
		if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(token))
		{
			return false;
		}
		string trimmed = token.Trim();
		if (trimmed.Length == 0)
		{
			return false;
		}
		if (!IsAllAsciiAlphaNumeric(trimmed))
		{
			return text.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0;
		}

		int idx = 0;
		while (idx <= text.Length - trimmed.Length)
		{
			int hit = text.IndexOf(trimmed, idx, StringComparison.OrdinalIgnoreCase);
			if (hit < 0)
			{
				return false;
			}
			bool leftOk = hit == 0 || !IsAsciiAlphaNumeric(text[hit - 1]);
			int after = hit + trimmed.Length;
			bool rightOk = after >= text.Length || !IsAsciiAlphaNumeric(text[after]);
			if (leftOk && rightOk)
			{
				return true;
			}
			idx = hit + 1;
		}
		return false;
	}

	private static bool IsAllAsciiAlphaNumeric(string s)
	{
		for (int i = 0; i < s.Length; i++)
		{
			if (!IsAsciiAlphaNumeric(s[i]))
			{
				return false;
			}
		}
		return s.Length > 0;
	}

	private static bool IsAsciiAlphaNumeric(char c)
		=> (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');

	private static void AddUniqueName(List<string> list, HashSet<string> set, string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return;
		}
		string trimmed = name.Trim();
		if (set.Add(trimmed))
		{
			list.Add(trimmed);
		}
	}

	private static string ResolveCanonical(List<string> universe, string raw)
	{
		string trimmed = raw.Trim();
		for (int i = 0; i < universe.Count; i++)
		{
			if (string.Equals(universe[i], trimmed, StringComparison.OrdinalIgnoreCase))
			{
				return universe[i];
			}
		}
		return trimmed;
	}

	private static void Shuffle<T>(IList<T> items, Random rng)
	{
		for (int i = items.Count - 1; i > 0; i--)
		{
			int j = rng.Next(i + 1);
			(items[i], items[j]) = (items[j], items[i]);
		}
	}
}
