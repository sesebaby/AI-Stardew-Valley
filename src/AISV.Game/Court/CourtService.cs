using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Consequences;
using AISV.Core.Court;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.World;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Objects;

namespace AISV.Game.Court;

/// <summary>
/// 鹈鹕镇社区法庭与悬案卷宗总调度服务（Module 06）：
/// 1) 室内法庭场地安全解析（CommunityCenter 翻修后 -> ManorHouse -> Saloon，规避 Law &amp; Order 自定义地图冲突）；
/// 2) 当安装 sdvhead.LawAndOrderSV.cs 且 sdvhead.LawAndOrderSV_Jail 存在时启用蓝金警徽装饰，并指派 Russell / Shannon 警官与刘易斯镇长同席主审；
/// 3) 使用 NpcBusyPriority.CourtElection(100) 独占法官、证人/嫌疑人与 4 位陪审团/旁听镇民替身，打上 StandInKey 与 CourtStageOwner 标记；
/// 4) 推进模式 A 三轮社区听证与模式 B 每季悬案世界搜证/公开指认，并在结案后异步烘焙《鹈鹕镇周报》头版与清理逮捕标记；
/// 5) 实现 ICourtUiBridge 为手机/电脑「镇民法庭」应用、听证剧场弹窗与头版周报弹窗提供统一状态与动作入口。
/// </summary>
public sealed partial class CourtService : ICourtUiBridge
{
	public const string CourtOwnerKey = "court";
	public const string StageOwnerModDataKey = "AIStardewValley.Core/CourtStageOwner";

	private const string LawAndOrderJailLocation = "sdvhead.LawAndOrderSV_Jail";
	private static readonly string[] LawAndOrderOfficers =
	{
		"sdvhead.LawAndOrderSV_Russell",
		"sdvhead.LawAndOrderSV_Shannon"
	};

	private const int CurfewForceEndTime = 2540;

	private sealed class StageActor
	{
		public string NpcName = "";
		public NPC Real = null!;
		public NPC Clone = null!;
		public GameLocation Venue = null!;
		public Vector2 WorldPos;
		public bool IsJudge;
		public bool IsWitness;
		public bool IsJury;
	}

	private static readonly CourtPersistedBook EmptyBook = new();

	private static readonly string[] JuryPool =
	{
		"Harvey", "Gus", "Robin", "Penny", "Emily", "Clint", "Marnie", "Maru", "Demetrius", "Linus"
	};

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly NpcDirectory _npcs;
	private readonly LedgerService _ledger;
	private readonly SocialSystem _social;
	private readonly Relationships _relationships;
	private readonly ILog _log;
	private readonly Random _random = new();

	private readonly List<StageActor> _stageClones = new(8);
	private readonly Dictionary<string, bool> _preemptedNpcs = new(StringComparer.OrdinalIgnoreCase);

	private bool _isLawAndOrderLoaded;
	private bool _stageActive;
	private string _stageVenue = "";
	private Point _stageAnchorTile;
	private bool _awaitingAi;
	private long _aiRequestSeq;
	private bool _unreadNoticeDeliveredToday;
	private HearingCaseRecord? _lastCompletedHearing;

	public CourtService(
		Func<ModConfig> config,
		Func<DocumentStore?> store,
		NpcDirectory npcs,
		LedgerService ledger,
		SocialSystem social,
		Relationships relationships,
		string modDirectory,
		ILog log,
		bool isLawAndOrderLoaded = false)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
		_ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_relationships = relationships ?? throw new ArgumentNullException(nameof(relationships));
		_log = log ?? NullLog.Instance;
		_isLawAndOrderLoaded = isLawAndOrderLoaded;

