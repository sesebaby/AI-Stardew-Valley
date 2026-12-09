using System;
using System.Collections.Generic;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Store;
using AISV.UI.Shell;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>农夫小超市「店员」页签：在岗店员成长条、职场日常日志与无截断候选人双行卡片。</summary>
internal sealed partial class FarmerMartPage
{
	private sealed class ClerkCandidateRowCache
	{
		public string Npc = "";
		public int Wage;
		public bool IsCustomNpc;
		public bool MatchesRole;
		public bool HasBadge;
		public string Line1 = "";
		public string Line2 = "";
		public Color BadgeFill;
		public Color BadgeInk;
		public Action HireAction = null!;
	}

	private readonly List<ClerkCandidateRowCache> _candidateRows = new List<ClerkCandidateRowCache>(16);
	private string _candRole = "";
	private int _candDays = -1;
	private int _candDay = -1;
	private int _candStaffSig = int.MinValue;
	private LocalizedContentManager.LanguageCode _candLang = (LocalizedContentManager.LanguageCode)(-1);
	private int _candRefreshTick = -1000;

	// ---------------- 店员 ----------------

	private int Staff(SpriteBatch b, Hits hits, MartService m, int x, int y, int w)
	{
		EnsureCache(m);
		y = Text(b, Tr.Get("mart.staffNote", "最多三位。收银：顾客自己去柜台结账，不用你找零；理货：9、12、15 点撤下过期的、把库房的货摆上去；迎宾：门口打招呼，评价更好、客人多一成。工钱每晚发，先从钱箱里扣。签四周的每天便宜 15%。"), x, y, w, Hearth.QuillSoft, 0.74f) + 8;
		int day = Game1.Date.TotalDays;
		List<Clerk>? clerks = m.State?.Clerks;
		int clerkCount = clerks?.Count ?? 0;
		for (int ci = 0; ci < clerkCount; ci++)
		{
			Clerk c = clerks![ci];
			string until = c.Until > 0 ? Tr.Get("mart.until", "，合同还剩 {{n}} 天", ("n", Math.Max(0, c.Until - day))) : "";
			string info = Tr.Get("mart.clerkLine2", "{{name}} · {{role}} · 每天 {{gold}}g{{until}}", ("name", Ctx.Display(c.Npc)), ("role", MartService.RoleName(c.Role)), ("gold", c.Wage), ("until", until));
			bool twoCol = w >= 640;
			int axisRowsH = twoCol ? 96 : 186;
			string fireLabel = Tr.Get("mart.fire", "辞退");
			int fireW = Math.Max(92, (int)Hearth.Width(fireLabel, 0.75f) + 32);
			string renewLabel = Tr.Get("mart.renew", "续约 {{n}} 天", ("n", _days));
			int renewW = c.Until > 0 ? (int)Hearth.Width(renewLabel, 0.75f) + 32 : 0;
			int btnsW = fireW + (renewW > 0 ? renewW + 8 : 0);
			bool wrapBtns = x + w - 16 - btnsW - (x + 68) < 160;
			int cardH = (wrapBtns ? 96 : 62) + axisRowsH + 10;

			Rectangle card = new Rectangle(x, y, w, cardH);
			if (card.Bottom >= _view.Y && card.Y <= _view.Bottom)
			{
				Hearth.CardSlip(b, card);

				Kit.Avatar(b, new Rectangle(card.X + 12, card.Y + 12, 44, 44), Ctx, c.Npc);
				int textLeft = card.X + 66;
				int textRoom = wrapBtns ? card.Right - 14 - textLeft : Math.Max(80, card.Right - 14 - btnsW - 10 - textLeft);
				Hearth.InkBold(b, Hearth.Truncate(info, textRoom, 0.78f), new Vector2(textLeft, card.Y + 18), Hearth.Quill, 0.78f);

				int btnY = wrapBtns ? card.Y + 52 : card.Y + 12;
				Rectangle fireRect = new Rectangle(card.Right - 14 - fireW, btnY, fireW, 38);
				string npc = c.Npc;
				Button(b, hits, fireRect, fireLabel, () =>
				{
					m.Fire(npc);
					InvalidateCache();
					_candRefreshTick = -1000;
				});
				if (c.Until > 0)
				{
					Rectangle renewRect = new Rectangle(fireRect.X - 8 - renewW, btnY, renewW, 38);
					Button(b, hits, renewRect, renewLabel, () =>
					{
						m.Renew(npc, _days);
						InvalidateCache();
					});
				}

				int axesTop = card.Y + (wrapBtns ? 98 : 64);
				DrawClerkGrowthBars(b, c, card.X + 14, axesTop, card.Width - 28, twoCol);
			}
			y = card.Bottom + 10;
		}

		// 职场日志放在「招人」区上方，确保店员趣事始终首屏可见。
		y = DrawStaffLogsSection(b, x, y + 6, w) + 12;

		if (clerkCount < AISV.Core.Store.Staff.MaxStaff)
		{
			y = Heading(b, Tr.Get("mart.hireHeading", "招人"), x, y + 4);
			int bx = x;
			foreach (string role in AISV.Core.Store.Staff.Roles)
			{
				string label = MartService.RoleName(role);
				int bw = Math.Min(w, (int)Hearth.Width(label, 0.75f) + 36);
				if (bx > x && bx + bw > x + w)
				{
					bx = x;
					y += 48;
				}
				Rectangle r = new Rectangle(bx, y, bw, 40);
				Hearth.PaperTab(b, r, Hearth.Truncate(label, bw - 16, 0.75f), role == _role, Hearth.Hover(r, _view), 0.75f);
				string pick = role;
				hits.Add(r, () =>
				{
					if (_role != pick)
					{
						_role = pick;
						_candRefreshTick = -1000;
					}
				}, _view);
				bx = r.Right + 8;
			}
			bx += 16;
			foreach (int d in DayChoices)
			{
				string label = Tr.Get("mart.days", "{{n}} 天", ("n", d));
				int bw = Math.Min(w, (int)Hearth.Width(label, 0.75f) + 36);
				if (bx > x && bx + bw > x + w)
				{
					bx = x;
					y += 48;
				}
				Rectangle r = new Rectangle(bx, y, bw, 40);
				Hearth.PaperTab(b, r, Hearth.Truncate(label, bw - 16, 0.75f), d == _days, Hearth.Hover(r, _view), 0.75f);
				int pick = d;
				hits.Add(r, () =>
				{
					if (_days != pick)
					{
						_days = pick;
						_candRefreshTick = -1000;
					}
				}, _view);
				bx = r.Right + 8;
			}
			y += 56;

			EnsureStaffCandidates(m, day);
			if (_candidateRows.Count == 0)
			{
				y = Text(b, Tr.Get("mart.noCandidates", "还没人愿意来（原版村民需 4 心，自创村民需 2 心）。"), x, y, w, Hearth.QuillPale, 0.75f);
			}
			else
			{
				const int cardH = 68;
				const int cardGap = 8;
				string hireLabel = Tr.Get("mart.hireBtn", "签 {{n}} 天", ("n", _days));
				int btnW = Math.Clamp((int)Hearth.Width(hireLabel, 0.72f) + 26, 86, Math.Min(164, Math.Max(86, w / 3)));
				string shownHire = Hearth.Truncate(hireLabel, btnW - 14, 0.72f);

				for (int i = 0; i < _candidateRows.Count; i++)
				{
					if (y + cardH >= _view.Y && y <= _view.Bottom)
					{
						ClerkCandidateRowCache row = _candidateRows[i];
						Rectangle card = new Rectangle(x, y, w, cardH);
						Hearth.CardSlip(b, card, highlight: row.IsCustomNpc && row.MatchesRole);
						Kit.Avatar(b, new Rectangle(card.X + 12, card.Y + 16, 36, 36), Ctx, row.Npc);

						Rectangle hireBtn = new Rectangle(card.Right - 12 - btnW, card.Y + 14, btnW, 40);
						Button(b, hits, hireBtn, shownHire, row.HireAction, primary: row.IsCustomNpc && row.MatchesRole);

						int textX = card.X + 58;
						int textW = Math.Max(72, hireBtn.X - 10 - textX);
						Hearth.InkBold(b, Hearth.Truncate(row.Line1, textW, 0.78f), new Vector2(textX, card.Y + 9), Hearth.Quill, 0.78f);

						if (row.HasBadge)
						{
							string badgeShown = Hearth.Truncate(row.Line2, Math.Max(40, textW - 16), 0.64f);
							int badgeW = Math.Min(textW, (int)Hearth.Width(badgeShown, 0.64f) + 16);
							Rectangle pill = new Rectangle(textX, card.Y + 37, badgeW, 24);
							Hearth.FillRounded(b, pill, row.BadgeFill, 6);
							Hearth.InkMiddle(b, badgeShown, pill, row.BadgeInk, 0.64f);
						}
						else
						{
							Hearth.Ink(b, Hearth.Truncate(row.Line2, textW, 0.68f), new Vector2(textX, card.Y + 38), Hearth.QuillSoft, 0.68f);
						}
					}
					y += cardH + cardGap;
				}
			}
		}

		return y;
	}

