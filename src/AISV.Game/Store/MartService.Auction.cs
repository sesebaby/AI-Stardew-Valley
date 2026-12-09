using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Auction;
using AISV.Core.Compat;
using AISV.Core.Dialogue;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Auction;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>农夫小超市与周末拍卖沙龙联动：滞销货架品/盲盒转拍、流拍回流货架、查封扣减口碑。</summary>
public sealed partial class MartService
{
	public const string AuctionCarryoverOrigin = "auction_unsold";

	internal static bool IsMartUnpulledLot(AuctionLot? lot)
		=> lot?.Tags != null && lot.Tags.Any(t => string.Equals(t, AuctionService.TagMartUnpulled, StringComparison.OrdinalIgnoreCase));

	internal static bool IsMartPulledLot(AuctionLot? lot)
		=> lot?.Tags != null && lot.Tags.Any(t => string.Equals(t, AuctionService.TagMartPulled, StringComparison.OrdinalIgnoreCase));

	internal static void MarkMartLotReturned(AuctionLot? lot)
	{
		if (lot?.Tags == null)
		{
			return;
		}
		lot.Tags.RemoveAll(t => string.Equals(t, AuctionService.TagMartPulled, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(t, AuctionService.TagMartUnpulled, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>从农夫小超市货架与库房中挑选可送拍的滞销/高价值商品（可选从货架取下）。</summary>
	public List<AuctionLot> CollectAuctionSurplusLots(int maxLots = 2, int minAgeDays = 3, bool removeFromShelf = false)
	{
		List<AuctionLot> result = new List<AuctionLot>();
		if (maxLots <= 0 || !Context.IsWorldReady || !_config().FarmerMart || !HasShop)
		{
			return result;
		}

		List<(GameLocation? Shop, Inventory Inv, int Slot, SObject Item, int AgeDays, int Score)> candidates = new();
		foreach ((GameLocation shop, Furniture shelf) in AllShelves())
		{
			Inventory slots = MartShelves.Slots(shelf);
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is not SObject o || o.Stack <= 0 || MartShelves.IsLocked(o))
				{
					continue;
				}
				int stocked = o.modData.TryGetValue(MartShelves.StockedKey, out string? rawDay) && int.TryParse(rawDay, out int d) ? d : Today;
				int age = Math.Max(0, Today - stocked);
				if (age < minAgeDays && !BlindBoxContent.IsBox(o))
				{
					continue;
				}
				int val = BasePrice(o);
				int score = age * 25 + val + (BlindBoxContent.IsBox(o) ? 120 : 0);
				candidates.Add((shop, slots, i, o, age, score));
			}
		}

		Inventory stockroom = MartShelves.Stockroom();
		for (int i = 0; i < stockroom.Count; i++)
		{
			if (stockroom[i] is not SObject o || o.Stack <= 0 || MartShelves.IsLocked(o))
			{
				continue;
			}
			int stocked = o.modData.TryGetValue(MartShelves.StockedKey, out string? rawDay) && int.TryParse(rawDay, out int d) ? d : Today;
			int age = Math.Max(0, Today - stocked);
			if (age < minAgeDays && !BlindBoxContent.IsBox(o))
			{
				continue;
			}
			int val = BasePrice(o);
			candidates.Add((null, stockroom, i, o, age, age * 15 + val));
		}

		bool refreshedShop = false;
		foreach ((GameLocation? shop, Inventory inv, int slot, SObject item, int age, int _) in candidates.OrderByDescending(c => c.Score))
		{
			if (result.Count >= maxLots)
			{
				break;
			}
			bool isBox = BlindBoxContent.IsBox(item);
			bool isStolen = AuctionService.TryParseStolen(item.modData, out string victim, out int stolenDay);
			int unitBase = Math.Max(AuctionContracts.MinReservePrice, BasePrice(item));
			int reserve = AuctionRules.ComputeReservePrice(unitBase);
			string hOwner = item.modData.TryGetValue(AuctionContracts.HeirloomOwnerKey, out string? rawHOwner) ? rawHOwner : "";
			string hTitle = item.modData.TryGetValue(AuctionContracts.HeirloomTitleKey, out string? rawHTitle) ? rawHTitle : "";
			string hStory = item.modData.TryGetValue(AuctionContracts.HeirloomStoryKey, out string? rawHStory) ? rawHStory : "";
			string hLotId = item.modData.TryGetValue(AuctionContracts.HeirloomLotIdKey, out string? rawHLotId) ? rawHLotId : "";
			string ownerId = !string.IsNullOrWhiteSpace(hOwner)
				? hOwner
				: (Game1.MasterPlayer?.Name ?? "Farmer");

			string cleanTitle = TextTools.CleanForGame(item.DisplayName);
			AuctionLot lot = new AuctionLot
			{
				LotId = $"mart_{Today}_{result.Count + 1}_{Guid.NewGuid().ToString("N")[..5]}",
				QualifiedItemId = item.QualifiedItemId,
				Title = isBox
					? Tr.Get("auction.mart.boxTitle", "小超市特供盲盒：{{name}}", ("name", cleanTitle))
					: cleanTitle,
				StoryHint = isBox
					? Tr.Get("auction.mart.boxHint", "农夫小超市寄出的封缄礼盒，内藏未知私货。")
					: Tr.Get("auction.mart.surplusHint", "在农夫小超市货架待了 {{days}} 天的压箱好货。", ("days", Math.Max(1, age))),
				OwnerId = ownerId,
				Source = isBox ? LotSource.UnknownMysteryBox : isStolen ? LotSource.StolenContraband : LotSource.FarmerMartSurplus,
				BaseValue = unitBase,
				ReservePrice = reserve,
				MinIncrement = AuctionRules.ComputeMinIncrement(reserve),
				IsUnknownBox = isBox,
				IsStolen = isStolen,
				StolenVictim = victim,
				Stack = 1,
				Quality = item.Quality,
				ConsignorFarmerId = Game1.MasterPlayer?.UniqueMultiplayerID ?? 0,
				MysteryClue1 = isBox ? Tr.Get("auction.clue.boxWeight", "重量：拿在手里沉甸甸的") : "",
				MysteryClue2 = isBox ? Tr.Get("auction.clue.boxRibbon", "细节：丝带系法像小超市手艺") : ""
			};
			AuctionService.AttachItemMetadataTags(lot, hOwner, hTitle, hStory, hLotId, isStolen ? stolenDay : 0);
			lot.Tags.Add(removeFromShelf ? AuctionService.TagMartPulled : AuctionService.TagMartUnpulled);
			lot.AppraisalValue = AuctionRules.ComputeAppraisalValue(lot);

			if (removeFromShelf && Context.IsMainPlayer)
			{
				if (item.Stack <= 1)
				{
					inv[slot] = null;
				}
				else
				{
					item.Stack -= 1;
				}
				if (shop != null)
				{
					MartShelves.RefreshDisplay(shop);
					refreshedShop = true;
				}
			}

			result.Add(lot);
		}

		if (refreshedShop || (removeFromShelf && result.Count > 0))
		{
			Dirty();
		}
		return result;
	}

	/// <summary>在拍卖正式开拍锁单前，从农夫小超市货架或库房实际取下指定拍品（防止货架与拍卖双份售卖）。</summary>
	public bool TryTakeAuctionLotFromMart(AuctionLot lot)
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady || lot == null || string.IsNullOrWhiteSpace(lot.QualifiedItemId) || !HasShop)
		{
			return false;
		}
		if (IsMartPulledLot(lot))
		{
			return true;
		}

		bool wantHeirloom = AuctionService.TryExtractHeirloomMetadata(lot, out string wantHOwner, out _, out _, out _);
		(GameLocation? Shop, Inventory Inv, int Slot, SObject Item, int StockedDay)? best = null;

		void Consider(GameLocation? shop, Inventory inv)
		{
			for (int i = 0; i < inv.Count; i++)
			{
				if (inv[i] is not SObject o || o.Stack <= 0 || MartShelves.IsLocked(o))
				{
					continue;
				}
				if (!string.Equals(o.QualifiedItemId, lot.QualifiedItemId, StringComparison.OrdinalIgnoreCase)
					|| o.Quality != lot.Quality)
				{
					continue;
				}
				bool oStolen = AuctionService.TryParseStolen(o.modData, out string oVictim, out _);
				if (oStolen != lot.IsStolen || (lot.IsStolen && !string.Equals(oVictim, lot.StolenVictim, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				if (wantHeirloom)
				{
					string oHOwner = o.modData.TryGetValue(AuctionContracts.HeirloomOwnerKey, out string? rawOwner) ? rawOwner : "";
					if (!string.Equals(oHOwner, wantHOwner, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
				}
				int stocked = o.modData.TryGetValue(MartShelves.StockedKey, out string? rawDay) && int.TryParse(rawDay, out int d) ? d : Today;
				if (best == null || stocked < best.Value.StockedDay)
				{
					best = (shop, inv, i, o, stocked);
				}
			}
		}

		foreach ((GameLocation shop, Furniture shelf) in AllShelves())
		{
			Consider(shop, MartShelves.Slots(shelf));
		}
		Consider(null, MartShelves.Stockroom());

		if (best == null)
		{
			return false;
		}

		var chosen = best.Value;
		if (chosen.Item.Stack <= 1)
		{
			chosen.Inv[chosen.Slot] = null;
		}
		else
		{
			chosen.Item.Stack -= 1;
		}
		if (chosen.Shop != null)
		{
			MartShelves.RefreshDisplay(chosen.Shop);
		}
		lot.Tags ??= new List<string>();
		lot.Tags.RemoveAll(t => string.Equals(t, AuctionService.TagMartUnpulled, StringComparison.OrdinalIgnoreCase));
		if (!IsMartPulledLot(lot))
		{
			lot.Tags.Add(AuctionService.TagMartPulled);
		}
		Dirty();
		return true;
	}

	/// <summary>生成一件来自沙漠商人/小超市盲盒渠道的神秘盲盒拍品（带 2 条客观线索）。</summary>
	public AuctionLot CreateMysteryBoxAuctionLot(int seed)
	{
		Random rng = new Random(seed);
		bool lucky = Boxes != null && Boxes.Remaining(BoxKinds.Lucky) > 0;
		string kind = lucky ? BoxKinds.Lucky : (rng.Next(2) == 0 ? BoxKinds.Lucky : BoxKinds.Fair);
		string qid = BlindBoxContent.Qualified(kind);
		int price = Boxes != null && Boxes.Price(kind) > 0 ? Boxes.Price(kind) : (kind == BoxKinds.Lucky ? 480 : 220);
		int reserve = AuctionRules.ComputeReservePrice(price);
		string[] clues1 =
		{
			Tr.Get("auction.clue.heavy", "重量：沉甸甸地压手，晃动时有金属轻响"),
			Tr.Get("auction.clue.light", "重量：轻巧但边角工整，像包着纸卷或布料"),
			Tr.Get("auction.clue.cold", "触感：隔着绒布能摸出微凉的矿物棱角")
		};
		string[] clues2 =
		{
			Tr.Get("auction.clue.scentSalt", "气味：隐约带着海风咸味与旧铜锈气"),
			Tr.Get("auction.clue.scentOak", "气味：有股淡淡的陈年橡木与松脂香"),
			Tr.Get("auction.clue.scentHerb", "气味：混着干草药与暖炉灰烬的味道")
		};
		AuctionLot lot = new AuctionLot
		{
			LotId = $"mystery_{Today}_{Math.Abs(seed % 10000)}",
			QualifiedItemId = qid,
			Title = Tr.Get("auction.mystery.title", "封缄神秘拍品匣"),
			StoryHint = Tr.Get("auction.mystery.hint", "落槌当场拆封，开出惊喜或冷场全凭手气。"),
			OwnerId = "Traveler",
			Source = LotSource.UnknownMysteryBox,
			BaseValue = price,
			ReservePrice = reserve,
			MinIncrement = AuctionRules.ComputeMinIncrement(reserve),
			IsUnknownBox = true,
			Stack = 1,
			MysteryClue1 = clues1[rng.Next(clues1.Length)],
			MysteryClue2 = clues2[rng.Next(clues2.Length)]
		};
		lot.AppraisalValue = AuctionRules.ComputeAppraisalValue(lot);
		return lot;
	}

	/// <summary>流拍拍品第 4 出口：回流至农夫小超市货架或库房（贴流拍标签，仅房主可写）。</summary>
	public bool ReturnUnsoldLotToMart(AuctionLot lot)
	{
		if (!Context.IsMainPlayer || lot == null || string.IsNullOrWhiteSpace(lot.QualifiedItemId) || !HasShop)
		{
			return false;
		}
		Item? created = ItemRegistry.Create(lot.QualifiedItemId, Math.Max(1, lot.Stack), Math.Clamp(lot.Quality, 0, 4), allowNull: true);
		if (created is not SObject obj || !MartShelves.Sellable(obj))
		{
			return false;
		}
		obj.Stack = Math.Max(1, lot.Stack);
		obj.Quality = Math.Clamp(lot.Quality, 0, 4);
		AuctionService.ApplyLotModDataTags(obj, lot);

		MartShelves.Tag(obj, AuctionCarryoverOrigin);
		int remaining = obj.Stack;
		foreach ((GameLocation shop, Furniture shelf) in AllShelves())
		{
			if (remaining <= 0)
			{
				break;
			}
			int placed = MartShelves.Add(shelf, obj, remaining, AuctionCarryoverOrigin);
			if (placed > 0)
			{
				remaining -= placed;
				MartShelves.RefreshDisplay(shop);
			}
		}

		if (remaining > 0)
		{
			obj.Stack = remaining;
			Inventory stockroom = MartShelves.Stockroom();
			stockroom.Add(obj);
		}
		Dirty();
		return true;
	}

	/// <summary>拍卖会赃物被查封时同步影响农夫小超市口碑（以及累犯停业天数）。</summary>
	public void ApplyAuctionBustPenalty(int reputationDrop, int closedDays = 0)
	{
		if (!Context.IsMainPlayer || State is not MartState s)
		{
			return;
		}
		if (reputationDrop > 0)
		{
			s.Reputation = Math.Clamp(s.Reputation - reputationDrop, -100, 100);
		}
		if (closedDays > 0)
		{
			s.ClosedUntil = Math.Max(s.ClosedUntil, Today + closedDays);
		}
		Dirty();
	}
}
