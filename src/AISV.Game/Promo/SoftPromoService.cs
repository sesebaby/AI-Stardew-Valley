using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Group;
using AISV.Core.Persona;
using AISV.Core.Promo;
using AISV.Core.Storage;
using AISV.Game.Dialogue;
using AISV.Game.Group;
using AISV.Game.Social;
using AISV.Game.Stories;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Promo;

/// <summary>
/// 作者作品展示：作品资料偶尔出现在周报"山谷之外"、八卦、居民群、鹈鹕图、小剧场和来信里，
/// 都用镇上的说法，只让成年村民说（优先阿比盖尔、山姆、塞巴斯蒂安）。
/// </summary>
public sealed class SoftPromoService
{
	private readonly Func<ModConfig> _config;

	private readonly Func<DocumentStore?> _store;

	private readonly IPromoSource _content;

	private readonly SocialSystem _social;

	private readonly ResidentsService _residents;

	private readonly StoryArcService _arcs;

	private readonly Func<string, bool> _npcEnabled;

	private readonly Func<string, string> _display;

	private readonly string _modId;

	private readonly ILog _log;

	private readonly Random _random = new Random();

	public SoftPromoService(Func<ModConfig> config, Func<DocumentStore?> store, IPromoSource content, SocialSystem social, ResidentsService residents, StoryArcService arcs, Func<string, bool> npcEnabled, Func<string, string> display, string modId, ILog log)
	{
		_config = config;
		_store = store;
		_content = content;
		_social = social;
		_residents = residents;
		_arcs = arcs;
		_npcEnabled = npcEnabled;
		_display = display;
		_modId = modId;
		_log = log;
	}

	private static int Today => Game1.Date?.TotalDays ?? 0;

	private PromoState? State => _store()?.Get(PromoBook.Path, PromoBook.Doc);

	private PromoCampaign Campaign => _content.Campaign;

	/// <summary>有作者资料且开启作者作品提及时启用。</summary>
	public bool Enabled => _config().ModOn && _content.Available && _config().AuthorMentionsOn;

	/// <summary>能展示新作品：开着、填了作品名、进了存档。</summary>
	public bool Active => Enabled && Campaign.HasGame && State != null;

	public IPromoSource Content => _content;

	/// <summary>作者轶事的内容（assets/author/anecdotes.json）。</summary>
	public AuthorCorner Corner { get; set; } = AuthorCorner.Empty;

	/// <summary>作者轶事里的头像、截图。</summary>
	public ModImages? CornerImages { get; set; }

	public void OnSaveLoaded()
	{
		if (State is not PromoState s)
		{
			return;
		}
		s.Mail ??= new Dictionary<string, string>();
		s.Posts ??= new List<PromoPost>();
		s.LetterGames ??= new List<string>();
		s.QuizDone ??= new List<string>();
		if (Game1.player is Farmer farmer)
		{
			if (s.QuizFlagsVersion < 1)
			{
				// 更早版本答对的题当时没写记号：补上，别让谢礼再拿一遍。
				foreach (string id in s.QuizDone)
				{
					farmer.mailReceived.Add(QuizFlag(id));
				}
				s.QuizFlagsVersion = 1;
				Dirty();
			}
			// 问答以游戏存档里的记号为准：答对后没睡觉就退出，谢礼和好感跟着存档回滚，这题也重新挂出来。
			else if (s.QuizDone.RemoveAll(id => !farmer.mailReceived.Contains(QuizFlag(id))) > 0)
			{
				s.LastQuizDay = -1;
				Dirty();
			}
		}
		if (s.FirstDay < 0)
		{
			s.FirstDay = Today;
			Dirty();
		}
		try
		{
			EditMail(Game1.content.Load<Dictionary<string, string>>("Data\\mail"));
		}
		catch (Exception ex)
		{
			_log.Debug("作者作品：谢礼信没补回 Data/mail：" + ex.Message);
		}
	}

