using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Monsters;

namespace AISV.Game.Outings;

/// <summary>
/// 秘密森林野餐正式约会期间的史莱姆安抚器：
/// 仅在当前位置为 <see cref="Woods"/> 且约会激活时生效（绝不影响矿洞或农场），
/// 温柔安抚林间 <see cref="GreenSlime"/> 使其不追踪玩家并平缓避开野餐区，同时清除减速黏液减益（Buff "13"）。
/// </summary>
public static class WoodsSlimePeace
{
	public const float SafeRadiusPixels = 4.5f * 64f;

	private const float NudgeSpeed = 2.5f;

	private const string SlimedBuffId = "13";

	private static readonly Vector2[] FallbackDirs =
	{
		new Vector2(1f, 0f),
		new Vector2(-1f, 0f),
		new Vector2(0f, 1f),
		new Vector2(0f, -1f)
	};

	private static readonly Dictionary<GreenSlime, int> SavedThresholds = new Dictionary<GreenSlime, int>(ReferenceEqualityComparer.Instance);

	/// <summary>当前是否处于秘密森林野餐史莱姆安抚状态。</summary>
	public static bool IsPeaceActive { get; private set; }

	/// <summary>关闭安抚状态并恢复被安抚史莱姆的原始追踪阈值（离开森林或约会结束时调用）。</summary>
	public static void Reset()
	{
		IsPeaceActive = false;
		if (SavedThresholds.Count == 0)
		{
			return;
		}
		try
		{
			if (Context.IsWorldReady)
			{
				foreach (KeyValuePair<GreenSlime, int> kv in SavedThresholds)
				{
					GreenSlime slime = kv.Key;
					if (slime != null && slime.Health > 0 && slime.moveTowardPlayerThreshold != null)
					{
						slime.moveTowardPlayerThreshold.Value = kv.Value;
					}
				}
			}
		}
		catch
		{
			// 切场景或退出存档时忽略已释放的 NetField 状态。
		}
		finally
		{
			SavedThresholds.Clear();
		}
	}

	/// <summary>
	/// 仅在 <see cref="Woods"/> 秘密森林野餐正式约会/求婚激活时每帧由 FormalDateService.OnUpdateTicked 调用。
	/// </summary>
	public static void UpdateTicked(Vector2 picnicCenterWorld)
	{
		if (!Context.IsWorldReady || Game1.player == null || Game1.currentLocation is not Woods woods || woods.characters == null || woods.Map == null)
		{
			Reset();
			return;
		}

		IsPeaceActive = true;

		if (Game1.player.buffs != null && Game1.player.buffs.IsApplied(SlimedBuffId))
		{
			Game1.player.buffs.Remove(SlimedBuffId);
		}

		const float safeRadiusSq = SafeRadiusPixels * SafeRadiusPixels;
		var chars = woods.characters;
		for (int i = 0; i < chars.Count; i++)
		{
			if (chars[i] is not GreenSlime slime || slime.Health <= 0)
			{
				continue;
			}

			if (!SavedThresholds.ContainsKey(slime) && slime.moveTowardPlayerThreshold != null)
			{
				SavedThresholds[slime] = slime.moveTowardPlayerThreshold.Value;
			}

			slime.focusedOnFarmers = false;
			slime.IsWalkingTowardPlayer = false;
			if (slime.moveTowardPlayerThreshold != null)
			{
				slime.moveTowardPlayerThreshold.Value = 0;
			}
			slime.timeSinceLastJump = 0;

			Vector2 slimeCenter = new Vector2(slime.Position.X + 32f, slime.Position.Y + 32f);
			Vector2 delta = slimeCenter - picnicCenterWorld;
			float distSq = delta.LengthSquared();
			if (distSq >= safeRadiusSq)
			{
				continue;
			}

			Vector2 dir = distSq > 1f
				? delta / MathF.Sqrt(distSq)
				: FallbackDirs[0];

			slime.xVelocity = dir.X * NudgeSpeed;
			slime.yVelocity = dir.Y * NudgeSpeed;

			Vector2 candidate = slime.Position + dir * NudgeSpeed;
			if (IsWalkableTile(woods, candidate))
			{
				slime.Position = candidate;
			}
			else
			{
				for (int d = 0; d < FallbackDirs.Length; d++)
				{
					Vector2 altDir = FallbackDirs[d];
					Vector2 altPos = slime.Position + altDir * NudgeSpeed;
					if (IsWalkableTile(woods, altPos))
					{
						slime.xVelocity = altDir.X * NudgeSpeed;
						slime.yVelocity = altDir.Y * NudgeSpeed;
						slime.Position = altPos;
						break;
					}
				}
			}
		}
	}

	private static bool IsWalkableTile(Woods woods, Vector2 worldPos)
	{
		if (woods.Map == null)
		{
			return false;
		}
		int tx = (int)MathF.Floor((worldPos.X + 32f) / 64f);
		int ty = (int)MathF.Floor((worldPos.Y + 32f) / 64f);
		if (tx < 0 || ty < 0)
		{
			return false;
		}
		Vector2 tile = new Vector2(tx, ty);
		return woods.isTileOnMap(tile) && woods.isTilePassable(tile) && !woods.isWaterTile(tx, ty);
	}
}
