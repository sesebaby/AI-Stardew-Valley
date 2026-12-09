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
/// PersonaStudioPage 的「外观定制」页签（partial）：
/// 1:1 对齐星露谷 1.6 原版创建角色体验（随机骰子、性别、年龄层与儿童保护锁、原版/Mod 肤色/发型/上衣/裤装/配饰步进、
/// 原版 ColorPicker HSV 三套可点击拖拽调色条、原版像素头像/借用村民立绘切换、自定义 PNG 散图路径）。
/// </summary>
internal sealed partial class PersonaStudioPage
{
	private readonly record struct SpriteBakeKey(
		bool UseVanilla,
		string Gender,
		int VanillaSkin,
		int VanillaHair,
		string VanillaShirtId,
		string VanillaPantsId,
		int VanillaAccessory,
		string EyeHex,
		string HairHex,
		string PantsHex,
		int LegacySkin,
		int LegacyHairS,
		int LegacyHairC,
		int LegacyOutS,
		int LegacyOutC,
		int LegacyAcc,
		string SpritePath);

	private readonly record struct PortraitBakeKey(
		bool UseVanilla,
		string Gender,
		int VanillaSkin,
		int VanillaHair,
		string VanillaShirtId,
		int VanillaAccessory,
		string EyeHex,
		string HairHex,
		string PortraitMode,
		string PortraitTemplateNpc,
		int LegacySkin,
		int LegacyHairS,
		int LegacyHairC,
		int LegacyOutS,
		int LegacyOutC,
		int LegacyAcc,
		string PortraitPath);

	private const int StepGender = 0;
	private const int StepAge = 1;
	private const int StepSkin = 2;
	private const int StepHair = 3;
	private const int StepShirt = 4;
	private const int StepPants = 5;
	private const int StepAccessory = 6;
	private const int StepPortraitMode = 7;
	private const int StepPortraitTemplate = 8;
	private const int StepSchedule = 9;
	private const int TotalStepperCount = 10;

	private const int PickerEye = 0;
	private const int PickerHair = 1;
	private const int PickerPants = 2;
	private const int PickerCount = 3;
	private const int HsvChunks = 24;
	private const double SliderBakeThrottleMs = 100.0;

	private static readonly Rectangle VanillaDiceSource = new(381, 361, 10, 10);
	private static readonly Rectangle VanillaSliderKnobSource = new(64, 256, 32, 32);

	private static readonly HashSet<string> MaleSkipRandomShirts = new(StringComparer.Ordinal)
	{
		"1056", "1057", "1070", "1046", "1040", "1060", "1090", "1051",
		"1082", "1107", "1080", "1083", "1092", "1072", "1076", "1041"
	};

	private static readonly int[] FemaleFriendlyAccessories =
	{
		6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 22, 23, 24, 25, 26, 27, 28, 29
	};

	private static readonly string[] NumberStrings = BuildNumberStrings();
	private static readonly string[] SkinIndexLabels = BuildRatioLabels(CustomNpcStudioRules.VanillaSkinCount);
	private static readonly string[] AccessoryIndexLabels = BuildRatioLabels(CustomNpcStudioRules.VanillaAccessoryCount);
	private static readonly Color[] HueChunkColors = BuildHueChunkColors();
	private static readonly string[] ColorRandFocusNames = { "studio_color_rand_0", "studio_color_rand_1", "studio_color_rand_2" };
	private static readonly string[,] HsvSliderFocusNames =
	{
		{ "studio_hsv_0_0", "studio_hsv_0_1", "studio_hsv_0_2" },
		{ "studio_hsv_1_0", "studio_hsv_1_1", "studio_hsv_1_2" },
		{ "studio_hsv_2_0", "studio_hsv_2_1", "studio_hsv_2_2" }
	};

	private sealed class HsvPickerState
	{
		public int Hue;
		public int Sat;
		public int Val;
		public Color CurrentColor;
		public string LastHex = "";
		public readonly Color[] SatChunks = new Color[HsvChunks];
		public readonly Color[] ValChunks = new Color[HsvChunks];
	}

	private readonly HsvPickerState[] _hsvPickers =
	{
		new(),
		new(),
		new()
	};

	private readonly Rectangle[,] _sliderTrackBounds = new Rectangle[PickerCount, 3];
	private readonly Rectangle[,] _sliderRowBounds = new Rectangle[PickerCount, 3];
	private readonly Action[,] _sliderClickActions = new Action[PickerCount, 3];
	private readonly Action[] _sliderRandomActions = new Action[PickerCount];
	private readonly List<int> _hairCandidatesScratch = new(64);
	private readonly List<string> _shirtCandidatesScratch = new(128);
	private Action _randomizeAppearAction = NoOpAction;

	private int _dragPicker = -1;
	private int _dragChannel = -1;
	private double _lastSliderBakeMs;
	private bool _artPendingThrottle;
	private VanillaCreatorCatalog? _fallbackCatalog;

	// 零堆分配值标签缓存（仅在对应字段或语言变更时重建）
	private int _hairValCacheId = int.MinValue;
	private int _hairValCacheCount = -1;
	private string _hairValCacheText = "";

	private string _shirtValCacheId = "";
	private int _shirtValCacheCount = -1;
	private LocalizedContentManager.LanguageCode _shirtValCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private string _shirtValCacheText = "";

	private string _pantsValCacheId = "";
	private int _pantsValCacheCount = -1;
	private LocalizedContentManager.LanguageCode _pantsValCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private string _pantsValCacheText = "";

	private string _tplValCacheId = "";
	private int _tplValCacheCount = -1;
	private LocalizedContentManager.LanguageCode _tplValCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private string _tplValCacheText = "";

	// 外观页本地化标签缓存
	private string _randomizeLabel = "";
	private string _accNoneLabel = "";
	private string _portraitSectionLabel = "";
	private string _portraitModeVanillaLabel = "";
	private string _portraitModeTemplateLabel = "";
	private string _portraitTemplateNoneLabel = "";
	private string _colorRandomLabel = "";
	private string[] _colorPickerTitles = Array.Empty<string>();
	private string[] _hsvChannelLabels = Array.Empty<string>();

	private void InitAppearanceControls()
	{
		_randomizeAppearAction = RandomizeVanillaAppearance;
		for (int p = 0; p < PickerCount; p++)
		{
			int pickerIdx = p;
			_sliderRandomActions[p] = () => RandomizeSingleColor(pickerIdx);
			for (int c = 0; c < 3; c++)
			{
				int channelIdx = c;
				_sliderClickActions[p, c] = () => OnSliderTrackClicked(pickerIdx, channelIdx);
			}
		}
	}

