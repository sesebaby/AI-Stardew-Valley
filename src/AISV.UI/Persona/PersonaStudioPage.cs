using System;
using System.Collections.Generic;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Persona;
using AISV.UI.Dialogue;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Persona;

/// <summary>
/// 自定义 NPC 角色工坊：顶部常驻角色库/新建/分享码导入工具条，左侧实时行走图/四宫格立绘预览与导出（身份证 PNG / Content Patcher 内容包），
/// 右侧四子页签（外观 / 人设 / 生活与关系 / 试聊），全程 Warm Hearth 暖炉木屋配色，零每帧堆分配。
/// </summary>
internal sealed partial class PersonaStudioPage : ShellPage, IDisposable
{
	public enum StudioTab { Appearance = 0, Persona = 1, World = 2, Trial = 3 }

	private sealed record TrialBubble(bool Mine, string Text, string Tag, bool Failed);
	private sealed record CachedBubble(bool Mine, string Tag, bool Failed, List<string> Lines, int BoxW, int BoxH);

	private static readonly string[] GenderKeys = { "Female", "Male", "Undefined" };
	private static readonly string[] AgeKeys = { "Adult", "Teen", "Child" };
	private static readonly string[] NarrowTabFocusNames = { "studio_narrow_tab_0", "studio_narrow_tab_1", "studio_narrow_tab_2", "studio_narrow_tab_3" };
	private static readonly string[] RightTabFocusNames = { "studio_tab_0", "studio_tab_1", "studio_tab_2", "studio_tab_3" };
	private static readonly string[] ExprFocusNames = { "studio_expr_0", "studio_expr_1", "studio_expr_2", "studio_expr_3" };
	private static readonly string[] StepperPrevFocusNames =
	{
		"studio_prev_gender", "studio_prev_age", "studio_prev_skin", "studio_prev_hair", "studio_prev_shirt",
		"studio_prev_pants", "studio_prev_accessory", "studio_prev_portraitMode", "studio_prev_portraitTemplate", "studio_prev_schedule"
	};
	private static readonly string[] StepperNextFocusNames =
	{
		"studio_next_gender", "studio_next_age", "studio_next_skin", "studio_next_hair", "studio_next_shirt",
		"studio_next_pants", "studio_next_accessory", "studio_next_portraitMode", "studio_next_portraitTemplate", "studio_next_schedule"
	};
	private static readonly string[] TraitFocusNames = BuildIndexedNames("studio_trait_", 32);
	private static readonly Action NoOpAction = static () => { };
	private static readonly CustomNpcScheduleTemplate[] ScheduleOrder =
	{
		CustomNpcScheduleTemplate.TownWalker, CustomNpcScheduleTemplate.Shopkeeper,
		CustomNpcScheduleTemplate.ForestScholar, CustomNpcScheduleTemplate.SaloonMusician,
		CustomNpcScheduleTemplate.HarborAngler
	};

	private readonly FieldSet _appearFields = new(), _personaFields = new(), _trialFields = new();
	private readonly TextArea _spritePngInput, _portraitPngInput, _displayNameInput, _npcIdInput, _occupationInput, _catchphraseInput;
	private readonly TextArea _personalityInput, _loreInput, _speechInput, _likesInput, _dislikesInput, _trialInput;
	private readonly Scroller _leftScroll = new(), _rightScroll = new(), _trialScroll = new();
	private readonly List<string> _selectedTraits = new(3);
	private readonly List<TrialBubble> _trialHistory = new(16);
	private readonly List<CachedBubble> _trialBubbleCache = new(16);
	private readonly List<ClickableComponent> _focusTargets = new(48), _focusPool = new(64);
	private int _focusPoolCursor, _focusIdSeq;

	private readonly Action[] _rightTabActions = new Action[4], _exprActions = new Action[4];
	private readonly Action[] _stepperPrevActions = new Action[TotalStepperCount], _stepperNextActions = new Action[TotalStepperCount];
	private readonly List<Action> _traitActions = new(16);
	private readonly Dictionary<TextArea, Action> _fieldFocusActions = new(12);
	private readonly Action _dirPrevAction, _dirNextAction, _animToggleAction, _exportIdAction, _saveCpAction;
	private readonly Action _loadSpriteAction, _clearSpriteAction, _loadPortraitAction, _clearPortraitAction;
	private readonly Action _newDraftAction, _cycleJobAction, _toggleRomanceAction, _toggleNarrowPreviewAction;
	private readonly Action _probe1Action, _probe2Action, _trialSendAction, _closeModalAction, _copyModalAction;
	private GraphicsDevice? _currentGd;
	private TextBox? _padTextBox;
	private TextArea? _padTextTarget;

	private CustomNpcAppearance _appearance = new();
	private CustomNpcScheduleTemplate _schedule = CustomNpcScheduleTemplate.TownWalker, _sumSchedule = (CustomNpcScheduleTemplate)(-1);
	private bool _canRomance = true, _narrowPreview, _animPlaying = true, _hasSpriteBakeKey, _hasPortraitBakeKey, _artDirty = true, _summaryDirty = true, _sumRomance, _trialWaiting, _statusError;
	private string _homeRegion = "Town", _appliedSpritePath = "", _appliedPortraitPath = "", _sumAge = "", _lockCacheAge = "", _toolbarRosterName = "", _statusMsg = "";
	private StudioTab _activeTab = StudioTab.Appearance;
	private int _walkDir, _walkFrame, _walkTickCounter, _portraitExpr, _traitsVersion = 1, _sumTraitsVer = -1, _sumWorldVer = -1;
	private int _lockCacheW = -1, _toolbarRosterCount = -1, _traitsHeaderCacheCount = -1, _savedDraftsVersion, _draftIndex = -1, _occupationCycleIdx = -1, _trialBubbleCount = -1, _trialBubbleW = -1, _statusUntilTick;
	private Texture2D? _spriteSheet, _portraitSheet;
	private SpriteBakeKey _spriteBakeKey, _sumSpriteSig;
	private PortraitBakeKey _portraitBakeKey, _sumPortraitSig;
	private readonly string[] _sumTexts = { "", "", "", "", "", "", "", "", "" };
	private readonly TextArea[] _sumAreas;
	private LocalizedContentManager.LanguageCode _sumLang = (LocalizedContentManager.LanguageCode)(-1), _lockCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _toolbarRosterLang = (LocalizedContentManager.LanguageCode)(-1), _traitsHeaderCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _langCache = (LocalizedContentManager.LanguageCode)(-1), _trialBubbleLang = (LocalizedContentManager.LanguageCode)(-1);

	private string _cachedShareCode = "", _cachedSharePreview = "", _cachedShownName = "", _cachedIdJob = "", _cachedCatchLine = "", _cachedNpcIdFieldLabel = "";
	private string _cachedSanitizedId = CustomNpcStudioRules.DefaultNpcId, _cachedToolbarRosterWide = "", _cachedToolbarRosterShort = "", _cachedTraitsHeader = "";
	private List<string> _lockLines = new();
	private string[] _tabLabels = Array.Empty<string>(), _exprLabels = Array.Empty<string>(), _dirLabels = Array.Empty<string>();
	private string[] _genderLabels = Array.Empty<string>(), _ageLabels = Array.Empty<string>(), _stepperLabels = Array.Empty<string>(), _personaLabels = Array.Empty<string>();
	private IReadOnlyList<string> _traitPresets = Array.Empty<string>(), _occupationPresets = Array.Empty<string>();
	private string _previewShortLabel = "", _editShortLabel = "", _playLabel = "", _pauseLabel = "", _exportIdLabel = "", _savePackLabel = "";
	private string _toolbarNewLabel = "", _toolbarImportLabel = "", _childLockMsg = "", _customPngHeader = "", _customSpriteLabel = "", _customPortraitLabel = "";
	private string _loadPngLabel = "", _clearPngLabel = "", _cycleJobLabel = "", _romanceLabel = "", _romanceLockedLabel = "", _trialSendLabel = "";
	private string _probe1Label = "", _probe1Prompt = "", _probe2Label = "", _probe2Prompt = "";
	private string _trialEmptyText = "", _trialEmptyHint = "", _trialWaitText = "", _modalTitle = "", _modalCopyLabel = "", _modalCloseLabel = "";
	private IReadOnlyList<CustomNpcDraft> _savedDrafts = Array.Empty<CustomNpcDraft>();
	private string? _editingOriginalNpcId;
	private IdCardExportResult? _idCardModal;
	private Rectangle _leftView, _rightView, _trialView;

