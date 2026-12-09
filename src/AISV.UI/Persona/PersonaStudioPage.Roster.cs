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
using StardewValley;

namespace AISV.UI.Persona;

/// <summary>
/// PersonaStudioPage 的「角色库弹窗 / 二次删除确认弹窗 / 分享码导入弹窗」（partial）：
/// 带头像角色库列表、编辑切换、安全二次确认删除（含已婚拦截提示），以及剪贴板粘贴与实时预览的 AISV1 导入。
/// </summary>
internal sealed partial class PersonaStudioPage
{
	private sealed record RosterRowCache(string NpcId, string DisplayName, string SubLine, string Monogram, CustomNpcRole Role, string RoleBadge);

	private static readonly string[] RosterEditFocusNames = BuildIndexedNames("studio_roster_edit_", 48);
	private static readonly string[] RosterDelFocusNames = BuildIndexedNames("studio_roster_del_", 48);

	private readonly FieldSet _importFields = new();
	private readonly TextArea _importCodeInput;
	private readonly Scroller _rosterScroll = new();
	private readonly List<RosterRowCache> _rosterRows = new(16);
	private readonly List<Action> _rosterEditActions = new(16), _rosterDeleteActions = new(16);
	private readonly Dictionary<string, Texture2D?> _rosterThumbs = new(StringComparer.OrdinalIgnoreCase);

	private Action _openRosterAction = NoOpAction, _closeRosterAction = NoOpAction, _rosterNewAction = NoOpAction;
	private Action _openImportAction = NoOpAction, _closeImportAction = NoOpAction, _focusImportInputAction = NoOpAction;
	private Action _pasteImportAction = NoOpAction, _clearImportAction = NoOpAction, _applyImportAction = NoOpAction;
	private Action _importCopyModeAction = NoOpAction, _importOverwriteModeAction = NoOpAction;
	private Action _confirmDeleteAction = NoOpAction, _cancelDeleteAction = NoOpAction;

	private bool _rosterModalOpen, _importModalOpen, _decodedHasAppearance, _importCollision, _importOverwriteExisting;
	private string _deleteConfirmNpcId = "", _deleteConfirmName = "";
	private Rectangle _rosterView;

	private string? _lastDecodedInput;
	private LocalizedContentManager.LanguageCode _lastDecodeLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _rosterCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private LocalizedContentManager.LanguageCode _delWarnCacheLang = (LocalizedContentManager.LanguageCode)(-1);
	private int _lastDecodeDraftVer = -1, _importMsgWrapW = -1, _rosterCacheVer = -1, _delWarnCacheW = -1;
	private string _importMsgWrapSrc = "", _cachedRosterTitle = "", _delWarnCacheId = "";
	private List<string> _importMsgWrapLines = new(), _delWarnLines = new();
	private CharacterCard? _decodedCard;
	private CustomNpcDraft? _decodedDraft;
	private ShareCodeError _decodedError;
	private string _importPreviewTitle = "", _importPreviewMeta = "", _importPreviewTraits = "", _importErrorText = "", _importCollisionText = "";

	private string _rosterEmptyText = "", _rosterEmptyHint = "", _rosterEditLabel = "", _rosterDeleteLabel = "";
	private string _roleBadgeResident = "", _roleBadgeWeekend = "", _roleBadgeAdventurer = "";
	private string _deleteTitle = "", _deleteConfirmLabel = "", _deleteCancelLabel = "";
	private string _importTitle = "", _importInputLabel = "", _importPasteLabel = "", _importHintText = "";
	private string _importBadgeFull = "", _importBadgePersonaOnly = "", _importCopyModeLabel = "", _importOverwriteModeLabel = "", _importApplyLabel = "";

	private void InitRosterControls()
	{
		_openRosterAction = OpenRosterModal; _closeRosterAction = CloseRosterModal;
		_openImportAction = OpenImportModal; _closeImportAction = CloseImportModal;
		_pasteImportAction = PasteImportFromClipboard;
		_clearImportAction = () => { _importCodeInput.Text = ""; Game1.playSound("smallSelect"); };
		_applyImportAction = ApplyImportedDraft;
		_importCopyModeAction = () => { _importOverwriteExisting = false; Game1.playSound("smallSelect"); };
		_importOverwriteModeAction = () => { _importOverwriteExisting = true; Game1.playSound("smallSelect"); };
		_confirmDeleteAction = ConfirmDeleteCustomNpc; _cancelDeleteAction = CloseDeleteConfirm;
		_rosterNewAction = () => { CloseRosterModal(); StartNewDraft(); };
		_focusImportInputAction = () => _importFields.Focus(_importCodeInput);
	}

