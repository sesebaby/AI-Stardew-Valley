using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AISV.Core.Diagnostics;
using AISV.Core.Net;
using AISV.Core.Storage;
using AISV.Core.Text;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace AISV.Game.Net;

/// <summary>
/// 联机：房主是全村数据的唯一来源。
/// <list type="bullet">
/// <item>房主把全村共用的文档（八卦、关系网、村民人生、周报、账本……）和今天的心情、聊天发给装了同一版本本 mod 的农场帮手：对方进来时发一份全的，之后约一秒发一次改过的。</item>
/// <item>农场帮手做的、关系到全村的事（聊天、心情、八卦素材、借钱、接委托）发给房主处理。</item>
/// <item>落在某位农夫身上的事（扣钱、好感、来信）发给那位农夫，在他自己那边做。</item>
/// </list>
/// 版本不一致时，农场帮手这边只在本机运行，不收也不发。同一台电脑上分屏不走这里（两个画面本来就用同一份数据）。
/// </summary>
public sealed class NetSync
{
	private const string DocsType = "docs";

	private const string OpType = "op";

	private const string ReplyType = "reply";

	private const string HelloType = "hello";

	private const string MismatchType = "mismatch";

	private const string PingType = "ping";

	private const int SyncTicks = 60;

	private const int HeartbeatTicks = 180;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

	private readonly IModHelper _helper;

	private readonly string _modId;

	private readonly string _version;

	private readonly Func<DocumentStore?> _store;

	private readonly Func<IReadOnlyCollection<string>> _shared;

	private readonly ILog _log;

	private readonly Dictionary<string, Func<long, string, string?>> _handlers = new Dictionary<string, Func<long, string, string?>>(StringComparer.Ordinal);

	private readonly Dictionary<string, (Func<string> Export, Action<string> Import)> _channels = new Dictionary<string, (Func<string>, Action<string>)>(StringComparer.Ordinal);

	/// <summary>房主：装了同一版本、已经打过招呼的农场帮手。</summary>
	private readonly HashSet<long> _linked = new HashSet<long>();

	private readonly Dictionary<string, long> _sentRevision = new Dictionary<string, long>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> _sentChannel = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, (Action<string?> Reply, int Deadline)> _waiting = new Dictionary<string, (Action<string?>, int)>(StringComparer.Ordinal);

	private int _ticks;

	private int _nextId;

	private DateTime _lastSyncUtc = DateTime.MinValue;

	private int _consecutiveTimeouts;

	private int _lastHeartbeatTick;

	private SyncHealthSnapshot? _cachedHealth;

	private (SyncHealthLevel Level, byte Mode, int PeerCount, int PendingRpcCount, int LastSyncAgeSec, string? LocalOnlyReason) _cachedHealthKey;

	public NetSync(IModHelper helper, IManifest manifest, Func<DocumentStore?> store, Func<IReadOnlyCollection<string>> shared, ILog log)
	{
		_helper = helper;
		_modId = manifest.UniqueID;
		_version = manifest.Version.ToString();
		_store = store;
		_shared = shared;
		_log = log;
	}

	/// <summary>这边是另一台电脑上的农场帮手。</summary>
	public static bool Remote => Context.IsWorldReady && !Context.IsOnHostComputer;

	/// <summary>农场帮手：房主装着同一版本，已经连上，全村的事交给房主。</summary>
	public bool Linked { get; private set; }

	/// <summary>农场帮手：房主没装本 mod 或者版本不一样，这边的功能只在本机。</summary>
	public string? LocalOnlyReason { get; private set; }

	/// <summary>收到了一份房主的数据（界面可以刷新）。</summary>
	public event Action? Synced;

	/// <summary>某位已连接的农场帮手断开连接。</summary>
	public event Action<long>? PeerDisconnected;

	/// <summary>退出当前存档回到标题页。</summary>
	public event Action? ReturnedToTitle;

	internal IModHelper Helper => _helper;

	/// <summary>房主：现在连着的、能同步的农场帮手。</summary>
	public IReadOnlyCollection<long> Peers => _linked;

	/// <summary>正在等待回复的联机 RPC 数量。</summary>
	public int PendingRpcCount => _waiting.Count;

	/// <summary>供单人实时 QA 模拟联机健康灯状态。</summary>
	public SyncHealthLevel? DemoHealthOverride { get; set; }

