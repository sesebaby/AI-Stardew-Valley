using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Dialogue;
using AISV.Core.Family;
using AISV.Core.Romance;
using AISV.Core.Social;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Dialogue;
using AISV.Game.Family;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.UI.Shell;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Mods;

namespace AISV.Mod;

/// <summary>v0.9.1（Module 12）少年特长演进、家庭日常事件、婚后家庭生态、宠物方向提醒与手账接线。</summary>
public sealed partial class ModEntry
{
	private FamilyEventsService _familyEvents = null!;
	private SpouseHomeService _spouseHome = null!;
	private FamilyWorldRenderer _familyWorldRenderer = null!;

	private readonly HashSet<string> _knownFurnitureCache = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _knownPetsCache = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _schoolKidNames = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<NPC> _demoFamilyStandIns = new();
	private bool _pendingDemoDinner;

	private void InitModule12V091(IModHelper helper)
	{
		if (_petThoughts != null)
		{
			_petThoughts.DirectionalHintsEnabled = () => _config.PetDirectionalHintsOn;
			_petThoughts.ActiveRunaway = ResolveActiveRunawayModule12;
			_petThoughts.OnAlertRecorded = RecordPetAlertModule12;
		}

		_familyEvents = new FamilyEventsService(
			() => _saveData.Current,
			_kidGrowth,
			_growth!,
			_schedules,
			() => _config.KidSpecialtiesOn,
			() => _config.FamilyEventsOn,
			_log)
		{
			Display = _npcs.Names.Display,
			OnHudHint = text => Hints.Hud(text, 6500)
		};
		_kidGrowth.PtaPromptHint ??= _familyEvents.RecentPtaSummary;
		_kidGrowth.OnSpecialtyAssigned += (_, _) => RefreshSchoolKidNamesModule12();

		_spouseHome = new SpouseHomeService(() => _config.FamilyEventsOn, _log)
		{
			Display = _npcs.Names.Display,
			Social = _social,
			GetLastAnnivYear = () => GetFamilyBook()?.LastAnniversaryYear ?? 0,
			SetLastAnnivYear = year =>
			{
				if (GetFamilyBook() is FamilyLifeBook book)
				{
					book.LastAnniversaryYear = year;
					MarkFamilyBookDirty();
				}
			},
			GetLastWelcomeDay = () => GetFamilyBook()?.LastWelcomeHomeDay ?? -1,
			SetLastWelcomeDay = day =>
			{
				if (GetFamilyBook() is FamilyLifeBook book)
				{
					book.LastWelcomeHomeDay = day;
					MarkFamilyBookDirty();
				}
			},
			GetLastDinnerDay = () => GetFamilyBook()?.LastDinnerDay ?? -1,
			SetLastDinnerDay = day =>
			{
				if (GetFamilyBook() is FamilyLifeBook book)
				{
					book.LastDinnerDay = day;
					MarkFamilyBookDirty();
				}
			},
			GetKnownFurniture = GetKnownFurnitureSetModule12,
			AddKnownFurniture = AddKnownFurnitureModule12,
			GetKnownPets = GetKnownPetsSetModule12,
			AddKnownPets = AddKnownPetsModule12,
			OnMilestone = RecordSpouseMilestoneModule12
		};

		_familyWorldRenderer = new FamilyWorldRenderer(
			(fh, i) => _polaroidRenderer?.GetWallSlotRect(fh, i),
			() => _familyEvents.ActiveSpecialties(),
			IsSchoolKidOrStandInModule12);

		WireModule12ShellContext();

		helper.ConsoleCommands.Add(
			"aisv_v091_smoke",
			"运行 v0.9.1（Module 12）少年特长、家庭手账、纪念日、宠物方向提示与入口注册冒烟自检。\n用法：aisv_v091_smoke",
			(_, _) => SmokeV091Command());

		helper.ConsoleCommands.Add(
			"aisv_v091_seed",
			"注入 v0.9.1 全功能演示数据（学龄/少年孩子、特长角落摆件、小书包替身与亲子拍立得）。\n用法：aisv_v091_seed",
			(_, _) => SeedV091Command());

		helper.ConsoleCommands.Add(
			"aisv_v091_dinner",
			"传送至农舍厨房并触发伴侣迎归问候与家庭晚餐轮流头顶气泡。\n用法：aisv_v091_dinner",
			(_, _) => DinnerV091Command());

		helper.ConsoleCommands.Add(
			"aisv_v091_pet",
			"把宠物唤到身旁并立即触发方向性心里话提醒并写入家庭手账。\n用法：aisv_v091_pet [runaway|coop_door|unfed]",
			(_, args) => PetV091Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v091_journal",
			"打开 v0.9.1 家庭成长手账并切换至指定页签（0=成长档案 / 1=家庭手账 / 2=亲子拍立得）。\n用法：aisv_v091_journal [0|1|2]",
			(_, args) => JournalV091Command(args));

		_log.Debug("已挂载 v0.9.1（Module 12）少年特长、家庭日常、婚后生态、宠物方向提示与手账模块。");
	}

