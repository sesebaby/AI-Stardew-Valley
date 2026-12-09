using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Awareness;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Favors;
using AISV.Core.Festivals;
using AISV.Core.Outings;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Scenes;
using AISV.Core.World;

namespace AISV.Core.Dialogue;

public sealed record OpeningResult(string Dialogue, OpeningKind Kind, OpeningTopic Topic);

public sealed record ReplyResult(NpcReaction Reaction, string CurrentLine, string DisplayText);

/// <summary>
/// 日常对话：生成开场白、评估玩家的回复、记住今天每位村民聊到哪了。
/// 生成和评估在后台线程跑；改记录（<see cref="CommitReply"/> 等）在主线程调。
/// </summary>
public sealed partial class DialogueEngine
{
	public const string OpeningRequest = "dialogue_generation";

	public const string FirstMeetingRequest = "dialogue_minimal";

	public const string HeartEventRequest = "heart_event_followup";

	public const string ReactionTemplate = "seen_and_heard";

	public const string ReplyRequest = "evaluate_response";

	public const string ItemRequestPlanRequest = "item_request_plan";

	public const string ItemRequestLinesRequest = "item_request_lines";

	public const string ProposalRequest = "relationship_proposal";

	public const string OutingRequest = "invite_out_proposal";

	public const string OutingLinesRequest = "invite_out_scene_lines";

	public const string OverheardRequest = "scene_overheard_exchange";

	public const int OpeningTokens = 3072;

	public const int ReplyTokens = 4096;

	public const double Temperature = 0.9;

	private readonly Func<ModConfig> _config;

	private readonly IAiSender _ai;

	private readonly PromptTemplates _templates;

	private readonly ConversationLog _log;

	private readonly RecentLines _recent;

	private readonly ILog _diag;

	private readonly Func<string> _language;

	private readonly OpeningTopicPicker _picker;

	private readonly object _sync = new object();

	private readonly Dictionary<string, TodayDialogue> _daily = new Dictionary<string, TodayDialogue>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, TodayDialogue> _festival = new Dictionary<string, TodayDialogue>(StringComparer.OrdinalIgnoreCase);

	private Dictionary<string, TodayDialogue> _today;

	private readonly HashSet<string> _generating = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	public DialogueEngine(Func<ModConfig> config, IAiSender ai, PromptTemplates templates, ConversationLog log, RecentLines recent, ILog diag, Func<string> language, OpeningTopicPicker? picker = null)
	{
		_config = config;
		_ai = ai;
		_templates = templates;
		_log = log;
		_recent = recent;
		_diag = diag;
		_language = language;
		_picker = picker ?? new OpeningTopicPicker();
		_today = _daily;
	}

	/// <summary>故事弧结局后要说的台词（第 5 期接入）：有就直接用它当今天的开场白。</summary>
	public Func<string, string?>? PostResolutionLine { get; set; }

	/// <summary>只看一眼（不消耗）这位村民有没有故事收尾的话要说。</summary>
	public Func<string, bool>? HasPostResolutionLine { get; set; }

	/// <summary>村民心里搁着看到的事（找上门、取笑之类），玩家先开口时也让 TA 先说。</summary>
	public Func<string, bool>? HasFeelingToShare { get; set; }

	/// <summary>
	/// 玩家先开口模式下，这位村民今天是不是还得自己先说：故事收尾、心里搁着的事、初次见面、新看过的心事件后续。
	/// 这几样只有开场白里才说得出来，跳过就会悄悄丢掉。
	/// </summary>
	public bool MustSpeakFirst(DialogueMaterial m)
	{
		string npc = m.NpcName;
		if (HasPostResolutionLine?.Invoke(npc) == true || HasFeelingToShare?.Invoke(npc) == true)
		{
			return true;
		}
		if (_log.Recent(npc, 1).Count == 0 && m.Hearts <= 2)
		{
			return true;
		}
		List<int> seenNow = WorldFacts.SeenHeartEvents(npc, m.EventsSeen, m.IsReplacedHeartEvent).Select(e => e.EventId).ToList();
		IReadOnlyList<int> seenBefore = _log.HeartEventsSeen(npc);
		return m.Hearts >= 4 && seenNow.Any(id => !seenBefore.Contains(id));
	}

	/// <summary>
	/// 玩家先开口：建一个空开场白的今天状态（已"说过"开场），这样回复、跳过、每天场数照常算。
	/// 配偶上一场已经记过数、还能再聊时先清掉旧的状态。
	/// </summary>
	public void BeginPlayerFirst(string npc, bool isSpouse, GameDate today)
	{
		lock (_sync)
		{
			if (_today.TryGetValue(npc, out TodayDialogue? state))
			{
				if (!state.SpokeToday && string.IsNullOrEmpty(state.Line))
				{
					return;
				}
				if (state.SpokeToday && (!isSpouse || !state.Logged || _log.CompletedSpouseConversations(npc, today) >= MaxSpouseConversations))
				{
					return;
				}
				_log.ClearCachedDialogue(npc);
			}
			_today[npc] = new TodayDialogue { Npc = npc, Line = "", Spent = true, WithSpouse = isSpouse };
		}
	}

	/// <summary>物品请求：能不能托、方案选项、定下来、开口后登记。</summary>
	public IItemRequestDesk? ItemRequests { get; set; }

	public IOutingDesk? Outings { get; set; }

	public bool IsGenerating
	{
		get
		{
			lock (_sync)
			{
				return _generating.Count > 0;
			}
		}
	}

