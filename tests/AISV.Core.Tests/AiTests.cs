using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using Xunit;

namespace AISV.Core.Tests;

public class AiTests
{
	private static ChatRequest Req(string name = "npc_dialogue", int max = 1000) => new ChatRequest(name, "SYS", "USER", max, 0.8);

	private static (AiService Service, FakeHttp Http) Own(ModConfig? config = null)
	{
		config ??= new ModConfig
		{
			AiConnectionMode = "own",
			CustomLlmBaseUrl = "http://gw.test/v1",
			CustomLlmApiKey = "k",
			CustomLlmModel = "model-a",
			ChatBackupModels = "model-b"
		};
		FakeHttp fake = new FakeHttp();
		HttpClient http = new HttpClient(fake);
		ChatClient client = new ChatClient(http, () => config, NullLog.Instance);
		return (new AiService(() => config, client, NullLog.Instance), fake);
	}

	[Theory]
	[InlineData(400, "{\"error\":{\"message\":\"maximum context length is 8k\"}}", FailureKind.ContextTooLong)]
	[InlineData(400, "invalid api key", FailureKind.InvalidApiKey)]
	[InlineData(400, "model foo does not exist", FailureKind.ModelNotFound)]
	[InlineData(400, "bad", FailureKind.BadRequest)]
	[InlineData(403, "nope", FailureKind.PermissionDenied)]
	[InlineData(404, "", FailureKind.ModelNotFound)]
	[InlineData(410, "", FailureKind.ModelRetired)]
	[InlineData(429, "", FailureKind.RateLimit)]
	[InlineData(503, "model loading", FailureKind.HighDemand)]
	[InlineData(502, "", FailureKind.ServiceUnavailable)]
	[InlineData(501, "", FailureKind.ServerError)]
	[InlineData(418, "", FailureKind.Other)]
	public void ClassifiesErrors(int status, string body, FailureKind expected)
	{
		Assert.Equal(expected, ProviderErrors.Classify((HttpStatusCode)status, body));
	}

	[Fact]
	public void ReadsUnsupportedParameterFromJsonAndText()
	{
		Assert.Equal("temperature", ProviderErrors.UnsupportedParameter("{\"error\":{\"param\":\"temperature\",\"code\":\"unsupported_value\"}}"));
		Assert.Equal("max_tokens", ProviderErrors.UnsupportedParameter("Unsupported parameter: 'max_tokens' is not supported, use 'max_completion_tokens'"));
		Assert.Null(ProviderErrors.UnsupportedParameter("{\"error\":{\"message\":\"other\"}}"));
	}

	[Fact]
	public void GuessesQuirksByModelName()
	{
		Assert.Equal(new RequestQuirks(true, false, "none"), RequestQuirks.Guess("gpt-5.1-mini"));
		Assert.Equal(new RequestQuirks(true, false, "minimal"), RequestQuirks.Guess("GPT-5"));
		Assert.Equal(new RequestQuirks(true, false, null), RequestQuirks.Guess("o3-mini"));
		Assert.Equal(new RequestQuirks(false, false, null), RequestQuirks.Guess("o30"));
		Assert.Equal(new RequestQuirks(false, false, null), RequestQuirks.Guess("deepseek-chat"));
	}

	[Fact]
	public void BuildsRequestBodyLikeOriginal()
	{
		string body = ChatClient.BuildBody("m", true, Req(max: 300), new RequestQuirks(false, false, "low"));
		JsonObject o = JsonNode.Parse(body)!.AsObject();
		Assert.Equal("system", o["messages"]![0]!["role"]!.GetValue<string>());
		Assert.Equal(300, o["max_tokens"]!.GetValue<int>());
		Assert.Equal("low", o["reasoning_effort"]!.GetValue<string>());
		Assert.False(o["stream"]!.GetValue<bool>());
		string merged = ChatClient.BuildBody("m", false, Req(), new RequestQuirks(true, true, null));
		JsonObject p = JsonNode.Parse(merged)!.AsObject();
		Assert.Equal("SYS\n\nUSER REQUEST:\nUSER", p["messages"]![0]!["content"]!.GetValue<string>());
		Assert.Null(p["temperature"]);
		Assert.NotNull(p["max_completion_tokens"]);
		Assert.Null(p["reasoning_effort"]);
	}

	[Theory]
	[InlineData("http://h/v1", "http://h/v1/chat/completions")]
	[InlineData("http://h/v1/chat/completions/", "http://h/v1/chat/completions")]
	[InlineData("http://h", "http://h/v1/chat/completions")]
	public void BuildsChatUrl(string baseUrl, string expected) => Assert.Equal(expected, ChatClient.ChatUrl(baseUrl).ToString());

