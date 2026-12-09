using System;
using System.Collections.Generic;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.TerrainFeatures;
using SObject = StardewValley.Object;

namespace AISV.Game.Companions;

/// <summary>
/// 一位同伴手上的农活，看得见地干：挑离他最近的一处，走过去，站定做一下动作（挥手微跳、水花、碎屑、爱心），
/// 再用 <see cref="FarmChoreExecutor"/> 落结果并同步播放特效，然后找下一处。由 <see cref="CrewService"/> 每 15 tick 调一次。
/// </summary>
internal sealed class ChoreRunner
{
	/// <summary>站定做动作的时长。</summary>
	private const int ActTicks = 36;

	/// <summary>一处连着走不过去几次就先不管它。</summary>
	private const int MaxWalkFails = 3;

	/// <summary>附近没活时隔多少 tick 再扫一遍，减少无目标空转开销。</summary>
	private const int EmptyPickCooldownTicks = 45;

	/// <summary>手上没活、有走不过去的地方时，隔多少 tick 清空重试（约 10 秒，路可能被清开了）。</summary>
	private const int RetryUnreachableTicks = 600;

	private static readonly Vector2[] Cardinal = { new(0, 1), new(0, -1), new(1, 0), new(-1, 0) };

	private readonly NPC _npc;

	private readonly Action<Item> _store;

	private readonly HashSet<Vector2> _unreachable = new HashSet<Vector2>();

	private Target? _target;

	private int _actUntil = -1;

	private int _walkFails;

	private int _nextPickTick = -1;

	private Point _lastEmptyCenter = new Point(-999, -999);

	private int _retryUnreachableAt = -1;

	private Point _animalAt = new Point(-1, -1);

	private Seeker.Step? _step;

	private bool _posing;

	public ChoreRunner(NPC npc, string task, Action<Item> store)
	{
		_npc = npc;
		Task = task;
		_store = store;
	}

	public string Task { get; }

	/// <summary>只干这几格（上门帮工约好的那些）；为空时附近的都干。</summary>
	public HashSet<Vector2>? Only { get; init; }

	/// <summary>干完了几处。</summary>
	public int Done { get; private set; }

	/// <summary>走不过去、先不管的几处（调试）。</summary>
	public int Skipped => _unreachable.Count;

	/// <summary>当前正盯着一处活或在做动作。</summary>
	public bool IsActive => _target != null || _actUntil >= 0;

	/// <summary>五种由农活执行器处理的农活。</summary>
	public static bool IsFarmTask(string? task) => task is "water" or "harvest" or "forage" or "clear" or "animals";

	/// <summary>所有同伴支持的现场任务：五种农活 + 钓鱼、挖矿、打怪。</summary>
	public static bool Supports(string? task) => IsFarmTask(task) || task is "fish" or "mine" or "fight";

	private sealed record Target(Vector2 Tile, FarmAnimal? Animal);

	/// <summary>在 loc 里以 center 为中心、radius 格内干一步。这附近没活了返回 false（手上那一下还没做完照样返回 true）。</summary>
	public bool Tick(GameLocation loc, Point center, int radius)
	{
		if (_npc.currentLocation != loc)
		{
			Stop();
			return false;
		}
		if (_actUntil >= 0)
		{
			if (Game1.ticks < _actUntil)
			{
				return true;
			}
			_actUntil = -1;
			Finish(loc);
			return true;
		}
		if (_target is not Target t || !Valid(loc, t))
		{
			_target = null;
			_step = null;
			_animalAt = new Point(-1, -1);
			if (Game1.ticks < _nextPickTick && Math.Abs(center.X - _lastEmptyCenter.X) + Math.Abs(center.Y - _lastEmptyCenter.Y) < 3)
			{
				return false;
			}
			_target = Pick(loc, center, radius);
			_walkFails = 0;
			if (_target == null)
			{
				_nextPickTick = Game1.ticks + EmptyPickCooldownTicks;
				_lastEmptyCenter = center;
				// 走不过去的地方过一阵再试（路可能被你清开了）。
				if (_unreachable.Count > 0)
				{
					if (_retryUnreachableAt < 0)
					{
						_retryUnreachableAt = Game1.ticks + RetryUnreachableTicks;
					}
					else if (Game1.ticks >= _retryUnreachableAt)
					{
						_unreachable.Clear();
						_retryUnreachableAt = -1;
						_nextPickTick = -1;
					}
				}
				return false;
			}
			_nextPickTick = -1;
			_retryUnreachableAt = -1;
			t = _target;
		}
		Point at = t.Animal?.TilePoint ?? new Point((int)t.Tile.X, (int)t.Tile.Y);
		Point me = _npc.TilePoint;
		if (Math.Max(Math.Abs(me.X - at.X), Math.Abs(me.Y - at.Y)) <= 1)
		{
			Begin(loc, t, at);
			return true;
		}
		if (_step != null && ReferenceEquals(_npc.controller, _step) && (t.Animal == null || Math.Abs(at.X - _animalAt.X) + Math.Abs(at.Y - _animalAt.Y) <= 1))
		{
			return true;
		}
		Point? stand = Seeker.OpenNear(loc, at, _npc, me, at);
		Seeker.Step? step = stand is Point s ? new Seeker.Step(_npc, loc, s, -1) : null;
		if (step?.pathToEndPoint is { Count: > 0 })
		{
			Seeker.Unfreeze?.Invoke(_npc);
			_npc.speed = 3;
			_npc.controller = step;
			_step = step;
			_animalAt = t.Animal != null ? at : new Point(-1, -1);
			return true;
		}
		if (++_walkFails >= MaxWalkFails)
		{
			_walkFails = 0;
			_step = null;
			_animalAt = new Point(-1, -1);
			if (Task == "clear" && InTheWay(loc) is Vector2 way)
			{
				// 被树枝石头围住了：先清掉挡路的那一个。
				_target = new Target(way, null);
			}
			else if (stand is Point hop && !Seeker.Watched(loc, _npc))
			{
				// 没人看着：直接挪过去。
				if (_npc.controller is Seeker.Step)
				{
					_npc.controller = null;
				}
				_npc.Halt();
				_npc.Position = new Vector2(hop.X * 64f, hop.Y * 64f);
			}
			else
			{
				_unreachable.Add(t.Tile);
				_target = null;
			}
		}
		return true;
	}

