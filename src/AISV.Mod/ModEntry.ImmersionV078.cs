using System;
using System.IO;
using AISV.Core.Apps;
using AISV.Core.Dialogue;
using AISV.Core.Text;
using AISV.Game.Phone;
using AISV.Game.Social;
using AISV.UI.Shell;
using AISV.UI.Theme;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace AISV.Mod;

/// <summary>v0.7.8 分级 HUD 通知浮层、纯净沉浸模式、皮肤控制台切换与经营简报导出接线。</summary>
public sealed partial class ModEntry
{
	private TieredNoticeOverlay? _noticeOverlay;

	private void InitImmersionV078(IModHelper helper, ConversationLog _)
	{
		_noticeOverlay = new TieredNoticeOverlay
		{
			OnClickRoute = OpenShellRouteV078
		};

		Notices.OnQueued -= OnNoticeQueuedV078;
		Notices.OnQueued += OnNoticeQueuedV078;
		Notices.OnOverlayCleared -= OnNoticeClearedV078;
		Notices.OnOverlayCleared += OnNoticeClearedV078;
		SyncNoticeSuppressionV078();
		Hearth.UseSkin(ResolveConfiguredSkinV078());

		_shell.ExportFarmReport = ExportFarmReportV078;
		_shell.StrongUnreadCount = () => (_messenger?.Unread.Count ?? 0) + ((_residents?.Unread ?? 0) > 0 ? 1 : 0) + (_noticeOverlay?.Feed.UnreadStrongCount ?? 0);
		_shell.ToggleImmersion = enabled => SetImmersionModeV078(enabled, showToast: true);
		_shell.ApplySkin = ApplySkinV078;

		helper.Events.Display.RenderedHud += OnImmersionRenderedHud;
		helper.Events.GameLoop.UpdateTicked += OnImmersionUpdateTicked;
		helper.Events.Input.ButtonPressed += OnImmersionButtonPressed;
		helper.Events.Display.MenuChanged += OnImmersionMenuChanged;
		helper.Events.GameLoop.ReturnedToTitle += OnImmersionReturnedToTitle;

		helper.ConsoleCommands.Add(
			"aisv_v078_skin",
			"切换 v0.7.8 外壳外观并打开/刷新外壳预览。\n用法：aisv_v078_skin <cottage|forest|starry>",
			(_, args) => SkinV078Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v078_notice",
			"在左上角同时预览一条可点击的强提醒卡片与一条 2 秒弱提示窄条。\n用法：aisv_v078_notice",
			(_, _) => NoticeV078Command());
		helper.ConsoleCommands.Add(
			"aisv_v078_immersion",
			"切换或设置 v0.7.8 纯净沉浸模式并显示 1.8 秒轻量浮条。\n用法：aisv_v078_immersion [on|off]",
			(_, args) => ImmersionV078Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v078_export",
			"立即导出当天农场与小镇经营简报 Markdown 文件并输出路径与大小。\n用法：aisv_v078_export",
			(_, _) => ExportV078Command());

		_log.Debug("已挂载 v0.7.8 分级通知浮层与纯净沉浸模式模块。");
	}

	private void SetImmersionModeV078(bool enabled, bool showToast)
	{
		_config.ImmersionMode = enabled;
		SaveConfig(_config);
		SyncNoticeSuppressionV078();
		if (enabled)
		{
			_noticeOverlay?.Clear();
		}
		if (showToast)
		{
			_noticeOverlay?.ShowImmersionToast(enabled, _config.KeyImmersion);
		}
	}

	private void SyncNoticeSuppressionV078()
	{
		Notices.SuppressChatBox = _noticeOverlay != null;
	}

	private string ResolveConfiguredSkinV078()
		=> string.IsNullOrWhiteSpace(_config.ShellSkin) ? "cottage" : _config.ShellSkin;

	private string ApplySkinV078(string skin)
	{
		string normalized = (skin ?? string.Empty).Trim().ToLowerInvariant() switch
		{
			"forest" => "forest",
			"starry" => "starry",
			_ => "cottage"
		};
		_config.ShellSkin = normalized;
		Hearth.UseSkin(ResolveConfiguredSkinV078());
		SaveConfig(_config);
		string displayName = normalized switch
		{
			"forest" => Tr.Get("desk.skin.forest", "森林"),
			"starry" => Tr.Get("desk.skin.starry", "星夜"),
			_ => Tr.Get("desk.skin.cottage", "木屋")
		};
		return Tr.Get("desk.skinChanged", "界面外观已切换为：{{skin}}", ("skin", displayName));
	}

	private void OpenShellRouteV078(string route)
	{
		if (string.IsNullOrWhiteSpace(route))
		{
			return;
		}
		OpenShell(route.Trim());
	}

