using AISV.Core.Outings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Apps;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Gifts;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Social;
using AISV.Core.Social.Diary;
using AISV.Core.Social.Drama;
using AISV.Core.Social.Gossip;
using AISV.Core.Social.Letters;
using AISV.Core.Social.Personality;
using AISV.Core.Social.Web;
using AISV.Core.Storage;
using AISV.Core.Stories;
using AISV.Core.Text;
using AISV.Core.World;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Characters;
using StardewValley.TokenizableStrings;

namespace AISV.Game.Social;

/// <summary>夜里的整理：分析当天的对话写日记、记八卦，失败了能重试。</summary>
public sealed partial class SocialSystem
{
	/// <summary>晚上整理八卦和日记。排上了返回 true；没排（没素材、关了功能）时返回"今天没有要兜底的日记"。</summary>
	private bool QueueNightAnalysis(GameDate today, string weather, List<string> secretNotes, string fallback, IReadOnlyList<HeartEventCandidate> heartEvents, string facts)
	{
		ModConfig c = _config();
		if (!c.AiOn || !c.RumorsOn)
		{
			Gossip.DiscardToday();
			return string.IsNullOrWhiteSpace(fallback);
		}
		List<NpcSocialMoment> happenings = VillageHappenings(c, today.TotalDays);
		NpcSocialMoment? fallbackMoment = GossipFocus.PickFallback(happenings);
		string fallbackChat = fallbackMoment == null ? "" : GossipFocus.FallbackChat(fallbackMoment.WhatHappened.Trim());
		PendingDailyAnalysis p = NightMaterial(today, weather, secretNotes, heartEvents, facts, fallback, true, happenings.Select(m => SocialWeb.Describe(m, Display)).ToList());
		DayInput input = Input(p, c.RumorSubject);
		if (input.IsEmpty)
		{
			if (fallbackChat.Length > 0)
			{
				Notices.Queue(Tr.Get("notice.gossipNew", "镇上有新八卦了"));
				ShowGossipLine(fallbackChat);
			}
			Settle(today);
			return string.IsNullOrWhiteSpace(fallback);
		}
		Retries.Begin(p);
		_nightRunning = true;
		Enqueue("晚上整理八卦和日记", async ct =>
		{
			DayAnalysis? a = await Ai.AnalyzeDayAsync(input, ct).ConfigureAwait(false);
			return () =>
			{
				_nightRunning = false;
				ApplyNightAnalysis(a, p, fallbackChat);
				Settle(today);
			};
		}, onFailed: () =>
		{
			_nightRunning = false;
			AfterNightFailure(p);
			Settle(today);
		});
		return true;
	}

	private void ApplyNightAnalysis(DayAnalysis? a, PendingDailyAnalysis p, string fallbackChat)
	{
		GameDate day = p.Date;
		if (a == null)
		{
			Notices.Queue(NightFailedText(p.WithRumors), Notices.Warning);
		}
		else
		{
			Retries.Complete(day);
		}
		if ((a != null && ApplyDiary(a, day, p.Weather)) || AppendFallback(p.PlainJournal, day, p.Weather))
		{
			Notices.Queue(Tr.Get("notice.diaryUpdated", "日记更新了"));
		}
		if (!p.WithRumors)
		{
			return;
		}
		if (a != null && a.HasGossip && !string.IsNullOrWhiteSpace(a.GossipMemory))
		{
			AddNightGossip(a, p);
			if (a.Gossip == null || a.Gossip.Count == 0)
			{
				List<string> sources = Sources(p);
				RecordLedgerEvent("night_tale", a.GossipMemory!, sources, sources, day, importance: 0.65f);
			}
		}
		else if (a != null && fallbackChat.Length > 0)
		{
			Notices.Queue(Tr.Get("notice.gossipNew", "镇上有新八卦了"));
			ShowGossipLine(fallbackChat);
		}
		if (a != null && p.HeartScenes.Count > 0)
		{
			foreach (HeartEventCandidate h in p.HeartScenes)
			{
				RecordMilestone(h.NpcName, $"heart_event_{h.EventId}", $"{Display(h.NpcName)}：{TruncateLedgerText(h.Story, 120)}", day, "openness", 0.15f);
			}
		}
	}

