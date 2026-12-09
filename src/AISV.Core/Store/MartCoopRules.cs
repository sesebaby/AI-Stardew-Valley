using System;
using System.Collections.Generic;
using System.Linq;

namespace AISV.Core.Store;

/// <summary>货架单格联机编辑租约（Host CAS 防并发写坏格子）。</summary>
public sealed record MartSlotLease(string ShelfId, int SlotIndex, long FarmerId, string FarmerName, int ExpireTick);

/// <summary>收银台单顾客联机结账租约（Host CAS 防双人同时结账刷金币）。</summary>
public sealed record MartCashierClaim(string VisitId, long FarmerId, string FarmerName, int ExpireTick);

/// <summary>
/// 房主侧货架格 CAS 锁登记簿：同一时间每格只允许一位农夫持有编辑租约，
/// 支持同人续期、超时自动回收、断线/关菜单释放。
/// </summary>
public sealed class MartSlotLockBook
{
	public const int DefaultTtlTicks = 1800;

	private readonly object _gate = new object();

	private readonly Dictionary<string, MartSlotLease> _leases = new Dictionary<string, MartSlotLease>(StringComparer.OrdinalIgnoreCase);

	private static string Key(string shelfId, int slotIndex) => $"{shelfId.Trim()}#{slotIndex}";

	/// <summary>尝试获取或续期货架单格租约（默认 1800 tick）。</summary>
	public bool TryAcquire(string shelfId, int slotIndex, long farmerId, string farmerName, int nowTick, out string ownerName)
		=> TryAcquire(shelfId, slotIndex, farmerId, farmerName, nowTick, DefaultTtlTicks, out ownerName);

	/// <summary>尝试获取或续期货架单格租约。</summary>
	public bool TryAcquire(string shelfId, int slotIndex, long farmerId, string farmerName, int nowTick, int ttlTicks, out string ownerName)
	{
		if (string.IsNullOrWhiteSpace(shelfId) || slotIndex < 0)
		{
			ownerName = "";
			return false;
		}
		string normShelf = shelfId.Trim();
		string key = Key(normShelf, slotIndex);
		string cleanName = string.IsNullOrWhiteSpace(farmerName) ? farmerId.ToString() : farmerName.Trim();
		int expire = nowTick + Math.Max(0, ttlTicks);

		lock (_gate)
		{
			if (_leases.TryGetValue(key, out MartSlotLease? existing))
			{
				if (nowTick >= existing.ExpireTick)
				{
					_leases.Remove(key);
				}
				else if (existing.FarmerId == farmerId)
				{
					string renewedName = string.IsNullOrWhiteSpace(farmerName) ? existing.FarmerName : cleanName;
					_leases[key] = existing with { FarmerName = renewedName, ExpireTick = expire };
					ownerName = renewedName;
					return true;
				}
				else
				{
					ownerName = existing.FarmerName;
					return false;
				}
			}

			_leases[key] = new MartSlotLease(normShelf, slotIndex, farmerId, cleanName, expire);
			ownerName = cleanName;
			return true;
		}
	}

	/// <summary>检查某位农夫当前是否持有该格租约（或该格当前无人占用）。</summary>
	public bool CanOperate(string shelfId, int slotIndex, long farmerId, int nowTick, out string ownerName)
	{
		if (string.IsNullOrWhiteSpace(shelfId) || slotIndex < 0)
		{
			ownerName = "";
			return false;
		}
		string key = Key(shelfId.Trim(), slotIndex);
		lock (_gate)
		{
			if (_leases.TryGetValue(key, out MartSlotLease? existing))
			{
				if (nowTick >= existing.ExpireTick)
				{
					_leases.Remove(key);
					ownerName = "";
					return true;
				}
				ownerName = existing.FarmerName;
				return existing.FarmerId == farmerId;
			}
			ownerName = "";
			return true;
		}
	}

	/// <summary>读取当前未过期的租约（过期则清理并返回 null）。</summary>
	public MartSlotLease? GetLease(string shelfId, int slotIndex, int nowTick)
	{
		if (string.IsNullOrWhiteSpace(shelfId) || slotIndex < 0)
		{
			return null;
		}
		string key = Key(shelfId.Trim(), slotIndex);
		lock (_gate)
		{
			if (_leases.TryGetValue(key, out MartSlotLease? existing))
			{
				if (nowTick >= existing.ExpireTick)
				{
					_leases.Remove(key);
					return null;
				}
				return existing;
			}
			return null;
		}
	}