	[Fact]
	public void StripsThinkBlocks()
	{
		Assert.Equal("你好", ChatClient.StripThinking("<think>嗯……</think>你好"));
		Assert.Equal("", ChatClient.StripThinking("<THINK>没写完"));
	}

	[Fact]
	public void RoutesSlotsAndTimeouts()
	{
		ModConfig c = new ModConfig { CustomLlmModel = "a", ChatBackupModels = "b，a; c\nd", NightlyWaitSeconds = 0, ChatWaitSeconds = 999 };
		Assert.Equal(AiSlot.Background, SlotRouter.Classify("Gossip_Analysis"));
		Assert.Equal(AiSlot.Dialogue, SlotRouter.Classify("something_new"));
		Assert.Equal(new[] { "a", "b", "c" }, SlotRouter.Models(c, AiSlot.Dialogue, useServer: false));
		Assert.Equal(new[] { "aisv-background" }, SlotRouter.Models(c, AiSlot.Background, useServer: true));
		Assert.Equal(90, SlotRouter.TimeoutSeconds(c, AiSlot.Background));
		Assert.Equal(300, SlotRouter.TimeoutSeconds(c, AiSlot.Dialogue));
		Assert.Equal(180, SlotRouter.TotalBudgetSeconds(c, AiSlot.Background));
		Assert.Equal(315, SlotRouter.DialogueWatchdogSeconds(c));
		Assert.Null(SlotRouter.ReasoningEffort(new ModConfig { ChatThinking = "auto" }, AiSlot.Dialogue));
		Assert.Equal("", SlotRouter.ReasoningEffort(new ModConfig { ChatThinking = "none" }, AiSlot.Dialogue));
		Assert.Equal("low", SlotRouter.ReasoningEffort(new ModConfig { ChatThinking = "weird" }, AiSlot.Dialogue));
	}

	[Fact]
	public void TokenBudgetMatchesOriginalRules()
	{
		int roomy = TokenBudget.MaxCeiling;
		Assert.InRange(TokenBudget.ForRequest(0, roomy, false, "x"), 129, TokenBudget.DefaultCeiling);
		Assert.Equal(TokenBudget.DefaultCeiling, TokenBudget.ForRequest(TokenBudget.DefaultCeiling + 800, 0, false, "x"));
		Assert.Equal(1000, TokenBudget.ForRequest(1000, roomy, false, "x"));
		Assert.True(TokenBudget.ForRequest(1000, roomy, true, "x") > 1000);
		Assert.True(TokenBudget.ForRequest(9000, roomy, true, "x") - 9000 > TokenBudget.ForRequest(1000, roomy, true, "x") - 1000);
		Assert.Equal(TokenBudget.DefaultCeiling, TokenBudget.ForRequest(TokenBudget.DefaultCeiling - 1, TokenBudget.DefaultCeiling, true, "x"));
		Assert.Equal(100, TokenBudget.ForRequest(100, roomy, true, "x"));
		Assert.Equal(5000, TokenBudget.ForRequest(5000, roomy, true, TokenBudget.ConnectionTestRequest));
		Assert.True(TokenBudget.ForRetry(1000, roomy, "x") >= 1500);
		Assert.Equal(TokenBudget.DefaultCeiling, TokenBudget.ForRetry(TokenBudget.DefaultCeiling - 1, TokenBudget.DefaultCeiling, "x"));
		Assert.Equal(TokenBudget.DefaultCeiling, TokenBudget.ForRetry(TokenBudget.DefaultCeiling, TokenBudget.DefaultCeiling, "x"));
		Assert.Equal(0, TokenBudget.ForRetry(0, roomy, "x"));
		Assert.Equal(100, TokenBudget.ForRetry(100, roomy, "x"));
		Assert.Equal(TokenBudget.MaxCeiling, TokenBudget.Ceiling(TokenBudget.MaxCeiling + 1));
	}

