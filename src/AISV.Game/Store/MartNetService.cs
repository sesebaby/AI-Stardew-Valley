using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Net;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>
/// 农夫小超市联机服务：
/// - 货架格操作与 CAS 租约（"mart.slot_lock" / "mart.slot_unlock" / "mart.slot_op"）仅在房主修改共享库存；
/// - 收银台 CAS 租约与原子结算（"mart.checkout_claim" / "mart.checkout_commit" / "mart.checkout_cancel"）防双人结账刷金币；
/// - 广播 "mart.queue" 频道摘要（排队人数与当前收银员），并处理断线/换天/回标题清理。
/// </summary>
public sealed class MartNetService
{
	public const string SlotLockOp = "mart.slot_lock";

	public const string SlotUnlockOp = "mart.slot_unlock";

	public const string SlotOpName = "mart.slot_op";

	public const string CheckoutClaimOp = "mart.checkout_claim";

	public const string CheckoutCommitOp = "mart.checkout_commit";

	public const string CheckoutCancelOp = "mart.checkout_cancel";

	public const string QueueChannel = "mart.queue";

	public const string EffectOp = "mart.effect";

	public sealed record SlotLockRequest(string ShelfId, int SlotIndex, string FarmerName = "");

	public sealed record SlotLockReply(bool Ok, string OwnerName = "", string Reason = "");

	public sealed record SlotOpRequest(
		string ShelfId,
		int SlotIndex,
		string Op,
		string ItemId = "",
		int Qty = 0,
		int Quality = 0,
		int PricePct = 100,
		bool Locked = false,
		string Origin = "",
		int StockedDay = 0,
		string FarmerName = "");

	public sealed record SlotOpReply(
		bool Ok,
		int AffectedQty = 0,
		int PricePct = 100,
		bool Locked = false,
		string ItemId = "",
		int Stack = 0,
		int Quality = 0,
		string Reason = "");

	public sealed record CheckoutClaimRequest(string VisitId = "", string FarmerName = "");

	public sealed record CheckoutLineDto(string ItemId, string DisplayName, int Stack, int Quality, int UnitPrice, int Total);

	public sealed record CheckoutSnapshot(
		bool Ok,
		string VisitId = "",
		string CustomerNpc = "",
		string CustomerName = "",
		List<CheckoutLineDto>? Lines = null,
		int Total = 0,
		int Paid = 0,
		string HolderName = "",
		string Reason = "");

	public sealed record CheckoutCommitRequest(string VisitId, int GivenChange, double Seconds, string FarmerName = "");

	public sealed record CheckoutCommitReply(
		bool Ok,
		bool ExactChange = false,
		int Total = 0,
		int Tip = 0,
		int GoldDelta = 0,
		string Toast = "",
		string Reason = "");

	public sealed record CheckoutCancelRequest(string VisitId);

	public sealed record MartQueueSummary(int QueuedCount, string ActiveCashierName = "", string ActiveVisitId = "", string NextCustomerName = "");

	public sealed record MartEffectNotice(int GoldDelta = 0, string Hud = "", string Sound = "");

	private static class MartVisitReflect
	{
		private const BindingFlags PrivateInst = BindingFlags.Instance | BindingFlags.NonPublic;

		private static readonly Type MartType = typeof(MartService);
		private static readonly FieldInfo? QueueField = MartType.GetField("_queue", PrivateInst);
		private static readonly FieldInfo? VisitsField = MartType.GetField("_visits", PrivateInst);
		private static readonly MethodInfo? OnDutyMethod = MartType.GetMethod("OnDuty", PrivateInst);

		private static readonly Type? VisitType = MartType.GetNestedType("Visit", PrivateInst);
		private static readonly Type? StageType = MartType.GetNestedType("Stage", PrivateInst);
		private static readonly object? StageWaiting = StageType != null ? Enum.Parse(StageType, "Waiting") : null;

		private static readonly FieldInfo? RealField = VisitType?.GetField("Real");
		private static readonly FieldInfo? LinesField = VisitType?.GetField("Lines");
		private static readonly FieldInfo? StageField = VisitType?.GetField("Stage");
		private static readonly FieldInfo? ServingField = VisitType?.GetField("Serving");
		private static readonly FieldInfo? SettledField = VisitType?.GetField("Settled");
		private static readonly FieldInfo? BargainReadyField = VisitType?.GetField("IsBargainReady");
		private static readonly FieldInfo? BargainActiveField = VisitType?.GetField("IsBargainActive");

		public static bool Available =>
			QueueField != null && VisitsField != null && VisitType != null
			&& StageWaiting != null && RealField != null && LinesField != null && StageField != null
			&& ServingField != null && SettledField != null;

		public static IList? QueueOf(MartService mart) => QueueField?.GetValue(mart) as IList;

