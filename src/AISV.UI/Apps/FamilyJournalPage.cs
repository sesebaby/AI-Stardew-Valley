using System;
using System.Collections.Generic;
using AISV.Core.Family;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.UI.Outings;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 家庭成长手账：展示孩子专长与四表情立绘演进（成长档案）、宠物提醒与家庭里程碑（家庭手账）、以及亲子拍立得回忆墙（亲子拍立得）。
/// 严格使用 Warm Hearth 木屋羊皮纸色系，稳态 Draw 零托管堆分配，适配 1280x800 @ 150% 与手柄焦点链。
/// </summary>
internal sealed class FamilyJournalPage : ShellPage
{
	private const int TabFocusBase = 92000;
	private const int KidFocusBase = 92100;
	private const int BodyFocusBase = 92200;

	private static readonly string[] TabFocusNames = { "fj_tab_0", "fj_tab_1", "fj_tab_2" };
	private static readonly string[] KidFocusNames = { "fj_kid_0", "fj_kid_1", "fj_kid_2", "fj_kid_3" };

	private static readonly Color CorkBase = new Color(198, 152, 102);
	private static readonly Color CorkDark = new Color(176, 130, 82);
	private static readonly Color CorkLight = new Color(214, 170, 118);
	private static readonly Color WellDark = new Color(40, 28, 22);

	private static readonly Rectangle[] ExpressionSources =
	{
		new Rectangle(0, 0, 64, 64),
		new Rectangle(64, 0, 64, 64),
		new Rectangle(0, 64, 64, 64),
		new Rectangle(64, 64, 64, 64)
	};

	private sealed class KidCache
	{
		public FamilyKidSnapshot Data = null!;
		public string SafeName = "";
		public string StageText = "";
		public string SpecialtyText = "";
		public string InitialChar = "?";
		public string SwitcherLabel = "";
		public string ShownSwitcherLabel = "";
		public int SwitcherPillW = 96;
		public string ShownName = "";
		public int ShownNameW;
		public string ShownStageText = "";
		public string ShownSpecialtyText = "";
		public bool SpecialtyOnNextLine;
		public int HeaderH = 52;
		public string FocusKey = "fj_kid_0";
		public Color SpecialtyFill = Hearth.Honey;
		public Color SpecialtyInk = Hearth.Quill;
		public readonly string[] MeterLabels = new string[5];
		public readonly float[] MeterRatios = new float[5];
		public readonly List<string> TraitsLines = new List<string>(3);
		public readonly List<string> PropLines = new List<string>(3);
		public readonly List<string> PersonaLines = new List<string>(4);
		public Action SelectAction = null!;
	}

	private sealed class PetAlertCache
	{
		public FamilyPetAlertSnapshot Data = null!;
		public string BadgeText = "";
		public string ShownBadgeText = "";
		public string TimeText = "";
		public int TimeTextW;
		public readonly List<string> TextLines = new List<string>(2);
	}

	private sealed class MilestoneCache
	{
		public FamilyMilestoneSnapshot Data = null!;
		public string KindLabel = "";
		public string ShownKindLabel = "";
		public string DayLabel = "";
		public int DayLabelW;
		public string ActorLabel = "";
		public string ShownActorLabel = "";
		public string TitleText = "";
		public string ShownTitleText = "";
		public string FocusKey = "fj_ms_0";
		public Color PillFill = Hearth.ParchmentDeep;
		public Color PillInk = Hearth.Quill;
		public int PolaroidIndex = -1;
		public readonly List<string> SummaryLines = new List<string>(4);
		public Action? OpenPolaroidAction;
	}

	private sealed class PolaroidCache
	{
		public PolaroidEntry Entry = null!;
		public string DateText = "";
		public string VenueText = "";
		public string CaptionText = "";
		public string PartnerText = "";
		public string InitialChar = "?";
		public string FooterText = "";
		public string LightboxMetaText = "";
		public string ShownFooterText = "";
		public string ShownCaptionText = "";
		public readonly List<string> CaptionLines = new List<string>(2);
		public string ShownLightboxMetaText = "";
		public string ShownLightboxCaptionText = "";
		public string FocusKey = "fj_pol_0";
		public Action OpenAction = null!;
	}

	private readonly Scroller _scroll = new Scroller();
	private readonly List<KidCache> _kids = new List<KidCache>(4);
	private readonly List<PetAlertCache> _petAlerts = new List<PetAlertCache>(8);
	private readonly List<MilestoneCache> _milestones = new List<MilestoneCache>(32);
	private readonly List<PolaroidCache> _polaroids = new List<PolaroidCache>(36);

	private readonly Dictionary<string, Texture2D?> _portraitCache = new Dictionary<string, Texture2D?>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Texture2D?> _polaroidTexCache = new Dictionary<string, Texture2D?>(StringComparer.OrdinalIgnoreCase);

	private readonly List<ClickableComponent> _focusTargets = new List<ClickableComponent>(32);
	private readonly List<ClickableComponent> _focusPool = new List<ClickableComponent>(32);
	private int _focusPoolCursor;

	private readonly Action[] _tabActions = new Action[3];
	private readonly Action _closeLightboxAction;
	private readonly Action _noopAction;
	private readonly Action _openDateGalleryAction;

	private int _tab;
	private string _selectedKidKey = "";
	private int _lightboxIndex = -1;
	private Rectangle _bodyRect;

	private int _cachedAreaWidth = -1;
	private int _cachedWrapWidth = -1;
	private int _cachedBodyWidth = -1;
	private bool _cachedWrapCompact;
	private LocalizedContentManager.LanguageCode _cachedWrapLang = (LocalizedContentManager.LanguageCode)(-1);
	private bool _wrapDirty = true;

	private readonly string[] _shownTabLabels = new string[3];
	private readonly string[] _shownExprLabels = new string[4];
	private readonly string[] _shownMeterNames = new string[5];
	private int _maxMeterLabelW = 52;
	private string _metersTitle = "", _sectionTraits = "", _sectionProp = "", _sectionPersona = "";
	private string _petAlertsTitle = "", _milestonesTitle = "", _viewPolaroidLabel = "", _openGalleryLabel = "", _closeLabel = "";
	private int _viewPolaroidBtnW = 110, _openGalleryBtnW = 160;
	private readonly List<string> _kidsEmptyTitleLines = new List<string>(2);
	private readonly List<string> _kidsEmptyHintLines = new List<string>(5);
	private readonly List<string> _msEmptyTitleLines = new List<string>(2);
	private readonly List<string> _msEmptyHintLines = new List<string>(5);
	private readonly List<string> _polEmptyTitleLines = new List<string>(2);
	private readonly List<string> _polEmptyHintLines = new List<string>(5);

	public FamilyJournalPage(ShellContext ctx, int initialTab = 0) : base(ctx)
	{
		_tab = Math.Clamp(initialTab, 0, 2);
		for (int i = 0; i < 3; i++)
		{
			int idx = i;
			_tabActions[i] = () =>
			{
				Game1.playSound("smallSelect");
				SetTab(idx);
			};
		}
		_closeLightboxAction = () =>
		{
			_lightboxIndex = -1;
			Game1.playSound("smallDeSelect");
		};
		_noopAction = () => { };
		_openDateGalleryAction = OpenDateGallery;
		Reload();
	}

	public override string Title => Tr.Get("familyJournal.title", "家庭成长手账");

	internal override IReadOnlyList<ClickableComponent>? FocusComponents => _focusTargets;

	internal override bool ModalActive => _lightboxIndex >= 0;

	/// <summary>切换手账页签（0 = 成长档案，1 = 家庭手账，2 = 亲子拍立得）。</summary>
	public void SetTab(int tab)
	{
		_tab = Math.Clamp(tab, 0, 2);
		_lightboxIndex = -1;
		_scroll.Reset();
		_wrapDirty = true;
	}

	public override bool StepBack()
	{
		if (_lightboxIndex < 0) return false;
		_lightboxIndex = -1;
		Game1.playSound("smallDeSelect");
		return true;
	}

	public override void Scroll(int direction)
	{
		if (_lightboxIndex < 0) _scroll.Wheel(direction);
	}

	public override bool KeyPress(Keys key)
	{
		if (_lightboxIndex >= 0)
		{
			if (key == Keys.Escape)
			{
				_lightboxIndex = -1;
				Game1.playSound("smallDeSelect");
				return true;
			}
			return true;
		}
		return _scroll.PageKeys(key, Math.Max(80, _bodyRect.Height - 80));
	}