	private void AddNightGossip(DayAnalysis a, PendingDailyAnalysis p)
	{
		List<string> mods = p.OutsideNotes.SourceModIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		List<string> allSources = Sources(p);
		string first = "";
		foreach (DayGossip g in a.Gossip ?? new List<DayGossip>())
		{
			List<string> participants = ToldBy(g) ?? allSources;
			GossipEntry e = Gossip.AddDaily(p.Date, g.Memory!, g.Chat ?? "", participants, mods);
			Safe("社交剧情（新八卦）", () => Drama.ApplyGossip(e));
			if (!string.IsNullOrWhiteSpace(g.Memory))
			{
				RecordLedgerEvent("night_tale", g.Memory!, participants, allSources, p.Date, importance: 0.65f);
			}
			first = first.Length > 0 ? first : e.Rumor;
		}
		Notices.Queue(Tr.Get("notice.gossipNew", "镇上有新八卦了"));
		ShowGossipLine(first);
	}

	private bool ApplyDiary(DayAnalysis a, GameDate day, string weather)
	{
		if (string.IsNullOrWhiteSpace(a.DiaryEntry))
		{
			return false;
		}
		Diary.Write(a.DiaryEntry!, day);
		Diary.SetDetails(day, weather, DayFacts.NormalizeMood(a.Mood));
		return true;
	}

	/// <summary>整理的活本身出错（超时、断网）：提示可以重试，先把兜底的日记写上。</summary>
	private void AfterNightFailure(PendingDailyAnalysis p)
	{
		if (AppendFallback(p.PlainJournal, p.Date, p.Weather))
		{
			Notices.Queue(Tr.Get("notice.diaryUpdated", "日记更新了"));
		}
		Notices.Queue(NightFailedText(p.WithRumors), Notices.Warning);
	}

	private static string NightFailedText(bool includesGossip) => includesGossip
		? Tr.Get("notice.nightFailed", "今天的八卦和日记没整理出来（AI 忙），可以在八卦或日记页点“重试”")
		: Tr.Get("notice.nightDiaryFailed", "今天的日记没写出来（AI 忙），可以在日记页点“重试”");

	/// <summary>联机的农场工：只写自己的日记，不产生全村的八卦。</summary>
	private void QueueDiaryOnly(GameDate today, string weather, List<string> secretNotes, string fallback, string facts)
	{
		ModConfig c = _config();
		if (!c.AiOn || !c.RumorsOn)
		{
			Gossip.DiscardToday();
			AppendFallback(fallback, today, weather);
			return;
		}
		PendingDailyAnalysis p = NightMaterial(today, weather, secretNotes, Array.Empty<HeartEventCandidate>(), facts, fallback, false, Array.Empty<string>());
		DayInput input = Input(p, GossipFocus.Normal);
		if (input.IsEmpty)
		{
			AppendFallback(fallback, today, weather);
			return;
		}
		Retries.Begin(p);
		_nightRunning = true;
		Enqueue("写今天的日记", async ct =>
		{
			DayAnalysis? a = await Ai.AnalyzeDayAsync(input, ct).ConfigureAwait(false);
			return () =>
			{
				_nightRunning = false;
				ApplyNightAnalysis(a, p, "");
			};
		}, onFailed: () =>
		{
			_nightRunning = false;
			AfterNightFailure(p);
		});
	}

	public bool CanRetry(bool gossip)
	{
		PendingDailyAnalysis? p = _store() == null ? null : Retries.RetryableOn(GameState.Today);
		return p != null && (!gossip || p.WithRumors) && !IsAnalysisRunning;
	}

	/// <summary>玩家点了重试：用记下的素材再整理一次。返回给玩家看的一句话。</summary>
	public string Retry(bool gossip)
	{
		if (IsAnalysisRunning)
		{
			return Tr.Get("retry.running", "正在整理，稍等一会儿……");
		}
		if (gossip && !Context.IsMainPlayer)
		{
			return Tr.Get("retry.hostOnly", "只有房主能重新整理全村的八卦。");
		}
		PendingDailyAnalysis? p = _store() == null ? null : Retries.RetryableOn(GameState.Today);
		if (p == null || gossip && !p.WithRumors)
		{
			return gossip ? Tr.Get("retry.gossipDone", "那天的闲话已经归拢过了。") : Tr.Get("retry.diaryDone", "那天的日记没落下，补好了。");
		}
		ModConfig c = _config();
		if (!c.AiOn || !c.RumorsOn)
		{
			return Tr.Get("retry.aiOff", "要先在设置里开着 AI 功能和八卦，才能重新整理。");
		}
		DayInput input = Input(p, c.RumorSubject);
		_retryRunning = true;
		LastRetryMessage = Tr.Get("retry.failed", "AI 还在忙（用的人多），过几分钟再试试。");
		Enqueue("重试晚上整理", async ct =>
		{
			DayAnalysis? a = await Ai.AnalyzeDayAsync(input, ct).ConfigureAwait(false);
			return () =>
			{
				_retryRunning = false;
				ApplyRetry(a, p, gossip);
			};
		}, onFailed: () =>
		{
			_retryRunning = false;
			RetryFailed();
		});
		_log.Info($"重新整理 {Dates.Label(p.Date)} 的八卦和日记。");
		return Tr.Get("retry.started", "开始重新整理……");
	}