	private void RefreshAppearanceLocalizedLabels()
	{
		_randomizeLabel = Tr.Get("studio.btn.randomize", "随机外形");
		_accNoneLabel = Tr.Get("studio.acc.none", "无");
		_portraitSectionLabel = Tr.Get("studio.portraitSection", "立绘与头像风格");
		_portraitModeVanillaLabel = Tr.Get("studio.portraitMode.vanillaHead", "原版像素头像");
		_portraitModeTemplateLabel = Tr.Get("studio.portraitMode.villagerTemplate", "借用村民立绘");
		_portraitTemplateNoneLabel = Tr.Get("studio.portraitTemplate.none", "（暂无可用村民立绘）");
		_colorRandomLabel = Tr.Get("studio.color.random", "随机");
		_colorPickerTitles = new[]
		{
			Tr.Get("studio.field.eyeColor", "瞳色"),
			Tr.Get("studio.field.hairColor", "发色"),
			Tr.Get("studio.field.pantsColor", "裤色")
		};
		_hsvChannelLabels = new[]
		{
			Tr.Get("studio.color.hue", "色相"),
			Tr.Get("studio.color.sat", "饱和"),
			Tr.Get("studio.color.val", "亮度")
		};
	}

	private VanillaCreatorCatalog GetVanillaCatalog()
	{
		VanillaCreatorCatalog? cat = Ctx.GetStudioVanillaCatalog?.Invoke();
		if (cat != null)
		{
			return cat;
		}
		return _fallbackCatalog ??= VanillaCreatorCatalog.CreateFallback();
	}

	private void SyncAllHsvPickersFromAppearance()
	{
		SyncPickerFromHex(PickerEye, _appearance.VanillaEyeColorHex, CustomNpcStudioRules.DefaultVanillaEyeColorHex);
		SyncPickerFromHex(PickerHair, _appearance.VanillaHairColorHex, CustomNpcStudioRules.DefaultVanillaHairColorHex);
		SyncPickerFromHex(PickerPants, _appearance.VanillaPantsColorHex, CustomNpcStudioRules.DefaultVanillaPantsColorHex);
	}

