using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Fashion;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.World;

/// <summary>
/// 村民账本与 v1.1.0 风尚互动联动：
/// <list type="bullet">
/// <item>房主权威结算「看衣猜人」奖励：优先冲抵格斯酒账，余款按 FarmerId 隔离封顶存入酒馆抵用券；</item>
/// <item>房主权威幂等核销酒馆抵用券并记录格斯账目日志；</item>
/// <item>客机平权同步扣券：ShopMenu 路径全同步零阻塞，挂账 _pendingVoucherSpend 并以服务端 Epoch 防回滚。</item>
/// </list>
/// </summary>
public sealed partial class LedgerService
{
	private int _localVoucher;

	private int _lastAuthoritativeVoucher;

	private int _pendingVoucherSpend;

	private long _clientVoucherEpoch;

	private long _lastServerVoucherEpoch;

	private int _remoteClaimedQuizDay = -1;

	private long _hostVoucherEpoch = 1;

	private int _fashionVoucherSession;

	private int _fashionVoucherDayGen;

	/// <summary>房主权威侧酒馆抵用券账本变更时触发，回调最新 FarmerId → 余额 映射供联机快照广播。</summary>
	public event Action<Dictionary<long, int>>? OnSaloonVouchersChanged;

	/// <summary>远端客机在星落餐吧同步扣券后，由外部风尚联机底座挂载的异步核销 RPC 派发器。</summary>
	public Action<VoucherSpendRequest, Action<VoucherSpendReply>>? DispatchVoucherSpendRpc { get; set; }

	/// <summary>房主侧酒馆抵用券单调版本号（用于客机校正回执防旧快照回滚）。</summary>
	public long HostVoucherEpoch => _hostVoucherEpoch;

	/// <summary>房主（含同机分屏主机端）具备账本权威写权限。</summary>
	private bool FashionHostAuthority => Enabled && Context.IsWorldReady && Context.IsOnHostComputer;

	/// <summary>
	/// 归一化风尚酒馆抵用券与答题领奖的农夫键：
	/// 客机与分屏农夫保持其真实 UniqueMultiplayerID；0 归一化为房主 UniqueMultiplayerID，
	/// 确保导出给 FashionStateSnapshot.SaloonVouchersByFarmer 时客机与房主 100% 精确命中。
	/// </summary>
	public static long NormalizeFashionFarmerKey(long farmerId)
	{
		if (farmerId != 0)
		{
			return farmerId;
		}
		if (Game1.MasterPlayer != null && Game1.MasterPlayer.UniqueMultiplayerID != 0)
		{
			return Game1.MasterPlayer.UniqueMultiplayerID;
		}
		return Game1.player?.UniqueMultiplayerID ?? 0;
	}

