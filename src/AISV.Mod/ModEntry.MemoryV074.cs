using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Dialogue;
using AISV.Core.Social;
using AISV.Core.Social.Personality;
using AISV.Game.Dialogue;
using AISV.Game.Social;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>v0.7.4 记忆账本、萤火微粒与实时测试命令集成。</summary>
public sealed partial class ModEntry
{
	private void UpdateMemoryV074(float dt)
	{
		_social?.Stardust.Update(dt);
	}

	private void DrawMemoryV074World(SpriteBatch b)
	{
		_social?.Stardust.DrawWorld(b);
	}

	private void ClearMemoryV074()
	{
		_social?.Stardust.Clear();
	}

	private void RegisterMemoryV074Commands(IModHelper helper)
	{
		if (_shell != null && _shell.OnTokenSaverToggled == null)
		{
			_shell.OnTokenSaverToggled = c => _log.Debug($"一键省流模式已{(c.TokenSaverMode ? "开启" : "关闭")}。");
		}
		helper.ConsoleCommands.Add(
			"aisv_stardust",
			"在当前地图村民身边生成记忆萤火微粒。\n用法：aisv_stardust <npc> [bond|secret]",
			(_, args) => StardustCommand(args));
		helper.ConsoleCommands.Add(
			"aisv_v074_seed",
			"填充 v0.7.4 记忆账本、心头芥蒂、性格漂移与 Token 账本测试数据。\n用法：aisv_v074_seed [npc]",
			(_, args) => SeedV074Command(args));
	}

	private void StardustCommand(string[] args)
	{
		if (!Context.IsWorldReady || _social == null || Game1.currentLocation == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
		{
			_log.Info("用法：aisv_stardust <npc> [bond|secret]");
			return;
		}
		string query = args[0].Trim();
		NPC? npcObj = FindNpcInLocationOrWorld(query);
		if (npcObj == null)
		{
			_log.Info($"找不到村民：{query}");
			return;
		}
		if (npcObj.currentLocation != Game1.currentLocation)
		{
			_log.Info($"{npcObj.Name} 不在当前地图（目前在 {npcObj.currentLocation?.Name ?? "未知"}）。");
			return;
		}
		StardustKind kind = args.Length > 1 && args[1].Trim().Equals("secret", StringComparison.OrdinalIgnoreCase)
			? StardustKind.Secret
			: StardustKind.Bond;
		_social.Stardust.Spawn(npcObj, kind, bypassCooldown: true);
		_log.Info($"已在 {npcObj.Name} 身边生成 {(kind == StardustKind.Bond ? "暖金 Bond" : "晴空蓝 Secret")} 萤火微粒（当前活跃 {_social.Stardust.ActiveCount} 颗）。");
	}

	private void SeedV074Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _social == null)
		{
			_log.Info("先进存档。");
			return;
		}
		string target = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim() : "Abigail";
		NPC? npcObj = FindNpcInLocationOrWorld(target);
		if (npcObj != null)
		{
			target = npcObj.Name;
		}
		string display = _npcs?.Names.Display(target) ?? target;
		string player = Game1.player?.Name ?? "农夫";
		GameDate today = GameState.Today;

		int ledgerAdded = SeedLedgerEntries(target, display, player, today);
		int diaryAdded = SeedDiaryEntries(target, display, player, today);
		bool grudgeAdded = SeedTimedGrudge(target, display, today);
		bool personalitySeeded = SeedPersonalityDrift(target, display, player, today);
		int tokenCalls = SeedTokenLedger();

