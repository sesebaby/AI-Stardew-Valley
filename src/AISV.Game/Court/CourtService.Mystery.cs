using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Court;
using AISV.Core.Text;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Court;

/// <summary>模式 B 每季动态悬案生成、世界闪光物证搜集与公开指认真凶裁定。</summary>
public sealed partial class CourtService
{
	private static readonly string[] MysteryNpcCandidates =
	{
		"Pierre", "Lewis", "Clint", "Gus", "Robin", "Demetrius",
		"Harvey", "Willy", "Marnie", "Emily", "Shane", "Haley", "Sam", "Abigail", "Maru", "Sebastian"
	};

	private static readonly IReadOnlyDictionary<string, Point[]> PreferredClueTilesByLocation =
		new Dictionary<string, Point[]>(StringComparer.OrdinalIgnoreCase)
		{
			["Town"] = new Point[] { new(34, 68) },
			["CommunityCenter"] = new Point[] { new(31, 12) },
			["Saloon"] = new Point[] { new(14, 18) },
			["SeedShop"] = new Point[] { new(8, 22) },
			["Blacksmith"] = new Point[] { new(5, 14) },
			["ArchaeologyHouse"] = new Point[] { new(12, 11) },
			["Hospital"] = new Point[] { new(8, 15) },
			["FishShop"] = new Point[] { new(5, 6) },
			["ScienceHouse"] = new Point[] { new(8, 20) },
			["Mountain"] = new Point[] { new(122, 13) },
			["HaleyHouse"] = new Point[] { new(15, 16), new(8, 17), new(18, 16), new(12, 18) }
		};

	private void EnsureSeasonalMysteryIfEnabled(CourtPersistedBook book)
	{
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.CourtMysteryOn)
		{
			return;
		}
		int seasonIdx = CurrentAbsoluteSeasonIndex();
		if (book.ActiveMystery != null && (!book.ActiveMystery.Resolved || book.ActiveMystery.SeasonIndex == seasonIdx))
		{
			return;
		}

