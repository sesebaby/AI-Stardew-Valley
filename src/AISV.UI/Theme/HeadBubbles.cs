using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Theme;

/// <summary>头顶气泡：白底卡片，上面一行名字，长句自动换行。群聊和村民随口说的话都用这一种。</summary>
public static class HeadBubbles
{
	public const int Width = 360;

	private const int Margin = 8;

	private const int Gap = 6;

	private const int HudWidth = 316;

	private const int HudHeight = 244;

	private const int HudClearY = 248;

	private const int MaxLayoutIterations = 4;

	private sealed class Said
	{
		public NPC Npc = null!;

		public string Text = "";

		public double Elapsed;

		public double Duration;

		/// <summary>心里话：灰色、带括号、思考泡的小圆点尾巴。</summary>
		public bool Thought;
	}

	private readonly record struct PlacedBubble(Rectangle Rect, int TailPad)
	{
		public Rectangle Footprint => new Rectangle(Rect.X, Rect.Y, Rect.Width, Rect.Height + TailPad + Gap);
	}

	private static readonly List<Said> Active = new List<Said>();

	/// <summary>本帧已经画过的气泡矩形（复用列表，每帧重置，0 稳态堆分配；群聊与随口气泡共用）。</summary>
	private static readonly List<PlacedBubble> Drawn = new List<PlacedBubble>(8);

	private static readonly Dictionary<string, (LocalizedContentManager.LanguageCode Lang, int MaxW, string Text)> BusyLabelCache = new Dictionary<string, (LocalizedContentManager.LanguageCode, int, string)>(StringComparer.Ordinal);

	private static int _drawnTick = -1;

	public static Func<string, string> Display { get; set; } = name => name;

	public static Func<bool> ShowMultiplayerBusyBubble { get; set; } = () => true;

	/// <summary>可选附加避让矩形（如庭审顶部证言卷轴）：避免 NPC 头顶气泡被叠加面板遮挡。</summary>
	public static Func<Rectangle>? ExtraAvoidRect { get; set; }

	/// <summary>气泡显示后的同图联机广播回调：(npcName, locationName, text, durationMs)。远程回放不触发此回调，防回声循环。</summary>
	public static Action<string, string, string, int>? OnBubbleShown { get; set; }

	/// <summary>替身（店里的顾客、店员、离家出走的孩子）显示真人的名字。</summary>
	private static string Who(StardewValley.NPC npc) => npc.modData.TryGetValue("AIStardewValley.Core/Real", out string? real) ? real : npc.Name;

	/// <summary>同一个人再说话就换掉上一句。</summary>
	public static void Show(NPC npc, string text, int durationMs) => Show(npc, text, durationMs, broadcast: true);

