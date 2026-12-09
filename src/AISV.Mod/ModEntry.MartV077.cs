using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.News;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using AISV.Game.Store;
using AISV.UI.Store;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Menus;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Mod;

/// <summary>v0.7.7 农夫小超市高端大单自然语言议价与美食家探店接线、世界视觉渲染、牌匾/柜台交互与调试命令。</summary>
public sealed partial class ModEntry
{
	private readonly List<OutdoorQueueEntry> _outdoorSurgeScratch = new(MartBargainVisuals.MaxOutdoorQueueDraw);

	private void InitMartV077(IModHelper helper, ConversationLog _)
	{
		WireBargainOpener();
		_mart.PublishGourmetNews = (col, season, day, year) => _news?.PublishGourmetExtra(col, season, day, year) == true;
		_mart.OnBargainTastingSparkles = (pos, count) => MartBargainVisuals.SpawnTastingSparkles(pos, count);

		helper.Events.Display.RenderedWorld += OnMartV077RenderedWorld;
		helper.Events.Input.ButtonPressed += OnMartV077ButtonPressed;
		helper.Events.Player.Warped += OnMartV077PlayerWarped;

		helper.ConsoleCommands.Add(
			"aisv_v077_seed",
			"在内存中填充 v0.7.7 高端议价与美食家探店全功能验收数据（牌匾、爆单风潮、美食家就位、周报特刊）。\n用法：aisv_v077_seed",
			(_, _) => SeedV077MartCommand());
		helper.ConsoleCommands.Add(
			"aisv_v077_bargain",
			"打开 v0.7.7 高端大单自然语言议价面板；传 seal 可直接展示红金火漆成交预览。\n用法：aisv_v077_bargain [seal]",
			(_, args) => BargainV077Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v077_emotes",
			"在农夫小超市内同时生成 4 位顾客展示全部 4 种议价微表情气泡。\n用法：aisv_v077_emotes",
			(_, _) => EmotesV077Command());

		_log.Debug("已挂载 v0.7.7 农夫小超市高端议价与美食家探店模块。");
	}

	private void ClearMartV077Visuals()
	{
		MartBargainVisuals.ClearSparkles();
		_outdoorSurgeScratch.Clear();
	}

	private void WireBargainOpener()
	{
		if (_mart == null)
		{
			return;
		}

		MartScreens.OpenBargain(_mart);
	}

	private void OnMartV077PlayerWarped(object? sender, WarpedEventArgs e)
	{
		if (!e.IsLocalPlayer || e.OldLocation == e.NewLocation)
		{
			return;
		}

		ClearMartV077Visuals();
		if (e.NewLocation?.Name == "Farm" && _config.FarmerMart)
		{
			_mart?.RefreshOutdoorSurgeSnapshots();
		}
	}

