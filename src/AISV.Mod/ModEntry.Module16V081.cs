using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using AISV.Core.Compat;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Core.World;
using AISV.Game.Companions;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Persona;
using AISV.UI.Dialogue;
using AISV.UI.Shell;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>v0.8.1（Module 16）自定义 NPC 角色工坊、居民身份证导出、红绿灯自检与开放 API 接线。</summary>
public sealed partial class ModEntry
{
	private VanillaFarmerArtBuilder _vanillaArtBuilder = null!;
	private CustomNpcPackExporter _customNpcExporter = null!;
	private CustomNpcLiveOverlay? _customNpcLiveOverlay;
	private AdventurerEncounterService? _adventurerEncounter;
	private VillagerIdCardRenderer _idCardRenderer = null!;
	private readonly OpenApiRegistry _openApiRegistry = OpenApiRegistry.Shared;
	private static readonly Regex StudioChildAppearanceRegex = new(
		@"\b(child|teen|teenager|minor)\b|儿童|少年|未成年|小孩|幼童",
		RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private void InitModule16V081(IModHelper helper, IMonitor log)
	{
		_vanillaArtBuilder = new VanillaFarmerArtBuilder(_log);
		_customNpcExporter = new CustomNpcPackExporter(helper.DirectoryPath, _log, _vanillaArtBuilder, ownsArtBuilder: true);
		_customNpcLiveOverlay = new CustomNpcLiveOverlay(_log);
		helper.Events.Content.AssetRequested += (_, e) => _customNpcLiveOverlay?.OnAssetRequested(e);
		_adventurerEncounter = new AdventurerEncounterService(() => _config, _npcs, _crew, _log);
		_conversations.AddStandInHandler((standInNpc, who) =>
			_adventurerEncounter != null && _adventurerEncounter.TryHandleStandInClick(
				standInNpc,
				who,
				(realNpc, contextHint) => _conversations.StartEncounterChat(realNpc, contextHint),
				(title, rawChoices) =>
				{
					List<InteractChoiceMenu.Choice> menuChoices = new List<InteractChoiceMenu.Choice>(rawChoices.Count);
					for (int i = 0; i < rawChoices.Count; i++)
					{
						(string label, string iconName, Action choose) = rawChoices[i];
						InteractChoiceMenu.Icon icon = (iconName ?? "").Trim().ToLowerInvariant() switch
						{
							"sword" => InteractChoiceMenu.Icon.Sword,
							"backpack" => InteractChoiceMenu.Icon.Backpack,
							"heart" => InteractChoiceMenu.Icon.Heart,
							"hug" => InteractChoiceMenu.Icon.Hug,
							_ => InteractChoiceMenu.Icon.Talk
						};
						menuChoices.Add(new InteractChoiceMenu.Choice(label, icon, choose));
					}
					Game1.activeClickableMenu = new InteractChoiceMenu(standInNpc, menuChoices, title);
				}));
		_idCardRenderer = new VillagerIdCardRenderer(_log, _vanillaArtBuilder);

		_shell.ExportCustomNpcPack = (draft, spritePng, portraitPng) =>
			SaveCustomNpcPackV081(draft, spritePng, portraitPng, previousNpcId: null);
		_shell.ExportCustomNpcPackWithRename = (draft, spritePng, portraitPng, previousNpcId) =>
			SaveCustomNpcPackV081(draft, spritePng, portraitPng, previousNpcId);
		_shell.DeleteCustomNpcPack = DeleteCustomNpcPackV081;

		_shell.ExportIdCardPng = (npcName, draft, card) =>
		{
			NPC? npc = string.IsNullOrWhiteSpace(npcName) ? null : GameState.FindNpc(npcName.Trim());
			return _idCardRenderer.ExportIdCard(
				Game1.graphics.GraphicsDevice,
				Game1.spriteBatch,
				helper.DirectoryPath,
				npc,
				draft,
				card);
		};

		_shell.RunTrafficLightCheck = done =>
		{
			_selfCheck.RunStructured(snapshot =>
			{
				_shell.LastSelfCheck = snapshot;
				done?.Invoke(snapshot);
			});
		};

		_shell.LoadCustomNpcDrafts = () => _customNpcExporter.LoadDrafts();

		_shell.OpenPersonaStudio = () => OpenPersonaStudioV081();

		_shell.BuildStudioSprite = _vanillaArtBuilder.BuildSpriteSheet;
		_shell.BuildStudioPortrait = _vanillaArtBuilder.BuildPortraitSheet;
		_shell.GetStudioVanillaCatalog = _vanillaArtBuilder.GetCatalog;
		_shell.LoadStudioPng = (gd, path, minW, minH) =>
		{
			bool ok = CustomNpcArtBuilder.TryLoadCustomPng(gd, path, minW, minH, out Texture2D? tex, out string? error);
			return ok ? (tex, null) : (null, error);
		};

		Action<string, CharacterCard, string, Action<string?>>? prevTryChat = _shell.TryChat;
		_shell.TryChat = (npc, card, text, done) =>
		{
			if (Game1.getCharacterFromName(npc) != null && prevTryChat != null)
			{
				prevTryChat(npc, card, text, done);
				return;
			}
			RunStudioPreviewChatV081(npc, card, text, done);
		};

		helper.ConsoleCommands.Add(
			"aisv_v081_studio",
			"打开 v0.8.1 自定义 NPC 角色工坊并支持一键试聊或保存 CP 内容包。\n用法：aisv_v081_studio [appearance|persona|world|trial|savecp]",
			(_, args) => StudioV081Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v081_adventurer",
			"调试独立冒险家野外偶遇（刷出/状态/清场）。\n用法：aisv_v081_adventurer [spawn|status|clear] [npcId]",
			(_, args) => AdventurerV081Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v081_idcard",
			"导出 v0.8.1 居民身份证 PNG 并打开预览界面。\n用法：aisv_v081_idcard [studio|<npcName>]",
			(_, args) => IdCardV081Command(args));

		helper.ConsoleCommands.Add(
			"aisv_v081_selfcheck",
			"确保预览 AI 就绪并打开 AI 状态页运行六项红绿灯健康自检。\n用法：aisv_v081_selfcheck",
			(_, _) => SelfCheckV081Command());

		helper.ConsoleCommands.Add(
			"aisv_v081_api_smoke",
			"运行 v0.8.1 开放 Mod 生态扩展 API 冒烟自检。\n用法：aisv_v081_api_smoke",
			(_, _) => ApiSmokeV081Command());

		log.Log("已挂载 v0.8.1（Module 16）自定义 NPC 工坊、居民身份证导出、红绿灯自检与开放 API 模块。", LogLevel.Debug);
	}

	private void OnModule16V081DayStarted()
	{
		_selfCheck?.ResetPending();
		_openApiRegistry.PruneExpired(GameState.Today.TotalDays);
		_adventurerEncounter?.OnDayStarted();
	}

	private ExportPackResult SaveCustomNpcPackV081(
		CustomNpcDraft draft,
		string? spritePng,
		string? portraitPng,
		string? previousNpcId)
	{
		CustomNpcDraft normalizedDraft = CustomNpcStudioRules.NormalizeDraft(draft);
		ExportPackResult res = _customNpcExporter.SaveDraftAndGeneratePack(
			Game1.graphics.GraphicsDevice,
			normalizedDraft,
			_npcs?.Cards,
			spritePng,
			portraitPng,
			previousNpcId);
		if (res.Ok && _customNpcLiveOverlay != null)
		{
			string? prevId = string.IsNullOrWhiteSpace(previousNpcId) ? null : previousNpcId.Trim();
			if (!string.IsNullOrEmpty(prevId) && !string.Equals(prevId, res.NpcId, StringComparison.OrdinalIgnoreCase))
			{
				ReleaseDeletedCustomNpcRuntimeV081(prevId);
				_customNpcExporter.ApplyLiveHotReload(
					Helper,
					_customNpcLiveOverlay,
					prevId,
					updatedDraft: null,
					deleted: true,
					refreshDirectory: null);
			}
			_customNpcExporter.ApplyLiveHotReload(
				Helper,
				_customNpcLiveOverlay,
				res.NpcId,
				normalizedDraft,
				deleted: false,
				refreshDirectory: RefreshCustomNpcWorldStateV081,
				exportResult: res);
		}
		return res;
	}

	private DeletePackResult DeleteCustomNpcPackV081(string npcId)
	{
		DeletePackResult res = _customNpcExporter.DeleteDraftAndRegeneratePack(npcId, _npcs?.Cards);
		if (res.Ok)
		{
			ReleaseDeletedCustomNpcRuntimeV081(res.NpcId);
			if (_customNpcLiveOverlay != null)
			{
				_customNpcExporter.ApplyLiveHotReload(
					Helper,
					_customNpcLiveOverlay,
					res.NpcId,
					updatedDraft: null,
					deleted: true,
					refreshDirectory: RefreshCustomNpcWorldStateV081);
			}
			else
			{
				RefreshCustomNpcWorldStateV081();
			}
		}
		return res;
	}

	private void ReleaseDeletedCustomNpcRuntimeV081(string npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return;
		}
		string id = npcId.Trim();
		if (NpcBusy.IsHeld(id, AdventurerEncounterService.EncounterReason))
		{
			_adventurerEncounter?.CleanupAll();
		}
		if (Context.IsMainPlayer)
		{
			string? clerkNpc = _mart?.State?.Clerks
				.FirstOrDefault(c => string.Equals(c.Npc, id, StringComparison.OrdinalIgnoreCase))?.Npc;
			if (!string.IsNullOrEmpty(clerkNpc))
			{
				_mart?.Fire(clerkNpc);
			}
			if (_crew != null && !_crew.SendHome(id) && Game1.getCharacterFromName(id) is NPC liveNpc)
			{
				_crew.EndSiteWork(liveNpc);
			}
		}
		if (NpcBusy.Why(id) is string busyOwner && !string.IsNullOrWhiteSpace(busyOwner))
		{
			NpcBusy.Release(id, busyOwner);
		}
		NpcBusy.Release(id);
	}