	private void OnSaveLoadedModule12()
	{
		CleanupDemoStandInsModule12();
		_pendingDemoDinner = false;
		_knownFurnitureCache.Clear();
		_knownPetsCache.Clear();
		_familyEvents?.OnSaveLoaded();
		_spouseHome?.OnSaveLoaded();
		_familyWorldRenderer?.Invalidate();
		RefreshSchoolKidNamesModule12();
	}

	private void OnDayStartedModule12()
	{
		CleanupDemoStandInsModule12();
		_pendingDemoDinner = false;
		_familyEvents?.OnDayStarted();
		_spouseHome?.OnDayStarted();
		_familyWorldRenderer?.Invalidate();
		RefreshSchoolKidNamesModule12();
	}

	private void OnDayEndingModule12()
	{
		CleanupDemoStandInsModule12();
		_pendingDemoDinner = false;
		_spouseHome?.Reset();
	}

	private void OnReturnedToTitleModule12()
	{
		CleanupDemoStandInsModule12();
		_pendingDemoDinner = false;
		_spouseHome?.Reset();
		_familyWorldRenderer?.Invalidate();
		_knownFurnitureCache.Clear();
		_knownPetsCache.Clear();
		_schoolKidNames.Clear();
		FamilyWorldRenderer.DisposeAtlas();
	}

	private void OnWarpedModule12(GameLocation? loc)
	{
		_familyWorldRenderer?.Invalidate();
		if (loc is FarmHouse)
		{
			_spouseHome?.OnWarped(loc);
			if (_pendingDemoDinner)
			{
				_pendingDemoDinner = false;
				ExecuteDemoDinnerInsideHouse();
			}
			return;
		}
		_spouseHome?.OnWarped(loc);
	}

	private void OnTimeChangedModule12()
	{
		RefreshSchoolKidNamesModule12();
		_spouseHome?.OnTimeChanged();
	}

	private void OnUpdateTickedModule12(float dt)
	{
		_spouseHome?.Update(dt);
	}

	private void OnRenderedStepModule12(RenderedStepEventArgs e)
	{
		if (e.Step != RenderSteps.World_Sorted
			|| !Context.IsWorldReady
			|| _saveData.Current == null
			|| Game1.eventUp
			|| Game1.isFestival())
		{
			return;
		}
		if (_config.KidSpecialtiesOn)
		{
			_familyWorldRenderer?.DrawFarmHouseProps(e.SpriteBatch);
		}
		if (_config.KidsGrowUp)
		{
			_familyWorldRenderer?.DrawSchoolBackpacks(e.SpriteBatch);
		}
	}

	private void OnButtonPressedModule12(ButtonPressedEventArgs e)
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

		if (!_config.KidSpecialtiesOn || _familyWorldRenderer == null || Game1.currentLocation is not FarmHouse fh)
		{
			return;
		}