	/// <summary>由持有者释放单个格子的租约。</summary>
	public bool Release(string shelfId, int slotIndex, long farmerId)
	{
		if (string.IsNullOrWhiteSpace(shelfId) || slotIndex < 0)
		{
			return false;
		}
		string key = Key(shelfId.Trim(), slotIndex);
		lock (_gate)
		{
			if (_leases.TryGetValue(key, out MartSlotLease? existing) && existing.FarmerId == farmerId)
			{
				_leases.Remove(key);
				return true;
			}
			return false;
		}
	}

	/// <summary>断线或关界面时释放该农夫持有的全部货架格租约。</summary>
	public int ReleaseFarmer(long farmerId)
	{
		lock (_gate)
		{
			List<string> remove = new List<string>();
			foreach (KeyValuePair<string, MartSlotLease> kv in _leases)
			{
				if (kv.Value.FarmerId == farmerId)
				{
					remove.Add(kv.Key);
				}
			}
			for (int i = 0; i < remove.Count; i++)
			{
				_leases.Remove(remove[i]);
			}
			return remove.Count;
		}
	}

	/// <summary>扫描并清理已过期的货架格租约。</summary>
	public int SweepExpired(int nowTick)
	{
		lock (_gate)
		{
			List<string> expired = new List<string>();
			foreach (KeyValuePair<string, MartSlotLease> kv in _leases)
			{
				if (nowTick >= kv.Value.ExpireTick)
				{
					expired.Add(kv.Key);
				}
			}
			for (int i = 0; i < expired.Count; i++)
			{
				_leases.Remove(expired[i]);
			}
			return expired.Count;
		}
	}

	/// <summary>清空全部租约。</summary>
	public void Clear()
	{
		lock (_gate)
		{
			_leases.Clear();
		}
	}
}

/// <summary>
/// 房主侧收银台 CAS 租约登记簿（按 VisitId 互斥 + 幂等已结算集）：
/// 防止两名农夫同时给同一位顾客结账或因重发 RPC 重复入账金币。
/// </summary>
public sealed class MartCashierLease
{
	public const int DefaultTtlTicks = 1800;

	private readonly object _gate = new object();

	private readonly Dictionary<string, MartCashierClaim> _claims = new Dictionary<string, MartCashierClaim>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _settledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>已原子结算过的 VisitId 集合快照。</summary>
	public IReadOnlyCollection<string> SettledIds
	{
		get
		{
			lock (_gate)
			{
				return _settledIds.ToArray();
			}
		}
	}

