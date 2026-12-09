using System;
using System.Collections.Generic;
using AISV.Core.Companions;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Monsters;
using StardewValley.Quests;
using StardewValley.SpecialOrders;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;
using xTile;
using xTile.Layers;
using xTile.Tiles;
using SObject = StardewValley.Object;

namespace AISV.Game.Companions;

/// <summary>
/// 矿洞/野外战斗与采矿共享无状态操作集合：
/// 1) 供 <see cref="MineHelper"/> 复用的 SDV 1.6 怪物过滤、视线 LOS、击退向量、站位校验、找梯子与领队击杀结算；
/// 2) 供 <see cref="AdventurerEncounterService"/> 使用的独立 NPC 战斗与挖矿结算（不触发玩家经验、戒指或任务统计）。
/// </summary>
internal static class MineCombatOps
{
	/// <summary>严守全部 SDV 1.6 怪物过滤特例。</summary>
	public static bool IsAttackableMonster(GameLocation loc, Monster monster) =>
		loc is not SlimeHutch
		&& monster.Health > 0
		&& !monster.IsInvisible
		&& loc.characters.Contains(monster)
		&& !monster.isInvincible()
		&& monster is not Spiker
		&& !(monster is Bug bug && bug.isArmoredBug.Value)
		&& !(monster is RockCrab crab && crab.waiter)
		&& !(monster is Mummy mummy && mummy.reviveTimer.Value > 0)
		&& !(monster is Duggy duggy && duggy.DamageToFarmer == 0);

	public static bool HasNpcDamageLOS(GameLocation loc, NPC attacker, Monster monster) =>
		attacker != null && HasNpcDamageLOSFrom(loc, attacker.TilePoint, monster);

	public static bool HasNpcDamageLOSFrom(GameLocation loc, Point from, Monster monster)
	{
		if (monster.isGlider.Value || monster.ignoreDamageLOS.Value)
			return true;
		Point to = monster.TilePoint;
		if (Math.Abs(from.X - to.X) + Math.Abs(from.Y - to.Y) <= 1)
			return true;
		return HasDamageLOSAxis(loc, from, to, horizontalBias: true)
			|| HasDamageLOSAxis(loc, from, to, horizontalBias: false);
	}

	private static bool HasDamageLOSAxis(GameLocation loc, Point from, Point to, bool horizontalBias)
	{
		int dx = to.X - from.X, dy = to.Y - from.Y, x = from.X, y = from.Y;
		while (dx != 0 || dy != 0)
		{
			if (horizontalBias ? Math.Abs(dx) >= Math.Abs(dy) : Math.Abs(dx) > Math.Abs(dy))
			{
				int s = Math.Sign(dx);
				x += s;
				dx -= s;
			}
			else
			{
				int s = Math.Sign(dy);
				y += s;
				dy -= s;
			}
			if (x == to.X && y == to.Y)
				break;
			if ((loc.objects.TryGetValue(new Vector2(x, y), out SObject obj) && !obj.isPassable()) || loc.BlocksDamageLOS(x, y))
				return false;
		}
		return true;
	}

	public static Vector2 ComputeAwayFromNpcTrajectory(Rectangle monsterBox, NPC attacker, float knockBackModifier, Monster monster)
	{
		if (monster.Slipperiness == -1)
			return Vector2.Zero;
		if (knockBackModifier <= 0f)
			return new Vector2(monster.xVelocity, monster.yVelocity);
		Point center = monsterBox.Center;
		Point standing = attacker.StandingPixel;
		// SDV Character.applyVelocity 对 position.Y 使用减法（position.Y -= yVelocity），故 Y 分量为 standing.Y - center.Y。
		Vector2 trajectory = new Vector2(center.X - standing.X, standing.Y - center.Y);
		if (trajectory.LengthSquared() <= 0f)
		{
			trajectory = attacker.FacingDirection switch
			{
				3 => new Vector2(-1f, 0f),
				1 => new Vector2(1f, 0f),
				0 => new Vector2(0f, 1f),
				_ => new Vector2(0f, -1f)
			};
		}
		else
		{
			trajectory.Normalize();
		}
		trajectory.X *= (50 + Game1.random.Next(-20, 20)) * knockBackModifier;
		trajectory.Y *= (50 + Game1.random.Next(-20, 20)) * knockBackModifier;
		return trajectory;
	}

