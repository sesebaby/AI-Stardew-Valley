using System;
using System.Collections.Generic;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Persona;
using AISV.Game.Social;
using Microsoft.Xna.Framework.Graphics;

namespace AISV.UI.Shell;

/// <summary>外壳各页要用的东西：社交模拟的数据、村民目录、好感、对话记录、设置（改了马上存）。</summary>
public sealed class ShellContext
{
	public ShellContext(SocialSystem social, NpcDirectory npcs, Relationships relationships, ConversationLog conversations, Func<ModConfig> config, Action<ModConfig> saveConfig)
	{
		Social = social;
		Npcs = npcs;
		Relationships = relationships;
		Conversations = conversations;
		Config = config;
		SaveConfig = saveConfig;
	}

	public SocialSystem Social { get; }

	public NpcDirectory Npcs { get; }

	public Relationships Relationships { get; }

	public ConversationLog Conversations { get; }

	public Func<ModConfig> Config { get; }

	public Action<ModConfig> SaveConfig { get; }

	/// <summary>孩子的角色卡（跟着存档走）。</summary>
	public AISV.Core.Dialogue.ChildCards? KidCards { get; set; }

	/// <summary>农夫小超市。</summary>
	public AISV.Game.Store.MartService? Mart { get; set; }

	public AISV.Game.Store.BlindBoxService? Boxes { get; set; }

	public AISV.Game.Companions.SpousePlanner? Spouse { get; set; }

	/// <summary>村民自己的人生。</summary>
	public AISV.Game.Life.LifeService? Life { get; set; }

	/// <summary>小镇永久像素地标渲染器。</summary>
	public AISV.Game.Life.TownLandmarkRenderer? Landmarks { get; set; }

	/// <summary>心愿长期回馈服务。</summary>
	public AISV.Game.Life.LifeBenefitService? Benefits { get; set; }

	/// <summary>这个 mod 的文件夹。</summary>
	public string ModFolder { get; set; } = "";

	public AISV.Core.Ai.AiService? Ai { get; set; }

	public AISV.Game.Awareness.AwarenessSystem? Awareness { get; set; }

	/// <summary>mod ID 换成名字。</summary>
	public Func<string, string> ModName { get; set; } = id => id;

	public AISV.Game.Group.ResidentsService? Residents { get; set; }

	public AISV.Game.Messenger.MessengerService? Messenger { get; set; }

	public AISV.Game.Stories.StoryArcService? Arcs { get; set; }

	public AISV.Game.Outings.OutingService? Outings { get; set; }

	public AISV.Game.Outings.FormalDateService? FormalDates { get; set; }

	/// <summary>打开正式约会或反向求婚演出菜单（service，是否反向求婚）。</summary>
	public Action<AISV.Game.Outings.FormalDateService, bool>? OpenFormalDateMenu { get; set; }

	/// <summary>打开拍立得回忆墙。</summary>
	public Action? OpenPolaroidGallery { get; set; }

	/// <summary>外壳内部构造拍立得回忆墙页面的工厂（避免跨分支并发构建强耦合）。</summary>
	internal Func<ShellContext, ShellPage>? CreatePolaroidGallery { get; set; }

	public AISV.Game.World.MarketService? Market { get; set; }

	public AISV.Game.Companions.MeetupService? Meetups { get; set; }

	public AISV.Game.Companions.FarmHelpService? FarmHelp { get; set; }

	public AISV.Game.Companions.OfferDesk? Offers { get; set; }

	public AISV.Game.World.CommissionService? Commissions { get; set; }

	public AISV.Game.World.ErrandService? Errands { get; set; }

	public AISV.Game.World.LedgerService? Ledger { get; set; }

	public AISV.Game.World.Ecosystem? Eco { get; set; }

	public AISV.Game.Social.AppsService? Apps { get; set; }

	/// <summary>角色卡试聊：村民、草稿、你说的话、回来的一句（没成时为 null）。不记进对话。</summary>
	public Action<string, AISV.Core.Persona.CharacterCard, string, Action<string?>>? TryChat { get; set; }

	public AISV.Game.Favors.FavorService? Favors { get; set; }

	public AISV.Game.Gifts.AiGiftService? Gifts { get; set; }

	public AISV.Game.Companions.SpouseStoryService? Stories { get; set; }

	public AISV.Game.Social.WeeklyNewsService? News { get; set; }

	public AISV.Game.Social.GossipInterventionService? GossipIntervention { get; set; }

