using System.Text.Json;
using AISV.Core.Config;
using Xunit;

namespace AISV.Core.Tests;

public class NoticeTierTests
{
	[Fact]
	public void DefaultsMatchExpectedValues()
	{
		ModConfig cfg = new ModConfig();
		Assert.Equal("F8", cfg.KeyImmersion);
		Assert.False(cfg.ImmersionMode);
		Assert.Equal("all", cfg.NoticeMode);
		Assert.True(cfg.CompactShell);
		Assert.Equal("cottage", cfg.ShellSkin);
		Assert.Equal("meadow", cfg.DeskWallpaper);
	}

	[Theory]
	[InlineData("all", "all")]
	[InlineData("  ALL  ", "all")]
	[InlineData("strong_only", "strong_only")]
	[InlineData(" STRONG_ONLY ", "strong_only")]
	[InlineData("off", "off")]
	[InlineData("  Off ", "off")]
	[InlineData("", "all")]
	[InlineData("   ", "all")]
	[InlineData("invalid", "all")]
	[InlineData(null, "all")]
	public void NoticeModeNormalizesAndFallsBackToAll(string? raw, string expected)
	{
		ModConfig cfg = new ModConfig { NoticeMode = raw! }.Normalize();
		Assert.Equal(expected, cfg.NoticeMode);
	}

	[Theory]
	[InlineData(null, "F8")]
	[InlineData("", "")]
	[InlineData("   ", "")]
	[InlineData("  F8  ", "F8")]
	[InlineData("T", "")]
	[InlineData("t", "")]
	[InlineData("OemQuestion", "")]
	[InlineData("oemquestion", "")]
	[InlineData("None", "")]
	[InlineData("///!!!", "")]
	[InlineData("T, F8, OemQuestion", "F8")]
	[InlineData("F8, LeftShoulder", "F8, LeftShoulder")]
	public void KeyImmersionCleansInvalidAndDefaultsOnNull(string? raw, string expected)
	{
		ModConfig cfg = new ModConfig { KeyImmersion = raw! }.Normalize();
		Assert.Equal(expected, cfg.KeyImmersion);
	}

	[Theory]
	[InlineData("cottage", "cottage")]
	[InlineData(" FOREST ", "forest")]
	[InlineData("Starry", "starry")]
	[InlineData("", "cottage")]
	[InlineData("unknown", "cottage")]
	[InlineData(null, "cottage")]
	public void ShellSkinNormalizesAndFallsBackToCottage(string? raw, string expected)
	{
		ModConfig cfg = new ModConfig { ShellSkin = raw! }.Normalize();
		Assert.Equal(expected, cfg.ShellSkin);
	}

	[Theory]
	[InlineData("meadow", "meadow")]
	[InlineData(" FOREST ", "forest")]
	[InlineData("Night", "night")]
	[InlineData("", "meadow")]
	[InlineData("unknown", "meadow")]
	[InlineData(null, "meadow")]
	public void DeskWallpaperNormalizesAndFallsBackToMeadow(string? raw, string expected)
	{
		ModConfig cfg = new ModConfig { DeskWallpaper = raw! }.Normalize();
		Assert.Equal(expected, cfg.DeskWallpaper);
	}

	[Fact]
	public void CompactShellAndImmersionModePersistThroughJsonAndNormalize()
	{
		ModConfig original = new ModConfig
		{
			CompactShell = false,
			ImmersionMode = true,
			NoticeMode = "STRONG_ONLY",
			KeyImmersion = "  F10  ",
			ShellSkin = "STARRY",
			DeskWallpaper = "NIGHT"
		};

		string json = JsonSerializer.Serialize(original);
		ModConfig? loaded = JsonSerializer.Deserialize<ModConfig>(json);
		Assert.NotNull(loaded);

		ModConfig normalized = loaded!.Normalize();
		Assert.False(normalized.CompactShell);
		Assert.True(normalized.ImmersionMode);
		Assert.Equal("strong_only", normalized.NoticeMode);
		Assert.Equal("F10", normalized.KeyImmersion);
		Assert.Equal("starry", normalized.ShellSkin);
		Assert.Equal("night", normalized.DeskWallpaper);
	}
}
