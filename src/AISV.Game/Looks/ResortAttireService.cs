using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml;
using System.Xml.Serialization;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Looks;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Netcode;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.SaveSerialization;
using SObject = StardewValley.Object;

namespace AISV.Game.Looks;

/// <summary>
/// 姜岛海滩 4 槽 XML 无损更衣托管、防刷金/防离身 Harmony 保护、
/// 原版 1.6 <c>_Beach</c> 室内外跨端锁定，以及玩家穿搭实时采样工具。
/// </summary>
public sealed class ResortAttireService
{
	private const string DefaultResortHatId = "(H)4";
	private const string FallbackResortHatId = "(H)88";
	private const string DefaultResortMaleShirtId = "(S)1204";
	private const string DefaultResortFemaleShirtId = "(S)1297";
	private const string FallbackResortShirtId = "(S)1296";
	private const string SafeResortShirtId = "(S)1128";
	private const string DefaultResortPantsId = "(P)1";
	private const string FallbackResortPantsId = "(P)13";
	private const string SafeResortPantsId = "(P)0";
	private const string SceneSourcePrefix = "scene:";
	private const string LuauSourceKey = "festival:luau";
	private const int BlockedToastCooldownTicks = 90;

	private static ResortAttireService? _instance;
	private static bool _patchesApplied;
	private static int _lastBlockedToastTick = -1000;

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly ILog _log;

	/// <summary>按 FarmerId 隔离的活动托管记录（兼容同机分屏，避免 P1/P2 互盖）。</summary>
	private readonly Dictionary<long, WardrobeEscrowRecord> _activeEscrows = new();

	/// <summary>按来源键记录的本地 _Beach 锁定集合（支持同机分屏与正式约会叠加不互盖）。</summary>
	private readonly Dictionary<string, HashSet<string>> _localBeachSources = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>由房主/联机层下发的远端 _Beach 锁定集合。</summary>
	private readonly HashSet<string> _remoteBeachLocks = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>合并后的全部 _Beach 锁定 NPC 名称集合。</summary>
	private readonly HashSet<string> _beachLockedNpcs = new(StringComparer.OrdinalIgnoreCase);

	private readonly object _beachLockSync = new();

	public ResortAttireService(Func<ModConfig> config, Func<DocumentStore?> store, ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_log = log ?? throw new ArgumentNullException(nameof(log));
		_instance = this;
	}

	/// <summary>当本地聚合后的 _Beach 锁定列表发生变化时触发，供联机层同步。</summary>
	public event Action<IReadOnlyList<string>>? OnBeachLocksChanged;

	/// <summary>可选 HUD 轻提示回调。</summary>
	public Action<string>? OnShowHudToast { get; set; }

	/// <summary>当前本地农夫是否正处于度假装 4 槽托管状态。</summary>
	public bool IsEscrowActive
	{
		get
		{
			Farmer? player = Game1.player;
			return player != null && IsEscrowActiveFor(player.UniqueMultiplayerID);
		}
	}

	/// <summary>查询指定农夫是否处于度假装 4 槽托管状态。</summary>
	public bool IsEscrowActiveFor(long farmerId)
	{
		if (_activeEscrows.TryGetValue(farmerId, out WardrobeEscrowRecord? active) && active.IsActive)
		{
			return true;
		}
		DocumentStore? store = _store();
		if (store == null)
		{
			return false;
		}
		WardrobeEscrowRecord rec = store.Get(WardrobeEscrowRecord.PathFor(farmerId), WardrobeEscrowRecord.DocFor(farmerId));
		return rec.IsActive;
	}

	// ================= Harmony 补丁安装 =================

