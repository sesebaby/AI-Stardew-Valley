using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Store;
using AISV.Core.Text;
using AISV.Game.Store;
using AISV.UI.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;

namespace AISV.UI.Apps;

/// <summary>小超市应用的盲盒页：每种盒子还剩几盒、什么价、头奖还在不在，良心口碑条，这一周的开盒趣闻。</summary>
internal sealed partial class FarmerMartPage
{
	private int Boxes(SpriteBatch b, BlindBoxService boxes, int x, int y, int w)
	{
		BoxState? s = boxes.State;
		int today = Game1.Date.TotalDays;
		int textX = x + 60, textW = Math.Max(120, w - 60);
		Texture2D tex = Game1.content.Load<Texture2D>(BlindBoxContent.BoxTexture);
		foreach (string kind in BoxKinds.All)
		{
			b.Draw(tex, new Rectangle(x, y, 48, 48), new Rectangle(BlindBoxContent.Sprite(kind) * 16, 0, 16, 16), Color.White);
			int left = boxes.Remaining(kind);
			string line = left == 0
				? Tr.Get("mart.boxNone", "{{box}}：没有了", ("box", BlindBoxContent.Name(kind)))
				: Tr.Get("mart.boxLeft", "{{box}}：还剩 {{n}} 盒，每盒 {{price}}g", ("box", BlindBoxContent.Name(kind)), ("n", left), ("price", boxes.Price(kind)));
			int rowY = Text(b, line, textX, y + 2, textW, left == 0 ? Hearth.QuillPale : Hearth.Quill, 0.8f);
			if (kind == BoxKinds.Lucky && left > 0)
			{
				string jackpot = boxes.Jackpot(kind);
				string jpText = jackpot.Length > 0 ? Tr.Get("mart.boxJackpot", "头奖{{item}}还没被抽走", ("item", jackpot)) : Tr.Get("mart.boxJackpotGone", "头奖已经被抽走了");
				rowY = Text(b, jpText, textX, rowY + 2, textW, jackpot.Length > 0 ? Hearth.Amber : Hearth.QuillPale, 0.66f);
			}
			y = Math.Max(y + 58, rowY + 10);
		}
		y += 6;
		if (s == null)
		{
			return y;
		}
		y = Conscience(b, s, boxes, x, y, w);
		if (s.ShunUntil > today)
		{
			y = Text(b, Tr.Get("mart.boxShunned", "有人开出了破烂，接下来 {{day}} 天没人碰盲盒。", ("day", s.ShunUntil - today)), x, y, w, Hearth.Berry, 0.74f) + 6;
		}
		y = Text(b, Tr.Get("mart.boxSold", "今天卖了 {{n}} 盒（一天最多 {{cap}} 盒）。", ("n", BoxRules.SoldOn(s, today)), ("cap", BoxRules.DailyCap)), x, y, w, Hearth.QuillSoft, 0.74f) + 12;
		Hearth.InkBold(b, Tr.Get("mart.boxWeek", "这一周的开盒趣闻"), new Vector2(x, y), Hearth.Quill);
		y += 44;
		IReadOnlyList<BoxOpening> week = BoxRules.Highlights(s, today, 12);
		if (week.Count == 0)
		{
			y = Text(b, Tr.Get("mart.boxNoneWeek", "这周还没人买过盲盒。去打包台装一批，摆上货架吧。"), x, y, w, Hearth.QuillPale) + 8;
		}
		foreach (BoxOpening o in week)
		{
			string tier = TierName(o.Tier);
			int tierW = (int)Hearth.Width(tier, 0.7f);
			int whenRoom = Math.Max(60, w - tierW - 16);
			string when = Ctx.Display(o.Npc) + " · " + (today - o.Day == 0 ? Tr.Get("shell.when.today", "今天") : Tr.Get("shell.when.days", "{{n}} 天前", ("n", today - o.Day)));
			Hearth.Ink(b, Hearth.Truncate(when, whenRoom, 0.7f), new Vector2(x, y), Hearth.QuillSoft, 0.7f);
			Hearth.Ink(b, tier, new Vector2(x + w - tierW, y), TierColor(o.Tier), 0.7f);
			y += Math.Max(26, Hearth.LineHeight(0.7f));
			y = Text(b, Tr.Get("mart.boxEntry", "花 {{paid}}g 开{{box}}，开出{{item}}（值 {{value}}g）", ("paid", o.Paid), ("box", BlindBoxContent.Name(o.Kind)), ("item", o.Item), ("value", o.Value)), x + 12, y, w - 12, Hearth.Quill, 0.74f) + 8;
		}
		y += 8;
		return Text(b, BoxGuide, x, y, w, Hearth.QuillSoft, 0.72f);
	}

