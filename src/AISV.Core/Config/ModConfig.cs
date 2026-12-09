using System.Collections.Generic;

namespace AISV.Core.Config;

/// <summary>
/// config.json。
/// 只放数据，取值时的范围修正在各自用到的地方（比如 <see cref="Ai.SlotRouter"/>）。
/// </summary>
public sealed class ModConfig
{
	/// <summary>"own" = 自己的 AI 网关。</summary>
	public string AiConnectionMode { get; set; } = "own";

	/// <summary>关掉后不发任何 AI 请求（村民用游戏原来的对话）。</summary>
	public bool AiOn { get; set; } = true;

	public bool ModOn { get; set; } = true;

	// ---- 自己的网关 ----

	public string CustomLlmApiKey { get; set; } = "";

	public string CustomLlmBaseUrl { get; set; } = "";

	public bool CustomLlmSupportsSystemPrompt { get; set; } = true;

	// ---- 对话槽：玩家在等结果的请求 ----

	public string ChatBackupModels { get; set; } = "";

	public string ChatThinking { get; set; } = "low";

	public int ChatWaitSeconds { get; set; } = 30;

	public string CustomLlmModel { get; set; } = "";

	// ---- 后台槽：八卦、信件、周报…… ----

	public string NightlyBackupModels { get; set; } = "";

	/// <summary>每天后台请求上限。0 = 不限。</summary>
	public int NightlyCallsPerDay { get; set; } = 80;

	/// <summary>空 = 和对话槽用同一个模型。</summary>
	public string NightlyModel { get; set; } = "";

	public string NightlyThinking { get; set; } = "low";

	public int NightlyWaitSeconds { get; set; } = 90;

	/// <summary>回复的输出 token 上限（4096～20000）。</summary>
	public int ReplyTokenCap { get; set; } = 12000;

	// ---- 三档模型路由与省流预算 ----

	/// <summary>轻量/快速模型（空 = 沿用后台/对话模型）。用于下矿吐槽、记忆压缩、试聊等。</summary>
	public string FastModel { get; set; } = "";

	/// <summary>长篇/剧情模型（空 = 沿用对话主模型）。用于表白、心事件、邀约、配偶剧情等。</summary>
	public string StoryModel { get; set; } = "";

	/// <summary>系统提示词的估算 token 上限（1200～4000，0 = 不限制）。</summary>
	public int SystemPromptTokenCap { get; set; } = 2200;

	/// <summary>每日 token 软预算提醒线（0 = 不限）。</summary>
	public int DailyTokenBudget { get; set; } = 150000;

	/// <summary>省流模式：非关键后台请求自动降级到轻量模型、降低每日后台上限并收紧提示词上限。</summary>
	public bool TokenSaverMode { get; set; } = false;

	[System.Text.Json.Serialization.JsonIgnore]
	public int EffectivePromptTokenCap => TokenSaverMode ? System.Math.Min(SystemPromptTokenCap <= 0 ? 1600 : SystemPromptTokenCap, 1600) : SystemPromptTokenCap;

	/// <summary>镇上偶尔聊到作者的独立游戏（作者轶事 App 一直在）。</summary>
	public bool AuthorMentionsOn { get; set; } = true;

	// ---- 语言 ----

	/// <summary>AI 说什么语言：跟游戏、固定越南语，或自己填（CustomLanguage）。</summary>
	public AISV.Core.Text.LanguageMode SpeechLanguage { get; set; }

	public string SpeechLanguageName { get; set; } = "";

	// ---- 对话 ----

	public const int DefaultReplyCharLimit = 240;

	public int RecentTurnsInPrompt { get; set; } = 10;

	/// <summary>对话提示词最多多少字；超了先丢世界概况、八卦这些可有可无的段。0 = 不限。</summary>
	public int PromptCharLimit { get; set; } = DefaultPromptCharLimit;

	public const int DefaultPromptCharLimit = 16000;

	public int ReplyLength { get; set; } = DefaultReplyCharLimit;

	/// <summary>选过的玩法预设（pure / social / full）；"keep" = 保持自己的设置；空 = 还没选过，进存档时问一次。</summary>
	public string PlayPreset { get; set; } = "";

	/// <summary>回复框里给三条“你可以这样接”（和村民的话同一次请求回来）。</summary>
	public bool QuickRepliesOn { get; set; } = true;

	/// <summary>立绘跟着表情轻轻动（开心跳一下、生气抖一下……）。</summary>
	public bool PortraitMotionOn { get; set; } = true;

	/// <summary>每位村民最多存多少条对话记录。</summary>
	public int TalkLogPerVillager { get; set; } = 60;

	// ---- 对话 ----

	/// <summary>小剧场结束后几天内，村民见面先说结局后的那句话。</summary>
	public int AfterwordDays { get; set; } = 4;

	public bool AskToDateOn { get; set; } = true;

	public bool AskToMarryOn { get; set; } = true;

	/// <summary>启用长期记忆驱动的三幕式正式约会演出。</summary>
	public bool FormalDatesOn { get; set; } = true;

	/// <summary>启用高好感恋人在正式约会后主动发起 AI 反向求婚。</summary>
	public bool ReverseProposalOn { get; set; } = true;

	/// <summary>启用正式约会后的拍立得相片墙与 AI 配文留念。</summary>
	public bool PolaroidWallOn { get; set; } = true;

	/// <summary>允许其他恋人撞见正式约会现场并触发修罗场对峙。</summary>
	public bool ShurabaWalkInOn { get; set; } = true;

	/// <summary>听了坏话的村民会在背后说人（记成剧情片段）。</summary>
	public bool BackbitingOn { get; set; } = true;

	/// <summary>回复框里可以表白、求婚，由村民自己决定答不答应。</summary>
	public bool CourtingOn { get; set; } = true;

	/// <summary>村民明确划了界线时隔几天（村民没说时用）。</summary>
	public int CourtRestAfterLine { get; set; } = 21;

	/// <summary>被拒后隔几天才能再开口（村民没说时用）。</summary>
	public int CourtRestAfterNo { get; set; } = 8;

	/// <summary>原作已婚、但故事里已经单身的村民也能表白。</summary>
	public bool CourtStorySingles { get; set; } = true;

	/// <summary>不用花束、美人鱼吊坠也能在对话里表白求婚。</summary>
	public bool CourtWithoutTokens { get; set; } = true;

	/// <summary>全村对某人的敌意到多少（%）算逐出的候选。</summary>
	public int DepartureGrudgePercent { get; set; } = 80;

