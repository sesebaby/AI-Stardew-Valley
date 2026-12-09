using System;
using System.Collections.Generic;
using System.Text;
using AISV.Core.Looks;
using AISV.Core.Social.Web;
using AISV.Core.Text;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

/// <summary>
/// 「海莉季度摄影展」投票评分与精选浏览弹窗（Warm Hearth 木屋羊皮纸像素视觉体系）。
/// 左侧 54% 展示大幅拍立得实拍图（Math.Min 等比白边居中）、拍摄信息与自适应双按钮（点赞投票 / 收藏到农舍相片墙）；
/// 右侧 46% 展示 2×3 精选缩略图网格与「海莉 × 艾米丽双人点评」暖色信纸框；
/// 适配 1280×800 Steam Deck、12 语长词防爆框、完整手柄焦点链与稳态 draw 零 LINQ 低分配。
/// </summary>
public sealed class HaleyExhibitModal : IClickableMenu
{
	private const int MaxPhotos = 6, GridCols = 3, GridRows = 2;
	private const int IdClose = 100, IdVote = 200, IdPin = 201, IdThumbBase = 300;
	private const int InputCooldownTicks = 6, ReviewTimeoutTicks = 720, VotePendingTimeoutTicks = 600, StatusToastTicks = 240;

	private static readonly string[] SlotIndexTags = { "#1", "#2", "#3", "#4", "#5", "#6" };
	private static readonly Color CorkBase = new(198, 152, 102), CorkDark = new(176, 130, 82), CorkLight = new(214, 170, 118);
	private static readonly Color PhotoMatBg = new(252, 245, 228), PhotoFrameLine = new(196, 168, 124);
	private static readonly Color EmptySlotFill = new(238, 214, 170), EmptySlotBorder = new(186, 144, 96), FocusGlow = new(255, 206, 74);

	private sealed class PhotoSlot
	{
		public TownPhotoEntry Entry = null!;
		public NPC? LeadNpc;
		public Texture2D? Texture;
		public bool TextureTried;
		public string CaptionRaw = "", CaptionShown = "";
		public string MetaLineRaw = "", MetaLineShown = "";
		public string ParticipantsRaw = "", ParticipantsShown = "";
		public string KindTag = "", VotesBadge = "";
		public int CachedVotes = -1;
	}

	private readonly object _asyncLock = new();
	private readonly List<PhotoSlot> _slots = new(MaxPhotos);
	private readonly HashSet<string> _votedIds = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _pinnedIds = new(StringComparer.OrdinalIgnoreCase);
	private readonly Func<string?, Texture2D?>? _loadTexture;
	private readonly Action<string, Action<bool, int, string>>? _onVote;
	private readonly Func<string, (bool Ok, string Message)>? _onPinToFarmhouse;
	private readonly Func<string, string> _displayNpc;
	private readonly string _defaultHaleyReview, _defaultEmilyReview;
	private readonly NPC? _haleyNpc, _emilyNpc;
	private readonly string _haleyName, _emilyName;
	private readonly Rectangle[] _thumbRects = new Rectangle[MaxPhotos];
	private readonly List<string> _haleyLines = new(6), _emilyLines = new(6), _emptyHintLines = new(4);
	private readonly string[] _loadingHaleyFrames = new string[3], _loadingEmilyFrames = new string[3];
	private readonly List<string>[] _loadingHaleyLines = { new(3), new(3), new(3) };
	private readonly List<string>[] _loadingEmilyLines = { new(3), new(3), new(3) };

	private Rectangle _panel, _page, _headerRect, _countPill, _leftCol, _rightCol;
	private Rectangle _photoCard, _photoWell, _voteBtn, _pinBtn;
	private Rectangle _gridCard, _reviewCard, _haleyBox, _emilyBox, _haleyPortrait, _emilyPortrait;

	private int _selectedIndex, _age, _reviewWaitTicks, _votePendingTicks, _statusTicks;
	private bool _compact, _votePending, _reviewLoaded, _statusIsError;
	private string _statusMessage = "", _statusShown = "", _haleyReview = "", _emilyReview = "";

	// 线程安全异步回调暂存区（仅在主线程 update 消费）
	private bool _hasPendingReview, _hasPendingVote, _pendingVoteOk;
	private string _pendingHaleyReview = "", _pendingEmilyReview = "", _pendingVotePhotoId = "", _pendingVoteMessage = "";
	private int _pendingVoteCount;

	// 预缓存显示文案（稳态 draw 零 Tr.Get / 零 WrapLines / 零 LINQ）
	private string _titleRaw = "", _titleShown = "", _countRaw = "", _countShown = "";
	private string _gridTitleShown = "", _switchHintShown = "", _reviewTitleShown = "", _emptyTitleShown = "";
	private string _voteBtnLabel = "", _pinBtnLabel = "", _haleyNameShown = "", _emilyNameShown = "";
	private int _lastMetaWidth, _lastReviewTextWidth, _lastEmptyHintWidth;

