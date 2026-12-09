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

/// <summary>打开手机、电脑和聊天：按键、控制台路由、第一次进存档的玩法预设。</summary>
public sealed partial class ModEntry
{
	/// <summary>打开这条聊天（村民或居民群）；没有要看的就打开外壳。</summary>
	private void OpenChat(string? npc)
	{
		if (string.IsNullOrWhiteSpace(npc))
		{
			OpenDevice(ShellMenu.Device.Phone);
			return;
		}
		if (npc == PhonePeek.ResidentsThread)
		{
			OpenDevice(ShellMenu.Device.Phone, ShellMenu.SocialTab.Residents);
			return;
		}
		ShellMenu.PreselectChat(npc);
		OpenDevice(ShellMenu.Device.Phone, ShellMenu.SocialTab.Messenger);
	}

	private bool _presetAsked;

	/// <summary>还没选过玩法预设：进存档、能自由走动后打开一次手机里的预设页（关掉也算选了“保持现在的设置”）。</summary>
	private void AskPresetOnce()
	{
		ModConfig c = _config;
		if (_presetAsked || !string.IsNullOrEmpty(c.PlayPreset) || !c.ModOn || !Context.IsPlayerFree || StardewValley.Game1.activeClickableMenu != null || _saveData.Current == null)
		{
			return;
		}
		_presetAsked = true;
		c.PlayPreset = "keep";
		SaveConfig(c);
		ShellMenu menu = new ShellMenu(_shell, ShellMenu.Tab.Settings, null, null);
		StardewValley.Game1.activeClickableMenu = menu;
		menu.OpenPreset(firstRun: true);
	}

	private void OpenDevice(ShellMenu.Device device, ShellMenu.SocialTab? chat = null)
	{
		if (Context.IsWorldReady && _saveData.Current != null)
		{
			StardewValley.Game1.playSound("bigSelect");
			StardewValley.Game1.activeClickableMenu = new ShellMenu(_shell, chat == null ? null : ShellMenu.Tab.Social, chat, device: device);
		}
	}

