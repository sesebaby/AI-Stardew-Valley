using System;
using System.Collections.Generic;
using AISV.Core.Election;
using AISV.Core.Text;
using AISV.UI.Apps;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Election;

/// <summary>
/// 镇长竞选木质黑板开票与胜选三选一 Buff 弹窗（Warm Hearth 风格）。
/// 使用粉笔字与逐枚盖印的迷你木质村民头像牌展示开票悬念，绝不使用现代柱状图。
/// </summary>
public sealed class ElectionBallotMenu : IClickableMenu
{
	private const int IdClose = 100;
	private const int IdFastForward = 200;
	private const int IdBuffBase = 300;
	private const int IdConfirmBuff = 400;
	private const int IdFooterClose = 401;

	private static readonly Color ChalkboardSlate = new Color(38, 48, 42);
	private static readonly Color ChalkboardInner = new Color(46, 58, 50);
	private static readonly Color ChalkWhite = new Color(246, 242, 228);
	private static readonly Color ChalkMuted = new Color(204, 212, 194);
	private static readonly Color ChalkGold = new Color(255, 224, 134);

	private sealed class CandidateRowCache
	{
		public ElectionCandidateRowDto Data = null!;
		public string ShownName = "";
		public string CountText = "";
		public int VoteCount;
		public readonly List<ElectionBallotTokenDto> Tokens = new List<ElectionBallotTokenDto>(32);
	}

	private sealed class BuffOptionCache
	{
		public TownBuffKind Kind;
		public string Title = "";
		public string ShownTitle = "";
		public string Desc = "";
		public readonly List<string> DescLines = new List<string>(3);
		public Rectangle Bounds;
	}

	private readonly Func<ElectionBallotStateDto> _getState;
	private readonly Func<int, ElectionActionResult> _pickBuff;
	private readonly Dictionary<string, NPC?> _npcCache = new Dictionary<string, NPC?>(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _missedVoterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private readonly List<CandidateRowCache> _candidateRows = new List<CandidateRowCache>(6);
	private readonly BuffOptionCache[] _buffOptions =
	{
		new BuffOptionCache { Kind = TownBuffKind.SeedTaxWaiver },
		new BuffOptionCache { Kind = TownBuffKind.PavedLampsSpeed },
		new BuffOptionCache { Kind = TownBuffKind.CivicMedicalAid }
	};

	private ElectionBallotStateDto _state = ElectionBallotStateDto.Empty;
	private TownBuffKind _selectedBuff = TownBuffKind.SeedTaxWaiver;
	private TownBuffKind _confirmedBuff = TownBuffKind.None;

	private int _revealedCount;
	private double _revealTimer;
	private bool _tallyFinished;
	private bool _skippedAnimation;
	private int _pollCounter;

	private string _cachedTitle = "";
	private string _cachedSubtitle = "";
	private string _cachedWinnerBanner = "";
	private string _cachedSkipLabel = "";
	private string _cachedSuspenseBadge = "";
	private string _cachedBuffHeader = "";
	private string _cachedConfirmLabel = "";
	private string _cachedCloseLabel = "";
	private string _cachedActiveTag = "";
	private string _cachedLiveTicker = "";
	private string _cachedNpcWinNote = "";
	private string _feedbackText = "";
	private string _shownFeedbackText = "";
	private bool _feedbackOk = true;
	private int _feedbackUntilTicks;

	private Rectangle _panel;
	private Rectangle _page;
	private Rectangle _chalkboard;
	private Rectangle _chalkLedge;
	private Rectangle _skipBtn;
	private Rectangle _suspenseRect;
	private Rectangle _winnerBannerRect;
	private Rectangle _footerArea;
	private Rectangle _confirmBuffBtn;
	private Rectangle _footerCloseBtn;

	public ElectionBallotMenu(IElectionUiBridge bridge)
		: this(
			(bridge ?? throw new ArgumentNullException(nameof(bridge))).GetBallotState,
			bridge.PickWinnerBuff)
	{
	}

	public ElectionBallotMenu(
		Func<ElectionBallotStateDto> getState,
		Func<int, ElectionActionResult> pickBuff)
	{
		_getState = getState ?? throw new ArgumentNullException(nameof(getState));
		_pickBuff = pickBuff ?? throw new ArgumentNullException(nameof(pickBuff));

		PopulateNpcCache();
		SyncFromState(initial: true);
		Layout();
		if (Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
		Game1.playSound("bigSelect");
	}

	private void SyncFromState(bool initial)
	{
		ElectionBallotStateDto next;
		try
		{
			next = _getState() ?? ElectionBallotStateDto.Empty;
		}
		catch (Exception)
		{
			next = ElectionBallotStateDto.Empty;
		}

		bool structureChanged = initial
			|| !string.Equals(next.Title, _state.Title, StringComparison.Ordinal)
			|| !string.Equals(next.Subtitle, _state.Subtitle, StringComparison.Ordinal)
			|| !string.Equals(next.WinnerId, _state.WinnerId, StringComparison.Ordinal)
			|| next.IsPlayerWinner != _state.IsPlayerWinner
			|| next.Candidates.Count != _state.Candidates.Count
			|| next.BallotTokens.Count != _state.BallotTokens.Count
			|| !string.Equals(next.SelectedBuff, _state.SelectedBuff, StringComparison.Ordinal);

		_state = next;
		_confirmedBuff = ParseSelectedBuff(next.SelectedBuff);
		if (_confirmedBuff != TownBuffKind.None)
		{
			_selectedBuff = _confirmedBuff;
		}

		if (initial)
		{
			int total = next.BallotTokens.Count;
			if (next.IsTallyFinished && next.RevealedCount >= total)
			{
				_revealedCount = total;
				_tallyFinished = true;
			}
			else
			{
				_revealedCount = Math.Clamp(next.RevealedCount, 0, total);
				_tallyFinished = total == 0 || _revealedCount >= total;
			}
		}
		else if (next.IsTallyFinished && _skippedAnimation)
		{
			_revealedCount = next.BallotTokens.Count;
			_tallyFinished = true;
		}

		if (structureChanged)
		{
			RebuildTokenBuckets();
			Layout();
		}
		else
		{
			RefreshVoteCounts();
		}
	}

	private static TownBuffKind ParseSelectedBuff(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw))
		{
			return TownBuffKind.None;
		}
		string t = raw.Trim();
		if (Enum.TryParse<TownBuffKind>(t, ignoreCase: true, out TownBuffKind parsed) && parsed != TownBuffKind.None)
		{
			return parsed;
		}
		if (t.Contains("种子", StringComparison.OrdinalIgnoreCase) || t.Contains("Seed", StringComparison.OrdinalIgnoreCase))
		{
			return TownBuffKind.SeedTaxWaiver;
		}
		if (t.Contains("路灯", StringComparison.OrdinalIgnoreCase) || t.Contains("铺路", StringComparison.OrdinalIgnoreCase) || t.Contains("Paved", StringComparison.OrdinalIgnoreCase))
		{
			return TownBuffKind.PavedLampsSpeed;
		}
		if (t.Contains("医保", StringComparison.OrdinalIgnoreCase) || t.Contains("资助", StringComparison.OrdinalIgnoreCase) || t.Contains("Medical", StringComparison.OrdinalIgnoreCase))
		{
			return TownBuffKind.CivicMedicalAid;
		}
		return TownBuffKind.None;
	}

