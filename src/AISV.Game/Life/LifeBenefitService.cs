using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Life;
using AISV.Core.Text;
using AISV.Game.Companions;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.TerrainFeatures;

namespace AISV.Game.Life;

/// <summary>
/// 村民心愿达成后的长期回馈执行器：
/// 1) 玛鲁机器人（maru_invention）：非节日晴天清晨在农场自动浇灌最多 16 格未浇水作物；
/// 2) 镇上永久地标每日/每周互动福利（凉亭歇息回体力、照片墙鼓舞心情、钓鱼奖杯台送鱼饵、机器人日志）。
/// </summary>
public sealed class LifeBenefitService
{
	public const int MaxRobotWaterTiles = 16;

	private readonly Func<ModConfig> _config;

	private readonly SocialSystem _social;

	private readonly ILog _log;

	private readonly Func<LifeBook?>? _bookProvider;

	private readonly Func<LifeCatalog>? _catalogProvider;

	private readonly Dictionary<string, int> _lastLandmarkDay = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private int _lastWillyBaitDay = -7;

	public LifeBenefitService(Func<ModConfig> config, SocialSystem social, ILog log, Func<LifeBook?>? bookProvider = null, Func<LifeCatalog>? catalogProvider = null)
	{
		_config = config;
		_social = social;
		_log = log;
		_bookProvider = bookProvider;
		_catalogProvider = catalogProvider;
	}

	public string LastMorningAction { get; private set; } = "";

	public void ResetSession()
	{
		_lastLandmarkDay.Clear();
		_lastWillyBaitDay = -7;
		LastMorningAction = "";
	}

	/// <summary>每日清晨（仅房主）：检查已激活的长期回馈并运行自动化农场照料。</summary>
	public void OnDayStarted(LifeBook? book, LifeCatalog catalog, int today)
	{
		LastMorningAction = "";
		if (!Context.IsMainPlayer || book == null || !_config().ModOn || !_config().LifeOn)
		{
			return;
		}
		List<(LifeGoal Goal, LifeGoalDef Def, LifeBenefitDef Benefit)> active = LifeRules.ActiveBenefits(book, catalog);
		if (!active.Any(x => string.Equals(x.Def.Id, "maru_invention", StringComparison.OrdinalIgnoreCase)))
		{
			return;
		}
		if (Utility.isFestivalDay(Game1.dayOfMonth, Game1.season))
		{
			return;
		}
		Farm? farm = Game1.getFarm();
		if (farm == null || Game1.isRaining || Game1.isLightning || Game1.isSnowing || Game1.IsRainingHere(farm))
		{
			return;
		}

		int watered = 0;
		foreach (KeyValuePair<Vector2, TerrainFeature> pair in farm.terrainFeatures.Pairs)
		{
			if (pair.Value is HoeDirt dirt && FarmChoreExecutor.NeedsWater(dirt))
			{
				dirt.state.Value = HoeDirt.watered;
				watered++;
				if (watered >= MaxRobotWaterTiles)
				{
					break;
				}
			}
		}

		if (watered > 0)
		{
			LastMorningAction = Tr.Get("life.benefit.maruMorning", "玛鲁的浇水机器人今早替农场浇了 {{count}} 格作物。", ("count", watered));
			Game1.addHUDMessage(new HUDMessage(LastMorningAction, HUDMessage.newQuest_type));
			_log.Info(LastMorningAction);
		}
	}

	/// <summary>触发指定心愿地标的每日互动奖励（供 TownLandmarkRenderer 调用）。</summary>
	public bool ClaimLandmarkPerk(string goalId, out string toast)
	{
		toast = "";
		LifeBook? book = _bookProvider?.Invoke();
		LifeCatalog? catalog = _catalogProvider?.Invoke();
		if (book == null || catalog == null)
		{
			return false;
		}
		return ClaimLandmarkPerk(book, catalog, goalId, out toast);
	}

	/// <summary>触发指定心愿地标的每日互动奖励（每个地标每天至多领取一次）。</summary>
	public bool ClaimLandmarkPerk(LifeBook? book, LifeCatalog catalog, string goalId, out string toast)
	{
		toast = "";
		if (book == null || string.IsNullOrWhiteSpace(goalId) || !_config().ModOn || !_config().LifeOn)
		{
			return false;
		}
		(LifeGoal Goal, LifeGoalDef Def, LifeBenefitDef Benefit) match = LifeRules.ActiveBenefits(book, catalog)
			.FirstOrDefault(x => string.Equals(x.Def.Id, goalId, StringComparison.OrdinalIgnoreCase));
		if (match.Def == null)
		{
			return false;
		}

		int today = Game1.Date?.TotalDays ?? 0;
		if (_lastLandmarkDay.TryGetValue(match.Def.Id, out int lastDay) && lastDay == today)
		{
			toast = Tr.Get("life.benefit.cooldown", "这处地标今天已经歇过一回啦，明天再来转转吧。");
			return false;
		}
		_lastLandmarkDay[match.Def.Id] = today;

		switch (match.Def.Id.ToLowerInvariant())
		{
			case "robin_gazebo":
				if (Game1.player != null)
				{
					Game1.player.Stamina = Math.Min(Game1.player.MaxStamina, Game1.player.Stamina + 25f);
				}
				Game1.player?.doEmote(Character.happyEmote);
				toast = Tr.Get("life.benefit.perk.gazebo", "在罗宾搭的花架凉亭下乘凉歇了片刻（体力 +25）。");
				break;

			case "haley_exhibit":
				_social.Moods.Adjust("Haley", 6);
				Game1.player?.doEmote(Character.heartEmote);
				toast = Tr.Get("life.benefit.perk.exhibit", "你驻足欣赏海莉留下的照片墙，暖洋洋的灵感涌上心头。");
				break;

			case "willy_contest":
				if (today - _lastWillyBaitDay >= 7 && Game1.player != null)
				{
					Item bait = ItemRegistry.Create("(O)685", 1);
					if (Game1.player.addItemToInventoryBool(bait))
					{
						_lastWillyBaitDay = today;
						toast = Tr.Get("life.benefit.perk.willyBait", "威利的奖杯台旁留着一盒鱼饵和老渔夫的诀窍（鱼饵 +1）。");
						break;
					}
				}
				toast = Tr.Get("life.benefit.perk.willyTip", "老渔夫的幸运贴士：涨潮前后沿着栈桥西侧下竿最容易咬钩。");
				break;

			case "maru_invention":
				Game1.player?.doEmote(Character.exclamationEmote);
				string note = LastMorningAction.Length > 0
					? LastMorningAction
					: Tr.Get("life.benefit.maruIdle", "小机器人电量满格，指示灯一闪一闪地向你打招呼。");
				toast = Tr.Get("life.benefit.perk.maruBot", "查看了玛鲁的浇水机器人日志：{{note}}", ("note", note));
				break;

			default:
				toast = Tr.Get("life.benefit.perk.generic", "「{{title}}」：{{summary}}", ("title", match.Benefit.Title), ("summary", match.Benefit.Summary));
				break;
		}
		return true;
	}

	public IReadOnlyList<string> ActiveBenefitSummaries(LifeBook? book, LifeCatalog catalog)
	{
		if (book == null)
		{
			return Array.Empty<string>();
		}
		return LifeRules.ActiveBenefits(book, catalog)
			.Select(x => $"{x.Benefit.Title}：{x.Benefit.Summary}")
			.ToList();
	}
}