	private void RefreshRosterLocalizedLabels()
	{
		_rosterEmptyText = Tr.Get("studio.roster.empty", "还没有保存的自定义角色");
		_rosterEmptyHint = Tr.Get("studio.roster.emptyHint", "在编辑器里捏好外形与人设后，点击左下角保存即可入库。");
		_rosterEditLabel = Tr.Get("studio.roster.edit", "编辑");
		_rosterDeleteLabel = Tr.Get("studio.roster.delete", "删除");
		_roleBadgeResident = Tr.Get("studio.roleBadge.resident", "常驻");
		_roleBadgeWeekend = Tr.Get("studio.roleBadge.weekendVisitor", "周末访客");
		_roleBadgeAdventurer = Tr.Get("studio.roleBadge.adventurer", "冒险家");
		_deleteTitle = Tr.Get("studio.delete.title", "确认删除自定义角色？");
		_deleteConfirmLabel = Tr.Get("studio.delete.confirm", "确认删除");
		_deleteCancelLabel = Tr.Get("studio.delete.cancel", "取消");
		_importTitle = Tr.Get("studio.import.title", "导入角色分享码");
		_importInputLabel = Tr.Get("studio.import.inputLabel", "角色分享码");
		_importPasteLabel = Tr.Get("studio.import.paste", "从剪贴板粘贴");
		_importHintText = Tr.Get("studio.import.hint", "支持导入完整捏人分享码（含外观与生活设定）或旧版角色卡分享码。");
		_importBadgeFull = Tr.Get("studio.import.badgeFull", "含完整外观");
		_importBadgePersonaOnly = Tr.Get("studio.import.badgePersonaOnly", "仅人设（使用默认外观）");
		_importCopyModeLabel = Tr.Get("studio.import.modeCopy", "新建副本");
		_importOverwriteModeLabel = Tr.Get("studio.import.modeOverwrite", "覆盖已有");
		_importApplyLabel = Tr.Get("studio.import.apply", "导入到编辑器");
		_importCodeInput.Placeholder = Tr.Get("studio.import.ph", "粘贴 AISV1:... 分享码");
	}

	public void OpenRosterModal() { BlurAllInputs(); RefreshSavedDrafts(); _rosterModalOpen = true; _rosterScroll.Reset(); EnsureRosterThumbnailsOutsideDraw(Game1.graphics?.GraphicsDevice ?? _currentGd, 4); Game1.playSound("bigSelect"); }
	public void CloseRosterModal() { if (!_rosterModalOpen) return; _rosterModalOpen = false; _deleteConfirmNpcId = ""; _deleteConfirmName = ""; Game1.playSound("smallDeSelect"); }
	public void OpenImportModal() { BlurAllInputs(); RefreshSavedDrafts(); _importModalOpen = true; _importOverwriteExisting = false; _lastDecodedInput = null; Game1.playSound("bigSelect"); }
	public void CloseImportModal() { if (!_importModalOpen) return; _importFields.BlurAll(); _importModalOpen = false; Game1.playSound("smallDeSelect"); }
	private void OpenDeleteConfirm(string npcId, string displayName) { _deleteConfirmNpcId = npcId; _deleteConfirmName = string.IsNullOrWhiteSpace(displayName) ? npcId : displayName; _delWarnCacheId = ""; Game1.playSound("smallSelect"); }
	private void CloseDeleteConfirm() { if (string.IsNullOrEmpty(_deleteConfirmNpcId)) return; _deleteConfirmNpcId = ""; _deleteConfirmName = ""; Game1.playSound("smallDeSelect"); }
	private void UpdateRosterModals() { if (_importModalOpen) _importFields.Update(); if (_rosterModalOpen) EnsureRosterThumbnailsOutsideDraw(Game1.graphics?.GraphicsDevice ?? _currentGd, 2); }

	private void EnsureRosterThumbnailsOutsideDraw(GraphicsDevice? gd, int maxBake)
	{
		if (gd == null || gd.IsDisposed || _savedDrafts.Count == 0) return;
		int baked = 0;
		for (int i = 0; i < _savedDrafts.Count && baked < maxBake; i++)
		{
			CustomNpcDraft d = _savedDrafts[i];
			if (string.IsNullOrWhiteSpace(d.NpcId)) continue;
			if (_rosterThumbs.TryGetValue(d.NpcId, out Texture2D? existing) && (existing == null || !existing.IsDisposed)) continue;
			try
			{
				Texture2D? tex = null;
				string customPath = d.Appearance?.CustomPortraitPngPath ?? "";
				if (!string.IsNullOrWhiteSpace(customPath))
				{
					if (Ctx.LoadStudioPng != null) (tex, _) = Ctx.LoadStudioPng(gd, customPath, CustomNpcArtBuilder.PortraitWidth, CustomNpcArtBuilder.PortraitHeight);
					else CustomNpcArtBuilder.TryLoadCustomPng(gd, customPath, CustomNpcArtBuilder.PortraitWidth, CustomNpcArtBuilder.PortraitHeight, out tex, out _);
				}
				tex ??= Ctx.BuildStudioPortrait != null
					? Ctx.BuildStudioPortrait(gd, d.Appearance ?? new CustomNpcAppearance())
					: CustomNpcArtBuilder.BuildPortraitSheet(gd, d.Appearance ?? new CustomNpcAppearance());
				_rosterThumbs[d.NpcId] = tex;
				baked++;
			}
			catch { _rosterThumbs[d.NpcId] = null; }
		}
	}