	public AISV.Game.Social.ReporterInterviewService? Reporter { get; set; }

	/// <summary>村民冷战、争吵与斗殴调度服务。</summary>
	public AISV.Game.Social.NpcConflictService? Conflicts { get; set; }

	/// <summary>打开村民冲突劝架/站队弹窗。</summary>
	public Action<AISV.Core.Social.Conflicts.NpcConflictRecord>? OpenConflictModal { get; set; }

	public AISV.Game.Promo.SoftPromoService? Promo { get; set; }

	public AISV.Core.Diagnostics.ILog Log { get; set; } = AISV.Core.Diagnostics.NullLog.Instance;

	/// <summary>当前存档的数据（没进存档时为空）。</summary>
	public Func<AISV.Core.Storage.DocumentStore?> Store { get; set; } = () => null;

	/// <summary>跑一遍自检（结果写到 debug/selfcheck.txt），回来时给出正常几项、要看的几项。</summary>
	public Action<Action<int, int>>? SelfCheck { get; set; }

	/// <summary>切换一键省流模式后的可选回调。</summary>
	public Action<ModConfig>? OnTokenSaverToggled { get; set; }

	/// <summary>导出农庄 Markdown 报告，返回文件路径（失败返回 null）。</summary>
	public Func<string?>? ExportFarmReport { get; set; }

	/// <summary>当前未读强提醒数量（供手机顶栏等徽标展示）。</summary>
	public Func<int>? StrongUnreadCount { get; set; }

	/// <summary>切换沉浸模式回调（true = 开启沉浸）。</summary>
	public Action<bool>? ToggleImmersion { get; set; }

	/// <summary>应用界面皮肤（cottage / forest / starry），返回提示文案或 null。</summary>
	public Func<string, string?>? ApplySkin { get; set; }

	/// <summary>导出自定义 NPC Content Patcher 内容包。</summary>
	public Func<CustomNpcDraft, string?, string?, ExportPackResult>? ExportCustomNpcPack { get; set; }

	/// <summary>导出自定义 NPC Content Patcher 内容包并支持改名迁移（第 4 参数为 previousNpcId）。</summary>
	public Func<CustomNpcDraft, string?, string?, string?, ExportPackResult>? ExportCustomNpcPackWithRename { get; set; }

	/// <summary>删除指定自定义 NPC 草稿与资源并重建 Content Patcher 内容包。</summary>
	public Func<string, DeletePackResult>? DeleteCustomNpcPack { get; set; }

	/// <summary>导出 640x380 居民身份证 PNG 与预览纹理。</summary>
	public Func<string?, CustomNpcDraft?, CharacterCard?, IdCardExportResult>? ExportIdCardPng { get; set; }

	/// <summary>执行结构化红绿灯健康自检。</summary>
	public Action<Action<SelfCheckSnapshot>>? RunTrafficLightCheck { get; set; }

	/// <summary>最近一次结构化自检快照。</summary>
	public SelfCheckSnapshot? LastSelfCheck { get; set; }

	/// <summary>读取已保存的自定义 NPC 草稿列表。</summary>
	public Func<IReadOnlyList<CustomNpcDraft>>? LoadCustomNpcDrafts { get; set; }

	/// <summary>打开自定义 NPC 角色工坊。</summary>
	public Action? OpenPersonaStudio { get; set; }

	/// <summary>生成工坊预览用的 64x128 四向行走图纹理。</summary>
	public Func<GraphicsDevice, CustomNpcAppearance, Texture2D>? BuildStudioSprite { get; set; }

	/// <summary>生成工坊预览用的 128x128 四宫格立绘纹理。</summary>
	public Func<GraphicsDevice, CustomNpcAppearance, Texture2D>? BuildStudioPortrait { get; set; }

	/// <summary>校验并安全加载自定义 PNG 散图。</summary>
	public Func<GraphicsDevice, string, int, int, (Texture2D? Tex, string? Error)>? LoadStudioPng { get; set; }

	/// <summary>获取星露谷 1.6 原版与 Mod 捏人部件目录（肤色、发型、上衣、裤装、可用村民立绘）。</summary>
	public Func<VanillaCreatorCatalog>? GetStudioVanillaCatalog { get; set; }

	/// <summary>读取家庭成长手账里的孩子成长快照列表。</summary>
	public Func<IReadOnlyList<AISV.Core.Family.FamilyKidSnapshot>>? FamilyKids { get; set; }

