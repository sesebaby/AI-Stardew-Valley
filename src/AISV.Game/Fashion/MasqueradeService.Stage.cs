using System;
using System.Collections.Generic;
using System.Text;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Looks;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Characters;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Objects;

namespace AISV.Game.Fashion;

/// <summary>星落餐吧换装舞会舞台调度：房主独建替身、NpcBusy(85) 租约、双端点击拦截与 01:40 硬清场。</summary>
public sealed partial class MasqueradeService
{
	private static readonly string[] GuestCandidatePool =
	{
		"Abigail", "Elliott", "Leah", "Sam", "Sebastian", "Penny", "Maru",
		"Alex", "Caroline", "Robin", "Shane", "Harvey", "Jodi", "Marnie", "Clint"
	};

	private static readonly Point[] JudgeTileOffsets =
	{
		new(-1, -1),
		new(0, -1),
		new(1, -1)
	};

	private static readonly (Point Offset, int Facing)[] GuestSeatSpecs =
	{
		(new(-2, 1), 1),
		(new(2, 1), 3),
		(new(-2, 2), 1),
		(new(2, 2), 3),
		(new(-1, 3), 0)
	};

	private sealed class StageActor
	{
		public string NpcName = "";
		public bool IsJudge;
		public NPC Real = null!;
		public NPC Clone = null!;
		public GameLocation Venue = null!;
	}

	private readonly List<StageActor> _stageClones = new();
	private readonly List<string> _activeStageJudges = new();
	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _lastAppliedVisualOutfits = new(StringComparer.OrdinalIgnoreCase);
	private bool _hasAppliedVisualOutfits;
	private Point _stageAnchorTile = new(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY);

	// ================= 开场 / 散场 / 01:40 硬清场 =================

	/// <summary>仅房主可启动换装舞会，在 Saloon (24, 19) 安全区搭建 T 台并落座评委与走秀嘉宾替身。</summary>
	public bool StartMasqueradeNow(MasqueradeThemeSpec? overrideTheme = null, bool isDebug = false)
	{
		if (!Context.IsMainPlayer || !Context.IsWorldReady || !IsEnabled)
		{
			return false;
		}
		if (SafeIsAuctionLive())
		{
			return false;
		}
		if (!isDebug && (IsFestivalToday() || Game1.isFestival() || Game1.eventUp || SafeIsAuctionBlocked()))
		{
			return false;
		}
		if (Game1.timeOfDay >= MasqueradeRules.CurfewForceEndTime)
		{
			return false;
		}
		if (_isLive)
		{
			ConcludeMasquerade(cancelled: true);
		}

		GameLocation? saloon = Game1.getLocationFromName(MasqueradeRules.DefaultVenue);
		if (saloon == null)
		{
			_log.Warn("换装舞会启动失败：未找到星落餐吧（Saloon）场景。");
			return false;
		}

		GameDate today = GameState.Today;
		MasqueradeThemeSpec theme = overrideTheme ?? MasqueradeRules.PickTheme(today.Year, today.Season, today.Day, ComputeWorldSeed());
		Point anchor = FindSafeSaloonAnchor(saloon, new Point(MasqueradeRules.DefaultAnchorX, MasqueradeRules.DefaultAnchorY), maxRadius: 6);
		_stageAnchorTile = anchor;

		string nightId = $"masq_{today.TotalDays}_{Game1.timeOfDay}_{Guid.NewGuid().ToString("N")[..5]}";
		MasqueradeNightRecord night = new()
		{
			NightId = nightId,
			TotalDay = today.TotalDays,
			Year = today.Year,
			Season = today.Season,
			Day = today.Day,
			ThemeId = theme.Id,
			ThemeTitle = MasqueradeRules.GetThemeTitle(theme),
			Venue = MasqueradeRules.DefaultVenue,
			AnchorX = anchor.X,
			AnchorY = anchor.Y,
			Phase = MasqueradePhase.Gathering,
			SettlementId = $"masq_award:{nightId}"
		};

		SeatStageActors(saloon, anchor, night, theme);

		_currentNight = night;
		_tonightTheme = theme;
		_isLive = true;
		_hostedToday = true;
		_curfewClearedToday = false;
		_debugForced = isDebug;

		PersistCurrentNight();
		SyncStageRenderer();
		Stage.TriggerRunwaySpotlightBurst();
		PushHostSnapshot(broadcast: true);

		string startNotice = Tr.Get(
			"fashion.masquerade.notice.started",
			"星落餐吧换装舞会「{{theme}}」正式开场！快上 T 台参加走秀 PK 吧！",
			("theme", night.ThemeTitle));
		Notices.QueueStrong(startNotice, Tr.Get("fashion.masquerade.title", "星落餐吧换装舞会"));
		_fashionNet?.BroadcastNotice(new FashionNotice("masquerade", startNotice, night.NightId, 0, $"masq_start:{night.NightId}", "smallSelect"));
		SpeakOpeningOnStage(theme);

		OnStateChanged?.Invoke();
		return true;
	}

	/// <summary>结束当前舞会并 100% 清理替身、NpcBusy 租约与舞台灯光粒子。</summary>
	public void ConcludeMasquerade(bool cancelled)
	{
		if (Context.IsMainPlayer && _currentNight != null)
		{
			_currentNight.Phase = MasqueradePhase.Closed;
			MasqueradeBook? book = LoadBook();
			if (book != null)
			{
				if (_currentNight.Awarded)
				{
					MasqueradeRules.RecordHistory(book, _currentNight);
				}
				book.CurrentNight = null;
				_store()?.MarkDirty(MasqueradeBook.Path);
				Net?.PushNow(MasqueradeBook.Path);
			}
			if (!cancelled)
			{
				string endMsg = Tr.Get("fashion.masquerade.notice.ended", "今晚星落餐吧的换装舞会圆满落幕，下个双周周五再见！");
				Notices.QueueSilent(endMsg, Tr.Get("fashion.masquerade.title", "星落餐吧换装舞会"));
				_fashionNet?.BroadcastNotice(new FashionNotice("masquerade", endMsg, _currentNight.NightId, 0, $"masq_end:{_currentNight.NightId}"));
			}
		}

		_isLive = false;
		_debugForced = false;
		_currentNight = null;
		ReleaseAllStageActors();
		Stage.ClearAll();
		InvokeClearVisualOutfits();
		if (Context.IsMainPlayer)
		{
			PushHostSnapshot(broadcast: true);
		}
		OnStateChanged?.Invoke();
	}