	/// <summary>每次检测时提示 AI 可以写逐出故事线的概率。</summary>
	public int DepartureHintPercent { get; set; } = 10;

	/// <summary>小剧场可以走到有村民离开小镇。</summary>
	public bool DepartureStoriesOn { get; set; }

	/// <summary>每天最多几个剧情片段（1～5）。</summary>
	public int DramaBeatsDaily { get; set; } = 2;

	/// <summary>社交剧情的强度：Cozy（温和）/ Balanced / Dramatic（跌宕）。</summary>
	public string DramaHeat { get; set; } = "Balanced";

	/// <summary>村民之间的社交剧情。</summary>
	public bool DramaOn { get; set; } = true;

	/// <summary>每天最多挑几个偶遇。</summary>
	public int EncountersDaily { get; set; } = 1;

	/// <summary>偶遇：村民之间的小场景，每天挑几个，到了那里就会碰上。</summary>
	public bool EncountersOn { get; set; } = true;

	/// <summary>偶遇演完后，说话的人记住这件事，也会传成八卦。</summary>
	public bool EncountersRemembered { get; set; } = true;

	/// <summary>偶遇怎么演：Natural（一个人走过来、几个人旁听）、AmbientOnly（只旁听）、Cinematic（都按过场演）。</summary>
	public string EncounterStyle { get; set; } = "Natural";

	/// <summary>另外按孩子对待的村民（逗号分隔）：不会有恋爱内容。</summary>
	public string ExtraChildren { get; set; } = "";

	/// <summary>农夫在村民面前说别人好话坏话，会影响他的看法。</summary>
	public bool FarmerCanSway { get; set; } = true;

	/// <summary>把游戏原来这一刻的台词交给 AI 当话题参考。</summary>
	public bool FeedGameLineToAi { get; set; } = true;

	/// <summary>点配偶时先弹一个小圆盘，选聊天还是亲吻（室友是拥抱）。</summary>
	public bool KissChoiceMenu { get; set; } = true;

	/// <summary>点村民时不等 AI 开场白，直接打开回复框由你起话题（有非说不可的话时还是 TA 先说）。</summary>
	public bool PlayerStartsTalk { get; set; }

	/// <summary>按住这个键点村民：不走 AI，用游戏原来的互动（亲吻、拥抱、别的 mod 的动作）。SMAPI 按键写法，逗号隔开表示任一个。</summary>
	public string VanillaInteractKey { get; set; } = "LeftAlt, LeftShoulder";

	/// <summary>收尾时在游戏里演一段结局场景（关掉就只在后台写结局）。</summary>
	public bool FinaleScenesOn { get; set; } = true;

	/// <summary>AI 暂时不可用时，AI 村民改说游戏原来的台词（关着时什么也不说，只弹提示）。</summary>
	public bool GameLinesWhenAiDown { get; set; }

	/// <summary>说话太冲会积累敌意，敌意会抵掉好感心数。</summary>
	public bool HostilityOn { get; set; } = true;

	public bool HostOnlyCourting { get; set; } = true;

	/// <summary>对话里求婚要求房子至少升级过一次（和游戏一样）。</summary>
	public bool MarryNeedsHouseUpgrade { get; set; } = true;

	/// <summary>当面聊一轮、群聊说一句花几分钟游戏时间（0 = 不花）；只在单人游戏里算。</summary>
	public int MinutesPerReply { get; set; } = 10;

	/// <summary>多少心起可以约出去（门槛不高于 3 心的出游也按它放宽）。</summary>
	public int OutingHearts { get; set; } = 3;

	/// <summary>一起出去演完加的好感。</summary>
	public int OutingPoints { get; set; } = 12;

	/// <summary>被拒以后隔几天才能再约（村民没说时用）。</summary>
	public int OutingRestAfterNo { get; set; } = 1;

	/// <summary>答应以后隔几天才能再约（村民没说时用）。</summary>
	public int OutingRestAfterYes { get; set; } = 2;

	/// <summary>回复框里可以约村民出去，答应了就在约好的地方演一小段。</summary>
	public bool OutingsOn { get; set; } = true;

	/// <summary>等 AI 想台词的时候游戏时间暂停（只在单人游戏）。</summary>
	public bool PauseClockWhileWriting { get; set; } = true;

	/// <summary>每次回复最多加（或扣）多少好感。</summary>
	public int PointsCapPerReply { get; set; } = 20;

	/// <summary>一场对话里玩家最多回几次。</summary>
	public int RepliesPerTalk { get; set; } = 3;

	public int ReturnHintPercent { get; set; } = 50;

	public bool ReturnStoriesOn { get; set; } = true;

	/// <summary>八卦会改变村民对被说到的人的看法。</summary>
	public bool RumorsMoveOpinions { get; set; } = true;

	/// <summary>配偶开口第一句主动约你出去的机会（%，最多按 30 算）。</summary>
	public int SpouseAsksOutPercent { get; set; } = 12;

	/// <summary>和配偶约会可以有成年人的亲密场景（不露骨）。</summary>
	public bool SpouseIntimacyOn { get; set; }

	/// <summary>配偶每天最多聊几场完整的对话。</summary>
	public int SpouseTalksDaily { get; set; } = 3;

	/// <summary>同时进行的小剧场最多几出（1～5）。</summary>
	public int StorylinesAtOnce { get; set; } = 3;

	/// <summary>小剧场几季一点进展都没有就算不了了之。</summary>
	public int StorylineStaleSeasons { get; set; } = 3;

	/// <summary>关掉回复框不接话时加的好感。</summary>
	public int WalkAwayPoints { get; set; } = 15;

	/// <summary>今天第一句话变成"托你带样东西"的概率（%）。</summary>
	public int WishOddsPercent { get; set; } = 6;

	/// <summary>同一位村民的物品请求完成后，隔几天才会再托（0 不限）。</summary>
	public int WishRestDays { get; set; } = 6;

	// ---- 世界 ----

	/// <summary>玩家可以出钱托村民办事（找东西、代买、做菜、转送）。</summary>
	public bool ErrandsOn { get; set; } = true;

	/// <summary>村民每天在委托板上贴委托。</summary>
	public bool JobBoardOn { get; set; } = true;

	/// <summary>每天早上贴几条委托（0～4）。</summary>
	public int JobsPostedDaily { get; set; } = 2;

	/// <summary>作物和加工品的出货价跟着行情变；只影响出货箱结算，直接卖给商店还是原价。</summary>
	public bool MarketOn { get; set; } = true;

