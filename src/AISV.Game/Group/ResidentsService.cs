using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Group;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Group;

/// <summary>
/// 居民群：你发一条，几位候选村民里 AI 挑 1～3 位回，按打字速度一条条冒出来；村民每天也会按计划自己聊几次。
/// 记录存在 town/group_chat.json，回话的村民各自记一笔对话记忆。
/// </summary>
public sealed class ResidentsService
{
	public const string PostOp = "residents.post";

	public const string NotifyOp = "residents.notify";

	public const string TypingOp = "residents.typing";

	public sealed record RemotePost(string Text, string Speaker);

	public sealed record RemotePostAck(bool Accepted, ResidentsBlock Block, string? Reason = null, int DailyLimit = 0);

	public sealed record GroupNotify(string SenderName, long SenderFarmerId, string Text, bool IsVillager, string? TypingSpeaker, int DailyLimit);

	public sealed record GroupTyping(string? TypingSpeaker, bool Failed = false, int DailyLimit = 0);

	private sealed record InFlight(string Post, string Speaker, Task<GroupTurn?> Turn, DateTime Started)
	{
		public bool ByVillagers => Post.Length == 0;
	}

	private sealed record Scheduled(GroupLine Line, DateTime ShowAt);

	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly AiService _ai;

	private readonly GroupChatAi _chat;

	private readonly GroupMaterial _material;

	private readonly ILog _log;

	private readonly Random _random = new Random();

	private readonly Queue<Scheduled> _scheduled = new Queue<Scheduled>();

	private InFlight? _inFlight;

	private bool _remoteSending;

	private string? _remoteTyping;

	private DateTime _remoteTypingUpdatedUtc;

	private int _remoteDailyLimit;

	private string? _lastBroadcastTyping;

	private int _lastSyncedMsgCount;

	private int _lastSyncedMsgTime;

	private string? _lastSyncedMsgSpeaker;

	private string? _lastSyncedMsgText;

	public ResidentsService(Func<ModConfig> config, Func<DocumentStore?> store, AiService ai, GroupChatAi chat, GroupMaterial material, ILog log)
	{
		_config = config;
		_store = store;
		_ai = ai;
		_chat = chat;
		_material = material;
		_log = log;
	}

	/// <summary>群里每多一条消息、或"正在输入"变了就加一，界面据此刷新。</summary>
	public int Version { get; private set; }

	public bool LastPostFailed { get; set; }

	public NetSync? Net { get; private set; }

	/// <summary>当前是已连接房主的远端农场帮手：由房主统一处理 AI 与群消息。</summary>
	public bool IsRemoteLinked => !Context.IsMainPlayer && Net is { Linked: true };

	public void Touch() => Version++;

	public void AttachNet(NetSync net)
	{
		Net = net;
		net.On<RemotePost>(PostOp, (from, req) => Context.IsMainPlayer ? HandleRemotePost(from, req) : null);
		net.On<GroupNotify>(NotifyOp, (_, msg) =>
		{
			if (!Context.IsMainPlayer)
			{
				HandleRemoteNotify(msg);
			}
		});
		net.On<GroupTyping>(TypingOp, (_, msg) =>
		{
			if (!Context.IsMainPlayer)
			{
				HandleRemoteTyping(msg);
			}
		});
		net.Channel("residents.meta",
			() => $"{DailyLimit}|{TypingSpeaker ?? "\u0001"}",
			raw =>
			{
				if (string.IsNullOrEmpty(raw))
				{
					return;
				}
				int sep = raw.IndexOf('|');
				if (sep > 0 && int.TryParse(raw.AsSpan(0, sep), out int limit) && limit > 0)
				{
					_remoteDailyLimit = limit;
				}
				if (sep >= 0 && sep + 1 <= raw.Length)
				{
					string t = raw.Substring(sep + 1);
					_remoteTyping = t == "\u0001" ? null : t;
					_remoteTypingUpdatedUtc = _remoteTyping != null ? DateTime.UtcNow : DateTime.MinValue;
				}
			});
		net.Synced += OnNetSynced;
		net.ReturnedToTitle += Reset;
	}

