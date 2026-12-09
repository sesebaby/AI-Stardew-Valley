using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Messenger;
using AISV.Core.Persona;
using AISV.Core.Romance;
using AISV.Core.Social;
using AISV.Core.Social.Personality;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Awareness;
using AISV.Game.Dialogue;
using AISV.Game.Messenger;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.TerrainFeatures;

namespace AISV.Game.Outings;

/// <summary>反向求婚回复提交结果。</summary>
public readonly record struct ProposalReplyOutcome(bool Handled, bool NeedsSecondaryConfirm, ProposalIntent Intent, string NpcLine);

/// <summary>
/// 三幕式正式约会、14 天记忆简报、博物馆真实藏品联动、拍立得抓拍与 AI 反向求婚/修罗场调度服务。
/// 严格在主线程修改游戏状态与 NpcBusy 租约，AI 请求通过 Task.Run + MainThread.Run + CancellationTokenSource 异步推进。
/// </summary>
public sealed partial class FormalDateService : IDisposable
{
	public const string FormalDateOwner = "formal_date";

	private const int RecentRecallDays = 14;
	private const int SpotSearchRadius = 12;

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly IAiSender _ai;
	private readonly Func<string> _language;
	private readonly Relationships _relationships;
	private readonly NpcDirectory _npcs;
	private readonly ILog _log;

	private CancellationTokenSource? _turnCts;
	private Task? _inFlightTurn;
	private bool _turnPending;
	private FormalVenueId? _proposalVenue;
	private bool _curfewWrapping;
	private int _lastNaturalProposalDay = -1;
	private string? _pendingPostDateProposalNpc;
	private GameLocation? _witnessOrigLoc;
	private Point _witnessOrigTile;
	private int _witnessOrigFacing;

