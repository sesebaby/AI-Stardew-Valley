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

/// <summary>节日里的对话：替换节日台词、节日开场白。</summary>
public sealed partial class ConversationController
{
	/// <summary>Harmony 前缀走到这里：点了节日上的村民。null = 交给游戏，false = 我们接手。</summary>
	private bool? OnFestivalCheck(NPC npc, Farmer who, GameLocation location, FestivalPack festival)
	{
		string name = npc.Name;
		bool allowVanilla = _config().GameLinesWhenAiDown;
		if (string.IsNullOrEmpty(name) || !npc.IsVillager || !_npcs.IsEnabled(npc) || who.ActiveObject != null)
		{
			return null;
		}
		if (_generating)
		{
			return allowVanilla ? null : false;
		}
		if (HasContinuedDialogue(npc) || HasPendingAiDialogue(npc))
		{
			return null;
		}
		TodayDialogue? state = _engine.State(name);
		if (state != null && state.Spent && !state.SpokeToday && !string.IsNullOrEmpty(state.Line))
		{
			Present(npc, state.Line, null);
			return false;
		}
		if (Festivals!.HasTalked(name) || state?.SpokeToday == true)
		{
			Festivals.MarkTalked(name);
			return allowVanilla ? null : false;
		}
		if (_ai.IsDialogueUnavailable())
		{
			Festivals.NotifyUnavailable("AI 现在用不了");
			return null;
		}
		if (Game1.activeClickableMenu != null)
		{
			return null;
		}
		_executingVanilla = true;
		try
		{
			npc.checkAction(who, location);
		}
		finally
		{
			_executingVanilla = false;
		}
		if (Game1.activeClickableMenu is DialogueBox && TryReadFestivalLine(npc, out GameDialogue? vanilla, out string line))
		{
			StartFestivalGeneration(npc, location, festival, vanilla, line);
		}
		return false;
	}

	/// <summary>节日上大多数村民是游戏直接开对话框：框打开后下一帧把它换成 AI 的话。</summary>
	private void ScheduleFestivalReplacement(NPC? speaker)
	{
		if (speaker == null || _generating || _executingVanilla || Festivals?.Active is not FestivalPack festival || _aiNpcs.Contains(speaker.Name) || !CanStartFestivalLine(speaker))
		{
			return;
		}
		Game1.delayedActions.Add(new DelayedAction(1, () =>
		{
			try
			{
				if (!_generating && !_executingVanilla && Festivals?.Active == festival && Game1.activeClickableMenu is DialogueBox && string.Equals(Game1.currentSpeaker?.Name, speaker.Name, StringComparison.OrdinalIgnoreCase)
					&& CanStartFestivalLine(speaker) && TryReadFestivalLine(speaker, out GameDialogue? vanilla, out string line))
				{
					StartFestivalGeneration(speaker, Game1.currentLocation, festival, vanilla, line);
				}
			}
			catch (Exception ex)
			{
				_log.Error($"替换 {speaker.Name} 的节日台词时出错：{ex.Message}");
			}
		}));
	}

	private bool CanStartFestivalLine(NPC npc)
	{
		string name = npc.Name;
		if (string.IsNullOrEmpty(name) || !npc.IsVillager || !_npcs.IsEnabled(npc) || Game1.player?.ActiveObject != null || HasPendingAiDialogue(npc))
		{
			return false;
		}
		if (Festivals!.HasTalked(name) || _engine.State(name)?.SpokeToday == true)
		{
			Festivals.MarkTalked(name);
			return false;
		}
		if (_ai.IsDialogueUnavailable())
		{
			Festivals.NotifyUnavailable("AI 现在用不了");
			return false;
		}
		return true;
	}

	/// <summary>游戏这一刻要说的话；带选项、问答的不算闲聊，不碰它。</summary>
	private static bool TryReadFestivalLine(NPC npc, out GameDialogue? dialogue, out string line)
	{
		line = "";
		dialogue = (Game1.activeClickableMenu as DialogueBox)?.characterDialogue ?? (npc.CurrentDialogue.Count > 0 ? npc.CurrentDialogue.Peek() : null);
		string raw = dialogue?.getCurrentDialogue() ?? "";
		if (!FestivalLine.IsPlainChat(raw) || (Game1.activeClickableMenu as DialogueBox)?.isQuestion == true)
		{
			return false;
		}
		line = FestivalLine.Normalize(raw);
		return line.Length > 0;
	}

	private void StartFestivalGeneration(NPC npc, GameLocation? location, FestivalPack festival, GameDialogue? vanilla, string vanillaLine)
	{
		string name = npc.Name;
		_generating = true;
		_dialogueSpeaker = null;
		_current = null;
		(Game1.activeClickableMenu as DialogueBox)?.closeDialogue();
		DialogueMaterial material = _materials.Build(npc, location?.Name, vanillaLine, awarenessFeelings: false, festival: festival);
		GameDate today = GameState.Today;
		TimeSpan budget = TimeSpan.FromSeconds(SlotRouter.DialogueWatchdogSeconds(_config()));
		int epoch = _epoch;
		GameLocation? place = Game1.currentLocation;
		Event? occasion = place?.currentEvent;
		CancellationTokenSource cts = new CancellationTokenSource();
		GenerationStatus.Begin(name, _npcs.Names.Display(name), cts, budget);
		Task.Run(async () =>
		{
			string? line = null;
			string why = "没有生成出台词";
			try
			{
				Task<string?> task = _engine.FestivalOpeningAsync(material, today, cts.Token);
				if (await Task.WhenAny(task, Task.Delay(budget)).ConfigureAwait(false) == task)
				{
					line = await task.ConfigureAwait(false);
				}
				else
				{
					cts.Cancel();
					why = $"等了 {budget.TotalSeconds:0} 秒";
				}
			}
			catch (OperationCanceledException)
			{
				why = "玩家不等了";
			}
			catch (Exception ex)
			{
				why = ex.Message;
			}
			finally
			{
				GenerationStatus.End(name);
				cts.Dispose();
			}
			MainThread.Run(() =>
			{
				_generating = false;
				if (epoch != _epoch || !Context.IsWorldReady || Game1.currentLocation != place || Game1.currentLocation?.currentEvent != occasion || Game1.activeClickableMenu != null || Game1.dialogueUp)
				{
					return;
				}
				if (!string.IsNullOrEmpty(line))
				{
					Present(npc, line, null);
					return;
				}
				Festivals?.NotifyUnavailable(why);
				npc.CurrentDialogue.Clear();
				npc.CurrentDialogue.Push(vanilla ?? new GameDialogue(npc, null, vanillaLine));
				Draw(npc);
			});
		});
	}
}