		public static IList? VisitsOf(MartService mart) => VisitsField?.GetValue(mart) as IList;

		public static bool IsOnDuty(MartService mart, string role) =>
			OnDutyMethod?.Invoke(mart, new object[] { role }) is true;

		public static NPC? RealOf(object visit) => RealField?.GetValue(visit) as NPC;

		public static List<Line>? LinesOf(object visit) => LinesField?.GetValue(visit) as List<Line>;

		public static bool IsWaiting(object visit) =>
			StageField != null && StageWaiting != null && Equals(StageField.GetValue(visit), StageWaiting);

		public static bool IsServing(object visit) => ServingField?.GetValue(visit) is true;

		public static void SetServing(object visit, bool value) => ServingField?.SetValue(visit, value);

		public static bool IsSettled(object visit) => SettledField?.GetValue(visit) is true;

		public static bool IsBargainReady(object visit) => BargainReadyField?.GetValue(visit) is true;

		public static bool IsBargainActive(object visit) => BargainActiveField?.GetValue(visit) is true;
	}

	private readonly NetSync _net;

	private readonly MartService _mart;

	private readonly Func<ModConfig> _config;

	private readonly Func<bool>? _parityOn;

	private readonly ILog _log;

	private readonly Random _random = new Random();

	private readonly ConditionalWeakTable<object, string> _visitIds = new ConditionalWeakTable<object, string>();

	private readonly Dictionary<string, WeakReference<object>> _visitsById = new Dictionary<string, WeakReference<object>>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _claimedPaid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private bool _wired;

	public MartNetService(NetSync net, MartService mart, Func<ModConfig> config, ILog? log = null, Func<bool>? parityOn = null)
	{
		_net = net ?? throw new ArgumentNullException(nameof(net));
		_mart = mart ?? throw new ArgumentNullException(nameof(mart));
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_log = log ?? new NullLog();
		_parityOn = parityOn;
		_mart.Net = this;
		Wire();
	}

	public MartSlotLockBook SlotLocks { get; } = new MartSlotLockBook();

	public MartCashierLease CashierLeases { get; } = new MartCashierLease();

	public MartQueueSummary? RemoteQueue { get; private set; }

	public bool CanCoopMart => IsMartRpcEnabled && _net.Linked;

	public bool IsParityEnabled
	{
		get
		{
			ModConfig c = _config();
			return c.ModOn && (_parityOn?.Invoke() ?? true);
		}
	}

	private bool IsMartRpcEnabled
	{
		get
		{
			ModConfig c = _config();
			return c.ModOn && c.FarmerMart && (_parityOn?.Invoke() ?? true);
		}
	}

	public void Wire()
	{
		if (_wired)
		{
			return;
		}
		_wired = true;
		_net.On<SlotLockRequest>(SlotLockOp, (from, req) => Context.IsMainPlayer ? HandleSlotLock(from, req) : null);
		_net.On<SlotLockRequest>(SlotUnlockOp, (from, req) => Context.IsMainPlayer ? HandleSlotUnlock(from, req) : null);
		_net.On<SlotOpRequest>(SlotOpName, (from, req) => Context.IsMainPlayer ? HandleSlotOp(from, req) : null);
		_net.On<CheckoutClaimRequest>(CheckoutClaimOp, (from, req) => Context.IsMainPlayer ? HandleCheckoutClaim(from, req) : null);
		_net.On<CheckoutCommitRequest>(CheckoutCommitOp, (from, req) => Context.IsMainPlayer ? HandleCheckoutCommit(from, req) : null);
		_net.On<CheckoutCancelRequest>(CheckoutCancelOp, (from, req) =>
		{
			if (Context.IsMainPlayer)
			{
				HandleCheckoutCancel(from, req);
			}
		});
		_net.On<MartEffectNotice>(EffectOp, (_, notice) => ApplyEffect(notice));
		_net.Channel(QueueChannel, ExportQueueSummary, ImportQueueSummary);
	}

	// ---------------- 客户端请求辅助 ----------------

	public void RequestSlotLock(string shelfId, int slotIndex, Action<SlotLockReply?> reply)
	{
		string farmerName = Game1.player?.Name ?? "";
		_net.Ask<SlotLockRequest, SlotLockReply>(SlotLockOp, new SlotLockRequest(shelfId, slotIndex, farmerName), reply);
	}

	public void RequestSlotUnlock(string shelfId, int slotIndex, Action<SlotLockReply?>? reply = null)
	{
		string farmerName = Game1.player?.Name ?? "";
		if (reply != null)
		{
			_net.Ask<SlotLockRequest, SlotLockReply>(SlotUnlockOp, new SlotLockRequest(shelfId, slotIndex, farmerName), reply);
		}
		else
		{
			_net.ToHost(SlotUnlockOp, new SlotLockRequest(shelfId, slotIndex, farmerName));
		}
	}

