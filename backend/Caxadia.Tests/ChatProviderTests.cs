using System.Net;
using System.Text.Json.Nodes;
using Caxadia.Api.Chat;
using Caxadia.Application.Chat;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Caxadia.Tests;

// How a turn of Chat looks in each provider's own format. The settings, the addresses and the usage are the shared packages'.
public sealed class ChatProviderTests
{
    private static readonly ChatTool[] Tools =
    [
        new("read_feed", "Read the feed", JsonNode.Parse("""{"type":"object","properties":{"feed":{"type":"string"}}}""")!),
        new("get_me", "Read the profile", JsonNode.Parse("""{"type":"object","properties":{}}""")!),
    ];

    private static readonly ChatMessage[] Said = [new("user", "Hi"), new("assistant", "Hi!"), new("user", "Show my feed and my name.")];

    private const string OpenAICalls = """
        {"choices":[{"finish_reason":"tool_calls","message":{"role":"assistant","content":null,"tool_calls":[
          {"id":"a","type":"function","function":{"name":"read_feed","arguments":"{\"feed\":\"discover\"}"},"extra_content":{"google":{"thought_signature":"opaque"}}},
          {"id":"b","type":"function","function":{"name":"get_me","arguments":"{}"}}]}}],"usage":{"prompt_tokens":20,"completion_tokens":5}}
        """;

    private const string AnthropicCalls = """
        {"role":"assistant","stop_reason":"tool_use","content":[{"type":"thinking","thinking":"","signature":"opaque"},{"type":"text","text":"Let me look."},
          {"type":"tool_use","id":"a","name":"read_feed","input":{"feed":"discover"}},{"type":"tool_use","id":"b","name":"get_me","input":{}}],
          "usage":{"input_tokens":20,"output_tokens":5}}
        """;

    private const string GoogleCalls = """
        {"candidates":[{"finishReason":"STOP","content":{"role":"model","parts":[{"thought":true,"text":"Hidden"},
          {"functionCall":{"id":"a","name":"read_feed","args":{"feed":"discover"}},"thoughtSignature":"opaque"},{"functionCall":{"name":"get_me","args":{}}}]}}],
          "usageMetadata":{"promptTokenCount":20,"candidatesTokenCount":3,"thoughtsTokenCount":2}}
        """;

