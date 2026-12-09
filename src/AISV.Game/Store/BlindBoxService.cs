using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Storage;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.World;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Inventories;
using StardewValley.Objects;
using SObject = StardewValley.Object;

namespace AISV.Game.Store;

/// <summary>
/// 盲盒：在打包台把 1～12 件东西装成一池、定一个价，每件是一盒（三种盒子按装的东西自动分：福袋、一番赏礼盒、黑心盒）。
/// 奖品放在存档的共享库存里（卸掉 mod 也还在），每种盒子一个价。村民在小超市买了盒子，当场在柜台边拆开：
/// 开出来的东西值多少 ÷ 盒子的价钱分六档，大爆惊喜传成八卦，被骗当场翻脸、几天没人碰盲盒、第二天镇上拿来打趣，
/// 开出赃物照卖赃物被认出处理。最近十盒的良心指数决定第二天的客流。只在单人或房主那边算，奖品由房主发。
/// </summary>
public sealed class BlindBoxService
{
	public const string PoolPrefix = "AIStardewValley.Core/BlindBox/";

	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly LedgerService _ledger;

	private readonly MartService _mart;

	private readonly ILog _log;

	private readonly IInputHelper _input;

	private readonly Random _random = new Random();

	private readonly BlindBoxShow _show = new BlindBoxShow();

	/// <summary>调试：下一位能买的顾客一定买一盒（写了种类就买那种）。</summary>
	private bool _force;

	private string _forceKind = "";

	public BlindBoxService(Func<ModConfig> config, Func<DocumentStore?> store, LedgerService ledger, MartService mart, BlindBoxContent content, IInputHelper input, ILog log)
	{
		_config = config;
		_store = store;
		_ledger = ledger;
		_mart = mart;
		Content = content;
		_input = input;
		_log = log;
	}

	public BlindBoxContent Content { get; }

	/// <summary>界面层：打开打包台。</summary>
	public Action? OpenPacking { get; set; }

	/// <summary>记一件第二天会被拿来打趣的糗事（卖黑心盒被曝光）。</summary>
	public Action<string>? Mishap { get; set; }

	public bool On => _config().FarmerMart && _config().BlindBoxes;

	public BoxState? State => _store()?.Get(BoxState.Path, BoxState.Doc);

	private void Dirty() => _store()?.MarkDirty(BoxState.Path);

	private static int Today => Game1.Date.TotalDays;

	/// <summary>今天的客流倍率（换天时按良心指数算好）。</summary>
	public double TrafficFactor { get; private set; } = 1;

	// ---------------- 奖池 ----------------

	public static Inventory Pool(string kind) => Game1.player.team.GetOrCreateGlobalInventory(PoolPrefix + kind);

	public int Remaining(string kind) => Pool(kind).Count(i => i != null);

	public int Price(string kind) => State?.Pools.TryGetValue(kind, out BoxPool? p) == true ? p.Price : 0;

	/// <summary>实时扫描奖池，找出当前仍达头奖门槛且最贵的奖品名；没有返回空串。</summary>
	private static string ScanJackpot(string kind, int price)
	{
		if (kind != BoxKinds.Lucky || price <= 0)
		{
			return "";
		}
		Inventory inv = Pool(kind);
		double threshold = price * BoxRules.JackpotRatio;
		string best = "";
		int bestValue = -1;
		for (int i = 0; i < inv.Count; i++)
		{
			if (inv[i] is not SObject o)
			{
				continue;
			}
			int value = BoxRules.StackValue(MartService.BasePrice(o), o.Stack);
			if (value >= threshold && value > bestValue)
			{
				bestValue = value;
				best = o.DisplayName;
			}
		}
		return best;
	}

	/// <summary>这一池的头奖还在不在（一番赏）：实时扫描奖池返回最高价头奖名。</summary>
	public string Jackpot(string kind)
	{
		if (kind != BoxKinds.Lucky || Remaining(kind) == 0)
		{
			return "";
		}
		int price = Price(kind);
		if (price > 0)
		{
			return ScanJackpot(kind, price);
		}
		return State?.Pools.TryGetValue(kind, out BoxPool? p) == true ? p.Jackpot : "";
	}