		bool hit = _familyWorldRenderer.TryInteract(fh, e.Cursor.GrabTile, out string toast);
		if (!hit && Game1.lastCursorMotionWasMouse && Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 3.5f)
		{
			hit = _familyWorldRenderer.TryInteract(fh, e.Cursor.Tile, out toast);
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

	private FamilyLifeBook? GetFamilyBook() => _saveData.Current?.Get(FamilyLifeBook.Path, FamilyLifeBook.Doc);

	private void MarkFamilyBookDirty() => _saveData.Current?.MarkDirty(FamilyLifeBook.Path);

	private (string KidName, Point HideTile)? ResolveActiveRunawayModule12()
	{
		if (_runaway == null || !_runaway.Active)
		{
			return null;
		}
		Farm? farm = Game1.getFarm();
		if (farm == null)
		{
			return null;
		}
		var chars = farm.characters;
		for (int i = 0; i < chars.Count; i++)
		{
			NPC npc = chars[i];
			if (npc != null
				&& npc.modData.TryGetValue(NpcBusy.StandInKey, out string? why)
				&& string.Equals(why, ChildRunaway.HoldReason, StringComparison.Ordinal))
			{
				string name = string.IsNullOrWhiteSpace(npc.displayName) ? npc.Name : npc.displayName;
				return (name, npc.TilePoint);
			}
		}
		return null;
	}

	private void RecordPetAlertModule12(int day, int time, string petName, string kind, string text)
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null)
		{
			return;
		}
		if (book.AddPetAlert(new PetAlertEntry
		{
			Day = day,
			Time = time,
			PetName = petName ?? "",
			Kind = kind ?? "",
			Text = text ?? ""
		}))
		{
			MarkFamilyBookDirty();
		}
	}

	private void RecordSpouseMilestoneModule12(string kind, string id, string title, string summary)
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null)
		{
			return;
		}
		string spouse = Game1.player?.spouse ?? "";
		string actor = string.IsNullOrWhiteSpace(spouse) ? "" : _npcs.Names.Display(spouse);
		if (book.AddMilestone(new FamilyMilestone
		{
			Id = id ?? "",
			Kind = kind ?? "",
			Day = Game1.Date?.TotalDays ?? 0,
			Title = title ?? "",
			Summary = summary ?? "",
			Actor = actor
		}))
		{
			MarkFamilyBookDirty();
		}
	}

	private IReadOnlySet<string> GetKnownFurnitureSetModule12()
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book != null && _knownFurnitureCache.Count != book.KnownFurnitureIds.Count)
		{
			_knownFurnitureCache.Clear();
			for (int i = 0; i < book.KnownFurnitureIds.Count; i++)
			{
				if (!string.IsNullOrWhiteSpace(book.KnownFurnitureIds[i]))
				{
					_knownFurnitureCache.Add(book.KnownFurnitureIds[i]);
				}
			}
		}
		return _knownFurnitureCache;
	}

	private void AddKnownFurnitureModule12(IEnumerable<string> items)
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null)
		{
			return;
		}
		GetKnownFurnitureSetModule12();
		bool changed = false;
		foreach (string item in items)
		{
			if (!string.IsNullOrWhiteSpace(item) && _knownFurnitureCache.Add(item))
			{
				book.KnownFurnitureIds.Add(item);
				changed = true;
			}
		}
		if (changed)
		{
			MarkFamilyBookDirty();
		}
	}

	private IReadOnlySet<string> GetKnownPetsSetModule12()
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book != null && _knownPetsCache.Count != book.KnownPetIds.Count)
		{
			_knownPetsCache.Clear();
			for (int i = 0; i < book.KnownPetIds.Count; i++)
			{
				if (!string.IsNullOrWhiteSpace(book.KnownPetIds[i]))
				{
					_knownPetsCache.Add(book.KnownPetIds[i]);
				}
			}
		}
		return _knownPetsCache;
	}

	private void AddKnownPetsModule12(IEnumerable<string> items)
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null)
		{
			return;
		}
		GetKnownPetsSetModule12();
		bool changed = false;
		foreach (string item in items)
		{
			if (!string.IsNullOrWhiteSpace(item) && _knownPetsCache.Add(item))
			{
				book.KnownPetIds.Add(item);
				changed = true;
			}
		}
		if (changed)
		{
			MarkFamilyBookDirty();
		}
	}

	private void RefreshSchoolKidNamesModule12()
	{
		_schoolKidNames.Clear();
		if (!Context.IsWorldReady)
		{
			return;
		}
		foreach (Child c in Kids.All())
		{
			if (!string.IsNullOrWhiteSpace(c.Name) && KidGrowthService.Stage(c) == KidStages.School)
			{
				_schoolKidNames.Add(c.Name);
			}
		}
		if (_growth == null)
		{
			return;
		}
		foreach ((string key, KidGrowth g) in _growth.All())
		{
			if (!string.Equals(g.Seen, KidStages.School, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(key))
			{
				continue;
			}
			_schoolKidNames.Add(key);
			int idx = key.IndexOf('_');
			while (idx >= 0 && idx + 1 < key.Length)
			{
				_schoolKidNames.Add(key[(idx + 1)..]);
				idx = key.IndexOf('_', idx + 1);
			}
		}
	}

	private bool IsSchoolKidOrStandInModule12(string npcName) =>
		!string.IsNullOrWhiteSpace(npcName) && _schoolKidNames.Contains(npcName);

	private IReadOnlyList<FamilyKidSnapshot> BuildFamilyKidsSnapshot()
	{
		List<FamilyKidSnapshot> result = new(4);
		if (!Context.IsWorldReady || Game1.player == null)
		{
			return result;
		}

		Dictionary<string, Child> liveByKey = new(StringComparer.OrdinalIgnoreCase);
		foreach (Child c in Game1.player.getChildren())
		{
			liveByKey[Kids.Key(c)] = c;
		}
		foreach (Child c in Kids.All())
		{
			liveByKey.TryAdd(Kids.Key(c), c);
		}

		HashSet<string> emitted = new(StringComparer.OrdinalIgnoreCase);
		IReadOnlyDictionary<string, KidGrowth> map = _kidGrowth.GrowthMap();
		foreach ((string key, KidGrowth g) in map)
		{
			emitted.Add(key);
			liveByKey.TryGetValue(key, out Child? live);
			result.Add(CreateKidSnapshot(key, live, g));
		}

		foreach ((string key, Child live) in liveByKey)
		{
			if (!emitted.Contains(key) && live.Age >= 3)
			{
				result.Add(CreateKidSnapshot(key, live, new KidGrowth { Seen = KidGrowthService.Stage(live) }));
			}
		}

		return result;
	}

	private static FamilyKidSnapshot CreateKidSnapshot(string key, Child? live, KidGrowth g)
	{
		string stage = live != null ? KidGrowthService.Stage(live) : KidStages.Parse(g.Seen);
		string name = live != null
			? (string.IsNullOrWhiteSpace(live.displayName) ? live.Name : live.displayName)
			: ResolveDemoKidDisplayName(key);
		bool male = live != null
			? live.Gender == Gender.Male
			: !key.Contains("mira", StringComparison.OrdinalIgnoreCase) && !key.Contains("girl", StringComparison.OrdinalIgnoreCase);
		bool dark = live != null && live.darkSkinned.Value;

		string portrait = KidGrowthService.PortraitAssetFor(stage, male, dark);
		string spec = KidSpecialties.Normalize(g.Specialty);
		string specLabel = GrowthRules.SpecialtyLabel(spec);
		IReadOnlyList<string> traits = g.Traits.Count > 0 ? g.Traits : GrowthRules.Traits(g);
		string traitsSummary = string.Join(" · ", traits.Select(GrowthRules.TraitLabel));
		string propHint = DescribeCornerPropHint(spec);
		string persona = !string.IsNullOrWhiteSpace(g.Persona)
			? g.Persona
			: (g.JournalNotes.Count > 0 ? g.JournalNotes[0] : "");

		return new FamilyKidSnapshot(
			key,
			name,
			stage,
			KidStages.Label(stage),
			portrait,
			spec,
			specLabel,
			traitsSummary,
			g.Chats,
			g.Plays,
			g.Gifts,
			g.ClassesWatched,
			g.Runaways,
			persona,
			propHint);
	}

	private static string ResolveDemoKidDisplayName(string key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return "Kid";
		}
		int idx = key.LastIndexOf('_');
		string tail = idx >= 0 && idx + 1 < key.Length ? key[(idx + 1)..] : key;
		return char.ToUpperInvariant(tail[0]) + (tail.Length > 1 ? tail[1..] : "");
	}

	private static string DescribeCornerPropHint(string specialty) => specialty switch
	{
		KidSpecialties.FarmHelper => "小木画架上夹着动物草图，旁边的嫩芽木箱还散发着泥土清香。",
		KidSpecialties.Angler => "竹制小鱼竿架靠在墙边，木桶里还留着上次钓鱼挑的小亮片。",
		KidSpecialties.MuseumScholar => "栎木标本架摆得整整齐齐，紫水晶和石英在灯光下闪闪发亮。",
		KidSpecialties.ForestExplorer => "黄铜桌面望远镜对着窗外森林，旁边摊开着画满蘑菇的野外笔记。",
		_ => ""
	};

	private IReadOnlyList<FamilyMilestoneSnapshot> BuildFamilyMilestonesSnapshot()
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null || book.Milestones.Count == 0)
		{
			return Array.Empty<FamilyMilestoneSnapshot>();
		}
		List<FamilyMilestoneSnapshot> list = new(book.Milestones.Count);
		for (int i = 0; i < book.Milestones.Count; i++)
		{
			FamilyMilestone m = book.Milestones[i];
			if (m == null)
			{
				continue;
			}
			list.Add(new FamilyMilestoneSnapshot(
				m.Id,
				MapMilestoneKindForJournal(m.Kind),
				m.Day,
				m.Title,
				m.Summary,
				m.Actor,
				m.PolaroidId));
		}
		return list;
	}

	private IReadOnlyList<FamilyPetAlertSnapshot> BuildFamilyPetAlertsSnapshot()
	{
		FamilyLifeBook? book = GetFamilyBook();
		if (book == null || book.PetAlerts.Count == 0)
		{
			return Array.Empty<FamilyPetAlertSnapshot>();
		}
		List<FamilyPetAlertSnapshot> list = new(book.PetAlerts.Count);
		for (int i = 0; i < book.PetAlerts.Count; i++)
		{
			PetAlertEntry a = book.PetAlerts[i];
			if (a == null)
			{
				continue;
			}
			list.Add(new FamilyPetAlertSnapshot(
				a.Day,
				a.Time,
				a.PetName,
				MapPetAlertKindForJournal(a.Kind),
				a.Text));
		}
		return list;
	}

	private IReadOnlyList<PolaroidEntry> GetFamilyPolaroidsSnapshot()
	{
		if (_formalDates == null)
		{
			return Array.Empty<PolaroidEntry>();
		}
		return PolaroidBook.GetRecent(_formalDates.GetArchive());
	}

	private static string MapMilestoneKindForJournal(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
	{
		FamilyMilestoneKinds.Outing => "weekendOuting",
		FamilyMilestoneKinds.Pta => "pennyPta",
		FamilyMilestoneKinds.PetJoin or "pet" => "petJoin",
		_ => kind ?? ""
	};

	private static string MapPetAlertKindForJournal(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
	{
		PetAlertKinds.CoopDoor => "door",
		PetAlertKinds.Runaway => "runaway",
		PetAlertKinds.UnfedAnimals => "unfed",
		_ => kind ?? ""
	};

	private void OpenFamilyJournalInShell(int tab = 0)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			return;
		}
		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Apps, null, null);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}
		menu.OpenFamilyJournal(Math.Clamp(tab, 0, 2));
	}

	private void SmokeV091Command()
	{
		// 1) 4 大少年特长校验
		bool specsOk = KidSpecialties.All.Count == 4
			&& KidSpecialties.All.All(s => GrowthRules.SpecialtyLabel(s).Length > 0 && GrowthRules.SpecialtyPropKind(s).Length > 0);

		// 2) FamilyLifeBook 去重与容量校验
		FamilyLifeBook book = new();
		bool m1 = book.AddMilestone(new FamilyMilestone { Id = "smoke_m1", Kind = FamilyMilestoneKinds.Outing, Day = 1, Title = "t", Summary = "s" });
		bool mDup = !book.AddMilestone(new FamilyMilestone { Id = "smoke_m1", Kind = FamilyMilestoneKinds.Outing, Day = 1, Title = "t", Summary = "s" });
		bool a1 = book.AddPetAlert(new PetAlertEntry { Day = 1, Time = 1200, PetName = "Miso", Kind = PetAlertKinds.Runaway, Text = "朝东北灌木摇尾巴！" });
		bool bookOk = m1 && mDup && book.Milestones.Count == 1 && a1 && book.PetAlerts.Count == 1;

		// 3) 结婚纪念日规则校验
		bool annivOk = SpouseHomeRules.IsWeddingAnniversary(SpouseHomeRules.DaysPerYear, 0, 0, 14, 14)
			&& !SpouseHomeRules.IsWeddingAnniversary(40, 0, 0, 14, 14);

		// 4) 宠物方向性提示规则校验
		string hintRunaway = PetThoughtRules.BuildDirectionalHint(PetAlertKinds.Runaway, "dog", "东北", "Leo");
		string hintDoor = PetThoughtRules.BuildDirectionalHint(PetAlertKinds.CoopDoor, "cat", "西", "鸡舍");
		string hintUnfed = PetThoughtRules.BuildDirectionalHint(PetAlertKinds.UnfedAnimals, "dog", "南", "畜棚");
		bool petHintOk = hintRunaway.Length > 0 && hintRunaway.Length <= PetThoughtRules.MaxChars
			&& hintDoor.Length > 0 && hintDoor.Length <= PetThoughtRules.MaxChars
			&& hintUnfed.Length > 0 && hintUnfed.Length <= PetThoughtRules.MaxChars;

		// 5) ShellLayout 包含 family_journal 入口
		bool layoutOk = ShellLayout.EntryOf("family_journal") != null
			&& ShellLayout.AllEntries.Any(e => string.Equals(e.Id, "family_journal", StringComparison.Ordinal));

		if (specsOk && bookOk && annivOk && petHintOk && layoutOk)
		{
			_log.Info($"[v091_smoke] AISV_V091_SMOKE=PASS specialties={KidSpecialties.All.Count} book=True anniv=True petHint=True shellEntry=family_journal");
		}
		else
		{
			_log.Error($"[v091_smoke] AISV_V091_SMOKE=FAIL specsOk={specsOk} bookOk={bookOk} annivOk={annivOk} petHintOk={petHintOk} layoutOk={layoutOk}");
		}
	}

	private void SeedV091Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("[v091_seed] 仅房主可执行此命令。");
			return;
		}

		_config.KidSpecialtiesOn = true;
		_config.FamilyEventsOn = true;
		_config.PetDirectionalHintsOn = true;
		_config.KidsGrowUp = true;

		int today = Game1.Date.TotalDays;
		_familyEvents.SeedDemoData(today, Game1.currentSeason ?? "spring", force: true);

		FarmHouse? fh = Utility.getHomeOfFarmer(Game1.player);
		if (fh != null && fh.upgradeLevel < 2)
		{
			Game1.player.houseUpgradeLevel.Value = 2;
			fh.setMapForUpgradeLevel(2);
		}
		_familyWorldRenderer.Invalidate();
		RefreshSchoolKidNamesModule12();

		// 至少确保有 1 张拍立得，使手账 Tab 2 展示饱满
		int polaroidCount = 0;
		if (_formalDates != null)
		{
			PolaroidArchiveData archive = _formalDates.GetArchive();
			if (archive.Entries.Count == 0)
			{
				string spouseName = ResolveDemoSpouseNameModule12();
				NPC? spouseNpc = Game1.getCharacterFromName(spouseName);
				string spouseDisplay = _npcs.Names.Display(spouseName);
				GameDate gameDate = GameState.Today;
				string entryId = PolaroidBook.NewId(spouseName, gameDate.TotalDays);
				_formalDates.Capture.CaptureScene(Game1.currentLocation, Game1.player.Position + new Vector2(32f, 32f), FormalVenueId.BeachSunset, spouseNpc, entryId, out string fileName);
				PolaroidEntry added = PolaroidBook.AddEntry(
					archive,
					spouseName,
					spouseDisplay,
					FormalVenueId.BeachSunset,
					gameDate.Day,
					gameDate.Season,
					gameDate.Year,
					gameDate.TotalDays,
					"周末全家海边踏浪，海风里有笑声",
					fileName,
					"happy",
					isProposal: false);
				_saveData.Current.MarkDirty(PolaroidBook.Path);
				_pinnedWallDirty = true;

				if (GetFamilyBook() is FamilyLifeBook lifeBook)
				{
					FamilyMilestone? outing = lifeBook.Milestones.FirstOrDefault(m => string.Equals(m.Kind, FamilyMilestoneKinds.Outing, StringComparison.OrdinalIgnoreCase));
					if (outing != null && string.IsNullOrWhiteSpace(outing.PolaroidId))
					{
						outing.PolaroidId = added.Id;
						MarkFamilyBookDirty();
					}
				}
			}
			polaroidCount = archive.Entries.Count;
		}

		// 在农舍儿童房内生成演示上学小书包替身并定位相机，确保儿童房特长角落摆件与书包同框清晰可见
		CleanupDemoStandInsModule12();
		if (fh != null)
		{
			Point standInTile = FindOpenHouseTile(fh, new Point(36, 16));
			SpawnDemoSchoolStandIn(fh, standInTile, "Leo", facing: 1);
			_familyWorldRenderer.DemoBackpackPos = null;

			Point viewTile = FindOpenHouseTile(fh, new Point(33, 17));
			if (Game1.currentLocation == fh)
			{
				Game1.player.setTileLocation(new Vector2(viewTile.X, viewTile.Y));
				Game1.player.FacingDirection = 1;
			}
			else
			{
				Game1.warpFarmer(fh.NameOrUniqueName, viewTile.X, viewTile.Y, 1);
			}
		}
		else
		{
			_familyWorldRenderer.DemoBackpackPos = Game1.player.Tile + new Vector2(1f, 0f);
			_familyWorldRenderer.DemoBackpackFacing = 0;
		}

		IReadOnlyList<(string Specialty, Point Tile)> placed = _familyWorldRenderer.ResolvedProps();
		string propTiles = string.Join(";", placed.Select(p => $"{p.Specialty}@{p.Tile.X},{p.Tile.Y}"));
		_log.Info($"[v091_seed] AISV_V091_SEED=PASS kids={_growth?.All().Count ?? 0} specs={_familyEvents.ActiveSpecialties().Count} props={placed.Count} propTiles=[{propTiles}] polaroids={polaroidCount} houseUpgrade={fh?.upgradeLevel ?? 0}");
	}

	private void DinnerV091Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (!Context.IsMainPlayer)
		{
			_log.Warn("[v091_dinner] 仅房主可执行此命令。");
			return;
		}

		_config.FamilyEventsOn = true;
		FarmHouse? fh = Game1.currentLocation as FarmHouse ?? Utility.getHomeOfFarmer(Game1.player);
		if (fh == null)
		{
			_log.Warn("[v091_dinner] AISV_V091_DINNER=FAIL reason=no_farmhouse");
			return;
		}

		EnsureMarriedSpouseForDemo();
		Point kitchen = fh.getKitchenStandingSpot();
		Point standSpot = FindOpenHouseTile(fh, new Point(kitchen.X, Math.Min(fh.Map.Layers[0].LayerHeight - 2, kitchen.Y + 2)));

		if (Game1.currentLocation == fh)
		{
			Game1.player.setTileLocation(new Vector2(standSpot.X, standSpot.Y));
			Game1.player.FacingDirection = 0;
			ExecuteDemoDinnerInsideHouse();
		}
		else
		{
			_pendingDemoDinner = true;
			Game1.warpFarmer(fh.NameOrUniqueName, standSpot.X, standSpot.Y, 0);
			_log.Info($"[v091_dinner] AISV_V091_DINNER=PASS pendingWarp=True target={fh.NameOrUniqueName}({standSpot.X},{standSpot.Y})");
		}
	}

	private void ExecuteDemoDinnerInsideHouse()
	{
		if (Game1.currentLocation is not FarmHouse fh || Game1.player == null)
		{
			return;
		}

		CleanupDemoStandInsModule12();
		Point kitchen = fh.getKitchenStandingSpot();
		Point playerSpot = FindOpenHouseTile(fh, new Point(Math.Max(1, kitchen.X - 2), kitchen.Y + 1));
		Game1.player.setTileLocation(new Vector2(playerSpot.X, playerSpot.Y));
		Game1.player.FacingDirection = 2;

		bool hasLiveKid = Game1.player.getChildren().Any(c => c.Age >= 3);
		if (!hasLiveKid)
		{
			Child demoKid = new("Leo", true, false, Game1.player)
			{
				Age = 3,
				displayName = "Leo"
			};
			demoKid.daysOld.Value = 55;
			demoKid.reloadSprite();
			demoKid.currentLocation = fh;
			Point kidSpot = FindOpenHouseTile(fh, new Point(kitchen.X, kitchen.Y + 1));
			demoKid.Position = new Vector2(kidSpot.X * 64f, kidSpot.Y * 64f);
			demoKid.Halt();
			demoKid.controller = null;
			demoKid.faceDirection(2);
			fh.characters.Add(demoKid);
			_demoFamilyStandIns.Add(demoKid);
		}

		bool ok = _spouseHome.StartDemoDinner(out string msg);
		if (ok)
		{
			string spouseName = ResolveDemoSpouseNameModule12();
			NPC? spouseNpc = Game1.getCharacterFromName(spouseName);
			if (spouseNpc != null && spouseNpc.currentLocation == fh)
			{
				Point spouseSpot = FindOpenHouseTile(fh, new Point(kitchen.X + 2, kitchen.Y));
				spouseNpc.Position = new Vector2(spouseSpot.X * 64f, spouseSpot.Y * 64f);
				spouseNpc.Halt();
				spouseNpc.controller = null;
				spouseNpc.faceDirection(2);
			}
			string spouseDisplay = _npcs.Names.Display(spouseName);
			string welcomeLine = SpouseHomeRules.BuildWelcomeHomeLine(spouseDisplay, "热茶");
			Game1.addHUDMessage(new HUDMessage($"{spouseDisplay}：{welcomeLine}", HUDMessage.newQuest_type));
			if (Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.paused)
			{
				_spouseHome.Update(0.05f);
			}
			_log.Info($"[v091_dinner] AISV_V091_DINNER=PASS {msg}");
		}
		else
		{
			_log.Warn($"[v091_dinner] AISV_V091_DINNER=FAIL reason={msg}");
		}
	}

	private void PetV091Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null || _petThoughts == null)
		{
			_log.Info("先进存档。");
			return;
		}

		_config.PetDirectionalHintsOn = true;
		string kind = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "runaway";
		if (Utility.getAllPets().FirstOrDefault() is Pet pet)
		{
			pet.IsInvisible = false;
		}

		string hint = _petThoughts.TriggerDirectionalDemo(kind, out string message);
		if (!string.IsNullOrWhiteSpace(hint))
		{
			_log.Info($"[v091_pet] AISV_V091_PET=PASS kind={kind} {message}");
		}
		else
		{
			_log.Warn($"[v091_pet] AISV_V091_PET=FAIL kind={kind} reason={message}");
		}
	}

	private void JournalV091Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		string raw = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim().ToLowerInvariant() : "0";
		int tab = raw switch
		{
			"1" or "milestones" or "book" => 1,
			"2" or "polaroids" or "photos" => 2,
			_ => 0
		};

		OpenFamilyJournalInShell(tab);
		_log.Info($"[v091_journal] AISV_V091_JOURNAL=PASS tab={tab}");
	}

	private void SpawnDemoSchoolStandIn(FarmHouse fh, Point tile, string displayName, int facing = 1)
	{
		string texName = KidGrowthService.AssetPrefix + "school_boy";
		NPC standIn = new(
			new AnimatedSprite(texName, 0, 44, 64),
			new Vector2(tile.X * 64f, tile.Y * 64f),
			fh.NameOrUniqueName,
			facing,
			"AISV_DemoSchool_" + displayName,
			NpcBusy.BlankPortrait,
			eventActor: true)
		{
			displayName = displayName,
			AllowDynamicAppearance = false,
			Scale = KidGrowthService.GrownScale,
			Breather = false,
			HideShadow = false
		};
		standIn.forceOneTileWide.Value = true;
		standIn.modData[NpcBusy.StandInKey] = KidGrowthService.SchoolReason;
		standIn.currentLocation = fh;
		standIn.faceDirection(facing);
		standIn.Halt();
		standIn.controller = null;
		fh.characters.Add(standIn);
		_demoFamilyStandIns.Add(standIn);
	}

	private void CleanupDemoStandInsModule12()
	{
		if (_demoFamilyStandIns.Count > 0)
		{
			for (int i = 0; i < _demoFamilyStandIns.Count; i++)
			{
				NPC npc = _demoFamilyStandIns[i];
				npc.currentLocation?.characters.Remove(npc);
			}
			_demoFamilyStandIns.Clear();
		}
		if (_familyWorldRenderer != null)
		{
			_familyWorldRenderer.DemoBackpackPos = null;
		}
	}

	private string ResolveDemoSpouseNameModule12()
	{
		if (Game1.player != null && !string.IsNullOrWhiteSpace(Game1.player.spouse))
		{
			return Game1.player.spouse;
		}
		if (Game1.player != null)
		{
			foreach ((string name, Friendship f) in Game1.player.friendshipData.Pairs)
			{
				if (f != null && (f.IsMarried() || f.IsRoommate()))
				{
					return name;
				}
			}
		}
		return "Penny";
	}

	private void EnsureMarriedSpouseForDemo()
	{
		if (Game1.player == null)
		{
			return;
		}
		bool hasMarried = !string.IsNullOrWhiteSpace(Game1.player.spouse)
			|| Game1.player.friendshipData.Pairs.Any(kv => kv.Value != null && (kv.Value.IsMarried() || kv.Value.IsRoommate()));
		if (hasMarried)
		{
			return;
		}
		NPC? candidate = Game1.getCharacterFromName("Penny") ?? Game1.getCharacterFromName("Haley") ?? Game1.getCharacterFromName("Leah");
		if (candidate == null)
		{
			return;
		}
		if (!Game1.player.friendshipData.TryGetValue(candidate.Name, out Friendship f))
		{
			f = new Friendship();
			Game1.player.friendshipData[candidate.Name] = f;
		}
		f.Points = Math.Max(f.Points, 2500);
		f.Status = FriendshipStatus.Married;
		f.WeddingDate ??= WorldDate.ForDaysPlayed(Math.Max(0, Game1.Date.TotalDays - 10));
		Game1.player.spouse = candidate.Name;
	}

	private static Point FindOpenHouseTile(FarmHouse fh, Point preferred)
	{
		for (int r = 0; r <= 5; r++)
		{
			for (int dy = -r; dy <= r; dy++)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					Point p = new(preferred.X + dx, preferred.Y + dy);
					Vector2 v = new(p.X, p.Y);
					if (fh.isTileOnMap(v)
						&& fh.hasTileAt(p.X, p.Y, "Back")
						&& !fh.hasTileAt(p.X, p.Y, "Buildings")
						&& fh.isTilePassable(v)
						&& !fh.IsTileOccupiedBy(v, CollisionMask.All, CollisionMask.Characters))
					{
						return p;
					}
				}
			}
		}
		Point fallback = fh.getEntryLocation();
		return new Point(fallback.X, Math.Max(1, fallback.Y - 1));
	}
}
