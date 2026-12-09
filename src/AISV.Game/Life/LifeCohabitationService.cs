using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Companions;
using AISV.Core.Diagnostics;
using AISV.Core.Life;
using AISV.Game.Companions;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.Game.Life;

/// <summary>
/// 婚后同居日程服务：以低优先级 <see cref="CohabitOwner"/> 包装 <see cref="ScheduleOverlayService"/>，
/// 在不抢占玩家约会/拍卖/冲突的前提下，为已婚搬入方安排清晨与夜晚归家/夫妻串门时段。
/// </summary>
public sealed class LifeCohabitationService
{
	public const string CohabitOwner = "life_cohabit";

	public const int MorningStart = 730;

	public const int MorningEnd = 900;

	public const int EveningStart = 1900;

	public const int EveningEnd = 2230;

	private readonly ScheduleOverlayService _schedules;

	private readonly ILog _log;

	public LifeCohabitationService(ScheduleOverlayService schedules, ILog log)
	{
		_schedules = schedules;
		_log = log;
		ScheduleOverlayService.Yielding.Add(CohabitOwner);
	}

	/// <summary>每日开局（仅房主）：为同居夫妻安排清晨居家或晚间同居串门（19:00-22:30），避免重复排程并安全跳过缺失或未解锁室内场景。</summary>
	public bool OnDayStarted(LifeBook? book, bool enabled, int today)
	{
		if (!enabled || !Context.IsMainPlayer || book == null)
		{
			return false;
		}
		IReadOnlyList<ScheduleOverlay> existing = _schedules.All();
		bool dirty = false;

		foreach (Couple c in book.Couples.Where(x => string.Equals(x.Phase, CouplePhases.Married, StringComparison.OrdinalIgnoreCase)))
		{
			if (LifeCohabitationRules.EnsureCohabitation(c, today))
			{
				dirty = true;
			}
			if (TryUpgradeCustomCoupleHome(c))
			{
				dirty = true;
			}
			if (string.IsNullOrWhiteSpace(c.SharedHome) || string.IsNullOrWhiteSpace(c.MoverNpc))
			{
				continue;
			}
			string hostNpc = c.Other(c.MoverNpc);
			if (IsMarriedToFarmer(c.MoverNpc) || IsMarriedToFarmer(hostNpc))
			{
				continue;
			}
			if (c.LastVisitDay == today)
			{
				continue;
			}

			string homeLocation = c.SharedHome;
			if (!TryResolveHomeLocation(homeLocation, out GameLocation? loc) || loc == null)
			{
				continue;
			}
			(int homeX, int homeY) = ResolveHomeTile(c, loc);

			bool scheduledAny = false;
			if (CanScheduleNpc(c.MoverNpc, loc))
			{
				if (!HasOpenOverlay(existing, c.MoverNpc, today, MorningStart, MorningEnd))
				{
					ScheduleOverlay? morning = _schedules.Plan(c.MoverNpc, CohabitOwner, today, MorningStart, MorningEnd, loc.NameOrUniqueName, homeX, homeY, 2, out string why);
					if (morning != null)
					{
						scheduledAny = true;
					}
					else
					{
						_log.Debug($"婚后同居晨间日程未排入 {c.MoverNpc} -> {homeLocation}：{why}");
					}
				}
				if (!LifeRules.WorksEvenings(c.MoverNpc) && !HasOpenOverlay(existing, c.MoverNpc, today, EveningStart, EveningEnd))
				{
					ScheduleOverlay? evening = _schedules.Plan(c.MoverNpc, CohabitOwner, today, EveningStart, EveningEnd, loc.NameOrUniqueName, homeX, homeY, 2, out string why);
					if (evening != null)
					{
						scheduledAny = true;
					}
					else
					{
						_log.Debug($"婚后同居晚间日程未排入 {c.MoverNpc} -> {homeLocation}：{why}");
					}
				}
			}

			if (!c.MarriageColdWar && !string.IsNullOrWhiteSpace(hostNpc) && !LifeRules.WorksEvenings(hostNpc) && CanScheduleNpc(hostNpc, loc)
				&& !HasOpenOverlay(existing, hostNpc, today, EveningStart, EveningEnd))
			{
				(int hostX, int hostY) = PickAdjacentTile(loc, homeX, homeY);
				ScheduleOverlay? hostVisit = _schedules.Plan(hostNpc, CohabitOwner, today, EveningStart, EveningEnd, loc.NameOrUniqueName, hostX, hostY, 2, out string _);
				if (hostVisit != null)
				{
					scheduledAny = true;
				}
			}

			if (scheduledAny)
			{
				c.LastVisitDay = today;
				dirty = true;
			}
		}

		return dirty;
	}

	private static bool TryResolveHomeLocation(string locationName, out GameLocation? loc)
	{
		loc = null;
		try
		{
			loc = Game1.getLocationFromName(locationName);
			if (loc == null || loc.Map == null)
			{
				loc = null;
				return false;
			}
			// 尚未解锁下水道或特殊室内场所时安全跳过。
			if (string.Equals(locationName, "Sewer", StringComparison.OrdinalIgnoreCase) && Game1.player?.hasRustyKey != true)
			{
				loc = null;
				return false;
			}
			return true;
		}
		catch
		{
			loc = null;
			return false;
		}
	}

