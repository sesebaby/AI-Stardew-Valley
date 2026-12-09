using System;
using System.Collections.Generic;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Characters;
using StardewValley.Locations;
using StardewValley.Monsters;

namespace AISV.Game.Companions;

/// <summary>
/// 独立冒险家（矿洞 / 头骨山洞 / 火山地牢 / 秘密森林 / 煤矿森林）野外偶遇服务：
/// 仅房主生成低优先级替身（<see cref="NpcBusyPriority.Encounter"/>），每 4 tick 零堆分配自主打怪、敲矿与冒泡；
/// 点击替身打开 3 选 1 互动（聊两句 / 先验上限再转正加入 CrewService / 分享探险战利品），联机客机仅开放聊天；
/// 切图、存盘前（OnSaving）、换天、回标题均 100% 清场归还真人，读档全图 Sweep 兜底零残留。
/// </summary>
public sealed class AdventurerEncounterService
{
	public const string EncounterReason = "adventurer_encounter";

	private const string RealNpcKey = "AIStardewValley.Core/Real";
	private const string StandInPrefix = "AISV_" + EncounterReason + "_";
	private const float CombatScanRadius = 7.5f, MineScanRadius = 6.0f, GliderAttackRange = 2.2f, GroundAttackRange = 1.85f;
	private const int AttackCooldownTicks = 48, MineCooldownTicks = 36, WalkStallTicks = 48, MaxWalkFails = 3, AmbientBanterIntervalTicks = 540, IdleWanderIntervalTicks = 240;

	private static readonly Point[] WanderOffsets =
	{
		new(0, 2), new(2, 0), new(-2, 0), new(0, -2),
		new(2, 2), new(-2, 2), new(2, -2), new(-2, -2)
	};

	private static readonly Point[] SpawnRingOffsets =
	{
		new(3, 0), new(-3, 0), new(0, 3), new(0, -3),
		new(2, 2), new(-2, 2), new(2, -2), new(-2, -2),
		new(4, 0), new(-4, 0), new(0, 4), new(0, -4),
		new(2, 0), new(-2, 0), new(0, 2), new(0, -2)
	};

	private sealed class ActiveEncounter
	{
		public NPC Real = null!;
		public NPC Clone = null!;
		public GameLocation Location = null!;
		public EncounterLocationKind Kind;
		public int MineLevel, CombatLevel, PickaxeLevel, Seed;
		public List<EncounterLootOffer> Loot = new(3);
		public bool LootClaimed;
		public int Kills, Mined;
		public Monster? CombatTarget;
		public Point MineTarget = new(-1, -1);
		public Point MoveGoal = new(-1, -1);
		public Seeker.Step? Step;
		public Vector2 LastWalkPos;
		public int LastWalkProgressTick, WalkFails, NextAttackTick, NextMineTick, NextBanterTick, NextWanderTick;
	}

	private readonly Func<ModConfig> _config;
	private readonly NpcDirectory _npcs;
	private readonly CrewService _crew;
	private readonly ILog _log;
	private readonly Dictionary<string, ActiveEncounter> _active = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _encounteredToday = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<Monster> _monstersBuf = new(16);
	private readonly HashSet<Point> _takenBuf = new(16);
	private readonly List<ActiveEncounter> _tickBuf = new(4);
	private readonly List<string> _despawnKeysBuf = new(4);
	private readonly List<NPC> _candidateBuf = new(16);
	private int _ticks;

