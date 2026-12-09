using System;
using System.Collections.Generic;
using AISV.Core.Apps;
using AISV.Core.Text;
using AISV.UI.Dialogue;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Apps;

internal sealed partial class OutfitGuessPage
{
	private const int ProbeQuickFocusBase = 97150;
	private const int ProbeInputFocusId = 97160;
	private const int ProbeSendFocusId = 97161;
	private const int ProbeMaxChars = 64;

	private static readonly string[] ProbeQuickFocusNames = { "outfit_probe_0", "outfit_probe_1", "outfit_probe_2" };
	private static readonly string[] ProbeQuickKinds = { OutfitQuizRules.ProbeKindWhere, OutfitQuizRules.ProbeKindHabit, OutfitQuizRules.ProbeKindWhy };

	private sealed class CachedProbeTurn
	{
		public readonly List<string> QuestionLines = new(2);
		public readonly List<string> AnswerLines = new(4);
		public bool FromAi;
		public string TagText = "";
		public int TagW;
		public bool TagInline;
		public int BubbleH;
		public int TotalH;
	}

	private readonly FieldSet _probeFields = new();
	private readonly List<OutfitQuizProbeTurn> _probeTurns = new(OutfitQuizRules.MaxProbesPerQuestion);
	private readonly List<CachedProbeTurn> _cachedProbeTurns = new(OutfitQuizRules.MaxProbesPerQuestion);
	private readonly List<string> _cachedWaitingQuestionLines = new(2);
	private readonly List<string> _cachedWaitingLines = new(2);
	private readonly Action[] _quickProbeActions = new Action[3];
	private readonly string[] _quickProbeLabels = new string[3];
	private readonly Rectangle[] _quickPillRelRects = new Rectangle[3];
	private readonly int[] _quickPillRow = new int[3];
	private readonly Rectangle[] _drawnQuickRects = new Rectangle[3];
	private readonly bool[] _drawnQuickActive = new bool[3];
	private readonly ClickableComponent?[] _tmpQuickFocus = new ClickableComponent?[3];
	private readonly ClickableComponent?[] _tmpChoiceFocus = new ClickableComponent?[OutfitQuizRules.ChoicesPerQuestion];

	private TextArea _probeInput = null!;
	private TextBox? _padProbeBox;
	private Action _probeFocusInputAction = null!;
	private Action _probeSendAction = null!;
	private Action _probeBlurAction = null!;

	private bool _probeWaiting;
	private int _probeEpoch;
	private string _probeWaitingQuestion = "";

	// 套话面板多语布局缓存（仅在 _layoutDirty 时重算，稳态 Draw 零堆分配）
	private int _cachedProbeTurnCount;
	private int _probePanelH, _probePad, _probeHeaderH, _quickPillsTotalH, _probeRemainingTagW;
	private int _probeInputW, _probeInputH = 46, _probeSendBtnW = 96, _probeSendBtnH = 46, _probeInputRowH = 46;
	private int _cachedWaitingBoxH, _cachedWaitingTotalH;
	private bool _probeHeaderInline, _probeInputStacked;
	private string _probeHeadingText = "", _probeRecapHeadingText = "", _probeRemainingTag = "", _probeSendLabel = "";
	private Rectangle _drawnInputRect, _drawnSendRect;
	private bool _drawnInputActive, _drawnSendActive;

	private int RemainingProbes => Math.Max(0, OutfitQuizRules.MaxProbesPerQuestion - _probeTurns.Count);

	public override bool CapturesKeys => _phase == QuizPhase.Quiz && _picked == null && (_probeFields.Typing || _padProbeBox != null);

	private void InitProbe()
	{
		_probeInput = _probeFields.Add(ProbeMaxChars, Tr.Get("outfitQuiz.probe.placeholder", "或自己打字套句话（按回车发送）…"), singleLine: true);
		_probeFocusInputAction = FocusProbeInput;
		_probeSendAction = SubmitTypedProbe;
		_probeBlurAction = BlurProbeInput;
		for (int i = 0; i < _quickProbeActions.Length; i++)
		{
			int idx = i;
			_quickProbeActions[i] = () => TriggerQuickProbe(idx);
		}
	}

	private void UpdateProbeInputFrame()
	{
		if (_padProbeBox != null)
		{
			_probeInput.Text = _padProbeBox.Text ?? "";
			if (Game1.textEntry == null)
			{
				_padProbeBox.Selected = false;
				_padProbeBox = null;
				_probeFields.BlurAll();
			}
			return;
		}
		if (_phase == QuizPhase.Quiz && _picked == null)
		{
			if (RemainingProbes <= 0 && _probeFields.Typing) _probeFields.BlurAll();
			else _probeFields.Update();
		}
		else if (_probeFields.Typing)
		{
			_probeFields.BlurAll();
		}
	}