	public void RequestSlotOp(SlotOpRequest request, Action<SlotOpReply?> reply)
	{
		SlotOpRequest withName = string.IsNullOrEmpty(request.FarmerName)
			? request with { FarmerName = Game1.player?.Name ?? "" }
			: request;
		_net.Ask<SlotOpRequest, SlotOpReply>(SlotOpName, withName, reply);
	}

	public void RequestCheckoutClaim(string visitId, Action<CheckoutSnapshot?> reply)
	{
		string farmerName = Game1.player?.Name ?? "";
		_net.Ask<CheckoutClaimRequest, CheckoutSnapshot>(CheckoutClaimOp, new CheckoutClaimRequest(visitId, farmerName), reply);
	}

	public void RequestCheckoutCommit(string visitId, int givenChange, double seconds, Action<CheckoutCommitReply?> reply)
	{
		string farmerName = Game1.player?.Name ?? "";
		_net.Ask<CheckoutCommitRequest, CheckoutCommitReply>(CheckoutCommitOp, new CheckoutCommitRequest(visitId, givenChange, seconds, farmerName), reply);
	}

	public void RequestCheckoutCancel(string visitId)
	{
		_net.ToHost(CheckoutCancelOp, new CheckoutCancelRequest(visitId));
	}

	// ---------------- 生命周期与清理 ----------------

	public void OnPeerDisconnected(PeerDisconnectedEventArgs e) => OnPeerDisconnected(e.Peer.PlayerID);

	public void OnPeerDisconnected(long farmerId)
	{
		SlotLocks.ReleaseFarmer(farmerId);
		List<string> released = new List<string>();
		CashierLeases.ReleaseFarmer(farmerId, released);
		for (int i = 0; i < released.Count; i++)
		{
			ReleaseVisitServing(released[i]);
		}
	}

	public void OnDayEnding() => Reset();

