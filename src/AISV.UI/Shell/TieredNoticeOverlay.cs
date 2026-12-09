using System;
using System.Collections.Generic;
using AISV.Core.Apps;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>
/// 分级 HUD 通知浮层：左上角锚定（避让右上角时钟/金币 HUD 与左下角小手机），
/// 支持强提醒弹跳金边卡片、静默 2 秒窄条收起，以及纯净沉浸模式反馈浮条（稳态零堆分配）。
/// </summary>
public sealed class TieredNoticeOverlay
{
	public const int AnchorX = 16;

	public const int AnchorY = 16;

	public const int MaxVisible = 3;

	private const int CardGap = 8;

	private const int RightHudReserveWidth = 332;

	private const int BottomReserveHeight = 200;

	private const float StrongTitleScale = 0.78f;

	private const float StrongBodyScale = 0.72f;

	private const float SilentScale = 0.70f;

	private const float ImmersionScale = 0.74f;

	private const float ImmersionToastDuration = 1.8f;

	private sealed class SlotCache
	{
		public int ItemId;
		public NoticeTier Tier;
		public int ViewportW;
		public string Title = string.Empty;
		public string Body = string.Empty;
		public string CompactLine = string.Empty;
		public string Route = string.Empty;
		public bool HasBody;
		public bool HasRoute;
		public int BoxW;
		public int BoxH;
		public Rectangle LastBounds;
	}

	private readonly NoticeFeed _feed;

	private readonly SlotCache[] _slots = new SlotCache[NoticeFeed.MaxCapacity];

	private readonly NoticeItem[] _visibleScratch = new NoticeItem[MaxVisible];

	private NoticeDndMode _dnd = NoticeDndMode.All;

	private bool _immersion;

	private double _animTime;

	private float _immersionToastRemaining;

	private bool _immersionToastEnabled;

	private string _immersionToastRaw = string.Empty;

	private string _immersionToastCached = string.Empty;

	private int _immersionToastViewportW = -1;

	private int _immersionToastW;

	private int _immersionToastH;

	public TieredNoticeOverlay() : this(new NoticeFeed())
	{
	}

	public TieredNoticeOverlay(NoticeFeed feed)
	{
		_feed = feed ?? throw new ArgumentNullException(nameof(feed));
		for (int i = 0; i < _slots.Length; i++)
		{
			_slots[i] = new SlotCache();
		}
	}

	public NoticeFeed Feed => _feed;

	public Action<string>? OnClickRoute { get; set; }

	public bool HasImmersionToast => _immersionToastRemaining > 0f;

	/// <summary>向通知队列投递一条分级提醒，并在入队时预缓存截断文本。</summary>
	public NoticeItem? Push(NoticeTier tier, string title, string body, string route = "") =>
		Push(tier, title, body, route, _dnd, _immersion);

	/// <summary>按指定免打扰与沉浸模式状态向队列投递通知，并在入队时预缓存截断文本。</summary>
	public NoticeItem? Push(NoticeTier tier, string title, string body, string route, NoticeDndMode dnd, bool immersion)
	{
		if (immersion && tier == NoticeTier.Silent)
		{
			return null;
		}
		NoticeItem? item = _feed.Enqueue(tier, title, body, route, dnd);
		if (item != null && Game1.smallFont != null)
		{
			int vw = Math.Max(320, Game1.uiViewport.Width);
			int maxAvailableW = Math.Clamp(vw - RightHudReserveWidth - AnchorX, 200, 420);
			EnsureSlotCached(item, vw, maxAvailableW);
		}
		return item;
	}

	/// <summary>显示纯净沉浸模式开启或关闭的 1.8 秒轻量浮条（即使已开启沉浸模式也会显示）。</summary>
	public void ShowImmersionToast(bool enabled, string hotkey = "F8")
	{
		string key = string.IsNullOrWhiteSpace(hotkey) ? "F8" : hotkey.Trim();
		_immersionToastEnabled = enabled;
		_immersionToastRaw = enabled
			? Tr.Get("shell.notice.immersionOn", "纯净沉浸模式已开启（按 {{key}} 恢复）", ("key", key))
			: Tr.Get("shell.notice.immersionOff", "沉浸模式已关闭");
		_immersionToastViewportW = -1;
		_immersionToastRemaining = ImmersionToastDuration;
	}

