using System;
using System.Collections.Generic;

namespace AISV.Core.Fashion;

/// <summary>风尚与影像模块联机信道与 RPC 操作名常量（M1–M5 统一契约）。</summary>
public static class FashionNetOps
{
	public const string StateChannel = "fashion.state";

	public const string StatePushOp = "fashion.state_push";

	public const string DesertMakeoverOp = "fashion.desert_makeover";

	public const string EntityHatOp = "fashion.entity_hat";

	public const string ReturnBorrowedOp = "fashion.return_borrowed";

	public const string PhotoUploadOp = "fashion.photo_upload";

	public const string PhotoChunkReqOp = "fashion.photo_chunk_req";

	public const string PhotoChunkPushOp = "fashion.photo_chunk_push";

	public const string ExhibitVoteOp = "fashion.exhibit_vote";

	public const string MasqueradeEnterOp = "fashion.masquerade_enter";

	public const string QuizClaimOp = "fashion.quiz_claim";

	public const string VoucherSpendOp = "fashion.voucher_spend";

	public const string NoticeOp = "fashion.notice";

	/// <summary>PNG 分片单片原始字节上限（8 KB），避免 Envelope 二次转义后超包体积。</summary>
	public const int MaxPhotoChunkRawBytes = 8192;
}

/// <summary>居民当日自主换装轻量同步条目。</summary>
public sealed class NpcDailyOutfitDto
{
	public string NpcName { get; set; } = "";

	public string HatId { get; set; } = "";

	public string HatName { get; set; } = "";

	public string ShirtId { get; set; } = "";

	public string ShirtName { get; set; } = "";

	public string ShirtColorHex { get; set; } = "";

	public string PantsId { get; set; } = "";

	public string PantsName { get; set; } = "";

	public string PantsColorHex { get; set; } = "";

	public string StyleTag { get; set; } = "";

	public string Reason { get; set; } = "";

	public string BorrowedFrom { get; set; } = "";

	public int TotalDay { get; set; }
}

/// <summary>居民互借衣橱同步条目（带 CAS 版本号）。</summary>
public sealed class NpcBorrowPairDto
{
	public string PairId { get; set; } = "";

	public string OwnerNpc { get; set; } = "";

	public string BorrowerNpc { get; set; } = "";

	public string ItemId { get; set; } = "";

	public string ItemName { get; set; } = "";

	public long Version { get; set; }

	public bool Returned { get; set; }

	public long ReturnedByFarmerId { get; set; }
}

/// <summary>酒馆换装舞会登台走秀参与者（NPC 或农夫）。</summary>
public sealed class MasqueradeActorDto
{
	public string ActorId { get; set; } = "";

	public string DisplayName { get; set; } = "";

	public bool IsFarmer { get; set; }

	public long FarmerId { get; set; }

	public string OutfitSummary { get; set; } = "";

	public string HatId { get; set; } = "";

	public string ShirtId { get; set; } = "";

	public string ShirtName { get; set; } = "";

	public string ShirtColorHex { get; set; } = "";

	public string PantsId { get; set; } = "";

	public string PantsName { get; set; } = "";

	public string PantsColorHex { get; set; } = "";

	public int QueueOrder { get; set; }
}

/// <summary>酒馆换装舞会评委评分与排名。</summary>
public sealed class MasqueradeScoreDto
{
	public string ActorId { get; set; } = "";

	public string DisplayName { get; set; } = "";

	public bool IsFarmer { get; set; }

	public long FarmerId { get; set; }

	public int Score { get; set; }

	public int Rank { get; set; }

	public string JudgeComment { get; set; } = "";
}

/// <summary>
/// 房主通过 fashion.state Channel 同步给所有联机同伴的轻量只读总快照。
/// 注意：严禁塞入相册大列表（相册元数据走 DocumentStore，PNG 走分片 RPC）。
/// </summary>
public sealed class FashionStateSnapshot
{
	public long Revision { get; set; }

	public List<string> BeachLockedNpcs { get; set; } = new();

	public List<NpcDailyOutfitDto> DailyOutfits { get; set; } = new();

	public List<NpcBorrowPairDto> BorrowedPairs { get; set; } = new();

	public Dictionary<string, int> ExhibitVotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	public Dictionary<long, int> SaloonVouchersByFarmer { get; set; } = new();

	public long SaloonVoucherEpoch { get; set; }

	public bool MasqueradeActive { get; set; }

	public string MasqueradeThemeId { get; set; } = "";

	public string MasqueradeTheme { get; set; } = "";

	public string MasqueradeVenue { get; set; } = "";

	public int MasqueradeAnchorX { get; set; }

	public int MasqueradeAnchorY { get; set; }

	public string MasqueradePhase { get; set; } = "";

	public List<MasqueradeActorDto> MasqueradeActors { get; set; } = new();

	public List<string> MasqueradeActiveJudges { get; set; } = new();

	public List<MasqueradeScoreDto> MasqueradeScores { get; set; } = new();

	public bool CurfewCleared { get; set; }
}

/// <summary>客机完成沙漠节换装后上报房主写入共享事件账本、八卦与群聊。</summary>
public sealed record DesertMakeoverReport(
	long FarmerId,
	string FarmerName,
	int Year,
	int Day,
	string Season,
	string StylistNpc,
	string ThemeId,
	string OutfitSummary,
	string AiComment,
	string ActionId = "");