	/// <summary>盲盒怎么玩（盲盒页和使用帮助共用）。</summary>
	internal static string BoxGuide => Tr.Get("mart.boxGuide", "【怎么做】去 Robin 的木匠铺买一张盲盒打包台，摆在哪里都行。点它，把东西放进去（一件一盒，整摞算一件），定好每盒的价打包，盒子进背包，再摆上小超市的货架。\n【三种盒子】装的东西均价不低于每盒价钱的 95% 是良心福袋；里面有一件值盒价 2.5 倍以上的是一番赏礼盒，山姆、亚历克斯、阿比盖尔这些爱刺激的人抢着买；塞了垃圾、树液、石头、偷来的东西，或者均价不到盒价四成的是黑心盒。同一种盒子一个价。\n【当场拆】你在店里时，买了盒子的人付完钱就在柜台边拆开：值盒价 1.8 倍以上是大爆，镇上会传开；不到三成五算被骗，当场翻脸，几天没人碰盲盒，第二天还会被人打趣；开出偷来的东西照卖赃物被认出处理。爱刺激的人亏了可能再来一盒。\n【良心指数】看最近 10 盒开出来的总值除以花的总钱，低于 65% 后客人一天比一天少。拿在手上点一下也能自己拆。\n设置 > 小超市 > 盲盒可以关掉；联机时由房主打包、拆开。");

	/// <summary>良心指数和三色口碑条（开得值 / 还行 / 被坑）。</summary>
	private int Conscience(SpriteBatch b, BoxState s, BlindBoxService boxes, int x, int y, int w)
	{
		int opened = s.Log.Count(o => o.Paid > 0);
		double fairness = BoxRules.Fairness(s.Log);
		y = Text(b, opened == 0 ? Tr.Get("mart.boxConscienceNone", "良心指数：还没人开过") : Tr.Get("mart.boxConscience", "良心指数 {{pct}}%（最近 {{n}} 盒）", ("pct", (int)Math.Round(fairness * 100)), ("n", Math.Min(opened, BoxRules.Rolling))), x, y, w, fairness < BoxRules.FairnessFloor ? Hearth.Berry : Hearth.Quill, 0.8f) + 6;
		if (opened > 0)
		{
			(double good, double okay, double bad) = BoxRules.Split(s.Log);
			int bw = Math.Min(w, 520);
			Rectangle bar = new Rectangle(x, y, bw, 18);
			b.Draw(Game1.staminaRect, bar, Hearth.Seam);
			int g = (int)(bw * good), o = (int)(bw * okay), r = (int)(bw * bad);
			b.Draw(Game1.staminaRect, new Rectangle(x, y, g, 18), Hearth.Leaf);
			b.Draw(Game1.staminaRect, new Rectangle(x + g, y, o, 18), Hearth.Amber);
			b.Draw(Game1.staminaRect, new Rectangle(x + g + o, y, r, 18), Hearth.Berry);
			y += 26;
			string legend = Tr.Get("mart.boxLegend", "绿：开得值　黄：还行　红：被坑");
			y = Text(b, legend, x, y, w, Hearth.QuillPale, 0.64f) + 4;
			if (boxes.TrafficFactor < 1)
			{
				y = Text(b, Tr.Get("mart.boxTraffic", "良心指数太低，今天的客人只有平时的 {{pct}}%。", ("pct", (int)Math.Round(boxes.TrafficFactor * 100))), x, y, w, Hearth.Berry, 0.72f) + 4;
			}
		}
		return y + 6;
	}

	private static string TierName(string tier) => tier switch
	{
		BoxTiers.Jackpot => Tr.Get("blindbox.tier.jackpot", "大爆惊喜"),
		BoxTiers.Win => Tr.Get("blindbox.tier.win", "小赚满意"),
		BoxTiers.Even => Tr.Get("blindbox.tier.even", "保本一般"),
		BoxTiers.Loss => Tr.Get("blindbox.tier.loss", "血亏上头"),
		BoxTiers.Stolen => Tr.Get("blindbox.tier.stolen", "开出赃物"),
		_ => Tr.Get("blindbox.tier.scam", "纯纯诈骗")
	};

	private static Color TierColor(string tier) => tier switch
	{
		BoxTiers.Jackpot or BoxTiers.Win => Hearth.LeafDeep,
		BoxTiers.Even => Hearth.QuillSoft,
		BoxTiers.Loss => Hearth.Rust,
		_ => Hearth.Berry
	};
}
