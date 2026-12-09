using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Social;
using AISV.Core.Text;
using AISV.UI.Persona;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Shell;

/// <summary>设置：左边分类，右边一张张卡片。改了马上生效并写进 config.json；更细的数值在 GMCM 里。</summary>
internal sealed class SettingsPage : ShellPage
{
	private abstract record Row(string Label, string Note)
	{
		/// <summary>只在满足时显示（比如总开关开着）。</summary>
		public Func<ModConfig, bool>? Shown { get; init; }

		/// <summary>按当前设置算出来的说明（不空时代替 Note）。</summary>
		public Func<ModConfig, string>? Status { get; init; }
	}

	private sealed record ToggleRow(string Label, string Note, Func<ModConfig, bool> Get, Action<ModConfig, bool> Set) : Row(Label, Note);

	private sealed record ChoiceRow(string Label, string Note, string[] Options, Func<ModConfig, int> Get, Action<ModConfig, int> Set) : Row(Label, Note);

	private sealed record InfoRow(string Label, string Note, Func<ModConfig, string> Value) : Row(Label, Note);

	private sealed record TextRow(string Label, string Note, string Placeholder, Func<ModConfig, string> Get, Action<ModConfig, string> Set) : Row(Label, Note);

	/// <summary>点了推进一页。</summary>
	private sealed record LinkRow(string Label, string Note, Func<ShellContext, ShellPage> Page) : Row(Label, Note);

	private static readonly int[] DailyTokenBudgets = { 0, 50000, 100000, 150000, 200000, 500000, 1000000 };

	private static readonly int[] SystemPromptCaps = { 0, 1200, 1600, 2200, 2800, 3400, 4000 };

	private static readonly int[] TalkMinutes = AISV.Core.Dialogue.TalkTime.Choices;

	private static readonly int[] WindowSizes = { 70, 80, 90, 100, 110, 125, 150 };

	private static readonly int[] PetDaily = { 1, 2, 3, 5, 8 };

	private static readonly int[] PetChances = { 10, 25, 40, 60 };

	private static readonly int[] RunawayChances = { 1, 3, 5, 10 };

	/// <summary>孩子长一档要几天：一周、两周、一季、两季、一年。</summary>
	private static readonly int[] GrowDays = { 7, 14, 28, 56, 112 };

	private static readonly string[] ChildModes = { "Off", "Line", "Chat" };

	private static readonly string[] HelpLevels = { "Light", "Normal", "Busy" };

	private static readonly int[] SpendLimits = { 0, 200, 400, 800, 1500 };

	private static readonly int[] MartOpens = { 700, 800, 900, 1000, 1100 };

	private static readonly int[] MartCloses = { 1500, 1600, 1700, 1800, 2000, 2200 };

	private static readonly int[] DailyLimits = { 3, 5, 6, 8, 10, 15 };

	private static readonly int[] ItemRequestChances = { 0, 5, 6, 10, 20, 35, 50 };

	private static readonly int[] WeeklyTexts = { 0, 1, 3, 4, 5, 7, 10 };

	private static readonly int[] ArcLimits = { 1, 2, 3, 4, 5 };

	private static readonly int[] LifeGoalCounts = { 1, 2, 3, 4, 5, 6 };

	private static readonly int[] PostDays = { 1, 2, 3, 4, 5, 7, 14 };

	private static readonly int[] FizzleSeasons = { 1, 2, 3, 4, 8 };

	private static readonly int[] Thresholds = { 50, 60, 70, 80, 90 };

	private static readonly int[] ExpulsionChances = { 0, 10, 25, 50, 75, 100 };

	private static readonly int[] OutingHearts = { 0, 2, 3, 4, 6, 8 };

	private static readonly int[] OutingCooldowns = { 0, 1, 2, 3, 7, 14 };

	private static readonly int[] OutingFriendship = { 0, 5, 10, 12, 20, 30, 50 };

	private static readonly int[] OfferChances = { 0, 5, 10, 12, 20, 30 };

	private static readonly int[] ModRumorLimits = { 5, 12, 25, 50, 100 };

	private static readonly int[] ScenesPerDay = { 0, 1, 2, 3, 4, 5 };

	private static readonly int[] CommissionCounts = { 0, 1, 2, 3, 4 };

	private static readonly int[] GiftCooldowns = { 1, 3, 7, 14, 28 };

	private static readonly int[] GiftHearts = { 0, 2, 3, 4, 6, 8 };

	private static readonly int[] GiftsPerDay = { 0, 1, 2, 3, 5 };

	private static readonly int[] StoryIntervals = { 2, 3, 5, 7, 10, 14, 21, 28 };

	private static readonly string[] StoryStyles = { "mixed", "romantic", "everyday", "adventure", "funny" };

	private static readonly string[] DramaLevels = { AISV.Core.Social.Drama.DramaRules.Cozy, AISV.Core.Social.Drama.DramaRules.Balanced, AISV.Core.Social.Drama.DramaRules.Dramatic };

	private static readonly string[] SceneStyles = { AISV.Core.Scenes.SceneStyle.Natural, AISV.Core.Scenes.SceneStyle.AmbientOnly, AISV.Core.Scenes.SceneStyle.Cinematic };

	private static readonly string[] ShellSkins = { "cottage", "forest", "starry" };

	private static readonly string[] DeskWallpapers = { "meadow", "forest", "night" };

	private static readonly string[] NoticeModes = { "all", "strong_only", "off" };

	private static string DaysLabel(int days) => days switch
	{
		7 => Tr.Get("shell.settings.days7", "一周"),
		14 => Tr.Get("shell.settings.days14", "两周"),
		28 => Tr.Get("shell.settings.days28", "一季"),
		56 => Tr.Get("shell.settings.days56", "两季"),
		_ => Tr.Get("shell.settings.days112", "一年")
	};

	private static int Nearest(int[] options, int value)
	{
		int best = 0;
		for (int i = 1; i < options.Length; i++)
		{
			if (Math.Abs(options[i] - value) < Math.Abs(options[best] - value))
			{
				best = i;
			}
		}
		return best;
	}

	private sealed record Category(string Title, string Description, List<(string Group, List<Row> Rows)> Groups);

	private sealed record RowLayout(string Label, string Note, int Width, LocalizedContentManager.LanguageCode Lang, string ShownLabel, string Line1, string? Line2, bool Truncated);

	private const int RowLeftPad = 20;

	private const int RowRightPad = 20;

	private const int RowControlGap = 20;

	private const int SingleRowHeight = 80;

	private const int NoteTopOffset = 42;

	private readonly Scroller _scroll = new Scroller();

	private readonly List<Category> _categories;

	private readonly Dictionary<Row, RowLayout> _rowLayouts = new Dictionary<Row, RowLayout>();

	private readonly List<(Row Row, RowLayout Layout, int ControlW, int Height)> _groupRows = new List<(Row, RowLayout, int, int)>();

	private readonly TextBox _search = new TextBox(null, null, Game1.smallFont, Hearth.Quill) { textLimit = 20, limitWidth = false };

	private readonly FieldSet _fields = new FieldSet();

	private readonly AISV.UI.Dialogue.TextArea _rowInput;

	private TextRow? _editingRow;

	private int _current;

	private Rectangle _detail;

	private string _lastQuery = "";

	private int _resetArmedUntil;

	private string _cachedSearchQuery = "";

	private long _cachedSearchSig;

	private LocalizedContentManager.LanguageCode _cachedSearchLang = (LocalizedContentManager.LanguageCode)(-1);

	private Category? _cachedSearchResult;

	public SettingsPage(ShellContext ctx) : base(ctx)
	{
		_rowInput = _fields.Add(120, "", singleLine: true);
		_categories = Build(ctx);
	}

	public override bool CapturesKeys => _search.Selected || _editingRow != null;

	private string Query => (_search.Text ?? "").Trim();

