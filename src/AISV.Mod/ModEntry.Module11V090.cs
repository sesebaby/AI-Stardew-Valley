using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Life;
using AISV.Core.Social.Conflicts;
using AISV.Core.Social.Web;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Life;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.UI.Shell;
using AISV.UI.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Mods;

namespace AISV.Mod;

/// <summary>v0.9.0（Module 11）心愿波折与长期回馈、小镇地标、婚后同居与冲突劝架接线及调试命令。</summary>
public sealed partial class ModEntry
{
	private LifeCohabitationService _cohabitation = null!;
	private LifeBenefitService _benefits = null!;
	private TownLandmarkRenderer _landmarks = null!;
	private NpcConflictService _conflicts = null!;
	private LifeConflictVisuals _conflictVisuals = null!;

	private void InitModule11V090(IModHelper helper)
	{
		_cohabitation = new LifeCohabitationService(_schedules, _log);
		_benefits = new LifeBenefitService(() => _config, _social, _log, () => _life.Book, () => _life.Catalog);
		_life.Cohabitation = _cohabitation;
		_life.Benefits = _benefits;

		_landmarks = new TownLandmarkRenderer(() => _config, _life, _benefits, _log);

		_conflictVisuals = new LifeConflictVisuals(
			() => _config,
			() => _life?.CouplesView() ?? Array.Empty<Couple>());

		_conflicts = new NpcConflictService(
			() => _saveData.Current,
			_social,
			() => _config,
			couplesProvider: () => _life?.CouplesView() ?? Array.Empty<Couple>(),
			reconcileCouple: (a, b) => _life?.ReconcileCouple(a, b),
			isBrawlVisualActive: null,
			newsHeadlineSink: headline =>
			{
				if (!string.IsNullOrWhiteSpace(headline))
				{
					Notices.QueueSilent(headline, Tr.Get("news.town", "镇上新闻"));
					_news?.Touch();
				}
			},
			display: _npcs.Names.Display,
			log: _log);

		_conflicts.OnVisualBurst += (kind, npcA, npcB) => _conflictVisuals?.TriggerBurst(kind, npcA, npcB);
		_conflictVisuals.SetProviders(
			() => _config,
			() => _life?.CouplesView() ?? Array.Empty<Couple>(),
			() => _conflicts.ActiveConflicts,
			npc => _conflicts.IsBrawlActive(npc));

		WireModule11ShellContext();

		helper.ConsoleCommands.Add(
			"aisv_v090_smoke",
			"运行 v0.9.0（Module 11）核心规则与视觉契约确定性冒烟自检。\n用法：aisv_v090_smoke",
			(_, _) => SmokeV090Command());

		helper.ConsoleCommands.Add(
			"aisv_v090_seed",
			"在当前存档注入 v0.9.0 全功能验收数据（4 座小镇地标、婚后同居冷战夫妻、心愿波折）并将玩家移至镇广场地标旁。\n用法：aisv_v090_seed",
			(_, _) => SeedV090Command());

		helper.ConsoleCommands.Add(
			"aisv_v090_brawl",
			"在玩家附近触发 v0.9.0 村民争吵/斗殴冲突并立即激发路人围观气泡。\n用法：aisv_v090_brawl [npcA] [npcB] [brawl|quarrel]",
			(_, args) => BrawlV090Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v090_intervene",
			"打开当前活跃冲突的劝架干预弹窗，或直接以指定策略结算。\n用法：aisv_v090_intervene [open|mediate|side_a|side_b|watch]",
			(_, args) => InterveneV090Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v090_web",
			"打开 v0.9.0 村庄关系网（关系图 / 编年史 / 心愿榜）。\n用法：aisv_v090_web [web|chronicle|wishes]",
			(_, args) => WebV090Command(args));

		_log.Debug("已挂载 v0.9.0（Module 11）心愿生态、小镇地标、婚后同居与冲突劝架模块。");
	}