	private void SyncPickerFromHex(int pickerIdx, string? hex, string fallbackHex)
	{
		HsvPickerState st = _hsvPickers[pickerIdx];
		if (!string.IsNullOrEmpty(st.LastHex) && string.Equals(st.LastHex, hex, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		string norm = CustomNpcStudioRules.NormalizeHexColor(hex, fallbackHex);
		if (string.Equals(st.LastHex, norm, StringComparison.Ordinal))
		{
			return;
		}
		Color c = VanillaFarmerArtBuilder.ParseHexOrDefault(norm, Color.White);
		ColorPicker.RGBtoHSV(c.R, c.G, c.B, out float h, out float s, out float v);
		if (float.IsNaN(h) || float.IsInfinity(h) || h < 0f) h = 0f;
		if (float.IsNaN(s) || float.IsInfinity(s)) s = 0f;
		if (float.IsNaN(v) || float.IsInfinity(v)) v = 0f;

		st.Hue = Math.Clamp((int)MathF.Round(h / 360f * 99f), 0, 99);
		st.Sat = Math.Clamp((int)MathF.Round(s * 99f), 0, 99);
		st.Val = Math.Clamp((int)MathF.Round(v / 255f * 99f), 0, 99);
		st.CurrentColor = c;
		st.LastHex = norm;
		RebuildPickerGradients(st);
	}

	private void ApplyPickerToAppearance(int pickerIdx, bool immediateBake)
	{
		HsvPickerState st = _hsvPickers[pickerIdx];
		Color c = ColorPicker.HsvToRgb(st.Hue / 100.0 * 360.0, st.Sat / 99.0, st.Val / 99.0);
		string hex = CustomNpcStudioRules.FormatHexColor(c.R, c.G, c.B);
		st.CurrentColor = c;
		st.LastHex = hex;
		RebuildPickerGradients(st);

		switch (pickerIdx)
		{
		case PickerEye: _appearance.VanillaEyeColorHex = hex; break;
		case PickerHair: _appearance.VanillaHairColorHex = hex; break;
		case PickerPants: _appearance.VanillaPantsColorHex = hex; break;
		}
		_appearance.UseVanillaCreator = true;
		_summaryDirty = true;

		if (immediateBake)
		{
			_artPendingThrottle = false;
			_artDirty = true;
			_lastSliderBakeMs = NowMs();
			EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		}
		else
		{
			double now = NowMs();
			if (now - _lastSliderBakeMs >= SliderBakeThrottleMs)
			{
				_lastSliderBakeMs = now;
				_artPendingThrottle = false;
				_artDirty = true;
				EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
			}
			else
			{
				_artPendingThrottle = true;
			}
		}
	}

	private static void RebuildPickerGradients(HsvPickerState st)
	{
		double hDeg = st.Hue / 100.0 * 360.0;
		double sFrac = st.Sat / 99.0;
		double vFrac = st.Val / 99.0;
		for (int i = 0; i < HsvChunks; i++)
		{
			double frac = i / (double)(HsvChunks - 1);
			st.SatChunks[i] = ColorPicker.HsvToRgb(hDeg, frac, vFrac);
			st.ValChunks[i] = ColorPicker.HsvToRgb(hDeg, sFrac, frac);
		}
	}

	public override void OnLeftClickHeld(int x, int y)
	{
		if (_dragPicker < 0 || _dragChannel < 0 || _activeTab != StudioTab.Appearance || _narrowPreview || ModalActive)
		{
			return;
		}
		Rectangle track = _sliderTrackBounds[_dragPicker, _dragChannel];
		if (track.Width <= 1)
		{
			return;
		}
		int nextVal = ComputeSliderValue(track, x);
		HsvPickerState st = _hsvPickers[_dragPicker];
		if (SetChannelValue(st, _dragChannel, nextVal))
		{
			ApplyPickerToAppearance(_dragPicker, immediateBake: false);
		}
	}

	public override void OnReleaseLeftClick(int x, int y)
	{
		if (_dragPicker < 0)
		{
			return;
		}
		_dragPicker = -1;
		_dragChannel = -1;
		if (_artPendingThrottle)
		{
			_artPendingThrottle = false;
			_artDirty = true;
			_lastSliderBakeMs = NowMs();
			EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		}
	}

	private void CancelSliderDrag()
	{
		_dragPicker = -1;
		_dragChannel = -1;
	}

	private void OnSliderTrackClicked(int pickerIdx, int channelIdx)
	{
		BlurAllInputs();
		Rectangle track = _sliderTrackBounds[pickerIdx, channelIdx];
		if (track.Width <= 1)
		{
			return;
		}
		_dragPicker = pickerIdx;
		_dragChannel = channelIdx;
		int nextVal = ComputeSliderValue(track, Game1.getMouseX());
		HsvPickerState st = _hsvPickers[pickerIdx];
		SetChannelValue(st, channelIdx, nextVal);
		ApplyPickerToAppearance(pickerIdx, immediateBake: true);
		Game1.playSound("smallSelect");
	}

	private bool TryHandleAppearanceGamepadSlider(Buttons b)
	{
		if (_activeTab != StudioTab.Appearance || _narrowPreview || ModalActive)
		{
			return false;
		}
		int delta = b switch
		{
			Buttons.DPadLeft or Buttons.LeftThumbstickLeft => -5,
			Buttons.DPadRight or Buttons.LeftThumbstickRight => 5,
			_ => 0
		};
		if (delta == 0)
		{
			return false;
		}
		int mx = Game1.getMouseX(), my = Game1.getMouseY();
		for (int p = 0; p < PickerCount; p++)
		{
			for (int c = 0; c < 3; c++)
			{
				if (_sliderRowBounds[p, c].Contains(mx, my))
				{
					HsvPickerState st = _hsvPickers[p];
					int cur = GetChannelValue(st, c);
					int next = Math.Clamp(cur + delta, 0, 99);
					if (SetChannelValue(st, c, next))
					{
						ApplyPickerToAppearance(p, immediateBake: true);
						Game1.playSound("smallSelect");
					}
					return true;
				}
			}
		}
		return false;
	}

	private void StepAppearanceField(int fieldIdx, int dir)
	{
		VanillaCreatorCatalog catalog = GetVanillaCatalog();
		switch (fieldIdx)
		{
		case StepGender:
			_appearance.Gender = GenderKeys[(IndexOfIgnoreCase(GenderKeys, _appearance.Gender) + GenderKeys.Length + dir) % GenderKeys.Length];
			_artDirty = true;
			break;
		case StepAge:
			SetAgeIndex((IndexOfIgnoreCase(AgeKeys, _appearance.Age) + AgeKeys.Length + dir) % AgeKeys.Length);
			break;
		case StepSkin:
			_appearance.UseVanillaCreator = true;
			_appearance.VanillaSkin = (_appearance.VanillaSkin + CustomNpcStudioRules.VanillaSkinCount + dir) % CustomNpcStudioRules.VanillaSkinCount;
			_artDirty = true;
			break;
		case StepHair:
			_appearance.UseVanillaCreator = true;
			if (catalog.HairIds.Count > 0)
			{
				int idx = FindHairIndex(catalog.HairIds, _appearance.VanillaHair);
				idx = (idx + catalog.HairIds.Count + dir) % catalog.HairIds.Count;
				_appearance.VanillaHair = catalog.HairIds[idx];
			}
			_artDirty = true;
			break;
		case StepShirt:
			_appearance.UseVanillaCreator = true;
			if (catalog.Shirts.Count > 0)
			{
				int idx = FindOptionIndex(catalog.Shirts, _appearance.VanillaShirtId);
				idx = (idx + catalog.Shirts.Count + dir) % catalog.Shirts.Count;
				_appearance.VanillaShirtId = catalog.Shirts[idx].Id;
			}
			_artDirty = true;
			break;
		case StepPants:
			_appearance.UseVanillaCreator = true;
			if (catalog.Pants.Count > 0)
			{
				int idx = FindOptionIndex(catalog.Pants, _appearance.VanillaPantsId);
				idx = (idx + catalog.Pants.Count + dir) % catalog.Pants.Count;
				_appearance.VanillaPantsId = catalog.Pants[idx].Id;
			}
			_artDirty = true;
			break;
		case StepAccessory:
			_appearance.UseVanillaCreator = true;
			{
				int total = CustomNpcStudioRules.VanillaAccessoryCount + 1; // -1..29
				int cur = Math.Clamp(_appearance.VanillaAccessory, -1, CustomNpcStudioRules.VanillaAccessoryCount - 1) + 1;
				_appearance.VanillaAccessory = ((cur + total + dir) % total) - 1;
			}
			_artDirty = true;
			break;
		case StepPortraitMode:
			{
				bool isTemplate = string.Equals(_appearance.PortraitMode, CustomNpcStudioRules.PortraitModeVillagerTemplate, StringComparison.OrdinalIgnoreCase);
				if (isTemplate)
				{
					_appearance.PortraitMode = CustomNpcStudioRules.PortraitModeVanillaHead;
				}
				else
				{
					_appearance.PortraitMode = CustomNpcStudioRules.PortraitModeVillagerTemplate;
					if (string.IsNullOrWhiteSpace(_appearance.PortraitTemplateNpc) && catalog.VillagerPortraitTemplates.Count > 0)
					{
						_appearance.PortraitTemplateNpc = catalog.VillagerPortraitTemplates[0].Id;
					}
				}
			}
			_artDirty = true;
			break;
		case StepPortraitTemplate:
			if (catalog.VillagerPortraitTemplates.Count > 0)
			{
				int idx = FindOptionIndex(catalog.VillagerPortraitTemplates, _appearance.PortraitTemplateNpc);
				idx = (idx + catalog.VillagerPortraitTemplates.Count + dir) % catalog.VillagerPortraitTemplates.Count;
				_appearance.PortraitTemplateNpc = catalog.VillagerPortraitTemplates[idx].Id;
				_artDirty = true;
			}
			break;
		}

		_summaryDirty = true;
		if (_artDirty)
		{
			EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		}
	}

	private void RandomizeVanillaAppearance()
	{
		BlurAllInputs();
		VanillaCreatorCatalog catalog = GetVanillaCatalog();
		Random rng = Game1.random ?? Random.Shared;
		bool isMale = !string.Equals(_appearance.Gender, "Female", StringComparison.OrdinalIgnoreCase);

		_appearance.UseVanillaCreator = true;
		int prevSkin = _appearance.VanillaSkin;
		bool naturalSkin = rng.NextDouble() < 0.85;
		int nextSkin = naturalSkin ? rng.Next(6) : rng.Next(CustomNpcStudioRules.VanillaSkinCount);
		if (CustomNpcStudioRules.VanillaSkinCount > 1 && nextSkin == prevSkin)
		{
			nextSkin = naturalSkin
				? (nextSkin + 1) % 6
				: (nextSkin + 1) % CustomNpcStudioRules.VanillaSkinCount;
		}
		_appearance.VanillaSkin = nextSkin;

		if (catalog.HairIds.Count > 0)
		{
			int prevHair = _appearance.VanillaHair;
			int pickedHair = -1;
			// 按原版 CharacterCustomization 习惯在同性别区间优先随机（男性含 0..15 与 108..117，女性含 16..40），并避开当前发型
			if (rng.NextDouble() < 0.75)
			{
				_hairCandidatesScratch.Clear();
				for (int i = 0; i < catalog.HairIds.Count; i++)
				{
					int id = catalog.HairIds[i];
					bool match = isMale
						? ((id >= 0 && id <= 15) || (id >= 108 && id <= 117))
						: (id >= 16 && id <= 40);
					if (match)
					{
						_hairCandidatesScratch.Add(id);
					}
				}
				if (_hairCandidatesScratch.Count > 1 || (_hairCandidatesScratch.Count == 1 && _hairCandidatesScratch[0] != prevHair))
				{
					int idx = rng.Next(_hairCandidatesScratch.Count);
					if (_hairCandidatesScratch.Count > 1 && _hairCandidatesScratch[idx] == prevHair)
					{
						idx = (idx + 1) % _hairCandidatesScratch.Count;
					}
					pickedHair = _hairCandidatesScratch[idx];
				}
			}
			if (pickedHair < 0)
			{
				int idx = rng.Next(catalog.HairIds.Count);
				if (catalog.HairIds.Count > 1 && catalog.HairIds[idx] == prevHair)
				{
					idx = (idx + 1) % catalog.HairIds.Count;
				}
				pickedHair = catalog.HairIds[idx];
			}
			_appearance.VanillaHair = pickedHair;
		}

		if (catalog.Shirts.Count > 0)
		{
			string prevShirt = _appearance.VanillaShirtId;
			_shirtCandidatesScratch.Clear();
			for (int i = 0; i < catalog.Shirts.Count; i++)
			{
				string id = catalog.Shirts[i].Id;
				if (isMale && MaleSkipRandomShirts.Contains(id))
				{
					continue;
				}
				_shirtCandidatesScratch.Add(id);
			}
			if (_shirtCandidatesScratch.Count == 0)
			{
				for (int i = 0; i < catalog.Shirts.Count; i++)
				{
					_shirtCandidatesScratch.Add(catalog.Shirts[i].Id);
				}
			}
			int idx = rng.Next(_shirtCandidatesScratch.Count);
			if (_shirtCandidatesScratch.Count > 1 && string.Equals(_shirtCandidatesScratch[idx], prevShirt, StringComparison.OrdinalIgnoreCase))
			{
				idx = (idx + 1) % _shirtCandidatesScratch.Count;
			}
			_appearance.VanillaShirtId = _shirtCandidatesScratch[idx];
		}

		if (catalog.Pants.Count > 0)
		{
			string prevPants = _appearance.VanillaPantsId;
			int idx = rng.Next(catalog.Pants.Count);
			if (catalog.Pants.Count > 1 && string.Equals(catalog.Pants[idx].Id, prevPants, StringComparison.OrdinalIgnoreCase))
			{
				idx = (idx + 1) % catalog.Pants.Count;
			}
			_appearance.VanillaPantsId = catalog.Pants[idx].Id;
		}

		if (rng.NextDouble() < 0.48)
		{
			_appearance.VanillaAccessory = -1;
		}
		else if (isMale)
		{
			_appearance.VanillaAccessory = rng.Next(CustomNpcStudioRules.VanillaAccessoryCount);
		}
		else
		{
			_appearance.VanillaAccessory = FemaleFriendlyAccessories[rng.Next(FemaleFriendlyAccessories.Length)];
		}

		_appearance.VanillaEyeColorHex = GenerateHarmoniousHex(rng, minSat: 0.28, maxSat: 0.78, minVal: 0.25, maxVal: 0.72);
		_appearance.VanillaHairColorHex = GenerateHarmoniousHex(rng, minSat: 0.20, maxSat: 0.85, minVal: 0.16, maxVal: 0.86);
		_appearance.VanillaPantsColorHex = GenerateHarmoniousHex(rng, minSat: 0.22, maxSat: 0.78, minVal: 0.24, maxVal: 0.82);

		SyncAllHsvPickersFromAppearance();
		_artPendingThrottle = false;
		_artDirty = true;
		_summaryDirty = true;
		EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		Game1.playSound("drumkit6");
	}

	private void RandomizeSingleColor(int pickerIdx)
	{
		BlurAllInputs();
		Random rng = Game1.random ?? Random.Shared;
		string hex = pickerIdx switch
		{
			PickerEye => GenerateHarmoniousHex(rng, 0.28, 0.82, 0.26, 0.76),
			PickerHair => GenerateHarmoniousHex(rng, 0.18, 0.88, 0.14, 0.90),
			_ => GenerateHarmoniousHex(rng, 0.20, 0.80, 0.22, 0.85)
		};
		switch (pickerIdx)
		{
		case PickerEye: _appearance.VanillaEyeColorHex = hex; break;
		case PickerHair: _appearance.VanillaHairColorHex = hex; break;
		case PickerPants: _appearance.VanillaPantsColorHex = hex; break;
		}
		SyncPickerFromHex(pickerIdx, hex, hex);
		_appearance.UseVanillaCreator = true;
		_artPendingThrottle = false;
		_artDirty = true;
		_summaryDirty = true;
		EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice);
		Game1.playSound("drumkit6");
	}

	private int DrawAppearanceTab(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits)
	{
		VanillaCreatorCatalog catalog = GetVanillaCatalog();
		SyncAllHsvPickersFromAppearance();

		// 1. 顶部快捷行：随机外形（原版骰子图标）+ 性别 + 年龄层（含儿童保护锁）
		int gIdx = IndexOfIgnoreCase(GenderKeys, _appearance.Gender);
		int randW = Math.Clamp((int)Math.Ceiling(Hearth.Width(_randomizeLabel, 0.76f)) + 52, 148, 240);
		int genderLabelW = Math.Clamp((int)Math.Ceiling(Hearth.Width(_stepperLabels[StepGender], 0.76f)) + 12, 56, 176);
		int maxGenderValW = 0;
		for (int i = 0; i < _genderLabels.Length; i++)
		{
			maxGenderValW = Math.Max(maxGenderValW, (int)Math.Ceiling(Hearth.Width(_genderLabels[i], 0.74f)));
		}
		const int topGap = 12;
		int minGenderStepperW = genderLabelW + 90 + Math.Clamp(maxGenderValW + 18, 96, 160);
		if (w >= randW + topGap + minGenderStepperW)
		{
			const int rowH = 38;
			if (y + rowH >= clip.Y && y <= clip.Bottom)
			{
				Rectangle randBtn = new Rectangle(x, y + 1, randW, 36);
				DrawRandomizeButton(b, randBtn, clip, hits);

				int gx = randBtn.Right + topGap;
				int gw = Math.Max(180, x + w - gx);
				DrawStepperRowCore(b, gx, y, gw, clip, hits, _stepperLabels[StepGender], _genderLabels[gIdx], null, StepGender,
					labelRatioPct: 26, minLabelW: genderLabelW, maxLabelW: genderLabelW);
			}
			y += rowH + 6;
		}
		else
		{
			if (y + 38 >= clip.Y && y <= clip.Bottom)
			{
				DrawRandomizeButton(b, new Rectangle(x, y + 1, w, 36), clip, hits);
			}
			y += 44;
			int narrowMinLabelW = Math.Clamp(genderLabelW, 84, Math.Max(84, w - 160));
			y = DrawStepperRowCore(b, x, y, w, clip, hits, _stepperLabels[StepGender], _genderLabels[gIdx], null, StepGender,
				labelRatioPct: 32, minLabelW: narrowMinLabelW, maxLabelW: 176);
		}

		int aIdx = IndexOfIgnoreCase(AgeKeys, _appearance.Age);
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepAge], _ageLabels[aIdx], null, StepAge);