	/// <summary>读取家庭成长手账里的里程碑事件列表。</summary>
	public Func<IReadOnlyList<AISV.Core.Family.FamilyMilestoneSnapshot>>? FamilyMilestones { get; set; }

	/// <summary>读取家庭成长手账里的宠物异常状态指向性提醒。</summary>
	public Func<IReadOnlyList<AISV.Core.Family.FamilyPetAlertSnapshot>>? FamilyPetAlerts { get; set; }

	/// <summary>读取家庭/亲子拍立得列表。</summary>
	public Func<IReadOnlyList<AISV.Core.Romance.PolaroidEntry>>? FamilyPolaroids { get; set; }

	/// <summary>按文件名加载家庭拍立得纹理。</summary>
	public Func<string, Texture2D?>? LoadFamilyPolaroidTex { get; set; }

	/// <summary>打开家庭成长手账并切换到指定页签（0 = 成长档案，1 = 家庭手账，2 = 亲子拍立得）。</summary>
	public Action<int>? OpenFamilyJournal { get; set; }

	/// <summary>联机同步健康度指示（0 = 灰/单人或仅本地，1 = 琥珀/降级或同步中，2 = 绿/已连接同步）。</summary>
	public Func<(int Level, string Label, string Detail)>? SyncHealth { get; set; }

	/// <summary>读取周末拍卖沙龙的总览快照（预展、寄拍候选、历史档案）。</summary>
	public Func<AISV.Core.Auction.AuctionAppOverviewDto>? AuctionOverview { get; set; }

	/// <summary>提交委托寄拍物品（背包槽位、保留价），返回结果反馈。</summary>
	public Func<int, int, AISV.Core.Auction.AuctionBidActionResult>? AuctionConsign { get; set; }

	/// <summary>拍卖现场快速出价（加价百分比 10 / 25 / 50）。</summary>
	public Func<int, AISV.Core.Auction.AuctionBidActionResult>? AuctionPlaceBid { get; set; }

	/// <summary>拍卖现场让拍跳过本轮。</summary>
	public Action? AuctionPass { get; set; }

	/// <summary>读取拍卖现场 HUD 实时横幅快照。</summary>
	public Func<AISV.Core.Auction.AuctionHudSnapshot>? AuctionHud { get; set; }

	/// <summary>读取镇长竞选与市政议会总览快照。</summary>
	public Func<AISV.Core.Election.ElectionOverviewDto>? ElectionOverview { get; set; }

	/// <summary>报名参选下一届镇长竞选。</summary>
	public Func<AISV.Core.Election.ElectionActionResult>? ElectionRegister { get; set; }

	/// <summary>立即开启镇广场三轮辩论剧场。</summary>
	public Func<AISV.Core.Election.ElectionActionResult>? ElectionStartDebate { get; set; }

	/// <summary>在辩论剧场中提交玩家发言反驳。</summary>
	public Func<string, AISV.Core.Election.ElectionActionResult>? ElectionSubmitPitch { get; set; }

	/// <summary>打开木质黑板开票与胜选三选一 Buff 弹窗。</summary>
	public Action? ElectionOpenBallot { get; set; }

	/// <summary>胜选后选择 3 选 1 镇政 Buff（传入 TownBuffKind 整数值）。</summary>
	public Func<int, AISV.Core.Election.ElectionActionResult>? ElectionPickBuff { get; set; }

	/// <summary>在深度市政议会中表决拨款某项金币回收法案（传入 CouncilPolicyKind 整数值）。</summary>
	public Func<int, AISV.Core.Election.ElectionActionResult>? ElectionEnactPolicy { get; set; }

	/// <summary>读取镇民法庭与社区听证总览快照。</summary>
	public Func<AISV.Core.Court.CourtOverviewDto>? CourtOverview { get; set; }

	/// <summary>读取当前社区听证与质证剧场实时状态快照。</summary>
	public Func<AISV.Core.Court.CourtHearingStateDto>? CourtGetHearing { get; set; }

	/// <summary>开启或继续社区听证质证剧场。</summary>
	public Func<AISV.Core.Court.CourtActionResult>? CourtOpenHearing { get; set; }

	/// <summary>在听证质证剧场提交质证发言与选中物证 ID。</summary>
	public Func<string, string?, AISV.Core.Court.CourtActionResult>? CourtSubmitTurn { get; set; }

