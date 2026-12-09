using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.Game.Persona;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>一位村民的角色卡：左边默认人设，中间自己写的，右边合起来 AI 实际看到的。</summary>
internal sealed class CardEditorPage : ShellPage
{
	/// <summary>性格、外貌、背景、说话方式基本不限字数（玩家会贴整份人设）。</summary>
	private const int MaxText = 99999;

	private sealed record Slot(string Label, string Hint, TextArea Area, int Height);

	public static readonly PixelArt Pencil = PixelArt.Of(PixelArt.Inks(('e', new Color(250, 196, 170)), ('t', new Color(120, 120, 130))),
		"..........kk",
		".........kpk",
		"........kyyk",
		".......kyyk.",
		"......kyyk..",
		".....kyyk...",
		"....kyyk....",
		"...kyyk.....",
		"..keyk......",
		"..kek.......",
		".ktk........",
		".kk.........");

	private readonly string _npc;

	private readonly FieldSet _fields = new FieldSet();

	private readonly Slot[] _slots;

	private readonly Scroller _left = new Scroller();

	private readonly Scroller _mid = new Scroller();

	private readonly Scroller _right = new Scroller();

	private Rectangle _leftView;

	private Rectangle _midView;

	private Rectangle _rightView;

	private NpcPersona _default = null!;

	private string _saved = "";

	private NpcPersona _preview = null!;

	private string _warnedAt = "";

	private TextArea? _lastFocused;

	// 孩子的卡：_npc 是记录键，名字另给；卡存在存档里，没有试聊和社交标签。
	private readonly string? _kidName;

	private readonly List<string> _examples = new List<string>();

	private CharacterCard? _trialDraft;

	private int _narrowTab = 1;

	private string _proseCacheText = "";

	private int _proseCacheW;

	private List<string> _proseCacheLines = new List<string>();

	private string _defaultCacheText = "";

	private int _defaultCacheW;

	private List<string> _defaultCacheLines = new List<string>();

	private int _examplesVersion;

	private int _examplesCacheVersion = -1;

	private int _examplesCacheW;

	private readonly List<List<string>> _examplesCacheLines = new List<List<string>>();

	private bool _previewDirty = true;

	private readonly string[] _cachedSlotTexts = new string[6];

	private readonly string[] _cachedSlotCounts = new string[6];

	private readonly int[] _cachedSlotCountLens = { -1, -1, -1, -1, -1, -1 };

	private readonly List<string>[] _slotHintWraps = new List<string>[6];

	private int _slotHintW;

	private LocalizedContentManager.LanguageCode _slotHintLang = (LocalizedContentManager.LanguageCode)(-1);

	private LocalizedContentManager.LanguageCode _previewLang = (LocalizedContentManager.LanguageCode)(-1);

	private CharacterCard _cachedDraft = new CharacterCard();

	private bool _cachedDirty;

	private (string Mode, Color Fill, Color Ink) _cachedBadge;

	private string _cachedPreviewText = "";

	private string _cachedPreviewCount = "";

	private string _defaultSourcePersonality = "";

	private string _defaultGrown = "";

	private string _defaultSourceGrown = "";

	private LocalizedContentManager.LanguageCode _defaultLang = (LocalizedContentManager.LanguageCode)(-1);

	private string _defaultCombined = "";

	private string[]? _narrowTabs;

	private LocalizedContentManager.LanguageCode _narrowTabsLang = (LocalizedContentManager.LanguageCode)(-1);

	private string _notice = "";

	private int _noticeUntil;

	private readonly List<int> _actionIds = new List<int>(6);

	private readonly List<(int ActionId, string Label, int RelX, int RelY, int W)> _bottomButtons = new List<(int, string, int, int, int)>(6);

	private int _bottomCacheW = -1;

	private bool _bottomCacheDirty;

	private bool _bottomCacheHasTrial;

	private bool _bottomCacheHasIdCard;

	private LocalizedContentManager.LanguageCode _bottomCacheLang = (LocalizedContentManager.LanguageCode)(-1);

	private int _bottomSaveRelX;

	private int _bottomSaveRelY;

	private int _bottomSaveW;

	private string _bottomSaveLabel = "";

	private bool _bottomFitsSingleRow;

	private string _bottomTip = "";

	private int _bottomTipRelX;

	private bool _bottomShowTip;

	private int _bottomHeight;

	private IdCardExportResult? _idCardModal;

	public CardEditorPage(ShellContext ctx, string npc, string? kidName = null) : base(ctx)
	{
		_npc = npc;
		_kidName = kidName;
		_slots = new[]
		{
			new Slot(Tr.Get("card.displayName", "显示名"), Tr.Get("card.displayNameHint", "AI 用这个名字称呼这位村民；不填用游戏里的名字。"), _fields.Add(24, singleLine: true), 56),
			new Slot(Tr.Get("card.personality", "性格"), Tr.Get("card.personalityHint", "写了就整个替换默认人设；留空则保留默认，只把下面几项补上去。"), _fields.Add(MaxText, Tr.Get("card.personalityPlaceholder", "身份、性子、和谁亲近、怕什么、想要什么……")), 220),
			new Slot(Tr.Get("card.appearance", "外貌"), Tr.Get("card.appearanceHint", "长相、穿着、身上的小特征。"), _fields.Add(MaxText), 96),
			new Slot(Tr.Get("card.lore", "背景"), Tr.Get("card.loreHint", "过去的经历、家里的事、没对人说过的秘密。"), _fields.Add(MaxText), 150),
			new Slot(Tr.Get("card.tags", "社交标签"), Tr.Get("card.tagsHint", "几个词就够，用顿号隔开，比如：爱热闹、记仇、护短。"), _fields.Add(200), 56),
			new Slot(Tr.Get("card.speech", "说话方式"), Tr.Get("card.speechHint", "口头禅、语气、爱用的词。"), _fields.Add(MaxText), 96)
		};
		if (_kidName != null)
		{
			_slots[1] = _slots[1] with { Hint = Tr.Get("card.kidPersonalityHint", "写了就替换默认的孩子性格；不管写什么，孩子说话都会像个小孩。") };
			_slots[4].Area.Locked = true;
		}
		Fill(StoredCard());
		_saved = Snapshot();
	}

