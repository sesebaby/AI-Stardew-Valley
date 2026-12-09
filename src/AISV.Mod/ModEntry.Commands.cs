using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Consequences;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Family;
using AISV.Core.Group;
using AISV.Core.Messenger;
using AISV.Core.Persona;
using AISV.Core.Social.Personality;
using AISV.Core.Prompts;
using AISV.Core.Scenes;
using AISV.Core.Storage;
using AISV.Core.Stories;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Approach;
using AISV.Game.Companions;
using AISV.Game.Life;
using AISV.Game.Consequences;
using AISV.Game.Awareness;
using AISV.Game.Dialogue;
using AISV.Game.Favors;
using AISV.Game.Festivals;
using AISV.Game.Group;
using AISV.Game.Looks;
using AISV.Game.Messenger;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Outings;
using AISV.Game.Scenes;
using AISV.Game.Social;
using AISV.Game.Stories;
using AISV.Game.World;
using AISV.UI;
using AISV.UI.Dialogue;
using AISV.UI.Group;
using AISV.UI.Shell;
using AISV.UI.Theme;
using HarmonyLib;
using AISV.Integrations.Gmcm;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace AISV.Mod;

/// <summary>控制台调试命令（aisv_*）的实现；命令在 Entry 里注册。</summary>
public sealed partial class ModEntry
{
	/// <summary>信要等存档里有了才能寄；其余交给礼物服务。</summary>
	private void GiftCommand(string[] args, Func<string, object, string> debugFile)
	{
		if (!Context.IsWorldReady)
		{
			_log.Info("先进存档。");
			return;
		}
		_log.Info(args.Length > 1 && args[0].Equals("letter", StringComparison.OrdinalIgnoreCase) ? _social.QueueTestGiftLetter(args[1]) : _gifts.Command(args, debugFile));
	}

	/// <summary>自检里各功能的状态；没进存档时只有最近的 AI 失败。</summary>
	private IEnumerable<SelfCheck.Section> SelfCheckFeatures()
	{
		yield return new("最近的 AI 失败", () => _ai.RecentFailures.Count == 0
			? (SelfCheck.Level.Ok, "这次开游戏以来没有。")
			: (SelfCheck.Level.Warn, string.Join("\n", _ai.RecentFailures.Select(f => $"{f.When} {f.Request} {f.Kind}：{f.Message}"))));
		if (!Context.IsWorldReady)
		{
			yield break;
		}
		yield return new("存档数据", _selfCheck.SaveFiles);
		yield return new("小超市", () => (SelfCheck.Level.Ok, _config.FarmerMart ? StoreCommand(new[] { "dump" }) : "没开。"));
		yield return new("做错事的后果", () => (SelfCheck.Level.Ok, _consequences.Command(new[] { "strikes" }) + "\n最近的记录：\n" + _consequences.Command(Array.Empty<string>())));
		yield return new("村民的人生", () => (SelfCheck.Level.Ok, _life.Command(Array.Empty<string>())));
		yield return new("孩子", () => (SelfCheck.Level.Ok, Kids.All().Any() ? _kidGrowth.Describe() : "没有孩子。"));
		yield return new("联机", () => _selfCheck.Peers(_net.Command(Array.Empty<string>(), Enumerable.Empty<string>)));
	}

	/// <summary>aisv_child stage | grow | school | traits。</summary>
	private string ChildGrowthCommand(string[] args)
	{
		switch (args[0])
		{
			case "stage" when args.Length >= 3:
			{
				if (!Context.IsMainPlayer)
				{
					return "阶段只能在房主那边改。";
				}
				if (Kids.All().FirstOrDefault(k => k.Name.Equals(args[1], StringComparison.OrdinalIgnoreCase)) is not StardewValley.Characters.Child kid || kid.Age < 3)
				{
					return "没有这个会走路的孩子：" + args[1];
				}
				_kidGrowth.SetStage(kid, KidStages.Parse(args[2]));
				return $"{kid.Name} 现在是 {KidGrowthService.Stage(kid)}。";
			}
			case "grow":
				// 调试：所有孩子按天数立刻长一档（和每天早上一样）
				foreach (StardewValley.Characters.Child kid in Kids.All().Where(k => k.Age >= 3))
				{
					_kidGrowth.SetStage(kid, GrowthRules.Step(KidGrowthService.Stage(kid), KidStages.Teen));
				}
				return _kidGrowth.Describe();
			case "school":
				_kidGrowth.OnDayStarted();
				return _kidGrowth.Describe();
			default:
				return _kidGrowth.Describe();
		}
	}