	public void Clear()
	{
		_feed.Clear();
		for (int i = 0; i < _slots.Length; i++)
		{
			_slots[i].ItemId = 0;
			_slots[i].LastBounds = Rectangle.Empty;
		}
		_immersionToastRemaining = 0f;
	}

	public void Update(double dtSeconds, NoticeDndMode dnd, bool immersion)
	{
		_dnd = dnd;
		_immersion = immersion;
		float dt = dtSeconds <= 0 || double.IsNaN(dtSeconds) || double.IsInfinity(dtSeconds)
			? 0f
			: (float)Math.Min(dtSeconds, 0.25);
		if (dt <= 0f)
		{
			return;
		}
		_animTime += dt;
		_feed.Tick(dt);
		if (_immersionToastRemaining > 0f)
		{
			_immersionToastRemaining = MathF.Max(0f, _immersionToastRemaining - dt);
		}
	}

	public void Draw(SpriteBatch b)
	{
		for (int i = 0; i < _slots.Length; i++)
		{
			_slots[i].LastBounds = Rectangle.Empty;
		}
		if (Game1.smallFont == null)
		{
			return;
		}
		int vw = Math.Max(320, Game1.uiViewport.Width);
		int vh = Math.Max(240, Game1.uiViewport.Height);
		int hudFreeW = Math.Max(200, vw - RightHudReserveWidth - AnchorX);
		int maxAvailableW = Math.Clamp(hudFreeW, 200, 420);
		int maxToastW = Math.Clamp(hudFreeW, 200, 480);
		int y = AnchorY;
		if (_immersionToastRemaining > 0f)
		{
			y += DrawImmersionToast(b, vw, maxToastW, y) + CardGap;
		}
		if (_dnd == NoticeDndMode.Off)
		{
			return;
		}
		IReadOnlyList<NoticeItem> active = _feed.ActiveSnapshot;
		int count = 0;
		for (int i = active.Count - 1; i >= 0 && count < MaxVisible; i--)
		{
			NoticeItem candidate = active[i];
			if (!candidate.IsActive || candidate.Alpha <= 0.01f)
			{
				continue;
			}
			if ((_immersion || _dnd == NoticeDndMode.StrongOnly) && candidate.Tier == NoticeTier.Silent)
			{
				continue;
			}
			_visibleScratch[count++] = candidate;
		}
		// 逆序回放为从旧到新自上而下堆叠，新通知接在下方
		for (int i = count - 1; i >= 0; i--)
		{
			NoticeItem item = _visibleScratch[i];
			SlotCache cache = EnsureSlotCached(item, vw, maxAvailableW);
			if (y + cache.BoxH > vh - BottomReserveHeight)
			{
				break;
			}
			int consumedH = item.Tier == NoticeTier.Strong
				? DrawStrongCard(b, item, cache, y)
				: DrawSilentPill(b, item, cache, y);
			y += consumedH + CardGap;
		}
	}

	public bool TryClick(int mouseX, int mouseY, out string route)
	{
		route = string.Empty;
		if (_dnd == NoticeDndMode.Off)
		{
			return false;
		}
		for (int i = 0; i < _slots.Length; i++)
		{
			SlotCache slot = _slots[i];
			if (slot.ItemId <= 0 || !slot.HasRoute || slot.LastBounds.IsEmpty)
			{
				continue;
			}
			if ((_immersion || _dnd == NoticeDndMode.StrongOnly) && slot.Tier == NoticeTier.Silent)
			{
				continue;
			}
			if (!slot.LastBounds.Contains(mouseX, mouseY))
			{
				continue;
			}
			_feed.MarkRead(slot.ItemId);
			route = slot.Route;
			OnClickRoute?.Invoke(route);
			return true;
		}
		return false;
	}

