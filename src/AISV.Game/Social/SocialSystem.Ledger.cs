using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Dialogue;
using AISV.Core.Social;
using AISV.Game.Dialogue;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;

namespace AISV.Game.Social;

/// <summary>记忆账本联动：事件记录、跨季回忆微粒、重大人生转折、夜间入账与晨间压缩。</summary>
public sealed partial class SocialSystem
{
	private const int MaxMorningLedgerCapsules = 2;

	public sealed record LedgerForwardPayload(
		string Kind,
		string Summary,
		IReadOnlyList<string> Participants,
		IReadOnlyList<string>? Witnesses,
		GameDate Date,
		float Importance,
		bool AutoPin);

	public sealed record LedgerPinForwardPayload(string Npc, string TargetId, bool Pin);

	/// <summary>联机农场帮手向房主转发记账事件。</summary>
	public event Action<LedgerForwardPayload>? LedgerForwarded;

	/// <summary>联机农场帮手向房主转发高光钉选/取消钉选。</summary>
	public event Action<LedgerPinForwardPayload>? LedgerPinForwarded;

	public EventLedger Ledger { get; }

	public MemoryStardust Stardust { get; } = new();

	/// <summary>记录一条记忆账本事件；联机农场帮手会转发给房主，再通过共享文档同步。</summary>
	public void RecordLedgerEvent(
		string kind,
		string summary,
		IEnumerable<string> participants,
		IEnumerable<string>? witnesses,
		GameDate date,
		float importance = 0.5f,
		bool autoPinMilestone = false)
	{
		if (_store() == null || string.IsNullOrWhiteSpace(summary))
		{
			return;
		}
		List<string> who = participants
			.Where(n => !string.IsNullOrWhiteSpace(n))
			.Select(n => n.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		if (who.Count == 0)
		{
			return;
		}
		List<string>? seenBy = witnesses?
			.Where(n => !string.IsNullOrWhiteSpace(n))
			.Select(n => n.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		string cleanSummary = TruncateLedgerText(summary, 140);
		if (Context.IsMainPlayer || LedgerForwarded == null)
		{
			Ledger.Record(kind, cleanSummary, who, seenBy, date, importance, autoPinMilestone);
		}
		else
		{
			LedgerForwarded.Invoke(new LedgerForwardPayload(kind, cleanSummary, who, seenBy, date, importance, autoPinMilestone));
		}
	}

	/// <summary>
	/// 刻录重大里程碑（表白、求婚、婚礼、迎子、心愿达成、心事件等）：
	/// 自动置顶记忆账本，主线程同地图触发暖金萤火，并给性格基线加上 ±0.15 的永久转折。
	/// </summary>
	public void RecordMilestone(
		string npc,
		string kind,
		string summary,
		GameDate? date = null,
		string? traitKey = null,
		float traitShift = 0.15f,
		IEnumerable<string>? witnesses = null,
		float importance = 0.9f)
	{
		if (_store() == null || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(summary))
		{
			return;
		}
		GameDate today = date ?? GameState.Today;
		RecordLedgerEvent(kind, summary, new[] { npc }, witnesses, today, importance, autoPinMilestone: true);
		(string resolvedTrait, float resolvedShift) = ResolveTurningPoint(kind, traitKey, traitShift);
		Personality.RecordTurningPoint(npc, resolvedTrait, resolvedShift, TruncateLedgerText(summary, 120), today);
		SparkBond(npc);
	}

	/// <summary>手动将指定事件钉选为高光回忆；仅在无菜单遮挡时触发暖金萤火微粒，联机农场帮手转发给房主。</summary>
	public bool PinHighlight(string npc, string entryId)
	{
		if (_store() == null || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(entryId))
		{
			return false;
		}
		string cleanNpc = npc.Trim();
		string cleanId = entryId.Trim();
		PinResult res = Ledger.PinManual(cleanNpc, cleanId);
		if (!Context.IsMainPlayer && LedgerPinForwarded != null)
		{
			if (res.Full)
			{
				return false;
			}
			LedgerPinForwarded.Invoke(new LedgerPinForwardPayload(cleanNpc, cleanId, Pin: true));
			if (Game1.activeClickableMenu == null)
			{
				SparkBond(cleanNpc);
			}
			return true;
		}
		if (res.Success && Game1.activeClickableMenu == null)
		{
			SparkBond(cleanNpc);
		}
		return res.Success;
	}

	/// <summary>取消高光回忆钉选；联机农场帮手转发给房主。</summary>
	public bool UnpinHighlight(string npc, string highlightIdOrEntryId)
	{
		if (_store() == null || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(highlightIdOrEntryId))
		{
			return false;
		}
		string cleanNpc = npc.Trim();
		string cleanTarget = highlightIdOrEntryId.Trim();
		bool unpinned = Ledger.Unpin(cleanNpc, cleanTarget);
		if (!Context.IsMainPlayer && LedgerPinForwarded != null)
		{
			LedgerPinForwarded.Invoke(new LedgerPinForwardPayload(cleanNpc, cleanTarget, Pin: false));
			return true;
		}
		return unpinned;
	}

	/// <summary>对话完成时检查回复是否重提跨季旧事；命中则触发晴空蓝「秘密回忆」萤火。</summary>
	public void CheckAndSparkRecall(string npc, string replyText, GameDate today)
	{
		if (_store() == null || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(replyText))
		{
			return;
		}
		RecallResult res = Ledger.NoteRecall(npc, replyText, today);
		if (res.Matched && res.CrossSeason && Game1.currentLocation != null)
		{
			NPC? npcObj = Game1.getCharacterFromName(npc);
			if (npcObj != null && npcObj.currentLocation == Game1.currentLocation)
			{
				Stardust.Spawn(npcObj, StardustKind.Secret);
			}
		}
	}

	private void RecordMilestonesDelta(string npc, int beforeCount, GameDate today)
	{
		IReadOnlyList<RelationshipMilestone> all = Milestones.For(npc);
		if (all.Count <= beforeCount)
		{
			return;
		}
		for (int i = beforeCount; i < all.Count; i++)
		{
			RelationshipMilestone m = all[i];
			string desc = $"{Display(npc)}：{MilestoneBook.Describe(m)}";
			if (string.Equals(m.Kind, "first_conversation", StringComparison.OrdinalIgnoreCase))
			{
				RecordLedgerEvent(m.Kind, desc, new[] { npc }, null, today, importance: 0.65f, autoPinMilestone: false);
			}
			else
			{
				RecordMilestone(npc, m.Kind, desc, today);
			}
		}
	}

	private void RecordAfterTalkLedger(Exchange x, int mood, bool milestones, GameDate today)
	{
		string npc = x.Npc.Name;
		string replyText = !string.IsNullOrWhiteSpace(x.ShownReaction) ? x.ShownReaction : x.Reaction.Reaction;
		if (!SkippedReply.Is(x.PlayerText) && !string.IsNullOrWhiteSpace(replyText))
		{
			int hearts = Math.Max(x.HeartsBefore, _relationships.EffectiveHearts(npc));
			bool hasAction = x.Reaction.ActionResponse != null
				|| x.Reaction.RequestedFavor != null
				|| x.Reaction.Proposal != null
				|| x.Reaction.Gift != null
				|| !string.IsNullOrWhiteSpace(x.Reaction.ArcObjectiveCompleted);
			bool significant = hearts >= 4 || mood != 0 || Math.Abs(x.Reaction.FriendshipPoints) >= 15 || hasAction || !milestones;
			if (significant)
			{
				string said = TruncateLedgerText(x.Words, 45);
				string reply = TruncateLedgerText(replyText, 75);
				string summary = said.Length > 0
					? $"{Player}说「{said}」，{Display(npc)}回应「{reply}」"
					: $"{Display(npc)}对{Player}说「{reply}」";
				float importance = hasAction ? 0.75f : (mood != 0 || Math.Abs(x.Reaction.FriendshipPoints) >= 15) ? 0.6f : 0.45f;
				RecordLedgerEvent(!milestones ? "outing" : "dialogue", summary, new[] { npc }, null, today, importance);
			}
		}
		CheckAndSparkRecall(npc, replyText, today);
	}

	private void RecordProposalLedger(Exchange x, int points, GameDate today)
	{
		string npc = x.Npc.Name;
		RelationshipMilestone? latest = Milestones.For(npc)
			.LastOrDefault(m => m.Day == today.Day && string.Equals(m.Season, today.Season, StringComparison.OrdinalIgnoreCase) && m.Year == today.Year
				&& m.Kind is "started_dating" or "engaged" or "dating_declined" or "marriage_declined" or "romantic_boundary_set");
		if (points > 0 || latest?.Kind is "started_dating" or "engaged")
		{
			string kind = latest?.Kind ?? "proposal";
			string detail = !string.IsNullOrWhiteSpace(latest?.Note) ? latest!.Note : TruncateLedgerText(x.ShownReaction, 90);
			RecordMilestone(npc, kind, $"{Player}向{Display(npc)}表达心意：{detail}", today, "romantic_openness", 0.15f);
		}
		else if (latest != null)
		{
			string summary = $"{Player}向{Display(npc)}表白/求婚未果：{TruncateLedgerText(latest.Note.Length > 0 ? latest.Note : x.ShownReaction, 90)}";
			RecordLedgerEvent(latest.Kind, summary, new[] { npc }, null, today, importance: 0.75f);
			if (latest.Kind == "romantic_boundary_set")
			{
				Personality.RecordTurningPoint(npc, "romantic_openness", -0.15f, TruncateLedgerText(summary, 120), today);
			}
		}
	}

	private void RecordGiftLedger(string npc, string itemName, string tasteWord, bool birthday, GameDate today)
	{
		bool loved = string.Equals(tasteWord, "loved", StringComparison.OrdinalIgnoreCase);
		bool hated = string.Equals(tasteWord, "hated", StringComparison.OrdinalIgnoreCase);
		if (!birthday && !loved && !hated)
		{
			return;
		}
		float importance = birthday && loved ? 0.9f
			: birthday && hated ? 0.85f
			: loved || hated ? 0.8f
			: 0.72f;
		string summary = (birthday, loved, hated) switch
		{
			(true, true, _) => $"{Player}在{Display(npc)}生日那天送了最喜欢的{itemName}",
			(true, _, true) => $"{Player}在{Display(npc)}生日那天送了讨厌的{itemName}",
			(true, _, _) => $"{Player}在{Display(npc)}生日那天送了{itemName}",
			(false, true, _) => $"{Player}送给{Display(npc)}最喜欢的{itemName}",
			_ => $"{Player}送给{Display(npc)}讨厌的{itemName}"
		};
		RecordLedgerEvent("gift", summary, new[] { npc }, null, today, importance);
	}

	private void CheckDailyLifeMilestones(GameDate today)
	{
		if (!Context.IsMainPlayer || Game1.player == null)
		{
			return;
		}
		string? spouse = Game1.player.spouse;
		if (string.IsNullOrWhiteSpace(spouse) || !_npcs.IsEnabled(spouse))
		{
			return;
		}
		if (Game1.player.friendshipData.TryGetValue(spouse, out Friendship? f)
			&& f.WeddingDate != null
			&& f.WeddingDate.TotalDays == today.TotalDays
			&& !Milestones.For(spouse).Any(m => string.Equals(m.Kind, "player_wedding", StringComparison.OrdinalIgnoreCase)))
		{
			string summary = $"{Player}和{Display(spouse)}举行了婚礼";
			Milestones.AddCustom(spouse, "player_wedding", summary, today);
			RecordMilestone(spouse, "wedding", summary, today, "openness", 0.15f);
		}
		foreach (Child child in Game1.player.getChildren())
		{
			if (child == null || child.daysOld.Value != 0 || string.IsNullOrWhiteSpace(child.Name))
			{
				continue;
			}
			string key = $"child_birth:{child.Name}";
			if (!Milestones.For(spouse).Any(m => string.Equals(m.Kind, key, StringComparison.OrdinalIgnoreCase)))
			{
				string summary = $"{Player}和{Display(spouse)}迎来了孩子{child.Name}";
				Milestones.AddCustom(spouse, key, summary, today);
				RecordMilestone(spouse, "child_birth", summary, today, "kindness", 0.15f);
			}
		}
	}

	private void QueueLedgerCompression(GameDate today)
	{
		IReadOnlyList<CompressionBatch> candidates = Ledger.CollectCompressionCandidates(today);
		if (candidates.Count == 0)
		{
			int pruned = Ledger.PruneExpired(today.TotalDays);
			if (pruned > 0)
			{
				Persist(_store());
			}
			return;
		}
		List<(string Npc, string DisplayName, string PeriodKey, IReadOnlyList<EventLedgerEntry> Entries)> batch = candidates
			.Take(MaxMorningLedgerCapsules)
			.Select(c => (c.Npc, Display(c.Npc), c.PeriodKey, c.Entries))
			.ToList();
		Enqueue("压缩记忆账本", async ct =>
		{
			List<(string Npc, string PeriodKey, LedgerCompressionResult Result)> sealedCapsules = new();
			foreach ((string npc, string displayName, string periodKey, IReadOnlyList<EventLedgerEntry> entries) in batch)
			{
				if (ct.IsCancellationRequested)
				{
					break;
				}
				try
				{
					LedgerCompressionResult? res = await Ai.CompressLedgerAsync(npc, displayName, periodKey, entries, ct).ConfigureAwait(false);
					if (res != null && !string.IsNullOrWhiteSpace(res.Summary))
					{
						sealedCapsules.Add((npc, periodKey, res));
					}
				}
				catch (Exception ex) when (ex is not OperationCanceledException)
				{
					_log.Warn($"{npc} 的记忆账本压缩失败：{ex.Message}");
				}
			}
			return () =>
			{
				int count = 0;
				foreach ((string npc, string periodKey, LedgerCompressionResult res) in sealedCapsules)
				{
					if (Ledger.VerifyAndSealCapsule(npc, periodKey, res.Summary, res.EvidenceIds, today.TotalDays))
					{
						count++;
					}
				}
				int pruned = Ledger.PruneExpired(today.TotalDays);
				if (count > 0 || pruned > 0)
				{
					_log.Debug($"[记忆账本] 压缩胶囊 {count} 个，清理过期 {pruned} 条。");
				}
			};
		}, onFailed: () => Ledger.PruneExpired(today.TotalDays));
	}

	private void SparkBond(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc) || Game1.currentLocation == null)
		{
			return;
		}
		NPC? npcObj = Game1.getCharacterFromName(npc);
		if (npcObj != null && npcObj.currentLocation == Game1.currentLocation)
		{
			Stardust.Spawn(npcObj, StardustKind.Bond);
		}
	}

