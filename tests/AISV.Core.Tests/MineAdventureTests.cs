using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Companions;
using AISV.Core.Config;
using Xunit;

namespace AISV.Core.Tests;

public class MineAdventureTests
{
	// ---- CompanyRules ----

	[Theory]
	[InlineData("UndergroundMine1", true)]
	[InlineData("UndergroundMine120", true)]
	[InlineData("undergroundmine45", true)]
	[InlineData("SkullCave", true)]
	[InlineData("skullcave", true)]
	[InlineData("VolcanoDungeon0", true)]
	[InlineData("VolcanoDungeon9", true)]
	[InlineData("Caldera", true)]
	[InlineData("caldera", true)]
	[InlineData("Mine", false)]
	[InlineData("Town", false)]
	[InlineData("Club", false)]
	[InlineData("IslandSouth", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsMineOrVolcanoMatchesExpectedPrefixes(string? place, bool expected)
	{
		Assert.Equal(expected, CompanyRules.IsMineOrVolcano(place));
	}

	[Fact]
	public void NoFollowAllowMinesLetsMinesPassButStillBlocksRestrictedPlaces()
	{
		// 默认重载仍拦矿洞，兼容约见陪走旧规则
		Assert.True(CompanyRules.NoFollow("UndergroundMine12"));
		Assert.True(CompanyRules.NoFollow("SkullCave"));
		Assert.True(CompanyRules.NoFollow("VolcanoDungeon5"));
		Assert.True(CompanyRules.NoFollow("Caldera"));

		// allowMines = true 放行矿洞、头骨山洞、火山地牢、火山口及姜岛火山通行地图
		Assert.False(CompanyRules.NoFollow("UndergroundMine12", allowMines: true));
		Assert.False(CompanyRules.NoFollow("SkullCave", allowMines: true));
		Assert.False(CompanyRules.NoFollow("VolcanoDungeon5", allowMines: true));
		Assert.False(CompanyRules.NoFollow("Caldera", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandSouth", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandNorth", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandWest", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandEast", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandFieldOffice", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandSouthEast", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandSouthEastCave", allowMines: true));
		Assert.False(CompanyRules.NoFollow("IslandFarmHouse", allowMines: true)); // 由 Seeker.MayEnter 走 MayEnterHome 管控
		Assert.True(CompanyRules.IsGingerIslandRoute("IslandNorth"));
		Assert.False(CompanyRules.IsGingerIslandRoute("QiNutRoom"));

		// allowMines = false 与默认一致（姜岛与矿洞全部照旧拦截）
		Assert.True(CompanyRules.NoFollow("UndergroundMine12", allowMines: false));
		Assert.True(CompanyRules.NoFollow("VolcanoDungeon5", allowMines: false));
		Assert.True(CompanyRules.NoFollow("IslandSouth"));
		Assert.True(CompanyRules.NoFollow("IslandSouth", allowMines: false));
		Assert.True(CompanyRules.NoFollow("IslandNorth", allowMines: false));
		Assert.True(CompanyRules.NoFollow("IslandFarmHouse", allowMines: false));

		// 私密/特殊禁区依然拦截
		Assert.True(CompanyRules.NoFollow("Club", allowMines: true));
		Assert.True(CompanyRules.NoFollow("BathHouse_MensLocker", allowMines: true));
		Assert.True(CompanyRules.NoFollow("BathHouse_WomensLocker", allowMines: true));
		Assert.True(CompanyRules.NoFollow("MovieTheater", allowMines: true));
		Assert.True(CompanyRules.NoFollow("QiNutRoom", allowMines: true));
		Assert.True(CompanyRules.NoFollow("IslandHut", allowMines: true));
		Assert.True(CompanyRules.NoFollow("WizardHouseBasement", allowMines: true));
		Assert.True(CompanyRules.NoFollow("Sewer", allowMines: true));
		Assert.True(CompanyRules.NoFollow("BugLand", allowMines: true));
		Assert.True(CompanyRules.NoFollow("WitchSwamp", allowMines: true));
		Assert.True(CompanyRules.NoFollow("", allowMines: true));
		Assert.True(CompanyRules.NoFollow(null, allowMines: true));

		// 普通户外照常放行
		Assert.False(CompanyRules.NoFollow("Farm", allowMines: true));
		Assert.False(CompanyRules.NoFollow("Mine", allowMines: true));
		Assert.False(CompanyRules.NoFollow("BoatTunnel", allowMines: true));
	}

	// ---- TacticState ----

	[Fact]
	public void TacticStateExpiresAfter15SecondsAndTracksFraction()
	{
		Assert.Equal(900, TacticState.DurationTicks);
		TacticState state = new TacticState();
		Assert.Equal(TacticOrder.None, state.Order);
		Assert.Equal(TacticOrder.None, state.Active(0));
		Assert.Equal(0f, state.RemainingFraction(0));

		state.Set(TacticOrder.Focus, 100);
		Assert.Equal(TacticOrder.Focus, state.Order);
		Assert.Equal(100, state.SetAtTick);
		Assert.Equal(1000, state.ExpiresAtTick);
		Assert.Equal(TacticOrder.Focus, state.Active(100));
		Assert.Equal(1f, state.RemainingFraction(100), 3);
		Assert.Equal(1f, state.RemainingFraction(50), 3);
		Assert.Equal(0.5f, state.RemainingFraction(550), 3);
		Assert.Equal(TacticOrder.Focus, state.Active(999));
		Assert.True(state.RemainingFraction(999) > 0f);

		// 到达 ExpiresAtTick 即过期
		Assert.Equal(TacticOrder.None, state.Active(1000));
		Assert.Equal(0f, state.RemainingFraction(1000));
		Assert.Equal(TacticOrder.None, state.Active(1500));

		// Set(None) 与 Clear 立即清空
		state.Set(TacticOrder.Guard, 2000);
		Assert.Equal(TacticOrder.Guard, state.Active(2100));
		state.Set(TacticOrder.None, 2200);
		Assert.Equal(TacticOrder.None, state.Order);
		Assert.Equal(0f, state.RemainingFraction(2200));

		state.Set(TacticOrder.Retreat, 3000);
		state.Clear();
		Assert.Equal(TacticOrder.None, state.Active(3000));
	}

	// ---- MineTacticRules ----

	[Fact]
	public void CombatStatsScalesWithLevelWeaponProfessionsAndTactic()
	{
		var lv0 = MineTacticRules.CombatStats(0, 0, 0, false, false, false, false, TacticOrder.None);
		Assert.Equal(4, lv0.Min);
		Assert.Equal(10, lv0.Max);
		Assert.Equal(48, lv0.CooldownTicks);
		Assert.Equal(1.0f, lv0.Knockback, 3);
		Assert.True(lv0.CritChance > 0f);
		Assert.Equal(3.0f, lv0.CritMult, 3);

		// 强武器在低战斗等级下接管下限
		var strongWeapon = MineTacticRules.CombatStats(1, 100, 150, false, false, false, false, TacticOrder.None);
		Assert.Equal(60, strongWeapon.Min);
		Assert.Equal(108, strongWeapon.Max);

		// 畸形武器面板也保证 Max >= Min + 2
		var degenerate = MineTacticRules.CombatStats(-3, 50, 10, false, false, false, false, TacticOrder.None);
		Assert.True(degenerate.Max >= degenerate.Min + 2);

		// 职业叠加
		var baseStats = MineTacticRules.CombatStats(10, 60, 80, false, false, false, false, TacticOrder.None);
		var fighterBrute = MineTacticRules.CombatStats(10, 60, 80, true, true, false, false, TacticOrder.None);
		Assert.True(fighterBrute.Min > baseStats.Min);
		Assert.True(fighterBrute.Max > baseStats.Max);
		Assert.Equal((int)Math.Round(baseStats.Min * 1.1 * 1.15), fighterBrute.Min);

		var scoutDesperado = MineTacticRules.CombatStats(10, 60, 80, false, false, true, true, TacticOrder.None);
		Assert.Equal(baseStats.CritChance * 1.5f, scoutDesperado.CritChance, 4);
		Assert.Equal(baseStats.CritMult * 2.0f, scoutDesperado.CritMult, 4);
		Assert.Equal(6.0f, scoutDesperado.CritMult, 4);

		// 单次命中结算：Desperado 仅一次 6x 暴击，不再叠加引擎二次乘算变成 12x
		Assert.Equal(50, MineTacticRules.ResolveHitDamage(50, isCrit: false, scoutDesperado.CritMult, attackBuff: 0));
		Assert.Equal(300, MineTacticRules.ResolveHitDamage(50, isCrit: true, scoutDesperado.CritMult, attackBuff: 0));
		Assert.Equal(309, MineTacticRules.ResolveHitDamage(50, isCrit: true, scoutDesperado.CritMult, attackBuff: 3));
		Assert.Equal(1, MineTacticRules.ResolveHitDamage(0, isCrit: false, 3.0f, attackBuff: -5));

		// 四种战术调优
		var focus = MineTacticRules.CombatStats(10, 60, 80, false, false, false, false, TacticOrder.Focus);
		Assert.Equal(42, focus.CooldownTicks);
		Assert.Equal(0.9f, focus.Knockback, 3);
		Assert.True(focus.Min > baseStats.Min);

		var guard = MineTacticRules.CombatStats(10, 60, 80, false, false, false, false, TacticOrder.Guard);
		Assert.Equal(48, guard.CooldownTicks);
		Assert.Equal(1.6f, guard.Knockback, 3);

		var heal = MineTacticRules.CombatStats(10, 60, 80, false, false, false, false, TacticOrder.Heal);
		var retreat = MineTacticRules.CombatStats(10, 60, 80, false, false, false, false, TacticOrder.Retreat);
		Assert.Equal(54, heal.CooldownTicks);
		Assert.Equal(54, retreat.CooldownTicks);
		Assert.True(heal.Max < baseStats.Max);
		Assert.Equal(heal, retreat);
	}

	[Theory]
	[InlineData("765", 3)]
	[InlineData("(O)765", 3)]
	[InlineData("46", 2)]
	[InlineData("764", 2)]
	[InlineData("VolcanoGoldNode", 2)]
	[InlineData("volcanogoldnode", 2)]
	[InlineData("95", 2)]
	[InlineData("2", 2)]
	[InlineData("4", 2)]
	[InlineData("6", 2)]
	[InlineData("8", 2)]
	[InlineData("10", 2)]
	[InlineData("12", 2)]
	[InlineData("14", 2)]
	[InlineData("290", 1)]
	[InlineData("850", 1)]
	[InlineData("751", 0)]
	[InlineData("849", 0)]
	[InlineData("BasicCoalNode0", 0)]
	[InlineData("BasicCoalNode1", 0)]
	[InlineData("VolcanoCoalNode0", 0)]
	[InlineData("VolcanoCoalNode1", 0)]
	[InlineData("75", 0)]
	[InlineData("77", 0)]
	[InlineData("816", 0)]
	[InlineData("819", 0)]
	[InlineData("843", 0)]
	[InlineData("847", 0)]
	[InlineData("CalicoEggStone_0", 0)]
	[InlineData("668", 0)]
	[InlineData("", 0)]
	[InlineData(null, 0)]
	public void RequiredPickaxeLevelCoversSdv16ItemIds(string? itemId, int expected)
	{
		Assert.Equal(expected, MineTacticRules.RequiredPickaxeLevel(itemId));
	}

	[Theory]
	[InlineData("765", true)]
	[InlineData("(O)764", true)]
	[InlineData("VolcanoGoldNode", true)]
	[InlineData("290", true)]
	[InlineData("751", true)]
	[InlineData("849", true)]
	[InlineData("850", true)]
	[InlineData("46", true)]
	[InlineData("95", true)]
	[InlineData("2", true)]
	[InlineData("14", true)]
	[InlineData("44", true)]
	[InlineData("BasicCoalNode0", true)]
	[InlineData("VolcanoCoalNode1", true)]
	[InlineData("75", true)]
	[InlineData("819", true)]
	[InlineData("843", true)]
	[InlineData("CalicoEggStone_2", true)]
	[InlineData("668", false)]
	[InlineData("670", false)]
	[InlineData("343", false)]
	[InlineData("450", false)]
	[InlineData("845", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsMineOreOrGemSeparatesValuableNodesFromPlainRocks(string? itemId, bool expected)
	{
		Assert.Equal(expected, MineTacticRules.IsMineOreOrGem(itemId));
	}

	[Theory]
	[InlineData("(O)74", true)]
	[InlineData("74", true)]
	[InlineData("(O)72", true)]
	[InlineData("72", true)]
	[InlineData("(O)386", true)]
	[InlineData("386", true)]
	[InlineData("(O)896", true)]
	[InlineData("896", true)]
	[InlineData("(BC)272", true)]
	[InlineData("272", true)]
	[InlineData("(o)74", true)]
	[InlineData("(O)272", false)]
	[InlineData("(O)378", false)]
	[InlineData("390", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsRareMineItemRecognizesQualifiedAndPlainIds(string? id, bool expected)
	{
		Assert.Equal(expected, MineTacticRules.IsRareMineItem(id));
	}

	[Theory]
	[InlineData("Serpent", true)]
	[InlineData("Royal Serpent", true)]
	[InlineData("Iridium Bat", true)]
	[InlineData("Lava Bat", true)]
	[InlineData("Mummy", true)]
	[InlineData("Mummy Dangerous", true)]
	[InlineData("Pepper Rex", true)]
	[InlineData("Magma Sprite", true)]
	[InlineData("Magma Sparker", true)]
	[InlineData("Lava Lurk", true)]
	[InlineData("Squid Kid", true)]
	[InlineData("Squid Kid Dangerous", true)]
	[InlineData("Green Slime", false)]
	[InlineData("Bat", false)]
	[InlineData("Frost Bat", false)]
	[InlineData("Rock Crab", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void IsBigMonsterRecognizesDangerousMineEnemies(string? name, bool expected)
	{
		Assert.Equal(expected, MineTacticRules.IsBigMonster(name));
	}

	[Theory]
	[InlineData(200, TacticOrder.Heal, 50)]
	[InlineData(200, TacticOrder.None, 36)]
	[InlineData(200, TacticOrder.Focus, 36)]
	[InlineData(100, TacticOrder.Heal, 25)]
	[InlineData(100, TacticOrder.Guard, 18)]
	[InlineData(50, TacticOrder.Heal, 15)]
	[InlineData(50, TacticOrder.None, 15)]
	[InlineData(10, TacticOrder.Heal, 10)]
	[InlineData(0, TacticOrder.Heal, 0)]
	[InlineData(-5, TacticOrder.Heal, 0)]
	public void HealAmountAppliesTacticRatioFloorAndCeiling(int maxHealth, TacticOrder tactic, int expected)
	{
		Assert.Equal(expected, MineTacticRules.HealAmount(maxHealth, tactic));
	}

	// ---- BanterPrefetchPool ----

	[Fact]
	public void PrefetchPoolCapsAtFourDeduplicatesClampsAndConsumesFifo()
	{
		BanterPrefetchPool pool = new BanterPrefetchPool();
		pool.Store("Abigail", "danger", new[]
		{
			"阿比盖尔：“小心身后！”",
			"小心身后",
			"快往后退！",
			"别硬扛，喝药！",
			"注意飞蛇俯冲！",
			"第五条应该被截掉！"
		});

		Assert.Equal(4, pool.Count("abigail", "DANGER"));
		Assert.True(pool.TryTake("Abigail", "danger", out string l1));
		Assert.Equal("小心身后！", l1);
		Assert.True(pool.TryTake("Abigail", "danger", out string l2));
		Assert.Equal("快往后退！", l2);
		Assert.True(pool.TryTake("Abigail", "danger", out string l3));
		Assert.Equal("别硬扛，喝药！", l3);
		Assert.True(pool.TryTake("Abigail", "danger", out string l4));
		Assert.Equal("注意飞蛇俯冲！", l4);
		Assert.False(pool.TryTake("Abigail", "danger", out string empty));
		Assert.Equal("", empty);

		pool.Store("Sam", "loot", new[] { "哇发财了！" });
		pool.Clear();
		Assert.Equal(0, pool.Count("Sam", "loot"));
	}

	[Fact]
	public async Task PrefetchPoolIsThreadSafeUnderConcurrentStoreAndTake()
	{
		BanterPrefetchPool pool = new BanterPrefetchPool();
		ConcurrentBag<string> taken = new ConcurrentBag<string>();

		Task[] writers = Enumerable.Range(0, 8).Select(w => Task.Run(() =>
		{
			for (int i = 0; i < 40; i++)
			{
				pool.Store($"Npc{w}", "danger", new[] { $"提醒{w}_{i}！" });
			}
		})).ToArray();

		Task[] readers = Enumerable.Range(0, 8).Select(r => Task.Run(() =>
		{
			for (int i = 0; i < 50; i++)
			{
				if (pool.TryTake($"Npc{r}", "danger", out string line))
				{
					taken.Add(line);
				}
			}
		})).ToArray();

		await Task.WhenAll(writers.Concat(readers));
		Assert.All(taken, s => Assert.InRange(s.Length, 1, MineBanterRules.MaxCjkChars));
	}

	// ---- MineBanterRules ----

	[Fact]
	public void BanterConstantsAndPrioritiesMatchSpec()
	{
		Assert.Equal(45, MineBanterRules.LowHealthCdSeconds);
		Assert.Equal(30, MineBanterRules.SwarmCdSeconds);
		Assert.Equal(8, MineBanterRules.GlobalGapSeconds);
		Assert.Equal(5, MineBanterRules.MinPrefetchFloorStep);
		Assert.Equal(24, MineBanterRules.DailyAiCallCap);

		Assert.Equal(BanterPriority.P0, MineBanterRules.PriorityOf(BanterEventKind.LowHealth));
		Assert.Equal(BanterPriority.P0, MineBanterRules.PriorityOf(BanterEventKind.Swarm));
		Assert.Equal(BanterPriority.P1, MineBanterRules.PriorityOf(BanterEventKind.RareLoot));
		Assert.Equal(BanterPriority.P1, MineBanterRules.PriorityOf(BanterEventKind.BigKill));
		Assert.Equal(BanterPriority.P1, MineBanterRules.PriorityOf(BanterEventKind.TacticAck));
		Assert.Equal(BanterPriority.P2, MineBanterRules.PriorityOf(BanterEventKind.Milestone));
		Assert.Equal(BanterPriority.P2, MineBanterRules.PriorityOf(BanterEventKind.LateNight));
		Assert.Equal(BanterPriority.P2, MineBanterRules.PriorityOf(BanterEventKind.DuoBanter));
		Assert.Equal(BanterPriority.P2, MineBanterRules.PriorityOf(BanterEventKind.LadderSpotted));
	}

	[Theory]
	[InlineData(false, 5, true)]
	[InlineData(false, 10, true)]
	[InlineData(false, 20, true)]
	[InlineData(false, 40, true)]
	[InlineData(false, 80, true)]
	[InlineData(false, 100, true)]
	[InlineData(false, 120, true)]
	[InlineData(false, 15, false)]
	[InlineData(false, 121, false)]
	[InlineData(false, 145, true)] // 头骨 25 层
	[InlineData(false, 170, true)] // 头骨 50 层
	[InlineData(false, 220, true)] // 头骨 100 层
	[InlineData(false, 270, true)] // 头骨 150 层
	[InlineData(false, 130, false)]
	[InlineData(true, 5, true)]
	[InlineData(true, 9, true)]
	[InlineData(true, 10, true)]
	[InlineData(true, 4, false)]
	[InlineData(true, 0, false)]
	public void IsMilestoneFloorCoversMinesSkullCavernAndVolcano(bool isVolcano, int level, bool expected)
	{
		Assert.Equal(expected, MineBanterRules.IsMilestoneFloor(isVolcano, level));
	}

	[Theory]
	[InlineData(2300, true)]
	[InlineData(2400, true)]
	[InlineData(2500, true)]
	[InlineData(2250, false)]
	[InlineData(2330, false)]
	[InlineData(2600, false)]
	public void IsLateNightMarkMatchesExactHourMarks(int timeOfDay, bool expected)
	{
		Assert.Equal(expected, MineBanterRules.IsLateNightMark(timeOfDay));
	}

	[Fact]
	public void FindRelatedPairMatchesBuiltinPairsAndReturnsNullOtherwise()
	{
		var pair1 = MineBanterRules.FindRelatedPair(new[] { "Sebastian", "Abigail" });
		Assert.NotNull(pair1);
		Assert.Equal(("Abigail", "Sebastian"), pair1!.Value);

		var pair2 = MineBanterRules.FindRelatedPair(new[] { "leah", "penny", "elliott" });
		Assert.NotNull(pair2);
		Assert.Equal(("leah", "elliott"), pair2!.Value);

		Assert.NotNull(MineBanterRules.FindRelatedPair(new[] { "Linus", "Wizard" }));
		Assert.NotNull(MineBanterRules.FindRelatedPair(new[] { "Clint", "Emily" }));

		// 无预置配对或人数不足时返回 null
		Assert.Null(MineBanterRules.FindRelatedPair(new[] { "Gus", "Pam" }));
		Assert.Null(MineBanterRules.FindRelatedPair(new[] { "Abigail" }));
		Assert.Null(MineBanterRules.FindRelatedPair(new[] { "Abigail", "abigail" }));
		Assert.Null(MineBanterRules.FindRelatedPair(Array.Empty<string>()));
	}

	[Fact]
	public void ClampLineStripsFormattingAndEnforcesCjkAndLatinHardCaps()
	{
		Assert.Equal("小心飞蛇！", MineBanterRules.ClampLine("- **阿比盖尔**：“小心飞蛇！”（挥剑）"));
		Assert.Equal("Watch out!", MineBanterRules.ClampLine("```txt\nSebastian: \"Watch out!\" (whispers)\n```"));
		Assert.Equal("23:00了，快回去吧！", MineBanterRules.ClampLine("23:00了，快回去吧！"));
		Assert.Equal("Don't drop your guard!", MineBanterRules.ClampLine("'Don't drop your guard!'"));
		Assert.Equal("小心背后！", MineBanterRules.ClampLine("作为一个AI，我很乐意帮忙。小心背后！"));
		Assert.Equal("", MineBanterRules.ClampLine("（轻笑）"));

		// CJK 硬控 ≤ 15 字
		string longCjk = MineBanterRules.ClampLine("这是一句特别特别长的矿洞吐槽测试用来验证硬截断绝对不能超过十五个字");
		Assert.InRange(longCjk.Length, 1, 15);

		// 拉丁语硬控 ≤ 45 字符且按词尾截断
		string longEn = MineBanterRules.ClampLine("Watch out everyone there are way too many serpents charging straight toward us right now");
		Assert.InRange(longEn.Length, 1, 45);
		Assert.DoesNotContain("serpent", longEn); // 在词尾断开，不截断单词一半

		// 西里尔语硬控 ≤ 45 字符且按词尾截断
		string longRu = MineBanterRules.ClampLine("Осторожно позади тебя летит огромный королевский змей прямо сюда");
		Assert.InRange(longRu.Length, 1, 45);
	}

	[Fact]
	public void MicroFingerprintAndPromptsAreCompactAndWellFormed()
	{
		string fp = MineBanterRules.MicroFingerprint("阿比盖尔", "爱冒险、爱吃紫水晶、有点叛逆", "爽快活泼，带点少年气");
		Assert.Contains("阿比盖尔", fp);
		Assert.Contains("爱冒险", fp);
		Assert.InRange(fp.Length, 10, 120);

		(string pSys, string pUser) = MineBanterRules.BuildPrefetchPrompt(fp, "头骨山洞第 25 层", "Chinese (中文)", "阿哲");
		Assert.Contains("danger", pSys);
		Assert.Contains("15", pSys);
		Assert.Contains("头骨山洞第 25 层", pUser);

		(string sSys, string sUser) = MineBanterRules.BuildSinglePrompt(fp, BanterEventKind.RareLoot, "五彩碎片", "Chinese (中文)", "阿哲");
		Assert.Contains("15", sSys);
		Assert.Contains("五彩碎片", sUser);

		string fpB = MineBanterRules.MicroFingerprint("塞巴斯蒂安", "冷静寡言、怕晒太阳", "懒散吐槽");
		(string dSys, string dUser) = MineBanterRules.BuildDuoPrompt(fp, "阿比盖尔", fpB, "塞巴斯蒂安", "矿洞第 40 层", "Chinese (中文)", "阿哲");
		Assert.Contains("{\"a\":", dSys);
		Assert.Contains("阿比盖尔", dUser);
		Assert.Contains("塞巴斯蒂安", dUser);
	}

	[Fact]
	public void ParsePrefetchHandlesJsonLabeledLinesAndFallback()
	{
		// JSON（带代码块和尾逗号）
		string json = "```json\n{\"danger\":[\"阿比盖尔：小心背后！\",\"快喝药！\"],\"loot\":[\"哇，五彩碎片！\"],\"banter\":[\"这层还挺凉快\",],}\n```";
		var parsed = MineBanterRules.ParsePrefetch(json);
		Assert.Equal(new[] { "小心背后！", "快喝药！" }, parsed["danger"]);
		Assert.Equal(new[] { "哇，五彩碎片！" }, parsed["loot"]);
		Assert.Equal(new[] { "这层还挺凉快" }, parsed["banter"]);

		// 文本行格式
		string lines = "danger: 后面来怪了！\ndanger: 血线太低快补血\nloot: 赚大了是钻石！\nbanter: 走，继续往下冲";
		var fromLines = MineBanterRules.ParsePrefetch(lines);
		Assert.Equal(2, fromLines["danger"].Count);
		Assert.Single(fromLines["loot"]);
		Assert.Single(fromLines["banter"]);

		// 纯行兜底
		string plain = "1. 躲开史莱姆！\n2. 撑住别倒！\n3. 挖到铱矿啦！\n4. 这趟不亏";
		var fromPlain = MineBanterRules.ParsePrefetch(plain);
		Assert.Equal(2, fromPlain["danger"].Count);
		Assert.Single(fromPlain["loot"]);
		Assert.Single(fromPlain["banter"]);
	}

	[Fact]
	public void ParseDuoHandlesJsonAndPlainTwoLines()
	{
		var fromJson = MineBanterRules.ParseDuo("```json\n{\"a\":\"这层怪好多！\",\"b\":\"别逞能，跟着我。\"}\n```");
		Assert.NotNull(fromJson);
		Assert.Equal(("这层怪好多！", "别逞能，跟着我。"), fromJson!.Value);

		var fromNames = MineBanterRules.ParseDuo("{\"Abigail\":\"看我一剑！\",\"Sebastian\":\"省点力气吧。\"}", "Abigail", "Sebastian");
		Assert.NotNull(fromNames);
		Assert.Equal(("看我一剑！", "省点力气吧。"), fromNames!.Value);

		var fromPlain = MineBanterRules.ParseDuo("Abigail: 挖到紫水晶啦！\nSebastian: 别又当零食啃了。");
		Assert.NotNull(fromPlain);
		Assert.Equal(("挖到紫水晶啦！", "别又当零食啃了。"), fromPlain!.Value);

		Assert.Null(MineBanterRules.ParseDuo("只有一句"));
		Assert.Null(MineBanterRules.ParseDuo(""));
	}

	// ---- MineHighlightTracker ----

	[Fact]
	public void HighlightTrackerPicksTopTwoDiverseHighlightsAndResets()
	{
		MineHighlightTracker tracker = new MineHighlightTracker();
		tracker.RecordCompanion("Abigail");
		tracker.RecordCompanion("Sebastian");
		tracker.RecordFloor("头骨山洞", 170, isVolcano: false); // Skull Cavern 50
		tracker.RecordBigKill("Royal Serpent", "Abigail");
		tracker.RecordRareLoot("钻石", "Sebastian", "(O)72");
		tracker.RecordRareLoot("五彩碎片", "Abigail", "(O)74");
		tracker.RecordClutchSave("Sebastian", healthAfter: 45);

		Assert.True(tracker.HasHighlights);
		Assert.Equal(2, tracker.Companions.Count);
		Assert.Equal(170, tracker.DeepestFloor);

		IReadOnlyList<string> top2 = tracker.BuildExitHighlights(2, "阿哲");
		Assert.Equal(2, top2.Count);
		// 权重最高：五彩碎片 (100) + 残血救场 (95)
		Assert.Contains("五彩碎片", top2[0]);
		Assert.Contains("Sebastian", top2[1]);

		// BuildExitHighlights 自动 Reset
		Assert.False(tracker.HasHighlights);
		Assert.Empty(tracker.Companions);
		Assert.Equal(0, tracker.DeepestFloor);
		Assert.Empty(tracker.BuildExitHighlights(2));
	}

	[Fact]
	public void HighlightTrackerRespectsMaxCountAndIgnoresShallowQuietRuns()
	{
		MineHighlightTracker tracker = new MineHighlightTracker();
		tracker.RecordCompanion("Sam");
		tracker.RecordFloor("矿洞", 5, isVolcano: false);
		Assert.False(tracker.HasHighlights);
		Assert.Empty(tracker.BuildExitHighlights(2));

		tracker.RecordFloor("火山地牢", 9, isVolcano: true);
		tracker.RecordBigKill("Magma Sprite", "Sam");
		IReadOnlyList<string> one = tracker.BuildExitHighlights(1, "阿哲");
		Assert.Single(one);
		Assert.Contains("火山地牢第 9 层", one[0]);
	}

	// ---- OfferPrompts / ModConfig / SlotRouter / TokenLedger ----

	[Fact]
	public void OfferPromptsIncludesMineFollowAndMineFightFishTasks()
	{
		string face = OfferPrompts.Json(squad: true, texting: false);
		Assert.DoesNotContain("矿洞你不下去", face);
		Assert.Contains("下矿", face);
		Assert.Contains("火山", face);
		Assert.Contains("water、harvest、forage、clear、animals、fish、mine、fight", face);

		string noMines = OfferPrompts.Json(squad: true, texting: false, allowMines: false);
		Assert.DoesNotContain("mine、fight", noMines);
		Assert.Contains("fish", noMines);

		string text = OfferPrompts.Json(squad: true, texting: true);
		Assert.DoesNotContain("mine", text);
		Assert.DoesNotContain("fight", text);
	}

	[Fact]
	public void ModConfigMineDefaultsAndTacticsHotkeyNormalization()
	{
		ModConfig d = new ModConfig();
		Assert.True(d.CrewMinesOn);
		Assert.True(d.MineBanterOn);
		Assert.Equal("G", d.KeyTacticsWheel);

		Assert.Equal("G", new ModConfig { KeyTacticsWheel = "  G  " }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "   " }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "T" }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "t" }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "OemQuestion" }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "None" }.Normalize().KeyTacticsWheel);
		Assert.Equal("", new ModConfig { KeyTacticsWheel = "///!!!" }.Normalize().KeyTacticsWheel);
		Assert.Equal("G", new ModConfig { KeyTacticsWheel = "T, G, OemQuestion" }.Normalize().KeyTacticsWheel);
		Assert.Equal("G, LeftShoulder", new ModConfig { KeyTacticsWheel = "G, LeftShoulder" }.Normalize().KeyTacticsWheel);
	}

	[Theory]
	[InlineData("mine_prefetch")]
	[InlineData("mine_banter")]
	public void MineRequestsRouteToNonEssentialBackgroundSlotWithLabel(string requestName)
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify(requestName));
		Assert.False(SlotRouter.IsEssential(requestName));
		Assert.NotEqual(requestName, TokenLedger.Label(requestName));
	}
}
