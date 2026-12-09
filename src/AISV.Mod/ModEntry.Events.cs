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

/// <summary>SMAPI 事件：进存档、换天、存档、回标题、按键、资源请求。</summary>
public sealed partial class ModEntry
{
	private void OnGameLaunched(object? sender, GameLaunchedEventArgs e)
	{
		AISV.Game.Compat.FarmersStoreWatcher.Attach(Helper, _harmony, () => _config, _mart.Sales, _log);
		GmcmSettings.Register(Helper, ModManifest, () => _config, ApplyGmcmConfig, ImeCandidateWindow.SetVariable);
		StartCompatibilityScan();
		_promo.Content.Refresh();
		_adult.LoadCatalog(Helper.DirectoryPath, Helper.ModRegistry);
	}

	private void ApplyGmcmConfig(ModConfig config)
	{
		_config = config;
		Hearth.UseSkin("cottage");
		SyncNoticeSuppressionV078();
		_moments?.OnStyleChanged();
		if (Context.IsWorldReady)
		{
			_resortAttire?.OnConfigChanged();
			_npcWardrobe?.OnConfigChanged();
			_masquerade?.OnConfigChanged();
		}
	}

	private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
	{
		Kids.RegisterFamily();
		ChildRunaway.Sweep();
		KidGrowthService.Sweep();
		AISV.Game.Store.MartService.Sweep();
		_adventurerEncounter?.OnSaveLoaded();
		AISV.Game.World.HeartEventSource.Refresh(Helper, _log);
		StepTimer timer = new StepTimer("AI星露谷 进存档");
		using (timer.Step("打开存档数据"))
		{
			_saveData.Open();
		}
		using (timer.Step("村民快照"))
		{
			_npcs.RefreshWorld();
		}
		_social.Reset();
		ClearMemoryV074();
		_awareness.OnSaveLoaded();
		_sensors.OnSaveLoaded();
		_groups.Reset();
		_residents.Reset();
		_messenger.Reset();
		_villagerTexts.Reset();
		_petThoughts?.Reset();
		_favors.OnSaveLoaded();
		_arcs.OnSaveLoaded();
		_life.OnSaveLoaded();
		_villagerGrowth.OnSaveLoaded();
		_moments.OnSaveLoaded();
		_eco.Invalidate();
		_market.OnSaveLoaded();
		_commissions.OnSaveLoaded();
		_errands.OnSaveLoaded();
		_ledger.OnSaveLoaded();
		_gifts.OnSaveLoaded();
		_adult.OnSaveLoaded();
		_crew.OnSaveLoaded();
		_mineBanter.OnDayStarted();
		_tacticsWheel.Clear();
		_schedules.OnSaveLoaded();
		_meetups.OnSaveLoaded();
		_consequences.OnSaveLoaded(_mart.State);
		_stories.OnSaveLoaded();
		_news.OnSaveLoaded();
		OnModule14SaveLoaded();
		ReloadMartTagRules();
		_promo.OnSaveLoaded();
		_farmHelp.OnSaveLoaded();
		_offers.OnSaveLoaded();
		_net.OnSaveLoaded();
		OnRomanceV080SaveLoaded();
		OnSaveLoadedModule11();
		OnSaveLoadedModule12();
		OnSaveLoadedModule15();
		OnSaveLoadedAuctionV100();
		OnSaveLoadedElectionV101();
		OnSaveLoadedCourtV102();
		OnSaveLoadedFashionV110();
		// 角色卡放到后台读，主线程上拼提示词时只查内存。
		Task.Run(() =>
		{
			_npcs.Cards.Preload();
			MainThread.Run(() =>
			{
				_npcs.RefreshNames();
				if (Context.IsWorldReady)
				{
					_life?.RefreshCustomNpcGoals();
				}
			});
		});
		_log.Debug(timer.Summary());
	}

