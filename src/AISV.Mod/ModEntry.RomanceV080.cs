using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.Game;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Outings;
using AISV.Game.Phone;
using AISV.Game.Social;
using AISV.UI.Outings;
using AISV.UI.Shell;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Mods;
using StardewValley.Monsters;

namespace AISV.Mod;

/// <summary>v0.8.0 正式约会、AI 反向求婚/修罗场、拍立得飞入/农舍回忆墙渲染与实机调试指令接线。</summary>
public sealed partial class ModEntry
{
	private static readonly FormalVenueId[] PreviewPolaroidVenues =
	{
		FormalVenueId.BeachSunset,
		FormalVenueId.WoodsPicnic,
		FormalVenueId.SaloonBilliards,
		FormalVenueId.RainyMuseum
	};

	private static readonly string[] DefaultRomanceNpcs =
	{
		"Abigail", "Leah", "Haley", "Penny", "Emily", "Maru", "Sebastian", "Elliott", "Harvey", "Sam", "Alex", "Shane"
	};

	private static readonly (int dx, int dy)[] WoodsSlimeOffsets =
	{
		(5, 0), (-5, 0), (4, -3), (-4, -3), (4, 3), (-4, 3),
		(0, -5), (0, 5), (3, -4), (-3, -4), (3, 4), (-3, 4)
	};

	private FormalDateService _formalDates = null!;
	private FormalDateRenderer _dateRenderer = null!;
	private PolaroidWallRenderer _polaroidRenderer = null!;

	private IReadOnlyList<PolaroidEntry> _cachedPinnedWall = Array.Empty<PolaroidEntry>();
	private Func<PolaroidEntry, Texture2D?>? _cachedGetTexture;
	private bool _pinnedWallDirty = true;
	private bool _romanceSessionWasActive;
	private bool _pendingNorthWallWarp;

	private Type? _polaroidGalleryPageType;
	private bool _polaroidGallerySearched;

	private void InitRomanceV080(IModHelper helper, ConversationLog _)
	{
		_dateRenderer = new FormalDateRenderer();
		_polaroidRenderer = new PolaroidWallRenderer();
		_formalDates = new FormalDateService(
			() => _config,
			_shell.Store,
			_ai,
			PromptLanguage,
			_shell.Relationships,
			_npcs,
			helper.DirectoryPath,
			_log)
		{
			Social = _social,
			Messenger = _messenger,
			RelationshipStates = new RelationshipStates(_shell.Store)
		};
		_cachedGetTexture = _formalDates.GetTexture;

		WireShellRomanceBridge();

		_formalDates.OnPolaroidCaptured += HandlePolaroidCapturedV080;
		_formalDates.OnSessionUpdated += HandleDateSessionUpdatedV080;
		_formalDates.OnProposalUpdated += HandleProposalUpdatedV080;
		_formalDates.OnShowHudToast += HandleRomanceToastV080;

		helper.Events.GameLoop.UpdateTicked += OnRomanceV080UpdateTicked;
		helper.Events.GameLoop.TimeChanged += OnRomanceV080TimeChanged;
		helper.Events.Player.Warped += OnRomanceV080Warped;
		helper.Events.Display.RenderedStep += OnRomanceV080RenderedStep;
		helper.Events.Display.RenderedHud += OnRomanceV080RenderedHud;
		helper.Events.Input.ButtonPressed += OnRomanceV080ButtonPressed;

		helper.ConsoleCommands.Add(
			"aisv_v080_date",
			"启动 v0.8.0 三幕式正式约会实机预览。\n用法：aisv_v080_date <saloon|beach|woods|museum|island> [npc]",
			(_, args) => DateV080Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v080_propose",
			"启动 v0.8.0 反向求婚 / 修罗场 / 二次确认实机预览。\n用法：aisv_v080_propose [shuraba|confirm] [npc]",
			(_, args) => ProposeV080Command(args));
		helper.ConsoleCommands.Add(
			"aisv_v080_polaroid",
			"预览 v0.8.0 拍立得即时显影飞入、农舍北墙相片与相册面板。\n用法：aisv_v080_polaroid [fly|wall|gallery]",
			(_, args) => PolaroidV080Command(args));

		_log.Debug("已挂载 v0.8.0 正式约会、反向求婚与拍立得回忆墙模块。");
	}

