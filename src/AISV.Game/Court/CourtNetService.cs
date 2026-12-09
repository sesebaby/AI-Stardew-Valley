using System;
using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Config;
using AISV.Core.Court;
using AISV.Core.Diagnostics;
using AISV.Core.Text;
using AISV.Game.Net;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Court;

/// <summary>
/// 社区法庭与悬案联机同步服务：
/// - 客机通过 NetSync.Ask 向房主发起开庭（court.start）、质证回合（court.turn）、物证搜集（court.collect_clue）与公开指认（court.accuse）；
/// - 房主单线程权威裁定并保存至 CourtPersistedBook，通过 court.state 频道与实时推送同步客机只读快照；
/// - 客机罚金扣款与破案赏金严格按 _requestEpoch 与幂等 SettlementId 结算一次，杜绝重复扣款或退返错乱。
/// </summary>
public sealed class CourtNetService
{
	public const string StartOp = "court.start";
	public const string TurnOp = "court.turn";
	public const string CollectClueOp = "court.collect_clue";
	public const string AccuseOp = "court.accuse";
	public const string SettleFineOp = "court.settle_fine";
	public const string StatePushOp = "court.state_push";
	public const string StateChannel = "court.state";

	private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

	public sealed record StartHearingRequest(int OffenseKindInt, string FarmerName, long FarmerId);

	public sealed record HearingTurnRequest(string Utterance, string? ExhibitId, int Strategy, string FarmerName, long FarmerId);

	public sealed record CollectClueRequest(string ExhibitId, string FarmerName, long FarmerId);

	public sealed record AccuseRequest(string SuspectNpc, string FarmerName, long FarmerId);

	public sealed record FineSettlementNotice(int DeltaGold, string SettlementId);

	public sealed record ActionReply(bool Ok, string Message, int DeductGold = 0, string SettlementId = "", bool OpenedNewspaper = false);

	public sealed class CourtSyncSnapshot
	{
		public CourtPersistedBook Book { get; set; } = new();
		public CourtHearingStateDto Hearing { get; set; } = CourtHearingStateDto.Empty;
		public CourtOverviewDto Overview { get; set; } = CourtOverviewDto.Empty;
		public CourtNewspaperDto? LatestNewspaper { get; set; }
		public bool StageActive { get; set; }
		public string StageVenue { get; set; } = "";
		public int StageAnchorX { get; set; }
		public int StageAnchorY { get; set; }
		public bool PoliceTrimActive { get; set; }
	}

	private const int MaxAppliedSettlements = 128;

	private readonly NetSync _net;
	private readonly CourtService _court;
	private readonly Func<ModConfig> _config;
	private readonly ILog _log;
	private readonly HashSet<string> _appliedSettlements = new(StringComparer.OrdinalIgnoreCase);
	private readonly Queue<string> _appliedSettlementOrder = new();

	private CourtSyncSnapshot? _remoteState;
	private bool _requestInFlight;
	private long _requestEpoch;
	private long _sessionEpoch;
	private bool _wired;

	public CourtNetService(NetSync net, CourtService court, Func<ModConfig> config, ILog? log = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_court = court ?? throw new ArgumentNullException(nameof(court));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log ?? NullLog.Instance;
		_court.Net = this;
		Wire();
	}

	public CourtSyncSnapshot? RemoteState => _remoteState;

	public bool CanCoopCourt => _config().ModOn && (_config().CourtHearingOn || _config().CourtMysteryOn) && _net.Linked;

	public void Wire()
	{
		if (_wired)
		{
			return;
		}
		_wired = true;

		_net.On<StartHearingRequest>(StartOp, (from, req) => Context.IsMainPlayer ? _court.HandleHostRemoteStart(from, req) : null);
		_net.On<HearingTurnRequest>(TurnOp, (from, req) => Context.IsMainPlayer ? _court.HandleHostRemoteTurn(from, req) : null);
		_net.On<CollectClueRequest>(CollectClueOp, (from, req) => Context.IsMainPlayer ? _court.HandleHostRemoteCollectClue(from, req) : null);
		_net.On<AccuseRequest>(AccuseOp, (from, req) => Context.IsMainPlayer ? _court.HandleHostRemoteAccuse(from, req) : null);
		_net.On<FineSettlementNotice>(SettleFineOp, (_, notice) =>
		{
			ApplyClientGoldSettlement(notice.DeltaGold, notice.SettlementId);
			return null;
		});
		_net.On<CourtSyncSnapshot>(StatePushOp, (_, snap) =>
		{
			ApplyRemoteSnapshot(snap);
			return null;
		});
		_net.Channel(StateChannel, ExportStateSnapshot, ImportStateSnapshot);
	}