	private void OnDayStarted(object? sender, DayStartedEventArgs e)
	{
		if (_config.ModOn)
		{
			Hints.SendGuide();
		}
		_mart.OnDayStarted();
		ClearMartV077Visuals();
		_mart.RefreshOutdoorSurgeSnapshots();
		_boxes.OnDayStarted();
		_consequences.OnDayStarted();
		_spousePlan.OnDayStarted();
		if (_martContent.ShopsDirty)
		{
			_martContent.ShopsDirty = false;
			Helper.GameContent.InvalidateCache("Data/Shops");
		}
		Kids.RegisterFamily();
		_childBook?.Forget(Kids.All().Select(Kids.Key));
		_growth?.Forget(Kids.All().Select(Kids.Key));
		_kidGrowth.OnDayStarted();
		AISV.Game.World.HeartEventSource.Refresh(Helper, _log);
		HeadBubbles.Clear();
		_eco.Invalidate();
		_conversations.EndDayTransition();
		_talkClock.Reset();
		_profilePrompt.OnDayStarted();
		_festivals.Reset();
		_dialogue.StartNewDay();
		_ai.StartNewDay();
		_npcs.Eligibility.StartNewDay();
		_npcs.RefreshWorld();
		_social.OnDayStarted();
		ClearMemoryV074();
		_arcs.OnDayStarted();
		_life.OnDayStarted();
		_villagerGrowth.OnDayStarted();
		_awareness.OnDayStarted();
		_teases.OnDayStarted();
		_sensors.OnDayStarted();
		_groups.OnDayStarted();
		_villagerTexts.OnDayStarted();
		_favors.OnDayStarted();
		_outings.OnDayStarted();
		_scenes.OnDayStarted();
		_moments.OnDayStarted();
		_market.OnDayStarted();
		_commissions.OnDayStarted();
		_errands.OnDayStarted();
		_ledger.OnDayStarted();
		_apps.OnDayStarted();
		_crew.OnDayStarted();
		_mineBanter.OnDayStarted();
		_tacticsWheel.Clear();
		_schedules.OnDayStarted();
		_meetups.OnDayStarted();
		_stories.OnDayStarted();
		_news.TryDeliverMail();
		OnModule14DayStarted();
		_promo.OnDayStarted();
		_phone.OnDayStarted();
		_farmHelp.OnDayStarted();
		_offers.OnDayStarted();
		OnRomanceV080DayStarted();
		OnModule16V081DayStarted();
		OnDayStartedModule11();
		OnDayStartedModule12();
		OnDayStartedModule15();
		OnDayStartedAuctionV100();
		OnDayStartedElectionV101();
		OnDayStartedCourtV102();
		OnDayStartedFashionV110();
	}

	private void OnDayEnding(object? sender, DayEndingEventArgs e)
	{
		_crew.ReleaseAll("一天结束");
		_adventurerEncounter?.CleanupAll();
		_mineBanter.OnDayEnding();
		_tacticsWheel.Clear();
		_runaway.Cleanup();
		_kidGrowth.Cleanup();
		_spousePlan.Cleanup();
		_mart.OnDayEnding();
		ClearMartV077Visuals();
		if (_martContent.LastFine > 0)
		{
			Helper.GameContent.InvalidateCache("Data/Mail");
		}
		_conversations.BeginDayTransition();
		_groups.Reset();
		_festivals.OnDayEnding();
		_sensors.OnDayEnding();
		_looks.Reset();
		_awareness.OnDayEnding();
		_moments.OnDayEnding();
		_news.OnDayEnding();
		_ledger.OnDayEnding();
		_social.OnDayEnding();
		_market.OnDayEnding();
		_farmHelp.OnDayEnding();
		_stories.OnDayEnding();
		_schedules.OnDayEnding();
		OnRomanceV080DayEnding();
		OnDayEndingModule11();
		OnDayEndingModule12();
		OnDayEndingModule15();
		OnDayEndingAuctionV100();
		OnDayEndingElectionV101();
		OnDayEndingCourtV102();
		OnDayEndingFashionV110();
		NpcBusy.Reset();
	}

