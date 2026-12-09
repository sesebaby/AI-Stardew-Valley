using System;
using AISV.Core.Ai;
using AISV.Core.Apps;
using AISV.Core.Config;
using Xunit;

namespace AISV.Core.Tests;

public class Module16SelfCheckTests
{
	[Fact]
	public void SelfCheckSnapshot_ComputesCountsOverallLightAndRedactsReportText()
	{
		SelfCheckSnapshot empty = new SelfCheckSnapshot
		{
			GeneratedUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
			Items = Array.Empty<SelfCheckItem>(),
			RedactedReportText = ""
		};
		Assert.Equal(0, empty.GreenCount);
		Assert.Equal(0, empty.YellowCount);
		Assert.Equal(0, empty.RedCount);
		Assert.Equal(TrafficLight.Green, empty.OverallLight);
		Assert.Equal(string.Empty, empty.RedactedReportText);

		SelfCheckSnapshot yellowOnly = new SelfCheckSnapshot
		{
			Items = new[]
			{
				new SelfCheckItem("net", "Gateway", TrafficLight.Green, "OK", "", 42),
				new SelfCheckItem("budget", "Token Budget", TrafficLight.Yellow, "Near cap", "Raise daily cap", null, "settings")
			},
			RedactedReportText = "Bearer sk-proj-secretvalue123"
		};
		Assert.Equal(1, yellowOnly.GreenCount);
		Assert.Equal(1, yellowOnly.YellowCount);
		Assert.Equal(0, yellowOnly.RedCount);
		Assert.Equal(TrafficLight.Yellow, yellowOnly.OverallLight);
		Assert.Equal("[REDACTED_KEY]", yellowOnly.RedactedReportText);

		SelfCheckSnapshot withRed = new SelfCheckSnapshot(
			new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc),
			new[]
			{
				new SelfCheckItem("a", "Item A", TrafficLight.Green, "ok", ""),
				new SelfCheckItem("b", "Item B", TrafficLight.Yellow, "warn", "check"),
				new SelfCheckItem("c", "Item C", TrafficLight.Red, "fail", "fix")
			},
			@"CustomLlmApiKey: ""sk-proj-1234567890abcd"" at C:\Users\Alice\AppData\StardewValley");

