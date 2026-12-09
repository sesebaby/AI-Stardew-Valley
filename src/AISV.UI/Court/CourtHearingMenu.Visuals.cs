using System;
using System.Collections.Generic;
using AISV.Game.Outings;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Court;

public sealed partial class CourtHearingMenu
{
	private static readonly Color SweatHighlight = new(218, 242, 255);

	private static readonly Dictionary<char, Color> SpriteInks = PixelArt.Inks(
		('r', new Color(196, 52, 46)),
		('R', new Color(138, 28, 24)),
		('t', new Color(236, 118, 96)),
		('e', new Color(252, 246, 228)));

	/// <summary>16x16 羽毛笔像素图：配合红墨水删除线划除证词谎言。</summary>
	private static readonly PixelArt FeatherQuill = PixelArt.Of(SpriteInks,
		"..........kkkk..",
		".........keeeek.",
		"........keeWeWek",
		".......keWeWek..",
		"......keWeWek...",
		".....keWeWek....",
		"....keWeWek.....",
		"...keWkkek......",
		"...kekkek.......",
		"..keekkk........",
		"..kcck..........",
		".kcck...........",
		".kck............",
		"kYk.............",
		"krk.............",
		"kk..............");

	/// <summary>16x16 花边深红蜡封（驳斥 / 查扣印记）。</summary>
	private static readonly PixelArt ScallopedWaxSeal = PixelArt.Of(SpriteInks,
		"....kk....kk....",
		"..kkrrkkkkrrkk..",
		".krrttrrrrttRrk.",
		".krtRRRRRRRRtRk.",
		"krrRrrrrrrrrRRrk",
		"krrRrrYYYYrrRRrk",
		"krtRrYYrrYYrRtRk",
		".krRrYrRRrYrRRk.",
		".krRrYrRRrYrRRk.",
		"krtRrYYrrYYrRtRk",
		"krrRrrYYYYrrRRrk",
		"krrRrrrrrrrrRRrk",
		".krtRRRRRRRRtRk.",
		".krrRRrrrrRRRrk.",
		"..kkRRkkkkRRkk..",
		"....kk....kk....");

	public override void draw(SpriteBatch b)
	{
		string prevSkin = Hearth.PushSkin("cottage");
		try
		{
			DrawTestimonyScroll(b);
			Hearth.WoodFrame(b, _panel);
			FrameDecor.DrawSmall(b, _panel);
			DrawLeftColumn(b);
			DrawRightColumn(b);
			if (upperRightCloseButton != null)
			{
				Hearth.CrossPlate(b, upperRightCloseButton.bounds, Hearth.Hover(upperRightCloseButton.bounds));
			}
			drawMouse(b);
		}
		finally
		{
			Hearth.UseSkin(prevSkin);
		}
	}