	private void RebuildTokenBuckets()
	{
		_candidateRows.Clear();
		_missedVoterKeys.Clear();
		if (_npcCache.Count == 0)
		{
			PopulateNpcCache();
		}
		Dictionary<string, CandidateRowCache> byId = new Dictionary<string, CandidateRowCache>(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < _state.Candidates.Count; i++)
		{
			ElectionCandidateRowDto cand = _state.Candidates[i];
			if (cand == null) continue;
			CandidateRowCache row = new CandidateRowCache
			{
				Data = cand,
				ShownName = ShellText.Clean(cand.Name)
			};
			_candidateRows.Add(row);
			if (!string.IsNullOrWhiteSpace(cand.Id))
			{
				byId[cand.Id] = row;
			}
		}

		int total = _state.BallotTokens.Count;
		for (int i = 0; i < total; i++)
		{
			ElectionBallotTokenDto token = _state.BallotTokens[i];
			if (token == null) continue;
			if (!string.IsNullOrWhiteSpace(token.VoterNpc))
			{
				ResolveOrCacheNpc(token.VoterNpc);
			}
			if (byId.TryGetValue(token.CandidateId, out CandidateRowCache? bucket))
			{
				bucket.Tokens.Add(token);
			}
		}

		RefreshVoteCounts();
	}

	private void RefreshVoteCounts()
	{
		for (int i = 0; i < _candidateRows.Count; i++)
		{
			_candidateRows[i].VoteCount = 0;
		}

		int limit = Math.Clamp(_revealedCount, 0, _state.BallotTokens.Count);
		for (int i = 0; i < limit; i++)
		{
			ElectionBallotTokenDto token = _state.BallotTokens[i];
			for (int c = 0; c < _candidateRows.Count; c++)
			{
				if (string.Equals(_candidateRows[c].Data.Id, token.CandidateId, StringComparison.OrdinalIgnoreCase))
				{
					_candidateRows[c].VoteCount += Math.Max(1, token.WeightScore);
					break;
				}
			}
		}

		for (int i = 0; i < _candidateRows.Count; i++)
		{
			_candidateRows[i].CountText = Tr.Get("election.ballot.voteCount", "{{n}} 票", ("n", _candidateRows[i].VoteCount));
		}

		if (limit > 0 && !_tallyFinished)
		{
			ElectionBallotTokenDto last = _state.BallotTokens[limit - 1];
			string voterName = ResolveVoterDisplay(last.VoterNpc);
			string candName = ResolveCandidateDisplay(last.CandidateId);
			_cachedLiveTicker = Hearth.Truncate(
				Tr.Get("election.ballot.liveCast", "唱票：{{voter}} 投给 {{cand}}", ("voter", voterName), ("cand", candName)),
				Math.Max(100, _footerArea.Width - _footerCloseBtn.Width - 20), 0.78f);
		}
		else if (!_tallyFinished)
		{
			_cachedLiveTicker = Hearth.Truncate(
				Tr.Get("election.ballot.waitingCast", "木质选票正在依次上板，等待唱票揭晓…"),
				Math.Max(100, _footerArea.Width - _footerCloseBtn.Width - 20), 0.78f);
		}
		else
		{
			_cachedLiveTicker = "";
		}
	}

