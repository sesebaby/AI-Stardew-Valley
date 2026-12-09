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

/// <summary>一位村民今天的对话状态（只在内存里，新的一天清空）。</summary>
public sealed class TodayDialogue
{
	/// <summary>生成这句开场白时参考的游戏原台词（回复时作为弱参考）。</summary>
	public string GameLineHint { get; set; } = "";

	public string? HeldFace { get; set; }

	/// <summary>配偶对话中途关掉时留着的上一句反应和剩余轮数，再点配偶时接着聊。</summary>
	public string? HeldReply { get; set; }

	public int HeldTurns { get; set; }

	public string Line { get; set; } = "";

	/// <summary>开场白附带的快捷回复（没有为空）。</summary>
	public IReadOnlyList<QuickReply> Quick { get; set; } = Array.Empty<QuickReply>();

	/// <summary>配偶的这场对话已经算进每天的场数。</summary>
	public bool Logged { get; set; }

	public string Npc { get; init; } = "";

	/// <summary>配偶在开场白里主动约了出去，等农夫回答（回答前不开回复框）。</summary>
	public OutingDecision? OpenOffer { get; set; }

	public bool Spent { get; set; }

	/// <summary>这场对话已经有过回复（或被跳过）。</summary>
	public bool SpokeToday { get; set; }

	public bool WithSpouse { get; set; }

	public void PreservePendingSpouseResponse(string? dialogue, int remainingTurns, string? emotion = null)
	{
		if (WithSpouse && SpokeToday && !Logged && remainingTurns > 0 && !string.IsNullOrWhiteSpace(dialogue))
		{
			HeldReply = dialogue;
			HeldFace = emotion;
			HeldTurns = remainingTurns;
		}
	}

	public void ClearPendingResponse()
	{
		HeldReply = null;
		HeldFace = null;
		HeldTurns = 0;
	}
}
