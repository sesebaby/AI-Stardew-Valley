using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Festivals;
using AISV.Core.Dialogue;
using AISV.Core.Outings;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Festivals;
using AISV.Game.Outings;
using AISV.Game.Social;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.GameData.Shops;
using StardewValley.Menus;
using GameDialogue = StardewValley.Dialogue;

namespace AISV.UI.Dialogue;

/// <summary>
/// 和村民的日常对话流程：点村民 → 后台生成开场白（期间显示"在想"）→ 游戏对话框显示 → 关掉后打开回复框 →
/// 评估回复 → 加好感、做动作、显示反应 → 还有轮数就再开回复框，否则结束。
/// </summary>
public sealed partial class ConversationController
{
	/// <summary>这几位点了不说话、直接开店（游戏原台词又关掉时）。</summary>
	private static readonly HashSet<string> ShopOwners = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Krobus", "HatMouse", "Raccoon", "Marlon", "TravelingCart" };

	private readonly Func<ModConfig> _config;

	private readonly AiService _ai;

	private readonly DialogueEngine _engine;

	private readonly MaterialFactory _materials;

	private readonly Relationships _relationships;

	private readonly NpcDirectory _npcs;

	private readonly IModHelper _helper;

	private readonly ILog _log;

	// 显示过 AI 台词、还没聊完的村民；以及我们塞进 CurrentDialogue、还没被看完的那句。
	private readonly HashSet<string> _aiNpcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, GameDialogue> _pending = new Dictionary<string, GameDialogue>(StringComparer.OrdinalIgnoreCase);

	private NPC? _current;

	private NPC? _dialogueSpeaker;

	/// <summary>正在说的是游戏自己的一段话（交付道谢、伴侣剧情），关掉时不接回复流程。</summary>
	private string? _nativeSpeaker;

	private bool _generating;

	private bool _executingVanilla;

	// 从亲吻圆盘选了"聊天"后重新进 checkAction：这一次不再弹圆盘。
	private bool _skipChoice;

	private string? _bypassText;

	private KeybindList? _bypass;

	private bool _dayTransition;

	// 聊天框里说的话被这位村民听见：这次由玩家先开口，开了回复框就把这句发出去。
	private string? _heardText;

	// 回复框状态。
	private bool _waitingForReply;

	private NPC? _replyingTo;

	private ReplyMenu? _menu;

	private int _remainingTurns;

	private string? _lastReaction;

	private string? _lastEmotion;

	private IReadOnlyList<QuickReply> _lastQuick = Array.Empty<QuickReply>();

	private CancellationTokenSource? _replyCts;

	// 换天、回标题时加一，晚到的后台结果据此丢掉。
	private int _epoch;

	public ConversationController(Func<ModConfig> config, AiService ai, DialogueEngine engine, MaterialFactory materials, Relationships relationships, NpcDirectory npcs, IModHelper helper, ILog log)
	{
		_config = config;
		_ai = ai;
		_engine = engine;
		_materials = materials;
		_relationships = relationships;
		_npcs = npcs;
		_helper = helper;
		_log = log;
	}

	/// <summary>聊完一轮后通知（八卦、日记、心情、记忆、性格演变接在这里）。</summary>
	public event Action<Exchange>? Talked;

	/// <summary>回复显示之前审一下提议（不成会把那句换成婉拒）。</summary>
	public Action<NPC, NpcReaction, int>? ReviewProposal { get; set; }

	private readonly Dictionary<string, int> _lastTalkTick = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	/// <summary>玩家按了"不回了"、而且今天有开场白时：村民名、开场白。</summary>
	public event Action<string, string>? Skipped;

	/// <summary>一场对话结束（不管是聊完、跳过还是关掉）。</summary>
	public event Action<string>? ConversationEnded;

	/// <summary>刚发过大火的村民这次不理人时给出一句话（null 表示照常聊）。</summary>
	public Func<NPC, string?>? ColdShoulder { get; set; }

	/// <summary>伴侣剧情先问一句（有话想说、打怪回报）；接手了返回 true。</summary>
	public Func<NPC, bool>? StoryBeat { get; set; }

	/// <summary>回复框里能不能托这位村民办事。</summary>
	public Func<string, bool>? ErrandsAvailable { get; set; }

	/// <summary>从回复框打开托他办事的表单（对话先结束）。</summary>
	public Action<NPC>? OpenErrand { get; set; }

	public Func<string, bool>? LoansAvailable { get; set; }

	/// <summary>从回复框打开他的家当页借钱（对话先结束）。</summary>
	public Action<NPC>? OpenLoan { get; set; }

	public bool InDayTransition => _dayTransition;

	/// <summary>点到了替身（离家出走的孩子之类）：接管了返回 true；没接管交给游戏。</summary>
	public Func<NPC, Farmer, bool>? StandInClicked { get; set; }

	/// <summary>改了设置后存盘（回复框里的"下次我先开口"用）。</summary>
	public Action<ModConfig>? SaveConfig { get; set; }

	/// <summary>按住"跳过 AI"键：这次点村民交给游戏原来的互动。</summary>
	private bool BypassHeld()
	{
		string text = _config().VanillaInteractKey ?? "";
		if (!string.Equals(text, _bypassText, StringComparison.Ordinal))
		{
			_bypassText = text;
			_bypass = KeybindList.TryParse(text, out KeybindList? parsed, out _) ? parsed : null;
		}
		return _bypass?.IsDown() == true;
	}

	private static bool MarriedOrRoommate(Farmer who, string name) => who.friendshipData.TryGetValue(name, out Friendship? f) && (f.IsMarried() || f.IsRoommate());