	/// <summary>
	/// 房主权威结算「看衣猜人」奖励：优先冲抵格斯处未还清账目（绝不产生负账），
	/// 余款按 FarmerId 隔离记入酒馆抵用券（封顶 MaxSaloonVoucher），并持久化幂等防重与当日限领 1 次。
	/// </summary>
	public bool PayDownSaloonTab(
		long farmerId,
		int amount,
		string settlementId,
		int totalDay,
		out int paidDownTab,
		out int addedVoucher,
		out int currentVoucher,
		out bool duplicate,
		out string message)
	{
		paidDownTab = 0;
		addedVoucher = 0;
		currentVoucher = 0;
		duplicate = false;
		message = "";

		if (!FashionHostAuthority || Book is not LedgerBook book)
		{
			message = !Enabled
				? Tr.Get("ledger.fashion.disabled", "村民账本未开启，暂无法结算酒馆抵扣。")
				: Tr.Get("ledger.fashion.hostOnly", "仅房主可结算酒馆账目与抵用券。");
			return false;
		}

		EnsureFashionCollections(book);
		long key = NormalizeFashionFarmerKey(farmerId);
		int existingVoucher = GetBookVoucher(book, key);
		currentVoucher = existingVoucher;

		if (amount <= 0)
		{
			message = Tr.Get("ledger.fashion.invalidAmount", "本次奖励金额无效。");
			return false;
		}

		int effectiveDay = totalDay > 0 ? totalDay : Today;
		string cleanSettlement = string.IsNullOrWhiteSpace(settlementId)
			? $"quiz:{effectiveDay}:{key}"
			: settlementId.Trim();

		if (ContainsFashionSettlement(book, cleanSettlement))
		{
			duplicate = true;
			message = Tr.Get("ledger.fashion.quizDuplicate", "本次答题奖励已发放，无需重复领取。");
			return true;
		}

		int lastClaimDay = GetLastQuizClaimDay(book, key);
		if (lastClaimDay == effectiveDay)
		{
			message = Tr.Get("ledger.fashion.quizAlreadyToday", "今天已经领过看衣猜人奖励了，明天再来吧。");
			return false;
		}

		int clampedAmount = Math.Clamp(amount, 0, LedgerRules.MaxQuizDailyReward);
		int remaining = clampedAmount;
		NpcWallet? gusWallet = Wallet(LedgerRules.TabOwner);

		List<Debt> openGusDebts = book.Debts
			.Where(d => d != null
				&& d.State == DebtStates.Open
				&& d.Owed > 0
				&& string.Equals(d.Npc, LedgerRules.TabOwner, StringComparison.OrdinalIgnoreCase)
				&& MatchesFashionFarmerDebt(d, farmerId))
			.OrderBy(d => d.Tab ? 0 : 1)
			.ThenBy(d => d.DueDay)
			.ToList();

		for (int i = 0; i < openGusDebts.Count && remaining > 0; i++)
		{
			Debt debt = openGusDebts[i];
			int pay = Math.Min(remaining, debt.Owed);
			if (pay <= 0)
			{
				continue;
			}
			if (gusWallet != null)
			{
				Received(debt, gusWallet, pay);
				LedgerRules.Clamp(gusWallet);
			}
			else
			{
				debt.Repaid = Math.Min(debt.Amount, debt.Repaid + pay);
				if (debt.Owed == 0)
				{
					debt.State = DebtStates.Paid;
					debt.ClosedDay = Today;
				}
			}
			paidDownTab += pay;
			remaining -= pay;
		}

		int room = Math.Max(0, LedgerRules.MaxSaloonVoucher - existingVoucher);
		addedVoucher = Math.Min(remaining, room);
		bool capped = remaining > room;
		currentVoucher = existingVoucher + addedVoucher;
		SetBookVoucher(book, key, currentVoucher);

		if (addedVoucher > 0 && gusWallet != null)
		{
			Log(gusWallet, EntryKinds.Saloon, 0, Tr.Get("ledger.note.fashionVoucherIssued", "发放看衣猜人酒馆抵用券 {{n}}g", ("n", addedVoucher)));
		}

		RecordFashionSettlement(book, cleanSettlement);
		SetLastQuizClaimDay(book, key, effectiveDay);
		_hostVoucherEpoch++;
		Changed();
		NotifySaloonVouchersChanged();

		message = BuildQuizSettlementMessage(paidDownTab, addedVoucher, currentVoucher, capped);
		_log.Info($"风尚账本：农夫 {key} 结算看衣猜人奖励 {clampedAmount}g（抵账 {paidDownTab}g，新增抵用券 {addedVoucher}g，余额 {currentVoucher}g）。");
		return true;
	}

