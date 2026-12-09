using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AISV.Core.Dialogue;
using AISV.Core.Looks;
using AISV.Core.Persona;
using AISV.Core.Text;

namespace AISV.Core.Romance;

public enum FormalVenueId
{
	SaloonBilliards = 0,
	BeachSunset = 1,
	WoodsPicnic = 2,
	RainyMuseum = 3,
	IslandGetaway = 4
}

public enum DateAct
{
	Icebreaker = 0,
	PropInteraction = 1,
	Monologue = 2,
	Completed = 3
}

public enum DateGrade
{
	B = 0,
	A = 1,
	S = 2
}

public enum ProposalBranch
{
	Sweet = 0,
	JealousUltimatum = 1,
	DesperatePlea = 2
}

public enum ProposalIntent
{
	Accept = 0,
	Decline = 1,
	Unclear = 2
}

public enum PersonalityArchetype
{
	GentleWarm = 0,
	EnergeticPlayful = 1,
	ArtisticDreamy = 2,
	ShyReserved = 3,
	MatureSteady = 4
}

/// <summary>正式约会中的单轮演出记录。</summary>
public sealed class FormalDateTurn
{
	public DateAct Act { get; set; }

	public string PlayerInput { get; set; } = "";

	public string NpcLine { get; set; } = "";

	public string Emotion { get; set; } = Dialogue.Emotion.Neutral;

	public int ScoreDelta { get; set; }

	public string ActionNote { get; set; } = "";
}

/// <summary>单次三幕式正式约会的运行状态。</summary>
public sealed class FormalDateSession
{
	public string SessionId { get; set; } = "";

	public string NpcName { get; set; } = "";

	public string NpcDisplay { get; set; } = "";

	public FormalVenueId Venue { get; set; }

	public DateAct Act { get; set; } = DateAct.Icebreaker;

	public int Score { get; set; } = FormalDateRules.InitialScore;

	public DateGrade Grade => FormalDateRules.ComputeGrade(Score);

	public string MemoryBrief { get; set; } = "";

	public List<FormalDateTurn> Turns { get; set; } = new List<FormalDateTurn>();

	public string Emotion { get; set; } = Dialogue.Emotion.Neutral;

	public string PlayerHighlightQuote { get; set; } = "";

	public string AiCaption { get; set; } = "";

	public int StartTimeOfDay { get; set; } = 1800;

	public int Day { get; set; } = 1;

	public string Season { get; set; } = "spring";

	public int Year { get; set; } = 1;
}

/// <summary>单幕解析结果（包含离线兜底标记与下一幕状态）。</summary>
public sealed class FormalDateActOutcome
{
	public string Says { get; set; } = "";

	public string Emotion { get; set; } = Dialogue.Emotion.Neutral;

	public int ScoreDelta { get; set; }

	public string PropNote { get; set; } = "";

	public string Caption { get; set; } = "";

	public bool UsedFallback { get; set; }

	public DateAct CompletedAct { get; set; }

	public DateAct NextAct { get; set; }
}

/// <summary>三幕式正式约会核心规则、记忆简报构建、提示词与离线兜底解析。</summary>
public static class FormalDateRules
{
	public const int CooldownDays = 7;

	public const int StartCurfewTime = 2330;

	public const int ForceWrapTime = 2540;

	public const int MaxMemoryBriefChars = 520;

	public const int MaxPolaroidCaptionChars = 15;

	public const int InitialScore = 55;

	public const int GradeSThreshold = 88;

	public const int GradeAThreshold = 72;

	private const int MaxNpcLineChars = 220;

	private const int MaxPlayerQuoteChars = 64;

	public static bool IsOnCooldown(int lastDateDay, int today)
	{
		return lastDateDay > 0 && today >= lastDateDay && today - lastDateDay < CooldownDays;
	}

	public static int CooldownDaysRemaining(int lastDateDay, int today)
	{
		if (!IsOnCooldown(lastDateDay, today))
		{
			return 0;
		}
		return CooldownDays - (today - lastDateDay);
	}

	public static bool CanStartAtTime(int timeOfDay) => timeOfDay >= 600 && timeOfDay < StartCurfewTime;

	public static bool ShouldAutoWrap(int timeOfDay) => timeOfDay >= ForceWrapTime;

	public static DateGrade ComputeGrade(int score) =>
		score >= GradeSThreshold ? DateGrade.S : score >= GradeAThreshold ? DateGrade.A : DateGrade.B;

	/// <summary>约会穿搭符合对方心愿时的评分加成比例（+15%）。</summary>
	public const double DressBonusRate = 0.15;

	/// <summary>约会穿搭匹配加分纯函数：命中时在基础分上加 15%（至少 +1），封顶 100 分。</summary>
	public static int ApplyDressBonus(int baseScore, bool matched)
	{
		int clamped = Math.Clamp(baseScore, 0, 100);
		if (!matched || clamped <= 0)
		{
			return clamped;
		}
		int bonus = Math.Max(1, (int)Math.Round(clamped * DressBonusRate, MidpointRounding.AwayFromZero));
		return Math.Clamp(clamped + bonus, 0, 100);
	}

	/// <summary>计算穿搭匹配带来的实际增量分。</summary>
	public static int ComputeDressBonusDelta(int baseScore, bool matched) =>
		ApplyDressBonus(baseScore, matched) - Math.Clamp(baseScore, 0, 100);

	private readonly record struct DressWishSpec(string Keyword, string ColorTag, string AccessoryHint, string DisplayPrompt);

	private static DressWishSpec ResolveDressWish(FormalVenueId venue, int pick) => (venue, pick & 1) switch
	{
		(FormalVenueId.SaloonBilliards, 0) => new("红", "红", "帽子", Tr.Get("date.dress.saloon.red", "今晚去餐吧打台球，穿点红色系或者戴顶酷一点的帽子来怎么样？")),
		(FormalVenueId.SaloonBilliards, _) => new("夹克", "黑", "礼帽", Tr.Get("date.dress.saloon.dark", "餐吧灯光偏暖，穿深色系或者带点复古配饰会特别衬今晚的气氛。")),
		(FormalVenueId.BeachSunset, 0) => new("度假", "蓝", "草帽", Tr.Get("date.dress.beach.breeze", "海边日落风挺轻的，穿蓝色系或者戴顶草帽来赴约吧？")),
		(FormalVenueId.BeachSunset, _) => new("清爽", "白", "墨镜", Tr.Get("date.dress.beach.white", "去栈桥看晚霞的话，穿浅白清爽点的衣服或配副墨镜一定很好看。")),
		(FormalVenueId.WoodsPicnic, 0) => new("田园", "绿", "草帽", Tr.Get("date.dress.woods.green", "秘密森林满眼都是青苔和树影，穿绿色系或田园风来野餐很搭呢。")),
		(FormalVenueId.WoodsPicnic, _) => new("复古", "棕", "蝴蝶结", Tr.Get("date.dress.woods.warm", "林子里有点微凉，穿暖棕色系或者别个小发饰来野餐吧。")),
		(FormalVenueId.RainyMuseum, 0) => new("礼服", "蓝", "帽子", Tr.Get("date.dress.museum.classic", "雨天逛博物馆很有文艺感，穿得利落些或搭一点蓝调服饰怎么样？")),
		(FormalVenueId.RainyMuseum, _) => new("复古", "紫", "眼镜", Tr.Get("date.dress.museum.retro", "听说雨天和复古色最配，穿紫色系或带点书卷气的小配饰来吧。")),
		(FormalVenueId.IslandGetaway, 0) => new("度假", "黄", "草帽", Tr.Get("date.dress.island.tropical", "去姜岛海湾度假啦！换上度假风、亮黄色系或者戴顶草帽来吧。")),
		(FormalVenueId.IslandGetaway, _) => new("泳装", "粉", "扶桑", Tr.Get("date.dress.island.floral", "海岛阳光那么足，穿轻快泳装、花饰或粉色系来最有度假感。")),
		_ => new("度假", "蓝", "草帽", Tr.Get("date.dress.beach.breeze", "海边日落风挺轻的，穿蓝色系或者戴顶草帽来赴约吧？"))
	};

