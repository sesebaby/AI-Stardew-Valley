using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Compat;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Consequences;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Family;
using AISV.Core.Group;
using AISV.Core.Messenger;
using AISV.Core.Persona;
using AISV.Core.Social.Personality;
using AISV.Core.Prompts;
using AISV.Core.Scenes;
using AISV.Core.Storage;
using AISV.Core.Stories;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Approach;
using AISV.Game.Companions;
using AISV.Game.Life;
using AISV.Game.Consequences;
using AISV.Game.Awareness;
using AISV.Game.Dialogue;
using AISV.Game.Favors;
using AISV.Game.Festivals;
using AISV.Game.Group;
using AISV.Game.Looks;
using AISV.Game.Messenger;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Outings;
using AISV.Game.Scenes;
using AISV.Game.Social;
using AISV.Game.Stories;
using AISV.Game.World;
using AISV.UI;
using AISV.UI.Companions;
using AISV.UI.Dialogue;
using AISV.UI.Group;
using AISV.UI.Shell;
using AISV.UI.Theme;
using HarmonyLib;
using AISV.Integrations.Gmcm;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace AISV.Mod;

/// <summary>SMAPI 入口：只负责把各层组装起来、挂事件。具体功能都在各自的子系统里。</summary>
public sealed partial class ModEntry : StardewModdingAPI.Mod
{
	private ILog _log = NullLog.Instance;

	private ModConfig _config = new ModConfig();

	private SaveData _saveData = null!;

	private AiService _ai = null!;

	private NpcOwnershipScanner _ownership = null!;

	private OptOutList _optOut = null!;

	private NpcDirectory _npcs = null!;

	private PromptTemplates _templates = null!;

	private DialogueEngine _dialogue = null!;

	private ConversationController _conversations = null!;

	private SocialSystem _social = null!;

	private ShellContext _shell = null!;

	private ApproachCoordinator _approaches = null!;

	private AwarenessSystem _awareness = null!;

	private AwarenessSensors _sensors = null!;

	private NpcLooks _looks = null!;

	private NextDayTease _teases = null!;

	private FavorService _favors = null!;

	private StoryArcService _arcs = null!;

	private OutingService _outings = null!;

	private SceneService _scenes = null!;

	private MomentDirector _moments = null!;

	private GroupMaterial _groupMaterial = null!;

	/// <summary>(村民, 要说什么) → AI 写一句开场白（约见见面、上门收债、帮工打招呼）。</summary>
	private Func<StardewValley.NPC, string, Func<CancellationToken, Task<string?>>> _opening = null!;

	/// <summary>约见的村民走到身边：AI 照约好的事写开场白，打开能回话的对话框；写不成用备用的话。</summary>
	private void GreetOnMeetup(StardewValley.NPC npc, string fallback, string focus)
	{
		if (!_config.AiOn)
		{
			NpcSpeech.Say(npc, fallback);
			return;
		}
		Func<CancellationToken, Task<string?>> write = _opening(npc, focus);
		string name = npc.Name;
		npc.Halt();
		npc.faceGeneralDirection(StardewValley.Game1.player.getStandingPosition(), 0, false, false);
		Task.Run(async () =>
		{
			string? line = null;
			try
			{
				using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
				line = await write(cts.Token).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				_log.Debug($"{name} 见面的开场白没写成：{ex.Message}");
			}
			AISV.Game.Dialogue.MainThread.Run(() =>
			{
				string said = string.IsNullOrWhiteSpace(line) ? fallback : line!;
				if (said.Length > 0 && !_conversations.PresentPrepared(npc, said))
				{
					NpcSpeech.Say(npc, fallback);
				}
			});
		});
	}

	/// <summary>陪着走到新地方，村民随口说一句（AI 写，20 字以内；写不成不说）。</summary>
	private async Task<string?> MeetupRemarkAsync(StardewValley.NPC npc, string place)
	{
		if (!_config.AiOn)
		{
			return null;
		}
		string persona = _npcs.Persona(npc.Name, npc).Personality;
		string system = $"这次只用{PromptLanguage()}回答。\n\n你是{npc.displayName}。{persona}\n你正陪着农夫一起走走，刚走到{place}。随口说一句眼前的感想，像朋友边走边聊，20 个字以内，不加引号、不写动作。";
		AiResult r = await _ai.SendAsync(new ChatRequest("meetup_remark", system, "说一句。", 300, 0.9)).ConfigureAwait(false);
		return r.Ok && !string.IsNullOrWhiteSpace(r.Text) ? TextTools.CleanForGame(TextTools.Truncate(r.Text.Trim().Trim('"', '“', '”'), 40)) : null;
	}


	private FestivalSystem _festivals = null!;

	private GroupDirector _groups = null!;

	private TalkClock _talkClock = null!;

	private ProfilePrompt _profilePrompt = null!;

	private ThiefWatcher _thief = null!;

	private ResidentsService _residents = null!;

	private MessengerService _messenger = null!;

	private VillagerTextService _villagerTexts = null!;

	private Ecosystem _eco = null!;

	private MarketService _market = null!;

	private CommissionService _commissions = null!;

	private ErrandService _errands = null!;

	private LedgerService _ledger = null!;

	private AISV.Game.Social.AppsService _apps = null!;

	private AISV.Game.Gifts.AiGiftService _gifts = null!;

	private AISV.Game.Adult.AdultMemoryService _adult = null!;

	private CrewService _crew = null!;

	private MineBanterService _mineBanter = null!;

	private TacticsWheelOverlay _tacticsWheel = null!;

	private ScheduleOverlayService _schedules = null!;

	private MeetupService _meetups = null!;

	private SpouseStoryService _stories = null!;

	private WeeklyNewsService _news = null!;

	private AISV.Game.Promo.SoftPromoService _promo = null!;

	private AISV.Game.Phone.PhoneItem _phone = null!;

	private PhonePeek _phonePeek = null!;

	private AISV.Game.Phone.FarmComputer _computer = null!;

	private ImeCandidateWindow _ime = null!;

	private FarmHelpService _farmHelp = null!;

	private OfferDesk _offers = null!;

	public override object? GetApi() => new AiStardewValleyApi(_social?.Gossip, _openApiRegistry, () => _config);

