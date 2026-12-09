using System;
using AISV.Game.Companions.Crew;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewValley;

namespace AISV.Game.Companions;

/// <summary>
/// 一位正跟着农夫（或在一片地里干活）的村民：带着走的 <see cref="Seeker.Escort"/>、手上的农活/钓鱼/下矿行为器，和入队前的几个标志（离队时原样放回去）。
/// </summary>
internal sealed class CrewMember
{
	public CrewMember(
		NPC npc,
		long leader,
		string task,
		ChoreRunner? chores,
		FishHelper? fish = null,
		MineHelper? mine = null,
		Func<bool>? allowMines = null)
	{
		Npc = npc;
		Leader = leader;
		Task = task;
		Chores = chores;
		Fish = fish;
		Mine = mine;
		Escort = new Seeker.Escort(npc, allowMines);
		IgnoredBefore = npc.ignoreScheduleToday;
		FollowBefore = npc.followSchedule;
		PassableBefore = npc.farmerPassesThrough;
	}

	public NPC Npc { get; }

	/// <summary>跟着谁（农夫的 UniqueMultiplayerID）。</summary>
	public long Leader { get; }

	/// <summary>当前约定的任务类型（follow / water / ... / fish / mine / fight）。</summary>
	public string Task { get; }

	public Seeker.Escort Escort { get; }

	/// <summary>约好的农活（只是陪着走或钓鱼/下矿/打怪时为空）。</summary>
	public ChoreRunner? Chores { get; }

	/// <summary>跟随钓鱼助手（仅 task == "fish" 时创建）。</summary>
	public FishHelper? Fish { get; }

	/// <summary>下矿/战斗/采矿/救场助手（非上门跟随同伴持有）。</summary>
	public MineHelper? Mine { get; }

	/// <summary>上门帮工：只在这片地里干，不跟人走。</summary>
	public string? SiteLocation { get; init; }

	public Point SiteCenter { get; init; }

	public int SiteRadius { get; init; }

	public bool IsSite => SiteLocation != null;

	public bool IgnoredBefore { get; }

	public bool FollowBefore { get; }

	public bool PassableBefore { get; }

	/// <summary>走不到你身边连着几次了（太久就直接挪过来）。</summary>
	public int LostChecks { get; set; }

	/// <summary>你进了他不进的地方（矿洞、不够熟的家），他已经说过在外面等。</summary>
	public bool Waiting { get; set; }

	/// <summary>上次冒一句的游戏时间。</summary>
	public int LastLine { get; set; } = -1;

	/// <summary>入队：别走日程、别挡农夫的路，结束手上的动作。</summary>
	public void Hold()
	{
		Npc.ignoreScheduleToday = true;
		Npc.followSchedule = false;
		Npc.queuedSchedulePaths.Clear();
		Npc.IsWalkingInSquare = false;
		Npc.controller = null;
		Npc.temporaryController = null;
		Npc.Halt();
		Seeker.Unfreeze?.Invoke(Npc);
		Npc.farmerPassesThrough = true;
	}

	/// <summary>离队：行为器全停、标志放回去、速度复原。</summary>
	public void Release()
	{
		Chores?.Stop();
		Fish?.Stop();
		Mine?.Stop();
		Escort.Release();
		Npc.ignoreScheduleToday = IgnoredBefore;
		Npc.farmerPassesThrough = PassableBefore;
		Npc.followSchedule = FollowBefore || (Npc.Schedule != null && !IgnoredBefore);
	}
}
