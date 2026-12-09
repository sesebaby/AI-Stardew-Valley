using System.Linq;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using Xunit;

namespace AISV.Core.Tests;

public class QuickAndPresetTests
{
	[Fact]
	public void ReplyJsonCarriesThreeCleanQuickReplies()
	{
		string raw = "{\"says\":\"嗯，来啦。\",\"warmth\":20,\"feeling\":\"happy\",\"you_could_say\":[\"亲近：今天也来看看你\",\"“打趣一下”\",\"今天也来看看你\",\"这句实在是太长太长太长太长太长太长太长太长太长太长太长太长太长太长太长太长太长太长太长了吧\",\"改天再聊\"]}";
		NpcReaction? r = ReactionParser.Parse(raw, 240, false, NullLog.Instance);
		Assert.NotNull(r);
		Assert.Equal(new[] { "今天也来看看你", "打趣一下" }, r!.QuickReplies.Select(q => q.Text));
		// 第三条和第一条重复、被丢掉：后面那条超长的也不算，语气按原来的位置记，不往前挪。
		Assert.Equal(new[] { 0, 1 }, r.QuickReplies.Select(q => q.Tone));
	}

	[Fact]
	public void QuickRepliesInOtherShapesNeverBreakTheReply()
	{
		NpcReaction? asText = ReactionParser.Parse("{\"says\":\"好。\",\"warmth\":5,\"feeling\":\"neutral\",\"you_could_say\":\"走吧／等等／不了\"}", 240, false, NullLog.Instance);
		Assert.Equal(new[] { "走吧", "等等", "不了" }, asText!.QuickReplies.Select(q => q.Text));
		NpcReaction? asNumber = ReactionParser.Parse("{\"says\":\"好。\",\"warmth\":5,\"feeling\":\"neutral\",\"you_could_say\":3}", 240, false, NullLog.Instance);
		Assert.Equal("好。", asNumber!.Reaction);
		Assert.Empty(asNumber.QuickReplies);
		NpcReaction? none = ReactionParser.Parse("{\"says\":\"好。\",\"warmth\":5,\"feeling\":\"neutral\"}", 240, false, NullLog.Instance);
		Assert.Empty(none!.QuickReplies);
	}

	[Fact]
	public void OpeningSplitsJsonAndFallsBackToPlainText()
	{
		(string? line, var quick) = QuickReplies.SplitOpening("```json\n{\"says\": \"早啊！\", \"you_could_say\": [\"早\", \"你起得真早\", \"我得走了\"]}\n```");
		Assert.Equal("早啊！", line);
		Assert.Equal(3, quick.Count);
		(string? plain, var none) = QuickReplies.SplitOpening("早啊！今天天气真好。");
		Assert.Equal("早啊！今天天气真好。", plain);
		Assert.Empty(none);
		// 看着是 JSON 却拆不出来：当这次没生成，不把 JSON 念出来。
		(string? broken, var none2) = QuickReplies.SplitOpening("{\"says\": \"早啊");
		Assert.Null(broken);
		Assert.Empty(none2);
		(string? array, var q2) = QuickReplies.SplitOpening("[{\"says\": \"嗨。\", \"you_could_say\": [\"嗨\"]}]");
		Assert.Equal("嗨。", array);
		Assert.Single(q2);
		(string? alias, _) = QuickReplies.SplitOpening("{\"line\": \"又见面了。\"}");
		Assert.Equal("又见面了。", alias);
		(string? loose, var q3) = QuickReplies.SplitOpening("{\"says\": \"今天\\\"风\\\"好大。\", \"you_could_say\": [\"是啊\",}");
		Assert.Equal("今天\"风\"好大。", loose);
		Assert.Empty(q3);
	}

	[Fact]
	public void QuickCleanOnlyStripsRealLabels()
	{
		var q = QuickReplies.Clean(new[] { "3 个就够了", "好吧：我认输", "1. 亲近：今天真好" });
		Assert.Equal(new[] { "3 个就够了", "好吧：我认输", "今天真好" }, q.Select(x => x.Text));
		// 英文一条长一点也收。
		string en = "Only if you promise to bring snacks next time, deal?";
		Assert.Single(QuickReplies.Clean(new[] { en }));
	}

	[Fact]
	public void PresetsWarnBeforeStoppingSavedProgressAndKeepTheMart()
	{
		ModConfig c = new ModConfig();
		Assert.Empty(PlayPresets.WouldTurnOff(c, PlayPreset.Full));
		Assert.Contains(PlayPresets.WouldTurnOff(c, PlayPreset.Social), s => s.Length > 0);
		PlayPresets.Apply(c, PlayPreset.Social);
		// 小超市和盲盒建在农场上：预设不替你关。
		Assert.True(c.FarmerMart);
		Assert.True(c.BlindBoxes);
		Assert.True(c.MishapTeases);
		Assert.True(c.TavernTalkOn);
		Assert.Equal(PlayPreset.Social, PlayPresets.Matching(c));
		c.FarmerMart = false;
		c.BlindBoxes = false;
		Assert.Equal(PlayPreset.Social, PlayPresets.Matching(c));
		Assert.Empty(PlayPresets.WouldTurnOff(c, PlayPreset.Pure));
	}

	[Fact]
	public void PresetsReallyChangeSwitchesAndAreRecognized()
	{
		ModConfig c = new ModConfig();
		Assert.Equal(PlayPreset.Full, PlayPresets.Matching(c));
		PlayPresets.Apply(c, PlayPreset.Pure);
		Assert.False(c.RumorsOn);
		Assert.False(c.MailOn);
		Assert.False(c.MishapTeases);
		Assert.False(c.TavernTalkOn);
		Assert.False(c.LifeOn);
		Assert.True(c.BlindBoxes);
		Assert.True(c.AiOn);
		Assert.Equal("pure", c.PlayPreset);
		Assert.Equal(PlayPreset.Pure, PlayPresets.Matching(c));
		PlayPresets.Apply(c, PlayPreset.Social);
		Assert.True(c.RumorsOn);
		Assert.True(c.GazetteOn);
		Assert.True(c.MishapTeases);
		Assert.True(c.TavernTalkOn);
		Assert.False(c.LifeOn);
		Assert.False(c.MarketOn);
		Assert.Equal(PlayPreset.Social, PlayPresets.Matching(c));
		c.MarketOn = true;
		Assert.Null(PlayPresets.Matching(c));
		PlayPresets.Apply(c, PlayPreset.Full);
		Assert.True(c.LifeOn && c.MarketOn && c.RumorsOn && c.MishapTeases && c.TavernTalkOn && c.BlindBoxes);
		Assert.True(PlayPresets.Stars(PlayPreset.Pure) < PlayPresets.Stars(PlayPreset.Full));
	}
}
