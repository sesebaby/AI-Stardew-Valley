using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Family;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Objects;

namespace AISV.Game.Family;

/// <summary>
/// 婚后家庭生态：结婚纪念日贺信、添置新家具/新宠物时的伴侣评语、傍晚回家热饮迎归、
/// 以及傍晚家庭晚餐轮流头顶气泡对话（零帧分配）。与伴侣剧情线解耦，仅通过回调写入记录。
/// </summary>
public sealed class SpouseHomeService
{
	private const string CoffeeItemId = "(O)395";

	private const string GreenTeaItemId = "(O)614";

	private const float DinnerStepSeconds = 3.2f;

	private readonly Func<bool> _enabled;

	private readonly ILog _log;

	private readonly List<(NPC Speaker, string Line)> _dinnerQueue = new List<(NPC, string)>(6);

	private readonly HashSet<string> _fallbackFurniture = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly HashSet<string> _fallbackPets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private int _dinnerIndex;

	private float _dinnerTimer;

	private bool _furnitureBaselineReady;

	private bool _petBaselineReady;

	private int _fallbackLastAnnivYear;

	private int _fallbackLastWelcomeDay = -1;

	private int _fallbackLastDinnerDay = -1;

	public SpouseHomeService(Func<bool> enabled, ILog log)
	{
		_enabled = enabled ?? (() => true);
		_log = log;
		GetLastAnnivYear = () => _fallbackLastAnnivYear;
		SetLastAnnivYear = y => _fallbackLastAnnivYear = y;
		GetLastWelcomeDay = () => _fallbackLastWelcomeDay;
		SetLastWelcomeDay = d => _fallbackLastWelcomeDay = d;
		GetLastDinnerDay = () => _fallbackLastDinnerDay;
		SetLastDinnerDay = d => _fallbackLastDinnerDay = d;
		GetKnownFurniture = () => _fallbackFurniture;
		AddKnownFurniture = items =>
		{
			foreach (string item in items)
			{
				if (!string.IsNullOrWhiteSpace(item))
				{
					_fallbackFurniture.Add(item);
				}
			}
		};
		GetKnownPets = () => _fallbackPets;
		AddKnownPets = items =>
		{
			foreach (string item in items)
			{
				if (!string.IsNullOrWhiteSpace(item))
				{
					_fallbackPets.Add(item);
				}
			}
		};
	}

	public Func<bool> Enabled => _enabled;

	public Func<string, string> Display { get; set; } = n => n;

	public Action<string, string, string, string>? OnMilestone { get; set; }

	public Func<int> GetLastAnnivYear { get; set; }

	public Action<int> SetLastAnnivYear { get; set; }

	public Func<int> GetLastWelcomeDay { get; set; }

	public Action<int> SetLastWelcomeDay { get; set; }

	public Func<int> GetLastDinnerDay { get; set; }

	public Action<int> SetLastDinnerDay { get; set; }

	public Func<IReadOnlySet<string>> GetKnownFurniture { get; set; }

	public Action<IEnumerable<string>> AddKnownFurniture { get; set; }

	public Func<IReadOnlySet<string>> GetKnownPets { get; set; }

	public Action<IEnumerable<string>> AddKnownPets { get; set; }

	public Action<string, string, string>? PostAnniversaryLetter { get; set; }

	public SocialSystem? Social { get; set; }

	public bool IsDinnerActive => _dinnerQueue.Count > 0 && _dinnerIndex < _dinnerQueue.Count;

	public void Reset()
	{
		_dinnerQueue.Clear();
		_dinnerIndex = 0;
		_dinnerTimer = 0f;
		_furnitureBaselineReady = false;
		_petBaselineReady = false;
		_fallbackFurniture.Clear();
		_fallbackPets.Clear();
		_fallbackLastAnnivYear = 0;
		_fallbackLastWelcomeDay = -1;
		_fallbackLastDinnerDay = -1;
	}

	public void OnSaveLoaded()
	{
		_dinnerQueue.Clear();
		_dinnerIndex = 0;
		_dinnerTimer = 0f;
		_furnitureBaselineReady = false;
		_petBaselineReady = false;
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		SeedInitialBaselines();
	}