	/// <summary>在小镇悬案模式中指认嫌疑人。</summary>
	public Func<string, AISV.Core.Court.CourtActionResult>? CourtAccuse { get; set; }

	/// <summary>读取最新一期《鹈鹕镇周报》头版特刊数据。</summary>
	public Func<AISV.Core.Court.CourtNewspaperDto?>? CourtLatestNewspaper { get; set; }

	/// <summary>打开《鹈鹕镇周报》头版特刊弹窗。</summary>
	public Action? CourtOpenNewspaper { get; set; }

	/// <summary>按路径或文件名加载复古周报头版纹理。</summary>
	public Func<string, Texture2D?>? CourtLoadNewspaperTex { get; set; }

	/// <summary>按图片键加载小镇实景实拍纹理。</summary>
	public Func<string?, Texture2D?>? ResolvePhotoTexture { get; set; }

	/// <summary>读取全镇共享相册中的实景实拍记录列表。</summary>
	public Func<IReadOnlyList<AISV.Core.Looks.TownPhotoEntry>>? TownPhotos { get; set; }

	/// <summary>按年份聚合年度回顾「年度图鉴大赏」统计。</summary>
	public Func<int, AISV.Core.Looks.YearFashionFacts?>? YearFashionProvider { get; set; }

	/// <summary>打开海莉街头摄影展板。</summary>
	public Action? OpenHaleyExhibit { get; set; }

	/// <summary>读取星落餐吧换装舞会横幅状态（今晚预告/进行中/主题）。</summary>
	public Func<AISV.Core.Fashion.MasqueradeBannerDto>? MasqueradeBanner { get; set; }

	/// <summary>报名登台参加星落餐吧换装舞会走秀 PK（回调返回排队回执）。</summary>
	public Action<Action<AISV.Core.Fashion.MasqueradeEnterReply>>? MasqueradeEnterRunway { get; set; }

	/// <summary>获取今日「看衣猜人」候选穿搭题池。</summary>
	public Func<IReadOnlyList<AISV.Core.Apps.OutfitQuizCandidate>>? OutfitQuizPool { get; set; }

	/// <summary>合成「看衣猜人」候选穿搭的角色/剪影预览纹理。</summary>
	public Func<GraphicsDevice, AISV.Core.Apps.OutfitQuizCandidate, bool, Texture2D?>? BuildOutfitQuizPreview { get; set; }

	/// <summary>合成「看衣猜人」服饰配件展示条纹理。</summary>
	public Func<GraphicsDevice, string?, string?, string?, Texture2D?>? BuildOutfitAccessoryStrip { get; set; }

	/// <summary>按候选穿搭完整信息（含染色色值）合成「看衣猜人」服饰配件展示条纹理。</summary>
	public Func<GraphicsDevice, AISV.Core.Apps.OutfitQuizCandidate, Texture2D?>? BuildOutfitAccessoryStripForCandidate { get; set; }

	/// <summary>提交「看衣猜人」答题领奖并冲抵酒账或存入酒馆抵用券。</summary>
	public Action<int, int, Action<AISV.Core.Fashion.QuizClaimReply>>? ClaimOutfitQuizReward { get; set; }

	/// <summary>读取当前本机农夫的星落餐吧酒馆抵用券余额。</summary>
	public Func<int>? GetLocalSaloonVoucher { get; set; }

	/// <summary>查询当前本机农夫今日是否已领取过「看衣猜人」答题奖励。</summary>
	public Func<bool>? HasClaimedOutfitQuizToday { get; set; }

	/// <summary>异步请求 AI 生成今日「看衣猜人」趣味穿搭线索。</summary>
	public Action<Action<IReadOnlyDictionary<string, string>>>? RequestOutfitQuizAiClues { get; set; }

	/// <summary>异步请求 AI 批量生成今日「看衣猜人」深度人设线索与揭晓吐槽（按 NPC 内部名映射）。</summary>
	public Action<Action<IReadOnlyDictionary<string, AISV.Core.Apps.OutfitQuizAiEntry>>>? RequestOutfitQuizAiBundle { get; set; }

	/// <summary>异步向「看衣猜人」剪影当事人发起实时套话追问（AI 扮演回答 + 防剧透拦截 + 离线人设兜底）。</summary>
	public Action<AISV.Core.Apps.OutfitQuizProbeRequest, Action<AISV.Core.Apps.OutfitQuizProbeReply>>? RequestOutfitQuizProbe { get; set; }

	public string Display(string npc) => Npcs.Names.Display(npc);
}