	/// <summary>按约会对象、场地与确定性种子从默认穿搭愿望候选池中挑选一条约会穿搭心愿。</summary>
	public static DateDressRequest PickDressRequest(string npcName, FormalVenueId venue, int seed, int targetDay)
	{
		string cleanNpc = (npcName ?? "").Trim();
		int hash = unchecked(seed * 397);
		for (int i = 0; i < cleanNpc.Length; i++)
		{
			hash = unchecked(hash * 31 + char.ToLowerInvariant(cleanNpc[i]));
		}
		DressWishSpec chosen = ResolveDressWish(venue, (int)((uint)hash % 2u));
		return new DateDressRequest
		{
			NpcName = cleanNpc,
			Keyword = chosen.Keyword,
			ColorTag = chosen.ColorTag,
			AccessoryHint = chosen.AccessoryHint,
			TargetDay = Math.Max(0, targetDay),
			DisplayPrompt = chosen.DisplayPrompt,
			Sent = false
		};
	}

	public static string VenueLocationId(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => "Saloon",
		FormalVenueId.BeachSunset => "Beach",
		FormalVenueId.WoodsPicnic => "Woods",
		FormalVenueId.RainyMuseum => "ArchaeologyHouse",
		FormalVenueId.IslandGetaway => "IslandSouth",
		_ => "Beach"
	};

	public static string VenueTitle(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => Tr.Get("date.venue.saloonBilliards", "星落餐吧台球夜"),
		FormalVenueId.BeachSunset => Tr.Get("date.venue.beachSunset", "海边日落栈桥"),
		FormalVenueId.WoodsPicnic => Tr.Get("date.venue.woodsPicnic", "秘密森林野餐"),
		FormalVenueId.RainyMuseum => Tr.Get("date.venue.rainyMuseum", "雨天博物馆漫步"),
		FormalVenueId.IslandGetaway => Tr.Get("date.venue.islandGetaway", "姜岛海湾度假"),
		_ => Tr.Get("date.venue.beachSunset", "海边日落栈桥")
	};

	public static string VenuePropDescription(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => Tr.Get("date.prop.saloon", "台球桌上的最后一颗彩球与暖黄吊灯"),
		FormalVenueId.BeachSunset => Tr.Get("date.prop.beach", "木栈桥边泛着余晖的海浪与一只漂流瓶"),
		FormalVenueId.WoodsPicnic => Tr.Get("date.prop.woods", "铺在青苔草地上的野餐布与老大师石像"),
		FormalVenueId.RainyMuseum => Tr.Get("date.prop.museum", "雨点轻敲的长窗与玻璃展柜里陈列的古物"),
		FormalVenueId.IslandGetaway => Tr.Get("date.prop.island", "摇曳的棕榈叶下串起的贝壳风铃"),
		_ => Tr.Get("date.prop.beach", "木栈桥边泛着余晖的海浪与一只漂流瓶")
	};

	public static string DefaultVenueCaption(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => Tr.Get("date.caption.saloonBilliards", "餐吧暖灯台球夜"),
		FormalVenueId.BeachSunset => Tr.Get("date.caption.beachSunset", "暮色海风与栈桥"),
		FormalVenueId.WoodsPicnic => Tr.Get("date.caption.woodsPicnic", "林间微风野餐时"),
		FormalVenueId.RainyMuseum => Tr.Get("date.caption.rainyMuseum", "雨声古物伴身旁"),
		FormalVenueId.IslandGetaway => Tr.Get("date.caption.islandGetaway", "椰风海浪好时光"),
		_ => Tr.Get("date.caption.beachSunset", "暮色海风与栈桥")
	};

	/// <summary>
	/// 合成近 14 天礼物、共同经历与博物馆真实捐赠藏品（仅 RainyMuseum）的记忆简报，严格控制在 <= 520 字。
	/// </summary>
	public static string BuildMemoryBrief(
		FormalVenueId venue,
		string npcDisplay,
		IReadOnlyList<string>? recentGifts,
		IReadOnlyList<string>? recentLedger,
		IReadOnlyList<string>? donatedArtifacts)
	{
		string display = CleanSegment(npcDisplay, 24);
		if (display.Length == 0)
		{
			display = "Ta";
		}

		StringBuilder sb = new StringBuilder(MaxMemoryBriefChars);
		AppendPart(sb, $"[约会] {display} | {VenuePromptName(venue)}", MaxMemoryBriefChars);

		List<string> gifts = CleanList(recentGifts, 5, 36);
		if (gifts.Count > 0)
		{
			AppendSection(sb, "\n近14日赠礼: ", gifts, "、", MaxMemoryBriefChars);
		}

		List<string> ledger = CleanList(recentLedger, 5, 72);
		if (ledger.Count > 0)
		{
			AppendSection(sb, "\n共同经历: ", ledger, "; ", MaxMemoryBriefChars);
		}

		if (venue == FormalVenueId.RainyMuseum)
		{
			List<string> artifacts = CleanList(donatedArtifacts, 6, 40);
			if (artifacts.Count > 0)
			{
				AppendSection(sb, "\n已捐赠馆藏: ", artifacts, "、", MaxMemoryBriefChars);
			}
		}

		string text = sb.ToString().Trim();
		return text.Length <= MaxMemoryBriefChars ? text : HardCut(text, MaxMemoryBriefChars);
	}

	public static string BuildActPrompt(FormalDateSession session, string? playerInput) =>
		BuildActPrompt(session, playerInput, null);