	private void OnNetSynced()
	{
		IReadOnlyList<ResidentsMessage> msgs = Messages;
		int count = msgs.Count;
		ResidentsMessage? last = count > 0 ? msgs[count - 1] : null;
		bool grew = count > _lastSyncedMsgCount
			|| (count > 0 && count == _lastSyncedMsgCount && last != null
				&& (last.Time != _lastSyncedMsgTime
					|| !string.Equals(last.Speaker, _lastSyncedMsgSpeaker, StringComparison.Ordinal)
					|| !string.Equals(last.Text, _lastSyncedMsgText, StringComparison.Ordinal)));
		_lastSyncedMsgCount = count;
		_lastSyncedMsgTime = last?.Time ?? 0;
		_lastSyncedMsgSpeaker = last?.Speaker;
		_lastSyncedMsgText = last?.Text;
		if (grew)
		{
			LastPostFailed = false;
		}
		Touch();
	}

	/// <summary>页面开着时只响一声，不弹提示。</summary>
	public Func<bool>? IsViewing { get; set; }

	/// <summary>你发言的那一轮给 AI 的约见说明；空表示不能约。</summary>
	public Func<string>? MeetupRule { get; set; }

	/// <summary>有人答应过来：审一下，排不上把他那句换成婉拒。</summary>
	public Func<GroupMeetup, IReadOnlyList<GroupLine>, IReadOnlyList<GroupLine>>? ReviewMeetup { get; set; }

	private ResidentsState? State => _store()?.Get(ResidentsGroup.Path, ResidentsGroup.Doc);

	public IReadOnlyList<ResidentsMessage> Messages => State?.Messages ?? new List<ResidentsMessage>();

	public bool IsBusy => IsRemoteLinked
		? _remoteSending || CurrentRemoteTyping() != null
		: _inFlight != null || _scheduled.Count > 0;

	/// <summary>正在输入的人；"" = AI 还在想（只在回你时显示）；null = 没人。</summary>
	public string? TypingSpeaker => IsRemoteLinked
		? CurrentRemoteTyping()
		: _scheduled.Count > 0 ? _scheduled.Peek().Line.Speaker : _inFlight != null && !_inFlight.ByVillagers ? "" : null;

	public int DailyLimit => IsRemoteLinked && _remoteDailyLimit > 0
		? _remoteDailyLimit
		: ResidentsGroup.DailyLimit(_config().TownChatPostsDaily);

	public int PostsLeft => State is ResidentsState s ? ResidentsGroup.PostsLeft(s, GameState.Today.TotalDays, DailyLimit) : 0;

	public bool IsAiAvailable => _config().AiOn && !_ai.IsDialogueUnavailable();

	/// <summary>没看的新消息条数。</summary>
	public int Unread { get; private set; }

	/// <summary>有人接手提示新消息（屏幕下方的小手机）；没有时用左下角提示。</summary>
	public Action<string, string>? ShowArrival { get; set; }

	public void MarkRead() => Unread = 0;

	public void Reset()
	{
		Unread = 0;
		_inFlight = null;
		_scheduled.Clear();
		LastPostFailed = false;
		_remoteSending = false;
		_remoteTyping = null;
		_remoteTypingUpdatedUtc = DateTime.MinValue;
		_remoteDailyLimit = 0;
		_lastBroadcastTyping = null;
		_lastSyncedMsgCount = 0;
		_lastSyncedMsgTime = 0;
		_lastSyncedMsgSpeaker = null;
		_lastSyncedMsgText = null;
		Version++;
	}

	private string? CurrentRemoteTyping()
	{
		if (_remoteTyping == null)
		{
			return null;
		}
		if (_remoteTypingUpdatedUtc != DateTime.MinValue && DateTime.UtcNow - _remoteTypingUpdatedUtc > ResidentsGroup.Timeout)
		{
			_remoteTyping = null;
			_remoteTypingUpdatedUtc = DateTime.MinValue;
			return null;
		}
		return _remoteTyping;
	}

