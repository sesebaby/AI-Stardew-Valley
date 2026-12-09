using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Gifts;
using AISV.Core.Group;
using AISV.Core.Looks;
using AISV.Core.Social.Letters;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Fashion;
using AISV.Game.Gifts;
using AISV.Game.Group;
using AISV.Game.Npcs;
using AISV.Game.Social;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.MakeoverOutfits;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Locations;
using StardewValley.Objects;

namespace AISV.Game.Looks;

/// <summary>
/// 沙漠节艾米丽/珊迪 AI 换装服务：
/// <list type="bullet">
/// <item>挂钩原版 <see cref="DesertFestival.performTouchAction"/> 弹出 4 项轻量主题选择（原版盲盒 / 约会惊艳 / 矿洞威慑 / 艾米丽读心搭配），选后通过安全重入旗标恢复原版过场；</item>
/// <item>挂钩 <see cref="DesertFestival.ReceiveMakeOver(int)"/> 按主题从原版 <c>Data/MakeoverOutfits</c> 选配并无损覆写临时新衣（绝不触碰已退回背包的旧装）；</item>
/// <item>挂钩 <see cref="DesertFestival.AfterMakeOver"/>（并兼容 1.6.15 过场直调 <c>ReceiveMakeOver</c>）触发 <c>FastTierRequests</c>（<c>desert_makeover</c>）AI 点评与头顶气泡；</item>
/// <item>主机入账记忆账本、镇上八卦并排期傍晚居民群“沙漠摊位造型秀”；客机经 <see cref="FashionNetService"/> 幂等上报；</item>
/// <item>跨季彩蛋：春季沙漠节换装且艾米丽 ≥4 心后，夏季或解锁 <c>willyBoatFixed</c> 时按农夫独立寄送艾米丽定制度假服饰信件。</item>
/// </list>
/// </summary>
public sealed class DesertMakeoverService
{
	public const string RequestName = "desert_makeover";

	public const string ModDataSpringYearKey = "AIStardewValley/DesertMakeoverSpringYear";

	public const string ModDataSpringThemeKey = "AIStardewValley/DesertMakeoverSpringTheme";

	public const string ModDataLastDayKey = "AIStardewValley/DesertMakeoverLastDay";

	public const string ModDataLastThemeKey = "AIStardewValley/DesertMakeoverLastTheme";

	public const string ModDataResortLetterYearKey = "AIStardewValley/DesertMakeoverResortLetterYear";

	private const int EveningShowTime = 1900;

	private const int EmilyResortLetterMinHearts = 4;

	private static readonly string[] ResortWearableCandidates = { "(H)67", "(H)34", "(S)1199", "(S)1000", "(H)0" };

	private static readonly string[] DateGlamourKeywords =
	{
		"dress", "gown", "skirt", "bowtie", "bow", "tux", "suit", "formal", "rose", "flower", "daisy", "tiara", "crown",
		"ribbon", "pearl", "heart", "pink", "red", "white", "lavender", "gold", "silk", "fancy", "party", "wedding",
		"bridal", "velvet", "evening", "chic", "glamour", "charm", "summer", "hibiscus", "tropiclip", "sailor",
		"礼服", "裙", "西装", "领结", "蝴蝶结", "王冠", "皇冠", "花", "玫瑰", "粉", "白", "丝", "燕尾", "晚宴", "发卡"
	};

	private static readonly string[] MineIntimidationKeywords =
	{
		"knight", "armor", "armour", "helm", "helmet", "skull", "skeleton", "pirate", "goblin", "dwarf", "shadow", "dark",
		"black", "combat", "warrior", "viking", "flame", "obsidian", "dragon", "dino", "monster", "mask", "goggles",
		"visor", "leather", "jacket", "bomber", "bandana", "cape", "hood", "hardhat", "miner", "mining", "copper", "steel",
		"盔", "头盔", "骷髅", "海盗", "骑士", "哥布林", "矮人", "暗影", "黑", "战士", "护目镜", "面具", "夹克", "矿工", "恐龙", "皮衣"
	};

	private static readonly string[] EmilyMindReadKeywords =
	{
		"emily", "magic", "mystic", "wizard", "witch", "crystal", "star", "rainbow", "prism", "tiedye", "tie-dye",
		"boho", "hippie", "artist", "feather", "turquoise", "teal", "purple", "indigo", "cyan", "blue", "cosmic",
		"galaxy", "astro", "aura", "spirit", "junimo", "totem", "butterfly", "leaf", "green", "quirky", "eccentric",
		"魔法", "水晶", "星", "彩虹", "扎染", "巫", "青", "蓝", "紫", "羽毛", "祝尼魔", "银河", "灵气", "蝴蝶", "艺术"
	};

	private sealed record PendingResidentsShow(
		int TotalDay,
		string FarmerName,
		string StylistNpc,
		string ThemeLabel,
		string OutfitSummary,
		string AiComment);

	private static DesertMakeoverService? _activeInstance;
	private static bool _patched;
	private static bool _bypassTouchIntercept;
	private static bool _choiceDialogueOpen;

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly SocialSystem _social;
	private readonly ResidentsService? _residents;
	private readonly FashionNetService? _fashionNet;
	private readonly NpcDirectory? _npcs;
	private readonly ILog _log;

	private readonly SemaphoreSlim _aiGate = new(1, 1);
	private readonly HashSet<string> _hostRecordedMakeovers = new(StringComparer.OrdinalIgnoreCase);

	private DesertMakeoverTheme _pendingTheme = DesertMakeoverTheme.VanillaRandom;
	private bool _hasPendingTheme;
	private string _pendingStylistName = "Emily";

	private DesertMakeoverTheme _lastTheme = DesertMakeoverTheme.VanillaRandom;
	private string _lastStylistName = "Emily";
	private OutfitSnapshot? _lastSnapshot;
	private string _lastComment = "";
	private int _makeoverSequence;
	private int _feedbackDispatchedSequence;
	private int _aiGenerationEpoch;
	private PendingResidentsShow? _pendingResidentsShow;

	public DesertMakeoverService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		SocialSystem social,
		ResidentsService? residents,
		FashionNetService? fashionNet,
		NpcDirectory? npcs,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_residents = residents;
		_fashionNet = fashionNet;
		_npcs = npcs;
		_log = log ?? NullLog.Instance;