	public bool IsGeneratingFor(string npc)
	{
		lock (_sync)
		{
			return _generating.Contains(npc);
		}
	}

	public TodayDialogue? State(string npc)
	{
		lock (_sync)
		{
			return _today.TryGetValue(npc, out TodayDialogue? s) ? s : null;
		}
	}

	public void StartNewDay()
	{
		lock (_sync)
		{
			_daily.Clear();
			_festival.Clear();
			_today = _daily;
		}
	}

	/// <summary>回标题：当天状态和防重复记忆都丢掉，没保存的对话不能带进下次读档。</summary>
	public void Reset()
	{
		StartNewDay();
		_recent.Clear();
	}

	/// <summary>节日上的对话单独算：进节日换一套状态，出来接着用当天的日常状态。</summary>
	public void EnterFestival()
	{
		lock (_sync)
		{
			_festival.Clear();
			_today = _festival;
		}
	}

	public void LeaveFestival()
	{
		lock (_sync)
		{
			_festival.Clear();
			_today = _daily;
		}
	}

	private int MaxSpouseConversations => Math.Clamp(_config().SpouseTalksDaily, 1, 10);

	/// <summary>今天还能不能开始一场新的日常对话：没聊过可以；聊过的只有配偶在场数内可以再来。</summary>
	public bool CanStartDaily(string npc, bool isSpouse, GameDate today)
	{
		TodayDialogue? s = State(npc);
		if (s == null || !s.SpokeToday)
		{
			return true;
		}
		return isSpouse && s.Logged && _log.CompletedSpouseConversations(npc, today) < MaxSpouseConversations;
	}

	/// <summary>今天和这位村民的对话已经有状态（聊完了、或有生成好的开场白）。</summary>
	public bool HasDailyState(string npc, bool isSpouse, GameDate today)
	{
		TodayDialogue? s = State(npc);
		if (s == null)
		{
			return false;
		}
		if (s.SpokeToday)
		{
			return !CanStartDaily(npc, isSpouse, today);
		}
		return s.Spent || !string.IsNullOrEmpty(s.Line);
	}

	/// <summary>配偶对话中途被关掉、还有剩余轮数：可以接着聊。</summary>
	public bool CanResume(string npc, bool isSpouse)
	{
		TodayDialogue? s = State(npc);
		return isSpouse && s != null && s.WithSpouse && s.SpokeToday && !s.Logged && !string.IsNullOrWhiteSpace(s.HeldReply) && s.HeldTurns > 0;
	}

	/// <summary>生成好但没显示出来（玩家走开了）的开场白：丢掉，下次重新生成。</summary>
	public bool DiscardUnshownOpening(string npc, string dialogue)
	{
		if (string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(dialogue))
		{
			return false;
		}
		lock (_sync)
		{
			if (!_today.TryGetValue(npc, out TodayDialogue? s) || s.SpokeToday || !string.Equals(s.Line?.Trim(), dialogue.Trim(), StringComparison.Ordinal))
			{
				return false;
			}
			_today.Remove(npc);
		}
		_log.ClearCachedDialogue(npc);
		return true;
	}

	public void Invalidate(string npc)
	{
		lock (_sync)
		{
			_today.Remove(npc);
		}
		_log.ClearCachedDialogue(npc);
	}

	/// <summary>
	/// 今天的开场白。已经生成过的直接给；今天聊完了（配偶没到场数上限除外）返回 null；同一位村民同时只生成一个。
	/// 顺序：故事弧后续台词 → 新心事件后续（≥4 心）→ 初次见面（没有记录且 ≤2 心）→ 按方向生成。
	/// </summary>
	public async Task<OpeningResult?> OpeningAsync(DialogueMaterial m, GameDate today, CancellationToken ct = default)
	{
		if (ct.IsCancellationRequested)
		{
			return null;
		}
		string npc = m.NpcName;
		bool hasFocus = !string.IsNullOrWhiteSpace(m.OpeningFocus);
		lock (_sync)
		{
			if (_generating.Contains(npc))
			{
				_diag.Debug($"{npc} 的开场白正在生成，这次不重复发。");
				return null;
			}
			if (_today.TryGetValue(npc, out TodayDialogue? state))
			{
				if (state.SpokeToday)
				{
					if (!m.IsSpouse || !state.Logged || _log.CompletedSpouseConversations(npc, today) >= MaxSpouseConversations)
					{
						return null;
					}
					_today.Remove(npc);
					_log.ClearCachedDialogue(npc);
					state = null;
				}
				if (state != null && !string.IsNullOrEmpty(state.Line))
				{
					state.Spent = true;
					return new OpeningResult(state.Line, OpeningKind.Cached, OpeningTopic.General);
				}
			}
			string? post = hasFocus ? null : PostResolutionLine?.Invoke(npc);
			if (!string.IsNullOrEmpty(post))
			{
				_today[npc] = new TodayDialogue { Npc = npc, Line = post, Spent = true, WithSpouse = m.IsSpouse };
				return new OpeningResult(post, OpeningKind.PostResolution, OpeningTopic.General);
			}
			_generating.Add(npc);
		}
		try
		{
			(string? text, OpeningKind kind, OpeningTopic topic, ItemRequestCandidate? request, string line1, string line2, OutingDecision? offer, string handover, IReadOnlyList<QuickReply>? quick) = await GenerateOpeningAsync(m, today, hasFocus, ct).ConfigureAwait(false);
			if (ct.IsCancellationRequested)
			{
				_diag.Debug($"{npc} 的开场白回来晚了（超时或被取消），丢掉。");
				return null;
			}
			if (string.IsNullOrWhiteSpace(text))
			{
				_diag.Warn($"{npc} 的开场白是空的。");
				return null;
			}
			text = Tidy(text);
			_recent.RecordOpening(npc, text);
			lock (_sync)
			{
				_today[npc] = new TodayDialogue { Npc = npc, Line = text, GameLineHint = m.VanillaLine, Spent = true, WithSpouse = m.IsSpouse, OpenOffer = offer, Quick = quick ?? Array.Empty<QuickReply>() };
			}
			_log.SetCachedDialogue(npc, text);
			if (request != null)
			{
				ItemRequests?.Activate(request, text, line1, line2, handover);
			}
			_diag.Debug($"{npc} 的开场白（{kind}/{topic}）：{text}");
			return new OpeningResult(text, kind, topic);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_diag.Error($"生成 {npc} 的开场白时出错：{ex.Message}");
			return null;
		}
		finally
		{
			lock (_sync)
			{
				_generating.Remove(npc);
			}
		}
	}

