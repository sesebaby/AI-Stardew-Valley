using System;
using System.Collections.Generic;

namespace AISV.Core.Family;

/// <summary>家庭晚餐圆桌轮流对话的一轮台词。</summary>
public sealed record DinnerRoundLine(string SpeakerName, string Text, bool IsChild);

/// <summary>婚后家庭日常的纯规则：结婚纪念日、家庭晚餐轮流对话、家具/新宠物评语与迎归热饮问候。</summary>
public static class SpouseHomeRules
{
	public const int DaysPerYear = 112;

	public const int WelcomeFromTime = 1700;

	public const int WelcomeUntilTime = 2300;

	public const int DinnerFromTime = 1830;

	public const int DinnerUntilTime = 2030;

	/// <summary>是否到达结婚纪念日（满一年及以上且季节日期相同，或婚龄整 112 天兜底）。</summary>
	public static bool IsWeddingAnniversary(int daysMarried, int weddingSeasonIndex, int todaySeasonIndex, int weddingDayOfMonth, int todayDayOfMonth)
	{
		if (daysMarried >= DaysPerYear - 1 && weddingSeasonIndex == todaySeasonIndex && weddingDayOfMonth == todayDayOfMonth)
		{
			return true;
		}
		return daysMarried >= DaysPerYear && daysMarried % DaysPerYear == 0;
	}

	/// <summary>生成 2–4 轮温馨且不重复的家庭晚餐桌对话：配偶开场，孩子俏皮接话（若有），配偶暖心收尾。</summary>
	public static IReadOnlyList<DinnerRoundLine> BuildDinnerRounds(string spouseDisplay, IReadOnlyList<string> childDisplays, string? seasonalTopic = null)
	{
		string spouse = string.IsNullOrWhiteSpace(spouseDisplay) ? "伴侣" : spouseDisplay.Trim();
		string topic = string.IsNullOrWhiteSpace(seasonalTopic) ? "忙碌了一整天" : seasonalTopic.Trim();

		List<string> kids = new List<string>(2);
		if (childDisplays != null)
		{
			for (int i = 0; i < childDisplays.Count && kids.Count < 2; i++)
			{
				string kid = (childDisplays[i] ?? "").Trim();
				if (kid.Length > 0)
				{
					kids.Add(kid);
				}
			}
		}

		List<DinnerRoundLine> rounds = new List<DinnerRoundLine>(4);
		if (kids.Count == 0)
		{
			string duoOpener = string.IsNullOrWhiteSpace(seasonalTopic)
				? "今晚只有咱们俩吃饭，快趁热动筷子，正好可以慢慢聊会儿天。"
				: $"在这{topic}里，今晚只有咱们俩吃饭，正好趁热动筷子慢慢聊会儿天。";
			rounds.Add(new DinnerRoundLine(spouse, duoOpener, false));
			rounds.Add(new DinnerRoundLine(spouse, "不管外面风吹雨打，只要和你坐在一张桌前，家里就一直暖烘烘的。", false));
			return rounds;
		}

		rounds.Add(new DinnerRoundLine(spouse, $"快洗手吃饭啦！{topic}能这样一家人整整齐齐坐下来，真是好滋味。", false));
		rounds.Add(new DinnerRoundLine(kids[0], "好香呀！我今天帮着擦了桌子，可以多盛半勺甜汤吗？", true));
		if (kids.Count >= 2)
		{
			rounds.Add(new DinnerRoundLine(kids[1], "我也要！明天我想跟着一起去院子里看小动物，吃完就乖乖去睡。", true));
		}
		rounds.Add(new DinnerRoundLine(spouse, "都有都有，慢点吃别噎着。今晚大家好好休息，明天又是元气满满的一天。", false));
		return rounds;
	}

	/// <summary>家里添置新家具时配偶的暖心评语。</summary>
	public static string BuildFurnitureComment(string spouseDisplay, string furnitureDisplay)
	{
		string item = string.IsNullOrWhiteSpace(furnitureDisplay) ? "新家具" : furnitureDisplay.Trim();
		string spouse = string.IsNullOrWhiteSpace(spouseDisplay) ? "" : spouseDisplay.Trim();
		return spouse.Length > 0
			? $"这件{item}摆在这儿太衬咱们家了！挑得真有眼光。"
			: $"这件{item}摆在这儿真好看，家里一下子更温馨了。";
	}

	/// <summary>家里迎来新宠物时配偶的欢迎语。</summary>
	public static string BuildNewPetComment(string spouseDisplay, string petName, string petType)
	{
		string name = string.IsNullOrWhiteSpace(petName) ? "小家伙" : petName.Trim();
		string species = MapPetSpecies(petType);
		string spouse = string.IsNullOrWhiteSpace(spouseDisplay) ? "" : spouseDisplay.Trim();
		return spouse.Length > 0
			? $"欢迎{species}{name}来到咱们家！以后屋里屋外可就更热闹啦。"
			: $"欢迎{species}{name}加入这个家！以后一起好好照料它吧。";
	}

	/// <summary>傍晚回家时配偶端上热饮的问候台词。</summary>
	public static string BuildWelcomeHomeLine(string spouseDisplay, string drinkName)
	{
		string drink = string.IsNullOrWhiteSpace(drinkName) ? "热茶" : drinkName.Trim();
		string spouse = string.IsNullOrWhiteSpace(spouseDisplay) ? "" : spouseDisplay.Trim();
		return spouse.Length > 0
			? $"你回来啦！刚泡好热腾腾的{drink}，快歇一会儿。"
			: $"欢迎回家！刚泡好热腾腾的{drink}，先暖暖手吧。";
	}

	public static string BuildAnniversaryLetterSubject(int yearsMarried)
	{
		int years = Math.Max(1, yearsMarried);
		return $"结婚 {years} 周年纪念日快乐";
	}

	public static string BuildAnniversaryLetterBody(string spouseDisplay, string farmerName, int yearsMarried)
	{
		int years = Math.Max(1, yearsMarried);
		string farmer = string.IsNullOrWhiteSpace(farmerName) ? "亲爱的" : farmerName.Trim();
		string spouse = string.IsNullOrWhiteSpace(spouseDisplay) ? "你的伴侣" : spouseDisplay.Trim();
		return $"亲爱的{farmer}：^^转眼我们已经一起走过整整 {years} 年了。谢谢你每天把家里和农场都照料得这么好，往后的每个春夏秋冬，我也想继续陪在你身边。^^   —— 永远爱你的 {spouse}";
	}

	private static string MapPetSpecies(string? petType)
	{
		return (petType ?? "").Trim().ToLowerInvariant() switch
		{
			"cat" => "小猫",
			"dog" => "小狗",
			"turtle" => "小乌龟",
			"" => "新伙伴",
			_ => petType!.Trim()
		};
	}
}
