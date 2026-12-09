using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Companions;
using AISV.Game.Awareness;
using AISV.Game.Companions.Crew;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Locations;
using StardewValley.Monsters;
using StardewValley.Pathfinding;
using StardewValley.TerrainFeatures;
using xTile.Layers;
using xTile.Tiles;
using SObject = StardewValley.Object;

namespace AISV.Game.Npcs;

/// <summary>
/// 村民去找农夫：同一张地图走过去；农夫在隔壁的屋里就从门口进去（那张地图没人看着时按路程等一会儿直接进门，
/// 有人看着就真的走到门口）；陪着走时跟着换地图。矿洞这类地方不进，农夫的家要够熟才进。只在房主那边动村民。
/// </summary>
public static class Seeker
{
	/// <summary>清掉村民身上让他走不动的标志（日程末尾的动作、停顿）：日程改写那边提供。</summary>
	public static Action<NPC>? Unfreeze { get; set; }

	/// <summary>from 里通往 to 的门：outside 是 from 里走到这儿就算进门的格子，inside 是进门后在 to 里站的格子。</summary>
	public static bool TryDoor(GameLocation from, GameLocation to, out Point outside, out Point inside)
	{
		outside = inside = Point.Zero;
		Point? arrive = null;
		bool found = false;
		if (to.ParentBuilding is Building b && b.GetParentLocation() == from)
		{
			outside = new Point(b.tileX.Value + b.humanDoor.X, b.tileY.Value + b.humanDoor.Y + 1);
			found = true;
		}
		if (!found)
		{
			foreach (KeyValuePair<Point, string> d in from.doors.Pairs)
			{
				if (Leads(d.Value, to))
				{
					outside = new Point(d.Key.X, d.Key.Y + 1);
					found = true;
					break;
				}
			}
		}
		if (!found)
		{
			foreach (Warp w in from.warps)
			{
				if (Leads(w.TargetName, to))
				{
					outside = new Point(Math.Clamp(w.X, 0, Math.Max(0, from.Map.Layers[0].LayerWidth - 1)), Math.Clamp(w.Y, 0, Math.Max(0, from.Map.Layers[0].LayerHeight - 1)));
					arrive = new Point(w.TargetX, w.TargetY);
					found = true;
					break;
				}
			}
		}
		if (!found)
		{
			return false;
		}
		if (arrive == null)
		{
			foreach (Warp w in to.warps)
			{
				if (Leads(w.TargetName, from))
				{
					arrive = new Point(w.X, w.Y - 1);
					break;
				}
			}
		}
		Point start = arrive ?? Point.Zero;
		inside = OpenNear(to, start, null) ?? start;
		return arrive != null;
	}

	private static bool Leads(string? target, GameLocation to) =>
		!string.IsNullOrWhiteSpace(target) && (string.Equals(target.Trim(), to.NameOrUniqueName, StringComparison.OrdinalIgnoreCase) || string.Equals(target.Trim(), to.Name, StringComparison.OrdinalIgnoreCase));

	/// <summary>矿洞/火山落脚点螺旋偏移表（1 格横向优先防叠罗汉，再纵向、斜角，最后 2 格环）。</summary>
	private static readonly Point[] DungeonLandingOffsets =
	{
		new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
		new(1, 1), new(-1, 1), new(1, -1), new(-1, -1),
		new(2, 0), new(-2, 0), new(0, 2), new(0, -2),
		new(2, 1), new(-2, 1), new(2, -1), new(-2, -1),
		new(1, 2), new(-1, 2), new(1, -2), new(-1, -2),
		new(2, 2), new(-2, 2), new(2, -2), new(-2, -2)
	};

	/// <summary>村民能不能进这张地图：默认矿洞、赌场、更衣室这类不进；<paramref name="allowMines"/> 为真时放行矿洞与火山地牢；农夫的家仍要求够熟（伴侣、恋人随便进）。</summary>
	public static bool MayEnter(GameLocation to, NPC npc, bool allowMines = false)
	{
		if (allowMines)
		{
			if (CompanyRules.NoFollow(to.NameOrUniqueName, allowMines: true))
			{
				return false;
			}
		}
		else if (CompanyRules.NoFollow(to.NameOrUniqueName) || to is MineShaft or VolcanoDungeon)
		{
			return false;
		}
		if (to is FarmHouse house && house.owner is Farmer owner)
		{
			return MayEnterFarmerHome(owner, npc);
		}
		if (to is IslandFarmHouse && Game1.player is Farmer islandOwner)
		{
			return MayEnterFarmerHome(islandOwner, npc);
		}
		return true;
	}

