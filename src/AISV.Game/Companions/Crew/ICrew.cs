using System.Collections.Generic;
using AISV.Core.Companions;
using Microsoft.Xna.Framework;
using StardewValley;

namespace AISV.Game.Companions;

/// <summary>同伴：跟着农夫走、帮着干活、上门帮工时在一片地里干。帮工、提议、帮工页都只认这个接口。</summary>
public interface ICrew
{
	bool IsAvailable { get; }

	void Enqueue(PendingOffer offer);

	/// <summary>上门帮工：在 location 里以 center 为中心、radius 格内干；tiles 不为空时只干这几格（照看动物不限）。</summary>
	bool StartSiteWork(NPC npc, string task, string location, Point center, int radius, IReadOnlyCollection<Vector2>? tiles = null);

	void EndSiteWork(NPC npc);

	/// <summary>现在跟着你的人（帮工页）。</summary>
	IReadOnlyList<(string Npc, string Task, int Price, int? JoinedAt, bool Site)> Members();

	/// <summary>让跟着的人先回去（帮工页上的按钮）。</summary>
	bool SendHome(string npc);

	string PromptLine(string npc);

	/// <summary>当前下矿战术态（15 秒覆盖后自动归回 None）。</summary>
	TacticState Tactics { get; }

	/// <summary>下达下矿战术指令（轮盘触发）。</summary>
	void SetTactic(TacticOrder order);

	/// <summary>当前地图活跃的非上门跟随同伴（复用缓冲区，零每帧分配）。</summary>
	IReadOnlyList<NPC> ActiveFollowers();
}