	private void InvalidateRosterThumbnail(string? npcId) { if (!string.IsNullOrWhiteSpace(npcId) && _rosterThumbs.TryGetValue(npcId, out Texture2D? tex)) { DisposeTex(ref tex); _rosterThumbs.Remove(npcId); } }
	private void DisposeRosterThumbnails() { foreach (Texture2D? tex in _rosterThumbs.Values) { Texture2D? t = tex; DisposeTex(ref t); } _rosterThumbs.Clear(); }

	private void EnsureRosterRowsCache()
	{
		if (_rosterCacheVer == _savedDraftsVersion && _rosterCacheLang == _langCache) return;
		_rosterCacheVer = _savedDraftsVersion; _rosterCacheLang = _langCache;
		_cachedRosterTitle = Tr.Get("studio.roster.title", "自定义角色库 ({{n}})", ("n", _savedDrafts.Count));
		_rosterRows.Clear(); _rosterEditActions.Clear(); _rosterDeleteActions.Clear();

		for (int i = 0; i < _savedDrafts.Count; i++)
		{
			CustomNpcDraft d = _savedDrafts[i];
			string shown = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName.Trim();
			string sub = string.IsNullOrWhiteSpace(d.Occupation) ? d.NpcId : $"{d.NpcId} · {d.Occupation.Trim()}";
			string badge = d.Role switch { CustomNpcRole.WeekendVisitor => _roleBadgeWeekend, CustomNpcRole.Adventurer => _roleBadgeAdventurer, _ => _roleBadgeResident };
			_rosterRows.Add(new RosterRowCache(d.NpcId, shown, sub, shown.Length > 0 ? shown.Substring(0, 1) : "?", d.Role, badge));

			int capturedIdx = i; string capturedId = d.NpcId, capturedName = shown;
			_rosterEditActions.Add(() =>
			{
				if (capturedIdx >= _savedDrafts.Count) return;
				LoadExistingDraft(_savedDrafts[capturedIdx], capturedIdx);
				CloseRosterModal();
				Game1.playSound("smallSelect");
				SetStatus(Tr.Get("studio.ok.loadedDraft", "已加载角色草稿：{{name}}", ("name", capturedName)), false);
			});
			_rosterDeleteActions.Add(() => OpenDeleteConfirm(capturedId, capturedName));
		}
	}