	private void EnsureStaffCandidates(MartService m, int day)
	{
		LocalizedContentManager.LanguageCode lang = LocalizedContentManager.CurrentLanguageCode;
		int nowTick = Game1.ticks;
		if (_candRole == _role
			&& _candDays == _days
			&& _candDay == day
			&& _candStaffSig == _cachedStaffSig
			&& _candLang == lang
			&& nowTick - _candRefreshTick < 120)
		{
			return;
		}
		_candRole = _role;
		_candDays = _days;
		_candDay = day;
		_candStaffSig = _cachedStaffSig;
		_candLang = lang;
		_candRefreshTick = nowTick;

		_candidateRows.Clear();
		IReadOnlyList<MartService.ClerkCandidateInfo> details = m.ClerkCandidateDetails(_role, _days);
		string roleSnapshot = _role;
		int daysSnapshot = _days;
		for (int i = 0; i < details.Count; i++)
		{
			MartService.ClerkCandidateInfo cand = details[i];
			string npc = cand.Npc;
			int wage = cand.Wage;
			bool hasBadge;
			string line2;
			Color badgeFill;
			Color badgeInk;
			if (cand.BonusAxis is StaffAxis axis)
			{
				string axisName = StaffAxisName(axis);
				line2 = cand.IsCustomNpc
					? Tr.Get("mart.staff.customBadge", "自创 · {{axis}} Lv.{{lv}}", ("axis", axisName), ("lv", cand.BonusLevel))
					: Tr.Get("mart.staff.lvLabel", "{{axis}} Lv.{{lv}}", ("axis", axisName), ("lv", cand.BonusLevel));
				hasBadge = true;
				badgeFill = cand.MatchesRole ? Hearth.LeafPale : Hearth.AmberPale;
				badgeInk = cand.MatchesRole ? Hearth.LeafDeep : Hearth.Wood;
			}
			else if (cand.IsCustomNpc)
			{
				line2 = Tr.Get("mart.staff.customTag", "自创村民 · {{n}} 心", ("n", cand.Hearts));
				hasBadge = true;
				badgeFill = Hearth.HeaderTint;
				badgeInk = Hearth.Quill;
			}
			else
			{
				line2 = Tr.Get("shell.villagers.hearts", "{{n}} 心", ("n", cand.Hearts));
				hasBadge = false;
				badgeFill = Color.Transparent;
				badgeInk = Hearth.QuillSoft;
			}

			_candidateRows.Add(new ClerkCandidateRowCache
			{
				Npc = npc,
				Wage = wage,
				IsCustomNpc = cand.IsCustomNpc,
				MatchesRole = cand.MatchesRole,
				HasBadge = hasBadge,
				Line1 = Tr.Get("mart.candidateLine", "{{name}} · 每天 {{gold}}g", ("name", Ctx.Display(npc)), ("gold", wage)),
				Line2 = line2,
				BadgeFill = badgeFill,
				BadgeInk = badgeInk,
				HireAction = () =>
				{
					if (m.Hire(npc, roleSnapshot, daysSnapshot, wage))
					{
						InvalidateCache();
						_candRefreshTick = -1000;
						Host.Notice(Tr.Get("mart.hired", "{{name}}明天开始来店里上班。", ("name", Ctx.Display(npc))));
					}
				}
			});
		}
	}

