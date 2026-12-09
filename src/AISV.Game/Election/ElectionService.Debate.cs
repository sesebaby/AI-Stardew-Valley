using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Election;
using AISV.Core.Social.Personality;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Election;

/// <summary>3 轮镇广场辩论流程、AI 立场裁判（含离线兜底）、观众反应气泡与 40/40/20 黑板开票。</summary>
public sealed partial class ElectionService
{
	private const int MaxDebateRounds = 3;
	private long _aiRequestSeq;

	public ElectionActionResult RegisterPlayer()
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.disabled", "镇长竞选功能尚未开启。"));
		}
		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestRegisterPlayer()
				: new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not ElectionPersistedBook book)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.noBook", "竞选账本尚未就绪。"));
		}

		EnsureBookInitialized(book);
		RefreshCandidates(book, forcePlayerRegistered: true);
		Dirty();
		Net?.BroadcastStateSnapshot();
		return new ElectionActionResult(true, Tr.Get("election.register.ok", "已正式登记参选鹈鹕镇镇长！"));
	}

	public ElectionActionResult StartOrResumeDebate()
		=> StartDebate(forceRestart: false);

	public ElectionActionResult StartDebate()
		=> StartDebate(forceRestart: false);

	public ElectionActionResult StartDebate(bool forceRestart)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.disabled", "镇长竞选功能尚未开启。"));
		}
		if (Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.festival", "节庆或剧情演出期间暂停广场辩论。"));
		}
		if (Game1.timeOfDay >= CurfewForceEndTime)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.curfew", "夜深了，明日再来镇广场主持辩论。"));
		}

		if (!Context.IsMainPlayer)
		{
			ElectionPersistedBook remoteBook = EffectiveBook();
			if (!forceRestart && remoteBook.Phase == ElectionPhase.Debating && remoteBook.DebateHistory.Count < MaxDebateRounds)
			{
				return new ElectionActionResult(true, Tr.Get("election.schedule.live", "镇广场辩论正在进行中"));
			}
			return Net != null
				? Net.RequestStartDebate()
				: new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not ElectionPersistedBook book)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.noBook", "竞选账本尚未就绪。"));
		}

		EnsureBookInitialized(book);
		RefreshCandidates(book, forcePlayerRegistered: true);

		// 若本场辩论正在进行中且尚未结束，恢复现有回合与记录，不清空已发言进度
		if (!forceRestart && book.Phase == ElectionPhase.Debating && book.DebateHistory.Count < MaxDebateRounds)
		{
			_debateRound = Math.Clamp(book.DebateHistory.Count + 1, 1, MaxDebateRounds);
			if (string.IsNullOrWhiteSpace(_opponentId))
			{
				_opponentId = PickPrimaryOpponent(book);
			}
			if (book.DebateHistory.Count > 0)
			{
				DebateTurnRecord last = book.DebateHistory[^1];
				if (string.IsNullOrWhiteSpace(_opponentLine))
				{
					_opponentLine = last.RivalRebuttal;
				}
				if (string.IsNullOrWhiteSpace(_moderatorNote))
				{
					_moderatorNote = last.ModeratorReaction;
				}
			}
			if (string.IsNullOrWhiteSpace(_opponentLine))
			{
				_opponentLine = Tr.Get(
					"election.debate.openRival",
					"我是{{name}}——今天站上讲台，只谈能给小镇真正落地的事。",
					("name", Display(_opponentId)));
			}
			if (string.IsNullOrWhiteSpace(_moderatorNote))
			{
				_moderatorNote = Tr.Get(
					"election.debate.openMod",
					"刘易斯敲响铜铃：第 1 / 3 轮镇广场辩论正式开始，请阐述你的市政主张！");
			}
			if (!_debateStageActive)
			{
				SeatDebateStageActors(book);
				_debateStageActive = true;
				SyncWorldStageVisuals();
				Net?.BroadcastStateSnapshot();
			}
			return new ElectionActionResult(true, Tr.Get("election.schedule.live", "镇广场辩论正在进行中"));
		}

		book.CycleId++;
		book.Phase = ElectionPhase.Debating;
		book.DebateHistory.Clear();
		foreach (ElectionCandidate cand in book.Candidates)
		{
			cand.StanceScoreSum = 0;
			if (cand.IsPlayer)
			{
				cand.PlatformVector = new CivicVector(0.5f, 0.5f, 0.5f, 0.5f);
			}
		}

		_debateRound = 1;
		_playerApproval = 50;
		_opponentApproval = 50;
		_debateAwaitingAi = false;
		_aiRequestSeq++;
		_opponentId = PickPrimaryOpponent(book);
		_opponentLine = Tr.Get(
			"election.debate.openRival",
			"我是{{name}}——今天站上讲台，只谈能给小镇真正落地的事。",
			("name", Display(_opponentId)));
		_moderatorNote = Tr.Get(
			"election.debate.openMod",
			"刘易斯敲响铜铃：第 1 / 3 轮镇广场辩论正式开始，请阐述你的市政主张！");
		_moodTicker = Tr.Get("election.debate.tickerOpen", "镇广场已支起橡木演讲台，乡亲们正等着你的开场陈述。");

		SeatDebateStageActors(book);
		_debateStageActive = true;
		Dirty();
		SyncWorldStageVisuals();
		Stage.TriggerDebateGavelOrBell(new Vector2(_debateAnchorTile.X * 64f + 32f, _debateAnchorTile.Y * 64f + 32f));
		Net?.BroadcastStateSnapshot();

		Notices.QueueStrong(
			Tr.Get("election.notice.debateStarted", "镇广场三轮镇长辩论已开锣！"),
			Tr.Get("election.title", "镇长竞选"));
		return new ElectionActionResult(true, Tr.Get("election.debate.started", "镇广场辩论已开场，请发表第 1 轮演讲！"));
	}

	public ElectionActionResult SubmitDebatePitch(string pitch)
	{
		CivicAxis inferred = InferFocusFromPitchOrRound(pitch, _debateRound);
		return SubmitDebatePitch(pitch, inferred);
	}

	public ElectionActionResult SubmitDebatePitch(string pitch, CivicAxis focusAxis)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.disabled", "镇长竞选功能尚未开启。"));
		}

		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestDebateTurn(pitch, (int)focusAxis)
				: new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not ElectionPersistedBook book)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.noBook", "竞选账本尚未就绪。"));
		}
		if (book.Phase != ElectionPhase.Debating)
		{
			return new ElectionActionResult(false, Tr.Get("election.debate.notActive", "当前尚未处于广场辩论阶段。"));
		}
		if (_debateAwaitingAi)
		{
			return new ElectionActionResult(false, Tr.Get("election.debate.awaiting", "裁判正在整理上一轮反应，请稍候。"));
		}

		(string cleanPitch, _) = ElectionPromptBuilder.SanitizePlayerPitch(pitch);
		if (string.IsNullOrWhiteSpace(cleanPitch))
		{
			return new ElectionActionResult(false, Tr.Get("election.debate.emptyPitch", "请先输入或点选一条演讲立场。"));
		}

		int roundIdx = Math.Clamp(book.DebateHistory.Count + 1, 1, MaxDebateRounds);
		List<string> audienceNames = _stageClones
			.Where(a => !a.IsCandidate)
			.Select(a => Display(a.NpcName))
			.ToList();

		if (cfg.AiOn && Ai != null)
		{
			DocumentStore? expectedStore = _store();
			int expectedCycle = book.CycleId;
			int expectedDay = Today;
			long seq = ++_aiRequestSeq;
			_debateAwaitingAi = true;
			_moodTicker = Tr.Get("election.debate.judging", "台下乡亲正在交换眼神、权衡你的方案…");
			Net?.BroadcastStateSnapshot();

			(string sysPrompt, string userPrompt, _) = ElectionPromptBuilder.BuildStanceJudgePrompt(
				cleanPitch,
				focusAxis,
				Display(_opponentId),
				audienceNames);

			Task.Run(async () =>
			{
				(int ClampedScore, CivicVector InferredVector, string ModeratorReaction, string RivalRebuttal) parsed;
				try
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(Math.Clamp(cfg.ChatWaitSeconds, 10, 45)));
					AiResult res = await Ai.SendAsync(
						new ChatRequest("election_stance", sysPrompt, userPrompt, 420, 0.0f),
						cts.Token).ConfigureAwait(false);
					parsed = ElectionPromptBuilder.ParseLlmStanceResponse(res.Ok ? res.Text : null, cleanPitch, focusAxis);
				}
				catch
				{
					parsed = ElectionPromptBuilder.EvaluateOfflineStance(cleanPitch, focusAxis);
				}

				MainThread.Run(() =>
				{
					if (seq != _aiRequestSeq)
					{
						return;
					}
					_debateAwaitingAi = false;
					ModConfig liveCfg = _config();
					if (!Context.IsWorldReady
						|| !ReferenceEquals(_store(), expectedStore)
						|| Book is not ElectionPersistedBook liveBook
						|| liveBook.CycleId != expectedCycle
						|| Today != expectedDay
						|| !_debateStageActive
						|| Game1.timeOfDay >= CurfewForceEndTime
						|| Game1.isFestival()
						|| Game1.eventUp
						|| !liveCfg.ModOn
						|| !liveCfg.ElectionOn)
					{
						return;
					}
					ApplyDebateTurnOutcome(liveBook, roundIdx, cleanPitch, focusAxis, parsed.ClampedScore, parsed.InferredVector, parsed.ModeratorReaction, parsed.RivalRebuttal);
				});
			});

			return new ElectionActionResult(true, Tr.Get("election.debate.submitted", "第 {{round}} 轮发言已送出，等待广场回应…", ("round", roundIdx)));
		}

		var offline = ElectionPromptBuilder.EvaluateOfflineStance(cleanPitch, focusAxis);
		ApplyDebateTurnOutcome(book, roundIdx, cleanPitch, focusAxis, offline.ClampedScore, offline.InferredVector, offline.ModeratorReaction, offline.RivalRebuttal);
		return new ElectionActionResult(true, Tr.Get("election.debate.turnOk", "第 {{round}} 轮辩论已完成！", ("round", roundIdx)));
	}

	public ElectionActionResult PickWinnerBuff(int buffKindInt)
	{
		if (!Enum.IsDefined(typeof(TownBuffKind), buffKindInt) || (TownBuffKind)buffKindInt == TownBuffKind.None)
		{
			return new ElectionActionResult(false, Tr.Get("election.buff.invalid", "无效的镇政 Buff 选择。"));
		}
		return PickWinnerBuff((TownBuffKind)buffKindInt);
	}

	public ElectionActionResult PickWinnerBuff(TownBuffKind buff)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.notReady", "尚未进入存档。"));
		}
		if (buff == TownBuffKind.None)
		{
			return new ElectionActionResult(false, Tr.Get("election.buff.invalid", "无效的镇政 Buff 选择。"));
		}
		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestPickBuff((int)buff)
				: new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not ElectionPersistedBook book)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.noBook", "竞选账本尚未就绪。"));
		}
		if (!ElectionRules.ApplyBuffSelection(book, buff, Today, ElectionRules.DefaultTermDays))
		{
			return new ElectionActionResult(false, Tr.Get("election.buff.fail", "无法应用所选镇政 Buff。"));
		}

		TownBuffSpec? spec = ElectionRules.TownBuffCatalog.FirstOrDefault(b => b.Kind == buff);
		string title = spec?.Title ?? buff.ToString();
		_ledger.RecordCivicPolicyEvent(
			"Lewis",
			Tr.Get("election.ledger.buffPicked", "新任镇长颁布本季市政令：「{{title}}」。", ("title", title)));

		ConcludeDebateStageOnly();
		SyncMayorSpeedBuff();
		SyncWorldStageVisuals();
		Dirty();
		Net?.BroadcastStateSnapshot();

		Notices.QueueStrong(
			Tr.Get("election.notice.buffActive", "市政政令「{{title}}」现已在鹈鹕镇生效！", ("title", title)),
			Tr.Get("election.title", "镇长竞选"));
		NewsHeadlineSink?.Invoke(Tr.Get("election.news.buff", "【镇政快讯】新任镇长颁布「{{title}}」。", ("title", title)));
		return new ElectionActionResult(true, Tr.Get("election.buff.ok", "已启用镇政 Buff「{{title}}」！", ("title", title)));
	}

	// ---------------- 辩论回合推进 & 开票 ----------------

	private void ApplyDebateTurnOutcome(
		ElectionPersistedBook book,
		int roundIdx,
		string cleanPitch,
		CivicAxis focusAxis,
		int clampedScore,
		CivicVector inferredVector,
		string moderatorReaction,
		string rivalRebuttal)
	{
		if (book.Phase != ElectionPhase.Debating)
		{
			return;
		}

		book.DebateHistory.Add(new DebateTurnRecord
		{
			TurnIndex = roundIdx,
			SpeakerId = "Player",
			PitchText = cleanPitch,
			FocusAxis = focusAxis,
			ClampedStanceScore = clampedScore,
			InferredVector = inferredVector,
			ModeratorReaction = moderatorReaction,
			RivalRebuttal = rivalRebuttal
		});

		ElectionCandidate? playerCand = book.Candidates.FirstOrDefault(c => c.IsPlayer);
		if (playerCand != null)
		{
			playerCand.StanceScoreSum += clampedScore;
			CivicVector prev = (playerCand.PlatformVector ?? new CivicVector(0.5f, 0.5f, 0.5f, 0.5f)).Clamped();
			CivicVector next = inferredVector.Clamped();
			float blend = 1f / Math.Max(1, book.DebateHistory.Count);
			playerCand.PlatformVector = new CivicVector(
				prev.Medical * (1f - blend) + next.Medical * blend,
				prev.Infra * (1f - blend) + next.Infra * blend,
				prev.Commerce * (1f - blend) + next.Commerce * blend,
				prev.Welfare * (1f - blend) + next.Welfare * blend).Clamped();
		}

		_playerApproval = Math.Clamp(_playerApproval + clampedScore * 3, 5, 98);
		_opponentApproval = Math.Clamp(_opponentApproval - clampedScore + 2, 5, 95);
		_moderatorNote = moderatorReaction;
		_opponentLine = rivalRebuttal;
		_moodTicker = clampedScore >= 3
			? Tr.Get("election.debate.moodGood", "广场掌声热烈，不少乡亲对你的方案频频点头！")
			: (clampedScore <= -1
				? Tr.Get("election.debate.moodBoo", "前排传来嘘声与质疑，大家对可行性不太买账。")
				: Tr.Get("election.debate.moodMid", "台下议论纷纷，各派乡亲还在观望最终方案。"));

		TriggerStageDebateReactions(clampedScore, inferredVector, rivalRebuttal);

		if (book.DebateHistory.Count >= MaxDebateRounds)
		{
			FinalizeBallotTally(book);
		}
		else
		{
			_debateRound = book.DebateHistory.Count + 1;
		}

		Dirty();
		Net?.BroadcastStateSnapshot();
	}

	private void TriggerStageDebateReactions(int clampedScore, CivicVector inferredVector, string rivalRebuttal)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null || !string.Equals(Game1.currentLocation.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}

		StageActor? rivalActor = _stageClones.FirstOrDefault(a => a.IsCandidate && string.Equals(a.NpcName, _opponentId, StringComparison.OrdinalIgnoreCase))
			?? _stageClones.FirstOrDefault(a => a.IsCandidate);
		if (rivalActor != null && !string.IsNullOrWhiteSpace(rivalRebuttal))
		{
			NpcSpeech.Say(rivalActor.Clone, rivalRebuttal, 3200);
		}

		int reacted = 0;
		for (int i = 0; i < _stageClones.Count && reacted < 4; i++)
		{
			StageActor actor = _stageClones[i];
			if (actor.IsCandidate || actor.IsProtester)
			{
				continue;
			}
			float match = ElectionRules.InterestVectorFor(actor.NpcName).CosineSimilarity(inferredVector);
			bool approves = clampedScore >= 2 && match >= 0.45f || clampedScore >= 5;
			if (approves)
			{
				actor.Clone.doEmote(20);
				NpcSpeech.Say(actor.Clone, Tr.Get("election.audience.approve", "说得好！我投你一票！"), 2600);
				Stage.TriggerApprovalBurst(actor.WorldPos);
			}
			else if (clampedScore <= 0 || match < 0.35f)
			{
				actor.Clone.doEmote(12);
				NpcSpeech.Say(actor.Clone, Tr.Get("election.audience.boo", "嘘——这账能算得过来吗？"), 2600);
				Stage.TriggerBooBurst(actor.WorldPos);
			}
			reacted++;
		}
	}

	private void FinalizeBallotTally(ElectionPersistedBook book)
	{
		List<VoterBallotInput> voters = BuildTownVoterInputs(book);
		ElectionTallyResult tally = ElectionRules.TallyElection(book.Candidates, voters);
		book.LastTally = tally;
		book.VotedThisSeason = true;

		if (!string.IsNullOrWhiteSpace(tally.WinnerId))
		{
			book.CurrentMayorId = tally.WinnerId;
		}

		int totalVotes = Math.Max(1, tally.OrderedVotes.Count);
		foreach (ElectionCandidate cand in book.Candidates)
		{
			int votes = tally.CountsByCandidate.GetValueOrDefault(cand.Id);
			cand.SupportEstimate = MathF.Round((votes * 100f) / totalVotes, 1);
		}

		bool playerWon = string.Equals(tally.WinnerId, "Player", StringComparison.OrdinalIgnoreCase);
		if (playerWon && book.Mode == ElectionMode.LightDebate)
		{
			book.Phase = ElectionPhase.BuffSelection;
			_moodTicker = Tr.Get("election.tally.playerWin", "恭喜胜选！请从黑板三项镇政 Buff 中择一施行。");
		}
		else
		{
			book.Phase = ElectionPhase.InOffice;
			book.MayorTermEndDay = Today + ElectionRules.DefaultTermDays;
			if (!playerWon)
			{
				book.ActiveBuff = DefaultNpcMayorBuff(tally.WinnerId);
			}
			else if (book.ActiveBuff == TownBuffKind.None)
			{
				book.ActiveBuff = TownBuffKind.SeedTaxWaiver;
			}
			_moodTicker = Tr.Get("election.tally.npcWin", "{{name}}当选本届镇长！", ("name", Display(tally.WinnerId)));
		}

		string headline = playerWon
			? Tr.Get("election.news.playerWon", "【镇长开票】{{player}}在广场辩论后高票当选鹈鹕镇新任镇长！", ("player", Game1.player?.Name ?? "Farmer"))
			: Tr.Get("election.news.npcWon", "【镇长开票】{{mayor}}以微弱优势当选新一届鹈鹕镇镇长。", ("mayor", Display(tally.WinnerId)));
		NewsHeadlineSink?.Invoke(headline);
		Notices.QueueStrong(headline, Tr.Get("election.title", "镇长竞选"));
		_ledger.RecordCivicPolicyEvent(
			string.IsNullOrWhiteSpace(tally.WinnerId) || playerWon ? "Lewis" : tally.WinnerId,
			headline);
	}

	private List<VoterBallotInput> BuildTownVoterInputs(ElectionPersistedBook book)
	{
		List<ElectionCandidate> eligible = ElectionRules.EligibleCandidates(book.Candidates);
		List<VoterBallotInput> inputs = new();
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc == null || !npc.IsVillager || NpcBusy.IsStandIn(npc) || string.IsNullOrWhiteSpace(npc.Name))
			{
				continue;
			}
			if (!_npcs.IsEnabled(npc.Name) || !seen.Add(npc.Name))
			{
				continue;
			}

			Dictionary<string, float> affinity = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, int> stance = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, float> rep = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, float> rumor = new(StringComparer.OrdinalIgnoreCase);

			int playerEffectiveHearts = _relationships.EffectiveHearts(npc.Name);
			int enmityHearts = _relationships.EnmityHearts(npc.Name);
			NpcPersonalityState? pState = _social.Personality.Find(npc.Name);
			float playerRep = Math.Clamp(0.55f + (playerEffectiveHearts - enmityHearts * 1.5f) * 0.04f, 0.10f, 0.98f);

			foreach (ElectionCandidate cand in eligible)
			{
				if (cand.IsPlayer)
				{
					affinity[cand.Id] = Math.Clamp(playerEffectiveHearts, 0, 10);
					stance[cand.Id] = Math.Clamp(cand.StanceScoreSum, -10, 10);
					rep[cand.Id] = playerRep;
					rumor[cand.Id] = enmityHearts > 0 ? -Math.Min(6f, enmityHearts * 1.5f) : 0f;
				}
				else
				{
					float baseNpcHeart = string.Equals(cand.Id, "Lewis", StringComparison.OrdinalIgnoreCase) ? 5.0f : 4.5f;
					if (pState != null && pState.Traits.TryGetValue("kindness", out PersonalityTraitState? kindness) && kindness.Level > 0.2f)
					{
						baseNpcHeart += 0.5f;
					}
					affinity[cand.Id] = baseNpcHeart;
					stance[cand.Id] = 2;
					rep[cand.Id] = string.Equals(cand.Id, "Morris", StringComparison.OrdinalIgnoreCase) ? 0.42f : 0.62f;
					rumor[cand.Id] = 0f;
				}
			}

			inputs.Add(new VoterBallotInput(
				VoterNpc: npc.Name,
				CandidateAffinityHearts: affinity,
				CandidateStanceScores: stance,
				CandidateReputation01: rep,
				CandidateRumorDelta: rumor,
				BrokenPromiseCount: book.BrokenPromiseCount));
		}

		return inputs;
	}

	private void ConcludeDebateStageOnly()
	{
		_debateStageActive = false;
		_debateAwaitingAi = false;
		_aiRequestSeq++;
		if (Context.IsMainPlayer && Book is ElectionPersistedBook book && book.Phase == ElectionPhase.Debating)
		{
			book.Phase = ElectionPhase.Idle;
			Dirty();
		}
		ReleaseAllStageActors();
		SyncWorldStageVisuals();
		Net?.BroadcastStateSnapshot();
	}

	// ---------------- 联机房主处理器 ----------------

	internal ElectionNetService.ActionReply HandleHostRemoteRegister(long fromFarmerId, ElectionNetService.RegisterRequest req)
	{
		ElectionActionResult res = RegisterPlayer();
		return new ElectionNetService.ActionReply(res.Ok, res.Message);
	}

	internal ElectionNetService.ActionReply HandleHostRemoteStartDebate(long fromFarmerId, ElectionNetService.StartDebateRequest req)
	{
		ElectionActionResult res = StartOrResumeDebate();
		return new ElectionNetService.ActionReply(res.Ok, res.Message);
	}

	internal ElectionNetService.ActionReply HandleHostRemoteDebateTurn(long fromFarmerId, ElectionNetService.DebateTurnRequest req)
	{
		CivicAxis axis = Enum.IsDefined(typeof(CivicAxis), req.FocusAxisInt)
			? (CivicAxis)req.FocusAxisInt
			: InferFocusFromPitchOrRound(req.PitchText, _debateRound);
		ElectionActionResult res = SubmitDebatePitch(req.PitchText, axis);
		return new ElectionNetService.ActionReply(res.Ok, res.Message);
	}

	internal ElectionNetService.ActionReply HandleHostRemotePickBuff(long fromFarmerId, ElectionNetService.PickBuffRequest req)
	{
		ElectionActionResult res = PickWinnerBuff(req.BuffKindInt);
		return new ElectionNetService.ActionReply(res.Ok, res.Message);
	}

	// ---------------- UI 辅助映射 ----------------

	private List<ElectionCandidateRowDto> BuildCandidateRows(ElectionPersistedBook book)
	{
		List<ElectionCandidateRowDto> rows = new(book.Candidates.Count);
		string winnerId = book.LastTally?.WinnerId ?? "";
		foreach (ElectionCandidate cand in book.Candidates)
		{
			CivicAxis dominant = (cand.PlatformVector ?? new CivicVector(0.5f, 0.5f, 0.5f, 0.5f)).DominantAxis();
			rows.Add(new ElectionCandidateRowDto(
				Id: cand.Id,
				Name: cand.IsPlayer ? (Game1.player?.Name ?? cand.DisplayName) : Display(cand.Id),
				Platform: cand.PlatformSummary,
				SupportPct: (int)MathF.Round(cand.SupportEstimate),
				IsPlayer: cand.IsPlayer,
				IsIncumbent: string.Equals(cand.Id, book.CurrentMayorId, StringComparison.OrdinalIgnoreCase),
				IsUnlocked: cand.Unlocked,
				IsWinner: !string.IsNullOrEmpty(winnerId) && string.Equals(cand.Id, winnerId, StringComparison.OrdinalIgnoreCase),
				BuffFocusTag: AxisDisplayTag(dominant)));
		}
		return rows;
	}

	private ElectionBallotStateDto BuildBallotDto(ElectionPersistedBook book, bool isOpen)
	{
		ElectionTallyResult? tally = book.LastTally;
		if (tally == null)
		{
			return ElectionBallotStateDto.Empty with { IsOpen = isOpen };
		}
		int total = tally.OrderedVotes.Count;
		int suspenseStart = tally.UsedSuspenseLastThree ? Math.Max(0, total - 3) : total;
		List<ElectionBallotTokenDto> tokens = new(total);
		for (int i = 0; i < total; i++)
		{
			BallotVoteEntry v = tally.OrderedVotes[i];
			tokens.Add(new ElectionBallotTokenDto(
				VoterNpc: Display(v.VoterNpc),
				CandidateId: v.CandidateId,
				WeightScore: (int)MathF.Round(v.TotalScore),
				IsSuspenseTail: i >= suspenseStart));
		}

		TownBuffSpec? buffSpec = ElectionRules.TownBuffCatalog.FirstOrDefault(b => b.Kind == book.ActiveBuff);
		return new ElectionBallotStateDto(
			IsOpen: isOpen,
			Title: Tr.Get("election.ballot.title", "鹈鹕镇广场开票黑板"),
			Subtitle: tally.UsedSuspenseLastThree
				? Tr.Get("election.ballot.suspense", "最后 3 票决定胜负归属…")
				: Tr.Get("election.ballot.summary", "全部镇民选票统计完毕"),
			Candidates: BuildCandidateRows(book),
			BallotTokens: tokens,
			RevealedCount: total,
			IsTallyFinished: true,
			WinnerId: tally.WinnerId,
			WinnerName: Display(tally.WinnerId),
			IsPlayerWinner: string.Equals(tally.WinnerId, "Player", StringComparison.OrdinalIgnoreCase),
			SelectedBuff: buffSpec?.Title ?? "");
	}

	private static string PickPrimaryOpponent(ElectionPersistedBook book)
	{
		foreach (string id in new[] { "Pierre", "Robin", "Morris", "Lewis" })
		{
			if (book.Candidates.Any(c => c.Unlocked && !c.IsPlayer && string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
			{
				return id;
			}
		}
		return "Lewis";
	}

	private static CivicAxis InferFocusFromPitchOrRound(string? pitch, int round)
	{
		if (!string.IsNullOrWhiteSpace(pitch))
		{
			if (pitch.Contains("路", StringComparison.OrdinalIgnoreCase) || pitch.Contains("灯", StringComparison.OrdinalIgnoreCase) || pitch.Contains("infra", StringComparison.OrdinalIgnoreCase))
			{
				return CivicAxis.Infra;
			}
			if (pitch.Contains("医", StringComparison.OrdinalIgnoreCase) || pitch.Contains("诊", StringComparison.OrdinalIgnoreCase) || pitch.Contains("med", StringComparison.OrdinalIgnoreCase))
			{
				return CivicAxis.Medical;
			}
			if (pitch.Contains("税", StringComparison.OrdinalIgnoreCase) || pitch.Contains("商", StringComparison.OrdinalIgnoreCase) || pitch.Contains("种子", StringComparison.OrdinalIgnoreCase))
			{
				return CivicAxis.Commerce;
			}
			if (pitch.Contains("贫", StringComparison.OrdinalIgnoreCase) || pitch.Contains("低保", StringComparison.OrdinalIgnoreCase) || pitch.Contains("民生", StringComparison.OrdinalIgnoreCase))
			{
				return CivicAxis.Welfare;
			}
		}
		return (round % 3) switch
		{
			1 => CivicAxis.Infra,
			2 => CivicAxis.Commerce,
			_ => CivicAxis.Medical
		};
	}

	private static List<string> BuildQuickPitchesForRound(int round) => (round % 3) switch
	{
		1 => new List<string>
		{
			Tr.Get("election.quick.1a", "优先翻修小镇石板路并加装夜间暖黄路灯，让大伙走夜路更稳当。"),
			Tr.Get("election.quick.1b", "减免种子与农资摊位税负，鼓励乡亲把好收成带回广场集市。"),
			Tr.Get("election.quick.1c", "拨款支持哈维诊所急救医保，再也不怕深夜晕倒掏空家底。")
		},
		2 => new List<string>
		{
			Tr.Get("election.quick.2a", "每季从镇财政为手头紧的乡亲发放民生补助，谁都不能落单。"),
			Tr.Get("election.quick.2b", "扩大本地农产与小店商贸补贴，让杂货店和餐吧生意更红火。"),
			Tr.Get("election.quick.2c", "按账本透明拨款修路点灯，每一分市政预算都接受大伙监督。")
		},
		_ => new List<string>
		{
			Tr.Get("election.quick.3a", "我承诺上任后兑现每一条市政法案，让诊所、路灯和低保账本一起落地。"),
			Tr.Get("election.quick.3b", "不搞虚头巴脑的口号，农场实绩和镇民口碑就是我的担保。"),
			Tr.Get("election.quick.3c", "无论最后票数如何，我都愿意和各位邻里一起把鹈鹕镇打理得更暖和。")
		}
	};

	private static TownBuffKind DefaultNpcMayorBuff(string mayorId) => mayorId switch
	{
		"Robin" => TownBuffKind.PavedLampsSpeed,
		"Harvey" => TownBuffKind.CivicMedicalAid,
		_ => TownBuffKind.SeedTaxWaiver
	};

	private static string AxisDisplayTag(CivicAxis axis) => axis switch
	{
		CivicAxis.Medical => Tr.Get("election.axis.medical", "医疗"),
		CivicAxis.Infra => Tr.Get("election.axis.infra", "基建"),
		CivicAxis.Commerce => Tr.Get("election.axis.commerce", "商贸"),
		_ => Tr.Get("election.axis.welfare", "民生")
	};

	private static string PhaseDisplayLabel(ElectionPhase phase) => phase switch
	{
		ElectionPhase.Campaigning => Tr.Get("election.phase.campaign", "竞选预热"),
		ElectionPhase.Debating => Tr.Get("election.phase.debate", "广场辩论中"),
		ElectionPhase.BallotTally => Tr.Get("election.phase.tally", "黑板开票"),
		ElectionPhase.BuffSelection => Tr.Get("election.phase.buffSelect", "选择执政 Buff"),
		ElectionPhase.InOffice => Tr.Get("election.phase.office", "镇长执政期"),
		_ => Tr.Get("election.phase.idle", "休会期")
	};
}
