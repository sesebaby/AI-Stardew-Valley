using System.Collections.Generic;
using System.Linq;
using AISV.Core.Ai;
using AISV.Core.Dialogue;
using AISV.Core.Prompts;
using Xunit;

namespace AISV.Core.Tests;

public class TokenSavingTests
{
	[Fact]
	public void LedgerSumsByRequestAndSlot()
	{
		TokenLedger l = new TokenLedger();
		l.Add("dialogue_minimal", 3000, 100);
		l.Add("dialogue_minimal", 3200, 120);
		l.Add("gossip_analysis", 9000, 2000);
		IReadOnlyList<TokenTally> today = l.Today();
		Assert.Equal("gossip_analysis", today[0].Name);
		Assert.Equal(AiSlot.Background, today[0].Slot);
		TokenTally reply = today.Single(t => t.Name == "dialogue_minimal");
		Assert.Equal(2, reply.Calls);
		Assert.Equal(3100, reply.AveragePrompt);
		Assert.Equal(6420, reply.Total);
		Assert.Equal(6420, l.SlotTotal(AiSlot.Dialogue));
		l.Clear();
		Assert.Empty(l.Today());
	}

	[Theory]
	[InlineData("store_blindbox")]
	[InlineData("villager_growth")]
	[InlineData("life_step")]
	[InlineData("life_ending")]
	[InlineData("kid_grown")]
	[InlineData("child_runaway")]
	public void BackgroundRequestsAreClassifiedToBackgroundSlot(string name)
	{
		Assert.Equal(AiSlot.Background, SlotRouter.Classify(name));
		Assert.NotEqual(name, TokenLedger.Label(name));
	}

	[Fact]
	public void BudgetDropsOptionalSlotsInOrderOnlyWhenOver()
	{
		string Fill(IReadOnlyDictionary<string, string?> v) => string.Join("|", v.OrderBy(p => p.Key).Select(p => p.Value));
		Dictionary<string, string?> values = new Dictionary<string, string?>
		{
			["NATURE"] = new string('人', 100),
			["WORLD_BRIEF"] = new string('世', 100),
			["RUMORS_HEARD"] = new string('八', 100),
			["LOG_TEXT"] = new string('记', 100)
		};
		string all = PromptBudget.Fit(Fill, new Dictionary<string, string?>(values), PromptBudget.ReplyDropOrder, 1000, out List<string> none);
		Assert.Empty(none);
		Assert.Contains("世", all);
		string cut = PromptBudget.Fit(Fill, values, PromptBudget.ReplyDropOrder, 250, out List<string> dropped);
		Assert.Equal(new[] { "RUMORS_HEARD", "WORLD_BRIEF" }, dropped);
		Assert.Contains("人", cut);
		Assert.Contains("记", cut);
		// 必要的段丢不掉时照样发，不会死循环。
		PromptBudget.Fit(Fill, values, PromptBudget.ReplyDropOrder, 10, out List<string> rest);
		Assert.Empty(rest);
	}

	[Theory]
	[InlineData("作为一个AI，我没有真实的感受。不过今天天气真好！", "不过今天天气真好！")]
	[InlineData("今天的鱼很肥。希望这些信息对你有帮助！", "今天的鱼很肥。")]
	[InlineData("以下是阿比盖尔的回复：嘿，你来了。", "嘿，你来了。")]
	[InlineData("我去矿洞了。（注：这里体现了她的冒险精神）", "我去矿洞了。")]
	[InlineData("Sure thing. As an AI, I can't eat. I hope this helps!", "Sure thing.")]
	public void GuardDropsAssistantAndMetaSentences(string raw, string expected)
	{
		Assert.Equal(expected, DialogueGuard.Clean(raw));
	}

	[Theory]
	[InlineData("有什么需要的吗？今天种子打折。")]
	[InlineData("我只是个普通的木匠，别想太多。")]
	[InlineData("作为你的朋友，我得说你该休息了。")]
	[InlineData("如果你还有其他问题，随时来诊所。")]
	[InlineData("很高兴为你服务！今天要点什么？")]
	[InlineData("If you need seeds, feel free to ask!")]
	[InlineData("As an assistant at the clinic, I see a lot of sprained ankles.")]
	[InlineData("我们周五晚上玩角色扮演游戏，你也来吧。")]
	[InlineData("That's so in character for Pam.")]
	[InlineData("按照设定的温度烤，面包就不会糊。")]
	public void GuardLeavesNormalLinesAlone(string line)
	{
		Assert.Equal(line, DialogueGuard.Clean(line));
	}

	[Fact]
	public void GuardKeepsTextWhenEverythingWouldGo()
	{
		Assert.Equal("作为AI我不能回答。", DialogueGuard.Clean("作为AI我不能回答。"));
		Assert.Equal("嘿。", TextTools.StripStage("嘿。（注：她很开心）"));
	}
}