	/// <summary>货架上的盒子按这种盒子的定价卖（同一种盒子会叠成一摞，所以一个价）。</summary>
	public int? PriceOf(SObject o) => BlindBoxContent.KindOf(o) is string k && Price(k) > 0 ? Price(k) : null;

	/// <summary>能装进盒子的：小超市能卖的东西（盒子不能套盒子）。</summary>
	public static bool Packable(Item? item) => item is SObject && !BlindBoxContent.IsBox(item) && !item.GetContextTags().Any(t => t.StartsWith("aisv_")) && MartShelves.Sellable(item);

	/// <summary>一件奖品值多少：照小超市的原价算，整摞一起（用 long 防高价 Mod 物品整组溢出）。</summary>
	public static BoxPrize PrizeOf(Item item)
	{
		SObject o = (SObject)item;
		return new BoxPrize(item.DisplayName, BoxRules.StackValue(MartService.BasePrice(o), item.Stack), BoxRules.IsJunk(item.QualifiedItemId, o.Category), Stolen(o));
	}

	private static bool Stolen(SObject o) => o.modData.TryGetValue("StardewThief/IsStolen", out string? st) && st == "true";

	/// <summary>
	/// 打包：这些东西进奖池（每件是一盒），这种盒子以后都按 price 卖，盒子放进背包（放不下掉在脚边）。返回是哪种盒子；
	/// 若目标档位货池非空且合并新价后会改变/拉低档位则拒绝并返回空串。
	/// </summary>
	public string Pack(IReadOnlyList<Item> items, int price)
	{
		if (!Context.IsMainPlayer || State is not BoxState s || items.Count == 0)
		{
			return "";
		}
		price = Math.Clamp(price, BoxRules.MinPrice, BoxRules.MaxPrice);
		List<BoxPrize> prizes = items.Select(PrizeOf).ToList();
		string kind = BoxRules.Classify(prizes, price);
		Inventory inv = Pool(kind);
		List<BoxPrize> existing = new List<BoxPrize>();
		for (int i = 0; i < inv.Count; i++)
		{
			if (inv[i] is SObject cur)
			{
				existing.Add(PrizeOf(cur));
			}
		}
		if (!BoxRules.CanMergePool(kind, existing, prizes, price))
		{
			Hints.Hud(Tr.Get("blindbox.poolMismatch", "这一档货池还有剩余，换价会拉低或改变已有盒子的档位，请先用原价打包或卖完再换价。"), 7000);
			return "";
		}
		if (!s.Pools.TryGetValue(kind, out BoxPool? pool))
		{
			pool = new BoxPool();
			s.Pools[kind] = pool;
		}
		pool.Price = price;
		pool.PackedDay = Today;
		foreach (Item i in items)
		{
			MartShelves.Untag(i);
			inv.Add(i);
		}
		pool.Jackpot = ScanJackpot(kind, pool.Price);
		Item boxes = ItemRegistry.Create(BlindBoxContent.Qualified(kind), items.Count);
		if (!Game1.player.addItemToInventoryBool(boxes))
		{
			Game1.createItemDebris(boxes, Game1.player.getStandingPosition(), -1);
		}
		Dirty();
		_log.Debug($"打包了 {items.Count} 盒{kind}，定价 {price}g：{string.Join("、", prizes.Select(p => $"{p.Name}({p.Value}g{(p.Junk ? ",垃圾" : "")}{(p.Stolen ? ",赃物" : "")})"))}");
		return kind;
	}

	/// <summary>从这种盒子的奖池里随手摸一件（拿出来）；池子空了返回 null。摸完立刻重算真实剩余头奖写回状态。</summary>
	private Item? Draw(string kind)
	{
		Inventory inv = Pool(kind);
		List<int> filled = Enumerable.Range(0, inv.Count).Where(i => inv[i] != null).ToList();
		if (filled.Count == 0)
		{
			if (State?.Pools.TryGetValue(kind, out BoxPool? emptyPool) == true && emptyPool.Jackpot.Length > 0)
			{
				emptyPool.Jackpot = "";
			}
			return null;
		}
		int at = filled[_random.Next(filled.Count)];
		Item prize = inv[at];
		inv.RemoveAt(at);
		if (State?.Pools.TryGetValue(kind, out BoxPool? pool) == true)
		{
			pool.Jackpot = ScanJackpot(kind, pool.Price);
		}
		return prize;
	}