	public static bool IsStandTileValid(GameLocation loc, NPC self, Point tile, bool inDungeon, bool allowSelfTile)
	{
		if (allowSelfTile && tile == self.TilePoint)
			return true;
		if (inDungeon)
			return Seeker.IsSafeDungeonTile(loc, tile);
		if (tile.X < 0 || tile.Y < 0)
			return false;
		Vector2 v = new Vector2(tile.X, tile.Y);
		if (!loc.isTileOnMap(v) || !loc.isTilePassable(v) || loc.isWaterTile(tile.X, tile.Y))
			return false;
		if (loc.objects.TryGetValue(v, out SObject obj) && !obj.isPassable())
			return false;
		if (loc.terrainFeatures.TryGetValue(v, out TerrainFeature tf) && !tf.isPassable(null))
			return false;
		Rectangle tileBox = new Rectangle(tile.X * 64, tile.Y * 64, 64, 64);
		for (int i = 0; i < loc.largeTerrainFeatures.Count; i++)
		{
			if (loc.largeTerrainFeatures[i].getBoundingBox().Intersects(tileBox))
				return false;
		}
		for (int i = 0; i < loc.resourceClumps.Count; i++)
		{
			ResourceClump clump = loc.resourceClumps[i];
			if (clump.occupiesTile(tile.X, tile.Y) || clump.getBoundingBox().Intersects(tileBox))
				return false;
		}
		return true;
	}