	private bool TryOpenGamepadProbeKeyboard(Buttons b)
	{
		if (b != Buttons.A || !Game1.options.gamepadControls || Game1.textEntry != null
			|| _closed || _phase != QuizPhase.Quiz || _picked != null || _probeWaiting || RemainingProbes <= 0)
		{
			return false;
		}

		ClickableComponent? snapped = (Host as IClickableMenu ?? Game1.activeClickableMenu)?.currentlySnappedComponent;
		bool onInput = snapped?.myID == ProbeInputFocusId
			|| (_drawnInputRect != Rectangle.Empty && _drawnInputRect.Contains(Game1.getMouseX(), Game1.getMouseY()));
		if (!onInput) return false;

		_probeFields.Focus(_probeInput);
		Texture2D? boxTex = null;
		try { boxTex = Game1.content?.Load<Texture2D>("LooseSprites\\textBox"); } catch { }
		Rectangle rect = _drawnInputRect != Rectangle.Empty ? _drawnInputRect : _probeInput.Bounds;
		TextBox tb = new(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = rect.X,
			Y = rect.Y,
			Width = Math.Clamp(rect.Width, 240, 640),
			Height = 48,
			textLimit = ProbeMaxChars,
			limitWidth = false,
			TitleText = _probeHeadingText,
			Text = _probeInput.Text
		};
		tb.OnEnterPressed += sender =>
		{
			if (_padProbeBox != tb) return;
			_padProbeBox = null;
			string entered = sender?.Text ?? tb.Text ?? "";
			if (sender != null) sender.Selected = false;
			tb.Selected = false;
			if (Game1.textEntry != null) Game1.closeTextEntry();
			if (_closed || _phase != QuizPhase.Quiz || _picked != null) return;
			_probeInput.Text = entered;
			if (!string.IsNullOrWhiteSpace(entered)) SubmitTypedProbe();
			else _probeFields.BlurAll();
		};
		_padProbeBox = tb;
		tb.Selected = true;
		Game1.showTextEntry(tb);
		return true;
	}

	private void CancelGamepadProbeKeyboard()
	{
		TextBox? box = _padProbeBox;
		_padProbeBox = null;
		if (box != null)
		{
			box.Selected = false;
			if (Game1.textEntry != null) Game1.closeTextEntry();
		}
	}

	private bool HandleProbeKeyPress(Keys key)
	{
		if (_phase != QuizPhase.Quiz || _picked != null) return false;
		if (_padProbeBox != null && Game1.textEntry != null) return true;
		if (key == Keys.Enter && _probeFields.Typing)
		{
			SubmitTypedProbe();
			return true;
		}
		if (key == Keys.Escape && _probeFields.Typing)
		{
			_probeFields.BlurAll();
			return true;
		}
		return _probeFields.KeyPress(key);
	}

	private void ResetQuestionProbeState(bool clearHistory)
	{
		CancelGamepadProbeKeyboard();
		if (clearHistory) _probeTurns.Clear();
		_probeWaiting = false;
		_probeWaitingQuestion = "";
		_probeEpoch++;
		if (_probeInput != null)
		{
			_probeInput.Text = "";
			_probeInput.Locked = false;
		}
		_probeFields.BlurAll();
	}

	private void OnQuestionAnsweredProbeState()
	{
		CancelGamepadProbeKeyboard();
		_probeWaiting = false;
		_probeWaitingQuestion = "";
		_probeEpoch++;
		if (_probeInput != null) _probeInput.Locked = false;
		_probeFields.BlurAll();
	}

	private void CloseProbeState()
	{
		CancelGamepadProbeKeyboard();
		_probeWaiting = false;
		_probeWaitingQuestion = "";
		_probeEpoch++;
		if (_probeInput != null) _probeInput.Locked = false;
		_probeFields.BlurAll();
	}

	private void FocusProbeInput()
	{
		if (_closed || _phase != QuizPhase.Quiz || _picked != null || _probeWaiting || RemainingProbes <= 0) return;
		bool already = _probeInput.Selected;
		_probeFields.Focus(_probeInput);
		if (!already) Game1.playSound("smallSelect");
	}

	private void BlurProbeInput() => _probeFields.BlurAll();

	private void TriggerQuickProbe(int index)
	{
		if (_closed || _phase != QuizPhase.Quiz || _picked != null || _probeWaiting || RemainingProbes <= 0) return;
		if (index < 0 || index >= ProbeQuickKinds.Length) return;
		_probeFields.BlurAll();
		SendProbe(GetQuickProbeQuestion(index), ProbeQuickKinds[index]);
	}

	private void SubmitTypedProbe()
	{
		if (_closed || _phase != QuizPhase.Quiz || _picked != null || _probeWaiting || RemainingProbes <= 0)
		{
			Game1.playSound("cancel");
			return;
		}
		string text = _probeInput.Text.Trim();
		if (text.Length == 0)
		{
			Game1.playSound("cancel");
			return;
		}
		_probeInput.Text = "";
		_probeFields.BlurAll();
		SendProbe(text, quickKind: null);
	}

