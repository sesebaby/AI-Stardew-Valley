using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Auction;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Social.Personality;
using AISV.Core.Text;
using AISV.Core.World.Ledger;
using AISV.Game.Npcs;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.World;

/// <summary>村民账本与拍卖行联动：心理上限（MaxWTP）测算、成交记账、寄售分成入账与赃物查封退赔。</summary>
public sealed partial class LedgerService
{
	/// <summary>计算指定村民对拍品的心理价位拆解（含月生活保留金与性格风险系数）。</summary>
	public AuctionWtpBreakdown? GetAuctionWtpBreakdown(
		string npcName,
		AuctionLot lot,
		int hearts = 0,
		bool storyMatch = false,
		bool isRivalPresent = false,
		NpcPersonalityState? personalityState = null)
	{
		if (string.IsNullOrWhiteSpace(npcName) || lot == null || Wallet(npcName) is not NpcWallet w)
		{
			return null;
		}
		Occupation occ = Job(npcName);
		return AuctionRules.ComputeWtpBreakdown(npcName, w, occ, lot, hearts, storyMatch, isRivalPresent, personalityState);
	}

	/// <summary>返回指定村民在遵守月生活保留金约束下对拍品的最高出价。</summary>
	public int GetAuctionMaxWtp(
		string npcName,
		AuctionLot lot,
		int hearts = 0,
		bool storyMatch = false,
		bool isRivalPresent = false,
		NpcPersonalityState? personalityState = null)
		=> GetAuctionWtpBreakdown(npcName, lot, hearts, storyMatch, isRivalPresent, personalityState)?.MaxWtp ?? 0;