		string shiftNote = !_config.TemperamentShifts
			? "跳过（TemperamentShifts 已关闭）"
			: (personalitySeeded ? "已注入双向漂移与转折" : "已存在（跳过重复注入）");
		string budgetNote = _config.DailyTokenBudget <= 0
			? "（DailyTokenBudget<=0，预算进度条不封顶）"
			: $"（预算上限 {_config.DailyTokenBudget:N0}）";
		_log.Info($"[v074_seed] 已为 {target}（{display}）写入测试数据：事件账本 +{ledgerAdded} 条（含自动/手动高光），"
			+ $"玩家日记 +{diaryAdded} 篇，"
			+ $"心头芥蒂 {(grudgeAdded ? "已添加(5天后淡去)" : "已存在")}，"
			+ $"性格漂移 {shiftNote}，"
			+ $"Token 账本 +{tokenCalls} 笔示例调用{budgetNote}。");
	}

	private static NPC? FindNpcInLocationOrWorld(string query)
	{
		if (Game1.currentLocation?.characters != null)
		{
			foreach (NPC n in Game1.currentLocation.characters)
			{
				if (n != null && (string.Equals(n.Name, query, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(n.displayName, query, StringComparison.OrdinalIgnoreCase)))
				{
					return n;
				}
			}
		}
		return Game1.getCharacterFromName(query);
	}

	private int SeedLedgerEntries(string npc, string display, string player, GameDate today)
	{
		int added = 0;
		EventLedger ledger = _social.Ledger;

		if (ledger.Record("gift", $"{player}送给{display}最喜欢的紫水晶，{display}眼睛一下子亮了起来", new[] { npc }, null, DateFromDaysAgo(today, 4), 0.80f) != null)
		{
			added++;
		}
		EventLedgerEntry? talkEntry = ledger.Record("talk", $"{player}和{display}聊起山谷里的奇闻和未来的打算，一直聊到傍晚", new[] { npc }, null, DateFromDaysAgo(today, 3), 0.65f);
		if (talkEntry != null)
		{
			added++;
			ledger.PinManual(npc, talkEntry.Id);
		}
		if (ledger.Record("outing", $"{player}约{display}去湖边散步吹风，度过了很安静的下午", new[] { npc }, null, DateFromDaysAgo(today, 2), 0.72f) != null)
		{
			added++;
		}
		if (ledger.Record("festival", $"{player}和{display}在节日广场一起看星光，约定明年还来", new[] { npc }, null, DateFromDaysAgo(today, 1), 0.85f, autoPinMilestone: true) != null)
		{
			added++;
		}
		if (ledger.Record("confession", $"{player}鼓起勇气向{display}吐露心意，{display}轻轻点了点头", new[] { npc }, null, today, 0.95f, autoPinMilestone: true) != null)
		{
			added++;
		}
		return added;
	}

	private int SeedDiaryEntries(string npc, string display, string player, GameDate today)
	{
		int added = 0;
		GameDate day3 = DateFromDaysAgo(today, 3);
		if (!_social.Diary.Has(day3))
		{
			_social.Diary.Add($"今天和{display}从山谷里的奇闻一直聊到未来的打算，不知不觉天就暗了下来。{player}很少能这样静静地和人聊那么久，心里觉得特别踏实。", day3);
			_social.Diary.SetDetails(day3, "Sunny", "happy");
			added++;
		}
		GameDate day1 = DateFromDaysAgo(today, 1);
		if (!_social.Diary.Has(day1))
		{
			_social.Diary.Add($"节日广场的夜晚风很轻，我和{display}一起抬头看星光，还约定明年同一天再来这里。回家的路上心情亮堂极了。", day1);
			_social.Diary.SetDetails(day1, "Sunny", "happy");
			added++;
		}
		if (!_social.Diary.Has(today))
		{
			_social.Diary.Add($"今天终于鼓起勇气向{display}吐露了自己的心意，{display}轻轻点了点头。这几天攒在心底的忐忑一下子散开了，{display}在身边真好。", today);
			_social.Diary.SetDetails(today, "Sunny", "happy");
			added++;
		}
		return added;
	}

	private bool SeedTimedGrudge(string npc, string display, GameDate today)
	{
		EmotionalProfile profile = _social.Feelings.GetOrCreate(npc);
		bool changed = false;
		if (string.IsNullOrWhiteSpace(profile.Impression))
		{
			profile.FaithInFarmer = 0.68f;
			profile.Affection = 0.42f;
			profile.Impression = "平时挺靠谱，偶尔也会让人有点在意的小心思。";
			profile.LatestMoment = $"{display}记着你们前几天在湖边聊过的那些话。";
			profile.TouchedOn = Dates.Label(today);
			changed = true;
		}
		bool hasActive = profile.Sores.Any(m => m.HealsOn <= 0 || m.HealsOn >= today.TotalDays);
		if (!hasActive)
		{
			profile.Sores.Insert(0, new NegativeMemory
			{
				Cause = "conversation",
				Text = "上次急着赶路，没好好听对方把话说完。",
				Sting = 2,
				SinceDay = today.TotalDays,
				HealsOn = today.TotalDays + 5
			});
			changed = true;
		}
		if (changed)
		{
			_saveData.Current?.MarkDirty(EmotionalMemory.Path);
		}
		return !hasActive;
	}

	private bool SeedPersonalityDrift(string npc, string display, string player, GameDate today)
	{
		if (!_config.TemperamentShifts)
		{
			return false;
		}
		NpcPersonalityState? existing = _social.Personality.Find(npc);
		if (existing != null && existing.TurningPoints.Any(t => t.OnDay == today.TotalDays && t.Id.StartsWith("tp_openness_", StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		int hearts = Math.Max(6, _shell?.Relationships.EffectiveHearts(npc) ?? 6);
		// 先经历一次轻微摩擦，让社会自信与初始心绪产生向左漂移基准
		_social.Personality.AfterExchange(
			npc,
			"今天先各自忙吧，我有点累了。",
			null,
			"好吧，那你先忙。",
			new NpcReaction { Emotion = "sad", FriendshipPoints = -20 },
			hearts,
			isAdult: true,
			today.TotalDays);
		// 正向 Openness 转折（+0.14f），再叠加支持与坦诚互动，使各维度呈清晰双向漂移
		bool tp = _social.Personality.RecordTurningPoint(npc, PersonalityAnchors.Openness, 0.14f, $"{display}决定试着对{player}敞开心扉。", today);
		_social.Personality.AfterExchange(
			npc,
			"谢谢你一直这么支持我，能有你这样坦诚的朋友真好。",
			null,
			"我也是，和你说话总能让我放松下来。",
			new NpcReaction { Emotion = "love", FriendshipPoints = 80 },
			hearts,
			isAdult: true,
			today.TotalDays);
		_social.Personality.AfterExchange(
			npc,
			"你已经很努力了，我一直相信你。",
			null,
			"听你这么说，我心里踏实多了。",
			new NpcReaction { Emotion = "love", FriendshipPoints = 80 },
			hearts,
			isAdult: true,
			today.TotalDays);
		_social.Personality.AfterExchange(
			npc,
			"对不起，之前太忙没顾上听你说完。",
			null,
			"没关系，你肯这样说我就不在意了。",
			new NpcReaction { Emotion = "happy", FriendshipPoints = 60 },
			hearts,
			isAdult: true,
			today.TotalDays);

		NpcPersonalityState? state = _social.Personality.Find(npc);
		if (state != null)
		{
			// 连续多轮深聊、坦诚与放下介怀：向右拉高敞开/和善/坦率/底气/情感开放，向左拉低怨气/虚荣
			InteractionSignal deepBond = new()
			{
				Npc = npc,
				OnDay = today.TotalDays,
				MakesSofter = true,
				Why = $"{display}与{player}经历了几次坦诚深聊后，明显更放松、更少防备与虚荣心。"
			};
			deepBond.Nudges[PersonalityAnchors.Openness] = 0.075f;
			deepBond.Nudges[PersonalityAnchors.Kindness] = 0.065f;
			deepBond.Nudges[PersonalityAnchors.Honesty] = 0.065f;
			deepBond.Nudges[PersonalityAnchors.SocialConfidence] = 0.05f;
			deepBond.Nudges[PersonalityAnchors.RomanticOpenness] = 0.055f;
			deepBond.Nudges[PersonalityAnchors.Resentment] = -0.065f;
			deepBond.Nudges[PersonalityAnchors.Vanity] = -0.075f;
			for (int i = 0; i < 4; i++)
			{
				PersonalityEvolution.Apply(npc, state, deepBond);
			}
			_social.Personality.Changed();
		}
		return tp;
	}

	private int SeedTokenLedger()
	{
		if (_ai == null)
		{
			return 0;
		}
		if (_ai.TokensToday >= 124_500 && _ai.TokensBaseline > 0)
		{
			return 0;
		}

		(string Name, int Calls, int Prompt, int Cached, int Completion, bool Bg)[] samples =
		{
			// Fast 档
			("mine_banter", 4, 2400, 1350, 320, true),
			("ledger_compress", 2, 4200, 2200, 760, true),
			("gossip_compaction", 2, 4000, 2100, 850, true),
			// Standard 档
			("dialogue_generation", 5, 4800, 2700, 920, false),
			("evaluate_response", 5, 4400, 2400, 860, false),
			("gossip_analysis", 2, 4000, 2250, 1300, true),
			// Story 档
			("heart_event_followup", 2, 7200, 3400, 2100, false),
			("invite_out_proposal", 1, 7600, 3200, 2300, false)
		};

		List<(string Name, int Prompt, int Cached, int Completion)> entries = new();
		int bgCount = 0;
		foreach ((string name, int calls, int prompt, int cached, int completion, bool bg) in samples)
		{
			for (int i = 0; i < calls; i++)
			{
				entries.Add((name, prompt, cached, completion));
				if (bg)
				{
					bgCount++;
				}
			}
		}
		_ai.SeedSampleUsage(entries, baselineTokens: 168_000, backgroundCountOverride: bgCount);
		return entries.Count;
	}

	private static GameDate DateFromDaysAgo(GameDate today, int daysAgo)
	{
		int total = Math.Max(1, today.TotalDays - Math.Max(0, daysAgo));
		int d0 = total - 1;
		int year = d0 / 112 + 1;
		int rem = d0 % 112;
		string season = (rem / 28) switch
		{
			1 => "summer",
			2 => "fall",
			3 => "winter",
			_ => "spring"
		};
		return new GameDate(rem % 28 + 1, season, year);
	}
}