	public AdventurerEncounterService(Func<ModConfig> config, NpcDirectory npcs, CrewService crew, ILog log)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_npcs = npcs ?? throw new ArgumentNullException(nameof(npcs));
		_crew = crew ?? throw new ArgumentNullException(nameof(crew));
		_log = log ?? NullLog.Instance;
		Display = npcs.Names.Display;
	}

	public Func<string, string> Display { get; set; }

	public bool HasActiveEncounter => _active.Count > 0;

	private static int Today => Game1.Date?.TotalDays ?? 0;

	// ---------------- 生命周期与清场 ----------------

	public void OnSaveLoaded() { CleanupAll(); _encounteredToday.Clear(); Sweep(); }
	public void OnDayStarted() { CleanupAll(); _encounteredToday.Clear(); }
	public void OnSaving() => CleanupAll();
	public void OnDayEnding() => CleanupAll();
	public void OnReturnedToTitle() { CleanupAll(); _encounteredToday.Clear(); }

	public void OnWarped(GameLocation? oldLoc, GameLocation? newLoc)
	{
		if (_active.Count > 0)
		{
			_despawnKeysBuf.Clear();
			foreach (KeyValuePair<string, ActiveEncounter> kv in _active)
				if (kv.Value.Location != newLoc)
					_despawnKeysBuf.Add(kv.Key);
			for (int i = 0; i < _despawnKeysBuf.Count; i++)
				Despawn(_despawnKeysBuf[i]);
		}

		if (!Context.IsWorldReady || !Context.IsMainPlayer || !_config().CustomNpcAdventurerOn
			|| newLoc == null || Game1.eventUp || newLoc.currentEvent != null || _active.Count > 0)
			return;

		int mineLevel = newLoc is MineShaft ms ? ms.mineLevel : 0;
		EncounterLocationKind kind = AdventurerEncounterRules.ClassifyLocation(newLoc.NameOrUniqueName, mineLevel);
		if (kind == EncounterLocationKind.None)
			return;

		CollectEligibleAdventurers(requireAdventurerRole: true, includeEncounteredToday: false);
		if (_candidateBuf.Count == 0)
			return;
		_candidateBuf.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

		int daySeed = BuildLocationSeed(Today, mineLevel, newLoc.NameOrUniqueName);
		for (int i = 0; i < _candidateBuf.Count; i++)
		{
			NPC candidate = _candidateBuf[i];
			if (AdventurerEncounterRules.ShouldTriggerEncounter(kind, daySeed, candidate.Name, _encounteredToday.Contains(candidate.Name), _active.Count > 0)
				&& TrySpawnEncounter(candidate, newLoc, kind, mineLevel))
				break;
		}
	}

	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || _active.Count == 0)
			return;
		if (!_config().CustomNpcAdventurerOn) { CleanupAll(); return; }
		if (!Game1.shouldTimePass() || Game1.eventUp || Game1.activeClickableMenu != null
			|| Game1.currentLocation == null || Game1.currentLocation.currentEvent != null)
		{
			HaltAllClones();
			return;
		}
		if (++_ticks % 4 != 0)
			return;

		_tickBuf.Clear();
		foreach (ActiveEncounter enc in _active.Values)
			_tickBuf.Add(enc);

		int nowTick = Game1.ticks;
		for (int i = 0; i < _tickBuf.Count; i++)
		{
			ActiveEncounter enc = _tickBuf[i];
			if (!_active.ContainsKey(enc.Real.Name))
				continue;
			if (enc.Location != Game1.currentLocation || !enc.Location.characters.Contains(enc.Clone) || enc.Clone.IsInvisible)
			{
				Despawn(enc.Real.Name);
				continue;
			}
			try
			{
				enc.Clone.farmerPassesThrough = true;
				TickEncounter(enc, nowTick);
			}
			catch (Exception ex)
			{
				_log.Warn($"独立冒险家 {enc.Real.Name} 行为出错，已安全退场：{ex.Message}");
				Despawn(enc.Real.Name);
			}
		}
	}

	public void CleanupAll()
	{
		if (_active.Count > 0)
		{
			_despawnKeysBuf.Clear();
			foreach (string key in _active.Keys)
				_despawnKeysBuf.Add(key);
			for (int i = 0; i < _despawnKeysBuf.Count; i++)
				Despawn(_despawnKeysBuf[i]);
			_active.Clear();
		}
		NpcBusy.ReleaseAll(EncounterReason);
	}

	public void Sweep()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
			return;
		int removed = 0;
		Utility.ForEachLocation(loc =>
		{
			for (int i = loc.characters.Count - 1; i >= 0; i--)
			{
				NPC npc = loc.characters[i];
				if (!IsEncounterStandIn(npc))
					continue;
				string? realName = ResolveRealName(npc);
				if (!string.IsNullOrWhiteSpace(realName) && Game1.getCharacterFromName(realName) is NPC real)
				{
					real.IsInvisible = false;
					NpcBusy.Release(real.Name, EncounterReason);
				}
				npc.IsInvisible = true;
				loc.characters.RemoveAt(i);
				npc.currentLocation = null;
				removed++;
			}
			return true;
		}, includeInteriors: true, includeGenerated: true);
		NpcBusy.ReleaseAll(EncounterReason);
		if (removed > 0)
			_log.Info($"读档清扫了 {removed} 个残留的独立冒险家替身。");
	}

	// ---------------- 点击替身 3 选 1 互动 ----------------

	public bool TryHandleStandInClick(
		NPC npc,
		Farmer who,
		Action<NPC, string> openAiChat,
		Action<string, List<(string Label, string Icon, Action Choose)>> openChoiceMenu)
	{
		if (!IsEncounterStandIn(npc) || who == null)
			return false;
		string? realName = ResolveRealName(npc);
		if (string.IsNullOrWhiteSpace(realName))
			return false;
		_active.TryGetValue(realName, out ActiveEncounter? enc);
		NPC? realNpc = enc?.Real ?? Game1.getCharacterFromName(realName);
		if (realNpc == null)
			return false;

		if (enc != null)
			StopStep(enc);
		npc.controller = null;
		npc.Halt();
		npc.faceGeneralDirection(who.getStandingPosition(), 0, false, false);

		string contextHint = BuildEncounterChatHint(npc.currentLocation, enc);
		List<(string Label, string Icon, Action Choose)> choices = new(3)
		{
			(Tr.Get("adventurer.choice.talk", "聊两句"), "Talk", () => openAiChat?.Invoke(realNpc, contextHint))
		};
		if (Context.IsMainPlayer && enc != null)
		{
			choices.Add((Tr.Get("adventurer.choice.invite", "邀请同行"), "Sword", () => HandleInviteToCrew(enc, who)));
			choices.Add((Tr.Get("adventurer.choice.loot", "看看战利品"), "Backpack", () => HandleOpenLootBag(enc, who)));
		}

		openChoiceMenu?.Invoke(Display(realNpc.Name), choices);
		return true;
	}

	private void HandleInviteToCrew(ActiveEncounter enc, Farmer who)
	{
		if (!_active.ContainsKey(enc.Real.Name))
			return;
		if (!_crew.CanJoinDirect(enc.Real, who, out string why))
		{
			Game1.addHUDMessage(new HUDMessage(why, HUDMessage.error_type));
			return;
		}

		NPC real = enc.Real;
		GameLocation loc = enc.Location;
		Point spot = enc.Clone.TilePoint;
		GameLocation? prevLoc = real.currentLocation;
		Point prevTile = real.TilePoint;

		Despawn(real.Name);
		Seeker.Put(real, loc, spot, playDoorSound: false);

		if (_crew.JoinDirect(real, "fight", who, out string joinWhy))
		{
			Game1.addHUDMessage(new HUDMessage(Tr.Get("crew.joined", "{{name}}跟着你了。", ("name", Display(real.Name))), HUDMessage.newQuest_type));
			NpcSpeech.Say(real, Tr.Get("adventurer.joinedLine", "好，咱们搭伙一起往前探！"), 3200);
			return;
		}
		if (prevLoc != null && prevLoc != loc)
			Seeker.Put(real, prevLoc, prevTile, playDoorSound: false);
		Game1.addHUDMessage(new HUDMessage(joinWhy, HUDMessage.error_type));
	}

	private void HandleOpenLootBag(ActiveEncounter enc, Farmer who)
	{
		if (!_active.ContainsKey(enc.Real.Name))
			return;
		if (enc.LootClaimed)
		{
			NpcSpeech.Say(enc.Clone, Tr.Get("adventurer.loot.alreadyClaimed", "刚才那份已经分给你啦，剩下的我得自己留着应急。"), 3200);
			return;
		}
		if (enc.Loot.Count == 0)
		{
			NpcSpeech.Say(enc.Clone, Tr.Get("adventurer.loot.empty", "这趟刚进来，包里还没摸到什么好东西呢。"), 3000);
			return;
		}

		Response[] responses = new Response[enc.Loot.Count + 1];
		for (int i = 0; i < enc.Loot.Count; i++)
		{
			EncounterLootOffer offer = enc.Loot[i];
			string itemName = ItemRegistry.Create(offer.QualifiedItemId, offer.Stack, allowNull: true)?.DisplayName ?? offer.QualifiedItemId;
			string label = offer.Free
				? Tr.Get("adventurer.loot.freeTag", "{{item}} ×{{qty}}（免费分享）", ("item", itemName), ("qty", offer.Stack))
				: Tr.Get("adventurer.loot.paidTag", "{{item}} ×{{qty}}（{{price}}g 半价）", ("item", itemName), ("qty", offer.Stack), ("price", offer.Price));
			responses[i] = new Response(i.ToString(), label);
		}
		responses[enc.Loot.Count] = new Response("cancel", Tr.Get("adventurer.loot.cancel", "先不用了"));

		string prompt = enc.Loot[0].Free
			? Tr.Get("adventurer.loot.askFree", "{{name}}打开探险背包：「熟人一场，挑一样拿着防身吧！」", ("name", Display(enc.Real.Name)))
			: Tr.Get("adventurer.loot.askPaid", "{{name}}打开探险背包：「刚搜罗到的货，看上哪样半价匀给你。」", ("name", Display(enc.Real.Name)));

		enc.Location.createQuestionDialogue(prompt, responses, (farmer, answer) =>
		{
			if (!Context.IsWorldReady || !_active.ContainsKey(enc.Real.Name) || enc.LootClaimed
				|| !int.TryParse(answer, out int idx) || idx < 0 || idx >= enc.Loot.Count)
				return;

			EncounterLootOffer picked = enc.Loot[idx];
			Item? item = ItemRegistry.Create(picked.QualifiedItemId, picked.Stack, allowNull: true);
			if (item == null)
				return;
			if (!farmer.couldInventoryAcceptThisItem(item))
			{
				Game1.addHUDMessage(new HUDMessage(Tr.Get("adventurer.loot.bagFull", "背包满了，先腾出一个空位吧。"), HUDMessage.error_type));
				return;
			}
			if (!picked.Free)
			{
				if (farmer.Money < picked.Price)
				{
					Game1.addHUDMessage(new HUDMessage(Tr.Get("adventurer.loot.noGold", "钱不够：需要 {{price}}g。", ("price", picked.Price)), HUDMessage.error_type));
					return;
				}
				farmer.Money -= picked.Price;
			}
			farmer.addItemToInventoryBool(item);
			farmer.changeFriendship(20, enc.Real);
			enc.LootClaimed = true;
			Game1.playSound(picked.Free ? "getNewSpecialItem" : "coin");
			NpcSpeech.Say(enc.Clone, picked.Free
				? Tr.Get("adventurer.loot.claimedFree", "拿好啦，祝你这趟满载而归！")
				: Tr.Get("adventurer.loot.claimedPaid", "爽快！待会儿探险路上互相照应。"), 3200);
		});
	}

	// ---------------- 调试 / QA 辅助 ----------------

	public string ForceSpawnInCurrentLocation(string? npcId = null)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || Game1.currentLocation == null)
			return "需在房主存档中调用。";

		GameLocation loc = Game1.currentLocation;
		int mineLevel = loc is MineShaft ms ? ms.mineLevel : 0;
		EncounterLocationKind kind = AdventurerEncounterRules.ClassifyLocation(loc.NameOrUniqueName, mineLevel);
		bool fallbackKind = kind == EncounterLocationKind.None;
		if (fallbackKind)
			kind = EncounterLocationKind.Forest;

		NPC? picked = !string.IsNullOrWhiteSpace(npcId) && Game1.getCharacterFromName(npcId.Trim()) is NPC direct
			&& IsAdultEnabledCustomCandidate(direct, requireAdventurerRole: false) ? direct : null;

		if (picked == null)
		{
			CollectEligibleAdventurers(requireAdventurerRole: true, includeEncounteredToday: true);
			if (_candidateBuf.Count == 0)
				CollectEligibleAdventurers(requireAdventurerRole: false, includeEncounteredToday: true);
			if (_candidateBuf.Count > 0)
				picked = _candidateBuf[0];
		}
		if (picked == null && _active.Count > 0)
		{
			foreach (ActiveEncounter existing in _active.Values)
			{
				if (IsAdultEnabledCustomCandidate(existing.Real, requireAdventurerRole: false))
				{
					picked = existing.Real;
					break;
				}
			}
		}
		if (picked == null)
			return "当前存档里没有可用的成年自创冒险家（请先在捏人工作台创建并导出）。";

		bool alreadyHere = _active.TryGetValue(picked.Name, out ActiveEncounter? cur) && cur.Location == loc;
		CleanupAll();
		return TrySpawnEncounter(picked, loc, kind, mineLevel, suppressToast: alreadyHere)
			? $"已在 {loc.NameOrUniqueName} 刷出冒险家 {Display(picked.Name)}（{picked.Name}，场景={kind}{(fallbackKind ? "，调试回退" : "")}）。"
			: $"刷出 {picked.Name} 失败（可能被更高优先级租约占用或附近无落脚点）。";
	}

	public string GetStatusSummary()
	{
		List<string> items = new(_active.Count);
		foreach (ActiveEncounter enc in _active.Values)
			items.Add($"{Display(enc.Real.Name)}@{enc.Location.NameOrUniqueName}({enc.Clone.TilePoint.X},{enc.Clone.TilePoint.Y},击杀={enc.Kills},挖矿={enc.Mined},战利品={(enc.LootClaimed ? "已领" : enc.Loot.Count + "件")})");
		return $"独立冒险家偶遇：{(_config().CustomNpcAdventurerOn ? "开" : "关")}；当前活跃 {_active.Count} 位（{(items.Count == 0 ? "无" : string.Join("、", items))}）；今日已偶遇 {_encounteredToday.Count} 位。";
	}

	// ---------------- 生成与退场 ----------------

	private bool TrySpawnEncounter(NPC real, GameLocation loc, EncounterLocationKind kind, int mineLevel, bool suppressToast = false)
	{
		if (_active.ContainsKey(real.Name)
			|| !NpcBusy.TryHold(real.Name, EncounterReason, NpcBusyPriority.Encounter, () => Despawn(real.Name)))
			return false;

		Point? spawnTile = FindSpawnTile(loc, real);
		if (spawnTile is not Point tile)
		{
			NpcBusy.Release(real.Name, EncounterReason);
			return false;
		}

		string texName = real.Sprite?.textureName.Value ?? ("Characters\\" + real.Name);
		int sw = real.Sprite?.SpriteWidth > 0 ? real.Sprite.SpriteWidth : 16;
		int sh = real.Sprite?.SpriteHeight > 0 ? real.Sprite.SpriteHeight : 32;
		NPC clone = new NPC(new AnimatedSprite(texName, 0, sw, sh), tile.ToVector2() * 64f, loc.NameOrUniqueName, 2,
			StandInPrefix + real.Name, real.Portrait ?? NpcBusy.BlankPortrait, eventActor: true)
		{
			displayName = Display(real.Name),
			AllowDynamicAppearance = false,
			farmerPassesThrough = true
		};
		clone.modData[NpcBusy.StandInKey] = EncounterReason;
		clone.modData[RealNpcKey] = real.Name;
		loc.characters.Add(clone);
		clone.currentLocation = loc;
		real.IsInvisible = true;

		int hearts = Game1.player?.getFriendshipHeartLevelForNPC(real.Name) ?? 0;
		int lootSeed = BuildLocationSeed(Today, mineLevel, real.Name + "|" + loc.NameOrUniqueName);
		IReadOnlyList<EncounterLootOffer> offers = AdventurerEncounterRules.BuildEncounterLoot(kind, mineLevel, hearts, lootSeed);

		ActiveEncounter enc = new ActiveEncounter
		{
			Real = real, Clone = clone, Location = loc, Kind = kind, MineLevel = mineLevel, Seed = lootSeed,
			CombatLevel = kind == EncounterLocationKind.VolcanoDungeon ? 9 : kind == EncounterLocationKind.SkullCavern ? 8 : kind == EncounterLocationKind.MineShaft ? Math.Clamp(2 + mineLevel / 20, 2, 7) : 4,
			PickaxeLevel = kind is EncounterLocationKind.VolcanoDungeon or EncounterLocationKind.SkullCavern ? 3 : kind == EncounterLocationKind.MineShaft ? (mineLevel >= 80 ? 2 : mineLevel >= 40 ? 1 : 0) : 1,
			NextBanterTick = Game1.ticks + AmbientBanterIntervalTicks,
			NextWanderTick = Game1.ticks + IdleWanderIntervalTicks
		};
		for (int i = 0; i < offers.Count; i++)
			enc.Loot.Add(offers[i]);

		_active[real.Name] = enc;
		_encounteredToday.Add(real.Name);

		if (!suppressToast)
		{
			string toast = kind is EncounterLocationKind.MineShaft or EncounterLocationKind.SkullCavern or EncounterLocationKind.VolcanoDungeon
				? Tr.Get("adventurer.encounter.toast", "{{name}} 也在这一层探险", ("name", Display(real.Name)))
				: Tr.Get("adventurer.encounter.toastWild", "{{name}} 也在{{place}}探险", ("name", Display(real.Name)), ("place", AdventurerEncounterRules.LocationLabel(kind)));
			Hints.Hud(toast, 4500);
		}
		clone.doEmote(16);
		NpcSpeech.Say(clone, AdventurerEncounterRules.PickAmbientLine(kind, inCombat: false, lootSeed), 3600);
		_log.Debug($"独立冒险家 {real.Name} 在 {loc.NameOrUniqueName}({tile.X},{tile.Y}) 现身。");
		return true;
	}

	private void Despawn(string realName)
	{
		if (string.IsNullOrWhiteSpace(realName))
			return;
		if (_active.TryGetValue(realName, out ActiveEncounter? enc))
		{
			_active.Remove(realName);
			StopStep(enc);
			enc.Clone.IsInvisible = true;
			enc.Location.characters.Remove(enc.Clone);
			enc.Clone.currentLocation = null;
			enc.Real.IsInvisible = false;
		}
		else if (Game1.getCharacterFromName(realName) is NPC fallbackReal)
		{
			fallbackReal.IsInvisible = false;
		}
		NpcBusy.Release(realName, EncounterReason);
	}

	private Point? FindSpawnTile(GameLocation loc, NPC real)
	{
		Point center = Game1.player?.TilePoint ?? new Point(10, 10);
		_takenBuf.Clear();
		_takenBuf.Add(center);
		for (int i = 0; i < loc.characters.Count; i++)
			if (loc.characters[i] is NPC c && !c.IsInvisible)
				_takenBuf.Add(c.TilePoint);

		bool inDungeon = loc is MineShaft or VolcanoDungeon;
		if (inDungeon)
		{
			for (int i = 0; i < SpawnRingOffsets.Length; i++)
			{
				Point cand = new Point(center.X + SpawnRingOffsets[i].X, center.Y + SpawnRingOffsets[i].Y);
				if (Seeker.IsSafeDungeonTile(loc, cand, _takenBuf))
					return cand;
			}
			return Seeker.SafeDungeonLanding(loc, center, _takenBuf);
		}

		if (loc.IsOutdoors || loc is Woods or Forest)
		{
			Point? nearClear = FindClearOutdoorSpawnTile(loc, real, center, minRadius: 2, maxRadius: 6);
			if (nearClear.HasValue)
				return nearClear;
			Point? wideClear = FindClearOutdoorSpawnTile(loc, real, center, minRadius: 7, maxRadius: 10);
			if (wideClear.HasValue)
				return wideClear;
			return Seeker.OpenNear(loc, center, real, avoid: center, taken: _takenBuf);
		}

		for (int i = 0; i < SpawnRingOffsets.Length; i++)
		{
			Point cand = new Point(center.X + SpawnRingOffsets[i].X, center.Y + SpawnRingOffsets[i].Y);
			if (!_takenBuf.Contains(cand) && MineCombatOps.IsStandTileValid(loc, real, cand, inDungeon: false, allowSelfTile: false))
				return cand;
		}
		return Seeker.OpenNear(loc, center, real, avoid: center, taken: _takenBuf);
	}

	private Point? FindClearOutdoorSpawnTile(GameLocation loc, NPC real, Point center, int minRadius, int maxRadius)
	{
		Point? best = null;
		float bestScore = float.MaxValue;
		for (int r = minRadius; r <= maxRadius; r++)
		{
			for (int dy = r; dy >= -r; dy--)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
						continue;
					Point cand = new Point(center.X + dx, center.Y + dy);
					if (_takenBuf.Contains(cand)
						|| !MineCombatOps.IsStandTileValid(loc, real, cand, inDungeon: false, allowSelfTile: false)
						|| !MineCombatOps.IsOutdoorTileClear(loc, cand))
						continue;

					int openNeighbors = CountClearOutdoorNeighbors(loc, real, cand);
					float dirPenalty = dy > 0
						? (dx == 0 ? 0f : 0.35f)
						: dy == 0
							? 0.75f
							: 4.5f;
					float score = r * 1.5f + dirPenalty + (4 - openNeighbors) * 3.5f;
					if (score < bestScore)
					{
						bestScore = score;
						best = cand;
					}
				}
			}
		}
		return best;
	}

	private static int CountClearOutdoorNeighbors(GameLocation loc, NPC real, Point tile)
	{
		int count = 0;
		Point n1 = new Point(tile.X + 1, tile.Y);
		if (MineCombatOps.IsStandTileValid(loc, real, n1, inDungeon: false, allowSelfTile: false) && MineCombatOps.IsOutdoorTileClear(loc, n1))
			count++;
		Point n2 = new Point(tile.X - 1, tile.Y);
		if (MineCombatOps.IsStandTileValid(loc, real, n2, inDungeon: false, allowSelfTile: false) && MineCombatOps.IsOutdoorTileClear(loc, n2))
			count++;
		Point n3 = new Point(tile.X, tile.Y + 1);
		if (MineCombatOps.IsStandTileValid(loc, real, n3, inDungeon: false, allowSelfTile: false) && MineCombatOps.IsOutdoorTileClear(loc, n3))
			count++;
		Point n4 = new Point(tile.X, tile.Y - 1);
		if (MineCombatOps.IsStandTileValid(loc, real, n4, inDungeon: false, allowSelfTile: false) && MineCombatOps.IsOutdoorTileClear(loc, n4))
			count++;
		return count;
	}

	// ---------------- 自主战斗 / 挖矿 / 巡游循环（零堆分配） ----------------

	private void TickEncounter(ActiveEncounter enc, int tick)
	{
		GameLocation loc = enc.Location;
		bool inDungeon = loc is MineShaft or VolcanoDungeon;
		if (TryTickCombat(enc, inDungeon, tick) || (inDungeon && TryTickMining(enc, tick)))
			return;

		if (tick >= enc.NextWanderTick && enc.Step == null)
		{
			enc.NextWanderTick = tick + IdleWanderIntervalTicks + (Math.Abs(tick + enc.Seed) % 120);
			Point off = WanderOffsets[Math.Abs(tick / 17 + enc.Seed) % WanderOffsets.Length];
			Point dest = new Point(enc.Clone.TilePoint.X + off.X, enc.Clone.TilePoint.Y + off.Y);
			if (MineCombatOps.IsStandTileValid(loc, enc.Clone, dest, inDungeon, allowSelfTile: false)
				&& (inDungeon || !(loc.IsOutdoors || loc is Woods or Forest) || MineCombatOps.IsOutdoorTileClear(loc, dest)))
				StepToward(enc, dest, speed: 2, tick);
		}
		if (tick >= enc.NextBanterTick && Game1.player != null && Vector2.DistanceSquared(enc.Clone.Tile, Game1.player.Tile) <= 100f)
		{
			enc.NextBanterTick = tick + AmbientBanterIntervalTicks + (Math.Abs(tick ^ enc.Seed) % 240);
			NpcSpeech.Say(enc.Clone, AdventurerEncounterRules.PickAmbientLine(enc.Kind, inCombat: false, tick ^ enc.Seed), 3400);
		}
	}

	private bool TryTickCombat(ActiveEncounter enc, bool inDungeon, int tick)
	{
		GameLocation loc = enc.Location;
		if (loc is SlimeHutch)
			return false;
		Monster? target = enc.CombatTarget;
		if (target == null || !MineCombatOps.IsAttackableMonster(loc, target)
			|| Vector2.Distance(enc.Clone.Tile, target.Tile) > CombatScanRadius + 1.5f)
		{
			target = MineCombatOps.PickNearestMonster(loc, enc.Clone, CombatScanRadius, _monstersBuf);
			if (target != enc.CombatTarget)
			{
				enc.CombatTarget = target;
				enc.MineTarget = new Point(-1, -1);
				StopStep(enc);
				enc.WalkFails = 0;
			}
		}
		if (target == null)
			return false;

		bool isGlider = target.isGlider.Value;
		float dist = Vector2.Distance(enc.Clone.Tile, target.Tile);
		if (dist <= (isGlider ? GliderAttackRange : GroundAttackRange) && MineCombatOps.HasNpcDamageLOS(loc, enc.Clone, target))
		{
			StopStep(enc);
			enc.Clone.Halt();
			enc.Clone.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
			if (tick >= enc.NextAttackTick)
			{
				enc.NextAttackTick = tick + AttackCooldownTicks;
				if (MineCombatOps.ExecuteStandaloneAttack(loc, enc.Clone, target, enc.CombatLevel, out bool killed) && killed)
				{
					enc.Kills++;
					enc.CombatTarget = null;
					if (tick >= enc.NextBanterTick - 180)
					{
						enc.NextBanterTick = tick + AmbientBanterIntervalTicks;
						NpcSpeech.Say(enc.Clone, AdventurerEncounterRules.PickAmbientLine(enc.Kind, inCombat: true, tick ^ enc.Seed), 3000);
					}
				}
			}
			return true;
		}

		Point? stand = MineCombatOps.PickAdjacentStand(loc, enc.Clone, target.TilePoint, inDungeon, isGlider ? null : target);
		if (stand is not Point dest)
		{
			if (isGlider) { StopStep(enc); enc.Clone.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false); return dist <= CombatScanRadius; }
			enc.CombatTarget = null;
			return false;
		}
		if (enc.Clone.TilePoint == dest)
		{
			StopStep(enc);
			enc.Clone.faceGeneralDirection(target.GetBoundingBox().Center.ToVector2(), 0, false, false);
			return true;
		}
		if (!StepToward(enc, dest, speed: 4, tick)) { enc.CombatTarget = null; return false; }
		return true;
	}

	private bool TryTickMining(ActiveEncounter enc, int tick)
	{
		GameLocation loc = enc.Location;
		Point target = enc.MineTarget;
		if (target.X < 0 || !MineCombatOps.IsValidStandaloneStone(loc, target, enc.PickaxeLevel)
			|| Vector2.Distance(enc.Clone.Tile, new Vector2(target.X, target.Y)) > MineScanRadius + 1.5f)
		{
			if (!MineCombatOps.TryPickNearestStone(loc, enc.Clone, MineScanRadius, enc.PickaxeLevel, out target))
			{
				enc.MineTarget = new Point(-1, -1);
				return false;
			}
			enc.MineTarget = target;
			StopStep(enc);
			enc.WalkFails = 0;
		}

		Point me = enc.Clone.TilePoint;
		if (Math.Max(Math.Abs(me.X - target.X), Math.Abs(me.Y - target.Y)) <= 1)
		{
			StopStep(enc);
			enc.Clone.Halt();
			enc.Clone.faceGeneralDirection(new Vector2(target.X * 64f + 32f, target.Y * 64f + 32f), 0, false, false);
			if (tick >= enc.NextMineTick)
			{
				enc.NextMineTick = tick + MineCooldownTicks;
				if (MineCombatOps.ExecuteStandaloneMineHit(loc, enc.Clone, target, enc.PickaxeLevel, out bool broke) && broke)
				{
					enc.Mined++;
					enc.MineTarget = new Point(-1, -1);
				}
			}
			return true;
		}

		Point? stand = MineCombatOps.PickAdjacentStand(loc, enc.Clone, target, inDungeon: true, monsterForLos: null);
		if (stand is not Point dest || !StepToward(enc, dest, speed: 3, tick))
		{
			enc.MineTarget = new Point(-1, -1);
			return false;
		}
		return true;
	}

	private static bool StepToward(ActiveEncounter enc, Point dest, int speed, int tick)
	{
		if (enc.Step != null && ReferenceEquals(enc.Clone.controller, enc.Step) && enc.MoveGoal == dest)
		{
			if (Vector2.DistanceSquared(enc.Clone.Position, enc.LastWalkPos) >= 16f)
			{
				enc.LastWalkPos = enc.Clone.Position;
				enc.LastWalkProgressTick = tick;
				return true;
			}
			if (tick - enc.LastWalkProgressTick < WalkStallTicks)
				return true;
			StopStep(enc);
			enc.WalkFails++;
		}
		if (enc.WalkFails >= MaxWalkFails) { enc.WalkFails = 0; return false; }
		Seeker.Step step = new Seeker.Step(enc.Clone, enc.Location, dest, -1);
		if (step.pathToEndPoint is { Count: > 0 })
		{
			enc.Clone.speed = speed;
			enc.Clone.controller = step;
			enc.Step = step;
			enc.MoveGoal = dest;
			enc.LastWalkPos = enc.Clone.Position;
			enc.LastWalkProgressTick = tick;
			return true;
		}
		return ++enc.WalkFails < MaxWalkFails;
	}

	private static void StopStep(ActiveEncounter enc)
	{
		if ((enc.Step != null && ReferenceEquals(enc.Clone.controller, enc.Step)) || enc.Clone.controller is Seeker.Step)
			enc.Clone.controller = null;
		enc.Step = null;
		enc.MoveGoal = new Point(-1, -1);
	}

	private void HaltAllClones()
	{
		foreach (ActiveEncounter enc in _active.Values)
			if (enc.Clone.controller != null) { StopStep(enc); enc.Clone.Halt(); }
	}

	// ---------------- 候选与身份识别 ----------------

	private void CollectEligibleAdventurers(bool requireAdventurerRole, bool includeEncounteredToday)
	{
		_candidateBuf.Clear();
		List<NPC> all = Utility.getAllVillagers();
		for (int i = 0; i < all.Count; i++)
		{
			NPC n = all[i];
			if (!IsAdultEnabledCustomCandidate(n, requireAdventurerRole))
				continue;
			if (!includeEncounteredToday && _encounteredToday.Contains(n.Name))
				continue;
			if (_active.ContainsKey(n.Name) || CrewMark.IsControlled(n) || NpcBusy.Is(n.Name) || n.IsInvisible)
				continue;
			_candidateBuf.Add(n);
		}
	}

	private bool IsAdultEnabledCustomCandidate(NPC? n, bool requireAdventurerRole)
	{
		if (n == null || !n.IsVillager || NpcBusy.IsStandIn(n) || n is StardewValley.Characters.Child
			|| ChildSafety.IsChild(n.Name, n.Age) || !_npcs.IsEnabled(n)
			|| !n.Name.StartsWith("AISV_", StringComparison.OrdinalIgnoreCase))
			return false;
		if (Game1.characterData == null || !Game1.characterData.TryGetValue(n.Name, out CharacterData? data) || data?.CustomFields == null)
			return false;
		Dictionary<string, string> fields = data.CustomFields;
		string managed = fields.TryGetValue(PersonaResolver.OwnPrefix + "Managed", out string? m) ? m?.Trim() ?? "" : "";
		if (!managed.Equals("true", StringComparison.OrdinalIgnoreCase) && !managed.Equals("yes", StringComparison.OrdinalIgnoreCase) && managed != "1")
			return false;
		if (!requireAdventurerRole)
			return true;
		string role = fields.TryGetValue(PersonaResolver.OwnPrefix + "Role", out string? r) ? r?.Trim() ?? "" : "";
		return role.Equals("Adventurer", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsEncounterStandIn(NPC? npc) =>
		npc != null && npc.modData.TryGetValue(NpcBusy.StandInKey, out string? why)
		&& string.Equals(why, EncounterReason, StringComparison.OrdinalIgnoreCase);

	private static string? ResolveRealName(NPC standIn)
	{
		if (standIn.modData.TryGetValue(RealNpcKey, out string? real) && !string.IsNullOrWhiteSpace(real))
			return real.Trim();
		if (!string.IsNullOrWhiteSpace(standIn.Name) && standIn.Name.StartsWith(StandInPrefix, StringComparison.OrdinalIgnoreCase)
			&& standIn.Name.Length > StandInPrefix.Length)
			return standIn.Name.Substring(StandInPrefix.Length);
		return null;
	}

	private static string BuildEncounterChatHint(GameLocation? loc, ActiveEncounter? enc)
	{
		int level = enc?.MineLevel ?? (loc is MineShaft ms ? ms.mineLevel : 0);
		EncounterLocationKind kind = enc?.Kind ?? AdventurerEncounterRules.ClassifyLocation(loc?.NameOrUniqueName, level);
		string place = AdventurerEncounterRules.LocationLabel(kind);
		if (string.IsNullOrEmpty(place))
			place = loc?.DisplayName ?? Tr.Get("adventurer.loc.wild", "野外");
		else if (kind == EncounterLocationKind.MineShaft && level > 0)
			place = Tr.Get("adventurer.loc.mineFloor", "矿洞第 {{floor}} 层", ("floor", level));
		else if (kind == EncounterLocationKind.SkullCavern && level > 120)
			place = Tr.Get("adventurer.loc.skullFloor", "头骨山洞第 {{floor}} 层", ("floor", level - 120));
		return Tr.Get("adventurer.chat.context", "你们此刻正在{{place}}里偶遇并各自探险。", ("place", place));
	}

	private static int BuildLocationSeed(int day, int mineLevel, string salt)
	{
		unchecked
		{
			ulong h = Game1.uniqueIDForThisGame ^ ((ulong)(uint)day * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)mineLevel * 31UL);
			if (!string.IsNullOrEmpty(salt))
				for (int i = 0; i < salt.Length; i++)
					h = (h ^ salt[i]) * 1099511628211UL;
			return (int)(h ^ (h >> 32));
		}
	}
}