	private int DrawStrongCard(SpriteBatch b, NoticeItem item, SlotCache cache, int y)
	{
		float alpha = Math.Clamp(item.Alpha, 0f, 1f);
		float slide = EaseOutBack(item.SlideProgress);
		int slideOffsetX = (int)MathF.Round((slide - 1f) * (cache.BoxW + 24));
		if (item.ElapsedSeconds > 0.2f && alpha < 1f)
		{
			slideOffsetX -= (int)MathF.Round((1f - alpha) * 28f);
		}
		Rectangle card = new Rectangle(AnchorX + slideOffsetX, y, cache.BoxW, cache.BoxH);
		cache.LastBounds = cache.HasRoute && alpha > 0.1f ? card : Rectangle.Empty;
		bool hover = cache.HasRoute && card.Contains(Game1.getMouseX(), Game1.getMouseY());

		Hearth.FillRounded(b, new Rectangle(card.X + 2, card.Y + 4, card.Width, card.Height), Hearth.Dusk * alpha, 10);
		Color outerRim = (hover ? Hearth.AmberPale : Hearth.Amber) * alpha;
		DrawBox(b, card, Hearth.Wood * alpha, outerRim, 10, 3, alpha);

		// 第二道内金边
		Rectangle innerRim = Hearth.Inflate(card, -5);
		Color innerGold = Hearth.Honey * ((hover ? 0.92f : 0.72f) * alpha);
		Hearth.Fill(b, new Rectangle(innerRim.X, innerRim.Y, innerRim.Width, 1), innerGold);
		Hearth.Fill(b, new Rectangle(innerRim.X, innerRim.Bottom - 1, innerRim.Width, 1), innerGold);
		Hearth.Fill(b, new Rectangle(innerRim.X, innerRim.Y, 1, innerRim.Height), innerGold);
		Hearth.Fill(b, new Rectangle(innerRim.Right - 1, innerRim.Y, 1, innerRim.Height), innerGold);

		// 标题左侧脉冲红/金圆点
		int titleY = card.Y + 9;
		float pulse = 0.5f + 0.5f * MathF.Sin((float)(_animTime * 6.0 + item.Id));
		int dotLineH = cache.Title.Length == 0 && cache.HasBody ? Hearth.LineHeight(StrongBodyScale) : Hearth.LineHeight(StrongTitleScale);
		int dotY = titleY + Math.Max(4, dotLineH / 2 - 3);
		Hearth.Fill(b, new Rectangle(card.X + 12, dotY - 2, 10, 10), Hearth.Amber * (0.35f * pulse * alpha));
		Color dotColor = Color.Lerp(Hearth.Ember, Hearth.Amber, 0.35f * pulse) * alpha;
		Hearth.Fill(b, new Rectangle(card.X + 14, dotY, 6, 6), dotColor);

		if (cache.Title.Length > 0)
		{
			Hearth.InkBold(b, cache.Title, new Vector2(card.X + 28, titleY), Hearth.Honey * alpha, StrongTitleScale);
			if (cache.HasBody)
			{
				int bodyY = titleY + Hearth.LineHeight(StrongTitleScale) + 3;
				Hearth.Ink(b, cache.Body, new Vector2(card.X + 14, bodyY), Hearth.FrameInk * (0.94f * alpha), StrongBodyScale);
			}
		}
		else if (cache.HasBody)
		{
			Hearth.Ink(b, cache.Body, new Vector2(card.X + 28, titleY), Hearth.FrameInk * (0.94f * alpha), StrongBodyScale);
		}
		return cache.BoxH;
	}