	private void DrawTestimonyScroll(SpriteBatch b)
	{
		// 顶部卷轴羊皮纸体 + 上下木制轴杆与黄铜端盖
		Hearth.CastShadow(b, _scrollPaper, 6, 4);
		Hearth.Bordered(b, _scrollPaper, Hearth.Slip, Hearth.Bark, 6, 3);
		Hearth.Paper(b, Hearth.Inflate(_scrollPaper, -3));

		// 上下木轴滚杆（10px 紧凑滚轴，为两行证言留足底边距）
		Rectangle topRoller = new(_scrollPanel.X + 8, _scrollPanel.Y, _scrollPanel.Width - 16, 10);
		Rectangle botRoller = new(_scrollPanel.X + 8, _scrollPanel.Bottom - 10, _scrollPanel.Width - 16, 10);
		DrawWoodenRoller(b, topRoller);
		DrawWoodenRoller(b, botRoller);

		// 证人名头 + 案由标签
		int tx = _scrollPaper.X + 16;
		int ty = _scrollPaper.Y + 5;
		Hearth.InkBold(b, _cachedWitnessTitle, new Vector2(tx, ty), Hearth.Quill, 0.76f);
		if (_cachedOffenseTag.Length > 0)
		{
			int tagW = Hearth.TagWidth(_cachedOffenseTag, 0.68f);
			Hearth.Tag(b, new Vector2(_scrollPaper.Right - 14 - tagW, _scrollPaper.Y + 3), _cachedOffenseTag, Hearth.Honey, Hearth.Quill, 0.68f);
		}

		// 证言正文（最多两行紧凑展示，确保中段 55%+ 视野敞亮）
		int lineY = _scrollPaper.Y + TestimonyTopOffset;
		int lh = Hearth.LineHeight(0.80f);
		int shownLines = Math.Min(2, _testimonyLines.Count);
		for (int i = 0; i < shownLines; i++)
		{
			Hearth.Ink(b, _testimonyLines[i], new Vector2(tx, lineY + i * lh), Hearth.Quill, 0.80f);
		}

		// 红墨水划除谎言 + 16x16 羽毛笔 + 右侧花边深红蜡封
		if (_state.ContradictionStruck)
		{
			float prog = _contradictAnim > 0f ? Math.Clamp(_contradictAnim, 0.1f, 1f) : 1f;
			if (_strikeLineIndex >= 0 && _strikeLineIndex < shownLines)
			{
				int span = Math.Max(16, (int)((_strikeEndX - _strikeStartX) * prog));
				Hearth.Fill(b, new Rectangle(_strikeStartX, _strikeY, span, 3), Hearth.Berry);
				Hearth.Fill(b, new Rectangle(_strikeStartX, _strikeY + 3, span, 1), Hearth.Bark * 0.45f);
				// 16x16 羽毛笔以 scale=2 绘制时高 32px，笔尖位于左下角 (x, y+30..32)，落在红线末端上方
				FeatherQuill.Draw(b, _strikeStartX + span - 3, _strikeY - 30, 2);
			}

			// 盖章落地 thump 缩放动画
			float thump = prog < 0.7f ? 1.25f - 0.25f * (prog / 0.7f) : 1f;
			int sealSize = (int)MathF.Round(44 * thump);
			Rectangle animatedSeal = new(_waxSealRect.Center.X - sealSize / 2, _waxSealRect.Center.Y - sealSize / 2, sealSize, sealSize);
			ScallopedWaxSeal.DrawIn(b, animatedSeal);
			if (_cachedContradictBadge.Length > 0)
			{
				int bw = Hearth.TagWidth(_cachedContradictBadge, 0.66f);
				int badgeH = Hearth.LineHeight(0.66f) + 10;
				int badgeY = Math.Min(_waxSealRect.Bottom - badgeH + 2, _scrollPaper.Bottom - badgeH - 4);
				Hearth.Tag(b, new Vector2(_waxSealRect.X - bw - 6, badgeY), _cachedContradictBadge, Hearth.RosePale, Hearth.Berry, 0.66f);
			}
		}
	}

	private static void DrawWoodenRoller(SpriteBatch b, Rectangle bar)
	{
		Hearth.Bordered(b, bar, Hearth.Timber, Hearth.Bark, 4, 2);
		Hearth.Fill(b, new Rectangle(bar.X + 6, bar.Y + 2, Math.Max(0, bar.Width - 12), 2), Hearth.Sapling * 0.7f);
		// 左右黄铜端盖
		Hearth.Bordered(b, new Rectangle(bar.X - 6, bar.Y - 2, 12, bar.Height + 4), Hearth.Amber, Hearth.Bark, 4, 2);
		Hearth.Bordered(b, new Rectangle(bar.Right - 6, bar.Y - 2, 12, bar.Height + 4), Hearth.Amber, Hearth.Bark, 4, 2);
	}