	// ---------------- 村民买、拆 ----------------

	/// <summary>
	/// 这位顾客想不想顺手买一盒（货架上的盒子里挑一种）：返回 boxes 里第几样，不买返回 null。
	/// 一番赏对爱刺激的人更有吸引力；良心指数低、被骗过的这几天、全店今天卖满、钱不够时不买。
	/// </summary>
	public int? Choose(string buyer, IReadOnlyList<SObject> boxes, int gold, int reserved = 0)
	{
		if (!On || boxes.Count == 0 || State is not BoxState s)
		{
			return null;
		}
		bool impulsive = BoxRules.Impulsive.Contains(buyer);
		double fairness = BoxRules.Fairness(s.Log);
		int opened = s.Log.Count(o => o.Paid > 0);
		int bought = BoxRules.BoughtToday(s, buyer, Today);
		int soldToday = BoxRules.SoldOn(s, Today) + Math.Max(0, reserved);
		List<(int Index, double Chance)> options = boxes.Select((b, i) => (i, BoxRules.BuyChance(BlindBoxContent.KindOf(b)!, impulsive, fairness, opened, s.ShunUntil > Today, soldToday, bought, gold, MartShelves.UnitPrice(b))))
			.Where(x => x.Item2 > 0).ToList();
		if (options.Count == 0)
		{
			return null;
		}
		(int index, double chance) = options.OrderByDescending(o => o.Chance).ThenBy(_ => _random.Next()).First();
		if (_force)
		{
			_force = false;
			int want = options.Select(o => o.Index).FirstOrDefault(i => BlindBoxContent.KindOf(boxes[i]) == _forceKind, -1);
			return want >= 0 ? want : index;
		}
		return _random.NextDouble() < chance ? index : null;
	}

	/// <summary>
	/// 村民买下一盒、当场拆开（已经付了 paid）：摸一件、算哪一档、记下来、起后果；live 时在 performer 身上演一遍（后果延后至亮奖品那一刻触发）。
	/// 返回要不要"再来一盒"。
	/// </summary>
	public bool Open(NPC buyer, string kind, int paid, NPC? performer, int reserved = 0, bool announceAgain = true)
	{
		if (State is not BoxState s)
		{
			return false;
		}
		Item? prize = Draw(kind);
		SObject? o = prize as SObject;
		BoxPrize p = prize == null ? new BoxPrize(Tr.Get("blindbox.empty", "空气"), 0, true, false) : PrizeOf(prize);
		bool stolen = p.Stolen && _config().StolenGoodsNoticed;
		string tier = BoxRules.Tier(p.Value, paid, p.Junk, stolen);
		BoxOpening opening = new BoxOpening { Day = Today, Time = Game1.timeOfDay, Npc = buyer.Name, Kind = kind, Paid = paid, Item = p.Name + (prize?.Stack > 1 ? " ×" + prize.Stack : ""), Value = p.Value, Tier = tier };
		BoxRules.Record(s, opening);
		Dirty();
		_ledger.Unboxed(buyer.Name, BlindBoxContent.Qualified(kind), stolen ? null : prize?.QualifiedItemId, prize?.Stack ?? 0, o?.Quality ?? 0);
		_log.Debug($"{buyer.Name} 花 {paid}g 拆了一盒{kind}：{opening.Item}（{p.Value}g）→ {tier}");
		bool live = performer != null && performer.currentLocation == Game1.currentLocation;
		if (live)
		{
			BlindBoxShow.Act act = _show.Start(performer!, BlindBoxContent.Sprite(kind), prize, tier, Line(tier, opening.Item),
				onRevealed: () => Consequences(buyer, opening, o, performer!.currentLocation == Game1.currentLocation ? performer : null));
			Speak(act, buyer, opening);
		}
		else
		{
			Consequences(buyer, opening, o, null);
		}
		bool again = BoxRules.Again(tier, BoxRules.Impulsive.Contains(buyer.Name), BoxRules.BoughtToday(s, buyer.Name, Today), _ledger.Wallet(buyer.Name)?.Gold ?? 0, paid, _random.NextDouble(), BoxRules.SoldOn(s, Today) + Math.Max(0, reserved));
		if (again && live && announceAgain)
		{
			_show.Then(performer!, Tr.Get("blindbox.again", "不行，再来一盒！"));
		}
		return again;
	}

