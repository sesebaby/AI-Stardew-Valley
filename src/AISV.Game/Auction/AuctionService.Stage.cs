using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Objects;

namespace AISV.Game.Auction;

/// <summary>拍卖舞台现场调度：场馆锚点避让、6-8 名 NPC NpcBusy 抢占租约（Priority 90）与替身清理。</summary>
public sealed partial class AuctionService
{
	public const string StageOwnerModDataKey = "AIStardewValley.Core/AuctionStageOwner";
	internal const string TagMartUnpulled = "mart_unpulled";
	internal const string TagMartPulled = "mart_pulled";
	private const string TagHeirloom = "heirloom";
	private const string TagHeirloomOwnerPrefix = "heirloom_owner:";
	private const string TagHeirloomTitlePrefix = "heirloom_title:";
	private const string TagHeirloomStoryPrefix = "heirloom_story:";
	private const string TagHeirloomLotIdPrefix = "heirloom_lotid:";
	private const string TagStolenDayPrefix = "stolen_day:";

	private sealed class StageActor
	{
		public string NpcName = "";
		public NPC Real = null!;
		public NPC Clone = null!;
		public GameLocation Venue = null!;
		public Vector2 WorldPos;
		public int LastBidTick = -999;
		public bool SighedThisLot;
	}

	private readonly List<StageActor> _stageClones = new();
	private readonly Dictionary<string, bool> _preemptedNpcs = new(StringComparer.OrdinalIgnoreCase);

	private string _stageVenue = "";
	private Point _stageAnchorTile;
	private string _stageAttendeeDisplaySummary = "";

	/// <summary>立即开拍（供定时触发、手动按钮或冒烟命令调用，仅主机执掌状态）。</summary>
	public bool StartScheduledAuction()
	{
		if (!Context.IsMainPlayer || Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			return false;
		}
		if (!_todayPlan.ShouldRun)
		{
			EvaluateTodaySchedule();
		}
		return StartAuctionNow(_todayPlan.ShouldRun ? _todayPlan.Kind : null, includeContraband: false);
	}