	public override void Entry(IModHelper helper)
	{
		StepTimer timer = new StepTimer("AI星露谷 启动");
		_log = new SmapiLog(Monitor);
		using (timer.Step("配置和文字"))
		{
			_config = ReadConfig(helper);
			AISV.UI.Theme.Hearth.UseSkin("cottage");
			Tr.Use(key => helper.Translation.Get(key) is { } t && t.HasValue() ? t.ToString() : null);
			Glyphs.Use(FontHas);
		}
		if (!_config.ModOn)
		{
			// 总开关关掉：什么都不挂。
			_log.Info("config.json 里关掉了 AI星露谷（EnableMod = false）。");
			return;
		}
		using (timer.Step("AI 连接"))
		{
			HttpClient aiHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
			ChatClient chat = new ChatClient(aiHttp, () => _config, _log, text => text ?? "");
			_ai = new AiService(() => _config, chat, _log);
		}
		using (timer.Step("村民和人设"))
		{
			string data = Path.Combine(helper.DirectoryPath, "Data");
			DirectoryBackend cache = new DirectoryBackend(Path.Combine(data, "cache"));
			_ownership = new NpcOwnershipScanner(cache, _log, LenientJson);
			_optOut = new OptOutList(new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, cache, _ownership, _log);
			NpcEligibility eligibility = new NpcEligibility(() => _config, _optOut, _log);
			_npcs = new NpcDirectory(new CharacterCardStore(new DirectoryBackend(Path.Combine(data, "character-cards")), _log), eligibility);
			_templates = new PromptTemplates(new DirectoryBackend(Path.Combine(helper.DirectoryPath, "assets", "prompts")), _log);
		}
		new ConsoleCommands(_ai, _npcs, _log).Register(helper.ConsoleCommands);
		helper.ConsoleCommands.Add("aisv_shell", "打开 AI星露谷 外壳。\n用法：aisv_shell [today|social|messenger|villagers|residents|gossip|letters|diary|arcs|outings|world|market|commissions|mine|errand[:村民]|ledger|belongings:村民|loan:村民|help|news|mart|settings|profile|cards|studio|apps|mood|year|web|gtree|reviews|pelican|agenda|horoscope|sky|ads|whosaid|junimo]", (_, args) => OpenShell(args.Length > 0 ? args[0] : ""));
		using (timer.Step("存档数据"))
		{
			_saveData = new SaveData(helper.DirectoryPath, _log);
		}
		using (timer.Step("对话"))
		{
			ChildSafety.Configure(_config.ExtraChildren);
			Func<DocumentStore?> store = () => _saveData.Current;
			ConversationLog log = new ConversationLog(store, () => _config.TalkLogPerVillager);
			RelationshipStates states = new RelationshipStates(store);
			Relationships relationships = new Relationships(() => _config, states, _log);
			_dialogue = new DialogueEngine(() => _config, _ai, _templates, log, new RecentLines(), _log, PromptLanguage);
			MaterialFactory materials = new MaterialFactory(_npcs, relationships, log, store, () => _config) { OpenApiExtensionsAllowed = () => _config.OpenApiExtensionsOn };
			_opening = (npc, focus) =>
			{
				DialogueMaterial m = materials.Build(npc, npc.currentLocation?.NameOrUniqueName ?? "", openingFocus: focus);
				GameDate today = GameState.Today;
				return async ct => (await _dialogue.OpeningAsync(m, today, ct).ConfigureAwait(false))?.Dialogue;
			};
			_conversations = new ConversationController(() => _config, _ai, _dialogue, materials, relationships, _npcs, helper, _log);
			MainThread.Log = _log;
			Harmony harmony = _harmony = new Harmony(ModManifest.UniqueID);
			TalkPatch.Handler = _conversations.OnCheckAction;
			TalkPatch.Apply(harmony, _log);
			CrewPatches.Apply(harmony, _log);
			_social = new SocialSystem(() => _config, store, _ai, _templates, PromptLanguage, log, relationships, _npcs, _log);
			_shell = new ShellContext(_social, _npcs, relationships, log, () => _config, SaveConfig) { Store = store, ModFolder = helper.DirectoryPath };
			_profilePrompt = new ProfilePrompt(_shell);
			_shell.Ai = _ai;
			materials.Social = _social;
			_conversations.Talked += _social.OnTalked;
			_talkClock = new TalkClock(() => _config);
			_conversations.Talked += _ => _talkClock.Talked();
			_conversations.Skipped += _social.OnSkipped;
			GiftPatch.Handler = _social.OnGiftReceived;
			GiftPatch.Apply(harmony, _log);
			_childCards = new ChildCards(store);
			_childBook = new ChildBook(store);
			_childTalk = new ChildTalk(() => _config, _npcs, _log) { Ai = _ai, Language = PromptLanguage, Rewritten = n => !string.IsNullOrWhiteSpace(_npcs.Cards.Get(n)?.Personality), Cards = _childCards, Book = _childBook };
			_childTalk.Apply(harmony);
			ChildConversation childChat = new ChildConversation(() => _config, new ChildDialogue(_ai, _childBook, _log), _childTalk, _log);
			_childTalk.ChatRequested = childChat.Start;
			_shell.KidCards = _childCards;
			_runaway = new ChildRunaway(() => _config, store, _childTalk, _childBook, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Persona = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Display = _npcs.Names.Display,
				AdjustMood = _social.Moods.Adjust,
				Remember = (spouse, text) => _social.Gossip.AddLowKey(text, new[] { spouse }, "family", "runaway-" + GameState.Today.TotalDays, GameState.Today)
			};
			_conversations.StandInClicked = (npc, who) =>
			{
				if (AISV.Game.Fashion.MasqueradeService.IsMasqueradeClone(npc))
				{
					_masquerade?.HandleStandInCheckAction(npc, who);
					return true;
				}
				return _runaway.TryFound(npc, who);
			};
			_growth = new GrowthBook(store);
			_childTalk.Growth = _growth;
			_runaway.Growth = _growth;
			_kidGrowth = new KidGrowthService(() => _config, helper, _growth, _log)
			{
				Ai = _ai,
				Talk = _childTalk,
				KidBook = _childBook,
				Display = _npcs.Names.Display,
				Remember = (spouse, text) => _social.Gossip.AddLowKey(text, new[] { spouse }, "family", "kids-" + GameState.Today.TotalDays + "-" + text.GetHashCode(), GameState.Today),
				Letter = (npc, trigger, subject, body) => _social.PostStoryLetter(npc, trigger, subject, body, null)
			};
			_kidGrowth.Apply(harmony);
			Kids.Growth = _kidGrowth.Material;
			helper.ConsoleCommands.Add("aisv_child", "孩子调试。\n用法：aisv_child runaway | end | list | talk | add [名字] [boy] | stage <名字> <toddler|school|teen> | grow | school | traits", (_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("先进存档。");
					return;
				}
				if (args.Length > 0 && args[0] is "stage" or "grow" or "school" or "traits")
				{
					_log.Info(ChildGrowthCommand(args));
					return;
				}
				if (args.Length > 0 && args[0] == "list")
				{
					_log.Info(string.Join("；", Kids.All().Select(k => $"{k.Name} 年龄{k.Age} 在 {k.currentLocation?.Name} ({k.TilePoint.X},{k.TilePoint.Y})")) is { Length: > 0 } l ? l : "没有孩子。");
					return;
				}
				if (args.Length > 0 && args[0] == "talk" && Kids.All().FirstOrDefault(k => k.Age >= 3) is StardewValley.Characters.Child kid)
				{
					if (kid.currentLocation != StardewValley.Game1.currentLocation)
					{
						StardewValley.Game1.warpCharacter(kid, StardewValley.Game1.currentLocation, StardewValley.Game1.player.Tile + new Microsoft.Xna.Framework.Vector2(1, 0));
					}
					kid.checkAction(StardewValley.Game1.player, StardewValley.Game1.currentLocation);
					return;
				}
				if (args.Length > 0 && args[0] == "add")
				{
					// 调试：直接放一个会走路的孩子进家里，测聊天和离家出走不用等好几季。
					StardewValley.Locations.FarmHouse house = StardewValley.Utility.getHomeOfFarmer(StardewValley.Game1.player);
					StardewValley.Characters.Child added = new StardewValley.Characters.Child(args.Length > 1 ? args[1] : "小豆", args.Length > 2 && args[2] == "boy", false, StardewValley.Game1.player)
					{
						Age = 3
					};
					// 原版每晚按出生天数重算年龄，不到 55 天会变回爬，所以天数也给够。
					added.daysOld.Value = 55;
					added.currentLocation = house;
					Microsoft.Xna.Framework.Point spot = house.getRandomOpenPointInHouse(StardewValley.Game1.random, 2);
					added.Position = StardewValley.Utility.PointToVector2(spot == Microsoft.Xna.Framework.Point.Zero ? house.getKitchenStandingSpot() : spot) * 64f;
					house.characters.Add(added);
					_log.Info($"家里多了个会走路的孩子 {added.Name}。");
					return;
				}
				if (args.Length > 0 && args[0] == "end")
				{
					_runaway.Cleanup();
					_log.Info("收回了离家出走的孩子。");
					return;
				}
				_log.Info(_runaway.Force());
			});
			helper.Events.GameLoop.UpdateTicked += (_, _) =>
			{
				_runaway.OnUpdateTicked();
				_kidGrowth.OnUpdateTicked();
			};
			_approaches = new ApproachCoordinator(source => source switch
			{
				MomentDirector.Source => _config.EncountersOn,
				LedgerService.ApproachSource => _ledger?.Enabled == true,
				FarmHelpService.ApproachSource => _config.CompanionModuleOn,
				_ => _awareness.Enabled
			}, _dialogue.IsGeneratingFor, () => GenerationStatus.IsActive, () => _conversations.InDayTransition, _conversations.PresentPrepared, _log);
			_awareness = new AwarenessSystem(() => _config, store, _npcs, _approaches, materials, _dialogue, helper.DirectoryPath, _log)
			{
				AdjustMood = _social.Moods.Adjust,
				RecordGossip = text => _social.Gossip.AddThirdPartyNote(text, AwarenessSystem.Source, builtIn: true)
			};
			_teases = new NextDayTease(
				() => _config,
				store,
				n => _conversations.IsTalkingWith(n, ConversationController.TalkGraceTicks)
					|| _approaches.IsNpcBusy(n)
					|| (_awareness.IsBusyElsewhere?.Invoke(n) ?? false)
					|| (_moments?.IsInScene(n) ?? false)
					|| (_schedules?.IsHolding(n) ?? false)
					|| CrewMark.IsControlled(n)
					|| (_groups?.IsNpcInvolved(n) ?? false)
					|| NpcBusy.Is(n),
				_log,
				_npcs.IsEnabled);
			_awareness.Noted = _teases.Noted;
			_looks = new NpcLooks(helper, _log);
			PortraitOverrides.Directory = helper.DirectoryPath;
			_sensors = new AwarenessSensors(_awareness, () => _config, _npcs.IsEnabled, () => _conversations.InDayTransition, _looks.FishingPose, _log);
			_sensors.Apply(harmony, _log);
			_thief = new ThiefWatcher(() => _config, _awareness, new TheftLog(store), _log) { NoticedLoss = OnTheftNoticed };
			_thief.Attach(helper, harmony);
			helper.ConsoleCommands.Add("aisv_tease", "社死次日冒泡调试。\n用法：aisv_tease [dump] | add <trash|sleep_outside|bomb|gift> [收礼人] [disliked|hated] [目击者,…]", (_, args) => _log.Info(Context.IsWorldReady ? _teases.Command(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_thief", "Stardew Thief 兼容调试。\n用法：aisv_thief dump | sim pickpocket [村民] [caught] | sim burglary [caught]", (_, args) => _log.Info(ThiefCommand(args)));
			_sensors.Exploded += _looks.OnExplosion;
			_approaches.ExtraAttention = () => _sensors.AttentionNpc;
			materials.Awareness = _awareness.PromptBlock;
			_festivals = new FestivalSystem(() => _config, helper.DirectoryPath, _dialogue, _social, helper.ModRegistry, _log);
			_conversations.Festivals = _festivals;
			_conversations.SaveConfig = SaveConfig;
			_festivals.DanceAccepted += _looks.WearDanceOutfit;
			_conversations.FestivalTalked += _social.OnFestivalTalked;
			_conversations.FestivalInvited += _social.OnFestivalInvite;
			_conversations.FestivalSkipped += _social.OnFestivalSkipped;
			_conversations.ColdShoulder = _awareness.TryColdShoulder;
			_conversations.Talked += x => _awareness.OnTalk(x.Npc, x.PlayerText, x.ShownReaction, x.KeepSecret, x.Reaction);
			_conversations.ConversationEnded += _approaches.OnConversationEnded;
			GiftPatch.Handler += _sensors.OnGift;
			_favors = new FavorService(() => _config, store, helper, relationships, _log) { Changed = _dialogue.Invalidate };
			_dialogue.ItemRequests = _favors;
			materials.Favors = _favors.FavorBlock;
			materials.ItemRequest = _favors.RequestBlock;
			_social.OpenFavors = _favors.OpenFor;
			GiftPatch.Handler += (npc, item) => _favors.OnGift(npc, item, GiftPatch.LastGain);
			FavorPatches.Apply(harmony, _favors, _log);
			helper.ConsoleCommands.Add("aisv_favor", "托付和物品请求调试。\n用法：aisv_favor state | favor <村民> <东西> | request <村民> [模板] | complete <村民>", (_, args) => _log.Info(_favors.Command(args)));
			_conversations.Talked += x => _favors.OnReply(x.Npc, x.Reaction);
			_arcs = new StoryArcService(() => _config, store, helper.DirectoryPath, _social, log, relationships, _npcs, new StoryArcAi(_ai, _templates, PromptLanguage, _log), _log);
			materials.Arcs = _arcs.PromptBlock;
			materials.Lore = _arcs.LoreBlock;
			materials.AdultDramaAllowed = () => _config.AdultDramaOn();
			_arcs.Hostility = () => _social.Drama.Hostility();
			helper.ConsoleCommands.Add("aisv_gossip", "八卦调试。\n用法：aisv_gossip list | inject <起头的村民> <事实> [| 他的原话] | spread", (_, args) => _log.Info(Context.IsWorldReady ? GossipCommand(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_drama", "社交剧情调试。\n用法：aisv_drama [status] | hostility | <村民>", (_, args) => DramaCommand(args));
			_dialogue.PostResolutionLine = _arcs.PostResolutionLine;
			_dialogue.HasPostResolutionLine = _arcs.HasPostResolutionLine;
			_dialogue.HasFeelingToShare = _awareness.HasFeelingToShare;
			_npcs.Eligibility.SetExpelledCheck(_arcs.Expulsions.IsExpelled);
			ShopPatches.Apply(harmony, _arcs.Shops.IsDetached, _log);
			_shell.Arcs = _arcs;
			ArcScenes.Log = _log;
			_conversations.Talked += x => _arcs.OnReply(x.Npc, x.Reaction);
			helper.ConsoleCommands.Add("aisv_arc", "小剧场调试。\n用法：aisv_arc list | analyze | inject <文件> | make <标题> <村民,村民,村民> <说明> | complete <id> | conclude <id> | play <id> [舞台] | fizzle <id> | expel <村民> | return <村民>", (_, args) => _log.Info(_arcs.Command(args)));
			_conversations.Proposals = new ProposalService(() => _config, states, relationships, _npcs, _log) { Social = _social, StorySingle = _arcs.IsStorySingle };
			_conversations.Proposed += (x, points) =>
			{
				_social.OnProposal(x, points);
				_favors.OnReply(x.Npc, x.Reaction);
				_arcs.OnReply(x.Npc, x.Reaction);
			};
			_outings = new OutingService(() => _config, store, helper, relationships, _npcs, _log)
			{
				Social = _social,
				Conversations = log,
				Engine = _dialogue,
				Materials = materials,
				Proposals = _conversations.Proposals
			};
			_dialogue.Outings = _outings;
			_conversations.Outings = _outings;
			_social.OutingsToday = _outings.CompletedToday;
			_shell.Outings = _outings;
			_conversations.Outed += (x, turn) =>
			{
				_talkClock.Talked();
				_social.OnOuting(x, turn);
				if (turn.SettlesFavor)
				{
					_favors.OnReply(x.Npc, x.Reaction);
				}
				_arcs.OnReply(x.Npc, x.Reaction);
			};
			helper.ConsoleCommands.Add("aisv_outing", "约出去调试。\n用法：aisv_outing state | options <村民> | accept <村民> [出游 id] | offer | start | expire", (_, args) => _log.Info(_outings.Command(args)));
			_scenes = new SceneService(() => _config, store, helper, relationships, _npcs, _log)
			{
				Social = _social,
				AiAvailable = () => _config.AiOn && !_ai.IsDialogueUnavailable()
			};
			GroupMaterial groupMaterial = _groupMaterial = new GroupMaterial(_npcs, relationships, log, store) { Social = _social, Awareness = _awareness.PromptBlock, FarmerSightings = _awareness.FreshFarmerSightings };
			_moments = new MomentDirector(_scenes, _approaches, () => _config, _log)
			{
				IsNpcEnabled = _npcs.IsEnabled,
				IsNpcOccupied = n => _awareness.IsNpcOccupied(n),
				AiDialogueAvailable = () => _config.AiOn && !_ai.IsDialogueUnavailable(),
				TalkedToday = n => _dialogue.HasDailyState(n, GameState.IsSpouse(n), GameState.Today),
				IsGenerating = _dialogue.IsGeneratingFor,
				TodayLine = n => _dialogue.State(n)?.Line,
				DiscardOpening = (n, line) => _dialogue.DiscardUnshownOpening(n, line),
				IsTalkingTo = n => _conversations.IsTalkingWith(n),
				InDayTransition = () => _conversations.InDayTransition,
				Generating = () => GenerationStatus.IsActive,
				PrepareWalkUp = (npc, location, focus) =>
				{
					DialogueMaterial m = materials.Build(npc, location, openingFocus: focus);
					GameDate today = GameState.Today;
					return async ct => (await _dialogue.OpeningAsync(m, today, ct).ConfigureAwait(false))?.Dialogue;
				},
				WriteOverheard = (speakers, premise, location, time) =>
				{
					List<(string, string)> personas = speakers.Select(n => (n, _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality)).ToList();
					string season = StardewValley.Game1.currentSeason;
					string topic = speakers.Count > 1 ? groupMaterial.FarmerTopic(speakers, "scene") : "";
					if (topic.Length > 0)
					{
						_log.Debug("旁听：从农夫最近的事聊起：" + topic);
					}
					return ct => _dialogue.OverheardAsync(personas, premise, location, time, season, ct, topic);
				}
			};
			helper.ConsoleCommands.Add("aisv_scene", "偶遇调试。\n用法：aisv_scene status | arm <场景 id> | style <Natural|AmbientOnly|Cinematic>", (_, args) => SceneCommand(args));
			GroupChatAi groupAi = new GroupChatAi(_ai, PromptLanguage, _log);
			Func<string, bool> fishing = _awareness.IsBusyElsewhere ?? (_ => false);
			_groups = new GroupDirector(() => _config, _ai, groupAi, groupMaterial, _approaches, _dialogue, helper, _log)
			{
				Social = _social,
				IsNpcOccupied = n => _conversations.IsTalkingWith(n, ConversationController.TalkGraceTicks) || _approaches.IsNpcBusy(n) || fishing(n) || CrewMark.IsControlled(n) || _schedules.IsHolding(n) || _moments.IsInScene(n) || NpcBusy.Is(n),
				InDayTransition = () => _conversations.InDayTransition
			};
			_groups.PlayerSpoke += () => _talkClock.Talked();
			_groups.TalkAlone = _conversations.HearAloud;
			SayAloudPatch.Handler = _groups.HearAloud;
			SayAloudPatch.Apply(_harmony, _log);
			_awareness.IsBusyElsewhere = n => fishing(n) || _groups.IsNpcInvolved(n) || CrewMark.IsControlled(n) || _schedules.IsHolding(n) || NpcBusy.Is(n);
			_awareness.IsFollowing = n => CrewMark.IsControlled(n) || _meetups?.IsWithMe(n) == true;
			_residents = new ResidentsService(() => _config, store, _ai, groupAi, groupMaterial, _log) { IsViewing = () => ShellMenu.ViewingResidents };
			_shell.Residents = _residents;
			_messenger = new MessengerService(() => _config, _ai, _dialogue, materials, relationships, log, _npcs, new PhotoStore(helper.DirectoryPath, _log), _log)
			{
				Social = _social,
				Viewing = () => ShellMenu.ViewingMessenger,
				TextedBeside = OnTextedBeside
			};
			_shell.Messenger = _messenger;
			_shell.Awareness = _awareness;
			_shell.ModName = id => helper.ModRegistry.Get(id)?.Manifest.Name ?? id;
			_phonePeek = new PhonePeek(_messenger, _residents, _npcs, OpenChat, () => _config);
			_phonePeek.Attach(helper);
			_villagerTexts = new VillagerTextService(() => _config, store, _messenger, new MessengerAi(_ai, _templates, PromptLanguage), _npcs, relationships, _log) { Social = _social };
			_awareness.SendText = _villagerTexts.TryRequestText;
			helper.ConsoleCommands.Add("aisv_msg", "信使调试。\n用法：aisv_msg send <村民> <文字> | text <村民> [类型] | seen <村民> [看到的事] | open <村民> | arrive <村民> [文字] | peek [open|dismiss] | state", (_, args) => MessengerCommand(args));
			helper.ConsoleCommands.Add("aisv_group", "群聊调试。\n用法：aisv_group start | ambient | key | click <村民> | state | post <文字> | villagers | residents | farmertopic always|normal", (_, args) => GroupCommand(args));
			helper.ConsoleCommands.Add("aisv_looks", "村民临时样子调试。\n用法：aisv_looks soot <村民> | dance <村民> [帧] | clear", (_, args) => LooksCommand(args));
			_eco = new Ecosystem(_log, () => _npcs.Eligibility.LoadedModIds, _npcs.Eligibility.OwnerModId, _npcs.Eligibility.IsContentModEnabled);
			_market = new MarketService(() => _config, store, _eco, _npcs.IsEnabled, _log);
			MarketPatches.Apply(harmony, _log);
			_shell.Market = _market;
			helper.Events.Content.AssetsInvalidated += (_, e) => _eco.OnAssetsInvalidated(e.NamesWithoutLocale);
			Func<string, object, string> debugFile = DebugFiles.Writer(helper.DirectoryPath);
			helper.ConsoleCommands.Add("aisv_eco", "生态读取调试，结果写到 debug/。\n用法：aisv_eco | npc <名字> | item <ID 或 wine:(O)398>", (_, args) => _log.Info(Context.IsWorldReady ? _eco.Command(args, debugFile) : "先进存档。"));
			_commissions = new CommissionService(() => _config, store, _eco, _market, _npcs.IsEnabled, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Personality = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality
			};
			CommissionPatches.Apply(harmony, _commissions, _log);
			_shell.Commissions = _commissions;
			_shell.Favors = _favors;
			_gifts = new AISV.Game.Gifts.AiGiftService(() => _config, store, _eco, _npcs.IsEnabled, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Personality = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Feelings = () => _social.Feelings
			};
			AISV.Game.Gifts.AiGiftPatches.Apply(harmony, _gifts, _log);
			materials.GiftJson = _gifts.DialogueJson;
			_conversations.Talked += x => _gifts.OnTalked(x.Npc.Name, x.HeartsBefore, x.Reaction);
			_social.AttachGift = _gifts.PrepareLetterGift;
			_social.GiftName = _gifts.NameOf;
			_shell.Gifts = _gifts;
			helper.ConsoleCommands.Add("aisv_gift", "AI 礼物调试，dump 写到 debug/。\n用法：aisv_gift dump | candidates <村民> | json <村民> [心数] | make <村民> [物品] [ai] | letter <村民> | clear", (_, args) => GiftCommand(args, debugFile));
			_adult = new AISV.Game.Adult.AdultMemoryService(() => _config, store, _log) { Display = _npcs.Names.Display };
			materials.ReplacedHeartEvent = _adult.Catalog.IsReplacedHeartEvent;
			materials.AdultTouched = _adult.Catalog.Touches;
			_social.IsReplacedHeartEvent = _adult.Catalog.IsReplacedHeartEvent;
			helper.ConsoleCommands.Add("aisv_adult", "成人事件记忆调试。\n用法：aisv_adult dump | activate <包…|all|none> | remember <事件> | prompt <村民> | clear", (_, args) => _log.Info(Context.IsWorldReady ? _adult.Command(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_commission", "委托调试，dump 写到 debug/。\n用法：aisv_commission dump | post [种类] [村民] [物品，只限送货] | accept <id> | abandon <id> | expire <id> | clear", (_, args) => _log.Info(Context.IsWorldReady ? _commissions.Command(args, debugFile) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_market", "市场调试，结果写到 debug/。\n用法：aisv_market dump | price <id> [品质] | bin <id> <件数> [品质] | advance <天数> [id:件数,...] | set <id> <系数>", (_, args) => _log.Info(Context.IsWorldReady ? _market.Command(args, debugFile) : "先进存档。"));
			_awareness.IsTalking = n => _conversations.IsTalkingWith(n, ConversationController.TalkGraceTicks);
			// 约见不挡人入队：带走时约见自己取消。
			_crew = new CrewService(() => _config, n => _approaches.IsNpcBusy(n) || fishing(n) || _groups.IsNpcInvolved(n) || _conversations.IsTalkingWith(n) || NpcBusy.Is(n), Relationships.RawHearts, _log)
			{
				Talking = n => _conversations.IsTalkingWith(n, ConversationController.TalkGraceTicks)
			};
			_mineBanter = new MineBanterService(
				() => _config,
				() => _ai,
				_crew.ActiveFollowers,
				_npcs.Names.Display,
				name =>
				{
					StardewValley.NPC? npc = StardewValley.Game1.getCharacterFromName(name);
					string personality = _npcs.Persona(name, npc).Personality;
					string voice = _npcs.Cards.Cached(name)?.Speech?.Trim() is { Length: > 0 } cardVoice
						? cardVoice
						: BuiltInVoices.Of(name) ?? "";
					return (personality, voice);
				},
				(text, knowers, origin) =>
				{
					LowKeyGossip(text, knowers, origin);
					foreach (string who in knowers)
					{
						_social.Feelings.AddKeyMemory(who, text, GameState.Today);
					}
				},
				_log.Debug,
				PromptLanguage,
				() => _ai.IsDialogueUnavailable());
			_tacticsWheel = new TacticsWheelOverlay(
				() => _config,
				_crew.ActiveFollowers,
				() => _crew.Tactics,
				_crew.SetTactic,
				helper.Input.IsDown);
			_mineBanter.Bubbles.ExtraAvoidRect = () => _tacticsWheel.ActiveBadgeBounds;
			_crew.OnRareLoot += _mineBanter.OnRareLoot;
			_crew.OnMonsterKilled += _mineBanter.OnMonsterKilled;
			_crew.OnRescueHeal += _mineBanter.OnRescueHeal;
			_crew.OnLadderSpotted += _mineBanter.OnLadderSpotted;
			_crew.OnTacticChanged += _mineBanter.OnTacticChanged;
			_schedules = new ScheduleOverlayService(() => _config, store, helper.Reflection, n => _conversations.IsTalkingWith(n, ConversationController.TalkGraceTicks) || _approaches.IsNpcBusy(n) || fishing(n) || _groups.IsNpcInvolved(n) || NpcBusy.IsBySources(n), _log);
			_meetups = new MeetupService(() => _config, store, _schedules, _log)
			{
				Talking = n => _conversations.IsTalkingWith(n, 60),
				Remark = MeetupRemarkAsync
			};
			CompanionNet.Greet = GreetOnMeetup;
			_farmHelp = new FarmHelpService(() => _config, store, _schedules, _meetups, () => _social.Feelings, _log) { Crew = _crew, Approaches = _approaches, Opening = _opening };
			_crew.SendBack = _schedules.WalkBack;
			_crew.Store = _farmHelp.Store;
			_offers = new OfferDesk(() => _config, _meetups, _farmHelp, relationships.EffectiveHearts, _log);
			_crew.Ledger = _offers.Ledger;
			_crew.FarmVisit = (p, n) =>
			{
				// 配偶说好的帮忙不收钱，直接排进 TA 的日程。
				if (_spousePlan != null && _spousePlan.TryRoute(n, p.Task))
				{
					_farmHelp.ResolveOffer?.Invoke(p.Id);
					return true;
				}
				return _farmHelp.TryHandle(p, n);
			};
			_stories = new SpouseStoryService(() => _config, store, _meetups, _eco, _market, _npcs.IsEnabled, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Personality = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Feelings = () => _social.Feelings,
				FeelingsBlock = (n, hearts) => _social.Feelings.PromptBlock(n, _npcs.Names.Display(n), hearts, GameState.Today.TotalDays),
				PostLetter = _social.PostStoryLetter,
				Text = (n, text) =>
				{
					if (!_messenger.RecordTextedFirst(n, text, TextKind.SmallTalk))
					{
						return false;
					}
					_messenger.Arrived(n, text);
					return true;
				},
				Adult = () => _config.ModOn && _config.AdultModuleOn,
				Display = _npcs.Names.Display,
				Say = _conversations.SayNative
			};
			_commissions.Say = _conversations.SayNative;
			_errands = new ErrandService(() => _config, store, _eco, _npcs, relationships, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Mood = n => _social.Moods.Get(n)?.Temper ?? "",
				PostLetter = _social.PostErrandLetter,
				Remember = (n, text) => _social.Feelings.AddKeyMemory(n, text, GameState.Today),
				Text = (n, text) =>
				{
					if (!MessengerRules.HasPhone(n) || !_messenger.RecordTextedFirst(n, text, TextKind.SmallTalk))
					{
						return false;
					}
					_messenger.Arrived(n, text);
					return true;
				}
			};
			_shell.Errands = _errands;
			_ledger = new LedgerService(() => _config, store, _eco, _npcs, relationships, _log)
			{
				Ai = _ai,
				Approaches = _approaches,
				Opening = _opening,
				Language = PromptLanguage,
				PostLetter = _social.PostErrandLetter,
				Text = _errands.Text,
				Gossip = (text, knowers) => LowKeyGossip(text, knowers, "ledger")
			};
			_shell.Ledger = _ledger;
			_martContent = new AISV.Game.Store.MartContent(helper);
			_mart = new AISV.Game.Store.MartService(() => _config, store, _npcs, _ledger, _martContent, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Persona = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Display = _npcs.Names.Display,
				AdjustMood = _social.Moods.Adjust,
				Gossip = (text, knowers) => LowKeyGossip(text, knowers, "farmer_store"),
				OpenShelf = AISV.UI.Store.MartScreens.OpenShelf,
				OpenCheckout = AISV.UI.Store.MartScreens.OpenCheckout,
				OpenApp = () => AISV.UI.Store.MartScreens.OpenApp(_shell),
				AskArgument = AISV.UI.Store.MartScreens.AskArgument,
				Witness = o => _awareness.Record(o)
			};
			_mart.Sales.Recorded += _mart.OnSale;
			_boxes = new AISV.Game.Store.BlindBoxService(() => _config, store, _ledger, _mart, new AISV.Game.Store.BlindBoxContent(helper), helper.Input, _log)
			{
				OpenPacking = () => AISV.UI.Store.MartScreens.OpenPacking(_boxes),
				Mishap = _teases.Add
			};
			_mart.Boxes = _boxes;
			AISV.Game.Store.MartService.BoxPrice = _boxes.PriceOf;
			_shell.Boxes = _boxes;
			helper.ConsoleCommands.Add("aisv_box", "盲盒调试。\n用法：aisv_box [dump] | pack <价钱>（背包里第一样能装的拆成一件一盒）| open <村民> [fair|lucky|shady] | day | table | menu | stock | force [种类] | reset | self", (_, args) => _log.Info(Context.IsWorldReady ? _boxes.Command(args) : "先进存档。"));
			_ledger.ShopShare = _mart.ShareLeft;
			_shell.Mart = _mart;
			AISV.Game.Store.MartShopGate.Apply(harmony, _mart, _log);
			helper.ConsoleCommands.Add("aisv_store", "小超市调试。\n用法：aisv_store dump | build [x y] | customer [村民] | fence <村民> [失主] | arrest | restock | review | brawl <Pierre|Morris> | state <Pierre|Joja> <0-3> | uninstall", (_, args) => _log.Info(Context.IsWorldReady ? StoreCommand(args) : "先进存档。"));
			helper.Events.GameLoop.UpdateTicked += (_, _) =>
			{
				_mart.OnUpdateTicked();
				_mart.TickFly();
				_boxes.OnUpdateTicked();
			};
			helper.Events.Player.Warped += (_, e) =>
			{
				_mart.OnWarped(e);
				_mart.OnShopWarped(e);
			};
			_spousePlan = new SpousePlanner(() => _config, store, _schedules, _ledger, _mart, () => _social.Feelings, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Persona = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Display = _npcs.Names.Display,
				KidBook = _childBook
			};
			_mart.SpouseMinding = () => _spousePlan.Minding;
			_shell.Spouse = _spousePlan;
			_consequences = new ConsequenceService(() => _config, store, helper, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Persona = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Display = _npcs.Names.Display,
				AdjustMood = _social.Moods.Adjust,
				AddEnmity = (n, points) => relationships.Add(n, -points),
				BrokenPromise = (n, text) => _social.Feelings.BrokenPromise(n, text, GameState.Today),
				Gossip = (text, knowers) => LowKeyGossip(text, knowers, "consequence"),
				Witness = o => _awareness.Record(o),
				Confiscate = _mart.Confiscate
			};
			_mart.Consequences = _consequences;
			_meetups.StoodUp = _consequences.MissedMeetup;
			_meetups.Refuses = n => _consequences.Blocked(ConsequenceService.NoMeetups, StardewValley.Game1.player.UniqueMultiplayerID, n);
			_favors.Expired = _consequences.FavorExpired;
			_ledger.OverdueNoticed = _consequences.DebtOverdue;
			_ledger.NoCredit = () => _consequences.Blocked(ConsequenceService.NoCredit, StardewValley.Game1.player.UniqueMultiplayerID);
			_thief.CaughtBy = _consequences.TheftCaught;
			_spousePlan.Cold = n => _consequences.Blocked(ConsequenceService.ColdSpouse, StardewValley.Game1.player.UniqueMultiplayerID, n);
			_awareness.Recorded += _consequences.OnSighting;
			helper.Events.GameLoop.UpdateTicked += (_, _) => _consequences.OnUpdateTicked();
			helper.ConsoleCommands.Add("aisv_consequence", "做错事的后果调试。\n用法：aisv_consequence list | strikes | reset | fire <" + string.Join("|", Misdeeds.All) + "> <村民> [失主]", (_, args) => _log.Info(Context.IsWorldReady ? _consequences.Command(args) : "先进存档。"));
			_life = new LifeService(() => _config, store, helper, _social, _npcs, _schedules, _favors, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				Persona = n => _npcs.Persona(n, StardewValley.Game1.getCharacterFromName(n)).Personality,
				Display = _npcs.Names.Display
			};
			_villagerGrowth = new VillagerGrowthService(() => _config, store, _social, _npcs, _life, _log) { Ai = _ai, Language = PromptLanguage };
			_npcs.Growth = _villagerGrowth.Tail;
			ScheduleOverlayService.Yielding.Add(LifeService.DateOwner);
			VillageRelations.ExtraMarriage = _life.IsMarried;
			VillageRelations.ExtraMarried = _life.IsWed;
			VillageRelations.ExtraCouple = _life.IsCouple;
			_favors.RequestCompleted = _life.OnRequestCompleted;
			_ledger.JobChange = _life.JobFor;
			_shell.Life = _life;
			helper.Events.Player.Warped += (_, e) => _life.OnWarped(e);
			_net = new AISV.Game.Net.NetSync(helper, ModManifest, store, () => SocialSystem.VillageDocuments, _log);
			NetOps.Wire(_net, _social);
			_commissions.WireNet(_net);
			_ledger.WireNet(_net);
			_errands.Remote = () => _net.Linked;
			_spousePlan.WireNet(_net);
			_meetups.WireNet(_net);
			_farmHelp.WireNet(_net);
			_net.Synced += () =>
			{
				_meetups.Touch();
				_farmHelp.Touch();
			};
			helper.Events.Multiplayer.ModMessageReceived += (_, e) => _net.OnMessageReceived(e);
			helper.Events.Multiplayer.PeerDisconnected += (_, e) => _net.OnPeerDisconnected(e);
			helper.Events.GameLoop.UpdateTicked += (_, _) => _net.OnUpdateTicked();
			helper.ConsoleCommands.Add("aisv_net", "联机同步调试。\n用法：aisv_net [push]", (_, args) => _log.Info(Context.IsWorldReady ? _net.Command(args, () => new[]
			{
				"今天的心情：" + string.Join("、", _social.Moods.All.Take(6).Select(m => $"{m.Npc} {m.Level}")),
				"今天的聊天：" + string.Join("；", _social.Gossip.TodayInteractions.Select(i => $"{i.Farmer}→{i.Npc}：{i.Reply}")),
				"别的农夫和 Lewis：" + _social.Gossip.OtherFarmersToday("Lewis", StardewValley.Game1.player.Name).Trim(),
				"八卦动态：" + _social.Gossip.Feed().Count + " 条"
			}) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_growth", "村民成长调试。\n" + VillagerGrowthService.Usage, (_, args) => _log.Info(Context.IsWorldReady ? _villagerGrowth.Command(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_life", "村民人生调试。\n" + LifeService.Usage, (_, args) => _log.Info(Context.IsWorldReady ? _life.Command(args) : "先进存档。"));
			_selfCheck = new SelfCheck(helper, ModManifest, harmony, _ai, () => _config, _log) { Features = SelfCheckFeatures };
			_shell.SelfCheck = done => _selfCheck.Run(done);
			helper.ConsoleCommands.Add("aisv_selfcheck", "自检：AI 能不能来回一次、存档数据、素材、补丁、兼容 mod、配置、各功能的状态，写到 debug/selfcheck.txt。", (_, _) => _selfCheck.Run());
			helper.Events.GameLoop.UpdateTicked += (_, _) => _spousePlan.OnUpdateTicked();
			helper.ConsoleCommands.Add("aisv_spouse", "配偶日程调试。\n用法：aisv_spouse dump | plan | setup | box | ask <water|harvest|animals|hay|clear|greenhouse|ponds|machines|visit|shop|mind_shop|kids> | box", (_, args) => _log.Info(Context.IsWorldReady ? SpouseCommand(args) : "先进存档。"));
			_shell.Eco = _eco;
			_shell.TryChat = (npc, card, text, done) =>
			{
				if (StardewValley.Game1.getCharacterFromName(npc) is not StardewValley.NPC n)
				{
					done(null);
					return;
				}
				DialogueMaterial m = materials.Build(n, awarenessFeelings: false, personaOverride: _npcs.Preview(npc, card));
				string opening = Tr.Get("card.trialOpening", "（你们在路上碰见了。）");
				GameDate today = GameState.Today;
				Task.Run(async () =>
				{
					string? said = null;
					try
					{
						said = (await _dialogue.ReplyAsync(m, text, today, currentLine: opening, remember: false, requestName: "card_probe").ConfigureAwait(false))?.DisplayText;
					}
					catch (Exception ex)
					{
						_log.Warn($"试聊没成：{ex.Message}");
					}
					MainThread.Run(() => done(said));
				});
			};
			_apps = new AISV.Game.Social.AppsService(store, _npcs, _log);
			_shell.Apps = _apps;
			GameState.SkyTonight = () => AISV.Core.Apps.Observatory.PromptLine(_apps.Tonight());
			helper.ConsoleCommands.Add("aisv_apps", "应用调试。\n用法：aisv_apps meteor | sky | adopt [名字] | junimo [joy|full <数>] | junimo day", (_, args) => _log.Info(Context.IsWorldReady ? _apps.Command(args) : "先进存档。"));
			_ledger.Closeness = (a, b) =>
			{
				float seed = AISV.Core.Persona.BuiltInPersonas.Relationships.Any(r => (r.A.Equals(a, StringComparison.OrdinalIgnoreCase) && r.B.Equals(b, StringComparison.OrdinalIgnoreCase)) || (r.A.Equals(b, StringComparison.OrdinalIgnoreCase) && r.B.Equals(a, StringComparison.OrdinalIgnoreCase))) ? 0.6f : 0f;
				AISV.Core.Social.Web.NpcSocialEdge? edge = _social.Web.Find(a, b);
				return Math.Max(seed, edge == null ? 0f : (edge.Liking + edge.Trust) / 2f + 0.2f);
			};
			_ledger.Moment = _social.AddMoment;
			_social.MomentApplied = _ledger.OnMoment;
			_social.MoneyBetween = _ledger.MoneyBetween;
			_arcs.Money = _ledger.ArcMaterial;
			_gifts.Owned = _ledger.Owned;
			_gifts.GaveAway = _ledger.GaveAway;
			BarTabPatch.Room = _ledger.TabRoom;
			BarTabPatch.Charge = _ledger.ChargeTab;
			BarTabPatch.Apply(harmony, _log);
			FarmChoreExecutor.Apply(harmony);
			_conversations.LoansAvailable = n => _ledger.Usable && (_ledger.OpenDebt(n) != null || (relationships.EffectiveHearts(n) >= AISV.Core.World.Ledger.LedgerRules.LoanMinHearts && !ChildSafety.IsChild(n, StardewValley.Game1.getCharacterFromName(n)?.Age)));
			_conversations.OpenLoan = npc =>
			{
				ShellMenu menu = new ShellMenu(_shell, ShellMenu.Tab.World, null, ShellMenu.WorldTab.Ledger);
				StardewValley.Game1.activeClickableMenu = menu;
				menu.OpenLedger(npc.Name, loan: true);
			};
			_errands.Completed = _ledger.OnErrandDone;
			_errands.Kept = _ledger.OnErrandKept;
			_commissions.Paid = _ledger.OnCommissionPaid;
			_thief.Recorded = _ledger.OnTheft;
			WireTheftAndBubbleNet();
			GiftPatch.Handler += _ledger.OnGift;
			helper.ConsoleCommands.Add("aisv_ledger", "村民账本调试，dump 写到 debug/。\n" + LedgerService.Usage, (_, args) => _log.Info(Context.IsWorldReady ? _ledger.Command(args, debugFile) : "先进存档。"));
			_conversations.ErrandsAvailable = n => _errands.CanPost && _errands.Helpers().Any(h => h.Npc == n && h.Blocked == null);
			_conversations.OpenErrand = npc =>
			{
				ShellMenu menu = new ShellMenu(_shell, ShellMenu.Tab.World, null, ShellMenu.WorldTab.Commissions);
				StardewValley.Game1.activeClickableMenu = menu;
				menu.OpenErrand(npc.Name, (e, reply) =>
				{
					if (StardewValley.Game1.activeClickableMenu is not ShellMenu shown || !shown.IsAwaiting(e.Id))
					{
						return false;
					}
					StardewValley.Game1.activeClickableMenu = null;
					_conversations.SayNative(npc, reply.Line);
					if (reply.Decision == AISV.Core.World.Errands.ErrandDecision.Counter)
					{
						StardewValley.Game1.addHUDMessage(new StardewValley.HUDMessage(Tr.Get("errand.counterHint", "{{name}}还了价，到世界 > 委托 > 我发的里答复。", ("name", _npcs.Names.Display(npc.Name))), 2));
					}
					return true;
				});
			};
			helper.ConsoleCommands.Add("aisv_errand", "给村民发委托调试，list 写到 debug/。\n用法：aisv_errand list | items <类型[:来源]> | post <村民> <类型[:来源]> <物品> [数量] [天数] [收件人] [报酬] | reply <id> accept|decline|counter [金额] | counter <id> yes|no | finish <id> [fail] | withdraw <id> | prompt <村民> | clear", (_, args) => _log.Info(Context.IsWorldReady ? _errands.Command(args, debugFile) : "先进存档。"));
			CommissionPatches.PartnerHandIn = _stories.TryHandIn;
			_conversations.StoryBeat = _stories.TryOfferBeat;
			_shell.Stories = _stories;
			string debugDir = Path.Combine(helper.DirectoryPath, "debug");
			helper.ConsoleCommands.Add("aisv_story", "伴侣剧情调试，dump 写到 debug/。\n用法：aisv_story dump | marry <村民> | start <村民> [结构 1-5] | inject <村民> <结构> <文件> | prompt <村民> [结构] | theme <村民> <文字> | deliver <包> | advance <包> | scene <包> | due [天] | clear", (_, args) => _log.Info(Context.IsWorldReady ? _stories.Command(args, debugFile, debugDir) : "先进存档。"));
			materials.Dealings = n => DialoguePrompts.Join(_crew.PromptLine(n), _gifts.PromptBlock(n), _commissions.PromptBlock(n), _errands.PromptBlock(n), _ledger.PromptBlock(n), _meetups.PromptBlock(n), _stories.PromptBlock(n), _farmHelp.PromptBlock(n), _adult.PromptBlock(n), MartPromptBlock(n), _spousePlan.PromptBlock(n), _life.PromptBlock(n), _kidGrowth.PromptBlock(n));
			_news = new WeeklyNewsService(() => _config, store, _social, _market, _commissions, _log) { Ai = _ai, Language = PromptLanguage };
			_shell.News = _news;
			_news.Money = _ledger.PaperLines;
			AISV.Game.Promo.IPromoSource content = new AISV.Game.Promo.BundledPromoSource(helper.DirectoryPath, _log);
			content.LoadCached();
			_promo = new AISV.Game.Promo.SoftPromoService(() => _config, store, content, _social, _residents, _arcs, _npcs.IsEnabled, _npcs.Names.Display, ModManifest.UniqueID, _log)
			{
				Corner = AISV.Game.Promo.AuthorCornerFile.Load(helper.DirectoryPath, () => I18nCode(helper.Translation.Locale), _log),
				CornerImages = new AISV.Game.Promo.ModImages(helper.DirectoryPath, _log)
			};
			_news.Beyond = _promo.PaperColumn;
			_news.ShowBeyond = () => _promo.Enabled;
			_shell.Promo = _promo;
			_shell.Log = _log;
			_computer = new AISV.Game.Phone.FarmComputer(helper.DirectoryPath);
			helper.ConsoleCommands.Add("aisv_computer", "在脚边摆一台农场电脑。", (_, _) => _log.Info(Context.IsWorldReady ? AISV.Game.Phone.FarmComputer.PlaceHere() : "先进存档。"));
			_phone = new AISV.Game.Phone.PhoneItem(helper.DirectoryPath, helper.Input, _log, () => _phonePeek.OpenCurrent());
			helper.ConsoleCommands.Add("aisv_phone", "手机物品调试。\n用法：aisv_phone dump | give | hold | lose", (_, args) => _log.Info(Context.IsWorldReady ? _phone.Command(args) : "先进存档。"));
			_ime = new ImeCandidateWindow(() => _config, SaveConfig, _log);
			_ime.Apply();
			helper.ConsoleCommands.Add("aisv_promo", "作者作品资料调试，dump 写到 debug/。\n用法：aisv_promo dump | due | gossip | group | pelican | arc | letter", (_, args) => _log.Info(Context.IsWorldReady ? _promo.Command(args, debugFile) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_news", "周报调试，dump 写到 debug/。\n用法：aisv_news dump | publish | deliver | facts | interview | clear", (_, args) => _log.Info(Context.IsWorldReady ? _news.Command(args, debugFile) : "先进存档。"));
			materials.OfferJson = _offers.Json;
			_conversations.ReviewProposal = _offers.ReviewFace;
			_messenger.ReviewProposal = _offers.ReviewText;
			_residents.MeetupRule = _offers.GroupRule;
			_residents.ReviewMeetup = _offers.ReviewGroup;
			_shell.Meetups = _meetups;
			_shell.FarmHelp = _farmHelp;
			_shell.Offers = _offers;
			CompanionCommands companionCommands = new CompanionCommands(_schedules, _meetups, _farmHelp, _offers, debugFile);
			helper.ConsoleCommands.Add("aisv_schedule", "日程改写调试。\n用法：aisv_schedule dump | plan <村民> <地图> <x> <y> [开始] [结束] [天数] | cancel <id> | clear | npc <村民>", (_, args) => _log.Info(Context.IsWorldReady ? companionCommands.Schedule(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_meetup", "约见调试。\n用法：aisv_meetup dump | arrange <村民> <地点> <时间> [天数] [约好的事] | offer <村民> [when] [time] [where] | chat <村民|group> <村民> [when] [time] [where] [活] | answer <村民|group> <yes|no> | cancel <id> | prompt <村民>", (_, args) => _log.Info(Context.IsWorldReady ? companionCommands.Meetup(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_farmhelp", "上门帮工调试。\n用法：aisv_farmhelp dump | arrange <村民> <活> [时间] [天数] [价钱] | offer <村民> <活> <when> [time] | start <id> | end <id> | cancel <id> | shop <村民> <时间> [天数] | prompt <村民> | clear", (_, args) => _log.Info(Context.IsWorldReady ? companionCommands.FarmHelp(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_crew", "同伴调试。\n用法：aisv_crew status | offer <村民> <follow|work> [活] [摘要] | join <村民> [活] | leave <村民> | check <村民>", (_, args) => _log.Info(Context.IsWorldReady ? _crew.Command(args) : "先进存档。"));
			helper.ConsoleCommands.Add("aisv_sh", "看到听到调试。\n用法：aisv_sh fire <类型> [村民] [键=值 ...] | memories <村民> | feelings <村民> | rooms | approaches", (_, args) => AwarenessCommand(args));
			RegisterMemoryV074Commands(helper);
			InitModule14(helper, store);
			InitMartV076(helper, log);
			InitMartV077(helper, log);
			InitImmersionV078(helper, log);
			InitRomanceV080(helper, log);
			InitModule16V081(helper, Monitor);
			InitModule11V090(helper);
			_petThoughts = new PetThoughts(() => _config, _log)
			{
				Ai = _ai,
				Language = PromptLanguage,
				FirstTime = () => Hints.Hud(Hints.TipText(Tr.Get("help.pets.title", "宠物的心里话")), 6000)
			};
			helper.ConsoleCommands.Add("aisv_pet", "宠物调试：让身边的宠物马上冒一句心里话。", (_, _) => _log.Info(Context.IsWorldReady ? (_petThoughts?.Force() ?? "宠物系统尚未就绪。") : "先进存档。"));
			InitModule12V091(helper);
			InitModule15V092(helper);
			InitAuctionV100(helper, relationships);
			InitElectionV101(helper, relationships, materials);
			InitCourtV102(helper, relationships, materials);
			InitFashionV110(helper, materials);
		}
		using (timer.Step("挂事件"))
		{
			helper.Events.GameLoop.UpdateTicked += _conversations.OnUpdateTicked;
			helper.Events.GameLoop.UpdateTicked += (_, _) => _talkClock.OnUpdateTicked();
			helper.Events.GameLoop.UpdateTicked += (_, _) => _profilePrompt.OnUpdateTicked();
			helper.Events.GameLoop.UpdateTicked += (_, _) => Notices.Flush();
			helper.Events.GameLoop.OneSecondUpdateTicked += (_, _) => AnnounceFocus();
			helper.Events.GameLoop.OneSecondUpdateTicked += (_, _) => AskPresetOnce();
			helper.Events.GameLoop.UpdateTicked += (_, e) =>
			{
				_festivals.OnUpdateTicked();
				_approaches.OnUpdateTicked();
				_moments.OnUpdateTicked();
				_awareness.OnUpdateTicked();
				_teases.OnUpdateTicked();
				_sensors.OnUpdateTicked();
				_looks.OnUpdateTicked();
				_groups.OnUpdateTicked();
				_residents.OnUpdateTicked();
				_ime.OnUpdateTicked(e.Ticks);
				_messenger.OnUpdateTicked();
				_crew.OnUpdateTicked();
				_mineBanter.OnUpdateTicked();
				if (_config.ImmersionMode)
				{
					_tacticsWheel.Clear();
				}
				else
				{
					_tacticsWheel.Update();
				}
				_schedules.OnUpdateTicked();
				_meetups.OnUpdateTicked();
				_farmHelp.OnUpdateTicked();
				_gifts.OnUpdateTicked();
				_adult.OnUpdateTicked();
				_stories.OnUpdateTicked();
				if (StardewValley.Game1.ticks % 30 == 0)
				{
					_villagerTexts.OnUpdateTicked();
				}
				float dt = (float)(StardewValley.Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
				UpdateMemoryV074(dt);
				OnModule14UpdateTicked();
				OnModule16V081UpdateTicked();
				OnUpdateTickedModule11(dt);
				OnUpdateTickedModule12(dt);
				OnUpdateTickedModule15();
				OnUpdateTickedAuctionV100(dt);
				OnUpdateTickedElectionV101(dt);
				OnUpdateTickedCourtV102(dt);
				OnUpdateTickedFashionV110(dt);
			};
			helper.Events.Player.Warped += (_, e) =>
			{
				_sensors.OnWarped(e);
				_groups.OnWarped(e);
				if (e.IsLocalPlayer)
				{
					if (_saveData.Current != null)
					{
						_commissions.CheckVisits();
						_stories.OnWarped(e.NewLocation);
						OnModule14Warped(e.NewLocation);
						OnWarpedModule11(e.NewLocation);
						OnWarpedModule12(e.NewLocation);
						OnWarpedAuctionV100(e.NewLocation);
						OnWarpedElectionV101(e.NewLocation);
						OnWarpedCourtV102(e.NewLocation);
						OnWarpedFashionV110(e.OldLocation, e.NewLocation);
					}
					_mineBanter.OnWarped(e.OldLocation, e.NewLocation);
					OnModule16V081Warped(e.OldLocation, e.NewLocation);
					if (e.OldLocation != e.NewLocation)
					{
						_crew.OnWarped();
						_tacticsWheel.Clear();
						ClearMemoryV074();
					}
				}
			};
			helper.Events.World.NpcListChanged += (_, e) => _sensors.OnNpcListChanged(e);
			helper.Events.Display.MenuChanged += (_, e) => _sensors.OnMenuChanged(e.OldMenu, e.NewMenu);
			helper.Events.Display.RenderedWorld += (_, e) =>
			{
				_approaches.Draw(e.SpriteBatch);
				_sensors.Draw(e.SpriteBatch);
				_crew.DrawWorld(e.SpriteBatch);
				DrawMemoryV074World(e.SpriteBatch);
				DrawModule14World(e.SpriteBatch);
			};
			helper.Events.Display.RenderedStep += (_, e) =>
			{
				OnRenderedStepModule11(e);
				OnRenderedStepModule12(e);
				OnRenderedStepAuctionV100(e);
				OnRenderedStepElectionV101(e);
				OnRenderedStepCourtV102(e);
				OnRenderedStepFashionV110(e);
			};
			helper.Events.Content.AssetRequested += OnAssetRequested;
			new MenuTab(helper.DirectoryPath, () => OpenShell("")).Attach(helper);
			helper.Events.Input.ButtonPressed += _conversations.OnButtonPressed;
			helper.Events.Input.ButtonPressed += (_, e) =>
			{
				if (!_config.ImmersionMode)
				{
					_tacticsWheel.OnButtonPressed(e.Button, () => helper.Input.Suppress(e.Button));
				}
			};
			helper.Events.Input.ButtonPressed += OnButtonPressed;
			helper.Events.Input.ButtonPressed += (_, e) => _phone.OnButtonPressed(e);
			helper.Events.Input.ButtonPressed += (_, e) => _groups.OnButtonPressed(e);
			helper.Events.Input.ButtonReleased += (_, e) =>
			{
				if (!_config.ImmersionMode)
				{
					_tacticsWheel.OnButtonReleased(e.Button, () => helper.Input.Suppress(e.Button));
				}
			};
			helper.Events.Display.MenuChanged += _conversations.OnMenuChanged;
			helper.Events.Display.MenuChanged += (_, e) => _ledger.OnMenuChanged(e.OldMenu, e.NewMenu);
			helper.Events.Display.MenuChanged += (_, e) => OnMenuChangedElectionV101(e.OldMenu, e.NewMenu);
			helper.Events.Display.MenuChanged += (_, e) =>
			{
				if (e.NewMenu == null && e.OldMenu is StardewValley.Menus.DialogueBox && _saveData.Current != null)
				{
					StardewValley.DelayedAction.functionAfterDelay(() => _outings.TryStartHere(), 200);
				}
			};
			helper.Events.GameLoop.TimeChanged += (_, e) =>
			{
				if (_saveData.Current != null)
				{
					_petThoughts?.OnTimeChanged();
					_runaway.OnTimeChanged();
					_kidGrowth.OnTimeChanged();
					_mart.OnTimeChanged();
					_spousePlan.OnTimeChanged();
					_outings.OnTimeChanged();
					_schedules.OnTimeChanged();
					_farmHelp.OnTimeChanged();
					_commissions.CheckVisits();
					_ledger.OnTimeChanged();
					_promo.OnTimeChanged();
					_mineBanter.OnTimeChanged(e.NewTime);
					OnTimeChangedModule11(e.NewTime);
					OnTimeChangedModule12();
					OnTimeChangedAuctionV100(e.NewTime);
					OnTimeChangedElectionV101(e.NewTime);
					OnTimeChangedCourtV102(e.NewTime);
					OnTimeChangedFashionV110(e.NewTime);
				}
			};
			NpcSpeech.Show = HeadBubbles.Show;
			NpcSpeech.ShowThought = HeadBubbles.ShowThought;
			HeadBubbles.Display = _npcs.Names.Display;
			helper.Events.GameLoop.UpdateTicked += (_, _) => HeadBubbles.Update(StardewValley.Game1.currentGameTime?.ElapsedGameTime.TotalMilliseconds ?? 16.7);
			helper.Events.Display.RenderedHud += (_, e) =>
			{
				if (_config.ImmersionMode)
				{
					return;
				}
				HeadBubbles.Draw(e.SpriteBatch);
				_mineBanter.DrawHud(e.SpriteBatch);
				_groups.OnRenderedHud(e.SpriteBatch);
				ThinkingOverlay.Draw(e.SpriteBatch);
				_tacticsWheel.Draw(e.SpriteBatch);
				DrawHudAuctionV100(e.SpriteBatch);
			};
			helper.Events.GameLoop.DayEnding += OnDayEnding;
			helper.Events.GameLoop.GameLaunched += OnGameLaunched;
			helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
			helper.Events.GameLoop.DayStarted += OnDayStarted;
			helper.Events.GameLoop.Saving += OnSaving;
			helper.Events.GameLoop.ReturnedToTitle += OnReturnedToTitle;
		}
		_log.Debug(timer.Summary());
	}

	/// <summary>提示词里要求 AI 用的语言（默认跟游戏语言）。</summary>
	/// <summary>SMAPI 的语言（zh-CN、pt-BR、英文是空的）换成 i18n 文件名那种：zh、pt、en。</summary>
	private static string I18nCode(string locale) => string.IsNullOrEmpty(locale) ? "en" : locale.Split('-')[0].ToLowerInvariant();

	private string PromptLanguage() => AISV.Core.Text.PromptLanguage.Resolve(_config.SpeechLanguage, _config.SpeechLanguageName, StardewValley.LocalizedContentManager.CurrentLanguageString);

	private ModConfig ReadConfig(IModHelper helper)
	{
		try
		{
			return helper.ReadConfig<ModConfig>().Normalize();
		}
		catch (Exception ex)
		{
			_log.Warn("config.json 读不出来，先用默认设置：" + ex.Message);
			return new ModConfig();
		}
	}

	/// <summary>
	/// 找出 mod 村民的来源、加载 AI 排除名单。都在后台做；
	/// 扫描结果有缓存，mod 没变时第二次启动几乎不花时间。扫完之前，mod 村民按"来源未知"判断。
	/// </summary>
	private void StartCompatibilityScan()
	{
		List<string> loaded = new List<string>();
		foreach (IModInfo mod in Helper.ModRegistry.GetAll())
		{
			loaded.Add(mod.Manifest.UniqueID);
		}
		_npcs.Eligibility.SetLoadedMods(loaded);
		ModFolders.Warn = _log.Warn;
		IReadOnlyList<ModFolder> packs = ModFolders.ContentPatcherPacks(Helper.ModRegistry);
		IReadOnlyList<ModFolder> all = ModFolders.All(Helper.ModRegistry);
		_npcs.Eligibility.SetModFamilies(all);
		string url = _config.OptOutListOn ? _config.OptOutListUrl : "";
		Task.Run(async () =>
		{
			try
			{
				StepTimer timer = new StepTimer("AI星露谷 兼容扫描（后台）");
				int rescanned;
				using (timer.Step("NPC 归属"))
				{
					_npcs.Eligibility.SetOwners(_ownership.Scan(packs, out rescanned));
				}
				using (timer.Step("AI 排除名单"))
				{
					await _optOut.RefreshAsync(url, all);
				}
				_log.Debug(timer.Summary() + $"（重新扫了 {rescanned}/{packs.Count} 个内容包）");
			}
			catch (Exception ex)
			{
				_log.Warn("兼容扫描失败，mod 村民按来源未知处理：" + ex.Message);
			}
		});
	}

	/// <summary>内容包的 JSON 由 SMAPI 宽松读取；标准 JSON 读不了的文件用 SMAPI 自带的 Newtonsoft 转一遍。</summary>
	/// <remarks>显式传转换器数组：只传 Formatting 会绑定到新版 Newtonsoft 才有的重载，旧版 SMAPI 会拒绝加载整个 mod。</remarks>
	private static string? LenientJson(string text) => Newtonsoft.Json.Linq.JToken.Parse(text).ToString(Newtonsoft.Json.Formatting.None, Array.Empty<Newtonsoft.Json.JsonConverter>());

	private ChildCards? _childCards;

	private ChildBook? _childBook;

	private ChildTalk? _childTalk;

	private PetThoughts? _petThoughts;

	private ChildRunaway _runaway = null!;

	private GrowthBook? _growth;

	private KidGrowthService _kidGrowth = null!;

	private Harmony _harmony = null!;

	private AISV.Game.Store.MartContent _martContent = null!;

	private AISV.Game.Store.MartService _mart = null!;

	private AISV.Game.Store.BlindBoxService _boxes = null!;

	private ConsequenceService _consequences = null!;

	private AISV.Game.Net.NetSync _net = null!;

	/// <summary>小事传成八卦（账本、小超市、后果）：联机的农场帮手交给房主记。</summary>
	private void LowKeyGossip(string text, IReadOnlyList<string> knowers, string origin)
	{
		if (_net.Linked)
		{
			_net.ToHost(NetOps.LowKey, new NetOps.LowKeyGossip(text, knowers.ToList(), origin));
			return;
		}
		_social.Gossip.AddLowKey(text, knowers.ToList(), origin, origin + "-" + GameState.Today.TotalDays + "-" + text.GetHashCode(), GameState.Today);
	}

	private SpousePlanner _spousePlan = null!;

	private LifeService _life = null!;

	private VillagerGrowthService _villagerGrowth = null!;

	/// <summary>聊天素材：这位村民最近在农夫的店里买过什么；Pierre 和 Morris 还知道自己的店现在怎么样。</summary>
	private SelfCheck _selfCheck = null!;

	private string MartPromptBlock(string npc)
	{
		if (!_config.FarmerMart)
		{
			return "";
		}
		string bought = AISV.Core.Store.StoreSaleBook.PromptBlock(_mart.Sales.By(npc, StardewValley.Game1.Date.TotalDays, 7), StardewValley.Game1.player.Name);
		string rival = npc == "Pierre" ? AISV.Core.Store.Competition.Pierre : npc == "Morris" ? AISV.Core.Store.Competition.Joja : "";
		string state = rival.Length > 0 && _mart.Health(rival) > AISV.Core.Store.Competition.Normal
			? $"你的店被{StardewValley.Game1.player.Name}开的农夫小超市抢了生意，现在{AISV.Game.Store.MartService.HealthName(_mart.Health(rival))}。"
			: "";
		return string.Join("\n", new[] { bought, state }.Where(x => x.Length > 0).Select(x => "- " + x));
	}

	private static Microsoft.Xna.Framework.Graphics.SpriteFont? _glyphFont;
	private static HashSet<char> _glyphSet = new HashSet<char>();

	/// <summary>当前语言的游戏字体画不画得出这个字（换语言时字体会换，跟着重建）。</summary>
	private static bool FontHas(char c)
	{
		Microsoft.Xna.Framework.Graphics.SpriteFont? font = StardewValley.Game1.smallFont;
		if (font == null)
		{
			return true;
		}
		if (!ReferenceEquals(font, _glyphFont))
		{
			_glyphSet = new HashSet<char>(font.Characters);
			_glyphFont = font;
		}
		return _glyphSet.Contains(c);
	}

	/// <summary>失主发现少了东西，不知道是谁：心情变差，这件事在镇上传开。</summary>
	private void OnTheftNoticed(TheftRecord r, string place)
	{
		List<string> victims = r.Victims.Where(_npcs.IsEnabled).ToList();
		if (victims.Count == 0)
		{
			return;
		}
		foreach (string v in victims)
		{
			_social.Moods.Adjust(v, TheftText.MoodDrop(r.Value));
			_dialogue.Invalidate(v);
		}
		LowKeyGossip(TheftText.LossGossip(r, _npcs.Names.Display, place), victims, "stardew_thief");
	}

	private void SaveConfig(ModConfig config)
	{
		bool martChanged = _martContent != null && (_martContent.Enabled != config.FarmerMart || _boxes.Content.Enabled != (config.FarmerMart && config.BlindBoxes));
		_config = config;
		if (martChanged)
		{
			// 小超市、盲盒开关变了：木匠铺卖不卖小超市、货架、打包台。
			_martContent.Enabled = config.FarmerMart;
			_boxes.Content.Enabled = config.FarmerMart && config.BlindBoxes;
			Helper.GameContent.InvalidateCache("Data/Buildings");
			Helper.GameContent.InvalidateCache("Data/Shops");
		}
		AISV.UI.Theme.Hearth.UseSkin("cottage");
		SyncNoticeSuppressionV078();
		AISV.Integrations.Config.ConfigWriter.Write(Helper, config);
		_moments?.OnStyleChanged();
		if (Context.IsWorldReady)
		{
			_resortAttire?.OnConfigChanged();
			_npcWardrobe?.OnConfigChanged();
			_masquerade?.OnConfigChanged();
		}
	}

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_idCardRenderer?.Dispose();
			_customNpcExporter?.Dispose();
			DisposeCourtV102();
			DisposeFashionV110();
		}
		base.Dispose(disposing);
	}
}