	/// <summary>查询某位村民当前钱包内除月生活保留金外可用于竞拍的上限资金。</summary>
	public int GetAuctionSpendableCeiling(string npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName) || Wallet(npcName) is not NpcWallet w)
		{
			return 0;
		}
		int reserve = LedgerRules.MonthlyLivingReserve(Job(npcName));
		return Math.Max(0, w.Total - reserve);
	}

	/// <summary>记录 NPC 拍卖成交扣款并把拍品记入其随身/家当（仅主机生效，支持亲友拼单按比例扣款且绝不跌破月生活保留金）。</summary>
	public int RecordAuctionPurchase(
		string buyerNpc,
		string itemId,
		string itemName,
		int qty,
		int quality,
		int price,
		string? sellerNpc = null,
		IReadOnlyList<string>? poolMembers = null)
	{
		if (!Host || string.IsNullOrWhiteSpace(buyerNpc) || Wallet(buyerNpc) is not NpcWallet w)
		{
			return 0;
		}
		string cleanName = string.IsNullOrWhiteSpace(itemName) ? ItemName(itemId) : itemName;
		string note = string.IsNullOrWhiteSpace(sellerNpc)
			? Tr.Get("ledger.note.auctionBuy", "在拍卖会拍下{{item}}", ("item", cleanName))
			: Tr.Get("ledger.note.auctionBuyFrom", "在拍卖会从{{seller}}处拍下{{item}}", ("seller", Display(sellerNpc)), ("item", cleanName));

		int actualPrice = 0;
		if (poolMembers != null && poolMembers.Count > 1)
		{
			actualPrice = DeductSyndicatePurchase(buyerNpc, poolMembers, Math.Max(0, price), note);
		}
		else
		{
			int reserve = LedgerRules.MonthlyLivingReserve(Job(buyerNpc));
			int maxSpendable = Math.Max(0, w.Total - reserve);
			actualPrice = Math.Min(Math.Max(0, price), maxSpendable);
			if (actualPrice > 0)
			{
				Spend(w, actualPrice, EntryKinds.Auction, note);
			}
		}

		if (!string.IsNullOrWhiteSpace(itemId))
		{
			int safeQty = Math.Max(1, qty);
			int safeQuality = Math.Clamp(quality, 0, 4);
			if (!LedgerRules.Put(w.Carried, LedgerRules.MaxCarried, itemId, safeQty, safeQuality))
			{
				LedgerRules.Put(w.Home, LedgerRules.MaxHome, itemId, safeQty, safeQuality);
			}
		}
		if (actualPrice >= LedgerRules.BigSpend)
		{
			Event(
				buyerNpc,
				EntryKinds.Auction,
				actualPrice,
				Tr.Get("ledger.event.auctionBuy", "{{name}}在拍卖会豪掷 {{gold}}g 拍下「{{item}}」。", ("name", Display(buyerNpc)), ("gold", actualPrice), ("item", cleanName)));
		}
		Changed();
		return actualPrice;
	}

	private int DeductSyndicatePurchase(string leadNpc, IReadOnlyList<string> poolMembers, int price, string note)
	{
		if (price <= 0)
		{
			return 0;
		}
		List<(string NpcName, NpcWallet Wallet, int Spendable)> members = new();
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

		void TryAddMember(string? npcName)
		{
			if (string.IsNullOrWhiteSpace(npcName) || !seen.Add(npcName.Trim()) || Wallet(npcName.Trim()) is not NpcWallet mw)
			{
				return;
			}
			int reserve = LedgerRules.MonthlyLivingReserve(Job(npcName.Trim()));
			int spendable = Math.Max(0, mw.Total - reserve);
			if (spendable > 0)
			{
				members.Add((npcName.Trim(), mw, spendable));
			}
		}

		TryAddMember(leadNpc);
		foreach (string m in poolMembers)
		{
			TryAddMember(m);
		}

		if (members.Count == 0)
		{
			return 0;
		}

		long totalSpendable = 0;
		foreach (var m in members)
		{
			totalSpendable += m.Spendable;
		}
		int targetTotal = (int)Math.Min(price, totalSpendable);
		if (targetTotal <= 0)
		{
			return 0;
		}

		int[] shares = new int[members.Count];
		int assigned = 0;
		for (int i = 0; i < members.Count; i++)
		{
			int share = (int)Math.Min(members[i].Spendable, (long)targetTotal * members[i].Spendable / totalSpendable);
			shares[i] = share;
			assigned += share;
		}

		int remainder = targetTotal - assigned;
		while (remainder > 0)
		{
			bool progressed = false;
			for (int i = 0; i < members.Count && remainder > 0; i++)
			{
				int room = members[i].Spendable - shares[i];
				if (room > 0)
				{
					int add = Math.Min(remainder, 1);
					shares[i] += add;
					remainder -= add;
					progressed = true;
				}
			}
			if (!progressed)
			{
				break;
			}
		}

		int totalPaid = 0;
		for (int i = 0; i < members.Count; i++)
		{
			if (shares[i] > 0)
			{
				totalPaid += Spend(members[i].Wallet, shares[i], EntryKinds.Auction, note);
			}
		}
		return totalPaid;
	}

	/// <summary>记录 NPC 寄售拍品成交后的税后回款入账。</summary>
	public void RecordAuctionSaleProceeds(string sellerNpc, int payout, string itemName)
	{
		if (!Host || payout <= 0 || string.IsNullOrWhiteSpace(sellerNpc) || Wallet(sellerNpc) is not NpcWallet)
		{
			return;
		}
		string note = Tr.Get("ledger.note.auctionSell", "拍卖寄售「{{item}}」结款", ("item", itemName));
		Earn(sellerNpc, payout, EntryKinds.Auction, note);
		if (payout >= LedgerRules.BigSpend)
		{
			Event(
				sellerNpc,
				EntryKinds.Auction,
				payout,
				Tr.Get("ledger.event.auctionSell", "{{name}}的拍品「{{item}}」落槌进账 {{gold}}g。", ("name", Display(sellerNpc)), ("item", itemName), ("gold", payout)));
		}
		Changed();
	}

	/// <summary>拍卖现场查封赃物：物归原主家当并记账与全村事件。</summary>
	public void RecordAuctionBustReclaim(string victimNpc, string itemId, int qty, int quality, string itemName)
	{
		if (!Host || string.IsNullOrWhiteSpace(victimNpc) || Wallet(victimNpc) is not NpcWallet w)
		{
			return;
		}
		string cleanName = string.IsNullOrWhiteSpace(itemName) ? ItemName(itemId) : itemName;
		if (!string.IsNullOrWhiteSpace(itemId))
		{
			LedgerRules.Put(w.Home, LedgerRules.MaxHome, itemId, Math.Max(1, qty), Math.Clamp(quality, 0, 4));
		}
		LedgerRules.AddLog(w, new LedgerEntry
		{
			Day = Today,
			Time = Game1.timeOfDay,
			Kind = EntryKinds.Auction,
			Amount = 0,
			Note = Tr.Get("ledger.note.auctionReclaim", "在拍卖会认出并领回失物「{{item}}」", ("item", cleanName))
		});
		Event(
			victimNpc,
			EntryKinds.Auction,
			0,
			Tr.Get("ledger.event.auctionBust", "{{name}}在拍卖会当场指认出失窃的「{{item}}」并领回。", ("name", Display(victimNpc)), ("item", cleanName)));
		Changed();
	}

	/// <summary>从村民家当与职业偏好中挑选可上拍的传家宝/私货候选条目。</summary>
	public List<(string NpcName, string QualifiedItemId, string Title, int BaseValue, int Quality, string StoryHint)> PickAuctionHeirloomCandidates(
		int maxCount,
		int seed)
	{
		List<(string, string, string, int, int, string)> results = new();
		if (maxCount <= 0 || Book is not LedgerBook book)
		{
			return results;
		}

		Random rng = new Random(seed);
		List<NPC> candidates = Villagers()
			.Where(n => !n.IsInvisible && !NpcBusy.IsStandIn(n) && _npcs.IsEnabled(n) && !ChildSafety.IsChild(n.Name, n.Age) && !Job(n.Name).Child)
			.OrderBy(_ => rng.Next())
			.ToList();

		foreach (NPC npc in candidates)
		{
			if (results.Count >= maxCount)
			{
				break;
			}
			NpcWallet? w = book.Wallets.TryGetValue(npc.Name, out NpcWallet? existing) ? existing : Wallet(npc.Name);
			if (w == null)
			{
				continue;
			}
			LedgerItem? pick = w.Home
				.Concat(w.Carried)
				.Where(i => i != null && !string.IsNullOrWhiteSpace(i.Id) && ItemRegistry.GetData(i.Id) is { IsErrorItem: false })
				.OrderByDescending(i => ItemRegistry.GetData(i.Id)?.ObjectType == "Arch" ? 2 : 1)
				.ThenBy(_ => rng.Next())
				.FirstOrDefault();

			string qid = pick?.Id ?? Job(npc.Name).Items
				.Where(id => ItemRegistry.GetData(id) is { IsErrorItem: false })
				.OrderBy(_ => rng.Next())
				.FirstOrDefault() ?? "";
			if (string.IsNullOrWhiteSpace(qid))
			{
				continue;
			}
			ParsedItemData? data = ItemRegistry.GetData(qid);
			if (data == null || data.IsErrorItem)
			{
				continue;
			}
			Item? created = ItemRegistry.Create(qid, 1, pick?.Quality ?? 0, allowNull: true);
			int rawPrice = created?.salePrice() ?? 80;
			int baseVal = Math.Max(AuctionContracts.MinReservePrice, rawPrice * 2);
			string itemDisp = TextTools.CleanForGame(data.DisplayName);
			string ownerDisp = Display(npc.Name);
			string title = Tr.Get("auction.heirloom.title", "{{owner}}珍藏的{{item}}", ("owner", ownerDisp), ("item", itemDisp));
			string story = w.Total < LedgerRules.MonthlyLivingReserve(Job(npc.Name)) * 2
				? Tr.Get("auction.heirloom.storyTight", "{{owner}}最近手头有点紧，忍痛挂出压箱旧物周转。", ("owner", ownerDisp))
				: Tr.Get("auction.heirloom.storyKeep", "{{owner}}整理旧木箱时翻出的私藏，据说背后有一段往事。", ("owner", ownerDisp));

			results.Add((npc.Name, qid, title, baseVal, pick?.Quality ?? 0, story));
		}

		return results;
	}
}