	private void DrawRosterModal(SpriteBatch b, Rectangle area, Hits hits)
	{
		EnsureRosterRowsCache();
		Rectangle inner = DrawModalFrame(b, area, Math.Min(640, Math.Max(310, area.Width - 36)), Math.Min(560, Math.Max(280, area.Height - 36)), _closeRosterAction, hits);
		int cx = inner.X + 14, cw = inner.Width - 28, cy = inner.Y + 12;
		Hearth.InkBold(b, Hearth.Truncate(_cachedRosterTitle, cw, 0.94f), new Vector2(cx, cy), Hearth.Quill, 0.94f);
		cy += Hearth.LineHeight(0.94f) + 8;
		Hearth.HLine(b, cx, cy, cw, Hearth.Seam, 2);
		cy += 8;

		Rectangle listView = new Rectangle(cx, cy, cw, Math.Max(90, inner.Bottom - 54 - cy));
		_rosterView = listView;
		bool ownFocus = string.IsNullOrEmpty(_deleteConfirmNpcId);
		if (ownFocus) { _focusTargets.Clear(); _focusPoolCursor = 0; _focusIdSeq = 87000; }

		if (_rosterRows.Count == 0)
		{
			Kit.Empty(b, new Rectangle(listView.X, listView.Center.Y - 52, listView.Width, 104), _rosterEmptyText, _rosterEmptyHint);
		}
		else
		{
			Hearth.BeginClip(b, listView);
			int rowW = Math.Max(180, listView.Width - 26), ry = listView.Y + 4 - _rosterScroll.Offset;
			const int cardH = 74;
			for (int i = 0; i < _rosterRows.Count; i++)
			{
				RosterRowCache row = _rosterRows[i];
				Rectangle card = new Rectangle(listView.X + 2, ry, rowW, cardH);
				if (card.Bottom >= listView.Y && card.Y <= listView.Bottom)
				{
					bool isCurrent = !string.IsNullOrEmpty(_editingOriginalNpcId) && string.Equals(_editingOriginalNpcId, row.NpcId, StringComparison.OrdinalIgnoreCase);
					Hearth.Bordered(b, card, isCurrent ? Hearth.Honey : Hearth.Parchment, isCurrent ? Hearth.Amber : Hearth.Seam, 8, isCurrent ? 2 : 1);

					Rectangle av = new Rectangle(card.X + 10, card.Y + 11, 52, 52);
					Hearth.Bordered(b, av, Hearth.Amber, Hearth.Bark, 6, 2);
					Rectangle avInner = Hearth.Inflate(av, -3);
					Hearth.Fill(b, avInner, Hearth.Slip);
					if (_rosterThumbs.TryGetValue(row.NpcId, out Texture2D? thumb) && thumb != null && !thumb.IsDisposed)
						b.Draw(thumb, avInner, new Rectangle(0, 0, 64, 64), Color.White);
					else Hearth.Glyph(b, avInner, Hearth.QuillPale, row.Monogram);

					int delW = Math.Clamp((int)Hearth.Width(_rosterDeleteLabel, 0.72f) + 20, 62, 92);
					int editW = Math.Clamp((int)Hearth.Width(_rosterEditLabel, 0.72f) + 20, 62, 92);
					Rectangle delBtn = new Rectangle(card.Right - 10 - delW, card.Y + 20, delW, 34);
					Rectangle editBtn = new Rectangle(delBtn.X - 6 - editW, card.Y + 20, editW, 34);

					int textX = av.Right + 10, textMaxW = Math.Max(60, editBtn.X - textX - 8);
					int badgeW = Math.Min(textMaxW / 2, Hearth.TagWidth(row.RoleBadge, 0.64f));
					string shownName = Hearth.Truncate(row.DisplayName, Math.Max(40, textMaxW - badgeW - 6), 0.84f);
					Hearth.InkBold(b, shownName, new Vector2(textX, card.Y + 12), Hearth.Quill, 0.84f);
					int bx = textX + (int)Hearth.Width(shownName, 0.84f) + 6;
					if (bx + badgeW <= editBtn.X - 4)
					{
						Color badgeBg = row.Role == CustomNpcRole.WeekendVisitor ? Hearth.AmberPale : row.Role == CustomNpcRole.Adventurer ? Hearth.RosePale : Hearth.LeafPale;
						Color badgeInk = row.Role == CustomNpcRole.WeekendVisitor ? Hearth.Quill : row.Role == CustomNpcRole.Adventurer ? Hearth.Berry : Hearth.LeafDeep;
						Rectangle badgeRect = new Rectangle(bx, card.Y + 11, badgeW, 24);
						Hearth.FillRounded(b, badgeRect, badgeBg, 6);
						Hearth.InkMiddle(b, Hearth.Truncate(row.RoleBadge, badgeW - 6, 0.64f), badgeRect, badgeInk, 0.64f);
					}
					Hearth.Ink(b, Hearth.Truncate(row.SubLine, textMaxW, 0.68f), new Vector2(textX, card.Y + 42), Hearth.QuillSoft, 0.68f);

					Hearth.PressPlate(b, editBtn, Hearth.Truncate(_rosterEditLabel, editW - 8, 0.72f), primary: !isCurrent, hover: Hearth.Hover(editBtn, listView), scale: 0.72f);
					Hearth.PressPlate(b, delBtn, Hearth.Truncate(_rosterDeleteLabel, delW - 8, 0.72f), hover: Hearth.Hover(delBtn, listView), scale: 0.72f);
					hits.Add(editBtn, _rosterEditActions[i], listView);
					hits.Add(delBtn, _rosterDeleteActions[i], listView);
					if (ownFocus)
					{
						AddFocus(editBtn, i < RosterEditFocusNames.Length ? RosterEditFocusNames[i] : "studio_roster_edit_x");
						AddFocus(delBtn, i < RosterDelFocusNames.Length ? RosterDelFocusNames[i] : "studio_roster_del_x");
					}
				}
				ry += cardH + 8;
			}
			Hearth.EndClip(b);
			_rosterScroll.Finish(b, listView, ry + 4, 14);
		}

		int btnY = inner.Bottom - 44, newW = Math.Clamp((int)Hearth.Width(_toolbarNewLabel, 0.78f) + 28, 100, (cw - 12) / 2);
		Rectangle newBtn = new Rectangle(cx, btnY, newW, 38), closeBtn = new Rectangle(newBtn.Right + 12, btnY, Math.Max(100, cw - newW - 12), 38);
		Hearth.PressPlate(b, newBtn, Hearth.Truncate(_toolbarNewLabel, newBtn.Width - 10, 0.78f), primary: true, hover: Hearth.Hover(newBtn), scale: 0.78f);
		Hearth.PressPlate(b, closeBtn, Hearth.Truncate(_modalCloseLabel, closeBtn.Width - 10, 0.78f), hover: Hearth.Hover(closeBtn), scale: 0.78f);
		hits.Add(newBtn, _rosterNewAction); hits.Add(closeBtn, _closeRosterAction);
		if (ownFocus) { AddFocus(newBtn, "studio_roster_new"); AddFocus(closeBtn, "studio_roster_close"); }
	}