	public PersonaStudioPage(ShellContext ctx, CustomNpcDraft? initialDraft = null) : base(ctx)
	{
		_spritePngInput = _appearFields.Add(260, Tr.Get("studio.customSpritePh", "可选：64x128 行走图 PNG 本地路径"), singleLine: true);
		_portraitPngInput = _appearFields.Add(260, Tr.Get("studio.customPortraitPh", "可选：128x128 立绘 PNG 本地路径"), singleLine: true);
		_displayNameInput = _personaFields.Add(40, Tr.Get("studio.namePh", "例如：林小满"), singleLine: true);
		_npcIdInput = _personaFields.Add(32, Tr.Get("studio.idPh", "例如：AISV_Xiaoman"), singleLine: true);
		_occupationInput = _personaFields.Add(48, Tr.Get("studio.jobPh", "例如：草药与植物学者"), singleLine: true);
		_catchphraseInput = _personaFields.Add(60, Tr.Get("studio.catchPh", "例如：风里都有薄荷味呢。"), singleLine: true);
		_personalityInput = _personaFields.Add(400, Tr.Get("studio.personalityPh", "描述性格、习惯、在意的事（留空则按特质自动合成）"));
		_loreInput = _personaFields.Add(500, Tr.Get("studio.lorePh", "来到鹈鹕镇的缘由、过往故事……"));
		_speechInput = _personaFields.Add(160, Tr.Get("studio.speechPh", "语气温柔、喜欢用反问句……"), singleLine: true);
		_likesInput = _personaFields.Add(160, Tr.Get("studio.likesPh", "例如：野山葵、咖啡、雨天"), singleLine: true);
		_dislikesInput = _personaFields.Add(160, Tr.Get("studio.dislikesPh", "例如：Joja 可乐、吵闹"), singleLine: true);
		_trialInput = _trialFields.Add(200, Tr.Get("studio.trialPh", "输入想对 TA 说的话，试试语气……"), singleLine: true);
		_importCodeInput = _importFields.Add(8192, Tr.Get("studio.import.ph", "粘贴 AISV1:... 分享码"), singleLine: false);
		_sumAreas = new[] { _npcIdInput, _displayNameInput, _occupationInput, _catchphraseInput, _personalityInput, _loreInput, _speechInput, _likesInput, _dislikesInput };
		foreach (TextArea ta in new[] { _spritePngInput, _portraitPngInput }) _fieldFocusActions[ta] = () => _appearFields.Focus(ta);
		foreach (TextArea ta in _sumAreas) _fieldFocusActions[ta] = () => _personaFields.Focus(ta);
		_fieldFocusActions[_trialInput] = () => _trialFields.Focus(_trialInput);

		for (int i = 0; i < 4; i++)
		{
			int idx = i;
			_rightTabActions[i] = () => { SelectTab((StudioTab)idx); Game1.playSound("smallSelect"); };
			_exprActions[i] = () => { _portraitExpr = idx; Game1.playSound("smallSelect"); };
		}
		for (int i = 0; i < TotalStepperCount; i++)
		{
			int idx = i;
			_stepperPrevActions[i] = () => StepField(idx, -1);
			_stepperNextActions[i] = () => StepField(idx, 1);
		}
		InitAppearanceControls();
		InitWorldOptionsControls();
		InitRosterControls();
		_dirPrevAction = () => { _walkDir = (_walkDir + 3) & 3; Game1.playSound("smallSelect"); };
		_dirNextAction = () => { _walkDir = (_walkDir + 1) & 3; Game1.playSound("smallSelect"); };
		_animToggleAction = () => { _animPlaying = !_animPlaying; Game1.playSound("smallSelect"); };
		_exportIdAction = () => TriggerExportIdCard();
		_saveCpAction = () => TriggerSaveCpPack();
		_loadSpriteAction = () => { GraphicsDevice? gd = Game1.graphics?.GraphicsDevice ?? _currentGd; if (gd != null) ApplyCustomPng(true, gd); };
		_clearSpriteAction = () => ClearCustomPng(true);
		_loadPortraitAction = () => { GraphicsDevice? gd = Game1.graphics?.GraphicsDevice ?? _currentGd; if (gd != null) ApplyCustomPng(false, gd); };
		_clearPortraitAction = () => ClearCustomPng(false);
		_newDraftAction = StartNewDraft;
		_toggleNarrowPreviewAction = () => { BlurAllInputs(); _narrowPreview = !_narrowPreview; Game1.playSound("smallSelect"); };
		_cycleJobAction = CycleOccupationPreset;
		_toggleRomanceAction = () => { _canRomance = !_canRomance; TouchWorldOptions(); Game1.playSound("drumkit6"); };
		_probe1Action = () => SendTrialMessage(_probe1Prompt, _probe1Label);
		_probe2Action = () => SendTrialMessage(_probe2Prompt, _probe2Label);
		_trialSendAction = SendTrialInput;
		_closeModalAction = CloseIdCardModal;
		_copyModalAction = () =>
		{
			if (_idCardModal == null) return;
			bool ok = DesktopClipboard.SetText(_idCardModal.ShareCode);
			Game1.playSound(ok ? "coin" : "cancel");
			SetStatus(ok ? Tr.Get("studio.ok.codeCopied", "已复制 AISV1 分享码到剪贴板。") : Tr.Get("studio.err.clipboard", "剪贴板不可用。"), !ok);
		};

		RefreshSavedDrafts();
		if (initialDraft != null)
		{
			LoadDraft(initialDraft);
			int matchIdx = FindSavedDraftIndex(initialDraft.NpcId);
			if (matchIdx >= 0) { _draftIndex = matchIdx; _editingOriginalNpcId = _savedDrafts[matchIdx].NpcId; }
		}
		else if (_savedDrafts.Count > 0)
		{
			LoadExistingDraft(_savedDrafts[0], 0);
		}
		else
		{
			LoadDraft(CreateStarterDraft());
		}
	}

	public override string Title => Tr.Get("studio.title", "可视化捏人工作台");
	public override bool CapturesKeys => (_importModalOpen && _importFields.Typing) || (!ModalActive && ActiveFields().Typing);
	public StudioTab ActiveTab => _activeTab;
	public bool IsIdCardModalOpen => _idCardModal != null;
	internal override bool ModalActive => _idCardModal != null || _rosterModalOpen || _importModalOpen || !string.IsNullOrEmpty(_deleteConfirmNpcId);
	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;
	public List<ClickableComponent> AllClickableComponents => _focusTargets;

	public void SelectTab(StudioTab tab)
	{
		if (_activeTab != tab || _narrowPreview)
		{
			BlurAllInputs();
			_activeTab = tab;
			_narrowPreview = false;
			_rightScroll.Reset();
		}
	}

	public void CloseIdCardModal()
	{
		if (_idCardModal != null)
		{
			_idCardModal = null;
			Game1.playSound("smallDeSelect");
		}
	}

