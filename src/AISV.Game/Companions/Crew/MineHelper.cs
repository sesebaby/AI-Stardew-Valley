using System;
using System.Collections.Generic;
using AISV.Core.Companions;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Monsters;
using StardewValley.Objects;
using StardewValley.Tools;
using SObject = StardewValley.Object;

namespace AISV.Game.Companions;

/// <summary>
/// 同伴下矿/战斗/采矿/救场治疗/安全拾取行为器：
/// 支持 fight（主动打怪）、mine（优先高价值矿脉/木箱/石头 + 近身自卫）、follow（矿洞/火山护航 + 战术响应）；
/// 严守 SDV 1.6 怪物特例、飞行怪陆地投影拦截、镐级过滤与石块破坏顺序，以及多 Chunk Debris 原子拾取。
/// </summary>
internal sealed class MineHelper
{
	private const int HealCooldownTicks = 2100;
	private const int MineSwingCooldownTicks = 32;
	private const int LadderScanRadius = 8;
	private const int LadderPingIntervalTicks = 72;
	private const int DebrisPickupIntervalTicks = 12;
	private const int EmptySearchCooldownTicks = 36;
	private const int UnreachableStoneTicks = 240;
	private const int UnreachableMonsterTicks = 90;
	private const int ClaimStaleTicks = 90;
	private const int WalkStallTicks = 42;
	private const int MaxWalkFails = 3;
	private const float GliderAttackRange = 2.2f;
	private const float GroundAttackRange = 1.85f;
	private const float DebrisPickupPixelsSq = 160f * 160f;

	private static readonly Point[] AdjacentOffsets =
	{
		new(0, 1), new(1, 0), new(-1, 0), new(0, -1),
		new(1, 1), new(-1, 1), new(1, -1), new(-1, -1)
	};

	private static readonly Point[] GliderVantageOffsets =
	{
		new(0, 0),
		new(0, 1), new(1, 0), new(-1, 0), new(0, -1),
		new(1, 1), new(-1, 1), new(1, -1), new(-1, -1),
		new(0, 2), new(2, 0), new(-2, 0), new(0, -2)
	};

	private static readonly object ClaimSync = new();
	private static readonly Dictionary<NPC, Claim> StandClaims = new();
	private static readonly Dictionary<NPC, Claim> StoneClaims = new();
	private static readonly List<NPC> StaleClaims = new();

	private readonly record struct Claim(GameLocation Location, Point Tile, int Tick);

	private readonly NPC _npc;
	private readonly Action<NPC, Item>? _onRareLoot;
	private readonly Action<NPC, string, bool>? _onMonsterKilled;
	private readonly Action<NPC, int>? _onRescueHeal;
	private readonly Action<NPC>? _onLadderSpotted;
	private readonly HashSet<Point> _takenBuffer = new();
	private readonly Dictionary<Point, int> _unreachableStones = new();
	private readonly List<Point> _expiredStones = new();
	private readonly Dictionary<Monster, int> _unreachableMonsters = new();
	private readonly List<Monster> _expiredMonsters = new();
	private readonly HashSet<Debris> _debrisBefore = new();
	private readonly HashSet<Debris> _reportedRare = new();

	private GameLocation? _location;
	private GameLocation? _ladderReportedLoc;
	private Monster? _combatTarget;
	private Point _mineTarget = new(-1, -1);
	private Point _moveStand = new(-1, -1);
	private Seeker.Step? _step;
	private Vector2 _lastWalkPos;
	private int _lastWalkProgressTick;
	private int _walkFails;
	private int _nextAttackTick;
	private int _nextMineTick;
	private int _nextHealTick;
	private int _nextLadderPingTick;
	private int _nextDebrisTick;
	private int _nextMineSearchTick = -1;
	private Point _lastEmptyMineLeaderTile = new(-999, -999);
	private bool _lastEmptyMinePlainPreferred;
	private bool _active;

	public MineHelper(
		NPC npc,
		string task,
		Action<NPC, Item>? onRareLoot = null,
		Action<NPC, string, bool>? onMonsterKilled = null,
		Action<NPC, int>? onRescueHeal = null,
		Action<NPC>? onLadderSpotted = null)
	{
		_npc = npc ?? throw new ArgumentNullException(nameof(npc));
		Task = (task ?? "").Trim().ToLowerInvariant();
		_onRareLoot = onRareLoot;
		_onMonsterKilled = onMonsterKilled;
		_onRescueHeal = onRescueHeal;
		_onLadderSpotted = onLadderSpotted;
	}

	public string Task { get; }

	/// <summary>当前是否正处于战斗或挖矿动作中（为真时 Escort 不应打断）。</summary>
	public bool IsActive => _active;

	/// <summary>累计采矿/打怪完成次数（供调试状态查看）。</summary>
	public int Done { get; private set; }

	/// <summary>是否应该在本帧由 MineHelper 接管评估（必须允许下矿且在矿洞/火山内或为 fight/mine 任务）。</summary>
	public bool ShouldRun(GameLocation? loc, bool minesAllowed = true) =>
		minesAllowed && loc != null && (loc is MineShaft or VolcanoDungeon || Task is "fight" or "mine");

