using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Consequences;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.Game.World;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using SObject = StardewValley.Object;

namespace AISV.Game.Auction;

/// <summary>
/// 鹈鹕镇周末/地下拍卖沙龙总调度服务（Module 03 &amp; 04）：
/// 1) 排期与场地检测（翻新社区中心优先，其次餐吧/广场避让地标，地下暗拍走下水道）；
/// 2) 汇集 OpenApi 拍品、NPC 传家宝（AIStardewValley.Core/Heirloom）、玩家寄拍、小超市滞销品与盲盒；
/// 3) 房主单线程 CAS 竞价仲裁 + 保证金 Escrow 冻结/即时退还 + 赃物当场查封没收；
/// 4) 实现 IAuctionUiBridge 向手机/电脑应用与左上角实时竞拍木牌提供统一快照与操作入口。
/// </summary>
public sealed partial class AuctionService : IAuctionUiBridge
{
	public const string AuctionOwnerKey = "auction";
	private const int PhaseOpeningTicks = 60 * 8;
	private const int PhaseLiveTicks = 60 * 8;
	private const int PhaseGoingOnceTicks = 60 * 5;
	private const int PhaseGoingTwiceTicks = 60 * 4;
	private const int CurfewForceEndTime = 2540; // 01:40 强制全清，杜绝隔天漏水
	private static readonly AuctionRoundState EmptyRoundState = new();

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly NpcDirectory _npcs;
	private readonly LedgerService _ledger;
	private readonly MartService _mart;
	private readonly SocialSystem _social;
	private readonly Relationships _relationships;
	private readonly ILog _log;
	private readonly Random _random = new();
	private readonly AuctionCasBook _cas = new();

	private AuctionSchedulePlan _todayPlan = new(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "uninitialized");
	private bool _hostedToday;
	private bool _remindedToday;
	private bool _auctionActive;
	private string _dryHumorTicker = "";
	private int _localHostEscrowHeld;
	private string _localHostEscrowLotId = "";
	private int _lastBroadcastTick;
	private bool _stateDirtyForSync;
	private long _cachedCasVersion = -1;
	private AuctionRoundState? _cachedCasSnapshot;
	private (string AuctionId, long Version, int CurrentLotIndex, LotPhase Phase, string Venue) _lastSyncedRemoteKey;

