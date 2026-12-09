using System;
using System.Collections.Generic;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.News;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Social;

/// <summary>
/// 周六《鹈鹕镇周报》街头采访：10:00–17:00 在镇上指派一位轮值成年记者，头顶显示像素笔记本徽章，
/// 玩家对话时可答复 3 条当季原话之一并排入周日出刊的采访栏目。
/// </summary>
public sealed class ReporterInterviewService
{
	private static readonly string[] PreferredReporters = { "Elliott", "Penny", "Leah", "Haley", "Lewis" };

	private static readonly string[] NotebookRows =
	{
		"............",
		".kkkkkkkkkk.",
		".kPPPPPPPPk.",
		".kPkkPPkkPk.",
		".kPPPPPPPPk.",
		".kPkkkkkPPk.",
		".kPPPPPPPrk.",
		".kPkkkkkPrk.",
		".kPPPPPPPpk.",
		".kPkkkPPPPk.",
		".kkkkkkkkkk.",
		"............"
	};

	private static Texture2D? _notebookTex;

	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly NpcDirectory _npcs;

	private readonly ILog _log;

	private string? _debugOverrideNpc;

	private int _tickCounter;

	private string _cachedLabel = "";

	private Vector2 _cachedLabelSize;

	public ReporterInterviewService(Func<ModConfig> config, Func<DocumentStore?> store, NpcDirectory npcs, ILog log)
	{
		_config = config;
		_store = store;
		_npcs = npcs;
		_log = log;
	}

	public Action? InterviewSaved { get; set; }

	public NetSync? Net { get; set; }

	public string? ActiveReporterName { get; private set; }

	public bool Enabled => _config() is { ModOn: true, GazetteOn: true };

	private WeeklyNewsDeskData? Desk
	{
		get
		{
			DocumentStore? store = _store();
			if (store == null)
			{
				return null;
			}
			WeeklyNewsDeskData data = store.Get(WeeklyNewsDesk.Path, WeeklyNewsDesk.Doc);
			WeeklyNewsDesk.Tidy(data);
			return data;
		}
	}

	public bool HasPendingInterviewToday
	{
		get
		{
			if (!Enabled || !Context.IsWorldReady || !Context.IsMainPlayer || Desk is not { } desk)
			{
				return false;
			}
			if (desk.PendingInterview != null)
			{
				return false;
			}
			if (!string.IsNullOrWhiteSpace(_debugOverrideNpc))
			{
				return true;
			}
			if (!WeeklyNewsDesk.IsInterviewDay(Game1.dayOfMonth) || !WeeklyNewsDesk.IsInterviewHours(Game1.timeOfDay))
			{
				return false;
			}
			int issue = WeeklyNewsRules.IssueNumber(Game1.dayOfMonth, Game1.currentSeason ?? "spring", Game1.year);
			return desk.LastInterviewWeek < issue;
		}
	}

	public void OnSaveLoaded()
	{
		_debugOverrideNpc = null;
		ActiveReporterName = null;
		_tickCounter = 0;
	}

	public void OnReturnedToTitle()
	{
		_debugOverrideNpc = null;
		ActiveReporterName = null;
		_tickCounter = 0;
	}

	public void OnDayStarted()
	{
		_debugOverrideNpc = null;
		ActiveReporterName = null;
		_tickCounter = 0;
		RefreshReporter(Game1.currentLocation);
	}

	public void RefreshForLocation(GameLocation? loc) => RefreshReporter(loc);

	/// <summary>每约 30 tick 检查并刷新一次在场记者状态（稳态零堆分配）。</summary>
	public void UpdateTicked()
	{
		if (!Context.IsWorldReady || Game1.paused)
		{
			return;
		}
		if (++_tickCounter % 30 != 0)
		{
			return;
		}
		RefreshReporter(Game1.currentLocation);
	}

	/// <summary>在世界坐标系（RenderedWorld）于记者头顶绘制零分配像素笔记本徽章与「周报采访」气泡。</summary>
	public void DrawWorldCue(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.eventUp || Game1.isFestival() || Game1.currentLocation is not { } here
			|| string.IsNullOrWhiteSpace(ActiveReporterName) || !HasPendingInterviewToday
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed || Game1.smallFont == null)
		{
			return;
		}

