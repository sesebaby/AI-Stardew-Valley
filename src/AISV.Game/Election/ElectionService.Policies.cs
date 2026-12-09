using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AISV.Core.Config;
using AISV.Core.Election;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buffs;

namespace AISV.Game.Election;

/// <summary>镇政 Buff 生效（路灯移速、种子税减免、社区医保）、深度市政议会表决、换季扣款与违约抗议联动。</summary>
public sealed partial class ElectionService
{
	public const float DefaultSeedTaxDiscountRate = 0.15f;

	public bool IsPavedLampsActive => IsStreetlampsPolicyActive(EffectiveBook());

	public bool IsMedicalAidActive
	{
		get
		{
			ModConfig cfg = _config();
			if (!cfg.ModOn || !cfg.ElectionOn)
			{
				return false;
			}
			ElectionPersistedBook book = EffectiveBook();
			if (book.Phase == ElectionPhase.InOffice && book.ActiveBuff == TownBuffKind.CivicMedicalAid)
			{
				return true;
			}
			if ((cfg.ElectionDeepCouncilOn || book.Mode == ElectionMode.DeepCouncil) && book.Policies != null)
			{
				for (int i = 0; i < book.Policies.Count; i++)
				{
					CouncilPolicyState p = book.Policies[i];
					if (p.Kind == CouncilPolicyKind.HarveyMedical && p.IsEnacted)
					{
						return true;
					}
				}
			}
			return false;
		}
	}

