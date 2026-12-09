namespace AISV.Core.Ai;

/// <summary>一次 AI 请求为什么没拿到正文。决定要不要换备用模型、给玩家看哪句话。</summary>
public enum FailureKind
{
	None,
	MissingApiKey,
	InvalidApiKey,
	PermissionDenied,
	PaymentRequired,
	ModelNotFound,
	ModelRetired,
	BadRequest,
	ContextTooLong,
	OutputTruncated,
	ContentFiltered,
	RateLimit,
	HighDemand,
	ServerError,
	ServiceUnavailable,
	Timeout,
	Network,
	Other,
	Cancelled,

	/// <summary>AI 服务商额度或余额不足。</summary>
	QuotaExhausted,

	/// <summary>设置里关掉了 AI（EnableAiFeatures = false）。</summary>
	Disabled,

	/// <summary>本机的每日后台上限到了，这个请求没发。</summary>
	SkippedDailyLimit
}