	private void OpenConflictModalV090(NpcConflictRecord record)
	{
		if (record == null || _conflicts == null)
		{
			return;
		}
		Game1.activeClickableMenu = new ConflictInterventionMenu(_conflicts, record, _npcs.Names.Display);
	}

	private void OnSaveLoadedModule11()
	{
		_landmarks?.Invalidate();
		_benefits?.ResetSession();
		_conflicts?.OnSaveLoaded();
		_conflictVisuals?.Clear(resetCounters: true);
	}

	private void OnDayStartedModule11()
	{
		_conflicts?.OnDayStarted();
		_conflictVisuals?.Clear();
		_landmarks?.Invalidate();
		_landmarks?.EnsurePlaced(Game1.getLocationFromName("Town"));
	}

	private void OnTimeChangedModule11(int newTime)
	{
		_conflicts?.OnTimeChanged(newTime);
	}

	private void OnDayEndingModule11()
	{
		_conflicts?.OnDayEnding();
		_conflictVisuals?.Clear();
	}

	private void OnReturnedToTitleModule11()
	{
		_benefits?.ResetSession();
		_landmarks?.Invalidate();
		_conflicts?.OnReturnedToTitle();
		_conflictVisuals?.Clear(resetCounters: true);
		DisposeModule11V090();
	}

	internal void DisposeModule11V090()
	{
		_conflictVisuals?.Dispose();
		TownLandmarkRenderer.DisposeAtlas();
	}