	/// <summary>认识的、有手机、启用了 AI 的大人，按心数从高到低。</summary>
	public IReadOnlyList<NPC> Members()
	{
		Farmer? player = Game1.player;
		if (player == null)
		{
			return Array.Empty<NPC>();
		}
		Farmer? host = Context.IsMultiplayer ? Game1.MasterPlayer : null;
		Dictionary<string, NPC> found = new Dictionary<string, NPC>(StringComparer.OrdinalIgnoreCase);
		foreach (NPC npc in Utility.getAllCharacters())
		{
			if (npc == null || !npc.IsVillager || string.IsNullOrWhiteSpace(npc.Name) || found.ContainsKey(npc.Name))
			{
				continue;
			}
			bool known = player.friendshipData.ContainsKey(npc.Name)
				|| (host != null && host.friendshipData.ContainsKey(npc.Name));
			if (!known || !ResidentsGroup.HasPhone(npc.Name) || ChildSafety.IsChild(npc.Name, npc.Age) || !_material.Npcs.IsEnabled(npc))
			{
				continue;
			}
			found[npc.Name] = npc;
		}
		return found.Values
			.OrderByDescending(n => Math.Max(player.getFriendshipHeartLevelForNPC(n.Name), host?.getFriendshipHeartLevelForNPC(n.Name) ?? 0))
			.ThenBy(n => n.displayName, StringComparer.CurrentCultureIgnoreCase)
			.ToList();
	}

	public ResidentsBlock Check(string? text) => IsRemoteLinked
		? CheckRemote(text)
		: ResidentsGroup.Check(text, IsAiAvailable, IsBusy, PostsLeft, Members().Count);

	public ResidentsBlock Check(string? text, int knownMembers) => IsRemoteLinked
		? CheckRemote(text)
		: ResidentsGroup.Check(text, IsAiAvailable, IsBusy, PostsLeft, knownMembers);

	private ResidentsBlock CheckRemote(string? text)
	{
		string clean = ResidentsGroup.Normalize(text);
		if (clean.Length == 0)
		{
			return ResidentsBlock.Empty;
		}
		if (clean.Length > ResidentsGroup.MaxPostChars)
		{
			return ResidentsBlock.TooLong;
		}
		if (_remoteSending || CurrentRemoteTyping() != null)
		{
			return ResidentsBlock.Busy;
		}
		return PostsLeft <= 0 ? ResidentsBlock.NoPostsLeft : ResidentsBlock.None;
	}

	public ResidentsBlock Send(string text) => Send(text, null);

	public ResidentsBlock Send(string text, Action<RemotePostAck>? onRemoteAck)
	{
		ResidentsBlock block = Check(text);
		ResidentsState? s = State;
		if (block != ResidentsBlock.None || s == null)
		{
			return block == ResidentsBlock.None ? ResidentsBlock.AiOff : block;
		}
		string post = ResidentsGroup.Normalize(text);
		Farmer? player = Game1.player;
		if (IsRemoteLinked && Net is { Linked: true } net)
		{
			_remoteSending = true;
			LastPostFailed = false;
			Version++;
			net.Ask<RemotePost, RemotePostAck>(PostOp, new RemotePost(post, player?.Name ?? ""), ack =>
			{
				_remoteSending = false;
				RemotePostAck resolved = ack ?? new RemotePostAck(false, ResidentsBlock.AiOff, Tr("residents.noReply", "这次没人回，过会儿再试试"), DailyLimit);
				if (resolved.DailyLimit > 0)
				{
					_remoteDailyLimit = resolved.DailyLimit;
				}
				if (!resolved.Accepted)
				{
					string msg = !string.IsNullOrWhiteSpace(resolved.Reason) ? resolved.Reason! : BlockReason(resolved.Block, resolved.DailyLimit > 0 ? resolved.DailyLimit : DailyLimit);
					Game1.addHUDMessage(new HUDMessage(msg, HUDMessage.error_type));
					_log.Debug("居民群：房主拒绝了发言：" + resolved.Block);
				}
				onRemoteAck?.Invoke(resolved);
				Version++;
			}, seconds: 15);
			_log.Debug("居民群：已转发给房主发布并等待确认。");
			return ResidentsBlock.None;
		}
		return PostAuthoritative(s, post, player?.Name ?? "", player?.UniqueMultiplayerID ?? 0);
	}