	private void DrawLeftColumn(SpriteBatch b)
	{
		Hearth.CardSlip(b, _leftCard);
		int hp = Math.Clamp(_state.SuspectDefenseHp, 0, 100);

		// 仅对立绘矩形做微幅像素级震颤，绝不抖动操作按钮
		int shakeX = 0;
		int shakeY = 0;
		if (_shakeTimer > 0f)
		{
			double phase = _totalTime * 54.0;
			shakeX = (int)MathF.Round(MathF.Sin((float)phase) * 2f);
			shakeY = (int)MathF.Round(MathF.Cos((float)(phase * 1.3)) * 1f);
		}
		else if (hp <= 35 && !_state.IsCompleted)
		{
			double phase = _totalTime * 28.0;
			shakeX = MathF.Sin((float)phase) > 0.35f ? 1 : (MathF.Sin((float)phase) < -0.35f ? -1 : 0);
		}

		Rectangle shakenPortrait = new(_portraitTargetRect.X + shakeX, _portraitTargetRect.Y + shakeY, _portraitTargetRect.Width, _portraitTargetRect.Height);
		string emotion = hp < 45 ? "sad" : "neutral";
		FormalDateRenderer.DrawPortraitCloseup(b, _suspectNpc, emotion, shakenPortrait, FormalDateRenderer.DefaultCloseupScale);

		// 嫌疑人木框渐进微裂纹（随心防跌破 80 / 50 / 25 分支扩展）
		DrawBezelCracks(b, shakenPortrait, hp);

		// 心理防线跌破 65 时，立绘右上角出现 2~3 颗匀速滑落的像素汗滴
		if (hp < 65)
		{
			DrawSweatDrops(b, shakenPortrait, hp < 35 ? 3 : 2);
		}

		Vector2 nameSize = Hearth.Measure(_cachedSuspectName, 0.82f);
		Hearth.InkBold(b, _cachedSuspectName, new Vector2(_nameRect.Center.X - nameSize.X / 2f, _nameRect.Y + 1), Hearth.Quill, 0.82f);

		Color roundFill = _state.IsCompleted ? Hearth.LeafPale : Hearth.Honey;
		Color roundBorder = _state.IsCompleted ? Hearth.Leaf : Hearth.Amber;
		Color roundInk = _state.IsCompleted ? Hearth.LeafDeep : Hearth.Quill;
		Hearth.Bordered(b, _roundPillRect, roundFill, roundBorder, 8, 2);
		Hearth.InkMiddle(b, _cachedRoundBadge, _roundPillRect, roundInk, 0.70f);

		Color defFill = hp >= 65 ? Hearth.LeafPale : hp >= 35 ? Hearth.Honey : Hearth.RosePale;
		Color defBorder = hp >= 65 ? Hearth.Leaf : hp >= 35 ? Hearth.Amber : Hearth.Berry;
		Color defInk = hp >= 65 ? Hearth.LeafDeep : hp >= 35 ? Hearth.Quill : Hearth.Berry;
		Hearth.Bordered(b, _defensePillRect, defFill, defBorder, 8, 2);
		Hearth.InkMiddle(b, _cachedDefensePill, _defensePillRect, defInk, 0.70f);
	}

	private static void DrawBezelCracks(SpriteBatch b, Rectangle portraitBox, int defenseHp)
	{
		if (defenseHp >= 80)
		{
			return;
		}
		int pad = (int)MathF.Round(portraitBox.Width * (FormalDateRenderer.DefaultCloseupScale - 1f) * 0.5f) + 2;
		int bx = portraitBox.X - pad;
		int by = portraitBox.Y - pad;
		int br = portraitBox.Right + pad;
		int bb = portraitBox.Bottom + pad;

		// Stage 1 (< 80): 左上与右下木框细裂纹
		Hearth.Line(b, new Vector2(bx + 2, by + 2), new Vector2(bx + 12, by + 10), Hearth.Bark, 2f);
		Hearth.Line(b, new Vector2(bx + 12, by + 10), new Vector2(bx + 16, by + 18), Hearth.Quill, 2f);
		Hearth.Line(b, new Vector2(br - 2, bb - 2), new Vector2(br - 12, bb - 10), Hearth.Bark, 2f);

		if (defenseHp < 50)
		{
			// Stage 2 (< 50): 右上与左下分支裂纹
			Hearth.Line(b, new Vector2(br - 2, by + 2), new Vector2(br - 14, by + 12), Hearth.Bark, 2f);
			Hearth.Line(b, new Vector2(br - 10, by + 9), new Vector2(br - 18, by + 8), Hearth.Quill, 2f);
			Hearth.Line(b, new Vector2(bx + 2, bb - 2), new Vector2(bx + 14, bb - 12), Hearth.Bark, 2f);
		}

		if (defenseHp < 25)
		{
			// Stage 3 (< 25): 纵深蛛网木框龟裂
			Hearth.Line(b, new Vector2(bx + 12, by + 10), new Vector2(bx + 24, by + 12), Hearth.Quill, 2f);
			Hearth.Line(b, new Vector2(br - 12, bb - 10), new Vector2(br - 24, bb - 16), Hearth.Quill, 2f);
			Hearth.Line(b, new Vector2(bx + 14, bb - 12), new Vector2(bx + 22, bb - 20), Hearth.Bark, 2f);
		}
	}

