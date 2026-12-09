using System;
using System.Collections.Generic;
using AISV.Core.Text;

namespace AISV.Core.Fashion;

/// <summary>
/// 星落餐吧双周周五换装舞会纯规则（零 SMAPI/SDV/MonoGame 依赖）：
/// 1) 每两周周五（第 5 / 19 日）19:00–23:30 开场、01:40 硬清场，严格互斥节日与拍卖会之夜；
/// 2) 5 套主题池及校验过的星露谷 1.6 原版 <c>(H)</c> 推荐帽饰；
/// 3) 穿搭关键词与帽饰契合度离线打分、确定性多农夫+NPC 排名、三位评委离线兜底评语与历史上限裁剪。
/// </summary>
public static class MasqueradeRules
{
	public const int StartTime = 1900;

	public const int EndTime = 2330;

	public const int CurfewForceEndTime = 2540;

	public const int RemindTime = 1800;

	public const string DefaultVenue = "Saloon";

	public const int DefaultAnchorX = 24;

	public const int DefaultAnchorY = 19;

	public const int MinScore = 55;

	public const int MaxScore = 99;

	public const int WinnerFriendshipBonus = 75;

	public const int ParticipantFriendshipBonus = 25;

	public static readonly string[] JudgeNpcs = { "Emily", "Haley", "Gus" };

	private static readonly MasqueradeThemeSpec[] ThemePool =
	{
		new(
			Id: "starlight_gala",
			Title: "星光复古之夜",
			Hint: "礼帽、三重冕、复古西装或晚礼服最出彩，今晚把餐吧走成红毯！",
			Keywords: new[]
			{
				"礼帽", "礼服", "西装", "燕尾", "复古", "三重冕", "时尚", "魔法", "星光", "丝绒", "红", "紫", "金", "黑",
				"top hat", "tiara", "fedora", "bowler", "gown", "suit", "tux", "formal", "vintage", "retro", "fashion", "magic"
			},
			SuggestedHatIds: new[] { "(H)2", "(H)26", "(H)47", "(H)41", "(H)1", "(H)19" }),
		new(
			Id: "sea_breeze",
			Title: "海风夏日派对",
			Hint: "草帽、太阳镜、热带风发饰与蓝白清爽穿搭，一秒带回仲夏海滩。",
			Keywords: new[]
			{
				"草帽", "太阳镜", "墨镜", "水手", "热带", "度假", "海滩", "沙滩", "泳装", "西瓜", "凉帽", "海盗", "蓝", "白", "清凉",
				"straw", "sunglass", "shades", "sailor", "tropical", "resort", "beach", "swim", "summer", "pirate", "watermelon"
			},
			SuggestedHatIds: new[] { "(H)4", "(H)88", "(H)13", "(H)30", "(H)20", "(H)17", "(H)62" }),
		new(
			Id: "autumn_harvest",
			Title: "丰收秋韵风尚",
			Hint: "软呢帽、蘑菇帽、采集者帽搭暖棕或枫叶橙黄，把秋日丰收穿在身上。",
			Keywords: new[]
			{
				"丰收", "秋", "软呢", "采集", "蘑菇", "平顶", "圆顶", "田园", "毛衣", "格纹", "马甲", "棕", "橙", "黄", "红",
				"fedora", "forager", "mushroom", "bowler", "flat", "autumn", "fall", "harvest", "plaid", "sweater", "vest"
			},
			SuggestedHatIds: new[] { "(H)42", "(H)90", "(H)19", "(H)1", "(H)63", "(H)7" }),
		new(
			Id: "forest_fairy",
			Title: "秘境森系奇遇",
			Hint: "雏菊发卡、蝴蝶结、女巫帽、青蛙帽或精灵系配色，尽显森林奇幻灵感。",
			Keywords: new[]
			{
				"森林", "森系", "雏菊", "蝴蝶结", "女巫", "神秘", "青蛙", "猫耳", "魔法", "花", "绿", "粉", "紫",
				"daisy", "bow", "witch", "arcane", "frog", "cat", "fairy", "forest", "floral", "ribbon"
			},
			SuggestedHatIds: new[] { "(H)29", "(H)70", "(H)60", "(H)78", "(H)32", "(H)12", "(H)77" }),
		new(
			Id: "mine_chic",
			Title: "酷飒探险工装",
			Hint: "护目镜、牛仔帽、斑点头巾或硬核皮靴，把矿洞冒险气场搬上酒馆 T 台！",
			Keywords: new[]
			{
				"护目镜", "牛仔", "矿工", "头盔", "工装", "夹克", "皮衣", "靴", "猎人", "头巾", "探险", "黑", "灰", "棕",
				"goggles", "cowboy", "helmet", "boots", "jacket", "hunter", "bandana", "mine", "explorer", "leather"
			},
			SuggestedHatIds: new[] { "(H)89", "(H)0", "(H)83", "(H)33", "(H)34", "(H)15", "(H)52" })
	};