	public bool IsSettled(string visitId)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			return false;
		}
		lock (_gate)
		{
			return _settledIds.Contains(visitId.Trim());
		}
	}

	/// <summary>尝试认领顾客收银权（默认 1800 tick）。</summary>
	public bool TryClaim(string visitId, long farmerId, string farmerName, int nowTick, out string holderName)
		=> TryClaim(visitId, farmerId, farmerName, nowTick, DefaultTtlTicks, out holderName);

	/// <summary>尝试认领顾客收银权。</summary>
	public bool TryClaim(string visitId, long farmerId, string farmerName, int nowTick, int ttlTicks, out string holderName)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			holderName = "";
			return false;
		}
		string key = visitId.Trim();
		string cleanName = string.IsNullOrWhiteSpace(farmerName) ? farmerId.ToString() : farmerName.Trim();
		int expire = nowTick + Math.Max(0, ttlTicks);

		lock (_gate)
		{
			if (_settledIds.Contains(key))
			{
				holderName = "";
				return false;
			}
			if (_claims.TryGetValue(key, out MartCashierClaim? existing))
			{
				if (nowTick >= existing.ExpireTick)
				{
					_claims.Remove(key);
				}
				else if (existing.FarmerId == farmerId)
				{
					string renewedName = string.IsNullOrWhiteSpace(farmerName) ? existing.FarmerName : cleanName;
					_claims[key] = existing with { FarmerName = renewedName, ExpireTick = expire };
					holderName = renewedName;
					return true;
				}
				else
				{
					holderName = existing.FarmerName;
					return false;
				}
			}

			_claims[key] = new MartCashierClaim(key, farmerId, cleanName, expire);
			holderName = cleanName;
			return true;
		}
	}

	/// <summary>原子提交结算：必须持有未过期的有效收银认领，同一 VisitId 仅允许成功一次，重复 RPC 一律拒绝。</summary>
	public bool TrySettle(string visitId, long farmerId, out string reason)
		=> TrySettle(visitId, farmerId, nowTick: -1, checkExpiry: false, out reason);

	/// <summary>原子提交结算（带当前 tick 超时检查）：必须持有属于该农夫的未过期认领，同一 VisitId 仅允许成功一次。</summary>
	public bool TrySettle(string visitId, long farmerId, int nowTick, out string reason)
		=> TrySettle(visitId, farmerId, nowTick, checkExpiry: true, out reason);

	private bool TrySettle(string visitId, long farmerId, int nowTick, bool checkExpiry, out string reason)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			reason = "invalid_visit";
			return false;
		}
		string key = visitId.Trim();
		lock (_gate)
		{
			if (_settledIds.Contains(key))
			{
				reason = "already_settled";
				return false;
			}
			if (!_claims.TryGetValue(key, out MartCashierClaim? existing))
			{
				reason = "not_claimed";
				return false;
			}
			if (checkExpiry && nowTick >= existing.ExpireTick)
			{
				_claims.Remove(key);
				reason = "not_claimed";
				return false;
			}
			if (existing.FarmerId != farmerId)
			{
				reason = "claimed_by_other";
				return false;
			}
			_claims.Remove(key);
			_settledIds.Add(key);
			reason = "";
			return true;
		}
	}

	/// <summary>标记某笔由房主本地自动/手动完成的结算，防止农场帮手再认领。</summary>
	public void MarkSettled(string visitId)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			return;
		}
		string key = visitId.Trim();
		lock (_gate)
		{
			_claims.Remove(key);
			_settledIds.Add(key);
		}
	}

	/// <summary>获取当前未过期的收银认领。</summary>
	public MartCashierClaim? GetClaim(string visitId, int nowTick)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			return null;
		}
		string key = visitId.Trim();
		lock (_gate)
		{
			if (_claims.TryGetValue(key, out MartCashierClaim? existing))
			{
				if (nowTick >= existing.ExpireTick)
				{
					_claims.Remove(key);
					return null;
				}
				return existing;
			}
			return null;
		}
	}

	/// <summary>获取当前所有活跃收银认领快照。</summary>
	public IReadOnlyList<MartCashierClaim> ActiveClaims(int nowTick)
	{
		lock (_gate)
		{
			SweepExpiredLocked(nowTick, null);
			return _claims.Values.ToList();
		}
	}

	/// <summary>取消收银认领（仅持有者可释放）。</summary>
	public bool Release(string visitId, long farmerId)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			return false;
		}
		string key = visitId.Trim();
		lock (_gate)
		{
			if (_claims.TryGetValue(key, out MartCashierClaim? existing) && existing.FarmerId == farmerId)
			{
				_claims.Remove(key);
				return true;
			}
			return false;
		}
	}

	/// <summary>断线或退单时释放该农夫持有的全部收银认领。</summary>
	public int ReleaseFarmer(long farmerId) => ReleaseFarmer(farmerId, null);

	/// <summary>断线或退单时释放该农夫持有的全部收银认领，并可收集释放的 VisitId。</summary>
	public int ReleaseFarmer(long farmerId, ICollection<string>? releasedVisitIds)
	{
		lock (_gate)
		{
			List<string> remove = new List<string>();
			foreach (KeyValuePair<string, MartCashierClaim> kv in _claims)
			{
				if (kv.Value.FarmerId == farmerId)
				{
					remove.Add(kv.Key);
				}
			}
			for (int i = 0; i < remove.Count; i++)
			{
				_claims.Remove(remove[i]);
				releasedVisitIds?.Add(remove[i]);
			}
			return remove.Count;
		}
	}

	/// <summary>清理过期收银认领。</summary>
	public int SweepExpired(int nowTick) => SweepExpired(nowTick, null);

	/// <summary>清理过期收银认领，并可收集过期的 VisitId。</summary>
	public int SweepExpired(int nowTick, ICollection<string>? expiredVisitIds)
	{
		lock (_gate)
		{
			return SweepExpiredLocked(nowTick, expiredVisitIds);
		}
	}

	private int SweepExpiredLocked(int nowTick, ICollection<string>? expiredVisitIds)
	{
		List<string> expired = new List<string>();
		foreach (KeyValuePair<string, MartCashierClaim> kv in _claims)
		{
			if (nowTick >= kv.Value.ExpireTick)
			{
				expired.Add(kv.Key);
			}
		}
		for (int i = 0; i < expired.Count; i++)
		{
			_claims.Remove(expired[i]);
			expiredVisitIds?.Add(expired[i]);
		}
		return expired.Count;
	}

	/// <summary>换天或返回标题时清空认领与已结算记录。</summary>
	public void Reset()
	{
		lock (_gate)
		{
			_claims.Clear();
			_settledIds.Clear();
		}
	}
}
