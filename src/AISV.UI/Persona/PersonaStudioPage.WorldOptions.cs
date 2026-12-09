using System;
using System.Collections.Generic;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.UI.Persona;

/// <summary>
/// PersonaStudioPage 的「生活与关系」页签（Tab 2，partial）：
/// 旅居定位、生日季/日、日程模板与说明、6 套礼物偏好包、恋爱开关与成年可恋爱时展开的 6 套婚房/小院、0–2 条初始亲友绑定。
/// </summary>
internal sealed partial class PersonaStudioPage
{
	private readonly record struct BondCandidate(string Id, string Label);

	private static readonly CustomNpcRole[] RoleOrder = { CustomNpcRole.Resident, CustomNpcRole.WeekendVisitor, CustomNpcRole.Adventurer };
	private static readonly string[] RoleFocusNames = { "studio_role_0", "studio_role_1", "studio_role_2" };
	private static readonly string[] GiftPresetFocusNames = { "studio_gift_0", "studio_gift_1", "studio_gift_2", "studio_gift_3", "studio_gift_4", "studio_gift_5" };
	private static readonly string[] BondTargetPrevFocusNames = { "studio_bond_target_prev_0", "studio_bond_target_prev_1" };
	private static readonly string[] BondTargetNextFocusNames = { "studio_bond_target_next_0", "studio_bond_target_next_1" };
	private static readonly string[] BondRelPrevFocusNames = { "studio_bond_rel_prev_0", "studio_bond_rel_prev_1" };
	private static readonly string[] BondRelNextFocusNames = { "studio_bond_rel_next_0", "studio_bond_rel_next_1" };
	private static readonly string[] BondClearFocusNames = { "studio_bond_clear_0", "studio_bond_clear_1" };

	private CustomNpcRole _role = CustomNpcRole.Resident;
	private string _birthSeason = "spring", _spouseRoomStyle = "cozy", _spousePatioStyle = "garden";
	private int _birthDay = 14, _worldOptionsVersion = 1;
	private readonly List<string> _lovedGiftIds = new(CustomNpcStudioRules.MaxGiftIds);
	private readonly List<string> _dislikedGiftIds = new(CustomNpcStudioRules.MaxGiftIds);
	private readonly CustomNpcBondLink?[] _bondSlots = new CustomNpcBondLink?[CustomNpcStudioRules.MaxInitialBonds];

	private readonly Action[] _roleSelectActions = new Action[3], _giftPresetActions = new Action[6];
	private readonly Action[] _bondTargetPrevActions = new Action[2], _bondTargetNextActions = new Action[2];
	private readonly Action[] _bondRelPrevActions = new Action[2], _bondRelNextActions = new Action[2], _bondClearActions = new Action[2];
	private Action _seasonPrevAction = NoOpAction, _seasonNextAction = NoOpAction, _dayPrevAction = NoOpAction, _dayNextAction = NoOpAction;
	private Action _roomPrevAction = NoOpAction, _roomNextAction = NoOpAction, _patioPrevAction = NoOpAction, _patioNextAction = NoOpAction, _clearGiftsAction = NoOpAction;

	private string _worldRoleHeader = "", _worldBirthdayHeader = "", _worldSeasonLabel = "", _worldDayLabel = "";
	private string _worldGiftsHeader = "", _worldGiftsAutoText = "", _worldMarriageHeader = "";
	private string _worldSpouseRoomLabel = "", _worldSpousePatioLabel = "", _worldBondsHeader = "", _worldBondNoneLabel = "", _worldBondRelLabel = "";
	private string[] _roleLabels = Array.Empty<string>(), _seasonLabels = Array.Empty<string>(), _dayLabels = Array.Empty<string>();
	private string[] _roomLabels = Array.Empty<string>(), _patioLabels = Array.Empty<string>(), _relationLabels = Array.Empty<string>(), _bondSlotLabels = Array.Empty<string>();
	private IReadOnlyList<GiftTastePreset> _giftPresets = Array.Empty<GiftTastePreset>();

	private int _roleDescCacheW = -1, _schedCacheW = -1, _giftsCountCache = -1, _bondCandDraftVer = -1;
	private CustomNpcRole _roleDescCacheRole = (CustomNpcRole)(-1);
	private CustomNpcScheduleTemplate _schedCacheTemplate = (CustomNpcScheduleTemplate)(-1);
	private string _schedCacheAge = "", _cachedGiftsStatus = "", _bondCandSelfId = "";
	private LocalizedContentManager.LanguageCode _roleDescCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _schedCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _giftsCountLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _bondCandLang = (LocalizedContentManager.LanguageCode)(-1);
	private List<string> _roleDescLines = new(), _scheduleDescLines = new();
	private readonly List<BondCandidate> _bondCandidates = new(48);