	public void ApplyPatches(Harmony harmony)
	{
		ArgumentNullException.ThrowIfNull(harmony);
		_instance = this;
		if (_patchesApplied)
		{
			return;
		}
		_patchesApplied = true;

		// 1. 零刷金与防丢弃/防出货/防送礼补丁
		Patch(harmony, "Item.salePrice", AccessTools.Method(typeof(Item), nameof(Item.salePrice), new[] { typeof(bool) }), null, nameof(SalePrice_Postfix));
		Patch(harmony, "Clothing.salePrice", AccessTools.Method(typeof(Clothing), nameof(Clothing.salePrice), new[] { typeof(bool) }), null, nameof(SalePrice_Postfix));
		Patch(harmony, "Boots.salePrice", AccessTools.Method(typeof(Boots), nameof(Boots.salePrice), new[] { typeof(bool) }), null, nameof(SalePrice_Postfix));
		Patch(harmony, "Item.canBeTrashed", AccessTools.Method(typeof(Item), nameof(Item.canBeTrashed), Type.EmptyTypes), null, nameof(DisallowItemBool_Postfix));
		Patch(harmony, "Item.canBeDropped", AccessTools.Method(typeof(Item), nameof(Item.canBeDropped), Type.EmptyTypes), null, nameof(DisallowItemBool_Postfix));
		Patch(harmony, "Item.canBeShipped", AccessTools.Method(typeof(Item), nameof(Item.canBeShipped), Type.EmptyTypes), null, nameof(DisallowItemBool_Postfix));
		Patch(harmony, "Item.canBeGivenAsGift", AccessTools.Method(typeof(Item), nameof(Item.canBeGivenAsGift), Type.EmptyTypes), null, nameof(DisallowItemBool_Postfix));

		// 2. 防放入箱子 / 梳妆台 / 商店 / 出货箱 / 假人 / 实体戴帽补丁
		Patch(harmony, "Chest.addItem", AccessTools.Method(typeof(Chest), nameof(Chest.addItem), new[] { typeof(Item) }), nameof(RejectAddItem_Prefix), null);
		Patch(harmony, "Chest.grabItemFromInventory", AccessTools.Method(typeof(Chest), nameof(Chest.grabItemFromInventory), new[] { typeof(Item), typeof(Farmer) }), nameof(ChestGrabFromInventory_Prefix), null);
		Patch(harmony, "StorageFurniture.AddItem", AccessTools.Method(typeof(StorageFurniture), nameof(StorageFurniture.AddItem), new[] { typeof(Item) }), nameof(RejectAddItem_Prefix), null);
		Patch(harmony, "StorageFurniture.GrabItemFromInventory", AccessTools.Method(typeof(StorageFurniture), nameof(StorageFurniture.GrabItemFromInventory), new[] { typeof(Item), typeof(Farmer) }), nameof(ChestGrabFromInventory_Prefix), null);
		Patch(harmony, "StorageFurniture.onDresserItemDeposited", AccessTools.Method(typeof(StorageFurniture), nameof(StorageFurniture.onDresserItemDeposited), new[] { typeof(ISalable) }), nameof(DresserDeposit_Prefix), null);
		Patch(harmony, "ShopMenu.highlightItemToSell", AccessTools.Method(typeof(ShopMenu), nameof(ShopMenu.highlightItemToSell), new[] { typeof(Item) }), null, nameof(ShopHighlightSell_Postfix));
		Patch(harmony, "ShippingBin.shipItem", AccessTools.Method(typeof(ShippingBin), "shipItem", new[] { typeof(Item), typeof(Farmer) }), nameof(ShippingBinShip_Prefix), null);
		Patch(harmony, "ShippingBin.leftClicked", AccessTools.Method(typeof(ShippingBin), nameof(ShippingBin.leftClicked), Type.EmptyTypes), nameof(ShippingBinLeftClick_Prefix), null);
		Patch(harmony, "ItemGrabMenu.receiveLeftClick", AccessTools.Method(typeof(ItemGrabMenu), nameof(ItemGrabMenu.receiveLeftClick), new[] { typeof(int), typeof(int), typeof(bool) }), nameof(ItemGrabMenuClick_Prefix), null);
		Patch(harmony, "ItemGrabMenu.receiveRightClick", AccessTools.Method(typeof(ItemGrabMenu), nameof(ItemGrabMenu.receiveRightClick), new[] { typeof(int), typeof(int), typeof(bool) }), nameof(ItemGrabMenuClick_Prefix), null);
		Patch(harmony, "Mannequin.performObjectDropInAction", AccessTools.Method(typeof(Mannequin), nameof(Mannequin.performObjectDropInAction), new[] { typeof(Item), typeof(bool), typeof(Farmer), typeof(bool) }), nameof(MannequinDropIn_Prefix), null);
		Patch(harmony, "Mannequin.checkForAction", AccessTools.Method(typeof(Mannequin), nameof(Mannequin.checkForAction), new[] { typeof(Farmer), typeof(bool) }), nameof(MannequinSwap_Prefix), null);
		Patch(harmony, "Horse.checkAction", AccessTools.Method(typeof(Horse), nameof(Horse.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }), nameof(EntityHatCheckAction_Prefix), null);
		Patch(harmony, "Pet.checkAction", AccessTools.Method(typeof(Pet), nameof(Pet.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }), nameof(EntityHatCheckAction_Prefix), null);
		Patch(harmony, "Child.checkAction", AccessTools.Method(typeof(Child), nameof(Child.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }), nameof(EntityHatCheckAction_Prefix), null);
		Patch(harmony, "FishTankFurniture.CanBeDeposited", AccessTools.Method(typeof(FishTankFurniture), nameof(FishTankFurniture.CanBeDeposited), new[] { typeof(Item) }), null, nameof(FishTankDeposit_Postfix));
		Patch(harmony, "Object.CheckForActionOnScarecrow", AccessTools.Method(typeof(SObject), "CheckForActionOnScarecrow", new[] { typeof(Farmer), typeof(bool) }), nameof(ScarecrowHat_Prefix), null);

		// 3. 原版 1.6 _Beach 室内外跨端稳定锁定补丁
		Patch(harmony, "NPC.ChooseAppearance", AccessTools.Method(typeof(NPC), nameof(NPC.ChooseAppearance), new[] { typeof(LocalizedContentManager) }), null, nameof(NpcChooseAppearance_Postfix));
	}

	private void Patch(Harmony harmony, string label, MethodBase? target, string? prefix, string? postfix)
	{
		if (target == null)
		{
			_log.Debug($"度假装保护补丁跳过（未找到目标方法）：{label}");
			return;
		}
		try
		{
			harmony.Patch(
				target,
				prefix == null ? null : new HarmonyMethod(typeof(ResortAttireService), prefix),
				postfix == null ? null : new HarmonyMethod(typeof(ResortAttireService), postfix));
		}
		catch (Exception ex)
		{
			_log.Warn($"度假装保护补丁安装失败（{label}）：{ex.Message}");
		}
	}

	// ================= 生命周期入口 =================

