using System;
using System.Reflection;
using AISV.Core.Diagnostics;
using AISV.Game.Npcs;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Projectiles;

namespace AISV.Game.Companions;

/// <summary>
/// 仅对自家招募同伴（<see cref="CrewMark.IsOurs(NPC?)"/>）生效的原生保护补丁：
/// 矿洞/火山防误触对话、防友伤、防弹弓命中、防原版把同伴从农场拉回家。
/// 绝不干扰 The Stardew Squad 或普通村民；重复调用 <see cref="Apply"/> 幂等安全。
/// </summary>
public static class CrewPatches
{
	private static readonly object Sync = new();

	private static bool _applied;

	private static ILog _log = NullLog.Instance;

	/// <summary>幂等安装全部同伴保护补丁；缺少某个目标方法时安全跳过并记日志，绝不抛异常。</summary>
	public static void Apply(Harmony harmony, ILog? log = null)
	{
		if (harmony == null)
		{
			return;
		}
		lock (Sync)
		{
			if (log != null)
			{
				_log = log;
			}
			if (_applied)
			{
				return;
			}
			_applied = true;

			// 优先于 TalkPatch（默认 Normal），确保矿洞/火山内点到同伴时既不弹原版对话也不弹 AI 对话框，点击透传给梯子/食物。
			PatchPrefix(
				harmony,
				"矿洞防误触(NPC.checkAction)",
				AccessTools.Method(typeof(NPC), nameof(NPC.checkAction), new[] { typeof(Farmer), typeof(GameLocation) }),
				nameof(CheckAction_Prefix),
				Priority.High);

			PatchPrefix(
				harmony,
				"矿洞防误触(Utility.checkForCharacterInteractionAtTile)",
				AccessTools.Method(typeof(Utility), nameof(Utility.checkForCharacterInteractionAtTile), new[] { typeof(Vector2), typeof(Farmer) }),
				nameof(CheckInteractionAtTile_Prefix),
				Priority.High);

			PatchPrefix(
				harmony,
				"同伴防友伤(NPC.getHitByPlayer)",
				AccessTools.Method(typeof(NPC), nameof(NPC.getHitByPlayer), new[] { typeof(Farmer), typeof(GameLocation) }),
				nameof(GetHitByPlayer_Prefix));

			PatchPrefix(
				harmony,
				"同伴防弹弓(BasicProjectile.behaviorOnCollisionWithMonster)",
				AccessTools.Method(typeof(BasicProjectile), nameof(BasicProjectile.behaviorOnCollisionWithMonster), new[] { typeof(NPC), typeof(GameLocation) }),
				nameof(ProjectileCollision_Prefix));

			PatchPrefix(
				harmony,
				"同伴防原版拉回(NPC.returnHomeFromFarmPosition)",
				AccessTools.Method(typeof(NPC), nameof(NPC.returnHomeFromFarmPosition), new[] { typeof(Farm) }),
				nameof(ReturnHomeFromFarm_Prefix));
		}
	}

	private static void PatchPrefix(Harmony harmony, string label, MethodInfo? target, string prefixName, int priority = Priority.Normal)
	{
		if (target == null)
		{
			_log.Warn($"同伴保护补丁未找到目标方法（{label}），已跳过。");
			return;
		}
		try
		{
			HarmonyMethod prefix = new HarmonyMethod(typeof(CrewPatches), prefixName) { priority = priority };
			harmony.Patch(target, prefix: prefix);
		}
		catch (Exception ex)
		{
			_log.Warn($"同伴保护补丁安装失败（{label}），已跳过：{ex.Message}");
		}
	}

	private static bool CheckAction_Prefix(NPC __instance, ref bool __result)
	{
		try
		{
			if (__instance != null
				&& CrewMark.IsOurs(__instance)
				&& Game1.currentLocation is MineShaft or VolcanoDungeon)
			{
				__result = false;
				return false;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("同伴矿洞防误触补丁出错：" + ex.Message);
		}
		return true;
	}

	private static bool CheckInteractionAtTile_Prefix(Vector2 tileLocation, Farmer who, ref bool __result)
	{
		try
		{
			GameLocation? loc = Game1.currentLocation ?? who?.currentLocation;
			if (loc is not (MineShaft or VolcanoDungeon))
			{
				return true;
			}
			NPC? hit = loc.isCharacterAtTile(tileLocation);
			if (hit != null)
			{
				if (CrewMark.IsOurs(hit))
				{
					__result = false;
					return false;
				}
				return true;
			}
			NPC? below = loc.isCharacterAtTile(tileLocation + new Vector2(0f, 1f));
			if (below != null && CrewMark.IsOurs(below))
			{
				__result = false;
				return false;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("同伴瓦片防误触补丁出错：" + ex.Message);
		}
		return true;
	}

	private static bool IsAdventurerEncounterStandIn(NPC? npc) =>
		npc != null
		&& npc.modData.TryGetValue(NpcBusy.StandInKey, out string? reason)
		&& string.Equals(reason, AdventurerEncounterService.EncounterReason, StringComparison.OrdinalIgnoreCase);

	private static bool GetHitByPlayer_Prefix(NPC __instance)
	{
		try
		{
			if (__instance != null && (CrewMark.IsOurs(__instance) || IsAdventurerEncounterStandIn(__instance)))
			{
				return false;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("同伴防友伤补丁出错：" + ex.Message);
		}
		return true;
	}

	private static bool ProjectileCollision_Prefix(NPC n)
	{
		try
		{
			if (n != null && (CrewMark.IsOurs(n) || IsAdventurerEncounterStandIn(n)))
			{
				return false;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("同伴防弹弓补丁出错：" + ex.Message);
		}
		return true;
	}

	private static bool ReturnHomeFromFarm_Prefix(NPC __instance)
	{
		try
		{
			if (__instance != null && CrewMark.IsOurs(__instance))
			{
				return false;
			}
		}
		catch (Exception ex)
		{
			_log.Warn("同伴防原版拉回补丁出错：" + ex.Message);
		}
		return true;
	}
}