	private string SpouseCommand(string[] args)
	{
		switch (args.Length > 0 ? args[0] : "dump")
		{
			case "plan":
				_spousePlan.OnDayStarted();
				_spousePlan.OnTimeChanged();
				return "重新排了今天的安排（AI 排的要等一会儿）。";
			case "ask" when args.Length > 1:
				return _spousePlan.RequestTask(args[1], out bool today) ? (today ? "排进今天了。" : "明天一早做。") : "排不上（没结婚、没开，或任务名不对）。";
			case "setup":
			{
				// 调试：鸡舍 + 两只鸡 + 一个蛋，农场上撒点杂物。
				StardewValley.Farm farm = StardewValley.Game1.getFarm();
				bool built = farm.buildStructure("Coop", new Microsoft.Xna.Framework.Vector2(args.Length > 2 && int.TryParse(args[1], out int cx) ? cx : 50, args.Length > 2 && int.TryParse(args[2], out int cy) ? cy : 12), StardewValley.Game1.player, out StardewValley.Buildings.Building? coop, magicalConstruction: true, skipSafetyChecks: true);
				if (coop?.GetIndoors() is StardewValley.AnimalHouse house)
				{
					foreach (string kind in new[] { "White Chicken", "Brown Chicken" })
					{
						StardewValley.FarmAnimal hen = new StardewValley.FarmAnimal(kind, StardewValley.Utility.RandomLong(), StardewValley.Game1.player.UniqueMultiplayerID);
						house.adoptAnimal(hen);
					}
					house.objects.TryAdd(new Microsoft.Xna.Framework.Vector2(5, 5), new StardewValley.Object("176", 1) { IsSpawnedObject = true });
				}
				farm.piecesOfHay.Value = Math.Max(farm.piecesOfHay.Value, 50);
				int debris = 0;
				for (int i = 0; i < 12; i++)
				{
					Microsoft.Xna.Framework.Vector2 t = new Microsoft.Xna.Framework.Vector2(60 + i % 6, 25 + i / 6);
					if (farm.CanItemBePlacedHere(t))
					{
						farm.objects.Add(t, StardewValley.ItemRegistry.Create<StardewValley.Object>(i % 2 == 0 ? "(O)294" : "(O)343"));
						debris++;
					}
				}
				return $"鸡舍 {(built ? "建好" : "没建成")}，杂物 {debris} 个。";
			}
			case "box":
				return $"收获箱 {_spousePlan.BoxCount} 件：" + string.Join("、", _spousePlan.Box().Where(i => i != null).Select(i => $"{i.Name}×{i.Stack}"));
			default:
				AISV.Core.Companions.SpouseDayLog? log = _spousePlan.Log;
				string counts = string.Join("，", AISV.Core.Companions.SpouseTasks.Chores.Select(t => $"{t} {FarmChoreExecutor.Count(t)}"));
				return $"配偶 {_spousePlan.Spouse()?.Name ?? "无"}，第 {log?.Day} 天：{(log == null ? "" : AISV.Core.Companions.SpouseDayPlan.Describe(log.Items))}\n"
					+ string.Join("\n", log?.Items.Select(i => $"  {i.Time} {i.Task} {i.State} {i.Did}/{i.Amount} {i.Note}") ?? Array.Empty<string>())
					+ $"\n活：{counts}（动物共 {StardewValley.Game1.getFarm().getAllFarmAnimals().Count} 只）\n排：{_spousePlan.Explain()}\n昨天：{log?.Yesterday}";
		}
	}