	/// <summary>
	/// 房主权威幂等核销酒馆抵用券：检查持久化防重、校验扣减上限（最低 0 绝不为负）、
	/// 记录格斯店员账目日志并广播最新抵用券快照。
	/// </summary>
	public bool SpendSaloonVoucherHost(
		long farmerId,
		int requestedAmount,
		string settlementId,
		out int approvedAmount,
		out int remainingVoucher,
		out bool duplicate,
		out string message)
	{
		approvedAmount = 0;
		remainingVoucher = 0;
		duplicate = false;
		message = "";

		if (!FashionHostAuthority || Book is not LedgerBook book)
		{
			message = !Enabled
				? Tr.Get("ledger.fashion.disabled", "村民账本未开启，暂无法结算酒馆抵扣。")
				: Tr.Get("ledger.fashion.hostOnly", "仅房主可结算酒馆账目与抵用券。");
			return false;
		}

		EnsureFashionCollections(book);
		long key = NormalizeFashionFarmerKey(farmerId);
		int current = GetBookVoucher(book, key);
		remainingVoucher = current;

		if (requestedAmount <= 0)
		{
			message = Tr.Get("ledger.fashion.voucherInvalidSpend", "抵用券核销金额无效。");
			return false;
		}

		string cleanSettlement = string.IsNullOrWhiteSpace(settlementId) ? "" : settlementId.Trim();
		if (cleanSettlement.Length > 0 && ContainsFashionSettlement(book, cleanSettlement))
		{
			duplicate = true;
			message = Tr.Get("ledger.fashion.voucherDuplicate", "这笔酒馆抵用券已经核销过了。");
			return true;
		}

		approvedAmount = Math.Min(requestedAmount, current);
		if (approvedAmount <= 0)
		{
			message = Tr.Get("ledger.fashion.voucherEmpty", "当前没有可用的酒馆抵用券。");
			return false;
		}

		remainingVoucher = Math.Max(0, current - approvedAmount);
		SetBookVoucher(book, key, remainingVoucher);
		if (cleanSettlement.Length > 0)
		{
			RecordFashionSettlement(book, cleanSettlement);
		}

		if (Wallet(LedgerRules.TabOwner) is NpcWallet gusWallet)
		{
			string whoName = ResolveFashionFarmerName(farmerId);
			string note = string.IsNullOrWhiteSpace(whoName)
				? Tr.Get("ledger.note.fashionVoucherSpent", "农夫使用酒馆抵用券抵扣 {{n}}g", ("n", approvedAmount))
				: Tr.Get("ledger.note.fashionVoucherSpentBy", "{{who}}使用酒馆抵用券抵扣 {{n}}g", ("who", whoName), ("n", approvedAmount));
			Log(gusWallet, EntryKinds.Saloon, 0, note);
		}

		_hostVoucherEpoch++;
		Changed();
		NotifySaloonVouchersChanged();

		message = Tr.Get("ledger.fashion.voucherSpentMsg", "已使用酒馆抵用券抵扣 {{n}}g（剩余 {{left}}g）。", ("n", approvedAmount), ("left", remainingVoucher));
		_log.Info($"风尚账本：农夫 {key} 在星落餐吧核销抵用券 {approvedAmount}g（剩余 {remainingVoucher}g）。");
		return true;
	}

	/// <summary>导出全镇各农夫酒馆抵用券余额快照（精确保留每个 FarmerId 键）。</summary>
	public Dictionary<long, int> ExportSaloonVouchers()
	{
		Dictionary<long, int> result = new Dictionary<long, int>();
		if (Book is not LedgerBook book || book.SaloonVouchers == null || book.SaloonVouchers.Count == 0)
		{
			return result;
		}

		foreach (KeyValuePair<long, int> kv in book.SaloonVouchers)
		{
			long key = NormalizeFashionFarmerKey(kv.Key);
			int clamped = Math.Clamp(kv.Value, 0, LedgerRules.MaxSaloonVoucher);
			if (result.TryGetValue(key, out int prev))
			{
				result[key] = Math.Clamp(prev + clamped, 0, LedgerRules.MaxSaloonVoucher);
			}
			else
			{
				result[key] = clamped;
			}
		}
		return result;
	}

	/// <summary>客机应用房主下发的酒馆抵用券快照（以独立的 serverVoucherEpoch 防旧快照回滚，并扣除在途未确认消费）。</summary>
	public void ApplyRemoteVoucherSnapshot(IReadOnlyDictionary<long, int>? vouchers, long serverVoucherEpoch)
	{
		if (Context.IsOnHostComputer)
		{
			return;
		}
		if (serverVoucherEpoch > 0 && serverVoucherEpoch < _lastServerVoucherEpoch)
		{
			return;
		}
		_lastServerVoucherEpoch = Math.Max(_lastServerVoucherEpoch, serverVoucherEpoch);
		long localId = Game1.player?.UniqueMultiplayerID ?? 0;
		int remoteBal = 0;
		if (vouchers != null && localId != 0 && vouchers.TryGetValue(localId, out int bal))
		{
			remoteBal = Math.Clamp(bal, 0, LedgerRules.MaxSaloonVoucher);
		}
		_lastAuthoritativeVoucher = remoteBal;
		_localVoucher = Math.Max(0, _lastAuthoritativeVoucher - Math.Max(0, _pendingVoucherSpend));
	}

