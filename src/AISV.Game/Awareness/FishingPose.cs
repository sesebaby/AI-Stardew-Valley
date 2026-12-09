using System;
using System.Collections.Generic;
using System.Reflection;
using AISV.Core.Diagnostics;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.Game.Awareness;

/// <summary>
/// 多 NPC 同时钓鱼的握竿姿态与同层鱼竿绘制挂钩。
/// 仅在存在活跃钓鱼 NPC 时挂载 <see cref="NPC.draw(SpriteBatch, float)"/> Prefix，全部收竿后自动摘除；
/// 贴图归属外部缓存（如 NpcLooks），此处只登记引用，不误释放任何共享贴图。
/// </summary>
internal static class FishingPose
{
	private const float Height = 128f;

	private const float AnchorY = 0.75f;

	private static readonly MethodInfo? Target = AccessTools.Method(typeof(NPC), nameof(NPC.draw), new[] { typeof(SpriteBatch), typeof(float) });

	private static readonly MethodInfo? PrefixMethod = AccessTools.Method(typeof(FishingPose), nameof(Prefix));

	private static readonly object Sync = new();

	private static readonly Dictionary<NPC, Texture2D> Active = new();

	private static readonly Dictionary<NPC, Action<SpriteBatch, float, bool>> RigDrawers = new();

	private static Harmony? _harmony;

	private static ILog _log = NullLog.Instance;

	private static Func<string, Texture2D?>? _poseProvider;

	private static bool _patched;

	public static void Configure(Harmony harmony, ILog log)
	{
		lock (Sync)
		{
			_harmony = harmony;
			_log = log;
			if (Active.Count > 0 || RigDrawers.Count > 0)
			{
				EnsurePatchedLocked();
			}
		}
	}

	/// <summary>登记正面握竿姿势图查找器（由 FishingCompanion 在初始化时注入，供同伴钓鱼共用）。</summary>
	public static void SetPoseProvider(Func<string, Texture2D?>? provider)
	{
		lock (Sync)
		{
			_poseProvider = provider;
		}
	}

	/// <summary>按 NPC 名称查找正面握竿姿势图；找不到或已释放返回 null。</summary>
	public static Texture2D? ResolvePose(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		Func<string, Texture2D?>? provider;
		lock (Sync)
		{
			provider = _poseProvider;
		}
		Texture2D? tex = provider?.Invoke(npcName);
		return tex is { IsDisposed: false } ? tex : null;
	}

	/// <summary>该 NPC 当前是否正由正面握竿姿势图接管绘制（仅面朝下 FacingDirection == 2 时使用正面贴图，朝左/右/上保留原版对应朝向贴图）。</summary>
	public static bool IsShowing(NPC? npc)
	{
		if (npc == null || npc.FacingDirection != 2 || Game1.eventUp || Game1.currentLocation?.currentEvent != null)
		{
			return false;
		}
		lock (Sync)
		{
			return _patched && Active.TryGetValue(npc, out Texture2D? tex) && tex is { IsDisposed: false };
		}
	}

	/// <summary>
	/// 计算鱼竿与鱼线的绘制层级：面朝上（FacingDirection == 0）严格低于 NPC（含 Position.Y 与 npcDepth），
	/// 使鱼竿与鱼线自然落在 NPC 背面不穿模；其余方向略高于 NPC 落在手前。
	/// </summary>
	public static float ComputeRigDepth(NPC npc, float npcDepth)
	{
		if (npc.FacingDirection == 0)
		{
			return Math.Max(0.0001f, Math.Min(npc.Position.Y / 10000f, npcDepth) - 0.001f);
		}
		return Math.Min(0.999f, npcDepth + 0.001f);
	}

	/// <summary>为单个 NPC 登记正面握竿姿势贴图，首次登记时安装 Harmony Prefix。</summary>
	public static void Begin(NPC npc, Texture2D texture)
	{
		if (npc == null || texture is not { IsDisposed: false })
		{
			return;
		}
		lock (Sync)
		{
			Active[npc] = texture;
			EnsurePatchedLocked();
		}
	}

	/// <summary>同时登记可选的握竿姿势贴图与同层鱼竿绘制回调（在 FrontToBack 批次内绘制，确保朝上遮挡层级准确）。</summary>
	public static void Begin(NPC npc, Texture2D? texture, Action<SpriteBatch, float, bool>? drawRig)
	{
		if (npc == null)
		{
			return;
		}
		lock (Sync)
		{
			if (texture is { IsDisposed: false })
			{
				Active[npc] = texture;
			}
			else
			{
				Active.Remove(npc);
			}
			if (drawRig != null)
			{
				RigDrawers[npc] = drawRig;
			}
			else
			{
				RigDrawers.Remove(npc);
			}
			if (Active.Count > 0 || RigDrawers.Count > 0)
			{
				EnsurePatchedLocked();
			}
			else
			{
				UnpatchIfEmptyLocked();
			}
		}
	}

