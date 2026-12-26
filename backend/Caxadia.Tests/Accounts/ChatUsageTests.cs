using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Caxadia.Api.Chat;
using Caxadia.Application;
using Caxadia.Application.Chat;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Caxadia.Tests.Accounts;

// What Chat costs and who may use it. The provider never sees a prompt before Accounts holds what it may cost, and the
// workspace pays once for the tokens the provider counted, when there is an answer. Only the provider is made up here.
public sealed class ChatUsageTests : AccountsTest
{
    private const string AiPlan = """{ "caxadia": { "tier": "team", "features": ["ai", "team_publishing"], "limits": {}, "unlimited": [] } }""";
    private const string Answer = """{"candidates":[{"content":{"parts":[{"text":"Hello"}]}}],"usageMetadata":{"totalTokenCount":123}}""";
    private const string ReadTool = """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"get_me","args":{}}}]}}],"usageMetadata":{"totalTokenCount":42}}""";
    private const string WriteTool = """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"create_post","args":{"body":"Review me"}}}]}}],"usageMetadata":{"totalTokenCount":31}}""";
    private readonly Provider provider = new();

    // A default and one other model, weighed in units of the default model's input token (docs/chat.md, "Choosing a model").
    private static readonly (string Key, string Value)[] HostedModels =
    [
        ("Ai:Models:0:Id", "gemini-helium"), ("Ai:Models:0:Name", "Gemini Helium"), ("Ai:Models:0:OutputMultiplier", "5"),
        ("Ai:Models:0:CachedInputMultiplier", "0.05"),
        ("Ai:Models:1:Id", "gemini-4-carbon"), ("Ai:Models:1:UsageMultiplier", "2.6667"), ("Ai:Models:1:OutputMultiplier", "13.3334"),
        ("Ai:Models:1:CachedInputMultiplier", "0.1334"),
    ];

