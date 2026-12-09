using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Awareness;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Approach;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Awareness;

/// <summary>
/// 社死次日冒泡：记下农夫昨天出的糗（翻垃圾桶被撞见、累倒在外面、炸自家农场、连着送人家讨厌的东西），
/// 第二天走过知道这事的村民身边时，对方头顶冒一句调侃，不弹窗、不叫 AI。规则见 <see cref="MishapRules"/>。
/// </summary>
public sealed class NextDayTease
{
	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly Func<string, bool> _busy;

	private readonly Func<string, bool>? _npcEnabled;

	private readonly ILog _log;

	private readonly Dictionary<Tease, int> _told = new Dictionary<Tease, int>();

	private readonly HashSet<string> _spoke = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private IReadOnlyList<Tease> _today = Array.Empty<Tease>();

	private int _lastTick = -MishapRules.GapTicks;

	public NextDayTease(Func<ModConfig> config, Func<DocumentStore?> store, Func<string, bool> busy, ILog log, Func<string, bool>? npcEnabled = null)
	{
		_config = config;
		_store = store;
		_busy = busy;
		_log = log;
		_npcEnabled = npcEnabled;
	}

	private bool On => _config().NoticingOn && _config().MishapTeases;

	private MishapLog? Log => _store()?.Get(MishapLog.Path, MishapLog.Doc);

	private static int Today => Game1.Date?.TotalDays ?? 0;

	/// <summary>看到听到那边记下一件事时（有没有人看见都来）。</summary>
	public void Noted(Observation o, IReadOnlyList<string> witnesses)
	{
		if (!On || o.Actor != ActionPatches.Name(Game1.player) || !MishapRules.Counts(o.Type, o.Location, o.Detail("taste")))
		{
			return;
		}
		MishapLog? log = Log;
		if (log == null)
		{
			return;
		}
		MishapRules.Add(log, new Mishap { Day = Today, Type = o.Type, Subject = o.Type == "gift" ? o.Subject ?? "" : "", Taste = o.Detail("taste"), Witnesses = witnesses.ToList() }, Today);
		_store()?.MarkDirty(MishapLog.Path);
	}

	/// <summary>别的系统记一件糗事（比如小超市卖黑心盲盒被曝光），记在今天。</summary>
	public void Add(string type)
	{
		if (!On || Log is not MishapLog log)
		{
			return;
		}
		MishapRules.Add(log, new Mishap { Day = Today, Type = type }, Today);
		_store()?.MarkDirty(MishapLog.Path);
	}

	public void Clear()
	{
		_told.Clear();
		_spoke.Clear();
		_today = Array.Empty<Tease>();
		_lastTick = -MishapRules.GapTicks;
	}

	public void OnReturnedToTitle() => Clear();

	public void OnDayStarted()
	{
		Clear();
		MishapLog? log = Log;
		_today = log == null ? Array.Empty<Tease>() : MishapRules.Today(log, Today);
		if (_today.Count > 0)
		{
			_log.Debug("今天能拿来打趣的：" + string.Join("、", _today.Select(t => t.Type + (t.Subject.Length > 0 ? "→" + t.Subject : ""))));
		}
	}

	public void OnUpdateTicked()
	{
		if (Context.ScreenId > 0)
		{
			return;
		}
		if (_today.Count == 0 || Game1.ticks % 30 != 0 || !On || !Context.IsPlayerFree || Game1.eventUp
			|| Game1.ticks - _lastTick < MishapRules.GapTicks || _spoke.Count >= MishapRules.DailyCap)
		{
			return;
		}
		Farmer? me = Game1.player;
		GameLocation? here = me?.currentLocation;
		if (me == null || here == null)
		{
			return;
		}
		Vector2 meTile = me.Tile;
		float maxDistSq = MishapRules.ReachTiles * MishapRules.ReachTiles;
		NPC? bestNpc = null;
		Tease? bestTease = null;
		float bestDistSq = float.MaxValue;
		foreach (NPC npc in here.characters)
		{
			if (!ApproachCoordinator.IsVillager(npc) || !npc.CanSocialize || npc.isSleeping.Value || NpcBusy.IsStandIn(npc))
			{
				continue;
			}
			float distSq = Vector2.DistanceSquared(npc.Tile, meTile);
			if (distSq > maxDistSq || distSq >= bestDistSq)
			{
				continue;
			}
			if (!(_npcEnabled?.Invoke(npc.Name) ?? true) || _spoke.Contains(npc.Name) || !me.friendshipData.ContainsKey(npc.Name) || _busy(npc.Name))
			{
				continue;
			}
			Tease? t = MishapRules.For(npc.Name, _today, _told);
			if (t == null)
			{
				continue;
			}
			bestNpc = npc;
			bestTease = t;
			bestDistSq = distSq;
		}
		if (bestNpc != null && bestTease != null)
		{
			Say(bestNpc, me, bestTease);
			_told[bestTease] = _told.GetValueOrDefault(bestTease) + 1;
			_spoke.Add(bestNpc.Name);
			_lastTick = Game1.ticks;
		}
	}

