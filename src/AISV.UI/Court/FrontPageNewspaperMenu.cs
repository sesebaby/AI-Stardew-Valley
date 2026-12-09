using System;
using System.Collections.Generic;
using AISV.Core.Court;
using AISV.Core.Text;
using AISV.UI.Apps;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Court;

/// <summary>
/// 《鹈鹕镇周报》复古棕褐色半色调头版特刊弹窗（Warm Hearth 风格）。
/// 居中橡木框展示周报头版版面（优先加载预渲染 Texture2D，缺失或加载中时提供精致的程序化木刻报版兜底）、
/// 头条标题、副题、报道正文与火漆印章徽记。
/// </summary>
public sealed class FrontPageNewspaperMenu : IClickableMenu
{
	private const int IdClose = 100;
	private const int IdFooterClose = 101;

	private static readonly Color SepiaPaper = new(244, 224, 180);
	private static readonly Color SepiaPaperEdge = new(198, 162, 108);
	private static readonly Color SepiaInk = new(68, 34, 16);
	private static readonly Color SepiaInkMuted = new(118, 76, 44);
	private static readonly Color SepiaWoodcutBg = new(226, 198, 146);

	private static readonly Dictionary<char, Color> SealInks = PixelArt.Inks(
		('g', new Color(110, 118, 130)),
		('G', new Color(76, 138, 52)),
		('l', new Color(162, 210, 104)),
		('r', new Color(196, 56, 48)),
		('R', new Color(142, 34, 28)),
		('e', new Color(252, 246, 228)));

	/// <summary>16x16 铁栏通缉火漆印章（WantedJailBars）。</summary>
	private static readonly PixelArt SealWantedJailBars = PixelArt.Of(SealInks,
		"....kkkkkkkk....",
		"..kkrrrrrrrrkk..",
		".krrkkkkkkkkrrk.",
		".krkggkggkggkrk.",
		"krrkggkggkggkrrk",
		"krgkggkggkggkgrk",
		"krgkggkggkggkgrk",
		"krgkkkkkkkkkkgrk",
		"krgkggkggkggkgrk",
		"krgkggkggkggkgrk",
		"krgkggkggkggkgrk",
		"krrkggkggkggkrrk",
		".krkkkkkkkkkkrk.",
		".krrrrrrrrrrrrk.",
		"..kkrrrrrrrrkk..",
		"....kkkkkkkk....");

	/// <summary>16x16 橄榄枝无罪花环印章（AcquittedWreath）。</summary>
	private static readonly PixelArt SealAcquittedWreath = PixelArt.Of(SealInks,
		"....kkkkkkkk....",
		"..kkGGGGGGGGkk..",
		".kGlGGeeeeGGGlk.",
		".kGGlGeYYeGlGGk.",
		"kGGlGeYYYYeGlGGk",
		"kGGleYYYYYYelGGk",
		"kGGGeYYYYYYeGGGk",
		"kGGlGeYYYYeGlGGk",
		"kGGGlGeeeeGlGGGk",
		"kDGGGlGGGGGlGGDk",
		".kDGGlGGGGGlGDk.",
		".kDDGllGGllGDDk.",
		"..kDDGGGGGGDDk..",
		"..kkDDDDDDDDkk..",
		"....kkkkkkkk....",
		"................");

	/// <summary>16x16 黄铜神探星徽印章（DetectiveMedal）。</summary>
	private static readonly PixelArt SealDetectiveMedal = PixelArt.Of(SealInks,
		".......kk.......",
		"......kYYk......",
		"....kkYYYYkk....",
		"...kYYyyyyYYk...",
		"kkkYYyYYYYyYYkkk",
		"kYYYYYYYYYYYYYYk",
		".kYYYYyyyyYYYYk.",
		"..kYYyYYYYyYYk..",
		"..kYYyyyyyyYYk..",
		".kYYYYyYYyYYYYk.",
		".kYYkYYYYYYkYYk.",
		"kYYk..kYYk..kYYk",
		"kkk....kk....kkk",
		"...kkkkkkkkkk...",
		"..kCCCCCCCCCCk..",
		"...kkkkkkkkkk...");