	private static List<Category> Build(ShellContext ctx)
	{
		string[] focus = { Tr.Get("shell.settings.focusNormal", "多说你的事"), Tr.Get("shell.settings.focusBalanced", "你和村民各半"), Tr.Get("shell.settings.focusVillagers", "只说村民的事") };
		string[] focusKeys = { GossipFocus.Normal, GossipFocus.Balanced, GossipFocus.VillagersOnly };
		List<Category> list = new List<Category>
		{
			new Category(Tr.Get("shell.settings.common", "常用"), Tr.Get("shell.settings.commonDesc", "最常改的几个开关。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.ai", "AI"), new List<Row>
				{
					new LinkRow(Tr.Get("shell.settings.gateway", "AI 连接"), Tr.Get("shell.settings.gatewayNoteOwn", "AI 网关地址、密钥、模型、思考档位"), ctx => new GatewayPage(ctx)),
					new LinkRow(Tr.Get("preset.title", "玩法预设"), Tr.Get("shell.settings.presetNote", "纯净对话、活态社交、完整生态：一次设好开哪些功能，token 用多用少"), ctx => new PresetPage(ctx)),
					new LinkRow(Tr.Get("shell.settings.aiStatus", "AI 状态"), Tr.Get("shell.settings.aiStatusNote", "现在好不好用、今天用了多少、最近为什么失败"), ctx => new AiStatusPage(ctx)),
					new LinkRow(Tr.Get("shell.settings.npcCompat", "村民和 NPC mod"), Tr.Get("shell.settings.npcCompatNote", "哪些村民用 AI，为什么；关掉谁、用哪些 mod 的村民"), ctx => new NpcCompatPage(ctx)),
					new ToggleRow(Tr.Get("shell.settings.aiFeatures", "AI 功能"), Tr.Get("shell.settings.aiFeaturesNote", "关掉后村民用游戏原来的台词，晚上也不整理八卦和日记"), c => c.AiOn, (c, v) => c.AiOn = v),
					new ToggleRow(Tr.Get("shell.settings.tokenSaver", "省流省 Token 模式"), Tr.Get("shell.settings.tokenSaverNote", "开启后自动精简提示词上下文与夜间后台任务，降低每日 Token 消耗"), c => c.TokenSaverMode, (c, v) => c.TokenSaverMode = v),
					new ChoiceRow(Tr.Get("shell.settings.dailyTokenBudget", "每日 Token 预算（0 = 不限）"), Tr.Get("shell.settings.dailyTokenBudgetNote", "当天消耗超过预算后自动暂停非关键后台生成；0 表示不限制"),
						DailyTokenBudgets.Select(n => n == 0 ? Tr.Get("shell.settings.budgetNone", "不限") : n.ToString("N0")).ToArray(),
						c => Nearest(DailyTokenBudgets, c.DailyTokenBudget), (c, i) => c.DailyTokenBudget = DailyTokenBudgets[i]),
					new ChoiceRow(Tr.Get("shell.settings.promptTokenCap", "系统提示词 Token 上限（0 = 不限）"), Tr.Get("shell.settings.promptTokenCapNote", "单次请求的提示词估算上限，超出后优先裁剪次要背景记忆（生效范围 1200～4000，0 = 不限）"),
						SystemPromptCaps.Select(n => n == 0 ? Tr.Get("shell.settings.budgetNone", "不限") : n.ToString("N0")).ToArray(),
						c => Nearest(SystemPromptCaps, c.SystemPromptTokenCap), (c, i) => c.SystemPromptTokenCap = SystemPromptCaps[i]),
					new TextRow(Tr.Get("shell.settings.fastModel", "轻量快速模型（空 = 自动）"), Tr.Get("shell.settings.fastModelNote", "闲聊、快捷判断与夜间压缩等轻量请求优先用这个模型；留空则沿用默认模型"), Tr.Get("shell.settings.modelFollowMain", "跟随主模型"), c => c.FastModel ?? "", (c, v) => c.FastModel = v),
					new TextRow(Tr.Get("shell.settings.storyModel", "剧情叙事模型（空 = 自动）"), Tr.Get("shell.settings.storyModelNote", "深聊、心事件、故事弧和重要剧情优先用这个模型；留空则沿用对话模型"), Tr.Get("shell.settings.modelFollowMain", "跟随主模型"), c => c.StoryModel ?? "", (c, v) => c.StoryModel = v),
					new ToggleRow(Tr.Get("shell.settings.playerStarts", "我先开口"), Tr.Get("shell.settings.playerStartsNote", "点村民时不等 TA 开场，直接打开回复框由你起话题；TA 有非说不可的话时还是 TA 先说。回复框里也能切换"), c => c.PlayerStartsTalk, (c, v) => c.PlayerStartsTalk = v),
					new ToggleRow(Tr.Get("shell.settings.quickReplies", "快捷回复"), Tr.Get("shell.settings.quickRepliesNote", "回复框里给三条“你可以这样接”：点一下直接说，右键改一改再发；和村民的话一起回来，不多花一次请求"), c => c.QuickRepliesOn, (c, v) => c.QuickRepliesOn = v),
					new ToggleRow(Tr.Get("shell.settings.portraitMotion", "立绘小动作"), Tr.Get("shell.settings.portraitMotionNote", "回复框里的立绘跟着表情动一下：开心轻跳，生气一抖，害羞脸红，难过偏冷"), c => c.PortraitMotionOn, (c, v) => c.PortraitMotionOn = v),
					new ChoiceRow(Tr.Get("shell.settings.talkMinutes", "聊天花的时间"), Tr.Get("shell.settings.talkMinutesNote", "当面聊一轮、群聊说一句，钟走几分钟（只在单人游戏里；聊完关掉对话框再走，最晚到 25:50）"),
						TalkMinutes.Select(m => m == 0 ? Tr.Get("shell.settings.talkFree", "不花时间") : Tr.Get("shell.settings.minutes", "{{n}} 分钟", ("n", m))).ToArray(),
						c => Nearest(TalkMinutes, c.MinutesPerReply), (c, i) => c.MinutesPerReply = TalkMinutes[i])
				}),
				(Tr.Get("shell.settings.uiGroup", "界面"), new List<Row>
				{
					new ChoiceRow(Tr.Get("desk.skins", "界面外观"), Tr.Get("desk.skinsNote", "外壳、对话框、群聊的配色都会跟着变。"),
						new[] { Tr.Get("desk.skin.cottage", "木屋"), Tr.Get("desk.skin.forest", "森林"), Tr.Get("desk.skin.starry", "星夜") },
						c => Math.Max(0, Array.IndexOf(ShellSkins, (c.ShellSkin ?? "").Trim().ToLowerInvariant())),
						(c, i) => c.ShellSkin = ShellSkins[i]),
					new ChoiceRow(Tr.Get("desk.walls", "壁纸"), Tr.Get("shell.settings.deskWallpaperNote", "手机与农场电脑桌面背景图案"),
						new[] { Tr.Get("desk.wall.meadow", "春日草地"), Tr.Get("desk.wall.forest", "林间黄昏"), Tr.Get("desk.wall.night", "星空小屋") },
						c => Math.Max(0, Array.IndexOf(DeskWallpapers, (c.DeskWallpaper ?? "").Trim().ToLowerInvariant())),
						(c, i) => c.DeskWallpaper = DeskWallpapers[i]),
					new ToggleRow(Tr.Get("shell.settings.compactShell", "紧凑外壳布局"), Tr.Get("shell.settings.compactShellNote", "收紧手机与电脑外壳顶栏和边距，一次显示更多内容"), c => c.CompactShell, (c, v) => c.CompactShell = v),
					new ChoiceRow(Tr.Get("shell.settings.noticeMode", "底部提示强度"), Tr.Get("shell.settings.noticeModeNote", "控制屏幕下方弱提示与强提醒条目的显示方式"),
						new[] { Tr.Get("shell.settings.noticeAll", "全部显示"), Tr.Get("shell.settings.noticeStrongOnly", "仅重要提醒"), Tr.Get("shell.settings.noticeOff", "全部关闭") },
						c => Math.Max(0, Array.IndexOf(NoticeModes, (c.NoticeMode ?? "").Trim().ToLowerInvariant())),
						(c, i) => c.NoticeMode = NoticeModes[i]),
					new ToggleRow(Tr.Get("shell.settings.immersionMode", "沉浸模式（隐藏悬浮提示）"), Tr.Get("shell.settings.immersionModeNote", "隐藏日常状态角标与非重要横幅；热键仍可打开手机、外壳和对话"), c => c.ImmersionMode, (c, v) =>
					{
						bool changed = c.ImmersionMode != v;
						c.ImmersionMode = v;
						if (changed)
						{
							ctx.ToggleImmersion?.Invoke(v);
						}
					}),
					new ChoiceRow(Tr.Get("shell.settings.windowSize", "窗口大小"), Tr.Get("shell.settings.windowSizeNote", "只改变窗口，字的大小不变"), WindowSizes.Select(n => n + "%").ToArray(), c => Nearest(WindowSizes, c.WindowPercent), (c, i) => c.WindowPercent = WindowSizes[i]),
					new LinkRow(Tr.Get("apps.manage.title", "显示哪些应用"), Tr.Get("shell.settings.appsNote", "把用不上的应用从应用页收起来"), ctx => new AISV.UI.Apps.AppShelfPage(ctx))
				}),
				(Tr.Get("shell.settings.profiles", "设定"), new List<Row>
				{
					new LinkRow(Tr.Get("shell.settings.myProfile", "我的设定"), Tr.Get("shell.settings.myProfileNote", "你是谁、为什么搬来、生日：村民会照着这些认识你"), ctx => new ProfilePage(ctx)),
					new LinkRow(Tr.Get("shell.settings.cards", "村民角色卡"), Tr.Get("shell.settings.cardsNote", "改写或补充某位村民的人设，所有存档通用"), ctx => new CardsPage(ctx)),
					new LinkRow(Tr.Get("studio.title", "可视化捏人工作台"), Tr.Get("shell.settings.personaStudioNote", "捏脸配色、写人设、试聊并导出居民身份证与内容包"), ctx => new PersonaStudioPage(ctx)),
					new ToggleRow(Tr.Get("config.customNpcStudio", "可视化捏人工作台"), Tr.Get("config.customNpcStudioDesc", "在电脑与手机应用内开启可视化捏人工作台与居民身份证导出。"), c => c.CustomNpcStudioOn, (c, v) => c.CustomNpcStudioOn = v),
					new ToggleRow(Tr.Get("config.customNpcAdventurer", "独立冒险家野外偶遇"), Tr.Get("config.customNpcAdventurerDesc", "定位为“独立冒险家”的自创成年村民会在矿洞、骷髅山洞、火山或森林中随机出现，可互动聊几句、分享战利品或现场邀请同行。"), c => c.CustomNpcAdventurerOn, (c, v) => c.CustomNpcAdventurerOn = v),
					new ToggleRow(Tr.Get("config.openApiExtensions", "开放 Mod 生态扩展接口"), Tr.Get("config.openApiExtensionsDesc", "允许兼容 Mod 通过开放 API 注册拍卖拍品、议会提案、临时背景与角色排除。"), c => c.OpenApiExtensionsOn, (c, v) => c.OpenApiExtensionsOn = v)
				}),
				(Tr.Get("shell.settings.social", "镇上的生活"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.gossip", "八卦和日记"), Tr.Get("shell.settings.gossipNote", "晚上把今天的事整理成八卦，顺便写日记"), c => c.RumorsOn, (c, v) => c.RumorsOn = v),
					new ToggleRow(Tr.Get("shell.settings.letters", "村民来信"), Tr.Get("shell.settings.lettersNote", "交情到了、很久没见时，村民会写信"), c => c.MailOn, (c, v) => c.MailOn = v)
				})
			}),
			new Category(Tr.Get("shell.settings.seenAndHeard", "看到听到"), Tr.Get("shell.settings.seenAndHeardDesc", "村民会记住你当着他们的面做的事。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.seenAndHeard", "看到听到"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.shEnable", "村民会注意到你做的事"), Tr.Get("shell.settings.shEnableNote", "看到了会记住，气不过会走过来找你说"), c => c.NoticingOn, (c, v) => c.NoticingOn = v),
					new ToggleRow(Tr.Get("shell.settings.shBubbles", "头上冒一句话"), Tr.Get("shell.settings.shBubblesNote", "没走过来的人可能随口说一句"), c => c.NoticeRemarks, (c, v) => c.NoticeRemarks = v),
					new ToggleRow(Tr.Get("shell.settings.mishapTeases", "第二天拿糗事打趣"), Tr.Get("shell.settings.mishapTeasesNote", "昨天翻垃圾桶被撞见、累倒在外面、炸了自家农场、送了人家讨厌的东西，今天路过知道的人会冒一句"), c => c.MishapTeases, (c, v) => c.MishapTeases = v),
					new ToggleRow(Tr.Get("shell.settings.shText", "走不过来就发消息"), Tr.Get("shell.settings.shTextNote", "想找你说却走不过来时，改用信使发一条"), c => c.NoticeByText, (c, v) => c.NoticeByText = v),
					new ToggleRow(Tr.Get("shell.settings.thief", "对偷窃有反应"), Tr.Get("shell.settings.thiefNote", "装了 Stardew Thief 时：看见的人会找你理论，失主发现少了东西，镇上会传开"), c => c.NoticeTheft, (c, v) => c.NoticeTheft = v)
				}),
				(Tr.Get("shell.settings.group", "群聊"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.groupInWorld", "在地图上聊"), Tr.Get("shell.settings.groupInWorldNote", "站在一起的村民会自己聊起来，按 T 在聊天框说话或点他们就能加入"), c => c.WorldGroupTalkOn, (c, v) => c.WorldGroupTalkOn = v),
					new ToggleRow(Tr.Get("shell.settings.tavernTalk", "周五酒馆听墙角"), Tr.Get("shell.settings.tavernTalkNote", "周五晚上七点到十点，酒馆里的村民更常自己聊：这一周的八卦，或者微醺时的真心话"), c => c.TavernTalkOn, (c, v) => c.TavernTalkOn = v) { Shown = c => c.WorldGroupTalkOn },
					new ToggleRow(Tr.Get("shell.settings.sayAloud", "聊天框说话村民听得到"), Tr.Get("shell.settings.sayAloudNote", "按 T 打开聊天框说话，身边 5 格内的村民听得到，愿意的会接话"), c => c.SayAloudOn, (c, v) => c.SayAloudOn = v)
				}),
				(Tr.Get("shell.settings.favors", "拜托和表白"), new List<Row>
				{
					new ChoiceRow(Tr.Get("shell.settings.itemRequest", "村民托你找东西的机会"), Tr.Get("shell.settings.itemRequestNote", "每天第一次聊天时，村民有这个机会托你带一样东西"), ItemRequestChances.Select(n => n + "%").ToArray(), c => Nearest(ItemRequestChances, c.WishOddsPercent), (c, i) => c.WishOddsPercent = ItemRequestChances[i]),
					new ToggleRow(Tr.Get("shell.settings.proposals", "对话里表白、求婚"), Tr.Get("shell.settings.proposalsNote", "交情够了，回复框里会出现开关，答不答应由村民决定"), c => c.CourtingOn, (c, v) => c.CourtingOn = v),
					new ToggleRow(Tr.Get("config.reverseProposal", "高好感反向求婚"), Tr.Get("config.reverseProposal.tip", "恋人好感达到 10 心且经历至少 2 次正式约会后，可能由 AI 主动挑选地点向你求婚。"), c => c.ReverseProposalOn, (c, v) => c.ReverseProposalOn = v),
					new ToggleRow(Tr.Get("config.shurabaWalkIn", "约会修罗场撞见"), Tr.Get("config.shurabaWalkIn.tip", "正式约会时，其他同样达到恋人关系的村民可能路过撞见并触发对峙剧情。"), c => c.ShurabaWalkInOn, (c, v) => c.ShurabaWalkInOn = v)
				}),
				(Tr.Get("shell.settings.outings", "约出去"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.inviteOut", "回复框里可以约出去"), Tr.Get("shell.settings.inviteOutNote", "去不去、去哪由村民决定；答应了就在约好的地方演一小段"), c => c.OutingsOn, (c, v) => c.OutingsOn = v),
					new ToggleRow(Tr.Get("config.formalDates", "正式约会演出"), Tr.Get("config.formalDates.tip", "在约会时根据过往共同记忆生成三幕式专属演出与分支抉择。"), c => c.FormalDatesOn, (c, v) => c.FormalDatesOn = v),
					new ToggleRow(Tr.Get("config.polaroidWall", "拍立得相片墙"), Tr.Get("config.polaroidWall.tip", "每次正式约会结束后生成带有 AI 配文的拍立得照片，收藏在手机相片墙里。"), c => c.PolaroidWallOn, (c, v) => c.PolaroidWallOn = v),
					new ChoiceRow(Tr.Get("shell.settings.inviteOutHearts", "几心起能约"), Tr.Get("shell.settings.inviteOutHeartsNote", "交情到了这个心数，回复框里才会出现开关"), OutingHearts.Select(n => Tr.Get("shell.settings.hearts", "{{n}} 心", ("n", n))).ToArray(), c => Nearest(OutingHearts, c.OutingHearts), (c, i) => c.OutingHearts = OutingHearts[i]),
					new ChoiceRow(Tr.Get("shell.settings.inviteOutAccepted", "答应后隔几天再约"), Tr.Get("shell.settings.inviteOutAcceptedNote", "村民自己没说时用这个"), OutingCooldowns.Select(n => Tr.Get("shell.settings.days", "{{n}} 天", ("n", n))).ToArray(), c => Nearest(OutingCooldowns, c.OutingRestAfterYes), (c, i) => c.OutingRestAfterYes = OutingCooldowns[i]),
					new ChoiceRow(Tr.Get("shell.settings.inviteOutRejected", "被拒后隔几天再约"), Tr.Get("shell.settings.inviteOutRejectedNote", "村民自己没说时用这个"), OutingCooldowns.Select(n => Tr.Get("shell.settings.days", "{{n}} 天", ("n", n))).ToArray(), c => Nearest(OutingCooldowns, c.OutingRestAfterNo), (c, i) => c.OutingRestAfterNo = OutingCooldowns[i]),
					new ChoiceRow(Tr.Get("shell.settings.inviteOutFriendship", "一起出去加的好感"), Tr.Get("shell.settings.inviteOutFriendshipNote", "演完那一段时加"), OutingFriendship.Select(n => n.ToString()).ToArray(), c => Nearest(OutingFriendship, c.OutingPoints), (c, i) => c.OutingPoints = OutingFriendship[i]),
					new ChoiceRow(Tr.Get("shell.settings.spouseOffer", "配偶主动约你的机会"), Tr.Get("shell.settings.spouseOfferNote", "配偶开口第一句有这个机会约你出去"), OfferChances.Select(n => n + "%").ToArray(), c => Nearest(OfferChances, c.SpouseAsksOutPercent), (c, i) => c.SpouseAsksOutPercent = OfferChances[i]),
					new ToggleRow(Tr.Get("shell.settings.hotSpouse", "和配偶的亲密场景"), Tr.Get("shell.settings.hotSpouseNote", "约会可以有成年人之间的亲密气氛，不露骨"), c => c.SpouseIntimacyOn, (c, v) => c.SpouseIntimacyOn = v) { Shown = c => c.AdultModuleOn }
				}),
				(Tr.Get("shell.settings.scenes", "偶遇"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.sceneEvents", "镇上的偶遇"), Tr.Get("shell.settings.sceneEventsNote", "每天挑几段村民的小场景，你到了那里就会碰上"), c => c.EncountersOn, (c, v) => c.EncountersOn = v),
					new ChoiceRow(Tr.Get("shell.settings.sceneStyle", "怎么演"), Tr.Get("shell.settings.sceneStyleNote", "自然：一个人走过来找你，几个人在旁边聊；也可以只旁听或都演成过场"),
						new[] { Tr.Get("shell.settings.sceneNatural", "自然"), Tr.Get("shell.settings.sceneAmbient", "只旁听"), Tr.Get("shell.settings.sceneCinematic", "过场") },
						c => Math.Max(0, Array.IndexOf(SceneStyles, AISV.Core.Scenes.SceneStyle.Normalize(c.EncounterStyle))), (c, i) => c.EncounterStyle = SceneStyles[i]) { Shown = c => c.EncountersOn },
					new ChoiceRow(Tr.Get("shell.settings.scenesPerDay", "每天最多几段"), Tr.Get("shell.settings.scenesPerDayNote", "同一个地方一天只挑一段"), ScenesPerDay.Select(n => n.ToString()).ToArray(), c => Nearest(ScenesPerDay, c.EncountersDaily), (c, i) => c.EncountersDaily = ScenesPerDay[i]) { Shown = c => c.EncountersOn },
					new ToggleRow(Tr.Get("shell.settings.sceneMemory", "记住看到的"), Tr.Get("shell.settings.sceneMemoryNote", "演完后说话的人会记得这件事，也会传成八卦"), c => c.EncountersRemembered, (c, v) => c.EncountersRemembered = v) { Shown = c => c.EncountersOn }
				}),
				(Tr.Get("shell.settings.festival", "节日"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.festivalAi", "节日上用 AI 说话"), Tr.Get("shell.settings.festivalAiNote", "把节日上的闲聊换成村民自己的话，还能邀请跳舞"), c => c.FestivalTalkOn, (c, v) => c.FestivalTalkOn = v)
				}),
				(Tr.Get("shell.settings.shEffects", "后果"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.shMood", "影响心情"), Tr.Get("shell.settings.shMoodNote", "看到的事会让村民当天心情变好或变差"), c => c.NoticingMovesMood, (c, v) => c.NoticingMovesMood = v),
					new ToggleRow(Tr.Get("shell.settings.shFriendship", "影响好感"), Tr.Get("shell.settings.shFriendshipNote", "村民说出心里话时，好感随之增减"), c => c.NoticingMovesHearts, (c, v) => c.NoticingMovesHearts = v),
					new ToggleRow(Tr.Get("shell.settings.shCold", "发火后不理人"), Tr.Get("shell.settings.shColdNote", "发过大火的村民一小时内第一次不跟你聊"), c => c.SilentTreatment, (c, v) => c.SilentTreatment = v)
				})
			}),
			new Category(Tr.Get("shell.settings.social", "镇上的生活"), Tr.Get("shell.settings.socialDesc", "八卦、信件、小剧场，还有村民之间的来往。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.gossipGroup", "八卦"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.gossip", "八卦和日记"), Tr.Get("shell.settings.gossipNote", "晚上把今天的事整理成八卦，顺便写日记"), c => c.RumorsOn, (c, v) => c.RumorsOn = v),
					new ChoiceRow(Tr.Get("shell.settings.focus", "八卦说谁"), Tr.Get("shell.settings.focusNote", "镇上的人更爱聊你，还是聊他们自己"), focus, c => Math.Max(0, Array.IndexOf(focusKeys, GossipFocus.Normalize(c.RumorSubject))), (c, i) => c.RumorSubject = focusKeys[i]),
					new ToggleRow(Tr.Get("shell.settings.socialGossip", "村民的事也传八卦"), Tr.Get("shell.settings.socialGossipNote", "村民之间的小事也会传开"), c => c.MeetupsBecomeRumors, (c, v) => c.MeetupsBecomeRumors = v),
					new ToggleRow(Tr.Get("shell.settings.authorMentions", "镇上偶尔聊到作者的作品"), Tr.Get("shell.settings.authorMentionsNote", "作者有新作品时，周报、八卦、居民群里偶尔提一句；手机 > 作者轶事 一直都在"), c => c.AuthorMentionsOn, (c, v) => c.AuthorMentionsOn = v),
					new ToggleRow(Tr.Get("options.gazette", "镇上的报纸"), Tr.Get("shell.settings.weeklyNewsNote", "每月 7、14、21、28 日晚上出一期《鹈鹕镇周报》，第二天早上送到信箱"), c => c.GazetteOn, (c, v) => c.GazetteOn = v),
					new ToggleRow(Tr.Get("shell.settings.modRumors", "接受其他 mod 的八卦"), Tr.Get("shell.settings.modRumorsNote", "其他 mod 可以交来今天发生的事，晚上一起整理"), c => c.RumorsFromMods, (c, v) => c.RumorsFromMods = v),
					new ChoiceRow(Tr.Get("shell.settings.modRumorsDaily", "每天最多收几条"), Tr.Get("shell.settings.modRumorsDailyNote", "所有 mod 加起来的数量"), ModRumorLimits.Select(n => n.ToString()).ToArray(), c => Nearest(ModRumorLimits, c.ModRumorsDaily), (c, i) => c.ModRumorsDaily = ModRumorLimits[i]) { Shown = c => c.RumorsFromMods }
				}),
				(Tr.Get("shell.settings.lettersGroup", "信件"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.letters", "村民来信"), Tr.Get("shell.settings.lettersNote", "交情到了、很久没见时，村民会写信"), c => c.MailOn, (c, v) => c.MailOn = v),
					new ToggleRow(Tr.Get("shell.settings.eventLetters", "事后来信"), Tr.Get("shell.settings.eventLettersNote", "节日、出游、生日收到心爱的礼物之后寄来的信"), c => c.MailAfterHeartScene, (c, v) => c.MailAfterHeartScene = v)
				}),
				(Tr.Get("shell.settings.giftsGroup", "村民送的礼物"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.aiGifts", "村民送的礼物有名字"), Tr.Get("shell.settings.aiGiftsNote", "村民送你的东西有自己的名字和描述，用送礼人的口吻写。心数里程碑的信里必带一件；聊天时由村民自己决定要不要当面送。关掉后信里附游戏自带的物品。"), c => c.VillagerGiftsOn, (c, v) => c.VillagerGiftsOn = v),
					new ChoiceRow(Tr.Get("shell.settings.aiGiftCooldown", "同一个人送礼间隔"), Tr.Get("shell.settings.aiGiftCooldownNote", "同一个村民两次送礼至少隔这么多天。里程碑信件不受限制。"), GiftCooldowns.Select(n => Tr.Get("shell.settings.days", "{{n}} 天", ("n", n))).ToArray(), c => Nearest(GiftCooldowns, c.GiftRestDays), (c, i) => c.GiftRestDays = GiftCooldowns[i]) { Shown = c => c.VillagerGiftsOn },
					new ChoiceRow(Tr.Get("shell.settings.aiGiftHearts", "聊天送礼的最低心数"), Tr.Get("shell.settings.aiGiftHeartsNote", "至少这么多心，村民才会在聊天时当面送你东西。"), GiftHearts.Select(n => Tr.Get("shell.settings.hearts", "{{n}} 心", ("n", n))).ToArray(), c => Nearest(GiftHearts, c.GiftHearts), (c, i) => c.GiftHearts = GiftHearts[i]) { Shown = c => c.VillagerGiftsOn },
					new ChoiceRow(Tr.Get("shell.settings.aiGiftsPerDay", "每天聊天送礼上限"), Tr.Get("shell.settings.aiGiftsPerDayNote", "一天里所有村民在聊天时当面送礼的总次数。"), GiftsPerDay.Select(n => n.ToString()).ToArray(), c => Nearest(GiftsPerDay, c.GiftsDaily), (c, i) => c.GiftsDaily = GiftsPerDay[i]) { Shown = c => c.VillagerGiftsOn }
				}),
				(Tr.Get("shell.settings.storiesGroup", "伴侣剧情"), new List<Row>
				{
					new ToggleRow(Tr.Get("options.chapters", "伴侣剧情"), Tr.Get("options.chapters.note", "结婚以后，伴侣隔几天会和你有一段小故事：写信给你、拜托你一件事、约你在某个地方见面演一场戏、有话想跟你说。几位伴侣轮流。需要 AI。"), c => c.SpouseChaptersOn, (c, v) => c.SpouseChaptersOn = v),
					new ChoiceRow(Tr.Get("options.chapterGap", "两段故事之间隔几天"), Tr.Get("options.chapterGap.note", "一段故事开始后，过多少天开始下一段（有几位伴侣时轮流）。"), StoryIntervals.Select(n => Tr.Get("shell.settings.days", "{{n}} 天", ("n", n))).ToArray(), c => Nearest(StoryIntervals, c.SpouseChapterGap), (c, i) => c.SpouseChapterGap = StoryIntervals[i]) { Shown = c => c.SpouseChaptersOn },
					new ChoiceRow(Tr.Get("shell.settings.storyStyle", "故事风格"), Tr.Get("shell.settings.storyStyleNote", "伴侣写的小故事偏哪种味道；随机就是每次挑最合适的。"),
						new[] { Tr.Get("shell.settings.storyMixed", "随机"), Tr.Get("shell.settings.storyRomantic", "浪漫"), Tr.Get("shell.settings.storyEveryday", "日常"), Tr.Get("shell.settings.storyAdventure", "小冒险"), Tr.Get("shell.settings.storyFunny", "搞笑") },
						c => Math.Max(0, Array.IndexOf(StoryStyles, c.SpouseChapterFlavor)), (c, i) => c.SpouseChapterFlavor = StoryStyles[i]) { Shown = c => c.SpouseChaptersOn }
				}),
				(Tr.Get("shell.settings.messenger", "信使"), new List<Row>
				{
					new ChoiceRow(Tr.Get("shell.settings.msgLimit", "每人每天能发几条"), Tr.Get("shell.settings.msgLimitNote", "给每位村民分别计数"), DailyLimits.Select(n => n.ToString()).ToArray(), c => Nearest(DailyLimits, c.TextsDaily), (c, i) => c.TextsDaily = DailyLimits[i]),
					new ChoiceRow(Tr.Get("shell.settings.villagerTexts", "村民每周主动发几条"), Tr.Get("shell.settings.villagerTextsNote", "闲聊、八卦、自拍……0 就是不主动发"), WeeklyTexts.Select(n => n.ToString()).ToArray(), c => Nearest(WeeklyTexts, c.VillagerTextsWeekly), (c, i) => c.VillagerTextsWeekly = WeeklyTexts[i])
				}),
				(Tr.Get("shell.settings.villageGroup", "村民之间"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.npcInteractions", "村民之间的来往"), Tr.Get("shell.settings.npcInteractionsNote", "每天晚上村民之间发生一两件小事"), c => c.VillagerMeetupsOn, (c, v) => c.VillagerMeetupsOn = v),
					new ToggleRow(Tr.Get("shell.settings.friendships", "村民关系会变"), Tr.Get("shell.settings.friendshipsNote", "这些小事会慢慢改变他们之间的关系"), c => c.VillagerBondsShift, (c, v) => c.VillagerBondsShift = v),
					new ToggleRow(Tr.Get("shell.settings.personality", "性格慢慢变化"), Tr.Get("shell.settings.personalityNote", "你怎么待人，村民会慢慢变得不一样"), c => c.TemperamentShifts, (c, v) => c.TemperamentShifts = v)
				}),
				(Tr.Get("shell.settings.dramaGroup", "是非和传闻"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.drama", "村民之间的是非"), Tr.Get("shell.settings.dramaNote", "八卦和你的话会让村民对彼此有看法，传闻也会越传越广"), c => c.DramaOn, (c, v) => c.DramaOn = v),
					new ChoiceRow(Tr.Get("shell.settings.dramaIntensity", "戏有多浓"), Tr.Get("shell.settings.dramaIntensityNote", "越浓，看法变得越快，传闻传得越远，村民说话也越冲"),
						new[] { Tr.Get("shell.settings.dramaCozy", "温和"), Tr.Get("shell.settings.dramaBalanced", "平常"), Tr.Get("shell.settings.dramaDramatic", "跌宕") },
						c => Math.Max(0, Array.IndexOf(DramaLevels, AISV.Core.Social.Drama.DramaRules.Intensity(c.DramaHeat))), (c, i) => c.DramaHeat = DramaLevels[i]) { Shown = c => c.DramaOn },
					new ToggleRow(Tr.Get("shell.settings.dramaGossip", "八卦会改变看法"), Tr.Get("shell.settings.dramaGossipNote", "听到别人的坏话或好话，村民对那人的态度会变"), c => c.RumorsMoveOpinions, (c, v) => c.RumorsMoveOpinions = v) { Shown = c => c.DramaOn },
					new ToggleRow(Tr.Get("shell.settings.dramaPlayer", "你的话也算数"), Tr.Get("shell.settings.dramaPlayerNote", "在村民面前替人说话或说人坏话，他会听进去几分"), c => c.FarmerCanSway, (c, v) => c.FarmerCanSway = v) { Shown = c => c.DramaOn },
					new ToggleRow(Tr.Get("shell.settings.dramaBadmouth", "背后说人"), Tr.Get("shell.settings.dramaBadmouthNote", "听了坏话的村民可能私下抱怨几句"), c => c.BackbitingOn, (c, v) => c.BackbitingOn = v) { Shown = c => c.DramaOn }
				}),
				(Tr.Get("shell.settings.adultGroup", "成年人的感情"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.moduleAdult", "成人模块"), Tr.Get("shell.settings.moduleAdultNote", "关闭时，所有成人向开关都不生效（各自的设置值会保留，重新开启后恢复）。"), c => c.AdultModuleOn, (c, v) => c.AdultModuleOn = v),
					new ToggleRow(Tr.Get("shell.settings.adultDrama", "成人关系戏"), Tr.Get("shell.settings.adultDramaNote", "成年村民之间可以有嫉妒、愧疚、夫妻闹别扭，不露骨；孩子不会有"), c => c.AdultDramaAllowed, (c, v) => c.AdultDramaAllowed = v) { Shown = c => c.AdultModuleOn },
					new ToggleRow(Tr.Get("shell.settings.infidelity", "允许已婚的人动摇"), Tr.Get("shell.settings.infidelityNote", "你在夫妻之间挑事时，已婚村民可能被你吸引而心里挣扎"), c => c.WaveringSpousesOn, (c, v) => c.WaveringSpousesOn = v) { Shown = c => c.AdultModuleOn && c.AdultDramaAllowed },
					new ToggleRow(Tr.Get("shell.settings.protectMarriages", "保护原作里的夫妻"), Tr.Get("shell.settings.protectMarriagesNote", "游戏本来的四对夫妻不会动摇，也不会和别人萌生恋情"), c => c.SafeguardGameCouples, (c, v) => c.SafeguardGameCouples = v)
				}),
				(Tr.Get("shell.settings.worldGroup", "世界"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.moduleWorld", "世界模块"), Tr.Get("shell.settings.moduleWorldNote", "市场行情、委托、生态读取、周报扩展等世界玩法"), c => c.WorldModuleOn, (c, v) => c.WorldModuleOn = v),
					new ToggleRow(Tr.Get("shell.settings.market", "市场"), Tr.Get("shell.settings.marketNote", "作物和加工品的出货价每天按行情浮动；直接卖给商店不受影响"), c => c.MarketOn, (c, v) => c.MarketOn = v) { Shown = c => c.WorldModuleOn },
					new ToggleRow(Tr.Get("shell.settings.commissions", "村民在委托板上贴委托"), Tr.Get("shell.settings.commissionsNote", "每天早上村民在委托板上贴新委托（送物品、采集、挖矿、拜访）。在委托板上接受或放弃，带着东西找发布者交付。接了没做完、过了期限，发布者好感会下降。"), c => c.JobBoardOn, (c, v) => c.JobBoardOn = v) { Shown = c => c.WorldModuleOn },
					new ChoiceRow(Tr.Get("shell.settings.commissionsPerDay", "每天新委托条数"), Tr.Get("shell.settings.commissionsPerDayNote", "每天早上贴几条新委托。板上没人接的最多 4 条。"), CommissionCounts.Select(n => n.ToString()).ToArray(), c => Nearest(CommissionCounts, c.JobsPostedDaily), (c, i) => c.JobsPostedDaily = CommissionCounts[i]) { Shown = c => c.WorldModuleOn && c.JobBoardOn },
					new ToggleRow(Tr.Get("shell.settings.errands", "给村民发委托"), Tr.Get("shell.settings.errandsNote", "出钱托村民找东西、代买、做菜或转送。报酬先交出去，没办成全额退回。"), c => c.ErrandsOn, (c, v) => c.ErrandsOn = v) { Shown = c => c.WorldModuleOn },
					new ToggleRow(Tr.Get("shell.settings.ledger", "村民账本"), Tr.Get("shell.settings.ledgerNote", "村民有自己的钱、随身物品和家当，可以向他们借钱"), c => c.PursesOn, (c, v) => c.PursesOn = v) { Shown = c => c.WorldModuleOn },
					new ToggleRow(Tr.Get("shell.settings.ledgerBubbles", "村民买东西时头顶说一句"), Tr.Get("shell.settings.ledgerBubblesNote", "你在旁边时才会看到"), c => c.ShoppingRemarks, (c, v) => c.ShoppingRemarks = v) { Shown = c => c.WorldModuleOn && c.PursesOn }
				}),
				(Tr.Get("shell.settings.auctionGroup", "拍卖沙龙"), new List<Row>
				{
					new ToggleRow(Tr.Get("config.auction.on", "启用周末拍卖沙龙"), Tr.Get("config.auction.onNote", "每周六 20:00 在社区中心或星落餐吧举办镇上拍卖会，支持现场竞价与委托寄拍"), c => c.AuctionOn, (c, v) => c.AuctionOn = v),
					new ToggleRow(Tr.Get("config.auction.underground", "暗市来路与传闻风波"), Tr.Get("config.auction.undergroundNote", "允许来路不明的拍品附带传闻标签，高风险赃物可能引发治安突袭与没收"), c => c.AuctionUndergroundOn, (c, v) => c.AuctionUndergroundOn = v) { Shown = c => c.AuctionOn },
					new ToggleRow(Tr.Get("config.auction.stageVfx", "拍卖舞台表现与头顶吐槽"), Tr.Get("config.auction.stageVfxNote", "开拍时显示倒计时木牌横幅、落槌光效与村民竞价心理气泡"), c => c.AuctionStageVfxOn, (c, v) => c.AuctionStageVfxOn = v) { Shown = c => c.AuctionOn }
				}),
				(Tr.Get("shell.settings.electionGroup", "镇长与议会"), new List<Row>
				{
					new ToggleRow(Tr.Get("config.election.on", "启用镇长竞选与市政"), Tr.Get("config.election.onNote", "每逢夏 14 与冬 14 在鹈鹕镇广场举办三轮辩论与黑板开票，胜选可启用全镇 Buff"), c => c.ElectionOn, (c, v) => c.ElectionOn = v),
					new ToggleRow(Tr.Get("config.election.deepCouncil", "深度市政议会模式"), Tr.Get("config.election.deepCouncilNote", "开启 14 天执政议会周期，支持铺路路灯、免费公交与医保补贴等金币回收法案表决"), c => c.ElectionDeepCouncilOn, (c, v) => c.ElectionDeepCouncilOn = v) { Shown = c => c.ElectionOn },
					new ToggleRow(Tr.Get("config.election.worldProps", "辩论舞台与市政木牌表现"), Tr.Get("config.election.worldPropsNote", "辩论与执政期间在镇广场展示讲台木牌、路灯与议会抗议标语等实景道具"), c => c.ElectionWorldPropsOn, (c, v) => c.ElectionWorldPropsOn = v) { Shown = c => c.ElectionOn }
				}),
				(Tr.Get("shell.settings.courtGroup", "社区听证与悬案"), new List<Row>
				{
					new ToggleRow(Tr.Get("config.court.hearingOn", "启用社区听证与质证"), Tr.Get("config.court.hearingOnNote", "当小镇发生争议事件时在广场或社区中心召开公开听证，支持呈交物证质证与社区劳动"), c => c.CourtHearingOn, (c, v) => c.CourtHearingOn = v),
					new ToggleRow(Tr.Get("config.court.mysteryOn", "启用小镇悬案物证调查"), Tr.Get("config.court.mysteryOnNote", "开启后在镇上散落可调查线索与物证，可在「镇民法庭」搜证分析并指认真凶"), c => c.CourtMysteryOn, (c, v) => c.CourtMysteryOn = v),
					new ToggleRow(Tr.Get("config.court.newspaperOn", "启用《鹈鹕镇周报》头版报道"), Tr.Get("config.court.newspaperOnNote", "每次听证或悬案结案后自动印制复古周报头版，记录判决结果与主题火漆印章"), c => c.CourtNewspaperOn, (c, v) => c.CourtNewspaperOn = v)
				}),
				(Tr.Get("shell.settings.fashionGroup", "小镇风尚与影像"), new List<Row>
				{
					new ToggleRow(Tr.Get("config.fashion.ecosystem", "启用小镇风尚与影像生态"), Tr.Get("config.fashion.ecosystemNote", "开启全镇穿搭感知、沙漠节改造、居民穿搭、实景拍照与换装舞会总开关"), c => c.EnableFashionEcosystem, (c, v) => c.EnableFashionEcosystem = v),
					new ToggleRow(Tr.Get("config.fashion.autoResort", "姜岛海滩自动换度假装"), Tr.Get("config.fashion.autoResortNote", "前往姜岛海滩度假区时无损托管四槽装备并自动换上度假装，离岛原样恢复"), c => c.AutoResortAttire, (c, v) => c.AutoResortAttire = v) { Shown = c => c.EnableFashionEcosystem },
					new ToggleRow(Tr.Get("config.fashion.npcOutfits", "居民不定期自主换装与互借衣橱"), Tr.Get("config.fashion.npcOutfitsNote", "村民按天气、季节与心情自主换穿原版衣裤、裙装与帽饰，好友间偶尔互借配饰可顺路帮还"), c => c.EnableNpcDailyOutfits, (c, v) => c.EnableNpcDailyOutfits = v) { Shown = c => c.EnableFashionEcosystem },
					new ToggleRow(Tr.Get("config.fashion.autoPhotos", "居民自主拍照与跨应用实景影像"), Tr.Get("config.fashion.autoPhotosNote", "村民自主自拍、海莉街拍与集体合影，并同步展示至鹈鹕图、周报、展板与农舍相片墙"), c => c.EnableNpcAutoPhotos, (c, v) => c.EnableNpcAutoPhotos = v) { Shown = c => c.EnableFashionEcosystem },
					new ToggleRow(Tr.Get("config.fashion.masquerade", "星落餐吧双周周五换装舞会"), Tr.Get("config.fashion.masqueradeNote", "每两周周五晚 19:00 在星落餐吧搭设 T 台走秀 PK（与拍卖会同夜互斥），支持多农夫同台评比"), c => c.EnableMasqueradeBall, (c, v) => c.EnableMasqueradeBall = v) { Shown = c => c.EnableFashionEcosystem },
					new ToggleRow(Tr.Get("config.fashion.curiosities", "诅咒假人、实体戴帽与风尚悬案彩蛋"), Tr.Get("config.fashion.curiositiesNote", "触发诅咒假人夜半换装吐槽、海胆/马/宠物/外星人稻草人戴帽围观及法庭服饰悬案"), c => c.EnableFashionCuriosities, (c, v) => c.EnableFashionCuriosities = v) { Shown = c => c.EnableFashionEcosystem },
					new TextRow(Tr.Get("config.fashion.resortHat", "姜岛度假装自选帽子 ID"), Tr.Get("config.fashion.resortHatNote", "留空使用默认草帽；可填原版限定 ID 如 (H)28"), Tr.Get("config.fashion.resortDefault", "默认度假装"), c => c.ResortHatId ?? "", (c, v) => c.ResortHatId = v) { Shown = c => c.EnableFashionEcosystem && c.AutoResortAttire },
					new TextRow(Tr.Get("config.fashion.resortShirt", "姜岛度假装自选上衣 ID"), Tr.Get("config.fashion.resortShirtNote", "留空使用默认热带上衣；可填原版限定 ID 如 (S)1042"), Tr.Get("config.fashion.resortDefault", "默认度假装"), c => c.ResortShirtId ?? "", (c, v) => c.ResortShirtId = v) { Shown = c => c.EnableFashionEcosystem && c.AutoResortAttire },
					new TextRow(Tr.Get("config.fashion.resortPants", "姜岛度假装自选下装 ID"), Tr.Get("config.fashion.resortPantsNote", "留空使用默认沙滩短裤；可填原版限定 ID 如 (P)15"), Tr.Get("config.fashion.resortDefault", "默认度假装"), c => c.ResortPantsId ?? "", (c, v) => c.ResortPantsId = v) { Shown = c => c.EnableFashionEcosystem && c.AutoResortAttire }
				}),
				(Tr.Get("shell.settings.companionsGroup", "同伴"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.moduleCompanions", "同伴模块"), Tr.Get("shell.settings.moduleCompanionsNote", "村民跟随、帮工、约好时间上门帮忙（联机时只有主机能带人）"), c => c.CompanionModuleOn, (c, v) => c.CompanionModuleOn = v),
					new ToggleRow(Tr.Get("shell.settings.aiProposals", "村民主动提议"), Tr.Get("shell.settings.aiProposalsNote", "聊天时村民可能说要跟你去、帮你干活、约你见面，聊完你来决定"), c => c.VillagersOfferHelp, (c, v) => c.VillagersOfferHelp = v) { Shown = c => c.CompanionModuleOn },
					new ToggleRow(Tr.Get("shell.settings.meetupCompany", "见面后陪你走一段"), Tr.Get("shell.settings.meetupCompanyNote", "约好见面的村民看见你会迎上来先开口，之后跟着你走两小时左右，到点自己回家"), c => c.MeetupCompany, (c, v) => c.MeetupCompany = v) { Shown = c => c.CompanionModuleOn },
					new ToggleRow(Tr.Get("shell.settings.seekIndoors", "进屋找你"), Tr.Get("shell.settings.seekIndoorsNote", "约见、收债、有心事的村民找你时，你在附近的屋里也会推门进来；你家要够熟才进"), c => c.SeekIndoors, (c, v) => c.SeekIndoors = v),
					new ToggleRow(Tr.Get("shell.settings.crewMines", "同伴陪你下矿"), Tr.Get("shell.settings.crewMinesNote", "允许招募的同伴跟着进矿洞、头骨山洞和火山地牢，一起挖矿、打怪并危急救场"), c => c.CrewMinesOn, (c, v) => c.CrewMinesOn = v) { Shown = c => c.CompanionModuleOn },
					new ToggleRow(Tr.Get("shell.settings.mineBanter", "下矿轻量气泡吐槽"), Tr.Get("shell.settings.mineBanterNote", "下矿遇到怪潮、残血、稀有矿或矿层里程碑时，同伴在头顶冒简短吐槽与战术回应"), c => c.MineBanterOn, (c, v) => c.MineBanterOn = v) { Shown = c => c.CompanionModuleOn }
				}),
				(Tr.Get("config.multiplayer", "联机与多农夫"), new List<Row>
				{
					new ToggleRow(Tr.Get("config.multiplayer.parity", "联机客机平权"), Tr.Get("config.multiplayer.parityNote", "开启后农场帮手与房主共享电话约见、小超市协同及孩子走失同步"), c => c.MultiplayerParityOn, (c, v) => c.MultiplayerParityOn = v),
					new ToggleRow(Tr.Get("config.multiplayer.rp", "多农夫同档感知与修罗场"), Tr.Get("config.multiplayer.rpNote", "村民能分辨同档的各位农夫，记住各自关系并在修罗场上下文中提及"), c => c.MultiFarmerRpOn, (c, v) => c.MultiFarmerRpOn = v),
					new ToggleRow(Tr.Get("config.multiplayer.busyBubble", "他人交谈中头顶气泡"), Tr.Get("config.multiplayer.busyBubbleNote", "联机时另一位农夫正在和村民交谈时，在该村民头顶显示防冲突提示气泡"), c => c.MultiplayerBusyBubbleOn, (c, v) => c.MultiplayerBusyBubbleOn = v)
				}),
				(Tr.Get("shell.settings.arcs", "小剧场"), new List<Row>
				{
					new ChoiceRow(Tr.Get("shell.settings.arcLimit", "同时进行几出"), Tr.Get("shell.settings.arcLimitNote", "每周三看看镇上有没有新故事，进行中的够数了就不再开新的"), ArcLimits.Select(n => n.ToString()).ToArray(), c => Nearest(ArcLimits, c.StorylinesAtOnce), (c, i) => c.StorylinesAtOnce = ArcLimits[i]),
					new ToggleRow(Tr.Get("shell.settings.arcScene", "收尾时演一段"), Tr.Get("shell.settings.arcSceneNote", "结束小剧场时，在游戏里把结局演出来"), c => c.FinaleScenesOn, (c, v) => c.FinaleScenesOn = v),
					new ToggleRow(Tr.Get("shell.settings.leaveTown", "可能有人离开小镇"), Tr.Get("shell.settings.leaveTownNote", "全镇都容不下某人时，小剧场可能以他离开收场（Jas、Vincent、Leo 和你的配偶不会）"), c => c.DepartureStoriesOn, (c, v) => c.DepartureStoriesOn = v),
					new ChoiceRow(Tr.Get("shell.settings.leaveTownChance", "离开小镇的故事多常见"), Tr.Get("shell.settings.leaveTownChanceNote", "每次看新故事时，允许写这种故事的机会"), ExpulsionChances.Select(n => n + "%").ToArray(), c => Nearest(ExpulsionChances, c.DepartureHintPercent), (c, i) => c.DepartureHintPercent = ExpulsionChances[i]),
					new ChoiceRow(Tr.Get("shell.settings.leaveTownThreshold", "积怨多深才会被盯上"), Tr.Get("shell.settings.leaveTownThresholdNote", "全镇对一个人的敌意超过这个比例，他才会出现在离开小镇的人选里"), Thresholds.Select(n => n + "%").ToArray(), c => Nearest(Thresholds, c.DepartureGrudgePercent), (c, i) => c.DepartureGrudgePercent = Thresholds[i]),
					new ToggleRow(Tr.Get("shell.settings.leaveTownReturn", "离开的人可能回来"), Tr.Get("shell.settings.leaveTownReturnNote", "镇上可能演一出要不要接他回来的戏"), c => c.ReturnStoriesOn, (c, v) => c.ReturnStoriesOn = v),
					new ChoiceRow(Tr.Get("shell.settings.leaveTownReturnChance", "回来的故事多常见"), Tr.Get("shell.settings.leaveTownReturnChanceNote", "有人离开过时，每次看新故事允许写这种故事的机会"), ExpulsionChances.Select(n => n + "%").ToArray(), c => Nearest(ExpulsionChances, c.ReturnHintPercent), (c, i) => c.ReturnHintPercent = ExpulsionChances[i]),
					new ChoiceRow(Tr.Get("shell.settings.arcPostDays", "散场后几天还在聊"), Tr.Get("shell.settings.arcPostDaysNote", "结局后这几天里第一次见面，村民会先说起这件事"), PostDays.Select(n => Tr.Get("shell.settings.days", "{{n}} 天", ("n", n))).ToArray(), c => Nearest(PostDays, c.AfterwordDays), (c, i) => c.AfterwordDays = PostDays[i]),
					new ChoiceRow(Tr.Get("shell.settings.arcFizzle", "几季没进展就作罢"), Tr.Get("shell.settings.arcFizzleNote", "一个目标都没办成的小剧场，过了这么多季就不了了之"), FizzleSeasons.Select(n => Tr.Get("shell.settings.seasons", "{{n}} 季", ("n", n))).ToArray(), c => Nearest(FizzleSeasons, c.StorylineStaleSeasons), (c, i) => c.StorylineStaleSeasons = FizzleSeasons[i])
				}),
				(Tr.Get("shell.settings.life", "村民的人生"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.lifeOn", "村民有自己的心愿"), Tr.Get("shell.settings.lifeOnNote", "村民慢慢做成自己想做的事，走到某一步会托你帮忙，达成时请你去看；暗生好感的村民可能交往"), c => c.LifeOn, (c, v) => c.LifeOn = v),
					new ChoiceRow(Tr.Get("shell.settings.lifeGoals", "同时几位在忙"), Tr.Get("shell.settings.lifeGoalsNote", "每周看一次，有空位时再有一位村民开始新的心愿"), LifeGoalCounts.Select(n => n.ToString()).ToArray(), c => Nearest(LifeGoalCounts, c.LifeGoalsAtOnce), (c, i) => c.LifeGoalsAtOnce = LifeGoalCounts[i]) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.lifeWeddings", "村民之间的婚礼"), Tr.Get("shell.settings.lifeWeddingsNote", "交往久了可能订婚，一周后在镇广场办婚礼；关掉就只交往。还要开着“村民之间可能产生好感”"), c => c.LifeWeddings, (c, v) => c.LifeWeddings = v) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.lifeJobs", "心愿达成后换工作"), Tr.Get("shell.settings.lifeJobsNote", "有的村民做成以后换了工作，账本和聊天里跟着变"), c => c.LifeJobs, (c, v) => c.LifeJobs = v) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.lifeSetbacks", "心愿中途挫折与救场"), Tr.Get("shell.settings.lifeSetbacksNote", "心愿推进到一半时可能遇到波折并向你求助救场"), c => c.LifeSetbacksOn, (c, v) => c.LifeSetbacksOn = v) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.lifeCohabitation", "婚后同居与串门生态"), Tr.Get("shell.settings.lifeCohabitationNote", "结婚后的村民会搬到一起作息，并时常相互串门探望"), c => c.LifeCohabitationOn, (c, v) => c.LifeCohabitationOn = v) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.lifeLandmarks", "心愿镇上永久地标"), Tr.Get("shell.settings.lifeLandmarksNote", "心愿达成后在镇上留下可查看互动的永久像素地标"), c => c.LifeLandmarksOn, (c, v) => c.LifeLandmarksOn = v) { Shown = c => c.LifeOn },
					new ToggleRow(Tr.Get("shell.settings.npcConflicts", "村民冷战争吵与劝架"), Tr.Get("shell.settings.npcConflictsNote", "关系僵硬或婚后闹别扭的村民会冷战、争吵甚至斗殴，支持玩家出面劝架或站队"), c => c.NpcConflictsOn, (c, v) => c.NpcConflictsOn = v),
					new ToggleRow(Tr.Get("shell.settings.growth", "村民随经历成长"), Tr.Get("shell.settings.growthNote", "交情深了、做成心愿、结婚换工作以后，村民会在原来的脾气上慢慢变一点；整个改写过性格的村民不动"), c => c.VillagerGrowth, (c, v) => c.VillagerGrowth = v)
				})
			}),
			new Category(Tr.Get("shell.settings.home", "家里"), Tr.Get("shell.settings.homeDesc", "配偶、孩子和宠物。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.spouse", "配偶"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.kissMenu", "点配偶先选聊天还是亲吻"), Tr.Get("shell.settings.kissMenuNote", "今天还能亲（抱）的时候，配偶头顶弹出小圆盘；关掉就直接聊天，按住跳过键点配偶照样能亲"), c => c.KissChoiceMenu, (c, v) => c.KissChoiceMenu = v),
					new ToggleRow(Tr.Get("shell.settings.spousePlan", "配偶的日常安排"), Tr.Get("shell.settings.spousePlanNote", "婚后配偶每天自己安排：帮忙干农活、去镇上、看店、带孩子；手机“家务安排”里可以改"), c => c.SpousePlanner, (c, v) => c.SpousePlanner = v),
					new ChoiceRow(Tr.Get("shell.settings.spouseHelp", "帮忙勤快程度"), Tr.Get("shell.settings.spouseHelpNote", "每样活最多干多少"), new[] { Tr.Get("shell.settings.helpLight", "轻松"), Tr.Get("shell.settings.helpNormal", "一般"), Tr.Get("shell.settings.helpBusy", "勤快") },
						c => Math.Max(0, Array.IndexOf(HelpLevels, c.SpouseHelpLevel)), (c, i) => c.SpouseHelpLevel = HelpLevels[i]) { Shown = c => c.SpousePlanner },
					new ChoiceRow(Tr.Get("shell.settings.spouseHarvestTo", "收获的东西放哪"), Tr.Get("shell.settings.spouseHarvestToNote", "收获箱在手机“家务安排”里领取；放出货箱就当晚卖掉"), new[] { Tr.Get("shell.settings.toChest", "收获箱"), Tr.Get("shell.settings.toBin", "出货箱") },
						c => c.SpouseHarvestTo == "Bin" ? 1 : 0, (c, i) => c.SpouseHarvestTo = i == 1 ? "Bin" : "Chest") { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseWater", "浇水"), "", c => c.SpouseWaters, (c, v) => c.SpouseWaters = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseHarvest", "收获"), "", c => c.SpouseHarvests, (c, v) => c.SpouseHarvests = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseAnimals", "照顾动物"), Tr.Get("shell.settings.spouseAnimalsNote", "补干草、抚摸、捡蛋"), c => c.SpouseTendsAnimals, (c, v) => c.SpouseTendsAnimals = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseClear", "清理农场"), Tr.Get("shell.settings.spouseClearNote", "只清杂草、石头、树枝，不砍树，不动你放的东西"), c => c.SpouseClears, (c, v) => c.SpouseClears = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseGreenhouse", "温室"), "", c => c.SpouseGreenhouse, (c, v) => c.SpouseGreenhouse = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spousePonds", "鱼塘"), Tr.Get("shell.settings.spousePondsNote", "收鱼塘的产出"), c => c.SpouseFishPonds, (c, v) => c.SpouseFishPonds = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseMachines", "收加工机器"), Tr.Get("shell.settings.spouseMachinesNote", "把做好的东西收进收获箱"), c => c.SpouseMachines, (c, v) => c.SpouseMachines = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseOut", "去镇上"), Tr.Get("shell.settings.spouseOutNote", "找人聊天、买东西"), c => c.SpouseGoesOut, (c, v) => c.SpouseGoesOut = v) { Shown = c => c.SpousePlanner },
					new ChoiceRow(Tr.Get("shell.settings.spouseSpend", "每天最多花多少"), Tr.Get("shell.settings.spouseSpendNote", "花的是配偶自己的钱"), SpendLimits.Select(n => n + "g").ToArray(), c => Nearest(SpendLimits, c.SpouseSpendDaily), (c, i) => c.SpouseSpendDaily = SpendLimits[i]) { Shown = c => c.SpousePlanner && c.SpouseGoesOut },
					new ToggleRow(Tr.Get("shell.settings.spouseShop", "去小超市看店"), Tr.Get("shell.settings.spouseShopNote", "建了农夫小超市时，配偶会去当收银员"), c => c.SpouseMindsShop, (c, v) => c.SpouseMindsShop = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.spouseKids", "带孩子玩"), "", c => c.SpousePlaysWithKids, (c, v) => c.SpousePlaysWithKids = v) { Shown = c => c.SpousePlanner },
					new ToggleRow(Tr.Get("shell.settings.roommatePlan", "室友也这样安排"), "", c => c.RoommatePlans, (c, v) => c.RoommatePlans = v) { Shown = c => c.SpousePlanner }
				}),
				(Tr.Get("shell.settings.kids", "孩子"), new List<Row>
				{
					new ChoiceRow(Tr.Get("shell.settings.childTalk", "孩子说话"), Tr.Get("shell.settings.childTalkNote", "会走路以后：不变（游戏原来的样子）、每天一句、能来回聊几句；孩子的性格可以写在村民角色卡里"),
						new[] { Tr.Get("shell.settings.childOff", "不变"), Tr.Get("shell.settings.childLine", "每天一句"), Tr.Get("shell.settings.childChat", "能聊几句") },
						c => Math.Max(0, Array.IndexOf(ChildModes, c.ChildTalkMode)), (c, i) => c.ChildTalkMode = ChildModes[i]),
					new ToggleRow(Tr.Get("shell.settings.runaway", "孩子离家出走"), Tr.Get("shell.settings.runawayNote", "孩子偶尔跑到农场上躲起来玩，要你去找；靠近会听到笑声"), c => c.ChildRunaway, (c, v) => c.ChildRunaway = v),
					new ChoiceRow(Tr.Get("shell.settings.runawayChance", "每天跑出去的机会"), Tr.Get("shell.settings.runawayChanceNote", "上午检查一次；同一个孩子至少隔两周"), RunawayChances.Select(n => n + "%").ToArray(), c => Nearest(RunawayChances, c.ChildRunawayPercent), (c, i) => c.ChildRunawayPercent = RunawayChances[i]) { Shown = c => c.ChildRunaway },
					new ToggleRow(Tr.Get("shell.settings.kidsGrow", "孩子会长大"), Tr.Get("shell.settings.kidsGrowNote", "会走路以后还会长到上学的年纪、再成少年：换样子，说话跟着长大；你陪得多少会养成不同的性子"), c => c.KidsGrowUp, (c, v) => c.KidsGrowUp = v),
					new ChoiceRow(Tr.Get("shell.settings.kidSchoolDays", "多久到上学的年纪"), Tr.Get("shell.settings.kidSchoolDaysNote", "从学会走路算起"), GrowDays.Select(DaysLabel).ToArray(), c => Nearest(GrowDays, c.KidSchoolDays), (c, i) => c.KidSchoolDays = GrowDays[i]) { Shown = c => c.KidsGrowUp },
					new ChoiceRow(Tr.Get("shell.settings.kidTeenDays", "多久成少年"), Tr.Get("shell.settings.kidTeenDaysNote", "从到上学的年纪算起"), GrowDays.Select(DaysLabel).ToArray(), c => Nearest(GrowDays, c.KidTeenDays), (c, i) => c.KidTeenDays = GrowDays[i]) { Shown = c => c.KidsGrowUp },
					new ToggleRow(Tr.Get("shell.settings.kidOutings", "孩子出门"), Tr.Get("shell.settings.kidOutingsNote", "上学的孩子在佩妮上课的日子去教室（可以去看）；少年周末去镇上逛"), c => c.KidOutings, (c, v) => c.KidOutings = v) { Shown = c => c.KidsGrowUp },
					new ToggleRow(Tr.Get("shell.settings.kidSpecialties", "少年专长与卧室摆件"), Tr.Get("shell.settings.kidSpecialtiesNote", "少年阶段会根据日常互动养成兴趣专长，并在卧室墙角逐步多出对应演进摆件"), c => c.KidSpecialtiesOn, (c, v) => c.KidSpecialtiesOn = v) { Shown = c => c.KidsGrowUp },
					new ToggleRow(Tr.Get("shell.settings.familyEvents", "周末亲子出游与纪念日"), Tr.Get("shell.settings.familyEventsNote", "开启周末亲子出游、佩妮家访与婚后纪念日，并记录进家庭成长手账"), c => c.FamilyEventsOn, (c, v) => c.FamilyEventsOn = v)
				}),
				(Tr.Get("shell.settings.pets", "宠物"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.petThoughts", "宠物的心里话"), Tr.Get("shell.settings.petThoughtsNote", "你在宠物旁边时，它偶尔冒一句心里话（灰色泡泡）；暂时不能和宠物对话"), c => c.PetThoughts, (c, v) => c.PetThoughts = v),
					new ToggleRow(Tr.Get("shell.settings.petDirectionalHints", "宠物异常状态指向性提醒"), Tr.Get("shell.settings.petDirectionalHintsNote", "水碗空了或需要照料时，宠物会冒出对应方向的提醒泡泡"), c => c.PetDirectionalHintsOn, (c, v) => c.PetDirectionalHintsOn = v) { Shown = c => c.PetThoughts },
					new ChoiceRow(Tr.Get("shell.settings.petDaily", "每只每天最多几句"), "", PetDaily.Select(n => n.ToString()).ToArray(), c => Nearest(PetDaily, c.PetThoughtsDaily), (c, i) => c.PetThoughtsDaily = PetDaily[i]) { Shown = c => c.PetThoughts },
					new ChoiceRow(Tr.Get("shell.settings.petChance", "多常冒一句"), Tr.Get("shell.settings.petChanceNote", "你在旁边时每 10 分钟的机会"), PetChances.Select(n => n + "%").ToArray(), c => Nearest(PetChances, c.PetThoughtsPercent), (c, i) => c.PetThoughtsPercent = PetChances[i]) { Shown = c => c.PetThoughts }
				})
			}),
			new Category(Tr.Get("shell.settings.mart", "小超市"), Tr.Get("shell.settings.martDesc", "自己的农夫小超市，和镇上的商店抢生意。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.mart", "小超市"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.martOn", "农夫小超市"), Tr.Get("shell.settings.martOnNote", "去 Robin 的木匠铺建一间，放货架上架，村民会来买"), c => c.FarmerMart, (c, v) => c.FarmerMart = v),
					new ChoiceRow(Tr.Get("shell.settings.martOpen", "几点开门"), "", MartOpens.Select(Clock).ToArray(), c => Nearest(MartOpens, c.FarmerMartOpen), (c, i) => c.FarmerMartOpen = MartOpens[i]) { Shown = c => c.FarmerMart },
					new ChoiceRow(Tr.Get("shell.settings.martClose", "几点打烊"), "", MartCloses.Select(Clock).ToArray(), c => Nearest(MartCloses, c.FarmerMartClose), (c, i) => c.FarmerMartClose = MartCloses[i]) { Shown = c => c.FarmerMart },
					new ToggleRow(Tr.Get("shell.settings.martCheckout", "收银小游戏"), Tr.Get("shell.settings.martCheckoutNote", "你在店里时顾客到柜台排队，点柜台收银找零，又快又对有小费；关掉就自动结账"), c => c.MartCheckoutGame, (c, v) => c.MartCheckoutGame = v) { Shown = c => c.FarmerMart },
					new ToggleRow(Tr.Get("shell.settings.blindBoxes", "盲盒"), Tr.Get("shell.settings.blindBoxesNote", "Robin 那里买打包台，把东西装成盲盒摆上货架，村民买了当场拆开"), c => c.BlindBoxes, (c, v) => c.BlindBoxes = v) { Shown = c => c.FarmerMart },
					new ToggleRow(Tr.Get("shell.settings.martCompete", "和 Pierre、Joja 抢生意"), Tr.Get("shell.settings.martCompeteNote", "抢得多了他们会吃紧，甚至停业整顿；只在 AI星露谷 的经济里，不改原版剧情，种子一定买得到"), c => c.MartCompetition, (c, v) => c.MartCompetition = v) { Shown = c => c.FarmerMart },
					new ToggleRow(Tr.Get("shell.settings.brawl", "上门理论时可以动手"), Tr.Get("shell.settings.brawlNote", "像原版过场那样一拳，不伤人；会被罚款、上周报"), c => c.AllowBrawl, (c, v) => c.AllowBrawl = v) { Shown = c => c.FarmerMart && c.MartCompetition },
					new ToggleRow(Tr.Get("shell.settings.stolenNoticed", "赃物可能被认出来"), Tr.Get("shell.settings.stolenNoticedNote", "偷来的东西放在店里卖，失主和熟人可能认出来"), c => c.StolenGoodsNoticed, (c, v) => c.StolenGoodsNoticed = v),
					new ToggleRow(Tr.Get("shell.settings.cosLink", "和 Farmer's Store 对接"), Tr.Get("shell.settings.cosLinkNote", "装了 Farmer's Store 时：两边不抢村民，它那边的成交也记进村民账本；两家店可以同时开"), c => c.FarmersStoreLink, (c, v) => c.FarmersStoreLink = v)
				})
			}),
			new Category(Tr.Get("shell.settings.consequences", "后果"), Tr.Get("shell.settings.consequencesDesc", "做错事以后会怎样：同一季犯得越多越重。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.consequences", "后果"), new List<Row>
				{
					new ToggleRow(Tr.Get("shell.settings.consequencesOn", "做错事有后果"), Tr.Get("shell.settings.consequencesOnNote", "在原有的后果之外，同一季犯得越多越重：来信、罚款、记仇、传开、冷落一阵子；换季清零"), c => c.ConsequencesOn, (c, v) => c.ConsequencesOn = v),
					new ToggleRow(Tr.Get("shell.settings.arrest", "屡犯会被带走"), Tr.Get("shell.settings.arrestNote", "同一季第三次卖赃物被认出、第三次在店里动手：被带走（装了 Law and Order 关进牢里），当天结束；卖赃物的还会没收店里的赃物。关掉只罚款、停业"), c => c.FenceArrest, (c, v) => c.FenceArrest = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqBrawl", "屡次动手"), Tr.Get("shell.settings.csqBrawlNote", "上门理论时动手：第二回罚款加倍，第三回被带走"), c => c.BrawlConsequences, (c, v) => c.BrawlConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqMeetup", "放人鸽子"), Tr.Get("shell.settings.csqMeetupNote", "约好了没去：记成说话不算话；第二回传开，第三回这一周不肯再和你约"), c => c.MeetupConsequences, (c, v) => c.MeetupConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqFavor", "答应的事没办"), Tr.Get("shell.settings.csqFavorNote", "托付、请求到期没办：记成说话不算话，好感掉一点；第二回传开"), c => c.FavorConsequences, (c, v) => c.FavorConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqDebt", "欠钱不还"), Tr.Get("shell.settings.csqDebtNote", "借的钱、赊的账到期没还：镇长来信；第三回起两周内借不到钱、赊不了账"), c => c.DebtConsequences, (c, v) => c.DebtConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqTheft", "偷东西被抓"), Tr.Get("shell.settings.csqTheftNote", "装了 Stardew Thief 时：屡次当场被抓会传开、镇长来信（罚款和牢房仍由它管）"), c => c.TheftConsequences, (c, v) => c.TheftConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqTrash", "翻垃圾桶"), Tr.Get("shell.settings.csqTrashNote", "同一季屡次翻别人家门口的垃圾桶：主人来信，被起外号"), c => c.TrashConsequences, (c, v) => c.TrashConsequences = v) { Shown = c => c.ConsequencesOn },
					new ToggleRow(Tr.Get("shell.settings.csqFlirt", "当着恋人调情"), Tr.Get("shell.settings.csqFlirtNote", "当着恋人、配偶的面和别人调情：对方伤心好几天，好感和心情都掉；配偶这几天不帮你干农活"), c => c.FlirtConsequences, (c, v) => c.FlirtConsequences = v) { Shown = c => c.ConsequencesOn }
				})
			}),
			new Category(Tr.Get("shell.settings.keys", "快捷键"), Tr.Get("shell.settings.keysDesc", "在 Generic Mod Config Menu 或 config.json 里改。"), new List<(string, List<Row>)>
			{
				(Tr.Get("shell.settings.keysGroup", "按键"), new List<Row>
				{
					new InfoRow(Tr.Get("shell.settings.shellKey", "打开这个界面"), "", c => c.KeyShell),
					new InfoRow(Tr.Get("shell.settings.phoneKey", "打开手机"), "", c => c.KeyPhone),
					new InfoRow(Tr.Get("shell.settings.immersionKey", "切换沉浸模式按键"), Tr.Get("shell.settings.immersionKeyNote", "按下后快速开关沉浸模式（默认 F8；留空表示关闭键盘热键，别用 T 或 /）"), c => c.KeyImmersion.Length > 0 ? c.KeyImmersion : Tr.Get("shell.settings.keyNone", "不设")),
					new InfoRow(Tr.Get("shell.settings.profileKey", "我的设定"), "", c => c.KeyAboutMe),
					new InfoRow(Tr.Get("shell.settings.gossipKey", "直接看八卦"), "", c => c.KeyRumors),
					new InfoRow(Tr.Get("shell.settings.sayKey", "对身边的村民说话（游戏的聊天键）"), "", _ => AISV.UI.Group.GroupDirector.ChatKeyLabel()),
					new InfoRow(Tr.Get("shell.settings.groupKey", "群聊输入栏（默认不设）"), "", c => c.KeyGroupTalk.Length > 0 ? c.KeyGroupTalk : Tr.Get("shell.settings.keyNone", "不设")),
					new InfoRow(Tr.Get("shell.settings.tacticsKey", "按住呼出下矿战术轮盘（手柄矿内长按 LB）"), "", c => c.KeyTacticsWheel.Length > 0 ? c.KeyTacticsWheel : Tr.Get("shell.settings.keyNone", "不设")),
					new InfoRow(Tr.Get("shell.settings.vanillaKey", "按住点村民 = 游戏原来的互动"), "", c => c.VanillaInteractKey)
				})
			})
		};
		if (OperatingSystem.IsWindows())
		{
			list.Insert(list.Count - 1, new Category(Tr.Get("shell.settings.other", "其他"), Tr.Get("shell.settings.otherDesc", "打字时的输入法。"), new List<(string, List<Row>)>
				{
					(Tr.Get("shell.settings.inputGroup", "输入"), new List<Row>
					{
						new ToggleRow(Tr.Get("options.imeBox", "显示输入法候选框"), Tr.Get("shell.settings.imeNote", "打拼音时在游戏里显示候选字；改了要重启游戏才生效"), c => c.ImeCandidatesVisible, (c, v) =>
						{
							c.ImeCandidatesVisible = v;
							ImeCandidateWindow.SetVariable(c, v);
						}) { Status = ImeCandidateWindow.StatusText }
					})
				}));
		}
		return list;
	}

	private static string Clock(int time) => $"{time / 100}:{time % 100:00}";

	public override void Scroll(int direction) => _scroll.Wheel(direction);

	public override bool KeyPress(Keys key)
	{
		if (_editingRow != null)
		{
			if (key == Keys.Enter)
			{
				CommitInlineEdit();
				return true;
			}
			if (key == Keys.Escape)
			{
				CancelInlineEdit();
				return true;
			}
			return _fields.KeyPress(key);
		}
		if (_search.Selected)
		{
			if (key == Keys.Escape)
			{
				if (Query.Length > 0)
				{
					_search.Text = "";
				}
				else
				{
					_search.Selected = false;
				}
			}
			return true;
		}
		return _scroll.PageKeys(key, _detail.Height - 80);
	}

	public override void Closed()
	{
		_search.Selected = false;
		CommitInlineEdit();
	}

	private void BeginInlineEdit(TextRow row, ModConfig config)
	{
		CommitInlineEdit();
		_search.Selected = false;
		_editingRow = row;
		_rowInput.Placeholder = row.Placeholder;
		_rowInput.Text = row.Get(config);
		_fields.Focus(_rowInput);
		Game1.playSound("smallSelect");
	}

	private void CommitInlineEdit()
	{
		if (_editingRow == null)
		{
			return;
		}
		TextRow row = _editingRow;
		string value = _rowInput.Text.Trim();
		_editingRow = null;
		_fields.BlurAll();
		ModConfig cfg = Ctx.Config();
		if (!string.Equals(row.Get(cfg), value, StringComparison.Ordinal))
		{
			Game1.playSound("drumkit6");
			row.Set(cfg, value);
			Ctx.SaveConfig(cfg.Normalize());
		}
	}

	private void CancelInlineEdit()
	{
		_editingRow = null;
		_fields.BlurAll();
		Game1.playSound("smallSelect");
	}

	private bool _reading;

	private int _narrowTick = -10;

	public override bool StepBack()
	{
		bool was = _reading && Game1.ticks - _narrowTick <= 2;
		_reading &= !was;
		return was;
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_fields.Update();
		_hoverNote = null;
		DrawPage(b, area, hits);
		if (_hoverNote != null)
		{
			IClickableMenu.drawHoverText(b, Game1.parseText(_hoverNote, Game1.smallFont, Math.Min(640, area.Width - 80)), Game1.smallFont);
		}
	}

	private string? _hoverNote;

	private void DrawPage(SpriteBatch b, Rectangle area, Hits hits)
	{
		if (area.Width < 760)
		{
			DrawNarrow(b, area, hits);
			return;
		}
		Rectangle nav = new Rectangle(area.X, area.Y, Math.Clamp(area.Width / 4, 240, 300), area.Height);
		_detail = new Rectangle(nav.Right, area.Y, area.Right - nav.Right, area.Height);
		DrawNav(b, nav, hits);
		DrawDetail(b, hits);
	}

	/// <summary>窄屏时分类占满一屏，点进去才看设置；打字搜索时搜索框下面直接列结果。</summary>
	private void DrawNarrow(SpriteBatch b, Rectangle area, Hits hits)
	{
		_narrowTick = Game1.ticks;
		if (Query.Length > 0)
		{
			Rectangle top = new Rectangle(area.X, area.Y, area.Width, 66);
			_detail = new Rectangle(area.X, top.Bottom, area.Width, area.Bottom - top.Bottom);
			DrawNav(b, top, hits);
			DrawDetail(b, hits);
		}
		else if (_reading)
		{
			string backLabel = "‹ " + Tr.Get("shell.settings.allGroups", "所有分类");
			int backW = Math.Clamp((int)Hearth.Width(backLabel, 0.78f) + 28, 120, Math.Max(120, area.Width - 20));
			Rectangle back = new Rectangle(area.X + 10, area.Y + 8, backW, 40);
			Hearth.PressPlate(b, back, backLabel, hover: Hearth.Hover(back), scale: 0.78f);
			hits.Add(back, () =>
			{
				CommitInlineEdit();
				_reading = false;
			});
			_detail = new Rectangle(area.X, back.Bottom + 4, area.Width, area.Bottom - back.Bottom - 4);
			DrawDetail(b, hits);
		}
		else
		{
			DrawNav(b, area, hits);
		}
	}

	private void DrawNav(SpriteBatch b, Rectangle nav, Hits hits)
	{
		Hearth.Fill(b, nav, Hearth.ParchmentDeep);
		Hearth.Fill(b, new Rectangle(nav.Right - 4, nav.Y, 4, nav.Height), Hearth.Bark * 0.5f);
		string q = Query;
		Rectangle box = new Rectangle(nav.X + 8, nav.Y + 14, nav.Width - 20, 44);
		Hearth.Field(b, box, _search.Selected);
		Hearth.Magnifier(b, new Vector2(box.X + 20, box.Center.Y));
		Vector2 tp = new Vector2(box.X + 40, box.Center.Y - Hearth.LineHeight(0.8f) / 2);
		Hearth.Ink(b, q.Length == 0 && !_search.Selected ? Hearth.Truncate(Tr.Get("shell.settings.search", "搜索设置"), box.Width - 52, 0.8f) : Hearth.Truncate(q, box.Width - 52, 0.8f), tp, q.Length == 0 ? Hearth.QuillPale : Hearth.Quill, 0.8f);
		hits.Add(box, () =>
		{
			CommitInlineEdit();
			_search.Selected = true;
		});
		int y = box.Bottom + 12;
		for (int i = 0; i < _categories.Count && y < nav.Bottom; i++)
		{
			Rectangle r = new Rectangle(nav.X + 8, y, nav.Width - 20, 56);
			bool sel = q.Length == 0 && i == _current;
			if (sel || Hearth.Hover(r))
			{
				Hearth.FillRounded(b, r, sel ? Hearth.Honey : Hearth.ParchmentDeep, 10);
			}
			if (sel)
			{
				Hearth.FillRounded(b, new Rectangle(r.X, r.Y + 10, 4, r.Height - 20), Hearth.Leaf, 2);
			}
			Hearth.Ink(b, Hearth.Truncate(_categories[i].Title, Math.Max(60, r.Width - 46), 0.88f), new Vector2(r.X + 18, r.Y + 13), sel ? Hearth.LeafDeep : Hearth.Quill, 0.88f);
			Hearth.Chevron(b, new Vector2(r.Right - 20, r.Center.Y), left: false, Hearth.QuillPale);
			int index = i;
			hits.Add(r, () =>
			{
				CommitInlineEdit();
				bool searching = Query.Length > 0;
				_reading = true;
				_search.Text = "";
				_search.Selected = false;
				_resetArmedUntil = 0;
				if (_current != index || searching)
				{
					Game1.playSound("smallSelect");
					_current = index;
					_scroll.Reset();
				}
			});
			y += 60;
		}
	}

	/// <summary>搜索结果按原来的分类和分组排；同一个开关在两处出现时只留第一处。</summary>
	private Category Results(string query, ModConfig config)
	{
		long sig = ComputeVisibilitySig(config);
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_cachedSearchResult != null
			&& _cachedSearchSig == sig
			&& _cachedSearchLang == lang
			&& string.Equals(_cachedSearchQuery, query, StringComparison.Ordinal))
		{
			return _cachedSearchResult;
		}

		List<(string, List<Row>)> groups = new List<(string, List<Row>)>();
		HashSet<(string, string)> seen = new HashSet<(string, string)>();
		int count = 0;
		for (int ci = 0; ci < _categories.Count; ci++)
		{
			Category cat = _categories[ci];
			for (int gi = 0; gi < cat.Groups.Count; gi++)
			{
				(string group, List<Row> rows) = cat.Groups[gi];
				List<Row>? found = null;
				for (int ri = 0; ri < rows.Count; ri++)
				{
					Row r = rows[ri];
					if ((r.Shown == null || r.Shown(config))
						&& SettingsSearch.Matches(query, r.Label, r.Note, group, cat.Title)
						&& seen.Add((r.Label, r.Note)))
					{
						found ??= new List<Row>();
						found.Add(r);
					}
				}
				if (found != null)
				{
					groups.Add((cat.Title == group ? group : cat.Title + " · " + group, found));
					count += found.Count;
				}
			}
		}

		Category result = new Category(
			Tr.Get("shell.settings.searchTitle", "搜索结果"),
			count > 0 ? Tr.Get("shell.settings.searchFound", "找到 {{n}} 项。", ("n", count)) : Tr.Get("shell.settings.searchNone", "没有找到，换个词试试。"),
			groups);
		_cachedSearchQuery = query;
		_cachedSearchSig = sig;
		_cachedSearchLang = lang;
		_cachedSearchResult = result;
		return result;
	}

	private static long ComputeVisibilitySig(ModConfig c)
	{
		long sig = 0L;
		if (c.WorldGroupTalkOn) sig |= 1L << 0;
		if (c.AdultModuleOn) sig |= 1L << 1;
		if (c.EncountersOn) sig |= 1L << 2;
		if (c.RumorsFromMods) sig |= 1L << 3;
		if (c.VillagerGiftsOn) sig |= 1L << 4;
		if (c.SpouseChaptersOn) sig |= 1L << 5;
		if (c.DramaOn) sig |= 1L << 6;
		if (c.AdultDramaAllowed) sig |= 1L << 7;
		if (c.WorldModuleOn) sig |= 1L << 8;
		if (c.JobBoardOn) sig |= 1L << 9;
		if (c.PursesOn) sig |= 1L << 10;
		if (c.CompanionModuleOn) sig |= 1L << 11;
		if (c.LifeOn) sig |= 1L << 12;
		if (c.SpousePlanner) sig |= 1L << 13;
		if (c.SpouseGoesOut) sig |= 1L << 14;
		if (c.ChildRunaway) sig |= 1L << 15;
		if (c.KidsGrowUp) sig |= 1L << 16;
		if (c.PetThoughts) sig |= 1L << 17;
		if (c.FarmerMart) sig |= 1L << 18;
		if (c.MartCompetition) sig |= 1L << 19;
		if (c.ConsequencesOn) sig |= 1L << 20;
		if (c.LifeSetbacksOn) sig |= 1L << 21;
		if (c.LifeCohabitationOn) sig |= 1L << 22;
		if (c.LifeLandmarksOn) sig |= 1L << 23;
		if (c.NpcConflictsOn) sig |= 1L << 24;
		if (c.KidSpecialtiesOn) sig |= 1L << 25;
		if (c.FamilyEventsOn) sig |= 1L << 26;
		if (c.PetDirectionalHintsOn) sig |= 1L << 27;
		if (c.MultiplayerParityOn) sig |= 1L << 28;
		if (c.MultiFarmerRpOn) sig |= 1L << 29;
		if (c.MultiplayerBusyBubbleOn) sig |= 1L << 30;
		if (c.AuctionOn) sig |= 1L << 31;
		if (c.AuctionUndergroundOn) sig |= 1L << 32;
		if (c.AuctionStageVfxOn) sig |= 1L << 33;
		if (c.ElectionOn) sig |= 1L << 34;
		if (c.ElectionDeepCouncilOn) sig |= 1L << 35;
		if (c.ElectionWorldPropsOn) sig |= 1L << 36;
		if (c.CourtHearingOn) sig |= 1L << 37;
		if (c.CourtMysteryOn) sig |= 1L << 38;
		if (c.CourtNewspaperOn) sig |= 1L << 39;
		if (c.EnableFashionEcosystem) sig |= 1L << 40;
		if (c.AutoResortAttire) sig |= 1L << 41;
		if (c.EnableNpcDailyOutfits) sig |= 1L << 42;
		if (c.EnableNpcAutoPhotos) sig |= 1L << 43;
		if (c.EnableMasqueradeBall) sig |= 1L << 44;
		if (c.EnableFashionCuriosities) sig |= 1L << 45;
		return sig;
	}

	private static bool HasResettableRow(Category cat)
	{
		List<(string Group, List<Row> Rows)> groups = cat.Groups;
		for (int i = 0; i < groups.Count; i++)
		{
			List<Row> rows = groups[i].Rows;
			for (int j = 0; j < rows.Count; j++)
			{
				if (rows[j] is ToggleRow or ChoiceRow or TextRow)
				{
					return true;
				}
			}
		}
		return false;
	}

	private void DrawDetail(SpriteBatch b, Hits hits)
	{
		ModConfig config = Ctx.Config();
		string q = Query;
		if (q != _lastQuery)
		{
			_lastQuery = q;
			_scroll.Reset();
		}
		Category cat = q.Length > 0 ? Results(q, config) : _categories[_current];
		Hearth.BeginClip(b, _detail);
		hits.Add(_detail, () =>
		{
			CommitInlineEdit();
			_search.Selected = false;
		});
		int w = Math.Min(_detail.Width - 64, 820);
		int x = _detail.X + (_detail.Width - w) / 2;
		int y = _detail.Y + 22 - _scroll.Offset;
		int resetW = 0;
		bool showReset = q.Length == 0 && HasResettableRow(cat);
		if (showReset)
		{
			resetW = DrawResetButton(b, cat, x + w, y - 4, hits);
		}
		int maxTitleW = resetW > 0 ? Math.Max(80, w - resetW - 14) : w;
		Hearth.InkBold(b, Hearth.Truncate(cat.Title, maxTitleW, 1.15f), new Vector2(x, y), Hearth.Quill, 1.15f);
		y += Hearth.LineHeight(1.15f) + 4;
		Hearth.Ink(b, Hearth.Truncate(cat.Description, w, 0.78f), new Vector2(x, y), Hearth.QuillSoft, 0.78f);
		y += 44;
		int rowW = w - 8;
		int noteLineH = Math.Max(26, Hearth.LineHeight(0.7f));
		int twoLineHeight = NoteTopOffset + noteLineH * 2 + 10;
		foreach ((string group, List<Row> all) in cat.Groups)
		{
			_groupRows.Clear();
			int totalH = 0;
			for (int i = 0; i < all.Count; i++)
			{
				Row row = all[i];
				if (row.Shown != null && !row.Shown(config))
				{
					continue;
				}
				int controlW = MeasureControlWidth(row, config);
				int textW = Math.Max(60, rowW - RowLeftPad - RowRightPad - controlW - RowControlGap);
				string note = row.Status?.Invoke(config) is { Length: > 0 } status ? status : row.Note;
				RowLayout layout = GetRowLayout(row, note, textW);
				int rh = layout.Line2 != null ? twoLineHeight : SingleRowHeight;
				_groupRows.Add((row, layout, controlW, rh));
				totalH += rh;
			}
			if (_groupRows.Count == 0)
			{
				continue;
			}
			Hearth.Ribbon(b, group, x + 12, y - 2);
			y += 44;
			Rectangle card = new Rectangle(x, y, w, totalH + 8);
			Hearth.CardSlip(b, card);
			int ry = y + 4;
			for (int i = 0; i < _groupRows.Count; i++)
			{
				(Row row, RowLayout layout, int controlW, int rh) = _groupRows[i];
				Rectangle r = new Rectangle(x + 4, ry, rowW, rh);
				if (r.Bottom > _detail.Y && r.Y < _detail.Bottom)
				{
					if (i > 0)
					{
						Hearth.Dotted(b, r.X + 16, r.Y, r.Width - 32, leaf: true);
					}
					DrawRow(b, row, layout, controlW, noteLineH, r, config, hits);
				}
				ry += rh;
			}
			y = card.Bottom + 22;
		}
		Hearth.Ink(b, Tr.Get("shell.settings.more", "更细的数值（每天几封信、八卦条数等）可以在 Generic Mod Config Menu 里调。"), new Vector2(x + 6, y), Hearth.QuillPale, 0.72f);
		y += 40;
		Hearth.EndClip(b);
		_scroll.Finish(b, _detail, y);
	}

	private int MeasureControlWidth(Row row, ModConfig config) => row switch
	{
		ToggleRow => 64,
		ChoiceRow ch => (int)Hearth.Width(ch.Options[Math.Clamp(ch.Get(config), 0, ch.Options.Length - 1)], 0.8f) + 56,
		TextRow txt => _editingRow == txt ? 220 : Math.Clamp((int)Hearth.Width(string.IsNullOrWhiteSpace(txt.Get(config)) ? txt.Placeholder : txt.Get(config), 0.78f) + 32, 140, 260),
		LinkRow => 24,
		InfoRow info => Hearth.TagWidth(info.Value(config), 0.8f),
		_ => 64
	};

	private RowLayout GetRowLayout(Row row, string note, int textW)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_rowLayouts.TryGetValue(row, out RowLayout? cached)
			&& cached.Width == textW
			&& cached.Lang == lang
			&& cached.Note == note
			&& cached.Label == row.Label)
		{
			return cached;
		}
		string shownLabel = Hearth.Truncate(row.Label, textW, 0.88f);
		bool labelTruncated = shownLabel != row.Label;
		string line1 = "";
		string? line2 = null;
		bool noteTruncated = false;
		if (note.Length > 0)
		{
			if (Hearth.Width(note, 0.7f) <= textW)
			{
				line1 = note;
			}
			else
			{
				List<string> wrapped = Hearth.WrapLines(note, textW, 0.7f);
				for (int i = wrapped.Count - 1; i >= 0; i--)
				{
					string clean = wrapped[i].Replace("\r", "").TrimEnd();
					if (clean.Length == 0)
					{
						wrapped.RemoveAt(i);
					}
					else
					{
						wrapped[i] = clean;
					}
				}
				if (wrapped.Count <= 1)
				{
					string single = wrapped.Count == 1 ? wrapped[0] : note;
					line1 = Hearth.Truncate(single, textW, 0.7f);
					noteTruncated = line1 != note;
				}
				else
				{
					line1 = Hearth.Truncate(wrapped[0], textW, 0.7f);
					bool cjk = lang is LocalizedContentManager.LanguageCode.zh or LocalizedContentManager.LanguageCode.ja or LocalizedContentManager.LanguageCode.th;
					string rest = wrapped.Count == 2 ? wrapped[1] : string.Join(cjk ? "" : " ", wrapped.Skip(1));
					line2 = Hearth.Truncate(rest, textW, 0.7f);
					noteTruncated = line1 != wrapped[0] || line2 != rest;
				}
			}
		}
		RowLayout built = new RowLayout(row.Label, note, textW, lang, shownLabel, line1, line2, labelTruncated || noteTruncated);
		_rowLayouts[row] = built;
		return built;
	}

	private void DrawRow(SpriteBatch b, Row row, RowLayout layout, int controlW, int noteLineH, Rectangle r, ModConfig config, Hits hits)
	{
		if (row is ToggleRow or LinkRow && Hearth.Hover(r, _detail))
		{
			Hearth.FillRounded(b, Hearth.Inflate(r, -2), Hearth.Honey, 10);
		}
		int ty = layout.Line1.Length > 0 ? r.Y + 8 : r.Y + 24;
		Hearth.Ink(b, layout.ShownLabel, new Vector2(r.X + RowLeftPad, ty), Hearth.Quill, 0.88f);
		if (layout.Line1.Length > 0)
		{
			Hearth.Ink(b, layout.Line1, new Vector2(r.X + RowLeftPad, r.Y + NoteTopOffset), Hearth.QuillPale, 0.7f);
			if (layout.Line2 != null)
			{
				Hearth.Ink(b, layout.Line2, new Vector2(r.X + RowLeftPad, r.Y + NoteTopOffset + noteLineH), Hearth.QuillPale, 0.7f);
			}
		}
		// 标题或说明超过两行被截掉时，鼠标停在这一行上显示全文。
		if (layout.Truncated && Hearth.Hover(r, _detail))
		{
			_hoverNote = layout.ShownLabel != row.Label && layout.Note.Length > 0
				? row.Label + "\n" + layout.Note
				: layout.Note.Length > 0 ? layout.Note : row.Label;
		}
		switch (row)
		{
		case ToggleRow t:
		{
			bool on = t.Get(config);
			Rectangle sw = new Rectangle(r.Right - RowRightPad - controlW, r.Center.Y - 18, controlW, 36);
			Hearth.Latch(b, sw, on);
			hits.Add(r, () => Change(c => t.Set(c, !on)), _detail);
			break;
		}
		case ChoiceRow ch:
		{
			int index = Math.Clamp(ch.Get(config), 0, ch.Options.Length - 1);
			string label = ch.Options[index];
			Rectangle btn = new Rectangle(r.Right - RowRightPad - controlW, r.Center.Y - 22, controlW, 44);
			Hearth.PressPlate(b, btn, label, hover: Hearth.Hover(btn, _detail), scale: 0.8f);
			Hearth.Chevron(b, new Vector2(btn.Right - 18, btn.Center.Y), left: false, Hearth.QuillPale);
			hits.Add(btn, () => Change(c => ch.Set(c, (index + 1) % ch.Options.Length)), _detail);
			break;
		}
		case LinkRow link:
		{
			Hearth.Chevron(b, new Vector2(r.Right - 30, r.Center.Y), left: false, Hearth.LeafDeep);
			hits.Add(r, () =>
			{
				CommitInlineEdit();
				_search.Selected = false;
				Host.Push(link.Page(Ctx));
			}, _detail);
			break;
		}
		case InfoRow info:
		{
			string value = info.Value(config);
			Hearth.Tag(b, new Vector2(r.Right - RowRightPad - controlW, r.Center.Y - 16), value, Hearth.ParchmentDeep, Hearth.Quill, 0.8f);
			break;
		}
		case TextRow txt:
		{
			Rectangle box = new Rectangle(r.Right - RowRightPad - controlW, r.Center.Y - 21, controlW, 42);
			if (_editingRow == txt)
			{
				_rowInput.Bounds = box;
				_rowInput.Draw(b);
				hits.Add(box, () => _fields.Focus(_rowInput), _detail);
			}
			else
			{
				string val = txt.Get(config);
				string shown = string.IsNullOrWhiteSpace(val) ? txt.Placeholder : val;
				bool hover = Hearth.Hover(box, _detail);
				Hearth.Bordered(b, box, hover ? Hearth.AmberPale : Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 8, 2);
				Hearth.InkMiddle(b, Hearth.Truncate(shown, box.Width - 16, 0.76f), box, string.IsNullOrWhiteSpace(val) ? Hearth.QuillPale : Hearth.Quill, 0.76f);
				hits.Add(box, () => BeginInlineEdit(txt, config), _detail);
			}
			break;
		}
		}
	}

	/// <summary>点一次变成“再点一次确认”，几秒内再点才恢复。</summary>
	private int DrawResetButton(SpriteBatch b, Category cat, int right, int y, Hits hits)
	{
		bool armed = Game1.ticks < _resetArmedUntil;
		string label = armed ? Tr.Get("shell.settings.resetConfirm", "再点一次确认") : Tr.Get("shell.settings.reset", "恢复本页默认");
		int bw = (int)Hearth.Width(label, 0.76f) + 36;
		Rectangle btn = new Rectangle(right - bw, y, bw, 42);
		Hearth.PressPlate(b, btn, label, primary: armed, hover: Hearth.Hover(btn, _detail), scale: 0.76f);
		hits.Add(btn, () =>
		{
			if (!armed)
			{
				Game1.playSound("smallSelect");
				_resetArmedUntil = Game1.ticks + 300;
				return;
			}
			_resetArmedUntil = 0;
			Reset(cat);
		}, _detail);
		return bw;
	}

	/// <summary>只恢复这一页的开关和选项，包括现在没显示出来的；账号、连接这些链接进去的页面不动。</summary>
	private void Reset(Category cat)
	{
		_editingRow = null;
		_fields.BlurAll();
		ModConfig defaults = new ModConfig();
		Change(c =>
		{
			foreach (Row row in cat.Groups.SelectMany(g => g.Rows))
			{
				switch (row)
				{
				case ToggleRow t:
					t.Set(c, t.Get(defaults));
					break;
				case ChoiceRow ch:
					ch.Set(c, ch.Get(defaults));
					break;
				case TextRow txt:
					txt.Set(c, txt.Get(defaults));
					break;
				}
			}
		});
		Host.Notice(Tr.Get("shell.settings.resetDone", "这一页已恢复默认"));
	}

	private void Change(Action<ModConfig> edit)
	{
		CommitInlineEdit();
		Game1.playSound("drumkit6");
		ModConfig c = Ctx.Config();
		edit(c);
		Ctx.SaveConfig(c.Normalize());
	}
}