	/// <summary>返回当前联机同步健康快照（状态未变时复用缓存，避免每帧分配）。</summary>
	public SyncHealthSnapshot GetSyncHealth()
	{
		const byte ModeSolo = 0;
		const byte ModeWaiting = 1;
		const byte ModeSyncing = 2;
		const byte ModeConnected = 3;

		SyncHealthLevel level;
		byte mode;
		int peerCount;
		int pending;
		int ageSec;
		string? reasonKey = null;

		if (DemoHealthOverride is SyncHealthLevel demo)
		{
			switch (demo)
			{
				case SyncHealthLevel.Green:
					level = SyncHealthLevel.Green;
					mode = ModeConnected;
					peerCount = 1;
					pending = 0;
					ageSec = 1;
					break;
				case SyncHealthLevel.Amber:
					level = SyncHealthLevel.Amber;
					mode = ModeSyncing;
					peerCount = 1;
					pending = 1;
					ageSec = 6;
					break;
				default:
					level = SyncHealthLevel.Gray;
					mode = ModeSolo;
					peerCount = 0;
					pending = 0;
					ageSec = 0;
					break;
			}
		}
		else
		{
			pending = PendingRpcCount;
			ageSec = _lastSyncUtc == DateTime.MinValue
				? 0
				: (int)Math.Clamp((DateTime.UtcNow - _lastSyncUtc).TotalSeconds, 0, 99999);

			if (!Context.IsWorldReady || !Context.IsMultiplayer)
			{
				level = SyncHealthLevel.Gray;
				mode = ModeSolo;
				peerCount = 0;
				ageSec = 0;
			}
			else
			{
				bool linkedSession = (Context.IsMainPlayer && _linked.Count > 0) || (Remote && Linked);
				if (!linkedSession)
				{
					level = SyncHealthLevel.Gray;
					mode = ModeWaiting;
					peerCount = 0;
					reasonKey = Remote && !string.IsNullOrWhiteSpace(LocalOnlyReason) ? LocalOnlyReason : null;
				}
				else
				{
					peerCount = Context.IsMainPlayer ? _linked.Count : 1;
					if (pending > 0 || _consecutiveTimeouts > 0 || _lastSyncUtc == DateTime.MinValue || ageSec > 5)
					{
						level = SyncHealthLevel.Amber;
						mode = ModeSyncing;
					}
					else
					{
						level = SyncHealthLevel.Green;
						mode = ModeConnected;
					}
				}
			}
		}

		var key = (level, mode, peerCount, pending, ageSec, reasonKey);
		if (_cachedHealth != null && key == _cachedHealthKey)
		{
			return _cachedHealth;
		}

		string label;
		string detail;
		switch (mode)
		{
			case ModeConnected:
				label = Tr.Get("sync.connected", "联机同步正常");
				detail = Tr.Get("sync.connectedHint", "已连接 {{peers}} 位同玩农夫，状态实时同步中。", ("peers", peerCount));
				break;
			case ModeSyncing:
				label = Tr.Get("sync.syncing", "同步中 / 重试");
				detail = Tr.Get("sync.syncingHint", "待确认请求 {{pending}} 条，最近同步 {{age}} 秒前。", ("pending", pending), ("age", ageSec));
				break;
			case ModeWaiting:
				label = Tr.Get("sync.waiting", "等待客机 / 本地模式");
				detail = reasonKey ?? Tr.Get("sync.waitingHint", "暂无联机同伴在线，当前由本地记录。");
				break;
			default:
				label = Tr.Get("sync.solo", "单人模式");
				detail = Tr.Get("sync.soloHint", "当前为本地单人模式");
				break;
		}

		_cachedHealthKey = key;
		_cachedHealth = new SyncHealthSnapshot(level, label, detail, peerCount, pending, ageSec);
		return _cachedHealth;
	}

	/// <summary>收到 <paramref name="op"/> 时怎么处理（两边都可以注册：房主处理农场帮手的请求，农场帮手处理落在自己身上的事）。返回值不为 null 时回给对方。</summary>
	public void On<T>(string op, Func<long, T, object?> handler)
	{
		_handlers[op] = (from, json) =>
		{
			T? payload = JsonSerializer.Deserialize<T>(json, Json);
			if (payload == null)
			{
				return null;
			}
			object? result = handler(from, payload);
			return result == null ? null : JsonSerializer.Serialize(result, result.GetType(), Json);
		};
	}

	public void On<T>(string op, Action<long, T> handler) => On<T>(op, (from, p) =>
	{
		handler(from, p);
		return null;
	});

