using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Text;

namespace AISV.Core.Config;

public enum PlayPreset
{
	/// <summary>只和村民聊天：晚上只剩每周一次的情感档案（聊天要用），token 最省。</summary>
	Pure,

	/// <summary>聊天加上镇上的八卦、来信、周报、村民之间的小事（推荐）。</summary>
	Social,

	/// <summary>全都开：村民自己的人生、行情、钱包、后果……</summary>
	Full
}

/// <summary>
/// 三档玩法预设：每档把同一批开关全部设一遍（所以来回切换结果是确定的）；别的开关（亲密内容、敌意、按键……）不碰。
/// 选完以后单项开关照样能改。
/// </summary>
public static class PlayPresets
{
	/// <summary>
	/// Label：有存档进度的功能（关掉会停在原地），选低一档时列出来提醒“会停掉”。
	/// KeepOn：建在农场上的东西，预设只会打开、不会替你关掉。
	/// </summary>
	private sealed record Switch(Func<ModConfig, bool> Get, Action<ModConfig, bool> Set, PlayPreset From, Func<string>? Label = null, bool KeepOn = false);

	/// <summary>每个开关从哪一档开始打开。</summary>
	private static readonly Switch[] Switches =
	{
		// 活态社交起：镇上的八卦、来信、周报、村民之间的小事。
		new(c => c.RumorsOn, (c, v) => c.RumorsOn = v, PlayPreset.Social),
		new(c => c.MailOn, (c, v) => c.MailOn = v, PlayPreset.Social),
		new(c => c.GazetteOn, (c, v) => c.GazetteOn = v, PlayPreset.Social),
		new(c => c.VillagerMeetupsOn, (c, v) => c.VillagerMeetupsOn = v, PlayPreset.Social),
		new(c => c.VillagerBondsShift, (c, v) => c.VillagerBondsShift = v, PlayPreset.Social),
		new(c => c.EncountersOn, (c, v) => c.EncountersOn = v, PlayPreset.Social),
		new(c => c.NoticingOn, (c, v) => c.NoticingOn = v, PlayPreset.Social),
		new(c => c.MishapTeases, (c, v) => c.MishapTeases = v, PlayPreset.Social),
		new(c => c.TavernTalkOn, (c, v) => c.TavernTalkOn = v, PlayPreset.Social),
		new(c => c.DramaOn, (c, v) => c.DramaOn = v, PlayPreset.Social),
		new(c => c.BackbitingOn, (c, v) => c.BackbitingOn = v, PlayPreset.Social),
		new(c => c.VillagerGiftsOn, (c, v) => c.VillagerGiftsOn = v, PlayPreset.Social),
		new(c => c.ShoppingRemarks, (c, v) => c.ShoppingRemarks = v, PlayPreset.Social),
		new(c => c.TemperamentShifts, (c, v) => c.TemperamentShifts = v, PlayPreset.Social),
		new(c => c.SpouseChaptersOn, (c, v) => c.SpouseChaptersOn = v, PlayPreset.Social),
		new(c => c.PetThoughts, (c, v) => c.PetThoughts = v, PlayPreset.Social),
		new(c => c.WorldModuleOn, (c, v) => c.WorldModuleOn = v, PlayPreset.Social),
		new(c => c.JobBoardOn, (c, v) => c.JobBoardOn = v, PlayPreset.Social),
		new(c => c.ErrandsOn, (c, v) => c.ErrandsOn = v, PlayPreset.Social),
		// 完整生态才开：村民自己的人生和成长、经济、后果、小超市、配偶的日程。
		new(c => c.LifeOn, (c, v) => c.LifeOn = v, PlayPreset.Full, () => Tr.Get("shell.settings.lifeOn", "村民有自己的心愿")),
		new(c => c.VillagerCouplesOn, (c, v) => c.VillagerCouplesOn = v, PlayPreset.Full),
		new(c => c.SelfDiscoveryOn, (c, v) => c.SelfDiscoveryOn = v, PlayPreset.Full),
		new(c => c.VillagerGrowth, (c, v) => c.VillagerGrowth = v, PlayPreset.Full, () => Tr.Get("shell.settings.growth", "村民随经历成长")),
		new(c => c.MarketOn, (c, v) => c.MarketOn = v, PlayPreset.Full, () => Tr.Get("shell.settings.market", "市场")),
		new(c => c.PursesOn, (c, v) => c.PursesOn = v, PlayPreset.Full, () => Tr.Get("shell.settings.ledger", "村民账本")),
		new(c => c.ConsequencesOn, (c, v) => c.ConsequencesOn = v, PlayPreset.Full, () => Tr.Get("shell.settings.consequencesOn", "做错事有后果")),
		new(c => c.FarmerMart, (c, v) => c.FarmerMart = v, PlayPreset.Full, KeepOn: true),
		new(c => c.BlindBoxes, (c, v) => c.BlindBoxes = v, PlayPreset.Full, KeepOn: true),
		new(c => c.SpousePlanner, (c, v) => c.SpousePlanner = v, PlayPreset.Full, () => Tr.Get("shell.settings.spousePlan", "配偶的日常安排"))
	};