	private void WireShellRomanceBridge()
	{
		_shell.FormalDates = _formalDates;
		_shell.OpenFormalDateMenu = (_, _) => OpenOrRefreshFormalDateMenuV080();
		_shell.OpenPolaroidGallery = OpenPolaroidGalleryV080;

		PropertyInfo? createProp = typeof(ShellContext).GetProperty("CreatePolaroidGallery", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		if (createProp != null && createProp.CanWrite && createProp.GetValue(_shell) == null
			&& createProp.PropertyType.IsGenericType
			&& createProp.PropertyType.GetGenericArguments().Length == 2)
		{
			try
			{
				Type? pageType = ResolvePolaroidGalleryPageType();
				if (pageType != null)
				{
					ConstructorInfo? ctor = pageType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(ShellContext), typeof(FormalDateService) }, null);
					if (ctor != null)
					{
						var ctxParam = System.Linq.Expressions.Expression.Parameter(typeof(ShellContext), "ctx");
						var datesExpr = System.Linq.Expressions.Expression.Constant(_formalDates, typeof(FormalDateService));
						var body = System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.New(ctor, ctxParam, datesExpr), createProp.PropertyType.GetGenericArguments()[1]);
						Delegate factory = System.Linq.Expressions.Expression.Lambda(createProp.PropertyType, body, ctxParam).Compile();
						createProp.SetValue(_shell, factory);
					}
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"注册 CreatePolaroidGallery 委托跳过：{ex.Message}");
			}
		}
	}

	private object? CreatePolaroidGalleryPageBridge(ShellContext ctx)
	{
		Type? pageType = ResolvePolaroidGalleryPageType();
		return pageType == null
			? null
			: Activator.CreateInstance(pageType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object?[] { ctx, _formalDates }, null);
	}

	private void OnRomanceV080SaveLoaded()
	{
		_formalDates?.Cleanup();
		_dateRenderer?.Clear();
		_polaroidRenderer?.Clear();
		WoodsSlimePeace.Reset();
		_romanceSessionWasActive = false;
		_pendingNorthWallWarp = false;
		_pinnedWallDirty = true;
	}

	private void OnRomanceV080DayStarted()
	{
		_dateRenderer?.Clear();
		_polaroidRenderer?.CancelFly();
		WoodsSlimePeace.Reset();
		_romanceSessionWasActive = false;
		_formalDates?.OnDayStarted();
		_pinnedWallDirty = true;
	}

	private void OnRomanceV080DayEnding()
	{
		CloseFormalDateMenuIfOpen();
		_formalDates?.OnDayEnding();
		_dateRenderer?.Clear();
		_polaroidRenderer?.CancelFly();
		WoodsSlimePeace.Reset();
		_romanceSessionWasActive = false;
	}

	private void OnRomanceV080ReturnedToTitle()
	{
		CloseFormalDateMenuIfOpen();
		_formalDates?.OnReturnedToTitle();
		_dateRenderer?.Clear();
		_polaroidRenderer?.Clear();
		WoodsSlimePeace.Reset();
		_romanceSessionWasActive = false;
		_pendingNorthWallWarp = false;
		_cachedPinnedWall = Array.Empty<PolaroidEntry>();
		_pinnedWallDirty = true;
	}

	private void OnRomanceV080TimeChanged(object? sender, TimeChangedEventArgs e)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _formalDates == null)
		{
			return;
		}
		if (FormalDateRules.ShouldAutoWrap(e.NewTime))
		{
			_formalDates.OnUpdateTicked();
			if (_formalDates.ActiveDate == null && !_formalDates.IsProposalSession)
			{
				_dateRenderer.EndDate(immediate: false);
				CloseFormalDateMenuIfOpen();
			}
		}
	}

	private void OnRomanceV080Warped(object? sender, WarpedEventArgs e)
	{
		if (!e.IsLocalPlayer || _saveData.Current == null || _formalDates == null)
		{
			return;
		}
		_formalDates.OnWarped(e.NewLocation);
		if (_formalDates.ActiveDate == null && !_formalDates.IsProposalSession)
		{
			_formalDates.TryTriggerNaturalReverseProposalOnWarp(e.NewLocation);
		}
		if (_formalDates.ActiveDate != null)
		{
			FormalDateSession session = _formalDates.ActiveDate;
			_dateRenderer.BeginDate(session.Venue, session.NpcName, _formalDates.SceneCenterWorld);
			_dateRenderer.SetKneeling(false);
			_romanceSessionWasActive = true;
		}
		else if (_formalDates.IsProposalSession)
		{
			FormalVenueId venue = ResolveLocationVenue(_formalDates.PartnerNpc?.currentLocation?.NameOrUniqueName ?? e.NewLocation?.NameOrUniqueName);
			_dateRenderer.BeginDate(venue, _formalDates.PartnerNpc?.Name, _formalDates.SceneCenterWorld);
			_dateRenderer.SetKneeling(true, _formalDates.PartnerNpc?.Name);
			_dateRenderer.TriggerShurabaTint(_formalDates.ActiveBranch);
			_romanceSessionWasActive = true;
		}
		else
		{
			_dateRenderer.Clear();
			WoodsSlimePeace.Reset();
			_romanceSessionWasActive = false;
		}
		if (e.NewLocation is FarmHouse fhTarget)
		{
			_pinnedWallDirty = true;
			_polaroidRenderer?.InvalidateWallCache();
			if (_pendingNorthWallWarp)
			{
				_pendingNorthWallWarp = false;
				Point northTile = ResolveNorthWallViewerTile(fhTarget);
				Game1.player.setTileLocation(new Vector2(northTile.X, northTile.Y));
				Game1.player.FacingDirection = 0;
			}
		}
	}

	private void OnRomanceV080UpdateTicked(object? sender, UpdateTickedEventArgs e)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || _formalDates == null)
		{
			if (WoodsSlimePeace.IsPeaceActive)
			{
				WoodsSlimePeace.Reset();
			}
			return;
		}

		_formalDates.OnUpdateTicked();

		bool activeDate = _formalDates.ActiveDate != null;
		bool activeProposal = _formalDates.IsProposalSession;
		if (activeDate || activeProposal)
		{
			_romanceSessionWasActive = true;
			if (!activeProposal && _dateRenderer.IsKneeling)
			{
				_dateRenderer.SetKneeling(false);
			}
		}
		else if (_romanceSessionWasActive)
		{
			_romanceSessionWasActive = false;
			_dateRenderer.EndDate(immediate: false);
			_pinnedWallDirty = true;
		}

		float dt = (float)(Game1.currentGameTime?.ElapsedGameTime.TotalSeconds ?? (1.0 / 60.0));
		_dateRenderer.Update(dt);
		_polaroidRenderer.Update(dt);

		if (Game1.currentLocation is FarmHouse && e.Ticks % 60 == 0)
		{
			_pinnedWallDirty = true;
		}
	}

	private void OnRomanceV080RenderedStep(object? sender, RenderedStepEventArgs e)
	{
		if (e.Step != RenderSteps.World_Sorted
			|| !Context.IsWorldReady
			|| _saveData.Current == null
			|| Game1.eventUp)
		{
			return;
		}

		double timeSeconds = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		if (_dateRenderer != null && (_dateRenderer.IsActive || _dateRenderer.LetterboxProgress > 0f))
		{
			_dateRenderer.DrawWorld(e.SpriteBatch);
			if (_formalDates?.IsProposalSession == true && !_dateRenderer.IsKneeling && _formalDates.PartnerNpc != null)
			{
				_dateRenderer.DrawProceduralKneelOverlay(e.SpriteBatch, _formalDates.PartnerNpc, timeSeconds);
			}
		}

		if (Game1.currentLocation is FarmHouse fh && _config.PolaroidWallOn && _formalDates != null && _polaroidRenderer != null)
		{
			IReadOnlyList<PolaroidEntry> pinned = GetPinnedWallEntries();
			if (pinned.Count > 0)
			{
				_cachedGetTexture ??= _formalDates.GetTexture;
				_polaroidRenderer.DrawFarmHouseWall(e.SpriteBatch, fh, pinned, _cachedGetTexture, timeSeconds);
			}
		}
	}

	private void OnRomanceV080RenderedHud(object? sender, RenderedHudEventArgs e)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.eventUp)
		{
			return;
		}
		_dateRenderer?.DrawHud(e.SpriteBatch);
		_polaroidRenderer?.DrawHud(e.SpriteBatch);
	}

	private void OnRomanceV080ButtonPressed(object? sender, ButtonPressedEventArgs e)
	{
		if (!Context.IsWorldReady
			|| !Context.IsPlayerFree
			|| Game1.player == null
			|| _saveData.Current == null
			|| _formalDates == null
			|| Game1.activeClickableMenu != null
			|| Game1.eventUp
			|| Game1.dialogueUp
			|| Game1.IsChatting
			|| Helper.Input.IsSuppressed(e.Button))
		{
			return;
		}

		// 当天收到反向求婚预告短信后，傍晚或于约定场馆点击该村民对话即自然触发反向求婚/修罗场演出
		if (e.Button.IsActionButton()
			&& _config.ModOn
			&& _config.FormalDatesOn
			&& _config.ReverseProposalOn
			&& _formalDates.ActiveDate == null
			&& !_formalDates.IsProposalSession
			&& Game1.currentLocation is GameLocation here)
		{
			NPC? clickedNpc = FindRomanceNpcAtActionInput(here, e);
			if (clickedNpc != null && _formalDates.TryTriggerNaturalReverseProposalOnTalk(clickedNpc))
			{
				Helper.Input.Suppress(e.Button);
				return;
			}
		}

		if (!_config.PolaroidWallOn
			|| _polaroidRenderer == null
			|| Game1.currentLocation is not FarmHouse fh)
		{
			return;
		}
		if (e.Button != SButton.MouseLeft && !e.Button.IsActionButton())
		{
			return;
		}

		IReadOnlyList<PolaroidEntry> pinned = GetPinnedWallEntries();
		if (pinned.Count == 0)
		{
			return;
		}

		bool hit = false;
		PolaroidEntry? hitEntry = null;
		if (Game1.lastCursorMotionWasMouse)
		{
			hit = _polaroidRenderer.TryHitWallGallery(fh, e.Cursor.AbsolutePixels, pinned, out hitEntry);
		}
		else if (e.Button.IsActionButton())
		{
			Vector2 grabTile = Game1.player.GetGrabTile();
			Vector2 grabWorld = new((grabTile.X + 0.5f) * 64f, (grabTile.Y + 0.5f) * 64f);
			hit = _polaroidRenderer.TryHitWallGallery(fh, grabWorld, pinned, out hitEntry);
			if (!hit && Game1.player.FacingDirection == 0)
			{
				Vector2 upperWallWorld = new((grabTile.X + 0.5f) * 64f, (grabTile.Y - 0.5f) * 64f);
				hit = _polaroidRenderer.TryHitWallGallery(fh, upperWallWorld, pinned, out hitEntry);
			}
		}

		if (hit && hitEntry != null)
		{
			Helper.Input.Suppress(e.Button);
			Game1.playSound("smallSelect");
			OpenPolaroidGalleryV080();
		}
	}

	private static NPC? FindRomanceNpcAtActionInput(GameLocation loc, ButtonPressedEventArgs e)
	{
		if (loc?.characters == null || Game1.player == null)
		{
			return null;
		}
		Point grabTile = new((int)e.Cursor.GrabTile.X, (int)e.Cursor.GrabTile.Y);
		Point cursorTile = new((int)e.Cursor.Tile.X, (int)e.Cursor.Tile.Y);
		bool mouseClose = Game1.lastCursorMotionWasMouse && Vector2.Distance(Game1.player.Tile, e.Cursor.Tile) <= 3.0f;
		Point absPx = new((int)e.Cursor.AbsolutePixels.X, (int)e.Cursor.AbsolutePixels.Y);

		for (int i = 0; i < loc.characters.Count; i++)
		{
			NPC? npc = loc.characters[i];
			if (npc == null || !npc.IsVillager || !npc.CanSocialize || NpcBusy.IsStandIn(npc))
			{
				continue;
			}
			Point tile = npc.TilePoint;
			if (tile == grabTile)
			{
				return npc;
			}
			if (mouseClose && (tile == cursorTile || npc.GetBoundingBox().Contains(absPx)))
			{
				return npc;
			}
		}
		return null;
	}

	private void HandlePolaroidCapturedV080(PolaroidEntry entry, Texture2D? tex)
	{
		_pinnedWallDirty = true;
		if (entry == null || _polaroidRenderer == null)
		{
			return;
		}
		_polaroidRenderer.TriggerFly(entry, tex, FormalDateRules.VenueTitle(entry.Venue), ComputePhoneHudTarget());
	}

	private void HandleDateSessionUpdatedV080(FormalDateSession session)
	{
		if (session == null)
		{
			return;
		}
		if (session.Act == DateAct.Completed)
		{
			_dateRenderer.EndDate(immediate: false);
			return;
		}

		if (!_dateRenderer.IsActive
			|| _dateRenderer.Venue != session.Venue
			|| !string.Equals(_dateRenderer.PartnerNpcName, session.NpcName, StringComparison.OrdinalIgnoreCase))
		{
			_dateRenderer.BeginDate(session.Venue, session.NpcName, _formalDates.SceneCenterWorld);
		}
		else
		{
			_dateRenderer.SetAnchor(_formalDates.SceneCenterWorld);
		}
		_dateRenderer.SetKneeling(false);
		OpenOrRefreshFormalDateMenuV080();
	}

	private void HandleProposalUpdatedV080(ReverseProposalAiScript script, ProposalBranch branch, NPC? witness)
	{
		FormalVenueId venue = ResolveLocationVenue(_formalDates.PartnerNpc?.currentLocation?.NameOrUniqueName);
		if (!_dateRenderer.IsActive)
		{
			_dateRenderer.BeginDate(venue, _formalDates.PartnerNpc?.Name, _formalDates.SceneCenterWorld);
		}
		else
		{
			_dateRenderer.SetAnchor(_formalDates.SceneCenterWorld);
		}
		_dateRenderer.SetKneeling(true, _formalDates.PartnerNpc?.Name);
		_dateRenderer.TriggerShurabaTint(branch);
		OpenOrRefreshFormalDateMenuV080();
	}

	private void HandleRomanceToastV080(string message)
	{
		if (string.IsNullOrWhiteSpace(message))
		{
			return;
		}
		Notices.QueueStrong(message, Tr.Get("shell.outings.title", "出游"), "outings");
		if (!_config.ImmersionMode && Game1.hudMessages != null)
		{
			Game1.addHUDMessage(new HUDMessage(message, HUDMessage.newQuest_type));
		}
	}

	private IReadOnlyList<PolaroidEntry> GetPinnedWallEntries()
	{
		if (_pinnedWallDirty && _formalDates != null)
		{
			_cachedPinnedWall = PolaroidBook.GetPinned(_formalDates.GetArchive());
			_pinnedWallDirty = false;
		}
		return _cachedPinnedWall;
	}

	private static Vector2 ComputePhoneHudTarget()
	{
		int uiW = Math.Max(320, Game1.uiViewport.Width);
		int uiH = Math.Max(240, Game1.uiViewport.Height);

		Farmer? player = Game1.player;
		if (player != null)
		{
			int phoneSlot = -1;
			for (int i = 0; i < Math.Min(12, player.Items.Count); i++)
			{
				if (PhoneItem.IsPhone(player.Items[i]))
				{
					phoneSlot = i;
					break;
				}
			}
			if (phoneSlot >= 0 && Game1.onScreenMenus != null)
			{
				for (int m = 0; m < Game1.onScreenMenus.Count; m++)
				{
					if (Game1.onScreenMenus[m] is Toolbar tb)
					{
						if (phoneSlot < tb.buttons.Count && tb.buttons[phoneSlot] != null)
						{
							Rectangle b = tb.buttons[phoneSlot].bounds;
							if (b.Width > 0 && b.Height > 0)
							{
								return new Vector2(Math.Clamp(b.Center.X, 32f, uiW - 32f), Math.Clamp(b.Center.Y, 32f, uiH - 32f));
							}
						}
						float sx = tb.xPositionOnScreen + 16f + phoneSlot * 64f + 32f;
						float sy = tb.yPositionOnScreen + tb.height * 0.5f;
						return new Vector2(Math.Clamp(sx, 32f, uiW - 32f), Math.Clamp(sy, 32f, uiH - 32f));
					}
				}
			}
		}

		return new Vector2(Math.Clamp(84f, 40f, uiW - 40f), Math.Clamp(uiH - 76f, 40f, uiH - 36f));
	}

	private void OpenOrRefreshFormalDateMenuV080(bool forceReopen = false)
	{
		if (!forceReopen && Game1.activeClickableMenu is FormalDateMenu)
		{
			return;
		}
		if (_formalDates == null || (_formalDates.ActiveDate == null && !_formalDates.IsProposalSession))
		{
			return;
		}
		if (Game1.activeClickableMenu is ShellMenu shell)
		{
			shell.exitThisMenu(playSound: false);
		}
		Game1.activeClickableMenu = new FormalDateMenu(_formalDates);
	}

	private static void CloseFormalDateMenuIfOpen()
	{
		if (Game1.activeClickableMenu is FormalDateMenu menu)
		{
			menu.exitThisMenu(playSound: false);
		}
	}

	private void OpenPolaroidGalleryV080()
	{
		if (!Context.IsWorldReady || _saveData.Current == null)
		{
			return;
		}

		ShellMenu menu = Game1.activeClickableMenu as ShellMenu ?? new ShellMenu(_shell, ShellMenu.Tab.Social, ShellMenu.SocialTab.Outings);
		if (!ReferenceEquals(Game1.activeClickableMenu, menu))
		{
			Game1.activeClickableMenu = menu;
		}

		object? page = CreatePolaroidGalleryPageBridge(_shell);
		if (page != null)
		{
			MethodInfo? pushMethod = typeof(ShellMenu).GetInterface("IShellHost")?.GetMethod("Push", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (pushMethod != null)
			{
				pushMethod.Invoke(menu, new[] { page });
				return;
			}
		}

		menu.Open(ShellMenu.Tab.Social, ShellMenu.SocialTab.Outings);
	}

	private Type? ResolvePolaroidGalleryPageType()
	{
		if (!_polaroidGallerySearched)
		{
			_polaroidGallerySearched = true;
			_polaroidGalleryPageType = typeof(ShellMenu).Assembly.GetTypes().FirstOrDefault(t => string.Equals(t.Name, "PolaroidGalleryPage", StringComparison.Ordinal));
		}
		return _polaroidGalleryPageType;
	}

	// ================= 实机验收控制台指令 =================

	private void DateV080Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}
		if (args.Length == 0 || !TryParseVenueArg(args[0], out FormalVenueId venue))
		{
			_log.Info("用法：aisv_v080_date <saloon|beach|woods|museum|island> [npc]");
			return;
		}

		NPC? partner = ResolveRomancePartner(args.Length > 1 ? args[1] : null);
		if (partner == null)
		{
			_log.Warn("[v080_date] 未找到可用的成年可恋爱村民。");
			return;
		}

		_formalDates.Cleanup();
		_dateRenderer.Clear();
		_config.FormalDatesOn = true;
		EnsurePreviewAiReady();

		if (!FormalDateRules.CanStartAtTime(Game1.timeOfDay))
		{
			Game1.timeOfDay = venue == FormalVenueId.BeachSunset ? 1930 : 1800;
		}
		else if (venue == FormalVenueId.BeachSunset && Game1.timeOfDay < 1900)
		{
			Game1.timeOfDay = 1930;
		}

		if (venue == FormalVenueId.RainyMuseum)
		{
			Game1.isRaining = true;
			Game1.updateWeatherIcon();
		}
		else if (venue == FormalVenueId.IslandGetaway && Game1.MasterPlayer != null && !Game1.MasterPlayer.hasOrWillReceiveMail("willyBoatFixed"))
		{
			Game1.MasterPlayer.mailReceived.Add("willyBoatFixed");
		}

		PolaroidBook.GetOrCreateProgress(_formalDates.GetArchive(), partner.Name).LastFormalDateDay = 0;

		if (!_formalDates.StartFormalDate(partner, venue, out string reason))
		{
			_log.Warn($"[v080_date] 启动正式约会失败：{reason}");
			return;
		}

		if (venue == FormalVenueId.WoodsPicnic)
		{
			EnsureWoodsPreviewSlime(_formalDates.SceneCenterWorld);
			if (Game1.currentLocation is Woods)
			{
				WoodsSlimePeace.UpdateTicked(_formalDates.SceneCenterWorld);
			}
		}
		OpenOrRefreshFormalDateMenuV080();

		_log.Info($"[v080_date] 已启动正式约会：{partner.displayName}({partner.Name}) @ {FormalDateRules.VenueLocationId(venue)} ({venue})，时间={Game1.timeOfDay}，SlimePeace={WoodsSlimePeace.IsPeaceActive}，Menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}。");
	}

	private void ProposeV080Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		bool shuraba = false;
		bool confirm = false;
		string? npcQuery = null;
		foreach (string raw in args)
		{
			string token = raw.Trim();
			if (string.IsNullOrEmpty(token)) continue;
			if (token.Equals("shuraba", StringComparison.OrdinalIgnoreCase)) shuraba = true;
			else if (token.Equals("confirm", StringComparison.OrdinalIgnoreCase)) confirm = true;
			else npcQuery ??= token;
		}

		Farmer player = Game1.player;
		if (!string.IsNullOrWhiteSpace(player.spouse) || player.isEngaged() || player.hasCurrentOrPendingRoommate())
		{
			_log.Warn($"[v080_propose] 当前农夫已有伴侣或婚约（spouse={player.spouse}），无法预览反向求婚。");
			return;
		}

		NPC? partner = ResolveRomancePartner(npcQuery);
		if (partner == null)
		{
			_log.Warn("[v080_propose] 未找到可用的成年可恋爱村民。");
			return;
		}

		_formalDates.Cleanup();
		_dateRenderer.Clear();
		_config.FormalDatesOn = true;
		_config.ReverseProposalOn = true;
		EnsurePreviewAiReady();
		if (shuraba)
		{
			_config.ShurabaWalkInOn = true;
		}

		EnsureDatingHearts(player, partner.Name, 10);
		DateProgressRecord prog = PolaroidBook.GetOrCreateProgress(_formalDates.GetArchive(), partner.Name);
		prog.ADateCount = Math.Max(prog.ADateCount, ReverseProposalRules.RequiredADateCount);
		prog.ReverseProposalDone = false;

		NPC? witness = null;
		if (shuraba)
		{
			witness = ResolveRomancePartner(null, excludeName: partner.Name);
			if (witness != null)
			{
				EnsureDatingHearts(player, witness.Name, 8);
			}
		}

		if (!_formalDates.StartReverseProposal(partner, forceShuraba: shuraba, thirdPartyNpc: witness?.Name))
		{
			_log.Warn($"[v080_propose] 反向求婚启动失败：{partner.Name}。");
			return;
		}

		if (confirm)
		{
			_formalDates.SubmitProposalReply("嗯，让我再好好想一想……", confirmedOverride: false);
		}
		OpenOrRefreshFormalDateMenuV080(forceReopen: confirm);

		_log.Info($"[v080_propose] 已启动反向求婚：partner={partner.Name}，branch={_formalDates.ActiveBranch}，witness={_formalDates.ThirdPartyWitness?.Name ?? "无"}，kneeling={_dateRenderer.IsKneeling}，needsConfirm={_formalDates.IsPendingSecondaryConfirm}，Menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}。");
	}

	private void PolaroidV080Command(string[] args)
	{
		if (!Context.IsWorldReady || _saveData.Current == null || Game1.player == null)
		{
			_log.Info("先进存档。");
			return;
		}

		string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "fly";
		if (mode is not ("fly" or "wall" or "gallery"))
		{
			_log.Info("用法：aisv_v080_polaroid [fly|wall|gallery]");
			return;
		}

		PolaroidArchiveData archive = _formalDates.GetArchive();
		GameDate today = GameState.Today;

		for (int i = 0; i < PreviewPolaroidVenues.Length && archive.Entries.Count < PolaroidBook.MaxPinned; i++)
		{
			FormalVenueId venue = PreviewPolaroidVenues[i];
			if (archive.Entries.Any(e => e.Venue == venue))
			{
				continue;
			}
			string npcName = DefaultRomanceNpcs[i % DefaultRomanceNpcs.Length];
			NPC? npc = GameState.FindNpc(npcName);
			string display = _npcs.Names.Display(npcName);
			string entryId = PolaroidBook.NewId(npcName, today.TotalDays - i);
			_formalDates.Capture.CaptureScene(Game1.currentLocation, Game1.player.Position + new Vector2(32f, 32f), venue, npc, entryId, out string fileName);
			PolaroidBook.AddEntry(archive, npcName, display, venue, today.Day, today.Season, today.Year, today.TotalDays, FormalDateRules.DefaultVenueCaption(venue), fileName, "happy", isProposal: i == 0);
		}

		int pinnedCount = PolaroidBook.GetPinned(archive).Count;
		foreach (PolaroidEntry e in PolaroidBook.GetRecent(archive))
		{
			if (pinnedCount >= PolaroidBook.MaxPinned)
			{
				break;
			}
			if (e.PinnedSlot < 0 && PolaroidBook.TogglePin(archive, e.Id))
			{
				pinnedCount++;
			}
		}

		// 若仍不足 2 张上墙（例如旧存档仅存非预览场地且均异常），补齐抓拍并钉选确保北墙可见
		for (int extra = 0; extra < PreviewPolaroidVenues.Length && pinnedCount < 2; extra++)
		{
			FormalVenueId venue = PreviewPolaroidVenues[extra];
			string npcName = DefaultRomanceNpcs[extra % DefaultRomanceNpcs.Length];
			NPC? npc = GameState.FindNpc(npcName);
			string display = _npcs.Names.Display(npcName);
			string entryId = PolaroidBook.NewId(npcName, today.TotalDays - extra);
			_formalDates.Capture.CaptureScene(Game1.currentLocation, Game1.player.Position + new Vector2(32f, 32f), venue, npc, entryId, out string fileName);
			PolaroidEntry added = PolaroidBook.AddEntry(archive, npcName, display, venue, today.Day, today.Season, today.Year, today.TotalDays, FormalDateRules.DefaultVenueCaption(venue), fileName, "happy", isProposal: extra == 0);
			if (PolaroidBook.TogglePin(archive, added.Id))
			{
				pinnedCount++;
			}
		}

		_saveData.Current.MarkDirty(PolaroidBook.Path);
		_pinnedWallDirty = true;

		if (mode == "fly")
		{
			if (Game1.activeClickableMenu is FormalDateMenu or ShellMenu)
			{
				Game1.activeClickableMenu.exitThisMenu(playSound: false);
			}
			PolaroidEntry? latest = PolaroidBook.GetRecent(archive).FirstOrDefault();
			if (latest != null)
			{
				Texture2D? tex = _formalDates.GetTexture(latest);
				_polaroidRenderer.TriggerFly(latest, tex, FormalDateRules.VenueTitle(latest.Venue), ComputePhoneHudTarget());
				_log.Info($"[v080_polaroid] 已触发拍立得即时显影飞入：{latest.NpcDisplay} @ {latest.Venue}（{latest.Caption}）。");
			}
			return;
		}

		if (mode == "wall")
		{
			if (Game1.activeClickableMenu is FormalDateMenu or ShellMenu)
			{
				Game1.activeClickableMenu.exitThisMenu(playSound: false);
			}
			_polaroidRenderer.CancelFly();
			_config.PolaroidWallOn = true;
			WarpToFarmHouseNorthWall();
			_log.Info($"[v080_polaroid] 已传送至农舍北墙并刷新相片墙（已上墙 {GetPinnedWallEntries().Count} 张）。");
			return;
		}

		OpenPolaroidGalleryV080();
		_log.Info($"[v080_polaroid] 已打开拍立得相片墙画廊（共 {archive.Entries.Count} 张，已上墙 {GetPinnedWallEntries().Count} 张）。");
	}

	private void EnsurePreviewAiReady()
	{
		_config.ModOn = true;
		_config.AiOn = true;
		_config.AiConnectionMode = "own";
		if (string.IsNullOrWhiteSpace(_config.CustomLlmBaseUrl))
		{
			_config.CustomLlmBaseUrl = "http://127.0.0.1:18080/v1";
		}
		if (string.IsNullOrWhiteSpace(_config.CustomLlmModel))
		{
			_config.CustomLlmModel = "fake";
		}
	}

	private static void EnsureWoodsPreviewSlime(Vector2 sceneCenterWorld)
	{
		if (Game1.getLocationFromName("Woods") is not Woods woods)
		{
			return;
		}

		const float viewportCheckRadiusSq = (7.5f * 64f) * (7.5f * 64f);
		for (int i = 0; i < woods.characters.Count; i++)
		{
			if (woods.characters[i] is GreenSlime existing && existing.Health > 0)
			{
				Vector2 c = new(existing.Position.X + 32f, existing.Position.Y + 32f);
				if (Vector2.DistanceSquared(c, sceneCenterWorld) <= viewportCheckRadiusSq)
				{
					return;
				}
			}
		}

		int cx = (int)MathF.Floor(sceneCenterWorld.X / 64f);
		int cy = (int)MathF.Floor(sceneCenterWorld.Y / 64f);
		foreach ((int dx, int dy) in WoodsSlimeOffsets)
		{
			int tx = cx + dx;
			int ty = cy + dy;
			Vector2 tile = new(tx, ty);
			if (tx >= 1 && ty >= 1
				&& woods.isTileOnMap(tile)
				&& woods.isTilePassable(tile)
				&& !woods.isWaterTile(tx, ty)
				&& !woods.objects.ContainsKey(tile))
			{
				Vector2 dir = new(dx, dy);
				dir.Normalize();
				Vector2 targetCenter = sceneCenterWorld + dir * (4.8f * 64f);
				Vector2 spawnPos = new(targetCenter.X - 32f, targetCenter.Y - 32f);
				GreenSlime slime = new(spawnPos, 0);
				slime.focusedOnFarmers = false;
				slime.IsWalkingTowardPlayer = false;
				slime.moveTowardPlayerThreshold.Value = 0;
				woods.characters.Add(slime);
				return;
			}
		}
	}

	private void WarpToFarmHouseNorthWall()
	{
		FarmHouse? fh = Utility.getHomeOfFarmer(Game1.player) ?? Game1.getLocationFromName("FarmHouse") as FarmHouse;
		if (fh == null)
		{
			return;
		}
		Point tile = ResolveNorthWallViewerTile(fh);
		if (Game1.currentLocation != fh)
		{
			_pendingNorthWallWarp = true;
			Game1.warpFarmer(fh.NameOrUniqueName, tile.X, tile.Y, 0);
		}
		else
		{
			_pendingNorthWallWarp = false;
			Game1.player.setTileLocation(new Vector2(tile.X, tile.Y));
			Game1.player.FacingDirection = 0;
		}
	}

	private Point ResolveNorthWallViewerTile(FarmHouse fh)
	{
		int maxX = Math.Max(1, (fh.Map?.GetLayer("Back")?.LayerWidth ?? 24) - 2);
		int maxY = Math.Max(1, (fh.Map?.GetLayer("Back")?.LayerHeight ?? 24) - 2);
		var backLayer = fh.Map?.GetLayer("Back");

		if (_polaroidRenderer != null)
		{
			int minSlotX = int.MaxValue;
			int maxSlotX = int.MinValue;
			int maxSlotBottom = 0;
			int validSlots = 0;
			for (int i = 0; i < PolaroidWallRenderer.MaxWallSlots; i++)
			{
				Rectangle slot = _polaroidRenderer.GetWallSlotRect(fh, i);
				if (slot.IsEmpty)
				{
					continue;
				}
				minSlotX = Math.Min(minSlotX, slot.X);
				maxSlotX = Math.Max(maxSlotX, slot.Right);
				maxSlotBottom = Math.Max(maxSlotBottom, slot.Bottom);
				validSlots++;
			}
			if (validSlots > 0)
			{
				int tx = Math.Clamp((minSlotX + maxSlotX) / 2 / 64, 1, maxX);
				int ty = Math.Clamp(maxSlotBottom / 64 + 2, 1, maxY);
				if (backLayer == null || backLayer.Tiles[tx, ty] != null)
				{
					return new Point(tx, ty);
				}
			}
		}

#pragma warning disable CS0618
		List<Rectangle> walls = fh.getWalls();
#pragma warning restore CS0618
		if (walls != null)
		{
			for (int i = 0; i < walls.Count; i++)
			{
				Rectangle w = walls[i];
				if (w.Width <= 0 || w.Height <= 0)
				{
					continue;
				}
				int tx = Math.Clamp(w.Center.X, 1, maxX);
				int ty = Math.Clamp(w.Bottom + 1, 1, maxY);
				if ((backLayer == null || backLayer.Tiles[tx, ty] != null) && fh.isTilePassable(new Vector2(tx, ty)))
				{
					return new Point(tx, ty);
				}
			}
		}

		return fh.getEntryLocation();
	}

	private NPC? ResolveRomancePartner(string? query, string? excludeName = null)
	{
		if (!string.IsNullOrWhiteSpace(query))
		{
			NPC? found = FindNpcInLocationOrWorld(query.Trim());
			if (found != null && IsRomancePreviewEligible(found, excludeName))
			{
				return found;
			}
		}
		foreach (string name in DefaultRomanceNpcs)
		{
			NPC? npc = GameState.FindNpc(name);
			if (npc != null && IsRomancePreviewEligible(npc, excludeName))
			{
				return npc;
			}
		}
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (npc != null && IsRomancePreviewEligible(npc, excludeName))
			{
				return npc;
			}
		}
		return null;
	}

	private bool IsRomancePreviewEligible(NPC npc, string? excludeName)
	{
		if (!string.IsNullOrWhiteSpace(excludeName) && string.Equals(npc.Name, excludeName, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		if (NpcBusy.IsStandIn(npc) || !npc.IsVillager || !npc.CanSocialize || !_npcs.IsEnabled(npc.Name))
		{
			return false;
		}
		string personality = _npcs.Persona(npc.Name, npc).Personality;
		return !ChildSafety.IsChildCoded(npc.Name, npc.Age, personality)
			&& ChildSafety.AgeAllowsRomance(npc.Name, npc.Age, npc.datable.Value)
			&& !string.Equals(npc.Name, "Krobus", StringComparison.OrdinalIgnoreCase)
			&& !GameState.IsDivorced(npc.Name);
	}

	private static void EnsureDatingHearts(Farmer player, string npcName, int hearts)
	{
		if (!player.friendshipData.TryGetValue(npcName, out Friendship? f) || f == null)
		{
			f = new Friendship(0);
			player.friendshipData[npcName] = f;
		}
		f.Points = Math.Max(f.Points, hearts * 250);
		if (f.Status != FriendshipStatus.Married && f.Status != FriendshipStatus.Engaged)
		{
			f.Status = FriendshipStatus.Dating;
		}
	}

	private static bool TryParseVenueArg(string? raw, out FormalVenueId venue)
	{
		switch ((raw ?? "").Trim().ToLowerInvariant())
		{
			case "saloon":
			case "saloonbilliards":
				venue = FormalVenueId.SaloonBilliards;
				return true;
			case "beach":
			case "beachsunset":
				venue = FormalVenueId.BeachSunset;
				return true;
			case "woods":
			case "woodspicnic":
				venue = FormalVenueId.WoodsPicnic;
				return true;
			case "museum":
			case "rainymuseum":
			case "archaeologyhouse":
				venue = FormalVenueId.RainyMuseum;
				return true;
			case "island":
			case "islandgetaway":
			case "islandsouth":
				venue = FormalVenueId.IslandGetaway;
				return true;
			default:
				venue = FormalVenueId.BeachSunset;
				return false;
		}
	}

	private static FormalVenueId ResolveLocationVenue(string? locationId) => locationId switch
	{
		"Saloon" => FormalVenueId.SaloonBilliards,
		"Woods" => FormalVenueId.WoodsPicnic,
		"ArchaeologyHouse" => FormalVenueId.RainyMuseum,
		"IslandSouth" => FormalVenueId.IslandGetaway,
		_ => FormalVenueId.BeachSunset
	};
}
