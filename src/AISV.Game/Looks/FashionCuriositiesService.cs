using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Group;
using AISV.Core.Text;
using AISV.Game.Approach;
using AISV.Game.Awareness;
using AISV.Game.Dialogue;
using AISV.Game.Fashion;
using AISV.Game.Group;
using AISV.Game.Npcs;
using AISV.Game.Social;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.GameData;
using StardewValley.Locations;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Looks;

/// <summary>
/// 小镇风尚怪谈与趣味彩蛋服务（M2）：
/// 1) 诅咒假人夜半换装与瞬移怪谈（双重防护不偷换临时度假装，晨间入账账本/八卦/配偶惊呼与心事/居民群求证/联机广播）；
/// 2) 海胆/马/宠物/外星人稻草人 (BC)126 戴帽 Prefix/Postfix 审判（防摘帽误判，兼容 1.6 NetMutex 异步回调）；
/// 3) 提供 <see cref="TriggerDebugCuriosity"/> 供 <c>aisv_v110_curiosity</c> 实机验收调用。
/// </summary>
public sealed class FashionCuriositiesService
{
	private const string RarecrowAlienQualifiedId = "(BC)126";
	private const string SeaUrchinItemId = "397";
	private const string CuriosityContextOwner = "AISV.FashionCuriosities";
	private const int MaxMannequinEventsPerMorning = 2;
	private const int MaxNextDayHatChatter = 2;
	private const int MutexWatchTimeoutTicks = 90;
	private const float BystanderQuipRangeTiles = 10f;

	private sealed class MannequinDaySnapshot
	{
		public bool WasSwapped;
		public Vector2 OldTile;
		public GameLocation? OldLocation;
		public bool Captured;
	}

	private sealed record PendingMannequinEvent(
		long FarmerId, string FarmerName, string? SpouseName,
		string LocationName, string LocationDisplay, bool WasSwapped, bool Moved, string OutfitHint);

	private sealed record PendingHatChatter(
		int SourceDay, string FarmerName, string EntityKind, string EntityDisplayName, string HatName);

	private sealed record PendingHorseHatWatch(Horse Horse, Farmer Who, string OldHatId, int ExpireTick);

	private sealed record PendingTankHatWatch(
		FishTankFurniture Tank, Farmer Who, int OldHatCount, string ExpectedHatId, string ExpectedHatName, int ExpireTick);

	private sealed class TankHatSnapshot
	{
		public bool Captured;
		public int HatCount;
		public Dictionary<string, int>? HatCountsById;
	}

	private readonly struct HorseHatState
	{
		public readonly bool Captured;
		public readonly string OldHatId;
		public readonly Hat? HeldHat;
		public HorseHatState(bool captured, string oldHatId, Hat? heldHat) { Captured = captured; OldHatId = oldHatId; HeldHat = heldHat; }
	}

	private readonly struct RarecrowHatState
	{
		public readonly bool Captured;
		public readonly string OldPreserved;
		public readonly string HeldHatId;
		public readonly string HeldHatName;
		public RarecrowHatState(bool captured, string oldPreserved, string heldHatId, string heldHatName)
		{
			Captured = captured; OldPreserved = oldPreserved; HeldHatId = heldHatId; HeldHatName = heldHatName;
		}
	}

	private static readonly ConditionalWeakTable<Mannequin, MannequinDaySnapshot> MannequinSnapshots = new();
	private static FashionCuriositiesService? _activeInstance;
	private static bool _patched;

	private readonly Func<ModConfig> _config;
	private readonly SocialSystem _social;
	private readonly AwarenessSystem? _awareness;
	private readonly ResidentsService? _residents;
	private readonly FashionNetService? _fashionNet;
	private readonly NpcDirectory? _npcs;
	private readonly ILog _log;

	private readonly List<PendingMannequinEvent> _pendingMannequinEvents = new();
	private readonly List<PendingHatChatter> _pendingNextDayHatChatter = new();
	private readonly Queue<List<GroupLine>> _pendingResidentsScripts = new();
	private readonly List<PendingHorseHatWatch> _pendingHorseWatches = new();
	private readonly List<PendingTankHatWatch> _pendingTankWatches = new();

	private readonly IdempotencyLedger _localEntityHatDedup = new(IdempotencyLedger.DefaultCapacity);
	private readonly IdempotencyLedger _hostEntityHatDedup = new(IdempotencyLedger.DefaultCapacity);
	private readonly IdempotencyLedger _mannequinDedup = new(64);

	private int _debugSeq;
	private int _lastBystanderQuipTick = -1000;

	public FashionCuriositiesService(
		Func<ModConfig> config,
		SocialSystem social,
		AwarenessSystem? awareness,
		ResidentsService? residents,
		FashionNetService? fashionNet,
		NpcDirectory? npcs,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_awareness = awareness;
		_residents = residents;
		_fashionNet = fashionNet;
		_npcs = npcs;
		_log = log ?? NullLog.Instance;

		_activeInstance = this;
		if (_fashionNet != null)
		{
			_fashionNet.OnHostEntityHat += HandleHostEntityHat;
		}
	}

	public bool IsEnabled => _config().ModOn && _config().EnableFashionEcosystem && _config().EnableFashionCuriosities;
	public int PendingMannequinEventCount => _pendingMannequinEvents.Count;
	public int PendingNextDayHatChatterCount => _pendingNextDayHatChatter.Count;

	// ================= Harmony 补丁安装 =================

	/// <summary>向诅咒假人、农夫过夜换装与 4 类戴帽实体安装 Harmony Prefix/Postfix 补丁（重复调用幂等）。</summary>
	public void ApplyPatches(Harmony harmony)
	{
		ArgumentNullException.ThrowIfNull(harmony);
		_activeInstance = this;
		if (_patched) return;
		_patched = true;

		PatchMethod(harmony, "Farmer.dayupdate", AccessTools.Method(typeof(Farmer), nameof(Farmer.dayupdate), new[] { typeof(int) }), nameof(FarmerDayUpdate_Prefix), postfix: null, finalizer: nameof(FarmerDayUpdate_Finalizer));
		PatchMethod(harmony, "Mannequin.DayUpdate", AccessTools.Method(typeof(Mannequin), nameof(Mannequin.DayUpdate), Type.EmptyTypes), nameof(MannequinDayUpdate_Prefix), nameof(MannequinDayUpdate_Postfix));
		PatchMethod(harmony, "FishTankFurniture.checkForAction", AccessTools.Method(typeof(FishTankFurniture), nameof(FishTankFurniture.checkForAction), new[] { typeof(Farmer), typeof(bool) }), nameof(FishTankCheckForAction_Prefix), nameof(FishTankCheckForAction_Postfix));
		PatchMethod(harmony, "Furniture.performObjectDropInAction", AccessTools.Method(typeof(Furniture), nameof(Furniture.performObjectDropInAction), new[] { typeof(Item), typeof(bool), typeof(Farmer), typeof(bool) }), nameof(FishTankDropIn_Prefix), nameof(FishTankDropIn_Postfix));
		PatchMethod(harmony, "StorageFurniture.onDresserItemDeposited", AccessTools.Method(typeof(StorageFurniture), nameof(StorageFurniture.onDresserItemDeposited), new[] { typeof(ISalable) }), nameof(FishTankMenuDeposit_Prefix), nameof(FishTankMenuDeposit_Postfix));
		PatchMethod(harmony, "Horse.checkAction", AccessTools.Method(typeof(Horse), nameof(Horse.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }), nameof(HorseCheckAction_Prefix), nameof(HorseCheckAction_Postfix));
		PatchMethod(harmony, "Pet.checkAction", AccessTools.Method(typeof(Pet), nameof(Pet.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }), nameof(PetCheckAction_Prefix), nameof(PetCheckAction_Postfix));
		PatchMethod(harmony, "Object.checkForAction", AccessTools.Method(typeof(SObject), nameof(SObject.checkForAction), new[] { typeof(Farmer), typeof(bool) }), nameof(ObjectCheckForAction_Prefix), nameof(ObjectCheckForAction_Postfix));
	}

	// ================= 生命周期 =================

	public void OnSaveLoaded()
	{
		_activeInstance = this;
		_pendingHorseWatches.Clear();
		_pendingTankWatches.Clear();
		_pendingMannequinEvents.Clear();
		_pendingNextDayHatChatter.Clear();
		_pendingResidentsScripts.Clear();
		_lastBystanderQuipTick = -1000;
	}