	public static string Key(PlayPreset p) => p.ToString().ToLowerInvariant();

	public static void Apply(ModConfig c, PlayPreset p)
	{
		foreach (Switch s in Switches)
		{
			if (p >= s.From || !s.KeepOn)
			{
				s.Set(c, p >= s.From);
			}
		}
		c.PlayPreset = Key(p);
	}

	/// <summary>换成这一档会停掉哪些正在用、有存档进度的功能（选之前写在告示上）。</summary>
	public static IReadOnlyList<string> WouldTurnOff(ModConfig c, PlayPreset p) =>
		Switches.Where(s => s.Label != null && p < s.From && s.Get(c)).Select(s => s.Label!()).Distinct().ToList();

	/// <summary>现在的开关正好是哪一档（单项改过就都不是）。</summary>
	public static PlayPreset? Matching(ModConfig c)
	{
		foreach (PlayPreset p in Enum.GetValues<PlayPreset>())
		{
			if (Switches.All(s => s.Get(c) == p >= s.From || (s.KeepOn && p < s.From)))
			{
				return p;
			}
		}
		return null;
	}

	/// <summary>token 用量：一到三颗星。</summary>
	public static int Stars(PlayPreset p) => (int)p + 1;

	public static string Name(PlayPreset p) => p switch
	{
		PlayPreset.Pure => Tr.Get("preset.pure", "纯净对话"),
		PlayPreset.Social => Tr.Get("preset.social", "活态社交"),
		_ => Tr.Get("preset.full", "完整生态")
	};

	public static IReadOnlyList<string> Includes(PlayPreset p) => p switch
	{
		PlayPreset.Pure => new[]
		{
			Tr.Get("preset.pure.1", "和村民用 AI 聊天，带快捷回复"),
			Tr.Get("preset.pure.2", "约出去、表白、求婚"),
			Tr.Get("preset.pure.3", "晚上几乎不跑后台：没有八卦、来信和周报")
		},
		PlayPreset.Social => new[]
		{
			Tr.Get("preset.social.1", "纯净对话的全部"),
			Tr.Get("preset.social.2", "八卦、村民来信、《鹈鹕镇周报》"),
			Tr.Get("preset.social.3", "村民之间的小互动、偶遇和剧情"),
			Tr.Get("preset.social.4", "委托板、托办、配偶小故事、宠物心里话")
		},
		_ => new[]
		{
			Tr.Get("preset.full.1", "活态社交的全部"),
			Tr.Get("preset.full.2", "村民自己的人生、恋爱和成长"),
			Tr.Get("preset.full.3", "行情、钱包和借钱、农夫小超市"),
			Tr.Get("preset.full.4", "做错事的后果、配偶每天的安排")
		}
	};
}