	public HaleyExhibitModal(
		IReadOnlyList<TownPhotoEntry>? photos,
		Func<string?, Texture2D?>? loadTexture,
		Action<string, Action<bool, int, string>>? onVote,
		Func<string, (bool Ok, string Message)>? onPinToFarmhouse,
		Action<Action<string, string>>? requestReviews = null,
		Func<string, string>? displayNpc = null,
		string? defaultHaleyReview = null,
		string? defaultEmilyReview = null)
	{
		_loadTexture = loadTexture;
		_onVote = onVote;
		_onPinToFarmhouse = onPinToFarmhouse;
		_displayNpc = displayNpc ?? DefaultDisplayNpc;

		_defaultHaleyReview = !string.IsNullOrWhiteSpace(defaultHaleyReview)
			? ShellText.Clean(defaultHaleyReview)
			: Tr.Get("exhibit.modal.defaultHaleyReview", "光线和构图都抓得挺妙的！挑一张你最喜欢的投票吧，票数最高的风格说不定明天就会火遍全镇。");
		_defaultEmilyReview = !string.IsNullOrWhiteSpace(defaultEmilyReview)
			? ShellText.Clean(defaultEmilyReview)
			: Tr.Get("exhibit.modal.defaultEmilyReview", "每一张照片里都有独一无二的色彩能量，能看到大家在鹈鹕镇里闪闪发光真让人开心！");

		_haleyNpc = ShellText.Npc("Haley");
		_emilyNpc = ShellText.Npc("Emily");
		_haleyName = SafeDisplayNpc("Haley");
		_emilyName = SafeDisplayNpc("Emily");

		InitStaticStrings();
		BuildPhotoSlots(photos);

		if (requestReviews != null && _slots.Count > 0)
		{
			_reviewLoaded = false;
			try { requestReviews(OnReviewArrived); }
			catch (Exception) { ApplyReviews(_defaultHaleyReview, _defaultEmilyReview); }
		}
		else
		{
			ApplyReviews(_defaultHaleyReview, _defaultEmilyReview);
		}

		DrainPendingCallbacks();
		Layout();
		if (Game1.options?.gamepadControls == true && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("bigSelect");
	}

	public int SelectedIndex => _selectedIndex;
	public int PhotoCount => _slots.Count;
	public TownPhotoEntry? SelectedPhoto => _selectedIndex >= 0 && _selectedIndex < _slots.Count ? _slots[_selectedIndex].Entry : null;
	public bool IsReviewLoaded => _reviewLoaded;
	public string CurrentHaleyReview => _haleyReview;
	public string CurrentEmilyReview => _emilyReview;

	/// <summary>切换到指定下标的精选照片。</summary>
	public void SelectPhoto(int index)
	{
		if (_slots.Count == 0) { _selectedIndex = 0; return; }
		int wrapped = ((index % _slots.Count) + _slots.Count) % _slots.Count;
		if (wrapped == _selectedIndex) return;
		_selectedIndex = wrapped;
		EnsureSlotTexture(_slots[_selectedIndex]);
		RefreshActionButtonsLayout();
		Game1.playSound("smallSelect");
	}

	private void InitStaticStrings()
	{
		_titleRaw = Tr.Get("exhibit.modal.title", "海莉季度摄影展");
		string loadHaley = Tr.Get("exhibit.modal.reviewLoadingHaley", "海莉正在调整相框角度，构思摄影评语");
		string loadEmily = Tr.Get("exhibit.modal.reviewLoadingEmily", "艾米丽正端详大家的配色与气场");
		_loadingHaleyFrames[0] = loadHaley + " ·";
		_loadingHaleyFrames[1] = loadHaley + " ··";
		_loadingHaleyFrames[2] = loadHaley + " ···";
		_loadingEmilyFrames[0] = loadEmily + " ·";
		_loadingEmilyFrames[1] = loadEmily + " ··";
		_loadingEmilyFrames[2] = loadEmily + " ···";
	}

	private void BuildPhotoSlots(IReadOnlyList<TownPhotoEntry>? photos)
	{
		_slots.Clear();
		if (photos != null)
		{
			int count = Math.Min(photos.Count, MaxPhotos);
			for (int i = 0; i < count; i++)
			{
				if (photos[i] is not TownPhotoEntry entry) continue;
				PhotoSlot slot = CreatePhotoSlot(entry);
				EnsureSlotTexture(slot);
				_slots.Add(slot);
			}
		}
		_selectedIndex = 0;
		_countRaw = Tr.Get("exhibit.modal.count", "精选 {{n}} / {{max}} 张", ("n", _slots.Count), ("max", MaxPhotos));
	}

	private PhotoSlot CreatePhotoSlot(TownPhotoEntry entry)
	{
		string caption = !string.IsNullOrWhiteSpace(entry.Caption)
			? ShellText.Clean(entry.Caption)
			: Tr.Get("exhibit.modal.untitled", "鹈鹕镇的日光瞬间");
		string place = !string.IsNullOrWhiteSpace(entry.LocationDisplay)
			? ShellText.Clean(entry.LocationDisplay)
			: ResolveLocationDisplay(entry.LocationName);
		string dateText = ShellText.Date(Math.Max(1, entry.Day), entry.Season, Math.Max(1, entry.Year));
		string photographerRaw = !string.IsNullOrWhiteSpace(entry.Photographer) ? SafeDisplayNpc(entry.Photographer) : _haleyName;
		string photographer = Tr.Get("exhibit.modal.photographer", "摄影：{{name}}", ("name", photographerRaw));

		StringBuilder meta = new(64);
		meta.Append(dateText);
		if (place.Length > 0) meta.Append(" · ").Append(place);
		if (photographer.Length > 0) meta.Append(" · ").Append(photographer);

		string leadName = !string.IsNullOrWhiteSpace(entry.LeadNpc)
			? entry.LeadNpc
			: (entry.Participants != null && entry.Participants.Count > 0 ? entry.Participants[0] : "Haley");

		PhotoSlot slot = new()
		{
			Entry = entry,
			LeadNpc = ShellText.Npc(leadName),
			CaptionRaw = caption,
			MetaLineRaw = meta.ToString(),
			ParticipantsRaw = BuildParticipantsLine(entry),
			KindTag = ResolveKindLabel(entry.Kind)
		};
		RefreshSlotVotesBadge(slot);
		return slot;
	}

	private string BuildParticipantsLine(TownPhotoEntry entry)
	{
		StringBuilder sb = new(64);
		List<string> seen = new(6);

		string lead = !string.IsNullOrWhiteSpace(entry.LeadDisplay)
			? ShellText.Clean(entry.LeadDisplay)
			: (!string.IsNullOrWhiteSpace(entry.LeadNpc) ? SafeDisplayNpc(entry.LeadNpc) : "");
		if (lead.Length > 0)
		{
			seen.Add(lead);
			sb.Append(lead);
		}

		if (entry.Participants != null)
		{
			for (int i = 0; i < entry.Participants.Count; i++)
			{
				string disp = SafeDisplayNpc(entry.Participants[i]);
				if (disp.Length == 0 || ContainsIgnoreCase(seen, disp)) continue;
				if (sb.Length > 0) sb.Append("、");
				seen.Add(disp);
				sb.Append(disp);
			}
		}

		return sb.Length == 0 ? "" : Tr.Get("exhibit.modal.participants", "入镜：{{names}}", ("names", sb.ToString()));
	}

	private static bool ContainsIgnoreCase(List<string> list, string value)
	{
		for (int i = 0; i < list.Count; i++)
		{
			if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
		}
		return false;
	}

	private void RefreshSlotVotesBadge(PhotoSlot slot)
	{
		int votes = Math.Max(0, slot.Entry.ExhibitVotes);
		if (slot.CachedVotes == votes && slot.VotesBadge.Length > 0) return;
		slot.CachedVotes = votes;
		slot.VotesBadge = Tr.Get("exhibit.modal.votesBadge", "{{n}}票", ("n", votes));
	}

	private void EnsureSlotTexture(PhotoSlot slot)
	{
		if (slot.Texture != null)
		{
			if (!slot.Texture.IsDisposed) return;
			slot.Texture = null;
			slot.TextureTried = false;
		}
		if (slot.TextureTried || _loadTexture == null) return;
		slot.TextureTried = true;
		Texture2D? tex = null;
		try
		{
			if (!string.IsNullOrWhiteSpace(slot.Entry.FileName))
			{
				tex = _loadTexture(slot.Entry.FileName);
			}
			if ((tex == null || tex.IsDisposed) && !string.IsNullOrWhiteSpace(slot.Entry.PhotoKey)
				&& !string.Equals(slot.Entry.PhotoKey, slot.Entry.FileName, StringComparison.Ordinal))
			{
				tex = _loadTexture(slot.Entry.PhotoKey);
			}
		}
		catch (Exception)
		{
			tex = null;
		}
		slot.Texture = tex != null && !tex.IsDisposed && tex.Width > 0 && tex.Height > 0 ? tex : null;
	}

	private void Layout()
	{
		int vw = Math.Max(640, Game1.uiViewport.Width), vh = Math.Max(480, Game1.uiViewport.Height);
		int w = Math.Min(1080, Math.Max(600, vw - 48)), h = Math.Min(700, Math.Max(440, vh - 40));
		xPositionOnScreen = (vw - w) / 2;
		yPositionOnScreen = (vh - h) / 2;
		width = w;
		height = h;
		_panel = new Rectangle(xPositionOnScreen, yPositionOnScreen, w, h);
		_page = Hearth.Inflate(_panel, -Hearth.WindowBorder);
		_compact = _page.Height < 540 || _page.Width < 860;

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 48, _panel.Y + 12, 36, 36),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 3f) { myID = IdClose };