	private void HandleCurfewForceEnd()
	{
		bool hadActiveState = _isLive || _remoteLive || _currentNight != null || Stage.IsStageActive || _stageClones.Count > 0;
		_curfewClearedToday = true;
		_remoteCurfewCleared = true;
		_isLive = false;
		_remoteLive = false;
		_debugForced = false;

		if (Context.IsMainPlayer)
		{
			if (_currentNight != null)
			{
				_currentNight.Phase = MasqueradePhase.Closed;
				MasqueradeBook? book = LoadBook();
				if (book != null)
				{
					if (_currentNight.Awarded)
					{
						MasqueradeRules.RecordHistory(book, _currentNight);
					}
					book.CurrentNight = null;
					_store()?.MarkDirty(MasqueradeBook.Path);
				}
				_currentNight = null;
			}
			ReleaseAllStageActors();
			Stage.ClearAll();
			InvokeClearVisualOutfits();
			if (hadActiveState)
			{
				PushHostSnapshot(broadcast: true);
				_log.Debug("换装舞会触及 01:40 硬清场，已清理全部替身、NpcBusy、灯光粒子并广播 CurfewCleared。");
			}
		}
		else
		{
			_remoteThemeId = "";
			_remotePhase = MasqueradePhase.Closed;
			_remoteActors.Clear();
			_remoteScores.Clear();
			Stage.ClearAll();
			InvokeClearVisualOutfits();
		}
		if (hadActiveState)
		{
			OnStateChanged?.Invoke();
		}
	}

	// ================= 双端拦截替身与 T 台点击 =================

