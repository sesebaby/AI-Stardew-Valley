using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Approach;
using AISV.Core.Companions;
using AISV.Core.Ai;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Core.World.Commissions;
using AISV.Core.World.Errands;
using AISV.Core.World.Ledger;
using AISV.Game.Approach;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Shops;
using StardewValley.Menus;

namespace AISV.Game.World;

/// <summary>借钱和欠债：能借多少、借给你、还钱、逾期催收、上门收账。</summary>
public sealed partial class LedgerService
{
	public int LoanLimit(string npc) => Wallet(npc) is NpcWallet w ? LedgerRules.LoanLimit(_relationships.EffectiveHearts(npc), w.Gold) : 0;

	/// <summary>借不了的原因；能借时为 null。</summary>
	public string? LoanProblem(string npc, int amount)
	{
		if (!Usable)
		{
			return Context.IsMainPlayer || !Enabled ? Tr.Get("ledger.loan.off", "村民账本没开") : Tr.Get("ledger.loan.host", "联机时只有房主能借钱");
		}
		if (_asking)
		{
			return Tr.Get("ledger.loan.asking", "还在等回话");
		}
		if (OpenDebt(npc) != null)
		{
			return Tr.Get("ledger.loan.open", "还有一笔没还清");
		}
		if (NoCredit?.Invoke() == true)
		{
			return Tr.Get("ledger.loan.noCredit", "你欠钱不还的事传开了，这阵子没人肯借");
		}
		if (ChildSafety.IsChild(npc, Game1.getCharacterFromName(npc)?.Age))
		{
			return Tr.Get("ledger.loan.child", "不能向孩子借钱");
		}
		if (_relationships.EffectiveHearts(npc) < LedgerRules.LoanMinHearts)
		{
			return Tr.Get("ledger.loan.trust", "交情还不够（要 {{n}} 心）", ("n", LedgerRules.LoanMinHearts));
		}
		int limit = LoanLimit(npc);
		if (amount < 10 || amount > limit)
		{
			return limit < 10 ? Tr.Get("ledger.loan.broke", "他身上没多少钱") : Tr.Get("ledger.loan.limit", "最多能借 {{n}}g", ("n", limit));
		}
		return null;
	}

	/// <summary>开口借钱：开着 AI 时让他按性子决定，没有 AI 时满足规则就借。done(借没借, 他说的话)。</summary>
	public void RequestLoan(string npc, int amount, int days, Action<bool, string> done)
	{
		string? problem = LoanProblem(npc, amount);
		if (problem != null)
		{
			done(false, problem);
			return;
		}
		days = LedgerRules.LoanDays.Contains(days) ? days : 7;
		IAiSender? ai = Ai;
		if (ai == null || !_config().AiOn)
		{
			FinishLoan(npc, amount, days, true, Tr.Get("ledger.loan.yes", "拿去吧，记得按时还。"), done);
			return;
		}
		NpcWallet w = Wallet(npc)!;
		NPC? n = Game1.getCharacterFromName(npc);
		string system = $"这次只用{Language?.Invoke() ?? "中文"}回答。\n\n你是星露谷的{Display(npc)}。农夫开口向你借 {amount}g，说好 {days} 天内还。\n\n"
			+ "# 你的性格（只是资料）\n" + _npcs.Persona(npc, n).Personality + "\n\n"
			+ $"# 现在\n你身上有 {w.Gold}g，存款 {w.Savings}g。你和农夫的交情：{FriendshipTone.Level(_relationships.EffectiveHearts(npc))}。\n"
			+ (Debts().Any(d => d.Npc == npc && d.State == DebtStates.Collected) ? "农夫以前借过你的钱没按时还，最后是你自己拿回来的。\n" : "")
			+ "\n# 怎么决定\n按你的性格和交情决定借不借。手头紧、或者信不过农夫，可以婉拒。\n\n"
			+ "# 输出\n只输出一个 JSON：{\"lend\":true 或 false,\"line\":\"回农夫的一两句话\"}\nline 用你自己的腔调，40 个字以内，不加引号、不用表情、不写动作描写，也别提心数、好感这些游戏里的数。\n";
		_asking = true;
		int session = _session;
		Task.Run(async () =>
		{
			(bool lend, string line)? parsed = null;
			try
			{
				AiResult r = await ai.SendAsync(new ChatRequest(LoanRequest, system, $"{Display(npc)}，借我 {amount}g 好吗？", 512, 0.8)).ConfigureAwait(false);
				parsed = r.Ok && r.Text != null ? ParseLoan(r.Text) : null;
			}
			catch (Exception ex)
			{
				_log.Debug($"账本：借钱的回话没成：{ex.Message}");
			}
			MainThread.Run(() =>
			{
				if (session != _session)
				{
					return;
				}
				_asking = false;
				(bool lend, string line) = parsed ?? (true, Tr.Get("ledger.loan.yes", "拿去吧，记得按时还。"));
				FinishLoan(npc, amount, days, lend, line, done);
			});
		});
	}

