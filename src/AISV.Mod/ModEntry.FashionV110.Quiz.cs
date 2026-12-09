using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AISV.Core.Apps;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Looks;
using AISV.Game.Npcs;
using AISV.Game.World;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Mod;

/// <summary>v1.1.0 M4「看衣猜人」题池汇总、防剧透地点映射、领奖核销与实机验收命令。</summary>
public sealed partial class ModEntry
{
	private static readonly string[] FallbackQuizVillagers =
	{
		"Emily", "Haley", "Abigail", "Penny", "Maru", "Leah",
		"Sam", "Sebastian", "Alex", "Shane", "Elliott", "Harvey",
		"Robin", "Marnie", "Caroline", "Gus", "Willy", "Clint"
	};

	private void EnsureQuizUnmodifiedFrameProvider()
	{
		if (_vanillaArtBuilder != null)
		{
			_vanillaArtBuilder.UnmodifiedNpcFrontFrameProvider ??= (npc, winter) =>
				_looks != null && _looks.TryGetUnmodifiedFrontFrame(npc, winter, out Microsoft.Xna.Framework.Color[] frame)
					? frame
					: null;
			_vanillaArtBuilder.UnmodifiedNpcBaseSheetProvider ??= npc =>
				_looks != null && _looks.TryGetUnmodifiedBaseSheet(npc, out Microsoft.Xna.Framework.Color[] sheet)
					? sheet
					: null;
		}
	}