	private RemotePostAck HandleRemotePost(long from, RemotePost req)
	{
		if (!Context.IsMainPlayer || State is not ResidentsState s)
		{
			return new RemotePostAck(false, ResidentsBlock.AiOff, BlockReason(ResidentsBlock.AiOff, DailyLimit), DailyLimit);
		}
		ResidentsBlock block = Check(req.Text);
		if (block != ResidentsBlock.None)
		{
			return new RemotePostAck(false, block, BlockReason(block, DailyLimit), DailyLimit);
		}
		string post = ResidentsGroup.Normalize(req.Text);
		string? speaker = Game1.GetPlayer(from)?.Name;
		if (string.IsNullOrWhiteSpace(speaker))
		{
			speaker = req.Speaker;
		}
		ResidentsBlock posted = PostAuthoritative(s, post, speaker ?? "", from);
		return posted == ResidentsBlock.None
			? new RemotePostAck(true, ResidentsBlock.None, null, DailyLimit)
			: new RemotePostAck(false, posted, BlockReason(posted, DailyLimit), DailyLimit);
	}

	private ResidentsBlock PostAuthoritative(ResidentsState s, string post, string speaker, long farmerId)
	{
		string cleanSpeaker = string.IsNullOrWhiteSpace(speaker) ? Tr("residents.farmer", "农夫") : speaker.Trim();
		IReadOnlyList<NPC> members = Members();
		Farmer? scoringPlayer = farmerId != 0 ? Game1.GetPlayer(farmerId) ?? Game1.player : Game1.player;
		List<string> names = ResidentsGroup.Candidates(
			post,
			members.Select(n => (n.Name, _material.Display(n.Name), scoringPlayer?.getFriendshipHeartLevelForNPC(n.Name) ?? 0)).ToList(),
			s.Messages,
			_random);
		List<NPC> pool = names.Select(n => members.First(m => m.Name == n)).ToList();
		GroupRequest request = Request(pool, post, farmerId, cleanSpeaker) with
		{
			Addressed = GroupRules.Addressed(post, pool.Select(n => (n.Name, _material.Display(n.Name))))
		};
		Append(s, new ResidentsMessage { Speaker = cleanSpeaker, FarmerId = farmerId, IsPlayer = true, Text = post });
		ResidentsGroup.CountPost(s, GameState.Today.TotalDays);
		_store()?.MarkDirty(ResidentsGroup.Path);
		LastPostFailed = false;
		Start(post, cleanSpeaker, request, pool);
		long hostId = Game1.player?.UniqueMultiplayerID ?? 0;
		if (farmerId != 0 && farmerId != hostId)
		{
			NotifyArrival(cleanSpeaker, post, isVillager: false);
		}
		if (Context.IsMainPlayer)
		{
			Net?.PushNow(ResidentsGroup.Path);
			string? typing = TypingSpeaker;
			_lastBroadcastTyping = typing;
			Net?.Broadcast(NotifyOp, new GroupNotify(cleanSpeaker, farmerId, post, IsVillager: false, TypingSpeaker: typing, DailyLimit: DailyLimit));
		}
		_log.Debug("居民群：" + cleanSpeaker + " 发了一条，候选 " + string.Join(", ", names));
		return ResidentsBlock.None;
	}

	private void HandleRemoteNotify(GroupNotify msg)
	{
		LastPostFailed = false;
		_remoteTyping = msg.TypingSpeaker;
		_remoteTypingUpdatedUtc = msg.TypingSpeaker != null ? DateTime.UtcNow : DateTime.MinValue;
		if (msg.DailyLimit > 0)
		{
			_remoteDailyLimit = msg.DailyLimit;
		}
		IReadOnlyList<ResidentsMessage> msgs = Messages;
		_lastSyncedMsgCount = msgs.Count;
		ResidentsMessage? last = msgs.Count > 0 ? msgs[msgs.Count - 1] : null;
		_lastSyncedMsgTime = last?.Time ?? 0;
		_lastSyncedMsgSpeaker = last?.Speaker;
		_lastSyncedMsgText = last?.Text;
		long localId = Game1.player?.UniqueMultiplayerID ?? 0;
		bool fromSelf = !msg.IsVillager && msg.SenderFarmerId != 0 && msg.SenderFarmerId == localId;
		if (!fromSelf)
		{
			NotifyArrival(msg.SenderName, msg.Text, msg.IsVillager);
		}
		Version++;
	}