	public void OnDayStarted()
	{
		_pendingHorseWatches.Clear();
		_pendingTankWatches.Clear();
		if (!Context.IsWorldReady) return;
		if (!IsEnabled || !Context.IsMainPlayer)
		{
			_pendingMannequinEvents.Clear();
			_pendingNextDayHatChatter.Clear();
			return;
		}

		// 1. 消费昨晚诅咒假人夜半换装 / 瞬移队列
		if (_pendingMannequinEvents.Count > 0)
		{
			List<PendingMannequinEvent> batch = new(_pendingMannequinEvents);
			_pendingMannequinEvents.Clear();
			int processed = 0;
			for (int i = 0; i < batch.Count && processed < MaxMannequinEventsPerMorning; i++)
			{
				if (ProcessMannequinCuriosity(batch[i], immediateVisual: false, forceBypassDedup: false))
				{
					processed++;
				}
			}
		}

		// 2. 消费昨日实体戴帽的次日居民群玩梗队列
		if (_pendingNextDayHatChatter.Count > 0)
		{
			int today = GameState.Today.TotalDays;
			for (int i = _pendingNextDayHatChatter.Count - 1; i >= 0; i--)
			{
				PendingHatChatter item = _pendingNextDayHatChatter[i];
				if (item.SourceDay < today)
				{
					_pendingNextDayHatChatter.RemoveAt(i);
					QueueOrPostResidentsScript(BuildEntityHatGroupLines(item.FarmerName, item.EntityKind, item.EntityDisplayName, item.HatName));
				}
			}
		}

		TryFlushPendingResidentsScripts();
	}