	public static string BuildActPrompt(FormalDateSession session, string? playerInput, string? language)
	{
		ArgumentNullException.ThrowIfNull(session);
		string rawNpc = string.IsNullOrWhiteSpace(session.NpcDisplay) ? session.NpcName : session.NpcDisplay;
		string npc = CleanSegment(rawNpc, 24);
		if (npc.Length == 0)
		{
			npc = "Villager";
		}
		string lang = CleanSegment(language, 40);
		if (lang.Length == 0)
		{
			lang = "Chinese (中文)";
		}
		string cleanInput = SanitizePromptSegment(playerInput, 180);
		string actTask = session.Act switch
		{
			DateAct.Icebreaker => "Act 1 (破冰寒暄): 自然开场并呼应当前约会场地气氛与过往记忆。",
			DateAct.PropInteraction => $"Act 2 (道具互动): 围绕场景关键物件「{VenuePropDescription(session.Venue)}」与玩家互动，回应玩家的举动或话语。",
			DateAct.Monologue => "Act 3 (夜色独白): 收束今晚的情绪，真诚表达与玩家相处的感受，并给出适合做拍立得照片题字的一句短句（<= 15 字）。",
			_ => "约会收尾: 温柔告别并记下今晚的美好瞬间。"
		};

		StringBuilder sb = new StringBuilder(900);
		sb.AppendLine($"You are {npc} in Stardew Valley on a formal date with the farmer.");
		sb.AppendLine($"Reply language: {lang}.");
		sb.AppendLine($"Venue: {VenuePromptName(session.Venue)} ({VenueLocationId(session.Venue)}).");
		sb.AppendLine($"Current stage: {actTask}");
		if (!string.IsNullOrWhiteSpace(session.MemoryBrief))
		{
			string mem = SanitizePromptBlock(session.MemoryBrief, MaxMemoryBriefChars);
			if (mem.Length > 0)
			{
				sb.AppendLine("<memory>");
				sb.AppendLine(mem);
				sb.AppendLine("</memory>");
			}
		}
		if (session.Turns.Count > 0)
		{
			sb.AppendLine("Recent beats:");
			foreach (FormalDateTurn turn in session.Turns.TakeLast(2))
			{
				if (!string.IsNullOrWhiteSpace(turn.PlayerInput))
				{
					sb.AppendLine($"- Farmer: <player_input>{SanitizePromptSegment(turn.PlayerInput, 80)}</player_input>");
				}
				if (!string.IsNullOrWhiteSpace(turn.NpcLine))
				{
					sb.AppendLine($"- {npc}: {SanitizePromptSegment(turn.NpcLine, 90)}");
				}
			}
		}
		if (cleanInput.Length > 0)
		{
			sb.AppendLine($"Farmer just said/did: <player_input>{cleanInput}</player_input>");
		}
		else
		{
			sb.AppendLine("Farmer is quietly looking at you with a warm smile.");
		}
		sb.AppendLine("Return ONLY strict JSON with fields:");
		sb.AppendLine("{\"says\":\"spoken line <= 180 chars\",\"feeling\":\"neutral|happy|love|shy|surprised|sad\",\"score_delta\":10,\"prop_note\":\"brief visual beat <= 40 chars\",\"caption\":\"polaroid caption <= 15 chars\"}");
		return sb.ToString().TrimEnd();
	}

	public static FormalDateActOutcome ParseActOrFallback(string? rawJson, FormalDateSession session, string? playerInput)
	{
		ArgumentNullException.ThrowIfNull(session);
		DateAct currentAct = session.Act;
		string cleanInput = CleanSegment(playerInput, 180);

		FormalDateActOutcome? parsed = TryParseActJson(rawJson, currentAct, session.Venue, session.NpcDisplay);
		FormalDateActOutcome outcome = parsed ?? BuildFallbackOutcome(currentAct, session.Venue, session.NpcDisplay, cleanInput);

		outcome.CompletedAct = currentAct;
		outcome.NextAct = NextAct(currentAct);

		session.Score = Math.Clamp(session.Score + outcome.ScoreDelta, 0, 100);
		session.Emotion = Dialogue.Emotion.Normalize(outcome.Emotion);
		if (cleanInput.Length > 0 && cleanInput.Length >= session.PlayerHighlightQuote.Length)
		{
			session.PlayerHighlightQuote = HardCut(cleanInput, MaxPlayerQuoteChars);
		}
		if (!string.IsNullOrWhiteSpace(outcome.Caption))
		{
			session.AiCaption = TrimCaption(outcome.Caption, session.Venue, session.NpcDisplay);
		}
		else if (outcome.NextAct == DateAct.Completed && string.IsNullOrWhiteSpace(session.AiCaption))
		{
			session.AiCaption = TrimCaption(null, session.Venue, session.NpcDisplay);
		}

		session.Turns.Add(new FormalDateTurn
		{
			Act = currentAct,
			PlayerInput = cleanInput,
			NpcLine = outcome.Says,
			Emotion = outcome.Emotion,
			ScoreDelta = outcome.ScoreDelta,
			ActionNote = outcome.PropNote
		});

		session.Act = outcome.NextAct;
		return outcome;
	}

	public static string TrimCaption(string? raw, FormalVenueId venue, string? npcDisplay)
	{
		string cleaned = TrimCaptionOrEmpty(raw);
		if (cleaned.Length > 0)
		{
			return cleaned;
		}
		string fallback = TrimCaptionOrEmpty(DefaultVenueCaption(venue));
		return fallback.Length > 0 ? fallback : SafeSlice(DefaultVenueCaption(venue), MaxPolaroidCaptionChars);
	}

	internal static string TrimCaptionOrEmpty(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string gameClean = TextTools.CleanForGame(raw);
		string normalized = Regex.Replace(gameClean.Trim(), @"\s+", " ")
			.Trim('"', '“', '”', '「', '」', '『', '』', '《', '》', '.', '。', '!', '！');
		if (normalized.Length == 0)
		{
			return "";
		}
		return SafeSlice(normalized, MaxPolaroidCaptionChars).TrimEnd();
	}

	private static DateAct NextAct(DateAct current) => current switch
	{
		DateAct.Icebreaker => DateAct.PropInteraction,
		DateAct.PropInteraction => DateAct.Monologue,
		DateAct.Monologue => DateAct.Completed,
		_ => DateAct.Completed
	};

