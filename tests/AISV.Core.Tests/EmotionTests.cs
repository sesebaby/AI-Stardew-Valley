using AISV.Core.Dialogue;
using Xunit;

namespace AISV.Core.Tests;

public class EmotionTests
{
	[Theory]
	[InlineData("surprised", "surprised")]
	[InlineData("SURPRISED", "surprised")]
	[InlineData(" shocked ", "surprised")]
	[InlineData("startled", "surprised")]
	[InlineData("astonished", "surprised")]
	[InlineData("惊讶", "surprised")]
	[InlineData("吃惊", "surprised")]
	[InlineData("惊奇", "surprised")]
	[InlineData("shy", "shy")]
	[InlineData("SHY", "shy")]
	[InlineData("bashful", "shy")]
	[InlineData("blushing", "shy")]
	[InlineData("embarrassed", "shy")]
	[InlineData("flustered", "shy")]
	[InlineData("害羞", "shy")]
	[InlineData("脸红", "shy")]
	[InlineData("羞涩", "shy")]
	[InlineData("unknown_mood", "neutral")]
	[InlineData("", "neutral")]
	[InlineData(null, "neutral")]
	public void NormalizeRecognizesSurprisedAndShy(string? raw, string expected)
	{
		Assert.Equal(expected, Emotion.Normalize(raw));
	}

	[Theory]
	[InlineData("surprised", "$u", 3)]
	[InlineData("惊讶", "$u", 3)]
	[InlineData("shy", "$l", 4)]
	[InlineData("害羞", "$l", 4)]
	[InlineData("happy", "$h", 1)]
	[InlineData("sad", "$s", 2)]
	[InlineData("angry", "$a", 5)]
	[InlineData("love", "$l", 4)]
	[InlineData("neutral", "", 0)]
	public void PortraitCommandMapsSurprisedAndShy(string emotion, string expectedCommand, int expectedIndex)
	{
		Assert.Equal(expectedCommand, Emotion.PortraitCommand(emotion));
		Assert.Equal(expectedIndex, Emotion.PortraitIndex(expectedCommand));
	}

	[Theory]
	[InlineData("Abigail", "surprised", 6, "$u", 3)]
	[InlineData("Abigail", "shy", 6, "$l", 4)]
	[InlineData("Pierre", "surprised", 6, "$u", 3)]
	[InlineData("Pierre", "shy", 6, "$l", 4)]
	public void PortraitCommandForHandlesSurprisedAndShy(string npc, string emotion, int tiles, string command, int index)
	{
		Assert.Null(Emotion.PortraitOverride(npc, emotion));
		Assert.Equal(command, Emotion.PortraitCommandFor(npc, emotion, tiles));
		Assert.Equal(index, Emotion.PortraitIndex(command));
	}
}