	public static IReadOnlyList<MasqueradeThemeSpec> Themes => ThemePool;

	public static MasqueradeThemeSpec DefaultTheme => ThemePool[0];

	/// <summary>每两周周五（第 5 日与第 19 日）为舞会夜；与节日及拍卖会同夜严格互斥。</summary>
	public static bool IsMasqueradeNight(int day, bool isFestivalDay, bool auctionScheduledTonight)
		=> !isFestivalDay
		   && !auctionScheduledTonight
		   && day is >= 1 and <= 28
		   && day % 7 == 5
		   && (day == 5 || day == 19);

	/// <summary>当日或前一日是否为舞会前夕（供 NPC 换装偏向礼帽/舞会配饰）。</summary>
	public static bool IsMasqueradeEveDay(int day)
		=> day is 4 or 5 or 18 or 19;

	public static bool IsWithinEventWindow(int timeOfDay)
		=> timeOfDay >= StartTime && timeOfDay < EndTime;

	/// <summary>按年、季、双周序号与世界种子确定性轮换抽取主题，相邻两期绝不重复。</summary>
	public static MasqueradeThemeSpec PickTheme(int year, string? season, int day, int worldSeed = 0)
	{
		int seasonIdx = (season ?? "spring").Trim().ToLowerInvariant() switch
		{
			"summer" => 1,
			"fall" => 2,
			"winter" => 3,
			_ => 0
		};
		int fortnightSlot = day >= 15 ? 1 : 0;
		int nightOrdinal = (Math.Max(1, year) - 1) * 8 + seasonIdx * 2 + fortnightSlot;
		int seedOffset = (int)(Math.Abs((long)unchecked(worldSeed * 31 + 17)) % ThemePool.Length);
		int index = (nightOrdinal + seedOffset) % ThemePool.Length;
		if (index < 0)
		{
			index += ThemePool.Length;
		}
		return ThemePool[index];
	}

