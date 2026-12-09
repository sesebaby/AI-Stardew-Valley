using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Fashion;
using AISV.Core.Text;
using AISV.Game.Net;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Fashion;

/// <summary>
/// 风尚与影像模块统一联机通信底座（M1–M4 共用）：
/// <list type="bullet">
/// <item>房主权威（含同机分屏 P2，<see cref="IsHostAuthority"/>）本地直调房主处理器，跳过 RPC；</item>
/// <item>远端已连接客机走 <see cref="NetSync.Ask{T,TReply}"/> / <see cref="NetSync.ToHost{T}"/>；</item>
/// <item>远端未连接客机显式返回友好本地化提示，绝不静默丢弃写操作；</item>
/// <item>通过 <c>fashion.state</c> Channel 与即时推送同步轻量状态（严禁塞入相册大列表）；</item>
/// <item>内置 <see cref="IdempotencyLedger"/> 幂等防重与全局单路限流（8 KB 原始字节/片，每 4 tick 发 1 片）PNG 推送队列。</item>
/// </list>
/// </summary>
public sealed class FashionNetService
{
	/// <summary>全局单路 PNG 分片推送间隔（每 4 tick 发送 1 片，≈ 15 片/秒 ≈ 120 KB/s）。</summary>
	public const int PhotoChunkIntervalTicks = 4;

	/// <summary>待发 PNG 分片队列上限，防止多客机并发请求造成内存暴涨。</summary>
	public const int MaxQueuedPhotoChunks = 512;

	private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

	private sealed record QueuedPhotoChunk(long TargetPeerId, bool ToHost, PhotoChunkPacket Packet);

	private readonly NetSync _net;
	private readonly Func<ModConfig> _config;
	private readonly ILog _log;

	private readonly IdempotencyLedger _idempotency = new(IdempotencyLedger.DefaultCapacity);
	private readonly IdempotencyLedger _noticeIdempotency = new(IdempotencyLedger.DefaultCapacity);
	private readonly Queue<QueuedPhotoChunk> _outboundPhotoQueue = new();

	private FashionStateSnapshot _hostState = new();
	private FashionStateSnapshot? _remoteState;
	private long _requestEpoch;
	private long _sessionEpoch;
	private long _serverVoucherEpoch = 1;
	private int _photoTickCounter;
	private bool _hostBroadcastPending;
	private bool _wired;

	public FashionNetService(NetSync net, Func<ModConfig> config, ILog? log = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log ?? NullLog.Instance;
		Wire();
	}

	/// <summary>房主或同机分屏 P2（与房主共享内存，本地直调房主权威逻辑，跳过 RPC）。</summary>
	public bool IsHostAuthority => Context.IsOnHostComputer;

	/// <summary>远端客机且已与同版本房主建立同步连接。</summary>
	public bool IsRemoteLinked => NetSync.Remote && _net.Linked;

	/// <summary>远端客机但房主未装本模组或版本不一致，必须显式拒绝写操作。</summary>
	public bool IsRemoteUnlinked => NetSync.Remote && !_net.Linked;

	/// <summary>风尚模块当前是否具备可用联机/本地写权限。</summary>
	public bool CanCoopFashion => _config().ModOn && _config().EnableFashionEcosystem && (IsHostAuthority || IsRemoteLinked);

	/// <summary>房主侧当前轻量快照（主机权威）。</summary>
	public FashionStateSnapshot HostState => _hostState;

	/// <summary>远端客机最近一次同步到的只读快照。</summary>
	public FashionStateSnapshot? RemoteState => _remoteState;

	/// <summary>供测试与子模块查询的幂等防重账本。</summary>
	public IdempotencyLedger Idempotency => _idempotency;

	/// <summary>当前待发送 PNG 分片数量。</summary>
	public int PendingPhotoChunkCount => _outboundPhotoQueue.Count;

	/// <summary>可选：由各子模块挂载的房主权威快照构建器（未挂载时导出内部 <see cref="HostState"/>）。</summary>
	public Func<FashionStateSnapshot>? BuildHostSnapshot { get; set; }

	// ---------------- M1–M4 统一 RPC 钩子事件/委托 ----------------

	/// <summary>M1：房主收到沙漠节换装上报（参数：发起农夫 ID、上报载荷）。</summary>
	public Action<long, DesertMakeoverReport>? OnHostDesertMakeover { get; set; }

	/// <summary>M2：房主收到给马/宠物/海胆/稻草人戴帽上报。</summary>
	public Action<long, EntityHatReport>? OnHostEntityHat { get; set; }

	/// <summary>M2：房主仲裁居民互借还衣 CAS 锁请求。</summary>
	public Func<long, BorrowReturnRequest, BorrowReturnReply>? OnHostReturnBorrowed { get; set; }

	/// <summary>M3：房主收到客机上传的照片 PNG 分片。</summary>
	public Action<long, PhotoChunkPacket>? OnHostPhotoUpload { get; set; }

	/// <summary>M3：房主收到客机按需拉取照片 PNG 分片的请求。</summary>
	public Action<long, PhotoChunkRequest>? OnHostPhotoChunkReq { get; set; }

	/// <summary>M3：客机收到房主推送的一片照片 PNG 分片。</summary>
	public Action<PhotoChunkPacket>? OnClientPhotoChunkPush { get; set; }

	/// <summary>M3：房主仲裁海莉季度摄影展点赞投票。</summary>
	public Func<long, ExhibitVoteRequest, ExhibitVoteReply>? OnHostExhibitVote { get; set; }