		NPC? reporter = FindInLocation(here, ActiveReporterName);
		if (reporter == null || reporter.IsInvisible || reporter.isSleeping.Value || !_npcs.IsEnabled(reporter.Name))
		{
			return;
		}

		Texture2D pixel = Game1.staminaRect;
		Texture2D icon = EnsureNotebookTexture(b.GraphicsDevice);

		string label = Tr.Get("news.interview.cue", "周报采访");
		if (!string.Equals(_cachedLabel, label, StringComparison.Ordinal))
		{
			_cachedLabel = label;
			_cachedLabelSize = Game1.smallFont.MeasureString(label);
		}

		const float textScale = 1.0f;
		const int iconSize = 24;
		const int padX = 8;
		const int padY = 5;
		const int gap = 5;

		int textW = (int)MathF.Ceiling(_cachedLabelSize.X * textScale);
		int textH = (int)MathF.Ceiling(_cachedLabelSize.Y * textScale);
		int contentH = Math.Max(iconSize, textH);
		int pillW = padX * 2 + iconSize + gap + textW;
		int pillH = padY * 2 + contentH;

		float seconds = (float)(Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0);
		float bob = MathF.Sin(seconds * 4.2f) * 2f;
		float spriteW = (reporter.Sprite?.SpriteWidth ?? 16) * 2f * reporter.Scale;
		float spriteH = (reporter.Sprite?.SpriteHeight ?? 32) * 4f * reporter.Scale;
		Vector2 worldPos = reporter.Position + new Vector2(spriteW, -spriteH - 28f + bob);
		Vector2 screen = Game1.GlobalToLocal(Game1.viewport, worldPos);

		int pillX = (int)MathF.Round(screen.X - pillW * 0.5f);
		int pillY = (int)MathF.Round(screen.Y - pillH);

		Color borderDark = new Color(64, 42, 26);
		Color borderAccent = new Color(188, 134, 68);
		Color paperBg = new Color(252, 244, 224);
		Color ink = new Color(56, 38, 24);

		// 外描边 + 暖金内框 + 羊皮纸底
		b.Draw(pixel, new Rectangle(pillX - 2, pillY - 2, pillW + 4, pillH + 4), null, borderDark * 0.94f, 0f, Vector2.Zero, SpriteEffects.None, 0.986f);
		b.Draw(pixel, new Rectangle(pillX - 1, pillY - 1, pillW + 2, pillH + 2), null, borderAccent * 0.95f, 0f, Vector2.Zero, SpriteEffects.None, 0.987f);
		b.Draw(pixel, new Rectangle(pillX, pillY, pillW, pillH), null, paperBg * 0.97f, 0f, Vector2.Zero, SpriteEffects.None, 0.988f);

		// 底部小三角指示尖
		b.Draw(pixel, new Rectangle(pillX + pillW / 2 - 4, pillY + pillH, 8, 3), null, borderDark * 0.92f, 0f, Vector2.Zero, SpriteEffects.None, 0.986f);
		b.Draw(pixel, new Rectangle(pillX + pillW / 2 - 2, pillY + pillH + 3, 4, 2), null, borderDark * 0.92f, 0f, Vector2.Zero, SpriteEffects.None, 0.986f);

		// 12×12 像素笔记本图标
		int iconX = pillX + padX;
		int iconY = pillY + (pillH - iconSize) / 2;
		b.Draw(icon, new Rectangle(iconX, iconY, iconSize, iconSize), null, Color.White, 0f, Vector2.Zero, SpriteEffects.None, 0.989f);