/// <summary>客机给马/宠物/海胆/外星人稻草人戴帽后上报房主写入共享八卦与群聊。</summary>
public sealed record EntityHatReport(
	long FarmerId,
	string FarmerName,
	int TotalDay,
	string LocationName,
	string EntityKind,
	string EntityKey,
	string EntityDisplayName,
	string HatId,
	string HatName,
	string ActionId = "");

/// <summary>客机顺路替居民归还借来服饰的 CAS 请求。</summary>
public sealed record BorrowReturnRequest(
	long FarmerId,
	string FarmerName,
	string PairId,
	long ExpectedVersion,
	string ActionId = "");

/// <summary>房主仲裁互借还衣 CAS 锁的回执。</summary>
public sealed record BorrowReturnReply(
	bool Ok,
	long NewVersion,
	bool AlreadyReturned,
	string Message,
	string OwnerNpc = "",
	string BorrowerNpc = "",
	int FriendshipBonus = 0);

/// <summary>客机向房主按需请求照片 PNG 分片。</summary>
public sealed record PhotoChunkRequest(
	long FarmerId,
	string PhotoId,
	string FileName,
	int StartChunkIndex = 0);

/// <summary>8 KB 原始字节级别的 PNG 分片传输包（带整图 Sha256 校验）。</summary>
public sealed record PhotoChunkPacket(
	string PhotoId,
	string FileName,
	int ChunkIndex,
	int TotalChunks,
	int TotalBytes,
	string Sha256,
	string DataBase64);

/// <summary>海莉季度摄影展点赞投票请求。</summary>
public sealed record ExhibitVoteRequest(
	long FarmerId,
	string FarmerName,
	string SeasonKey,
	string PhotoId,
	string ActionId = "");

/// <summary>海莉季度摄影展投票回执。</summary>
public sealed record ExhibitVoteReply(
	bool Ok,
	bool Duplicate,
	int TotalVotes,
	string Message);

/// <summary>客机登台参加酒馆换装舞会走秀 PK 请求。</summary>
public sealed record MasqueradeEnterRequest(
	long FarmerId,
	string FarmerName,
	string OutfitSummary,
	string HatId,
	string ActionId = "");

/// <summary>酒馆换装舞会登台队列回执。</summary>
public sealed record MasqueradeEnterReply(
	bool Ok,
	int QueuePosition,
	string Message);

/// <summary>「看衣猜人」答题领奖（酒账核销或记抵用券）请求。</summary>
public sealed record QuizClaimRequest(
	long FarmerId,
	string FarmerName,
	int TotalDay,
	int CorrectCount,
	int RewardAmount,
	string SettlementId);

/// <summary>「看衣猜人」领奖核销回执。</summary>
public sealed record QuizClaimReply(
	bool Ok,
	bool Duplicate,
	int PaidDownTab,
	int AddedVoucher,
	int CurrentVoucher,
	string Message);

/// <summary>客机在星落餐吧消费时异步核销酒馆抵用券的幂等请求。</summary>
public sealed record VoucherSpendRequest(
	long FarmerId,
	string FarmerName,
	int RequestedAmount,
	string SettlementId,
	long ClientEpoch);

/// <summary>房主核销酒馆抵用券的回执（供客机校正本地缓存）。</summary>
public sealed record VoucherSpendReply(
	bool Ok,
	bool Duplicate,
	int ApprovedAmount,
	int RemainingVoucher,
	long ServerEpoch,
	string Message);

/// <summary>风尚模块轻量定向/广播提示消息。</summary>
public sealed record FashionNotice(
	string Kind,
	string Message,
	string TargetId = "",
	long FarmerId = 0,
	string ActionId = "",
	string SoundName = "");

/// <summary>
/// 纯 Core 固定上限（默认 128 条）FIFO 幂等去重账本，房主与客机通用。
/// </summary>
public sealed class IdempotencyLedger
{
	public const int DefaultCapacity = 128;

	private readonly object _sync = new();

	private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

	private readonly Queue<string> _order = new();

	public IdempotencyLedger(int capacity = DefaultCapacity)
	{
		Capacity = Math.Max(1, capacity);
	}

	public int Capacity { get; }

	public int Count
	{
		get
		{
			lock (_sync)
			{
				return _seen.Count;
			}
		}
	}

	public bool Contains(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}
		lock (_sync)
		{
			return _seen.Contains(key.Trim());
		}
	}

	/// <summary>
	/// 尝试登记一条幂等键：首次见到返回 true 并入队（超出上限时淘汰最旧键）；
	/// 已存在或键为空白时返回 false。
	/// </summary>
	public bool TryRecord(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}
		string normalized = key.Trim();
		lock (_sync)
		{
			if (!_seen.Add(normalized))
			{
				return false;
			}
			_order.Enqueue(normalized);
			while (_order.Count > Capacity)
			{
				string oldest = _order.Dequeue();
				_seen.Remove(oldest);
			}
			return true;
		}
	}

	public void Clear()
	{
		lock (_sync)
		{
			_seen.Clear();
			_order.Clear();
		}
	}

	public IReadOnlyList<string> Snapshot()
	{
		lock (_sync)
		{
			return _order.ToArray();
		}
	}
}