	/// <summary>确认货架上还有买得起的同档盒子后，在拆完当前盒时补一句"再来一盒"。</summary>
	internal void AnnounceAgain(NPC? performer)
	{
		if (performer != null && performer.currentLocation == Game1.currentLocation)
		{
			_show.Then(performer, Tr.Get("blindbox.again", "不行，再来一盒！"));
		}
	}

	/// <summary>顾客离店或清理替身时立刻停止其拆盒演出，并兜底触发未执行的揭晓后果。</summary>
	internal void CancelShow(NPC npc, bool flush = true) => _show.Cancel(npc, flush);

	/// <summary>拆完的后果：心情、八卦、口碑，被骗了几天没人碰盲盒、第二天被打趣、镇长来信，开出赃物照卖赃物处理。</summary>
	private void Consequences(NPC buyer, BoxOpening o, SObject? prize, NPC? performer)
	{
		if (State is not BoxState s)
		{
			return;
		}
		string name = _mart.Display(buyer.Name);
		string farmer = Game1.player.Name;
		_mart.AdjustMood?.Invoke(buyer.Name, o.Tier switch
		{
			BoxTiers.Jackpot => 8,
			BoxTiers.Win => 3,
			BoxTiers.Loss => -3,
			BoxTiers.Scam => -8,
			BoxTiers.Stolen => -10,
			_ => 0
		});
		switch (o.Tier)
		{
			case BoxTiers.Jackpot:
				_mart.Repute(2);
				_mart.Gossip?.Invoke(Tr.Get("blindbox.gossipJackpot", "{{name}}在{{farmer}}的小超市花 {{paid}}g 买了一盒{{box}}，当场开出了{{item}}！", ("name", name), ("farmer", farmer), ("paid", o.Paid), ("box", BlindBoxContent.PublicName(o.Kind)), ("item", o.Item)), Knowers(buyer.Name, 2));
				break;
			case BoxTiers.Scam:
				_mart.Repute(-5);
				s.ShunUntil = Math.Max(s.ShunUntil, Today + 1 + BoxRules.ShunDays);
				_mart.Gossip?.Invoke(Tr.Get("blindbox.gossipScam", "{{name}}花 {{paid}}g 在{{farmer}}的小超市买了一盒盲盒，拆开只有{{item}}，逢人就说那家的盲盒是骗钱的。", ("name", name), ("farmer", farmer), ("paid", o.Paid), ("item", o.Item)), Knowers(buyer.Name, 3));
				Mishap?.Invoke("blindbox");
				int season = Game1.year * 4 + Game1.seasonIndex;
				if (BoxRules.RecentScams(s.Log, Today) >= BoxRules.WarningScams && s.WarnedSeason != season)
				{
					s.WarnedSeason = season;
					Game1.player.mailForTomorrow.Add(BlindBoxContent.WarningMail);
				}
				break;
			case BoxTiers.Stolen when prize != null:
				_mart.Repute(-5);
				s.ShunUntil = Math.Max(s.ShunUntil, Today + 1 + BoxRules.ShunDays);
				_mart.BoxStolen(buyer, prize, performer);
				break;
		}
		Dirty();
	}

	/// <summary>八卦先传给谁：买的人，再随手加几位镇上的人。</summary>
	private List<string> Knowers(string buyer, int more)
	{
		List<string> list = new List<string> { buyer };
		list.AddRange(Utility.getAllVillagers().Where(n => n.CanSocialize && n.Name != buyer).Select(n => n.Name).OrderBy(_ => _random.Next()).Take(more));
		return list;
	}

