using System;
using System.Collections.Generic;
using AISV.Core.Awareness;
using AISV.Core.Persona;
using AISV.Game.Awareness;
using AISV.Game.Companions;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using SObject = StardewValley.Object;

namespace AISV.Game.Companions.Crew;

/// <summary>
/// 同伴跟随钓鱼助手：在领队附近寻找安全连通水域与岸边空位，用 <see cref="Seeker.Step"/> 走到岸边，
/// 按 抛竿→等鱼→咬钩→收竿 状态机循环钓鱼并同步播放水花、音效、鱼竿、贝塞尔鱼线、浮漂与头顶鱼获弹出。
/// 渔获复用 <see cref="FishingCompanion.CatchFish"/> 过滤传奇/Boss/任务鱼，按同屏钓鱼人数拉长等待间隔防印钞。
/// </summary>
internal sealed class FishHelper
{
	private const int CastDistance = 4;

	private const int CastingTicks = 24;

	private const int WaitMinTicks = 240;

	private const int WaitMaxTicks = 420;

	private const int BitingTicks = 36;

	private const int ReelingTicks = 30;

	private const int PauseTicks = 30;

	private const int RippleIntervalTicks = 120;

	private const int WalkStallTicks = 60;

	private const int WalkTimeoutTicks = 480;

	private const int MaxWalkFails = 3;

	private const int EmptySearchCooldownTicks = 45;

	private const int UnreachableCooldownTicks = 300;

	private const int ReservationStaleTicks = 120;

	private const int MaxWaterBodiesPerSearch = 3;

	private const int MaxPathChecksPerBody = 8;

	private const int BezierSegments = 24;

	private const CollisionMask ObstacleMask = ~(CollisionMask.Characters | CollisionMask.Farmers);

	private static readonly string[] BlockingLayers = { "Back", "Buildings", "Front" };

	private static readonly string[] BlockingProperties = { "NPCBarrier", "TemporaryBarrier", "NoPath", "NoPathing" };

	private static readonly object ReserveSync = new();

	private static readonly Dictionary<NPC, Reservation> Reserved = new();

	private static readonly List<NPC> StaleReservations = new();

	private readonly struct Reservation
	{
		public Reservation(GameLocation location, Point stand, int tick)
		{
			Location = location;
			Stand = stand;
			LastTick = tick;
		}

		public GameLocation Location { get; }

		public Point Stand { get; }

		public int LastTick { get; }
	}

	private enum Stage
	{
		Idle,
		Walking,
		Casting,
		Waiting,
		Biting,
		Reeling,
		Pause
	}

	private readonly NPC _npc;

	private readonly Action<NPC, Item, long> _keep;

	private readonly Action<SpriteBatch, float, bool> _drawRigCallback;

	private readonly float _phaseOffset;

	private readonly HashSet<Point> _takenBuffer = new();

	private readonly Dictionary<Point, int> _unreachable = new();

	private readonly List<Point> _expiredUnreachable = new();

	private readonly List<(int X, int Y, int DistSq)> _waterSeeds = new();

	private readonly List<(Point Tile, float Score)> _shoreCandidates = new();

	private readonly HashSet<(int X, int Y)> _seenWater = new();

	private Stage _stage;

	private GameLocation? _location;

	private Point _stand;

	private Point _cast;

	private int _depth = 1;

	private int _fishingFacing = 2;

	private int _stageStartTick;

	private int _stageEndTick;

	private int _nextRippleTick;

	private int _nextBiteSplashTick;

	private int _nextSearchTick = -1;

	private Point _lastEmptyLeaderTile = new(-999, -999);

	private Seeker.Step? _step;

	private Vector2 _lastWalkPos;

	private int _lastWalkProgressTick;

	private int _walkFails;

	private bool _drawnInNpcPass;

	public FishHelper(NPC npc, Action<NPC, Item, long> keep)
	{
		_npc = npc ?? throw new ArgumentNullException(nameof(npc));
		_keep = keep ?? throw new ArgumentNullException(nameof(keep));
		_drawRigCallback = DrawFromNpcPass;
		_phaseOffset = Math.Abs((npc.Name?.GetHashCode() ?? 0) % 628) * 0.01f;
	}

	public bool IsActive => _stage != Stage.Idle;

	/// <summary>该 NPC 当前是否已占据钓位（供跟随避让识别锚定垂钓同伴，避免挡住其正脸）。</summary>
	internal static bool IsReservedFisher(NPC? npc)
	{
		if (npc == null)
		{
			return false;
		}
		lock (ReserveSync)
		{
			return Reserved.ContainsKey(npc);
		}
	}