	private void OnMartV077RenderedWorld(object? sender, RenderedWorldEventArgs e)
	{
		if (!Context.IsWorldReady || !_config.FarmerMart || _saveData.Current == null || _mart == null || Game1.eventUp)
		{
			return;
		}

		GameLocation? loc = Game1.currentLocation;
		if (loc == null)
		{
			return;
		}

		double timeSeconds = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;

		if (!loc.IsOutdoors && MartService.IsShop(loc))
		{
			MartBargainVisuals.DrawGoldenPlaque(e.SpriteBatch, loc, _mart.LatestPlaque, timeSeconds);

			IReadOnlyList<CustomerVisualSnapshot> visuals = _mart.CustomerVisuals;
			for (int i = 0; i < visuals.Count; i++)
			{
				CustomerVisualSnapshot v = visuals[i];
				if (v.MicroEmote != BargainMicroEmote.None || v.IsGourmetCritic || v.IsBargainReady)
				{
					MartBargainVisuals.DrawBargainCueAndEmote(
						e.SpriteBatch,
						v.WorldPixelPos,
						v.MicroEmote,
						v.IsGourmetCritic,
						v.IsBargainReady,
						timeSeconds);
				}
			}

			float dt = (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
			MartBargainVisuals.UpdateAndDrawSparkles(e.SpriteBatch, dt);
			return;
		}

		if (loc.IsOutdoors && string.Equals(loc.Name, "Farm", StringComparison.Ordinal))
		{
			IReadOnlyList<OutdoorSurgeSnapshot> surge = _mart.OutdoorSurgeVisuals;
			if (surge.Count > 0)
			{
				_outdoorSurgeScratch.Clear();
				int count = Math.Min(surge.Count, MartBargainVisuals.MaxOutdoorQueueDraw);
				for (int i = 0; i < count; i++)
				{
					OutdoorSurgeSnapshot snap = surge[i];
					_outdoorSurgeScratch.Add(new OutdoorQueueEntry(snap.NpcName, snap.WorldPixelPos, snap.WantGroup, snap.PhaseOffset));
				}
				MartBargainVisuals.DrawOutdoorSurgeQueue(e.SpriteBatch, loc, _outdoorSurgeScratch, timeSeconds);
			}
		}
	}

	private void OnMartV077ButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		if (!Context.IsWorldReady || !Context.IsPlayerFree || !_config.FarmerMart || _saveData.Current == null || _mart == null
			|| Game1.activeClickableMenu != null || Game1.IsChatting || Game1.eventUp)
		{
			return;
		}
		if (!e.Button.IsActionButton() && !e.Button.IsUseToolButton())
		{
			return;
		}

		GameLocation? loc = Game1.currentLocation;
		if (loc == null || loc.IsOutdoors || !MartService.IsShop(loc))
		{
			return;
		}

		if (_mart.LatestPlaque is GourmetPlaque plaque && IsPlaqueClicked(loc, e))
		{
			Helper.Input.Suppress(e.Button);
			ShowPlaqueDialogue(plaque);
			return;
		}

		TryHandlePendingBargainClick(e);
	}

	private static bool IsPlaqueClicked(GameLocation shop, ButtonPressedEventArgs e)
	{
		Rectangle plaqueRect = MartBargainVisuals.GetPlaqueWorldRect(shop);
		if (plaqueRect.IsEmpty)
		{
			return false;
		}

		Vector2 anchorTile = new(plaqueRect.Center.X / 64f, plaqueRect.Bottom / 64f);
		bool isMouseButton = e.Button is SButton.MouseLeft or SButton.MouseRight;
		if (isMouseButton)
		{
			Vector2 abs = e.Cursor.AbsolutePixels;
			return plaqueRect.Contains((int)abs.X, (int)abs.Y)
				&& Vector2.Distance(Game1.player.Tile, anchorTile) <= 5.5f;
		}

		Rectangle grabRect = new((int)e.Cursor.GrabTile.X * 64, (int)e.Cursor.GrabTile.Y * 64, 64, 64);
		return plaqueRect.Intersects(grabRect);
	}

	private static void ShowPlaqueDialogue(GourmetPlaque plaque)
	{
		string title = Tr.Get("mart.plaque.dialogueTitle", "【美食家荣誉木匾】");
		string info = Tr.Get(
			"mart.plaque.info",
			"{{critic}} 探店评分 {{score}} 分 · 品鉴「{{item}}」成交 {{gold}}g",
			("critic", plaque.CriticName),
			("score", plaque.Score),
			("item", plaque.ItemName),
			("gold", plaque.SoldGold));
		string quote = string.IsNullOrWhiteSpace(plaque.Quote)
			? ""
			: Tr.Get("mart.plaque.quote", "「{{quote}}」", ("quote", plaque.Quote));
		string text = string.IsNullOrEmpty(quote)
			? $"{title}^{info}"
			: $"{title}^{info}^{quote}";

		Game1.playSound("smallSelect");
		Game1.activeClickableMenu = new DialogueBox(text);
	}

	private bool TryHandlePendingBargainClick(ButtonPressedEventArgs e)
	{
		BargainRequest? req = null;
		if (!_mart.TryOpenPendingBargainAtCounterOrNpc(e.Cursor.GrabTile, out req))
		{
			if (Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) > 4.0f
				|| !_mart.TryOpenPendingBargainAtCounterOrNpc(e.Cursor.Tile, out req))
			{
				return false;
			}
		}
		if (req == null)
		{
			return false;
		}