	/// <summary>配偶今天还能照原版亲到（抱到）时弹圆盘；弹了返回 true。</summary>
	private bool TryOfferKiss(NPC npc, Farmer who, GameLocation location)
	{
		if (MarriedOrRoommate(who, npc.Name))
		{
			_log.Debug($"亲吻检查：skip={_skipChoice} on={_config().KissChoiceMenu} menu={Game1.activeClickableMenu?.GetType().Name}");
		}
		if (_skipChoice || !_config().KissChoiceMenu || Game1.activeClickableMenu != null || !MarriedOrRoommate(who, npc.Name))
		{
			return false;
		}
		Vector2 delta = who.getStandingPosition() - npc.getStandingPosition();
		KissRules.Situation s = new KissRules.Situation(true, who.getFriendshipHeartLevelForNPC(npc.Name), npc.sleptInBed.Value, Game1.timeOfDay, npc.isMoving(), npc.Sprite.CurrentAnimation != null,
			npc.hasTemporaryMessageAvailable(), who.ActiveObject != null, npc.hasBeenKissedToday.Value, delta.X, delta.Y);
		if (!KissRules.CanOffer(s))
		{
			_log.Debug($"不弹亲吻圆盘：{s}");
			return false;
		}
		bool roommate = who.friendshipData.TryGetValue(npc.Name, out Friendship? f) && f.IsRoommate();
		npc.Halt();
		npc.faceGeneralDirection(who.getStandingPosition(), 0, opposite: false, useTileCalculations: false);
		List<InteractChoiceMenu.Choice> choices = new List<InteractChoiceMenu.Choice>
		{
			new InteractChoiceMenu.Choice(Tr.Get("choice.chat", "聊天"), InteractChoiceMenu.Icon.Talk, () => ChatAfterChoice(npc, who, location)),
			roommate
				? new InteractChoiceMenu.Choice(Tr.Get("choice.hug", "拥抱"), InteractChoiceMenu.Icon.Hug, () => DoVanillaKiss(npc, who, location))
				: new InteractChoiceMenu.Choice(Tr.Get("choice.kiss", "亲吻"), InteractChoiceMenu.Icon.Heart, () => DoVanillaKiss(npc, who, location))
		};
		string? hint = null;
		if (who.mailReceived.Add("AISV_KissChoiceHint"))
		{
			hint = Tr.Get("choice.bypassHint", "按住 {{key}} 再点 = 游戏原来的互动", ("key", BypassKeyName()));
		}
		Game1.activeClickableMenu = new InteractChoiceMenu(npc, choices, hint);
		UsageNote.Note("kiss_menu");
		return true;
	}

	private string BypassKeyName()
	{
		string text = (_config().VanillaInteractKey ?? "").Split(',')[0].Trim();
		return text.Length == 0 ? "?" : text;
	}

	private void ChatAfterChoice(NPC npc, Farmer who, GameLocation location)
	{
		_skipChoice = true;
		try
		{
			npc.checkAction(who, location);
		}
		finally
		{
			_skipChoice = false;
		}
	}

	/// <summary>让游戏原来的亲吻（拥抱）照常发生：原版只有在没有待说台词时才亲，所以先把台词收起来，亲完放回去。</summary>
	private void DoVanillaKiss(NPC npc, Farmer who, GameLocation location)
	{
		GameDialogue[] saved = npc.CurrentDialogue.ToArray();
		List<MarriageDialogueReference> marriage = npc.currentMarriageDialogue.ToList();
		npc.CurrentDialogue.Clear();
		npc.currentMarriageDialogue.Clear();
		_executingVanilla = true;
		try
		{
			npc.checkAction(who, location);
			UsageNote.Note("kiss");
		}
		catch (Exception ex)
		{
			_log.Warn($"让 {npc.Name} 照原版亲吻时出错：{ex.Message}");
		}
		finally
		{
			_executingVanilla = false;
			for (int i = saved.Length - 1; i >= 0; i--)
			{
				npc.CurrentDialogue.Push(saved[i]);
			}
			foreach (MarriageDialogueReference m in marriage)
			{
				npc.currentMarriageDialogue.Add(m);
			}
		}
	}

	/// <summary>玩家先开口：不生成开场白，直接打开空着的回复框。今天有非说不可的话（故事收尾、初次见面、心事件后续、心里搁着的事）时返回 false，照常由 TA 先说。</summary>
	private bool TryPlayerFirst(NPC npc, GameLocation location, bool spouse)
	{
		DialogueMaterial material = _materials.Build(npc, location?.Name, "", awarenessFeelings: false);
		// 聊天框里你已经开了口，就先回你这句；TA 想先说的事留到下次。
		if (_heardText == null && _engine.MustSpeakFirst(material))
		{
			_log.Debug($"{npc.Name} 今天有话要先说，这次还是 TA 开场。");
			return false;
		}
		GameDate today = GameState.Today;
		_engine.BeginPlayerFirst(npc.Name, spouse, today);
		TodayDialogue? state = _engine.State(npc.Name);
		if (state == null || state.SpokeToday || !string.IsNullOrEmpty(state.Line))
		{
			return false;
		}
		BeginBusyTalk(npc);
		ClearHeadBubble(npc);
		_aiNpcs.Add(npc.Name);
		_current = npc;
		_remainingTurns = 0;
		OpenReplyMenu(npc, "", null, multiTurn: false);
		if (_heardText is string said)
		{
			_menu?.SubmitNow(said);
		}
		UsageNote.Note("player_first");
		_log.Debug($"玩家先开口：直接打开和 {npc.Name} 的回复框。");
		return true;
	}

	/// <summary>
	/// 聊天框里说的话只被这一位村民听见：像点了他一样开聊，只是由你先开口、这句话直接说出去（他有话要先说也先回你这句）。
	/// 聊过了、正忙、AI 用不了时返回 false（这次不理）。
	/// </summary>
	public bool HearAloud(NPC npc, string text)
	{
		// 开店的那几位（科罗布斯、马龙……）对着说话不开店。
		if (Game1.activeClickableMenu != null || Game1.dialogueUp || _generating || _waitingForReply || Festivals?.Active != null || InPlainEvent || ShopOwners.Contains(npc.Name))
		{
			return false;
		}
		_heardText = text;
		try
		{
			return OnCheckAction(npc, Game1.player, npc.currentLocation ?? Game1.currentLocation) == false;
		}
		finally
		{
			_heardText = null;
		}
	}

	/// <summary>回复框里点了"让 TA 先说"：照常生成开场白，填进台词卡。</summary>
	private void RequestOpener(NPC npc, ReplyMenu menu)
	{
		DialogueMaterial material = _materials.Build(npc, npc.currentLocation?.Name, _config().FeedGameLineToAi ? GameState.VanillaLine(npc) : "");
		GameDate today = GameState.Today;
		TimeSpan budget = TimeSpan.FromSeconds(SlotRouter.DialogueWatchdogSeconds(_config()));
		int epoch = _epoch;
		Task.Run(async () =>
		{
			string? line = null;
			IReadOnlyList<QuickReply> quick = Array.Empty<QuickReply>();
			try
			{
				using CancellationTokenSource cts = new CancellationTokenSource(budget);
				line = (await _engine.OpeningAsync(material, today, cts.Token).ConfigureAwait(false))?.Dialogue;
				// 开场白附带的快捷回复已经花了 token：一起放上去。
				quick = _engine.State(npc.Name)?.Quick ?? quick;
			}
			catch (Exception ex)
			{
				_log.Warn($"给 {npc.Name} 补生成开场白时出错：{ex.Message}");
			}
			MainThread.Run(() =>
			{
				if (epoch == _epoch && Game1.activeClickableMenu == menu)
				{
					menu.ShowOpener(line);
					if (line != null && QuickRepliesShown(Festivals?.Active) && quick.Count > 0)
					{
						menu.SetQuickReplies(quick);
					}
				}
			});
		});
	}

