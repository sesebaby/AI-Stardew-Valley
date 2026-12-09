using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AISV.Core.Companions;
using AISV.Core.Diagnostics;
using AISV.Core.Family;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Companions;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using SObject = StardewValley.Object;

namespace AISV.Game.Family;

/// <summary>
/// 家庭日常事件服务（v0.9.1）：
/// 1) 少年特长每日/每周回馈（农耕小能手、小小钓鱼佬、博物馆学霸、森林探险家）；
/// 2) 晴朗周末全家出游邀约与成长记录；
/// 3) 佩妮每季一次的家庭学校家访（通过 ScheduleOverlayService 低优先级让路排程）；
/// 4) 为实机与测试提供确定性的演示数据注入（SeedDemoData）。
/// </summary>
public sealed class FamilyEventsService
{
	public const string PtaOwner = "family_pta";

	private static readonly string[] OutingSpots =
	{
		"沙滩木栈道",
		"秘密森林林荫道",
		"镇广场喷泉边",
		"深山湖畔"
	};

	private static readonly string[] ScholarMinerals = { "(O)80", "(O)66", "(O)535" };

	private readonly Func<DocumentStore?> _store;
	private readonly KidGrowthService _kidGrowth;
	private readonly GrowthBook _growth;
	private readonly ScheduleOverlayService? _schedules;
	private readonly Func<bool> _specialtiesOn;
	private readonly Func<bool> _eventsOn;
	private readonly ILog _log;
	private readonly List<string> _cachedActiveSpecs = new(4);
	private int _cachedActiveSpecsMask = -1;
	private int _specsVersion;

	public FamilyEventsService(
		Func<DocumentStore?> store,
		KidGrowthService kidGrowth,
		GrowthBook growth,
		ScheduleOverlayService? schedules,
		Func<bool> specialtiesOn,
		Func<bool> eventsOn,
		ILog log)
	{
		_store = store;
		_kidGrowth = kidGrowth;
		_growth = growth;
		_schedules = schedules;
		_specialtiesOn = specialtiesOn;
		_eventsOn = eventsOn;
		_log = log;

		ScheduleOverlayService.Yielding.Add(PtaOwner);
		_kidGrowth.OnSpecialtyAssigned += HandleSpecialtyAssigned;
		_kidGrowth.PtaPromptHint = RecentPtaSummary;
		if (_schedules != null)
		{
			_schedules.Closed += OnScheduleOverlayClosed;
		}
	}

	public int SpecsVersion => _specsVersion;

	public Func<string, string> Display { get; set; } = n => n;

	public Action<string, string, string>? OnFamilyOuting { get; set; }

	public Action<string>? OnHudHint { get; set; }

	public FamilyLifeBook? Book => _store()?.Get(FamilyLifeBook.Path, FamilyLifeBook.Doc);

	/// <summary>零分配返回当前激活少年特长的 4 位掩码（bit0=FarmHelper, bit1=Angler, bit2=MuseumScholar, bit3=ForestExplorer）。</summary>
	public int ActiveSpecialtiesBitmask()
	{
		IReadOnlyDictionary<string, KidGrowth> all = _growth.All();
		if (all.Count == 0)
		{
			return 0;
		}
		int mask = 0;
		if (all is Dictionary<string, KidGrowth> dict)
		{
			foreach (KeyValuePair<string, KidGrowth> kv in dict)
			{
				mask |= SpecialtyBit(kv.Value.Specialty);
				if (mask == 15)
				{
					break;
				}
			}
			return mask;
		}
		foreach (KidGrowth g in all.Values)
		{
			mask |= SpecialtyBit(g.Specialty);
			if (mask == 15)
			{
				break;
			}
		}
		return mask;
	}

