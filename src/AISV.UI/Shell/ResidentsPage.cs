using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AISV.Core.Dialogue;
using AISV.Core.Group;
using AISV.Core.Net;
using AISV.Core.Text;
using AISV.Game.Companions;
using AISV.Game.Group;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>
/// 居民群：顶栏是群名、人数、今天还能发几条和几位成员头像；中间是聊天记录（村民在左、你在右，换天插一条日期，有人在输入时底下提示）；
/// 底部是输入框和发送（回车发送，Shift+回车换行）。
/// </summary>
internal sealed class ResidentsPage : ShellPage
{
	private const int AvatarSize = 44;

	private readonly TextArea _box = new TextArea(ResidentsGroup.MaxPostChars) { Placeholder = Tr.Get("residents.placeholder", "在群里说点什么……回车发送") };

	private readonly Scroller _scroll = new Scroller();

	private IReadOnlyList<NPC> _members = Array.Empty<NPC>();

	private int _seenVersion = -1;

	private int _lastSeenMsgCount = -1;

	private ResidentsMessage? _lastSeenMsgRef;

	private int _lastSeenMsgTime;

	private string? _lastSeenMsgSpeaker;

	private string? _lastSeenMsgText;

	private bool _stick = true;

	private string _status = "";

	private bool _statusIsFailure;

	private bool _backspaceHeld;

	private double _backspaceMs;

	private int _offerVersion = -1;

	public ResidentsPage(ShellContext ctx) : base(ctx)
	{
	}

	private ResidentsService? Service => Ctx.Residents;

	private static int _drawnTick = -100;

	public static bool Viewing => Game1.ticks - _drawnTick <= 2 && Game1.activeClickableMenu is ShellMenu;

	public override bool CapturesKeys => _box.Selected;

	public override void Reload()
	{
		ResidentsService? s = Service;
		_members = s?.Members() ?? Array.Empty<NPC>();
		if (s != null && !s.LastPostFailed && _statusIsFailure)
		{
			_status = "";
			_statusIsFailure = false;
		}
	}

	public override void Closed()
	{
		_box.Blur();
	}

	public override bool KeyPress(Keys key)
	{
		if (!_box.Selected)
		{
			return _scroll.PageKeys(key, 300);
		}
		switch (key)
		{
		case Keys.Enter:
		{
			KeyboardState s = Keyboard.GetState();
			if (s.IsKeyDown(Keys.LeftShift) || s.IsKeyDown(Keys.RightShift))
			{
				_box.NewLine();
			}
			else
			{
				Send();
			}
			return true;
		}
		case Keys.Back:
			_box.DeleteChar();
			_backspaceHeld = true;
			_backspaceMs = 0;
			return true;
		case Keys.Escape:
			_box.Blur();
			return true;
		default:
			return false;
		}
	}

	public override void Scroll(int direction)
	{
		_scroll.Wheel(direction);
		_stick = _scroll.Offset >= _scroll.Max;
	}

	private void Send()
	{
		ResidentsService? service = Service;
		if (service == null)
		{
			return;
		}
		if (!service.IsRemoteLinked && Ctx.Ai?.AskLoginIfNeeded(playerAsked: true) == true)
		{
			return;
		}
		if (service.IsRemoteLinked)
		{
			string draft = _box.Text;
			ResidentsBlock remoteBlock = service.Send(draft, ack =>
			{
				if (ack.Accepted)
				{
					if (_box.Text == draft)
					{
						_box.Text = "";
					}
					_stick = true;
					_status = "";
					_statusIsFailure = false;
					Game1.playSound("coin");
					return;
				}
				if (string.IsNullOrEmpty(_box.Text))
				{
					_box.Text = draft;
				}
				_status = !string.IsNullOrWhiteSpace(ack.Reason) ? ack.Reason! : BlockText(ack.Block, service, ack.DailyLimit);
				_statusIsFailure = true;
				Game1.playSound("cancel");
			});
			if (remoteBlock == ResidentsBlock.None)
			{
				_status = Tr.Get("sync.syncing", "同步中 / 重试");
				_statusIsFailure = false;
				return;
			}
			_status = BlockText(remoteBlock, service);
			_statusIsFailure = false;
			Game1.playSound("cancel");
			return;
		}
		ResidentsBlock block = service.Send(_box.Text);
		if (block == ResidentsBlock.None)
		{
			_box.Text = "";
			_stick = true;
			_status = "";
			_statusIsFailure = false;
			Game1.playSound("coin");
			return;
		}
		_status = BlockText(block, service);
		_statusIsFailure = false;
		Game1.playSound("cancel");
	}