	private static int DrawSilentPill(SpriteBatch b, NoticeItem item, SlotCache cache, int y)
	{
		float alpha = Math.Clamp(item.Alpha, 0f, 1f);
		float slide = EaseOutCubic(item.SlideProgress);
		int slideOffsetX = (int)MathF.Round((slide - 1f) * 28f);
		bool fadingOut = item.ElapsedSeconds > 0.2f && alpha < 1f;
		if (fadingOut)
		{
			slideOffsetX -= (int)MathF.Round((1f - alpha) * 16f);
		}
		int drawH = fadingOut ? Math.Max(8, (int)MathF.Round(cache.BoxH * (0.55f + 0.45f * alpha))) : cache.BoxH;
		Rectangle pill = new Rectangle(AnchorX + slideOffsetX, y, cache.BoxW, drawH);
		cache.LastBounds = cache.HasRoute && alpha > 0.1f ? pill : Rectangle.Empty;
		bool hover = cache.HasRoute && pill.Contains(Game1.getMouseX(), Game1.getMouseY());

		Hearth.FillRounded(b, new Rectangle(pill.X + 1, pill.Y + 3, pill.Width, pill.Height), Hearth.Dusk * (0.75f * alpha), 8);
		Color fill = (hover ? Hearth.Slip : Hearth.Parchment) * (0.94f * alpha);
		Color border = (hover ? Hearth.Amber : Hearth.SlipEdge) * ((hover ? 0.92f : 0.78f) * alpha);
		DrawBox(b, pill, fill, border, 8, 2, alpha);
		Hearth.Fill(b, new Rectangle(pill.X + 8, pill.Y + 6, 4, Math.Max(2, drawH - 12)), (hover ? Hearth.Amber : Hearth.Seam) * alpha);
		if (drawH >= cache.BoxH - 6 && cache.CompactLine.Length > 0)
		{
			int textY = pill.Y + (drawH - Hearth.LineHeight(SilentScale)) / 2 + 1;
			Hearth.Ink(b, cache.CompactLine, new Vector2(pill.X + 18, textY), (hover ? Hearth.Quill : Hearth.QuillSoft) * alpha, SilentScale);
		}
		return drawH;
	}

	private int DrawImmersionToast(SpriteBatch b, int vw, int maxAvailableW, int y)
	{
		int maxToastW = Math.Clamp(maxAvailableW, 200, 480);
		if (_immersionToastViewportW != vw)
		{
			_immersionToastViewportW = vw;
			_immersionToastCached = Hearth.Truncate(_immersionToastRaw, maxToastW - 34, ImmersionScale);
			int textW = (int)MathF.Ceiling(Hearth.Width(_immersionToastCached, ImmersionScale));
			_immersionToastW = Math.Clamp(textW + 36, 180, maxToastW);
			_immersionToastH = Hearth.LineHeight(ImmersionScale) + 16;
		}
		float elapsed = ImmersionToastDuration - _immersionToastRemaining;
		float fadeIn = Math.Clamp(elapsed / 0.14f, 0f, 1f);
		float fadeOut = Math.Clamp(_immersionToastRemaining / 0.35f, 0f, 1f);
		float alpha = Math.Min(fadeIn, fadeOut);
		int slideX = (int)MathF.Round((EaseOutCubic(fadeIn) - 1f) * 20f);
		Rectangle pill = new Rectangle(AnchorX + slideX, y, _immersionToastW, _immersionToastH);
		Hearth.FillRounded(b, new Rectangle(pill.X + 2, pill.Y + 3, pill.Width, pill.Height), Hearth.Dusk * alpha, 10);
		Color border = (_immersionToastEnabled ? Hearth.AccentSilver : Hearth.Amber) * alpha;
		DrawBox(b, pill, Hearth.Wood * (0.95f * alpha), border, 10, 2, alpha);
		Hearth.Fill(b, new Rectangle(pill.X + 10, pill.Y + 8, 4, Math.Max(4, pill.Height - 16)), border);
		int textY = pill.Y + (_immersionToastH - Hearth.LineHeight(ImmersionScale)) / 2 + 1;
		Hearth.Ink(b, _immersionToastCached, new Vector2(pill.X + 20, textY), Hearth.FrameInk * alpha, ImmersionScale);
		return _immersionToastH;
	}

	private static void DrawBox(SpriteBatch b, Rectangle r, Color fill, Color border, int radius, int thickness, float alpha)
	{
		if (alpha >= 0.99f)
		{
			Hearth.Bordered(b, r, fill, border, radius, thickness);
			return;
		}
		Hearth.FillRounded(b, Hearth.Inflate(r, -thickness), fill, Math.Max(0, radius - thickness));
		if (r.Width > thickness * 2 && r.Height > thickness * 2)
		{
			Hearth.Fill(b, new Rectangle(r.X + thickness, r.Y, r.Width - thickness * 2, thickness), border);
			Hearth.Fill(b, new Rectangle(r.X + thickness, r.Bottom - thickness, r.Width - thickness * 2, thickness), border);
			Hearth.Fill(b, new Rectangle(r.X, r.Y + thickness, thickness, r.Height - thickness * 2), border);
			Hearth.Fill(b, new Rectangle(r.Right - thickness, r.Y + thickness, thickness, r.Height - thickness * 2), border);
		}
	}