		Stage = new CourtStageRenderer(config);
		NewspaperRenderer = new FrontPageNewspaperRenderer(modDirectory, _log);
	}

	public CourtStageRenderer Stage { get; }

	public FrontPageNewspaperRenderer NewspaperRenderer { get; }

	public CourtNetService? Net { get; set; }

	public IAiSender? Ai { get; set; }

	public Func<string>? Language { get; set; }

	public Action<string>? NewsHeadlineSink { get; set; }

	public Action<CourtNewspaperDto>? UnreadNewspaperCueSink { get; set; }

	public Action<long>? ClearArrestPending { get; set; }

	public Action? OpenHearingMenuSink { get; set; }

	public bool IsLawAndOrderLoaded
	{
		get => _isLawAndOrderLoaded;
		set => _isLawAndOrderLoaded = value;
	}

	public CourtPersistedBook? Book => _store()?.Get(CourtPersistedBook.Path, CourtPersistedBook.Doc);

	public bool IsStageActive => _stageActive;

	private static int Today => (Game1.Date?.TotalDays ?? 0) + 1;

	private static int CurrentAbsoluteSeasonIndex()
	{
		int seasonInYear = Utility.getSeasonNumber(Game1.currentSeason ?? "spring");
		return Math.Max(0, Game1.year - 1) * 4 + Math.Clamp(seasonInYear, 0, 3);
	}

	private void Dirty() => _store()?.MarkDirty(CourtPersistedBook.Path);

	private string Display(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		string trimmed = npcName.Trim();
		if (string.Equals(trimmed, "Player", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(trimmed, Game1.player?.Name, StringComparison.OrdinalIgnoreCase))
		{
			return Game1.player?.Name ?? "Farmer";
		}
		return _npcs.Names.Display(trimmed);
	}

	private CourtPersistedBook EffectiveBook()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState?.Book is CourtPersistedBook remoteBook)
		{
			return remoteBook;
		}
		return Book ?? EmptyBook;
	}

	public bool IsPoliceTrimActive()
		=> _isLawAndOrderLoaded && Context.IsWorldReady && Game1.getLocationFromName(LawAndOrderJailLocation) != null;

	// ---------------- 生命周期 ----------------

	public void OnSaveLoaded()
	{
		ForceCleanupAll();
		_lastCompletedHearing = null;
		_unreadNoticeDeliveredToday = false;

		if (Context.IsMainPlayer && Book is CourtPersistedBook book)
		{
			EnsureSeasonalMysteryIfEnabled(book);
			ModConfig cfg = _config();
			bool hearingAllowed = cfg.ModOn
				&& (book.ActiveHearing?.Mode == CourtMode.SeasonalMystery ? cfg.CourtMysteryOn : cfg.CourtHearingOn)
				&& Game1.timeOfDay < CurfewForceEndTime
				&& !Utility.isFestivalDay()
				&& !Game1.isFestival()
				&& !Game1.eventUp;
			if (hearingAllowed
				&& book.ActiveHearing != null
				&& book.ActiveHearing.Phase != CourtPhase.Idle
				&& book.ActiveHearing.Phase != CourtPhase.VerdictDelivered
				&& book.ActiveHearing.Phase != CourtPhase.Archived)
			{
				// 读档时重新就位室内法庭舞台
				SeatCourtFromHearing(book.ActiveHearing);
			}
			Dirty();
		}

		SyncWorldStageAndClues();
	}

	public void OnDayStarted()
	{
		ForceCleanupAll();
		_lastCompletedHearing = null;
		_unreadNoticeDeliveredToday = false;

		if (Context.IsMainPlayer && Book is CourtPersistedBook book)
		{
			if (book.PendingServiceDays > 0)
			{
				book.PendingServiceDays = Math.Max(0, book.PendingServiceDays - 1);
				if (book.PendingServiceDays == 0)
				{
					Notices.Queue(Tr.Get("court.notice.serviceCleared", "社区劳动抵债期已满，小镇档案已为你销案。"));
				}
				else
				{
					Notices.Queue(Tr.Get("court.notice.serviceRemaining", "社区劳动履行中，尚余 {{days}} 天抵债期。", ("days", book.PendingServiceDays)));
				}
			}

			EnsureSeasonalMysteryIfEnabled(book);

			if (!_unreadNoticeDeliveredToday && _config().ModOn && _config().CourtNewspaperOn && !string.IsNullOrWhiteSpace(book.UnreadFrontPageId))
			{
				_unreadNoticeDeliveredToday = true;
				CourtNewspaperDto? latest = BuildLatestNewspaperDto(book);
				if (latest != null)
				{
					Notices.QueueStrong(
						Tr.Get("court.notice.newspaperMorning", "昨日社区法庭《鹈鹕镇周报》头版特刊已送达：{{headline}}", ("headline", latest.Headline)),
						Tr.Get("court.title", "镇民法庭"));
					UnreadNewspaperCueSink?.Invoke(latest);
				}
			}

			Dirty();
			Net?.BroadcastStateSnapshot();
		}

		SyncWorldStageAndClues();
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		if (newTime >= CurfewForceEndTime)
		{
			bool wasActive = _stageActive || Stage.IsCourtActive || _awaitingAi;
			ForceCleanupAll();
			if (wasActive)
			{
				Net?.BroadcastStateSnapshot();
			}
			return;
		}

		ModConfig cfg = _config();
		if (!cfg.ModOn || (!cfg.CourtHearingOn && !cfg.CourtMysteryOn) || Utility.isFestivalDay() || Game1.isFestival() || Game1.eventUp)
		{
			if (_stageActive || Stage.IsStageActive || _awaitingAi)
			{
				ForceCleanupAll();
				Net?.BroadcastStateSnapshot();
			}
			return;
		}

		SyncWorldStageAndClues();
	}

	public void OnUpdateTicked(float dtSeconds)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		ModConfig cfg = _config();
		if (Game1.timeOfDay >= CurfewForceEndTime
			|| Utility.isFestivalDay()
			|| Game1.isFestival()
			|| Game1.eventUp
			|| !cfg.ModOn
			|| (!cfg.CourtHearingOn && !cfg.CourtMysteryOn))
		{
			if (_stageActive || Stage.IsStageActive || _awaitingAi)
			{
				bool shouldBroadcast = _stageActive || Stage.IsCourtActive || _awaitingAi;
				ForceCleanupAll();
				if (shouldBroadcast)
				{
					Net?.BroadcastStateSnapshot();
				}
			}
			return;
		}

		Stage.Update(dtSeconds);
	}

	public void OnWarped(GameLocation? newLocation)
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		Stage.ClearSceneVisualsOnly();
		SyncWorldStageAndClues();
	}

	public void OnDayEnding()
	{
		bool resetInProgress = false;
		bool wasStageActive = _stageActive || Stage.IsCourtActive || _awaitingAi;
		if (Context.IsMainPlayer && Book is CourtPersistedBook book)
		{
			if (book.ActiveHearing != null
				&& book.ActiveHearing.Phase != CourtPhase.VerdictDelivered
				&& book.ActiveHearing.Phase != CourtPhase.Archived)
			{
				book.ActiveHearing.Phase = CourtPhase.Idle;
				book.ActiveHearing = null;
				Dirty();
				resetInProgress = true;
			}
		}

		_lastCompletedHearing = null;
		ForceCleanupAll();
		if (resetInProgress || wasStageActive)
		{
			Net?.BroadcastStateSnapshot();
		}
		Net?.OnDayEnding();
	}

	public void OnSaving()
	{
		ForceCleanupAll();
	}

	public void OnReturnedToTitle()
	{
		_lastCompletedHearing = null;
		ForceCleanupAll();
		CourtStageRenderer.DisposeAtlas();
		NewspaperRenderer.OnReturnedToTitle();
		Net?.OnReturnedToTitle();
	}

	public void OnPeerDisconnected(long peerId)
	{
		Net?.OnPeerDisconnected(peerId);
	}

	public void ForceCleanupAll()
	{
		_stageActive = false;
		_awaitingAi = false;
		_aiRequestSeq++;
		_stageVenue = "";
		_stageAnchorTile = Point.Zero;
		ReleaseAllStageActors();
		Stage.ClearAll();
	}

	// ---------------- 场地解析与 NpcBusy 舞台替身 ----------------

	private static bool IsCommunityCenterRefurbished()
	{
		return Game1.getLocationFromName("CommunityCenter") is CommunityCenter cc
			&& cc.areAllAreasComplete()
			&& !(Game1.MasterPlayer?.mailReceived.Contains("JojaMember") ?? false);
	}

	private static (string VenueName, GameLocation? Loc, Point Anchor) ResolveCourtroomVenueAndAnchor()
	{
		if (IsCommunityCenterRefurbished())
		{
			GameLocation? cc = Game1.getLocationFromName("CommunityCenter");
			if (cc != null)
			{
				return ("CommunityCenter", cc, FindSafeStageTile(cc, new Point(32, 9), maxRadius: 5));
			}
		}

		GameLocation? manor = Game1.getLocationFromName("ManorHouse");
		if (manor != null)
		{
			return ("ManorHouse", manor, FindSafeStageTile(manor, new Point(8, 6), maxRadius: 4));
		}

		GameLocation? saloon = Game1.getLocationFromName("Saloon");
		if (saloon != null)
		{
			return ("Saloon", saloon, FindSafeStageTile(saloon, new Point(24, 19), maxRadius: 6));
		}

		GameLocation? town = Game1.getLocationFromName("Town");
		return ("Town", town, FindSafeStageTile(town, new Point(32, 62), maxRadius: 6));
	}

	private static Point FindSafeStageTile(GameLocation? loc, Point preferred, int maxRadius = 4)
	{
		if (loc == null)
		{
			return preferred;
		}
		for (int pass = 0; pass < 2; pass++)
		{
			bool checkFront = pass == 0;
			for (int r = 0; r <= maxRadius; r++)
			{
				for (int dy = -r; dy <= r; dy++)
				{
					for (int dx = -r; dx <= r; dx++)
					{
						if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
						{
							continue;
						}
						Point p = new(preferred.X + dx, preferred.Y + dy);
						if (IsAreaClear(loc, p, checkFront))
						{
							return p;
						}
					}
				}
			}
		}
		return preferred;
	}

	private static bool IsAreaClear(GameLocation loc, Point anchor, bool checkFront)
	{
		for (int dy = -1; dy <= 2; dy++)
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
		if (loc.isWaterTile(p.X, p.Y)
			|| loc.hasTileAt(p.X, p.Y, "Buildings")
			|| loc.hasTileAt(p.X, p.Y, "AlwaysFront")
			|| (checkFront && loc.hasTileAt(p.X, p.Y, "Front")))
		{
			return false;
		}
		if (loc.doors.ContainsKey(p) || loc.doors.ContainsKey(new Point(p.X, p.Y - 1)))
		{
			return false;
		}
		if (loc.objects.ContainsKey(v) || loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects))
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

	private void SeatCourtFromHearing(HearingCaseRecord hearing)
	{
		(string venueName, GameLocation? venueLoc, Point anchor) = ResolveCourtroomVenueAndAnchor();
		if (venueLoc == null)
		{
			return;
		}
		hearing.VenueName = venueName;
		bool policeTrim = IsPoliceTrimActive();
		hearing.PoliceBadgeActive = policeTrim;
		SeatCourtStageActors(venueLoc, anchor, hearing.WitnessNpc, policeTrim);
		_stageActive = true;
		_stageVenue = venueName;
		_stageAnchorTile = anchor;
	}

	private void SeatCourtStageActors(GameLocation venue, Point anchor, string witnessNpc, bool policeTrim)
	{
		ReleaseAllStageActors();
		_preemptedNpcs.Clear();

		// 1. 主审镇长刘易斯（若 Law & Order SV 加载则并席指派 Russell / Shannon 警官）
		if (TryHoldStageNpc("Lewis", allowNonVillager: true, out NPC? lewis) && lewis != null)
		{
			NPC clone = CreateStageClone(lewis, venue, anchor, 2);
			lewis.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = lewis.Name,
				Real = lewis,
				Clone = clone,
				Venue = venue,
				WorldPos = clone.Position + new Vector2(32f, 32f),
				IsJudge = true
			});
		}

		if (policeTrim)
		{
			for (int i = 0; i < LawAndOrderOfficers.Length; i++)
			{
				if (TryHoldStageNpc(LawAndOrderOfficers[i], allowNonVillager: true, out NPC? officer) && officer != null)
				{
					NPC clone = CreateStageClone(officer, venue, anchor + new Point(1, 0), 2);
					officer.IsInvisible = true;
					_stageClones.Add(new StageActor
					{
						NpcName = officer.Name,
						Real = officer,
						Clone = clone,
						Venue = venue,
						WorldPos = clone.Position + new Vector2(32f, 32f),
						IsJudge = true
					});
					break;
				}
			}
		}

		// 2. 证人 / 嫌疑人站立于证人木台
		if (!string.IsNullOrWhiteSpace(witnessNpc)
			&& !IsAlreadySeated(witnessNpc)
			&& TryHoldStageNpc(witnessNpc, allowNonVillager: false, out NPC? witness)
			&& witness != null)
		{
			NPC clone = CreateStageClone(witness, venue, anchor + new Point(-2, 1), 1);
			witness.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = witness.Name,
				Real = witness,
				Clone = clone,
				Venue = venue,
				WorldPos = clone.Position + new Vector2(32f, 32f),
				IsWitness = true
			});
		}

		// 3. 4 名陪审员 / 旁听镇民坐镇前排（Y+2），动态混入启用成年自创/模组村民
		Point[] juryOffsets = { new(-1, 2), new(0, 2), new(1, 2), new(2, 2) };
		List<string> dynamicJury = BuildDynamicJuryPool();
		int jurySeated = 0;
		for (int i = 0; i < dynamicJury.Count && jurySeated < 4; i++)
		{
			string candidate = dynamicJury[i];
			if (IsAlreadySeated(candidate))
			{
				continue;
			}
			if (!TryHoldStageNpc(candidate, allowNonVillager: false, out NPC? real) || real == null)
			{
				continue;
			}
			Point tile = anchor + juryOffsets[jurySeated++];
			NPC clone = CreateStageClone(real, venue, tile, 0);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				Real = real,
				Clone = clone,
				Venue = venue,
				WorldPos = clone.Position + new Vector2(32f, 32f),
				IsJury = true
			});
		}
	}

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

	private List<string> BuildDynamicJuryPool()
	{
		HashSet<string> baseSet = new(JuryPool, StringComparer.OrdinalIgnoreCase);
		List<string> vanilla = JuryPool
			.Where(c => IsEligibleAdultVillager(Game1.getCharacterFromName(c)))
			.OrderBy(_ => _random.Next())
			.ToList();
		List<string> custom = new();
		List<string> other = new();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (!IsEligibleAdultVillager(n) || baseSet.Contains(n.Name))
			{
				continue;
			}
			if (IsManagedCustomNpc(n.Name))
			{
				custom.Add(n.Name);
			}
			else
			{
				other.Add(n.Name);
			}
		}
		List<string> extras = custom.OrderBy(_ => _random.Next())
			.Concat(other.OrderBy(_ => _random.Next()))
			.ToList();
		List<string> merged = new(vanilla.Count + extras.Count);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
		int max = Math.Max(vanilla.Count, extras.Count);
		for (int i = 0; i < max; i++)
		{
			if (i < vanilla.Count && seen.Add(vanilla[i]))
			{
				merged.Add(vanilla[i]);
			}
			if (i < extras.Count && seen.Add(extras[i]))
			{
				merged.Add(extras[i]);
			}
		}
		return merged;
	}

	private bool IsAlreadySeated(string npcName)
	{
		for (int i = 0; i < _stageClones.Count; i++)
		{
			if (string.Equals(_stageClones[i].NpcName, npcName, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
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
		if (real.IsInvisible && !NpcBusy.IsHeld(heldName, CourtOwnerKey))
		{
			real = null;
			return false;
		}
		if (!NpcBusy.TryHold(heldName, CourtOwnerKey, NpcBusyPriority.CourtElection, () => OnNpcPreempted(heldName)))
		{
			real = null;
			return false;
		}
		return true;
	}

	private static NPC CreateStageClone(NPC real, GameLocation venue, Point tile, int facing)
	{
		AnimatedSprite sprite = new(real.Sprite.textureName.Value, 0, real.Sprite.SpriteWidth, real.Sprite.SpriteHeight);
		NPC clone = new(
			sprite,
			tile.ToVector2() * 64f,
			venue.Name,
			facing,
			$"aisv_court_{real.Name}",
			real is Child ? NpcBusy.BlankPortrait : real.Portrait,
			eventActor: true);
		clone.displayName = real.displayName;
		clone.AllowDynamicAppearance = false;
		clone.Age = real.Age;
		clone.Breather = real.Breather;
		clone.HideShadow = false;
		clone.modData[NpcBusy.StandInKey] = "1";
		clone.modData[StageOwnerModDataKey] = CourtOwnerKey;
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
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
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
		NpcBusy.ReleaseAll(CourtOwnerKey);
	}

	// ---------------- 世界同步与 ICourtUiBridge ----------------

	private void SyncWorldStageAndClues()
	{
		if (!Context.IsWorldReady)
		{
			Stage.ClearAll();
			return;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn
			|| (!cfg.CourtHearingOn && !cfg.CourtMysteryOn)
			|| Game1.timeOfDay >= CurfewForceEndTime
			|| Utility.isFestivalDay()
			|| Game1.isFestival()
			|| Game1.eventUp)
		{
			Stage.ClearAll();
			return;
		}

		bool policeTrim = IsPoliceTrimActive();
		if (Context.IsMainPlayer)
		{
			Stage.SyncCourtState(cfg.CourtHearingOn && _stageActive, _stageVenue, _stageAnchorTile, policeTrim);
		}
		else if (Net?.RemoteState is CourtNetService.CourtSyncSnapshot snap)
		{
			Stage.SyncCourtState(cfg.CourtHearingOn && snap.StageActive, snap.StageVenue, new Point(snap.StageAnchorX, snap.StageAnchorY), snap.PoliceTrimActive);
		}
		else
		{
			Stage.SyncCourtState(false, "", Point.Zero, policeTrim);
		}

		CourtPersistedBook book = EffectiveBook();
		if (cfg.CourtMysteryOn && book.ActiveMystery != null && !book.ActiveMystery.Resolved)
		{
			Stage.SyncWorldClues(BuildWorldCluesForMystery(book.ActiveMystery));
		}
		else
		{
			Stage.SyncWorldClues(null);
		}
	}

	public Texture2D? LoadNewspaperTexture(string pathOrId) => NewspaperRenderer.GetTexture(pathOrId);

	public void MarkFrontPageRead(string? caseId = null)
	{
		if (!Context.IsMainPlayer || Book is not CourtPersistedBook book)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(book.UnreadFrontPageId))
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(caseId) || string.Equals(book.UnreadFrontPageId, caseId.Trim(), StringComparison.OrdinalIgnoreCase))
		{
			book.UnreadFrontPageId = "";
			Dirty();
			Net?.BroadcastStateSnapshot();
		}
	}

	public CourtOverviewDto GetOverview()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState is CourtNetService.CourtSyncSnapshot remote)
		{
			return remote.Overview;
		}
		return BuildOverviewDto(EffectiveBook());
	}

	public CourtHearingStateDto GetHearingState()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState is CourtNetService.CourtSyncSnapshot remote)
		{
			return remote.Hearing;
		}
		return BuildHearingStateDto(EffectiveBook());
	}

	public CourtNewspaperDto? GetLatestNewspaper()
	{
		if (!Context.IsMainPlayer && Net?.RemoteState is CourtNetService.CourtSyncSnapshot remote)
		{
			return remote.LatestNewspaper;
		}
		return BuildLatestNewspaperDto(EffectiveBook());
	}

	internal CourtNetService.CourtSyncSnapshot BuildSyncSnapshot()
	{
		CourtPersistedBook book = Book ?? EmptyBook;
		return new CourtNetService.CourtSyncSnapshot
		{
			Book = book,
			Hearing = BuildHearingStateDto(book),
			Overview = BuildOverviewDto(book),
			LatestNewspaper = BuildLatestNewspaperDto(book),
			StageActive = _stageActive,
			StageVenue = _stageVenue,
			StageAnchorX = _stageAnchorTile.X,
			StageAnchorY = _stageAnchorTile.Y,
			PoliceTrimActive = IsPoliceTrimActive()
		};
	}

	internal void ApplyRemoteSyncSnapshot(CourtNetService.CourtSyncSnapshot snap)
	{
		if (Context.IsMainPlayer || snap == null)
		{
			return;
		}
		SyncWorldStageAndClues();
	}
}