	private static bool MayEnterFarmerHome(Farmer owner, NPC npc)
	{
		Friendship? f = owner.friendshipData.TryGetValue(npc.Name, out Friendship? got) ? got : null;
		bool partner = owner.spouse == npc.Name || f?.IsDating() == true || f?.IsEngaged() == true || f?.IsMarried() == true;
		return CompanyRules.MayEnterHome(owner.getFriendshipHeartLevelForNPC(npc.Name), partner);
	}

	/// <summary>矿洞/火山安全落脚点搜索：在 near 周围 1~2 格（螺旋优先）找避开水/岩浆、不可通行地形、梯子洞口、怪物与其他同伴（并优先横向错开防叠罗汉）的格子；找不到回退 near（配合 farmerPassesThrough = true 永不卡死）。</summary>
	public static Point SafeDungeonLanding(GameLocation loc, Point near, IEnumerable<Point>? taken = null)
	{
		if (loc == null)
		{
			return near;
		}
		Point? fallback = null;
		for (int i = 0; i < DungeonLandingOffsets.Length; i++)
		{
			Point cand = new Point(near.X + DungeonLandingOffsets[i].X, near.Y + DungeonLandingOffsets[i].Y);
			if (!IsSafeDungeonTile(loc, cand, taken))
			{
				continue;
			}
			if (!IsVerticallyStacked(cand, taken))
			{
				return cand;
			}
			fallback ??= cand;
		}
		return fallback ?? near;
	}