	/// <summary>节日对话（没有就都按游戏原来的走）。</summary>
	public FestivalSystem? Festivals { get; set; }

	/// <summary>节日上聊了一轮：不走日常的聊天后续。</summary>
	public event Action<string, Exchange>? FestivalTalked;

	public event Action<FestivalInviteOutcome>? FestivalInvited;

	/// <summary>表白/求婚聊完的一轮和计入的好感。</summary>
	public event Action<Exchange, int>? Proposed;

	public ProposalService? Proposals { get; set; }

	/// <summary>节日上没回话：(节日名, 村民)。</summary>
	public event Action<string, string>? FestivalSkipped;

	/// <summary>刚说过话的宽限（约 30 秒）：这时玩家站在村民面前不算盯着看，也不该冒出别的头顶气泡。</summary>
	public const int TalkGraceTicks = 1800;

	/// <summary>玩家正在和这位村民说话、正在等他的台词，或 <paramref name="graceTicks"/> 帧内刚说过。</summary>
	public bool IsTalkingWith(string npcName, int graceTicks = 0)
	{
		bool now = string.Equals(_current?.Name, npcName, StringComparison.OrdinalIgnoreCase)
			|| (Game1.dialogueUp && string.Equals(Game1.currentSpeaker?.Name, npcName, StringComparison.OrdinalIgnoreCase))
			|| _engine.IsGeneratingFor(npcName);
		if (now)
		{
			return true;
		}
		return _lastTalkTick.TryGetValue(npcName, out int t) && Game1.ticks - t >= 0 && Game1.ticks - t < graceTicks;
	}

	// ---------------- 点村民 ----------------

	/// <summary>Harmony 前缀调用。返回 null 表示交给游戏原来的 checkAction；否则是 checkAction 的返回值。</summary>
	public bool? OnCheckAction(NPC npc, Farmer? who, GameLocation location)
	{
		try
		{
			if (who == null || _executingVanilla)
			{
				return null;
			}
			if (NpcBusy.IsStandIn(npc))
			{
				return TryHandleStandInClick(npc, who) ? true : null;
			}
			// 聊天框里说的话不看跳过键：打字时可能正按着 Alt（输入法、特殊字符）。
			if (_heardText == null && BypassHeld())
			{
				_log.Debug($"按着跳过键点了 {npc.Name}：交给游戏原来的互动。");
				return null;
			}
			// 过场事件交给游戏；节日上另走一条路。
			if (Game1.eventUp || Game1.currentLocation?.currentEvent != null)
			{
				return Festivals?.Active is FestivalPack festival ? OnFestivalCheck(npc, who, location, festival) : null;
			}
			string name = npc.Name;
			bool spouse = GameState.IsSpouse(name);
			if (npc.IsInvisible || (npc.isMoving() && !spouse))
			{
				return null;
			}
			if (string.IsNullOrEmpty(name) || !npc.IsVillager || !_npcs.IsEnabled(npc) || _executingVanilla)
			{
				return null;
			}
			bool allowVanilla = _config().GameLinesWhenAiDown;
			// 手里拿着东西：是送礼或交任务物品，交给游戏。
			if (who.ActiveObject != null && _heardText == null)
			{
				return null;
			}
			if (TryBlockBusyNpc(npc))
			{
				return false;
			}
			if (ColdShoulder?.Invoke(npc) is string refusal)
			{
				npc.CurrentDialogue.Clear();
				npc.CurrentDialogue.Push(new GameDialogue(npc, null, GameDialogueText.ForDisplay(refusal, who.Name ?? "")));
				Draw(npc);
				return false;
			}
			if (!_generating && StoryBeat?.Invoke(npc) == true)
			{
				return false;
			}
			if (_generating)
			{
				if (allowVanilla)
				{
					return null;
				}
				if (TryOpenShop(name))
				{
					return false;
				}
				_log.Debug($"另一句 AI 台词还在生成，先不让 {name} 说游戏原来的话。");
				return false;
			}
			if (HasContinuedDialogue(npc))
			{
				return null;
			}
			bool pending = HasPendingAiDialogue(npc);
			if (pending)
			{
				return null;
			}
			if (_heardText == null && TryOfferKiss(npc, who, location))
			{
				return false;
			}
			if (_ai.IsDialogueUnavailable())
			{
				if (allowVanilla)
				{
					return null;
				}
				if (TryOpenShop(name))
				{
					return false;
				}
				ShowNotices();
				_log.Info($"现在用不了 AI，{name} 这次不说话（设置里没开\"AI 不可用时说游戏原来的台词\"）。");
				return false;
			}
			GameDate today = GameState.Today;
			TodayDialogue? state = _engine.State(name);
			if (state != null && state.SpokeToday && !_engine.CanStartDaily(name, spouse, today) && !_engine.CanResume(name, spouse))
			{
				if (allowVanilla || pending)
				{
					return null;
				}
				if (TryOpenShop(name))
				{
					return false;
				}
				_log.Debug($"今天已经和 {name} 聊过了。");
				return false;
			}
			string? pendingLine = state?.HeldReply;
			bool resumeReaction = !string.IsNullOrWhiteSpace(pendingLine);
			string? again = resumeReaction ? pendingLine : state?.Line;
			if (((state != null && state.Spent && !state.SpokeToday) || _engine.CanResume(name, spouse)) && !string.IsNullOrEmpty(again))
			{
				// 生成过、没聊完（玩家关掉后又点）：直接再显示一次。
				Present(npc, again!, resumeReaction ? state!.HeldFace ?? Emotion.Neutral : null);
				_log.Debug($"再次显示 {name} 之前的话。");
				return false;
			}
			if ((_config().PlayerStartsTalk || _heardText != null) && Festivals?.Active == null && TryPlayerFirst(npc, location, spouse))
			{
				return false;
			}
			StartGeneration(npc, who, location, allowVanilla);
			return false;
		}
		catch (Exception ex)
		{
			_log.Error("处理点村民时出错：" + ex);
			_generating = false;
			return null;
		}
	}

	/// <summary>换天或回标题之后才到的失败，不再显示到新的一天上。</summary>
	private void ReportIfCurrent(int epoch, string reason)
	{
		if (epoch == _epoch)
		{
			GenerationStatus.ReportFailure(reason);
		}
	}