	public bool Tick(GameLocation loc, Farmer leader, int maxRadius, int totalFishers, IList<Point>? takenTiles)
	{
		if (loc == null || leader == null || !Context.IsWorldReady || Game1.eventUp || loc.currentEvent != null
			|| _npc.currentLocation != loc || leader.currentLocation != loc || _npc.IsInvisible)
		{
			if (IsActive)
			{
				Stop();
			}
			return false;
		}
		if (_location != null && _location != loc)
		{
			Stop();
			_unreachable.Clear();
			_nextSearchTick = -1;
		}
		int tick = Game1.ticks;
		int radius = Math.Max(2, maxRadius);
		PopulateTaken(takenTiles);
		PruneUnreachable(tick);
		PruneReservations(tick);
		if (_stage == Stage.Idle)
		{
			Point leaderTile = leader.TilePoint;
			if (tick < _nextSearchTick && Math.Abs(leaderTile.X - _lastEmptyLeaderTile.X) + Math.Abs(leaderTile.Y - _lastEmptyLeaderTile.Y) < 2)
			{
				return false;
			}
			if (!TryPlan(loc, leader, radius, tick, out Point stand, out Point cast, out int depth, out Seeker.Step? step))
			{
				_nextSearchTick = tick + EmptySearchCooldownTicks;
				_lastEmptyLeaderTile = leaderTile;
				return false;
			}
			_nextSearchTick = -1;
			_location = loc;
			_stand = stand;
			_cast = cast;
			_depth = depth;
			_fishingFacing = FaceDirectionToward(stand, cast);
			_walkFails = 0;
			SetReservation(loc, stand, tick);
			if (_npc.TilePoint == stand)
			{
				EnterCasting(loc, tick);
			}
			else
			{
				EnterWalking(loc, step, tick);
			}
			return true;
		}
		// 玩家走出 maxRadius + 3 格、岸边/水格失效或 NPC 被推离岸边时立即收竿复原姿态。
		if (Vector2.Distance(leader.Tile, new Vector2(_stand.X, _stand.Y)) > radius + 3f
			|| (_stage != Stage.Walking && Vector2.Distance(_npc.Tile, new Vector2(_stand.X, _stand.Y)) > 1.5f)
			|| !IsFishableWater(loc, _cast.X, _cast.Y)
			|| !IsSafeShore(loc, _stand, leader, isCurrentStand: true))
		{
			Stop();
			return false;
		}
		SetReservation(loc, _stand, tick);
		switch (_stage)
		{
			case Stage.Walking:
				return TickWalking(loc, tick);
			case Stage.Casting:
				HoldFishingStance();
				if (tick >= _stageEndTick)
				{
					EnterWaiting(loc, tick, totalFishers);
				}
				return true;
			case Stage.Waiting:
				HoldFishingStance();
				if (tick >= _nextRippleTick)
				{
					SpawnWaterSplash(loc, biting: false);
					_nextRippleTick = tick + RippleIntervalTicks;
				}
				if (tick >= _stageEndTick)
				{
					EnterBiting(loc, tick);
				}
				return true;
			case Stage.Biting:
				HoldFishingStance();
				if (tick >= _nextBiteSplashTick)
				{
					SpawnWaterSplash(loc, biting: true);
					_nextBiteSplashTick = int.MaxValue;
				}
				if (tick >= _stageEndTick)
				{
					EnterReeling(loc, leader, tick);
				}
				return true;
			case Stage.Reeling:
				HoldFishingStance();
				if (tick >= _stageEndTick)
				{
					_stage = Stage.Pause;
					_stageStartTick = tick;
					_stageEndTick = tick + PauseTicks;
				}
				return true;
			case Stage.Pause:
				HoldFishingStance();
				if (tick >= _stageEndTick)
				{
					EnterCasting(loc, tick);
				}
				return true;
			default:
				return false;
		}
	}

	public void Stop()
	{
		bool wasActive = IsActive;
		Seeker.Step? ownedStep = _step;
		_stage = Stage.Idle;
		_location = null;
		_stageStartTick = 0;
		_stageEndTick = 0;
		_nextRippleTick = 0;
		_nextBiteSplashTick = 0;
		_walkFails = 0;
		_drawnInNpcPass = false;
		_step = null;
		ReleaseReservation();
		FishingPose.End(_npc);
		bool ownedController = ownedStep != null && ReferenceEquals(_npc.controller, ownedStep);
		if (ownedController)
		{
			_npc.controller = null;
			_npc.Halt();
		}
		if (wasActive && (ownedController || _npc.controller == null))
		{
			_npc.flip = false;
			_npc.drawOffset = Vector2.Zero;
			if (_npc.Sprite != null && _npc.Sprite.CurrentAnimation == null)
			{
				_npc.Sprite.standAndFaceDirection(_npc.FacingDirection);
			}
		}
	}

