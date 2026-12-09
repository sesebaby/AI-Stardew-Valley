using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Consequences;
using AISV.Core.Persona;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Consequences;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Buildings;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>一键智能补货汇总报告。</summary>
public sealed record RestockReport(int Placed, int ShelvesTouched, int SkippedLocked);

/// <summary>零分配渲染层顾客状态快照（供世界绘制阶段只读消费）。</summary>
public readonly record struct CustomerVisualSnapshot(
	string NpcName,
	Vector2 WorldPixelPos,
	string WantGroup,
	bool IsStockout,
	int StockoutTicksLeft,
	bool ShowQueueHourglass,
	BargainMicroEmote MicroEmote = BargainMicroEmote.None,
	bool IsGourmetCritic = false,
	bool IsBargainReady = false);

/// <summary>零分配户外探店风潮排队村民快照（仅 SurgeRules 激活时填充）。</summary>
public readonly record struct OutdoorSurgeSnapshot(
	string NpcName,
	Vector2 WorldPixelPos,
	string WantGroup,
	double PhaseOffset);

/// <summary>
/// 农夫小超市经营深度：VIP 熟客与三源每周心愿单、季节大促、雇员四维成长与职场事件、
/// 皮埃尔商战四结局与周中谈判、四种智能补货、缺货记录与零分配渲染快照。
/// </summary>
public sealed partial class MartService
{
	public const string ShelfLockKey = "aisv.mart.locked";

	private const string PierreNegotiateDayKey = "AIStardewValley.Core/PierreNegotiateDay";

	private const int StockoutVisualTicks = 300;

	private readonly List<CustomerVisualSnapshot> _visualSnapshots = new List<CustomerVisualSnapshot>(8);

	private readonly List<OutdoorSurgeSnapshot> _outdoorSurgeSnapshots = new List<OutdoorSurgeSnapshot>(6);

	private readonly List<string> _surgePoolCache = new List<string>(24);

	private int _surgePoolDay = -1;

	private int _surgePoolTick = -1000;

	private static readonly string[] SurgeCrowdNpcs = { "Abigail", "Haley", "Sam", "Sebastian", "Leah", "Penny", "Maru", "Elliott" };

	private static readonly Point[] OutdoorSurgeOffsets =
	{
		new Point(-1, 0),
		new Point(1, 0),
		new Point(-2, 2),
		new Point(0, 2),
		new Point(2, 2),
		new Point(3, 0),
		new Point(-3, 0),
		new Point(0, 0),
		new Point(-3, 2),
		new Point(3, 2),
		new Point(-2, 4),
		new Point(0, 4),
		new Point(2, 4)
	};

	/// <summary>可选记忆来源注入：由 ModEntry 接入玩家聊天记忆推导出的偏好货类。</summary>
	public Func<string, IReadOnlyList<string>>? MemoryWishlistSource { get; set; }

	/// <summary>供世界渲染层每帧零分配读取的在店顾客视觉状态。</summary>
	public IReadOnlyList<CustomerVisualSnapshot> CustomerVisuals => _visualSnapshots;

	/// <summary>供户外农场渲染层读取的探店风潮门口排队快照。</summary>
	public IReadOnlyList<OutdoorSurgeSnapshot> OutdoorSurgeVisuals => _outdoorSurgeSnapshots;

	/// <summary>最近一块美食家探店大成功荣誉牌匾。</summary>
	public GourmetPlaque? LatestPlaque => State is MartState s && s.Plaques is { Count: > 0 } ? s.Plaques[^1] : null;

	public bool TryOpenPendingBargainAtCounterOrNpc(Vector2 tile, out BargainRequest? req)
		=> TryOpenPendingBargainAtCounterOrNpcCore(tile, out req);

	/// <summary>当前排队结账人数。</summary>
	public int ActiveQueueCount => _queue.Count;

	/// <summary>当前店铺整星等级（1～5；受装潢星级覆盖值影响）。</summary>
	public int StarLevel
	{
		get
		{
			if (State is MartState s && s.DecorStarOverride > 0)
			{
				return Math.Clamp(s.DecorStarOverride, 1, 5);
			}
			return Math.Clamp((int)Math.Round(Stars, MidpointRounding.AwayFromZero), 1, 5);
		}
	}

	public int CurrentStarRating() => StarLevel;

	// ---------------- VIP 熟客与三源每周心愿单 ----------------

	public IReadOnlyList<VipProfile> GetVipProfiles()
	{
		if (State is not MartState s)
		{
			return Array.Empty<VipProfile>();
		}
		MartState.Tidy(s);
		return s.Vips.Values
			.OrderByDescending(v => (int)MartVipRules.TierOf(v))
			.ThenByDescending(v => v.Visits)
			.ThenByDescending(v => v.TotalSpent)
			.ToList();
	}