	private void SendProbe(string questionText, string? quickKind)
	{
		if (_closed || _phase != QuizPhase.Quiz || _picked != null || _index < 0 || _index >= _round.Count) return;
		if (_probeWaiting || RemainingProbes <= 0) return;

		string cleanedQ = ShellText.Clean(questionText).Trim();
		if (cleanedQ.Length == 0) return;
		if (cleanedQ.Length > ProbeMaxChars) cleanedQ = cleanedQ.Substring(0, ProbeMaxChars);

		OutfitQuizQuestion q = _round[_index];
		int turnIndex = _probeTurns.Count;
		int epoch = ++_probeEpoch;

		if (Ctx.RequestOutfitQuizProbe == null)
		{
			OutfitQuizProbeReply offline = OutfitQuizRules.ResolveProbeReply(
				null, q.Subject, BuildProbeForbiddenTokens(q), q.IsBorrowedTrick, quickKind, cleanedQ, turnIndex);
			_probeTurns.Add(new OutfitQuizProbeTurn(cleanedQ, offline.Answer, offline.FromAi));
			if (RemainingProbes <= 0) _probeFields.BlurAll();
			Game1.playSound("smallSelect");
			_layoutDirty = true;
			return;
		}

		List<OutfitQuizProbeTurn> historySnapshot = new(_probeTurns);
		OutfitQuizProbeRequest req = new(q.Subject, q.Choices, q.IsBorrowedTrick, cleanedQ, quickKind, historySnapshot);

		_probeWaiting = true;
		_probeWaitingQuestion = cleanedQ;
		_probeInput.Locked = true;
		_layoutDirty = true;
		Game1.playSound("smallSelect");

		try
		{
			Ctx.RequestOutfitQuizProbe(req, reply =>
			{
				if (_closed || _probeEpoch != epoch) return;
				_probeWaiting = false;
				_probeWaitingQuestion = "";
				_probeInput.Locked = false;

				bool hasReply = reply != null && !string.IsNullOrWhiteSpace(reply.Answer);
				string answer = hasReply
					? ShellText.Clean(reply!.Answer).Trim()
					: OutfitQuizRules.ResolveProbeReply(
						null, q.Subject, BuildProbeForbiddenTokens(q), q.IsBorrowedTrick, quickKind, cleanedQ, turnIndex).Answer;
				bool fromAi = hasReply && reply!.Ok && reply.FromAi;

				_probeTurns.Add(new OutfitQuizProbeTurn(cleanedQ, answer, fromAi));
				if (RemainingProbes <= 0) _probeFields.BlurAll();
				Game1.playSound("shwip");
				_layoutDirty = true;
			});
		}
		catch (Exception ex)
		{
			Ctx.Log.Debug($"看衣猜人套话追问回调异常：{ex.Message}");
			if (_closed || _probeEpoch != epoch) return;
			_probeWaiting = false;
			_probeWaitingQuestion = "";
			_probeInput.Locked = false;
			OutfitQuizProbeReply fallback = OutfitQuizRules.ResolveProbeReply(
				null, q.Subject, BuildProbeForbiddenTokens(q), q.IsBorrowedTrick, quickKind, cleanedQ, turnIndex);
			_probeTurns.Add(new OutfitQuizProbeTurn(cleanedQ, fallback.Answer, fallback.FromAi));
			if (RemainingProbes <= 0) _probeFields.BlurAll();
			_layoutDirty = true;
		}
	}

	private List<string> BuildProbeForbiddenTokens(OutfitQuizQuestion q)
	{
		List<string> tokens = new(q.Choices.Count * 2);
		for (int i = 0; i < q.Choices.Count; i++)
		{
			string npc = q.Choices[i];
			if (string.IsNullOrWhiteSpace(npc)) continue;
			tokens.Add(npc);
			string display = Ctx.Display(npc);
			if (!string.IsNullOrWhiteSpace(display)) tokens.Add(display);
		}
		return tokens;
	}

	private static string GetQuickProbeLabel(int index) => index switch
	{
		0 => Tr.Get("outfitQuiz.probe.qWhereLabel", "问行踪"),
		1 => Tr.Get("outfitQuiz.probe.qHabitLabel", "问习惯"),
		_ => Tr.Get("outfitQuiz.probe.qWhyLabel", "问穿搭")
	};

	private static string GetQuickProbeQuestion(int index) => index switch
	{
		0 => Tr.Get("outfitQuiz.probe.qWhereText", "你今天主要在镇上哪个地方晃悠？"),
		1 => Tr.Get("outfitQuiz.probe.qHabitText", "平时空闲下来，你最常做点什么消遣？"),
		_ => Tr.Get("outfitQuiz.probe.qWhyText", "怎么突然想到换上今天这身行头啦？")
	};

	// ================= 套话区域缓存（仅在 _layoutDirty 时更新） =================