	private CharacterCard? StoredCard() => _kidName != null ? Ctx.KidCards?.Get(_npc) : Ctx.Npcs.Cards.Get(_npc);

	private string ShownName => _kidName ?? Ctx.Display(_npc);

	private NpcPersona PreviewOf(CharacterCard? card)
	{
		if (_kidName == null)
		{
			return Ctx.Npcs.Preview(_npc, card);
		}
		StardewValley.Characters.Child? child = AISV.Game.Social.Kids.Find(_npc);
		ChildContext c = child == null ? new ChildContext { Name = _kidName } : AISV.Game.Social.Kids.Context(child, null, Ctx.Display, null, "中文");
		ChildContext withCard = new ChildContext { Key = c.Key, Name = c.Name, Boy = c.Boy, Stage = c.Stage, ParentName = c.ParentName, ParentRole = c.ParentRole, Card = card };
		return new NpcPersona(c.Name, ChildPrompts.Persona(withCard), card?.Replaces == true ? PersonaSource.Card : PersonaSource.Generated, card?.DisplayName ?? "");
	}

	public override string Title => ShownName;

	public override bool CapturesKeys => _fields.Typing;

	internal bool IsIdCardModalOpen => _idCardModal != null;

	internal override bool ModalActive => _idCardModal != null;

	public override void Reload()
	{
		_default = PreviewOf(null);
		_defaultGrown = _kidName == null ? Ctx.Npcs.Growth?.Invoke(_npc, Ctx.Npcs.Cards.Cached(_npc)) ?? "" : "";
		_previewDirty = true;
	}

	/// <summary>和 <see cref="_slots"/> 同样的顺序。</summary>
	private static string[] Values(CharacterCard c) => new[] { c.DisplayName, c.Personality, c.Appearance, c.Lore, c.SocialTags, c.Speech };

	/// <summary>填进各栏；返回有没有哪栏超长被截掉。</summary>
	private bool Fill(CharacterCard? card)
	{
		string[] values = Values(card ?? new CharacterCard());
		bool clipped = false;
		for (int i = 0; i < _slots.Length; i++)
		{
			string v = (values[i] ?? "").Trim();
			clipped |= v.Length > _slots[i].Area.MaxChars;
			_slots[i].Area.Text = v;
		}
		_examples.Clear();
		if (card?.Examples != null)
		{
			foreach (string ex in card.Examples)
			{
				string clean = (ex ?? "").Trim();
				if (clean.Length > 0 && _examples.Count < 4)
				{
					_examples.Add(clean);
				}
			}
		}
		_examplesVersion++;
		_previewDirty = true;
		return clipped;
	}

	private CharacterCard Draft() => new CharacterCard
	{
		DisplayName = _slots[0].Area.Text.Trim(),
		Personality = _slots[1].Area.Text.Trim(),
		Appearance = _slots[2].Area.Text.Trim(),
		Lore = _slots[3].Area.Text.Trim(),
		SocialTags = _slots[4].Area.Text.Trim(),
		Speech = _slots[5].Area.Text.Trim(),
		Examples = _examples.ToList()
	};

	private string Snapshot() => string.Join("\u0001", _slots.Select(s => s.Area.Text.Trim())) + "\u0002" + string.Join("\u0003", _examples);

	private bool Dirty => Snapshot() != _saved;