	private static (string TraitKey, float Shift) ResolveTurningPoint(string kind, string? traitKey, float traitShift)
	{
		if (!string.IsNullOrWhiteSpace(traitKey))
		{
			return (traitKey.Trim(), Math.Clamp(traitShift, -0.15f, 0.15f));
		}
		string k = (kind ?? "").ToLowerInvariant();
		if (k is "confession" or "proposal" or "started_dating" or "engaged" or "romance" or "8_hearts" or "10_hearts")
		{
			return ("romantic_openness", 0.15f);
		}
		if (k is "dating_declined" or "marriage_declined" or "romantic_boundary_set")
		{
			return ("romantic_openness", -0.15f);
		}
		if (k is "first_fight" or "rejected")
		{
			return ("openness", -0.15f);
		}
		if (k is "child_birth")
		{
			return ("kindness", 0.15f);
		}
		if (k is "wish_fulfilled" or "wish")
		{
			return ("social_confidence", 0.15f);
		}
		float sign = traitShift < 0f ? -0.15f : 0.15f;
		return ("openness", sign);
	}

	private static string TruncateLedgerText(string? text, int maxChars)
	{
		string clean = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (clean.Length <= maxChars)
		{
			return clean;
		}
		return clean[..Math.Max(1, maxChars - 1)] + "…";
	}
}