	private void CacheProbeSection(int contentW, bool compact)
	{
		bool answered = _picked != null;
		_probePad = compact ? 10 : 12;
		int innerW = Math.Max(140, contentW - _probePad * 2);

		_cachedWaitingQuestionLines.Clear();
		_cachedWaitingLines.Clear();

		if (answered && _probeTurns.Count == 0)
		{
			_cachedProbeTurnCount = 0;
			_probePanelH = 0;
			return;
		}

		int qLh = Hearth.LineHeight(0.72f);
		int aLh = Hearth.LineHeight(0.78f);
		int tagH = Hearth.LineHeight(0.66f) + 10;
		string aiTag = Tr.Get("outfitQuiz.probe.tagAi", "AI");
		string clueTag = Tr.Get("outfitQuiz.probe.tagClue", "线索");

		_cachedProbeTurnCount = _probeTurns.Count;
		while (_cachedProbeTurns.Count < _cachedProbeTurnCount) _cachedProbeTurns.Add(new CachedProbeTurn());

		for (int i = 0; i < _cachedProbeTurnCount; i++)
		{
			OutfitQuizProbeTurn src = _probeTurns[i];
			CachedProbeTurn dst = _cachedProbeTurns[i];
			dst.QuestionLines.Clear();
			dst.AnswerLines.Clear();
			dst.FromAi = src.FromAi;
			dst.TagText = Hearth.Truncate(src.FromAi ? aiTag : clueTag, Math.Max(36, innerW / 3), 0.66f);
			dst.TagW = Hearth.TagWidth(dst.TagText, 0.66f);

			string askedText = Tr.Get("outfitQuiz.probe.youAsked", "你问：{{q}}", ("q", ShellText.Clean(src.Question)));
			dst.QuestionLines.AddRange(Hearth.WrapLines(askedText, innerW, 0.72f));

			int bubbleInnerW = Math.Max(100, innerW - 18);
			dst.TagInline = bubbleInnerW - dst.TagW - 8 >= 140;
			int answerWrapW = dst.TagInline ? Math.Max(80, bubbleInnerW - dst.TagW - 8) : bubbleInnerW;
			dst.AnswerLines.AddRange(Hearth.WrapLines(ShellText.Clean(src.Answer), answerWrapW, 0.78f));

			int qH = Math.Max(1, dst.QuestionLines.Count) * qLh;
			int ansH = Math.Max(1, dst.AnswerLines.Count) * aLh;
			dst.BubbleH = dst.TagInline
				? Math.Max(tagH + 12, ansH + 16)
				: (6 + tagH + 4 + ansH + 8);
			dst.TotalH = qH + 4 + dst.BubbleH;
		}

		if (answered)
		{
			_probeRecapHeadingText = Hearth.Truncate(Tr.Get("outfitQuiz.probe.recapHeading", "刚才的套话记录"), innerW, 0.72f);
			int h = _probePad + qLh + 6;
			for (int i = 0; i < _cachedProbeTurnCount; i++)
			{
				h += _cachedProbeTurns[i].TotalH;
				if (i + 1 < _cachedProbeTurnCount) h += 8;
			}
			_probePanelH = h + _probePad;
			return;
		}

		int remaining = RemainingProbes;
		_probeHeadingText = Hearth.Truncate(Tr.Get("outfitQuiz.probe.heading", "向神秘人套话"), innerW, 0.78f);
		_probeRemainingTag = Hearth.Truncate(Tr.Get("outfitQuiz.probe.remaining", "剩余 {{n}} 次", ("n", remaining)), Math.Max(60, innerW - 18), 0.68f);

		int headingLh = Hearth.LineHeight(0.78f);
		int remTagH = Hearth.LineHeight(0.68f) + 10;
		int headingW = (int)Hearth.Width(_probeHeadingText, 0.78f);
		_probeRemainingTagW = Hearth.TagWidth(_probeRemainingTag, 0.68f);
		_probeHeaderInline = headingW + 10 + _probeRemainingTagW <= innerW;
		_probeHeaderH = _probeHeaderInline ? Math.Max(headingLh, remTagH) : headingLh + 4 + remTagH;

		int totalH = _probePad + _probeHeaderH;
		bool hasHistoryOrWait = _cachedProbeTurnCount > 0 || _probeWaiting;

		if (hasHistoryOrWait)
		{
			totalH += 8;
			for (int i = 0; i < _cachedProbeTurnCount; i++)
			{
				totalH += _cachedProbeTurns[i].TotalH;
				if (i + 1 < _cachedProbeTurnCount || _probeWaiting) totalH += 8;
			}
			if (_probeWaiting)
			{
				if (_probeWaitingQuestion.Length > 0)
				{
					string waitAsked = Tr.Get("outfitQuiz.probe.youAsked", "你问：{{q}}", ("q", ShellText.Clean(_probeWaitingQuestion)));
					_cachedWaitingQuestionLines.AddRange(Hearth.WrapLines(waitAsked, innerW, 0.72f));
				}
				string waitingStr = Tr.Get("outfitQuiz.probe.waiting", "神秘人正在琢磨怎么回你（不会说漏嘴）…");
				_cachedWaitingLines.AddRange(Hearth.WrapLines(waitingStr, Math.Max(100, innerW - 20), 0.74f));

				int wLh = Hearth.LineHeight(0.74f);
				int wqH = _cachedWaitingQuestionLines.Count > 0 ? (_cachedWaitingQuestionLines.Count * qLh + 4) : 0;
				_cachedWaitingBoxH = 8 + Math.Max(1, _cachedWaitingLines.Count) * wLh + 8;
				_cachedWaitingTotalH = wqH + _cachedWaitingBoxH;
				totalH += _cachedWaitingTotalH;
			}
		}

		if (remaining > 0)
		{
			totalH += hasHistoryOrWait ? 16 : 8;

			// Row 1: 3 个快捷套话按钮（自动换行，防德/俄语长词爆框）
			int quickBtnH = Math.Max(38, Hearth.LineHeight(0.74f) + 10);
			const int quickGap = 8;
			int qx = 0, qy = 0, qRow = 0;
			for (int i = 0; i < 3; i++)
			{
				string lbl = Hearth.Truncate(GetQuickProbeLabel(i), Math.Max(56, innerW - 24), 0.74f);
				_quickProbeLabels[i] = lbl;
				int pw = Math.Clamp((int)Hearth.Width(lbl, 0.74f) + 28, 76, innerW);
				if (qx > 0 && qx + pw > innerW) { qx = 0; qy += quickBtnH + 6; qRow++; }
				_quickPillRelRects[i] = new Rectangle(qx, qy, pw, quickBtnH);
				_quickPillRow[i] = qRow;
				qx += pw + quickGap;
			}
			_quickPillsTotalH = qy + quickBtnH;
			totalH += _quickPillsTotalH + 8;

			// Row 2: 自由输入框 + 发送按钮
			_probeSendLabel = Tr.Get("outfitQuiz.probe.send", "套话");
			_probeInputH = Math.Max(42, Hearth.LineHeight() + 16);
			int rawSendW = Math.Clamp((int)Hearth.Width(_probeSendLabel, 0.78f) + 32, 84, Math.Min(200, innerW));
			const int inputGap = 8;
			_probeInputStacked = innerW - rawSendW - inputGap < 160;
			if (_probeInputStacked)
			{
				_probeInputW = innerW;
				_probeSendBtnW = Math.Min(rawSendW, innerW);
				_probeSendBtnH = Math.Max(40, Hearth.LineHeight(0.78f) + 12);
				_probeInputRowH = _probeInputH + 6 + _probeSendBtnH;
			}
			else
			{
				_probeSendBtnW = rawSendW;
				_probeSendBtnH = _probeInputH;
				_probeInputW = innerW - _probeSendBtnW - inputGap;
				_probeInputRowH = _probeInputH;
			}

			string rawPlaceholder = Tr.Get("outfitQuiz.probe.placeholder", "或自己打字套句话（按回车发送）…");
			_probeInput.Placeholder = Hearth.Truncate(rawPlaceholder, Math.Max(60, _probeInputW - 32), 1f);
			totalH += _probeInputRowH;
		}

		_probePanelH = totalH + _probePad;
	}