	/// <summary>户外无遮挡落脚点校验：排除 Front/AlwaysFront/AlwaysFront2（含头顶 y-1 树冠/屋檐）、Buildings、禁刷/NPCBarrier/不可通行砖、不可通行地形、灌木与硬木桩。</summary>
	public static bool IsOutdoorTileClear(GameLocation loc, Point tile)
	{
		if (loc == null || tile.X < 0 || tile.Y < 0)
			return false;
		Vector2 v = new Vector2(tile.X, tile.Y);
		if (!loc.isTileOnMap(v) || !loc.hasTileAt(tile.X, tile.Y, "Back") || loc.getBuildingAt(v) != null)
			return false;

		Map? map = loc.Map;
		if (map != null)
		{
			for (int i = 0; i < map.Layers.Count; i++)
			{
				Layer layer = map.Layers[i];
				string id = layer.Id;
				if (id == "Front"
					|| id.StartsWith("Front", StringComparison.Ordinal)
					|| id.StartsWith("AlwaysFront", StringComparison.Ordinal))
				{
					if (HasLayerTile(layer, tile.X, tile.Y) || (tile.Y > 0 && HasLayerTile(layer, tile.X, tile.Y - 1)))
						return false;
				}
				else if (id == "Buildings" || id.StartsWith("Buildings", StringComparison.Ordinal))
				{
					if (HasLayerTile(layer, tile.X, tile.Y))
						return false;
				}
			}
		}

		if (!string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "NoSpawn", "Back"))
			|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "NPCBarrier", "Back"))
			|| string.Equals(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "Passable", "Back"), "F", StringComparison.OrdinalIgnoreCase)
			|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "NoSpawn", "Buildings"))
			|| !string.IsNullOrEmpty(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "NPCBarrier", "Buildings"))
			|| string.Equals(loc.doesTileHavePropertyNoNull(tile.X, tile.Y, "Passable", "Buildings"), "F", StringComparison.OrdinalIgnoreCase))
			return false;

		if (loc.terrainFeatures.TryGetValue(v, out TerrainFeature tf) && !tf.isPassable(null))
			return false;
		if (IsUnderStandingTreeCanopy(loc, tile.X, tile.Y + 1) || IsUnderStandingTreeCanopy(loc, tile.X, tile.Y + 2))
			return false;

		Rectangle tileBox = new Rectangle(tile.X * 64, tile.Y * 64, 64, 64);
		for (int i = 0; i < loc.largeTerrainFeatures.Count; i++)
		{
			if (loc.largeTerrainFeatures[i].getBoundingBox().Intersects(tileBox))
				return false;
		}
		for (int i = 0; i < loc.resourceClumps.Count; i++)
		{
			ResourceClump clump = loc.resourceClumps[i];
			if (clump.occupiesTile(tile.X, tile.Y) || clump.getBoundingBox().Intersects(tileBox))
				return false;
		}
		for (int i = 0; i < loc.warps.Count; i++)
		{
			Warp w = loc.warps[i];
			if (w.X == tile.X && w.Y == tile.Y)
				return false;
		}
		return true;
	}

	private static bool HasLayerTile(Layer layer, int x, int y) =>
		x >= 0 && y >= 0 && x < layer.LayerWidth && y < layer.LayerHeight && layer.Tiles[x, y] != null;

	private static bool IsUnderStandingTreeCanopy(GameLocation loc, int tx, int ty)
	{
		if (!loc.terrainFeatures.TryGetValue(new Vector2(tx, ty), out TerrainFeature tf))
			return false;
		return (tf is Tree tree && !tree.stump.Value && tree.growthStage.Value >= 5)
			|| (tf is FruitTree fruitTree && !fruitTree.stump.Value && fruitTree.growthStage.Value >= 4);
	}

	/// <summary>在矿洞（173/174 梯子砖）或火山地牢（Warp 出口门）中查找半径内最近梯口。</summary>
	public static bool TryFindLadder(GameLocation loc, Point center, int radius, out Point found)
	{
		found = default;
		int radiusSq = radius * radius;
		if (loc is MineShaft)
		{
			Layer? buildings = loc.Map?.GetLayer("Buildings");
			if (buildings == null)
				return false;
			int minX = Math.Max(0, center.X - radius), maxX = Math.Min(buildings.LayerWidth - 1, center.X + radius);
			int minY = Math.Max(0, center.Y - radius), maxY = Math.Min(buildings.LayerHeight - 1, center.Y + radius);
			int bestDistSq = int.MaxValue;
			bool any = false;
			for (int y = minY; y <= maxY; y++)
			{
				int dy = y - center.Y;
				for (int x = minX; x <= maxX; x++)
				{
					Tile? tile = buildings.Tiles[x, y];
					if (tile == null || tile.TileIndex is not (173 or 174)
						|| !string.Equals(tile.TileSheet?.Id, MineShaft.MineTileSheetId, StringComparison.OrdinalIgnoreCase))
						continue;
					int dx = x - center.X;
					int distSq = dx * dx + dy * dy;
					if (distSq <= radiusSq && distSq < bestDistSq)
					{
						bestDistSq = distSq;
						found = new Point(x, y);
						any = true;
					}
				}
			}
			return any;
		}
		if (loc is VolcanoDungeon)
		{
			int maxW = loc.Map?.Layers.Count > 0 ? Math.Max(1, loc.Map.Layers[0].LayerWidth) : int.MaxValue;
			int maxH = loc.Map?.Layers.Count > 0 ? Math.Max(1, loc.Map.Layers[0].LayerHeight) : int.MaxValue;
			int bestDistSq = int.MaxValue;
			bool any = false;
			for (int i = 0; i < loc.warps.Count; i++)
			{
				Warp w = loc.warps[i];
				int wx = Math.Clamp(w.X, 0, maxW - 1), wy = Math.Clamp(w.Y, 0, maxH - 1);
				int dx = wx - center.X, dy = wy - center.Y;
				int distSq = dx * dx + dy * dy;
				if (distSq <= radiusSq && distSq < bestDistSq)
				{
					bestDistSq = distSq;
					found = new Point(wx, wy);
					any = true;
				}
			}
			return any;
		}
		return false;
	}

	/// <summary>按 SDV 1.6.15 GameLocation.onMonsterKilled 精确顺序处理同伴击杀任务、统计、掉落、经验与移除。</summary>
	public static void HandleLeaderMonsterKilled(GameLocation loc, Farmer leader, Monster monster, Rectangle monsterBox)
	{
		bool isHutchSlime = false, isSecondGenSlime = false;
		if (monster is GreenSlime greenSlime)
		{
			isHutchSlime = loc is SlimeHutch;
			isSecondGenSlime = !greenSlime.firstGeneration.Value;
		}
		leader.NotifyQuests((Quest quest) => quest.OnMonsterSlain(loc, monster, killedByBomb: false, isHutchSlime));
		if (!isHutchSlime && Game1.player?.team?.specialOrders != null)
		{
			foreach (SpecialOrder specialOrder in Game1.player.team.specialOrders)
				specialOrder.onMonsterSlain?.Invoke(Game1.player, monster);
		}
		leader.leftRing.Value?.onMonsterSlay(monster, loc, leader);
		leader.rightRing.Value?.onMonsterSlay(monster, loc, leader);
		if (!isHutchSlime && !isSecondGenSlime)
		{
			if (leader.IsLocalPlayer)
				Game1.stats.monsterKilled(monster.Name);
			else if (Game1.IsMasterGame)
				leader.queueMessage(25, Game1.player, monster.Name);
		}
		if (monster.isHardModeMonster.Value)
			Game1.stats.Increment("hardModeMonstersKilled");
		Game1.stats.MonstersKilled++;
		loc.monsterDrop(monster, monsterBox.Center.X, monsterBox.Center.Y, leader);
		if (!isHutchSlime)
			leader.gainExperience(4, loc.isFarm.Value ? Math.Max(1, monster.ExperienceGained / 3) : monster.ExperienceGained);
		if (monster.ShouldMonsterBeRemoved())
			loc.characters.Remove(monster);
		loc.removeTemporarySpritesWithID((int)(monster.position.X * 777f + monster.position.Y * 77777f));
	}

	public static void ReadLeaderWeapon(Farmer leader, out int bestMin, out int bestMax)
	{
		bestMin = 0;
		bestMax = 0;
		ConsiderWeapon(leader.CurrentTool as MeleeWeapon, ref bestMin, ref bestMax);
		for (int i = 0; i < leader.Items.Count; i++)
		{
			if (leader.Items[i] is MeleeWeapon mw)
				ConsiderWeapon(mw, ref bestMin, ref bestMax);
		}
	}

	private static void ConsiderWeapon(MeleeWeapon? mw, ref int bestMin, ref int bestMax)
	{
		if (mw == null || mw.isScythe())
			return;
		int min = mw.minDamage.Value, max = mw.maxDamage.Value;
		if (max > bestMax || (max == bestMax && min > bestMin))
		{
			bestMin = min;
			bestMax = max;
		}
	}

	public static int ReadLeaderPickaxeLevel(Farmer leader)
	{
		int best = 0;
		if (leader.CurrentTool is Pickaxe cur && cur.UpgradeLevel > best)
			best = cur.UpgradeLevel;
		for (int i = 0; i < leader.Items.Count; i++)
		{
			if (leader.Items[i] is Pickaxe p && p.UpgradeLevel > best)
				best = p.UpgradeLevel;
		}
		return best;
	}

	/// <summary>独立冒险家自主攻击怪物：不触发任何农夫经验、戒指、任务或击杀统计。</summary>
	public static bool ExecuteStandaloneAttack(GameLocation loc, NPC attacker, Monster monster, int combatLevel, out bool killed)
	{
		killed = false;
		if (loc == null || attacker == null || monster == null || !IsAttackableMonster(loc, monster)
			|| !HasNpcDamageLOS(loc, attacker, monster))
			return false;

		monster.currentLocation ??= loc;
		int lv = Math.Clamp(combatLevel, 1, 10);
		var stats = MineTacticRules.CombatStats(lv, 10 + lv * 4, 18 + lv * 7, false, false, false, false, TacticOrder.None);

		int healthBefore = monster.Health;
		Rectangle boundingBox = monster.GetBoundingBox();
		bool isCrit = Game1.random.NextDouble() < stats.CritChance;
		if (isCrit && loc == Game1.currentLocation)
			loc.playSound("crit");

		int rolled = Game1.random.Next(stats.Min, stats.Max + 1);
		int rawDamage = MineTacticRules.ResolveHitDamage(rolled, isCrit, stats.CritMult, attackBuff: 0);
		Vector2 trajectory = ComputeAwayFromNpcTrajectory(boundingBox, attacker, stats.Knockback, monster);

		AdventureEffects.Slash(loc, attacker, boundingBox.Center.ToVector2(), leader: null);
		int dealt;
		try
		{
			dealt = monster.takeDamage(rawDamage, (int)trajectory.X, (int)trajectory.Y, isBomb: false, addedPrecision: 0.0, who: null);
		}
		catch (NullReferenceException)
		{
			dealt = monster.takeDamage(rawDamage, (int)trajectory.X, (int)trajectory.Y, isBomb: false, addedPrecision: 0.0, hitSound: "hitEnemy");
		}
		if (monster.stunTime.Value < 50)
			monster.stunTime.Value = 0;
		if (dealt == -1)
		{
			string miss = Game1.content.LoadString("Strings\\StringsFromCSFiles:Attack_Miss");
			loc.debris.Add(new Debris(miss, 1, new Vector2(boundingBox.Center.X, boundingBox.Center.Y), Color.LightGray, 1f, 0f));
		}
		else
		{
			loc.removeDamageDebris(monster);
			loc.debris.Add(new Debris(dealt, new Vector2(boundingBox.Center.X + 16, boundingBox.Center.Y),
				isCrit ? Color.Yellow : new Color(255, 130, 0), isCrit ? (1f + dealt / 300f) : 1f, monster));
		}
		monster.setInvincibleCountdown(225);

		if (monster.Health <= 0)
		{
			HandleStandaloneMonsterKilled(loc, attacker, monster, boundingBox);
		}
		else if (dealt > 0)
		{
			monster.shedChunks(Game1.random.Next(1, 3));
			if (isCrit)
				AdventureEffects.Sparks(loc, boundingBox.Center.ToVector2(), Color.Yellow, 4);
		}

		killed = healthBefore > 0 && (monster.Health <= 0 || !loc.characters.Contains(monster));
		return true;
	}

	private static void HandleStandaloneMonsterKilled(GameLocation loc, NPC attacker, Monster monster, Rectangle box)
	{
		Vector2 targetPos = Utility.PointToVector2(attacker.StandingPixel);
		IList<string>? drops = monster.objectsToDrop;
		if (drops != null)
		{
			for (int i = 0; i < drops.Count; i++)
			{
				string drop = drops[i];
				if (string.IsNullOrWhiteSpace(drop))
					continue;
				Debris debris = drop.StartsWith('-') && int.TryParse(drop, out int resId)
					? new Debris(Math.Abs(resId), Game1.random.Next(1, 4), new Vector2(box.Center.X, box.Center.Y), targetPos)
					: new Debris(drop, new Vector2(box.Center.X, box.Center.Y), targetPos);
				loc.debris.Add(monster.ModifyMonsterLoot(debris));
			}
		}
		List<Item>? extras = monster.getExtraDropItems();
		if (extras != null)
		{
			for (int i = 0; i < extras.Count; i++)
			{
				if (extras[i] != null)
					loc.debris.Add(monster.ModifyMonsterLoot(new Debris(extras[i], new Vector2(box.Center.X, box.Center.Y), targetPos)));
			}
		}
		// 感染层击杀最后一只怪时仍正常刷出下层梯子，避免卡层软锁。
		if (loc is MineShaft shaft && shaft.mustKillAllMonstersToAdvance() && shaft.EnemyCount <= 1)
			shaft.createLadderAt(new Vector2((int)shaft.tileBeneathLadder.X, (int)shaft.tileBeneathLadder.Y), "newArtifact");
		if (monster.ShouldMonsterBeRemoved())
			loc.characters.Remove(monster);
		loc.removeTemporarySpritesWithID((int)(monster.position.X * 777f + monster.position.Y * 77777f));
	}

	/// <summary>独立冒险家自主敲矿：不调用玩家经验与玩家职业加成，安全执行 OnStoneDestroyed(null) -> performRemoveAction -> Remove。</summary>
	public static bool ExecuteStandaloneMineHit(GameLocation loc, NPC miner, Point tile, int pickaxeLevel, out bool broke)
	{
		broke = false;
		if (loc == null || miner == null)
			return false;
		Vector2 tileVec = new Vector2(tile.X, tile.Y);
		if (!loc.objects.TryGetValue(tileVec, out SObject obj) || !obj.IsBreakableStone())
			return false;
		if (MineTacticRules.RequiredPickaxeLevel(obj.ItemId) > pickaxeLevel)
			return false;

		string stoneId = obj.ItemId;
		bool isOre = MineTacticRules.IsMineOreOrGem(stoneId);
		bool isIridium = string.Equals(stoneId, "765", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(stoneId, "46", StringComparison.OrdinalIgnoreCase);

		obj.minutesUntilReady.Value -= Math.Max(1, pickaxeLevel + 1);
		if (obj.minutesUntilReady.Value <= 0 && loc.objects.ContainsKey(tileVec))
		{
			loc.OnStoneDestroyed(stoneId, tile.X, tile.Y, null);
			obj.performRemoveAction();
			loc.Objects.Remove(tileVec);
			broke = true;
		}
		else if (!loc.objects.ContainsKey(tileVec))
		{
			broke = true;
		}
		else if (loc == Game1.currentLocation)
		{
			loc.playSound("hammer", tileVec);
		}

		AdventureEffects.MineSwing(loc, miner, tile, broke, isOre, isIridium, pickaxeLevel);
		return true;
	}

	private static readonly Point[] StandaloneAdjOffsets =
	{
		new(0, 1), new(1, 0), new(-1, 0), new(0, -1),
		new(1, 1), new(-1, 1), new(1, -1), new(-1, -1)
	};

	/// <summary>零堆分配扫描半径内最近可攻击怪物。</summary>
	public static Monster? PickNearestMonster(GameLocation loc, NPC clone, float radius, List<Monster> scratch)
	{
		scratch.Clear();
		for (int i = 0; i < loc.characters.Count; i++)
		{
			if (loc.characters[i] is Monster m && IsAttackableMonster(loc, m))
				scratch.Add(m);
		}
		Monster? best = null;
		float bestSq = radius * radius;
		Vector2 pos = clone.Tile;
		for (int i = 0; i < scratch.Count; i++)
		{
			float d = Vector2.DistanceSquared(pos, scratch[i].Tile);
			if (d <= bestSq) { bestSq = d; best = scratch[i]; }
		}
		return best;
	}

	public static bool IsValidStandaloneStone(GameLocation loc, Point tile, int pickaxeLevel) =>
		loc.objects.TryGetValue(new Vector2(tile.X, tile.Y), out SObject obj)
		&& obj.IsBreakableStone() && MineTacticRules.RequiredPickaxeLevel(obj.ItemId) <= pickaxeLevel;

	public static bool TryPickNearestStone(GameLocation loc, NPC clone, float radius, int pickaxeLevel, out Point chosen)
	{
		chosen = default;
		float radiusSq = radius * radius, bestScore = float.MaxValue;
		Vector2 me = clone.Tile;
		bool found = false;
		foreach (KeyValuePair<Vector2, SObject> kv in loc.objects.Pairs)
		{
			float distSq = Vector2.DistanceSquared(kv.Key, me);
			if (distSq > radiusSq || !kv.Value.IsBreakableStone() || MineTacticRules.RequiredPickaxeLevel(kv.Value.ItemId) > pickaxeLevel)
				continue;
			float score = (MineTacticRules.IsMineOreOrGem(kv.Value.ItemId) ? 0f : 80f) + distSq;
			if (score < bestScore) { bestScore = score; chosen = new Point((int)kv.Key.X, (int)kv.Key.Y); found = true; }
		}
		return found;
	}

	public static Point? PickAdjacentStand(GameLocation loc, NPC clone, Point center, bool inDungeon, Monster? monsterForLos)
	{
		Point me = clone.TilePoint;
		Point? best = null;
		float bestScore = float.MaxValue;
		for (int i = 0; i < StandaloneAdjOffsets.Length; i++)
		{
			Point cand = new Point(center.X + StandaloneAdjOffsets[i].X, center.Y + StandaloneAdjOffsets[i].Y);
			if (!IsStandTileValid(loc, clone, cand, inDungeon, allowSelfTile: true))
				continue;
			if (monsterForLos != null && !HasNpcDamageLOSFrom(loc, cand, monsterForLos))
				continue;
			float dx = cand.X - me.X, dy = cand.Y - me.Y, score = dx * dx + dy * dy;
			if (score < bestScore) { bestScore = score; best = cand; }
		}
		return best;
	}
}