	public void OnSaveLoaded()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		Farmer player = Game1.player;
		long farmerId = player.UniqueMultiplayerID;
		DocumentStore? store = _store();
		if (store != null)
		{
			WardrobeEscrowRecord rec = store.Get(WardrobeEscrowRecord.PathFor(farmerId), WardrobeEscrowRecord.DocFor(farmerId));
			if (rec.IsActive)
			{
				_activeEscrows[farmerId] = rec;
				_log.Info($"检测到农夫 {farmerId} 存在未关闭的度假装托管记录，正在执行读档灾备无损还原。");
				RestoreResortAttireFor(player, "save_loaded_recovery");
			}
			else
			{
				SweepTempItems(player, expectedToken: null);
			}
		}
		else
		{
			SweepTempItems(player, expectedToken: null);
		}
		SyncSceneBeachLocks();
	}

	public void OnDayStarted()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		if (IsEscrowActive)
		{
			RestoreResortAttire("day_started_cleanup");
		}
		else
		{
			SweepTempItems(Game1.player, expectedToken: null);
		}
		SyncSceneBeachLocks();
	}

	public void OnWarped(GameLocation? oldLocation, GameLocation? newLocation)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		Farmer player = Game1.player;
		ModConfig cfg = _config();
		bool featureEnabled = cfg.ModOn && cfg.EnableFashionEcosystem && cfg.AutoResortAttire;
		bool enteringResort = IsResortBeachLocation(newLocation);

		if (enteringResort)
		{
			if (featureEnabled && !IsEscrowActiveFor(player.UniqueMultiplayerID))
			{
				EnterResortAttireFor(player, "warp_island_resort");
			}
		}
		else if (IsEscrowActiveFor(player.UniqueMultiplayerID))
		{
			RestoreResortAttireFor(player, "warp_left_resort");
		}

		SyncSceneBeachLocks();
	}

	public void OnDayEnding()
	{
		RestoreAllActiveEscrows("day_ending");
		ClearAllLocalBeachLocks();
	}

	public void OnSaving()
	{
		RestoreAllActiveEscrows("before_saving");
		ClearAllLocalBeachLocks();
	}

	public void OnReturnedToTitle()
	{
		_activeEscrows.Clear();
		lock (_beachLockSync)
		{
			_localBeachSources.Clear();
			_remoteBeachLocks.Clear();
			_beachLockedNpcs.Clear();
		}
	}

	public void OnConfigChanged()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.EnableFashionEcosystem || !cfg.AutoResortAttire)
		{
			if (IsEscrowActive)
			{
				RestoreResortAttire("config_disabled");
			}
		}
	}

	// ================= 4 槽 XML 无损更衣与还原 =================

	/// <summary>进入度假装托管（可供实机调试命令 <c>aisv_v110_resort_attire</c> 直接调用）。</summary>
	public bool EnterResortAttire(string reason = "manual")
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return false;
		}
		return EnterResortAttireFor(Game1.player, reason);
	}

	/// <summary>从度假装无损还原 4 槽原装备（可供实机调试命令 <c>aisv_v110_resort_attire</c> 直接调用）。</summary>
	public bool RestoreResortAttire(string reason = "manual")
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return false;
		}
		return RestoreResortAttireFor(Game1.player, reason);
	}

	private bool EnterResortAttireFor(Farmer player, string reason)
	{
		DocumentStore? store = _store();
		if (store == null)
		{
			_log.Warn("度假装托管失败：存档存储尚未就绪。");
			return false;
		}

		long farmerId = player.UniqueMultiplayerID;
		string docPath = WardrobeEscrowRecord.PathFor(farmerId);
		DocumentType<WardrobeEscrowRecord> docType = WardrobeEscrowRecord.DocFor(farmerId);
		WardrobeEscrowRecord existing = _activeEscrows.TryGetValue(farmerId, out WardrobeEscrowRecord? cached)
			? cached
			: store.Get(docPath, docType);

		if (!WardrobeEscrowRules.CanEnterEscrow(existing))
		{
			_activeEscrows[farmerId] = existing;
			return false;
		}

		// 若意外残留未清的临时件，先清理干净再快照原装备，绝不把临时件当作原装备托管。
		SweepTempItems(player, expectedToken: null);

		int todayTotalDay = GameState.Today.TotalDays;
		string locName = player.currentLocation?.NameOrUniqueName ?? Game1.currentLocation?.NameOrUniqueName ?? "";
		WardrobeEscrowRecord session = WardrobeEscrowRules.CreateSession(farmerId, todayTotalDay, locName);

		session.SetSlot(CaptureSlot(WardrobeEscrowRules.SlotHat, player.hat.Value, session.Token));
		session.SetSlot(CaptureSlot(WardrobeEscrowRules.SlotShirt, player.shirtItem.Value, session.Token));
		session.SetSlot(CaptureSlot(WardrobeEscrowRules.SlotPants, player.pantsItem.Value, session.Token));
		session.SetSlot(CaptureSlot(WardrobeEscrowRules.SlotBoots, player.boots.Value, session.Token));

		// 先落盘再改写装备，确保任何时刻崩溃都能无损还原。
		store.Put(docPath, docType, session);
		store.Commit();
		_activeEscrows[farmerId] = session;

		ModConfig cfg = _config();
		Hat? tempHat = CreateTempHat(cfg.ResortHatId, session.Token);
		Clothing? tempShirt = CreateTempShirt(cfg.ResortShirtId, player.IsMale, session.Token);
		Clothing? tempPants = CreateTempPants(cfg.ResortPantsId, player.IsMale, session.Token);

		player.Equip(tempHat!, player.hat);
		player.Equip(tempShirt!, player.shirtItem);
		player.Equip(tempPants!, player.pantsItem);
		player.Equip<Boots>(null!, player.boots);

		NotifyToast(Tr.Get("looks.resort.entered", "已换上清凉度假装，原装备已安全托管。"));
		_log.Info($"农夫 {farmerId} 进入度假装托管（原因={reason}，Token={session.Token}）。");
		return true;
	}

	private bool RestoreResortAttireFor(Farmer player, string reason)
	{
		long farmerId = player.UniqueMultiplayerID;
		DocumentStore? store = _store();
		string docPath = WardrobeEscrowRecord.PathFor(farmerId);
		DocumentType<WardrobeEscrowRecord> docType = WardrobeEscrowRecord.DocFor(farmerId);

		WardrobeEscrowRecord? record = null;
		if (_activeEscrows.TryGetValue(farmerId, out WardrobeEscrowRecord? cached) && cached.IsActive)
		{
			record = cached;
		}
		else if (store != null)
		{
			WardrobeEscrowRecord loaded = store.Get(docPath, docType);
			if (loaded.IsActive)
			{
				record = loaded;
			}
		}

		// 先清扫背包、鼠标光标与当前菜单手持中的临时 Token 件
		SweepTempItems(player, record?.Token);

		if (record == null || !record.IsActive)
		{
			_activeEscrows.Remove(farmerId);
			return false;
		}

		int returnedToBagCount = 0;
		int lostAndFoundCount = 0;

		RestoreSlot(player, record.GetSlot(WardrobeEscrowRules.SlotHat), player.hat, ref returnedToBagCount, ref lostAndFoundCount);
		RestoreSlot(player, record.GetSlot(WardrobeEscrowRules.SlotShirt), player.shirtItem, ref returnedToBagCount, ref lostAndFoundCount);
		RestoreSlot(player, record.GetSlot(WardrobeEscrowRules.SlotPants), player.pantsItem, ref returnedToBagCount, ref lostAndFoundCount);
		RestoreSlot(player, record.GetSlot(WardrobeEscrowRules.SlotBoots), player.boots, ref returnedToBagCount, ref lostAndFoundCount);

		// 再复扫一次，确保无任何残留临时件
		SweepTempItems(player, record.Token);

		WardrobeEscrowRules.ClearSession(record);
		_activeEscrows.Remove(farmerId);
		if (store != null)
		{
			store.Put(docPath, docType, record);
			store.Commit();
		}

		if (lostAndFoundCount > 0)
		{
			NotifyToast(Tr.Get("looks.resort.restoredLostAndFound", "已换回原装备；背包已满，部分原装已送往镇长失物招领箱。"));
		}
		else if (returnedToBagCount > 0)
		{
			NotifyToast(Tr.Get("looks.resort.restoredWithBag", "已结束度假装；你手动换上的新衣已保留，托管原装已退回背包。"));
		}
		else if (!string.Equals(reason, "before_saving", StringComparison.Ordinal) && !string.Equals(reason, "day_ending", StringComparison.Ordinal))
		{
			NotifyToast(Tr.Get("looks.resort.restored", "已无损换回原本的装备。"));
		}

		_log.Info($"农夫 {farmerId} 完成度假装无损还原（原因={reason}，退包={returnedToBagCount}，失物箱={lostAndFoundCount}）。");
		return true;
	}

	private void RestoreAllActiveEscrows(string reason)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (Game1.player != null)
		{
			RestoreResortAttireFor(Game1.player, reason);
		}
		if (_activeEscrows.Count == 0)
		{
			return;
		}
		List<long> remainingIds = new(_activeEscrows.Keys);
		foreach (long id in remainingIds)
		{
			Farmer? farmer = Game1.GetPlayer(id);
			if (farmer != null && farmer.IsLocalPlayer)
			{
				RestoreResortAttireFor(farmer, reason);
			}
		}
	}

	private void RestoreSlot<TItem>(
		Farmer player,
		WardrobeEscrowSlot? escrowSlot,
		NetRef<TItem> slotRef,
		ref int returnedToBagCount,
		ref int lostAndFoundCount) where TItem : Item
	{
		TItem? current = slotRef.Value;
		bool currentIsEmpty = current == null;
		string? currentToken = GetTempResortToken(current);

		EscrowSlotRestoreAction action = WardrobeEscrowRules.DecideSlotRestore(escrowSlot, currentIsEmpty, currentToken);
		switch (action)
		{
			case EscrowSlotRestoreAction.Skip:
				return;

			case EscrowSlotRestoreAction.ClearTempOnly:
				player.Equip<TItem>(null!, slotRef);
				return;

			case EscrowSlotRestoreAction.RestoreToSlot:
			{
				TItem? original = DeserializeSlotItem<TItem>(escrowSlot!);
				player.Equip<TItem>(original!, slotRef);
				return;
			}

			case EscrowSlotRestoreAction.ReturnOriginalToInventory:
			{
				TItem? original = DeserializeSlotItem<TItem>(escrowSlot!);
				if (original != null)
				{
					if (ReturnItemSafely(player, original))
					{
						returnedToBagCount++;
					}
					else
					{
						lostAndFoundCount++;
					}
				}
				return;
			}
		}
	}

	private bool ReturnItemSafely(Farmer player, Item item)
	{
		item.onDetachedFromParent();
		if (player.addItemToInventoryBool(item))
		{
			return true;
		}
		try
		{
			player.team.returnedDonations.Add(item);
			player.team.newLostAndFoundItems.Value = true;
			_log.Info($"背包已满，已将托管原装备「{item.DisplayName}」安全放入镇长失物招领箱。");
		}
		catch (Exception ex)
		{
			_log.Warn($"放入失物招领箱失败，改为脚下安全掉落（{item.DisplayName}）：{ex.Message}");
			Game1.createItemDebris(item, player.Position, player.FacingDirection, player.currentLocation);
		}
		return false;
	}

	private WardrobeEscrowSlot CaptureSlot(string slotName, Item? item, string token)
	{
		WardrobeEscrowSlot slot = new()
		{
			SlotName = slotName,
			TempToken = token
		};
		if (item == null || IsTempResortItem(item))
		{
			return slot;
		}
		slot.OriginalQualifiedId = item.QualifiedItemId ?? "";
		slot.OriginalDisplayName = item.DisplayName ?? item.Name ?? "";
		slot.OriginalItemXml = SerializeItemXml(item);
		return slot;
	}

	private string SerializeItemXml(Item item)
	{
		try
		{
			XmlSerializer serializer = SaveSerializer.GetSerializer(typeof(Item));
			using StringWriter sw = new();
			using XmlWriter xw = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false });
			serializer.Serialize(xw, item);
			return sw.ToString();
		}
		catch (Exception ex)
		{
			_log.Warn($"XML 序列化托管物品 {item.QualifiedItemId} 失败，将保留 ID 兜底：{ex.Message}");
			return "";
		}
	}

	private TItem? DeserializeSlotItem<TItem>(WardrobeEscrowSlot slot) where TItem : Item
	{
		if (!string.IsNullOrWhiteSpace(slot.OriginalItemXml))
		{
			try
			{
				XmlSerializer serializer = SaveSerializer.GetSerializer(typeof(Item));
				using StringReader sr = new(slot.OriginalItemXml);
				using XmlReader xr = XmlReader.Create(sr);
				if (serializer.Deserialize(xr) is TItem restored)
				{
					restored.modData?.Remove(WardrobeEscrowRules.TempResortTokenKey);
					return restored;
				}
			}
			catch (Exception ex)
			{
				_log.Warn($"XML 反序列化托管物品 {slot.OriginalQualifiedId} 失败，改用 ItemRegistry 兜底：{ex.Message}");
			}
		}

		if (!string.IsNullOrWhiteSpace(slot.OriginalQualifiedId))
		{
			try
			{
				Item fallback = ItemRegistry.Create(slot.OriginalQualifiedId);
				if (fallback is TItem typed)
				{
					return typed;
				}
			}
			catch (Exception ex)
			{
				_log.Warn($"兜底重建托管物品 {slot.OriginalQualifiedId} 失败：{ex.Message}");
			}
		}
		return null;
	}

	private static void SweepTempItems(Farmer player, string? expectedToken)
	{
		if (player == null)
		{
			return;
		}
		if (player.Items != null)
		{
			for (int i = 0; i < player.Items.Count; i++)
			{
				if (ShouldSweepItem(player.Items[i], expectedToken))
				{
					player.Items[i] = null;
				}
			}
		}
		if (ShouldSweepItem(player.CursorSlotItem, expectedToken))
		{
			player.CursorSlotItem = null;
		}
		if (Game1.activeClickableMenu is MenuWithInventory mwi && ShouldSweepItem(mwi.heldItem, expectedToken))
		{
			mwi.heldItem = null;
		}
	}

	private static bool ShouldSweepItem(Item? item, string? expectedToken)
	{
		string? token = GetTempResortToken(item);
		if (!WardrobeEscrowRules.IsAnyTempToken(token))
		{
			return false;
		}
		return string.IsNullOrWhiteSpace(expectedToken) || WardrobeEscrowRules.IsTokenMatch(token, expectedToken);
	}

	private static Hat? CreateTempHat(string? configuredId, string token)
	{
		string[] candidates =
		{
			NormalizeQualifiedId(configuredId, "(H)"),
			DefaultResortHatId,
			FallbackResortHatId
		};
		for (int i = 0; i < candidates.Length; i++)
		{
			string id = candidates[i];
			if (id.Length == 0 || ItemRegistry.GetData(id) == null)
			{
				continue;
			}
			if (ItemRegistry.Create(id) is Hat hat)
			{
				StampTempToken(hat, token);
				return hat;
			}
		}
		return null;
	}

	private static Clothing? CreateTempShirt(string? configuredId, bool isMale, string token)
	{
		string[] candidates =
		{
			NormalizeQualifiedId(configuredId, "(S)"),
			isMale ? DefaultResortMaleShirtId : DefaultResortFemaleShirtId,
			FallbackResortShirtId,
			SafeResortShirtId
		};
		for (int i = 0; i < candidates.Length; i++)
		{
			string id = candidates[i];
			if (id.Length == 0 || ItemRegistry.GetData(id) == null)
			{
				continue;
			}
			if (ItemRegistry.Create(id) is Clothing shirt && shirt.clothesType.Value == Clothing.ClothesType.SHIRT)
			{
				StampTempToken(shirt, token);
				return shirt;
			}
		}
		return null;
	}

	private static Clothing? CreateTempPants(string? configuredId, bool isMale, string token)
	{
		string[] candidates =
		{
			NormalizeQualifiedId(configuredId, "(P)"),
			DefaultResortPantsId,
			FallbackResortPantsId,
			SafeResortPantsId
		};
		for (int i = 0; i < candidates.Length; i++)
		{
			string id = candidates[i];
			if (id.Length == 0 || ItemRegistry.GetData(id) == null)
			{
				continue;
			}
			if (ItemRegistry.Create(id) is Clothing pants && pants.clothesType.Value == Clothing.ClothesType.PANTS)
			{
				// 未自定义配置落到默认可染短裤 (P)1 时自动染上协调海滩浅色，避免偏深默认底色。
				if (i > 0 && string.Equals(id, DefaultResortPantsId, StringComparison.OrdinalIgnoreCase))
				{
					pants.clothesColor.Value = isMale ? new Color(72, 168, 212) : new Color(236, 224, 194);
				}
				StampTempToken(pants, token);
				return pants;
			}
		}
		return null;
	}

	private static void StampTempToken(Item item, string token)
	{
		item.modData[WardrobeEscrowRules.TempResortTokenKey] = token;
	}

	private static string NormalizeQualifiedId(string? raw, string expectedPrefix)
	{
		string trimmed = (raw ?? "").Trim();
		if (trimmed.Length == 0)
		{
			return "";
		}
		if (trimmed.StartsWith("(", StringComparison.Ordinal))
		{
			return trimmed.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) ? trimmed : "";
		}
		return expectedPrefix + trimmed;
	}

	private static bool IsResortBeachLocation(GameLocation? location)
	{
		if (location is IslandSouth islandSouth)
		{
			return islandSouth.resortRestored.Value || islandSouth.resortOpenToday.Value;
		}
		return location != null && string.Equals(location.Name, "IslandSouth", StringComparison.OrdinalIgnoreCase);
	}

	// ================= 原版 1.6 _Beach 室内外跨端锁定 =================

	/// <summary>获取当前所有已锁定的 _Beach NPC 内部名列表（供联机快照广播）。</summary>
	public IReadOnlyList<string> GetLockedBeachNpcs()
	{
		lock (_beachLockSync)
		{
			if (_beachLockedNpcs.Count == 0)
			{
				return Array.Empty<string>();
			}
			List<string> list = new(_beachLockedNpcs.Count);
			foreach (string name in _beachLockedNpcs)
			{
				list.Add(name);
			}
			list.Sort(StringComparer.OrdinalIgnoreCase);
			return list;
		}
	}

	/// <summary>应用来自联机层（房主广播）的 _Beach 锁定名单，并立即刷新受影响 NPC 外观。</summary>
	public void ApplyRemoteBeachLocks(IEnumerable<string>? npcNames)
	{
		HashSet<string> incoming = new(StringComparer.OrdinalIgnoreCase);
		if (npcNames != null)
		{
			foreach (string raw in npcNames)
			{
				string clean = (raw ?? "").Trim();
				if (clean.Length > 0)
				{
					incoming.Add(clean);
				}
			}
		}

		List<string> added = new();
		List<string> removed = new();
		lock (_beachLockSync)
		{
			_remoteBeachLocks.Clear();
			foreach (string name in incoming)
			{
				_remoteBeachLocks.Add(name);
			}
			RebuildBeachLocksLocked(added, removed);
		}
		ApplyBeachTransitions(added, removed);
	}

	/// <summary>手动/外部系统（如正式约会海滩/姜岛场地）锁定或解锁单个 NPC 的 _Beach 外观。</summary>
	public void SetBeachAttireLock(string npcName, bool locked, string source = "formal_date")
	{
		string cleanName = (npcName ?? "").Trim();
		if (cleanName.Length == 0)
		{
			return;
		}
		string sourceKey = string.IsNullOrWhiteSpace(source) ? "manual" : source.Trim();

		bool changed;
		List<string> added = new();
		List<string> removed = new();
		lock (_beachLockSync)
		{
			if (locked)
			{
				if (!_localBeachSources.TryGetValue(sourceKey, out HashSet<string>? set))
				{
					set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					_localBeachSources[sourceKey] = set;
				}
				set.Add(cleanName);
			}
			else if (_localBeachSources.TryGetValue(sourceKey, out HashSet<string>? set))
			{
				set.Remove(cleanName);
				if (set.Count == 0)
				{
					_localBeachSources.Remove(sourceKey);
				}
			}
			changed = RebuildBeachLocksLocked(added, removed);
		}

		ApplyBeachTransitions(added, removed);
		if (changed)
		{
			OnBeachLocksChanged?.Invoke(GetLockedBeachNpcs());
		}
	}

	/// <summary>聚合同机分屏全部玩家当前场景（温泉池 BathHouse_Pool、夏威夷宴会 luau）的 _Beach 锁定状态。</summary>
	public void SyncSceneBeachLocks()
	{
		if (!Context.IsWorldReady)
		{
			return;
		}

		HashSet<string> poolNpcs = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> luauNpcs = new(StringComparer.OrdinalIgnoreCase);

		bool anyInBathHousePool = false;
		IEnumerable<Farmer>? farmers = Game1.getAllFarmers();
		if (farmers != null)
		{
			foreach (Farmer f in farmers)
			{
				if (f == null || !f.IsLocalPlayer)
				{
					continue;
				}
				GameLocation? loc = f.currentLocation;
				if (loc != null && string.Equals(loc.Name, "BathHouse_Pool", StringComparison.OrdinalIgnoreCase))
				{
					anyInBathHousePool = true;
					CollectBeachCapableNpcs(loc, poolNpcs);
				}
			}
		}
		if (!anyInBathHousePool && Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, "BathHouse_Pool", StringComparison.OrdinalIgnoreCase))
		{
			CollectBeachCapableNpcs(Game1.currentLocation, poolNpcs);
		}

		if (IsLuauFestivalActive())
		{
			GameLocation? festLoc = Game1.currentLocation;
			if (festLoc != null)
			{
				CollectBeachCapableNpcs(festLoc, luauNpcs);
			}
			if (Game1.CurrentEvent?.actors != null)
			{
				for (int i = 0; i < Game1.CurrentEvent.actors.Count; i++)
				{
					NPC actor = Game1.CurrentEvent.actors[i];
					if (actor != null && actor.IsVillager && IslandSouth.HasIslandAttire(actor))
					{
						luauNpcs.Add(actor.Name);
					}
				}
			}
		}

		bool changed;
		List<string> added = new();
		List<string> removed = new();
		lock (_beachLockSync)
		{
			SetSourceSetLocked(SceneSourcePrefix + "BathHouse_Pool", poolNpcs);
			SetSourceSetLocked(LuauSourceKey, luauNpcs);
			changed = RebuildBeachLocksLocked(added, removed);
		}

		ApplyBeachTransitions(added, removed);
		if (changed)
		{
			OnBeachLocksChanged?.Invoke(GetLockedBeachNpcs());
		}
	}

	public bool IsBeachLocked(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		lock (_beachLockSync)
		{
			return _beachLockedNpcs.Contains(npcName);
		}
	}

	private void ClearAllLocalBeachLocks()
	{
		bool changed;
		List<string> added = new();
		List<string> removed = new();
		lock (_beachLockSync)
		{
			_localBeachSources.Clear();
			changed = RebuildBeachLocksLocked(added, removed);
		}
		ApplyBeachTransitions(added, removed);
		if (changed)
		{
			OnBeachLocksChanged?.Invoke(GetLockedBeachNpcs());
		}
	}

	private void SetSourceSetLocked(string sourceKey, HashSet<string> npcs)
	{
		if (npcs.Count == 0)
		{
			_localBeachSources.Remove(sourceKey);
		}
		else
		{
			_localBeachSources[sourceKey] = npcs;
		}
	}

	private bool RebuildBeachLocksLocked(List<string> added, List<string> removed)
	{
		HashSet<string> next = new(StringComparer.OrdinalIgnoreCase);
		foreach (HashSet<string> set in _localBeachSources.Values)
		{
			foreach (string n in set)
			{
				next.Add(n);
			}
		}
		foreach (string n in _remoteBeachLocks)
		{
			next.Add(n);
		}

		foreach (string n in next)
		{
			if (!_beachLockedNpcs.Contains(n))
			{
				added.Add(n);
			}
		}
		foreach (string n in _beachLockedNpcs)
		{
			if (!next.Contains(n))
			{
				removed.Add(n);
			}
		}

		if (added.Count == 0 && removed.Count == 0)
		{
			return false;
		}

		_beachLockedNpcs.Clear();
		foreach (string n in next)
		{
			_beachLockedNpcs.Add(n);
		}
		return true;
	}

	private void ApplyBeachTransitions(List<string> added, List<string> removed)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		for (int i = 0; i < added.Count; i++)
		{
			ApplyBeachToNpc(added[i], wearBeach: true);
		}
		for (int i = 0; i < removed.Count; i++)
		{
			ApplyBeachToNpc(removed[i], wearBeach: false);
		}
	}

	private void ApplyBeachToNpc(string npcName, bool wearBeach)
	{
		try
		{
			NPC? worldNpc = Game1.getCharacterFromName(npcName);
			if (worldNpc != null)
			{
				ApplyBeachToInstance(worldNpc, wearBeach);
			}
			NPC? eventActor = Game1.CurrentEvent?.getActorByName(npcName);
			if (eventActor != null && !ReferenceEquals(eventActor, worldNpc))
			{
				ApplyBeachToInstance(eventActor, wearBeach);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"切换 {npcName} 海滩外观时跳过：{ex.Message}");
		}
	}

	private static void ApplyBeachToInstance(NPC npc, bool wearBeach)
	{
		if (wearBeach)
		{
			if (!IslandSouth.HasIslandAttire(npc))
			{
				return;
			}
			if (Context.IsMainPlayer)
			{
				npc.shouldWearIslandAttire.Value = true;
			}
			npc.wearIslandAttire();
		}
		else
		{
			if (Context.IsMainPlayer)
			{
				npc.shouldWearIslandAttire.Value = false;
			}
			npc.wearNormalClothes();
		}
	}

	private static void CollectBeachCapableNpcs(GameLocation loc, HashSet<string> target)
	{
		if (loc.characters == null)
		{
			return;
		}
		for (int i = 0; i < loc.characters.Count; i++)
		{
			NPC npc = loc.characters[i];
			if (npc != null && npc.IsVillager && IslandSouth.HasIslandAttire(npc))
			{
				target.Add(npc.Name);
			}
		}
	}

	private static bool IsLuauFestivalActive()
	{
		if (!Game1.isFestival())
		{
			return false;
		}
		string? festId = Game1.CurrentEvent?.id;
		if (!string.IsNullOrWhiteSpace(festId) && festId.Contains("luau", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return string.Equals(Game1.currentSeason, "summer", StringComparison.OrdinalIgnoreCase) && Game1.dayOfMonth == 11;
	}

	// ================= 共享穿搭实时采样工具 =================

	/// <summary>
	/// 采样农夫当前四槽穿搭与泳装状态，供 <see cref="MaterialFactory"/>、<see cref="Awareness.WatchSensors"/> 及正式约会共用。
	/// </summary>
	public static OutfitSnapshot SamplePlayerOutfit(
		Farmer? player,
		bool fromDesertMakeover = false,
		string theme = "",
		int makeoverDay = 0)
	{
		OutfitSnapshot snap = new()
		{
			FromDesertMakeover = fromDesertMakeover,
			MakeoverTheme = (theme ?? "").Trim(),
			MakeoverDay = Math.Max(0, makeoverDay)
		};
		if (player == null)
		{
			return snap;
		}

		snap.IsSwimwear = player.bathingClothes.Value;

		Hat? hat = player.hat.Value;
		if (hat != null)
		{
			snap.HatId = hat.QualifiedItemId ?? "";
			snap.HatName = hat.DisplayName ?? hat.Name ?? "";
		}

		Clothing? shirt = player.shirtItem.Value;
		if (shirt != null)
		{
			snap.ShirtId = shirt.QualifiedItemId ?? "";
			snap.ShirtName = shirt.DisplayName ?? shirt.Name ?? "";
		}
		else
		{
			string? rawShirtId = player.GetShirtId();
			if (!string.IsNullOrWhiteSpace(rawShirtId))
			{
				string qid = rawShirtId.StartsWith("(", StringComparison.Ordinal) ? rawShirtId : "(S)" + rawShirtId;
				snap.ShirtId = qid;
				snap.ShirtName = ItemRegistry.GetData(qid)?.DisplayName ?? "";
			}
		}
		Color shirtColor = player.GetShirtColor();
		snap.ShirtColorTag = OutfitSnapshot.ClassifyColorTag(shirtColor.R, shirtColor.G, shirtColor.B);

		Clothing? pants = player.pantsItem.Value;
		if (pants != null)
		{
			snap.PantsId = pants.QualifiedItemId ?? "";
			snap.PantsName = pants.DisplayName ?? pants.Name ?? "";
		}
		else
		{
			string? rawPantsId = player.GetPantsId();
			if (!string.IsNullOrWhiteSpace(rawPantsId))
			{
				string qid = rawPantsId.StartsWith("(", StringComparison.Ordinal) ? rawPantsId : "(P)" + rawPantsId;
				snap.PantsId = qid;
				snap.PantsName = ItemRegistry.GetData(qid)?.DisplayName ?? "";
			}
		}
		Color pantsColor = player.GetPantsColor();
		snap.PantsColorTag = OutfitSnapshot.ClassifyColorTag(pantsColor.R, pantsColor.G, pantsColor.B);

		Boots? boots = player.boots.Value;
		if (boots != null)
		{
			snap.BootsId = boots.QualifiedItemId ?? "";
			snap.BootsName = boots.DisplayName ?? boots.Name ?? "";
		}

		return snap;
	}

	/// <summary>
	/// 零分配快速穿搭签名计算（无 LINQ、无字符串拼接），供 <see cref="Awareness.WatchSensors"/> 每 30 tick 低频检测直接调用。
	/// </summary>
	public static int ComputeFastOutfitHash(
		Farmer? player,
		bool fromDesertMakeover = false,
		string? theme = null,
		int makeoverDay = 0)
	{
		if (player == null)
		{
			return 0;
		}
		string? hatId = player.hat.Value?.QualifiedItemId;
		string? shirtId = player.shirtItem.Value?.QualifiedItemId ?? player.GetShirtId();
		string? pantsId = player.pantsItem.Value?.QualifiedItemId ?? player.GetPantsId();
		string? bootsId = player.boots.Value?.QualifiedItemId;
		Color sc = player.GetShirtColor();
		Color pc = player.GetPantsColor();
		return OutfitSnapshot.ComputeHash(
			hatId,
			shirtId,
			OutfitSnapshot.ClassifyColorTag(sc.R, sc.G, sc.B),
			pantsId,
			OutfitSnapshot.ClassifyColorTag(pc.R, pc.G, pc.B),
			bootsId,
			player.bathingClothes.Value,
			fromDesertMakeover,
			theme,
			makeoverDay);
	}

	// ================= 临时度假装判定与 Harmony 回调 =================

	public static bool IsTempResortItem(Item? item)
	{
		return WardrobeEscrowRules.IsAnyTempToken(GetTempResortToken(item));
	}

	public static string? GetTempResortToken(Item? item)
	{
		if (item?.modData == null)
		{
			return null;
		}
		return item.modData.TryGetValue(WardrobeEscrowRules.TempResortTokenKey, out string? token) ? token : null;
	}

	private static bool FarmerWearsAnyTempItem(Farmer? who)
	{
		if (who == null)
		{
			return false;
		}
		return IsTempResortItem(who.hat.Value)
			|| IsTempResortItem(who.shirtItem.Value)
			|| IsTempResortItem(who.pantsItem.Value)
			|| IsTempResortItem(who.boots.Value);
	}

	private static void NotifyBlockedMove()
	{
		Game1.playSound("cancel");
		if (Game1.ticks - _lastBlockedToastTick < BlockedToastCooldownTicks)
		{
			return;
		}
		_lastBlockedToastTick = Game1.ticks;
		string msg = Tr.Get("looks.resort.cannotDetach", "临时度假装无法出售、存放或赠予，离开度假区会自动换回原装。");
		ResortAttireService? inst = _instance;
		if (inst?.OnShowHudToast != null)
		{
			inst.OnShowHudToast(msg);
		}
		else
		{
			Game1.addHUDMessage(new HUDMessage(msg, HUDMessage.error_type));
		}
	}

	private void NotifyToast(string msg)
	{
		if (string.IsNullOrWhiteSpace(msg))
		{
			return;
		}
		if (OnShowHudToast != null)
		{
			OnShowHudToast(msg);
		}
		else
		{
			Game1.addHUDMessage(new HUDMessage(msg, HUDMessage.newQuest_type));
		}
	}

	private static void SalePrice_Postfix(Item __instance, ref int __result)
	{
		if (IsTempResortItem(__instance))
		{
			__result = 0;
		}
	}

	private static void DisallowItemBool_Postfix(Item __instance, ref bool __result)
	{
		if (__result && IsTempResortItem(__instance))
		{
			__result = false;
		}
	}

	private static bool RejectAddItem_Prefix(Item item, ref Item? __result)
	{
		if (IsTempResortItem(item))
		{
			__result = item;
			NotifyBlockedMove();
			return false;
		}
		return true;
	}

	private static bool ChestGrabFromInventory_Prefix(Item item)
	{
		if (IsTempResortItem(item))
		{
			NotifyBlockedMove();
			return false;
		}
		return true;
	}

	private static bool DresserDeposit_Prefix(ISalable deposited_salable, ref bool __result)
	{
		if (deposited_salable is Item item && IsTempResortItem(item))
		{
			__result = false;
			NotifyBlockedMove();
			return false;
		}
		return true;
	}

	private static void ShopHighlightSell_Postfix(Item i, ref bool __result)
	{
		if (__result && IsTempResortItem(i))
		{
			__result = false;
		}
	}

	private static bool ShippingBinShip_Prefix(Item i)
	{
		if (IsTempResortItem(i))
		{
			NotifyBlockedMove();
			return false;
		}
		return true;
	}

	private static bool ShippingBinLeftClick_Prefix(ref bool __result)
	{
		if (IsTempResortItem(Game1.player?.ActiveItem))
		{
			NotifyBlockedMove();
			__result = true;
			return false;
		}
		return true;
	}

	private static bool ItemGrabMenuClick_Prefix(ItemGrabMenu __instance, int x, int y)
	{
		if (__instance == null)
		{
			return true;
		}
		// 若鼠标正拿着临时度假装并试图点击上方容器或触发存箱回调，直接拦截。
		if (IsTempResortItem(__instance.heldItem))
		{
			if (__instance.ItemsToGrabMenu != null && __instance.ItemsToGrabMenu.isWithinBounds(x, y))
			{
				NotifyBlockedMove();
				return false;
			}
			if (__instance.shippingBin && __instance.isWithinBounds(x, y))
			{
				NotifyBlockedMove();
				return false;
			}
		}
		// 若直接点击玩家背包中的临时度假装且该菜单为反向存入（如出货箱/储物箱），拦截。
		if ((__instance.reverseGrab || __instance.shippingBin) && __instance.inventory != null && __instance.inventory.isWithinBounds(x, y))
		{
			Item? clicked = __instance.inventory.getItemAt(x, y);
			if (IsTempResortItem(clicked))
			{
				NotifyBlockedMove();
				return false;
			}
		}
		return true;
	}

	private static bool MannequinDropIn_Prefix(Item dropInItem, bool probe, ref bool __result)
	{
		if (IsTempResortItem(dropInItem))
		{
			__result = false;
			if (!probe)
			{
				NotifyBlockedMove();
			}
			return false;
		}
		return true;
	}

	private static bool MannequinSwap_Prefix(Mannequin __instance, Farmer who, bool justCheckingForActivity, ref bool __result)
	{
		if (justCheckingForActivity || __instance == null || who == null)
		{
			return true;
		}
		if (who.CurrentItem is Hat || who.CurrentItem is Clothing || who.CurrentItem is Boots)
		{
			return true;
		}
		bool mannequinHasGear = __instance.hat.Value != null
			|| __instance.shirt.Value != null
			|| __instance.pants.Value != null
			|| __instance.boots.Value != null;
		if (mannequinHasGear && FarmerWearsAnyTempItem(who))
		{
			NotifyBlockedMove();
			__result = true;
			return false;
		}
		return true;
	}

	private static bool EntityHatCheckAction_Prefix(Farmer who, ref bool __result)
	{
		if (who != null && who.CurrentItem is Hat hat && IsTempResortItem(hat))
		{
			NotifyBlockedMove();
			__result = true;
			return false;
		}
		return true;
	}

	private static void FishTankDeposit_Postfix(Item item, ref bool __result)
	{
		if (__result && IsTempResortItem(item))
		{
			__result = false;
		}
	}

	private static bool ScarecrowHat_Prefix(SObject __instance, Farmer who, bool justCheckingForActivity, ref bool __result)
	{
		if (justCheckingForActivity || __instance == null || who == null)
		{
			return true;
		}
		if (string.Equals(__instance.QualifiedItemId, "(BC)126", StringComparison.Ordinal)
			&& who.CurrentItem is Hat hat
			&& IsTempResortItem(hat))
		{
			NotifyBlockedMove();
			__result = true;
			return false;
		}
		return true;
	}

	private static void NpcChooseAppearance_Postfix(NPC __instance, LocalizedContentManager? content)
	{
		try
		{
			ResortAttireService? inst = _instance;
			if (inst == null || __instance == null || __instance.SimpleNonVillagerNPC)
			{
				return;
			}
			if (!inst.IsBeachLocked(__instance.Name) || !IslandSouth.HasIslandAttire(__instance))
			{
				return;
			}
			LocalizedContentManager effectiveContent = content ?? Game1.content;
			string tex = __instance.getTextureName();
			if (string.IsNullOrWhiteSpace(tex))
			{
				return;
			}
			string spriteAsset = "Characters/" + tex + "_Beach";
			string portraitAsset = "Portraits/" + tex + "_Beach";
			if (effectiveContent.DoesAssetExist<Texture2D>(spriteAsset))
			{
				__instance.TryLoadSprites(spriteAsset, out _, effectiveContent);
			}
			if (effectiveContent.DoesAssetExist<Texture2D>(portraitAsset))
			{
				__instance.TryLoadPortraits(portraitAsset, out _, effectiveContent);
			}
		}
		catch
		{
		}
	}
}