	private void DrawSweatDrops(SpriteBatch b, Rectangle portraitBox, int dropCount)
	{
		int baseX = portraitBox.Right - 4;
		int baseY = portraitBox.Y - 6;
		for (int i = 0; i < dropCount; i++)
		{
			double cycle = (_sweatTime * 0.95 + i * 0.36) % 1.0;
			int dx = baseX - i * 9;
			int dy = baseY + (int)(cycle * 24.0);
			float alpha = cycle < 0.75 ? 0.95f : (float)((1.0 - cycle) / 0.25);

			// 3x5 像素水滴（深棕描边 + 象牙纸白内芯 + 冰蓝高光点）
			Hearth.Fill(b, new Rectangle(dx, dy, 4, 6), Hearth.Bark * alpha);
			Hearth.Fill(b, new Rectangle(dx + 1, dy + 1, 2, 4), Hearth.Slip * alpha);
			Hearth.Fill(b, new Rectangle(dx + 1, dy + 2, 1, 2), SweatHighlight * alpha);
		}
	}

	private void DrawRightColumn(SpriteBatch b)
	{
		int rightX = _rightArea.X;
		int headerY = Math.Max(_leftCard.Y + 2, _panel.Y + Hearth.WindowBorder);
		Color headerColor = HasFeedback() ? Hearth.Berry : Hearth.QuillSoft;
		if (_headerScale >= 0.99f)
		{
			Hearth.Ink(b, _cachedHeader, new Vector2(rightX + 2, headerY), headerColor, 0.72f);
		}
		else
		{
			b.DrawString(Game1.smallFont, _cachedHeader, new Vector2(rightX + 2, headerY + 2), headerColor, 0f, Vector2.Zero, _headerScale, SpriteEffects.None, 1f);
		}

		int mx = Game1.getMouseX();
		int my = Game1.getMouseY();

		if (_state.IsCompleted)
		{
			Hearth.CardSlip(b, _outcomeCardRect, highlight: true);
			int ox = _outcomeCardRect.X + 14;
			int oy = _outcomeCardRect.Y + 12;
			int vbW = Hearth.TagWidth(_cachedVerdictBadge, 0.70f);
			Hearth.Tag(b, new Vector2(_outcomeCardRect.Right - 14 - vbW, oy - 2), _cachedVerdictBadge, Hearth.Honey, Hearth.Quill, 0.70f);
			Hearth.InkBold(b, _cachedOutcomeHeadline, new Vector2(ox, oy), Hearth.Quill, 0.86f);
			oy += Hearth.LineHeight(0.86f) + 6;
			int lh = Hearth.LineHeight(0.74f);
			for (int i = 0; i < _outcomeLines.Count && oy + lh <= _outcomeCardRect.Bottom - 8; i++)
			{
				Hearth.Ink(b, _outcomeLines[i], new Vector2(ox, oy), Hearth.QuillSoft, 0.74f);
				oy += lh;
			}

			bool hoverNews = _newspaperButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdNewspaper;
			Hearth.PressPlate(b, _newspaperButton, _cachedNewspaperLabel, primary: true, hover: hoverNews, scale: 0.80f);
			return;
		}

		if (_state.IsAwaitingAi)
		{
			Hearth.CardSlip(b, _exhibitBarRect);
			int dotIdx = (int)(_totalTime * 2.5) & 3;
			Hearth.InkMiddle(b, _cachedAwaitingDots[dotIdx], _exhibitBarRect, Hearth.LeafDeep, 0.82f);
		}
		else
		{
			// 物证呈堂选择条
			if (_exhibitCount > 0)
			{
				for (int i = 0; i < _exhibitCount; i++)
				{
					Rectangle er = _exhibitRects[i];
					bool selected = string.Equals(_selectedExhibitId, _exhibitIds[i], StringComparison.OrdinalIgnoreCase);
					bool focused = currentlySnappedComponent?.myID == IdExhibitBase + i;
					bool hover = er.Contains(mx, my) || focused;
					Rectangle drawn = hover ? new Rectangle(er.X, er.Y - 2, er.Width, er.Height) : er;
					Color fill = selected ? Hearth.AmberPale : (hover ? Hearth.Honey : Hearth.Parchment);
					Color border = selected ? Hearth.Amber : (hover ? Hearth.Timber : Hearth.SlipEdge);
					Hearth.Bordered(b, drawn, fill, border, 8, selected ? 3 : 2);
					DrawTwoLineLabel(b, drawn, _exhibitLines[i], _exhibitScales[i], selected ? Hearth.Quill : Hearth.QuillSoft);
				}
			}
			else
			{
				Hearth.CardSlip(b, _exhibitBarRect, fill: Hearth.Parchment);
				Hearth.InkMiddle(b, _cachedNoExhibitsText, _exhibitBarRect, Hearth.QuillPale, 0.74f);
			}
		}

		bool locked = IsInputLocked;
		for (int i = 0; i < _chipCount; i++)
		{
			Rectangle cr = _chipRects[i];
			bool focused = !locked && currentlySnappedComponent?.myID == IdChipBase + i;
			bool hover = !locked && (cr.Contains(mx, my) || focused);
			Rectangle drawn = hover ? new Rectangle(cr.X, cr.Y - 2, cr.Width, cr.Height) : cr;
			Color fill = hover ? Hearth.AmberPale : Hearth.Slip;
			Color border = hover ? Hearth.Amber : Hearth.SlipEdge;
			Hearth.Bordered(b, drawn, locked ? Hearth.ParchmentDeep : fill, border, 8, 2);
			DrawTwoLineLabel(b, drawn, _chipLines[i], _chipScales[i], locked ? Hearth.QuillPale : Hearth.Quill);
		}

		_input.Draw(b);
		bool sendDisabled = locked || (_input.Text.Trim().Length == 0 && string.IsNullOrEmpty(_selectedExhibitId));
		bool sendHover = !sendDisabled && (_sendButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdSend);
		Hearth.PressPlate(b, _sendButton, _cachedSendLabel, primary: true, hover: sendHover, disabled: sendDisabled, scale: 0.78f);

		bool verdictHover = !locked && (_verdictButton.Contains(mx, my) || currentlySnappedComponent?.myID == IdVerdict);
		Hearth.PressPlate(b, _verdictButton, _cachedVerdictLabel, primary: false, hover: verdictHover, disabled: locked, scale: 0.78f);
	}

	private static void DrawTwoLineLabel(SpriteBatch b, Rectangle drawn, List<string> lines, float scale, Color inkColor)
	{
		if (lines.Count == 1 && scale >= 0.71f)
		{
			Hearth.InkMiddle(b, lines[0], drawn, inkColor, 0.72f);
			return;
		}
		if (lines.Count == 0)
		{
			return;
		}
		int lineH = Math.Max(11, (int)MathF.Round(Game1.smallFont.LineSpacing * scale));
		int totalH = lines.Count * lineH;
		int startY = drawn.Y + Math.Max(2, (drawn.Height - totalH) / 2);
		for (int l = 0; l < lines.Count; l++)
		{
			string line = lines[l];
			Vector2 sz = Game1.smallFont.MeasureString(line) * scale;
			float px = MathF.Round(drawn.Center.X - sz.X * 0.5f);
			float py = MathF.Round(startY + l * lineH);
			b.DrawString(Game1.smallFont, line, new Vector2(px, py), inkColor, 0f, Vector2.Zero, scale, SpriteEffects.None, 1f);
		}
	}
}
