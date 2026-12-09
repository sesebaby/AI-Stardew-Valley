using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using AISV.Core.Fashion;
using AISV.Core.Life;
using AISV.Core.Looks;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Fashion;
using AISV.Game.Looks;
using AISV.Game.Persona;
using AISV.Game.Social;
using AISV.Game.World;
using AISV.UI.Apps;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Mods;

namespace AISV.Mod;

/// <summary>v1.1.0「小镇风尚与影像生态」总接线、联机同步挂载与实机验收命令。</summary>
public sealed partial class ModEntry
{
	private FashionNetService _fashionNet = null!;

	private ResortAttireService _resortAttire = null!;

	private DesertMakeoverService _desertMakeover = null!;

	private NpcWardrobeService _npcWardrobe = null!;

	private FashionCuriositiesService _curiosities = null!;

	private TownPhotoService _townPhotos = null!;

	private MasqueradeService _masquerade = null!;

	private void InitFashionV110(IModHelper helper, MaterialFactory materials)
	{
		_fashionNet = new FashionNetService(_net, () => _config, _log);
		_resortAttire = new ResortAttireService(() => _config, () => _saveData.Current, _log)
		{
			OnShowHudToast = msg =>
			{
				if (!string.IsNullOrWhiteSpace(msg))
				{
					Notices.QueueSilent(msg, Tr.Get("fashion.resort.noticeTitle", "海岛度假装"));
				}
			}
		};
		_desertMakeover = new DesertMakeoverService(
			() => _config,
			() => _saveData.Current,
			_social,
			_residents,
			_fashionNet,
			_npcs,
			_log)
		{
			Ai = _ai,
			Language = PromptLanguage
		};
		_looks.BakeFullOutfitSheet = (gd, spec, cleanBase) =>
			_vanillaArtBuilder != null && _vanillaArtBuilder.TryBakeNpcFullOutfitSheet(gd, spec, cleanBase, out Microsoft.Xna.Framework.Color[] px)
				? px
				: null;
		_npcWardrobe = new NpcWardrobeService(
			() => _config,
			() => _saveData.Current,
			_social,
			_residents,
			_fashionNet,
			_npcs,
			_log)
		{
			ApplyVisualHats = hats => _looks.SetDailyHats(hats),
			ApplyVisualOutfits = outfits => _looks.SetDailyOutfits(outfits),
			IsVisualHatSupported = NpcLooks.SupportsHatOverlay
		};
		_curiosities = new FashionCuriositiesService(
			() => _config,
			_social,
			_awareness,
			_residents,
			_fashionNet,
			_npcs,
			_log);
		_townPhotos = new TownPhotoService(
			() => _config,
			() => _saveData.Current,
			_formalDates.Capture,
			_social,
			_residents,
			_npcWardrobe,
			_fashionNet,
			_npcs,
			_log,
			_net)
		{
			Ai = _ai,
			Language = PromptLanguage
		};
		_masquerade = new MasqueradeService(
			() => _config,
			() => _saveData.Current,
			_npcs,
			_social,
			_residents,
			_npcWardrobe,
			_townPhotos,
			_fashionNet,
			() => _auction != null && (_auction.IsAuctionLive || _auction.IsScheduledTonight),
			_log)
		{
			Ai = _ai,
			Language = PromptLanguage,
			Net = _net,
			IsAuctionLiveProvider = () => _auction?.IsAuctionLive == true,
			ApplyVisualOutfits = outfits => _looks.SetMasqueradeOutfits(outfits),
			ClearVisualOutfits = () => _looks.ClearMasqueradeOutfits()
		};
		_npcWardrobe.IsMasqueradeEveProvider = () => _masquerade != null && _masquerade.IsMasqueradeEveToday();

		// M4：酒馆抵用券与「看衣猜人」联机 RPC 接线
		BarTabPatch.VoucherRoom = _ledger.SaloonVoucherRoom;
		BarTabPatch.SpendVoucher = _ledger.ConsumeSaloonVoucherSync;
		_ledger.DispatchVoucherSpendRpc = (req, cb) => _fashionNet.RequestVoucherSpend(req, cb);
		_ledger.OnSaloonVouchersChanged += vouchers =>
		{
			if (_fashionNet.IsHostAuthority)
			{
				_fashionNet.UpdateHostSnapshot(s =>
				{
					s.SaloonVouchersByFarmer = new Dictionary<long, int>(vouchers);
					s.SaloonVoucherEpoch = _ledger.HostVoucherEpoch;
				}, broadcast: true);
			}
		};
		_fashionNet.OnHostQuizClaim = (farmerId, req) =>
		{
			bool ok = _ledger.PayDownSaloonTab(
				farmerId,
				req.RewardAmount,
				req.SettlementId,
				req.TotalDay,
				out int paid,
				out int added,
				out int cur,
				out bool dup,
				out string msg);
			return new QuizClaimReply(ok, dup, paid, added, cur, msg);
		};
		_fashionNet.OnHostVoucherSpend = (farmerId, req) =>
		{
			bool ok = _ledger.SpendSaloonVoucherHost(
				farmerId,
				req.RequestedAmount,
				req.SettlementId,
				out int approved,
				out int left,
				out bool dup,
				out string msg);
			return new VoucherSpendReply(ok, dup, approved, left, _ledger.HostVoucherEpoch, msg);
		};

		_resortAttire.ApplyPatches(_harmony);
		_desertMakeover.ApplyPatches(_harmony);
		_curiosities.ApplyPatches(_harmony);

		// M3：周报头版实拍、海莉展板预烘焙、ShellContext 统一跨应用影像解析
		_news.LeadPhotoProvider = todayTotalDay =>
		{
			TownPhotoBook? book = _saveData.Current?.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
			TownPhotoEntry? lead = TownPhotoRules.PickWeeklyLeadPhoto(book, todayTotalDay);
			if (lead == null || string.IsNullOrWhiteSpace(lead.PhotoKey))
			{
				return null;
			}
			string credit = string.IsNullOrWhiteSpace(lead.Photographer)
				? ""
				: _npcs.Names.Display(lead.Photographer);
			return (lead.PhotoKey, lead.Caption, credit);
		};
		_townPhotos.OnPhotoCaptured += _ => RefreshHaleyExhibitAtlas();
		_townPhotos.OnTownPhotoDiskUpdated += _ => RefreshHaleyExhibitAtlas();
		_townPhotos.OnPhotoBookChanged += RefreshHaleyExhibitAtlas;
		if (_landmarks != null)
		{
			_landmarks.OnHaleyExhibitOpened = () =>
			{
				if (_config.EnableFashionEcosystem)
				{
					OpenHaleyExhibitModal();
				}
			};
		}
		WireFashionV110ShellContext();

		// 联机快照与回调接线（M1：_Beach 跨端同步；M2-M4 陆续叠加）
		_fashionNet.BuildHostSnapshot = BuildFashionHostSnapshot;
		_fashionNet.OnRemoteSnapshotApplied = ApplyFashionRemoteSnapshot;
		_fashionNet.OnFashionNotice = notice =>
		{
			if (notice == null || string.IsNullOrWhiteSpace(notice.Message))
			{
				return;
			}
			string title = Tr.Get("fashion.notice.defaultTitle", "小镇风尚");
			bool strong = string.Equals(notice.Kind, "masquerade", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(notice.Kind, "curiosity", StringComparison.OrdinalIgnoreCase);
			if (strong)
			{
				Notices.QueueStrong(notice.Message, title);
			}
			else
			{
				Notices.QueueSilent(notice.Message, title);
			}
			if (!string.IsNullOrWhiteSpace(notice.SoundName))
			{
				try
				{
					Game1.playSound(notice.SoundName);
				}
				catch
				{
				}
			}
		};
		_resortAttire.OnBeachLocksChanged += locked =>
		{
			if (_fashionNet.IsHostAuthority)
			{
				_fashionNet.UpdateHostSnapshot(s => s.BeachLockedNpcs = locked.ToList(), broadcast: true);
			}
		};

		// 玩家穿搭感知、NPC 当日穿搭与约会情侣装联动
		Func<long, (bool FromDesert, string Theme, int Day)> desertMeta = ResolveDesertMakeoverMeta;
		materials.DesertMakeoverMetaProvider = desertMeta;
		materials.ActiveDressRequestProvider = npcName => _formalDates?.GetActiveDressRequest(npcName);
		materials.NpcDailyOutfitContextProvider = npcName => _npcWardrobe?.BuildNpcOutfitContext(npcName) ?? "";
		_sensors.DesertMakeoverMetaProvider = desertMeta;
		if (_formalDates != null)
		{
			_formalDates.DesertMakeoverMetaProvider = desertMeta;
			_formalDates.SetBeachAttireLock = (npcName, locked) => _resortAttire.SetBeachAttireLock(npcName, locked, "formal_date");
		}

		RegisterFashionV110Commands(helper);
	}

	private void WireFashionV110ShellContext()
	{
		if (_shell == null)
		{
			return;
		}
		_shell.ResolvePhotoTexture = ResolveCrossAppPhotoTexture;
		_shell.TownPhotos = () => _townPhotos?.GetRecentPhotos(40) ?? Array.Empty<TownPhotoEntry>();
		_shell.YearFashionProvider = year => _townPhotos?.BuildYearFashionFacts(year);
		_shell.OpenHaleyExhibit = OpenHaleyExhibitModal;
		_shell.MasqueradeBanner = () => _masquerade?.GetBannerDto() ?? MasqueradeBannerDto.Empty;
		_shell.MasqueradeEnterRunway = cb => _masquerade?.RequestEnterRunway(cb);
		_shell.OutfitQuizPool = BuildOutfitQuizPool;
		_shell.BuildOutfitQuizPreview = (gd, cand, sil) => _vanillaArtBuilder?.BuildOutfitPreview(
			gd,
			new OutfitVisualSpec(
				cand.HatId,
				cand.ShirtId,
				cand.PantsId,
				ShirtTint: VanillaFarmerArtBuilder.ParseOptionalHex(cand.ShirtColorHex),
				PantsTint: VanillaFarmerArtBuilder.ParseOptionalHex(cand.PantsColorHex),
				NpcName: cand.NpcName),
			sil);
		_shell.BuildOutfitAccessoryStrip = (gd, hat, shirt, pants) => _vanillaArtBuilder?.BuildAccessoryStrip(gd, hat, shirt, pants);
		_shell.BuildOutfitAccessoryStripForCandidate = (gd, cand) => _vanillaArtBuilder?.BuildAccessoryStrip(
			gd,
			cand.HatId,
			cand.ShirtId,
			cand.PantsId,
			VanillaFarmerArtBuilder.ParseOptionalHex(cand.ShirtColorHex),
			VanillaFarmerArtBuilder.ParseOptionalHex(cand.PantsColorHex));
		_shell.ClaimOutfitQuizReward = (right, reward, cb) => ClaimOutfitQuizRewardInternal(right, reward, cb);
		_shell.GetLocalSaloonVoucher = () => _ledger?.GetLocalSaloonVoucherBalance() ?? 0;
		_shell.HasClaimedOutfitQuizToday = () => _ledger?.HasClaimedQuizToday(Game1.player?.UniqueMultiplayerID ?? 0) ?? false;
		_shell.RequestOutfitQuizAiClues = RequestOutfitQuizAiCluesAsync;
		_shell.RequestOutfitQuizAiBundle = RequestOutfitQuizAiBundleAsync;
		_shell.RequestOutfitQuizProbe = RequestOutfitQuizProbeAsync;
	}

	private Texture2D? ResolveCrossAppPhotoTexture(string? key)
	{
		if (string.IsNullOrWhiteSpace(key))
		{
			return null;
		}
		string trimmed = key.Trim();
		if (trimmed.StartsWith("townphoto:", StringComparison.OrdinalIgnoreCase)
			|| trimmed.StartsWith("polaroid:", StringComparison.OrdinalIgnoreCase))
		{
			return _townPhotos?.ResolvePhotoTexture(trimmed);
		}
		if (trimmed.StartsWith("msgphoto:", StringComparison.OrdinalIgnoreCase))
		{
			string id = trimmed["msgphoto:".Length..].Trim();
			return string.IsNullOrWhiteSpace(id) ? null : _messenger?.Photos.Image(id);
		}
		if (trimmed.StartsWith("promo:", StringComparison.OrdinalIgnoreCase))
		{
			string pk = trimmed["promo:".Length..].Trim();
			return string.IsNullOrWhiteSpace(pk) ? null : _promo?.Content.Texture(pk);
		}
		return _townPhotos?.ResolvePhotoTexture(trimmed) ?? _promo?.Content.Texture(trimmed);
	}

	private void RefreshHaleyExhibitAtlas()
	{
		if (_landmarks == null || _townPhotos == null || !Context.IsWorldReady)
		{
			return;
		}
		IReadOnlyList<TownPhotoEntry> highlights = _townPhotos.GetExhibitHighlights(1);
		Texture2D? tex = highlights.Count > 0 ? ResolveCrossAppPhotoTexture(highlights[0].PhotoKey) : null;
		_landmarks.UpdateHaleyExhibitPhoto(tex);
	}

	internal void OpenHaleyExhibitModal()
	{
		if (!Context.IsWorldReady || _townPhotos == null)
		{
			return;
		}
		IReadOnlyList<TownPhotoEntry> highlights = _townPhotos.GetExhibitHighlights(6);
		Game1.activeClickableMenu = new HaleyExhibitModal(
			highlights,
			ResolveCrossAppPhotoTexture,
			onVote: (photoId, done) =>
			{
				_townPhotos.CastExhibitVote(photoId, reply =>
				{
					done?.Invoke(reply.Ok, reply.TotalVotes, reply.Message);
					RefreshHaleyExhibitAtlas();
				});
			},
			onPinToFarmhouse: photoId =>
			{
				bool ok = _townPhotos.PinTownPhotoToWall(photoId, out string msg);
				if (ok)
				{
					_pinnedWallDirty = true;
				}
				return (ok, msg);
			},
			requestReviews: onReady => _townPhotos.RequestExhibitDualReviewAsync(onReady),
			displayNpc: name => _npcs.Names.Display(name));
	}

	private FashionStateSnapshot BuildFashionHostSnapshot()
	{
		FashionStateSnapshot snap = _fashionNet.HostState;
		snap.BeachLockedNpcs = _resortAttire.GetLockedBeachNpcs().ToList();
		snap.DailyOutfits = _npcWardrobe.ExportOutfitDtos().ToList();
		snap.BorrowedPairs = _npcWardrobe.ExportBorrowDtos().ToList();
		TownPhotoBook? book = _saveData.Current?.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
		if (book != null)
		{
			Dictionary<string, int> votes = new(StringComparer.OrdinalIgnoreCase);
			foreach (TownPhotoEntry entry in book.Entries)
			{
				if (!string.IsNullOrWhiteSpace(entry.Id) && entry.ExhibitVotes > 0)
				{
					votes[entry.Id] = entry.ExhibitVotes;
				}
			}
			snap.ExhibitVotes = votes;
		}
		_masquerade?.ExportToHostSnapshot(snap);
		snap.SaloonVouchersByFarmer = _ledger?.ExportSaloonVouchers() ?? new Dictionary<long, int>();
		snap.SaloonVoucherEpoch = _ledger?.HostVoucherEpoch ?? 0;
		return snap;
	}

	private void ApplyFashionRemoteSnapshot(FashionStateSnapshot snapshot)
	{
		if (snapshot == null)
		{
			return;
		}
		_resortAttire.ApplyRemoteBeachLocks(snapshot.BeachLockedNpcs);
		_npcWardrobe.ApplyRemoteSnapshot(snapshot);
		_townPhotos.ApplyRemoteSnapshot(snapshot);
		_masquerade?.ApplyRemoteSnapshot(snapshot);
		_ledger?.ApplyRemoteVoucherSnapshot(snapshot.SaloonVouchersByFarmer, snapshot.SaloonVoucherEpoch);
		RefreshHaleyExhibitAtlas();
	}

	private (bool FromDesert, string Theme, int Day) ResolveDesertMakeoverMeta(long farmerId)
	{
		if (Game1.player == null || Game1.player.UniqueMultiplayerID != farmerId)
		{
			return (false, "", 0);
		}
		if (Game1.player.modData.TryGetValue(DesertMakeoverService.ModDataLastDayKey, out string? dayRaw)
			&& int.TryParse(dayRaw, out int makeoverDay)
			&& makeoverDay > 0)
		{
			string theme = Game1.player.modData.TryGetValue(DesertMakeoverService.ModDataLastThemeKey, out string? t) ? t : "";
			return (true, theme, makeoverDay);
		}
		return (false, "", 0);
	}

	private void OnSaveLoadedFashionV110()
	{
		_resortAttire?.OnSaveLoaded();
		_desertMakeover?.OnSaveLoaded();
		_npcWardrobe?.OnSaveLoaded();
		_curiosities?.OnSaveLoaded();
		_townPhotos?.OnSaveLoaded();
		_masquerade?.OnSaveLoaded();
		_ledger?.ResetFashionVoucherState();
		if (!_fashionNet.IsHostAuthority && _fashionNet.RemoteState is FashionStateSnapshot remoteSnap)
		{
			_ledger?.ApplyRemoteVoucherSnapshot(remoteSnap.SaloonVouchersByFarmer, remoteSnap.SaloonVoucherEpoch);
		}
		ResetOutfitQuizAiClueCache();
		RefreshHaleyExhibitAtlas();
	}

	private void OnDayStartedFashionV110()
	{
		_resortAttire?.OnDayStarted();
		_desertMakeover?.OnDayStarted();
		_npcWardrobe?.OnDayStarted();
		_curiosities?.OnDayStarted();
		_townPhotos?.OnDayStarted();
		_masquerade?.OnDayStarted();
		_ledger?.OnDayStartedFashionVoucher();
		ResetOutfitQuizAiClueCache();
		RefreshHaleyExhibitAtlas();
	}

	private void OnTimeChangedFashionV110(int newTime)
	{
		_desertMakeover?.OnTimeChanged(newTime);
		_npcWardrobe?.OnTimeChanged(newTime);
		_townPhotos?.OnTimeChanged(newTime);
		_masquerade?.OnTimeChanged(newTime);
	}

	private void OnUpdateTickedFashionV110(float dt)
	{
		_formalDates?.Capture.DrainDeferredDisposals();
		_fashionNet?.OnUpdateTicked();
		_desertMakeover?.OnUpdateTicked();
		_curiosities?.OnUpdateTicked();
		_townPhotos?.OnUpdateTicked();
		_masquerade?.OnUpdateTicked(dt);
	}

	private void OnWarpedFashionV110(GameLocation? oldLocation, GameLocation? newLocation)
	{
		_resortAttire?.OnWarped(oldLocation, newLocation);
		_masquerade?.OnWarped(newLocation);
		if (string.Equals(newLocation?.Name, "Town", StringComparison.OrdinalIgnoreCase))
		{
			RefreshHaleyExhibitAtlas();
		}
	}

	private void OnRenderedStepFashionV110(RenderedStepEventArgs e)
	{
		if (e.Step == RenderSteps.World_Sorted
			&& Context.IsWorldReady
			&& _saveData.Current != null)
		{
			_masquerade?.Stage.DrawWorld(e.SpriteBatch);
		}
	}

	private void OnButtonPressedFashionV110(ButtonPressedEventArgs e)
	{
		if (!e.Button.IsActionButton() || Game1.currentLocation == null || Game1.player == null)
		{
			return;
		}
		// 房主与客机直接右键点击舞会替身或 T 台时优先拦截（无需按 Shift），严防触发原版立绘缺失报错。
		if (_masquerade != null
			&& (_masquerade.IsLive || string.Equals(Game1.currentLocation.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
			&& _masquerade.TryHandleStageOrCloneClick(Game1.player.Tile, e.Cursor.Tile, e.Cursor.GrabTile))
		{
			Helper.Input.Suppress(e.Button);
			return;
		}
		if (_npcWardrobe == null || !_npcWardrobe.IsEnabled)
		{
			return;
		}
		bool shiftHeld = Helper.Input.IsDown(SButton.LeftShift) || Helper.Input.IsDown(SButton.RightShift);
		if (!shiftHeld)
		{
			return;
		}
		Microsoft.Xna.Framework.Vector2 playerTile = Game1.player.Tile;
		Microsoft.Xna.Framework.Vector2 cursorTile = e.Cursor.Tile;
		Microsoft.Xna.Framework.Vector2 grabTile = e.Cursor.GrabTile;
		NPC? hit = Game1.currentLocation.characters.FirstOrDefault(n =>
			n is { IsVillager: true }
			&& !AISV.Game.Npcs.NpcBusy.IsStandIn(n)
			&& Microsoft.Xna.Framework.Vector2.Distance(playerTile, n.Tile) <= 2.5f
			&& (Microsoft.Xna.Framework.Vector2.Distance(n.Tile, cursorTile) <= 1.5f
				|| Microsoft.Xna.Framework.Vector2.Distance(n.Tile, grabTile) <= 1.5f)
			&& _npcWardrobe.HasPendingReturnFor(n.Name));
		if (hit != null && _npcWardrobe.TryInteractReturnBorrowed(hit.Name))
		{
			Helper.Input.Suppress(e.Button);
		}
	}

	private void OnDayEndingFashionV110()
	{
		_resortAttire?.OnDayEnding();
		_desertMakeover?.OnDayEnding();
		_npcWardrobe?.OnDayEnding();
		_curiosities?.OnDayEnding();
		_townPhotos?.OnDayEnding();
		_masquerade?.OnDayEnding();
		_fashionNet?.OnDayEnding();
	}

	private void OnSavingFashionV110()
	{
		// 必须在原版序列化存档与 _saveData.Commit() 之前无损还原玩家临时度假装，并清理任何舞台替身。
		_resortAttire?.OnSaving();
		_masquerade?.ForceCleanupAll();
	}

	private void OnReturnedToTitleFashionV110()
	{
		_resortAttire?.OnReturnedToTitle();
		_desertMakeover?.OnReturnedToTitle();
		_npcWardrobe?.OnReturnedToTitle();
		_curiosities?.OnReturnedToTitle();
		_townPhotos?.OnReturnedToTitle();
		_masquerade?.OnReturnedToTitle();
		MasqueradeStageRenderer.DisposeAtlas();
		_ledger?.ResetFashionVoucherState();
		ResetOutfitQuizAiClueCache();
		_fashionNet?.OnReturnedToTitle();
		_landmarks?.UpdateHaleyExhibitPhoto(null);
	}

	private void DisposeFashionV110()
	{
		MasqueradeStageRenderer.DisposeAtlas();
		_looks?.Dispose();
	}

	private void RegisterFashionV110Commands(IModHelper helper)
	{
		helper.ConsoleCommands.Add(
			"aisv_v110_desert_makeover",
			"v1.1.0 调试：触发沙漠节艾米丽换装测试。用法：aisv_v110_desert_makeover [vanilla|date|mine|mindread]",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				DesertMakeoverTheme theme = args.Length > 0 ? ParseMakeoverTheme(args[0]) : DesertMakeoverTheme.DateGlamour;
				string result = _desertMakeover.TriggerDebugMakeover(theme);
				_log.Info("[v110] desert_makeover: " + result);
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_resort_attire",
			"v1.1.0 调试：切换或查看姜岛 4 槽无损自动更衣。用法：aisv_v110_resort_attire [on|off|status]",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				string mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "status";
				switch (mode)
				{
					case "on":
					{
						bool ok = _resortAttire.EnterResortAttire("debug");
						OutfitSnapshot snap = ResortAttireService.SamplePlayerOutfit(Game1.player);
						_log.Info($"[v110] resort_attire on -> ok={ok}, active={_resortAttire.IsEscrowActive}, hat={snap.HatName}, shirt={snap.ShirtName}, pants={snap.PantsName}");
						break;
					}
					case "off":
					{
						bool ok = _resortAttire.RestoreResortAttire("debug");
						OutfitSnapshot snap = ResortAttireService.SamplePlayerOutfit(Game1.player);
						_log.Info($"[v110] resort_attire off -> ok={ok}, active={_resortAttire.IsEscrowActive}, hat={snap.HatName}, shirt={snap.ShirtName}, pants={snap.PantsName}");
						break;
					}
					default:
					{
						OutfitSnapshot snap = ResortAttireService.SamplePlayerOutfit(Game1.player);
						_log.Info($"[v110] resort_attire status -> active={_resortAttire.IsEscrowActive}, beachLocks=[{string.Join(",", _resortAttire.GetLockedBeachNpcs())}], hat={snap.HatName}, shirt={snap.ShirtName}, pants={snap.PantsName}");
						break;
					}
				}
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_beach_lock",
			"v1.1.0 调试：锁定或解除 NPC 的 1.6 原版海滩装。用法：aisv_v110_beach_lock <npc> [on|off]",
			(_, args) =>
			{
				if (!Context.IsWorldReady || args.Length == 0)
				{
					_log.Info("[v110] 用法：aisv_v110_beach_lock <npc> [on|off]");
					return;
				}
				bool on = args.Length < 2 || !string.Equals(args[1], "off", StringComparison.OrdinalIgnoreCase);
				_resortAttire.SetBeachAttireLock(args[0], on, "debug");
				_log.Info($"[v110] beach_lock {args[0]}={on}, locked=[{string.Join(",", _resortAttire.GetLockedBeachNpcs())}]");
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_date_wish",
			"v1.1.0 调试：立即向玩家发出一条约会穿搭小愿望。用法：aisv_v110_date_wish <npc> [beach|island|saloon|woods|museum]",
			(_, args) =>
			{
				if (!Context.IsWorldReady || args.Length == 0 || _formalDates == null)
				{
					_log.Info("[v110] 请先进入存档并指定 NPC 名称。");
					return;
				}
				FormalVenueId venue = args.Length > 1 ? ParseFormalVenue(args[1]) : FormalVenueId.BeachSunset;
				DateDressRequest? req = _formalDates.IssueDressRequest(args[0], venue, sendMessenger: true);
				_log.Info(req == null
					? "[v110] date_wish 失败。"
					: $"[v110] date_wish PASS npc={req.NpcName} color={req.ColorTag} accessory={req.AccessoryHint} prompt={req.DisplayPrompt}");
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_npc_outfits",
			"v1.1.0 调试：强制刷新今日居民自主换装与至少 1 组互借衣橱。",
			(_, _) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				_log.Info("[v110] npc_outfits: " + _npcWardrobe.TriggerDebugRefresh());
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_return_borrow",
			"v1.1.0 调试：顺路归还指定居民的借衣记录（走房主 CAS 锁）。用法：aisv_v110_return_borrow <npc>",
			(_, args) =>
			{
				if (!Context.IsWorldReady || args.Length == 0)
				{
					_log.Info("[v110] 用法：aisv_v110_return_borrow <npc>");
					return;
				}
				bool ok = _npcWardrobe.TryInteractReturnBorrowed(args[0], reply =>
				{
					_log.Info($"[v110] return_borrow target={args[0]} ok={reply.Ok} msg={reply.Message}");
				});
				if (!ok)
				{
					_log.Info($"[v110] return_borrow target={args[0]} no active borrow.");
				}
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_curiosity",
			"v1.1.0 调试：触发原版 1.6 奇趣彩蛋验证。用法：aisv_v110_curiosity <mannequin|urchin|horse|pet|rarecrow>",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				string kind = args.Length > 0 ? args[0] : "mannequin";
				_log.Info("[v110] curiosity: " + _curiosities.TriggerDebugCuriosity(kind));
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_photo",
			"v1.1.0 调试：触发居民自主拍照（自拍/海莉街拍/集体合影/配偶合影）。用法：aisv_v110_photo [selfie|haley|group|spouse]",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				string kind = args.Length > 0 ? args[0] : "group";
				_log.Info("[v110] photo: " + _townPhotos.TriggerDebugPhoto(kind));
				RefreshHaleyExhibitAtlas();
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_exhibit",
			"v1.1.0 调试：打开「海莉季度摄影展」投票与双人评语弹窗。",
			(_, _) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				OpenHaleyExhibitModal();
				_log.Info($"[v110] exhibit opened, photos={_townPhotos.GetExhibitHighlights(6).Count}");
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_pin_photo",
			"v1.1.0 调试：将最新或指定 ID 的全镇合影收藏至农舍北墙拍立得相册。用法：aisv_v110_pin_photo [photoId]",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				string? photoId = args.Length > 0 ? args[0] : _townPhotos.GetRecentPhotos(1).FirstOrDefault()?.Id;
				if (string.IsNullOrWhiteSpace(photoId))
				{
					_log.Info("[v110] pin_photo: 当前没有可收藏的镇上实拍照片。");
					return;
				}
				bool ok = _townPhotos.PinTownPhotoToWall(photoId, out string msg);
				if (ok)
				{
					_pinnedWallDirty = true;
				}
				_log.Info($"[v110] pin_photo id={photoId} ok={ok} msg={msg}");
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_masquerade",
			"v1.1.0 调试：星落餐吧换装舞会控制。用法：aisv_v110_masquerade [start [theme]|enter|judge|end|status]",
			(_, args) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				_log.Info("[v110] masquerade: " + _masquerade.TriggerDebugCommand(args));
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_quiz",
			"v1.1.0 调试：看衣猜人与酒馆抵用券测试。用法：aisv_v110_quiz <open|claim [right]|voucher|spend <amount>>",
			(_, args) => HandleOutfitQuizDebugCommand(args));

		helper.ConsoleCommands.Add(
			"aisv_v110_seed",
			"v1.1.0 验收铺底：解锁姜岛渡船与海滩度假村、置位海莉摄影展地标、刷新今日居民穿搭与实景合影。",
			(_, _) =>
			{
				if (!Context.IsWorldReady || Game1.player == null)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				if (!Context.IsMainPlayer)
				{
					_log.Warn("[v110] 仅房主可执行 aisv_v110_seed。");
					return;
				}
				if (!Game1.player.mailReceived.Contains("willyBoatFixed"))
				{
					Game1.player.mailReceived.Add("willyBoatFixed");
				}
				if (!Game1.player.mailReceived.Contains("Island_Resort"))
				{
					Game1.player.mailReceived.Add("Island_Resort");
				}
				if (Game1.MasterPlayer != null && !ReferenceEquals(Game1.MasterPlayer, Game1.player))
				{
					if (!Game1.MasterPlayer.mailReceived.Contains("willyBoatFixed"))
					{
						Game1.MasterPlayer.mailReceived.Add("willyBoatFixed");
					}
					if (!Game1.MasterPlayer.mailReceived.Contains("Island_Resort"))
					{
						Game1.MasterPlayer.mailReceived.Add("Island_Resort");
					}
				}
				bool islandResort = false;
				if (Game1.getLocationFromName("IslandSouth") is IslandSouth islandSouth)
				{
					islandSouth.resortRestored.Value = true;
					islandSouth.resortOpenToday.Value = true;
					islandResort = islandSouth.resortRestored.Value && islandSouth.resortOpenToday.Value;
				}

				bool haleyExhibit = false;
				if (_saveData.Current != null)
				{
					int today = GameState.Today.TotalDays;
					LifeBook lifeBook = _saveData.Current.Get(LifeBook.Path, LifeBook.Doc);
					LifeGoal? exhibitGoal = lifeBook.Goals.FirstOrDefault(g =>
						g != null && string.Equals(g.Id, "haley_exhibit", StringComparison.OrdinalIgnoreCase));
					if (exhibitGoal == null)
					{
						exhibitGoal = new LifeGoal
						{
							Id = "haley_exhibit",
							Npc = "Haley",
							Stage = 3,
							StartedDay = Math.Max(1, today - 7),
							LastStepDay = today,
							Outcome = "done",
							EndedDay = today,
							EndingShown = true,
							BenefitActive = true
						};
						lifeBook.Goals.Add(exhibitGoal);
					}
					else
					{
						if (!string.Equals(exhibitGoal.Outcome, "done", StringComparison.OrdinalIgnoreCase))
						{
							exhibitGoal.Outcome = "done";
							exhibitGoal.EndedDay = today;
							exhibitGoal.LastStepDay = today;
							exhibitGoal.Stage = Math.Max(exhibitGoal.Stage, 3);
						}
						exhibitGoal.EndingShown = true;
						exhibitGoal.BenefitActive = true;
						exhibitGoal.SetbackActive = false;
					}
					_saveData.Current.MarkDirty(LifeBook.Path);
					_landmarks?.Invalidate();
					if (Game1.getLocationFromName("Town") is GameLocation town)
					{
						_landmarks?.EnsurePlaced(town);
					}
					bool landmarksEnabled = _config.LifeOn && _config.LifeLandmarksOn;
					haleyExhibit = landmarksEnabled && (_landmarks != null
						? _landmarks.ResolvedLandmarks().Any(x => string.Equals(x.GoalId, "haley_exhibit", StringComparison.OrdinalIgnoreCase))
						: string.Equals(exhibitGoal.Outcome, "done", StringComparison.OrdinalIgnoreCase));
				}

				_npcWardrobe.TriggerDebugRefresh();
				if (_townPhotos.GetRecentPhotos(1).Count == 0)
				{
					_townPhotos.TriggerDebugPhoto("group");
				}
				RefreshHaleyExhibitAtlas();

				_log.Info(
					$"[v110] SEED PASS | islandResort={islandResort} haleyExhibit={haleyExhibit} " +
					$"npcOutfits={_npcWardrobe.TodayOutfits.Count} borrows={_npcWardrobe.TodayBorrows.Count} " +
					$"townPhotos={_townPhotos.GetRecentPhotos(60).Count}");
			});

		helper.ConsoleCommands.Add(
			"aisv_v110_smoke",
			"v1.1.0 冒烟自检：检查风尚与影像各服务状态并输出 PASS 摘要。",
			(_, _) =>
			{
				if (!Context.IsWorldReady)
				{
					_log.Info("[v110] 请先进入存档。");
					return;
				}
				(bool fromDesert, string theme, int day) = ResolveDesertMakeoverMeta(Game1.player.UniqueMultiplayerID);
				OutfitSnapshot snap = ResortAttireService.SamplePlayerOutfit(Game1.player, fromDesert, theme, day);
				OutfitContrastResult contrast = OutfitContrastRule.Evaluate(
					snap,
					Game1.currentSeason,
					Game1.currentLocation?.Name ?? "",
					Game1.isRaining,
					false,
					Game1.Date.TotalDays);
				_log.Info(
					$"[v110] SMOKE PASS | enabled={_config.EnableFashionEcosystem} autoResort={_config.AutoResortAttire} escrow={_resortAttire.IsEscrowActive} " +
					$"hostAuth={_fashionNet.IsHostAuthority} linked={_fashionNet.IsRemoteLinked} " +
					$"outfit=({snap.HatName}/{snap.ShirtName}/{snap.PantsName}) contrast={contrast.Kind}:{contrast.Brief} " +
					$"beachLocks={_resortAttire.GetLockedBeachNpcs().Count} npcOutfits={_npcWardrobe.TodayOutfits.Count} borrows={_npcWardrobe.TodayBorrows.Count} " +
					$"townPhotos={_townPhotos.GetRecentPhotos(60).Count} masqueradeLive={_masquerade.IsLive} quizPool={BuildOutfitQuizPool().Count} voucher={_ledger.GetLocalSaloonVoucherBalance()}g");
			});
	}

	private static DesertMakeoverTheme ParseMakeoverTheme(string raw) => raw.Trim().ToLowerInvariant() switch
	{
		"vanilla" or "random" => DesertMakeoverTheme.VanillaRandom,
		"date" or "glamour" => DesertMakeoverTheme.DateGlamour,
		"mine" or "skull" => DesertMakeoverTheme.MineIntimidation,
		"mindread" or "emily" => DesertMakeoverTheme.EmilyMindRead,
		_ => DesertMakeoverTheme.DateGlamour
	};

	private static FormalVenueId ParseFormalVenue(string raw) => raw.Trim().ToLowerInvariant() switch
	{
		"saloon" => FormalVenueId.SaloonBilliards,
		"woods" => FormalVenueId.WoodsPicnic,
		"museum" => FormalVenueId.RainyMuseum,
		"island" => FormalVenueId.IslandGetaway,
		_ => FormalVenueId.BeachSunset
	};
}