	private void DrawDeleteConfirmModal(SpriteBatch b, Rectangle area, Hits hits)
	{
		int w = Math.Min(480, Math.Max(300, area.Width - 48)), textW = w - 64;
		if (_delWarnCacheW != textW || !string.Equals(_delWarnCacheId, _deleteConfirmNpcId, StringComparison.Ordinal) || _delWarnCacheLang != _langCache)
		{
			_delWarnCacheW = textW; _delWarnCacheId = _deleteConfirmNpcId; _delWarnCacheLang = _langCache;
			_delWarnLines = Hearth.WrapLines(Tr.Get("studio.delete.warn",
				"将移除「{{name}}」({{id}}) 的草稿、散图与内容包条目。若该角色在当前存档中已婚或已订婚，系统会自动拦截保护。",
				("name", _deleteConfirmName), ("id", _deleteConfirmNpcId)), textW, 0.74f);
		}
		int lh = Hearth.LineHeight(0.74f);
		Rectangle inner = DrawModalFrame(b, area, w, Math.Min(area.Height - 40, Math.Max(200, 140 + _delWarnLines.Count * lh)), _cancelDeleteAction, hits);
		int cx = inner.X + 14, cw = inner.Width - 28, cy = inner.Y + 12;
		Hearth.InkBold(b, Hearth.Truncate(_deleteTitle, cw, 0.92f), new Vector2(cx, cy), Hearth.Berry, 0.92f);
		cy += Hearth.LineHeight(0.92f) + 10;
		for (int i = 0; i < _delWarnLines.Count; i++) Hearth.Ink(b, _delWarnLines[i], new Vector2(cx, cy + i * lh), Hearth.Quill, 0.74f);

		int btnW = (cw - 12) / 2, btnY = inner.Bottom - 46;
		Rectangle confirmBtn = new Rectangle(cx, btnY, btnW, 38), cancelBtn = new Rectangle(confirmBtn.Right + 12, btnY, cw - btnW - 12, 38);
		bool confHover = Hearth.Hover(confirmBtn);
		Rectangle confPlate = confHover ? new Rectangle(confirmBtn.X, confirmBtn.Y - 2, confirmBtn.Width, confirmBtn.Height) : confirmBtn;
		Hearth.Plate(b, confPlate, confHover ? Hearth.Ember : Hearth.Berry);
		Hearth.InkMiddle(b, Hearth.Truncate(_deleteConfirmLabel, confirmBtn.Width - 10, 0.78f), confPlate, Hearth.FrameInk, 0.78f);
		Hearth.PressPlate(b, cancelBtn, Hearth.Truncate(_deleteCancelLabel, cancelBtn.Width - 10, 0.78f), hover: Hearth.Hover(cancelBtn), scale: 0.78f);
		hits.Add(confirmBtn, _confirmDeleteAction); hits.Add(cancelBtn, _cancelDeleteAction);

		_focusTargets.Clear(); _focusPoolCursor = 0; _focusIdSeq = 87500;
		AddFocus(confirmBtn, "studio_delete_confirm"); AddFocus(cancelBtn, "studio_delete_cancel");
	}