	/// <summary>拆开那一刻说的话（按哪一档）：没 AI 时用这些。</summary>
	private string Line(string tier, string item)
	{
		string lines = tier switch
		{
			BoxTiers.Jackpot => Tr.Get("blindbox.say.jackpot", "天哪！{{item}}？！这盒赚翻了！|{{item}}！我今天运气也太好了吧！|不会吧……真的是{{item}}！", ("item", item)),
			BoxTiers.Win => Tr.Get("blindbox.say.win", "{{item}}，不错不错，没白买。|哦，{{item}}，赚了一点。|{{item}}啊，挺划算的。", ("item", item)),
			BoxTiers.Even => Tr.Get("blindbox.say.even", "{{item}}……嗯，也就那样吧。|{{item}}，不亏不赚。|还行，{{item}}也用得着。", ("item", item)),
			BoxTiers.Loss => Tr.Get("blindbox.say.loss", "就{{item}}？亏了亏了……|{{item}}？早知道直接买了。|唉，{{item}}，下次一定。", ("item", item)),
			BoxTiers.Stolen => Tr.Get("blindbox.say.stolen", "等等，这{{item}}……这不是被偷的那件吗？！|{{item}}？！你这盒子里装的是偷来的东西！", ("item", item)),
			_ => Tr.Get("blindbox.say.scam", "{{item}}？！你拿这个糊弄人？|花钱买了一盒{{item}}，你这是骗钱！|这盒子我不要了！里面就是{{item}}！", ("item", item))
		};
		string[] options = lines.Split('|');
		return options[_random.Next(options.Length)];
	}

	/// <summary>开着 AI 时让村民照自己的性子说一句（拆开前请求，来得及就换掉模板那句）。</summary>
	private void Speak(BlindBoxShow.Act act, NPC buyer, BoxOpening o)
	{
		if (_mart.Ai is not IAiSender ai || !_config().AiOn)
		{
			return;
		}
		string mood = o.Tier switch
		{
			BoxTiers.Jackpot => "开出来的东西值盒子价钱的好几倍，大赚",
			BoxTiers.Win => "开出来的东西比盒子贵一点，小赚",
			BoxTiers.Even => "开出来的东西和盒子价钱差不多",
			BoxTiers.Loss => "开出来的东西不值盒子的价钱，亏了",
			BoxTiers.Stolen => "开出来的东西你认得，是别人家被偷的",
			_ => "开出来的是不值钱的破烂，觉得被骗了"
		};
		string system = $"这次只用{_mart.Language?.Invoke() ?? "中文"}回答。\n\n你是{_mart.Display(buyer.Name)}。\n{_mart.Persona?.Invoke(buyer.Name) ?? ""}\n\n# 现在\n你在{Game1.player.Name}开的农夫小超市里，花 {o.Paid}g 买了一盒{BlindBoxContent.PublicName(o.Kind)}，当场拆开，开出了{o.Item}（大约值 {o.Value}g）。{mood}。\n\n# 输出\n照你的性子当场说一句反应，20 个字以内，不加引号。";
		Task.Run(async () =>
		{
			try
			{
				AiResult r = await ai.SendAsync(new ChatRequest("store_blindbox", system, "说一句。", 200, 0.9)).ConfigureAwait(false);
				string? said = r.Ok ? ChildPrompts.Clean(r.Text) : null;
				if (!string.IsNullOrWhiteSpace(said))
				{
					MainThread.Run(() => act.AiLine = said);
				}
			}
			catch (Exception ex)
			{
				_log.Debug("开盒的话没生成：" + ex.Message);
			}
		});
	}

	/// <summary>这位还在柜台边拆盒子（拆完才出门）。</summary>
	public bool Showing(NPC npc) => _show.Busy(npc);

	public void OnUpdateTicked() => _show.Tick();

	public void OnDayStarted()
	{
		_show.Clear(flush: true);
		BoxState? s = State;
		TrafficFactor = s == null ? 1 : BoxRules.TrafficFactor(BoxRules.Fairness(s.Log), s.Log.Count(o => o.Paid > 0));
		if (TrafficFactor < 1)
		{
			_log.Debug($"盲盒良心指数低，今天客流 ×{TrafficFactor:0.00}");
		}
	}

	public void OnReturnedToTitle()
	{
		_show.Clear(flush: false);
		TrafficFactor = 1;
	}

	// ---------------- 你自己：打包台、拆盒 ----------------

