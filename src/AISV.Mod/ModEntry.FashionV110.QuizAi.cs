using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Apps;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Social.Web;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.World;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>
/// v1.1.0「看衣猜人」AI 推理线索与揭晓吐槽批处理缓存，以及「向剪影套话追问」实时扮演服务：
/// 所有游戏态/人设/社交上下文均在主线程完成快照采样，后台异步请求 AI，回到主线程经防剧透闸门校验后回调。
/// </summary>
public sealed partial class ModEntry
{
	private const string OutfitQuizClueRequestName = "outfit_guess_clues";
	private const string OutfitQuizProbeRequestName = "outfit_guess_probe";

	private static readonly IReadOnlyDictionary<string, string> EmptyQuizAiClues =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private static readonly IReadOnlyDictionary<string, OutfitQuizAiEntry> EmptyQuizAiBundle =
		new Dictionary<string, OutfitQuizAiEntry>(StringComparer.OrdinalIgnoreCase);

	private readonly SemaphoreSlim _quizAiClueGate = new(1, 1);
	private readonly SemaphoreSlim _quizAiProbeGate = new(1, 1);
	private readonly List<Action<IReadOnlyDictionary<string, OutfitQuizAiEntry>>> _quizAiBundleWaiters = new();
	private readonly List<Action<IReadOnlyDictionary<string, string>>> _quizAiClueWaiters = new();

	private int _quizAiClueDay = -1;
	private string _quizAiClueLang = "";
	private Dictionary<string, OutfitQuizAiEntry>? _quizAiBundleCache;
	private int _quizAiClueEpoch;
	private int _quizAiProbeEpoch;
	private bool _quizAiClueInFlight;

	private void ResetOutfitQuizAiClueCache()
	{
		EnsureQuizUnmodifiedFrameProvider();
		_quizAiClueEpoch++;
		_quizAiProbeEpoch++;
		_quizAiClueDay = -1;
		_quizAiClueLang = "";
		_quizAiBundleCache = null;
		_quizAiClueInFlight = false;
		_quizAiBundleWaiters.Clear();
		_quizAiClueWaiters.Clear();
	}

	/// <summary>兼容旧版仅取线索字典的调用方，统一复用每日 1 批的 AI 推理线索与揭晓吐槽缓存。</summary>
	private void RequestOutfitQuizAiCluesAsync(Action<IReadOnlyDictionary<string, string>> onReady)
	{
		if (onReady == null)
		{
			return;
		}
		RequestOutfitQuizAiBundleInternal(null, onReady);
	}

	/// <summary>
	/// 每日 1 批缓存「看衣猜人」AI 深度人设推理线索 + 揭晓后本人吐槽（按 TotalDay 缓存 + SemaphoreSlim(1,1) 并发保护）：
	/// 主线程采集候选穿搭、防剧透出没地、人设摘要与近 3 日镇上见闻 → 后台 Task.Run 调 _ai.SendAsync("outfit_guess_clues") →
	/// MainThread.Run 解析 JSON 并回调；AI 关闭、超时或解析失败时安静返回空字典，自动回退本地人设推理线索。
	/// </summary>
	private void RequestOutfitQuizAiBundleAsync(Action<IReadOnlyDictionary<string, OutfitQuizAiEntry>> onReady)
	{
		if (onReady == null)
		{
			return;
		}
		RequestOutfitQuizAiBundleInternal(onReady, null);
	}