	private SlotCache EnsureSlotCached(NoticeItem item, int vw, int maxAvailableW)
	{
		SlotCache? empty = null;
		SlotCache? oldest = null;
		int minId = int.MaxValue;
		for (int i = 0; i < _slots.Length; i++)
		{
			SlotCache slot = _slots[i];
			if (slot.ItemId == item.Id && slot.ViewportW == vw && slot.Tier == item.Tier)
			{
				return slot;
			}
			if (slot.ItemId == 0)
			{
				empty ??= slot;
			}
			else if (slot.ItemId < minId)
			{
				minId = slot.ItemId;
				oldest = slot;
			}
		}
		SlotCache target = empty ?? oldest ?? _slots[0];
		target.ItemId = item.Id;
		target.Tier = item.Tier;
		target.ViewportW = vw;
		target.Route = item.Route;
		target.HasRoute = !string.IsNullOrWhiteSpace(item.Route);
		target.LastBounds = Rectangle.Empty;

		string cleanTitle = StripNewlines(item.Title);
		string cleanBody = StripNewlines(item.Body);
		if (item.Tier == NoticeTier.Strong)
		{
			int maxW = Math.Clamp(maxAvailableW, 220, 380);
			int innerW = maxW - 32;
			target.Title = Hearth.Truncate(cleanTitle, Math.Max(80, innerW - 16), StrongTitleScale);
			bool titleless = target.Title.Length == 0;
			int bodyMaxW = titleless ? Math.Max(80, innerW - 16) : innerW;
			target.Body = cleanBody.Length > 0 ? Hearth.Truncate(cleanBody, bodyMaxW, StrongBodyScale) : string.Empty;
			target.HasBody = target.Body.Length > 0;
			target.CompactLine = string.Empty;
			float titleW = !titleless ? Hearth.Width(target.Title, StrongTitleScale) + 16f : 0f;
			float bodyW = target.HasBody ? Hearth.Width(target.Body, StrongBodyScale) + (titleless ? 16f : 0f) : 0f;
			int contentW = (int)MathF.Ceiling(Math.Max(titleW, bodyW));
			target.BoxW = Math.Clamp(contentW + 32, 220, maxW);
			if (titleless && target.HasBody)
			{
				target.BoxH = 18 + Hearth.LineHeight(StrongBodyScale);
			}
			else
			{
				int titleH = Hearth.LineHeight(StrongTitleScale);
				int bodyH = target.HasBody ? Hearth.LineHeight(StrongBodyScale) + 3 : 0;
				target.BoxH = 18 + titleH + bodyH;
			}
		}
		else
		{
			int maxPillW = Math.Clamp(Math.Max(200, maxAvailableW), 180, 420);
			string combined = cleanTitle.Length > 0 && cleanBody.Length > 0
				? cleanTitle + " · " + cleanBody
				: cleanTitle.Length > 0 ? cleanTitle : cleanBody;
			target.CompactLine = Hearth.Truncate(combined, maxPillW - 28, SilentScale);
			target.Title = string.Empty;
			target.Body = string.Empty;
			target.HasBody = false;
			int textW = target.CompactLine.Length > 0 ? (int)MathF.Ceiling(Hearth.Width(target.CompactLine, SilentScale)) : 80;
			target.BoxW = Math.Clamp(textW + 28, 160, maxPillW);
			target.BoxH = Hearth.LineHeight(SilentScale) + 14;
		}
		return target;
	}

	private static string StripNewlines(string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return string.Empty;
		}
		string trimmed = text.Trim();
		if (trimmed.IndexOf('\r') < 0 && trimmed.IndexOf('\n') < 0)
		{
			return trimmed;
		}
		return trimmed.Replace('\r', ' ').Replace('\n', ' ');
	}

	private static float EaseOutBack(float t)
	{
		float clamped = Math.Clamp(t, 0f, 1f);
		const float c1 = 1.70158f;
		const float c3 = c1 + 1f;
		float u = clamped - 1f;
		return 1f + c3 * u * u * u + c1 * u * u;
	}

	private static float EaseOutCubic(float t)
	{
		float clamped = Math.Clamp(t, 0f, 1f);
		float u = 1f - clamped;
		return 1f - u * u * u;
	}
}