	private static bool CanScheduleNpc(string npcName, GameLocation loc)
	{
		NPC? npc = Game1.getCharacterFromName(npcName);
		if (npc == null || !npc.IsVillager || NpcBusy.IsStandIn(npc) || npc.IsInvisible || npc.currentLocation == null || npc.isMarried() || npc.getSpouse() != null)
		{
			return false;
		}
		// 若当晚地点可进入且未处于完全锁闭状态再排程。
		return loc.Map != null;
	}

	private static bool IsMarriedToFarmer(string npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		NPC? npc = Game1.getCharacterFromName(npcName);
		return npc != null && (npc.isMarried() || npc.getSpouse() != null);
	}

	private static bool TryUpgradeCustomCoupleHome(Couple c)
	{
		// 当两位自定义/未知住处 NPC 回退到默认 Saloon（且双方都不是 Gus）时，优先采用任意一方有效的室内住宅，否则保留安全的 Saloon。
		if (!string.Equals(c.SharedHome, "Saloon", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(c.A, "Gus", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(c.B, "Gus", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (TryFindCustomIndoorHome(c.A, out string homeA, out _, out _))
		{
			c.SharedHome = homeA;
			c.MoverNpc = c.B;
			return true;
		}
		if (TryFindCustomIndoorHome(c.B, out string homeB, out _, out _))
		{
			c.SharedHome = homeB;
			c.MoverNpc = c.A;
			return true;
		}
		return false;
	}

	private static bool TryFindCustomIndoorHome(string npcName, out string locationName, out int tileX, out int tileY)
	{
		locationName = "";
		tileX = 0;
		tileY = 0;
		if (string.IsNullOrWhiteSpace(npcName) || Game1.characterData == null
			|| !Game1.characterData.TryGetValue(npcName, out CharacterData? data) || data?.Home == null)
		{
			return false;
		}
		foreach (CharacterHomeData home in data.Home)
		{
			if (home == null || string.IsNullOrWhiteSpace(home.Location))
			{
				continue;
			}
			if (TryResolveHomeLocation(home.Location, out GameLocation? loc) && loc != null && !loc.IsOutdoors)
			{
				locationName = loc.NameOrUniqueName;
				tileX = home.Tile.X;
				tileY = home.Tile.Y;
				return true;
			}
		}
		return false;
	}

	private static (int X, int Y) ResolveHomeTile(Couple c, GameLocation loc)
	{
		if (TryFindCustomIndoorHome(c.A, out string homeA, out int ax, out int ay)
			&& string.Equals(c.SharedHome, homeA, StringComparison.OrdinalIgnoreCase)
			&& IsPassableTile(loc, ax, ay))
		{
			return (ax, ay);
		}
		if (TryFindCustomIndoorHome(c.B, out string homeB, out int bx, out int by)
			&& string.Equals(c.SharedHome, homeB, StringComparison.OrdinalIgnoreCase)
			&& IsPassableTile(loc, bx, by))
		{
			return (bx, by);
		}
		SharedHomePlan plan = LifeCohabitationRules.ChooseSharedHome(c.A, c.B);
		if (string.Equals(c.SharedHome, plan.SharedHome, StringComparison.OrdinalIgnoreCase))
		{
			return (plan.HomeX, plan.HomeY);
		}
		SharedHomePlan aPlan = LifeCohabitationRules.ChooseSharedHome(c.A, c.A);
		if (string.Equals(c.SharedHome, aPlan.SharedHome, StringComparison.OrdinalIgnoreCase))
		{
			return (aPlan.HomeX, aPlan.HomeY);
		}
		SharedHomePlan bPlan = LifeCohabitationRules.ChooseSharedHome(c.B, c.B);
		if (string.Equals(c.SharedHome, bPlan.SharedHome, StringComparison.OrdinalIgnoreCase))
		{
			return (bPlan.HomeX, bPlan.HomeY);
		}
		if (IsPassableTile(loc, plan.HomeX, plan.HomeY))
		{
			return (plan.HomeX, plan.HomeY);
		}
		Vector2 open = loc.getRandomTile();
		if (IsPassableTile(loc, (int)open.X, (int)open.Y))
		{
			return ((int)open.X, (int)open.Y);
		}
		return (plan.HomeX, plan.HomeY);
	}

	private static (int X, int Y) PickAdjacentTile(GameLocation loc, int homeX, int homeY)
	{
		(int dx, int dy)[] offsets = { (1, 0), (-1, 0), (0, 1), (0, -1) };
		for (int i = 0; i < offsets.Length; i++)
		{
			int tx = homeX + offsets[i].dx;
			int ty = homeY + offsets[i].dy;
			if (IsPassableTile(loc, tx, ty))
			{
				return (tx, ty);
			}
		}
		return (homeX, homeY);
	}

	private static bool IsPassableTile(GameLocation loc, int x, int y)
	{
		Vector2 tile = new(x, y);
		return loc.isTileOnMap(tile)
			&& loc.isTilePassable(tile)
			&& !loc.hasTileAt(x, y, "Buildings")
			&& !loc.IsTileOccupiedBy(tile, CollisionMask.Objects | CollisionMask.Buildings);
	}

	private static bool HasOpenOverlay(IReadOnlyList<ScheduleOverlay> existing, string npc, int day, int start, int end) =>
		existing.Any(o => OverlayStates.IsOpen(o.State)
			&& string.Equals(o.Npc, npc, StringComparison.OrdinalIgnoreCase)
			&& OverlayRules.Overlaps(o, day, start, end));
}