	/// <summary>除了文档以外，房主还要同步的一份状态（今天的心情、聊天）。</summary>
	public void Channel(string key, Func<string> export, Action<string> import) => _channels[key] = (export, import);

	/// <summary>农场帮手：交给房主处理。</summary>
	public void ToHost<T>(string op, T payload)
	{
		if (Linked)
		{
			Send(new Envelope { Op = op, Json = JsonSerializer.Serialize(payload, Json) }, OpType, Game1.MasterPlayer.UniqueMultiplayerID);
		}
	}

	/// <summary>农场帮手：问房主，回话（超时或没连上时为 default）在主线程回调。</summary>
	public void Ask<T, TReply>(string op, T payload, Action<TReply?> reply, int seconds = 20)
	{
		if (!Linked)
		{
			reply(default);
			return;
		}
		string id = $"{Game1.player.UniqueMultiplayerID}-{++_nextId}";
		_waiting[id] = (json => reply(json == null ? default : JsonSerializer.Deserialize<TReply>(json, Json)), Game1.ticks + seconds * 60);
		Send(new Envelope { Op = op, Json = JsonSerializer.Serialize(payload, Json), Id = id }, OpType, Game1.MasterPlayer.UniqueMultiplayerID);
	}

	/// <summary>落在某位农夫身上的事：是这边的农夫就直接做，是连着的农场帮手就发过去在他那边做。返回有没有人处理。</summary>
	public bool ToFarmer<T>(long farmer, string op, T payload)
	{
		string json = JsonSerializer.Serialize(payload, Json);
		if (Game1.player != null && farmer == Game1.player.UniqueMultiplayerID)
		{
			return Handle(farmer, op, json, out _);
		}
		if (Context.IsMainPlayer && _linked.Contains(farmer))
		{
			Send(new Envelope { Op = op, Json = json }, OpType, farmer);
			return true;
		}
		return false;
	}

	/// <summary>房主：这位农夫在另一台电脑上、能收到同步的消息。</summary>
	public bool IsLinkedFarmhand(long farmer) => Context.IsMainPlayer && _linked.Contains(farmer);

	/// <summary>房主：把消息广播给所有已连接的农场帮手（可选跳过某位农夫）。</summary>
	public void Broadcast<T>(string op, T payload, long exceptFarmerId = 0)
	{
		if (!Context.IsMainPlayer || _linked.Count == 0)
		{
			return;
		}
		long[] targets = exceptFarmerId == 0
			? _linked.ToArray()
			: _linked.Where(id => id != exceptFarmerId).ToArray();
		if (targets.Length == 0)
		{
			return;
		}
		Send(new Envelope { Op = op, Json = JsonSerializer.Serialize(payload, Json) }, OpType, targets);
	}

	/// <summary>房主：立刻把指定共享文档的最新内容推给所有已连接的农场帮手（不等 1 秒轮询）。</summary>
	public void PushNow(string docPath)
	{
		if (!Context.IsMainPlayer || _linked.Count == 0 || string.IsNullOrWhiteSpace(docPath) || Game1.newDay)
		{
			return;
		}
		if (_store() is not DocumentStore store || store.Export(docPath) is not string text)
		{
			return;
		}
		long rev = store.Revision(docPath);
		Snapshot snap = new Snapshot { Full = false };
		snap.Docs[docPath] = text;
		_sentRevision[docPath] = rev;
		Send(snap, DocsType, _linked.ToArray());
		_lastSyncUtc = DateTime.UtcNow;
		_lastHeartbeatTick = _ticks;
	}

	// ---------------- 生命周期 ----------------

	/// <summary>进了存档：农场帮手看房主装没装同一版本，装了就打招呼要一份全的。</summary>
	public void OnSaveLoaded()
	{
		Reset();
		if (!Remote)
		{
			return;
		}
		IMultiplayerPeer? host = _helper.Multiplayer.GetConnectedPlayer(Game1.MasterPlayer.UniqueMultiplayerID);
		IMultiplayerPeerMod? mod = host?.GetMod(_modId);
		if (mod == null)
		{
			LocalOnly(Tr.Get("net.noMod", "房主没有装 AI 星露谷，这边的功能只在你自己这里。"));
			return;
		}
		if (mod.Version.ToString() != _version)
		{
			LocalOnly(Tr.Get("net.version", "房主的 AI 星露谷是 {{host}} 版，你的是 {{mine}} 版，版本不一样：这边的功能只在你自己这里。请装成同一版本。", ("host", mod.Version.ToString()), ("mine", _version)));
			return;
		}
		Linked = true;
		Send(new Envelope { Op = HelloType, Json = _version }, HelloType, Game1.MasterPlayer.UniqueMultiplayerID);
		_log.Info($"联机：房主也装着 {_version} 版，全村的事交给房主。");
	}