	/// <summary>
	/// 驱动一步冒险逻辑（由 CrewService 按每 4 tick 节流调用，稳态零堆分配）。
	/// 返回 true 表示本同伴正在执行战斗/采矿/找梯，Escort 暂不接管；返回 false 表示空闲可交回 Escort 护航跟随。
	/// </summary>
	public bool Tick(GameLocation loc, Farmer leader, TacticOrder tactic, IList<Point>? takenTiles, bool minesAllowed = true)
	{
		if (!minesAllowed || loc == null || leader == null || !Context.IsWorldReady || Game1.eventUp || loc.currentEvent != null
			|| _npc.currentLocation != loc || leader.currentLocation != loc || _npc.IsInvisible)
		{
			if (_active)
			{
				Stop();
			}
			return false;
		}
		bool inDungeon = loc is MineShaft or VolcanoDungeon;
		if (!inDungeon && Task is not ("fight" or "mine"))
		{
			if (_active)
			{
				Stop();
			}
			return false;
		}
		if (_location != loc)
		{
			ResetLocationState(loc);
		}
		if (inDungeon)
		{
			_npc.farmerPassesThrough = true;
		}

		int tick = Game1.ticks;
		PopulateTaken(takenTiles);
		PruneExpired(tick);
		PruneClaims(tick);

		// 1. 救场治疗（仅矿洞/火山，每名同伴独立 35 秒 CD，优先级最高且不打断当前位置）。
		if (inDungeon)
		{
			TryRescueHeal(loc, leader, tactic, tick);
		}

		// 2. 安全拾取附近 Debris（在领队磁力半径外，原子装入玩家背包，装不下留剩余在地上）。
		if (tick >= _nextDebrisTick)
		{
			_nextDebrisTick = tick + DebrisPickupIntervalTicks;
			TryCollectNearbyDebris(loc, leader);
		}

		// 3. 撤退战术：优先扫描 8 格内梯子/洞口并打亮标记；找不到梯子时在矿洞专心敲石刷梯。
		if (inDungeon && tactic == TacticOrder.Retreat)
		{
			if (TryHandleRetreat(loc, leader, tactic, tick))
			{
				_active = true;
				return true;
			}
			ClearWorkTargets();
			_active = false;
			return false;
		}

		// 4. 确定本模式下的战斗介入半径与是否主动采矿。
		float combatRadius = ResolveCombatRadius(inDungeon, tactic);
		bool wantsMine = WantsMining(loc, inDungeon, tactic);
		bool fightFirst = Task == "fight" || tactic is TacticOrder.Focus or TacticOrder.Guard or TacticOrder.Heal || !wantsMine;

		// 5. 战斗 / 采矿调度。
		if (fightFirst)
		{
			if (combatRadius > 0f && TryCombat(loc, leader, tactic, combatRadius, tick))
			{
				_active = true;
				return true;
			}
			if (wantsMine && TryMine(loc, leader, 6.5f, plainStonePreferred: false, tick))
			{
				_active = true;
				return true;
			}
		}
		else
		{
			// mine 模式默认近身（3 格内）遇怪先自卫，再继续挖高价值矿脉/木箱/石头。
			if (TryCombat(loc, leader, tactic, 3.0f, tick))
			{
				_active = true;
				return true;
			}
			if (TryMine(loc, leader, 6.5f, plainStonePreferred: false, tick))
			{
				_active = true;
				return true;
			}
		}

		ClearWorkTargets();
		_active = false;
		return false;
	}

	public void Stop()
	{
		bool wasActive = _active;
		_active = false;
		_location = null;
		_nextMineSearchTick = -1;
		_lastEmptyMineLeaderTile = new Point(-999, -999);
		ClearWorkTargets();
		if (wasActive)
		{
			_npc.Halt();
			if (_npc.Sprite != null)
			{
				_npc.Sprite.ClearAnimation();
				_npc.Sprite.standAndFaceDirection(_npc.FacingDirection);
			}
		}
	}

	// ---------------- 救场治疗 ----------------

	private void TryRescueHeal(GameLocation loc, Farmer leader, TacticOrder tactic, int tick)
	{
		if (tick < _nextHealTick || leader.health <= 0 || leader.health >= leader.maxHealth)
		{
			return;
		}
		bool urgent = leader.health <= leader.maxHealth * 0.25f;
		bool tacticHeal = tactic == TacticOrder.Heal && leader.health <= leader.maxHealth * 0.65f;
		if (!urgent && !tacticHeal)
		{
			return;
		}
		int amount = MineTacticRules.HealAmount(leader.maxHealth, tactic);
		if (amount <= 0)
		{
			return;
		}
		int before = leader.health;
		leader.health = Math.Min(leader.maxHealth, leader.health + amount);
		int healed = leader.health - before;
		if (healed <= 0)
		{
			return;
		}
		_nextHealTick = tick + HealCooldownTicks;
		_npc.faceGeneralDirection(leader.getStandingPosition(), 0, false, false);
		AdventureEffects.HealHalo(loc, leader);
		_onRescueHeal?.Invoke(_npc, healed);
	}

	// ---------------- 撤退找梯 ----------------

