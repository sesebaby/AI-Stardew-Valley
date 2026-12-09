using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using StardewValley;

namespace AISV.Game.World;

/// <summary>村民账本与镇长市政联动：贫困补贴、医保资助与市政法案账本事件记录（EntryKinds.Civic）。</summary>
public sealed partial class LedgerService
{
	/// <summary>挑选全镇存款与现金总和最低的若干名非儿童村民用于发放低保/医保资助。</summary>
	public List<string> GetLowSavingsVillagers(int count = 4)
	{
		if (count <= 0 || Book is not LedgerBook book)
		{
			return new List<string>();
		}
		return book.Wallets.Values
			.Where(w => w != null && !string.IsNullOrWhiteSpace(w.Npc) && !Job(w.Npc).Child && _npcs.IsEnabled(w.Npc))
			.OrderBy(w => w.Total)
			.ThenBy(w => w.Npc, StringComparer.OrdinalIgnoreCase)
			.Take(count)
			.Select(w => w.Npc)
			.ToList();
	}

	/// <summary>由市政预算向受惠村民或低收入居民发放季节性补贴，并记入 EntryKinds.Civic 账本与全镇事件。</summary>
	public int RecordCivicPolicyStipend(
		IReadOnlyList<string>? preferredNpcs,
		int budgetGold,
		string policyTitle,
		int maxRecipients = 4)
	{
		if (!Host || Book is not LedgerBook)
		{
			return 0;
		}
		List<string> recipients = new List<string>(maxRecipients);
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		if (preferredNpcs != null)
		{
			for (int i = 0; i < preferredNpcs.Count && recipients.Count < maxRecipients; i++)
			{
				string? cand = preferredNpcs[i];
				if (string.IsNullOrWhiteSpace(cand))
				{
					continue;
				}
				string trimmed = cand.Trim();
				if (seen.Add(trimmed) && !Job(trimmed).Child && Wallet(trimmed) != null)
				{
					recipients.Add(trimmed);
				}
			}
		}

		if (recipients.Count < maxRecipients)
		{
			List<string> lowSavings = GetLowSavingsVillagers(maxRecipients * 2);
			for (int i = 0; i < lowSavings.Count && recipients.Count < maxRecipients; i++)
			{
				string low = lowSavings[i];
				if (seen.Add(low) && Wallet(low) != null)
				{
					recipients.Add(low);
				}
			}
		}

		if (recipients.Count == 0)
		{
			return 0;
		}

		// 控制单次发放入居民个人钱包的补贴幅度（300g..2500g），避免通胀冲破村民账本比例
		int rawPerNpc = budgetGold > 0 ? budgetGold / Math.Max(1, recipients.Count) / 10 : 500;
		int stipendPerNpc = Math.Clamp(rawPerNpc, 300, 2500);
		string cleanTitle = string.IsNullOrWhiteSpace(policyTitle)
			? Tr.Get("election.civic.stipend", "镇政民生资助")
			: policyTitle.Trim();

		int totalIssued = 0;
		for (int i = 0; i < recipients.Count; i++)
		{
			string npc = recipients[i];
			string note = Tr.Get("ledger.note.civicStipend", "收到「{{policy}}」市政补贴", ("policy", cleanTitle));
			Earn(npc, stipendPerNpc, EntryKinds.Civic, note);
			totalIssued += stipendPerNpc;
			if (i == 0)
			{
				Event(
					npc,
					EntryKinds.Civic,
					stipendPerNpc,
					Tr.Get("ledger.event.civicStipend", "镇市政向{{name}}等 {{count}} 位居民发放「{{policy}}」资助（每人 {{gold}}g）。",
						("name", Display(npc)),
						("count", recipients.Count),
						("policy", cleanTitle),
						("gold", stipendPerNpc)));
			}
		}

		Changed();
		return totalIssued;
	}

	/// <summary>为市政法案或市政冲突抗议记录一条全镇账本事件（不直接改变现金）。</summary>
	public void RecordCivicPolicyEvent(string npcName, string summary, int amount = 0)
	{
		if (!Host || string.IsNullOrWhiteSpace(summary) || Book is not LedgerBook)
		{
			return;
		}
		string actor = string.IsNullOrWhiteSpace(npcName) ? "Lewis" : npcName.Trim();
		if (Wallet(actor) is NpcWallet w)
		{
			LedgerRules.AddLog(w, new LedgerEntry
			{
				Day = Today,
				Time = Game1.timeOfDay,
				Kind = EntryKinds.Civic,
				Amount = amount,
				Note = summary.Trim()
			});
		}
		Event(actor, EntryKinds.Civic, Math.Max(0, amount), summary.Trim());
		Changed();
	}
}
