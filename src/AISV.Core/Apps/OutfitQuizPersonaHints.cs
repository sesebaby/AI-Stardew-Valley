using System;
using System.Collections.Generic;
using AISV.Core.Text;

namespace AISV.Core.Apps;

/// <summary>
/// 「看衣猜人」纯 Core 人设推理线索库与离线套话兜底（零游戏引擎依赖，全量经 <see cref="Tr.Get"/> 本地化）。
/// 保证在离线、AI 关闭或 AI 超时/触发防剧透拦截时，每道题仍能提供可推理、不剧透的角色性格/生活习惯与出没地线索。
/// </summary>
public static class OutfitQuizPersonaHints
{
	private readonly record struct VillagerHintEntry(string TraitKey, string TraitDefault, string SpotKey, string SpotDefault);

	private static readonly Dictionary<string, VillagerHintEntry> Entries = new(StringComparer.OrdinalIgnoreCase)
	{
		["Abigail"] = new(
			"outfitQuiz.trait.abigail",
			"爱打电玩又总惦记去矿洞探险，家里催着稳重些，偏偏骨子里最爱折腾新鲜事。",
			"outfitQuiz.spot.abigail",
			"杂货店楼上、山湖边或者矿洞入口一带"),
		["Alex"] = new(
			"outfitQuiz.trait.alex",
			"天天雷打不动举铁练体能，做梦都想站上格球赛场，嘴上自信得不得了。",
			"outfitQuiz.spot.alex",
			"河边小屋门口、镇广场大树下或夏日海滩"),
		["Caroline"] = new(
			"outfitQuiz.trait.caroline",
			"喜欢在阳光房里泡茶照料绿植，每周还组织街坊姐妹一块跳健美操。",
			"outfitQuiz.spot.caroline",
			"杂货店温室茶室、镇广场花园或社区活动区"),
		["Clint"] = new(
			"outfitQuiz.trait.clint",
			"成天守着火炉和铁砧敲敲打打，手艺扎实却一遇上心上人就紧张得说不出话。",
			"outfitQuiz.spot.clint",
			"河东边叮当作响的铺子或傍晚的餐吧角落"),
		["Demetrius"] = new(
			"outfitQuiz.trait.demetrius",
			"随身带着实验笔记研究山谷生态和农作物样本，聊起科学来格外认真执着。",
			"outfitQuiz.spot.demetrius",
			"山区木屋实验室、山湖水边或温室附近"),
		["Elliott"] = new(
			"outfitQuiz.trait.elliott",
			"住在海浪拍岸的小屋里琢磨长篇手稿，说话带着诗意，出门连发型都要打理精致。",
			"outfitQuiz.spot.elliott",
			"海边木屋、断桥附近或镇上图书馆"),
		["Emily"] = new(
			"outfitQuiz.trait.emily",
			"信水晶能量、爱自己踩缝纫机做衣裳，白天忙活手工，晚上还在餐吧端盘子。",
			"outfitQuiz.spot.emily",
			"柳巷缝纫房或入夜后热闹的星落餐吧"),
		["Evelyn"] = new(
			"outfitQuiz.trait.evelyn",
			"慈祥爱笑，最拿手把镇上花坛打理得漂漂亮亮，顺手烤一盘香喷喷的饼干。",
			"outfitQuiz.spot.evelyn",
			"镇中心花坛旁或飘着饼干香的客厅厨房"),
		["George"] = new(
			"outfitQuiz.trait.george",
			"成天守着电视机嘴上爱发牢骚，其实心肠不坏，只是倔脾气拉不下脸。",
			"outfitQuiz.spot.george",
			"客厅电视机前或阳光正好的门廊下"),
		["Gus"] = new(
			"outfitQuiz.trait.gus",
			"常年守在热气腾腾的灶台与吧台后，做菜讲究火候，对街坊邻里向来大方照顾。",
			"outfitQuiz.spot.gus",
			"星落餐吧吧台后、厨房或早上采买食材的路上"),
		["Haley"] = new(
			"outfitQuiz.trait.haley",
			"随身爱揣着相机抓拍光影，出门前最在意妆容穿搭，对时尚眼光挑剔得很。",
			"outfitQuiz.spot.haley",
			"柳巷家里、喷泉边或阳光灿烂的海滩"),
		["Harvey"] = new(
			"outfitQuiz.trait.harvey",
			"操心全镇居民的健康作息，私下痴迷无线电通讯与复古飞机模型。",
			"outfitQuiz.spot.harvey",
			"广场旁的诊所、二楼小阁楼或镇上散步小径"),
		["Jodi"] = new(
			"outfitQuiz.trait.jodi",
			"早起操持一家老小三餐和家务，温柔周到，偶尔也会偷偷盼着能歇口气。",
			"outfitQuiz.spot.jodi",
			"柳巷厨房、杂货店菜架旁或广场长椅"),
		["Kent"] = new(
			"outfitQuiz.trait.kent",
			"经历过漫长远行才回到家人身边，身板笔直、话不多，对突发巨响格外警觉。",
			"outfitQuiz.spot.kent",
			"柳巷大树下、河岸边或镇上清静角落"),
		["Leah"] = new(
			"outfitQuiz.trait.leah",
			"守着林间小屋专心做木雕和采集野果，偏爱自然随性、贴近山林的手作气质。",
			"outfitQuiz.spot.leah",
			"煤矿森林河边小屋、池塘畔或夜晚餐吧"),
		["Lewis"] = new(
			"outfitQuiz.trait.lewis",
			"走街串巷巡视全镇事务与出货箱，最看重节日体面与鹈鹕镇的声誉。",
			"outfitQuiz.spot.lewis",
			"庄园门口、镇广场花坛边或各家店铺门口"),
		["Linus"] = new(
			"outfitQuiz.trait.linus",
			"住在山崖帐篷里以山林湖泊为伴，看淡身外之物，最懂得和大自然相处。",
			"outfitQuiz.spot.linus",
			"山区帐篷篝火旁、山湖水岸或温泉附近"),
		["Marnie"] = new(
			"outfitQuiz.trait.marnie",
			"整天在牧场照料牛羊和小鸡，热心爽快，只是营业时间经常让人扑个空。",
			"outfitQuiz.spot.marnie",
			"森林北口的牧场柜台、畜棚或晚间餐吧"),
		["Maru"] = new(
			"outfitQuiz.trait.maru",
			"白天帮忙打理诊所，空闲就一头扎进工作台捣鼓机械发明和天文望远镜。",
			"outfitQuiz.spot.maru",
			"山区工作间、诊所前台或社区中心长椅"),
		["Pam"] = new(
			"outfitQuiz.trait.pam",
			"平时把巴士站和餐吧当第二个家，直爽大嗓门，最怕家里那位爱看书的姑娘念叨。",
			"outfitQuiz.spot.pam",
			"巴士站牌旁、河边拖车屋或晚上的星落餐吧"),
		["Penny"] = new(
			"outfitQuiz.trait.penny",
			"温和耐心，常带着镇上的孩子在博物馆或大树下读书，总默默替家里操心。",
			"outfitQuiz.spot.penny",
			"博物馆书架旁、大树荫下或河边拖车屋"),
		["Pierre"] = new(
			"outfitQuiz.trait.pierre",
			"柜台后精打细算守着镇上老店，一听见大型连锁超市降价就气得直皱眉。",
			"outfitQuiz.spot.pierre",
			"镇中心杂货铺柜台后或自家客厅"),
		["Robin"] = new(
			"outfitQuiz.trait.robin",
			"扛着木料和锤子就能建起谷仓农舍，爽朗干练，满屋子都是松木刨花香。",
			"outfitQuiz.spot.robin",
			"山区木匠铺柜台、山崖观景台或工地附近"),
		["Sam"] = new(
			"outfitQuiz.trait.sam",
			"踩滑板、弹吉他、满脑子都是组乐队排练，浑身精力仿佛永远用不完。",
			"outfitQuiz.spot.sam",
			"柳巷门前玩滑板的空地、河边或餐吧台球桌"),
		["Sandy"] = new(
			"outfitQuiz.trait.sandy",
			"守着沙漠里的绿洲小店，热情爱美、眼光大胆，总惦记着远方老友寄来的消息。",
			"outfitQuiz.spot.sandy",
			"沙漠绿洲小店柜台后"),
		["Sebastian"] = new(
			"outfitQuiz.trait.sebastian",
			"大半时间窝在地下室敲代码、修摩托，下雨天独来独往反倒觉得最自在。",
			"outfitQuiz.spot.sebastian",
			"山区地下室、傍晚的山湖边或雨天的海滩码头"),
		["Shane"] = new(
			"outfitQuiz.trait.shane",
			"平时总一副没睡醒的闷葫芦模样，嘴硬心软，唯有提起蓝鸡和小侄女会软下来。",
			"outfitQuiz.spot.shane",
			"牧场鸡舍旁、超市货架间或晚上的星落餐吧"),
		["Willy"] = new(
			"outfitQuiz.trait.willy",
			"常年守在海边码头摆弄鱼竿和旧渔船，满身海风味，一聊钓鱼就能说半天。",
			"outfitQuiz.spot.willy",
			"海滩木码头、鱼店柜台或傍晚餐吧"),
		["Wizard"] = new(
			"outfitQuiz.trait.wizard",
			"独居森林西侧的高塔研习元素奥秘，行踪神秘，连镇上老居民也难得见上一面。",
			"outfitQuiz.spot.wizard",
			"煤矿森林最西端的高塔之中")
	};