	private void HandleRemoteTyping(GroupTyping msg)
	{
		_remoteTyping = msg.TypingSpeaker;
		_remoteTypingUpdatedUtc = msg.TypingSpeaker != null ? DateTime.UtcNow : DateTime.MinValue;
		if (msg.DailyLimit > 0)
		{
			_remoteDailyLimit = msg.DailyLimit;
		}
		if (msg.Failed)
		{
			LastPostFailed = true;
		}
		else if (!string.IsNullOrEmpty(msg.TypingSpeaker))
		{
			LastPostFailed = false;
		}
		Version++;
	}

	private void BroadcastTyping(bool failed = false)
	{
		if (!Context.IsMainPlayer)
		{
			return;
		}
		string? current = TypingSpeaker;
		if (!failed && current == _lastBroadcastTyping)
		{
			return;
		}
		_lastBroadcastTyping = current;
		Net?.Broadcast(TypingOp, new GroupTyping(current, failed, DailyLimit));
	}

	private static string BlockReason(ResidentsBlock block, int limit) => block switch
	{
		ResidentsBlock.Empty => Tr("residents.empty", "先写点什么"),
		ResidentsBlock.TooLong => AISV.Core.Text.Tr.Get("residents.tooLong", "太长了，最多 {{max}} 个字", ("max", ResidentsGroup.MaxPostChars)),
		ResidentsBlock.Busy => Tr("residents.busy", "等大家回完再发"),
		ResidentsBlock.NoPostsLeft => AISV.Core.Text.Tr.Get("residents.noPosts", "今天发了 {{count}} 条，明天再聊", ("count", limit)),
		ResidentsBlock.AiOff => Tr("residents.aiOff", "AI 现在用不了"),
		ResidentsBlock.TooFewMembers => Tr("residents.fewMembers", "群里的人还太少，多认识几位村民吧"),
		_ => ""
	};

	/// <summary>村民自己在群里聊起来。</summary>
	public bool StartVillagerChat()
	{
		if (IsBusy || !IsAiAvailable || State == null)
		{
			return false;
		}
		IReadOnlyList<NPC> members = Members();
		if (members.Count < ResidentsGroup.VillagerChatMinMembers)
		{
			return false;
		}
		List<string> names = ResidentsGroup.VillagerPool(members.Select(n => n.Name).ToList(), (a, b) => GroupPrompts.Relation(a, b, _material.ExtraRelation).Length > 0, _random);
		List<NPC> pool = names.Select(n => members.First(m => m.Name == n)).ToList();
		string topic = _material.FarmerTopic(new[] { names[0] }, "phone");
		Start("", "", Request(pool, null) with { FarmerTopic = topic }, pool);
		_log.Debug($"居民群：村民自己聊起来，{names[0]} 起头，还有 {string.Join(", ", names.Skip(1))}" + (topic.Length > 0 ? $"；从农夫的事聊起：{topic}" : ""));
		return true;
	}