	/// <summary>紧挨着他、挡住路的一处树枝或石头。</summary>
	private Vector2? InTheWay(GameLocation loc)
	{
		Vector2 me = _npc.Tile;
		for (int i = 0; i < Cardinal.Length; i++)
		{
			Vector2 tile = me + Cardinal[i];
			if (loc.objects.TryGetValue(tile, out SObject o) && FarmChoreExecutor.IsDebris(o))
			{
				return tile;
			}
		}
		return null;
	}

	/// <summary>换活、离开这一片或切图时放下手上的。</summary>
	public void Stop()
	{
		_target = null;
		_actUntil = -1;
		_animalAt = new Point(-1, -1);
		_nextPickTick = -1;
		EndPose();
		if (_step != null && ReferenceEquals(_npc.controller, _step))
		{
			_npc.controller = null;
		}
		_step = null;
	}

	private Target? Pick(GameLocation loc, Point center, int radius)
	{
		Vector2 c = new Vector2(center.X, center.Y);
		float radiusSq = (float)radius * radius;
		Vector2 me = _npc.Tile;
		Vector2 bestTile = Vector2.Zero;
		FarmAnimal? bestAnimal = null;
		float bestDist = float.MaxValue;
		bool found = false;

		void Consider(Vector2 tile, FarmAnimal? animal)
		{
			if (Vector2.DistanceSquared(tile, c) > radiusSq || _unreachable.Contains(tile) || (Only != null && !Only.Contains(tile)))
			{
				return;
			}
			float d = Vector2.DistanceSquared(tile, me);
			if (d < bestDist)
			{
				bestDist = d;
				bestTile = tile;
				bestAnimal = animal;
				found = true;
			}
		}

		switch (Task)
		{
			case "water":
				foreach (Vector2 tile in FarmChoreExecutor.Dirt(loc, FarmChoreExecutor.NeedsWater))
				{
					Consider(tile, null);
				}
				break;
			case "harvest":
				foreach (Vector2 tile in FarmChoreExecutor.Dirt(loc, static d => d.readyForHarvest()))
				{
					Consider(tile, null);
				}
				break;
			case "forage":
				foreach (KeyValuePair<Vector2, SObject> pair in loc.objects.Pairs)
				{
					if (FarmChoreExecutor.IsForage(pair.Value))
					{
						Consider(pair.Key, null);
					}
				}
				break;
			case "clear":
				foreach (KeyValuePair<Vector2, SObject> pair in loc.objects.Pairs)
				{
					if (FarmChoreExecutor.IsDebris(pair.Value))
					{
						Consider(pair.Key, null);
					}
				}
				break;
			case "animals":
				foreach (FarmAnimal animal in loc.animals.Values)
				{
					if (!animal.wasPet.Value)
					{
						Consider(animal.Tile, animal);
					}
				}
				break;
		}
		return found ? new Target(bestTile, bestAnimal) : null;
	}

	private bool Valid(GameLocation loc, Target t)
	{
		if (t.Animal != null)
		{
			return !t.Animal.wasPet.Value && t.Animal.currentLocation == loc;
		}
		return Task switch
		{
			"water" => FarmChoreExecutor.DirtAt(loc, t.Tile) is HoeDirt d && FarmChoreExecutor.NeedsWater(d),
			"harvest" => FarmChoreExecutor.DirtAt(loc, t.Tile) is HoeDirt d && d.readyForHarvest(),
			"forage" => loc.objects.TryGetValue(t.Tile, out SObject o) && FarmChoreExecutor.IsForage(o),
			"clear" => loc.objects.TryGetValue(t.Tile, out SObject o) && FarmChoreExecutor.IsDebris(o),
			_ => false
		};
	}