	/// <summary>村民有自己的钱、随身物品和家当，钱会流动；可以向村民借钱。</summary>
	public bool PursesOn { get; set; } = true;

	/// <summary>村民买了东西时，你在旁边就头顶说一句。</summary>
	public bool ShoppingRemarks { get; set; } = true;

	/// <summary>世界模块：市场、委托、报纸、帮工这些"镇上的事"。</summary>
	public bool WorldModuleOn { get; set; } = true;

	// ---- AI 礼物 ----

	/// <summary>至少几心才会在聊天时送礼。</summary>
	public int GiftHearts { get; set; } = 3;

	/// <summary>同一位村民两次送礼至少隔几天。</summary>
	public int GiftRestDays { get; set; } = 7;

	/// <summary>每天聊天时最多收到几件礼物。</summary>
	public int GiftsDaily { get; set; } = 2;

	/// <summary>村民聊天时、心数信和生日信里送你 AI 起名的礼物。</summary>
	public bool VillagerGiftsOn { get; set; } = true;

	// ---- 周报 ----

	/// <summary>每月 7、14、21、28 日晚上出一期《鹈鹕镇周报》，第二天早上寄到信箱。</summary>
	public bool GazetteOn { get; set; } = true;

	// ---- 输入 ----

	/// <summary>在游戏里显示输入法的候选框（写用户环境变量 SDL_IME_SHOW_UI=1，重启游戏后生效，只在 Windows 上）。</summary>
	public bool ImeCandidatesVisible { get; set; } = true;

	/// <summary>SDL_IME_SHOW_UI 是不是本 mod 写的（关掉时只删自己写的）。</summary>
	public bool ImeVarIsOurs { get; set; }

	// ---- 伴侣剧情 ----

	/// <summary>故事风格：mixed / romantic / everyday / adventure / funny。</summary>
	public string SpouseChapterFlavor { get; set; } = "mixed";

	/// <summary>两段故事之间隔几天（2～28），几位伴侣轮流。</summary>
	public int SpouseChapterGap { get; set; } = 7;

	/// <summary>结婚以后，伴侣每隔几天和你有一段小故事（信、拜托的事、见面、有话说）。</summary>
	public bool SpouseChaptersOn { get; set; } = true;

	// ---- 同伴 ----

	/// <summary>同伴模块：村民跟随、帮工、上门帮忙。</summary>
	public bool CompanionModuleOn { get; set; } = true;

	/// <summary>村民可以主动提议跟你去、帮你干活。</summary>
	public bool VillagersOfferHelp { get; set; } = true;

	/// <summary>约好见面后，村民看见你会迎上来、主动开口，之后陪你走一段。</summary>
	public bool MeetupCompany { get; set; } = true;

	/// <summary>村民找你（约见、收债、心事）时，你在附近的屋里也会推门进来找。</summary>
	public bool SeekIndoors { get; set; } = true;

	/// <summary>允许招募的同伴陪你进矿洞、头骨山洞和火山地牢，一起挖矿、打怪并危急救场。</summary>
	public bool CrewMinesOn { get; set; } = true;

	/// <summary>下矿冒险时，同伴会在头顶冒简短气泡吐槽与战术回应。</summary>
	public bool MineBanterOn { get; set; } = true;

	/// <summary>按住呼出下矿战术轮盘的按键（空 = 关闭键盘热键，手柄 LB 仍可用）；别用 T 或 /。</summary>
	public string KeyTacticsWheel { get; set; } = "G";

	// ---- 按键 ----

	/// <summary>打开"我的设定"。</summary>
	public string KeyAboutMe { get; set; } = "F7";

	/// <summary>直接打开外壳的八卦页。</summary>
	public string KeyRumors { get; set; } = "F6";

	/// <summary>打开 AI星露谷 外壳（今日 / 社交 / 世界 / 设置）。</summary>
	public string KeyShell { get; set; } = "F9";

	public string KeyPhone { get; set; } = "J";

	/// <summary>快捷切换沉浸模式（隐藏悬浮提示角标）；空 = 关闭键盘热键，别用 T 或 /。</summary>
	public string KeyImmersion { get; set; } = "F8";

	// ---- 八卦 ----

	public int ModRumorsDaily { get; set; } = 12;

	/// <summary>接受其他 mod 交来的八卦素材。</summary>
	public bool RumorsFromMods { get; set; } = true;

	/// <summary>提示词里最多留几条八卦（5～100）。</summary>
	public int RumorsInPrompt { get; set; } = 36;

	public bool RumorsOn { get; set; } = true;

	/// <summary>八卦偏向谁：Normal（多说农夫）/ Balanced（先说村民）/ VillagersOnly（只说村民）。</summary>
	public string RumorSubject { get; set; } = "Balanced";

	/// <summary>每隔几天让 AI 压缩一次八卦（5～15；<= 0 时每月 1 日压）。</summary>
	public int RumorTidyDays { get; set; } = 12;

	// ---- 村民之间 ----

	/// <summary>不调 AI、直接用现成写法的概率（0～100%）。</summary>
	public int MeetupNoAiPercent { get; set; } = 20;

	/// <summary>少见的大事件概率（0～25%）。</summary>
	public int MeetupRarePercent { get; set; } = 5;

	/// <summary>村民之间的事可以变成八卦。</summary>
	public bool MeetupsBecomeRumors { get; set; } = true;

	/// <summary>互动有多戏剧化（0～100）。</summary>
	public int MeetupSpicePercent { get; set; } = 40;

	/// <summary>村民之间的关系会变（社交网）。关掉时退回简单的每日互动。</summary>
	public bool VillagerBondsShift { get; set; } = true;

	/// <summary>每天几对村民有互动（1～5）。</summary>
	public int VillagerMeetupsDaily { get; set; } = 2;

	/// <summary>村民之间每天有小互动。</summary>
	public bool VillagerMeetupsOn { get; set; } = true;

	// ---- 性格演变 ----

	/// <summary>成人内容模块：成人感情戏、已婚的人动摇、配偶亲密场景、成人事件记忆都要先开它。</summary>
	public bool AdultModuleOn { get; set; }

	/// <summary>村民可能慢慢发现自己的感情取向。</summary>
	public bool SelfDiscoveryOn { get; set; } = true;

	public bool TemperamentShifts { get; set; } = true;

	/// <summary>村民之间可以产生恋情。</summary>
	public bool VillagerCouplesOn { get; set; } = true;

	public bool HotSpouseScenesOn() => AdultModuleOn && SpouseIntimacyOn;

