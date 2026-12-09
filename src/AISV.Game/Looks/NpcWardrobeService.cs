using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Group;
using AISV.Core.Looks;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Fashion;
using AISV.Game.Group;
using AISV.Game.Npcs;
using AISV.Game.Social;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.Looks;

/// <summary>
/// 居民每日自主换装、互借衣橱 CAS 联机同步与对话穿搭上下文服务。
/// 通过 <see cref="ApplyVisualHats"/> 与 <see cref="IsVisualHatSupported"/> 与贴图叠帽层彻底解耦。
/// </summary>
public sealed class NpcWardrobeService
{
	private static readonly IReadOnlyDictionary<string, string> EmptyVisualHats =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private static readonly IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> EmptyVisualOutfits =
		new Dictionary<string, NpcFullOutfitVisualSpec>(StringComparer.OrdinalIgnoreCase);

	private const int MorningGroupChatChancePercent = 45;

	private const int MorningGroupChatFlushTime = 830;

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly SocialSystem _social;
	private readonly ResidentsService? _residents;
	private readonly FashionNetService? _fashionNet;
	private readonly NpcDirectory? _npcs;
	private readonly ILog _log;

	private readonly List<NpcDailyOutfitRecord> _localOutfits = new();
	private readonly List<NpcBorrowPairRecord> _localBorrows = new();
	private readonly HashSet<string> _returnInFlightPairs = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, string> _lastAppliedVisualHats = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _lastAppliedVisualOutfits = new(StringComparer.OrdinalIgnoreCase);

	private List<GroupLine>? _pendingGroupLines;
	private bool _hasAppliedVisualHats;
	private bool _hasAppliedVisualOutfits;
	private int _debugRefreshNonce;

	public NpcWardrobeService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		SocialSystem social,
		ResidentsService? residents,
		FashionNetService? fashionNet,
		NpcDirectory? npcs,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_residents = residents;
		_fashionNet = fashionNet;
		_npcs = npcs;
		_log = log ?? NullLog.Instance;

