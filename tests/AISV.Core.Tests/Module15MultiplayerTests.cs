using System;
using System.Collections.Generic;
using System.Text.Json;
using AISV.Core.Group;
using AISV.Core.Net;
using AISV.Core.Social.Diary;
using Xunit;

namespace AISV.Core.Tests;

public class Module15MultiplayerTests
{
	[Fact]
	public void ArbitrateClampsMoodAndPersonalityDeltas()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		DialogueStateProposal high = new DialogueStateProposal
		{
			ProposalId = "p-high",
			FarmerId = 101,
			FarmerName = "Alice",
			NpcName = "Abigail",
			Kind = "talk",
			Day = 5,
			MoodDelta = 40,
			PersonalityDelta = 0.85f
		};
		StateProposalAck ackHigh = StateProposalRules.Arbitrate(high, seen, counts);
		Assert.True(ackHigh.Accepted);
		Assert.Equal(StateProposalRules.MaxMoodDelta, ackHigh.AppliedMoodDelta);
		Assert.Equal(StateProposalRules.MaxPersonalityDelta, ackHigh.AppliedPersonalityDelta, 4);

		DialogueStateProposal low = new DialogueStateProposal
		{
			ProposalId = "p-low",
			FarmerId = 101,
			FarmerName = "Alice",
			NpcName = "Abigail",
			Kind = "talk",
			Day = 5,
			MoodDelta = -99,
			PersonalityDelta = -0.9f
		};
		StateProposalAck ackLow = StateProposalRules.Arbitrate(low, seen, counts);
		Assert.True(ackLow.Accepted);
		Assert.Equal(-StateProposalRules.MaxMoodDelta, ackLow.AppliedMoodDelta);
		Assert.Equal(-StateProposalRules.MaxPersonalityDelta, ackLow.AppliedPersonalityDelta, 4);
	}

	[Theory]
	[InlineData(float.NaN)]
	[InlineData(float.PositiveInfinity)]
	[InlineData(float.NegativeInfinity)]
	public void ArbitrateGuardsNonFinitePersonalityDelta(float badDelta)
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		DialogueStateProposal p = new DialogueStateProposal
		{
			ProposalId = "p-nan",
			FarmerId = 202,
			NpcName = "Penny",
			Day = 10,
			MoodDelta = 3,
			PersonalityDelta = badDelta
		};
		StateProposalAck ack = StateProposalRules.Arbitrate(p, seen, counts);
		Assert.True(ack.Accepted);
		Assert.Equal(0f, ack.AppliedPersonalityDelta);
		Assert.Equal(3, ack.AppliedMoodDelta);
	}

	[Fact]
	public void ArbitrateRejectsDuplicateProposalIdWithoutConsumingDailyCap()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		DialogueStateProposal p = new DialogueStateProposal
		{
			ProposalId = "dup-1",
			FarmerId = 303,
			NpcName = "Leah",
			Day = 12,
			MoodDelta = 4
		};

		Assert.True(StateProposalRules.Arbitrate(p, seen, counts).Accepted);
		StateProposalAck dupAck = StateProposalRules.Arbitrate(p, seen, counts);
		Assert.False(dupAck.Accepted);
		Assert.Equal("duplicate", dupAck.Reason);
		Assert.Equal(0, dupAck.AppliedMoodDelta);
		Assert.Equal(0f, dupAck.AppliedPersonalityDelta);

		// 重复提案不消耗每日上限，仍应还能接受 5 条。
		for (int i = 2; i <= StateProposalRules.MaxDailyProposalsPerPair; i++)
		{
			DialogueStateProposal next = new DialogueStateProposal
			{
				ProposalId = $"unique-{i}",
				FarmerId = 303,
				NpcName = "Leah",
				Day = 12,
				MoodDelta = 1
			};
			Assert.True(StateProposalRules.Arbitrate(next, seen, counts).Accepted);
		}
	}

	[Fact]
	public void ArbitrateEnforcesDailyPairCapOfSix()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		for (int i = 1; i <= StateProposalRules.MaxDailyProposalsPerPair; i++)
		{
			DialogueStateProposal ok = new DialogueStateProposal
			{
				ProposalId = $"day7-{i}",
				FarmerId = 404,
				NpcName = "Sebastian",
				Day = 7,
				MoodDelta = 2
			};
			Assert.True(StateProposalRules.Arbitrate(ok, seen, counts).Accepted);
		}

		DialogueStateProposal seventh = new DialogueStateProposal
		{
			ProposalId = "day7-7",
			FarmerId = 404,
			NpcName = "sebastian",
			Day = 7,
			MoodDelta = 2
		};
		StateProposalAck capAck = StateProposalRules.Arbitrate(seventh, seen, counts);
		Assert.False(capAck.Accepted);
		Assert.Equal("daily_cap", capAck.Reason);

		// 不同天、不同农夫或不同村民仍可接受。
		Assert.True(StateProposalRules.Arbitrate(new DialogueStateProposal { ProposalId = "day8-1", FarmerId = 404, NpcName = "Sebastian", Day = 8 }, seen, counts).Accepted);
		Assert.True(StateProposalRules.Arbitrate(new DialogueStateProposal { ProposalId = "other-farmer", FarmerId = 405, NpcName = "Sebastian", Day = 7 }, seen, counts).Accepted);
		Assert.True(StateProposalRules.Arbitrate(new DialogueStateProposal { ProposalId = "other-npc", FarmerId = 404, NpcName = "Sam", Day = 7 }, seen, counts).Accepted);
	}

	[Fact]
	public void ArbitrateRejectsNullOrMissingProposalFields()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		Assert.False(StateProposalRules.Arbitrate(null, seen, counts).Accepted);
		Assert.False(StateProposalRules.Arbitrate(new DialogueStateProposal { ProposalId = "  ", NpcName = "Penny" }, seen, counts).Accepted);
		Assert.False(StateProposalRules.Arbitrate(new DialogueStateProposal { ProposalId = "id-1", NpcName = "   " }, seen, counts).Accepted);
	}

	[Fact]
	public void ArbitrateBoundsHistorySize()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

		for (int i = 0; i < StateProposalRules.MaxHistoryEntries + 50; i++)
		{
			StateProposalRules.Arbitrate(new DialogueStateProposal
			{
				ProposalId = $"hist-{i}",
				FarmerId = 1000 + i,
				NpcName = "Haley",
				Day = i / 10
			}, seen, counts);
		}

		Assert.True(seen.Count <= StateProposalRules.MaxHistoryEntries);
		Assert.True(counts.Count <= StateProposalRules.MaxHistoryEntries);
	}

	[Fact]
	public void DialogueStateProposalSettersAreNullSafe()
	{
		DialogueStateProposal p = new DialogueStateProposal
		{
			ProposalId = null!,
			FarmerName = null!,
			NpcName = null!,
			Kind = null!,
			Emotion = null!,
			Summary = null!,
			PersonalityTrait = null!,
			KeyMemory = null!
		};

		Assert.Equal("", p.ProposalId);
		Assert.Equal("", p.FarmerName);
		Assert.Equal("", p.NpcName);
		Assert.Equal("", p.Kind);
		Assert.Equal("", p.Emotion);
		Assert.Equal("", p.Summary);
		Assert.Equal("", p.PersonalityTrait);
		Assert.Equal("", p.KeyMemory);
	}

	[Fact]
	public void BusyTalkTagEncodesAndDecodesCleanly()
	{
		string encoded = BusyTalkTag.Encode(1234567890123L, "阿哲|A\nB");
		Assert.True(BusyTalkTag.TryDecode(encoded, out long id, out string name));
		Assert.Equal(1234567890123L, id);
		Assert.Equal("阿哲 A B", name);

		string emptyName = BusyTalkTag.Encode(77L, null);
		Assert.True(BusyTalkTag.TryDecode(emptyName, out long emptyId, out string decodedEmpty));
		Assert.Equal(77L, emptyId);
		Assert.Equal("", decodedEmpty);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("12345")]
	[InlineData("|Alice")]
	[InlineData("not-a-number|Alice")]
	public void BusyTalkTagRejectsCorruptInputs(string? raw)
	{
		Assert.False(BusyTalkTag.TryDecode(raw, out long farmerId, out string farmerName));
		Assert.Equal(0L, farmerId);
		Assert.Equal("", farmerName);
	}

	[Fact]
	public void FarmerColorSlotIsDeterministicAndInRange()
	{
		int slotA1 = FarmerColorRules.ColorSlot(9001L, "Alice");
		int slotA2 = FarmerColorRules.ColorSlot(9001L, "AliceRenamed");
		Assert.Equal(slotA1, slotA2);
		Assert.InRange(slotA1, 0, FarmerColorRules.SlotCount - 1);

		long[] ids = { 0L, -1L, 1L, 2L, 42L, long.MinValue, long.MaxValue };
		foreach (long id in ids)
		{
			int s = FarmerColorRules.ColorSlot(id, "Test");
			Assert.InRange(s, 0, FarmerColorRules.SlotCount - 1);
		}

		Assert.Equal(0, FarmerColorRules.ColorSlot(0L, null));
		int byName1 = FarmerColorRules.ColorSlot(0L, "Bob");
		int byName2 = FarmerColorRules.ColorSlot(0L, "Bob");
		Assert.Equal(byName1, byName2);
		Assert.InRange(byName1, 0, FarmerColorRules.SlotCount - 1);
	}

	[Fact]
	public void SyncHealthSnapshotPreservesFieldsAndLevels()
	{
		Assert.Equal(0, (int)SyncHealthLevel.Gray);
		Assert.Equal(1, (int)SyncHealthLevel.Amber);
		Assert.Equal(2, (int)SyncHealthLevel.Green);

		SyncHealthSnapshot snap = new SyncHealthSnapshot(SyncHealthLevel.Green, "联机同步正常", "已连接 2 位农场帮手", 2, 0, 1);
		Assert.Equal(SyncHealthLevel.Green, snap.Level);
		Assert.Equal("联机同步正常", snap.Label);
		Assert.Equal("已连接 2 位农场帮手", snap.Detail);
		Assert.Equal(2, snap.PeerCount);
		Assert.Equal(0, snap.PendingRpcs);
		Assert.Equal(1, snap.LastSyncAgeSec);
	}

	[Fact]
	public void ArbitrateThrowsOnNullStateCollections()
	{
		DialogueStateProposal p = new DialogueStateProposal { ProposalId = "p-1", NpcName = "Penny", Day = 1 };
		Assert.Throws<ArgumentNullException>(() => StateProposalRules.Arbitrate(p, null!, new Dictionary<string, int>()));
		Assert.Throws<ArgumentNullException>(() => StateProposalRules.Arbitrate(p, new HashSet<string>(), null!));
	}

	[Fact]
	public void ArbitrateTrimsHistoryInDeterministicFifoOrder()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		Queue<string> seenOrder = new Queue<string>();
		Queue<string> pairOrder = new Queue<string>();

		int triggerTotal = StateProposalRules.MaxHistoryEntries + 1;
		for (int i = 0; i < triggerTotal; i++)
		{
			StateProposalAck ack = StateProposalRules.Arbitrate(new DialogueStateProposal
			{
				ProposalId = $"fifo-{i}",
				FarmerId = 2000 + i,
				NpcName = "Haley",
				Day = 15
			}, seen, counts, authoritativeToday: 15, seenOrder, pairOrder);
			Assert.True(ack.Accepted);
		}

		int expectedEvicted = triggerTotal - StateProposalRules.MaxHistoryEntries / 2;
		Assert.Equal(StateProposalRules.MaxHistoryEntries / 2, seen.Count);
		Assert.Equal(StateProposalRules.MaxHistoryEntries / 2, counts.Count);

		for (int i = 0; i < expectedEvicted; i++)
		{
			Assert.DoesNotContain($"fifo-{i}", seen);
		}
		for (int i = expectedEvicted; i < triggerTotal; i++)
		{
			Assert.Contains($"fifo-{i}", seen);
		}

		// 继续写入后续提案时，所有新提案均保留且总容量仍受限。
		int extra = 9;
		for (int i = triggerTotal; i < triggerTotal + extra; i++)
		{
			Assert.True(StateProposalRules.Arbitrate(new DialogueStateProposal
			{
				ProposalId = $"fifo-{i}",
				FarmerId = 2000 + i,
				NpcName = "Haley",
				Day = 15
			}, seen, counts, authoritativeToday: 15, seenOrder, pairOrder).Accepted);
		}
		Assert.Equal(StateProposalRules.MaxHistoryEntries / 2 + extra, seen.Count);
		for (int i = expectedEvicted; i < triggerTotal + extra; i++)
		{
			Assert.Contains($"fifo-{i}", seen);
		}
	}

	[Fact]
	public void ArbitrateRejectsStalePastDaysWithoutWipingCaches()
	{
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		Queue<string> seenOrder = new Queue<string>();
		Queue<string> pairOrder = new Queue<string>();

		StateProposalAck todayAck = StateProposalRules.Arbitrate(new DialogueStateProposal
		{
			ProposalId = "today-1",
			FarmerId = 500,
			NpcName = "Abigail",
			Day = 10,
			MoodDelta = 2
		}, seen, counts, authoritativeToday: 10, seenOrder, pairOrder);
		Assert.True(todayAck.Accepted);

		StateProposalAck staleAck = StateProposalRules.Arbitrate(new DialogueStateProposal
		{
			ProposalId = "stale-day8",
			FarmerId = 500,
			NpcName = "Abigail",
			Day = 8,
			MoodDelta = 5
		}, seen, counts, authoritativeToday: 10, seenOrder, pairOrder);
		Assert.False(staleAck.Accepted);
		Assert.Equal("stale_day", staleAck.Reason);
		Assert.Contains("today-1", seen);
		Assert.DoesNotContain("stale-day8", seen);
		Assert.True(counts.ContainsKey("10|500|abigail"));

		// 昨天刚跨日未落地前的在途提案仍可接受。
		StateProposalAck yesterdayAck = StateProposalRules.Arbitrate(new DialogueStateProposal
		{
			ProposalId = "yesterday-9",
			FarmerId = 500,
			NpcName = "Abigail",
			Day = 9,
			MoodDelta = 1
		}, seen, counts, authoritativeToday: 10, seenOrder, pairOrder);
		Assert.True(yesterdayAck.Accepted);
	}

	[Fact]
	public void ResidentsMessageDeserializesV1JsonMissingFarmerId()
	{
		const string v1Json = """
		{
			"Messages": [
				{
					"Speaker": "Abigail",
					"IsPlayer": false,
					"Text": "今晚去矿洞吗？",
					"Emotion": "happy",
					"Day": 5,
					"Season": "spring",
					"Year": 1,
					"Time": 1830
				},
				{}
			]
		}
		""";

		ResidentsState? state = JsonSerializer.Deserialize<ResidentsState>(v1Json);
		Assert.NotNull(state);
		Assert.Equal(2, state!.Messages.Count);

		ResidentsMessage first = state.Messages[0];
		Assert.Equal(0L, first.FarmerId);
		Assert.Equal("Abigail", first.Speaker);
		Assert.False(first.IsPlayer);
		Assert.Equal("今晚去矿洞吗？", first.Text);
		Assert.Equal("happy", first.Emotion);

		ResidentsMessage empty = state.Messages[1];
		Assert.Equal(0L, empty.FarmerId);
		Assert.Equal("", empty.Speaker);
		Assert.Equal("", empty.Text);
		Assert.Equal("neutral", empty.Emotion);
		Assert.Equal("", empty.Season);
	}

	[Fact]
	public void DiaryEntryGuardsMissingNullAndNullElementCoSigners()
	{
		DiaryEntry? missing = JsonSerializer.Deserialize<DiaryEntry>("""{"day":4,"season":"summer","text":"钓到一条大鱼","year":1}""");
		Assert.NotNull(missing);
		Assert.NotNull(missing!.CoSigners);
		Assert.Empty(missing.CoSigners);

		DiaryEntry? explicitNull = JsonSerializer.Deserialize<DiaryEntry>("""{"day":4,"season":"summer","text":"下雨了","year":1,"co_signers":null}""");
		Assert.NotNull(explicitNull);
		Assert.NotNull(explicitNull!.CoSigners);
		Assert.Empty(explicitNull.CoSigners);

		DiaryEntry? withNullItems = JsonSerializer.Deserialize<DiaryEntry>("""{"day":4,"season":"summer","text":"一起下矿","year":1,"co_signers":[null,{"FarmerId":42,"Name":"Sam","ColorSlot":2},null]}""");
		Assert.NotNull(withNullItems);
		Assert.Single(withNullItems!.CoSigners);
		Assert.Equal(42L, withNullItems.CoSigners[0].FarmerId);
		Assert.Equal("Sam", withNullItems.CoSigners[0].Name);

		withNullItems.CoSigners = new List<DiaryCoSigner> { null!, new DiaryCoSigner(7L, "Alex", 1), null! };
		Assert.Single(withNullItems.CoSigners);

		withNullItems.CoSigners.Add(null!);
		string serialized = JsonSerializer.Serialize(withNullItems);
		using (JsonDocument doc = JsonDocument.Parse(serialized))
		{
			JsonElement arr = doc.RootElement.GetProperty("co_signers");
			Assert.Equal(1, arr.GetArrayLength());
			Assert.NotEqual(JsonValueKind.Null, arr[0].ValueKind);
		}
		DiaryEntry? roundTrip = JsonSerializer.Deserialize<DiaryEntry>(serialized);
		Assert.NotNull(roundTrip);
		Assert.Single(roundTrip!.CoSigners);

		withNullItems.CoSigners = null!;
		Assert.NotNull(withNullItems.CoSigners);
		Assert.Empty(withNullItems.CoSigners);
	}
}