	public VipProfile? GetVipProfile(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc) || State is not MartState s)
		{
			return null;
		}
		MartState.Tidy(s);
		return s.Vips.TryGetValue(npc, out VipProfile? profile) ? profile : null;
	}

	public VipTier TierOf(string npc) => MartVipRules.TierOf(GetVipProfile(npc));

	private VipProfile EnsureVipProfile(MartState s, string npc)
	{
		MartState.Tidy(s);
		if (!s.Vips.TryGetValue(npc, out VipProfile? profile) || profile == null)
		{
			profile = new VipProfile { Npc = npc };
			s.Vips[npc] = profile;
		}
		int week = Today / 7;
		if (profile.ListWeek != week || profile.Wishlist.Count == 0)
		{
			List<string> personaGroups = BuildPersonaWishlistGroups(npc);
			List<string> memoryGroups = BuildMemoryWishlistGroups(npc);
			profile.Wishlist = MartVipRules.BuildWeeklyList(
				npc,
				Game1.currentSeason,
				Game1.isRaining,
				personaGroups,
				memoryGroups,
				week,
				Game1.uniqueIDForThisGame);
			profile.ListWeek = week;
			Dirty();
		}
		return profile;
	}

	private static List<string> BuildPersonaWishlistGroups(string npc)
	{
		List<string> groups = new List<string>();
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void AddGroup(string group)
		{
			if (!string.IsNullOrWhiteSpace(group) && group != Goods.General && seen.Add(group))
			{
				groups.Add(group);
			}
		}

		if (Archetypes.Habits.TryGetValue(npc, out string? archId))
		{
			foreach (string g in Archetypes.Get(archId).Groups)
			{
				AddGroup(g);
			}
		}

		if (Game1.NPCGiftTastes != null && Game1.NPCGiftTastes.TryGetValue(npc, out string? raw) && !string.IsNullOrWhiteSpace(raw))
		{
			string[] parts = raw.Split('/');
			foreach (int field in new[] { 1, 3 })
			{
				if (field >= parts.Length)
				{
					continue;
				}
				foreach (string token in parts[field].Split(' ', StringSplitOptions.RemoveEmptyEntries))
				{
					if (int.TryParse(token, out int cat) && cat < 0)
					{
						AddGroup(Goods.Of(cat));
					}
					else if (ItemRegistry.Create(token, allowNull: true) is SObject obj)
					{
						AddGroup(MartShelves.Group(obj));
					}
				}
			}
		}
		return groups;
	}

	private List<string> BuildMemoryWishlistGroups(string npc)
	{
		List<string> groups = new List<string>();
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void AddGroup(string group)
		{
			if (!string.IsNullOrWhiteSpace(group) && group != Goods.General && seen.Add(group))
			{
				groups.Add(group);
			}
		}

		if (MemoryWishlistSource?.Invoke(npc) is IReadOnlyList<string> injected)
		{
			foreach (string g in injected)
			{
				AddGroup(g);
			}
		}

		foreach (StoreSale sale in Sales.By(npc, Today, 28).Where(x => !x.Reclaimed))
		{
			if (ItemRegistry.Create(sale.ItemId, allowNull: true) is SObject obj)
			{
				AddGroup(MartShelves.Group(obj));
			}
		}
		return groups;
	}

	private void RecordVipVisit(MartState? s, string npc, int spent, bool bought, NPC? speaker)
	{
		if (s == null || string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		VipProfile profile = EnsureVipProfile(s, npc);
		MartVipRules.RecordVisit(profile, Today, spent, bought, out bool referralGossip, out bool missComplaint);
		Dirty();
		if (referralGossip)
		{
			Gossip?.Invoke(
				Tr.Get("mart.vip.referralGossip", "{{name}}逢人就夸{{farmer}}的小超市货全实在，已经成常客了。", ("name", Display(npc)), ("farmer", Game1.player.Name)),
				new[] { npc });
		}
		if (missComplaint)
		{
			if (speaker != null && IsShop(Game1.currentLocation))
			{
				NpcSpeech.Say(speaker, Tr.Get("mart.vip.missSpeech", "怎么连续几趟都没买到想买的东西……"), 3000);
			}
			Gossip?.Invoke(
				Tr.Get("mart.vip.missGossip", "{{name}}嘀咕{{farmer}}的小超市最近老缺货，跑了几趟都空手回。", ("name", Display(npc)), ("farmer", Game1.player.Name)),
				new[] { npc });
		}
	}

	// ---------------- 季节大促日 ----------------

	public SeasonalPromo? ActiveSeasonalPromo() => SeasonalPromoRules.Active(Game1.currentSeason, Game1.dayOfMonth);

	public IReadOnlyList<UpcomingSeasonalPromo> UpcomingSeasonalPromos(int days = 7)
	{
		if (days < 0)
		{
			return Array.Empty<UpcomingSeasonalPromo>();
		}
		List<UpcomingSeasonalPromo> list = new List<UpcomingSeasonalPromo>();
		string currentSeason = SeasonalPromoRules.NormalizeSeason(Game1.currentSeason);
		int day = Game1.dayOfMonth;
		string[] order = { "spring", "summer", "fall", "winter" };
		int curIdx = Math.Max(0, Array.IndexOf(order, currentSeason));

		foreach (SeasonalPromo p in SeasonalPromoRules.All)
		{
			int until;
			if (p.Season == currentSeason && day >= p.StartDay && day <= p.EndDay)
			{
				until = 0;
			}
			else if (p.Season == currentSeason && p.StartDay > day)
			{
				until = p.StartDay - day;
			}
			else
			{
				int pIdx = Math.Max(0, Array.IndexOf(order, p.Season));
				int seasonDiff = (pIdx - curIdx + 4) % 4;
				if (seasonDiff == 0)
				{
					seasonDiff = 4;
				}
				until = (28 - day) + (seasonDiff - 1) * 28 + p.StartDay;
			}
			if (until <= days)
			{
				list.Add(new UpcomingSeasonalPromo(p, until));
			}
		}
		return list.OrderBy(u => u.DaysUntil).ToList();
	}

	// ---------------- 雇员四维成长与职场日常事件 ----------------

	public IReadOnlyList<StaffEventLog> GetStaffLogs()
	{
		if (State is not MartState s)
		{
			return Array.Empty<StaffEventLog>();
		}
		MartState.Tidy(s);
		return s.StaffLogs.AsEnumerable().Reverse().ToList();
	}

	public string ClerkSkillSummary(Clerk clerk)
	{
		if (clerk == null)
		{
			return "";
		}
		return Tr.Get(
			"mart.staff.skillSummary",
			"收银 Lv{{c}} · 理货 Lv{{st}} · 服务 Lv{{sv}} · 安保 Lv{{sec}}",
			("c", StaffGrowthRules.LevelForXp(clerk.CashierXp)),
			("st", StaffGrowthRules.LevelForXp(clerk.StockerXp)),
			("sv", StaffGrowthRules.LevelForXp(clerk.ServiceXp)),
			("sec", StaffGrowthRules.LevelForXp(clerk.SecurityXp)));
	}

	private int BestOnDutyLevel(string role, StaffAxis axis)
	{
		if (State is not MartState s)
		{
			return 1;
		}
		int best = 1;
		foreach (Clerk c in s.Clerks)
		{
			if (c.Role == role && _clerkClones.ContainsKey(c.Npc))
			{
				best = Math.Max(best, StaffGrowthRules.LevelForXp(StaffGrowthRules.GetXp(c, axis)));
			}
		}
		return best;
	}

	private int BestActiveStockerLevel()
	{
		if (State is not MartState s)
		{
			return 1;
		}
		int best = 1;
		foreach (Clerk c in s.Clerks)
		{
			if (c.Role == Staff.Stocker && (c.Until == 0 || c.Until >= Today) && c.HiredDay <= Today)
			{
				best = Math.Max(best, StaffGrowthRules.LevelForXp(c.StockerXp));
			}
		}
		return best;
	}

	private string EffectiveStage(Furniture shelf, SObject item, bool longerChilled = false)
	{
		int baseLife = Freshness.Life(MartShelves.Group(item), MartShelves.Kind(shelf)?.Temp ?? Temps.Ambient, longerChilled);
		if (baseLife == 0)
		{
			return Freshness.Normal;
		}
		double bonus = State?.Clerks.Any(c => c.Role == Staff.Stocker && (c.Until == 0 || c.Until >= Today) && c.HiredDay <= Today) == true
			? StaffGrowthRules.ShelfLifeBonus(BestActiveStockerLevel())
			: 0.0;
		int life = (int)Math.Ceiling(baseLife * (1.0 + bonus));
		return Freshness.Stage(life, Today - MartShelves.StockedDay(item));
	}

	private void GrantRoleXp(string role, string axis, int delta, bool onDutyOnly = true)
	{
		if (State is not MartState s || delta <= 0)
		{
			return;
		}
		bool any = false;
		foreach (Clerk c in s.Clerks)
		{
			if (c.Role == role && (!onDutyOnly || _clerkClones.ContainsKey(c.Npc)))
			{
				StaffGrowthRules.AddXp(c, axis, delta);
				any = true;
			}
		}
		if (any)
		{
			Dirty();
		}
	}

	private double CurrentReviewPenaltyScale()
	{
		if (State is not MartState s)
		{
			return 1.0;
		}
		int bestService = 1;
		bool anyOnDuty = false;
		foreach (Clerk c in s.Clerks)
		{
			if (_clerkClones.ContainsKey(c.Npc))
			{
				anyOnDuty = true;
				bestService = Math.Max(bestService, StaffGrowthRules.LevelForXp(c.ServiceXp));
			}
		}
		return anyOnDuty ? StaffGrowthRules.ReviewPenaltyScale(bestService) : 1.0;
	}

	private bool TrySecurityIntercept(StoreSale sale, NPC buyer)
	{
		if (State is not MartState s)
		{
			return false;
		}
		Clerk? bestClerk = s.Clerks
			.Where(c => _clerkClones.ContainsKey(c.Npc))
			.OrderByDescending(c => c.SecurityXp)
			.FirstOrDefault();
		if (bestClerk == null)
		{
			return false;
		}
		int secLv = StaffGrowthRules.LevelForXp(bestClerk.SecurityXp);
		double blockChance = StaffGrowthRules.SecurityBlockChance(secLv);
		if (_random.NextDouble() >= blockChance)
		{
			return false;
		}
		StaffGrowthRules.AddXp(bestClerk, "security", 12);
		Dirty();
		if (IsShop(Game1.currentLocation) && _clerkClones.TryGetValue(bestClerk.Npc, out NPC? clone))
		{
			NpcSpeech.Say(clone, Tr.Get("mart.staff.intercepted", "别慌，{{name}}这边的货我先妥善处理好了。", ("name", Display(buyer.Name))), 3000);
		}
		_log.Debug($"店员 {bestClerk.Npc} (安保 Lv{secLv}) 拦下了一起赃物风波：{sale.ItemName}。");
		return true;
	}

	private void TryTriggerWorkplaceEvent(MartState s, Clerk c, NPC clone)
	{
		if (c.LastEventDay == Today)
		{
			return;
		}
		c.LastEventDay = Today;
		TryReadCustomNpcFields(c.Npc, out string? occ, out _, out _);
		StaffEvent ev = StaffGrowthRules.RollWorkplaceEvent(
			c.Npc,
			c.Role,
			Today,
			Game1.uniqueIDForThisGame,
			displayName: Display(c.Npc),
			occupation: occ);
		if (ev.XPDelta > 0)
		{
			StaffGrowthRules.AddXp(c, ev.Axis, ev.XPDelta);
		}
		MartState.Tidy(s);
		s.StaffLogs.Add(new StaffEventLog
		{
			Day = Today,
			Npc = c.Npc,
			Role = c.Role,
			Text = ev.Line
		});
		if (s.StaffLogs.Count > 20)
		{
			s.StaffLogs.RemoveRange(0, s.StaffLogs.Count - 20);
		}
		Dirty();
		if (IsShop(Game1.currentLocation))
		{
			NpcSpeech.Say(clone, ev.Line, 4000);
		}
	}

	// ---------------- 皮埃尔商战 4 结局与周中谈判 ----------------

	public PierreWarOutcome GetPierreStatus()
	{
		if (State is not MartState s)
		{
			return PierreWarRules.Evaluate(0, 0, false, 0, 1, 0, 0, -1, Today);
		}
		MartState.Tidy(s);
		s.Rivals.TryGetValue(Competition.Pierre, out RivalState? pierre);
		int seasonStrikes = Consequences?.State?.StrikesOf(
			Game1.player.UniqueMultiplayerID,
			Misdeeds.Fence,
			"",
			ConsequenceRules.SeasonKey(Game1.year, Game1.seasonIndex)) ?? 0;
		int strikes = Math.Max(s.FenceStrikes, seasonStrikes);
		return PierreWarRules.Evaluate(
			s.PierreTrust,
			s.PierreHostility,
			pierre?.Partner == true,
			pierre?.Health ?? Competition.Normal,
			Level,
			strikes,
			s.Reputation,
			s.BoycottUntil,
			Today);
	}

	public bool NegotiateWithPierre(out string message)
	{
		if (!Context.IsMainPlayer)
		{
			message = HostOnlyHint;
			return false;
		}
		if (State is not MartState s)
		{
			message = "";
			return false;
		}
		int lastDay = Game1.player.modData.TryGetValue(PierreNegotiateDayKey, out string? raw) && int.TryParse(raw, out int d) ? d : -100;
		if (lastDay >= 0 && Today - lastDay < 7)
		{
			int wait = 7 - (Today - lastDay);
			message = Tr.Get("mart.pierre.negotiateCooldown", "本周已经和皮埃尔谈过一轮了，{{days}} 天后再来吧。", ("days", wait));
			return false;
		}
		int cost = s.BoycottUntil >= Today ? 1200 : Game1.player.getFriendshipHeartLevelForNPC("Pierre") >= 4 ? 500 : 750;
		if (Game1.player.Money < cost)
		{
			message = Tr.Get("mart.pierre.negotiateNoGold", "需要 {{gold}}g 和解礼金才能和皮埃尔坐下来谈。", ("gold", cost));
			return false;
		}
		Game1.player.Money -= cost;
		_ledger.Pay("Pierre", cost, Tr.Get("mart.pierre.negotiateNote", "小超市与皮埃尔周中商谈和解"));
		s.PierreTrust = Math.Clamp(s.PierreTrust + 18, 0, 100);
		s.PierreHostility = Math.Clamp(s.PierreHostility - 25, 0, 100);
		if (s.BoycottUntil >= Today)
		{
			s.BoycottUntil = Today - 1;
		}
		if (Game1.getCharacterFromName("Pierre") is NPC pierre)
		{
			Game1.player.changeFriendship(40, pierre);
		}
		Game1.player.modData[PierreNegotiateDayKey] = Today.ToString();
		PierreWarOutcome outcome = SyncPierreEnding(s);
		Dirty();
		Game1.playSound("purchase");
		message = Tr.Get(
			"mart.pierre.negotiateOk",
			"与皮埃尔谈妥了阶段性共识（信任 {{trust}} / 敌意 {{hostility}}）：{{summary}}",
			("trust", s.PierreTrust),
			("hostility", s.PierreHostility),
			("summary", outcome.Summary));
		return true;
	}

	private int SupplierUnitCost(string npc, int baseSellPrice)
	{
		int baseCost = Suppliers.Cost(baseSellPrice);
		PierreWarOutcome war = GetPierreStatus();
		bool apply = war.SupplierMultiplier > 1.0 || (war.SupplierMultiplier < 1.0 && npc.Equals("Pierre", StringComparison.OrdinalIgnoreCase));
		return apply ? Math.Max(1, (int)Math.Ceiling(baseCost * war.SupplierMultiplier)) : baseCost;
	}

	private void AdjustPierreMetrics(MartState s, int trustDelta, int hostilityDelta)
	{
		s.PierreTrust = Math.Clamp(s.PierreTrust + trustDelta, 0, 100);
		s.PierreHostility = Math.Clamp(s.PierreHostility + hostilityDelta, 0, 100);
		SyncPierreEnding(s);
		Dirty();
	}

	private PierreWarOutcome SyncPierreEnding(MartState s)
	{
		PierreWarOutcome outcome = GetPierreStatus();
		if (outcome.Ending == PierreEndings.GuildBoycott && s.BoycottUntil < Today)
		{
			s.BoycottUntil = Today + 7;
			s.PierreHostility = Math.Max(40, s.PierreHostility - 15);
			outcome = GetPierreStatus();
		}
		string prev = s.PierreEnding;
		s.PierreEnding = outcome.Ending;
		if (!string.IsNullOrEmpty(outcome.Ending) && outcome.Ending != prev)
		{
			Hints.Hud(outcome.Summary, 8000);
			Gossip?.Invoke(outcome.Summary, new[] { "Pierre" });
		}
		return outcome;
	}

	private void UpdatePierreWarDaily(MartState s, int kinds, double ratio)
	{
		s.Rivals.TryGetValue(Competition.Pierre, out RivalState? pierre);
		if (pierre?.Partner == true)
		{
			s.PierreTrust = Math.Clamp(s.PierreTrust + 2, 0, 100);
			s.PierreHostility = Math.Clamp(s.PierreHostility - 3, 0, 100);
		}
		else
		{
			int health = pierre?.Health ?? Competition.Normal;
			int trustDelta = 0;
			int hostilityDelta = health switch
			{
				Competition.Tight => 2,
				Competition.Losing => 4,
				Competition.Closed => 6,
				_ => -1
			};
			if (kinds > 0 && ratio < 0.85)
			{
				hostilityDelta += 2;
			}
			int recentPierreOrders = s.Delivered.Where(d => d.Supplier == "Pierre" && Today - d.Day < 7).Sum(d => d.Cost);
			if (recentPierreOrders > 0)
			{
				trustDelta += Math.Clamp(recentPierreOrders / 1500 + 1, 1, 4);
				hostilityDelta -= 2;
			}
			s.PierreTrust = Math.Clamp(s.PierreTrust + trustDelta, 0, 100);
			s.PierreHostility = Math.Clamp(s.PierreHostility + hostilityDelta, 0, 100);
		}
		SyncPierreEnding(s);
	}

	// ---------------- 4 种智能补货 ----------------

	public static bool IsShelfLocked(Furniture f) =>
		f.modData.TryGetValue(ShelfLockKey, out string? v) && v == "1";

	public static bool IsSlotLocked(SObject o) =>
		o.modData.TryGetValue(ShelfLockKey, out string? v) && v == "1";

	private static bool IsSlotIndexLocked(Furniture f, int slot) =>
		f.modData.TryGetValue($"{ShelfLockKey}.{slot}", out string? v) && v == "1";

	public RestockReport RestockSmart(RestockMode mode)
	{
		if (!Context.IsMainPlayer)
		{
			Hints.Hud(HostOnlyHint);
			return new RestockReport(0, 0, 0);
		}
		Inventory room = MartShelves.Stockroom();
		List<Furniture> allShelves = AllShelves().Select(x => x.Shelf).ToList();
		List<Furniture> unlocked = new List<Furniture>(allShelves.Count);
		HashSet<Furniture> touched = new HashSet<Furniture>();
		int skippedLocked = 0;

		foreach (Furniture f in allShelves)
		{
			if (IsShelfLocked(f))
			{
				skippedLocked++;
				continue;
			}
			unlocked.Add(f);
			if (SweepExpiredUnlocked(f, room, ref skippedLocked) > 0)
			{
				touched.Add(f);
			}
		}

		int placed = PlaceSortedFromRoom(unlocked, room, mode, touched);
		room.RemoveEmptySlots();
		if (IsShop(Game1.currentLocation))
		{
			MartShelves.RefreshDisplay(Game1.currentLocation);
		}
		return new RestockReport(placed, touched.Count, skippedLocked);
	}

	public int RestockSingleShelf(Furniture shelf, RestockMode mode)
	{
		if (!Context.IsMainPlayer)
		{
			Hints.Hud(HostOnlyHint);
			return 0;
		}
		if (shelf == null || !MartShelves.IsShelf(shelf) || IsShelfLocked(shelf))
		{
			return 0;
		}
		Inventory room = MartShelves.Stockroom();
		int skipped = 0;
		SweepExpiredUnlocked(shelf, room, ref skipped);
		int placed = PlaceSortedFromRoom(new[] { shelf }, room, mode, touched: null);
		room.RemoveEmptySlots();
		if (IsShop(Game1.currentLocation))
		{
			MartShelves.RefreshDisplay(Game1.currentLocation);
		}
		return placed;
	}

	private int SweepExpiredUnlocked(Furniture shelf, Inventory room, ref int skippedLocked)
	{
		int removed = 0;
		Inventory slots = MartShelves.Slots(shelf);
		for (int i = 0; i < slots.Count; i++)
		{
			if (slots[i] is not SObject o)
			{
				continue;
			}
			if (IsSlotLocked(o) || IsSlotIndexLocked(shelf, i))
			{
				skippedLocked++;
				continue;
			}
			if (EffectiveStage(shelf, o) == Freshness.Expired)
			{
				slots[i] = null;
				room.Add(o);
				removed++;
			}
		}
		return removed;
	}

	private int PlaceSortedFromRoom(IReadOnlyList<Furniture> shelves, Inventory room, RestockMode mode, HashSet<Furniture>? touched)
	{
		if (shelves.Count == 0)
		{
			return 0;
		}
		List<SObject> candidates = room.OfType<SObject>()
			.Where(o => o.Stack > 0 && MartShelves.Sellable(o) && !IsSlotLocked(o))
			.ToList();
		if (candidates.Count == 0)
		{
			return 0;
		}

		List<SObject> sorted = SortRoomItems(candidates, mode);
		int placedTotal = 0;
		foreach (SObject item in sorted)
		{
			string group = MartShelves.Group(item);
			string wantTemp = Goods.Prefers(group);
			IEnumerable<Furniture> orderedShelves = shelves
				.Where(f =>
				{
					ShelfKind? kind = MartShelves.Kind(f);
					if (kind == null || !kind.Allows(group))
					{
						return false;
					}
					if (EffectiveStage(f, item) == Freshness.Expired)
					{
						return false;
					}
					if (mode == RestockMode.ZoneTemp && wantTemp != Temps.Ambient && kind.Temp != wantTemp)
					{
						return false;
					}
					return true;
				})
				.OrderByDescending(f => ShelfFitScore(f, group, wantTemp, mode));

			foreach (Furniture f in orderedShelves)
			{
				int n = AddToUnlockedSlots(f, item, item.Stack, Origins.Supplier);
				if (n > 0)
				{
					item.Stack -= n;
					placedTotal += n;
					touched?.Add(f);
				}
				if (item.Stack <= 0)
				{
					room.Remove(item);
					break;
				}
			}
		}
		return placedTotal;
	}

	private List<SObject> SortRoomItems(List<SObject> items, RestockMode mode)
	{
		switch (mode)
		{
			case RestockMode.FifoFresh:
				return items
					.OrderBy(o => MartShelves.StockedDay(o))
					.ThenBy(o =>
					{
						int life = Goods.LifeDays(MartShelves.Group(o));
						return life == 0 ? int.MaxValue : life;
					})
					.ToList();

			case RestockMode.PromoVip:
				HashSet<string> promoGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				if (ActiveSeasonalPromo() is SeasonalPromo sp)
				{
					foreach (string g in sp.BoostGroups)
					{
						promoGroups.Add(g);
					}
				}
				foreach (Promotion p in ActivePromotions.Where(p => p.Kind == Promotion.Poster))
				{
					promoGroups.Add(p.Target);
				}
				string? windowItem = WindowItem;
				Dictionary<string, int> vipDemand = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
				if (State is MartState st)
				{
					MartState.Tidy(st);
					foreach (VipProfile vp in st.Vips.Values)
					{
						int weight = 1 + (int)MartVipRules.TierOf(vp);
						foreach (WishlistGroup wg in vp.Wishlist)
						{
							vipDemand[wg.Group] = vipDemand.TryGetValue(wg.Group, out int cur) ? cur + weight : weight;
						}
					}
				}
				MarketDay market = TodayMarket;
				return items
					.OrderByDescending(o =>
					{
						string group = MartShelves.Group(o);
						int score = 0;
						if (windowItem != null && o.QualifiedItemId == windowItem)
						{
							score += 100;
						}
						if (promoGroups.Contains(group))
						{
							score += 50;
						}
						if (vipDemand.TryGetValue(group, out int vw))
						{
							score += vw * 12;
						}
						if (market.Hot == group)
						{
							score += 15;
						}
						return score;
					})
					.ThenByDescending(MartShelves.UnitPrice)
					.ToList();

			case RestockMode.HighMargin:
				return items
					.OrderByDescending(EstimatedMargin)
					.ThenByDescending(MartShelves.UnitPrice)
					.ToList();

			default: // ZoneTemp
				return items
					.OrderByDescending(o => Goods.Prefers(MartShelves.Group(o)) != Temps.Ambient ? 1 : 0)
					.ThenByDescending(MartShelves.UnitPrice)
					.ToList();
		}
	}

	private static int EstimatedMargin(SObject o)
	{
		int unit = MartShelves.UnitPrice(o);
		return MartShelves.Origin(o) == Origins.Supplier ? unit - Suppliers.Cost(o.Price) : unit;
	}

	private static double ShelfFitScore(Furniture f, string group, string wantTemp, RestockMode mode)
	{
		ShelfKind kind = MartShelves.Kind(f)!;
		double score = 0;
		if (kind.Temp == wantTemp)
		{
			score += 100;
		}
		else if (kind.Temp == Temps.Chilled && group is Goods.Vegetable or Goods.Fruit or Goods.Flower)
		{
			score += mode == RestockMode.ZoneTemp ? 60 : 40;
		}
		else if (wantTemp != Temps.Ambient && kind.Temp != wantTemp)
		{
			score -= 80;
		}
		if (mode == RestockMode.PromoVip)
		{
			score += kind.Attention * 20;
		}
		return score;
	}

	private static int AddToUnlockedSlots(Furniture f, SObject item, int qty, string origin)
	{
		ShelfKind? kind = MartShelves.Kind(f);
		if (kind == null || !MartShelves.Sellable(item) || IsShelfLocked(f) || !kind.Allows(MartShelves.Group(item)))
		{
			return 0;
		}
		Inventory slots = MartShelves.Slots(f);
		SObject one = (SObject)item.getOne();
		MartShelves.Tag(one, item.modData.TryGetValue(MartShelves.OriginKey, out string? o) ? o : origin);
		if (item.modData.TryGetValue(MartShelves.StockedKey, out string? stocked))
		{
			one.modData[MartShelves.StockedKey] = stocked;
		}
		if (item.modData.TryGetValue(MartShelves.PriceKey, out string? pct))
		{
			one.modData[MartShelves.PriceKey] = pct;
		}
		int left = qty;
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (IsSlotIndexLocked(f, i))
			{
				continue;
			}
			if (slots[i] is SObject s && !IsSlotLocked(s) && s.canStackWith(one) && MartShelves.StockedDay(s) == MartShelves.StockedDay(one) && s.Stack < kind.PerSlot)
			{
				int n = Math.Min(left, kind.PerSlot - s.Stack);
				s.Stack += n;
				left -= n;
			}
		}
		for (int i = 0; i < slots.Count && left > 0; i++)
		{
			if (slots[i] == null && !IsSlotIndexLocked(f, i))
			{
				SObject s = (SObject)one.getOne();
				foreach (KeyValuePair<string, string> kv in one.modData.Pairs)
				{
					s.modData[kv.Key] = kv.Value;
				}
				s.Stack = Math.Min(left, kind.PerSlot);
				if (!s.modData.ContainsKey(MartShelves.PriceKey))
				{
					MartShelves.SetPercent(s, 100);
				}
				slots[i] = s;
				left -= s.Stack;
			}
		}
		return qty - left;
	}

	// ---------------- 缺货记录 & 零分配渲染快照 ----------------

	public IReadOnlyList<StockoutRecord> GetStockouts()
	{
		if (State is not MartState s)
		{
			return Array.Empty<StockoutRecord>();
		}
		MartState.Tidy(s);
		return s.Stockouts
			.OrderByDescending(r => r.LastDay)
			.ThenByDescending(r => r.Count)
			.ToList();
	}

	private void RecordStockout(string group, int estimatedLostGold, string itemId = "", string itemName = "")
	{
		if (State is not MartState s)
		{
			return;
		}
		string normGroup = string.IsNullOrWhiteSpace(group) ? Goods.General : group;
		string display = string.IsNullOrWhiteSpace(itemName) ? MartNames.Group(normGroup) : itemName;
		MartState.Tidy(s);
		StockoutRecord? existing = s.Stockouts.FirstOrDefault(r =>
			r.Group.Equals(normGroup, StringComparison.OrdinalIgnoreCase)
			&& r.ItemId.Equals(itemId, StringComparison.OrdinalIgnoreCase));
		if (existing != null)
		{
			existing.Count++;
			existing.LostGold += Math.Max(0, estimatedLostGold);
			existing.LastDay = Today;
			existing.ItemName = display;
		}
		else
		{
			s.Stockouts.Add(new StockoutRecord
			{
				ItemId = itemId,
				ItemName = display,
				Group = normGroup,
				Count = 1,
				LostGold = Math.Max(0, estimatedLostGold),
				LastDay = Today
			});
			if (s.Stockouts.Count > 60)
			{
				s.Stockouts.RemoveRange(0, s.Stockouts.Count - 60);
			}
		}
		if (SurgeRules.IsActive(s, Today)
			&& (string.IsNullOrEmpty(s.SurgeGroup) || string.Equals(normGroup, s.SurgeGroup, StringComparison.OrdinalIgnoreCase))
			&& SurgeRules.NextMissState(s, Today))
		{
			OnPierreSnipeTriggered(s);
		}
		Dirty();
	}

	private int EstimateStockoutLoss(NPC buyer)
	{
		int gold = _ledger.Wallet(buyer.Name)?.Gold ?? 120;
		return Math.Clamp(gold / 3, 40, 260);
	}

	private void RefreshVisualSnapshots()
	{
		_visualSnapshots.Clear();
		for (int i = 0; i < _visits.Count; i++)
		{
			Visit v = _visits[i];
			if (v.Stage == Stage.Done || v.Clone == null)
			{
				continue;
			}
			bool isStockout = v.IsStockout && v.StockoutTicksLeft > 0;
			if (isStockout && v.Clone.IsEmoting)
			{
				v.Clone.IsEmoting = false;
			}
			string wantGroup = v.Stage is Stage.ToShelf or Stage.Browse
				? ResolveBrowseWantGroup(v)
				: v.Stage is Stage.Leave or Stage.Unbox
					? ""
					: v.WantGroup ?? "";
			if (!isStockout && (v.MicroEmote != BargainMicroEmote.None || v.IsGourmetCritic || v.IsBargainReady))
			{
				wantGroup = "";
			}
			bool showHourglass = ActiveQueueCount > 3 && (v.Stage == Stage.ToQueue || v.Stage == Stage.Waiting) && !v.Serving && v.Queued > 60;
			_visualSnapshots.Add(new CustomerVisualSnapshot(
				v.Real.Name,
				v.Clone.Position,
				wantGroup,
				isStockout,
				v.StockoutTicksLeft,
				showHourglass,
				v.MicroEmote,
				v.IsGourmetCritic,
				v.IsBargainReady));
		}
	}

	/// <summary>零分配刷新农场小超市门口风潮排队快照（仅 SurgeRules 激活时填充 3-6 名村民）。</summary>
	public void RefreshOutdoorSurgeSnapshots()
	{
		_outdoorSurgeSnapshots.Clear();
		if (!Context.IsWorldReady || State is not MartState s || !SurgeRules.IsActive(s, Today))
		{
			return;
		}
		Farm? farm = Game1.getFarm();
		if (farm == null)
		{
			return;
		}
		Building? mart = null;
		for (int i = 0; i < farm.buildings.Count; i++)
		{
			Building b = farm.buildings[i];
			if (b != null && b.buildingType.Value == MartContent.BuildingId && !b.isUnderConstruction())
			{
				mart = b;
				break;
			}
		}
		if (mart == null)
		{
			return;
		}
		int doorX = mart.humanDoor.X >= 0 ? mart.tileX.Value + mart.humanDoor.X : mart.tileX.Value + mart.tilesWide.Value / 2;
		int doorY = mart.humanDoor.Y >= 0 ? mart.tileY.Value + mart.humanDoor.Y + 1 : mart.tileY.Value + mart.tilesHigh.Value;
		int count = Math.Clamp((int)Math.Round(s.SurgeTrafficMult * 2.5), 3, 6);
		RefreshSurgeCrowdPool(s);
		string wantGroup = string.IsNullOrWhiteSpace(s.SurgeGroup) ? Goods.General : s.SurgeGroup;
		int poolCount = _surgePoolCache.Count;
		int placed = 0;
		for (int i = 0; i < OutdoorSurgeOffsets.Length && placed < count; i++)
		{
			Point offset = OutdoorSurgeOffsets[i];
			int tx = doorX + offset.X;
			int ty = doorY + offset.Y;
			if (!IsOutdoorSurgeSpotClear(farm, tx, ty))
			{
				continue;
			}
			Vector2 pos = new Vector2(tx * 64f, ty * 64f);
			string npc = poolCount > 0
				? _surgePoolCache[(Today + placed * 3) % poolCount]
				: SurgeCrowdNpcs[(Today + placed * 3) % SurgeCrowdNpcs.Length];
			_outdoorSurgeSnapshots.Add(new OutdoorSurgeSnapshot(npc, pos, wantGroup, placed * 0.85));
			placed++;
		}
	}

	private void RefreshSurgeCrowdPool(MartState s)
	{
		int nowTick = Game1.ticks;
		if (_surgePoolDay == Today && _surgePoolCache.Count > 0 && nowTick - _surgePoolTick < 300)
		{
			return;
		}
		_surgePoolDay = Today;
		_surgePoolTick = nowTick;
		_surgePoolCache.Clear();

		void TryAdd(string? name)
		{
			if (string.IsNullOrWhiteSpace(name) || _surgePoolCache.Count >= 24)
			{
				return;
			}
			for (int i = 0; i < _surgePoolCache.Count; i++)
			{
				if (string.Equals(_surgePoolCache[i], name, StringComparison.OrdinalIgnoreCase))
				{
					return;
				}
			}
			_surgePoolCache.Add(name);
		}

		bool IsEligibleCrowdNpc(NPC? n) =>
			n != null
			&& n.currentLocation != null
			&& !n.IsInvisible
			&& n.CanSocialize
			&& n is not StardewValley.Characters.Child
			&& !ChildSafety.IsChild(n.Name, n.Age)
			&& !NpcBusy.IsStandIn(n)
			&& _npcs.IsEnabled(n)
			&& n.Name != "Pierre"
			&& n.Name != "Morris"
			&& !FarAway.Contains(n.Name);

		// 1. 优先纳入熟客（含自创 VIP 熟客）
		if (s.Vips != null)
		{
			foreach (KeyValuePair<string, VipProfile> kv in s.Vips)
			{
				if (kv.Value != null && MartVipRules.TierOf(kv.Value) >= VipTier.Regular
					&& Game1.getCharacterFromName(kv.Key) is NPC vipNpc
					&& IsEligibleCrowdNpc(vipNpc))
				{
					TryAdd(vipNpc.Name);
				}
			}
		}

		// 2. 动态纳入全镇启用、成年、可见、非替身村民（优先让自创 NPC 露脸）
		List<NPC> villagers = Utility.getAllVillagers();
		for (int i = 0; i < villagers.Count; i++)
		{
			NPC n = villagers[i];
			if (IsEligibleCrowdNpc(n) && IsManagedCustom(n))
			{
				TryAdd(n.Name);
			}
		}
		for (int i = 0; i < villagers.Count; i++)
		{
			NPC n = villagers[i];
			if (IsEligibleCrowdNpc(n))
			{
				TryAdd(n.Name);
			}
		}

		// 3. 兜底回退静态名单
		for (int i = 0; i < SurgeCrowdNpcs.Length && _surgePoolCache.Count < 6; i++)
		{
			TryAdd(SurgeCrowdNpcs[i]);
		}
	}

	private static bool IsOutdoorSurgeSpotClear(Farm farm, int tileX, int tileY)
	{
		Vector2 tile = new Vector2(tileX, tileY);
		if (!farm.isTileOnMap(tile) || !farm.isTilePassable(tile) || farm.isWaterTile(tileX, tileY))
		{
			return false;
		}
		if (farm.objects.ContainsKey(tile) || farm.getBuildingAt(tile) != null)
		{
			return false;
		}
		if (farm.terrainFeatures.TryGetValue(tile, out StardewValley.TerrainFeatures.TerrainFeature? tf)
			&& tf is not StardewValley.TerrainFeatures.Flooring
			&& tf is not StardewValley.TerrainFeatures.Grass)
		{
			return false;
		}
		return true;
	}

	private static string ResolveBrowseWantGroup(Visit v)
	{
		if (v.Stop >= 0 && v.Stop < v.Stops.Count)
		{
			Furniture stopShelf = v.Stops[v.Stop];
			for (int pi = 0; pi < v.Picks.Count; pi++)
			{
				Pick p = v.Picks[pi];
				if (p.Shelf == stopShelf)
				{
					Inventory slots = MartShelves.Slots(stopShelf);
					if (p.Slot >= 0 && p.Slot < slots.Count && slots[p.Slot] is SObject pickObj && pickObj.Stack > 0)
					{
						string g = MartShelves.Group(pickObj);
						if (!string.IsNullOrWhiteSpace(g))
						{
							return g;
						}
					}
				}
			}
		}
		if (!string.IsNullOrWhiteSpace(v.WantGroup) && !string.Equals(v.WantGroup, Goods.General, StringComparison.OrdinalIgnoreCase))
		{
			return v.WantGroup;
		}
		if (v.Stop >= 0 && v.Stop < v.Stops.Count)
		{
			Inventory slots = MartShelves.Slots(v.Stops[v.Stop]);
			for (int si = 0; si < slots.Count; si++)
			{
				if (slots[si] is SObject shelfObj && shelfObj.Stack > 0)
				{
					string g = MartShelves.Group(shelfObj);
					if (!string.IsNullOrWhiteSpace(g))
					{
						return g;
					}
				}
			}
		}
		for (int pi = 0; pi < v.Picks.Count; pi++)
		{
			Pick p = v.Picks[pi];
			Inventory slots = MartShelves.Slots(p.Shelf);
			if (p.Slot >= 0 && p.Slot < slots.Count && slots[p.Slot] is SObject pickObj && pickObj.Stack > 0)
			{
				string g = MartShelves.Group(pickObj);
				if (!string.IsNullOrWhiteSpace(g))
				{
					return g;
				}
			}
		}
		if (!string.IsNullOrWhiteSpace(v.WantGroup))
		{
			return v.WantGroup;
		}
		if (v.Type.Groups.Length > 0 && !string.IsNullOrWhiteSpace(v.Type.Groups[0]))
		{
			return v.Type.Groups[0];
		}
		return Goods.General;
	}
}