	public void OnReturnedToTitle() => Reset();

	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		if (Game1.ticks % 60 != 0)
		{
			return;
		}
		SlotLocks.SweepExpired(Game1.ticks);
		List<string> expired = new List<string>();
		CashierLeases.SweepExpired(Game1.ticks, expired);
		for (int i = 0; i < expired.Count; i++)
		{
			ReleaseVisitServing(expired[i]);
		}
	}

	public void Reset()
	{
		if (Context.IsWorldReady && Context.IsMainPlayer)
		{
			foreach (MartCashierClaim claim in CashierLeases.ActiveClaims(Game1.ticks))
			{
				ReleaseVisitServing(claim.VisitId);
			}
		}
		SlotLocks.Clear();
		CashierLeases.Reset();
		_visitsById.Clear();
		_claimedPaid.Clear();
		RemoteQueue = null;
	}

	public bool IsQueueHeadClaimedByOther(long hostFarmerId, out string holderName, out string customerName)
	{
		holderName = "";
		customerName = "";
		IReadOnlyList<MartCashierClaim> claims = CashierLeases.ActiveClaims(Game1.ticks);
		if (claims.Count == 0 || !MartVisitReflect.Available || MartVisitReflect.QueueOf(_mart) is not IList queue || queue.Count == 0)
		{
			return false;
		}
		object? head = queue[0];
		if (head == null)
		{
			return false;
		}
		string headId = EnsureVisitId(head);
		for (int i = 0; i < claims.Count; i++)
		{
			MartCashierClaim c = claims[i];
			if (c.FarmerId != hostFarmerId && string.Equals(c.VisitId, headId, StringComparison.OrdinalIgnoreCase))
			{
				holderName = c.FarmerName;
				NPC? real = MartVisitReflect.RealOf(head);
				customerName = real != null ? _mart.Display(real.Name) : "";
				return true;
			}
		}
		return false;
	}

	public bool CanHostOperateSlot(Furniture shelf, int slotIndex, long hostFarmerId, out string ownerName)
	{
		string key = ShelfKeyOf(shelf);
		if (string.IsNullOrEmpty(key))
		{
			ownerName = "";
			return true;
		}
		return SlotLocks.CanOperate(key, slotIndex, hostFarmerId, Game1.ticks, out ownerName);
	}

	public bool HasAnyRemoteSlotLock(Furniture shelf, long hostFarmerId, out string ownerName)
	{
		string key = ShelfKeyOf(shelf);
		if (string.IsNullOrEmpty(key))
		{
			ownerName = "";
			return false;
		}
		Inventory slots = MartShelves.Slots(shelf);
		for (int i = 0; i < slots.Count; i++)
		{
			if (!SlotLocks.CanOperate(key, i, hostFarmerId, Game1.ticks, out ownerName))
			{
				return true;
			}
		}
		ownerName = "";
		return false;
	}

	// ---------------- 房主：货架格 CAS 与库存变更 ----------------

	private SlotLockReply HandleSlotLock(long from, SlotLockRequest req)
	{
		if (!IsMartRpcEnabled)
		{
			return new SlotLockReply(false, Reason: "disabled");
		}
		if (!_net.IsLinkedFarmhand(from) || Game1.GetPlayer(from, onlyOnline: true) == null)
		{
			return new SlotLockReply(false, Reason: "not_connected");
		}
		if (FindShelf(req.ShelfId) is not Furniture shelf)
		{
			return new SlotLockReply(false, Reason: "shelf_not_found");
		}
		string shelfKey = ShelfKeyOf(shelf);
		Inventory slots = MartShelves.Slots(shelf);
		if (req.SlotIndex < 0 || req.SlotIndex >= slots.Count)
		{
			return new SlotLockReply(false, Reason: "invalid_slot");
		}
		string farmerName = ResolveFarmerName(from, req.FarmerName);
		bool ok = SlotLocks.TryAcquire(shelfKey, req.SlotIndex, from, farmerName, Game1.ticks, MartSlotLockBook.DefaultTtlTicks, out string ownerName);
		return new SlotLockReply(ok, ownerName, ok ? "" : "locked_by_other");
	}

	private SlotLockReply HandleSlotUnlock(long from, SlotLockRequest req)
	{
		string shelfKey = FindShelf(req.ShelfId) is Furniture shelf ? ShelfKeyOf(shelf) : (req.ShelfId ?? "").Trim();
		bool ok = SlotLocks.Release(shelfKey, req.SlotIndex, from);
		return new SlotLockReply(ok, ResolveFarmerName(from, req.FarmerName), ok ? "" : "not_owner");
	}

	private SlotOpReply HandleSlotOp(long from, SlotOpRequest req)
	{
		if (!IsMartRpcEnabled)
		{
			return new SlotOpReply(false, Reason: "disabled");
		}
		if (!_net.IsLinkedFarmhand(from) || Game1.GetPlayer(from, onlyOnline: true) == null)
		{
			return new SlotOpReply(false, Reason: "not_connected");
		}
		if (FindShelf(req.ShelfId) is not Furniture shelf)
		{
			return new SlotOpReply(false, Reason: "shelf_not_found");
		}
		string shelfKey = ShelfKeyOf(shelf);
		string op = (req.Op ?? "").Trim().ToLowerInvariant();
		string farmerName = ResolveFarmerName(from, req.FarmerName);

		if (op == "price_all")
		{
			return HandlePriceAll(from, req, shelf, shelfKey, farmerName);
		}
		Inventory slots = MartShelves.Slots(shelf);
		if (req.SlotIndex < 0 || req.SlotIndex >= slots.Count)
		{
			return new SlotOpReply(false, Reason: "invalid_slot");
		}
		if (!SlotLocks.CanOperate(shelfKey, req.SlotIndex, from, Game1.ticks, out string ownerName))
		{
			return new SlotOpReply(false, Reason: $"locked_by:{ownerName}");
		}
		bool hadLease = SlotLocks.GetLease(shelfKey, req.SlotIndex, Game1.ticks)?.FarmerId == from;

		SlotOpReply reply = op switch
		{
			"put" => ApplyPut(shelf, req),
			"take" => ApplyTake(shelf, req.SlotIndex, req.Qty),
			"price" => ApplyPrice(shelf, req.SlotIndex, req.PricePct),
			"lock" => ApplyItemLock(shelf, req.SlotIndex, req.Locked),
			_ => new SlotOpReply(false, Reason: "unknown_op")
		};

		if (hadLease)
		{
			SlotLocks.TryAcquire(shelfKey, req.SlotIndex, from, farmerName, Game1.ticks, MartSlotLockBook.DefaultTtlTicks, out _);
		}
		if (reply.Ok)
		{
			RefreshShopDisplay();
		}
		return reply;
	}

	private SlotOpReply HandlePriceAll(long from, SlotOpRequest req, Furniture shelf, string shelfKey, string farmerName)
	{
		Inventory slots = MartShelves.Slots(shelf);
		for (int i = 0; i < slots.Count; i++)
		{
			if (!SlotLocks.CanOperate(shelfKey, i, from, Game1.ticks, out string ownerName))
			{
				return new SlotOpReply(false, Reason: $"locked_by:{ownerName}");
			}
		}
		int pct = Math.Clamp(req.PricePct, 50, 200);
		int count = 0;
		for (int i = 0; i < slots.Count; i++)
		{
			if (slots[i] is SObject o && o.Stack > 0)
			{
				MartShelves.SetPercent(o, pct);
				count++;
			}
		}
		if (req.SlotIndex >= 0 && SlotLocks.GetLease(shelfKey, req.SlotIndex, Game1.ticks)?.FarmerId == from)
		{
			SlotLocks.TryAcquire(shelfKey, req.SlotIndex, from, farmerName, Game1.ticks, MartSlotLockBook.DefaultTtlTicks, out _);
		}
		RefreshShopDisplay();
		return new SlotOpReply(true, AffectedQty: count, PricePct: pct);
	}

	private static SlotOpReply ApplyPut(Furniture shelf, SlotOpRequest req)
	{
		if (MartService.IsShelfLocked(shelf))
		{
			return new SlotOpReply(false, Reason: "shelf_locked");
		}
		ShelfKind? kind = MartShelves.Kind(shelf);
		if (kind == null)
		{
			return new SlotOpReply(false, Reason: "invalid_shelf");
		}
		if (req.Qty <= 0)
		{
			return new SlotOpReply(false, Reason: "invalid_qty");
		}
		if (string.IsNullOrWhiteSpace(req.ItemId) || ItemRegistry.Create(req.ItemId, 1, allowNull: true) is not SObject item)
		{
			return new SlotOpReply(false, Reason: "invalid_item");
		}
		int maxPerSlot = Math.Max(1, Math.Min(kind.PerSlot, item.maximumStackSize()));
		int wantQty = Math.Min(req.Qty, maxPerSlot);
		item.Quality = req.Quality switch { 1 => 1, 2 => 2, 4 => 4, _ => 0 };
		item.Stack = wantQty;
		if (!MartShelves.Sellable(item))
		{
			return new SlotOpReply(false, Reason: "unsellable");
		}
		if (!kind.Allows(MartShelves.Group(item)))
		{
			return new SlotOpReply(false, Reason: "wrong_shelf");
		}
		string origin = req.Origin is Origins.Farm or Origins.Spouse or Origins.Supplier ? req.Origin : Origins.Farm;
		MartShelves.Tag(item, origin);
		if (req.StockedDay > 0 && req.StockedDay <= Game1.Date.TotalDays)
		{
			item.modData[MartShelves.StockedKey] = req.StockedDay.ToString();
		}
		MartShelves.SetPercent(item, req.PricePct > 0 ? req.PricePct : 100);
		if (req.Locked)
		{
			MartShelves.SetLocked(item, true);
		}

		Inventory slots = MartShelves.Slots(shelf);
		if (req.SlotIndex < 0 || req.SlotIndex >= slots.Count)
		{
			return new SlotOpReply(false, Reason: "invalid_slot");
		}
		if (slots[req.SlotIndex] == null)
		{
			int put = Math.Min(wantQty, maxPerSlot);
			SObject placedObj = CopyForShelf(item, put);
			slots[req.SlotIndex] = placedObj;
			return new SlotOpReply(true, put, MartShelves.Percent(placedObj), MartShelves.IsLocked(placedObj), placedObj.QualifiedItemId, placedObj.Stack, placedObj.Quality);
		}
		if (slots[req.SlotIndex] is SObject existing
			&& existing.canStackWith(item)
			&& MartShelves.StockedDay(existing) == MartShelves.StockedDay(item)
			&& existing.Stack < maxPerSlot)
		{
			int put = Math.Min(wantQty, maxPerSlot - existing.Stack);
			existing.Stack += put;
			return new SlotOpReply(true, put, MartShelves.Percent(existing), MartShelves.IsLocked(existing), existing.QualifiedItemId, existing.Stack, existing.Quality);
		}
		return new SlotOpReply(false, Reason: "slot_occupied");
	}

	private static SlotOpReply ApplyTake(Furniture shelf, int slotIndex, int qty)
	{
		if (qty < 0)
		{
			return new SlotOpReply(false, Reason: "invalid_qty");
		}
		Inventory slots = MartShelves.Slots(shelf);
		if (slotIndex < 0 || slotIndex >= slots.Count || slots[slotIndex] is not SObject target || target.Stack <= 0)
		{
			return new SlotOpReply(false, Reason: "empty_slot");
		}
		int takeQty = qty == 0 ? target.Stack : Math.Min(qty, target.Stack);
		SObject? taken = MartShelves.Take(shelf, slotIndex, takeQty);
		if (taken == null)
		{
			return new SlotOpReply(false, Reason: "empty_slot");
		}
		return new SlotOpReply(
			Ok: true,
			AffectedQty: taken.Stack,
			PricePct: MartShelves.Percent(taken),
			Locked: MartShelves.IsLocked(taken),
			ItemId: taken.QualifiedItemId,
			Stack: taken.Stack,
			Quality: taken.Quality);
	}

	private static SlotOpReply ApplyPrice(Furniture shelf, int slotIndex, int pricePct)
	{
		Inventory slots = MartShelves.Slots(shelf);
		if (slotIndex < 0 || slotIndex >= slots.Count || slots[slotIndex] is not SObject target)
		{
			return new SlotOpReply(false, Reason: "empty_slot");
		}
		int pct = Math.Clamp(pricePct, 50, 200);
		MartShelves.SetPercent(target, pct);
		return new SlotOpReply(true, target.Stack, pct, MartShelves.IsLocked(target), target.QualifiedItemId, target.Stack, target.Quality);
	}

	private static SlotOpReply ApplyItemLock(Furniture shelf, int slotIndex, bool locked)
	{
		Inventory slots = MartShelves.Slots(shelf);
		if (slotIndex < 0 || slotIndex >= slots.Count || slots[slotIndex] is not SObject target)
		{
			return new SlotOpReply(false, Reason: "empty_slot");
		}
		MartShelves.SetLocked(target, locked);
		return new SlotOpReply(true, target.Stack, MartShelves.Percent(target), MartShelves.IsLocked(target), target.QualifiedItemId, target.Stack, target.Quality);
	}

	private static SObject CopyForShelf(SObject source, int stack)
	{
		SObject copy = (SObject)source.getOne();
		foreach (KeyValuePair<string, string> kv in source.modData.Pairs)
		{
			copy.modData[kv.Key] = kv.Value;
		}
		copy.Stack = stack;
		return copy;
	}

	// ---------------- 房主：收银台 CAS 与原子结算 ----------------

	private CheckoutSnapshot HandleCheckoutClaim(long from, CheckoutClaimRequest req)
	{
		if (!IsMartRpcEnabled || !MartVisitReflect.Available)
		{
			return new CheckoutSnapshot(false, Reason: "disabled");
		}
		if (!string.IsNullOrWhiteSpace(req.VisitId))
		{
			if (CashierLeases.IsSettled(req.VisitId))
			{
				return new CheckoutSnapshot(false, VisitId: req.VisitId, Reason: "already_settled");
			}
			MartCashierClaim? existingClaim = CashierLeases.GetClaim(req.VisitId, Game1.ticks);
			if (existingClaim != null && existingClaim.FarmerId != from)
			{
				return new CheckoutSnapshot(false, VisitId: req.VisitId, HolderName: existingClaim.FarmerName, Reason: "claimed_by_other");
			}
		}
		object? visit = FindEligibleQueueVisit(req.VisitId);
		if (visit == null)
		{
			IReadOnlyList<MartCashierClaim> active = CashierLeases.ActiveClaims(Game1.ticks);
			if (string.IsNullOrWhiteSpace(req.VisitId) && active.Count > 0 && active[0].FarmerId != from)
			{
				return new CheckoutSnapshot(false, VisitId: active[0].VisitId, HolderName: active[0].FarmerName, Reason: "claimed_by_other");
			}
			return new CheckoutSnapshot(false, VisitId: req.VisitId, Reason: "no_customer");
		}
		string visitId = EnsureVisitId(visit);
		string farmerName = ResolveFarmerName(from, req.FarmerName);
		if (!CashierLeases.TryClaim(visitId, from, farmerName, Game1.ticks, MartCashierLease.DefaultTtlTicks, out string holderName))
		{
			return new CheckoutSnapshot(false, VisitId: visitId, HolderName: holderName, Reason: CashierLeases.IsSettled(visitId) ? "already_settled" : "claimed_by_other");
		}
		if (MartVisitReflect.IsSettled(visit))
		{
			CashierLeases.MarkSettled(visitId);
			return new CheckoutSnapshot(false, VisitId: visitId, Reason: "already_settled");
		}
		MartVisitReflect.SetServing(visit, true);

		NPC? real = MartVisitReflect.RealOf(visit);
		List<Line> lines = MartVisitReflect.LinesOf(visit) ?? new List<Line>();
		List<CheckoutLineDto> lineDtos = lines.Select(l => new CheckoutLineDto(
			l.Item.QualifiedItemId ?? "",
			l.Item.DisplayName ?? "",
			l.Item.Stack,
			l.Item.Quality,
			l.Price,
			l.Total)).ToList();
		int total = lineDtos.Sum(l => l.Total);
		int paid = _claimedPaid.TryGetValue(visitId, out int existingPaid) ? existingPaid : Checkout.Paid(total, _random.NextDouble());
		_claimedPaid[visitId] = paid;

		string npcKey = real?.Name ?? "";
		string displayName = string.IsNullOrEmpty(npcKey) ? "" : _mart.Display(npcKey);
		return new CheckoutSnapshot(true, visitId, npcKey, displayName, lineDtos, total, paid, farmerName);
	}

	private CheckoutCommitReply HandleCheckoutCommit(long from, CheckoutCommitRequest req)
	{
		if (!IsMartRpcEnabled || !MartVisitReflect.Available)
		{
			return new CheckoutCommitReply(false, Reason: "disabled");
		}
		bool separateWallets = Game1.player?.team?.useSeparateWallets.Value == true;
		if (separateWallets && (!_net.IsLinkedFarmhand(from) || Game1.GetPlayer(from, onlyOnline: true) == null))
		{
			if (CashierLeases.Release(req.VisitId, from))
			{
				ReleaseVisitServing(req.VisitId);
			}
			_claimedPaid.Remove(req.VisitId);
			return new CheckoutCommitReply(false, Reason: "farmer_offline");
		}
		if (!CashierLeases.TrySettle(req.VisitId, from, Game1.ticks, out string reason))
		{
			return new CheckoutCommitReply(false, Reason: reason);
		}
		object? visit = FindVisitById(req.VisitId);
		if (visit == null || MartVisitReflect.IsSettled(visit))
		{
			_claimedPaid.Remove(req.VisitId);
			return new CheckoutCommitReply(false, Reason: "visit_gone");
		}

		MartVisitReflect.SetServing(visit, false);
		List<Line> lines = MartVisitReflect.LinesOf(visit) ?? new List<Line>();
		int total = lines.Sum(l => l.Total);
		int paid = _claimedPaid.TryGetValue(req.VisitId, out int storedPaid) ? storedPaid : total;
		_claimedPaid.Remove(req.VisitId);

		(bool ok, int tip) = Checkout.Result(total, paid, req.GivenChange, req.Seconds);
		int checkoutScore = ok ? (req.Seconds <= 20 ? ReviewRules.CheckoutPerfect : 0) : ReviewRules.CheckoutWrong;
		NPC? real = MartVisitReflect.RealOf(visit);

		int hostDelta = _mart.PayHostSide(visit, checkoutScore, tip, skipLocalMoneyCredit: separateWallets);
		int remoteMoneyDelta = separateWallets ? hostDelta : 0;

		string customerName = real != null ? _mart.Display(real.Name) : "";
		string toast = hostDelta > 0
			? Tr.Get("mart.coopCheckoutOk", "{{name}}结账完成，入账 +{{gold}}g。", ("name", customerName), ("gold", hostDelta))
			: Tr.Get("mart.coopCheckoutDone", "{{name}}结账完成。", ("name", customerName));

		bool delivered = _net.ToFarmer(from, EffectOp, new MartEffectNotice(remoteMoneyDelta, toast, ok ? "purchase" : "cancel"));
		if (separateWallets && !delivered && hostDelta > 0 && Game1.player != null)
		{
			Game1.player.Money += hostDelta;
		}
		_log.Debug($"小超市联机收银：{ResolveFarmerName(from, req.FarmerName)} 结算 {customerName}（{req.VisitId}），入账 {hostDelta}g。");

		return new CheckoutCommitReply(true, ok, total, tip, hostDelta, toast);
	}

	private void HandleCheckoutCancel(long from, CheckoutCancelRequest req)
	{
		if (CashierLeases.Release(req.VisitId, from))
		{
			ReleaseVisitServing(req.VisitId);
		}
	}

	private void ApplyEffect(MartEffectNotice notice)
	{
		if (notice.GoldDelta != 0 && Game1.player != null)
		{
			Game1.player.Money = Math.Max(0, Game1.player.Money + notice.GoldDelta);
		}
		if (!string.IsNullOrWhiteSpace(notice.Sound))
		{
			Game1.playSound(notice.Sound);
		}
		if (!string.IsNullOrWhiteSpace(notice.Hud))
		{
			Game1.addHUDMessage(new HUDMessage(TextTools.CleanForGame(notice.Hud), HUDMessage.newQuest_type));
		}
	}

	// ---------------- 排队摘要频道 ----------------

	private string ExportQueueSummary()
	{
		int count = _mart.ActiveQueueCount;
		string cashier = "";
		string activeVisitId = "";
		string nextCustomer = "";

		IReadOnlyList<MartCashierClaim> activeClaims = CashierLeases.ActiveClaims(Game1.ticks);
		if (activeClaims.Count > 0)
		{
			cashier = activeClaims[0].FarmerName;
			activeVisitId = activeClaims[0].VisitId;
		}
		else if (MartVisitReflect.Available && MartVisitReflect.QueueOf(_mart) is IList queue)
		{
			for (int i = 0; i < queue.Count; i++)
			{
				object? v = queue[i];
				if (v == null)
				{
					continue;
				}
				if (MartVisitReflect.IsServing(v))
				{
					cashier = Game1.MasterPlayer?.Name ?? "";
					activeVisitId = EnsureVisitId(v);
					break;
				}
			}
			if (cashier.Length == 0 && MartVisitReflect.IsOnDuty(_mart, Staff.Cashier))
			{
				cashier = Tr.Get("mart.roleCashier", "收银员");
			}
			object? next = FindEligibleQueueVisit("");
			if (next != null && MartVisitReflect.RealOf(next) is NPC nextNpc)
			{
				nextCustomer = _mart.Display(nextNpc.Name);
				if (activeVisitId.Length == 0)
				{
					activeVisitId = EnsureVisitId(next);
				}
			}
		}
		return JsonSerializer.Serialize(new MartQueueSummary(count, cashier, activeVisitId, nextCustomer));
	}

	private void ImportQueueSummary(string json)
	{
		try
		{
			RemoteQueue = JsonSerializer.Deserialize<MartQueueSummary>(json);
		}
		catch
		{
		}
	}

	// ---------------- 内部辅助 ----------------

	private static string ShelfKeyOf(Furniture shelf)
	{
		if (!shelf.modData.ContainsKey(MartShelves.GuidKey))
		{
			MartShelves.Slots(shelf);
		}
		return shelf.modData.TryGetValue(MartShelves.GuidKey, out string? id) ? id.Trim() : "";
	}

	private static Furniture? FindShelf(string shelfId)
	{
		if (string.IsNullOrWhiteSpace(shelfId))
		{
			return null;
		}
		string target = shelfId.Trim();
		foreach ((_, Furniture f) in MartService.AllShelves())
		{
			if (!f.modData.ContainsKey(MartShelves.GuidKey))
			{
				MartShelves.Slots(f);
			}
			if (f.modData.TryGetValue(MartShelves.GuidKey, out string? id) && string.Equals(id, target, StringComparison.OrdinalIgnoreCase))
			{
				return f;
			}
		}
		return null;
	}

	private static void RefreshShopDisplay()
	{
		if (Context.IsWorldReady && Game1.currentLocation != null && MartService.IsShop(Game1.currentLocation))
		{
			MartShelves.RefreshDisplay(Game1.currentLocation);
		}
	}

	private static string ResolveFarmerName(long farmerId, string fallback)
	{
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			return fallback.Trim();
		}
		Farmer? farmer = farmerId == 0 ? Game1.MasterPlayer : Game1.GetPlayer(farmerId, onlyOnline: false);
		return !string.IsNullOrWhiteSpace(farmer?.Name) ? farmer!.Name : farmerId.ToString();
	}

	private string EnsureVisitId(object visit)
	{
		if (_visitIds.TryGetValue(visit, out string? id))
		{
			_visitsById[id] = new WeakReference<object>(visit);
			return id;
		}
		string npc = MartVisitReflect.RealOf(visit)?.Name ?? "guest";
		id = $"{npc}_{Guid.NewGuid():N}";
		_visitIds.Add(visit, id);
		_visitsById[id] = new WeakReference<object>(visit);
		return id;
	}

	private object? FindVisitById(string visitId)
	{
		if (string.IsNullOrWhiteSpace(visitId))
		{
			return null;
		}
		if (_visitsById.TryGetValue(visitId, out WeakReference<object>? wr) && wr.TryGetTarget(out object? cached))
		{
			return cached;
		}
		IList? visits = MartVisitReflect.VisitsOf(_mart);
		if (visits != null)
		{
			for (int i = 0; i < visits.Count; i++)
			{
				object? v = visits[i];
				if (v != null && _visitIds.TryGetValue(v, out string? id) && string.Equals(id, visitId, StringComparison.OrdinalIgnoreCase))
				{
					_visitsById[id] = new WeakReference<object>(v);
					return v;
				}
			}
		}
		return null;
	}

	private static bool IsEligibleForCheckout(object? v) =>
		v != null
		&& !MartVisitReflect.IsSettled(v)
		&& MartVisitReflect.IsWaiting(v)
		&& !MartVisitReflect.IsServing(v)
		&& !MartVisitReflect.IsBargainReady(v)
		&& !MartVisitReflect.IsBargainActive(v);

	private object? FindEligibleQueueVisit(string requestedVisitId)
	{
		IList? queue = MartVisitReflect.QueueOf(_mart);
		if (queue == null || queue.Count == 0)
		{
			return null;
		}
		if (!string.IsNullOrWhiteSpace(requestedVisitId))
		{
			object? specific = FindVisitById(requestedVisitId);
			return IsEligibleForCheckout(specific) && queue.Contains(specific) ? specific : null;
		}
		for (int i = 0; i < queue.Count; i++)
		{
			object? v = queue[i];
			if (IsEligibleForCheckout(v))
			{
				return v;
			}
		}
		return null;
	}

	private void ReleaseVisitServing(string visitId)
	{
		object? visit = FindVisitById(visitId);
		if (visit != null && !MartVisitReflect.IsSettled(visit))
		{
			MartVisitReflect.SetServing(visit, false);
		}
	}
}
