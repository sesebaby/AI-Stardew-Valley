using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Companions;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Awareness;
using AISV.Game.Companions.Crew;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.Locations;
using StardewValley.Pathfinding;

namespace AISV.Game.Companions;

/// <summary>
/// 自己的同伴底座（不再依赖 The Stardew Squad）：村民在聊天里说好“跟你去”“帮你干活”，确认（要收钱的先付）后跟着你走——
/// 同一张地图走过来，你进门、坐车、用图腾就跟过去，走散了自己找回来；约好的农活在你身边看得见地一格一格干。
/// 上门帮工时只在约好的那片地里干。只在房主那边跑，每天早上清空；存档、回标题前都放回去。
/// </summary>
public sealed class CrewService : ICrew
{
	private const int FreeTicksBeforeAsking = 20;

	private const int MaxMembers = 3;

	/// <summary>跟着你时，你身边几格内的活顺手干。</summary>
	private const int WorkRadius = 6;

	/// <summary>连着这么多次（每次 15 tick）走不到你身边，就直接挪过来。</summary>
	private const int LostLimit = 24;

	private readonly Func<ModConfig> _config;

	private readonly Func<string, bool> _isBusy;

	private readonly Func<string, int> _hearts;

	private readonly ILog _log;

	private readonly Func<bool> _minesAllowed;

	private readonly CompanionRoster _roster = new CompanionRoster();

	private readonly Queue<PendingOffer> _toConfirm = new Queue<PendingOffer>();

	private readonly Dictionary<string, CrewMember> _members = new Dictionary<string, CrewMember>(StringComparer.OrdinalIgnoreCase);

	private readonly List<NPC> _activeFollowers = new(MaxMembers);

	private readonly List<CrewMember> _tickSnapshot = new(MaxMembers + 4);

	private readonly List<Point> _takenTiles = new(MaxMembers + 2);

	private int _freeTicks;

	private int _ticks;

	public CrewService(Func<ModConfig> config, Func<string, bool> isBusy, Func<string, int> hearts, ILog log, Func<bool>? minesAllowed = null)
	{
		_config = config;
		_isBusy = isBusy;
		_hearts = hearts;
		_log = log;
		_minesAllowed = minesAllowed ?? (() => _config().CrewMinesOn);
		NpcBusy.Register("crew", CrewMark.IsControlled);
	}

	/// <summary>当前下矿战术态（15 秒覆盖后自动归回 None）。</summary>
	public TacticState Tactics { get; } = new();

	public event Action<NPC, Item>? OnRareLoot;

	public event Action<NPC, string, bool>? OnMonsterKilled;

	public event Action<NPC, int>? OnRescueHeal;

	public event Action<NPC>? OnLadderSpotted;

	public event Action<TacticOrder>? OnTacticChanged;

	/// <summary>下达下矿战术指令并通知气泡/UI。</summary>
	public void SetTactic(TacticOrder order)
	{
		Tactics.Set(order, Game1.ticks);
		OnTacticChanged?.Invoke(order);
	}

	/// <summary>当前地图活跃的非上门跟随同伴（复用列表，零每帧分配）。</summary>
	public IReadOnlyList<NPC> ActiveFollowers()
	{
		_activeFollowers.Clear();
		if (!Context.IsWorldReady || Game1.currentLocation == null || _members.Count == 0)
		{
			return _activeFollowers;
		}
		GameLocation current = Game1.currentLocation;
		foreach (CrewMember m in _members.Values)
		{
			if (!m.IsSite && m.Npc.currentLocation == current && CrewMark.IsOurs(m.Npc))
			{
				_activeFollowers.Add(m.Npc);
			}
		}
		return _activeFollowers;
	}