	public AuctionService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		NpcDirectory npcs,
		LedgerService ledger,
		MartService mart,
		SocialSystem social,
		Relationships relationships,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
		_ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
		_mart = mart ?? throw new ArgumentNullException(nameof(mart));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_relationships = relationships ?? throw new ArgumentNullException(nameof(relationships));
		_log = log ?? new NullLog();
		Stage = new AuctionStageRenderer(config);
	}

	public AuctionStageRenderer Stage { get; }

	public AuctionNetService? Net { get; set; }

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	public ConsequenceService? Consequences { get; set; }

	public Action<string>? NewsHeadlineSink { get; set; }

	public AuctionPersistedBook? Book => _store()?.Get(AuctionPersistedBook.Path, AuctionPersistedBook.Doc);

	public bool IsAuctionLive => Context.IsMainPlayer
		? _auctionActive
		: (Net?.RemoteState is { Lots.Count: > 0 } r
			&& r.Phase is not (LotPhase.Cancelled or LotPhase.Scheduled)
			&& r.CurrentLotIndex >= 0
			&& r.CurrentLotIndex < r.Lots.Count);

	public bool IsScheduledTonight => _todayPlan.ShouldRun;

	private static int Today => (Game1.Date?.TotalDays ?? 0) + 1;

	private void Dirty() => _store()?.MarkDirty(AuctionPersistedBook.Path);

	private string Display(string npcName) => string.IsNullOrWhiteSpace(npcName) ? "" : _npcs.Names.Display(npcName);

	// ---------------- 生命周期 ----------------

	public void OnSaveLoaded()
	{
		ForceCleanupAll();
		_hostedToday = false;
		_remindedToday = false;
		EvaluateTodaySchedule();
		if (Context.IsMainPlayer)
		{
			RefreshPreviewCatalog();
		}
	}

	public void OnDayStarted()
	{
		ForceCleanupAll();
		_hostedToday = false;
		_remindedToday = false;
		EvaluateTodaySchedule();
		if (Context.IsMainPlayer)
		{
			RefreshPreviewCatalog();
		}
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (newTime >= CurfewForceEndTime)
		{
			if (_auctionActive || _stageClones.Count > 0)
			{
				_log.Debug("拍卖会触及 01:40 硬清场上限，释放全部NpcBusy与灯光。");
				ConcludeAuction(cancelled: true);
			}
			else
			{
				ForceCleanupAll();
			}
			return;
		}

		if (!Context.IsMainPlayer)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.AuctionOn)
		{
			if (_auctionActive)
			{
				ConcludeAuction(cancelled: true);
			}
			return;
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			if (_auctionActive)
			{
				ConcludeAuction(cancelled: true);
			}
			return;
		}

		if (!_todayPlan.ShouldRun)
		{
			EvaluateTodaySchedule();
		}
		if (!_todayPlan.ShouldRun)
		{
			return;
		}

		if (!_remindedToday && !_hostedToday && newTime >= _todayPlan.StartTime - 100 && newTime < _todayPlan.StartTime)
		{
			_remindedToday = true;
			Notices.Queue(Tr.Get("auction.notice.soon", "今晚 {{time}} 在{{venue}}有拍卖沙龙，可打开手机查看拍品清单。",
				("time", FormatTime(_todayPlan.StartTime)),
				("venue", VenueDisplayName(_todayPlan.Venue))));
		}

		if (!_auctionActive && !_hostedToday && newTime >= _todayPlan.StartTime && newTime < _todayPlan.EndTime)
		{
			StartScheduledAuction();
		}
		else if (_auctionActive && newTime >= _todayPlan.EndTime)
		{
			ConcludeAuction(cancelled: false);
		}
	}

	public void OnUpdateTicked(float dtSeconds)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (Game1.timeOfDay >= CurfewForceEndTime || Game1.isFestival() || Game1.eventUp)
		{
			if (_auctionActive || Stage.IsStageActive)
			{
				if (Context.IsMainPlayer && _auctionActive)
				{
					ConcludeAuction(cancelled: true);
				}
				else
				{
					ForceCleanupAll();
				}
			}
			return;
		}

		if (Context.IsMainPlayer && _auctionActive)
		{
			TickHostAuction();
		}
		else if (!Context.IsMainPlayer && Net?.RemoteState is AuctionRoundState remote)
		{
			var key = (remote.AuctionId, remote.Version, remote.CurrentLotIndex, remote.Phase, remote.Venue);
			if (key != _lastSyncedRemoteKey)
			{
				SyncStageFromState(remote);
			}
		}

		Stage.Update(dtSeconds);
	}

	public void OnWarped(GameLocation? newLocation)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		string locName = newLocation?.Name ?? "";
		if (!IsAuctionLive || !string.Equals(locName, _stageVenue, StringComparison.OrdinalIgnoreCase))
		{
			Stage.ClearSceneVisualsOnly();
		}
		else
		{
			SyncStageFromState(GetEffectiveRoundState());
		}
	}

	public void OnDayEnding()
	{
		if (Context.IsMainPlayer && _auctionActive)
		{
			ConcludeAuction(cancelled: true);
		}
		else
		{
			ForceCleanupAll();
		}
		Net?.OnDayEnding();
	}

	public void OnReturnedToTitle()
	{
		ForceCleanupAll();
		Net?.OnReturnedToTitle();
	}

	public AuctionRoundState GetRoundSnapshot()
	{
		long ver = _cas.Version;
		if (_cachedCasSnapshot != null && _cachedCasVersion == ver)
		{
			_cachedCasSnapshot.PhaseTicksRemaining = _cas.PhaseTicksRemaining;
			return _cachedCasSnapshot;
		}
		AuctionRoundState snap = _cas.GetSnapshot();
		_cachedCasVersion = snap.Version;
		_cachedCasSnapshot = snap;
		return snap;
	}

	internal AuctionRoundState GetEffectiveRoundState()
		=> Context.IsMainPlayer ? GetRoundSnapshot() : (Net?.RemoteState ?? EmptyRoundState);

	// ---------------- 排期与场馆 ----------------

	public void EvaluateTodaySchedule()
	{
		ModConfig cfg = _config();
		if (!Context.IsWorldReady)
		{
			_todayPlan = new AuctionSchedulePlan(false, AuctionKind.SaloonShowcase, 0, 0, "", "", "not_ready");
			return;
		}
		bool ccDone = IsCommunityCenterRefurbished();
		bool joja = IsJojaRoute();
		bool festival = Utility.isFestivalDay();
		_todayPlan = AuctionRules.EvaluateSchedule(
			cfg.ModOn && cfg.AuctionOn,
			cfg.AuctionUndergroundOn,
			Game1.dayOfMonth,
			festival,
			ccDone,
			joja);
	}

	public static bool IsCommunityCenterRefurbished()
	{
		return Game1.getLocationFromName("CommunityCenter") is CommunityCenter cc
			&& cc.areAllAreasComplete()
			&& !(Game1.MasterPlayer?.mailReceived.Contains("JojaMember") ?? false);
	}

	public static bool IsJojaRoute()
		=> Game1.MasterPlayer?.mailReceived.Contains("JojaMember") ?? false;

	// ---------------- 拍品汇总 ----------------

	public void RefreshPreviewCatalog()
	{
		if (!Context.IsMainPlayer || Book is not AuctionPersistedBook book)
		{
			return;
		}
		List<AuctionLot> lots = new List<AuctionLot>();
		// 1. 保留玩家待上拍寄售 + 流拍折价续拍
		foreach (AuctionLot pending in book.PendingConsignments)
		{
			if (pending != null && !string.IsNullOrWhiteSpace(pending.QualifiedItemId))
			{
				pending.MinIncrement = AuctionRules.ComputeMinIncrement(pending.ReservePrice);
				pending.AppraisalValue = AuctionRules.ComputeAppraisalValue(pending);
				lots.Add(pending);
			}
		}

		// 2. 融合第三方 Mod OpenApiRegistry 注册拍品
		if (_config().OpenApiExtensionsOn)
		{
			lots = AuctionRules.MergeOpenApiLots(lots, OpenApiRegistry.Shared.GetAuctionLots());
		}

		// 3. 农夫小超市滞销品 & 神秘盲盒
		foreach (AuctionLot martLot in _mart.CollectAuctionSurplusLots(maxLots: 2, minAgeDays: 3, removeFromShelf: false))
		{
			if (lots.Count >= 6)
			{
				break;
			}
			if (!lots.Any(l => string.Equals(l.LotId, martLot.LotId, StringComparison.OrdinalIgnoreCase)))
			{
				lots.Add(martLot);
			}
		}

		// 4. 村民账本传家宝 / 私货
		int neededHeirlooms = Math.Max(0, 4 - lots.Count);
		if (neededHeirlooms > 0)
		{
			int seed = unchecked((int)(Game1.uniqueIDForThisGame ^ (ulong)Today * 7919UL));
			foreach (var cand in _ledger.PickAuctionHeirloomCandidates(neededHeirlooms, seed))
			{
				int reserve = AuctionRules.ComputeReservePrice(cand.BaseValue);
				AuctionLot hLot = new AuctionLot
				{
					LotId = $"heirloom_{Today}_{cand.NpcName}_{lots.Count + 1}",
					QualifiedItemId = cand.QualifiedItemId,
					Title = cand.Title,
					StoryHint = cand.StoryHint,
					OwnerId = cand.NpcName,
					Source = LotSource.NpcHeirloom,
					BaseValue = cand.BaseValue,
					ReservePrice = reserve,
					MinIncrement = AuctionRules.ComputeMinIncrement(reserve),
					Stack = 1,
					Quality = cand.Quality,
					Tags = new List<string> { "heirloom", cand.NpcName }
				};
				hLot.AppraisalValue = AuctionRules.ComputeAppraisalValue(hLot);
				lots.Add(hLot);
			}
		}

		// 5. 兜底加入一件盲盒增添戏剧张力
		if (lots.Count < 4)
		{
			lots.Add(_mart.CreateMysteryBoxAuctionLot(Today * 31 + lots.Count));
		}

		book.ScheduledLots = lots;
		book.DayKey = Today;
		Dirty();
	}

	// ---------------- IAuctionUiBridge 实现 ----------------

	public AuctionAppOverviewDto GetOverview()
	{
		AuctionPersistedBook? book = Book;
		AuctionRoundState state = GetEffectiveRoundState();
		bool live = IsAuctionLive;

		List<AuctionLot> activeLots = live && state.Lots.Count > 0
			? state.Lots
			: (book?.ScheduledLots ?? new List<AuctionLot>());

		List<AuctionCatalogRowDto> catalog = new(activeLots.Count);
		foreach (AuctionLot lot in activeLots)
		{
			AuctionSettlement? settled = state.Settlements.FirstOrDefault(s => string.Equals(s.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase));
			string statusTag = settled != null
				? settled.FinalPhase switch
				{
					LotPhase.Hammered => Tr.Get("auction.status.sold", "已落槌"),
					LotPhase.ConfiscatedBust => Tr.Get("auction.status.bust", "已查封"),
					_ => Tr.Get("auction.status.unsold", "已流拍")
				}
				: (live && state.CurrentLot != null && string.Equals(state.CurrentLot.LotId, lot.LotId, StringComparison.OrdinalIgnoreCase)
					? Tr.Get("auction.status.bidding", "竞拍中")
					: Tr.Get("auction.status.scheduled", "待拍"));

			catalog.Add(new AuctionCatalogRowDto(
				LotId: lot.LotId,
				QualifiedItemId: lot.QualifiedItemId,
				Title: lot.Title,
				OwnerName: string.IsNullOrWhiteSpace(lot.OwnerId) ? Tr.Get("auction.owner.town", "镇上委托") : Display(lot.OwnerId),
				SourceTag: SourceTagLabel(lot.Source),
				AppraisalValue: lot.AppraisalValue,
				ReservePrice: lot.ReservePrice,
				TopInterestNpcs: EstimateTopInterestedNpcs(lot),
				WhisperBadge: lot.IsStolen && _config().AuctionUndergroundOn
					? Tr.Get("auction.badge.whisper", "可疑来路")
					: (lot.IsUnknownBox ? Tr.Get("auction.badge.mystery", "盲盒封缄") : ""),
				StoryHint: lot.IsUnknownBox ? $"{lot.MysteryClue1} / {lot.MysteryClue2}".Trim(' ', '/') : lot.StoryHint,
				StatusTag: statusTag,
				WinningPrice: settled?.HammerPrice ?? 0));
		}

		List<AuctionConsignCandidateDto> candidates = BuildConsignCandidates();
		List<AuctionHistoryRowDto> history = (book?.RecentHistory ?? new List<AuctionSettlement>())
			.Take(24)
			.Select(h => new AuctionHistoryRowDto(
				DayLabel: Tr.Get("auction.dayLabel", "第{{day}}天", ("day", h.TotalDay)),
				LotTitle: h.LotId,
				VenueName: KindDisplayName(h.Kind),
				WinnerName: string.IsNullOrWhiteSpace(h.WinnerId) ? "-" : Display(h.WinnerId),
				HammerPrice: h.HammerPrice,
				OutcomeTag: h.IsBust
					? Tr.Get("auction.outcome.bust", "查封没收")
					: (h.WasUnsold ? Tr.Get("auction.outcome.unsold", "流拍") : Tr.Get("auction.outcome.sold", "成交")),
				DryHumorNote: h.Headline,
				IsBust: h.IsBust,
				IsUnsold: h.WasUnsold))
			.ToList();

		string nextLabel = live
			? Tr.Get("auction.schedule.live", "拍卖正在进行中")
			: (_todayPlan.ShouldRun
				? Tr.Get("auction.schedule.today", "今晚 {{time}} 开拍", ("time", FormatTime(_todayPlan.StartTime)))
				: Tr.Get("auction.schedule.weekly", "周六 20:00（周三/五地下暗拍）"));

		return new AuctionAppOverviewDto(
			IsAuctionLive: live,
			NextScheduleLabel: nextLabel,
			VenueName: VenueDisplayName(live ? state.Venue : (_todayPlan.ShouldRun ? _todayPlan.Venue : (IsCommunityCenterRefurbished() ? "CommunityCenter" : "Saloon"))),
			Catalog: catalog,
			ConsignCandidates: candidates,
			History: history,
			TotalAuctions: book?.TotalAuctionsHosted ?? 0,
			TotalCommission: (int)Math.Min(int.MaxValue, book?.TotalCommissionEarned ?? 0L),
			CanTriggerConsign: Context.IsWorldReady && Game1.player != null && !live);
	}

	public AuctionHudSnapshot GetHudSnapshot()
	{
		if (!Context.IsWorldReady || !IsAuctionLive || Game1.isFestival() || Game1.eventUp)
		{
			return AuctionHudSnapshot.Empty;
		}
		AuctionRoundState state = GetEffectiveRoundState();
		if (state.CurrentLot is not AuctionLot lot)
		{
			return AuctionHudSnapshot.Empty;
		}
		if (Game1.currentLocation == null || !string.Equals(Game1.currentLocation.Name, state.Venue, StringComparison.OrdinalIgnoreCase))
		{
			return AuctionHudSnapshot.Empty;
		}

		int reserve = Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
		int minInc = Math.Max(AuctionContracts.MinReservePrice, lot.MinIncrement);
		int nextMin = state.CurrentBid <= 0 ? reserve : state.CurrentBid + minInc;
		bool canBidPhase = state.Phase is LotPhase.OpeningCall or LotPhase.LiveBidding or LotPhase.GoingOnce or LotPhase.GoingTwice;
		int heldEscrow = Context.IsMainPlayer ? _localHostEscrowHeld : (Net?.LocalEscrowHeld ?? 0);
		string bidderDisplay = string.IsNullOrWhiteSpace(state.HighestBidderId) ? "-" : Display(state.HighestBidderId);
		string biddersSummary = _stageAttendeeDisplaySummary;

		return new AuctionHudSnapshot(
			IsActive: true,
			IsPlayerTurnPending: canBidPhase,
			PhaseLabel: PhaseLabelText(state.Phase),
			LotTitle: lot.IsUnknownBox && state.Phase < LotPhase.Hammered ? Tr.Get("auction.mystery.title", "封缄神秘拍品匣") : lot.Title,
			LotSourceTag: SourceTagLabel(lot.Source),
			StoryHint: lot.IsUnknownBox ? lot.MysteryClue1 : lot.StoryHint,
			QualifiedItemId: lot.QualifiedItemId,
			CurrentBid: state.CurrentBid,
			MinimumNextBid: nextMin,
			HighestBidderName: bidderDisplay,
			SecondsRemaining: MathF.Max(0f, state.PhaseTicksRemaining / 60f),
			ReserveMet: state.CurrentBid >= reserve,
			IsStolenWhisper: lot.IsStolen && _config().AuctionUndergroundOn,
			IsUnderground: state.Kind == AuctionKind.UndergroundMidnight,
			PlayerMoney: Game1.player?.Money ?? 0,
			PlayerHasEscrow: heldEscrow > 0,
			DryHumorTicker: _dryHumorTicker,
			BiddersSummary: biddersSummary);
	}

	public AuctionBidActionResult PlaceQuickBid(int incrementPercent)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.notReady", "尚未进入存档。"));
		}
		AuctionRoundState state = GetEffectiveRoundState();
		if (!IsAuctionLive || state.CurrentLot is not AuctionLot lot)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.notLive", "当前没有进行中的拍品。"));
		}

		int reserve = Math.Max(AuctionContracts.MinReservePrice, lot.ReservePrice);
		int minInc = Math.Max(AuctionContracts.MinReservePrice, lot.MinIncrement);
		int pctStep = state.CurrentBid <= 0 ? 0 : (int)Math.Ceiling(state.CurrentBid * Math.Clamp(incrementPercent, 5, 100) / 100.0);
		int targetBid = state.CurrentBid <= 0
			? reserve
			: state.CurrentBid + Math.Max(minInc, pctStep);

		if (!Context.IsMainPlayer)
		{
			if (Net is not { CanCoopAuction: true } net)
			{
				return new AuctionBidActionResult(false, Tr.Get("auction.err.noNet", "未连接房主或联机拍卖未开启。"));
			}
			bool done = false;
			AuctionBidActionResult? syncReply = null;
			net.RequestRemoteBid(lot.LotId, state.Version, targetBid, r =>
			{
				done = true;
				syncReply = r != null
					? new AuctionBidActionResult(r.Ok, r.Message)
					: new AuctionBidActionResult(false, Tr.Get("auction.net.timeout", "房主未响应，已退回本次出价保证金。"));
			});
			return done && syncReply != null
				? syncReply
				: new AuctionBidActionResult(true, Tr.Get("auction.bid.sent", "已向房主提交出价 {{gold}}g…", ("gold", targetBid)));
		}

		return ApplyHostPlayerBid(Game1.player.UniqueMultiplayerID, Game1.player.Name ?? "Farmer", lot.LotId, state.Version, targetBid, isLocalHost: true);
	}

	public void PassTurn()
	{
		if (!IsAuctionLive)
		{
			return;
		}
		if (!Context.IsMainPlayer)
		{
			Net?.RequestRemotePass(GetEffectiveRoundState().CurrentLot?.LotId ?? "");
			return;
		}
		_dryHumorTicker = Tr.Get("auction.pass.ticker", "{{name}}轻咳一声，选择暂时观望。", ("name", Game1.player?.Name ?? "Farmer"));
		_stateDirtyForSync = true;
	}

	public AuctionBidActionResult ConsignItem(int inventorySlot, int reservePrice)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.notReady", "尚未进入存档。"));
		}
		if (IsAuctionLive)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.consign.liveBlock", "拍卖正在进行中，请等本场结束后再提交寄拍。"));
		}
		if (inventorySlot < 0 || inventorySlot >= Game1.player.Items.Count || Game1.player.Items[inventorySlot] is not Item item)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.consign.empty", "该背包格没有可寄拍的物品。"));
		}
		if (!IsConsignableItem(item))
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.consign.invalid", "工具、家具或任务物品不可寄拍。"));
		}

		bool isStolen = TryParseStolen(item.modData, out string victim, out int stolenDay);
		string heirloomOwner = item.modData.TryGetValue(AuctionContracts.HeirloomOwnerKey, out string? hOwner) ? hOwner : "";
		string heirloomTitle = item.modData.TryGetValue(AuctionContracts.HeirloomTitleKey, out string? hTitle) ? hTitle : "";
		string heirloomStory = item.modData.TryGetValue(AuctionContracts.HeirloomStoryKey, out string? hStory) ? hStory : "";
		string heirloomLotId = item.modData.TryGetValue(AuctionContracts.HeirloomLotIdKey, out string? hLotId) ? hLotId : "";
		bool isHeirloom = !string.IsNullOrWhiteSpace(heirloomOwner) || !string.IsNullOrWhiteSpace(heirloomLotId);
		string title = !string.IsNullOrWhiteSpace(heirloomTitle)
			? heirloomTitle
			: TextTools.CleanForGame(item.DisplayName);
		int quality = item is SObject so ? so.Quality : 0;
		int baseVal = Math.Max(AuctionContracts.MinReservePrice, item is SObject bo ? MartService.BasePrice(bo) : Math.Max(10, item.salePrice() * 2));
		int clampedReserve = AuctionRules.ComputeReservePrice(baseVal, reservePrice);

		if (!Context.IsMainPlayer)
		{
			if (Net is not { CanCoopAuction: true } net)
			{
				return new AuctionBidActionResult(false, Tr.Get("auction.err.noNet", "未连接房主或联机拍卖未开启。"));
			}
			Item rollbackClone = CloneSingleItemWithModData(item);
			TakeOneFromInventorySlot(inventorySlot, item);
			var req = new AuctionNetService.ConsignRequest(
				item.QualifiedItemId,
				1,
				quality,
				clampedReserve,
				isStolen,
				victim,
				false,
				string.IsNullOrWhiteSpace(heirloomOwner) ? (Game1.player.Name ?? "Farmer") : heirloomOwner,
				title,
				heirloomStory,
				Game1.player.Name ?? "Farmer",
				StolenDay: isStolen ? stolenDay : 0,
				IsHeirloom: isHeirloom,
				HeirloomOwner: heirloomOwner,
				HeirloomTitle: heirloomTitle,
				HeirloomStory: heirloomStory,
				HeirloomLotId: heirloomLotId);
			net.RequestRemoteConsign(req, r =>
			{
				if ((r == null || !r.Ok) && Game1.player != null)
				{
					if (!Game1.player.addItemToInventoryBool(rollbackClone))
					{
						Game1.createItemDebris(rollbackClone, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
					}
				}
			});
			return new AuctionBidActionResult(true, Tr.Get("auction.consign.sent", "已提交「{{item}}」寄拍申请。", ("item", title)));
		}

		TakeOneFromInventorySlot(inventorySlot, item);
		AuctionLot lot = new AuctionLot
		{
			LotId = $"consign_{Today}_{Guid.NewGuid().ToString("N")[..6]}",
			QualifiedItemId = item.QualifiedItemId,
			Title = title,
			StoryHint = string.IsNullOrWhiteSpace(heirloomStory) ? Tr.Get("auction.consign.playerHint", "由{{farmer}}委托上拍的精选好货。", ("farmer", Game1.player.Name ?? "Farmer")) : heirloomStory,
			OwnerId = string.IsNullOrWhiteSpace(heirloomOwner) ? (Game1.player.Name ?? "Farmer") : heirloomOwner,
			Source = isStolen ? LotSource.StolenContraband : LotSource.PlayerConsignment,
			BaseValue = baseVal,
			ReservePrice = clampedReserve,
			MinIncrement = AuctionRules.ComputeMinIncrement(clampedReserve),
			IsStolen = isStolen,
			StolenVictim = victim,
			Stack = 1,
			Quality = quality,
			ConsignorFarmerId = Game1.player.UniqueMultiplayerID
		};
		AttachItemMetadataTags(lot, heirloomOwner, heirloomTitle, heirloomStory, heirloomLotId, isStolen ? stolenDay : 0);
		lot.AppraisalValue = AuctionRules.ComputeAppraisalValue(lot);
		if (Book is AuctionPersistedBook book)
		{
			book.PendingConsignments.Add(lot);
			RefreshPreviewCatalog();
		}
		return new AuctionBidActionResult(true, Tr.Get("auction.consign.ok", "「{{item}}」已登记至下场拍品目录（底价 {{reserve}}g）。", ("item", title), ("reserve", clampedReserve)));
	}

	public AuctionBidActionResult StartManualPreviewOrJoin()
		=> StartManualPreviewOrJoin(warpLocalPlayer: true);

	public AuctionBidActionResult StartManualPreviewOrJoin(bool warpLocalPlayer)
	{
		if (!Context.IsWorldReady)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.notReady", "尚未进入存档。"));
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return new AuctionBidActionResult(false, Tr.Get("auction.err.festival", "节庆或剧情演出期间暂停拍卖。"));
		}
		if (!Context.IsMainPlayer)
		{
			if (IsAuctionLive)
			{
				AuctionRoundState liveState = GetEffectiveRoundState();
				string liveVenue = string.IsNullOrWhiteSpace(liveState.Venue) ? _stageVenue : liveState.Venue;
				if (warpLocalPlayer && !string.IsNullOrWhiteSpace(liveVenue))
				{
					TryWarpPlayerToAuctionStage(liveVenue, _stageAnchorTile);
				}
				return new AuctionBidActionResult(true, Tr.Get("auction.join.liveHint", "拍卖会正在{{venue}}举行，前往现场即可参与竞拍。", ("venue", VenueDisplayName(liveVenue))));
			}
			Net?.RequestRemoteStart("preview", _ => { });
			return new AuctionBidActionResult(true, Tr.Get("auction.start.sent", "已向房主请求开启拍卖预展。"));
		}

		if (IsAuctionLive)
		{
			string liveVenue = string.IsNullOrWhiteSpace(_stageVenue) ? GetRoundSnapshot().Venue : _stageVenue;
			if (warpLocalPlayer && !string.IsNullOrWhiteSpace(liveVenue))
			{
				TryWarpPlayerToAuctionStage(liveVenue, _stageAnchorTile);
			}
			return new AuctionBidActionResult(true, Tr.Get("auction.join.liveHint", "拍卖会正在{{venue}}举行，前往现场即可参与竞拍。", ("venue", VenueDisplayName(liveVenue))));
		}
		bool started = StartAuctionNow(null, includeContraband: false);
		if (started && warpLocalPlayer && !string.IsNullOrWhiteSpace(_stageVenue))
		{
			TryWarpPlayerToAuctionStage(_stageVenue, _stageAnchorTile);
		}
		return started
			? new AuctionBidActionResult(true, Tr.Get("auction.start.ok", "木质古董拍卖沙龙已在{{venue}}开场！", ("venue", VenueDisplayName(_stageVenue))))
			: new AuctionBidActionResult(false, Tr.Get("auction.start.fail", "当前缺少有效场地或可用拍品。"));
	}

	private bool TryWarpPlayerToAuctionStage(string venueName, Point anchorTile)
	{
		if (Game1.player == null || string.IsNullOrWhiteSpace(venueName))
		{
			return false;
		}
		GameLocation? loc = Game1.getLocationFromName(venueName);
		if (loc == null)
		{
			return false;
		}
		Point baseAnchor = anchorTile != Point.Zero
			? anchorTile
			: venueName switch
			{
				"CommunityCenter" => new Point(32, 9),
				"Sewer" => new Point(16, 20),
				"Town" => new Point(49, 66),
				_ => new Point(24, 19)
			};

		Point standTile = baseAnchor + new Point(0, 2);
		Point[] offsets = { new(0, 2), new(0, 3), new(-1, 2), new(1, 2), new(-1, 3), new(1, 3), new(-2, 2), new(2, 2), new(0, 1) };
		for (int i = 0; i < offsets.Length; i++)
		{
			Point cand = baseAnchor + offsets[i];
			if (IsTileClear(loc, cand, checkFront: false))
			{
				standTile = cand;
				break;
			}
		}

		if (Game1.activeClickableMenu != null)
		{
			Game1.exitActiveMenu();
		}
		if (Game1.currentLocation != null && string.Equals(Game1.currentLocation.Name, venueName, StringComparison.OrdinalIgnoreCase))
		{
			Game1.player.setTileLocation(new Vector2(standTile.X, standTile.Y));
			Game1.player.FacingDirection = 0;
			Game1.player.Halt();
		}
		else
		{
			Game1.warpFarmer(venueName, standTile.X, standTile.Y, 0);
		}
		return true;
	}

	// ---------------- 联机房主处理器 ----------------

	internal AuctionNetService.BidReply HandleHostRemoteBid(long fromFarmerId, AuctionNetService.BidRequest req)
	{
		AuctionBidActionResult res = ApplyHostPlayerBid(fromFarmerId, req.FarmerName, req.LotId, req.ExpectedVersion, req.Amount, isLocalHost: false, availableGoldOverride: req.AvailableGold);
		AuctionRoundState snap = GetRoundSnapshot();
		return new AuctionNetService.BidReply(
			Ok: res.Ok,
			Status: res.Ok ? BidCasStatus.Accepted : BidCasStatus.StaleVersion,
			NewVersion: snap.Version,
			CurrentBid: snap.CurrentBid,
			HighestBidderId: snap.HighestBidderId,
			FrozenEscrow: _cas.GetHeldEscrow(fromFarmerId),
			RefundedEscrow: 0,
			Message: res.Message);
	}

	internal AuctionNetService.ConsignReply HandleHostRemoteConsign(long fromFarmerId, AuctionNetService.ConsignRequest req)
	{
		if (IsAuctionLive || Book is not AuctionPersistedBook book)
		{
			return new AuctionNetService.ConsignReply(false, "", Tr.Get("auction.consign.liveBlock", "拍卖正在进行中，请等本场结束后再提交寄拍。"));
		}
		int reserve = AuctionRules.ComputeReservePrice(req.ReservePrice, req.ReservePrice);
		AuctionLot lot = new AuctionLot
		{
			LotId = $"consign_{Today}_{Guid.NewGuid().ToString("N")[..6]}",
			QualifiedItemId = req.QualifiedItemId,
			Title = string.IsNullOrWhiteSpace(req.Title) ? req.QualifiedItemId : req.Title,
			StoryHint = string.IsNullOrWhiteSpace(req.StoryHint)
				? Tr.Get("auction.consign.playerHint", "由{{farmer}}委托上拍的精选好货。", ("farmer", req.FarmerName))
				: req.StoryHint,
			OwnerId = string.IsNullOrWhiteSpace(req.OwnerId) ? req.FarmerName : req.OwnerId,
			Source = req.IsStolen ? LotSource.StolenContraband : LotSource.PlayerConsignment,
			BaseValue = reserve,
			ReservePrice = reserve,
			MinIncrement = AuctionRules.ComputeMinIncrement(reserve),
			IsStolen = req.IsStolen,
			StolenVictim = req.StolenVictim,
			HasDisguiseWrap = req.HasDisguiseWrap,
			Stack = Math.Max(1, req.Stack),
			Quality = Math.Clamp(req.Quality, 0, 4),
			ConsignorFarmerId = fromFarmerId
		};
		AttachItemMetadataTags(
			lot,
			req.IsHeirloom ? (string.IsNullOrWhiteSpace(req.HeirloomOwner) ? req.OwnerId : req.HeirloomOwner) : "",
			req.IsHeirloom ? (string.IsNullOrWhiteSpace(req.HeirloomTitle) ? req.Title : req.HeirloomTitle) : "",
			req.IsHeirloom ? (string.IsNullOrWhiteSpace(req.HeirloomStory) ? req.StoryHint : req.HeirloomStory) : "",
			req.IsHeirloom ? req.HeirloomLotId : "",
			req.IsStolen ? req.StolenDay : 0);
		lot.AppraisalValue = AuctionRules.ComputeAppraisalValue(lot);
		book.PendingConsignments.Add(lot);
		RefreshPreviewCatalog();
		return new AuctionNetService.ConsignReply(true, lot.LotId, Tr.Get("auction.consign.ok", "「{{item}}」已登记至下场拍品目录（底价 {{reserve}}g）。", ("item", lot.Title), ("reserve", lot.ReservePrice)));
	}

	internal void HandleHostRemotePass(long fromFarmerId, AuctionNetService.PassRequest req)
	{
		if (!_auctionActive)
		{
			return;
		}
		_dryHumorTicker = Tr.Get("auction.pass.ticker", "{{name}}轻咳一声，选择暂时观望。", ("name", req.FarmerName));
		_stateDirtyForSync = true;
	}

	internal AuctionNetService.StartReply HandleHostRemoteStart(long fromFarmerId, AuctionNetService.StartRequest req)
	{
		AuctionBidActionResult res = StartManualPreviewOrJoin(warpLocalPlayer: false);
		return new AuctionNetService.StartReply(res.Ok, res.Message);
	}

	internal void HandlePeerDisconnected(long peerId)
	{
		if (!_auctionActive)
		{
			return;
		}
		int held = _cas.GetHeldEscrow(peerId);
		if (held > 0)
		{
			_log.Debug($"联机同伴 {peerId} 离线，待拍品结算或取消时通过离线队列/直接退赔保证金 {held}g。");
		}
	}

	private static Item CloneSingleItemWithModData(Item source)
	{
		Item clone = source.getOne();
		clone.Stack = 1;
		foreach (KeyValuePair<string, string> kv in source.modData.Pairs)
		{
			clone.modData[kv.Key] = kv.Value;
		}
		if (clone is SObject cloneObj && source is SObject sourceObj)
		{
			cloneObj.Quality = sourceObj.Quality;
		}
		return clone;
	}

	private static void TakeOneFromInventorySlot(int inventorySlot, Item item)
	{
		if (Game1.player == null || inventorySlot < 0 || inventorySlot >= Game1.player.Items.Count)
		{
			return;
		}
		if (item.Stack <= 1)
		{
			Game1.player.Items[inventorySlot] = null;
		}
		else
		{
			item.Stack -= 1;
		}
	}

	// ---------------- 辅助 ----------------

	private List<AuctionConsignCandidateDto> BuildConsignCandidates()
	{
		List<AuctionConsignCandidateDto> list = new();
		if (Game1.player == null)
		{
			return list;
		}
		for (int i = 0; i < Game1.player.Items.Count; i++)
		{
			Item? item = Game1.player.Items[i];
			if (item == null || !IsConsignableItem(item))
			{
				continue;
			}
			bool isStolen = TryParseStolen(item.modData, out _, out _);
			bool isHeirloom = item.modData.ContainsKey(AuctionContracts.HeirloomOwnerKey);
			int baseVal = item is SObject so ? MartService.BasePrice(so) : Math.Max(10, item.salePrice() * 2);
			int suggested = AuctionRules.ComputeReservePrice(baseVal);
			int minRes = Math.Max(AuctionContracts.MinReservePrice, suggested / 2);
			int maxRes = Math.Max(minRes, suggested * 4);
			list.Add(new AuctionConsignCandidateDto(
				InventorySlot: i,
				QualifiedItemId: item.QualifiedItemId,
				DisplayName: TextTools.CleanForGame(item.DisplayName),
				Stack: item.Stack,
				SuggestedReserve: suggested,
				MinReserve: minRes,
				MaxReserve: maxRes,
				IsStolen: isStolen,
				IsHeirloom: isHeirloom,
				SourceHint: isStolen ? Tr.Get("auction.hint.stolen", "失窃赃物（公开场易被指认）") : (isHeirloom ? Tr.Get("auction.hint.heirloom", "镇民私货") : Tr.Get("auction.hint.farm", "农场藏品"))));
		}
		return list;
	}

	private static bool IsConsignableItem(Item item)
		=> item is SObject o
		&& item is not StardewValley.Objects.Furniture
		&& !o.bigCraftable.Value
		&& !o.questItem.Value
		&& (o.canBeShipped() || o.Category is SObject.CookingCategory or SObject.artisanGoodsCategory or SObject.GemCategory or SObject.mineralsCategory || o.Type is "Arch" or "Minerals");

	private bool IsEligibleAdultVillager(NPC? n)
		=> n != null
		&& n.IsVillager
		&& n.CanSocialize
		&& !n.IsInvisible
		&& !NpcBusy.IsStandIn(n)
		&& _npcs.IsEnabled(n)
		&& !ChildSafety.IsChild(n.Name, n.Age);

	private static bool IsManagedCustomNpc(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		if (npcName.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return Game1.characterData != null
			&& Game1.characterData.TryGetValue(npcName, out var data)
			&& data?.CustomFields != null
			&& data.CustomFields.TryGetValue(PersonaResolver.OwnPrefix + "Managed", out string? v)
			&& string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
	}

	private static uint StableHash(string text)
	{
		uint h = 2166136261u;
		foreach (char c in text)
		{
			h ^= char.ToLowerInvariant(c);
			h *= 16777619u;
		}
		return h;
	}

	private IReadOnlyList<string> EstimateTopInterestedNpcs(AuctionLot lot)
	{
		if (lot == null)
		{
			return Array.Empty<string>();
		}
		List<string> picks = new(3);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		if (!string.IsNullOrWhiteSpace(lot.OwnerId) && Game1.getCharacterFromName(lot.OwnerId) != null)
		{
			seen.Add(lot.OwnerId);
			picks.Add(Display(lot.OwnerId));
		}

		string[] vanillaShowcase = { "Pierre", "Morris", "Clint", "Wizard", "Emily", "Abigail", "Willy" };
		HashSet<string> vanillaSet = new(vanillaShowcase, StringComparer.OrdinalIgnoreCase);
		List<string> vanillaPool = new();
		foreach (string candidate in vanillaShowcase)
		{
			if (seen.Contains(candidate))
			{
				continue;
			}
			NPC? npc = Game1.getCharacterFromName(candidate);
			if (IsEligibleAdultVillager(npc))
			{
				vanillaPool.Add(npc!.Name);
			}
		}

		List<string> dynamicCustom = new();
		List<string> dynamicOther = new();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (!IsEligibleAdultVillager(n) || seen.Contains(n.Name) || vanillaSet.Contains(n.Name))
			{
				continue;
			}
			if (IsManagedCustomNpc(n.Name))
			{
				dynamicCustom.Add(n.Name);
			}
			else
			{
				dynamicOther.Add(n.Name);
			}
		}
		dynamicCustom.Sort(StringComparer.OrdinalIgnoreCase);
		dynamicOther.Sort(StringComparer.OrdinalIgnoreCase);
		List<string> dynamicPool = new(dynamicCustom.Count + dynamicOther.Count);
		dynamicPool.AddRange(dynamicCustom);
		dynamicPool.AddRange(dynamicOther);

		uint hash = StableHash($"{lot.LotId}|{lot.QualifiedItemId}");
		int vStart = vanillaPool.Count > 0 ? (int)(hash % (uint)vanillaPool.Count) : 0;
		int dStart = dynamicPool.Count > 0 ? (int)((hash >> 8) % (uint)dynamicPool.Count) : 0;
		int maxSteps = Math.Max(vanillaPool.Count, dynamicPool.Count);
		for (int i = 0; i < maxSteps && picks.Count < 3; i++)
		{
			if (i < vanillaPool.Count && picks.Count < 3)
			{
				string v = vanillaPool[(vStart + i) % vanillaPool.Count];
				if (seen.Add(v))
				{
					picks.Add(Display(v));
				}
			}
			if (i < dynamicPool.Count && picks.Count < 3)
			{
				string d = dynamicPool[(dStart + i) % dynamicPool.Count];
				if (seen.Add(d))
				{
					picks.Add(Display(d));
				}
			}
		}
		return picks;
	}
}