	private bool TryHandleRetreat(GameLocation loc, Farmer leader, TacticOrder tactic, int tick)
	{
		// 贴身极近（2.5 格内）威胁先自卫推开，保玩家安全撤离。
		if (TryCombat(loc, leader, tactic, 2.5f, tick))
		{
			return true;
		}
		if (MineCombatOps.TryFindLadder(loc, leader.TilePoint, LadderScanRadius, out Point ladder))
		{
			if (tick >= _nextLadderPingTick)
			{
				_nextLadderPingTick = tick + LadderPingIntervalTicks;
				AdventureEffects.LadderPing(loc, ladder);
			}
			if (_ladderReportedLoc != loc)
			{
				_ladderReportedLoc = loc;
				_onLadderSpotted?.Invoke(_npc);
			}
			// 已发现梯子时不再继续敲石，交回 Escort 跟着玩家直奔梯子。
			return false;
		}
		// 矿洞内还没看到梯子：专注敲附近可及普通石头刷梯子。
		if (loc is MineShaft)
		{
			return TryMine(loc, leader, 6.0f, plainStonePreferred: true, tick);
		}
		return false;
	}

	// ---------------- 战斗模块 ----------------

	private float ResolveCombatRadius(bool inDungeon, TacticOrder tactic)
	{
		if (inDungeon)
		{
			return tactic switch
			{
				TacticOrder.Focus => 9.0f,
				TacticOrder.Guard => 4.5f,
				TacticOrder.Heal => 3.5f,
				TacticOrder.Retreat => 2.5f,
				_ => Task switch
				{
					"fight" => 7.5f,
					"mine" => 3.0f,
					_ => 4.5f
				}
			};
		}
		return Task switch
		{
			"fight" => tactic == TacticOrder.Focus ? 9.0f : 7.5f,
			"mine" => 3.0f,
			_ => 0f
		};
	}