	private void StartGeneration(NPC npc, Farmer who, GameLocation location, bool allowVanilla)
	{
		string name = npc.Name;
		_generating = true;
		BeginBusyTalk(npc);
		ClearHeadBubble(npc);
		string vanilla = _config().FeedGameLineToAi ? GameState.VanillaLine(npc) : "";
		_log.Debug(vanilla.Length > 0 ? $"拿到 {name} 本来要说的台词（{vanilla.Length} 字）。" : $"{name} 这次没有可参考的游戏台词。");
		DialogueMaterial material = _materials.Build(npc, location?.Name, vanilla);
		GameDate today = GameState.Today;
		TimeSpan budget = TimeSpan.FromSeconds(SlotRouter.DialogueWatchdogSeconds(_config()));
		DateTime started = DateTime.UtcNow;
		int epoch = _epoch;
		CancellationTokenSource cts = new CancellationTokenSource();
		GenerationStatus.Begin(name, _npcs.Names.Display(name), cts, budget);
		Task.Run(async () =>
		{
			string? line = null;
			bool watchdog = false;
			try
			{
				Task<OpeningResult?> task = _engine.OpeningAsync(material, today, cts.Token);
				if (await Task.WhenAny(task, Task.Delay(budget)).ConfigureAwait(false) == task)
				{
					line = (await task.ConfigureAwait(false))?.Dialogue;
				}
				else
				{
					watchdog = true;
					cts.Cancel();
					_log.Warn($"等 {name} 的开场白超过 {budget.TotalSeconds:0} 秒，放弃。");
					ReportIfCurrent(epoch, Tr.Get("thinking.timedOut", "等了 {{seconds}} 秒还没回音。模型可能太慢，换个快一点的模型或调短超时试试。", ("seconds", (int)budget.TotalSeconds)));
				}
			}
			catch (OperationCanceledException)
			{
				ReportIfCurrent(epoch, Tr.Get("thinking.cancelled", "不等了。马上可以再和对方说话。"));
			}
			catch (Exception ex)
			{
				_log.Error($"生成 {name} 的开场白时出错：{ex.Message}");
				ReportIfCurrent(epoch, Tr.Get("thinking.failed", "AI 请求失败，详情在 SMAPI 日志里。"));
			}
			finally
			{
				bool byPlayer = GenerationStatus.CancelledByPlayer(name);
				GenerationStatus.End(name);
				if (string.IsNullOrEmpty(line) && GenerationStatus.Failure == null && !byPlayer)
				{
					ReportIfCurrent(epoch, FailureReason(started));
				}
				cts.Dispose();
			}
			MainThread.Run(() =>
			{
				if (epoch == _epoch)
				{
					FinishGeneration(npc, who, location, line, watchdog, started);
				}
			});
		});
	}