	/// <summary>同一个人再说话就换掉上一句；<paramref name="broadcast"/> 为 false 时仅本地显示，不触发联机广播。</summary>
	public static void Show(NPC npc, string text, int durationMs, bool broadcast)
	{
		if (npc == null || string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		string trimmed = text.Trim();
		int effectiveDuration = durationMs > 0 ? durationMs : Math.Clamp(1500 + trimmed.Length * 110, 3000, 9000);
		Active.RemoveAll(s => s.Npc == npc);
		Active.Add(new Said { Npc = npc, Text = trimmed, Duration = effectiveDuration });
		if (broadcast && OnBubbleShown != null && npc.currentLocation != null)
		{
			string locName = npc.currentLocation.NameOrUniqueName ?? npc.currentLocation.Name ?? "";
			if (!string.IsNullOrWhiteSpace(locName))
			{
				OnBubbleShown(Who(npc), locName, trimmed, effectiveDuration);
			}
		}
	}

	/// <summary>显示来自联机同伴的同图 NPC 头顶气泡（不再次触发 <see cref="OnBubbleShown"/>，避免无限回声）。</summary>
	public static bool ShowRemote(string npcName, string locationName, string text, int durationMs)
	{
		if (string.IsNullOrWhiteSpace(npcName) || string.IsNullOrWhiteSpace(locationName) || string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		GameLocation? here = Game1.currentLocation;
		if (here == null || (!string.Equals(here.NameOrUniqueName, locationName, StringComparison.OrdinalIgnoreCase)
			&& !string.Equals(here.Name, locationName, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		NPC? npc = null;
		var chars = here.characters;
		for (int i = 0; i < chars.Count; i++)
		{
			NPC candidate = chars[i];
			if (candidate != null && !candidate.IsInvisible && (string.Equals(candidate.Name, npcName, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(Who(candidate), npcName, StringComparison.OrdinalIgnoreCase)))
			{
				npc = candidate;
				break;
			}
		}
		if (npc == null)
		{
			return false;
		}
		Show(npc, text, durationMs, broadcast: false);
		return true;
	}

	/// <summary>心里话（宠物的内心独白）。</summary>
	public static void ShowThought(NPC npc, string text, int durationMs)
	{
		Show(npc, text, durationMs, broadcast: false);
		if (Active.Count > 0 && ReferenceEquals(Active[Active.Count - 1].Npc, npc))
		{
			Active[Active.Count - 1].Thought = true;
		}
	}

	/// <summary>立刻清掉指定 NPC 头顶的活动气泡。</summary>
	public static void Dismiss(NPC? npc)
	{
		if (npc == null)
		{
			return;
		}
		for (int i = Active.Count - 1; i >= 0; i--)
		{
			if (ReferenceEquals(Active[i].Npc, npc) || Active[i].Npc == npc)
			{
				Active.RemoveAt(i);
			}
		}
	}

	public static void Clear()
	{
		Active.Clear();
		Drawn.Clear();
		BusyLabelCache.Clear();
		ExtraAvoidRect = null;
		_drawnTick = -1;
	}

	/// <summary>新一帧开始前清空本帧避让池（也会在 <see cref="Place"/> 中按 <see cref="Game1.ticks"/> 自动重置）。</summary>
	public static void ResetFrame()
	{
		Drawn.Clear();
		_drawnTick = Game1.ticks;
	}

	private static bool IsStale(Said s) =>
		s.Npc == null
		|| s.Npc.currentLocation == null
		|| s.Npc.IsInvisible
		|| s.Npc.currentLocation.characters == null
		|| !s.Npc.currentLocation.characters.Contains(s.Npc);

	public static void Update(double elapsedMs)
	{
		if (Game1.paused || Game1.activeClickableMenu != null)
		{
			return;
		}
		for (int i = Active.Count - 1; i >= 0; i--)
		{
			Said s = Active[i];
			s.Elapsed += elapsedMs;
			if (s.Elapsed >= s.Duration || IsStale(s))
			{
				Active.RemoveAt(i);
			}
		}
	}

	public static void Draw(SpriteBatch b)
	{
		ResetFrame();
		if (Game1.activeClickableMenu is AISV.UI.Dialogue.InteractChoiceMenu)
		{
			return;
		}
		for (int i = Active.Count - 1; i >= 0; i--)
		{
			if (IsStale(Active[i]))
			{
				Active.RemoveAt(i);
			}
		}
		for (int i = 0; i < Active.Count; i++)
		{
			Said s = Active[i];
			if (s.Npc.currentLocation != Game1.currentLocation || s.Npc.IsInvisible)
			{
				continue;
			}
			float alpha = (float)Math.Clamp(Math.Min(s.Elapsed / 150.0, (s.Duration - s.Elapsed) / 250.0), 0, 1);
			if (s.Thought)
			{
				DrawThought(b, Head(s.Npc), Display(Who(s.Npc)), s.Text, alpha);
				continue;
			}
			DrawBubble(b, Head(s.Npc), Display(Who(s.Npc)), s.Text, mine: false, alpha);
		}
		DrawBusyTalkBubbles(b);
	}

	private static bool HasActiveBubble(NPC npc)
	{
		for (int i = 0; i < Active.Count; i++)
		{
			if (ReferenceEquals(Active[i].Npc, npc))
			{
				return true;
			}
		}
		return false;
	}

	private static void DrawBusyTalkBubbles(SpriteBatch b)
	{
		if (Game1.eventUp || Game1.currentLocation == null || !(ShowMultiplayerBusyBubble?.Invoke() ?? true))
		{
			return;
		}
		int vw = Game1.uiViewport.Width;
		int vh = Game1.uiViewport.Height;
		if (vw <= 0 || vh <= 0)
		{
			return;
		}
		long localId = Game1.player?.UniqueMultiplayerID ?? 0;
		var chars = Game1.currentLocation.characters;
		for (int i = 0; i < chars.Count; i++)
		{
			NPC npc = chars[i];
			if (npc == null || npc.IsInvisible || HasActiveBubble(npc))
			{
				continue;
			}
			if (!npc.modData.TryGetValue("AIStardewValley/BusyTalk", out string? raw) || string.IsNullOrWhiteSpace(raw))
			{
				continue;
			}
			int sep = raw.IndexOf('|');
			if (sep <= 0 || !long.TryParse(raw.AsSpan(0, sep), out long farmerId) || farmerId == localId)
			{
				continue;
			}
			Vector2 anchor = Head(npc);
			if (anchor.X < -160 || anchor.X > vw + 160 || anchor.Y < -120 || anchor.Y > vh + 120)
			{
				continue;
			}
			string label = GetBusyLabel(raw, sep, vw);
			DrawBusyPill(b, anchor, label, vw);
		}
	}

	private static string GetBusyLabel(string raw, int sep, int vw)
	{
		int maxW = Math.Min(Width - 36, Math.Max(100, vw - 64));
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (BusyLabelCache.TryGetValue(raw, out var cached) && cached.Lang == lang && cached.MaxW == maxW)
		{
			return cached.Text;
		}
		if (BusyLabelCache.Count >= 32)
		{
			BusyLabelCache.Clear();
		}
		string farmerName = raw.Substring(sep + 1).Trim();
		if (farmerName.Length == 0)
		{
			farmerName = AISV.Core.Text.Tr.Get("bubble.someone", "他人");
		}
		string full = AISV.Core.Text.Tr.Get("bubble.busyTalk", "与 {{farmer}} 交谈中…", ("farmer", farmerName));
		string truncated = AISV.Core.Text.Glyphs.Fix(Hearth.Truncate(full, maxW, 0.78f));
		BusyLabelCache[raw] = (lang, maxW, truncated);
		return truncated;
	}

	private static void DrawBusyPill(SpriteBatch b, Vector2 anchor, string text, int vw)
	{
		Vector2 size = Hearth.Measure(text, 0.78f);
		int w = Math.Min(Math.Max(80, vw - Margin * 2), (int)Math.Ceiling(size.X) + 40);
		int h = (int)Math.Ceiling(size.Y) + 14;
		Rectangle r = Place(anchor, w, h, tailOffset: 12);
		Hearth.CastShadow(b, r, 10, 3);
		Hearth.Bordered(b, r, Hearth.Slip, Hearth.Amber, 10, 2);
		int bx = r.X + 10;
		int by = r.Center.Y - 4;
		Hearth.Fill(b, new Rectangle(bx + 1, by, 8, 7), Hearth.Leaf);
		Hearth.Fill(b, new Rectangle(bx, by + 1, 10, 5), Hearth.Leaf);
		Hearth.Fill(b, new Rectangle(bx + 2, by + 7, 3, 2), Hearth.Leaf);
		Hearth.Fill(b, new Rectangle(bx + 3, by + 2, 3, 3), Hearth.LeafPale);
		Hearth.Ink(b, text, new Vector2(r.X + 26, r.Y + 7), Hearth.QuillSoft, 0.78f);
	}

	/// <summary>
	/// 放一个头顶气泡（UI 坐标）：避让右上角时钟/金币 HUD 与本帧已画过的气泡，并登记到本帧共享避让池。
	/// 供 <see cref="HeadBubbles"/> 自身与地图群聊共用，按 <see cref="Game1.ticks"/> 自动重置。
	/// </summary>
	public static Rectangle Place(Vector2 anchor, int width, int height, int tailOffset = 14)
	{
		if (_drawnTick != Game1.ticks)
		{
			Drawn.Clear();
			_drawnTick = Game1.ticks;
		}
		int tailPad = Math.Max(0, tailOffset);
		int vertGap = Math.Max(Gap, tailPad + 6);
		int vw = Math.Max(1, Game1.uiViewport.Width);
		int vh = Math.Max(1, Game1.uiViewport.Height);
		int maxX = Math.Max(Margin, vw - width - Margin);
		int maxY = Math.Max(Margin, vh - height - Margin);
		Rectangle r = new Rectangle(
			Math.Clamp((int)anchor.X - width / 2, Margin, maxX),
			Math.Clamp((int)anchor.Y - height - tailOffset, Margin, maxY),
			width,
			height);
		Rectangle hud = Game1.displayHUD
			? new Rectangle(Math.Max(0, vw - HudWidth), 0, Math.Min(HudWidth, vw), HudHeight)
			: Rectangle.Empty;
		if (!hud.IsEmpty && r.Intersects(hud))
		{
			r = ShiftOutOfHud(r, hud, tailPad, maxX, maxY);
		}
		Rectangle avoid = ExtraAvoidRect?.Invoke() ?? Rectangle.Empty;
		if (!avoid.IsEmpty && r.Intersects(avoid))
		{
			int belowY = avoid.Bottom + Gap;
			if (belowY <= maxY)
			{
				r = new Rectangle(r.X, belowY, width, height);
				if (!hud.IsEmpty && r.Intersects(hud))
				{
					r = ShiftOutOfHud(r, hud, tailPad, maxX, maxY);
				}
			}
		}
		for (int iter = 0; iter < MaxLayoutIterations; iter++)
		{
			if (!OverlapsAny(r, tailPad, out PlacedBubble hit))
			{
				break;
			}
			int upY = hit.Rect.Y - height - vertGap;
			if (upY >= Margin)
			{
				Rectangle up = new Rectangle(r.X, upY, width, height);
				if ((hud.IsEmpty || !up.Intersects(hud)) && (avoid.IsEmpty || !up.Intersects(avoid)))
				{
					r = up;
					continue;
				}
				int leftHudX = hud.X - width - Gap;
				if (!hud.IsEmpty && leftHudX >= Margin)
				{
					Rectangle leftUp = new Rectangle(leftHudX, upY, width, height);
					if (avoid.IsEmpty || !leftUp.Intersects(avoid))
					{
						r = leftUp;
						continue;
					}
				}
			}
			int downY = hit.Rect.Bottom + Math.Max(Gap, hit.TailPad + 6);
			if (downY <= maxY)
			{
				Rectangle down = new Rectangle(r.X, downY, width, height);
				if ((hud.IsEmpty || !down.Intersects(hud)) && (avoid.IsEmpty || !down.Intersects(avoid)) && !OverlapsAny(down, tailPad, out _))
				{
					r = down;
					continue;
				}
			}
			int leftX = hit.Rect.X - width - Gap;
			int rightX = hit.Rect.Right + Gap;
			bool canLeft = leftX >= Margin;
			bool canRight = rightX <= maxX;
			Rectangle? side = null;
			if (canLeft && canRight)
			{
				Rectangle rl = new Rectangle(leftX, r.Y, width, height);
				Rectangle rr = new Rectangle(rightX, r.Y, width, height);
				bool lClear = (hud.IsEmpty || !rl.Intersects(hud)) && (avoid.IsEmpty || !rl.Intersects(avoid)) && !OverlapsAny(rl, tailPad, out _);
				bool rClear = (hud.IsEmpty || !rr.Intersects(hud)) && (avoid.IsEmpty || !rr.Intersects(avoid)) && !OverlapsAny(rr, tailPad, out _);
				if (lClear && !rClear)
				{
					side = rl;
				}
				else if (rClear && !lClear)
				{
					side = rr;
				}
				else
				{
					side = Math.Abs(rl.Center.X - anchor.X) <= Math.Abs(rr.Center.X - anchor.X) ? rl : rr;
				}
			}
			else if (canLeft)
			{
				side = new Rectangle(leftX, r.Y, width, height);
			}
			else if (canRight)
			{
				side = new Rectangle(rightX, r.Y, width, height);
			}
			if (side.HasValue && (hud.IsEmpty || !side.Value.Intersects(hud)) && (avoid.IsEmpty || !side.Value.Intersects(avoid)))
			{
				r = side.Value;
				continue;
			}
			if (downY <= maxY)
			{
				r = new Rectangle(r.X, downY, width, height);
				if (!hud.IsEmpty && r.Intersects(hud))
				{
					r = ShiftOutOfHud(r, hud, tailPad, maxX, maxY);
				}
				if (!avoid.IsEmpty && r.Intersects(avoid))
				{
					int belowY = avoid.Bottom + Gap;
					if (belowY <= maxY)
					{
						r = new Rectangle(r.X, belowY, width, height);
					}
				}
			}
			else
			{
				break;
			}
		}
		r = new Rectangle(Math.Clamp(r.X, Margin, maxX), Math.Clamp(r.Y, Margin, maxY), width, height);
		if (!avoid.IsEmpty && r.Intersects(avoid))
		{
			int belowY = avoid.Bottom + Gap;
			if (belowY <= maxY)
			{
				r = new Rectangle(r.X, belowY, width, height);
			}
		}
		Drawn.Add(new PlacedBubble(r, tailPad));
		return r;
	}

	private static Rectangle ShiftOutOfHud(Rectangle r, Rectangle hud, int tailPad, int maxX, int maxY)
	{
		int leftX = hud.X - r.Width - Gap;
		if (leftX >= Margin)
		{
			Rectangle left = new Rectangle(leftX, r.Y, r.Width, r.Height);
			if (!OverlapsAny(left, tailPad, out _))
			{
				return left;
			}
		}
		if (HudClearY <= maxY)
		{
			Rectangle down = new Rectangle(r.X, HudClearY, r.Width, r.Height);
			if (!OverlapsAny(down, tailPad, out _))
			{
				return down;
			}
		}
		if (leftX >= Margin)
		{
			return new Rectangle(leftX, r.Y, r.Width, r.Height);
		}
		if (HudClearY <= maxY)
		{
			return new Rectangle(r.X, HudClearY, r.Width, r.Height);
		}
		return new Rectangle(Math.Clamp(r.X, Margin, maxX), Math.Clamp(r.Y, Margin, maxY), r.Width, r.Height);
	}

	private static bool OverlapsAny(Rectangle r, int tailPad, out PlacedBubble hit)
	{
		Rectangle footprint = new Rectangle(r.X, r.Y, r.Width, r.Height + tailPad + Gap);
		for (int i = 0; i < Drawn.Count; i++)
		{
			PlacedBubble other = Drawn[i];
			if (footprint.Intersects(other.Footprint))
			{
				hit = other;
				return true;
			}
		}
		hit = default;
		return false;
	}

	/// <summary>单遍折行并兜底拆开超宽无空格长词（如德/俄语合成词），杜绝 CJK 二次折行产生单字孤行。</summary>
	private static string WrapClamped(string text, int maxWidth)
	{
		string normalized = AISV.Core.Text.Glyphs.Fix(text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
		int limit = Math.Max(40, maxWidth);
		if (normalized.IndexOf('\n') < 0 && Game1.smallFont.MeasureString(normalized).X <= limit)
		{
			return normalized;
		}
		StringBuilder sb = new StringBuilder(normalized.Length + 8);
		int start = 0;
		while (start <= normalized.Length)
		{
			int nl = normalized.IndexOf('\n', start);
			int end = nl < 0 ? normalized.Length : nl;
			if (sb.Length > 0)
			{
				sb.Append('\n');
			}
			AppendClampedLine(sb, normalized, start, end - start, limit);
			if (nl < 0)
			{
				break;
			}
			start = nl + 1;
		}
		return sb.ToString();
	}

	private static void AppendClampedLine(StringBuilder sb, string source, int offset, int length, int limit)
	{
		if (length <= 0)
		{
			return;
		}
		string line = source.Substring(offset, length);
		if (Game1.smallFont.MeasureString(line).X <= limit)
		{
			sb.Append(line);
			return;
		}
		int pos = 0;
		bool first = true;
		while (pos < line.Length)
		{
			if (!first)
			{
				sb.Append('\n');
			}
			first = false;
			int rem = line.Length - pos;
			if (Game1.smallFont.MeasureString(line.Substring(pos, rem)).X <= limit)
			{
				sb.Append(line, pos, rem);
				break;
			}
			int lo = 1;
			int hi = rem;
			while (lo < hi)
			{
				int mid = (lo + hi + 1) / 2;
				if (Game1.smallFont.MeasureString(line.Substring(pos, mid)).X <= limit)
				{
					lo = mid;
				}
				else
				{
					hi = mid - 1;
				}
			}
			if (lo > 1 && pos + lo < line.Length && char.IsHighSurrogate(line[pos + lo - 1]))
			{
				lo--;
			}
			// 若在空格分界后不久，优先退回空格断词（避免英语/德语单词被拦腰截断）
			if (pos + lo < line.Length && line[pos + lo] != ' ')
			{
				int lastSpace = line.LastIndexOf(' ', pos + lo - 1, lo);
				if (lastSpace > pos)
				{
					lo = lastSpace - pos;
				}
			}
			// 避头标点（CJK/西文句读不可单独落在新行行首，避免孤立句号等）
			if (lo > 1 && pos + lo < line.Length && IsForbiddenLineStart(line[pos + lo]))
			{
				int probe = lo;
				int minLo = Math.Max(1, lo - 3);
				while (probe > minLo && IsForbiddenLineStart(line[pos + probe]))
				{
					probe--;
				}
				if (!IsForbiddenLineStart(line[pos + probe]))
				{
					lo = probe;
					if (lo > 1 && char.IsHighSurrogate(line[pos + lo - 1]))
					{
						lo--;
					}
				}
			}
			sb.Append(line, pos, lo);
			pos += lo;
			while (pos < line.Length && line[pos] == ' ')
			{
				pos++;
			}
		}
	}

	private static bool IsForbiddenLineStart(char c) =>
		"。，！？、：；…”’）》」』】.,!?;:)]}".IndexOf(c) >= 0;

	/// <summary>气泡尾巴指向的位置（UI 坐标）；npc 为空时是农夫头顶。</summary>
	public static Vector2 Head(NPC? npc)
	{
		Vector2 world;
		if (npc is StardewValley.Characters.Pet)
		{
			// 宠物贴图 32 高但身子矮：平时气泡挨着头顶，有头顶表情框（如 !）时抬高避让。
			Point p = npc.StandingPixel;
			world = new Vector2(p.X, p.Y - (npc.IsEmoting ? 136 : 76));
		}
		else if (npc != null)
		{
			Point p = npc.StandingPixel;
			world = new Vector2(p.X, p.Y - (npc.Sprite?.SpriteHeight ?? 32) * 4 * npc.Scale + 20);
		}
		else
		{
			Point p = Game1.player.StandingPixel;
			world = new Vector2(p.X, p.Y - 112);
		}
		return Utility.ModifyCoordinatesForUIScale(Game1.GlobalToLocal(Game1.viewport, world));
	}

	/// <summary>思考泡：浅灰底、括号里的字、两三个小圆点当尾巴。</summary>
	public static Rectangle DrawThought(SpriteBatch b, Vector2 anchor, string name, string text, float alpha)
	{
		if (alpha <= 0.01f || string.IsNullOrWhiteSpace(text))
		{
			return Rectangle.Empty;
		}
		int maxTextW = Math.Min(Width - 40, Math.Max(80, Game1.uiViewport.Width - 48));
		string wrapped = WrapClamped("（" + text.Trim() + "）", maxTextW);
		string label = name.Length > 0 ? Hearth.Truncate(name, maxTextW, 0.65f) : "";
		Vector2 size = Hearth.Measure(wrapped, 0.9f);
		int nameH = label.Length > 0 ? 22 : 0;
		float nameW = label.Length > 0 ? Hearth.Width(label, 0.65f) : 0;
		int w = Math.Min(Math.Max(64, Game1.uiViewport.Width - Margin * 2), (int)Math.Ceiling(Math.Max(size.X, nameW)) + 32);
		int h = (int)Math.Ceiling(size.Y) + 18 + nameH;
		Rectangle r = Place(anchor, w, h, tailOffset: 34);
		Color fill = Hearth.Parchment;
		Color border = Hearth.Seam;
		Hearth.Bordered(b, r, fill * alpha, border * alpha, 18);
		int cx = Math.Clamp((int)anchor.X, r.X + 16, r.Right - 16);
		Hearth.Bordered(b, new Rectangle(cx - 7, r.Bottom + 4, 14, 12), fill * alpha, border * alpha, 6);
		Hearth.Bordered(b, new Rectangle(cx - 4, r.Bottom + 20, 8, 8), fill * alpha, border * alpha, 4);
		if (label.Length > 0)
		{
			Hearth.Ink(b, label, new Vector2(r.X + 16, r.Y + 7), Hearth.QuillPale * alpha, 0.65f);
		}
		Hearth.Ink(b, wrapped, new Vector2(r.X + 16, r.Y + 9 + nameH), Hearth.QuillSoft * alpha, 0.9f);
		return r;
	}

	public static Rectangle DrawBubble(SpriteBatch b, Vector2 anchor, string name, string text, bool mine, float alpha)
	{
		if (alpha <= 0.01f || string.IsNullOrWhiteSpace(text))
		{
			return Rectangle.Empty;
		}
		int maxTextW = Math.Min(Width, Math.Max(80, Game1.uiViewport.Width - 48));
		string wrapped = WrapClamped(text, maxTextW);
		string label = name.Length > 0 ? Hearth.Truncate(name, maxTextW, 0.7f) : "";
		Vector2 size = Game1.smallFont.MeasureString(wrapped);
		int nameH = label.Length > 0 ? 24 : 0;
		float nameW = label.Length > 0 ? Hearth.Width(label, 0.7f) : 0;
		int w = Math.Min(Math.Max(64, Game1.uiViewport.Width - Margin * 2), (int)Math.Ceiling(Math.Max(size.X, nameW)) + 32);
		int h = (int)Math.Ceiling(size.Y) + 20 + nameH;
		Rectangle r = Place(anchor, w, h, tailOffset: 14);
		Color fill = mine ? Hearth.LeafPale : Hearth.Slip;
		Color border = mine ? Hearth.Leaf : Hearth.SlipEdge;
		Hearth.CastShadow(b, r, 12, 4);
		Hearth.Bordered(b, r, fill * alpha, border * alpha, 12);
		int tx = Math.Clamp((int)anchor.X, r.X + 16, r.Right - 16);
		for (int i = 0; i < 4; i++)
		{
			int half = 8 - i * 2;
			Hearth.Fill(b, new Rectangle(tx - half - 2, r.Bottom - 2 + i * 3, (half + 2) * 2, 3), border * alpha);
			Hearth.Fill(b, new Rectangle(tx - half, r.Bottom - 2 + i * 3, half * 2, 3), fill * alpha);
		}
		if (label.Length > 0)
		{
			Hearth.Ink(b, label, new Vector2(r.X + 16, r.Y + 8), Hearth.LeafDeep * alpha, 0.7f);
		}
		Hearth.Ink(b, wrapped, new Vector2(r.X + 16, r.Y + 10 + nameH), Hearth.Quill * alpha);
		return r;
	}
}