	private void InitWorldOptionsControls()
	{
		for (int i = 0; i < RoleOrder.Length; i++)
		{
			CustomNpcRole role = RoleOrder[i];
			_roleSelectActions[i] = () => { if (_role != role) { _role = role; TouchWorldOptions(); } Game1.playSound("smallSelect"); };
		}
		for (int i = 0; i < _giftPresetActions.Length; i++) { int idx = i; _giftPresetActions[i] = () => ToggleGiftPreset(idx); }
		_seasonPrevAction = () => { _birthSeason = CycleOption(CustomNpcStudioRules.ValidSeasons, _birthSeason, -1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_seasonNextAction = () => { _birthSeason = CycleOption(CustomNpcStudioRules.ValidSeasons, _birthSeason, 1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_dayPrevAction = () => { _birthDay = ((_birthDay - 1 + 27) % 28) + 1; TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_dayNextAction = () => { _birthDay = (_birthDay % 28) + 1; TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_roomPrevAction = () => { _spouseRoomStyle = CycleOption(CustomNpcStudioRules.ValidSpouseRoomStyles, _spouseRoomStyle, -1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_roomNextAction = () => { _spouseRoomStyle = CycleOption(CustomNpcStudioRules.ValidSpouseRoomStyles, _spouseRoomStyle, 1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_patioPrevAction = () => { _spousePatioStyle = CycleOption(CustomNpcStudioRules.ValidSpousePatioStyles, _spousePatioStyle, -1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_patioNextAction = () => { _spousePatioStyle = CycleOption(CustomNpcStudioRules.ValidSpousePatioStyles, _spousePatioStyle, 1); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		_clearGiftsAction = () => { if (_lovedGiftIds.Count == 0) return; _lovedGiftIds.Clear(); TouchWorldOptions(); Game1.playSound("smallSelect"); };
		for (int s = 0; s < CustomNpcStudioRules.MaxInitialBonds; s++)
		{
			int slot = s;
			_bondTargetPrevActions[s] = () => StepBondTarget(slot, -1);
			_bondTargetNextActions[s] = () => StepBondTarget(slot, 1);
			_bondRelPrevActions[s] = () => StepBondRelation(slot, -1);
			_bondRelNextActions[s] = () => StepBondRelation(slot, 1);
			_bondClearActions[s] = () => { if (_bondSlots[slot] == null) return; _bondSlots[slot] = null; TouchWorldOptions(); Game1.playSound("smallSelect"); };
		}
	}

	private void RefreshWorldOptionsLocalizedLabels()
	{
		_worldRoleHeader = Tr.Get("studio.world.roleHeader", "旅居与世界定位");
		_worldBirthdayHeader = Tr.Get("studio.world.birthdayHeader", "生日与日历");
		_worldSeasonLabel = Tr.Get("studio.world.birthSeason", "生日季节");
		_worldDayLabel = Tr.Get("studio.world.birthDay", "生日日期");
		_worldGiftsHeader = Tr.Get("studio.world.giftsHeader", "最爱礼物偏好包");
		_worldGiftsAutoText = Tr.Get("studio.world.giftsAuto", "未手选时将按职业与特质自动匹配最爱礼物");
		_worldMarriageHeader = Tr.Get("studio.world.marriageHeader", "恋爱与婚后布置");
		_worldSpouseRoomLabel = Tr.Get("studio.world.spouseRoom", "配偶房间风格");
		_worldSpousePatioLabel = Tr.Get("studio.world.spousePatio", "户外小院风格");
		_worldBondsHeader = Tr.Get("studio.world.bondsHeader", "初始亲友与宿敌（0–2 位）");
		_worldBondNoneLabel = Tr.Get("studio.world.bondNone", "无");
		_worldBondRelLabel = Tr.Get("studio.world.bondRelation", "关系");

		_roleLabels = new[]
		{
			CustomNpcWorldPackBuilder.RoleTitle(CustomNpcRole.Resident),
			CustomNpcWorldPackBuilder.RoleTitle(CustomNpcRole.WeekendVisitor),
			CustomNpcWorldPackBuilder.RoleTitle(CustomNpcRole.Adventurer)
		};
		_seasonLabels = MapLabels(CustomNpcStudioRules.ValidSeasons, CustomNpcWorldPackBuilder.SeasonTitle);
		_dayLabels = new string[29];
		for (int d = 1; d <= 28; d++) _dayLabels[d] = Tr.Get("studio.world.dayValue", "第 {{d}} 日", ("d", d));
		_roomLabels = MapLabels(CustomNpcStudioRules.ValidSpouseRoomStyles, CustomNpcWorldPackBuilder.SpouseRoomStyleTitle);
		_patioLabels = MapLabels(CustomNpcStudioRules.ValidSpousePatioStyles, CustomNpcWorldPackBuilder.SpousePatioStyleTitle);
		_relationLabels = MapLabels(CustomNpcStudioRules.ValidRelationTypes, CustomNpcWorldPackBuilder.RelationTypeTitle);
		_bondSlotLabels = new string[CustomNpcStudioRules.MaxInitialBonds];
		for (int i = 0; i < _bondSlotLabels.Length; i++) _bondSlotLabels[i] = Tr.Get("studio.world.bondSlot", "关系 {{n}}", ("n", i + 1));
		_giftPresets = CustomNpcWorldPackBuilder.GiftTastePresets;
	}

	private void LoadWorldOptionsFromDraft(CustomNpcDraft d)
	{
		_role = d.Role;
		_birthSeason = d.BirthSeason;
		_birthDay = Math.Clamp(d.BirthDay, 1, 28);
		_spouseRoomStyle = d.SpouseRoomStyle;
		_spousePatioStyle = d.SpousePatioStyle;
		_lovedGiftIds.Clear();
		for (int i = 0; i < d.LovedGiftIds.Count && _lovedGiftIds.Count < CustomNpcStudioRules.MaxGiftIds; i++) _lovedGiftIds.Add(d.LovedGiftIds[i]);
		_dislikedGiftIds.Clear();
		for (int i = 0; i < d.DislikedGiftIds.Count && _dislikedGiftIds.Count < CustomNpcStudioRules.MaxGiftIds; i++) _dislikedGiftIds.Add(d.DislikedGiftIds[i]);
		for (int i = 0; i < _bondSlots.Length; i++)
			_bondSlots[i] = i < d.InitialBonds.Count ? new CustomNpcBondLink { NpcName = d.InitialBonds[i].NpcName, RelationType = d.InitialBonds[i].RelationType } : null;
		_worldOptionsVersion++;
	}

	private void ApplyWorldOptionsToDraft(CustomNpcDraft target)
	{
		target.Role = _role;
		target.BirthSeason = _birthSeason;
		target.BirthDay = Math.Clamp(_birthDay, 1, 28);
		target.SpouseRoomStyle = _spouseRoomStyle;
		target.SpousePatioStyle = _spousePatioStyle;
		target.LovedGiftIds = new List<string>(_lovedGiftIds);
		target.DislikedGiftIds = new List<string>(_dislikedGiftIds);
		target.InitialBonds = new List<CustomNpcBondLink>(CustomNpcStudioRules.MaxInitialBonds);
		for (int i = 0; i < _bondSlots.Length; i++)
		{
			if (_bondSlots[i] is CustomNpcBondLink link && !string.IsNullOrWhiteSpace(link.NpcName))
				target.InitialBonds.Add(new CustomNpcBondLink { NpcName = link.NpcName, RelationType = link.RelationType });
		}
	}

	private void TouchWorldOptions() { _worldOptionsVersion++; _summaryDirty = true; }

	private int DrawWorldOptionsTab(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		y = DrawSectionHeader(b, x, y, w, clip, _worldRoleHeader);
		y = DrawRoleSelector(b, x, y, w, clip, hits);

		y = DrawSectionDivider(b, x, y, w, clip);
		y = DrawSectionHeader(b, x, y, w, clip, _worldBirthdayHeader);
		y = DrawBirthdayRow(b, x, y, w, clip, hits);

		y = DrawSectionDivider(b, x, y, w, clip);
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepSchedule], CustomNpcStudioRules.ScheduleTemplateTitle(_schedule), null, StepSchedule);
		y = DrawScheduleDescriptionBox(b, x, y, w, clip);

		y = DrawSectionDivider(b, x, y, w, clip);
		y = DrawGiftPresetsSection(b, x, y, w, clip, hits);

		y = DrawSectionDivider(b, x, y, w, clip);
		y = DrawMarriageCard(b, x, y, w, clip, hits);

		y = DrawSectionDivider(b, x, y, w, clip);
		y = DrawSectionHeader(b, x, y, w, clip, _worldBondsHeader);
		return DrawInitialBondsSection(b, x, y, w, clip, hits);
	}

	private static int DrawSectionHeader(SpriteBatch b, int x, int y, int w, Rectangle clip, string title)
	{
		int lh = Hearth.LineHeight(0.8f);
		if (y + lh >= clip.Y && y <= clip.Bottom) Hearth.InkBold(b, Hearth.Truncate(title, w, 0.8f), new Vector2(x, y), Hearth.Quill, 0.8f);
		return y + lh + 6;
	}

	private static int DrawSectionDivider(SpriteBatch b, int x, int y, int w, Rectangle clip)
	{
		y += 2;
		if (y + 2 >= clip.Y && y <= clip.Bottom) Hearth.HLine(b, x, y, w, Hearth.Seam, 2);
		return y + 10;
	}

	private int DrawRoleSelector(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		const int pillH = 36, gap = 8;
		int pillW = (w - gap * 2) / 3;
		if (pillW >= 104)
		{
			if (y + pillH >= clip.Y && y <= clip.Bottom)
			{
				for (int i = 0; i < RoleOrder.Length; i++)
				{
					int pw = i == 2 ? w - (pillW + gap) * 2 : pillW;
					DrawSelectablePill(b, new Rectangle(x + i * (pillW + gap), y, pw, pillH), _roleLabels[i], _role == RoleOrder[i], _roleSelectActions[i], RoleFocusNames[i], clip, hits, 0.74f);
				}
			}
			y += pillH + 8;
		}
		else
		{
			int px = x, py = y;
			for (int i = 0; i < RoleOrder.Length; i++)
			{
				int pw = Math.Min(w, Math.Max(100, (int)Hearth.Width(_roleLabels[i], 0.74f) + 24));
				if (px > x && px + pw > x + w) { px = x; py += pillH + 6; }
				Rectangle pill = new Rectangle(px, py, pw, pillH);
				if (pill.Bottom >= clip.Y && pill.Y <= clip.Bottom)
					DrawSelectablePill(b, pill, _roleLabels[i], _role == RoleOrder[i], _roleSelectActions[i], RoleFocusNames[i], clip, hits, 0.74f);
				px += pw + 6;
			}
			y = py + pillH + 8;
		}

		int descW = Math.Max(100, w - 20);
		if (_roleDescCacheW != descW || _roleDescCacheRole != _role || _roleDescCacheLang != _langCache)
		{
			_roleDescCacheW = descW; _roleDescCacheRole = _role; _roleDescCacheLang = _langCache;
			_roleDescLines = Hearth.WrapLines(CustomNpcWorldPackBuilder.RoleDescription(_role), descW, 0.7f);
		}
		return DrawWrappedInfoBox(b, x, y, w, clip, _roleDescLines, Hearth.Parchment, Hearth.Seam, Hearth.QuillSoft, 1) + 10;
	}

	private int DrawBirthdayRow(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		string seasonVal = _seasonLabels[IndexOfListIgnoreCase(CustomNpcStudioRules.ValidSeasons, _birthSeason)];
		string dayVal = _dayLabels[Math.Clamp(_birthDay, 1, 28)];
		if (w >= 460)
		{
			int half = (w - 12) / 2;
			int y1 = DrawCustomStepperRow(b, x, y, half, clip, hits, _worldSeasonLabel, seasonVal, _seasonPrevAction, _seasonNextAction, "studio_season_prev", "studio_season_next", 36, 72, 110);
			int y2 = DrawCustomStepperRow(b, x + half + 12, y, w - half - 12, clip, hits, _worldDayLabel, dayVal, _dayPrevAction, _dayNextAction, "studio_day_prev", "studio_day_next", 36, 72, 110);
			return Math.Max(y1, y2) + 2;
		}
		y = DrawCustomStepperRow(b, x, y, w, clip, hits, _worldSeasonLabel, seasonVal, _seasonPrevAction, _seasonNextAction, "studio_season_prev", "studio_season_next");
		return DrawCustomStepperRow(b, x, y, w, clip, hits, _worldDayLabel, dayVal, _dayPrevAction, _dayNextAction, "studio_day_prev", "studio_day_next") + 2;
	}

	private int DrawScheduleDescriptionBox(SpriteBatch b, int x, int y, int w, Rectangle clip)
	{
		int descW = Math.Max(100, w - 20);
		if (_schedCacheW != descW || _schedCacheTemplate != _schedule || !string.Equals(_schedCacheAge, _appearance.Age, StringComparison.Ordinal) || _schedCacheLang != _langCache)
		{
			_schedCacheW = descW; _schedCacheTemplate = _schedule; _schedCacheAge = _appearance.Age; _schedCacheLang = _langCache;
			_scheduleDescLines = Hearth.WrapLines(CustomNpcStudioRules.ScheduleTemplateDescription(_schedule), descW, 0.7f);
		}
		return DrawWrappedInfoBox(b, x, y, w, clip, _scheduleDescLines, Hearth.Parchment, Hearth.Seam, Hearth.QuillSoft, 1) + 10;
	}

	private static int DrawWrappedInfoBox(SpriteBatch b, int x, int y, int w, Rectangle clip, List<string> lines, Color fill, Color border, Color ink, int thickness)
	{
		int lh = Hearth.LineHeight(0.7f);
		Rectangle box = new Rectangle(x, y, w, Math.Max(34, lines.Count * lh + 12));
		if (box.Bottom >= clip.Y && box.Y <= clip.Bottom)
		{
			Hearth.Bordered(b, box, fill, border, 8, thickness);
			for (int i = 0; i < lines.Count; i++) Hearth.Ink(b, lines[i], new Vector2(box.X + 10, box.Y + 6 + i * lh), ink, 0.7f);
		}
		return box.Bottom;
	}

	private int DrawGiftPresetsSection(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		int hdrH = Math.Max(30, Hearth.LineHeight(0.8f) + 6);
		if (y + hdrH >= clip.Y && y <= clip.Bottom)
		{
			int clearW = _lovedGiftIds.Count > 0 ? Math.Clamp((int)Hearth.Width(_clearPngLabel, 0.68f) + 20, 62, 108) : 0;
			Hearth.InkBold(b, Hearth.Truncate(_worldGiftsHeader, Math.Max(80, w - (clearW > 0 ? clearW + 8 : 0)), 0.8f), new Vector2(x, y + 4), Hearth.Quill, 0.8f);
			if (clearW > 0)
			{
				Rectangle clearBtn = new Rectangle(x + w - clearW, y, clearW, 30);
				Hearth.PressPlate(b, clearBtn, Hearth.Truncate(_clearPngLabel, clearW - 10, 0.68f), hover: Hearth.Hover(clearBtn, clip), scale: 0.68f);
				hits.Add(clearBtn, _clearGiftsAction, clip);
				AddFocus(clearBtn, "studio_gifts_clear");
			}
		}
		y += hdrH + 4;

		int px = x, py = y;
		const int pillH = 34;
		for (int i = 0; i < _giftPresets.Count && i < _giftPresetActions.Length; i++)
		{
			GiftTastePreset preset = _giftPresets[i];
			int pw = Math.Min(w, Math.Max(92, (int)Hearth.Width(preset.Label, 0.72f) + 24));
			if (px > x && px + pw > x + w) { px = x; py += pillH + 6; }
			Rectangle pill = new Rectangle(px, py, pw, pillH);
			if (pill.Bottom >= clip.Y && pill.Y <= clip.Bottom)
				DrawSelectablePill(b, pill, preset.Label, IsGiftPresetActive(preset), _giftPresetActions[i], GiftPresetFocusNames[i], clip, hits, 0.72f);
			px += pw + 6;
		}
		y = py + pillH + 6;

		if (_giftsCountCache != _lovedGiftIds.Count || _giftsCountLang != _langCache)
		{
			_giftsCountCache = _lovedGiftIds.Count; _giftsCountLang = _langCache;
			_cachedGiftsStatus = _lovedGiftIds.Count == 0 ? _worldGiftsAutoText
				: Tr.Get("studio.world.giftsSelected", "已选 {{n}}/{{max}} 件最爱物品（点击偏好包可增减）", ("n", _lovedGiftIds.Count), ("max", CustomNpcStudioRules.MaxGiftIds));
		}
		int noteH = Hearth.LineHeight(0.68f);
		if (y + noteH >= clip.Y && y <= clip.Bottom) Hearth.Ink(b, Hearth.Truncate(_cachedGiftsStatus, w, 0.68f), new Vector2(x, y), Hearth.QuillSoft, 0.68f);
		return y + noteH + 10;
	}

	private int DrawMarriageCard(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		bool isAdult = IsAdultAge(_appearance.Age);
		if (!isAdult) _canRomance = false;
		bool showStyles = isAdult && _canRomance;
		const int pad = 12;
		int innerW = Math.Max(120, w - pad * 2), hdrH = Hearth.LineHeight(0.8f) + 6, lockH = 0;
		if (!isAdult)
		{
			int lockW = Math.Max(100, innerW - 20);
			if (_lockCacheW != lockW || !string.Equals(_lockCacheAge, _appearance.Age, StringComparison.Ordinal) || _lockCacheLang != _langCache)
			{
				_lockCacheW = lockW; _lockCacheAge = _appearance.Age; _lockCacheLang = _langCache;
				_lockLines = Hearth.WrapLines(_childLockMsg, lockW, 0.7f);
			}
			lockH = Math.Max(34, _lockLines.Count * Hearth.LineHeight(0.7f) + 12) + 8;
		}
		Rectangle card = new Rectangle(x, y, w, pad + hdrH + 40 + lockH + (showStyles ? 92 : 0) + pad - 4);
		if (card.Bottom >= clip.Y && card.Y <= clip.Bottom) Hearth.Bordered(b, card, Hearth.Parchment, Hearth.Seam, 8, 1);

		int cx = x + pad, cy = y + pad;
		if (cy + hdrH >= clip.Y && cy <= clip.Bottom) Hearth.InkBold(b, Hearth.Truncate(_worldMarriageHeader, innerW, 0.8f), new Vector2(cx, cy), Hearth.Quill, 0.8f);
		cy += hdrH;

		if (cy + 34 >= clip.Y && cy <= clip.Bottom)
		{
			Rectangle latchRect = new Rectangle(cx + innerW - 74, cy, 74, 34);
			Hearth.InkBold(b, Hearth.Truncate(isAdult ? _romanceLabel : _romanceLockedLabel, Math.Max(90, innerW - 84), 0.74f),
				new Vector2(cx, cy + 6), isAdult ? Hearth.Quill : Hearth.QuillPale, 0.74f);
			Hearth.Latch(b, latchRect, _canRomance && isAdult, disabled: !isAdult);
			if (isAdult) { hits.Add(latchRect, _toggleRomanceAction, clip); AddFocus(latchRect, "studio_romance_latch"); }
		}
		cy += 40;

		if (!isAdult)
		{
			DrawWrappedInfoBox(b, cx, cy, innerW, clip, _lockLines, Hearth.AmberPale, Hearth.Amber, Hearth.Quill, 2);
		}
		else if (showStyles)
		{
			string roomVal = _roomLabels[IndexOfListIgnoreCase(CustomNpcStudioRules.ValidSpouseRoomStyles, _spouseRoomStyle)];
			string patioVal = _patioLabels[IndexOfListIgnoreCase(CustomNpcStudioRules.ValidSpousePatioStyles, _spousePatioStyle)];
			cy = DrawCustomStepperRow(b, cx, cy, innerW, clip, hits, _worldSpouseRoomLabel, roomVal, _roomPrevAction, _roomNextAction, "studio_room_prev", "studio_room_next");
			DrawCustomStepperRow(b, cx, cy, innerW, clip, hits, _worldSpousePatioLabel, patioVal, _patioPrevAction, _patioNextAction, "studio_patio_prev", "studio_patio_next");
		}
		return card.Bottom + 10;
	}

	private int DrawInitialBondsSection(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		EnsureBondCandidates();
		for (int s = 0; s < _bondSlots.Length; s++)
		{
			CustomNpcBondLink? link = _bondSlots[s];
			bool hasTarget = link != null && !string.IsNullOrWhiteSpace(link.NpcName);
			string targetText = hasTarget ? ResolveBondDisplayLabel(link!.NpcName) : _worldBondNoneLabel;
			bool twoRows = hasTarget && w < 520;
			Rectangle card = new Rectangle(x, y, w, twoRows ? 96 : 54);
			if (card.Bottom >= clip.Y && card.Y <= clip.Bottom)
			{
				Hearth.Bordered(b, card, Hearth.Parchment, Hearth.Seam, 8, 1);
				int ix = card.X + 10, iy = card.Y + 8, iw = card.Width - 20;
				if (!hasTarget)
				{
					DrawCustomStepperRow(b, ix, iy, iw, clip, hits, _bondSlotLabels[s], targetText,
						_bondTargetPrevActions[s], _bondTargetNextActions[s], BondTargetPrevFocusNames[s], BondTargetNextFocusNames[s], 26, 62, 110);
				}
				else
				{
					int clearW = Math.Clamp((int)Hearth.Width(_clearPngLabel, 0.7f) + 18, 58, 90);
					int relIdx = IndexOfListIgnoreCase(CustomNpcStudioRules.ValidRelationTypes, link!.RelationType);
					if (!twoRows)
					{
						int relW = Math.Clamp((iw - clearW - 14) * 42 / 100, 152, 210);
						int targetW = Math.Max(160, iw - clearW - relW - 14);
						DrawCustomStepperRow(b, ix, iy, targetW, clip, hits, _bondSlotLabels[s], targetText,
							_bondTargetPrevActions[s], _bondTargetNextActions[s], BondTargetPrevFocusNames[s], BondTargetNextFocusNames[s], 28, 56, 86);
						DrawCompactStepper(b, ix + targetW + 6, iy + 2, relW, clip, hits, _relationLabels[relIdx],
							_bondRelPrevActions[s], _bondRelNextActions[s], BondRelPrevFocusNames[s], BondRelNextFocusNames[s]);
					}
					else
					{
						DrawCustomStepperRow(b, ix, iy, iw, clip, hits, _bondSlotLabels[s], targetText,
							_bondTargetPrevActions[s], _bondTargetNextActions[s], BondTargetPrevFocusNames[s], BondTargetNextFocusNames[s], 28, 60, 96);
						DrawCustomStepperRow(b, ix, iy + 44, Math.Max(140, iw - clearW - 8), clip, hits, _worldBondRelLabel, _relationLabels[relIdx],
							_bondRelPrevActions[s], _bondRelNextActions[s], BondRelPrevFocusNames[s], BondRelNextFocusNames[s], 28, 52, 86);
					}
					Rectangle clearBtn = new Rectangle(card.Right - 10 - clearW, (twoRows ? iy + 44 : iy) + 2, clearW, 34);
					Hearth.PressPlate(b, clearBtn, Hearth.Truncate(_clearPngLabel, clearW - 8, 0.7f), hover: Hearth.Hover(clearBtn, clip), scale: 0.7f);
					hits.Add(clearBtn, _bondClearActions[s], clip);
					AddFocus(clearBtn, BondClearFocusNames[s]);
				}
			}
			y = card.Bottom + 8;
		}
		return y + 4;
	}

	private void DrawCompactStepper(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits,
		string value, Action onPrev, Action onNext, string prevFocus, string nextFocus)
	{
		const int btnW = 34, h = 34;
		Rectangle prevBtn = new Rectangle(x, y, btnW, h), nextBtn = new Rectangle(x + w - btnW, y, btnW, h);
		Rectangle valBox = new Rectangle(prevBtn.Right + 4, y, Math.Max(40, nextBtn.X - prevBtn.Right - 8), h);
		DrawChevronButton(b, prevBtn, left: true, hover: Hearth.Hover(prevBtn, clip));
		hits.Add(prevBtn, onPrev, clip);
		AddFocus(prevBtn, prevFocus);
		Hearth.Bordered(b, valBox, Hearth.Slip, Hearth.Seam, 6, 1);
		Hearth.InkMiddle(b, Hearth.Truncate(value, valBox.Width - 8, 0.72f), valBox, Hearth.Quill, 0.72f);
		DrawChevronButton(b, nextBtn, left: false, hover: Hearth.Hover(nextBtn, clip));
		hits.Add(nextBtn, onNext, clip);
		AddFocus(nextBtn, nextFocus);
	}

	private bool IsGiftPresetActive(GiftTastePreset preset)
	{
		if (preset.LovedIds.Count == 0 || _lovedGiftIds.Count < preset.LovedIds.Count) return false;
		for (int i = 0; i < preset.LovedIds.Count; i++) if (!ContainsIgnoreCase(_lovedGiftIds, preset.LovedIds[i])) return false;
		return true;
	}

	private void ToggleGiftPreset(int index)
	{
		if (index < 0 || index >= _giftPresets.Count) return;
		GiftTastePreset preset = _giftPresets[index];
		if (IsGiftPresetActive(preset))
		{
			for (int i = 0; i < preset.LovedIds.Count; i++) RemoveIgnoreCase(_lovedGiftIds, preset.LovedIds[i]);
			TouchWorldOptions(); Game1.playSound("smallSelect"); return;
		}
		int missing = 0;
		for (int i = 0; i < preset.LovedIds.Count; i++) if (!ContainsIgnoreCase(_lovedGiftIds, preset.LovedIds[i])) missing++;
		if (_lovedGiftIds.Count + missing > CustomNpcStudioRules.MaxGiftIds)
		{
			Game1.playSound("cancel");
			SetStatus(Tr.Get("studio.world.giftsMaxErr", "最多选择 {{max}} 件最爱物品，请先取消一套偏好包。", ("max", CustomNpcStudioRules.MaxGiftIds)), true);
			return;
		}
		for (int i = 0; i < preset.LovedIds.Count; i++)
		{
			string id = preset.LovedIds[i];
			if (!ContainsIgnoreCase(_lovedGiftIds, id)) { _lovedGiftIds.Add(id); RemoveIgnoreCase(_dislikedGiftIds, id); }
		}
		TouchWorldOptions();
		Game1.playSound("coin");
	}

	private void EnsureBondCandidates()
	{
		string selfId = _cachedSanitizedId;
		if (_bondCandDraftVer == _savedDraftsVersion && string.Equals(_bondCandSelfId, selfId, StringComparison.OrdinalIgnoreCase) && _bondCandLang == _langCache && _bondCandidates.Count > 0) return;
		_bondCandDraftVer = _savedDraftsVersion; _bondCandSelfId = selfId; _bondCandLang = _langCache;
		_bondCandidates.Clear();
		_bondCandidates.Add(new BondCandidate("", _worldBondNoneLabel));

		HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { selfId };
		if (!string.IsNullOrWhiteSpace(_editingOriginalNpcId)) seen.Add(_editingOriginalNpcId);
		List<BondCandidate> temp = new(48);
		foreach (string vanilla in BuiltInPersonas.VanillaNames)
		{
			if (!IsBondableVanillaNpc(vanilla) || !seen.Add(vanilla)) continue;
			temp.Add(new BondCandidate(vanilla, Ctx.Display(vanilla)));
		}
		for (int i = 0; i < _savedDrafts.Count; i++)
		{
			CustomNpcDraft d = _savedDrafts[i];
			if (!string.IsNullOrWhiteSpace(d.NpcId) && seen.Add(d.NpcId))
				temp.Add(new BondCandidate(d.NpcId, string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName));
		}
		temp.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.CurrentCultureIgnoreCase));
		for (int i = 0; i < temp.Count; i++) _bondCandidates.Add(temp[i]);
	}

	private static bool IsBondableVanillaNpc(string npcName)
	{
		if (Game1.characterData != null)
		{
			return Game1.characterData.TryGetValue(npcName, out CharacterData? cd)
				&& cd != null
				&& !string.Equals(cd.CanSocialize, "FALSE", StringComparison.OrdinalIgnoreCase)
				&& cd.SocialTab != SocialTabBehavior.HiddenAlways;
		}
		return Game1.getCharacterFromName(npcName) is { CanSocialize: true };
	}

	private string ResolveBondDisplayLabel(string npcId)
	{
		for (int i = 0; i < _bondCandidates.Count; i++)
			if (string.Equals(_bondCandidates[i].Id, npcId, StringComparison.OrdinalIgnoreCase)) return _bondCandidates[i].Label;
		return Ctx.Display(npcId);
	}

	private void StepBondTarget(int slot, int dir)
	{
		EnsureBondCandidates();
		if (_bondCandidates.Count <= 1) return;
		string currentId = _bondSlots[slot]?.NpcName ?? "", otherId = _bondSlots[slot == 0 ? 1 : 0]?.NpcName ?? "";
		int idx = 0;
		for (int i = 0; i < _bondCandidates.Count; i++)
			if (string.Equals(_bondCandidates[i].Id, currentId, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
		for (int step = 0; step < _bondCandidates.Count; step++)
		{
			idx = (idx + _bondCandidates.Count + dir) % _bondCandidates.Count;
			string candId = _bondCandidates[idx].Id;
			if (candId.Length == 0 || !string.Equals(candId, otherId, StringComparison.OrdinalIgnoreCase))
			{
				_bondSlots[slot] = candId.Length == 0 ? null : new CustomNpcBondLink { NpcName = candId, RelationType = _bondSlots[slot]?.RelationType ?? "Friend" };
				TouchWorldOptions(); Game1.playSound("smallSelect"); return;
			}
		}
	}

	private void StepBondRelation(int slot, int dir)
	{
		if (_bondSlots[slot] is not CustomNpcBondLink link) return;
		link.RelationType = CycleOption(CustomNpcStudioRules.ValidRelationTypes, link.RelationType, dir);
		TouchWorldOptions();
		Game1.playSound("smallSelect");
	}

	private static string CycleOption(IReadOnlyList<string> list, string current, int dir) =>
		list[(IndexOfListIgnoreCase(list, current) + list.Count + dir) % list.Count];

	private static string[] MapLabels(IReadOnlyList<string> keys, Func<string, string> labelOf)
	{
		string[] arr = new string[keys.Count];
		for (int i = 0; i < keys.Count; i++) arr[i] = labelOf(keys[i]);
		return arr;
	}

	private static int IndexOfListIgnoreCase(IReadOnlyList<string> list, string? value)
	{
		for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return i;
		return 0;
	}

	private static void RemoveIgnoreCase(List<string> list, string item)
	{
		for (int i = list.Count - 1; i >= 0; i--) if (string.Equals(list[i], item, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
	}
}