	private void OnWarpedModule11(GameLocation? loc)
	{
		_conflicts?.OnWarped();
		_conflictVisuals?.Clear();
		if (loc != null && string.Equals(loc.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			_landmarks?.EnsurePlaced(loc);
		}
	}

	private void OnUpdateTickedModule11(float dt)
	{
		_conflicts?.OnUpdateTicked();
		_conflictVisuals?.Update(dt);
	}

	private void OnRenderedStepModule11(RenderedStepEventArgs e)
	{
		if (e.Step != RenderSteps.World_Sorted
			|| !Context.IsWorldReady
			|| _saveData.Current == null
			|| Game1.eventUp
			|| Game1.isFestival())
		{
			return;
		}
		if (_config.LifeLandmarksOn)
		{
			_landmarks?.DrawWorld(e.SpriteBatch);
		}
		_conflictVisuals?.DrawWorld(e.SpriteBatch);
	}

	private void OnButtonPressedModule11(ButtonPressedEventArgs e)
	{
		if (!Context.IsWorldReady
			|| !Context.IsPlayerFree
			|| _saveData.Current == null
			|| Game1.player == null
			|| Game1.activeClickableMenu != null
			|| Game1.eventUp
			|| Game1.isFestival()
			|| Game1.dialogueUp
			|| Game1.IsChatting
			|| Helper.Input.IsSuppressed(e.Button)
			|| !e.Button.IsActionButton())
		{
			return;
		}

		GameLocation? here = Game1.currentLocation;
		if (here == null)
		{
			return;
		}

		if (_config.NpcConflictsOn && _conflicts != null)
		{
			NpcConflictRecord? conflict = null;
			if (Game1.lastCursorMotionWasMouse)
			{
				if (Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 4.5f)
				{
					conflict = _conflicts.FindNearbyConflict(here, e.Cursor.Tile, 1.8f)
						?? _conflicts.FindNearbyConflict(here, e.Cursor.GrabTile, 1.8f);
				}
			}
			else
			{
				conflict = _conflicts.FindNearbyConflict(here, e.Cursor.GrabTile, 2.4f);
			}

			if (conflict != null)
			{
				Helper.Input.Suppress(e.Button);
				Game1.playSound("bigSelect");
				OpenConflictModalV090(conflict);
				return;
			}
		}

		if (_config.LifeLandmarksOn && _landmarks != null)
		{
			string toast = "";
			bool hit = _landmarks.TryInteract(here, e.Cursor.GrabTile, out toast);
			if (!hit && Game1.lastCursorMotionWasMouse && Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 3.5f)
			{
				hit = _landmarks.TryInteract(here, e.Cursor.Tile, out toast);
			}
			if (hit)
			{
				Helper.Input.Suppress(e.Button);
				Game1.playSound("smallSelect");
				if (!string.IsNullOrWhiteSpace(toast))
				{
					Game1.addHUDMessage(new HUDMessage(toast, HUDMessage.newQuest_type));
				}
			}
		}
	}

	private void SmokeV090Command()
	{
		// 1) 34+ 心愿目录校验
		IReadOnlyList<LifeGoalDef> goals = _life.Catalog.Goals;
		bool goalsOk = goals.Count >= 34;

		// 2) 波折触发与救场/超时规则校验
		LifeGoalDef sampleDef = goals.FirstOrDefault() ?? new LifeGoalDef
		{
			Id = "smoke_goal",
			Npc = "Penny",
			Goal = "Smoke Goal",
			Steps = new List<string> { "s1", "s2", "s3" }
		};
		LifeGoal rescueGoal = new() { Id = sampleDef.Id, Npc = sampleDef.Npc, Stage = 1, StartedDay = 1, LastStepDay = 1 };
		bool setbackTriggered = LifeRules.TryTriggerSetback(rescueGoal, sampleDef, today: 5, roll: 0.05) && rescueGoal.SetbackActive;
		bool setbackRescued = LifeRules.ResolveSetbackRescue(rescueGoal, sampleDef, today: 6, byPlayer: true)
			&& !rescueGoal.SetbackActive
			&& string.Equals(rescueGoal.SetbackOutcome, SetbackOutcomes.Rescued, StringComparison.Ordinal)
			&& rescueGoal.Helped == 1;

		LifeGoal timeoutGoal = new() { Id = sampleDef.Id, Npc = sampleDef.Npc, Stage = 1, StartedDay = 1, LastStepDay = 1 };
		bool timeoutArmed = LifeRules.TryTriggerSetback(timeoutGoal, sampleDef, today: 5, roll: 0.05);
		string? timeoutResult = LifeRules.ResolveSetbackTimeout(timeoutGoal, sampleDef, 5 + LifeRules.SetbackDelayDays, roll: 0.10);
		bool setbackOk = setbackTriggered && setbackRescued && timeoutArmed && string.Equals(timeoutResult, SetbackOutcomes.Regret, StringComparison.Ordinal);

		// 3) 婚后同居选址规则校验
		SharedHomePlan plan = LifeCohabitationRules.ChooseSharedHome("Alex", "Haley");
		Couple smokeCouple = new() { A = "Alex", B = "Haley", Phase = CouplePhases.Married, Since = 1 };
		bool cohabitOk = string.Equals(plan.SharedHome, "HaleyHouse", StringComparison.OrdinalIgnoreCase)
			&& string.Equals(plan.MoverNpc, "Alex", StringComparison.OrdinalIgnoreCase)
			&& LifeCohabitationRules.EnsureCohabitation(smokeCouple, 10)
			&& string.Equals(smokeCouple.SharedHome, "HaleyHouse", StringComparison.OrdinalIgnoreCase);

		// 4) NpcBusyPriority.Brawl 租约抢占与释放校验
		const string smokeNpc = "__AISV_V090_SMOKE__";
		const string brawlOwner = "smoke_brawl";
		const string dateOwner = "smoke_date";
		bool brawlOk = false;
		try
		{
			bool preempted = false;
			bool holdBrawl = NpcBusy.TryHold(smokeNpc, brawlOwner, NpcBusyPriority.Brawl, () => preempted = true);
			bool rejectSameTier = !NpcBusy.TryHold(smokeNpc, "smoke_other", NpcBusyPriority.Brawl);
			bool yieldToHigher = NpcBusy.TryHold(smokeNpc, dateOwner, NpcBusyPriority.FormalDate)
				&& preempted
				&& NpcBusy.PriorityOf(smokeNpc) == NpcBusyPriority.FormalDate;
			NpcBusy.Release(smokeNpc, dateOwner);
			bool released = !NpcBusy.IsHeld(smokeNpc) && NpcBusy.PriorityOf(smokeNpc) == 0;
			brawlOk = holdBrawl && rejectSameTier && yieldToHigher && released;
		}
		finally
		{
			NpcBusy.Release(smokeNpc, brawlOwner);
			NpcBusy.Release(smokeNpc, dateOwner);
		}

		// 5) VillageMap 关系线风格（金婚 / 粉恋 / 冲突红）校验
		NpcSocialEdge marriedEdge = new() { First = "Alex", Second = "Haley", Liking = 0.85f, Trust = 0.8f, Encounters = 12, Standing = "fond" };
		NpcSocialEdge romanceEdge = new() { First = "Penny", Second = "Sam", Liking = 0.72f, Trust = 0.65f, Encounters = 9, Tags = new List<string> { "romance" } };
		NpcSocialEdge conflictEdge = new() { First = "Clint", Second = "Shane", Liking = 0.25f, Friction = 0.78f, Encounters = 7, Standing = "tense" };
		MapPolicy policy = new MapPolicy(
			IsCouple: (a, b) => (SameName(a, "Alex") && SameName(b, "Haley")) || (SameName(a, "Penny") && SameName(b, "Sam")),
			RomanceAllowed: (_, _) => true,
			AdultDrama: true)
		{
			IsMarriedPair = (a, b) => SamePair(a, b, "Alex", "Haley"),
			HasActiveConflict = (a, b) => SamePair(a, b, "Clint", "Shane")
		};
		MapModel map = VillageMap.Build(new[] { marriedEdge, romanceEdge, conflictEdge }, today: 20, policy);
		Tie? tGold = map.Ties.FirstOrDefault(t => SamePair(t.A, t.B, "Alex", "Haley"));
		Tie? tPink = map.Ties.FirstOrDefault(t => SamePair(t.A, t.B, "Penny", "Sam"));
		Tie? tRed = map.Ties.FirstOrDefault(t => SamePair(t.A, t.B, "Clint", "Shane"));
		bool mapOk = tGold?.Style == LinkStyle.MarriedGold
			&& tPink?.Style == LinkStyle.RomancePink
			&& tRed?.Style == LinkStyle.ConflictRed
			&& tRed.HasActiveConflict;

		if (goalsOk && setbackOk && cohabitOk && brawlOk && mapOk)
		{
			_log.Info($"[v090_smoke] AISV_V090_SMOKE=PASS goals={goals.Count} setback=True cohabit={plan.SharedHome}/{plan.MoverNpc} brawlYield=True linkStyles=Gold/Pink/Red");
		}
		else
		{
			_log.Error($"[v090_smoke] AISV_V090_SMOKE=FAIL goalsOk={goalsOk}({goals.Count}) setbackOk={setbackOk} cohabitOk={cohabitOk} brawlOk={brawlOk} mapOk={mapOk}");
		}
	}

	private void SeedV090Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null || _life.Book is not LifeBook book)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("[v090_seed] 仅房主可执行此命令。");
			return;
		}

		_config.LifeOn = true;
		_config.LifeLandmarksOn = true;
		_config.LifeSetbacksOn = true;
		_config.LifeCohabitationOn = true;
		_config.NpcConflictsOn = true;
		_config.VillagerCouplesOn = true;

		int today = GameState.Today.TotalDays;

		// 1) 完成 4 座小镇永久像素地标对应的心愿
		string[] landmarkIds = { "robin_gazebo", "haley_exhibit", "willy_contest", "maru_invention" };
		for (int i = 0; i < landmarkIds.Length; i++)
		{
			_life.CompleteGoalForDemo(landmarkIds[i], out _);
		}

		// 2) 创建 1 对已婚同居且处于冷战中的夫妻（优先 Alex & Haley，若与玩家婚恋冲突则回退其他镇民配对）
		(string spouseA, string spouseB) = PickAvailableCouplePairV090();
		book.Couples.RemoveAll(c => c.Has(spouseA) || c.Has(spouseB));
		Couple married = new()
		{
			A = spouseA,
			B = spouseB,
			Phase = CouplePhases.Married,
			Since = Math.Max(1, today - 14),
			WeddingDay = Math.Max(1, today - 3),
			WeddingShown = true,
			HarmonyScore = 36,
			MarriageColdWar = true,
			ColdWarDays = 2
		};
		LifeCohabitationRules.EnsureCohabitation(married, today);
		book.Couples.Add(married);

		var relEdge = _social.Personality.Tie(spouseA, spouseB);
		relEdge.Phase = "married";
		relEdge.Fondness = Math.Max(relEdge.Fondness, 0.72f);
		relEdge.Strain = Math.Max(relEdge.Strain, 0.55f);
		_social.Personality.Changed();

		if (_social.Web.Find(spouseA, spouseB) == null)
		{
			_social.Web.Apply(SocialWeb.Direct(spouseA, spouseB, married.SharedHome, "marriage", "warm", $"{spouseA} 与 {spouseB} 婚后同居，但最近因琐事闹起小别扭。", false, GameState.Today));
		}

		// 3) 触发 1 个活跃心愿的中途波折
		string[] setbackCandidates = { "penny_class", "clint_weathervane", "shane_pepper_poppers" };
		string setbackGoalId = setbackCandidates.FirstOrDefault(id => !string.Equals(_life.Catalog.Get(id)?.Npc, spouseA, StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(_life.Catalog.Get(id)?.Npc, spouseB, StringComparison.OrdinalIgnoreCase)) ?? "penny_class";
		_life.TryTriggerSetbackForDemo(setbackGoalId, out _);

		_saveData.Current.MarkDirty(LifeBook.Path);

		// 4) 确保小镇地标落点就位，并将玩家安全放到镇广场面朝地标群
		GameLocation? town = Game1.getLocationFromName("Town");
		_landmarks.Invalidate();
		_landmarks.EnsurePlaced(town);
		int landmarkCount = _landmarks.ResolvedLandmarks().Count;

		if (town != null)
		{
			Point plazaTile = FindSafeTownPlazaTile(town, new Point(41, 69));
			if (Game1.currentLocation == town)
			{
				Game1.player.setTileLocation(new Vector2(plazaTile.X, plazaTile.Y));
				Game1.player.FacingDirection = 0;
			}
			else
			{
				Game1.warpFarmer("Town", plazaTile.X, plazaTile.Y, 0);
			}
		}

		_log.Info($"[v090_seed] AISV_V090_SEED=PASS landmarks={landmarkCount} couple={spouseA}+{spouseB}({married.SharedHome},coldWar={married.MarriageColdWar}) setback={setbackGoalId}");
	}

	private void BrawlV090Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		_config.NpcConflictsOn = true;
		string npcA = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim() : "Sam";
		string npcB = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1].Trim() : "Sebastian";
		string stage = args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]) ? args[2].Trim() : ConflictStages.Brawl;

		if (!_conflicts.StageDemoConflict(npcA, npcB, stage, out string msg))
		{
			_log.Warn($"[v090_brawl] AISV_V090_BRAWL=FAIL reason={msg}");
			return;
		}

		if (Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.paused)
		{
			for (int i = 0; i < 3; i++)
			{
				_conflictVisuals.Update(0.1f);
			}
		}

		_log.Info($"[v090_brawl] AISV_V090_BRAWL=PASS {msg} bystanders={_conflictVisuals.BystanderBubbleCount}");
	}

	private void InterveneV090Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		string action = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "open";
		NpcConflictRecord? rec = _conflicts.FindNearbyConflict(Game1.currentLocation, Game1.player.Tile, 64f)
			?? _conflicts.ActiveConflicts.FirstOrDefault(r => r != null && r.IsActive && !string.Equals(r.Stage, ConflictStages.ColdWar, StringComparison.OrdinalIgnoreCase))
			?? _conflicts.ActiveConflicts.FirstOrDefault(r => r != null && r.IsActive);

		if (rec == null)
		{
			_log.Warn("[v090_intervene] AISV_V090_INTERVENE=FAIL reason=no_active_conflict");
			return;
		}

		if (action == "open")
		{
			OpenConflictModalV090(rec);
			_log.Info($"[v090_intervene] AISV_V090_INTERVENE=PASS mode=open id={rec.Id} pair={rec.NpcA}+{rec.NpcB}");
			return;
		}

		if (action is InterventionKinds.Mediate or InterventionKinds.SideA or InterventionKinds.SideB or InterventionKinds.Watch)
		{
			if (Game1.activeClickableMenu is ConflictInterventionMenu modal)
			{
				modal.exitThisMenu(playSound: false);
			}
			if (_conflicts.ResolveIntervention(rec.Id, action, out string summary))
			{
				_log.Info($"[v090_intervene] AISV_V090_INTERVENE=PASS mode={action} id={rec.Id} summary={summary}");
			}
			else
			{
				_log.Warn($"[v090_intervene] AISV_V090_INTERVENE=FAIL mode={action} summary={summary}");
			}
			return;
		}

		_log.Info("用法：aisv_v090_intervene [open|mediate|side_a|side_b|watch]");
	}

	private void WebV090Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		string arg = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "web";
		int mode = arg switch
		{
			"chronicle" or "1" => 1,
			"wishes" or "wish" or "2" => 2,
			_ => 0
		};

		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Apps, null, null);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}
		menu.OpenVillageMap(mode);
		_log.Info($"[v090_web] AISV_V090_WEB=PASS mode={mode}({arg})");
	}

	private (string A, string B) PickAvailableCouplePairV090()
	{
		(string A, string B)[] candidates =
		{
			("Alex", "Haley"),
			("Elliott", "Leah"),
			("Sam", "Penny"),
			("Harvey", "Maru")
		};
		foreach ((string a, string b) in candidates)
		{
			if (!IsFarmerRomancingV090(a) && !IsFarmerRomancingV090(b)
				&& Game1.getCharacterFromName(a) != null
				&& Game1.getCharacterFromName(b) != null)
			{
				return (a, b);
			}
		}
		return ("Alex", "Haley");
	}

	private static bool IsFarmerRomancingV090(string npc)
	{
		foreach (Farmer f in Game1.getAllFarmers())
		{
			if (f.friendshipData.TryGetValue(npc, out Friendship fr) && (fr.IsDating() || fr.IsEngaged() || fr.IsMarried() || fr.IsRoommate()))
			{
				return true;
			}
		}
		return false;
	}

	private Point FindSafeTownPlazaTile(GameLocation town, Point preferred)
	{
		HashSet<Point> occupied = new();
		foreach (var lm in _landmarks.ResolvedLandmarks())
		{
			occupied.Add(lm.Tile);
		}
		for (int radius = 0; radius <= 5; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					Point candidate = new(preferred.X + dx, preferred.Y + dy);
					Vector2 v = new(candidate.X, candidate.Y);
					if (!occupied.Contains(candidate)
						&& town.isTileOnMap(v)
						&& town.hasTileAt(candidate.X, candidate.Y, "Back")
						&& town.isTilePassable(v)
						&& !town.isWaterTile(candidate.X, candidate.Y)
						&& !town.hasTileAt(candidate.X, candidate.Y, "Buildings")
						&& !town.IsTileOccupiedBy(v, CollisionMask.All, CollisionMask.Characters))
					{
						return candidate;
					}
				}
			}
		}
		return preferred;
	}

	private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

	private static bool SamePair(string a, string b, string x, string y) =>
		(SameName(a, x) && SameName(b, y)) || (SameName(a, y) && SameName(b, x));
}