	private void ApplyRetry(DayAnalysis? a, PendingDailyAnalysis p, bool gossip)
	{
		PendingDailyAnalysis? still = Retries.Pending;
		if (still == null || !p.Date.SameDay(still.Day, still.Season, still.Year))
		{
			LastRetryMessage = gossip ? Tr.Get("retry.gossipDone", "那天的闲话已经归拢过了。") : Tr.Get("retry.diaryDone", "那天的日记没落下，补好了。");
			return;
		}
		if (a == null)
		{
			RetryFailed();
			return;
		}
		bool hasGossip = p.WithRumors && a.HasGossip && !string.IsNullOrWhiteSpace(a.GossipMemory);
		if (hasGossip)
		{
			AddNightGossip(a, p);
		}
		bool diary = ApplyRetriedDiary(p, a);
		if (diary)
		{
			Diary.SetDetails(p.Date, p.Weather, DayFacts.NormalizeMood(a.Mood));
			Notices.Queue(Tr.Get("notice.diaryUpdated", "日记更新了"));
		}
		Retries.Complete(p.Date);
		LastRetryMessage = gossip
			? hasGossip ? Tr.Get("retry.gossipOk", "八卦整理出来了！") : Tr.Get("retry.noGossip", "重新整理了一遍，那天没什么值得传的。")
			: diary ? Tr.Get("retry.diaryOk", "日记写好了！") : Tr.Get("retry.noDiary", "重新整理了一遍，日记没有新东西可写。");
	}

	/// <summary>重试写出的日记：替换掉之前的兜底内容；没写出时，兜底内容还没写进去就补上。</summary>
	private bool ApplyRetriedDiary(PendingDailyAnalysis p, DayAnalysis a)
	{
		string fallback = p.PlainJournal?.Trim() ?? "";
		GameDate day = p.Date;
		if (string.IsNullOrWhiteSpace(a.DiaryEntry))
		{
			return !Diary.Contains(fallback, day) && AppendFallback(fallback, day, null);
		}
		if (fallback.Length == 0 || !Diary.Replace(fallback, a.DiaryEntry!, day))
		{
			if (Diary.Has(day))
			{
				Diary.Append(a.DiaryEntry!, day);
			}
			else
			{
				Diary.Add(a.DiaryEntry!, day);
			}
		}
		return true;
	}

	private void RetryFailed()
	{
		LastRetryMessage = Tr.Get("retry.failed", "AI 还在忙（用的人多），过几分钟再试试。");
		Notices.Queue(LastRetryMessage, Notices.Warning);
	}

	/// <summary>
	/// 晚上整理的素材：今天的互动（关掉 AI 的、第一年还不在镇上的村民去掉）、外来素材、只给日记的备注（去重）、
	/// 心事件（关掉 AI 的去掉）、当天事实。
	/// </summary>
	private PendingDailyAnalysis NightMaterial(GameDate today, string weather, IEnumerable<string> secretNotes, IReadOnlyList<HeartEventCandidate> heartEvents, string facts, string fallback, bool includesGossip, IReadOnlyList<string> happenings)
	{
		ExternalNotes external = Gossip.TakeExternalNotes();
		return new PendingDailyAnalysis
		{
			Ticket = $"night-{today.Year}-{today.Season}-{today.Day}",
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			WithRumors = includesGossip,
			Chats = Gossip.TakeTodayInteractions().Where(i => _npcs.IsEnabled(i.Npc) && SocialWeb.PresentInTown(i.Npc, today.Year)).ToList(),
			OutsideNotes = external,
			JournalNotes = secretNotes.Select(n => n?.Trim() ?? "").Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
			HeartScenes = heartEvents.Where(h => _npcs.IsEnabled(h.NpcName)).ToList(),
			PlainJournal = fallback ?? "",
			TownEvents = happenings.ToList(),
			Facts = facts ?? "",
			Weather = weather
		};
	}

