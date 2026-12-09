using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Awareness;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Favors;
using AISV.Core.Festivals;
using AISV.Core.Outings;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Scenes;
using AISV.Core.World;

namespace AISV.Core.Dialogue;

/// <summary>特别场合的对话：节日开场白和邀请、表白求婚、约出去、偷听到的村民闲聊。</summary>
public sealed partial class DialogueEngine
{
	private string FestivalReplyPrefix(DialogueMaterial m) => m.Festival == null ? "" : _templates.Fill("festival_reply_prefix", new Dictionary<string, string?>
	{
		["FEST"] = m.Festival.Name,
		["FESTIVAL_RULES"] = _templates.Raw("festival_rules") ?? "",
		["FESTIVAL_DIRECTION"] = FestivalDirection(m, m.Festival.Direction),
		["VILLAGER"] = m.PromptName
	});

	private string FestivalDirection(DialogueMaterial m, string text) =>
		LeftoverPlaceholder.Replace(text.Replace("{{VILLAGER}}", m.PromptName).Replace("{{FARMER_NAME}}", m.PlayerName).Replace("{{HEART_COUNT}}", m.Hearts.ToString()), "");

	/// <summary>节日上的开场白：把游戏这一刻要说的那句换成村民自己的话。同一场节日里生成过就不再发。</summary>
	public async Task<string?> FestivalOpeningAsync(DialogueMaterial m, GameDate today, CancellationToken ct = default)
	{
		string npc = m.NpcName;
		if (m.Festival == null || ct.IsCancellationRequested || _templates.Raw("festival_opening") == null)
		{
			return null;
		}
		lock (_sync)
		{
			if (_generating.Contains(npc) || (_today.TryGetValue(npc, out TodayDialogue? known) && known.SpokeToday))
			{
				return null;
			}
			if (known != null && !string.IsNullOrEmpty(known.Line))
			{
				known.Spent = true;
				return known.Line;
			}
			_generating.Add(npc);
		}
		try
		{
			string vanilla = PromptText.Wrap("VANILLA_FESTIVAL_DIALOGUE", m.VanillaLine, 800);
			string anchor = string.IsNullOrWhiteSpace(m.VanillaLine) ? "" : (_config().FeedGameLineToAi ? DialoguePrompts.CanonOpening(m.VanillaLine, true) : "【游戏原本的台词，只是素材】\n" + vanilla)
				+ "\n上面是游戏在这一刻安排给你的话。拿它当底子：里面提到的事留着，换成你自己的嘴说出来。现场有更值得说的可以拐过去，只是别为了客套把它整个丢掉，也不能和节日此刻的进度对不上。";
			IReadOnlyList<ConversationEntry> history = _log.Recent(npc, 10);
			string system = _templates.Fill("festival_opening", new Dictionary<string, string?>
			{
				["FEST"] = m.Festival.Name,
				["FESTIVAL_RULES"] = _templates.Raw("festival_rules") ?? "",
				["FESTIVAL_DIRECTION"] = FestivalDirection(m, m.Festival.Direction),
				["VANILLA_BLOCK"] = anchor,
				["VILLAGER"] = m.PromptName,
				["FARMER_NAME"] = m.PlayerName,
				["HEART_COUNT"] = m.Hearts.ToString(),
				["SEASON_NOW"] = HistoryFormatter.SeasonName(m.Season),
				["DAY_NUM"] = m.Day.ToString(),
				["YEAR_NUM"] = m.Year.ToString(),
				["SKY"] = m.Weather,
				["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
				["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(npc, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
				["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
				["HOW_THEY_FEEL"] = m.EmotionalProfile,
				["JUST_GIVEN"] = m.Gift,
				["TOWN_FACTS"] = m.CanonicalLore,
				["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.ModContext, m.LocationContext),
				["MOOD_NOW"] = m.Mood,
				["RUMORS_HEARD"] = DialoguePrompts.Paragraphs(DialoguePrompts.Gossip(npc, m.GossipMemory), m.Awareness),
				["PAST_LIFE"] = m.PlayerProfile,
				["LOG_TEXT"] = HistoryText(npc, history, today, m.PlayerName, null, m.ContextType, m.ContextId),
				["LINE_LIMIT"] = _ai.ReplyChars.ToString(),
				["SPEAK_IN"] = _language()
			});
			AiResult r = await _ai.SendAsync(new ChatRequest(OpeningRequest, system, DialoguePrompts.FestivalUserTurn(m.PromptName), OpeningTokens, Temperature), ct).ConfigureAwait(false);
			if (!r.Ok || string.IsNullOrWhiteSpace(r.Text) || ct.IsCancellationRequested)
			{
				return null;
			}
			string text = Tidy(r.Text);
			lock (_sync)
			{
				_today[npc] = new TodayDialogue { Npc = npc, Line = text, GameLineHint = m.VanillaLine, Spent = true };
			}
			_recent.RecordOpening(npc, text);
			_diag.Debug($"{npc} 在 {m.Festival.Id} 上说：{text}");
			return text;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			_diag.Error($"生成 {npc} 的节日台词时出错：{ex.Message}");
			return null;
		}
		finally
		{
			lock (_sync)
			{
				_generating.Remove(npc);
			}
		}
	}

	/// <summary>表白或求婚：交给村民自己决定。status / narrative / vanilla 是调用方从游戏里读的关系状态。</summary>
	public async Task<ProposalDecision?> ProposalAsync(DialogueMaterial m, ProposalKind kind, string playerText, string? currentLine, string status, string narrative, string vanilla, GameDate today, CancellationToken ct = default)
	{
		string npc = m.NpcName;
		if (_templates.Raw(ProposalRequest) == null)
		{
			return null;
		}
		string system = _templates.Fill(ProposalRequest, new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["PROPOSAL_ACT"] = kind == ProposalKind.Dating ? "表白，问能不能和你交往" : "求婚",
			["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["BOND_STATUS"] = status,
			["FREE_TO_COURT"] = narrative,
			["GAME_BOND"] = vanilla,
			["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.PlayerProfile),
			["FROM_MODS"] = m.ModContext,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["BIG_MOMENTS"] = m.Milestones,
			["STORIES_NOW"] = m.Arc,
			["SETTLED_STORIES"] = m.CanonicalLore,
			["DRAMA_NOW"] = m.SocialDrama,
			["LOG_TEXT"] = HistoryText(npc, _log.Recent(npc, 10), today, m.PlayerName),
			["LAST_LINE"] = string.IsNullOrWhiteSpace(currentLine) ? TodayLine(npc) ?? "" : currentLine,
			["FARMER_SAID"] = PromptText.Wrap("PLAYER_MESSAGE", playerText, DialoguePrompts.PlayerTextMaxChars),
			["SPEAK_IN"] = _language()
		});
		AiResult r = await _ai.SendAsync(new ChatRequest(ProposalRequest, system, $"{m.PromptName} 怎么回应这次{(kind == ProposalKind.Dating ? "表白" : "求婚")}？", ReplyTokens, Temperature), ct).ConfigureAwait(false);
		if (!r.Ok)
		{
			return null;
		}
		ProposalDecision? d = ProposalParser.Parse(r.Text!, _ai.ReplyChars);
		if (d == null)
		{
			_diag.Warn($"{npc} 对{(kind == ProposalKind.Dating ? "表白" : "求婚")}的回答解析不了。");
		}
		return d;
	}

	/// <summary>约出去 / 约会 / 配偶主动邀约：交给村民自己决定。</summary>
	public async Task<OutingDecision?> OutingAsync(DialogueMaterial m, OutingContext c, string playerText, string? currentLine, GameDate today, CancellationToken ct = default)
	{
		string npc = m.NpcName;
		if (_templates.Raw(OutingRequest) == null || string.IsNullOrWhiteSpace(c.Options))
		{
			return null;
		}
		bool spouse = c.Kind != OutingKind.Invite;
		bool offer = c.Kind == OutingKind.SpouseOffer;
		string system = _templates.Fill(OutingRequest, new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["BOND_STATUS"] = c.Status,
			["FREE_TO_COURT"] = c.Narrative,
			["GAME_BOND"] = c.Vanilla,
			["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["BIG_MOMENTS"] = m.Milestones,
			["STORIES_NOW"] = m.Arc,
			["SETTLED_STORIES"] = m.CanonicalLore,
			["DRAMA_NOW"] = m.SocialDrama,
			["FROM_MODS"] = m.ModContext,
			["LOG_TEXT"] = HistoryText(npc, _log.Recent(npc, 10), today, m.PlayerName),
			["LAST_LINE"] = offer ? "" : PromptText.Wrap("CURRENT_NPC_DIALOGUE", string.IsNullOrWhiteSpace(currentLine) ? TodayLine(npc) ?? "" : currentLine, 800),
			["FARMER_SAID"] = offer ? "（农夫还没开口，这次是你先提。）" : PromptText.Wrap("PLAYER_INVITE", playerText, DialoguePrompts.PlayerTextMaxChars),
			["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.PlayerProfile),
			["OUTING_CHOICES"] = c.Options,
			["OUTING_STATE"] = c.State,
			["TEXT_KINDS"] = OutingPrompt.KindRules(c.Kind, c.Hot),
			["TONE_CHOICES"] = OutingPrompt.ToneValues(spouse, c.Hot),
			["SAMPLE_TONE"] = OutingPrompt.ToneExample(spouse),
			["SAMPLE_OUTING"] = OutingPrompt.TemplateExample(spouse),
			["SPEAK_IN"] = _language()
		});
		string user = offer ? $"这回由 {m.PromptName} 先开口，邀配偶 {m.PlayerName} 去上面列的那个地方；{m.PlayerName} 还没表态。" : $"{m.PromptName} 怎么回应这次{(spouse ? "约会" : "邀约")}？";
		AiResult r = await _ai.SendAsync(new ChatRequest(OutingRequest, system, user, ReplyTokens, Temperature), ct).ConfigureAwait(false);
		if (!r.Ok)
		{
			return null;
		}
		OutingDecision? d = OutingAi.Parse(r.Text!, _ai.ReplyChars);
		if (d == null)
		{
			_diag.Warn($"{npc} 对邀约的回答解析不了。");
		}
		else
		{
			_diag.Info($"{npc} 对邀约：{(d.Agrees ? "答应" : "没答应")}，语气 {d.Tone}，情绪 {d.Feeling}，好感 {d.Warmth}{(d.Instead != null ? "，改提 " + d.Instead.OutingId : "")}。");
		}
		return d;
	}

	/// <summary>
	/// 旁听：写几位村民当着农夫的面说的几句（一个人时是自言自语）。<paramref name="speakers"/> 是 (名字, 人设)；<paramref name="premise"/> 是心里想的事，可以为空；
	/// <paramref name="farmerTopic"/> 不空时，他们正背着农夫聊他最近的这件事。
	/// </summary>
	public async Task<IReadOnlyList<SceneLine>?> OverheardAsync(IReadOnlyList<(string Name, string Persona)> speakers, string premise, string location, int time, string season, CancellationToken ct = default, string farmerTopic = "")
	{
		List<string> names = speakers.Select(s => s.Name.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (names.Count == 0 || ct.IsCancellationRequested || _templates.Raw(OverheardRequest) == null)
		{
			return null;
		}
		bool alone = names.Count == 1;
		string joined = OverheardAi.JoinNames(names);
		string system = _templates.Fill(OverheardRequest, new Dictionary<string, string?>
		{
			["VOICES"] = string.Join(", ", names),
			["WHATS_UP"] = alone ? $"只有{names[0]}一个人在，正自己跟自己念叨。" : $"{joined}凑在一块儿说着话。",
			["WHO_THEY_ARE"] = OverheardAi.Personas(speakers.Where(s => names.Contains(s.Name.Trim(), StringComparer.OrdinalIgnoreCase))),
			["STAGE_NOTES"] = OverheardAi.Setting(location, time, season),
			["SETUP"] = farmerTopic.Length > 0 ? OverheardAi.FarmerTopicBlock(farmerTopic)
				: string.IsNullOrWhiteSpace(premise) ? "（没有特别惦记的事——就从这个地方、这个钟点自然会聊起的事里挑一件。）" : PromptText.Wrap("SCENE_PREMISE", premise, MomentRules.MaxPremiseChars),
			["FARMER_RULE"] = farmerTopic.Length > 0 ? OverheardAi.BehindBackRule : OverheardAi.NotAboutFarmerRule,
			["HOW_MANY_LINES"] = alone ? $"1～{MomentRules.MaxMonologueLines}" : $"2～{MomentRules.MaxOverheardLines}",
			["LINE_CHAR_CAP"] = OverheardAi.MaxLineChars.ToString(),
			["SPEAK_IN"] = _language()
		});
		string user = alone ? $"{names[0]}的这几句念叨，按格式交回来。" : $"{joined}这一来一回，按格式交回来。";
		AiResult r = await _ai.SendAsync(new ChatRequest(OverheardRequest, system, user, OpeningTokens, Temperature), ct).ConfigureAwait(false);
		if (!r.Ok || ct.IsCancellationRequested)
		{
			return null;
		}
		IReadOnlyList<SceneLine>? lines = OverheardAi.Parse(r.Text, names, OverheardAi.MaxLines(names.Count));
		if (lines == null)
		{
			_diag.Debug($"{string.Join("、", names)} 的旁听台词没有能用的。");
		}
		return lines;
	}

	/// <summary>答应以后，写出游场景里村民说的话（4～6 句）。<paramref name="scenery"/> 是布景的说明，可以为空。</summary>
	public async Task<IReadOnlyList<string>?> OutingLinesAsync(DialogueMaterial m, OutingPlan plan, string scenery, OutingRecord record, GameDate today, CancellationToken ct = default)
	{
		if (_templates.Raw(OutingLinesRequest) == null)
		{
			return null;
		}
		int count = Math.Clamp(plan.Lines, 4, 6);
		string guide = string.IsNullOrWhiteSpace(scenery) ? plan.Hint : $"{plan.Hint} 地方够的话，旁边摆着：{scenery}。";
		string system = _templates.Fill(OutingLinesRequest, new Dictionary<string, string?>
		{
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["SCENE_TITLE"] = plan.Title,
			["STAGE_PLACE"] = OutingCatalog.PlaceName(plan.Location),
			["SCENE_TONE"] = OutingAi.ToneName(plan.Type),
			["SCENE_GUIDANCE"] = guide,
			["SCENE_RULES"] = OutingPrompt.SceneRules(plan.Type),
			["HOW_MANY_LINES"] = count.ToString(),
			["FARMER_SAID"] = PromptText.Wrap("PLAYER_INVITE", record.Asked, 600),
			["ACCEPTANCE_BLOCK"] = PromptText.Wrap("ACCEPTANCE_LINE", record.Said, 600),
			["MEMORY_SUMMARY"] = record.ToRemember,
			["NATURE"] = PersonaPrompt.PersonalityBlock(m.NpcName, m.Personality),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["BOND_LEVEL"] = FriendshipTone.Describe(m.Hearts, m.EnmityHearts),
			["LOG_TEXT"] = HistoryText(m.NpcName, _log.Recent(m.NpcName, 10), today, m.PlayerName),
			["LINE_KEYS"] = OutingPrompt.LineKeys(count),
			["SPEAK_IN"] = _language()
		});
		AiResult r = await _ai.SendAsync(new ChatRequest(OutingLinesRequest, system, $"写 {m.PromptName} 在这段出游里说的 {count} 句话。", OpeningTokens, Temperature), ct).ConfigureAwait(false);
		IReadOnlyList<string>? lines = r.Ok ? OutingAi.ParseLines(r.Text!, count) : null;
		if (r.Ok && lines == null)
		{
			_diag.Warn($"{m.NpcName} 的出游台词缺了前四句里的某句，用内置的。");
		}
		return lines;
	}

	/// <summary>邀约这一轮记进对话记录，今天算聊过了。</summary>
	public void CommitOuting(DialogueMaterial m, OutingKind kind, string playerText, string? currentLine, OutingDecision d, GameDate today)
	{
		_log.Add(m.NpcName, new ConversationEntry
		{
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			Farmer = m.PlayerName,
			Opener = string.IsNullOrWhiteSpace(currentLine) ? State(m.NpcName)?.Line ?? "" : currentLine,
			FarmerReply = $"[{(kind == OutingKind.Invite ? "约出去" : "约会")}] {playerText}",
			Comeback = d.Says,
			Face = d.Feeling,
			HeartPoints = d.Warmth
		});
		_log.MarkTalkedToday(m.NpcName, today);
		lock (_sync)
		{
			if (_today.TryGetValue(m.NpcName, out TodayDialogue? s))
			{
				s.SpokeToday = true;
				s.OpenOffer = null;
			}
		}
	}

	/// <summary>节日上的邀请（跳舞、组队）：让 AI 判断答不答应。</summary>
	public async Task<FestivalInviteDecision?> FestivalInviteAsync(DialogueMaterial m, string playerText, string? currentLine, GameDate today, CancellationToken ct = default)
	{
		string npc = m.NpcName;
		FestivalAction? action = m.Festival?.Action;
		string? line = string.IsNullOrWhiteSpace(currentLine) ? TodayLine(npc) : currentLine;
		if (action == null || line == null || _templates.Raw("festival_invite") == null)
		{
			return null;
		}
		const int window = 10;
		bool dance = action.Kind == FestivalAction.Dance;
		InviteProtocol protocol = InviteProtocol.For(action.Kind);
		string system = _templates.Fill("festival_invite", new Dictionary<string, string?>
		{
			["FEST"] = m.Festival!.Name,
			["FESTIVAL_RULES"] = _templates.Raw("festival_rules") ?? "",
			["ACTION_LABEL"] = action.Label,
			["FESTIVAL_DIRECTION"] = FestivalDirection(m, m.Festival.Direction),
			["ACTION_PROMPT"] = FestivalDirection(m, action.Prompt),
			["GATE_NOTE"] = dance ? "交情只有 0～1 心时基本不答应，除非资料里有很特别、又和恋爱无关的理由。" : "门槛以上面这个邀请里写的为准。",
			["ELIGIBILITY"] = dance ? "" : "不符合邀请写明的条件时，直接回绝。",
			["REASON_CODES"] = string.Join(", ", protocol.Reasons),
			["FIRST_CODE"] = protocol.GateMet,
			["GATE_FIELD"] = protocol.GateField,
			["EXAMPLE_POINTS"] = protocol.ExamplePoints.ToString(),
			["REACTION_LENGTH"] = dance ? $"一两句，最多三句，{_ai.ReplyChars} 字以内" : "240 字以内",
			["VILLAGER"] = m.PromptName,
			["FARMER_NAME"] = m.PlayerName,
			["HEART_COUNT"] = m.Hearts.ToString(),
			["PAST_LIFE"] = m.PlayerProfile,
			["NATURE"] = PersonaPrompt.PersonalityBlock(npc, m.Personality),
			["PLAY_THE_ROLE"] = PersonaPrompt.UsageRules(npc, m.CardRewritten, PersonaPrompt.BondTone(m.Hearts, m.IsAdultRomanticPartner, m.IsSpouse)),
			["HOW_THEY_CHANGED"] = m.PersonalityEvolution,
			["NPC_DIALOGUE"] = line,
			["LOG_TEXT"] = HistoryText(npc, _log.Recent(npc, window), today, m.PlayerName, window, m.ContextType, m.ContextId),
			["WORLD_BRIEF"] = DialoguePrompts.Join(m.WorldContext, m.VillageState),
			["FROM_MODS"] = m.ModContext,
			["RUMORS_HEARD"] = DialoguePrompts.Paragraphs(DialoguePrompts.Gossip(npc, m.GossipMemory + m.TodayInteractions), m.Awareness),
			["MOOD_NOW"] = m.Mood,
			["HOW_THEY_FEEL"] = m.EmotionalProfile,
			["MILESTONES"] = m.Milestones,
			["ARC"] = m.Arc,
			["TOWN_FACTS"] = m.CanonicalLore,
			["SOCIAL_DRAMA"] = m.SocialDrama,
			["PLAYER_RESPONSE"] = PromptText.Wrap(dance ? "PLAYER_DANCE_INVITE" : "PLAYER_FESTIVAL_INVITATION", playerText, DialoguePrompts.PlayerTextMaxChars),
			["SPEAK_IN"] = _language()
		});
		AiResult r = await _ai.SendAsync(new ChatRequest(ReplyRequest, system, $"判断 {m.PromptName} 对「{action.Label}」的答复。", ReplyTokens, Temperature), ct).ConfigureAwait(false);
		return r.Ok ? FestivalInviteDecision.Parse(r.Text!, _ai.ReplyChars, _diag, protocol) : null;
	}

	/// <summary>主线程：把这次邀请和结果记进对话记录，这场对话算聊完。</summary>
	public void CommitInvite(DialogueMaterial m, string playerText, string? currentLine, FestivalInviteDecision d, GameDate today)
	{
		FestivalPack festival = m.Festival!;
		_log.Add(m.NpcName, new ConversationEntry
		{
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			Farmer = m.PlayerName,
			Setting = m.ContextType,
			SettingRef = m.ContextId,
			SettingName = m.ContextName,
			Opener = string.IsNullOrWhiteSpace(currentLine) ? State(m.NpcName)?.Line ?? "" : currentLine,
			FarmerReply = $"[节日邀请：{festival.Action?.Label}] {playerText}",
			Comeback = FestivalInviteText(festival, d, withReason: true),
			Face = d.Emotion,
			HeartPoints = d.FriendshipPoints
		});
		_log.MarkTalkedToday(m.NpcName, today);
		lock (_sync)
		{
			if (_today.TryGetValue(m.NpcName, out TodayDialogue? s))
			{
				s.SpokeToday = true;
			}
		}
	}

	/// <summary>表白/求婚这一轮写进对话记录，今天算聊过。</summary>
	public void CommitProposal(DialogueMaterial m, ProposalKind kind, string playerText, string? currentLine, ProposalDecision d, GameDate today)
	{
		_log.Add(m.NpcName, new ConversationEntry
		{
			Day = today.Day,
			Season = today.Season,
			Year = today.Year,
			Farmer = m.PlayerName,
			Opener = string.IsNullOrWhiteSpace(currentLine) ? State(m.NpcName)?.Line ?? "" : currentLine,
			FarmerReply = $"[{(kind == ProposalKind.Dating ? "表白" : "求婚")}] {playerText}",
			Comeback = d.Line,
			Face = d.Face,
			HeartPoints = d.Points
		});
		_log.MarkTalkedToday(m.NpcName, today);
		lock (_sync)
		{
			if (_today.TryGetValue(m.NpcName, out TodayDialogue? s))
			{
				s.SpokeToday = true;
			}
		}
	}

	public static string FestivalInviteText(FestivalPack festival, FestivalInviteDecision d, bool withReason = false)
	{
		string outcome = $"（{festival.Action?.Label}：{(d.Accepted ? "答应了" : "没答应")}{(withReason ? "，" + d.ReasonCode : "")}。）";
		return string.Join(" ", new[] { d.Reaction, outcome, d.ReasonSummary }.Where(p => !string.IsNullOrWhiteSpace(p)));
	}
}