	public void Draw(SpriteBatch b)
	{
		if (_drawnInNpcPass)
		{
			_drawnInNpcPass = false;
			return;
		}
		if (!CanDrawRig())
		{
			return;
		}
		float npcDepth = Math.Max(0.002f, _npc.drawOnTop ? 0.991f : _npc.StandingPixel.Y / 10000f);
		DrawRig(b, npcDepth);
	}

	// ---------------- 状态机转换 ----------------

	private void EnterWalking(GameLocation loc, Seeker.Step? prebuiltStep, int tick)
	{
		_stage = Stage.Walking;
		_stageStartTick = tick;
		_lastWalkPos = _npc.Position;
		_lastWalkProgressTick = tick;
		Seeker.Step? step = prebuiltStep ?? new Seeker.Step(_npc, loc, _stand, _fishingFacing);
		if (step.pathToEndPoint is { Count: > 0 })
		{
			Seeker.Unfreeze?.Invoke(_npc);
			_npc.speed = 3;
			_npc.controller = step;
			_step = step;
		}
		else
		{
			_step = null;
		}
	}

	private bool TickWalking(GameLocation loc, int tick)
	{
		float dist = Vector2.Distance(_npc.Tile, new Vector2(_stand.X, _stand.Y));
		if ((_npc.TilePoint == _stand && (_npc.controller == null || dist <= 0.45f)) || dist <= 0.35f)
		{
			if (_step != null && ReferenceEquals(_npc.controller, _step))
			{
				_npc.controller = null;
			}
			_step = null;
			EnterCasting(loc, tick);
			return true;
		}
		if (tick - _stageStartTick > WalkTimeoutTicks)
		{
			MarkUnreachable(_stand, tick);
			Stop();
			return false;
		}
		if (Vector2.DistanceSquared(_npc.Position, _lastWalkPos) >= 16f)
		{
			_lastWalkPos = _npc.Position;
			_lastWalkProgressTick = tick;
		}
		else if (tick - _lastWalkProgressTick >= WalkStallTicks)
		{
			if (_step != null && ReferenceEquals(_npc.controller, _step))
			{
				_npc.controller = null;
			}
			_step = null;
			_lastWalkProgressTick = tick;
			_walkFails++;
		}
		if (_step != null && ReferenceEquals(_npc.controller, _step))
		{
			return true;
		}
		if (_walkFails >= MaxWalkFails)
		{
			MarkUnreachable(_stand, tick);
			Stop();
			return false;
		}
		Seeker.Step retry = new Seeker.Step(_npc, loc, _stand, _fishingFacing);
		if (retry.pathToEndPoint is { Count: > 0 })
		{
			Seeker.Unfreeze?.Invoke(_npc);
			_npc.speed = 3;
			_npc.controller = retry;
			_step = retry;
			_lastWalkPos = _npc.Position;
			_lastWalkProgressTick = tick;
			return true;
		}
		if (++_walkFails >= MaxWalkFails)
		{
			MarkUnreachable(_stand, tick);
			Stop();
			return false;
		}
		return true;
	}

	private void EnterCasting(GameLocation loc, int tick)
	{
		_stage = Stage.Casting;
		_stageStartTick = tick;
		_stageEndTick = tick + CastingTicks;
		if (_step != null && ReferenceEquals(_npc.controller, _step))
		{
			_npc.controller = null;
		}
		_step = null;
		HoldFishingStance();
		FishingPose.Begin(_npc, FishingPose.ResolvePose(_npc.Name), _drawRigCallback);
		if (loc == Game1.currentLocation)
		{
			loc.playSound("cast", new Vector2(_stand.X, _stand.Y));
		}
	}

	private void EnterWaiting(GameLocation loc, int tick, int totalFishers)
	{
		_stage = Stage.Waiting;
		_stageStartTick = tick;
		int baseWait = Game1.random.Next(WaitMinTicks, WaitMaxTicks + 1);
		float mult = totalFishers switch
		{
			<= 1 => 1f,
			2 => 1.35f,
			_ => 1.7f
		};
		_stageEndTick = tick + (int)MathF.Round(baseWait * mult);
		_nextRippleTick = tick + RippleIntervalTicks;
		if (loc == Game1.currentLocation)
		{
			loc.playSound("dropItemInWater", new Vector2(_cast.X, _cast.Y));
			SpawnWaterSplash(loc, biting: false);
		}
	}