		List<string> available = new();
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < MysteryNpcCandidates.Length; i++)
		{
			string npc = MysteryNpcCandidates[i];
			if (IsEligibleAdultVillager(Game1.getCharacterFromName(npc)) && seen.Add(npc))
			{
				available.Add(npc);
			}
		}
		List<string> dynamicExtras = new();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (IsEligibleAdultVillager(n) && seen.Add(n.Name))
			{
				dynamicExtras.Add(n.Name);
			}
		}
		dynamicExtras.Sort(StringComparer.OrdinalIgnoreCase);
		available.AddRange(dynamicExtras);

		int seed = unchecked((int)(Game1.uniqueIDForThisGame ^ (Game1.uniqueIDForThisGame >> 32)));
		int counter = book.TotalMysteriesSolved + (book.History?.Count ?? 0) + 1;
		book.ActiveMystery = CourtRules.GenerateSeasonalMystery(seed, seasonIdx, counter, available);
		Dirty();
	}

	public CourtActionResult InspectMysteryClue(string exhibitId)
		=> InspectMysteryClueInternal(exhibitId, playLocalEffects: true);

	private CourtActionResult InspectMysteryClueInternal(string exhibitId, bool playLocalEffects)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.CourtMysteryOn)
		{
			return new CourtActionResult(false, Tr.Get("court.mystery.disabled", "小镇悬案调查模式尚未开启。"));
		}
		if (string.IsNullOrWhiteSpace(exhibitId))
		{
			return new CourtActionResult(false, Tr.Get("court.clue.invalid", "未指定有效线索物证。"));
		}

		if (!Context.IsMainPlayer)
		{
			if (Net == null)
			{
				return new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
			}
			return Net.RequestCollectClue(exhibitId, res =>
			{
				if (!Context.IsWorldReady || Game1.player == null)
				{
					return;
				}
				if (res.Ok)
				{
					Game1.playSound("crystal");
					Stage.TriggerClueSparkleBurst(Game1.player.StandingPixel.ToVector2());
				}
				if (!string.IsNullOrWhiteSpace(res.Message))
				{
					Game1.addHUDMessage(new HUDMessage(res.Message, res.Ok ? HUDMessage.newQuest_type : HUDMessage.error_type));
				}
			});
		}

		if (Book is not CourtPersistedBook book || book.ActiveMystery is not MysteryCaseRecord mystery)
		{
			return new CourtActionResult(false, Tr.Get("court.mystery.none", "本季暂无待查悬案。"));
		}

		EvidenceExhibit? ex = mystery.Exhibits.FirstOrDefault(e =>
			e != null && string.Equals(e.Id, exhibitId.Trim(), StringComparison.OrdinalIgnoreCase));
		if (ex == null)
		{
			return new CourtActionResult(false, Tr.Get("court.clue.notFound", "未找到对应的悬案物证。"));
		}

		if (ex.Collected)
		{
			return new CourtActionResult(true, Tr.Get("court.clue.already", "已查验物证「{{title}}」：{{summary}}", ("title", ex.Title), ("summary", ex.Summary)));
		}

		ex.Collected = true;
		ex.CollectedDay = Today;

		if (book.ActiveHearing != null && book.ActiveHearing.Mode == CourtMode.SeasonalMystery)
		{
			EvidenceExhibit? mirror = book.ActiveHearing.Exhibits.FirstOrDefault(e =>
				string.Equals(e.Id, ex.Id, StringComparison.OrdinalIgnoreCase));
			if (mirror != null)
			{
				mirror.Collected = true;
				mirror.CollectedDay = Today;
			}
			else
			{
				book.ActiveHearing.Exhibits.Add(CloneExhibit(ex));
			}
		}

		if (playLocalEffects)
		{
			Game1.playSound("crystal");
			Vector2 playerPos = Game1.player.StandingPixel.ToVector2();
			Stage.TriggerClueSparkleBurst(playerPos);
		}

		Dirty();
		SyncWorldStageAndClues();
		Net?.BroadcastStateSnapshot();

		string notice = Tr.Get("court.clue.collected", "搜集到悬案物证「{{title}}」：{{summary}}", ("title", ex.Title), ("summary", ex.Summary));
		Notices.QueueStrong(notice, Tr.Get("court.title", "镇民法庭"));
		return new CourtActionResult(true, notice);
	}

	/// <summary>在世界地图中点击闪烁线索物证时触发收集与播报。</summary>
	public bool TryInspectWorldClueAtTile(GameLocation? location, Point tile)
	{
		if (!Context.IsWorldReady || location == null || !_config().ModOn || !_config().CourtMysteryOn)
		{
			return false;
		}
		if (!Stage.InspectClueAtTile(location.Name, tile, out string exhibitId))
		{
			return false;
		}
		CourtActionResult res = InspectMysteryClue(exhibitId);
		if (Context.IsMainPlayer && res.Ok && !string.IsNullOrWhiteSpace(res.Message))
		{
			Game1.addHUDMessage(new HUDMessage(res.Message, HUDMessage.newQuest_type));
		}
		return true;
	}

	/// <summary>在法庭房间点击主审台或席位时打开听证剧场面板。</summary>
	public bool TryInteractCourtStage(GameLocation? location, Point tile)
	{
		if (!Context.IsWorldReady || location == null || !_config().ModOn || !_config().CourtHearingOn)
		{
			return false;
		}
		if (!Stage.IsTileNearBench(location.Name, tile))
		{
			return false;
		}
		OpenHearingMenuSink?.Invoke();
		return true;
	}

	public CourtActionResult AccuseMysterySuspect(string suspectNpc)
		=> AccuseMysterySuspectInternal(suspectNpc);

	private CourtActionResult AccuseMysterySuspectInternal(
		string suspectNpc,
		long? actingFarmerId = null,
		Farmer? actingFarmer = null)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.notReady", "尚未进入存档。"));
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.CourtMysteryOn)
		{
			return new CourtActionResult(false, Tr.Get("court.mystery.disabled", "小镇悬案调查模式尚未开启。"));
		}

		if (!Context.IsMainPlayer)
		{
			return Net != null
				? Net.RequestAccuse(suspectNpc)
				: new CourtActionResult(false, Tr.Get("court.net.notLinked", "未连接房主或联机同步未就绪。"));
		}

		if (Book is not CourtPersistedBook book || book.ActiveMystery is not MysteryCaseRecord mystery)
		{
			return new CourtActionResult(false, Tr.Get("court.mystery.none", "本季暂无待查悬案。"));
		}
		if (mystery.Resolved)
		{
			return new CourtActionResult(false, Tr.Get("court.mystery.alreadyResolved", "本季悬案已经结案归档。"));
		}

		_awaitingAi = false;
		_aiRequestSeq++;

		bool isHostFarmer = actingFarmerId == null || actingFarmerId.Value == Game1.player.UniqueMultiplayerID;
		long resolvedFarmerId = actingFarmerId ?? Game1.player.UniqueMultiplayerID;
		Farmer? resolvedFarmer = isHostFarmer
			? (actingFarmer ?? Game1.player)
			: (actingFarmer ?? Game1.GetPlayer(resolvedFarmerId, onlyOnline: true) ?? Game1.GetPlayer(resolvedFarmerId));
		string defendantName = !string.IsNullOrWhiteSpace(resolvedFarmer?.Name)
			? resolvedFarmer.Name
			: (Game1.player.Name ?? "Farmer");

		string cleanSuspect = (suspectNpc ?? "").Trim();
		EvidenceExhibit? collectedKey = mystery.Exhibits.FirstOrDefault(e =>
			e != null && e.Collected && string.Equals(e.Id, mystery.KeyContradictionExhibitId, StringComparison.OrdinalIgnoreCase));
		AccusationEvaluation eval = CourtRules.ResolveMysteryAccusation(mystery, cleanSuspect, collectedKey?.Id);

		(string venueName, GameLocation? venueLoc, Point anchor) = ResolveCourtroomVenueAndAnchor();
		bool policeTrim = IsPoliceTrimActive();
		string witness = !string.IsNullOrWhiteSpace(cleanSuspect) ? cleanSuspect : (mystery.Suspects.FirstOrDefault() ?? "Lewis");

		HearingCaseRecord hearing = book.ActiveHearing != null && book.ActiveHearing.Mode == CourtMode.SeasonalMystery
			? book.ActiveHearing
			: new HearingCaseRecord
			{
				CaseId = mystery.CaseId,
				DayNumber = Today,
				Mode = CourtMode.SeasonalMystery,
				Offense = OffenseKind.MysteryCase,
				DefendantName = defendantName,
				WitnessNpc = witness,
				VenueName = venueName,
				PoliceBadgeActive = policeTrim,
				BaseSeverity = CourtRules.DefaultBaseSeverity(OffenseKind.MysteryCase),
				HeartsScore = Math.Clamp(_relationships.EffectiveHearts(witness), 0f, 10f),
				WitnessCertainty = 0.50f,
				Exhibits = mystery.Exhibits.Select(CloneExhibit).ToList(),
				Mystery = mystery
			};

		hearing.DefendantName = defendantName;
		hearing.Mystery = mystery;
		hearing.WitnessNpc = witness;
		hearing.VenueName = venueName;
		hearing.PoliceBadgeActive = policeTrim;
		CourtRules.FinalizeHearing(hearing);

		if (venueLoc != null && !_stageActive)
		{
			SeatCourtStageActors(venueLoc, anchor, witness, policeTrim);
			_stageActive = true;
			_stageVenue = venueName;
			_stageAnchorTile = anchor;
		}

		ConcludeDeliveredHearing(book, hearing, resolvedFarmerId, resolvedFarmer);
		SyncWorldStageAndClues();
		return new CourtActionResult(true, eval.Headline, OpenedNewspaper: true);
	}

	private CourtActionResult StartMysteryHearing(CourtPersistedBook book, MysteryCaseRecord mystery)
	{
		(string venueName, GameLocation? venueLoc, Point anchor) = ResolveCourtroomVenueAndAnchor();
		if (venueLoc == null)
		{
			return new CourtActionResult(false, Tr.Get("court.err.noVenue", "未能找到可用的室内社区听证场地。"));
		}

		string suspect = mystery.Suspects.FirstOrDefault() ?? "Pierre";
		bool policeTrim = IsPoliceTrimActive();
		List<EvidenceExhibit> collectedOrAll = mystery.Exhibits
			.Where(e => e != null && e.Collected)
			.Select(CloneExhibit)
			.ToList();
		if (collectedOrAll.Count == 0 && mystery.Exhibits.Count > 0)
		{
			collectedOrAll.Add(CloneExhibit(mystery.Exhibits[0]));
		}

		HearingCaseRecord hearing = new()
		{
			CaseId = mystery.CaseId,
			DayNumber = Today,
			Mode = CourtMode.SeasonalMystery,
			Offense = OffenseKind.MysteryCase,
			DefendantName = Game1.player?.Name ?? "Farmer",
			WitnessNpc = suspect,
			VenueName = venueName,
			PoliceBadgeActive = policeTrim,
			BaseSeverity = CourtRules.DefaultBaseSeverity(OffenseKind.MysteryCase),
			HeartsScore = Math.Clamp(_relationships.EffectiveHearts(suspect), 0f, 10f),
			WitnessCertainty = 0.55f,
			SuspectDefenseHp = CourtRules.MaxDefenseHp,
			Phase = CourtPhase.Round1Plea,
			Exhibits = collectedOrAll,
			Mystery = mystery
		};

		_lastCompletedHearing = null;
		_awaitingAi = false;
		_aiRequestSeq++;
		book.ActiveHearing = hearing;

		SeatCourtStageActors(venueLoc, anchor, suspect, policeTrim);
		_stageActive = true;
		_stageVenue = venueName;
		_stageAnchorTile = anchor;

		Dirty();
		SyncWorldStageAndClues();
		Net?.BroadcastStateSnapshot();

		return new CourtActionResult(true, Tr.Get("court.mystery.hearingStarted", "悬案质证听证已在{{venue}}开庭！", ("venue", VenueLabel(venueName))));
	}

	// ---------------- 联机房主处理器（悬案） ----------------

	internal CourtNetService.ActionReply HandleHostRemoteCollectClue(long fromFarmerId, CourtNetService.CollectClueRequest req)
	{
		CourtActionResult res = InspectMysteryClueInternal(req.ExhibitId, playLocalEffects: false);
		return new CourtNetService.ActionReply(res.Ok, res.Message, OpenedNewspaper: res.OpenedNewspaper);
	}

	internal CourtNetService.ActionReply HandleHostRemoteAccuse(long fromFarmerId, CourtNetService.AccuseRequest req)
	{
		if (Book is not CourtPersistedBook || Book.ActiveMystery is not MysteryCaseRecord)
		{
			return new CourtNetService.ActionReply(false, Tr.Get("court.mystery.none", "本季暂无待查悬案。"));
		}
		Farmer? remoteFarmer = Game1.GetPlayer(fromFarmerId, onlyOnline: true) ?? Game1.GetPlayer(fromFarmerId);
		CourtActionResult res = AccuseMysterySuspectInternal(req.SuspectNpc, fromFarmerId, remoteFarmer);
		return new CourtNetService.ActionReply(res.Ok, res.Message, OpenedNewspaper: res.OpenedNewspaper);
	}

	// ---------------- 世界线索坐标映射 ----------------

	private List<CourtWorldClue> BuildWorldCluesForMystery(MysteryCaseRecord mystery)
	{
		List<CourtWorldClue> list = new(mystery.Exhibits.Count);
		for (int i = 0; i < mystery.Exhibits.Count && list.Count < CourtStageRenderer.MaxWorldClues; i++)
		{
			EvidenceExhibit ex = mystery.Exhibits[i];
			if (ex == null || ex.Collected)
			{
				continue;
			}
			string locName = NormalizeClueLocationName(ex.LocationFound);
			Point tile = ResolveSafeClueTile(locName, i);
			list.Add(new CourtWorldClue(ex.Id, ex.Title, locName, tile, ex.Collected));
		}
		return list;
	}

	private static string NormalizeClueLocationName(string? raw) => (raw ?? "").Trim() switch
	{
		"TownSquare" => "Town",
		"Museum" => "ArchaeologyHouse",
		"MineCart" => "Mountain",
		"" => "Town",
		var other => other
	};

	private static Point ResolveSafeClueTile(string locName, int slotIndex)
	{
		Point[]? candidates = PreferredClueTilesByLocation.TryGetValue(locName, out Point[]? list) && list.Length > 0
			? list
			: null;
		int startIdx = candidates != null ? Math.Abs(slotIndex) % candidates.Length : 0;
		Point preferred = candidates != null
			? candidates[startIdx]
			: new Point(10 + slotIndex, 12);
		GameLocation? loc = Game1.getLocationFromName(locName);
		if (loc == null)
		{
			return preferred;
		}
		if (candidates != null && candidates.Length > 1)
		{
			for (int i = 0; i < candidates.Length; i++)
			{
				Point cand = candidates[(startIdx + i) % candidates.Length];
				if (IsTileClear(loc, cand, checkFront: true))
				{
					return cand;
				}
			}
		}
		Point shifted = new(preferred.X + (slotIndex % 3) - 1, preferred.Y + (slotIndex / 3));
		for (int r = 0; r <= 4; r++)
		{
			for (int dy = -r; dy <= r; dy++)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
					{
						continue;
					}
					Point cand = new(shifted.X + dx, shifted.Y + dy);
					if (IsTileClear(loc, cand, checkFront: true))
					{
						return cand;
					}
				}
			}
		}
		return preferred;
	}

	private static EvidenceExhibit CloneExhibit(EvidenceExhibit src) => new()
	{
		Id = src.Id,
		Title = src.Title,
		Summary = src.Summary,
		LocationFound = src.LocationFound,
		IsContradiction = src.IsContradiction,
		TargetClaimKey = src.TargetClaimKey,
		Collected = src.Collected,
		CollectedDay = src.CollectedDay
	};

	// ---------------- UI 视图映射与提示词摘要 ----------------

	private CourtOverviewDto BuildOverviewDto(CourtPersistedBook book)
	{
		bool hasActiveHearing = book.ActiveHearing != null
			&& book.ActiveHearing.Phase != CourtPhase.Idle
			&& book.ActiveHearing.Phase != CourtPhase.Archived;
		MysteryCaseRecord? mystery = book.ActiveMystery;
		bool hasMystery = _config().CourtMysteryOn && mystery != null && !mystery.Resolved;

		List<CourtExhibitRowDto> activeExhibits = new();
		List<string> suspects = new();
		if (hasMystery && mystery != null)
		{
			foreach (EvidenceExhibit ex in mystery.Exhibits)
			{
				activeExhibits.Add(new CourtExhibitRowDto(
					ex.Id,
					ex.Title,
					ex.Collected ? ex.Summary : Tr.Get("court.clue.uncollected", "待在 {{loc}} 现场搜集查验", ("loc", VenueLabel(ex.LocationFound))),
					VenueLabel(ex.LocationFound),
					ex.IsContradiction,
					ex.Collected));
			}
			foreach (string s in mystery.Suspects)
			{
				suspects.Add(s);
			}
		}
		else if (book.ActiveHearing != null)
		{
			foreach (EvidenceExhibit ex in book.ActiveHearing.Exhibits)
			{
				activeExhibits.Add(new CourtExhibitRowDto(
					ex.Id,
					ex.Title,
					ex.Summary,
					VenueLabel(ex.LocationFound),
					ex.IsContradiction,
					ex.Collected));
			}
		}

		List<CourtHistoryRowDto> history = new();
		if (book.History != null)
		{
			for (int i = book.History.Count - 1; i >= 0; i--)
			{
				HearingCaseRecord rec = book.History[i];
				history.Add(new CourtHistoryRowDto(
					DayLabel: Tr.Get("court.dayLabel", "第 {{day}} 天", ("day", Math.Max(1, rec.DayNumber))),
					CaseTitle: BuildCaseTitle(rec),
					VerdictTag: VerdictLabel(rec.Verdict),
					SealTag: SealLabel(rec.NewspaperSeal, rec.Verdict),
					SummaryNote: rec.NewspaperBody,
					NewspaperImagePath: rec.NewspaperImagePath,
					NewspaperHeadline: rec.NewspaperHeadline));
			}
		}

		bool police = IsPoliceTrimActive();
		string banner = hasActiveHearing
			? Tr.Get("court.banner.hearingActive", "社区听证会正在{{venue}}开庭质证中", ("venue", VenueLabel(book.ActiveHearing!.VenueName)))
			: hasMystery
				? Tr.Get("court.banner.mysteryActive", "本季悬案调查中：{{title}}", ("title", mystery!.IncidentSummary))
				: Tr.Get("court.banner.idle", "鹈鹕镇邻里听证会随时受理争议与悬案卷宗");

		return new CourtOverviewDto(
			HasActiveHearing: hasActiveHearing,
			HasActiveMystery: hasMystery,
			ActiveMysteryTitle: mystery?.IncidentSummary ?? "",
			PendingServiceDays: book.PendingServiceDays,
			PoliceCompatActive: police,
			SummaryBanner: banner,
			ActiveExhibits: activeExhibits,
			SuspectsList: suspects,
			History: history,
			LatestNewspaper: BuildLatestNewspaperDto(book));
	}

	private CourtHearingStateDto BuildHearingStateDto(CourtPersistedBook book)
	{
		HearingCaseRecord? h = book.ActiveHearing ?? _lastCompletedHearing;
		if (h == null && book.History != null && book.History.Count > 0 && _stageActive)
		{
			h = book.History[^1];
		}
		if (h == null)
		{
			return CourtHearingStateDto.Empty;
		}

		bool completed = h.Phase == CourtPhase.VerdictDelivered || h.Phase == CourtPhase.Archived;
		HearingTurnRecord? lastTurn = h.Turns != null && h.Turns.Count > 0 ? h.Turns[^1] : null;
		int round = completed ? CourtRules.MaxRounds : Math.Clamp((h.Turns?.Count ?? 0) + 1, 1, CourtRules.MaxRounds);

		string testimony = lastTurn != null && !string.IsNullOrWhiteSpace(lastTurn.WitnessLine)
			? lastTurn.WitnessLine
			: Tr.Get("court.hearing.openingTestimony", "{{witness}}向法庭陈述：当时在{{venue}}发生的情况我都看得一清二楚，时间线不会错。",
				("witness", Display(h.WitnessNpc)), ("venue", VenueLabel(h.VenueName)));

		List<CourtExhibitRowDto> exhibits = new();
		foreach (EvidenceExhibit ex in h.Exhibits)
		{
			exhibits.Add(new CourtExhibitRowDto(
				ex.Id,
				ex.Title,
				ex.Summary,
				VenueLabel(ex.LocationFound),
				ex.IsContradiction,
				ex.Collected));
		}

		List<string> quickArgs = BuildQuickArguments(h);
		bool contradicted = h.Turns != null && h.Turns.Any(t => t.ContradictionTriggered);
		string lieExcerpt = lastTurn?.ContradictionTriggered == true ? lastTurn.LieExcerpt : "";
		string contradictBadge = contradicted ? Tr.Get("court.hearing.contradictionStruck", "证词破绽已揭穿！") : "";

		return new CourtHearingStateDto(
			IsActive: !completed,
			CaseId: h.CaseId,
			Title: BuildCaseTitle(h),
			OffenseTag: OffenseLabel(h.Offense),
			PhaseLabel: PhaseLabel(h.Phase),
			RoundNumber: round,
			MaxRounds: CourtRules.MaxRounds,
			SuspectNpc: h.WitnessNpc,
			SuspectDisplay: Display(h.WitnessNpc),
			WitnessNpc: h.WitnessNpc,
			WitnessDisplay: Display(h.WitnessNpc),
			WitnessTestimony: testimony,
			LieExcerpt: lieExcerpt,
			ContradictionStruck: contradicted,
			ContradictionBadgeText: contradictBadge,
			SuspectDefenseHp: h.SuspectDefenseHp,
			VerdictScore: h.FinalVerdictScore,
			PoliceTrimActive: h.PoliceBadgeActive || IsPoliceTrimActive(),
			Exhibits: exhibits,
			QuickArguments: quickArgs,
			IsAwaitingAi: _awaitingAi,
			IsCompleted: completed,
			OutcomeHeadline: completed ? h.NewspaperHeadline : "",
			OutcomeSummary: completed ? h.NewspaperBody : "",
			VerdictBadge: completed ? VerdictLabel(h.Verdict) : "",
			HasNewspaperReady: completed && !string.IsNullOrWhiteSpace(h.NewspaperHeadline));
	}

	private CourtNewspaperDto? BuildLatestNewspaperDto(CourtPersistedBook book)
	{
		HearingCaseRecord? rec = null;
		if (!string.IsNullOrWhiteSpace(book.UnreadFrontPageId) && book.History != null)
		{
			rec = book.History.FirstOrDefault(h => string.Equals(h.CaseId, book.UnreadFrontPageId, StringComparison.OrdinalIgnoreCase));
		}
		if (rec == null && book.History != null && book.History.Count > 0)
		{
			rec = book.History[^1];
		}
		if (rec == null)
		{
			return null;
		}
		return new CourtNewspaperDto(
			CaseId: rec.CaseId,
			IssueTitle: Tr.Get("court.newspaper.issueTitle", "《鹈鹕镇周报》第 {{day}} 天特刊", ("day", Math.Max(1, rec.DayNumber + 1))),
			Headline: rec.NewspaperHeadline,
			Subhead: Tr.Get("court.newspaper.subhead", "{{venue}}公开听证裁定 · 评分 {{score}}/100",
				("venue", VenueLabel(rec.VenueName)), ("score", rec.FinalVerdictScore)),
			BodyParagraph: rec.NewspaperBody,
			SealKindInt: (int)rec.NewspaperSeal,
			SealTag: SealLabel(rec.NewspaperSeal, rec.Verdict),
			ImagePath: rec.NewspaperImagePath);
	}

	public string BuildVillageStatePromptBlock()
	{
		ModConfig cfg = _config();
		if (!Context.IsWorldReady || !cfg.ModOn || (!cfg.CourtHearingOn && !cfg.CourtMysteryOn))
		{
			return "";
		}
		CourtPersistedBook book = EffectiveBook();
		if (book.ActiveHearing == null && book.PendingServiceDays <= 0 && book.ActiveMystery == null)
		{
			return "";
		}
		if (book.ActiveHearing != null)
		{
			return Tr.Get("court.prompt.active", "【社区法庭】{{venue}}正在公开审理「{{case}}」。",
				("venue", VenueLabel(book.ActiveHearing.VenueName)), ("case", BuildCaseTitle(book.ActiveHearing)));
		}
		if (book.PendingServiceDays > 0)
		{
			return Tr.Get("court.prompt.service", "【社区法庭】农夫尚有 {{days}} 天社区劳动抵债期。", ("days", book.PendingServiceDays));
		}
		return "";
	}

	private string BuildCaseTitle(HearingCaseRecord h) => h.Mode == CourtMode.SeasonalMystery
		? Tr.Get("court.case.mysteryTitle", "镇上悬案听证 · {{npc}}", ("npc", Display(h.WitnessNpc)))
		: Tr.Get("court.case.hearingTitle", "{{offense}}听证会", ("offense", OffenseLabel(h.Offense)));

	private static List<string> BuildQuickArguments(HearingCaseRecord h) => new()
	{
		Tr.Get("court.arg.contradiction", "请核对物证时间线，你的证词前后存在明显矛盾！"),
		Tr.Get("court.arg.apology", "我愿意承担疏失并协商赔偿，恳请镇长与邻里从轻裁定。"),
		Tr.Get("court.arg.witness", "请目击者说明当时距离与光线条件，避免误认事实。")
	};

	private static string OffenseLabel(OffenseKind kind) => kind switch
	{
		OffenseKind.FencedGoods => Tr.Get("court.offense.fenced", "赃物查扣纠纷"),
		OffenseKind.Brawl => Tr.Get("court.offense.brawl", "广场/店内冲突"),
		OffenseKind.DebtOverdue => Tr.Get("court.offense.debt", "逾期债务纠纷"),
		OffenseKind.TheftCaught => Tr.Get("court.offense.theft", "失窃现场争议"),
		OffenseKind.AuctionBust => Tr.Get("court.offense.auction", "拍卖查封听证"),
		OffenseKind.MysteryCase => Tr.Get("court.offense.mystery", "季末悬案审理"),
		_ => Tr.Get("court.offense.disturbance", "小镇治安听证")
	};

	private static string PhaseLabel(CourtPhase phase) => phase switch
	{
		CourtPhase.InvestigatingClues => Tr.Get("court.phase.investigate", "搜证调查"),
		CourtPhase.Convening => Tr.Get("court.phase.convening", "开庭召集"),
		CourtPhase.Round1Plea => Tr.Get("court.phase.r1", "第 1 轮 · 陈述立场"),
		CourtPhase.Round2Witness => Tr.Get("court.phase.r2", "第 2 轮 · 证人质询"),
		CourtPhase.Round3Rebuttal => Tr.Get("court.phase.r3", "第 3 轮 · 终局反驳"),
		CourtPhase.VerdictDelivered => Tr.Get("court.phase.verdict", "当庭宣判"),
		CourtPhase.Archived => Tr.Get("court.phase.archived", "已归档"),
		_ => Tr.Get("court.phase.idle", "休庭中")
	};

	private static string VerdictLabel(VerdictTier tier) => tier switch
	{
		VerdictTier.Acquitted => Tr.Get("court.verdict.acquitted", "当庭无罪"),
		VerdictTier.CommunityService => Tr.Get("court.verdict.service", "社区劳动抵债"),
		VerdictTier.PerjuryPenalty => Tr.Get("court.verdict.perjury", "伪证加罚"),
		_ => Tr.Get("court.verdict.upheld", "维持原判")
	};

	private static string SealLabel(NewspaperSealKind seal, VerdictTier tier) => seal switch
	{
		NewspaperSealKind.DetectiveMedal => Tr.Get("court.seal.detective", "神探破案勋章"),
		NewspaperSealKind.AcquittedWreath => Tr.Get("court.seal.acquitted", "无罪橄榄花环"),
		NewspaperSealKind.WantedJailBars => tier == VerdictTier.PerjuryPenalty
			? Tr.Get("court.seal.perjury", "伪证重罚通告")
			: Tr.Get("court.seal.wanted", "铁栏裁定通告"),
		_ => Tr.Get("court.seal.service", "社区劳动令")
	};

	private static string VenueLabel(string? raw) => (raw ?? "").Trim() switch
	{
		"CommunityCenter" => Tr.Get("court.venue.cc", "社区中心主厅"),
		"ManorHouse" => Tr.Get("court.venue.manor", "镇长庄园客厅"),
		"Saloon" => Tr.Get("court.venue.saloon", "星落餐吧大厅"),
		"Town" or "TownSquare" => Tr.Get("court.venue.town", "鹈鹕镇广场"),
		"SeedShop" => Tr.Get("court.venue.seed", "皮埃尔杂货店"),
		"Blacksmith" => Tr.Get("court.venue.smith", "铁匠铺"),
		"Museum" or "ArchaeologyHouse" => Tr.Get("court.venue.museum", "星露谷博物馆"),
		"Hospital" => Tr.Get("court.venue.hospital", "哈维诊所"),
		"FishShop" => Tr.Get("court.venue.fish", "威利渔具店"),
		"ScienceHouse" => Tr.Get("court.venue.science", "罗宾木匠铺"),
		"HaleyHouse" => Tr.Get("court.venue.haleyHouse", "柳巷2号（艾米丽与海莉家）"),
		"MineCart" or "Mountain" => Tr.Get("court.venue.mountain", "矿区矿车旁"),
		_ => string.IsNullOrWhiteSpace(raw) ? Tr.Get("court.venue.cc", "社区中心主厅") : raw.Trim()
	};
}