	private DayInput Input(PendingDailyAnalysis p, string? focus) => new DayInput
	{
		Interactions = p.Chats.ToList(),
		Year = p.Year,
		ExternalNotes = p.OutsideNotes.Notes,
		DiaryNotes = p.JournalNotes,
		HeartEvents = p.HeartScenes,
		VillageHappenings = p.TownEvents,
		Focus = p.WithRumors ? GossipFocus.Normalize(focus) : GossipFocus.Normal,
		DayFacts = p.Facts,
		LocalPlayerName = Player
	};

	/// <summary>八卦记在谁身上：互动和心事件涉及的村民。</summary>
	/// <summary>AI 说这件事是哪位村民看见或说出来的：认得出来、又开着 AI 的才算。</summary>
	private List<string>? ToldBy(DayGossip g)
	{
		string who = string.IsNullOrWhiteSpace(g.ToldBy) ? "" : _npcs.Names.Internal(g.ToldBy!.Trim());
		bool known = who.Length > 0 && (BuiltInPersonas.VanillaNames.Contains(who, StringComparer.OrdinalIgnoreCase) || GameState.FindNpc(who) != null);
		return known && _npcs.IsEnabled(who) ? new List<string> { who } : null;
	}

	private static List<string> Sources(PendingDailyAnalysis p) =>
		p.Chats.Select(i => i.Npc).Where(n => !string.IsNullOrWhiteSpace(n)).Concat(p.HeartScenes.Select(h => h.NpcName)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

	// ================= 自创 NPC 接入（锚点、关系钩子、旅居控制与初始亲友） =================

	/// <summary>刷新所有受管自创 NPC 的 7 维先天性格锚点（供读档、天亮与工坊热更新调用）。</summary>
	public void RefreshCustomNpcAnchors()
	{
		PersonalityAnchors.ClearCustomAnchors();
		if (Game1.characterData == null)
		{
			return;
		}
		foreach ((string npcId, CharacterData data) in Game1.characterData)
		{
			if (string.IsNullOrWhiteSpace(npcId) || data?.CustomFields == null || !IsManagedFields(data.CustomFields))
			{
				continue;
			}
			NPC? live = Context.IsWorldReady ? GameState.FindNpc(npcId) : null;
			string occupation = CustomField(data.CustomFields, "Occupation");
			string traits = CustomField(data.CustomFields, "Traits");
			if (traits.Length == 0)
			{
				traits = CustomField(data.CustomFields, "SocialTags");
			}
			int? age = live?.Age ?? (data.Age == NpcAge.Child ? ChildSafety.AgeChild : data.Age == NpcAge.Teen ? ChildSafety.AgeTeen : ChildSafety.AgeAdult);
			bool isChild = ChildSafety.IsChild(npcId, age);
			bool canRomance = !isChild && (live?.datable.Value ?? data.CanBeRomanced);
			PersonalityAnchors.RegisterCustomAnchor(npcId, PersonalityAnchors.DeriveForCustomNpc(npcId, occupation, traits, isChild, canRomance));
		}
	}

	/// <summary>挂载运行时自创 NPC 的儿童/亲友/已知对/可恋爱与世界事实钩子。</summary>
	public void ConfigureCustomVillageRelations()
	{
		VillageRelations.ExtraChild = IsRuntimeChild;
		VillageRelations.ExtraFamily = AreCustomFamily;
		VillageRelations.ExtraKnownPair = (a, b) => HasDeclaredRelation(a, b) || Web.Find(a, b) is { Encounters: > 0 };
		VillageRelations.ExtraCanRomance = IsRomanceEligible;
		WorldData.ExtraClose = (a, b) => HasDeclaredRelation(a, b) || Web.Find(a, b) is { Closeness: >= 0.5f, Liking: >= 0.4f };
		WorldData.ExtraBirthdays = LiveBirthdays;
	}

	private static void ClearCustomVillageRelations()
	{
		VillageRelations.ExtraChild = null;
		VillageRelations.ExtraFamily = null;
		VillageRelations.ExtraKnownPair = null;
		VillageRelations.ExtraCanRomance = null;
		WorldData.ExtraClose = null;
		WorldData.ExtraBirthdays = null;
	}

	private void ApplyWeekendVisitorResidency()
	{
		if (Game1.characterData == null)
		{
			return;
		}
		bool weekdayAway = !Utility.isFestivalDay() && (Game1.dayOfMonth % 7 is >= 1 and <= 4);
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc == null || !npc.IsVillager || string.IsNullOrWhiteSpace(npc.Name) || NpcBusy.IsStandIn(npc))
			{
				continue;
			}
			if (!Game1.characterData.TryGetValue(npc.Name, out CharacterData? data) || data?.CustomFields == null)
			{
				continue;
			}
			if (!string.Equals(CustomField(data.CustomFields, "Role"), "WeekendVisitor", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			bool married = npc.isMarried() || Game1.getAllFarmers().Any(f => string.Equals(f?.spouse, npc.Name, StringComparison.OrdinalIgnoreCase));
			if (!married && weekdayAway)
			{
				npc.IsInvisible = true;
				npc.ignoreScheduleToday = true;
				npc.followSchedule = false;
			}
			else
			{
				npc.IsInvisible = false;
				npc.followSchedule = true;
			}
		}
	}

	private void SeedCustomInitialBonds()
	{
		if (!Context.IsMainPlayer || Game1.characterData == null || _store() == null)
		{
			return;
		}
		bool personalityDirty = false;
		foreach ((string npcId, CharacterData data) in Game1.characterData)
		{
			if (string.IsNullOrWhiteSpace(npcId) || data?.FriendsAndFamily == null || data.FriendsAndFamily.Count == 0
				|| !IsManagedFields(data.CustomFields) || !_npcs.IsEnabled(npcId))
			{
				continue;
			}
			foreach ((string target, string rawLabel) in data.FriendsAndFamily)
			{
				if (string.IsNullOrWhiteSpace(target) || string.Equals(npcId, target, StringComparison.OrdinalIgnoreCase) || !_npcs.IsEnabled(target))
				{
					continue;
				}
				string label = CleanRelationLabel(rawLabel);
				bool isFamily = IsFamilyLabel(npcId, target, label);
				bool isRival = !isFamily && IsRivalLabel(label);
				string note = label.Length > 0 ? label : (isFamily ? "亲友" : isRival ? "死对头" : "相识");
				if (isRival)
				{
					Web.SeedBond(npcId, target, note, 0.45f, 0.10f, 0.15f, 0.65f, new[] { "initial_bond", "rivalry" });
				}
				else if (isFamily)
				{
					Web.SeedBond(npcId, target, note, 0.65f, 0.65f, 0.70f, 0.05f, new[] { "initial_bond", "family" });
				}
				else
				{
					Web.SeedBond(npcId, target, note, 0.55f, 0.60f, 0.60f, 0.05f, new[] { "initial_bond" });
				}
				if (!Personality.Edges.Any(e => (string.Equals(e.A, npcId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.B, target, StringComparison.OrdinalIgnoreCase))
					|| (string.Equals(e.A, target, StringComparison.OrdinalIgnoreCase) && string.Equals(e.B, npcId, StringComparison.OrdinalIgnoreCase))))
				{
					RelationshipEdgeState tie = Personality.Tie(npcId, target);
					if (isRival)
					{
						tie.Trust = 0.20f;
						tie.Strain = 0.50f;
						tie.Phase = "strained";
					}
					else
					{
						tie.Kind = isFamily ? "family" : "acquaintance";
						tie.Trust = isFamily ? 0.70f : 0.60f;
						tie.Fondness = isFamily ? 0.55f : 0.45f;
						tie.Phase = "warming";
					}
					personalityDirty = true;
				}
			}
		}
		if (personalityDirty)
		{
			Personality.Changed();
		}
	}

	private IEnumerable<string> MoodRoster()
	{
		HashSet<string> names = new HashSet<string>(BuiltInPersonas.VanillaNames.Where(_npcs.IsEnabled), StringComparer.OrdinalIgnoreCase);
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (n != null && n.IsVillager && !string.IsNullOrWhiteSpace(n.Name) && !NpcBusy.IsStandIn(n) && _npcs.IsEnabled(n))
			{
				names.Add(n.Name);
			}
		}
		return names;
	}