	private string StoreCommand(string[] args)
	{
		string cmd = args.Length > 0 ? args[0] : "dump";
		switch (cmd)
		{
			case "build":
				return _mart.DebugBuild(args.Length > 2 && int.TryParse(args[1], out int bx) ? bx : 58, args.Length > 2 && int.TryParse(args[2], out int by) ? by : 20);
			case "arrest":
				return _mart.DebugArrest();
			case "fence" when args.Length > 1:
				return _mart.DebugFence(args[1], args.Length > 2 ? args[2] : null);
			case "customer":
				return _mart.DebugCustomer(args.Length > 1 ? args[1] : null);
			case "fx":
				return _mart.DebugFixtures(args.Length > 1 ? args[1] : "/dev/shm/aisv/fx.png");
			case "counter":
				return _mart.DebugCounter();
			case "shelf":
				return _mart.DebugShelf(args.Length > 1 && int.TryParse(args[1], out int si) ? si : 0);
			case "restock":
				return !Context.IsMainPlayer ? Tr.Get("mart.hostOnly", "联机时仅房主可操作小超市货架与店务。") : $"补了 {_mart.Restock()} 件。";
			case "review":
				return string.Join("\n", _mart.Reviews.TakeLast(8).Select(r => $"{r.Npc} {r.Stars}★ {r.Reason} {r.Text}"));
			case "brawl":
				return _mart.ForceConfront(args.Length > 1 ? args[1] : "Pierre");
			case "state" when args.Length > 2 && int.TryParse(args[2], out int h) && _mart.State is AISV.Core.Store.MartState s:
				if (!Context.IsMainPlayer)
				{
					return Tr.Get("mart.hostOnly", "联机时仅房主可操作小超市货架与店务。");
				}
				string rival = args[1].Equals("Joja", StringComparison.OrdinalIgnoreCase) ? AISV.Core.Store.Competition.Joja : AISV.Core.Store.Competition.Pierre;
				if (!s.Rivals.TryGetValue(rival, out AISV.Core.Store.RivalState? r))
				{
					s.Rivals[rival] = r = new AISV.Core.Store.RivalState();
				}
				r.Health = Math.Clamp(h, 0, 3);
				r.ConfrontedSeason = -1;
				_saveData.Current?.MarkDirty(AISV.Core.Store.MartState.Path);
				Helper.GameContent.InvalidateCache("Data/Shops");
				return $"{rival} 的经营状况设成了 {AISV.Game.Store.MartService.HealthName(r.Health)}。";
			case "uninstall":
				return _mart.Uninstall();
			case "export":
				return AISV.Game.Store.MapExport.Run(Helper, args.Length > 1 ? args[1] : "/dev/shm/aisv/maps", args.Length > 2 ? args.Skip(2).ToArray() : new[] { "SeedShop", "JojaMart", "Shed2", "Shed" });
			default:
				AISV.Core.Store.MartState? st = _mart.State;
				var sales = _mart.Sales.All;
				return $"小超市 {AISV.Game.Store.MartService.Buildings().Count()} 间，货架 {AISV.Game.Store.MartService.AllShelves().Count()} 个，钱箱 {st?.Cashbox ?? 0}g，口碑 {st?.Reputation ?? 0}，{_mart.Stars:0.0} 星，{_mart.Type.Id} {_mart.Level} 级，成交 {sales.Count} 笔（COS {sales.Count(x => x.Source == AISV.Core.Store.StoreSale.Cos)}）；"
					+ $"Pierre {AISV.Game.Store.MartService.HealthName(_mart.Health(AISV.Core.Store.Competition.Pierre))} {(int)(_mart.ShareLeft(AISV.Core.Store.Competition.Pierre) * 100)}%，Joja {AISV.Game.Store.MartService.HealthName(_mart.Health(AISV.Core.Store.Competition.Joja))} {(int)(_mart.ShareLeft(AISV.Core.Store.Competition.Joja) * 100)}%；"
					+ "建筑：" + string.Join("；", AISV.Game.Store.MartService.Buildings().Select(b => $"{b.tileX.Value},{b.tileY.Value} 门{b.humanDoor.Value} 剩{b.daysOfConstructionLeft.Value}天 魔法{b.magical.Value} 室内{b.GetIndoors()?.NameOrUniqueName ?? "无"} 地图{b.GetIndoors()?.mapPath.Value}")) + "；"
					+ "最近：" + string.Join("；", sales.TakeLast(12).Select(x => $"{x.Source} {x.Buyer} {x.ItemName}×{x.Qty} {x.Total}g{(x.Stolen ? $"（赃，失主{x.StolenFrom}）" : "")}{(x.Reclaimed ? "（认出赃物）" : "")}"));
		}
	}

