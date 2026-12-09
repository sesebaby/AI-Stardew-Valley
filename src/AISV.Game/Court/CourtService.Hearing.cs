using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Consequences;
using AISV.Core.Court;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Court;

/// <summary>社区听证会三轮质证流程、四层防剧透 AI 双通道裁定、陪审团情绪粒子、周报生成与逮捕令销案联动。</summary>
public sealed partial class CourtService
{
	private const int StrategyStatement = 0;
	private const int StrategyRebuttal = 1;
	private const int StrategyPlea = 2;
	private const int StrategyEvidence = 3;

	public CourtActionResult StartOrResumeHearing()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || (!cfg.CourtHearingOn && !cfg.CourtMysteryOn))
		{
			return new CourtActionResult(false, Tr.Get("court.err.disabled", "社区法庭功能尚未开启。"));
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return new CourtActionResult(false, Tr.Get("court.err.festival", "节庆或剧情演出期间暂不召开社区听证会。"));
		}
		if (Game1.timeOfDay >= CurfewForceEndTime)
		{
			return new CourtActionResult(false, Tr.Get("court.err.curfew", "夜深了，明日再来参加社区听证会。"));
		}

		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestStartHearing(-1)
				: new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not CourtPersistedBook book)
		{
			return new CourtActionResult(false, Tr.Get("court.err.noBook", "社区法庭卷宗尚未就绪。"));
		}

		if (book.ActiveHearing != null
			&& book.ActiveHearing.Phase != CourtPhase.Idle
			&& book.ActiveHearing.Phase != CourtPhase.VerdictDelivered
			&& book.ActiveHearing.Phase != CourtPhase.Archived)
		{
			if (!_stageActive)
			{
				SeatCourtFromHearing(book.ActiveHearing);
				SyncWorldStageAndClues();
				Net?.BroadcastStateSnapshot();
			}
			return new CourtActionResult(true, Tr.Get("court.hearing.resumed", "已恢复当前社区听证会现场！"));
		}

		if (cfg.CourtMysteryOn && book.ActiveMystery != null && !book.ActiveMystery.Resolved && book.ActiveMystery.Exhibits.Any(e => e.Collected))
		{
			return StartMysteryHearing(book, book.ActiveMystery);
		}

		return TriggerHearing(OffenseKind.TownDisturbance);
	}

	public CourtActionResult TriggerHearing(
		OffenseKind offense,
		string? defendantName = null,
		string? witnessNpc = null,
		int baseSeverity = 0,
		int offenseValueGold = 0,
		List<EvidenceExhibit>? customExhibits = null)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		bool allowed = offense == OffenseKind.MysteryCase ? cfg.CourtMysteryOn : cfg.CourtHearingOn;
		if (!cfg.ModOn || !allowed)
		{
			return new CourtActionResult(false, Tr.Get("court.err.disabled", "社区法庭功能尚未开启。"));
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return new CourtActionResult(false, Tr.Get("court.err.festival", "节庆或剧情演出期间暂不召开社区听证会。"));
		}
		if (Game1.timeOfDay >= CurfewForceEndTime)
		{
			return new CourtActionResult(false, Tr.Get("court.err.curfew", "夜深了，明日再来参加社区听证会。"));
		}

		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestStartHearing((int)offense)
				: new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not CourtPersistedBook book)
		{
			return new CourtActionResult(false, Tr.Get("court.err.noBook", "社区法庭卷宗尚未就绪。"));
		}

		(string venueName, GameLocation? venueLoc, Point anchorTile) = ResolveCourtroomVenueAndAnchor();
		if (venueLoc == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.noVenue", "未能找到可用的室内社区听证场地。"));
		}

		string resolvedWitness = ResolveHearingWitness(offense, witnessNpc);
		string resolvedDefendant = string.IsNullOrWhiteSpace(defendantName)
			? (Game1.player.Name ?? "Farmer")
			: defendantName.Trim();
		int severity = baseSeverity > 0 ? baseSeverity : CourtRules.DefaultBaseSeverity(offense);
		float hearts = Math.Clamp(_relationships.EffectiveHearts(resolvedWitness), 0f, 10f);
		float certainty = Math.Clamp(0.35f + severity * 0.01f, 0.30f, 0.85f);
		bool policeTrim = IsPoliceTrimActive();

		string caseId = $"court-d{Today}-{Game1.timeOfDay}-{Guid.NewGuid().ToString("N")[..4]}";
		List<EvidenceExhibit> exhibits = customExhibits != null && customExhibits.Count > 0
			? customExhibits
			: BuildDefaultExhibitsForOffense(caseId, offense, resolvedWitness, venueName);

		HearingCaseRecord hearing = new()
		{
			CaseId = caseId,
			DayNumber = Today,
			Mode = CourtMode.CommunityHearing,
			Offense = offense,
			DefendantName = resolvedDefendant,
			WitnessNpc = resolvedWitness,
			VenueName = venueName,
			PoliceBadgeActive = policeTrim,
			BaseSeverity = severity,
			HeartsScore = hearts,
			WitnessCertainty = certainty,
			SuspectDefenseHp = CourtRules.MaxDefenseHp,
			Phase = CourtPhase.Round1Plea,
			Exhibits = exhibits
		};

		_lastCompletedHearing = null;
		_awaitingAi = false;
		_aiRequestSeq++;
		book.ActiveHearing = hearing;

		SeatCourtStageActors(venueLoc, anchorTile, resolvedWitness, policeTrim);
		_stageActive = true;
		_stageVenue = venueName;
		_stageAnchorTile = anchorTile;

		Dirty();
		SyncWorldStageAndClues();
		if (string.Equals(Game1.currentLocation?.Name, venueName, StringComparison.OrdinalIgnoreCase))
		{
			Vector2 benchPos = new(anchorTile.X * 64f + 32f, anchorTile.Y * 64f + 32f);
			Stage.SetCameraFocus(benchPos, 0.25f);
			Stage.TriggerClueSparkleBurst(benchPos);
		}
		Net?.BroadcastStateSnapshot();

		Notices.QueueStrong(
			Tr.Get("court.notice.convened", "社区听证会已在{{venue}}开庭，请当庭质证陈词！", ("venue", VenueLabel(venueName))),
			Tr.Get("court.title", "镇民法庭"));

		return new CourtActionResult(true, Tr.Get("court.hearing.started", "听证会已在{{venue}}开庭，请开始第 1 轮质证！", ("venue", VenueLabel(venueName))));
	}

	public CourtActionResult SubmitHearingTurn(string argument, string? exhibitId = null)
		=> SubmitHearingTurn(argument, exhibitId, string.IsNullOrWhiteSpace(exhibitId) ? StrategyStatement : StrategyEvidence);

	public CourtActionResult SubmitHearingTurn(string utterance, string? exhibitId, int strategy)
		=> SubmitHearingTurnInternal(utterance, exhibitId, strategy);

	private CourtActionResult SubmitHearingTurnInternal(
		string utterance,
		string? exhibitId,
		int strategy,
		long? actingFarmerId = null,
		Farmer? actingFarmer = null)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || (!cfg.CourtHearingOn && !cfg.CourtMysteryOn))
		{
			return new CourtActionResult(false, Tr.Get("court.err.disabled", "社区法庭功能尚未开启。"));
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return new CourtActionResult(false, Tr.Get("court.err.festival", "节庆或剧情演出期间暂不召开社区听证会。"));
		}
		if (Game1.timeOfDay >= CurfewForceEndTime)
		{
			return new CourtActionResult(false, Tr.Get("court.err.curfew", "夜深了，明日再来参加社区听证会。"));
		}

		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestHearingTurn(utterance, exhibitId, strategy)
				: new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not CourtPersistedBook book || book.ActiveHearing is not HearingCaseRecord hearing)
		{
			return new CourtActionResult(false, Tr.Get("court.hearing.notActive", "当前没有正在进行的社区听证会。"));
		}
		if (hearing.Phase is CourtPhase.VerdictDelivered or CourtPhase.Archived or CourtPhase.Idle)
		{
			return new CourtActionResult(false, Tr.Get("court.hearing.alreadyEnded", "本场听证会已宣判结案。"));
		}
		if (_awaitingAi)
		{
			return new CourtActionResult(false, Tr.Get("court.hearing.awaiting", "法庭裁判与陪审团正在权衡上一轮质询，请稍候。"));
		}

		(_, string cleanUtterance, _) = CourtGuard.SanitizePlayerInput(utterance);
		if (string.IsNullOrWhiteSpace(cleanUtterance))
		{
			return new CourtActionResult(false, Tr.Get("court.hearing.emptyInput", "请先输入质证陈述或点选快捷话术。"));
		}

		bool isHostFarmer = actingFarmerId == null || actingFarmerId.Value == Game1.player.UniqueMultiplayerID;
		long resolvedFarmerId = actingFarmerId ?? Game1.player.UniqueMultiplayerID;
		Farmer? resolvedFarmer = isHostFarmer
			? (actingFarmer ?? Game1.player)
			: (actingFarmer ?? Game1.GetPlayer(resolvedFarmerId, onlyOnline: true) ?? Game1.GetPlayer(resolvedFarmerId));

		// 若玩家点击“当庭宣判”，则直接按当前累积裁定分数当场定案出刊
		if (IsEarlyVerdictCommand(cleanUtterance))
		{
			CourtRules.FinalizeHearing(hearing);
			ConcludeDeliveredHearing(book, hearing, actingFarmerId: resolvedFarmerId, actingFarmer: resolvedFarmer);
			return new CourtActionResult(true, hearing.NewspaperHeadline, OpenedNewspaper: true);
		}

		EvidenceExhibit? presentedExhibit = ResolveExhibit(hearing, exhibitId);
		int effectiveStrategy = presentedExhibit != null && strategy == StrategyStatement ? StrategyEvidence : strategy;
		string strategyName = StrategyNameFromCode(effectiveStrategy);
		string expectedClaimKey = presentedExhibit?.IsContradiction == true ? presentedExhibit.TargetClaimKey : "";

		RedactedRoleplayContext roleCtx = CourtGuard.RedactMysterySecretsForStage(
			hearing.Mystery,
			hearing.Phase,
			hearing.WitnessNpc);

		string? suspectClaimSummary = hearing.Turns.Count > 0 ? hearing.Turns[^1].WitnessLine : roleCtx.SuspectAlibiClaim;

		if (cfg.AiOn && Ai != null)
		{
			DocumentStore? expectedStore = _store();
			string expectedCaseId = hearing.CaseId;
			int expectedDay = Today;
			long seq = ++_aiRequestSeq;
			long expectedFarmerId = resolvedFarmerId;
			Farmer? expectedFarmer = resolvedFarmer;
			_awaitingAi = true;
			Net?.BroadcastStateSnapshot();

			(string jSys, string jUser, float jTemp, _) = CourtGuard.BuildJudgePrompt(
				cleanUtterance,
				strategyName,
				hearing.Offense,
				presentedExhibit,
				suspectClaimSummary);

			(string rSys, string rUser, _) = CourtGuard.BuildRoleplayPrompt(
				roleCtx,
				cleanUtterance,
				presentedExhibit?.Title);

			string? trueCulprit = hearing.Mystery?.TrueCulprit;

			Task.Run(async () =>
			{
				CourtJudgeEvaluation judgeEval;
				CourtRoleplayReply roleReply;
				try
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(Math.Clamp(cfg.ChatWaitSeconds, 10, 45)));
					AiResult judgeRes = await Ai.SendAsync(
						new ChatRequest("court_judge", jSys, jUser, 360, jTemp),
						cts.Token).ConfigureAwait(false);
					judgeEval = CourtGuard.ParseJudgeResponse(
						judgeRes.Ok ? judgeRes.Text : null,
						cleanUtterance,
						strategyName,
						presentedExhibit,
						expectedClaimKey);

					AiResult roleRes = await Ai.SendAsync(
						new ChatRequest("court_roleplay", rSys, rUser, 260, 0.75f),
						cts.Token).ConfigureAwait(false);
					roleReply = CourtGuard.ParseRoleplayResponse(
						roleRes.Ok ? roleRes.Text : null,
						roleCtx,
						cleanUtterance,
						judgeEval.ContradictionTriggered,
						trueCulprit);
				}
				catch
				{
					judgeEval = CourtGuard.EvaluateOfflineJudgeTurn(cleanUtterance, strategyName, presentedExhibit, expectedClaimKey);
					roleReply = CourtGuard.EvaluateOfflineRoleplayTurn(roleCtx, cleanUtterance, judgeEval.ContradictionTriggered);
				}

				MainThread.Run(() =>
				{
					if (seq != _aiRequestSeq)
					{
						return;
					}
					_awaitingAi = false;
					ModConfig liveCfg = _config();
					if (!Context.IsWorldReady
						|| !ReferenceEquals(_store(), expectedStore)
						|| Book is not CourtPersistedBook liveBook
						|| liveBook.ActiveHearing == null
						|| !string.Equals(liveBook.ActiveHearing.CaseId, expectedCaseId, StringComparison.OrdinalIgnoreCase)
						|| Today != expectedDay
						|| Game1.timeOfDay >= CurfewForceEndTime
						|| Utility.isFestivalDay()
						|| Game1.isFestival()
						|| Game1.eventUp
						|| !liveCfg.ModOn
						|| (!liveCfg.CourtHearingOn && !liveCfg.CourtMysteryOn))
					{
						if (Context.IsWorldReady)
						{
							Net?.BroadcastStateSnapshot();
						}
						return;
					}
					ApplyHearingTurnOutcome(liveBook, liveBook.ActiveHearing, strategyName, cleanUtterance, presentedExhibit, judgeEval, roleReply, expectedFarmerId, expectedFarmer);
				});
			});

			return new CourtActionResult(true, Tr.Get("court.hearing.submitted", "质证陈述已递交法庭，请听证人回应…"));
		}

		CourtJudgeEvaluation offlineJudge = CourtGuard.EvaluateOfflineJudgeTurn(cleanUtterance, strategyName, presentedExhibit, expectedClaimKey);
		CourtRoleplayReply offlineRole = CourtGuard.EvaluateOfflineRoleplayTurn(roleCtx, cleanUtterance, offlineJudge.ContradictionTriggered);
		ApplyHearingTurnOutcome(book, hearing, strategyName, cleanUtterance, presentedExhibit, offlineJudge, offlineRole, resolvedFarmerId, resolvedFarmer);

		bool finished = hearing.Phase is CourtPhase.VerdictDelivered or CourtPhase.Archived;
		string msg = finished ? hearing.NewspaperHeadline : offlineJudge.VerdictNote;
		return new CourtActionResult(true, msg, OpenedNewspaper: finished);
	}

	private void ApplyHearingTurnOutcome(
		CourtPersistedBook book,
		HearingCaseRecord hearing,
		string strategyName,
		string cleanUtterance,
		EvidenceExhibit? presentedExhibit,
		CourtJudgeEvaluation judgeEval,
		CourtRoleplayReply roleReply,
		long actingFarmerId,
		Farmer? actingFarmer)
	{
		if (hearing.Phase is CourtPhase.VerdictDelivered or CourtPhase.Archived or CourtPhase.Idle)
		{
			Net?.BroadcastStateSnapshot();
			return;
		}

		HearingTurnRecord turn = CourtRules.AdvanceTurn(
			hearing,
			strategyName,
			cleanUtterance,
			presentedExhibit?.Id,
			judgeEval,
			roleReply);

		EmitTurnStageFeedback(hearing, turn);

		if (hearing.Phase == CourtPhase.VerdictDelivered)
		{
			ConcludeDeliveredHearing(book, hearing, actingFarmerId, actingFarmer);
		}
		else
		{
			Dirty();
			Net?.BroadcastStateSnapshot();
		}
	}

	private void EmitTurnStageFeedback(HearingCaseRecord hearing, HearingTurnRecord turn)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null || !string.Equals(Game1.currentLocation.Name, _stageVenue, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		StageActor? witness = _stageClones.FirstOrDefault(a => a.IsWitness);
		StageActor? judge = _stageClones.FirstOrDefault(a => a.IsJudge);

		if (witness != null)
		{
			Stage.SetCameraFocus(witness.WorldPos, 0.25f);
			if (!string.IsNullOrWhiteSpace(turn.WitnessLine))
			{
				NpcSpeech.Say(witness.Clone, turn.WitnessLine, 3400);
			}
			if (turn.ContradictionTriggered)
			{
				witness.Clone.doEmote(16);
				witness.Clone.shake(600);
				Game1.playSound("clubhit");
				Vector2 benchPos = judge?.WorldPos ?? new Vector2(_stageAnchorTile.X * 64f + 32f, _stageAnchorTile.Y * 64f + 32f);
				Stage.TriggerContradictionStrike(witness.WorldPos, benchPos);
			}
		}

		if (judge != null && !string.IsNullOrWhiteSpace(turn.JudgeNote))
		{
			NpcSpeech.Say(judge.Clone, turn.JudgeNote, 3200);
		}

		// 陪审团绿星赞许 / 黄色怀疑气泡与粒子
		bool positive = turn.ContradictionTriggered || turn.JudgeDelta >= 2;
		bool skeptical = turn.JudgeDelta < 0;
		int reacted = 0;
		for (int i = 0; i < _stageClones.Count && reacted < 4; i++)
		{
			StageActor jury = _stageClones[i];
			if (!jury.IsJury)
			{
				continue;
			}
			if (positive)
			{
				jury.Clone.doEmote(20);
				Stage.TriggerJuryApprovalBurst(jury.WorldPos);
			}
			else if (skeptical)
			{
				jury.Clone.doEmote(8);
				Stage.TriggerJurySkepticalBurst(jury.WorldPos);
			}
			else if (reacted % 2 == 0)
			{
				jury.Clone.doEmote(40);
			}
			reacted++;
		}
	}

	private void ConcludeDeliveredHearing(
		CourtPersistedBook book,
		HearingCaseRecord hearing,
		long? actingFarmerId = null,
		Farmer? actingFarmer = null)
	{
		if (_config().CourtNewspaperOn)
		{
			hearing.NewspaperImagePath = NewspaperRenderer.RenderFrontPage(hearing, Display);
		}

		_lastCompletedHearing = hearing;
		CourtRules.ArchiveHearing(book, hearing);

		// 罚金扣除与破案赏金：主机本地玩家直接结算；客机由房主通过统一 SettlementId 幂等通知结算（绝不转嫁房主）
		bool isHostFarmer = actingFarmerId == null || (Game1.player != null && actingFarmerId.Value == Game1.player.UniqueMultiplayerID);
		long resolvedFarmerId = actingFarmerId ?? (Game1.player?.UniqueMultiplayerID ?? 0L);

		if (hearing.FineGold > 0)
		{
			if (isHostFarmer && Game1.player != null)
			{
				Game1.player.Money = Math.Max(0, Game1.player.Money - hearing.FineGold);
			}
			else if (!isHostFarmer && resolvedFarmerId != 0)
			{
				string settlementId = $"court-fine:{hearing.CaseId}:{resolvedFarmerId}:{Today}";
				Net?.SendFineSettlementToFarmer(resolvedFarmerId, hearing.FineGold, settlementId);
			}
		}

		// 清理 ConsequenceService 待逮捕标记（无罪或社区劳动抵债均可免于押解）
		if (hearing.Verdict is VerdictTier.Acquitted or VerdictTier.CommunityService)
		{
			ClearConsequenceArrestPending(resolvedFarmerId);
			ClearArrestPending?.Invoke(resolvedFarmerId);
		}

		// 好感调整（客机不存在时不回落至房主）
		Farmer? targetFarmer = isHostFarmer
			? (actingFarmer ?? Game1.player)
			: (actingFarmer ?? Game1.GetPlayer(resolvedFarmerId, onlyOnline: true) ?? Game1.GetPlayer(resolvedFarmerId));
		if (targetFarmer != null && !string.IsNullOrWhiteSpace(hearing.WitnessNpc))
		{
			int friendshipDelta = hearing.Verdict switch
			{
				VerdictTier.Acquitted => 40,
				VerdictTier.CommunityService => 10,
				VerdictTier.PerjuryPenalty => -60,
				_ => -20
			};
			Relationships.ChangeFriendship(targetFarmer, hearing.WitnessNpc, friendshipDelta);
		}

		// 若为模式 B 破案，发放破案赏金 500g 并感谢报案人
		if (hearing.Mode == CourtMode.SeasonalMystery && hearing.Mystery?.SolvedCorrectly == true)
		{
			if (isHostFarmer && Game1.player != null)
			{
				Game1.player.Money = (int)Math.Min(int.MaxValue, (long)Game1.player.Money + 500);
			}
			else if (!isHostFarmer && resolvedFarmerId != 0)
			{
				string bountySettlementId = $"court-bounty:{hearing.CaseId}:{resolvedFarmerId}:{Today}";
				Net?.SendFineSettlementToFarmer(resolvedFarmerId, -500, bountySettlementId);
			}
			if (targetFarmer != null && !string.IsNullOrWhiteSpace(hearing.Mystery.VictimNpc))
			{
				Relationships.ChangeFriendship(targetFarmer, hearing.Mystery.VictimNpc, 75);
			}
		}

		_ledger.RecordCivicPolicyEvent(
			string.IsNullOrWhiteSpace(hearing.WitnessNpc) ? "Lewis" : hearing.WitnessNpc,
			hearing.NewspaperHeadline,
			hearing.FineGold);

		Stage.ClearCameraFocus(0.25f);
		Dirty();
		Net?.BroadcastStateSnapshot();

		NewsHeadlineSink?.Invoke(hearing.NewspaperHeadline);
		Notices.QueueStrong(hearing.NewspaperHeadline, Tr.Get("court.title", "镇民法庭"));
	}

	private void ClearConsequenceArrestPending(long farmerId)
	{
		if (_store()?.Get(ConsequenceState.Path, ConsequenceState.Doc) is not ConsequenceState state)
		{
			return;
		}
		bool removed = state.ArrestPending.Remove(farmerId);
		if (!removed && farmerId == 0 && Game1.player != null)
		{
			removed = state.ArrestPending.Remove(Game1.player.UniqueMultiplayerID);
		}
		if (removed)
		{
			_store()?.MarkDirty(ConsequenceState.Path);
		}
	}

	// ---------------- 联机房主处理器（听证） ----------------

	internal CourtNetService.ActionReply HandleHostRemoteStart(long fromFarmerId, CourtNetService.StartHearingRequest req)
	{
		OffenseKind offense = Enum.IsDefined(typeof(OffenseKind), req.OffenseKindInt)
			? (OffenseKind)req.OffenseKindInt
			: OffenseKind.TownDisturbance;
		Farmer? remoteFarmer = Game1.GetPlayer(fromFarmerId, onlyOnline: true) ?? Game1.GetPlayer(fromFarmerId);
		string defendant = string.IsNullOrWhiteSpace(req.FarmerName) ? (remoteFarmer?.Name ?? "Farmer") : req.FarmerName;

		CourtActionResult res = req.OffenseKindInt < 0
			? StartOrResumeHearing()
			: TriggerHearing(offense, defendantName: defendant);
		return new CourtNetService.ActionReply(res.Ok, res.Message, OpenedNewspaper: res.OpenedNewspaper);
	}

	internal CourtNetService.ActionReply HandleHostRemoteTurn(long fromFarmerId, CourtNetService.HearingTurnRequest req)
	{
		if (Book is not CourtPersistedBook || Book.ActiveHearing is not HearingCaseRecord)
		{
			return new CourtNetService.ActionReply(false, Tr.Get("court.hearing.notActive", "当前没有正在进行的社区听证会。"));
		}

		Farmer? remoteFarmer = Game1.GetPlayer(fromFarmerId, onlyOnline: true) ?? Game1.GetPlayer(fromFarmerId);
		CourtActionResult res = SubmitHearingTurnInternal(req.Utterance, req.ExhibitId, req.Strategy, fromFarmerId, remoteFarmer);
		return new CourtNetService.ActionReply(res.Ok, res.Message, OpenedNewspaper: res.OpenedNewspaper);
	}

	// ---------------- 辅助构建 ----------------

	private string ResolveHearingWitness(OffenseKind offense, string? requested)
	{
		if (!string.IsNullOrWhiteSpace(requested) && _npcs.IsEnabled(requested.Trim()))
		{
			return requested.Trim();
		}
		return offense switch
		{
			OffenseKind.FencedGoods or OffenseKind.TheftCaught => "Pierre",
			OffenseKind.Brawl => "Gus",
			OffenseKind.DebtOverdue => "Clint",
			OffenseKind.AuctionBust => "Lewis",
			_ => _npcs.IsEnabled("Pierre") ? "Pierre" : "Robin"
		};
	}

	private List<EvidenceExhibit> BuildDefaultExhibitsForOffense(string caseId, OffenseKind offense, string witnessNpc, string venueName)
	{
		string witnessName = Display(witnessNpc);
		return new List<EvidenceExhibit>
		{
			new()
			{
				Id = $"{caseId}-ev1",
				Title = Tr.Get("court.ev.logbook", "镇务值班时间记录"),
				Summary = Tr.Get("court.ev.logbookDesc", "记录显示事发时段{{witness}}其实仍在另一侧柜台结账，时间线存疑。", ("witness", witnessName)),
				LocationFound = venueName,
				IsContradiction = true,
				TargetClaimKey = "timeline_mismatch",
				Collected = true,
				CollectedDay = Today
			},
			new()
			{
				Id = $"{caseId}-ev2",
				Title = Tr.Get("court.ev.receipt", "镇民目击签字条"),
				Summary = Tr.Get("court.ev.receiptDesc", "关于{{offense}}发生经过的书面简记。", ("offense", OffenseLabel(offense))),
				LocationFound = venueName,
				IsContradiction = false,
				TargetClaimKey = "",
				Collected = true,
				CollectedDay = Today
			}
		};
	}

	private static EvidenceExhibit? ResolveExhibit(HearingCaseRecord hearing, string? exhibitId)
	{
		if (string.IsNullOrWhiteSpace(exhibitId))
		{
			return null;
		}
		string id = exhibitId.Trim();
		return hearing.Exhibits.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
	}

	private static string StrategyNameFromCode(int strategy) => strategy switch
	{
		StrategyRebuttal => "rebuttal",
		StrategyPlea => "plea",
		StrategyEvidence => "evidence",
		_ => "statement"
	};

	private static bool IsEarlyVerdictCommand(string cleanUtterance)
	{
		string trimmed = cleanUtterance.Trim();
		return string.Equals(trimmed, Tr.Get("court.hearing.verdictCommand", "当庭宣判"), StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, "当庭宣判", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, "verdict", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, "deliver verdict", StringComparison.OrdinalIgnoreCase);
	}
}