	internal override bool OnGamepadButton(Buttons b)
	{
		if (_lightboxIndex >= 0)
		{
			if (b == Buttons.B || b == Buttons.A)
			{
				_lightboxIndex = -1;
				Game1.playSound("smallDeSelect");
				return true;
			}
			return true;
		}
		if (b == Buttons.RightThumbstickDown && _scroll.Offset < _scroll.Max)
		{
			_scroll.Wheel(-1);
			return true;
		}
		if (b == Buttons.RightThumbstickUp && _scroll.Offset > 0)
		{
			_scroll.Wheel(1);
			return true;
		}
		if (b is Buttons.DPadDown or Buttons.LeftThumbstickDown)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if (snapped != null && snapped.myID >= TabFocusBase && snapped.downNeighborID == -1 && _scroll.Offset < _scroll.Max)
			{
				_scroll.Wheel(-1);
				return true;
			}
		}
		else if (b is Buttons.DPadUp or Buttons.LeftThumbstickUp)
		{
			IClickableMenu? menu = Host as IClickableMenu ?? Game1.activeClickableMenu;
			ClickableComponent? snapped = menu?.currentlySnappedComponent;
			if (snapped != null && snapped.myID >= TabFocusBase && snapped.upNeighborID == -1 && _scroll.Offset > 0)
			{
				_scroll.Wheel(1);
				return true;
			}
		}
		return false;
	}

	public override void Reload()
	{
		IReadOnlyList<FamilyKidSnapshot> kidsRaw = SafeInvoke(Ctx.FamilyKids);
		IReadOnlyList<FamilyPetAlertSnapshot> alertsRaw = SafeInvoke(Ctx.FamilyPetAlerts);
		IReadOnlyList<FamilyMilestoneSnapshot> milestonesRaw = SafeInvoke(Ctx.FamilyMilestones);
		IReadOnlyList<PolaroidEntry> polaroidsRaw = SafeInvoke(Ctx.FamilyPolaroids);

		_kids.Clear();
		bool foundSelected = false;
		for (int i = 0; i < kidsRaw.Count; i++)
		{
			FamilyKidSnapshot k = kidsRaw[i];
			if (k == null)
			{
				continue;
			}
			if (!string.IsNullOrEmpty(_selectedKidKey) && string.Equals(k.Key, _selectedKidKey, StringComparison.OrdinalIgnoreCase))
			{
				foundSelected = true;
			}
			string safeName = string.IsNullOrWhiteSpace(k.Name) ? Tr.Get("familyJournal.kid.unnamed", "小家伙") : ShellText.Clean(k.Name);
			string stageText = string.IsNullOrWhiteSpace(k.StageLabel) ? FallbackStageLabel(k.Stage) : ShellText.Clean(k.StageLabel);
			int kidIdx = _kids.Count;
			KidCache kc = new KidCache
			{
				Data = k,
				SafeName = safeName,
				StageText = stageText,
				SpecialtyText = string.IsNullOrWhiteSpace(k.SpecialtyLabel) ? Tr.Get("familyJournal.specialty.none", "专长萌芽中") : ShellText.Clean(k.SpecialtyLabel),
				InitialChar = safeName.Length > 0 ? safeName.Substring(0, 1) : "?",
				SwitcherLabel = safeName + " · " + stageText,
				FocusKey = kidIdx < KidFocusNames.Length ? KidFocusNames[kidIdx] : "fj_kid_" + kidIdx
			};
			(kc.SpecialtyFill, kc.SpecialtyInk) = SpecialtyColors(k.Specialty);
			FillKidMeters(kc, k);

			string key = k.Key ?? kc.SafeName;
			kc.SelectAction = () =>
			{
				if (!string.Equals(_selectedKidKey, key, StringComparison.OrdinalIgnoreCase))
				{
					_selectedKidKey = key;
					_scroll.Reset();
					Game1.playSound("smallSelect");
				}
			};
			PreloadPortrait(k.PortraitAsset);
			_kids.Add(kc);
		}
		if (!foundSelected)
		{
			_selectedKidKey = _kids.Count > 0 ? (_kids[0].Data.Key ?? _kids[0].SafeName) : "";
		}

		_petAlerts.Clear();
		for (int i = 0; i < alertsRaw.Count; i++)
		{
			FamilyPetAlertSnapshot a = alertsRaw[i];
			if (a == null)
			{
				continue;
			}
			string pet = string.IsNullOrWhiteSpace(a.PetName) ? Tr.Get("familyJournal.pet.default", "宠物") : ShellText.Clean(a.PetName);
			string kind = PetAlertKindLabel(a.Kind);
			string badgeText = pet + " · " + kind;
			string timeText = FormatAlertWhen(a.Day, a.Time);
			_petAlerts.Add(new PetAlertCache
			{
				Data = a,
				BadgeText = badgeText,
				ShownBadgeText = badgeText,
				TimeText = timeText,
				TimeTextW = (int)Hearth.Width(timeText, 0.7f)
			});
		}

		_polaroids.Clear();
		for (int i = 0; i < polaroidsRaw.Count; i++)
		{
			PolaroidEntry p = polaroidsRaw[i];
			if (p == null)
			{
				continue;
			}
			int idx = _polaroids.Count;
			string partner = !string.IsNullOrWhiteSpace(p.NpcDisplay) ? ShellText.Clean(p.NpcDisplay) : Ctx.Display(p.NpcName ?? "");
			string dateText = ShellText.Date(p.Day, p.Season, p.Year);
			string venueText = FormalDateRules.VenueTitle(p.Venue);
			string caption = string.IsNullOrWhiteSpace(p.Caption) ? FormalDateRules.DefaultVenueCaption(p.Venue) : ShellText.Clean(p.Caption);
			string footer = string.IsNullOrWhiteSpace(partner) ? dateText + " · " + venueText : dateText + " · " + partner;
			string meta = dateText + " · " + venueText + (partner.Length > 0 ? " · " + partner : "");
			PreloadPolaroidTexture(p.FileName);
			_polaroids.Add(new PolaroidCache
			{
				Entry = p,
				DateText = dateText,
				VenueText = venueText,
				CaptionText = caption,
				PartnerText = partner,
				InitialChar = partner.Length > 0 ? partner.Substring(0, 1) : "?",
				FooterText = footer,
				LightboxMetaText = meta,
				ShownFooterText = footer,
				ShownCaptionText = caption,
				ShownLightboxMetaText = meta,
				ShownLightboxCaptionText = caption,
				FocusKey = "fj_pol_" + idx,
				OpenAction = () =>
				{
					_lightboxIndex = idx;
					Game1.playSound("bigSelect");
				}
			});
		}

		if (_lightboxIndex >= _polaroids.Count)
		{
			_lightboxIndex = -1;
		}

		_milestones.Clear();
		for (int i = 0; i < milestonesRaw.Count; i++)
		{
			FamilyMilestoneSnapshot m = milestonesRaw[i];
			if (m == null)
			{
				continue;
			}
			(string kindLabel, Color fill, Color ink) = MilestoneStyle(m.Kind);
			int pIdx = FindPolaroidIndex(m.PolaroidId);
			string dayLabel = FormatDay(m.Day);
			string actorLabel = string.IsNullOrWhiteSpace(m.Actor) ? "" : ShellText.Clean(m.Actor);
			string titleText = string.IsNullOrWhiteSpace(m.Title) ? kindLabel : ShellText.Clean(m.Title);
			MilestoneCache mc = new MilestoneCache
			{
				Data = m,
				KindLabel = kindLabel,
				ShownKindLabel = kindLabel,
				DayLabel = dayLabel,
				DayLabelW = (int)Hearth.Width(dayLabel, 0.7f),
				ActorLabel = actorLabel,
				ShownActorLabel = actorLabel,
				TitleText = titleText,
				ShownTitleText = titleText,
				FocusKey = "fj_ms_" + _milestones.Count,
				PillFill = fill,
				PillInk = ink,
				PolaroidIndex = pIdx
			};
			if (pIdx >= 0)
			{
				int targetIdx = pIdx;
				mc.OpenPolaroidAction = () =>
				{
					Game1.playSound("smallSelect");
					SetTab(2);
					_lightboxIndex = targetIdx;
				};
			}
			_milestones.Add(mc);
		}

		_wrapDirty = true;
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_focusTargets.Clear();
		_focusPoolCursor = 0;

		bool compact = area.Width < 720 || area.Height < 360;
		int tabBarH = compact ? 48 : 56;
		Rectangle tabBar = new Rectangle(area.X, area.Y, area.Width, tabBarH);
		_bodyRect = new Rectangle(area.X, tabBar.Bottom, area.Width, Math.Max(80, area.Height - tabBarH));
		int contentW = Math.Max(200, Math.Min(_bodyRect.Width - (compact ? 24 : 44), 920));
		EnsureWrapCache(area.Width, contentW, _bodyRect.Width, compact);

		DrawTabBar(b, tabBar, hits, compact);
		Hearth.Paper(b, _bodyRect);

		if (_tab == 0)
		{
			DrawKidsTab(b, _bodyRect, contentW, compact, hits);
		}
		else if (_tab == 1)
		{
			DrawMilestonesTab(b, _bodyRect, contentW, compact, hits);
		}
		else
		{
			DrawPolaroidsTab(b, _bodyRect, compact, hits);
		}

		if (_lightboxIndex >= 0 && _lightboxIndex < _polaroids.Count)
		{
			DrawLightbox(b, area, hits, _polaroids[_lightboxIndex]);
		}

		RebuildFocusChain();
	}

	private void DrawTabBar(SpriteBatch b, Rectangle bar, Hits hits, bool compact)
	{
		Hearth.Fill(b, bar, Hearth.ParchmentDeep);
		Hearth.Fill(b, new Rectangle(bar.X, bar.Bottom - 4, bar.Width, 4), Hearth.Bark * 0.5f);

		int pad = compact ? 8 : 16;
		int gap = compact ? 6 : 10;
		int usableW = Math.Max(180, bar.Width - pad * 2);
		int tabW = (usableW - gap * 2) / 3;
		int tabH = bar.Height - 12;
		int y = bar.Y + 6;
		float scale = compact ? 0.72f : 0.82f;

		for (int i = 0; i < 3; i++)
		{
			Rectangle tabRect = new Rectangle(bar.X + pad + i * (tabW + gap), y, tabW, tabH);
			bool selected = _tab == i;
			bool hover = _lightboxIndex < 0 && Hearth.Hover(tabRect, bar);
			Hearth.PaperTab(b, tabRect, _shownTabLabels[i], selected, hover, scale);
			hits.Add(tabRect, _tabActions[i], bar);
			if (_lightboxIndex < 0)
			{
				AddFocus(TabFocusBase + i, tabRect, TabFocusNames[i]);
			}
		}
	}

	private void DrawKidsTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		if (_kids.Count == 0)
		{
			Hearth.BeginClip(b, body);
			int titleLineH = Hearth.LineHeight(0.9f);
			int hintLineH = Hearth.LineHeight(0.75f);
			int totalH = 48 + Math.Max(1, _kidsEmptyTitleLines.Count) * titleLineH + 8 + Math.Max(1, _kidsEmptyHintLines.Count) * hintLineH;
			int topY = body.Y + Math.Max(16, (body.Height - totalH) / 2);
			double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
			AppIcons.Junimo.Draw(b, body.Center.X - 24, topY - 4 - (int)(Math.Abs(Math.Sin(t * 2)) * 8), 3);
			topY += 48;
			int textX = body.X + 20;
			int textW = Math.Max(80, body.Width - 40);
			topY = DrawCenteredLines(b, textX, topY, textW, _kidsEmptyTitleLines, titleLineH, Hearth.QuillSoft, 0.9f);
			DrawCenteredLines(b, textX, topY + 8, textW, _kidsEmptyHintLines, hintLineH, Hearth.QuillPale, 0.75f);
			Hearth.EndClip(b);
			_scroll.Finish(b, body, body.Y, 12);
			return;
		}

		Hearth.BeginClip(b, body);
		int x = body.X + (body.Width - contentW) / 2;
		int y = body.Y + (compact ? 10 : 18) - _scroll.Offset;

		if (_kids.Count > 1)
		{
			y = DrawKidSwitcher(b, body, x, y, contentW, compact, hits);
		}

		KidCache selected = GetSelectedKid();
		y = DrawKidProfileCard(b, body, x, y, contentW, compact, selected);

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 16, 12);
	}

	private int DrawKidSwitcher(SpriteBatch b, Rectangle clip, int x, int y, int w, bool compact, Hits hits)
	{
		int gap = 8;
		int pillH = compact ? 34 : 38;
		int px = x;
		int py = y;
		int maxRight = x + w;
		float scale = compact ? 0.72f : 0.78f;

		for (int i = 0; i < _kids.Count; i++)
		{
			KidCache kc = _kids[i];
			int pw = Math.Min(w, kc.SwitcherPillW);
			if (px + pw > maxRight && px > x)
			{
				px = x;
				py += pillH + 6;
			}
			Rectangle pill = new Rectangle(px, py, pw, pillH);
			bool active = string.Equals(kc.Data.Key ?? kc.SafeName, _selectedKidKey, StringComparison.OrdinalIgnoreCase);
			bool hover = _lightboxIndex < 0 && Hearth.Hover(pill, clip);
			Hearth.PressPlate(b, pill, kc.ShownSwitcherLabel, primary: active, hover: hover, scale: scale);
			hits.Add(pill, kc.SelectAction, clip);
			if (_lightboxIndex < 0)
			{
				AddFocus(KidFocusBase + i, pill, kc.FocusKey, clip);
			}
			px += pw + gap;
		}
		return py + pillH + (compact ? 10 : 14);
	}

	private int DrawKidProfileCard(SpriteBatch b, Rectangle clip, int x, int y, int w, bool compact, KidCache kid)
	{
		int pad = compact ? 14 : 22;
		int innerW = Math.Max(140, w - pad * 2);

		PortraitGridLayout(innerW, compact, out int portraitGridCols, out int frameSize, out int pGap);
		int labelH = Hearth.LineHeight(0.68f) + 6;
		int portraitRows = portraitGridCols == 4 ? 1 : 2;
		int portraitBlockH = portraitRows * (frameSize + labelH) + (portraitRows - 1) * 8;

		int meterRowH = compact ? 28 : 32;
		int metersBlockH = 34 + 5 * meterRowH;

		int infoLineH = Math.Max(24, Hearth.LineHeight(0.74f));
		int detailsBlockH = MeasureDetailsHeight(kid, infoLineH);

		bool splitTwoCol = !compact && innerW >= 560;
		int bodySectionH = splitTwoCol ? Math.Max(metersBlockH, detailsBlockH) : (metersBlockH + 16 + detailsBlockH);

		int headerH = kid.HeaderH;
		int cardH = pad + headerH + 12 + portraitBlockH + 18 + bodySectionH + pad;
		Rectangle card = new Rectangle(x, y, w, cardH);

		if (card.Bottom >= clip.Y - 40 && card.Y <= clip.Bottom + 40)
		{
			Hearth.CardSlip(b, card);

			int cx = card.X + pad;
			int cy = card.Y + pad;

			float nameScale = compact ? 0.98f : 1.12f;
			Hearth.InkBold(b, kid.ShownName, new Vector2(cx, cy), Hearth.Quill, nameScale);

			Rectangle stageTag = Hearth.Tag(b, new Vector2(cx + kid.ShownNameW + 12, cy - 2), kid.ShownStageText, Hearth.ParchmentDeep, Hearth.QuillSoft, 0.72f);
			if (kid.SpecialtyOnNextLine)
			{
				float specScale = compact ? 0.72f : 0.74f;
				Hearth.Tag(b, new Vector2(cx, cy + 36), kid.ShownSpecialtyText, kid.SpecialtyFill, kid.SpecialtyInk, specScale);
			}
			else
			{
				int specW = Hearth.TagWidth(kid.ShownSpecialtyText, 0.74f);
				int specX = Math.Clamp(card.Right - pad - specW, stageTag.Right + 10, Math.Max(stageTag.Right + 10, card.Right - pad - specW));
				Hearth.Tag(b, new Vector2(specX, cy - 2), kid.ShownSpecialtyText, kid.SpecialtyFill, kid.SpecialtyInk, 0.74f);
			}

			cy += headerH;
			Hearth.Dotted(b, cx, cy, innerW, leaf: true);
			cy += 12;

			DrawExpressionGrid(b, cx, cy, innerW, portraitGridCols, frameSize, pGap, labelH, kid);
			cy += portraitBlockH + 18;

			if (splitTwoCol)
			{
				int leftW = (innerW - 24) / 2;
				int rightX = cx + leftW + 24;
				int rightW = innerW - leftW - 24;
				DrawUpbringingMeters(b, cx, cy, leftW, meterRowH, kid);
				DrawKidDetails(b, rightX, cy, rightW, infoLineH, kid);
			}
			else
			{
				DrawUpbringingMeters(b, cx, cy, innerW, meterRowH, kid);
				DrawKidDetails(b, cx, cy + metersBlockH + 16, innerW, infoLineH, kid);
			}
		}

		return card.Bottom + 12;
	}

	private void DrawExpressionGrid(SpriteBatch b, int x, int y, int innerW, int cols, int frameSize, int gap, int labelH, KidCache kid)
	{
		Texture2D? sheet = GetPortraitTexture(kid.Data.PortraitAsset);
		int totalRowW = cols * frameSize + (cols - 1) * gap;
		int startX = x + Math.Max(0, (innerW - totalRowW) / 2);

		for (int i = 0; i < 4; i++)
		{
			int col = i % cols;
			int row = i / cols;
			int fx = startX + col * (frameSize + gap);
			int fy = y + row * (frameSize + labelH + 8);
			Rectangle frame = new Rectangle(fx, fy, frameSize, frameSize);

			Hearth.Bordered(b, frame, Hearth.ParchmentDeep, Hearth.SlipEdge, 8, 3);
			Rectangle inner = Hearth.Inflate(frame, -4);

			if (sheet != null && !sheet.IsDisposed && sheet.Width >= 64 && sheet.Height >= 64)
			{
				Rectangle src = ExpressionSources[i];
				if (src.Right > sheet.Width || src.Bottom > sheet.Height)
				{
					src = new Rectangle(0, 0, Math.Min(64, sheet.Width), Math.Min(64, sheet.Height));
				}
				b.Draw(sheet, inner, src, Color.White);
			}
			else
			{
				Color tone = i switch
				{
					1 => Hearth.AmberPale,
					2 => Hearth.RosePale,
					3 => Hearth.Seam,
					_ => Hearth.LeafPale
				};
				Hearth.FillRounded(b, inner, tone, 6);
				Hearth.InkMiddle(b, kid.InitialChar, inner, Hearth.Quill, 1.0f);
			}

			Hearth.InkMiddle(b, _shownExprLabels[i], new Rectangle(fx, frame.Bottom + 2, frameSize, labelH), Hearth.QuillSoft, 0.68f);
		}
	}

	private void DrawUpbringingMeters(SpriteBatch b, int x, int y, int w, int rowH, KidCache kid)
	{
		Hearth.Ribbon(b, _metersTitle, x + 12, y - 4, 0.72f);
		int ry = y + 34;
		int labelColW = Math.Clamp(_maxMeterLabelW + 12, 64, Math.Max(70, w / 2));

		for (int i = 0; i < 5; i++)
		{
			Color fill = i switch
			{
				0 => Hearth.Leaf,
				1 => Hearth.Amber,
				2 => Hearth.Rose,
				3 => Hearth.Rust,
				_ => Hearth.Ember
			};
			Hearth.Ink(b, _shownMeterNames[i], new Vector2(x, ry + 2), Hearth.Quill, 0.74f);
			string valText = kid.MeterLabels[i];
			int valW = (int)Hearth.Width(valText, 0.72f);
			Hearth.Ink(b, valText, new Vector2(x + w - valW, ry + 2), Hearth.QuillSoft, 0.72f);

			int barX = x + labelColW;
			int barW = Math.Max(40, w - labelColW - valW - 14);
			Rectangle bar = new Rectangle(barX, ry + 8, barW, 14);
			Hearth.Gauge(b, bar, kid.MeterRatios[i], fill);
			ry += rowH;
		}
	}

	private void DrawKidDetails(SpriteBatch b, int x, int y, int w, int lineH, KidCache kid)
	{
		y = DrawLineBlock(b, x, y, _sectionTraits, kid.TraitsLines, lineH);
		y += 8;
		y = DrawLineBlock(b, x, y, _sectionProp, kid.PropLines, lineH);
		y += 8;
		DrawLineBlock(b, x, y, _sectionPersona, kid.PersonaLines, lineH);
	}

	private static int DrawLineBlock(SpriteBatch b, int x, int y, string heading, List<string> lines, int lineH)
	{
		Hearth.InkBold(b, heading, new Vector2(x, y), Hearth.Quill, 0.78f);
		y += lineH + 2;
		for (int i = 0; i < lines.Count; i++)
		{
			Hearth.Ink(b, lines[i], new Vector2(x, y), Hearth.QuillSoft, 0.74f);
			y += lineH;
		}
		return y;
	}

	private static int MeasureDetailsHeight(KidCache kid, int lineH)
	{
		int h = 0;
		h += (1 + Math.Max(1, kid.TraitsLines.Count)) * lineH + 10;
		h += (1 + Math.Max(1, kid.PropLines.Count)) * lineH + 10;
		h += (1 + Math.Max(1, kid.PersonaLines.Count)) * lineH + 4;
		return h;
	}

	private void DrawMilestonesTab(SpriteBatch b, Rectangle body, int contentW, bool compact, Hits hits)
	{
		Hearth.BeginClip(b, body);
		int x = body.X + (body.Width - contentW) / 2;
		int y = body.Y + (compact ? 12 : 18) - _scroll.Offset;

		if (_petAlerts.Count > 0)
		{
			Hearth.Ribbon(b, _petAlertsTitle, x + 12, y - 2, 0.74f);
			y += 40;

			int alertCount = Math.Min(3, _petAlerts.Count);
			int lineH = Math.Max(22, Hearth.LineHeight(0.74f));
			for (int i = 0; i < alertCount; i++)
			{
				PetAlertCache alert = _petAlerts[i];
				int cardH = 44 + Math.Max(1, alert.TextLines.Count) * lineH + 12;
				Rectangle card = new Rectangle(x, y, contentW, cardH);
				if (card.Bottom >= body.Y - 20 && card.Y <= body.Bottom + 20)
				{
					Hearth.Bordered(b, card, Hearth.AmberPale, Hearth.Amber, 8, 2);
					Hearth.Tag(b, new Vector2(card.X + 14, card.Y + 10), alert.ShownBadgeText, Hearth.Honey, Hearth.Quill, 0.72f);
					Hearth.Ink(b, alert.TimeText, new Vector2(card.Right - 14 - alert.TimeTextW, card.Y + 14), Hearth.QuillSoft, 0.7f);

					int ty = card.Y + 46;
					for (int li = 0; li < alert.TextLines.Count; li++)
					{
						Hearth.Ink(b, alert.TextLines[li], new Vector2(card.X + 16, ty), Hearth.Quill, 0.74f);
						ty += lineH;
					}
				}
				y += cardH + 10;
			}
			y += 8;
		}

		Hearth.Ribbon(b, _milestonesTitle, x + 12, y - 2, 0.74f);
		y += 42;

		if (_milestones.Count == 0)
		{
			int titleLineH = Hearth.LineHeight(0.9f);
			int hintLineH = Hearth.LineHeight(0.74f);
			int cardH = Math.Max(120, 44 + Math.Max(1, _msEmptyTitleLines.Count) * titleLineH + 8 + Math.Max(1, _msEmptyHintLines.Count) * hintLineH);
			Rectangle emptyCard = new Rectangle(x, y, contentW, cardH);
			Hearth.CardSlip(b, emptyCard);
			int textX = emptyCard.X + 16;
			int textW = Math.Max(60, emptyCard.Width - 32);
			int ty = DrawCenteredLines(b, textX, emptyCard.Y + 22, textW, _msEmptyTitleLines, titleLineH, Hearth.QuillSoft, 0.9f);
			DrawCenteredLines(b, textX, ty + 8, textW, _msEmptyHintLines, hintLineH, Hearth.QuillPale, 0.74f);
			y = emptyCard.Bottom + 16;
		}
		else
		{
			int lineH = Math.Max(22, Hearth.LineHeight(0.74f));
			for (int i = 0; i < _milestones.Count; i++)
			{
				MilestoneCache mc = _milestones[i];
				int btnH = mc.OpenPolaroidAction != null ? 36 : 0;
				int cardH = 18 + 34 + 30 + Math.Max(1, mc.SummaryLines.Count) * lineH + (btnH > 0 ? btnH + 10 : 0) + 14;
				Rectangle card = new Rectangle(x, y, contentW, cardH);

				if (card.Bottom >= body.Y - 20 && card.Y <= body.Bottom + 20)
				{
					Hearth.CardSlip(b, card);
					int cx = card.X + 18;
					int cy = card.Y + 14;

					Rectangle tag = Hearth.Tag(b, new Vector2(cx, cy), mc.ShownKindLabel, mc.PillFill, mc.PillInk, 0.7f);
					if (mc.ShownActorLabel.Length > 0)
					{
						Hearth.Tag(b, new Vector2(tag.Right + 8, cy), mc.ShownActorLabel, Hearth.ParchmentDeep, Hearth.QuillSoft, 0.7f);
					}
					Hearth.Ink(b, mc.DayLabel, new Vector2(card.Right - 18 - mc.DayLabelW, cy + 4), Hearth.QuillPale, 0.7f);

					cy += 36;
					Hearth.InkBold(b, mc.ShownTitleText, new Vector2(cx, cy), Hearth.Quill, 0.88f);
					cy += 30;

					for (int li = 0; li < mc.SummaryLines.Count; li++)
					{
						Hearth.Ink(b, mc.SummaryLines[li], new Vector2(cx, cy), Hearth.QuillSoft, 0.74f);
						cy += lineH;
					}

					if (mc.OpenPolaroidAction != null)
					{
						int bw = Math.Min(contentW - 36, _viewPolaroidBtnW);
						Rectangle btn = new Rectangle(cx, cy + 6, bw, 32);
						Hearth.PressPlate(b, btn, _viewPolaroidLabel, hover: _lightboxIndex < 0 && Hearth.Hover(btn, body), scale: 0.72f);
						hits.Add(btn, mc.OpenPolaroidAction, body);
						if (_lightboxIndex < 0)
						{
							AddFocus(BodyFocusBase + i, btn, mc.FocusKey, body);
						}
					}
				}
				y += cardH + 12;
			}
		}

		Hearth.EndClip(b);
		_scroll.Finish(b, body, y + 12, 12);
	}

	private void DrawPolaroidsTab(SpriteBatch b, Rectangle body, bool compact, Hits hits)
	{
		int pad = compact ? 8 : 14;
		Rectangle board = new Rectangle(body.X + pad, body.Y + pad, Math.Max(80, body.Width - pad * 2), Math.Max(80, body.Height - pad * 2));
		DrawCorkboard(b, board);

		if (_polaroids.Count == 0)
		{
			Hearth.BeginClip(b, board);
			bool hasCta = Ctx.OpenPolaroidGallery != null || Ctx.CreatePolaroidGallery != null;
			int btnH = compact ? 36 : 42;
			int btnGap = compact ? 10 : 14;
			int bottomPad = 12;
			int titleLineH = Hearth.LineHeight(0.88f);
			int hintLineH = Hearth.LineHeight(0.74f);
			int titleH = Math.Max(1, _polEmptyTitleLines.Count) * titleLineH;
			int hintH = Math.Max(1, _polEmptyHintLines.Count) * hintLineH;
			int ctaH = hasCta ? btnGap + btnH : 0;
			int bodyTextH = titleH + 6 + hintH;
			bool showJunimo = 14 + 44 + bodyTextH + ctaH + bottomPad <= board.Height;
			int totalH = (showJunimo ? 44 : 0) + bodyTextH + ctaH;
			int topY = board.Y + Math.Max(10, (board.Height - bottomPad - totalH) / 2);

			if (showJunimo)
			{
				double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0;
				AppIcons.Junimo.Draw(b, board.Center.X - 24, topY - 4 - (int)(Math.Abs(Math.Sin(t * 2)) * 6), 3);
				topY += 44;
			}

			int textX = board.X + 18;
			int textW = Math.Max(40, board.Width - 36);
			int btnReserveTop = hasCta ? board.Bottom - bottomPad - btnH - btnGap : board.Bottom - bottomPad;
			topY = DrawCenteredLines(b, textX, topY, textW, _polEmptyTitleLines, titleLineH, Hearth.QuillSoft, 0.88f, btnReserveTop);
			topY = DrawCenteredLines(b, textX, topY + 6, textW, _polEmptyHintLines, hintLineH, Hearth.QuillPale, 0.74f, btnReserveTop);

			if (hasCta)
			{
				int bw = Math.Clamp(_openGalleryBtnW, 80, Math.Max(80, board.Width - 36));
				int btnY = Math.Min(topY + btnGap, board.Bottom - bottomPad - btnH);
				Rectangle btn = new Rectangle(board.Center.X - bw / 2, btnY, bw, btnH);
				Hearth.PressPlate(b, btn, _openGalleryLabel, hover: _lightboxIndex < 0 && Hearth.Hover(btn, board), scale: 0.78f);
				hits.Add(btn, _openDateGalleryAction, board);
				if (_lightboxIndex < 0)
				{
					AddFocus(BodyFocusBase, btn, "fj_open_gallery", board);
				}
			}

			Hearth.EndClip(b);
			_scroll.Finish(b, board, board.Y, 12);
			return;
		}

		Rectangle grid = Hearth.Inflate(board, -8);
		Hearth.BeginClip(b, grid);

		PolaroidGridLayout(board.Width, compact, out int cols, out int cardW, out int gap);
		int photoH = Math.Max(104, (cardW - 22) * 224 / 320);
		int cardH = photoH + 96;

		int startX = grid.X + (grid.Width - 12 - (cols * cardW + (cols - 1) * gap)) / 2;
		int startY = grid.Y + 12 - _scroll.Offset;

		for (int i = 0; i < _polaroids.Count; i++)
		{
			int col = i % cols;
			int row = i / cols;
			Rectangle card = new Rectangle(startX + col * (cardW + gap), startY + row * (cardH + gap), cardW, cardH);
			if (card.Bottom >= grid.Y - 20 && card.Y <= grid.Bottom + 20)
			{
				DrawPolaroidCard(b, _polaroids[i], card, photoH, grid, hits, i);
			}
		}

		int rowsCount = (_polaroids.Count + cols - 1) / cols;
		int contentBottom = startY + rowsCount * (cardH + gap);
		Hearth.EndClip(b);
		_scroll.Finish(b, grid, contentBottom + 10, 12);
	}

	private void DrawPolaroidCard(SpriteBatch b, PolaroidCache item, Rectangle card, int photoH, Rectangle clip, Hits hits, int idx)
	{
		bool hover = _lightboxIndex < 0 && Hearth.Hover(card, clip);
		Hearth.Fill(b, new Rectangle(card.X + 3, card.Y + 4, card.Width, card.Height), Hearth.Bark * 0.28f);
		Hearth.Bordered(b, card, Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 6, 3);

		int tackX = card.Center.X - 6;
		int tackY = card.Y - 3;
		Hearth.Fill(b, new Rectangle(tackX, tackY, 12, 10), Hearth.SlipEdge);
		Hearth.Fill(b, new Rectangle(tackX + 2, tackY + 2, 8, 6), Hearth.Honey);

		Rectangle well = new Rectangle(card.X + 11, card.Y + 13, card.Width - 22, photoH);
		DrawPolaroidWell(b, item, well);

		Hearth.Ink(b, item.ShownFooterText, new Vector2(card.X + 12, well.Bottom + 6), Hearth.QuillSoft, 0.68f);
		int capY = well.Bottom + 28;
		int capStep = Hearth.LineHeight(0.72f);
		for (int c = 0; c < item.CaptionLines.Count; c++)
		{
			Hearth.InkBold(b, item.CaptionLines[c], new Vector2(card.X + 12, capY + c * capStep), Hearth.Quill, 0.72f);
		}

		hits.Add(card, item.OpenAction, clip);
		if (_lightboxIndex < 0)
		{
			AddFocus(BodyFocusBase + idx, card, item.FocusKey, clip);
		}
	}

	private void DrawPolaroidWell(SpriteBatch b, PolaroidCache item, Rectangle well)
	{
		Hearth.Fill(b, Hearth.Inflate(well, 1), Hearth.Seam);
		Hearth.Fill(b, well, WellDark);

		Texture2D? tex = GetPolaroidTexture(item.Entry.FileName);
		if (tex != null && !tex.IsDisposed && tex.Width > 0 && tex.Height > 0)
		{
			Rectangle src = AspectCropSource(tex.Width, tex.Height, well.Width / (float)Math.Max(1, well.Height));
			b.Draw(tex, well, src, Color.White);
			return;
		}

		int skyH = (int)(well.Height * 0.56f);
		Hearth.Fill(b, new Rectangle(well.X, well.Y, well.Width, skyH), Hearth.AmberPale);
		Hearth.Fill(b, new Rectangle(well.X, well.Y + skyH / 2, well.Width, skyH - skyH / 2), Hearth.Honey);
		Hearth.Fill(b, new Rectangle(well.X, well.Y + skyH, well.Width, well.Height - skyH), Hearth.LeafPale);
		Hearth.Fill(b, new Rectangle(well.X + 8, well.Y + skyH - 3, Math.Max(8, well.Width - 16), 3), Hearth.Amber * 0.7f);

		int cameoSize = Math.Clamp(Math.Min(well.Width, well.Height) - 18, 40, 100);
		Rectangle cameo = new Rectangle(well.Center.X - cameoSize / 2, well.Center.Y - cameoSize / 2 + 4, cameoSize, cameoSize);
		Hearth.Cameo(b, cameo, ShellText.Npc(item.Entry.NpcName), item.InitialChar);
	}

	private void DrawLightbox(SpriteBatch b, Rectangle area, Hits hits, PolaroidCache item)
	{
		b.Draw(Game1.fadeToBlackRect, area, Color.Black * 0.62f);
		hits.Add(area, _closeLightboxAction);

		int cardW = Math.Min(460, Math.Max(280, area.Width - 48));
		int wellH = Math.Min(260, Math.Max(130, (cardW - 36) * 224 / 320));
		int maxCardH = Math.Max(180, area.Height - (area.Height < 240 ? 16 : 36));
		int cardH = Math.Min(maxCardH, wellH + 144);
		if (area.Height < 290)
		{
			wellH = Math.Min(160, Math.Max(74, cardH - 138));
		}
		else if (wellH + 144 > cardH)
		{
			wellH = Math.Max(110, cardH - 144);
		}
		Rectangle card = new Rectangle(area.Center.X - cardW / 2, area.Center.Y - cardH / 2, cardW, cardH);
		hits.Add(card, _noopAction);

		Hearth.Fill(b, new Rectangle(card.X + 5, card.Y + 6, card.Width, card.Height), Hearth.Bark * 0.45f);
		Hearth.Bordered(b, card, Hearth.Slip, Hearth.SlipEdge, 8, 4);

		Rectangle well = new Rectangle(card.X + 18, card.Y + 18, card.Width - 36, wellH);
		DrawPolaroidWell(b, item, well);

		Hearth.Ink(b, item.ShownLightboxMetaText, new Vector2(card.X + 18, well.Bottom + 10), Hearth.QuillSoft, 0.74f);
		Hearth.InkBold(b, item.ShownLightboxCaptionText, new Vector2(card.X + 18, well.Bottom + 36), Hearth.Quill, 0.92f);

		Rectangle closeBtn = new Rectangle(card.Center.X - 80, card.Bottom - 50, 160, 38);
		Hearth.PressPlate(b, closeBtn, _closeLabel, hover: Hearth.Hover(closeBtn), scale: 0.78f);
		hits.Add(closeBtn, _closeLightboxAction);
		AddFocus(BodyFocusBase + 99, closeBtn, "fj_lightbox_close");
	}

	private static void DrawCorkboard(SpriteBatch b, Rectangle r)
	{
		Hearth.Bordered(b, r, CorkBase, Hearth.SlipEdge, 10, 4);
		Rectangle inner = Hearth.Inflate(r, -6);
		Hearth.Bordered(b, inner, CorkBase, CorkDark, 6, 2);
		const int tile = 16;
		for (int y = inner.Y + 4; y + 4 < inner.Bottom; y += tile)
		{
			for (int x = inner.X + 4; x + 4 < inner.Right; x += tile)
			{
				int h = Hearth.Speckle(x / tile, y / tile);
				if ((h & 7) == 0)
				{
					Hearth.Fill(b, new Rectangle(x, y, 4, 4), (h & 16) == 0 ? CorkDark * 0.45f : CorkLight * 0.55f);
				}
			}
		}
	}

	private static int DrawCenteredLines(SpriteBatch b, int x, int y, int w, List<string> lines, int lineH, Color color, float scale, int maxBottom = int.MaxValue)
	{
		for (int i = 0; i < lines.Count; i++)
		{
			if (y + lineH > maxBottom)
			{
				break;
			}
			Hearth.InkMiddle(b, lines[i], new Rectangle(x, y, w, lineH), color, scale);
			y += lineH;
		}
		return y;
	}

	private static void PortraitGridLayout(int innerW, bool compact, out int cols, out int frameSize, out int gap)
	{
		cols = innerW >= 320 ? 4 : 2;
		gap = compact ? 8 : 12;
		frameSize = cols == 4 ? Math.Clamp((innerW - gap * 3) / 4, 60, 108) : Math.Clamp((innerW - gap) / 2, 64, 104);
	}

	private static void PolaroidGridLayout(int boardW, bool compact, out int cols, out int cardW, out int gap)
	{
		int gridW = Math.Max(64, boardW - 16);
		gap = compact ? 10 : 14;
		int minCardW = compact ? 190 : 220;
		int availW = Math.Max(minCardW, gridW - 28);
		cols = Math.Clamp((availW + gap) / (minCardW + gap), 1, 3);
		cardW = Math.Max(168, (availW - gap * (cols - 1)) / cols);
	}

	private void EnsureWrapCache(int areaWidth, int contentW, int bodyWidth, bool compact)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (!_wrapDirty && _cachedAreaWidth == areaWidth && _cachedWrapWidth == contentW && _cachedBodyWidth == bodyWidth && _cachedWrapCompact == compact && _cachedWrapLang == lang)
		{
			return;
		}
		_wrapDirty = false;
		_cachedAreaWidth = areaWidth;
		_cachedWrapWidth = contentW;
		_cachedBodyWidth = bodyWidth;
		_cachedWrapCompact = compact;
		_cachedWrapLang = lang;

		int tabPad = compact ? 8 : 16;
		int tabGap = compact ? 6 : 10;
		int tabW = (Math.Max(180, areaWidth - tabPad * 2) - tabGap * 2) / 3;
		float tabScale = compact ? 0.72f : 0.82f;
		_shownTabLabels[0] = Hearth.Truncate(Tr.Get("familyJournal.tab.kids", "成长档案"), tabW - 14, tabScale);
		_shownTabLabels[1] = Hearth.Truncate(Tr.Get("familyJournal.tab.milestones", "家庭手账"), tabW - 14, tabScale);
		_shownTabLabels[2] = Hearth.Truncate(Tr.Get("familyJournal.tab.polaroids", "亲子拍立得"), tabW - 14, tabScale);

		int pad = compact ? 14 : 22;
		int innerW = Math.Max(140, contentW - pad * 2);
		bool splitTwoCol = !compact && innerW >= 560;
		int detailW = splitTwoCol ? Math.Max(120, (innerW - 24) / 2) : innerW;
		int meterColW = detailW;

		PortraitGridLayout(innerW, compact, out _, out int frameSize, out int pGap);
		int maxExprW = Math.Max(32, frameSize + pGap - 4);
		_shownExprLabels[0] = Hearth.Truncate(Tr.Get("familyJournal.expr.neutral", "平静"), maxExprW, 0.68f);
		_shownExprLabels[1] = Hearth.Truncate(Tr.Get("familyJournal.expr.happy", "开心"), maxExprW, 0.68f);
		_shownExprLabels[2] = Hearth.Truncate(Tr.Get("familyJournal.expr.shy", "害羞"), maxExprW, 0.68f);
		_shownExprLabels[3] = Hearth.Truncate(Tr.Get("familyJournal.expr.sad", "委屈"), maxExprW, 0.68f);

		_metersTitle = Tr.Get("familyJournal.meters.title", "陪伴与成长计数");
		_sectionTraits = Tr.Get("familyJournal.section.traits", "性格倾向");
		_sectionProp = Tr.Get("familyJournal.section.prop", "卧室演进摆件");
		_sectionPersona = Tr.Get("familyJournal.section.persona", "成长印象");
		_petAlertsTitle = Tr.Get("familyJournal.petAlerts", "宠物提醒");
		_milestonesTitle = Tr.Get("familyJournal.milestones", "家庭里程碑");
		string rawViewPol = Tr.Get("familyJournal.viewPolaroid", "查看拍立得");
		_viewPolaroidBtnW = Math.Min(Math.Max(80, contentW - 36), (int)Hearth.Width(rawViewPol, 0.72f) + 28);
		_viewPolaroidLabel = Hearth.Truncate(rawViewPol, Math.Max(40, _viewPolaroidBtnW - 14), 0.72f);
		_closeLabel = Hearth.Truncate(Tr.Get("familyJournal.close", "关闭"), 146, 0.78f);

		string[] rawMeters =
		{
			Tr.Get("familyJournal.meter.chats", "聊天"), Tr.Get("familyJournal.meter.plays", "互动"),
			Tr.Get("familyJournal.meter.gifts", "礼物"), Tr.Get("familyJournal.meter.classes", "旁听"),
			Tr.Get("familyJournal.meter.runaways", "出走")
		};
		float meterCrisp = Hearth.Crisp(0.74f);
		int maxMeterW = 0;
		for (int i = 0; i < 5; i++)
		{
			maxMeterW = Math.Max(maxMeterW, (int)Math.Ceiling(Game1.smallFont.MeasureString(Glyphs.Fix(rawMeters[i])).X * meterCrisp));
		}
		_maxMeterLabelW = maxMeterW;
		int meterLabelColW = Math.Clamp(_maxMeterLabelW + 12, 64, Math.Max(70, meterColW / 2));
		for (int i = 0; i < 5; i++)
		{
			_shownMeterNames[i] = Hearth.Truncate(rawMeters[i], Math.Max(24, meterLabelColW - 10), 0.74f);
		}

		FillWrapped(_kidsEmptyTitleLines, Tr.Get("familyJournal.kids.empty", "家里还没有长大的孩子"), Math.Max(80, bodyWidth - 40), 0.9f, 2);
		FillWrapped(_kidsEmptyHintLines, Tr.Get("familyJournal.kids.emptyHint", "等农舍里的小宝贝开始学步并慢慢长大，专长、四表情与成长点滴就会记在这里。"), Math.Max(80, bodyWidth - 40), 0.75f, 5);
		FillWrapped(_msEmptyTitleLines, Tr.Get("familyJournal.milestones.empty", "手账还空着一页"), Math.Max(80, contentW - 32), 0.9f, 2);
		FillWrapped(_msEmptyHintLines, Tr.Get("familyJournal.milestones.emptyHint", "周末亲子出游、佩妮家访、结婚纪念日或宠物新动态，都会记在这里。"), Math.Max(80, contentW - 32), 0.74f, 5);

		int boardW = Math.Max(80, bodyWidth - (compact ? 8 : 14) * 2);
		FillWrapped(_polEmptyTitleLines, Tr.Get("familyJournal.polaroids.empty", "还没有亲子拍立得留念"), Math.Max(60, boardW - 36), 0.88f, 2);
		FillWrapped(_polEmptyHintLines, Tr.Get("familyJournal.polaroids.emptyHint", "周末带孩子去出游，或在正式约会拍立得相册里留下合影，照片就会钉在这里。"), Math.Max(60, boardW - 36), 0.74f, 5);
		string rawGallery = Tr.Get("familyJournal.openDateGallery", "打开约会拍立得墙");
		_openGalleryBtnW = Math.Clamp((int)Hearth.Width(rawGallery, 0.78f) + 36, 80, Math.Max(80, boardW - 36));
		_openGalleryLabel = Hearth.Truncate(rawGallery, Math.Max(40, _openGalleryBtnW - 14), 0.78f);

		float swScale = compact ? 0.72f : 0.78f;
		float nameScale = compact ? 0.98f : 1.12f;
		for (int i = 0; i < _kids.Count; i++)
		{
			KidCache kc = _kids[i];
			kc.SwitcherPillW = Math.Clamp((int)Hearth.Width(kc.SwitcherLabel, swScale) + 26, 96, contentW);
			kc.ShownSwitcherLabel = Hearth.Truncate(kc.SwitcherLabel, Math.Max(32, kc.SwitcherPillW - 14), swScale);

			kc.ShownStageText = Hearth.Truncate(kc.StageText, Math.Max(40, innerW / 2 - 18), 0.72f);
			int stageTagW = Hearth.TagWidth(kc.ShownStageText, 0.72f);
			int rawNameW = (int)Hearth.Width(kc.SafeName, nameScale);
			int rawSpecW = Hearth.TagWidth(kc.SpecialtyText, 0.74f);
			int oneRowMaxNameW = innerW - stageTagW - rawSpecW - 22;
			if (!compact && oneRowMaxNameW >= Math.Min(rawNameW, 130) && rawSpecW <= innerW / 2)
			{
				kc.SpecialtyOnNextLine = false;
				kc.HeaderH = 52;
				kc.ShownName = Hearth.Truncate(kc.SafeName, Math.Max(60, oneRowMaxNameW), nameScale);
				kc.ShownSpecialtyText = kc.SpecialtyText;
			}
			else
			{
				kc.SpecialtyOnNextLine = true;
				kc.HeaderH = 78;
				kc.ShownName = Hearth.Truncate(kc.SafeName, Math.Max(50, innerW - stageTagW - 12), nameScale);
				kc.ShownSpecialtyText = Hearth.Truncate(kc.SpecialtyText, Math.Max(40, innerW - 18), compact ? 0.72f : 0.74f);
			}
			kc.ShownNameW = (int)Hearth.Width(kc.ShownName, nameScale);

			FillWrapped(kc.TraitsLines, string.IsNullOrWhiteSpace(kc.Data.TraitsSummary) ? Tr.Get("familyJournal.traits.none", "还在慢慢观察世界，性格正在成型") : ShellText.Clean(kc.Data.TraitsSummary), detailW, 0.74f, 3);
			FillWrapped(kc.PropLines, string.IsNullOrWhiteSpace(kc.Data.CornerPropHint) ? Tr.Get("familyJournal.prop.none", "少年确立专长后，卧室角落会慢慢长出专属小摆件") : ShellText.Clean(kc.Data.CornerPropHint), detailW, 0.74f, 3);
			FillWrapped(kc.PersonaLines, string.IsNullOrWhiteSpace(kc.Data.PersonaSummary) ? Tr.Get("familyJournal.persona.none", "记录每天的陪伴、礼物与小镇见闻") : ShellText.Clean(kc.Data.PersonaSummary), detailW, 0.74f, 4);
		}

		int alertTextW = Math.Max(120, contentW - 32);
		for (int i = 0; i < _petAlerts.Count; i++)
		{
			PetAlertCache ac = _petAlerts[i];
			ac.ShownBadgeText = Hearth.Truncate(ac.BadgeText, Math.Max(24, contentW - 52 - ac.TimeTextW), 0.72f);
			FillWrapped(ac.TextLines, ShellText.Clean(ac.Data.Text), alertTextW, 0.74f, 2);
		}

		int msTextW = Math.Max(120, contentW - 36);
		for (int i = 0; i < _milestones.Count; i++)
		{
			MilestoneCache mc = _milestones[i];
			int totalTagBudget = Math.Max(60, contentW - 42 - mc.DayLabelW);
			if (mc.ActorLabel.Length == 0)
			{
				mc.ShownKindLabel = Hearth.Truncate(mc.KindLabel, Math.Max(24, totalTagBudget - 18), 0.7f);
				mc.ShownActorLabel = "";
			}
			else
			{
				int kindTagW = Hearth.TagWidth(mc.KindLabel, 0.7f);
				int actorTagW = Hearth.TagWidth(mc.ActorLabel, 0.7f);
				if (kindTagW + 8 + actorTagW <= totalTagBudget)
				{
					mc.ShownKindLabel = mc.KindLabel;
					mc.ShownActorLabel = mc.ActorLabel;
				}
				else
				{
					int availBoth = Math.Max(48, totalTagBudget - 8);
					int maxKindTagW = Math.Clamp(kindTagW, Math.Min(kindTagW, availBoth / 2), Math.Max(40, availBoth - 48));
					mc.ShownKindLabel = Hearth.Truncate(mc.KindLabel, Math.Max(20, maxKindTagW - 18), 0.7f);
					int maxActorTagW = availBoth - Hearth.TagWidth(mc.ShownKindLabel, 0.7f);
					mc.ShownActorLabel = maxActorTagW >= 32 ? Hearth.Truncate(mc.ActorLabel, Math.Max(14, maxActorTagW - 18), 0.7f) : "";
				}
			}
			mc.ShownTitleText = Hearth.Truncate(mc.TitleText, Math.Max(60, contentW - 36), 0.88f);
			FillWrapped(mc.SummaryLines, ShellText.Clean(mc.Data.Summary), msTextW, 0.74f, 4);
		}

		PolaroidGridLayout(boardW, compact, out _, out int cardW, out _);
		int polTextW = Math.Max(40, cardW - 24);
		int lbTextW = Math.Max(60, Math.Min(460, Math.Max(280, areaWidth - 48)) - 36);
		for (int i = 0; i < _polaroids.Count; i++)
		{
			PolaroidCache pc = _polaroids[i];
			pc.ShownFooterText = Hearth.Truncate(pc.FooterText, polTextW, 0.68f);
			FillWrapped(pc.CaptionLines, pc.CaptionText, polTextW, 0.72f, 2);
			pc.ShownCaptionText = pc.CaptionLines.Count > 0 ? pc.CaptionLines[0] : "";
			pc.ShownLightboxMetaText = Hearth.Truncate(pc.LightboxMetaText, lbTextW, 0.74f);
			pc.ShownLightboxCaptionText = Hearth.Truncate(pc.CaptionText, lbTextW, 0.92f);
		}
	}

	private static void FillWrapped(List<string> dest, string text, int width, float scale, int maxLines)
	{
		dest.Clear();
		List<string> lines = Hearth.WrapLines(text, Math.Max(60, width), scale);
		for (int i = 0; i < lines.Count && i < maxLines; i++)
		{
			string line = lines[i].TrimEnd();
			if (i == maxLines - 1 && lines.Count > maxLines)
			{
				line = Hearth.Truncate(line + "…", width, scale);
			}
			dest.Add(line);
		}
		if (dest.Count == 0)
		{
			dest.Add("—");
		}
	}

	private KidCache GetSelectedKid()
	{
		for (int i = 0; i < _kids.Count; i++)
		{
			string key = _kids[i].Data.Key ?? _kids[i].SafeName;
			if (string.Equals(key, _selectedKidKey, StringComparison.OrdinalIgnoreCase))
			{
				return _kids[i];
			}
		}
		return _kids[0];
	}

	private static void FillKidMeters(KidCache kc, FamilyKidSnapshot k)
	{
		int[] values = { Math.Max(0, k.Chats), Math.Max(0, k.Plays), Math.Max(0, k.Gifts), Math.Max(0, k.ClassesWatched), Math.Max(0, k.Runaways) };
		float[] caps = { 20f, 15f, 10f, 8f, 5f };
		for (int i = 0; i < 5; i++)
		{
			kc.MeterLabels[i] = values[i].ToString();
			kc.MeterRatios[i] = Math.Clamp(values[i] / caps[i], 0f, 1f);
		}
	}

	private void PreloadPortrait(string? asset)
	{
		if (string.IsNullOrWhiteSpace(asset) || _portraitCache.ContainsKey(asset)) return;
		try { _portraitCache[asset] = Game1.content.Load<Texture2D>(asset); }
		catch (Exception) { _portraitCache[asset] = null; }
	}

	private Texture2D? GetPortraitTexture(string? asset)
	{
		if (string.IsNullOrWhiteSpace(asset)) return null;
		if (!_portraitCache.TryGetValue(asset, out Texture2D? tex))
		{
			PreloadPortrait(asset);
			_portraitCache.TryGetValue(asset, out tex);
		}
		return tex != null && !tex.IsDisposed ? tex : null;
	}

	private void PreloadPolaroidTexture(string? fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName) || _polaroidTexCache.ContainsKey(fileName)) return;
		try { _polaroidTexCache[fileName] = Ctx.LoadFamilyPolaroidTex?.Invoke(fileName); }
		catch (Exception) { _polaroidTexCache[fileName] = null; }
	}

	private Texture2D? GetPolaroidTexture(string? fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName)) return null;
		if (!_polaroidTexCache.TryGetValue(fileName, out Texture2D? tex))
		{
			PreloadPolaroidTexture(fileName);
			_polaroidTexCache.TryGetValue(fileName, out tex);
		}
		return tex != null && !tex.IsDisposed ? tex : null;
	}

	private int FindPolaroidIndex(string? polaroidId)
	{
		if (string.IsNullOrWhiteSpace(polaroidId)) return -1;
		for (int i = 0; i < _polaroids.Count; i++)
		{
			if (string.Equals(_polaroids[i].Entry.Id, polaroidId, StringComparison.OrdinalIgnoreCase)) return i;
		}
		return -1;
	}

	private void OpenDateGallery()
	{
		Game1.playSound("smallSelect");
		if (Ctx.OpenPolaroidGallery != null) { Ctx.OpenPolaroidGallery(); return; }
		if (Ctx.CreatePolaroidGallery != null) { Host.Push(Ctx.CreatePolaroidGallery(Ctx)); return; }
		Host.Push(new PolaroidGalleryPage(Ctx));
	}

	private static IReadOnlyList<T> SafeInvoke<T>(Func<IReadOnlyList<T>>? getter)
	{
		if (getter == null) return Array.Empty<T>();
		try { return getter() ?? Array.Empty<T>(); }
		catch (Exception) { return Array.Empty<T>(); }
	}

	private static string FallbackStageLabel(string? stage) => (stage ?? "").Trim().ToLowerInvariant() switch
	{
		"teen" => Tr.Get("familyJournal.stage.teen", "少年"),
		"school" => Tr.Get("familyJournal.stage.school", "学童"),
		_ => Tr.Get("familyJournal.stage.toddler", "学步")
	};

	private static (Color Fill, Color Ink) SpecialtyColors(string? specialty) => KidSpecialties.Normalize(specialty) switch
	{
		KidSpecialties.FarmHelper => (Hearth.LeafPale, Hearth.LeafDeep),
		KidSpecialties.Angler => (Hearth.AmberPale, Hearth.Quill),
		KidSpecialties.MuseumScholar => (Hearth.RosePale, Hearth.Berry),
		KidSpecialties.ForestExplorer => (Hearth.Honey, Hearth.Rust),
		_ => (Hearth.ParchmentDeep, Hearth.QuillSoft)
	};

	private static (string Label, Color Fill, Color Ink) MilestoneStyle(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
	{
		"weekendouting" => (Tr.Get("familyJournal.kind.weekendOuting", "周末出游"), Hearth.LeafPale, Hearth.LeafDeep),
		"pennypta" => (Tr.Get("familyJournal.kind.pennyPta", "佩妮家访"), Hearth.AmberPale, Hearth.Quill),
		"anniversary" => (Tr.Get("familyJournal.kind.anniversary", "婚后纪念日"), Hearth.RosePale, Hearth.Berry),
		"furniture" => (Tr.Get("familyJournal.kind.furniture", "家具摆件"), Hearth.Honey, Hearth.Quill),
		"petjoin" => (Tr.Get("familyJournal.kind.petJoin", "宠物家人"), Hearth.AmberPale, Hearth.Rust),
		"dinner" => (Tr.Get("familyJournal.kind.dinner", "家庭晚餐"), Hearth.ParchmentDeep, Hearth.Quill),
		"specialty" => (Tr.Get("familyJournal.kind.specialty", "专长觉醒"), Hearth.LeafPale, Hearth.LeafDeep),
		_ => (string.IsNullOrWhiteSpace(kind) ? Tr.Get("familyJournal.kind.default", "日常") : kind!, Hearth.ParchmentDeep, Hearth.QuillSoft)
	};

	private static string PetAlertKindLabel(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
	{
		"water" or "thirsty" => Tr.Get("familyJournal.petKind.water", "水碗提醒"),
		"door" or "outside" => Tr.Get("familyJournal.petKind.door", "门窗提醒"),
		"affection" or "lonely" => Tr.Get("familyJournal.petKind.lonely", "想贴贴"),
		"runaway" => Tr.Get("familyJournal.petKind.runaway", "寻人提醒"),
		"unfed" => Tr.Get("familyJournal.petKind.unfed", "喂食提醒"),
		_ => string.IsNullOrWhiteSpace(kind) ? Tr.Get("familyJournal.petKind.hint", "悄悄话") : ShellText.Clean(kind)
	};

	private static string FormatDay(int day) => day > 0
		? Tr.Get("familyJournal.dayNum", "第 {{day}} 天", ("day", day))
		: Tr.Get("familyJournal.dayToday", "近期");

	private static string FormatAlertWhen(int day, int time)
	{
		string d = FormatDay(day);
		return time <= 0 ? d : d + $" {time / 100}:{time % 100:00}";
	}

	private static Rectangle AspectCropSource(int texW, int texH, float targetAspect)
	{
		if (texW <= 0 || texH <= 0 || targetAspect <= 0f) return new Rectangle(0, 0, Math.Max(1, texW), Math.Max(1, texH));
		float texAspect = texW / (float)texH;
		if (texAspect > targetAspect)
		{
			int cropW = Math.Max(1, (int)MathF.Round(texH * targetAspect));
			return new Rectangle((texW - cropW) / 2, 0, cropW, texH);
		}
		int cropH = Math.Max(1, (int)MathF.Round(texW / targetAspect));
		return new Rectangle(0, (texH - cropH) / 2, texW, cropH);
	}

	private void AddFocus(int id, Rectangle bounds, string name, Rectangle? clip = null)
	{
		if (clip.HasValue && !clip.Value.Contains(bounds.Center)) return;
		ClickableComponent cc;
		if (_focusPoolCursor < _focusPool.Count)
		{
			cc = _focusPool[_focusPoolCursor];
			cc.bounds = bounds;
			cc.name = name;
		}
		else
		{
			cc = new ClickableComponent(bounds, name);
			_focusPool.Add(cc);
		}
		_focusPoolCursor++;
		cc.myID = id;
		cc.upNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.downNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.leftNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		cc.rightNeighborID = ClickableComponent.SNAP_AUTOMATIC;
		_focusTargets.Add(cc);
	}

	private void RebuildFocusChain()
	{
		int count = _focusTargets.Count;
		for (int i = 0; i < count; i++)
		{
			ClickableComponent a = _focusTargets[i];
			int ax = a.bounds.Center.X;
			int ay = a.bounds.Center.Y;
			int bestLeft = -1, bestRight = -1, bestUp = ClickableComponent.SNAP_AUTOMATIC, bestDown = -1;
			int bestLeftScore = int.MaxValue, bestRightScore = int.MaxValue, bestUpScore = int.MaxValue, bestDownScore = int.MaxValue;
			for (int j = 0; j < count; j++)
			{
				if (i == j)
				{
					continue;
				}
				ClickableComponent b = _focusTargets[j];
				int dx = b.bounds.Center.X - ax;
				int dy = b.bounds.Center.Y - ay;
				int adx = Math.Abs(dx);
				int ady = Math.Abs(dy);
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
}