	private string ResolveVoterDisplay(string? npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return Tr.Get("election.ballot.voterFallback", "镇民");
		}
		NPC? npc = ResolveOrCacheNpc(npcId);
		if (npc != null)
		{
			return !string.IsNullOrWhiteSpace(npc.displayName) ? npc.displayName : npc.Name;
		}
		return ShellText.Clean(npcId);
	}

	private string ResolveCandidateDisplay(string? candId)
	{
		for (int i = 0; i < _candidateRows.Count; i++)
		{
			if (string.Equals(_candidateRows[i].Data.Id, candId, StringComparison.OrdinalIgnoreCase))
			{
				return _candidateRows[i].ShownName;
			}
		}
		return ShellText.Clean(candId);
	}

	private void PopulateNpcCache()
	{
		try
		{
			Utility.ForEachCharacter(n =>
			{
				if (n == null)
				{
					return true;
				}
				if (!string.IsNullOrWhiteSpace(n.Name))
				{
					_npcCache.TryAdd(n.Name.Trim(), n);
				}
				if (!string.IsNullOrWhiteSpace(n.displayName))
				{
					_npcCache.TryAdd(n.displayName.Trim(), n);
				}
				return true;
			});
		}
		catch (Exception)
		{
			// 无游戏世界上下文（如测试环境）时静默跳过预填充
		}
	}

	private NPC? ResolveOrCacheNpc(string? voterKey)
	{
		if (string.IsNullOrWhiteSpace(voterKey))
		{
			return null;
		}
		string key = voterKey.Trim();
		if (_npcCache.TryGetValue(key, out NPC? cached))
		{
			return cached;
		}
		if (_missedVoterKeys.Contains(key))
		{
			return null;
		}
		NPC? found = ResolveNpc(key);
		if (found != null)
		{
			_npcCache[key] = found;
			if (!string.IsNullOrWhiteSpace(found.Name))
			{
				_npcCache.TryAdd(found.Name.Trim(), found);
			}
			if (!string.IsNullOrWhiteSpace(found.displayName))
			{
				_npcCache.TryAdd(found.displayName.Trim(), found);
			}
			return found;
		}
		_missedVoterKeys.Add(key);
		return null;
	}

	private static Texture2D? TryGetPortrait(NPC? npc)
	{
		if (npc == null)
		{
			return null;
		}
		try
		{
			return npc.Portrait is { IsDisposed: false } sheet ? sheet : null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static NPC? ResolveNpc(string id)
	{
		try
		{
			return Game1.getCharacterFromName(id.Trim(), mustBeVillager: false);
		}
		catch (Exception)
		{
			return null;
		}
	}

	private void Layout()
	{
		int uiVw = Math.Max(480, Game1.uiViewport.Width);
		int uiVh = Math.Max(360, Game1.uiViewport.Height);
		bool showBuffPicker = _tallyFinished && _state.IsPlayerWinner;

		int w = Math.Min(820, Math.Max(460, uiVw - 40));
		int maxH = showBuffPicker ? 688 : 580;
		int h = Math.Min(maxH, Math.Max(380, uiVh - 40));
		int x = (uiVw - w) / 2;
		int y = (uiVh - h) / 2;

		xPositionOnScreen = x;
		yPositionOnScreen = y;
		width = w;
		height = h;
		_panel = new Rectangle(x, y, w, h);
		_page = Hearth.Inflate(_panel, -Hearth.WindowBorder);

		int headerLh = Hearth.LineHeight(0.84f);
		int titleLh = Hearth.LineHeight(0.80f);
		int descLh = Hearth.LineHeight(0.70f);
		int minBuffFooterH = headerLh + 2 + (6 + titleLh + 8 + 3 * descLh + 6) + 6 + 38;
		int footerH = showBuffPicker ? Math.Max(228, minBuffFooterH) : 58;
		int pad = 12;
		int boardTop = _page.Y + 10;
		int boardH = Math.Max(180, _page.Height - 20 - footerH - 12);

		_chalkboard = new Rectangle(_page.X + pad, boardTop, _page.Width - pad * 2, boardH);
		_chalkLedge = new Rectangle(_chalkboard.X - 4, _chalkboard.Bottom - 12, _chalkboard.Width + 8, 14);
		_footerArea = new Rectangle(_page.X + pad, _chalkboard.Bottom + 12, _page.Width - pad * 2, Math.Max(44, _page.Bottom - 10 - (_chalkboard.Bottom + 12)));

		upperRightCloseButton = new ClickableTextureComponent(
			new Rectangle(_chalkboard.Right - 42, _chalkboard.Y + 10, 32, 32),
			Game1.mouseCursors, new Rectangle(337, 494, 12, 12), 2.6f) { myID = IdClose };

		_cachedSkipLabel = Tr.Get("election.ballot.skip", "立即揭晓");
		_cachedSuspenseBadge = Tr.Get("election.ballot.suspenseBadge", "最后三票悬念...");
		_cachedConfirmLabel = Tr.Get("election.ballot.confirmBuff", "选择生效");
		_cachedCloseLabel = Tr.Get("election.ballot.close", "关闭");
		_cachedActiveTag = Tr.Get("election.ballot.activeBuff", "已生效");

		int rightAnchor = upperRightCloseButton.bounds.X - 10;
		int skipW = Math.Clamp((int)Hearth.Width(_cachedSkipLabel, 0.76f) + 28, 108, 160);
		_skipBtn = new Rectangle(rightAnchor - skipW, _chalkboard.Y + 10, skipW, 34);

		int susW = Hearth.TagWidth(_cachedSuspenseBadge, 0.72f);
		_suspenseRect = new Rectangle(_skipBtn.X - 8 - susW, _chalkboard.Y + 10, susW, 32);

		string winnerName = string.IsNullOrWhiteSpace(_state.WinnerName)
			? ResolveCandidateDisplay(_state.WinnerId)
			: ShellText.Clean(_state.WinnerName);
		_cachedWinnerBanner = Hearth.Truncate(
			Tr.Get("election.ballot.winnerBanner", "当选镇长：{{name}}", ("name", winnerName)),
			Math.Max(120, _chalkboard.Width / 2 - 44), 0.80f);
		int bannerW = Math.Clamp((int)Hearth.Width(_cachedWinnerBanner, 0.80f) + 64, 180, _chalkboard.Width / 2);
		_winnerBannerRect = new Rectangle(rightAnchor - bannerW, _chalkboard.Y + 8, bannerW, 38);

		int titleMaxW = Math.Max(100, (_tallyFinished ? _winnerBannerRect.X : _suspenseRect.X) - _chalkboard.X - 24);
		string rawTitle = string.IsNullOrWhiteSpace(_state.Title) ? Tr.Get("election.ballot.title", "鹈鹕镇广场开票黑板") : ShellText.Clean(_state.Title);
		string rawSub = string.IsNullOrWhiteSpace(_state.Subtitle) ? Tr.Get("election.ballot.subtitle", "每枚木牌代表一位镇民的真实投票倾向") : ShellText.Clean(_state.Subtitle);
		_cachedTitle = Hearth.Truncate(rawTitle, titleMaxW, 0.94f);
		_cachedSubtitle = Hearth.Truncate(rawSub, titleMaxW, 0.72f);

		int labelW = Math.Clamp(_chalkboard.Width * 28 / 100, 148, 210);
		for (int i = 0; i < _candidateRows.Count; i++)
		{
			_candidateRows[i].ShownName = Hearth.Truncate(
				ShellText.Clean(_candidateRows[i].Data.Name),
				Math.Max(50, labelW - 22), 0.82f);
		}

		// Footer layout
		int closeW = Math.Clamp((int)Hearth.Width(_cachedCloseLabel, 0.80f) + 32, 92, 136);
		int btnH = showBuffPicker ? 38 : 40;
		_footerCloseBtn = new Rectangle(_footerArea.Right - closeW, _footerArea.Bottom - btnH, closeW, btnH);

		if (showBuffPicker)
		{
			_cachedBuffHeader = Hearth.Truncate(
				Tr.Get("election.ballot.pickBuffHeader", "胜选镇政特权 · 三选一立即全镇生效"),
				_footerArea.Width, 0.84f);

			_buffOptions[0].Title = Tr.Get("election.buff.seedTitle", "免种子税");
			_buffOptions[0].Desc = Tr.Get("election.buff.seedDesc", "皮埃尔杂货店与小超市购买种子免税优惠");
			_buffOptions[1].Title = Tr.Get("election.buff.roadTitle", "铺路提速+夜间路灯");
			_buffOptions[1].Desc = Tr.Get("election.buff.roadDesc", "全镇主路移速提升，夜晚广场与主道点亮路灯");
			_buffOptions[2].Title = Tr.Get("election.buff.medTitle", "晕倒医保+贫困资助");
			_buffOptions[2].Desc = Tr.Get("election.buff.medDesc", "体力耗尽晕倒全免治疗费，并补贴困难农庄");

			int gap = 10;
			int cardW = (_footerArea.Width - gap * 2) / 3;
			int cardY = _footerArea.Y + headerLh + 2;
			int cardH = _footerArea.Height >= 214
				? Math.Max(136, _footerCloseBtn.Y - 6 - cardY)
				: Math.Max(82, _footerCloseBtn.Y - 6 - cardY);
			int tagReserve = Hearth.TagWidth(_cachedActiveTag, 0.66f) + 12;
			int dyOffset = 6 + titleLh + 8;
			int maxFitLines = Math.Max(1, (cardH - dyOffset - 6) / Math.Max(1, descLh));
			int lineCap = Math.Min(3, maxFitLines);

			for (int i = 0; i < 3; i++)
			{
				int cw = i == 2 ? _footerArea.Width - (cardW + gap) * 2 : cardW;
				BuffOptionCache opt = _buffOptions[i];
				opt.Bounds = new Rectangle(_footerArea.X + i * (cardW + gap), cardY, cw, cardH);
				int reserve = opt.Kind == _confirmedBuff ? tagReserve : 0;
				opt.ShownTitle = Hearth.Truncate(opt.Title, Math.Max(40, cw - 20 - reserve), 0.80f);
				opt.DescLines.Clear();
				int wrapW = Math.Max(50, cw - 20);
				List<string> wrapped = Hearth.WrapLines(opt.Desc, wrapW, 0.70f);
				if (wrapped.Count <= lineCap)
				{
					opt.DescLines.AddRange(wrapped);
				}
				else
				{
					for (int l = 0; l < lineCap - 1; l++)
					{
						opt.DescLines.Add(wrapped[l]);
					}
					string tail = string.Join(" ", wrapped.GetRange(lineCap - 1, wrapped.Count - (lineCap - 1)));
					string truncated = Hearth.Truncate(tail, wrapW, 0.70f);
					if (!truncated.EndsWith("…", StringComparison.Ordinal))
					{
						truncated = Hearth.Truncate(truncated + "…", wrapW, 0.70f);
					}
					opt.DescLines.Add(truncated);
				}
			}

			int confirmW = Math.Clamp((int)Hearth.Width(_cachedConfirmLabel, 0.80f) + 34, 120, 176);
			_confirmBuffBtn = new Rectangle(_footerCloseBtn.X - 10 - confirmW, _footerCloseBtn.Y, confirmW, btnH);
		}
		else
		{
			_confirmBuffBtn = Rectangle.Empty;
			for (int i = 0; i < 3; i++)
			{
				_buffOptions[i].Bounds = Rectangle.Empty;
			}
			_cachedNpcWinNote = Hearth.Truncate(
				Tr.Get("election.ballot.npcWinNote", "新任镇长 {{name}} 已赢得本轮民意，镇政公告牌将同步更新。", ("name", winnerName)),
				Math.Max(100, _footerCloseBtn.X - _footerArea.X - 16), 0.78f);
		}

		if (_feedbackText.Length > 0 && _confirmBuffBtn.Width > 0)
		{
			_shownFeedbackText = Hearth.Truncate(_feedbackText, Math.Max(60, _confirmBuffBtn.X - _footerArea.X - 12), 0.74f);
		}

		RefreshVoteCounts();
		RebuildFocusChain();
	}

	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		List<List<ClickableComponent>> rows = new List<List<ClickableComponent>>();
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new ClickableComponent(bounds, name) { myID = id };

		List<ClickableComponent> topRow = new List<ClickableComponent>();
		if (!_tallyFinished)
		{
			topRow.Add(Comp(IdFastForward, _skipBtn, "ballotSkip"));
		}
		if (upperRightCloseButton != null)
		{
			topRow.Add(upperRightCloseButton);
		}
		if (topRow.Count > 0)
		{
			rows.Add(topRow);
		}

		if (_tallyFinished && _state.IsPlayerWinner)
		{
			List<ClickableComponent> buffRow = new List<ClickableComponent>(3);
			for (int i = 0; i < 3; i++)
			{
				if (_buffOptions[i].Bounds.Width > 0)
				{
					buffRow.Add(Comp(IdBuffBase + i, _buffOptions[i].Bounds, "ballotBuff_" + i));
				}
			}
			if (buffRow.Count > 0)
			{
				rows.Add(buffRow);
			}
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdConfirmBuff, _confirmBuffBtn, "ballotConfirmBuff"),
				Comp(IdFooterClose, _footerCloseBtn, "ballotClose")
			});
		}
		else
		{
			rows.Add(new List<ClickableComponent>
			{
				Comp(IdFooterClose, _footerCloseBtn, "ballotClose")
			});
		}

		allClickableComponents = new List<ClickableComponent>();
		for (int r = 0; r < rows.Count; r++)
		{
			List<ClickableComponent> row = rows[r];
			for (int c = 0; c < row.Count; c++)
			{
				ClickableComponent cur = row[c];
				cur.leftNeighborID = c > 0 ? row[c - 1].myID : -1;
				cur.rightNeighborID = c + 1 < row.Count ? row[c + 1].myID : -1;
				cur.upNeighborID = r > 0 ? ClosestByX(rows[r - 1], cur.bounds.Center.X).myID : -1;
				cur.downNeighborID = r + 1 < rows.Count ? ClosestByX(rows[r + 1], cur.bounds.Center.X).myID : -1;
				allClickableComponents.Add(cur);
			}
		}

		if (prevId >= 0)
		{
			currentlySnappedComponent = getComponentWithID(prevId);
		}
		if (currentlySnappedComponent == null && Game1.options.gamepadControls && Game1.options.SnappyMenus)
		{
			snapToDefaultClickableComponent();
		}
	}

	private static ClickableComponent ClosestByX(List<ClickableComponent> row, int centerX)
	{
		ClickableComponent best = row[0];
		int bestDist = Math.Abs(best.bounds.Center.X - centerX);
		for (int i = 1; i < row.Count; i++)
		{
			int d = Math.Abs(row[i].bounds.Center.X - centerX);
			if (d < bestDist)
			{
				best = row[i];
				bestDist = d;
			}
		}
		return best;
	}

	public override void snapToDefaultClickableComponent()
	{
		if (allClickableComponents == null || allClickableComponents.Count == 0)
		{
			return;
		}
		int targetId = !_tallyFinished ? IdFastForward : (_state.IsPlayerWinner ? IdConfirmBuff : IdFooterClose);
		currentlySnappedComponent = getComponentWithID(targetId) ?? allClickableComponents[0];
		snapCursorToCurrentSnappedComponent();
	}

	public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
	{
		base.gameWindowSizeChanged(oldBounds, newBounds);
		Layout();
	}

	public override void receiveLeftClick(int x, int y, bool playSound = true)
	{
		if (upperRightCloseButton != null && upperRightCloseButton.containsPoint(x, y))
		{
			CloseMenu();
			return;
		}
		if (_footerCloseBtn.Contains(x, y))
		{
			CloseMenu();
			return;
		}
		if (!_tallyFinished && _skipBtn.Contains(x, y))
		{
			FastForwardReveal();
			return;
		}
		if (_tallyFinished && _state.IsPlayerWinner)
		{
			for (int i = 0; i < 3; i++)
			{
				if (_buffOptions[i].Bounds.Contains(x, y))
				{
					_selectedBuff = _buffOptions[i].Kind;
					Game1.playSound("smallSelect");
					return;
				}
			}
			if (_confirmBuffBtn.Contains(x, y))
			{
				ConfirmSelectedBuff();
			}
		}
	}

	public override void receiveKeyPress(Keys key)
	{
		if (key == Keys.Escape)
		{
			CloseMenu();
			return;
		}
		if (key == Keys.Space || key == Keys.X)
		{
			if (!_tallyFinished)
			{
				FastForwardReveal();
			}
			return;
		}
		if (key == Keys.Enter && _tallyFinished)
		{
			if (_state.IsPlayerWinner && currentlySnappedComponent?.myID != IdFooterClose)
			{
				ConfirmSelectedBuff();
			}
			else
			{
				CloseMenu();
			}
		}
	}

	public override void receiveGamePadButton(Buttons button)
	{
		if (button == Buttons.B)
		{
			CloseMenu();
			return;
		}
		if (button == Buttons.X && !_tallyFinished)
		{
			FastForwardReveal();
			return;
		}
		if (button == Buttons.A && Game1.options.gamepadControls)
		{
			int id = currentlySnappedComponent?.myID ?? -1;
			if (id == IdFastForward && !_tallyFinished)
			{
				FastForwardReveal();
			}
			else if (id >= IdBuffBase && id < IdBuffBase + 3 && _tallyFinished && _state.IsPlayerWinner)
			{
				_selectedBuff = _buffOptions[id - IdBuffBase].Kind;
				Game1.playSound("smallSelect");
			}
			else if (id == IdConfirmBuff && _tallyFinished && _state.IsPlayerWinner)
			{
				ConfirmSelectedBuff();
			}
			else if (id == IdFooterClose || id == IdClose)
			{
				CloseMenu();
			}
		}
	}

	public override void update(GameTime time)
	{
		base.update(time);
		upperRightCloseButton?.tryHover(Game1.getMouseX(), Game1.getMouseY());

		if (++_pollCounter >= 12)
		{
			_pollCounter = 0;
			SyncFromState(initial: false);
		}

		if (!_tallyFinished)
		{
			int total = _state.BallotTokens.Count;
			if (_revealedCount >= total)
			{
				CompleteTallyAnimation();
				return;
			}

			ElectionBallotTokenDto nextToken = _state.BallotTokens[_revealedCount];
			bool isSuspense = nextToken.IsSuspenseTail || _revealedCount >= Math.Max(0, total - 3);
			double intervalSec = isSuspense ? 0.62 : 0.11;
			_revealTimer += time.ElapsedGameTime.TotalSeconds;
			if (_revealTimer >= intervalSec)
			{
				_revealTimer = 0;
				_revealedCount++;
				RefreshVoteCounts();
				Game1.playSound(_revealedCount >= total ? "coin" : (isSuspense ? "thudStep" : "woodyStep"));
				if (_revealedCount >= total)
				{
					CompleteTallyAnimation();
				}
			}
		}
	}

	private void FastForwardReveal()
	{
		_skippedAnimation = true;
		_revealedCount = _state.BallotTokens.Count;
		RefreshVoteCounts();
		CompleteTallyAnimation();
	}

	private void CompleteTallyAnimation()
	{
		if (_tallyFinished)
		{
			return;
		}
		_tallyFinished = true;
		Game1.playSound(_state.IsPlayerWinner ? "reward" : "drumkit6");
		Layout();
	}

	private void ConfirmSelectedBuff()
	{
		ElectionActionResult res = _pickBuff((int)_selectedBuff);
		_feedbackOk = res.Ok;
		_feedbackText = string.IsNullOrWhiteSpace(res.Message)
			? (res.Ok ? Tr.Get("election.ballot.buffApplied", "镇政特权已生效！") : Tr.Get("election.ballot.buffFail", "暂时无法启用该特权"))
			: ShellText.Clean(res.Message);
		_shownFeedbackText = _confirmBuffBtn.Width > 0
			? Hearth.Truncate(_feedbackText, Math.Max(60, _confirmBuffBtn.X - _footerArea.X - 12), 0.74f)
			: _feedbackText;
		_feedbackUntilTicks = Game1.ticks + 220;

		if (res.Ok)
		{
			_confirmedBuff = _selectedBuff;
			Game1.playSound("reward");
			SyncFromState(initial: false);
		}
		else
		{
			Game1.playSound("cancel");
		}
	}

	private void CloseMenu()
	{
		Game1.playSound("bigDeSelect");
		exitThisMenu(playSound: false);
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
			DrawChalkboard(b);
			DrawFooter(b);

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

	private void DrawChalkboard(SpriteBatch b)
	{
		// 橡木边框 + 深墨绿粉笔黑板面
		Hearth.Bordered(b, _chalkboard, ChalkboardSlate, Hearth.Bark, 8, 4);
		Hearth.Fill(b, new Rectangle(_chalkboard.X + 8, _chalkboard.Y + 6, _chalkboard.Width - 16, 2), ChalkboardInner);

		Hearth.InkBold(b, _cachedTitle, new Vector2(_chalkboard.X + 16, _chalkboard.Y + 12), ChalkWhite, 0.94f);
		Hearth.Ink(b, _cachedSubtitle, new Vector2(_chalkboard.X + 16, _chalkboard.Y + 38), ChalkMuted, 0.72f);

		int total = _state.BallotTokens.Count;
		bool inSuspense = !_tallyFinished && _revealedCount < total && (_state.BallotTokens[_revealedCount].IsSuspenseTail || _revealedCount >= Math.Max(0, total - 3));
		if (!_tallyFinished)
		{
			if (inSuspense)
			{
				Hearth.Bordered(b, _suspenseRect, Hearth.Honey, Hearth.Amber, 8, 2);
				Hearth.InkMiddle(b, _cachedSuspenseBadge, _suspenseRect, Hearth.Quill, 0.72f);
			}
			bool skipHover = _skipBtn.Contains(Game1.getMouseX(), Game1.getMouseY()) || currentlySnappedComponent?.myID == IdFastForward;
			Hearth.PressPlate(b, _skipBtn, _cachedSkipLabel, primary: true, hover: skipHover, scale: 0.76f);
		}
		else
		{
			DrawWinnerRosetteBanner(b);
		}

		// 粉笔分割线
		int listTop = _chalkboard.Y + 64;
		Hearth.Fill(b, new Rectangle(_chalkboard.X + 14, listTop - 6, _chalkboard.Width - 28, 2), ChalkboardInner);

		int listBottom = _chalkLedge.Y - 8;
		int availH = Math.Max(48, listBottom - listTop);
		int count = _candidateRows.Count;
		if (count == 0)
		{
			Hearth.InkMiddle(b, Tr.Get("election.ballot.noCandidates", "暂无候选人投票数据"), new Rectangle(_chalkboard.X, listTop, _chalkboard.Width, availH), ChalkMuted, 0.82f);
		}
		else
		{
			int rowGap = count >= 5 && availH < 290 ? 4 : 6;
			int fittedRowH = (availH - rowGap * (count - 1)) / count;
			int rowH = Math.Max(32, Math.Min(80, fittedRowH));
			int labelW = Math.Clamp(_chalkboard.Width * 28 / 100, 148, 210);
			int tilesX = _chalkboard.X + 16 + labelW + 10;
			int tilesW = Math.Max(80, _chalkboard.Right - 16 - tilesX);

			for (int i = 0; i < count; i++)
			{
				CandidateRowCache row = _candidateRows[i];
				int ry = listTop + i * (rowH + rowGap);
				bool isWinner = _tallyFinished && string.Equals(row.Data.Id, _state.WinnerId, StringComparison.OrdinalIgnoreCase);

				Rectangle rowRect = new Rectangle(_chalkboard.X + 14, ry, _chalkboard.Width - 28, rowH);
				if (isWinner)
				{
					Hearth.FillRounded(b, rowRect, new Color(56, 72, 58), 6);
				}

				Color nameColor = isWinner ? ChalkGold : ChalkWhite;
				if (rowH >= 50)
				{
					int nameY = ry + (rowH >= 56 ? 3 : 2);
					int countY = ry + (rowH >= 56 ? 28 : Math.Max(22, rowH - 26));
					Hearth.InkBold(b, row.ShownName, new Vector2(rowRect.X + 8, nameY), nameColor, 0.82f);
					Hearth.Ink(b, row.CountText, new Vector2(rowRect.X + 8, countY), ChalkGold, 0.76f);
					int tallyX = rowRect.X + 8 + (int)MathF.Ceiling(Hearth.Width(row.CountText, 0.76f)) + 12;
					int maxTallyW = tilesX - 10 - tallyX;
					if (maxTallyW >= 16)
					{
						DrawChalkTallyStrokes(b, tallyX, countY + 6, Math.Min(row.VoteCount, 20), isWinner ? ChalkGold : ChalkMuted, maxTallyW);
					}
				}
				else
				{
					int textY = ry + Math.Max(2, (rowH - Hearth.LineHeight(0.82f)) / 2);
					int countW = (int)MathF.Ceiling(Hearth.Width(row.CountText, 0.76f));
					int countX = Math.Max(rowRect.X + 54, tilesX - 10 - countW);
					int nameMaxW = Math.Max(36, countX - (rowRect.X + 8) - 8);
					string sideName = Hearth.Truncate(ShellText.Clean(row.Data.Name), nameMaxW, 0.82f);
					Hearth.InkBold(b, sideName, new Vector2(rowRect.X + 8, textY), nameColor, 0.82f);
					Hearth.Ink(b, row.CountText, new Vector2(countX, textY), ChalkGold, 0.76f);
				}

				DrawWoodenBallotTiles(b, row, new Rectangle(tilesX, ry + 4, tilesW, rowH - 8), isWinner);

				if (i + 1 < count)
				{
					Hearth.Fill(b, new Rectangle(rowRect.X + 4, ry + rowH + rowGap / 2, rowRect.Width - 8, 1), ChalkboardInner);
				}
			}
		}

		// 底部橡木粉笔槽与彩色粉笔/板擦装饰
		Hearth.Bordered(b, _chalkLedge, Hearth.Wood, Hearth.Bark, 4, 2);
		Hearth.Fill(b, new Rectangle(_chalkLedge.X + 16, _chalkLedge.Y + 3, 24, 5), ChalkWhite);
		Hearth.Fill(b, new Rectangle(_chalkLedge.X + 48, _chalkLedge.Y + 3, 20, 5), ChalkGold);
		Hearth.Fill(b, new Rectangle(_chalkLedge.X + 76, _chalkLedge.Y + 3, 18, 5), Hearth.RosePale);
		Hearth.Bordered(b, new Rectangle(_chalkLedge.Right - 64, _chalkLedge.Y - 2, 42, 12), Hearth.Timber, Hearth.Bark, 2, 2);
	}

	private void DrawWinnerRosetteBanner(SpriteBatch b)
	{
		double t = Game1.currentGameTime?.TotalGameTime.TotalSeconds ?? 0.0;
		bool pulse = Math.Sin(t * 5.0) > 0.0;
		Hearth.Bordered(b, _winnerBannerRect, Hearth.Honey, pulse ? Hearth.Amber : Hearth.Bark, 8, 2);
		Rectangle iconBox = new Rectangle(_winnerBannerRect.X + 8, _winnerBannerRect.Center.Y - 12, 24, 24);
		AppIcons.Election.DrawIn(b, iconBox);
		Rectangle textBox = new Rectangle(iconBox.Right + 6, _winnerBannerRect.Y, _winnerBannerRect.Right - iconBox.Right - 14, _winnerBannerRect.Height);
		Hearth.InkMiddle(b, _cachedWinnerBanner, textBox, Hearth.Quill, 0.80f);
	}

	private static void DrawChalkTallyStrokes(SpriteBatch b, int x, int y, int count, Color color, int maxWidth)
	{
		int drawn = 0;
		int gx = x;
		int limitX = x + Math.Min(120, Math.Max(0, maxWidth));
		while (drawn < count && gx + 16 <= limitX)
		{
			int batch = Math.Min(5, count - drawn);
			for (int k = 0; k < Math.Min(4, batch); k++)
			{
				Hearth.Fill(b, new Rectangle(gx + k * 4, y, 2, 12), color);
			}
			if (batch == 5)
			{
				Hearth.Line(b, new Vector2(gx - 1, y + 10), new Vector2(gx + 15, y + 2), ChalkGold, 2f);
			}
			drawn += batch;
			gx += 20;
		}
	}

	private void DrawWoodenBallotTiles(SpriteBatch b, CandidateRowCache row, Rectangle area, bool isWinnerRow)
	{
		int tile = area.Height >= 52 ? 22 : (area.Height >= 42 ? 20 : 18);
		int gap = 3;
		int cols = Math.Max(1, area.Width / (tile + gap));
		int maxRows = Math.Max(1, area.Height / (tile + gap));
		int maxVisible = cols * maxRows;

		int limit = Math.Clamp(_revealedCount, 0, _state.BallotTokens.Count);
		int shownForCand = 0;
		for (int i = 0; i < limit; i++)
		{
			ElectionBallotTokenDto token = _state.BallotTokens[i];
			if (!string.Equals(token.CandidateId, row.Data.Id, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (shownForCand >= maxVisible)
			{
				break;
			}

			int col = shownForCand % cols;
			int r = shownForCand / cols;
			Rectangle plaque = new Rectangle(area.X + col * (tile + gap), area.Y + r * (tile + gap), tile, tile);
			Color border = token.IsSuspenseTail || isWinnerRow ? Hearth.Amber : Hearth.Bark;
			Hearth.Fill(b, plaque, border);
			Rectangle inner = Hearth.Inflate(plaque, -2);
			Hearth.Fill(b, inner, Hearth.Parchment);

			NPC? npc = ResolveOrCacheNpc(token.VoterNpc);
			Texture2D? sheet = TryGetPortrait(npc);
			if (sheet != null)
			{
				Rectangle src = Rectangle.Intersect(new Rectangle(4, 2, 56, 56), sheet.Bounds);
				if (src.Width > 0 && src.Height > 0)
				{
					b.Draw(sheet, inner, src, Color.White);
				}
				else
				{
					DrawVillagerSilhouette(b, inner);
				}
			}
			else if (npc?.Sprite?.Texture is { IsDisposed: false } spriteTex)
			{
				Rectangle mug = npc.getMugShotSourceRect();
				if (mug.Width > 0 && mug.Height > 0)
				{
					b.Draw(spriteTex, inner, mug, Color.White);
				}
				else
				{
					DrawVillagerSilhouette(b, inner);
				}
			}
			else
			{
				DrawVillagerSilhouette(b, inner);
			}
			shownForCand++;
		}
	}

	private static void DrawVillagerSilhouette(SpriteBatch b, Rectangle inner)
	{
		if (inner.Width < 8 || inner.Height < 8)
		{
			Hearth.Fill(b, Hearth.Inflate(inner, -2), Hearth.Wood);
			return;
		}
		int cx = inner.Center.X;
		int headW = Math.Clamp(inner.Width * 5 / 14, 4, 8);
		int headH = Math.Clamp(inner.Height * 5 / 14, 4, 8);
		int headX = cx - headW / 2;
		int headY = inner.Y + Math.Max(2, inner.Height / 7);
		Hearth.Fill(b, new Rectangle(headX + 1, headY - 1, Math.Max(2, headW - 2), 1), Hearth.Bark);
		Hearth.Fill(b, new Rectangle(headX, headY, headW, headH), Hearth.Wood);

		int bodyW = Math.Clamp(inner.Width * 9 / 14, 6, Math.Max(6, inner.Width - 2));
		int bodyY = headY + headH + 1;
		int bodyH = Math.Max(3, inner.Bottom - bodyY - 1);
		int bodyX = cx - bodyW / 2;
		Hearth.Fill(b, new Rectangle(bodyX + 1, bodyY, Math.Max(4, bodyW - 2), 1), Hearth.Bark);
		Hearth.Fill(b, new Rectangle(bodyX, bodyY + 1, bodyW, Math.Max(2, bodyH - 1)), Hearth.Timber);
	}

	private void DrawFooter(SpriteBatch b)
	{
		int mx = Game1.getMouseX();
		int my = Game1.getMouseY();

		if (!_tallyFinished)
		{
			Hearth.Ink(b, _cachedLiveTicker, new Vector2(_footerArea.X, _footerCloseBtn.Y + 10), Hearth.QuillSoft, 0.78f);
			bool closeHover = _footerCloseBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdFooterClose;
			Hearth.PressPlate(b, _footerCloseBtn, _cachedCloseLabel, primary: false, hover: closeHover, scale: 0.80f);
			return;
		}

		if (!_state.IsPlayerWinner)
		{
			Rectangle noteCard = new Rectangle(_footerArea.X, _footerArea.Y + 4, Math.Max(120, _footerCloseBtn.X - _footerArea.X - 12), 44);
			Hearth.CardSlip(b, noteCard, fill: Hearth.ParchmentDeep);
			Hearth.Ink(b, _cachedNpcWinNote, new Vector2(noteCard.X + 12, noteCard.Y + 12), Hearth.Quill, 0.78f);

			bool closeHover = _footerCloseBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdFooterClose;
			Hearth.PressPlate(b, _footerCloseBtn, _cachedCloseLabel, primary: true, hover: closeHover, scale: 0.80f);
			return;
		}

		Hearth.InkBold(b, _cachedBuffHeader, new Vector2(_footerArea.X, _footerArea.Y), Hearth.Quill, 0.84f);
		int descLh = Hearth.LineHeight(0.70f);
		for (int i = 0; i < 3; i++)
		{
			BuffOptionCache opt = _buffOptions[i];
			bool isSelected = _selectedBuff == opt.Kind;
			bool isActive = _confirmedBuff == opt.Kind;
			bool hover = opt.Bounds.Contains(mx, my) || currentlySnappedComponent?.myID == IdBuffBase + i;

			Color fill = isActive ? Hearth.LeafPale : (isSelected ? Hearth.Honey : (hover ? Hearth.AmberPale : Hearth.Slip));
			Color border = isActive ? Hearth.Leaf : (isSelected || hover ? Hearth.Amber : Hearth.Bark);
			Hearth.Bordered(b, opt.Bounds, fill, border, 8, isSelected ? 4 : 2);

			int ty = opt.Bounds.Y + 6;
			Hearth.InkBold(b, opt.ShownTitle, new Vector2(opt.Bounds.X + 10, ty), Hearth.Quill, 0.80f);
			if (isActive)
			{
				int tagW = Hearth.TagWidth(_cachedActiveTag, 0.66f);
				Hearth.Tag(b, new Vector2(opt.Bounds.Right - 8 - tagW, opt.Bounds.Y + 4), _cachedActiveTag, Hearth.LeafDeep, Hearth.Slip, 0.66f);
			}

			int dy = ty + Hearth.LineHeight(0.80f) + 8;
			for (int l = 0; l < opt.DescLines.Count && dy + descLh <= opt.Bounds.Bottom - 6; l++)
			{
				Hearth.Ink(b, opt.DescLines[l], new Vector2(opt.Bounds.X + 10, dy), Hearth.QuillSoft, 0.70f);
				dy += descLh;
			}
		}

		if (_feedbackText.Length > 0 && Game1.ticks <= _feedbackUntilTicks)
		{
			Hearth.Ink(b, _shownFeedbackText, new Vector2(_footerArea.X, _footerCloseBtn.Y + 10), _feedbackOk ? Hearth.LeafDeep : Hearth.Berry, 0.74f);
		}

		bool confirmHover = _confirmBuffBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdConfirmBuff;
		bool closeHoverBtn = _footerCloseBtn.Contains(mx, my) || currentlySnappedComponent?.myID == IdFooterClose;
		Hearth.PressPlate(b, _confirmBuffBtn, _cachedConfirmLabel, primary: true, hover: confirmHover, scale: 0.80f);
		Hearth.PressPlate(b, _footerCloseBtn, _cachedCloseLabel, primary: false, hover: closeHoverBtn, scale: 0.80f);
	}
}
