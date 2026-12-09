using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace AISV.UI.Dialogue;

/// <summary>回复框的手柄焦点链与系统/Steam Deck 软键盘唤起。</summary>
public sealed partial class ReplyMenu
{
	private void RebuildFocusChain()
	{
		int prevId = currentlySnappedComponent?.myID ?? -1;
		List<List<ClickableComponent>> rows = new List<List<ClickableComponent>>();
		void AddRow(params ClickableComponent?[] items)
		{
			List<ClickableComponent> row = items.Where(c => c != null && c.bounds.Width > 0 && c.bounds.Height > 0).Cast<ClickableComponent>().ToList();
			if (row.Count > 0)
			{
				rows.Add(row);
			}
		}
		static ClickableComponent Comp(int id, Rectangle bounds, string name) => new ClickableComponent(bounds, name) { myID = id };

		if (CanAskOpener)
		{
			AddRow(Comp(IdLetThem, _letThemButton, "letThem"));
		}
		bool pillsVisible = !Locked && !PillsHidden && (_errandHit != Rectangle.Empty || _loanHit != Rectangle.Empty);
		bool pillsOnNextRow = pillsVisible && _pillsAbove && _nextIStart != null && Math.Abs(_nextToggle.Y - (_errands ? _errandHit.Y : _loanHit.Y)) < 38;
		if (_nextIStart != null)
		{
			if (pillsOnNextRow)
			{
				AddRow(Comp(IdNextToggle, _nextHit, "nextIStart"), _errands ? Comp(IdErrand, _errandHit, "errand") : null, _loans ? Comp(IdLoan, _loanHit, "loan") : null);
			}
			else
			{
				AddRow(Comp(IdNextToggle, _nextHit, "nextIStart"));
			}
		}
		if (QuickUsable)
		{
			for (int i = 0; i < _quickRects.Count; i++)
			{
				AddRow(Comp(IdQuickBase + i, _quickRects[i], "quick_" + i));
			}
		}
		if (pillsVisible && _pillsAbove && !pillsOnNextRow)
		{
			AddRow(_errands ? Comp(IdErrand, _errandHit, "errand") : null, _loans ? Comp(IdLoan, _loanHit, "loan") : null);
		}
		if (!Locked)
		{
			AddRow(Comp(IdReply, _reply.Bounds, "reply"));
			if (_showAction && _outing == null)
			{
				AddRow(Comp(IdAction, _action.Bounds, "action"));
			}
			else if (!_showAction && _inviteLabel != null)
			{
				AddRow(Comp(IdAction, _action.Bounds, "invite"));
			}
		}

		// 开关按实际 Y 分组（可能折到第二排）。
		List<ClickableComponent> upperToggles = new List<ClickableComponent>();
		List<ClickableComponent> bottomLeft = new List<ClickableComponent>();
		void BucketToggle(bool active, int id, Rectangle hit, string name)
		{
			if (!active || Locked || hit.Width <= 0 || hit.Height <= 0)
			{
				return;
			}
			ClickableComponent c = Comp(id, hit, name);
			if (hit.Y < _closeButton.Y - 12)
			{
				upperToggles.Add(c);
			}
			else
			{
				bottomLeft.Add(c);
			}
		}
		BucketToggle(!_kid, IdSecret, _secretHit, "secret");
		BucketToggle(_proposalKind != null, IdProposal, _proposalHit, "proposal");
		BucketToggle(_outings.Invite, IdInviteOut, _inviteOutHit, "inviteOut");
		BucketToggle(_outings.Date, IdDate, _dateHit, "date");
		if (upperToggles.Count > 0)
		{
			rows.Add(upperToggles.OrderBy(c => c.bounds.X).ToList());
		}

		List<ClickableComponent> bottomRow = new List<ClickableComponent>(bottomLeft);
		if (pillsVisible && !_pillsAbove)
		{
			if (_errands)
			{
				bottomRow.Add(Comp(IdErrand, _errandHit, "errand"));
			}
			if (_loans)
			{
				bottomRow.Add(Comp(IdLoan, _loanHit, "loan"));
			}
		}
		bottomRow.Add(Comp(IdClose, _closeButton, "close"));
		if (_failure != null || (!_processing && !AwaitingPlayer))
		{
			bottomRow.Add(Comp(IdSkip, _skipButton, "skip"));
		}
		if (!_processing)
		{
			bottomRow.Add(Comp(IdSend, _sendButton, "send"));
		}
		rows.Add(bottomRow.OrderBy(c => c.bounds.X).ToList());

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
		SyncQuickFocusFromSnap();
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
		int target = _failure != null ? IdSend
			: _processing ? IdClose
			: QuickUsable ? IdQuickBase
			: CanAskOpener ? IdLetThem
			: IdReply;
		currentlySnappedComponent = getComponentWithID(target) ?? allClickableComponents[0];
		SyncQuickFocusFromSnap();
		snapCursorToCurrentSnappedComponent();
	}

