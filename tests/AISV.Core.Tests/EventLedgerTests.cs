using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Prompts;
using AISV.Core.Social;
using AISV.Core.Storage;
using Xunit;

namespace AISV.Core.Tests;

public class EventLedgerTests
{
	private static (EventLedger Ledger, DocumentStore Store) CreateLedger()
	{
		DocumentStore store = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		return (new EventLedger(() => store), store);
	}

	[Fact]
	public void RecordDeduplicatesSameDayAndMarksStoreDirty()
	{
		(EventLedger ledger, DocumentStore store) = CreateLedger();
		GameDate day1 = new GameDate(5, "spring", 1);

		EventLedgerEntry? first = ledger.Record("talk", "在海边一起聊了星空", new[] { "Abigail" }, null, day1, 0.6f);
		EventLedgerEntry? dup = ledger.Record("talk", "在海边一起聊了星空", new[] { "Abigail" }, null, day1, 0.6f);
		EventLedgerEntry? second = ledger.Record("gift", "送了一块紫水晶", new[] { "Abigail" }, new[] { "Sam" }, day1, 0.7f);
		EventLedgerEntry? nextDay = ledger.Record("talk", "在海边一起聊了星空", new[] { "Abigail" }, null, new GameDate(6, "spring", 1), 0.6f);

		Assert.NotNull(first);
		Assert.Equal("ev_5_01", first!.Id);
		Assert.Same(first, dup);
		Assert.NotNull(second);
		Assert.Equal("ev_5_02", second!.Id);
		Assert.NotNull(nextDay);
		Assert.Equal("ev_6_03", nextDay!.Id);
		Assert.True(store.IsDirty);
		Assert.Equal(3, ledger.RecentForNpc("Abigail").Count);
		Assert.Equal(3, ledger.RecentForNpc("Abigail", 6).Count);
		Assert.Single(ledger.RecentForNpc("Sam", 6));
	}

	[Fact]
	public void HighlightsRespectThreeAutoAndTwoManualSlotsPerNpc()
	{
		(EventLedger ledger, _) = CreateLedger();
		GameDate d1 = new GameDate(1, "spring", 1);
		GameDate d2 = new GameDate(2, "spring", 1);
		GameDate d3 = new GameDate(3, "spring", 1);
		GameDate d4 = new GameDate(4, "spring", 1);

		EventLedgerEntry m1 = ledger.Record("confession", "在雨夜里互相表明心意", new[] { "Abigail" }, null, d1, 0.9f)!;
		EventLedgerEntry m2 = ledger.Record("proposal", "在海边递出了美人鱼吊坠", new[] { "Abigail" }, null, d2, 1.0f)!;
		EventLedgerEntry m3 = ledger.Record("wedding", "在镇广场办了婚礼", new[] { "Abigail" }, null, d3, 1.0f)!;
		EventLedgerEntry m4 = ledger.Record("wish", "一起许下新年愿望", new[] { "Abigail" }, null, d4, 0.9f)!;

		Assert.True(m1.Pinned);
		Assert.True(m2.Pinned);
		Assert.True(m3.Pinned);
		Assert.False(m4.Pinned); // 自动高光最多 3 个
		Assert.Equal(3, ledger.HighlightsOf("Abigail").Count);

		EventLedgerEntry e1 = ledger.Record("mine", "一起下矿打到第 40 层", new[] { "Abigail" }, null, d1, 0.8f)!;
		EventLedgerEntry e2 = ledger.Record("festival", "花舞节一起跳了第一支舞", new[] { "Abigail" }, null, d2, 0.8f)!;
		EventLedgerEntry e3 = ledger.Record("talk", "在酒馆弹了一晚上琴", new[] { "Abigail" }, null, d3, 0.7f)!;
		EventLedgerEntry unrelated = ledger.Record("talk", "帮海莉修好了相机", new[] { "Haley" }, null, d3, 0.7f)!;

		Assert.False(ledger.PinManual("Abigail", unrelated.Id).Success);

		PinResult p1 = ledger.PinManual("Abigail", e1.Id);
		PinResult p1Again = ledger.PinManual("Abigail", e1.Id);
		PinResult p2 = ledger.PinManual("Abigail", e2.Id);
		PinResult p3 = ledger.PinManual("Abigail", e3.Id);

		Assert.True(p1.Success);
		Assert.True(p1Again.Success); // 幂等
		Assert.True(p2.Success);
		Assert.False(p3.Success);
		Assert.True(p3.Full); // 手动高光上限 2 个、总计 5 个
		Assert.Equal(5, ledger.HighlightsOf("Abigail").Count);

		// 取消钉选后可再钉新事件，且原事件 Pinned 复位
		Assert.True(ledger.Unpin("Abigail", e1.Id));
		Assert.False(e1.Pinned);
		Assert.Equal(4, ledger.HighlightsOf("Abigail").Count);
		Assert.True(ledger.PinManual("Abigail", e3.Id).Success);
		Assert.True(e3.Pinned);
	}