	private IEnumerable<string> EnabledRoster()
	{
		if (!Context.IsWorldReady || Game1.locations == null)
		{
			return BuiltInPersonas.VanillaNames;
		}
		HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (n != null && n.IsVillager && !string.IsNullOrWhiteSpace(n.Name) && !NpcBusy.IsStandIn(n) && !n.IsInvisible && _npcs.IsEnabled(n))
			{
				names.Add(n.Name);
			}
		}
		return names.Count > 0 ? names : BuiltInPersonas.VanillaNames;
	}

	private static IReadOnlyList<string> LiveBirthdays(string season, int day)
	{
		if (!Context.IsWorldReady || Game1.locations == null)
		{
			return Array.Empty<string>();
		}
		List<string> list = new List<string>();
		foreach (NPC n in Utility.getAllVillagers())
		{
			if (n != null && n.IsVillager && !string.IsNullOrWhiteSpace(n.Name) && !NpcBusy.IsStandIn(n) && !n.IsInvisible
				&& n.Birthday_Day == day && string.Equals(n.Birthday_Season, season, StringComparison.OrdinalIgnoreCase))
			{
				list.Add(n.Name);
			}
		}
		return list;
	}

	private static bool IsManagedCustomNpc(string name) =>
		!string.IsNullOrWhiteSpace(name) && Game1.characterData != null
		&& Game1.characterData.TryGetValue(name, out CharacterData? data) && IsManagedFields(data?.CustomFields);

	private static bool IsManagedFields(Dictionary<string, string>? fields)
	{
		if (fields == null || !fields.TryGetValue(PersonaResolver.OwnPrefix + "Managed", out string? own))
		{
			return false;
		}
		string value = own?.Trim() ?? "";
		return value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase) || value == "1";
	}

	private static string CustomField(Dictionary<string, string> fields, string key) =>
		fields.TryGetValue(PersonaResolver.OwnPrefix + key, out string? v) ? v?.Trim() ?? "" : "";

	private static bool IsRuntimeChild(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		int? age = Context.IsWorldReady ? GameState.FindNpc(name)?.Age : null;
		if (age == null && Game1.characterData != null && Game1.characterData.TryGetValue(name, out CharacterData? cd) && cd?.Age == NpcAge.Child)
		{
			age = ChildSafety.AgeChild;
		}
		return ChildSafety.IsChild(name, age);
	}

	private static bool IsRomanceEligible(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		if (!IsManagedCustomNpc(name))
		{
			return true;
		}
		if (Context.IsWorldReady && GameState.FindNpc(name) is NPC live)
		{
			return !ChildSafety.IsChild(live.Name, live.Age) && live.datable.Value;
		}
		return Game1.characterData != null && Game1.characterData.TryGetValue(name, out CharacterData? cd) && cd != null && cd.Age != NpcAge.Child && cd.CanBeRomanced;
	}

	private static bool AreCustomFamily(string a, string b)
	{
		if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || Game1.characterData == null)
		{
			return false;
		}
		return (TryGetRelation(a, b, out string la) && IsFamilyLabel(a, b, la))
			|| (TryGetRelation(b, a, out string lb) && IsFamilyLabel(b, a, lb));
	}

	private static bool HasDeclaredRelation(string a, string b) =>
		!string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
		&& Game1.characterData != null && (TryGetRelation(a, b, out _) || TryGetRelation(b, a, out _));

	private static bool TryGetRelation(string owner, string target, out string label)
	{
		label = "";
		if (Game1.characterData == null || !Game1.characterData.TryGetValue(owner, out CharacterData? cd) || cd?.FriendsAndFamily == null)
		{
			return false;
		}
		foreach ((string key, string val) in cd.FriendsAndFamily)
		{
			if (string.Equals(key, target, StringComparison.OrdinalIgnoreCase))
			{
				label = CleanRelationLabel(val);
				return true;
			}
		}
		return false;
	}

	private static string CleanRelationLabel(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string trimmed = raw.Trim();
		if (trimmed.Contains('['))
		{
			try
			{
				return (TokenParser.ParseText(trimmed) ?? trimmed).Trim();
			}
			catch
			{
			}
		}
		return trimmed;
	}

	private static bool IsFamilyLabel(string speaker, string other, string? label)
	{
		if (string.IsNullOrWhiteSpace(label))
		{
			return false;
		}
		KinClaim? claim = Kinship.ReadTitle(speaker, other, label);
		if (claim != null && (claim.Role != null || claim.Pair == PairKind.Siblings))
		{
			return true;
		}
		string l = label.Trim();
		return l.Contains("家人", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("亲属", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("亲戚", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("兄妹", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("姐弟", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("姐妹", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("兄弟", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("表兄", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("表妹", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("表哥", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("表弟", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("表亲", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("family", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("cousin", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("relative", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsRivalLabel(string? label)
	{
		if (string.IsNullOrWhiteSpace(label))
		{
			return false;
		}
		string l = label.Trim();
		return l.Contains("死对头", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("对头", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("宿敌", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("仇人", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("rival", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("enemy", StringComparison.OrdinalIgnoreCase)
			|| l.Contains("nemesis", StringComparison.OrdinalIgnoreCase);
	}
}