	/// <summary>每天早上最多出一种（八卦、鹈鹕图、小剧场、来信按这个顺序）。</summary>
	public void OnDayStarted()
	{
		_content.Refresh();
		if (!Active || State is not PromoState s || s.LastAnyDay == Today)
		{
			return;
		}
		PromoCampaign c = Campaign;
		if (c.GossipEnabled && PromoRules.Due(s, s.LastGossipDay, c.GossipEveryDays, PromoRules.GossipQuietDays, Today) && TryGossip())
		{
			return;
		}
		if (c.PelicanEnabled && PromoRules.Due(s, s.LastPelicanDay, c.PelicanEveryDays, PromoRules.PelicanQuietDays, Today) && TryPelican())
		{
			return;
		}
		if (c.ArcEnabled && PromoRules.ArcDue(s, c, Today, SeasonIndex) && TryArc())
		{
			return;
		}
		if (c.LetterEnabled && PromoRules.LetterDue(s, c, Today))
		{
			TryLetter();
		}
	}

	/// <summary>每 10 分钟：中午到晚上 9 点、居民群空闲时，六分之一的机会。</summary>
	public void OnTimeChanged()
	{
		if (!Active || State is not PromoState s || !Campaign.GroupEnabled || Game1.timeOfDay < PromoRules.GroupFrom || Game1.timeOfDay > PromoRules.GroupUntil || Game1.eventUp || Game1.isFestival())
		{
			return;
		}
		if (PromoRules.Due(s, s.LastGroupDay, Campaign.GroupEveryDays, PromoRules.GroupQuietDays, Today) && _random.Next(6) == 0)
		{
			TryGroup();
		}
	}

	private static int SeasonIndex => PromoRules.SeasonIndex(Game1.year, Utility.getSeasonNumber(Game1.currentSeason));

	/// <summary>周报：这期的"山谷之外"。</summary>
	public (string Title, string Text)? PaperColumn(int issue) => Active ? PromoRules.PaperColumn(Campaign, issue) : null;

	private List<NPC> Speakers(IEnumerable<string> allowed, int count)
	{
		HashSet<string> allow = new HashSet<string>(allowed, StringComparer.OrdinalIgnoreCase);
		List<NPC> pick = new List<NPC>();
		foreach (string name in PromoRules.Preferred.OrderBy(_ => _random.Next()).Concat(PromoRules.Fallback.OrderBy(_ => _random.Next())))
		{
			if (pick.Count >= count)
			{
				break;
			}
			if (allow.Contains(name) && Game1.getCharacterFromName(name) is NPC npc && !ChildSafety.IsChild(name, npc.Age) && SafeEnabled(name))
			{
				pick.Add(npc);
			}
		}
		return pick;
	}

	private IEnumerable<string> Everyone => PromoRules.Preferred.Concat(PromoRules.Fallback);

	private bool SafeEnabled(string name)
	{
		try
		{
			return _npcEnabled(name);
		}
		catch
		{
			return false;
		}
	}

	public bool TryGossip()
	{
		if (!Active || State is not PromoState s || Speakers(Everyone, 1).FirstOrDefault() is not NPC speaker)
		{
			return false;
		}
		(string memory, string chat) = PromoRules.Gossip(Campaign, _display(speaker.Name));
		if (!_social.Gossip.AddAuthored(memory, chat, speaker.Name, PromoRules.GossipOrigin, Campaign.Game, PromoRules.GossipLifetimeDays, GameState.Today))
		{
			return false;
		}
		s.LastGossipDay = s.LastAnyDay = Today;
		Dirty();
		_log.Debug($"作者作品：{speaker.Name} 听说了新作品，记进八卦。");
		return true;
	}

	public bool TryGroup()
	{
		if (!Active || State is not PromoState s || _residents.IsBusy)
		{
			return false;
		}
		List<NPC> who = Speakers(_residents.Members().Select(n => n.Name), 2);
		if (who.Count == 0)
		{
			return false;
		}
		List<GroupLine> lines = PromoRules.GroupLines(Campaign, who.Count).Select((l, i) => new GroupLine(who[i].Name, l.Text, l.Emotion)).ToList();
		if (!_residents.PostScripted(lines))
		{
			return false;
		}
		s.LastGroupDay = Today;
		Dirty();
		_log.Debug("作者作品：居民群里提了一句新作品。");
		return true;
	}