	public void RebuildFocusChain()
	{
		int count = _focusTargets.Count;
		if (count == 0) return;
		if ((_idCardModal != null || !string.IsNullOrEmpty(_deleteConfirmNpcId)) && count == 2)
		{
			ClickableComponent copyBtn = _focusTargets[0];
			ClickableComponent closeBtn = _focusTargets[1];
			copyBtn.leftNeighborID = copyBtn.upNeighborID = copyBtn.downNeighborID = -1;
			copyBtn.rightNeighborID = closeBtn.myID;
			closeBtn.rightNeighborID = closeBtn.upNeighborID = closeBtn.downNeighborID = -1;
			closeBtn.leftNeighborID = copyBtn.myID;
			return;
		}
		int defaultUp = ModalActive ? -1 : ClickableComponent.SNAP_AUTOMATIC;
		for (int i = 0; i < count; i++)
		{
			ClickableComponent a = _focusTargets[i];
			int ax = a.bounds.Center.X, ay = a.bounds.Center.Y;
			int bestLeft = -1, bestRight = -1, bestUp = defaultUp, bestDown = -1;
			int bestLeftScore = int.MaxValue, bestRightScore = int.MaxValue, bestUpScore = int.MaxValue, bestDownScore = int.MaxValue;
			for (int j = 0; j < count; j++)
			{
				if (i == j) continue;
				ClickableComponent b = _focusTargets[j];
				int bx = b.bounds.Center.X, by = b.bounds.Center.Y;
				int dx = bx - ax, dy = by - ay;
				int adx = Math.Abs(dx), ady = Math.Abs(dy);
				bool overlapY = b.bounds.Top < a.bounds.Bottom && b.bounds.Bottom > a.bounds.Top;
				bool overlapX = b.bounds.Left < a.bounds.Right && b.bounds.Right > a.bounds.Left;

				if (dx < -4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestLeftScore) { bestLeftScore = score; bestLeft = b.myID; }
				}
				if (dx > 4 && (overlapY || adx >= ady))
				{
					int score = adx + (overlapY ? ady : ady * 4);
					if (score < bestRightScore) { bestRightScore = score; bestRight = b.myID; }
				}
				if (dy < -4 && (overlapX || ady >= adx / 2))
				{
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestUpScore) { bestUpScore = score; bestUp = b.myID; }
				}
				if (dy > 4 && (overlapX || ady >= adx / 2))
				{
					int score = ady + (overlapX ? adx / 2 : adx * 2);
					if (score < bestDownScore) { bestDownScore = score; bestDown = b.myID; }
				}
			}
			a.leftNeighborID = bestLeft;
			a.rightNeighborID = bestRight;
			a.upNeighborID = bestUp;
			a.downNeighborID = bestDown;
		}
	}

	internal override bool OnGamepadButton(Buttons b)
	{
		if (Game1.textEntry != null || !Game1.options.gamepadControls) return false;
		if (_importModalOpen)
		{
			if (b == Buttons.A && _importCodeInput.Bounds.Contains(Game1.getMouseX(), Game1.getMouseY()))
			{
				OpenTextEntry(_importCodeInput, _importInputLabel, _importFields);
				return true;
			}
			return false;
		}
		if (ModalActive || _narrowPreview) return false;
		if (TryHandleAppearanceGamepadSlider(b)) return true;
		if (b != Buttons.A) return false;
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		if (_activeTab == StudioTab.Appearance)
		{
			if (_spritePngInput.Bounds.Contains(mx, my)) { OpenTextEntry(_spritePngInput, _customSpriteLabel, _appearFields); return true; }
			if (_portraitPngInput.Bounds.Contains(mx, my)) { OpenTextEntry(_portraitPngInput, _customPortraitLabel, _appearFields); return true; }
		}
		else if (_activeTab == StudioTab.Persona)
		{
			string[] titles = { _cachedNpcIdFieldLabel, _personaLabels[0], _personaLabels[1], _personaLabels[2], _personaLabels[3], _personaLabels[4], _personaLabels[5], _personaLabels[6], _personaLabels[7] };
			for (int i = 0; i < _sumAreas.Length; i++)
			{
				if (_sumAreas[i].Bounds.Contains(mx, my)) { OpenTextEntry(_sumAreas[i], titles[i], _personaFields); return true; }
			}
		}
		else if (_activeTab == StudioTab.Trial && _trialInput.Bounds.Contains(mx, my))
		{
			OpenTextEntry(_trialInput, _trialSendLabel, _trialFields);
			return true;
		}
		return false;
	}

	private void OpenTextEntry(TextArea target, string title, FieldSet owner)
	{
		if (Game1.textEntry != null) return;
		owner.Focus(target);
		Texture2D? boxTex = null;
		try { boxTex = Game1.content?.Load<Texture2D>("LooseSprites\\textBox"); } catch { }
		TextBox tb = new TextBox(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = target.Bounds.X, Y = target.Bounds.Y, Width = Math.Clamp(target.Bounds.Width, 240, 640), Height = 48,
			textLimit = target.MaxChars, limitWidth = false, TitleText = title, Text = target.Text
		};
		tb.OnEnterPressed += sender => { if (sender != null) target.Text = sender.Text ?? ""; ClosePadTextEntry(); };
		_padTextBox = tb; _padTextTarget = target; tb.Selected = true;
		Game1.showTextEntry(tb);
	}

	private void ClosePadTextEntry()
	{
		if (_padTextBox != null && _padTextTarget != null)
		{
			_padTextTarget.Text = _padTextBox.Text ?? "";
			_padTextBox.Selected = false;
		}
		_padTextBox = null;
		_padTextTarget = null;
	}

	private void StepField(int fieldIdx, int dir)
	{
		if (fieldIdx == StepSchedule)
		{
			_schedule = ScheduleOrder[(Math.Max(0, Array.IndexOf(ScheduleOrder, _schedule)) + ScheduleOrder.Length + dir) % ScheduleOrder.Length];
			_summaryDirty = true;
		}
		else
		{
			StepAppearanceField(fieldIdx, dir);
		}
		Game1.playSound("smallSelect");
	}

	public void LoadDraft(CustomNpcDraft draft)
	{
		CancelSliderDrag();
		CustomNpcDraft d = CustomNpcStudioRules.NormalizeDraft(draft);
		_appearance = CloneAppearance(d.Appearance, d.Appearance.CustomSpritePngPath, d.Appearance.CustomPortraitPngPath);
		SyncAllHsvPickersFromAppearance();
		_appliedSpritePath = _appearance.CustomSpritePngPath;
		_appliedPortraitPath = _appearance.CustomPortraitPngPath;
		_spritePngInput.Text = _appliedSpritePath; _portraitPngInput.Text = _appliedPortraitPath;
		_displayNameInput.Text = d.DisplayName; _npcIdInput.Text = d.NpcId; _occupationInput.Text = d.Occupation;
		_catchphraseInput.Text = d.Catchphrase; _personalityInput.Text = d.Personality; _loreInput.Text = d.Lore;
		_speechInput.Text = d.SpeechStyle; _likesInput.Text = d.Likes; _dislikesInput.Text = d.Dislikes;
		_homeRegion = string.IsNullOrWhiteSpace(d.HomeRegion) ? "Town" : d.HomeRegion;
		_schedule = d.ScheduleTemplate;
		_canRomance = IsAdultAge(_appearance.Age) && d.CanRomance;
		LoadWorldOptionsFromDraft(d);
		_selectedTraits.Clear();
		for (int i = 0; i < d.Traits.Count && _selectedTraits.Count < CustomNpcStudioRules.MaxTraits; i++) _selectedTraits.Add(d.Traits[i]);
		_traitsVersion++; _artPendingThrottle = false; _artDirty = true; _summaryDirty = true;
		DisposeTextures();
		EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice ?? _currentGd);
	}

	public CustomNpcDraft BuildDraft()
	{
		CustomNpcDraft raw = new CustomNpcDraft
		{
			NpcId = _npcIdInput.Text.Trim(), DisplayName = _displayNameInput.Text.Trim(),
			Occupation = _occupationInput.Text.Trim(), HomeRegion = _homeRegion, ScheduleTemplate = _schedule,
			Appearance = CloneAppearance(_appearance, _appliedSpritePath, _appliedPortraitPath),
			Traits = new List<string>(_selectedTraits),
			Catchphrase = _catchphraseInput.Text.Trim(), Personality = _personalityInput.Text.Trim(),
			Lore = _loreInput.Text.Trim(), SpeechStyle = _speechInput.Text.Trim(),
			Likes = _likesInput.Text.Trim(), Dislikes = _dislikesInput.Text.Trim(),
			CanRomance = IsAdultAge(_appearance.Age) && _canRomance
		};
		ApplyWorldOptionsToDraft(raw);
		return CustomNpcStudioRules.NormalizeDraft(raw);
	}

	private static CustomNpcAppearance CloneAppearance(CustomNpcAppearance src, string spritePath, string portraitPath) => new()
	{
		SkinToneIndex = src.SkinToneIndex, HairStyleIndex = src.HairStyleIndex, HairColorIndex = src.HairColorIndex,
		OutfitIndex = src.OutfitIndex, OutfitColorIndex = src.OutfitColorIndex, AccessoryIndex = src.AccessoryIndex,
		CustomSpritePngPath = spritePath, CustomPortraitPngPath = portraitPath, Gender = src.Gender, Age = src.Age,
		UseVanillaCreator = src.UseVanillaCreator, VanillaSkin = src.VanillaSkin, VanillaHair = src.VanillaHair,
		VanillaShirtId = src.VanillaShirtId, VanillaPantsId = src.VanillaPantsId, VanillaAccessory = src.VanillaAccessory,
		VanillaEyeColorHex = src.VanillaEyeColorHex, VanillaHairColorHex = src.VanillaHairColorHex,
		VanillaPantsColorHex = src.VanillaPantsColorHex, PortraitMode = src.PortraitMode, PortraitTemplateNpc = src.PortraitTemplateNpc
	};

	public CharacterCard BuildCard() => CustomNpcStudioRules.BuildCharacterCard(BuildDraft());

	public IdCardExportResult? TriggerExportIdCard()
	{
		BlurAllInputs();
		if (Ctx.ExportIdCardPng == null)
		{
			SetStatus(Tr.Get("studio.err.noIdExporter", "当前环境未挂载居民身份证导出器。"), true);
			return null;
		}
		CustomNpcDraft draft = BuildDraft();
		IdCardExportResult res = Ctx.ExportIdCardPng(null, draft, CustomNpcStudioRules.BuildCharacterCard(draft));
		if (res.Ok)
		{
			_idCardModal = res;
			Game1.playSound("newArtifact");
			SetStatus(Tr.Get("studio.ok.idCard", "居民身份证已导出：{{path}}", ("path", res.FilePath)), false);
		}
		else
		{
			Game1.playSound("cancel");
			SetStatus(Tr.Get("studio.err.idCard", "身份证导出失败：{{err}}", ("err", res.Error)), true);
		}
		return res;
	}

	public ExportPackResult? TriggerSaveCpPack()
	{
		BlurAllInputs();
		if (Ctx.ExportCustomNpcPackWithRename == null && Ctx.ExportCustomNpcPack == null)
		{
			SetStatus(Tr.Get("studio.err.noPackExporter", "当前环境未挂载 Content Patcher 导出器。"), true);
			return null;
		}
		CustomNpcDraft draft = BuildDraft();
		string? spriteOverride = string.IsNullOrWhiteSpace(_appliedSpritePath) ? null : _appliedSpritePath;
		string? portraitOverride = string.IsNullOrWhiteSpace(_appliedPortraitPath) ? null : _appliedPortraitPath;
		string? prevId = _editingOriginalNpcId;
		ExportPackResult res = Ctx.ExportCustomNpcPackWithRename != null
			? Ctx.ExportCustomNpcPackWithRename(draft, spriteOverride, portraitOverride, prevId)
			: Ctx.ExportCustomNpcPack!(draft, spriteOverride, portraitOverride);
		if (res.Ok)
		{
			_npcIdInput.Text = res.NpcId;
			_editingOriginalNpcId = res.NpcId;
			InvalidateRosterThumbnail(prevId);
			InvalidateRosterThumbnail(res.NpcId);
			RefreshSavedDrafts();
			SyncDraftIndexFromId(res.NpcId);
			Game1.playSound("newRecipe");
			SetStatus(res.WasAlreadyInWorld
				? Tr.Get("studio.ok.hotReloaded", "已保存并热更新至当前城镇（外貌与设定已即时生效）")
				: Tr.Get("studio.ok.savedNewNpc", "已保存 {{id}}（共 {{n}} 位），首次新增居民需重启游戏后入镇", ("id", res.NpcId), ("n", res.TotalNpcsInPack)), false);
		}
		else { Game1.playSound("cancel"); SetStatus(Tr.Get("studio.err.cpPack", "保存内容包失败：{{err}}", ("err", res.Error)), true); }
		return res;
	}

	public void TriggerSampleTrialChat()
	{
		SelectTab(StudioTab.Trial);
		SendTrialMessage(Tr.Get("studio.probe.helloPrompt", "你好呀！今天天气真好，最近在鹈鹕镇过得怎么样？"), Tr.Get("studio.probe.hello", "日常打招呼"));
	}

	public override void Reload()
	{
		RefreshSavedDrafts();
		if (_spriteSheet == null || _spriteSheet.IsDisposed
			|| _portraitSheet == null || _portraitSheet.IsDisposed
			|| !_hasSpriteBakeKey || CurrentSpriteBakeKey() != _spriteBakeKey
			|| !_hasPortraitBakeKey || CurrentPortraitBakeKey() != _portraitBakeKey)
		{
			_artDirty = true;
			EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		}
	}

	public override void Update()
	{
		if (_padTextBox != null && Game1.textEntry == null)
		{
			ClosePadTextEntry();
		}
		ActiveFields().Update();
		UpdateRosterModals();
		if (_artPendingThrottle && NowMs() - _lastSliderBakeMs >= SliderBakeThrottleMs)
		{
			_lastSliderBakeMs = NowMs();
			_artPendingThrottle = false;
			_artDirty = true;
		}
		if (_artDirty || _spriteSheet == null || _spriteSheet.IsDisposed || _portraitSheet == null || _portraitSheet.IsDisposed)
		{
			EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		}
		if (_animPlaying && ++_walkTickCounter >= 12)
		{
			_walkTickCounter = 0;
			_walkFrame = (_walkFrame + 1) & 3;
		}
	}

	public override void Scroll(int direction)
	{
		if (!string.IsNullOrEmpty(_deleteConfirmNpcId) || _idCardModal != null || _importModalOpen) return;
		if (_rosterModalOpen) { _rosterScroll.Wheel(direction); return; }
		if (_trialView != Rectangle.Empty && Hearth.Hover(_trialView)) _trialScroll.Wheel(direction);
		else if (_leftView != Rectangle.Empty && Hearth.Hover(_leftView)) _leftScroll.Wheel(direction);
		else _rightScroll.Wheel(direction);
	}

	public override bool StepBack()
	{
		if (!string.IsNullOrEmpty(_deleteConfirmNpcId)) { CloseDeleteConfirm(); return true; }
		if (_idCardModal != null) { CloseIdCardModal(); return true; }
		if (_importModalOpen) { CloseImportModal(); return true; }
		if (_rosterModalOpen) { CloseRosterModal(); return true; }
		return false;
	}

	public override bool KeyPress(Keys key)
	{
		if (!string.IsNullOrEmpty(_deleteConfirmNpcId)) { if (key == Keys.Escape) CloseDeleteConfirm(); return true; }
		if (_idCardModal != null) { if (key == Keys.Escape) CloseIdCardModal(); return true; }
		if (_importModalOpen)
		{
			if (_importFields.Typing) { if (key == Keys.Escape) { _importFields.BlurAll(); return true; } if (_importFields.KeyPress(key)) return true; }
			if (key == Keys.Escape) CloseImportModal();
			return true;
		}
		if (_rosterModalOpen)
		{
			if (key == Keys.Escape) CloseRosterModal();
			else _rosterScroll.PageKeys(key, Math.Max(100, _rosterView.Height - 60));
			return true;
		}
		FieldSet active = ActiveFields();
		if (_activeTab == StudioTab.Trial && key == Keys.Enter && active.Typing) { SendTrialInput(); return true; }
		if (active.KeyPress(key)) return true;
		return _rightScroll.PageKeys(key, Math.Max(120, _rightView.Height - 80));
	}

	public override void Closed() { CancelSliderDrag(); ClosePadTextEntry(); BlurAllInputs(); DisposeTextures(); }
	public void Dispose() => DisposeTextures();

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_currentGd = b.GraphicsDevice;
		EnsureLocalizedArrays();
		EnsureSummaryCache();
		_focusTargets.Clear();
		_focusPoolCursor = 0;
		_focusIdSeq = 86000;
		_leftView = _rightView = _trialView = Rectangle.Empty;

		int pad = area.Width < 760 ? 10 : 18;
		int statusH = HasStatusBanner() ? 40 : 0;
		int statusGap = statusH > 0 ? 8 : 0;
		const int toolbarH = 38, toolbarGap = 8;
		bool narrow = area.Width < 760;
		Rectangle toolbarRect = new Rectangle(area.X + pad, area.Y + 6, Math.Max(220, area.Width - pad * 2), toolbarH);
		DrawTopToolbar(b, toolbarRect, narrow, hits);

		Rectangle body = new Rectangle(area.X + pad, toolbarRect.Bottom + toolbarGap, Math.Max(220, area.Width - pad * 2),
			Math.Max(140, area.Height - 14 - toolbarH - toolbarGap - statusH - statusGap));

		if (narrow)
		{
			DrawNarrowLayout(b, body, hits);
		}
		else
		{
			int gap = 14;
			int leftW = Math.Clamp(body.Width * 34 / 100, 264, 348);
			Rectangle leftRect = new Rectangle(body.X, body.Y, leftW, body.Height);
			Rectangle rightRect = new Rectangle(leftRect.Right + gap, body.Y, Math.Max(260, body.Width - leftW - gap), body.Height);
			DrawLeftPanel(b, leftRect, hits);
			DrawRightPanel(b, rightRect, hits);
		}

		if (_rosterModalOpen) DrawRosterModal(b, area, hits);
		if (!string.IsNullOrEmpty(_deleteConfirmNpcId)) DrawDeleteConfirmModal(b, area, hits);
		if (_importModalOpen) DrawImportModal(b, area, hits);
		if (_idCardModal != null) DrawIdCardModal(b, area, hits);
		if (statusH > 0) DrawStatusBanner(b, new Rectangle(body.X, body.Bottom + statusGap, body.Width, statusH));
		RebuildFocusChain();
	}

	private void DrawTopToolbar(SpriteBatch b, Rectangle bar, bool narrow, Hits hits)
	{
		if (_toolbarRosterCount != _savedDrafts.Count || !string.Equals(_toolbarRosterName, _cachedShownName, StringComparison.Ordinal) || _toolbarRosterLang != _langCache)
		{
			_toolbarRosterCount = _savedDrafts.Count;
			_toolbarRosterName = _cachedShownName;
			_toolbarRosterLang = _langCache;
			_cachedToolbarRosterWide = Tr.Get("studio.toolbar.roster", "角色库：{{name}} ({{n}})", ("name", _cachedShownName), ("n", _savedDrafts.Count));
			_cachedToolbarRosterShort = Tr.Get("studio.toolbar.rosterShort", "角色库 ({{n}})", ("n", _savedDrafts.Count));
		}

		const int gap = 8;
		int btnY = bar.Y + 2, btnH = 34;
		int newW = Math.Clamp((int)Hearth.Width(_toolbarNewLabel, 0.72f) + 22, 74, narrow ? 104 : 132);
		int impW = Math.Clamp((int)Hearth.Width(_toolbarImportLabel, 0.72f) + 22, 92, narrow ? 132 : 182);

		if (narrow)
		{
			string toggleLbl = _narrowPreview ? _editShortLabel : _previewShortLabel;
			int togW = Math.Clamp((int)Hearth.Width(toggleLbl, 0.72f) + 20, 68, 96);
			int fixedW = newW + impW + togW + gap * 3;
			int rosterW = Math.Max(104, bar.Width - fixedW);
			if (rosterW + fixedW > bar.Width)
			{
				int over = rosterW + fixedW - bar.Width;
				impW = Math.Max(74, impW - over / 2);
				newW = Math.Max(64, newW - (over - over / 2));
				rosterW = Math.Max(90, bar.Width - newW - impW - togW - gap * 3);
			}
			Rectangle rosterBtn = new Rectangle(bar.X, btnY, rosterW, btnH);
			Rectangle newBtn = new Rectangle(rosterBtn.Right + gap, btnY, newW, btnH);
			Rectangle impBtn = new Rectangle(newBtn.Right + gap, btnY, impW, btnH);
			Rectangle togBtn = new Rectangle(impBtn.Right + gap, btnY, Math.Max(58, bar.Right - impBtn.Right - gap), btnH);

			DrawRosterToolbarButton(b, rosterBtn, rosterW >= 164 ? _cachedToolbarRosterWide : _cachedToolbarRosterShort, hits);
			Hearth.PressPlate(b, newBtn, Hearth.Truncate(_toolbarNewLabel, newBtn.Width - 10, 0.72f), hover: Hearth.Hover(newBtn), scale: 0.72f);
			Hearth.PressPlate(b, impBtn, Hearth.Truncate(_toolbarImportLabel, impBtn.Width - 10, 0.72f), hover: Hearth.Hover(impBtn), scale: 0.72f);
			Hearth.PressPlate(b, togBtn, Hearth.Truncate(toggleLbl, togBtn.Width - 10, 0.72f), primary: _narrowPreview, hover: Hearth.Hover(togBtn), scale: 0.72f);

			hits.Add(newBtn, _newDraftAction);
			hits.Add(impBtn, _openImportAction);
			hits.Add(togBtn, _toggleNarrowPreviewAction);
			AddFocus(newBtn, "studio_toolbar_new");
			AddFocus(impBtn, "studio_toolbar_import");
			AddFocus(togBtn, "studio_toolbar_preview");
			return;
		}

		int maxRosterW = Math.Max(160, bar.Width - newW - impW - gap * 3);
		int desiredRosterW = (int)Hearth.Width(_cachedToolbarRosterWide, 0.74f) + 40;
		int wideRosterW = Math.Clamp(desiredRosterW, 176, Math.Min(380, maxRosterW));
		Rectangle wRosterBtn = new Rectangle(bar.X, btnY, wideRosterW, btnH);
		Rectangle wNewBtn = new Rectangle(wRosterBtn.Right + gap, btnY, newW, btnH);
		Rectangle wImpBtn = new Rectangle(bar.Right - impW, btnY, impW, btnH);

		DrawRosterToolbarButton(b, wRosterBtn, _cachedToolbarRosterWide, hits);
		Hearth.PressPlate(b, wNewBtn, Hearth.Truncate(_toolbarNewLabel, wNewBtn.Width - 10, 0.74f), hover: Hearth.Hover(wNewBtn), scale: 0.74f);
		Hearth.PressPlate(b, wImpBtn, Hearth.Truncate(_toolbarImportLabel, wImpBtn.Width - 10, 0.74f), hover: Hearth.Hover(wImpBtn), scale: 0.74f);

		hits.Add(wNewBtn, _newDraftAction);
		hits.Add(wImpBtn, _openImportAction);
		AddFocus(wNewBtn, "studio_toolbar_new");
		AddFocus(wImpBtn, "studio_toolbar_import");
	}

	private void DrawRosterToolbarButton(SpriteBatch b, Rectangle r, string label, Hits hits)
	{
		bool hover = Hearth.Hover(r);
		int lift = hover ? 2 : 0;
		Hearth.PressPlate(b, r, "", hover: hover, scale: 0.74f);
		Rectangle textBox = new Rectangle(r.X + 8, r.Y - lift, Math.Max(24, r.Width - 28), r.Height);
		Hearth.InkMiddle(b, Hearth.Truncate(label, textBox.Width, 0.74f), textBox, Hearth.Quill, 0.74f);
		DrawDownChevron(b, new Vector2(r.Right - 13, r.Center.Y - lift), Hearth.Quill);
		hits.Add(r, _openRosterAction);
		AddFocus(r, "studio_toolbar_roster");
	}

	private static void DrawDownChevron(SpriteBatch b, Vector2 c, Color color)
	{
		Hearth.Line(b, new Vector2(c.X - 5f, c.Y - 2f), new Vector2(c.X, c.Y + 3f), color, 2.5f);
		Hearth.Line(b, new Vector2(c.X, c.Y + 3f), new Vector2(c.X + 5f, c.Y - 2f), color, 2.5f);
	}

	private void DrawNarrowLayout(SpriteBatch b, Rectangle body, Hits hits)
	{
		int tabW = body.Width / 4;
		for (int i = 0; i < 4; i++)
		{
			int w = i == 3 ? body.Width - tabW * 3 : tabW;
			Rectangle tab = new Rectangle(body.X + i * tabW, body.Y, w, 40);
			bool on = !_narrowPreview && (int)_activeTab == i;
			Hearth.PaperTab(b, tab, Hearth.Truncate(_tabLabels[i], w - 10, 0.74f), on, Hearth.Hover(tab), 0.74f);
			hits.Add(tab, _rightTabActions[i]);
			AddFocus(tab, NarrowTabFocusNames[i]);
		}

		Rectangle sub = new Rectangle(body.X, body.Y + 44, body.Width, Math.Max(120, body.Height - 44));
		if (_narrowPreview) DrawLeftPanel(b, sub, hits);
		else DrawActiveTabBody(b, sub, hits);
	}

	private void DrawLeftPanel(SpriteBatch b, Rectangle r, Hits hits)
	{
		Hearth.CardSlip(b, r);
		const int pad = 12, btnH = 38, btnGap = 8;
		int footerH = btnH * 2 + btnGap + 8;
		Rectangle scrollView = new Rectangle(r.X + 6, r.Y + 6, r.Width - 12, Math.Max(80, r.Height - footerH - 12));
		_leftView = scrollView;

		Hearth.BeginClip(b, scrollView);
		int x = scrollView.X + 10;
		int w = Math.Max(120, scrollView.Width - 36);
		int y = scrollView.Y + 8 - _leftScroll.Offset;

		// 1. 行走图 + 立绘预览区
		int walkBoxW = Math.Clamp(w * 42 / 100, 88, 112);
		const int walkBoxH = 112;
		Rectangle walkWell = new Rectangle(x, y, walkBoxW, walkBoxH);
		Hearth.Bordered(b, walkWell, Hearth.Parchment, Hearth.SlipEdge, 8, 2);
		if (_spriteSheet != null && !_spriteSheet.IsDisposed)
		{
			const int scale = 3;
			int dw = 16 * scale, dh = 32 * scale;
			b.Draw(_spriteSheet, new Rectangle(walkWell.Center.X - dw / 2, walkWell.Center.Y - dh / 2, dw, dh),
				new Rectangle(_walkFrame * 16, _walkDir * 32, 16, 32), Color.White);
		}
		int dirLabelH = Math.Max(22, Hearth.LineHeight(0.64f));
		Rectangle dirRect = new Rectangle(walkWell.X, walkWell.Bottom + 4, walkWell.Width, dirLabelH);
		Hearth.InkMiddle(b, Hearth.Truncate(_dirLabels[_walkDir], dirRect.Width - 4, 0.64f), dirRect, Hearth.QuillSoft, 0.64f);

		const int portSize = 70;
		int portX = walkWell.Right + 10, portW = Math.Max(portSize, w - walkBoxW - 10);
		Rectangle portFrame = new Rectangle(portX + (portW - portSize) / 2, walkWell.Center.Y - portSize / 2, portSize, portSize);
		Hearth.Bordered(b, portFrame, Hearth.Amber, Hearth.Bark, 6, 2);
		Rectangle portInner = Hearth.Inflate(portFrame, -3);
		Hearth.Fill(b, portInner, Hearth.Slip);
		if (_portraitSheet != null && !_portraitSheet.IsDisposed)
		{
			b.Draw(_portraitSheet, portInner, new Rectangle((_portraitExpr & 1) * 64, ((_portraitExpr >> 1) & 1) * 64, 64, 64), Color.White);
		}
		int exprLabelH = Math.Max(24, Hearth.LineHeight(0.68f));
		Rectangle exprRect = new Rectangle(portX, portFrame.Bottom + 4, portW, exprLabelH);
		Hearth.InkMiddle(b, Hearth.Truncate(_exprLabels[_portraitExpr], exprRect.Width - 4, 0.68f), exprRect, Hearth.QuillSoft, 0.68f);
		y = Math.Max(dirRect.Bottom, exprRect.Bottom) + 8;

		// 方向旋转与播放控制按钮（>= 32px 高）
		const int ctrlGap = 6, rotW = 36;
		int playW = Math.Max(68, w - rotW * 2 - ctrlGap * 2);
		Rectangle leftRot = new Rectangle(x, y, rotW, 34);
		Rectangle playBtn = new Rectangle(leftRot.Right + ctrlGap, y, playW, 34);
		Rectangle rightRot = new Rectangle(playBtn.Right + ctrlGap, y, rotW, 34);

		DrawChevronButton(b, leftRot, left: true, hover: Hearth.Hover(leftRot, scrollView));
		hits.Add(leftRot, _dirPrevAction, scrollView);
		AddFocus(leftRot, "studio_dir_prev");

		string playText = _animPlaying ? _pauseLabel : _playLabel;
		Hearth.PressPlate(b, playBtn, Hearth.Truncate(playText, playW - 12, 0.72f), hover: Hearth.Hover(playBtn, scrollView), scale: 0.72f);
		hits.Add(playBtn, _animToggleAction, scrollView);
		AddFocus(playBtn, "studio_anim_toggle");

		DrawChevronButton(b, rightRot, left: false, hover: Hearth.Hover(rightRot, scrollView));
		hits.Add(rightRot, _dirNextAction, scrollView);
		AddFocus(rightRot, "studio_dir_next");
		y += 42;

		// 4 表情点击缩略条（精确 0.5x：内框 32x32、外框 38x38）
		const int thumbSize = 38;
		int thumbGap = w >= 190 ? 8 : 6;
		int thumbRowX = x + (w - (thumbSize * 4 + thumbGap * 3)) / 2;
		for (int i = 0; i < 4; i++)
		{
			Rectangle thumb = new Rectangle(thumbRowX + i * (thumbSize + thumbGap), y, thumbSize, thumbSize);
			bool selected = _portraitExpr == i;
			Hearth.Bordered(b, thumb, selected ? Hearth.Honey : Hearth.Parchment,
				selected ? Hearth.Amber : (Hearth.Hover(thumb, scrollView) ? Hearth.SlipEdge : Hearth.Seam), 6, selected ? 3 : 2);
			Rectangle thumbInner = Hearth.Inflate(thumb, -3);
			Hearth.Fill(b, thumbInner, Hearth.Slip);
			if (_portraitSheet != null && !_portraitSheet.IsDisposed)
			{
				b.Draw(_portraitSheet, thumbInner, new Rectangle((i & 1) * 64, ((i >> 1) & 1) * 64, 64, 64), Color.White);
			}
			hits.Add(thumb, _exprActions[i], scrollView);
			AddFocus(thumb, ExprFocusNames[i]);
		}
		y += thumbSize + 10;

		// 2. 摘要便签
		Hearth.HLine(b, x, y, w, Hearth.Seam, 2);
		y += 8;

		Hearth.InkBold(b, Hearth.Truncate(_cachedShownName, w, 0.9f), new Vector2(x, y), Hearth.Quill, 0.9f);
		y += Hearth.LineHeight(0.9f) + 2;

		Hearth.Ink(b, Hearth.Truncate(_cachedIdJob, w, 0.7f), new Vector2(x, y), Hearth.QuillSoft, 0.7f);
		y += Hearth.LineHeight(0.7f) + 6;

		if (_selectedTraits.Count > 0)
		{
			int px = x, py = y;
			for (int i = 0; i < _selectedTraits.Count; i++)
			{
				string t = Hearth.Truncate(_selectedTraits[i], w - 16, 0.66f);
				int pw = Math.Min(w, (int)Hearth.Width(t, 0.66f) + 16);
				if (px > x && px + pw > x + w) { px = x; py += 26; }
				Rectangle pill = new Rectangle(px, py, pw, 22);
				Hearth.Bordered(b, pill, Hearth.AmberPale, Hearth.Amber, 6, 1);
				Hearth.InkMiddle(b, t, pill, Hearth.Quill, 0.66f);
				px += pw + 6;
			}
			y = py + 28;
		}

		if (_cachedCatchLine.Length > 0)
		{
			Hearth.Ink(b, Hearth.Truncate(_cachedCatchLine, w, 0.7f), new Vector2(x, y), Hearth.QuillSoft, 0.7f);
			y += Hearth.LineHeight(0.7f) + 6;
		}

		Rectangle shareBox = new Rectangle(x, y, w, 34);
		Hearth.Bordered(b, shareBox, Hearth.ParchmentDeep, Hearth.Seam, 6, 1);
		Hearth.InkMiddle(b, Hearth.Truncate(_cachedSharePreview, w - 12, 0.64f), shareBox, Hearth.QuillSoft, 0.64f);
		y = shareBox.Bottom + 8;

		Hearth.EndClip(b);
		_leftScroll.Finish(b, scrollView, y + 6, 14);

		// 3. 底部双导出按钮（>= 38px 高）
		int bx = r.X + pad, bw = r.Width - pad * 2;
		Rectangle idBtn = new Rectangle(bx, r.Bottom - btnH * 2 - btnGap - 6, bw, btnH);
		Rectangle cpBtn = new Rectangle(bx, r.Bottom - btnH - 6, bw, btnH);

		Hearth.PressPlate(b, idBtn, Hearth.Truncate(_exportIdLabel, bw - 14, 0.76f),
			primary: false, hover: Hearth.Hover(idBtn), scale: 0.76f);
		hits.Add(idBtn, _exportIdAction);
		AddFocus(idBtn, "studio_export_id");

		Hearth.PressPlate(b, cpBtn, Hearth.Truncate(_savePackLabel, bw - 14, 0.78f),
			primary: true, hover: Hearth.Hover(cpBtn), scale: 0.78f);
		hits.Add(cpBtn, _saveCpAction);
		AddFocus(cpBtn, "studio_save_cp");
	}

	private void DrawRightPanel(SpriteBatch b, Rectangle r, Hits hits)
	{
		const int tabH = 42;
		int tabW = r.Width / 4;
		for (int i = 0; i < 4; i++)
		{
			int w = i == 3 ? r.Width - tabW * 3 : tabW;
			Rectangle tab = new Rectangle(r.X + i * tabW, r.Y, w, tabH);
			Hearth.PaperTab(b, tab, Hearth.Truncate(_tabLabels[i], w - 10, 0.78f), (int)_activeTab == i, Hearth.Hover(tab), 0.78f);
			hits.Add(tab, _rightTabActions[i]);
			AddFocus(tab, RightTabFocusNames[i]);
		}
		DrawActiveTabBody(b, new Rectangle(r.X, r.Y + tabH + 2, r.Width, Math.Max(120, r.Height - tabH - 2)), hits);
	}

	private void DrawActiveTabBody(SpriteBatch b, Rectangle body, Hits hits)
	{
		Hearth.CardSlip(b, body);
		if (_activeTab == StudioTab.Trial) { DrawTrialTab(b, Hearth.Inflate(body, -6), hits); return; }

		Rectangle view = Hearth.Inflate(body, -6);
		_rightView = view;
		Hearth.BeginClip(b, view);
		int x = view.X + 14, w = Math.Max(140, view.Width - 42), y = view.Y + 12 - _rightScroll.Offset;
		y = _activeTab switch
		{
			StudioTab.Appearance => DrawAppearanceTab(b, x, y, w, view, hits),
			StudioTab.Persona => DrawPersonaTab(b, x, y, w, view, hits),
			_ => DrawWorldOptionsTab(b, x, y, w, view, hits)
		};
		Hearth.EndClip(b);
		_rightScroll.Finish(b, view, y + 14, 14);
	}

	private static void DrawChevronButton(SpriteBatch b, Rectangle r, bool left, bool hover)
	{
		Hearth.PressPlate(b, r, "", hover: hover);
		Hearth.Chevron(b, new Vector2(r.Center.X, r.Center.Y - (hover ? 2 : 0)), left: left, Hearth.Quill);
	}

	private int DrawStepperRow(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits,
		string label, string value, Color? swatch, int stepIdx)
		=> DrawStepperRowCore(b, x, y, w, clip, hits, label, value, swatch, stepIdx, labelRatioPct: 32, minLabelW: 84, maxLabelW: 150);

	private int DrawCustomStepperRow(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits,
		string label, string value, Action onPrev, Action onNext, string prevFocus, string nextFocus,
		int labelRatioPct = 32, int minLabelW = 84, int maxLabelW = 150)
		=> DrawStepperRowInternal(b, x, y, w, clip, hits, label, value, null, onPrev, onNext, prevFocus, nextFocus, labelRatioPct, minLabelW, maxLabelW);

	private int DrawStepperRowCore(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits,
		string label, string value, Color? swatch, int stepIdx, int labelRatioPct, int minLabelW, int maxLabelW)
		=> DrawStepperRowInternal(b, x, y, w, clip, hits, label, value, swatch,
			_stepperPrevActions[stepIdx], _stepperNextActions[stepIdx],
			StepperPrevFocusNames[stepIdx], StepperNextFocusNames[stepIdx],
			labelRatioPct, minLabelW, maxLabelW);

	private int DrawStepperRowInternal(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits,
		string label, string value, Color? swatch, Action onPrev, Action onNext, string prevFocus, string nextFocus,
		int labelRatioPct, int minLabelW, int maxLabelW)
	{
		const int rowH = 38, btnW = 36;
		if (y + rowH < clip.Y || y > clip.Bottom) return y + rowH + 6;
		int labelW = Math.Clamp(w * labelRatioPct / 100, minLabelW, maxLabelW);
		Rectangle labelRect = new Rectangle(x, y, labelW, rowH);
		Hearth.InkBold(b, Hearth.Truncate(label, labelW - 4, 0.76f), new Vector2(x, y + (rowH - Hearth.LineHeight(0.76f)) / 2), Hearth.Quill, 0.76f);

		Rectangle prevBtn = new Rectangle(labelRect.Right + 6, y + 2, btnW, 34);
		Rectangle nextBtn = new Rectangle(x + w - btnW, y + 2, btnW, 34);
		Rectangle valBox = new Rectangle(prevBtn.Right + 6, y + 2, Math.Max(48, nextBtn.X - prevBtn.Right - 12), 34);

		DrawChevronButton(b, prevBtn, left: true, hover: Hearth.Hover(prevBtn, clip));
		hits.Add(prevBtn, onPrev, clip);
		AddFocus(prevBtn, prevFocus);

		Hearth.Bordered(b, valBox, Hearth.Parchment, Hearth.Seam, 6, 1);
		if (swatch is Color sc)
		{
			Rectangle sw = new Rectangle(valBox.X + 8, valBox.Y + 7, 20, 20);
			Hearth.Bordered(b, sw, sc, Hearth.Bark, 4, 1);
			Hearth.Ink(b, Hearth.Truncate(value, valBox.Width - 38, 0.74f), new Vector2(sw.Right + 8, valBox.Y + (valBox.Height - Hearth.LineHeight(0.74f)) / 2), Hearth.Quill, 0.74f);
		}
		else
		{
			Hearth.InkMiddle(b, Hearth.Truncate(value, valBox.Width - 10, 0.74f), valBox, Hearth.Quill, 0.74f);
		}

		DrawChevronButton(b, nextBtn, left: false, hover: Hearth.Hover(nextBtn, clip));
		hits.Add(nextBtn, onNext, clip);
		AddFocus(nextBtn, nextFocus);
		return y + rowH + 6;
	}

	private void DrawSelectablePill(SpriteBatch b, Rectangle r, string label, bool selected, Action action, string focusName, Rectangle? clip, Hits hits, float scale = 0.72f)
	{
		bool hover = Hearth.Hover(r, clip);
		Hearth.Bordered(b, r, selected ? Hearth.Honey : (hover ? Hearth.AmberPale : Hearth.Slip), selected ? Hearth.LeafDeep : Hearth.SlipEdge, 8, selected ? 2 : 1);
		Hearth.InkMiddle(b, Hearth.Truncate(label, r.Width - 10, scale), r, selected ? Hearth.LeafDeep : Hearth.Quill, scale);
		hits.Add(r, action, clip);
		AddFocus(r, focusName);
	}

	private static Rectangle DrawModalFrame(SpriteBatch b, Rectangle area, int w, int h, Action onBackdrop, Hits hits)
	{
		b.Draw(Game1.fadeToBlackRect, area, Color.Black * 0.55f);
		hits.Add(area, onBackdrop);
		Rectangle outer = new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
		hits.Add(outer, NoOpAction);
		Rectangle inner = Hearth.WoodFrame(b, outer);
		Hearth.CardSlip(b, inner);
		return inner;
	}

	private int DrawPersonaTab(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		y = DrawLabeledInput(b, x, y, w, clip, hits, _displayNameInput, _personaLabels[0], 44, "studio_display_name");
		y = DrawLabeledInput(b, x, y, w, clip, hits, _npcIdInput, _cachedNpcIdFieldLabel, 44, "studio_npc_id");

		int occLabelH = Hearth.LineHeight(0.76f) + 4;
		if (y + occLabelH + 44 >= clip.Y && y <= clip.Bottom)
		{
			Hearth.InkBold(b, Hearth.Truncate(_personaLabels[1], w, 0.76f), new Vector2(x, y), Hearth.Quill, 0.76f);
			int oy = y + occLabelH;
			int jobBtnW = Math.Clamp((int)Hearth.Width(_cycleJobLabel, 0.72f) + 22, 92, Math.Max(92, w / 3));
			_occupationInput.Bounds = new Rectangle(x, oy, Math.Max(110, w - jobBtnW - 8), 44);
			_occupationInput.Draw(b);
			hits.Add(_occupationInput.Bounds, _fieldFocusActions[_occupationInput], clip);
			AddFocus(_occupationInput.Bounds, "studio_occupation");
			Rectangle jobBtn = new Rectangle(_occupationInput.Bounds.Right + 8, oy + 4, jobBtnW, 36);
			Hearth.PressPlate(b, jobBtn, Hearth.Truncate(_cycleJobLabel, jobBtn.Width - 10, 0.72f), hover: Hearth.Hover(jobBtn, clip), scale: 0.72f);
			hits.Add(jobBtn, _cycleJobAction, clip);
			AddFocus(jobBtn, "studio_cycle_job");
		}
		y += occLabelH + 54;

		if (_traitsHeaderCacheCount != _selectedTraits.Count || _traitsHeaderCacheLang != _langCache)
		{
			_traitsHeaderCacheCount = _selectedTraits.Count; _traitsHeaderCacheLang = _langCache;
			_cachedTraitsHeader = Tr.Get("studio.field.traits", "性格特质标签（最多选 3 项，当前 {{n}}/3）", ("n", _selectedTraits.Count));
		}
		int traitsHdrH = Hearth.LineHeight(0.76f) + 6;
		if (y + traitsHdrH >= clip.Y && y <= clip.Bottom)
			Hearth.InkBold(b, Hearth.Truncate(_cachedTraitsHeader, w, 0.76f), new Vector2(x, y), Hearth.Quill, 0.76f);
		y += traitsHdrH;
		int px = x, py = y;
		const int pillH = 34;
		for (int i = 0; i < _traitPresets.Count; i++)
		{
			string trait = _traitPresets[i];
			int pw = Math.Min(w, (int)Hearth.Width(trait, 0.72f) + 22);
			if (px > x && px + pw > x + w) { px = x; py += pillH + 6; }
			Rectangle pill = new Rectangle(px, py, pw, pillH);
			if (pill.Bottom >= clip.Y && pill.Y <= clip.Bottom)
				DrawSelectablePill(b, pill, trait, ContainsIgnoreCase(_selectedTraits, trait), _traitActions[i], i < TraitFocusNames.Length ? TraitFocusNames[i] : "studio_trait_extra", clip, hits, 0.72f);
			px += pw + 6;
		}
		y = py + pillH + 12;

		y = DrawLabeledInput(b, x, y, w, clip, hits, _catchphraseInput, _personaLabels[2], 44, "studio_catchphrase");
		y = DrawLabeledInput(b, x, y, w, clip, hits, _personalityInput, _personaLabels[3], 116, "studio_personality");
		y = DrawLabeledInput(b, x, y, w, clip, hits, _loreInput, _personaLabels[4], 116, "studio_lore");
		y = DrawLabeledInput(b, x, y, w, clip, hits, _speechInput, _personaLabels[5], 44, "studio_speech");
		y = DrawLabeledInput(b, x, y, w, clip, hits, _likesInput, _personaLabels[6], 44, "studio_likes");
		return DrawLabeledInput(b, x, y, w, clip, hits, _dislikesInput, _personaLabels[7], 44, "studio_dislikes");
	}

	private int DrawLabeledInput(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits, TextArea area, string label, int height, string focusName)
	{
		int labelH = Hearth.LineHeight(0.76f) + 4;
		int totalH = labelH + height + 10;
		if (y + labelH + height < clip.Y || y > clip.Bottom) return y + totalH;
		Hearth.InkBold(b, Hearth.Truncate(label, w, 0.76f), new Vector2(x, y), Hearth.Quill, 0.76f);
		int iy = y + labelH;
		area.Bounds = new Rectangle(x, iy, w, height);
		area.Draw(b);
		hits.Add(area.Bounds, _fieldFocusActions[area], clip);
		AddFocus(area.Bounds, focusName);
		return y + totalH;
	}

	private void DrawTrialTab(SpriteBatch b, Rectangle view, Hits hits)
	{
		int x = view.X + 12, w = Math.Max(140, view.Width - 24), y = view.Y + 10;
		int p1W = Math.Min(w, (int)Hearth.Width(_probe1Label, 0.74f) + 26);
		int p2W = Math.Min(w, (int)Hearth.Width(_probe2Label, 0.74f) + 26);
		bool twoLines = p1W + 8 + p2W > w;
		Rectangle p1 = new Rectangle(x, y, p1W, 36);
		Rectangle p2 = twoLines ? new Rectangle(x, y + 42, p2W, 36) : new Rectangle(p1.Right + 8, y, p2W, 36);
		DrawProbePill(b, p1, _probe1Label, _probe1Action, "studio_probe_0", hits);
		DrawProbePill(b, p2, _probe2Label, _probe2Action, "studio_probe_1", hits);
		int probeBottom = p2.Bottom + 10;

		Rectangle bar = new Rectangle(x, view.Bottom - 54, w, 48);
		Rectangle chat = new Rectangle(x, probeBottom, w, Math.Max(100, bar.Y - probeBottom - 10));
		_trialView = chat;
		Hearth.Bordered(b, chat, Hearth.Parchment, Hearth.Seam, 10, 2);
		DrawTrialBubbles(b, chat);

		int sendW = Math.Clamp((int)Hearth.Width(_trialSendLabel, 0.8f) + 28, 92, 130);
		_trialInput.Bounds = new Rectangle(bar.X, bar.Y + 2, Math.Max(100, bar.Width - sendW - 8), 44);
		_trialInput.Draw(b);
		hits.Add(_trialInput.Bounds, _fieldFocusActions[_trialInput]);
		AddFocus(_trialInput.Bounds, "studio_trial_input");

		Rectangle sendBtn = new Rectangle(_trialInput.Bounds.Right + 8, bar.Y + 2, sendW, 44);
		Hearth.PressPlate(b, sendBtn, _trialSendLabel, primary: true, hover: !_trialWaiting && Hearth.Hover(sendBtn), disabled: _trialWaiting, scale: 0.8f);
		if (!_trialWaiting) hits.Add(sendBtn, _trialSendAction);
		AddFocus(sendBtn, "studio_trial_send");
	}

	private void DrawProbePill(SpriteBatch b, Rectangle r, string label, Action action, string focusName, Hits hits)
	{
		bool hover = !_trialWaiting && Hearth.Hover(r);
		Hearth.Bordered(b, r, _trialWaiting ? Hearth.ParchmentDeep : (hover ? Hearth.AmberPale : Hearth.Slip), hover ? Hearth.Amber : Hearth.SlipEdge, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(label, r.Width - 12, 0.74f), r, _trialWaiting ? Hearth.QuillPale : Hearth.Quill, 0.74f);
		if (!_trialWaiting) hits.Add(r, action);
		AddFocus(r, focusName);
	}

	private void DrawTrialBubbles(SpriteBatch b, Rectangle chat)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		int maxTextW = Math.Max(100, chat.Width * 66 / 100);
		if (_trialBubbleCount != _trialHistory.Count || _trialBubbleW != maxTextW || _trialBubbleLang != lang)
		{
			_trialBubbleCount = _trialHistory.Count;
			_trialBubbleW = maxTextW;
			_trialBubbleLang = lang;
			_trialBubbleCache.Clear();
			int lh = Hearth.LineHeight(0.76f);
			for (int i = 0; i < _trialHistory.Count; i++)
			{
				TrialBubble tb = _trialHistory[i];
				List<string> lines = Hearth.WrapLines(ShellText.Clean(tb.Text), maxTextW, 0.76f);
				if (lines.Count == 0) lines.Add("");
				int widest = 0;
				for (int k = 0; k < lines.Count; k++) widest = Math.Max(widest, (int)Hearth.Width(lines[k], 0.76f));
				int tagH = tb.Tag.Length > 0 ? Hearth.LineHeight(0.66f) + 6 : 0;
				_trialBubbleCache.Add(new CachedBubble(tb.Mine, tb.Tag, tb.Failed, lines, Math.Min(maxTextW + 28, Math.Max(80, widest + 28)), tagH + lines.Count * lh + 18));
			}
		}

		if (_trialBubbleCache.Count == 0 && !_trialWaiting)
		{
			Kit.Empty(b, new Rectangle(chat.X, chat.Center.Y - 50, chat.Width, 100), _trialEmptyText, _trialEmptyHint);
			return;
		}

		Hearth.BeginClip(b, chat);
		int y = chat.Y + 12 - _trialScroll.Offset, lhDraw = Hearth.LineHeight(0.76f);
		for (int i = 0; i < _trialBubbleCache.Count; i++)
		{
			CachedBubble cb = _trialBubbleCache[i];
			if (y + cb.BoxH >= chat.Y && y <= chat.Bottom)
			{
				Rectangle box = new Rectangle(cb.Mine ? chat.Right - 26 - cb.BoxW : chat.X + 60, y, cb.BoxW, cb.BoxH);
				if (!cb.Mine && _portraitSheet != null && !_portraitSheet.IsDisposed)
				{
					Rectangle av = new Rectangle(chat.X + 12, y, 38, 38);
					Hearth.Bordered(b, av, Hearth.Honey, Hearth.Bark, 6, 2);
					Rectangle avInner = Hearth.Inflate(av, -3);
					Hearth.Fill(b, avInner, Hearth.Slip);
					b.Draw(_portraitSheet, avInner, new Rectangle(0, 0, 64, 64), Color.White);
				}
				Hearth.FillRounded(b, box, cb.Mine ? Hearth.LeafPale : (cb.Failed ? Hearth.RosePale : Hearth.Slip), 10);
				int ty = box.Y + 8;
				if (cb.Tag.Length > 0)
				{
					Hearth.Tag(b, new Vector2(box.X + 10, ty), cb.Tag, cb.Failed ? Hearth.Berry : Hearth.AmberPale, cb.Failed ? Hearth.Slip : Hearth.QuillSoft, 0.66f);
					ty += Hearth.LineHeight(0.66f) + 6;
				}
				for (int k = 0; k < cb.Lines.Count; k++) { Hearth.Ink(b, cb.Lines[k], new Vector2(box.X + 14, ty), Hearth.Quill, 0.76f); ty += lhDraw; }
			}
			y += cb.BoxH + 10;
		}
		if (_trialWaiting)
		{
			Rectangle waitBox = new Rectangle(chat.X + 60, y, Math.Min(chat.Width - 80, (int)Hearth.Width(_trialWaitText, 0.76f) + 28), 36);
			Hearth.FillRounded(b, waitBox, Hearth.AmberPale, 10);
			Hearth.InkMiddle(b, _trialWaitText, waitBox, Hearth.QuillSoft, 0.76f);
			y = waitBox.Bottom + 10;
		}
		Hearth.EndClip(b);
		_trialScroll.Finish(b, chat, y + 8, 14);
	}

	private void DrawIdCardModal(SpriteBatch b, Rectangle area, Hits hits)
	{
		IdCardExportResult modal = _idCardModal!;
		int w = Math.Min(720, Math.Max(300, area.Width - 48));
		int maxImgW = w - 56, maxImgH = Math.Max(80, area.Height - 32 - 36 - 154);
		int imgW = maxImgW, imgH = imgW * VillagerIdCardRenderer.CardHeight / VillagerIdCardRenderer.CardWidth;
		if (imgH > maxImgH) { imgH = maxImgH; imgW = imgH * VillagerIdCardRenderer.CardWidth / VillagerIdCardRenderer.CardHeight; }
		Rectangle inner = DrawModalFrame(b, area, w, Math.Min(area.Height - 32, imgH + 178), _closeModalAction, hits);

		int cx = inner.X + 14, cw = inner.Width - 28, cy = inner.Y + 12;
		Hearth.InkBold(b, Hearth.Truncate(_modalTitle, cw, 0.94f), new Vector2(cx, cy), Hearth.Quill, 0.94f);
		cy += Hearth.LineHeight(0.94f) + 8;

		Rectangle imgRect = new Rectangle(inner.Center.X - imgW / 2, cy, imgW, imgH);
		Hearth.Bordered(b, Hearth.Inflate(imgRect, 3), Hearth.Bark, Hearth.Timber, 4, 2);
		if (modal.PreviewTexture != null && !modal.PreviewTexture.IsDisposed) b.Draw(modal.PreviewTexture, imgRect, Color.White);

		Hearth.Ink(b, Hearth.Truncate(modal.FilePath, cw, 0.68f), new Vector2(cx, imgRect.Bottom + 10), Hearth.QuillSoft, 0.68f);

		int btnW = Math.Max(110, (cw - 12) / 2), btnY = inner.Bottom - 48;
		Rectangle copyBtn = new Rectangle(cx, btnY, btnW, 38), closeBtn = new Rectangle(copyBtn.Right + 12, btnY, cw - btnW - 12, 38);
		Hearth.PressPlate(b, copyBtn, _modalCopyLabel, primary: true, hover: Hearth.Hover(copyBtn), scale: 0.78f);
		Hearth.PressPlate(b, closeBtn, _modalCloseLabel, primary: false, hover: Hearth.Hover(closeBtn), scale: 0.78f);
		hits.Add(copyBtn, _copyModalAction); hits.Add(closeBtn, _closeModalAction);

		_focusTargets.Clear(); _focusPoolCursor = 0; _focusIdSeq = 86900;
		AddFocus(copyBtn, "studio_modal_copy"); AddFocus(closeBtn, "studio_modal_close");
	}

	private void SendTrialInput()
	{
		string text = _trialInput.Text.Trim();
		if (text.Length == 0 || _trialWaiting) return;
		_trialInput.Text = "";
		SendTrialMessage(text, Tr.Get("studio.trialTag.custom", "自由对话"));
	}

	private void SendTrialMessage(string text, string sceneTag)
	{
		if (string.IsNullOrWhiteSpace(text) || _trialWaiting) return;
		if (Ctx.TryChat == null)
		{
			_trialHistory.Add(new TrialBubble(true, text, sceneTag, false));
			_trialHistory.Add(new TrialBubble(false, Tr.Get("studio.trialNoService", "当前未连接到对话服务，无法试聊。"), Tr.Get("studio.trialFailTag", "提示"), true));
			_trialScroll.By(int.MaxValue / 2);
			return;
		}
		CustomNpcDraft draft = BuildDraft();
		_trialHistory.Add(new TrialBubble(true, text, sceneTag, false));
		_trialWaiting = true;
		_trialScroll.By(int.MaxValue / 2);
		Game1.playSound("smallSelect");

		Ctx.TryChat(draft.NpcId, CustomNpcStudioRules.BuildCharacterCard(draft), text, said =>
		{
			_trialWaiting = false;
			bool failed = string.IsNullOrWhiteSpace(said);
			string reply = failed
				? Tr.Get("studio.trialEmptyReply", "（该新角色需在保存内容包并重启游戏生成实体后才可由原版管道试聊，或请检查 AI 连接状态。）")
				: said!;
			_trialHistory.Add(new TrialBubble(false, reply, failed ? Tr.Get("studio.trialFailTag", "提示") : Tr.Get("studio.trialEmotionTag", "入戏试聊"), failed));
			_trialScroll.By(int.MaxValue / 2);
		});
	}

	private void EnsureSummaryCache()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		SpriteBakeKey spriteSig = CurrentSpriteBakeKey();
		PortraitBakeKey portraitSig = CurrentPortraitBakeKey();
		bool changed = _summaryDirty || _sumLang != lang || _sumTraitsVer != _traitsVersion || _sumWorldVer != _worldOptionsVersion
			|| _sumSpriteSig != spriteSig
			|| _sumPortraitSig != portraitSig
			|| _sumRomance != _canRomance || _sumSchedule != _schedule
			|| !string.Equals(_sumAge, _appearance.Age, StringComparison.Ordinal);
		if (!changed)
		{
			for (int i = 0; i < _sumAreas.Length; i++)
			{
				if (!ReferenceEquals(_sumTexts[i], _sumAreas[i].Text)) { changed = true; break; }
			}
		}
		if (!changed) return;

		_summaryDirty = false;
		_sumLang = lang; _sumTraitsVer = _traitsVersion; _sumWorldVer = _worldOptionsVersion;
		_sumSpriteSig = spriteSig;
		_sumPortraitSig = portraitSig;
		_sumRomance = _canRomance; _sumSchedule = _schedule;
		_sumAge = _appearance.Age;
		for (int i = 0; i < _sumAreas.Length; i++) _sumTexts[i] = _sumAreas[i].Text;

		CustomNpcDraft draft = BuildDraft();
		_cachedSanitizedId = draft.NpcId;
		_cachedShownName = string.IsNullOrWhiteSpace(_sumTexts[1]) ? _cachedSanitizedId : _sumTexts[1].Trim();
		string occTrim = _sumTexts[2].Trim();
		_cachedIdJob = occTrim.Length == 0 ? _cachedSanitizedId : $"{_cachedSanitizedId} · {occTrim}";
		string catchTrim = _sumTexts[3].Trim();
		_cachedCatchLine = catchTrim.Length == 0 ? "" : $"「{catchTrim}」";
		_cachedNpcIdFieldLabel = Tr.Get("studio.field.npcId", "内部 ID（规范为 {{id}}）", ("id", _cachedSanitizedId));
		CharacterCard card = CustomNpcStudioRules.BuildCharacterCard(draft);
		_cachedShareCode = CharacterCardShare.TryEncodeStudio(card, draft, out string studioCode, out _)
			? studioCode
			: CharacterCardShare.Encode(card);
		string head = _cachedShareCode.Length > 26 ? _cachedShareCode[..18] + "..." + _cachedShareCode[^6..] : _cachedShareCode;
		_cachedSharePreview = Tr.Get("studio.sharePreview", "分享码 {{len}} 字 · {{code}}", ("len", _cachedShareCode.Length), ("code", head));
	}

	private void EnsureLocalizedArrays()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_langCache == lang) return;
		_langCache = lang;
		_tabLabels = new[] { Tr.Get("studio.tab.appearance", "外观"), Tr.Get("studio.tab.persona", "人设"), Tr.Get("studio.tab.world", "生活与关系"), Tr.Get("studio.tab.trial", "试聊") };
		_exprLabels = new[] { Tr.Get("studio.expr.neutral", "平静"), Tr.Get("studio.expr.happy", "开心"), Tr.Get("studio.expr.sad", "忧伤"), Tr.Get("studio.expr.blush", "害羞") };
		_dirLabels = new[] { Tr.Get("studio.dir.south", "朝南"), Tr.Get("studio.dir.east", "朝东"), Tr.Get("studio.dir.north", "朝北"), Tr.Get("studio.dir.west", "朝西") };
		_genderLabels = new[] { Tr.Get("studio.gender.female", "女性"), Tr.Get("studio.gender.male", "男性"), Tr.Get("studio.gender.undefined", "未指定") };
		_ageLabels = new[] { Tr.Get("studio.age.adult", "成年"), Tr.Get("studio.age.teen", "少年"), Tr.Get("studio.age.child", "儿童") };
		RefreshAppearanceLocalizedLabels(); RefreshWorldOptionsLocalizedLabels(); RefreshRosterLocalizedLabels();
		_traitPresets = CustomNpcStudioRules.TraitPresets; _occupationPresets = CustomNpcStudioRules.OccupationPresets;
		_traitActions.Clear();
		for (int i = 0; i < _traitPresets.Count; i++) { string captured = _traitPresets[i]; _traitActions.Add(() => ToggleTrait(captured)); }

		_previewShortLabel = Tr.Get("studio.tab.previewShort", "预览"); _editShortLabel = Tr.Get("studio.tab.editShort", "编辑");
		_toolbarNewLabel = Tr.Get("studio.toolbar.new", "+ 新建"); _toolbarImportLabel = Tr.Get("studio.toolbar.import", "导入分享码");
		_playLabel = Tr.Get("studio.play", "播放"); _pauseLabel = Tr.Get("studio.pause", "暂停");
		_exportIdLabel = Tr.Get("studio.btn.exportId", "导出身份证 PNG"); _savePackLabel = Tr.Get("studio.btn.savePack", "保存 CP 内容包");
		_childLockMsg = Tr.Get("studio.childLockNote", "儿童保护锁：少年或儿童角色已自动锁定关闭可恋爱选项。");
		_customPngHeader = Tr.Get("studio.customPngHeader", "可选：自定义 PNG 散图路径");
		_customSpriteLabel = Tr.Get("studio.customSpriteLabel", "行走图 (64x128 PNG)"); _customPortraitLabel = Tr.Get("studio.customPortraitLabel", "立绘 (128x128 PNG)");
		_loadPngLabel = Tr.Get("studio.loadPng", "载入散图"); _clearPngLabel = Tr.Get("studio.clearPng", "清空"); _cycleJobLabel = Tr.Get("studio.cycleJob", "换个职业");
		_romanceLabel = Tr.Get("studio.field.romance", "可恋爱（允许赠送花束/结婚）");
		_romanceLockedLabel = Tr.Get("studio.field.romanceLocked", "可恋爱（非成年角色已自动锁定关闭）");
		_trialSendLabel = Tr.Get("studio.trialSend", "试聊");
		_probe1Label = Tr.Get("studio.probe.hello", "日常打招呼"); _probe1Prompt = Tr.Get("studio.probe.helloPrompt", "你好呀！今天天气真好，最近在鹈鹕镇过得怎么样？");
		_probe2Label = Tr.Get("studio.probe.gift", "送礼/雨天闲聊"); _probe2Prompt = Tr.Get("studio.probe.giftPrompt", "刚好路过带了一点小心意送给你！下雨天心情怎么样？");
		_trialEmptyText = Tr.Get("studio.trialEmpty", "点上方场景试聊，或自己写一句话。"); _trialEmptyHint = Tr.Get("studio.trialEmptyHint", "使用当前编辑器中的草稿人设进行实时对话。");
		_trialWaitText = Tr.Get("studio.trialWaiting", "正在组织台词……");
		_modalTitle = Tr.Get("studio.modal.title", "居民身份证预览"); _modalCopyLabel = Tr.Get("studio.modal.copyCode", "复制分享码"); _modalCloseLabel = Tr.Get("studio.modal.close", "关闭");
		_stepperLabels = new[]
		{
			Tr.Get("studio.field.gender", "性别"), Tr.Get("studio.field.age", "年龄层"), Tr.Get("studio.field.skin", "肤色"),
			Tr.Get("studio.field.hairStyle", "发型"), Tr.Get("studio.field.shirt", "上衣"), Tr.Get("studio.field.pants", "裤装"),
			Tr.Get("studio.field.accessory", "配饰"), Tr.Get("studio.field.portraitMode", "立绘风格"),
			Tr.Get("studio.field.portraitTemplate", "选择村民立绘"), Tr.Get("studio.field.schedule", "日程模板")
		};
		_personaLabels = new[]
		{
			Tr.Get("studio.field.displayName", "角色显示名"), Tr.Get("studio.field.occupation", "职业定位"),
			Tr.Get("studio.field.catchphrase", "口头禅"), Tr.Get("studio.field.personality", "性格与行事风格"),
			Tr.Get("studio.field.lore", "人物背景故事"), Tr.Get("studio.field.speech", "说话语气"),
			Tr.Get("studio.field.likes", "喜欢的事物"), Tr.Get("studio.field.dislikes", "讨厌的事物")
		};
	}

	private void SetAgeIndex(int idx)
	{
		_appearance.Age = AgeKeys[Math.Clamp(idx, 0, AgeKeys.Length - 1)];
		if (!IsAdultAge(_appearance.Age)) _canRomance = false;
	}

	private void ToggleTrait(string trait)
	{
		for (int i = 0; i < _selectedTraits.Count; i++)
		{
			if (string.Equals(_selectedTraits[i], trait, StringComparison.OrdinalIgnoreCase))
			{
				_selectedTraits.RemoveAt(i);
				_traitsVersion++;
				Game1.playSound("smallSelect");
				return;
			}
		}
		if (_selectedTraits.Count >= CustomNpcStudioRules.MaxTraits)
		{
			Game1.playSound("cancel");
			SetStatus(Tr.Get("studio.err.maxTraits", "最多选择 3 项性格特质，请先取消一项。"), true);
			return;
		}
		_selectedTraits.Add(trait);
		_traitsVersion++;
		Game1.playSound("coin");
	}

	private void CycleOccupationPreset()
	{
		if (_occupationPresets.Count == 0) return;
		_occupationCycleIdx = (_occupationCycleIdx + 1) % _occupationPresets.Count;
		_occupationInput.Text = _occupationPresets[_occupationCycleIdx];
		Game1.playSound("smallSelect");
	}

	private void LoadExistingDraft(CustomNpcDraft draft, int index)
	{
		_draftIndex = index;
		_editingOriginalNpcId = CustomNpcStudioRules.SanitizeNpcId(draft.NpcId);
		LoadDraft(draft);
	}

	private void StartNewDraft()
	{
		_draftIndex = -1;
		_editingOriginalNpcId = null;
		LoadDraft(CreateStarterDraft());
		Game1.playSound("smallSelect");
	}

	private int FindSavedDraftIndex(string? npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId)) return -1;
		string norm = CustomNpcStudioRules.SanitizeNpcId(npcId);
		for (int i = 0; i < _savedDrafts.Count; i++)
		{
			if (string.Equals(_savedDrafts[i].NpcId, norm, StringComparison.OrdinalIgnoreCase)) return i;
		}
		return -1;
	}

	private void SyncDraftIndexFromId(string npcId) => _draftIndex = FindSavedDraftIndex(npcId);

	private void RefreshSavedDrafts()
	{
		_savedDrafts = Ctx.LoadCustomNpcDrafts?.Invoke() ?? Array.Empty<CustomNpcDraft>();
		_savedDraftsVersion++;
	}

	private FieldSet ActiveFields() => _activeTab switch { StudioTab.Appearance => _appearFields, StudioTab.Persona => _personaFields, _ => _trialFields };

	private void BlurAllInputs() { CancelSliderDrag(); _appearFields.BlurAll(); _personaFields.BlurAll(); _trialFields.BlurAll(); _importFields.BlurAll(); }

	private void SetStatus(string msg, bool isError) { _statusMsg = ShellText.Clean(msg); _statusError = isError; _statusUntilTick = Game1.ticks + 300; }

	private bool HasStatusBanner() => _statusMsg.Length > 0 && Game1.ticks < _statusUntilTick;

	private void DrawStatusBanner(SpriteBatch b, Rectangle r)
	{
		Color fill = _statusError ? Hearth.RosePale : Hearth.LeafPale;
		Color border = _statusError ? Hearth.Berry : Hearth.LeafDeep;
		Hearth.Bordered(b, r, fill, border, 8, 2);
		Hearth.InkMiddle(b, Hearth.Truncate(_statusMsg, Math.Max(80, r.Width - 24), 0.74f), r, border, 0.74f);
	}

	private void AddFocus(Rectangle bounds, string name)
	{
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count) { cc = _focusPool[_focusPoolCursor]; cc.bounds = bounds; cc.name = name; }
		else { cc = new ClickableComponent(bounds, name); _focusPool.Add(cc); }
		_focusPoolCursor++;
		cc.myID = _focusIdSeq++;
		cc.upNeighborID = cc.downNeighborID = cc.leftNeighborID = cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		_focusTargets.Add(cc);
	}

	private static void DisposeTex(ref Texture2D? tex) { if (tex != null && !tex.IsDisposed) tex.Dispose(); tex = null; }
	private void DisposeTextures() { DisposeTex(ref _spriteSheet); DisposeTex(ref _portraitSheet); DisposeRosterThumbnails(); _hasSpriteBakeKey = false; _hasPortraitBakeKey = false; }
	private static bool IsAdultAge(string? age) => string.Equals(age, "Adult", StringComparison.OrdinalIgnoreCase);

	private static string[] BuildIndexedNames(string prefix, int count)
	{
		string[] arr = new string[count];
		for (int i = 0; i < count; i++) arr[i] = prefix + i;
		return arr;
	}

	private static int IndexOfIgnoreCase(string[] arr, string val)
	{
		for (int i = 0; i < arr.Length; i++) if (string.Equals(arr[i], val, StringComparison.OrdinalIgnoreCase)) return i;
		return 0;
	}

	private static bool ContainsIgnoreCase(List<string> list, string item)
	{
		for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], item, StringComparison.OrdinalIgnoreCase)) return true;
		return false;
	}

	private static CustomNpcDraft CreateStarterDraft() => CustomNpcStudioRules.CreateStarterDraft();
}