	private static FormalDateActOutcome? TryParseActJson(string? rawJson, DateAct act, FormalVenueId venue, string npcDisplay)
	{
		if (string.IsNullOrWhiteSpace(rawJson))
		{
			return null;
		}
		try
		{
			string cleaned = JsonCleaner.Clean(rawJson);
			using JsonDocument doc = JsonDocument.Parse(cleaned);
			JsonElement root = doc.RootElement;
			if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
			{
				root = root[0];
			}
			if (root.ValueKind != JsonValueKind.Object)
			{
				return null;
			}
			string says = ReadString(root, "says");
			string cleanSays = TextTools.CleanForGame(DialogueGuard.Clean(TextTools.StripStage(says)));
			if (string.IsNullOrWhiteSpace(cleanSays))
			{
				return null;
			}
			string emotion = Dialogue.Emotion.Normalize(ReadString(root, "feeling"));
			int delta = ReadInt(root, "score_delta", 12);
			delta = Math.Clamp(delta, -10, 20);
			string propNote = CleanSegment(TextTools.CleanForGame(ReadString(root, "prop_note")), 60);
			if (propNote.Length == 0)
			{
				propNote = CleanSegment(TextTools.CleanForGame(VenuePropDescription(venue)), 60);
			}
			string rawCaption = ReadString(root, "caption");
			string caption = TrimCaptionOrEmpty(rawCaption);

			return new FormalDateActOutcome
			{
				Says = TextTools.Truncate(cleanSays, MaxNpcLineChars),
				Emotion = emotion,
				ScoreDelta = delta,
				PropNote = propNote,
				Caption = caption,
				UsedFallback = false,
				CompletedAct = act,
				NextAct = NextAct(act)
			};
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private static FormalDateActOutcome BuildFallbackOutcome(DateAct act, FormalVenueId venue, string npcDisplay, string playerInput)
	{
		bool engaged = !string.IsNullOrWhiteSpace(playerInput);
		int delta = engaged ? 8 : 5;
		string emotion = act switch
		{
			DateAct.Icebreaker => "happy",
			DateAct.PropInteraction => engaged ? "love" : "happy",
			DateAct.Monologue => "love",
			_ => "happy"
		};

		string says = (venue, act) switch
		{
			(FormalVenueId.SaloonBilliards, DateAct.Icebreaker) => Tr.Get("date.fallback.saloon.act1", "餐吧今晚的灯光刚好，挑一根顺手的球杆，我们轻松打一局吧。"),
			(FormalVenueId.SaloonBilliards, DateAct.PropInteraction) => Tr.Get("date.fallback.saloon.act2", "这一杆的走位真漂亮，看来你平时没少留意分寸呢。"),
			(FormalVenueId.SaloonBilliards, _) => Tr.Get("date.fallback.saloon.act3", "喧闹的酒馆里，只有和你靠在一起时心里最踏实。"),

			(FormalVenueId.BeachSunset, DateAct.Icebreaker) => Tr.Get("date.fallback.beach.act1", "海风吹过来的时候，我就在想你什么时候会走到我身边。"),
			(FormalVenueId.BeachSunset, DateAct.PropInteraction) => Tr.Get("date.fallback.beach.act2", "你看浪花推上来的漂流瓶，像是替大海收下了我们今晚的心愿。"),
			(FormalVenueId.BeachSunset, _) => Tr.Get("date.fallback.beach.act3", "晚霞很快会沉进海平线，但我想把这一刻的金色多留一会儿。"),

			(FormalVenueId.WoodsPicnic, DateAct.Icebreaker) => Tr.Get("date.fallback.woods.act1", "林子里的空气带着青苔味，坐到野餐布上来，我准备了热茶。"),
			(FormalVenueId.WoodsPicnic, DateAct.PropInteraction) => Tr.Get("date.fallback.woods.act2", "树梢的雀鸟好像也在偷听我们说话，连风声都放轻了。"),
			(FormalVenueId.WoodsPicnic, _) => Tr.Get("date.fallback.woods.act3", "只要和你待在这样安静的角落，一整天的疲惫都会散掉。"),

			(FormalVenueId.RainyMuseum, DateAct.Icebreaker) => Tr.Get("date.fallback.museum.act1", "外面下着雨，博物馆里却暖烘烘的，正好慢慢走一遍这些展柜。"),
			(FormalVenueId.RainyMuseum, DateAct.PropInteraction) => Tr.Get("date.fallback.museum.act2", "想到这些旧物大多是你亲手找回来的，它们仿佛都有了温度。"),
			(FormalVenueId.RainyMuseum, _) => Tr.Get("date.fallback.museum.act3", "雨点打在玻璃窗上的声音很好听，希望以后每个雨天都能这样陪着你。"),

			(FormalVenueId.IslandGetaway, DateAct.Icebreaker) => Tr.Get("date.fallback.island.act1", "海风里全是大海和椰子的味道，难得抛开农活好好放松一下。"),
			(FormalVenueId.IslandGetaway, DateAct.PropInteraction) => Tr.Get("date.fallback.island.act2", "贝壳风铃在风里响起来的时候，感觉时间也跟着慢了半拍。"),
			(FormalVenueId.IslandGetaway, _) => Tr.Get("date.fallback.island.act3", "即使走得再远，只要回头能看见你，这里就是最好的归处。"),

			_ => Tr.Get("date.fallback.beach.act3", "晚霞很快会沉进海平线，但我想把这一刻的金色多留一会儿。")
		};

		return new FormalDateActOutcome
		{
			Says = TextTools.Truncate(TextTools.CleanForGame(says), MaxNpcLineChars),
			Emotion = emotion,
			ScoreDelta = delta,
			PropNote = CleanSegment(TextTools.CleanForGame(VenuePropDescription(venue)), 60),
			Caption = "",
			UsedFallback = true,
			CompletedAct = act,
			NextAct = NextAct(act)
		};
	}

	private static string VenuePromptName(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => "Stardrop Saloon Billiards",
		FormalVenueId.BeachSunset => "Pelican Beach Sunset Pier",
		FormalVenueId.WoodsPicnic => "Secret Woods Picnic",
		FormalVenueId.RainyMuseum => "Rainy Archaeology Museum",
		FormalVenueId.IslandGetaway => "Ginger Island Bay",
		_ => "Pelican Beach Sunset Pier"
	};

	internal static string ReadString(JsonElement root, string prop)
	{
		foreach (JsonProperty p in root.EnumerateObject())
		{
			if (p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
			{
				return p.Value.GetString()?.Trim() ?? "";
			}
		}
		return "";
	}

	internal static int ReadInt(JsonElement root, string prop, int fallback)
	{
		foreach (JsonProperty p in root.EnumerateObject())
		{
			if (!p.Name.Equals(prop, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int v))
			{
				return v;
			}
			if (p.Value.ValueKind == JsonValueKind.String && int.TryParse(p.Value.GetString(), out int sv))
			{
				return sv;
			}
		}
		return fallback;
	}

	internal static string CleanSegment(string? text, int maxChars)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		string s = Regex.Replace(text.Trim(), @"\s+", " ");
		return SafeSlice(s, maxChars).TrimEnd();
	}

	internal static string SanitizePromptSegment(string? text, int maxChars)
	{
		string s = CleanSegment(text, maxChars);
		if (s.Length == 0)
		{
			return "";
		}
		s = s.Replace("\"", "'").Replace("<", "").Replace(">", "");
		return SafeSlice(s.Trim(), maxChars).TrimEnd();
	}

	internal static string SanitizePromptBlock(string? text, int maxChars)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return "";
		}
		string s = text.Trim().Replace("<", "").Replace(">", "");
		return s.Length <= maxChars ? s : HardCut(s, maxChars);
	}

	public static string SafeSlice(string text, int maxChars)
	{
		if (maxChars <= 0 || string.IsNullOrEmpty(text))
		{
			return "";
		}
		if (text.Length <= maxChars)
		{
			return text;
		}
		int cut = maxChars;
		if (char.IsHighSurrogate(text[cut - 1]))
		{
			cut--;
		}
		return cut <= 0 ? "" : text[..cut];
	}

	private static List<string> CleanList(IReadOnlyList<string>? items, int maxItems, int maxItemChars)
	{
		List<string> result = new List<string>();
		if (items == null)
		{
			return result;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string raw in items)
		{
			string clean = CleanSegment(raw, maxItemChars);
			if (clean.Length > 0 && seen.Add(clean))
			{
				result.Add(clean);
				if (result.Count >= maxItems)
				{
					break;
				}
			}
		}
		return result;
	}

	private static void AppendPart(StringBuilder sb, string text, int cap)
	{
		if (sb.Length >= cap || string.IsNullOrEmpty(text))
		{
			return;
		}
		int remain = cap - sb.Length;
		sb.Append(text.Length <= remain ? text : HardCut(text, remain));
	}