	private void EnterBiting(GameLocation loc, int tick)
	{
		_stage = Stage.Biting;
		_stageStartTick = tick;
		_stageEndTick = tick + BitingTicks;
		_nextBiteSplashTick = tick + 15;
		if (loc == Game1.currentLocation)
		{
			loc.playSound("fishSlap", new Vector2(_cast.X, _cast.Y));
			SpawnWaterSplash(loc, biting: true);
			_npc.doEmote(16, false);
		}
	}

	private void EnterReeling(GameLocation loc, Farmer leader, int tick)
	{
		_stage = Stage.Reeling;
		_stageStartTick = tick;
		_stageEndTick = tick + ReelingTicks;
		Item? caught = FishingCompanion.CatchFish(loc, leader, new Vector2(_cast.X, _cast.Y), _depth, Game1.random);
		if (caught is SObject fish)
		{
			ApplyLightweightQuality(fish, leader.FishingLevel, _depth);
			if (loc == Game1.currentLocation)
			{
				loc.playSound("pullItemFromWater", new Vector2(_cast.X, _cast.Y));
				SpawnWaterSplash(loc, biting: true);
			}
			_npc.jumpWithoutSound(2f);
			ChoreEffects.Pop(_npc, fish);
			_keep(_npc, fish, leader.UniqueMultiplayerID);
		}
		else if (loc == Game1.currentLocation)
		{
			SpawnWaterSplash(loc, biting: false);
		}
	}

	private void HoldFishingStance()
	{
		_npc.Halt();
		_npc.flip = false;
		_npc.faceDirection(_fishingFacing);
		if (_npc.Sprite != null && _npc.Sprite.CurrentAnimation == null)
		{
			_npc.Sprite.standAndFaceDirection(_fishingFacing);
		}
	}

	/// <summary>按玩家钓鱼等级计算克制的品质（最多金星、不出铱星，不刷玩家钓鱼经验）。</summary>
	private static void ApplyLightweightQuality(SObject fish, int fishingLevel, int depth)
	{
		int level = Math.Max(0, fishingLevel);
		double goldChance = level >= 6 ? Math.Min(0.28, (level - 5) * 0.04 + (depth >= 4 ? 0.05 : 0.0)) : 0.0;
		double silverChance = level >= 2 ? Math.Min(0.45, level * 0.05 + (depth >= 3 ? 0.05 : 0.0)) : 0.0;
		double roll = Game1.random.NextDouble();
		fish.Quality = roll < goldChance
			? SObject.highQuality
			: roll < goldChance + silverChance
				? SObject.medQuality
				: SObject.lowQuality;
	}

	private void SpawnWaterSplash(GameLocation loc, bool biting)
	{
		if (loc != Game1.currentLocation)
		{
			return;
		}
		Vector2 pos = new Vector2(_cast.X * 64f, _cast.Y * 64f + 16f);
		if (biting)
		{
			loc.temporarySprites.Add(new TemporaryAnimatedSprite(
				"TileSheets\\animations",
				new Rectangle(0, 0, 64, 64),
				80f, 8, 0, pos, false, false, 0.001f, 0.015f, Color.White, 0.9f, 0.005f, 0f, 0f));
			return;
		}
		loc.temporarySprites.Add(new TemporaryAnimatedSprite(
			"TileSheets\\animations",
			new Rectangle(0, 0, 64, 64),
			140f, 8, 0, pos, false, false, 0.001f, 0.01f, Color.White, 0.75f, 0.003f, 0f, 0f));
	}

	// ---------------- 水域与安全岸边选点 ----------------