	private void ConfirmDeleteCustomNpc()
	{
		string targetId = _deleteConfirmNpcId;
		CloseDeleteConfirm();
		if (string.IsNullOrWhiteSpace(targetId)) return;
		if (Ctx.DeleteCustomNpcPack == null) { Game1.playSound("cancel"); SetStatus(Tr.Get("studio.err.noPackDeleter", "当前环境未挂载自定义角色删除器。"), true); return; }
		DeletePackResult res = Ctx.DeleteCustomNpcPack(targetId);
		if (!res.Ok) { Game1.playSound("cancel"); SetStatus(Tr.Get("studio.err.deleteFailed", "删除失败：{{err}}", ("err", res.Error)), true); return; }
		InvalidateRosterThumbnail(targetId);
		RefreshSavedDrafts();
		if (string.Equals(_editingOriginalNpcId, targetId, StringComparison.OrdinalIgnoreCase))
		{
			if (_savedDrafts.Count > 0) LoadExistingDraft(_savedDrafts[0], 0);
			else StartNewDraft();
		}
		else if (!string.IsNullOrEmpty(_editingOriginalNpcId)) SyncDraftIndexFromId(_editingOriginalNpcId);

		Game1.playSound("trashcan");
		SetStatus(res.WasAlreadyInWorld
			? Tr.Get("studio.ok.deletedHot", "已删除 {{id}}（剩余 {{n}} 位），已从当前城镇隐身移除", ("id", res.NpcId), ("n", res.RemainingNpcsInPack))
			: Tr.Get("studio.ok.deleted", "已删除 {{id}}（剩余 {{n}} 位）", ("id", res.NpcId), ("n", res.RemainingNpcsInPack)), false);
	}

	private void PasteImportFromClipboard()
	{
		string clip = "";
		if (!DesktopClipboard.GetText(ref clip) || string.IsNullOrWhiteSpace(clip))
		{
			Game1.playSound("cancel"); SetStatus(Tr.Get("studio.import.clipboardEmpty", "剪贴板为空或不可用。"), true); return;
		}
		_importCodeInput.Text = clip.Trim();
		_importFields.BlurAll();
		Game1.playSound("smallSelect");
	}

	private void EnsureImportDecodeCache()
	{
		string raw = _importCodeInput.Text;
		if (ReferenceEquals(_lastDecodedInput, raw) && _lastDecodeLang == _langCache && _lastDecodeDraftVer == _savedDraftsVersion) return;
		_lastDecodedInput = raw; _lastDecodeLang = _langCache; _lastDecodeDraftVer = _savedDraftsVersion;
		_decodedCard = null; _decodedDraft = null; _decodedHasAppearance = false; _decodedError = ShareCodeError.None; _importCollision = false;
		_importPreviewTitle = _importPreviewMeta = _importPreviewTraits = _importErrorText = _importCollisionText = "";
		if (string.IsNullOrWhiteSpace(raw)) return;

		if (!CharacterCardShare.TryDecodeStudio(raw, out _decodedCard, out _decodedDraft, out _decodedHasAppearance, out _decodedError) || _decodedDraft == null)
		{
			_importErrorText = _decodedError switch
			{
				ShareCodeError.InvalidPrefix => Tr.Get("studio.import.errPrefix", "分享码前缀不对，请确认以 AISV1: 开头并完整复制。"),
				ShareCodeError.InvalidChecksum => Tr.Get("studio.import.errChecksum", "分享码校验未通过，可能漏复制了部分字符。"),
				ShareCodeError.TooLarge => Tr.Get("studio.import.errTooLarge", "分享码内容超过大小限制，无法导入。"),
				_ => Tr.Get("studio.import.errCorrupt", "分享码格式损坏，无法解析。")
			};
			return;
		}
		string shown = string.IsNullOrWhiteSpace(_decodedDraft.DisplayName) ? _decodedDraft.NpcId : _decodedDraft.DisplayName;
		_importPreviewTitle = $"{shown} ({_decodedDraft.NpcId})";
		string roleTitle = CustomNpcWorldPackBuilder.RoleTitle(_decodedDraft.Role);
		_importPreviewMeta = string.IsNullOrWhiteSpace(_decodedDraft.Occupation) ? roleTitle : $"{_decodedDraft.Occupation} · {roleTitle}";
		_importPreviewTraits = _decodedDraft.Traits.Count > 0 ? string.Join(" · ", _decodedDraft.Traits) : "";
		_importCollision = HasSavedDraftWithId(_decodedDraft.NpcId);
		if (_importCollision) _importCollisionText = Tr.Get("studio.import.collision", "角色库已存在 {{id}}，请选择处理方式：", ("id", _decodedDraft.NpcId));
	}

