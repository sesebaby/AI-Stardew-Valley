using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using Microsoft.Xna.Framework;
using StardewValley;

namespace AISV.Game.Social;

/// <summary>
/// 给玩家的小提示（八卦出来了、日记更新了、晚上整理没成功……）。
/// 后台结果回到主线程时先排队，下一帧合成一句显示；同样的话只说一次。
/// </summary>
public static class Notices
{
	public static readonly Color Normal = new Color(255, 215, 0);

	public static readonly Color Warning = new Color(255, 165, 0);

	private static readonly List<(string Text, Color Color)> Pending = new List<(string, Color)>();

	/// <summary>分档横幅通知入队事件：(分级, 标题, 正文, 路由)。</summary>
	public static event Action<NoticeTier, string, string, string>? OnQueued;

	/// <summary>清空待显示通知及横幅覆盖层时触发。</summary>
	public static event Action? OnOverlayCleared;

	/// <summary>启用分级横幅或沉浸模式时屏蔽聊天框重复刷屏。</summary>
	public static bool SuppressChatBox { get; set; }

	private static bool ShouldSuppressChatBox => SuppressChatBox && OnQueued != null;

	public static void Queue(string text) => Queue(text, Normal);

	public static void Queue(string text, Color color) => EnqueueInternal(TierForColor(color), text, null, null, color);

	/// <summary>投递强提醒通知（如重要提示、异常告警或直达路由通知）。</summary>
	public static void QueueStrong(string text, string? title = null, string? route = null) =>
		EnqueueInternal(NoticeTier.Strong, text, title, route, Warning);

	/// <summary>投递轻提醒通知（如日记更新、常规动态）。</summary>
	public static void QueueSilent(string text, string? title = null) =>
		EnqueueInternal(NoticeTier.Silent, text, title, null, Normal);

	/// <summary>马上显示一句（八卦正文这类要单独一行的）。</summary>
	public static void ShowNow(string text, Color? color = null)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string cleanText = text.Trim();
		Color effectiveColor = color ?? Normal;
		OnQueued?.Invoke(TierForColor(effectiveColor), string.Empty, cleanText, string.Empty);
		Show(cleanText, effectiveColor);
	}

	/// <summary>每帧调：把排队的按颜色合成一句显示。</summary>
	public static void Flush()
	{
		if (Pending.Count == 0)
		{
			return;
		}
		List<(string Text, Color Color)> list = Pending.DistinctBy(p => (p.Text.ToLowerInvariant(), p.Color.PackedValue)).ToList();
		Pending.Clear();
		if (ShouldSuppressChatBox)
		{
			return;
		}
		foreach (IGrouping<uint, (string Text, Color Color)> group in list.GroupBy(p => p.Color.PackedValue))
		{
			Show("AI星露谷：" + string.Join("；", group.Select(p => p.Text.TrimEnd('。'))) + "。", group.First().Color);
		}
	}

	public static void Clear()
	{
		Pending.Clear();
		OnOverlayCleared?.Invoke();
	}

	private static void EnqueueInternal(NoticeTier tier, string text, string? title, string? route, Color color)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string cleanText = text.Trim();
		string cleanTitle = title?.Trim() ?? string.Empty;
		string cleanRoute = route?.Trim() ?? string.Empty;
		if (!ShouldSuppressChatBox)
		{
			Pending.Add((cleanText, color));
		}
		OnQueued?.Invoke(tier, cleanTitle, cleanText, cleanRoute);
	}

	private static NoticeTier TierForColor(Color color) => color.PackedValue == Warning.PackedValue ? NoticeTier.Strong : NoticeTier.Silent;

	private static void Show(string text, Color color)
	{
		if (ShouldSuppressChatBox)
		{
			return;
		}
		if (Game1.chatBox != null)
		{
			Game1.chatBox.addMessage(text, color);
		}
		else
		{
			Game1.addHUDMessage(new HUDMessage(text, 3));
		}
	}
}