    [Fact]
    public async Task ChatCompletionsGetTheConversationTheToolsAndEachResultAfterItsCall()
    {
        using var ai = new Ai("openai", OpenAICalls, "{}");
        var body = await AskTwice(ai);
        Assert.Equal(["system", "user", "assistant", "user", "assistant", "tool", "tool"], body["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()));
        Assert.Equal("Be kind.", body["messages"]![0]!["content"]!.GetValue<string>());
        Same(JsonNode.Parse(OpenAICalls)!["choices"]![0]!["message"], body["messages"]![4]);
        Same("""{"role":"tool","tool_call_id":"b","content":"{\"found\":2}"}""", body["messages"]![6]);
        Same("""{"type":"function","function":{"name":"get_me","description":"Read the profile","parameters":{"type":"object","properties":{}}}}""", body["tools"]![1]);
        Assert.Equal(("test-model", ChatProvider.MaxOutputTokens, "low"),
            (body["model"]!.GetValue<string>(), body["max_completion_tokens"]!.GetValue<int>(), body["reasoning_effort"]!.GetValue<string>()));
    }

    [Fact]
    public async Task ClaudeGetsItsThinkingBackAndAllResultsInOneMessage()
    {
        using var ai = new Ai("anthropic", AnthropicCalls, "{}");
        var body = await AskTwice(ai);
        Assert.Equal(["user", "assistant", "user", "assistant", "user"], body["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()));
        Same(JsonNode.Parse(AnthropicCalls)!["content"], body["messages"]![3]!["content"]);
        Same("""[{"type":"tool_result","tool_use_id":"a","content":"{\"found\":1}"},{"type":"tool_result","tool_use_id":"b","content":"{\"found\":2}"}]""",
            body["messages"]![4]!["content"]);
        Same("""{"name":"get_me","description":"Read the profile","input_schema":{"type":"object","properties":{}}}""", body["tools"]![1]);
        Same("""{"effort":"low"}""", body["output_config"]);
        Assert.Equal(("test-model", ChatProvider.MaxOutputTokens, "Be kind."),
            (body["model"]!.GetValue<string>(), body["max_tokens"]!.GetValue<int>(), body["system"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("vertex")]
    public async Task GeminiGetsItsPartsBackAndAllResultsInOneMessage(string provider)
    {
        using var ai = new Ai(provider, GoogleCalls, "{}");
        var body = await AskTwice(ai);
        Assert.Equal(["user", "model", "user", "model", "user"], body["contents"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()));
        Same(JsonNode.Parse(GoogleCalls)!["candidates"]![0]!["content"], body["contents"]![3]);
        // An ID only where the model gave one.
        Same("""[{"functionResponse":{"name":"read_feed","response":{"found":1},"id":"a"}},{"functionResponse":{"name":"get_me","response":{"found":2}}}]""",
            body["contents"]![4]!["parts"]);
        Same("""{"name":"get_me","description":"Read the profile","parametersJsonSchema":{"type":"object","properties":{}}}""", body["tools"]![0]!["functionDeclarations"]![1]);
        Same($$$"""{"maxOutputTokens":{{{ChatProvider.MaxOutputTokens}}},"thinkingConfig":{"thinkingLevel":"LOW"}}""", body["generationConfig"]);
        Same("""{"parts":[{"text":"Be kind."}]}""", body["systemInstruction"]);
    }

    // The second request, after the model asked for both tools and got their results.
    private static async Task<JsonNode> AskTwice(Ai ai)
    {
        var chat = ai.Get<ChatProvider>();
        var prompt = chat.Begin("Be kind.", Tools, Said);
        var first = await chat.Complete(chat.Prepare(prompt, ai.Model), default);
        Assert.Equal(new AiUsage(20, 0, 5), first.Usage);
        var reply = Assert.IsType<ChatReply>(first.Reply);
        Assert.DoesNotContain("Hidden", reply.Text);
        Assert.Equal([("read_feed", """{"feed":"discover"}"""), ("get_me", "{}")], reply.Calls.Select(call => (call.Name, call.Arguments)));
        prompt.Add(reply, ["""{"found":1}""", """{"found":2}"""]);
        await chat.Complete(chat.Prepare(prompt, ai.Model), default);
        return ai.Requests[1];
    }

    private static void Same(string expected, JsonNode? actual) => Same(JsonNode.Parse(expected), actual);

    private static void Same(JsonNode? expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expected?.ToJsonString()}, got {actual?.ToJsonString()}");

    [Theory]
    [InlineData("openai", """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"All of it"}}]}""", "All of it", false)]
    [InlineData("openai", """{"choices":[{"message":{"role":"assistant","content":[{"type":"text","text":"All "},{"type":"text","text":"of it"}]}}]}""", "All of it", false)]
    [InlineData("openai", """{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":"Half an ans"}}]}""", "Half an ans", true)]
    [InlineData("openai", """{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":"I will post","tool_calls":[{"id":"a"}]}}]}""", "", true)]
    [InlineData("openai", """{"choices":[{"finish_reason":"content_filter","message":{"role":"assistant","content":null}}]}""", "", false)]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"end_turn","content":[{"type":"thinking","thinking":"Hidden"},{"type":"text","text":"All of it"}]}""", "All of it", false)]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"max_tokens","content":[{"type":"text","text":"Half an ans"}]}""", "Half an ans", true)]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"max_tokens","content":[{"type":"text","text":"I will post"},{"type":"tool_use","id":"a","name":"create_post","input":{}}]}""", "", true)]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"refusal","content":[{"type":"text","text":"Well, "}]}""", "", false)]
    [InlineData("gemini", """{"candidates":[{"content":{"parts":[{"thought":true,"text":"Hidden"},{"text":"All "},{"text":"of it"}]}}]}""", "All of it", false)]
    [InlineData("gemini", """{"candidates":[{"finishReason":"MAX_TOKENS","content":{"parts":[{"thought":true,"text":"Hidden"},{"text":"Half an ans"}]}}]}""", "Half an ans", true)]
    [InlineData("gemini", """{"candidates":[{"finishReason":"MAX_TOKENS","content":{"parts":[{"text":"I will post"},{"functionCall":{"name":"create_post"}}]}}]}""", "", true)]
    [InlineData("gemini", """{"candidates":[{"finishReason":"MAX_TOKENS"}]}""", "", true)]
    public async Task AnAnswerIsItsTextAndWhetherItWasCutOff(string provider, string answer, string text, bool truncated)
    {
        using var ai = new Ai(provider, answer);
        var reply = Assert.IsType<ChatReply>((await Ask(ai)).Reply);
        Assert.Equal((text, truncated), (reply.Text, reply.Truncated));
        Assert.Empty(reply.Calls);
    }

    [Theory]
    [InlineData("openai", "[]")]
    [InlineData("openai", """{"choices":[]}""")]
    [InlineData("openai", """{"choices":[null]}""")]
    [InlineData("openai", """{"choices":[{"message":{"role":"user","content":"wrong"}}]}""")]
    [InlineData("openai", """{"choices":[{"message":{"role":"assistant","tool_calls":["read_feed"]}}]}""")]
    // Without an ID of its own a call can't get its result.
    [InlineData("openai", """{"choices":[{"message":{"role":"assistant","tool_calls":[{"function":{"name":"get_me"}}]}}]}""")]
    [InlineData("openai", """{"choices":[{"message":{"role":"assistant","tool_calls":[{"id":"a","function":{"name":"get_me"}},{"id":"a","function":{"name":"read_feed"}}]}}]}""")]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"tool_use","content":[{"type":"tool_use","name":"get_me","input":{}}]}""")]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"tool_use","content":[]}""")]
    [InlineData("anthropic", """{"role":"assistant","stop_reason":"something_new","content":[{"type":"text","text":"Well"}]}""")]
    [InlineData("gemini", """{"promptFeedback":{"blockReason":"SAFETY"}}""")]
    [InlineData("gemini", """{"candidates":[{"finishReason":"SAFETY","content":{"parts":[{"text":"Well, "}]}}]}""")]
    [InlineData("gemini", """{"candidates":[{"content":{"parts":[{"thought":"yes","text":"Well"}]}}]}""")]
    [InlineData("gemini", """{"candidates":[{"content":{"parts":[{"thought":true,"functionCall":{"name":"hidden"}},{"functionCall":{"name":"get_me"}}]}}]}""")]
    [InlineData("gemini", """{"candidates":[],"candidates":[]}""")]
    public async Task WhatCannotBeUsedIsNoReply_AndItsUsageCounts(string provider, string answer)
    {
        var usage = provider == "gemini" ? "\"usageMetadata\":{\"promptTokenCount\":7,\"candidatesTokenCount\":2}"
            : provider == "openai" ? "\"usage\":{\"prompt_tokens\":7,\"completion_tokens\":2}" : "\"usage\":{\"input_tokens\":7,\"output_tokens\":2}";
        using var ai = new Ai(provider, answer == "[]" ? answer : $"{{{usage},{answer[1..]}");
        Assert.Equal(new ChatCompletion(null, answer == "[]" ? null : new AiUsage(7, 0, 2)), await Ask(ai));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"message":"private: quota used up"}}""", 502)]
    [InlineData(HttpStatusCode.InternalServerError, "private: broken", 502)]
    [InlineData(HttpStatusCode.OK, "private: not JSON", 502)]
    [InlineData(null, "private: no route", 502)]
    [InlineData(HttpStatusCode.RequestTimeout, "private: slow", 504)]
    public async Task AFailureIsExplainedInTheLogAndNotToThePerson(HttpStatusCode? status, string detail, int expected)
    {
        using var ai = new Ai("openai")
        {
            Answer = () => status switch
            {
                null => throw new HttpRequestException(detail),
                HttpStatusCode.RequestTimeout => throw new TaskCanceledException(detail),
                { } known => new(known) { Content = new StringContent(detail) }
            }
        };
        var error = await Assert.ThrowsAsync<RuleException>(() => Ask(ai));
        Assert.Equal(expected, error.Status);
        Assert.DoesNotContain("private", error.ToString());
        var line = Assert.Single(ai.Log);
        Assert.StartsWith("Chat got no answer from test-model: ", line);
        if (detail != "private: not JSON") Assert.Contains(detail.StartsWith('{') ? "quota used up" : detail, line);
    }

    [Fact]
    public async Task WithoutASignInToGoogle_NothingIsSent()
    {
        using var ai = new Ai("vertex") { Token = _ => throw new IOException("private path") };
        var error = await Assert.ThrowsAsync<RuleException>(() => Ask(ai));
        Assert.Equal(502, error.Status);
        Assert.DoesNotContain("private", error.ToString());
        Assert.Contains("private path", Assert.Single(ai.Log));
        Assert.Empty(ai.Requests);

        using var turn = new CancellationTokenSource();
        using var stopped = new Ai("vertex")
        {
            Token = ct =>
            {
                turn.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult("unexpected");
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(stopped, turn.Token));
        Assert.Empty(stopped.Requests);
    }

    [Fact]
    public void ARequestIsHeldForItsSizeAndAllItMayWrite_AndHasALimit()
    {
        using var ai = new Ai("openai");
        var chat = ai.Get<ChatProvider>();
        var short_ = chat.Prepare(chat.Begin("Be kind.", [], [new("user", "")]), ai.Model);
        // Characters outside ASCII are sent as they are, so 400 of two bytes are 200 tokens at most.
        var longer = chat.Prepare(chat.Begin("Be kind.", [], [new("user", new string('ж', 400))]), ai.Model);
        Assert.Equal(200, longer.Input - short_.Input);
        Assert.Equal(longer.Input + ChatProvider.MaxOutputTokens, longer.Most);
        var refused = Assert.Throws<RuleException>(() => chat.Prepare(chat.Begin("", [], [new("user", new string('x', 512 * 1024))]), ai.Model));
        Assert.Equal(400, refused.Status);
    }

    private static Task<ChatCompletion> Ask(Ai ai, CancellationToken ct = default)
    {
        var chat = ai.Get<ChatProvider>();
        return chat.Complete(chat.Prepare(chat.Begin("Be kind.", Tools, Said), ai.Model), ct);
    }

    // The app's own setup of a provider, with the network and the log in the test's hands.
    private sealed class Ai : HttpMessageHandler, IGoogleAccess, ILoggerProvider, ILogger
    {
        private readonly ServiceProvider services;
        private readonly Queue<string> answers;

        public Ai(string provider, params string[] answers)
        {
            this.answers = new(answers);
            Answer = () => new(HttpStatusCode.OK) { Content = new StringContent(this.answers.Dequeue()) };
            var settings = new Dictionary<string, string?>
            {
                ["Ai:Provider"] = provider, ["Ai:Model"] = "test-model", ["Ai:ThinkingLevel"] = "low",
                ["Ai:ApiKey"] = "test-key", ["Ai:BaseUrl"] = "https://provider.invalid/v1", ["Ai:ProjectId"] = "test-project"
            };
            services = new ServiceCollection().AddLogging(log => log.AddFilter((category, _) => category == typeof(ChatProvider).FullName).AddProvider(this))
                .AddSingleton<IGoogleAccess>(this).AddScoped<ChatProvider>()
                .AddAi(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
                .AddHttpClient(AiSetup.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => this).Services.BuildServiceProvider();
        }

        public List<JsonNode> Requests { get; } = [];
        public List<string> Log { get; } = [];
        public Func<HttpResponseMessage> Answer { get; init; }
        public Func<CancellationToken, Task<string>> Token { get; init; } = _ => Task.FromResult("test-token");
        public AiModel Model => Get<AiModels>().Default;

        public T Get<T>() where T : notnull => services.GetRequiredService<T>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!);
            return Answer();
        }

        Task<string> IGoogleAccess.GetTokenAsync(CancellationToken ct) => Token(ct);
        ILogger ILoggerProvider.CreateLogger(string categoryName) => this;
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Log.Add(formatter(state, exception));
    }
}