	/// <summary>该格子上是不是 NPC、家具、物品、建筑、门/柜台/公告板动作或小超市柜台（防止手持盲盒点击时劫持正常交互）。</summary>
	private static bool IsInteractiveTile(GameLocation here, Vector2 tile)
	{
		int tx = (int)tile.X, ty = (int)tile.Y;
		return here.isCharacterAtTile(tile) != null
			|| here.GetFurnitureAt(tile) != null
			|| here.objects.ContainsKey(tile)
			|| here.getBuildingAt(tile) != null
			|| here.doesTileHaveProperty(tx, ty, "Action", "Buildings") != null
			|| here.doesTileHaveProperty(tx, ty, "TouchAction", "Back") != null
			|| here.doesTileHaveProperty(tx, ty, "TouchAction", "Buildings") != null
			|| MartService.IsShop(here) && MartInterior.IsCounter(tx, ty);
	}

	public void OnButtonPressed(ButtonPressedEventArgs e)
	{
		if (!Context.IsWorldReady || Context.ScreenId != 0 || !Context.IsPlayerFree || !e.Button.IsActionButton() || _input.IsSuppressed(e.Button))
		{
			return;
		}
		GameLocation? here = Game1.currentLocation;
		Vector2 tile = e.Cursor.GrabTile;
		Furniture? table = here?.furniture.FirstOrDefault(f => f.QualifiedItemId == BlindBoxContent.TableQualified && f.GetBoundingBox().Contains((int)tile.X * 64 + 32, (int)tile.Y * 64 + 32));
		if (table != null && Vector2.Distance(Game1.player.Tile, tile) <= 2.5f)
		{
			_input.Suppress(e.Button);
			if (!On)
			{
				Hints.Hud(Tr.Get("blindbox.off", "设置里关掉了盲盒。"));
			}
			else if (!Context.IsMainPlayer)
			{
				Hints.Hud(Tr.Get("blindbox.hostOnly", "联机时盲盒由房主打包、拆开。"));
			}
			else
			{
				Game1.playSound("bigSelect");
				OpenPacking?.Invoke();
			}
			return;
		}
		Item? held = Game1.player.CurrentItem;
		if (BlindBoxContent.KindOf(held) is not string kind || here == null || IsInteractiveTile(here, tile)
			|| e.Cursor.Tile != tile && Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 2.5f && IsInteractiveTile(here, e.Cursor.Tile))
		{
			return;
		}
		_input.Suppress(e.Button);
		if (!Context.IsMainPlayer)
		{
			Hints.Hud(Tr.Get("blindbox.hostOnly", "联机时盲盒由房主打包、拆开。"));
			return;
		}
		here.createQuestionDialogue(Tr.Get("blindbox.askOpen", "自己拆开这个{{box}}吗？", ("box", BlindBoxContent.Name(kind))), here.createYesNoResponses(), (who, answer) =>
		{
			if (answer == "Yes")
			{
				OpenSelf(kind);
			}
		});
	}

	/// <summary>自己拆：摸一件给你（不算进良心指数）。</summary>
	private void OpenSelf(string kind)
	{
		if (!Context.IsMainPlayer)
		{
			return;
		}
		Farmer me = Game1.player;
		Item? held = me.CurrentItem;
		if (BlindBoxContent.KindOf(held) != kind)
		{
			return;
		}
		me.reduceActiveItemByOne();
		Item? prize = Draw(kind);
		Dirty();
		Game1.playSound("leafrustle");
		if (prize == null)
		{
			Hints.Hud(Tr.Get("blindbox.selfEmpty", "盒子是空的：这种盒子的奖池已经摸完了。"));
			return;
		}
		me.holdUpItemThenMessage(prize);
		if (!me.addItemToInventoryBool(prize))
		{
			Game1.createItemDebris(prize, me.getStandingPosition(), -1);
		}
	}

	// ---------------- 调试 ----------------