	/// <summary>返回该村民专属的防剧透性格/生活习惯线索（自定义或未知 Mod 村民返回空串）。</summary>
	public static string TryGetTraitClue(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		return Entries.TryGetValue(npcName.Trim(), out VillagerHintEntry entry)
			? Tr.Get(entry.TraitKey, entry.TraitDefault)
			: "";
	}

	/// <summary>返回该村民常出没地点描述（当实景定位不可用时兜底）。</summary>
	public static string TryGetTypicalSpotHint(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		return Entries.TryGetValue(npcName.Trim(), out VillagerHintEntry entry)
			? Tr.Get(entry.SpotKey, entry.SpotDefault)
			: "";
	}

	/// <summary>
	/// 离线或 AI 触发防剧透拦截时的本地套话兜底回复：
	/// 按快捷问题类型或自由提问关键词，返回贴合该村民性格/今日行踪/新穿搭的匿名第一人称暗线。
	/// </summary>
	public static string BuildOfflineProbeReply(
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		string? quickKind,
		string? questionText,
		int turnIndex,
		IReadOnlyList<string>? forbiddenTokens = null)
	{
		string topic = ResolveProbeTopic(quickKind, questionText, turnIndex);
		string trait = TryGetTraitClue(subject.NpcName);
		string liveSpot = (subject.LocationHint ?? "").Trim();
		if (liveSpot.Length > 0
			&& (OutfitQuizRules.HasSpoilerLeak(liveSpot, subject, isBorrowedTrick)
				|| OutfitQuizRules.ContainsAnyForbiddenToken(liveSpot, forbiddenTokens)))
		{
			liveSpot = "";
		}
		string typicalSpot = TryGetTypicalSpotHint(subject.NpcName);
		string spot = liveSpot.Length > 0 ? liveSpot : typicalSpot;
		string styleLabel = OutfitQuizRules.StyleLabel(subject.StyleTag);
		string outfitSummary = BuildSafeOutfitLabel(subject, isBorrowedTrick, forbiddenTokens);

		if (topic == OutfitQuizRules.ProbeKindWhere)
		{
			if (liveSpot.Length > 0 && typicalSpot.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.probe.offline.whereBoth",
					"“今天有人在「{{live}}」附近撞见过我；平时我也常待在{{typical}}，够明显了吧？”",
					("live", liveSpot),
					("typical", typicalSpot));
			}
			if (spot.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.probe.offline.whereOne",
					"“要找我的话，去{{spot}}碰碰运气准没错——今天我也刚在那附近露过面。”",
					("spot", spot));
			}
			return Tr.Get("outfitQuiz.probe.offline.whereGeneric", "“我可不能直接报家门呀，不过今天在镇上转悠时不少人瞄了我两眼。”");
		}

		if (topic == OutfitQuizRules.ProbeKindHabit)
		{
			if (trait.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.probe.offline.habitTrait",
					"“哼哼，熟人都知道我的脾气——{{trait}}”",
					("trait", trait));
			}
			return Tr.Get("outfitQuiz.probe.offline.habitGeneric", "“平时生活挺规律的，只是今天一时兴起想换个新鲜造型换换心情。”");
		}

		if (isBorrowedTrick)
		{
			if (trait.Length > 0)
			{
				return Tr.Get(
					"outfitQuiz.probe.offline.whyBorrowedTrait",
					"“这身{{outfit}}可不是我平时最常戴的风格——我只是跟熟人串门时顺手试搭了一下！顺便提一句：{{trait}}”",
					("outfit", outfitSummary),
					("trait", trait));
			}
			return Tr.Get(
				"outfitQuiz.probe.offline.whyBorrowed",
				"“嘘——头上那件看着眼熟吧？其实它平时属于另一位好朋友，今天换我戴出来玩一天！”");
		}

		if (subject.SourceKind == OutfitQuizSourceKind.MasqueradeBall)
		{
			return trait.Length > 0
				? Tr.Get(
					"outfitQuiz.probe.offline.whyBallTrait",
					"“为了星落餐吧的换装舞会特意挑了{{outfit}}登台——别看我换了盛装，平时可是{{trait}}”",
					("outfit", outfitSummary),
					("trait", trait))
				: Tr.Get(
					"outfitQuiz.probe.offline.whyBall",
					"“当然是为了星落餐吧的换装舞会！难得走一次红毯，特意换上{{outfit}}亮亮相。”",
					("outfit", outfitSummary));
		}

		if (styleLabel.Length > 0 && trait.Length > 0)
		{
			return Tr.Get(
				"outfitQuiz.probe.offline.whyStyleTrait",
				"“今天想走一把「{{style}}」，就换上了{{outfit}}——不过我的老习惯没变：{{trait}}”",
				("style", styleLabel),
				("outfit", outfitSummary),
				("trait", trait));
		}

		return trait.Length > 0
			? Tr.Get("outfitQuiz.probe.offline.whyTrait", "“挑这身{{outfit}}纯属今天心情对味；真要猜我是谁，记住这点就行：{{trait}}”", ("outfit", outfitSummary), ("trait", trait))
			: Tr.Get("outfitQuiz.probe.offline.whyGeneric", "“今天出门前对着衣橱挑了半天，觉得这身{{outfit}}刚好合胃口。”", ("outfit", outfitSummary));
	}

	private static string ResolveProbeTopic(string? quickKind, string? questionText, int turnIndex)
	{
		string kind = (quickKind ?? "").Trim().ToLowerInvariant();
		if (kind is OutfitQuizRules.ProbeKindWhere or OutfitQuizRules.ProbeKindHabit or OutfitQuizRules.ProbeKindWhy)
		{
			return kind;
		}

		string q = (questionText ?? "").Trim().ToLowerInvariant();
		if (q.Length > 0)
		{
			if (ContainsAny(q, "在哪", "哪里", "去哪", "住", "地点", "位置", "店", "海边", "山", "餐吧", "酒馆", "矿", "where", "live", "location", "hang", "place", "wo ", "où", "dónde", "どこ", "어디"))
			{
				return OutfitQuizRules.ProbeKindWhere;
			}
			if (ContainsAny(q, "习惯", "爱好", "喜欢", "工作", "职业", "干啥", "做什么", "平时", "性格", "家人", "朋友", "hobby", "job", "work", "like", "usual", "family", "beruf", "hobby", "趣味", "취미"))
			{
				return OutfitQuizRules.ProbeKindHabit;
			}
			if (ContainsAny(q, "衣服", "穿", "帽", "打扮", "造型", "舞会", "借", "为什么", "怎么换", "why", "outfit", "wear", "hat", "shirt", "clothes", "warum", "服", "옷"))
			{
				return OutfitQuizRules.ProbeKindWhy;
			}
		}

		return (turnIndex % 3) switch
		{
			0 => OutfitQuizRules.ProbeKindHabit,
			1 => OutfitQuizRules.ProbeKindWhere,
			_ => OutfitQuizRules.ProbeKindWhy
		};
	}

	private static bool ContainsAny(string haystack, params string[] needles)
	{
		for (int i = 0; i < needles.Length; i++)
		{
			if (haystack.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static string BuildSafeOutfitLabel(
		OutfitQuizCandidate subject,
		bool isBorrowedTrick,
		IReadOnlyList<string>? forbiddenTokens)
	{
		string shirt = (subject.ShirtName ?? "").Trim();
		string pants = (subject.PantsName ?? "").Trim();
		string hat = (subject.HatName ?? "").Trim();
		bool shirtOk = shirt.Length > 0
			&& !OutfitQuizRules.HasSpoilerLeak(shirt, subject, isBorrowedTrick)
			&& !OutfitQuizRules.ContainsAnyForbiddenToken(shirt, forbiddenTokens);
		bool pantsOk = pants.Length > 0
			&& !OutfitQuizRules.HasSpoilerLeak(pants, subject, isBorrowedTrick)
			&& !OutfitQuizRules.ContainsAnyForbiddenToken(pants, forbiddenTokens);
		bool hatOk = hat.Length > 0
			&& !OutfitQuizRules.HasSpoilerLeak(hat, subject, isBorrowedTrick)
			&& !OutfitQuizRules.ContainsAnyForbiddenToken(hat, forbiddenTokens);

		if (shirtOk && pantsOk)
		{
			return Tr.Get("outfitQuiz.probe.outfitPair", "「{{shirt}}」配「{{pants}}」", ("shirt", shirt), ("pants", pants));
		}
		if (hatOk)
		{
			return Tr.Get("outfitQuiz.probe.outfitSingle", "「{{item}}」", ("item", hat));
		}
		return Tr.Get("outfitQuiz.probe.outfitFallback", "今天这身新行头");
	}
}
