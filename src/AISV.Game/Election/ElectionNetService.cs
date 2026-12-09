using System;
using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Election;
using AISV.Core.Text;
using AISV.Game.Net;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Election;

/// <summary>
/// 镇长竞选与市政联机同步服务：
/// - 客机通过 NetSync.Ask 向房主发起登记、辩论发言、Buff 选择、市政表决与开场请求；
/// - 房主单线程权威裁定并保存至 ElectionPersistedBook，同时通过 election.state 频道与实时推送同步客机只读快照；
/// - 客机市政花费严格按幂等 SettlementId 扣款一次，杜绝房主与客机重复扣款。
/// </summary>
public sealed class ElectionNetService
{
	public const string RegisterOp = "election.register";
	public const string StartDebateOp = "election.start";
	public const string DebateTurnOp = "election.debate_turn";
	public const string PickBuffOp = "election.pick_buff";
	public const string EnactPolicyOp = "election.enact_policy";
	public const string StatePushOp = "election.state_push";
	public const string StateChannel = "election.state";

	private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

	public sealed record RegisterRequest(string FarmerName, long FarmerId);

	public sealed record StartDebateRequest(string FarmerName, long FarmerId);

	public sealed record DebateTurnRequest(string PitchText, int FocusAxisInt, string FarmerName, long FarmerId);

	public sealed record PickBuffRequest(int BuffKindInt, string FarmerName, long FarmerId);

	public sealed record EnactPolicyRequest(int PolicyKindInt, int AvailableGold, string FarmerName, long FarmerId);

	public sealed record ActionReply(bool Ok, string Message, int DeductGold = 0, string SettlementId = "");

	public sealed class ElectionSyncSnapshot
	{
		public ElectionPersistedBook Book { get; set; } = new();
		public ElectionDebateStateDto Debate { get; set; } = ElectionDebateStateDto.Empty;
		public ElectionBallotStateDto Ballot { get; set; } = ElectionBallotStateDto.Empty;
		public bool DebateStageActive { get; set; }
		public int DebateAnchorX { get; set; }
		public int DebateAnchorY { get; set; }
		public bool StreetlampsActive { get; set; }
		public bool ProtestActive { get; set; }
	}

	private const int MaxAppliedSettlements = 128;

	private readonly NetSync _net;
	private readonly ElectionService _election;
	private readonly Func<ModConfig> _config;
	private readonly ILog _log;
	private readonly HashSet<string> _appliedSettlements = new(StringComparer.OrdinalIgnoreCase);
	private readonly Queue<string> _appliedSettlementOrder = new();

	private ElectionSyncSnapshot? _remoteState;
	private bool _requestInFlight;
	private long _requestEpoch;
	private long _sessionEpoch;
	private bool _wired;

	public ElectionNetService(NetSync net, ElectionService election, Func<ModConfig> config, ILog? log = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_election = election ?? throw new ArgumentNullException(nameof(election));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log ?? new NullLog();
		_election.Net = this;
		Wire();
	}

	public ElectionSyncSnapshot? RemoteState => _remoteState;

	public bool CanCoopElection => _config().ModOn && _config().ElectionOn && _net.Linked;

	public void Wire()
	{
		if (_wired)
		{
			return;
		}
		_wired = true;

		_net.On<RegisterRequest>(RegisterOp, (from, req) => Context.IsMainPlayer ? _election.HandleHostRemoteRegister(from, req) : null);
		_net.On<StartDebateRequest>(StartDebateOp, (from, req) => Context.IsMainPlayer ? _election.HandleHostRemoteStartDebate(from, req) : null);
		_net.On<DebateTurnRequest>(DebateTurnOp, (from, req) => Context.IsMainPlayer ? _election.HandleHostRemoteDebateTurn(from, req) : null);
		_net.On<PickBuffRequest>(PickBuffOp, (from, req) => Context.IsMainPlayer ? _election.HandleHostRemotePickBuff(from, req) : null);
		_net.On<EnactPolicyRequest>(EnactPolicyOp, (from, req) => Context.IsMainPlayer ? _election.HandleHostRemoteEnactPolicy(from, req) : null);
		_net.On<ElectionSyncSnapshot>(StatePushOp, (_, snap) => ApplyRemoteSnapshot(snap));
		_net.Channel(StateChannel, ExportStateSnapshot, ImportStateSnapshot);
	}

	public void BroadcastStateSnapshot()
	{
		if (!Context.IsMainPlayer || !Context.IsMultiplayer || _net.Peers.Count == 0)
		{
			return;
		}
		ElectionSyncSnapshot snap = _election.BuildSyncSnapshot();
		foreach (long peerId in _net.Peers)
		{
			_net.ToFarmer(peerId, StatePushOp, snap);
		}
	}