	/// <summary>
	/// 汇总今日「看衣猜人」候选题池：
	/// 1) _npcWardrobe.TodayBorrows（优先生成 BorrowedTrick 彩蛋候选）；
	/// 2) _masquerade 当晚实时/持久化最近走秀条目（MasqueradeBall）；
	/// 3) _npcWardrobe.TodayOutfits（DailyWardrobe / BorrowedTrick）；
	/// 4) 不足 5 题时从白名单 NPC 确定性补充 FallbackWardrobe（使用 NpcWardrobeRules 校验过的原版 (H) 帽饰）。
	/// </summary>
	private IReadOnlyList<OutfitQuizCandidate> BuildOutfitQuizPool()
	{
		EnsureQuizUnmodifiedFrameProvider();
		if (!Context.IsWorldReady || !_config.ModOn || !_config.EnableFashionEcosystem)
		{
			return Array.Empty<OutfitQuizCandidate>();
		}

		List<OutfitQuizCandidate> candidates = new(10);
		HashSet<string> seenNpcs = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> usedHats = new(StringComparer.OrdinalIgnoreCase);
		int hatCursor = 0;
		int worldSeed = unchecked((int)(Game1.uniqueIDForThisGame ^ (Game1.uniqueIDForThisGame >> 32)));
		int daySeed = unchecked(worldSeed * 397 ^ GameState.Today.TotalDays * 7919);

		bool TryAdd(OutfitQuizCandidate cand)
		{
			string npc = (cand.NpcName ?? "").Trim();
			if (npc.Length == 0 || !_npcs.IsEnabled(npc) || !seenNpcs.Add(npc))
			{
				return false;
			}
			if (!string.IsNullOrWhiteSpace(cand.HatId))
			{
				usedHats.Add(cand.HatId.Trim());
			}
			candidates.Add(cand);
			return true;
		}

		// 1. 优先收录今日互借衣橱彩蛋（未归还优先，保留当日真实借衣记录）
		IReadOnlyList<NpcBorrowPairRecord>? borrows = _npcWardrobe?.TodayBorrows;
		if (borrows != null && borrows.Count > 0)
		{
			for (int pass = 0; pass < 2; pass++)
			{
				bool wantReturned = pass == 1;
				for (int i = 0; i < borrows.Count; i++)
				{
					NpcBorrowPairRecord b = borrows[i];
					if (b == null || b.Returned != wantReturned)
					{
						continue;
					}
					string borrower = (b.BorrowerNpc ?? "").Trim();
					string owner = (b.OwnerNpc ?? "").Trim();
					if (borrower.Length == 0 || owner.Length == 0 || borrower.Equals(owner, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}
					string hatId = NormalizeQuizHatId(b.HatId, ref hatCursor, preferMasquerade: false);
					string hatName = ResolveQuizHatDisplayName(hatId, b.ItemLabel);
					NpcDailyOutfitRecord? borrowerRec = _npcWardrobe?.GetTodayOutfit(borrower);
					var clothes = ResolveQuizClothesForDaily(borrower, borrowerRec, "borrowed", hatId, hatName, unchecked(daySeed + i * 53));
					TryAdd(new OutfitQuizCandidate(
						NpcName: borrower,
						DisplayName: ResolveQuizNpcDisplayName(borrower),
						HatId: hatId,
						HatName: hatName,
						ShirtId: clothes.ShirtId,
						PantsId: clothes.PantsId,
						StyleTag: "borrowed",
						ClueHint: "",
						SourceKind: OutfitQuizSourceKind.BorrowedTrick,
						BorrowedFromNpc: owner,
						BorrowedFromDisplay: ResolveQuizNpcDisplayName(owner),
						ShirtName: clothes.ShirtName,
						ShirtColorHex: clothes.ShirtColorHex,
						PantsName: clothes.PantsName,
						PantsColorHex: clothes.PantsColorHex,
						LocationHint: ResolveQuizNpcLocationHint(borrower)));
				}
			}
		}

		// 2. 收录星落餐吧换装舞会当晚或最近一场的居民走秀条目
		FashionStateSnapshot? effectiveSnap = _fashionNet?.GetEffectiveSnapshot();
		if (effectiveSnap?.MasqueradeActors is { Count: > 0 } liveActors)
		{
			string liveThemeId = !string.IsNullOrWhiteSpace(effectiveSnap.MasqueradeThemeId)
				? effectiveSnap.MasqueradeThemeId
				: MasqueradeRules.DefaultTheme.Id;
			for (int i = 0; i < liveActors.Count; i++)
			{
				MasqueradeActorDto actor = liveActors[i];
				if (actor == null || actor.IsFarmer || !TryExtractMasqueradeNpcName(actor.ActorId, out string npcName))
				{
					continue;
				}
				string hatId = NormalizeQuizHatId(actor.HatId, ref hatCursor, preferMasquerade: true);
				string hatName = ResolveQuizHatDisplayName(hatId, null);
				string displayName = !string.IsNullOrWhiteSpace(actor.DisplayName)
					? TextTools.CleanForGame(actor.DisplayName)
					: ResolveQuizNpcDisplayName(npcName);
				var clothes = ResolveQuizClothesForMasquerade(
					npcName,
					actor.ShirtId,
					actor.ShirtName,
					actor.ShirtColorHex,
					actor.PantsId,
					actor.PantsName,
					actor.PantsColorHex,
					liveThemeId,
					hatId,
					unchecked(daySeed + i * 31));
				TryAdd(new OutfitQuizCandidate(
					NpcName: npcName,
					DisplayName: displayName,
					HatId: hatId,
					HatName: hatName,
					ShirtId: clothes.ShirtId,
					PantsId: clothes.PantsId,
					StyleTag: "masquerade",
					ClueHint: "",
					SourceKind: OutfitQuizSourceKind.MasqueradeBall,
					ShirtName: clothes.ShirtName,
					ShirtColorHex: clothes.ShirtColorHex,
					PantsName: clothes.PantsName,
					PantsColorHex: clothes.PantsColorHex,
					LocationHint: ResolveQuizNpcLocationHint(npcName)));
			}
		}

		MasqueradeBook? masqBook = _saveData.Current?.Get(MasqueradeBook.Path, MasqueradeBook.Doc);
		if (masqBook != null)
		{
			AppendMasqueradeNightCandidates(masqBook.CurrentNight, TryAdd, ref hatCursor, daySeed);
			if (masqBook.History is { Count: > 0 }
				&& masqBook.History[0] is MasqueradeNightRecord recent
				&& recent.TotalDay >= GameState.Today.TotalDays - 1)
			{
				AppendMasqueradeNightCandidates(recent, TryAdd, ref hatCursor, daySeed);
			}
		}

		// 3. 收录今日居民自主换装记录
		IReadOnlyList<NpcDailyOutfitRecord>? outfits = _npcWardrobe?.TodayOutfits;
		if (outfits != null && outfits.Count > 0)
		{
			for (int i = 0; i < outfits.Count; i++)
			{
				NpcDailyOutfitRecord rec = outfits[i];
				if (rec == null || string.IsNullOrWhiteSpace(rec.NpcName))
				{
					continue;
				}
				string npcName = rec.NpcName.Trim();
				string hatId = NormalizeQuizHatId(rec.HatId, ref hatCursor, preferMasquerade: false);
				string hatName = ResolveQuizHatDisplayName(hatId, rec.HatDisplayName);
				string borrowedFrom = (rec.BorrowedFrom ?? "").Trim();
				bool isBorrowed = borrowedFrom.Length > 0 && !borrowedFrom.Equals(npcName, StringComparison.OrdinalIgnoreCase);
				string styleTag = isBorrowed ? "borrowed" : (string.IsNullOrWhiteSpace(rec.StyleTag) ? "casual" : rec.StyleTag.Trim());
				var clothes = ResolveQuizClothesForDaily(npcName, rec, styleTag, hatId, hatName, unchecked(daySeed + i * 71));

				TryAdd(new OutfitQuizCandidate(
					NpcName: npcName,
					DisplayName: ResolveQuizNpcDisplayName(npcName),
					HatId: hatId,
					HatName: hatName,
					ShirtId: clothes.ShirtId,
					PantsId: clothes.PantsId,
					StyleTag: styleTag,
					ClueHint: "",
					SourceKind: isBorrowed ? OutfitQuizSourceKind.BorrowedTrick : OutfitQuizSourceKind.DailyWardrobe,
					BorrowedFromNpc: isBorrowed ? borrowedFrom : null,
					BorrowedFromDisplay: isBorrowed ? ResolveQuizNpcDisplayName(borrowedFrom) : null,
					ShirtName: clothes.ShirtName,
					ShirtColorHex: clothes.ShirtColorHex,
					PantsName: clothes.PantsName,
					PantsColorHex: clothes.PantsColorHex,
					LocationHint: ResolveQuizNpcLocationHint(npcName)));
			}
		}

		// 4. 若不足 5 题，从白名单 NPC 确定性补充 FallbackWardrobe，确保随时可玩 5 题
		if (candidates.Count < OutfitQuizRules.RoundsPerGame)
		{
			List<string> eligible = CollectQuizFallbackNpcs(seenNpcs);
			Random rng = new(daySeed);
			for (int i = eligible.Count - 1; i > 0; i--)
			{
				int j = rng.Next(i + 1);
				(eligible[i], eligible[j]) = (eligible[j], eligible[i]);
			}

			IReadOnlyList<HatCatalogEntry> catalog = NpcWardrobeRules.AllCatalogHats;
			for (int i = 0; i < eligible.Count && candidates.Count < OutfitQuizRules.RoundsPerGame; i++)
			{
				string npcName = eligible[i];
				HatCatalogEntry hat = PickFallbackCatalogHat(catalog, usedHats, daySeed, i, npcName);
				string hatName = ResolveQuizHatDisplayName(hat.HatId, hat.DefaultName);
				string? shirtId = null;
				string? shirtName = null;
				string? shirtColor = null;
				string? pantsId = null;
				string? pantsName = null;
				string? pantsColor = null;
				if (NpcOutfitCatalog.SupportsFullBodyOutfit(npcName))
				{
					NpcPickedFullOutfit picked = NpcOutfitCatalog.PickDailyOutfit(
						npcName,
						hat.StyleTag,
						GameState.Today.Season,
						Game1.isRaining,
						false,
						false,
						hat.HatId,
						hatName,
						unchecked(daySeed + i * 97));
					shirtId = picked.ShirtId;
					shirtName = ResolveQuizClothingDisplayName(picked.ShirtId, picked.ShirtName, isShirt: true);
					shirtColor = string.IsNullOrWhiteSpace(picked.ShirtColorHex) ? null : picked.ShirtColorHex.Trim();
					pantsId = picked.PantsId;
					pantsName = ResolveQuizClothingDisplayName(picked.PantsId, picked.PantsName, isShirt: false);
					pantsColor = string.IsNullOrWhiteSpace(picked.PantsColorHex) ? null : picked.PantsColorHex.Trim();
				}
				TryAdd(new OutfitQuizCandidate(
					NpcName: npcName,
					DisplayName: ResolveQuizNpcDisplayName(npcName),
					HatId: hat.HatId,
					HatName: hatName,
					ShirtId: shirtId,
					PantsId: pantsId,
					StyleTag: hat.StyleTag,
					ClueHint: "",
					SourceKind: OutfitQuizSourceKind.FallbackWardrobe,
					ShirtName: shirtName,
					ShirtColorHex: shirtColor,
					PantsName: pantsName,
					PantsColorHex: pantsColor,
					LocationHint: ResolveQuizNpcLocationHint(npcName)));
			}
		}

		return candidates;
	}

	private void AppendMasqueradeNightCandidates(
		MasqueradeNightRecord? night,
		Func<OutfitQuizCandidate, bool> tryAdd,
		ref int hatCursor,
		int daySeed)
	{
		if (night?.Entries == null || night.Entries.Count == 0)
		{
			return;
		}
		string themeId = !string.IsNullOrWhiteSpace(night.ThemeId)
			? night.ThemeId
			: MasqueradeRules.DefaultTheme.Id;
		for (int i = 0; i < night.Entries.Count; i++)
		{
			MasqueradeEntryRecord entry = night.Entries[i];
			if (entry == null || entry.IsFarmer || !TryExtractMasqueradeNpcName(entry.ActorId, out string npcName))
			{
				continue;
			}
			string hatId = NormalizeQuizHatId(entry.HatId, ref hatCursor, preferMasquerade: true);
			string hatName = ResolveQuizHatDisplayName(hatId, null);
			string displayName = !string.IsNullOrWhiteSpace(entry.DisplayName)
				? TextTools.CleanForGame(entry.DisplayName)
				: ResolveQuizNpcDisplayName(npcName);
			var clothes = ResolveQuizClothesForMasquerade(
				npcName,
				entry.ShirtId,
				entry.ShirtName,
				entry.ShirtColorHex,
				entry.PantsId,
				entry.PantsName,
				entry.PantsColorHex,
				themeId,
				hatId,
				unchecked(daySeed + i * 31));
			tryAdd(new OutfitQuizCandidate(
				NpcName: npcName,
				DisplayName: displayName,
				HatId: hatId,
				HatName: hatName,
				ShirtId: clothes.ShirtId,
				PantsId: clothes.PantsId,
				StyleTag: "masquerade",
				ClueHint: "",
				SourceKind: OutfitQuizSourceKind.MasqueradeBall,
				ShirtName: clothes.ShirtName,
				ShirtColorHex: clothes.ShirtColorHex,
				PantsName: clothes.PantsName,
				PantsColorHex: clothes.PantsColorHex,
				LocationHint: ResolveQuizNpcLocationHint(npcName)));
		}
	}

	private List<string> CollectQuizFallbackNpcs(HashSet<string> excluded)
	{
		List<string> preferred = new(24);
		List<string> secondary = new(16);
		HashSet<string> seen = new(excluded, StringComparer.OrdinalIgnoreCase);

		try
		{
			foreach (NPC n in Utility.getAllVillagers())
			{
				if (n == null || !n.IsVillager || !n.CanSocialize || NpcBusy.IsStandIn(n) || ChildSafety.IsChild(n.Name, n.Age))
				{
					continue;
				}
				string name = (n.Name ?? "").Trim();
				if (name.Length == 0 || !_npcs.IsEnabled(name) || !NpcWardrobeRules.IsDefaultHatEligibleNpc(name) || !seen.Add(name))
				{
					continue;
				}
				if (NpcLooks.SupportsHatOverlay(name))
				{
					preferred.Add(name);
				}
				else
				{
					secondary.Add(name);
				}
			}
		}
		catch
		{
		}

		preferred.Sort(StringComparer.OrdinalIgnoreCase);
		secondary.Sort(StringComparer.OrdinalIgnoreCase);
		preferred.AddRange(secondary);

		if (preferred.Count < OutfitQuizRules.RoundsPerGame)
		{
			for (int i = 0; i < FallbackQuizVillagers.Length; i++)
			{
				string name = FallbackQuizVillagers[i];
				if (_npcs.IsEnabled(name) && seen.Add(name))
				{
					preferred.Add(name);
				}
			}
		}

		return preferred;
	}

	private static HatCatalogEntry PickFallbackCatalogHat(
		IReadOnlyList<HatCatalogEntry> catalog,
		HashSet<string> usedHats,
		int daySeed,
		int slotIndex,
		string npcName)
	{
		int nameHash = StringComparer.OrdinalIgnoreCase.GetHashCode(npcName);
		int start = (int)((uint)(unchecked(daySeed ^ (nameHash * 31) ^ (slotIndex * 131))) % (uint)catalog.Count);
		for (int step = 0; step < catalog.Count; step++)
		{
			HatCatalogEntry entry = catalog[(start + step) % catalog.Count];
			if (!usedHats.Contains(entry.HatId))
			{
				return entry;
			}
		}
		return catalog[start];
	}

	private static bool TryExtractMasqueradeNpcName(string? actorId, out string npcName)
	{
		npcName = "";
		if (string.IsNullOrWhiteSpace(actorId))
		{
			return false;
		}
		string trimmed = actorId.Trim();
		if (!trimmed.StartsWith("npc:", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		npcName = trimmed.Substring(4).Trim();
		return npcName.Length > 0;
	}

	private static string NormalizeQuizHatId(string? rawHatId, ref int cursor, bool preferMasquerade)
	{
		if (!string.IsNullOrWhiteSpace(rawHatId))
		{
			string trimmed = rawHatId.Trim();
			if (NpcWardrobeRules.IsKnownVanillaHatId(trimmed))
			{
				return trimmed;
			}
			string qualified = trimmed.StartsWith("(H)", StringComparison.OrdinalIgnoreCase)
				? "(H)" + trimmed.Substring(3)
				: "(H)" + trimmed;
			if (NpcWardrobeRules.IsKnownVanillaHatId(qualified))
			{
				return qualified;
			}
			try
			{
				ParsedItemData? data = ItemRegistry.GetData(qualified);
				if (data != null && !data.IsErrorItem)
				{
					return qualified;
				}
			}
			catch
			{
			}
		}

		IReadOnlyList<string> pool = preferMasquerade ? NpcWardrobeRules.MasqueradeHatIds : NpcWardrobeRules.RainHatIds;
		string picked = pool.Count > 0 ? pool[cursor++ % pool.Count] : "(H)47";
		return picked;
	}

	private static string ResolveQuizHatDisplayName(string? hatId, string? fallback)
	{
		if (!string.IsNullOrWhiteSpace(hatId))
		{
			try
			{
				ParsedItemData? data = ItemRegistry.GetData(hatId.Trim());
				if (data != null && !data.IsErrorItem && !string.IsNullOrWhiteSpace(data.DisplayName))
				{
					string cleaned = TextTools.CleanForGame(data.DisplayName).Trim();
					if (cleaned.Length > 0 && !cleaned.StartsWith("(H)", StringComparison.OrdinalIgnoreCase))
					{
						return cleaned;
					}
				}
			}
			catch
			{
			}
		}
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			string cleanFallback = TextTools.CleanForGame(fallback).Trim();
			if (cleanFallback.Length > 0 && !cleanFallback.StartsWith("(H)", StringComparison.OrdinalIgnoreCase))
			{
				return cleanFallback;
			}
		}
		string catalogName = NpcWardrobeRules.GetDefaultHatName(hatId);
		return !string.IsNullOrWhiteSpace(catalogName) && !catalogName.StartsWith("(H)", StringComparison.OrdinalIgnoreCase)
			? catalogName
			: Tr.Get("outfitQuiz.item.defaultHat", "招牌帽饰");
	}

	private static (string? ShirtId, string? ShirtName, string? ShirtColorHex, string? PantsId, string? PantsName, string? PantsColorHex)
		ResolveQuizClothesForDaily(
			string npcName,
			NpcDailyOutfitRecord? rec,
			string styleTag,
			string hatId,
			string hatName,
			int seed)
	{
		if (!NpcOutfitCatalog.SupportsFullBodyOutfit(npcName))
		{
			return (null, null, null, null, null, null);
		}
		string? shirtId = string.IsNullOrWhiteSpace(rec?.ShirtId) ? null : rec!.ShirtId.Trim();
		string? pantsId = string.IsNullOrWhiteSpace(rec?.PantsId) ? null : rec!.PantsId.Trim();
		string? shirtColor = string.IsNullOrWhiteSpace(rec?.ShirtColorHex) ? null : rec!.ShirtColorHex.Trim();
		string? pantsColor = string.IsNullOrWhiteSpace(rec?.PantsColorHex) ? null : rec!.PantsColorHex.Trim();
		string? shirtFallback = rec?.ShirtDisplayName;
		string? pantsFallback = rec?.PantsDisplayName;

		if (shirtId == null || pantsId == null)
		{
			NpcPickedFullOutfit picked = NpcOutfitCatalog.PickDailyOutfit(
				npcName,
				styleTag,
				GameState.Today.Season,
				Game1.isRaining || Game1.isLightning,
				isMasqueradeEve: false,
				isDesertFestival: false,
				hatId,
				hatName,
				seed);
			if (shirtId == null)
			{
				shirtId = picked.ShirtId;
				shirtColor = string.IsNullOrWhiteSpace(picked.ShirtColorHex) ? null : picked.ShirtColorHex.Trim();
				shirtFallback = picked.ShirtName;
			}
			if (pantsId == null)
			{
				pantsId = picked.PantsId;
				pantsColor = string.IsNullOrWhiteSpace(picked.PantsColorHex) ? null : picked.PantsColorHex.Trim();
				pantsFallback = picked.PantsName;
			}
		}

		string? shirtName = ResolveQuizClothingDisplayName(shirtId, shirtFallback, isShirt: true);
		string? pantsName = ResolveQuizClothingDisplayName(pantsId, pantsFallback, isShirt: false);
		return (shirtId, shirtName, shirtColor, pantsId, pantsName, pantsColor);
	}

	private static (string? ShirtId, string? ShirtName, string? ShirtColorHex, string? PantsId, string? PantsName, string? PantsColorHex)
		ResolveQuizClothesForMasquerade(
			string npcName,
			string? rawShirtId,
			string? rawShirtName,
			string? rawShirtColor,
			string? rawPantsId,
			string? rawPantsName,
			string? rawPantsColor,
			string themeId,
			string hatId,
			int seed)
	{
		if (!NpcOutfitCatalog.SupportsFullBodyOutfit(npcName))
		{
			return (null, null, null, null, null, null);
		}
		string? shirtId = string.IsNullOrWhiteSpace(rawShirtId) ? null : rawShirtId.Trim();
		string? pantsId = string.IsNullOrWhiteSpace(rawPantsId) ? null : rawPantsId.Trim();
		string? shirtColor = string.IsNullOrWhiteSpace(rawShirtColor) ? null : rawShirtColor.Trim();
		string? pantsColor = string.IsNullOrWhiteSpace(rawPantsColor) ? null : rawPantsColor.Trim();
		string? shirtFallback = rawShirtName;
		string? pantsFallback = rawPantsName;

		if (shirtId == null || pantsId == null)
		{
			NpcPickedFullOutfit picked = NpcOutfitCatalog.PickMasqueradeOutfit(npcName, themeId, hatId, seed);
			if (shirtId == null)
			{
				shirtId = picked.ShirtId;
				shirtColor = string.IsNullOrWhiteSpace(picked.ShirtColorHex) ? null : picked.ShirtColorHex.Trim();
				shirtFallback = picked.ShirtName;
			}
			if (pantsId == null)
			{
				pantsId = picked.PantsId;
				pantsColor = string.IsNullOrWhiteSpace(picked.PantsColorHex) ? null : picked.PantsColorHex.Trim();
				pantsFallback = picked.PantsName;
			}
		}

		string? shirtName = ResolveQuizClothingDisplayName(shirtId, shirtFallback, isShirt: true);
		string? pantsName = ResolveQuizClothingDisplayName(pantsId, pantsFallback, isShirt: false);
		return (shirtId, shirtName, shirtColor, pantsId, pantsName, pantsColor);
	}

	private static string? ResolveQuizClothingDisplayName(string? qualifiedId, string? fallback, bool isShirt)
	{
		if (string.IsNullOrWhiteSpace(qualifiedId))
		{
			return null;
		}
		string trimmedId = qualifiedId.Trim();
		try
		{
			ParsedItemData? data = ItemRegistry.GetData(trimmedId);
			if (data != null && !data.IsErrorItem && !string.IsNullOrWhiteSpace(data.DisplayName))
			{
				string cleaned = TextTools.CleanForGame(data.DisplayName).Trim();
				if (cleaned.Length > 0
					&& !cleaned.StartsWith("(S)", StringComparison.OrdinalIgnoreCase)
					&& !cleaned.StartsWith("(P)", StringComparison.OrdinalIgnoreCase))
				{
					return cleaned;
				}
			}
		}
		catch
		{
		}
		if (!string.IsNullOrWhiteSpace(fallback))
		{
			string cleanFallback = TextTools.CleanForGame(fallback).Trim();
			if (cleanFallback.Length > 0
				&& !cleanFallback.StartsWith("(S)", StringComparison.OrdinalIgnoreCase)
				&& !cleanFallback.StartsWith("(P)", StringComparison.OrdinalIgnoreCase))
			{
				return cleanFallback;
			}
		}
		string catalogName = isShirt
			? NpcOutfitCatalog.GetDefaultShirtName(trimmedId)
			: NpcOutfitCatalog.GetDefaultPantsName(trimmedId);
		return !string.IsNullOrWhiteSpace(catalogName)
			&& !catalogName.StartsWith("(S)", StringComparison.OrdinalIgnoreCase)
			&& !catalogName.StartsWith("(P)", StringComparison.OrdinalIgnoreCase)
			? catalogName
			: null;
	}

	private string ResolveQuizNpcDisplayName(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		string trimmed = npcName.Trim();
		string? display = _npcs?.Names.Display(trimmed);
		return string.IsNullOrWhiteSpace(display) ? trimmed : display!;
	}

	private string ResolveQuizNpcLocationHint(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName) || !Context.IsWorldReady)
		{
			return "";
		}
		string trimmed = npcName.Trim();
		GameLocation? loc;
		try
		{
			loc = Game1.getCharacterFromName(trimmed)?.currentLocation;
		}
		catch
		{
			return "";
		}
		if (loc == null)
		{
			return "";
		}

		string locName = (loc.Name ?? "").Trim();
		string mapped = locName.ToLowerInvariant() switch
		{
			"seedshop" or "sunroom" => Tr.Get("outfitQuiz.loc.seedShop", "镇中心杂货店"),
			"sciencehouse" or "sebastianroom" => Tr.Get("outfitQuiz.loc.scienceHouse", "山区木屋工坊"),
			"animalshop" => Tr.Get("outfitQuiz.loc.animalShop", "森林牧场"),
			"haleyhouse" or "samhouse" => Tr.Get("outfitQuiz.loc.willowLane", "柳巷民居"),
			"joshhouse" or "manorhouse" => Tr.Get("outfitQuiz.loc.townHouse", "镇中心民居"),
			"leahhouse" => Tr.Get("outfitQuiz.loc.riverCottage", "河边林间小屋"),
			"elliotthouse" => Tr.Get("outfitQuiz.loc.beachCabin", "海边木屋"),
			"trailer" or "trailer_big" => Tr.Get("outfitQuiz.loc.riverTrailer", "河边小屋"),
			"hospital" or "harveyroom" => Tr.Get("outfitQuiz.loc.hospital", "镇上诊所"),
			"blacksmith" => Tr.Get("outfitQuiz.loc.blacksmith", "河东铁匠铺"),
			"fishshop" => Tr.Get("outfitQuiz.loc.fishShop", "海滩鱼店"),
			"saloon" => Tr.Get("outfitQuiz.loc.saloon", "星落餐吧"),
			"town" => Tr.Get("outfitQuiz.loc.town", "鹈鹕镇广场"),
			"beach" => Tr.Get("outfitQuiz.loc.beach", "海滩"),
			"mountain" or "leotreehouse" or "tent" => Tr.Get("outfitQuiz.loc.mountain", "山区湖畔"),
			"forest" => Tr.Get("outfitQuiz.loc.forest", "煤矿森林"),
			"busstop" => Tr.Get("outfitQuiz.loc.busStop", "巴士站"),
			"desert" or "sandyhouse" or "club" => Tr.Get("outfitQuiz.loc.desert", "卡利科沙漠"),
			"archaeologyhouse" => Tr.Get("outfitQuiz.loc.museum", "镇上博物馆"),
			"wizardhouse" => Tr.Get("outfitQuiz.loc.wizardTower", "森林西侧高塔"),
			"mine" => Tr.Get("outfitQuiz.loc.mine", "矿洞入口"),
			"communitycenter" => Tr.Get("outfitQuiz.loc.communityCenter", "社区中心"),
			"bathhouse_entry" or "bathhouse_pool" or "railroad" => Tr.Get("outfitQuiz.loc.railroad", "温泉铁路一带"),
			"sewer" => Tr.Get("outfitQuiz.loc.sewer", "下水道"),
			_ => ""
		};
		if (mapped.Length > 0)
		{
			return mapped;
		}

		string rawFallback;
		try
		{
			rawFallback = !string.IsNullOrWhiteSpace(loc.DisplayName) ? loc.DisplayName : locName;
		}
		catch
		{
			rawFallback = locName;
		}
		string cleaned = TextTools.CleanForGame(rawFallback).Replace('\r', ' ').Replace('\n', ' ').Trim();
		if (cleaned.Length == 0)
		{
			return "";
		}
		List<string> townForbidden = CollectQuizForbiddenTokens(subject: null, extraChoices: new[] { trimmed });
		if (OutfitQuizRules.ContainsAnyForbiddenToken(cleaned, townForbidden)
			|| OutfitQuizRules.ContainsAnyForbiddenToken(InsertCamelCaseSpaces(cleaned), townForbidden))
		{
			return "";
		}
		return cleaned.Length <= 32 ? cleaned : TextTools.Truncate(cleaned, 32);
	}