	private string? ExportFarmReportV078()
	{
		if (FarmReportExporter.TryExport(Helper.DirectoryPath, _mart, _market, _social, out string path, out string err))
		{
			string fileName = Path.GetFileName(path);
			Notices.QueueSilent(
				Tr.Get("shell.export.done", "简报已导出至 {{file}}", ("file", fileName)),
				Tr.Get("shell.export.title", "经营简报"));
			return path;
		}

		string reason = string.IsNullOrWhiteSpace(err) ? Tr.Get("shell.export.failUnknown", "导出失败") : err;
		Notices.QueueStrong(
			Tr.Get("shell.export.fail", "简报导出失败：{{err}}", ("err", reason)),
			Tr.Get("shell.export.title", "经营简报"));
		return null;
	}

	private void OnNoticeQueuedV078(NoticeTier tier, string title, string body, string route)
	{
		if (_noticeOverlay == null || !Context.IsWorldReady)
		{
			return;
		}
		_noticeOverlay.Push(tier, title, body, route, ShellLayout.ParseDndMode(_config.NoticeMode), _config.ImmersionMode);
	}

	private void OnNoticeClearedV078()
	{
		_noticeOverlay?.Clear();
	}

	private void OnImmersionUpdateTicked(object? sender, UpdateTickedEventArgs e)
	{
		if (_noticeOverlay == null || !Context.IsWorldReady)
		{
			return;
		}
		double dt = Game1.activeClickableMenu != null || Game1.eventUp || Game1.dialogueUp
			? 0.0
			: Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0);
		_noticeOverlay.Update(dt, ShellLayout.ParseDndMode(_config.NoticeMode), _config.ImmersionMode);
	}

	private void OnImmersionRenderedHud(object? sender, RenderedHudEventArgs e)
	{
		if (_noticeOverlay == null
			|| !Context.IsWorldReady
			|| !Game1.displayHUD
			|| Game1.eventUp
			|| Game1.dialogueUp
			|| Game1.activeClickableMenu != null)
		{
			return;
		}
		_noticeOverlay.Draw(e.SpriteBatch);
	}

	private void OnImmersionButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (_noticeOverlay == null
			|| !Context.IsWorldReady
			|| Game1.activeClickableMenu != null
			|| Game1.eventUp
			|| Game1.dialogueUp
			|| !Game1.displayHUD
			|| e.Button != SButton.MouseLeft
			|| Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}

		if (_noticeOverlay.TryClick(Game1.getMouseX(), Game1.getMouseY(), out string route) && !string.IsNullOrWhiteSpace(route))
		{
			Helper.Input.Suppress(e.Button);
			Game1.playSound("smallSelect");
		}
	}

	private void OnImmersionMenuChanged(object? sender, MenuChangedEventArgs e)
	{
		if (e.OldMenu != null && e.NewMenu == null)
		{
			Hearth.UseSkin(ResolveConfiguredSkinV078());
			SyncNoticeSuppressionV078();
		}
	}

	private void OnImmersionReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
	{
		Notices.Clear();
		_noticeOverlay?.Clear();
	}

	private void SkinV078Command(string[] args)
	{
		string raw = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : string.Empty;
		if (raw is not ("cottage" or "forest" or "starry"))
		{
			_log.Info("用法：aisv_v078_skin <cottage|forest|starry>");
			return;
		}

		_config.ShellSkin = raw;
		Hearth.UseSkin(ResolveConfiguredSkinV078());
		SaveConfig(_config);
		if (Context.IsWorldReady && _saveData.Current != null && Game1.activeClickableMenu is not ShellMenu)
		{
			OpenShell("");
		}
		_log.Info($"已切换外壳外观为 {raw}（全局常驻主题：{Hearth.CurrentSkin}）。");
	}

	private void NoticeV078Command()
	{
		if (!Context.IsWorldReady || _noticeOverlay == null)
		{
			_log.Info("先进存档。");
			return;
		}

		Notices.Clear();
		_noticeOverlay.Clear();
		Notices.QueueStrong("美食探店大成功：今日手工艺品客流翻倍！", "探店热点", "mart");
		Notices.QueueSilent("阿比盖尔更新了一则日记动态", "镇上轻提示");
		_log.Info($"已推送 v0.7.8 强/弱分级通知预览（未读强提醒：{_noticeOverlay.Feed.UnreadStrongCount}）。");
	}

	private void ImmersionV078Command(string[] args)
	{
		bool next;
		if (args.Length == 0)
		{
			next = !_config.ImmersionMode;
		}
		else
		{
			string arg = args[0].Trim().ToLowerInvariant();
			if (arg is "on" or "true" or "1")
			{
				next = true;
			}
			else if (arg is "off" or "false" or "0")
			{
				next = false;
			}
			else
			{
				_log.Info("用法：aisv_v078_immersion [on|off]");
				return;
			}
		}

		SetImmersionModeV078(next, showToast: true);
		_log.Info($"纯净沉浸模式已{(next ? "开启" : "关闭")}。");
	}

	private void ExportV078Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("先进存档。");
			return;
		}

		if (FarmReportExporter.TryExport(Helper.DirectoryPath, _mart, _market, _social, out string path, out string err))
		{
			long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;
			_log.Info($"农场经营简报已导出：{path}（{bytes} 字节）");
		}
		else
		{
			_log.Warn($"农场经营简报导出失败：{err}");
		}
	}
}