	[Fact]
	public async Task FallsBackToNextModelOnServerError()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.InternalServerError, "{\"error\":\"boom\"}").Reply(HttpStatusCode.OK, FakeHttp.Chat("嗨"));
		AiResult r = await ai.SendAsync(Req());
		Assert.True(r.Ok);
		Assert.Equal("嗨", r.Text);
		Assert.Contains("\"model-a\"", http.Requests[0].Body);
		Assert.Contains("\"model-b\"", http.Requests[1].Body);
		Assert.Equal("Bearer k", http.Requests[0].Headers["Authorization"]);
	}

	[Fact]
	public async Task AsksAgainOnceWhenContentIsEmpty()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("")).Reply(HttpStatusCode.OK, FakeHttp.Chat("嗨"));
		AiResult r = await ai.SendAsync(Req());
		Assert.Equal("嗨", r.Text);
		Assert.Contains("\"model-a\"", http.Requests[1].Body);
	}

	[Fact]
	public async Task BadKeyMovesToTheNextAndStaysThere()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test/v1", CustomLlmApiKey = "one, two", CustomLlmModel = "model-a" });
		http.Reply(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}").Reply(HttpStatusCode.OK, FakeHttp.Chat("hi")).Reply(HttpStatusCode.OK, FakeHttp.Chat("again"));
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.Equal(new[] { "Bearer one", "Bearer two", "Bearer two" }, http.Requests.ConvertAll(r => r.Headers["Authorization"]));
		Assert.Equal(0, ai.FailedToday);
	}

	[Fact]
	public async Task AllKeysBadStopsAfterOneRound()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test/v1", CustomLlmApiKey = "one,two", CustomLlmModel = "model-a" });
		http.Reply(HttpStatusCode.Forbidden, "{}").Reply(HttpStatusCode.Unauthorized, "{}");
		Assert.False((await ai.SendAsync(Req())).Ok);
		Assert.Equal(2, http.Requests.Count);
	}

	[Fact]
	public void KeyListAcceptsAnySeparatorAndDropsRepeats()
	{
		Assert.Equal(new[] { "a", "b", "c" }, KeyRing.Split("a, b；c\na"));
		Assert.Empty(KeyRing.Split(" "));
		Assert.Equal("", new KeyRing().Current(""));
	}

	[Fact]
	public void TwoRequestsFailingOnTheSameKeyDoNotTurnBackToIt()
	{
		KeyRing ring = new KeyRing();
		ring.MoveOff("a,b", "a");
		ring.MoveOff("a,b", "a");
		Assert.Equal("b", ring.Current("a,b"));
	}

	[Fact]
	public async Task EchoedKeyIsHiddenFromTheFailureMessage()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test/v1", CustomLlmApiKey = "secret-key-1", CustomLlmModel = "model-a" });
		http.Reply(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key secret-key-1\"}}");
		AiResult r = await ai.SendAsync(Req());
		Assert.DoesNotContain("secret-key-1", r.Message);
	}

	[Fact]
	public async Task ConnectionTestSaysWhenAKeyHadToBeSkipped()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test/v1", CustomLlmApiKey = "one,two", CustomLlmModel = "model-a" });
		http.Reply(HttpStatusCode.Unauthorized, "{}").Reply(HttpStatusCode.OK, FakeHttp.Chat("好"));
		Assert.True((await ai.SendAsync(new ChatRequest("connection_test", "s", "u", 64, 0.1))).Ok);
		Assert.Equal(1, ai.BadKeysInLastTest);
	}

	[Fact]
	public async Task TalliesCountCallsAndFailures()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("hi")).Reply(HttpStatusCode.Unauthorized, "{}");
		await ai.SendAsync(Req());
		await ai.SendAsync(Req());
		RequestTally tally = Assert.Single(ai.Tallies);
		Assert.Equal(("npc_dialogue", 2, 1), (tally.Name, tally.Calls, tally.Failures));
	}

	[Fact]
	public async Task DoesNotFallBackOnInvalidKey()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}");
		AiResult r = await ai.SendAsync(Req());
		Assert.Equal(FailureKind.InvalidApiKey, r.Failure);
		Assert.Equal("bad key", r.Message);
		Assert.Single(http.Requests);
		Assert.Equal(1, ai.FailedToday);
	}

	[Fact]
	public async Task AdjustsUnsupportedParameterAndRemembersIt()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.BadRequest, "{\"error\":{\"param\":\"temperature\",\"code\":\"unsupported_parameter\"}}")
			.Reply(HttpStatusCode.OK, FakeHttp.Chat("好"))
			.Reply(HttpStatusCode.OK, FakeHttp.Chat("又好"));
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.Contains("temperature", http.Requests[0].Body);
		Assert.DoesNotContain("temperature", http.Requests[1].Body);
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.DoesNotContain("temperature", http.Requests[2].Body);
	}

	[Fact]
	public async Task RetriesOnceWithLargerBudgetWhenTruncated()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("半句", "length")).Reply(HttpStatusCode.OK, FakeHttp.Chat("完整的一句"));
		AiResult r = await ai.SendAsync(Req(max: 1000));
		Assert.Equal("完整的一句", r.Text);
		Assert.Contains("\"max_tokens\":1000", http.Requests[0].Body);
		int bigger = TokenBudget.ForRetry(1000, TokenBudget.DefaultCeiling, "x");
		Assert.True(bigger > 1000);
		Assert.Contains($"\"max_tokens\":{bigger}", http.Requests[1].Body);
	}

	[Fact]
	public async Task BackgroundLimitSkipsNonEssentialOnly()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test", CustomLlmModel = "model-a", NightlyCallsPerDay = 1 });
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("1")).Reply(HttpStatusCode.OK, FakeHttp.Chat("2"));
		Assert.True((await ai.SendAsync(Req("npc_interaction"))).Ok);
		Assert.Equal(FailureKind.SkippedDailyLimit, (await ai.SendAsync(Req("npc_interaction"))).Failure);
		Assert.True((await ai.SendAsync(Req("weekly_news"))).Ok);
		Assert.Equal((2, 1), ai.BackgroundUsage);
		ai.StartNewDay();
		Assert.Equal((0, 0), ai.BackgroundUsage);
	}

	[Fact]
	public async Task GatewayGoesOfflineAfterThreeNetworkFailuresAndRecovers()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", CustomLlmBaseUrl = "http://gw.test", CustomLlmModel = "model-a", ChatBackupModels = "" });
		for (int i = 0; i < 3; i++)
		{
			Assert.False(ai.IsGatewayOffline);
			http.Throw(new HttpRequestException("down"));
			await ai.SendAsync(Req());
		}
		Assert.True(ai.IsGatewayOffline);
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("好了"));
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.False(ai.IsGatewayOffline);
	}

	[Fact]
	public async Task ThinkTagAloneDoesNotCountAsReasoning()
	{
		(AiService ai, FakeHttp http) = Own();
		http.Reply(HttpStatusCode.OK, FakeHttp.Chat("<think>想想</think>你好")).Reply(HttpStatusCode.OK, FakeHttp.Chat("再见"));
		Assert.Equal("你好", (await ai.SendAsync(Req(max: 1000))).Text);
		await ai.SendAsync(Req(max: 1000));
		Assert.Contains("\"max_tokens\":1000", http.Requests[1].Body);
	}

	[Fact]
	public async Task DisabledAiSendsNothing()
	{
		(AiService ai, FakeHttp http) = Own(new ModConfig { AiConnectionMode = "own", AiOn = false });
		Assert.Equal(FailureKind.Disabled, (await ai.SendAsync(Req())).Failure);
		Assert.Empty(http.Requests);
	}

	[Fact]
	public async Task CountersAndFailureTrackingStayConsistentAcrossDays()
	{
		(AiService ai, FakeHttp http) = Own();
		DateTime before = DateTime.UtcNow;
		Assert.False(ai.FailedSince(before));
		http.Reply(HttpStatusCode.OK, "{\"choices\":[{\"message\":{\"content\":\"好\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5,\"total_tokens\":15}}")
			.Reply(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"bad key\"}}");
		Assert.True((await ai.SendAsync(Req())).Ok);
		Assert.Equal(1, ai.SucceededToday);
		Assert.Equal(15, ai.TokensToday);
		Assert.Equal(15, ai.TokensSession);
		Assert.False(ai.FailedSince(before));

		Assert.False((await ai.SendAsync(Req())).Ok);
		Assert.Equal(1, ai.FailedToday);
		Assert.Equal(FailureKind.InvalidApiKey, ai.LastFailure);
		Assert.Equal("bad key", ai.LastFailureMessage);
		Assert.True(ai.LastFailureUtc >= before);
		Assert.True(ai.FailedSince(before));

		ai.StartNewDay();
		Assert.Equal(0, ai.SucceededToday);
		Assert.Equal(0, ai.FailedToday);
		Assert.Equal(0, ai.TokensToday);
		Assert.Equal(15, ai.TokensSession);
	}

	[Fact]
	public void ConfigNormalizeFillsDefaults()
	{
		ModConfig c = new ModConfig { CustomLlmBaseUrl = " ", CustomLlmModel = " ", NightlyCallsPerDay = 99999, ModVillagerPicks = new System.Collections.Generic.List<string> { " A ", "a", "" } }.Normalize();
		Assert.Equal("", c.CustomLlmBaseUrl);
		Assert.Equal("", c.CustomLlmModel);
		Assert.Equal(2000, c.NightlyCallsPerDay);
		Assert.Equal(new[] { "A" }, c.ModVillagerPicks);
	}

	[Fact]
	public void CleanerDropsTrailingCommasOutsideStrings()
	{
		string clean = AISV.Core.Dialogue.JsonCleaner.Clean("{\"a\": [1, 2,], \"b\": \"x,}\",\n}");
		using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(clean);
		Assert.Equal(2, doc.RootElement.GetProperty("a").GetArrayLength());
		Assert.Equal("x,}", doc.RootElement.GetProperty("b").GetString());
	}
}