	/// <summary>每帧轻量轮询：队列全空时直接返回，稳态零堆分配。</summary>
	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady) return;
		if (_pendingHorseWatches.Count > 0) PollPendingHorseWatches();
		if (_pendingTankWatches.Count > 0) PollPendingTankWatches();
		if (_pendingResidentsScripts.Count > 0 && Context.IsMainPlayer && Game1.ticks % 60 == 0) TryFlushPendingResidentsScripts();
	}

	public void OnDayEnding()
	{
		_pendingHorseWatches.Clear();
		_pendingTankWatches.Clear();
		// DayEnding 在 Mannequin.DayUpdate 之前触发，清掉昨日未消费残留以接收今晚新事件。
		_pendingMannequinEvents.Clear();
	}

	public void OnReturnedToTitle()
	{
		_pendingHorseWatches.Clear();
		_pendingTankWatches.Clear();
		_pendingMannequinEvents.Clear();
		_pendingNextDayHatChatter.Clear();
		_pendingResidentsScripts.Clear();
		_localEntityHatDedup.Clear();
		_hostEntityHatDedup.Clear();
		_mannequinDedup.Clear();
		_lastBystanderQuipTick = -1000;
	}

	// ================= 实机验收调试入口 =================

	/// <summary>实机验收调试入口：支持 "mannequin"、"urchin"、"horse"、"pet"、"rarecrow"，供 aisv_v110_curiosity 调用。</summary>
	public string TriggerDebugCuriosity(string kind)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return Tr.Get("fashion.curiosity.debug.noSave", "请先进入存档后再执行风尚怪谈测试。");
		}
		if (!IsEnabled)
		{
			return Tr.Get("fashion.curiosity.debug.disabled", "小镇风尚彩蛋功能当前未开启。");
		}

		string normalized = (kind ?? "").Trim().ToLowerInvariant();
		Farmer player = Game1.player;
		string farmerName = CleanFarmerName(player);
		GameLocation? loc = player.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "FarmHouse";

		switch (normalized)
		{
			case "mannequin":
			case "mannequin_swap":
			case "mannequin_move":
			case "cursed":
			{
				bool swap = normalized != "mannequin_move";
				string? spouse = ResolveSpouseName(player);
				string placeDisplay = ResolveHouseDisplayName(loc);
				string outfitHint = player.hat.Value?.DisplayName ?? player.shirtItem.Value?.DisplayName ?? "";
				PendingMannequinEvent evt = new(player.UniqueMultiplayerID, farmerName, spouse, locName, placeDisplay, swap, true, outfitHint);
				ProcessMannequinCuriosity(evt, immediateVisual: true, forceBypassDedup: true);
				string spouseLabel = string.IsNullOrWhiteSpace(spouse) ? Tr.Get("fashion.curiosity.debug.none", "无") : DisplayNpc(spouse);
				return Tr.Get("fashion.curiosity.debug.mannequinDone", "已触发诅咒假人怪谈测试（农夫：{{farmer}}，地点：{{place}}，配偶：{{spouse}}）。",
					("farmer", farmerName), ("place", placeDisplay), ("spouse", spouseLabel));
			}

			case "urchin":
			case "horse":
			case "pet":
			case "rarecrow":
			{
				(string entityKey, string entityDisplay) = ResolveDebugEntity(normalized, player, locName);
				(string hatId, string hatName) = ResolveDebugHat(player, normalized);
				OnEntityHatApplied(player, loc, player.Tile, normalized, entityKey, entityDisplay, hatId, hatName, isDebug: true);
				return Tr.Get("fashion.curiosity.debug.hatDone", "已触发实体戴帽审判测试（对象：{{entity}}，帽子：{{hat}}）。",
					("entity", entityDisplay), ("hat", hatName));
			}

			default:
				return Tr.Get("fashion.curiosity.debug.unknown", "不支持的彩蛋类型「{{kind}}」，可选：mannequin / urchin / horse / pet / rarecrow。", ("kind", kind ?? ""));
		}
	}

	// ================= 诅咒假人 Harmony 钩子与处理 =================

	private static void FarmerDayUpdate_Prefix(Farmer __instance, out List<Mannequin>? __state)
	{
		__state = null;
		try
		{
			if (__instance == null || !__instance.IsLocalPlayer || __instance.currentLocation == null || !FarmerWearsAnyTempResortItem(__instance)) return;
			GameLocation loc = __instance.currentLocation;
			if (loc is not FarmHouse && loc is not IslandFarmHouse && loc is not Shed) return;
			foreach (SObject obj in loc.netObjects.Values)
			{
				if (obj is Mannequin mannequin && IsCursedMannequin(mannequin) && !mannequin.swappedWithFarmerTonight.Value)
				{
					mannequin.swappedWithFarmerTonight.Value = true;
					__state ??= new List<Mannequin>(2);
					__state.Add(mannequin);
				}
			}
		}
		catch
		{
		}
	}

	private static Exception? FarmerDayUpdate_Finalizer(Farmer __instance, List<Mannequin>? __state, Exception? __exception)
	{
		_ = __instance;
		if (__state == null || __state.Count == 0) return __exception;
		try
		{
			for (int i = 0; i < __state.Count; i++)
			{
				__state[i].swappedWithFarmerTonight.Value = false;
			}
		}
		catch
		{
		}
		return __exception;
	}

	private static void MannequinDayUpdate_Prefix(Mannequin __instance)
	{
		try
		{
			FashionCuriositiesService? svc = _activeInstance;
			if (svc == null || !svc.IsEnabled || !Game1.IsMasterGame || __instance == null) return;
			if (!__instance.swappedWithFarmerTonight.Value && !IsCursedMannequin(__instance)) return;
			MannequinDaySnapshot snap = MannequinSnapshots.GetOrCreateValue(__instance);
			snap.WasSwapped = __instance.swappedWithFarmerTonight.Value;
			snap.OldTile = __instance.TileLocation;
			snap.OldLocation = __instance.Location;
			snap.Captured = true;
		}
		catch
		{
		}
	}

	private static void MannequinDayUpdate_Postfix(Mannequin __instance)
	{
		try
		{
			FashionCuriositiesService? svc = _activeInstance;
			if (svc == null || !svc.IsEnabled || !Game1.IsMasterGame || __instance == null) return;
			if (!MannequinSnapshots.TryGetValue(__instance, out MannequinDaySnapshot? snap) || !snap.Captured) return;
			snap.Captured = false;

			bool wasSwapped = snap.WasSwapped;
			bool moved = !snap.OldTile.Equals(__instance.TileLocation);
			if (!wasSwapped && !moved) return;

			svc.EnqueueMannequinNightEvent(__instance, snap.OldLocation ?? __instance.Location, wasSwapped, moved);
		}
		catch (Exception ex)
		{
			_activeInstance?._log.Debug($"诅咒假人过夜监测异常：{ex.Message}");
		}
	}

	private void EnqueueMannequinNightEvent(Mannequin mannequin, GameLocation? location, bool wasSwapped, bool moved)
	{
		Farmer? victim = ResolveMannequinVictimFarmer(location);
		long farmerId = victim?.UniqueMultiplayerID ?? Game1.MasterPlayer?.UniqueMultiplayerID ?? 0;
		string farmerName = CleanFarmerName(victim ?? Game1.MasterPlayer);
		string? spouseName = ResolveSpouseName(victim);
		string locName = location?.NameOrUniqueName ?? "FarmHouse";
		string locDisplay = ResolveHouseDisplayName(location);
		string outfitHint = mannequin.hat.Value?.DisplayName ?? mannequin.shirt.Value?.DisplayName ?? victim?.shirtItem.Value?.DisplayName ?? "";

		for (int i = 0; i < _pendingMannequinEvents.Count; i++)
		{
			PendingMannequinEvent existing = _pendingMannequinEvents[i];
			if (existing.FarmerId == farmerId && string.Equals(existing.LocationName, locName, StringComparison.OrdinalIgnoreCase))
			{
				_pendingMannequinEvents[i] = existing with
				{
					WasSwapped = existing.WasSwapped || wasSwapped,
					Moved = existing.Moved || moved,
					OutfitHint = string.IsNullOrWhiteSpace(existing.OutfitHint) ? outfitHint : existing.OutfitHint
				};
				return;
			}
		}

		_pendingMannequinEvents.Add(new PendingMannequinEvent(farmerId, farmerName, spouseName, locName, locDisplay, wasSwapped, moved, outfitHint));
		_log.Debug($"诅咒假人怪谈入队：farmer={farmerName}({farmerId}), loc={locName}, swapped={wasSwapped}, moved={moved}。");
	}

	private bool ProcessMannequinCuriosity(PendingMannequinEvent evt, bool immediateVisual, bool forceBypassDedup)
	{
		GameDate today = GameState.Today;
		string modeTag = evt.WasSwapped ? "swap" : "move";
		if (!forceBypassDedup && !_mannequinDedup.TryRecord($"mannequin:{today.TotalDays}:{evt.FarmerId}:{evt.LocationName}:{modeTag}"))
		{
			return false;
		}

		bool hasSpouse = !string.IsNullOrWhiteSpace(evt.SpouseName) && (_npcs == null || _npcs.IsEnabled(evt.SpouseName!));
		List<string> participants = BuildMannequinParticipants(hasSpouse ? evt.SpouseName : null);

		// 1. 写入 EventLedger
		string ledgerSummary = evt.WasSwapped
			? Tr.Get("fashion.curiosity.mannequin.ledgerSwap", "{{farmer}}在{{place}}一觉醒来，发现屋里的诅咒假人竟趁夜偷换了自己身上的衣服！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay))
			: Tr.Get("fashion.curiosity.mannequin.ledgerMove", "{{farmer}}放在{{place}}的诅咒假人半夜自己挪了位置，屋里透着一股说不出的古怪。", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay));
		try { _social.RecordLedgerEvent("cursed_mannequin", ledgerSummary, participants, new[] { "Emily", "Abigail", "Lewis" }, today, importance: 0.72f); }
		catch (Exception ex) { _log.Debug($"诅咒假人写记忆账本失败：{ex.Message}"); }

		// 2. 写入 GossipBook
		string gossipText = evt.WasSwapped
			? Tr.Get("fashion.curiosity.mannequin.gossipSwap", "镇上传得沸沸扬扬：{{farmer}}在{{place}}一早醒来，发现诅咒假人半夜把自己的衣服给偷换穿上了！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay))
			: Tr.Get("fashion.curiosity.mannequin.gossipMove", "听说{{farmer}}的{{place}}闹怪事了——屋里那尊诅咒假人居然趁夜自己换了站位！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay));
		try
		{
			string gossipOrigin = forceBypassDedup ? $"dbg_{++_debugSeq}_{evt.FarmerId}" : $"{evt.FarmerId}_{modeTag}";
			_social.Gossip.AddLowKey(gossipText, participants, "cursed_mannequin", gossipOrigin, today);
		}
		catch (Exception ex) { _log.Debug($"诅咒假人写八卦失败：{ex.Message}"); }

		// 3. 已婚配偶早起惊呼气泡 + 当日对话心事
		if (hasSpouse && !string.IsNullOrWhiteSpace(evt.SpouseName))
		{
			string spouseName = evt.SpouseName!;
			string mindNote = evt.WasSwapped
				? Tr.Get("fashion.curiosity.mannequin.spouseMindSwap", "今早醒来发现家里的诅咒假人居然趁夜和{{farmer}}互换了衣服，又吓人又荒唐，今天聊天时一定要追问怎么回事。", ("farmer", evt.FarmerName))
				: Tr.Get("fashion.curiosity.mannequin.spouseMindMove", "今早发现家里的诅咒假人半夜自己挪了位置，心里发毛，今天一定要和{{farmer}}商量把它搬出屋子。", ("farmer", evt.FarmerName));
			try
			{
				_social.Feelings.AddKeyMemory(spouseName, mindNote, today);
				OpenApiRegistry.Shared.InjectTemporaryContext(CuriosityContextOwner, spouseName, mindNote, today.TotalDays, today.TotalDays);
			}
			catch (Exception ex) { _log.Debug($"诅咒假人写入配偶当日心事失败：{ex.Message}"); }

			string gaspLine = evt.WasSwapped
				? Tr.Get("fashion.curiosity.mannequin.spouseGaspSwap", "咦？！{{farmer}}，你身上这身行头……家里那尊假人昨晚又搞鬼了？！", ("farmer", evt.FarmerName))
				: Tr.Get("fashion.curiosity.mannequin.spouseGaspMove", "等等，{{farmer}}……那尊假人昨晚是不是自己挪位置了？！我后背都发凉了！", ("farmer", evt.FarmerName));
			Game1.delayedActions.Add(new DelayedAction(immediateVisual ? 120 : 1500, () =>
			{
				if (!Context.IsWorldReady) return;
				NPC? spouseNpc = Game1.getCharacterFromName(spouseName);
				if (spouseNpc != null && (spouseNpc.currentLocation == Game1.currentLocation || immediateVisual))
				{
					spouseNpc.doEmote(16);
					NpcSpeech.Say(spouseNpc, gaspLine, 5400);
				}
			}));
		}

		// 4. 居民群发出“农舍衣柜夜半闹鬼求证”热议
		QueueOrPostResidentsScript(BuildMannequinGroupLines(evt, hasSpouse ? evt.SpouseName : null));

		// 5. 本地提示 + 联机全员广播
		string noticeText = evt.WasSwapped
			? Tr.Get("fashion.curiosity.mannequin.noticeSwap", "怪谈速报：{{farmer}}在{{place}}的诅咒假人半夜偷偷换走了衣服！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay))
			: Tr.Get("fashion.curiosity.mannequin.noticeMove", "怪谈速报：{{farmer}}在{{place}}的诅咒假人半夜自己挪了位置！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay));
		Notices.QueueStrong(noticeText, Tr.Get("fashion.curiosity.noticeTitle", "小镇怪谈"));
		try { Game1.playSound("cursed_mannequin"); } catch { }

		string actionId = forceBypassDedup
			? $"curiosity:mannequin:dbg:{today.TotalDays}:{++_debugSeq}"
			: $"curiosity:mannequin:{today.TotalDays}:{evt.FarmerId}:{modeTag}";
		_fashionNet?.BroadcastNotice(new FashionNotice("curiosity", noticeText, "cursed_mannequin", evt.FarmerId, actionId, "cursed_mannequin"));

		_log.Info($"诅咒假人怪谈已生效：farmer={evt.FarmerName}, place={evt.LocationName}, swapped={evt.WasSwapped}, moved={evt.Moved}。");
		return true;
	}

	// ================= 实体戴帽 Harmony Prefix/Postfix 钩子 =================

	private static void FishTankCheckForAction_Prefix(FishTankFurniture __instance, Farmer who, bool justCheckingForActivity, out TankHatSnapshot? __state)
	{
		__state = null;
		try
		{
			if (justCheckingForActivity || _activeInstance is not { IsEnabled: true } || __instance == null || who?.CurrentItem is not Hat) return;
			__state = CaptureTankHatSnapshot(__instance);
		}
		catch { __state = null; }
	}

	private static void FishTankCheckForAction_Postfix(FishTankFurniture __instance, Farmer who, bool justCheckingForActivity, TankHatSnapshot? __state)
	{
		if (justCheckingForActivity || __state is not { Captured: true }) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || __instance == null || who == null || !HasSeaUrchin(__instance)) return;
			if (TryFindAddedTankHat(__instance, __state, out Hat? addedHat) && addedHat != null)
			{
				svc.TriggerUrchinHat(__instance, who, addedHat.QualifiedItemId ?? "", CleanHatName(addedHat));
				return;
			}
			// SDV 1.6 NetMutex 异步路径：checkForAction 已把帽子存入 localDepositedItem 等待锁回调
			if (__instance.localDepositedItem is Hat pendingHat)
			{
				svc.EnqueueTankHatWatch(__instance, who, __state.HatCount, pendingHat.QualifiedItemId ?? "", CleanHatName(pendingHat));
			}
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"鱼缸海胆戴帽检测异常：{ex.Message}"); }
	}

	private static void FishTankDropIn_Prefix(Furniture __instance, Item dropInItem, bool probe, Farmer who, out TankHatSnapshot? __state)
	{
		__state = null;
		try
		{
			if (probe || _activeInstance is not { IsEnabled: true } || __instance is not FishTankFurniture tank || dropInItem is not Hat) return;
			__state = CaptureTankHatSnapshot(tank);
		}
		catch { __state = null; }
	}

	private static void FishTankDropIn_Postfix(Furniture __instance, Item dropInItem, bool probe, Farmer who, TankHatSnapshot? __state)
	{
		if (probe || __state is not { Captured: true } || __instance is not FishTankFurniture tank) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || !HasSeaUrchin(tank)) return;
			if (TryFindAddedTankHat(tank, __state, out Hat? addedHat) && addedHat != null)
			{
				svc.TriggerUrchinHat(tank, who ?? Game1.player, addedHat.QualifiedItemId ?? "", CleanHatName(addedHat));
			}
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"鱼缸 DropIn 海胆戴帽检测异常：{ex.Message}"); }
	}

	private static void FishTankMenuDeposit_Prefix(StorageFurniture __instance, ISalable deposited_salable, out TankHatSnapshot? __state)
	{
		__state = null;
		try
		{
			if (_activeInstance is not { IsEnabled: true } || __instance is not FishTankFurniture tank || deposited_salable is not Hat) return;
			__state = CaptureTankHatSnapshot(tank);
		}
		catch { __state = null; }
	}

	private static void FishTankMenuDeposit_Postfix(StorageFurniture __instance, ISalable deposited_salable, bool __result, TankHatSnapshot? __state)
	{
		if (!__result || __state is not { Captured: true } || __instance is not FishTankFurniture tank) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || !HasSeaUrchin(tank)) return;
			if (TryFindAddedTankHat(tank, __state, out Hat? addedHat) && addedHat != null)
			{
				svc.TriggerUrchinHat(tank, Game1.player, addedHat.QualifiedItemId ?? "", CleanHatName(addedHat));
			}
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"鱼缸菜单海胆戴帽检测异常：{ex.Message}"); }
	}

	private static void HorseCheckAction_Prefix(Horse __instance, Farmer who, out HorseHatState __state)
	{
		__state = default;
		try
		{
			if (_activeInstance is not { IsEnabled: true } || __instance == null || who == null) return;
			__state = new HorseHatState(true, __instance.hat.Value?.QualifiedItemId ?? "", GetFarmerHeldHat(who));
		}
		catch { __state = default; }
	}

	private static void HorseCheckAction_Postfix(Horse __instance, Farmer who, GameLocation l, HorseHatState __state)
	{
		if (!__state.Captured) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || __instance == null || who == null) return;
			Hat? newHat = __instance.hat.Value;
			string newHatId = newHat?.QualifiedItemId ?? "";

			// 仅新戴上或换上新帽触发；摘帽（newHatId 为空）严禁误判！
			if (!string.IsNullOrEmpty(newHatId) && !string.Equals(__state.OldHatId, newHatId, StringComparison.OrdinalIgnoreCase))
			{
				svc.TriggerHorseHat(__instance, who, l, newHat!);
				return;
			}

			// SDV 1.6 Horse.checkAction 通过 mutex.RequestLock 异步戴帽：仅在手持帽子且尚未上马时挂载短时监视
			if (string.Equals(__state.OldHatId, newHatId, StringComparison.OrdinalIgnoreCase) && __state.HeldHat != null && __instance.rider == null)
			{
				svc.EnqueueHorseHatWatch(__instance, who, __state.OldHatId);
			}
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"马匹戴帽检测异常：{ex.Message}"); }
	}

	private static void PetCheckAction_Prefix(Pet __instance, Farmer who, out string? __state)
	{
		__state = null;
		try
		{
			if (_activeInstance is not { IsEnabled: true } || __instance == null || who == null) return;
			__state = __instance.hat.Value?.QualifiedItemId ?? "";
		}
		catch { __state = null; }
	}

	private static void PetCheckAction_Postfix(Pet __instance, Farmer who, GameLocation l, string? __state)
	{
		if (__state == null) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || __instance == null || who == null) return;
			Hat? newHat = __instance.hat.Value;
			string newHatId = newHat?.QualifiedItemId ?? "";
			if (string.IsNullOrEmpty(newHatId) || string.Equals(__state, newHatId, StringComparison.OrdinalIgnoreCase)) return;
			svc.TriggerPetHat(__instance, who, l, newHat!);
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"宠物戴帽检测异常：{ex.Message}"); }
	}

	private static void ObjectCheckForAction_Prefix(SObject __instance, Farmer who, bool justCheckingForActivity, out RarecrowHatState __state)
	{
		__state = default;
		if (justCheckingForActivity || __instance == null || !string.Equals(__instance.QualifiedItemId, RarecrowAlienQualifiedId, StringComparison.Ordinal)) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } || who == null) return;
			Hat? heldHat = GetFarmerHeldHat(who);
			__state = new RarecrowHatState(true, __instance.preservedParentSheetIndex.Value ?? "", heldHat?.QualifiedItemId ?? "", heldHat != null ? CleanHatName(heldHat) : "");
		}
		catch { __state = default; }
	}

	private static void ObjectCheckForAction_Postfix(SObject __instance, Farmer who, bool justCheckingForActivity, RarecrowHatState __state)
	{
		if (justCheckingForActivity || !__state.Captured || __instance == null) return;
		try
		{
			if (_activeInstance is not { IsEnabled: true } svc || !string.Equals(__instance.QualifiedItemId, RarecrowAlienQualifiedId, StringComparison.Ordinal)) return;
			string newPreserved = __instance.preservedParentSheetIndex.Value ?? "";
			if (string.IsNullOrWhiteSpace(newPreserved) || string.Equals(__state.OldPreserved, newPreserved, StringComparison.OrdinalIgnoreCase)) return;

			string hatId = newPreserved.StartsWith("(", StringComparison.Ordinal) ? newPreserved : "(H)" + newPreserved;
			string hatName = !string.IsNullOrWhiteSpace(__state.HeldHatName) && string.Equals(__state.HeldHatId, hatId, StringComparison.OrdinalIgnoreCase)
				? __state.HeldHatName
				: ResolveHatDisplayName(hatId);
			svc.TriggerRarecrowHat(__instance, who ?? Game1.player, hatId, hatName);
		}
		catch (Exception ex) { _activeInstance?._log.Debug($"外星人稻草人戴帽检测异常：{ex.Message}"); }
	}

	// ================= 异步 NetMutex 监视轮询 =================

	private void EnqueueHorseHatWatch(Horse horse, Farmer who, string oldHatId)
	{
		for (int i = 0; i < _pendingHorseWatches.Count; i++)
		{
			if (ReferenceEquals(_pendingHorseWatches[i].Horse, horse)) return;
		}
		_pendingHorseWatches.Add(new PendingHorseHatWatch(horse, who, oldHatId, Game1.ticks + MutexWatchTimeoutTicks));
	}

	private void PollPendingHorseWatches()
	{
		int nowTick = Game1.ticks;
		for (int i = _pendingHorseWatches.Count - 1; i >= 0; i--)
		{
			PendingHorseHatWatch w = _pendingHorseWatches[i];
			Hat? curHat = w.Horse.hat.Value;
			string curHatId = curHat?.QualifiedItemId ?? "";
			if (!string.IsNullOrEmpty(curHatId) && !string.Equals(curHatId, w.OldHatId, StringComparison.OrdinalIgnoreCase))
			{
				_pendingHorseWatches.RemoveAt(i);
				TriggerHorseHat(w.Horse, w.Who, w.Horse.currentLocation, curHat!);
				continue;
			}
			// 明确检测到摘帽（原本有帽 -> 变为无帽）则静默移除，绝不误判
			if ((string.IsNullOrEmpty(curHatId) && !string.IsNullOrEmpty(w.OldHatId)) || nowTick >= w.ExpireTick)
			{
				_pendingHorseWatches.RemoveAt(i);
			}
		}
	}

	private void EnqueueTankHatWatch(FishTankFurniture tank, Farmer who, int oldHatCount, string expectedHatId, string expectedHatName)
	{
		for (int i = 0; i < _pendingTankWatches.Count; i++)
		{
			if (ReferenceEquals(_pendingTankWatches[i].Tank, tank)) return;
		}
		_pendingTankWatches.Add(new PendingTankHatWatch(tank, who, oldHatCount, expectedHatId, expectedHatName, Game1.ticks + MutexWatchTimeoutTicks));
	}

	private void PollPendingTankWatches()
	{
		int nowTick = Game1.ticks;
		for (int i = _pendingTankWatches.Count - 1; i >= 0; i--)
		{
			PendingTankHatWatch w = _pendingTankWatches[i];
			if (CountHatsInTank(w.Tank) > w.OldHatCount)
			{
				_pendingTankWatches.RemoveAt(i);
				string hatId = w.ExpectedHatId;
				string hatName = w.ExpectedHatName;
				if (string.IsNullOrWhiteSpace(hatId) && FindLastHatInTank(w.Tank) is Hat lastHat)
				{
					hatId = lastHat.QualifiedItemId ?? "";
					hatName = CleanHatName(lastHat);
				}
				TriggerUrchinHat(w.Tank, w.Who, hatId, hatName);
				continue;
			}
			if (w.Tank.localDepositedItem == null || nowTick >= w.ExpireTick)
			{
				_pendingTankWatches.RemoveAt(i);
			}
		}
	}

	// ================= 实体戴帽触发管线 & 房主幂等处理器 =================

	private void TriggerUrchinHat(FishTankFurniture tank, Farmer? who, string hatId, string hatName)
	{
		GameLocation? loc = tank.Location ?? who?.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "FarmHouse";
		string entityKey = $"urchin:{locName}:{(int)tank.TileLocation.X},{(int)tank.TileLocation.Y}";
		string entityDisplay = Tr.Get("fashion.curiosity.entity.urchin", "鱼缸里的海胆");
		OnEntityHatApplied(who ?? Game1.player, loc, tank.TileLocation, "urchin", entityKey, entityDisplay, hatId, hatName, isDebug: false);
	}

	private void TriggerHorseHat(Horse horse, Farmer? who, GameLocation? loc, Hat hat)
	{
		GameLocation? effectiveLoc = loc ?? horse.currentLocation ?? who?.currentLocation ?? Game1.currentLocation;
		string entityKey = "horse:" + (horse.HorseId != Guid.Empty ? horse.HorseId.ToString("N") : SanitizeKeySegment(horse.Name));
		string rawName = TextTools.CleanForGame(horse.displayName ?? horse.Name ?? "").Trim();
		string entityDisplay = rawName.Length > 0
			? Tr.Get("fashion.curiosity.entity.horseNamed", "爱马「{{name}}」", ("name", rawName))
			: Tr.Get("fashion.curiosity.entity.horseDefault", "农场的马儿");
		OnEntityHatApplied(who ?? Game1.player, effectiveLoc, horse.Tile, "horse", entityKey, entityDisplay, hat.QualifiedItemId ?? "", CleanHatName(hat), isDebug: false);
	}

	private void TriggerPetHat(Pet pet, Farmer? who, GameLocation? loc, Hat hat)
	{
		GameLocation? effectiveLoc = loc ?? pet.currentLocation ?? who?.currentLocation ?? Game1.currentLocation;
		string entityKey = "pet:" + (pet.petId.Value != Guid.Empty ? pet.petId.Value.ToString("N") : SanitizeKeySegment(pet.Name));
		string rawName = TextTools.CleanForGame(pet.displayName ?? pet.Name ?? "").Trim();
		string entityDisplay = rawName.Length > 0
			? Tr.Get("fashion.curiosity.entity.petNamed", "宠物「{{name}}」", ("name", rawName))
			: Tr.Get("fashion.curiosity.entity.petDefault", "农场小宠物");
		OnEntityHatApplied(who ?? Game1.player, effectiveLoc, pet.Tile, "pet", entityKey, entityDisplay, hat.QualifiedItemId ?? "", CleanHatName(hat), isDebug: false);
	}

	private void TriggerRarecrowHat(SObject scarecrow, Farmer? who, string hatId, string hatName)
	{
		GameLocation? loc = scarecrow.Location ?? who?.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "Farm";
		string entityKey = $"rarecrow:{locName}:{(int)scarecrow.TileLocation.X},{(int)scarecrow.TileLocation.Y}";
		string entityDisplay = Tr.Get("fashion.curiosity.entity.rarecrow", "外星人稻草人");
		OnEntityHatApplied(who ?? Game1.player, loc, scarecrow.TileLocation, "rarecrow", entityKey, entityDisplay, hatId, hatName, isDebug: false);
	}

	private void OnEntityHatApplied(
		Farmer? who, GameLocation? location, Vector2 tile,
		string entityKind, string entityKey, string entityDisplayName,
		string hatId, string hatName, bool isDebug)
	{
		if (!Context.IsWorldReady || string.IsNullOrWhiteSpace(hatId)) return;
		Farmer? actor = who ?? Game1.player;
		if (actor != null && !actor.IsLocalPlayer && !isDebug) return;

		GameDate today = GameState.Today;
		string cleanHatId = hatId.Trim();
		string cleanHatName = string.IsNullOrWhiteSpace(hatName) ? ResolveHatDisplayName(cleanHatId) : hatName.Trim();
		string cleanEntityKey = string.IsNullOrWhiteSpace(entityKey) ? entityKind : entityKey.Trim();
		if (!isDebug && !_localEntityHatDedup.TryRecord($"{today.TotalDays}:{cleanEntityKey}:{cleanHatId}")) return;

		long farmerId = actor?.UniqueMultiplayerID ?? Game1.player?.UniqueMultiplayerID ?? 0;
		string farmerName = CleanFarmerName(actor ?? Game1.player);
		string locationName = location?.NameOrUniqueName ?? Game1.currentLocation?.NameOrUniqueName ?? "Farm";

		// 1. 上报 AwarenessSystem（entity_hat_prank，携带 entity 与 hat 匹配 catalog.json）
		string obsSummary = Tr.Get("fashion.curiosity.hat.obsSummary", "{{farmer}}给{{entity}}戴上了一顶{{hat}}。",
			("farmer", farmerName), ("entity", entityDisplayName), ("hat", cleanHatName));
		List<string> awarenessReport = new(4);
		try
		{
			_awareness?.Record(new Observation(
				"entity_hat_prank", farmerName, null, locationName, obsSummary, tile,
				Observation.Map(("entity", entityDisplayName), ("entityKind", entityKind), ("hat", cleanHatName), ("hatId", cleanHatId))),
				awarenessReport);
		}
		catch (Exception ex) { _log.Debug($"实体戴帽写入感知系统失败：{ex.Message}"); }

		// 2. 附近路人吐槽气泡（避免与 AwarenessSystem 已冒出的气泡重复叠屏）
		if (!awarenessReport.Any(line => line.Contains("冒了一句", StringComparison.Ordinal)))
		{
			TryShowNearbyBystanderQuip(location ?? Game1.currentLocation, tile, entityKind, entityDisplayName, cleanHatName, forceCooldownBypass: isDebug);
		}

		// 3. 房主直接入账八卦/次日群聊玩梗，远端客机经 FashionNetService 幂等上报房主
		string actionId = isDebug
			? $"entity_hat:dbg:{today.TotalDays}:{++_debugSeq}:{cleanEntityKey}:{cleanHatId}"
			: $"entity_hat:{today.TotalDays}:{cleanEntityKey}:{cleanHatId}";
		EntityHatReport report = new(farmerId, farmerName, today.TotalDays, locationName, entityKind, cleanEntityKey, entityDisplayName, cleanHatId, cleanHatName, actionId);

		if (_fashionNet != null)
		{
			if (!_fashionNet.ReportEntityHat(report, out string? err) && !string.IsNullOrWhiteSpace(err))
			{
				_log.Debug($"实体戴帽联机上报跳过：{err}");
			}
		}
		else if (Context.IsMainPlayer)
		{
			HandleHostEntityHat(farmerId, report);
		}

		if (isDebug)
		{
			string debugNotice = Tr.Get("fashion.curiosity.hat.debugNotice", "戴帽审判：{{farmer}}给{{entity}}戴上了「{{hat}}」！",
				("farmer", farmerName), ("entity", entityDisplayName), ("hat", cleanHatName));
			Notices.QueueStrong(debugNotice, Tr.Get("fashion.curiosity.noticeTitle", "小镇怪谈"));
			if (Context.IsMainPlayer)
			{
				QueueOrPostResidentsScript(BuildEntityHatGroupLines(farmerName, entityKind, entityDisplayName, cleanHatName));
				TryFlushPendingResidentsScripts();
			}
		}
	}

	/// <summary>房主权威处理实体戴帽上报（本机直调或远端客机送达），按 Day + EntityKey + HatId 幂等去重。</summary>
	public void HandleHostEntityHat(long fromFarmerId, EntityHatReport report)
	{
		if (report == null || !Context.IsWorldReady || !IsEnabled) return;
		int day = report.TotalDay > 0 ? report.TotalDay : GameState.Today.TotalDays;
		string entityKey = (report.EntityKey ?? "").Trim();
		string hatId = (report.HatId ?? "").Trim();
		bool isDebugAction = !string.IsNullOrWhiteSpace(report.ActionId) && report.ActionId.StartsWith("entity_hat:dbg:", StringComparison.OrdinalIgnoreCase);
		if (!_hostEntityHatDedup.TryRecord(isDebugAction ? report.ActionId.Trim() : $"{day}:{entityKey}:{hatId}")) return;

		long farmerId = report.FarmerId != 0 ? report.FarmerId : fromFarmerId;
		string farmerName = string.IsNullOrWhiteSpace(report.FarmerName) ? CleanFarmerName(Game1.GetPlayer(farmerId)) : report.FarmerName.Trim();
		string entityKind = string.IsNullOrWhiteSpace(report.EntityKind) ? "pet" : report.EntityKind.Trim().ToLowerInvariant();
		string entityDisplay = string.IsNullOrWhiteSpace(report.EntityDisplayName) ? DefaultEntityDisplay(entityKind) : report.EntityDisplayName.Trim();
		string hatName = string.IsNullOrWhiteSpace(report.HatName) ? ResolveHatDisplayName(hatId) : report.HatName.Trim();
		GameDate today = GameState.Today;

		List<string> gossipParticipants = BuildHatParticipants(entityKind);
		string gossipLine = Tr.Get("fashion.curiosity.hat.gossip", "{{farmer}}居然给{{entity}}戴上了一顶「{{hat}}」，听说路过瞧见的镇民都笑得合不拢嘴。",
			("farmer", farmerName), ("entity", entityDisplay), ("hat", hatName));
		try
		{
			_social.Gossip.AddLowKey(gossipLine, gossipParticipants, "entity_hat_prank", isDebugAction ? $"dbg_{++_debugSeq}_{entityKind}" : $"{day}_{entityKey}_{hatId}", today);
		}
		catch (Exception ex) { _log.Debug($"实体戴帽写八卦失败：{ex.Message}"); }

		try
		{
			string ledgerSummary = Tr.Get("fashion.curiosity.hat.ledger", "{{farmer}}给{{entity}}戴上了「{{hat}}」，成了镇上的新鲜趣闻。",
				("farmer", farmerName), ("entity", entityDisplay), ("hat", hatName));
			_social.RecordLedgerEvent("entity_hat_prank", ledgerSummary, gossipParticipants, null, today, importance: 0.55f);
		}
		catch (Exception ex) { _log.Debug($"实体戴帽写账本失败：{ex.Message}"); }

		if (!isDebugAction && _pendingNextDayHatChatter.Count < MaxNextDayHatChatter)
		{
			_pendingNextDayHatChatter.Add(new PendingHatChatter(today.TotalDays, farmerName, entityKind, entityDisplay, hatName));
		}
		_log.Debug($"房主已入账实体戴帽趣闻：farmer={farmerName}, kind={entityKind}, entity={entityDisplay}, hat={hatName}。");
	}

	// ================= 路人吐槽、居民群剧本与辅助工具 =================

	private void TryShowNearbyBystanderQuip(GameLocation? location, Vector2 originTile, string entityKind, string entityDisplay, string hatName, bool forceCooldownBypass)
	{
		if (location?.characters == null || (!forceCooldownBypass && Game1.ticks - _lastBystanderQuipTick < 180)) return;
		NPC? nearest = null;
		float bestDistSq = BystanderQuipRangeTiles * BystanderQuipRangeTiles;
		for (int i = 0; i < location.characters.Count; i++)
		{
			NPC npc = location.characters[i];
			if (npc == null || !ApproachCoordinator.IsVillager(npc) || npc.isSleeping.Value || npc.IsInvisible) continue;
			if (_npcs != null && !_npcs.IsEnabled(npc.Name)) continue;
			float distSq = Vector2.DistanceSquared(npc.Tile, originTile);
			if (distSq <= bestDistSq)
			{
				bestDistSq = distSq;
				nearest = npc;
			}
		}
		if (nearest == null) return;

		_lastBystanderQuipTick = Game1.ticks;
		if (Game1.player != null && nearest.currentLocation == Game1.player.currentLocation)
		{
			nearest.faceTowardFarmerForPeriod(4200, 12, false, Game1.player);
		}
		nearest.doEmote(56);
		NpcSpeech.Say(nearest, BuildEntityHatQuip(entityKind, entityDisplay, hatName), 4400);
	}

	private static string BuildEntityHatQuip(string entityKind, string entityDisplay, string hatName) => entityKind switch
	{
		"urchin" => Tr.Get("fashion.curiosity.quip.urchin", "噗……你居然连{{entity}}都给配了顶「{{hat}}」？！这鱼缸审美太超前了！", ("entity", entityDisplay), ("hat", hatName)),
		"horse" => Tr.Get("fashion.curiosity.quip.horse", "哈哈，{{entity}}戴上「{{hat}}」也太神气了吧，回头率比骑手还高！", ("entity", entityDisplay), ("hat", hatName)),
		"rarecrow" => Tr.Get("fashion.curiosity.quip.rarecrow", "等等，给{{entity}}扣上「{{hat}}」……乌鸦看了怕不是要笑场！", ("entity", entityDisplay), ("hat", hatName)),
		_ => Tr.Get("fashion.curiosity.quip.pet", "天哪，{{entity}}戴着「{{hat}}」简直可爱到犯规！", ("entity", entityDisplay), ("hat", hatName))
	};

	private List<GroupLine> BuildMannequinGroupLines(PendingMannequinEvent evt, string? spouseName)
	{
		List<GroupLine> lines = new(3);
		if (_residents == null) return lines;
		IReadOnlyList<NPC> members = _residents.Members();
		if (members.Count == 0) return lines;
		HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

		string lead = !string.IsNullOrWhiteSpace(spouseName) && memberSet.Contains(spouseName!)
			? spouseName!
			: PickGroupSpeaker(memberSet, members, null, "Abigail", "Emily", "Sebastian", "Haley", "Sam");
		string second = PickGroupSpeaker(memberSet, members, lead, "Emily", "Abigail", "Maru", "Robin", "Lewis", "Shane");

		string line1 = evt.WasSwapped
			? Tr.Get("fashion.curiosity.mannequin.groupLine1Swap", "【农舍衣柜夜半闹鬼求证】救命！{{farmer}}今早醒来发现{{place}}那尊假人半夜把自己身上的衣服全偷换穿走了，这玩意儿真不会成精了吧？！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay))
			: Tr.Get("fashion.curiosity.mannequin.groupLine1Move", "【农舍衣柜夜半闹鬼求证】有人懂假人吗？{{farmer}}放在{{place}}的假人昨晚自己挪了位置，半夜听着木头咯吱响怪瘆人的！", ("farmer", evt.FarmerName), ("place", evt.LocationDisplay));
		lines.Add(new GroupLine(lead, line1, "surprised"));

		if (!string.Equals(second, lead, StringComparison.OrdinalIgnoreCase))
		{
			string line2 = string.Equals(second, "Emily", StringComparison.OrdinalIgnoreCase)
				? Tr.Get("fashion.curiosity.mannequin.groupLine2Emily", "哇，我早就觉得那类老木头假人带着奇怪的灵气波动！要不要拿去皮埃尔店里的小礼拜堂净一净？")
				: Tr.Get("fashion.curiosity.mannequin.groupLine2Other", "听起来像真撞见诅咒假人了！{{farmer}}今晚睡觉前记得把衣柜门锁好啊！", ("farmer", evt.FarmerName));
			lines.Add(new GroupLine(second, line2, "excited"));
		}
		return lines;
	}

	private List<GroupLine> BuildEntityHatGroupLines(string farmerName, string entityKind, string entityDisplay, string hatName)
	{
		List<GroupLine> lines = new(2);
		if (_residents == null) return lines;
		IReadOnlyList<NPC> members = _residents.Members();
		if (members.Count == 0) return lines;
		HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

		string lead = entityKind switch
		{
			"urchin" => PickGroupSpeaker(memberSet, members, null, "Willy", "Emily", "Haley", "Abigail", "Sam"),
			"horse" => PickGroupSpeaker(memberSet, members, null, "Marnie", "Robin", "Haley", "Sam", "Shane"),
			"rarecrow" => PickGroupSpeaker(memberSet, members, null, "Maru", "Demetrius", "Abigail", "Sam", "Emily"),
			_ => PickGroupSpeaker(memberSet, members, null, "Marnie", "Emily", "Haley", "Penny", "Sam")
		};
		string second = PickGroupSpeaker(memberSet, members, lead, "Emily", "Haley", "Sam", "Abigail", "Shane", "Gus");

		lines.Add(new GroupLine(lead, Tr.Get("fashion.curiosity.hat.groupLine1",
			"昨天谁看见了？{{farmer}}居然给{{entity}}戴上了一顶「{{hat}}」，整个山谷的风尚标准一下子被拉到了新高度！",
			("farmer", farmerName), ("entity", entityDisplay), ("hat", hatName)), "happy"));

		if (!string.Equals(second, lead, StringComparison.OrdinalIgnoreCase))
		{
			lines.Add(new GroupLine(second, Tr.Get("fashion.curiosity.hat.groupLine2",
				"哈哈哈我也听说了！下次再路过农场，我一定要好好瞻仰一下戴着「{{hat}}」的{{entity}}！",
				("entity", entityDisplay), ("hat", hatName)), "excited"));
		}
		return lines;
	}

	private void QueueOrPostResidentsScript(List<GroupLine> lines)
	{
		if (lines == null || lines.Count == 0 || _residents == null || !Context.IsMainPlayer) return;
		if (!_residents.IsBusy && _residents.PostScripted(lines)) return;
		if (_pendingResidentsScripts.Count < 4) _pendingResidentsScripts.Enqueue(lines);
	}

	private void TryFlushPendingResidentsScripts()
	{
		if (_residents == null || _pendingResidentsScripts.Count == 0 || _residents.IsBusy || !Context.IsMainPlayer) return;
		List<GroupLine> next = _pendingResidentsScripts.Peek();
		if (_residents.PostScripted(next))
		{
			_pendingResidentsScripts.Dequeue();
			return;
		}
		HashSet<string> members = new(_residents.Members().Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
		if (next.Any(l => !members.Contains(l.Speaker))) _pendingResidentsScripts.Dequeue();
	}

	private static string PickGroupSpeaker(HashSet<string> memberSet, IReadOnlyList<NPC> members, string? exclude, params string[] preferred)
	{
		for (int i = 0; i < preferred.Length; i++)
		{
			if (!string.Equals(preferred[i], exclude, StringComparison.OrdinalIgnoreCase) && memberSet.Contains(preferred[i])) return preferred[i];
		}
		for (int i = 0; i < members.Count; i++)
		{
			if (!string.Equals(members[i].Name, exclude, StringComparison.OrdinalIgnoreCase)) return members[i].Name;
		}
		return members[0].Name;
	}

	private List<string> BuildMannequinParticipants(string? spouseName)
	{
		List<string> list = new(4);
		if (!string.IsNullOrWhiteSpace(spouseName)) list.Add(spouseName!.Trim());
		AddEnabledNpc(list, "Emily");
		AddEnabledNpc(list, "Abigail");
		if (list.Count == 0) list.Add("Emily");
		return list;
	}

	private List<string> BuildHatParticipants(string entityKind)
	{
		List<string> list = new(3);
		switch (entityKind)
		{
			case "urchin": AddEnabledNpc(list, "Willy"); AddEnabledNpc(list, "Emily"); break;
			case "horse": AddEnabledNpc(list, "Marnie"); AddEnabledNpc(list, "Haley"); break;
			case "rarecrow": AddEnabledNpc(list, "Maru"); AddEnabledNpc(list, "Abigail"); break;
			default: AddEnabledNpc(list, "Marnie"); AddEnabledNpc(list, "Emily"); break;
		}
		if (list.Count == 0) list.Add("Emily");
		return list;
	}

	private void AddEnabledNpc(List<string> list, string npcName)
	{
		if ((_npcs == null || _npcs.IsEnabled(npcName)) && !list.Contains(npcName, StringComparer.OrdinalIgnoreCase)) list.Add(npcName);
	}

	private static bool FarmerWearsAnyTempResortItem(Farmer? who) =>
		who != null && (ResortAttireService.IsTempResortItem(who.hat.Value)
			|| ResortAttireService.IsTempResortItem(who.shirtItem.Value)
			|| ResortAttireService.IsTempResortItem(who.pantsItem.Value)
			|| ResortAttireService.IsTempResortItem(who.boots.Value));

	private static bool IsCursedMannequin(Mannequin mannequin)
	{
		try
		{
			Dictionary<string, MannequinData>? table = DataLoader.Mannequins(Game1.content);
			if (table != null && !string.IsNullOrWhiteSpace(mannequin.ItemId)
				&& table.TryGetValue(mannequin.ItemId, out MannequinData? data) && data != null)
			{
				return data.Cursed;
			}
		}
		catch { }
		return !string.IsNullOrWhiteSpace(mannequin.ItemId) && mannequin.ItemId.Contains("Cursed", StringComparison.OrdinalIgnoreCase);
	}

	private static Farmer? ResolveMannequinVictimFarmer(GameLocation? location)
	{
		if (location is FarmHouse farmHouse) return farmHouse.owner ?? Game1.MasterPlayer;
		if (location is IslandFarmHouse)
		{
			foreach (Farmer f in location.farmers) { if (f != null) return f; }
			foreach (Farmer f in Game1.getAllFarmers())
			{
				if (f != null && string.Equals(f.lastSleepLocation.Value, location.NameOrUniqueName, StringComparison.OrdinalIgnoreCase)) return f;
			}
			return Game1.MasterPlayer;
		}
		if (location != null)
		{
			foreach (Farmer f in location.farmers) { if (f != null) return f; }
		}
		return Game1.MasterPlayer ?? Game1.player;
	}

	private static string? ResolveSpouseName(Farmer? farmer)
	{
		if (farmer == null) return null;
		if (!string.IsNullOrWhiteSpace(farmer.spouse)) return farmer.spouse.Trim();
		NPC? spouseNpc = farmer.getSpouse();
		return !string.IsNullOrWhiteSpace(spouseNpc?.Name) ? spouseNpc.Name.Trim() : null;
	}

	private static string ResolveHouseDisplayName(GameLocation? location) => location switch
	{
		IslandFarmHouse => Tr.Get("fashion.curiosity.place.islandHouse", "姜岛农舍"),
		Cabin => Tr.Get("fashion.curiosity.place.cabin", "农场小屋"),
		Shed => Tr.Get("fashion.curiosity.place.shed", "农场棚屋"),
		_ => Tr.Get("fashion.curiosity.place.farmHouse", "农舍")
	};

	private static TankHatSnapshot CaptureTankHatSnapshot(FishTankFurniture tank)
	{
		int count = 0;
		Dictionary<string, int>? byId = null;
		if (tank.heldItems != null)
		{
			for (int i = 0; i < tank.heldItems.Count; i++)
			{
				if (tank.heldItems[i] is Hat hat)
				{
					count++;
					byId ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
					string id = hat.QualifiedItemId ?? "";
					byId[id] = byId.TryGetValue(id, out int prev) ? prev + 1 : 1;
				}
			}
		}
		return new TankHatSnapshot { Captured = true, HatCount = count, HatCountsById = byId };
	}

	private static bool TryFindAddedTankHat(FishTankFurniture tank, TankHatSnapshot before, out Hat? addedHat)
	{
		addedHat = null;
		if (tank.heldItems == null) return false;
		int afterCount = 0;
		Dictionary<string, int> afterById = new(StringComparer.OrdinalIgnoreCase);
		Hat? lastHat = null;
		for (int i = 0; i < tank.heldItems.Count; i++)
		{
			if (tank.heldItems[i] is Hat hat)
			{
				afterCount++;
				lastHat = hat;
				string id = hat.QualifiedItemId ?? "";
				afterById[id] = afterById.TryGetValue(id, out int prev) ? prev + 1 : 1;
			}
		}
		if (afterCount <= before.HatCount) return false;

		for (int i = tank.heldItems.Count - 1; i >= 0; i--)
		{
			if (tank.heldItems[i] is Hat hat)
			{
				string id = hat.QualifiedItemId ?? "";
				int beforeN = before.HatCountsById != null && before.HatCountsById.TryGetValue(id, out int b) ? b : 0;
				if (afterById.TryGetValue(id, out int a) && a > beforeN)
				{
					addedHat = hat;
					return true;
				}
			}
		}
		addedHat = lastHat;
		return addedHat != null;
	}

	private static bool HasSeaUrchin(FishTankFurniture tank)
	{
		if (tank.tankFish != null)
		{
			for (int i = 0; i < tank.tankFish.Count; i++)
			{
				if (tank.tankFish[i]?.CanWearHat() == true) return true;
			}
		}
		return tank.GetItemCount(SeaUrchinItemId) > 0;
	}

	private static int CountHatsInTank(FishTankFurniture tank)
	{
		if (tank.heldItems == null) return 0;
		int count = 0;
		for (int i = 0; i < tank.heldItems.Count; i++) { if (tank.heldItems[i] is Hat) count++; }
		return count;
	}

	private static Hat? FindLastHatInTank(FishTankFurniture tank)
	{
		if (tank.heldItems == null) return null;
		for (int i = tank.heldItems.Count - 1; i >= 0; i--) { if (tank.heldItems[i] is Hat hat) return hat; }
		return null;
	}

	private static Hat? GetFarmerHeldHat(Farmer? who)
	{
		if (who == null) return null;
		if (who.CurrentItem is Hat cur) return cur;
		if (who.Items != null && who.CurrentToolIndex >= 0 && who.CurrentToolIndex < who.Items.Count) return who.Items[who.CurrentToolIndex] as Hat;
		return null;
	}

	private static (string EntityKey, string EntityDisplay) ResolveDebugEntity(string kind, Farmer player, string locName)
	{
		switch (kind)
		{
			case "urchin":
				return ($"urchin:{locName}:debug", Tr.Get("fashion.curiosity.entity.urchin", "鱼缸里的海胆"));
			case "horse":
			{
				string horseName = TextTools.CleanForGame(player.horseName.Value ?? "").Trim();
				string display = horseName.Length > 0
					? Tr.Get("fashion.curiosity.entity.horseNamed", "爱马「{{name}}」", ("name", horseName))
					: Tr.Get("fashion.curiosity.entity.horseDefault", "农场的马儿");
				return ("horse:debug", display);
			}
			case "rarecrow":
				return ($"rarecrow:{locName}:debug", Tr.Get("fashion.curiosity.entity.rarecrow", "外星人稻草人"));
			default:
			{
				string petName = "";
				try { petName = TextTools.CleanForGame(player.getPetDisplayName() ?? "").Trim(); } catch { }
				string display = petName.Length > 0
					? Tr.Get("fashion.curiosity.entity.petNamed", "宠物「{{name}}」", ("name", petName))
					: Tr.Get("fashion.curiosity.entity.petDefault", "农场小宠物");
				return ("pet:debug", display);
			}
		}
	}

	private static (string HatId, string HatName) ResolveDebugHat(Farmer player, string kind)
	{
		if (player.hat.Value is Hat worn) return (worn.QualifiedItemId ?? "(H)4", CleanHatName(worn));
		string candidateId = kind switch { "urchin" => "(H)9", "horse" => "(H)0", "rarecrow" => "(H)28", _ => "(H)4" };
		return (candidateId, ResolveHatDisplayName(candidateId));
	}

	private static string DefaultEntityDisplay(string entityKind) => entityKind switch
	{
		"urchin" => Tr.Get("fashion.curiosity.entity.urchin", "鱼缸里的海胆"),
		"horse" => Tr.Get("fashion.curiosity.entity.horseDefault", "农场的马儿"),
		"rarecrow" => Tr.Get("fashion.curiosity.entity.rarecrow", "外星人稻草人"),
		_ => Tr.Get("fashion.curiosity.entity.petDefault", "农场小宠物")
	};

	private static string CleanFarmerName(Farmer? farmer)
	{
		string name = TextTools.CleanForGame(farmer?.Name ?? "").Trim();
		return name.Length > 0 ? name : Tr.Get("fashion.curiosity.defaultFarmer", "农夫");
	}

	private static string CleanHatName(Hat hat)
	{
		string name = TextTools.CleanForGame(hat.DisplayName ?? hat.Name ?? "").Trim();
		return name.Length > 0 ? name : Tr.Get("fashion.curiosity.defaultHat", "小帽子");
	}

	private static string ResolveHatDisplayName(string hatId)
	{
		try
		{
			string clean = TextTools.CleanForGame(ItemRegistry.GetData(hatId)?.DisplayName ?? "").Trim();
			if (clean.Length > 0) return clean;
		}
		catch { }
		return Tr.Get("fashion.curiosity.defaultHat", "小帽子");
	}

	private string DisplayNpc(string npcName)
	{
		if (_npcs != null) return _npcs.Names.Display(npcName);
		try { return TextTools.CleanForGame(Game1.getCharacterFromName(npcName, mustBeVillager: false)?.displayName ?? NPC.GetDisplayName(npcName) ?? npcName); }
		catch { return npcName; }
	}

	private static string SanitizeKeySegment(string? raw)
	{
		string clean = (raw ?? "").Trim();
		return clean.Length > 0 ? clean.Replace(':', '_') : "unnamed";
	}

	private void PatchMethod(Harmony harmony, string label, MethodBase? target, string? prefix, string? postfix, string? finalizer = null)
	{
		if (target == null)
		{
			_log.Warn($"风尚怪谈：找不到原版方法 {label}，跳过该补丁。");
			return;
		}
		try
		{
			harmony.Patch(
				target,
				prefix: prefix == null ? null : new HarmonyMethod(typeof(FashionCuriositiesService), prefix),
				postfix: postfix == null ? null : new HarmonyMethod(typeof(FashionCuriositiesService), postfix),
				finalizer: finalizer == null ? null : new HarmonyMethod(typeof(FashionCuriositiesService), finalizer));
		}
		catch (Exception ex)
		{
			_log.Warn($"风尚怪谈：挂载补丁 {label} 失败：{ex.Message}");
		}
	}
}