	/// <summary>
	/// 房主与客机通用点击拦截：在 <c>Saloon</c> 点击任何 <c>aisv_masquerade_*</c> 替身，
	/// 或接近 T 台锚点并点击 T 台区域时，拦下原版 NPC 对话（防止读取不存在的 Portraits/aisv_masquerade_* 报错）并弹出舞会快捷菜单。
	/// </summary>
	public bool TryHandleStageOrCloneClick(Vector2 playerTile, Vector2 cursorTile, Vector2 grabTile)
	{
		if (!Context.IsWorldReady || Game1.currentLocation == null || Game1.player == null)
		{
			return false;
		}
		if (Game1.activeClickableMenu != null || Game1.dialogueUp || Game1.eventUp)
		{
			return false;
		}
		GameLocation loc = Game1.currentLocation;
		if (!string.Equals(loc.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		// 1. 优先拦截所有 aisv_masquerade_* 替身点击（即使在散场瞬间也严防原版对话触发立绘缺失报错）
		NPC? hitClone = null;
		if (loc.characters != null)
		{
			for (int i = 0; i < loc.characters.Count; i++)
			{
				NPC? candidate = loc.characters[i];
				if (!IsMasqueradeClone(candidate))
				{
					continue;
				}
				Vector2 tile = candidate!.Tile;
				bool nearCursor = Vector2.Distance(tile, cursorTile) <= 1.45f;
				bool nearGrab = Vector2.Distance(tile, grabTile) <= 1.45f;
				if ((nearCursor && Vector2.Distance(playerTile, tile) <= 4.5f)
					|| (nearGrab && Vector2.Distance(playerTile, tile) <= 2.6f))
				{
					hitClone = candidate;
					break;
				}
			}
		}

		if (hitClone != null)
		{
			if (IsLive)
			{
				OpenMasqueradeQuickMenu(hitClone);
			}
			return true;
		}

		// 2. 舞会进行中时，靠近 T 台锚点并点击 T 台绒毯/中心区域时弹出快捷菜单
		if (!IsLive)
		{
			return false;
		}
		Point anchor = EffectiveAnchorTile();
		bool clickInStage = IsTileInStageArea(cursorTile, anchor) || IsTileInStageArea(grabTile, anchor);
		if (!clickInStage)
		{
			return false;
		}
		Vector2 stageFocus = new(anchor.X, anchor.Y + 1f);
		if (Vector2.Distance(playerTile, stageFocus) > 3.6f)
		{
			return false;
		}

		OpenMasqueradeQuickMenu(null);
		return true;
	}

	/// <summary>兜底拦截经由 NPC.checkAction 触达舞会替身的交互：舞会进行中弹出快捷菜单，否则静默吞掉防读缺失立绘。</summary>
	public bool HandleStandInCheckAction(NPC? npc, Farmer? who)
	{
		if (!IsMasqueradeClone(npc))
		{
			return false;
		}
		if (who?.IsLocalPlayer == true
			&& Context.IsWorldReady
			&& IsLive
			&& Game1.activeClickableMenu == null
			&& !Game1.dialogueUp
			&& !Game1.eventUp)
		{
			OpenMasqueradeQuickMenu(npc);
		}
		return true;
	}

	private void OpenMasqueradeQuickMenu(NPC? clickedClone)
	{
		if (Game1.currentLocation == null || Game1.player == null)
		{
			return;
		}
		string phase = EffectivePhase();
		string themeTitle = EffectiveThemeTitle();
		string speakerName = clickedClone != null && !string.IsNullOrWhiteSpace(clickedClone.displayName)
			? clickedClone.displayName
			: Tr.Get("fashion.masquerade.judge.emily", "艾米丽");

		string question = clickedClone != null
			? Tr.Get(
				"fashion.masquerade.menu.promptClone",
				"{{npc}}正守在「{{theme}}」换装舞会 T 台旁（{{phase}}），要做些什么？",
				("npc", speakerName),
				("theme", themeTitle),
				("phase", MasqueradeRules.GetPhaseLabel(phase)))
			: Tr.Get(
				"fashion.masquerade.menu.promptStage",
				"星落餐吧换装舞会「{{theme}}」（{{phase}}）正在火热进行！",
				("theme", themeTitle),
				("phase", MasqueradeRules.GetPhaseLabel(phase)));

		List<Response> options = new(4);
		if (MasqueradePhase.CanAcceptEntries(phase))
		{
			string enterLabel = IsCurrentFarmerEntered()
				? Tr.Get("fashion.masquerade.menu.updateOutfit", "更新我的走秀穿搭")
				: Tr.Get("fashion.masquerade.menu.enter", "参加走秀 PK");
			options.Add(new Response("enter", enterLabel));
		}
		options.Add(new Response("scores", Tr.Get("fashion.masquerade.menu.scores", "查看当前评分榜")));
		if (Context.IsMainPlayer && MasqueradePhase.CanAcceptEntries(phase))
		{
			options.Add(new Response("judge", Tr.Get("fashion.masquerade.menu.judge", "让评委立即评分")));
		}
		options.Add(new Response("cancel", Tr.Get("fashion.masquerade.menu.cancel", "取消")));

		Game1.currentLocation.createQuestionDialogue(
			TextTools.CleanForGame(question),
			options.ToArray(),
			(_, answerKey) => HandleQuickMenuAnswer(answerKey));
	}

	private void HandleQuickMenuAnswer(string? answerKey)
	{
		if (string.IsNullOrWhiteSpace(answerKey) || string.Equals(answerKey, "cancel", StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		if (string.Equals(answerKey, "enter", StringComparison.OrdinalIgnoreCase))
		{
			RequestEnterRunway();
			return;
		}
		if (string.Equals(answerKey, "judge", StringComparison.OrdinalIgnoreCase))
		{
			if (Context.IsMainPlayer)
			{
				TriggerJudgingNow();
			}
			return;
		}
		if (string.Equals(answerKey, "scores", StringComparison.OrdinalIgnoreCase))
		{
			ShowScoreboardDialogue();
		}
	}

	private void ShowScoreboardDialogue()
	{
		IReadOnlyList<MasqueradeScoreDto> board = BuildCurrentLeaderboard();
		StringBuilder sb = new(256);
		sb.Append(Tr.Get("fashion.masquerade.board.header", "【{{theme}}】评分榜（{{phase}}）", ("theme", EffectiveThemeTitle()), ("phase", MasqueradeRules.GetPhaseLabel(EffectivePhase()))));
		if (board.Count == 0)
		{
			sb.Append('^');
			sb.Append(Tr.Get("fashion.masquerade.board.empty", "走秀还在热身阶段，快登台展示你的穿搭吧！"));
		}
		else
		{
			int cap = Math.Min(board.Count, 6);
			for (int i = 0; i < cap; i++)
			{
				MasqueradeScoreDto s = board[i];
				sb.Append('^');
				string line = !string.IsNullOrWhiteSpace(s.JudgeComment)
					? Tr.Get("fashion.masquerade.board.rowWithComment", "#{{rank}} {{name}}（{{score}}分）— {{comment}}", ("rank", s.Rank), ("name", s.DisplayName), ("score", s.Score), ("comment", s.JudgeComment))
					: Tr.Get("fashion.masquerade.board.row", "#{{rank}} {{name}}（{{score}}分）", ("rank", s.Rank), ("name", s.DisplayName), ("score", s.Score));
				sb.Append(line);
			}
		}
		Game1.drawObjectDialogue(TextTools.CleanForGame(sb.ToString()));
	}

	// ================= 房主独建替身与安全锚点 =================

	private void SeatStageActors(GameLocation saloon, Point anchor, MasqueradeNightRecord night, MasqueradeThemeSpec theme)
	{
		if (!Context.IsMainPlayer)
		{
			return;
		}
		ReleaseAllStageActors();

		HashSet<string> usedNpcs = new(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, NpcFullOutfitVisualSpec> stageOutfits = new(StringComparer.OrdinalIgnoreCase);

		// 1. 评委席（艾米丽、海莉、格斯；仅视觉换盛装，绝不加入参赛 Entries）
		for (int i = 0; i < MasqueradeRules.JudgeNpcs.Length; i++)
		{
			string judgeName = MasqueradeRules.JudgeNpcs[i];
			if (!TryHoldStageNpc(judgeName, out NPC? real) || real == null)
			{
				continue;
			}
			Point tile = anchor + JudgeTileOffsets[i];
			NPC clone = CreateStageClone(real, saloon, tile, facing: 2);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				IsJudge = true,
				Real = real,
				Clone = clone,
				Venue = saloon
			});
			_activeStageJudges.Add(real.Name);
			usedNpcs.Add(real.Name);
			if (NpcOutfitCatalog.SupportsFullBodyOutfit(real.Name))
			{
				stageOutfits[real.Name] = BuildJudgeMasqueradeOutfit(real.Name, theme.Id, night.TotalDay, i);
			}
		}

		// 2. 选取 4–5 位当日时尚嘉宾替身并加入走秀队列
		List<string> candidates = new(12);
		IReadOnlyList<NpcDailyOutfitRecord>? outfits = _wardrobe?.TodayOutfits;
		if (outfits != null)
		{
			for (int i = 0; i < outfits.Count; i++)
			{
				string name = outfits[i].NpcName;
				if (!string.IsNullOrWhiteSpace(name) && !usedNpcs.Contains(name) && !candidates.Contains(name))
				{
					candidates.Add(name);
				}
			}
		}

		int rot = Math.Abs(night.TotalDay * 7 + ComputeWorldSeed()) % GuestCandidatePool.Length;
		for (int i = 0; i < GuestCandidatePool.Length; i++)
		{
			string cand = GuestCandidatePool[(rot + i) % GuestCandidatePool.Length];
			if (!usedNpcs.Contains(cand) && !candidates.Contains(cand))
			{
				candidates.Add(cand);
			}
		}

		int seatIdx = 0;
		int nightSeed = ComputeNightSeed(night);
		for (int i = 0; i < candidates.Count && seatIdx < GuestSeatSpecs.Length; i++)
		{
			string guestName = candidates[i];
			if (!TryHoldStageNpc(guestName, out NPC? real) || real == null)
			{
				continue;
			}
			(Point offset, int facing) = GuestSeatSpecs[seatIdx++];
			NPC clone = CreateStageClone(real, saloon, anchor + offset, facing);
			real.IsInvisible = true;
			_stageClones.Add(new StageActor
			{
				NpcName = real.Name,
				IsJudge = false,
				Real = real,
				Clone = clone,
				Venue = saloon
			});
			usedNpcs.Add(real.Name);

			NpcDailyOutfitRecord? rec = _wardrobe?.GetTodayOutfit(real.Name);
			string hatId;
			string shirtId = "";
			string shirtName = "";
			string shirtColorHex = "";
			string pantsId = "";
			string pantsName = "";
			string pantsColorHex = "";
			string outfitDesc;

			if (NpcOutfitCatalog.SupportsFullBodyOutfit(real.Name))
			{
				NpcPickedFullOutfit picked = NpcOutfitCatalog.PickMasqueradeOutfit(
					real.Name,
					theme.Id,
					rec?.HatId,
					unchecked(nightSeed + seatIdx * 31));
				shirtId = picked.ShirtId;
				shirtColorHex = picked.ShirtColorHex;
				pantsId = picked.PantsId;
				pantsColorHex = picked.PantsColorHex;
				hatId = !string.IsNullOrWhiteSpace(picked.HatId) ? picked.HatId : PickSuggestedHatForGuest(theme, seatIdx);

				shirtName = ResolveLocalizedMasqueradeItemName(shirtId, picked.ShirtName, isShirt: true, isPants: false);
				pantsName = ResolveLocalizedMasqueradeItemName(pantsId, picked.PantsName, isShirt: false, isPants: true);
				string hatFallback = !string.IsNullOrWhiteSpace(rec?.HatId) && !string.IsNullOrWhiteSpace(rec.HatDisplayName)
					? rec.HatDisplayName
					: picked.HatName;
				string hatName = ResolveLocalizedMasqueradeItemName(hatId, hatFallback, isShirt: false, isPants: false);
				string summary = NpcOutfitCatalog.FormatOutfitSummary(shirtName, pantsName, hatName);
				outfitDesc = !string.IsNullOrWhiteSpace(summary)
					? summary
					: Tr.Get("fashion.masquerade.npcOutfit.plain", "{{theme}}精致晚装", ("theme", night.ThemeTitle));

				stageOutfits[real.Name] = ToVisualSpec(real.Name, picked, hatId);
			}
			else
			{
				hatId = rec?.HatId ?? PickSuggestedHatForGuest(theme, seatIdx);
				string hatName = ResolveLocalizedMasqueradeItemName(hatId, rec?.HatDisplayName, isShirt: false, isPants: false);
				outfitDesc = !string.IsNullOrWhiteSpace(hatName)
					? Tr.Get("fashion.masquerade.npcOutfit.hat", "佩戴「{{hat}}」搭配{{theme}}造型", ("hat", hatName), ("theme", night.ThemeTitle))
					: Tr.Get("fashion.masquerade.npcOutfit.plain", "{{theme}}精致晚装", ("theme", night.ThemeTitle));
			}

			MasqueradeEntryRecord entry = new()
			{
				ActorId = $"npc:{real.Name}",
				DisplayName = Display(real.Name),
				IsFarmer = false,
				FarmerId = 0,
				OutfitSummary = outfitDesc,
				HatId = hatId,
				ShirtId = shirtId,
				ShirtName = shirtName,
				ShirtColorHex = shirtColorHex,
				PantsId = pantsId,
				PantsName = pantsName,
				PantsColorHex = pantsColorHex,
				QueueOrder = night.Entries.Count + 1
			};
			entry.Score = MasqueradeRules.ScoreEntryOffline(entry, theme, nightSeed);
			night.Entries.Add(entry);
		}

		InvokeVisualOutfits(stageOutfits);
	}

	private bool TryHoldStageNpc(string npcName, out NPC? real)
	{
		real = Game1.getCharacterFromName(npcName);
		if (real == null || !real.IsVillager || NpcBusy.IsStandIn(real) || ChildSafety.IsChild(real.Name, real.Age))
		{
			real = null;
			return false;
		}
		if (!_npcs.IsEnabled(real))
		{
			real = null;
			return false;
		}
		string heldName = real.Name;
		if (real.IsInvisible && !NpcBusy.IsHeld(heldName, MasqueradeOwnerKey))
		{
			real = null;
			return false;
		}
		if (!NpcBusy.TryHold(heldName, MasqueradeOwnerKey, NpcBusyPriority.Masquerade, () => OnNpcPreempted(heldName)))
		{
			real = null;
			return false;
		}
		return true;
	}

	private static NPC CreateStageClone(NPC real, GameLocation saloon, Point tile, int facing)
	{
		AnimatedSprite sprite = new(real.Sprite.textureName.Value, 0, real.Sprite.SpriteWidth, real.Sprite.SpriteHeight);
		NPC clone = new(
			sprite,
			tile.ToVector2() * 64f,
			saloon.Name,
			facing,
			$"{StandInNamePrefix}{real.Name}",
			real is Child ? NpcBusy.BlankPortrait : real.Portrait,
			eventActor: true);
		clone.displayName = real.displayName;
		clone.AllowDynamicAppearance = false;
		clone.Age = real.Age;
		clone.Breather = real.Breather;
		clone.HideShadow = false;
		clone.modData[NpcBusy.StandInKey] = "1";
		clone.modData[MasqueradeOwnerModDataKey] = MasqueradeOwnerKey;
		clone.modData[RealNpcModDataKey] = real.Name;
		saloon.characters.Add(clone);
		clone.currentLocation = saloon;
		return clone;
	}

	private void OnNpcPreempted(string npcName)
	{
		for (int i = _stageClones.Count - 1; i >= 0; i--)
		{
			StageActor actor = _stageClones[i];
			if (!string.Equals(actor.NpcName, npcName, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
			_stageClones.RemoveAt(i);
		}
		_activeStageJudges.RemoveAll(j => string.Equals(j, npcName, StringComparison.OrdinalIgnoreCase));
	}

	private void ReleaseAllStageActors()
	{
		for (int i = 0; i < _stageClones.Count; i++)
		{
			StageActor actor = _stageClones[i];
			try
			{
				actor.Venue.characters.Remove(actor.Clone);
			}
			catch
			{
			}
			if (actor.Real != null)
			{
				actor.Real.IsInvisible = false;
			}
		}
		_stageClones.Clear();
		_activeStageJudges.Clear();

		if (Context.IsMainPlayer && Context.IsWorldReady)
		{
			SweepOrphanedClonesInLocation(Game1.getLocationFromName(MasqueradeRules.DefaultVenue));
		}
		NpcBusy.ReleaseAll(MasqueradeOwnerKey);
	}

	private static void SweepOrphanedClonesInLocation(GameLocation? loc)
	{
		if (loc?.characters == null)
		{
			return;
		}
		for (int i = loc.characters.Count - 1; i >= 0; i--)
		{
			NPC? n = loc.characters[i];
			if (IsMasqueradeClone(n))
			{
				loc.characters.RemoveAt(i);
			}
		}
	}

	/// <summary>判断是否为换装舞会替身 NPC（供 StandInClicked 兜底拦截，严防原版读缺失立绘报错）。</summary>
	public static bool IsMasqueradeClone(NPC? npc)
	{
		if (npc == null)
		{
			return false;
		}
		if (!string.IsNullOrEmpty(npc.Name) && npc.Name.StartsWith(StandInNamePrefix, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return npc.modData != null
			&& npc.modData.TryGetValue(MasqueradeOwnerModDataKey, out string? owner)
			&& string.Equals(owner, MasqueradeOwnerKey, StringComparison.OrdinalIgnoreCase);
	}

	private static Point FindSafeSaloonAnchor(GameLocation saloon, Point preferred, int maxRadius)
	{
		for (int pass = 0; pass < 2; pass++)
		{
			bool checkFront = pass == 0;
			for (int r = 0; r <= maxRadius; r++)
			{
				for (int dy = -r; dy <= r; dy++)
				{
					for (int dx = -r; dx <= r; dx++)
					{
						if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r)
						{
							continue;
						}
						Point p = new(preferred.X + dx, preferred.Y + dy);
						if (IsFiveByFiveClear(saloon, p, checkFront))
						{
							return p;
						}
					}
				}
			}
		}
		return preferred;
	}

	private static bool IsFiveByFiveClear(GameLocation loc, Point anchor, bool checkFront)
	{
		for (int dy = -1; dy <= 3; dy++)
		{
			for (int dx = -2; dx <= 2; dx++)
			{
				Point p = new(anchor.X + dx, anchor.Y + dy);
				Vector2 v = new(p.X, p.Y);
				if (!loc.isTileOnMap(v) || !loc.hasTileAt(p.X, p.Y, "Back") || !loc.isTilePassable(v))
				{
					return false;
				}
				if (loc.isWaterTile(p.X, p.Y) || loc.hasTileAt(p.X, p.Y, "Buildings"))
				{
					return false;
				}
				if (checkFront && loc.hasTileAt(p.X, p.Y, "Front"))
				{
					return false;
				}
				if (loc.IsTileOccupiedBy(v, CollisionMask.Buildings | CollisionMask.Furniture | CollisionMask.Objects))
				{
					return false;
				}
				Rectangle tileRect = new(p.X * 64, p.Y * 64, 64, 64);
				foreach (Furniture? furniture in loc.furniture)
				{
					if (furniture != null && furniture.boundingBox.Value.Intersects(tileRect))
					{
						return false;
					}
				}
			}
		}
		return true;
	}

	// ================= 舞台台词气泡与辅助方法 =================

	private void SpeakOpeningOnStage(MasqueradeThemeSpec theme)
	{
		if (!string.Equals(Game1.currentLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		NPC? emily = FindStageClone("Emily");
		if (emily != null)
		{
			NpcSpeech.Say(emily, Tr.Get("fashion.masquerade.bubble.openEmily", "欢迎来到「{{theme}}」换装舞会，快上 T 台秀出你的造型！", ("theme", MasqueradeRules.GetThemeTitle(theme))), 4400);
		}
	}

	private void CheerFarmerRunwayOnStage(string farmerName, string outfitSummary)
	{
		if (!string.Equals(Game1.currentLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		NPC? speaker = FindStageClone("Haley") ?? FindStageClone("Emily") ?? FindStageClone("Gus");
		if (speaker != null)
		{
			speaker.doEmote(32);
			NpcSpeech.Say(speaker, Tr.Get("fashion.masquerade.bubble.cheer", "哇！{{farmer}}的{{outfit}}太抢眼啦！", ("farmer", farmerName), ("outfit", TextTools.Truncate(outfitSummary, 18))), 3800);
		}
	}

	private void SpeakJudgeDeliberationOnStage(MasqueradeThemeSpec theme)
	{
		if (!string.Equals(Game1.currentLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		NPC? emily = FindStageClone("Emily");
		if (emily != null)
		{
			NpcSpeech.Say(emily, Tr.Get("fashion.masquerade.bubble.judging", "各位嘉宾的「{{theme}}」造型都好精彩，我们评委席合议一下！", ("theme", MasqueradeRules.GetThemeTitle(theme))), 3800);
		}
	}

	private void SpeakAwardLinesOnStage(string emilyLine, string haleyLine, string gusLine)
	{
		if (!string.Equals(Game1.currentLocation?.Name, MasqueradeRules.DefaultVenue, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		NPC? emily = FindStageClone("Emily");
		if (emily != null && !string.IsNullOrWhiteSpace(emilyLine))
		{
			emily.doEmote(20);
			NpcSpeech.Say(emily, emilyLine, 4600);
		}
		NPC? haley = FindStageClone("Haley");
		if (haley != null && !string.IsNullOrWhiteSpace(haleyLine))
		{
			haley.doEmote(32);
			NpcSpeech.Say(haley, haleyLine, 4600);
		}
		NPC? gus = FindStageClone("Gus");
		if (gus != null && !string.IsNullOrWhiteSpace(gusLine))
		{
			gus.doEmote(32);
			NpcSpeech.Say(gus, gusLine, 4600);
		}
	}

	private NPC? FindStageClone(string npcName)
	{
		for (int i = 0; i < _stageClones.Count; i++)
		{
			if (string.Equals(_stageClones[i].NpcName, npcName, StringComparison.OrdinalIgnoreCase))
			{
				return _stageClones[i].Clone;
			}
		}
		return null;
	}

	private List<NPC> CollectRealPhotoParticipants(MasqueradeEntryRecord? winner)
	{
		List<NPC> result = new(4);
		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

		if (winner != null && !winner.IsFarmer && winner.ActorId.StartsWith("npc:", StringComparison.OrdinalIgnoreCase))
		{
			string winNpc = winner.ActorId.Substring(4);
			NPC? realWin = Game1.getCharacterFromName(winNpc);
			if (realWin != null && !NpcBusy.IsStandIn(realWin) && seen.Add(realWin.Name))
			{
				result.Add(realWin);
			}
		}

		for (int i = 0; i < _stageClones.Count && result.Count < 4; i++)
		{
			NPC? real = _stageClones[i].Real;
			if (real != null && !NpcBusy.IsStandIn(real) && seen.Add(real.Name))
			{
				result.Add(real);
			}
		}
		return result;
	}

	private void EvaluateTodaySchedule()
	{
		if (!Context.IsWorldReady || !IsEnabled)
		{
			_isTonightScheduled = false;
			return;
		}
		GameDate today = GameState.Today;
		_tonightTheme = MasqueradeRules.PickTheme(today.Year, today.Season, today.Day, ComputeWorldSeed());
		_isTonightScheduled = MasqueradeRules.IsMasqueradeNight(today.Day, IsFestivalToday(), SafeIsAuctionBlocked());
	}

	private void SyncStageRenderer()
	{
		if (IsHostAuthority)
		{
			if (_isLive && _currentNight != null && !_curfewClearedToday)
			{
				Stage.SyncStage(true, _currentNight.Venue, _stageAnchorTile, _currentNight.Phase, _currentNight.ThemeId);
			}
			else
			{
				Stage.SyncStage(false, MasqueradeRules.DefaultVenue, _stageAnchorTile, MasqueradePhase.Closed, "");
			}
		}
		else if (_remoteLive && !_remoteCurfewCleared)
		{
			MasqueradeThemeSpec? matched = MasqueradeRules.FindTheme(_remoteThemeId) ?? MasqueradeRules.FindTheme(_remoteThemeTitle);
			Stage.SyncStage(true, _remoteVenue, _remoteAnchorTile, _remotePhase, matched?.Id ?? _remoteThemeId);
		}
		else
		{
			Stage.SyncStage(false, MasqueradeRules.DefaultVenue, _remoteAnchorTile, MasqueradePhase.Closed, "");
		}
	}

	private void PushHostSnapshot(bool broadcast)
	{
		if (_fashionNet == null || !IsHostAuthority)
		{
			return;
		}
		_fashionNet.UpdateHostSnapshot(ExportToHostSnapshot, broadcast: broadcast);
	}

	private void PersistCurrentNight()
	{
		MasqueradeBook? book = LoadBook();
		if (book == null || _currentNight == null)
		{
			return;
		}
		book.CurrentNight = MasqueradeRules.CloneNight(_currentNight);
		_store()?.MarkDirty(MasqueradeBook.Path);
	}

	private MasqueradeBook? LoadBook() => _store()?.Get(MasqueradeBook.Path, MasqueradeBook.Doc);

	private string EffectivePhase() => IsHostAuthority
		? (_currentNight?.Phase ?? MasqueradePhase.Closed)
		: _remotePhase;

	private string EffectiveThemeTitle()
	{
		if (IsHostAuthority)
		{
			return _currentNight != null && !string.IsNullOrWhiteSpace(_currentNight.ThemeTitle)
				? _currentNight.ThemeTitle
				: MasqueradeRules.GetThemeTitle(_tonightTheme);
		}
		return !string.IsNullOrWhiteSpace(_remoteThemeTitle)
			? _remoteThemeTitle
			: MasqueradeRules.GetThemeTitle(_tonightTheme);
	}

	private Point EffectiveAnchorTile() => IsHostAuthority ? _stageAnchorTile : _remoteAnchorTile;

	private int EffectiveEntrantCount() => IsHostAuthority
		? (_currentNight?.Entries.Count ?? 0)
		: _remoteActors.Count;

	private bool IsCurrentFarmerEntered()
	{
		long id = Game1.player?.UniqueMultiplayerID ?? 0;
		if (id == 0)
		{
			return false;
		}
		if (IsHostAuthority)
		{
			if (_currentNight == null)
			{
				return false;
			}
			for (int i = 0; i < _currentNight.Entries.Count; i++)
			{
				if (_currentNight.Entries[i].IsFarmer && _currentNight.Entries[i].FarmerId == id)
				{
					return true;
				}
			}
			return false;
		}
		for (int i = 0; i < _remoteActors.Count; i++)
		{
			if (_remoteActors[i].IsFarmer && _remoteActors[i].FarmerId == id)
			{
				return true;
			}
		}
		return false;
	}

	private IReadOnlyList<MasqueradeScoreDto> BuildCurrentLeaderboard()
	{
		if (!IsHostAuthority)
		{
			if (_remoteScores.Count == 0)
			{
				return Array.Empty<MasqueradeScoreDto>();
			}
			List<MasqueradeScoreDto> copy = new(_remoteScores);
			copy.Sort((a, b) => a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : b.Score.CompareTo(a.Score));
			return copy;
		}

		if (_currentNight == null || _currentNight.Entries.Count == 0)
		{
			return Array.Empty<MasqueradeScoreDto>();
		}
		List<MasqueradeEntryRecord> ranked = MasqueradeRules.RankEntries(MasqueradeRules.CloneNight(_currentNight).Entries);
		List<MasqueradeScoreDto> list = new(ranked.Count);
		for (int i = 0; i < ranked.Count; i++)
		{
			MasqueradeEntryRecord e = ranked[i];
			list.Add(new MasqueradeScoreDto
			{
				ActorId = e.ActorId,
				DisplayName = e.DisplayName,
				IsFarmer = e.IsFarmer,
				FarmerId = e.FarmerId,
				Score = e.Score,
				Rank = e.Rank,
				JudgeComment = e.JudgeComment
			});
		}
		return list;
	}

	private static bool IsTileInStageArea(Vector2 tile, Point anchor)
		=> tile.X >= anchor.X - 2.3f && tile.X <= anchor.X + 2.3f
		   && tile.Y >= anchor.Y - 1.3f && tile.Y <= anchor.Y + 2.5f;

	private static MasqueradeThemeSpec ResolveNightTheme(MasqueradeNightRecord night)
		=> MasqueradeRules.FindTheme(night.ThemeId) ?? MasqueradeRules.DefaultTheme;

	private static string PickSuggestedHatForGuest(MasqueradeThemeSpec theme, int index)
		=> theme.SuggestedHatIds.Length > 0 ? theme.SuggestedHatIds[index % theme.SuggestedHatIds.Length] : "(H)47";

	private static int FindJudgeIndex(string npcName)
	{
		for (int i = 0; i < MasqueradeRules.JudgeNpcs.Length; i++)
		{
			if (string.Equals(MasqueradeRules.JudgeNpcs[i], npcName, StringComparison.OrdinalIgnoreCase))
			{
				return i;
			}
		}
		return -1;
	}

	private static bool IsJudgeNpc(string npcName) => FindJudgeIndex(npcName) >= 0;

	private bool SafeIsAuctionLive()
	{
		try
		{
			return IsAuctionLiveProvider?.Invoke() == true;
		}
		catch
		{
			return false;
		}
	}

	private bool SafeIsAuctionBlocked()
	{
		try
		{
			return _isAuctionActiveOrTonight();
		}
		catch
		{
			return false;
		}
	}

	private static bool IsFestivalToday()
	{
		try
		{
			return Utility.isFestivalDay() || Game1.isFestival();
		}
		catch
		{
			return false;
		}
	}

	private static int ComputeWorldSeed()
	{
		ulong uid = Game1.uniqueIDForThisGame;
		return unchecked((int)(uid ^ (uid >> 32)));
	}

	private static int ComputeMasqueradeDaySeed(int totalDay) => unchecked(ComputeWorldSeed() * 397 ^ totalDay * 31);

	private static int ComputeNightSeed(MasqueradeNightRecord night) => ComputeMasqueradeDaySeed(night.TotalDay);

	private static NpcFullOutfitVisualSpec ToVisualSpec(string npcName, NpcPickedFullOutfit picked, string? overrideHatId = null) =>
		new(npcName, picked.ShirtId, NullIfBlank(picked.ShirtColorHex), picked.PantsId, NullIfBlank(picked.PantsColorHex), NullIfBlank(overrideHatId ?? picked.HatId));

	private static NpcFullOutfitVisualSpec BuildJudgeMasqueradeOutfit(string judgeName, string themeId, int totalDay, int judgeIndex)
	{
		int seed = unchecked(ComputeMasqueradeDaySeed(totalDay) + (judgeIndex + 1) * 193);
		return ToVisualSpec(judgeName, NpcOutfitCatalog.PickMasqueradeOutfit(judgeName, themeId, fallbackHatId: null, seed));
	}

	private static Dictionary<string, NpcFullOutfitVisualSpec> BuildJudgeMasqueradeOutfits(
		string themeId,
		int totalDay,
		IReadOnlyList<string>? activeJudges)
	{
		Dictionary<string, NpcFullOutfitVisualSpec> map = new(StringComparer.OrdinalIgnoreCase);
		if (activeJudges != null && activeJudges.Count > 0)
		{
			for (int a = 0; a < activeJudges.Count; a++)
			{
				string judge = (activeJudges[a] ?? "").Trim();
				if (judge.Length == 0 || !NpcOutfitCatalog.SupportsFullBodyOutfit(judge)) continue;
				int idx = FindJudgeIndex(judge);
				map[judge] = BuildJudgeMasqueradeOutfit(judge, themeId, totalDay, idx >= 0 ? idx : a);
			}
			return map;
		}
		for (int i = 0; i < MasqueradeRules.JudgeNpcs.Length; i++)
		{
			string judge = MasqueradeRules.JudgeNpcs[i];
			if (NpcOutfitCatalog.SupportsFullBodyOutfit(judge))
			{
				map[judge] = BuildJudgeMasqueradeOutfit(judge, themeId, totalDay, i);
			}
		}
		return map;
	}

	private static Dictionary<string, NpcFullOutfitVisualSpec> BuildRemoteMasqueradeOutfits(
		string themeId,
		IReadOnlyList<MasqueradeActorDto>? actors,
		IReadOnlyList<string>? activeJudges)
	{
		int totalDay = Context.IsWorldReady ? GameState.Today.TotalDays : 1;
		int daySeed = ComputeMasqueradeDaySeed(totalDay);
		Dictionary<string, NpcFullOutfitVisualSpec> outfits = BuildJudgeMasqueradeOutfits(themeId, totalDay, activeJudges);
		if (actors == null) return outfits;
		for (int i = 0; i < actors.Count; i++)
		{
			MasqueradeActorDto actor = actors[i];
			if (actor == null || actor.IsFarmer || !TryExtractNpcName(actor.ActorId, out string npc) || !NpcOutfitCatalog.SupportsFullBodyOutfit(npc))
				continue;
			if (!string.IsNullOrWhiteSpace(actor.ShirtId))
			{
				outfits[npc] = new NpcFullOutfitVisualSpec(npc, actor.ShirtId.Trim(), NullIfBlank(actor.ShirtColorHex), NullIfBlank(actor.PantsId), NullIfBlank(actor.PantsColorHex), NullIfBlank(actor.HatId));
			}
			else
			{
				int seatOrder = actor.QueueOrder > 0 ? actor.QueueOrder : (i + 1);
				outfits[npc] = ToVisualSpec(npc, NpcOutfitCatalog.PickMasqueradeOutfit(npc, themeId, NullIfBlank(actor.HatId), unchecked(daySeed + seatOrder * 31)));
			}
		}
		return outfits;
	}

	private void InvokeVisualOutfits(IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> outfits, bool force = false)
	{
		if (!force && _hasAppliedVisualOutfits && AreOutfitMapsEqual(_lastAppliedVisualOutfits, outfits)) return;
		_lastAppliedVisualOutfits.Clear();
		foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in outfits) _lastAppliedVisualOutfits[kv.Key] = kv.Value;
		_hasAppliedVisualOutfits = true;
		if (ApplyVisualOutfits == null) return;
		try { ApplyVisualOutfits(outfits); }
		catch (Exception ex) { _log.Warn($"应用换装舞会全身换装失败：{ex.Message}"); }
	}

	private static bool AreOutfitMapsEqual(IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> a, IReadOnlyDictionary<string, NpcFullOutfitVisualSpec> b)
	{
		if (a.Count != b.Count) return false;
		foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in a)
		{
			if (!b.TryGetValue(kv.Key, out NpcFullOutfitVisualSpec? other)
				|| !EqualityComparer<NpcFullOutfitVisualSpec>.Default.Equals(kv.Value, other))
				return false;
		}
		return true;
	}

	private void InvokeClearVisualOutfits()
	{
		_lastAppliedVisualOutfits.Clear();
		_hasAppliedVisualOutfits = false;
		try { ClearVisualOutfits?.Invoke(); }
		catch (Exception ex) { _log.Warn($"清理换装舞会全身换装失败：{ex.Message}"); }
	}

	private static bool TryExtractNpcName(string? actorId, out string npcName)
	{
		npcName = "";
		if (string.IsNullOrWhiteSpace(actorId)) return false;
		string trimmed = actorId.Trim();
		if (!trimmed.StartsWith("npc:", StringComparison.OrdinalIgnoreCase)) return false;
		npcName = trimmed.Substring(4).Trim();
		return npcName.Length > 0;
	}

	private static string ResolveLocalizedMasqueradeItemName(string? qualifiedId, string? fallback, bool isShirt, bool isPants)
	{
		if (!string.IsNullOrWhiteSpace(qualifiedId))
		{
			try
			{
				ParsedItemData? data = ItemRegistry.GetData(qualifiedId.Trim());
				if (data != null && !data.IsErrorItem && !string.IsNullOrWhiteSpace(data.DisplayName))
					return TextTools.CleanForGame(data.DisplayName);
			}
			catch { }
		}
		if (!string.IsNullOrWhiteSpace(fallback)) return fallback.Trim();
		return isShirt ? NpcOutfitCatalog.GetDefaultShirtName(qualifiedId)
			: isPants ? NpcOutfitCatalog.GetDefaultPantsName(qualifiedId)
			: NpcWardrobeRules.GetDefaultHatName(qualifiedId);
	}

	private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private string Display(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return "";
		}
		string? resolved = _npcs.Names.Display(npcName.Trim());
		return string.IsNullOrWhiteSpace(resolved) ? npcName.Trim() : resolved!;
	}

	private static string ResolveFarmerName(Farmer? farmer)
		=> !string.IsNullOrWhiteSpace(farmer?.Name) ? farmer!.Name.Trim() : Tr.Get("fashion.masquerade.defaultFarmer", "农夫");

	private static string BuildFarmerOutfitSummary(OutfitSnapshot outfit)
	{
		List<string> bits = new(5);
		if (outfit.IsSwimwear)
		{
			bits.Add(Tr.Get("fashion.masquerade.outfit.swimwear", "泳装"));
		}
		if (!string.IsNullOrWhiteSpace(outfit.HatName))
		{
			bits.Add(outfit.HatName.Trim());
		}
		if (!string.IsNullOrWhiteSpace(outfit.ShirtName))
		{
			string shirt = outfit.ShirtName.Trim();
			bits.Add(string.IsNullOrWhiteSpace(outfit.ShirtColorTag) || shirt.Contains(outfit.ShirtColorTag, StringComparison.OrdinalIgnoreCase)
				? shirt
				: Tr.Get("fashion.masquerade.outfit.colored", "{{color}}色{{item}}", ("color", outfit.ShirtColorTag), ("item", shirt)));
		}
		if (!string.IsNullOrWhiteSpace(outfit.PantsName))
		{
			string pants = outfit.PantsName.Trim();
			bits.Add(string.IsNullOrWhiteSpace(outfit.PantsColorTag) || pants.Contains(outfit.PantsColorTag, StringComparison.OrdinalIgnoreCase)
				? pants
				: Tr.Get("fashion.masquerade.outfit.colored", "{{color}}色{{item}}", ("color", outfit.PantsColorTag), ("item", pants)));
		}
		if (!string.IsNullOrWhiteSpace(outfit.BootsName))
		{
			bits.Add(outfit.BootsName.Trim());
		}
		return bits.Count > 0
			? string.Join(" + ", bits)
			: Tr.Get("fashion.masquerade.defaultOutfit", "日常田园穿搭");
	}
}