		_headerRect = new Rectangle(_page.X + 12, _page.Y + 6, _page.Width - 24, _compact ? 42 : 48);
		int headerRight = Math.Min(_headerRect.Right, _panel.Right - 58);
		int countPillW = Math.Clamp((int)Hearth.Width(_countRaw, 0.76f) + 24, 96, Math.Max(120, _headerRect.Width / 3));
		int countPillH = _compact ? 30 : 34;
		_countPill = new Rectangle(headerRight - countPillW, _headerRect.Y + (_headerRect.Height - countPillH) / 2, countPillW, countPillH);
		_countShown = Hearth.Truncate(_countRaw, _countPill.Width - 14, 0.76f);
		_titleShown = Hearth.Truncate(_titleRaw, Math.Max(80, _countPill.X - 16 - (_headerRect.X + 12) - 64), 0.84f);

		int bodyTop = _headerRect.Bottom + 10, bodyH = Math.Max(220, _page.Bottom - 10 - bodyTop);
		int innerW = Math.Max(320, _page.Width - 24), colGap = _compact ? 12 : 16;
		int leftW = (int)MathF.Round((innerW - colGap) * 0.54f), rightW = Math.Max(180, innerW - colGap - leftW);
		_leftCol = new Rectangle(_page.X + 12, bodyTop, leftW, bodyH);
		_rightCol = new Rectangle(_leftCol.Right + colGap, bodyTop, rightW, bodyH);

		// 左侧：拍立得大卡 + 底部两枚自适应按钮
		int btnH = _compact ? 38 : 44, btnGapY = _compact ? 8 : 10;
		_photoCard = new Rectangle(_leftCol.X, _leftCol.Y, _leftCol.Width, Math.Max(160, _leftCol.Height - btnH - btnGapY));
		int lh = Math.Max(22, Hearth.LineHeight(1f)), cardPad = _compact ? 10 : 14;
		int metaBlockH = (_compact ? 2 : 3) * lh + (_compact ? 10 : 14);
		_photoWell = new Rectangle(_photoCard.X + cardPad, _photoCard.Y + cardPad, _photoCard.Width - cardPad * 2, Math.Max(96, _photoCard.Height - cardPad - 10 - metaBlockH));
		RefreshActionButtonsLayout();

		// 右侧：上方 2×3 缩略图切换网格 + 下方海莉×艾米丽双人点评信纸框
		int rightGap = _compact ? 8 : 12;
		_gridCard = new Rectangle(_rightCol.X, _rightCol.Y, _rightCol.Width, Math.Clamp((int)(_rightCol.Height * (_compact ? 0.44f : 0.45f)), 148, 266));
		int gridHeaderH = _compact ? 28 : 34, gridPad = _compact ? 8 : 10, thumbGap = _compact ? 6 : 8;
		int gridAreaX = _gridCard.X + gridPad, gridAreaY = _gridCard.Y + gridHeaderH;
		int gridAreaW = Math.Max(60, _gridCard.Width - gridPad * 2), gridAreaH = Math.Max(60, _gridCard.Bottom - gridPad - gridAreaY);
		int thumbW = Math.Max(32, (gridAreaW - thumbGap * (GridCols - 1)) / GridCols);
		int thumbH = Math.Max(32, (gridAreaH - thumbGap * (GridRows - 1)) / GridRows);
		int startThumbX = gridAreaX + Math.Max(0, (gridAreaW - (thumbW * GridCols + thumbGap * (GridCols - 1))) / 2);
		for (int i = 0; i < MaxPhotos; i++)
		{
			_thumbRects[i] = new Rectangle(startThumbX + (i % GridCols) * (thumbW + thumbGap), gridAreaY + (i / GridCols) * (thumbH + thumbGap), thumbW, thumbH);
		}

		string gridTitleRaw = Tr.Get("exhibit.modal.gridTitle", "本季精选入围");
		string switchHintRaw = Tr.Get("exhibit.modal.switchHint", "方向键 / 滚轮切换");
		int hintNeedW = (int)Hearth.Width(switchHintRaw, 0.7f), gridTitleMaxW = _gridCard.Width - 24;
		if (gridTitleMaxW - hintNeedW - 14 >= 110)
		{
			_switchHintShown = switchHintRaw;
			_gridTitleShown = Hearth.Truncate(gridTitleRaw, gridTitleMaxW - hintNeedW - 14, 0.8f);
		}
		else
		{
			_switchHintShown = "";
			_gridTitleShown = Hearth.Truncate(gridTitleRaw, gridTitleMaxW, 0.8f);
		}

		int reviewTop = _gridCard.Bottom + rightGap;
		_reviewCard = new Rectangle(_rightCol.X, reviewTop, _rightCol.Width, Math.Max(110, _rightCol.Bottom - reviewTop));
		_reviewTitleShown = Hearth.Truncate(Tr.Get("exhibit.modal.reviewTitle", "海莉 × 艾米丽双人点评"), Math.Max(80, _reviewCard.Width - 24), 0.84f);

		int revHeaderH = _compact ? 32 : 38, revPad = _compact ? 8 : 10, splitGap = _compact ? 6 : 8;
		int revInnerTop = _reviewCard.Y + revHeaderH;
		int eachH = Math.Max(28, (Math.Max(64, _reviewCard.Bottom - revPad - revInnerTop) - splitGap) / 2);
		_haleyBox = new Rectangle(_reviewCard.X + revPad, revInnerTop, _reviewCard.Width - revPad * 2, eachH);
		_emilyBox = new Rectangle(_reviewCard.X + revPad, _haleyBox.Bottom + splitGap, _reviewCard.Width - revPad * 2, Math.Max(28, _reviewCard.Bottom - revPad - (_haleyBox.Bottom + splitGap)));

		int portraitSize = _compact ? 36 : 44;
		_haleyPortrait = new Rectangle(_haleyBox.X + 4, _haleyBox.Y + 4, portraitSize, portraitSize);
		_emilyPortrait = new Rectangle(_emilyBox.X + 4, _emilyBox.Y + 4, portraitSize, portraitSize);