	/// <summary>鹈鹕图上的推广帖（新的在前）。</summary>
	public IReadOnlyList<PromoPost> PelicanPosts() => (State?.Posts ?? new List<PromoPost>()).OrderByDescending(p => p.TotalDay).ToList();

	public bool TryPelican()
	{
		if (!Active || State is not PromoState s || Speakers(Everyone, 1).FirstOrDefault() is not NPC who)
		{
			return false;
		}
		PromoRules.AddPost(s, new PromoPost
		{
			TotalDay = Today,
			Day = Game1.dayOfMonth,
			Season = Game1.currentSeason,
			Year = Game1.year,
			Npc = who.Name,
			Text = PromoRules.PelicanText(Campaign),
			Image = Campaign.Image
		});
		s.LastPelicanDay = s.LastAnyDay = Today;
		Dirty();
		_log.Debug($"作者作品：{who.Name} 在鹈鹕图上发了海报。");
		return true;
	}

	public bool TryArc()
	{
		if (!Active || State is not PromoState s)
		{
			return false;
		}
		int max = _config().StorylinesAtOnce;
		if (!PromoRules.ArcRoom(_arcs.Arcs.ActiveCount(_arcs.Usable), max))
		{
			return false;
		}
		foreach (string name in PromoRules.ArcPair)
		{
			if (Game1.getCharacterFromName(name) is not NPC npc || ChildSafety.IsChild(name, npc.Age) || !SafeEnabled(name))
			{
				return false;
			}
		}
		if (!_arcs.Arcs.AddExternal(PromoRules.Arc(Campaign, _modId, Game1.year, Game1.currentSeason), max, _arcs.Usable))
		{
			return false;
		}
		s.LastArcSeason = SeasonIndex;
		s.LastAnyDay = Today;
		Dirty();
		_log.Info("作者作品：开了一段小剧场（山姆和塞巴斯蒂安的游戏之夜）。");
		return true;
	}

	public bool TryLetter()
	{
		Farmer? player = Game1.player;
		if (!Active || State is not PromoState s || player == null)
		{
			return false;
		}
		NPC? who = Speakers(Everyone, 11).FirstOrDefault(n => player.friendshipData.ContainsKey(n.Name) && player.getFriendshipHeartLevelForNPC(n.Name) >= 2);
		if (who == null || !_social.QueueReadyLetter(who.Name, PromoRules.LetterTrigger(Campaign), PromoRules.LetterSubject, PromoRules.LetterBody(Campaign)))
		{
			return false;
		}
		s.LetterGames.Add(Campaign.Game);
		s.LastLetterDay = s.LastAnyDay = Today;
		Dirty();
		_log.Debug($"作者作品：{who.Name} 明天会寄来一封信。");
		return true;
	}

	/// <summary>发谢礼：放进背包，满了寄到信箱（信存在这个存档的推广状态里，读档时补回 Data/mail）。</summary>
	private (bool Ok, string Message) Give(PromoState s, Farmer player, string id, int qty, string mailKey, string mail, string noItem, Func<string, string> gained, Func<string, string> mailed)
	{
		Item? item = ItemRegistry.Create(id, qty, 0, allowNull: true);
		if (item == null)
		{
			return (true, noItem);
		}
		string name = item.DisplayName + (qty > 1 ? " ×" + qty : "");
		if (player.couldInventoryAcceptThisItem(item) && player.addItemToInventoryBool(item))
		{
			Game1.addHUDMessage(HUDMessage.ForItemGained(item, qty));
			Game1.playSound("reward");
			return (true, gained(name));
		}
		s.Mail[mailKey] = mail;
		Dirty();
		try
		{
			Game1.content.Load<Dictionary<string, string>>("Data\\mail")[mailKey] = s.Mail[mailKey];
		}
		catch (Exception ex)
		{
			_log.Warn("作者作品：谢礼信没放进 Data/mail：" + ex.Message);
		}
		if (!player.mailbox.Contains(mailKey))
		{
			player.mailbox.Add(mailKey);
		}
		Game1.playSound("reward");
		return (true, mailed(name));
	}

