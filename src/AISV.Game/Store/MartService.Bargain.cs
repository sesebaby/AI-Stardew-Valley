using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Persona;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Awareness;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>高端大单自然语言议价与美食家探店请求（供 UI 层消费）。</summary>
public sealed class BargainRequest
{
	public NPC Customer { get; set; } = null!;

	public string CustomerTitle { get; set; } = "";

	public BargainSessionState Session { get; set; } = null!;

	public Action<string, Action<BargainRoundEntry>> SubmitPitch { get; set; } = (_, _) => { };

	public Action AcceptOffer { get; set; } = () => { };

	public Action SettleTagPrice { get; set; } = () => { };

	public Action Cancel { get; set; } = () => { };
}

/// <summary>
/// 农夫小超市高端大单自然语言议价与美食家探店生命周期：
/// 1) 每日防疲劳准入（<= 1 单/天）与合法原版立绘美食家来访；
/// 2) 异步 AI 四维评分 / 离线降级评分与微表情、星芒反馈；
/// 3) 成交/大成功结算（牌匾、次日周报专栏、3 天同品类风潮）与赃物/谈崩处置；
/// 4) 风潮连断 3 次触发崩盘与皮埃尔八折竞争反扑。
/// </summary>
public sealed partial class MartService
{
	private static readonly string[] CriticCandidateNpcs = { "Gus", "Elliott", "Harvey", "Leah", "Emily" };

	private bool CanConsiderBargainToday(MartState? s)
	{
		if (s == null || s.LastBargainDay == Today)
		{
			return false;
		}
		for (int i = 0; i < _visits.Count; i++)
		{
			Visit v = _visits[i];
			if (v.Stage != Stage.Done && !v.Settled && (v.IsBargainReady || v.Bargain != null))
			{
				return false;
			}
		}
		return true;
	}