		_lastMetaWidth = _lastReviewTextWidth = _lastEmptyHintWidth = 0;
		RefreshCachedTextMetrics();
		RebuildFocusChain();
	}

	private void RefreshActionButtonsLayout()
	{
		int btnH = _compact ? 38 : 44;
		int btnY = _leftCol.Bottom - btnH;
		int btnGap = 10;
		int totalW = Math.Max(120, _leftCol.Width - btnGap);

		PhotoSlot? current = _selectedIndex >= 0 && _selectedIndex < _slots.Count ? _slots[_selectedIndex] : null;
		int votes = current != null ? Math.Max(0, current.Entry.ExhibitVotes) : 0;
		bool alreadyVoted = current != null && _votedIds.Contains(current.Entry.Id);
		bool alreadyPinned = current != null && _pinnedIds.Contains(current.Entry.Id);

		_voteBtnLabel = _votePending
			? Tr.Get("exhibit.modal.voting", "投票中…")
			: alreadyVoted
				? Tr.Get("exhibit.modal.votedBtn", "已投票 ({{n}}票)", ("n", votes))
				: Tr.Get("exhibit.modal.voteBtn", "点赞投票 ({{n}}票)", ("n", votes));
		_pinBtnLabel = alreadyPinned
			? Tr.Get("exhibit.modal.pinnedBtn", "已收藏至相片墙")
			: Tr.Get("exhibit.modal.pinBtn", "收藏到农舍相片墙");

		float needVote = Hearth.Width(_voteBtnLabel, 0.82f) + 28f;
		float needPin = Hearth.Width(_pinBtnLabel, 0.82f) + 28f;
		float ratio = Math.Clamp(needVote / Math.Max(1f, needVote + needPin), 0.36f, 0.64f);
		int voteW = Math.Max(60, (int)MathF.Round(totalW * ratio));
		int pinW = Math.Max(60, totalW - voteW);

		_voteBtn = new Rectangle(_leftCol.X, btnY, voteW, btnH);
		_pinBtn = new Rectangle(_voteBtn.Right + btnGap, btnY, pinW, btnH);

		if (allClickableComponents != null)
		{
			for (int i = 0; i < allClickableComponents.Count; i++)
			{
				ClickableComponent cc = allClickableComponents[i];
				if (cc.myID == IdVote) cc.bounds = _voteBtn;
				else if (cc.myID == IdPin) cc.bounds = _pinBtn;
			}
		}
	}

	private void RefreshCachedTextMetrics()
	{
		int metaW = Math.Max(80, _photoCard.Width - (_compact ? 20 : 28));
		if (_lastMetaWidth != metaW)
		{
			_lastMetaWidth = metaW;
			for (int i = 0; i < _slots.Count; i++)
			{
				PhotoSlot s = _slots[i];
				s.CaptionShown = Hearth.Truncate(s.CaptionRaw, metaW, 0.90f);
				s.MetaLineShown = Hearth.Truncate(s.MetaLineRaw, metaW, 0.74f);
				s.ParticipantsShown = s.ParticipantsRaw.Length > 0 ? Hearth.Truncate(s.ParticipantsRaw, metaW, 0.72f) : "";
			}
			RefreshStatusShown();
		}

		int reviewTextW = Math.Max(80, _haleyBox.Width - (_haleyPortrait.Width + 18));
		if (_lastReviewTextWidth != reviewTextW)
		{
			_lastReviewTextWidth = reviewTextW;
			_haleyNameShown = Hearth.Truncate(_haleyName, reviewTextW, 0.78f);
			_emilyNameShown = Hearth.Truncate(_emilyName, reviewTextW, 0.78f);
			RebuildReviewWrapLines(reviewTextW);
			for (int f = 0; f < 3; f++)
			{
				_loadingHaleyLines[f].Clear();
				_loadingHaleyLines[f].AddRange(Hearth.WrapLines(_loadingHaleyFrames[f], reviewTextW, 0.76f));
				_loadingEmilyLines[f].Clear();
				_loadingEmilyLines[f].AddRange(Hearth.WrapLines(_loadingEmilyFrames[f], reviewTextW, 0.76f));
			}
		}

		int emptyW = Math.Max(100, _photoWell.Width - 36);
		if (_lastEmptyHintWidth != emptyW)
		{
			_lastEmptyHintWidth = emptyW;
			_emptyTitleShown = Hearth.Truncate(Tr.Get("exhibit.modal.emptyTitle", "展板上还没有精选照片"), emptyW, 0.96f);
			_emptyHintLines.Clear();
			_emptyHintLines.AddRange(Hearth.WrapLines(Tr.Get("exhibit.modal.emptyHint", "去镇上和大家合影、约会，或偶遇海莉街拍，精彩照片就会登上海莉的摄影展板。"), emptyW, 0.78f));
		}
	}

	private void RebuildReviewWrapLines(int widthPx)
	{
		int w = Math.Max(80, widthPx);
		_haleyLines.Clear();
		_haleyLines.AddRange(Hearth.WrapLines(_haleyReview, w, 0.76f));
		_emilyLines.Clear();
		_emilyLines.AddRange(Hearth.WrapLines(_emilyReview, w, 0.76f));
	}

	private void RefreshStatusShown()
	{
		_statusShown = _statusMessage.Length == 0
			? ""
			: Hearth.Truncate(_statusMessage, Math.Max(80, _photoWell.Width - 28), 0.74f);
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		allClickableComponents ??= new List<ClickableComponent>(10);
		allClickableComponents.Clear();

		int count = _slots.Count;
		if (upperRightCloseButton != null)
		{
			upperRightCloseButton.upNeighborID = -1;
			upperRightCloseButton.rightNeighborID = -1;
			upperRightCloseButton.leftNeighborID = count > 0 ? IdThumbBase : -1;
			upperRightCloseButton.downNeighborID = count > 0 ? IdThumbBase + Math.Min(GridCols - 1, count - 1) : -1;
			allClickableComponents.Add(upperRightCloseButton);
		}

		if (count > 0)
		{
			allClickableComponents.Add(new ClickableComponent(_voteBtn, "exhibit_vote")
			{
				myID = IdVote, leftNeighborID = -1, rightNeighborID = IdPin, upNeighborID = IdThumbBase, downNeighborID = -1
			});
			allClickableComponents.Add(new ClickableComponent(_pinBtn, "exhibit_pin")
			{
				myID = IdPin, leftNeighborID = IdVote, rightNeighborID = IdThumbBase, upNeighborID = count > GridCols ? IdThumbBase + GridCols : IdThumbBase, downNeighborID = -1
			});

			for (int i = 0; i < count; i++)
			{
				int row = i / GridCols;
				int col = i % GridCols;
				allClickableComponents.Add(new ClickableComponent(_thumbRects[i], "exhibit_thumb_" + i)
				{
					myID = IdThumbBase + i,
					upNeighborID = row > 0 ? IdThumbBase + i - GridCols : IdClose,
					downNeighborID = i + GridCols < count ? IdThumbBase + i + GridCols : IdPin,
					leftNeighborID = col > 0 ? IdThumbBase + i - 1 : IdPin,
					rightNeighborID = (col < GridCols - 1 && i + 1 < count) ? IdThumbBase + i + 1 : -1
				});
			}
		}

		if (prevId >= 0) currentlySnappedComponent = getComponentWithID(prevId);
		if (currentlySnappedComponent == null && Game1.options?.gamepadControls == true)
		{
			snapToDefaultClickableComponent();
		}
	}

	public override void populateClickableComponentList() => RebuildFocusChain();

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0) populateClickableComponentList();
		if (allClickableComponents == null || allClickableComponents.Count == 0) return;
		int defaultId = _slots.Count > 0 ? IdVote : IdClose;
		currentlySnappedComponent = getComponentWithID(defaultId) ?? allClickableComponents[0];
		if (Game1.options?.gamepadControls == true && !Game1.lastCursorMotionWasMouse)
		{
			snapCursorToCurrentSnappedComponent();
		}
	}

	public override bool overrideSnappyMenuCursorMovementBan() => true;

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void update(GameTime time)
	{
		base.update(time);
		_age++;
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());
		DrainPendingCallbacks();

		if (!_reviewLoaded && ++_reviewWaitTicks >= ReviewTimeoutTicks)
		{
			ApplyReviews(_defaultHaleyReview, _defaultEmilyReview);
		}
		if (_votePending && ++_votePendingTicks >= VotePendingTimeoutTicks)
		{
			_votePending = false;
			_votePendingTicks = 0;
			RefreshActionButtonsLayout();
		}
		if (_statusTicks > 0 && --_statusTicks == 0)
		{
			_statusMessage = "";
			_statusShown = "";
		}
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (_age < InputCooldownTicks) return;
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y))
		{
			CloseMenu();
			return;
		}
		if (_slots.Count == 0) return;
		if (_voteBtn.Contains(x, y)) { TriggerVote(); return; }
		if (_pinBtn.Contains(x, y)) { TriggerPinToFarmhouse(); return; }
		for (int i = 0; i < _slots.Count; i++)
		{
			if (_thumbRects[i].Contains(x, y)) { SelectPhoto(i); return; }
		}
	}

	public override void receiveRightClick(int x, int y, bool playSound = true)
	{
		if (_age >= InputCooldownTicks) CloseMenu();
	}

	public override void receiveScrollWheelAction(int direction)
	{
		if (_slots.Count > 1 && direction != 0)
		{
			SelectPhoto(_selectedIndex + (direction < 0 ? 1 : -1));
		}
	}

	public override void receiveKeyPress(Keys key)
	{
		if (_age < InputCooldownTicks) return;
		if (key == Keys.Escape || Game1.options.doesInputListContain(Game1.options.menuButton, key))
		{
			CloseMenu();
			return;
		}
		if (_slots.Count > 1)
		{
			if (key == Keys.Left || key == Keys.Up) { SelectPhoto(_selectedIndex - 1); return; }
			if (key == Keys.Right || key == Keys.Down) { SelectPhoto(_selectedIndex + 1); return; }
		}
		if (key == Keys.Enter && currentlySnappedComponent != null)
		{
			ActivateSnappedComponent(currentlySnappedComponent.myID);
		}
	}

	public override void receiveGamePadButton(Buttons b)
	{
		if (_age < InputCooldownTicks) return;
		if (b == Buttons.B) { CloseMenu(); return; }
		if (b == Buttons.LeftShoulder && _slots.Count > 1) { SelectPhoto(_selectedIndex - 1); return; }
		if (b == Buttons.RightShoulder && _slots.Count > 1) { SelectPhoto(_selectedIndex + 1); return; }
		if (b is Buttons.DPadUp or Buttons.DPadDown or Buttons.DPadLeft or Buttons.DPadRight)
		{
			if (!Game1.options.SnappyMenus)
			{
				int dir = b switch { Buttons.DPadUp => 0, Buttons.DPadRight => 1, Buttons.DPadDown => 2, _ => 3 };
				applyMovementKey(dir);
				snapCursorToCurrentSnappedComponent();
			}
			return;
		}
		if (b == Buttons.A)
		{
			int snapped = currentlySnappedComponent?.myID ?? -1;
			if (snapped < 0)
			{
				snapToDefaultClickableComponent();
				snapped = currentlySnappedComponent?.myID ?? IdClose;
			}
			ActivateSnappedComponent(snapped);
		}
	}

	private void ActivateSnappedComponent(int snappedId)
	{
		if (snappedId == IdClose) CloseMenu();
		else if (snappedId == IdVote) TriggerVote();
		else if (snappedId == IdPin) TriggerPinToFarmhouse();
		else if (snappedId >= IdThumbBase && snappedId < IdThumbBase + _slots.Count) SelectPhoto(snappedId - IdThumbBase);
	}

	private static string VoteFailFallback() => Tr.Get("exhibit.modal.voteFailFallback", "这张照片本季已经投过票了。");
	private static string PinFailFallback() => Tr.Get("exhibit.modal.pinFailFallback", "暂时无法收藏这张照片。");

	private void TriggerVote()
	{
		if (_votePending || _slots.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _slots.Count) return;
		PhotoSlot slot = _slots[_selectedIndex];
		if (_onVote == null)
		{
			ShowStatus(VoteFailFallback(), isError: true);
			Game1.playSound("cancel");
			return;
		}

		_votePending = true;
		_votePendingTicks = 0;
		RefreshActionButtonsLayout();

		string photoId = slot.Entry.Id;
		try
		{
			_onVote(photoId, (ok, newVotes, message) => OnVoteResultArrived(photoId, ok, newVotes, message));
		}
		catch (Exception)
		{
			_votePending = false;
			_votePendingTicks = 0;
			RefreshActionButtonsLayout();
			ShowStatus(VoteFailFallback(), isError: true);
			Game1.playSound("cancel");
			return;
		}
		DrainPendingCallbacks();
	}

	private void TriggerPinToFarmhouse()
	{
		if (_slots.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _slots.Count) return;
		PhotoSlot slot = _slots[_selectedIndex];
		if (_onPinToFarmhouse == null)
		{
			ShowStatus(PinFailFallback(), isError: true);
			Game1.playSound("cancel");
			return;
		}

		try
		{
			(bool ok, string message) = _onPinToFarmhouse(slot.Entry.Id);
			if (ok)
			{
				_pinnedIds.Add(slot.Entry.Id);
				RefreshActionButtonsLayout();
				string text = !string.IsNullOrWhiteSpace(message)
					? ShellText.Clean(message)
					: Tr.Get("exhibit.modal.pinOkFallback", "已收藏到农舍拍立得回忆墙。");
				ShowStatus(text, isError: false);
				Game1.playSound("coin");
			}
			else
			{
				ShowStatus(!string.IsNullOrWhiteSpace(message) ? ShellText.Clean(message) : PinFailFallback(), isError: true);
				Game1.playSound("cancel");
			}
		}
		catch (Exception)
		{
			ShowStatus(PinFailFallback(), isError: true);
			Game1.playSound("cancel");
		}
	}

	private void OnReviewArrived(string haleyLine, string emilyLine)
	{
		lock (_asyncLock)
		{
			_pendingHaleyReview = haleyLine ?? "";
			_pendingEmilyReview = emilyLine ?? "";
			_hasPendingReview = true;
		}
	}

	private void OnVoteResultArrived(string photoId, bool ok, int newVotes, string message)
	{
		lock (_asyncLock)
		{
			_pendingVotePhotoId = photoId ?? "";
			_pendingVoteOk = ok;
			_pendingVoteCount = newVotes;
			_pendingVoteMessage = message ?? "";
			_hasPendingVote = true;
		}
	}

	private void DrainPendingCallbacks()
	{
		bool applyReview = false, applyVote = false, voteOk = false;
		string haley = "", emily = "", voteId = "", voteMsg = "";
		int voteCount = 0;
		lock (_asyncLock)
		{
			if (_hasPendingReview) { applyReview = true; haley = _pendingHaleyReview; emily = _pendingEmilyReview; _hasPendingReview = false; }
			if (_hasPendingVote) { applyVote = true; voteId = _pendingVotePhotoId; voteOk = _pendingVoteOk; voteCount = _pendingVoteCount; voteMsg = _pendingVoteMessage; _hasPendingVote = false; }
		}
		if (applyReview)
		{
			ApplyReviews(
				!string.IsNullOrWhiteSpace(haley) ? ShellText.Clean(haley) : _defaultHaleyReview,
				!string.IsNullOrWhiteSpace(emily) ? ShellText.Clean(emily) : _defaultEmilyReview);
		}
		if (!applyVote) return;

		_votePending = false;
		_votePendingTicks = 0;
		for (int i = 0; i < _slots.Count; i++)
		{
			PhotoSlot s = _slots[i];
			if (!string.Equals(s.Entry.Id, voteId, StringComparison.OrdinalIgnoreCase)) continue;
			if (voteCount >= 0 && (voteOk || voteCount > s.Entry.ExhibitVotes))
			{
				s.Entry.ExhibitVotes = voteCount;
				RefreshSlotVotesBadge(s);
			}
			break;
		}
		if (voteOk)
		{
			_votedIds.Add(voteId);
			ShowStatus(!string.IsNullOrWhiteSpace(voteMsg) ? ShellText.Clean(voteMsg) : Tr.Get("exhibit.modal.voteOkFallback", "已为这张照片投出一票！"), isError: false);
			Game1.playSound("reward");
		}
		else
		{
			ShowStatus(!string.IsNullOrWhiteSpace(voteMsg) ? ShellText.Clean(voteMsg) : VoteFailFallback(), isError: true);
			Game1.playSound("cancel");
		}
		RefreshActionButtonsLayout();
	}

	private void ApplyReviews(string haleyLine, string emilyLine)
	{
		_haleyReview = !string.IsNullOrWhiteSpace(haleyLine) ? haleyLine : _defaultHaleyReview;
		_emilyReview = !string.IsNullOrWhiteSpace(emilyLine) ? emilyLine : _defaultEmilyReview;
		_reviewLoaded = true;
		if (_lastReviewTextWidth > 0) RebuildReviewWrapLines(_lastReviewTextWidth);
	}

	private void ShowStatus(string message, bool isError)
	{
		_statusMessage = message ?? "";
		_statusIsError = isError;
		_statusTicks = _statusMessage.Length > 0 ? StatusToastTicks : 0;
		RefreshStatusShown();
	}

	public override void draw(SpriteBatch b)
	{
		b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, Math.Max(1, Game1.uiViewport.Width), Math.Max(1, Game1.uiViewport.Height)), Color.Black * 0.56f);

		Hearth.WoodFrame(b, _panel);
		FrameDecor.DrawSmall(b, _panel);

		DrawHeader(b);
		DrawLeftShowcase(b);
		DrawRightColumn(b);

		if (upperRightCloseButton != null)
		{
			bool closeFocus = Hearth.Hover(upperRightCloseButton.bounds) || currentlySnappedComponent?.myID == IdClose;
			if (currentlySnappedComponent?.myID == IdClose)
			{
				DrawFocusOutline(b, Hearth.Inflate(upperRightCloseButton.bounds, 3), FocusGlow, 2);
			}
			Hearth.CrossPlate(b, upperRightCloseButton.bounds, closeFocus);
		}
		drawMouse(b);
	}

	private void DrawHeader(SpriteBatch b)
	{
		Hearth.Ribbon(b, _titleShown, _headerRect.X + 12, _headerRect.Y + (_compact ? 2 : 4), 0.84f);
		Hearth.Bordered(b, _countPill, Hearth.Honey, Hearth.SlipEdge, 8, 2);
		Hearth.InkMiddle(b, _countShown, _countPill, Hearth.Quill, 0.76f);
		Hearth.Dotted(b, _headerRect.X + 4, _headerRect.Bottom + 3, _headerRect.Width - 8, leaf: true);
	}

	private void DrawLeftShowcase(SpriteBatch b)
	{
		Hearth.CardSlip(b, _photoCard, fill: Hearth.Slip);
		Hearth.Fill(b, new Rectangle(_photoCard.Center.X - 7, _photoCard.Y - 3, 14, 10), Hearth.SlipEdge);
		Hearth.Fill(b, new Rectangle(_photoCard.Center.X - 5, _photoCard.Y - 1, 10, 6), Hearth.Honey);

		if (_slots.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _slots.Count)
		{
			DrawEmptyShowcase(b);
			return;
		}

		PhotoSlot slot = _slots[_selectedIndex];
		EnsureSlotTexture(slot);
		DrawPolaroidPhotoFrame(b, _photoWell, slot, large: true);

		int votesW = 0;
		if (slot.VotesBadge.Length > 0)
		{
			votesW = Math.Min(Math.Max(64, _photoWell.Width / 2 - 12), Hearth.TagWidth(slot.VotesBadge, 0.72f) + 18);
			Rectangle badgeRect = new(_photoWell.Right - votesW - 8, _photoWell.Y + 8, votesW, Hearth.LineHeight(0.72f) + 8);
			Hearth.Bordered(b, badgeRect, Hearth.Honey, Hearth.Amber, 8, 2);
			Hearth.Heart(b, new Rectangle(badgeRect.X + 7, badgeRect.Center.Y - 6, 14, 12));
			string shownVotes = Hearth.Truncate(slot.VotesBadge, Math.Max(24, badgeRect.Width - 24), 0.72f);
			Hearth.InkMiddle(b, shownVotes, new Rectangle(badgeRect.X + 20, badgeRect.Y, badgeRect.Width - 22, badgeRect.Height), Hearth.Quill, 0.72f);
		}
		if (slot.KindTag.Length > 0)
		{
			int maxKindW = _photoWell.Width - votesW - 36;
			if (maxKindW >= 54)
			{
				string shownKind = Hearth.Width(slot.KindTag, 0.70f) + 18 <= maxKindW
					? slot.KindTag
					: Hearth.Truncate(slot.KindTag, maxKindW - 18, 0.70f);
				Hearth.Tag(b, new Vector2(_photoWell.X + 8, _photoWell.Y + 8), shownKind, Hearth.Slip * 0.94f, Hearth.Quill, 0.70f);
			}
		}

		if (_statusShown.Length > 0)
		{
			int barH = Math.Max(26, Hearth.LineHeight(0.74f) + 6);
			Rectangle bar = new(_photoWell.X + 8, _photoWell.Bottom - barH - 6, _photoWell.Width - 16, barH);
			Hearth.Bordered(b, bar, _statusIsError ? Hearth.RosePale * 0.96f : Hearth.LeafPale * 0.96f, _statusIsError ? Hearth.Berry : Hearth.Leaf, 6, 2);
			Hearth.InkMiddle(b, _statusShown, bar, _statusIsError ? Hearth.Berry : Hearth.LeafDeep, 0.74f);
		}

		int textX = _photoCard.X + (_compact ? 10 : 14);
		int lh = Math.Max(22, Hearth.LineHeight(1f));
		int textY = _photoWell.Bottom + (_compact ? 6 : 10);

		Hearth.InkBold(b, slot.CaptionShown, new Vector2(textX, textY), Hearth.Quill, 0.90f);
		textY += lh;
		if (textY + lh <= _photoCard.Bottom - 4)
		{
			Hearth.Ink(b, slot.MetaLineShown, new Vector2(textX, textY), Hearth.QuillSoft, 0.74f);
			textY += lh;
		}
		if (!_compact && slot.ParticipantsShown.Length > 0 && textY + lh <= _photoCard.Bottom - 4)
		{
			Hearth.Ink(b, slot.ParticipantsShown, new Vector2(textX, textY), Hearth.QuillPale, 0.72f);
		}

		bool alreadyVoted = _votedIds.Contains(slot.Entry.Id);
		bool voteFocus = Hearth.Hover(_voteBtn) || currentlySnappedComponent?.myID == IdVote;
		bool pinFocus = Hearth.Hover(_pinBtn) || currentlySnappedComponent?.myID == IdPin;

		if (currentlySnappedComponent?.myID == IdVote) DrawFocusOutline(b, Hearth.Inflate(_voteBtn, 3), FocusGlow, 3);
		Hearth.PressPlate(b, _voteBtn, _voteBtnLabel, primary: !alreadyVoted && !_votePending, hover: voteFocus, disabled: _votePending, scale: 0.82f);

		if (currentlySnappedComponent?.myID == IdPin) DrawFocusOutline(b, Hearth.Inflate(_pinBtn, 3), FocusGlow, 3);
		Hearth.PressPlate(b, _pinBtn, _pinBtnLabel, primary: false, hover: pinFocus, disabled: false, scale: 0.82f);
	}

	private void DrawEmptyShowcase(SpriteBatch b)
	{
		DrawWarmPostcardBackdrop(b, _photoWell, TownPhotoKind.HaleyStreetShot, _haleyNpc, large: true);
		int lh = Math.Max(22, Hearth.LineHeight(1f));
		int y = _photoWell.Bottom + 10;
		Hearth.InkMiddle(b, _emptyTitleShown, new Rectangle(_photoCard.X + 12, y, _photoCard.Width - 24, lh), Hearth.Quill, 0.94f);
		y += lh + 4;
		for (int i = 0; i < _emptyHintLines.Count && y + lh <= _photoCard.Bottom - 8; i++)
		{
			Hearth.InkMiddle(b, _emptyHintLines[i], new Rectangle(_photoCard.X + 14, y, _photoCard.Width - 28, lh), Hearth.QuillSoft, 0.76f);
			y += lh;
		}
	}

	private void DrawRightColumn(SpriteBatch b)
	{
		Hearth.Bordered(b, _gridCard, CorkBase, Hearth.SlipEdge, 10, 3);
		Rectangle innerCork = Hearth.Inflate(_gridCard, -5);
		Hearth.Bordered(b, innerCork, CorkBase, CorkDark, 6, 2);

		const int speckleStep = 16;
		for (int sy = innerCork.Y + 4; sy + 4 < innerCork.Bottom; sy += speckleStep)
		{
			for (int sx = innerCork.X + 4; sx + 4 < innerCork.Right; sx += speckleStep)
			{
				int h = Hearth.Speckle(sx / speckleStep, sy / speckleStep);
				if ((h & 7) == 0)
				{
					Hearth.Fill(b, new Rectangle(sx, sy, 4, 4), (h & 16) == 0 ? CorkDark * 0.45f : CorkLight * 0.55f);
				}
			}
		}

		Rectangle headerStrip = new(_gridCard.X + 8, _gridCard.Y + 4, _gridCard.Width - 16, _compact ? 22 : 26);
		Hearth.FillRounded(b, headerStrip, Hearth.Slip * 0.90f, 6);
		Hearth.InkBold(b, _gridTitleShown, new Vector2(headerStrip.X + 8, headerStrip.Y + 1), Hearth.Quill, 0.78f);
		if (_switchHintShown.Length > 0)
		{
			float hw = Hearth.Width(_switchHintShown, 0.70f);
			Hearth.Ink(b, _switchHintShown, new Vector2(headerStrip.Right - hw - 8, headerStrip.Y + 2), Hearth.QuillPale, 0.70f);
		}

		int snappedId = currentlySnappedComponent?.myID ?? -1;
		for (int i = 0; i < MaxPhotos; i++)
		{
			Rectangle cell = _thumbRects[i];
			if (i < _slots.Count)
			{
				PhotoSlot slot = _slots[i];
				bool selected = i == _selectedIndex;
				bool focused = snappedId == IdThumbBase + i;
				bool hover = Hearth.Hover(cell);

				Hearth.Fill(b, new Rectangle(cell.X + 2, cell.Y + 3, cell.Width, cell.Height), Color.Black * 0.22f);
				Color border = focused ? FocusGlow : selected ? Hearth.Amber : hover ? Hearth.Rust : Hearth.SlipEdge;
				Hearth.Bordered(b, cell, selected ? Hearth.Honey : Hearth.Slip, border, 6, selected || focused ? 3 : 2);
				DrawPolaroidPhotoFrame(b, Hearth.Inflate(cell, -5), slot, large: false);

				Rectangle idxBox = new(cell.X + 4, cell.Y + 4, 28, 22);
				Hearth.FillRounded(b, idxBox, (selected ? Hearth.Amber : Hearth.Bark) * 0.86f, 4);
				Hearth.InkMiddle(b, SlotIndexTags[i], idxBox, Hearth.Slip, 0.66f);

				if (slot.Entry.ExhibitVotes > 0)
				{
					string badge = Hearth.Truncate(slot.VotesBadge, Math.Max(20, cell.Width - 20), 0.64f);
					int vw = Math.Min(cell.Width - 8, (int)MathF.Ceiling(Hearth.Width(badge, 0.64f)) + 12);
					Rectangle vBox = new(cell.Right - vw - 4, cell.Bottom - 25, vw, 22);
					Hearth.FillRounded(b, vBox, Hearth.Honey * 0.94f, 4);
					Hearth.InkMiddle(b, badge, vBox, Hearth.Quill, 0.64f);
				}
			}
			else
			{
				Hearth.Bordered(b, cell, EmptySlotFill * 0.75f, EmptySlotBorder * 0.85f, 6, 2);
				Hearth.Fill(b, new Rectangle(cell.Center.X - 8, cell.Center.Y - 1, 16, 2), EmptySlotBorder * 0.6f);
				Hearth.Fill(b, new Rectangle(cell.Center.X - 1, cell.Center.Y - 8, 2, 16), EmptySlotBorder * 0.6f);
			}
		}

		DrawReviewLetterBox(b);
	}

	private void DrawReviewLetterBox(SpriteBatch b)
	{
		Hearth.CardSlip(b, _reviewCard, fill: Hearth.Slip);
		Hearth.InkBold(b, _reviewTitleShown, new Vector2(_reviewCard.X + 12, _reviewCard.Y + (_compact ? 5 : 8)), Hearth.Quill, 0.84f);
		Hearth.Dotted(b, _reviewCard.X + 10, _haleyBox.Y - 4, _reviewCard.Width - 20, leaf: false);

		int loadingFrame = (_age / 20) % 3;
		List<string> haleyDrawLines = _reviewLoaded ? _haleyLines : _loadingHaleyLines[loadingFrame];
		List<string> emilyDrawLines = _reviewLoaded ? _emilyLines : _loadingEmilyLines[loadingFrame];

		DrawReviewerRow(b, _haleyBox, _haleyPortrait, _haleyNpc, _haleyNameShown, Hearth.Amber, haleyDrawLines, !_reviewLoaded);
		Hearth.Dotted(b, _reviewCard.X + 16, _haleyBox.Bottom + (_compact ? 2 : 3), _reviewCard.Width - 32, leaf: false);
		DrawReviewerRow(b, _emilyBox, _emilyPortrait, _emilyNpc, _emilyNameShown, Hearth.Leaf, emilyDrawLines, !_reviewLoaded);
	}

	private static void DrawReviewerRow(
		SpriteBatch b,
		Rectangle box,
		Rectangle portrait,
		NPC? npc,
		string displayNameShown,
		Color nameAccent,
		List<string> lines,
		bool isLoading)
	{
		string fallbackGlyph = displayNameShown.Length > 0 ? displayNameShown.Substring(0, 1) : "?";
		Hearth.Cameo(b, portrait, npc, fallbackGlyph);

		int textX = portrait.Right + 10;
		int textW = Math.Max(60, box.Right - 4 - textX);
		int lh = Math.Max(20, Hearth.LineHeight(1f));
		int stepY = Math.Max(18, lh - 2);
		int y = box.Y + 1;

		Hearth.InkBold(b, displayNameShown, new Vector2(textX, y), nameAccent, 0.78f);
		y += stepY;

		int maxLines = Math.Max(1, Math.Max(0, box.Bottom - y) / stepY);
		int drawCount = Math.Min(maxLines, lines.Count);
		Color ink = isLoading ? Hearth.QuillPale : Hearth.Quill;

		for (int i = 0; i < drawCount && y + stepY - 4 <= box.Bottom; i++)
		{
			string line = (i == drawCount - 1 && lines.Count > drawCount)
				? Hearth.Truncate(lines[i] + "…", textW, 0.76f)
				: lines[i];
			Hearth.Ink(b, line, new Vector2(textX, y), ink, 0.76f);
			y += stepY;
		}
	}

	private static void DrawFocusOutline(SpriteBatch b, Rectangle r, Color color, int thickness)
	{
		if (r.Width <= 0 || r.Height <= 0) return;
		Hearth.Fill(b, new Rectangle(r.X, r.Y, r.Width, thickness), color);
		Hearth.Fill(b, new Rectangle(r.X, r.Bottom - thickness, r.Width, thickness), color);
		Hearth.Fill(b, new Rectangle(r.X, r.Y, thickness, r.Height), color);
		Hearth.Fill(b, new Rectangle(r.Right - thickness, r.Y, thickness, r.Height), color);
	}

	private static void DrawPolaroidPhotoFrame(SpriteBatch b, Rectangle well, PhotoSlot slot, bool large)
	{
		Hearth.Fill(b, Hearth.Inflate(well, 1), PhotoFrameLine);
		Hearth.Fill(b, well, PhotoMatBg);

		Rectangle inner = Hearth.Inflate(well, large ? -6 : -2);
		if (inner.Width <= 4 || inner.Height <= 4) inner = well;

		Texture2D? tex = slot.Texture;
		if (tex != null && !tex.IsDisposed && tex.Width > 0 && tex.Height > 0)
		{
			// 严格采用 Math.Min 等比白边居中，绝不裁切或拉伸原图
			float scale = Math.Min((float)inner.Width / tex.Width, (float)inner.Height / tex.Height);
			int dw = Math.Max(1, (int)MathF.Round(tex.Width * scale));
			int dh = Math.Max(1, (int)MathF.Round(tex.Height * scale));
			Rectangle dest = new(inner.Center.X - dw / 2, inner.Center.Y - dh / 2, dw, dh);
			if (large) Hearth.Fill(b, Hearth.Inflate(dest, 1), Hearth.Seam * 0.8f);
			b.Draw(tex, dest, Color.White);
			return;
		}
		DrawWarmPostcardBackdrop(b, inner, slot.Entry.Kind, slot.LeadNpc, large);
	}

	private static void DrawWarmPostcardBackdrop(SpriteBatch b, Rectangle area, TownPhotoKind kind, NPC? npc, bool large)
	{
		(Color skyTop, Color skyBot, Color ground, Color accent) = KindBackdropColors(kind);
		int skyH = Math.Max(1, (int)(area.Height * 0.58f));
		Hearth.Fill(b, new Rectangle(area.X, area.Y, area.Width, skyH), skyTop);
		Hearth.Fill(b, new Rectangle(area.X, area.Y + skyH / 2, area.Width, Math.Max(1, skyH - skyH / 2)), skyBot);
		Hearth.Fill(b, new Rectangle(area.X, area.Y + skyH, area.Width, Math.Max(1, area.Height - skyH)), ground);
		Hearth.Fill(b, new Rectangle(area.X + 4, area.Y + skyH - 2, Math.Max(4, area.Width - 8), large ? 4 : 2), accent * 0.72f);

		int sunSize = large ? 22 : 8;
		Hearth.FillRounded(b, new Rectangle(area.Right - sunSize - (large ? 22 : 6), area.Y + (large ? 16 : 5), sunSize, sunSize), accent * 0.85f, sunSize / 2);

		int cameoSize = large
			? Math.Clamp(Math.Min(area.Width, area.Height) - 56, 48, 120)
			: Math.Clamp(Math.Min(area.Width, area.Height) - 10, 24, 48);
		Rectangle cameoRect = new(area.Center.X - cameoSize / 2, area.Center.Y - cameoSize / 2 + (large ? 6 : 2), cameoSize, cameoSize);
		string glyph = !string.IsNullOrWhiteSpace(npc?.displayName) ? npc.displayName.Substring(0, 1) : "H";
		Hearth.Cameo(b, cameoRect, npc, glyph);
	}

	private static (Color SkyTop, Color SkyBot, Color Ground, Color Accent) KindBackdropColors(TownPhotoKind kind) => kind switch
	{
		TownPhotoKind.FormalDate => (new Color(132, 82, 138), new Color(244, 152, 108), new Color(64, 118, 166), new Color(255, 224, 146)),
		TownPhotoKind.HaleyStreetShot => (new Color(108, 186, 232), new Color(246, 214, 154), new Color(118, 168, 86), new Color(255, 236, 158)),
		TownPhotoKind.GroupPhoto => (new Color(116, 182, 220), new Color(238, 206, 148), new Color(96, 152, 78), new Color(255, 220, 132)),
		TownPhotoKind.MasqueradeBall => (new Color(52, 46, 98), new Color(138, 82, 142), new Color(86, 52, 44), new Color(252, 216, 124)),
		TownPhotoKind.DesertMakeover => (new Color(196, 112, 68), new Color(248, 182, 112), new Color(224, 178, 104), new Color(255, 240, 176)),
		TownPhotoKind.SpouseOutfit => (new Color(188, 112, 132), new Color(248, 198, 164), new Color(104, 156, 86), new Color(255, 232, 164)),
		_ => (new Color(112, 184, 226), new Color(242, 216, 166), new Color(102, 158, 84), new Color(255, 234, 156))
	};

	private static string ResolveKindLabel(TownPhotoKind kind) => kind switch
	{
		TownPhotoKind.FormalDate => Tr.Get("exhibit.modal.kind.formalDate", "正式约会"),
		TownPhotoKind.HaleyStreetShot => Tr.Get("exhibit.modal.kind.haleyStreetShot", "海莉街拍"),
		TownPhotoKind.GroupPhoto => Tr.Get("exhibit.modal.kind.groupPhoto", "镇民合影"),
		TownPhotoKind.MasqueradeBall => Tr.Get("exhibit.modal.kind.masqueradeBall", "化装舞会"),
		TownPhotoKind.DesertMakeover => Tr.Get("exhibit.modal.kind.desertMakeover", "沙漠换装"),
		TownPhotoKind.SpouseOutfit => Tr.Get("exhibit.modal.kind.spouseOutfit", "伴侣穿搭"),
		_ => Tr.Get("exhibit.modal.kind.townSelfie", "小镇留影")
	};

	private static string ResolveLocationDisplay(string? locationName)
	{
		if (string.IsNullOrWhiteSpace(locationName)) return Tr.Get("exhibit.modal.unknownPlace", "鹈鹕镇");
		string friendly = Places.Name(locationName);
		return !string.IsNullOrWhiteSpace(friendly) ? ShellText.Clean(friendly) : ShellText.Clean(locationName);
	}

	private string SafeDisplayNpc(string? internalName)
	{
		if (string.IsNullOrWhiteSpace(internalName)) return "";
		try
		{
			string res = _displayNpc(internalName);
			return !string.IsNullOrWhiteSpace(res) ? ShellText.Clean(res) : ShellText.Clean(internalName);
		}
		catch (Exception) { return ShellText.Clean(internalName); }
	}

	private static string DefaultDisplayNpc(string internalName)
	{
		if (string.IsNullOrWhiteSpace(internalName)) return "";
		try
		{
			NPC? npc = Game1.getCharacterFromName(internalName);
			if (!string.IsNullOrWhiteSpace(npc?.displayName)) return npc.displayName;
		}
		catch (Exception) { }
		return internalName;
	}

	private void CloseMenu()
	{
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}
}