	private void FinishGeneration(NPC npc, Farmer who, GameLocation? location, string? line, bool watchdog, DateTime started)
	{
		try
		{
			ShowNotices();
			if (!string.IsNullOrEmpty(line))
			{
				if (CanPresent(npc, location))
				{
					Present(npc, line, null);
					_log.Debug($"显示 {npc.Name} 的 AI 开场白。");
				}
				else
				{
					EndBusyTalk(npc.Name);
					_log.Debug($"{npc.Name} 的开场白好了，但玩家已经走开或开了别的菜单，留到下次点他时再说。");
				}
				return;
			}
			EndBusyTalk(npc.Name);
			// AI 没给出台词：总是退回游戏原来的对话，不让村民一句话都不说。
			if (_config().GameLinesWhenAiDown || watchdog || _ai.FailedSince(started))
			{
				if (CanPresent(npc, location))
				{
					_log.Info($"{npc.Name} 没有生成出台词，改说游戏原来的话。");
					_executingVanilla = true;
					try
					{
						npc.checkAction(who, location ?? npc.currentLocation);
					}
					finally
					{
						_executingVanilla = false;
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Error($"显示 {npc.Name} 的台词时出错：{ex.Message}");
		}
		finally
		{
			_generating = false;
		}
	}

	/// <summary>把一句话放进村民的对话里并打开游戏对话框（emotion 不为 null 时附上立绘表情）。</summary>
	private void Present(NPC npc, string text, string? emotion)
	{
		_aiNpcs.Add(npc.Name);
		npc.CurrentDialogue.Clear();
		GameDialogue d = new GameDialogue(npc, null, emotion == null ? GameDialogueText.ForDisplay(text, Game1.player?.Name ?? "") : WithEmotion(npc, text, emotion));
		d.overridePortrait = PortraitOverrides.For(npc.Name, emotion);
		npc.CurrentDialogue.Push(d);
		_pending[npc.Name] = d;
		_current = npc;
		Draw(npc);
		if (Game1.dialogueUp || Game1.activeClickableMenu is DialogueBox)
		{
			BeginBusyTalk(npc);
		}
		else
		{
			EndBusyTalk(npc.Name);
			if (_current == npc)
			{
				_current = null;
			}
		}
	}

	/// <summary>走过来的村民开口：显示准备好的话，现在显示不了就返回 false。</summary>
	public bool PresentPrepared(NPC npc, string line)
	{
		if (!CanPresent(npc, Game1.currentLocation) || TryBlockBusyNpc(npc))
		{
			return false;
		}
		Present(npc, line, null);
		return true;
	}

	private void Draw(NPC npc)
	{
		if (_dayTransition || Game1.newDay || !Context.IsWorldReady || InPlainEvent || npc.CurrentDialogue.Count == 0)
		{
			return;
		}
		ClearHeadBubble(npc);
		Game1.drawDialogue(npc);
	}

	/// <summary>过场事件里（节日不算）不插对话。</summary>
	private static bool InPlainEvent => (Game1.eventUp || Game1.currentLocation?.currentEvent != null) && !Game1.isFestival();

	private bool CanPresent(NPC npc, GameLocation? location)
	{
		if (_dayTransition || Game1.newDay || !Context.IsWorldReady || InPlainEvent)
		{
			return false;
		}
		if (location == null || Game1.currentLocation != location || npc.currentLocation != location)
		{
			return false;
		}
		return Game1.activeClickableMenu == null && !Game1.dialogueUp;
	}

	// ---------------- 节日 ----------------

	// ---------------- 对话框和回复框 ----------------

	/// <summary>村民说一段不走 AI 流程的话（交付道谢、伴侣剧情的台词）。</summary>
	public void SayNative(NPC npc, string text)
	{
		_nativeSpeaker = npc.Name;
		npc.CurrentDialogue.Push(new StardewValley.Dialogue(npc, null, text));
		Game1.drawDialogue(npc);
		if (!Game1.dialogueUp)
		{
			_nativeSpeaker = null;
		}
	}

	public void OnMenuChanged(object? sender, MenuChangedEventArgs e)
	{
		if (_dayTransition)
		{
			ResetReplyState();
			return;
		}
		// 过场事件里的对话框不归我们管（节日除外）。
		if (!Context.IsWorldReady || ((Game1.eventUp || Game1.currentLocation?.currentEvent != null) && !Game1.isFestival()))
		{
			_dialogueSpeaker = null;
			return;
		}
		if (e.OldMenu is ReplyMenu replaced)
		{
			replaced.ReleaseKeyboard();
			// 被别的菜单顶掉或被直接关掉（不是显示反应，也不是它自己的取消）：当作关掉，否则当天和谁都接不上流程。
			if (e.NewMenu is not DialogueBox && replaced == _menu)
			{
				OnProcessingCancelled();
				OnCancelled();
			}
		}
		// 对话框被别的菜单顶掉：这场对话接不下去了，收掉 BusyTalk 与对话状态，别让之后任意一个对话框关闭时弹出旧村民的回复框。
		if (e.OldMenu is DialogueBox && e.NewMenu != null && e.NewMenu is not DialogueBox && e.NewMenu is not ReplyMenu && !_waitingForReply)
		{
			NPC? activeNpc = _replyingTo ?? _current ?? _dialogueSpeaker;
			string? activeName = activeNpc?.Name ?? _busyTalkNpc;
			bool wasNative = _nativeSpeaker != null && string.Equals(_nativeSpeaker, activeName, StringComparison.OrdinalIgnoreCase);
			if (activeNpc != null)
			{
				ClearConsumedDialogue(activeNpc);
			}
			_dialogueSpeaker = null;
			_nativeSpeaker = null;
			if (_replyingTo != null || _remainingTurns > 0)
			{
				OnCancelled();
			}
			else
			{
				ResetReplyState();
				_current = null;
				if (!wasNative && !string.IsNullOrWhiteSpace(activeName))
				{
					EndConversation(activeName);
				}
				EndBusyTalk();
			}
		}
		if (e.NewMenu is DialogueBox && e.OldMenu is not DialogueBox)
		{
			ScheduleFestivalReplacement(Game1.currentSpeaker);
			_dialogueSpeaker = Game1.currentSpeaker;
			if (_dialogueSpeaker != null && _aiNpcs.Contains(_dialogueSpeaker.Name) && _dialogueSpeaker.Name != _nativeSpeaker)
			{
				_current = _dialogueSpeaker;
			}
		}
		if (e.OldMenu is DialogueBox && e.NewMenu == null && _nativeSpeaker != null)
		{
			_nativeSpeaker = null;
			_dialogueSpeaker = null;
			_current = null;
			return;
		}
		if (e.OldMenu is DialogueBox && e.NewMenu == null && !_waitingForReply)
		{
			NPC? npc = _current ?? _dialogueSpeaker;
			_dialogueSpeaker = null;
			if (npc != null)
			{
				ClearConsumedDialogue(npc);
			}
			if (TryAskCounter(npc))
			{
				EndBusyTalk(npc?.Name);
				_current = null;
				return;
			}
			if (_remainingTurns > 0 && _replyingTo != null && _lastReaction != null)
			{
				string line = _lastReaction;
				string? emotion = _lastEmotion;
				IReadOnlyList<QuickReply> quick = _lastQuick;
				_lastReaction = null;
				_lastEmotion = null;
				_lastQuick = Array.Empty<QuickReply>();
				OpenReplyMenu(_replyingTo, line, emotion, multiTurn: true, quick);
				return;
			}
			if (Outings?.TryStartHere() == true)
			{
				EndBusyTalk(npc?.Name);
				_current = null;
				return;
			}
			if (npc == null)
			{
				EndBusyTalk();
				_current = null;
				return;
			}
			if (ShouldOpenReplyMenu(npc))
			{
				TodayDialogue? state = _engine.State(npc.Name);
				if (state == null)
				{
					EndConversation(npc.Name);
					_current = null;
					return;
				}
				bool resume = !string.IsNullOrWhiteSpace(state.HeldReply);
				if (resume)
				{
					_remainingTurns = state.HeldTurns;
				}
				if (!resume && TryAskOffer(npc))
				{
					EndBusyTalk(npc.Name);
					_current = null;
					return;
				}
				_replyingTo = npc;
				OpenReplyMenu(npc, resume ? state.HeldReply! : state.Line, resume ? state.HeldFace : null, resume, resume ? null : state.Quick);
			}
			else
			{
				EndConversation(npc.Name);
				_current = null;
			}
		}
		if (e.OldMenu is ReplyMenu && e.NewMenu == null && !_waitingForReply)
		{
			EndBusyTalk(_current?.Name);
			_current = null;
		}
	}

	private bool ShouldOpenReplyMenu(NPC npc)
	{
		if (_current == null || !_aiNpcs.Contains(npc.Name))
		{
			return false;
		}
		TodayDialogue? state = _engine.State(npc.Name);
		if (state == null || !state.Spent || state.SpokeToday)
		{
			return _engine.CanResume(npc.Name, GameState.IsSpouse(npc.Name));
		}
		return true;
	}

	private bool QuickRepliesShown(FestivalPack? festival) => _config().QuickRepliesOn && festival == null;

	private void OpenReplyMenu(NPC npc, string line, string? emotion, bool multiTurn, IReadOnlyList<QuickReply>? quick = null)
	{
		BeginBusyTalk(npc);
		_waitingForReply = true;
		_replyingTo = npc;
		FestivalPack? festival = Festivals?.Active;
		FestivalAction? invite = festival == null ? null : Festivals!.OfferFor(npc.Name);
		ProposalOptions proposals = festival == null ? Proposals?.Options(npc) ?? ProposalOptions.None : ProposalOptions.None;
		OutingOptions outings = festival == null ? Outings?.Options(npc, multiTurn) ?? OutingOptions.None : OutingOptions.None;
		bool errands = festival == null && ErrandsAvailable?.Invoke(npc.Name) == true;
		bool loans = festival == null && LoansAvailable?.Invoke(npc.Name) == true;
		ReplyMenu menu = new ReplyMenu(npc, _npcs.Names.Display(npc.Name), line, emotion, multiTurn, _relationships.EffectiveHearts(npc.Name), festival != null, invite?.Label, invite?.Tip, proposals, outings, errands, loans, nextIStart: _config().PlayerStartsTalk);
		menu.PortraitMotion = _config().PortraitMotionOn;
		if (QuickRepliesShown(festival) && quick is { Count: > 0 })
		{
			menu.SetQuickReplies(quick);
		}
		menu.Submitted += OnSubmitted;
		menu.OpenerRequested += () => RequestOpener(npc, menu);
		menu.NextIStartChanged += on =>
		{
			ModConfig c = _config();
			c.PlayerStartsTalk = on;
			SaveConfig?.Invoke(c);
		};
		menu.ErrandRequested += () =>
		{
			OnCancelled();
			OpenErrand?.Invoke(npc);
		};
		menu.LoanRequested += () =>
		{
			OnCancelled();
			OpenLoan?.Invoke(npc);
		};
		menu.Cancelled += OnCancelled;
		menu.Skipped += OnSkipped;
		menu.ProcessingCancelled += OnProcessingCancelled;
		_menu = menu;
		Game1.activeClickableMenu = menu;
	}

	private void OnSubmitted(string text, string? proposedAction, bool keepSecret)
	{
		NPC? npc = _replyingTo;
		ReplyMenu? menu = _menu;
		if (npc == null)
		{
			return;
		}
		_engine.State(npc.Name)?.PreservePendingSpouseResponse(menu?.DisplayedLine ?? _lastReaction, _remainingTurns, menu?.DisplayedEmotion ?? _lastEmotion);
		DialogueMaterial material = _materials.Build(npc, festival: Festivals?.Active);
		GameDate today = GameState.Today;
		DateTime started = DateTime.UtcNow;
		string? currentLine = menu?.DisplayedLine;
		CancellationTokenSource cts = _replyCts = new CancellationTokenSource();
		CancellationToken token = cts.Token;
		if (menu?.Inviting == true && material.Festival?.Action != null)
		{
			SubmitInvite(npc, menu, material, text, currentLine, today, started, token);
			return;
		}
		if (menu?.Proposal is ProposalKind kind && material.Festival == null && Proposals != null)
		{
			SubmitProposal(npc, menu, material, kind, text, keepSecret, currentLine, today, started, token);
			return;
		}
		if (menu?.Outing is OutingKind outing && material.Festival == null && Outings != null)
		{
			SubmitOuting(npc, menu, material, outing, text, keepSecret, currentLine, today, started, token);
			return;
		}
		Task.Run(async () =>
		{
			try
			{
				ReplyResult? result = await _engine.ReplyAsync(material, text, today, currentLine, proposedAction, token).ConfigureAwait(false);
				MainThread.Run(() =>
				{
					if (token.IsCancellationRequested)
					{
						return;
					}
					if (result != null)
					{
						ApplyReply(npc, menu, material, text, keepSecret, result, proposedAction);
					}
					else
					{
						_log.Warn($"{npc.Name} 没有给出反应。");
						HandleFailedReply(npc, menu, started);
					}
				});
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				_log.Debug($"玩家不等 {npc.Name} 的回应了。");
			}
			catch (Exception ex)
			{
				if (!token.IsCancellationRequested)
				{
					_log.Error($"处理对 {npc.Name} 的回复时出错：{ex.Message}");
					MainThread.Run(() => HandleFailedReply(npc, menu, started));
				}
			}
		});
	}

	private void ApplyReply(NPC npc, ReplyMenu? menu, DialogueMaterial material, string text, bool keepSecret, ReplyResult result, string? proposedAction)
	{
		NpcReaction reaction = result.Reaction;
		if (material.Festival == null && reaction.Proposal != null && ReviewProposal != null)
		{
			try
			{
				ReviewProposal(npc, reaction, material.Hearts);
			}
			catch (Exception ex)
			{
				_log.Warn($"{npc.Name} 的提议没审成：{ex.Message}");
				reaction.Proposal = null;
			}
			result = result with { DisplayText = ReactionText.ForDisplay(reaction) };
		}
		GameDate today = GameState.Today;
		string opening = _engine.State(npc.Name)?.Line ?? "";
		_engine.CommitReply(material, text, result, today, material.ReplyHistoryNote);
		_aiNpcs.Remove(npc.Name);
		_relationships.React(npc, reaction.Emotion, reaction.FriendshipPoints);
		// 回复框上面那句是村民刚说过的：新回复里原样重复它的句子去掉。
		string alreadySaid = menu?.DisplayedLine ?? "";
		string shown = TextTools.CollapseRepeats(result.DisplayText, alreadySaid);
		string history = TextTools.CollapseRepeats(ReactionText.ForHistory(reaction), alreadySaid);
		if (reaction.ActionResponse != null)
		{
			_log.Debug($"{npc.Name} 对提议的答复（{(reaction.ActionResponse.Accepted ? "答应" : "拒绝")}）：{ReactionText.ActionLogReason(reaction.ActionResponse)}");
			string accepted = ReactionText.AcceptedEvent(reaction.ActionResponse);
			if (accepted.Length > 0)
			{
				Game1.chatBox?.addMessage(accepted, new Color(255, 215, 0));
			}
		}
		menu?.ReleaseKeyboard();
		ShowReaction(npc, shown, reaction.Emotion);
		int points = _relationships.ClampInteraction(reaction.FriendshipPoints);
		_relationships.Add(npc.Name, points);
		if (!Context.IsMainPlayer && material.Festival == null)
		{
			SubmitDialogueStateProposal(npc, text, history, keepSecret, reaction, points, today);
		}
		try
		{
			Exchange exchange = new Exchange(npc, text, string.IsNullOrWhiteSpace(history) ? reaction.Reaction : history, keepSecret, reaction, result.CurrentLine, opening, proposedAction, material.Hearts);
			if (material.Festival != null)
			{
				Festivals?.MarkTalked(npc.Name);
				FestivalTalked?.Invoke(material.Festival.Name, exchange);
			}
			else
			{
				RaiseTalked(exchange);
			}
		}
		catch (Exception ex)
		{
			_log.Warn($"聊天之后的处理出错（{npc.Name}）：{ex.Message}");
		}
		_lastQuick = reaction.QuickReplies;
		ContinueOrFinish(npc, menu, history, reaction.Emotion);
		if (_config().Verbose)
		{
			_log.Debug($"[回复] {npc.Name} 原始得分 {reaction.FriendshipPoints}，计入 {points}，情绪 {reaction.Emotion}，还能聊 {_remainingTurns} 轮");
		}
	}

	/// <summary>一个订阅者出错不影响后面的。</summary>
	private void RaiseTalked(Exchange exchange)
	{
		foreach (Action<Exchange> handler in Talked?.GetInvocationList().Cast<Action<Exchange>>() ?? Enumerable.Empty<Action<Exchange>>())
		{
			try
			{
				handler(exchange);
			}
			catch (Exception ex)
			{
				_log.Warn($"聊天之后的处理出错（{exchange.Npc.Name}）：{ex.Message}");
			}
		}
	}

	private void ShowReaction(NPC npc, string text, string emotion)
	{
		if (_dayTransition || Game1.newDay || InPlainEvent)
		{
			return;
		}
		GameDialogue d = new GameDialogue(npc, null, WithEmotion(npc, text, emotion));
		d.overridePortrait = PortraitOverrides.For(npc.Name, emotion);
		npc.CurrentDialogue.Push(d);
		_pending[npc.Name] = d;
		Draw(npc);
	}

	/// <summary>第一次回复后剩余轮数 = 每场轮数 − 1，之后每轮减 1；到 0 结束这场对话。</summary>
	private void ContinueOrFinish(NPC npc, ReplyMenu? menu, string reactionText, string? emotion)
	{
		_engine.State(npc.Name)?.ClearPendingResponse();
		_remainingTurns = _remainingTurns <= 0 ? _config().RepliesPerTalk - 1 : _remainingTurns - 1;
		if (_remainingTurns > 0)
		{
			_lastReaction = string.IsNullOrWhiteSpace(reactionText) ? null : reactionText;
			_lastEmotion = emotion;
			CloseIfActive(menu);
			_waitingForReply = false;
			_replyingTo = npc;
			_menu = null;
		}
		else
		{
			// 对话结束的通知等最后这句反应的对话框关掉时发（见 OnMenuChanged）。
			_engine.CompleteDaily(npc.Name, GameState.Today);
			ResetReplyState();
			CloseIfActive(menu);
		}
	}

	private void HandleFailedReply(NPC npc, ReplyMenu? menu, DateTime started)
	{
		string reason = FailureReason(started);
		ShowNotices();
		if (menu != null && Game1.activeClickableMenu == menu && _replyingTo == npc && !_dayTransition)
		{
			menu.ShowFailure(reason);
			return;
		}
		ResetReplyState();
		CloseIfActive(menu);
		EndConversation(npc.Name);
		_current = null;
	}

	private void OnCancelled()
	{
		NPC? npc = _replyingTo;
		ReplyMenu? menu = _menu;
		TodayDialogue? state = npc == null ? null : _engine.State(npc.Name);
		state?.PreservePendingSpouseResponse(menu?.DisplayedLine ?? _lastReaction, _remainingTurns, menu?.DisplayedEmotion ?? _lastEmotion);
		ResetReplyState();
		if (npc != null)
		{
			_log.Debug($"关掉了和 {npc.Name} 的回复框" + (state?.HeldTurns > 0 ? "（配偶的这场留着下次接着聊）。" : "。"));
			EndConversation(npc.Name);
		}
		else
		{
			EndBusyTalk();
		}
		_current = null;
	}

	private void OnProcessingCancelled()
	{
		CancellationTokenSource? cts = _replyCts;
		_replyCts = null;
		cts?.Cancel();
	}

	/// <summary>不回了：这场对话算聊过并结束，加 SkipFriendshipPoints 好感，记一条"跳过"。</summary>
	private void OnSkipped()
	{
		NPC? npc = _replyingTo;
		ResetReplyState();
		if (npc != null)
		{
			_aiNpcs.Remove(npc.Name);
			GameDate today = GameState.Today;
			FestivalPack? festival = Festivals?.Active;
			Festivals?.MarkTalked(npc.Name);
			ConversationEntry? skipped = _engine.CommitSkip(npc.Name, Game1.player.Name, today, festival);
			int points = _config().WalkAwayPoints;
			_relationships.Add(npc.Name, points);
			_log.Debug($"没有回 {npc.Name} 的话，好感 +{points}。");
			try
			{
				if (festival != null)
				{
					FestivalSkipped?.Invoke(festival.Name, npc.Name);
				}
				else if (skipped != null)
				{
					Skipped?.Invoke(npc.Name, skipped.Opener);
				}
			}
			catch (Exception ex)
			{
				_log.Warn($"不回话之后的处理出错（{npc.Name}）：{ex.Message}");
			}
			EndConversation(npc.Name);
		}
		else
		{
			EndBusyTalk();
		}
		_current = null;
	}

	private void ResetReplyState()
	{
		_waitingForReply = false;
		_replyingTo = null;
		_menu = null;
		_remainingTurns = 0;
		_lastReaction = null;
		_lastEmotion = null;
		_lastQuick = Array.Empty<QuickReply>();
	}

	private void EndConversation(string npcName)
	{
		EndBusyTalk(npcName);
		try
		{
			ConversationEnded?.Invoke(npcName);
		}
		catch (Exception ex)
		{
			_log.Warn($"对话结束后的处理出错（{npcName}）：{ex.Message}");
		}
	}

	// ---------------- 每帧、按键、换天 ----------------

	public void OnUpdateTicked(object? sender, UpdateTickedEventArgs e)
	{
		MainThread.Drain();
		if (_current != null)
		{
			_lastTalkTick[_current.Name] = Game1.ticks;
		}
		else if (Game1.dialogueUp && Game1.currentSpeaker != null)
		{
			_lastTalkTick[Game1.currentSpeaker.Name] = Game1.ticks;
		}
		ModConfig config = _config();
		if (config.PauseClockWhileWriting && Context.IsWorldReady && !Context.IsMultiplayer && GenerationStatus.IsActive)
		{
			Game1.gameTimeInterval = 0;
		}
		if (e.IsMultipleOf(30))
		{
			ShowNotices();
		}
		GuardEmptyDialogue();
	}

	/// <summary>
	/// 对话框状态还开着、菜单却没了、村民的话也空了（别的 mod 动过时可能出现）：游戏绘制时会一直报错，这里收掉。
	/// 不给绘制方法打补丁，所以最多有一帧报错。
	/// </summary>
	private void GuardEmptyDialogue()
	{
		if (!Game1.dialogueUp || Game1.activeClickableMenu is DialogueBox || Game1.currentSpeaker is not { } speaker || speaker.CurrentDialogue.Count > 0)
		{
			return;
		}
		_log.Warn($"{speaker.Name} 的对话框状态还开着，但已经没有话可显示，收掉。");
		Game1.dialogueUp = false;
		Game1.currentSpeaker = null;
		_aiNpcs.Remove(speaker.Name);
		_pending.Remove(speaker.Name);
		EndBusyTalk(speaker.Name);
		if (string.Equals(_current?.Name, speaker.Name, StringComparison.OrdinalIgnoreCase))
		{
			_current = null;
		}
	}

	public void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (GenerationStatus.IsActive && (e.Button == SButton.Escape || e.Button == SButton.ControllerB) && GenerationStatus.Cancel())
		{
			_helper.Input.Suppress(e.Button);
			_log.Debug("玩家取消了正在生成的开场白。");
		}
	}

	/// <summary>睡觉换天前：关掉回复框和我们打开的对话框，清掉当天状态。</summary>
	public void BeginDayTransition()
	{
		_dayTransition = true;
		try
		{
			if (Game1.activeClickableMenu is ReplyMenu menu)
			{
				menu.CloseMenu();
			}
			NPC? speaker = Game1.currentSpeaker;
			if (Game1.dialogueUp && ((speaker != null && _aiNpcs.Contains(speaker.Name)) || (_current != null && _aiNpcs.Contains(_current.Name))))
			{
				Game1.dialogueUp = false;
				if (Game1.activeClickableMenu is DialogueBox)
				{
					try
					{
						Game1.exitActiveMenu();
					}
					catch
					{
						Game1.activeClickableMenu = null;
					}
				}
				Game1.currentSpeaker = null;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("换天前收拾对话界面时出错：" + ex.Message);
		}
		ResetDaily();
	}

	public void EndDayTransition() => _dayTransition = false;

	public void ResetDaily()
	{
		EndBusyTalk();
		_epoch++;
		GenerationStatus.Abort();
		OnProcessingCancelled();
		_aiNpcs.Clear();
		_pending.Clear();
		_current = null;
		_counter = null;
		_generating = false;
		_executingVanilla = false;
		ResetReplyState();
		GenerationStatus.Reset();
		MainThread.Clear();
	}

	/// <summary>把 AI 的状态提示（网关离线等）显示到聊天框。</summary>
	public void ShowNotices()
	{
		foreach (AiNotice n in _ai.TakeNotices())
		{
			Color color = n.Tone == NoticeTone.Error ? Color.Red : n.Tone == NoticeTone.Warning ? new Color(255, 165, 0) : new Color(255, 215, 0);
			string text = n.TextKey switch
			{
				"status.gatewayOffline" => Tr.Get("status.gatewayOffline", "连不上 AI 网关，暂时改说游戏原来的台词。"),
				_ => n.TextKey
			};
			Chat(text, color);
		}
	}

	/// <summary>这次请求之后记下的失败才算数，否则是别的原因（比如回复解析不出来），用通用说法。</summary>
	private string FailureReason(DateTime since) => _ai.LastFailureUtc >= since ? FailureText.Describe(_ai.LastFailure, _ai.LastFailureMessage) : FailureText.Describe(FailureKind.Other, null);

	private static void Chat(string text, Color color)
	{
		if (Game1.chatBox != null)
		{
			Game1.chatBox.addMessage(text, color);
		}
		else
		{
			Game1.addHUDMessage(new HUDMessage(text, 3));
		}
	}

	// ---------------- 小工具 ----------------

	private bool TryOpenShop(string npcName)
	{
		if (!ShopOwners.Contains(npcName))
		{
			return false;
		}
		try
		{
			Dictionary<string, ShopData> shops = Game1.content.Load<Dictionary<string, ShopData>>("Data/Shops");
			string? id = shops.Where(kv => kv.Value?.Owners != null)
				.SelectMany(kv => kv.Value.Owners.Where(o => o != null && o.Type == ShopOwnerType.NamedNpc && string.Equals(o.Name, npcName, StringComparison.OrdinalIgnoreCase)).Select(_ => kv.Key))
				.FirstOrDefault();
			return !string.IsNullOrWhiteSpace(id) && Utility.TryOpenShopMenu(id, npcName);
		}
		catch (Exception ex)
		{
			_log.Debug($"给 {npcName} 开店失败：{ex.Message}");
			return false;
		}
	}

	private static bool HasContinuedDialogue(NPC npc) => npc.CurrentDialogue.Count > 0 && (npc.CurrentDialogue.Peek()?.isCurrentStringContinuedOnNextScreen ?? false);

	private bool HasPendingAiDialogue(NPC npc)
	{
		if (!_pending.TryGetValue(npc.Name, out GameDialogue? d))
		{
			return false;
		}
		if (npc.CurrentDialogue.Count > 0 && npc.CurrentDialogue.Contains(d))
		{
			return true;
		}
		_pending.Remove(npc.Name);
		return false;
	}

	/// <summary>对话框关掉后，把我们塞进去、已经看完的那句从村民的对话栈里清掉。</summary>
	private void ClearConsumedDialogue(NPC npc)
	{
		if (!_pending.TryGetValue(npc.Name, out GameDialogue? d))
		{
			return;
		}
		_pending.Remove(npc.Name);
		if (npc.CurrentDialogue.Count > 0 && npc.CurrentDialogue.Contains(d))
		{
			npc.CurrentDialogue.Clear();
		}
	}

	private void ClearHeadBubble(NPC npc)
	{
		try
		{
			_helper.Reflection.GetField<string?>(npc, "textAboveHead", required: false)?.SetValue(null);
			_helper.Reflection.GetField<int>(npc, "textAboveHeadTimer", required: false)?.SetValue(0);
			_helper.Reflection.GetField<int>(npc, "textAboveHeadPreTimer", required: false)?.SetValue(0);
		}
		catch (Exception ex)
		{
			_log.Trace($"清 {npc.Name} 头顶气泡失败：{ex.Message}");
		}
	}

	private static void CloseIfActive(ReplyMenu? menu)
	{
		if (menu != null && Game1.activeClickableMenu == menu)
		{
			menu.CloseMenu();
		}
	}

	/// <summary>反应带立绘表情（生气时的退路见 <see cref="Emotion.PortraitCommandFor"/>）。</summary>
	private static string WithEmotion(NPC npc, string text, string emotion)
	{
		int tiles = 0;
		try
		{
			if (npc.Portrait is { IsDisposed: false } p && p.Width > 0 && p.Height > 0)
			{
				int tileSize = p.Width < 128 ? Math.Max(1, Math.Min(p.Width, p.Height)) : Math.Max(64, p.Width / 2);
				tileSize = Math.Max(1, Math.Min(tileSize, Math.Min(p.Width, p.Height)));
				int cols = Math.Max(1, p.Width / tileSize);
				int rows = Math.Max(1, p.Height / tileSize);
				tiles = cols * rows;
			}
		}
		catch
		{
		}
		return GameDialogueText.ForDisplay(text, Game1.player?.Name ?? "") + Emotion.PortraitCommandFor(npc.Name, emotion, tiles);
	}
}