	[Fact]
	public void EbbinghausRetentionDecaysAndRecallAddsFifteenPercentStabilityPerMention()
	{
		EventLedgerEntry low = new EventLedgerEntry { Day = 1, Importance = 0.2f, RecallCount = 0 };
		EventLedgerEntry high = new EventLedgerEntry { Day = 1, Importance = 0.9f, RecallCount = 0 };
		EventLedgerEntry recalledTwice = new EventLedgerEntry { Day = 1, Importance = 0.2f, RecallCount = 2 };

		float rLow10 = EventLedger.Retention(low, 11);
		float rHigh10 = EventLedger.Retention(high, 11);
		float rRecalled10 = EventLedger.Retention(recalledTwice, 11);

		Assert.True(rLow10 < 1f && rLow10 > 0f);
		Assert.True(rHigh10 > rLow10);
		Assert.True(rRecalled10 > rLow10);

		// 精确验证 +15% 稳定度公式：halfLife = 3.5 + 0.5*10.5 = 8.75, stability(2) = 1.30
		EventLedgerEntry mid = new EventLedgerEntry { Day = 1, Importance = 0.5f, RecallCount = 2 };
		float expected = MathF.Pow(0.5f, 10f / (8.75f * 1.30f));
		Assert.InRange(EventLedger.Retention(mid, 11), expected - 0.0001f, expected + 0.0001f);
	}

	[Fact]
	public void ProjectForNpcCapsAtTopSixAndRespectsCharBudget()
	{
		(EventLedger ledger, _) = CreateLedger();
		for (int i = 1; i <= 9; i++)
		{
			ledger.Record("talk", $"第{i}次聊起矿洞与音乐会的事情", new[] { "Abigail" }, null, new GameDate(i, "spring", 1), importance: i * 0.1f);
		}
		string projected = ledger.ProjectForNpc("Abigail", today: 10, maxEntries: 6, maxChars: 750);
		int entryLines = projected.Split('\n').Count(l => l.StartsWith("[ev_", StringComparison.Ordinal));
		Assert.Equal(6, entryLines);
		Assert.True(projected.Length <= 750);
		Assert.Contains("Y1 春", projected);

		string tight = ledger.ProjectForNpc("Abigail", today: 10, maxEntries: 6, maxChars: 120);
		Assert.True(tight.Length <= 120);
	}