	private static string StaffAxisName(StaffAxis axis) => axis switch
	{
		StaffAxis.Cashier => Tr.Get("mart.staff.axis.cashier", "收银"),
		StaffAxis.Stocker => Tr.Get("mart.staff.axis.stocker", "理货"),
		StaffAxis.Service => Tr.Get("mart.staff.axis.service", "客服"),
		StaffAxis.Security => Tr.Get("mart.staff.axis.security", "安保"),
		_ => Tr.Get("mart.staff.axis.service", "客服")
	};

	private static void DrawClerkGrowthBars(SpriteBatch b, Clerk c, int x, int y, int w, bool twoCol)
	{
		int colW = twoCol ? (w - 18) / 2 : w;
		DrawStaffAxisBar(b, x, y, colW, Tr.Get("mart.staff.axis.cashier", "收银"), c.CashierXp, Hearth.Amber);
		DrawStaffAxisBar(b, twoCol ? x + colW + 18 : x, twoCol ? y : y + 46, twoCol ? w - colW - 18 : w, Tr.Get("mart.staff.axis.stocker", "理货"), c.StockerXp, Hearth.Leaf);
		DrawStaffAxisBar(b, x, twoCol ? y + 46 : y + 92, colW, Tr.Get("mart.staff.axis.service", "客服"), c.ServiceXp, new Color(74, 138, 178));
		DrawStaffAxisBar(b, twoCol ? x + colW + 18 : x, twoCol ? y + 46 : y + 138, twoCol ? w - colW - 18 : w, Tr.Get("mart.staff.axis.security", "安保"), c.SecurityXp, Hearth.Rust);
	}