	private sealed record Generated(string? Text, OpeningKind Kind, OpeningTopic Topic, ItemRequestCandidate? Request = null, string Line1 = "", string Line2 = "", OutingDecision? Offer = null, string Handover = "", IReadOnlyList<QuickReply>? Quick = null);

	private async Task<Generated> GenerateOpeningAsync(DialogueMaterial m, GameDate today, bool hasFocus, CancellationToken ct)
	{
		string npc = m.NpcName;
		ModConfig config = _config();
		if (_templates.Raw("dialogue_opening") == null || _templates.Raw("dialogue_first_meeting") == null || _templates.Raw(HeartEventRequest) == null)
		{
			_diag.Error("缺少对话提示词模板，这次不发请求。");
			return new Generated(null, OpeningKind.Regular, OpeningTopic.General);
		}
		IReadOnlyList<ConversationEntry> history = _log.Recent(npc, 10);
		int todayNumber = _log.Recent(npc, 20).Count(e => e.IsOn(today) && string.Equals(e.ContextOrDaily, "daily", StringComparison.OrdinalIgnoreCase)) + 1;
		string historyText = HistoryText(npc, history, today, m.PlayerName);
		string canon = DialoguePrompts.CanonOpening(m.VanillaLine, config.FeedGameLineToAi);
		string focus = hasFocus ? m.OpeningFocus.Trim() : "";
		string personality = PersonaPrompt.PersonalityBlock(npc, m.Personality);
		string usage = PersonaPrompt.UsageRules(npc, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse));
		string replyChars = _ai.ReplyChars.ToString();