	private readonly Func<CourtNewspaperDto?>? _getLatest;
	private readonly Func<string, Texture2D?>? _loadTex;
	private readonly List<string> _bodyLines = new(16);
	private readonly List<string> _subheadLines = new(4);
	private readonly List<string> _headlineLines = new(3);

	private CourtNewspaperDto _dto;
	private Texture2D? _cachedTex;
	private string _cachedTexPath = "";
	private bool _texAttempted;

	private Rectangle _panel;
	private Rectangle _page;
	private Rectangle _sheetRect;
	private Rectangle _articleRect;
	private Rectangle _sealRect;
	private Rectangle _closeBtn;

	private string _shownIssueTitle = "";
	private string _shownSealTag = "";
	private string _shownCloseLabel = "";
	private string _shownMastheadShort = "";
	private int _bodyScroll;
	private int _pollCounter;

	public FrontPageNewspaperMenu(ICourtUiBridge bridge, Func<string, Texture2D?>? loadTex = null)
		: this(
			(bridge ?? throw new ArgumentNullException(nameof(bridge))).GetLatestNewspaper,
			loadTex)
	{
	}

	public FrontPageNewspaperMenu(CourtNewspaperDto? dto, Func<string, Texture2D?>? loadTex = null)
	{
		_getLatest = null;
		_loadTex = loadTex;
		_dto = dto ?? CourtNewspaperDto.Empty;
		TryLoadTexture();
		Layout();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("bigSelect");
	}

	public FrontPageNewspaperMenu(Func<CourtNewspaperDto?> getLatest, Func<string, Texture2D?>? loadTex = null)
	{
		_getLatest = getLatest ?? throw new ArgumentNullException(nameof(getLatest));
		_loadTex = loadTex;
		_dto = SafeGetLatest();
		TryLoadTexture();
		Layout();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("bigSelect");
	}

	private CourtNewspaperDto SafeGetLatest()
	{
		try
		{
			return _getLatest?.Invoke() ?? CourtNewspaperDto.Empty;
		}
		catch (Exception)
		{
			return CourtNewspaperDto.Empty;
		}
	}

	private void TryLoadTexture()
	{
		string path = (_dto.ImagePath ?? "").Trim();
		if (path.Length == 0)
		{
			_cachedTex = null;
			_cachedTexPath = "";
			_texAttempted = true;
			return;
		}
		if (_texAttempted && string.Equals(path, _cachedTexPath, StringComparison.Ordinal))
		{
			return;
		}
		_cachedTexPath = path;
		_texAttempted = true;
		try
		{
			_cachedTex = _loadTex?.Invoke(path);
		}
		catch (Exception)
		{
			_cachedTex = null;
		}
	}