	public void OnReturnedToTitle()
	{
		Reset();
		ReturnedToTitle?.Invoke();
	}

	public void OnPeerDisconnected(PeerDisconnectedEventArgs e)
	{
		_linked.Remove(e.Peer.PlayerID);
		PeerDisconnected?.Invoke(e.Peer.PlayerID);
	}

	/// <summary>房主：约一秒把改过的发出去；两边：等回话超时。</summary>
	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (_waiting.Count > 0)
		{
			foreach (string id in _waiting.Where(w => Game1.ticks > w.Value.Deadline).Select(w => w.Key).ToList())
			{
				Action<string?> reply = _waiting[id].Reply;
				_waiting.Remove(id);
				_consecutiveTimeouts++;
				reply(null);
			}
		}
		if (!Context.IsMainPlayer || _linked.Count == 0 || ++_ticks % SyncTicks != 0 || Game1.newDay)
		{
			return;
		}
		Snapshot changed = Build(full: false);
		if (changed.Docs.Count > 0 || changed.Channels.Count > 0)
		{
			Send(changed, DocsType, _linked.ToArray());
			_lastSyncUtc = DateTime.UtcNow;
			_lastHeartbeatTick = _ticks;
		}
		else if (_ticks - _lastHeartbeatTick >= HeartbeatTicks)
		{
			Send(new Envelope { Op = PingType, Json = "" }, PingType, _linked.ToArray());
			_lastSyncUtc = DateTime.UtcNow;
			_lastHeartbeatTick = _ticks;
		}
	}

	public void OnMessageReceived(ModMessageReceivedEventArgs e)
	{
		if (e.FromModID != _modId || !Context.IsWorldReady)
		{
			return;
		}
		try
		{
			switch (e.Type)
			{
				case HelloType when Context.IsMainPlayer:
					Greet(e.FromPlayerID, e.ReadAs<Envelope>().Json);
					break;
				case MismatchType when Remote:
					Linked = false;
					LocalOnly(e.ReadAs<Envelope>().Json);
					break;
				case DocsType when Remote && Linked:
					Apply(e.ReadAs<Snapshot>());
					break;
				case PingType when Remote && Linked:
					_lastSyncUtc = DateTime.UtcNow;
					break;
				case OpType when Context.IsMainPlayer ? _linked.Contains(e.FromPlayerID) : Linked:
					Envelope op = e.ReadAs<Envelope>();
					if (Handle(e.FromPlayerID, op.Op, op.Json, out string? reply) && op.Id.Length > 0)
					{
						Send(new Envelope { Op = op.Op, Json = reply ?? "null", Id = op.Id }, ReplyType, e.FromPlayerID);
					}
					break;
				case ReplyType:
					Envelope r = e.ReadAs<Envelope>();
					if (_waiting.Remove(r.Id, out var w))
					{
						_consecutiveTimeouts = 0;
						_lastSyncUtc = DateTime.UtcNow;
						w.Reply(r.Json == "null" ? null : r.Json);
					}
					break;
			}
		}
		catch (Exception ex)
		{
			_log.Warn($"联机：处理 {e.Type} 时出错：{ex.Message}");
		}
	}

	/// <summary>调试：aisv_net [push]。</summary>
	public string Command(string[] args, Func<IEnumerable<string>> extra)
	{
		if (args.Length > 0 && args[0] == "push" && Context.IsMainPlayer)
		{
			_sentRevision.Clear();
			_sentChannel.Clear();
			Send(Build(full: true), DocsType, _linked.ToArray());
			_lastSyncUtc = DateTime.UtcNow;
			_lastHeartbeatTick = _ticks;
			return $"发给了 {_linked.Count} 位农场帮手。";
		}
		List<string> lines = new List<string>
		{
			Context.IsMainPlayer ? $"房主，连着 {_linked.Count} 位：{string.Join("、", _linked.Select(id => Game1.GetPlayer(id)?.Name ?? id.ToString()))}"
				: Remote ? (Linked ? "农场帮手，房主是同一版本，全村的事交给房主。" : "农场帮手，只在本机：" + LocalOnlyReason) : "同一台电脑上的分屏",
			"等回话：" + _waiting.Count
		};
		if (_store() is DocumentStore store)
		{
			lines.AddRange(_shared().Select(p => $"  {p}：{Hash(store.Export(p))}，第 {store.Revision(p)} 版{(_sentRevision.TryGetValue(p, out long r) ? $"（发过第 {r} 版）" : "")}"));
		}
		lines.AddRange(extra());
		return string.Join("\n", lines);
	}

	// ---------------- 内部 ----------------

	private static string Hash(string? text) => text == null ? "（没有）" : Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text))).Substring(0, 8);

	private void Reset()
	{
		Linked = false;
		LocalOnlyReason = null;
		_linked.Clear();
		_sentRevision.Clear();
		_sentChannel.Clear();
		_waiting.Clear();
		_lastSyncUtc = DateTime.MinValue;
		_consecutiveTimeouts = 0;
		_ticks = 0;
		_lastHeartbeatTick = 0;
		_cachedHealth = null;
		_cachedHealthKey = default;
	}

	private void LocalOnly(string reason)
	{
		LocalOnlyReason = reason;
		_log.Warn("联机：" + reason);
		Game1.addHUDMessage(new HUDMessage(reason, HUDMessage.error_type) { timeLeft = 9000 });
	}

	private void Greet(long farmer, string version)
	{
		if (version != _version)
		{
			_log.Warn($"联机：农场帮手 {Game1.GetPlayer(farmer)?.Name} 装的是 {version} 版，房主是 {_version} 版，不同步。");
			Send(new Envelope { Op = MismatchType, Json = Tr.Get("net.version", "房主的 AI 星露谷是 {{host}} 版，你的是 {{mine}} 版，版本不一样：这边的功能只在你自己这里。请装成同一版本。", ("host", _version), ("mine", version)) }, MismatchType, farmer);
			return;
		}
		_linked.Add(farmer);
		Snapshot full = Build(full: true);
		Send(full, DocsType, farmer);
		_lastSyncUtc = DateTime.UtcNow;
		_lastHeartbeatTick = _ticks;
		_log.Info($"联机：{Game1.GetPlayer(farmer)?.Name} 连上了，发了 {full.Docs.Count} 份全村数据。");
	}

	private Snapshot Build(bool full)
	{
		Snapshot s = new Snapshot { Full = full };
		if (_store() is DocumentStore store)
		{
			foreach (string path in _shared())
			{
				long rev = store.Revision(path);
				if (!full && _sentRevision.TryGetValue(path, out long sent) && sent == rev)
				{
					continue;
				}
				if (store.Export(path) is string text)
				{
					s.Docs[path] = text;
				}
				if (!full || !_sentRevision.ContainsKey(path))
				{
					_sentRevision[path] = rev;
				}
			}
		}
		foreach ((string key, (Func<string> export, _)) in _channels)
		{
			string value = export();
			if (full || !_sentChannel.TryGetValue(key, out string? last) || last != value)
			{
				s.Channels[key] = value;
				if (!full || !_sentChannel.ContainsKey(key))
				{
					_sentChannel[key] = value;
				}
			}
		}
		return s;
	}

	private void Apply(Snapshot s)
	{
		if (_store() is DocumentStore store)
		{
			foreach ((string path, string text) in s.Docs)
			{
				store.Import(path, text);
			}
		}
		foreach ((string key, string value) in s.Channels)
		{
			if (_channels.TryGetValue(key, out var c))
			{
				c.Import(value);
			}
		}
		if (s.Full)
		{
			_log.Info($"联机：收到房主的全村数据（{s.Docs.Count} 份）。");
		}
		_lastSyncUtc = DateTime.UtcNow;
		Synced?.Invoke();
	}

	private bool Handle(long from, string op, string json, out string? reply)
	{
		reply = null;
		if (!_handlers.TryGetValue(op, out Func<long, string, string?>? handler))
		{
			_log.Debug($"联机：没人处理 {op}。");
			return false;
		}
		reply = handler(from, json);
		return true;
	}

	private void Send<T>(T message, string type, params long[] to) => _helper.Multiplayer.SendMessage(message, type, new[] { _modId }, to);

	public sealed class Envelope
	{
		public string Op { get; set; } = "";

		public string Json { get; set; } = "";

		public string Id { get; set; } = "";
	}

	public sealed class Snapshot
	{
		public bool Full { get; set; }

		public Dictionary<string, string> Docs { get; set; } = new Dictionary<string, string>();

		public Dictionary<string, string> Channels { get; set; } = new Dictionary<string, string>();
	}
}