		// 文字
		int textX = iconX + iconSize + gap;
		int textY = pillY + (pillH - textH) / 2;
		b.DrawString(Game1.smallFont, label, new Vector2(textX, textY), ink, 0f, Vector2.Zero, textScale, SpriteEffects.None, 0.990f);
	}

	/// <summary>如果目标村民正是当前待采记者，则弹出周报采访问答框。</summary>
	public bool TryStartInterview(NPC npc)
	{
		if (npc == null || !HasPendingInterviewToday || Game1.currentLocation == null || Game1.activeClickableMenu != null)
		{
			return false;
		}
		if (!string.Equals(npc.Name, ActiveReporterName, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (!IsEligibleReporter(npc, allowBusy: !string.IsNullOrWhiteSpace(_debugOverrideNpc)))
		{
			return false;
		}

		string reporterDisplay = _npcs.Names.Display(npc.Name);
		(string Question, string[] Quotes) prompt = BuildQuestionAndOptions(reporterDisplay);

		Response[] responses = new Response[prompt.Quotes.Length + 1];
		for (int i = 0; i < prompt.Quotes.Length; i++)
		{
			responses[i] = new Response("opt_" + i, TextTools.CleanForGame(prompt.Quotes[i]));
		}
		responses[prompt.Quotes.Length] = new Response("cancel", Tr.Get("news.interview.skip", "暂时没空"));

		Game1.currentLocation.createQuestionDialogue(
			TextTools.CleanForGame(prompt.Question),
			responses,
			(_, answer) => OnAnswered(npc, reporterDisplay, prompt.Question, prompt.Quotes, answer));
		return true;
	}

	/// <summary>调试命令立即指派一位在场记者进入采访待命状态（忽略周六与时段限制）。</summary>
	public string ForceOfferNow(string? preferredNpc = null, bool preferTown = false)
	{
		if (!Context.IsWorldReady || _store() == null)
		{
			return "请先进入存档。";
		}
		if (!Context.IsMainPlayer)
		{
			return "仅房主可以发起周报采访指派。";
		}
		if (!Enabled)
		{
			return "《鹈鹕镇周报》未开启。";
		}

		NPC? chosen = null;
		if (!string.IsNullOrWhiteSpace(preferredNpc))
		{
			NPC? candidate = GameState.FindNpc(preferredNpc.Trim());
			if (IsEligibleReporter(candidate, allowBusy: true))
			{
				chosen = candidate;
			}
		}

		if (chosen == null && !preferTown && Game1.currentLocation != null)
		{
			chosen = PickFromLocation(Game1.currentLocation, 0, allowBusy: false);
		}
		if (chosen == null && Game1.getLocationFromName("Town") is { } town)
		{
			chosen = PickFromLocation(town, 0, allowBusy: false);
		}
		if (chosen == null)
		{
			foreach (string name in PreferredReporters)
			{
				NPC? candidate = GameState.FindNpc(name);
				if (IsEligibleReporter(candidate, allowBusy: true))
				{
					chosen = candidate;
					break;
				}
			}
		}
		if (chosen == null)
		{
			foreach (NPC candidate in Utility.getAllVillagers())
			{
				if (IsEligibleReporter(candidate, allowBusy: true))
				{
					chosen = candidate;
					break;
				}
			}
		}
		if (chosen == null)
		{
			return "当前地图和镇上都没有适合出任采访记者的成年村民。";
		}

		if (Desk is { } desk)
		{
			desk.PendingInterview = null;
			desk.LastInterviewWeek = -1;
			_store()?.MarkDirty(WeeklyNewsDesk.Path);
		}

		_debugOverrideNpc = chosen.Name;
		ActiveReporterName = chosen.Name;
		return $"已指派 {_npcs.Names.Display(chosen.Name)}（{chosen.currentLocation?.Name ?? "未知"}）出任周报采访记者，头顶已亮起「周报采访」徽章。";
	}

	// ---------------- 内部实现 ----------------

	private void RefreshReporter(GameLocation? currentLoc)
	{
		if (!HasPendingInterviewToday)
		{
			ActiveReporterName = null;
			return;
		}

		if (!string.IsNullOrWhiteSpace(_debugOverrideNpc))
		{
			NPC? debugNpc = currentLoc != null ? FindInLocation(currentLoc, _debugOverrideNpc) : null;
			debugNpc ??= GameState.FindNpc(_debugOverrideNpc);
			if (IsEligibleReporter(debugNpc, allowBusy: true))
			{
				ActiveReporterName = debugNpc!.Name;
				return;
			}
			if (!WeeklyNewsDesk.IsInterviewDay(Game1.dayOfMonth) || !WeeklyNewsDesk.IsInterviewHours(Game1.timeOfDay))
			{
				ActiveReporterName = null;
				return;
			}
		}

		GameLocation? town = Game1.getLocationFromName("Town");
		if (town == null)
		{
			ActiveReporterName = null;
			return;
		}

		if (!string.IsNullOrWhiteSpace(ActiveReporterName))
		{
			NPC? current = FindInLocation(town, ActiveReporterName);
			if (IsEligibleReporter(current, allowBusy: false))
			{
				return;
			}
		}

		int issue = WeeklyNewsRules.IssueNumber(Game1.dayOfMonth, Game1.currentSeason ?? "spring", Game1.year);
		NPC? picked = PickFromLocation(town, Math.Max(0, issue - 1), allowBusy: false);
		ActiveReporterName = picked?.Name;
	}

	private NPC? PickFromLocation(GameLocation location, int rotationOffset, bool allowBusy)
	{
		for (int i = 0; i < PreferredReporters.Length; i++)
		{
			string name = PreferredReporters[(rotationOffset + i) % PreferredReporters.Length];
			NPC? candidate = FindInLocation(location, name);
			if (IsEligibleReporter(candidate, allowBusy))
			{
				return candidate;
			}
		}

		foreach (NPC npc in location.characters)
		{
			if (IsEligibleReporter(npc, allowBusy))
			{
				return npc;
			}
		}
		return null;
	}

	private bool IsEligibleReporter(NPC? npc, bool allowBusy)
	{
		if (npc == null || !npc.IsVillager || NpcBusy.IsStandIn(npc))
		{
			return false;
		}
		if (ChildSafety.IsChild(npc.Name, npc.Age))
		{
			return false;
		}
		if (!_npcs.IsEnabled(npc))
		{
			return false;
		}
		if (npc.isSleeping.Value || npc.IsInvisible || Game1.isFestival())
		{
			return false;
		}
		if (!allowBusy && NpcBusy.Is(npc.Name))
		{
			return false;
		}
		return true;
	}

	private static NPC? FindInLocation(GameLocation loc, string name)
	{
		foreach (NPC npc in loc.characters)
		{
			if (npc != null && string.Equals(npc.Name, name, StringComparison.OrdinalIgnoreCase))
			{
				return npc;
			}
		}
		return null;
	}

	private (string Question, string[] Quotes) BuildQuestionAndOptions(string reporterDisplay)
	{
		string farmRaw = Game1.player?.farmName.Value?.Trim() ?? "";
		string farm = string.IsNullOrEmpty(farmRaw) ? Tr.Get("news.preset.defaultFarm", "星露") : farmRaw;
		string season = (Game1.currentSeason ?? "spring").ToLowerInvariant();

		return season switch
		{
			"summer" => (
				Tr.Get("news.interview.q.summer", "{{reporter}}正拿着笔记本记录夏日专栏：『这周烈日当头，{{farm}}农场忙得怎么样？』", ("reporter", reporterDisplay), ("farm", farm)),
				new[]
				{
					Tr.Get("news.interview.a.summer1", "每天浇水施肥晒得够呛，但看着果子一天天饱满，值了！"),
					Tr.Get("news.interview.a.summer2", "打算挑几样好货送去集市和小超市，让大伙儿尝个鲜。"),
					Tr.Get("news.interview.a.summer3", "傍晚凉快些就想去海边或酒吧坐坐，劳逸结合嘛。")
				}
			),
			"fall" => (
				Tr.Get("news.interview.q.fall", "{{reporter}}翻开采访本笑着问：『金秋丰收季到了，{{farm}}农场今年最得意的是什么？』", ("reporter", reporterDisplay), ("farm", farm)),
				new[]
				{
					Tr.Get("news.interview.a.fall1", "地里的南瓜和秋收作物长势特别旺，仓库都快堆满了！"),
					Tr.Get("news.interview.a.fall2", "多亏镇上邻居平时搭把手，这季收成才这么顺心。"),
					Tr.Get("news.interview.a.fall3", "我已经开始盘算酿一批果酒果酱，冬天慢慢卖。")
				}
			),
			"winter" => (
				Tr.Get("news.interview.q.winter", "{{reporter}}呵了口气拿起笔：『大雪封山之后，{{farm}}农场这阵子都在忙些啥？』", ("reporter", reporterDisplay), ("farm", farm)),
				new[]
				{
					Tr.Get("news.interview.a.winter1", "正好下矿洞淘点矿石，顺便把明年开春的农具修整一遍。"),
					Tr.Get("news.interview.a.winter2", "多亏有温室和大棚撑着，冬天照样能给镇上供新鲜菜。"),
					Tr.Get("news.interview.a.winter3", "冬天难得清闲，多去酒吧和乡邻喝杯热茶聊聊天。")
				}
			),
			_ => (
				Tr.Get("news.interview.q.spring", "{{reporter}}举起铅笔笑眯眯地问：『新的一周快结束了，{{farm}}农场最近有什么想跟乡邻分享的？』", ("reporter", reporterDisplay), ("farm", farm)),
				new[]
				{
					Tr.Get("news.interview.a.spring1", "春雨一下地气就活了，今年打算把农场打理得更热闹！"),
					Tr.Get("news.interview.a.spring2", "刚跟镇上的乡邻混熟，欢迎大家有空多来农场串门。"),
					Tr.Get("news.interview.a.spring3", "最近盯紧了周报行情，准备趁着好价钱大干一场！")
				}
			)
		};
	}

	private void OnAnswered(NPC npc, string reporterDisplay, string question, string[] quotes, string answer)
	{
		if (string.IsNullOrWhiteSpace(answer) || answer == "cancel" || !answer.StartsWith("opt_", StringComparison.Ordinal))
		{
			return;
		}
		if (!int.TryParse(answer.AsSpan(4), out int idx) || idx < 0 || idx >= quotes.Length)
		{
			return;
		}
		if (!Enabled || !Context.IsMainPlayer || Desk is not { } desk || desk.PendingInterview != null)
		{
			return;
		}

		string chosen = quotes[idx];
		int issue = WeeklyNewsRules.IssueNumber(Game1.dayOfMonth, Game1.currentSeason ?? "spring", Game1.year);
		desk.PendingInterview = new WeeklyInterview
		{
			Reporter = npc.Name,
			ReporterName = WeeklyNewsRules.CleanForPaper(reporterDisplay),
			Question = WeeklyNewsRules.CleanForPaper(question),
			PlayerName = WeeklyNewsRules.CleanForPaper(Game1.player?.Name ?? "农夫"),
			Quote = WeeklyNewsRules.CleanForPaper(chosen),
			Day = GameState.Today.TotalDays
		};
		desk.LastInterviewWeek = issue;
		_store()?.MarkDirty(WeeklyNewsDesk.Path);

		_debugOverrideNpc = null;
		ActiveReporterName = null;

		try
		{
			Game1.playSound("newArtifact");
		}
		catch
		{
		}

		NpcSpeech.Say(npc, Tr.Get("news.interview.thanks", "记下来了，感谢你的分享！这周日记得看《鹈鹕镇周报》。"));
		Game1.addHUDMessage(new HUDMessage(Tr.Get("news.interview.saved", "采访原话已记下，周日将登上《鹈鹕镇周报》！"), HUDMessage.newQuest_type));
		InterviewSaved?.Invoke();
		_log.Info($"周报采访：已记录 {npc.Name} 对玩家的采访（第 {issue} 期）。");
	}

	private static Texture2D EnsureNotebookTexture(GraphicsDevice device)
	{
		if (_notebookTex is { IsDisposed: false })
		{
			return _notebookTex;
		}
		const int w = 12;
		const int h = 12;
		Color[] pixels = new Color[w * h];
		Color k = new Color(60, 42, 30);
		Color p = new Color(248, 236, 206);
		Color r = new Color(214, 69, 65);
		for (int y = 0; y < h; y++)
		{
			string row = NotebookRows[y];
			for (int x = 0; x < w; x++)
			{
				pixels[y * w + x] = row[x] switch
				{
					'k' => k,
					'P' => p,
					'r' => r,
					_ => Color.Transparent
				};
			}
		}
		_notebookTex = new Texture2D(device, w, h);
		_notebookTex.SetData(pixels);
		return _notebookTex;
	}
}