	private void RefreshCustomNpcWorldStateV081()
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		_npcs?.RefreshWorld();
		_social?.RefreshCustomNpcAnchors();
		_social?.ConfigureCustomVillageRelations();
		_life?.RefreshCustomNpcGoals();
	}

	private void OnModule16V081ReturnedToTitle()
	{
		_selfCheck?.ResetPending();
		_shell.LastSelfCheck = null;
		_vanillaArtBuilder?.ResetSession();
		_idCardRenderer?.Dispose();
		_idCardRenderer = new VillagerIdCardRenderer(_log, _vanillaArtBuilder);
		_openApiRegistry.ClearSession();
	}

	private void EnsureModule16PreviewAiReady()
	{
		_config.CustomNpcStudioOn = true;
		EnsurePreviewAiReady();
	}

	private ShellMenu? OpenPersonaStudioV081(int tab = 0, bool triggerSampleTrial = false, bool triggerIdCard = false)
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("进了存档才能打开角色工坊。");
			return null;
		}
		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Settings, null, null);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}
		menu.OpenPersonaStudio(tab, triggerSampleTrial, triggerIdCard);
		return menu;
	}

	private void StudioV081Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("先进存档。");
			return;
		}

		EnsureModule16PreviewAiReady();
		string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "appearance";
		if (mode == "savecp")
		{
			ShellMenu? menu = GetOpenPersonaStudioMenuV081(tab: 1) ?? OpenPersonaStudioV081(tab: 1);
			ExportPackResult? res = TryTriggerOpenStudioSaveCpV081(menu);
			if (res == null)
			{
				CustomNpcDraft draft = _customNpcExporter.LoadDrafts().FirstOrDefault() ?? CreateDefaultStudioDraftV081();
				res = SaveCustomNpcPackV081(draft, null, null, null);
				if (res.Ok)
				{
					menu?.Notice(Tr.Get("studio.ok.cpPack", "已保存 {{id}}（共 {{n}} 位），导出路径：{{path}}",
						("id", res.NpcId), ("n", res.TotalNpcsInPack), ("path", res.PackPath)));
				}
				else
				{
					menu?.Notice(Tr.Get("studio.err.cpPack", "保存内容包失败：{{err}}", ("err", res.Error)));
				}
			}
			if (res.Ok)
			{
				_log.Info($"[v081_studio] AISV_V081_STUDIO_SAVECP=PASS id={res.NpcId} count={res.TotalNpcsInPack} pack={res.PackPath} sprite={res.SpritePath} portrait={res.PortraitPath}");
			}
			else
			{
				_log.Warn($"[v081_studio] AISV_V081_STUDIO_SAVECP=FAIL err={res.Error}");
			}
			return;
		}

		int tab = mode switch
		{
			"persona" => 1,
			"world" => 2,
			"trial" => 3,
			_ => 0
		};
		bool triggerTrial = mode == "trial";
		OpenPersonaStudioV081(tab, triggerSampleTrial: triggerTrial);
		_log.Info($"[v081_studio] 已打开角色工坊（tab={tab}, trial={triggerTrial}）。");
	}

	private void AdventurerV081Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (_adventurerEncounter == null)
		{
			_log.Warn("[v081_adventurer] 独立冒险家偶遇服务尚未初始化。");
			return;
		}
		string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status";
		switch (mode)
		{
			case "spawn":
			{
				string? npcId = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1].Trim() : null;
				_log.Info("[v081_adventurer] " + _adventurerEncounter.ForceSpawnInCurrentLocation(npcId));
				break;
			}
			case "clear":
			{
				_adventurerEncounter.CleanupAll();
				_log.Info("[v081_adventurer] 已清空当前所有独立冒险家偶遇替身。");
				break;
			}
			default:
			{
				_log.Info("[v081_adventurer] " + _adventurerEncounter.GetStatusSummary());
				break;
			}
		}
	}

	private void IdCardV081Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_log.Info("先进存档。");
			return;
		}

		string target = args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0].Trim() : "Abigail";
		if (target.Equals("studio", StringComparison.OrdinalIgnoreCase))
		{
			EnsureModule16PreviewAiReady();
			OpenPersonaStudioV081(tab: 0, triggerIdCard: true);
			_log.Info("[v081_idcard] 已在角色工坊中导出并打开居民身份证预览弹窗。");
			return;
		}

		NPC? npc = GameState.FindNpc(target);
		if (npc == null)
		{
			_log.Warn($"[v081_idcard] 找不到村民：{target}");
			return;
		}

		CharacterCard? card = _npcs.Cards.Get(npc.Name);
		IdCardExportResult res = _idCardRenderer.ExportIdCard(
			Game1.graphics.GraphicsDevice,
			Game1.spriteBatch,
			Helper.DirectoryPath,
			npc,
			null,
			card);

		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Social, ShellMenu.SocialTab.Contacts, null);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}
		else
		{
			menu.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Contacts);
		}

		if (res.Ok)
		{
			menu.OpenVillagerIdCard(npc.Name, res);
			menu.Notice(Tr.Get("studio.ok.idCard", "居民身份证已导出：{{path}}", ("path", res.FilePath)));
			_log.Info($"[v081_idcard] AISV_V081_IDCARD=PASS npc={npc.Name} path={res.FilePath} shareLen={res.ShareCode.Length}");
		}
		else
		{
			menu.Notice(Tr.Get("studio.err.idCard", "身份证导出失败：{{err}}", ("err", res.Error)));
			_log.Warn($"[v081_idcard] AISV_V081_IDCARD=FAIL npc={npc.Name} err={res.Error}");
		}
	}

	private void SelfCheckV081Command()
	{
		EnsureModule16PreviewAiReady();
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			_selfCheck.RunStructured(snapshot =>
			{
				_shell.LastSelfCheck = snapshot;
				_log.Info($"[v081_selfcheck] 已完成标题界面结构化自检：共 {snapshot.Items.Count} 项。");
			});
			return;
		}

		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Settings, null, null);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}
		menu.OpenAiStatus(runTrafficLightCheck: true);
		_log.Info("[v081_selfcheck] 已打开 AI 状态页并触发六项红绿灯健康自检。");
	}

	private void ApiSmokeV081Command()
	{
		if (GetApi() is not IAiStardewValleyApi api)
		{
			_log.Error("[v081_api_smoke] AISV_V081_API_SMOKE=FAIL reason=GetApi_null");
			return;
		}

		const string owner = "AISV.SmokeTest";
		const string smokeNpc = "AISV_SmokeTest_Npc";
		const string itemId = "(O)74";
		const string issueId = "smoke_issue_v081";

		bool prevExt = _config.OpenApiExtensionsOn;
		bool hadPriorData = _openApiRegistry.GetAuctionLots().Count > 0 || _openApiRegistry.GetCouncilIssues().Count > 0;
		_config.OpenApiExtensionsOn = true;
		try
		{
			string version = api.GetApiVersion();
			if (!string.Equals(version, "0.8.1", StringComparison.Ordinal))
			{
				_log.Error($"[v081_api_smoke] AISV_V081_API_SMOKE=FAIL reason=version_mismatch actual={version}");
				return;
			}

			bool lotOk = api.RegisterAuctionLot(owner, itemId, "Smoke Test Shard", 500, "Smoke test lot")
				&& _openApiRegistry.GetAuctionLots().Any(l => l.OwnerModId == owner && l.ItemQualifiedId == itemId);
			bool issueOk = api.RegisterCouncilIssue(owner, issueId, "Smoke Test Issue", "Smoke test summary")
				&& _openApiRegistry.GetCouncilIssues().Any(i => i.OwnerModId == owner && i.IssueId == issueId);

			bool ctxOk = !Context.IsWorldReady || Game1.Date == null
				? !api.InjectTemporaryContext(owner, smokeNpc, "Smoke test temporary note", 1)
				: api.InjectTemporaryContext(owner, smokeNpc, "Smoke test temporary note", 1)
				  && _openApiRegistry.GetTemporaryContextsFor(smokeNpc, Math.Max(0, Game1.Date.TotalDays)).Count > 0;

			bool optOk = api.RegisterNpcOptOut(owner, smokeNpc, "Smoke test opt-out")
				&& api.IsNpcOptedOut(smokeNpc);

			if (!lotOk || !issueOk || !ctxOk || !optOk)
			{
				_log.Error($"[v081_api_smoke] AISV_V081_API_SMOKE=FAIL lot={lotOk} issue={issueOk} ctx={ctxOk} opt={optOk}");
				return;
			}

			_log.Info("[v081_api_smoke] AISV_V081_API_SMOKE=PASS version=0.8.1 lot=True issue=True ctx=True optOut=True");
		}
		finally
		{
			_openApiRegistry.UnregisterNpcOptOut(smokeNpc);
			if (!hadPriorData)
			{
				_openApiRegistry.ClearSession();
			}
			_config.OpenApiExtensionsOn = prevExt;
		}
	}

	private void RunStudioPreviewChatV081(string npc, CharacterCard card, string text, Action<string?> done)
	{
		if (card == null || card.IsEmpty)
		{
			done(null);
			return;
		}
		GameDate today = GameState.Today;
		WorldSnapshot world = GameState.World();
		NpcPersona preview = _npcs.Preview(npc, card);
		string displayName = !string.IsNullOrWhiteSpace(card.DisplayName) ? card.DisplayName.Trim() : npc;
		string playerName = Game1.player?.Name ?? "";
		string place = Game1.currentLocation?.Name ?? "Town";
		PlayerProfile? profile = _saveData.Current?.Get(PlayerProfile.Path, PlayerProfile.Doc);
		DialogueMaterial m = new DialogueMaterial
		{
			NpcName = npc,
			DisplayName = displayName,
			PlayerName = playerName,
			Hearts = 2,
			RawHearts = 2,
			Season = world.Season,
			Day = world.Day,
			Year = world.Year,
			Weather = GameState.Weather(Game1.currentLocation),
			Location = place,
			Personality = preview.Personality,
			CardRewritten = true,
			IsChildCoded = IsStudioPreviewChildCodedV081(npc, card, preview),
			PlayerProfile = PlayerProfileBlock.Build(npc, playerName, 2, profile, false, false),
			ReplyPlayerProfile = PlayerProfileBlock.Build(npc, playerName, 2, profile, false, false),
			LocationContext = LocationFacts.Build(place, Game1.timeOfDay, null),
			EventsSeen = world.EventsSeen,
			IsReplacedHeartEvent = id => _adult != null && _adult.Catalog.IsReplacedHeartEvent(id)
		};
		string opening = Tr.Get("card.trialOpening", "（你们在路上碰见了。）");
		Task.Run(async () =>
		{
			string? said = null;
			try
			{
				said = (await _dialogue.ReplyAsync(m, text, today, currentLine: opening, remember: false, requestName: "card_probe").ConfigureAwait(false))?.DisplayText;
			}
			catch (Exception ex)
			{
				_log.Warn($"工坊试聊未成：{ex.Message}");
			}
			MainThread.Run(() => done(said));
		});
	}

	private static bool IsStudioPreviewChildCodedV081(string npc, CharacterCard card, NpcPersona preview)
	{
		string appearance = card.Appearance ?? "";
		string combined = string.IsNullOrWhiteSpace(appearance)
			? preview.Personality
			: preview.Personality + "\n" + appearance;
		if (ChildSafety.IsChildCoded(npc, null, combined))
		{
			return true;
		}
		return !string.IsNullOrWhiteSpace(appearance) && StudioChildAppearanceRegex.IsMatch(appearance);
	}

	private static ShellMenu? GetOpenPersonaStudioMenuV081(int tab)
	{
		if (Game1.activeClickableMenu is not ShellMenu menu)
		{
			return null;
		}
		object? page = typeof(ShellMenu).GetProperty("Page", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(menu);
		if (page == null || !string.Equals(page.GetType().Name, "PersonaStudioPage", StringComparison.Ordinal))
		{
			return null;
		}
		MethodInfo? selectTab = page.GetType().GetMethod("SelectTab", BindingFlags.Instance | BindingFlags.Public);
		if (selectTab != null)
		{
			Type? tabType = selectTab.GetParameters().FirstOrDefault()?.ParameterType;
			if (tabType != null && tabType.IsEnum)
			{
				selectTab.Invoke(page, new[] { Enum.ToObject(tabType, Math.Clamp(tab, 0, 3)) });
			}
		}
		return menu;
	}

	private static ExportPackResult? TryTriggerOpenStudioSaveCpV081(ShellMenu? menu)
	{
		if (menu == null)
		{
			return null;
		}
		object? page = typeof(ShellMenu).GetProperty("Page", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(menu);
		if (page == null || !string.Equals(page.GetType().Name, "PersonaStudioPage", StringComparison.Ordinal))
		{
			return null;
		}
		MethodInfo? triggerSave = page.GetType().GetMethod("TriggerSaveCpPack", BindingFlags.Instance | BindingFlags.Public);
		return triggerSave?.Invoke(page, null) as ExportPackResult;
	}

	private static CustomNpcDraft CreateDefaultStudioDraftV081() => CustomNpcStudioRules.CreateStarterDraft();
}