	private static void DrawStaffAxisBar(SpriteBatch b, int x, int y, int w, string axisName, int xp, Color barColor)
	{
		int lv = StaffGrowthRules.LevelForXp(xp);
		int nextXp = StaffGrowthRules.NextLevelXp(lv);
		int floorXp = StaffGrowthRules.LevelThresholds[Math.Clamp(lv - 1, 0, StaffGrowthRules.LevelThresholds.Length - 1)];
		float pct = lv >= 5 ? 1f : nextXp > floorXp ? Math.Clamp((float)(xp - floorXp) / (nextXp - floorXp), 0f, 1f) : 1f;
		string lvText = Tr.Get("mart.staff.lvLabel", "{{axis}} Lv.{{lv}}", ("axis", axisName), ("lv", lv));
		string xpText = lv >= 5 ? "MAX" : $"{xp}/{nextXp}";
		int xpW = (int)Hearth.Width(xpText, 0.66f);
		Hearth.Ink(b, Hearth.Truncate(lvText, Math.Max(40, w - xpW - 8), 0.7f), new Vector2(x, y), Hearth.Quill, 0.7f);
		Hearth.Ink(b, xpText, new Vector2(x + w - xpW, y + 1), Hearth.QuillPale, 0.66f);
		Hearth.Gauge(b, new Rectangle(x, y + 24, w, 12), pct, barColor);
	}

	private int DrawStaffLogsSection(SpriteBatch b, int x, int y, int w)
	{
		y = Heading(b, Tr.Get("mart.staff.logsHeading", "职场日常日志"), x, y);
		if (_staffLogsCache.Count == 0)
		{
			return Text(b, Tr.Get("mart.staff.logsEmpty", "还没有职场日志，店员上班后每天会记一笔店里的趣事。"), x, y, w, Hearth.QuillPale, 0.75f);
		}
		int innerW = w - 28;
		if (_staffLogWrapW != innerW)
		{
			_staffLogWrapW = innerW;
			for (int i = 0; i < _staffLogsCache.Count; i++)
			{
				_staffLogsCache[i].Wrapped.Clear();
				_staffLogsCache[i].Wrapped.AddRange(Hearth.WrapLines(_staffLogsCache[i].Line, innerW, 0.73f));
			}
		}
		int lh = Hearth.LineHeight(0.73f);
		int totalLines = 0;
		for (int i = 0; i < _staffLogsCache.Count; i++)
		{
			totalLines += _staffLogsCache[i].Wrapped.Count;
		}
		int cardH = 24 + totalLines * lh + (_staffLogsCache.Count - 1) * 6;
		Rectangle card = new Rectangle(x, y, w, cardH);
		DrawGraphCard(b, card);
		int cy = card.Y + 12;
		for (int i = 0; i < _staffLogsCache.Count; i++)
		{
			List<string> lines = _staffLogsCache[i].Wrapped;
			for (int li = 0; li < lines.Count; li++)
			{
				Hearth.Ink(b, lines[li], new Vector2(card.X + 14, cy), GraphInk, 0.73f);
				cy += lh;
			}
			cy += 6;
		}
		return card.Bottom;
	}
}