		// 新看过的心事件（和上次聊天时比），够 4 心就先聊它。
		List<int> seenNow = WorldFacts.SeenHeartEvents(npc, m.EventsSeen, m.IsReplacedHeartEvent).Select(e => e.EventId).ToList();
		IReadOnlyList<int> seenBefore = _log.HeartEventsSeen(npc);
		List<int> fresh = seenNow.Where(id => !seenBefore.Contains(id)).ToList();
		if (!hasFocus && fresh.Count > 0 && m.Hearts >= 4)
		{
			string context = DialoguePrompts.HeartEventContext(npc, fresh, seenNow.ToHashSet(), m.IsReplacedHeartEvent);
			_diag.Info($"{npc} 有 {fresh.Count} 个新的心事件：{context.Split('\n')[0]}");
			string system = _templates.Fill(HeartEventRequest, new Dictionary<string, string?>
			{
				["VILLAGER"] = m.PromptName,
				["NATURE"] = personality,
				["FARMER_NAME"] = m.PlayerName,
				["HEART_COUNT"] = m.Hearts.ToString(),
				["SEASON_NOW"] = HistoryFormatter.SeasonName(m.Season),
				["DAY_NUM"] = m.Day.ToString(),
				["YEAR_NUM"] = m.Year.ToString(),
				["HEART_SCENE"] = context,
				["LOG_TEXT"] = historyText,
				["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.ModContext, m.LocationContext, m.CanonicalLore, m.SocialDrama, m.VillageState, m.TodayInteractions, canon, focus),
				["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
				["PLAY_THE_ROLE"] = usage,
				["MOOD_NOW"] = m.Mood,
				["HOW_THEY_FEEL"] = m.EmotionalProfile,
				["SPEAK_IN"] = _language(),
				["LINE_LIMIT"] = replyChars,
				["QUICK_BLOCK"] = DialoguePrompts.QuickOpening(_config().QuickRepliesOn, m.PlayerName, _language())
			});
			AiResult r = await _ai.SendAsync(new ChatRequest(HeartEventRequest, system, DialoguePrompts.HeartEventUserTurn(m.PromptName), OpeningTokens, Temperature), ct).ConfigureAwait(false);
			_log.SetHeartEventsSeen(npc, seenNow);
			(string? said, IReadOnlyList<QuickReply> offered) = r.Ok ? QuickReplies.SplitOpening(r.Text) : (null, Array.Empty<QuickReply>());
			return new Generated(said, OpeningKind.HeartEventFollowup, OpeningTopic.General, Quick: offered);
		}

		// 配偶有时会先开口约农夫出去：邀请的话就是开场白。
		if (!hasFocus && Outings?.SpouseOffer(m) is OutingOffer o)
		{
			OutingDecision? offer = await OutingAsync(m, o.Context, "", null, today, ct).ConfigureAwait(false);
			if (offer is { Agrees: true, Instead: null } && string.Equals(offer.OutingId, o.Plan.Id, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(offer.Says))
			{
				offer.Tone = o.Plan.Type;
				_diag.Info($"{npc} 主动约农夫去 {o.Plan.Id}。");
				return new Generated(offer.Says, OpeningKind.Regular, OpeningTopic.General, Offer: offer);
			}
			_diag.Debug($"{npc} 这次没有主动邀约，照常开场。");
		}

		string worldBase = DialoguePrompts.Join(m.WorldContext, m.ModContext, m.LocationContext, m.Events, m.Milestones, m.NpcInteractions, m.Promises, m.Favors, m.ItemRequest, m.Arc, m.SocialDrama, m.VillageState, m.TodayInteractions);
		string world = DialoguePrompts.Join(worldBase, canon, focus);
		string backstory = m.PlayerProfile;
		// 第一次聊天不带八卦。
		string memory = _log.Count(npc) == 0 ? "" : m.GossipMemory;
		string gossip = DialoguePrompts.Paragraphs(DialoguePrompts.Gossip(npc, memory), m.Awareness);

		if (history.Count == 0 && m.Hearts <= 2)
		{
			string system = _templates.Fill("dialogue_first_meeting", new Dictionary<string, string?>
			{
				["VILLAGER"] = m.PromptName,
				["NATURE"] = personality,
				["FARMER_NAME"] = m.PlayerName,
				["ACQUAINTANCE"] = DialoguePrompts.FirstMeetingAcquaintance(m.PlayerName, m.Hearts, m.Year),
				["SEASON_NOW"] = HistoryFormatter.SeasonName(m.Season),
				["DAY_NUM"] = m.Day.ToString(),
				["WORLD_BRIEF"] = world,
				["TOWN_FACTS"] = m.CanonicalLore,
				["PAST_LIFE"] = backstory,
				["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
				["PLAY_THE_ROLE"] = usage,
				["DONT_REPEAT"] = _recent.OpeningBlock(npc),
				["LINE_LIMIT"] = replyChars,
				["SPEAK_IN"] = _language(),
				["QUICK_BLOCK"] = DialoguePrompts.QuickOpening(_config().QuickRepliesOn, m.PlayerName, _language())
			});
			AiResult r = await _ai.SendAsync(new ChatRequest(FirstMeetingRequest, system, DialoguePrompts.FirstMeetingUserTurn(m.PromptName), OpeningTokens, Temperature), ct).ConfigureAwait(false);
			(string? said, IReadOnlyList<QuickReply> offered) = r.Ok ? QuickReplies.SplitOpening(r.Text) : (null, Array.Empty<QuickReply>());
			return new Generated(said, OpeningKind.FirstMeeting, OpeningTopic.General, Quick: offered);
		}

		bool child = m.IsChildCoded || ChildSafety.IsChildCoded(npc, null, m.Personality);
		bool canAsk = !hasFocus && todayNumber <= 1 && ItemRequests?.CanAsk(npc, m.Hearts, m.IsAdultRomanticPartner, child) == true;
		OpeningTopic topic = hasFocus ? OpeningTopic.General : _picker.Pick(new OpeningTopicInput
		{
			Location = m.Location,
			LowMood = m.LowMood,
			HighMood = m.HighMood,
			HasGossip = !string.IsNullOrWhiteSpace(memory) || !string.IsNullOrWhiteSpace(m.SocialDrama) || !string.IsNullOrWhiteSpace(m.NpcInteractions),
			HasGift = !string.IsNullOrWhiteSpace(m.Gift),
			HasStory = !string.IsNullOrWhiteSpace(m.Events) || !string.IsNullOrWhiteSpace(m.Milestones) || !string.IsNullOrWhiteSpace(m.Arc) || !string.IsNullOrWhiteSpace(m.CanonicalLore) || seenNow.Count > 0 && m.Hearts >= 4,
			IsAdultRomanticPartner = m.IsAdultRomanticPartner,
			IsOpeningLine = todayNumber <= 1,
			CanRequestItem = canAsk,
			ItemRequestChancePercent = config.WishOddsPercent,
			RecentHistory = history,
			HasOutfitHook = !string.IsNullOrWhiteSpace(m.OutfitContext) && (m.OutfitContext.Contains("；亮点：", StringComparison.Ordinal) || m.OutfitContext.Contains("约会穿搭", StringComparison.Ordinal) || m.OutfitContext.Contains("沙漠节", StringComparison.Ordinal))
		});
		ItemRequestCandidate? request = null;
		if (topic == OpeningTopic.ItemRequest)
		{
			request = await PlanItemRequestAsync(m, child, historyText, worldBase, ct).ConfigureAwait(false);
			if (request == null)
			{
				_diag.Debug($"{npc} 的物品请求没定下来，改成普通开场。");
				topic = OpeningTopic.General;
			}
			else
			{
				world = DialoguePrompts.Join(world, request.PromptBlock());
			}
		}
		string? focusFile = OpeningTopicPicker.FocusTemplate(topic);
		string topicBlock = focusFile == null ? "" : _templates.Raw(focusFile)?.Trim() ?? "";
		_diag.Debug($"{npc} 的开场方向：{topic}。");
		Dictionary<string, string?> slots = new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["NATURE"] = personality,
			["FARMER_NAME"] = m.PlayerName,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["SEASON_NOW"] = HistoryFormatter.SeasonName(m.Season),
			["DAY_NUM"] = m.Day.ToString(),
			["YEAR_NUM"] = m.Year.ToString(),
			["SKY"] = m.Weather,
			["PAST_LIFE"] = backstory,
			["TOWN_FACTS"] = m.CanonicalLore,
			["RUMORS_HEARD"] = gossip,
			["EVENT_LEDGER"] = m.EventLedger,
			["WORLD_BRIEF"] = world,
			["MOOD_NOW"] = m.Mood,
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["PLAY_THE_ROLE"] = usage,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["JUST_GIVEN"] = m.Gift,
			["LOG_TEXT"] = historyText,
			["DONT_REPEAT"] = _recent.OpeningBlock(npc),
			["BOND_LEVEL"] = FriendshipTone.Describe(m.Hearts, m.EnmityHearts),
			["FOCUS_BLOCK"] = topicBlock,
			["LINE_LIMIT"] = PersonaPrompt.LineLimit(_ai.ReplyChars, m.Hearts, m.IsAdultRomanticPartner || m.IsSpouse).ToString(),
			["SPEAK_IN"] = _language(),
			["QUICK_BLOCK"] = DialoguePrompts.QuickOpening(config.QuickRepliesOn, m.PlayerName, _language())
		};
		string prompt = Fit("dialogue_opening", slots, PromptBudget.OpeningDropOrder, config, npc);
		AiResult result = await _ai.SendAsync(new ChatRequest(OpeningRequest, prompt, DialoguePrompts.OpeningUserTurn(m.PromptName, todayNumber, config.RepliesPerTalk), OpeningTokens, Temperature), ct).ConfigureAwait(false);
		// 开场白连快捷回复一起回来时是 JSON：拆开，后面照旧只用这段话。
		(string? opening, IReadOnlyList<QuickReply> quick) = result.Ok ? QuickReplies.SplitOpening(result.Text) : (null, Array.Empty<QuickReply>());
		if (opening == null || request == null || ct.IsCancellationRequested)
		{
			return new Generated(opening, OpeningKind.Regular, topic, Quick: quick);
		}
		(string line1, string line2, string handover) = await ItemRequestLinesAsync(m, request, opening, historyText, worldBase, ct).ConfigureAwait(false);
		return new Generated(opening, OpeningKind.Regular, topic, request, line1, line2, Handover: handover, Quick: quick);
	}

	/// <summary>让 AI 挑一个物品请求的方案，再按方案定下要什么。</summary>
	private async Task<ItemRequestCandidate?> PlanItemRequestAsync(DialogueMaterial m, bool child, string historyText, string world, CancellationToken ct)
	{
		IItemRequestDesk? desk = ItemRequests;
		string options = desk?.PlanningOptions(m.Hearts, m.IsAdultRomanticPartner, child) ?? "";
		if (desk == null || options.Length == 0 || _templates.Raw(ItemRequestPlanRequest) == null)
		{
			return null;
		}
		string system = _templates.Fill(ItemRequestPlanRequest, new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["NATURE"] = PersonaPrompt.PersonalityBlock(m.NpcName, m.Personality),
			["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(m.NpcName, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["PLANNING_OPTIONS"] = options,
			["WORLD_BRIEF"] = world,
			["MOOD_NOW"] = m.Mood,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["LOG_TEXT"] = historyText,
			["SPEAK_IN"] = _language()
		});
		AiResult r = await _ai.SendAsync(new ChatRequest(ItemRequestPlanRequest, system, $"替 {m.PromptName} 挑一个物品请求的方案。", ReplyTokens, 0.4), ct).ConfigureAwait(false);
		ItemRequestPlan? plan = r.Ok ? ItemRequestAi.ParsePlan(r.Text!) : null;
		return plan == null ? null : desk.Candidate(m.NpcName, m.Hearts, m.IsAdultRomanticPartner, child, plan);
	}

	/// <summary>交东西时的一句道谢和完成场景里的两句台词；没写成就用内置的。</summary>
	private async Task<(string, string, string)> ItemRequestLinesAsync(DialogueMaterial m, ItemRequestCandidate c, string requestText, string historyText, string world, CancellationToken ct)
	{
		if (_templates.Raw(ItemRequestLinesRequest) == null)
		{
			return ("", "", "");
		}
		string system = _templates.Fill(ItemRequestLinesRequest, new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["NATURE"] = PersonaPrompt.PersonalityBlock(m.NpcName, m.Personality),
			["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(m.NpcName, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["ITEM_NAME"] = c.WantedItemName,
			["REQUEST_TEXT"] = requestText,
			["SCENE_TYPE"] = ItemRequestCandidate.SceneLabel(c.Scene.SceneType),
			["SCENE_ID"] = c.Scene.TemplateId,
			["SCENE_GUIDANCE"] = c.Scene.LlmLineInstructions,
			["WORLD_BRIEF"] = world,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["LOG_TEXT"] = historyText,
			["SPEAK_IN"] = _language()
		});
		AiResult r = await _ai.SendAsync(new ChatRequest(ItemRequestLinesRequest, system, $"写 {m.PromptName} 交东西时的道谢和完成场景里的两句话。", OpeningTokens, Temperature), ct).ConfigureAwait(false);
		if (!r.Ok || ItemRequestAi.ParseLines(r.Text!) is not (string a, string b))
		{
			return ("", "", "");
		}
		return (a, b, ItemRequestAi.ParseHandover(r.Text!));
	}

	/// <summary>
	/// 村民看到一件事后走过来时说的第一句：不管今天聊没聊过，都换成这句当今天的开场白，后面照常可以回复。
	/// </summary>
	public async Task<string?> ReactionOpeningAsync(DialogueMaterial m, WitnessReaction reaction, GameDate today, CancellationToken ct = default)
	{
		string npc = m.NpcName;
		if (ct.IsCancellationRequested || _templates.Raw(ReactionTemplate) == null)
		{
			return null;
		}
		lock (_sync)
		{
			if (_generating.Contains(npc))
			{
				return null;
			}
			_today.Remove(npc);
			_generating.Add(npc);
		}
		_log.ClearCachedDialogue(npc);
		try
		{
			IReadOnlyList<ConversationEntry> history = _log.Recent(npc, 10);
			string system = _templates.Fill(ReactionTemplate, new Dictionary<string, string?>
			{
				["VILLAGER"] = m.PromptName,
				["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
				["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(npc, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
				["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
				["FARMER_NAME"] = m.PlayerName,
				["HEART_COUNT"] = m.Hearts.ToString(),
				["SEASON_NOW"] = HistoryFormatter.SeasonName(m.Season),
				["DAY_NUM"] = m.Day.ToString(),
				["YEAR_NUM"] = m.Year.ToString(),
				["SKY"] = m.Weather,
				["PAST_LIFE"] = m.PlayerProfile,
				["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.ModContext, m.LocationContext),
				["MOOD_NOW"] = m.Mood,
				["HOW_THEY_FEEL"] = m.EmotionalProfile,
				["LOG_TEXT"] = HistoryText(npc, history, today, m.PlayerName),
				["NOTICED_THINGS"] = m.Awareness,
				["REACTION_TITLE"] = reaction.Title,
				["REACTION_GUIDE"] = string.Join("\n", reaction.Guide.Select(g => g.StartsWith(" ", StringComparison.Ordinal) ? g : "· " + g)),
				["WHAT_WAS_SEEN"] = reaction.Observation,
				["HOW_SURE"] = reaction.Perception,
				["FEELS"] = reaction.Feeling,
				["DONT_REPEAT"] = _recent.OpeningBlock(npc),
				["LINE_LIMIT"] = _ai.ReplyChars.ToString(),
				["SPEAK_IN"] = _language()
			});
			AiResult r = await _ai.SendAsync(new ChatRequest(OpeningRequest, system, DialoguePrompts.ReactionUserTurn(m.PromptName), OpeningTokens, Temperature), ct).ConfigureAwait(false);
			if (!r.Ok || string.IsNullOrWhiteSpace(r.Text) || ct.IsCancellationRequested)
			{
				return null;
			}
			string text = Tidy(r.Text);
			_recent.RecordOpening(npc, text);
			lock (_sync)
			{
				_today[npc] = new TodayDialogue { Npc = npc, Line = text, Spent = true, WithSpouse = m.IsSpouse };
			}
			_log.SetCachedDialogue(npc, text);
			_diag.Debug($"{npc} 走过来时说（{reaction.Type}）：{text}");
			return text;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_diag.Error($"生成 {npc} 走过来时的话出错：{ex.Message}");
			return null;
		}
		finally
		{
			lock (_sync)
			{
				_generating.Remove(npc);
			}
		}
	}

	/// <summary>
	/// 评估玩家的回复，得到村民的反应。只发请求、解析，不改记录；结果在主线程交给 <see cref="CommitReply"/>。
	/// <paramref name="currentLine"/> 是玩家正在回应的那句（多轮时是上一句反应）；不给时用今天的开场白。
	/// </summary>
	public async Task<ReplyResult?> ReplyAsync(DialogueMaterial m, string playerText, GameDate today, string? currentLine = null, string? proposedAction = null, CancellationToken ct = default, bool remember = true, string? requestName = null)
	{
		string npc = m.NpcName;
		// 玩家先开口时今天的开场白是空的：照样回应，提示词里不写"你刚说过"。
		string? line = string.IsNullOrWhiteSpace(currentLine) ? TodayLine(npc) : currentLine;
		if (line == null && State(npc) is { Line: "" })
		{
			line = "";
		}
		if (line == null || _templates.Raw("dialogue_reply") == null)
		{
			return null;
		}
		ModConfig config = _config();
		int replyLimit = m.MaxReplyChars > 0 ? Math.Min(m.MaxReplyChars, _ai.ReplyChars) : _ai.ReplyChars;
		int window = HistoryFormatter.Window(config.RecentTurnsInPrompt, config.RepliesPerTalk, _ai.UsesServer, _ai.ServerMemoryCap);
		IReadOnlyList<ConversationEntry> history = _log.Recent(npc, window);
		string wrapped = PromptText.Wrap("PLAYER_RESPONSE", playerText, DialoguePrompts.PlayerTextMaxChars);
		string language = _language();
		TodayDialogue? state = State(npc);
		bool festival = m.Festival != null;
		proposedAction = festival ? null : proposedAction;
		Dictionary<string, string?> slots = new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
			["HEART_COUNT"] = m.RawHearts.ToString(),
			["FARMER_NAME"] = m.PlayerName,
			["HOSTILE_HEARTS"] = config.HostilityOn ? Math.Max(0, m.EnmityHearts).ToString() : "0",
			["POINT_RULES"] = DialoguePrompts.Scoring(_templates, config.HostilityOn, m.EnmityHearts),
			["PAST_LIFE"] = m.ReplyPlayerProfile,
			["RUMORS_HEARD"] = DialoguePrompts.Paragraphs(DialoguePrompts.Gossip(npc, m.GossipMemory + m.TodayInteractions), m.Awareness),
			["EVENT_LEDGER"] = m.EventLedger,
			// 村子状态、心情、拜托、物品请求、故事弧、社交剧情连在一起放在心情的位置。
			["MOOD_NOW"] = festival ? m.VillageState + m.Mood + m.SocialDrama : m.VillageState + m.Mood + m.Favors + m.ItemRequest + m.Arc + m.SocialDrama,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(npc, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
			["JUST_GIVEN"] = m.Gift,
			["FROM_MODS"] = DialoguePrompts.Combine(m.ModContext, DialoguePrompts.DramaTone(config, m.AdultRelationshipDrama && !m.IsChildCoded && !ChildSafety.IsChildCoded(npc, null, m.Personality))),
			["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.CanonicalLore, DialoguePrompts.CanonFollowup(state?.GameLineHint, config.FeedGameLineToAi)),
			["NPC_DIALOGUE"] = line,
			["PLAYER_RESPONSE"] = wrapped,
			["CAN_DO"] = DialoguePrompts.ProposedAction(proposedAction, m.PlayerName),
			["CAN_DO_JSON"] = DialoguePrompts.ProposedActionJson(proposedAction, language),
			["PROPOSAL_JSON_BLOCK"] = m.ProposalJson,
			["LOG_TEXT"] = HistoryText(npc, history, today, m.PlayerName, window, m.ContextType, m.ContextId),
			["DONT_REPEAT_REPLY"] = _recent.ReactionBlock(npc),
			["BIRTHDAY_BLOCK"] = m.ReplyBirthday,
			["CHANNEL_BLOCK"] = m.ChannelSection,
			["LINE_LIMIT"] = PersonaPrompt.LineLimit(replyLimit, m.Hearts, m.IsAdultRomanticPartner || m.IsSpouse).ToString(),
			["SPEAK_IN"] = language,
			["QUICK_JSON"] = DialoguePrompts.QuickJson(config.QuickRepliesOn && !festival, m.PlayerName, language)
		};
		string prefix = FestivalReplyPrefix(m);
		string system = prefix + Fit("dialogue_reply", slots, PromptBudget.ReplyDropOrder, config, npc, prefix.Length, TokenEstimator.Estimate(prefix));
		string user = DialoguePrompts.ReplyUserTurn(m.PromptName, m.PlayerName, line, wrapped, m.MaxReplyChars > 0 ? replyLimit : 0);
		string reqName = string.IsNullOrWhiteSpace(requestName) ? ReplyRequest : requestName.Trim();
		AiResult first = await _ai.SendAsync(new ChatRequest(reqName, system, user, ReplyTokens, Temperature), ct).ConfigureAwait(false);
		if (!first.Ok)
		{
			return null;
		}
		string raw = first.Text!;
		// 只回了 says（好感、情绪、提议都丢了）：提醒一下再问一次，第二次也不完整就用第一次的。
		if (ReactionParser.IsReactionOnly(raw))
		{
			_diag.Info($"{npc} 的回复只有 says，再要一次完整的 JSON。");
			AiResult again = await _ai.SendAsync(new ChatRequest(reqName, system, user + DialoguePrompts.ReactionOnlyNudge, ReplyTokens, Temperature), ct).ConfigureAwait(false);
			if (again.Ok && !ReactionParser.IsReactionOnly(again.Text!) && ReactionParser.Parse(again.Text!, replyLimit, config.HostilityOn, _diag) != null)
			{
				raw = again.Text!;
			}
			else
			{
				_diag.Info($"{npc} 第二次也不完整，用第一次的。");
			}
		}
		NpcReaction? reaction = ReactionParser.Parse(raw, replyLimit, config.HostilityOn, _diag);
		if (reaction == null)
		{
			return null;
		}
		if (festival)
		{
			reaction.ActionResponse = null;
			reaction.RequestedFavor = null;
			reaction.ArcObjectiveCompleted = null;
			reaction.ArcObjectiveApproach = null;
		}
		// 只回了 adds、says 为空也算有回应（两段本来就连着显示）。
		if (remember && !string.IsNullOrWhiteSpace(reaction.Reaction))
		{
			_recent.RecordReaction(npc, ReactionText.ForHistory(reaction));
		}
		return new ReplyResult(reaction, line, ReactionText.ForDisplay(reaction));
	}

	/// <summary>主线程：把这一轮记进对话记录，标记今天聊过。</summary>
	public ConversationEntry CommitReply(DialogueMaterial m, string playerText, ReplyResult reply, GameDate today, string? historyNote = null)
	{
		string history = ReactionText.ForHistory(reply.Reaction);
		ConversationEntry entry = new ConversationEntry
		{
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			Farmer = string.IsNullOrWhiteSpace(m.PlayerName) ? "Farmer" : m.PlayerName,
			Setting = m.ContextType,
			SettingRef = m.ContextId,
			SettingName = m.ContextName,
			Opener = string.IsNullOrWhiteSpace(historyNote) ? reply.CurrentLine : (reply.CurrentLine + " " + historyNote).Trim(),
			FarmerReply = playerText,
			Comeback = string.IsNullOrWhiteSpace(history) ? reply.Reaction.Reaction : history,
			Face = reply.Reaction.Emotion,
			HeartPoints = reply.Reaction.FriendshipPoints
		};
		_log.Add(m.NpcName, entry);
		if (m.Festival == null)
		{
			_log.MarkTalkedToday(m.NpcName, today);
		}
		if (!m.Messenger)
		{
			lock (_sync)
			{
				if (_today.TryGetValue(m.NpcName, out TodayDialogue? s))
				{
					s.SpokeToday = true;
				}
			}
		}
		return entry;
	}

	/// <summary>
	/// 主线程：玩家按了"不回了"。这场对话算聊过并结束；有开场白时记一条"跳过"（不写得分，也不写进存档里的"今天聊过"）。
	/// 加好感由调用方做（<see cref="ModConfig.WalkAwayPoints"/>）。返回记下的那条，没有开场白时为 null。
	/// </summary>
	public ConversationEntry? CommitSkip(string npc, string playerName, GameDate today, AISV.Core.Festivals.FestivalPack? festival = null)
	{
		TodayDialogue? s = State(npc);
		if (s == null)
		{
			CompleteDaily(npc, today);
			return null;
		}
		lock (_sync)
		{
			s.SpokeToday = true;
		}
		CompleteDaily(npc, today);
		string contextType = festival != null ? "festival" : "daily";
		string contextId = festival?.Id ?? "";
		// 来回聊过几轮再走开时，农夫没接的是对方最后那句，不是开场白。
		ConversationEntry? last = _log.Recent(npc, 1).LastOrDefault();
		bool replied = last != null && last.IsOn(today) && HistoryFormatter.IsSameContext(last, contextType, contextId)
			&& !SkippedReply.Is(last.FarmerReply) && !string.IsNullOrWhiteSpace(last.Comeback);
		ConversationEntry entry = new ConversationEntry
		{
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			Farmer = playerName,
			Setting = contextType,
			SettingRef = contextId,
			SettingName = festival?.Name ?? "",
			Opener = replied ? last!.Comeback : s.Line,
			FarmerReply = SkippedReply.Marker,
			Comeback = "",
			Face = Emotion.Neutral
		};
		_log.Add(npc, entry);
		return entry;
	}

	/// <summary>这场对话结束：配偶的算进今天的场数。</summary>
	public void CompleteDaily(string npc, GameDate today)
	{
		TodayDialogue? s = State(npc);
		if (s != null && s.WithSpouse && !s.Logged)
		{
			s.ClearPendingResponse();
			s.Logged = true;
			_log.RecordCompletedSpouseConversation(npc, today);
		}
	}

	private string? TodayLine(string npc)
	{
		lock (_sync)
		{
			if (_today.TryGetValue(npc, out TodayDialogue? s) && !string.IsNullOrEmpty(s.Line))
			{
				s.Spent = true;
				return s.Line;
			}
			return null;
		}
	}

	private string HistoryText(string npc, IReadOnlyList<ConversationEntry> history, GameDate today, string player, int? window = null, string contextType = "daily", string contextId = "")
	{
		ModConfig c = _config();
		int w = window ?? HistoryFormatter.Window(c.RecentTurnsInPrompt, c.RepliesPerTalk, _ai.UsesServer, _ai.ServerMemoryCap);
		return HistoryFormatter.Format(npc, history, w, c.RepliesPerTalk, today, player, contextType, contextId);
	}

	// ---- 节日 ----

	/// <summary>填模板，超过设置里的字数上限或 token 上限就先丢可有可无的段，丢了什么记一笔。</summary>
	private string Fit(string template, Dictionary<string, string?> slots, IReadOnlyList<string> dropOrder, ModConfig config, string npc, int reserved = 0, int reservedTokens = 0)
	{
		// 节日前缀这种模板外另加的部分也算在上限里（上限本身不限时照样不限）。
		int limit = config.PromptCharLimit <= 0 ? 0 : Math.Max(1, config.PromptCharLimit - reserved);
		string text = PromptBudget.Fit(v => _templates.Fill(template, v), slots, dropOrder, limit, out List<string> dropped);
		int rawTokenCap = config.EffectivePromptTokenCap;
		int tokenLimit = rawTokenCap <= 0 ? 0 : Math.Max(1, rawTokenCap - reservedTokens);
		List<string> tokenDropped = new List<string>();
		if (tokenLimit > 0 && TokenEstimator.Estimate(text) > tokenLimit)
		{
			text = PromptBudget.FitTokens(v => _templates.Fill(template, v), slots, dropOrder, tokenLimit, out tokenDropped, initialText: text);
		}
		if (dropped.Count > 0 || tokenDropped.Count > 0)
		{
			string allDropped = string.Join("、", dropped.Concat(tokenDropped));
			_diag.Info($"{npc} 的提示词超过预算（字限 {config.PromptCharLimit} / token 上限 {rawTokenCap}{(config.TokenSaverMode ? "·省流" : "")}），省掉了：{allDropped}（现在 {text.Length} 字 / ~{TokenEstimator.Estimate(text)} tokens）。");
		}
		return text;
	}

	private static readonly System.Text.RegularExpressions.Regex LeftoverPlaceholder = new System.Text.RegularExpressions.Regex(@"\{\{[A-Z0-9_]+\}\}");

	/// <summary>去掉重复的句子，超过回复字数就截断。</summary>
	private string Tidy(string text)
	{
		text = TextTools.CollapseRepeats(DialogueGuard.Clean(TextTools.StripStage(text)));
		int limit = _ai.ReplyChars;
		return text.Length > limit ? TextTools.Truncate(text, limit) : text;
	}
}