	// ================= 套话区域绘制（稳态零托管堆分配） =================

	private int DrawProbeSection(SpriteBatch b, int x, int y, int contentW, bool compact, bool answered, Hits hits)
	{
		for (int i = 0; i < 3; i++) _drawnQuickActive[i] = false;
		_drawnInputRect = Rectangle.Empty;
		_drawnSendRect = Rectangle.Empty;
		_drawnInputActive = false;
		_drawnSendActive = false;

		if (_probePanelH <= 0) return y;

		Rectangle panel = new(x, y, contentW, _probePanelH);
		if (panel.Bottom >= _bodyRect.Y && panel.Y <= _bodyRect.Bottom)
		{
			int pad = _probePad;
			int cx = panel.X + pad;
			int cy = panel.Y + pad;
			int innerW = Math.Max(140, contentW - pad * 2);

			if (answered)
			{
				Hearth.Bordered(b, panel, Hearth.Slip, Hearth.Seam, 8, 2);
				int qLh = Hearth.LineHeight(0.72f);
				Hearth.InkBold(b, _probeRecapHeadingText, new Vector2(cx, cy), Hearth.QuillSoft, 0.72f);
				cy += qLh + 6;
				for (int i = 0; i < _cachedProbeTurnCount; i++)
				{
					cy = DrawProbeTurn(b, _cachedProbeTurns[i], cx, cy, innerW);
					if (i + 1 < _cachedProbeTurnCount) cy += 8;
				}
			}
			else
			{
				Hearth.Bordered(b, panel, Hearth.Slip, Hearth.SlipEdge, 10, 2);
				Hearth.Fill(b, new Rectangle(panel.X + 8, panel.Y + 2, panel.Width - 16, 2), Color.White * 0.45f);

				int remaining = RemainingProbes;
				int headingLh = Hearth.LineHeight(0.78f);
				int remTagH = Hearth.LineHeight(0.68f) + 10;
				Color remFill = remaining > 0 ? Hearth.LeafPale : Hearth.ParchmentDeep;
				Color remInk = remaining > 0 ? Hearth.LeafDeep : Hearth.QuillSoft;

				if (_probeHeaderInline)
				{
					Hearth.InkBold(b, _probeHeadingText, new Vector2(cx, cy + Math.Max(0, (_probeHeaderH - headingLh) / 2)), Hearth.Bark, 0.78f);
					Hearth.Tag(b, new Vector2(cx + innerW - _probeRemainingTagW, cy + Math.Max(0, (_probeHeaderH - remTagH) / 2)), _probeRemainingTag, remFill, remInk, 0.68f);
				}
				else
				{
					Hearth.InkBold(b, _probeHeadingText, new Vector2(cx, cy), Hearth.Bark, 0.78f);
					Hearth.Tag(b, new Vector2(cx, cy + headingLh + 4), _probeRemainingTag, remFill, remInk, 0.68f);
				}
				cy += _probeHeaderH;

				bool hasHistoryOrWait = _cachedProbeTurnCount > 0 || _probeWaiting;
				if (hasHistoryOrWait)
				{
					cy += 8;
					for (int i = 0; i < _cachedProbeTurnCount; i++)
					{
						cy = DrawProbeTurn(b, _cachedProbeTurns[i], cx, cy, innerW);
						if (i + 1 < _cachedProbeTurnCount || _probeWaiting) cy += 8;
					}
					if (_probeWaiting)
					{
						cy = DrawProbeWaitingRow(b, cx, cy, innerW);
					}
				}

				if (remaining > 0)
				{
					if (hasHistoryOrWait)
					{
						cy += 8;
						Hearth.Dotted(b, cx, cy, innerW);
						cy += 8;
					}
					else
					{
						cy += 8;
					}

					bool canInteract = !_probeWaiting;
					for (int i = 0; i < 3; i++)
					{
						Rectangle rel = _quickPillRelRects[i];
						Rectangle pillRect = new(cx + rel.X, cy + rel.Y, rel.Width, rel.Height);
						Hearth.PressPlate(b, pillRect, _quickProbeLabels[i], primary: false, hover: canInteract && Hearth.Hover(pillRect, _bodyRect), disabled: !canInteract, scale: 0.74f);
						if (canInteract)
						{
							hits.Add(pillRect, _quickProbeActions[i], _bodyRect);
							_drawnQuickRects[i] = pillRect;
							_drawnQuickActive[i] = true;
						}
					}
					cy += _quickPillsTotalH + 8;

					Rectangle inputRect = new(cx, cy, _probeInputW, _probeInputH);
					Rectangle sendRect = _probeInputStacked
						? new Rectangle(cx + innerW - _probeSendBtnW, inputRect.Bottom + 6, _probeSendBtnW, _probeSendBtnH)
						: new Rectangle(inputRect.Right + 8, cy, _probeSendBtnW, _probeSendBtnH);

					_probeInput.Bounds = inputRect;
					_probeInput.Draw(b);
					if (canInteract)
					{
						hits.Add(inputRect, _probeFocusInputAction, _bodyRect);
						_drawnInputRect = inputRect;
						_drawnInputActive = true;
					}

					bool canSend = canInteract && !string.IsNullOrWhiteSpace(_probeInput.Text);
					Hearth.PressPlate(b, sendRect, _probeSendLabel, primary: true, hover: canSend && Hearth.Hover(sendRect, _bodyRect), disabled: !canSend, scale: 0.78f);
					if (canSend)
					{
						hits.Add(sendRect, _probeSendAction, _bodyRect);
						_drawnSendRect = sendRect;
						_drawnSendActive = true;
					}
				}
			}
		}

		return y + _probePanelH + 8;
	}