	/// <summary>客机收到「看衣猜人」领奖回执后，立刻同步本地酒馆抵用券余额与今日已领标记。</summary>
	public void NoteLocalQuizClaimed(int totalDay, int currentVoucher)
	{
		int effectiveDay = totalDay > 0 ? totalDay : Today;
		if (effectiveDay > _remoteClaimedQuizDay)
		{
			_remoteClaimedQuizDay = effectiveDay;
		}
		if (!Context.IsOnHostComputer)
		{
			int clamped = Math.Clamp(currentVoucher, 0, LedgerRules.MaxSaloonVoucher);
			_lastAuthoritativeVoucher = clamped;
			_localVoucher = Math.Max(0, _lastAuthoritativeVoucher - Math.Max(0, _pendingVoucherSpend));
		}
	}

	/// <summary>客机跨日清零残留的在途核销挂账，并将本地余额恢复为最近一次房主权威余额。</summary>
	public void OnDayStartedFashionVoucher()
	{
		if (Context.IsOnHostComputer)
		{
			return;
		}
		_fashionVoucherDayGen++;
		_pendingVoucherSpend = 0;
		_localVoucher = Math.Clamp(_lastAuthoritativeVoucher, 0, LedgerRules.MaxSaloonVoucher);
	}

	/// <summary>回标题或换档时重置客户端抵用券与答题缓存状态。</summary>
	public void ResetFashionVoucherState()
	{
		_localVoucher = 0;
		_lastAuthoritativeVoucher = 0;
		_pendingVoucherSpend = 0;
		_clientVoucherEpoch = 0;
		_lastServerVoucherEpoch = 0;
		_remoteClaimedQuizDay = -1;
		_hostVoucherEpoch = 1;
		_fashionVoucherSession++;
		_fashionVoucherDayGen++;
	}

	/// <summary>获取当前本机农夫的星落餐吧酒馆抵用券余额（房主/分屏直读 Book，远端客机读本地缓存）。</summary>
	public int GetLocalSaloonVoucherBalance()
	{
		if (!Context.IsWorldReady)
		{
			return 0;
		}
		if (Context.IsOnHostComputer)
		{
			if (Book is not LedgerBook book)
			{
				return 0;
			}
			long key = NormalizeFashionFarmerKey(Game1.player?.UniqueMultiplayerID ?? 0);
			return GetBookVoucher(book, key);
		}
		return Math.Clamp(_localVoucher, 0, LedgerRules.MaxSaloonVoucher);
	}

	/// <summary>查询指定农夫今日是否已领取过「看衣猜人」奖励。</summary>
	public bool HasClaimedQuizToday(long farmerId)
	{
		if (!Context.IsWorldReady)
		{
			return false;
		}
		int today = Today;
		long targetKey = NormalizeFashionFarmerKey(farmerId);
		if (Context.IsOnHostComputer)
		{
			return Book is LedgerBook book && GetLastQuizClaimDay(book, targetKey) == today;
		}
		long localId = Game1.player?.UniqueMultiplayerID ?? 0;
		if ((farmerId == 0 || farmerId == localId) && _remoteClaimedQuizDay == today)
		{
			return true;
		}
		return Book is LedgerBook remoteBook && GetLastQuizClaimDay(remoteBook, targetKey) == today;
	}

	/// <summary>返回本机农夫在指定商店可用的酒馆抵用券余额（支持房主、同机分屏与已连线远端客机）。</summary>
	public int SaloonVoucherRoom(string shop)
	{
		if (!Enabled || !_config().EnableFashionEcosystem || !Context.IsWorldReady || !string.Equals(shop, LedgerRules.TabShop, StringComparison.OrdinalIgnoreCase))
		{
			return 0;
		}
		if (!Context.IsOnHostComputer && (Net?.Linked != true || DispatchVoucherSpendRpc == null))
		{
			return 0;
		}
		return GetLocalSaloonVoucherBalance();
	}