	/// <summary>写好的几句，照打字的速度一句句发出来；说话的人都得在群里。</summary>
	public bool PostScripted(IReadOnlyList<GroupLine> lines)
	{
		if (State == null || IsBusy || lines.Count == 0)
		{
			return false;
		}
		HashSet<string> members = new HashSet<string>(Members().Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
		if (lines.Any(l => !members.Contains(l.Speaker) || string.IsNullOrWhiteSpace(l.Text)))
		{
			return false;
		}
		DateTime at = DateTime.UtcNow;
		foreach (GroupLine line in lines)
		{
			at += GroupRules.TypingDelay(line.Text.Length);
			_scheduled.Enqueue(new Scheduled(line, at));
		}
		Version++;
		BroadcastTyping();
		return true;
	}

	/// <summary>每帧（主线程）。</summary>
	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || State == null || IsRemoteLinked || (!Context.IsMainPlayer && Context.IsOnHostComputer))
		{
			return;
		}
		try
		{
			PlanVillagerChats();
			Collect();
			Deliver();
			TryVillagerChat();
		}
		catch (Exception ex)
		{
			_inFlight = null;
			_scheduled.Clear();
			BroadcastTyping();
			_log.Warn("居民群出错：" + ex.Message);
		}
	}

	private GroupRequest Request(IReadOnlyList<NPC> pool, string? post, long farmerId = 0, string? speakerName = null)
	{
		GameLocation town = Game1.getLocationFromName("Town") ?? Game1.currentLocation;
		List<GroupLine> transcript = Messages.TakeLast(GroupPrompts.PhoneTranscriptLines).Select(m => new GroupLine(m.Speaker, m.Text, m.Emotion)).ToList();
		string rule = string.IsNullOrEmpty(post) ? "" : MeetupRule?.Invoke() ?? "";
		return _material.Request(pool, town, GroupSetting.Phone, transcript, post, final: false, _material.Shared(speakerName), farmerId, speakerName) with { Location = "Town", MeetupRule = rule };
	}

	private void Start(string post, string speaker, GroupRequest request, IReadOnlyList<NPC> pool)
	{
		Dictionary<string, string> display = pool.ToDictionary(n => n.Name, n => _material.Display(n.Name), StringComparer.OrdinalIgnoreCase);
		_inFlight = new InFlight(post, speaker, Task.Run(() => _chat.TurnAsync(request, n => display.TryGetValue(n, out string? d) ? d : null)), DateTime.UtcNow);
		Version++;
	}

	private void Collect()
	{
		InFlight? f = _inFlight;
		if (f == null)
		{
			return;
		}
		if (!f.Turn.IsCompleted)
		{
			if (DateTime.UtcNow - f.Started > ResidentsGroup.Timeout)
			{
				_inFlight = null;
				LastPostFailed = !f.ByVillagers;
				Version++;
				BroadcastTyping(failed: !f.ByVillagers);
				_log.Info("居民群：等太久没人回。");
			}
			return;
		}
		_inFlight = null;
		GroupTurn? turn = f.Turn.Status == TaskStatus.RanToCompletion ? f.Turn.Result : null;
		List<GroupLine> lines = (turn?.Lines ?? Array.Empty<GroupLine>()).Where(l => !string.IsNullOrWhiteSpace(l.Text)).Take(f.ByVillagers ? ResidentsGroup.MaxVillagerLines : ResidentsGroup.MaxReplies).ToList();
		if (lines.Count == 0)
		{
			LastPostFailed = !f.ByVillagers;
			Version++;
			BroadcastTyping(failed: !f.ByVillagers);
			_log.Info("居民群：这次没有回复。");
			return;
		}
		if (!f.ByVillagers && turn?.Meetup != null && ReviewMeetup != null)
		{
			try
			{
				lines = ReviewMeetup(turn.Meetup, lines).ToList();
			}
			catch (Exception ex)
			{
				_log.Warn("居民群：约见没审成：" + ex.Message);
			}
		}
		DateTime at = DateTime.UtcNow;
		foreach (GroupLine line in lines)
		{
			at += GroupRules.TypingDelay(line.Text.Length);
			_scheduled.Enqueue(new Scheduled(line, at));
		}
		if (!f.ByVillagers)
		{
			RecordMemories(f.Post, f.Speaker, lines);
		}
		LastPostFailed = false;
		Version++;
		BroadcastTyping();
	}

	private void Deliver()
	{
		ResidentsState? s = State;
		List<GroupLine>? delivered = null;
		while (s != null && _scheduled.Count > 0 && DateTime.UtcNow >= _scheduled.Peek().ShowAt)
		{
			GroupLine line = _scheduled.Dequeue().Line;
			string cleanText = line.Text.Trim();
			Append(s, new ResidentsMessage { Speaker = line.Speaker, Text = cleanText, Emotion = line.Emotion });
			delivered ??= new List<GroupLine>();
			delivered.Add(line with { Text = cleanText });
			NotifyArrival(line.Speaker, cleanText, isVillager: true);
		}
		if (delivered != null)
		{
			LastPostFailed = false;
			_store()?.MarkDirty(ResidentsGroup.Path);
			Version++;
			if (Context.IsMainPlayer)
			{
				Net?.PushNow(ResidentsGroup.Path);
				string? nextTyping = TypingSpeaker;
				_lastBroadcastTyping = nextTyping;
				foreach (GroupLine line in delivered)
				{
					Net?.Broadcast(NotifyOp, new GroupNotify(line.Speaker, 0, line.Text, IsVillager: true, TypingSpeaker: nextTyping, DailyLimit: DailyLimit));
				}
			}
		}
	}

	private void NotifyArrival(string senderName, string text, bool isVillager)
	{
		if (IsViewing?.Invoke() ?? false)
		{
			Game1.playSound("dwop");
			return;
		}
		Unread++;
		if (ShowArrival != null)
		{
			ShowArrival(senderName, text);
			return;
		}
		string snippet = text.Length <= 40 ? text : text.Substring(0, 40) + "…";
		string display = isVillager ? _material.Display(senderName) : senderName;
		Game1.addHUDMessage(new HUDMessage($"{Tr("residents.title", "居民群")} · {display}：{snippet}", 2) { noIcon = true });
	}

	private void RecordMemories(string post, string speaker, IReadOnlyList<GroupLine> lines)
	{
		GameDate today = GameState.Today;
		string player = string.IsNullOrWhiteSpace(speaker) ? Game1.player.Name : speaker;
		foreach (IGrouping<string, GroupLine> group in lines.GroupBy(l => l.Speaker, StringComparer.OrdinalIgnoreCase))
		{
			List<GroupLine> others = lines.Where(l => !string.Equals(l.Speaker, group.Key, StringComparison.OrdinalIgnoreCase)).ToList();
			_material.Log.Add(group.Key, new ConversationEntry
			{
				Day = today.Day,
				Season = today.Season,
				Year = today.Year,
				Farmer = player,
				Setting = ResidentsGroup.ContextType,
				SettingRef = "phone",
				SettingName = "居民群",
				Opener = "[农夫在手机上的鹈鹕镇居民群里发了一条]",
				FarmerReply = post,
				Comeback = string.Join(" ", group.Select(l => l.Text)),
				Face = group.Last().Emotion,
				Company = others.Select(l => l.Speaker).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
				CompanySaid = string.Join(" ", others.Select(l => l.Speaker + ": " + l.Text))
			});
		}
	}

	private void PlanVillagerChats()
	{
		ResidentsState s = State!;
		int today = GameState.Today.TotalDays;
		if (s.NpcPlanDay == today)
		{
			return;
		}
		s.NpcPlanDay = today;
		s.NpcPlannedTimes = ResidentsGroup.PlanTimes(ResidentsGroup.VillagerChatsPerDay(_config().TownChatTalksDaily), Game1.timeOfDay, _random);
		_store()?.MarkDirty(ResidentsGroup.Path);
		if (s.NpcPlannedTimes.Count > 0)
		{
			_log.Debug("居民群：今天村民自己聊的时间 " + string.Join(", ", s.NpcPlannedTimes));
		}
	}

	private void TryVillagerChat()
	{
		ResidentsState s = State!;
		if (IsBusy || s.NpcPlannedTimes.Count == 0 || Game1.timeOfDay < s.NpcPlannedTimes[0])
		{
			return;
		}
		if (Game1.eventUp || Game1.isFestival() || Game1.farmEvent != null || !IsAiAvailable)
		{
			return;
		}
		s.NpcPlannedTimes.RemoveAt(0);
		_store()?.MarkDirty(ResidentsGroup.Path);
		StartVillagerChat();
	}

	private static void Append(ResidentsState s, ResidentsMessage m)
	{
		m.Day = Game1.dayOfMonth;
		m.Season = Game1.currentSeason;
		m.Year = Game1.year;
		m.Time = Game1.timeOfDay;
		ResidentsGroup.Append(s, m);
	}

	private static string Tr(string key, string fallback) => AISV.Core.Text.Tr.Get(key, fallback);
}