	public bool AdultDramaOn() => AdultModuleOn && AdultDramaAllowed;

	public bool InfidelityOn() => AdultModuleOn && WaveringSpousesOn;

	/// <summary>成人的感情戏（暧昧、三角、出轨暗示等）。</summary>
	public bool AdultDramaAllowed { get; set; }

	/// <summary>保护游戏里本来的夫妻：不会动摇，也不会和别人萌生恋情。</summary>
	public bool SafeguardGameCouples { get; set; }

	public int SelfDiscoveryHearts { get; set; } = 5;

	public int SelfDiscoverySignals { get; set; } = 4;

	/// <summary>允许已婚村民动摇（还要打开成人感情戏）。</summary>
	public bool WaveringSpousesOn { get; set; }

	// ---- 信件 ----

	public bool FestivalTalkOn { get; set; } = true;

	/// <summary>看过心事件后寄信。</summary>
	public bool MailAfterHeartScene { get; set; } = true;

	public int MailDaily { get; set; } = 1;

	/// <summary>不会被附在信里的物品（带类型前缀的 ID）。</summary>
	public List<string> MailGiftBanned { get; set; } = new List<string> { "(O)458", "(O)460", "(O)74", "(O)279", "(O)852", "(O)928" };

	/// <summary>信里附的礼物最高卖价。</summary>
	public int MailGiftPriceCap { get; set; } = 450;

	public bool MailGiftsFromModVillagers { get; set; } = true;

	/// <summary>到这些心数时寄信。</summary>
	public List<int> MailHeartSteps { get; set; } = new List<int> { 2, 5, 8, 10 };

	/// <summary>附最爱的东西时的最高卖价。</summary>
	public int MailLovedGiftPriceCap { get; set; } = 800;

	/// <summary>多少天没聊会寄"想你了"的信（1～56）。</summary>
	public int MailMissingDays { get; set; } = 9;

	public bool MailOn { get; set; } = true;

	/// <summary>同一位村民两封信至少隔几天。</summary>
	public int MailRestDays { get; set; } = 6;

	// ---- 看到听到 ----

	/// <summary>偷东西被当场抓住时，抓到你的人掉多少好感（入室时不在场的主人掉一半；0 = 不掉）。</summary>
	public int CaughtStealingPenalty { get; set; } = 60;

	/// <summary>你钓鱼时旁边的村民过来一起钓的概率（0～100）。</summary>
	public int FishTogetherPercent { get; set; } = 12;

	/// <summary>村民没能走过来时改发消息。</summary>
	public bool NoticeByText { get; set; }

	/// <summary>村民看到的事引出一场群聊的概率（0～100）。</summary>
	public int NoticedGroupTalkPercent { get; set; } = 18;

	/// <summary>小事只在头顶冒一句。</summary>
	public bool NoticeRemarks { get; set; } = true;

	/// <summary>昨天出的糗（翻垃圾桶、累倒在外面、炸自家农场、送人家讨厌的东西），今天路过知道的人会冒一句调侃。</summary>
	public bool MishapTeases { get; set; } = true;

	/// <summary>装了 Stardew Thief 时，村民会对偷窃有反应（目击、找你理论、失主发现少了东西、镇上传开）。</summary>
	public bool NoticeTheft { get; set; } = true;

	/// <summary>室内的村民也会记下谁来了。</summary>
	public bool NoticeVisitors { get; set; }

	/// <summary>宠物有时在头顶冒一句心里话（只冒泡，暂时不能和宠物对话）。</summary>
	public bool PetThoughts { get; set; } = true;

	/// <summary>每只宠物每天最多冒几句心里话。</summary>
	public int PetThoughtsDaily { get; set; } = 3;

	/// <summary>宠物在你身边时，每 10 分钟冒一句心里话的概率（0～100）。</summary>
	public int PetThoughtsPercent { get; set; } = 25;

	/// <summary>宠物异常状态（水碗干了、门未关、好感偏低等）时冒出指向性心里话提醒。</summary>
	public bool PetDirectionalHintsOn { get; set; } = true;

	// ---- 家里 ----

	/// <summary>孩子说话：Off（游戏原来的样子）、Line（每天一句）、Chat（能来回聊几句）。</summary>
	public string ChildTalkMode { get; set; } = "Chat";

	/// <summary>孩子偶尔跑到农场上玩，要你去找回来。</summary>
	public bool ChildRunaway { get; set; } = true;

	/// <summary>每天上午孩子跑出去玩的概率（0～100）。</summary>
	public int ChildRunawayPercent { get; set; } = 3;

	/// <summary>孩子学会走路以后还会长大：上学的年纪、少年（换样子、说话跟着变）。</summary>
	public bool KidsGrowUp { get; set; } = true;

	/// <summary>学会走路后再过几天到上学的年纪。</summary>
	public int KidSchoolDays { get; set; } = AISV.Core.Family.GrowthRules.DefaultSchoolDays;

	/// <summary>到上学的年纪后再过几天成少年。</summary>
	public int KidTeenDays { get; set; } = AISV.Core.Family.GrowthRules.DefaultTeenDays;

	/// <summary>孩子出门：上学的孩子在佩妮上课的日子去教室，少年周末去镇上逛。</summary>
	public bool KidOutings { get; set; } = true;

	/// <summary>少年四大兴趣专长与卧室演进摆件。</summary>
	public bool KidSpecialtiesOn { get; set; } = true;

	/// <summary>周末亲子出游、佩妮家访与婚后纪念日。</summary>
	public bool FamilyEventsOn { get; set; } = true;

	/// <summary>婚后配偶每天有自己的安排：帮忙干农活、去镇上、看店、带孩子。</summary>
	public bool SpousePlanner { get; set; } = true;

	/// <summary>配偶帮忙的勤快程度：Light、Normal、Busy。</summary>
	public string SpouseHelpLevel { get; set; } = "Normal";

	/// <summary>配偶收获的东西放哪：Chest（配偶的收获箱，手机上领取）或 Bin（出货箱）。</summary>
	public string SpouseHarvestTo { get; set; } = "Chest";

	/// <summary>配偶每天最多花多少自己的钱买东西（0 = 不买）。</summary>
	public int SpouseSpendDaily { get; set; } = 400;

	public bool SpouseWaters { get; set; } = true;

	public bool SpouseHarvests { get; set; } = true;

	public bool SpouseTendsAnimals { get; set; } = true;

	public bool SpouseClears { get; set; } = true;

	public bool SpouseGreenhouse { get; set; } = true;