	private bool TryPlan(GameLocation loc, Farmer leader, int maxRadius, int tick, out Point stand, out Point cast, out int depth, out Seeker.Step? step)
	{
		stand = default;
		cast = default;
		depth = 1;
		step = null;
		if (loc.Map == null || loc.Map.Layers.Count == 0 || !loc.canFishHere())
		{
			return false;
		}
		int width = loc.Map.Layers[0].LayerWidth;
		int height = loc.Map.Layers[0].LayerHeight;
		if (width <= 0 || height <= 0)
		{
			return false;
		}
		Point center = leader.TilePoint;
		int seedRadius = maxRadius + 2;
		int seedRadiusSq = seedRadius * seedRadius;
		int minX = Math.Max(0, center.X - seedRadius);
		int maxX = Math.Min(width - 1, center.X + seedRadius);
		int minY = Math.Max(0, center.Y - seedRadius);
		int maxY = Math.Min(height - 1, center.Y + seedRadius);
		_waterSeeds.Clear();
		for (int y = minY; y <= maxY; y++)
		{
			int dy = y - center.Y;
			int dySq = dy * dy;
			for (int x = minX; x <= maxX; x++)
			{
				int dx = x - center.X;
				int distSq = dx * dx + dySq;
				if (distSq <= seedRadiusSq && IsFishableWater(loc, x, y))
				{
					_waterSeeds.Add((x, y, distSq));
				}
			}
		}
		if (_waterSeeds.Count == 0)
		{
			return false;
		}
		_waterSeeds.Sort(static (a, b) => a.DistSq.CompareTo(b.DistSq));
		_seenWater.Clear();
		int maxTiles = Math.Min(65536, width * height);
		int bodiesTried = 0;
		bool ProbeWater(int wx, int wy)
		{
			if (!IsFishableWater(loc, wx, wy))
			{
				return false;
			}
			_seenWater.Add((wx, wy));
			return true;
		}
		bool WalkableShore(int wx, int wy) => FishingCompanion.IsWalkableShoreTile(loc, wx, wy);
		bool CanCastOver(int wx, int wy) => FishingCompanion.CanCastOverTile(loc, wx, wy);
		for (int i = 0; i < _waterSeeds.Count && bodiesTried < MaxWaterBodiesPerSearch; i++)
		{
			(int sx, int sy, _) = _waterSeeds[i];
			if (_seenWater.Contains((sx, sy)))
			{
				continue;
			}
			bodiesTried++;
			WaterBody? body = WaterBody.Discover((sx, sy), width, height, ProbeWater, maxTiles, WalkableShore, CanCastOver);
			if (body == null || body.Shore.Count == 0)
			{
				continue;
			}
			if (TryPickShoreFromBody(loc, leader, body, maxRadius, tick, out stand, out cast, out depth, out step))
			{
				return true;
			}
		}
		return false;
	}

	private bool TryPickShoreFromBody(GameLocation loc, Farmer leader, WaterBody body, int maxRadius, int tick, out Point stand, out Point cast, out int depth, out Seeker.Step? step)
	{
		stand = default;
		cast = default;
		depth = 1;
		step = null;
		Point center = leader.TilePoint;
		Point npcTile = _npc.TilePoint;
		int radiusSq = maxRadius * maxRadius;
		_shoreCandidates.Clear();
		IReadOnlyList<(int X, int Y)> shore = body.Shore;
		for (int i = 0; i < shore.Count; i++)
		{
			(int sx, int sy) = shore[i];
			int ldx = sx - center.X;
			int ldy = sy - center.Y;
			int leaderDistSq = ldx * ldx + ldy * ldy;
			if (leaderDistSq > radiusSq)
			{
				continue;
			}
			Point tile = new Point(sx, sy);
			if (_unreachable.ContainsKey(tile) || !IsSafeShore(loc, tile, leader, isCurrentStand: false))
			{
				continue;
			}
			int ndx = sx - npcTile.X;
			int ndy = sy - npcTile.Y;
			float score = ndx * ndx + ndy * ndy + leaderDistSq * 0.25f;
			if (!body.IsDirectShore((sx, sy)))
			{
				score += 24f;
			}
			score += FisherSpacingPenalty(loc, tile);
			_shoreCandidates.Add((tile, score));
		}
		if (_shoreCandidates.Count == 0)
		{
			return false;
		}
		_shoreCandidates.Sort(static (a, b) => a.Score.CompareTo(b.Score));
		int pathChecks = 0;
		for (int i = 0; i < _shoreCandidates.Count && pathChecks < MaxPathChecksPerBody; i++)
		{
			Point cand = _shoreCandidates[i].Tile;
			if (!body.TryCast((cand.X, cand.Y), CastDistance, out (int X, int Y) castTuple, out int rawDepth))
			{
				continue;
			}
			if (!IsFishableWater(loc, castTuple.X, castTuple.Y))
			{
				continue;
			}
			Point castPoint = new Point(castTuple.X, castTuple.Y);
			int clampedDepth = Math.Clamp(rawDepth, 1, 5);
			if (cand == npcTile)
			{
				stand = cand;
				cast = castPoint;
				depth = clampedDepth;
				step = null;
				return true;
			}
			pathChecks++;
			Seeker.Step candidateStep = new Seeker.Step(_npc, loc, cand, FaceDirectionToward(cand, castPoint));
			if (candidateStep.pathToEndPoint is { Count: > 0 })
			{
				stand = cand;
				cast = castPoint;
				depth = clampedDepth;
				step = candidateStep;
				return true;
			}
			MarkUnreachable(cand, tick);
		}
		return false;
	}