	/// <summary>M4：房主仲裁星落餐吧换装舞会登台排队请求。</summary>
	public Func<long, MasqueradeEnterRequest, MasqueradeEnterReply>? OnHostMasqueradeEnter { get; set; }

	/// <summary>M4：房主仲裁「看衣猜人」领奖与酒馆抵用券/酒账核销请求。</summary>
	public Func<long, QuizClaimRequest, QuizClaimReply>? OnHostQuizClaim { get; set; }

	/// <summary>M4：房主仲裁客机酒馆消费抵用券异步核销请求。</summary>
	public Func<long, VoucherSpendRequest, VoucherSpendReply>? OnHostVoucherSpend { get; set; }

	/// <summary>本机收到风尚模块轻量通知（定向或广播）。</summary>
	public Action<FashionNotice>? OnFashionNotice { get; set; }

	/// <summary>远端客机应用最新 <see cref="FashionStateSnapshot"/> 后触发（供 UI 与渲染层刷新）。</summary>
	public Action<FashionStateSnapshot>? OnRemoteSnapshotApplied { get; set; }

	/// <summary>联机同伴离线时触发，用于清理舞会排队与待发 PNG 分片。</summary>
	public event Action<long>? OnPeerDisconnected;

	// ---------------- 接线与生命周期 ----------------

	public void Wire()
	{
		if (_wired)
		{
			return;
		}
		_wired = true;

		_net.On<DesertMakeoverReport>(FashionNetOps.DesertMakeoverOp, (from, report) =>
		{
			if (Context.IsMainPlayer)
			{
				DispatchHostDesertMakeover(from, report);
			}
			return null;
		});

		_net.On<EntityHatReport>(FashionNetOps.EntityHatOp, (from, report) =>
		{
			if (Context.IsMainPlayer)
			{
				DispatchHostEntityHat(from, report);
			}
			return null;
		});

		_net.On<BorrowReturnRequest>(FashionNetOps.ReturnBorrowedOp, (from, req) =>
			Context.IsMainPlayer ? DispatchHostReturnBorrowed(from, req) : null);

		_net.On<PhotoChunkPacket>(FashionNetOps.PhotoUploadOp, (from, packet) =>
		{
			if (Context.IsMainPlayer)
			{
				DispatchHostPhotoUpload(from, packet);
			}
			return null;
		});

		_net.On<PhotoChunkRequest>(FashionNetOps.PhotoChunkReqOp, (from, req) =>
		{
			if (Context.IsMainPlayer)
			{
				DispatchHostPhotoChunkReq(from, req);
			}
			return null;
		});

		_net.On<PhotoChunkPacket>(FashionNetOps.PhotoChunkPushOp, (_, packet) =>
		{
			if (packet != null)
			{
				SafeInvoke(() => OnClientPhotoChunkPush?.Invoke(packet), "处理照片分片推送");
			}
			return null;
		});

		_net.On<ExhibitVoteRequest>(FashionNetOps.ExhibitVoteOp, (from, req) =>
			Context.IsMainPlayer ? DispatchHostExhibitVote(from, req) : null);

		_net.On<MasqueradeEnterRequest>(FashionNetOps.MasqueradeEnterOp, (from, req) =>
			Context.IsMainPlayer ? DispatchHostMasqueradeEnter(from, req) : null);

		_net.On<QuizClaimRequest>(FashionNetOps.QuizClaimOp, (from, req) =>
			Context.IsMainPlayer ? DispatchHostQuizClaim(from, req) : null);

		_net.On<VoucherSpendRequest>(FashionNetOps.VoucherSpendOp, (from, req) =>
			Context.IsMainPlayer ? DispatchHostVoucherSpend(from, req) : null);

		_net.On<FashionNotice>(FashionNetOps.NoticeOp, (_, notice) =>
		{
			ApplyFashionNotice(notice);
			return null;
		});

		_net.On<FashionStateSnapshot>(FashionNetOps.StatePushOp, (_, snap) =>
		{
			ApplyRemoteSnapshot(snap);
			return null;
		});

		_net.Channel(FashionNetOps.StateChannel, ExportSnapshot, ImportSnapshot);
		_net.PeerDisconnected += HandlePeerDisconnected;
		_net.ReturnedToTitle += OnReturnedToTitle;
	}

	/// <summary>每帧调用：驱动房主延迟快照补发与全局单路限流（每 4 tick 推 1 片 ≤8 KB）PNG 分片队列；队列为空时零堆分配。</summary>
	public void OnUpdateTicked()
	{
		if (Context.IsOnHostComputer && !Context.IsMainPlayer)
		{
			return;
		}
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (_hostBroadcastPending && Context.IsMainPlayer)
		{
			_hostBroadcastPending = false;
			BroadcastStateSnapshot();
		}
		if (_outboundPhotoQueue.Count == 0)
		{
			return;
		}
		if (++_photoTickCounter < PhotoChunkIntervalTicks)
		{
			return;
		}
		_photoTickCounter = 0;

		while (_outboundPhotoQueue.Count > 0)
		{
			QueuedPhotoChunk next = _outboundPhotoQueue.Dequeue();
			if (next.ToHost)
			{
				if (_net.Linked)
				{
					_net.ToHost(FashionNetOps.PhotoUploadOp, next.Packet);
				}
				return;
			}

			if (Context.IsMainPlayer && _net.IsLinkedFarmhand(next.TargetPeerId))
			{
				_net.ToFarmer(next.TargetPeerId, FashionNetOps.PhotoChunkPushOp, next.Packet);
				return;
			}
			// 目标客机已离线或无效时跳过并继续取下一片，避免浪费 4 tick 发送窗口。
		}
	}