	public bool SpouseFishPonds { get; set; } = true;

	/// <summary>配偶帮你把加工机器里做好的东西收出来。</summary>
	public bool SpouseMachines { get; set; }

	public bool SpouseGoesOut { get; set; } = true;

	public bool SpouseMindsShop { get; set; } = true;

	public bool SpousePlaysWithKids { get; set; } = true;

	/// <summary>室友也照这套安排过日子。</summary>
	public bool RoommatePlans { get; set; } = true;

	// ---- 小超市 ----

	/// <summary>可以在 Robin 那里建一间自己的农夫小超市。</summary>
	public bool FarmerMart { get; set; } = true;

	/// <summary>小超市几点开门（游戏时间，比如 900）。</summary>
	public int FarmerMartOpen { get; set; } = 900;

	/// <summary>小超市几点打烊。</summary>
	public int FarmerMartClose { get; set; } = 1700;

	/// <summary>小超市和 Pierre、Joja 抢生意：抢得多了他们会吃紧，甚至停业整顿（只在 AI星露谷 的经济里，不改原版剧情）。</summary>
	public bool MartCompetition { get; set; } = true;

	/// <summary>小超市卖盲盒：打包台装盒，村民买了当场拆。</summary>
	public bool BlindBoxes { get; set; } = true;

	/// <summary>对手找上门理论时有"动手"这个选项（像原版过场那样一拳，不伤人）。</summary>
	public bool AllowBrawl { get; set; } = true;

	/// <summary>偷来的东西放在店里卖，买的人可能认出来。</summary>
	public bool StolenGoodsNoticed { get; set; } = true;

	/// <summary>同一季第 3 次卖赃物被认出时被带走（装了 Law and Order 关进牢里，没装由镇长押回家），当天结束。关掉只罚款、停业。</summary>
	public bool FenceArrest { get; set; } = true;

	/// <summary>做错事的后果：同一季犯得越多越重（只在原有后果之外再加）。总开关。</summary>
	public bool ConsequencesOn { get; set; } = true;

	/// <summary>同一季第二、三回动手打人：罚款加倍、被带走。</summary>
	public bool BrawlConsequences { get; set; } = true;

	/// <summary>屡次失约：记仇、传八卦、一段时间不肯再约。</summary>
	public bool MeetupConsequences { get; set; } = true;

	/// <summary>答应的事到期没办：记成说话不算话，屡次就传开。</summary>
	public bool FavorConsequences { get; set; } = true;

	/// <summary>欠钱到期不还：镇长来信，屡次就借不到钱、赊不了账。</summary>
	public bool DebtConsequences { get; set; } = true;

	/// <summary>偷东西屡次被当场抓住：传开、镇长来信（罚款和牢房仍由 Stardew Thief 管）。</summary>
	public bool TheftConsequences { get; set; } = true;

	/// <summary>屡次翻别人家的垃圾桶：主人来信、被起外号。</summary>
	public bool TrashConsequences { get; set; } = true;

	/// <summary>当着恋人、配偶的面和别人调情：对方事后质问，冷淡几天。</summary>
	public bool FlirtConsequences { get; set; } = true;

	/// <summary>村民自己的人生：每周推进心愿、村民之间的恋爱。总开关。</summary>
	public bool LifeOn { get; set; } = true;

	/// <summary>同时有几位村民在忙自己的心愿（1～6）。</summary>
	public int LifeGoalsAtOnce { get; set; } = 3;

	/// <summary>交往的村民可能订婚、在镇广场办婚礼。</summary>
	public bool LifeWeddings { get; set; } = true;

	/// <summary>心愿达成后可能换工作（账本、聊天里跟着变）。</summary>
	public bool LifeJobs { get; set; } = true;

	/// <summary>心愿推进途中可能遇到挫折与需要你救场的意外事件（约 30% 概率）。</summary>
	public bool LifeSetbacksOn { get; set; } = true;

	/// <summary>村民婚后同居、同床作息与夫妻互相串门生态。</summary>
	public bool LifeCohabitationOn { get; set; } = true;

	/// <summary>心愿达成后在镇上留下可互动的永久像素地标。</summary>
	public bool LifeLandmarksOn { get; set; } = true;

	/// <summary>村民之间可能爆发冷战、争吵或斗殴，并支持玩家劝架与偏帮介入。</summary>
	public bool NpcConflictsOn { get; set; } = true;

	/// <summary>村民随经历成长：经历攒够了就让 AI 在原本的底色上重写"现在的他"（每天最多两位）。</summary>
	public bool VillagerGrowth { get; set; } = true;

	/// <summary>小超市收银小游戏：顾客排到柜台前等你来收银找零（关掉就自动结账）。</summary>
	public bool MartCheckoutGame { get; set; } = true;

	/// <summary>装了 Farmer's Store 时和它对接：不抢彼此的村民，它那边的成交也记进村民的账本。</summary>
	public bool FarmersStoreLink { get; set; } = true;

	/// <summary>村民把话说出口后好感随之变化。</summary>
	public bool NoticingMovesHearts { get; set; }

	public bool NoticingMovesMood { get; set; } = true;

	/// <summary>村民会注意到你做的事，记在心里，可能走过来找你说。</summary>
	public bool NoticingOn { get; set; } = true;

	/// <summary>村民发完大火后一小时内不理你。</summary>
	public bool SilentTreatment { get; set; }

	// ---- 信使 ----

	/// <summary>每位村民每天能发几条消息（1～15）。</summary>
	public int TextsDaily { get; set; } = 6;

	/// <summary>村民每周主动发几条消息（0～10）。</summary>
	public int VillagerTextsWeekly { get; set; } = 4;

	// ---- 群聊 ----

	/// <summary>一场群聊最多几位村民（2～6）。</summary>
	public int GroupTalkSize { get; set; } = 4;

	/// <summary>弹出群聊输入栏 / 和身边的人聊起来的按键；默认不设（用游戏自带的聊天框说话，或点正在聊的人）。</summary>
	public string KeyGroupTalk { get; set; } = "";

	/// <summary>附近站在一起的村民自己聊起来的概率（每十分钟一次，0～100）。</summary>
	public int PassingTalkPercent { get; set; } = 30;

	/// <summary>村民自己聊几轮就散（1～8）。</summary>
	public int PassingTalkRounds { get; set; } = 3;

	public int PassingTalksDaily { get; set; } = 10;

	/// <summary>周五晚上七点到十点，酒馆里站在一起的村民更常自己聊起来：这一周的八卦，或者微醺时的真心话（不算进每天的次数）。</summary>
	public bool TavernTalkOn { get; set; } = true;