	private void RequestOutfitQuizAiBundleInternal(
		Action<IReadOnlyDictionary<string, OutfitQuizAiEntry>>? onBundleReady,
		Action<IReadOnlyDictionary<string, string>>? onCluesReady)
	{
		if (onBundleReady == null && onCluesReady == null)
		{
			return;
		}
		if (!Context.IsWorldReady || !_config.ModOn || !_config.EnableFashionEcosystem || !_config.AiOn || _ai == null)
		{
			onBundleReady?.Invoke(EmptyQuizAiBundle);
			onCluesReady?.Invoke(EmptyQuizAiClues);
			return;
		}

		int today = GameState.Today.TotalDays;
		string language = PromptLanguage();
		bool sameCacheKey = _quizAiClueDay == today
			&& string.Equals(_quizAiClueLang, language, StringComparison.OrdinalIgnoreCase);
		if (sameCacheKey && _quizAiBundleCache != null)
		{
			onBundleReady?.Invoke(_quizAiBundleCache);
			if (onCluesReady != null)
			{
				onCluesReady(ExtractQuizCluesOnly(_quizAiBundleCache));
			}
			return;
		}
		if (_quizAiClueInFlight && sameCacheKey)
		{
			if (onBundleReady != null)
			{
				_quizAiBundleWaiters.Add(onBundleReady);
			}
			if (onCluesReady != null)
			{
				_quizAiClueWaiters.Add(onCluesReady);
			}
			return;
		}

		IReadOnlyList<OutfitQuizCandidate> pool = BuildOutfitQuizPool();
		if (pool.Count == 0)
		{
			onBundleReady?.Invoke(EmptyQuizAiBundle);
			onCluesReady?.Invoke(EmptyQuizAiClues);
			return;
		}

		(string sysPrompt, string userPrompt, HashSet<string> allowedNpcKeys) = BuildOutfitQuizCluePrompt(language, pool);
		if (allowedNpcKeys.Count == 0)
		{
			onBundleReady?.Invoke(EmptyQuizAiBundle);
			onCluesReady?.Invoke(EmptyQuizAiClues);
			return;
		}

		Dictionary<string, OutfitQuizCandidate> candidatesByNpc = new(StringComparer.OrdinalIgnoreCase);
		List<string> allowedNpcList = new(allowedNpcKeys.Count);
		for (int i = 0; i < pool.Count; i++)
		{
			OutfitQuizCandidate? c = pool[i];
			if (c == null || string.IsNullOrWhiteSpace(c.NpcName))
			{
				continue;
			}
			string npcKey = c.NpcName.Trim();
			if (allowedNpcKeys.Contains(npcKey) && candidatesByNpc.TryAdd(npcKey, c))
			{
				allowedNpcList.Add(npcKey);
			}
		}

		int epoch = _quizAiClueEpoch;
		IAiSender ai = _ai;
		if (!sameCacheKey)
		{
			_quizAiBundleCache = null;
		}
		_quizAiClueDay = today;
		_quizAiClueLang = language;
		_quizAiClueInFlight = true;
		_quizAiBundleWaiters.Clear();
		_quizAiClueWaiters.Clear();
		if (onBundleReady != null)
		{
			_quizAiBundleWaiters.Add(onBundleReady);
		}
		if (onCluesReady != null)
		{
			_quizAiClueWaiters.Add(onCluesReady);
		}

		_ = Task.Run(async () =>
		{
			string? rawText = null;
			bool entered = false;
			try
			{
				entered = await _quizAiClueGate.WaitAsync(0).ConfigureAwait(false);
				if (entered)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(18));
					AiResult result = await ai.SendAsync(
						new ChatRequest(OutfitQuizClueRequestName, sysPrompt, userPrompt, 1100, 0.8),
						cts.Token).ConfigureAwait(false);
					if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
					{
						rawText = result.Text;
					}
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"看衣猜人 AI 线索降级为本地文案：{ex.Message}");
			}
			finally
			{
				if (entered)
				{
					try
					{
						_quizAiClueGate.Release();
					}
					catch
					{
					}
				}
			}

			MainThread.Run(() =>
			{
				if (epoch != _quizAiClueEpoch)
				{
					return;
				}
				_quizAiClueInFlight = false;
				List<Action<IReadOnlyDictionary<string, OutfitQuizAiEntry>>> bundleWaiters = new(_quizAiBundleWaiters);
				List<Action<IReadOnlyDictionary<string, string>>> clueWaiters = new(_quizAiClueWaiters);
				_quizAiBundleWaiters.Clear();
				_quizAiClueWaiters.Clear();

				if (!Context.IsWorldReady || GameState.Today.TotalDays != today)
				{
					if (_quizAiBundleCache == null)
					{
						_quizAiClueDay = -1;
					}
					return;
				}

				Dictionary<string, OutfitQuizAiEntry> parsed = ParseOutfitQuizBundleJson(rawText, allowedNpcKeys);
				Dictionary<string, OutfitQuizAiEntry> validated = new(StringComparer.OrdinalIgnoreCase);
				if (parsed.Count > 0)
				{
					List<string> townForbidden = CollectQuizForbiddenTokens(subject: null, extraChoices: allowedNpcList);
					foreach (KeyValuePair<string, OutfitQuizAiEntry> kv in parsed)
					{
						if (!candidatesByNpc.TryGetValue(kv.Key, out OutfitQuizCandidate? cand))
						{
							continue;
						}
						bool isBorrowed = !string.IsNullOrWhiteSpace(cand.BorrowedFromNpc)
							&& !string.Equals(cand.BorrowedFromNpc.Trim(), cand.NpcName.Trim(), StringComparison.OrdinalIgnoreCase);

						string safeClue = "";
						if (!string.IsNullOrWhiteSpace(kv.Value?.Clue)
							&& OutfitQuizRules.TryCleanSafeClue(kv.Value.Clue, cand, isBorrowed, townForbidden, out string cleanedClue))
						{
							safeClue = cleanedClue;
						}

						string? safeReveal = OutfitQuizRules.SanitizeRevealQuote(kv.Value?.RevealQuote);
						if (safeClue.Length > 0 || !string.IsNullOrEmpty(safeReveal))
						{
							validated[kv.Key] = new OutfitQuizAiEntry(safeClue, safeReveal);
						}
					}
				}

				if (entered && validated.Count > 0)
				{
					_quizAiClueDay = today;
					_quizAiClueLang = language;
					_quizAiBundleCache = validated;
				}
				else if (_quizAiBundleCache == null)
				{
					_quizAiClueDay = -1;
					_quizAiClueLang = "";
				}

				IReadOnlyDictionary<string, OutfitQuizAiEntry> bundlePayload = validated.Count > 0 ? validated : EmptyQuizAiBundle;
				for (int i = 0; i < bundleWaiters.Count; i++)
				{
					try
					{
						bundleWaiters[i](bundlePayload);
					}
					catch (Exception ex)
					{
						_log.Debug($"看衣猜人 AI 线索包回调异常：{ex.Message}");
					}
				}

				if (clueWaiters.Count > 0)
				{
					IReadOnlyDictionary<string, string> cluePayload = ExtractQuizCluesOnly(bundlePayload);
					for (int i = 0; i < clueWaiters.Count; i++)
					{
						try
						{
							clueWaiters[i](cluePayload);
						}
						catch (Exception ex)
						{
							_log.Debug($"看衣猜人 AI 线索回调异常：{ex.Message}");
						}
					}
				}
			});
		});
	}

	/// <summary>
	/// 实时「向剪影套话追问」：
	/// 离线或 AI 关闭时零延迟返回本地人设推理暗线；AI 开启时在主线程快照人设/亲友关系/干扰项差异/既往问答，
	/// 后台限流请求 AI 匿名扮演回复，回到主线程统一经 <see cref="OutfitQuizRules.ResolveProbeReply"/> 防剧透拦截与兜底。
	/// </summary>
	private void RequestOutfitQuizProbeAsync(OutfitQuizProbeRequest req, Action<OutfitQuizProbeReply> onReady)
	{
		if (onReady == null)
		{
			return;
		}
		if (req == null || req.Subject == null || string.IsNullOrWhiteSpace(req.Subject.NpcName))
		{
			onReady(new OutfitQuizProbeReply(Ok: false, Answer: "", FromAi: false));
			return;
		}

		List<string> forbiddenTokens = CollectQuizForbiddenTokens(req.Subject, req.Choices);
		int turnIndex = req.History?.Count ?? 0;

		if (!Context.IsWorldReady || !_config.ModOn || !_config.EnableFashionEcosystem || !_config.AiOn || _ai == null)
		{
			onReady(OutfitQuizRules.ResolveProbeReply(
				null,
				req.Subject,
				forbiddenTokens,
				req.IsBorrowedTrick,
				req.QuickKind,
				req.QuestionText,
				turnIndex));
			return;
		}

		string language = PromptLanguage();
		(string sysPrompt, string userPrompt) = BuildOutfitQuizProbePrompt(language, req);
		int epoch = _quizAiProbeEpoch;
		IAiSender ai = _ai;
		OutfitQuizCandidate subject = req.Subject;
		bool isBorrowedTrick = req.IsBorrowedTrick;
		string? quickKind = req.QuickKind;
		string? questionText = req.QuestionText;

		_ = Task.Run(async () =>
		{
			string? rawText = null;
			bool entered = false;
			try
			{
				entered = await _quizAiProbeGate.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
				if (entered)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(12));
					AiResult result = await ai.SendAsync(
						new ChatRequest(OutfitQuizProbeRequestName, sysPrompt, userPrompt, 240, 0.8),
						cts.Token).ConfigureAwait(false);
					if (result.Ok && !string.IsNullOrWhiteSpace(result.Text))
					{
						rawText = result.Text;
					}
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"看衣猜人 AI 套话追问降级为本地回复：{ex.Message}");
			}
			finally
			{
				if (entered)
				{
					try
					{
						_quizAiProbeGate.Release();
					}
					catch
					{
					}
				}
			}

			MainThread.Run(() =>
			{
				if (epoch != _quizAiProbeEpoch || !Context.IsWorldReady)
				{
					return;
				}
				OutfitQuizProbeReply reply = OutfitQuizRules.ResolveProbeReply(
					CleanRawProbeText(rawText),
					subject,
					forbiddenTokens,
					isBorrowedTrick,
					quickKind,
					questionText,
					turnIndex);
				try
				{
					onReady(reply);
				}
				catch (Exception ex)
				{
					_log.Debug($"看衣猜人 AI 套话追问回调异常：{ex.Message}");
				}
			});
		});
	}

	private (string System, string User, HashSet<string> AllowedKeys) BuildOutfitQuizCluePrompt(
		string language,
		IReadOnlyList<OutfitQuizCandidate> pool)
	{
		HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase);
		StringBuilder sb = new(1024);
		int today = GameState.Today.TotalDays;
		sb.AppendLine("Candidates (do NOT copy any villager names from persona or recent_buzz into the clue):");

		for (int i = 0; i < pool.Count && allowed.Count < 12; i++)
		{
			OutfitQuizCandidate c = pool[i];
			if (c == null || string.IsNullOrWhiteSpace(c.NpcName))
			{
				continue;
			}
			string npcName = c.NpcName.Trim();
			if (!allowed.Add(npcName))
			{
				continue;
			}

			string src = FormatQuizSourceTag(c.SourceKind);
			string style = SanitizePromptSnippet(OutfitQuizRules.StyleLabel(c.StyleTag), 32);
			string hat = SanitizePromptSnippet(c.HatName, 40);

			sb.Append("- npc_key=\"").Append(npcName)
				.Append("\", source=").Append(src)
				.Append(", hat=\"").Append(hat).Append('"');

			if (!string.IsNullOrWhiteSpace(c.ShirtName))
			{
				sb.Append(", shirt=\"").Append(SanitizePromptSnippet(c.ShirtName, 40)).Append('"');
			}
			if (!string.IsNullOrWhiteSpace(c.PantsName))
			{
				sb.Append(", pants=\"").Append(SanitizePromptSnippet(c.PantsName, 40)).Append('"');
			}
			sb.Append(", style=\"").Append(style).Append('"');

			string spottedAt = SanitizePromptSnippet(c.LocationHint, 36);
			if (spottedAt.Length > 0)
			{
				sb.Append(", spotted_at=\"").Append(spottedAt).Append('"');
			}

			string persona = BuildCompactQuizPersona(npcName, 140);
			if (persona.Length > 0)
			{
				sb.Append(", persona=\"").Append(persona).Append('"');
			}

			string buzz = BuildRecentBuzzSummary(npcName, today);
			if (buzz.Length > 0)
			{
				sb.Append(", recent_buzz=\"").Append(buzz).Append('"');
			}

			if (c.SourceKind == OutfitQuizSourceKind.BorrowedTrick)
			{
				sb.Append(", borrowed_trick=true");
				string friendVibe = BuildIndirectFriendVibe(c.BorrowedFromNpc);
				if (friendVibe.Length > 0)
				{
					sb.Append(", friend_vibe=\"").Append(friendVibe).Append('"');
				}
			}

			sb.AppendLine();
		}

		sb.AppendLine("Return ONLY a valid JSON object: {\"items\":{\"<npc_key>\":{\"clue\":\"<28-68 char deductible clue>\",\"reveal\":\"<16-48 char witty in-character reaction after reveal>\"}}}");

		string sys =
			$"You write playful, cozy, genuinely deductible clues and post-reveal reactions for Stardew Valley's 'Guess Who Wore It' mini-game. " +
			$"Reply strictly in {language} as ONE valid JSON object with no markdown fences and no emojis. " +
			"Output format: {\"items\":{\"<npc_key>\":{\"clue\":\"<28-68 char deductible clue>\",\"reveal\":\"<16-48 char witty in-character reaction after reveal>\"}}}. " +
			"For 'clue': write a playful, genuinely deductible anonymous clue (either an anonymous 1st-person quote from the mystery villager OR an eyewitness rumor) that weaves together their real occupation, daily habits, personality, hangout spot (spotted_at), or recent_buzz with today's outfit so a player who knows Pelican Town can figure out who it is. " +
			"HARD RULES for 'clue': STRICTLY FORBIDDEN to mention the villager's own name, ANY other villager's name, raw item IDs like (H)47/(S)1000/(P)0, or the word borrowed/loaned/lent/借来/借的/互借 on borrowed_trick items (for borrowed_trick, playfully contrast the mystery villager's own vibe with the unexpected friend_vibe without mentioning borrowing or any friend's name). " +
			"For 'reveal': write 1 short witty in-character line (16-48 chars) the villager says right after their identity is revealed, reacting to their new outfit (no raw item IDs, no emojis).";

		return (sys, sb.ToString(), allowed);
	}

	private (string System, string User) BuildOutfitQuizProbePrompt(string language, OutfitQuizProbeRequest req)
	{
		OutfitQuizCandidate subject = req.Subject;
		string subjectNpc = subject.NpcName.Trim();
		string persona = BuildCompactQuizPersona(subjectNpc, 220);
		List<string> relationships = CollectQuizRelationships(subjectNpc, 3);
		string spottedAt = SanitizePromptSnippet(subject.LocationHint, 36);
		string style = SanitizePromptSnippet(OutfitQuizRules.StyleLabel(subject.StyleTag), 32);
		string src = FormatQuizSourceTag(subject.SourceKind);
		string hat = SanitizePromptSnippet(subject.HatName, 40);
		string shirt = SanitizePromptSnippet(subject.ShirtName, 40);
		string pants = SanitizePromptSnippet(subject.PantsName, 40);
		string playerQuestion = ResolveProbeQuestionForPrompt(req.QuestionText, req.QuickKind);

		StringBuilder sb = new(768);
		sb.Append("Mystery villager identity (SECRET, NEVER say this name): ").AppendLine(subjectNpc);
		if (persona.Length > 0)
		{
			sb.Append("Persona: ").AppendLine(persona);
		}
		if (relationships.Count > 0)
		{
			sb.AppendLine("Relationships (refer to people ONLY indirectly like 'my daughter', 'my sister', 'the doctor', 'the saloon owner' — NEVER say any name):");
			for (int i = 0; i < relationships.Count; i++)
			{
				sb.Append("- ").AppendLine(relationships[i]);
			}
		}
		if (spottedAt.Length > 0)
		{
			sb.Append("Today's spotted area: ").AppendLine(spottedAt);
		}

		sb.Append("Today's outfit: source=").Append(src)
			.Append(", style=\"").Append(style).Append('"')
			.Append(", hat=\"").Append(hat).Append('"');
		if (shirt.Length > 0)
		{
			sb.Append(", shirt=\"").Append(shirt).Append('"');
		}
		if (pants.Length > 0)
		{
			sb.Append(", pants=\"").Append(pants).Append('"');
		}
		if (req.IsBorrowedTrick)
		{
			sb.Append(", borrowed_trick=true");
			string friendVibe = BuildIndirectFriendVibe(subject.BorrowedFromNpc);
			if (friendVibe.Length > 0)
			{
				sb.Append(", unexpected_style_vibe=\"").Append(friendVibe).Append('"');
			}
		}
		sb.AppendLine();

		if (req.Choices is { Count: > 0 })
		{
			bool wroteHeader = false;
			for (int i = 0; i < req.Choices.Count; i++)
			{
				string choice = (req.Choices[i] ?? "").Trim();
				if (choice.Length == 0 || choice.Equals(subjectNpc, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (!wroteHeader)
				{
					sb.AppendLine("Other choices in this question (give a hint that helps distinguish you from them, WITHOUT naming anyone):");
					wroteHeader = true;
				}
				string brief = BuildDistractorBrief(choice);
				sb.Append("- ").Append(choice);
				if (brief.Length > 0)
				{
					sb.Append(": ").Append(brief);
				}
				sb.AppendLine();
			}
		}

		if (req.History is { Count: > 0 })
		{
			sb.AppendLine("Prior probe Q&As in this question (do NOT repeat the same hint):");
			for (int i = 0; i < req.History.Count; i++)
			{
				OutfitQuizProbeTurn? turn = req.History[i];
				if (turn == null)
				{
					continue;
				}
				string prevQ = SanitizePromptSnippet(turn.Question, 60);
				string prevA = SanitizePromptSnippet(turn.Answer, 80);
				if (prevQ.Length > 0 || prevA.Length > 0)
				{
					sb.Append("- Q: \"").Append(prevQ).Append("\" -> A: \"").Append(prevA).AppendLine("\"");
				}
			}
		}

		sb.Append("Farmer's question: \"").Append(playerQuestion).AppendLine("\"");

		string sys =
			$"You are roleplaying anonymously behind a silhouette in Stardew Valley's 'Guess Who Wore It' game. " +
			$"Reply strictly in {language} as plain text (1-2 crisp sentences, 18-75 chars, no markdown, no emojis, no JSON). " +
			"Answer the farmer's question truthfully in-character with a genuinely helpful, deductible hint about your routine, hangout spot, hobby, personality, or why you wore today's outfit. " +
			"HARD RULES: NEVER say your own name or any other villager's name (use indirect terms like 'my sister', 'the doctor', 'the saloon owner'). " +
			"NEVER output raw item IDs like (H)11/(S)1000/(P)0. " +
			"If borrowed_trick is true, NEVER say the word borrowed/loaned/lent/借来/借的/互借 or reveal the friend's name.";

		return (sys, sb.ToString());
	}

	private List<string> CollectQuizForbiddenTokens(
		OutfitQuizCandidate? subject,
		IReadOnlyList<string>? extraChoices)
	{
		List<string> tokens = new(64);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

		void AddToken(string? value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return;
			}
			string trimmed = value.Trim();
			if (trimmed.Length >= 2 && seen.Add(trimmed))
			{
				tokens.Add(trimmed);
			}
		}

		void AddNpcIdentity(string? internalName, string? extraDisplay = null)
		{
			if (!string.IsNullOrWhiteSpace(internalName))
			{
				string trimmed = internalName.Trim();
				AddToken(trimmed);
				int underscore = trimmed.LastIndexOf('_');
				if (underscore >= 0 && underscore < trimmed.Length - 1)
				{
					AddToken(trimmed.Substring(underscore + 1));
				}
				AddToken(ResolveQuizNpcDisplayName(trimmed));
			}
			AddToken(extraDisplay);
		}

		if (subject != null)
		{
			AddNpcIdentity(subject.NpcName, subject.DisplayName);
			AddNpcIdentity(subject.BorrowedFromNpc, subject.BorrowedFromDisplay);
		}

		if (extraChoices != null)
		{
			for (int i = 0; i < extraChoices.Count; i++)
			{
				AddNpcIdentity(extraChoices[i]);
			}
		}

		if (Context.IsWorldReady)
		{
			try
			{
				foreach (NPC n in Utility.getAllVillagers())
				{
					if (n == null || NpcBusy.IsStandIn(n))
					{
						continue;
					}
					AddNpcIdentity(n.Name, n.displayName);
				}
			}
			catch
			{
			}
		}

		foreach (string vanillaName in BuiltInPersonas.VanillaNames)
		{
			AddNpcIdentity(vanillaName);
		}

		return tokens;
	}

	private string BuildCompactQuizPersona(string? npcName, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(npcName) || _npcs == null)
		{
			return "";
		}
		string trimmed = npcName.Trim();
		try
		{
			NPC? npc = Game1.getCharacterFromName(trimmed);
			string raw = _npcs.Persona(trimmed, npc).Personality;
			return SanitizePromptSnippet(raw, maxLen);
		}
		catch
		{
			return "";
		}
	}

	private string BuildRecentBuzzSummary(string npcName, int today)
	{
		IReadOnlyList<NpcSocialMoment>? moments = _social?.RecentInteractions;
		if (moments == null || moments.Count == 0 || string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		int minDay = today - 3;
		for (int i = moments.Count - 1; i >= 0; i--)
		{
			NpcSocialMoment? m = moments[i];
			if (m == null || m.OnDay < minDay || string.IsNullOrWhiteSpace(m.WhatHappened))
			{
				continue;
			}
			bool involves = string.Equals(m.First, npcName, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(m.Second, npcName, StringComparison.OrdinalIgnoreCase);
			if (!involves)
			{
				continue;
			}
			string clean = SanitizePromptSnippet(m.WhatHappened, 60);
			if (clean.Length > 0)
			{
				return clean;
			}
		}
		return "";
	}

	private string BuildIndirectFriendVibe(string? friendNpc)
	{
		if (string.IsNullOrWhiteSpace(friendNpc))
		{
			return "";
		}
		string trimmed = friendNpc.Trim();
		string trait = OutfitQuizPersonaHints.TryGetTraitClue(trimmed);
		if (!string.IsNullOrWhiteSpace(trait))
		{
			return SanitizePromptSnippet(trait, 60);
		}
		string persona = BuildCompactQuizPersona(trimmed, 60);
		if (persona.Length == 0)
		{
			return "";
		}
		string display = ResolveQuizNpcDisplayName(trimmed);
		string masked = StripNameFromSnippet(persona, trimmed);
		if (!string.IsNullOrWhiteSpace(display))
		{
			masked = StripNameFromSnippet(masked, display);
		}
		return SanitizePromptSnippet(masked, 60);
	}

	private string BuildDistractorBrief(string npcName)
	{
		string trait = OutfitQuizPersonaHints.TryGetTraitClue(npcName);
		if (!string.IsNullOrWhiteSpace(trait))
		{
			return SanitizePromptSnippet(trait, 64);
		}
		return BuildCompactQuizPersona(npcName, 64);
	}

	private List<string> CollectQuizRelationships(string npcName, int maxCount)
	{
		List<string> lines = new(maxCount);
		if (string.IsNullOrWhiteSpace(npcName) || maxCount <= 0)
		{
			return lines;
		}
		string trimmed = npcName.Trim();
		string canonical = BuiltInPersonas.Canonical(trimmed);
		for (int i = 0; i < BuiltInPersonas.Relationships.Count && lines.Count < maxCount; i++)
		{
			(string a, string b, string rel) = BuiltInPersonas.Relationships[i];
			bool isA = a.Equals(canonical, StringComparison.OrdinalIgnoreCase)
				|| a.Equals(trimmed, StringComparison.OrdinalIgnoreCase);
			bool isB = b.Equals(canonical, StringComparison.OrdinalIgnoreCase)
				|| b.Equals(trimmed, StringComparison.OrdinalIgnoreCase);
			if (!isA && !isB)
			{
				continue;
			}
			string other = isA ? b : a;
			string cleanRel = SanitizePromptSnippet(rel, 64);
			if (cleanRel.Length > 0)
			{
				lines.Add($"with {other}: {cleanRel}");
			}
		}
		return lines;
	}

	private static string ResolveProbeQuestionForPrompt(string? questionText, string? quickKind)
	{
		string clean = SanitizePromptSnippet(questionText, 80);
		if (clean.Length > 0)
		{
			return clean;
		}
		return (quickKind ?? "").Trim().ToLowerInvariant() switch
		{
			OutfitQuizRules.ProbeKindWhere => "Where do you usually hang out or where were you seen today?",
			OutfitQuizRules.ProbeKindHabit => "What are your usual daily habits or favorite hobbies?",
			OutfitQuizRules.ProbeKindWhy => "Why did you decide to wear this outfit today?",
			_ => "Can you give me a small clue about who you are?"
		};
	}

	private static string FormatQuizSourceTag(OutfitQuizSourceKind kind) => kind switch
	{
		OutfitQuizSourceKind.BorrowedTrick => "borrowed_trick",
		OutfitQuizSourceKind.MasqueradeBall => "masquerade",
		OutfitQuizSourceKind.DailyWardrobe => "daily",
		OutfitQuizSourceKind.DesertMakeover => "desert",
		_ => "fallback"
	};

	private static IReadOnlyDictionary<string, string> ExtractQuizCluesOnly(IReadOnlyDictionary<string, OutfitQuizAiEntry> bundle)
	{
		if (bundle == null || bundle.Count == 0)
		{
			return EmptyQuizAiClues;
		}
		Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, OutfitQuizAiEntry> kv in bundle)
		{
			if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value?.Clue))
			{
				map[kv.Key] = kv.Value.Clue;
			}
		}
		return map.Count > 0 ? map : EmptyQuizAiClues;
	}

	private static Dictionary<string, OutfitQuizAiEntry> ParseOutfitQuizBundleJson(string? raw, HashSet<string> allowedNpcKeys)
	{
		Dictionary<string, OutfitQuizAiEntry> map = new(StringComparer.OrdinalIgnoreCase);
		if (string.IsNullOrWhiteSpace(raw) || allowedNpcKeys.Count == 0)
		{
			return map;
		}
		string trimmed = raw.Trim();
		int start = trimmed.IndexOf('{');
		int end = trimmed.LastIndexOf('}');
		if (start < 0 || end <= start)
		{
			return map;
		}

		try
		{
			using JsonDocument doc = JsonDocument.Parse(trimmed.Substring(start, end - start + 1));
			if (doc.RootElement.ValueKind != JsonValueKind.Object)
			{
				return map;
			}

			if (TryGetPropertyIgnoreCase(doc.RootElement, "items", out JsonElement itemsElem))
			{
				ExtractBundleContainer(itemsElem, allowedNpcKeys, map);
			}
			else if (TryGetPropertyIgnoreCase(doc.RootElement, "clues", out JsonElement cluesElem))
			{
				ExtractBundleContainer(cluesElem, allowedNpcKeys, map);
				if (TryGetPropertyIgnoreCase(doc.RootElement, "reveals", out JsonElement revealsElem)
					&& revealsElem.ValueKind == JsonValueKind.Object)
				{
					MergeRevealQuotesObject(revealsElem, allowedNpcKeys, map);
				}
			}
			else
			{
				ExtractBundleObject(doc.RootElement, allowedNpcKeys, map);
			}
		}
		catch
		{
			// 解析失败时安静返回空字典，自动回退本地线索。
		}

		return map;
	}

	private static void ExtractBundleContainer(
		JsonElement elem,
		HashSet<string> allowedNpcKeys,
		Dictionary<string, OutfitQuizAiEntry> target)
	{
		if (elem.ValueKind == JsonValueKind.Object)
		{
			ExtractBundleObject(elem, allowedNpcKeys, target);
		}
		else if (elem.ValueKind == JsonValueKind.Array)
		{
			ExtractBundleArray(elem, allowedNpcKeys, target);
		}
	}

	private static void ExtractBundleObject(
		JsonElement obj,
		HashSet<string> allowedNpcKeys,
		Dictionary<string, OutfitQuizAiEntry> target)
	{
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			string npcKey = prop.Name.Trim();
			if (!allowedNpcKeys.Contains(npcKey))
			{
				continue;
			}
			if (prop.Value.ValueKind == JsonValueKind.String)
			{
				string clue = CleanQuizClueLine(prop.Value.GetString());
				if (clue.Length >= 4)
				{
					target[npcKey] = new OutfitQuizAiEntry(clue, null);
				}
			}
			else if (prop.Value.ValueKind == JsonValueKind.Object)
			{
				(string clue, string? reveal) = ReadEntryFields(prop.Value);
				if (clue.Length >= 4 || !string.IsNullOrEmpty(reveal))
				{
					target[npcKey] = new OutfitQuizAiEntry(clue, reveal);
				}
			}
		}
	}

	private static void ExtractBundleArray(
		JsonElement arr,
		HashSet<string> allowedNpcKeys,
		Dictionary<string, OutfitQuizAiEntry> target)
	{
		foreach (JsonElement elem in arr.EnumerateArray())
		{
			if (elem.ValueKind != JsonValueKind.Object)
			{
				continue;
			}
			string npc = "";
			foreach (JsonProperty prop in elem.EnumerateObject())
			{
				if (prop.Value.ValueKind == JsonValueKind.String
					&& (prop.Name.Equals("npc_key", StringComparison.OrdinalIgnoreCase)
						|| prop.Name.Equals("npc", StringComparison.OrdinalIgnoreCase)
						|| prop.Name.Equals("key", StringComparison.OrdinalIgnoreCase)))
				{
					npc = (prop.Value.GetString() ?? "").Trim();
					break;
				}
			}
			if (npc.Length == 0 || !allowedNpcKeys.Contains(npc))
			{
				continue;
			}
			(string clue, string? reveal) = ReadEntryFields(elem);
			if (clue.Length >= 4 || !string.IsNullOrEmpty(reveal))
			{
				target[npc] = new OutfitQuizAiEntry(clue, reveal);
			}
		}
	}

	private static void MergeRevealQuotesObject(
		JsonElement obj,
		HashSet<string> allowedNpcKeys,
		Dictionary<string, OutfitQuizAiEntry> target)
	{
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			string npcKey = prop.Name.Trim();
			if (prop.Value.ValueKind != JsonValueKind.String || !allowedNpcKeys.Contains(npcKey))
			{
				continue;
			}
			string? reveal = OutfitQuizRules.SanitizeRevealQuote(prop.Value.GetString());
			if (string.IsNullOrEmpty(reveal))
			{
				continue;
			}
			if (target.TryGetValue(npcKey, out OutfitQuizAiEntry? existing))
			{
				target[npcKey] = existing with { RevealQuote = reveal };
			}
			else
			{
				target[npcKey] = new OutfitQuizAiEntry("", reveal);
			}
		}
	}

	private static (string Clue, string? Reveal) ReadEntryFields(JsonElement obj)
	{
		string clue = "";
		string? reveal = null;
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			if (prop.Value.ValueKind != JsonValueKind.String)
			{
				continue;
			}
			if (prop.Name.Equals("clue", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("text", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("hint", StringComparison.OrdinalIgnoreCase))
			{
				clue = CleanQuizClueLine(prop.Value.GetString());
			}
			else if (prop.Name.Equals("reveal", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("reveal_quote", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("revealQuote", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("reaction", StringComparison.OrdinalIgnoreCase)
				|| prop.Name.Equals("quote", StringComparison.OrdinalIgnoreCase))
			{
				reveal = OutfitQuizRules.SanitizeRevealQuote(prop.Value.GetString());
			}
		}
		return (clue, reveal);
	}

	private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
	{
		foreach (JsonProperty prop in obj.EnumerateObject())
		{
			if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
			{
				value = prop.Value;
				return true;
			}
		}
		value = default;
		return false;
	}

	private static string CleanQuizClueLine(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return "";
		}
		string cleaned = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim().Trim('"', '“', '”');
		return cleaned.Length <= 96 ? cleaned : TextTools.Truncate(cleaned, 96);
	}

	private static string? CleanRawProbeText(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return null;
		}
		string text = raw.Trim();
		if (text.StartsWith("```", StringComparison.Ordinal))
		{
			int nl = text.IndexOf('\n');
			if (nl >= 0)
			{
				text = text.Substring(nl + 1);
			}
			int endFence = text.LastIndexOf("```", StringComparison.Ordinal);
			if (endFence >= 0)
			{
				text = text.Substring(0, endFence);
			}
		}
		text = text.Replace("**", "").Replace("`", "").Trim();
		return text.Length > 0 ? text : null;
	}

	private static string SanitizePromptSnippet(string? raw, int maxLen)
	{
		if (string.IsNullOrWhiteSpace(raw) || maxLen <= 0)
		{
			return "";
		}
		string cleaned = TextTools.CleanForGame(raw);
		StringBuilder sb = new(Math.Min(cleaned.Length, maxLen + 8));
		bool lastSpace = false;
		for (int i = 0; i < cleaned.Length; i++)
		{
			char ch = cleaned[i];
			if (ch == '\r' || ch == '\n' || ch == '\t' || char.IsWhiteSpace(ch))
			{
				if (sb.Length > 0 && !lastSpace)
				{
					sb.Append(' ');
					lastSpace = true;
				}
				continue;
			}
			if (ch == '"')
			{
				ch = '\'';
			}
			sb.Append(ch);
			lastSpace = false;
		}
		string collapsed = sb.ToString().Trim();
		return collapsed.Length <= maxLen ? collapsed : TextTools.Truncate(collapsed, maxLen);
	}

	private static string StripNameFromSnippet(string text, string name)
	{
		if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(name))
		{
			return text;
		}
		string target = name.Trim();
		if (target.Length == 0)
		{
			return text;
		}
		int idx = text.IndexOf(target, StringComparison.OrdinalIgnoreCase);
		if (idx < 0)
		{
			return text;
		}
		StringBuilder sb = new(text.Length);
		int pos = 0;
		while (idx >= 0)
		{
			if (idx > pos)
			{
				sb.Append(text, pos, idx - pos);
			}
			pos = idx + target.Length;
			idx = text.IndexOf(target, pos, StringComparison.OrdinalIgnoreCase);
		}
		if (pos < text.Length)
		{
			sb.Append(text, pos, text.Length - pos);
		}
		return sb.ToString();
	}
}