    private TestApps.Oidc Hosted(bool disabled = false, bool models = false, string model = "gemini-4-hydrogen",
        params (string Key, string Value)[] settings) => new(connection, accounts, "private",
        [.. Settings(disabled, model), .. models ? HostedModels : [], .. settings])
    {
        ConfigureServices = services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IGoogleAccess>(provider));
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
            services.AddHttpClient(AiSetup.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => provider);
        }
    };

    private static (string Key, string Value)[] Settings(bool disabled, string model) =>
    [
        ("Ai:Provider", disabled ? "none" : "vertex"), ("Ai:Model", model), ("Ai:ProjectId", "example-project"),
    ];

    private HttpClient SignedIn(TestApps.Oidc app, string role = "member", long v = 1, string plan = AiPlan) =>
        Person(app, "ada", Personal(), Team(role, v: v, plan: plan));

    private static async Task<Guid> Acme(HttpClient http) => ByExternalId(await Workspaces(http), "ws_acme").GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> Ask(HttpClient http, Guid workspaceId) => http.PostAsJsonAsync("/api/chat",
        new { workspaceId, message = "Hello", accountSub = "other", idempotencyKey = "forged" });

    [PostgresFact]
    public async Task AChatPurchaseNeverReplacesMembershipOrBudgetAndIsRecheckedBetweenRounds()
    {
        using var app = Hosted(settings: ("Commerce:Resources:chat", "reader-chat"));
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        var config = await http.GetFromJsonAsync<JsonElement>($"/api/chat/config?workspaceId={workspace}");
        Assert.Equal("purchase-required", config.GetProperty("unavailableReason").GetString());
        Assert.StartsWith(TestApps.AccountsUrl + "/marketplace?", config.GetProperty("marketplace").GetString());
        await AssertProblem(await Ask(http, workspace), HttpStatusCode.PaymentRequired, "purchase-required");
        Assert.Empty(accounts.Holds);
        Assert.Empty(provider.Requests);
        accounts.Purchases.Add("reader-chat");
        provider.Replies.Enqueue(ReadTool);
        provider.OnDispatch = () => Task.FromResult(accounts.Purchases.Remove("reader-chat"));
        await AssertProblem(await Ask(http, workspace), HttpStatusCode.PaymentRequired, "purchase-required");
        Assert.Single(provider.Requests);
        Assert.Single(accounts.Holds);
        Assert.Equal([("hold-1", 0m)], accounts.Charges);
    }

    [PostgresFact]
    public async Task EveryRoundIsHeldForTheSelectedWorkspaceAndItsExactTokensAreChargedOnce()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        var config = await http.GetFromJsonAsync<JsonElement>($"/api/chat/config?workspaceId={workspace}");
        Assert.True(config.GetProperty("enabled").GetBoolean());
        provider.Replies.Enqueue(ReadTool);
        provider.Replies.Enqueue(Answer);
        provider.OnDispatch = () =>
        {
            Assert.Equal(provider.Requests.Count, accounts.Holds.Count);
            return Task.CompletedTask;
        };
        var response = await Ask(http, workspace);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal("Hello", (await Json(response)).GetProperty("message").GetString());
        Assert.Equal(2, accounts.Holds.Count);
        Assert.Equal(2, accounts.Holds.Select(h => h.Key).Distinct().Count());
        foreach (var hold in accounts.Holds)
        {
            Assert.Equal(("ws_acme", "user|ada"), (hold.Workspace, hold.Sub));
            Assert.NotEqual("forged", hold.Key);
        }
        // Before each: what the turn used so far, and the most that the next call may cost.
        long Most(int i) => (Encoding.UTF8.GetByteCount(provider.Requests[i]) + 3) / 4 + ChatProvider.MaxOutputTokens;
        Assert.Equal((Most(0), 42 + Most(1)), (accounts.Holds[0].Quantity, accounts.Holds.Sum(h => h.Quantity)));
        Assert.Contains("functionResponse", provider.Requests[1]);
        Assert.Equal([("hold-1", 165m), ("hold-2", 0m)], accounts.Charges);
    }

    [PostgresFact]
    public async Task AChosenModelAnswersAndEachKindOfTokenIsWeighedByItsCost()
    {
        using var app = Hosted(models: true, model: "gemini-helium");
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        var models = await SocialTests.OfferedModels(http);
        Assert.Equal(["gemini-helium", "gemini-4-carbon"], models.Select(m => m.GetProperty("id").GetString()));
        Assert.Equal(["Gemini Helium", "Gemini 4 Carbon"], models.Select(m => m.GetProperty("name").GetString()));
        Assert.Equal([1m, 2.6667m], models.Select(m => m.GetProperty("usageMultiplier").GetDecimal()));
        Assert.Equal([true, false], models.Select(m => m.GetProperty("default").GetBoolean()));

        // 1,000 input tokens (400 from the cache), 50 answer and 150 thinking tokens.
        const string split = """
            {"candidates":[{"content":{"parts":[{"text":"Hello"}]}}],"usageMetadata":{"promptTokenCount":1000,
             "cachedContentTokenCount":400,"candidatesTokenCount":50,"thoughtsTokenCount":150,"totalTokenCount":1200}}
            """;
        provider.Replies.Enqueue(split);
        var response = await http.PostAsJsonAsync("/api/chat",
            new { workspaceId = workspace, message = "Hello", model = "gemini-4-carbon" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.EndsWith("/publishers/google/models/gemini-4-carbon:generateContent", provider.Uris[0].AbsolutePath);
        var estimate = (Encoding.UTF8.GetByteCount(provider.Requests[0]) + 3) / 4;
        Assert.Equal((long)Math.Ceiling(estimate * 2.6667m + ChatProvider.MaxOutputTokens * 13.3334m), accounts.Holds[0].Quantity);
        // (1,000 - 400) x 2.6667 + 400 x 0.1334 + 200 x 13.3334 = 4,320.06, rounded up.
        Assert.Equal(("hold-1", 4321m), accounts.Charges[0]);
        var conversation = (await Json(response)).GetProperty("conversationId").GetGuid();
        var saved = await http.GetFromJsonAsync<JsonElement>($"/api/chat/conversations/{conversation}?workspaceId={workspace}");
        Assert.Equal("gemini-4-carbon", saved.GetProperty("messages")[1].GetProperty("model").GetString());

        // No model is the default: 600 + 400 x 0.05 + 200 x 5.
        provider.Replies.Enqueue(split);
        Assert.True((await Ask(http, workspace)).IsSuccessStatusCode);
        Assert.EndsWith("/models/gemini-helium:generateContent", provider.Uris[1].AbsolutePath);
        Assert.Equal((long)Math.Ceiling((Encoding.UTF8.GetByteCount(provider.Requests[1]) + 3) / 4 * 1m + ChatProvider.MaxOutputTokens * 5m), accounts.Holds[1].Quantity);
        Assert.Equal(("hold-2", 1620m), accounts.Charges[1]);

        // A total alone is weighed as output, never below cost.
        provider.Replies.Enqueue(Answer);
        Assert.True((await Ask(http, workspace)).IsSuccessStatusCode);
        Assert.Equal(("hold-3", 615m), accounts.Charges[2]);

        // A model that isn't offered is refused before anything is reserved or sent.
        var refused = await http.PostAsJsonAsync("/api/chat", new { workspaceId = workspace, message = "Hello", model = "gemini-4-neon" });
        await AssertProblem(refused, HttpStatusCode.BadRequest, "invalid-request");
        Assert.Equal(3, accounts.Holds.Count);
        Assert.Equal(3, provider.Requests.Count);
    }

    [PostgresFact]
    public async Task APageHearsOfEachReadAsItEndsAndOfWhatStoppedTheAnswer()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        async Task<HttpResponseMessage> Listen()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat") { Content = JsonContent.Create(new { workspaceId = workspace, message = "Hello" }) };
            request.Headers.Accept.ParseAdd("text/event-stream");
            return await http.SendAsync(request);
        }
        static (string Name, JsonElement Data)[] Events(string text) =>
            [.. text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('\n')).Select(lines =>
                (lines[0]["event: ".Length..], JsonDocument.Parse(lines[1]["data: ".Length..]).RootElement))];

        provider.Replies.Enqueue(ReadTool);
        provider.Replies.Enqueue(Answer);
        var response = await Listen();
        Assert.Equal((HttpStatusCode.OK, "text/event-stream"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
        var events = Events(await response.Content.ReadAsStringAsync());
        Assert.Equal(["step", "answer", "end"], events.Select(e => e.Name));
        Assert.StartsWith("Read ", events[0].Data.GetProperty("summary").GetString());
        Assert.False(events[0].Data.GetProperty("failed").GetBoolean());
        Assert.Equal("Hello", events[1].Data.GetProperty("message").GetString());

        // The second round is refused after the first one's step was sent.
        provider.Replies.Enqueue(ReadTool);
        void Refuse() => accounts.Refuse = ("POST /v1/usage/reservations$",
            new(402, "usage-limit", "Nothing is left.", new Dictionary<string, string> { ["usage"] = "https://account.example.org/usage" }));
        provider.OnDispatch = () => { Refuse(); return Task.CompletedTask; };
        events = Events(await (await Listen()).Content.ReadAsStringAsync());
        Assert.Equal(["step", "problem"], events.Select(e => e.Name));
        Assert.Equal((402, "usage-limit", "https://account.example.org/usage"), (events[1].Data.GetProperty("status").GetInt32(),
            events[1].Data.GetProperty("type").GetString(), events[1].Data.GetProperty("links").GetProperty("usage").GetString()));

        // Nothing was sent yet: an ordinary problem.
        Refuse();
        await AssertProblem(await Listen(), HttpStatusCode.PaymentRequired, "usage-limit");
    }

    [PostgresFact]
    public async Task WhenNothingIsLeft_OrAccountsDoesntAnswer_TheNextRoundIsntSent()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        provider.Replies.Enqueue(ReadTool);
        provider.OnDispatch = () =>
        {
            accounts.Refuse = ("POST /v1/usage/reservations$", new(402, "usage-limit", "Nothing is left.", new Dictionary<string, string> { ["usage"] = "https://account.example.org/usage" }));
            return Task.CompletedTask;
        };
        var result = await Ask(http, workspace);
        await AssertProblem(result, HttpStatusCode.PaymentRequired, "usage-limit");
        Assert.Equal("https://account.example.org/usage", (await Json(result)).GetProperty("links").GetProperty("usage").GetString());
        accounts.Down = true;
        Assert.Equal([("hold-1", 0m)], accounts.Charges);
        await AssertProblem(await Ask(http, workspace), HttpStatusCode.ServiceUnavailable, "usage-unavailable");
        Assert.Single(provider.Requests);
    }

    [PostgresFact]
    public async Task ViewerAndMissingFeatureAreVisibleInConfigAndForbiddenBeforeReserving()
    {
        using var app = Hosted();
        using var http = SignedIn(app, "viewer");
        var workspaces = await Workspaces(http);
        foreach (var (id, code, status) in new[]
        {
            ("ws_acme", "role-not-allowed", HttpStatusCode.Forbidden),
            ("ws_ada", "feature-not-included", HttpStatusCode.PaymentRequired)
        })
        {
            var workspace = ByExternalId(workspaces, id).GetProperty("id").GetGuid();
            var config = await http.GetFromJsonAsync<JsonElement>($"/api/chat/config?workspaceId={workspace}");
            Assert.False(config.GetProperty("enabled").GetBoolean());
            Assert.Equal(code, config.GetProperty("unavailableReason").GetString());
            await AssertProblem(await Ask(http, workspace), status, code);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(http, Guid.NewGuid())).StatusCode);
        Assert.Empty(accounts.Holds);
        Assert.Empty(provider.Requests);
    }

    [PostgresTheory]
    [InlineData("removed", 404)]
    [InlineData("viewer", 403)]
    [InlineData("free", 402)]
    public async Task AccessIsCheckedAgainBeforeWhatAToolReadLeavesTheServer(string change, int status)
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        provider.Replies.Enqueue(ReadTool);
        provider.OnDispatch = () => Workspaces(change switch
        {
            "removed" => Person(app, "ada", Personal()),
            "viewer" => SignedIn(app, "viewer"),
            _ => SignedIn(app, v: 2, plan: FreePlan),
        });
        Assert.Equal(status, (int)(await Ask(http, workspace)).StatusCode);
        Assert.Single(provider.Requests);
        Assert.Equal(("hold-1", 0m), Assert.Single(accounts.Charges));
    }

    [PostgresFact]
    public async Task InstanceSwitchClosesChatAndOutstandingConfirmationsWithoutLosingUsage()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspaceId = await Acme(http);
        provider.Replies.Enqueue(WriteTool);
        using var response = await Ask(http, workspaceId);
        var proposal = Assert.Single((await response.Content.ReadFromJsonAsync<ChatResponse>())!.Actions);

        using var closed = Hosted(settings: [
            ("Features:chat", "false"), ("Features:apiKeys", "false")]);
        using var sameUser = SignedIn(closed);
        var credentials = $"/api/workspaces/team/agents/{Guid.NewGuid()}/credentials";
        foreach (var path in new[] { "/api/workspaces/team/api-keys", credentials, $"{credentials}/{Guid.NewGuid()}/rotate" })
            Assert.Equal(HttpStatusCode.NotFound, (await sameUser.PostAsJsonAsync(path, new { name = "Denied" })).StatusCode);
        var config = await sameUser.GetFromJsonAsync<JsonElement>($"/api/chat/config?workspaceId={workspaceId}");
        Assert.False(config.GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Ask(sameUser, workspaceId)).StatusCode);
        using var confirm = await sameUser.PostAsJsonAsync("/api/chat/actions", new { workspaceId, proposal.Token });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, confirm.StatusCode);
        Assert.False(await db.Posts.AnyAsync());
        Assert.Single(provider.Requests);
        Assert.Single(accounts.Holds);
        Assert.Equal(("hold-1", 31m), Assert.Single(accounts.Charges));
    }

    [PostgresFact]
    public async Task AWriteStillRequiresConfirmationAndLiveMembershipButNoSecondCharge()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspaceId = await Acme(http);
        provider.Replies.Enqueue(WriteTool);
        var response = await Ask(http, workspaceId);
        var proposal = Assert.Single((await response.Content.ReadFromJsonAsync<ChatResponse>())!.Actions);
        Assert.False(await db.Posts.AnyAsync());
        await Workspaces(SignedIn(app, "viewer"));
        var confirm = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId, proposal.Token });
        Assert.Equal(HttpStatusCode.Forbidden, confirm.StatusCode);
        Assert.False(await db.Posts.AnyAsync());
        Assert.Equal(("hold-1", 31m), Assert.Single(accounts.Charges));
        Assert.Single(accounts.Holds);
    }

    [PostgresFact]
    public async Task SomeoneWhoLeavesWhileAccountsAnswers_PaysNothing_AndThePromptIsntSent()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        using var gone = new CancellationTokenSource();
        accounts.On = ("POST /v1/usage/reservations$", gone.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Respond(app, http, gone.Token));
        Assert.Empty(provider.Requests);
        Assert.DoesNotContain(accounts.Charges, charge => charge.Quantity > 0);
    }

    // The provider charges for a call that was sent, whether anyone waits for it or not.
    [PostgresFact]
    public async Task SomeoneWhoLeavesLater_StillPays_AlsoWhenAccountsIsAwayThen()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        using var gone = new CancellationTokenSource();
        provider.OnDispatch = () =>
        {
            accounts.Down = true;
            return gone.CancelAsync();
        };
        provider.Replies.Enqueue(ReadTool);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Respond(app, http, gone.Token));
        Assert.Empty(accounts.Charges);

        accounts.Down = false;
        using var restarted = Hosted(disabled: true);
        clock.Advance(TimeSpan.FromMinutes(20));
        await restarted.Services.RunAccountsJobs();
        await restarted.Services.RunAccountsJobs();
        Assert.Equal([("hold-1", 42m)], accounts.Charges);
        Assert.Single(provider.Requests);
    }

    private static async Task Respond(TestApps.Oidc app, HttpClient http, CancellationToken client)
    {
        var workspace = await Acme(http);
        var person = await MyId(http);
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ChatService>().Respond(new Actor(person, "user|ada", false, new HashSet<string>()), new(workspace, "Hi"), client);
    }

    [PostgresFact]
    public async Task ATurnWithoutAnAnswerIsFreeUntilTheWorkspaceHadItsFreeOnesToday()
    {
        const string invalid = """{"usageMetadata":{"totalTokenCount":44},"candidates":[]}""";
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        async Task<decimal> Charged(HttpStatusCode status, params string[] replies)
        {
            var before = accounts.Charges.Count;
            foreach (var reply in replies) provider.Replies.Enqueue(reply);
            Assert.Equal(status, (await Ask(http, workspace)).StatusCode);
            return accounts.Charges.Skip(before).Sum(c => c.Quantity);
        }
        async Task<int> Failures() => await db.Workspaces.AsNoTracking().Where(w => w.Id == workspace).Select(w => w.ChatFailures).SingleAsync();

        // Nothing was used, so it isn't one of the free ones.
        Assert.Equal(0, await Charged(HttpStatusCode.BadGateway, "unavailable"));
        Assert.Equal(0, await Failures());
        // A reply that can't be used, also after a call that went well; one that is cut off before it says anything; and nothing.
        Assert.Equal(0, await Charged(HttpStatusCode.BadGateway, invalid));
        Assert.Equal(0, await Charged(HttpStatusCode.BadGateway, ReadTool, "unavailable"));
        Assert.Equal(0, await Charged(HttpStatusCode.OK, """{"candidates":[{"finishReason":"MAX_TOKENS","content":{"parts":[]}}],"usageMetadata":{"totalTokenCount":45}}"""));
        Assert.Equal(0, await Charged(HttpStatusCode.OK, Answer.Replace("Hello", " ")));
        Assert.Equal(4, await Failures());
        // What was shown is paid for, also in part.
        Assert.Equal(123, await Charged(HttpStatusCode.OK, Answer.Replace("\"content\"", "\"finishReason\":\"MAX_TOKENS\",\"content\"")));
        Assert.Equal(4, await Failures());

        await db.Workspaces.Where(w => w.Id == workspace).ExecuteUpdateAsync(s => s.SetProperty(w => w.ChatFailures, ChatUsage.FreeFailuresPerDay - 1));
        Assert.Equal(0, await Charged(HttpStatusCode.BadGateway, invalid));
        Assert.Equal(86, await Charged(HttpStatusCode.BadGateway, ReadTool, invalid));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await Charged(HttpStatusCode.BadGateway, invalid));
        Assert.Equal(1, await Failures());
    }

    [PostgresFact]
    public async Task WithoutACountOfTokens_NothingIsGuessedChargedOrDone()
    {
        using var app = Hosted();
        using var http = SignedIn(app);
        var workspace = await Acme(http);
        provider.Replies.Enqueue(WriteTool.Replace("totalTokenCount", "unknown"));
        provider.Replies.Enqueue("disconnected");
        Assert.Equal(HttpStatusCode.BadGateway, (await Ask(http, workspace)).StatusCode);
        Assert.Equal(HttpStatusCode.BadGateway, (await Ask(http, workspace)).StatusCode);
        Assert.Equal([("hold-1", 0m), ("hold-2", 0m)], accounts.Charges);
        Assert.False(await db.ChatActions.AnyAsync());
        Assert.Equal(2, provider.Requests.Count);
    }

    private sealed class Provider : HttpMessageHandler, IGoogleAccess
    {
        public Queue<string> Replies { get; } = new();
        public List<string> Requests { get; } = [];
        public List<Uri> Uris { get; } = [];
        public Func<Task>? OnDispatch { get; set; }
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("adc-test");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer adc-test", request.Headers.Authorization?.ToString());
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            Uris.Add(request.RequestUri!);
            if (OnDispatch is { } then) await then();
            ct.ThrowIfCancellationRequested();
            return Replies.Dequeue() switch
            {
                "unavailable" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "disconnected" => throw new HttpRequestException("unknown"),
                var body => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
            };
        }
    }
}