	/// <summary>
	/// 同步核销星落餐吧酒馆抵用券（供 ShopMenu.chargePlayer Prefix 调用，严禁 await）：
	/// 房主（含同机分屏）直接权威扣减并提示 HUD；远端已连线客机先扣本地缓存并挂起待确认额，异步发 RPC 校正。
	/// </summary>
	public int ConsumeSaloonVoucherSync(string shop, int maxNeeded)
	{
		if (!Enabled || !_config().EnableFashionEcosystem || !Context.IsWorldReady || maxNeeded <= 0 || !string.Equals(shop, LedgerRules.TabShop, StringComparison.OrdinalIgnoreCase))
		{
			return 0;
		}

		if (Context.IsOnHostComputer)
		{
			long farmerId = NormalizeFashionFarmerKey(Game1.player?.UniqueMultiplayerID ?? 0);
			string settlementId = $"vspend:{Today}:{farmerId}:{Guid.NewGuid():N}";
			if (SpendSaloonVoucherHost(farmerId, maxNeeded, settlementId, out int approved, out int remaining, out _, out _) && approved > 0)
			{
				Game1.addHUDMessage(new HUDMessage(
					Tr.Get("ledger.fashion.voucherHud", "酒馆抵用券抵扣 {{n}}g（剩余 {{left}}g）", ("n", approved), ("left", remaining)),
					HUDMessage.newQuest_type));
				return approved;
			}
			return 0;
		}

		if (Net?.Linked != true || DispatchVoucherSpendRpc == null)
		{
			return 0;
		}

		int used = Math.Min(maxNeeded, Math.Max(0, _localVoucher));
		if (used <= 0)
		{
			return 0;
		}

		_localVoucher = Math.Max(0, _localVoucher - used);
		_pendingVoucherSpend += used;
		long clientEpoch = ++_clientVoucherEpoch;
		long localFarmerId = Game1.player?.UniqueMultiplayerID ?? 0;
		string farmerName = Game1.player?.Name ?? "";
		string remoteSettlementId = $"vspend:{Today}:{localFarmerId}:{clientEpoch}:{Guid.NewGuid().ToString("N")[..8]}";
		int session = _fashionVoucherSession;
		int dayGen = _fashionVoucherDayGen;
		bool syncCompleted = false;
		bool syncRejected = false;
		bool dispatching = true;

		VoucherSpendRequest request = new VoucherSpendRequest(localFarmerId, farmerName, used, remoteSettlementId, clientEpoch);
		try
		{
			DispatchVoucherSpendRpc(request, reply =>
			{
				if (dispatching)
				{
					syncCompleted = true;
					if (reply == null || (!reply.Ok && !reply.Duplicate))
					{
						syncRejected = true;
					}
				}
				if (session != _fashionVoucherSession)
				{
					return;
				}
				bool sameDay = dayGen == _fashionVoucherDayGen;
				if (sameDay)
				{
					_pendingVoucherSpend = Math.Max(0, _pendingVoucherSpend - used);
				}

				if (reply != null && reply.ServerEpoch > 0)
				{
					if (reply.ServerEpoch >= _lastServerVoucherEpoch)
					{
						_lastServerVoucherEpoch = reply.ServerEpoch;
						_lastAuthoritativeVoucher = Math.Clamp(reply.RemainingVoucher, 0, LedgerRules.MaxSaloonVoucher);
					}
					_localVoucher = Math.Max(0, _lastAuthoritativeVoucher - _pendingVoucherSpend);
					if (!reply.Ok && !reply.Duplicate)
					{
						_log.Warn($"酒馆抵用券异步核销未通过（settlement={remoteSettlementId}，原因：{reply.Message}）。");
					}
					return;
				}

				if (reply is not { Ok: true } and not { Duplicate: true })
				{
					if (sameDay)
					{
						_localVoucher = Math.Min(LedgerRules.MaxSaloonVoucher, _localVoucher + used);
					}
					_log.Warn($"酒馆抵用券异步核销未通过（settlement={remoteSettlementId}，原因：{reply?.Message ?? "无回执"}）。");
				}
			});
		}
		catch (Exception ex)
		{
			dispatching = false;
			if (!syncCompleted && dayGen == _fashionVoucherDayGen)
			{
				_pendingVoucherSpend = Math.Max(0, _pendingVoucherSpend - used);
				_localVoucher = Math.Min(LedgerRules.MaxSaloonVoucher, _localVoucher + used);
			}
			_log.Warn($"酒馆抵用券异步核销派发异常：{ex.Message}");
			return 0;
		}
		dispatching = false;

		if (syncRejected)
		{
			return 0;
		}

		Game1.addHUDMessage(new HUDMessage(
			Tr.Get("ledger.fashion.voucherHud", "酒馆抵用券抵扣 {{n}}g（剩余 {{left}}g）", ("n", used), ("left", _localVoucher)),
			HUDMessage.newQuest_type));
		return used;
	}