	private void DrawImportModal(SpriteBatch b, Rectangle area, Hits hits)
	{
		EnsureImportDecodeCache();
		Rectangle inner = DrawModalFrame(b, area, Math.Min(600, Math.Max(310, area.Width - 36)), Math.Min(540, Math.Max(340, area.Height - 36)), _closeImportAction, hits);
		_focusTargets.Clear(); _focusPoolCursor = 0; _focusIdSeq = 87800;

		int cx = inner.X + 14, cw = inner.Width - 28, cy = inner.Y + 12;
		Hearth.InkBold(b, Hearth.Truncate(_importTitle, cw, 0.94f), new Vector2(cx, cy), Hearth.Quill, 0.94f);
		cy += Hearth.LineHeight(0.94f) + 8;

		_importCodeInput.Bounds = new Rectangle(cx, cy, cw, 80);
		_importCodeInput.Draw(b);
		hits.Add(_importCodeInput.Bounds, _focusImportInputAction);
		AddFocus(_importCodeInput.Bounds, "studio_import_input");
		cy = _importCodeInput.Bounds.Bottom + 8;

		int clearW = Math.Clamp((int)Hearth.Width(_clearPngLabel, 0.74f) + 24, 72, 110);
		Rectangle pasteBtn = new Rectangle(cx, cy, Math.Max(120, cw - clearW - 8), 36);
		Rectangle clearBtn = new Rectangle(pasteBtn.Right + 8, cy, clearW, 36);
		Hearth.PressPlate(b, pasteBtn, Hearth.Truncate(_importPasteLabel, pasteBtn.Width - 12, 0.74f), hover: Hearth.Hover(pasteBtn), scale: 0.74f);
		Hearth.PressPlate(b, clearBtn, Hearth.Truncate(_clearPngLabel, clearW - 10, 0.74f), hover: Hearth.Hover(clearBtn), scale: 0.74f);
		hits.Add(pasteBtn, _pasteImportAction); hits.Add(clearBtn, _clearImportAction);
		AddFocus(pasteBtn, "studio_import_paste"); AddFocus(clearBtn, "studio_import_clear");
		cy += 44;

		int footerTop = inner.Bottom - 50;
		Rectangle previewBox = new Rectangle(cx, cy, cw, Math.Max(78, footerTop - cy - 10));
		if (_decodedDraft != null)
		{
			Hearth.Bordered(b, previewBox, Hearth.Parchment, Hearth.LeafDeep, 8, 2);
			int px = previewBox.X + 12, pw = previewBox.Width - 24, py = previewBox.Y + 8;
			string badge = _decodedHasAppearance ? _importBadgeFull : _importBadgePersonaOnly;
			int badgeW = Math.Min(pw / 2, Hearth.TagWidth(badge, 0.66f));
			Hearth.InkBold(b, Hearth.Truncate(_importPreviewTitle, Math.Max(60, pw - badgeW - 8), 0.84f), new Vector2(px, py), Hearth.Quill, 0.84f);
			Rectangle badgeRect = new Rectangle(previewBox.Right - 12 - badgeW, py - 1, badgeW, 24);
			Hearth.FillRounded(b, badgeRect, _decodedHasAppearance ? Hearth.LeafPale : Hearth.AmberPale, 6);
			Hearth.InkMiddle(b, Hearth.Truncate(badge, badgeW - 6, 0.66f), badgeRect, _decodedHasAppearance ? Hearth.LeafDeep : Hearth.Quill, 0.66f);
			py += Math.Max(26, Hearth.LineHeight(0.84f)) + 4;

			int collTextH = Hearth.LineHeight(0.7f);
			const int modePillH = 32;
			int collisionReserve = _importCollision ? (collTextH + 4 + modePillH + 8) : 0;
			int metaH = Hearth.LineHeight(0.72f);
			if (py + metaH + 4 + collisionReserve <= previewBox.Bottom)
			{
				Hearth.Ink(b, Hearth.Truncate(_importPreviewMeta, pw, 0.72f), new Vector2(px, py), Hearth.QuillSoft, 0.72f);
				py += metaH + 4;
			}
			int traitsH = Hearth.LineHeight(0.7f);
			if (_importPreviewTraits.Length > 0 && py + traitsH + 6 + collisionReserve <= previewBox.Bottom)
			{
				Hearth.Ink(b, Hearth.Truncate(_importPreviewTraits, pw, 0.7f), new Vector2(px, py), Hearth.QuillSoft, 0.7f);
				py += traitsH + 6;
			}
			if (_importCollision)
			{
				int modeW = (pw - 8) / 2;
				int pillY;
				if (py + collTextH + 4 + modePillH + 6 <= previewBox.Bottom)
				{
					Hearth.Ink(b, Hearth.Truncate(_importCollisionText, pw, 0.7f), new Vector2(px, py), Hearth.Berry, 0.7f);
					pillY = py + collTextH + 4;
				}
				else
				{
					pillY = Math.Max(py, previewBox.Bottom - modePillH - 6);
				}
				if (pillY + modePillH <= previewBox.Bottom - 2)
				{
					DrawSelectablePill(b, new Rectangle(px, pillY, modeW, modePillH), _importCopyModeLabel, !_importOverwriteExisting, _importCopyModeAction, "studio_import_copy", null, hits, 0.72f);
					DrawSelectablePill(b, new Rectangle(px + modeW + 8, pillY, pw - modeW - 8, modePillH), _importOverwriteModeLabel, _importOverwriteExisting, _importOverwriteModeAction, "studio_import_over", null, hits, 0.72f);
				}
			}
		}
		else if (_importErrorText.Length > 0)
		{
			Hearth.Bordered(b, previewBox, Hearth.RosePale, Hearth.Berry, 8, 2);
			DrawWrappedImportBoxText(b, previewBox, _importErrorText, Hearth.Berry, 0.74f);
		}
		else
		{
			Hearth.Bordered(b, previewBox, Hearth.Parchment, Hearth.Seam, 8, 1);
			DrawWrappedImportBoxText(b, previewBox, _importHintText, Hearth.QuillSoft, 0.72f);
		}

		int applyW = Math.Max(130, (cw - 12) * 58 / 100);
		Rectangle applyBtn = new Rectangle(cx, footerTop + 4, applyW, 38), cancelBtn = new Rectangle(applyBtn.Right + 12, footerTop + 4, cw - applyW - 12, 38);
		bool canApply = _decodedDraft != null;
		Hearth.PressPlate(b, applyBtn, Hearth.Truncate(_importApplyLabel, applyW - 12, 0.78f), primary: true, hover: canApply && Hearth.Hover(applyBtn), disabled: !canApply, scale: 0.78f);
		Hearth.PressPlate(b, cancelBtn, Hearth.Truncate(_deleteCancelLabel, cancelBtn.Width - 12, 0.78f), hover: Hearth.Hover(cancelBtn), scale: 0.78f);
		if (canApply) hits.Add(applyBtn, _applyImportAction);
		hits.Add(cancelBtn, _closeImportAction);
		AddFocus(applyBtn, "studio_import_apply"); AddFocus(cancelBtn, "studio_import_cancel");
	}