	private bool IsCriticCandidateNpc(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		for (int i = 0; i < CriticCandidateNpcs.Length; i++)
		{
			if (CriticCandidateNpcs[i].Equals(name, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return IsManagedCustom(name) && (IsGourmetAffinityCustom(name) || TierOf(name) >= VipTier.Regular);
	}

	private static bool IsGourmetAffinityCustom(string? name)
	{
		if (!TryReadCustomNpcFields(name, out string? occ, out _, out string? traits))
		{
			return false;
		}
		string combined = (occ ?? "") + " " + (traits ?? "");
		return combined.Contains("手工艺", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("面包", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("甜点", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("草药", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("植物", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("artisan", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("baker", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("botanist", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("厨", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("美食", StringComparison.OrdinalIgnoreCase)
			|| combined.Contains("chef", StringComparison.OrdinalIgnoreCase);
	}

	private bool IsPickyRegularVisitor(NPC buyer)
	{
		if (TierOf(buyer.Name) >= VipTier.Regular)
		{
			return true;
		}
		if (Archetypes.Habits.TryGetValue(buyer.Name, out string? habit)
			&& habit is Archetypes.Connoisseur or Archetypes.Collector or Archetypes.Cook)
		{
			return true;
		}
		return (_ledger.Wallet(buyer.Name)?.Gold ?? 0) >= 400;
	}

	private static bool IsQualifyingBargainItem(
		SObject? o,
		out int itemValue,
		out string group,
		out bool isRareOrDish)
	{
		itemValue = 0;
		group = Goods.General;
		isRareOrDish = false;
		if (o == null || o.Stack <= 0 || BlindBoxContent.IsBox(o))
		{
			return false;
		}
		int baseGold = BasePrice(o);
		int tagPrice = MartShelves.UnitPrice(o);
		itemValue = Math.Max(baseGold, tagPrice);
		group = MartShelves.Group(o);
		HashSet<string>? tags = SafeTags(o);
		bool legendaryFish = tags != null && (tags.Contains("fish_legendary") || tags.Contains("fish_legendary_family"));
		bool rareTag = tags != null && tags.Any(t => t.Contains("aisv_rare", StringComparison.OrdinalIgnoreCase));
		isRareOrDish = legendaryFish
			|| rareTag
			|| AntiMisSellRules.ProtectedIds.Contains(o.QualifiedItemId ?? "")
			|| o.Category == SObject.CookingCategory;
		return true;
	}

	private static HashSet<string>? SafeTags(SObject o)
	{
		try
		{
			return o.GetContextTags();
		}
		catch
		{
			return null;
		}
	}

	private (Furniture Shelf, int Slot, SObject Item, int Value)? FindBestQualifyingShelfItem(
		GameLocation shop,
		int lastBargainDay,
		bool isGourmetCritic,
		bool isPickyRegular)
	{
		(Furniture Shelf, int Slot, SObject Item, int Value)? best = null;
		double stars = Stars;
		foreach (Furniture shelf in Shelves(shop))
		{
			StardewValley.Inventories.Inventory slots = MartShelves.Slots(shelf);
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is not SObject o)
				{
					continue;
				}
				if (!IsQualifyingBargainItem(o, out int value, out string group, out bool isRareOrDish))
				{
					continue;
				}
				if (!BargainTriggerRules.CanTrigger(
					Today,
					lastBargainDay,
					value,
					o.Quality,
					group,
					isRareOrDish,
					isGourmetCritic,
					stars,
					isPickyRegular))
				{
					continue;
				}
				if (best == null || value > best.Value.Value)
				{
					best = (shelf, i, o, value);
				}
			}
		}
		return best;
	}

	private bool TryStartGourmetCriticVisit(GameLocation shop)
	{
		MartState? s = State;
		if (!CanConsiderBargainToday(s) || Stars < BargainTriggerRules.CriticMinStars)
		{
			return false;
		}
		(Furniture Shelf, int Slot, SObject Item, int Value)? target = FindBestQualifyingShelfItem(
			shop,
			s!.LastBargainDay,
			isGourmetCritic: true,
			isPickyRegular: false);
		if (target == null || _random.NextDouble() >= 0.40)
		{
			return false;
		}
		NPC? real = PickAvailableCriticNpc();
		if (real == null)
		{
			return false;
		}
		return SpawnBargainVisit(real, shop, target.Value, isGourmetCritic: true);
	}

	private NPC? PickAvailableCriticNpc()
	{
		List<NPC> preferred = new List<NPC>(8);
		List<NPC> secondary = new List<NPC>(4);

		bool IsAvailableCritic(NPC? real) =>
			real != null
			&& real.currentLocation != null
			&& !real.IsInvisible
			&& real.CanSocialize
			&& real is not StardewValley.Characters.Child
			&& !ChildSafety.IsChild(real.Name, real.Age)
			&& !NpcBusy.IsStandIn(real)
			&& _npcs.IsEnabled(real)
			&& !NpcBusy.Is(real.Name)
			&& _visits.All(v => v.Real != real)
			&& real.Name != "Pierre"
			&& real.Name != "Morris"
			&& !FarAway.Contains(real.Name);

		foreach (string name in CriticCandidateNpcs)
		{
			if (Game1.getCharacterFromName(name) is NPC real && IsAvailableCritic(real))
			{
				preferred.Add(real);
			}
		}

		foreach (NPC real in Utility.getAllVillagers())
		{
			if (!IsManagedCustom(real) || !IsAvailableCritic(real))
			{
				continue;
			}
			if (IsGourmetAffinityCustom(real.Name) || TierOf(real.Name) >= VipTier.Regular)
			{
				preferred.Add(real);
			}
			else
			{
				secondary.Add(real);
			}
		}

		if (preferred.Count > 0)
		{
			return preferred[_random.Next(preferred.Count)];
		}
		return secondary.Count > 0 ? secondary[_random.Next(secondary.Count)] : null;
	}

	/// <summary>手动或测试辅助：在店里尝试发起一趟高端议价/美食家探店访问。</summary>
	public bool TryStartBargainVisit(string? npcName = null, bool forceCritic = false)
	{
		if (!Host || !HasShop || State is not MartState s)
		{
			return false;
		}
		if (!CanConsiderBargainToday(s))
		{
			return false;
		}
		GameLocation shop = Shops().First();
		bool useCritic = forceCritic || (Stars >= BargainTriggerRules.CriticMinStars && string.IsNullOrEmpty(npcName));
		NPC? buyer = !string.IsNullOrWhiteSpace(npcName)
			? Game1.getCharacterFromName(npcName)
			: useCritic
				? PickAvailableCriticNpc() ?? Customer()
				: Customer();
		if (buyer == null || buyer.currentLocation == null || NpcBusy.Is(buyer.Name) || _visits.Any(v => v.Real == buyer))
		{
			return false;
		}
		bool asCritic = forceCritic || (Stars >= BargainTriggerRules.CriticMinStars && IsCriticCandidateNpc(buyer.Name));
		bool asRegular = !asCritic && IsPickyRegularVisitor(buyer);
		(Furniture Shelf, int Slot, SObject Item, int Value)? target = FindBestQualifyingShelfItem(shop, s.LastBargainDay, asCritic, asRegular);
		if (target == null)
		{
			return false;
		}
		return SpawnBargainVisit(buyer, shop, target.Value, asCritic);
	}

	private bool SpawnBargainVisit(
		NPC buyer,
		GameLocation shop,
		(Furniture Shelf, int Slot, SObject Item, int Value) target,
		bool isGourmetCritic)
	{
		List<Pick> picks = new List<Pick>
		{
			new Pick
			{
				Shelf = target.Shelf,
				Slot = target.Slot,
				ItemId = target.Item.QualifiedItemId,
				Qty = 1
			}
		};
		List<Furniture> stops = new List<Furniture> { target.Shelf };
		NPC clone = Clone(buyer, shop, Entry(shop), ShopperReason);
		string title = isGourmetCritic
			? Tr.Get("mart.bargain.criticTitle", "外地美食家")
			: Tr.Get("mart.bargain.regularTitle", "挑剔熟客");
		if (isGourmetCritic)
		{
			clone.displayName = Tr.Get("mart.bargain.criticDisplayName", "外地美食家·{{name}}", ("name", Display(buyer.Name)));
		}
		Visit v = new Visit
		{
			Real = buyer,
			Clone = clone,
			Shop = shop,
			Type = Archetypes.Get(Archetypes.Connoisseur),
			Picks = picks,
			Stops = stops,
			Stage = Stage.ToShelf,
			Wanted = true,
			WantGroup = MartShelves.Group(target.Item),
			IsGourmetCritic = isGourmetCritic,
			CustomerTitle = title
		};
		if (!Walk(v, Front(stops[0]), 0))
		{
			shop.characters.Remove(clone);
			return false;
		}
		buyer.IsInvisible = true;
		NpcBusy.Hold(buyer.Name, ShopperReason);
		if (_ledger.Wallet(buyer.Name) is { } w)
		{
			w.ShoppedDay = Today;
		}
		_visits.Add(v);
		Game1.playSound("doorClose");
		Greet(clone);
		if (isGourmetCritic)
		{
			NpcSpeech.Say(clone, Tr.Get("mart.bargain.criticEnter", "听说这家小超市颇有口碑，我来亲自掌掌眼。"), 3500);
		}
		else
		{
			NpcSpeech.Say(clone, Tr.Get("mart.bargain.regularEnter", "今天想看看你们店里那件压箱底的好货。"), 3500);
		}
		return true;
	}

	private void TryPrepareBargainPick(NPC buyer, GameLocation shop, List<Pick> picks, ref bool isGourmetCritic, ref string customerTitle)
	{
		MartState? s = State;
		if (!CanConsiderBargainToday(s))
		{
			return;
		}
		bool criticOk = Stars >= BargainTriggerRules.CriticMinStars && IsCriticCandidateNpc(buyer.Name);
		bool regularOk = IsPickyRegularVisitor(buyer);
		if (!criticOk && !regularOk)
		{
			return;
		}
		(Furniture Shelf, int Slot, SObject Item, int Value)? best = FindBestQualifyingShelfItem(
			shop,
			s!.LastBargainDay,
			criticOk,
			regularOk);
		if (best == null)
		{
			return;
		}
		bool alreadyPicked = picks.Any(p => p.Shelf == best.Value.Shelf && p.Slot == best.Value.Slot);
		if (!alreadyPicked && _random.NextDouble() >= 0.55)
		{
			return;
		}
		picks.Clear();
		picks.Add(new Pick
		{
			Shelf = best.Value.Shelf,
			Slot = best.Value.Slot,
			ItemId = best.Value.Item.QualifiedItemId,
			Qty = 1
		});
		isGourmetCritic = criticOk;
		customerTitle = criticOk
			? Tr.Get("mart.bargain.criticTitle", "外地美食家")
			: Tr.Get("mart.bargain.regularTitle", "挑剔熟客");
	}

	private void TryInitBargainSessionForVisit(Visit v)
	{
		MartState? s = State;
		if (v.Lines.Count == 0 || !CanConsiderBargainToday(s))
		{
			return;
		}
		bool criticOk = v.IsGourmetCritic && Stars >= BargainTriggerRules.CriticMinStars;
		bool regularOk = !criticOk && IsPickyRegularVisitor(v.Real);
		int bestIdx = -1;
		int bestVal = -1;
		string bestGroup = Goods.General;
		string bestStage = Freshness.Normal;
		for (int i = 0; i < v.Lines.Count; i++)
		{
			Line l = v.Lines[i];
			if (!IsQualifyingBargainItem(l.Item, out int value, out string group, out bool isRareOrDish))
			{
				continue;
			}
			if (!BargainTriggerRules.CanTrigger(
				Today,
				s!.LastBargainDay,
				value,
				l.Item.Quality,
				group,
				isRareOrDish,
				criticOk,
				Stars,
				regularOk))
			{
				continue;
			}
			if (value > bestVal)
			{
				bestVal = value;
				bestIdx = i;
				bestGroup = group;
				bestStage = l.Stage;
			}
		}
		if (bestIdx < 0)
		{
			return;
		}
		Line targetLine = v.Lines[bestIdx];
		if (targetLine.Item.Stack > 1)
		{
			PutBackExcessUnits(targetLine);
			MartShelves.RefreshDisplay(v.Shop);
		}
		SObject obj = targetLine.Item;
		bool isStolen = obj.modData.TryGetValue("StardewThief/IsStolen", out string? st) && st == "true";
		BargainCustomerKind kind = criticOk ? BargainCustomerKind.GourmetCritic : BargainCustomerKind.PickyRegular;
		if (string.IsNullOrWhiteSpace(v.CustomerTitle))
		{
			v.CustomerTitle = criticOk
				? Tr.Get("mart.bargain.criticTitle", "外地美食家")
				: Tr.Get("mart.bargain.regularTitle", "挑剔熟客");
		}
		v.Bargain = BargainSessionState.Create(
			v.Real.Name,
			kind,
			obj.QualifiedItemId,
			obj.DisplayName,
			bestGroup,
			obj.Quality,
			FreshnessStageIndex(bestStage),
			isStolen,
			BasePrice(obj),
			targetLine.Price);
		v.BargainLineIndex = bestIdx;
		v.IsBargainReady = true;
		v.IsGourmetCritic = criticOk;
		v.MicroEmote = BargainMicroEmote.None;
	}

	private static int FreshnessStageIndex(string stage) => stage switch
	{
		Freshness.SameDay => 0,
		Freshness.Fresh => 1,
		Freshness.Normal => 1,
		Freshness.Near => 2,
		Freshness.Expired => 3,
		_ => 1
	};

	private bool TryOpenPendingBargainAtCounterOrNpcCore(Vector2 tile, out BargainRequest? req)
	{
		req = null;
		if (!Context.IsWorldReady || !_config().FarmerMart)
		{
			return false;
		}
		Visit? matched = null;
		for (int i = 0; i < _visits.Count; i++)
		{
			Visit v = _visits[i];
			if (!v.IsBargainReady || v.Bargain == null || v.Settled || v.IsBargainActive || v.Stage is Stage.Leave or Stage.Done)
			{
				continue;
			}
			Vector2 npcTile = v.Clone.Tile;
			Vector2 bubbleTile = npcTile + new Vector2(0f, -1f);
			bool hitNpc = Vector2.Distance(tile, npcTile) <= 1.25f
				|| Vector2.Distance(tile, bubbleTile) <= 1.25f
				|| v.Clone.GetBoundingBox().Contains((int)tile.X * 64 + 32, (int)tile.Y * 64 + 32);
			bool hitCounter = (MartInterior.IsCounter((int)tile.X, (int)tile.Y) || IsRegisterAtTile(v.Shop, tile))
				&& (_queue.Count == 0 || _queue[0] == v)
				&& (!v.BargainDeferred || FirstRegularWaitingIndex() <= 0);
			if (hitNpc || hitCounter)
			{
				matched = v;
				break;
			}
		}
		if (matched == null)
		{
			return false;
		}
		req = BeginBargainRequest(matched);
		return true;
	}

	private static bool IsRegisterAtTile(GameLocation shop, Vector2 tile)
	{
		int px = (int)tile.X * 64 + 32;
		int py = (int)tile.Y * 64 + 32;
		for (int i = 0; i < shop.furniture.Count; i++)
		{
			Furniture f = shop.furniture[i];
			if (f.QualifiedItemId == MartContent.RegisterQualified && f.GetBoundingBox().Contains(px, py))
			{
				return true;
			}
		}
		return false;
	}

	private bool TryOpenBargainFromClick(Vector2 grabTile, Vector2 cursorTile, IInputHelper input, ButtonPressedEventArgs e)
	{
		BargainRequest? req = null;
		if (!TryOpenPendingBargainAtCounterOrNpcCore(grabTile, out req))
		{
			if (Vector2.Distance(Game1.player.Tile, cursorTile) > 3.5f || !TryOpenPendingBargainAtCounterOrNpcCore(cursorTile, out req))
			{
				return false;
			}
		}
		if (req == null)
		{
			return false;
		}
		input.Suppress(e.Button);
		if (!Context.IsMainPlayer)
		{
			req.Cancel();
			Hints.Hud(HostOnlyHint);
			return true;
		}
		DispatchBargainRequest(req);
		return true;
	}

	private void DispatchBargainRequest(BargainRequest req)
	{
		if (OpenBargain != null)
		{
			OpenBargain(req);
			return;
		}
		req.SettleTagPrice();
	}

	private BargainRequest BeginBargainRequest(Visit v)
	{
		BargainSessionState session = v.Bargain!;
		v.BargainDeferred = false;
		v.IsBargainActive = true;
		v.Serving = true;
		v.Clone.controller = null;
		v.Clone.Halt();
		v.Clone.faceGeneralDirection(Game1.player.getStandingPosition(), 0, false, false);

		return new BargainRequest
		{
			Customer = v.Clone,
			CustomerTitle = string.IsNullOrWhiteSpace(v.CustomerTitle)
				? (v.IsGourmetCritic ? Tr.Get("mart.bargain.criticTitle", "外地美食家") : Tr.Get("mart.bargain.regularTitle", "挑剔熟客"))
				: v.CustomerTitle,
			Session = session,
			SubmitPitch = (pitch, onRound) => SubmitBargainPitchAsync(v, session, pitch, onRound),
			AcceptOffer = () => AcceptBargainOffer(v, session),
			SettleTagPrice = () => SettleBargainAtTagPrice(v),
			Cancel = () => CancelBargainInteraction(v, session)
		};
	}

	private static void CancelAndDisposeBargainCts(Visit v)
	{
		CancellationTokenSource? prior = Interlocked.Exchange(ref v.BargainCts, null);
		if (prior == null)
		{
			return;
		}
		try
		{
			prior.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
		prior.Dispose();
	}

	private static void PutBackExcessUnits(Line targetLine)
	{
		if (targetLine.Item.Stack <= 1)
		{
			return;
		}
		SObject extra = (SObject)targetLine.Item.getOne();
		foreach (KeyValuePair<string, string> kv in targetLine.Item.modData.Pairs)
		{
			extra.modData[kv.Key] = kv.Value;
		}
		extra.Stack = targetLine.Item.Stack - 1;
		targetLine.Item.Stack = 1;
		PutBack(new Line
		{
			Shelf = targetLine.Shelf,
			Item = extra,
			Price = targetLine.Price,
			Stage = targetLine.Stage,
			WrongTemp = targetLine.WrongTemp
		});
	}

	private void SubmitBargainPitchAsync(Visit v, BargainSessionState session, string pitch, Action<BargainRoundEntry> onRound)
	{
		if (v.Settled || v.Stage == Stage.Done || !v.IsBargainActive || v.Bargain != session || session.Status != BargainStatus.Active)
		{
			BargainRoundEntry latest = session.Rounds.LastOrDefault() ?? new BargainRoundEntry
			{
				Round = session.Round,
				OfferGold = session.CurrentOfferGold,
				MicroEmote = session.MicroEmote
			};
			onRound?.Invoke(latest);
			return;
		}

		CancelAndDisposeBargainCts(v);
		int epoch = ++v.BargainEpoch;

		string cleanPitch = pitch ?? "";
		BargainGuardrailResult guard = BargainRules.EvaluateGuardrails(cleanPitch, session.FreshnessStage, session.IsStolen);
		if (guard.Triggered || !Context.IsWorldReady || !_config().AiOn || Ai is not IAiSender ai)
		{
			BargainRoundEntry entry = ApplyBargainRound(v, session, null, cleanPitch, epoch);
			onRound?.Invoke(entry);
			return;
		}

		string lang = Language?.Invoke() ?? "中文";
		string persona = Persona?.Invoke(session.NpcName) ?? "";
		string sys = $"Reply in {lang}.\n{persona}\n\n{BargainRules.BuildPrompt(session, cleanPitch)}";
		string user = "Score this round and reply ONLY with compact JSON.";
		CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
		v.BargainCts = cts;
		CancellationToken token = cts.Token;
		Task.Run(async () =>
		{
			string? rawText = null;
			try
			{
				AiResult res = await ai.SendAsync(new ChatRequest("store_bargain", sys, user, 260, 0.45), token).ConfigureAwait(false);
				if (res.Ok)
				{
					rawText = res.Text;
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex)
			{
				_log.Debug("议价 AI 回复没生成：" + ex.Message);
			}
			finally
			{
				if (Interlocked.CompareExchange(ref v.BargainCts, null, cts) == cts)
				{
					cts.Dispose();
				}
			}
			MainThread.Run(() =>
			{
				if (!Context.IsWorldReady || v.Stage == Stage.Done || v.Settled || !v.IsBargainActive || v.Bargain != session || v.BargainEpoch != epoch)
				{
					return;
				}
				BargainRoundEntry entry = ApplyBargainRound(v, session, rawText, cleanPitch, epoch);
				onRound?.Invoke(entry);
			});
		});
	}

	private BargainRoundEntry ApplyBargainRound(Visit v, BargainSessionState session, string? rawJson, string pitch, int epoch)
	{
		if (!Context.IsWorldReady || v.Stage == Stage.Done || v.Settled || !v.IsBargainActive || v.Bargain != session || v.BargainEpoch != epoch)
		{
			return session.Rounds.LastOrDefault() ?? new BargainRoundEntry
			{
				Round = session.Round,
				OfferGold = session.CurrentOfferGold,
				MicroEmote = session.MicroEmote
			};
		}
		BargainRoundEntry entry = BargainRules.ParseAiOrFallback(rawJson, session, pitch);
		v.MicroEmote = entry.MicroEmote;
		if (entry.MicroEmote is BargainMicroEmote.GoldStarEyes or BargainMicroEmote.SlamCrown)
		{
			int count = entry.MicroEmote == BargainMicroEmote.SlamCrown ? 14 : 8;
			OnBargainTastingSparkles?.Invoke(v.Clone.Position + new Vector2(32f, -48f), count);
		}
		if (session.Status == BargainStatus.ExposedStolen)
		{
			HandleBargainExposedStolen(v, session);
		}
		else if (session.Status == BargainStatus.WalkedAway)
		{
			HandleBargainWalkedAway(v, session);
		}
		return entry;
	}

	private void AcceptBargainOffer(Visit v, BargainSessionState session)
	{
		if (v.Settled || v.Stage == Stage.Done)
		{
			v.IsBargainActive = false;
			v.Serving = false;
			return;
		}
		if (session.Status == BargainStatus.ExposedStolen)
		{
			HandleBargainExposedStolen(v, session);
			return;
		}
		if (session.Status == BargainStatus.WalkedAway)
		{
			HandleBargainWalkedAway(v, session);
			return;
		}
		if (session.Status == BargainStatus.Active)
		{
			session.Status = session.Satisfaction >= session.GreatSuccessThreshold
				? BargainStatus.GreatSuccess
				: BargainStatus.DealClosed;
		}
		FinalizeBargainDeal(v, session);
	}

	private void SettleBargainAtTagPrice(Visit v)
	{
		if (v.Settled || v.Stage == Stage.Done)
		{
			v.IsBargainActive = false;
			v.Serving = false;
			return;
		}
		v.BargainEpoch++;
		CancelAndDisposeBargainCts(v);
		v.IsBargainActive = false;
		v.IsBargainReady = false;
		v.BargainDeferred = false;
		v.Serving = false;
		if (State is MartState s)
		{
			s.LastBargainDay = Today;
			Dirty();
		}
		Pay(v, checkout: 0, tip: 0);
	}

	private void CancelBargainInteraction(Visit v, BargainSessionState session)
	{
		v.BargainEpoch++;
		CancelAndDisposeBargainCts(v);
		v.IsBargainActive = false;
		v.Serving = false;
		if (v.Settled || v.Stage == Stage.Done)
		{
			return;
		}
		if (session.Status is BargainStatus.DealClosed or BargainStatus.GreatSuccess)
		{
			FinalizeBargainDeal(v, session);
		}
		else if (session.Status == BargainStatus.ExposedStolen)
		{
			HandleBargainExposedStolen(v, session);
		}
		else if (session.Status == BargainStatus.WalkedAway)
		{
			HandleBargainWalkedAway(v, session);
		}
		else
		{
			v.BargainDeferred = true;
			if (_queue.Contains(v))
			{
				Reposition();
				if (v.Stage == Stage.ToQueue && !v.Arrived && v.Clone.controller == null)
				{
					Point target = v.Spot.X >= 0 && v.Spot.Y >= 0 ? v.Spot : MartInterior.Queue[0];
					v.Spot = target;
					if (!Walk(v, target, 0))
					{
						v.Clone.setTileLocation(target.ToVector2());
						v.Arrived = true;
					}
				}
			}
		}
	}

	private void HandleBargainExposedStolen(Visit v, BargainSessionState session)
	{
		if (v.Settled || v.Stage == Stage.Done)
		{
			return;
		}
		v.BargainEpoch++;
		CancelAndDisposeBargainCts(v);
		v.Settled = true;
		v.IsBargainActive = false;
		v.IsBargainReady = false;
		v.BargainDeferred = false;
		v.Serving = false;

		MartState? s = State;
		if (s != null)
		{
			s.LastBargainDay = Today;
			Dirty();
		}

		Line? targetLine = v.BargainLineIndex >= 0 && v.BargainLineIndex < v.Lines.Count
			? v.Lines[v.BargainLineIndex]
			: v.Lines.FirstOrDefault();

		if (targetLine != null && s != null)
		{
			SObject sold = targetLine.Item;
			StoreSale sale = new StoreSale
			{
				Source = StoreSale.Ours,
				TxId = $"{Today}-{s.NextTx++}",
				Buyer = v.Real.Name,
				ItemId = sold.QualifiedItemId,
				ItemName = sold.DisplayName,
				Qty = sold.Stack,
				Quality = sold.Quality,
				UnitPrice = 0,
				MarketPrice = BasePrice(sold),
				Stolen = true,
				StolenFrom = sold.modData.TryGetValue("StardewThief/StolenFrom", out string? from) ? from : "",
				StolenDay = sold.modData.TryGetValue("StardewThief/StolenDay", out string? sd) && int.TryParse(sd, out int d) ? d : 0,
				Reclaimed = true,
				Day = Today,
				Time = Game1.timeOfDay
			};
			Sales.Record(sale);
			if (Consequences != null)
			{
				Caught(sale, v.Real, v.Clone);
			}
			else
			{
				Repute(-20);
				Witness?.Invoke(new Observation(
					"fenced_goods",
					Game1.player.Name,
					v.Real.Name,
					v.Shop.NameOrUniqueName,
					Tr.Get("mart.bargain.stolenWitness", "{{name}}在议价时当场认出「{{item}}」是来路不明的赃物。", ("name", Display(v.Real.Name)), ("item", sold.DisplayName)),
					v.Clone.Tile));
			}
		}

		for (int i = 0; i < v.Lines.Count; i++)
		{
			if (v.Lines[i] != targetLine)
			{
				PutBack(v.Lines[i]);
			}
		}
		v.Lines.Clear();
		MartShelves.RefreshDisplay(v.Shop);
		v.Clone.doEmote(12);
		NpcSpeech.Say(v.Clone, Tr.Get("mart.bargain.guard.stolen", "这件货来路不对劲，我可不收赃物！"), 3500);
		_queue.Remove(v);
		Reposition();
		Leave(v);
	}

	private void HandleBargainWalkedAway(Visit v, BargainSessionState session)
	{
		if (v.Settled || v.Stage == Stage.Done)
		{
			return;
		}
		v.BargainEpoch++;
		CancelAndDisposeBargainCts(v);
		v.Settled = true;
		v.IsBargainActive = false;
		v.IsBargainReady = false;
		v.BargainDeferred = false;
		v.Serving = false;

		if (State is MartState s)
		{
			s.LastBargainDay = Today;
			Dirty();
		}
		for (int i = 0; i < v.Lines.Count; i++)
		{
			PutBack(v.Lines[i]);
		}
		MartShelves.RefreshDisplay(v.Shop);
		RecordVipVisit(State, v.Real.Name, 0, bought: false, speaker: v.Clone);
		WriteReview(v.Real, v.Type, v.Lines, found: false, wait: v.Queued / 60, checkout: ReviewRules.CheckoutWrong);
		AdjustMood?.Invoke(v.Real.Name, -5);
		v.Lines.Clear();
		v.Clone.doEmote(12);
		NpcSpeech.Say(v.Clone, Tr.Get("mart.bargain.walkedAway", "算了，这笔买卖谈不拢，我还是不买了。"), 3000);
		_queue.Remove(v);
		Reposition();
		Leave(v);
	}

	private void FinalizeBargainDeal(Visit v, BargainSessionState session)
	{
		if (v.Settled || v.Stage == Stage.Done || State is not MartState s)
		{
			return;
		}
		v.BargainEpoch++;
		CancelAndDisposeBargainCts(v);
		v.Settled = true;
		v.IsBargainActive = false;
		v.IsBargainReady = false;
		v.BargainDeferred = false;
		v.Serving = false;

		int offerGold = Math.Clamp(session.CurrentOfferGold, session.MinGold, session.MaxGold);
		Line? targetLine = v.BargainLineIndex >= 0 && v.BargainLineIndex < v.Lines.Count
			? v.Lines[v.BargainLineIndex]
			: v.Lines.FirstOrDefault();
		if (targetLine != null)
		{
			if (targetLine.Item.Stack > 1)
			{
				PutBackExcessUnits(targetLine);
				MartShelves.RefreshDisplay(v.Shop);
			}
			targetLine.Price = offerGold;
		}

		int earned = Settle(v.Real, v.Lines, live: true, speaker: v.Clone, tip: 0);
		WriteReview(v.Real, v.Type, v.Lines, found: true, wait: v.Queued / 60, checkout: ReviewRules.CheckoutPerfect);
		s.LastBargainDay = Today;

		if (session.Status == BargainStatus.GreatSuccess && earned > 0)
		{
			ApplyGreatSuccessRewards(v, s, session, offerGold);
		}
		Dirty();

		_queue.Remove(v);
		Reposition();
		if (Boxes?.Showing(v.Clone) == true)
		{
			v.Stage = Stage.Unbox;
			return;
		}
		Leave(v);
	}

	private void ApplyGreatSuccessRewards(Visit v, MartState s, BargainSessionState session, int soldGold)
	{
		string criticDisplay = Display(session.NpcName);
		string farmName = Game1.player?.farmName.Value?.Trim() ?? "";
		if (string.IsNullOrEmpty(farmName))
		{
			farmName = Game1.player?.Name ?? "";
		}
		string quote = !string.IsNullOrWhiteSpace(session.BestQuote)
			? session.BestQuote
			: Tr.Get("mart.bargain.defaultQuote", "真材实料，风味绝佳。");

		s.Plaques ??= new List<GourmetPlaque>();
		s.Plaques.Add(new GourmetPlaque
		{
			Id = $"{Today}-{session.NpcName}-{session.ItemId}",
			Day = Game1.dayOfMonth,
			Season = Game1.currentSeason ?? "spring",
			Year = Game1.year,
			TotalDay = Today,
			CriticName = criticDisplay,
			CustomerKind = session.CustomerKind,
			ItemName = session.ItemName,
			Group = session.Group,
			Score = session.Satisfaction,
			SoldGold = soldGold,
			Quote = quote
		});
		if (s.Plaques.Count > 24)
		{
			s.Plaques.RemoveRange(0, s.Plaques.Count - 24);
		}

		OnBargainTastingSparkles?.Invoke(v.Clone.Position + new Vector2(32f, -48f), 18);

		double trafficMult = session.CustomerKind == BargainCustomerKind.GourmetCritic
			? 2.0 + _random.NextDouble() * 0.2
			: 1.8 + _random.NextDouble() * 0.2;
		SurgeRules.Activate(s, Today + 1, session.Group, session.ItemName, trafficMult, premiumBonus: 0.15);

		string title = session.CustomerKind == BargainCustomerKind.GourmetCritic
			? Tr.Get("mart.bargain.newsTitleCritic", "{{critic}}盛赞{{farm}}小超市「{{item}}」", ("critic", criticDisplay), ("farm", farmName), ("item", session.ItemName))
			: Tr.Get("mart.bargain.newsTitleRegular", "镇上热议{{farm}}小超市「{{item}}」", ("farm", farmName), ("item", session.ItemName));
		string buzz = Tr.Get("mart.bargain.townBuzz", "明天不少镇民都要去{{farm}}小超市抢购{{group}}好货。", ("farm", farmName), ("group", MartNames.Group(session.Group)));

		s.PendingNewsColumn = new GourmetColumnRecord
		{
			Title = title,
			CriticName = criticDisplay,
			ItemName = session.ItemName,
			Group = session.Group,
			Score = session.Satisfaction,
			SoldGold = soldGold,
			PlayerQuote = quote,
			TownBuzz = buzz,
			TargetDay = Today + 1
		};

		string gossipText = Tr.Get(
			"mart.bargain.greatGossip",
			"{{critic}}在{{farmer}}的小超市以 {{gold}}g 拍板拿下「{{item}}」，赞不绝口！",
			("critic", criticDisplay),
			("farmer", Game1.player?.Name ?? ""),
			("gold", soldGold),
			("item", session.ItemName));
		Gossip?.Invoke(gossipText, new[] { session.NpcName });
		Witness?.Invoke(new Observation(
			"mart_bargain_great",
			Game1.player?.Name ?? "",
			session.NpcName,
			v.Shop.NameOrUniqueName,
			gossipText,
			v.Clone.Tile));

		Hints.Hud(Tr.Get("mart.bargain.greatHud", "议价大成功！解锁荣誉牌匾，明日将登报并掀起风潮！"), 7000);
	}

	private void OnPierreSnipeTriggered(MartState s)
	{
		AdjustPierreMetrics(s, -3, 5);
		if (s.Shares.Count > 0)
		{
			DayShare last = s.Shares[^1];
			last.Ours *= 0.75;
			last.Pierre *= 1.25;
			double total = last.Pierre + last.Joja + last.Ours;
			if (total > 0)
			{
				last.Pierre /= total;
				last.Joja /= total;
				last.Ours /= total;
			}
		}
		Dirty();
		Hints.Hud(Tr.Get("mart.bargain.surgeCollapsed", "风潮期间连续 3 次缺货导致口碑崩盘！皮埃尔趁机八折抢客！"), 8000);
		Gossip?.Invoke(
			Tr.Get("mart.bargain.surgeCollapseGossip", "{{farmer}}的小超市探店风潮却连续断货，皮埃尔趁机打出八折优惠抢回客人。", ("farmer", Game1.player?.Name ?? "")),
			new[] { "Pierre" });
	}
}