	private static int DrawProbeTurn(SpriteBatch b, CachedProbeTurn turn, int x, int y, int innerW)
	{
		int qLh = Hearth.LineHeight(0.72f);
		int aLh = Hearth.LineHeight(0.78f);
		int tagH = Hearth.LineHeight(0.66f) + 10;

		int cy = y;
		for (int i = 0; i < turn.QuestionLines.Count; i++)
		{
			Hearth.Ink(b, turn.QuestionLines[i], new Vector2(x, cy), Hearth.QuillSoft, 0.72f);
			cy += qLh;
		}
		if (turn.QuestionLines.Count == 0) cy += qLh;
		cy += 4;

		Rectangle bubble = new(x, cy, innerW, turn.BubbleH);
		Hearth.Bordered(b, bubble, Hearth.AmberPale, Hearth.SlipEdge, 8, 2);

		Color tagFill = turn.FromAi ? Hearth.Bark : Hearth.Slip;
		Color tagInk = turn.FromAi ? Hearth.FrameInk : Hearth.QuillSoft;
		Hearth.Tag(b, new Vector2(bubble.X + 8, bubble.Y + 6), turn.TagText, tagFill, tagInk, 0.66f);

		int ax = turn.TagInline ? bubble.X + 8 + turn.TagW + 8 : bubble.X + 10;
		int textTotalH = turn.AnswerLines.Count * aLh;
		int ay = turn.TagInline
			? bubble.Y + Math.Max(8, (turn.BubbleH - textTotalH) / 2)
			: bubble.Y + 6 + tagH + 4;
		for (int i = 0; i < turn.AnswerLines.Count; i++)
		{
			Hearth.Ink(b, turn.AnswerLines[i], new Vector2(ax, ay), Hearth.Quill, 0.78f);
			ay += aLh;
		}

		return y + turn.TotalH;
	}