	private static void AppendSection(StringBuilder sb, string label, List<string> items, string sep, int cap)
	{
		if (items.Count == 0 || sb.Length + label.Length >= cap)
		{
			return;
		}
		StringBuilder sec = new StringBuilder(label);
		bool addedAny = false;
		for (int i = 0; i < items.Count; i++)
		{
			string piece = (addedAny ? sep : "") + items[i];
			if (sb.Length + sec.Length + piece.Length <= cap)
			{
				sec.Append(piece);
				addedAny = true;
			}
			else
			{
				if (!addedAny)
				{
					int room = cap - sb.Length - sec.Length;
					if (room >= 4)
					{
						sec.Append(HardCut(items[i], room));
						addedAny = true;
					}
				}
				break;
			}
		}
		if (addedAny)
		{
			sb.Append(sec);
		}
	}

	internal static string HardCut(string text, int max)
	{
		if (max <= 0 || string.IsNullOrEmpty(text))
		{
			return "";
		}
		if (text.Length <= max)
		{
			return text;
		}
		if (max <= 3)
		{
			return SafeSlice(text, max);
		}
		return SafeSlice(text, max - 3).TrimEnd() + "...";
	}
}

/// <summary>反向求婚触发条件评估。</summary>
public sealed record ReverseProposalSituation
{
	public string NpcName { get; init; } = "";

	public int Age { get; init; }

	public bool Datable { get; init; } = true;

	public string? Personality { get; init; }

	public bool RoommateMarriage { get; init; }

	public bool ReverseProposalEnabled { get; init; } = true;

	public int Hearts { get; init; }

	public string Status { get; init; } = "none";

	public bool PlayerAlreadyEngagedOrMarried { get; init; }

	public int ADateCount { get; init; }

	public bool AlreadyProposed { get; init; }
}

/// <summary>修罗场分支与第三方闯入判定结果。</summary>
public readonly record struct ShurabaOutcome(ProposalBranch Branch, bool HasThirdPartyWalkIn);

/// <summary>AI 反向求婚剧本与离线兜底内容。</summary>
public sealed class ReverseProposalAiScript
{
	public string Says { get; set; } = "";

	public string Emotion { get; set; } = Dialogue.Emotion.Neutral;

	public string AcceptReply { get; set; } = "";

	public string DeclineReply { get; set; } = "";

	public string Caption { get; set; } = "";

	public bool UsedFallback { get; set; }
}

/// <summary>AI 反向求婚、前夜预告短信、修罗场分支与玩家自然语言回复意图的规则。</summary>
public static class ReverseProposalRules
{
	public const int RequiredHearts = 10;

	public const int RequiredADateCount = 2;

	public const double ConfirmConfidenceThreshold = 0.75;

	private static readonly string[] StrongAcceptPhrases =
	{
		"我愿意", "当然愿意", "我答应", "嫁给你", "娶你", "余生请多指教", "一辈子", "共度余生",
		"好呀", "好啊", "当然", "绝对答应", "yes, i do", "i do", "of course", "absolutely",
		"definitely", "marry me", "i accept", "forever", "with all my heart"
	};

	private static readonly string[] WeakAcceptTokens =
	{
		"愿意", "答应", "可以", "好吧", "行吧", "嗯嗯", "好的", "yes", "yeah", "yep", "sure", "ok", "okay", "accept"
	};

	private static readonly string[] StrongDeclinePhrases =
	{
		"我不能答应", "不能答应", "无法答应", "做不到", "我拒绝", "拒绝", "对不起", "抱歉",
		"还是做朋友", "做朋友吧", "永远做朋友", "一直做朋友", "只做朋友", "当朋友", "做普通朋友",
		"还没准备好", "不要结婚", "不要", "不行", "不可以", "不愿意", "不答应", "不接受", "不嫁", "不娶", "不想",
		"当然不", "绝对不", "肯定不", "才不", "才怪", "想得美", "做梦", "不可能", "怎么可能", "算了吧", "还是算了",
		"i cannot", "i can't", "can't marry", "cannot marry", "won't marry", "will not marry",
		"not ready", "just friends", "stay friends", "remain friends", "be friends", "only friends", "friends forever",
		"i decline", "i refuse", "sorry", "no way", "never", "don't want to", "do not want to", "don't want", "do not want",
		"of course not", "definitely not", "absolutely not", "certainly not", "surely not", "probably not",
		"not really", "not at all", "not a chance", "fat chance", "not happening",
		"no thanks", "no, thanks", "no thank you", "hard pass", "i'll pass",
		"as if", "in your dreams", "when pigs fly", "over my dead body", "just kidding", "only joking"
	};

	private static readonly string[] WeakDeclineTokens =
	{
		"算了", "先别", "别这样", "no", "nope", "nah", "decline", "refuse", "reject"
	};

	private static readonly string[] AmbiguousTokens =
	{
		"考虑", "想想", "再说", "不确定", "说不准", "也许", "可能", "大概", "等一下", "缓一缓",
		"要不要", "好不好", "行不行", "不知道", "没想好",
		"maybe", "perhaps", "might", "not sure", "uncertain", "think about", "don't know", "do not know", "later", "wait", "why not", "?", "？"
	};

	private static readonly string[] BenignDeclineIdioms =
	{
		"不要紧", "不要急", "不要慌", "不要客气", "不要害怕", "不要怕", "不要担心",
		"不需要", "不用谢", "不用客气", "不用担心", "不用怕",
		"不想拒绝", "不会拒绝", "不曾拒绝", "没拒绝", "不拒绝", "怎会拒绝", "怎么会拒绝", "哪会拒绝", "不会说不", "不忍心拒绝", "舍不得拒绝",
		"不想错过", "不想失去", "不想离开", "不想分开", "不想说再见", "不想和你分开", "不想让你伤心", "不想让你难过",
		"没有不愿意", "不是不愿意", "并不会拒绝", "不会不愿意", "不可能不愿意",
		"要不要", "好不好", "行不行"
	};