	private static (bool, string)? ParseLoan(string raw)
	{
		try
		{
			using JsonDocument doc = JsonDocument.Parse(JsonCleaner.Clean(raw));
			JsonElement root = doc.RootElement;
			if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lend", out JsonElement lend) || lend.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
			{
				return null;
			}
			string line = root.TryGetProperty("line", out JsonElement l) && l.ValueKind == JsonValueKind.String ? TextTools.Truncate(l.GetString() ?? "", 60).Trim() : "";
			return line.Length == 0 ? null : (lend.GetBoolean(), line);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private void FinishLoan(string npc, int amount, int days, bool lend, string line, Action<bool, string> done)
	{
		if (!lend || LoanProblem(npc, amount) != null)
		{
			done(false, line);
			return;
		}
		if (Remote)
		{
			_asking = true;
			Net!.Ask<LoanAsk, LoanAnswer>(LoanOp, new LoanAsk(npc, amount, days), a =>
			{
				_asking = false;
				if (a?.Ok == true)
				{
					Game1.player.Money += amount;
					_log.Info($"账本：{npc} 借给你 {amount}g（房主记下了）。");
					done(true, line);
				}
				else
				{
					done(false, a == null ? Tr.Get("ledger.loan.noHost", "房主那边没有回话，这次没借成。") : Tr.Get("ledger.loan.broke", "他身上没多少钱"));
				}
			});
			return;
		}
		if (Lend(npc, amount, days, 0))
		{
			Game1.player.Money += amount;
			done(true, line);
			return;
		}
		done(false, line);
	}

	/// <summary>房主记下一笔借款（钱由借钱的人自己那边加）。</summary>
	private bool Lend(string npc, int amount, int days, long farmer)
	{
		if (Wallet(npc) is not NpcWallet w || Book is not LedgerBook book || w.Gold < amount || book.Debts.Any(d => d.State == DebtStates.Open && d.Farmer == farmer && string.Equals(d.Npc, npc, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		string who = farmer == 0 ? "" : Game1.GetPlayer(farmer)?.Name ?? "";
		w.Gold -= amount;
		Debt d = new Debt { Id = "d" + book.NextDebt++, Npc = npc, Farmer = farmer, Amount = amount, Day = Today, DueDay = Today + days, Style = LedgerRules.StyleOf(npc, Field(npc, "AIStardewValley/DebtStyle")) };
		book.Debts.Add(d);
		Log(w, EntryKinds.Loan, -amount, Tr.Get("ledger.note.loan", "借给农夫，{{days}} 天内还", ("days", days)));
		Event(npc, EntryKinds.Loan, amount, farmer == 0
			? Tr.Get("ledger.event.loan", "农夫向{{name}}借了 {{gold}}g。", ("name", Display(npc)), ("gold", amount))
			: Tr.Get("ledger.event.loanBy", "{{who}}向{{name}}借了 {{gold}}g。", ("who", who), ("name", Display(npc)), ("gold", amount)));
		Changed();
		_log.Info($"账本：{npc} 借给{(who.Length > 0 ? who : "农夫")} {amount}g，{days} 天内还（{d.Style}）。");
		return true;
	}

	/// <summary>还钱（可以只还一部分）。</summary>
	public string? Repay(string npc, int amount)
	{
		if (OpenDebt(npc) is not Debt d || Wallet(npc) is not NpcWallet w)
		{
			return Tr.Get("ledger.repay.none", "没有要还的");
		}
		amount = Math.Min(amount, d.Owed);
		if (amount <= 0 || Game1.player.Money < amount)
		{
			return Tr.Get("ledger.repay.money", "钱不够");
		}
		Game1.player.Money -= amount;
		if (Remote)
		{
			string id = d.Id;
			Net!.Ask<RepayAsk, RepayAnswer>(RepayOp, new RepayAsk(id, amount), a =>
			{
				if (a == null)
				{
					// 房主没收到：钱退回来，下次再还。
					Game1.player.Money += amount;
					Game1.addHUDMessage(new HUDMessage(Tr.Get("ledger.repay.noHost", "房主那边没有回话，钱退回来了，等会儿再还。"), HUDMessage.error_type));
				}
				else if (a.Paid)
				{
					Text?.Invoke(npc, Tr.Get("ledger.text.paid", "钱收到了，谢谢你说话算话。"));
				}
			});
			return null;
		}
		Received(d, w, amount);
		if (d.Owed == 0)
		{
			Text?.Invoke(npc, Tr.Get("ledger.text.paid", "钱收到了，谢谢你说话算话。"));
		}
		return null;
	}

	/// <summary>房主记下还的钱。</summary>
	private void Received(Debt d, NpcWallet w, int amount)
	{
		w.Gold += amount;
		d.Repaid += amount;
		Log(w, EntryKinds.Repay, amount, Tr.Get("ledger.note.repay", "农夫还了 {{n}}g", ("n", amount)));
		if (d.Owed == 0)
		{
			d.State = DebtStates.Paid;
			d.ClosedDay = Today;
		}
		Changed();
	}

	private void Overdue(Debt d)
	{
		if (!d.Reported && Today > d.DueDay)
		{
			d.Reported = true;
			if (d.Farmer == 0)
			{
				OverdueNoticed?.Invoke(d.Npc);
			}
			else
			{
				ToDebtor(d, new DebtEffect(d.Id, d.Npc, d.Amount, d.Owed, d.Tab) { Misdeed = true });
			}
		}
		DebtAction action = LedgerRules.Overdue(d, Today);
		if (action != DebtAction.None)
		{
			_log.Info($"账本：农夫欠 {d.Npc} 的 {d.Owed}g 过期了（{d.Style}）：{action}。");
		}
		NPC? npc = Game1.getCharacterFromName(d.Npc);
		switch (action)
		{
			case DebtAction.Warn:
				d.WarnedDay = Today;
				NotifyDebtor(d, Tr.Get("ledger.debt.warnSubject", "借的钱"), d.Tab
					? Tr.Get("ledger.debt.tabWarn", "在我这儿赊的 {{gold}}g 到期了。三天之内还不上，我就自己去拿。", ("gold", d.Owed))
					: Tr.Get("ledger.debt.warn", "借你的 {{gold}}g 已经到期了。三天之内还不上，我就自己去拿。", ("gold", d.Owed)),
					$"已经到期，你这次是最后通牒：三天之内还不上，你就自己上门去拿（先拿钱，不够拿他背包里的东西抵）。");
				break;
			case DebtAction.Collect:
				if (d.Farmer == 0 && Approaches != null)
				{
					_collecting.Add(d);
				}
				else if (d.Farmer == 0)
				{
					Collect(d);
				}
				else
				{
					d.WarnedDay = Today;
					ToDebtor(d, new DebtEffect(d.Id, d.Npc, d.Amount, d.Owed, d.Tab) { Collect = true });
				}
				break;
			case DebtAction.Remind:
				int penalty = LedgerRules.RemindPenalty(d);
				d.Reminders++;
				d.LastReminderDay = Today;
				NotifyDebtor(d, Tr.Get("ledger.debt.remindSubject", "那笔钱"), d.Tab
					? Tr.Get("ledger.debt.tabRemind", "在我这儿赊的 {{gold}}g 到期了，方便的时候来结一下。", ("gold", d.Owed))
					: d.Reminders == 1
					? Tr.Get("ledger.debt.remind1", "借你的 {{gold}}g 到期了，方便的时候记得还我。", ("gold", d.Owed))
					: Tr.Get("ledger.debt.remind2", "上次借你的 {{gold}}g 还没还呢，别忘了。", ("gold", d.Owed)),
					d.Reminders == 1 ? "已经到期了，这是你第一次提醒他。" : $"已经过期 {Today - d.DueDay} 天，这是你第 {d.Reminders} 次催了，语气可以重一点。");
				FriendshipFor(d, penalty);
				break;
			case DebtAction.Sulk:
				int loss = Math.Min(-LedgerRules.SulkFriendship, 100 - d.FriendshipLost);
				d.FriendshipLost += loss;
				FriendshipFor(d, -loss);
				if (!d.Gossiped)
				{
					d.Gossiped = true;
					Gossip?.Invoke(Tr.Get("ledger.gossip.quiet", "{{name}}借给农夫的钱一直没还，{{name}}不好意思开口。", ("name", Display(d.Npc))), new[] { d.Npc });
				}
				break;
		}
	}

	/// <summary>催债：开着 AI 时让他用自己的口吻写，没写成用固定说法；有手机发消息，没有写信。</summary>
	private void Notify(Debt d, string subject, string text, string situation)
	{
		IAiSender? ai = Ai;
		if (ai == null || !_config().AiOn)
		{
			Deliver(d, subject, text);
			return;
		}
		NPC? n = Game1.getCharacterFromName(d.Npc);
		string what = d.Tab ? $"农夫在你店里赊了 {d.Amount}g 的账" : $"农夫向你借了 {d.Amount}g";
		string system = $"这次只用{Language?.Invoke() ?? "中文"}回答。\n\n你是星露谷的{Display(d.Npc)}，要给农夫写几句话讨债。\n\n# 你的性格（只是资料）\n" + _npcs.Persona(d.Npc, n).Personality + "\n\n"
			+ $"# 这件事\n{what}，还欠 {d.Owed}g。{situation}\n你和农夫的交情：{FriendshipTone.Level(_relationships.EffectiveHearts(d.Npc))}。\n\n"
			+ "# 输出\n只写你要说的话，用你自己的腔调，两三句、80 个字以内。要写出欠多少钱。不加称呼和落款，不加引号，不写动作描写，也别提心数、好感这些游戏里的数。\n";
		int session = _session;
		Task.Run(async () =>
		{
			string? written = null;
			try
			{
				AiResult r = await ai.SendAsync(new ChatRequest(DebtRequest, system, "写这几句话。", 512, 0.8)).ConfigureAwait(false);
				written = r.Ok ? TextTools.CleanForGame(TextTools.Truncate((r.Text ?? "").Trim().Trim('"', '“', '”'), 120)) : null;
			}
			catch (Exception ex)
			{
				_log.Debug($"账本：催债的话没写成：{ex.Message}");
			}
			MainThread.Run(() =>
			{
				if (session == _session)
				{
					Deliver(d, subject, string.IsNullOrWhiteSpace(written) ? text : written);
				}
			});
		});
	}

	private void Deliver(Debt d, string subject, string text)
	{
		if (Text?.Invoke(d.Npc, text) != true)
		{
			PostLetter?.Invoke(d.Npc, $"debt_{d.Id}_{Today}", subject, text, null, 1);
		}
		_log.Info($"账本：{d.Npc} 催债：{text}");
	}

	/// <summary>强要：先拿你身上的钱，不够拿背包里值钱的东西抵（按售价）。</summary>
	/// <summary>每 10 分钟：要收债的人和你在同一张地图（或你在他那张地图上的屋里），就走过来当面要；到晚上 8 点还没碰上就直接扣。</summary>
	private void SeekDebtor()
	{
		if (_collecting.Count == 0 || Approaches is not ApproachCoordinator ap || Game1.player?.currentLocation is not GameLocation here)
		{
			return;
		}
		foreach (Debt d in _collecting.ToList())
		{
			if (d.Owed <= 0)
			{
				_collecting.Remove(d);
				continue;
			}
			if (Game1.timeOfDay >= CompanyRules.CollectGiveUpTime)
			{
				_collecting.Remove(d);
				Collect(d);
				continue;
			}
			NPC? npc = Game1.getCharacterFromName(d.Npc);
			if (npc?.currentLocation == null || ap.IsNpcInvolved(d.Npc) || !Context.IsPlayerFree)
			{
				continue;
			}
			bool near = npc.currentLocation == here ? Vector2.Distance(npc.Tile, Game1.player.Tile) <= 30 : _config().SeekIndoors && Seeker.CanReach(npc, here);
			if (!near)
			{
				continue;
			}
			Debt debt = d;
			string id = $"ledger:collect:{d.Id}:{Today}";
			string focus = $"你来找农夫收债：他欠你 {d.Owed}g，三天前你已经下了最后通牒，今天你亲自来拿（先拿钱，不够就拿他背包里的东西抵）。照你自己的性格说，把要拿走欠款这件事说清楚。";
			EnqueueResult r = ap.Enqueue(new ApproachIntent(ApproachSource, id, d.Npc, id, npc.currentLocation.NameOrUniqueName, Game1.timeOfDay)
			{
				DistanceTiles = npc.currentLocation == here ? Vector2.Distance(npc.Tile, Game1.player.Tile) : 10,
				Priority = 50,
				TtlTicks = 3600,
				MayEnter = _config().SeekIndoors,
				UrgentApproach = true,
				ShowAttentionMarker = true,
				StartWhilePreparing = true,
				PreparationTimeoutTicks = 600,
				PrepareDialogue = Opening?.Invoke(npc, focus),
				FallbackDialogue = Tr.Get("ledger.debt.collectLine", "说好的三天到了。欠我的 {{gold}}g，今天得给我。", ("gold", d.Owed)),
				OnFinished = outcome =>
				{
					if (outcome == ApproachOutcome.Spoken && _collecting.Remove(debt))
					{
						Collect(debt);
					}
				}
			});
			_log.Debug($"账本：{d.Npc} 来找你收债（{r}）。");
		}
	}

	private void Collect(Debt d)
	{
		if (Wallet(d.Npc) is not NpcWallet w)
		{
			return;
		}
		Taken t = Take(d.Npc, d.Owed);
		Collected(d, w, t);
	}

	/// <summary>从这边的农夫身上拿：先拿钱，不够拿背包里便宜的东西（免得为一点欠款拿走贵重的）。</summary>
	private Taken Take(string npcName, int owed)
	{
		int cash = Math.Min(Game1.player.Money, owed);
		Game1.player.Money -= cash;
		int covered = cash;
		List<TakenItem> items = new List<TakenItem>();
		List<int> slots = Enumerable.Range(0, Game1.player.Items.Count)
			.Where(i => Game1.player.Items[i] is StardewValley.Object o && !o.questItem.Value && o.sellToStorePrice() > 0)
			.OrderBy(i => ((StardewValley.Object)Game1.player.Items[i]).sellToStorePrice())
			.ToList();
		foreach (int i in slots)
		{
			if (covered >= owed || Game1.player.Items[i] is not StardewValley.Object o)
			{
				break;
			}
			int unit = o.sellToStorePrice();
			int n = Math.Min(o.Stack, (owed - covered + unit - 1) / unit);
			covered += unit * n;
			items.Add(new TakenItem(o.QualifiedItemId, n, o.Quality, TextTools.CleanForGame(o.DisplayName)));
			o.Stack -= n;
			if (o.Stack <= 0)
			{
				Game1.player.Items[i] = null;
			}
		}
		string what = (cash > 0 ? $"{cash}g" : "") + (items.Count > 0 ? (cash > 0 ? "、" : "") + string.Join("、", items.Select(t => $"{t.Name} ×{t.Count}")) : "");
		Game1.addHUDMessage(new HUDMessage(covered == 0
			? Tr.Get("ledger.debt.empty", "{{name}}来收债，你身上什么也没有，他说过几天再来。", ("name", Display(npcName)))
			: Tr.Get("ledger.debt.collected", "{{name}}拿走了{{what}}抵债。", ("name", Display(npcName)), ("what", what)), HUDMessage.error_type));
		return new Taken(cash, covered, items);
	}

	/// <summary>房主记下收回来的（钱进钱包，东西放回他家）。</summary>
	private void Collected(Debt d, NpcWallet w, Taken t)
	{
		int owed = d.Owed;
		d.WarnedDay = Today;
		if (t.Covered == 0)
		{
			_log.Info($"账本：{d.Npc} 来收债，什么也没拿到，过几天再来。");
			Changed();
			return;
		}
		foreach (TakenItem i in t.Items)
		{
			LedgerRules.Put(w.Home, LedgerRules.MaxHome, i.Id, i.Count, i.Quality);
		}
		w.Gold += t.Cash;
		d.Repaid = Math.Min(d.Amount, d.Repaid + t.Covered);
		Log(w, EntryKinds.Repay, t.Cash, Tr.Get("ledger.note.collect", "自己去农夫那儿拿回欠款"));
		if (d.Owed == 0)
		{
			d.State = DebtStates.Collected;
			d.ClosedDay = Today;
		}
		Event(d.Npc, EntryKinds.Repay, t.Covered, Tr.Get("ledger.event.collect", "{{name}}从农夫那儿拿回了欠款。", ("name", Display(d.Npc))));
		Changed();
		_log.Info($"账本：{d.Npc} 自己收债，抵了 {Math.Min(t.Covered, owed)}g（{t.Cash}g 和 {t.Items.Count} 样东西）。");
	}
}