		Assert.Equal(1, withRed.GreenCount);
		Assert.Equal(1, withRed.YellowCount);
		Assert.Equal(1, withRed.RedCount);
		Assert.Equal(TrafficLight.Red, withRed.OverallLight);
		Assert.DoesNotContain("sk-proj-1234567890abcd", withRed.RedactedReportText);
		Assert.DoesNotContain("Alice", withRed.RedactedReportText);
		Assert.Contains(@"C:\Users\<user>\AppData\StardewValley", withRed.RedactedReportText);
	}

	[Fact]
	public void SelfCheckSanitizer_Redact_ScrubsSecretsPathsEmailsAndHandlesEmptyOrLargeInputs()
	{
		Assert.Equal(string.Empty, SelfCheckSanitizer.Redact(null));
		Assert.Equal(string.Empty, SelfCheckSanitizer.Redact(string.Empty));

		const string raw =
			"key1=sk-proj-abcDEF1234567890\n" +
			"header=Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig\n" +
			"CustomLlmApiKey: \"my-secret-gateway-key\"\n" +
			"{\"token\": \"tok_secret_value\", \"password\": \"hunter2\"}\n" +
			"win=C:\\Users\\Alice\\Mods\\AISV\n" +
			"winLower=d:\\Users\\Bob\\Saves\n" +
			"linux=/home/bob/.config/StardewValley\n" +
			"mac=/Users/carol/Library/Logs\n" +
			"mail=alice.smith+test@example.com\n";

		string scrubbed = SelfCheckSanitizer.Redact(raw);

		Assert.DoesNotContain("sk-proj-abcDEF1234567890", scrubbed);
		Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", scrubbed);
		Assert.DoesNotContain("my-secret-gateway-key", scrubbed);
		Assert.DoesNotContain("tok_secret_value", scrubbed);
		Assert.DoesNotContain("hunter2", scrubbed);
		Assert.DoesNotContain("Alice", scrubbed);
		Assert.DoesNotContain("Bob", scrubbed);
		Assert.DoesNotContain("bob", scrubbed);
		Assert.DoesNotContain("carol", scrubbed);
		Assert.DoesNotContain("alice.smith+test@example.com", scrubbed);

		Assert.Contains("key1=[REDACTED_KEY]", scrubbed);
		Assert.Contains("header=[REDACTED_KEY]", scrubbed);
		Assert.Contains("CustomLlmApiKey: \"[REDACTED_KEY]\"", scrubbed);
		Assert.Contains("\"token\": \"[REDACTED_KEY]\"", scrubbed);
		Assert.Contains("\"password\": \"[REDACTED_KEY]\"", scrubbed);
		Assert.Contains(@"C:\Users\<user>\Mods\AISV", scrubbed);
		Assert.Contains(@"d:\Users\<user>\Saves", scrubbed);
		Assert.Contains("/home/<user>/.config/StardewValley", scrubbed);
		Assert.Contains("/Users/<user>/Library/Logs", scrubbed);
		Assert.Contains("[REDACTED_EMAIL]", scrubbed);

		string large = new string('x', 80_000) + " sk-proj-largeinput9999 " + "user@domain.org";
		string largeScrubbed = SelfCheckSanitizer.Redact(large);
		Assert.DoesNotContain("sk-proj-largeinput9999", largeScrubbed);
		Assert.DoesNotContain("user@domain.org", largeScrubbed);
		Assert.Contains("[REDACTED_KEY]", largeScrubbed);
		Assert.Contains("[REDACTED_EMAIL]", largeScrubbed);
	}

	[Fact]
	public void SelfCheckSanitizer_Redact_MasksQueryParamsSpacesInPathsAndMultilineBoundaries()
	{
		const string raw =
			"url1=https://generativelanguage.googleapis.com/v1beta/models?key=AIzaSySecretValue123&alt=json\n" +
			"url2=https://example.com/oauth?foo=1&api_key=my_api_key&token=tok123&access_token=acc_999#section\n" +
			"unquoted=token=rawtok99&keep=yes#frag\n" +
			"winSpace=C:\\Users\\John Doe\\AppData\\StardewValley\n" +
			"winQuoted=\"D:\\Users\\Mary Jane\"\n" +
			"macSpace=/Users/John Doe/Library/Logs\n" +
			"linuxSpace=/home/john doe/.config/StardewValley\n" +
			"Authorization: Bearer\n" +
			"SafeNextLineBearer\n" +
			"password:\n" +
			"SafeNextLinePassword\n";

		string scrubbed = SelfCheckSanitizer.Redact(raw);

		Assert.DoesNotContain("AIzaSySecretValue123", scrubbed);
		Assert.DoesNotContain("my_api_key", scrubbed);
		Assert.DoesNotContain("tok123", scrubbed);
		Assert.DoesNotContain("acc_999", scrubbed);
		Assert.DoesNotContain("rawtok99", scrubbed);
		Assert.DoesNotContain("John Doe", scrubbed);
		Assert.DoesNotContain("Mary Jane", scrubbed);
		Assert.DoesNotContain("john doe", scrubbed);

		Assert.Contains("?key=[REDACTED_KEY]&alt=json", scrubbed);
		Assert.Contains("?foo=1&api_key=[REDACTED_KEY]&token=[REDACTED_KEY]&access_token=[REDACTED_KEY]#section", scrubbed);
		Assert.Contains("unquoted=token=[REDACTED_KEY]&keep=yes#frag", scrubbed);
		Assert.Contains(@"C:\Users\<user>\AppData\StardewValley", scrubbed);
		Assert.Contains(@"""D:\Users\<user>""", scrubbed);
		Assert.Contains("/Users/<user>/Library/Logs", scrubbed);
		Assert.Contains("/home/<user>/.config/StardewValley", scrubbed);
		Assert.Contains("SafeNextLineBearer", scrubbed);
		Assert.Contains("SafeNextLinePassword", scrubbed);
	}

	[Fact]
	public void ModConfig_Module16DefaultsAndNormalizeRoundtrip()
	{
		ModConfig cfg = new ModConfig();
		Assert.True(cfg.CustomNpcStudioOn);
		Assert.True(cfg.OpenApiExtensionsOn);

		cfg.CustomNpcStudioOn = false;
		cfg.OpenApiExtensionsOn = false;
		cfg.Normalize();

		Assert.False(cfg.CustomNpcStudioOn);
		Assert.False(cfg.OpenApiExtensionsOn);
	}

	[Fact]
	public void ShellLayout_PrimaryContainsStudioEntry()
	{
		ShellEntrySpec? studio = ShellLayout.EntryOf("studio");
		Assert.NotNull(studio);
		Assert.Equal(ShellFolder.Primary, studio!.Folder);
		Assert.Equal(ShellEntryKind.App, studio.Kind);
		Assert.Equal("studio", studio.RouteArg);
		Assert.Equal(ShellFolder.Primary, ShellLayout.FolderOf("studio"));
		Assert.Contains(ShellLayout.PrimaryEntries, e => string.Equals(e.Id, "studio", StringComparison.OrdinalIgnoreCase));
	}
}