	private void Layout()
	{
		int uiVw = Math.Max(480, Game1.uiViewport.Width);
		int uiVh = Math.Max(360, Game1.uiViewport.Height);

		int w = Math.Min(740, Math.Max(460, uiVw - 48));
		int h = Math.Min(620, Math.Max(380, uiVh - 48));
		int x = (uiVw - w) / 2;
		int y = (uiVh - h) / 2;

		xPositionOnScreen = x;
		yPositionOnScreen = y;
		width = w;
		height = h;
		_panel = new Rectangle(x, y, w, h);
		_page = Hearth.Inflate(_panel, -Hearth.WindowBorder);

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_panel.Right - 60, _panel.Y + 10, 30, 30),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 2.5f) { myID = IdClose };

		int innerPad = 18;
		int contentX = _page.X + innerPad;
		int contentY = Math.Max(_page.Y + innerPad, _panel.Y + 46);
		int contentW = Math.Max(220, _page.Width - innerPad * 2);
		int contentH = Math.Max(200, _page.Bottom - innerPad - contentY);

		_shownCloseLabel = Tr.Get("court.newspaper.close", "收起周报");
		int closeBtnW = Math.Clamp((int)Hearth.Width(_shownCloseLabel, 0.80f) + 34, 124, 180);
		int footerH = 42;
		_closeBtn = new Rectangle(contentX + contentW - closeBtnW, contentY + contentH - footerH, closeBtnW, footerH);

		bool wideLayout = contentW >= 540;
		int mainTop = contentY;
		int mainBottom = _closeBtn.Y - 14;
		int mainH = Math.Max(140, mainBottom - mainTop);

		if (wideLayout)
		{
			int sheetW = Math.Clamp((int)(contentW * 0.42f), 210, 276);
			int sheetH = Math.Min(mainH, (int)(sheetW * 1.24f));
			_sheetRect = new Rectangle(contentX, mainTop + Math.Max(0, (mainH - sheetH) / 2), sheetW, sheetH);
			int artX = _sheetRect.Right + 18;
			_articleRect = new Rectangle(artX, mainTop, Math.Max(160, contentX + contentW - artX), mainH);
		}
		else
		{
			int sheetH = Math.Clamp((int)(mainH * 0.36f), 120, 170);
			_sheetRect = new Rectangle(contentX, mainTop, contentW, sheetH);
			_articleRect = new Rectangle(contentX, _sheetRect.Bottom + 12, contentW, Math.Max(100, mainBottom - (_sheetRect.Bottom + 12)));
		}

		string issue = string.IsNullOrWhiteSpace(_dto.IssueTitle)
			? Tr.Get("court.newspaper.defaultIssue", "《鹈鹕镇周报》头版特刊")
			: ShellText.Clean(_dto.IssueTitle);
		string headline = string.IsNullOrWhiteSpace(_dto.Headline)
			? Tr.Get("court.newspaper.defaultHeadline", "鹈鹕镇广场听证案顺利结案")
			: ShellText.Clean(_dto.Headline);
		string subhead = string.IsNullOrWhiteSpace(_dto.Subhead)
			? Tr.Get("court.newspaper.defaultSubhead", "镇民围观见证公开质证，木刻版面正同步排版")
			: ShellText.Clean(_dto.Subhead);
		string body = string.IsNullOrWhiteSpace(_dto.BodyParagraph)
			? Tr.Get("court.newspaper.defaultBody", "本日鹈鹕镇围绕镇民秩序与事实证据完成公开听证。镇长刘易斯与到场镇民已记录本次裁决要点，完整头版印张将于稍后送达镇民信箱与法庭档案柜。")
			: ShellText.Clean(_dto.BodyParagraph);
		string sealTag = string.IsNullOrWhiteSpace(_dto.SealTag)
			? ResolveDefaultSealTag(_dto.SealKindInt)
			: ShellText.Clean(_dto.SealTag);

		int wrapW = Math.Max(80, _articleRect.Width - 24);
		_shownIssueTitle = Hearth.Truncate(issue, wrapW, 0.74f);
		_shownSealTag = Hearth.Truncate(sealTag, Math.Max(80, _closeBtn.X - contentX - 64), 0.76f);
		_shownMastheadShort = Hearth.Truncate(Tr.Get("court.newspaper.mastheadShort", "PELICAN GAZETTE"), Math.Max(60, _sheetRect.Width - 32), 0.65f);

		int sealW = Math.Min(Math.Max(136, Hearth.TagWidth(_shownSealTag, 0.76f) + 34), Math.Max(136, _closeBtn.X - contentX - 12));
		_sealRect = new Rectangle(contentX, _closeBtn.Y + 2, sealW, 38);

		_headlineLines.Clear();
		_headlineLines.AddRange(Hearth.WrapLines(headline, wrapW, 0.90f));

		_subheadLines.Clear();
		_subheadLines.AddRange(Hearth.WrapLines(subhead, wrapW, 0.76f));

		_bodyLines.Clear();
		_bodyLines.AddRange(Hearth.WrapLines(body, wrapW, 0.78f, paragraphGap: true));
		_bodyScroll = 0;

		RebuildFocusChain();
	}

	private void RebuildFocusChain()
	{
		allClickableComponents = new List<ClickableComponent>(2);
		ClickableComponent closeComp = new ClickableComponent(_closeBtn, "newspaper_close") { myID = IdFooterClose };
		if (upperRightCloseButton != null)
		{
			upperRightCloseButton.downNeighborID = IdFooterClose;
			closeComp.upNeighborID = IdClose;
			allClickableComponents.Add(upperRightCloseButton);
		}
		allClickableComponents.Add(closeComp);

		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			currentlySnappedComponent = closeComp;
		}
	}

	public override void snapToDefaultClickableComponent()
	{
		currentlySnappedComponent = getComponentWithID(IdFooterClose) ?? upperRightCloseButton;
		if (currentlySnappedComponent != null)
		{
			snapCursorToCurrentSnappedComponent();
		}
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if ((upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y)) || _closeBtn.Contains(x, y))
		{
			CloseMenu();
		}
	}

	public override void receiveScrollWheelAction(int direction)
	{
		_bodyScroll = Math.Max(0, _bodyScroll + (direction < 0 ? 1 : -1));
	}

	public override void receiveKeyPress(Keys key)
	{
		if (key == Keys.Escape || key == Keys.Enter)
		{
			CloseMenu();
		}
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (button == Buttons.B || (button == Buttons.A && Game1.options.gamepadControls))
		{
			CloseMenu();
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());
		if (_getLatest != null && ++_pollCounter >= 20)
		{
			_pollCounter = 0;
			CourtNewspaperDto latest = SafeGetLatest();
			if (!string.Equals(latest.ImagePath, _dto.ImagePath, StringComparison.Ordinal)
				|| !string.Equals(latest.Headline, _dto.Headline, StringComparison.Ordinal)
				|| !string.Equals(latest.BodyParagraph, _dto.BodyParagraph, StringComparison.Ordinal))
			{
				_dto = latest;
				_texAttempted = false;
				TryLoadTexture();
				Layout();
			}
			else if (_cachedTex == null && !string.IsNullOrWhiteSpace(_dto.ImagePath))
			{
				_texAttempted = false;
				TryLoadTexture();
			}
		}
	}

	public override void draw(SpriteBatch b)
	{
		string prevSkin = Hearth.PushSkin("cottage");
		try
		{
			int uiVw = Math.Max(1, Game1.uiViewport.Width);
			int uiVh = Math.Max(1, Game1.uiViewport.Height);
			b.Draw(Game1.fadeToBlackRect, new Rectangle(0, 0, uiVw, uiVh), Color.Black * 0.48f);

			Hearth.WoodFrame(b, _panel);
			FrameDecor.DrawSmall(b, _panel);

			DrawNewspaperSheet(b);
			DrawArticleColumn(b);
			DrawSealPill(b);

			bool hoverClose = _closeBtn.Contains(Game1.getMouseX(), Game1.getMouseY()) || currentlySnappedComponent?.myID == IdFooterClose;
			Hearth.PressPlate(b, _closeBtn, _shownCloseLabel, primary: true, hover: hoverClose, scale: 0.80f);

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

	private void DrawNewspaperSheet(SpriteBatch b)
	{
		Hearth.CastShadow(b, _sheetRect, 6, 4);
		Hearth.Bordered(b, _sheetRect, SepiaPaper, Hearth.Bark, 6, 3);
		Rectangle inner = Hearth.Inflate(_sheetRect, -8);

		if (_cachedTex != null && !_cachedTex.IsDisposed && _cachedTex.Width > 0 && _cachedTex.Height > 0)
		{
			float scale = Math.Min((float)inner.Width / _cachedTex.Width, (float)inner.Height / _cachedTex.Height);
			int dw = Math.Max(1, (int)MathF.Round(_cachedTex.Width * scale));
			int dh = Math.Max(1, (int)MathF.Round(_cachedTex.Height * scale));
			Rectangle dest = new Rectangle(inner.Center.X - dw / 2, inner.Center.Y - dh / 2, dw, dh);
			b.Draw(_cachedTex, dest, Color.White);
			return;
		}

		// 程序化复古棕褐色半色调报版兜底（Texture2D 尚未落盘时展示）
		Hearth.Fill(b, inner, SepiaPaper);
		for (int py = inner.Y; py < inner.Bottom; py += 6)
		{
			for (int px = inner.X; px < inner.Right; px += 6)
			{
				if ((Hearth.Speckle(px / 6, py / 6) & 7) == 0)
				{
					Hearth.Fill(b, new Rectangle(px, py, 2, 2), SepiaPaperEdge * 0.45f);
				}
			}
		}

		Rectangle masthead = new Rectangle(inner.X + 4, inner.Y + 4, inner.Width - 8, 22);
		Hearth.Fill(b, masthead, SepiaInk);
		Hearth.InkMiddle(b, _shownMastheadShort, masthead, SepiaPaper, 0.65f);

		int woodcutY = masthead.Bottom + 8;
		int woodcutH = Math.Max(48, Math.Min(120, inner.Height / 2));
		Rectangle woodcut = new Rectangle(inner.X + 6, woodcutY, inner.Width - 12, woodcutH);
		Hearth.Bordered(b, woodcut, SepiaWoodcutBg, SepiaInkMuted, 4, 2);

		// 半色调网点底纹 + 中央天平/印章木刻剪影
		for (int sy = woodcut.Y + 6; sy < woodcut.Bottom - 6; sy += 6)
		{
			for (int sx = woodcut.X + 6; sx < woodcut.Right - 6; sx += 6)
			{
				if (((sx + sy) / 6 & 1) == 0)
				{
					Hearth.Fill(b, new Rectangle(sx, sy, 2, 2), SepiaInkMuted * 0.25f);
				}
			}
		}
		AppIcons.Court.DrawIn(b, Hearth.Inflate(woodcut, -10), 0.92f);

		// 报版双栏铅字排印横纹
		int colTop = woodcut.Bottom + 10;
		int colW = Math.Max(20, (inner.Width - 18) / 2);
		int leftX = inner.X + 6;
		int rightX = leftX + colW + 6;
		for (int ly = colTop; ly + 4 < inner.Bottom - 8; ly += 9)
		{
			int w1 = ((Hearth.Speckle(ly, 1) & 3) == 0) ? colW * 3 / 4 : colW;
			int w2 = ((Hearth.Speckle(ly, 2) & 3) == 0) ? colW * 2 / 3 : colW;
			Hearth.Fill(b, new Rectangle(leftX, ly, w1, 3), SepiaInkMuted * 0.65f);
			Hearth.Fill(b, new Rectangle(rightX, ly, w2, 3), SepiaInkMuted * 0.65f);
		}
	}

	private void DrawArticleColumn(SpriteBatch b)
	{
		Hearth.CardSlip(b, _articleRect, fill: Hearth.Slip);
		int ax = _articleRect.X + 12;
		int aw = Math.Max(60, _articleRect.Width - 24);
		int y = _articleRect.Y + 12;

		Hearth.Ink(b, _shownIssueTitle, new Vector2(ax, y), SepiaInkMuted, 0.74f);
		y += Hearth.LineHeight(0.74f) + 4;
		Hearth.Fill(b, new Rectangle(ax, y, aw, 2), Hearth.Bark);
		Hearth.Fill(b, new Rectangle(ax, y + 4, aw, 1), Hearth.Seam);
		y += 10;

		int headLh = Hearth.LineHeight(0.90f);
		for (int i = 0; i < _headlineLines.Count; i++)
		{
			if (_headlineLines[i].Length > 0)
			{
				Hearth.InkBold(b, _headlineLines[i], new Vector2(ax, y), SepiaInk, 0.90f);
			}
			y += headLh;
		}
		y += 6;

		int subLh = Hearth.LineHeight(0.76f);
		for (int i = 0; i < _subheadLines.Count; i++)
		{
			Hearth.Ink(b, _subheadLines[i], new Vector2(ax, y), Hearth.QuillSoft, 0.76f);
			y += subLh;
		}
		y += 6;
		Hearth.Dotted(b, ax, y, aw);
		y += 8;

		int bodyLh = Hearth.LineHeight(0.78f);
		int availH = Math.Max(bodyLh, _articleRect.Bottom - 12 - y);
		int maxVisible = Math.Max(1, availH / bodyLh);
		_bodyScroll = Math.Clamp(_bodyScroll, 0, Math.Max(0, _bodyLines.Count - maxVisible));

		for (int i = 0; i < maxVisible && i + _bodyScroll < _bodyLines.Count; i++)
		{
			string line = _bodyLines[i + _bodyScroll];
			if (line.Length > 0)
			{
				Hearth.Ink(b, line, new Vector2(ax, y), Hearth.Quill, 0.78f);
			}
			y += bodyLh;
		}

		if (_bodyLines.Count > maxVisible)
		{
			int trackTop = _articleRect.Bottom - 12 - availH;
			Rectangle track = new Rectangle(_articleRect.Right - 8, trackTop, 4, availH);
			Hearth.Fill(b, track, Hearth.Seam);
			int thumbH = Math.Max(12, track.Height * maxVisible / _bodyLines.Count);
			int thumbY = track.Y + (track.Height - thumbH) * _bodyScroll / Math.Max(1, _bodyLines.Count - maxVisible);
			Hearth.Fill(b, new Rectangle(track.X, thumbY, track.Width, thumbH), Hearth.QuillPale);
		}
	}

	private void DrawSealPill(SpriteBatch b)
	{
		(PixelArt sealArt, Color fill, Color border, Color ink) = ResolveSealVisual(_dto.SealKindInt, _shownSealTag);
		Hearth.Bordered(b, _sealRect, fill, border, 8, 2);
		Rectangle iconBox = new Rectangle(_sealRect.X + 8, _sealRect.Center.Y - 12, 24, 24);
		sealArt.DrawIn(b, iconBox);
		Rectangle textBox = new Rectangle(iconBox.Right + 6, _sealRect.Y, Math.Max(20, _sealRect.Width - 42), _sealRect.Height);
		Hearth.InkMiddle(b, _shownSealTag, textBox, ink, 0.76f);
	}

	private static (PixelArt Art, Color Fill, Color Border, Color Ink) ResolveSealVisual(int kindInt, string sealTag)
	{
		if (sealTag.Contains("无罪", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("清白", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("Acquitted", StringComparison.OrdinalIgnoreCase))
		{
			return (SealAcquittedWreath, Hearth.LeafPale, Hearth.Leaf, Hearth.LeafDeep);
		}
		if (sealTag.Contains("神探", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("破案", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("勋章", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("Detective", StringComparison.OrdinalIgnoreCase))
		{
			return (SealDetectiveMedal, Hearth.Honey, Hearth.Amber, Hearth.Quill);
		}
		if (sealTag.Contains("通缉", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("惩戒", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("劳役", StringComparison.OrdinalIgnoreCase)
			|| sealTag.Contains("Wanted", StringComparison.OrdinalIgnoreCase))
		{
			return (SealWantedJailBars, Hearth.RosePale, Hearth.Berry, Hearth.Berry);
		}

		return kindInt switch
		{
			1 => (SealAcquittedWreath, Hearth.LeafPale, Hearth.Leaf, Hearth.LeafDeep),
			2 => (SealDetectiveMedal, Hearth.Honey, Hearth.Amber, Hearth.Quill),
			_ => (SealWantedJailBars, Hearth.RosePale, Hearth.Berry, Hearth.Berry)
		};
	}

	private static string ResolveDefaultSealTag(int kindInt) => kindInt switch
	{
		1 => Tr.Get("court.seal.acquitted", "无罪橄榄花环"),
		2 => Tr.Get("court.seal.detective", "神探破案勋章"),
		_ => Tr.Get("court.seal.wanted", "铁栏裁定通告")
	};

	private void CloseMenu()
	{
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
	}
}
