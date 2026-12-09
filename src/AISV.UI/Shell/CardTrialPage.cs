using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Persona;
using AISV.Core.Text;
using AISV.UI.Dialogue;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;

namespace AISV.UI.Shell;

/// <summary>角色卡试聊：用还没保存的设定和村民说几句，听听像不像；说过的话不进记忆，也不加好感。</summary>
internal sealed class CardTrialPage : ShellPage
{
	private sealed record TrialLine(bool Mine, string Text, string? SceneTag, bool Failed);

	private sealed record BubbleLayout(bool Mine, string RawText, string? SceneTag, bool Failed, List<string> Lines, int Bw, int BubbleH, bool CanFitSide, int Height);

	private sealed record StressProbe(string Label, string Prompt);

	private readonly string _npc;

	private readonly CharacterCard _draft;

	private readonly FieldSet _fields = new FieldSet();

	private readonly TextArea _input;

	private readonly Scroller _scroll = new Scroller();

	private readonly List<TrialLine> _lines = new List<TrialLine>();

	private readonly List<BubbleLayout> _cachedBubbles = new List<BubbleLayout>();

	private int _cachedCount = -1;

	private int _cachedChatW;

	private bool _cachedWaiting;

	private LocalizedContentManager.LanguageCode _cachedBubbleLang = (LocalizedContentManager.LanguageCode)(-1);

	private LocalizedContentManager.LanguageCode _cachedLang = (LocalizedContentManager.LanguageCode)(-1);

	private StressProbe[]? _cachedProbes;

	private string _probeHeader = "";

	private string _pinText = "";

	private string _pinnedText = "";

	private string _waitStr = "";

	private int _pinBtnW;

	private string _notice = "";

	private int _noticeUntil;

	private bool _stickToBottom = true;

	private bool _waiting;

	private Rectangle _chatView;

	public CardTrialPage(ShellContext ctx, string npc, CharacterCard draft) : base(ctx)
	{
		_npc = npc;
		_draft = draft;
		_draft.Examples ??= new List<string>();
		_input = _fields.Add(200, Tr.Get("card.trialPlaceholder", "想对TA说什么……"), singleLine: true);
		_fields.Focus(_input);
	}

	public override string Title => Tr.Get("card.trialTitle", "试聊：{{name}}", ("name", _draft.DisplayName.Length > 0 ? _draft.DisplayName : Ctx.Display(_npc)));

	public override bool CapturesKeys => _fields.Typing;

	public override void Closed() => _fields.BlurAll();

	public override void Scroll(int direction)
	{
		if (direction > 0)
		{
			_stickToBottom = false;
		}
		_scroll.Wheel(direction);
	}

	public override bool KeyPress(Keys key)
	{
		if (key == Keys.Enter && _fields.Typing)
		{
			Send();
			return true;
		}
		if (_fields.KeyPress(key))
		{
			return true;
		}
		if (_scroll.PageKeys(key, Math.Max(120, _chatView.Height - 60)))
		{
			if (key is Keys.Up or Keys.PageUp)
			{
				_stickToBottom = false;
			}
			return true;
		}
		return false;
	}

	private void Send()
	{
		string text = _input.Text.Trim();
		if (text.Length == 0)
		{
			return;
		}
		_input.Text = "";
		SendText(text, null);
	}

	private void SendText(string text, string? sceneTag)
	{
		if (text.Length == 0 || _waiting || Ctx.TryChat == null || Ctx.Ai?.AskLoginIfNeeded(playerAsked: true) == true)
		{
			return;
		}
		_lines.Add(new TrialLine(true, text, sceneTag, false));
		_stickToBottom = true;
		_waiting = true;
		Game1.playSound("smallSelect");
		Ctx.TryChat(_npc, _draft, text, said =>
		{
			_waiting = false;
			bool failed = string.IsNullOrWhiteSpace(said);
			_lines.Add(new TrialLine(false, failed ? Tr.Get("card.trialFailed", "（AI 没回话，换句话再试试。）") : said!, sceneTag, failed));
			_stickToBottom = true;
		});
	}