	public override void applyMovementKey(int direction)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		base.applyMovementKey(direction);
		SyncQuickFocusFromSnap();
	}

	private void SyncQuickFocusFromSnap()
	{
		if (currentlySnappedComponent != null && currentlySnappedComponent.myID >= IdQuickBase && currentlySnappedComponent.myID < IdQuickBase + _quickRects.Count)
		{
			_quickFocus = currentlySnappedComponent.myID - IdQuickBase;
		}
		else if (Game1.options.SnappyMenus)
		{
			_quickFocus = -1;
		}
	}

	private void OpenTextEntry(TextArea target)
	{
		if (Locked || Game1.textEntry != null)
		{
			return;
		}
		Activate(target);
		Texture2D? boxTex = null;
		try
		{
			boxTex = Game1.content?.Load<Texture2D>("LooseSprites\\textBox");
		}
		catch
		{
		}
		TextBox tb = new TextBox(boxTex, null, Game1.smallFont, Hearth.Quill)
		{
			X = target.Bounds.X,
			Y = target.Bounds.Y,
			Width = Math.Clamp(target.Bounds.Width, 240, 640),
			Height = 48,
			textLimit = target.MaxChars,
			limitWidth = false,
			TitleText = target == _reply ? Tr.Get("reply.label", "你的回应") : Tr.Get("reply.actionLabel", "想一起做点什么（可选）"),
			Text = target.Text
		};
		tb.OnEnterPressed += sender =>
		{
			if (sender != null)
			{
				target.Text = sender.Text ?? "";
			}
			ClosePadTextEntry();
		};
		_padTextBox = tb;
		_padTextTarget = target;
		tb.Selected = true;
		Game1.showTextEntry(tb);
	}

	private void ClosePadTextEntry()
	{
		if (_padTextBox != null && _padTextTarget != null)
		{
			_padTextTarget.Text = _padTextBox.Text ?? "";
			_padTextBox.Selected = false;
		}
		_padTextBox = null;
		_padTextTarget = null;
		if (!Locked)
		{
			_active.Focus();
		}
	}

	/// <summary>手柄：B 等于 ESC（不等了 / 先不说了）；焦点链导航全控件，聚焦输入框按 A 唤起软键盘，快捷回复按 Y 填进输入框。</summary>
	public override void receiveGamePadButton(Buttons button)
	{
		if (Game1.textEntry != null)
		{
			return;
		}
		if (button == Buttons.A && Game1.options.gamepadControls && !Locked)
		{
			int mx = Game1.getMouseX(), my = Game1.getMouseY();
			if (currentlySnappedComponent?.myID == IdReply || (_reply.Bounds.Contains(mx, my) && currentlySnappedComponent == null))
			{
				OpenTextEntry(_reply);
				return;
			}
			if (_showAction && _outing == null && (currentlySnappedComponent?.myID == IdAction || (_action.Bounds.Contains(mx, my) && currentlySnappedComponent == null)))
			{
				OpenTextEntry(_action);
				return;
			}
		}
		if (QuickUsable)
		{
			if (button == Buttons.Y)
			{
				int picked = _quickFocus >= 0 && _quickFocus < _quick.Count ? _quickFocus : (QuickAt(Game1.getMouseX(), Game1.getMouseY()) ?? -1);
				if (picked >= 0)
				{
					FillQuick(picked);
					return;
				}
			}
			if (!Game1.options.SnappyMenus && button is Buttons.DPadUp or Buttons.LeftThumbstickUp or Buttons.DPadDown or Buttons.LeftThumbstickDown)
			{
				int delta = button is Buttons.DPadUp or Buttons.LeftThumbstickUp ? -1 : 1;
				_quickFocus = Math.Clamp(_quickFocus + delta, -1, _quickRects.Count - 1);
				Point target = _quickFocus >= 0 ? _quickRects[_quickFocus].Center : _sendButton.Center;
				Game1.setMousePosition(target.X, target.Y, ui_scale: true);
				Game1.playSound("shiny4");
				return;
			}
		}
		if (button != Buttons.B)
		{
			return;
		}
		if (_processing)
		{
			CancelProcessing();
		}
		else
		{
			Cancel(force: _failure != null);
		}
	}
}
