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

/// <summary>
/// 一次对话要用的全部材料。游戏层在主线程上取好游戏状态，各子系统交出自己的提示词块；没有的块留空。
/// </summary>
public sealed class DialogueMaterial
{
	public string NpcName { get; init; } = "";

	/// <summary>游戏语言里的名字。提示词用它：内部名是英文，中文对话里会被模型原样说出来。</summary>
	public string DisplayName { get; init; } = "";

	public string PromptName => string.IsNullOrWhiteSpace(DisplayName) ? NpcName : DisplayName;

	/// <summary>玩家改写过这位村民的角色卡。</summary>
	public bool CardRewritten { get; init; }

	public string PlayerName { get; init; } = "";

	/// <summary>有效心数（启用敌意时扣掉敌意心数）。</summary>
	public int Hearts { get; init; }

	/// <summary>游戏里的好感心数（回复评估里告诉 AI 的心数）。</summary>
	public int RawHearts { get; init; }

	public int EnmityHearts { get; init; }

	public string Season { get; init; } = "spring";

	public int Day { get; init; } = 1;

	public int Year { get; init; } = 1;

	public string Weather { get; init; } = "";

	public string Location { get; init; } = "";

	public bool IsSpouse { get; init; }

	public bool IsAdultRomanticPartner { get; init; }

	public string Personality { get; init; } = "";

	/// <summary>孩子或写得像孩子（游戏层按名单、年龄和人设算好）。</summary>
	public bool IsChildCoded { get; init; }

	public string PersonalityEvolution { get; init; } = "";

	/// <summary>开场白用的"关于农夫"块（亲疏按有效心数算）。</summary>
	public string PlayerProfile { get; init; } = "";

	/// <summary>回复评估用的"关于农夫"块（亲疏按游戏好感心数算）。</summary>
	public string ReplyPlayerProfile { get; init; } = "";

	public string GossipMemory { get; init; } = "";

	/// <summary>"你亲眼见过的事"（可能带着想说的心事）。</summary>
	public string Awareness { get; init; } = "";

	public string TodayInteractions { get; init; } = "";

	/// <summary>世界背景 + 几天没聊 + 各功能的一句话提示。</summary>
	public string WorldContext { get; init; } = "";

	/// <summary>农夫当前穿搭与反差摘要（供开场白与回应自然提及）。</summary>
	public string OutfitContext { get; set; } = "";

	public string ModContext { get; init; } = "";

	public string LocationContext { get; init; } = "";

	public string Mood { get; init; } = "";

	public bool LowMood { get; init; }

	public bool HighMood { get; init; }

	public string EmotionalProfile { get; init; } = "";

	/// <summary>事件账本投影（近 14 天重点、高光回忆与封存胶囊）。</summary>
	public string EventLedger { get; init; } = "";

	public string Gift { get; init; } = "";

	public string Events { get; init; } = "";

	public string Milestones { get; init; } = "";

	public string NpcInteractions { get; init; } = "";

	public string Promises { get; init; } = "";

	public string Favors { get; init; } = "";

	public string ItemRequest { get; init; } = "";

	public string Arc { get; init; } = "";

	public string SocialDrama { get; init; } = "";

	public string VillageState { get; init; } = "";

	public string CanonicalLore { get; init; } = "";

	/// <summary>游戏原来这一刻要说的台词（成人包改过的村民不给）。</summary>
	public string VanillaLine { get; init; } = "";

	/// <summary>调用方指定的开场方向（例如从别的功能跳过来）；有它时不走心事件后续和故事弧后续台词。</summary>
	public string OpeningFocus { get; init; } = "";

	/// <summary>回复 JSON 里提议层、AI 礼物要加的字段说明。</summary>
	public string ProposalJson { get; init; } = "";

	public bool AdultRelationshipDrama { get; init; }

	public IReadOnlySet<int> EventsSeen { get; init; } = new HashSet<int>();

	public Func<int, bool>? IsReplacedHeartEvent { get; init; }

	/// <summary>回复字数另有上限（如信使）时填；0 = 用默认的回复字数。</summary>
	public int MaxReplyChars { get; init; }

	/// <summary>农夫生日当天：回复时额外的说明（放进回复提示词）。平时为空。</summary>
	public string ReplyBirthday { get; init; } = "";

	/// <summary>记进对话记录时给这一轮加的说明（比如"那天是农夫生日"）。</summary>
	public string? ReplyHistoryNote { get; init; }

	/// <summary>节日上的对话：是哪个节日。平时为 null。</summary>
	public FestivalPack? Festival { get; init; }

	/// <summary>信使上的文字聊天（不是当面）。</summary>
	public bool Messenger { get; init; }

	/// <summary>回复提示词里附加的场合说明（信使的照片、深夜、生日等）。</summary>
	public string ChannelSection { get; init; } = "";

	public string ContextType => Festival != null ? "festival" : Messenger ? AISV.Core.Messenger.MessengerRules.ContextType : "daily";

	public string ContextId => Festival?.Id ?? (Messenger ? AISV.Core.Messenger.MessengerRules.ContextId : "");

	public string ContextName => Festival?.Name ?? (Messenger ? "信使" : "");
}

public enum OpeningKind
{
	Cached,
	PostResolution,
	FirstMeeting,
	HeartEventFollowup,
	Regular
}