	// ---------------- 作者轶事问答 ----------------

	/// <summary>委托板上现在挂的那一题（没有为空）。</summary>
	public AuthorQuestion? OpenQuestion() => State is PromoState s && _config().ModOn ? Corner.Open(s, Today) : null;

	private static string QuizFlag(string id) => "AISV_AuthorQuiz_" + id + "_done";

	/// <summary>回答问答：答对发谢礼、记下；答错不扣什么，提示去手记里找。返回给玩家看的一句话。</summary>
	public (bool Right, string Message) Answer(AuthorQuestion q, int choice)
	{
		if (State is not PromoState s || Game1.player is not Farmer player || !_config().ModOn || s.QuizDone.Contains(q.Id))
		{
			return (false, "");
		}
		string asker = _display(q.Asker);
		if (!AuthorCorner.IsRight(q, choice))
		{
			Game1.playSound("cancel");
			return (false, AISV.Core.Text.Tr.Get("author.wrong", "{{npc}}：“好像不对……开发手记里应该写着。”", ("npc", asker)));
		}
		s.QuizDone.Add(q.Id);
		s.LastQuizDay = Today;
		player.mailReceived.Add(QuizFlag(q.Id));
		Dirty();
		NPC? npc = Game1.getCharacterFromName(q.Asker);
		if (npc != null && player.friendshipData.ContainsKey(q.Asker))
		{
			player.changeFriendship(20, npc);
		}
		(bool _, string message) = Give(s, player, q.RewardItem, q.RewardQty, "AISV_AuthorQuiz_" + q.Id, PromoRules.QuizMail(asker, q.RewardItem, q.RewardQty),
			AISV.Core.Text.Tr.Get("author.right", "{{npc}}：“原来是这样！谢啦。”", ("npc", asker)),
			name => AISV.Core.Text.Tr.Get("author.rightGift", "{{npc}}：“原来是这样！谢啦，这个给你。”（得到 {{item}}）", ("npc", asker), ("item", name)),
			name => AISV.Core.Text.Tr.Get("author.rightMailed", "{{npc}}：“原来是这样！谢啦。”背包满了，{{item}}寄到信箱了。", ("npc", asker), ("item", name)));
		return (true, message);
	}

	public void EditMail(IDictionary<string, string> data)
	{
		foreach (KeyValuePair<string, string> pair in State?.Mail ?? new Dictionary<string, string>())
		{
			data[pair.Key] = pair.Value;
		}
	}

	/// <summary>状态马上写盘：同一天里退出再进，不会再触发一次。</summary>
	private void Dirty()
	{
		_store()?.MarkDirty(PromoBook.Path);
		_store()?.Commit(new[] { PromoBook.Path });
	}

	// ---------------- 调试 ----------------

	public string Command(string[] args, Func<string, object, string> write)
	{
		string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "dump";
		PromoState? s = State;
		switch (sub)
		{
			case "due" when s != null:
				s.FirstDay = Today - 30;
				s.LastGossipDay = s.LastGroupDay = s.LastPelicanDay = s.LastArcSeason = s.LastLetterDay = s.LastAnyDay = -1;
				s.LetterGames.Clear();
				Dirty();
				return "都到期了";
			case "gossip":
				return TryGossip() ? "记进八卦了" : "没成";
			case "group":
				return TryGroup() ? "群里发了" : "没成";
			case "pelican":
				return TryPelican() ? "发了海报" : "没成";
			case "arc":
				return TryArc() ? "开了小剧场" : "没成";
			case "letter":
				return TryLetter() ? "明天到信" : "没成";
			default:
				return write("promo.json", new
				{
					enabled = Enabled,
					active = Active,
					available = _content.Available,
					today = Today,
					state = s,
					campaign = _content.Campaign
				});
		}
	}
}
