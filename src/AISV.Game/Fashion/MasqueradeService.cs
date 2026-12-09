using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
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
using AISV.Game.Group;
using AISV.Game.Looks;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Fashion;

/// <summary>
/// 星落餐吧双周周五换装舞会核心服务（M4.1）：
/// 1) 排期与拍卖会同夜严格互斥，19:00–23:30 举办、01:40（2540）硬清场并广播 <c>CurfewCleared</c>；
/// 2) 严格仅房主创建 <c>aisv_masquerade_*</c> 替身（NpcBusyPriority.Masquerade=85），客机绝不创建本地替身；
/// 3) 双端拦截替身与 T 台区域点击防原版读不存在立绘报错，弹快捷走秀/评分/评委菜单；
/// 4) 支持多农夫联机同台 PK、断线自动移出队列、单次合并 Fast AI 评委 JSON（<c>"masquerade_judge"</c>）、幂等颁奖、群聊八卦与大合影抓拍。
/// </summary>
public sealed partial class MasqueradeService
{
	public const string MasqueradeOwnerKey = "masquerade";
	public const string MasqueradeOwnerModDataKey = "AIStardewValley.Core/MasqueradeOwner";
	public const string StandInNamePrefix = "aisv_masquerade_";
	public const string JudgeRequestName = "masquerade_judge";

	private const string RealNpcModDataKey = "AIStardewValley.Core/Real";
	private const int AutoJudgeTime = 2230;

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly NpcDirectory _npcs;
	private readonly SocialSystem _social;
	private readonly ResidentsService _residents;
	private readonly NpcWardrobeService _wardrobe;
	private readonly TownPhotoService _townPhotos;
	private readonly FashionNetService? _fashionNet;
	private readonly Func<bool> _isAuctionActiveOrTonight;
	private readonly ILog _log;

	private readonly SemaphoreSlim _judgeAiGate = new(1, 1);
	private readonly List<MasqueradeActorDto> _remoteActors = new();
	private readonly List<MasqueradeScoreDto> _remoteScores = new();

	private MasqueradeNightRecord? _currentNight;
	private MasqueradeThemeSpec _tonightTheme = MasqueradeRules.DefaultTheme;
	private bool _isTonightScheduled;
	private bool _isLive;
	private bool _hostedToday;
	private bool _remindedToday;
	private bool _curfewClearedToday;
	private bool _debugForced;
	private int _epoch;
	private int _enterNonce;

	// 客机只读快照缓存（绝不创建本地替身）
	private bool _remoteLive;
	private bool _remoteCurfewCleared;
	private string _remoteThemeId = "";
	private string _remoteThemeTitle = "";
	private string _remoteVenue = MasqueradeRules.DefaultVenue;
	private Point _remoteAnchorTile = new(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY);
	private string _remotePhase = MasqueradePhase.Closed;

	public MasqueradeService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		NpcDirectory npcs,
		SocialSystem social,
		ResidentsService residents,
		NpcWardrobeService wardrobe,
		TownPhotoService townPhotos,
		FashionNetService? fashionNet,
		Func<bool> isAuctionActiveOrTonight,
		ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_residents = residents;
		_wardrobe = wardrobe;
		_townPhotos = townPhotos;
		_fashionNet = fashionNet;
		_isAuctionActiveOrTonight = isAuctionActiveOrTonight ?? (() => false);
		_log = log ?? NullLog.Instance;