	private static string BlockText(ResidentsBlock block, ResidentsService service, int dailyLimitOverride = 0) => block switch
	{
		ResidentsBlock.Empty => Tr.Get("residents.empty", "先写点什么"),
		ResidentsBlock.TooLong => Tr.Get("residents.tooLong", "太长了，最多 {{max}} 个字", ("max", ResidentsGroup.MaxPostChars)),
		ResidentsBlock.Busy => Tr.Get("residents.busy", "等大家回完再发"),
		ResidentsBlock.NoPostsLeft => Tr.Get("residents.noPosts", "今天发了 {{count}} 条，明天再聊", ("count", dailyLimitOverride > 0 ? dailyLimitOverride : service.DailyLimit)),
		ResidentsBlock.AiOff => Tr.Get("residents.aiOff", "AI 现在用不了"),
		ResidentsBlock.TooFewMembers => Tr.Get("residents.fewMembers", "群里的人还太少，多认识几位村民吧"),
		_ => ""
	};

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_drawnTick = Game1.ticks;
		Service?.MarkRead();
		Tick(Game1.currentGameTime?.ElapsedGameTime.TotalMilliseconds ?? 16.7);
		ResidentsService? service = Service;
		Rectangle header = new Rectangle(area.X, area.Y, area.Width, 72);
		DrawHeader(b, header, service);
		int composeH = 28 + Hearth.LineHeight() * 2 + 44;
		Rectangle compose = new Rectangle(area.X, area.Bottom - composeH, area.Width, composeH);
		Rectangle list = new Rectangle(area.X + 12, header.Bottom + 4, area.Width - 24, compose.Y - header.Bottom - 8);
		DrawMessages(b, list, service, hits);
		DrawCompose(b, compose, hits, service);
	}

	private void Tick(double ms)
	{
		if (_box.Selected && Game1.keyboardDispatcher.Subscriber == null)
		{
			_box.Focus();
		}
		if (_backspaceHeld && Keyboard.GetState().IsKeyDown(Keys.Back) && _box.Selected)
		{
			_backspaceMs += ms;
			if (_backspaceMs >= 400)
			{
				_backspaceMs -= 50;
				_box.DeleteChar();
			}
		}
		else
		{
			_backspaceHeld = false;
		}
		if (Service is ResidentsService s)
		{
			IReadOnlyList<ResidentsMessage> msgs = s.Messages;
			int msgCount = msgs.Count;
			ResidentsMessage? lastMsg = msgCount > 0 ? msgs[msgCount - 1] : null;
			bool tailChanged = lastMsg != null
				&& !ReferenceEquals(lastMsg, _lastSeenMsgRef)
				&& (lastMsg.Time != _lastSeenMsgTime
					|| !string.Equals(lastMsg.Speaker, _lastSeenMsgSpeaker, StringComparison.Ordinal)
					|| !string.Equals(lastMsg.Text, _lastSeenMsgText, StringComparison.Ordinal));
			bool newMessageArrived = _lastSeenMsgCount >= 0
				&& (msgCount > _lastSeenMsgCount || (msgCount > 0 && msgCount == _lastSeenMsgCount && tailChanged));
			if (newMessageArrived)
			{
				_status = "";
				_statusIsFailure = false;
				_stick = true;
			}
			_lastSeenMsgCount = msgCount;
			_lastSeenMsgRef = lastMsg;
			_lastSeenMsgTime = lastMsg?.Time ?? 0;
			_lastSeenMsgSpeaker = lastMsg?.Speaker;
			_lastSeenMsgText = lastMsg?.Text;

			if (s.Version != _seenVersion)
			{
				_seenVersion = s.Version;
				_stick = true;
				if (_members.Count == 0 && s.Members() is { Count: > 0 } refreshed)
				{
					_members = refreshed;
				}
				if (s.LastPostFailed)
				{
					s.LastPostFailed = false;
					_status = Tr.Get("residents.noReply", "这次没人回，过会儿再试试");
					_statusIsFailure = true;
				}
				else if (_statusIsFailure && !string.IsNullOrEmpty(s.TypingSpeaker))
				{
					_status = "";
					_statusIsFailure = false;
				}
			}
		}
	}

	private static readonly Color InviteColor = new Color(232, 58, 36);

	private void DrawHeader(SpriteBatch b, Rectangle r, ResidentsService? service)
	{
		Hearth.Fill(b, r, Hearth.ParchmentDeep);
		Hearth.HLine(b, r.X, r.Bottom - 2, r.Width, Hearth.Seam);
		string title = Tr.Get("residents.title", "居民群");
		Hearth.InkBold(b, title, new Vector2(r.X + 20, r.Y + 12), Hearth.Quill, 1.05f);
		int titleW = (int)Hearth.Width(title, 1.05f);
		string invite = Tr.Get("residents.invite", "欢迎鹈鹕镇居民加入");
		Vector2 inviteSize = invite.Length == 0 ? Vector2.Zero : Hearth.Measure(invite, 0.9f);
		int inviteW = invite.Length == 0 ? 0 : (int)inviteSize.X + 24;
		if (inviteW > 0)
		{
			Rectangle chip = new Rectangle(r.X + 20 + titleW + 14, r.Y + 8, inviteW, (int)inviteSize.Y + 8);
			Hearth.FillRounded(b, chip, InviteColor, chip.Height / 2);
			Hearth.InkBold(b, invite, new Vector2(chip.X + 12, chip.Y + 4), Color.White, 0.9f);
		}
		string sub = service == null ? "" : Tr.Get("residents.sub", "{{count}} 位居民 · 今天还能发 {{left}} 条", ("count", _members.Count), ("left", service.PostsLeft));
		Hearth.Ink(b, sub, new Vector2(r.X + 20, r.Y + 44), Hearth.QuillPale, 0.72f);
		int slots = Math.Max(0, (r.Width - titleW - (inviteW > 0 ? inviteW + 14 : 0) - 120) / (AvatarSize + 6));
		slots = Math.Min(slots, 10);
		int x = r.Right - 16 - AvatarSize;
		int shown = Math.Min(_members.Count, slots);
		for (int i = 0; i < shown; i++)
		{
			Rectangle a = new Rectangle(x - i * (AvatarSize + 6), r.Y + 14, AvatarSize, AvatarSize);
			bool more = i == slots - 1 && _members.Count > slots;
			if (more)
			{
				Hearth.Glyph(b, a, Hearth.LeafPale, "+" + (_members.Count - slots + 1));
			}
			else
			{
				NPC npc = _members[i];
				Hearth.Cameo(b, a, npc, Ctx.Display(npc.Name));
			}
		}
	}

	private void DrawMessages(SpriteBatch b, Rectangle view, ResidentsService? service, Hits hits)
	{
		IReadOnlyList<ResidentsMessage> messages = service?.Messages ?? Array.Empty<ResidentsMessage>();
		int lh = Hearth.LineHeight();
		int bubbleMax = Math.Max(240, (int)(view.Width * 0.62f));
		int wrapMax = Math.Min(bubbleMax, Math.Max(140, view.Width - AvatarSize - 34));
		long localId = Game1.player?.UniqueMultiplayerID ?? 0;
		string localName = Game1.player?.Name ?? "";
		Hearth.BeginClip(b, view);
		int y = view.Y + 12 - _scroll.Offset;
		if (messages.Count == 0)
		{
			Hearth.InkMiddle(b, Tr.Get("residents.emptyThread", "群里还没人说话，打个招呼吧"), new Rectangle(view.X, view.Y + 40, view.Width, 40), Hearth.QuillPale, 0.85f);
		}
		string lastDay = "";
		for (int i = 0; i < messages.Count; i++)
		{
			ResidentsMessage m = messages[i];
			string day = $"{m.Year}-{m.Season}-{m.Day}";
			if (day != lastDay)
			{
				lastDay = day;
				string label = Tr.Get("residents.date", "第 {{year}} 年{{season}} {{day}} 日", ("year", m.Year), ("season", ShellText.Season(m.Season)), ("day", m.Day));
				int cw = Hearth.TagWidth(label, 0.7f);
				Hearth.Tag(b, new Vector2(view.Center.X - cw / 2, y), label, Hearth.Seam, Hearth.QuillSoft, 0.7f);
				y += 40;
			}
			string wrapped = WrapBubbleText(m.Text, Math.Max(40, wrapMax - 32));
			Vector2 size = Hearth.Measure(wrapped);
			int w = Math.Clamp((int)Math.Ceiling(size.X) + 32, 72, wrapMax);
			int h = CountLines(wrapped) * lh + 22;
			int badgeMaxW = Math.Max(48, view.Width - 68);
			if (m.IsPlayer)
			{
				bool isLocal = m.FarmerId != 0
					? m.FarmerId == localId
					: string.Equals(m.Speaker, localName, StringComparison.OrdinalIgnoreCase);
				(Color fill, Color accent, Color ink) = FarmerColors(m.FarmerId, m.Speaker);
				Farmer? farmer = m.FarmerId != 0 ? Game1.GetPlayer(m.FarmerId) : isLocal ? Game1.player : null;
				string speaker = string.IsNullOrWhiteSpace(m.Speaker) ? farmer?.Name ?? Tr.Get("residents.farmer", "农夫") : m.Speaker;
				string time = Clock(m.Time);
				string rawBadge = time.Length > 0 ? speaker + "  " + time : speaker;
				string badge = Hearth.Truncate(rawBadge, badgeMaxW, 0.68f);
				if (isLocal)
				{
					Rectangle avatar = new Rectangle(view.Right - 6 - AvatarSize, y, AvatarSize, AvatarSize);
					DrawFarmerCameo(b, avatar, farmer, accent, fill, speaker);
					float bw = Hearth.Width(badge, 0.68f);
					Hearth.Ink(b, badge, new Vector2(avatar.Left - 12 - bw, y - 2), ink, 0.68f);
					Rectangle r = new Rectangle(avatar.Left - 10 - w, y + 26, w, h);
					Hearth.Bordered(b, r, fill, accent, 12);
					Hearth.Ink(b, wrapped, new Vector2(r.X + 16, r.Y + 11), Hearth.Quill);
				}
				else
				{
					Rectangle avatar = new Rectangle(view.X + 6, y, AvatarSize, AvatarSize);
					DrawFarmerCameo(b, avatar, farmer, accent, fill, speaker);
					Hearth.Ink(b, badge, new Vector2(avatar.Right + 12, y - 2), ink, 0.68f);
					Rectangle r = new Rectangle(avatar.Right + 10, y + 26, w, h);
					Hearth.Bordered(b, r, fill, accent, 12);
					Hearth.Ink(b, wrapped, new Vector2(r.X + 16, r.Y + 11), Hearth.Quill);
				}
				y += h + 26 + 14;
			}
			else
			{
				NPC? npc = Game1.getCharacterFromName(m.Speaker);
				Rectangle avatar = new Rectangle(view.X + 6, y, AvatarSize, AvatarSize);
				Hearth.Cameo(b, avatar, npc, Ctx.Display(m.Speaker));
				string npcTime = Clock(m.Time);
				string npcBadge = Hearth.Truncate(npcTime.Length > 0 ? Ctx.Display(m.Speaker) + "  " + npcTime : Ctx.Display(m.Speaker), badgeMaxW, 0.68f);
				Hearth.Ink(b, npcBadge, new Vector2(avatar.Right + 12, y - 2), Hearth.QuillPale, 0.68f);
				Rectangle r = new Rectangle(avatar.Right + 10, y + 26, w, h);
				Hearth.Bordered(b, r, Hearth.Slip, Hearth.SlipEdge, 12);
				Hearth.Ink(b, wrapped, new Vector2(r.X + 16, r.Y + 11), Hearth.Quill);
				y += h + 26 + 14;
			}
		}
		if (service?.TypingSpeaker == null)
		{
			int offerVersion = Ctx.Offers?.Version ?? 0;
			if (offerVersion != _offerVersion)
			{
				_offerVersion = offerVersion;
				_stick = true;
			}
			int cardBottom = OfferCard.Draw(b, Ctx, OfferDesk.GroupChannel, view.X + AvatarSize + 16, y, bubbleMax, hits, view, said => _status = said);
			if (cardBottom > y)
			{
				y = cardBottom + 14;
			}
		}
		if (service?.TypingSpeaker is string typing)
		{
			string text = typing.Length == 0 ? Tr.Get("residents.thinking", "大家在看消息……") : Tr.Get("residents.typing", "{{name}}正在输入……", ("name", Ctx.Display(typing)));
			Hearth.Ink(b, text, new Vector2(view.X + 16, y), Hearth.QuillPale, 0.75f);
			y += 32;
		}
		Hearth.EndClip(b);
		int bottom = y + 8;
		_scroll.Finish(b, view, bottom);
		if (_stick)
		{
			_scroll.By(int.MaxValue / 2);
		}
	}

	private void DrawCompose(SpriteBatch b, Rectangle r, Hits hits, ResidentsService? service)
	{
		Hearth.HLine(b, r.X, r.Y, r.Width, Hearth.Seam);
		if (_status.Length > 0)
		{
			Hearth.Ink(b, _status, new Vector2(r.X + 20, r.Y + 8), Hearth.Rust, 0.72f);
		}
		const int bw = 112;
		Rectangle send = new Rectangle(r.Right - 20 - bw, r.Bottom - 16 - 48, bw, 48);
		_box.Bounds = new Rectangle(r.X + 20, r.Y + 34, send.X - 12 - (r.X + 20), r.Bottom - 16 - (r.Y + 34));
		_box.Draw(b);
		string count = _box.Text.Length + "/" + ResidentsGroup.MaxPostChars;
		Vector2 cs = Hearth.Measure(count, 0.7f);
		Hearth.Ink(b, count, new Vector2(_box.Bounds.Right - cs.X - 12, _box.Bounds.Bottom - cs.Y - 6), Hearth.QuillPale, 0.7f);
		bool canSend = service != null && (service.Check(_box.Text, _members.Count) == ResidentsBlock.None || (!service.IsRemoteLinked && Ctx.Ai?.NeedsLogin == true));
		Hearth.PressPlate(b, send, Tr.Get("reply.send", "发送"), primary: true, hover: Hearth.Hover(send), disabled: !canSend);
		hits.Add(_box.Bounds, () => _box.Focus());
		hits.Add(send, Send);
	}

	private static string Clock(int time) => time <= 0 ? "" : $"{time / 100 % 24:D2}:{time % 100:D2}";

	private static int CountLines(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return 1;
		}
		int count = 1;
		for (int i = 0; i < text.Length; i++)
		{
			if (text[i] == '\n')
			{
				count++;
			}
		}
		return count;
	}

	private static string WrapBubbleText(string? text, int maxWidth)
	{
		List<string> lines = Hearth.WrapLines(text ?? "", maxWidth);
		if (lines.Count == 0)
		{
			return "";
		}
		StringBuilder sb = new StringBuilder();
		for (int i = 0; i < lines.Count; i++)
		{
			string line = lines[i];
			if (Hearth.Width(line) <= maxWidth)
			{
				if (sb.Length > 0) sb.Append('\n');
				sb.Append(line);
				continue;
			}
			int start = 0;
			while (start < line.Length)
			{
				int end = start;
				while (end < line.Length)
				{
					int step = char.IsSurrogatePair(line, end) ? 2 : 1;
					int next = end + step;
					if (end > start && Hearth.Width(line.Substring(start, next - start)) > maxWidth)
					{
						break;
					}
					end = next;
				}
				if (sb.Length > 0) sb.Append('\n');
				sb.Append(line, start, end - start);
				start = end;
			}
		}
		return sb.ToString();
	}

	private static (Color Fill, Color Border, Color Ink) FarmerColors(long farmerId, string? speaker)
	{
		int slot = FarmerColorRules.ColorSlot(farmerId, speaker);
		return DiaryPage.FarmerPalette(slot);
	}

	private static string FirstGlyph(string? speaker)
	{
		if (string.IsNullOrWhiteSpace(speaker))
		{
			return "?";
		}
		string trimmed = speaker.Trim();
		int len = StringInfo.GetNextTextElementLength(trimmed);
		if (len > 0)
		{
			return trimmed.Substring(0, len);
		}
		return char.IsSurrogatePair(trimmed, 0) ? trimmed.Substring(0, 2) : trimmed.Substring(0, 1);
	}

	private static void DrawFarmerCameo(SpriteBatch b, Rectangle r, Farmer? farmer, Color accent, Color fill, string speaker)
	{
		Hearth.Bordered(b, Hearth.Inflate(r, 2), fill, accent, 8, 4);
		if (farmer?.FarmerRenderer != null)
		{
			try
			{
				Vector2 pos = new Vector2(r.X + (r.Width - 32) / 2f, r.Y + (r.Height - 32) / 2f);
				farmer.FarmerRenderer.drawMiniPortrat(b, pos, 1f, 2f, 2, farmer);
				return;
			}
			catch (Exception)
			{
			}
		}
		Hearth.Glyph(b, Hearth.Inflate(r, -2), accent, FirstGlyph(speaker));
	}
}