	public void OnDayStarted()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || !_enabled())
		{
			return;
		}
		SeedInitialBaselines();
		CheckWeddingAnniversary();
	}

	public void OnWarped(GameLocation? location)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || !_enabled() || location == null)
		{
			return;
		}
		if (Game1.eventUp || Game1.isFestival())
		{
			return;
		}
		bool spoke = CheckNewFurnitureAndPets(location);
		if (location is FarmHouse fh)
		{
			bool welcomed = TryWelcomeHome(fh);
			spoke = spoke || welcomed;
			if (Game1.timeOfDay >= SpouseHomeRules.DinnerFromTime && Game1.timeOfDay <= SpouseHomeRules.DinnerUntilTime)
			{
				TryStartDinner(fh, force: false, out _, initialDelay: spoke ? 4.8f : 0f);
			}
		}
	}

	public void OnTimeChanged()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || !_enabled())
		{
			return;
		}
		if (Game1.eventUp || Game1.isFestival() || Game1.currentLocation == null)
		{
			return;
		}
		bool spoke = CheckNewFurnitureAndPets(Game1.currentLocation);
		if (Game1.currentLocation is FarmHouse fh && Game1.timeOfDay >= SpouseHomeRules.DinnerFromTime && Game1.timeOfDay <= SpouseHomeRules.DinnerUntilTime)
		{
			TryStartDinner(fh, force: false, out _, initialDelay: spoke ? 4.8f : 0f);
		}
	}

	/// <summary>推进家庭晚餐轮流头顶气泡（零稳态堆分配）。</summary>
	public void Update(float dt)
	{
		if (_dinnerQueue.Count == 0)
		{
			return;
		}
		if (!Context.IsWorldReady || Game1.currentLocation is not FarmHouse || Game1.eventUp)
		{
			_dinnerQueue.Clear();
			_dinnerIndex = 0;
			_dinnerTimer = 0f;
			return;
		}
		if (Game1.paused || Game1.activeClickableMenu != null)
		{
			return;
		}
		_dinnerTimer -= dt;
		if (_dinnerTimer > 0f)
		{
			return;
		}
		if (_dinnerIndex < _dinnerQueue.Count)
		{
			(NPC speaker, string line) = _dinnerQueue[_dinnerIndex];
			_dinnerIndex++;
			if (speaker != null && speaker.currentLocation == Game1.currentLocation)
			{
				speaker.faceGeneralDirection(Game1.player.getStandingPosition(), 0, opposite: false, useTileCalculations: false);
				NpcSpeech.Say(speaker, line, 4200);
			}
			_dinnerTimer = DinnerStepSeconds;
		}
		if (_dinnerIndex >= _dinnerQueue.Count)
		{
			_dinnerQueue.Clear();
			_dinnerIndex = 0;
			_dinnerTimer = 0f;
		}
	}

	/// <summary>调试/演示：立即在农舍开启一桌家庭晚餐轮流气泡。</summary>
	public bool StartDemoDinner(out string msg)
	{
		if (!Context.IsWorldReady)
		{
			msg = "存档尚未加载。";
			return false;
		}
		if (!Context.IsMainPlayer)
		{
			msg = "只有房主可以演示家庭晚餐。";
			return false;
		}
		FarmHouse? fh = Game1.currentLocation as FarmHouse ?? Utility.getHomeOfFarmer(Game1.player);
		if (fh == null)
		{
			msg = "未找到农夫的家，无法演示家庭晚餐。";
			return false;
		}
		NPC? spouse = FindMarriedSpouses().FirstOrDefault();
		if (spouse == null)
		{
			msg = "当前存档没有已婚伴侣，无法演示家庭晚餐。";
			return false;
		}

		Point kitchen = fh.getKitchenStandingSpot();
		if (Game1.currentLocation != fh)
		{
			Game1.warpFarmer(fh.NameOrUniqueName, kitchen.X, Math.Min(fh.Map.Layers[0].LayerHeight - 2, kitchen.Y + 2), 0);
		}
		if (spouse.currentLocation != fh || Vector2.Distance(spouse.Tile, new Vector2(kitchen.X, kitchen.Y)) > 6f)
		{
			Game1.warpCharacter(spouse, fh, new Vector2(kitchen.X + 1, kitchen.Y + 1));
		}

		foreach (Child c in Game1.player.getChildren())
		{
			if (c.Age >= 3 && c.currentLocation != fh)
			{
				Game1.warpCharacter(c, fh, new Vector2(Math.Max(1, kitchen.X - 1), kitchen.Y + 1));
			}
		}

		return TryStartDinner(fh, force: true, out msg);
	}

	private void CheckWeddingAnniversary()
	{
		Farmer player = Game1.player;
		if (player == null)
		{
			return;
		}
		int lastYear = GetLastAnnivYear();
		if (Game1.year <= lastYear)
		{
			return;
		}
		foreach ((string name, Friendship f) in player.friendshipData.Pairs)
		{
			if (f == null || !(f.IsMarried() || f.IsRoommate()) || f.WeddingDate == null)
			{
				continue;
			}
			int daysMarried = f.DaysMarried;
			if (!SpouseHomeRules.IsWeddingAnniversary(
				daysMarried,
				f.WeddingDate.SeasonIndex,
				Game1.Date.SeasonIndex,
				f.WeddingDate.DayOfMonth,
				Game1.Date.DayOfMonth))
			{
				continue;
			}

			int years = Math.Max(1, daysMarried / SpouseHomeRules.DaysPerYear);
			NPC? npc = Game1.getCharacterFromName(name);
			string spouseDisplay = SpouseDisplay(name, npc);
			string subject = SpouseHomeRules.BuildAnniversaryLetterSubject(years);
			string body = SpouseHomeRules.BuildAnniversaryLetterBody(spouseDisplay, player.Name, years);

			if (PostAnniversaryLetter != null)
			{
				PostAnniversaryLetter(name, subject, body);
			}
			else if (Social != null)
			{
				Social.PostStoryLetter(name, $"anniversary_y{years}_{Game1.Date.TotalDays}", subject, body, "结婚纪念日");
			}

			SetLastAnnivYear(Game1.year);
			OnMilestone?.Invoke(
				"anniversary",
				$"anniversary_{name}_y{years}",
				$"{spouseDisplay}的结婚 {years} 周年纪念日",
				$"第 {Game1.year} 年，收到了{spouseDisplay}写来的 {years} 周年纪念信。");
			Game1.addHUDMessage(new HUDMessage($"信箱里有一封{spouseDisplay}寄来的结婚纪念日来信！", HUDMessage.newQuest_type));
			_log.Info($"结婚纪念日触发：{name}（婚龄 {daysMarried} 天，第 {years} 周年）。");
			break;
		}
	}

	private void SeedInitialBaselines()
	{
		if (!_furnitureBaselineReady)
		{
			IReadOnlySet<string> knownFurniture = GetKnownFurniture();
			if (knownFurniture.Count == 0 && Utility.getHomeOfFarmer(Game1.player) is FarmHouse fh && fh.furniture.Count > 0)
			{
				AddKnownFurniture(fh.furniture.Select(FurnitureKey));
			}
			_furnitureBaselineReady = true;
		}
		if (!_petBaselineReady)
		{
			IReadOnlySet<string> knownPets = GetKnownPets();
			if (knownPets.Count == 0)
			{
				List<string> petKeys = Utility.getAllPets().Select(PetKey).Where(k => k.Length > 0).ToList();
				if (petKeys.Count > 0)
				{
					AddKnownPets(petKeys);
				}
			}
			_petBaselineReady = true;
		}
	}

	private bool CheckNewFurnitureAndPets(GameLocation location)
	{
		bool spoke = false;
		if (location is FarmHouse fh)
		{
			IReadOnlySet<string> known = GetKnownFurniture();
			if (!_furnitureBaselineReady && known.Count == 0)
			{
				if (fh.furniture.Count > 0)
				{
					AddKnownFurniture(fh.furniture.Select(FurnitureKey));
				}
				_furnitureBaselineReady = true;
			}
			else
			{
				_furnitureBaselineReady = true;
				List<Furniture> unseen = new List<Furniture>();
				foreach (Furniture item in fh.furniture)
				{
					string key = FurnitureKey(item);
					if (!known.Contains(key))
					{
						unseen.Add(item);
					}
				}
				if (unseen.Count > 0)
				{
					AddKnownFurniture(unseen.Select(FurnitureKey));
					NPC? spouse = FindAvailableSpouseOnMap(fh);
					if (spouse != null)
					{
						Furniture target = unseen[0];
						string itemDisplay = string.IsNullOrWhiteSpace(target.DisplayName) ? "新家具" : target.DisplayName.Trim();
						string spouseDisplay = SpouseDisplay(spouse.Name, spouse);
						string remark = SpouseHomeRules.BuildFurnitureComment(spouseDisplay, itemDisplay);
						FaceNearbyPlayer(spouse);
						NpcSpeech.Say(spouse, remark, 4200);
						spoke = true;
						OnMilestone?.Invoke(
							"furniture",
							$"furniture_{FurnitureKey(target)}_{Game1.Date.TotalDays}",
							$"家里添置了{itemDisplay}",
							$"{spouseDisplay}夸奖了新摆进屋的{itemDisplay}。");
					}
				}
			}
		}

		if (location is FarmHouse || location is Farm)
		{
			IReadOnlySet<string> knownPets = GetKnownPets();
			List<Pet> allPets = Utility.getAllPets();
			if (!_petBaselineReady && knownPets.Count == 0)
			{
				if (allPets.Count > 0)
				{
					AddKnownPets(allPets.Select(PetKey).Where(k => k.Length > 0));
				}
				_petBaselineReady = true;
			}
			else
			{
				_petBaselineReady = true;
				List<Pet> unseenPets = new List<Pet>();
				foreach (Pet pet in allPets)
				{
					string key = PetKey(pet);
					if (key.Length > 0 && !knownPets.Contains(key))
					{
						unseenPets.Add(pet);
					}
				}
				if (unseenPets.Count > 0)
				{
					AddKnownPets(unseenPets.Select(PetKey));
					NPC? spouse = FindAvailableSpouseOnMap(location);
					if (spouse != null)
					{
						Pet newest = unseenPets[0];
						string spouseDisplay = SpouseDisplay(spouse.Name, spouse);
						string petName = string.IsNullOrWhiteSpace(newest.Name) ? "小家伙" : newest.Name.Trim();
						string petType = newest.petType.Value ?? "";
						string remark = SpouseHomeRules.BuildNewPetComment(spouseDisplay, petName, petType);
						FaceNearbyPlayer(spouse);
						NpcSpeech.Say(spouse, remark, 4500);
						spoke = true;
						OnMilestone?.Invoke(
							"pet",
							$"pet_{PetKey(newest)}",
							$"家里迎来了新伙伴{petName}",
							$"{spouseDisplay}开心地欢迎了新宠物{petName}。");
					}
				}
			}
		}
		return spoke;
	}

	private bool TryWelcomeHome(FarmHouse fh)
	{
		if (Game1.timeOfDay < SpouseHomeRules.WelcomeFromTime || Game1.timeOfDay > SpouseHomeRules.WelcomeUntilTime)
		{
			return false;
		}
		int today = Game1.Date.TotalDays;
		if (GetLastWelcomeDay() >= today)
		{
			return false;
		}
		NPC? spouse = FindAvailableSpouseOnMap(fh);
		if (spouse == null)
		{
			return false;
		}

		SetLastWelcomeDay(today);
		string drinkId = today % 2 == 0 ? CoffeeItemId : GreenTeaItemId;
		Item? drink = ItemRegistry.Create(drinkId);
		string drinkName = drink != null && !string.IsNullOrWhiteSpace(drink.DisplayName) ? drink.DisplayName : "热茶";
		bool gifted = false;
		if (drink != null && Game1.player.couldInventoryAcceptThisItem(drink))
		{
			Game1.player.addItemByMenuIfNecessary(drink);
			gifted = true;
		}

		string spouseDisplay = SpouseDisplay(spouse.Name, spouse);
		string line = SpouseHomeRules.BuildWelcomeHomeLine(spouseDisplay, drinkName);
		FaceNearbyPlayer(spouse);
		NpcSpeech.Say(spouse, line, 4500);
		if (gifted)
		{
			Game1.addHUDMessage(new HUDMessage($"{spouseDisplay}递来了一杯热腾腾的{drinkName}。", HUDMessage.newQuest_type));
		}
		return true;
	}

	private bool TryStartDinner(FarmHouse fh, bool force, out string msg, float initialDelay = 0f)
	{
		int today = Game1.Date.TotalDays;
		if (!force && (_dinnerQueue.Count > 0 || GetLastDinnerDay() >= today))
		{
			msg = "";
			return false;
		}
		NPC? spouse = FindAvailableSpouseOnMap(fh, ignoreBusy: force);
		if (spouse == null)
		{
			msg = "家里没有空闲的伴侣，暂时没法开饭。";
			return false;
		}

		List<Child> kids = fh.characters
			.OfType<Child>()
			.Where(c => c.Age >= 3 && !c.isSleeping.Value)
			.Take(2)
			.ToList();
		List<string> kidNames = new List<string>(kids.Count);
		for (int i = 0; i < kids.Count; i++)
		{
			kidNames.Add(string.IsNullOrWhiteSpace(kids[i].displayName) ? kids[i].Name : kids[i].displayName);
		}

		string spouseDisplay = SpouseDisplay(spouse.Name, spouse);
		string topic = HistoryFormatter.SeasonName(Game1.currentSeason) + "的夜晚";
		IReadOnlyList<DinnerRoundLine> rounds = SpouseHomeRules.BuildDinnerRounds(spouseDisplay, kidNames, topic);
		if (rounds.Count == 0)
		{
			msg = "今晚没有生成晚餐对话。";
			return false;
		}

		_dinnerQueue.Clear();
		for (int i = 0; i < rounds.Count; i++)
		{
			DinnerRoundLine r = rounds[i];
			NPC speaker = spouse;
			if (r.IsChild && kids.Count > 0)
			{
				Child? match = kids.FirstOrDefault(k => string.Equals(k.displayName, r.SpeakerName, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(k.Name, r.SpeakerName, StringComparison.OrdinalIgnoreCase));
				speaker = match ?? kids[0];
			}
			_dinnerQueue.Add((speaker, r.Text));
		}
		_dinnerIndex = 0;
		_dinnerTimer = Math.Max(0f, initialDelay);

		if (!force || GetLastDinnerDay() < today)
		{
			SetLastDinnerDay(today);
		}
		OnMilestone?.Invoke(
			"dinner",
			$"dinner_{today}",
			"温馨的家庭晚餐",
			$"{spouseDisplay}在农舍里招呼大家围坐在一起吃晚饭。");
		msg = $"已开启家庭晚餐对话（共 {_dinnerQueue.Count} 轮）。";
		return true;
	}

	private IEnumerable<NPC> FindMarriedSpouses()
	{
		Farmer? player = Game1.player;
		if (player == null)
		{
			yield break;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (!string.IsNullOrWhiteSpace(player.spouse) && seen.Add(player.spouse))
		{
			if (Game1.getCharacterFromName(player.spouse) is NPC primary)
			{
				yield return primary;
			}
		}
		foreach ((string name, Friendship f) in player.friendshipData.Pairs)
		{
			if (f != null && (f.IsMarried() || f.IsRoommate()) && seen.Add(name) && Game1.getCharacterFromName(name) is NPC npc)
			{
				yield return npc;
			}
		}
	}

	private NPC? FindAvailableSpouseOnMap(GameLocation location, bool ignoreBusy = false)
	{
		foreach (NPC spouse in FindMarriedSpouses())
		{
			if (spouse.currentLocation == location && !spouse.IsInvisible && !spouse.isSleeping.Value && (ignoreBusy || !NpcBusy.Is(spouse.Name)))
			{
				return spouse;
			}
		}
		return null;
	}

	private static void FaceNearbyPlayer(NPC npc)
	{
		if (Game1.player != null && Vector2.Distance(npc.Tile, Game1.player.Tile) <= 12f)
		{
			npc.faceGeneralDirection(Game1.player.getStandingPosition(), 0, opposite: false, useTileCalculations: false);
		}
	}

	private string SpouseDisplay(string internalName, NPC? npc)
	{
		string mapped = Display(internalName);
		if (!string.IsNullOrWhiteSpace(mapped) && !string.Equals(mapped, internalName, StringComparison.Ordinal))
		{
			return mapped;
		}
		if (npc != null && !string.IsNullOrWhiteSpace(npc.displayName))
		{
			return npc.displayName;
		}
		return internalName;
	}

	private static string FurnitureKey(Furniture f) => string.IsNullOrWhiteSpace(f.QualifiedItemId) ? f.ItemId ?? f.Name ?? "furniture" : f.QualifiedItemId;

	private static string PetKey(Pet pet) => pet.petId.Value != Guid.Empty ? pet.petId.Value.ToString() : (pet.Name ?? "");
}