	/// <summary>居民群每天能发几条（1～20）。</summary>
	public int TownChatPostsDaily { get; set; } = 6;

	/// <summary>村民每天自己在居民群里聊几次（0～10）。</summary>
	public int TownChatTalksDaily { get; set; } = 3;

	/// <summary>群聊在地图上进行（头顶气泡、底部输入栏）；关掉时用聊天窗口。</summary>
	public bool WorldGroupTalkOn { get; set; } = true;

	/// <summary>用游戏自带的聊天框说话，身边的村民听得到：两位以上一起接话，一位就一对一。</summary>
	public bool SayAloudOn { get; set; } = true;

	// ---- 哪些村民由 AI 驱动 ----

	public List<string> ModVillagerExtras { get; set; } = new List<string>();

	public List<string> ModVillagerPicks { get; set; } = new List<string>();

	/// <summary>应用页不显示的应用。</summary>
	public List<string> HiddenApps { get; set; } = new List<string>();

	/// <summary>窗口上限的百分比（70～150）。只影响窗口，不影响字。</summary>
	public int WindowPercent { get; set; } = 100;

	/// <summary>界面外观：cottage、forest、starry。</summary>
	public string ShellSkin { get; set; } = "cottage";

	/// <summary>手机和电脑桌面的壁纸：meadow、forest、night。</summary>
	public string DeskWallpaper { get; set; } = "meadow";

	/// <summary>紧凑外壳布局：收紧手机与电脑外壳顶栏和边距。</summary>
	public bool CompactShell { get; set; } = true;

	/// <summary>沉浸模式：隐藏日常悬浮提示角标与非重要横幅。</summary>
	public bool ImmersionMode { get; set; } = false;

	/// <summary>底部提示强度：all（全部）/ strong_only（仅重要提醒）/ off（全部关闭）。</summary>
	public string NoticeMode { get; set; } = "all";

	public Compat.NpcModActivationMode ModVillagerScope { get; set; } = Compat.NpcModActivationMode.AllNpcMods;

	/// <summary>玩家自己不想让 AI 驱动的村民（内部名，逗号或换行分隔）。</summary>
	public string OptOutExtras { get; set; } = "";

	/// <summary>遵守社区的 AI 排除名单（NPC 作者不希望被 AI 驱动的角色）。</summary>
	public bool OptOutListOn { get; set; } = true;

	public string OptOutListUrl { get; set; } = "https://stardewmodding.wiki.gg/wiki/AI_Mod_Exclusion.json?action=raw";

	/// <summary>"选定的 mod"模式下，查不到来源的 NPC 也启用。</summary>
	public bool UnknownVillagersOn { get; set; }

	/// <summary>设置里关掉的村民（内部名，逗号分隔）。</summary>
	public string VillagersOff { get; set; } = "";

	// ---- 创作工坊与开放扩展 ----

	/// <summary>在电脑与手机应用内开启可视化捏人工作台与居民身份证导出。</summary>
	public bool CustomNpcStudioOn { get; set; } = true;

	/// <summary>启用自创冒险家在矿洞、头骨山洞、火山地牢与森林中的野外偶遇、自主打怪及现场入队。</summary>
	public bool CustomNpcAdventurerOn { get; set; } = true;

	/// <summary>允许兼容 Mod 通过开放 API 注册拍卖拍品、议会提案、临时背景与角色排除。</summary>
	public bool OpenApiExtensionsOn { get; set; } = true;

	// ---- 联机与多农夫 ----

	/// <summary>联机客机平权（电话约见/小超市协同/孩子与走失同步）。</summary>
	public bool MultiplayerParityOn { get; set; } = true;

	/// <summary>多农夫同档感知与修罗场剧情上下文。</summary>
	public bool MultiFarmerRpOn { get; set; } = true;

	/// <summary>联机他人交谈中头顶防冲突气泡。</summary>
	public bool MultiplayerBusyBubbleOn { get; set; } = true;

	// ---- 拍卖沙龙 ----

	/// <summary>启用星露谷周末拍卖沙龙（周六 20:00 社区中心或星落餐吧现场竞拍与委托寄拍）。</summary>
	public bool AuctionOn { get; set; } = true;

	/// <summary>启用暗市来路、神秘传闻与治安突袭风波。</summary>
	public bool AuctionUndergroundOn { get; set; } = true;

	/// <summary>启用拍卖台聚光灯、落槌特效与村民竞价反应气泡。</summary>
	public bool AuctionStageVfxOn { get; set; } = true;

	// ---- 镇长与议会 ----

	/// <summary>启用小镇镇长竞选与市政系统（夏 14 / 冬 14 广场辩论与黑板开票）。</summary>
	public bool ElectionOn { get; set; } = true;

	/// <summary>启用深度市政议会模式（14 天周期，6 项金币回收与镇政法案表决）。</summary>
	public bool ElectionDeepCouncilOn { get; set; } = false;

	/// <summary>启用镇长广场辩论木牌、市政布景与议会抗议世界道具。</summary>
	public bool ElectionWorldPropsOn { get; set; } = true;

	// ---- 社区听证与悬案 ----

	/// <summary>启用鹈鹕镇社区听证与质证玩法（违规事件触发公开听证、当庭质证与社区劳动）。</summary>
	public bool CourtHearingOn { get; set; } = true;

	/// <summary>启用小镇悬案物证调查模式（全镇搜集线索物证、指认嫌疑人并当庭质证）。</summary>
	public bool CourtMysteryOn { get; set; } = false;

	/// <summary>启用《鹈鹕镇周报》头版特刊生成与判决报道弹窗。</summary>
	public bool CourtNewspaperOn { get; set; } = true;

	// ---- 小镇风尚与影像 ----

	/// <summary>启用小镇风尚与影像生态总开关（穿搭感知、沙漠节换装、居民穿搭与实景影像）。</summary>
	public bool EnableFashionEcosystem { get; set; } = true;

	/// <summary>前往姜岛海滩度假区时自动托管四槽装备并换上度假装，离岛无损还原。</summary>
	public bool AutoResortAttire { get; set; } = true;

	/// <summary>允许小镇居民按天气、季节与心情不定期自主换装与互借衣橱。</summary>
	public bool EnableNpcDailyOutfits { get; set; } = true;

	/// <summary>允许居民自主拍照、街拍与合影，并同步至鹈鹕图、周报与展板。</summary>
	public bool EnableNpcAutoPhotos { get; set; } = true;