	public void OnDayEnding()
	{
		_requestEpoch++;
		_photoTickCounter = 0;
		_outboundPhotoQueue.Clear();
	}

	public void OnReturnedToTitle()
	{
		_requestEpoch++;
		_sessionEpoch++;
		_serverVoucherEpoch = 1;
		_photoTickCounter = 0;
		_hostBroadcastPending = false;
		_outboundPhotoQueue.Clear();
		_idempotency.Clear();
		_noticeIdempotency.Clear();
		_hostState = new FashionStateSnapshot();
		_remoteState = null;
	}

	/// <summary>显式处理同伴离线（也可由 <see cref="NetSync.PeerDisconnected"/> 自动触发）。</summary>
	public void HandlePeerDisconnected(long peerId)
	{
		int cancelledChunks = Context.IsMainPlayer ? CancelPhotoTransfersForPeer(peerId) : 0;
		long revBefore = _hostState.Revision;
		SafeInvoke(() => OnPeerDisconnected?.Invoke(peerId), "通知风尚模块同伴离线");

		bool removedActor = false;
		if (Context.IsMainPlayer && BuildHostSnapshot == null && _hostState.MasqueradeActors.Count > 0)
		{
			int removed = _hostState.MasqueradeActors.RemoveAll(a => a.IsFarmer && a.FarmerId == peerId);
			if (removed > 0)
			{
				removedActor = true;
				_hostState.Revision++;
			}
		}

		bool snapshotChanged = removedActor || _hostState.Revision != revBefore;
		if (Context.IsMainPlayer && snapshotChanged)
		{
			BroadcastStateSnapshot();
		}

		_log.Debug($"风尚联机同伴离线：{peerId}（清理待发分片 {cancelledChunks} 片，清理舞会队列：{snapshotChanged}）。");
	}

	// ---------------- 轻量状态快照读写与推送 ----------------

	/// <summary>获取当前生效的风尚轻量快照（房主/同机分屏读取权威状态，远端客机读取同步快照）。</summary>
	public FashionStateSnapshot GetEffectiveSnapshot() =>
		IsHostAuthority
			? ResolveHostSnapshot()
			: _remoteState ?? new FashionStateSnapshot();

	/// <summary>房主更新轻量快照状态并递增版本号，可选立即向全部已连接客机推送。</summary>
	public void UpdateHostSnapshot(Action<FashionStateSnapshot> mutate, bool broadcast = true)
	{
		if (mutate == null || !IsHostAuthority)
		{
			return;
		}
		mutate(_hostState);
		_hostState.Revision++;
		if (broadcast)
		{
			if (Context.IsMainPlayer)
			{
				_hostBroadcastPending = false;
				BroadcastStateSnapshot(_hostState);
			}
			else
			{
				_hostBroadcastPending = true;
			}
		}
	}

	/// <summary>房主替换整个轻量快照并可选立即广播。</summary>
	public void SetHostSnapshot(FashionStateSnapshot snapshot, bool broadcast = true)
	{
		if (snapshot == null || !IsHostAuthority)
		{
			return;
		}
		if (snapshot.Revision <= _hostState.Revision)
		{
			snapshot.Revision = _hostState.Revision + 1;
		}
		_hostState = snapshot;
		if (broadcast)
		{
			if (Context.IsMainPlayer)
			{
				_hostBroadcastPending = false;
				BroadcastStateSnapshot(_hostState);
			}
			else
			{
				_hostBroadcastPending = true;
			}
		}
	}

	/// <summary>房主立刻向所有已连接远端客机推送轻量快照（不等 Channel 1 秒轮询）。</summary>
	public void BroadcastStateSnapshot(FashionStateSnapshot? snapshot = null)
	{
		if (!Context.IsMainPlayer || !Context.IsMultiplayer || _net.Peers.Count == 0)
		{
			return;
		}
		FashionStateSnapshot snap = snapshot ?? ResolveHostSnapshot();
		foreach (long peerId in _net.Peers)
		{
			_net.ToFarmer(peerId, FashionNetOps.StatePushOp, snap);
		}
	}

	/// <summary>向指定农夫发送轻量风尚提示（本机及同机分屏直发，远端客机经 RPC 送达）。</summary>
	public void SendNoticeToFarmer(long farmerId, FashionNotice notice)
	{
		if (notice == null || farmerId == 0)
		{
			return;
		}
		if (Game1.player != null && farmerId == Game1.player.UniqueMultiplayerID)
		{
			ApplyFashionNotice(notice);
			return;
		}
		if (IsHostAuthority && IsLocalSplitScreenFarmer(farmerId))
		{
			ApplyFashionNotice(notice);
			return;
		}
		if (Context.IsMainPlayer && _net.IsLinkedFarmhand(farmerId))
		{
			_net.ToFarmer(farmerId, FashionNetOps.NoticeOp, notice);
		}
	}

	private bool IsLocalSplitScreenFarmer(long farmerId)
	{
		if (Game1.MasterPlayer != null && farmerId == Game1.MasterPlayer.UniqueMultiplayerID)
		{
			return true;
		}
		IMultiplayerPeer? peer = _net.Helper.Multiplayer.GetConnectedPlayer(farmerId);
		if (peer != null && (peer.IsSplitScreen || peer.ScreenID.HasValue))
		{
			return true;
		}
		return Game1.GetPlayer(farmerId, onlyOnline: true)?.IsLocalPlayer == true;
	}