		_activeInstance = this;
		if (_fashionNet != null)
		{
			_fashionNet.OnHostDesertMakeover += HandleHostDesertMakeover;
		}
	}

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	/// <summary>本机沙漠节换装并生成点评完成后触发：(最终穿搭快照, 主题, 造型师内部名, 点评台词)。</summary>
	public event Action<OutfitSnapshot, DesertMakeoverTheme, string, string>? MakeoverCompleted;

	public bool IsEnabled => _config().ModOn && _config().EnableFashionEcosystem;

	public OutfitSnapshot? LastSnapshot => _lastSnapshot;

	public DesertMakeoverTheme LastTheme => _lastTheme;

	public string LastStylist => _lastStylistName;

	public string LastComment => _lastComment;

	/// <summary>向 SDV 1.6.15 <see cref="DesertFestival"/> 打上 3 个安全补丁（重复调用幂等）。</summary>
	public void ApplyPatches(Harmony harmony)
	{
		ArgumentNullException.ThrowIfNull(harmony);
		_activeInstance = this;
		if (_patched)
		{
			return;
		}
		_patched = true;

		PatchMethod(
			harmony,
			"DesertFestival.performTouchAction",
			AccessTools.Method(typeof(DesertFestival), nameof(DesertFestival.performTouchAction), new[] { typeof(string), typeof(Vector2) }),
			prefix: nameof(PerformTouchAction_Prefix),
			postfix: null);

		PatchMethod(
			harmony,
			"DesertFestival.ReceiveMakeOver",
			AccessTools.Method(typeof(DesertFestival), nameof(DesertFestival.ReceiveMakeOver), new[] { typeof(int) }),
			prefix: nameof(ReceiveMakeOver_Prefix),
			postfix: nameof(ReceiveMakeOver_Postfix));

		PatchMethod(
			harmony,
			"DesertFestival.AfterMakeOver",
			AccessTools.Method(typeof(DesertFestival), nameof(DesertFestival.AfterMakeOver), Type.EmptyTypes),
			prefix: null,
			postfix: nameof(AfterMakeOver_Postfix));
	}

	public void OnSaveLoaded()
	{
		_activeInstance = this;
		_bypassTouchIntercept = false;
		_choiceDialogueOpen = false;
		_hasPendingTheme = false;
		_pendingResidentsShow = null;
		_aiGenerationEpoch++;
		RestoreLastMakeoverMetadata();
		CheckCrossSeasonResortLetter();
	}

	public void OnDayStarted()
	{
		_bypassTouchIntercept = false;
		_choiceDialogueOpen = false;
		_hasPendingTheme = false;
		_pendingResidentsShow = null;
		CheckCrossSeasonResortLetter();
	}

	public void OnTimeChanged(int newTime)
	{
		if (newTime >= EveningShowTime)
		{
			TryFlushPendingResidentsShow();
		}
	}

	public void OnUpdateTicked()
	{
		if (_pendingResidentsShow != null && Context.IsWorldReady && Game1.timeOfDay >= EveningShowTime && Game1.ticks % 60 == 0)
		{
			TryFlushPendingResidentsShow();
		}
	}

	public void OnDayEnding()
	{
		_bypassTouchIntercept = false;
		_choiceDialogueOpen = false;
		_hasPendingTheme = false;
		_pendingResidentsShow = null;
	}

	public void OnReturnedToTitle()
	{
		_bypassTouchIntercept = false;
		_choiceDialogueOpen = false;
		_hasPendingTheme = false;
		_pendingResidentsShow = null;
		_lastSnapshot = null;
		_lastComment = "";
		_makeoverSequence = 0;
		_feedbackDispatchedSequence = 0;
		_aiGenerationEpoch++;
		_hostRecordedMakeovers.Clear();
	}

	/// <summary>
	/// 实机调试入口：供后续 <c>aisv_v110_desert_makeover</c> 命令稳定验收 4 种主题换装、AI/兜底点评、账本八卦、居民群造型秀与跨季彩蛋记录。
	/// 绝不丢弃玩家原有穿戴物品（安全退回背包或返还箱）。
	/// </summary>
	public string TriggerDebugMakeover(DesertMakeoverTheme theme)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return Tr.Get("fashion.makeover.debug.noSave", "请先进入存档后再执行沙漠节换装测试。");
		}
		if (!IsEnabled)
		{
			return Tr.Get("fashion.makeover.debug.disabled", "小镇风尚功能当前未开启。");
		}

		Farmer player = Game1.player;
		HashSet<string> preWorn = CaptureWornQualifiedIds(player);
		MakeoverOutfit? chosen = SelectOutfitForTheme(theme, player.Gender, preWorn, Array.Empty<string>());
		if (chosen == null)
		{
			return Tr.Get("fashion.makeover.debug.noData", "未从 Data/MakeoverOutfits 读到可用的沙漠节换装配置。");
		}

		// 安全退回原装（与原版 ReceiveMakeOver 完全一致，绝不丢失玩家旧衣）
		foreach (Item? removed in new Item?[]
		{
			player.Equip(null, player.shirtItem),
			player.Equip(null, player.pantsItem),
			player.Equip(null, player.hat)
		})
		{
			if (removed == null)
			{
				continue;
			}
			Item? replaced = Utility.PerformSpecialItemGrabReplacement(removed);
			if (replaced != null && player.addItemToInventory(replaced) != null)
			{
				player.team.returnedDonations.Add(replaced);
				player.team.newLostAndFoundItems.Value = true;
			}
		}

		ApplyMakeoverOutfitParts(player, chosen);

		DesertFestival? df = Game1.currentLocation as DesertFestival;
		string stylist = ResolveStylistName(df);
		_lastTheme = theme;
		_lastStylistName = stylist;
		_makeoverSequence++;

		OutfitSnapshot snapshot = CapturePlayerOutfitSnapshot(player, theme, GameState.Today.TotalDays);
		PersistLocalMakeoverMetadata(player, theme, GameState.Today);
		_lastSnapshot = snapshot;

		_feedbackDispatchedSequence = _makeoverSequence;
		DispatchMakeoverFeedback(df, theme, stylist, snapshot, delayBubbleMs: 120, forceImmediateResidentsShow: true);

		string summary = DescribeOutfitBrief(snapshot);
		return Tr.Get(
			"fashion.makeover.debug.done",
			"已完成沙漠节换装测试（主题：{{theme}}，造型师：{{stylist}}）：{{outfit}}",
			("theme", ThemeLabel(theme)),
			("stylist", DisplayName(stylist)),
			("outfit", summary));
	}

	/// <summary>检查并按农夫独立寄送春季沙漠节换装后的艾米丽定制度假服饰跨季信件。</summary>
	public bool CheckCrossSeasonResortLetter()
	{
		if (!Context.IsWorldReady || Game1.player == null || !IsEnabled || !_config().MailOn)
		{
			return false;
		}
		Farmer player = Game1.player;
		if (!player.modData.TryGetValue(ModDataSpringYearKey, out string? yearRaw)
			|| !int.TryParse(yearRaw, out int springYear)
			|| springYear <= 0)
		{
			return false;
		}
		if (player.modData.TryGetValue(ModDataResortLetterYearKey, out string? sentRaw)
			&& int.TryParse(sentRaw, out int sentYear)
			&& sentYear >= springYear)
		{
			return false;
		}

		// 艾米丽 ≥ 4 心门槛
		int emilyHearts = player.getFriendshipHeartLevelForNPC("Emily");
		if (emilyHearts < EmilyResortLetterMinHearts)
		{
			return false;
		}

		// 夏季（不早于换装年份）或已解锁威利的姜岛船（willyBoatFixed）
		bool isSummer = string.Equals(Game1.currentSeason, "summer", StringComparison.OrdinalIgnoreCase) && Game1.year >= springYear;
		bool boatFixed = player.mailReceived.Contains("willyBoatFixed")
			|| (Game1.MasterPlayer?.mailReceived.Contains("willyBoatFixed") == true);
		if (!isSummer && !boatFixed)
		{
			return false;
		}

		string trigger = $"desert_makeover_resort_y{springYear}_f{player.UniqueMultiplayerID}";
		if (_social.Letters.HasSent("Emily", trigger))
		{
			player.modData[ModDataResortLetterYearKey] = springYear.ToString();
			return false;
		}

		if (_npcs != null && !_npcs.IsEnabled("Emily"))
		{
			return false;
		}

		string templateId = PickAvailableResortWearableId();
		string farmerName = string.IsNullOrWhiteSpace(player.Name) ? Tr.Get("fashion.makeover.defaultFarmer", "农夫") : player.Name.Trim();
		string customName = Tr.Get("fashion.makeover.resortGift.name", "海风灵气度假款");
		string customDesc = Tr.Get(
			"fashion.makeover.resortGift.desc",
			"艾米丽按春天沙漠节替你量过的身形缝制的度假配饰，海风一吹格外轻快。\n——艾米丽");
		Color dyeColor = new(64, 186, 208);

		Item? preview = AiGiftService.CreateWearableGiftItem("Emily", templateId, customName, customDesc, dyeColor);
		string subject = Tr.Get("fashion.makeover.resortMail.subject", "从沙漠节延伸到海风的新灵感！");
		string body = boatFixed && !isSummer
			? Tr.Get(
				"fashion.makeover.resortMail.bodyBoat",
				"亲爱的{{farmer}}：^听说威利把去姜岛的船修好了！我还一直记着春天沙漠节给你搭造型时的那股亮眼气场，趁着缝纫机顺手给你做了一件轻快度假配饰。去海边吹风的时候一定要戴上试试呀！",
				("farmer", farmerName))
			: Tr.Get(
				"fashion.makeover.resortMail.bodySummer",
				"亲爱的{{farmer}}：^夏天一到，我就想起春天沙漠节帐篷里给你换装的那天！阳光这么好，我按你当时的尺码和气场顺手缝了一件清爽度假款寄给你，希望它陪你度过闪闪发光的夏天！",
				("farmer", farmerName));

		bool delivered = DeliverCustomWearableLetter(trigger, subject, body, templateId, customName, customDesc, dyeColor, preview);
		if (delivered)
		{
			player.modData[ModDataResortLetterYearKey] = springYear.ToString();
			_log.Info($"沙漠节跨季彩蛋：已向农夫 {farmerName}({player.UniqueMultiplayerID}) 寄送艾米丽定制度假服饰信件（{templateId}）。");
		}
		return delivered;
	}

	/// <summary>读出当前玩家 4 槽穿戴快照（含沙漠节换装标记）。</summary>
	public static OutfitSnapshot CapturePlayerOutfitSnapshot(Farmer player, DesertMakeoverTheme? makeoverTheme = null, int makeoverDay = 0)
	{
		OutfitSnapshot snap = new();
		if (player == null)
		{
			return snap;
		}
		if (player.hat.Value is Hat hat)
		{
			snap.HatId = hat.QualifiedItemId ?? "";
			snap.HatName = TextTools.CleanForGame(hat.DisplayName ?? hat.Name ?? "");
		}
		if (player.shirtItem.Value is Clothing shirt)
		{
			snap.ShirtId = shirt.QualifiedItemId ?? "";
			snap.ShirtName = TextTools.CleanForGame(shirt.DisplayName ?? shirt.Name ?? "");
			Color sc = shirt.clothesColor.Value;
			snap.ShirtColorTag = OutfitSnapshot.ClassifyColorTag(sc.R, sc.G, sc.B);
		}
		if (player.pantsItem.Value is Clothing pants)
		{
			snap.PantsId = pants.QualifiedItemId ?? "";
			snap.PantsName = TextTools.CleanForGame(pants.DisplayName ?? pants.Name ?? "");
			Color pc = pants.clothesColor.Value;
			snap.PantsColorTag = OutfitSnapshot.ClassifyColorTag(pc.R, pc.G, pc.B);
		}
		if (player.boots.Value is Boots boots)
		{
			snap.BootsId = boots.QualifiedItemId ?? "";
			snap.BootsName = TextTools.CleanForGame(boots.DisplayName ?? boots.Name ?? "");
		}
		snap.IsSwimwear = player.bathingClothes.Value;
		if (makeoverTheme.HasValue)
		{
			snap.FromDesertMakeover = true;
			snap.MakeoverTheme = ThemeLabel(makeoverTheme.Value);
			snap.MakeoverDay = makeoverDay > 0 ? makeoverDay : GameState.Today.TotalDays;
		}
		return snap;
	}

	/// <summary>获取主题的本地化展示名。</summary>
	public static string ThemeLabel(DesertMakeoverTheme theme) => theme switch
	{
		DesertMakeoverTheme.DateGlamour => Tr.Get("fashion.makeover.theme.date", "约会惊艳"),
		DesertMakeoverTheme.MineIntimidation => Tr.Get("fashion.makeover.theme.mine", "矿洞威慑"),
		DesertMakeoverTheme.EmilyMindRead => Tr.Get("fashion.makeover.theme.mindread", "艾米丽读心搭配"),
		_ => Tr.Get("fashion.makeover.theme.vanilla", "原版盲盒")
	};

	// ---------------- Harmony 钩子 ----------------

	private static bool PerformTouchAction_Prefix(DesertFestival __instance, string full_action_string, Vector2 player_standing_position)
	{
		DesertMakeoverService? svc = _activeInstance;
		if (Game1.activeClickableMenu == null)
		{
			_choiceDialogueOpen = false;
		}
		if (svc == null || !svc.IsEnabled || _bypassTouchIntercept || _choiceDialogueOpen)
		{
			return true;
		}
		if (Game1.eventUp || Game1.player == null || Game1.player.controller != null
			|| Game1.activeClickableMenu != null || Game1.IsFading())
		{
			return true;
		}
		if (string.IsNullOrWhiteSpace(full_action_string)
			|| !full_action_string.StartsWith("DesertMakeover", StringComparison.Ordinal))
		{
			return true;
		}
		string firstToken = full_action_string.Split(' ')[0];
		if (!string.Equals(firstToken, "DesertMakeover", StringComparison.Ordinal))
		{
			return true;
		}

		NPC? stylist = __instance.GetStylist();
		if (stylist == null)
		{
			return true;
		}
		if (Game1.player.activeDialogueEvents.ContainsKey("DesertMakeover"))
		{
			return true;
		}
		int neededSlots = CountEquippedMakeoverSlots(Game1.player);
		if (Game1.player.freeSpotsInInventory() < neededSlots)
		{
			return true;
		}

		try
		{
			svc.OpenThemeChoiceDialogue(__instance, stylist, full_action_string, player_standing_position);
			return false;
		}
		catch (Exception ex)
		{
			_choiceDialogueOpen = false;
			svc._log.Warn($"沙漠节换装主题弹窗出错，回退原版流程：{ex.Message}");
			return true;
		}
	}

	private static void ReceiveMakeOver_Prefix(out HashSet<string>? __state)
	{
		__state = null;
		try
		{
			if (_activeInstance is { IsEnabled: true } && Game1.player != null)
			{
				__state = CaptureWornQualifiedIds(Game1.player);
			}
		}
		catch
		{
			__state = null;
		}
	}

	private static void ReceiveMakeOver_Postfix(DesertFestival __instance, int randomSeedOverride, HashSet<string>? __state)
	{
		DesertMakeoverService? svc = _activeInstance;
		if (svc == null || !svc.IsEnabled || Game1.player == null)
		{
			return;
		}
		try
		{
			svc.OnReceiveMakeOverPostfix(__instance, __state);
		}
		catch (Exception ex)
		{
			svc._log.Warn($"沙漠节主题换装替换阶段出错：{ex.Message}");
		}
	}

	private static void AfterMakeOver_Postfix(DesertFestival __instance)
	{
		DesertMakeoverService? svc = _activeInstance;
		if (svc == null || !svc.IsEnabled || Game1.player == null)
		{
			return;
		}
		try
		{
			svc.OnAfterMakeOverPostfix(__instance);
		}
		catch (Exception ex)
		{
			svc._log.Warn($"沙漠节换装后置点评阶段出错：{ex.Message}");
		}
	}

	// ---------------- 核心换装与点评流程 ----------------

	private void OpenThemeChoiceDialogue(DesertFestival festival, NPC stylist, string fullActionString, Vector2 standingPos)
	{
		GameLocation location = Game1.currentLocation ?? festival;
		string stylistDisplay = DisplayName(stylist.Name);
		string question = Tr.Get(
			"fashion.makeover.prompt",
			"{{stylist}}眼里闪过一丝灵感：『今天的沙漠节换装，想试试什么主题？』",
			("stylist", stylistDisplay));

		Response[] responses =
		{
			new("vanilla", Tr.Get("fashion.makeover.opt.vanilla", "原版盲盒（自由发挥）")),
			new("date", Tr.Get("fashion.makeover.opt.date", "约会惊艳（回头率拉满）")),
			new("mine", Tr.Get("fashion.makeover.opt.mine", "矿洞威慑（硬核探索风）")),
			new("mindread", Tr.Get("fashion.makeover.opt.mindread", "艾米丽读心搭配（灵气感应）")),
			new("cancel", Tr.Get("fashion.makeover.opt.cancel", "先不换了"))
		};

		_choiceDialogueOpen = true;
		location.createQuestionDialogue(
			TextTools.CleanForGame(question),
			responses,
			(_, answerKey) =>
			{
				_choiceDialogueOpen = false;
				if (string.Equals(answerKey, "cancel", StringComparison.OrdinalIgnoreCase)
					|| !TryParseThemeAnswer(answerKey, out DesertMakeoverTheme chosen))
				{
					_pendingTheme = DesertMakeoverTheme.VanillaRandom;
					_hasPendingTheme = false;
					return;
				}
				if (Game1.eventUp || Game1.IsFading() || Game1.player == null)
				{
					return;
				}
				_pendingTheme = chosen;
				_hasPendingTheme = true;
				_pendingStylistName = string.IsNullOrWhiteSpace(stylist.Name) ? "Emily" : stylist.Name;

				_bypassTouchIntercept = true;
				try
				{
					festival.performTouchAction(fullActionString, standingPos);
				}
				finally
				{
					_bypassTouchIntercept = false;
				}
			});
	}

	private void OnReceiveMakeOverPostfix(DesertFestival festival, HashSet<string>? preWornIds)
	{
		Farmer player = Game1.player;
		DesertMakeoverTheme theme = _hasPendingTheme ? _pendingTheme : DesertMakeoverTheme.VanillaRandom;
		string stylist = !string.IsNullOrWhiteSpace(_pendingStylistName) ? _pendingStylistName : ResolveStylistName(festival);
		_hasPendingTheme = false;

		if (theme != DesertMakeoverTheme.VanillaRandom)
		{
			HashSet<string> vanillaPicked = CaptureWornQualifiedIds(player);
			MakeoverOutfit? themed = SelectOutfitForTheme(theme, player.Gender, preWornIds, vanillaPicked);
			if (themed != null)
			{
				// 仅清掉原版 ReceiveMakeOver 刚穿上的临时新衣，绝不触碰已退回背包的旧衣服。
				player.Equip(null, player.hat);
				player.Equip(null, player.shirtItem);
				player.Equip(null, player.pantsItem);
				ApplyMakeoverOutfitParts(player, themed);
			}
		}

		_lastTheme = theme;
		_lastStylistName = stylist;
		_makeoverSequence++;

		OutfitSnapshot snapshot = CapturePlayerOutfitSnapshot(player, theme, GameState.Today.TotalDays);
		PersistLocalMakeoverMetadata(player, theme, GameState.Today);
		_lastSnapshot = snapshot;

		// SDV 1.6.15 过场结束直接调用 ReceiveMakeOver(-1) 而非 AfterMakeOver()，
		// 在此登记序号并派发点评，AfterMakeOver_Postfix 自动幂等防重。
		_feedbackDispatchedSequence = _makeoverSequence;
		DispatchMakeoverFeedback(festival, theme, stylist, snapshot, delayBubbleMs: 450, forceImmediateResidentsShow: false);
	}

	private void OnAfterMakeOverPostfix(DesertFestival festival)
	{
		if (_makeoverSequence > 0 && _feedbackDispatchedSequence == _makeoverSequence)
		{
			return;
		}
		Farmer player = Game1.player;
		DesertMakeoverTheme theme = _hasPendingTheme ? _pendingTheme : _lastTheme;
		_hasPendingTheme = false;
		string stylist = ResolveStylistName(festival);
		_lastTheme = theme;
		_lastStylistName = stylist;
		_makeoverSequence++;
		_feedbackDispatchedSequence = _makeoverSequence;

		OutfitSnapshot snapshot = CapturePlayerOutfitSnapshot(player, theme, GameState.Today.TotalDays);
		PersistLocalMakeoverMetadata(player, theme, GameState.Today);
		_lastSnapshot = snapshot;
		DispatchMakeoverFeedback(festival, theme, stylist, snapshot, delayBubbleMs: 180, forceImmediateResidentsShow: false);
	}

	private void DispatchMakeoverFeedback(
		DesertFestival? festival,
		DesertMakeoverTheme theme,
		string stylistName,
		OutfitSnapshot snapshot,
		int delayBubbleMs,
		bool forceImmediateResidentsShow)
	{
		string farmerName = string.IsNullOrWhiteSpace(Game1.player?.Name) ? Tr.Get("fashion.makeover.defaultFarmer", "农夫") : Game1.player!.Name.Trim();
		long farmerId = Game1.player?.UniqueMultiplayerID ?? 0;
		GameDate today = GameState.Today;
		string outfitSummary = DescribeOutfitBrief(snapshot);
		string fallbackComment = BuildFallbackComment(stylistName, theme, snapshot);

		if (!_config().AiOn || Ai == null)
		{
			FinalizeCommentOnMainThread(festival, theme, stylistName, farmerId, farmerName, today, snapshot, outfitSummary, fallbackComment, delayBubbleMs, forceImmediateResidentsShow);
			return;
		}

		int epoch = _aiGenerationEpoch;
		IAiSender ai = Ai;
		string language = Language?.Invoke() ?? "中文";
		string stylistDisplay = DisplayName(stylistName);
		(string systemPrompt, string userPrompt) = BuildCommentPrompt(language, stylistName, stylistDisplay, farmerName, theme, outfitSummary);

		Task.Run(async () =>
		{
			string comment = fallbackComment;
			bool entered = false;
			try
			{
				entered = await _aiGate.WaitAsync(0).ConfigureAwait(false);
				if (entered)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(14));
					AiResult result = await ai.SendAsync(new ChatRequest(RequestName, systemPrompt, userPrompt, 260, 0.9), cts.Token).ConfigureAwait(false);
					if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
					{
						string cleaned = CleanCommentLine(result.Text);
						if (cleaned.Length >= 4)
						{
							comment = cleaned;
						}
					}
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"沙漠节换装 AI 点评降级为本地台词：{ex.Message}");
			}
			finally
			{
				if (entered)
				{
					_aiGate.Release();
				}
			}

			MainThread.Run(() =>
			{
				if (epoch != _aiGenerationEpoch || !Context.IsWorldReady || Game1.player == null)
				{
					return;
				}
				FinalizeCommentOnMainThread(festival, theme, stylistName, farmerId, farmerName, today, snapshot, outfitSummary, comment, delayBubbleMs, forceImmediateResidentsShow);
			});
		});
	}

	private void FinalizeCommentOnMainThread(
		DesertFestival? festival,
		DesertMakeoverTheme theme,
		string stylistName,
		long farmerId,
		string farmerName,
		GameDate today,
		OutfitSnapshot snapshot,
		string outfitSummary,
		string comment,
		int delayBubbleMs,
		bool forceImmediateResidentsShow)
	{
		_lastComment = comment;
		string stylistDisplay = DisplayName(stylistName);

		void ShowVisualFeedback()
		{
			if (!Context.IsWorldReady)
			{
				return;
			}
			NPC? stylistNpc = FindStylistInCurrentLocation(festival, stylistName);
			if (stylistNpc != null)
			{
				stylistNpc.doEmote(20);
				NpcSpeech.Say(stylistNpc, comment, 5200);
			}
			string noticeText = Tr.Get(
				"fashion.makeover.notice",
				"{{stylist}}：『{{comment}}』",
				("stylist", stylistDisplay),
				("comment", comment));
			Notices.QueueStrong(noticeText, Tr.Get("fashion.makeover.noticeTitle", "沙漠节换装"));
		}

		if (delayBubbleMs > 0)
		{
			Game1.delayedActions.Add(new DelayedAction(delayBubbleMs, ShowVisualFeedback));
		}
		else
		{
			ShowVisualFeedback();
		}

		string actionId = $"desert_makeover:{today.Year}:{today.Season}:{today.Day}:{farmerId}";
		DesertMakeoverReport report = new(
			FarmerId: farmerId,
			FarmerName: farmerName,
			Year: today.Year,
			Day: today.Day,
			Season: today.Season,
			StylistNpc: stylistName,
			ThemeId: theme.ToString(),
			OutfitSummary: outfitSummary,
			AiComment: comment,
			ActionId: actionId);

		if (_fashionNet != null)
		{
			if (!_fashionNet.ReportDesertMakeover(report, out string? errorMessage) && !string.IsNullOrWhiteSpace(errorMessage))
			{
				Notices.QueueSilent(errorMessage!, Tr.Get("fashion.makeover.noticeTitle", "沙漠节换装"));
			}
			else if (_fashionNet.IsHostAuthority && forceImmediateResidentsShow)
			{
				TryFlushPendingResidentsShow(forceImmediate: true);
			}
		}
		else
		{
			HandleHostDesertMakeover(farmerId, report);
			if (forceImmediateResidentsShow)
			{
				TryFlushPendingResidentsShow(forceImmediate: true);
			}
		}

		try
		{
			MakeoverCompleted?.Invoke(snapshot, theme, stylistName, comment);
		}
		catch (Exception ex)
		{
			_log.Debug($"沙漠节换装回调异常：{ex.Message}");
		}
	}

	// ---------------- 房主权威入账（账本 / 八卦 / 傍晚居民群造型秀） ----------------

	/// <summary>房主幂等处理沙漠节换装上报（主机本地直调或经 <see cref="FashionNetService"/> 远端送达）。</summary>
	public void HandleHostDesertMakeover(long fromFarmerId, DesertMakeoverReport report)
	{
		if (report == null || !Context.IsWorldReady)
		{
			return;
		}
		long farmerId = report.FarmerId != 0 ? report.FarmerId : fromFarmerId;
		string season = string.IsNullOrWhiteSpace(report.Season) ? (Game1.currentSeason ?? "spring") : report.Season.Trim().ToLowerInvariant();
		int year = report.Year > 0 ? report.Year : Game1.year;
		int day = report.Day > 0 ? report.Day : Game1.dayOfMonth;
		string dedupKey = $"{year}:{season}:{day}:{farmerId}";
		if (!_hostRecordedMakeovers.Add(dedupKey))
		{
			return;
		}

		string farmerName = string.IsNullOrWhiteSpace(report.FarmerName)
			? (Game1.GetPlayer(farmerId)?.Name ?? Tr.Get("fashion.makeover.defaultFarmer", "农夫"))
			: report.FarmerName.Trim();
		string stylistNpc = string.IsNullOrWhiteSpace(report.StylistNpc) ? "Emily" : report.StylistNpc.Trim();
		string stylistDisplay = DisplayName(stylistNpc);
		DesertMakeoverTheme parsedTheme = Enum.TryParse(report.ThemeId, ignoreCase: true, out DesertMakeoverTheme t)
			? t
			: DesertMakeoverTheme.VanillaRandom;
		string themeLabel = ThemeLabel(parsedTheme);
		string outfit = string.IsNullOrWhiteSpace(report.OutfitSummary) ? Tr.Get("fashion.makeover.defaultOutfit", "沙漠节新行头") : report.OutfitSummary.Trim();
		GameDate date = new(day, season, year);

		List<string> participants = new() { stylistNpc };
		if (!string.Equals(stylistNpc, "Emily", StringComparison.OrdinalIgnoreCase))
		{
			participants.Add("Emily");
		}
		if (!string.Equals(stylistNpc, "Sandy", StringComparison.OrdinalIgnoreCase))
		{
			participants.Add("Sandy");
		}

		string ledgerSummary = Tr.Get(
			"fashion.makeover.ledger",
			"{{farmer}}在沙漠节让{{stylist}}按「{{theme}}」搭了一身新造型（{{outfit}}）。",
			("farmer", farmerName),
			("stylist", stylistDisplay),
			("theme", themeLabel),
			("outfit", outfit));

		try
		{
			_social.RecordLedgerEvent("desert_makeover", ledgerSummary, participants, new[] { "Emily", "Sandy" }, date, importance: 0.65f);
		}
		catch (Exception ex)
		{
			_log.Debug($"沙漠节换装写记忆账本失败：{ex.Message}");
		}

		string gossipText = Tr.Get(
			"fashion.makeover.gossip",
			"{{farmer}}在沙漠节摊位被{{stylist}}按「{{theme}}」改造成了{{outfit}}，路过的乡邻都多看了两眼。",
			("farmer", farmerName),
			("stylist", stylistDisplay),
			("theme", themeLabel),
			("outfit", outfit));

		try
		{
			_social.Gossip.AddLowKey(gossipText, participants, "desert_makeover", $"{year}_{day}_{farmerId}", date);
		}
		catch (Exception ex)
		{
			_log.Debug($"沙漠节换装写八卦失败：{ex.Message}");
		}

		_pendingResidentsShow = new PendingResidentsShow(
			TotalDay: date.TotalDays,
			FarmerName: farmerName,
			StylistNpc: stylistNpc,
			ThemeLabel: themeLabel,
			OutfitSummary: outfit,
			AiComment: report.AiComment ?? "");

		if (Game1.timeOfDay >= EveningShowTime)
		{
			TryFlushPendingResidentsShow();
		}
	}

	private void TryFlushPendingResidentsShow(bool forceImmediate = false)
	{
		if (_pendingResidentsShow is not { } show || _residents == null || !Context.IsWorldReady)
		{
			return;
		}
		if (!forceImmediate && Game1.timeOfDay < EveningShowTime)
		{
			return;
		}
		if (_residents.IsBusy)
		{
			return;
		}

		IReadOnlyList<NPC> members = _residents.Members();
		if (members.Count == 0)
		{
			return;
		}
		HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

		string lead = memberSet.Contains(show.StylistNpc)
			? show.StylistNpc
			: memberSet.Contains("Emily")
				? "Emily"
				: members[0].Name;
		string? second = new[] { "Haley", "Sandy", "Caroline", "Leah", "Abigail", "Robin" }
			.FirstOrDefault(n => !string.Equals(n, lead, StringComparison.OrdinalIgnoreCase) && memberSet.Contains(n))
			?? members.FirstOrDefault(m => !string.Equals(m.Name, lead, StringComparison.OrdinalIgnoreCase))?.Name;

		List<GroupLine> lines = new()
		{
			new(
				lead,
				Tr.Get(
					"fashion.makeover.group.line1",
					"【沙漠摊位造型秀】今天给{{farmer}}按「{{theme}}」搭了一身{{outfit}}，走出帐篷那一刻回头率直接拉满！",
					("farmer", show.FarmerName),
					("theme", show.ThemeLabel),
					("outfit", show.OutfitSummary)),
				"excited")
		};
		if (!string.IsNullOrWhiteSpace(second))
		{
			lines.Add(new GroupLine(
				second!,
				Tr.Get(
					"fashion.makeover.group.line2",
					"我也听说今天沙漠节换装摊位特别热闹，{{farmer}}这一身「{{theme}}」风听着就很有看头！",
					("farmer", show.FarmerName),
					("theme", show.ThemeLabel)),
				"happy"));
		}

		if (_residents.PostScripted(lines))
		{
			_pendingResidentsShow = null;
			_log.Info($"沙漠节换装：已在居民群发布「沙漠摊位造型秀」（主角：{show.FarmerName}）。");
		}
	}

	// ---------------- 跨季度假服饰信件投递 ----------------

	private bool DeliverCustomWearableLetter(
		string trigger,
		string subject,
		string body,
		string templateId,
		string customName,
		string customDesc,
		Color dyeColor,
		Item? preview)
	{
		try
		{
			DocumentStore? store = _store();
			if (store != null && preview != null)
			{
				(string Key, string? GiftId)? posted = _social.PostStoryLetter("Emily", trigger, subject, body, giftReason: null);
				if (posted == null)
				{
					return false;
				}
				AiGiftLog giftLog = store.Get(AiGiftLog.Path, AiGiftLog.Doc);
				string giftId = AiGiftService.GiftIdOf(preview) ?? Guid.NewGuid().ToString("N")[..12];
				AiGiftRecord record = new()
				{
					Id = giftId,
					Npc = "Emily",
					TemplateId = templateId,
					Name = AiGiftRules.CleanName(customName),
					Description = customDesc,
					DyeColor = $"{dyeColor.R} {dyeColor.G} {dyeColor.B}",
					Named = true,
					Source = AiGiftSources.Letter,
					Reason = "春季沙漠节换装跨季定制度假回礼",
					CreatedDay = GameState.Today.TotalDays,
					MailKey = posted.Value.Key
				};
				if (string.IsNullOrWhiteSpace(record.Name))
				{
					record.Name = customName;
				}
				giftLog.Gifts.Add(record);
				store.MarkDirty(AiGiftLog.Path);

				QueuedLetter? letter = _social.Letters.Find("Emily", trigger);
				if (letter != null)
				{
					letter.GiftRef = record.Id;
					letter.EnclosedId = -1;
					letter.Enclosed = null;
					_social.Letters.Changed();
				}
				return true;
			}

			// 兜底：若存储未就绪仍可通过普通附带物品信件投递穿戴物。
			return _social.PostErrandLetter("Emily", trigger, subject, body, templateId, 1) != null;
		}
		catch (Exception ex)
		{
			_log.Warn($"沙漠节跨季度假服饰信件寄送失败：{ex.Message}");
			return false;
		}
	}

	private static string PickAvailableResortWearableId()
	{
		for (int i = 0; i < ResortWearableCandidates.Length; i++)
		{
			string id = ResortWearableCandidates[i];
			try
			{
				if (ItemRegistry.Exists(id))
				{
					return id;
				}
			}
			catch
			{
			}
		}
		return "(H)0";
	}

	// ---------------- 主题套装挑选与安全穿戴 ----------------

	private static MakeoverOutfit? SelectOutfitForTheme(
		DesertMakeoverTheme theme,
		Gender playerGender,
		HashSet<string>? preWornIds,
		IEnumerable<string> avoidVanillaIds)
	{
		List<MakeoverOutfit>? all;
		try
		{
			all = DataLoader.MakeoverOutfits(Game1.content);
		}
		catch
		{
			return null;
		}
		if (all == null || all.Count == 0)
		{
			return null;
		}

		List<MakeoverOutfit> genderValid = new();
		List<MakeoverOutfit> nonDuplicate = new();
		foreach (MakeoverOutfit outfit in all)
		{
			if (outfit?.OutfitParts == null || outfit.OutfitParts.Count == 0)
			{
				continue;
			}
			if (outfit.Gender.HasValue && outfit.Gender.Value != playerGender)
			{
				continue;
			}
			bool hasUsablePart = false;
			bool overlapsPreWorn = false;
			foreach (MakeoverItem part in outfit.OutfitParts)
			{
				if (part == null || string.IsNullOrWhiteSpace(part.ItemId) || !part.MatchesGender(playerGender))
				{
					continue;
				}
				hasUsablePart = true;
				if (preWornIds != null && preWornIds.Count > 0)
				{
					string qid = ItemRegistry.GetDataOrErrorItem(part.ItemId).QualifiedItemId;
					if (preWornIds.Contains(qid))
					{
						overlapsPreWorn = true;
					}
				}
			}
			if (!hasUsablePart)
			{
				continue;
			}
			genderValid.Add(outfit);
			if (!overlapsPreWorn)
			{
				nonDuplicate.Add(outfit);
			}
		}

		List<MakeoverOutfit> pool = nonDuplicate.Count > 0 ? nonDuplicate : genderValid;
		if (pool.Count == 0)
		{
			return null;
		}

		Random rng = Utility.CreateDaySaveRandom(Game1.year, (int)(Game1.player?.UniqueMultiplayerID ?? 0) ^ ((int)theme * 7919));
		if (theme == DesertMakeoverTheme.VanillaRandom)
		{
			return pool[rng.Next(pool.Count)];
		}

		HashSet<string> avoidSet = new(avoidVanillaIds, StringComparer.OrdinalIgnoreCase);
		int bestScore = int.MinValue;
		List<MakeoverOutfit> topCandidates = new();

		foreach (MakeoverOutfit outfit in pool)
		{
			int score = ScoreOutfitForTheme(outfit, theme, playerGender, avoidSet);
			if (score > bestScore)
			{
				bestScore = score;
				topCandidates.Clear();
				topCandidates.Add(outfit);
			}
			else if (score >= bestScore - 2 && topCandidates.Count < 4)
			{
				topCandidates.Add(outfit);
			}
		}

		return topCandidates.Count > 0
			? topCandidates[rng.Next(topCandidates.Count)]
			: pool[rng.Next(pool.Count)];
	}

	private static int ScoreOutfitForTheme(
		MakeoverOutfit outfit,
		DesertMakeoverTheme theme,
		Gender playerGender,
		HashSet<string> avoidVanillaIds)
	{
		string[] keywords = theme switch
		{
			DesertMakeoverTheme.DateGlamour => DateGlamourKeywords,
			DesertMakeoverTheme.MineIntimidation => MineIntimidationKeywords,
			DesertMakeoverTheme.EmilyMindRead => EmilyMindReadKeywords,
			_ => Array.Empty<string>()
		};

		int score = 0;
		bool hasHat = false;
		bool hasShirt = false;
		bool hasPants = false;
		int vanillaOverlap = 0;

		if (!string.IsNullOrWhiteSpace(outfit.Id))
		{
			score += CountKeywordHits(outfit.Id, keywords) * 6;
		}

		foreach (MakeoverItem part in outfit.OutfitParts)
		{
			if (part == null || string.IsNullOrWhiteSpace(part.ItemId) || !part.MatchesGender(playerGender))
			{
				continue;
			}
			ParsedItemData data = ItemRegistry.GetDataOrErrorItem(part.ItemId);
			string qid = data.QualifiedItemId ?? part.ItemId;
			if (avoidVanillaIds.Contains(qid))
			{
				vanillaOverlap++;
			}
			if (qid.StartsWith("(H)", StringComparison.OrdinalIgnoreCase))
			{
				hasHat = true;
			}
			else if (qid.StartsWith("(S)", StringComparison.OrdinalIgnoreCase))
			{
				hasShirt = true;
			}
			else if (qid.StartsWith("(P)", StringComparison.OrdinalIgnoreCase))
			{
				hasPants = true;
			}

			score += CountKeywordHits(data.InternalName, keywords) * 5;
			score += CountKeywordHits(data.DisplayName, keywords) * 4;
			score += CountKeywordHits(data.Description, keywords) * 2;
			score += ScoreColorForTheme(part.Color, theme);
		}

		// 完整度加分（有帽子/上衣/下装的组合视觉反差更明显）
		if (hasShirt && hasPants)
		{
			score += 4;
		}
		if (hasHat)
		{
			score += theme == DesertMakeoverTheme.MineIntimidation ? 5 : 3;
		}

		// 尽量避免和原版刚随机出来的那套一模一样
		if (vanillaOverlap >= 2)
		{
			score -= 6;
		}

		// 艾米丽读心主题：叠加玩家当日气运与好感最高村民的色系直觉
		if (theme == DesertMakeoverTheme.EmilyMindRead)
		{
			int auraSeed = Math.Abs((Game1.player?.favoriteThing.Value ?? "").GetHashCode() + Game1.dayOfMonth * 31 + Game1.year * 17);
			int idHash = Math.Abs((outfit.Id ?? "").GetHashCode());
			if ((idHash % 5) == (auraSeed % 5))
			{
				score += 4;
			}
		}

		return score;
	}

	private static int ScoreColorForTheme(string? colorRaw, DesertMakeoverTheme theme)
	{
		if (string.IsNullOrWhiteSpace(colorRaw) || Utility.StringToColor(colorRaw) is not Color c) return 0;
		string tag = OutfitSnapshot.ClassifyColorTag(c.R, c.G, c.B);
		return theme switch
		{
			DesertMakeoverTheme.DateGlamour => tag is "红" or "粉" or "白" or "紫" or "黄" ? 4 : 0,
			DesertMakeoverTheme.MineIntimidation => tag is "黑" or "灰" or "棕" or "红" ? 4 : 0,
			DesertMakeoverTheme.EmilyMindRead => tag is "蓝" or "紫" or "绿" or "橙" or "粉" ? 4 : 0,
			_ => 0
		};
	}

	private static int CountKeywordHits(string? text, string[] keywords)
	{
		if (string.IsNullOrWhiteSpace(text) || keywords.Length == 0) return 0;
		int hits = 0;
		for (int i = 0; i < keywords.Length; i++)
		{
			if (text.Contains(keywords[i], StringComparison.OrdinalIgnoreCase)) hits++;
		}
		return hits;
	}

	private static void ApplyMakeoverOutfitParts(Farmer player, MakeoverOutfit outfit)
	{
		bool equippedHat = false, equippedShirt = false, equippedPants = false;
		foreach (MakeoverItem part in outfit.OutfitParts)
		{
			if (part == null || string.IsNullOrWhiteSpace(part.ItemId) || !part.MatchesGender(player.Gender)) continue;
			Item? created = ItemRegistry.Create(part.ItemId, 1, 0, allowNull: true);
			if (created is Hat hat)
			{
				if (!equippedHat) { player.Equip(hat, player.hat); equippedHat = true; }
			}
			else if (created is Clothing clothing)
			{
				if (Utility.StringToColor(part.Color) is Color tint) clothing.clothesColor.Value = tint;
				if (clothing.clothesType.Value == Clothing.ClothesType.SHIRT && !equippedShirt)
				{
					player.Equip(clothing, player.shirtItem);
					equippedShirt = true;
				}
				else if (clothing.clothesType.Value == Clothing.ClothesType.PANTS && !equippedPants)
				{
					player.Equip(clothing, player.pantsItem);
					equippedPants = true;
				}
			}
		}
	}

	// ---------------- 提示词、本地兜底台词与状态工具 ----------------

	private static (string System, string User) BuildCommentPrompt(
		string language,
		string stylistName,
		string stylistDisplay,
		string farmerName,
		DesertMakeoverTheme theme,
		string outfitSummary)
	{
		string persona = string.Equals(stylistName, "Sandy", StringComparison.OrdinalIgnoreCase)
			? "你是卡利科沙漠绿洲商店老板珊迪，热情爽朗、爱夸人、喜欢花草与明快风格，说话带点沙漠阳光般的甜美亲近感。"
			: "你是鹈鹕镇的艾米丽，热爱缝纫、色彩搭配、水晶与灵气直觉，性格温暖古灵精怪，总能一眼看出衣服和人的气场合不合拍。";

		StringBuilder sys = new(320);
		sys.AppendLine($"请只用{language}回答。");
		sys.AppendLine(persona);
		sys.AppendLine($"现在你在沙漠节换装帐篷前，刚给农夫{farmerName}按「{ThemeLabel(theme)}」主题换好了一身新造型：{outfitSummary}。");
		sys.AppendLine("要求：说一句自然生动的现场点评，20～42个字以内，口语化，不加引号，不写旁白动作，不提游戏机制或数值。");
		string user = $"对着刚走出换装帐篷的{farmerName}夸一句或调侃一句这套「{ThemeLabel(theme)}」新造型。";
		return (sys.ToString(), user);
	}

	private static string BuildFallbackComment(string stylistName, DesertMakeoverTheme theme, OutfitSnapshot outfit)
	{
		bool isSandy = string.Equals(stylistName, "Sandy", StringComparison.OrdinalIgnoreCase);
		string highlight = !string.IsNullOrWhiteSpace(outfit.HatName)
			? outfit.HatName
			: !string.IsNullOrWhiteSpace(outfit.ShirtName)
				? outfit.ShirtName
				: Tr.Get("fashion.makeover.defaultOutfit", "沙漠节新行头");

		if (isSandy)
		{
			return theme switch
			{
				DesertMakeoverTheme.DateGlamour => Tr.Get("fashion.makeover.fallback.sandy.date", "天哪亲爱的，戴上{{piece}}走在阳光下简直闪闪发光，回头率肯定百分百！", ("piece", highlight)),
				DesertMakeoverTheme.MineIntimidation => Tr.Get("fashion.makeover.fallback.sandy.mine", "哇哦，这套配上{{piece}}气场超足，连头骨山洞里的飞蛇见了都要绕道走！", ("piece", highlight)),
				DesertMakeoverTheme.EmilyMindRead => Tr.Get("fashion.makeover.fallback.sandy.mindread", "虽然艾米丽今天让我代班，但我照着她的灵气灵感搭的{{piece}}居然意外合拍呢！", ("piece", highlight)),
				_ => Tr.Get("fashion.makeover.fallback.sandy.vanilla", "大功告成！{{piece}}衬得你气色真好，今天逛沙漠集市一定超亮眼！", ("piece", highlight))
			};
		}

		return theme switch
		{
			DesertMakeoverTheme.DateGlamour => Tr.Get("fashion.makeover.fallback.emily.date", "我就知道！{{piece}}把你整个人温柔又耀眼的气场全衬出来了，待会儿准能惊艳全场！", ("piece", highlight)),
			DesertMakeoverTheme.MineIntimidation => Tr.Get("fashion.makeover.fallback.emily.mine", "呼，这股锋芒毕露的配色加上{{piece}}，进头骨山洞前先把气势拉满！", ("piece", highlight)),
			DesertMakeoverTheme.EmilyMindRead => Tr.Get("fashion.makeover.fallback.emily.mindread", "水晶和风声都在指引这套搭配——{{piece}}跟你今天身上的光环完全共振呢！", ("piece", highlight)),
			_ => Tr.Get("fashion.makeover.fallback.emily.vanilla", "大功告成！顺着直觉挑出的{{piece}}跟你太搭了，快去集市里转一圈吧！", ("piece", highlight))
		};
	}

	private static string CleanCommentLine(string raw)
	{
		string cleaned = TextTools.CleanForGame(raw)
			.Replace('\r', ' ')
			.Replace('\n', ' ')
			.Trim()
			.Trim('"', '“', '”', '‘', '’', '『', '』', '「', '」');
		return cleaned.Length <= 64 ? cleaned : cleaned[..63].TrimEnd() + "…";
	}

	private static string DescribeOutfitBrief(OutfitSnapshot snap)
	{
		List<string> parts = new(3);
		if (!string.IsNullOrWhiteSpace(snap.HatName))
		{
			parts.Add(snap.HatName.Trim());
		}
		if (!string.IsNullOrWhiteSpace(snap.ShirtName))
		{
			parts.Add(string.IsNullOrWhiteSpace(snap.ShirtColorTag) || snap.ShirtName.Contains(snap.ShirtColorTag, StringComparison.OrdinalIgnoreCase)
				? snap.ShirtName.Trim()
				: snap.ShirtColorTag + "色" + snap.ShirtName.Trim());
		}
		if (!string.IsNullOrWhiteSpace(snap.PantsName))
		{
			parts.Add(snap.PantsName.Trim());
		}
		return parts.Count > 0 ? string.Join(" + ", parts) : Tr.Get("fashion.makeover.defaultOutfit", "沙漠节新行头");
	}

	private static int CountEquippedMakeoverSlots(Farmer player) =>
		(player.hat.Value != null ? 1 : 0) + (player.shirtItem.Value != null ? 1 : 0) + (player.pantsItem.Value != null ? 1 : 0);

	private static HashSet<string> CaptureWornQualifiedIds(Farmer player)
	{
		HashSet<string> set = new(StringComparer.OrdinalIgnoreCase);
		if (player.hat.Value?.QualifiedItemId is { Length: > 0 } h) set.Add(h);
		if (player.shirtItem.Value?.QualifiedItemId is { Length: > 0 } s) set.Add(s);
		if (player.pantsItem.Value?.QualifiedItemId is { Length: > 0 } p) set.Add(p);
		return set;
	}

	private static bool TryParseThemeAnswer(string? answerKey, out DesertMakeoverTheme theme)
	{
		switch ((answerKey ?? "").Trim().ToLowerInvariant())
		{
			case "vanilla": theme = DesertMakeoverTheme.VanillaRandom; return true;
			case "date": theme = DesertMakeoverTheme.DateGlamour; return true;
			case "mine": theme = DesertMakeoverTheme.MineIntimidation; return true;
			case "mindread": theme = DesertMakeoverTheme.EmilyMindRead; return true;
			default: theme = DesertMakeoverTheme.VanillaRandom; return false;
		}
	}

	private static string ResolveStylistName(DesertFestival? festival)
	{
		if (festival?.GetStylist() is { Name.Length: > 0 } stylist) return stylist.Name;
		if (Game1.currentLocation?.getCharacterFromName("Emily") != null) return "Emily";
		if (Game1.currentLocation?.getCharacterFromName("Sandy") != null) return "Sandy";
		return "Emily";
	}

	private static NPC? FindStylistInCurrentLocation(DesertFestival? festival, string stylistName) =>
		Game1.currentLocation?.getCharacterFromName(stylistName) ?? festival?.GetStylist();

	private string DisplayName(string npcName)
	{
		if (_npcs != null) return _npcs.Names.Display(npcName);
		try { return TextTools.CleanForGame(Game1.getCharacterFromName(npcName, mustBeVillager: false)?.displayName ?? NPC.GetDisplayName(npcName) ?? npcName); }
		catch { return npcName; }
	}

	private static void PersistLocalMakeoverMetadata(Farmer player, DesertMakeoverTheme theme, GameDate today)
	{
		player.modData[ModDataLastDayKey] = today.TotalDays.ToString();
		player.modData[ModDataLastThemeKey] = theme.ToString();
		if (string.Equals(today.Season, "spring", StringComparison.OrdinalIgnoreCase))
		{
			player.modData[ModDataSpringYearKey] = today.Year.ToString();
			player.modData[ModDataSpringThemeKey] = theme.ToString();
		}
	}

	private void RestoreLastMakeoverMetadata()
	{
		Farmer? player = Game1.player;
		if (player == null) return;
		if (player.modData.TryGetValue(ModDataLastThemeKey, out string? themeRaw) && Enum.TryParse(themeRaw, ignoreCase: true, out DesertMakeoverTheme parsed))
		{
			_lastTheme = parsed;
		}
		if (player.modData.TryGetValue(ModDataLastDayKey, out string? dayRaw) && int.TryParse(dayRaw, out int day) && day > 0 && GameState.Today.TotalDays - day <= 2)
		{
			_lastSnapshot = CapturePlayerOutfitSnapshot(player, _lastTheme, day);
		}
	}

	private void PatchMethod(Harmony harmony, string label, MethodBase? target, string? prefix, string? postfix)
	{
		if (target == null) { _log.Warn($"沙漠节换装：找不到原版方法 {label}，跳过该补丁。"); return; }
		try
		{
			harmony.Patch(
				target,
				prefix: prefix == null ? null : new HarmonyMethod(typeof(DesertMakeoverService), prefix),
				postfix: postfix == null ? null : new HarmonyMethod(typeof(DesertMakeoverService), postfix));
		}
		catch (Exception ex) { _log.Warn($"沙漠节换装：挂载补丁 {label} 失败：{ex.Message}"); }
	}
}