	private static readonly Regex BenignEnglishDeclineRegex = new Regex(
		@"\b(?:don't\s+worry|do\s+not\s+worry|no\s+worries|no\s+problem|no\s+doubt|no\s+hesitation|without\s+hesitation|(?:can't|cannot|won't|will\s+not|wouldn't|would\s+not|don't|do\s+not|never)\s+(?:say\s+no|refuse|decline|reject))\b",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex[] StrongDeclineRegexes =
	{
		new Regex(@"\bi\s+(?:don't|do\s+not)(?!\s+(?:know|mind|care|understand|remember|worry|hesitate|regret|refuse|decline))\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
		new Regex(@"\b(?:of\s+course|definitely|absolutely|certainly|surely|probably|hell|heck)\s*,?\s*not\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
		new Regex(@"\b(?:yeah|yes|sure|ok|okay)\s*,?\s*right\b(?!\s+now)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
		new Regex(@"\b(?:let's\s+)?(?:stay|remain|just\s+be|only\s+be)\s+friends(?:\s+forever)?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase),
		new Regex(@"(?:^|\s)/s(?:\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
		new Regex(@"(?:,|…|\.{2,})\s*not\s*[!.]*$", RegexOptions.Compiled | RegexOptions.IgnoreCase)
	};

	private static readonly Regex AsciiLeftNegationRegex = new Regex(
		@"\b(?:not|never|no|don't|do\s+not|didn't|did\s+not|won't|will\s+not|can't|cannot|couldn't|wouldn't|shouldn't|hardly|scarcely|barely)\b",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex AsciiRightNegationRegex = new Regex(
		@"^\s*,?\s*(?:not|no|never|n't|right\b(?!\s+now)|at\s+all|in\s+your\s+dreams|as\s+if)\b",
		RegexOptions.Compiled | RegexOptions.IgnoreCase);

	private static readonly Regex CjkLeftNegationRegex = new Regex(
		@"(?:不|没|没有|别|莫|非|不是|并非|绝不|绝对不|肯定不|当然不|才不|才不是|不会|不能|无法|没法|不可能|哪会|怎会|岂会)(?:太|很|会|能|想|愿|敢|好)?$",
		RegexOptions.Compiled);

	private static readonly Regex CjkRightNegationRegex = new Regex(
		@"^(?:不|不是|不会|不了|才怪|才不|个屁|个鬼|拉倒|算了|才对不起|是不可能)",
		RegexOptions.Compiled);

	private static readonly Dictionary<string, Regex> PhraseBoundaryRegexes = BuildPhraseRegexCache(
		StrongAcceptPhrases.Concat(WeakAcceptTokens).Concat(StrongDeclinePhrases).Concat(WeakDeclineTokens).Concat(AmbiguousTokens));

	private static readonly char[] ClauseSeparators = { ',', '，', '.', '。', '!', '！', '?', '？', ';', '；', '…', '\n' };

	public static bool CanTriggerReverseProposal(ReverseProposalSituation? s)
	{
		if (s == null || string.IsNullOrWhiteSpace(s.NpcName))
		{
			return false;
		}
		if (!ChildSafety.AgeAllowsRomance(s.NpcName, s.Age, s.Datable)
			|| ChildSafety.IsChildCoded(s.NpcName, s.Age, s.Personality))
		{
			return false;
		}
		if (string.Equals(s.NpcName.Trim(), "Krobus", StringComparison.OrdinalIgnoreCase) || s.RoommateMarriage)
		{
			return false;
		}
		if (!s.ReverseProposalEnabled || s.AlreadyProposed)
		{
			return false;
		}
		if (s.Hearts < RequiredHearts)
		{
			return false;
		}
		if (!string.Equals(s.Status?.Trim(), "dating", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (s.PlayerAlreadyEngagedOrMarried)
		{
			return false;
		}
		return s.ADateCount >= RequiredADateCount;
	}

	public static FormalVenueId SelectVenueForArchetype(PersonalityArchetype arch, bool islandUnlocked, bool isRaining) => arch switch
	{
		PersonalityArchetype.GentleWarm => FormalVenueId.WoodsPicnic,
		PersonalityArchetype.EnergeticPlayful => FormalVenueId.SaloonBilliards,
		PersonalityArchetype.ArtisticDreamy => isRaining ? FormalVenueId.RainyMuseum : FormalVenueId.BeachSunset,
		PersonalityArchetype.ShyReserved => FormalVenueId.RainyMuseum,
		PersonalityArchetype.MatureSteady => islandUnlocked ? FormalVenueId.IslandGetaway : FormalVenueId.BeachSunset,
		_ => FormalVenueId.BeachSunset
	};

	public static PersonalityArchetype InferArchetype(string? npcName, string? personality)
	{
		string name = (npcName ?? "").Trim();
		if (name.Equals("Haley", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Sam", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Alex", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Abigail", StringComparison.OrdinalIgnoreCase))
		{
			return PersonalityArchetype.EnergeticPlayful;
		}
		if (name.Equals("Leah", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Elliott", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Emily", StringComparison.OrdinalIgnoreCase))
		{
			return PersonalityArchetype.ArtisticDreamy;
		}
		if (name.Equals("Sebastian", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Maru", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Shane", StringComparison.OrdinalIgnoreCase))
		{
			return PersonalityArchetype.ShyReserved;
		}
		if (name.Equals("Harvey", StringComparison.OrdinalIgnoreCase))
		{
			return PersonalityArchetype.MatureSteady;
		}
		if (name.Equals("Penny", StringComparison.OrdinalIgnoreCase))
		{
			return PersonalityArchetype.GentleWarm;
		}

		string p = (personality ?? "").ToLowerInvariant();
		if (p.Contains("shy") || p.Contains("quiet") || p.Contains("introvert") || p.Contains("内向") || p.Contains("害羞") || p.Contains("寡言"))
		{
			return PersonalityArchetype.ShyReserved;
		}
		if (p.Contains("art") || p.Contains("poem") || p.Contains("dream") || p.Contains("画") || p.Contains("诗") || p.Contains("浪漫"))
		{
			return PersonalityArchetype.ArtisticDreamy;
		}
		if (p.Contains("playful") || p.Contains("energetic") || p.Contains("lively") || p.Contains("开朗") || p.Contains("活泼") || p.Contains("爱闹"))
		{
			return PersonalityArchetype.EnergeticPlayful;
		}
		if (p.Contains("mature") || p.Contains("steady") || p.Contains("calm") || p.Contains("稳重") || p.Contains("成熟"))
		{
			return PersonalityArchetype.MatureSteady;
		}
		return PersonalityArchetype.GentleWarm;
	}

	public static string BuildPreProposalSms(string npcDisplay, PersonalityArchetype arch, FormalVenueId venue)
	{
		string display = FormalDateRules.CleanSegment(npcDisplay, 24);
		if (display.Length == 0)
		{
			display = "Ta";
		}
		string venueName = FormalDateRules.VenueTitle(venue);
		return arch switch
		{
			PersonalityArchetype.GentleWarm => Tr.Get("date.sms.gentleWarm", "{{name}}：明天有空的话，我想约你去「{{venue}}」走走，有些心里话想当面告诉你。", ("name", display), ("venue", venueName)),
			PersonalityArchetype.EnergeticPlayful => Tr.Get("date.sms.energeticPlayful", "{{name}}：明晚别安排别的事啦！我在「{{venue}}」占好位置等你，有件超重要的大事要宣布！", ("name", display), ("venue", venueName)),
			PersonalityArchetype.ArtisticDreamy => Tr.Get("date.sms.artisticDreamy", "{{name}}：我好像终于把一直没写完的句子想明白了。明天在「{{venue}}」见一面，好吗？", ("name", display), ("venue", venueName)),
			PersonalityArchetype.ShyReserved => Tr.Get("date.sms.shyReserved", "{{name}}：……那个，明天方便来「{{venue}}」一下吗？不用太赶，我会在那里等你。", ("name", display), ("venue", venueName)),
			PersonalityArchetype.MatureSteady => Tr.Get("date.sms.matureSteady", "{{name}}：想认真和你聊一聊我们的未来。明天在「{{venue}}」见吧，我会提前过去。", ("name", display), ("venue", venueName)),
			_ => Tr.Get("date.sms.gentleWarm", "{{name}}：明天有空的话，我想约你去「{{venue}}」走走，有些心里话想当面告诉你。", ("name", display), ("venue", venueName))
		};
	}

	public static ShurabaOutcome EvaluateShurabaBranch(int otherDatingCount, bool caughtCheating, int seed, bool shurabaWalkInEnabled = true)
	{
		if (otherDatingCount <= 0 && !caughtCheating)
		{
			return new ShurabaOutcome(ProposalBranch.Sweet, false);
		}
		ProposalBranch branch = caughtCheating || otherDatingCount >= 2
			? ProposalBranch.JealousUltimatum
			: ProposalBranch.DesperatePlea;
		bool walkIn = shurabaWalkInEnabled && Math.Abs(seed % 100) < 25;
		return new ShurabaOutcome(branch, walkIn);
	}

	/// <summary>
	/// 解析玩家对反向求婚的自由文本答复；只要置信度 &lt; 0.75 或意图不明确，NeedsSecondaryConfirm 必须为 true，防止误订婚。
	/// </summary>
	public static (ProposalIntent Intent, double Confidence, bool NeedsSecondaryConfirm) ParseProposalResponse(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return (ProposalIntent.Unclear, 0.0, true);
		}

		string normalized = Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");
		string bare = normalized.Trim(' ', '.', ',', '!', '?', ';', ':', '~', '。', '，', '！', '？', '；', '：', '～', '…');
		string declineScan = MaskBenignDeclineIdioms(normalized);
		bool hasAmbiguity = ContainsAnyPhrase(normalized, AmbiguousTokens);
		bool hasStrongDecline = ContainsAnyPhrase(declineScan, StrongDeclinePhrases) || MatchesAnyRegex(declineScan, StrongDeclineRegexes);
		bool hasWeakDecline = bare == "不" || ContainsAnyPhrase(declineScan, WeakDeclineTokens);
		bool hasStrongAccept = ContainsUnnegatedAccept(normalized, StrongAcceptPhrases);
		bool hasWeakAccept = bare is "嗯" or "好" || ContainsUnnegatedAccept(normalized, WeakAcceptTokens);

		bool anyDecline = hasStrongDecline || hasWeakDecline;
		bool anyAccept = hasStrongAccept || hasWeakAccept;

		// 明确否定句包含“答应/愿意”（如“我不能答应你”），优先按拒绝或存疑处理，绝不误判为接受。
		if (hasStrongDecline)
		{
			double conf = hasAmbiguity ? 0.68 : 0.90;
			return BuildResponse(ProposalIntent.Decline, conf);
		}

		if (anyDecline && anyAccept)
		{
			return BuildResponse(ProposalIntent.Unclear, 0.40);
		}

		if (hasAmbiguity && !hasStrongAccept)
		{
			return BuildResponse(ProposalIntent.Unclear, 0.45);
		}

		if (anyDecline)
		{
			double conf = hasAmbiguity ? 0.55 : 0.65;
			return BuildResponse(ProposalIntent.Decline, conf);
		}

		if (hasStrongAccept)
		{
			double conf = hasAmbiguity ? 0.62 : 0.92;
			return BuildResponse(ProposalIntent.Accept, conf);
		}

		if (hasWeakAccept)
		{
			double conf = hasAmbiguity ? 0.50 : 0.65;
			return BuildResponse(ProposalIntent.Accept, conf);
		}

		return (ProposalIntent.Unclear, 0.25, true);
	}

	public static string BuildProposalPrompt(
		string npcDisplay,
		PersonalityArchetype arch,
		FormalVenueId venue,
		ProposalBranch branch,
		string memoryBrief,
		string? thirdPartyNpcDisplay = null,
		string? language = null)
	{
		string npc = FormalDateRules.CleanSegment(npcDisplay, 24);
		if (npc.Length == 0)
		{
			npc = "Villager";
		}
		string lang = FormalDateRules.CleanSegment(language, 40);
		if (lang.Length == 0)
		{
			lang = "Chinese (中文)";
		}
		string branchInstruction = branch switch
		{
			ProposalBranch.JealousUltimatum => "Shuraba JealousUltimatum: You know the farmer is seeing someone else. Demand an honest, exclusive commitment tonight while confessing your love.",
			ProposalBranch.DesperatePlea => "Shuraba DesperatePlea: You heard the farmer has another romantic interest. Vulnerably plead for them to choose you and share your life together.",
			_ => "Sweet Reverse Proposal: Sincerely propose marriage to the farmer, referencing shared memories and the quiet romance of tonight."
		};

		StringBuilder sb = new StringBuilder(900);
		sb.AppendLine($"You are {npc} (archetype: {arch}) proposing marriage to the farmer at {FormalDateRules.VenueLocationId(venue)}.");
		sb.AppendLine($"Reply language: {lang}.");
		sb.AppendLine($"Scenario: {branchInstruction}");
		if (!string.IsNullOrWhiteSpace(thirdPartyNpcDisplay))
		{
			sb.AppendLine($"Tension note: {FormalDateRules.CleanSegment(thirdPartyNpcDisplay, 24)} just walked into view nearby.");
		}
		if (!string.IsNullOrWhiteSpace(memoryBrief))
		{
			string mem = FormalDateRules.SanitizePromptBlock(memoryBrief, FormalDateRules.MaxMemoryBriefChars);
			if (mem.Length > 0)
			{
				sb.AppendLine("<memory>");
				sb.AppendLine(mem);
				sb.AppendLine("</memory>");
			}
		}
		sb.AppendLine("Return ONLY strict JSON:");
		sb.AppendLine("{\"says\":\"proposal speech <= 200 chars\",\"feeling\":\"love|shy|sad|angry|surprised\",\"accept_reply\":\"line if farmer accepts\",\"decline_reply\":\"line if farmer declines\",\"caption\":\"polaroid caption <= 15 chars\"}");
		return sb.ToString().TrimEnd();
	}

	public static ReverseProposalAiScript ParseProposalAiOrFallback(
		string? rawJson,
		string npcDisplay,
		PersonalityArchetype arch,
		FormalVenueId venue,
		ProposalBranch branch)
	{
		if (!string.IsNullOrWhiteSpace(rawJson))
		{
			try
			{
				string cleaned = JsonCleaner.Clean(rawJson);
				using JsonDocument doc = JsonDocument.Parse(cleaned);
				JsonElement root = doc.RootElement;
				if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
				{
					root = root[0];
				}
				if (root.ValueKind == JsonValueKind.Object)
				{
					string says = FormalDateRules.ReadString(root, "says");
					string cleanSays = TextTools.CleanForGame(DialogueGuard.Clean(TextTools.StripStage(says)));
					if (!string.IsNullOrWhiteSpace(cleanSays))
					{
						string emotion = Dialogue.Emotion.Normalize(FormalDateRules.ReadString(root, "feeling"));
						string accept = FormalDateRules.ReadString(root, "accept_reply");
						string decline = FormalDateRules.ReadString(root, "decline_reply");
						string caption = FormalDateRules.ReadString(root, "caption");
						ReverseProposalAiScript fb = BuildFallbackProposal(venue, branch);
						string cleanAccept = string.IsNullOrWhiteSpace(accept) ? "" : TextTools.Truncate(TextTools.CleanForGame(DialogueGuard.Clean(TextTools.StripStage(accept))), 180);
						string cleanDecline = string.IsNullOrWhiteSpace(decline) ? "" : TextTools.Truncate(TextTools.CleanForGame(DialogueGuard.Clean(TextTools.StripStage(decline))), 180);
						return new ReverseProposalAiScript
						{
							Says = TextTools.Truncate(cleanSays, 220),
							Emotion = emotion,
							AcceptReply = string.IsNullOrWhiteSpace(cleanAccept) ? fb.AcceptReply : cleanAccept,
							DeclineReply = string.IsNullOrWhiteSpace(cleanDecline) ? fb.DeclineReply : cleanDecline,
							Caption = FormalDateRules.TrimCaption(string.IsNullOrWhiteSpace(caption) ? fb.Caption : caption, venue, npcDisplay),
							UsedFallback = false
						};
					}
				}
			}
			catch (JsonException)
			{
			}
		}

		return BuildFallbackProposal(venue, branch);
	}

	private static ReverseProposalAiScript BuildFallbackProposal(FormalVenueId venue, ProposalBranch branch) => branch switch
	{
		ProposalBranch.JealousUltimatum => new ReverseProposalAiScript
		{
			Says = Tr.Get("date.proposal.ultimatum.says", "我不想再装作什么都没看见了。今天就把话说清楚——如果要和我走下去，就只能选我一个人，你愿意吗？"),
			Emotion = "angry",
			AcceptReply = Tr.Get("date.proposal.ultimatum.accept", "……好。记住你今晚答应我的话，以后别再让我提心吊胆了。"),
			DeclineReply = Tr.Get("date.proposal.ultimatum.decline", "既然你还没办法做决定，我不会再站在原地一直等下去。"),
			Caption = FormalDateRules.TrimCaption(Tr.Get("date.proposal.caption.ultimatum", "十字路口的抉择"), venue, ""),
			UsedFallback = true
		},
		ProposalBranch.DesperatePlea => new ReverseProposalAiScript
		{
			Says = Tr.Get("date.proposal.plea.says", "我知道你身边还有别人在意的人……可我真的不想放开你的手。能不能留在我身边，和我结婚？"),
			Emotion = "sad",
			AcceptReply = Tr.Get("date.proposal.plea.accept", "真的吗……谢谢你选择了我，这一次我一定会抓紧你的。"),
			DeclineReply = Tr.Get("date.proposal.plea.decline", "我明白了……至少今晚把这份心意说出口，我不会后悔。"),
			Caption = FormalDateRules.TrimCaption(Tr.Get("date.proposal.caption.plea", "倾尽心意的祈愿"), venue, ""),
			UsedFallback = true
		},
		_ => new ReverseProposalAiScript
		{
			Says = Tr.Get("date.proposal.sweet.says", "走过这么多季节，每次回头看见你都在，我才确定自己想要怎样的以后。你愿意和我结婚吗？"),
			Emotion = "love",
			AcceptReply = Tr.Get("date.proposal.sweet.accept", "太好了……从今往后，农场和余生都请多指教啦！"),
			DeclineReply = Tr.Get("date.proposal.sweet.decline", "没关系，不用急着给我答案，我会一直在这里等你准备好。"),
			Caption = FormalDateRules.TrimCaption(Tr.Get("date.proposal.caption.sweet", "愿与你共度余生"), venue, ""),
			UsedFallback = true
		}
	};

	private static (ProposalIntent Intent, double Confidence, bool NeedsSecondaryConfirm) BuildResponse(ProposalIntent intent, double confidence)
	{
		double clamped = Math.Clamp(confidence, 0.0, 1.0);
		bool needsConfirm = intent == ProposalIntent.Unclear || clamped < ConfirmConfidenceThreshold;
		return (intent, clamped, needsConfirm);
	}

	private static Dictionary<string, Regex> BuildPhraseRegexCache(IEnumerable<string> phrases)
	{
		Dictionary<string, Regex> cache = new Dictionary<string, Regex>(StringComparer.Ordinal);
		foreach (string p in phrases)
		{
			if (!ContainsAsciiLetter(p) || cache.ContainsKey(p))
			{
				continue;
			}
			string prefix = (char.IsLetterOrDigit(p[0]) || p[0] == '\'') ? @"(?<![a-z0-9'])" : "";
			string suffix = (char.IsLetterOrDigit(p[^1]) || p[^1] == '\'') ? @"(?![a-z0-9'])" : "";
			cache[p] = new Regex(prefix + Regex.Escape(p) + suffix, RegexOptions.Compiled | RegexOptions.IgnoreCase);
		}
		return cache;
	}

	private static bool ContainsAsciiLetter(string s)
	{
		foreach (char c in s)
		{
			if (c <= 0x7F && char.IsLetter(c))
			{
				return true;
			}
		}
		return false;
	}

	private static string MaskBenignDeclineIdioms(string normalized)
	{
		string s = BenignEnglishDeclineRegex.Replace(normalized, " ");
		foreach (string idiom in BenignDeclineIdioms)
		{
			if (s.Contains(idiom, StringComparison.Ordinal))
			{
				s = s.Replace(idiom, " ", StringComparison.Ordinal);
			}
		}
		return Regex.Replace(s, @"\s+", " ").Trim();
	}

	private static bool MatchesAnyRegex(string text, IReadOnlyList<Regex> regexes)
	{
		foreach (Regex rx in regexes)
		{
			if (rx.IsMatch(text))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsAnyPhrase(string text, IReadOnlyList<string> phrases)
	{
		foreach (string p in phrases)
		{
			if (PhraseBoundaryRegexes.TryGetValue(p, out Regex? rx))
			{
				if (rx.IsMatch(text))
				{
					return true;
				}
			}
			else if (text.Contains(p, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsUnnegatedAccept(string text, IReadOnlyList<string> phrases)
	{
		foreach (string p in phrases)
		{
			if (PhraseBoundaryRegexes.TryGetValue(p, out Regex? rx))
			{
				foreach (Match m in rx.Matches(text))
				{
					if (!IsAcceptMatchNegated(text, m.Index, m.Length, p, isAscii: true))
					{
						return true;
					}
				}
			}
			else
			{
				int start = 0;
				while (start < text.Length)
				{
					int idx = text.IndexOf(p, start, StringComparison.Ordinal);
					if (idx < 0)
					{
						break;
					}
					if (!IsAcceptMatchNegated(text, idx, p.Length, p, isAscii: false))
					{
						return true;
					}
					start = idx + p.Length;
				}
			}
		}
		return false;
	}

	private static bool IsAcceptMatchNegated(string text, int idx, int length, string phrase, bool isAscii)
	{
		int leftStart = idx;
		int leftCount = 0;
		while (leftStart > 0 && leftCount < 32 && Array.IndexOf(ClauseSeparators, text[leftStart - 1]) < 0)
		{
			leftStart--;
			leftCount++;
		}
		string leftClause = text[leftStart..idx];

		int end = idx + length;
		int rightEnd = end;
		int rightCount = 0;
		while (rightEnd < text.Length && rightCount < 20 && Array.IndexOf(ClauseSeparators, text[rightEnd]) < 0)
		{
			rightEnd++;
			rightCount++;
		}
		string rightClause = text[end..rightEnd];

		if (isAscii)
		{
			if (AsciiLeftNegationRegex.IsMatch(leftClause) || AsciiRightNegationRegex.IsMatch(rightClause))
			{
				return true;
			}
			if (phrase == "forever" && (leftClause.Contains("friends", StringComparison.Ordinal) || rightClause.Contains("friends", StringComparison.Ordinal)))
			{
				return true;
			}
			return false;
		}

		string leftTrimmed = leftClause.TrimEnd();
		string rightTrimmed = rightClause.TrimStart();
		return CjkLeftNegationRegex.IsMatch(leftTrimmed) || CjkRightNegationRegex.IsMatch(rightTrimmed);
	}
}