	private void OpenShell(string where)
	{
		if (where is "phone" or "computer")
		{
			OpenDevice(where == "phone" ? ShellMenu.Device.Phone : ShellMenu.Device.Computer);
			return;
		}
		string arg = where.Contains(':') ? where[(where.IndexOf(':') + 1)..] : "";
		where = where.Contains(':') ? where[..where.IndexOf(':')] : where;
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("进了存档才能打开外壳。");
			return;
		}
		(ShellMenu.Tab? tab, ShellMenu.SocialTab? sub) = where.Trim().ToLowerInvariant() switch
		{
			"" => ((ShellMenu.Tab?)null, (ShellMenu.SocialTab?)null),
			"social" => (ShellMenu.Tab.Social, null),
			"contacts" or "villagers" or "vdiary" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Contacts),
			"gossip" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Gossip),
			"residents" or "group" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Residents),
			"messenger" or "msg" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Messenger),
			"letters" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Letters),
			"diary" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Diary),
			"arcs" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Arcs),
			"outings" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Outings),
			"partners" or "spouse" => (ShellMenu.Tab.Social, ShellMenu.SocialTab.Partners),
			"world" => (ShellMenu.Tab.World, null),
			"market" or "commissions" or "help" or "farmhelp" or "mine" or "errand" or "ledger" or "belongings" or "loan" => (ShellMenu.Tab.World, null),
			"news" or "paper" => (ShellMenu.Tab.World, null),
			"settings" or "profile" or "cards" or "aistatus" or "npccompat" or "preset" or "studio" => (ShellMenu.Tab.Settings, null),
			"today" => (ShellMenu.Tab.Today, null),
			"apps" or "mart" or "where" or "mood" or "year" or "web" or "gtree" or "reviews" or "pelican" or "agenda" or "horoscope" or "sky" or "ads" or "whosaid" or "junimo" or "family" or "family_journal" or "auction" or "election" or "court" => (ShellMenu.Tab.Apps, null),
			_ => (null, null)
		};
		ShellMenu.WorldTab? world = where.Trim().ToLowerInvariant() switch
		{
			"market" => ShellMenu.WorldTab.Market,
			"commissions" or "mine" or "errand" => ShellMenu.WorldTab.Commissions,
			"ledger" or "belongings" or "loan" => ShellMenu.WorldTab.Ledger,
			"help" or "farmhelp" => ShellMenu.WorldTab.Help,
			"news" or "paper" => ShellMenu.WorldTab.News,
			"world" => ShellMenu.WorldTab.Village,
			_ => null
		};
		if (where.Trim().ToLowerInvariant() == "mine")
		{
			ShellMenu.ShowMyErrands();
		}
		if (where.Trim().Equals("app", StringComparison.OrdinalIgnoreCase))
		{
			// 调试和截图：直接打开某个应用，比如 app:help、app:chores、app:mart；app:help:trouble 打开使用帮助的某一条。
			ShellMenu apps = new ShellMenu(_shell, ShellMenu.Tab.Apps, null, null);
			StardewValley.Game1.activeClickableMenu = apps;
			string appTarget = arg.Trim();
			if (appTarget.StartsWith("auction:", StringComparison.OrdinalIgnoreCase) && int.TryParse(appTarget[8..].Trim(), out int appAuctionTab))
			{
				apps.OpenApp("auction");
				SelectAuctionTabV100(apps, appAuctionTab);
			}
			else if (appTarget.StartsWith("election:", StringComparison.OrdinalIgnoreCase) && int.TryParse(appTarget[9..].Trim(), out int appElectionTab))
			{
				apps.OpenApp("election");
				SelectElectionTabV101(apps, appElectionTab);
			}
			else if (appTarget.StartsWith("court:", StringComparison.OrdinalIgnoreCase) && int.TryParse(appTarget[6..].Trim(), out int appCourtTab))
			{
				apps.OpenApp("court");
				SelectCourtTabV102(apps, appCourtTab);
			}
			else
			{
				apps.OpenApp(appTarget);
			}
			return;
		}
		ShellMenu menu = new ShellMenu(_shell, tab, sub, world);
		StardewValley.Game1.activeClickableMenu = menu;
		switch (where.Trim().ToLowerInvariant())
		{
		case "errand":
			menu.OpenErrand(arg);
			return;
		case "belongings":
		case "loan":
			menu.OpenLedger(arg, where.Trim().ToLowerInvariant() == "loan");
			return;
		case "profile":
			menu.OpenProfile();
			return;
		case "cards":
			menu.OpenCards();
			return;
		case "studio":
			menu.OpenPersonaStudio(int.TryParse(arg.Trim(), out int studioTab) ? studioTab : 0);
			return;
		case "aistatus":
			menu.OpenAiStatus();
			return;
		case "preset":
			menu.OpenPreset(arg.Trim() == "first");
			return;
		case "npccompat":
			menu.OpenNpcCompat();
			return;
		case "vdiary":
			menu.OpenVillagerDiary(arg);
			return;
		case "family_journal":
			menu.OpenFamilyJournal(int.TryParse(arg.Trim(), out int fjTab) ? fjTab : 0);
			return;
		}
		if (tab == ShellMenu.Tab.Apps && where.Trim().ToLowerInvariant() is string app && app != "apps")
		{
			menu.OpenApp(app == "gtree" ? "gossip" : app);
			if (app == "auction" && int.TryParse(arg.Trim(), out int auctionTab))
			{
				SelectAuctionTabV100(menu, auctionTab);
			}
			else if (app == "election" && int.TryParse(arg.Trim(), out int electionTab))
			{
				SelectElectionTabV101(menu, electionTab);
			}
			else if (app == "court" && int.TryParse(arg.Trim(), out int courtTab))
			{
				SelectCourtTabV102(menu, courtTab);
			}
		}
	}

	private void WireModule11ShellContext()
	{
		_shell.Conflicts = _conflicts;
		_shell.Landmarks = _landmarks;
		_shell.Benefits = _benefits;
		_shell.OpenConflictModal = OpenConflictModalV090;
	}

	private void WireModule12ShellContext()
	{
		_shell.FamilyKids = BuildFamilyKidsSnapshot;
		_shell.FamilyMilestones = BuildFamilyMilestonesSnapshot;
		_shell.FamilyPetAlerts = BuildFamilyPetAlertsSnapshot;
		_shell.FamilyPolaroids = GetFamilyPolaroidsSnapshot;
		_shell.LoadFamilyPolaroidTex = fileName => _formalDates?.Capture.GetTexture(fileName);
		_shell.OpenFamilyJournal = tab => OpenFamilyJournalInShell(tab);
	}

	private void WireModule15ShellContext()
	{
		_shell.SyncHealth = () =>
		{
			if (_net == null)
			{
				return ((int)AISV.Core.Net.SyncHealthLevel.Gray, Tr.Get("sync.solo", "单人模式"), Tr.Get("sync.soloHint", "当前为本地单人模式"));
			}
			AISV.Core.Net.SyncHealthSnapshot s = _net.GetSyncHealth();
			return ((int)s.Level, s.Label, s.Detail);
		};
	}

	private void WireAuctionV100ShellContext()
	{
		_shell.AuctionOverview = () => _auction?.GetOverview() ?? AISV.Core.Auction.AuctionAppOverviewDto.Empty;
		_shell.AuctionConsign = (slot, reserve) => _auction?.ConsignItem(slot, reserve) ?? new AISV.Core.Auction.AuctionBidActionResult(false, "尚未就绪。");
		_shell.AuctionPlaceBid = pct =>
		{
			if (_auction == null)
			{
				return new AISV.Core.Auction.AuctionBidActionResult(false, "尚未就绪。");
			}
			return pct <= 0 ? _auction.StartManualPreviewOrJoin() : _auction.PlaceQuickBid(pct);
		};
		_shell.AuctionPass = () => _auction?.PassTurn();
		_shell.AuctionHud = () => _auction?.GetHudSnapshot() ?? AISV.Core.Auction.AuctionHudSnapshot.Empty;
	}

	private void WireElectionShellContext()
	{
		_shell.ElectionOverview = () => _election?.GetOverview() ?? AISV.Core.Election.ElectionOverviewDto.Empty;
		_shell.ElectionRegister = () => _election?.RegisterPlayer() ?? new AISV.Core.Election.ElectionActionResult(false, "尚未就绪。");
		_shell.ElectionStartDebate = () =>
		{
			if (_election == null)
			{
				return new AISV.Core.Election.ElectionActionResult(false, "尚未就绪。");
			}
			AISV.Core.Election.ElectionActionResult res = _election.StartOrResumeDebate();
			if (res.Ok)
			{
				OpenOrWarpToElectionDebateV101();
			}
			return res;
		};
		_shell.ElectionSubmitPitch = pitch => _election?.SubmitDebatePitch(pitch) ?? new AISV.Core.Election.ElectionActionResult(false, "尚未就绪。");
		_shell.ElectionOpenBallot = OpenElectionBallotMenuV101;
		_shell.ElectionPickBuff = buffKindInt => _election?.PickWinnerBuff(buffKindInt) ?? new AISV.Core.Election.ElectionActionResult(false, "尚未就绪。");
		_shell.ElectionEnactPolicy = policyKindInt => _election?.EnactCouncilPolicy(policyKindInt) ?? new AISV.Core.Election.ElectionActionResult(false, "尚未就绪。");
	}

	private void WireCourtShellContext()
	{
		_shell.CourtOverview = () => _court?.GetOverview() ?? AISV.Core.Court.CourtOverviewDto.Empty;
		_shell.CourtGetHearing = () => _court?.GetHearingState() ?? AISV.Core.Court.CourtHearingStateDto.Empty;
		_shell.CourtOpenHearing = () =>
		{
			if (_court == null)
			{
				return new AISV.Core.Court.CourtActionResult(false, "尚未就绪。");
			}
			AISV.Core.Court.CourtActionResult res = _court.StartOrResumeHearing();
			if (res.Ok)
			{
				OpenOrWarpToCourtHearingV102();
			}
			return res;
		};
		_shell.CourtSubmitTurn = (arg, exId) => _court?.SubmitHearingTurn(arg, exId) ?? new AISV.Core.Court.CourtActionResult(false, "尚未就绪。");
		_shell.CourtAccuse = suspectNpc => _court?.AccuseMysterySuspect(suspectNpc) ?? new AISV.Core.Court.CourtActionResult(false, "尚未就绪。");
		_shell.CourtLatestNewspaper = () => _court?.GetLatestNewspaper();
		_shell.CourtOpenNewspaper = OpenCourtNewspaperMenuV102;
		_shell.CourtLoadNewspaperTex = pathOrId => _court?.LoadNewspaperTexture(pathOrId);
	}

	private void OnTextedBeside(StardewValley.NPC npc, string device)
	{
		string farmer = AwarenessSystem.PlayerName;
		string where = npc.currentLocation?.NameOrUniqueName ?? StardewValley.Game1.currentLocation.NameOrUniqueName;
		Dictionary<string, string> details = Observation.Map(("device", device), ("nearPhrase", device == "手机" ? "手机屏幕亮着" : "隔着电脑屏幕"));
		_awareness.Record(new Observation("phone_text", farmer, npc.Name, where, $"{farmer}站在{npc.displayName}身边，却给{npc.displayName}发消息。", npc.Tile, details, Exclude: new[] { npc.Name }));
	}
}