	public FormalDateService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		IAiSender ai,
		Func<string> language,
		Relationships relationships,
		NpcDirectory npcs,
		string modDirectory,
		ILog log,
		PolaroidCapture? capture = null)
	{
		_config = config;
		_store = store;
		_ai = ai;
		_language = language;
		_relationships = relationships;
		_npcs = npcs;
		_log = log;
		Capture = capture ?? new PolaroidCapture(modDirectory, log);
	}

	public PolaroidCapture Capture { get; }
	public SocialSystem? Social { get; set; }
	public MessengerService? Messenger { get; set; }
	public RelationshipStates? RelationshipStates { get; set; }

	public FormalDateSession? ActiveDate { get; private set; }
	public FormalVenueId ActiveVenue => ActiveDate?.Venue ?? _proposalVenue ?? (PartnerNpc != null ? CurrentVenueOrDefault(PartnerNpc) : FormalVenueId.BeachSunset);
	public ProposalBranch ActiveBranch { get; private set; } = ProposalBranch.Sweet;
	public bool IsProposalSession { get; private set; }
	public NPC? PartnerNpc { get; private set; }
	public NPC? ThirdPartyWitness { get; private set; }
	public Vector2 SceneCenterWorld { get; private set; }
	public Point PartnerOrigTile { get; private set; }
	public int PartnerOrigFacing { get; private set; }
	public GameLocation? PartnerOrigLoc { get; private set; }
	public ReverseProposalAiScript? ActiveProposalScript { get; private set; }
	public bool IsPendingSecondaryConfirm { get; private set; }
	public string PendingConfirmPlayerText { get; private set; } = "";
	public bool IsAwaitingAiTurn => _turnPending || (_inFlightTurn != null && !_inFlightTurn.IsCompleted);

	public event Action<PolaroidEntry, Texture2D?>? OnPolaroidCaptured;
	public event Action<FormalDateSession>? OnSessionUpdated;
	public event Action<string>? OnShowHudToast;
	public event Action<ReverseProposalAiScript, ProposalBranch, NPC?>? OnProposalUpdated;

	// ================= 前置条件与记忆简报 =================

	public bool CanStartFormalDate(NPC? npc, FormalVenueId venue, out string reason)
	{
		reason = "";
		if (!Context.IsWorldReady || Game1.player == null || npc == null)
		{
			reason = Tr.Get("date.block.notReady", "存档尚未就绪，暂时无法开始约会。");
			return false;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn)
		{
			reason = Tr.Get("date.block.disabled", "正式约会功能未开启。");
			return false;
		}
		if (ActiveDate != null || IsProposalSession)
		{
			reason = Tr.Get("date.block.inProgress", "已经有一场正式约会在进行中。");
			return false;
		}
		if (Game1.eventUp || Game1.currentLocation?.currentEvent != null)
		{
			reason = Tr.Get("date.block.eventActive", "当前有剧情事件正在进行，稍后再试。");
			return false;
		}
		if (IsAiDialogueUnavailable(cfg))
		{
			reason = Tr.Get("date.block.aiUnavailable", "AI 对话服务当前不可用，请先检查连接设置。");
			return false;
		}
		if (FormalDateRules.ShouldAutoWrap(Game1.timeOfDay) || !FormalDateRules.CanStartAtTime(Game1.timeOfDay))
		{
			reason = Tr.Get("date.block.curfew", "夜深了，今天已经错过约会的出发时间。");
			return false;
		}
		if (NpcBusy.IsStandIn(npc) || npc.IsInvisible || !npc.IsVillager || !npc.CanSocialize)
		{
			reason = Tr.Get("date.block.invalidNpc", "当前无法与这位角色安排正式约会。");
			return false;
		}
		if (!IsAdultRomanceEligible(npc, out _, out reason))
		{
			return false;
		}
		if (NpcBusy.IsHeld(npc.Name) && !NpcBusy.IsHeld(npc.Name, FormalDateOwner) && NpcBusy.PriorityOf(npc.Name) >= NpcBusyPriority.FormalDate)
		{
			reason = Tr.Get("date.block.npcBusy", "{{name}}现在正忙着别的重要事情。", ("name", _npcs.Names.Display(npc.Name)));
			return false;
		}
		int today = GameState.Today.TotalDays;
		DateProgressRecord progress = PolaroidBook.GetOrCreateProgress(LoadArchive(), npc.Name);
		if (FormalDateRules.IsOnCooldown(progress.LastFormalDateDay, today))
		{
			int left = FormalDateRules.CooldownDaysRemaining(progress.LastFormalDateDay, today);
			reason = Tr.Get("date.block.cooldown", "和{{name}}的正式约会还在冷却中（剩余 {{days}} 天）。", ("name", _npcs.Names.Display(npc.Name)), ("days", left));
			return false;
		}
		if (venue == FormalVenueId.RainyMuseum && !Game1.isRaining && GetDonatedMuseumArtifacts(4).Count == 0)
		{
			reason = Tr.Get("date.block.museumClosed", "今天没下雨且博物馆暂无捐赠藏品，换个约会地点吧。");
			return false;
		}
		if (venue == FormalVenueId.IslandGetaway && !(Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") ?? false))
		{
			reason = Tr.Get("date.block.islandLocked", "通往姜岛的船尚未修好，暂不能去姜岛度假。");
			return false;
		}
		if (Game1.getLocationFromName(FormalDateRules.VenueLocationId(venue)) == null)
		{
			reason = Tr.Get("date.block.noLocation", "找不到对应的约会场景地点。");
			return false;
		}
		return true;
	}

	// ================= 启动与三幕推进 =================

	public bool StartFormalDate(NPC npc, FormalVenueId venue, out string reason)
	{
		if (!CanStartFormalDate(npc, venue, out reason))
		{
			return false;
		}
		string locId = FormalDateRules.VenueLocationId(venue);
		GameLocation? targetLoc = Game1.getLocationFromName(locId);
		if (targetLoc == null)
		{
			reason = Tr.Get("date.block.noLocation", "找不到对应的约会场景地点。");
			return false;
		}
		if (!TryFindSpot(targetLoc, GetVenueAnchorTile(venue, targetLoc), out Point playerTile, out Point partnerTile))
		{
			reason = Tr.Get("date.block.noSpot", "当前约会地点空间不足，无法安全站位。");
			return false;
		}
		if (!NpcBusy.TryHold(npc.Name, FormalDateOwner, NpcBusyPriority.FormalDate, ForcePreemptCleanup))
		{
			reason = Tr.Get("date.block.npcBusy", "{{name}}现在正忙着别的重要事情。", ("name", _npcs.Names.Display(npc.Name)));
			return false;
		}

		SavePartnerOrigin(npc);
		IsProposalSession = false;
		ActiveBranch = ProposalBranch.Sweet;
		ActiveProposalScript = null;
		IsPendingSecondaryConfirm = false;
		PendingConfirmPlayerText = "";
		_curfewWrapping = false;

		PositionCoupleAtScene(targetLoc, locId, npc, playerTile, partnerTile);

		GameDate today = GameState.Today;
		string npcDisplay = _npcs.Names.Display(npc.Name);
		ActiveDate = new FormalDateSession
		{
			SessionId = $"fdate_{npc.Name}_{today.TotalDays}_{Guid.NewGuid().ToString("N")[..6]}",
			NpcName = npc.Name,
			NpcDisplay = npcDisplay,
			Venue = venue,
			Act = DateAct.Icebreaker,
			Score = FormalDateRules.InitialScore,
			MemoryBrief = Build14DayMemoryBrief(npc.Name, npcDisplay, venue, today.TotalDays),
			StartTimeOfDay = Game1.timeOfDay,
			Day = today.Day,
			Season = today.Season,
			Year = today.Year
		};
		OnFormalDateStartedDressHook(npc, venue, ActiveDate);

		OnSessionUpdated?.Invoke(ActiveDate);
		_log.Info($"正式约会开始：{npcDisplay} @ {locId}（{venue}）。");
		return true;
	}

	public bool SubmitTurn(string? playerInput)
	{
		if (ActiveDate == null || IsAwaitingAiTurn || ActiveDate.Act == DateAct.Completed)
		{
			return false;
		}

		FormalDateSession session = ActiveDate;
		string sessionId = session.SessionId;
		int actNum = (int)session.Act + 1;
		string cleanInput = playerInput?.Trim() ?? "";
		string userPrompt = FormalDateRules.BuildActPrompt(session, cleanInput, _language());
		string systemPrompt = BuildSystemPrompt(session.NpcName, session.NpcDisplay);

		ResetCts();
		_turnPending = true;
		CancellationToken ct = _turnCts!.Token;
		_inFlightTurn = Task.Run(async () =>
		{
			string? rawJson = null;
			try
			{
				AiResult res = await _ai.SendAsync(new ChatRequest("formal_date", systemPrompt, userPrompt, 500, 0.75), ct).ConfigureAwait(false);
				if (res.Ok)
				{
					rawJson = res.Text;
				}
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex)
			{
				_log.Warn($"正式约会第 {actNum} 幕 AI 请求异常，切换兜底台词：{ex.Message}");
			}
			if (!ct.IsCancellationRequested)
			{
				MainThread.Run(() => ApplyActOutcome(sessionId, rawJson, cleanInput, ct));
			}
		}, ct);
		return true;
	}

	// ================= 反向求婚与修罗场 =================

	public void CheckMorningPreProposalSms()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || Game1.player == null)
		{
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn || !cfg.ReverseProposalOn || Messenger == null)
		{
			return;
		}
		Farmer player = Game1.player;
		bool alreadyCommitted = !string.IsNullOrWhiteSpace(player.spouse) || player.isEngaged() || player.hasCurrentOrPendingRoommate();
		if (alreadyCommitted)
		{
			return;
		}

		int today = GameState.Today.TotalDays;
		PolaroidArchiveData archive = LoadArchive();
		bool islandUnlocked = Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") == true;
		List<string> candidates = player.friendshipData.Keys
			.Where(n => !string.IsNullOrWhiteSpace(n) && _npcs.IsEnabled(n))
			.OrderByDescending(n => _relationships.EffectiveHearts(n))
			.ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
			.ToList();

		foreach (string name in candidates)
		{
			NPC? npc = GameState.FindNpc(name);
			if (npc == null || NpcBusy.IsStandIn(npc) || npc.IsInvisible || !MessengerRules.HasPhone(name) || !player.friendshipData.TryGetValue(name, out Friendship? f))
			{
				continue;
			}
			if (!IsAdultRomanceEligible(npc, out string personality, out _) || IsNpcCommittedToAnyFarmer(name))
			{
				continue;
			}
			DateProgressRecord progress = PolaroidBook.GetOrCreateProgress(archive, name);
			if (progress.PreProposalSmsSentDay > 0 && today - progress.PreProposalSmsSentDay < FormalDateRules.CooldownDays)
			{
				continue;
			}
			ReverseProposalSituation sit = new ReverseProposalSituation
			{
				NpcName = name,
				Age = npc.Age,
				Datable = npc.datable.Value,
				Personality = personality,
				RoommateMarriage = f.RoommateMarriage,
				ReverseProposalEnabled = cfg.ReverseProposalOn,
				Hearts = _relationships.EffectiveHearts(name),
				Status = f.IsDating() ? "dating" : f.Status.ToString().ToLowerInvariant(),
				PlayerAlreadyEngagedOrMarried = alreadyCommitted,
				ADateCount = progress.ADateCount,
				AlreadyProposed = progress.ReverseProposalDone
			};
			if (!ReverseProposalRules.CanTriggerReverseProposal(sit))
			{
				continue;
			}
			PersonalityArchetype arch = ReverseProposalRules.InferArchetype(name, personality);
			FormalVenueId venue = ReverseProposalRules.SelectVenueForArchetype(arch, islandUnlocked, Game1.isRaining);
			string sms = ReverseProposalRules.BuildPreProposalSms(_npcs.Names.Display(name), arch, venue);
			if (Messenger.RecordTextedFirst(name, sms, TextKind.SmallTalk))
			{
				Messenger.Arrived(name, sms);
				progress.PreProposalSmsSentDay = today;
				MarkArchiveDirty();
				_log.Info($"反向求婚前夜预告短信已发送：{name}（{venue}）。");
				break;
			}
		}
	}

	public bool CanReversePropose(NPC? npc, bool forceShuraba = false) => CanReversePropose(npc, forceShuraba, out _);

	private bool CanReversePropose(NPC? npc, bool forceShuraba, out string personality)
	{
		personality = "";
		if (!Context.IsWorldReady || Game1.player == null || npc == null || IsProposalSession || ActiveDate != null)
		{
			return false;
		}
		if (Game1.eventUp || Game1.currentLocation?.currentEvent != null)
		{
			return false;
		}
		if (NpcBusy.IsStandIn(npc) || npc.IsInvisible || !npc.IsVillager || !npc.CanSocialize || !_npcs.IsEnabled(npc.Name))
		{
			return false;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn || (!cfg.ReverseProposalOn && !forceShuraba))
		{
			return false;
		}
		Farmer player = Game1.player;
		if (!string.IsNullOrWhiteSpace(player.spouse) || player.isEngaged() || player.hasCurrentOrPendingRoommate())
		{
			return false;
		}
		if (!IsAdultRomanceEligible(npc, out personality, out _) || IsNpcCommittedToAnyFarmer(npc.Name))
		{
			return false;
		}
		if (!forceShuraba)
		{
			PolaroidArchiveData archive = LoadArchive();
			DateProgressRecord progress = PolaroidBook.GetOrCreateProgress(archive, npc.Name);
			player.friendshipData.TryGetValue(npc.Name, out Friendship? f);
			ReverseProposalSituation sit = new ReverseProposalSituation
			{
				NpcName = npc.Name,
				Age = npc.Age,
				Datable = npc.datable.Value,
				Personality = personality,
				RoommateMarriage = f?.RoommateMarriage ?? false,
				ReverseProposalEnabled = cfg.ReverseProposalOn,
				Hearts = _relationships.EffectiveHearts(npc.Name),
				Status = f == null ? "none" : f.IsDating() ? "dating" : f.Status.ToString().ToLowerInvariant(),
				PlayerAlreadyEngagedOrMarried = false,
				ADateCount = progress.ADateCount,
				AlreadyProposed = progress.ReverseProposalDone
			};
			if (!ReverseProposalRules.CanTriggerReverseProposal(sit))
			{
				return false;
			}
		}
		return true;
	}

	public bool StartReverseProposal(NPC npc, bool forceShuraba = false, string? thirdPartyNpc = null)
	{
		if (!CanReversePropose(npc, forceShuraba, out string personality))
		{
			return false;
		}
		ModConfig cfg = _config();
		Farmer player = Game1.player;
		if (!NpcBusy.TryHold(npc.Name, FormalDateOwner, NpcBusyPriority.FormalDate, ForcePreemptCleanup))
		{
			return false;
		}

		PersonalityArchetype arch = ReverseProposalRules.InferArchetype(npc.Name, personality);
		bool islandUnlocked = Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") == true;
		FormalVenueId venue = ReverseProposalRules.SelectVenueForArchetype(arch, islandUnlocked, Game1.isRaining);
		string locId = FormalDateRules.VenueLocationId(venue);
		GameLocation? targetLoc = Game1.getLocationFromName(locId);
		if (targetLoc == null || !TryFindSpot(targetLoc, GetVenueAnchorTile(venue, targetLoc), out Point playerTile, out Point partnerTile))
		{
			NpcBusy.Release(npc.Name, FormalDateOwner);
			return false;
		}

		SavePartnerOrigin(npc);
		PositionCoupleAtScene(targetLoc, locId, npc, playerTile, partnerTile);

		int otherDatingCount = CountOtherDatingPartners(player, npc.Name);
		bool caughtCheating = player.mailReceived.Contains("CaughtCheating") || forceShuraba;
		int effectiveOthers = forceShuraba ? Math.Max(1, otherDatingCount) : otherDatingCount;
		int seed = unchecked((int)Game1.uniqueIDForThisGame + GameState.Today.TotalDays * 37 + Game1.timeOfDay);
		ShurabaOutcome shuraba = ReverseProposalRules.EvaluateShurabaBranch(effectiveOthers, caughtCheating, seed, cfg.ShurabaWalkInOn || forceShuraba);

		ActiveBranch = shuraba.Branch;
		IsProposalSession = true;
		_proposalVenue = venue;
		OnProposalStartedDressHook(npc, venue);
		IsPendingSecondaryConfirm = false;
		PendingConfirmPlayerText = "";
		_curfewWrapping = false;

		NPC? witness = !string.IsNullOrWhiteSpace(thirdPartyNpc)
			? GameState.FindNpc(thirdPartyNpc.Trim())
			: (shuraba.HasThirdPartyWalkIn || (forceShuraba && shuraba.Branch != ProposalBranch.Sweet))
				? PickThirdPartyWitness(player, npc.Name)
				: null;
		if (witness != null && !string.Equals(witness.Name, npc.Name, StringComparison.OrdinalIgnoreCase))
		{
			SetupWitnessAtScene(targetLoc, locId, witness, playerTile, partnerTile);
		}

		string npcDisplay = _npcs.Names.Display(npc.Name);
		string? witnessDisplay = ThirdPartyWitness != null ? _npcs.Names.Display(ThirdPartyWitness.Name) : null;
		string brief = Build14DayMemoryBrief(npc.Name, npcDisplay, venue, GameState.Today.TotalDays);
		ActiveProposalScript = ReverseProposalRules.ParseProposalAiOrFallback(null, npcDisplay, arch, venue, ActiveBranch);
		OnProposalUpdated?.Invoke(ActiveProposalScript, ActiveBranch, ThirdPartyWitness);

		if (!IsAiDialogueUnavailable(cfg))
		{
			string sys = BuildSystemPrompt(npc.Name, npcDisplay);
			string prompt = ReverseProposalRules.BuildProposalPrompt(npcDisplay, arch, venue, ActiveBranch, brief, witnessDisplay, _language());
			string targetNpcName = npc.Name;
			ResetCts();
			CancellationToken ct = _turnCts!.Token;
			_inFlightTurn = Task.Run(async () =>
			{
				string? raw = null;
				try
				{
					AiResult res = await _ai.SendAsync(new ChatRequest("formal_date_proposal", sys, prompt, 500, 0.75), ct).ConfigureAwait(false);
					if (res.Ok)
					{
						raw = res.Text;
					}
				}
				catch (OperationCanceledException)
				{
					return;
				}
				catch (Exception ex)
				{
					_log.Warn($"反向求婚剧本生成异常，保留兜底台词：{ex.Message}");
				}
				if (!ct.IsCancellationRequested)
				{
					MainThread.Run(() =>
					{
						if (ct.IsCancellationRequested || !IsProposalSession || PartnerNpc == null || !string.Equals(PartnerNpc.Name, targetNpcName, StringComparison.OrdinalIgnoreCase))
						{
							return;
						}
						if (!string.IsNullOrWhiteSpace(raw))
						{
							ActiveProposalScript = ReverseProposalRules.ParseProposalAiOrFallback(raw, npcDisplay, arch, venue, ActiveBranch);
						}
						if (ActiveProposalScript != null)
						{
							OnProposalUpdated?.Invoke(ActiveProposalScript, ActiveBranch, ThirdPartyWitness);
						}
					});
				}
			}, ct);
		}

		_log.Info($"触发反向求婚：{npcDisplay}，分支={ActiveBranch}，闯入见证={ThirdPartyWitness?.Name ?? "无"}。");
		return true;
	}

	/// <summary>当玩家前往当天发送过反向求婚预告短信的 NPC 约定场馆时，自然触发反向求婚（含修罗场判定）。</summary>
	public bool TryTriggerNaturalReverseProposalOnWarp(GameLocation? newLocation)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || Game1.player == null || newLocation == null)
		{
			return false;
		}
		if (ActiveDate != null || IsProposalSession || Game1.eventUp || Game1.isFestival() || FormalDateRules.ShouldAutoWrap(Game1.timeOfDay))
		{
			return false;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn || !cfg.ReverseProposalOn)
		{
			return false;
		}
		int today = GameState.Today.TotalDays;
		if (_lastNaturalProposalDay == today)
		{
			return false;
		}
		PolaroidArchiveData archive = LoadArchive();
		foreach (KeyValuePair<string, DateProgressRecord> kv in archive.Progress)
		{
			if (kv.Value == null || kv.Value.PreProposalSmsSentDay != today || kv.Value.ReverseProposalDone)
			{
				continue;
			}
			NPC? npc = GameState.FindNpc(kv.Key);
			if (npc == null || !CanReversePropose(npc))
			{
				continue;
			}
			string expectedLocId = ResolvePreProposalRendezvousLocationId(npc);
			if (string.Equals(newLocation.NameOrUniqueName, expectedLocId, StringComparison.OrdinalIgnoreCase))
			{
				if (StartReverseProposal(npc))
				{
					_lastNaturalProposalDay = today;
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>当玩家傍晚（>= 17:00）或在约定场馆与当天发过求婚预告短信的 NPC 对话时，自然触发反向求婚（含修罗场判定）。</summary>
	public bool TryTriggerNaturalReverseProposalOnTalk(NPC? npc)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || Game1.player == null || npc == null)
		{
			return false;
		}
		if (ActiveDate != null || IsProposalSession || Game1.eventUp || Game1.isFestival() || FormalDateRules.ShouldAutoWrap(Game1.timeOfDay))
		{
			return false;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn || !cfg.ReverseProposalOn)
		{
			return false;
		}
		int today = GameState.Today.TotalDays;
		if (_lastNaturalProposalDay == today)
		{
			return false;
		}
		PolaroidArchiveData archive = LoadArchive();
		if (!archive.Progress.TryGetValue(npc.Name, out DateProgressRecord? rec)
			|| rec == null
			|| rec.PreProposalSmsSentDay != today
			|| rec.ReverseProposalDone)
		{
			return false;
		}
		if (!CanReversePropose(npc))
		{
			return false;
		}
		string expectedLocId = ResolvePreProposalRendezvousLocationId(npc);
		bool atRendezvous = Game1.currentLocation != null
			&& string.Equals(Game1.currentLocation.NameOrUniqueName, expectedLocId, StringComparison.OrdinalIgnoreCase);
		if (Game1.timeOfDay < 1700 && !atRendezvous)
		{
			return false;
		}
		if (StartReverseProposal(npc))
		{
			_lastNaturalProposalDay = today;
			return true;
		}
		return false;
	}

	private string ResolvePreProposalRendezvousLocationId(NPC npc)
	{
		string personality = _npcs.Persona(npc.Name, npc).Personality;
		PersonalityArchetype arch = ReverseProposalRules.InferArchetype(npc.Name, personality);
		bool islandUnlocked = Game1.MasterPlayer?.hasOrWillReceiveMail("willyBoatFixed") == true;
		FormalVenueId venue = ReverseProposalRules.SelectVenueForArchetype(arch, islandUnlocked, Game1.isRaining);
		return FormalDateRules.VenueLocationId(venue);
	}

	public ProposalReplyOutcome SubmitProposalReply(string? playerReply, bool confirmedOverride = false)
	{
		if (!IsProposalSession || PartnerNpc == null || Game1.player == null)
		{
			return new ProposalReplyOutcome(false, false, ProposalIntent.Unclear, "");
		}
		string replyText = playerReply?.Trim() ?? "";
		(ProposalIntent intent, double confidence, bool needsConfirm) = ReverseProposalRules.ParseProposalResponse(replyText);

		if (!confirmedOverride && (needsConfirm || confidence < ReverseProposalRules.ConfirmConfidenceThreshold))
		{
			IsPendingSecondaryConfirm = true;
			PendingConfirmPlayerText = replyText;
			return new ProposalReplyOutcome(false, true, intent, Tr.Get("date.proposal.confirmPrompt", "这一句关乎两人的未来，请再确认一次你的心意。"));
		}

		IsPendingSecondaryConfirm = false;
		PendingConfirmPlayerText = "";

		NPC npc = PartnerNpc;
		string npcDisplay = _npcs.Names.Display(npc.Name);
		ReverseProposalAiScript script = ActiveProposalScript ?? ReverseProposalRules.ParseProposalAiOrFallback(null, npcDisplay, PersonalityArchetype.GentleWarm, _proposalVenue ?? FormalVenueId.BeachSunset, ActiveBranch);
		GameDate today = GameState.Today;

		if (intent == ProposalIntent.Accept)
		{
			if (!TryCommitEngagement(Game1.player, npc.Name))
			{
				ReleaseHoldsAndResetSession(restorePositions: false);
				return new ProposalReplyOutcome(false, false, ProposalIntent.Decline, Tr.Get("proposal.couldNotApply", "刚要开口，气氛被打断了……这件事只好改天再说。"));
			}
			npc.doEmote(20);
			FormalVenueId venue = _proposalVenue ?? CurrentVenueOrDefault(npc);
			(PolaroidEntry entry, Texture2D? tex) = CaptureAndRecordPolaroid(npc, npcDisplay, venue, script.Caption, script.Emotion, isProposal: true, grade: null, markProposalDone: true);

			Game1.player.friendshipData.TryGetValue(npc.Name, out Friendship? acceptedFriendship);
			ProposalDecision acceptDecision = new ProposalDecision
			{
				SaidYes = true,
				Face = script.Emotion,
				Line = script.AcceptReply,
				Keepsake = entry.Caption,
				Why = Tr.Get("date.proposal.whyAccepted", "在约会夜色下主动求婚并获得农夫答应")
			};
			RelationshipStates?.RecordProposal(npc.Name, ProposalKind.Marriage, acceptDecision, replyText, today.TotalDays, acceptedFriendship?.Status.ToString() ?? "missing", acceptedFriendship?.WeddingDate?.ToString() ?? "");
			ActionPatches.RecordProposal(npc, true, true);

			string milestoneText = Tr.Get("date.proposal.ledgerAccepted", "{{name}}在夜色下向农夫反向求婚并成功订婚（{{caption}}）。", ("name", npcDisplay), ("caption", entry.Caption));
			Social?.Milestones.AddCustom(npc.Name, "engaged", milestoneText, today);
			Social?.RecordMilestone(npc.Name, "engaged", milestoneText, today, "romantic_openness", 0.15f);
			Social?.Feelings.AddKeyMemory(npc.Name, milestoneText, today);

			OnPolaroidCaptured?.Invoke(entry, tex);
			OnShowHudToast?.Invoke(Tr.Get("date.toast.engaged", "已与{{name}}订婚，约定三日后举办婚礼！", ("name", npcDisplay)));
			ReleaseHoldsAndResetSession(restorePositions: false);
			return new ProposalReplyOutcome(true, false, ProposalIntent.Accept, script.AcceptReply);
		}

		npc.doEmote(28);
		PolaroidBook.GetOrCreateProgress(LoadArchive(), npc.Name).ReverseProposalDone = true;
		MarkArchiveDirty();
		Game1.player.friendshipData.TryGetValue(npc.Name, out Friendship? declinedFriendship);
		ProposalDecision declineDecision = new ProposalDecision
		{
			SaidYes = false,
			Face = script.Emotion,
			Line = script.DeclineReply,
			WaitDays = FormalDateRules.CooldownDays,
			Why = Tr.Get("date.proposal.whyDeclined", "农夫婉拒了反向求婚")
		};
		RelationshipStates?.RecordProposal(npc.Name, ProposalKind.Marriage, declineDecision, replyText, today.TotalDays, declinedFriendship?.Status.ToString() ?? "missing", declinedFriendship?.WeddingDate?.ToString() ?? "");
		ActionPatches.RecordProposal(npc, true, false);
		string declineSummary = Tr.Get("date.proposal.ledgerDeclined", "农夫婉拒了{{name}}的反向求婚。", ("name", npcDisplay));
		Social?.Milestones.AddCustom(npc.Name, "proposal_rejected", declineSummary, today);
		Social?.RecordLedgerEvent("marriage_declined", declineSummary, new[] { npc.Name }, null, today, 0.8f);
		ReleaseHoldsAndResetSession(restorePositions: false);
		return new ProposalReplyOutcome(true, false, ProposalIntent.Decline, script.DeclineReply);
	}

	// ================= 宵禁、生命周期与读取接口 =================

	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			if (WoodsSlimePeace.IsPeaceActive)
			{
				WoodsSlimePeace.Reset();
			}
			return;
		}
		bool inWoodsSession = Game1.currentLocation is Woods
			&& ((ActiveDate != null && ActiveDate.Venue == FormalVenueId.WoodsPicnic)
				|| (IsProposalSession && _proposalVenue == FormalVenueId.WoodsPicnic));
		if (inWoodsSession)
		{
			WoodsSlimePeace.UpdateTicked(SceneCenterWorld);
		}
		else if (WoodsSlimePeace.IsPeaceActive)
		{
			WoodsSlimePeace.Reset();
		}

		if ((ActiveDate != null || IsProposalSession) && !_curfewWrapping && FormalDateRules.ShouldAutoWrap(Game1.timeOfDay))
		{
			_curfewWrapping = true;
			ResetCts();
			if (ActiveDate != null)
			{
				string preservedCaption = ActiveDate.AiCaption;
				while (ActiveDate.Act != DateAct.Completed)
				{
					FormalDateActOutcome wrapOutcome = FormalDateRules.ParseActOrFallback(null, ActiveDate, null);
					if (wrapOutcome.UsedFallback && !string.IsNullOrWhiteSpace(preservedCaption))
					{
						ActiveDate.AiCaption = preservedCaption;
					}
				}
				CompleteFormalDate();
				OnShowHudToast?.Invoke(Tr.Get("date.toast.curfewWrap", "夜深了，你们匆匆拍下留念照，各自踏上归途。"));
			}
			else
			{
				OnShowHudToast?.Invoke(Tr.Get("date.toast.curfewProposal", "夜深了，你们约定明天再继续刚才的话题。"));
				Cleanup();
			}
		}

		if (!string.IsNullOrEmpty(_pendingPostDateProposalNpc)
			&& ActiveDate == null
			&& !IsProposalSession
			&& Game1.activeClickableMenu == null
			&& !Game1.eventUp
			&& !Game1.dialogueUp
			&& !Game1.isFestival()
			&& Context.IsPlayerFree
			&& !FormalDateRules.ShouldAutoWrap(Game1.timeOfDay))
		{
			string targetName = _pendingPostDateProposalNpc;
			_pendingPostDateProposalNpc = null;
			int today = GameState.Today.TotalDays;
			if (_lastNaturalProposalDay != today && GameState.FindNpc(targetName) is NPC partner && CanReversePropose(partner))
			{
				if (StartReverseProposal(partner))
				{
					_lastNaturalProposalDay = today;
				}
			}
		}
	}

	public void OnDayStarted()
	{
		_pendingPostDateProposalNpc = null;
		OnDayStartedDressHook();
		Cleanup();
		CheckMorningPreProposalSms();
	}

	public void OnDayEnding()
	{
		_pendingPostDateProposalNpc = null;
		Cleanup();
	}

	public void OnWarped(GameLocation? newLocation)
	{
		if (ActiveDate != null)
		{
			if (newLocation == null || !string.Equals(newLocation.NameOrUniqueName, FormalDateRules.VenueLocationId(ActiveDate.Venue), StringComparison.OrdinalIgnoreCase))
			{
				Cleanup();
			}
			return;
		}
		if (IsProposalSession && PartnerNpc?.currentLocation != newLocation)
		{
			Cleanup();
		}
	}

	public void OnReturnedToTitle()
	{
		_pendingPostDateProposalNpc = null;
		_lastNaturalProposalDay = -1;
		OnReturnedToTitleDressHook();
		Cleanup();
		Capture.DisposeAll();
	}

	public void Cleanup()
	{
		ResetCts();
		WoodsSlimePeace.Reset();
		ReleaseHoldsAndResetSession(restorePositions: true);
	}

	public void Dispose()
	{
		Cleanup();
		Capture.DisposeAll();
	}

	public PolaroidArchiveData GetArchive() => LoadArchive();

	public bool TogglePin(string entryId)
	{
		bool pinned = PolaroidBook.TogglePin(LoadArchive(), entryId);
		MarkArchiveDirty();
		return pinned;
	}

	public Texture2D? GetTexture(PolaroidEntry? entry) => entry == null || string.IsNullOrWhiteSpace(entry.FileName) ? null : Capture.GetTexture(entry.FileName);

	// ================= 内部实现 =================

	private void ApplyActOutcome(string sessionId, string? rawJson, string cleanInput, CancellationToken ct)
	{
		if (ct.IsCancellationRequested)
		{
			return;
		}
		_turnPending = false;
		if (ActiveDate == null || !string.Equals(ActiveDate.SessionId, sessionId, StringComparison.Ordinal))
		{
			return;
		}
		string prevAiCaption = ActiveDate.AiCaption;
		FormalDateActOutcome outcome = FormalDateRules.ParseActOrFallback(rawJson, ActiveDate, cleanInput);
		if (outcome.UsedFallback && !string.IsNullOrWhiteSpace(prevAiCaption))
		{
			ActiveDate.AiCaption = prevAiCaption;
		}
		PartnerNpc?.doEmote(EmoteForEmotion(outcome.Emotion));
		OnSessionUpdated?.Invoke(ActiveDate);
		if (ActiveDate.Act == DateAct.Completed)
		{
			CompleteFormalDate();
		}
	}

	private void CompleteFormalDate()
	{
		FormalDateSession? session = ActiveDate;
		if (session == null)
		{
			return;
		}
		GameDate today = GameState.Today;
		OnFormalDateCompletingDressHook(session);
		(PolaroidEntry entry, Texture2D? tex) = CaptureAndRecordPolaroid(PartnerNpc, session.NpcDisplay, session.Venue, session.AiCaption, session.Emotion, isProposal: false, grade: session.Grade, markProposalDone: false, sessionOverride: session);
		_relationships.Add(session.NpcName, session.Grade switch { DateGrade.S => 150, DateGrade.A => 100, _ => 50 });

		string gradeLabel = session.Grade.ToString();
		string summary = Tr.Get("date.ledger.summary", "和{{name}}在「{{venue}}」度过了正式约会（{{grade}}级：{{caption}}）。", ("name", session.NpcDisplay), ("venue", FormalDateRules.VenueTitle(session.Venue)), ("grade", gradeLabel), ("caption", entry.Caption));
		Social?.RecordMilestone(session.NpcName, "formal_date", summary, today, "romantic_openness", session.Grade == DateGrade.S ? 0.15f : 0.10f);
		Social?.Feelings.AddKeyMemory(session.NpcName, summary, today);
		OnFormalDateCompletedDressHook(session, entry, today);

		NPC? completedPartner = PartnerNpc;
		string completedNpcName = session.NpcName;
		DateGrade completedGrade = session.Grade;
		bool wasCurfew = _curfewWrapping;
		OnPolaroidCaptured?.Invoke(entry, tex);
		OnShowHudToast?.Invoke(Tr.Get("date.toast.completed", "约会留念：《{{caption}}》已收入拍立得相册！", ("caption", entry.Caption)));
		ReleaseHoldsAndResetSession(restorePositions: false);
		_log.Info($"正式约会完成：{session.NpcDisplay} @ {session.Venue}，评分={session.Score}（{gradeLabel}），题字=《{entry.Caption}》。");

		if (!wasCurfew
			&& !FormalDateRules.ShouldAutoWrap(Game1.timeOfDay)
			&& completedGrade is DateGrade.A or DateGrade.S
			&& _lastNaturalProposalDay != today.TotalDays
			&& completedPartner != null
			&& CanReversePropose(completedPartner))
		{
			_pendingPostDateProposalNpc = completedNpcName;
		}
	}

	private (PolaroidEntry Entry, Texture2D? Texture) CaptureAndRecordPolaroid(
		NPC? npc, string npcDisplay, FormalVenueId venue, string rawCaption, string emotion, bool isProposal, DateGrade? grade, bool markProposalDone, FormalDateSession? sessionOverride = null)
	{
		GameDate today = GameState.Today;
		string npcName = sessionOverride?.NpcName ?? npc?.Name ?? "";
		string entryId = PolaroidBook.NewId(npcName, today.TotalDays);
		string caption = FormalDateRules.TrimCaption(rawCaption, venue, npcDisplay);
		Texture2D? tex = Capture.CaptureScene(Game1.currentLocation, ComputeCoupleMidpoint(), venue, npc, entryId, out string fileName);

		PolaroidArchiveData archive = LoadArchive();
		if (markProposalDone && npcName.Length > 0)
		{
			PolaroidBook.GetOrCreateProgress(archive, npcName).ReverseProposalDone = true;
		}
		if (!isProposal && grade.HasValue && npcName.Length > 0)
		{
			PolaroidBook.RecordCompletedDate(archive, npcName, today.TotalDays, grade.Value);
		}
		PolaroidEntry entry = PolaroidBook.AddEntry(archive, npcName, npcDisplay, venue, sessionOverride?.Day ?? today.Day, sessionOverride?.Season ?? today.Season, sessionOverride?.Year ?? today.Year, today.TotalDays, caption, fileName, emotion, isProposal);
		MarkArchiveDirty();
		return (entry, tex);
	}

	private bool IsAdultRomanceEligible(NPC npc, out string personality, out string reason)
	{
		personality = _npcs.Persona(npc.Name, npc).Personality;
		bool blockedByPlayerRelation = Game1.player != null
			&& Game1.player.friendshipData.TryGetValue(npc.Name, out Friendship? f)
			&& f != null
			&& (f.RoommateMarriage || f.IsDivorced());
		if (!npc.datable.Value
			|| ChildSafety.IsChildCoded(npc.Name, npc.Age, personality)
			|| !ChildSafety.AgeAllowsRomance(npc.Name, npc.Age, npc.datable.Value)
			|| string.Equals(npc.Name, "Krobus", StringComparison.OrdinalIgnoreCase)
			|| VillageRelations.IsMarriedNpc(npc.Name)
			|| GameState.IsDivorced(npc.Name)
			|| blockedByPlayerRelation
			|| IsNpcCommittedToAnyFarmer(npc.Name, excludeFarmer: Game1.player))
		{
			reason = Tr.Get("date.block.notAdultRomance", "这位村民不符合成年浪漫约会条件。");
			return false;
		}
		reason = "";
		return true;
	}

	private static bool IsNpcCommittedToAnyFarmer(string npcName, Farmer? excludeFarmer = null)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		IEnumerable<Farmer>? farmers = Game1.getAllFarmers();
		if (farmers == null)
		{
			return false;
		}
		foreach (Farmer farmer in farmers)
		{
			if (farmer == null || ReferenceEquals(farmer, excludeFarmer))
			{
				continue;
			}
			if (string.Equals(farmer.spouse, npcName, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			if (farmer.friendshipData.TryGetValue(npcName, out Friendship? f)
				&& f != null
				&& (f.IsMarried() || f.IsEngaged() || f.RoommateMarriage))
			{
				return true;
			}
		}
		return false;
	}

	private void ForcePreemptCleanup()
	{
		_log.Info("正式约会被更高优先级事件抢占，安全回收 NPC 与状态。");
		MainThread.Run(Cleanup);
	}

	private void ReleaseHoldsAndResetSession(bool restorePositions)
	{
		WoodsSlimePeace.Reset();
		if (PartnerNpc != null)
		{
			if (restorePositions && Context.IsWorldReady)
			{
				RestoreNpcPosition(PartnerNpc, PartnerOrigLoc, PartnerOrigTile, PartnerOrigFacing);
			}
			NpcBusy.Release(PartnerNpc.Name, FormalDateOwner);
		}
		if (ThirdPartyWitness != null)
		{
			if (restorePositions && Context.IsWorldReady)
			{
				RestoreNpcPosition(ThirdPartyWitness, _witnessOrigLoc, _witnessOrigTile, _witnessOrigFacing);
			}
			NpcBusy.Release(ThirdPartyWitness.Name, FormalDateOwner);
		}
		NpcBusy.ReleaseAll(FormalDateOwner);
		ActiveDate = null;
		IsProposalSession = false;
		_proposalVenue = null;
		ActiveBranch = ProposalBranch.Sweet;
		ActiveProposalScript = null;
		IsPendingSecondaryConfirm = false;
		PendingConfirmPlayerText = "";
		PartnerNpc = null;
		ThirdPartyWitness = null;
		PartnerOrigLoc = null;
		_witnessOrigLoc = null;
		_curfewWrapping = false;
		_turnPending = false;
		_inFlightTurn = null;
		OnFormalDateEndedDressHook();
	}

	private void RestoreNpcPosition(NPC npc, GameLocation? origLoc, Point origTile, int origFacing)
	{
		if (!Context.IsWorldReady || origLoc == null || Game1.getLocationFromName(origLoc.NameOrUniqueName) == null)
		{
			return;
		}
		try
		{
			Game1.warpCharacter(npc, origLoc.NameOrUniqueName, new Vector2(origTile.X, origTile.Y));
			npc.FacingDirection = origFacing;
		}
		catch (Exception ex)
		{
			_log.Debug($"恢复 {npc.Name} 原位时跳过：{ex.Message}");
		}
	}

	private void SavePartnerOrigin(NPC npc)
	{
		PartnerNpc = npc;
		PartnerOrigLoc = npc.currentLocation;
		PartnerOrigTile = npc.TilePoint;
		PartnerOrigFacing = npc.FacingDirection;
	}

	private void PositionCoupleAtScene(GameLocation targetLoc, string locId, NPC npc, Point playerTile, Point partnerTile)
	{
		if (Game1.currentLocation != targetLoc)
		{
			Game1.warpFarmer(locId, playerTile.X, playerTile.Y, 1);
		}
		else
		{
			Game1.player.setTileLocation(new Vector2(playerTile.X, playerTile.Y));
			Game1.player.FacingDirection = 1;
		}
		npc.IsInvisible = false;
		npc.Halt();
		npc.controller = null;
		npc.temporaryController = null;
		Game1.warpCharacter(npc, locId, new Vector2(partnerTile.X, partnerTile.Y));
		npc.FacingDirection = 3;
		SceneCenterWorld = new Vector2((playerTile.X + partnerTile.X) * 32f + 32f, (playerTile.Y + partnerTile.Y) * 32f + 32f);
	}

	private void SetupWitnessAtScene(GameLocation targetLoc, string locId, NPC witness, Point playerTile, Point partnerTile)
	{
		if (!NpcBusy.TryHold(witness.Name, FormalDateOwner, NpcBusyPriority.FormalDate, null))
		{
			return;
		}
		_witnessOrigLoc = witness.currentLocation;
		_witnessOrigTile = witness.TilePoint;
		_witnessOrigFacing = witness.FacingDirection;
		ThirdPartyWitness = witness;
		Point preferred = new Point(playerTile.X - 2, playerTile.Y - 1);
		if (TryFindSingleSpot(targetLoc, preferred, new[] { playerTile, partnerTile }, out Point spot))
		{
			witness.IsInvisible = false;
			witness.Halt();
			witness.controller = null;
			Game1.warpCharacter(witness, locId, new Vector2(spot.X, spot.Y));
			witness.FacingDirection = 1;
		}
	}

	private string Build14DayMemoryBrief(string npcName, string npcDisplay, FormalVenueId venue, int today)
	{
		List<string> recentGifts = new List<string>();
		if (Social != null)
		{
			foreach (GiftRecord g in Social.Gifts.For(npcName).Reverse())
			{
				int giftDay = Dates.TotalDays(g.Day, g.Season, g.Year);
				if (giftDay <= today && today - giftDay <= RecentRecallDays)
				{
					recentGifts.Add($"{g.What}({GiftBook.TasteWord(g.Liking)})");
					if (recentGifts.Count >= 5)
					{
						break;
					}
				}
			}
		}
		List<string> recentLedger = new List<string>();
		if (Social != null)
		{
			foreach (EventLedgerEntry e in Social.Ledger.RecentForNpc(npcName, today, RecentRecallDays))
			{
				if (!string.IsNullOrWhiteSpace(e.Summary))
				{
					recentLedger.Add(e.Summary);
					if (recentLedger.Count >= 5)
					{
						break;
					}
				}
			}
		}
		IReadOnlyList<string> artifacts = venue == FormalVenueId.RainyMuseum ? GetDonatedMuseumArtifacts(4) : Array.Empty<string>();
		return FormalDateRules.BuildMemoryBrief(venue, npcDisplay, recentGifts, recentLedger, artifacts);
	}

	private static IReadOnlyList<string> GetDonatedMuseumArtifacts(int maxCount)
	{
		List<string> result = new List<string>();
		var pieces = Game1.netWorldState?.Value?.MuseumPieces;
		if (pieces == null || pieces.Length == 0)
		{
			return result;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string rawId in pieces.Values)
		{
			if (string.IsNullOrWhiteSpace(rawId))
			{
				continue;
			}
			string qid = rawId.StartsWith("(", StringComparison.Ordinal) ? rawId : "(O)" + rawId;
			string? name = ItemRegistry.GetDataOrErrorItem(qid)?.DisplayName;
			if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Error", StringComparison.OrdinalIgnoreCase) && seen.Add(name))
			{
				result.Add(name.Trim());
				if (result.Count >= maxCount)
				{
					break;
				}
			}
		}
		return result;
	}

	private string BuildSystemPrompt(string npcName, string npcDisplay)
	{
		string personality = _npcs.Persona(npcName, GameState.FindNpc(npcName)).Personality;
		return $"You are roleplaying {npcDisplay} in Stardew Valley. Keep character voice authentic and concise.\nPersona: {personality}";
	}

	private Vector2 ComputeCoupleMidpoint()
	{
		if (Game1.player != null && PartnerNpc != null && Game1.player.currentLocation == PartnerNpc.currentLocation)
		{
			return (Game1.player.Position + PartnerNpc.Position) * 0.5f + new Vector2(32f, 32f);
		}
		return SceneCenterWorld != Vector2.Zero ? SceneCenterWorld : (Game1.player?.Position ?? Vector2.Zero) + new Vector2(32f, 32f);
	}

	private bool IsAiDialogueUnavailable(ModConfig cfg) => !cfg.AiOn || (_ai is AiService aiSvc && aiSvc.IsDialogueUnavailable());

	private PolaroidArchiveData LoadArchive()
	{
		DocumentStore? store = _store();
		if (store == null)
		{
			return new PolaroidArchiveData();
		}
		PolaroidArchiveData data = store.Get(PolaroidBook.Path, PolaroidBook.Doc);
		PolaroidBook.Tidy(data);
		return data;
	}

	private void MarkArchiveDirty() => _store()?.MarkDirty(PolaroidBook.Path);

	private void ResetCts()
	{
		CancellationTokenSource? old = _turnCts;
		_turnCts = new CancellationTokenSource();
		if (old != null)
		{
			try { old.Cancel(); } catch { }
			old.Dispose();
		}
	}

	private bool TryCommitEngagement(Farmer p, string npcName)
	{
		if (p == null || string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		NPC? npc = GameState.FindNpc(npcName);
		if (npc == null || NpcBusy.IsStandIn(npc) || npc.IsInvisible || !npc.IsVillager || !IsAdultRomanceEligible(npc, out _, out _))
		{
			return false;
		}
		if (!string.IsNullOrWhiteSpace(p.spouse) || p.isEngaged() || p.hasCurrentOrPendingRoommate())
		{
			return false;
		}
		if (IsNpcCommittedToAnyFarmer(npcName))
		{
			return false;
		}
		if (p.friendshipData.TryGetValue(npcName, out Friendship? f))
		{
			if (f.IsDivorced() || f.RoommateMarriage || f.IsMarried() || f.IsEngaged())
			{
				return false;
			}
		}
		else
		{
			f = new Friendship(0);
			p.friendshipData[npcName] = f;
		}
		f.Status = FriendshipStatus.Engaged;
		f.WeddingDate = NextWeddingDate(3);
		p.spouse = npcName;
		p.removeDatingActiveDialogueEvents(npcName);
		return true;
	}

	private static WorldDate NextWeddingDate(int daysAhead)
	{
		WorldDate date = new WorldDate(Game1.year, Game1.season, Game1.dayOfMonth);
		date.TotalDays += Math.Max(1, daysAhead);
		for (int i = 0; i < 112 && !Game1.canHaveWeddingOnDay(date.DayOfMonth, date.Season); i++)
		{
			date.TotalDays++;
		}
		return date;
	}

	private static int CountOtherDatingPartners(Farmer player, string targetNpc)
	{
		int count = 0;
		foreach (KeyValuePair<string, Friendship> kv in player.friendshipData.Pairs)
		{
			if (!string.Equals(kv.Key, targetNpc, StringComparison.OrdinalIgnoreCase) && kv.Value != null && kv.Value.IsDating())
			{
				count++;
			}
		}
		return count;
	}

	private NPC? PickThirdPartyWitness(Farmer player, string targetNpc)
	{
		foreach (KeyValuePair<string, Friendship> kv in player.friendshipData.Pairs)
		{
			if (string.Equals(kv.Key, targetNpc, StringComparison.OrdinalIgnoreCase) || kv.Value == null || !kv.Value.IsDating())
			{
				continue;
			}
			NPC? candidate = GameState.FindNpc(kv.Key);
			if (candidate != null && !NpcBusy.IsStandIn(candidate) && !candidate.IsInvisible && !NpcBusy.Is(candidate.Name) && _npcs.IsEnabled(candidate.Name))
			{
				return candidate;
			}
		}
		return null;
	}

	private static FormalVenueId CurrentVenueOrDefault(NPC npc) => npc.currentLocation?.NameOrUniqueName switch
	{
		"Saloon" => FormalVenueId.SaloonBilliards,
		"Woods" => FormalVenueId.WoodsPicnic,
		"ArchaeologyHouse" => FormalVenueId.RainyMuseum,
		"IslandSouth" => FormalVenueId.IslandGetaway,
		_ => FormalVenueId.BeachSunset
	};

	private static Point GetVenueAnchorTile(FormalVenueId venue, GameLocation loc) => venue switch
	{
		FormalVenueId.SaloonBilliards => new Point(35, 19),
		FormalVenueId.BeachSunset => new Point(20, 23),
		FormalVenueId.WoodsPicnic => new Point(16, 15),
		FormalVenueId.RainyMuseum => new Point(22, 11),
		FormalVenueId.IslandGetaway => new Point(20, 28),
		_ => new Point(Math.Max(2, (loc.Map?.GetLayer("Back")?.LayerWidth ?? 20) / 2), Math.Max(2, (loc.Map?.GetLayer("Back")?.LayerHeight ?? 20) / 2))
	};

	private static bool TryFindSpot(GameLocation loc, Point anchor, out Point playerTile, out Point partnerTile)
	{
		for (int radius = 0; radius <= SpotSearchRadius; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					if (radius > 0 && Math.Abs(dx) != radius && Math.Abs(dy) != radius)
					{
						continue;
					}
					Point p = new Point(anchor.X + dx, anchor.Y + dy);
					Point right = new Point(p.X + 1, p.Y);
					if (IsClearStandTile(loc, p) && IsClearStandTile(loc, right))
					{
						playerTile = p;
						partnerTile = right;
						return true;
					}
					Point left = new Point(p.X - 1, p.Y);
					if (IsClearStandTile(loc, p) && IsClearStandTile(loc, left))
					{
						playerTile = left;
						partnerTile = p;
						return true;
					}
				}
			}
		}
		if (Game1.currentLocation == loc && Game1.player != null)
		{
			Point cur = Game1.player.TilePoint;
			Point adj = new Point(cur.X + 1, cur.Y);
			if (IsClearStandTile(loc, adj))
			{
				playerTile = cur;
				partnerTile = adj;
				return true;
			}
		}
		playerTile = anchor;
		partnerTile = new Point(anchor.X + 1, anchor.Y);
		return false;
	}

	private static bool TryFindSingleSpot(GameLocation loc, Point anchor, IReadOnlyList<Point> occupied, out Point spot)
	{
		for (int radius = 0; radius <= 6; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					Point p = new Point(anchor.X + dx, anchor.Y + dy);
					if (!occupied.Contains(p) && IsClearStandTile(loc, p))
					{
						spot = p;
						return true;
					}
				}
			}
		}
		spot = anchor;
		return false;
	}

	private static bool IsClearStandTile(GameLocation loc, Point tile)
	{
		if (tile.X < 0 || tile.Y < 0)
		{
			return false;
		}
		Vector2 v = new Vector2(tile.X, tile.Y);
		try
		{
			if (!loc.isTileOnMap(v)
				|| loc.Map?.GetLayer("Back")?.Tiles[tile.X, tile.Y] == null
				|| loc.doesTileHaveProperty(tile.X, tile.Y, "Water", "Back") != null
				|| !loc.isTilePassable(v))
			{
				return false;
			}
			foreach (Warp warp in loc.warps)
			{
				if (warp.X == tile.X && warp.Y == tile.Y)
				{
					return false;
				}
			}
			Rectangle box = new Rectangle(tile.X * 64, tile.Y * 64, 64, 64);
			return !loc.objects.ContainsKey(v)
				&& loc.getBuildingAt(v) == null
				&& (!loc.terrainFeatures.TryGetValue(v, out TerrainFeature? tf) || tf is Flooring)
				&& !loc.largeTerrainFeatures.Any(f => f.getBoundingBox().Intersects(box))
				&& !loc.resourceClumps.Any(c => c.getBoundingBox().Intersects(box))
				&& !loc.furniture.Any(f => f.boundingBox.Value.Intersects(box));
		}
		catch
		{
			return false;
		}
	}

	private static int EmoteForEmotion(string? emotion) => (emotion ?? "").ToLowerInvariant() switch
	{
		"love" or "loved" => 20,
		"happy" or "excited" or "joyful" => 32,
		"sad" or "upset" or "angry" => 28,
		_ => 16
	};
}