	public ElectionActionResult RequestRegisterPlayer(Action<ElectionActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		RegisterRequest req = new(Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<RegisterRequest, ActionReply>(RegisterOp, req, r =>
		{
			ElectionActionResult res = r != null
				? new ElectionActionResult(r.Ok, r.Message)
				: new ElectionActionResult(false, Tr.Get("election.net.timeout", "房主未响应竞选登记请求。"));
			onDone?.Invoke(res);
		});
		return new ElectionActionResult(true, Tr.Get("election.net.registerSent", "已向房主提交参选登记请求…"));
	}

	public ElectionActionResult RequestStartDebate(Action<ElectionActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		StartDebateRequest req = new(Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<StartDebateRequest, ActionReply>(StartDebateOp, req, r =>
		{
			ElectionActionResult res = r != null
				? new ElectionActionResult(r.Ok, r.Message)
				: new ElectionActionResult(false, Tr.Get("election.net.timeoutStart", "房主未响应开场辩论请求。"));
			onDone?.Invoke(res);
		});
		return new ElectionActionResult(true, Tr.Get("election.net.startSent", "已向房主请求开启镇广场辩论…"));
	}

	public ElectionActionResult RequestDebateTurn(string pitch, int focusAxisInt, Action<ElectionActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.busy", "上一轮辩论裁定尚未完成，请稍候。"));
		}
		_requestInFlight = true;
		long epoch = _requestEpoch;
		DebateTurnRequest req = new(pitch ?? "", focusAxisInt, Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<DebateTurnRequest, ActionReply>(DebateTurnOp, req, r =>
		{
			if (epoch != _requestEpoch)
			{
				return;
			}
			_requestInFlight = false;
			ElectionActionResult res = r != null
				? new ElectionActionResult(r.Ok, r.Message)
				: new ElectionActionResult(false, Tr.Get("election.net.timeoutTurn", "房主未响应辩论发言。"));
			onDone?.Invoke(res);
		});
		return new ElectionActionResult(true, Tr.Get("election.net.turnSent", "已提交辩论发言至房主裁判…"));
	}

	public ElectionActionResult RequestPickBuff(int buffKindInt, Action<ElectionActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		PickBuffRequest req = new(buffKindInt, Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<PickBuffRequest, ActionReply>(PickBuffOp, req, r =>
		{
			ElectionActionResult res = r != null
				? new ElectionActionResult(r.Ok, r.Message)
				: new ElectionActionResult(false, Tr.Get("election.net.timeoutBuff", "房主未响应政令 Buff 选择。"));
			onDone?.Invoke(res);
		});
		return new ElectionActionResult(true, Tr.Get("election.net.buffSent", "已提交本季镇政 Buff 选择…"));
	}

	public ElectionActionResult RequestEnactPolicy(int policyKindInt, Action<ElectionActionResult>? onDone = null)
	{
		if (!_net.Linked || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}
		if (_requestInFlight)
		{
			return new ElectionActionResult(false, Tr.Get("election.net.busyPolicy", "市政表决请求正在处理中，请稍候。"));
		}
		if (!Enum.IsDefined(typeof(CouncilPolicyKind), policyKindInt))
		{
			return new ElectionActionResult(false, Tr.Get("election.policy.invalid", "未知市政法案。"));
		}
		CouncilPolicySpec spec = ElectionRules.GetPolicySpec((CouncilPolicyKind)policyKindInt);
		int availableGold = Game1.player.Money;
		int heldGold = spec.CostGold;
		if (availableGold < heldGold)
		{
			return new ElectionActionResult(false, Tr.Get("election.policy.noGold", "资金不足，需要 {{gold}}g。", ("gold", spec.CostGold)));
		}

		if (heldGold > 0)
		{
			Game1.player.Money = Math.Max(0, availableGold - heldGold);
		}

		_requestInFlight = true;
		long epoch = _requestEpoch;
		long sessionEpoch = _sessionEpoch;
		EnactPolicyRequest req = new(policyKindInt, availableGold, Game1.player.Name ?? "Farmer", Game1.player.UniqueMultiplayerID);
		_net.Ask<EnactPolicyRequest, ActionReply>(EnactPolicyOp, req, r =>
		{
			bool sameEpoch = epoch == _requestEpoch;
			if (sameEpoch)
			{
				_requestInFlight = false;
			}
			if (sessionEpoch == _sessionEpoch && Context.IsWorldReady && Game1.player != null)
			{
				if (r != null && r.Ok)
				{
					if (TrackSettlementId(r.SettlementId))
					{
						int delta = r.DeductGold - heldGold;
						if (delta > 0)
						{
							Game1.player.Money = Math.Max(0, Game1.player.Money - delta);
						}
						else if (delta < 0)
						{
							Game1.player.Money = (int)Math.Min(int.MaxValue, (long)Game1.player.Money + (-delta));
						}
					}
					else if (heldGold > 0)
					{
						Game1.player.Money = (int)Math.Min(int.MaxValue, (long)Game1.player.Money + heldGold);
					}
				}
				else if (heldGold > 0)
				{
					Game1.player.Money = (int)Math.Min(int.MaxValue, (long)Game1.player.Money + heldGold);
				}
			}
			if (!sameEpoch)
			{
				return;
			}
			ElectionActionResult res = r != null
				? new ElectionActionResult(r.Ok, r.Message)
				: new ElectionActionResult(false, Tr.Get("election.net.timeoutPolicy", "房主未响应市政表决。"));
			onDone?.Invoke(res);
		});
		return new ElectionActionResult(true, Tr.Get("election.net.policySent", "已向房主提交市政议会表决…"));
	}

	public void OnPeerDisconnected(long peerId)
	{
		_log.Debug($"镇长竞选联机同伴离线：{peerId}");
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

	private void ApplyRemoteSnapshot(ElectionSyncSnapshot? snap)
	{
		if (snap == null || Context.IsMainPlayer)
		{
			return;
		}
		_remoteState = snap;
		_election.ApplyRemoteSyncSnapshot(snap);
	}

	private string ExportStateSnapshot()
	{
		if (!Context.IsMainPlayer)
		{
			return "";
		}
		return JsonSerializer.Serialize(_election.BuildSyncSnapshot(), Json);
	}

	private void ImportStateSnapshot(string raw)
	{
		if (Context.IsMainPlayer || string.IsNullOrWhiteSpace(raw))
		{
			return;
		}
		try
		{
			ElectionSyncSnapshot? snap = JsonSerializer.Deserialize<ElectionSyncSnapshot>(raw, Json);
			if (snap != null)
			{
				ApplyRemoteSnapshot(snap);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"镇长竞选联机状态反序列化失败：{ex.Message}");
		}
	}
}