	/// <summary>启用每两周周五晚上的星落餐吧换装舞会走秀。</summary>
	public bool EnableMasqueradeBall { get; set; } = true;

	/// <summary>启用诅咒假人夜半换装、实体戴帽吐槽与风尚悬案彩蛋。</summary>
	public bool EnableFashionCuriosities { get; set; } = true;

	/// <summary>姜岛自动度假装自定义帽子物品 ID（留空使用默认度假草帽）。</summary>
	public string ResortHatId { get; set; } = "";

	/// <summary>姜岛自动度假装自定义上衣物品 ID（留空使用默认度假上衣）。</summary>
	public string ResortShirtId { get; set; } = "";

	/// <summary>姜岛自动度假装自定义下装物品 ID（留空使用默认度假下装）。</summary>
	public string ResortPantsId { get; set; } = "";

	// ---- 调试 ----

	/// <summary>把发给 AI 的完整内容写进日志（Trace）。里面有存档里的对话和八卦，默认关。</summary>
	public bool LogAiTraffic { get; set; }

	public bool Verbose { get; set; }

	/// <summary>读完 config.json 后修正一遍：清理空白，上限限在合理范围，mod ID 列表去空白去重。</summary>
	public ModConfig Normalize()
	{
		ModConfig d = new ModConfig();
		CustomLlmBaseUrl = CustomLlmBaseUrl?.Trim() ?? "";
		CustomLlmModel = CustomLlmModel?.Trim() ?? "";
		NightlyCallsPerDay = System.Math.Clamp(NightlyCallsPerDay, 0, 2000);
		CustomLlmApiKey = CustomLlmApiKey?.Trim() ?? "";
		FastModel = FastModel?.Trim() ?? "";
		StoryModel = StoryModel?.Trim() ?? "";
		SystemPromptTokenCap = SystemPromptTokenCap <= 0 ? 0 : System.Math.Clamp(SystemPromptTokenCap, 1200, 4000);
		DailyTokenBudget = System.Math.Max(0, DailyTokenBudget);
		ReplyTokenCap = System.Math.Clamp(ReplyTokenCap <= 0 ? d.ReplyTokenCap : ReplyTokenCap, 4096, 20000);
		RecentTurnsInPrompt = System.Math.Clamp(RecentTurnsInPrompt <= 0 ? d.RecentTurnsInPrompt : RecentTurnsInPrompt, 1, 200);
		PromptCharLimit = System.Math.Max(0, PromptCharLimit);
		ReplyLength = System.Math.Clamp(ReplyLength <= 0 ? DefaultReplyCharLimit : ReplyLength, 50, 2000);
		RepliesPerTalk = System.Math.Clamp(RepliesPerTalk <= 0 ? 3 : RepliesPerTalk, 1, 50);
		MinutesPerReply = System.Math.Clamp(MinutesPerReply, 0, 60);
		CaughtStealingPenalty = System.Math.Clamp(CaughtStealingPenalty, 0, 250);
		SpouseTalksDaily = System.Math.Clamp(SpouseTalksDaily <= 0 ? 3 : SpouseTalksDaily, 1, 10);
		DramaHeat = (DramaHeat ?? "").Trim().ToLowerInvariant() switch
		{
			"cozy" => "Cozy",
			"dramatic" => "Dramatic",
			_ => "Balanced"
		};
		RumorSubject = Social.GossipFocus.Normalize(RumorSubject);
		RumorsInPrompt = System.Math.Clamp(RumorsInPrompt <= 0 ? d.RumorsInPrompt : RumorsInPrompt, 5, 100);
		JobsPostedDaily = System.Math.Clamp(JobsPostedDaily, 0, 4);
		GiftRestDays = System.Math.Max(0, GiftRestDays);
		GiftHearts = System.Math.Clamp(GiftHearts, 0, 14);
		GiftsDaily = System.Math.Max(0, GiftsDaily);
		SpouseChapterGap = System.Math.Clamp(SpouseChapterGap, 2, 28);
		SpouseChapterFlavor = (SpouseChapterFlavor ?? "").Trim().ToLowerInvariant() switch
		{
			"romantic" or "浪漫" => "romantic",
			"everyday" or "日常" => "everyday",
			"adventure" or "冒险" => "adventure",
			"funny" or "搞笑" => "funny",
			_ => "mixed"
		};
		FishTogetherPercent = System.Math.Clamp(FishTogetherPercent, 0, 100);
		NoticedGroupTalkPercent = System.Math.Clamp(NoticedGroupTalkPercent, 0, 100);
		TextsDaily = System.Math.Clamp(TextsDaily, 1, 15);
		StorylinesAtOnce = System.Math.Clamp(StorylinesAtOnce, 1, 5);
		LifeGoalsAtOnce = System.Math.Clamp(LifeGoalsAtOnce, 1, 6);
		OutingHearts = System.Math.Clamp(OutingHearts, 0, 14);
		OutingRestAfterYes = System.Math.Clamp(OutingRestAfterYes, 0, 28);
		OutingRestAfterNo = System.Math.Clamp(OutingRestAfterNo, 0, 28);
		OutingPoints = System.Math.Clamp(OutingPoints, 0, 100);
		SpouseAsksOutPercent = System.Math.Clamp(SpouseAsksOutPercent, 0, 100);
		EncounterStyle = Scenes.SceneStyle.Normalize(EncounterStyle);
		EncountersDaily = System.Math.Clamp(EncountersDaily, 0, 5);
		StorylineStaleSeasons = System.Math.Clamp(StorylineStaleSeasons, 1, 8);
		AfterwordDays = System.Math.Clamp(AfterwordDays, 1, 14);
		DepartureHintPercent = System.Math.Clamp(DepartureHintPercent, 0, 100);
		ReturnHintPercent = System.Math.Clamp(ReturnHintPercent, 0, 100);
		DepartureGrudgePercent = System.Math.Clamp(DepartureGrudgePercent, 0, 100);
		DramaBeatsDaily = System.Math.Clamp(DramaBeatsDaily <= 0 ? 2 : DramaBeatsDaily, 1, 5);
		VillagerTextsWeekly = System.Math.Clamp(VillagerTextsWeekly, 0, 10);
		GroupTalkSize = System.Math.Clamp(GroupTalkSize, 2, 6);
		PassingTalkPercent = System.Math.Clamp(PassingTalkPercent, 0, 100);
		PassingTalksDaily = System.Math.Clamp(PassingTalksDaily, 0, 50);
		PassingTalkRounds = System.Math.Clamp(PassingTalkRounds, 1, 8);
		KeyGroupTalk = CleanHotkey(KeyGroupTalk);
		KeyAboutMe = CleanHotkey(KeyAboutMe ?? d.KeyAboutMe);
		KeyRumors = CleanHotkey(KeyRumors ?? d.KeyRumors);
		KeyShell = CleanHotkey(KeyShell ?? d.KeyShell);
		KeyPhone = CleanHotkey(KeyPhone ?? d.KeyPhone);
		KeyTacticsWheel = CleanHotkey(KeyTacticsWheel);
		KeyImmersion = CleanHotkey(KeyImmersion ?? d.KeyImmersion);
		TownChatPostsDaily = System.Math.Clamp(TownChatPostsDaily, 1, 20);
		TownChatTalksDaily = System.Math.Clamp(TownChatTalksDaily, 0, 10);
		ModRumorsDaily = System.Math.Clamp(ModRumorsDaily, 0, 100);
		VillagerMeetupsDaily = System.Math.Clamp(VillagerMeetupsDaily, 1, 5);
		MeetupSpicePercent = System.Math.Clamp(MeetupSpicePercent, 0, 100);
		MeetupRarePercent = System.Math.Clamp(MeetupRarePercent, 0, 25);
		MeetupNoAiPercent = System.Math.Clamp(MeetupNoAiPercent, 0, 100);
		MailMissingDays = System.Math.Clamp(MailMissingDays <= 0 ? d.MailMissingDays : MailMissingDays, 1, 56);
		MailHeartSteps ??= d.MailHeartSteps;
		MailGiftBanned ??= new List<string>();
		ModVillagerPicks = CleanIds(ModVillagerPicks);
		ModVillagerExtras = CleanIds(ModVillagerExtras);
		HiddenApps = CleanIds(HiddenApps);
		WindowPercent = System.Math.Clamp(WindowPercent, 70, 150);
		ShellSkin = (ShellSkin ?? "").Trim().ToLowerInvariant() switch
		{
			"forest" => "forest",
			"starry" => "starry",
			_ => "cottage"
		};
		DeskWallpaper = (DeskWallpaper ?? "").Trim().ToLowerInvariant() switch
		{
			"forest" => "forest",
			"night" => "night",
			_ => "meadow"
		};
		NoticeMode = (NoticeMode ?? "").Trim().ToLowerInvariant() switch
		{
			"strong_only" or "strongonly" or "strong" => "strong_only",
			"off" or "none" => "off",
			_ => "all"
		};
		VanillaInteractKey = (VanillaInteractKey ?? "").Trim();
		PetThoughtsDaily = System.Math.Clamp(PetThoughtsDaily, 1, 10);
		PetThoughtsPercent = System.Math.Clamp(PetThoughtsPercent, 0, 100);
		ChildTalkMode = (ChildTalkMode ?? "").Trim().ToLowerInvariant() switch
		{
			"off" => "Off",
			"line" => "Line",
			_ => "Chat"
		};
		ChildRunawayPercent = System.Math.Clamp(ChildRunawayPercent, 0, 100);
		KidSchoolDays = System.Math.Clamp(KidSchoolDays, 7, 336);
		KidTeenDays = System.Math.Clamp(KidTeenDays, 7, 336);
		SpouseHelpLevel = (SpouseHelpLevel ?? "").Trim().ToLowerInvariant() switch
		{
			"light" => "Light",
			"busy" => "Busy",
			_ => "Normal"
		};
		SpouseHarvestTo = string.Equals((SpouseHarvestTo ?? "").Trim(), "bin", System.StringComparison.OrdinalIgnoreCase) ? "Bin" : "Chest";
		SpouseSpendDaily = System.Math.Clamp(SpouseSpendDaily, 0, 5000);
		FarmerMartOpen = Clock(FarmerMartOpen, d.FarmerMartOpen);
		FarmerMartClose = Clock(FarmerMartClose, d.FarmerMartClose);
		if (FarmerMartClose <= FarmerMartOpen)
		{
			FarmerMartOpen = d.FarmerMartOpen;
			FarmerMartClose = d.FarmerMartClose;
		}
		ResortHatId = CleanItemId(ResortHatId);
		ResortShirtId = CleanItemId(ResortShirtId);
		ResortPantsId = CleanItemId(ResortPantsId);
		return this;
	}