	/// <summary>按指定场次类型（或默认排期）启动一轮木质古董拍卖会。</summary>
	public bool StartAuctionNow(AuctionKind? overrideKind, bool includeContraband, bool bypassFestivalForSmoke = false)
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady || (!bypassFestivalForSmoke && Utility.isFestivalDay()) || Game1.isFestival() || Game1.eventUp)
		{
			return false;
		}
		if (_auctionActive)
		{
			ConcludeAuction(cancelled: true);
		}

		bool ccDone = IsCommunityCenterRefurbished();
		bool joja = IsJojaRoute();
		AuctionKind kind = overrideKind ?? (_todayPlan.ShouldRun
			? _todayPlan.Kind
			: (ccDone && !joja ? AuctionKind.CommunityGrand : AuctionKind.SaloonShowcase));

		(string venueName, GameLocation? venueLoc, Point anchorTile) = ResolveVenueAndAnchor(kind);
		if (venueLoc == null)
		{
			_log.Warn($"拍卖会启动失败：未找到有效场地 {venueName}。");
			return false;
		}

		RefreshPreviewCatalog();
		AuctionPersistedBook? book = Book;
		List<AuctionLot> selected = book?.ScheduledLots != null && book.ScheduledLots.Count > 0
			? book.ScheduledLots.Take(3).ToList()
			: new List<AuctionLot>();

		if (includeContraband)
		{
			AuctionLot contraband = CreateSampleContrabandLot();
			selected.Insert(0, contraband);
			if (selected.Count > 3)
			{
				selected = selected.Take(3).ToList();
			}
		}

		// 从小超市正式取下参与本次公开拍的滞销货与盲盒，避免货架与拍卖双份售卖
		List<AuctionLot> lots = new List<AuctionLot>(selected.Count);
		foreach (AuctionLot candidate in selected)
		{
			if (MartService.IsMartUnpulledLot(candidate))
			{
				if (_mart.TryTakeAuctionLotFromMart(candidate))
				{
					lots.Add(candidate);
				}
			}
			else
			{
				lots.Add(candidate);
			}
		}

		if (lots.Count == 0)
		{
			lots.Add(_mart.CreateMysteryBoxAuctionLot(Today * 17 + 5));
		}

		string preferredAuctioneer = kind == AuctionKind.UndergroundMidnight ? "Krobus" : (joja ? "Morris" : "Lewis");
		string auctioneer = SeatStageActors(venueLoc, anchorTile, preferredAuctioneer, lots);
		AuctionRoundState round = new AuctionRoundState
		{
			AuctionId = $"auc_{Today}_{Game1.timeOfDay}_{Guid.NewGuid().ToString("N")[..5]}",
			TotalDay = Today,
			Kind = kind,
			Venue = venueName,
			Auctioneer = auctioneer,
			CurrentLotIndex = 0,
			Phase = LotPhase.OpeningCall,
			Version = 1,
			PhaseTicksRemaining = PhaseOpeningTicks,
			Lots = lots
		};

		_cas.StartRound(round);
		_cachedCasVersion = -1;
		_cachedCasSnapshot = null;
		_auctionActive = true;
		_hostedToday = true;
		_stageVenue = venueName;
		_stageAnchorTile = anchorTile;
		_localHostEscrowHeld = 0;
		_localHostEscrowLotId = "";
		_dryHumorTicker = Tr.Get("auction.ticker.open", "{{host}}敲响木槌：今晚第一件拍品「{{item}}」开拍！",
			("host", Display(auctioneer)),
			("item", lots[0].IsUnknownBox ? Tr.Get("auction.mystery.title", "封缄神秘拍品匣") : lots[0].Title));

		SyncStageFromState(round);
		Stage.TriggerCue(AuctionVfxCue.GavelHammer, new Vector2(anchorTile.X * 64f + 32f, anchorTile.Y * 64f + 32f));
		Net?.BroadcastStateSnapshot();

		Notices.QueueStrong(
			Tr.Get("auction.notice.started", "{{venue}}的木质古董拍卖沙龙已经开锣！", ("venue", VenueDisplayName(venueName))),
			Tr.Get("auction.title", "鹈鹕镇拍卖会"));
		return true;
	}

	private (string VenueName, GameLocation? Loc, Point Anchor) ResolveVenueAndAnchor(AuctionKind kind)
	{
		if (kind == AuctionKind.UndergroundMidnight)
		{
			GameLocation? sewer = Game1.getLocationFromName("Sewer");
			if (sewer != null)
			{
				Point sewerAnchor = FindSafeStageTile(sewer, new Point(16, 20), maxRadius: 4);
				if (IsAreaClear(sewer, sewerAnchor))
				{
					return ("Sewer", sewer, sewerAnchor);
				}
			}
			GameLocation? saloonFallback = Game1.getLocationFromName("Saloon");
			return ("Saloon", saloonFallback, FindSafeStageTile(saloonFallback, new Point(24, 19), maxRadius: 8));
		}

		if (kind == AuctionKind.CommunityGrand && IsCommunityCenterRefurbished())
		{
			GameLocation? cc = Game1.getLocationFromName("CommunityCenter");
			if (cc != null)
			{
				return ("CommunityCenter", cc, FindSafeStageTile(cc, new Point(32, 9), maxRadius: 5));
			}
		}

		GameLocation? saloon = Game1.getLocationFromName("Saloon");
		if (saloon != null)
		{
			return ("Saloon", saloon, FindSafeStageTile(saloon, new Point(24, 19), maxRadius: 8));
		}

		GameLocation? town = Game1.getLocationFromName("Town");
		return ("Town", town, FindSafeStageTile(town, new Point(49, 66), isTown: true, maxRadius: 8));
	}

	private static Point FindSafeStageTile(GameLocation? loc, Point preferred, bool isTown = false, int maxRadius = 3)
	{
		if (loc == null)
		{
			return preferred;
		}
		int radius = isTown ? Math.Max(maxRadius, 8) : maxRadius;
		for (int pass = 0; pass < 2; pass++)
		{
			bool checkFront = pass == 0;
			for (int r = 0; r <= radius; r++)
			{
				// 优先近距正交位移再查对角，避免偏移过大撞进邻近吧台/家具区
				for (int distSq = 0; distSq <= 2 * r * r; distSq++)
				{
					for (int dy = -r; dy <= r; dy++)
					{
						for (int dx = -r; dx <= r; dx++)
						{
							if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r || (dx * dx + dy * dy) != distSq)
							{
								continue;
							}
							Point p = new(preferred.X + dx, preferred.Y + dy);
							if (isTown && IsStageFootprintReservedInTown(p))
							{
								continue;
							}
							if (IsAreaClear(loc, p, checkFront))
							{
								return p;
							}
						}
					}
				}
			}
		}
		return preferred;
	}

	private static bool IsStageFootprintReservedInTown(Point anchor)
	{
		for (int dy = -1; dy <= 3; dy++)
		{
			for (int dx = -2; dx <= 2; dx++)
			{
				if (IsReservedTownLandmarkOrWeddingTile(new Point(anchor.X + dx, anchor.Y + dy)))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static bool IsAreaClear(GameLocation loc, Point anchor, bool checkFront = true)
	{
		for (int dy = -1; dy <= 3; dy++)
		{
			for (int dx = -2; dx <= 2; dx++)
			{
				if (!IsTileClear(loc, new Point(anchor.X + dx, anchor.Y + dy), checkFront))
				{
					return false;
				}
			}
		}
		return true;
	}

	private static bool IsTileClear(GameLocation loc, Point p, bool checkFront)
	{
		Vector2 v = new(p.X, p.Y);
		if (!loc.isTileOnMap(v) || !loc.hasTileAt(p.X, p.Y, "Back") || !loc.isTilePassable(v))
		{
			return false;
		}
		if (loc.isWaterTile(p.X, p.Y) || loc.hasTileAt(p.X, p.Y, "Buildings"))
		{
			return false;
		}
		if (checkFront && loc.hasTileAt(p.X, p.Y, "Front"))
		{
			return false;
		}
		if (loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects))
		{
			return false;
		}
		Rectangle tileRect = new(p.X * 64, p.Y * 64, 64, 64);
		foreach (Furniture? furniture in loc.furniture)
		{
			if (furniture != null && furniture.boundingBox.Value.Intersects(tileRect))
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsReservedTownLandmarkOrWeddingTile(Point p)
	{
		// 严格避让 TownLandmarkRenderer 与婚礼/犬舍/门口保留区
		if (p.X >= 24 && p.X <= 32 && p.Y >= 59 && p.Y <= 69)
		{
			return true;
		}
		if (p.X >= 53 && p.X <= 57 && p.Y >= 64 && p.Y <= 68)
		{
			return true;
		}
		if (p.X is 37 or 48 or 50 or 43 && p.Y is >= 62 and <= 73)
		{
			return true;
		}
		return (p.X == 52 && p.Y == 68) || (p.X == 43 && p.Y == 58) || (p.X == 45 && p.Y == 71) || ((p.X == 68 || p.X == 69) && p.Y == 58);
	}

	private string SeatStageActors(GameLocation venue, Point anchor, string auctioneerName, IReadOnlyList<AuctionLot> lots)
	{
		ReleaseAllStageActors();
		_preemptedNpcs.Clear();

		string seatedAuctioneer = "";
		string[] auctioneerCandidates = { auctioneerName, "Lewis", "Gus" };
		foreach (string candidate in auctioneerCandidates)
		{
			if (string.IsNullOrWhiteSpace(candidate))
			{
				continue;
			}
			if (!TryHoldStageNpc(candidate, allowNonVillager: IsDesignatedAuctioneerName(candidate, auctioneerName), out NPC? real) || real == null)
			{
				continue;
			}
			Point podiumTile = new(anchor.X - 1, anchor.Y);
			NPC clone = CreateStageClone(real, venue, podiumTile, 2);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				Real = real,
				Clone = clone,
				Venue = venue,
				WorldPos = clone.Position + new Vector2(32f, 32f)
			});
			seatedAuctioneer = real.Name;
			break;
		}

		List<string> wanted = new();
		foreach (AuctionLot lot in lots)
		{
			if (!string.IsNullOrWhiteSpace(lot.StolenVictim) && !wanted.Contains(lot.StolenVictim, StringComparer.OrdinalIgnoreCase))
			{
				wanted.Add(lot.StolenVictim);
			}
			if (!string.IsNullOrWhiteSpace(lot.OwnerId) && Game1.getCharacterFromName(lot.OwnerId) != null && !wanted.Contains(lot.OwnerId, StringComparer.OrdinalIgnoreCase))
			{
				wanted.Add(lot.OwnerId);
			}
		}

		// 补充大户/宿敌组合并交错混入启用成年自创/模组村民
		string[] pool = { "Pierre", "Morris", "Clint", "Emily", "Gus", "Willy", "Robin", "Harvey", "Maru", "Abigail", "Leah", "Elliott" };
		HashSet<string> poolSet = new(pool, StringComparer.OrdinalIgnoreCase);
		List<string> vanillaCandidates = pool
			.Where(cand => !wanted.Contains(cand, StringComparer.OrdinalIgnoreCase) && IsEligibleAdultVillager(Game1.getCharacterFromName(cand)))
			.OrderBy(_ => _random.Next())
			.ToList();
		List<string> dynamicCustom = new();
		List<string> dynamicOther = new();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (!IsEligibleAdultVillager(n) || poolSet.Contains(n.Name) || wanted.Contains(n.Name, StringComparer.OrdinalIgnoreCase))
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
		List<string> dynamicCandidates = dynamicCustom.OrderBy(_ => _random.Next())
			.Concat(dynamicOther.OrderBy(_ => _random.Next()))
			.ToList();

		int maxPairs = Math.Max(vanillaCandidates.Count, dynamicCandidates.Count);
		for (int i = 0; i < maxPairs && wanted.Count < 12; i++)
		{
			if (i < vanillaCandidates.Count && wanted.Count < 12 && !wanted.Contains(vanillaCandidates[i], StringComparer.OrdinalIgnoreCase))
			{
				wanted.Add(vanillaCandidates[i]);
			}
			if (i < dynamicCandidates.Count && wanted.Count < 12 && !wanted.Contains(dynamicCandidates[i], StringComparer.OrdinalIgnoreCase))
			{
				wanted.Add(dynamicCandidates[i]);
			}
		}

		Point[] bidderOffsets =
		{
			new(-2, 2), new(-1, 2), new(0, 2), new(1, 2),
			new(2, 2), new(-2, 3), new(2, 3), new(-1, 3), new(1, 3)
		};

		int seatIdx = 0;
		List<string> attendeeNames = new(8);
		foreach (string npcName in wanted)
		{
			if (_stageClones.Count >= 8)
			{
				break;
			}
			if (string.Equals(npcName, seatedAuctioneer, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (!TryHoldStageNpc(npcName, allowNonVillager: false, out NPC? real) || real == null)
			{
				continue;
			}

			Point tile = anchor + bidderOffsets[Math.Min(seatIdx++, bidderOffsets.Length - 1)];
			NPC clone = CreateStageClone(real, venue, tile, 0);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				Real = real,
				Clone = clone,
				Venue = venue,
				WorldPos = clone.Position + new Vector2(32f, 32f)
			});
			attendeeNames.Add(Display(real.Name));
		}

		string effectiveAuctioneer = string.IsNullOrEmpty(seatedAuctioneer) ? auctioneerName : seatedAuctioneer;
		_stageAttendeeDisplaySummary = attendeeNames.Count > 0
			? string.Join(" · ", attendeeNames.Take(5))
			: Display(effectiveAuctioneer);
		return effectiveAuctioneer;
	}

	private static bool IsDesignatedAuctioneerName(string npcName, string primaryAuctioneer)
	{
		return string.Equals(npcName, primaryAuctioneer, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(npcName, "Morris", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(npcName, "Lewis", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(npcName, "Gus", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(npcName, "Krobus", StringComparison.OrdinalIgnoreCase);
	}

	private bool TryHoldStageNpc(string npcName, bool allowNonVillager, out NPC? real)
	{
		real = Game1.getCharacterFromName(npcName);
		if (real == null || NpcBusy.IsStandIn(real))
		{
			real = null;
			return false;
		}
		if (!allowNonVillager && (!real.IsVillager || ChildSafety.IsChild(real.Name, real.Age)))
		{
			real = null;
			return false;
		}
		string heldName = real.Name;
		if (real.IsInvisible && !NpcBusy.IsHeld(heldName, AuctionOwnerKey))
		{
			real = null;
			return false;
		}
		if (!NpcBusy.TryHold(heldName, AuctionOwnerKey, NpcBusyPriority.Auction, () => OnNpcPreempted(heldName)))
		{
			real = null;
			return false;
		}
		return true;
	}

	private static NPC CreateStageClone(NPC real, GameLocation venue, Point tile, int facing)
	{
		AnimatedSprite sprite = new AnimatedSprite(real.Sprite.textureName.Value, 0, real.Sprite.SpriteWidth, real.Sprite.SpriteHeight);
		NPC clone = new NPC(
			sprite,
			tile.ToVector2() * 64f,
			venue.Name,
			facing,
			$"aisv_auction_{real.Name}",
			real is Child ? NpcBusy.BlankPortrait : real.Portrait,
			eventActor: true);
		clone.displayName = real.displayName;
		clone.AllowDynamicAppearance = false;
		clone.Age = real.Age;
		clone.Breather = real.Breather;
		clone.HideShadow = false;
		clone.modData[NpcBusy.StandInKey] = "1";
		clone.modData[StageOwnerModDataKey] = AuctionOwnerKey;
		clone.modData["AIStardewValley.Core/Real"] = real.Name;
		venue.characters.Add(clone);
		clone.currentLocation = venue;
		return clone;
	}

	private void OnNpcPreempted(string npcName)
	{
		_preemptedNpcs[npcName] = true;
		for (int i = _stageClones.Count - 1; i >= 0; i--)
		{
			StageActor actor = _stageClones[i];
			if (!string.Equals(actor.NpcName, npcName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			actor.Real.IsInvisible = false;
			_stageClones.RemoveAt(i);
		}
	}

	private void ReleaseAllStageActors()
	{
		for (int i = 0; i < _stageClones.Count; i++)
		{
			StageActor actor = _stageClones[i];
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
		}
		_stageClones.Clear();
		NpcBusy.ReleaseAll(AuctionOwnerKey);
	}

	public void ForceCleanupAll()
	{
		if (Context.IsMainPlayer)
		{
			if (_auctionActive)
			{
				IReadOnlyList<EscrowSettlementDelta> refunds = _cas.ReleaseAllEscrow();
				DispatchEscrowDeltas(refunds, null, null);
			}
			_cas.CancelRound();
		}
		_auctionActive = false;
		_localHostEscrowHeld = 0;
		_localHostEscrowLotId = "";
		_stageVenue = "";
		_stageAnchorTile = Point.Zero;
		_stageAttendeeDisplaySummary = "";
		_cachedCasVersion = -1;
		_cachedCasSnapshot = null;
		_lastSyncedRemoteKey = default;
		ReleaseAllStageActors();
		Stage.ClearAll();
	}

	internal void SyncStageFromState(AuctionRoundState state)
	{
		if (state == null)
		{
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_lastSyncedRemoteKey = (state.AuctionId, state.Version, state.CurrentLotIndex, state.Phase, state.Venue);
		}
		bool live = state.Lots.Count > 0
			&& state.Phase is not (LotPhase.Cancelled or LotPhase.Scheduled)
			&& state.CurrentLotIndex >= 0
			&& state.CurrentLotIndex < state.Lots.Count;

		if (!live)
		{
			_stageVenue = "";
			_stageAnchorTile = Point.Zero;
			Stage.SyncStage(false, "", Point.Zero, state.Kind, LotPhase.Cancelled, "", 0, false);
			return;
		}
		AuctionLot? lot = state.CurrentLot;
		Point anchor = Context.IsMainPlayer && _stageAnchorTile != Point.Zero
			? _stageAnchorTile
			: ResolveVenueAndAnchor(state.Kind).Anchor;

		_stageVenue = state.Venue ?? "";
		_stageAnchorTile = anchor;
		Stage.SyncStage(
			active: true,
			venueName: state.Venue ?? "",
			anchorTile: anchor,
			kind: state.Kind,
			phase: state.Phase,
			qualifiedItemId: lot?.QualifiedItemId ?? "",
			quality: lot?.Quality ?? 0,
			isUnknownBox: lot?.IsUnknownBox ?? false);
	}

	public void TriggerStageVfxDebug(AuctionVfxCue cue)
	{
		Vector2 pos = Game1.player != null
			? Game1.player.Position + new Vector2(32f, -16f)
			: new Vector2(_stageAnchorTile.X * 64f, _stageAnchorTile.Y * 64f);
		if (!Stage.IsStageActive && Game1.currentLocation != null && Game1.player != null)
		{
			Point p = Game1.player.TilePoint + new Point(0, -2);
			Stage.SyncStage(true, Game1.currentLocation.Name, p, AuctionKind.SaloonShowcase, LotPhase.LiveBidding, "(O)72", 4, false);
		}
		Stage.TriggerCue(cue, pos);
	}

	private AuctionLot CreateSampleContrabandLot()
	{
		int reserve = 180;
		AuctionLot lot = new AuctionLot
		{
			LotId = $"contraband_{Today}_{_random.Next(100, 999)}",
			QualifiedItemId = "(O)107",
			Title = Tr.Get("auction.contraband.sampleTitle", "来路不明的古董彩蛋"),
			StoryHint = Tr.Get("auction.contraband.sampleHint", "卖家戴着斗篷低声交代：越快脱手越好。"),
			OwnerId = "Lewis",
			Source = LotSource.StolenContraband,
			BaseValue = 250,
			ReservePrice = reserve,
			MinIncrement = AuctionRules.ComputeMinIncrement(reserve),
			IsStolen = true,
			StolenVictim = "Pierre",
			Stack = 1,
			Quality = 2
		};
		lot.AppraisalValue = AuctionRules.ComputeAppraisalValue(lot);
		return lot;
	}

	internal static bool TryParseStolen(StardewValley.Mods.ModDataDictionary? modData, out string victim, out int stolenDay)
	{
		victim = "";
		stolenDay = 0;
		if (modData == null || !modData.TryGetValue(StolenItemContract.KeyIsStolen, out string? flag) || !StolenItemContract.IsStolenValue(flag))
		{
			return false;
		}
		if (modData.TryGetValue(StolenItemContract.KeyStolenFrom, out string? v) && !string.IsNullOrWhiteSpace(v))
		{
			victim = v.Trim();
		}
		if (modData.TryGetValue(StolenItemContract.KeyStolenDay, out string? rawDay)
			&& int.TryParse(rawDay?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int day)
			&& day > 0)
		{
			stolenDay = day;
		}
		return true;
	}

	internal static void AttachItemMetadataTags(
		AuctionLot lot,
		string heirloomOwner,
		string heirloomTitle,
		string heirloomStory,
		string heirloomLotId,
		int stolenDay)
	{
		if (lot == null)
		{
			return;
		}
		lot.Tags ??= new List<string>();
		bool hasHeirloom = !string.IsNullOrWhiteSpace(heirloomOwner) || !string.IsNullOrWhiteSpace(heirloomLotId);
		if (hasHeirloom)
		{
			if (!lot.Tags.Contains(TagHeirloom, StringComparer.OrdinalIgnoreCase))
			{
				lot.Tags.Add(TagHeirloom);
			}
			UpsertTag(lot.Tags, TagHeirloomOwnerPrefix, heirloomOwner);
			UpsertTag(lot.Tags, TagHeirloomTitlePrefix, heirloomTitle);
			UpsertTag(lot.Tags, TagHeirloomStoryPrefix, heirloomStory);
			UpsertTag(lot.Tags, TagHeirloomLotIdPrefix, heirloomLotId);
		}
		if (stolenDay > 0)
		{
			UpsertTag(lot.Tags, TagStolenDayPrefix, stolenDay.ToString(System.Globalization.CultureInfo.InvariantCulture));
		}
	}

	internal static bool TryExtractHeirloomMetadata(
		AuctionLot? lot,
		out string owner,
		out string title,
		out string story,
		out string lotId)
	{
		owner = "";
		title = "";
		story = "";
		lotId = "";
		if (lot == null)
		{
			return false;
		}
		bool isHeirloom = lot.Source == LotSource.NpcHeirloom
			|| (lot.Tags != null && lot.Tags.Any(t => string.Equals(t, TagHeirloom, StringComparison.OrdinalIgnoreCase)));
		if (!isHeirloom)
		{
			return false;
		}
		owner = ReadTagValue(lot.Tags, TagHeirloomOwnerPrefix);
		if (string.IsNullOrWhiteSpace(owner))
		{
			owner = lot.OwnerId ?? "";
		}
		title = ReadTagValue(lot.Tags, TagHeirloomTitlePrefix);
		if (string.IsNullOrWhiteSpace(title))
		{
			title = lot.Title ?? "";
		}
		story = ReadTagValue(lot.Tags, TagHeirloomStoryPrefix);
		if (string.IsNullOrWhiteSpace(story))
		{
			story = lot.StoryHint ?? "";
		}
		lotId = ReadTagValue(lot.Tags, TagHeirloomLotIdPrefix);
		if (string.IsNullOrWhiteSpace(lotId))
		{
			lotId = lot.LotId ?? "";
		}
		return !string.IsNullOrWhiteSpace(owner) || !string.IsNullOrWhiteSpace(lotId);
	}

	internal static int ExtractStolenDay(AuctionLot? lot)
	{
		if (lot?.Tags == null)
		{
			return 0;
		}
		string raw = ReadTagValue(lot.Tags, TagStolenDayPrefix);
		return int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int day) && day > 0
			? day
			: 0;
	}

	internal static void ApplyLotModDataTags(Item item, AuctionLot lot)
	{
		if (item == null || lot == null)
		{
			return;
		}
		if (TryExtractHeirloomMetadata(lot, out string hOwner, out string hTitle, out string hStory, out string hLotId))
		{
			foreach (KeyValuePair<string, string> kv in AuctionContracts.BuildHeirloomTags(hOwner, hTitle, hStory, hLotId))
			{
				item.modData[kv.Key] = kv.Value;
			}
		}
		if (lot.IsStolen)
		{
			foreach (KeyValuePair<string, string> kv in StolenItemContract.BuildTags(true, lot.StolenVictim, ExtractStolenDay(lot)))
			{
				item.modData[kv.Key] = kv.Value;
			}
		}
	}

	private static void UpsertTag(List<string> tags, string prefix, string? value)
	{
		tags.RemoveAll(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
		if (!string.IsNullOrWhiteSpace(value))
		{
			tags.Add(prefix + value.Trim());
		}
	}

	private static string ReadTagValue(IReadOnlyList<string>? tags, string prefix)
	{
		if (tags == null)
		{
			return "";
		}
		for (int i = 0; i < tags.Count; i++)
		{
			string t = tags[i];
			if (t != null && t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				return t.Substring(prefix.Length);
			}
		}
		return "";
	}

	private static string SourceTagLabel(LotSource source) => source switch
	{
		LotSource.NpcHeirloom => Tr.Get("auction.source.heirloom", "镇民私货"),
		LotSource.PlayerConsignment => Tr.Get("auction.source.player", "农夫寄拍"),
		LotSource.OpenApiModLot => Tr.Get("auction.source.mod", "外域珍藏"),
		LotSource.UnknownMysteryBox => Tr.Get("auction.source.mystery", "神秘盲盒"),
		LotSource.StolenContraband => Tr.Get("auction.source.contraband", "暗市来路"),
		_ => Tr.Get("auction.source.mart", "小超市精选")
	};

	private static string KindDisplayName(AuctionKind kind) => kind switch
	{
		AuctionKind.CommunityGrand => Tr.Get("auction.kind.grand", "社区沙龙大拍"),
		AuctionKind.UndergroundMidnight => Tr.Get("auction.kind.underground", "午夜暗市"),
		_ => Tr.Get("auction.kind.saloon", "星落餐吧沙龙")
	};

	private static string VenueDisplayName(string venue) => venue switch
	{
		"CommunityCenter" => Tr.Get("auction.venue.cc", "社区中心主厅"),
		"Saloon" => Tr.Get("auction.venue.saloon", "星落餐吧木质客厅"),
		"Sewer" => Tr.Get("auction.venue.sewer", "下水道暗拍角"),
		"Town" => Tr.Get("auction.venue.town", "鹈鹕镇广场"),
		_ => venue
	};

	private static string PhaseLabelText(LotPhase phase) => phase switch
	{
		LotPhase.Previewing => Tr.Get("auction.phase.preview", "开场预展"),
		LotPhase.OpeningCall => Tr.Get("auction.phase.opening", "起拍叫价"),
		LotPhase.LiveBidding => Tr.Get("auction.phase.live", "热拍竞价"),
		LotPhase.GoingOnce => Tr.Get("auction.phase.once", "第一次叫价"),
		LotPhase.GoingTwice => Tr.Get("auction.phase.twice", "最后一次！"),
		LotPhase.Hammered => Tr.Get("auction.phase.hammered", "落槌成交"),
		LotPhase.Unsold => Tr.Get("auction.phase.unsold", "流拍"),
		LotPhase.ConfiscatedBust => Tr.Get("auction.phase.bust", "查封没收"),
		_ => Tr.Get("auction.phase.idle", "整备中")
	};

	private static string FormatTime(int time)
	{
		int h = time / 100;
		int m = time % 100;
		return $"{h:00}:{m:00}";
	}
}
