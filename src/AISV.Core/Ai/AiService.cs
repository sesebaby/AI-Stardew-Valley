using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Config;
using AISV.Core.Diagnostics;

namespace AISV.Core.Ai;

public enum NoticeTone
{
	Normal,
	Warning,
	Error
}

/// <summary>要在聊天框里告诉玩家的一句状态（i18n 键）。</summary>
public sealed record AiNotice(string TextKey, NoticeTone Tone);

/// <summary>对话引擎等子系统发 AI 请求用的接口（测试里换成假的）。</summary>
public interface IAiSender
{
	bool UsesServer { get; }

	/// <summary>回复字数上限：设置值（50～2000）。</summary>
	int ReplyChars { get; }

	/// <summary>带进提示词的历史条数上限。</summary>
	int ServerMemoryCap { get; }

	Task<AiResult> SendAsync(ChatRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// 所有 AI 请求的入口：分槽、每天的后台上限、换备用模型、截断后加大上限重试一次。
/// 不在主线程上调用；结果回到调用方自己的线程。
/// </summary>
public sealed record AiFailureNote(string When, string Request, FailureKind Kind, string Message);

public sealed class AiService : IAiSender
{
	public const int ConnectionTestTimeoutSeconds = 30;

	private readonly Func<ModConfig> _config;

	private readonly ChatClient _client;

	private readonly ILog _log;

	private readonly object _lock = new object();

	private int _backgroundToday;

	private int _backgroundSkippedToday;

	private bool _tokenBudgetLoggedToday;

	private bool _dailyLimitLoggedToday;

	private string? _reasoningSeenFor;

	private const int MaxFailureNotes = 6;

	private readonly List<AiFailureNote> _recentFailures = new List<AiFailureNote>();

	private readonly KeyRing _keys = new KeyRing();

	private readonly Dictionary<string, (int Calls, int Failures, double Seconds)> _tallies = new Dictionary<string, (int, int, double)>();

	private readonly TokenLedger _tokens = new TokenLedger();

	private int _succeededToday;

	private int _failedToday;

	private long _tokensToday;

	private long _tokensSession;

	private int _badKeysInLastTest;

	private FailureKind _lastFailure;

	private string _lastFailureMessage = "";

	private DateTime _lastFailureUtc = DateTime.MinValue;

	public AiService(Func<ModConfig> config, ChatClient client, ILog log)
	{
		_config = config;
		_client = client;
		_log = log;
		client.UsageDetailed += (name, prompt, cachedPrompt, completion, total, _) =>
		{
			lock (_lock)
			{
				int resolvedCompletion = Math.Max(completion, Math.Max(0, total - prompt));
				int recordedTotal = total > 0 ? total : prompt + resolvedCompletion;
				_tokens.Add(name, prompt, cachedPrompt, resolvedCompletion);
				_tokensToday += recordedTotal;
				_tokensSession += recordedTotal;
			}
		};
	}

	/// <summary>纯本地网关版不使用远端服务器。</summary>
	public bool UsesServer => false;

	public int ReplyChars
	{
		get
		{
			ModConfig c = _config();
			int configured = Math.Clamp(c.ReplyLength <= 0 ? ModConfig.DefaultReplyCharLimit : c.ReplyLength, 50, 2000);
			return configured;
		}
	}

	public int ServerMemoryCap => 40;

	public int SucceededToday
	{
		get
		{
			lock (_lock)
			{
				return _succeededToday;
			}
		}
	}

	public int FailedToday
	{
		get
		{
			lock (_lock)
			{
				return _failedToday;
			}
		}
	}

	public long TokensToday
	{
		get
		{
			lock (_lock)
			{
				return _tokensToday;
			}
		}
	}

	public long TokensSession
	{
		get
		{
			lock (_lock)
			{
				return _tokensSession;
			}
		}
	}

	/// <summary>今天各类请求用掉的 token，多的在前。</summary>
	public IReadOnlyList<TokenTally> TokensByRequest
	{
		get
		{
			lock (_lock)
			{
				return _tokens.Today();
			}
		}
	}

	public long TokensBaseline
	{
		get
		{
			lock (_lock)
			{
				return _tokens.BaselineTokens;
			}
		}
	}

	public float CacheHitRate
	{
		get
		{
			lock (_lock)
			{
				return _tokens.CacheHitRate;
			}
		}
	}

	public (long Prompt, long Cached, long Completion) TokenTotals
	{
		get
		{
			lock (_lock)
			{
				return (_tokens.TotalPrompt, _tokens.TotalCached, _tokens.TotalCompletion);
			}
		}
	}

	public IReadOnlyList<TierBreakdown> TokensByTier
	{
		get
		{
			lock (_lock)
			{
				return _tokens.Tiers(_config());
			}
		}
	}

	/// <summary>最近几次失败，新的在前。</summary>
	public IReadOnlyList<AiFailureNote> RecentFailures
	{
		get
		{
			lock (_lock)
			{
				return new List<AiFailureNote>(_recentFailures);
			}
		}
	}

	/// <summary>各类请求的次数、失败和平均耗时，次数多的在前。</summary>
	public IReadOnlyList<RequestTally> Tallies
	{
		get
		{
			lock (_lock)
			{
				return _tallies.OrderByDescending(t => t.Value.Calls).Select(t => new RequestTally(t.Key, t.Value.Calls, t.Value.Failures, t.Value.Seconds / Math.Max(1, t.Value.Calls))).ToList();
			}
		}
	}

	private void Tally(string name, bool ok, double seconds)
	{
		lock (_lock)
		{
			(int calls, int failures, double total) = _tallies.GetValueOrDefault(name);
			_tallies[name] = (calls + 1, failures + (ok ? 0 : 1), total + seconds);
		}
	}

	/// <summary>上次连接测试里，有几把密钥不能用才换到能用的。</summary>
	public int BadKeysInLastTest
	{
		get
		{
			lock (_lock)
			{
				return _badKeysInLastTest;
			}
		}
	}

	public FailureKind LastFailure
	{
		get
		{
			lock (_lock)
			{
				return _lastFailure;
			}
		}
	}

	public string LastFailureMessage
	{
		get
		{
			lock (_lock)
			{
				return _lastFailureMessage;
			}
		}
	}

	public (int Used, int Skipped) BackgroundUsage
	{
		get
		{
			lock (_lock)
			{
				return (_backgroundToday, _backgroundSkippedToday);
			}
		}
	}

	/// <summary>每天的后台请求上限。0 = 不限。</summary>
	public int BackgroundDailyLimit => SlotRouter.EffectiveNightlyLimit(_config());

	/// <summary>游戏里新的一天：清当天计数（先记录昨天的用量作对比基准）。</summary>
	public void StartNewDay()
	{
		lock (_lock)
		{
			long yesterday = _tokens.TotalTokens > 0 ? _tokens.TotalTokens : _tokensToday;
			if (yesterday > 0)
			{
				_tokens.BaselineTokens = yesterday;
			}
			_backgroundToday = 0;
			_backgroundSkippedToday = 0;
			_tokenBudgetLoggedToday = false;
			_dailyLimitLoggedToday = false;
			_succeededToday = 0;
			_failedToday = 0;
			_tokensToday = 0;
			_tokens.Clear();
			_noticedToday.Clear();
		}
	}

	/// <summary>测试/调试命令专用：以线程安全且幂等的方式重置并注入今日示例 Token 用量。</summary>
	public void SeedSampleUsage(IReadOnlyList<(string Name, int Prompt, int Cached, int Completion)> entries, long baselineTokens, int? backgroundCountOverride = null)
	{
		lock (_lock)
		{
			_tokens.Clear();
			_tokensSession = Math.Max(0, _tokensSession - _tokensToday);
			_tokensToday = 0;
			_succeededToday = 0;
			_backgroundToday = 0;
			_backgroundSkippedToday = 0;
			_tokenBudgetLoggedToday = false;
			_dailyLimitLoggedToday = false;

			long addedTokens = 0;
			int addedCalls = 0;
			int addedBg = 0;
			if (entries != null)
			{
				foreach ((string name, int prompt, int cached, int completion) in entries)
				{
					int p = Math.Max(0, prompt);
					int c = Math.Max(0, cached);
					int comp = Math.Max(0, completion);
					_tokens.Add(name, p, c, comp);
					addedTokens += p + comp;
					addedCalls++;
					if (SlotRouter.Classify(name) == AiSlot.Background)
					{
						addedBg++;
					}
				}
			}
			_tokens.BaselineTokens = Math.Max(0, baselineTokens);
			_tokensToday = addedTokens;
			_tokensSession += addedTokens;
			_succeededToday = addedCalls;
			_backgroundToday = backgroundCountOverride.HasValue ? Math.Max(0, backgroundCountOverride.Value) : addedBg;
		}
	}

	public async Task<AiResult> SendAsync(ChatRequest request, CancellationToken cancellationToken = default)
	{
		ModConfig config = _config();
		if (!config.AiOn)
		{
			return AiResult.Fail(FailureKind.Disabled);
		}
		bool server = UsesServer;
		AiSlot slot = SlotRouter.Classify(request.Name);
		if (slot == AiSlot.Background && !TryTakeBackgroundSlot(request.Name))
		{
			return AiResult.Fail(FailureKind.SkippedDailyLimit, "background daily limit");
		}
		IReadOnlyList<string> models = SlotRouter.TierModels(config, SlotRouter.ClassifyTier(request.Name, config), slot, server);
		if (models.Count == 0)
		{
			RecordFailure(FailureKind.ModelNotFound, "no model configured", request.Name);
			return AiResult.Fail(FailureKind.ModelNotFound, "no model configured");
		}
		string reasoningKey = server ? "server|" + SlotRouter.ServerDialogueAlias : "own|" + config.CustomLlmBaseUrl + "|" + models[0];
		int maxTokens = TokenBudget.ForRequest(request.MaxOutputTokens, config.ReplyTokenCap, string.Equals(_reasoningSeenFor, reasoningKey, StringComparison.OrdinalIgnoreCase), request.Name);
		bool connectionTest = TokenBudget.IsConnectionTest(maxTokens, request.Name);
		// 连接测试固定 30 秒（不受设置影响）。
		int attemptTimeout = connectionTest ? ConnectionTestTimeoutSeconds : SlotRouter.TimeoutSeconds(config, slot);
		int totalBudget = connectionTest ? attemptTimeout : SlotRouter.TotalBudgetSeconds(config, slot);
		string? effort = SlotRouter.ReasoningEffort(config, slot);
		Stopwatch elapsed = Stopwatch.StartNew();
		AiResult? last = null;
		int spareKeys = server ? 0 : KeyRing.Split(config.CustomLlmApiKey).Count - 1;
		int badKeys = 0;
		for (int i = 0; i < models.Count; i++)
		{
			int remaining = totalBudget - (int)elapsed.Elapsed.TotalSeconds;
			if (i > 0 && remaining < 8)
			{
				_log.Debug($"{request.Name}：剩下的时间不够再试备用模型 {models[i]}。");
				break;
			}
			ChatEndpoint endpoint = Endpoint(config, server, slot, models[i], effort, request.Name);
			int timeout = Math.Max(5, Math.Min(attemptTimeout, remaining));
			last = await SendWithTruncationRetryAsync(endpoint, request with { MaxOutputTokens = maxTokens }, timeout, config, reasoningKey, connectionTest, cancellationToken).ConfigureAwait(false);
			if (last.Ok)
			{
				if (i > 0)
				{
					_log.Info($"{request.Name} 由备用模型 {models[i]} 回答。");
				}
				lock (_lock)
				{
					_succeededToday++;
					if (connectionTest)
					{
						_badKeysInLastTest = badKeys;
					}
				}
				NoteGateway(FailureKind.None);
				Tally(request.Name, true, elapsed.Elapsed.TotalSeconds);
				return last;
			}
			if (spareKeys > 0 && !cancellationToken.IsCancellationRequested && KeyRing.WorthSwitching(last.Failure))
			{
				spareKeys--;
				_keys.MoveOff(config.CustomLlmApiKey, endpoint.ApiKey);
				if (connectionTest)
				{
					badKeys++;
				}
				_log.Warn($"{request.Name}：这把密钥用不了（{last.Failure}），换下一把。");
				i--;
				continue;
			}
			if (cancellationToken.IsCancellationRequested || connectionTest || !SlotRouter.ShouldTryFallback(last.Failure))
			{
				break;
			}
			if (i + 1 < models.Count)
			{
				_log.Warn($"{request.Name}：模型 {models[i]} 失败（{last.Failure}），换备用模型 {models[i + 1]}。");
			}
		}
		if (last != null)
		{
			if (last.Failure != FailureKind.Cancelled)
			{
				Tally(request.Name, false, elapsed.Elapsed.TotalSeconds);
			}
			NoteGateway(last.Failure);
			if (last.Failure != FailureKind.Cancelled)
			{
				RecordFailure(last.Failure, last.Message, request.Name);
			}
		}
		return last ?? AiResult.Fail(FailureKind.Other);
	}

	/// <summary>网关连续 3 次连不上后，60 秒内当作离线（对话直接用游戏原来的台词，不让玩家干等）；成功一次就恢复。</summary>
	public bool IsGatewayOffline
	{
		get
		{
			lock (_lock)
			{
				return _networkFailures >= GatewayFailureThreshold && DateTime.UtcNow < _gatewayRetryAt;
			}
		}
	}

	private const int GatewayFailureThreshold = 3;

	private static readonly TimeSpan GatewayCooldown = TimeSpan.FromSeconds(60);

	private int _networkFailures;

	private DateTime _gatewayRetryAt = DateTime.MinValue;

	/// <summary>只有成功才清零；已经离线时不重新计时。</summary>
	private void NoteGateway(FailureKind failure)
	{
		bool wentOffline = false;
		lock (_lock)
		{
			if (failure == FailureKind.Network)
			{
				_networkFailures++;
				if (_networkFailures >= GatewayFailureThreshold && DateTime.UtcNow >= _gatewayRetryAt)
				{
					_gatewayRetryAt = DateTime.UtcNow + GatewayCooldown;
					wentOffline = true;
				}
			}
			else if (failure == FailureKind.None)
			{
				_networkFailures = 0;
				_gatewayRetryAt = DateTime.MinValue;
			}
		}
		if (wentOffline)
		{
			_log.Warn("连不上 AI 网关，60 秒内村民改说游戏原来的台词。");
			Notify("gateway_offline", "status.gatewayOffline", NoticeTone.Error);
		}
	}

	// ---- 给玩家的状态提示（聊天框里一行，每种每天一次）----

	private readonly List<AiNotice> _notices = new List<AiNotice>();

	private readonly HashSet<string> _noticedToday = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>取走还没显示的提示（主线程显示）。</summary>
	public IReadOnlyList<AiNotice> TakeNotices()
	{
		lock (_lock)
		{
			AiNotice[] list = _notices.ToArray();
			_notices.Clear();
			return list;
		}
	}

	private void Notify(string onceKey, string textKey, NoticeTone tone)
	{
		lock (_lock)
		{
			if (_noticedToday.Add(onceKey))
			{
				_notices.Add(new AiNotice(textKey, tone));
			}
		}
	}

	/// <summary>
	/// 现在能不能用 AI 说话：总开关关了、自己的网关没填地址或模型、网关离线中，都算不能。
	/// </summary>
	public bool IsDialogueUnavailable()
	{
		ModConfig config = _config();
		if (!config.AiOn)
		{
			return true;
		}
		if (!UsesServer && (string.IsNullOrWhiteSpace(config.CustomLlmBaseUrl) || string.IsNullOrWhiteSpace(config.CustomLlmModel)))
		{
			return true;
		}
		return NeedsLogin || IsGatewayOffline;
	}

	public bool NeedsLogin => false;

	public bool AskLoginIfNeeded(bool playerAsked = false) => false;

	/// <summary>最后一次失败的时间（UTC）。</summary>
	public DateTime LastFailureUtc
	{
		get
		{
			lock (_lock)
			{
				return _lastFailureUtc;
			}
		}
	}

	/// <summary>从某个时间起有没有失败过（含网关离线）：失败时退回游戏原来的台词。</summary>
	public bool FailedSince(DateTime sinceUtc)
	{
		lock (_lock)
		{
			return _lastFailureUtc >= sinceUtc || (_networkFailures >= GatewayFailureThreshold && DateTime.UtcNow < _gatewayRetryAt);
		}
	}

	private ChatEndpoint Endpoint(ModConfig config, bool server, AiSlot slot, string model, string? effort, string requestName)
	{
		if (!server)
		{
			return new ChatEndpoint(config.CustomLlmBaseUrl ?? "", _keys.Current(config.CustomLlmApiKey), model, effort, config.CustomLlmSupportsSystemPrompt, IsServer: false);
		}
		throw new InvalidOperationException("这个版本只用自己的 AI 网关。");
	}

	private async Task<AiResult> SendWithTruncationRetryAsync(ChatEndpoint endpoint, ChatRequest request, int timeout, ModConfig config, string reasoningKey, bool connectionTest, CancellationToken ct)
	{
		AiResult first = await _client.SendAsync(endpoint, request, timeout, isRetry: false, ct).ConfigureAwait(false);
		NoteReasoning(first, reasoningKey);
		if (!first.WasTruncated)
		{
			return first;
		}
		if (connectionTest)
		{
			return string.IsNullOrWhiteSpace(first.PartialText) ? first : AiResult.Success(first.PartialText);
		}
		int retryTokens = TokenBudget.ForRetry(request.MaxOutputTokens, config.ReplyTokenCap, request.Name);
		if (retryTokens <= request.MaxOutputTokens)
		{
			_log.Warn($"{request.Name} 在 {request.MaxOutputTokens} 个输出 token 处被截断，已经是上限，不再重试。经常这样的话调高 LlmResponseTokenBudget。");
			return AiResult.Fail(FailureKind.OutputTruncated, null, first.UsedReasoning);
		}
		_log.Info($"{request.Name} 在 {request.MaxOutputTokens} 个输出 token 处被截断，用 {retryTokens} 重试一次。");
		AiResult second = await _client.SendAsync(endpoint, request with { MaxOutputTokens = retryTokens }, timeout, isRetry: true, ct).ConfigureAwait(false);
		NoteReasoning(second, reasoningKey);
		if (!second.WasTruncated)
		{
			return second;
		}
		_log.Warn($"{request.Name} 在 {retryTokens} 个输出 token 处又被截断，放弃。");
		return AiResult.Fail(FailureKind.OutputTruncated, null, second.UsedReasoning);
	}

	private void NoteReasoning(AiResult result, string key)
	{
		if (result.UsedReasoning && !string.Equals(_reasoningSeenFor, key, StringComparison.OrdinalIgnoreCase))
		{
			_reasoningSeenFor = key;
			_log.Debug("模型这次有思考过程，之后的请求给输出上限多留余量。");
		}
	}

	/// <summary>后台每天上限与每日 Token 预算：到了以后只放行必需的请求。</summary>
	private bool TryTakeBackgroundSlot(string requestName)
	{
		int limit = BackgroundDailyLimit;
		bool essential = SlotRouter.IsEssential(requestName);
		lock (_lock)
		{
			int tokenBudget = _config().DailyTokenBudget;
			if (!essential && tokenBudget > 0 && _tokensToday >= tokenBudget)
			{
				_backgroundSkippedToday++;
				if (!_tokenBudgetLoggedToday)
				{
					_tokenBudgetLoggedToday = true;
					_log.Info($"今天的 Token 消耗已达到每日预算（{tokenBudget}），暂停非关键后台生成。");
				}
				_log.Trace("跳过后台请求 " + requestName + "（每日 Token 预算）。");
				return false;
			}
			if (limit > 0 && _backgroundToday >= limit && !essential)
			{
				_backgroundSkippedToday++;
				if (!_dailyLimitLoggedToday)
				{
					_dailyLimitLoggedToday = true;
					_log.Info($"今天的后台 AI 请求到了上限（{limit}），剩下的时间只发必需的。");
				}
				_log.Trace("跳过后台请求 " + requestName + "（每日上限）。");
				return false;
			}
			_backgroundToday++;
			return true;
		}
	}

	private void RecordFailure(FailureKind failure, string message, string request = "")
	{
		lock (_lock)
		{
			_recentFailures.Insert(0, new AiFailureNote(DateTime.Now.ToString("HH:mm"), request, failure, message));
			if (_recentFailures.Count > MaxFailureNotes)
			{
				_recentFailures.RemoveAt(_recentFailures.Count - 1);
			}
			_failedToday++;
			_lastFailureUtc = DateTime.UtcNow;
			_lastFailure = failure;
			_lastFailureMessage = message;
		}
	}
}