	public void BroadcastStateSnapshot()
	{
		if (!Context.IsMainPlayer || !Context.IsMultiplayer || _net.Peers.Count == 0)
		{
			return;
		}
		CourtSyncSnapshot snap = _court.BuildSyncSnapshot();
		foreach (long peerId in _net.Peers)
		{
			_net.ToFarmer(peerId, StatePushOp, snap);
		}
	}

	public void SendFineSettlementToFarmer(long farmerId, int deductGold, string settlementId)
	{
		if (!Context.IsMainPlayer || deductGold == 0 || string.IsNullOrWhiteSpace(settlementId))
		{
			return;
		}
		if (_net.Peers.Count == 0)
		{
			return;
		}
		foreach (long peerId in _net.Peers)
		{
			if (peerId == farmerId)
			{
				_net.ToFarmer(peerId, SettleFineOp, new FineSettlementNotice(deductGold, settlementId));
				break;
			}
		}
	}

	public CourtActionResult RequestStartHearing(int offenseKindInt = -1, Action<CourtActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new CourtActionResult(false, Tr.Get("court.net.busy", "法庭请求正在同步，请稍候。"));
		}
		_requestInFlight = true;
		long epoch = _requestEpoch;
		StartHearingRequest req = new(offenseKindInt, Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<StartHearingRequest, ActionReply>(StartOp, req, r =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			_requestInFlight = false;
			CourtActionResult res = r != null
				? new CourtActionResult(r.Ok, r.Message, r.OpenedNewspaper)
				: new CourtActionResult(false, Tr.Get("court.net.timeoutStart", "房主未响应开庭请求。"));
			onDone?.Invoke(res);
		});
		return new CourtActionResult(true, Tr.Get("court.net.startSent", "已向房主请求开启社区听证会…"));
	}

	public CourtActionResult RequestHearingTurn(string utterance, string? exhibitId, int strategy, Action<CourtActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new CourtActionResult(false, Tr.Get("court.net.busyTurn", "上一轮质询裁定尚未完成，请稍候。"));
		}
		_requestInFlight = true;
		long epoch = _requestEpoch;
		long sessionEpoch = _sessionEpoch;
		HearingTurnRequest req = new(utterance ?? "", exhibitId, strategy, Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<HearingTurnRequest, ActionReply>(TurnOp, req, r =>
		{
			bool sameEpoch = epoch == _requestEpoch;
			if (sameEpoch)
			{
				_requestInFlight = false;
			}
			if (sessionEpoch == _sessionEpoch && r != null && r.Ok && r.DeductGold != 0)
			{
				ApplyClientGoldSettlement(r.DeductGold, r.SettlementId);
			}
			if (!sameEpoch)
			{
				return;
			}
			CourtActionResult res = r != null
				? new CourtActionResult(r.Ok, r.Message, r.OpenedNewspaper)
				: new CourtActionResult(false, Tr.Get("court.net.timeoutTurn", "房主未响应质证回合。"));
			onDone?.Invoke(res);
		});
		return new CourtActionResult(true, Tr.Get("court.net.turnSent", "已提交质证陈述至房主裁定…"));
	}

	public CourtActionResult RequestCollectClue(string exhibitId, Action<CourtActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new CourtActionResult(false, Tr.Get("court.net.busyClue", "物证登记正在同步，请稍候。"));
		}
		_requestInFlight = true;
		long epoch = _requestEpoch;
		CollectClueRequest req = new(exhibitId ?? "", Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<CollectClueRequest, ActionReply>(CollectClueOp, req, r =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			_requestInFlight = false;
			CourtActionResult res = r != null
				? new CourtActionResult(r.Ok, r.Message, r.OpenedNewspaper)
				: new CourtActionResult(false, Tr.Get("court.net.timeoutClue", "房主未响应线索登记请求。"));
			onDone?.Invoke(res);
		});
		return new CourtActionResult(true, Tr.Get("court.net.clueSent", "已向房主提交物证线索登记…"));
	}

	public CourtActionResult RequestAccuse(string suspectNpc, Action<CourtActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new CourtActionResult(false, Tr.Get("court.net.busyAccuse", "悬案指认裁定正在同步，请稍候。"));
		}
		_requestInFlight = true;
		long epoch = _requestEpoch;
		long sessionEpoch = _sessionEpoch;
		AccuseRequest req = new(suspectNpc ?? "", Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<AccuseRequest, ActionReply>(AccuseOp, req, r =>
		{
			bool sameEpoch = epoch == _requestEpoch;
			if (sameEpoch)
			{
				_requestInFlight = false;
			}
			if (sessionEpoch == _sessionEpoch && r != null && r.Ok && r.DeductGold != 0)
			{
				ApplyClientGoldSettlement(r.DeductGold, r.SettlementId);
			}
			if (!sameEpoch)
			{
				return;
			}
			CourtActionResult res = r != null
				? new CourtActionResult(r.Ok, r.Message, r.OpenedNewspaper)
				: new CourtActionResult(false, Tr.Get("court.net.timeoutAccuse", "房主未响应公开指认裁定。"));
			onDone?.Invoke(res);
		});
		return new CourtActionResult(true, Tr.Get("court.net.accuseSent", "已向房主提交公开指认请求…"));
	}

	public void OnPeerDisconnected(long peerId)
	{
		_log.Debug($"社区法庭联机同伴离线：{peerId}");
	}

	public void OnDayEnding()
	{
		_requestEpoch++;
		_requestInFlight = false;
	}

	public void OnReturnedToTitle()
	{
		_requestEpoch++;
		_sessionEpoch++;
		_requestInFlight = false;
		_remoteState = null;
		_appliedSettlements.Clear();
		_appliedSettlementOrder.Clear();
	}

	private void ApplyClientGoldSettlement(int deductGold, string settlementId)
	{
		if (Context.IsMainPlayer || !Context.IsWorldReady || Game1.player == null || deductGold == 0)
		{
			return;
		}
		if (!TrackSettlementId(settlementId))
		{
			return;
		}
		if (deductGold > 0)
		{
			Game1.player.Money = Math.Max(0, Game1.player.Money - deductGold);
		}
		else
		{
			Game1.player.Money = (int)Math.Min(int.MaxValue, (long)Game1.player.Money + (-deductGold));
		}
	}

	private bool TrackSettlementId(string settlementId)
	{
		if (string.IsNullOrWhiteSpace(settlementId))
		{
			return true;
		}
		if (!_appliedSettlements.Add(settlementId))
		{
			return false;
		}
		_appliedSettlementOrder.Enqueue(settlementId);
		while (_appliedSettlementOrder.Count > MaxAppliedSettlements)
		{
			string oldest = _appliedSettlementOrder.Dequeue();
			_appliedSettlements.Remove(oldest);
		}
		return true;
	}

	private void ApplyRemoteSnapshot(CourtSyncSnapshot? snap)
	{
		if (snap == null || Context.IsMainPlayer)
		{
			return;
		}
		_remoteState = snap;
		_court.ApplyRemoteSyncSnapshot(snap);
	}

	private string ExportStateSnapshot()
	{
		if (!Context.IsMainPlayer)
		{
			return "";
		}
		return JsonSerializer.Serialize(_court.BuildSyncSnapshot(), Json);
	}

	private void ImportStateSnapshot(string raw)
	{
		if (Context.IsMainPlayer || string.IsNullOrWhiteSpace(raw))
		{
			return;
		}
		try
		{
			CourtSyncSnapshot? snap = JsonSerializer.Deserialize<CourtSyncSnapshot>(raw, Json);
			if (snap != null)
			{
				ApplyRemoteSnapshot(snap);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"社区法庭联机状态反序列化失败：{ex.Message}");
		}
	}
}