	private static string CleanItemId(string? raw)
	{
		string trimmed = (raw ?? "").Trim();
		if (trimmed.Length == 0)
		{
			return "";
		}
		string cleaned = trimmed.Replace("\r", "").Replace("\n", "").Replace("\t", "").Trim();
		return cleaned.Length <= 64 ? cleaned : cleaned[..64];
	}

	/// <summary>游戏时间（600～2600，分钟部分是 00～50 的整十）；不合法时用默认值。</summary>
	private static int Clock(int value, int fallback)
	{
		if (value < 600 || value > 2600 || value % 100 >= 60 || value % 10 != 0)
		{
			return fallback;
		}
		return value;
	}

	private static List<string> CleanIds(List<string>? ids)
	{
		List<string> result = new List<string>();
		HashSet<string> seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
		foreach (string id in ids ?? new List<string>())
		{
			string t = id?.Trim() ?? "";
			if (t.Length > 0 && seen.Add(t))
			{
				result.Add(t);
			}
		}
		return result;
	}

	/// <summary>清理按键配置：去空白、剔除无效键名与聊天冲突键（T / OemQuestion），无有效键时返回空串表示关闭键盘热键。</summary>
	private static string CleanHotkey(string? raw)
	{
		string trimmed = (raw ?? "").Trim();
		if (trimmed.Length == 0)
		{
			return "";
		}
		List<string> valid = new List<string>();
		HashSet<string> seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
		foreach (string part in trimmed.Split(',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries))
		{
			if (!IsValidKeyToken(part)
				|| part.Equals("None", System.StringComparison.OrdinalIgnoreCase)
				|| part.Equals("T", System.StringComparison.OrdinalIgnoreCase)
				|| part.Equals("OemQuestion", System.StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (seen.Add(part))
			{
				valid.Add(part);
			}
		}
		return string.Join(", ", valid);
	}

	private static bool IsValidKeyToken(string token)
	{
		if (token.Length == 0 || token.Length > 24 || !IsAsciiLetter(token[0]))
		{
			return false;
		}
		for (int i = 1; i < token.Length; i++)
		{
			char c = token[i];
			if (!IsAsciiLetter(c) && (c < '0' || c > '9'))
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
}