	private void EnsureDraftCache()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		bool changed = _previewDirty || _previewLang != lang || _preview == null;
		if (!changed)
		{
			for (int i = 0; i < _slots.Length; i++)
			{
				if (!ReferenceEquals(_cachedSlotTexts[i], _slots[i].Area.Text))
				{
					changed = true;
					break;
				}
			}
		}
		if (!changed)
		{
			return;
		}
		_previewDirty = false;
		_previewLang = lang;
		for (int i = 0; i < _slots.Length; i++)
		{
			_cachedSlotTexts[i] = _slots[i].Area.Text;
		}
		_cachedDraft = Draft();
		_cachedDirty = Snapshot() != _saved;
		_preview = PreviewOf(_cachedDraft);
		_cachedBadge = _cachedDraft.IsEmpty
			? (Tr.Get("card.modeDefault", "用默认"), Hearth.Slip, Hearth.QuillSoft)
			: CardsPage.Badge(_cachedDraft);
		if (_cachedBadge.Fill == Hearth.LeafPale)
		{
			_cachedBadge = (_cachedBadge.Mode, Hearth.Slip, _cachedBadge.Ink);
		}
		string name = _preview.DisplayNameOverride.Length > 0 ? _preview.DisplayNameOverride : ShownName;
		_cachedPreviewText = Tr.Get("card.previewName", "称呼：{{name}}", ("name", name)) + "\n\n" + _preview.Personality;
		_cachedPreviewCount = Tr.Get("card.chars", "{{n}} 字", ("n", _preview.Personality.Length));
	}

	private void SyncTrialExamples()
	{
		if (_trialDraft == null)
		{
			return;
		}
		_examples.Clear();
		if (_trialDraft.Examples != null)
		{
			foreach (string ex in _trialDraft.Examples)
			{
				string clean = (ex ?? "").Trim();
				if (clean.Length > 0 && _examples.Count < 4)
				{
					_examples.Add(clean);
				}
			}
		}
		_examplesVersion++;
		_trialDraft = null;
		_previewDirty = true;
	}

	public override void Scroll(int direction)
	{
		if (_idCardModal != null)
		{
			return;
		}
		if (Hearth.Hover(_leftView))
		{
			_left.Wheel(direction);
		}
		else if (Hearth.Hover(_rightView))
		{
			_right.Wheel(direction);
		}
		else
		{
			_mid.Wheel(direction);
		}
	}

	public override bool KeyPress(Keys key)
	{
		if (_idCardModal != null)
		{
			if (key == Keys.Escape)
			{
				CloseIdCardModal();
			}
			return true;
		}
		KeyboardState s = Game1.input.GetKeyboardState();
		if (key == Keys.Enter && (s.IsKeyDown(Keys.LeftControl) || s.IsKeyDown(Keys.RightControl)))
		{
			Save();
			return true;
		}
		if (_fields.KeyPress(key))
		{
			return true;
		}
		return _mid.PageKeys(key, _midView.Height - 80);
	}

	public override bool StepBack()
	{
		if (_idCardModal == null)
		{
			return false;
		}
		CloseIdCardModal();
		return true;
	}

	public override bool CanLeave()
	{
		SyncTrialExamples();
		string now = Snapshot();
		if (!Dirty || now == _warnedAt)
		{
			return true;
		}
		_warnedAt = now;
		_fields.BlurAll();
		ShowNotice(Tr.Get("card.unsaved", "角色卡还没保存；再来一次就不要这些改动了"));
		return false;
	}

	public override void Closed()
	{
		_fields.BlurAll();
		_idCardModal = null;
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		SyncTrialExamples();
		_fields.Update();
		EnsureDraftCache();
		_leftView = Rectangle.Empty;
		_midView = Rectangle.Empty;
		_rightView = Rectangle.Empty;
		const int pad = 24, gap = 16;
		int x = area.X + pad, w = Math.Max(220, area.Width - pad * 2);
		int bottomH = MeasureBottomHeight(w);
		int top = area.Y + 14;
		int bottom = area.Bottom - 12 - bottomH;
		if (area.Width < 760)
		{
			int tabW = w / 3;
			LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
			if (_narrowTabs == null || _narrowTabsLang != lang)
			{
				_narrowTabsLang = lang;
				_narrowTabs = new[]
				{
					Tr.Get("card.tabPreset", "参考预设"),
					Tr.Get("card.tabEdit", "编辑字段"),
					Tr.Get("card.tabPreview", "实时预览")
				};
			}
			string[] tabs = _narrowTabs;
			for (int i = 0; i < 3; i++)
			{
				Rectangle tab = new Rectangle(x + i * tabW, top, i == 2 ? w - tabW * 2 : tabW, 42);
				bool on = _narrowTab == i;
				Hearth.PaperTab(b, tab, Hearth.Truncate(tabs[i], tab.Width - 16, 0.8f), on, Hearth.Hover(tab), 0.8f);
				int idx = i;
				hits.Add(tab, () =>
				{
					if (_narrowTab != idx)
					{
						_narrowTab = idx;
						if (idx != 1)
						{
							_fields.BlurAll();
						}
						Game1.playSound("smallSelect");
					}
				});
			}
			Rectangle col = new Rectangle(x, top + 48, w, Math.Max(140, bottom - 10 - (top + 48)));
			if (_narrowTab == 0)
			{
				DrawDefault(b, col, hits);
			}
			else if (_narrowTab == 2)
			{
				DrawPreview(b, col, hits);
			}
			else
			{
				DrawFields(b, col, hits);
			}
		}
		else
		{
			int side = Math.Clamp(w * 28 / 100, 240, 420);
			int midW = w - side * 2 - gap * 2;
			Rectangle left = new Rectangle(x, top, side, bottom - 12 - top);
			Rectangle mid = new Rectangle(left.Right + gap, top, midW, left.Height);
			Rectangle right = new Rectangle(mid.Right + gap, top, side, left.Height);
			DrawDefault(b, left, hits);
			DrawFields(b, mid, hits);
			DrawPreview(b, right, hits);
		}
		Bottom(b, new Rectangle(x, bottom, w, bottomH), hits);
		if (_idCardModal != null)
		{
			DrawIdCardModal(b, area, _idCardModal, hits, CloseIdCardModal, ShowNotice);
		}
		DrawLocalNotice(b, area, bottom, w);
	}

	private static Rectangle Column(SpriteBatch b, Rectangle r, string title, Color band, int rightReserve = 0)
	{
		Hearth.Bordered(b, r, Hearth.Slip, Hearth.SlipEdge, 14);
		Rectangle head = new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, 48);
		Hearth.FillRounded(b, head, band, 12);
		int maxTitleW = Math.Max(40, r.Width - 36 - (rightReserve > 0 ? rightReserve + 10 : 0));
		Hearth.InkBold(b, Hearth.Truncate(title, maxTitleW, 0.85f), new Vector2(r.X + 20, r.Y + 13), Hearth.Quill, 0.85f);
		return new Rectangle(r.X + 4, head.Bottom + 4, r.Width - 8, r.Bottom - head.Bottom - 10);
	}

	private void DrawDefault(SpriteBatch b, Rectangle r, Hits hits)
	{
		if (_default == null)
		{
			Reload();
		}
		string srcRaw = CardsPage.SourceName(_default!.Source);
		int maxTagW = Math.Max(64, (r.Width - 36) / 2);
		string src = Hearth.Truncate(srcRaw, Math.Max(40, maxTagW - 18), 0.66f);
		int srcW = Hearth.TagWidth(src, 0.66f);
		Rectangle body = Column(b, r, Tr.Get("card.default", "默认设定"), Hearth.ParchmentDeep, srcW);
		Hearth.Tag(b, new Vector2(r.Right - 16 - srcW, r.Y + 13), src, Hearth.Slip, Hearth.QuillSoft, 0.66f);
		Rectangle copy = new Rectangle(body.X + 12, body.Bottom - 48, body.Width - 24, 44);
		_leftView = new Rectangle(body.X, body.Y, body.Width, copy.Y - 8 - body.Y);
		// 这个存档里长出来的样子：只是看看，不进"抄进性格栏"。
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (!ReferenceEquals(_defaultSourcePersonality, _default.Personality) || !ReferenceEquals(_defaultSourceGrown, _defaultGrown) || _defaultLang != lang || _defaultCombined.Length == 0)
		{
			_defaultSourcePersonality = _default.Personality;
			_defaultSourceGrown = _defaultGrown;
			_defaultLang = lang;
			_defaultCombined = Fielded(_default.Personality) + (_defaultGrown.Length > 0 ? "\n\n" + Tr.Get("card.grown", "这个存档里的变化：") + _defaultGrown.Substring(_defaultGrown.IndexOf('：') + 1) : "");
		}
		string defaultText = _defaultCombined;
		int wrapW = Math.Max(60, _leftView.Width - 36);
		if (!ReferenceEquals(defaultText, _defaultCacheText) || wrapW != _defaultCacheW)
		{
			_defaultCacheText = defaultText;
			_defaultCacheW = wrapW;
			_defaultCacheLines = Hearth.WrapLines(defaultText, wrapW, 0.76f, paragraphGap: true);
		}
		ProseCached(b, _leftView, _left, _defaultCacheLines, Hearth.QuillSoft);
		Hearth.PressPlate(b, copy, Hearth.Truncate(Tr.Get("card.copyDefault", "抄进性格栏再改"), copy.Width - 16, 0.75f), hover: Hearth.Hover(copy), scale: 0.75f);
		hits.Add(copy, () =>
		{
			TextArea p = _slots[1].Area;
			if (p.Text.Trim().Length > 0)
			{
				ShowNotice(Tr.Get("card.personalityNotEmpty", "性格栏里已经有字了；先清空再抄"));
				return;
			}
			// 内置说话方式单独抄进"说话方式"栏，两样分开改。
			(string nature, string voice) = SplitVoice(_default.Personality);
			p.Text = nature.Length > p.MaxChars ? nature.Substring(0, p.MaxChars) : nature;
			TextArea speech = _slots[5].Area;
			if (voice.Length > 0 && speech.Text.Trim().Length == 0)
			{
				speech.Text = voice;
			}
			_previewDirty = true;
			_fields.Focus(p);
			Game1.playSound("coin");
		});
	}

	private void DrawPreview(SpriteBatch b, Rectangle r, Hits hits)
	{
		EnsureDraftCache();
		(string modeRaw, Color fill, Color ink) = _cachedBadge;
		int maxTagW = Math.Max(64, (r.Width - 36) / 2);
		string mode = Hearth.Truncate(modeRaw, Math.Max(40, maxTagW - 18), 0.66f);
		int modeW = Hearth.TagWidth(mode, 0.66f);
		Rectangle body = Column(b, r, Tr.Get("card.preview", "AI 实际看到的"), Hearth.LeafPale, modeW);
		Hearth.Tag(b, new Vector2(r.Right - 16 - modeW, r.Y + 13), mode, fill, ink, 0.66f);
		string text = _cachedPreviewText;
		string count = _cachedPreviewCount;
		Vector2 cp = new Vector2(body.Right - 12 - Hearth.Width(count, 0.66f), body.Bottom - Hearth.LineHeight(0.66f) - 6);
		int previewLh = Hearth.LineHeight(0.76f) + 4;
		int maxViewH = Math.Max(previewLh + 10, (int)cp.Y - 6 - body.Y);
		int visibleLines = Math.Max(1, (maxViewH - 12) / previewLh);
		int snappedH = Math.Min(maxViewH, 10 + visibleLines * previewLh);
		_rightView = new Rectangle(body.X, body.Y, body.Width, snappedH);
		int wrapW = Math.Max(60, _rightView.Width - 36);
		if (!ReferenceEquals(text, _proseCacheText) || wrapW != _proseCacheW)
		{
			_proseCacheText = text;
			_proseCacheW = wrapW;
			_proseCacheLines = Hearth.WrapLines(text, wrapW, 0.76f, paragraphGap: true);
		}
		DrawPreviewBody(b, _rightView, _right, hits);
		Hearth.Ink(b, count, cp, _preview.Personality.Length > 2400 ? Hearth.Rust : Hearth.QuillPale, 0.66f);
	}

	private void DrawPreviewBody(SpriteBatch b, Rectangle view, Scroller scroll, Hits hits)
	{
		const float scale = 0.76f;
		int lh = Hearth.LineHeight(scale) + 4;
		Hearth.BeginClip(b, view);
		int y = view.Y + 10 - scroll.Offset;
		for (int i = 0; i < _proseCacheLines.Count; i++)
		{
			if (y + lh >= view.Y && y < view.Bottom)
			{
				Hearth.Ink(b, _proseCacheLines[i], new Vector2(view.X + 16, y), Hearth.Quill, scale);
			}
			y += lh;
		}
		if (_examples.Count > 0)
		{
			int exW = Math.Max(60, view.Width - 78);
			if (_examplesCacheVersion != _examplesVersion || exW != _examplesCacheW)
			{
				_examplesCacheVersion = _examplesVersion;
				_examplesCacheW = exW;
				_examplesCacheLines.Clear();
				for (int i = 0; i < _examples.Count; i++)
				{
					_examplesCacheLines.Add(Hearth.WrapLines(ShellText.Clean(_examples[i]), exW, 0.72f));
				}
			}
			y += 10;
			Hearth.HLine(b, view.X + 16, y, Math.Max(40, view.Width - 32), Hearth.Seam, 1);
			y += 8;
			string exTitle = Tr.Get("card.examplesHeader", "已钉选例句（{{n}}/4）", ("n", _examples.Count));
			if (y + lh >= view.Y && y <= view.Bottom)
			{
				Hearth.InkBold(b, Hearth.Truncate(exTitle, view.Width - 32, 0.74f), new Vector2(view.X + 16, y), Hearth.LeafDeep, 0.74f);
			}
			y += lh + 4;
			int exLh = Hearth.LineHeight(0.72f) + 2;
			for (int i = 0; i < _examples.Count && i < _examplesCacheLines.Count; i++)
			{
				List<string> exLines = _examplesCacheLines[i];
				int cardH = Math.Max(28, exLines.Count * exLh + 10);
				Rectangle card = new Rectangle(view.X + 14, y, Math.Max(60, view.Width - 30), cardH);
				if (card.Bottom >= view.Y && card.Y <= view.Bottom)
				{
					Hearth.FillRounded(b, card, Hearth.LeafPale * 0.5f, 6);
					int ly = card.Y + 5;
					for (int k = 0; k < exLines.Count; k++)
					{
						Hearth.Ink(b, exLines[k], new Vector2(card.X + 8, ly), Hearth.Quill, 0.72f);
						ly += exLh;
					}
					Rectangle rm = new Rectangle(card.Right - 28, card.Y + 4, 24, 24);
					bool rmHover = Hearth.Hover(rm, view);
					Hearth.FillRounded(b, rm, rmHover ? Hearth.Rose : Hearth.ParchmentDeep, 6);
					Hearth.InkMiddle(b, "×", rm, rmHover ? Hearth.FrameInk : Hearth.QuillSoft, 0.76f);
					int idx = i;
					hits.Add(rm, () =>
					{
						if (idx >= 0 && idx < _examples.Count)
						{
							_examples.RemoveAt(idx);
							_examplesVersion++;
							_previewDirty = true;
							Game1.playSound("smallSelect");
						}
					}, view);
				}
				y += cardH + 6;
			}
		}
		Hearth.EndClip(b);
		scroll.Finish(b, view, y + 10, 6);
	}

	private static void ProseCached(SpriteBatch b, Rectangle view, Scroller scroll, List<string> lines, Color color)
	{
		const float scale = 0.76f;
		int lh = Hearth.LineHeight(scale) + 4;
		Hearth.BeginClip(b, view);
		int y = view.Y + 10 - scroll.Offset;
		for (int i = 0; i < lines.Count; i++)
		{
			if (y + lh >= view.Y && y <= view.Bottom)
			{
				Hearth.Ink(b, lines[i], new Vector2(view.X + 16, y), color, scale);
			}
			y += lh;
		}
		Hearth.EndClip(b);
		scroll.Finish(b, view, y + 10, 6);
	}

	private static readonly System.Text.RegularExpressions.Regex FieldLabel = new System.Text.RegularExpressions.Regex("(?<=[。；]) ?(?=(外貌|为人|日常|喜欢|讨厌|心里在意的|小习惯|镇上人怎么看|跟人相处|说话|说话方式|补充背景|社交标签)：)");

	/// <summary>默认设定一项一行，好读。</summary>
	internal static string Fielded(string text) => FieldLabel.Replace(text, "\n");

	/// <summary>拆出默认设定末尾的内置说话方式（" 说话：……"）。</summary>
	internal static (string Nature, string Voice) SplitVoice(string text)
	{
		int at = text.IndexOf(" 说话：", StringComparison.Ordinal);
		return at < 0 ? (text, "") : (text.Substring(0, at).Trim(), text.Substring(at + 4).Trim());
	}

	private static void Prose(SpriteBatch b, Rectangle view, Scroller scroll, string text, Color color)
	{
		const float scale = 0.76f;
		int lh = Hearth.LineHeight(scale) + 4;
		Hearth.BeginClip(b, view);
		int y = view.Y + 10 - scroll.Offset;
		foreach (string line in Hearth.WrapLines(text, view.Width - 36, scale, paragraphGap: true))
		{
			if (y + lh >= view.Y && y <= view.Bottom)
			{
				Hearth.Ink(b, line, new Vector2(view.X + 16, y), color, scale);
			}
			y += lh;
		}
		Hearth.EndClip(b);
		scroll.Finish(b, view, y + 10, 6);
	}

	private void DrawFields(SpriteBatch b, Rectangle r, Hits hits)
	{
		Rectangle body = Column(b, r, Tr.Get("card.mine", "我的设定"), Hearth.AmberPale);
		_midView = body;
		Hearth.BeginClip(b, body);
		int x = body.X + 16, w = body.Width - 32;
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_slotHintW != w || _slotHintLang != lang || _slotHintWraps[0] == null)
		{
			_slotHintW = w;
			_slotHintLang = lang;
			for (int i = 0; i < _slots.Length; i++)
			{
				_slotHintWraps[i] = Hearth.WrapLines(_slots[i].Hint, w, 0.68f);
			}
		}
		int labelLh = Hearth.LineHeight(0.8f) + 2;
		int hintLh = Hearth.LineHeight(0.68f);
		int y = body.Y + 12 - _mid.Offset;
		for (int i = 0; i < _slots.Length; i++)
		{
			Slot s = _slots[i];
			if (_kidName != null && i == 4)
			{
				continue;
			}
			Hearth.InkBold(b, s.Label, new Vector2(x, y), Hearth.Quill, 0.8f);
			int len = s.Area.Text.Length;
			if (_cachedSlotCountLens[i] != len)
			{
				_cachedSlotCountLens[i] = len;
				_cachedSlotCounts[i] = $"{len}/{s.Area.MaxChars}";
			}
			string count = _cachedSlotCounts[i];
			Hearth.Ink(b, count, new Vector2(x + w - Hearth.Width(count, 0.62f), y + 4), Hearth.QuillPale, 0.62f);
			y += labelLh;
			List<string> hintLines = _slotHintWraps[i];
			for (int k = 0; k < hintLines.Count; k++)
			{
				Hearth.Ink(b, hintLines[k], new Vector2(x, y), Hearth.QuillSoft, 0.68f);
				y += hintLh;
			}
			y += 6;
			s.Area.Bounds = new Rectangle(x, y, w, s.Height);
			s.Area.Draw(b);
			TextArea area = s.Area;
			hits.Add(s.Area.Bounds, () => _fields.Focus(area), body);
			y += s.Height + 18;
		}
		Hearth.EndClip(b);
		int bottom = y + _mid.Offset;
		_mid.Finish(b, body, y, 6);
		KeepFocusedVisible(body, bottom);
	}

	/// <summary>换到视野外的框时（比如按 Tab），把它滚进来；之后滚轮照常能滚。</summary>
	private void KeepFocusedVisible(Rectangle view, int contentBottom)
	{
		TextArea? f = _fields.Focused;
		if (f == _lastFocused)
		{
			return;
		}
		_lastFocused = f;
		if (f == null || contentBottom <= view.Bottom)
		{
			return;
		}
		if (f.Bounds.Bottom > view.Bottom)
		{
			_mid.By(f.Bounds.Bottom - view.Bottom + 12);
		}
		else if (f.Bounds.Y - 60 < view.Y)
		{
			_mid.By(f.Bounds.Y - 60 - view.Y);
		}
	}

	private int MeasureBottomHeight(int w)
	{
		EnsureBottomLayout(w);
		return _bottomHeight;
	}

	private static int ButtonW(string label) => (int)Hearth.Width(label, 0.75f) + 28;

	private static string ActionLabel(int index) => index switch
	{
		0 => Tr.Get("card.export", "复制成文字"),
		1 => Tr.Get("card.exportShare", "复制分享码"),
		2 => Tr.Get("card.import", "从剪贴板导入"),
		3 => Tr.Get("card.reset", "恢复默认"),
		4 => Tr.Get("card.trial", "试聊"),
		_ => Tr.Get("idcard.exportBtn", "导出身份证")
	};

	private void InvokeAction(int index)
	{
		switch (index)
		{
		case 0:
			Export();
			break;
		case 1:
			ExportShareCode();
			break;
		case 2:
			Import();
			break;
		case 3:
			Reset();
			break;
		case 4:
			CharacterCard draft = Draft();
			_trialDraft = draft;
			Host.Push(new CardTrialPage(Ctx, _npc, draft));
			break;
		case 5:
			ExportIdCard();
			break;
		}
	}

	private void EnsureBottomLayout(int width)
	{
		bool hasTrial = Ctx.TryChat != null && _kidName == null;
		bool hasIdCard = Ctx.ExportIdCardPng != null && _kidName == null;
		bool dirty = _cachedDirty;
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_bottomCacheW == width
			&& _bottomCacheDirty == dirty
			&& _bottomCacheHasTrial == hasTrial
			&& _bottomCacheHasIdCard == hasIdCard
			&& _bottomCacheLang == lang)
		{
			return;
		}
		_bottomCacheW = width;
		_bottomCacheDirty = dirty;
		_bottomCacheHasTrial = hasTrial;
		_bottomCacheHasIdCard = hasIdCard;
		_bottomCacheLang = lang;

		_actionIds.Clear();
		_actionIds.Add(0);
		_actionIds.Add(1);
		_actionIds.Add(2);
		_actionIds.Add(3);
		if (hasTrial)
		{
			_actionIds.Add(4);
		}
		if (hasIdCard)
		{
			_actionIds.Add(5);
		}
		_bottomSaveLabel = dirty ? Tr.Get("card.save", "保存") : Tr.Get("card.savedShort", "已保存");
		_bottomSaveW = Math.Clamp(Math.Max(140, (int)Hearth.Width(_bottomSaveLabel) + 40), 140, Math.Min(width, 240));

		int singleMaxRight = width - _bottomSaveW - 14;
		_bottomFitsSingleRow = true;
		int probeX = 0;
		for (int i = 0; i < _actionIds.Count; i++)
		{
			int bw = Math.Min(width, ButtonW(ActionLabel(_actionIds[i])));
			if (probeX + bw > singleMaxRight)
			{
				_bottomFitsSingleRow = false;
				break;
			}
			probeX += bw + 8;
		}

		_bottomButtons.Clear();
		int curX = 0;
		int row = 0;
		int maxRight = _bottomFitsSingleRow ? singleMaxRight : width;
		for (int i = 0; i < _actionIds.Count; i++)
		{
			int actionId = _actionIds[i];
			string label = ActionLabel(actionId);
			int bw = Math.Min(width, ButtonW(label));
			if (curX > 0 && curX + bw > maxRight)
			{
				curX = 0;
				row++;
			}
			_bottomButtons.Add((actionId, label, curX, 4 + row * 50, bw));
			curX += bw + 8;
		}

		int saveRow;
		if (_bottomFitsSingleRow)
		{
			saveRow = 0;
		}
		else if (curX + 14 + _bottomSaveW <= width)
		{
			saveRow = row;
		}
		else
		{
			saveRow = row + 1;
		}
		_bottomSaveRelX = width - _bottomSaveW;
		_bottomSaveRelY = 2 + saveRow * 50;
		_bottomTip = Tr.Get("card.keys", "Tab 下一栏 · Ctrl+Enter 保存");
		float tw = Hearth.Width(_bottomTip, 0.66f);
		_bottomTipRelX = _bottomSaveRelX - 20 - (int)tw;
		_bottomShowTip = _bottomFitsSingleRow && _bottomTipRelX > curX + 24;
		_bottomHeight = (saveRow + 1) * 50 + 8;
	}

	private void Bottom(SpriteBatch b, Rectangle r, Hits hits)
	{
		EnsureBottomLayout(r.Width);
		for (int i = 0; i < _bottomButtons.Count; i++)
		{
			(int actionId, string label, int relX, int relY, int bw) = _bottomButtons[i];
			Rectangle btn = new Rectangle(r.X + relX, r.Y + relY, bw, 44);
			Hearth.PressPlate(b, btn, Hearth.Truncate(label, bw - 16, 0.75f), hover: Hearth.Hover(btn), scale: 0.75f);
			hits.Add(btn, () => InvokeAction(actionId));
		}
		Rectangle save = new Rectangle(r.X + _bottomSaveRelX, r.Y + _bottomSaveRelY, _bottomSaveW, 48);
		Hearth.PressPlate(b, save, Hearth.Truncate(_bottomSaveLabel, _bottomSaveW - 16), primary: true, hover: Hearth.Hover(save), disabled: !_bottomCacheDirty);
		if (_bottomCacheDirty)
		{
			hits.Add(save, Save);
		}
		if (_bottomShowTip)
		{
			Hearth.Ink(b, _bottomTip, new Vector2(r.X + _bottomTipRelX, r.Y + 26 - Hearth.LineHeight(0.66f) / 2), Hearth.QuillPale, 0.66f);
		}
	}

	private void Save()
	{
		CharacterCard card = Draft();
		if (_kidName != null)
		{
			card.SocialTags = "";
			Ctx.KidCards?.Save(_npc, card);
			_saved = Snapshot();
			_previewDirty = true;
			CardsPage.Changed = true;
			_fields.BlurAll();
			Game1.playSound("newRecipe");
			ShowNotice(card.IsEmpty ? Tr.Get("card.resetDone", "{{name}} 用回默认人设了", ("name", ShownName))
				: Tr.Get("card.kidSaved", "{{name}} 的角色卡存好了，只在这个存档里", ("name", ShownName)));
			return;
		}
		if (card.DisplayName.Length > 0 && Ctx.Npcs.Names.TakenByOther(card.DisplayName, _npc))
		{
			ShowNotice(Tr.Get("card.nameTaken", "“{{name}}”已经是别的村民的名字了，换一个吧", ("name", card.DisplayName)));
			_fields.Focus(_slots[0].Area);
			return;
		}
		CharacterCard before = Ctx.Npcs.Cards.Get(_npc) ?? new CharacterCard();
		try
		{
			Ctx.Npcs.Cards.Save(_npc, card);
			Ctx.Npcs.RefreshNames();
		}
		catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
		{
			ShowNotice(Tr.Get("card.saveFailed", "存不了：{{reason}}", ("reason", ex.Message)));
			return;
		}
		_saved = Snapshot();
		_warnedAt = "";
		_previewDirty = true;
		_defaultGrown = _kidName == null ? Ctx.Npcs.Growth?.Invoke(_npc, Ctx.Npcs.Cards.Cached(_npc)) ?? "" : "";
		CardsPage.Changed = true;
		if (Character(before) != Character(card))
		{
			Ctx.Arcs?.OnCardRewritten(_npc);
		}
		_fields.BlurAll();
		Game1.playSound("newRecipe");
		ShowNotice(card.IsEmpty ? Tr.Get("card.resetDone", "{{name}} 用回默认人设了", ("name", Ctx.Display(_npc)))
			: Tr.Get("card.saved", "{{name}} 的角色卡存好了，所有存档通用", ("name", Ctx.Display(_npc))));
	}

	/// <summary>决定这个人是谁的几栏（不算名字和外貌）。</summary>
	private static string Character(CharacterCard c) => string.Join("\u0001", c.Personality.Trim(), c.Lore.Trim(), c.SocialTags.Trim(), c.Speech.Trim());

	private void Reset()
	{
		if (Draft().IsEmpty)
		{
			return;
		}
		Fill(null);
		_fields.BlurAll();
		Game1.playSound("trashcan");
		ShowNotice(Tr.Get("card.resetHint", "清空了；点保存才算数"));
	}

	private void Export()
	{
		if (!DesktopClipboard.SetText(CharacterCard.ToJson(Draft())))
		{
			ShowNotice(Tr.Get("card.exportFailed", "剪贴板用不了，没复制上"));
			return;
		}
		Game1.playSound("coin");
		ShowNotice(Tr.Get("card.exported", "复制好了，可以贴给别人"));
	}

	private void ExportShareCode()
	{
		string code = CharacterCardShare.Encode(Draft());
		if (!DesktopClipboard.SetText(code))
		{
			ShowNotice(Tr.Get("card.exportFailed", "剪贴板用不了，没复制上"));
			return;
		}
		Game1.playSound("coin");
		ShowNotice(Tr.Get("card.shareExported", "分享码复制好了，可以直接贴给别人"));
	}

	private void Import()
	{
		string text = "";
		if (!DesktopClipboard.GetText(ref text) || string.IsNullOrWhiteSpace(text))
		{
			ShowNotice(Tr.Get("card.importFailed", "剪贴板里不是角色卡"));
			return;
		}
		CharacterCard? card;
		if (text.TrimStart().StartsWith(CharacterCardShare.Prefix, StringComparison.Ordinal))
		{
			if (!CharacterCardShare.TryDecode(text, out card, out ShareCodeError error) || card == null)
			{
				string msg = error switch
				{
					ShareCodeError.InvalidChecksum => Tr.Get("card.importBadCrc", "分享码校验未通过，可能复制漏了几个字"),
					ShareCodeError.TooLarge => Tr.Get("card.importTooLarge", "分享码内容太大，无法导入"),
					ShareCodeError.InvalidPrefix => Tr.Get("card.importBadPrefix", "分享码前缀不对，请确认完整复制"),
					_ => Tr.Get("card.importCorrupt", "分享码损坏，无法导入")
				};
				ShowNotice(msg);
				return;
			}
		}
		else
		{
			card = CharacterCard.FromJson(text);
		}
		if (card == null || card.IsEmpty)
		{
			ShowNotice(Tr.Get("card.importFailed", "剪贴板里不是角色卡"));
			return;
		}
		card.DisplayName = card.DisplayName.Replace('\n', ' ').Replace('\r', ' ');
		bool clipped = Fill(card);
		_fields.BlurAll();
		Game1.playSound("coin");
		ShowNotice(clipped ? Tr.Get("card.importedClipped", "导进来了，有几栏太长截掉了一些；点保存才算数") : Tr.Get("card.imported", "导进来了；点保存才算数"));
	}

	private void ExportIdCard()
	{
		if (Ctx.ExportIdCardPng == null)
		{
			ShowNotice(Tr.Get("studio.err.noIdExporter", "当前环境未挂载居民身份证导出器。"));
			return;
		}
		_fields.BlurAll();
		IdCardExportResult res = Ctx.ExportIdCardPng(_npc, null, Draft());
		if (res.Ok)
		{
			_idCardModal = res;
			Game1.playSound("newArtifact");
		}
		else
		{
			Game1.playSound("cancel");
			ShowNotice(Tr.Get("studio.err.idCard", "身份证导出失败：{{err}}", ("err", res.Error)));
		}
	}

	private void CloseIdCardModal()
	{
		if (_idCardModal != null)
		{
			_idCardModal = null;
			Game1.playSound("smallDeSelect");
		}
	}

	internal static void DrawIdCardModal(SpriteBatch b, Rectangle area, IdCardExportResult modal, Hits hits, Action onClose, Action<string> onNotify)
	{
		b.Draw(Game1.fadeToBlackRect, area, Color.Black * 0.55f);
		hits.Add(area, onClose);

		int w = Math.Min(720, Math.Max(300, area.Width - 48));
		int maxImgW = w - 56, maxImgH = Math.Max(80, area.Height - 32 - 36 - 154);
		int imgW = maxImgW, imgH = imgW * VillagerIdCardRenderer.CardHeight / VillagerIdCardRenderer.CardWidth;
		if (imgH > maxImgH)
		{
			imgH = maxImgH;
			imgW = imgH * VillagerIdCardRenderer.CardWidth / VillagerIdCardRenderer.CardHeight;
		}
		int h = Math.Min(area.Height - 32, imgH + 178);
		Rectangle outer = new Rectangle(area.Center.X - w / 2, area.Center.Y - h / 2, w, h);
		hits.Add(outer, () => { });
		Rectangle inner = Hearth.WoodFrame(b, outer);
		Hearth.CardSlip(b, inner);

		int cx = inner.X + 14, cw = inner.Width - 28, cy = inner.Y + 12;
		Hearth.InkBold(b, Hearth.Truncate(Tr.Get("studio.modal.title", "居民身份证预览"), cw, 0.94f), new Vector2(cx, cy), Hearth.Quill, 0.94f);
		cy += Hearth.LineHeight(0.94f) + 8;

		Rectangle imgRect = new Rectangle(inner.Center.X - imgW / 2, cy, imgW, imgH);
		Hearth.Bordered(b, Hearth.Inflate(imgRect, 3), Hearth.Bark, Hearth.Timber, 4, 2);
		if (modal.PreviewTexture != null && !modal.PreviewTexture.IsDisposed)
		{
			b.Draw(modal.PreviewTexture, imgRect, Color.White);
		}

		Hearth.Ink(b, Hearth.Truncate(modal.FilePath, cw, 0.68f), new Vector2(cx, imgRect.Bottom + 10), Hearth.QuillSoft, 0.68f);

		int btnW = Math.Max(110, (cw - 12) / 2), btnY = inner.Bottom - 48;
		Rectangle copyBtn = new Rectangle(cx, btnY, btnW, 38);
		Rectangle closeBtn = new Rectangle(copyBtn.Right + 12, btnY, cw - btnW - 12, 38);
		Hearth.PressPlate(b, copyBtn, Tr.Get("studio.modal.copyCode", "复制分享码"), primary: true, hover: Hearth.Hover(copyBtn), scale: 0.78f);
		hits.Add(copyBtn, () =>
		{
			bool ok = DesktopClipboard.SetText(modal.ShareCode);
			Game1.playSound(ok ? "coin" : "cancel");
			onNotify(ok ? Tr.Get("studio.ok.codeCopied", "已复制 AISV1 分享码到剪贴板。") : Tr.Get("studio.err.clipboard", "剪贴板不可用。"));
		});
		Hearth.PressPlate(b, closeBtn, Tr.Get("studio.modal.close", "关闭"), primary: false, hover: Hearth.Hover(closeBtn), scale: 0.78f);
		hits.Add(closeBtn, onClose);
	}

	private void ShowNotice(string text)
	{
		_notice = ShellText.Clean(text);
		_noticeUntil = Game1.ticks + 240;
	}

	private void DrawLocalNotice(SpriteBatch b, Rectangle area, int bottomBarY, int maxWidth)
	{
		if (_notice.Length == 0 || Game1.ticks >= _noticeUntil)
		{
			return;
		}
		string text = Hearth.Truncate(_notice, Math.Max(160, maxWidth - 44), 0.8f);
		int toastW = (int)Hearth.Width(text, 0.8f) + 40;
		int toastH = Math.Max(42, Hearth.LineHeight(0.8f) + 14);
		Rectangle toast = new Rectangle(area.Center.X - toastW / 2, bottomBarY - toastH - 10, toastW, toastH);
		Hearth.Plate(b, toast, Hearth.AmberPale);
		Hearth.InkMiddle(b, text, toast, Hearth.Quill, 0.8f);
	}
}