	/// <summary>绘制世界坐标系冒险粒子与同伴钓鱼鱼竿/鱼线/浮漂（稳态零堆分配）。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (!Context.IsWorldReady || b == null)
		{
			return;
		}
		AdventureEffects.DrawWorld(b);
		if (_members.Count == 0)
		{
			return;
		}
		foreach (CrewMember m in _members.Values)
		{
			m.Fish?.Draw(b);
		}
	}

	/// <summary>接管村民前通知日程改写先还原原始标志并静默关闭（由 ScheduleOverlayService 注册）。</summary>
	internal static Action<NPC>? ReleaseOverlay { get; set; }

	/// <summary>和约见共用的提议账本。</summary>
	public OfferLedger Ledger { get; set; } = new OfferLedger();

	/// <summary>约好时间上门的帮工由这里接手（返回 true 就不再问）。</summary>
	public Func<PendingOffer, NPC, bool>? FarmVisit { get; set; }

	/// <summary>离队后走回日程该在的地方（日程改写那边提供）。</summary>
	public Action<NPC>? SendBack { get; set; }

	/// <summary>干活收下来的东西放哪：(东西, 哪位农夫)。没设就放房主背包，放不下掉在村民脚边。</summary>
	public Action<Item, long>? Store { get; set; }

	/// <summary>正在和这位村民说话：先站着别走。</summary>
	public Func<string, bool>? Talking { get; set; }

	/// <summary>联机时只有房主能带同伴（村民只在房主那边动）。</summary>
	public bool IsAvailable => _config().CompanionModuleOn && Context.IsMainPlayer;

	private static int Today => Game1.Date?.TotalDays ?? 0;

	public void OnSaveLoaded()
	{
		ResetDay();
		Tactics.Clear();
		AdventureEffects.Clear();
		FishingPose.Clear();
		SweepMarks();
	}

	public void OnDayStarted()
	{
		ResetDay();
		Tactics.Clear();
		AdventureEffects.Clear();
		FishingPose.Clear();
	}

	/// <summary>玩家切图时立刻停止活跃钓鱼并清理旧地图战斗/挖矿目标，避免新图陆地闪现握竿姿态。</summary>
	public void OnWarped()
	{
		AdventureEffects.Clear();
		if (_members.Count == 0)
		{
			return;
		}
		foreach (CrewMember m in _members.Values)
		{
			if (m.Fish?.IsActive == true)
			{
				m.Fish.Stop();
			}
			if (!m.IsSite)
			{
				m.Mine?.Stop();
			}
		}
	}

	/// <summary>清扫所有地图（含动态生成的矿洞/火山层）NPC 上可能因崩溃或快存残留的自家同伴标记（不动 SquadKey）。</summary>
	private void SweepMarks()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		int cleaned = 0;
		Utility.ForEachLocation(loc =>
		{
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC npc = loc.characters[i];
				if (CrewMark.IsOurs(npc))
				{
					CrewMark.Unmark(npc);
					cleaned++;
				}
			}
			return true;
		}, includeInteriors: true, includeGenerated: true);
		if (cleaned > 0)
		{
			_log.Info($"读档清掉了 {cleaned} 位村民残留的同伴标记。");
		}
	}

	private void ResetDay()
	{
		_members.Clear();
		_roster.Clear();
		_toConfirm.Clear();
		_freeTicks = 0;
	}

	/// <summary>一天结束、存档、回标题、关闭模块：大家都放回去（第二天早上村民本来就各回各家）。</summary>
	public void ReleaseAll(string why, bool walkBack = false)
	{
		foreach (CrewMember m in _members.Values.ToList())
		{
			Leave(m, walkBack, why);
		}
		Tactics.Clear();
		AdventureEffects.Clear();
	}

	/// <summary>跟着农夫的村民：世界信息里多一行。</summary>
	public string PromptLine(string npc) => CrewMark.IsControlled(npc) ? _roster.PromptLine(npc, Today) : "";

	// ---------------- AI 提议 ----------------

	public void Enqueue(PendingOffer offer)
	{
		if (offer.Type is OfferLedger.Follow or OfferLedger.Work && !_toConfirm.Contains(offer))
		{
			_toConfirm.Enqueue(offer);
		}
	}

	public void OnUpdateTicked()
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer)
		{
			return;
		}
		AdventureEffects.Update(1f / 60f);
		if (!IsAvailable)
		{
			if (_members.Count > 0)
			{
				ReleaseAll("同伴模块关闭", walkBack: true);
			}
			while (_toConfirm.Count > 0)
			{
				Ledger.Resolve(_toConfirm.Dequeue().Id);
			}
			return;
		}
		_ticks++;
		if (_members.Count > 0)
		{
			if (_ticks % 4 == 0)
			{
				TickFastHelpers();
			}
			if (_ticks % 15 == 0)
			{
				TickAll();
			}
		}
		if (_toConfirm.Count == 0)
		{
			return;
		}
		if (!Context.IsPlayerFree || Game1.activeClickableMenu != null || Game1.dialogueUp || Game1.eventUp)
		{
			_freeTicks = 0;
			return;
		}
		if (++_freeTicks >= FreeTicksBeforeAsking)
		{
			_freeTicks = 0;
			Ask(_toConfirm.Dequeue());
		}
	}

	private void SnapshotMembers()
	{
		_tickSnapshot.Clear();
		foreach (CrewMember m in _members.Values)
		{
			_tickSnapshot.Add(m);
		}
	}

	private void TickFastHelpers()
	{
		if (Game1.eventUp)
		{
			foreach (CrewMember m in _members.Values)
			{
				if (m.Fish?.IsActive == true)
				{
					m.Fish.Stop();
				}
				if (m.Mine?.IsActive == true)
				{
					m.Mine.Stop();
				}
			}
			return;
		}
		SnapshotMembers();
		TacticOrder activeTactic = Tactics.Active(Game1.ticks);
		for (int i = 0; i < _tickSnapshot.Count; i++)
		{
			CrewMember m = _tickSnapshot[i];
			if (m.IsSite || !_members.ContainsKey(m.Npc.Name))
			{
				continue;
			}
			try
			{
				TickFastMember(m, activeTactic);
			}
			catch (Exception ex)
			{
				_log.Warn($"同伴 {m.Npc.Name} 冒险行为出错，先放回去：{ex.Message}");
				Leave(m, walkBack: true, "出错");
			}
		}
	}

	private void TickFastMember(CrewMember m, TacticOrder activeTactic)
	{
		NPC npc = m.Npc;
		if (npc.currentLocation == null || !CrewMark.IsOurs(npc))
		{
			return;
		}
		if (Talking?.Invoke(npc.Name) == true)
		{
			m.Fish?.Stop();
			m.Mine?.Stop();
			npc.Halt();
			return;
		}
		bool minesAllowed = _minesAllowed();
		if (!minesAllowed)
		{
			if (m.Mine?.IsActive == true)
			{
				m.Mine.Stop();
			}
			if (npc.currentLocation is MineShaft or VolcanoDungeon)
			{
				EvacuateFromDungeon(npc, toHome: false);
				if (!m.Waiting)
				{
					m.Waiting = true;
					Say(npc, Tr.Get("crew.waitMineLines", "矿洞我就不下去了，在这儿等你。|你下去小心点，我在上面等你。"));
				}
				if (m.Task is "mine" or "fight")
				{
					DemoteMineTaskToFollow(m);
				}
				return;
			}
			if (m.Task is "mine" or "fight")
			{
				DemoteMineTaskToFollow(m);
				return;
			}
		}
		Farmer? leader = FindLeader(m.Leader);
		if (leader?.currentLocation == null || leader.isInBed.Value)
		{
			if (m.Fish?.IsActive == true)
			{
				m.Fish.Stop();
			}
			if (m.Mine?.IsActive == true)
			{
				m.Mine.Stop();
			}
			return;
		}
		GameLocation here = npc.currentLocation;
		GameLocation there = leader.currentLocation;
		if (here != there)
		{
			if (m.Fish?.IsActive == true)
			{
				m.Fish.Stop();
			}
			if (m.Mine?.IsActive == true)
			{
				m.Mine.Stop();
			}
			// 领队刚下到新的矿洞/火山层：在快节拍直接安全传送跟下楼，不等 15 tick。
			if (there is MineShaft or VolcanoDungeon && minesAllowed)
			{
				Seeker.Result r = m.Escort.Tick(leader, anywhere: true, closeTiles: activeTactic == TacticOrder.Guard ? 1 : 2);
				if (r == Seeker.Result.Entered)
				{
					m.Waiting = false;
					m.LostChecks = 0;
				}
			}
			return;
		}
		if (here is MineShaft or VolcanoDungeon)
		{
			npc.farmerPassesThrough = true;
		}
		if (m.Mine != null && m.Mine.ShouldRun(here, minesAllowed))
		{
			CollectTaken(here, npc);
			if (m.Mine.Tick(here, leader, activeTactic, _takenTiles, minesAllowed))
			{
				if (m.Fish?.IsActive == true)
				{
					m.Fish.Stop();
				}
				m.LostChecks = 0;
				return;
			}
		}
		if (m.Fish != null)
		{
			if (Vector2.Distance(npc.Tile, leader.Tile) <= WorkRadius + 3f)
			{
				int totalFishers = CollectTakenAndFishers(here, npc);
				if (m.Fish.Tick(here, leader, WorkRadius, totalFishers, _takenTiles))
				{
					m.LostChecks = 0;
				}
			}
			else if (m.Fish.IsActive)
			{
				m.Fish.Stop();
			}
		}
	}

	private void TickAll()
	{
		SnapshotMembers();
		for (int i = 0; i < _tickSnapshot.Count; i++)
		{
			CrewMember m = _tickSnapshot[i];
			if (!_members.ContainsKey(m.Npc.Name))
			{
				continue;
			}
			try
			{
				Tick(m);
			}
			catch (Exception ex)
			{
				_log.Warn($"同伴 {m.Npc.Name} 出错，先放回去：{ex.Message}");
				Leave(m, walkBack: true, "出错");
			}
		}
	}

	private static Farmer? FindLeader(long leaderId)
	{
		if (Game1.player != null && Game1.player.UniqueMultiplayerID == leaderId)
		{
			return Game1.player;
		}
		foreach (Farmer f in Game1.getOnlineFarmers())
		{
			if (f.UniqueMultiplayerID == leaderId)
			{
				return f;
			}
		}
		return null;
	}

	private List<Point> CollectTaken(GameLocation loc, NPC self)
	{
		_takenTiles.Clear();
		foreach (CrewMember other in _members.Values)
		{
			if (other.Npc != self && other.Npc.currentLocation == loc)
			{
				Point current = other.Npc.TilePoint;
				_takenTiles.Add(current);
				if (other.Npc.controller is PathFindController pfc && pfc.endPoint != Point.Zero && pfc.endPoint != current)
				{
					_takenTiles.Add(pfc.endPoint);
				}
			}
		}
		return _takenTiles;
	}

	private int CollectTakenAndFishers(GameLocation loc, NPC self)
	{
		_takenTiles.Clear();
		int fishers = 0;
		foreach (CrewMember other in _members.Values)
		{
			if (other.Npc.currentLocation != loc)
			{
				continue;
			}
			if (other.Fish is { IsActive: true })
			{
				fishers++;
			}
			if (other.Npc != self)
			{
				Point current = other.Npc.TilePoint;
				_takenTiles.Add(current);
				if (other.Npc.controller is PathFindController pfc && pfc.endPoint != Point.Zero && pfc.endPoint != current)
				{
					_takenTiles.Add(pfc.endPoint);
				}
			}
		}
		return Math.Max(1, fishers);
	}

	private void Ask(PendingOffer p)
	{
		NPC? npc = Game1.getCharacterFromName(p.Npc);
		if (npc == null || !IsAvailable || p.ExpiresDay < Today)
		{
			_log.Debug($"{p.Npc} 的提议问之前就作废了。");
			Ledger.Resolve(p.Id);
			return;
		}
		if (p.Type == OfferLedger.Work && (!ChoreRunner.Supports(p.Task) || (!_minesAllowed() && p.Task is "mine" or "fight")))
		{
			_log.Debug($"{p.Npc} 的干活提议（{p.Task}）暂不支持，已忽略。");
			Ledger.Resolve(p.Id);
			return;
		}
		if (FarmVisit?.Invoke(p, npc) == true)
		{
			return;
		}
		string name = Display(npc);
		string summary = TextTools.CleanForGame(p.Summary);
		if (_members.TryGetValue(npc.Name, out CrewMember? already))
		{
			if (p.Type != OfferLedger.Work || already.IsSite)
			{
				Ledger.Resolve(p.Id);
				return;
			}
			if (p.Price > 0 && !_roster.PaidToday(npc.Name, Today))
			{
				string payQuestion = Tr.Get("crew.proposalWorkPaid", "{{name}}说要帮你干活：{{summary}}（今天收 {{price}}g）", ("name", name), ("summary", summary), ("price", p.Price));
				AskToPay(npc, payQuestion, p.Price, () =>
				{
					Ledger.Resolve(p.Id);
					if (!_members.TryGetValue(npc.Name, out CrewMember? current) || current.IsSite)
					{
						Refund(p.Price);
						return;
					}
					_roster.SetJob(npc.Name, p.Task, Today, p.Price);
					_roster.MarkPaid(npc.Name, Today);
					Rejoin(current, p.Task);
				}, () => Ledger.Resolve(p.Id));
				return;
			}
			Ledger.Resolve(p.Id);
			int keepPrice = _roster.JobPrice(npc.Name, Today) ?? 0;
			_roster.SetJob(npc.Name, p.Task, Today, keepPrice);
			Rejoin(already, p.Task);
			return;
		}
		string question = p.Type == OfferLedger.Follow
			? Tr.Get("crew.proposalFollow", "{{name}}想跟你一起去：{{summary}}", ("name", name), ("summary", summary))
			: p.Price > 0
				? Tr.Get("crew.proposalWorkPaid", "{{name}}说要帮你干活：{{summary}}（今天收 {{price}}g）", ("name", name), ("summary", summary), ("price", p.Price))
				: Tr.Get("crew.proposalWork", "{{name}}说要帮你干活：{{summary}}", ("name", name), ("summary", summary));
		AskToPay(npc, question, p.Price, () =>
		{
			Ledger.Resolve(p.Id);
			string task = p.Type == OfferLedger.Work ? p.Task : OfferLedger.Follow;
			_roster.SetJob(npc.Name, task, Today, p.Price);
			if (p.Price > 0)
			{
				_roster.MarkPaid(npc.Name, Today);
			}
			// 村民在对话里已经说好了，不用再说一遍。
			if (Join(npc, task, Game1.player, out string why))
			{
				Game1.addHUDMessage(new HUDMessage(Tr.Get("crew.joined", "{{name}}跟着你了。", ("name", name)), HUDMessage.newQuest_type));
				return;
			}
			_roster.RemoveJob(npc.Name);
			Refund(p.Price);
			Game1.addHUDMessage(new HUDMessage(why, HUDMessage.error_type));
		}, () => Ledger.Resolve(p.Id));
	}

	/// <summary>"好（价格）" / "不用了"。钱不够算不答应。</summary>
	private void AskToPay(NPC npc, string question, int price, Action accepted, Action? declined = null)
	{
		Response[] answers =
		{
			new Response("yes", price > 0 ? Tr.Get("crew.yesPaid", "好（{{price}}g）", ("price", price)) : Tr.Get("crew.yes", "好啊")),
			new Response("no", Tr.Get("crew.no", "不用了"))
		};
		Game1.currentLocation.createQuestionDialogue(question, answers, (who, answer) =>
		{
			if (answer != "yes")
			{
				declined?.Invoke();
				return;
			}
			if (price > 0)
			{
				if (who.Money < price)
				{
					Game1.addHUDMessage(new HUDMessage(Tr.Get("crew.notEnoughMoney", "钱不够：要 {{price}}g。", ("price", price)), HUDMessage.error_type));
					declined?.Invoke();
					return;
				}
				who.Money -= price;
				Game1.playSound("purchaseClick");
				_log.Debug($"付给 {npc.Name} {price}g，今天帮忙。");
			}
			accepted();
		});
	}

	private static void Refund(int price)
	{
		if (price > 0)
		{
			Game1.player.Money += price;
		}
	}

	// ---------------- 入队、离队 ----------------

	/// <summary>校验村民是否可直接入队（不修改状态；允许从独立冒险家偶遇租约平滑转正）。</summary>
	public bool CanJoinDirect(NPC? npc, Farmer? who, out string reason)
	{
		if (!IsAvailable)
		{
			reason = Tr.Get("crew.unavailable", "当前无法招募同伴。");
			return false;
		}
		if (npc == null || who == null)
		{
			reason = Tr.Get("crew.busy", "{{name}}现在有事，走不开。", ("name", npc == null ? "" : Display(npc)));
			return false;
		}
		if (npc is Pet || Kids.IsChild(npc) || ChildSafety.IsChild(npc.Name, npc.Age) || NpcBusy.IsStandIn(npc))
		{
			reason = Tr.Get("crew.busy", "{{name}}现在有事，走不开。", ("name", Display(npc)));
			return false;
		}
		if (_members.ContainsKey(npc.Name) || CrewMark.IsControlled(npc))
		{
			reason = Tr.Get("crew.alreadyJoined", "{{name}}已经在你的小队里了。", ("name", Display(npc)));
			return false;
		}
		if (_members.Count(m => !m.Value.IsSite) >= MaxMembers)
		{
			reason = Tr.Get("crew.full", "你的小队已经满了。");
			return false;
		}
		if (who.currentLocation is MineShaft or VolcanoDungeon && !_minesAllowed())
		{
			reason = Tr.Get("crew.minesDisabled", "已关闭同伴下矿功能，暂时无法在矿洞中同行。");
			return false;
		}
		bool heldByEncounter = NpcBusy.IsHeld(npc.Name, AdventurerEncounterService.EncounterReason);
		bool busy = heldByEncounter ? NpcBusy.IsBySources(npc.Name) : _isBusy(npc.Name);
		if (busy)
		{
			reason = Tr.Get("crew.busy", "{{name}}现在有事，走不开。", ("name", Display(npc)));
			return false;
		}
		reason = "";
		return true;
	}

	/// <summary>直接招募村民入队（跳过对话提议确认，供独立冒险家偶遇现场同行使用）。</summary>
	public bool JoinDirect(NPC npc, string mode, Farmer who, out string reason)
	{
		if (!CanJoinDirect(npc, who, out reason))
		{
			return false;
		}
		string task = string.IsNullOrWhiteSpace(mode) ? OfferLedger.Follow : mode.Trim().ToLowerInvariant();
		if (task is "mine" or "fight" && !_minesAllowed())
		{
			task = OfferLedger.Follow;
		}
		_roster.SetJob(npc.Name, task, Today, 0);
		if (Join(npc, task, who, out reason))
		{
			return true;
		}
		_roster.RemoveJob(npc.Name);
		return false;
	}

	/// <summary>跟着 leader 走；task 是约好的农活（"follow" 就只陪着）。</summary>
	private bool Join(NPC npc, string task, Farmer leader, out string why)
	{
		why = Tr.Get("crew.full", "你的小队已经满了。");
		if (_members.Count(m => !m.Value.IsSite) >= MaxMembers)
		{
			return false;
		}
		if (CrewMark.IsControlled(npc) || _isBusy(npc.Name) || npc is Pet || Kids.IsChild(npc) || ChildSafety.IsChild(npc.Name, npc.Age))
		{
			why = Tr.Get("crew.busy", "{{name}}现在有事，走不开。", ("name", Display(npc)));
			return false;
		}
		ReleaseOverlay?.Invoke(npc);
		CrewMember m = CreateFollower(npc, task, leader.UniqueMultiplayerID);
		Add(m);
		_log.Info($"{npc.Name} 跟着农夫了（{task}）。");
		return true;
	}

	private void Add(CrewMember m)
	{
		m.Hold();
		CrewMark.Mark(m.Npc, m.Leader);
		_members[m.Npc.Name] = m;
		_roster.OnJoined(m.Npc.Name, Game1.timeOfDay);
	}

	/// <summary>已经跟着的人又答应帮另一样活：换手上的活。</summary>
	private void Rejoin(CrewMember old, string task)
	{
		int? joinedAt = _roster.JoinedAt(old.Npc.Name);
		old.Release();
		_members.Remove(old.Npc.Name);
		Add(CreateFollower(old.Npc, task, old.Leader));
		if (joinedAt is int t)
		{
			_roster.OnJoined(old.Npc.Name, t);
		}
	}

	private CrewMember CreateFollower(NPC npc, string task, long leaderId)
	{
		string norm = (task ?? OfferLedger.Follow).Trim().ToLowerInvariant();
		ChoreRunner? chores = Chores(npc, norm, leaderId);
		FishHelper? fish = norm == "fish" ? new FishHelper(npc, Keep) : null;
		MineHelper mine = new MineHelper(
			npc,
			norm,
			onRareLoot: (who, item) => OnRareLoot?.Invoke(who, item),
			onMonsterKilled: (who, name, isBig) => OnMonsterKilled?.Invoke(who, name, isBig),
			onRescueHeal: (who, amount) => OnRescueHeal?.Invoke(who, amount),
			onLadderSpotted: who => OnLadderSpotted?.Invoke(who));
		return new CrewMember(npc, leaderId, norm, chores, fish, mine, _minesAllowed);
	}

	private ChoreRunner? Chores(NPC npc, string task, long farmer, IReadOnlyCollection<Vector2>? only = null) =>
		ChoreRunner.IsFarmTask(task) ? new ChoreRunner(npc, task, item => Keep(npc, item, farmer)) { Only = only == null || task == "animals" ? null : new HashSet<Vector2>(only) } : null;

	private void Keep(NPC npc, Item item, long farmer)
	{
		if (Store != null)
		{
			Store(item, farmer);
			return;
		}
		if (!Game1.player.addItemToInventoryBool(item))
		{
			Game1.createItemDebris(item, npc.getStandingPosition(), -1, npc.currentLocation);
		}
	}

	private void Leave(CrewMember m, bool walkBack, string why)
	{
		_members.Remove(m.Npc.Name);
		m.Release();
		if (m.Npc.currentLocation is MineShaft or VolcanoDungeon)
		{
			EvacuateFromDungeon(m.Npc, toHome: !walkBack);
		}
		CrewMark.Unmark(m.Npc);
		_roster.OnLeft(m.Npc.Name);
		_roster.RemoveSite(m.Npc.Name);
		_roster.RemoveJob(m.Npc.Name);
		_log.Debug($"{m.Npc.Name} 离队（{why}）{(m.Chores is ChoreRunner c ? $"，干了 {c.Done} 处" : "")}。");
		if (walkBack && m.Npc.currentLocation != null)
		{
			SendBack?.Invoke(m.Npc);
		}
	}

	/// <summary>运行时关闭下矿开关后，将矿外 mine/fight 同伴静默切换回普通跟随，保留等待状态与当日酬劳记录。</summary>
	private void DemoteMineTaskToFollow(CrewMember m)
	{
		if (m.IsSite || m.Task is not ("mine" or "fight"))
		{
			return;
		}
		bool wasWaiting = m.Waiting;
		int keepPrice = _roster.JobPrice(m.Npc.Name, Today) ?? 0;
		_roster.SetJob(m.Npc.Name, OfferLedger.Follow, Today, keepPrice);
		Rejoin(m, OfferLedger.Follow);
		if (_members.TryGetValue(m.Npc.Name, out CrewMember? updated))
		{
			updated.Waiting = wasWaiting;
		}
		_log.Debug($"下矿开关已关闭，同伴 {m.Npc.Name} 已静默切换为普通跟随。");
	}

	/// <summary>将滞留在动态矿层/火山地牢的同伴立刻安全传出至永久地图，防止跨夜/离队/拒入时被引擎销毁失踪。</summary>
	private void EvacuateFromDungeon(NPC npc, bool toHome)
	{
		GameLocation? cur = npc.currentLocation;
		if (cur is not (MineShaft or VolcanoDungeon))
		{
			return;
		}
		try
		{
			GameLocation? dest = null;
			Point spot = Point.Zero;
			if (!toHome)
			{
				if (cur is VolcanoDungeon)
				{
					dest = Game1.getLocationFromName("IslandNorth");
					spot = new Point(40, 24);
				}
				else
				{
					dest = Game1.getLocationFromName("Mine");
					spot = new Point(23, 8);
				}
			}
			if (dest == null)
			{
				Farmer? spouseFarmer = npc.getSpouse();
				if (spouseFarmer == null && Game1.player != null && string.Equals(Game1.player.spouse, npc.Name, StringComparison.OrdinalIgnoreCase))
				{
					spouseFarmer = Game1.player;
				}
				if (spouseFarmer != null)
				{
					FarmHouse? house = Utility.getHomeOfFarmer(spouseFarmer);
					if (house != null)
					{
						dest = house;
						spot = house.getEntryLocation();
					}
				}
				if (dest == null && !string.IsNullOrEmpty(npc.DefaultMap))
				{
					GameLocation? def = Game1.getLocationFromName(npc.DefaultMap);
					if (def != null && def is not (MineShaft or VolcanoDungeon))
					{
						dest = def;
						spot = new Point((int)(npc.DefaultPosition.X / 64f), (int)(npc.DefaultPosition.Y / 64f));
					}
				}
				if (dest == null)
				{
					dest = Game1.getLocationFromName("Town");
					spot = new Point(28, 67);
				}
			}
			if (dest == null)
			{
				return;
			}
			if (dest.Map?.Layers.Count > 0)
			{
				int w = Math.Max(1, dest.Map.Layers[0].LayerWidth);
				int h = Math.Max(1, dest.Map.Layers[0].LayerHeight);
				spot = new Point(Math.Clamp(spot.X, 0, w - 1), Math.Clamp(spot.Y, 0, h - 1));
			}
			Point safe = Seeker.OpenNear(dest, spot, npc, taken: CollectTaken(dest, npc)) ?? spot;
			Seeker.Put(npc, dest, safe, playDoorSound: false);
			_log.Debug($"{npc.Name} 已从动态地下城 {cur.NameOrUniqueName} 安全撤离至 {dest.NameOrUniqueName}({safe.X},{safe.Y})。");
		}
		catch (Exception ex)
		{
			_log.Warn($"同伴 {npc.Name} 撤离地下城失败：{ex.Message}");
		}
	}

	/// <summary>帮工页上“先回去”：说一句、走回日程。</summary>
	public bool SendHome(string npc)
	{
		if (!_members.TryGetValue(npc, out CrewMember? m) || m.IsSite)
		{
			return false;
		}
		Say(m.Npc, Tr.Get("crew.byeLines", "那我先回去啦。|好，有事再叫我。|今天就到这儿，我回去了。"));
		Leave(m, walkBack: true, "叫先回去");
		Game1.addHUDMessage(new HUDMessage(Tr.Get("crew.sentHome", "{{name}}先回去了。", ("name", Display(m.Npc))), HUDMessage.newQuest_type));
		return true;
	}

	// ---------------- 上门帮工 ----------------

	public bool StartSiteWork(NPC npc, string task, string location, Point center, int radius, IReadOnlyCollection<Vector2>? tiles = null)
	{
		if (!IsAvailable || !ChoreRunner.IsFarmTask(task))
		{
			return false;
		}
		if (CrewMark.IsControlled(npc))
		{
			_log.Debug($"{npc.Name} 已经被带着，不能在农场上干活。");
			return false;
		}
		ReleaseOverlay?.Invoke(npc);
		_roster.SetJob(npc.Name, task, Today, 0);
		_roster.AddSite(npc.Name);
		Add(new CrewMember(npc, Game1.player.UniqueMultiplayerID, task, Chores(npc, task, 0, tiles))
		{
			SiteLocation = location,
			SiteCenter = center,
			SiteRadius = radius
		});
		return true;
	}

	/// <summary>干完、到点或你让他走：原地离队，之后由帮工那边送回日程。</summary>
	public void EndSiteWork(NPC npc)
	{
		if (_members.TryGetValue(npc.Name, out CrewMember? m) && m.IsSite)
		{
			Leave(m, walkBack: false, "帮工结束");
		}
	}

	public IReadOnlyList<(string Npc, string Task, int Price, int? JoinedAt, bool Site)> Members() =>
		_members.Values.Select(m => (m.Npc.Name, _roster.JobTask(m.Npc.Name, Today) ?? "", _roster.JobPrice(m.Npc.Name, Today) ?? 0, _roster.JoinedAt(m.Npc.Name), m.IsSite)).ToList();

	// ---------------- 每 15 tick ----------------

	private void Tick(CrewMember m)
	{
		if (Game1.eventUp)
		{
			return;
		}
		NPC npc = m.Npc;
		if (npc.currentLocation == null || !CrewMark.IsOurs(npc))
		{
			Leave(m, walkBack: false, "不见了");
			return;
		}
		if (Talking?.Invoke(npc.Name) == true)
		{
			npc.Halt();
			return;
		}
		if (m.IsSite)
		{
			GameLocation? site = Game1.getLocationFromName(m.SiteLocation);
			if (site == null || m.Chores?.Tick(site, m.SiteCenter, m.SiteRadius) != true)
			{
				if (site == null && m.Chores?.IsActive == true)
				{
					m.Chores.Stop();
				}
				npc.Halt();
			}
			return;
		}
		Farmer? leader = FindLeader(m.Leader);
		if (leader?.currentLocation == null)
		{
			Leave(m, walkBack: true, "农夫不在了");
			return;
		}
		if (leader.isInBed.Value)
		{
			if (m.Chores?.IsActive == true)
			{
				m.Chores.Stop();
			}
			if (m.Fish?.IsActive == true)
			{
				m.Fish.Stop();
			}
			if (m.Mine?.IsActive == true)
			{
				m.Mine.Stop();
			}
			npc.Halt();
			return;
		}
		GameLocation here = npc.currentLocation;
		if (here is MineShaft or VolcanoDungeon)
		{
			npc.farmerPassesThrough = true;
		}
		if (m.Waiting && here == leader.currentLocation)
		{
			Say(npc, Tr.Get("crew.backLines", "回来啦？走吧。|你可算出来了。"));
			m.Waiting = false;
		}
		if (here == leader.currentLocation && (m.Mine?.IsActive == true || m.Fish?.IsActive == true))
		{
			m.LostChecks = 0;
			return;
		}
		if (m.Chores != null)
		{
			if (leader.currentLocation == here && Vector2.Distance(npc.Tile, leader.Tile) <= WorkRadius + 2 && m.Chores.Tick(here, leader.TilePoint, WorkRadius))
			{
				m.LostChecks = 0;
				return;
			}
			if (m.Chores.IsActive)
			{
				m.Chores.Stop();
			}
		}
		int closeTiles = Tactics.Active(Game1.ticks) == TacticOrder.Guard ? 1 : 2;
		switch (m.Escort.Tick(leader, anywhere: true, closeTiles: closeTiles))
		{
			case Seeker.Result.Refused:
				if (npc.currentLocation is MineShaft or VolcanoDungeon)
				{
					if (m.Mine?.IsActive == true)
					{
						m.Mine.Stop();
					}
					EvacuateFromDungeon(npc, toHome: false);
				}
				if (!m.Waiting)
				{
					m.Waiting = true;
					Say(npc, leader.currentLocation is MineShaft or VolcanoDungeon
						? Tr.Get("crew.waitMineLines", "矿洞我就不下去了，在这儿等你。|你下去小心点，我在上面等你。")
						: Tr.Get("crew.waitOutsideLines", "我在外面等你。|你去吧，我在门口等着。"));
				}
				return;
			case Seeker.Result.Lost:
				if (++m.LostChecks >= LostLimit)
				{
					// 走散了：直接挪到你身边（矿洞/火山内走安全落脚点搜索）。
					if (leader.currentLocation is MineShaft or VolcanoDungeon)
					{
						Point s = Seeker.SafeDungeonLanding(leader.currentLocation, leader.TilePoint, CollectTaken(leader.currentLocation, npc));
						Seeker.Put(npc, leader.currentLocation, s, playDoorSound: false);
						_log.Debug($"{npc.Name} 矿洞走散了，安全挪回农夫身边。");
					}
					else if (Seeker.OpenNear(leader.currentLocation, leader.TilePoint, npc, avoid: leader.TilePoint, taken: CollectTaken(leader.currentLocation, npc)) is Point s)
					{
						Seeker.Put(npc, leader.currentLocation, s);
						_log.Debug($"{npc.Name} 走散了，挪回农夫身边。");
					}
					m.LostChecks = 0;
				}
				return;
		}
		if (m.Waiting && npc.currentLocation == leader.currentLocation)
		{
			Say(npc, Tr.Get("crew.backLines", "回来啦？走吧。|你可算出来了。"));
			m.Waiting = false;
		}
		m.LostChecks = 0;
	}

	private static void Say(NPC npc, string lines)
	{
		string[] options = lines.Split('|');
		NpcSpeech.Say(npc, TextTools.CleanForGame(options[Game1.random.Next(options.Length)]));
	}

	private static string Display(NPC npc)
	{
		string text = TextTools.CleanForGame(npc.displayName ?? "");
		return text.Length > 0 ? text : npc.Name;
	}

	// ---------------- 调试 ----------------

	/// <summary>aisv_crew 命令。</summary>
	public string Command(string[] args)
	{
		string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
		if (mode == "tactic" && args.Length >= 2)
		{
			TacticOrder order = args[1].ToLowerInvariant() switch
			{
				"heal" => TacticOrder.Heal,
				"focus" => TacticOrder.Focus,
				"guard" => TacticOrder.Guard,
				"retreat" => TacticOrder.Retreat,
				_ => TacticOrder.None
			};
			SetTactic(order);
			return $"下矿战术已切换为 {order}。";
		}
		NPC? npc = args.Length > 1 ? Game1.getCharacterFromName(args[1]) : null;
		if (args.Length > 1 && npc == null)
		{
			return "找不到村民 " + args[1];
		}
		switch (mode)
		{
			case "offer" when npc != null && args.Length >= 3:
			{
				NpcProposal proposal = new NpcProposal { Type = args[2], Task = args.Length > 3 ? args[3] : "", Summary = args.Length > 4 ? string.Join(" ", args.Skip(4)) : "今天我陪你。" };
				PendingOffer? offer = Ledger.Review(npc.Name, proposal, Today, _hearts(npc.Name), IsPartner(npc.Name), ChildSafety.IsChild(npc.Name, npc.Age), out string reason);
				if (offer == null)
				{
					return "没收下：" + reason;
				}
				Enqueue(offer);
				return $"收下了：{offer.Price}g{(IsAvailable ? "" : "（同伴不可用）")}";
			}
			case "join" when npc != null:
			{
				string task = args.Length > 2 ? args[2] : OfferLedger.Follow;
				_roster.SetJob(npc.Name, task, Today, 0);
				return Join(npc, task, Game1.player, out string why) ? $"{npc.Name} 跟上了（{task}）" : "没跟上：" + why;
			}
			case "leave" when npc != null:
				return SendHome(npc.Name) ? $"{npc.Name} 回去了" : $"{npc.Name} 不在队里";
			case "check" when npc != null:
				return $"{npc.Name}：记号 {CrewMark.IsControlled(npc)}，有事 {_isBusy(npc.Name)}；提示：{PromptLine(npc.Name)}";
		}
		return $"同伴{(IsAvailable ? "可用" : "不可用")}，提议{(_config().VillagersOfferHelp ? "开" : "关")}，下矿{(_minesAllowed() ? "开" : "关")}，战术 {Tactics.Active(Game1.ticks)}；队员："
			+ string.Join("、", _members.Values.Select(m => $"{m.Npc.Name}({_roster.JobTask(m.Npc.Name, Today) ?? "-"}{(m.IsSite ? "，帮工" : "")}，{m.Npc.currentLocation?.NameOrUniqueName}({m.Npc.TilePoint.X},{m.Npc.TilePoint.Y})，农活 {m.Chores?.Done ?? 0}，冒险 {m.Mine?.Done ?? 0}，走不到 {m.Chores?.Skipped ?? 0})"))
			+ $"；待确认 {_toConfirm.Count}，账本待办 {Ledger.Pending(Today).Count}，收 {Ledger.AcceptedCount} 拒 {Ledger.RejectedCount}。";
	}

	private static bool IsPartner(string npc) =>
		Game1.player != null && Game1.player.friendshipData.TryGetValue(npc, out Friendship? f) && (f.IsMarried() || f.IsDating() || f.IsEngaged());
}