		if (_fashionNet != null)
		{
			_fashionNet.OnHostReturnBorrowed = HandleHostReturnBorrowed;
		}
	}

	/// <summary>视觉叠帽回调（由 ModEntry.FashionV110 接到 <c>_looks.SetDailyHats</c>）。</summary>
	public Action<IReadOnlyDictionary<string, string>>? ApplyVisualHats { get; set; }

	/// <summary>视觉全身换装回调（由 ModEntry.FashionV110 接到 <c>_looks.SetDailyOutfits</c>）。</summary>
	public Action<IReadOnlyDictionary<string, NpcFullOutfitVisualSpec>>? ApplyVisualOutfits { get; set; }

	/// <summary>白名单视觉帽饰过滤回调（由 ModEntry.FashionV110 接到 <c>NpcLooks.SupportsHatOverlay</c>）。</summary>
	public Func<string, bool>? IsVisualHatSupported { get; set; }

	/// <summary>可选：判断今日是否为星落餐吧换装舞会前夕/当晚。</summary>
	public Func<bool>? IsMasqueradeEveProvider { get; set; }

	private bool IsHostAuthority => _fashionNet?.IsHostAuthority ?? Context.IsOnHostComputer;

	public bool IsEnabled =>
		_config().ModOn && _config().EnableFashionEcosystem && _config().EnableNpcDailyOutfits;

	public IReadOnlyList<NpcDailyOutfitRecord> TodayOutfits => _localOutfits;

	public IReadOnlyList<NpcBorrowPairRecord> TodayBorrows => _localBorrows;

	// ================= 生命周期 =================

	public void OnSaveLoaded()
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		_returnInFlightPairs.Clear();
		_pendingGroupLines = null;

		if (!Context.IsWorldReady)
		{
			return;
		}
		if (!IsEnabled)
		{
			ClearLocalAndVisual();
			return;
		}

		if (IsHostAuthority)
		{
			NpcWardrobeBook? book = LoadBook();
			if (book != null && book.LastRolledTotalDay == GameState.Today.TotalDays)
			{
				HydrateLocalFromBook(book);
				PushVisualHatsFromLocal();
				SyncHostSnapshot(book, broadcast: true);
			}
			return;
		}

		FashionStateSnapshot? snap = _fashionNet?.GetEffectiveSnapshot();
		if (snap != null && (snap.DailyOutfits.Count > 0 || snap.BorrowedPairs.Count > 0))
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	/// <summary>
	/// 天亮入口：仅房主掷出当日换装与借衣对，持久化至 <c>town/npc_wardrobe.json</c> 并经 <see cref="FashionNetService"/> 同步全员；
	/// 同步写入镇上八卦，并偶发在居民群晒新造型或吐槽借衣。
	/// </summary>
	public void OnDayStarted()
	{
		// 同机分屏 P2 与房主共享同一份内存和视觉叠帽，避免清空队列或误入客机分支覆盖共享状态。
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		_returnInFlightPairs.Clear();
		_pendingGroupLines = null;

		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		if (!IsEnabled)
		{
			ClearLocalAndVisual();
			if (Context.IsMainPlayer)
			{
				ClearHostSnapshotWardrobe();
			}
			return;
		}

		if (!IsHostAuthority)
		{
			FashionStateSnapshot? snap = _fashionNet?.GetEffectiveSnapshot();
			if (snap != null)
			{
				ApplyRemoteSnapshot(snap);
			}
			return;
		}

		NpcWardrobeBook? book = LoadBook();
		if (book == null)
		{
			return;
		}

		GameDate today = GameState.Today;
		int totalDay = today.TotalDays;
		bool rolledFresh = false;

		if (book.LastRolledTotalDay != totalDay)
		{
			List<string> eligible = CollectEligibleNpcs();
			if (eligible.Count > 0)
			{
				Dictionary<string, string> moodTags = CollectMoodTags(eligible);
				bool isRaining = Game1.isRaining || Game1.isLightning;
				bool isDesertFestival = IsDesertFestivalToday(today);
				bool isMasqueradeEve = IsMasqueradeEveToday(today);
				int seed = ComputeWorldSeed();

				NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
					seed,
					totalDay,
					today.Season,
					today.Year,
					isRaining,
					isMasqueradeEve,
					isDesertFestival,
					eligible,
					moodTags,
					forceBorrowPair: false,
					displayNameResolver: DisplayName);

				EnrichRollLocalizedNames(roll);
				NpcWardrobeRules.ApplyRollToBook(book, roll, today.Year, forceIncrementYearlyCount: false);
				_store()?.MarkDirty(NpcWardrobeBook.Path);
				rolledFresh = true;

				RecordDailyGossip(book, today);
				ScheduleOrPostMorningChat(book, today, seed, forceImmediate: false);
			}
			else
			{
				book.LastRolledTotalDay = totalDay;
				book.TodayOutfits.Clear();
				book.TodayBorrows.Clear();
				_store()?.MarkDirty(NpcWardrobeBook.Path);
			}
		}

		HydrateLocalFromBook(book);
		PushVisualHatsFromLocal();
		SyncHostSnapshot(book, broadcast: true);

		if (rolledFresh)
		{
			_log.Debug($"居民每日换装：第 {today.Year} 年 {today.Season} {today.Day} 日换装 {book.TodayOutfits.Count} 位，借衣对 {book.TodayBorrows.Count} 组。");
		}
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || _pendingGroupLines == null || newTime < MorningGroupChatFlushTime)
		{
			return;
		}
		TryFlushPendingGroupLines();
	}

	public void OnDayEnding()
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		_pendingGroupLines = null;
		_returnInFlightPairs.Clear();
		InvokeVisualHats(EmptyVisualHats);
		InvokeVisualOutfits(EmptyVisualOutfits, force: true);
	}

	public void OnReturnedToTitle()
	{
		_pendingGroupLines = null;
		_returnInFlightPairs.Clear();
		_debugRefreshNonce = 0;
		ClearLocalAndVisual();
		_hasAppliedVisualHats = false;
		_hasAppliedVisualOutfits = false;
	}

	public void OnConfigChanged()
	{
		if (!Context.IsWorldReady || (IsHostAuthority && !Context.IsMainPlayer))
		{
			return;
		}
		if (!IsEnabled)
		{
			ClearLocalAndVisual();
			if (Context.IsMainPlayer)
			{
				ClearHostSnapshotWardrobe();
			}
			return;
		}
		if (Context.IsMainPlayer)
		{
			NpcWardrobeBook? book = LoadBook();
			if (book != null && book.LastRolledTotalDay == GameState.Today.TotalDays)
			{
				HydrateLocalFromBook(book);
				PushVisualHatsFromLocal();
				SyncHostSnapshot(book, broadcast: true);
			}
		}
		else if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap)
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	// ================= 联机快照同步 =================

	/// <summary>客机收到房主轻量快照后更新本地只读视图并刷新视觉叠帽，使全服看到一致的 NPC 帽饰。</summary>
	public void ApplyRemoteSnapshot(FashionStateSnapshot snapshot)
	{
		if (snapshot == null || IsHostAuthority)
		{
			return;
		}
		if (!IsEnabled)
		{
			ClearLocalAndVisual();
			return;
		}

		bool worldReady = Context.IsWorldReady;
		GameDate today = worldReady ? GameState.Today : new GameDate(1, "spring", 1);
		Dictionary<string, string> previousHats = _hasAppliedVisualHats
			? new Dictionary<string, string>(_lastAppliedVisualHats, StringComparer.OrdinalIgnoreCase)
			: NpcWardrobeRules.ToVisualHatMap(_localOutfits, IsVisualHatSupported);

		_localOutfits.Clear();
		if (snapshot.DailyOutfits != null)
		{
			foreach (NpcDailyOutfitDto dto in snapshot.DailyOutfits)
			{
				if (dto == null || string.IsNullOrWhiteSpace(dto.NpcName))
				{
					continue;
				}
				if (worldReady && dto.TotalDay != today.TotalDays)
				{
					continue;
				}
				NpcDailyOutfitRecord rec = NpcWardrobeRules.FromDto(dto, today.Year, today.Season);
				EnrichRecordLocalizedNames(rec);
				_localOutfits.Add(rec);
			}
		}

		_localBorrows.Clear();
		if (snapshot.BorrowedPairs != null)
		{
			foreach (NpcBorrowPairDto dto in snapshot.BorrowedPairs)
			{
				if (dto == null || string.IsNullOrWhiteSpace(dto.PairId))
				{
					continue;
				}
				if (worldReady && TryParseBorrowPairDay(dto.PairId, out int pairDay) && pairDay != today.TotalDays)
				{
					continue;
				}
				NpcBorrowPairRecord rec = NpcWardrobeRules.FromDto(dto, today.TotalDays);
				rec.ItemLabel = ResolveLocalizedHatName(rec.HatId, rec.ItemLabel);
				_localBorrows.Add(rec);
			}
		}

		Dictionary<string, string> nextHats = NpcWardrobeRules.ToVisualHatMap(_localOutfits, IsVisualHatSupported);
		if (!AreHatMapsEqual(previousHats, nextHats))
		{
			InvokeVisualHats(nextHats);
		}
		Dictionary<string, NpcFullOutfitVisualSpec> nextOutfits =
			NpcWardrobeRules.ToVisualOutfitMap(_localOutfits, NpcOutfitCatalog.SupportsFullBodyOutfit);
		InvokeVisualOutfits(nextOutfits);
	}

	public IReadOnlyList<NpcDailyOutfitDto> ExportOutfitDtos() =>
		_localOutfits.Select(NpcWardrobeRules.ToDto).ToList();

	public IReadOnlyList<NpcBorrowPairDto> ExportBorrowDtos() =>
		_localBorrows.Select(NpcWardrobeRules.ToDto).ToList();

	// ================= 互借衣橱 CAS 归还交互 =================

	public bool HasPendingReturnFor(string? targetNpc) =>
		GetActiveBorrowFor(targetNpc) != null;

	public NpcDailyOutfitRecord? GetTodayOutfit(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		string clean = npcName.Trim();
		return _localOutfits.FirstOrDefault(o => string.Equals(o.NpcName, clean, StringComparison.OrdinalIgnoreCase));
	}

	public NpcBorrowPairRecord? GetActiveBorrowFor(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		string clean = npcName.Trim();
		IReadOnlyList<NpcBorrowPairRecord> borrows = ResolveEffectiveBorrows();
		return borrows.FirstOrDefault(b =>
				!b.Returned && string.Equals(b.BorrowerNpc, clean, StringComparison.OrdinalIgnoreCase))
			?? borrows.FirstOrDefault(b =>
				!b.Returned && string.Equals(b.OwnerNpc, clean, StringComparison.OrdinalIgnoreCase));
	}

	public (string NpcName, int Count) GetTopFashionVillager(int year)
	{
		NpcWardrobeBook? book = LoadBook();
		return NpcWardrobeRules.GetTopFashionVillager(book, year);
	}

	/// <summary>
	/// 玩家右键/命令替借衣 NPC 归还配饰：
	/// 房主/同机分屏 P2 直调 CAS，远端已连接客机走 <see cref="FashionNetService.RequestReturnBorrowed"/> RPC；
	/// 仅 CAS 唯一胜出者获得双边 +25 好感，并触发居民群致谢、八卦记录与借衣标记清理。
	/// </summary>
	public bool TryInteractReturnBorrowed(string targetNpc) =>
		TryInteractReturnBorrowed(targetNpc, onCompleted: null);

	public bool TryInteractReturnBorrowed(string targetNpc, Action<BorrowReturnReply>? onCompleted)
	{
		if (!Context.IsWorldReady || Game1.player == null || !IsEnabled || string.IsNullOrWhiteSpace(targetNpc))
		{
			return false;
		}

		NpcBorrowPairRecord? activeBorrow = GetActiveBorrowFor(targetNpc);
		if (activeBorrow == null)
		{
			return false;
		}

		if (!_returnInFlightPairs.Add(activeBorrow.PairId))
		{
			return true;
		}

		Farmer player = Game1.player;
		long farmerId = player.UniqueMultiplayerID;
		string farmerName = ResolveFarmerName(player);
		string pairId = activeBorrow.PairId;
		string itemLabel = ResolveLocalizedHatName(activeBorrow.HatId, activeBorrow.ItemLabel);

		BorrowReturnRequest request = new(
			FarmerId: farmerId,
			FarmerName: farmerName,
			PairId: pairId,
			ExpectedVersion: activeBorrow.Version,
			ActionId: $"wardrobe_return:{pairId}:v{activeBorrow.Version}:f{farmerId}");

		void HandleReply(BorrowReturnReply reply)
		{
			_returnInFlightPairs.Remove(pairId);
			ApplyReturnReplyFeedback(reply, targetNpc, itemLabel);
			onCompleted?.Invoke(reply);
		}

		if (_fashionNet != null)
		{
			bool dispatched = _fashionNet.RequestReturnBorrowed(request, HandleReply);
			if (!dispatched)
			{
				_returnInFlightPairs.Remove(pairId);
			}
			return true;
		}

		if (!Context.IsMainPlayer)
		{
			_returnInFlightPairs.Remove(pairId);
			return false;
		}

		BorrowReturnReply localReply = HandleHostReturnBorrowed(farmerId, request);
		HandleReply(localReply);
		return true;
	}

	/// <summary>房主权威 CAS 仲裁互借还衣请求（供主机直调及 <see cref="FashionNetService.OnHostReturnBorrowed"/> 回调）。</summary>
	public BorrowReturnReply HandleHostReturnBorrowed(long fromFarmerId, BorrowReturnRequest request)
	{
		if (request == null || !Context.IsWorldReady)
		{
			return new BorrowReturnReply(false, 0, false, NpcWardrobeRules.FormatReturnFailMessage(NpcWardrobeRules.FailNotFound));
		}

		NpcWardrobeBook? book = LoadBook();
		if (book == null)
		{
			return new BorrowReturnReply(false, request.ExpectedVersion, false, NpcWardrobeRules.FormatReturnFailMessage(NpcWardrobeRules.FailNotFound));
		}

		long farmerId = request.FarmerId != 0 ? request.FarmerId : fromFarmerId;
		string farmerName = !string.IsNullOrWhiteSpace(request.FarmerName)
			? request.FarmerName.Trim()
			: ResolveFarmerName(Game1.GetPlayer(farmerId) ?? Game1.player);

		GameDate today = GameState.Today;
		bool ok = NpcWardrobeRules.TryReturnBorrowed(
			book,
			request.PairId,
			request.ExpectedVersion,
			farmerId,
			farmerName,
			today.TotalDays,
			out NpcBorrowPairRecord? updated,
			out string failReason);

		if (!ok || updated == null)
		{
			bool alreadyReturned = string.Equals(failReason, NpcWardrobeRules.FailAlreadyReturned, StringComparison.Ordinal);
			long currentVersion = updated?.Version ?? request.ExpectedVersion;
			return new BorrowReturnReply(
				Ok: false,
				NewVersion: currentVersion,
				AlreadyReturned: alreadyReturned,
				Message: NpcWardrobeRules.FormatReturnFailMessage(failReason),
				OwnerNpc: updated?.OwnerNpc ?? "",
				BorrowerNpc: updated?.BorrowerNpc ?? "",
				FriendshipBonus: 0);
		}

		_store()?.MarkDirty(NpcWardrobeBook.Path);
		HydrateLocalFromBook(book);
		PushVisualHatsFromLocal();
		SyncHostSnapshot(book, broadcast: true);

		string itemLabel = ResolveLocalizedHatName(updated.HatId, updated.ItemLabel);
		string ownerDisplay = DisplayName(updated.OwnerNpc);
		string borrowerDisplay = DisplayName(updated.BorrowerNpc);

		RecordBorrowReturnedGossip(updated, farmerName, itemLabel, today);
		PostBorrowReturnThanks(updated, farmerName, itemLabel);

		string successMsg = Tr.Get("fashion.wardrobe.return.success", "已顺路帮{{borrower}}把「{{item}}」还给了{{owner}}，两位的好感各 +{{points}}！",
			("borrower", borrowerDisplay),
			("item", itemLabel),
			("owner", ownerDisplay),
			("points", NpcWardrobeRules.BorrowReturnFriendshipBonus));

		_log.Info($"互借还衣 CAS 成交：pair={updated.PairId} v{updated.Version}，农夫={farmerName}({farmerId})，{updated.BorrowerNpc}→{updated.OwnerNpc}（{updated.HatId}）。");

		return new BorrowReturnReply(
			Ok: true,
			NewVersion: updated.Version,
			AlreadyReturned: false,
			Message: successMsg,
			OwnerNpc: updated.OwnerNpc,
			BorrowerNpc: updated.BorrowerNpc,
			FriendshipBonus: NpcWardrobeRules.BorrowReturnFriendshipBonus);
	}

	// ================= 对话穿搭上下文 =================

	/// <summary>为 <see cref="MaterialFactory"/> 提供某位 NPC 今日自主换装与互借衣橱上下文。</summary>
	public string BuildNpcOutfitContext(string npcName)
	{
		if (!IsEnabled || string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		string clean = npcName.Trim();

		NpcDailyOutfitRecord? outfit = GetTodayOutfit(clean);
		if (outfit != null)
		{
			string hatName = ResolveLocalizedHatName(outfit.HatId, outfit.HatDisplayName);
			string shirtName = ResolveLocalizedClothingName(outfit.ShirtId, outfit.ShirtDisplayName, isShirt: true);
			string pantsName = ResolveLocalizedClothingName(outfit.PantsId, outfit.PantsDisplayName, isShirt: false);
			bool hasFull = !string.IsNullOrWhiteSpace(shirtName) && !string.IsNullOrWhiteSpace(pantsName);
			string fullSummary = hasFull ? NpcOutfitCatalog.FormatOutfitSummary(shirtName, pantsName, hatName) : "";

			if (!string.IsNullOrWhiteSpace(outfit.BorrowedFrom))
			{
				string ownerDisplay = DisplayName(outfit.BorrowedFrom);
				if (hasFull)
				{
					return $"【你今日的穿搭】你今天特意换上了{fullSummary}，其中头顶的「{hatName}」是向{ownerDisplay}借的（{outfit.Reason}）；聊到打扮时可以自然提一句，或者顺口说待会儿得找机会还给{ownerDisplay}。";
				}
				return $"【你今日的穿搭】你今天向{ownerDisplay}借了一顶「{hatName}」戴着（{outfit.Reason}）；聊到打扮时可以自然提一句，或者顺口说待会儿得找机会还给{ownerDisplay}。";
			}
			if (hasFull)
			{
				return $"【你今日的穿搭】你今天特意换上了一身新行头：{fullSummary}（{outfit.Reason}）；如果农夫聊起你的打扮或心情，可以顺口提一句今天的新造型。";
			}
			return $"【你今日的穿搭】你今天特意换上了一顶「{hatName}」（{outfit.Reason}）；如果农夫聊起你的打扮或心情，可以顺口提一句今天的新造型。";
		}

		IReadOnlyList<NpcBorrowPairRecord> borrows = ResolveEffectiveBorrows();
		NpcBorrowPairRecord? ownerLoan = borrows.FirstOrDefault(b =>
			string.Equals(b.OwnerNpc, clean, StringComparison.OrdinalIgnoreCase));
		if (ownerLoan != null)
		{
			string itemLabel = ResolveLocalizedHatName(ownerLoan.HatId, ownerLoan.ItemLabel);
			string borrowerDisplay = DisplayName(ownerLoan.BorrowerNpc);
			if (!ownerLoan.Returned)
			{
				return $"【今日衣橱小插曲】你今天把自己的「{itemLabel}」借给了{borrowerDisplay}戴；聊到对方或打扮时可以自然提一句。";
			}
			string helper = string.IsNullOrWhiteSpace(ownerLoan.ReturnedByFarmerName)
				? Tr.Get("fashion.wardrobe.return.defaultFarmer", "农夫")
				: ownerLoan.ReturnedByFarmerName;
			return $"【今日衣橱小插曲】今天{helper}热心帮你把借给{borrowerDisplay}的「{itemLabel}」顺路送回来了，你心里很暖。";
		}

		NpcBorrowPairRecord? borrowerReturned = borrows.FirstOrDefault(b =>
			b.Returned && string.Equals(b.BorrowerNpc, clean, StringComparison.OrdinalIgnoreCase));
		if (borrowerReturned != null)
		{
			string itemLabel = ResolveLocalizedHatName(borrowerReturned.HatId, borrowerReturned.ItemLabel);
			string ownerDisplay = DisplayName(borrowerReturned.OwnerNpc);
			string helper = string.IsNullOrWhiteSpace(borrowerReturned.ReturnedByFarmerName)
				? Tr.Get("fashion.wardrobe.return.defaultFarmer", "农夫")
				: borrowerReturned.ReturnedByFarmerName;
			return $"【今日衣橱小插曲】今天{helper}帮你把向{ownerDisplay}借的「{itemLabel}」顺路还回去了，省了你跑一趟。";
		}

		return "";
	}

	// ================= 实机调试刷新入口 =================

	/// <summary>供 <c>aisv_v110_npc_outfits</c> 立即强制刷新当日换装与至少 1 组借衣对，方便实机验收。</summary>
	public string TriggerDebugRefresh()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return Tr.Get("fashion.wardrobe.debug.noSave", "请先进入存档后再刷新居民每日换装。");
		}
		if (!IsEnabled)
		{
			return Tr.Get("fashion.wardrobe.debug.disabled", "居民每日自主换装功能当前未开启。");
		}
		if (!Context.IsMainPlayer)
		{
			return Tr.Get("fashion.wardrobe.debug.hostOnly", "仅房主可刷新全镇居民每日换装。");
		}

		NpcWardrobeBook? book = LoadBook();
		if (book == null)
		{
			return Tr.Get("fashion.wardrobe.debug.noSave", "请先进入存档后再刷新居民每日换装。");
		}

		List<string> eligible = CollectEligibleNpcs();
		if (eligible.Count == 0)
		{
			return Tr.Get("fashion.wardrobe.debug.noEligible", "当前世界里没有可参与每日换装的候选村民。");
		}

		GameDate today = GameState.Today;
		int seed = unchecked(ComputeWorldSeed() + (++_debugRefreshNonce) * 7919);
		Dictionary<string, string> moodTags = CollectMoodTags(eligible);

		NpcWardrobeRollResult roll = NpcWardrobeRules.RollDailyWardrobe(
			seed,
			today.TotalDays,
			today.Season,
			today.Year,
			isRaining: Game1.isRaining || Game1.isLightning,
			isMasqueradeEve: IsMasqueradeEveToday(today),
			isDesertFestival: IsDesertFestivalToday(today),
			eligibleNpcs: eligible,
			npcMoodTags: moodTags,
			forceBorrowPair: true,
			displayNameResolver: DisplayName);

		EnrichRollLocalizedNames(roll);
		NpcWardrobeRules.ApplyRollToBook(book, roll, today.Year, forceIncrementYearlyCount: false);
		_store()?.MarkDirty(NpcWardrobeBook.Path);

		HydrateLocalFromBook(book);
		PushVisualHatsFromLocal();
		SyncHostSnapshot(book, broadcast: true);
		RecordDailyGossip(book, today);
		ScheduleOrPostMorningChat(book, today, seed, forceImmediate: true);

		string summary = string.Join("、", book.TodayOutfits.Select(o =>
		{
			string desc = HasFullClothes(o)
				? $"{o.ShirtId}+{o.PantsId}+{o.HatId}:{FormatRecordOutfitSummary(o)}"
				: $"{o.HatId}:{ResolveLocalizedHatName(o.HatId, o.HatDisplayName)}";
			return string.IsNullOrWhiteSpace(o.BorrowedFrom)
				? $"{DisplayName(o.NpcName)}({desc})"
				: $"{DisplayName(o.NpcName)}({desc}←{DisplayName(o.BorrowedFrom)})";
		}));

		string message = Tr.Get("fashion.wardrobe.debug.done", "已刷新今日居民换装（{{count}} 位，借衣对 {{borrows}} 组）：{{summary}}",
			("count", book.TodayOutfits.Count),
			("borrows", book.TodayBorrows.Count),
			("summary", summary));

		Notices.QueueSilent(message, Tr.Get("fashion.wardrobe.noticeTitle", "居民穿搭"));
		return message;
	}

	// ================= 内部辅助 =================

	private void ApplyReturnReplyFeedback(BorrowReturnReply reply, string targetNpc, string itemLabel)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		string title = Tr.Get("fashion.wardrobe.noticeTitle", "居民穿搭");

		if (!reply.Ok)
		{
			if (!string.IsNullOrWhiteSpace(reply.Message))
			{
				Notices.QueueSilent(reply.Message, title);
			}
			return;
		}

		// 仅 CAS 唯一胜出且非重复回执时发放双边好感，彻底防并发双领。
		if (!reply.AlreadyReturned && reply.FriendshipBonus > 0)
		{
			Farmer player = Game1.player;
			if (!string.IsNullOrWhiteSpace(reply.BorrowerNpc))
			{
				Relationships.ChangeFriendship(player, reply.BorrowerNpc, reply.FriendshipBonus);
			}
			if (!string.IsNullOrWhiteSpace(reply.OwnerNpc)
				&& !string.Equals(reply.OwnerNpc, reply.BorrowerNpc, StringComparison.OrdinalIgnoreCase))
			{
				Relationships.ChangeFriendship(player, reply.OwnerNpc, reply.FriendshipBonus);
			}

			try
			{
				Game1.playSound("reward");
			}
			catch
			{
			}

			NPC? npc = GameState.FindNpc(targetNpc);
			if (npc != null)
			{
				npc.doEmote(20);
				bool isOwner = string.Equals(npc.Name, reply.OwnerNpc, StringComparison.OrdinalIgnoreCase);
				string bubble = isOwner
					? Tr.Get("fashion.wardrobe.return.bubbleOwner", "呀，是我的{{item}}！多谢你特意替{{borrower}}送回来！",
						("item", itemLabel),
						("borrower", DisplayName(reply.BorrowerNpc)))
					: Tr.Get("fashion.wardrobe.return.bubbleBorrower", "太谢谢你顺路帮我把{{item}}还给{{owner}}啦！",
						("item", itemLabel),
						("owner", DisplayName(reply.OwnerNpc)));
				NpcSpeech.Say(npc, bubble, 4200);
			}
		}

		if (!string.IsNullOrWhiteSpace(reply.Message))
		{
			Notices.QueueStrong(reply.Message, title);
		}
	}

	private void RecordDailyGossip(NpcWardrobeBook book, GameDate today)
	{
		if (book.TodayOutfits.Count == 0)
		{
			return;
		}
		try
		{
			NpcBorrowPairRecord? borrow = book.TodayBorrows.FirstOrDefault();
			if (borrow != null)
			{
				NpcDailyOutfitRecord? borrowerOutfit = book.TodayOutfits.FirstOrDefault(o =>
					string.Equals(o.NpcName, borrow.BorrowerNpc, StringComparison.OrdinalIgnoreCase));
				string borrowItem = ResolveLocalizedHatName(borrow.HatId, borrow.ItemLabel);
				string text = HasFullClothes(borrowerOutfit)
					? Tr.Get("fashion.wardrobe.gossip.borrowFull", "{{borrower}}今天穿了{{clothes}}，还跟{{owner}}借了「{{item}}」来搭，路过的乡邻都在夸这身搭配有意思。",
						("borrower", DisplayName(borrow.BorrowerNpc)),
						("clothes", FormatRecordClothesOnly(borrowerOutfit!)),
						("owner", DisplayName(borrow.OwnerNpc)),
						("item", borrowItem))
					: Tr.Get("fashion.wardrobe.gossip.borrow", "{{borrower}}今天跟{{owner}}借了「{{item}}」戴出门，路过的乡邻都在夸这身搭配有意思。",
						("borrower", DisplayName(borrow.BorrowerNpc)),
						("owner", DisplayName(borrow.OwnerNpc)),
						("item", borrowItem));
				_social.Gossip.AddVillageMoment(
					today.Day,
					today.Season,
					today.Year,
					text,
					text,
					new[] { borrow.BorrowerNpc, borrow.OwnerNpc },
					originType: "npc_wardrobe_borrow",
					originId: borrow.PairId);
				return;
			}

			List<NpcDailyOutfitRecord> featured = book.TodayOutfits.Take(2).ToList();
			string summary = string.Join("、", featured.Select(o => HasFullClothes(o)
				? Tr.Get("fashion.wardrobe.gossip.dailyEntryFull", "{{npc}}换上了{{outfit}}",
					("npc", DisplayName(o.NpcName)),
					("outfit", FormatRecordOutfitSummary(o)))
				: $"{DisplayName(o.NpcName)}戴上了「{ResolveLocalizedHatName(o.HatId, o.HatDisplayName)}」"));
			string dailyText = Tr.Get("fashion.wardrobe.gossip.daily", "镇上今天刮起了一阵穿搭风，{{summary}}，街上看着热闹了不少。",
				("summary", summary));
			_social.Gossip.AddVillageMoment(
				today.Day,
				today.Season,
				today.Year,
				dailyText,
				dailyText,
				featured.Select(o => o.NpcName).ToList(),
				originType: "npc_wardrobe",
				originId: $"wardrobe_{today.TotalDays}");
		}
		catch (Exception ex)
		{
			_log.Debug($"居民穿搭写八卦失败：{ex.Message}");
		}
	}

	private void RecordBorrowReturnedGossip(NpcBorrowPairRecord pair, string farmerName, string itemLabel, GameDate today)
	{
		try
		{
			string text = Tr.Get("fashion.wardrobe.gossip.returned", "{{farmer}}今天顺路帮{{borrower}}把借来的「{{item}}」还给了{{owner}}，两人都夸{{farmer}}细心热心。",
				("farmer", farmerName),
				("borrower", DisplayName(pair.BorrowerNpc)),
				("item", itemLabel),
				("owner", DisplayName(pair.OwnerNpc)));
			_social.Gossip.AddVillageMoment(
				today.Day,
				today.Season,
				today.Year,
				text,
				text,
				new[] { pair.BorrowerNpc, pair.OwnerNpc },
				originType: "npc_wardrobe_return",
				originId: pair.PairId);
		}
		catch (Exception ex)
		{
			_log.Debug($"互借还衣写八卦失败：{ex.Message}");
		}
	}

	private void ScheduleOrPostMorningChat(NpcWardrobeBook book, GameDate today, int seed, bool forceImmediate)
	{
		if (_residents == null || book.TodayOutfits.Count == 0)
		{
			return;
		}

		NpcBorrowPairRecord? borrow = book.TodayBorrows.FirstOrDefault();
		if (!forceImmediate && borrow == null)
		{
			uint roll = (uint)(unchecked(seed * 397 ^ today.TotalDays * 31)) % 100u;
			if (roll >= MorningGroupChatChancePercent)
			{
				return;
			}
		}

		List<GroupLine> lines = BuildMorningGroupLines(book, borrow);
		if (lines.Count == 0)
		{
			return;
		}

		_pendingGroupLines = lines;
		if (forceImmediate || Game1.timeOfDay >= MorningGroupChatFlushTime)
		{
			TryFlushPendingGroupLines();
		}
	}

	private List<GroupLine> BuildMorningGroupLines(NpcWardrobeBook book, NpcBorrowPairRecord? borrow)
	{
		List<GroupLine> lines = new();
		if (_residents == null)
		{
			return lines;
		}
		IReadOnlyList<NPC> members = _residents.Members();
		if (members.Count == 0)
		{
			return lines;
		}
		HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

		if (borrow != null && memberSet.Contains(borrow.BorrowerNpc))
		{
			NpcDailyOutfitRecord? borrowerOutfit = book.TodayOutfits.FirstOrDefault(o =>
				string.Equals(o.NpcName, borrow.BorrowerNpc, StringComparison.OrdinalIgnoreCase));
			string borrowItem = ResolveLocalizedHatName(borrow.HatId, borrow.ItemLabel);
			string borrowLine1 = HasFullClothes(borrowerOutfit)
				? Tr.Get("fashion.wardrobe.group.borrowFull1", "坦白一下，我今天搭了{{clothes}}，头上这顶「{{item}}」其实是找{{owner}}借来救急的，居然还挺合拍！",
					("clothes", FormatRecordClothesOnly(borrowerOutfit!)),
					("item", borrowItem),
					("owner", DisplayName(borrow.OwnerNpc)))
				: Tr.Get("fashion.wardrobe.group.borrow1", "坦白一下，我今天头上这顶「{{item}}」其实是找{{owner}}借来救急的，居然还挺合拍！",
					("item", borrowItem),
					("owner", DisplayName(borrow.OwnerNpc)));
			lines.Add(new GroupLine(borrow.BorrowerNpc, borrowLine1, "happy"));

			if (memberSet.Contains(borrow.OwnerNpc))
			{
				lines.Add(new GroupLine(
					borrow.OwnerNpc,
					Tr.Get("fashion.wardrobe.group.borrow2", "戴着好看就多戴会儿吧{{borrower}}，不过晚上可别忘了还我呀！",
						("borrower", DisplayName(borrow.BorrowerNpc))),
					"happy"));
			}
			return lines;
		}

		NpcDailyOutfitRecord? lead = book.TodayOutfits.FirstOrDefault(o => memberSet.Contains(o.NpcName));
		if (lead == null)
		{
			return lines;
		}

		string leadLine = HasFullClothes(lead)
			? Tr.Get("fashion.wardrobe.group.showoffFull1", "今天翻衣橱换上了{{outfit}}，大家觉得和我平时风格搭吗？",
				("outfit", FormatRecordOutfitSummary(lead)))
			: Tr.Get("fashion.wardrobe.group.showoff1", "今天翻衣橱换上了「{{item}}」，大家觉得和我平时风格搭吗？",
				("item", ResolveLocalizedHatName(lead.HatId, lead.HatDisplayName)));
		lines.Add(new GroupLine(lead.NpcName, leadLine, "happy"));

		NpcDailyOutfitRecord? second = book.TodayOutfits.FirstOrDefault(o =>
			!string.Equals(o.NpcName, lead.NpcName, StringComparison.OrdinalIgnoreCase)
			&& memberSet.Contains(o.NpcName));
		if (second != null)
		{
			string secondLine = (HasFullClothes(lead) || HasFullClothes(second))
				? Tr.Get("fashion.wardrobe.group.showoffFull2", "{{lead}}这身{{outfit}}挺提气的！我也跟着换上了{{secondOutfit}}出门透透气。",
					("lead", DisplayName(lead.NpcName)),
					("outfit", FormatRecordOutfitSummary(lead)),
					("secondOutfit", FormatRecordOutfitSummary(second)))
				: Tr.Get("fashion.wardrobe.group.showoff2", "{{lead}}这顶「{{item}}」挺提气的！我也跟着换了顶「{{secondItem}}」出门透透气。",
					("lead", DisplayName(lead.NpcName)),
					("item", ResolveLocalizedHatName(lead.HatId, lead.HatDisplayName)),
					("secondItem", ResolveLocalizedHatName(second.HatId, second.HatDisplayName)));
			lines.Add(new GroupLine(second.NpcName, secondLine, "happy"));
		}

		return lines;
	}

	private void PostBorrowReturnThanks(NpcBorrowPairRecord pair, string farmerName, string itemLabel)
	{
		if (_residents == null)
		{
			return;
		}
		try
		{
			IReadOnlyList<NPC> members = _residents.Members();
			if (members.Count == 0)
			{
				return;
			}
			HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
			List<GroupLine> lines = new();

			if (memberSet.Contains(pair.OwnerNpc))
			{
				lines.Add(new GroupLine(
					pair.OwnerNpc,
					Tr.Get("fashion.wardrobe.group.returnThanks1", "刚收到{{farmer}}顺路帮我送回来的「{{item}}」，省得{{borrower}}再跑一趟，真贴心！",
						("farmer", farmerName),
						("item", itemLabel),
						("borrower", DisplayName(pair.BorrowerNpc))),
					"happy"));
			}
			if (memberSet.Contains(pair.BorrowerNpc))
			{
				lines.Add(new GroupLine(
					pair.BorrowerNpc,
					Tr.Get("fashion.wardrobe.group.returnThanks2", "哈哈多亏了{{farmer}}搭把手！下次换我挑顶好看的借给{{owner}}戴。",
						("farmer", farmerName),
						("owner", DisplayName(pair.OwnerNpc))),
					"happy"));
			}
			if (lines.Count > 0 && !_residents.PostScripted(lines))
			{
				_pendingGroupLines = lines;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"互借还衣发居民群致谢失败：{ex.Message}");
		}
	}

	private void TryFlushPendingGroupLines()
	{
		if (_pendingGroupLines == null || _pendingGroupLines.Count == 0 || _residents == null || _residents.IsBusy)
		{
			return;
		}
		try
		{
			if (_residents.PostScripted(_pendingGroupLines))
			{
				_pendingGroupLines = null;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"居民穿搭群聊投放失败：{ex.Message}");
			_pendingGroupLines = null;
		}
	}

	private List<string> CollectEligibleNpcs()
	{
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		List<string> list = new();
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc == null || !npc.IsVillager || string.IsNullOrWhiteSpace(npc.Name))
			{
				continue;
			}
			string name = npc.Name.Trim();
			if (!seen.Add(name))
			{
				continue;
			}
			if (ChildSafety.IsChild(name, npc.Age) || NpcBusy.IsStandIn(npc))
			{
				continue;
			}
			if (_npcs != null && !_npcs.IsEnabled(npc))
			{
				continue;
			}
			bool hatSupported = IsVisualHatSupported != null
				? IsVisualHatSupported(name)
				: NpcWardrobeRules.IsDefaultHatEligibleNpc(name);
			if (!hatSupported)
			{
				continue;
			}
			list.Add(name);
		}
		return list;
	}

	private Dictionary<string, string> CollectMoodTags(IEnumerable<string> npcs)
	{
		Dictionary<string, string> tags = new(StringComparer.OrdinalIgnoreCase);
		foreach (string name in npcs)
		{
			string? temper = _social.Moods.Get(name)?.Temper;
			if (!string.IsNullOrWhiteSpace(temper))
			{
				tags[name] = temper!;
			}
		}
		return tags;
	}

	private bool IsMasqueradeEveToday(GameDate today)
	{
		if (IsMasqueradeEveProvider != null)
		{
			try
			{
				return IsMasqueradeEveProvider();
			}
			catch
			{
			}
		}
		// 每两周周五晚（12 日 / 26 日）及前夕（11 日 / 25 日）
		return _config().EnableMasqueradeBall && (today.Day is 11 or 12 or 25 or 26);
	}

	private static bool IsDesertFestivalToday(GameDate today) =>
		(string.Equals(today.Season, "spring", StringComparison.OrdinalIgnoreCase) && today.Day is >= 15 and <= 17)
		|| Game1.getLocationFromName("DesertFestival") != null;

	private static int ComputeWorldSeed()
	{
		ulong id = Game1.uniqueIDForThisGame;
		return unchecked((int)(id ^ (id >> 32)));
	}

	private NpcWardrobeBook? LoadBook() =>
		_store()?.Get(NpcWardrobeBook.Path, NpcWardrobeBook.Doc);

	private IReadOnlyList<NpcBorrowPairRecord> ResolveEffectiveBorrows()
	{
		if (IsHostAuthority)
		{
			NpcWardrobeBook? book = LoadBook();
			if (book != null && book.LastRolledTotalDay == GameState.Today.TotalDays)
			{
				return book.TodayBorrows;
			}
		}
		return _localBorrows;
	}

	private void HydrateLocalFromBook(NpcWardrobeBook book)
	{
		_localOutfits.Clear();
		if (book.TodayOutfits != null)
		{
			foreach (NpcDailyOutfitRecord rec in book.TodayOutfits)
			{
				if (rec != null && !string.IsNullOrWhiteSpace(rec.NpcName))
				{
					EnrichRecordLocalizedNames(rec);
					_localOutfits.Add(rec);
				}
			}
		}

		_localBorrows.Clear();
		if (book.TodayBorrows != null)
		{
			foreach (NpcBorrowPairRecord rec in book.TodayBorrows)
			{
				if (rec != null && !string.IsNullOrWhiteSpace(rec.PairId))
				{
					_localBorrows.Add(rec);
				}
			}
		}
	}

	private void EnrichRollLocalizedNames(NpcWardrobeRollResult roll)
	{
		foreach (NpcDailyOutfitRecord o in roll.Outfits)
		{
			EnrichRecordLocalizedNames(o);
		}
		foreach (NpcBorrowPairRecord b in roll.Borrows)
		{
			b.ItemLabel = ResolveLocalizedHatName(b.HatId, b.ItemLabel);
		}
	}

	private static void EnrichRecordLocalizedNames(NpcDailyOutfitRecord rec)
	{
		rec.HatDisplayName = ResolveLocalizedHatName(rec.HatId, rec.HatDisplayName);
		if (!string.IsNullOrWhiteSpace(rec.ShirtId))
		{
			rec.ShirtDisplayName = ResolveLocalizedClothingName(rec.ShirtId, rec.ShirtDisplayName, isShirt: true);
		}
		if (!string.IsNullOrWhiteSpace(rec.PantsId))
		{
			rec.PantsDisplayName = ResolveLocalizedClothingName(rec.PantsId, rec.PantsDisplayName, isShirt: false);
		}
	}

	private void SyncHostSnapshot(NpcWardrobeBook book, bool broadcast)
	{
		if (_fashionNet == null || !_fashionNet.IsHostAuthority)
		{
			return;
		}
		List<NpcDailyOutfitDto> outfits = (book.TodayOutfits ?? new List<NpcDailyOutfitRecord>())
			.Select(NpcWardrobeRules.ToDto)
			.ToList();
		List<NpcBorrowPairDto> borrows = (book.TodayBorrows ?? new List<NpcBorrowPairRecord>())
			.Select(NpcWardrobeRules.ToDto)
			.ToList();

		_fashionNet.UpdateHostSnapshot(snap =>
		{
			snap.DailyOutfits = outfits;
			snap.BorrowedPairs = borrows;
		}, broadcast: broadcast);
	}

	private void ClearHostSnapshotWardrobe()
	{
		if (_fashionNet == null || !_fashionNet.IsHostAuthority)
		{
			return;
		}
		_fashionNet.UpdateHostSnapshot(snap =>
		{
			snap.DailyOutfits = new List<NpcDailyOutfitDto>();
			snap.BorrowedPairs = new List<NpcBorrowPairDto>();
		}, broadcast: true);
	}

	private void ClearLocalAndVisual()
	{
		_localOutfits.Clear();
		_localBorrows.Clear();
		InvokeVisualHats(EmptyVisualHats);
		InvokeVisualOutfits(EmptyVisualOutfits, force: true);
	}

	private void PushVisualHatsFromLocal()
	{
		Dictionary<string, string> hats = NpcWardrobeRules.ToVisualHatMap(_localOutfits, IsVisualHatSupported);
		InvokeVisualHats(hats);
		Dictionary<string, NpcFullOutfitVisualSpec> outfits =
			NpcWardrobeRules.ToVisualOutfitMap(_localOutfits, NpcOutfitCatalog.SupportsFullBodyOutfit);
		InvokeVisualOutfits(outfits);
	}

	private void InvokeVisualOutfits(IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> outfits, bool force = false)
	{
		if (!force && _hasAppliedVisualOutfits && AreOutfitMapsEqual(_lastAppliedVisualOutfits, outfits))
		{
			return;
		}
		_lastAppliedVisualOutfits.Clear();
		foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in outfits)
		{
			_lastAppliedVisualOutfits[kv.Key] = kv.Value;
		}
		_hasAppliedVisualOutfits = true;
		if (ApplyVisualOutfits == null)
		{
			return;
		}
		try
		{
			ApplyVisualOutfits(outfits);
		}
		catch (Exception ex)
		{
			_log.Warn($"应用居民每日全身换装失败：{ex.Message}");
		}
	}

	private static bool AreOutfitMapsEqual(
		IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> a,
		IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> b)
	{
		if (a.Count != b.Count)
		{
			return false;
		}
		foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in a)
		{
			if (!b.TryGetValue(kv.Key, out NpcFullOutfitVisualSpec? other)
				|| !EqualityComparer<NpcFullOutfitVisualSpec>.Default.Equals(kv.Value, other))
			{
				return false;
			}
		}
		return true;
	}

	private void InvokeVisualHats(IReadOnlyDictionary<string, string> hats)
	{
		_lastAppliedVisualHats.Clear();
		foreach (KeyValuePair<string, string> kv in hats)
		{
			_lastAppliedVisualHats[kv.Key] = kv.Value;
		}
		_hasAppliedVisualHats = true;
		if (ApplyVisualHats == null)
		{
			return;
		}
		try
		{
			ApplyVisualHats(hats);
		}
		catch (Exception ex)
		{
			_log.Warn($"应用居民每日帽饰视觉叠加失败：{ex.Message}");
		}
	}

	private static bool AreHatMapsEqual(
		IReadOnlyDictionary<string, string> a,
		IReadOnlyDictionary<string, string> b)
	{
		if (a.Count != b.Count)
		{
			return false;
		}
		foreach (KeyValuePair<string, string> kv in a)
		{
			if (!b.TryGetValue(kv.Key, out string? other)
				|| !string.Equals(kv.Value, other, StringComparison.Ordinal))
			{
				return false;
			}
		}
		return true;
	}

	private static bool TryParseBorrowPairDay(string pairId, out int totalDay)
	{
		totalDay = 0;
		if (!pairId.StartsWith("borrow_", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		int start = "borrow_".Length;
		int sep = pairId.IndexOf('_', start);
		if (sep <= start)
		{
			return false;
		}
		return int.TryParse(pairId.AsSpan(start, sep - start), out totalDay) && totalDay > 0;
	}

	private string DisplayName(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		string clean = npcName.Trim();
		string? resolved = _npcs?.Names.Display(clean);
		return string.IsNullOrWhiteSpace(resolved) ? clean : resolved!;
	}

	private static string ResolveFarmerName(Farmer? farmer)
	{
		string? name = farmer?.Name?.Trim();
		return string.IsNullOrWhiteSpace(name)
			? Tr.Get("fashion.wardrobe.return.defaultFarmer", "农夫")
			: name!;
	}

	private static string ResolveLocalizedHatName(string? hatId, string? fallback)
	{
		if (!string.IsNullOrWhiteSpace(hatId))
		{
			try
			{
				ParsedItemData? data = ItemRegistry.GetData(hatId.Trim());
				if (data != null && !string.IsNullOrWhiteSpace(data.DisplayName))
				{
					return TextTools.CleanForGame(data.DisplayName);
				}
			}
			catch
			{
			}
		}
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			return fallback.Trim();
		}
		return NpcWardrobeRules.GetDefaultHatName(hatId);
	}

	private static string ResolveLocalizedClothingName(string? qualifiedId, string? fallback, bool isShirt)
	{
		if (!string.IsNullOrWhiteSpace(qualifiedId))
		{
			try
			{
				ParsedItemData? data = ItemRegistry.GetData(qualifiedId.Trim());
				if (data != null && !data.IsErrorItem && !string.IsNullOrWhiteSpace(data.DisplayName))
				{
					return TextTools.CleanForGame(data.DisplayName);
				}
			}
			catch
			{
			}
		}
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			return fallback.Trim();
		}
		return isShirt
			? NpcOutfitCatalog.GetDefaultShirtName(qualifiedId)
			: NpcOutfitCatalog.GetDefaultPantsName(qualifiedId);
	}

	private static bool HasFullClothes(NpcDailyOutfitRecord? o) =>
		o != null
		&& (!string.IsNullOrWhiteSpace(o.ShirtId) || !string.IsNullOrWhiteSpace(o.ShirtDisplayName))
		&& (!string.IsNullOrWhiteSpace(o.PantsId) || !string.IsNullOrWhiteSpace(o.PantsDisplayName));

	private static string FormatRecordClothesOnly(NpcDailyOutfitRecord o)
	{
		string shirt = ResolveLocalizedClothingName(o.ShirtId, o.ShirtDisplayName, isShirt: true);
		string pants = ResolveLocalizedClothingName(o.PantsId, o.PantsDisplayName, isShirt: false);
		return NpcOutfitCatalog.FormatOutfitSummary(shirt, pants, null);
	}

	private static string FormatRecordOutfitSummary(NpcDailyOutfitRecord o)
	{
		string hat = ResolveLocalizedHatName(o.HatId, o.HatDisplayName);
		if (!HasFullClothes(o))
		{
			return NpcOutfitCatalog.FormatOutfitSummary(null, null, hat);
		}
		string shirt = ResolveLocalizedClothingName(o.ShirtId, o.ShirtDisplayName, isShirt: true);
		string pants = ResolveLocalizedClothingName(o.PantsId, o.PantsDisplayName, isShirt: false);
		return NpcOutfitCatalog.FormatOutfitSummary(shirt, pants, hat);
	}
}