	private void DrawWrappedImportBoxText(SpriteBatch b, Rectangle box, string text, Color ink, float scale)
	{
		int wrapW = Math.Max(80, box.Width - 28);
		if (_importMsgWrapW != wrapW || !string.Equals(_importMsgWrapSrc, text, StringComparison.Ordinal))
		{
			_importMsgWrapW = wrapW; _importMsgWrapSrc = text; _importMsgWrapLines = Hearth.WrapLines(text, wrapW, scale);
		}
		int lh = Hearth.LineHeight(scale), shown = Math.Min(_importMsgWrapLines.Count, Math.Max(1, (box.Height - 16) / Math.Max(1, lh)));
		int sy = box.Y + Math.Max(8, (box.Height - shown * lh) / 2);
		for (int i = 0; i < shown; i++) Hearth.Ink(b, _importMsgWrapLines[i], new Vector2(box.X + 14, sy + i * lh), ink, scale);
	}

	private void ApplyImportedDraft()
	{
		EnsureImportDecodeCache();
		if (_decodedDraft == null) return;
		CustomNpcDraft imported = CustomNpcStudioRules.NormalizeDraft(_decodedDraft);
		if (_importCollision && !_importOverwriteExisting) { imported.NpcId = MakeUniqueCopyId(imported.NpcId); _editingOriginalNpcId = null; _draftIndex = -1; }
		else if (_importCollision && _importOverwriteExisting) { _editingOriginalNpcId = imported.NpcId; SyncDraftIndexFromId(imported.NpcId); }
		else { _editingOriginalNpcId = null; _draftIndex = -1; }
		LoadDraft(imported);
		CloseImportModal();
		Game1.playSound("coin");
		SetStatus(Tr.Get("studio.ok.imported", "已导入「{{name}}」到编辑器，确认后点击保存生效。",
			("name", string.IsNullOrWhiteSpace(imported.DisplayName) ? imported.NpcId : imported.DisplayName)), false);
	}

	private bool HasSavedDraftWithId(string npcId)
	{
		for (int i = 0; i < _savedDrafts.Count; i++) if (string.Equals(_savedDrafts[i].NpcId, npcId, StringComparison.OrdinalIgnoreCase)) return true;
		return false;
	}

	private string MakeUniqueCopyId(string baseId)
	{
		string clean = CustomNpcStudioRules.SanitizeNpcId(baseId);
		for (int n = 2; n <= 99; n++)
		{
			string suffix = "_" + n;
			int maxBase = CustomNpcStudioRules.MaxNpcIdLength - suffix.Length;
			string head = clean.Length > maxBase ? clean.Substring(0, maxBase).TrimEnd('_') : clean;
			string candidate = CustomNpcStudioRules.SanitizeNpcId(head + suffix);
			if (!HasSavedDraftWithId(candidate)) return candidate;
		}
		return CustomNpcStudioRules.SanitizeNpcId(clean + "_copy");
	}
}