	/// <summary>返回当前已激活的少年特长列表（去重并按掩码缓存，稳态零分配，用于儿童房道具绘制）。</summary>
	public IReadOnlyList<string> ActiveSpecialties()
	{
		int mask = ActiveSpecialtiesBitmask();
		if (mask == 0)
		{
			return Array.Empty<string>();
		}
		if (mask != _cachedActiveSpecsMask)
		{
			_cachedActiveSpecs.Clear();
			if ((mask & 1) != 0) _cachedActiveSpecs.Add(KidSpecialties.FarmHelper);
			if ((mask & 2) != 0) _cachedActiveSpecs.Add(KidSpecialties.Angler);
			if ((mask & 4) != 0) _cachedActiveSpecs.Add(KidSpecialties.MuseumScholar);
			if ((mask & 8) != 0) _cachedActiveSpecs.Add(KidSpecialties.ForestExplorer);
			_cachedActiveSpecsMask = mask;
		}
		return _cachedActiveSpecs;
	}

	private static int SpecialtyBit(string? specialty)
	{
		if (string.IsNullOrWhiteSpace(specialty))
		{
			return 0;
		}
		ReadOnlySpan<char> span = specialty.AsSpan().Trim();
		if (span.Equals(KidSpecialties.FarmHelper.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 1;
		}
		if (span.Equals(KidSpecialties.Angler.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 2;
		}
		if (span.Equals(KidSpecialties.MuseumScholar.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 4;
		}
		if (span.Equals(KidSpecialties.ForestExplorer.AsSpan(), StringComparison.OrdinalIgnoreCase))
		{
			return 8;
		}
		return 0;
	}

	public void OnSaveLoaded()
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady)
		{
			return;
		}
		_specsVersion++;
		_cachedActiveSpecsMask = -1;
		_kidGrowth.OnSaveLoaded();
		if (_specialtiesOn())
		{
			RecordMissingSpecialtyMilestones(Game1.Date?.TotalDays ?? 0);
		}
	}

	public void OnDayStarted()
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady || Game1.player == null)
		{
			return;
		}
		_specsVersion++;
		_cachedActiveSpecsMask = -1;
		int today = Game1.Date.TotalDays;
		string season = Game1.currentSeason ?? "spring";
		if (_specialtiesOn())
		{
			RecordMissingSpecialtyMilestones(today);
			ApplyTeenSpecialtyPerks(today, season);
		}
		if (_eventsOn())
		{
			TryTriggerWeekendOuting(today, season);
			TryScheduleSeasonalPennyPta(today, season);
		}
	}

	/// <summary>向佩妮对话提示词补充最近一次家访结论。</summary>
	public string RecentPtaSummary()
	{
		FamilyLifeBook? book = Book;
		if (book == null)
		{
			return "";
		}
		FamilyMilestone? latestPta = book.Milestones.FirstOrDefault(m => string.Equals(m.Kind, FamilyMilestoneKinds.Pta, StringComparison.OrdinalIgnoreCase));
		return latestPta == null ? "" : $"{latestPta.Title}：{latestPta.Summary}";
	}

	/// <summary>为实机截图与验收注入至少 2 名不同阶段/性子孩子、特长、周末出游与佩妮家访记录。</summary>
	public void SeedDemoData(int today, string season, bool force)
	{
		if (!Context.IsMainPlayer)
		{
			return;
		}
		DocumentStore? store = _store();
		FamilyLifeBook? lifeBook = Book;
		if (store == null || lifeBook == null)
		{
			return;
		}
		string cleanSeason = string.IsNullOrWhiteSpace(season) ? "spring" : season.Trim().ToLowerInvariant();
		string seasonTag = $"Y{Math.Max(1, Game1.year)}_{cleanSeason}";
		IReadOnlyDictionary<string, KidGrowth> existing = _growth.All();

		if (force || existing.Count < 2)
		{
			KidGrowth? leo = _growth.Get("demo_school_leo");
			if (leo != null && (force || leo.Seen == KidStages.Toddler))
			{
				leo.Seen = KidStages.School;
				leo.Since = Math.Max(1, today - 14);
				leo.Chats = Math.Max(leo.Chats, 9);
				leo.Plays = Math.Max(leo.Plays, 6);
				leo.Classes = Math.Max(leo.Classes, 8);
				leo.ClassesWatched = Math.Max(leo.ClassesWatched, 3);
				leo.Traits = new List<string> { "curious", "lively" };
				leo.Specialty = KidSpecialties.None;
				leo.LastOutingDay = today;
				leo.OutingCount = Math.Max(1, leo.OutingCount);
				leo.LastPtaSeason = seasonTag;
				leo.PtaCount = Math.Max(1, leo.PtaCount);
				leo.Persona = "总是背着小书包去佩妮老师那儿上课，下课后最爱追问博物馆里化石的故事。";
				AddJournalNote(leo, $"第{today}天：佩妮老师表扬了我的自然观察笔记。");
			}

			KidGrowth? mira = _growth.Get("demo_teen_mira");
			if (mira != null && (force || mira.Seen != KidStages.Teen || string.IsNullOrEmpty(mira.Specialty)))
			{
				mira.Seen = KidStages.Teen;
				mira.Since = Math.Max(1, today - 30);
				mira.Chats = Math.Max(mira.Chats, 6);
				mira.Runaways = Math.Max(mira.Runaways, 4);
				mira.FoundSlow = Math.Max(mira.FoundSlow, 2);
				mira.Traits = new List<string> { "independent", "mischievous" };
				mira.Specialty = KidSpecialties.ForestExplorer;
				mira.SpecialtyDay = Math.Max(1, today - 5);
				mira.LastOutingDay = today;
				mira.OutingCount = Math.Max(2, mira.OutingCount);
				mira.LastPtaSeason = seasonTag;
				mira.PtaCount = Math.Max(1, mira.PtaCount);
				mira.Persona = "个子长高了，房间角落摆着黄铜望远镜和手绘菌类图鉴，最爱往森林深处跑。";
				AddJournalNote(mira, $"第{today}天[forest_explorer]：在秘密森林石阶旁采到一丛鸡油菌。");
			}

			KidGrowth? noah = _growth.Get("demo_teen_noah");
			if (noah != null && (force || string.IsNullOrEmpty(noah.Specialty)))
			{
				noah.Seen = KidStages.Teen;
				noah.Since = Math.Max(1, today - 28);
				noah.Chats = Math.Max(noah.Chats, 10);
				noah.Traits = new List<string> { "quiet", "clingy" };
				noah.Specialty = KidSpecialties.Angler;
				noah.SpecialtyDay = Math.Max(1, today - 4);
				noah.LastOutingDay = today;
				noah.OutingCount = Math.Max(1, noah.OutingCount);
				noah.LastPtaSeason = seasonTag;
				noah.PtaCount = Math.Max(1, noah.PtaCount);
				noah.Persona = "性子文静，喜欢在清晨提着小竹竿和水桶去溪边守候鱼汛。";
				AddJournalNote(noah, $"第{today}天[angler]：清晨在镇河边收获了一条活蹦乱跳的鳟鱼。");
			}
		}

		foreach (Child kid in Kids.All().Where(c => c.Age >= 3))
		{
			KidGrowth? g = _growth.Get(Kids.Key(kid));
			if (g == null)
			{
				continue;
			}
			if (KidGrowthService.Stage(kid) == KidStages.Teen && string.IsNullOrEmpty(g.Specialty))
			{
				g.Specialty = GrowthRules.SelectSpecialty(g);
				g.SpecialtyDay = today;
			}
			if (g.LastOutingDay < 0)
			{
				g.LastOutingDay = today;
				g.OutingCount = Math.Max(1, g.OutingCount);
			}
			if (string.IsNullOrEmpty(g.LastPtaSeason))
			{
				g.LastPtaSeason = seasonTag;
				g.PtaCount = Math.Max(1, g.PtaCount);
			}
		}
		_growth.Save();

		bool dirty = false;
		dirty |= lifeBook.AddMilestone(new FamilyMilestone
		{
			Id = $"demo:specialty:{today}",
			Kind = FamilyMilestoneKinds.Specialty,
			Day = today,
			Title = Tr.Get("family.milestone.specialtyTitle", "少年特长确立"),
			Summary = Tr.Get("family.milestone.specialtySummary", "家里的孩子已经养成了自己的兴趣特长，儿童房里也摆上了专属纪念小物。"),
			Actor = "Mira"
		});
		dirty |= lifeBook.AddMilestone(new FamilyMilestone
		{
			Id = $"demo:outing:{today}",
			Kind = FamilyMilestoneKinds.Outing,
			Day = today,
			Title = Tr.Get("family.milestone.outingTitle", "晴朗周末全家出游"),
			Summary = Tr.Get("family.milestone.outingSummary", "趁着周末好天气，全家一起去沙滩木栈道晒太阳捡贝壳，孩子们一路笑个不停。"),
			Actor = "Leo、Mira"
		});
		dirty |= lifeBook.AddMilestone(new FamilyMilestone
		{
			Id = $"demo:pta:{seasonTag}",
			Kind = FamilyMilestoneKinds.Pta,
			Day = today,
			Title = Tr.Get("family.milestone.ptaTitle", "佩妮老师季度家访"),
			Summary = Tr.Get("family.milestone.ptaSummary", "佩妮老师下午到访农舍，夸奖了孩子们的课堂专注度，并一起规划了本季阅读与户外观察小目标。"),
			Actor = "Penny"
		});
		if (dirty)
		{
			store.MarkDirty(FamilyLifeBook.Path);
		}
		_specsVersion++;
		_cachedActiveSpecsMask = -1;
	}

	private void HandleSpecialtyAssigned(Child kid, KidGrowth g)
	{
		if (!Context.IsMainPlayer || !_specialtiesOn())
		{
			return;
		}
		_specsVersion++;
		_cachedActiveSpecsMask = -1;
		int today = Game1.Date?.TotalDays ?? 0;
		string key = Kids.Key(kid);
		string displayName = string.IsNullOrWhiteSpace(kid.displayName) ? kid.Name : kid.displayName;
		RecordSpecialtyMilestone(key, displayName, g.Specialty, today);
	}

	private void RecordMissingSpecialtyMilestones(int today)
	{
		foreach ((string key, KidGrowth g) in _growth.All())
		{
			string spec = KidSpecialties.Normalize(g.Specialty);
			if (spec.Length == 0)
			{
				continue;
			}
			Child? real = Kids.Find(key);
			string actor = real != null && !string.IsNullOrWhiteSpace(real.displayName) ? real.displayName : key;
			RecordSpecialtyMilestone(key, actor, spec, g.SpecialtyDay >= 0 ? g.SpecialtyDay : today);
		}
	}

	private void RecordSpecialtyMilestone(string key, string actor, string specialty, int day)
	{
		FamilyLifeBook? book = Book;
		DocumentStore? store = _store();
		string norm = KidSpecialties.Normalize(specialty);
		if (book == null || store == null || norm.Length == 0)
		{
			return;
		}
		string label = GrowthRules.SpecialtyLabel(norm);
		if (book.AddMilestone(new FamilyMilestone
		{
			Id = $"specialty:{key}:{norm}",
			Kind = FamilyMilestoneKinds.Specialty,
			Day = day,
			Title = Tr.Get("family.specialty.milestoneTitle", "{{kid}}解锁了特长：{{spec}}", ("kid", actor), ("spec", label)),
			Summary = Tr.Get("family.specialty.milestoneSummary", "{{kid}}逐渐展现出了“{{spec}}”的天赋，儿童房里添置了新的小角落。", ("kid", actor), ("spec", label)),
			Actor = actor
		}))
		{
			store.MarkDirty(FamilyLifeBook.Path);
		}
	}

	private void ApplyTeenSpecialtyPerks(int today, string season)
	{
		if (Game1.player == null)
		{
			return;
		}
		bool isSunnyWeekend = GrowthRules.TeenOutingDay(Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth))
			&& !Game1.isRaining && !Game1.isSnowing && !Utility.isFestivalDay();

		foreach (Child kid in Game1.player.getChildren().Where(c => c.Age >= 3 && KidGrowthService.Stage(c) == KidStages.Teen))
		{
			string key = Kids.Key(kid);
			KidGrowth? g = _growth.Find(key);
			if (g == null)
			{
				continue;
			}
			string spec = KidSpecialties.Normalize(g.Specialty);
			if (spec.Length == 0)
			{
				continue;
			}
			Farmer receiver = Kids.Parent(kid);
			if (!receiver.IsLocalPlayer || kid.idOfParent.Value != receiver.UniqueMultiplayerID)
			{
				continue;
			}
			string kidName = string.IsNullOrWhiteSpace(kid.displayName) ? kid.Name : kid.displayName;

			switch (spec)
			{
				case KidSpecialties.FarmHelper:
					RunFarmHelperPerk(kidName, receiver, g, today);
					break;
				case KidSpecialties.Angler:
					if (isSunnyWeekend)
					{
						RunAnglerPerk(key, kidName, receiver, g, today);
					}
					break;
				case KidSpecialties.MuseumScholar:
					RunScholarPerk(key, kidName, receiver, g, today);
					break;
				case KidSpecialties.ForestExplorer:
					RunExplorerPerk(kidName, receiver, g, season, today);
					break;
			}
		}
	}

	private void RunFarmHelperPerk(string kidName, Farmer receiver, KidGrowth g, int today)
	{
		Farm? farm = Game1.getFarm();
		if (farm == null)
		{
			return;
		}
		int collected = 0;
		foreach (GameLocation loc in FarmChoreExecutor.AnimalHouses().Cast<GameLocation>().Append(farm))
		{
			foreach (Vector2 tile in loc.objects.Keys.ToList())
			{
				if (collected >= 3)
				{
					break;
				}
				if (loc.objects.TryGetValue(tile, out SObject obj) && obj.IsSpawnedObject && IsAnimalProduce(obj))
				{
					loc.objects.Remove(tile);
					obj.IsSpawnedObject = false;
					GiveItem(receiver, obj);
					collected++;
				}
			}
		}

		int repaired = 0;
		foreach (SObject obj in farm.objects.Values)
		{
			if (repaired >= 5)
			{
				break;
			}
			if (obj is Fence fence && fence.health.Value < fence.maxHealth.Value)
			{
				fence.repair();
				repaired++;
			}
		}

		if (DaysSinceTag(g, "farm_helper", today) >= 7)
		{
			string note = collected > 0 || repaired > 0
				? $"第{today}天[farm_helper]：{kidName}清晨帮忙收齐了 {collected} 份畜棚产出，还检查修好了 {repaired} 节围栏。"
				: $"第{today}天[farm_helper]：{kidName}清晨把鸡舍和牧场围栏巡了一遍，一切井井有条。";
			AddJournalNote(g, note);
			_growth.Save();
			ShowHud(Tr.Get("family.perk.farmHelper", "{{kid}}一早帮你打理了牧场，还收拾好了畜棚产出！", ("kid", kidName)));
		}
		else if (collected > 0)
		{
			ShowHud(Tr.Get("family.perk.farmHelperShort", "{{kid}}顺手帮你收了 {{count}} 份畜棚产出放进背包。", ("kid", kidName), ("count", collected)));
		}
	}

	private void RunAnglerPerk(string key, string kidName, Farmer receiver, KidGrowth g, int today)
	{
		if (DaysSinceTag(g, "angler", today) < 1)
		{
			return;
		}
		int fishNum = 136 + Math.Abs((today + key.GetHashCode(StringComparison.Ordinal)) % 10);
		string itemId = "(O)" + fishNum.ToString(CultureInfo.InvariantCulture);
		Item? fish = ItemRegistry.Create(itemId, 1, allowNull: true);
		if (fish == null)
		{
			return;
		}
		GiveItem(receiver, fish);
		AddJournalNote(g, $"第{today}天[angler]：晴朗周末在溪边甩竿，带回了一条新鲜的{fish.DisplayName}。");
		_growth.Save();
		ShowHud(Tr.Get("family.perk.angler", "周末晴好！{{kid}}早起钓鱼给你带回了一条{{item}}。", ("kid", kidName), ("item", fish.DisplayName)));
	}

	private void RunScholarPerk(string key, string kidName, Farmer receiver, KidGrowth g, int today)
	{
		if (DaysSinceTag(g, "museum_scholar", today) < 7)
		{
			return;
		}
		string itemId = ScholarMinerals[Math.Abs((today / 7 + key.GetHashCode(StringComparison.Ordinal)) % ScholarMinerals.Length)];
		Item? mineral = ItemRegistry.Create(itemId, 1, allowNull: true);
		if (mineral == null)
		{
			return;
		}
		GiveItem(receiver, mineral);
		AddJournalNote(g, $"第{today}天[museum_scholar]：比对博物馆标本图谱时多带回了一块{mineral.DisplayName}，记了两页观察笔记。");
		_growth.Save();
		ShowHud(Tr.Get("family.perk.scholar", "{{kid}}整理完学习笔记，送给你一块{{item}}做纪念。", ("kid", kidName), ("item", mineral.DisplayName)));
	}

	private void RunExplorerPerk(string kidName, Farmer receiver, KidGrowth g, string season, int today)
	{
		if (DaysSinceTag(g, "forest_explorer", today) < 7)
		{
			return;
		}
		string itemId = season.ToLowerInvariant() switch
		{
			"spring" => "(O)257",
			"fall" => "(O)281",
			_ => "(O)404"
		};
		Item? forage = ItemRegistry.Create(itemId, 1, allowNull: true);
		if (forage == null)
		{
			return;
		}
		GiveItem(receiver, forage);
		AddJournalNote(g, $"第{today}天[forest_explorer]：沿秘密森林小径探险，在苔藓石旁采到一朵{forage.DisplayName}。");
		_growth.Save();
		ShowHud(Tr.Get("family.perk.explorer", "{{kid}}从林子里探险回来，给你带了一朵{{item}}！", ("kid", kidName), ("item", forage.DisplayName)));
	}

	private void TryTriggerWeekendOuting(int today, string season)
	{
		if (!GrowthRules.TeenOutingDay(Game1.shortDayNameFromDayOfSeason(Game1.dayOfMonth))
			|| Game1.isRaining || Game1.isSnowing || Utility.isFestivalDay())
		{
			return;
		}
		List<Child> kids = Game1.player.getChildren().Where(c => c.Age >= 3).ToList();
		if (kids.Count == 0)
		{
			return;
		}
		foreach (Child kid in kids)
		{
			KidGrowth? existing = _growth.Find(Kids.Key(kid));
			if (existing != null && existing.LastOutingDay == today)
			{
				return;
			}
		}

		string spot = OutingSpots[Math.Abs((today / 7 + season.GetHashCode(StringComparison.Ordinal)) % OutingSpots.Length)];
		string actors = string.Join("、", kids.Select(k => string.IsNullOrWhiteSpace(k.displayName) ? k.Name : k.displayName));
		foreach (Child kid in kids)
		{
			if (_growth.Get(Kids.Key(kid)) is KidGrowth g)
			{
				g.LastOutingDay = today;
				g.OutingCount++;
				AddJournalNote(g, $"第{today}天：晴朗周末，全家一起去{spot}散步郊游。");
			}
		}
		_growth.Save();

		FamilyLifeBook? book = Book;
		DocumentStore? store = _store();
		string title = Tr.Get("family.outing.title", "周末全家出游：{{spot}}", ("spot", spot));
		string summary = Tr.Get("family.outing.summary", "晴朗的周末，带着{{kids}}一起去了{{spot}}散心，留下了满满笑声。", ("kids", actors), ("spot", spot));
		if (book != null && store != null && book.AddMilestone(new FamilyMilestone
		{
			Id = $"outing:{today}",
			Kind = FamilyMilestoneKinds.Outing,
			Day = today,
			Title = title,
			Summary = summary,
			Actor = actors
		}))
		{
			store.MarkDirty(FamilyLifeBook.Path);
		}
		OnFamilyOuting?.Invoke(actors, title, summary);
		ShowHud(Tr.Get("family.outing.hud", "周末放晴啦！{{kids}}兴高采烈地准备全家一起去{{spot}}郊游。", ("kids", actors), ("spot", spot)));
	}

	private void TryScheduleSeasonalPennyPta(int today, string season)
	{
		if (Utility.isFestivalDay())
		{
			return;
		}
		List<Child> schoolOrTeen = Game1.player.getChildren()
			.Where(c => c.Age >= 3 && KidGrowthService.Stage(c) is KidStages.School or KidStages.Teen)
			.ToList();
		if (schoolOrTeen.Count == 0)
		{
			return;
		}
		string seasonKey = $"Y{Math.Max(1, Game1.year)}_{season}";
		bool needsPta = false;
		foreach (Child kid in schoolOrTeen)
		{
			KidGrowth? g = _growth.Find(Kids.Key(kid));
			if (g == null || !string.Equals(g.LastPtaSeason, seasonKey, StringComparison.OrdinalIgnoreCase))
			{
				needsPta = true;
				break;
			}
		}
		if (!needsPta)
		{
			return;
		}
		NPC? penny = Game1.getCharacterFromName("Penny");
		if (penny == null)
		{
			return;
		}
		bool isSpouse = string.Equals(Game1.player.spouse, "Penny", StringComparison.OrdinalIgnoreCase);
		FarmHouse? fh = Utility.getHomeOfFarmer(Game1.player);
		if (!isSpouse)
		{
			if (_schedules == null || fh == null)
			{
				return;
			}
			if (_schedules.All().Any(o => o.Day == today && string.Equals(o.Owner, PtaOwner, StringComparison.OrdinalIgnoreCase) && OverlayStates.IsOpen(o.State)))
			{
				return;
			}
			Point entry = fh.getEntryLocation();
			ScheduleOverlay? overlay = _schedules.Plan("Penny", PtaOwner, today, 1500, 1730, fh.NameOrUniqueName, entry.X, Math.Max(1, entry.Y - 1), 0, out string why);
			if (overlay == null)
			{
				_log.Debug($"佩妮本季家访今日未排入（{why}），顺延至下一合适日期。");
				return;
			}
			ShowHud(Tr.Get("family.pta.hudVisit", "{{penny}}老师今天下午 15:00 将到农舍进行本季家访。", ("penny", Display("Penny"))));
			return;
		}

		CompletePennyPta(today, seasonKey, isSpouse: true);
	}

	private void OnScheduleOverlayClosed(ScheduleOverlay o)
	{
		if (!Context.IsMainPlayer || o == null || !string.Equals(o.Owner, PtaOwner, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (!string.Equals(o.State, OverlayStates.Done, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(o.CancelReason))
		{
			return;
		}
		bool reachedTarget = o.ArrivedAt >= 0;
		if (!reachedTarget)
		{
			NPC? penny = Game1.getCharacterFromName(o.Npc);
			reachedTarget = penny?.currentLocation != null
				&& string.Equals(penny.currentLocation.NameOrUniqueName, o.Location, StringComparison.OrdinalIgnoreCase)
				&& Math.Abs(penny.TilePoint.X - o.X) + Math.Abs(penny.TilePoint.Y - o.Y) <= 4;
		}
		if (!reachedTarget && o.ReleasedAt < o.Start)
		{
			return;
		}
		string seasonKey;
		if (Game1.Date != null && o.Day == Game1.Date.TotalDays)
		{
			seasonKey = $"Y{Math.Max(1, Game1.year)}_{(Game1.currentSeason ?? "spring").ToLowerInvariant()}";
		}
		else
		{
			SDate date = SDate.FromDaysSinceStart(o.Day + 1);
			seasonKey = $"Y{Math.Max(1, date.Year)}_{date.SeasonKey.ToLowerInvariant()}";
		}
		CompletePennyPta(o.Day, seasonKey, isSpouse: false);
	}

	private void CompletePennyPta(int day, string seasonKey, bool isSpouse)
	{
		if (Game1.player == null)
		{
			return;
		}
		List<Child> schoolOrTeen = Game1.player.getChildren()
			.Where(c => c.Age >= 3 && KidGrowthService.Stage(c) is KidStages.School or KidStages.Teen)
			.ToList();
		if (schoolOrTeen.Count == 0)
		{
			return;
		}
		bool needsPta = false;
		foreach (Child kid in schoolOrTeen)
		{
			KidGrowth? existing = _growth.Find(Kids.Key(kid));
			if (existing == null || !string.Equals(existing.LastPtaSeason, seasonKey, StringComparison.OrdinalIgnoreCase))
			{
				needsPta = true;
				break;
			}
		}
		if (!needsPta)
		{
			return;
		}

		List<string> kidSummaries = new List<string>(schoolOrTeen.Count);
		foreach (Child kid in schoolOrTeen)
		{
			string kidName = string.IsNullOrWhiteSpace(kid.displayName) ? kid.Name : kid.displayName;
			KidGrowth? g = _growth.Get(Kids.Key(kid));
			if (g != null)
			{
				g.LastPtaSeason = seasonKey;
				g.PtaCount++;
				string specText = !string.IsNullOrWhiteSpace(g.Specialty) ? $"、正钻研“{GrowthRules.SpecialtyLabel(g.Specialty)}”" : "";
				kidSummaries.Add($"{kidName}（已上课 {g.Classes} 次{specText}）");
				AddJournalNote(g, $"第{day}天：佩妮老师完成了本季家访，肯定了近期成长。");
			}
		}
		_growth.Save();

		FamilyLifeBook? book = Book;
		DocumentStore? store = _store();
		string pennyDisplay = Display("Penny");
		string summary = Tr.Get("family.pta.summary", "{{penny}}老师来家里做本季家访，交流了{{kids}}的学习与生活近况。", ("penny", pennyDisplay), ("kids", string.Join("；", kidSummaries)));
		if (book != null && store != null && book.AddMilestone(new FamilyMilestone
		{
			Id = $"pta:{seasonKey}",
			Kind = FamilyMilestoneKinds.Pta,
			Day = day,
			Title = Tr.Get("family.pta.title", "{{penny}}老师季度家访", ("penny", pennyDisplay)),
			Summary = summary,
			Actor = "Penny"
		}))
		{
			store.MarkDirty(FamilyLifeBook.Path);
		}
		ShowHud(isSpouse
			? Tr.Get("family.pta.hudSpouse", "{{penny}}今晚整理了一份本季孩子成长家访小结。", ("penny", pennyDisplay))
			: summary);
	}

	private static bool IsAnimalProduce(SObject obj) =>
		obj.Category == SObject.EggCategory
		|| obj.Category == SObject.MilkCategory
		|| obj.QualifiedItemId is "(O)440" or "(O)442" or "(O)444" or "(O)446" or "(O)289" or "(O)928";

	private static void GiveItem(Farmer who, Item? item)
	{
		if (who == null || item == null)
		{
			return;
		}
		if (!who.addItemToInventoryBool(item, makeActiveObject: false))
		{
			Game1.createItemDebris(item, who.getStandingPosition(), who.FacingDirection, who.currentLocation ?? Game1.getFarm());
		}
	}

	private static void AddJournalNote(KidGrowth g, string note)
	{
		if (string.IsNullOrWhiteSpace(note))
		{
			return;
		}
		string trimmed = note.Trim();
		if (g.JournalNotes.Count > 0 && string.Equals(g.JournalNotes[0], trimmed, StringComparison.Ordinal))
		{
			return;
		}
		g.JournalNotes.Insert(0, trimmed);
		if (g.JournalNotes.Count > 24)
		{
			g.JournalNotes.RemoveRange(24, g.JournalNotes.Count - 24);
		}
	}

	private static int DaysSinceTag(KidGrowth g, string tag, int today)
	{
		string marker = "[" + tag + "]";
		for (int i = 0; i < g.JournalNotes.Count; i++)
		{
			string line = g.JournalNotes[i];
			if (!line.Contains(marker, StringComparison.Ordinal))
			{
				continue;
			}
			int start = line.IndexOf('第');
			int end = line.IndexOf('天');
			if (start >= 0 && end > start + 1 && int.TryParse(line.Substring(start + 1, end - start - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int noteDay))
			{
				return Math.Max(0, today - noteDay);
			}
		}
		return int.MaxValue;
	}

	private void ShowHud(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		if (OnHudHint != null)
		{
			OnHudHint(text);
		}
		else
		{
			Hints.Hud(text, 6500);
		}
	}
}