	[Fact]
	public void VerifyAndSealCapsuleRejectsHallucinatedIdsWrongNpcAndResealing()
	{
		(EventLedger ledger, _) = CreateLedger();
		EventLedgerEntry a1 = ledger.Record("talk", "和阿比盖尔在墓园练习挥剑", new[] { "Abigail" }, null, new GameDate(1, "spring", 1), 0.5f)!;
		EventLedgerEntry a2 = ledger.Record("mine", "和阿比盖尔一起在矿洞捡到紫水晶", new[] { "Abigail" }, null, new GameDate(2, "spring", 1), 0.6f)!;
		EventLedgerEntry other = ledger.Record("talk", "帮谢恩整理鸡舍", new[] { "Shane" }, null, new GameDate(3, "spring", 1), 0.5f)!;

		// 空摘要或全假编号被拒绝
		Assert.False(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "", new[] { a1.Id }, 20));
		Assert.False(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天回忆", new[] { "ev_999_99" }, 20));
		// 别的 NPC 的事件不能当成阿比盖尔的证据
		Assert.False(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天回忆", new[] { other.Id }, 20));

		// 混合真假编号时仅保留合法证据并封存
		Assert.True(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天一起在墓园练剑并在矿洞找紫水晶。", new[] { a1.Id, "ev_fake_01", other.Id, a2.Id }, 20));
		IReadOnlyList<MemoryCapsule> capsules = ledger.CapsulesOf("Abigail");
		Assert.Single(capsules);
		Assert.True(capsules[0].Sealed);
		Assert.Equal(new[] { a1.Id, a2.Id }, capsules[0].EvidenceIds);

		// 已封存胶囊严格只读，不可覆写
		Assert.False(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "试图篡改封存内容", new[] { a1.Id }, 25));
		Assert.Equal("春天一起在墓园练剑并在矿洞找紫水晶。", ledger.CapsulesOf("Abigail")[0].Summary);
	}

	[Fact]
	public void CompressionCandidatesAndPruneExpiredWorkCorrectly()
	{
		(EventLedger ledger, _) = CreateLedger();
		EventLedgerEntry e1 = ledger.Record("talk", "春天聊到冒险小说", new[] { "Abigail" }, null, new GameDate(1, "spring", 1), 0.2f)!;
		EventLedgerEntry e2 = ledger.Record("gift", "春天送了南瓜派", new[] { "Abigail" }, null, new GameDate(2, "spring", 1), 0.2f)!;
		EventLedgerEntry pinned = ledger.Record("confession", "春夜在山顶告白", new[] { "Abigail" }, null, new GameDate(3, "spring", 1), 0.9f)!;

		IReadOnlyList<CompressionBatch> batches = ledger.CollectCompressionCandidates(new GameDate(20, "spring", 1));
		CompressionBatch batch = Assert.Single(batches);
		Assert.Equal("Abigail", batch.Npc);
		Assert.Equal("Y1-spring", batch.PeriodKey);
		Assert.Equal(2, batch.Entries.Count); // pinned 不进压缩候选

		Assert.True(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天聊起小说还收到了南瓜派。", new[] { e1.Id, e2.Id }, 20));
		Assert.Empty(ledger.CollectCompressionCandidates(new GameDate(20, "spring", 1)));

		// 过久（>28天）且低于保持度阈值的未钉选事件会被清理，钉选事件保留
		int pruned = ledger.PruneExpired(new GameDate(6, "summer", 1).TotalDays); // day 34
		Assert.Equal(2, pruned);
		IReadOnlyList<EventLedgerEntry> remaining = ledger.RecentForNpc("Abigail", new GameDate(6, "summer", 1).TotalDays);
		Assert.Single(remaining);
		Assert.Equal(pinned.Id, remaining[0].Id);
	}

	[Fact]
	public void NoteRecallDetectsHitsAvoidsStopwordsAndFlagsCrossSeason()
	{
		(EventLedger ledger, _) = CreateLedger();
		EventLedgerEntry springEntry = ledger.Record("gift", "一起去矿洞探险还捡了紫水晶", new[] { "Abigail" }, null, new GameDate(5, "spring", 1), 0.7f)!;
		EventLedgerEntry latinEntry = ledger.Record("talk", "Discussed chronosphere and starfruit jam", new[] { "Abigail" }, null, new GameDate(6, "spring", 1), 0.6f)!;
		ledger.Record("talk", "今天天气不错", new[] { "Abigail" }, null, new GameDate(7, "spring", 1), 0.4f);

		// 停用词不误触发
		RecallResult miss = ledger.NoteRecall("Abigail", "今天真是开心啊，我们随便聊聊吧。", new GameDate(10, "spring", 1));
		Assert.False(miss.Matched);

		// 同季命中
		RecallResult sameSeason = ledger.NoteRecall("Abigail", "你还记得上次紫水晶和矿洞探险吗？", new GameDate(12, "spring", 1));
		Assert.True(sameSeason.Matched);
		Assert.False(sameSeason.CrossSeason);
		Assert.Equal(springEntry.Id, sameSeason.EntryId);
		Assert.Equal(1, springEntry.RecallCount);
		Assert.Equal(12, springEntry.LastRecalledDay);

		// 单个英文词不误触发，两个 >=5 字母特征词跨季命中
		Assert.False(ledger.NoteRecall("Abigail", "I still remember that starfruit jam!", new GameDate(4, "summer", 1)).Matched);
		RecallResult crossSeason = ledger.NoteRecall("Abigail", "I still remember the chronosphere and starfruit jam!", new GameDate(4, "summer", 1));
		Assert.True(crossSeason.Matched);
		Assert.True(crossSeason.CrossSeason);
		Assert.Equal(latinEntry.Id, crossSeason.EntryId);
	}

	[Fact]
	public void NoteRecallAvoidsCommonGreetingsFramingAndSingleWords()
	{
		(EventLedger ledger, _) = CreateLedger();
		ledger.Record("talk", "农夫说「早上好，记得注意休息，别太累」，心情真不错", new[] { "Abigail" }, null, new GameDate(2, "spring", 1), 0.5f);
		ledger.Record("talk", "Good morning, nice work at home today, hope you feel well tomorrow", new[] { "Abigail" }, null, new GameDate(3, "spring", 1), 0.5f);

		RecallResult cjkGreeting = ledger.NoteRecall("Abigail", "回应「早上好，在农场里别太累，记得注意休息，天气真不错，谢谢你」", new GameDate(8, "spring", 1));
		RecallResult enGreeting = ledger.NoteRecall("Abigail", "Good morning! Nice work at home today, hope you feel well tomorrow!", new GameDate(8, "spring", 1));

		Assert.False(cjkGreeting.Matched);
		Assert.False(enGreeting.Matched);

		// 封存胶囊 CrossSeason 按时期与天数判定，不硬编码 true
		EventLedgerEntry e1 = ledger.Record("mine", "一起深入火山熔岩洞寻找龙牙", new[] { "Abigail" }, null, new GameDate(1, "spring", 1), 0.6f)!;
		Assert.True(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天深入火山熔岩洞寻找龙牙。", new[] { e1.Id }, 15));
		RecallResult sameSeasonCapsule = ledger.NoteRecall("Abigail", "还记得火山熔岩洞寻找龙牙吗", new GameDate(20, "spring", 1));
		Assert.True(sameSeasonCapsule.Matched);
		Assert.False(sameSeasonCapsule.CrossSeason);

		RecallResult nextSeasonCapsule = ledger.NoteRecall("Abigail", "还记得火山熔岩洞寻找龙牙吗", new GameDate(2, "summer", 1));
		Assert.True(nextSeasonCapsule.Matched);
		Assert.True(nextSeasonCapsule.CrossSeason);
	}

	[Fact]
	public void PruneExpiredKeepsMultiNpcUnsealedEntriesUntilAllSealAndFestivalMergesParticipants()
	{
		(EventLedger ledger, DocumentStore store) = CreateLedger();
		// 15..28 天区间内的多 NPC 事件：importance=0.1, day=1, today=21 -> Retention < 0.12
		EventLedgerEntry shared = ledger.Record("talk", "在花舞节排练草坪上一起练习", new[] { "Abigail", "Sam" }, null, new GameDate(1, "spring", 1), 0.1f)!;
		EventLedgerEntry abigailOnly = ledger.Record("talk", "阿比盖尔单独在墓园练剑", new[] { "Abigail" }, null, new GameDate(2, "spring", 1), 0.1f)!;
		EventLedgerEntry samOnly = ledger.Record("talk", "山姆在海边练吉他", new[] { "Sam" }, null, new GameDate(3, "spring", 1), 0.1f)!;

		Assert.True(ledger.VerifyAndSealCapsule("Abigail", "Y1-spring", "春天在墓园练剑。", new[] { abigailOnly.Id }, 21));

		// 只有 Abigail 封存且 shared 不在 EvidenceIds 中 -> shared 必须保留，abigailOnly 被清理
		int prunedFirst = ledger.PruneExpired(21);
		Assert.Equal(1, prunedFirst);
		Assert.Contains(ledger.RecentForNpc("Abigail"), e => e.Id == shared.Id);
		Assert.Contains(ledger.RecentForNpc("Sam"), e => e.Id == shared.Id);

		// Sam 也封存同一季度后，所有相关者均已封存 -> shared 可安全清理
		Assert.True(ledger.VerifyAndSealCapsule("Sam", "Y1-spring", "春天在海边练吉他。", new[] { samOnly.Id }, 21));
		int prunedSecond = ledger.PruneExpired(21);
		Assert.Equal(2, prunedSecond);
		Assert.DoesNotContain(ledger.RecentForNpc("Abigail"), e => e.Id == shared.Id);

		// 节日去重会合并新的参与者与目击者
		GameDate festDay = new GameDate(13, "spring", 1);
		EventLedgerEntry? f1 = ledger.Record("festival", "蛋蛋节广场寻蛋", new[] { "Abigail" }, new[] { "Sam" }, festDay, 0.7f);
		EventLedgerEntry? f2 = ledger.Record("festival", "蛋蛋节广场寻蛋", new[] { "Sam", "Sebastian" }, new[] { "Haley" }, festDay, 0.7f);
		Assert.Same(f1, f2);
		Assert.Equal(new[] { "Abigail", "Sam", "Sebastian" }, f1!.Participants);
		Assert.Equal(new[] { "Haley" }, f1.Witnesses);

		// 无实例缓存：外部导入 store 数据立即可见
		DocumentStore remoteStore = new DocumentStore(new MemoryBackend(), NullLog.Instance);
		EventLedger remoteLedger = new EventLedger(() => remoteStore);
		remoteLedger.Record("gift", "联机主机写入的紫水晶礼物", new[] { "Abigail" }, null, new GameDate(14, "spring", 1), 0.8f);
		store.Import(EventLedger.Path, remoteStore.Export(EventLedger.Path)!);
		Assert.Contains(ledger.RecentForNpc("Abigail"), e => e.Summary == "联机主机写入的紫水晶礼物");
	}

	[Fact]
	public void TokenEstimatorAndPromptBudgetFitTokensWork()
	{
		Assert.Equal(0, TokenEstimator.Estimate((string?)null));
		Assert.Equal(0, TokenEstimator.Estimate("   \t\n"));
		Assert.Equal(1, TokenEstimator.Estimate("a"));

		int cjkTokens = TokenEstimator.Estimate(new string('文', 100)); // ~68
		int latinTokens = TokenEstimator.Estimate(new string('a', 100)); // ~26
		Assert.InRange(cjkTokens, 65, 72);
		Assert.InRange(latinTokens, 24, 28);
		Assert.True(TokenEstimator.Fits("hello", 10));
		Assert.False(TokenEstimator.Fits(new string('文', 100), 10));

		// DropOrder 中 EVENT_LEDGER 必须在 RUMORS_HEARD 之后、HOW_THEY_FEEL 之前
		int replyRumor = IndexOf(PromptBudget.ReplyDropOrder, "RUMORS_HEARD");
		int replyLedger = IndexOf(PromptBudget.ReplyDropOrder, "EVENT_LEDGER");
		int replyFeel = IndexOf(PromptBudget.ReplyDropOrder, "HOW_THEY_FEEL");
		Assert.True(replyRumor >= 0 && replyRumor < replyLedger && replyLedger < replyFeel);

		int openRumor = IndexOf(PromptBudget.OpeningDropOrder, "RUMORS_HEARD");
		int openLedger = IndexOf(PromptBudget.OpeningDropOrder, "EVENT_LEDGER");
		int openFeel = IndexOf(PromptBudget.OpeningDropOrder, "HOW_THEY_FEEL");
		Assert.True(openRumor >= 0 && openRumor < openLedger && openLedger < openFeel);

		Dictionary<string, string> slots = new Dictionary<string, string>
		{
			["NATURE"] = new string('人', 40),
			["RUMORS_HEARD"] = new string('八', 80),
			["EVENT_LEDGER"] = new string('账', 80),
			["HOW_THEY_FEEL"] = new string('感', 40)
		};
		string fitted = PromptBudget.FitTokens(
			d => $"{d["NATURE"]}|{d["RUMORS_HEARD"]}|{d["EVENT_LEDGER"]}|{d["HOW_THEY_FEEL"]}",
			slots,
			PromptBudget.ReplyDropOrder,
			maxTokens: 90);
		Assert.True(TokenEstimator.Estimate(fitted) <= 90);
		Assert.DoesNotContain("八", fitted);
		Assert.Contains("感", fitted);
		// FitTokens 不修改调用方原始字典
		Assert.Equal(80, slots["RUMORS_HEARD"].Length);
	}

	[Fact]
	public async Task CompressLedgerAsyncParsesValidJsonAndRejectsBadOrHallucinatedOutput()
	{
		FakeSender ai = new FakeSender();
		PromptTemplates templates = new PromptTemplates(new DirectoryBackend(DialogueEngineTests.PromptDir()), NullLog.Instance);
		SocialAi social = new SocialAi(ai, templates, () => "简体中文", n => n == "Abigail" ? "阿比盖尔" : n, NullLog.Instance);

		List<EventLedgerEntry> entries = new List<EventLedgerEntry>
		{
			new EventLedgerEntry { Id = "ev_1_01", Day = 1, Season = "spring", Year = 1, DayOfMonth = 1, Kind = "talk", Summary = "聊起黑曜石剑" },
			new EventLedgerEntry { Id = "ev_3_02", Day = 3, Season = "spring", Year = 1, DayOfMonth = 3, Kind = "gift", Summary = "送出紫水晶" }
		};

		ai.Reply("{\"summary\":\"春天和阿比盖尔聊过剑并送过紫水晶。\",\"evidence_ids\":[\"ev_1_01\",\"ev_fake_99\",\"ev_3_02\"]}");
		LedgerCompressionResult? ok = await social.CompressLedgerAsync("Abigail", "阿比盖尔", "Y1-spring", entries);
		Assert.NotNull(ok);
		Assert.Equal("ledger_compress", ai.Requests[0].Name);
		Assert.Equal(new[] { "ev_1_01", "ev_3_02" }, ok!.EvidenceIds);

		ai.Reply("not json at all");
		Assert.Null(await social.CompressLedgerAsync("Abigail", "阿比盖尔", "Y1-spring", entries));

		ai.Reply("{\"summary\":\"编造记忆\",\"evidence_ids\":[\"ev_999_01\"]}");
		Assert.Null(await social.CompressLedgerAsync("Abigail", "阿比盖尔", "Y1-spring", entries));

		ai.Fail(FailureKind.Timeout);
		Assert.Null(await social.CompressLedgerAsync("Abigail", "阿比盖尔", "Y1-spring", entries));
	}

	private static int IndexOf(IReadOnlyList<string> list, string key)
	{
		for (int i = 0; i < list.Count; i++)
		{
			if (string.Equals(list[i], key, StringComparison.Ordinal))
			{
				return i;
			}
		}
		return -1;
	}
}