	// ---------------- 内部辅助 ----------------

	private static void EnsureFashionCollections(LedgerBook book)
	{
		book.SaloonVouchers ??= new Dictionary<long, int>();
		book.LastQuizClaimDayByFarmer ??= new Dictionary<long, int>();
		book.AppliedFashionSettlements ??= new List<string>();
	}

	private static bool IsHostFarmerId(long farmerId)
	{
		if (farmerId == 0)
		{
			return true;
		}
		long hostUid = Game1.MasterPlayer?.UniqueMultiplayerID ?? (Context.IsMainPlayer ? Game1.player?.UniqueMultiplayerID ?? 0 : 0);
		return hostUid != 0 && farmerId == hostUid;
	}

	private static bool MatchesFashionFarmerDebt(Debt debt, long farmerId)
	{
		long hostUid = Game1.MasterPlayer?.UniqueMultiplayerID ?? (Context.IsMainPlayer ? Game1.player?.UniqueMultiplayerID ?? 0 : 0);
		bool isHost = farmerId == 0 || (hostUid != 0 && farmerId == hostUid);
		if (isHost)
		{
			return debt.Farmer == 0 || (hostUid != 0 && debt.Farmer == hostUid);
		}
		return debt.Farmer == farmerId;
	}

	private static int GetBookVoucher(LedgerBook book, long normalizedKey)
	{
		if (book.SaloonVouchers == null)
		{
			return 0;
		}
		int total = book.SaloonVouchers.TryGetValue(normalizedKey, out int bal) ? Math.Max(0, bal) : 0;
		if (normalizedKey != 0 && IsHostFarmerId(normalizedKey) && book.SaloonVouchers.TryGetValue(0, out int legacyZero) && legacyZero > 0)
		{
			total += legacyZero;
		}
		return Math.Clamp(total, 0, LedgerRules.MaxSaloonVoucher);
	}

	private static void SetBookVoucher(LedgerBook book, long normalizedKey, int value)
	{
		book.SaloonVouchers ??= new Dictionary<long, int>();
		if (normalizedKey != 0 && IsHostFarmerId(normalizedKey))
		{
			book.SaloonVouchers.Remove(0);
		}
		book.SaloonVouchers[normalizedKey] = Math.Clamp(value, 0, LedgerRules.MaxSaloonVoucher);
	}

	private static int GetLastQuizClaimDay(LedgerBook book, long normalizedKey)
	{
		if (book.LastQuizClaimDayByFarmer == null)
		{
			return -1;
		}
		if (book.LastQuizClaimDayByFarmer.TryGetValue(normalizedKey, out int day))
		{
			return day;
		}
		if (normalizedKey != 0 && IsHostFarmerId(normalizedKey) && book.LastQuizClaimDayByFarmer.TryGetValue(0, out int legacyDay))
		{
			return legacyDay;
		}
		return -1;
	}