	/// <summary>站定、面朝那一格，做出轻量干活动作；特效与地图结果在 <see cref="Finish"/> 同帧落地。</summary>
	private void Begin(GameLocation loc, Target t, Point at)
	{
		if (_step != null && ReferenceEquals(_npc.controller, _step))
		{
			_npc.controller = null;
		}
		else if (_npc.controller is Seeker.Step)
		{
			_npc.controller = null;
		}
		_step = null;
		_npc.Halt();
		_npc.faceGeneralDirection(new Vector2(at.X * 64 + 32, at.Y * 64 + 32), 0, false, false);
		if (t.Animal != null)
		{
			t.Animal.Halt();
			t.Animal.faceGeneralDirection(_npc.getStandingPosition(), 0, false, false);
		}
		StartPose(loc);
		_actUntil = Game1.ticks + ActTicks;
	}

	private void StartPose(GameLocation loc)
	{
		if (loc != Game1.currentLocation || _npc.Sprite == null)
		{
			return;
		}
		bool flip = _npc.FacingDirection == 3 && _npc.Sprite.textureUsesFlippedRightForLeft;
		int baseFrame = _npc.FacingDirection switch
		{
			0 => 8,
			1 => 4,
			3 => flip ? 4 : 12,
			_ => 0
		};
		_npc.Sprite.setCurrentAnimation(new List<FarmerSprite.AnimationFrame>
		{
			new FarmerSprite.AnimationFrame(baseFrame + 1, 160, secondaryArm: false, flip: flip, hideArm: false),
			new FarmerSprite.AnimationFrame(baseFrame + 3, 180, secondaryArm: false, flip: flip, hideArm: false),
			new FarmerSprite.AnimationFrame(baseFrame, 120, secondaryArm: false, flip: flip, hideArm: false)
		});
		_npc.Sprite.loop = false;
		_posing = true;
		_npc.jumpWithoutSound(Task == "clear" ? 2.4f : 1.8f);
	}

	private void EndPose()
	{
		if (!_posing)
		{
			return;
		}
		_posing = false;
		if (_npc.Sprite != null)
		{
			_npc.Sprite.ClearAnimation();
			_npc.Sprite.standAndFaceDirection(_npc.FacingDirection);
		}
	}

	private void Finish(GameLocation loc)
	{
		if (_target is not Target t)
		{
			return;
		}
		_target = null;
		_animalAt = new Point(-1, -1);
		EndPose();
		if (_npc.currentLocation != loc || (t.Animal != null && t.Animal.currentLocation != loc))
		{
			return;
		}
		Point at = t.Animal?.TilePoint ?? new Point((int)t.Tile.X, (int)t.Tile.Y);
		Point me = _npc.TilePoint;
		if (Math.Max(Math.Abs(me.X - at.X), Math.Abs(me.Y - at.Y)) > 2 || !Valid(loc, t))
		{
			return;
		}
		void Keep(Item item)
		{
			ChoreEffects.Pop(_npc, item);
			_store(item);
		}
		bool did = Task switch
		{
			"water" => Water(loc, t.Tile),
			"harvest" => Harvest(loc, t.Tile, Keep),
			"forage" => Forage(loc, t.Tile, Keep),
			"clear" => Clear(loc, t.Tile, Keep),
			"animals" => t.Animal != null && Pet(t.Animal),
			_ => false
		};
		if (did)
		{
			Done++;
		}
	}

	private static bool Water(GameLocation loc, Vector2 tile)
	{
		if (!FarmChoreExecutor.WaterTile(loc, tile))
		{
			return false;
		}
		ChoreEffects.Water(loc, tile);
		return true;
	}

	private static bool Clear(GameLocation loc, Vector2 tile, Action<Item> keep)
	{
		if (!loc.objects.TryGetValue(tile, out SObject debris) || !FarmChoreExecutor.IsDebris(debris))
		{
			return false;
		}
		if (!FarmChoreExecutor.ClearTile(loc, tile, keep))
		{
			return false;
		}
		ChoreEffects.Clear(loc, tile, debris);
		return true;
	}

	private static bool Harvest(GameLocation loc, Vector2 tile, Action<Item> keep)
	{
		if (!FarmChoreExecutor.HarvestTile(loc, tile, keep))
		{
			return false;
		}
		ChoreEffects.Harvest(loc, tile);
		return true;
	}

	private static bool Forage(GameLocation loc, Vector2 tile, Action<Item> keep)
	{
		if (!FarmChoreExecutor.ForageTile(loc, tile, keep))
		{
			return false;
		}
		ChoreEffects.Forage(loc, tile);
		return true;
	}

	private static bool Pet(FarmAnimal a)
	{
		if (!FarmChoreExecutor.Pet(a))
		{
			return false;
		}
		ChoreEffects.Pet(a);
		return true;
	}
}