	/// <summary>调试：aisv_box [dump] | pack &lt;价钱&gt;（把背包第一格那摞拆成一件一件装盒）| open &lt;村民&gt; [种类] | day | table（身边放一张打包台）| menu | stock（背包里的盒子摆上货架）| force [种类]（下一位顾客一定买）| reset（清掉开盒记录和没人买的那几天）| self（自己拆背包里的一盒）。</summary>
	public string Command(string[] args)
	{
		if (State is not BoxState s)
		{
			return "先进存档。";
		}
		string sub = args.Length > 0 ? args[0] : "dump";
		if (!Context.IsMainPlayer && sub is "pack" or "open" or "self" or "reset" or "menu" or "stock" or "table" or "force")
		{
			return Tr.Get("blindbox.hostOnly", "联机时盲盒由房主打包、拆开。");
		}
		switch (sub)
		{
			case "pack" when args.Length > 1 && int.TryParse(args[1], out int price):
			{
				Item? first = Game1.player.Items.FirstOrDefault(Packable);
				if (first == null)
				{
					return "背包里没有能装盒的东西。";
				}
				int n = Math.Min(first.Stack, BoxRules.MaxPrizes);
				List<Item> items = new List<Item>();
				for (int i = 0; i < n; i++)
				{
					items.Add(first.getOne());
				}
				string kind = Pack(items, price);
				if (kind.Length == 0)
				{
					return "打包失败：这一档货池还有剩余，换价会拉低或改变已有盒子的档位。";
				}
				first.Stack -= n;
				if (first.Stack <= 0)
				{
					Game1.player.removeItemFromInventory(first);
				}
				return $"打成 {n} 盒 {kind}。";
			}
			case "open" when args.Length > 1:
			{
				NPC? npc = Game1.getCharacterFromName(args[1]);
				string kind = args.Length > 2 ? args[2] : BoxKinds.All.FirstOrDefault(k => Remaining(k) > 0) ?? BoxKinds.Fair;
				if (npc == null)
				{
					return "没这个人。";
				}
				bool again = Open(npc, kind, Price(kind), npc.currentLocation == Game1.currentLocation ? npc : null);
				return $"{npc.Name} 拆了一盒 {kind}：{s.Log.Last().Item} → {s.Log.Last().Tier}{(again ? "，还想再来一盒" : "")}";
			}
			case "day":
				OnDayStarted();
				break;
			case "table" when Game1.currentLocation is GameLocation here:
			{
				Vector2 at = Game1.player.Tile + new Vector2(1, 0);
				here.furniture.Add(new Furniture(BlindBoxContent.TableId, at));
				return $"在 {at} 放了一张打包台。";
			}
			case "reset":
				s.Log.Clear();
				s.ShunUntil = -1;
				s.SoldToday = 0;
				Dirty();
				OnDayStarted();
				break;
			case "self":
			{
				int at = Enumerable.Range(0, Game1.player.Items.Count).FirstOrDefault(i => BlindBoxContent.IsBox(Game1.player.Items[i]), -1);
				if (at < 0)
				{
					return "背包里没有盲盒。";
				}
				Game1.player.CurrentToolIndex = at;
				OpenSelf(BlindBoxContent.KindOf(Game1.player.Items[at])!);
				return "自己拆了一盒。";
			}
			case "force":
				_force = true;
				_forceKind = args.Length > 1 ? args[1] : "";
				return "下一位能买的顾客一定买一盒。";
			case "menu":
				OpenPacking?.Invoke();
				return "打开了打包台。";
			case "stock" when Game1.currentLocation is GameLocation shop:
			{
				int put = 0;
				foreach (Item box in Game1.player.Items.Where(BlindBoxContent.IsBox).ToList())
				{
					int n = 0;
					foreach (Furniture shelf in shop.furniture.Where(MartShelves.IsShelf).ToList())
					{
						n = Math.Max(0, MartShelves.Add(shelf, (SObject)box, box.Stack, Origins.Farm));
						if (n > 0)
						{
							break;
						}
					}
					put += n;
					box.Stack -= n;
					if (box.Stack <= 0)
					{
						Game1.player.removeItemFromInventory(box);
					}
				}
				MartShelves.RefreshDisplay(shop);
				return $"摆上货架 {put} 盒。";
			}
		}
		return string.Join("；", BoxKinds.All.Select(k => $"{k} 剩 {Remaining(k)} 盒 {Price(k)}g{(Jackpot(k).Length > 0 ? " 头奖 " + Jackpot(k) : "")}"))
			+ $"。今天卖了 {BoxRules.SoldOn(s, Today)}/{BoxRules.DailyCap}，良心指数 {BoxRules.Fairness(s.Log):P0}，客流 ×{TrafficFactor:0.00}，"
			+ (s.ShunUntil > Today ? $"到第 {s.ShunUntil} 天前没人买，" : "")
			+ $"记录 {s.Log.Count} 条：" + string.Join("、", s.Log.TakeLast(5).Select(o => $"{o.Npc}:{o.Kind}:{o.Item}:{o.Tier}"));
	}
}