		if (!IsAdultAge(_appearance.Age))
		{
			int lockW = Math.Max(100, w - 24);
			if (_lockCacheW != lockW || !string.Equals(_lockCacheAge, _appearance.Age, StringComparison.Ordinal) || _lockCacheLang != _langCache)
			{
				_lockCacheW = lockW;
				_lockCacheAge = _appearance.Age;
				_lockCacheLang = _langCache;
				_lockLines = Hearth.WrapLines(_childLockMsg, lockW, 0.7f);
			}
			int lh = Hearth.LineHeight(0.7f);
			Rectangle lockBox = new Rectangle(x, y, w, Math.Max(36, _lockLines.Count * lh + 14));
			if (lockBox.Bottom >= clip.Y && lockBox.Y <= clip.Bottom)
			{
				Hearth.Bordered(b, lockBox, Hearth.AmberPale, Hearth.Amber, 8, 2);
				for (int i = 0; i < _lockLines.Count; i++)
				{
					Hearth.Ink(b, _lockLines[i], new Vector2(lockBox.X + 12, lockBox.Y + 7 + i * lh), Hearth.Quill, 0.7f);
				}
			}
			y = lockBox.Bottom + 8;
		}

		// 2. 原版部件步进器：肤色 / 发型 / 上衣 / 裤装 / 配饰
		int skinIdx = Math.Clamp(_appearance.VanillaSkin, 0, CustomNpcStudioRules.VanillaSkinCount - 1);
		Color skinSwatch = skinIdx < catalog.SkinSwatches.Count
			? catalog.SkinSwatches[skinIdx]
			: VanillaCreatorCatalog.FallbackSkinSwatches[skinIdx];
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepSkin], SkinIndexLabels[skinIdx], skinSwatch, StepSkin);

		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepHair], GetHairValueLabel(catalog), null, StepHair);
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepShirt], GetShirtValueLabel(catalog), null, StepShirt);
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepPants], GetPantsValueLabel(catalog), null, StepPants);

		int acc = Math.Clamp(_appearance.VanillaAccessory, -1, CustomNpcStudioRules.VanillaAccessoryCount - 1);
		string accLabel = acc < 0 ? _accNoneLabel : AccessoryIndexLabels[acc];
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepAccessory], accLabel, null, StepAccessory);

		// 3. 原版三套 HSV 调色滑条（瞳色 / 发色 / 裤色）
		y += 4;
		int maxHsvLabelW = 0;
		for (int c = 0; c < _hsvChannelLabels.Length; c++)
		{
			maxHsvLabelW = Math.Max(maxHsvLabelW, (int)Math.Ceiling(Hearth.Width(_hsvChannelLabels[c], 0.68f)));
		}
		int hsvLabelW = Math.Clamp(maxHsvLabelW + 14, 48, 108);
		for (int p = 0; p < PickerCount; p++)
		{
			y = DrawHsvColorCard(b, x, y, w, clip, hits, p, hsvLabelW);
		}

		// 4. 立绘风格选择（原版像素头像 / 借用村民立绘）
		y += 4;
		if (y + 2 >= clip.Y && y <= clip.Bottom) Hearth.HLine(b, x, y, w, Hearth.Seam, 2);
		y += 10;
		int portHdrLh = Hearth.LineHeight(0.8f);
		if (y + portHdrLh >= clip.Y && y <= clip.Bottom)
		{
			Hearth.InkBold(b, Hearth.Truncate(_portraitSectionLabel, w, 0.8f), new Vector2(x, y), Hearth.Quill, 0.8f);
		}
		y += portHdrLh + 6;

		bool useTemplate = string.Equals(_appearance.PortraitMode, CustomNpcStudioRules.PortraitModeVillagerTemplate, StringComparison.OrdinalIgnoreCase);
		y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepPortraitMode],
			useTemplate ? _portraitModeTemplateLabel : _portraitModeVanillaLabel, null, StepPortraitMode);

		if (useTemplate)
		{
			y = DrawStepperRow(b, x, y, w, clip, hits, _stepperLabels[StepPortraitTemplate],
				GetPortraitTemplateValueLabel(catalog), null, StepPortraitTemplate);
		}

		// 5. 可选：自定义 PNG 散图路径
		y += 6;
		if (y + 2 >= clip.Y && y <= clip.Bottom) Hearth.HLine(b, x, y, w, Hearth.Seam, 2);
		y += 10;
		int hdrLh = Hearth.LineHeight(0.8f);
		if (y + hdrLh >= clip.Y && y <= clip.Bottom)
		{
			Hearth.InkBold(b, Hearth.Truncate(_customPngHeader, w, 0.8f), new Vector2(x, y), Hearth.Quill, 0.8f);
		}
		y += hdrLh + 6;

		y = DrawCustomPngRow(b, x, y, w, clip, hits, _spritePngInput, _customSpriteLabel, isSprite: true);
		return DrawCustomPngRow(b, x, y, w, clip, hits, _portraitPngInput, _customPortraitLabel, isSprite: false);
	}

	private void DrawRandomizeButton(SpriteBatch b, Rectangle r, Rectangle clip, Hits hits)
	{
		bool hover = Hearth.Hover(r, clip);
		Rectangle plate = hover ? new Rectangle(r.X, r.Y - 2, r.Width, r.Height) : r;
		Hearth.Plate(b, plate, hover ? Hearth.PlankLit : Hearth.Honey);

		const int iconSize = 20;
		const int iconGap = 8;
		string text = Hearth.Truncate(_randomizeLabel, Math.Max(40, plate.Width - iconSize - iconGap - 18), 0.76f);
		int textW = (int)Hearth.Width(text, 0.76f);
		int contentW = iconSize + iconGap + textW;
		int startX = plate.X + Math.Max(8, (plate.Width - contentW) / 2);
		int iconY = plate.Center.Y - iconSize / 2;
		b.Draw(Game1.mouseCursors, new Rectangle(startX, iconY, iconSize, iconSize), VanillaDiceSource, Color.White);
		Hearth.InkBold(b, text, new Vector2(startX + iconSize + iconGap, plate.Center.Y - Hearth.LineHeight(0.76f) / 2 + 1), Hearth.Quill, 0.76f);

		hits.Add(r, _randomizeAppearAction, clip);
		AddFocus(r, "studio_randomize");
	}

	private int DrawHsvColorCard(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits, int pickerIdx, int labelW)
	{
		const int headerH = 28;
		const int sliderRowH = 24;
		const int cardPad = 10;
		const int cardH = cardPad + headerH + 4 + sliderRowH * 3 + cardPad;

		Rectangle card = new Rectangle(x, y, w, cardH);
		if (card.Bottom < clip.Y || card.Y > clip.Bottom)
		{
			for (int c = 0; c < 3; c++)
			{
				_sliderTrackBounds[pickerIdx, c] = Rectangle.Empty;
				_sliderRowBounds[pickerIdx, c] = Rectangle.Empty;
			}
			return card.Bottom + 8;
		}

		HsvPickerState st = _hsvPickers[pickerIdx];
		Hearth.Bordered(b, card, Hearth.Parchment, Hearth.Seam, 8, 1);

		// 标题 + 色块 + Hex + 单色随机按钮
		int hx = card.X + 12;
		int hy = card.Y + cardPad;
		Rectangle sw = new Rectangle(hx, hy + 2, 22, 22);
		Hearth.Bordered(b, sw, st.CurrentColor, Hearth.Bark, 4, 2);

		int randW = Math.Clamp((int)Math.Ceiling(Hearth.Width(_colorRandomLabel, 0.68f)) + 24, 56, 116);
		Rectangle randBtn = new Rectangle(card.Right - 10 - randW, hy, randW, 26);

		int titleX = sw.Right + 8;
		int hexW = (int)Hearth.Width(st.LastHex, 0.66f);
		bool showHex = randBtn.X - titleX > hexW + 70;
		int titleMaxW = Math.Max(48, randBtn.X - titleX - (showHex ? hexW + 14 : 8));
		string title = Hearth.Truncate(_colorPickerTitles[pickerIdx], titleMaxW, 0.76f);
		Hearth.InkBold(b, title, new Vector2(titleX, hy + (headerH - Hearth.LineHeight(0.76f)) / 2 - 1), Hearth.Quill, 0.76f);
		if (showHex)
		{
			int hexX = titleX + (int)Hearth.Width(title, 0.76f) + 8;
			Hearth.Ink(b, st.LastHex, new Vector2(hexX, hy + (headerH - Hearth.LineHeight(0.66f)) / 2), Hearth.QuillSoft, 0.66f);
		}

		Hearth.PressPlate(b, randBtn, _colorRandomLabel, hover: Hearth.Hover(randBtn, clip), scale: 0.68f);
		hits.Add(randBtn, _sliderRandomActions[pickerIdx], clip);
		AddFocus(randBtn, ColorRandFocusNames[pickerIdx]);

		// 三条 HSV 滑条（H / S / V）
		const int valW = 30;
		int trackX = card.X + 12 + labelW + 6;
		int trackW = Math.Max(72, card.Right - 12 - valW - 8 - trackX);
		int rowY = hy + headerH + 4;

		for (int c = 0; c < 3; c++)
		{
			int val = GetChannelValue(st, c);
			Rectangle rowRect = new Rectangle(card.X + 8, rowY, card.Width - 16, sliderRowH);
			Rectangle barRect = new Rectangle(trackX, rowY + (sliderRowH - 8) / 2, trackW, 8);
			Rectangle hitRect = new Rectangle(trackX - 6, rowY, trackW + 12, sliderRowH);

			_sliderTrackBounds[pickerIdx, c] = barRect;
			_sliderRowBounds[pickerIdx, c] = hitRect;

			Hearth.Ink(b, Hearth.Truncate(_hsvChannelLabels[c], labelW, 0.68f),
				new Vector2(card.X + 12, rowY + (sliderRowH - Hearth.LineHeight(0.68f)) / 2), Hearth.QuillSoft, 0.68f);

			// 24 段渐变色条 + 深木细框
			Hearth.Fill(b, Hearth.Inflate(barRect, 1), Hearth.Bark);
			Color[] chunks = c == 0 ? HueChunkColors : (c == 1 ? st.SatChunks : st.ValChunks);
			for (int i = 0; i < HsvChunks; i++)
			{
				int cx0 = barRect.X + i * barRect.Width / HsvChunks;
				int cx1 = barRect.X + (i + 1) * barRect.Width / HsvChunks;
				Hearth.Fill(b, new Rectangle(cx0, barRect.Y, Math.Max(1, cx1 - cx0), barRect.Height), chunks[i]);
			}

			// 原版 ColorPicker 滑块指针
			float knobX = barRect.X + val / 99f * barRect.Width;
			bool active = (_dragPicker == pickerIdx && _dragChannel == c) || Hearth.Hover(hitRect, clip);
			b.Draw(
				Game1.mouseCursors,
				new Vector2(knobX, barRect.Center.Y),
				VanillaSliderKnobSource,
				active ? Hearth.Honey : Color.White,
				0f,
				new Vector2(16f, 9f),
				0.82f,
				SpriteEffects.None,
				0.88f);

			Hearth.Ink(b, NumberStrings[Math.Clamp(val, 0, 100)],
				new Vector2(barRect.Right + 8, rowY + (sliderRowH - Hearth.LineHeight(0.66f)) / 2), Hearth.Quill, 0.66f);

			hits.Add(hitRect, _sliderClickActions[pickerIdx, c], clip);
			AddFocus(hitRect, HsvSliderFocusNames[pickerIdx, c]);
			rowY += sliderRowH;
		}

		return card.Bottom + 8;
	}

	private string GetHairValueLabel(VanillaCreatorCatalog catalog)
	{
		int count = catalog.HairIds.Count;
		if (_hairValCacheId == _appearance.VanillaHair && _hairValCacheCount == count && _hairValCacheText.Length > 0)
		{
			return _hairValCacheText;
		}
		_hairValCacheId = _appearance.VanillaHair;
		_hairValCacheCount = count;
		int pos = FindHairIndex(catalog.HairIds, _appearance.VanillaHair);
		int actualId = count > 0 ? catalog.HairIds[pos] : _appearance.VanillaHair;
		_hairValCacheText = actualId == pos
			? $"#{pos + 1} / {Math.Max(1, count)}"
			: $"#{pos + 1} / {Math.Max(1, count)} · ID {actualId}";
		return _hairValCacheText;
	}

	private string GetShirtValueLabel(VanillaCreatorCatalog catalog)
	{
		int count = catalog.Shirts.Count;
		if (string.Equals(_shirtValCacheId, _appearance.VanillaShirtId, StringComparison.Ordinal)
			&& _shirtValCacheCount == count
			&& _shirtValCacheLang == _langCache
			&& _shirtValCacheText.Length > 0)
		{
			return _shirtValCacheText;
		}
		_shirtValCacheId = _appearance.VanillaShirtId;
		_shirtValCacheCount = count;
		_shirtValCacheLang = _langCache;
		int pos = FindOptionIndex(catalog.Shirts, _appearance.VanillaShirtId);
		if (count == 0)
		{
			_shirtValCacheText = "#" + _appearance.VanillaShirtId;
		}
		else
		{
			VanillaOptionItem item = catalog.Shirts[pos];
			_shirtValCacheText = $"#{pos + 1} / {count} · {item.Label}";
		}
		return _shirtValCacheText;
	}

	private string GetPantsValueLabel(VanillaCreatorCatalog catalog)
	{
		int count = catalog.Pants.Count;
		if (string.Equals(_pantsValCacheId, _appearance.VanillaPantsId, StringComparison.Ordinal)
			&& _pantsValCacheCount == count
			&& _pantsValCacheLang == _langCache
			&& _pantsValCacheText.Length > 0)
		{
			return _pantsValCacheText;
		}
		_pantsValCacheId = _appearance.VanillaPantsId;
		_pantsValCacheCount = count;
		_pantsValCacheLang = _langCache;
		int pos = FindOptionIndex(catalog.Pants, _appearance.VanillaPantsId);
		if (count == 0)
		{
			_pantsValCacheText = "#" + _appearance.VanillaPantsId;
		}
		else
		{
			VanillaOptionItem item = catalog.Pants[pos];
			_pantsValCacheText = $"#{pos + 1} / {count} · {item.Label}";
		}
		return _pantsValCacheText;
	}

	private string GetPortraitTemplateValueLabel(VanillaCreatorCatalog catalog)
	{
		int count = catalog.VillagerPortraitTemplates.Count;
		if (string.Equals(_tplValCacheId, _appearance.PortraitTemplateNpc, StringComparison.OrdinalIgnoreCase)
			&& _tplValCacheCount == count
			&& _tplValCacheLang == _langCache
			&& _tplValCacheText.Length > 0)
		{
			return _tplValCacheText;
		}
		_tplValCacheId = _appearance.PortraitTemplateNpc;
		_tplValCacheCount = count;
		_tplValCacheLang = _langCache;
		if (count == 0)
		{
			_tplValCacheText = _portraitTemplateNoneLabel;
			return _tplValCacheText;
		}
		int pos = FindOptionIndex(catalog.VillagerPortraitTemplates, _appearance.PortraitTemplateNpc);
		VanillaOptionItem item = catalog.VillagerPortraitTemplates[pos];
		_tplValCacheText = $"{item.Label} (#{pos + 1} / {count})";
		return _tplValCacheText;
	}

	private static int ComputeSliderValue(Rectangle track, int mouseX)
	{
		float ratio = Math.Clamp((mouseX - track.X) / (float)Math.Max(1, track.Width), 0f, 1f);
		return Math.Clamp((int)MathF.Round(ratio * 99f), 0, 99);
	}

	private static int GetChannelValue(HsvPickerState st, int channel) => channel switch
	{
		0 => st.Hue,
		1 => st.Sat,
		_ => st.Val
	};

	private static bool SetChannelValue(HsvPickerState st, int channel, int value)
	{
		int clamped = Math.Clamp(value, 0, 99);
		switch (channel)
		{
		case 0:
			if (st.Hue == clamped) return false;
			st.Hue = clamped;
			return true;
		case 1:
			if (st.Sat == clamped) return false;
			st.Sat = clamped;
			return true;
		default:
			if (st.Val == clamped) return false;
			st.Val = clamped;
			return true;
		}
	}

	private static int FindHairIndex(IReadOnlyList<int> hairIds, int target)
	{
		int exact = FindHairIndexExact(hairIds, target);
		return exact >= 0 ? exact : 0;
	}

	private static int FindHairIndexExact(IReadOnlyList<int> hairIds, int target)
	{
		for (int i = 0; i < hairIds.Count; i++)
		{
			if (hairIds[i] == target) return i;
		}
		return -1;
	}

	private static int FindOptionIndex(IReadOnlyList<VanillaOptionItem> list, string? id)
	{
		if (string.IsNullOrWhiteSpace(id)) return 0;
		for (int i = 0; i < list.Count; i++)
		{
			if (string.Equals(list[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
		}
		return 0;
	}

	private static string GenerateHarmoniousHex(Random rng, double minSat, double maxSat, double minVal, double maxVal)
	{
		double h = rng.NextDouble() * 360.0;
		double s = minSat + rng.NextDouble() * (maxSat - minSat);
		double v = minVal + rng.NextDouble() * (maxVal - minVal);
		Color c = ColorPicker.HsvToRgb(h, s, v);
		return CustomNpcStudioRules.FormatHexColor(c.R, c.G, c.B);
	}

	private static double NowMs() => Game1.currentGameTime?.TotalGameTime.TotalMilliseconds ?? 0.0;

	private static string[] BuildNumberStrings()
	{
		string[] arr = new string[101];
		for (int i = 0; i < arr.Length; i++) arr[i] = i.ToString();
		return arr;
	}

	private static string[] BuildRatioLabels(int total)
	{
		string[] arr = new string[total];
		for (int i = 0; i < total; i++) arr[i] = $"#{i + 1} / {total}";
		return arr;
	}

	private static Color[] BuildHueChunkColors()
	{
		Color[] arr = new Color[HsvChunks];
		for (int i = 0; i < HsvChunks; i++)
		{
			arr[i] = ColorPicker.HsvToRgb(i / (double)HsvChunks * 360.0, 0.9, 0.9);
		}
		return arr;
	}

	private int DrawCustomPngRow(SpriteBatch b, int x, int y, int w, Rectangle clip, Hits hits, TextArea input, string label, bool isSprite)
	{
		int labelH = Hearth.LineHeight(0.72f) + 4;
		int desiredLoadW = Math.Max(86, (int)Hearth.Width(_loadPngLabel, 0.72f) + 22);
		int desiredClearW = Math.Max(64, (int)Hearth.Width(_clearPngLabel, 0.72f) + 22);
		bool inline = w >= 420 && (w - desiredLoadW - desiredClearW - 12 >= 160);
		int rowH = labelH + (inline ? 52 : 92);
		if (y + rowH < clip.Y || y > clip.Bottom) return y + rowH;

		Hearth.Ink(b, Hearth.Truncate(label, w, 0.72f), new Vector2(x, y), Hearth.QuillSoft, 0.72f);
		y += labelH;

		int loadW, clearW;
		if (inline)
		{
			loadW = Math.Min(desiredLoadW, Math.Max(86, w / 3));
			clearW = Math.Min(desiredClearW, Math.Max(64, w / 4));
		}
		else
		{
			loadW = Math.Min(desiredLoadW, Math.Max(86, (w - 8) * 60 / 100));
			clearW = Math.Min(desiredClearW, Math.Max(64, w - 8 - loadW));
		}

		input.Bounds = new Rectangle(x, y, inline ? Math.Max(100, w - loadW - clearW - 12) : w, 44);
		input.Draw(b);
		hits.Add(input.Bounds, _fieldFocusActions[input], clip);
		AddFocus(input.Bounds, isSprite ? "studio_sprite_png" : "studio_portrait_png");

		Rectangle loadBtn = inline ? new Rectangle(input.Bounds.Right + 6, y + 4, loadW, 36) : new Rectangle(x, y + 48, loadW, 34);
		Rectangle clearBtn = inline ? new Rectangle(loadBtn.Right + 6, y + 4, clearW, 36) : new Rectangle(loadBtn.Right + 8, y + 48, clearW, 34);
		Hearth.PressPlate(b, loadBtn, Hearth.Truncate(_loadPngLabel, loadBtn.Width - 10, 0.72f), hover: Hearth.Hover(loadBtn, clip), scale: 0.72f);
		Hearth.PressPlate(b, clearBtn, Hearth.Truncate(_clearPngLabel, clearBtn.Width - 10, 0.72f), hover: Hearth.Hover(clearBtn, clip), scale: 0.72f);
		hits.Add(loadBtn, isSprite ? _loadSpriteAction : _loadPortraitAction, clip);
		hits.Add(clearBtn, isSprite ? _clearSpriteAction : _clearPortraitAction, clip);
		AddFocus(loadBtn, isSprite ? "studio_load_sprite" : "studio_load_portrait");
		AddFocus(clearBtn, isSprite ? "studio_clear_sprite" : "studio_clear_portrait");
		return inline ? y + 52 : y + 92;
	}

	private void ApplyCustomPng(bool isSprite, GraphicsDevice gd)
	{
		string path = (isSprite ? _spritePngInput.Text : _portraitPngInput.Text).Trim();
		if (path.Length == 0) { ClearCustomPng(isSprite); return; }
		int minW = isSprite ? CustomNpcArtBuilder.SpriteWidth : CustomNpcArtBuilder.PortraitWidth;
		int minH = isSprite ? CustomNpcArtBuilder.SpriteHeight : CustomNpcArtBuilder.PortraitHeight;
		Texture2D? loaded;
		string? error;
		if (Ctx.LoadStudioPng != null) (loaded, error) = Ctx.LoadStudioPng(gd, path, minW, minH);
		else CustomNpcArtBuilder.TryLoadCustomPng(gd, path, minW, minH, out loaded, out error);

		if (loaded == null)
		{
			Game1.playSound("cancel");
			SetStatus(Tr.Get("studio.err.pngLoad", "PNG 加载失败：{{err}}", ("err", error ?? "Invalid PNG")), true);
			return;
		}
		if (isSprite)
		{
			DisposeTex(ref _spriteSheet);
			_spriteSheet = loaded;
			_appliedSpritePath = path;
			_appearance.CustomSpritePngPath = path;
			_spriteBakeKey = CurrentSpriteBakeKey();
			_hasSpriteBakeKey = true;
		}
		else
		{
			DisposeTex(ref _portraitSheet);
			_portraitSheet = loaded;
			_appliedPortraitPath = path;
			_appearance.CustomPortraitPngPath = path;
			_portraitBakeKey = CurrentPortraitBakeKey();
			_hasPortraitBakeKey = true;
		}
		_summaryDirty = true;
		_artDirty = false;
		Game1.playSound("coin");
		SetStatus(Tr.Get("studio.ok.pngLoaded", "已载入自定义散图：{{name}}", ("name", System.IO.Path.GetFileName(path))), false);
	}

	private void ClearCustomPng(bool isSprite)
	{
		if (isSprite) { _spritePngInput.Text = ""; _appliedSpritePath = ""; _appearance.CustomSpritePngPath = ""; }
		else { _portraitPngInput.Text = ""; _appliedPortraitPath = ""; _appearance.CustomPortraitPngPath = ""; }
		_summaryDirty = true;
		_artDirty = true;
		EnsureTexturesOutsideDraw(Game1.graphics?.GraphicsDevice ?? _currentGd);
		Game1.playSound("smallSelect");
	}

	private SpriteBakeKey CurrentSpriteBakeKey()
	{
		if (!string.IsNullOrEmpty(_appliedSpritePath))
		{
			return new SpriteBakeKey(false, "", 0, 0, "", "", -1, "", "", "", 0, 0, 0, 0, 0, 0, _appliedSpritePath);
		}
		return new SpriteBakeKey(
			_appearance.UseVanillaCreator,
			_appearance.Gender,
			_appearance.VanillaSkin,
			_appearance.VanillaHair,
			_appearance.VanillaShirtId,
			_appearance.VanillaPantsId,
			_appearance.VanillaAccessory,
			_appearance.VanillaEyeColorHex,
			_appearance.VanillaHairColorHex,
			_appearance.VanillaPantsColorHex,
			_appearance.SkinToneIndex,
			_appearance.HairStyleIndex,
			_appearance.HairColorIndex,
			_appearance.OutfitIndex,
			_appearance.OutfitColorIndex,
			_appearance.AccessoryIndex,
			"");
	}

	private PortraitBakeKey CurrentPortraitBakeKey()
	{
		if (!string.IsNullOrEmpty(_appliedPortraitPath))
		{
			return new PortraitBakeKey(false, "", 0, 0, "", -1, "", "", "", "", 0, 0, 0, 0, 0, 0, _appliedPortraitPath);
		}
		if (string.Equals(_appearance.PortraitMode, CustomNpcStudioRules.PortraitModeVillagerTemplate, StringComparison.OrdinalIgnoreCase)
			&& !string.IsNullOrWhiteSpace(_appearance.PortraitTemplateNpc))
		{
			return new PortraitBakeKey(false, "", 0, 0, "", -1, "", "", CustomNpcStudioRules.PortraitModeVillagerTemplate, _appearance.PortraitTemplateNpc, 0, 0, 0, 0, 0, 0, "");
		}
		return new PortraitBakeKey(
			_appearance.UseVanillaCreator,
			_appearance.Gender,
			_appearance.VanillaSkin,
			_appearance.VanillaHair,
			_appearance.VanillaShirtId,
			_appearance.VanillaAccessory,
			_appearance.VanillaEyeColorHex,
			_appearance.VanillaHairColorHex,
			CustomNpcStudioRules.PortraitModeVanillaHead,
			"",
			_appearance.SkinToneIndex,
			_appearance.HairStyleIndex,
			_appearance.HairColorIndex,
			_appearance.OutfitIndex,
			_appearance.OutfitColorIndex,
			_appearance.AccessoryIndex,
			"");
	}

	/// <summary>仅在 Draw() 之外（LoadDraft/Reload/输入事件/Update）烘焙 GPU 纹理，绝不在激活 SpriteBatch 期间切换 RenderTarget。</summary>
	private void EnsureTexturesOutsideDraw(GraphicsDevice? gd)
	{
		if (gd == null || gd.IsDisposed) return;

		SpriteBakeKey spriteKey = CurrentSpriteBakeKey();
		bool needSprite = !_hasSpriteBakeKey
			|| spriteKey != _spriteBakeKey
			|| _spriteSheet == null
			|| _spriteSheet.IsDisposed;

		PortraitBakeKey portraitKey = CurrentPortraitBakeKey();
		bool needPortrait = !_hasPortraitBakeKey
			|| portraitKey != _portraitBakeKey
			|| _portraitSheet == null
			|| _portraitSheet.IsDisposed;

		_artDirty = false;
		if (!needSprite && !needPortrait) return;

		if (needSprite)
		{
			_spriteBakeKey = spriteKey;
			_hasSpriteBakeKey = true;
			RebuildSheet(gd, ref _spriteSheet, _appliedSpritePath, CustomNpcArtBuilder.SpriteWidth, CustomNpcArtBuilder.SpriteHeight,
				Ctx.BuildStudioSprite, CustomNpcArtBuilder.BuildSpriteSheet);
		}
		if (needPortrait)
		{
			_portraitBakeKey = portraitKey;
			_hasPortraitBakeKey = true;
			RebuildSheet(gd, ref _portraitSheet, _appliedPortraitPath, CustomNpcArtBuilder.PortraitWidth, CustomNpcArtBuilder.PortraitHeight,
				Ctx.BuildStudioPortrait, CustomNpcArtBuilder.BuildPortraitSheet);
		}
	}

	private void RebuildSheet(GraphicsDevice gd, ref Texture2D? target, string customPath, int minW, int minH,
		Func<GraphicsDevice, CustomNpcAppearance, Texture2D>? customBuilder, Func<GraphicsDevice, CustomNpcAppearance, Texture2D> fallbackBuilder)
	{
		DisposeTex(ref target);
		Texture2D? custom = null;
		if (!string.IsNullOrEmpty(customPath))
		{
			if (Ctx.LoadStudioPng != null) (custom, _) = Ctx.LoadStudioPng(gd, customPath, minW, minH);
			else CustomNpcArtBuilder.TryLoadCustomPng(gd, customPath, minW, minH, out custom, out _);
		}
		target = custom ?? (customBuilder != null ? customBuilder(gd, _appearance) : fallbackBuilder(gd, _appearance));
	}
}