	private string GossipCommand(string[] args)
	{
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
		GameDate today = GameState.Today;
		switch (sub)
		{
			case "inject" when args.Length >= 3:
			{
				string speaker = _npcs.Names.Internal(args[1]);
				string rest = string.Join(" ", args.Skip(2));
				string[] parts = rest.Split('|', 2);
				string fact = parts[0].Trim(), said = parts.Length > 1 ? parts[1].Trim() : parts[0].Trim();
				bool ok = _social.Gossip.AddAuthored(fact, said, speaker, "debug", Guid.NewGuid().ToString("N")[..8], 7, today);
				return ok ? $"{speaker} 起头传开了：{fact}（原话：{said}）。晚上整理时会继续传。" : "没加进去（八卦没开？）。";
			}
			case "spread":
				return $"按今天传了一轮：{_social.Gossip.SpreadForDay(today.TotalDays)} 条有人新知道了。";
			default:
				List<string> lines = _social.Gossip.Feed().Take(15).Select(e => $"[{e.Season} {e.Day}] {e.StartedBy}：{e.Fact}｜{e.Rumor}（{e.KnownTo.Count} 人知道）").ToList();
				return lines.Count == 0 ? "没有八卦。" : string.Join("\n", lines);
		}
	}

	private string ThiefCommand(string[] args)
	{
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "dump";
		if (sub == "sim" && args.Length > 1)
		{
			bool caught = args.Any(a => a.Equals("caught", StringComparison.OrdinalIgnoreCase));
			string? npc = args.Length > 2 && !args[2].Equals("caught", StringComparison.OrdinalIgnoreCase) ? args[2] : null;
			return _thief.Simulate(args[1].ToLowerInvariant(), npc, caught);
		}
		IReadOnlyList<TheftRecord> all = _thief.Log.All;
		string json = System.Text.Json.JsonSerializer.Serialize(all, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
		Directory.CreateDirectory(Path.Combine(Helper.DirectoryPath, "debug"));
		File.WriteAllText(Path.Combine(Helper.DirectoryPath, "debug", "thefts.json"), json);
		return $"Stardew Thief {(_thief.Installed ? "已装" : "没装")}，偷窃记录 {all.Count} 条，写到 debug/thefts.json。";
	}

	private void DramaCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Warn("先进存档。");
			return;
		}
		AISV.Core.Social.Drama.SocialDrama drama = _social.Drama;
		string sub = args.Length > 0 ? args[0] : "status";
		if (sub.Equals("status", StringComparison.OrdinalIgnoreCase))
		{
			AISV.Core.Social.Drama.DramaState d = drama.Data;
			_log.Info($"社交剧情{(_config.DramaOn ? "开着" : "关着")}，强度 {_config.DramaHeat}：看法 {d.Opinions.Count} 条、传闻 {d.Rumors.Count} 条、片段 {d.Beats.Count} 个、农夫的影响 {d.Influences.Count} 次、成人关系 {d.Adult.Count} 份。");
			return;
		}
		if (sub.Equals("hostility", StringComparison.OrdinalIgnoreCase))
		{
			IReadOnlyList<(string Npc, float Hostility)> all = drama.Hostility(1);
			if (all.Count == 0)
			{
				_log.Info("还没有村民之间的看法。");
				return;
			}
			int threshold = Math.Clamp(_config.DepartureGrudgePercent, 0, 100);
			HashSet<string> counted = drama.Hostility().Select(x => x.Npc).ToHashSet(StringComparer.OrdinalIgnoreCase);
			List<string> lines = new List<string> { $"全村敌意排名（阈值 {threshold}%；至少 3 个人有看法才算候选）：" };
			lines.AddRange(all.Select(x => $"  {x.Npc}：{x.Hostility:P0}{(!counted.Contains(x.Npc) ? "（不到 3 人，不算）" : x.Hostility >= threshold / 100f ? "（候选）" : "")}"));
			_log.Info(string.Join("\n", lines));
			return;
		}
		string block = drama.PromptBlock(sub);
		_log.Info(block.Length == 0 ? $"{sub} 眼下没有要写进提示词的社交剧情。" : $"{sub} 的社交剧情提示：{block}");
	}

	private void SceneCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Warn("先进存档。");
			return;
		}
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
		if (sub == "arm" && args.Length > 1)
		{
			string text = _scenes.Arm(args[1], out bool ok);
			if (ok)
			{
				_moments.ResetTries(args[1]);
			}
			_log.Info(text);
			return;
		}
		if (sub == "style" && args.Length > 1)
		{
			_config.EncounterStyle = SceneStyle.Normalize(args[1]);
			SaveConfig(_config);
			_log.Info($"偶遇风格：{_config.EncounterStyle}");
			return;
		}
		if (sub != "status")
		{
			_log.Info("用法：aisv_scene status | arm <场景 id> | style <Natural|AmbientOnly|Cinematic>");
			return;
		}
		_log.Info(string.Join("\n", _scenes.Describe().Concat(_moments.Describe())));
	}

	private void LooksCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Info("先进存档。");
			return;
		}
		string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		StardewValley.NPC? npc = args.Length > 1 ? StardewValley.Game1.getCharacterFromName(args[1]) : null;
		switch (verb)
		{
		case "soot" when npc?.currentLocation != null:
			_looks.OnExplosion(npc.currentLocation, npc.Tile, 1);
			_log.Info($"{npc.Name} 沾上了烟灰。");
			break;
		case "dance" when npc != null:
			_log.Info(_looks.HasDanceOutfit(npc.Name) ? $"{npc.Name} 换上舞裙。" : $"{npc.Name} 没有舞裙图（本来就有自己的花舞节样子）。");
			_looks.WearDanceOutfit(npc);
			if (args.Length > 2 && int.TryParse(args[2], out int frame))
			{
				npc.Halt();
				npc.Sprite.StopAnimation();
				npc.Sprite.CurrentFrame = frame;
			}
			break;
		case "clear":
			_looks.Reset();
			_log.Info("都换回来了。");
			break;
		default:
			_log.Info("用法：aisv_looks soot <村民> | dance <村民> [帧] | clear");
			break;
		}
	}

	private void GroupCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Info("进存档以后再用。");
			return;
		}
		string action = args.Length > 0 ? args[0].ToLowerInvariant() : "state";
		string rest = string.Join(" ", args.Skip(1));
		switch (action)
		{
		case "start":
			_log.Info(_groups.DebugStart());
			break;
		case "ambient":
			_log.Info(_groups.DebugAmbient());
			break;
		case "farmertopic":
			_groupMaterial.Topics.Always = rest.Trim().Equals("always", StringComparison.OrdinalIgnoreCase);
			_log.Info(_groupMaterial.Topics.Always ? "闲聊和旁听：有农夫的新鲜事就一定聊。" : "闲聊和旁听：农夫的事照常按机会聊。");
			break;
		case "key":
			_groups.OnGroupKey();
			_log.Info(_groups.Describe());
			break;
		case "click":
			_log.Info(_groups.DebugClick(rest) ? "当作插话处理了。" : "没点中正在群聊的人。");
			break;
		case "post":
			_log.Info("居民群：" + _residents.Send(rest));
			break;
		case "villagers":
			_log.Info(_residents.StartVillagerChat() ? "村民自己聊起来了。" : "现在聊不起来（忙、AI 不可用或群里人太少）。");
			break;
		case "residents":
			_log.Info($"居民群：{_residents.Members().Count} 位成员，今天还能发 {_residents.PostsLeft} 条，记录 {_residents.Messages.Count} 条，{(_residents.IsBusy ? "正在回复" : "空闲")}。");
			break;
		default:
			_log.Info(_groups.Describe());
			break;
		}
	}

	private void MessengerCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Info("进存档以后再用。");
			return;
		}
		string action = args.Length > 0 ? args[0].ToLowerInvariant() : "state";
		string who = args.Length > 1 ? args[1] : "";
		string rest = string.Join(" ", args.Skip(2));
		switch (action)
		{
		case "send" when who.Length > 0:
			SendBlock sent = _messenger.Send(who, rest, keepSecret: false);
			_log.Info(sent == SendBlock.None ? "信使：发出去了。" : $"信使：没发出去（{sent}）。");
			break;
		case "text" when who.Length > 0:
			_log.Info(_villagerTexts.DebugStart(who, Enum.TryParse(rest.Replace("_", ""), true, out TextKind kind) ? kind : null));
			break;
		case "seen" when who.Length > 0:
			_log.Info(_villagerTexts.TryRequestText(who, "你看到的事：" + (rest.Length > 0 ? rest : "农夫在广场上翻了垃圾桶。"), () => _log.Info("看到的事：消息发出去了。")) ? "开始写了。" : "现在发不了。");
			break;
		case "arrive" when who.Length > 0:
			_messenger.Arrived(who, rest.Length > 0 ? rest : "在吗？");
			break;
		case "peek":
			if (who == "open")
			{
				_phonePeek.OpenCurrent();
			}
			else if (who == "dismiss")
			{
				_phonePeek.Dismiss();
			}
			_log.Info("小手机：" + _phonePeek.DebugState);
			break;
		case "open" when who.Length > 0:
			ShellMenu.PreselectChat(who);
			OpenShell("messenger");
			break;
		default:
			_log.Info($"信使：每人每天 {_messenger.DailyLimit} 条，等回复 {_messenger.PendingCount} 条，未读 {string.Join(", ", _messenger.Unread)}。{_villagerTexts.Describe()}");
			break;
		}
	}

	private void AwarenessCommand(string[] args)
	{
		if (!Context.IsWorldReady)
		{
			_log.Info("进存档以后再用。");
			return;
		}
		string action = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		string who = args.Length > 1 ? args[1] : "";
		switch (action)
		{
		case "memories":
			_log.Info(_awareness.DescribeMemories(who));
			break;
		case "approaches":
			_log.Info(_approaches.Describe());
			break;
		case "rooms":
			_log.Info(_sensors.DescribeRooms());
			break;
		case "feelings":
			_log.Info(_awareness.Feelings.Describe(who, AwarenessSystem.NowMinute));
			break;
		case "fire" when who.Length > 0:
		{
			string? subject = args.Length > 2 && !args[2].Contains('=') ? args[2] : null;
			Dictionary<string, string> details = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string pair in args.Skip(subject == null ? 2 : 3))
			{
				string[] kv = pair.Split('=', 2);
				if (kv.Length == 2)
				{
					details[kv[0]] = kv[1];
				}
			}
			string farmer = AwarenessSystem.PlayerName;
			string summary = subject == null ? $"{farmer}做了件事（{who}）。" : $"{farmer}对{subject}做了件事（{who}）。";
			foreach (string line in _awareness.DebugFire(new Observation(who, farmer, subject, StardewValley.Game1.currentLocation.NameOrUniqueName, summary, null, details, Exclude: subject == null ? null : new[] { subject })))
			{
				_log.Info(line);
			}
			break;
		}
		default:
			_log.Info("用法：aisv_sh fire <类型> [村民] [键=值 ...] | memories <村民> | feelings <村民> | rooms | approaches");
			break;
		}
	}
}