	/// <summary>按主题 ID、中文标题或当前本地化标题查找主题（用于调试命令、跨语言同步与存档恢复）。</summary>
	public static MasqueradeThemeSpec? FindTheme(string? idOrQuery)
	{
		if (string.IsNullOrWhiteSpace(idOrQuery))
		{
			return null;
		}
		string q = idOrQuery.Trim();
		for (int i = 0; i < ThemePool.Length; i++)
		{
			MasqueradeThemeSpec t = ThemePool[i];
			if (string.Equals(t.Id, q, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(t.Title, q, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(GetThemeTitle(t), q, StringComparison.OrdinalIgnoreCase))
			{
				return t;
			}
		}
		for (int i = 0; i < ThemePool.Length; i++)
		{
			MasqueradeThemeSpec t = ThemePool[i];
			if (t.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
				|| t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
				|| GetThemeTitle(t).Contains(q, StringComparison.OrdinalIgnoreCase))
			{
				return t;
			}
		}
		return null;
	}

	public static string GetThemeTitle(MasqueradeThemeSpec? theme)
	{
		MasqueradeThemeSpec spec = theme ?? DefaultTheme;
		return Tr.Get($"fashion.masquerade.theme.{spec.Id}.title", spec.Title);
	}

	public static string GetThemeHint(MasqueradeThemeSpec? theme)
	{
		MasqueradeThemeSpec spec = theme ?? DefaultTheme;
		return Tr.Get($"fashion.masquerade.theme.{spec.Id}.hint", spec.Hint);
	}

	public static string GetPhaseLabel(string? phase) => MasqueradePhase.Normalize(phase) switch
	{
		MasqueradePhase.Scheduled => Tr.Get("fashion.masquerade.phase.scheduled", "今晚 19:00 开场"),
		MasqueradePhase.Gathering => Tr.Get("fashion.masquerade.phase.gathering", "入场集结"),
		MasqueradePhase.Runway => Tr.Get("fashion.masquerade.phase.runway", "T台走秀中"),
		MasqueradePhase.Judging => Tr.Get("fashion.masquerade.phase.judging", "评委合议中"),
		MasqueradePhase.Awarded => Tr.Get("fashion.masquerade.phase.awarded", "颁奖留影"),
		_ => Tr.Get("fashion.masquerade.phase.closed", "已散场")
	};

	/// <summary>根据主题推荐帽饰与穿搭关键词契合度计算确定性离线分数（55–99）。</summary>
	public static int ScoreEntryOffline(MasqueradeEntryRecord? entry, MasqueradeThemeSpec? theme, int seed = 0)
	{
		if (entry == null)
		{
			return MinScore;
		}
		MasqueradeThemeSpec spec = theme ?? DefaultTheme;
		int score = 66;

		string hatId = (entry.HatId ?? "").Trim();
		if (hatId.Length > 0)
		{
			bool suggested = false;
			for (int i = 0; i < spec.SuggestedHatIds.Length; i++)
			{
				if (string.Equals(spec.SuggestedHatIds[i], hatId, StringComparison.OrdinalIgnoreCase))
				{
					suggested = true;
					break;
				}
			}
			score += suggested ? 16 : 6;
		}

		string summary = (entry.OutfitSummary ?? "").Trim();
		string shirtName = (entry.ShirtName ?? "").Trim();
		string pantsName = (entry.PantsName ?? "").Trim();
		string searchText = summary;
		if (shirtName.Length > 0 && !searchText.Contains(shirtName, StringComparison.OrdinalIgnoreCase))
		{
			searchText = searchText.Length > 0 ? $"{searchText} {shirtName}" : shirtName;
		}
		if (pantsName.Length > 0 && !searchText.Contains(pantsName, StringComparison.OrdinalIgnoreCase))
		{
			searchText = searchText.Length > 0 ? $"{searchText} {pantsName}" : pantsName;
		}
		if (searchText.Length > 0)
		{
			int hits = 0;
			for (int i = 0; i < spec.Keywords.Length; i++)
			{
				string kw = spec.Keywords[i];
				if (!string.IsNullOrEmpty(kw) && searchText.Contains(kw, StringComparison.OrdinalIgnoreCase))
				{
					hits++;
					if (hits >= 3)
					{
						break;
					}
				}
			}
			score += hits * 5;
			if (searchText.Length >= 8)
			{
				score += 3;
			}
		}

		uint jitter = StableHash($"{entry.ActorId}|{spec.Id}|{seed}") % 6u;
		score += (int)jitter;
		return Math.Clamp(score, MinScore, MaxScore);
	}

	/// <summary>
	/// 对多农夫与 NPC 走秀队列进行确定性排名（分数降序 → 登台顺序升序 → ActorId 字典序升序），
	/// 同步写入每条记录的 1-based <see cref="MasqueradeEntryRecord.Rank"/> 并返回排好序的列表。
	/// </summary>
	public static List<MasqueradeEntryRecord> RankEntries(IList<MasqueradeEntryRecord>? entries)
	{
		List<MasqueradeEntryRecord> ranked = new();
		if (entries == null || entries.Count == 0)
		{
			return ranked;
		}
		for (int i = 0; i < entries.Count; i++)
		{
			if (entries[i] != null)
			{
				ranked.Add(entries[i]);
			}
		}
		ranked.Sort((a, b) =>
		{
			int cmpScore = b.Score.CompareTo(a.Score);
			if (cmpScore != 0)
			{
				return cmpScore;
			}
			int cmpOrder = a.QueueOrder.CompareTo(b.QueueOrder);
			if (cmpOrder != 0)
			{
				return cmpOrder;
			}
			return StringComparer.OrdinalIgnoreCase.Compare(a.ActorId ?? "", b.ActorId ?? "");
		});
		for (int i = 0; i < ranked.Count; i++)
		{
			ranked[i].Rank = i + 1;
		}
		return ranked;
	}

	/// <summary>生成艾米丽 / 海莉 / 格斯三位评委的离线兜底评语。</summary>
	public static string BuildOfflineJudgeComment(
		MasqueradeEntryRecord? entry,
		MasqueradeThemeSpec? theme,
		int rank,
		string? judgeDisplayName = null)
	{
		MasqueradeThemeSpec spec = theme ?? DefaultTheme;
		string themeTitle = GetThemeTitle(spec);
		string who = string.IsNullOrWhiteSpace(entry?.DisplayName)
			? Tr.Get("fashion.masquerade.defaultGuest", "参赛嘉宾")
			: entry!.DisplayName.Trim();
		int pick = Math.Abs((rank <= 0 ? 1 : rank) + (entry?.QueueOrder ?? 0)) % 3;

		if (rank == 1)
		{
			return pick switch
			{
				0 => Tr.Get("fashion.masquerade.comment.emilyTop", "艾米丽：{{name}}这一身太契合「{{theme}}」的灵气了，全场焦点实至名归！", ("name", who), ("theme", themeTitle)),
				1 => Tr.Get("fashion.masquerade.comment.haleyTop", "海莉：{{name}}在聚光灯下质感拉满，完全就是「{{theme}}」杂志封面水准！", ("name", who), ("theme", themeTitle)),
				_ => Tr.Get("fashion.masquerade.comment.gusTop", "格斯：{{name}}把星落餐吧的气氛彻底点燃了，今晚头牌非你莫属！", ("name", who))
			};
		}

		string judge = !string.IsNullOrWhiteSpace(judgeDisplayName)
			? judgeDisplayName.Trim()
			: pick switch
			{
				0 => Tr.Get("fashion.masquerade.judge.emily", "艾米丽"),
				1 => Tr.Get("fashion.masquerade.judge.haley", "海莉"),
				_ => Tr.Get("fashion.masquerade.judge.gus", "格斯")
			};

		return pick switch
		{
			0 => Tr.Get("fashion.masquerade.comment.emilyGood", "{{judge}}：配色层次很有巧思，走在「{{theme}}」的灯光下格外讨喜。", ("judge", judge), ("theme", themeTitle)),
			1 => Tr.Get("fashion.masquerade.comment.haleyGood", "{{judge}}：轮廓干净利落，再添一件点睛配饰就能稳冲榜首啦。", ("judge", judge)),
			_ => Tr.Get("fashion.masquerade.comment.gusGood", "{{judge}}：台风稳健又亲切，客人们都在吧台边为你鼓掌呢！", ("judge", judge))
		};
	}

	/// <summary>生成颁奖瞬间三位评委在舞台上开口的离线兜底欢呼台词。</summary>
	public static (string EmilyLine, string HaleyLine, string GusLine) BuildOfflineJudgeLines(
		MasqueradeThemeSpec? theme,
		string winnerDisplayName,
		int winnerScore)
	{
		string themeTitle = GetThemeTitle(theme);
		string winner = string.IsNullOrWhiteSpace(winnerDisplayName)
			? Tr.Get("fashion.masquerade.defaultGuest", "参赛嘉宾")
			: winnerDisplayName.Trim();
		return (
			Tr.Get("fashion.masquerade.judgeLine.emily", "今晚「{{theme}}」的灵气冠军是{{winner}}（{{score}}分）！太闪耀了！", ("theme", themeTitle), ("winner", winner), ("score", winnerScore)),
			Tr.Get("fashion.masquerade.judgeLine.haley", "别动别动，{{winner}}站到聚光灯正中间，这张舞会大合影我要拍成头版！", ("winner", winner)),
			Tr.Get("fashion.masquerade.judgeLine.gus", "恭喜{{winner}}拔得头筹！大伙儿举杯同欢，今晚的星落餐吧真热闹！", ("winner", winner))
		);
	}

	/// <summary>幂等登记一次舞会颁奖结算 ID，并裁剪列表上限至 <see cref="MasqueradeBook.MaxAwardedSettlementIds"/>。</summary>
	public static bool TryMarkSettlementAwarded(MasqueradeBook? book, string? settlementId)
	{
		if (book == null || string.IsNullOrWhiteSpace(settlementId))
		{
			return false;
		}
		book.AwardedSettlementIds ??= new List<string>();
		string clean = settlementId.Trim();
		for (int i = 0; i < book.AwardedSettlementIds.Count; i++)
		{
			if (string.Equals(book.AwardedSettlementIds[i], clean, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}
		}
		book.AwardedSettlementIds.Add(clean);
		while (book.AwardedSettlementIds.Count > MasqueradeBook.MaxAwardedSettlementIds)
		{
			book.AwardedSettlementIds.RemoveAt(0);
		}
		return true;
	}

	/// <summary>将本晚舞会档案写入历史记录顶部（同 NightId 覆盖），并严格裁剪至 <see cref="MasqueradeBook.MaxHistory"/>（24 条）。</summary>
	public static void RecordHistory(MasqueradeBook? book, MasqueradeNightRecord? night)
	{
		if (book == null || night == null || string.IsNullOrWhiteSpace(night.NightId))
		{
			return;
		}
		book.History ??= new List<MasqueradeNightRecord>();
		MasqueradeNightRecord snapshot = CloneNight(night);
		for (int i = book.History.Count - 1; i >= 0; i--)
		{
			if (string.Equals(book.History[i]?.NightId, snapshot.NightId, StringComparison.OrdinalIgnoreCase))
			{
				book.History.RemoveAt(i);
			}
		}
		book.History.Insert(0, snapshot);
		while (book.History.Count > MasqueradeBook.MaxHistory)
		{
			book.History.RemoveAt(book.History.Count - 1);
		}
		if (night.TotalDay > book.LastNightDay)
		{
			book.LastNightDay = night.TotalDay;
		}
	}

	public static MasqueradeNightRecord CloneNight(MasqueradeNightRecord source)
	{
		List<MasqueradeEntryRecord> clonedEntries = new(source.Entries?.Count ?? 0);
		if (source.Entries != null)
		{
			for (int i = 0; i < source.Entries.Count; i++)
			{
				MasqueradeEntryRecord e = source.Entries[i];
				if (e == null)
				{
					continue;
				}
				clonedEntries.Add(new MasqueradeEntryRecord
				{
					ActorId = e.ActorId ?? "",
					DisplayName = e.DisplayName ?? "",
					IsFarmer = e.IsFarmer,
					FarmerId = e.FarmerId,
					OutfitSummary = e.OutfitSummary ?? "",
					HatId = e.HatId ?? "",
					ShirtId = e.ShirtId ?? "",
					ShirtName = e.ShirtName ?? "",
					ShirtColorHex = e.ShirtColorHex ?? "",
					PantsId = e.PantsId ?? "",
					PantsName = e.PantsName ?? "",
					PantsColorHex = e.PantsColorHex ?? "",
					QueueOrder = e.QueueOrder,
					Score = e.Score,
					Rank = e.Rank,
					JudgeComment = e.JudgeComment ?? ""
				});
			}
		}
		return new MasqueradeNightRecord
		{
			NightId = source.NightId ?? "",
			TotalDay = source.TotalDay,
			Year = source.Year,
			Season = source.Season ?? "spring",
			Day = source.Day,
			ThemeId = source.ThemeId ?? "",
			ThemeTitle = source.ThemeTitle ?? "",
			Venue = source.Venue ?? DefaultVenue,
			AnchorX = source.AnchorX,
			AnchorY = source.AnchorY,
			Phase = source.Phase ?? MasqueradePhase.Closed,
			Entries = clonedEntries,
			WinnerId = source.WinnerId ?? "",
			WinnerName = source.WinnerName ?? "",
			GroupPhotoKey = source.GroupPhotoKey ?? "",
			Awarded = source.Awarded,
			SettlementId = source.SettlementId ?? ""
		};
	}

	private static uint StableHash(string text)
	{
		unchecked
		{
			uint hash = 2166136261u;
			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];
				if (c >= 'A' && c <= 'Z')
				{
					c = (char)(c + 32);
				}
				hash ^= (byte)(c & 0xFF);
				hash *= 16777619u;
				if (c > 0xFF)
				{
					hash ^= (byte)(c >> 8);
					hash *= 16777619u;
				}
			}
			return hash;
		}
	}
}