		Stage = new MasqueradeStageRenderer(_config);
		if (_fashionNet != null)
		{
			_fashionNet.OnHostMasqueradeEnter = HandleHostMasqueradeEnter;
			_fashionNet.OnPeerDisconnected += HandlePeerDisconnected;
		}
	}

	public MasqueradeStageRenderer Stage { get; }

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	public NetSync? Net { get; set; }

	/// <summary>判断拍卖会当前是否正在进行（一旦开锣，换装舞会必须无条件清场让位，杜绝双舞台重叠）。</summary>
	public Func<bool>? IsAuctionLiveProvider { get; set; }

	/// <summary>舞会盛装全身换装回调（由 ModEntry.FashionV110 接到 <c>_looks.SetMasqueradeOutfits</c>）。</summary>
	public Action<IReadOnlyDictionary<string, NpcFullOutfitVisualSpec>>? ApplyVisualOutfits { get; set; }

	/// <summary>清空舞会盛装全身换装回调（由 ModEntry.FashionV110 接到 <c>_looks.ClearMasqueradeOutfits</c>）。</summary>
	public Action? ClearVisualOutfits { get; set; }

	public event Action? OnStateChanged;

	public bool IsEnabled =>
		_config().ModOn && _config().EnableFashionEcosystem && _config().EnableMasqueradeBall;

	private bool IsHostAuthority => _fashionNet?.IsHostAuthority ?? Context.IsOnHostComputer;

	public bool IsLive => IsHostAuthority
		? (_isLive && _currentNight != null && !_curfewClearedToday && MasqueradePhase.IsLivePhase(_currentNight.Phase))
		: (_remoteLive && !_remoteCurfewCleared && MasqueradePhase.IsLivePhase(_remotePhase));

	public bool IsTonight => Context.IsWorldReady && IsEnabled && !_curfewClearedToday && _isTonightScheduled;

	public bool IsMasqueradeEveToday()
		=> Context.IsWorldReady && IsEnabled && MasqueradeRules.IsMasqueradeEveDay(GameState.Today.Day) && !IsFestivalToday();

	// ================= 生命周期 =================

	public void OnSaveLoaded()
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		_epoch++;
		_hostedToday = false;
		_remindedToday = false;
		_curfewClearedToday = false;
		_debugForced = false;
		ForceCleanupAll();

		if (!Context.IsWorldReady)
		{
			return;
		}
		EvaluateTodaySchedule();

		if (IsHostAuthority)
		{
			MasqueradeBook? book = LoadBook();
			if (book != null && book.CurrentNight != null && book.CurrentNight.TotalDay != GameState.Today.TotalDays)
			{
				book.CurrentNight = null;
				_store()?.MarkDirty(MasqueradeBook.Path);
			}
			PushHostSnapshot(broadcast: true);
		}
		else if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap)
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	public void OnDayStarted()
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		_epoch++;
		_hostedToday = false;
		_remindedToday = false;
		_curfewClearedToday = false;
		_debugForced = false;
		ForceCleanupAll();

		if (!Context.IsWorldReady)
		{
			return;
		}
		EvaluateTodaySchedule();

		if (IsHostAuthority)
		{
			MasqueradeBook? book = LoadBook();
			if (book != null && book.CurrentNight != null)
			{
				book.CurrentNight = null;
				_store()?.MarkDirty(MasqueradeBook.Path);
			}
			PushHostSnapshot(broadcast: true);
		}
		else if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap)
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	public void OnTimeChanged(int newTime)
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (newTime >= MasqueradeRules.CurfewForceEndTime)
		{
			HandleCurfewForceEnd();
			return;
		}

		if (!Context.IsMainPlayer)
		{
			return;
		}
		if (!IsEnabled)
		{
			if (_isLive)
			{
				ConcludeMasquerade(cancelled: true);
			}
			return;
		}
		if (SafeIsAuctionLive())
		{
			_isTonightScheduled = false;
			if (_isLive)
			{
				ConcludeMasquerade(cancelled: true);
			}
			return;
		}
		if (Game1.isFestival() || Game1.eventUp || (!_debugForced && IsFestivalToday()))
		{
			if (_isLive)
			{
				ConcludeMasquerade(cancelled: true);
			}
			return;
		}
		if (!_debugForced && SafeIsAuctionBlocked())
		{
			_isTonightScheduled = false;
			if (_isLive)
			{
				ConcludeMasquerade(cancelled: true);
			}
			return;
		}

		if (!_isLive)
		{
			EvaluateTodaySchedule();
			if (!_isTonightScheduled || _hostedToday)
			{
				return;
			}
			if (!_remindedToday && newTime >= MasqueradeRules.RemindTime && newTime < MasqueradeRules.StartTime)
			{
				_remindedToday = true;
				string themeTitle = MasqueradeRules.GetThemeTitle(_tonightTheme);
				string msg = Tr.Get(
					"fashion.masquerade.notice.soon",
					"今晚 19:00 星落餐吧将举办换装舞会「{{theme}}」，快换上拿手行头来走秀吧！",
					("theme", themeTitle));
				Notices.Queue(msg);
				_fashionNet?.BroadcastNotice(new FashionNotice("masquerade", msg, "soon", 0, $"masq_soon:{GameState.Today.TotalDays}"));
			}
			else if (MasqueradeRules.IsWithinEventWindow(newTime))
			{
				StartMasqueradeNow(overrideTheme: null, isDebug: false);
			}
			return;
		}

		if (!_debugForced && _currentNight != null)
		{
			if (newTime >= AutoJudgeTime && MasqueradePhase.CanAcceptEntries(_currentNight.Phase))
			{
				TriggerJudgingNow();
			}
			else if (newTime >= MasqueradeRules.EndTime)
			{
				ConcludeMasquerade(cancelled: false);
			}
		}
	}

	/// <summary>每帧更新：01:40 硬清场兜底、节日/事件/拍卖会开锣中止与舞台粒子/灯光更新（稳态零 LINQ、零堆分配）。</summary>
	public void OnUpdateTicked(float dt)
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (Game1.timeOfDay >= MasqueradeRules.CurfewForceEndTime)
		{
			if (!_curfewClearedToday || _isLive || _remoteLive || Stage.IsStageActive || _stageClones.Count > 0)
			{
				HandleCurfewForceEnd();
			}
			return;
		}
		if (Game1.isFestival() || Game1.eventUp || SafeIsAuctionLive())
		{
			if (_isLive || Stage.IsStageActive || _stageClones.Count > 0)
			{
				if (Context.IsMainPlayer && _isLive)
				{
					ConcludeMasquerade(cancelled: true);
				}
				else
				{
					Stage.ClearSceneVisualsOnly();
				}
			}
			return;
		}

		Stage.Update(dt);
	}

	public void OnWarped(GameLocation? newLocation)
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		if (!Context.IsWorldReady)
		{
			return;
		}
		bool inSaloon = string.Equals(newLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase);
		if (!inSaloon || !IsLive)
		{
			Stage.ClearSceneVisualsOnly();
		}
		else
		{
			SyncStageRenderer();
		}
	}

	public void OnDayEnding()
	{
		if (IsHostAuthority && !Context.IsMainPlayer)
		{
			return;
		}
		if (Context.IsMainPlayer && _isLive)
		{
			ConcludeMasquerade(cancelled: true);
		}
		else
		{
			ForceCleanupAll();
		}
	}

	public void OnReturnedToTitle()
	{
		_epoch++;
		_hostedToday = false;
		_remindedToday = false;
		_curfewClearedToday = false;
		_debugForced = false;
		ForceCleanupAll();
	}

	public void OnConfigChanged()
	{
		if (!Context.IsWorldReady || (IsHostAuthority && !Context.IsMainPlayer))
		{
			return;
		}
		if (!IsEnabled)
		{
			_isTonightScheduled = false;
			if (Context.IsMainPlayer && _isLive)
			{
				ConcludeMasquerade(cancelled: true);
			}
			else
			{
				ForceCleanupAll();
				if (Context.IsMainPlayer)
				{
					PushHostSnapshot(broadcast: true);
				}
			}
			return;
		}
		if (Context.IsMainPlayer)
		{
			EvaluateTodaySchedule();
			PushHostSnapshot(broadcast: true);
			OnStateChanged?.Invoke();
		}
		else if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap)
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	/// <summary>彻底清空舞会全部运行态、替身、NpcBusy 租约与舞台灯光粒子。</summary>
	public void ForceCleanupAll()
	{
		_isLive = false;
		_currentNight = null;
		_remoteLive = false;
		_remoteCurfewCleared = false;
		_remoteThemeId = "";
		_remoteThemeTitle = "";
		_remotePhase = MasqueradePhase.Closed;
		_remoteActors.Clear();
		_remoteScores.Clear();
		_activeStageJudges.Clear();
		ReleaseAllStageActors();
		Stage.ClearAll();
		InvokeClearVisualOutfits();
		OnStateChanged?.Invoke();
	}

	// ================= 多农夫走秀报名与离线回收 =================

	/// <summary>当前本地农夫申请登台参加走秀 PK（采样穿搭并走 FashionNetService 房主仲裁）。</summary>
	public bool RequestEnterRunway(Action<MasqueradeEnterReply>? onDone = null)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			onDone?.Invoke(new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.worldNotReady", "当前存档尚未就绪。")));
			return false;
		}
		if (!IsEnabled)
		{
			onDone?.Invoke(new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.disabled", "换装舞会功能当前未开启。")));
			return false;
		}
		if (!IsLive)
		{
			onDone?.Invoke(new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.notLive", "星落餐吧换装舞会当前尚未开场。")));
			return false;
		}

		Farmer player = Game1.player;
		OutfitSnapshot outfit = ResortAttireService.SamplePlayerOutfit(player);
		string outfitSummary = BuildFarmerOutfitSummary(outfit);
		long farmerId = player.UniqueMultiplayerID;
		string farmerName = ResolveFarmerName(player);
		string actionId = $"masq_enter:{GameState.Today.TotalDays}:{farmerId}:{outfit.ComputeSignatureHash()}:{++_enterNonce}";
		MasqueradeEnterRequest req = new(farmerId, farmerName, outfitSummary, outfit.HatId ?? "", actionId);

		void HandleReply(MasqueradeEnterReply reply)
		{
			if (reply.Ok)
			{
				try
				{
					Game1.playSound("smallSelect");
				}
				catch
				{
				}
				if (string.Equals(Game1.currentLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
				{
					Stage.TriggerRunwaySpotlightBurst(player.Position + new Vector2(32f, 32f));
				}
				if (!string.IsNullOrWhiteSpace(reply.Message))
				{
					Notices.QueueSilent(reply.Message, Tr.Get("fashion.masquerade.title", "星落餐吧换装舞会"));
				}
			}
			else if (!string.IsNullOrWhiteSpace(reply.Message))
			{
				Notices.QueueSilent(reply.Message, Tr.Get("fashion.masquerade.title", "星落餐吧换装舞会"));
			}
			OnStateChanged?.Invoke();
			onDone?.Invoke(reply);
		}

		if (_fashionNet != null)
		{
			return _fashionNet.RequestMasqueradeEnter(req, HandleReply);
		}
		if (!Context.IsMainPlayer)
		{
			MasqueradeEnterReply unlinked = new(false, 0, Tr.Get("fashion.masquerade.err.hostOnly", "未与房主建立同步，暂时无法登台走秀。"));
			HandleReply(unlinked);
			return false;
		}
		MasqueradeEnterReply localReply = HandleHostMasqueradeEnter(farmerId, req);
		HandleReply(localReply);
		return localReply.Ok;
	}

	/// <summary>房主权威处理农夫登台报名/更新穿搭请求。</summary>
	public MasqueradeEnterReply HandleHostMasqueradeEnter(long fromFarmerId, MasqueradeEnterRequest req)
	{
		if (!IsHostAuthority || !Context.IsWorldReady || req == null)
		{
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.notLive", "星落餐吧换装舞会当前尚未开场。"));
		}
		if (!_isLive || _currentNight == null || _curfewClearedToday)
		{
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.notLive", "星落餐吧换装舞会当前尚未开场。"));
		}
		if (!MasqueradePhase.CanAcceptEntries(_currentNight.Phase))
		{
			return new MasqueradeEnterReply(false, 0, Tr.Get("fashion.masquerade.err.entryClosed", "评委已经进入合议颁奖阶段，本场走秀报名已截止。"));
		}

		long farmerId = req.FarmerId != 0 ? req.FarmerId : fromFarmerId;
		if (farmerId == 0)
		{
			farmerId = Game1.player?.UniqueMultiplayerID ?? 0;
		}
		string actorId = $"farmer:{farmerId}";
		string displayName = !string.IsNullOrWhiteSpace(req.FarmerName)
			? TextTools.CleanForGame(req.FarmerName.Trim())
			: Tr.Get("fashion.masquerade.defaultFarmer", "农夫");
		string summary = !string.IsNullOrWhiteSpace(req.OutfitSummary)
			? TextTools.CleanForGame(req.OutfitSummary.Trim())
			: Tr.Get("fashion.masquerade.defaultOutfit", "日常田园穿搭");
		string hatId = (req.HatId ?? "").Trim();

		MasqueradeThemeSpec theme = ResolveNightTheme(_currentNight);
		MasqueradeEntryRecord? existing = null;
		int maxOrder = 0;
		for (int i = 0; i < _currentNight.Entries.Count; i++)
		{
			MasqueradeEntryRecord e = _currentNight.Entries[i];
			if (e.QueueOrder > maxOrder)
			{
				maxOrder = e.QueueOrder;
			}
			if (string.Equals(e.ActorId, actorId, StringComparison.OrdinalIgnoreCase) || (e.IsFarmer && e.FarmerId == farmerId))
			{
				existing = e;
			}
		}

		bool updated = existing != null;
		if (existing == null)
		{
			existing = new MasqueradeEntryRecord
			{
				ActorId = actorId,
				DisplayName = displayName,
				IsFarmer = true,
				FarmerId = farmerId,
				OutfitSummary = summary,
				HatId = hatId,
				QueueOrder = maxOrder + 1
			};
			_currentNight.Entries.Add(existing);
		}
		else
		{
			existing.DisplayName = displayName;
			existing.OutfitSummary = summary;
			existing.HatId = hatId;
		}

		existing.Score = MasqueradeRules.ScoreEntryOffline(existing, theme, ComputeNightSeed(_currentNight));
		if (_currentNight.Phase == MasqueradePhase.Gathering)
		{
			_currentNight.Phase = MasqueradePhase.Runway;
		}

		PersistCurrentNight();
		SyncStageRenderer();
		Stage.TriggerRunwaySpotlightBurst();
		Stage.TriggerCameraFlash();
		CheerFarmerRunwayOnStage(displayName, summary);
		PushHostSnapshot(broadcast: true);

		string noticeText = updated
			? Tr.Get("fashion.masquerade.notice.farmerUpdated", "{{farmer}}换了新造型再次亮相 T 台：{{outfit}}", ("farmer", displayName), ("outfit", summary))
			: Tr.Get("fashion.masquerade.notice.farmerEntered", "{{farmer}}闪亮登上换装舞会 T 台：{{outfit}}", ("farmer", displayName), ("outfit", summary));
		_fashionNet?.BroadcastNotice(new FashionNotice("masquerade", noticeText, actorId, farmerId, $"masq_runway:{_currentNight.NightId}:{farmerId}:{existing.Score}", "smallSelect"), exceptFarmerId: farmerId);

		OnStateChanged?.Invoke();
		string replyMsg = updated
			? Tr.Get("fashion.masquerade.reply.updated", "已更新你的走秀造型（第 {{order}} 位出场）：{{outfit}}", ("order", existing.QueueOrder), ("outfit", summary))
			: Tr.Get("fashion.masquerade.reply.entered", "成功登台走秀（第 {{order}} 位出场）！造型：{{outfit}}", ("order", existing.QueueOrder), ("outfit", summary));
		return new MasqueradeEnterReply(true, existing.QueueOrder, replyMsg);
	}

	private void HandlePeerDisconnected(long peerId)
	{
		if (!Context.IsMainPlayer || !_isLive || _currentNight == null || peerId == 0)
		{
			return;
		}
		if (!MasqueradePhase.CanAcceptEntries(_currentNight.Phase))
		{
			return;
		}
		int removed = _currentNight.Entries.RemoveAll(e => e != null && e.IsFarmer && e.FarmerId == peerId);
		if (removed <= 0)
		{
			return;
		}
		for (int i = 0; i < _currentNight.Entries.Count; i++)
		{
			_currentNight.Entries[i].QueueOrder = i + 1;
		}
		PersistCurrentNight();
		PushHostSnapshot(broadcast: false);
		OnStateChanged?.Invoke();
		_log.Debug($"换装舞会：离线农夫 {peerId} 已从走秀队列安全移除。");
	}

	// ================= 单次合并 Fast AI 评委打分与幂等颁奖 =================

	/// <summary>由房主发起评委合议（单次合并 Fast AI JSON `"masquerade_judge"`，离线/超时无缝兜底）并颁奖留影。</summary>
	public bool TriggerJudgingNow()
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady || !_isLive || _currentNight == null || _curfewClearedToday)
		{
			return false;
		}
		if (!MasqueradePhase.CanAcceptEntries(_currentNight.Phase))
		{
			return false;
		}

		MasqueradeNightRecord night = _currentNight;
		MasqueradeThemeSpec theme = ResolveNightTheme(night);
		night.Phase = MasqueradePhase.Judging;
		PersistCurrentNight();
		SyncStageRenderer();
		PushHostSnapshot(broadcast: true);
		SpeakJudgeDeliberationOnStage(theme);
		OnStateChanged?.Invoke();

		int nightSeed = ComputeNightSeed(night);
		List<MasqueradeEntryRecord> snapshotEntries = new(night.Entries.Count);
		Dictionary<string, (int Score, string Comment)> fallbackResults = new(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < night.Entries.Count; i++)
		{
			MasqueradeEntryRecord e = night.Entries[i];
			int score = MasqueradeRules.ScoreEntryOffline(e, theme, nightSeed);
			snapshotEntries.Add(new MasqueradeEntryRecord
			{
				ActorId = e.ActorId,
				DisplayName = e.DisplayName,
				IsFarmer = e.IsFarmer,
				FarmerId = e.FarmerId,
				OutfitSummary = e.OutfitSummary,
				HatId = e.HatId,
				ShirtId = e.ShirtId,
				ShirtName = e.ShirtName,
				ShirtColorHex = e.ShirtColorHex,
				PantsId = e.PantsId,
				PantsName = e.PantsName,
				PantsColorHex = e.PantsColorHex,
				QueueOrder = e.QueueOrder,
				Score = score
			});
		}

		List<MasqueradeEntryRecord> rankedFallback = MasqueradeRules.RankEntries(snapshotEntries);
		for (int i = 0; i < rankedFallback.Count; i++)
		{
			MasqueradeEntryRecord item = rankedFallback[i];
			string comment = MasqueradeRules.BuildOfflineJudgeComment(item, theme, item.Rank);
			fallbackResults[item.ActorId] = (item.Score, comment);
		}
		string fallbackWinner = rankedFallback.Count > 0 ? rankedFallback[0].DisplayName : Tr.Get("fashion.masquerade.defaultGuest", "参赛嘉宾");
		int fallbackWinnerScore = rankedFallback.Count > 0 ? rankedFallback[0].Score : 88;
		(string fbEmily, string fbHaley, string fbGus) = MasqueradeRules.BuildOfflineJudgeLines(theme, fallbackWinner, fallbackWinnerScore);

		if (!_config().AiOn || Ai == null || snapshotEntries.Count == 0)
		{
			FinalizeAwardsOnMainThread(night.NightId, fallbackResults, fbEmily, fbHaley, fbGus);
			return true;
		}

		int epoch = _epoch;
		string nightId = night.NightId;
		IAiSender ai = Ai;
		string language = Language?.Invoke() ?? "中文";
		(string sysPrompt, string userPrompt) = BuildMergedJudgePrompt(language, theme, rankedFallback);

		_ = Task.Run(async () =>
		{
			Dictionary<string, (int Score, string Comment)> merged = new(fallbackResults, StringComparer.OrdinalIgnoreCase);
			string emilyLine = fbEmily;
			string haleyLine = fbHaley;
			string gusLine = fbGus;
			bool entered = false;

			try
			{
				entered = await _judgeAiGate.WaitAsync(0).ConfigureAwait(false);
				if (entered)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(18));
					AiResult result = await ai.SendAsync(new ChatRequest(JudgeRequestName, sysPrompt, userPrompt, 680, 0.75), cts.Token).ConfigureAwait(false);
					if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
					{
						TryMergeJudgeJson(result.Text, merged, ref emilyLine, ref haleyLine, ref gusLine);
					}
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"换装舞会评委 AI 降级为离线评语：{ex.Message}");
			}
			finally
			{
				if (entered)
				{
					_judgeAiGate.Release();
				}
			}

			MainThread.Run(() =>
			{
				if (epoch != _epoch || !Context.IsWorldReady || !_isLive || _currentNight == null)
				{
					return;
				}
				if (!string.Equals(_currentNight.NightId, nightId, StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
				FinalizeAwardsOnMainThread(nightId, merged, emilyLine, haleyLine, gusLine);
			});
		});

		return true;
	}

	private void FinalizeAwardsOnMainThread(
		string nightId,
		Dictionary<string, (int Score, string Comment)> judgeScores,
		string emilyLine,
		string haleyLine,
		string gusLine)
	{
		if (!Context.IsMainPlayer || !_isLive || _currentNight == null)
		{
			return;
		}
		if (!string.Equals(_currentNight.NightId, nightId, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		MasqueradeNightRecord night = _currentNight;
		MasqueradeThemeSpec theme = ResolveNightTheme(night);
		int nightSeed = ComputeNightSeed(night);

		for (int i = 0; i < night.Entries.Count; i++)
		{
			MasqueradeEntryRecord entry = night.Entries[i];
			if (judgeScores.TryGetValue(entry.ActorId, out (int Score, string Comment) scored))
			{
				entry.Score = Math.Clamp(scored.Score, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);
				entry.JudgeComment = TextTools.CleanForGame(scored.Comment);
			}
			else
			{
				entry.Score = MasqueradeRules.ScoreEntryOffline(entry, theme, nightSeed);
			}
		}

		List<MasqueradeEntryRecord> ranked = MasqueradeRules.RankEntries(night.Entries);
		night.Entries = ranked;
		for (int i = 0; i < ranked.Count; i++)
		{
			if (string.IsNullOrWhiteSpace(ranked[i].JudgeComment))
			{
				ranked[i].JudgeComment = TextTools.CleanForGame(MasqueradeRules.BuildOfflineJudgeComment(ranked[i], theme, ranked[i].Rank));
			}
		}

		MasqueradeEntryRecord? winner = ranked.Count > 0 ? ranked[0] : null;
		night.WinnerId = winner?.ActorId ?? "";
		night.WinnerName = winner?.DisplayName ?? "";
		night.Phase = MasqueradePhase.Awarded;
		if (string.IsNullOrWhiteSpace(night.SettlementId))
		{
			night.SettlementId = $"masq_award:{night.NightId}";
		}

		MasqueradeBook? book = LoadBook();
		bool shouldSettle = !night.Awarded && MasqueradeRules.TryMarkSettlementAwarded(book, night.SettlementId);
		if (shouldSettle)
		{
			night.Awarded = true;
			ApplyIdempotentAwardEffects(night, theme, winner, emilyLine, haleyLine, gusLine);
		}

		MasqueradeRules.RecordHistory(book, night);
		if (book != null)
		{
			book.CurrentNight = MasqueradeRules.CloneNight(night);
		}
		_store()?.MarkDirty(MasqueradeBook.Path);
		Net?.PushNow(MasqueradeBook.Path);

		SyncStageRenderer();
		Stage.TriggerAwardCelebration();
		SpeakAwardLinesOnStage(emilyLine, haleyLine, gusLine);
		PushHostSnapshot(broadcast: true);
		OnStateChanged?.Invoke();
	}

	private void ApplyIdempotentAwardEffects(
		MasqueradeNightRecord night,
		MasqueradeThemeSpec theme,
		MasqueradeEntryRecord? winner,
		string emilyLine,
		string haleyLine,
		string gusLine)
	{
		string themeTitle = MasqueradeRules.GetThemeTitle(theme);
		string winnerName = !string.IsNullOrWhiteSpace(winner?.DisplayName)
			? winner!.DisplayName
			: Tr.Get("fashion.masquerade.defaultGuest", "参赛嘉宾");
		int winnerScore = winner?.Score ?? 90;

		// 1. 冠军与参赛农夫好感加成
		GrantMasqueradeFriendships(night, winner);

		// 2. 抓拍星落餐吧换装舞会大合影（传入真实 NPC 引用，避免 StandIn 被过滤掉）
		GameLocation? saloon = Game1.getLocationFromName(MasqueradeRules.DefaultVenue);
		List<NPC> realSubjects = CollectRealPhotoParticipants(winner);
		Vector2 focalWorld = new(_stageAnchorTile.X * 64f + 32f, (_stageAnchorTile.Y + 1) * 64f + 32f);
		string photoCaption = Tr.Get(
			"fashion.masquerade.photo.caption",
			"「{{theme}}」舞会大合影 · 冠军{{winner}}",
			("theme", themeTitle),
			("winner", winnerName));
		string photoOutfit = !string.IsNullOrWhiteSpace(winner?.OutfitSummary)
			? winner!.OutfitSummary
			: Tr.Get("fashion.masquerade.photo.outfit", "{{theme}}盛装走秀", ("theme", themeTitle));

		try
		{
			TownPhotoEntry? photo = _townPhotos?.CaptureMasqueradeGroupPhoto(saloon, focalWorld, realSubjects, themeTitle, photoCaption, photoOutfit);
			if (photo != null && !string.IsNullOrWhiteSpace(photo.PhotoKey))
			{
				night.GroupPhotoKey = photo.PhotoKey;
			}
		}
		catch (Exception ex)
		{
			_log.Warn($"换装舞会抓拍大合影出错：{ex.Message}");
		}

		// 3. 写入全镇八卦
		try
		{
			List<string> gossipNpcs = new();
			for (int i = 0; i < realSubjects.Count; i++)
			{
				if (!string.IsNullOrWhiteSpace(realSubjects[i].Name))
				{
					gossipNpcs.Add(realSubjects[i].Name);
				}
			}
			if (gossipNpcs.Count == 0)
			{
				gossipNpcs.Add("Emily");
				gossipNpcs.Add("Haley");
				gossipNpcs.Add("Gus");
			}
			string gossipText = Tr.Get(
				"fashion.masquerade.gossip.awarded",
				"今晚星落餐吧的「{{theme}}」换装舞会热闹非凡，{{winner}}以 {{score}} 分摘下最佳造型桂冠，大家还拍了张全员大合影！",
				("theme", themeTitle),
				("winner", winnerName),
				("score", winnerScore));
			_social.Gossip.AddVillageMoment(night.Day, night.Season, night.Year, gossipText, gossipText, gossipNpcs, originType: "masquerade", originId: night.NightId);
		}
		catch (Exception ex)
		{
			_log.Debug($"换装舞会写八卦跳过：{ex.Message}");
		}

		// 4. 居民群热烈刷屏
		PostMasqueradeGroupChat(emilyLine, haleyLine, gusLine);

		// 5. 全员广播横幅与欢呼音效
		string announce = Tr.Get(
			"fashion.masquerade.notice.awarded",
			"星落餐吧「{{theme}}」换装舞会揭晓！最佳造型：{{winner}}（{{score}}分），大合影已收录小镇相册！",
			("theme", themeTitle),
			("winner", winnerName),
			("score", winnerScore));
		Notices.QueueStrong(announce, Tr.Get("fashion.masquerade.title", "星落餐吧换装舞会"));
		try
		{
			Game1.playSound("yoba");
		}
		catch
		{
		}
		_fashionNet?.BroadcastNotice(new FashionNotice("masquerade", announce, night.NightId, 0, night.SettlementId, "yoba"));
	}

	private void GrantMasqueradeFriendships(MasqueradeNightRecord night, MasqueradeEntryRecord? winner)
	{
		for (int i = 0; i < night.Entries.Count; i++)
		{
			MasqueradeEntryRecord entry = night.Entries[i];
			if (!entry.IsFarmer || entry.FarmerId == 0)
			{
				continue;
			}
			Farmer? farmer = Game1.GetPlayer(entry.FarmerId, onlyOnline: true);
			if (farmer == null)
			{
				continue;
			}
			bool isWinner = winner != null && string.Equals(entry.ActorId, winner.ActorId, StringComparison.OrdinalIgnoreCase);
			int judgeBonus = isWinner ? MasqueradeRules.WinnerFriendshipBonus : MasqueradeRules.ParticipantFriendshipBonus;
			for (int j = 0; j < MasqueradeRules.JudgeNpcs.Length; j++)
			{
				Relationships.ChangeFriendship(farmer, MasqueradeRules.JudgeNpcs[j], judgeBonus);
			}
			if (isWinner)
			{
				for (int k = 0; k < _stageClones.Count; k++)
				{
					string npcName = _stageClones[k].NpcName;
					if (!IsJudgeNpc(npcName))
					{
						Relationships.ChangeFriendship(farmer, npcName, 35);
					}
				}
			}
		}
	}

	private void PostMasqueradeGroupChat(string emilyLine, string haleyLine, string gusLine)
	{
		if (_residents == null || _residents.IsBusy)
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
			HashSet<string> memberSet = new(StringComparer.OrdinalIgnoreCase);
			for (int i = 0; i < members.Count; i++)
			{
				if (!string.IsNullOrWhiteSpace(members[i]?.Name))
				{
					memberSet.Add(members[i].Name);
				}
			}
			List<GroupLine> lines = new(3);
			if (memberSet.Contains("Emily") && !string.IsNullOrWhiteSpace(emilyLine))
			{
				lines.Add(new GroupLine("Emily", emilyLine, "happy"));
			}
			if (memberSet.Contains("Haley") && !string.IsNullOrWhiteSpace(haleyLine))
			{
				lines.Add(new GroupLine("Haley", haleyLine, "happy"));
			}
			if (memberSet.Contains("Gus") && !string.IsNullOrWhiteSpace(gusLine))
			{
				lines.Add(new GroupLine("Gus", gusLine, "happy"));
			}
			if (lines.Count > 0)
			{
				_residents.PostScripted(lines);
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"换装舞会居民群刷屏跳过：{ex.Message}");
		}
	}

	// ================= 快照导出 / 远端应用 / 横幅 DTO =================

	/// <summary>向房主轻量总快照导出当前舞会状态（严禁写入大型对象）。</summary>
	public void ExportToHostSnapshot(FashionStateSnapshot snap)
	{
		if (snap == null)
		{
			return;
		}
		snap.CurfewCleared = _curfewClearedToday;
		if (!_isLive || _currentNight == null || _curfewClearedToday)
		{
			snap.MasqueradeActive = false;
			snap.MasqueradeThemeId = _isTonightScheduled ? _tonightTheme.Id : "";
			snap.MasqueradeTheme = _isTonightScheduled ? MasqueradeRules.GetThemeTitle(_tonightTheme) : "";
			snap.MasqueradeVenue = MasqueradeRules.DefaultVenue;
			snap.MasqueradeAnchorX = _stageAnchorTile.X > 0 ? _stageAnchorTile.X : MasqueradeRules.DefaultAnchorX;
			snap.MasqueradeAnchorY = _stageAnchorTile.Y > 0 ? _stageAnchorTile.Y : MasqueradeRules.DefaultAnchorY;
			snap.MasqueradePhase = _isTonightScheduled && !_curfewClearedToday ? MasqueradePhase.Scheduled : MasqueradePhase.Closed;
			snap.MasqueradeActors = new List<MasqueradeActorDto>();
			snap.MasqueradeActiveJudges = new List<string>();
			snap.MasqueradeScores = new List<MasqueradeScoreDto>();
			return;
		}

		snap.MasqueradeActive = MasqueradePhase.IsLivePhase(_currentNight.Phase);
		snap.MasqueradeThemeId = _currentNight.ThemeId ?? "";
		snap.MasqueradeTheme = !string.IsNullOrWhiteSpace(_currentNight.ThemeTitle)
			? _currentNight.ThemeTitle
			: MasqueradeRules.GetThemeTitle(ResolveNightTheme(_currentNight));
		snap.MasqueradeVenue = _currentNight.Venue;
		snap.MasqueradeAnchorX = _currentNight.AnchorX;
		snap.MasqueradeAnchorY = _currentNight.AnchorY;
		snap.MasqueradePhase = _currentNight.Phase;

		List<MasqueradeEntryRecord> rankedSnapshot = MasqueradeRules.RankEntries(MasqueradeRules.CloneNight(_currentNight).Entries);
		List<MasqueradeActorDto> actors = new(_currentNight.Entries.Count);
		for (int i = 0; i < _currentNight.Entries.Count; i++)
		{
			MasqueradeEntryRecord e = _currentNight.Entries[i];
			actors.Add(new MasqueradeActorDto
			{
				ActorId = e.ActorId,
				DisplayName = e.DisplayName,
				IsFarmer = e.IsFarmer,
				FarmerId = e.FarmerId,
				OutfitSummary = e.OutfitSummary,
				HatId = e.HatId,
				ShirtId = e.ShirtId,
				ShirtName = e.ShirtName,
				ShirtColorHex = e.ShirtColorHex,
				PantsId = e.PantsId,
				PantsName = e.PantsName,
				PantsColorHex = e.PantsColorHex,
				QueueOrder = e.QueueOrder
			});
		}

		List<MasqueradeScoreDto> scores = new(rankedSnapshot.Count);
		for (int i = 0; i < rankedSnapshot.Count; i++)
		{
			MasqueradeEntryRecord e = rankedSnapshot[i];
			if (e.Score > 0 || _currentNight.Phase == MasqueradePhase.Awarded)
			{
				scores.Add(new MasqueradeScoreDto
				{
					ActorId = e.ActorId,
					DisplayName = e.DisplayName,
					IsFarmer = e.IsFarmer,
					FarmerId = e.FarmerId,
					Score = e.Score,
					Rank = e.Rank,
					JudgeComment = e.JudgeComment
				});
			}
		}
		snap.MasqueradeActors = actors;
		snap.MasqueradeActiveJudges = IsLive ? new List<string>(_activeStageJudges) : new List<string>();
		snap.MasqueradeScores = scores;
	}

	/// <summary>客机应用房主下发的轻量快照，仅同步舞台渲染与 UI 状态，绝不在客机创建本地替身。</summary>
	public void ApplyRemoteSnapshot(FashionStateSnapshot? snap)
	{
		if (snap == null || IsHostAuthority)
		{
			return;
		}
		if (!IsEnabled)
		{
			ForceCleanupAll();
			return;
		}
		_remoteCurfewCleared = snap.CurfewCleared;
		_remotePhase = MasqueradePhase.Normalize(snap.MasqueradePhase);
		_remoteLive = snap.MasqueradeActive && !snap.CurfewCleared && MasqueradePhase.IsLivePhase(_remotePhase);
		_remoteThemeId = (snap.MasqueradeThemeId ?? "").Trim();
		MasqueradeThemeSpec? matchedTheme = MasqueradeRules.FindTheme(_remoteThemeId)
			?? MasqueradeRules.FindTheme(snap.MasqueradeTheme);
		_remoteThemeTitle = matchedTheme != null
			? MasqueradeRules.GetThemeTitle(matchedTheme)
			: (snap.MasqueradeTheme ?? "");
		_remoteVenue = string.IsNullOrWhiteSpace(snap.MasqueradeVenue) ? MasqueradeRules.DefaultVenue : snap.MasqueradeVenue;
		_remoteAnchorTile = snap.MasqueradeAnchorX > 0 && snap.MasqueradeAnchorY > 0
			? new Point(snap.MasqueradeAnchorX, snap.MasqueradeAnchorY)
			: new Point(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY);

		_remoteActors.Clear();
		if (snap.MasqueradeActors != null)
		{
			_remoteActors.AddRange(snap.MasqueradeActors);
		}
		_remoteScores.Clear();
		if (snap.MasqueradeScores != null)
		{
			_remoteScores.AddRange(snap.MasqueradeScores);
		}

		if (snap.CurfewCleared || !_remoteLive)
		{
			Stage.ClearAll();
			InvokeClearVisualOutfits();
		}
		else
		{
			string effectiveThemeId = matchedTheme?.Id ?? _remoteThemeId;
			Stage.SyncStage(true, _remoteVenue, _remoteAnchorTile, _remotePhase, effectiveThemeId);
			InvokeVisualOutfits(BuildRemoteMasqueradeOutfits(effectiveThemeId, snap.MasqueradeActors, snap.MasqueradeActiveJudges));
		}
		OnStateChanged?.Invoke();
	}

	/// <summary>返回供 UI 横幅与手机应用直接展示的只读 <see cref="MasqueradeBannerDto"/>。</summary>
	public MasqueradeBannerDto GetBannerDto()
	{
		if (!Context.IsWorldReady || !IsEnabled)
		{
			return MasqueradeBannerDto.Empty;
		}

		string venueLabel = Tr.Get("fashion.masquerade.venue.saloon", "星落餐吧");
		if (IsLive)
		{
			string phase = EffectivePhase();
			string themeTitle = EffectiveThemeTitle();
			IReadOnlyList<MasqueradeScoreDto> leaderboard = BuildCurrentLeaderboard();
			bool canEnter = MasqueradePhase.CanAcceptEntries(phase) && (_fashionNet?.CanCoopFashion ?? Context.IsOnHostComputer);
			bool entered = IsCurrentFarmerEntered();

			string winnerSummary = "";
			if (phase == MasqueradePhase.Awarded && leaderboard.Count > 0)
			{
				winnerSummary = Tr.Get(
					"fashion.masquerade.banner.winner",
					"今晚冠军：{{winner}}（{{score}}分）",
					("winner", leaderboard[0].DisplayName),
					("score", leaderboard[0].Score));
			}

			int participantCount = EffectiveEntrantCount();
			string statusLine = phase switch
			{
				MasqueradePhase.Judging => Tr.Get("fashion.masquerade.banner.judging", "艾米丽、海莉与格斯正在合议今晚的走秀得分……"),
				MasqueradePhase.Awarded => !string.IsNullOrWhiteSpace(winnerSummary)
					? winnerSummary
					: Tr.Get("fashion.masquerade.banner.awarded", "本场换装舞会已揭晓结果，大合影已入册小镇相册！"),
				_ => Tr.Get(
					"fashion.masquerade.banner.live",
					"已有 {{count}} 位嘉宾登台走秀，前往星落餐吧 T 台一起 PK！",
					("count", participantCount))
			};

			string actionLabel = canEnter
				? (entered
					? Tr.Get("fashion.masquerade.action.update", "更新走秀穿搭")
					: Tr.Get("fashion.masquerade.action.enter", "参加走秀 PK"))
				: Tr.Get("fashion.masquerade.action.view", "查看评分榜");

			return new MasqueradeBannerDto
			{
				IsLive = true,
				IsTonight = true,
				ThemeTitle = themeTitle,
				PhaseLabel = MasqueradeRules.GetPhaseLabel(phase),
				VenueLabel = venueLabel,
				StatusLine = statusLine,
				ActionLabel = actionLabel,
				CanEnterRunway = canEnter,
				WinnerSummary = winnerSummary,
				Leaderboard = leaderboard
			};
		}

		if (IsTonight && Game1.timeOfDay < MasqueradeRules.EndTime)
		{
			return new MasqueradeBannerDto
			{
				IsLive = false,
				IsTonight = true,
				ThemeTitle = MasqueradeRules.GetThemeTitle(_tonightTheme),
				PhaseLabel = MasqueradeRules.GetPhaseLabel(MasqueradePhase.Scheduled),
				VenueLabel = venueLabel,
				StatusLine = MasqueradeRules.GetThemeHint(_tonightTheme),
				ActionLabel = Tr.Get("fashion.masquerade.action.tonight", "今晚 19:00 见"),
				CanEnterRunway = false,
				WinnerSummary = "",
				Leaderboard = Array.Empty<MasqueradeScoreDto>()
			};
		}

		return MasqueradeBannerDto.Empty;
	}

	// ================= 实机调试命令入口 =================

	/// <summary>支持 <c>start [theme]</c> / <c>enter</c> / <c>judge</c> / <c>end</c> / <c>status</c>。</summary>
	public string TriggerDebugCommand(string[] args)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return Tr.Get("fashion.masquerade.debug.noSave", "请先进入存档后再执行换装舞会调试命令。");
		}
		if (!IsEnabled)
		{
			return Tr.Get("fashion.masquerade.debug.disabled", "小镇风尚或换装舞会开关当前未开启。");
		}

		string sub = args != null && args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status";
		switch (sub)
		{
			case "start":
			{
				if (!Context.IsMainPlayer)
				{
					return Tr.Get("fashion.masquerade.debug.hostOnly", "仅房主可执行开场/评判/散场调试命令。");
				}
				string? themeQuery = args!.Length > 1 ? args[1] : null;
				MasqueradeThemeSpec? overrideTheme = MasqueradeRules.FindTheme(themeQuery);
				bool ok = StartMasqueradeNow(overrideTheme, isDebug: true);
				return ok
					? Tr.Get(
						"fashion.masquerade.debug.started",
						"已开场星落餐吧换装舞会「{{theme}}」（锚点 {{x}},{{y}}，替身 {{clones}} 人，初始参赛 {{entries}} 人）。",
						("theme", _currentNight?.ThemeTitle ?? ""),
						("x", _stageAnchorTile.X),
						("y", _stageAnchorTile.Y),
						("clones", _stageClones.Count),
						("entries", _currentNight?.Entries.Count ?? 0))
					: Tr.Get("fashion.masquerade.debug.startFailed", "换装舞会启动失败，请确认星落餐吧场景已就绪。");
			}
			case "enter":
			{
				string replyText = "";
				bool ok = RequestEnterRunway(r => replyText = r.Message);
				return !string.IsNullOrWhiteSpace(replyText)
					? replyText
					: (ok ? Tr.Get("fashion.masquerade.debug.enterSent", "已提交走秀登台请求。") : Tr.Get("fashion.masquerade.debug.enterFailed", "走秀登台请求失败。"));
			}
			case "judge":
			{
				if (!Context.IsMainPlayer)
				{
					return Tr.Get("fashion.masquerade.debug.hostOnly", "仅房主可执行开场/评判/散场调试命令。");
				}
				bool ok = TriggerJudgingNow();
				return ok
					? Tr.Get("fashion.masquerade.debug.judging", "已触发三位评委打分与颁奖合影流程。")
					: Tr.Get("fashion.masquerade.debug.judgeFailed", "当前不在可评判的舞会阶段。");
			}
			case "end":
			{
				if (!Context.IsMainPlayer)
				{
					return Tr.Get("fashion.masquerade.debug.hostOnly", "仅房主可执行开场/评判/散场调试命令。");
				}
				ConcludeMasquerade(cancelled: false);
				return Tr.Get("fashion.masquerade.debug.ended", "已结束换装舞会并清理全部替身、NpcBusy 与舞台灯光。");
			}
			default:
			{
				return $"live={IsLive}, tonight={IsTonight}, phase={EffectivePhase()}, theme={EffectiveThemeTitle()}, anchor=({EffectiveAnchorTile().X},{EffectiveAnchorTile().Y}), clones={_stageClones.Count}, entries={EffectiveEntrantCount()}, particles={Stage.ActiveParticleCount}, curfew={_curfewClearedToday}";
			}
		}
	}

	// ================= 评委合并 JSON 提示词与解析 =================

	private static (string System, string User) BuildMergedJudgePrompt(
		string language,
		MasqueradeThemeSpec theme,
		IReadOnlyList<MasqueradeEntryRecord> entries)
	{
		StringBuilder sb = new(512);
		sb.AppendLine($"Theme: {theme.Id} ({MasqueradeRules.GetThemeTitle(theme)})");
		sb.AppendLine($"Hint: {MasqueradeRules.GetThemeHint(theme)}");
		sb.AppendLine("Contestants:");
		for (int i = 0; i < entries.Count; i++)
		{
			MasqueradeEntryRecord e = entries[i];
			sb.AppendLine($"- actor_id=\"{e.ActorId}\", name=\"{e.DisplayName}\", role={(e.IsFarmer ? "farmer" : "villager")}, outfit=\"{e.OutfitSummary}\", baseline_score={e.Score}");
		}
		sb.AppendLine("Return ONLY a valid JSON object: {\"emily_line\":\"...\",\"haley_line\":\"...\",\"gus_line\":\"...\",\"scores\":[{\"actor_id\":\"...\",\"score\":88,\"comment\":\"...\"}]}");

		string sys = $"You roleplay the 3 judges of Stardew Valley's Stardrop Saloon Masquerade Ball: Emily (warm bohemian designer), Haley (sharp fashion photographer), and Gus (jolly tavern host). Reply strictly in {language} as ONE valid JSON object with no markdown fences and no emojis. Score every contestant between 60 and 99 (consistent with how well their outfit fits the theme), give each a lively 15-45 char judge comment prefixed by one judge's name, and write short celebratory lines for emily_line, haley_line, and gus_line (18-55 chars each).";
		return (sys, sb.ToString());
	}

	private static void TryMergeJudgeJson(
		string raw,
		Dictionary<string, (int Score, string Comment)> target,
		ref string emilyLine,
		ref string haleyLine,
		ref string gusLine)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return;
		}
		string trimmed = raw.Trim();
		int start = trimmed.IndexOf('{');
		int end = trimmed.LastIndexOf('}');
		if (start < 0 || end <= start)
		{
			return;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(trimmed.Substring(start, end - start + 1));
			if (doc.RootElement.ValueKind != JsonValueKind.Object)
			{
				return;
			}
			foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
			{
				if (prop.Value.ValueKind == JsonValueKind.String)
				{
					string val = CleanSingleLine(prop.Value.GetString(), 72);
					if (val.Length < 4)
					{
						continue;
					}
					if (prop.Name.Equals("emily_line", StringComparison.OrdinalIgnoreCase))
					{
						emilyLine = val;
					}
					else if (prop.Name.Equals("haley_line", StringComparison.OrdinalIgnoreCase))
					{
						haleyLine = val;
					}
					else if (prop.Name.Equals("gus_line", StringComparison.OrdinalIgnoreCase))
					{
						gusLine = val;
					}
				}
				else if (prop.Name.Equals("scores", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
				{
					foreach (JsonElement elem in prop.Value.EnumerateArray())
					{
						if (elem.ValueKind != JsonValueKind.Object)
						{
							continue;
						}
						string actorId = "";
						int parsedScore = -1;
						string comment = "";
						foreach (JsonProperty f in elem.EnumerateObject())
						{
							if (f.Name.Equals("actor_id", StringComparison.OrdinalIgnoreCase) && f.Value.ValueKind == JsonValueKind.String)
							{
								actorId = (f.Value.GetString() ?? "").Trim();
							}
							else if (f.Name.Equals("score", StringComparison.OrdinalIgnoreCase) && f.Value.ValueKind == JsonValueKind.Number && f.Value.TryGetInt32(out int s))
							{
								parsedScore = Math.Clamp(s, MasqueradeRules.MinScore, MasqueradeRules.MaxScore);
							}
							else if (f.Name.Equals("comment", StringComparison.OrdinalIgnoreCase) && f.Value.ValueKind == JsonValueKind.String)
							{
								comment = CleanSingleLine(f.Value.GetString(), 88);
							}
						}
						if (!string.IsNullOrWhiteSpace(actorId) && target.TryGetValue(actorId, out (int Score, string Comment) existing))
						{
							int finalScore = parsedScore >= MasqueradeRules.MinScore ? parsedScore : existing.Score;
							string finalComment = comment.Length >= 4 ? comment : existing.Comment;
							target[actorId] = (finalScore, finalComment);
						}
					}
				}
			}
		}
		catch
		{
			// JSON 解析失败时保留离线兜底评分与评语。
		}
	}

	private static string CleanSingleLine(string? raw, int maxChars)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim().Trim('"', '“', '”');
		return cleaned.Length <= maxChars ? cleaned : TextTools.Truncate(cleaned, maxChars);
	}
}