	private static void SetLastQuizClaimDay(LedgerBook book, long normalizedKey, int totalDay)
	{
		book.LastQuizClaimDayByFarmer ??= new Dictionary<long, int>();
		if (normalizedKey != 0 && IsHostFarmerId(normalizedKey))
		{
			book.LastQuizClaimDayByFarmer.Remove(0);
		}
		book.LastQuizClaimDayByFarmer[normalizedKey] = totalDay;
	}

	private static bool ContainsFashionSettlement(LedgerBook book, string settlementId)
	{
		if (book.AppliedFashionSettlements == null || string.IsNullOrWhiteSpace(settlementId))
		{
			return false;
		}
		for (int i = 0; i < book.AppliedFashionSettlements.Count; i++)
		{
			if (string.Equals(book.AppliedFashionSettlements[i], settlementId, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private static void RecordFashionSettlement(LedgerBook book, string settlementId)
	{
		if (string.IsNullOrWhiteSpace(settlementId))
		{
			return;
		}
		book.AppliedFashionSettlements ??= new List<string>();
		if (ContainsFashionSettlement(book, settlementId))
		{
			return;
		}
		book.AppliedFashionSettlements.Add(settlementId);
		while (book.AppliedFashionSettlements.Count > LedgerRules.MaxFashionSettlementHistory)
		{
			book.AppliedFashionSettlements.RemoveAt(0);
		}
	}

	private static string ResolveFashionFarmerName(long farmerId)
	{
		if (farmerId == 0)
		{
			return "";
		}
		long hostUid = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0;
		if (hostUid != 0 && farmerId == hostUid)
		{
			return "";
		}
		return Game1.GetPlayer(farmerId)?.Name ?? "";
	}

	private static string BuildQuizSettlementMessage(int paidDownTab, int addedVoucher, int currentVoucher, bool capped)
	{
		if (paidDownTab > 0 && addedVoucher > 0)
		{
			return capped
				? Tr.Get("ledger.fashion.quizPaidAndCapped", "已冲抵格斯酒账 {{paid}}g，余下计入 {{added}}g 抵用券（已达 {{max}}g 上限）。", ("paid", paidDownTab), ("added", addedVoucher), ("max", LedgerRules.MaxSaloonVoucher))
				: Tr.Get("ledger.fashion.quizPaidAndVoucher", "已冲抵格斯酒账 {{paid}}g，余下 {{added}}g 存入酒馆抵用券（当前 {{bal}}g）。", ("paid", paidDownTab), ("added", addedVoucher), ("bal", currentVoucher));
		}
		if (paidDownTab > 0)
		{
			return capped
				? Tr.Get("ledger.fashion.quizPaidVoucherFull", "已冲抵格斯酒账 {{paid}}g，酒馆抵用券已达 {{max}}g 上限。", ("paid", paidDownTab), ("max", LedgerRules.MaxSaloonVoucher))
				: Tr.Get("ledger.fashion.quizPaidOnly", "已替你冲抵格斯酒账 {{paid}}g！", ("paid", paidDownTab));
		}
		if (addedVoucher > 0)
		{
			return capped
				? Tr.Get("ledger.fashion.quizVoucherCapped", "获得 {{added}}g 酒馆抵用券，已达 {{max}}g 上限（格斯餐吧结账自动抵扣）。", ("added", addedVoucher), ("max", LedgerRules.MaxSaloonVoucher))
				: Tr.Get("ledger.fashion.quizVoucherAdded", "获得 {{added}}g 酒馆抵用券（当前 {{bal}}g，格斯餐吧结账自动抵扣）。", ("added", addedVoucher), ("bal", currentVoucher));
		}
		return Tr.Get("ledger.fashion.quizVoucherAtCap", "酒馆抵用券已达 {{max}}g 上限，先去格斯餐吧花掉一点再来领吧！", ("max", LedgerRules.MaxSaloonVoucher));
	}

	private void NotifySaloonVouchersChanged()
	{
		Action<Dictionary<long, int>>? handler = OnSaloonVouchersChanged;
		if (handler == null)
		{
			return;
		}
		try
		{
			handler(ExportSaloonVouchers());
		}
		catch (Exception ex)
		{
			_log.Warn($"风尚账本：广播抵用券变更通知失败：{ex.Message}");
		}
	}
}