	private int DrawProbeWaitingRow(SpriteBatch b, int x, int y, int innerW)
	{
		int qLh = Hearth.LineHeight(0.72f);
		int wLh = Hearth.LineHeight(0.74f);
		int cy = y;

		for (int i = 0; i < _cachedWaitingQuestionLines.Count; i++)
		{
			Hearth.Ink(b, _cachedWaitingQuestionLines[i], new Vector2(x, cy), Hearth.QuillSoft, 0.72f);
			cy += qLh;
		}
		if (_cachedWaitingQuestionLines.Count > 0) cy += 4;

		float pulse = 0.80f + 0.20f * MathF.Sin(Game1.ticks * 0.12f);
		Rectangle waitBox = new(x, cy, innerW, _cachedWaitingBoxH);
		Hearth.Bordered(b, waitBox, Hearth.AmberPale * pulse, Hearth.Seam, 8, 2);

		int wy = waitBox.Y + 8;
		for (int i = 0; i < _cachedWaitingLines.Count; i++)
		{
			Hearth.Ink(b, _cachedWaitingLines[i], new Vector2(waitBox.X + 10, wy), Hearth.Bark, 0.74f);
			wy += wLh;
		}

		return y + _cachedWaitingTotalH;
	}

	// ================= 手柄焦点注册与 Quiz 阶段完整焦点链 =================

	private void RegisterProbeFocusTargets()
	{
		for (int i = 0; i < 3; i++)
		{
			if (_drawnQuickActive[i]) AddFocus(ProbeQuickFocusBase + i, _drawnQuickRects[i], ProbeQuickFocusNames[i], _bodyRect);
		}
		if (_drawnInputActive) AddFocus(ProbeInputFocusId, _drawnInputRect, "outfit_probe_input", _bodyRect);
		if (_drawnSendActive) AddFocus(ProbeSendFocusId, _drawnSendRect, "outfit_probe_send", _bodyRect);
	}