	/// <summary>F9 打开外壳，F6 直接到八卦页（只在能自由行动、没开别的菜单时）。</summary>
	private void OnButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (!Context.IsPlayerFree || StardewValley.Game1.IsChatting)
		{
			return;
		}
		OnButtonPressedAuctionV100(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		_mart.OnButtonPressed(e, Helper.Input);
		_boxes.OnButtonPressed(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		OnButtonPressedModule11(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		OnButtonPressedModule12(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		OnButtonPressedCourtV102(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		OnButtonPressedFashionV110(e);
		if (Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}
		bool altHeld = Helper.Input.IsDown(SButton.LeftAlt) || Helper.Input.IsDown(SButton.RightAlt);
		if (e.Button.IsActionButton() && (AISV.Game.Phone.FarmComputer.IsAt(e.Cursor.Tile) || AISV.Game.Phone.FarmComputer.IsAt(e.Cursor.GrabTile)))
		{
			Helper.Input.Suppress(e.Button);
			OpenDevice(ShellMenu.Device.Computer);
		}
		else if (altHeld && e.Button.IsActionButton() && (AISV.Game.Phone.FarmComputer.IsVanillaFarmComputerAt(e.Cursor.Tile) || AISV.Game.Phone.FarmComputer.IsVanillaFarmComputerAt(e.Cursor.GrabTile)))
		{
			Helper.Input.Suppress(e.Button);
			OpenDevice(ShellMenu.Device.Computer);
		}
		else if (Matches(_config.KeyImmersion, e.Button))
		{
			Helper.Input.Suppress(e.Button);
			SetImmersionModeV078(!_config.ImmersionMode, showToast: true);
		}
		else if (Matches(_config.KeyPhone, e.Button))
		{
			OpenDevice(ShellMenu.Device.Phone);
		}
		else if (Matches(_config.KeyShell, e.Button))
		{
			OpenShell("");
		}
		else if (Matches(_config.KeyRumors, e.Button))
		{
			UsageNote.Note("key.gossip");
			OpenShell("gossip");
		}
		else if (Matches(_config.KeyAboutMe, e.Button))
		{
			OpenShell("profile");
		}
	}

	private static bool Matches(string? key, SButton pressed)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}
		ReadOnlySpan<char> span = key.AsSpan();
		while (!span.IsEmpty)
		{
			int comma = span.IndexOf(',');
			ReadOnlySpan<char> token = (comma >= 0 ? span[..comma] : span).Trim();
			if (!token.IsEmpty && Enum.TryParse(token, true, out SButton b) && b == pressed && b != SButton.None)
			{
				return true;
			}
			if (comma < 0)
			{
				break;
			}
			span = span[(comma + 1)..];
		}
		return false;
	}

	private static void AnnounceFocus()
	{
		if (AISV.Core.Apps.FocusClock.Shared.RollOver(DateTime.UtcNow) && Context.IsWorldReady)
		{
			StardewValley.Game1.playSound("reward");
			StardewValley.Game1.addHUDMessage(new StardewValley.HUDMessage(AISV.Core.Apps.FocusClock.Shared.Resting ? Tr.Get("tools.focus.doneWork", "专心时间到了，歇一会儿吧。") : Tr.Get("tools.focus.doneRest", "歇够了，开始下一轮吧。")));
		}
	}

	/// <summary>Data/mail 里加上村民的信。</summary>
	private void OnAssetRequested(object? sender, AssetRequestedEventArgs e)
	{
		_martContent.Enabled = _config.FarmerMart;
		_martContent.OnAssetRequested(e);
		_boxes.Content.Enabled = _config.FarmerMart && _config.BlindBoxes;
		_boxes.Content.OnAssetRequested(e);
		_consequences.OnAssetRequested(e);
		_life.OnAssetRequested(e);
		_kidGrowth.OnAssetRequested(e);
		_mart.EditShops(e);
		Hints.EditMail(e);
		_looks.OnAssetRequested(e);
		_phone.OnAssetRequested(e);
		_computer.OnAssetRequested(e);
		if (e.NameWithoutLocale.IsEquivalentTo("Data/mail"))
		{
			e.Edit(asset => AISV.Game.Phone.PhoneItem.EditMail(asset.AsDictionary<string, string>().Data));
		}
		if (_saveData.Current != null)
		{
			ContentCache.ProvideMissingEventTable(e);
			_favors.OnAssetRequested(e);
			_outings.OnAssetRequested(sender, e);
			_scenes.OnAssetRequested(sender, e);
		}
		if (e.NameWithoutLocale.IsEquivalentTo("Data/mail") && _saveData.Current != null)
		{
			e.Edit(asset =>
			{
				IDictionary<string, string> data = asset.AsDictionary<string, string>().Data;
				_social.EditMail(data);
				_news.EditMail(data);
				_promo.EditMail(data);
			});
		}
	}

	private void OnSaving(object? sender, SavingEventArgs e)
	{
		_crew?.ReleaseAll("存档");
		_adventurerEncounter?.CleanupAll();
		_runaway?.Cleanup();
		_kidGrowth.Cleanup();
		_spousePlan?.Cleanup();
		_petThoughts?.Reset();
		CleanupDemoStandInsModule12();
		ResetPendingStageV100();
		_auction?.ForceCleanupAll();
		OnSavingElectionV101();
		OnSavingCourtV102();
		OnSavingFashionV110();
		_mart?.CleanupVisits();
		_mart?.CleanupClerks();
		ClearMartV077Visuals();
		_consequences?.OnReturnedToTitle();
		_sensors.OnSaving();
		_awareness.OnSaving();
		StepTimer timer = new StepTimer("AI星露谷 保存");
		int written;
		using (timer.Step("写存档数据"))
		{
			written = _saveData.Commit();
		}
		_log.Debug(timer.Summary() + $"（写了 {written} 个文件）");
	}

	private void OnReturnedToTitle(object? sender, ReturnedToTitleEventArgs e)
	{
		_adventurerEncounter?.OnReturnedToTitle();
		_runaway?.Cleanup();
		_kidGrowth.Cleanup();
		_spousePlan?.Cleanup();
		_petThoughts?.Reset();
		_mart?.CleanupVisits();
		_mart?.CleanupClerks();
		ClearMartV077Visuals();
		_boxes?.OnReturnedToTitle();
		_conversations.ResetDaily();
		_conversations.EndDayTransition();
		_talkClock.Reset();
		_profilePrompt.Reset();
		_dialogue.Reset();
		_festivals.Reset();
		_sensors.OnReturnedToTitle();
		_looks.Reset();
		_awareness.OnReturnedToTitle();
		_teases.OnReturnedToTitle();
		_moments.OnReturnedToTitle();
		_market.OnReturnedToTitle();
		_commissions.OnReturnedToTitle();
		_errands.OnReturnedToTitle();
		_ledger.OnReturnedToTitle();
		_gifts.OnReturnedToTitle();
		_adult.OnReturnedToTitle();
		_crew.ReleaseAll("回标题");
		_crew.OnSaveLoaded();
		_mineBanter.OnReturnedToTitle();
		_tacticsWheel.Clear();
		_schedules.OnReturnedToTitle();
		_meetups.OnReturnedToTitle();
		_stories.OnReturnedToTitle();
		_news.OnReturnedToTitle();
		OnModule14ReturnedToTitle();
		_offers.OnReturnedToTitle();
		_groups.Reset();
		_residents.Reset();
		_messenger.Reset();
		_villagerTexts.Reset();
		_petThoughts?.Reset();
		_social.Reset();
		_customNpcLiveOverlay?.ResetSession(Helper);
		VillageRelations.ExtraChild = null;
		VillageRelations.ExtraFamily = null;
		VillageRelations.ExtraKnownPair = null;
		VillageRelations.ExtraCanRomance = null;
		AISV.Core.World.WorldData.ExtraClose = null;
		AISV.Core.World.WorldData.ExtraBirthdays = null;
		ClearMemoryV074();
		_net.OnReturnedToTitle();
		OnRomanceV080ReturnedToTitle();
		OnModule16V081ReturnedToTitle();
		OnReturnedToTitleModule11();
		OnReturnedToTitleModule12();
		OnReturnedToTitleModule15();
		OnReturnedToTitleAuctionV100();
		OnReturnedToTitleElectionV101();
		OnReturnedToTitleCourtV102();
		OnReturnedToTitleFashionV110();
		NpcBusy.Reset();
		_saveData.Close();
	}

	private void OnModule16V081UpdateTicked() => _adventurerEncounter?.OnUpdateTicked();

	private void OnModule16V081Warped(StardewValley.GameLocation? oldLoc, StardewValley.GameLocation? newLoc) =>
		_adventurerEncounter?.OnWarped(oldLoc, newLoc);
}