	/// <summary>房主向所有已连接远端客机广播轻量风尚提示。</summary>
	public void BroadcastNotice(FashionNotice notice, long exceptFarmerId = 0)
	{
		if (notice == null || !Context.IsMainPlayer || _net.Peers.Count == 0)
		{
			return;
		}
		_net.Broadcast(FashionNetOps.NoticeOp, notice, exceptFarmerId);
	}

	// ---------------- 客户端/本机统一写操作入口（自动路由房主直调 / 远端 RPC / 未连接拒写） ----------------

	/// <summary>M1：上报沙漠节换装（房主与同机分屏本地直调，远端已连接发房主，远端未连接显式拒绝）。</summary>
	public bool ReportDesertMakeover(DesertMakeoverReport report, out string? errorMessage)
	{
		errorMessage = null;
		if (report == null)
		{
			errorMessage = Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。");
			return false;
		}
		if (!CheckWriteReady(out errorMessage))
		{
			return false;
		}
		long localId = ResolveLocalFarmerId(report.FarmerId);
		if (IsHostAuthority)
		{
			DispatchHostDesertMakeover(localId, report);
			return true;
		}
		_net.ToHost(FashionNetOps.DesertMakeoverOp, report);
		return true;
	}

	/// <summary>M2：上报实体戴帽事件。</summary>
	public bool ReportEntityHat(EntityHatReport report, out string? errorMessage)
	{
		errorMessage = null;
		if (report == null)
		{
			errorMessage = Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。");
			return false;
		}
		if (!CheckWriteReady(out errorMessage))
		{
			return false;
		}
		long localId = ResolveLocalFarmerId(report.FarmerId);
		if (IsHostAuthority)
		{
			DispatchHostEntityHat(localId, report);
			return true;
		}
		_net.ToHost(FashionNetOps.EntityHatOp, report);
		return true;
	}