	private void EnsureLocalizedCache()
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		if (_cachedProbes != null && _cachedLang == lang)
		{
			return;
		}
		_cachedLang = lang;
		_cachedProbes = new[]
		{
			new StressProbe(Tr.Get("card.probe.gift", "惊喜送礼"), Tr.Get("card.probe.giftLine", "刚好路过看到这个很适合你的小礼物，特意带给你！")),
			new StressProbe(Tr.Get("card.probe.offend", "冒犯顶撞"), Tr.Get("card.probe.offendLine", "说实话，我觉得你刚才那样子真的很让人无语。")),
			new StressProbe(Tr.Get("card.probe.rain", "雨夜倾诉"), Tr.Get("card.probe.rainLine", "忙了一整天却觉得心里空落落的，总觉得没人懂。")),
			new StressProbe(Tr.Get("card.probe.jealous", "吃醋试探"), Tr.Get("card.probe.jealousLine", "我今天看见你和别人有说有笑的，聊得很开心嘛？")),
			new StressProbe(Tr.Get("card.probe.urgent", "紧急求助"), Tr.Get("card.probe.urgentLine", "不好了！我刚才差点在矿里出事，现在急需有人搭把手！")),
			new StressProbe(Tr.Get("card.probe.absurd", "荒诞玩笑"), Tr.Get("card.probe.absurdLine", "如果明天整个鹈鹕镇都变成奶酪做的，你打算先啃哪一栋？"))
		};
		_probeHeader = Tr.Get("card.probe.title", "6 场景情绪压测：");
		_pinText = Tr.Get("card.trialPin", "钉为例句");
		_pinnedText = Tr.Get("card.trialPinned", "已钉选");
		_waitStr = Tr.Get("card.trialWaiting", "……");
		_pinBtnW = Math.Max((int)Hearth.Width(_pinText, 0.68f), (int)Hearth.Width(_pinnedText, 0.68f)) + 18;
	}

	private StressProbe[] Probes()
	{
		EnsureLocalizedCache();
		return _cachedProbes!;
	}

	public override void Draw(SpriteBatch b, Rectangle area, Hits hits)
	{
		_fields.Update();
		int w = Math.Min(920, area.Width - 36);
		int x = area.Center.X - w / 2;
		int noteH = Math.Max(44, Hearth.LineHeight(0.72f) + 14);
		Rectangle note = new Rectangle(x, area.Y + 12, w, noteH);
		Hearth.FillRounded(b, note, Hearth.AmberPale, 10);
		int noteTextY = note.Y + (note.Height - Hearth.LineHeight(0.72f)) / 2;
		Hearth.Ink(b, Hearth.Truncate(Tr.Get("card.trialNote", "用还没保存的设定试几句。这里说的话不会被记住，也不影响好感。"), w - 32, 0.72f), new Vector2(note.X + 16, noteTextY), Hearth.QuillSoft, 0.72f);

		int probeBottom = DrawProbeStrip(b, x, note.Bottom + 8, w, hits);
		Rectangle bar = new Rectangle(x, area.Bottom - 68, w, 56);
		Rectangle chat = new Rectangle(x, probeBottom + 14, w, Math.Max(140, bar.Y - probeBottom - 24));
		_chatView = chat;
		Hearth.CardSlip(b, chat);
		DrawChatBubbles(b, chat, hits);

		Rectangle field = new Rectangle(bar.X, bar.Y + 2, Math.Max(120, bar.Width - 134), 50);
		_input.Bounds = field;
		_input.Draw(b);
		hits.Add(field, () => _fields.Focus(_input));
		Rectangle send = new Rectangle(bar.Right - 122, bar.Y + 2, 122, 50);
		Hearth.PressPlate(b, send, Tr.Get("card.trialSend", "说"), primary: true, hover: Hearth.Hover(send), disabled: _waiting);
		hits.Add(send, Send);
		DrawLocalNotice(b, bar, w);
	}

	private int DrawProbeStrip(SpriteBatch b, int x, int y, int w, Hits hits)
	{
		StressProbe[] probes = Probes();
		string header = _probeHeader;
		int headerW = (int)Hearth.Width(header, 0.74f) + 10;
		bool inlineHeader = w >= 660;
		int px = inlineHeader ? x + headerW : x;
		int py = y;
		int pillH = Math.Max(36, Hearth.LineHeight(0.8f) + 10);
		const int gap = 8;
		if (inlineHeader)
		{
			Hearth.InkBold(b, header, new Vector2(x, y + (pillH - Hearth.LineHeight(0.74f)) / 2), Hearth.QuillSoft, 0.74f);
		}
		else
		{
			Hearth.InkBold(b, Hearth.Truncate(header, w, 0.74f), new Vector2(x, y), Hearth.QuillSoft, 0.74f);
			py += Hearth.LineHeight(0.74f) + 4;
		}
		for (int i = 0; i < probes.Length; i++)
		{
			StressProbe probe = probes[i];
			int pw = Math.Min(w, (int)Hearth.Width(probe.Label, 0.74f) + 24);
			if (px > x && px + pw > x + w)
			{
				px = x;
				py += pillH + 6;
			}
			Rectangle pill = new Rectangle(px, py, pw, pillH);
			bool hover = !_waiting && Hearth.Hover(pill);
			Hearth.Bordered(b, pill, _waiting ? Hearth.ParchmentDeep : hover ? Hearth.AmberPale : Hearth.Slip, hover ? Hearth.Amber : Hearth.SlipEdge, 8, 2);
			Hearth.InkMiddle(b, Hearth.Truncate(probe.Label, pill.Width - 12, 0.74f), pill, _waiting ? Hearth.QuillPale : Hearth.Quill, 0.74f);
			if (!_waiting)
			{
				StressProbe captured = probe;
				hits.Add(pill, () => SendText(captured.Prompt, captured.Label));
			}
			px = pill.Right + gap;
		}
		return py + pillH;
	}

	private void BuildBubbleLayout(int maxBubbleTextW, int chatWidth, int pinBtnH)
	{
		_cachedBubbles.Clear();
		int lh0 = Hearth.LineHeight(0.82f);
		int tagH = Hearth.LineHeight(0.68f) + 6;
		for (int i = 0; i < _lines.Count; i++)
		{
			TrialLine l = _lines[i];
			string clean = ShellText.Clean(l.Text);
			List<string> wrapped = Hearth.WrapLines(clean, maxBubbleTextW, 0.82f);
			if (wrapped.Count == 0)
			{
				wrapped.Add("");
			}
			int maxW = 0;
			for (int k = 0; k < wrapped.Count; k++)
			{
				int lw = (int)Hearth.Width(wrapped[k], 0.82f);
				if (lw > maxW)
				{
					maxW = lw;
				}
			}
			int lineTagH = !string.IsNullOrEmpty(l.SceneTag) ? tagH : 0;
			int bw = Math.Min(maxBubbleTextW + 32, Math.Max(maxW + 32, l.SceneTag != null ? (int)Hearth.Width(l.SceneTag, 0.68f) + 40 : 60));
			int bubbleH = lineTagH + wrapped.Count * lh0 + 22;
			bool canFitSide = l.Mine || l.Failed || (74 + bw + 8 + _pinBtnW <= chatWidth - 14);
			int totalH = bubbleH + (!l.Mine && !l.Failed && !canFitSide ? pinBtnH + 4 : 0);
			_cachedBubbles.Add(new BubbleLayout(l.Mine, clean, l.SceneTag, l.Failed, wrapped, bw, bubbleH, canFitSide, totalH));
		}
		if (_waiting)
		{
			int waitBw = Math.Min(maxBubbleTextW + 32, Math.Max((int)Hearth.Width(_waitStr, 0.82f) + 32, 60));
			int waitH = lh0 + 22;
			_cachedBubbles.Add(new BubbleLayout(false, _waitStr, null, true, new List<string> { _waitStr }, waitBw, waitH, true, waitH));
		}
	}

	private void DrawChatBubbles(SpriteBatch b, Rectangle chat, Hits hits)
	{
		EnsureLocalizedCache();
		int maxBubbleTextW = Math.Max(120, chat.Width * 56 / 100);
		int pinBtnH = Math.Max(30, Hearth.LineHeight(0.75f));
		if (_cachedCount != _lines.Count || _cachedChatW != chat.Width || _cachedWaiting != _waiting || _cachedBubbleLang != _cachedLang)
		{
			_cachedCount = _lines.Count;
			_cachedChatW = chat.Width;
			_cachedWaiting = _waiting;
			_cachedBubbleLang = _cachedLang;
			BuildBubbleLayout(maxBubbleTextW, chat.Width, pinBtnH);
		}

		Hearth.BeginClip(b, chat);
		int lh = Hearth.LineHeight(0.82f);
		int pinLh = Hearth.LineHeight(0.68f);
		int y = chat.Y + 16 - _scroll.Offset;
		string pinText = _pinText;
		string pinnedText = _pinnedText;
		int pinBtnW = _pinBtnW;
		for (int i = 0; i < _cachedBubbles.Count; i++)
		{
			BubbleLayout bubbleData = _cachedBubbles[i];
			bool mine = bubbleData.Mine;
			int bw = bubbleData.Bw;
			int bh = bubbleData.BubbleH;
			int itemH = bubbleData.Height;
			if (y + itemH >= chat.Y && y <= chat.Bottom)
			{
				Rectangle bubble = mine ? new Rectangle(chat.Right - 22 - bw, y, bw, bh) : new Rectangle(chat.X + 74, y, bw, bh);
				if (!mine)
				{
					Kit.Avatar(b, new Rectangle(chat.X + 16, y, 48, 48), Ctx, _npc);
				}
				Hearth.FillRounded(b, bubble, mine ? Hearth.LeafPale : Hearth.ParchmentDeep, 14);
				int ty = bubble.Y + 10;
				if (!string.IsNullOrEmpty(bubbleData.SceneTag))
				{
					Hearth.Tag(b, new Vector2(bubble.X + 12, ty - 2), bubbleData.SceneTag, mine ? Hearth.Leaf : Hearth.AmberPale, mine ? Color.White : Hearth.QuillSoft, 0.68f);
					ty += pinLh + 8;
				}
				for (int k = 0; k < bubbleData.Lines.Count; k++)
				{
					Hearth.Ink(b, bubbleData.Lines[k], new Vector2(bubble.X + 16, ty), Hearth.Quill, 0.82f);
					ty += lh;
				}
				if (!mine && !bubbleData.Failed)
				{
					bool isPinned = IsExamplePinned(bubbleData.RawText);
					Rectangle pinBtn;
					if (bubbleData.CanFitSide)
					{
						pinBtn = new Rectangle(bubble.Right + 8, Math.Max(bubble.Y, bubble.Bottom - pinBtnH), pinBtnW, pinBtnH);
					}
					else
					{
						int maxBtnW = Math.Min(pinBtnW, Math.Max(60, chat.Right - 14 - bubble.X));
						pinBtn = new Rectangle(Math.Max(bubble.X, bubble.Right - maxBtnW), bubble.Bottom + 4, maxBtnW, pinBtnH);
					}
					bool pinHover = Hearth.Hover(pinBtn, chat);
					Hearth.Bordered(b, pinBtn, isPinned ? Hearth.LeafPale : (pinHover ? Hearth.AmberPale : Hearth.Slip), isPinned ? Hearth.LeafDeep : Hearth.SlipEdge, bubbleData.CanFitSide ? 8 : 6, 2);
					Hearth.InkMiddle(b, Hearth.Truncate(isPinned ? pinnedText : pinText, pinBtn.Width - 10, 0.68f), pinBtn, isPinned ? Hearth.LeafDeep : Hearth.QuillSoft, 0.68f);
					string raw = bubbleData.RawText;
					hits.Add(pinBtn, () => ToggleExample(raw), chat);
				}
			}
			y += itemH + 14;
		}
		Hearth.EndClip(b);
		_scroll.Finish(b, chat, y + 2);
		if (_stickToBottom)
		{
			_scroll.By(int.MaxValue / 2);
		}
	}

	private bool IsExamplePinned(string text)
	{
		_draft.Examples ??= new List<string>();
		string clean = text.Trim();
		for (int i = 0; i < _draft.Examples.Count; i++)
		{
			if (string.Equals(_draft.Examples[i].Trim(), clean, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	private void ToggleExample(string text)
	{
		_draft.Examples ??= new List<string>();
		string clean = text.Trim();
		if (clean.Length == 0)
		{
			return;
		}
		for (int i = _draft.Examples.Count - 1; i >= 0; i--)
		{
			if (string.Equals(_draft.Examples[i].Trim(), clean, StringComparison.Ordinal))
			{
				_draft.Examples.RemoveAt(i);
				Game1.playSound("smallSelect");
				ShowNotice(Tr.Get("card.trialUnpinnedNotice", "已取消钉选例句"));
				return;
			}
		}
		if (_draft.Examples.Count >= 4)
		{
			Game1.playSound("cancel");
			ShowNotice(Tr.Get("card.trialPinFull", "最多钉选 4 条例句，回编辑页可先删掉一条"));
			return;
		}
		_draft.Examples.Add(clean);
		Game1.playSound("coin");
		ShowNotice(Tr.Get("card.trialPinnedNotice", "已钉为例句，回编辑页点保存生效"));
	}

	private void ShowNotice(string text)
	{
		_notice = ShellText.Clean(text);
		_noticeUntil = Game1.ticks + 240;
	}

	private void DrawLocalNotice(SpriteBatch b, Rectangle bar, int maxWidth)
	{
		if (_notice.Length == 0 || Game1.ticks >= _noticeUntil)
		{
			return;
		}
		string text = Hearth.Truncate(_notice, Math.Max(140, maxWidth - 44), 0.78f);
		int toastW = (int)Hearth.Width(text, 0.78f) + 36;
		int toastH = Math.Max(40, Hearth.LineHeight(0.78f) + 14);
		Rectangle toast = new Rectangle(bar.Right - toastW, bar.Y - toastH - 8, toastW, toastH);
		Hearth.Plate(b, toast, Hearth.AmberPale);
		Hearth.InkMiddle(b, text, toast, Hearth.Quill, 0.78f);
	}
}