	/// <summary>检查格子在矿洞/火山内是否安全可站立（避开水、岩浆、阻挡物、梯子/洞口、活怪与已占用格）。</summary>
	public static bool IsSafeDungeonTile(GameLocation loc, Point p, IEnumerable<Point>? taken = null)
	{
		if (loc == null || p.X < 0 || p.Y < 0)
		{
			return false;
		}
		try
		{
			Vector2 v = new Vector2(p.X, p.Y);
			if (!loc.isTileOnMap(v) || !loc.hasTileAt(p.X, p.Y, "Back") || !loc.isTilePassable(v))
			{
				return false;
			}
			if (loc is MineShaft && loc.getTileIndexAt(p.X, p.Y, "Back", MineShaft.MineTileSheetId) == 77)
			{
				return false;
			}
			if (loc.objects.TryGetValue(v, out SObject obj) && !obj.isPassable())
			{
				return false;
			}
			if (loc.terrainFeatures.TryGetValue(v, out TerrainFeature tf) && !tf.isPassable(null))
			{
				return false;
			}
			for (int i = 0; i < loc.resourceClumps.Count; i++)
			{
				if (loc.resourceClumps[i].occupiesTile(p.X, p.Y))
				{
					return false;
				}
			}
			if (loc.isWaterTile(p.X, p.Y)
				|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(p.X, p.Y, "Water", "Back"))
				|| string.Equals(loc.doesTileHavePropertyNoNull(p.X, p.Y, "Passable", "Back"), "F", StringComparison.OrdinalIgnoreCase)
				|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(p.X, p.Y, "NPCBarrier", "Back"))
				|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(p.X, p.Y, "TemporaryBarrier", "Back")))
			{
				return false;
			}
			Layer? buildings = loc.Map?.GetLayer("Buildings");
			if (buildings != null && p.X < buildings.LayerWidth && p.Y < buildings.LayerHeight && buildings.Tiles[p.X, p.Y] is Tile bTile)
			{
				if (loc is MineShaft && bTile.TileIndex is 173 or 174)
				{
					return false;
				}
				if (!string.Equals(loc.doesTileHavePropertyNoNull(p.X, p.Y, "Passable", "Buildings"), "T", StringComparison.OrdinalIgnoreCase)
					|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(p.X, p.Y, "NPCBarrier", "Buildings"))
					|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(p.X, p.Y, "TemporaryBarrier", "Buildings")))
				{
					return false;
				}
			}
			if (IsLadderOrElevatorAction(loc.doesTileHavePropertyNoNull(p.X, p.Y, "Action", "Buildings"))
				|| IsLadderOrElevatorAction(loc.doesTileHavePropertyNoNull(p.X, p.Y, "Action", "Back")))
			{
				return false;
			}
			for (int i = 0; i < loc.warps.Count; i++)
			{
				Warp w = loc.warps[i];
				if (w.X == p.X && w.Y == p.Y)
				{
					return false;
				}
			}
			Rectangle tileBox = new Rectangle(p.X * 64, p.Y * 64, 64, 64);
			for (int i = 0; i < loc.characters.Count; i++)
			{
				if (loc.characters[i] is Monster m && m.Health > 0 && (m.TilePoint == p || m.GetBoundingBox().Intersects(tileBox)))
				{
					return false;
				}
			}
			return !ContainsTile(taken, p);
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool IsLadderOrElevatorAction(string action) =>
		action.Length > 0
		&& (action.Contains("Ladder", StringComparison.OrdinalIgnoreCase)
			|| action.Contains("MineElevator", StringComparison.OrdinalIgnoreCase));

	private static bool ContainsTile(IEnumerable<Point>? taken, Point p)
	{
		if (taken == null)
		{
			return false;
		}
		if (taken is IList<Point> list)
		{
			for (int i = 0; i < list.Count; i++)
			{
				if (list[i] == p)
				{
					return true;
				}
			}
			return false;
		}
		foreach (Point t in taken)
		{
			if (t == p)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsVerticallyStacked(Point p, IEnumerable<Point>? taken)
	{
		if (taken == null)
		{
			return false;
		}
		if (taken is IList<Point> list)
		{
			for (int i = 0; i < list.Count; i++)
			{
				Point t = list[i];
				if (t.X == p.X && Math.Abs(t.Y - p.Y) == 1)
				{
					return true;
				}
			}
			return false;
		}
		foreach (Point t in taken)
		{
			if (t.X == p.X && Math.Abs(t.Y - p.Y) == 1)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsVerticallyStackedWithCompanion(GameLocation loc, NPC? moving, Point p)
	{
		for (int i = 0; i < loc.characters.Count; i++)
		{
			NPC other = loc.characters[i];
			if (other == moving || other.IsInvisible || !CrewMark.IsOurs(other))
			{
				continue;
			}
			Point ot = other.controller is PathFindController pfc && pfc.endPoint != Point.Zero
				? pfc.endPoint
				: other.TilePoint;
			if (ot.X == p.X && Math.Abs(ot.Y - p.Y) == 1)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>农夫在隔壁、村民进得去：能从村民这张地图找过去。</summary>
	public static bool CanReach(NPC npc, GameLocation? there)
	{
		GameLocation? here = npc.currentLocation;
		return here != null && there != null && (here == there || MayEnter(there, npc) && TryDoor(here, there, out _, out _));
	}

	/// <summary>
	/// center 附近 3 格内能站的一格（离 from 最近的优先）。
	/// 传入 <paramref name="taken"/> 时会避开已占用格，并对与已有同伴同列上下相邻 1 格施加高额惩罚，
	/// 优先挑横向错开或间隔 ≥ 2 格的落脚点，避免 2:1 俯视角下双头叠罗汉挡脸。
	/// </summary>
	public static Point? OpenNear(GameLocation loc, Point center, NPC? moving, Point? from = null, Point? avoid = null, IEnumerable<Point>? taken = null)
	{
		Point? best = null;
		float bestScore = float.MaxValue;
		bool spreadAcrossRings = taken != null;
		for (int r = 0; r <= 3; r++)
		{
			for (int dx = -r; dx <= r; dx++)
			{
				for (int dy = -r; dy <= r; dy++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
					{
						continue;
					}
					Point t = new Point(center.X + dx, center.Y + dy);
					if (t == avoid || ContainsTile(taken, t) || !Open(loc, t, moving))
					{
						continue;
					}
					float score = r * 100f + (from is Point f ? Vector2.Distance(new Vector2(t.X, t.Y), new Vector2(f.X, f.Y)) : 0f);
					bool vertStacked = IsVerticallyStacked(t, taken) || IsVerticallyStackedWithCompanion(loc, moving, t);
					if (vertStacked)
					{
						score += spreadAcrossRings ? 250f : 40f;
					}
					if (spreadAcrossRings && dx == 0 && Math.Abs(dy) == 1)
					{
						score += dy > 0 ? 15f : 8f;
					}
					if (score < bestScore)
					{
						bestScore = score;
						best = t;
					}
				}
			}
			if (best != null && (!spreadAcrossRings || bestScore < (r + 1) * 100f))
			{
				return best;
			}
		}
		return best;
	}

	private static bool Open(GameLocation loc, Point t, NPC? moving)
	{
		if (t.X < 0 || t.Y < 0)
		{
			return false;
		}
		Vector2 v = new Vector2(t.X, t.Y);
		try
		{
			if (!loc.isTileOnMap(v) || FishingCompanion.IsUnwalkableWaterTile(loc, t.X, t.Y) || !loc.isTilePassable(v))
			{
				return false;
			}
			if (!string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(t.X, t.Y, "Passable", "Back")))
			{
				return false;
			}
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC c = loc.characters[i];
				if (c != moving && c.TilePoint == t)
				{
					return false;
				}
			}
			foreach (Farmer f in loc.farmers)
			{
				if (f.TilePoint == t)
				{
					return false;
				}
			}
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>把村民放到别的地图的某一格（进门那一下）。</summary>
	/// <summary>有农夫在附近、看得到他。</summary>
	public static bool Watched(GameLocation loc, NPC npc) => loc.farmers.Any(f => Vector2.Distance(f.Tile, npc.Tile) < 20);

	public static void Put(NPC npc, GameLocation to, Point tile, bool playDoorSound = true)
	{
		npc.controller = null;
		npc.Halt();
		Game1.warpCharacter(npc, to, new Vector2(tile.X, tile.Y));
		if (to is MineShaft or VolcanoDungeon)
		{
			npc.farmerPassesThrough = true;
		}
		if (playDoorSound && Game1.currentLocation == to && to is not (MineShaft or VolcanoDungeon))
		{
			to.localSound("doorClose");
		}
	}

	/// <summary>我们自己的寻路，用来和日程、别的 mod 的区分开。</summary>
	public sealed class Step : PathFindController
	{
		public Step(Character c, GameLocation location, Point end, int facing) : base(c, location, end, facing)
		{
		}
	}

	public enum Result
	{
		/// <summary>到身边了。</summary>
		Beside,
		/// <summary>还在路上（或者正要进门）。</summary>
		Walking,
		/// <summary>刚进了农夫那张地图。</summary>
		Entered,
		/// <summary>那张地图不进（矿洞、不够熟的家）。</summary>
		Refused,
		/// <summary>找不过去（不相邻、走不通）。</summary>
		Lost
	}

	/// <summary>一位村民去找、跟着一位农夫。每 15 tick 调一次 <see cref="Tick"/>；结束时 <see cref="Release"/> 恢复速度。</summary>
	public sealed class Escort
	{
		private readonly int _speed;

		private readonly Func<bool>? _allowMines;

		private readonly List<Point> _takenBuffer = new(8);

		private Point _farmerAt = new Point(-1, -1);

		private int _fails;

		private int _doorAt = -1;

		private string _doorFor = "";

		private Point _lastTile = new Point(-1, -1);

		private int _still;

		public Escort(NPC npc, Func<bool>? allowMines = null)
		{
			Npc = npc;
			_allowMines = allowMines;
			_speed = npc.speed > 0 ? npc.speed : 2;
		}

		public NPC Npc { get; }

		/// <summary>anywhere：农夫去了不相邻的地图（矿车、图腾、坐车）也跟过去（陪着走时）；否则只找隔壁的屋。</summary>
		public Result Tick(Farmer farmer, bool anywhere, int closeTiles = 1)
		{
			GameLocation? here = Npc.currentLocation, there = farmer.currentLocation;
			if (here == null || there == null)
			{
				return Result.Lost;
			}
			if (here is MineShaft or VolcanoDungeon)
			{
				Npc.farmerPassesThrough = true;
			}
			if (here != there)
			{
				return Cross(farmer, here, there, anywhere);
			}
			_doorFor = "";
			bool inDungeon = there is MineShaft or VolcanoDungeon;
			List<Point> others = CollectOtherCompanions(there);
			float d = Vector2.Distance(Npc.Tile, farmer.Tile);
			bool stacked = !inDungeon && ShouldStepAsideForStack(there, Npc.TilePoint);
			if (d <= closeTiles + 0.5f && !stacked)
			{
				StopWalking();
				Npc.faceGeneralDirection(farmer.getStandingPosition(), 0, false, false);
				return Result.Beside;
			}
			Npc.speed = d > 5 ? 5 : 3;
			Point ft = farmer.TilePoint;
			if (Npc.controller is Step walking && Stalled(walking, d))
			{
				return d <= 4 && !stacked ? Result.Beside : Result.Walking;
			}
			if (Npc.controller is Step activeWalk && Math.Abs(ft.X - _farmerAt.X) + Math.Abs(ft.Y - _farmerAt.Y) <= 1)
			{
				if (inDungeon || (!ContainsTile(others, activeWalk.endPoint) && !IsVerticallyStacked(activeWalk.endPoint, others)))
				{
					return Result.Walking;
				}
			}
			_farmerAt = ft;
			Point? spot = inDungeon
				? SafeDungeonLanding(there, ft, others)
				: OpenNear(there, ft, Npc, Npc.TilePoint, ft, others);
			if (d <= closeTiles + 0.5f && stacked && (spot == null || spot == Npc.TilePoint || IsVerticallyStacked(spot.Value, others)))
			{
				StopWalking();
				Npc.faceGeneralDirection(farmer.getStandingPosition(), 0, false, false);
				return Result.Beside;
			}
			if (spot is Point s)
			{
				if (s == Npc.TilePoint)
				{
					StopWalking();
					return Result.Beside;
				}
				Step step = new Step(Npc, there, s, -1);
				if (step.pathToEndPoint != null && step.pathToEndPoint.Count > 0)
				{
					Unfreeze?.Invoke(Npc);
					Npc.controller = step;
					_fails = 0;
					return Result.Walking;
				}
			}
			if (++_fails >= (inDungeon && d > 12f ? 3 : 6))
			{
				// 走不通：离得近就算到了；远的话在矿洞安全瞬移或没人看着时挪过去。
				if (d <= 4)
				{
					return Result.Beside;
				}
				if (spot is Point near && (inDungeon || !Watched(there, Npc)))
				{
					Put(Npc, there, near, playDoorSound: !inDungeon);
					_fails = 0;
					return Result.Walking;
				}
				return Result.Lost;
			}
			return Result.Walking;
		}

		private Result Cross(Farmer farmer, GameLocation here, GameLocation there, bool anywhere)
		{
			bool mines = _allowMines?.Invoke() == true;
			if (!MayEnter(there, Npc, mines))
			{
				StopWalking();
				return Result.Refused;
			}
			// 矿洞与火山是动态生成的 GameLocation 实例：绝不按名字查表，直接以目标实例安全传送并开启穿透。
			if (there is MineShaft or VolcanoDungeon)
			{
				if (!anywhere)
				{
					return Result.Lost;
				}
				Npc.farmerPassesThrough = true;
				Point landing = SafeDungeonLanding(there, farmer.TilePoint, CollectOtherCompanions(there));
				Put(Npc, there, landing, playDoorSound: false);
				_fails = 0;
				return Result.Entered;
			}
			if (!TryDoor(here, there, out Point outside, out Point inside))
			{
				if (!anywhere)
				{
					return Result.Lost;
				}
				if (here is not (MineShaft or VolcanoDungeon) && !Waited(there, 90))
				{
					return Result.Walking;
				}
				Put(Npc, there, OpenNear(there, farmer.TilePoint, Npc, avoid: farmer.TilePoint, taken: CollectOtherCompanions(there)) ?? farmer.TilePoint, playDoorSound: here is not (MineShaft or VolcanoDungeon));
				return Result.Entered;
			}
			if (here.farmers.Any())
			{
				// 有人看着这张地图：真的走到门口再进。
				if (Math.Abs(Npc.TilePoint.X - outside.X) + Math.Abs(Npc.TilePoint.Y - outside.Y) <= 1)
				{
					Put(Npc, there, inside);
					return Result.Entered;
				}
				if (Npc.controller is not Step)
				{
					Point? door = OpenNear(here, outside, Npc, Npc.TilePoint);
					Step step = door is Point p ? new Step(Npc, here, p, -1) : null!;
					if (step?.pathToEndPoint != null && step.pathToEndPoint.Count > 0)
					{
						Unfreeze?.Invoke(Npc);
						Npc.speed = 4;
						Npc.controller = step;
					}
					else if (++_fails >= 6)
					{
						Put(Npc, there, inside);
						return Result.Entered;
					}
				}
				return Result.Walking;
			}
			// 没人看着：按走到门口的路程等一会儿，直接进门。
			int tiles = Math.Abs(Npc.TilePoint.X - outside.X) + Math.Abs(Npc.TilePoint.Y - outside.Y);
			if (!Waited(there, Math.Clamp(tiles * 12, 30, 360)))
			{
				return Result.Walking;
			}
			Put(Npc, there, inside);
			return Result.Entered;
		}

		private List<Point> CollectOtherCompanions(GameLocation loc)
		{
			_takenBuffer.Clear();
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC other = loc.characters[i];
				if (other != Npc && !other.IsInvisible && CrewMark.IsOurs(other))
				{
					Point target = other.controller is PathFindController pfc && pfc.endPoint != Point.Zero
						? pfc.endPoint
						: other.TilePoint;
					_takenBuffer.Add(target);
				}
			}
			return _takenBuffer;
		}

		/// <summary>当前同伴是否正与另一位静止/锚定同伴同格或纵向 1 格叠罗汉，且应由当前同伴主动让位。</summary>
		private bool ShouldStepAsideForStack(GameLocation loc, Point myTile)
		{
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC other = loc.characters[i];
				if (other == Npc || other.IsInvisible || !CrewMark.IsOurs(other))
				{
					continue;
				}
				if (other.controller is PathFindController)
				{
					continue;
				}
				Point ot = other.TilePoint;
				if (ot == myTile)
				{
					if (FishHelper.IsReservedFisher(other) || string.Compare(Npc.Name, other.Name, StringComparison.OrdinalIgnoreCase) > 0)
					{
						return true;
					}
					continue;
				}
				if (ot.X == myTile.X && Math.Abs(ot.Y - myTile.Y) == 1)
				{
					if (myTile.Y > ot.Y || FishHelper.IsReservedFisher(other))
					{
						return true;
					}
				}
			}
			return false;
		}

		/// <summary>
		/// 走着走着卡住（和别的村民叠在一起时谁也走不动）：45 tick 没挪窝，离得近就算到了，
		/// 不然顺着路往前挪一格。
		/// </summary>
		private bool Stalled(Step walking, float d)
		{
			Point t = Npc.TilePoint;
			if (t != _lastTile)
			{
				_lastTile = t;
				_still = 0;
				return false;
			}
			if (++_still < 3)
			{
				return false;
			}
			_still = 0;
			if (d <= 4)
			{
				StopWalking();
				return true;
			}
			if (walking.pathToEndPoint is { Count: > 0 } path)
			{
				Point next = path.Pop();
				Npc.Position = new Vector2(next.X * 64f, next.Y * 64f);
			}
			return true;
		}

		/// <summary>去 there 之前等够 ticks 了没有（换了目标重新数）。</summary>
		private bool Waited(GameLocation there, int ticks)
		{
			if (_doorFor != there.NameOrUniqueName)
			{
				_doorFor = there.NameOrUniqueName;
				_doorAt = Game1.ticks + ticks;
				StopWalking();
			}
			if (Game1.ticks < _doorAt)
			{
				return false;
			}
			_doorFor = "";
			return true;
		}


		private void StopWalking()
		{
			if (Npc.controller is Step)
			{
				Npc.controller = null;
			}
			Npc.Halt();
			Npc.speed = _speed;
		}

		public void Release()
		{
			StopWalking();
			Npc.speed = _speed;
		}
	}
}