	private static bool IsFishableWater(GameLocation loc, int x, int y) =>
		FishingCompanion.IsFishableWaterTile(loc, x, y);

	private bool IsSafeShore(GameLocation loc, Point tile, Farmer leader, bool isCurrentStand)
	{
		if (tile.X < 0 || tile.Y < 0)
		{
			return false;
		}
		Vector2 v = new Vector2(tile.X, tile.Y);
		if (!loc.isTileOnMap(v) || FishingCompanion.IsUnwalkableWaterTile(loc, tile.X, tile.Y) || !loc.isTilePassable(v))
		{
			return false;
		}
		if (!string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "Passable", "Back")))
		{
			return false;
		}
		for (int i = 0; i < loc.warps.Count; i++)
		{
			Warp w = loc.warps[i];
			if (w.X == tile.X && w.Y == tile.Y)
			{
				return false;
			}
		}
		for (int l = 0; l < BlockingLayers.Length; l++)
		{
			string layer = BlockingLayers[l];
			for (int p = 0; p < BlockingProperties.Length; p++)
			{
				if (!string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, BlockingProperties[p], layer)))
				{
					return false;
				}
			}
		}
		if (loc.IsTileOccupiedBy(v, ObstacleMask, ObstacleMask))
		{
			return false;
		}
		if ((!isCurrentStand || tile != _npc.TilePoint) && _takenBuffer.Contains(tile))
		{
			return false;
		}
		if (IsReservedByOther(loc, tile))
		{
			return false;
		}
		// 已占好钓位时放行农夫/村民穿行（farmerPassesThrough == true）的短暂重叠，避免路人经过误打断钓鱼。
		if (!isCurrentStand)
		{
			if (tile == leader.TilePoint)
			{
				return false;
			}
			foreach (Farmer f in loc.farmers)
			{
				if (f.TilePoint == tile)
				{
					return false;
				}
			}
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC other = loc.characters[i];
				if (other != _npc && other.TilePoint == tile)
				{
					return false;
				}
			}
		}
		return true;
	}

	private void PopulateTaken(IList<Point>? takenTiles)
	{
		_takenBuffer.Clear();
		if (takenTiles == null)
		{
			return;
		}
		for (int i = 0; i < takenTiles.Count; i++)
		{
			_takenBuffer.Add(takenTiles[i]);
		}
	}

	private void MarkUnreachable(Point tile, int tick) => _unreachable[tile] = tick + UnreachableCooldownTicks;

	private void PruneUnreachable(int tick)
	{
		if (_unreachable.Count == 0)
		{
			return;
		}
		_expiredUnreachable.Clear();
		foreach (KeyValuePair<Point, int> kv in _unreachable)
		{
			if (tick >= kv.Value)
			{
				_expiredUnreachable.Add(kv.Key);
			}
		}
		for (int i = 0; i < _expiredUnreachable.Count; i++)
		{
			_unreachable.Remove(_expiredUnreachable[i]);
		}
	}

	private void SetReservation(GameLocation loc, Point stand, int tick)
	{
		lock (ReserveSync)
		{
			Reserved[_npc] = new Reservation(loc, stand, tick);
		}
	}

	private void ReleaseReservation()
	{
		lock (ReserveSync)
		{
			Reserved.Remove(_npc);
		}
	}

	private static void PruneReservations(int tick)
	{
		lock (ReserveSync)
		{
			if (Reserved.Count == 0)
			{
				return;
			}
			StaleReservations.Clear();
			foreach (KeyValuePair<NPC, Reservation> kv in Reserved)
			{
				Reservation r = kv.Value;
				if (kv.Key.currentLocation != r.Location || tick < r.LastTick || tick - r.LastTick > ReservationStaleTicks)
				{
					StaleReservations.Add(kv.Key);
				}
			}
			for (int i = 0; i < StaleReservations.Count; i++)
			{
				Reserved.Remove(StaleReservations[i]);
			}
		}
	}

	private bool IsReservedByOther(GameLocation loc, Point tile)
	{
		lock (ReserveSync)
		{
			foreach (KeyValuePair<NPC, Reservation> kv in Reserved)
			{
				if (kv.Key != _npc && kv.Value.Location == loc && kv.Value.Stand == tile)
				{
					return true;
				}
			}
			return false;
		}
	}

	private float FisherSpacingPenalty(GameLocation loc, Point tile)
	{
		float penalty = 0f;
		foreach (Point t in _takenBuffer)
		{
			int dx = Math.Abs(t.X - tile.X);
			int dy = Math.Abs(t.Y - tile.Y);
			if (dx == 0 && dy == 1)
			{
				penalty = Math.Max(penalty, 24f);
			}
			else if (dx == 1 && dy == 0)
			{
				penalty = Math.Max(penalty, 6f);
			}
		}
		lock (ReserveSync)
		{
			foreach (KeyValuePair<NPC, Reservation> kv in Reserved)
			{
				if (kv.Key == _npc || kv.Value.Location != loc)
				{
					continue;
				}
				int dx = Math.Abs(kv.Value.Stand.X - tile.X);
				int dy = Math.Abs(kv.Value.Stand.Y - tile.Y);
				if (dx == 0 && dy == 1)
				{
					penalty = Math.Max(penalty, 24f);
				}
				else if (dx == 1 && dy == 0)
				{
					penalty = Math.Max(penalty, 6f);
				}
			}
		}
		return penalty;
	}

	private static int FaceDirectionToward(Point from, Point to)
	{
		int dx = to.X - from.X;
		int dy = to.Y - from.Y;
		if (Math.Abs(dx) > Math.Abs(dy))
		{
			return dx > 0 ? 1 : 3;
		}
		return dy > 0 ? 2 : 0;
	}

	// ---------------- 零堆分配钓鱼渲染 ----------------

	private bool CanDrawRig() =>
		!Game1.eventUp
		&& Game1.currentLocation?.currentEvent == null
		&& _stage is Stage.Casting or Stage.Waiting or Stage.Biting or Stage.Reeling or Stage.Pause
		&& !_npc.IsInvisible
		&& _location != null
		&& _location == Game1.currentLocation
		&& _npc.currentLocation == Game1.currentLocation;

	private void DrawFromNpcPass(SpriteBatch b, float npcDepth, bool isMainBatch)
	{
		if (!CanDrawRig())
		{
			return;
		}
		DrawRig(b, npcDepth);
		if (isMainBatch)
		{
			_drawnInNpcPass = true;
		}
	}

	private void DrawRig(SpriteBatch b, float npcDepth)
	{
		if (!FishingCompanion.TryGetBambooPole(out Texture2D poleTex, out Rectangle rod)
			|| Game1.bobbersTexture == null
			|| Game1.bobbersTexture.IsDisposed
			|| Game1.staminaRect == null
			|| Game1.staminaRect.IsDisposed)
		{
			return;
		}
		Rectangle box = _npc.GetBoundingBox();
		Vector2 hand = (FishingPose.IsShowing(_npc)
			? new Vector2(box.Center.X, box.Bottom - 48f + _npc.yJumpOffset + (ChildSafety.IsChild(_npc.Name, _npc.Age) ? 8f : 0f))
			: new Vector2(box.Center.X, box.Top - 12f + _npc.yJumpOffset) + _npc.FacingDirection switch
			{
				1 => new Vector2(16f, 0f),
				3 => new Vector2(-16f, 0f),
				0 => new Vector2(-4f, -10f),
				_ => new Vector2(8f, 8f)
			}) + _npc.drawOffset;
		Vector2 waterCenter = new Vector2(_cast.X * 64f + 32f, _cast.Y * 64f + 30f);
		Vector2 toWater = waterCenter - hand;
		if (toWater.LengthSquared() <= 0.001f)
		{
			return;
		}
		toWater.Normalize();
		int ticks = Game1.ticks;
		float liftOffset = 0f;
		switch (_stage)
		{
			case Stage.Casting:
			{
				float p = Math.Clamp((ticks - _stageStartTick) / (float)CastingTicks, 0f, 1f);
				liftOffset = (1f - p) * 44f;
				break;
			}
			case Stage.Waiting:
				liftOffset = MathF.Sin(ticks * 0.05f + _phaseOffset) * 2.5f;
				break;
			case Stage.Biting:
				liftOffset = -10f + MathF.Sin(ticks * 0.85f + _phaseOffset) * 5.5f;
				break;
			case Stage.Reeling:
			{
				float p = Math.Clamp((ticks - _stageStartTick) / (float)ReelingTicks, 0f, 1f);
				liftOffset = MathF.Sin(p * MathF.PI) * 34f;
				break;
			}
			case Stage.Pause:
				liftOffset = 22f + MathF.Sin(ticks * 0.06f + _phaseOffset) * 2f;
				break;
		}
		Vector2 direction = toWater * 52f + new Vector2(0f, -38f - liftOffset);
		if (direction.LengthSquared() <= 0.0001f)
		{
			direction = new Vector2(0f, -1f);
		}
		else
		{
			direction.Normalize();
		}
		float rigDepth = FishingPose.ComputeRigDepth(_npc, npcDepth);
		Vector2 tipWorld = hand + direction * ((rod.Height - 1) * 4f);
		Vector2 from = Game1.GlobalToLocal(Game1.viewport, hand);
		Vector2 tip = Game1.GlobalToLocal(Game1.viewport, tipWorld);
		float rotation = MathF.Atan2(direction.Y, direction.X) - MathF.PI / 2f;
		b.Draw(poleTex, from, rod, FishingCompanion.BambooPoleTint, rotation, new Vector2(rod.Width / 2f, 0f), 4f, SpriteEffects.None, rigDepth);
		if (_stage == Stage.Pause)
		{
			return;
		}
		Vector2 bobberWorld;
		bool taut = false;
		float jitter = 0f;
		if (_stage == Stage.Casting)
		{
			float p = Math.Clamp((ticks - _stageStartTick) / (float)CastingTicks, 0f, 1f);
			bobberWorld = Vector2.Lerp(tipWorld, waterCenter, p) + new Vector2(0f, -MathF.Sin(p * MathF.PI) * 48f);
			taut = true;
		}
		else if (_stage == Stage.Biting)
		{
			float jx = MathF.Sin(ticks * 1.35f + _phaseOffset) * 2.5f;
			float jy = 4f + MathF.Sin(ticks * 0.95f + _phaseOffset) * 5f;
			bobberWorld = waterCenter + new Vector2(jx, jy);
			taut = true;
			jitter = MathF.Sin(ticks * 1.55f + _phaseOffset) * 2.2f;
		}
		else if (_stage == Stage.Reeling)
		{
			float p = Math.Clamp((ticks - _stageStartTick) / (float)ReelingTicks, 0f, 1f);
			if (p >= 0.6f)
			{
				return;
			}
			bobberWorld = Vector2.Lerp(waterCenter, tipWorld, p / 0.6f);
			taut = true;
		}
		else
		{
			bobberWorld = waterCenter + new Vector2(0f, MathF.Sin(ticks * 0.12f + _phaseOffset) * 2.2f);
		}
		Vector2 end = Game1.GlobalToLocal(Game1.viewport, bobberWorld);
		Vector2 lineEnd = end + new Vector2(0f, -10f);
		Vector2 span = lineEnd - tip;
		Vector2 c1;
		Vector2 c2;
		if (taut)
		{
			c1 = tip + span * 0.33f + new Vector2(jitter, 2f);
			c2 = tip + span * 0.67f + new Vector2(-jitter, 2f);
		}
		else
		{
			c1 = tip + new Vector2(span.X / 3f, span.Y * 2f / 3f + 8f);
			c2 = tip + new Vector2(span.X * 2f / 3f, span.Y * 6f / 5f + 4f);
		}
		Color lineColor = taut ? Color.White * 0.72f : Color.White * 0.55f;
		Vector2 last = tip;
		for (int i = 1; i <= BezierSegments; i++)
		{
			float t = i / (float)BezierSegments;
			float u = 1f - t;
			float uu = u * u;
			float tt = t * t;
			Vector2 p = uu * u * tip + 3f * uu * t * c1 + 3f * u * tt * c2 + tt * t * lineEnd;
			DrawLine(b, last, p, lineColor, rigDepth);
			last = p;
		}
		float bobberDepth = _npc.FacingDirection == 0
			? Math.Min(rigDepth, Math.Max(0.0001f, bobberWorld.Y / 10000f))
			: Math.Clamp(Math.Max(rigDepth, bobberWorld.Y / 10000f), 0.001f, 0.999f);
		Rectangle bobberSource = Game1.getSourceRectForStandardTileSheet(Game1.bobbersTexture, 0, 16, 32);
		bobberSource.Y += 16;
		bobberSource.Height = 16;
		b.Draw(Game1.bobbersTexture, end, bobberSource, Color.White, 0f, new Vector2(8f, 8f), 4f, SpriteEffects.None, bobberDepth);
	}

	private static void DrawLine(SpriteBatch b, Vector2 from, Vector2 to, Color color, float depth)
	{
		Vector2 d = to - from;
		float length = d.Length();
		if (length > 0.01f)
		{
			b.Draw(Game1.staminaRect, from, null, color, MathF.Atan2(d.Y, d.X), new Vector2(0f, 0.5f), new Vector2(length, 1f), SpriteEffects.None, depth);
		}
	}
}