	private bool WantsMining(GameLocation loc, bool inDungeon, TacticOrder tactic) =>
		Task == "mine"
		&& tactic is not (TacticOrder.Focus or TacticOrder.Guard or TacticOrder.Heal)
		&& (inDungeon
			|| string.Equals(loc.Name, "Mountain", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(loc.Name, "Caldera", StringComparison.OrdinalIgnoreCase));

	private bool TryCombat(GameLocation loc, Farmer leader, TacticOrder tactic, float maxRadius, int tick)
	{
		if (loc is SlimeHutch)
		{
			return false;
		}
		Monster? target = _combatTarget;
		if (target == null || !MineCombatOps.IsAttackableMonster(loc, target) || Vector2.Distance(leader.Tile, target.Tile) > maxRadius + 1.5f)
		{
			target = PickMonster(loc, leader, tactic, maxRadius);
			if (target != _combatTarget)
			{
				_combatTarget = target;
				_mineTarget = new Point(-1, -1);
				ReleaseStoneClaim();
				StopStep();
				_walkFails = 0;
			}
		}
		if (target == null)
		{
			ReleaseStandClaim();
			return false;
		}

		bool isGlider = target.isGlider.Value;
		float dist = Vector2.Distance(_npc.Tile, target.Tile);
		float reach = isGlider ? GliderAttackRange : GroundAttackRange;
		if (dist <= reach && MineCombatOps.HasNpcDamageLOS(loc, _npc, target))
		{
			StopStep();
			_npc.Halt();
			SetStandClaim(loc, _npc.TilePoint, tick);
			_npc.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
			if (tick >= _nextAttackTick)
			{
				ExecuteAttack(loc, leader, target, tactic, tick);
			}
			return true;
		}

		// 飞行怪（Glider）绝不往墙内/岩浆上寻路：走向陆地可通行投影/领队附近拦截位，待其飞入 2.2 格立刻出手。
		Point? stand = isGlider
			? PickGliderInterceptStand(loc, target, leader)
			: PickMonsterFlankStand(loc, target, leader);
		if (stand is not Point dest)
		{
			if (isGlider)
			{
				// 找不到更好的陆地投影位时原地警戒面朝飞行怪等待其靠近。
				StopStep();
				_npc.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
				return dist <= maxRadius;
			}
			_unreachableMonsters[target] = tick + UnreachableMonsterTicks;
			_combatTarget = null;
			ReleaseStandClaim();
			return false;
		}

		SetStandClaim(loc, dest, tick);
		if (_npc.TilePoint == dest)
		{
			StopStep();
			if (!isGlider && !MineCombatOps.HasNpcDamageLOS(loc, _npc, target))
			{
				_unreachableMonsters[target] = tick + UnreachableMonsterTicks;
				_combatTarget = null;
				ReleaseStandClaim();
				return false;
			}
			_npc.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
			return true;
		}

		if (!StepToward(loc, dest, speed: 4, tick))
		{
			if (!isGlider)
			{
				_unreachableMonsters[target] = tick + UnreachableMonsterTicks;
				_combatTarget = null;
				ReleaseStandClaim();
				return false;
			}
			StopStep();
			_npc.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
		}
		return true;
	}

	private void ExecuteAttack(GameLocation loc, Farmer leader, Monster monster, TacticOrder tactic, int tick)
	{
		if (!monster.IsMonster || monster.Health <= 0 || monster.IsInvisible || monster.isInvincible()
			|| !MineCombatOps.HasNpcDamageLOS(loc, _npc, monster))
		{
			return;
		}
		monster.currentLocation ??= loc;
		MineCombatOps.ReadLeaderWeapon(leader, out int weaponMin, out int weaponMax);
		bool fighter = leader.professions.Contains(Farmer.fighter);
		bool brute = leader.professions.Contains(Farmer.brute);
		bool scout = leader.professions.Contains(Farmer.scout);
		bool desperado = leader.professions.Contains(Farmer.desperado);

		(int Min, int Max, float CritChance, float CritMult, float Knockback, int CooldownTicks) stats =
			MineTacticRules.CombatStats(leader.CombatLevel, weaponMin, weaponMax, fighter, brute, scout, desperado, tactic);

		_nextAttackTick = tick + stats.CooldownTicks;
		int healthBefore = monster.Health;
		string monsterName = monster.Name ?? "";
		Rectangle boundingBox = monster.GetBoundingBox();

		// 单次伤害与暴击结算（不走 GameLocation.damageMonster，彻底消除职业双倍乘算、玩家视角 LOS 与持镐打石蟹 0 伤）。
		float critChance = stats.CritChance + (leader.hasBuff("statue_of_blessings_5") ? 0.1f : 0f);
		bool isCrit = Game1.random.NextDouble() < (double)(critChance + leader.LuckLevel * (critChance / 40f));
		if (isCrit)
		{
			loc.playSound("crit");
		}
		int rolled = Game1.random.Next(stats.Min, stats.Max + 1);
		int rawDamage = MineTacticRules.ResolveHitDamage(rolled, isCrit, stats.CritMult, leader.Attack);
		Vector2 trajectory = MineCombatOps.ComputeAwayFromNpcTrajectory(boundingBox, _npc, stats.Knockback, monster);

		AdventureEffects.Slash(loc, _npc, boundingBox.Center.ToVector2(), leader);
		SnapshotDebris(loc);
		int dealt = monster.takeDamage(rawDamage, (int)trajectory.X, (int)trajectory.Y, isBomb: false, addedPrecision: 0.0, leader);
		if (monster.stunTime.Value < 50)
		{
			monster.stunTime.Value = 0;
		}
		if (dealt == -1)
		{
			string miss = Game1.content.LoadString("Strings\\StringsFromCSFiles:Attack_Miss");
			loc.debris.Add(new Debris(miss, 1, new Vector2(boundingBox.Center.X, boundingBox.Center.Y), Color.LightGray, 1f, 0f));
		}
		else
		{
			loc.removeDamageDebris(monster);
			loc.debris.Add(new Debris(
				dealt,
				new Vector2(boundingBox.Center.X + 16, boundingBox.Center.Y),
				isCrit ? Color.Yellow : new Color(255, 130, 0),
				isCrit ? (1f + dealt / 300f) : 1f,
				monster));
		}
		monster.setInvincibleCountdown(225);

		if (monster.Health <= 0)
		{
			MineCombatOps.HandleLeaderMonsterKilled(loc, leader, monster, boundingBox);
			InspectNewRareDebris(loc);
		}
		else if (dealt > 0)
		{
			monster.shedChunks(Game1.random.Next(1, 3));
			if (isCrit)
			{
				AdventureEffects.Sparks(loc, boundingBox.Center.ToVector2(), Color.Yellow, 4);
			}
		}

		bool killed = healthBefore > 0 && (monster.Health <= 0 || !loc.characters.Contains(monster));
		bool downedMummy = monster is Mummy mummy && mummy.reviveTimer.Value > 0;
		if (killed || downedMummy)
		{
			_combatTarget = null;
			ReleaseStandClaim();
		}
		if (killed)
		{
			Done++;
			_onMonsterKilled?.Invoke(_npc, monsterName, MineTacticRules.IsBigMonster(monsterName));
		}
	}

	private Monster? PickMonster(GameLocation loc, Farmer leader, TacticOrder tactic, float maxRadius)
	{
		float maxRadiusSq = maxRadius * maxRadius;
		Vector2 leaderTile = leader.Tile;
		Vector2 npcTile = _npc.Tile;
		Monster? best = null;
		float bestScore = float.MaxValue;
		bool guardBias = tactic == TacticOrder.Guard;

		for (int i = 0; i < loc.characters.Count; i++)
		{
			if (loc.characters[i] is not Monster m || !MineCombatOps.IsAttackableMonster(loc, m))
			{
				continue;
			}
			if (_unreachableMonsters.ContainsKey(m))
			{
				continue;
			}
			Vector2 mt = m.Tile;
			float leaderDistSq = Vector2.DistanceSquared(leaderTile, mt);
			float npcDistSq = Vector2.DistanceSquared(npcTile, mt);
			if (leaderDistSq > maxRadiusSq && npcDistSq > maxRadiusSq)
			{
				continue;
			}
			// Guard 战术优先拦截离玩家最近的怪；其他战术兼顾同伴自身距离与玩家距离。
			float score = guardBias
				? leaderDistSq + npcDistSq * 0.15f
				: npcDistSq + leaderDistSq * 0.45f;
			if (score < bestScore)
			{
				bestScore = score;
				best = m;
			}
		}
		return best;
	}

	private Point? PickMonsterFlankStand(GameLocation loc, Monster monster, Farmer leader) =>
		PickAdjacentStand(loc, monster.TilePoint, leader, loc is MineShaft or VolcanoDungeon, monster, otherPenalty: 40f, leaderPenalty: 18f);

	private Point? PickAdjacentStand(GameLocation loc, Point center, Farmer leader, bool inDungeon, Monster? monsterForLos, float otherPenalty, float leaderPenalty)
	{
		Point me = _npc.TilePoint;
		Point? best = null;
		float bestScore = float.MaxValue;
		for (int i = 0; i < AdjacentOffsets.Length; i++)
		{
			Point cand = new Point(center.X + AdjacentOffsets[i].X, center.Y + AdjacentOffsets[i].Y);
			if (!MineCombatOps.IsStandTileValid(loc, _npc, cand, inDungeon, allowSelfTile: true)
				|| (monsterForLos != null && !MineCombatOps.HasNpcDamageLOSFrom(loc, cand, monsterForLos)))
			{
				continue;
			}
			float dx = cand.X - me.X;
			float dy = cand.Y - me.Y;
			float score = dx * dx + dy * dy;
			if (cand != me && (IsClaimedByOtherStand(loc, cand) || _takenBuffer.Contains(cand)))
			{
				score += otherPenalty;
			}
			if (cand == leader.TilePoint)
			{
				score += leaderPenalty;
			}
			if (score < bestScore)
			{
				bestScore = score;
				best = cand;
			}
		}
		return best;
	}

	private Point? PickGliderInterceptStand(GameLocation loc, Monster glider, Farmer leader)
	{
		bool inDungeon = loc is MineShaft or VolcanoDungeon;
		Vector2 anchor = leader.Tile;
		Vector2 dir = glider.Tile - anchor;
		float dist = dir.Length();
		Point ideal = dist > 0.5f
			? new Point(
				(int)MathF.Round(anchor.X + (dir.X / dist) * Math.Min(2.5f, dist)),
				(int)MathF.Round(anchor.Y + (dir.Y / dist) * Math.Min(2.5f, dist)))
			: leader.TilePoint;

		Point? best = null;
		float bestScore = float.MaxValue;
		Point me = _npc.TilePoint;
		for (int i = 0; i < GliderVantageOffsets.Length; i++)
		{
			Point cand = new Point(ideal.X + GliderVantageOffsets[i].X, ideal.Y + GliderVantageOffsets[i].Y);
			if (!MineCombatOps.IsStandTileValid(loc, _npc, cand, inDungeon, allowSelfTile: true))
			{
				continue;
			}
			float toGlider = Vector2.DistanceSquared(new Vector2(cand.X, cand.Y), glider.Tile);
			float toMe = Vector2.DistanceSquared(new Vector2(cand.X, cand.Y), new Vector2(me.X, me.Y));
			float score = toGlider + toMe * 0.25f;
			if (cand != me && (IsClaimedByOtherStand(loc, cand) || _takenBuffer.Contains(cand)))
			{
				score += 36f;
			}
			if (cand == leader.TilePoint)
			{
				score += 12f;
			}
			if (score < bestScore)
			{
				bestScore = score;
				best = cand;
			}
		}
		return best;
	}

	// ---------------- 采矿与 BreakableContainer ----------------

	private bool TryMine(GameLocation loc, Farmer leader, float maxRadius, bool plainStonePreferred, int tick)
	{
		int pickaxeLevel = MineCombatOps.ReadLeaderPickaxeLevel(leader);
		bool inDungeon = loc is MineShaft or VolcanoDungeon;
		Point target = _mineTarget;
		if (target.X < 0 || !IsValidMineTarget(loc, target, pickaxeLevel, inDungeon)
			|| Vector2.Distance(leader.Tile, new Vector2(target.X, target.Y)) > maxRadius + 2f)
		{
			Point leaderTile = leader.TilePoint;
			int moved = Math.Abs(leaderTile.X - _lastEmptyMineLeaderTile.X) + Math.Abs(leaderTile.Y - _lastEmptyMineLeaderTile.Y);
			if (tick < _nextMineSearchTick && moved < 2 && _lastEmptyMinePlainPreferred == plainStonePreferred)
			{
				_mineTarget = new Point(-1, -1);
				ReleaseStoneClaim();
				ReleaseStandClaim();
				return false;
			}
			if (!TryPickMineTarget(loc, leader, maxRadius, pickaxeLevel, inDungeon, plainStonePreferred, out target))
			{
				_nextMineSearchTick = tick + EmptySearchCooldownTicks;
				_lastEmptyMineLeaderTile = leaderTile;
				_lastEmptyMinePlainPreferred = plainStonePreferred;
				_mineTarget = new Point(-1, -1);
				ReleaseStoneClaim();
				ReleaseStandClaim();
				return false;
			}
			_nextMineSearchTick = -1;
			_mineTarget = target;
			_combatTarget = null;
			SetStoneClaim(loc, target, tick);
			StopStep();
			_walkFails = 0;
		}
		else
		{
			SetStoneClaim(loc, target, tick);
		}

		Point me = _npc.TilePoint;
		if (Math.Max(Math.Abs(me.X - target.X), Math.Abs(me.Y - target.Y)) <= 1)
		{
			StopStep();
			_npc.Halt();
			SetStandClaim(loc, me, tick);
			_npc.faceGeneralDirection(new Vector2(target.X * 64f + 32f, target.Y * 64f + 32f), 0, false, false);
			if (tick >= _nextMineTick)
			{
				ExecuteMineHit(loc, leader, target, pickaxeLevel, tick);
			}
			return true;
		}

		Point? stand = PickStoneStand(loc, target, leader, inDungeon);
		if (stand is not Point dest)
		{
			_unreachableStones[target] = tick + UnreachableStoneTicks;
			_mineTarget = new Point(-1, -1);
			ReleaseStoneClaim();
			ReleaseStandClaim();
			return false;
		}

		SetStandClaim(loc, dest, tick);
		if (!StepToward(loc, dest, speed: 3, tick))
		{
			_unreachableStones[target] = tick + UnreachableStoneTicks;
			_mineTarget = new Point(-1, -1);
			ReleaseStoneClaim();
			ReleaseStandClaim();
			return false;
		}
		return true;
	}

	private void ExecuteMineHit(GameLocation loc, Farmer leader, Point tile, int pickaxeLevel, int tick)
	{
		Vector2 tileVec = new Vector2(tile.X, tile.Y);
		if (!loc.objects.TryGetValue(tileVec, out SObject obj))
		{
			_mineTarget = new Point(-1, -1);
			ReleaseStoneClaim();
			return;
		}

		_nextMineTick = tick + MineSwingCooldownTicks;
		SnapshotDebris(loc);
		Pickaxe pickaxe = new Pickaxe { lastUser = leader, UpgradeLevel = pickaxeLevel };

		if (obj is BreakableContainer container)
		{
			bool broke = container.performToolAction(pickaxe);
			if (broke && loc.objects.ContainsKey(tileVec))
			{
				container.performRemoveAction();
				loc.Objects.Remove(tileVec);
			}
			else if (!loc.objects.ContainsKey(tileVec))
			{
				broke = true;
			}
			AdventureEffects.MineSwing(loc, _npc, tile, broke, isOre: false, isIridium: false, pickaxeLevel: pickaxeLevel, playBreakSound: false);
			if (broke)
			{
				Done++;
				_mineTarget = new Point(-1, -1);
				ReleaseStoneClaim();
				InspectNewRareDebris(loc);
			}
			return;
		}

		if (!obj.IsBreakableStone() || MineTacticRules.RequiredPickaxeLevel(obj.ItemId) > pickaxeLevel)
		{
			_mineTarget = new Point(-1, -1);
			ReleaseStoneClaim();
			return;
		}

		string stoneId = obj.ItemId;
		bool isOre = MineTacticRules.IsMineOreOrGem(stoneId);
		bool isIridium = string.Equals(stoneId, "765", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(stoneId, "46", StringComparison.OrdinalIgnoreCase);

		obj.performToolAction(pickaxe);
		bool stoneBroke = false;
		if (obj.minutesUntilReady.Value <= 0 && loc.objects.ContainsKey(tileVec))
		{
			// 严守 SDV 1.6 引擎顺序：OnStoneDestroyed -> performRemoveAction -> Objects.Remove。
			loc.OnStoneDestroyed(stoneId, tile.X, tile.Y, leader);
			obj.performRemoveAction();
			loc.Objects.Remove(tileVec);
			stoneBroke = true;
		}
		else if (!loc.objects.ContainsKey(tileVec))
		{
			stoneBroke = true;
		}

		AdventureEffects.MineSwing(loc, _npc, tile, stoneBroke, isOre, isIridium, pickaxeLevel);
		if (stoneBroke)
		{
			Done++;
			_mineTarget = new Point(-1, -1);
			ReleaseStoneClaim();
			InspectNewRareDebris(loc);
		}
	}

	private bool TryPickMineTarget(
		GameLocation loc,
		Farmer leader,
		float maxRadius,
		int pickaxeLevel,
		bool inDungeon,
		bool plainStonePreferred,
		out Point chosen)
	{
		chosen = default;
		float radiusSq = maxRadius * maxRadius;
		Vector2 center = leader.Tile;
		Vector2 me = _npc.Tile;
		float bestScore = float.MaxValue;
		bool found = false;

		foreach (KeyValuePair<Vector2, SObject> kv in loc.objects.Pairs)
		{
			Vector2 tv = kv.Key;
			if (Vector2.DistanceSquared(tv, center) > radiusSq)
			{
				continue;
			}
			Point pt = new Point((int)tv.X, (int)tv.Y);
			if (_unreachableStones.ContainsKey(pt) || IsClaimedByOtherStone(loc, pt))
			{
				continue;
			}
			SObject obj = kv.Value;
			int tier;
			if (obj is BreakableContainer)
			{
				if (plainStonePreferred)
				{
					continue;
				}
				tier = 1;
			}
			else if (obj.IsBreakableStone())
			{
				if (MineTacticRules.RequiredPickaxeLevel(obj.ItemId) > pickaxeLevel)
				{
					continue;
				}
				bool isOre = MineTacticRules.IsMineOreOrGem(obj.ItemId);
				if (!inDungeon && !isOre)
				{
					// 非矿洞/火山（例如采石场）只挖高价值矿脉/宝石，不误砸景观杂石。
					continue;
				}
				tier = plainStonePreferred
					? (isOre ? 1 : 0)
					: (isOre ? 0 : 2);
			}
			else
			{
				continue;
			}

			float distSq = Vector2.DistanceSquared(tv, me);
			float score = tier * 120f + distSq;
			if (score < bestScore)
			{
				bestScore = score;
				chosen = pt;
				found = true;
			}
		}
		return found;
	}

	private bool IsValidMineTarget(GameLocation loc, Point tile, int pickaxeLevel, bool inDungeon)
	{
		if (_unreachableStones.ContainsKey(tile) || !loc.objects.TryGetValue(new Vector2(tile.X, tile.Y), out SObject obj))
		{
			return false;
		}
		if (obj is BreakableContainer)
		{
			return true;
		}
		return obj.IsBreakableStone()
			&& (inDungeon || MineTacticRules.IsMineOreOrGem(obj.ItemId))
			&& MineTacticRules.RequiredPickaxeLevel(obj.ItemId) <= pickaxeLevel;
	}

	private Point? PickStoneStand(GameLocation loc, Point stoneTile, Farmer leader, bool inDungeon) =>
		PickAdjacentStand(loc, stoneTile, leader, inDungeon, monsterForLos: null, otherPenalty: 36f, leaderPenalty: 12f);

	// ---------------- 稀有掉落检测与安全 Debris 拾取 ----------------

	private void SnapshotDebris(GameLocation loc)
	{
		_debrisBefore.Clear();
		for (int i = 0; i < loc.debris.Count; i++)
		{
			_debrisBefore.Add(loc.debris[i]);
		}
	}

	private void InspectNewRareDebris(GameLocation loc)
	{
		for (int i = 0; i < loc.debris.Count; i++)
		{
			Debris d = loc.debris[i];
			if (_debrisBefore.Contains(d))
			{
				continue;
			}
			NotifyIfRareDebris(loc, d);
		}
	}

	private void NotifyIfRareDebris(GameLocation loc, Debris d)
	{
		if (_reportedRare.Contains(d))
		{
			return;
		}
		string? id = d.item?.QualifiedItemId ?? d.itemId.Value;
		if (!MineTacticRules.IsRareMineItem(id))
		{
			return;
		}
		Item? display = d.item ?? ItemRegistry.Create(id!, 1, d.itemQuality, allowNull: true);
		if (display == null)
		{
			return;
		}
		_reportedRare.Add(d);
		AdventureEffects.RareLoot(loc, _npc, display);
		_onRareLoot?.Invoke(_npc, display);
	}

	private void TryCollectNearbyDebris(GameLocation loc, Farmer leader)
	{
		if (loc.debris.Count == 0)
		{
			return;
		}
		Vector2 npcPos = _npc.getStandingPosition();
		Vector2 leaderPos = leader.getStandingPosition();
		float magRadius = Math.Max(64f, leader.GetAppliedMagneticRadius());
		float magRadiusSq = magRadius * magRadius;

		for (int i = loc.debris.Count - 1; i >= 0; i--)
		{
			Debris debris = loc.debris[i];
			if (debris.isEssentialItem())
			{
				continue;
			}
			if (debris.debrisType.Value is not (Debris.DebrisType.OBJECT or Debris.DebrisType.ARCHAEOLOGY or Debris.DebrisType.RESOURCE))
			{
				continue;
			}
			if (debris.Chunks.Count == 0)
			{
				continue;
			}
			Vector2 chunkPos = debris.Chunks[0].position.Value;
			if (Vector2.DistanceSquared(chunkPos, npcPos) > DebrisPickupPixelsSq)
			{
				continue;
			}
			// 严守磁力半径边界：已在玩家磁力吸附圈内的掉落物交由原版吸取，不抢吸。
			if (Vector2.DistanceSquared(chunkPos, leaderPos) <= magRadiusSq)
			{
				continue;
			}

			if (debris.item != null)
			{
				NotifyIfRareDebris(loc, debris);
				Item? leftover = leader.addItemToInventory(debris.item);
				if (leftover == null)
				{
					loc.debris.RemoveAt(i);
					PlayPickupPing(loc);
				}
				else
				{
					debris.item = leftover;
				}
				continue;
			}

			string itemId = (debris.itemId.Value ?? "").Trim();
			if (itemId.Length == 0)
			{
				continue;
			}
			int totalChunks = debris.Chunks.Count;
			Item? created = ItemRegistry.Create(itemId, totalChunks, debris.itemQuality, allowNull: true);
			if (created == null || ItemRegistry.GetDataOrErrorItem(created.QualifiedItemId).IsErrorItem)
			{
				continue;
			}
			NotifyIfRareDebris(loc, debris);
			Item? remaining = leader.addItemToInventory(created);
			if (remaining == null)
			{
				loc.debris.RemoveAt(i);
				PlayPickupPing(loc);
			}
			else
			{
				// 背包满或部分装不下：只移除已成功装入的 Chunk，其余留在地上绝不丢物品。
				int collected = totalChunks - remaining.Stack;
				if (collected > 0)
				{
					for (int k = 0; k < collected && debris.Chunks.Count > 0; k++)
					{
						debris.Chunks.RemoveAt(debris.Chunks.Count - 1);
					}
					if (debris.Chunks.Count == 0)
					{
						loc.debris.RemoveAt(i);
					}
					PlayPickupPing(loc);
				}
			}
		}
	}

	private static void PlayPickupPing(GameLocation loc)
	{
		if (loc == Game1.currentLocation)
		{
			loc.playSound("coin");
		}
	}

	// ---------------- 移动、装备读取与占位管理 ----------------

	private bool StepToward(GameLocation loc, Point dest, int speed, int tick)
	{
		if (_step != null && ReferenceEquals(_npc.controller, _step) && _moveStand == dest)
		{
			if (Vector2.DistanceSquared(_npc.Position, _lastWalkPos) >= 16f)
			{
				_lastWalkPos = _npc.Position;
				_lastWalkProgressTick = tick;
				return true;
			}
			if (tick - _lastWalkProgressTick < WalkStallTicks)
			{
				return true;
			}
			StopStep();
			_walkFails++;
		}
		if (_walkFails >= MaxWalkFails)
		{
			_walkFails = 0;
			return false;
		}
		Seeker.Step step = new Seeker.Step(_npc, loc, dest, -1);
		if (step.pathToEndPoint is { Count: > 0 })
		{
			Seeker.Unfreeze?.Invoke(_npc);
			_npc.speed = speed;
			_npc.controller = step;
			_step = step;
			_moveStand = dest;
			_lastWalkPos = _npc.Position;
			_lastWalkProgressTick = tick;
			return true;
		}
		return ++_walkFails < MaxWalkFails;
	}

	private void StopStep()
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
		_moveStand = new Point(-1, -1);
	}

	private void ClearWorkTargets()
	{
		_combatTarget = null;
		_mineTarget = new Point(-1, -1);
		_walkFails = 0;
		StopStep();
		ReleaseStandClaim();
		ReleaseStoneClaim();
	}

	private void ResetLocationState(GameLocation loc)
	{
		ClearWorkTargets();
		_location = loc;
		_unreachableStones.Clear();
		_unreachableMonsters.Clear();
		_reportedRare.Clear();
		_debrisBefore.Clear();
		_nextLadderPingTick = 0;
		_nextMineSearchTick = -1;
		_lastEmptyMineLeaderTile = new Point(-999, -999);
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

	private void PruneExpired(int tick)
	{
		PruneTable(_unreachableStones, _expiredStones, tick, static (_, expiry, now) => now >= expiry);
		PruneTable(_unreachableMonsters, _expiredMonsters, tick, static (m, expiry, now) => now >= expiry || m.Health <= 0);
	}

	private static void PruneTable<TKey>(Dictionary<TKey, int> map, List<TKey> buffer, int tick, Func<TKey, int, int, bool> shouldRemove) where TKey : notnull
	{
		if (map.Count == 0)
		{
			return;
		}
		buffer.Clear();
		foreach (KeyValuePair<TKey, int> kv in map)
		{
			if (shouldRemove(kv.Key, kv.Value, tick))
			{
				buffer.Add(kv.Key);
			}
		}
		for (int i = 0; i < buffer.Count; i++)
		{
			map.Remove(buffer[i]);
		}
	}

	private void SetStandClaim(GameLocation loc, Point tile, int tick) => SetClaim(StandClaims, loc, tile, tick);
	private void ReleaseStandClaim() => ReleaseClaim(StandClaims);
	private void SetStoneClaim(GameLocation loc, Point tile, int tick) => SetClaim(StoneClaims, loc, tile, tick);
	private void ReleaseStoneClaim() => ReleaseClaim(StoneClaims);
	private bool IsClaimedByOtherStand(GameLocation loc, Point tile) => IsClaimedByOther(StandClaims, loc, tile);
	private bool IsClaimedByOtherStone(GameLocation loc, Point tile) => IsClaimedByOther(StoneClaims, loc, tile);

	private void SetClaim(Dictionary<NPC, Claim> map, GameLocation loc, Point tile, int tick)
	{
		lock (ClaimSync)
		{
			map[_npc] = new Claim(loc, tile, tick);
		}
	}

	private void ReleaseClaim(Dictionary<NPC, Claim> map)
	{
		lock (ClaimSync)
		{
			map.Remove(_npc);
		}
	}

	private bool IsClaimedByOther(Dictionary<NPC, Claim> map, GameLocation loc, Point tile)
	{
		lock (ClaimSync)
		{
			foreach (KeyValuePair<NPC, Claim> kv in map)
			{
				if (kv.Key != _npc && kv.Value.Location == loc && kv.Value.Tile == tile)
				{
					return true;
				}
			}
			return false;
		}
	}

	private static void PruneClaims(int tick)
	{
		lock (ClaimSync)
		{
			PruneClaimMap(StandClaims, tick);
			PruneClaimMap(StoneClaims, tick);
		}
	}

	private static void PruneClaimMap(Dictionary<NPC, Claim> map, int tick)
	{
		if (map.Count == 0)
		{
			return;
		}
		StaleClaims.Clear();
		foreach (KeyValuePair<NPC, Claim> kv in map)
		{
			Claim c = kv.Value;
			if (kv.Key.currentLocation != c.Location || tick < c.Tick || tick - c.Tick > ClaimStaleTicks)
			{
				StaleClaims.Add(kv.Key);
			}
		}
		for (int i = 0; i < StaleClaims.Count; i++)
		{
			map.Remove(StaleClaims[i]);
		}
	}
}
