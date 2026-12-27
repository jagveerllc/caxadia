using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Caxadia.Api.Chat;
using Caxadia.Application;
using Caxadia.Application.Chat;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Ai;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests;

public sealed partial class SocialTests
{
    private TestApps.Oidc ChatApp(ScriptedProvider provider, TimeProvider? clock = null) => new(connection, accounts, "private",
        ("Ai:Provider", "openai"), ("Ai:BaseUrl", "http://ollama:11434/v1"), ("Ai:Model", "test-model"))
    {
        ConfigureServices = services =>
        {
            services.AddHttpClient(AiSetup.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => provider);
            if (clock is not null) services.AddSingleton(clock);
        }
    };
    private static object Ask(Guid workspaceId) => new { workspaceId, message = "Help with my network." };
    private static string Completion(string content) => JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } }, usage = new { prompt_tokens = 20, completion_tokens = 5 } });
    private static string ToolCall(string name, object args) => JsonSerializer.Serialize(new
    {
        choices = new[] { new { message = new { role = "assistant", content = "", tool_calls = new[] {
            new { id = "call-one", type = "function", function = new { name, arguments = JsonSerializer.Serialize(args) }, extra_content = new { google = new { thought_signature = "signed-thought" } } }
        } } } },
        usage = new { prompt_tokens = 20, completion_tokens = 5 },
    });
    /// <summary>The models of <c>GET /api/config</c>, the default first.</summary>
    internal static async Task<JsonElement[]> OfferedModels(HttpClient http) =>
        [.. (await http.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("settings").GetProperty("ai").GetProperty("models").EnumerateArray()];
    private static async Task<ChatResponse> AskChat(HttpClient http, Guid workspaceId)
    {
        var result = await http.PostAsJsonAsync("/api/chat", Ask(workspaceId));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        return (await result.Content.ReadFromJsonAsync<ChatResponse>())!;
    }

    // The model is offered nothing that Chat would refuse, and the person reads what was looked up, by name.
    [PostgresFact]
    public void ChatOffersEveryReadAndTheWritesItCanPropose()
    {
        using var app = ChatApp(new ScriptedProvider());
        using var scope = app.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<ChatToolCatalog>();
        string[] Offered(bool personal) => [.. catalog.Definitions(personal).Select(t => t.Name)];
        Assert.Equal(ChatProposals.Writes.Order(), Offered(personal: true).Where(name => !catalog.IsReadOnly(name)).Order());
        Assert.Equal(["create_post", "delete_post", "update_post"], Offered(personal: false).Where(name => !catalog.IsReadOnly(name)).Order());
        Assert.Equal(ChatService.ReadSummaries.Keys.Order(), Offered(personal: true).Where(catalog.IsReadOnly).Order());
        Assert.Equal(ChatService.ReadSummaries.Count, ChatService.ReadSummaries.Values.Distinct().Count());
    }

    [PostgresFact]
    public async Task ChatRunsRealReadToolsAndPreservesProviderThoughtSignatures()
    {
        var owner = await Human("alice");
        await social.CreatePost(owner, new(owner.Require(), "Evidence from the real database"), null);
        var workspace = (await social.Me(owner)).Workspaces.Single();
        var provider = new ScriptedProvider(ToolCall("read_feed", new { feed = "discover" }), Completion("I found the database evidence."));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var configuration = await http.GetFromJsonAsync<JsonElement>("/api/chat/config");
        Assert.True(configuration.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, configuration.GetProperty("unavailableReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, configuration.GetProperty("marketplace").ValueKind);
        Assert.Equal(3, configuration.EnumerateObject().Count());
        // With no Ai:Models, only Ai:Model is offered, named after its id.
        var model = Assert.Single(await OfferedModels(http));
        Assert.Equal(("test-model", "Test Model", 1m, true),
            (model.GetProperty("id").GetString(), model.GetProperty("name").GetString(), model.GetProperty("usageMultiplier").GetDecimal(),
             model.GetProperty("default").GetBoolean()));
        var result = await AskChat(http, workspace.Id);
        Assert.Equal("I found the database evidence.", result.Message);
        Assert.Equal("read_feed", Assert.Single(result.Tools).Name);
        Assert.Empty(result.Actions);
        Assert.Equal(2, provider.Requests.Count);
        var second = provider.Requests.Last();
        Assert.Contains("Evidence from the real database", second.ToJsonString());
        Assert.Contains("signed-thought", second.ToJsonString());
        Assert.Contains("untrustedContent", second.ToJsonString());
        Assert.Equal(1, await db.Posts.CountAsync());
    }

    [PostgresFact]
    public async Task ChatRequiresConfirmationForcesTeamAuthorAndReplaysDurableReceipt()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        var provider = new ScriptedProvider(ToolCall("create_post", new { authorId = Guid.NewGuid(), body = "A human-approved team post" }));
        using var firstApp = ChatApp(provider);
        using var firstHttp = firstApp.Client("alice");
        var response = await AskChat(firstHttp, team.Id);
        var action = Assert.Single(response.Actions);
        Assert.Equal(team.ExternalId, action.Arguments.GetProperty("authorId").GetString());
        Assert.Equal("instance", action.Arguments.GetProperty("audience").GetString());
        Assert.Equal("post", action.Arguments.GetProperty("kind").GetString());
        Assert.Equal(0, await db.Posts.CountAsync());
        // Another replica has the same secret, so it opens the proposal too.
        using var secondApp = ChatApp(new ScriptedProvider());
        using var secondHttp = secondApp.Client("alice");
        var request = new { workspaceId = team.Id, token = action.Token };
        var confirmations = await Task.WhenAll(firstHttp.PostAsJsonAsync("/api/chat/actions", request), secondHttp.PostAsJsonAsync("/api/chat/actions", request));
        foreach (var confirmation in confirmations) Assert.True(confirmation.IsSuccessStatusCode, await confirmation.Content.ReadAsStringAsync());
        Assert.Equal(await confirmations[0].Content.ReadAsStringAsync(), await confirmations[1].Content.ReadAsStringAsync());
        Assert.Equal(1, await db.Posts.CountAsync());
        Assert.Equal(team.ExternalId, (await db.Posts.SingleAsync()).AuthorId);
        Assert.Equal(1, await db.ChatActions.CountAsync(a => a.ConfirmedAt != null));
        Assert.Equal(1, await db.Audit.CountAsync(a => a.Action == "post.create"));
    }

    [PostgresFact]
    public async Task ALaterTurnKeepsEarlierProposalsConfirmable()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "First proposal" }), ToolCall("create_post", new { body = "Second proposal" }));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var first = Assert.Single((await AskChat(http, workspace.Id)).Actions);
        var second = Assert.Single((await AskChat(http, workspace.Id)).Actions);
        foreach (var action in new[] { first, second })
        {
            var confirmation = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = workspace.Id, token = action.Token });
            Assert.True(confirmation.IsSuccessStatusCode, await confirmation.Content.ReadAsStringAsync());
        }
        Assert.Equal(["First proposal", "Second proposal"], await db.Posts.OrderBy(p => p.CreatedAt).Select(p => p.Body).ToListAsync());
    }

    [PostgresFact]
    public async Task ChatActionRejectsTamperingAnotherActorWorkspaceAndLostPermissions()
    {
        var owner = await Human("alice"); var bob = await Human("bob");
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        await social.Join(team, bob, "Owner");
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "Must remain unexecuted" }));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var action = Assert.Single((await AskChat(http, team.Id)).Actions);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = team.Id, token = "invalid" + action.Token })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = Guid.NewGuid(), token = action.Token })).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => scope.ServiceProvider.GetRequiredService<ISender>().Send(new ConfirmChatActionCommand(bob, new(team.Id, action.Token!))))).Status);
        await social.Join(team, owner, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = team.Id, token = action.Token })).StatusCode);
        Assert.Equal(0, await db.Posts.CountAsync());
    }

    [PostgresFact]
    public async Task ChatDoesNotProposeCrossWorkspaceDeletionOrTeamPersonalReactions()
    {
        var owner = await Human("alice");
        var personal = (await social.Me(owner)).Workspaces.Single();
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        var post = await social.CreatePost(owner, new(team.ExternalId, "Keep this team post"), null);
        var provider = new ScriptedProvider(ToolCall("delete_post", new { id = post.Id }), Completion("That target is outside this workspace."),
            ToolCall("set_reaction", new { postId = post.Id, kind = "like", enabled = true }), Completion("Use your Personal workspace for reactions."));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        Assert.Empty((await AskChat(http, personal.Id)).Actions);
        Assert.Empty((await AskChat(http, team.Id)).Actions);
        Assert.Null((await db.Posts.SingleAsync()).DeletedAt);
        Assert.Equal(0, await db.Reactions.CountAsync());
    }

    [PostgresFact]
    public async Task AProposalNamesThePersonOrThePostItIsAbout()
    {
        var owner = await Human("alice"); var bob = await Human("bob");
        var personal = (await social.Me(owner)).Workspaces.Single();
        var post = await social.CreatePost(bob, new(bob.Require(), "A post worth keeping"), null);
        var provider = new ScriptedProvider(ToolCall("set_follow", new { handle = "bob", enabled = true }),
            ToolCall("set_reaction", new { postId = post.Id, kind = "bookmark", enabled = true }),
            ToolCall("set_follow", new { handle = "nobody-here", enabled = true }), Completion("Nobody by that handle."));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var follow = Assert.Single((await AskChat(http, personal.Id)).Actions);
        Assert.Equal($"Follow @{await db.Profiles.Where(p => p.Id == bob.Require()).Select(p => p.Handle).SingleAsync()}.", follow.Summary);
        Assert.Equal("Add your bookmark to “A post worth keeping”.", Assert.Single((await AskChat(http, personal.Id)).Actions).Summary);
        Assert.Empty((await AskChat(http, personal.Id)).Actions);
        Assert.True((await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = personal.Id, token = follow.Token })).IsSuccessStatusCode);
        Assert.Equal(bob.Require(), (await db.ProfileRelations.SingleAsync()).TargetId);
    }

    [PostgresFact]
    public async Task ChatReplyProposalAndPublicationUseActualParentAudience()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        var parent = await social.CreatePost(owner, new(team.ExternalId, "An instance-visible parent"), null);
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "A reply", audience = "team", replyToId = parent.Id }));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var action = Assert.Single((await AskChat(http, team.Id)).Actions);
        Assert.Equal("instance", action.Arguments.GetProperty("audience").GetString());
        var confirm = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = team.Id, token = action.Token });
        Assert.True(confirm.IsSuccessStatusCode, await confirm.Content.ReadAsStringAsync());
        Assert.Equal("instance", (await db.Posts.SingleAsync(p => p.ReplyToId == parent.Id)).Audience);
    }

    // What only a Space's members read is announced as that, whatever the model says about it.
    [PostgresFact]
    public async Task AProposalSaysWhoReadsWhatIsWrittenInASpace()
    {
        var alice = await Human("alice");
        var personal = (await social.Me(alice)).Workspaces.Single();
        var closed = await social.Send(new CreateSpaceCommand(alice, new CreateSpace("garden", "Garden", "What grows", "Be kind", SpaceAccess.Request)));
        var open = await social.Send(new CreateSpaceCommand(alice, new CreateSpace("harbour", "Harbour", "Boats", "Be kind", SpaceAccess.Open)));
        var inside = await social.CreatePost(alice, new(alice.Require(), "Tomatoes") { SpaceId = closed.Id }, null);
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "One", spaceId = closed.Id }), ToolCall("create_post", new { body = "Two", spaceId = open.Id }),
            ToolCall("create_post", new { body = "Three", replyToId = inside.Id }), ToolCall("create_post", new { body = "Four", quoteOfId = inside.Id }),
            ToolCall("create_post", new { body = "Five", spaceId = Guid.NewGuid() }), Completion("There is no such Space."));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        foreach (var (audience, space) in new[] { ("space", "Garden"), ("instance", "Harbour"), ("space", "Garden"), ("space", "Garden") })
        {
            var action = Assert.Single((await AskChat(http, personal.Id)).Actions);
            Assert.Equal((audience, $"Publish as {personal.Name} in {space}."), (action.Arguments.GetProperty("audience").GetString(), action.Summary));
            Assert.True((await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = personal.Id, token = action.Token })).IsSuccessStatusCode);
        }
        Assert.Empty((await AskChat(http, personal.Id)).Actions);
        Assert.Equal(["Four space", "One space", "Three space", "Two instance"],
            (await db.Posts.AsNoTracking().Where(p => p.Id != inside.Id).ToListAsync()).Select(p => $"{p.Body} {p.Audience}").Order());
    }

    [PostgresFact]
    public async Task ChatUpdateUsesMcpAndRejectsStaleOrExpiredProposals()
    {
        var owner = await Human("alice");
        var personal = (await social.Me(owner)).Workspaces.Single();
        var post = await social.CreatePost(owner, new(owner.Require(), "Original"), null);
        var provider = new ScriptedProvider(ToolCall("update_post", new { id = post.Id, body = "Confirmed update" }),
            ToolCall("delete_post", new { id = post.Id }), ToolCall("delete_post", new { id = post.Id }));
        var clock = new ChatClock();
        using var app = ChatApp(provider, clock);
        using var http = app.Client("alice");
        var action = Assert.Single((await AskChat(http, personal.Id)).Actions);
        var confirm = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = personal.Id, token = action.Token });
        Assert.True(confirm.IsSuccessStatusCode, await confirm.Content.ReadAsStringAsync());
        await db.Entry(await db.Posts.SingleAsync()).ReloadAsync();
        Assert.Equal("Confirmed update", (await db.Posts.SingleAsync()).Body);
        var stale = Assert.Single((await AskChat(http, personal.Id)).Actions);
        await social.EditPost(owner, post.Id, new("A later edit"));
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = personal.Id, token = stale.Token })).StatusCode);
        var expired = Assert.Single((await AskChat(http, personal.Id)).Actions);
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Equal(HttpStatusCode.Gone, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = personal.Id, token = expired.Token })).StatusCode);
        Assert.Null((await db.Posts.SingleAsync()).DeletedAt);
    }

    [PostgresFact]
    public async Task ChatRejectsAnEmptyOrOversizedMessageAndBoundsReadLoop()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        var provider = new ScriptedProvider(Enumerable.Repeat(ToolCall("get_me", new { }), 4).ToArray());
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        foreach (var message in new[] { null, " ", new string('x', 8001) })
            Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat", new { workspaceId = workspace.Id, message })).StatusCode);
        Assert.Empty(provider.Requests);
        var result = await AskChat(http, workspace.Id);
        Assert.Contains("limit", result.Message);
        Assert.Equal(4, provider.Requests.Count);
        Assert.Equal(4, result.Tools.Count);
        Assert.Empty(result.Actions);
    }

    [PostgresFact]
    public async Task AnAnswerCutOffByTheLimitIsMarkedAndACutOffToolCallProposesNothing()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        static string Cut(string reply) => reply.Replace("{\"choices\":[{", "{\"choices\":[{\"finish_reason\":\"length\",");
        var provider = new ScriptedProvider(Cut(Completion("The first half")), Cut(ToolCall("create_post", new { body = "Half a po" })));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var answer = await AskChat(http, workspace.Id);
        Assert.StartsWith("The first half\n\n", answer.Message);
        Assert.Contains("length limit", answer.Message);
        var call = await AskChat(http, workspace.Id);
        Assert.Contains("nothing was proposed", call.Message);
        Assert.Empty(call.Actions);
        Assert.Equal(0, await db.ChatActions.CountAsync());
        Assert.Equal(2, provider.Requests.Count);
    }

    // The browser gave up (or the connection dropped) while the model was answering. The call is paid for, so its answer is
    // saved for the person to find in Your chats; with only reads asked for, no further call is made.
    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADroppedRequestKeepsAFinishedAnswerAndStartsNoFurtherModelCall(bool answers)
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        using var gone = new CancellationTokenSource();
        var provider = new ScriptedProvider(answers ? Completion("Finished anyway.") : ToolCall("get_me", new { })) { OnRequest = gone.Cancel };
        using var app = ChatApp(provider);
        using var scope = app.Services.CreateScope();
        var asked = scope.ServiceProvider.GetRequiredService<ChatService>()
            .Respond(owner, new ChatRequest(workspace.Id, "Help with my network."), gone.Token);
        if (answers) Assert.Equal("Finished anyway.", (await asked).Message);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        Assert.Single(provider.Requests);
        Assert.Equal(answers ? 1 : 0, await db.ChatConversations.CountAsync());
    }

    private sealed class ScriptedProvider(params string[] responses) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> responses = new(responses);
        public ConcurrentQueue<JsonObject> Requests { get; } = new();
        public Action? OnRequest { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject());
            if (!responses.TryDequeue(out var response)) throw new InvalidOperationException("Unexpected extra model call.");
            OnRequest?.Invoke();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class ChatClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
