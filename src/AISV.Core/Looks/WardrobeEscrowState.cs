using System;
using System.Collections.Generic;
using AISV.Core.Storage;

namespace AISV.Core.Looks;

/// <summary>单槽衣橱无损托管快照（四槽之一：hat / shirt / pants / boots）。</summary>
public sealed class WardrobeEscrowSlot
{
	public string SlotName { get; set; } = "";

	public string OriginalItemXml { get; set; } = "";

	public string OriginalQualifiedId { get; set; } = "";

	public string OriginalDisplayName { get; set; } = "";

	public string TempToken { get; set; } = "";

	public bool HasOriginalItem =>
		!string.IsNullOrWhiteSpace(OriginalItemXml) || !string.IsNullOrWhiteSpace(OriginalQualifiedId);
}

/// <summary>
/// 按农夫 UniqueMultiplayerID 本地隔离的 4 槽衣橱无损托管文档。
/// 严禁纳入 VillageDocuments（房主与客机各自本地落盘，互不覆盖）。
/// </summary>
public sealed class WardrobeEscrowRecord
{
	public long FarmerId { get; set; }

	public bool IsActive { get; set; }

	public string Token { get; set; } = "";

	public int EnteredDay { get; set; }

	public string EnteredLocation { get; set; } = "";

	public Dictionary<string, WardrobeEscrowSlot> Slots { get; set; } = new(StringComparer.OrdinalIgnoreCase);

	public static string PathFor(long farmerId) => $"wardrobe/escrow_{farmerId}.json";

	public static DocumentType<WardrobeEscrowRecord> DocFor(long farmerId) => new(
		$"衣橱托管({farmerId})",
		1,
		() => new WardrobeEscrowRecord { FarmerId = farmerId });

	public WardrobeEscrowSlot? GetSlot(string slotName)
	{
		if (string.IsNullOrWhiteSpace(slotName) || Slots == null || Slots.Count == 0)
		{
			return null;
		}
		string key = slotName.Trim();
		if (Slots.TryGetValue(key, out WardrobeEscrowSlot? direct))
		{
			return direct;
		}
		foreach (KeyValuePair<string, WardrobeEscrowSlot> kv in Slots)
		{
			if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
			{
				return kv.Value;
			}
		}
		return null;
	}

	public void SetSlot(WardrobeEscrowSlot slot)
	{
		ArgumentNullException.ThrowIfNull(slot);
		Slots ??= new Dictionary<string, WardrobeEscrowSlot>(StringComparer.OrdinalIgnoreCase);
		string key = (slot.SlotName ?? "").Trim().ToLowerInvariant();
		if (key.Length == 0)
		{
			return;
		}
		slot.SlotName = key;
		Slots[key] = slot;
	}
}

/// <summary>离开度假区/读档还原单个槽位时的安全动作决策。</summary>
public enum EscrowSlotRestoreAction
{
	/// <summary>无需改动当前槽位，也无原装需退回。</summary>
	Skip = 0,

	/// <summary>当前槽为空或仍穿着匹配的临时装：直接将托管原装还原回槽位。</summary>
	RestoreToSlot = 1,

	/// <summary>玩家在度假期间手动换上了真装备：绝不覆盖当前槽位，将原装安全退回背包或返还箱。</summary>
	ReturnOriginalToInventory = 2,

	/// <summary>原槽本为空、当前仍穿着匹配的临时装：仅清掉临时装使槽位恢复为空。</summary>
	ClearTempOnly = 3
}

/// <summary>4 槽衣橱无损托管纯规则辅助（零游戏/SMAPI 依赖）。</summary>
public static class WardrobeEscrowRules
{
	public const string TempResortTokenKey = "AIStardewValley.Core/TempResortToken";

	public const string SlotHat = "hat";

	public const string SlotShirt = "shirt";

	public const string SlotPants = "pants";

	public const string SlotBoots = "boots";

	public static readonly string[] AllSlots = { SlotHat, SlotShirt, SlotPants, SlotBoots };

	public static string NewToken(long farmerId, int totalDay) =>
		$"resort_{farmerId}_{Math.Max(0, totalDay)}_{Guid.NewGuid().ToString("N")[..12]}";

	public static bool IsTokenMatch(string? itemTempToken, string? expectedToken) =>
		!string.IsNullOrWhiteSpace(itemTempToken)
		&& !string.IsNullOrWhiteSpace(expectedToken)
		&& string.Equals(itemTempToken.Trim(), expectedToken.Trim(), StringComparison.OrdinalIgnoreCase);

	public static bool IsAnyTempToken(string? itemTempToken) =>
		!string.IsNullOrWhiteSpace(itemTempToken);

	public static bool CanEnterEscrow(WardrobeEscrowRecord? existing) =>
		existing == null || !existing.IsActive;

	public static WardrobeEscrowRecord CreateSession(long farmerId, int enteredDay, string? enteredLocation)
	{
		string token = NewToken(farmerId, enteredDay);
		return new WardrobeEscrowRecord
		{
			FarmerId = farmerId,
			IsActive = true,
			Token = token,
			EnteredDay = Math.Max(0, enteredDay),
			EnteredLocation = (enteredLocation ?? "").Trim(),
			Slots = new Dictionary<string, WardrobeEscrowSlot>(StringComparer.OrdinalIgnoreCase)
		};
	}

	/// <summary>
	/// 决定还原时该槽位应执行的安全动作：
	/// 仅当当前槽为空或携带匹配 TempToken 时才覆写槽位；
	/// 若玩家已手动换上其他真装备，绝不覆盖，若托管了原装则返回 ReturnOriginalToInventory。
	/// </summary>
	public static EscrowSlotRestoreAction DecideSlotRestore(
		WardrobeEscrowSlot? escrowSlot,
		bool currentSlotIsEmpty,
		string? currentSlotTempToken)
	{
		if (escrowSlot == null)
		{
			return EscrowSlotRestoreAction.Skip;
		}

		bool hasOriginal = escrowSlot.HasOriginalItem;
		bool currentIsMatchingTemp = !currentSlotIsEmpty && IsTokenMatch(currentSlotTempToken, escrowSlot.TempToken);

		if (currentSlotIsEmpty || currentIsMatchingTemp)
		{
			if (hasOriginal)
			{
				return EscrowSlotRestoreAction.RestoreToSlot;
			}
			return currentIsMatchingTemp
				? EscrowSlotRestoreAction.ClearTempOnly
				: EscrowSlotRestoreAction.Skip;
		}

		return hasOriginal
			? EscrowSlotRestoreAction.ReturnOriginalToInventory
			: EscrowSlotRestoreAction.Skip;
	}

	public static void ClearSession(WardrobeEscrowRecord? record)
	{
		if (record == null)
		{
			return;
		}
		record.IsActive = false;
		record.Token = "";
		record.EnteredLocation = "";
		record.Slots?.Clear();
	}
}