	/// <summary>返回当前生效的种子/农资税费减免比例（0 或 0.15）。</summary>
	public float GetSeedDiscountRate()
	{
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return 0f;
		}
		ElectionPersistedBook book = EffectiveBook();
		if (book.Phase == ElectionPhase.InOffice && book.ActiveBuff == TownBuffKind.SeedTaxWaiver)
		{
			return DefaultSeedTaxDiscountRate;
		}
		if ((cfg.ElectionDeepCouncilOn || book.Mode == ElectionMode.DeepCouncil) && book.Policies != null)
		{
			for (int i = 0; i < book.Policies.Count; i++)
			{
				CouncilPolicyState p = book.Policies[i];
				if (p.Kind == CouncilPolicyKind.TradeTaxAdjust && p.IsEnacted)
				{
					return DefaultSeedTaxDiscountRate;
				}
			}
		}
		return 0f;
	}

	/// <summary>在购入种子/肥料后按当前镇政税率返还减免退税（供商店/采购钩子调用）。</summary>
	public int TryApplySeedTaxRebate(Item? purchasedItem, int totalPaid, Farmer? who = null)
	{
		Farmer? target = who ?? Game1.player;
		if (target == null || purchasedItem == null || totalPaid <= 0)
		{
			return 0;
		}
		float rate = GetSeedDiscountRate();
		if (rate <= 0f)
		{
			return 0;
		}
		bool isSeedOrFertilizer = purchasedItem.Category is StardewValley.Object.SeedsCategory or StardewValley.Object.fertilizerCategory;
		if (!isSeedOrFertilizer)
		{
			return 0;
		}
		int rebate = Math.Max(1, (int)MathF.Round(totalPaid * rate));
		target.Money = (int)Math.Min(int.MaxValue, (long)target.Money + rebate);
		return rebate;
	}

	/// <summary>晕倒或急救住院时应用社区医保费用减免/退还。</summary>
	public int TryApplyMedicalAid(Farmer? who, int hospitalFeeCharged)
	{
		Farmer? target = who ?? Game1.player;
		if (target == null || hospitalFeeCharged <= 0 || !IsMedicalAidActive)
		{
			return 0;
		}
		int waived = Math.Min(hospitalFeeCharged, 1000);
		target.Money = (int)Math.Min(int.MaxValue, (long)target.Money + waived);
		if (Context.IsMainPlayer)
		{
			_ledger.RecordCivicPolicyEvent(
				"Harvey",
				Tr.Get("election.ledger.medicalAid", "社区医保为{{farmer}}减免急救诊费 {{gold}}g。", ("farmer", target.Name ?? "Farmer"), ("gold", waived)),
				waived);
		}
		Notices.Queue(Tr.Get("election.notice.medicalWaived", "社区医保已生效，减免本次诊疗费 {{gold}}g。", ("gold", waived)));
		return waived;
	}

	/// <summary>表决并施行深度市政议会法案（支持 UI 整数传参或强类型枚举）。</summary>
	public ElectionActionResult EnactCouncilPolicy(int policyKindInt)
	{
		if (!Enum.IsDefined(typeof(CouncilPolicyKind), policyKindInt))
		{
			return new ElectionActionResult(false, Tr.Get("election.policy.invalid", "未知市政法案。"));
		}
		return EnactCouncilPolicy((CouncilPolicyKind)policyKindInt);
	}

	public ElectionActionResult EnactCouncilPolicy(CouncilPolicyKind kind)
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
		if (!cfg.ElectionDeepCouncilOn && EffectiveBook().Mode != ElectionMode.DeepCouncil)
		{
			return new ElectionActionResult(false, Tr.Get("election.council.lightNote", "当前为轻快竞选模式：可在设置中开启「深度市政议会模式」，解锁 14 天执政周期与 6 项金币回收法案表决。"));
		}
		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestEnactPolicy((int)kind)
				: new ElectionActionResult(false, Tr.Get("election.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		return EnactCouncilPolicyAsHost(kind, Game1.player.Money, isLocalHost: true, Game1.player.Name ?? "Farmer", Game1.player, out _);
	}

	internal ElectionNetService.ActionReply HandleHostRemoteEnactPolicy(long fromFarmerId, ElectionNetService.EnactPolicyRequest req)
	{
		if (!Enum.IsDefined(typeof(CouncilPolicyKind), req.PolicyKindInt))
		{
			return new ElectionNetService.ActionReply(false, Tr.Get("election.policy.invalid", "未知市政法案。"));
		}
		CouncilPolicyKind kind = (CouncilPolicyKind)req.PolicyKindInt;
		Farmer? actingFarmer = Game1.GetPlayer(fromFarmerId, onlyOnline: true) ?? Game1.GetPlayer(fromFarmerId);
		string actingName = string.IsNullOrWhiteSpace(req.FarmerName) ? (actingFarmer?.Name ?? "Farmer") : req.FarmerName;
		ElectionActionResult res = EnactCouncilPolicyAsHost(kind, req.AvailableGold, isLocalHost: false, actingName, actingFarmer, out int costToDeductOnClient);
		string settlementId = res.Ok && costToDeductOnClient > 0
			? $"policy:{fromFarmerId}:{(int)kind}:{Today}:{Game1.ticks}"
			: "";
		return new ElectionNetService.ActionReply(res.Ok, res.Message, costToDeductOnClient, settlementId);
	}

	private ElectionActionResult EnactCouncilPolicyAsHost(
		CouncilPolicyKind kind,
		int availableGold,
		bool isLocalHost,
		string farmerName,
		Farmer? actingFarmer,
		out int clientDeductGold)
	{
		clientDeductGold = 0;
		if (Book is not ElectionPersistedBook book)
		{
			return new ElectionActionResult(false, Tr.Get("election.err.noBook", "竞选账本尚未就绪。"));
		}

		EnsureBookInitialized(book);
		if (!_config().ElectionDeepCouncilOn && book.Mode != ElectionMode.DeepCouncil)
		{
			return new ElectionActionResult(false, Tr.Get("election.council.lightNote", "当前为轻快竞选模式：可在设置中开启「深度市政议会模式」，解锁 14 天执政周期与 6 项金币回收法案表决。"));
		}
		CouncilPolicySpec spec = ElectionRules.GetPolicySpec(kind);
		if (!ElectionRules.TryEnactPolicy(book, kind, availableGold, Today, out int remainingGold, out string reason))
		{
			string err = reason switch
			{
				"already_enacted" => Tr.Get("election.policy.already", "「{{title}}」已经施行过了。", ("title", spec.Title)),
				"insufficient_gold" => Tr.Get("election.policy.noGold", "资金不足，需要 {{gold}}g。", ("gold", spec.CostGold)),
				_ => Tr.Get("election.policy.fail", "市政法案表决未能通过。")
			};
			return new ElectionActionResult(false, err);
		}

		int spent = Math.Max(0, availableGold - remainingGold);
		if (isLocalHost && Game1.player != null)
		{
			Game1.player.Money = Math.Max(0, remainingGold);
		}
		else
		{
			clientDeductGold = spent;
		}

		// 若议会施行积极惠民法案，温和缓解失信抗议情绪
		if (book.ProtestActive && (kind is CouncilPolicyKind.PovertyStipend or CouncilPolicyKind.HarveyMedical or CouncilPolicyKind.PavedRoadsLamps))
		{
			book.BrokenPromiseCount = Math.Max(0, book.BrokenPromiseCount - 1);
			if (book.BrokenPromiseCount < ElectionRules.BrokenPromiseProtestThreshold)
			{
				book.ProtestActive = false;
				book.ProtestingNpcs.Clear();
				if (_protestActorsSeated)
				{
					ReleaseAllStageActors();
					_protestActorsSeated = false;
				}
			}
		}

		ApplyEnactedPolicySideEffects(spec, farmerName, actingFarmer);
		SyncMayorSpeedBuff();
		SyncWorldStageVisuals();
		Dirty();
		Net?.BroadcastStateSnapshot();

		Notices.QueueStrong(
			Tr.Get("election.notice.policyEnacted", "市政议会正式通过「{{title}}」！", ("title", spec.Title)),
			Tr.Get("election.title", "镇长竞选"));
		NewsHeadlineSink?.Invoke(Tr.Get("election.news.policy", "【镇政公告】由{{farmer}}推动的「{{title}}」今日起正式施行。", ("farmer", farmerName), ("title", spec.Title)));

		return new ElectionActionResult(true, Tr.Get("election.policy.ok", "已通过并施行「{{title}}」！", ("title", spec.Title)));
	}

	private void ApplyEnactedPolicySideEffects(CouncilPolicySpec spec, string farmerName, Farmer? actingFarmer)
	{
		if (spec.Kind == CouncilPolicyKind.PovertyStipend)
		{
			_ledger.RecordCivicPolicyStipend(spec.Beneficiaries, spec.CostGold, spec.Title);
		}
		else
		{
			_ledger.RecordCivicPolicyEvent(
				spec.Beneficiaries.Count > 0 ? spec.Beneficiaries[0] : "Lewis",
				Tr.Get("election.ledger.policy", "{{farmer}}出资 {{gold}}g 落实市政法案「{{title}}」。", ("farmer", farmerName), ("gold", spec.CostGold), ("title", spec.Title)),
				spec.CostGold);
		}

		if (actingFarmer != null)
		{
			foreach (string npc in spec.Beneficiaries)
			{
				Relationships.ChangeFriendship(actingFarmer, npc, 50);
			}
		}
	}

	/// <summary>记录失信违约并在达到阈值时激活星落餐吧/广场抗议（可供测试或剧情触发）。</summary>
	public bool RecordBrokenPromise(IEnumerable<string>? affectedNpcs = null)
	{
		if (!Context.IsMainPlayer || Book is not ElectionPersistedBook book)
		{
			return false;
		}
		bool protesting = ElectionRules.RecordBrokenPromise(book, affectedNpcs);
		if (protesting)
		{
			_ledger.RecordCivicPolicyEvent(
				book.ProtestingNpcs.FirstOrDefault() ?? "Pam",
				Tr.Get("election.ledger.protest", "由于市政承诺屡次爽约，居民在星落餐吧广场前举牌抗议。"));
			SeatProtestActors(book);
			Notices.QueueStrong(
				Tr.Get("election.notice.protest", "因市政失信次数过多，部分居民正在星落餐吧广场举牌抗议！"),
				Tr.Get("election.title", "镇长竞选"));
		}
		SyncWorldStageVisuals();
		Dirty();
		Net?.BroadcastStateSnapshot();
		return protesting;
	}

	/// <summary>在 AI 对话提示词里注入当前镇长、生效市政 Buff 与广场抗议摘要（MaterialFactory.VillageState）。</summary>
	public string BuildVillageStatePromptBlock()
	{
		ModConfig cfg = _config();
		if (!Context.IsWorldReady || !cfg.ModOn || !cfg.ElectionOn)
		{
			return "";
		}
		ElectionPersistedBook book = EffectiveBook();
		if (string.IsNullOrWhiteSpace(book.CurrentMayorId)
			&& book.ActiveBuff == TownBuffKind.None
			&& !book.ProtestActive
			&& !_debateStageActive)
		{
			return "";
		}

		StringBuilder sb = new();
		sb.Append("【小镇镇政】");
		string mayorDisplay = Display(string.IsNullOrWhiteSpace(book.CurrentMayorId) ? "Lewis" : book.CurrentMayorId);
		sb.Append($"现任镇长：{mayorDisplay}。");

		if (book.ActiveBuff != TownBuffKind.None && book.Phase == ElectionPhase.InOffice)
		{
			TownBuffSpec? spec = ElectionRules.TownBuffCatalog.FirstOrDefault(b => b.Kind == book.ActiveBuff);
			if (spec != null)
			{
				sb.Append($"本季生效政令：{spec.Title}。");
			}
		}

		List<string> activePolicies = new();
		foreach (CouncilPolicyState st in book.Policies)
		{
			if (st.IsEnacted)
			{
				activePolicies.Add(ElectionRules.GetPolicySpec(st.Kind).Title);
			}
		}
		if (activePolicies.Count > 0)
		{
			sb.Append("已施行议会法案：").Append(string.Join("、", activePolicies)).Append("。");
		}

		if (_debateStageActive || book.Phase == ElectionPhase.Debating)
		{
			sb.Append("今天镇广场正在举行镇长竞选辩论。");
		}
		if (book.ProtestActive)
		{
			string who = book.ProtestingNpcs.Count > 0 ? string.Join("、", book.ProtestingNpcs.Select(Display)) : "部分镇民";
			sb.Append($"因市政爽约，{who}正在星落餐吧广场举牌抗议。");
		}

		return sb.ToString();
	}

	private void ProcessSeasonRolloverIfNeeded(ElectionPersistedBook book)
	{
		int currentSeasonIdx = CurrentAbsoluteSeasonIndex();
		if (book.SeasonIndex == currentSeasonIdx)
		{
			return;
		}

		book.SeasonIndex = currentSeasonIdx;
		book.VotedThisSeason = false;
		if (book.MayorTermEndDay > 0 && Today > book.MayorTermEndDay && book.Phase == ElectionPhase.InOffice)
		{
			book.ActiveBuff = TownBuffKind.None;
			book.Phase = ElectionPhase.Idle;
		}

		if ((_config().ElectionDeepCouncilOn || book.Mode == ElectionMode.DeepCouncil) && Game1.player != null)
		{
			ElectionRules.ProcessSeasonalUpkeep(
				book,
				Game1.player.Money,
				out int remainingGold,
				out int totalSpent,
				out List<CouncilPolicyKind> repealed);

			if (totalSpent > 0)
			{
				Game1.player.Money = Math.Max(0, remainingGold);
				_ledger.RecordCivicPolicyEvent(
					"Lewis",
					Tr.Get("election.ledger.upkeepPaid", "换季拨付市政持续维护费 {{gold}}g。", ("gold", totalSpent)),
					totalSpent);
			}

			if (repealed.Count > 0)
			{
				string names = string.Join("、", repealed.Select(k => ElectionRules.GetPolicySpec(k).Title));
				_ledger.RecordCivicPolicyEvent(
					book.ProtestingNpcs.FirstOrDefault() ?? "Pam",
					Tr.Get("election.ledger.upkeepDefault", "镇财政不足，法案「{{names}}」被迫废止并引发抗议。", ("names", names)));
				Notices.QueueStrong(
					Tr.Get("election.notice.upkeepDefault", "换季财政不足，法案「{{names}}」被迫废止，居民已走上广场抗议！", ("names", names)),
					Tr.Get("election.title", "镇长竞选"));
			}

			// 若贫困资助法案仍在生效，每季自动向低收入居民发放生活补贴
			CouncilPolicyState? stipend = book.Policies.FirstOrDefault(p => p.Kind == CouncilPolicyKind.PovertyStipend && p.IsEnacted);
			if (stipend != null)
			{
				CouncilPolicySpec spec = ElectionRules.GetPolicySpec(CouncilPolicyKind.PovertyStipend);
				_ledger.RecordCivicPolicyStipend(spec.Beneficiaries, spec.CostGold / 2, spec.Title);
			}
		}

		if (IsMedicalAidActive)
		{
			_ledger.RecordCivicPolicyStipend(new[] { "Linus", "Pam", "Penny" }, 12_000, Tr.Get("election.civic.medicalRelief", "社区医保与低保补贴"), maxRecipients: 3);
		}

		Dirty();
	}

	private void SyncMayorSpeedBuff()
	{
		if (!Context.IsWorldReady || Game1.player?.buffs == null)
		{
			return;
		}

		ModConfig cfg = _config();
		bool shouldHaveBuff = cfg.ModOn && cfg.ElectionOn && !Game1.isFestival() && IsPavedLampsActive;
		bool hasBuff = Game1.player.buffs.IsApplied(MayorSpeedBuffId);

		if (!shouldHaveBuff)
		{
			if (hasBuff)
			{
				Game1.player.buffs.Remove(MayorSpeedBuffId);
			}
			return;
		}

		if (!hasBuff)
		{
			BuffEffects effects = new();
			effects.Speed.Value = 1f;
			Buff buff = new(
				id: MayorSpeedBuffId,
				source: "AISV_Election",
				displaySource: Tr.Get("election.buff.source", "镇长市政"),
				duration: Buff.ENDLESS,
				iconTexture: Game1.buffsIcons,
				iconSheetIndex: Buff.speed,
				effects: effects,
				isDebuff: false,
				displayName: Tr.Get("election.buff.paved.title", "镇道整修与夜间路灯"),
				description: Tr.Get("election.buff.paved.desc", "移速 +1，夜间广场亮起暖黄路灯。"));
			Game1.player.applyBuff(buff);
		}
	}

	private bool IsStreetlampsPolicyActive(ElectionPersistedBook book)
	{
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.ElectionOn)
		{
			return false;
		}
		if (book.Phase == ElectionPhase.InOffice && book.ActiveBuff == TownBuffKind.PavedLampsSpeed)
		{
			return true;
		}
		if ((cfg.ElectionDeepCouncilOn || book.Mode == ElectionMode.DeepCouncil) && book.Policies != null)
		{
			for (int i = 0; i < book.Policies.Count; i++)
			{
				CouncilPolicyState p = book.Policies[i];
				if (p.Kind == CouncilPolicyKind.PavedRoadsLamps && p.IsEnacted)
				{
					return true;
				}
			}
		}
		return false;
	}

	private void SyncWorldStageVisuals()
	{
		ModConfig cfg = _config();
		if (!Context.IsWorldReady || !cfg.ModOn || !cfg.ElectionOn || Game1.timeOfDay >= CurfewForceEndTime || Game1.isFestival() || Game1.eventUp)
		{
			Stage.ClearSceneVisualsOnly();
			return;
		}
		ElectionPersistedBook book = EffectiveBook();
		bool streetlamps = IsStreetlampsPolicyActive(book);
		Point anchor = _debateAnchorTile == Point.Zero ? new Point(40, 67) : _debateAnchorTile;
		Stage.SyncState(
			debateActive: _debateStageActive,
			debateVenue: "Town",
			debateAnchorTile: anchor,
			streetlampsActive: streetlamps,
			protestActive: book.ProtestActive);
	}

	// ---------------- IElectionUiBridge 查询与联机快照 ----------------

	public ElectionOverviewDto GetOverview()
	{
		ElectionPersistedBook book = EffectiveBook();
		ElectionRules.EnsurePolicyCatalog(book);
		bool isDeep = _config().ElectionDeepCouncilOn || book.Mode == ElectionMode.DeepCouncil;
		bool playerReg = book.Candidates.Any(c => c.IsPlayer && c.Unlocked);

		string mayorName = Display(string.IsNullOrWhiteSpace(book.CurrentMayorId) ? "Lewis" : book.CurrentMayorId);
		TownBuffSpec? activeSpec = ElectionRules.TownBuffCatalog.FirstOrDefault(b => b.Kind == book.ActiveBuff);
		string buffTitle = activeSpec?.Title ?? Tr.Get("election.buff.none", "暂无生效政令 Buff");
		string buffDesc = activeSpec?.Summary ?? Tr.Get("election.buff.noneDesc", "在双季镇长竞选胜出后即可从 3 项市政 Buff 中任选 1 项。");

		int seasonIdx = CurrentAbsoluteSeasonIndex();
		string nextDebateLabel;
		if (_debateStageActive || book.Phase == ElectionPhase.Debating)
		{
			nextDebateLabel = Tr.Get("election.schedule.live", "镇广场辩论正在进行中");
		}
		else if (_todayPlan.IsDebateDay)
		{
			nextDebateLabel = Tr.Get("election.schedule.today", "今日为镇长辩论日（16:00 镇广场）");
		}
		else if (seasonIdx % 2 == 1)
		{
			int day = ElectionRules.ResolveDebateDay(seasonIdx, d => Utility.isFestivalDay(d, Game1.season));
			nextDebateLabel = book.VotedThisSeason
				? Tr.Get("election.schedule.voted", "本季已完成选举（下个夏/冬第 14 天再选）")
				: Tr.Get("election.schedule.thisSeason", "本季第 {{day}} 天镇广场辩论", ("day", day));
		}
		else
		{
			nextDebateLabel = Tr.Get("election.schedule.offSeason", "双季选举：夏季 14 日 / 冬季 14 日");
		}

		List<ElectionCandidateRowDto> candRows = BuildCandidateRows(book);
		int playerGold = Game1.player?.Money ?? 0;
		List<ElectionPolicyRowDto> policyRows = new(ElectionRules.CouncilPolicyCatalog.Count);
		foreach (CouncilPolicySpec spec in ElectionRules.CouncilPolicyCatalog)
		{
			CouncilPolicyState? st = book.Policies.FirstOrDefault(p => p.Kind == spec.Kind);
			bool enacted = st?.IsEnacted ?? false;
			bool canAfford = playerGold >= spec.CostGold;
			string costLabel = spec.SeasonalUpkeep > 0
				? Tr.Get("election.policy.costUpkeep", "{{cost}}g + {{upkeep}}g/季", ("cost", spec.CostGold), ("upkeep", spec.SeasonalUpkeep))
				: (spec.CostGold > 0
					? Tr.Get("election.policy.costOnce", "{{cost}}g（一次性）", ("cost", spec.CostGold))
					: Tr.Get("election.policy.costFree", "0g（零预算）"));
			string statusTag = enacted
				? Tr.Get("election.policy.statusOn", "已施行")
				: (!isDeep
					? Tr.Get("election.cand.locked", "未解锁")
					: (canAfford ? Tr.Get("election.policy.statusReady", "可表决") : Tr.Get("election.policy.statusGold", "资金不足")));
			policyRows.Add(new ElectionPolicyRowDto(
				KindInt: (int)spec.Kind,
				Title: spec.Title,
				EffectSummary: spec.Summary,
				CostLabel: costLabel,
				IsEnacted: enacted,
				CanAfford: canAfford,
				StatusTag: statusTag));
		}

		string protestersSummary = book.ProtestingNpcs.Count > 0
			? string.Join(" · ", book.ProtestingNpcs.Select(Display))
			: "";

		List<string> recentNotes = book.DebateHistory
			.Select(t => $"R{t.TurnIndex}: {t.PitchText} ({(t.ClampedStanceScore >= 0 ? "+" : "")}{t.ClampedStanceScore})")
			.Take(6)
			.ToList();

		return new ElectionOverviewDto(
			PhaseLabel: PhaseDisplayLabel(book.Phase),
			CurrentMayorName: mayorName,
			ActiveBuffTitle: buffTitle,
			ActiveBuffDesc: buffDesc,
			NextDebateDayLabel: nextDebateLabel,
			IsDebateToday: _todayPlan.IsDebateDay,
			IsDebateLive: _debateStageActive || book.Phase == ElectionPhase.Debating,
			ModeLabel: isDeep ? Tr.Get("election.mode.deep", "深度市政议会") : Tr.Get("election.mode.light", "轻快广场辩论"),
			IsDeepCouncil: isDeep,
			HasPlayerRegistered: playerReg,
			BrokenPromiseCount: book.BrokenPromiseCount,
			ProtestActive: book.ProtestActive,
			ProtestersSummary: protestersSummary,
			Candidates: candRows,
			Policies: policyRows,
			LastTally: book.LastTally != null ? BuildBallotDto(book, isOpen: false) : null,
			RecentDebateNotes: recentNotes);
	}

	public ElectionDebateStateDto GetDebateState()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState?.Debate is ElectionDebateStateDto remoteDebate)
		{
			return remoteDebate;
		}
		ElectionPersistedBook book = EffectiveBook();
		bool active = book.Phase == ElectionPhase.Debating;
		if (!active && _debateRound <= 1 && string.IsNullOrEmpty(_opponentLine))
		{
			return ElectionDebateStateDto.Empty;
		}

		List<string> quickPitches = BuildQuickPitchesForRound(_debateRound);
		return new ElectionDebateStateDto(
			IsActive: active,
			RoundNumber: Math.Clamp(_debateRound, 1, 3),
			MaxRounds: 3,
			OpponentName: Display(_opponentId),
			OpponentId: _opponentId,
			OpponentLine: _opponentLine,
			ModeratorNote: _moderatorNote,
			PlayerApproval: _playerApproval,
			OpponentApproval: _opponentApproval,
			MoodTicker: _moodTicker,
			QuickPitches: quickPitches,
			IsAwaitingAi: _debateAwaitingAi,
			IsCompleted: book.Phase is ElectionPhase.BallotTally or ElectionPhase.BuffSelection or ElectionPhase.InOffice);
	}

	public ElectionBallotStateDto GetBallotState()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState?.Ballot is ElectionBallotStateDto remoteBallot)
		{
			return remoteBallot;
		}
		ElectionPersistedBook book = EffectiveBook();
		bool isOpen = book.Phase is ElectionPhase.BallotTally or ElectionPhase.BuffSelection;
		return BuildBallotDto(book, isOpen);
	}

	public ElectionActionResult TriggerManualPollOrJoin() => StartDebate();

	internal ElectionNetService.ElectionSyncSnapshot BuildSyncSnapshot()
	{
		ElectionPersistedBook book = Book ?? new ElectionPersistedBook();
		return new ElectionNetService.ElectionSyncSnapshot
		{
			Book = book,
			Debate = GetDebateState(),
			Ballot = BuildBallotDto(book, book.Phase is ElectionPhase.BallotTally or ElectionPhase.BuffSelection),
			DebateStageActive = _debateStageActive,
			DebateAnchorX = _debateAnchorTile.X,
			DebateAnchorY = _debateAnchorTile.Y,
			StreetlampsActive = IsStreetlampsPolicyActive(book),
			ProtestActive = book.ProtestActive
		};
	}

	internal void ApplyRemoteSyncSnapshot(ElectionNetService.ElectionSyncSnapshot snap)
	{
		if (snap == null || Context.IsMainPlayer)
		{
			return;
		}
		_debateStageActive = snap.DebateStageActive;
		_debateAnchorTile = new Point(snap.DebateAnchorX, snap.DebateAnchorY);
		SyncMayorSpeedBuff();
		Stage.SyncState(
			debateActive: snap.DebateStageActive,
			debateVenue: "Town",
			debateAnchorTile: _debateAnchorTile,
			streetlampsActive: snap.StreetlampsActive,
			protestActive: snap.Book?.ProtestActive ?? snap.ProtestActive);
	}
}