	/// <summary>移除单个 NPC 的钓鱼登记；仅当所有钓鱼 NPC 都收竿时摘除补丁。</summary>
	public static void End(NPC? npc)
	{
		if (npc == null)
		{
			return;
		}
		lock (Sync)
		{
			Active.Remove(npc);
			RigDrawers.Remove(npc);
			UnpatchIfEmptyLocked();
		}
	}

	/// <summary>清空全部登记条目并安全摘除补丁（用于日终、读档、回标题兜底）。</summary>
	public static void Clear()
	{
		lock (Sync)
		{
			Active.Clear();
			RigDrawers.Clear();
			UnpatchIfEmptyLocked();
		}
	}

	/// <summary>兼容旧调用签名：等价于 <see cref="Begin(NPC, Texture2D)"/>。</summary>
	public static void Show(NPC npc, Texture2D texture) => Begin(npc, texture);

	/// <summary>兼容旧调用签名：仅结束单个 NPC。</summary>
	public static void Hide(NPC npc) => End(npc);

	/// <summary>兼容旧调用签名：等价于 <see cref="Clear"/>。</summary>
	public static void Hide() => Clear();

	private static void EnsurePatchedLocked()
	{
		if (_patched || _harmony == null || Target == null || PrefixMethod == null)
		{
			return;
		}
		try
		{
			_harmony.Patch(Target, prefix: new HarmonyMethod(PrefixMethod));
			_patched = true;
		}
		catch (Exception ex)
		{
			_log.Warn("陪钓姿势画不了，用平常的样子：" + ex.Message);
		}
	}

	private static void UnpatchIfEmptyLocked()
	{
		if (!_patched || Active.Count > 0 || RigDrawers.Count > 0 || _harmony == null || Target == null || PrefixMethod == null)
		{
			return;
		}
		try
		{
			_harmony.Unpatch(Target, PrefixMethod);
		}
		catch (Exception ex)
		{
			_log.Warn("摘陪钓姿势的钩子失败：" + ex.Message);
		}
		_patched = false;
	}

	private static void RemoveActiveOnly(NPC npc)
	{
		lock (Sync)
		{
			Active.Remove(npc);
			UnpatchIfEmptyLocked();
		}
	}

	private static void RemoveRigOnly(NPC npc)
	{
		lock (Sync)
		{
			RigDrawers.Remove(npc);
			UnpatchIfEmptyLocked();
		}
	}

	private static bool Prefix(NPC __instance, SpriteBatch __0, float __1)
	{
		if (Game1.eventUp || Game1.currentLocation?.currentEvent != null)
		{
			return true;
		}
		Texture2D? texture;
		Action<SpriteBatch, float, bool>? rig;
		lock (Sync)
		{
			Active.TryGetValue(__instance, out texture);
			RigDrawers.TryGetValue(__instance, out rig);
		}
		if (texture == null && rig == null)
		{
			return true;
		}
		if (__instance.IsInvisible)
		{
			return true;
		}
		float npcDepth = Math.Max(0.002f, __instance.drawOnTop ? 0.991f : __instance.StandingPixel.Y / 10000f);
		if (rig != null)
		{
			try
			{
				rig(__0, npcDepth, ReferenceEquals(__0, Game1.spriteBatch));
			}
			catch (Exception ex)
			{
				RemoveRigOnly(__instance);
				_log.Warn("钓鱼鱼竿画失败：" + ex.Message);
			}
		}
		// 仅面朝下（FacingDirection == 2）使用正面握竿贴图；朝左/右/上保留原版对应朝向贴图以免侧钓时人物正对镜头穿帮。
		if (texture is not { IsDisposed: false } || __instance.FacingDirection != 2)
		{
			return true;
		}
		try
		{
			// 与原版 NPC.draw（Character.getLocalPosition）及 DrawRig 的 hand 计算保持一致：累加一次 yJumpOffset（负值向上）与 drawOffset。
			Vector2 position = Game1.GlobalToLocal(Game1.viewport, __instance.Position)
				+ __instance.drawOffset
				+ new Vector2(__instance.GetSpriteWidthForPositioning() * 4 / 2, __instance.GetBoundingBox().Height / 2 + __instance.yJumpOffset);
			if (__instance.shakeTimer > 0)
			{
				position += new Vector2(Game1.random.Next(-1, 2), Game1.random.Next(-1, 2));
			}
			__0.Draw(texture, position, null, Color.White * __1, 0f, new Vector2(texture.Width / 2f, texture.Height * AnchorY), Height / texture.Height, SpriteEffects.None, npcDepth);
			if (!Game1.eventUp)
			{
				__instance.DrawEmote(__0);
			}
			return false;
		}
		catch (Exception ex)
		{
			RemoveActiveOnly(__instance);
			_log.Warn("陪钓姿势画失败，换回平常的样子：" + ex.Message);
			return true;
		}
	}
}