	private bool IsCandidate(NPC npc) =>
		ApproachCoordinator.IsVillager(npc)
		&& npc.CanSocialize
		&& !npc.isSleeping.Value
		&& !NpcBusy.IsStandIn(npc)
		&& (_npcEnabled?.Invoke(npc.Name) ?? true);

	/// <summary>调试：aisv_tease [dump] | add &lt;类型&gt; [收礼人] [口味] [目击者,…]（记在昨天，马上重算今天的）。</summary>
	public string Command(string[] args)
	{
		MishapLog? log = Log;
		if (log == null)
		{
			return "先进存档。";
		}
		if (args.Length >= 2 && args[0] == "add")
		{
			string type = args[1];
			MishapRules.Add(log, new Mishap
			{
				Day = Today - 1,
				Type = type,
				Subject = args.Length > 2 ? args[2] : "",
				Taste = args.Length > 3 ? args[3] : "",
				Witnesses = args.Length > 4 ? args[4].Split(',').ToList() : new List<string>()
			}, Today);
			_store()?.MarkDirty(MishapLog.Path);
			OnDayStarted();
		}
		return $"糗事 {log.Items.Count} 件：" + string.Join("；", log.Items.Select(m => $"第{m.Day}天 {m.Type} {m.Subject} {m.Taste} [{string.Join(",", m.Witnesses)}]"))
			+ $"。今天能提：{string.Join("、", _today.Select(t => t.Type + (t.Everyone ? "(人人)" : $"({string.Join(",", t.Knowers)})")))}；已说 {_spoke.Count}/{MishapRules.DailyCap}；"
			+ $"空闲 {Context.IsPlayerFree}，身边：" + string.Join("、", (Game1.currentLocation?.characters.Where(n => Vector2.Distance(n.Tile, Game1.player.Tile) <= MishapRules.ReachTiles + 2) ?? Enumerable.Empty<NPC>())
				.Select(n => $"{n.Name}({Vector2.Distance(n.Tile, Game1.player.Tile):0.#}格，村民 {IsCandidate(n)}，认识 {Game1.player.friendshipData.ContainsKey(n.Name)}，忙 {_busy(n.Name)})"));
	}

	private void Say(NPC npc, Farmer me, Tease t)
	{
		string bucket = Bucket(npc, me);
		string lines = t.Type == "gift" && string.Equals(t.Subject, npc.Name, StringComparison.OrdinalIgnoreCase)
			? Tr.Get("tease.gift.self", "你送的那个……我收下了，下回别再送了。|你送的那个我收起来了，嗯，收起来了。|下回送东西前，先问问我喜欢什么吧。")
			: Lines(t.Type, bucket, t.Subject.Length > 0 ? Game1.getCharacterFromName(t.Subject)?.displayName ?? t.Subject : "");
		string[] options = lines.Split('|');
		string text = options[Game1.random.Next(options.Length)];
		npc.faceTowardFarmerForPeriod(2000, 4, false, me);
		npc.doEmote(t.Type == "sleep_outside" && bucket == "close" ? 28 : 32);
		NpcSpeech.Say(npc, TextTools.CleanForGame(text));
		_log.Debug($"{npc.Name} 拿昨天的事打趣（{t.Type}）：{text}");
	}

