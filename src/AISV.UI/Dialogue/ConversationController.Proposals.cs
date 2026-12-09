using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Festivals;
using AISV.Core.Dialogue;
using AISV.Core.Outings;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Festivals;
using AISV.Game.Outings;
using AISV.Game.Social;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.GameData.Shops;
using StardewValley.Menus;
using GameDialogue = StardewValley.Dialogue;

namespace AISV.UI.Dialogue;

/// <summary>回复框里的节日邀请、表白和求婚：发出去、按结果改关系。</summary>
public sealed partial class ConversationController
{
	private void SubmitInvite(NPC npc, ReplyMenu menu, DialogueMaterial material, string text, string? currentLine, GameDate today, DateTime started, CancellationToken token)
	{
		Task.Run(async () =>
		{
			try
			{
				FestivalInviteDecision? decision = await _engine.FestivalInviteAsync(material, text, currentLine, today, token).ConfigureAwait(false);
				MainThread.Run(() =>
				{
					if (token.IsCancellationRequested)
					{
						return;
					}
					if (decision == null || Festivals?.ApplyInvite(npc, decision) != true)
					{
						_log.Warn($"{npc.Name} 对节日邀请没有给出能用的答复。");
						HandleFailedReply(npc, menu, started);
						return;
					}
					ApplyInvite(npc, menu, material, text, currentLine, decision, today);
				});
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				_log.Debug($"玩家不等 {npc.Name} 的答复了。");
			}
			catch (Exception ex)
			{
				if (!token.IsCancellationRequested)
				{
					_log.Error($"处理节日邀请时出错：{ex.Message}");
					MainThread.Run(() => HandleFailedReply(npc, menu, started));
				}
			}
		});
	}

	private void ApplyInvite(NPC npc, ReplyMenu menu, DialogueMaterial material, string text, string? currentLine, FestivalInviteDecision d, GameDate today)
	{
		FestivalPack festival = material.Festival!;
		_engine.CommitInvite(material, text, currentLine, d, today);
		_log.Info($"{npc.Name} 对「{festival.Action?.Label}」的答复：{(d.Accepted ? "答应" : "拒绝")}（{d.ReasonCode}）");
		Festivals?.MarkTalked(npc.Name);
		_aiNpcs.Remove(npc.Name);
		int heartsBefore = _relationships.EffectiveHearts(npc.Name);
		_relationships.React(npc, d.Emotion, d.FriendshipPoints);
		menu.ReleaseKeyboard();
		ShowReaction(npc, d.Reaction, d.Emotion);
		int points = _relationships.ClampInteraction(d.FriendshipPoints);
		_relationships.Add(npc.Name, points);
		try
		{
			FestivalInvited?.Invoke(new FestivalInviteOutcome(festival, npc, text, DialogueEngine.FestivalInviteText(festival, d), d, points, heartsBefore, currentLine ?? ""));
		}
		catch (Exception ex)
		{
			_log.Warn($"节日邀请之后的处理出错（{npc.Name}）：{ex.Message}");
		}
		ResetReplyState();
		CloseIfActive(menu);
	}

	private void SubmitProposal(NPC npc, ReplyMenu menu, DialogueMaterial material, ProposalKind kind, string text, bool keepSecret, string? currentLine, GameDate today, DateTime started, CancellationToken token)
	{
		ProposalService proposals = Proposals!;
		string status = proposals.Status(npc.Name), narrative = proposals.Narrative(npc.Name), vanilla = proposals.VanillaBlock(npc.Name);
		Task.Run(async () =>
		{
			try
			{
				ProposalDecision? d = await _engine.ProposalAsync(material, kind, text, currentLine, status, narrative, vanilla, today, token).ConfigureAwait(false);
				MainThread.Run(() =>
				{
					if (token.IsCancellationRequested)
					{
						return;
					}
					if (d == null)
					{
						HandleFailedReply(npc, menu, started);
						return;
					}
					string? failure = proposals.Apply(npc, kind, d, text);
					if (failure != null)
					{
						_aiNpcs.Remove(npc.Name);
						menu.ReleaseKeyboard();
						ShowReaction(npc, failure, "sad");
						ResetReplyState();
						CloseIfActive(menu);
						return;
					}
					ApplyProposal(npc, menu, material, kind, text, keepSecret, currentLine, d, today);
				});
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				_log.Debug($"玩家不等 {npc.Name} 的答复了。");
			}
			catch (Exception ex)
			{
				if (!token.IsCancellationRequested)
				{
					_log.Error($"处理表白求婚时出错：{ex.Message}");
					MainThread.Run(() => HandleFailedReply(npc, menu, started));
				}
			}
		});
	}

	private void ApplyProposal(NPC npc, ReplyMenu menu, DialogueMaterial material, ProposalKind kind, string text, bool keepSecret, string? currentLine, ProposalDecision d, GameDate today)
	{
		string opening = _engine.State(npc.Name)?.Line ?? "";
		_engine.CommitProposal(material, kind, text, currentLine, d, today);
		_aiNpcs.Remove(npc.Name);
		_relationships.React(npc, d.Face, d.Points);
		menu.ReleaseKeyboard();
		ShowReaction(npc, d.Line, d.Face);
		int points = _relationships.ClampInteraction(d.Points);
		_relationships.Add(npc.Name, points);
		NpcReaction reaction = new NpcReaction { Reaction = d.Line, Emotion = d.Face, FriendshipPoints = d.Points };
		if (!StardewModdingAPI.Context.IsMainPlayer)
		{
			SubmitDialogueStateProposal(
				npc,
				text,
				d.Line,
				keepSecret,
				reaction,
				points,
				today,
				kind: "proposal",
				moodOverride: Math.Max(3, points * 2),
				forceRomance: true);
		}
		try
		{
			Proposed?.Invoke(new Exchange(npc, text, d.Line, keepSecret, reaction, currentLine ?? "", opening, "relationship_proposal:" + (kind == ProposalKind.Dating ? "dating" : "marriage"), material.Hearts), points);
		}
		catch (Exception ex)
		{
			_log.Warn($"表白求婚之后的处理出错（{npc.Name}）：{ex.Message}");
		}
		_engine.CompleteDaily(npc.Name, today);
		ResetReplyState();
		CloseIfActive(menu);
	}
}