	/// <summary>M2：请求归还居民互借服饰（带 CAS 版本仲裁）。</summary>
	public bool RequestReturnBorrowed(BorrowReturnRequest request, Action<BorrowReturnReply> onDone)
	{
		ArgumentNullException.ThrowIfNull(onDone);
		if (request == null)
		{
			onDone(new BorrowReturnReply(false, 0, false, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。")));
			return false;
		}
		if (!CheckWriteReady(out string? err))
		{
			onDone(new BorrowReturnReply(false, request.ExpectedVersion, false, err!));
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			onDone(DispatchHostReturnBorrowed(localId, request));
			return true;
		}
		long epoch = _requestEpoch;
		_net.Ask<BorrowReturnRequest, BorrowReturnReply>(FashionNetOps.ReturnBorrowedOp, request, reply =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			onDone(reply ?? new BorrowReturnReply(false, request.ExpectedVersion, false, Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。")));
		}, seconds: 12);
		return true;
	}

	/// <summary>M3：向房主按需请求照片 PNG 分片。</summary>
	public bool RequestPhotoChunks(PhotoChunkRequest request, out string? errorMessage)
	{
		errorMessage = null;
		if (request == null || string.IsNullOrWhiteSpace(request.PhotoId))
		{
			errorMessage = Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。");
			return false;
		}
		if (!CheckWriteReady(out errorMessage))
		{
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			DispatchHostPhotoChunkReq(localId, request);
			return true;
		}
		_net.ToHost(FashionNetOps.PhotoChunkReqOp, request);
		return true;
	}

	/// <summary>M3：海莉季度摄影展点赞投票。</summary>
	public bool RequestExhibitVote(ExhibitVoteRequest request, Action<ExhibitVoteReply> onDone)
	{
		ArgumentNullException.ThrowIfNull(onDone);
		if (request == null || string.IsNullOrWhiteSpace(request.PhotoId))
		{
			onDone(new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。")));
			return false;
		}
		if (!CheckWriteReady(out string? err))
		{
			onDone(new ExhibitVoteReply(false, false, 0, err!));
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			onDone(DispatchHostExhibitVote(localId, request));
			return true;
		}
		long epoch = _requestEpoch;
		_net.Ask<ExhibitVoteRequest, ExhibitVoteReply>(FashionNetOps.ExhibitVoteOp, request, reply =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			onDone(reply ?? new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。")));
		}, seconds: 12);
		return true;
	}

	/// <summary>M4：申请登台参加星落餐吧换装舞会走秀。</summary>
	public bool RequestMasqueradeEnter(MasqueradeEnterRequest request, Action<MasqueradeEnterReply> onDone)
	{
		ArgumentNullException.ThrowIfNull(onDone);
		if (request == null)
		{
			onDone(new MasqueradeEnterReply(false, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。")));
			return false;
		}
		if (!CheckWriteReady(out string? err))
		{
			onDone(new MasqueradeEnterReply(false, 0, err!));
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			onDone(DispatchHostMasqueradeEnter(localId, request));
			return true;
		}
		long epoch = _requestEpoch;
		_net.Ask<MasqueradeEnterRequest, MasqueradeEnterReply>(FashionNetOps.MasqueradeEnterOp, request, reply =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			onDone(reply ?? new MasqueradeEnterReply(false, 0, Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。")));
		}, seconds: 12);
		return true;
	}

	/// <summary>M4：「看衣猜人」答题领奖（冲抵酒账或累计酒馆抵用券）。</summary>
	public bool RequestQuizClaim(QuizClaimRequest request, Action<QuizClaimReply> onDone)
	{
		ArgumentNullException.ThrowIfNull(onDone);
		if (request == null)
		{
			onDone(new QuizClaimReply(false, false, 0, 0, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。")));
			return false;
		}
		if (!CheckWriteReady(out string? err))
		{
			onDone(new QuizClaimReply(false, false, 0, 0, GetCachedVoucherBalance(request.FarmerId), err!));
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			onDone(DispatchHostQuizClaim(localId, request));
			return true;
		}
		long epoch = _requestEpoch;
		_net.Ask<QuizClaimRequest, QuizClaimReply>(FashionNetOps.QuizClaimOp, request, reply =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			onDone(reply ?? new QuizClaimReply(false, false, 0, 0, GetCachedVoucherBalance(localId), Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。")));
		}, seconds: 12);
		return true;
	}

	/// <summary>M4：核销星落餐吧酒馆抵用券（幂等 SettlementId）。</summary>
	public bool RequestVoucherSpend(VoucherSpendRequest request, Action<VoucherSpendReply> onDone)
	{
		ArgumentNullException.ThrowIfNull(onDone);
		if (request == null)
		{
			onDone(new VoucherSpendReply(false, false, 0, 0, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。")));
			return false;
		}
		if (!CheckWriteReady(out string? err))
		{
			onDone(new VoucherSpendReply(false, false, 0, GetCachedVoucherBalance(request.FarmerId), 0, err!));
			return false;
		}
		long localId = ResolveLocalFarmerId(request.FarmerId);
		if (IsHostAuthority)
		{
			onDone(DispatchHostVoucherSpend(localId, request));
			return true;
		}
		long session = _sessionEpoch;
		_net.Ask<VoucherSpendRequest, VoucherSpendReply>(FashionNetOps.VoucherSpendOp, request, reply =>
		{
			if (session != _sessionEpoch)
			{
				return;
			}
			onDone(reply ?? new VoucherSpendReply(false, false, 0, GetCachedVoucherBalance(localId), 0, Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。")));
		}, seconds: 12);
		return true;
	}

	// ---------------- M3 照片 PNG 8 KB 全局单路限流推送队列 ----------------

	/// <summary>
	/// 将整张 PNG 字节流按 <see cref="FashionNetOps.MaxPhotoChunkRawBytes"/>（8 KB 原始字节/片）切片，附整图 SHA-256 校验。
	/// </summary>
	public static List<PhotoChunkPacket> SplitPngToChunks(string photoId, string fileName, byte[] pngBytes, int startChunkIndex = 0)
	{
		List<PhotoChunkPacket> packets = new();
		if (string.IsNullOrWhiteSpace(photoId) || pngBytes == null || pngBytes.Length == 0)
		{
			return packets;
		}
		int chunkSize = FashionNetOps.MaxPhotoChunkRawBytes;
		int totalChunks = (pngBytes.Length + chunkSize - 1) / chunkSize;
		int start = Math.Clamp(startChunkIndex, 0, totalChunks);
		if (start >= totalChunks)
		{
			return packets;
		}
		string sha256 = Convert.ToHexString(SHA256.HashData(pngBytes));
		string cleanId = photoId.Trim();
		string cleanFile = string.IsNullOrWhiteSpace(fileName) ? cleanId + ".png" : fileName.Trim();

		for (int i = start; i < totalChunks; i++)
		{
			int offset = i * chunkSize;
			int len = Math.Min(chunkSize, pngBytes.Length - offset);
			string base64 = Convert.ToBase64String(pngBytes, offset, len);
			packets.Add(new PhotoChunkPacket(cleanId, cleanFile, i, totalChunks, pngBytes.Length, sha256, base64));
		}
		return packets;
	}

	/// <summary>校验单分片原始字节上限（≤8 KB），防异常超大包。</summary>
	public static bool TryDecodePhotoChunk(PhotoChunkPacket? packet, out byte[] rawBytes)
	{
		rawBytes = Array.Empty<byte>();
		if (packet == null || string.IsNullOrWhiteSpace(packet.DataBase64) || packet.TotalChunks <= 0 || packet.ChunkIndex < 0 || packet.ChunkIndex >= packet.TotalChunks)
		{
			return false;
		}
		try
		{
			byte[] decoded = Convert.FromBase64String(packet.DataBase64);
			if (decoded.Length == 0 || decoded.Length > FashionNetOps.MaxPhotoChunkRawBytes)
			{
				return false;
			}
			rawBytes = decoded;
			return true;
		}
		catch (FormatException)
		{
			return false;
		}
	}

	/// <summary>房主将一张 PNG 按 8 KB/片加入全局单路限流推送队列发往指定远端客机。</summary>
	public int EnqueuePhotoPushToPeer(long peerId, string photoId, string fileName, byte[] pngBytes, int startChunkIndex = 0)
	{
		if (peerId == 0 || pngBytes == null || pngBytes.Length == 0)
		{
			return 0;
		}
		List<PhotoChunkPacket> packets = SplitPngToChunks(photoId, fileName, pngBytes, startChunkIndex);
		if (packets.Count == 0)
		{
			return 0;
		}
		if (Game1.player != null && peerId == Game1.player.UniqueMultiplayerID)
		{
			foreach (PhotoChunkPacket pkt in packets)
			{
				SafeInvoke(() => OnClientPhotoChunkPush?.Invoke(pkt), "本地投递照片分片");
			}
			return packets.Count;
		}
		if (!Context.IsMainPlayer || !_net.IsLinkedFarmhand(peerId))
		{
			return 0;
		}

		int queued = 0;
		foreach (PhotoChunkPacket pkt in packets)
		{
			if (!EnqueuePhotoChunkToPeer(peerId, pkt))
			{
				break;
			}
			queued++;
		}
		return queued;
	}

	/// <summary>房主向全局限流队列压入单片已构造的 PNG 分片。</summary>
	public bool EnqueuePhotoChunkToPeer(long peerId, PhotoChunkPacket packet)
	{
		if (packet == null || peerId == 0 || !Context.IsMainPlayer || !_net.IsLinkedFarmhand(peerId))
		{
			return false;
		}
		if (_outboundPhotoQueue.Count >= MaxQueuedPhotoChunks)
		{
			_log.Warn($"风尚照片推送队列已满（{MaxQueuedPhotoChunks} 片），丢弃 {packet.PhotoId}#{packet.ChunkIndex}。");
			return false;
		}
		_outboundPhotoQueue.Enqueue(new QueuedPhotoChunk(peerId, ToHost: false, packet));
		return true;
	}

	/// <summary>客机或房主上传 PNG 分片至房主（房主与同机分屏本地直调；远端客机走每 4 tick 1 片限流队列；未连接显式拒写）。</summary>
	public int EnqueuePhotoUploadToHost(string photoId, string fileName, byte[] pngBytes, out string? errorMessage, int startChunkIndex = 0)
	{
		errorMessage = null;
		if (!CheckWriteReady(out errorMessage))
		{
			return 0;
		}
		List<PhotoChunkPacket> packets = SplitPngToChunks(photoId, fileName, pngBytes, startChunkIndex);
		if (packets.Count == 0)
		{
			errorMessage = Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。");
			return 0;
		}
		long localId = ResolveLocalFarmerId(0);
		if (IsHostAuthority)
		{
			foreach (PhotoChunkPacket pkt in packets)
			{
				DispatchHostPhotoUpload(localId, pkt);
			}
			return packets.Count;
		}

		int queued = 0;
		foreach (PhotoChunkPacket pkt in packets)
		{
			if (_outboundPhotoQueue.Count >= MaxQueuedPhotoChunks)
			{
				_log.Warn($"风尚照片上传队列已满（{MaxQueuedPhotoChunks} 片），截断 {pkt.PhotoId}#{pkt.ChunkIndex}。");
				break;
			}
			_outboundPhotoQueue.Enqueue(new QueuedPhotoChunk(0, ToHost: true, pkt));
			queued++;
		}
		return queued;
	}

	/// <summary>移除指定离线客机的全部待发 PNG 分片。</summary>
	public int CancelPhotoTransfersForPeer(long peerId)
	{
		if (_outboundPhotoQueue.Count == 0 || peerId == 0)
		{
			return 0;
		}
		int count = _outboundPhotoQueue.Count;
		int removed = 0;
		for (int i = 0; i < count; i++)
		{
			QueuedPhotoChunk item = _outboundPhotoQueue.Dequeue();
			if (!item.ToHost && item.TargetPeerId == peerId)
			{
				removed++;
			}
			else
			{
				_outboundPhotoQueue.Enqueue(item);
			}
		}
		return removed;
	}

	// ---------------- 房主侧统一幂等分发 ----------------

	private void DispatchHostDesertMakeover(long from, DesertMakeoverReport report)
	{
		if (report == null)
		{
			return;
		}
		long farmerId = report.FarmerId != 0 ? report.FarmerId : from;
		string canonicalKey = $"desert:{report.Year}:{(report.Season ?? "").Trim().ToLowerInvariant()}:{report.Day}:{farmerId}";
		if (!_idempotency.TryRecord(canonicalKey))
		{
			_log.Debug($"风尚联机：忽略重复沙漠节换装上报 {canonicalKey}。");
			return;
		}
		if (!string.IsNullOrWhiteSpace(report.ActionId))
		{
			_idempotency.TryRecord("desert_act:" + report.ActionId.Trim());
		}
		SafeInvoke(() => OnHostDesertMakeover?.Invoke(farmerId, report), "房主处理沙漠节换装上报");
	}

	private void DispatchHostEntityHat(long from, EntityHatReport report)
	{
		if (report == null)
		{
			return;
		}
		long farmerId = report.FarmerId != 0 ? report.FarmerId : from;
		string key = !string.IsNullOrWhiteSpace(report.ActionId)
			? "hat_act:" + report.ActionId.Trim()
			: $"hat:{report.TotalDay}:{farmerId}:{report.EntityKind}:{report.EntityKey}:{report.HatId}";
		if (!_idempotency.TryRecord(key))
		{
			return;
		}
		SafeInvoke(() => OnHostEntityHat?.Invoke(farmerId, report), "房主处理实体戴帽上报");
	}

	private BorrowReturnReply DispatchHostReturnBorrowed(long from, BorrowReturnRequest req)
	{
		if (req == null)
		{
			return new BorrowReturnReply(false, 0, false, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。"));
		}
		string? actionKey = string.IsNullOrWhiteSpace(req.ActionId) ? null : "borrow:" + req.ActionId.Trim();
		if (actionKey != null && _idempotency.Contains(actionKey))
		{
			return new BorrowReturnReply(true, req.ExpectedVersion, true, Tr.Get("fashion.net.duplicate", "该操作已处理，无需重复提交。"));
		}
		if (OnHostReturnBorrowed == null)
		{
			return new BorrowReturnReply(false, req.ExpectedVersion, false, Tr.Get("fashion.net.handlerUnavailable", "该风尚功能尚未就绪。"));
		}
		try
		{
			BorrowReturnReply reply = OnHostReturnBorrowed(from, req);
			if (actionKey != null && (reply.Ok || reply.AlreadyReturned))
			{
				_idempotency.TryRecord(actionKey);
			}
			return reply;
		}
		catch (Exception ex)
		{
			_log.Warn($"房主处理互借还衣请求出错：{ex.Message}");
			return new BorrowReturnReply(false, req.ExpectedVersion, false, Tr.Get("fashion.net.hostError", "房主处理风尚请求时发生异常。"));
		}
	}

	private void DispatchHostPhotoUpload(long from, PhotoChunkPacket packet)
	{
		if (!TryDecodePhotoChunk(packet, out _))
		{
			_log.Warn($"风尚联机：丢弃不合规的照片上传分片（来自 {from}）。");
			return;
		}
		SafeInvoke(() => OnHostPhotoUpload?.Invoke(from, packet), "房主处理照片上传分片");
	}

	private void DispatchHostPhotoChunkReq(long from, PhotoChunkRequest req)
	{
		if (req == null || string.IsNullOrWhiteSpace(req.PhotoId))
		{
			return;
		}
		SafeInvoke(() => OnHostPhotoChunkReq?.Invoke(from, req), "房主处理照片分片拉取请求");
	}

	private ExhibitVoteReply DispatchHostExhibitVote(long from, ExhibitVoteRequest req)
	{
		if (req == null || string.IsNullOrWhiteSpace(req.PhotoId))
		{
			return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。"));
		}
		long farmerId = req.FarmerId != 0 ? req.FarmerId : from;
		string key = !string.IsNullOrWhiteSpace(req.ActionId)
			? "vote_act:" + req.ActionId.Trim()
			: $"vote:{req.SeasonKey}:{farmerId}:{req.PhotoId}";
		if (_idempotency.Contains(key))
		{
			int votes = _hostState.ExhibitVotes.TryGetValue(req.PhotoId, out int v) ? v : 0;
			return new ExhibitVoteReply(true, true, votes, Tr.Get("fashion.net.duplicate", "该操作已处理，无需重复提交。"));
		}
		if (OnHostExhibitVote == null)
		{
			return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.net.handlerUnavailable", "该风尚功能尚未就绪。"));
		}
		try
		{
			ExhibitVoteReply reply = OnHostExhibitVote(farmerId, req);
			if (reply.Ok || reply.Duplicate)
			{
				_idempotency.TryRecord(key);
			}
			return reply;
		}
		catch (Exception ex)
		{
			_log.Warn($"房主处理摄影展投票出错：{ex.Message}");
			return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.net.hostError", "房主处理风尚请求时发生异常。"));
		}
	}

	private MasqueradeEnterReply DispatchHostMasqueradeEnter(long from, MasqueradeEnterRequest req)
	{
		if (req == null)
		{
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。"));
		}
		long farmerId = req.FarmerId != 0 ? req.FarmerId : from;
		string? actionKey = string.IsNullOrWhiteSpace(req.ActionId) ? null : "masq:" + req.ActionId.Trim();
		if (actionKey != null && _idempotency.Contains(actionKey))
		{
			return new MasqueradeEnterReply(true, 0, Tr.Get("fashion.net.duplicate", "该操作已处理，无需重复提交。"));
		}
		if (OnHostMasqueradeEnter == null)
		{
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.net.handlerUnavailable", "该风尚功能尚未就绪。"));
		}
		try
		{
			MasqueradeEnterReply reply = OnHostMasqueradeEnter(farmerId, req);
			if (actionKey != null && reply.Ok)
			{
				_idempotency.TryRecord(actionKey);
			}
			return reply;
		}
		catch (Exception ex)
		{
			_log.Warn($"房主处理舞会登台请求出错：{ex.Message}");
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.net.hostError", "房主处理风尚请求时发生异常。"));
		}
	}

	private QuizClaimReply DispatchHostQuizClaim(long from, QuizClaimRequest req)
	{
		if (req == null)
		{
			return new QuizClaimReply(false, false, 0, 0, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。"));
		}
		long farmerId = req.FarmerId != 0 ? req.FarmerId : from;
		string key = !string.IsNullOrWhiteSpace(req.SettlementId)
			? "quiz:" + req.SettlementId.Trim()
			: $"quiz:{req.TotalDay}:{farmerId}";
		if (_idempotency.Contains(key))
		{
			return new QuizClaimReply(true, true, 0, 0, GetCachedVoucherBalance(farmerId), Tr.Get("fashion.net.duplicate", "该操作已处理，无需重复提交。"));
		}
		if (OnHostQuizClaim == null)
		{
			return new QuizClaimReply(false, false, 0, 0, GetCachedVoucherBalance(farmerId), Tr.Get("fashion.net.handlerUnavailable", "该风尚功能尚未就绪。"));
		}
		try
		{
			QuizClaimReply reply = OnHostQuizClaim(farmerId, req);
			if (reply.Ok || reply.Duplicate)
			{
				_idempotency.TryRecord(key);
			}
			return reply;
		}
		catch (Exception ex)
		{
			_log.Warn($"房主处理看衣猜人领奖出错：{ex.Message}");
			return new QuizClaimReply(false, false, 0, 0, GetCachedVoucherBalance(farmerId), Tr.Get("fashion.net.hostError", "房主处理风尚请求时发生异常。"));
		}
	}

	private VoucherSpendReply DispatchHostVoucherSpend(long from, VoucherSpendRequest req)
	{
		if (req == null)
		{
			return new VoucherSpendReply(false, false, 0, 0, 0, Tr.Get("fashion.net.invalidPayload", "风尚同步数据无效。"));
		}
		long farmerId = req.FarmerId != 0 ? req.FarmerId : from;
		string? key = string.IsNullOrWhiteSpace(req.SettlementId) ? null : "voucher:" + req.SettlementId.Trim();
		if (key != null && _idempotency.Contains(key))
		{
			int balance = GetCachedVoucherBalance(farmerId);
			long dupEpoch = Math.Max(_serverVoucherEpoch, _hostState.SaloonVoucherEpoch);
			return new VoucherSpendReply(true, true, 0, balance, dupEpoch, Tr.Get("fashion.net.duplicate", "该操作已处理，无需重复提交。"));
		}
		if (OnHostVoucherSpend == null)
		{
			return new VoucherSpendReply(false, false, 0, GetCachedVoucherBalance(farmerId), 0, Tr.Get("fashion.net.handlerUnavailable", "该风尚功能尚未就绪。"));
		}
		try
		{
			VoucherSpendReply reply = OnHostVoucherSpend(farmerId, req);
			if (reply.ServerEpoch > _serverVoucherEpoch)
			{
				_serverVoucherEpoch = reply.ServerEpoch;
			}
			if (reply.Ok || reply.Duplicate)
			{
				if (key != null)
				{
					_idempotency.TryRecord(key);
				}
			}
			return reply;
		}
		catch (Exception ex)
		{
			_log.Warn($"房主处理酒馆抵用券核销出错：{ex.Message}");
			return new VoucherSpendReply(false, false, 0, GetCachedVoucherBalance(farmerId), 0, Tr.Get("fashion.net.hostError", "房主处理风尚请求时发生异常。"));
		}
	}

	// ---------------- Channel 序列化与辅助 ----------------

	private bool CheckWriteReady(out string? errorMessage)
	{
		errorMessage = null;
		if (!Context.IsWorldReady)
		{
			errorMessage = Tr.Get("fashion.net.worldNotReady", "当前存档尚未就绪。");
			return false;
		}
		if (!_config().ModOn || !_config().EnableFashionEcosystem)
		{
			errorMessage = Tr.Get("fashion.net.disabled", "小镇风尚功能当前未开启。");
			return false;
		}
		if (IsRemoteUnlinked)
		{
			errorMessage = Tr.Get("fashion.net.notLinked", "未与房主建立同步连接，本次风尚操作未生效。");
			_log.Debug("风尚联机：远端客机未连接房主，已显式拒绝写操作。");
			return false;
		}
		return true;
	}

	private static long ResolveLocalFarmerId(long candidate) =>
		candidate != 0 ? candidate : Game1.player?.UniqueMultiplayerID ?? 0;

	private int GetCachedVoucherBalance(long farmerId)
	{
		FashionStateSnapshot snap = GetEffectiveSnapshot();
		return snap.SaloonVouchersByFarmer != null && snap.SaloonVouchersByFarmer.TryGetValue(farmerId, out int bal) ? bal : 0;
	}

	private void ApplyFashionNotice(FashionNotice? notice)
	{
		if (notice == null || !Context.IsWorldReady)
		{
			return;
		}
		if (!string.IsNullOrWhiteSpace(notice.ActionId) && !_noticeIdempotency.TryRecord("notice:" + notice.ActionId.Trim()))
		{
			return;
		}
		if (!string.IsNullOrWhiteSpace(notice.SoundName))
		{
			try
			{
				Game1.playSound(notice.SoundName);
			}
			catch
			{
			}
		}
		if (OnFashionNotice != null)
		{
			SafeInvoke(() => OnFashionNotice.Invoke(notice), "回调风尚通知");
		}
		else if (!string.IsNullOrWhiteSpace(notice.Message))
		{
			Game1.addHUDMessage(new HUDMessage(notice.Message, HUDMessage.newQuest_type));
		}
	}

	private FashionStateSnapshot ResolveHostSnapshot()
	{
		if (BuildHostSnapshot != null)
		{
			try
			{
				FashionStateSnapshot built = BuildHostSnapshot();
				if (built != null)
				{
					_hostState = built;
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"构建风尚联机快照出错：{ex.Message}");
			}
		}
		return _hostState;
	}

	private string ExportSnapshot()
	{
		if (!Context.IsMainPlayer)
		{
			return "";
		}
		return JsonSerializer.Serialize(ResolveHostSnapshot(), Json);
	}

	private void ImportSnapshot(string raw)
	{
		if (IsHostAuthority || string.IsNullOrWhiteSpace(raw))
		{
			return;
		}
		try
		{
			FashionStateSnapshot? snap = JsonSerializer.Deserialize<FashionStateSnapshot>(raw, Json);
			if (snap != null)
			{
				ApplyRemoteSnapshot(snap);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"风尚联机状态反序列化失败：{ex.Message}");
		}
	}

	private void ApplyRemoteSnapshot(FashionStateSnapshot? snap)
	{
		if (snap == null || IsHostAuthority)
		{
			return;
		}
		if (_remoteState != null && snap.Revision > 0 && _remoteState.Revision > snap.Revision)
		{
			return;
		}
		_remoteState = snap;
		SafeInvoke(() => OnRemoteSnapshotApplied?.Invoke(snap), "应用远端风尚快照");
	}

	private void SafeInvoke(Action action, string what)
	{
		try
		{
			action();
		}
		catch (Exception ex)
		{
			_log.Warn($"风尚联机（{what}）出错：{ex.Message}");
		}
	}
}