	private static string Bucket(NPC npc, Farmer me)
	{
		if (ChildSafety.IsChild(npc.Name, npc.Age))
		{
			return "child";
		}
		if (me.friendshipData.TryGetValue(npc.Name, out Friendship? f) && (f.IsMarried() || f.IsDating() || f.IsEngaged()))
		{
			return "close";
		}
		return me.getFriendshipHeartLevelForNPC(npc.Name) >= 5 ? "friend" : "default";
	}

	/// <summary>每种糗事按关系分几组说法（i18n 里用 | 隔开）。</summary>
	private static string Lines(string type, string bucket, string name) => (type, bucket) switch
	{
		("trash", "child") => Tr.Get("tease.trash.child", "我看见你翻垃圾桶了！我要告诉别人！|垃圾桶里有宝贝吗？分我一个！"),
		("trash", "close") => Tr.Get("tease.trash.close", "听说你昨天在翻垃圾桶……家里是揭不开锅了吗？|下回饿了跟我说，别去翻那个了。"),
		("trash", "friend") => Tr.Get("tease.trash.friend", "昨天那个弯腰翻垃圾桶的，是你吧？|找着什么好东西没有？我不笑你。"),
		("trash", _) => Tr.Get("tease.trash.default", "哟，垃圾桶专家来了。|昨天翻得挺起劲啊。|今天还去翻垃圾桶吗？"),
		("sleep_outside", "child") => Tr.Get("tease.sleep_outside.child", "听说你昨天累得睡在地上了！大人也会这样吗？|你昨天是不是玩得太累了？"),
		("sleep_outside", "close") => Tr.Get("tease.sleep_outside.close", "昨天累倒在外面……你能不能别这么拼。|再累到倒在路上，我可真要生气了。"),
		("sleep_outside", "friend") => Tr.Get("tease.sleep_outside.friend", "听说你昨天累倒在外头了？没摔着吧？|下回累了就回家歇着，地上不暖和。"),
		("sleep_outside", _) => Tr.Get("tease.sleep_outside.default", "听说昨天有人累倒在外面了。|哈维又有得念叨了吧。|精神头还行？昨天那样可吓人。"),
		("bomb", "child") => Tr.Get("tease.bomb.child", "昨天那一声是你炸的吗？好酷！|下次炸的时候叫上我！"),
		("bomb", "close") => Tr.Get("tease.bomb.close", "昨天那一声把我吓得够呛，地里还好吧？|炸自己家的地，你可真舍得。"),
		("bomb", "friend") => Tr.Get("tease.bomb.friend", "昨天那一声我在家都听见了，你在农场上干嘛呢？|你家地里还剩几块好地？"),
		("bomb", _) => Tr.Get("tease.bomb.default", "昨天那声响，镇上都听见了。|你那农场是要改成采石场？|下回放炮前打个招呼。"),
		("blindbox", "child") => Tr.Get("tease.blindbox.child", "我听说你店里的盲盒里装的是垃圾！|我才不买你的盲盒呢。"),
		("blindbox", "close") => Tr.Get("tease.blindbox.close", "你那盲盒的事镇上都传开了……缺钱跟我说呀。|盲盒里塞垃圾这种事，下回别干了，好不好？"),
		("blindbox", "friend") => Tr.Get("tease.blindbox.friend", "听说昨天有人开你的盲盒开出一肚子气？|你那盲盒……我还是先看看别人开出什么吧。"),
		("blindbox", _) => Tr.Get("tease.blindbox.default", "哟，盲盒老板来了。今天的盒子里装的又是什么？|听说你家的盲盒开出来都是破烂？|你那盲盒我可不敢买。"),
		("gift", "child") => Tr.Get("tease.gift.child", "听说{{name}}不喜欢你送的东西！", ("name", name)),
		("gift", "close") => Tr.Get("tease.gift.close", "你是不是不知道{{name}}喜欢什么？我可以告诉你。|你给{{name}}送的那个……下回先问问我。", ("name", name)),
		("gift", _) => Tr.Get("tease.gift.default", "听说{{name}}一点都不喜欢你送的东西？|{{name}}收你礼物时那张脸，啧啧。", ("name", name))
	};
}