	private static string InsertCamelCaseSpaces(string text)
	{
		StringBuilder? sb = null;
		for (int i = 1; i < text.Length; i++)
		{
			if (char.IsUpper(text[i]) && char.IsLower(text[i - 1]))
			{
				sb ??= new StringBuilder(text.Length + 6).Append(text, 0, i);
				sb.Append(' ');
			}
			sb?.Append(text[i]);
		}
		return sb?.ToString() ?? text;
	}

	/// <summary>提交「看衣猜人」领奖核销请求，统一走 FashionNetService 房主权威仲裁并更新本地已领标记。</summary>
	private void ClaimOutfitQuizRewardInternal(int right, int reward, Action<QuizClaimReply>? cb)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			cb?.Invoke(new QuizClaimReply(false, false, 0, 0, 0, Tr.Get("fashion.net.worldNotReady", "当前存档尚未就绪。")));
			return;
		}
		long farmerId = Game1.player.UniqueMultiplayerID;
		string farmerName = string.IsNullOrWhiteSpace(Game1.player.Name)
			? Tr.Get("fashion.masquerade.defaultFarmer", "农夫")
			: Game1.player.Name.Trim();
		int today = GameState.Today.TotalDays;
		string settlementId = $"quiz:{today}:{LedgerService.NormalizeFashionFarmerKey(farmerId)}";
		QuizClaimRequest req = new(farmerId, farmerName, today, right, reward, settlementId);

		_fashionNet.RequestQuizClaim(req, reply =>
		{
			QuizClaimReply safeReply = reply ?? new QuizClaimReply(
				false,
				false,
				0,
				0,
				_ledger?.GetLocalSaloonVoucherBalance() ?? 0,
				Tr.Get("fashion.net.timeout", "房主未响应本次风尚同步请求，请稍后再试。"));
			if (safeReply.Ok || safeReply.Duplicate)
			{
				_ledger?.NoteLocalQuizClaimed(today, safeReply.CurrentVoucher);
			}
			cb?.Invoke(safeReply);
		});
	}

	private void HandleOutfitQuizDebugCommand(string[] args)
	{
		if (!Context.IsWorldReady || Game1.player == null)
		{
			_log.Info("[v110] 请先进入存档。");
			return;
		}
		string sub = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "open";
		switch (sub)
		{
			case "open":
			{
				IReadOnlyList<OutfitQuizCandidate> pool = BuildOutfitQuizPool();
				OpenShell("app:outfitguess");
				_log.Info($"[v110] quiz open -> pool={pool.Count}, voucher={_ledger.GetLocalSaloonVoucherBalance()}g, claimedToday={_ledger.HasClaimedQuizToday(Game1.player.UniqueMultiplayerID)}");
				break;
			}
			case "claim":
			{
				int right = args.Length > 1 && int.TryParse(args[1], out int parsedRight)
					? Math.Clamp(parsedRight, 0, OutfitQuizRules.RoundsPerGame)
					: OutfitQuizRules.RoundsPerGame;
				int reward = OutfitQuizRules.ComputeRewardAmount(right, OutfitQuizRules.RoundsPerGame);
				ClaimOutfitQuizRewardInternal(right, reward, reply =>
				{
					_log.Info($"[v110] quiz claim right={right} reward={reward} -> ok={reply.Ok} dup={reply.Duplicate} paidTab={reply.PaidDownTab} addedVoucher={reply.AddedVoucher} currentVoucher={reply.CurrentVoucher} msg={reply.Message}");
				});
				break;
			}
			case "voucher":
			{
				int localBal = _ledger.GetLocalSaloonVoucherBalance();
				bool claimed = _ledger.HasClaimedQuizToday(Game1.player.UniqueMultiplayerID);
				int room = _ledger.SaloonVoucherRoom("Saloon");
				Dictionary<long, int> hostMap = _fashionNet.IsHostAuthority
					? _ledger.ExportSaloonVouchers()
					: (_fashionNet.GetEffectiveSnapshot().SaloonVouchersByFarmer ?? new Dictionary<long, int>());
				string mapStr = string.Join(", ", hostMap.Select(kv => $"{kv.Key}:{kv.Value}g"));
				_log.Info($"[v110] quiz voucher -> local={localBal}g, saloonRoom={room}g, claimedToday={claimed}, hostEpoch={_ledger.HostVoucherEpoch}, map=[{mapStr}]");
				break;
			}
			case "spend":
			{
				if (args.Length < 2 || !int.TryParse(args[1], out int amount) || amount <= 0)
				{
					_log.Info("[v110] 用法：aisv_v110_quiz spend <正整数金额>");
					return;
				}
				int before = _ledger.GetLocalSaloonVoucherBalance();
				int used = _ledger.ConsumeSaloonVoucherSync("Saloon", amount);
				int after = _ledger.GetLocalSaloonVoucherBalance();
				_log.Info($"[v110] quiz spend req={amount}g -> used={used}g, before={before}g, after={after}g");
				break;
			}
			default:
			{
				_log.Info("[v110] 用法：aisv_v110_quiz <open|claim [right]|voucher|spend <amount>>");
				break;
			}
		}
	}
}