		Helper.Input.Suppress(e.Button);
		if (!Context.IsMainPlayer)
		{
			req.Cancel();
			Hints.Hud(Tr.Get("mart.hostOnly", "联机时仅房主可操作小超市货架与店务。"));
			return true;
		}

		OpenBargainRequest(req);
		return true;
	}

	private void OpenBargainRequest(BargainRequest req)
	{
		if (_mart.OpenBargain == null)
		{
			WireBargainOpener();
		}
		if (_mart.OpenBargain != null)
		{
			_mart.OpenBargain(req);
			return;
		}
		req.SettleTagPrice();
	}

	private void SeedV077MartCommand()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _mart == null || _news == null)
		{
			_log.Info("先进存档。");
			return;
		}

		GameLocation? shop = EnsureV077ShopAndState(out MartState? s);
		if (shop == null || s == null)
		{
			_log.Warn("[v077_seed] 未能在农场创建或访问农夫小超市。");
			return;
		}

		int today = Game1.Date.TotalDays;
		EnsureHighValueBargainStock(shop, today);

		string criticName = _npcs.Names.Display("Gus");
		string farmName = Game1.player?.farmName.Value?.Trim() is { Length: > 0 } fn ? fn : (Game1.player?.Name ?? "星露");
		const string starfruitWineName = "杨桃果酒";
		const string plaqueQuote = "橡木桶陈酿把杨桃的清冽果香锁进酒体，入口回甘悠长，堪称星露谷一绝！";

		s.Plaques ??= new List<GourmetPlaque>();
		s.Plaques.RemoveAll(p => p == null || p.Id == "v077-seed-plaque");
		s.Plaques.Add(new GourmetPlaque
		{
			Id = "v077-seed-plaque",
			Day = Game1.dayOfMonth,
			Season = Game1.currentSeason ?? "spring",
			Year = Game1.year,
			TotalDay = today,
			CriticName = criticName,
			CustomerKind = BargainCustomerKind.GourmetCritic,
			ItemName = starfruitWineName,
			Group = Goods.Artisan,
			Score = 96,
			SoldGold = 4800,
			Quote = plaqueQuote
		});

		SurgeRules.Activate(s, today, Goods.Artisan, starfruitWineName, trafficMult: 2.0, premiumBonus: 0.15);
		_mart.RefreshOutdoorSurgeSnapshots();

		bool criticReady = EnsureReadyCriticAtCheckout(shop, resetExisting: true, out _, out _);

		GourmetColumn column = new()
		{
			Title = $"美食探店特刊：{criticName}盛赞{farmName}小超市「{starfruitWineName}」",
			CriticName = criticName,
			ItemName = starfruitWineName,
			Group = Goods.Artisan,
			Score = 96,
			SoldGold = 4800,
			PlayerQuote = plaqueQuote,
			TownBuzz = $"今天不少镇民已经围在{farmName}小超市门口，准备抢购手工佳酿与特色好货。",
			Day = Game1.dayOfMonth,
			Season = Game1.currentSeason ?? "spring",
			Year = Game1.year
		};
		bool newsPublished = _news.PublishGourmetExtra(column, Game1.dayOfMonth, Game1.currentSeason ?? "spring", Game1.year);

		_saveData.Current.MarkDirty(MartState.Path);
		MartShelves.RefreshDisplay(shop);

		_log.Info($"[v077_seed] 已填充 v0.7.7 验收数据：星级={_mart.Stars:0.0}★(装潢={_mart.StarLevel}★)，牌匾={s.Plaques.Count}块，风潮={s.SurgeGroup}(x{s.SurgeTrafficMult:0.0}, +{s.SurgePremiumBonus:P0})，门外排队={_mart.OutdoorSurgeVisuals.Count}人，美食家就位={criticReady}，周报特刊={newsPublished}。");
	}

	private void BargainV077Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _mart == null)
		{
			_log.Info("先进存档。");
			return;
		}

		bool sealPreview = args.Length > 0 && string.Equals(args[0], "seal", StringComparison.OrdinalIgnoreCase);
		GameLocation? shop = EnsureV077ShopAndState(out MartState? s);
		if (shop == null || s == null)
		{
			_log.Warn("[v077_bargain] 未能在农场创建或访问农夫小超市。");
			return;
		}

		EnsureHighValueBargainStock(shop, Game1.Date.TotalDays);
		if (!EnsureReadyCriticAtCheckout(shop, resetExisting: false, out Vector2 probeTile, out Vector2 spotTile))
		{
			_log.Warn("[v077_bargain] 未能准备待议价美食家顾客。");
			return;
		}

		Vector2 counterTile = new(MartInterior.Counter.X, MartInterior.Counter.Y);
		BargainRequest? req = null;
		bool opened = (probeTile != Vector2.Zero && _mart.TryOpenPendingBargainAtCounterOrNpc(probeTile, out req))
			|| (spotTile != Vector2.Zero && _mart.TryOpenPendingBargainAtCounterOrNpc(spotTile, out req))
			|| _mart.TryOpenPendingBargainAtCounterOrNpc(counterTile, out req);
		if (!opened || req == null)
		{
			if (EnsureReadyCriticAtCheckout(shop, resetExisting: true, out probeTile, out spotTile))
			{
				_ = (probeTile != Vector2.Zero && _mart.TryOpenPendingBargainAtCounterOrNpc(probeTile, out req))
					|| (spotTile != Vector2.Zero && _mart.TryOpenPendingBargainAtCounterOrNpc(spotTile, out req))
					|| _mart.TryOpenPendingBargainAtCounterOrNpc(counterTile, out req);
			}
		}
		if (req == null)
		{
			_log.Warn("[v077_bargain] 未在柜台找到待议价会话。");
			return;
		}

		(string seedPitch, string seedQuote) = BuildBargainSeedTexts(req.Session);
		if (sealPreview && req.Session.Rounds.Count == 0)
		{
			BargainRules.ParseAiOrFallback(null, req.Session, seedPitch);
		}

		OpenBargainRequest(req);

		if (sealPreview && Game1.activeClickableMenu is BargainMenu bargainMenu)
		{
			bargainMenu.TriggerDealSealPreviewForTest(seedQuote);
		}

		_log.Info($"[v077_bargain] 已打开议价面板（seal={sealPreview}）：顾客={req.CustomerTitle}({req.Session.NpcName})，货品={req.Session.ItemName}，当前报价={req.Session.CurrentOfferGold}g，满意度={req.Session.Satisfaction}。");
	}

	private void EmotesV077Command()
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _mart == null)
		{
			_log.Info("先进存档。");
			return;
		}

		GameLocation? shop = EnsureV077ShopAndState(out MartState? _);
		if (shop == null)
		{
			_log.Warn("[v077_emotes] 找不到或无法创建农夫小超市。");
			return;
		}

		_mart.CleanupVisits();

		Type martType = typeof(MartService);
		const BindingFlags PrivateInst = BindingFlags.Instance | BindingFlags.NonPublic;
		MethodInfo? startVisit = martType.GetMethod("StartVisit", PrivateInst);
		MethodInfo? refreshSnapshots = martType.GetMethod("RefreshVisualSnapshots", PrivateInst);
		FieldInfo? visitsField = martType.GetField("_visits", PrivateInst);
		Type? visitType = martType.GetNestedType("Visit", PrivateInst);
		Type? stageType = martType.GetNestedType("Stage", PrivateInst);

		if (startVisit == null || refreshSnapshots == null || visitsField == null || visitType == null || stageType == null
			|| visitsField.GetValue(_mart) is not IList visitsList)
		{
			_log.Warn("[v077_emotes] MartService 内部访客结构不可用。");
			return;
		}

		List<NPC> pool = new(16);
		string[] preferred = { "Gus", "Elliott", "Haley", "Abigail", "Leah", "Emily", "Penny", "Harvey" };
		foreach (string name in preferred)
		{
			if (Game1.getCharacterFromName(name) is NPC npc && !npc.IsInvisible && !NpcBusy.Is(npc.Name))
			{
				pool.Add(npc);
			}
		}
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc.CanSocialize && !npc.IsInvisible && !Kids.IsChild(npc) && _npcs.IsEnabled(npc)
				&& npc.Name != "Pierre" && npc.Name != "Morris" && !FarAwayCrowdNpcs.Contains(npc.Name)
				&& !NpcBusy.Is(npc.Name) && !pool.Contains(npc))
			{
				pool.Add(npc);
			}
		}

		for (int i = 0; i < pool.Count && visitsList.Count < 4; i++)
		{
			startVisit.Invoke(_mart, new object[] { pool[i], shop });
		}

		if (visitsList.Count < 4)
		{
			_log.Warn($"[v077_emotes] 仅生成 {visitsList.Count} 位顾客，不足 4 位。");
			return;
		}

		object stageBrowse = Enum.Parse(stageType, "Browse");
		FieldInfo? fReal = visitType.GetField("Real");
		FieldInfo? fClone = visitType.GetField("Clone");
		FieldInfo? fStage = visitType.GetField("Stage");
		FieldInfo? fArrived = visitType.GetField("Arrived");
		FieldInfo? fWait = visitType.GetField("Wait");
		FieldInfo? fWantGroup = visitType.GetField("WantGroup");
		FieldInfo? fIsStockout = visitType.GetField("IsStockout");
		FieldInfo? fStockoutTicks = visitType.GetField("StockoutTicksLeft");
		FieldInfo? fMicroEmote = visitType.GetField("MicroEmote");
		FieldInfo? fIsBargainReady = visitType.GetField("IsBargainReady");
		FieldInfo? fIsGourmetCritic = visitType.GetField("IsGourmetCritic");
		FieldInfo? fCustomerTitle = visitType.GetField("CustomerTitle");

		Vector2[] spots =
		{
			new(4, 7),
			new(8, 6),
			new(7, 10),
			new(11, 11)
		};
		BargainMicroEmote[] emotes =
		{
			BargainMicroEmote.FrownLines,
			BargainMicroEmote.GoldStarEyes,
			BargainMicroEmote.SlamCrown,
			BargainMicroEmote.VeinLightning
		};

		for (int i = 0; i < 4 && i < visitsList.Count; i++)
		{
			object? v = visitsList[i];
			if (v == null || fClone?.GetValue(v) is not NPC clone)
			{
				continue;
			}

			clone.controller = null;
			clone.setTileLocation(spots[i]);
			clone.faceDirection(2);
			ClearCrowdNpcSpeechAndEmote(clone);

			fStage?.SetValue(v, stageBrowse);
			fArrived?.SetValue(v, true);
			fWait?.SetValue(v, 60000);
			fWantGroup?.SetValue(v, "");
			fIsStockout?.SetValue(v, false);
			fStockoutTicks?.SetValue(v, 0);
			fMicroEmote?.SetValue(v, emotes[i]);
			fIsBargainReady?.SetValue(v, true);
			fIsGourmetCritic?.SetValue(v, i == 2);
			if (i != 2)
			{
				if (fReal?.GetValue(v) is NPC real)
				{
					clone.displayName = _npcs.Names.Display(real.Name);
				}
				fCustomerTitle?.SetValue(v, "");
			}
		}

		HeadBubbles.Clear();
		foreach (NPC ch in shop.characters)
		{
			ClearCrowdNpcSpeechAndEmote(ch);
		}

		refreshSnapshots.Invoke(_mart, null);
		if (Game1.currentLocation == shop)
		{
			MartShelves.RefreshDisplay(shop);
		}

		_log.Info($"[v077_emotes] 已生成 4 位展示全部微表情的顾客（FrownLines / GoldStarEyes / SlamCrown / VeinLightning），视觉快照={_mart.CustomerVisuals.Count}。");
	}

	private GameLocation? EnsureV077ShopAndState(out MartState? state)
	{
		state = null;
		GameLocation? shop = EnsureMartShopForTest();
		if (shop == null || _mart.State is not MartState s)
		{
			return null;
		}

		int today = Game1.Date.TotalDays;
		MartState.Tidy(s);
		s.ClosedUntil = -1;
		s.ArrestPending = false;
		s.BoycottUntil = -1;
		s.DecorStarOverride = 5;
		s.Reputation = Math.Max(s.Reputation, 85);
		s.Xp = Math.Max(s.Xp, 6400);

		if (s.Reviews.Count == 0 || ReviewRules.Average(s.Reviews) < 4.2)
		{
			s.Reviews.Add(new Review { Day = today, Time = 1100, Npc = "Gus", Stars = 5, Reason = "fresh", Text = "精品手工货色俱全，店面布置讲究。", Items = "果酒" });
			s.Reviews.Add(new Review { Day = today, Time = 1230, Npc = "Elliott", Stars = 5, Reason = "cozy", Text = "灯光与陈设典雅，令人流连。", Items = "果酒" });
			s.Reviews.Add(new Review { Day = today, Time = 1400, Npc = "Haley", Stars = 5, Reason = "fresh", Text = "货品成色极佳，十分满意。", Items = "草莓" });
		}

		if (!_mart.IsOpen(Game1.timeOfDay) || Game1.timeOfDay < _mart.OpenAt || Game1.timeOfDay >= _mart.CloseAt - 100)
		{
			int minOpen = Math.Clamp(_mart.OpenAt, 600, 2400);
			int maxSafe = Math.Clamp(Math.Max(minOpen, _mart.CloseAt - 100), minOpen, 2400);
			Game1.timeOfDay = Math.Clamp(minOpen + 100, minOpen, maxSafe);
		}

		state = s;
		return shop;
	}

	private static void EnsureHighValueBargainStock(GameLocation shop, int today)
	{
		List<Furniture> shelves = MartService.Shelves(shop).ToList();
		if (shelves.Count == 0)
		{
			return;
		}

		foreach (Furniture shelf in shelves)
		{
			Inventory slots = MartShelves.Slots(shelf);
			for (int i = 0; i < slots.Count; i++)
			{
				if (slots[i] is SObject o && o.Stack > 0 && !MartShelves.IsLocked(o)
					&& MartService.BasePrice(o) >= 1000
					&& (o.QualifiedItemId == "(O)74" || (o.Quality >= 4 && MartShelves.Group(o) == Goods.Artisan)))
				{
					return;
				}
			}
		}

		Furniture targetShelf = shelves.FirstOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Cabinet.Id)
			?? shelves.FirstOrDefault(f => MartShelves.Kind(f)?.Id == ShelfKinds.Shelf.Id)
			?? shelves[0];

		if (ItemRegistry.Create("(O)348", 1, allowNull: true) is SObject wine)
		{
			wine.Quality = 4;
			wine.Price = Math.Max(wine.Price, 750);
			wine.modData[MartShelves.StockedKey] = today.ToString();
			MartShelves.SetPercent(wine, 100);
			int added = MartShelves.Add(targetShelf, wine, 1, Origins.Farm);
			if (added <= 0)
			{
				Inventory slots = MartShelves.Slots(targetShelf);
				if (slots.Count > 0 && (slots[0] == null || !MartShelves.IsLocked(slots[0])))
				{
					MartShelves.Tag(wine, Origins.Farm);
					slots[0] = wine;
				}
			}
		}

		if (ItemRegistry.Create("(O)74", 1, allowNull: true) is SObject shard)
		{
			shard.modData[MartShelves.StockedKey] = today.ToString();
			MartShelves.SetPercent(shard, 100);
			MartShelves.Add(targetShelf, shard, 1, Origins.Farm);
		}
	}

	private static (string Pitch, string Quote) BuildBargainSeedTexts(BargainSessionState session)
	{
		string itemName = string.IsNullOrWhiteSpace(session.ItemName) ? "农场珍品" : session.ItemName;
		bool isPrismaticOrMineral = session.ItemId == "(O)74" || session.Group == Goods.Mineral;
		bool isWineOrArtisan = session.ItemId == "(O)348" || session.Group == Goods.Artisan;

		if (isPrismaticOrMineral)
		{
			return (
				$"这枚{itemName}采自矿洞深处，通体虹彩流光、成色纯净无瑕，诚意请您品鉴指教！",
				$"{itemName}流光溢彩、纯净透亮，实乃星露谷难得一见的珍品！");
		}
		if (isWineOrArtisan)
		{
			return (
				$"这瓶{itemName}是农场古法木桶陈酿的手工佳酿，今早刚从恒温窖藏取出，风味浓郁回甘，诚意请您品鉴指教！",
				$"木桶陈酿把{itemName}的清冽风味锁进其中，入口回甘悠长，堪称星露谷一绝！");
		}
		return (
			$"这件{itemName}是农场精挑细选的压箱好货，品相上乘、风味饱满，诚意请您品鉴指教！",
			$"{itemName}成色出众、诚意十足，实在令人难忘！");
	}

	private bool EnsureReadyCriticAtCheckout(GameLocation shop, bool resetExisting, out Vector2 probeTile, out Vector2 spotTile)
	{
		probeTile = Vector2.Zero;
		spotTile = Vector2.Zero;

		Type martType = typeof(MartService);
		const BindingFlags PrivateInst = BindingFlags.Instance | BindingFlags.NonPublic;
		FieldInfo? visitsField = martType.GetField("_visits", PrivateInst);
		Type? visitType = martType.GetNestedType("Visit", PrivateInst);
		Type? stageType = martType.GetNestedType("Stage", PrivateInst);
		MethodInfo? takeLine = martType.GetMethod("TakeLine", PrivateInst);
		MethodInfo? tryInitBargain = martType.GetMethod("TryInitBargainSessionForVisit", PrivateInst);
		MethodInfo? joinQueue = martType.GetMethod("JoinQueue", PrivateInst);
		MethodInfo? refreshSnapshots = martType.GetMethod("RefreshVisualSnapshots", PrivateInst);

		if (visitsField?.GetValue(_mart) is not IList visitsList || visitType == null || stageType == null
			|| takeLine == null || tryInitBargain == null || joinQueue == null || refreshSnapshots == null)
		{
			return false;
		}

		FieldInfo? fClone = visitType.GetField("Clone");
		FieldInfo? fPicks = visitType.GetField("Picks");
		FieldInfo? fLines = visitType.GetField("Lines");
		FieldInfo? fStage = visitType.GetField("Stage");
		FieldInfo? fArrived = visitType.GetField("Arrived");
		FieldInfo? fQueued = visitType.GetField("Queued");
		FieldInfo? fServing = visitType.GetField("Serving");
		FieldInfo? fSpot = visitType.GetField("Spot");
		FieldInfo? fBargain = visitType.GetField("Bargain");
		FieldInfo? fIsBargainReady = visitType.GetField("IsBargainReady");
		FieldInfo? fIsBargainActive = visitType.GetField("IsBargainActive");
		FieldInfo? fIsGourmetCritic = visitType.GetField("IsGourmetCritic");
		FieldInfo? fSettled = visitType.GetField("Settled");
		object stageWaiting = Enum.Parse(stageType, "Waiting");

		if (resetExisting)
		{
			_mart.CleanupVisits();
		}
		else
		{
			for (int i = 0; i < visitsList.Count; i++)
			{
				object? v = visitsList[i];
				if (v != null
					&& fIsBargainReady?.GetValue(v) is true
					&& fBargain?.GetValue(v) is BargainSessionState existingSession
					&& existingSession.Status == BargainStatus.Active
					&& fSettled?.GetValue(v) is false)
				{
					AdvanceVisitToCheckout(v, shop, stageWaiting, fClone, fPicks, fLines, fStage, fArrived, fQueued, fServing, fSpot, fBargain, fIsBargainReady, fIsBargainActive, takeLine, tryInitBargain, joinQueue, out probeTile, out spotTile);
					refreshSnapshots.Invoke(_mart, null);
					return true;
				}
			}
		}

		if (_mart.State is MartState s)
		{
			s.LastBargainDay = -1;
		}

		if (!_mart.TryStartBargainVisit(null, true))
		{
			_mart.CleanupVisits();
			if (!_mart.TryStartBargainVisit(null, true))
			{
				return false;
			}
		}

		object? targetVisit = null;
		for (int i = visitsList.Count - 1; i >= 0; i--)
		{
			object? v = visitsList[i];
			if (v != null && fIsGourmetCritic?.GetValue(v) is true)
			{
				targetVisit = v;
				break;
			}
		}
		targetVisit ??= visitsList.Count > 0 ? visitsList[visitsList.Count - 1] : null;
		if (targetVisit == null)
		{
			return false;
		}

		AdvanceVisitToCheckout(targetVisit, shop, stageWaiting, fClone, fPicks, fLines, fStage, fArrived, fQueued, fServing, fSpot, fBargain, fIsBargainReady, fIsBargainActive, takeLine, tryInitBargain, joinQueue, out probeTile, out spotTile);
		refreshSnapshots.Invoke(_mart, null);
		return fIsBargainReady?.GetValue(targetVisit) is true && fBargain?.GetValue(targetVisit) != null;
	}

	private void AdvanceVisitToCheckout(
		object visit,
		GameLocation shop,
		object stageWaiting,
		FieldInfo? fClone,
		FieldInfo? fPicks,
		FieldInfo? fLines,
		FieldInfo? fStage,
		FieldInfo? fArrived,
		FieldInfo? fQueued,
		FieldInfo? fServing,
		FieldInfo? fSpot,
		FieldInfo? fBargain,
		FieldInfo? fIsBargainReady,
		FieldInfo? fIsBargainActive,
		MethodInfo takeLine,
		MethodInfo tryInitBargain,
		MethodInfo joinQueue,
		out Vector2 probeTile,
		out Vector2 spotTile)
	{
		probeTile = Vector2.Zero;
		spotTile = Vector2.Zero;
		if (fLines?.GetValue(visit) is List<Line> lines && lines.Count == 0 && fPicks?.GetValue(visit) is List<Pick> picks)
		{
			for (int i = 0; i < picks.Count; i++)
			{
				if (takeLine.Invoke(_mart, new object[] { picks[i] }) is Line taken)
				{
					lines.Add(taken);
				}
			}
			if (lines.Count == 0 && MartService.Shelves(shop).FirstOrDefault() is Furniture shelf
				&& ItemRegistry.Create("(O)348", 1, allowNull: true) is SObject fallbackWine)
			{
				fallbackWine.Quality = 4;
				fallbackWine.Price = Math.Max(fallbackWine.Price, 750);
				lines.Add(new Line
				{
					Shelf = shelf,
					Item = fallbackWine,
					Price = MartService.BasePrice(fallbackWine),
					Stage = Freshness.Fresh
				});
			}
		}

		if (fBargain?.GetValue(visit) == null)
		{
			tryInitBargain.Invoke(_mart, new[] { visit });
		}

		joinQueue.Invoke(_mart, new[] { visit });
		if (fClone?.GetValue(visit) is NPC clone)
		{
			Point spot = fSpot?.GetValue(visit) is Point p && p != Point.Zero ? p : MartInterior.Queue[0];
			spotTile = spot.ToVector2();
			clone.controller = null;
			clone.setTileLocation(spotTile);
			clone.faceDirection(0);
			ClearCrowdNpcSpeechAndEmote(clone);
			probeTile = clone.Tile;
		}

		fArrived?.SetValue(visit, true);
		fStage?.SetValue(visit, stageWaiting);
		fQueued?.SetValue(visit, 15);
		fServing?.SetValue(visit, false);
		fIsBargainActive?.SetValue(visit, false);
		if (fBargain?.GetValue(visit) != null)
		{
			fIsBargainReady?.SetValue(visit, true);
		}
	}
}