	private void RebuildQuizFocusChain(ClickableComponent? bannerBtn, int topNeighbor)
	{
		ClickableComponent? nextBtn = FindFocusById(NextBtnFocusId);
		if (nextBtn != null)
		{
			nextBtn.upNeighborID = topNeighbor;
			if (bannerBtn != null) bannerBtn.downNeighborID = nextBtn.myID;
			return;
		}

		ClickableComponent? firstQuick = null;
		ClickableComponent? lastQuickRowFirst = null;
		ClickableComponent? lastQuickRowLast = null;
		int firstQuickRow = int.MaxValue;
		int lastQuickRow = -1;

		for (int i = 0; i < 3; i++)
		{
			ClickableComponent? qc = FindFocusById(ProbeQuickFocusBase + i);
			_tmpQuickFocus[i] = qc;
			if (qc == null) continue;
			firstQuick ??= qc;
			int r = _quickPillRow[i];
			if (r < firstQuickRow) firstQuickRow = r;
			if (r > lastQuickRow) { lastQuickRow = r; lastQuickRowFirst = qc; lastQuickRowLast = qc; }
			else if (r == lastQuickRow) { lastQuickRowLast = qc; }
		}

		ClickableComponent? inputFocus = FindFocusById(ProbeInputFocusId);
		ClickableComponent? sendFocus = FindFocusById(ProbeSendFocusId);

		int cols = Math.Max(1, _quizChoiceCols);
		ClickableComponent? firstChoice = null;
		for (int i = 0; i < OutfitQuizRules.ChoicesPerQuestion; i++)
		{
			ClickableComponent? cc = FindFocusById(ChoiceFocusBase + i);
			_tmpChoiceFocus[i] = cc;
			if (cc != null) firstChoice ??= cc;
		}
		ClickableComponent? topRightChoice = (cols >= 2 ? _tmpChoiceFocus[1] : null) ?? firstChoice;

		// 1. 快捷套话按钮（支持多行自动换行后的上下左右跳转）
		int belowQuickId = (inputFocus ?? sendFocus ?? firstChoice)?.myID ?? -1;
		for (int i = 0; i < 3; i++)
		{
			ClickableComponent? cur = _tmpQuickFocus[i];
			if (cur == null) continue;
			int row = _quickPillRow[i];

			int leftId = -1;
			for (int j = i - 1; j >= 0; j--)
			{
				if (_tmpQuickFocus[j] != null && _quickPillRow[j] == row) { leftId = _tmpQuickFocus[j]!.myID; break; }
			}
			int rightId = -1;
			for (int j = i + 1; j < 3; j++)
			{
				if (_tmpQuickFocus[j] != null && _quickPillRow[j] == row) { rightId = _tmpQuickFocus[j]!.myID; break; }
			}
			int upId = topNeighbor;
			if (row > firstQuickRow)
			{
				int targetRow = -1;
				for (int j = 0; j < 3; j++)
				{
					if (_tmpQuickFocus[j] != null && _quickPillRow[j] < row && _quickPillRow[j] >= targetRow)
					{
						if (_quickPillRow[j] > targetRow) { targetRow = _quickPillRow[j]; upId = _tmpQuickFocus[j]!.myID; }
					}
				}
			}
			int downId = belowQuickId;
			if (row < lastQuickRow)
			{
				int targetRow = int.MaxValue;
				for (int j = 0; j < 3; j++)
				{
					if (_tmpQuickFocus[j] != null && _quickPillRow[j] > row && _quickPillRow[j] < targetRow)
					{
						targetRow = _quickPillRow[j];
						downId = _tmpQuickFocus[j]!.myID;
					}
				}
			}

			cur.leftNeighborID = leftId;
			cur.rightNeighborID = rightId;
			cur.upNeighborID = upId;
			cur.downNeighborID = downId;
		}

		// 2. 输入框与发送按钮
		int inputTopUp = lastQuickRowFirst?.myID ?? topNeighbor;
		int sendTopUp = lastQuickRowLast?.myID ?? lastQuickRowFirst?.myID ?? topNeighbor;
		if (!_probeInputStacked)
		{
			if (inputFocus != null)
			{
				inputFocus.upNeighborID = inputTopUp;
				inputFocus.leftNeighborID = -1;
				inputFocus.rightNeighborID = sendFocus?.myID ?? -1;
				inputFocus.downNeighborID = firstChoice?.myID ?? -1;
			}
			if (sendFocus != null)
			{
				sendFocus.upNeighborID = sendTopUp;
				sendFocus.leftNeighborID = inputFocus?.myID ?? -1;
				sendFocus.rightNeighborID = -1;
				sendFocus.downNeighborID = topRightChoice?.myID ?? -1;
			}
		}
		else
		{
			if (inputFocus != null)
			{
				inputFocus.upNeighborID = inputTopUp;
				inputFocus.leftNeighborID = inputFocus.rightNeighborID = -1;
				inputFocus.downNeighborID = (sendFocus ?? firstChoice)?.myID ?? -1;
			}
			if (sendFocus != null)
			{
				sendFocus.upNeighborID = inputFocus?.myID ?? inputTopUp;
				sendFocus.leftNeighborID = sendFocus.rightNeighborID = -1;
				sendFocus.downNeighborID = firstChoice?.myID ?? -1;
			}
		}

		// 3. 2×2 村民选项网格
		int row0Col0Up = (_probeInputStacked ? (sendFocus ?? inputFocus) : (inputFocus ?? sendFocus))?.myID ?? lastQuickRowFirst?.myID ?? topNeighbor;
		int row0Col1Up = (_probeInputStacked ? (sendFocus ?? inputFocus) : (sendFocus ?? inputFocus))?.myID ?? lastQuickRowLast?.myID ?? lastQuickRowFirst?.myID ?? topNeighbor;
		for (int i = 0; i < OutfitQuizRules.ChoicesPerQuestion; i++)
		{
			ClickableComponent? cur = _tmpChoiceFocus[i];
			if (cur == null) continue;
			int col = i % cols, row = i / cols;
			cur.leftNeighborID = col > 0 ? (_tmpChoiceFocus[i - 1]?.myID ?? -1) : -1;
			cur.rightNeighborID = col + 1 < cols ? (_tmpChoiceFocus[i + 1]?.myID ?? -1) : -1;
			cur.upNeighborID = row > 0 ? (_tmpChoiceFocus[i - cols]?.myID ?? row0Col0Up) : (col > 0 ? row0Col1Up : row0Col0Up);
			cur.downNeighborID = i + cols < _tmpChoiceFocus.Length ? (_tmpChoiceFocus[i + cols]?.myID ?? -1) : -1;
		}

		// 4. 顶部舞会按钮下跳至首行可交互元素
		if (bannerBtn != null)
		{
			bannerBtn.downNeighborID = (firstQuick ?? inputFocus ?? sendFocus ?? firstChoice)?.myID ?? -1;
		}
	}
}
