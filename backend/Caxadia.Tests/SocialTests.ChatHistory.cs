using System.Net.Http.Json;
using System.Net;
using Caxadia.Api.Chat;
using Caxadia.Application.Chat;
using Caxadia.Application;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests;

// Saved Chat conversations (docs/chat.md, "Saved conversations").
public sealed partial class SocialTests
{
    private static async Task<T> Read<T>(HttpClient http, string path)
    {
        var response = await http.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    [PostgresFact]
    public async Task ChatSavesEachTurnAndReopensItsProposalsConfirmable()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        var provider = new ScriptedProvider(ToolCall("read_feed", new { feed = "discover" }), Completion("Your feed is quiet."),
            ToolCall("create_post", new { body = "A saved proposal" }));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var first = await AskChat(http, workspace.Id);
        Assert.NotEqual(Guid.Empty, first.ConversationId);
        var follow = await http.PostAsJsonAsync("/api/chat", new { workspaceId = workspace.Id, conversationId = first.ConversationId, message = "Post something\nfor me." });
        Assert.True(follow.IsSuccessStatusCode, await follow.Content.ReadAsStringAsync());
        var second = (await follow.Content.ReadFromJsonAsync<ChatResponse>())!;
        Assert.Equal(first.ConversationId, second.ConversationId);
        var proposal = Assert.Single(second.Actions);

        // A reload: the list, then the conversation, with a fresh token for the proposal still waiting.
        var page = await Read<ChatConversationPage>(http, $"/api/chat/conversations?workspaceId={workspace.Id}");
        var summary = Assert.Single(page.Items);
        Assert.Equal((first.ConversationId, "Help with my network.", 4), (summary.Id, summary.Title, summary.MessageCount));
        Assert.Null(page.NextCursor);
        var path = $"/api/chat/conversations/{first.ConversationId}?workspaceId={workspace.Id}";
        var saved = await Read<ChatConversationDto>(http, path);
        Assert.Equal(["user", "assistant", "user", "assistant"], saved.Messages.Select(m => m.Role));
        Assert.Equal(["Help with my network.", "Your feed is quiet.", "Post something\nfor me."], saved.Messages.Take(3).Select(m => m.Content));
        Assert.Equal("read_feed", Assert.Single(saved.Messages[1].Tools).Name);
        Assert.Equal(("test-model", null), (saved.Messages[1].Model, saved.Messages[0].Model));
        var reloaded = Assert.Single(saved.Messages[3].Actions);
        Assert.Equal((proposal.Id, "pending", "A saved proposal"), (reloaded.Id, reloaded.State, reloaded.Arguments.GetProperty("body").GetString()));
        Assert.NotNull(reloaded.Token);
        Assert.NotEqual(proposal.Token, reloaded.Token);

        // The reloaded token confirms it; the original one replays the receipt; dismissing it now changes nothing.
        var confirmed = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = workspace.Id, token = reloaded.Token });
        Assert.True(confirmed.IsSuccessStatusCode, await confirmed.Content.ReadAsStringAsync());
        Assert.True((await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = workspace.Id, token = proposal.Token })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/chat/actions/dismiss", new { workspaceId = workspace.Id, token = proposal.Token })).StatusCode);
        Assert.Equal("A saved proposal", (await db.Posts.SingleAsync()).Body);

        // It shows as done.
        saved = await Read<ChatConversationDto>(http, path);
        Assert.Equal(4, saved.Messages.Count);
        var done = Assert.Single(saved.Messages[3].Actions);
        Assert.Equal(("done", null), (done.State, done.Token));
    }

    [PostgresFact]
    public async Task AFollowUpReachesTheModelWithWhatWasSaidAndWhatBecameOfTheProposals()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "A first draft" }), Completion("Shorter, then."), Completion("Last words."));
        using var app = ChatApp(provider);
        using var http = app.Client("alice");
        var turn = await AskChat(http, workspace.Id);
        var proposal = Assert.Single(turn.Actions);
        await http.PostAsJsonAsync("/api/chat/actions/dismiss", new { workspaceId = workspace.Id, token = proposal.Token });
        Task<HttpResponseMessage> Continue(string message) =>
            http.PostAsJsonAsync("/api/chat", new { workspaceId = workspace.Id, conversationId = turn.ConversationId, message });
        Assert.True((await Continue("Make it shorter")).IsSuccessStatusCode);
        var messages = provider.Requests.Last()["messages"]!.AsArray().Skip(1).Select(m => (Role: m!["role"]!.GetValue<string>(), Content: m["content"]!.GetValue<string>())).ToList();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => m.Role));
        Assert.Equal(("Help with my network.", "Make it shorter"), (messages[0].Content, messages[2].Content));
        Assert.Contains("A first draft", messages[1].Content);
        Assert.Contains("dismissed", messages[1].Content);
        Assert.DoesNotContain(proposal.Token!, provider.Requests.Last().ToJsonString());

        // A long chat sends its end: at most 20 messages and 40,000 characters, each cut to 8,000.
        for (var i = 5; i <= 30; i++)
            db.ChatConversationMessages.Add(new ChatConversationMessage { ConversationId = turn.ConversationId, Sequence = i, Role = i % 2 == 1 ? "user" : "assistant", Content = new string((char)('a' + i % 26), 9000) });
        await db.SaveChangesAsync();
        await db.ChatConversations.ExecuteUpdateAsync(s => s.SetProperty(c => c.MessageCount, 30));
        Assert.True((await Continue("And now?")).IsSuccessStatusCode);
        messages = provider.Requests.Last()["messages"]!.AsArray().Skip(1).Select(m => (Role: m!["role"]!.GetValue<string>(), Content: m["content"]!.GetValue<string>())).ToList();
        Assert.InRange(messages.Count, 4, 6);
        Assert.InRange(messages.SkipLast(1).Sum(m => m.Content.Length), 24000, 40000);
        Assert.EndsWith("[Shortened]", messages[^2].Content);
        Assert.Equal("And now?", messages[^1].Content);
    }

    [PostgresFact]
    public async Task ConfirmAndDismissAgreeOnOneSavedOutcome()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        using var app = ChatApp(new ScriptedProvider(ToolCall("create_post", new { body = "One proposal" })));
        using var http = app.Client("alice");
        var turn = await AskChat(http, workspace.Id);
        var request = new { workspaceId = workspace.Id, token = Assert.Single(turn.Actions).Token };
        var results = await Task.WhenAll(http.PostAsJsonAsync("/api/chat/actions", request),
            http.PostAsJsonAsync("/api/chat/actions/dismiss", request));
        Assert.Equal(HttpStatusCode.NoContent, results[1].StatusCode);
        var saved = await Read<ChatConversationDto>(http, $"/api/chat/conversations/{turn.ConversationId}?workspaceId={workspace.Id}");
        var proposal = Assert.Single(saved.Messages[1].Actions);
        Assert.Null(proposal.Token);
        if (results[0].IsSuccessStatusCode)
        {
            Assert.Equal("done", proposal.State);
            Assert.Equal(1, await db.Posts.CountAsync());
        }
        else
        {
            Assert.Equal(HttpStatusCode.BadRequest, results[0].StatusCode);
            Assert.Equal("dismissed", proposal.State);
            Assert.False(await db.ChatActions.AnyAsync());
            Assert.False(await db.Posts.AnyAsync());
        }
    }

    [PostgresFact]
    public async Task ConfirmAndDeleteLeaveNoOrphanedProposal()
    {
        var owner = await Human("alice");
        var workspace = (await social.Me(owner)).Workspaces.Single();
        using var app = ChatApp(new ScriptedProvider(ToolCall("create_post", new { body = "One proposal" })));
        using var http = app.Client("alice");
        var turn = await AskChat(http, workspace.Id);
        var request = new { workspaceId = workspace.Id, token = Assert.Single(turn.Actions).Token };
        var results = await Task.WhenAll(http.PostAsJsonAsync("/api/chat/actions", request),
            http.DeleteAsync($"/api/chat/conversations/{turn.ConversationId}"));
        Assert.Equal(HttpStatusCode.NoContent, results[1].StatusCode);
        Assert.True(results[0].IsSuccessStatusCode || results[0].StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal(results[0].IsSuccessStatusCode ? 1 : 0, await db.Posts.CountAsync());
        Assert.False(await db.ChatActions.AnyAsync());
        Assert.False(await db.ChatConversations.AnyAsync());
        Assert.False(await db.ChatConversationMessages.AnyAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat/actions", request)).StatusCode);
    }

    [PostgresFact]
    public async Task TeamChatReturnsOnlyToItsAuthorOnRejoinAndPersonalChatIsUnaffected()
    {
        var manager = await Human("manager");
        var member = await Human("alice");
        var personal = (await social.Me(member)).Workspaces.Single();
        var team = await social.CreateWorkspace(manager, new("Editorial", "editorial"));
        await social.Join(team, member, "Member");
        using var app = ChatApp(new ScriptedProvider(Completion("Personal notes"), ToolCall("create_post", new { body = "Team notes" })));
        using var http = app.Client("alice");
        var mine = await AskChat(http, personal.Id);
        var shared = await AskChat(http, team.Id);
        var teamPath = $"/api/chat/conversations/{shared.ConversationId}";
        var teamList = $"/api/chat/conversations?workspaceId={team.Id}";
        var teamDetail = $"{teamPath}?workspaceId={team.Id}";
        var personalDetail = $"/api/chat/conversations/{mine.ConversationId}?workspaceId={personal.Id}";
        var proposal = new { workspaceId = team.Id, token = Assert.Single(shared.Actions).Token };

        await social.Leave(team, member);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(teamList)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(teamDetail)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync(teamPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/chat/actions/dismiss", proposal)).StatusCode);
        Assert.Equal("Personal notes", (await Read<ChatConversationDto>(http, personalDetail)).Messages[1].Content);

        await social.Join(team, member, "Viewer");
        Assert.Equal(shared.ConversationId, Assert.Single((await Read<ChatConversationPage>(http, teamList)).Items).Id);
        var restored = await Read<ChatConversationDto>(http, teamDetail);
        Assert.Equal("Team notes", Assert.Single(restored.Messages[1].Actions).Arguments.GetProperty("body").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/api/chat/actions", proposal)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{teamPath}?workspaceId={personal.Id}")).StatusCode);

        // Even the team owner cannot see or delete a member's private history.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            Assert.Empty((await sender.Send(new ListChatConversationsQuery(manager, team.Id))).Items);
            Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => sender.Send(new GetChatConversationQuery(manager, team.Id, shared.ConversationId)))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => sender.Send(new DeleteChatConversationCommand(manager, shared.ConversationId)))).Status);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(teamPath)).StatusCode);
        Assert.Empty((await Read<ChatConversationPage>(http, teamList)).Items);
        Assert.Equal("Personal notes", (await Read<ChatConversationDto>(http, personalDetail)).Messages[1].Content);
    }

    [PostgresFact]
    public async Task SavedChatsAreTheirOwnersPerWorkspaceAndGoWithTheirProposals()
    {
        var owner = await Human("alice"); var bob = await Human("bob");
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        await social.Join(team, bob, "Member");
        var personal = (await social.Me(owner)).Workspaces.Single(w => w.Kind == "Personal");
        var clock = new ChatClock();
        var provider = new ScriptedProvider(ToolCall("create_post", new { body = "Left waiting" }), ToolCall("create_post", new { body = "Dismissed" }));
        using var app = ChatApp(provider, clock);
        using var http = app.Client("alice");
        var waiting = await AskChat(http, team.Id);
        clock.Now = clock.Now.AddSeconds(1);
        var dismissed = await AskChat(http, team.Id);
        Assert.NotEqual(waiting.ConversationId, dismissed.ConversationId);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsJsonAsync("/api/chat/actions/dismiss", new { workspaceId = team.Id, token = dismissed.Actions[0].Token })).StatusCode);
        // A second tab still has a valid proof within five minutes. Dismissal must invalidate it immediately.
        Assert.False(await db.ChatActions.AnyAsync(a => a.Id == dismissed.Actions[0].Id));
        var stale = await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = team.Id, token = dismissed.Actions[0].Token });
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.False(await db.Posts.AnyAsync());
        clock.Now = clock.Now.AddMinutes(6);

        // Newest first, a page at a time, and only in the workspace they were had in.
        var list = $"/api/chat/conversations?workspaceId={team.Id}";
        var page = await Read<ChatConversationPage>(http, list + "&limit=1");
        Assert.Equal(dismissed.ConversationId, Assert.Single(page.Items).Id);
        var rest = await Read<ChatConversationPage>(http, list + $"&limit=1&cursor={Uri.EscapeDataString(page.NextCursor!)}");
        Assert.Equal((waiting.ConversationId, null), (Assert.Single(rest.Items).Id, rest.NextCursor));
        Assert.Empty((await Read<ChatConversationPage>(http, $"/api/chat/conversations?workspaceId={personal.Id}")).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/chat/conversations/{waiting.ConversationId}?workspaceId={personal.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(list + "&cursor=nonsense")).StatusCode);

        // An expired proposal has no token; a dismissed one stays dismissed.
        var expired = Assert.Single((await Read<ChatConversationDto>(http, $"/api/chat/conversations/{waiting.ConversationId}?workspaceId={team.Id}")).Messages[1].Actions);
        Assert.Equal(("expired", null), (expired.State, expired.Token));
        var gone = Assert.Single((await Read<ChatConversationDto>(http, $"/api/chat/conversations/{dismissed.ConversationId}?workspaceId={team.Id}")).Messages[1].Actions);
        Assert.Equal("dismissed", gone.State);

        // Bob's chat in the same team is his: not listed, not readable, not continued, not deleted.
        var his = new ChatConversation { ProfileId = bob.Require(), WorkspaceId = team.Id, Title = "Bob's own" };
        db.ChatConversations.Add(his);
        await db.SaveChangesAsync();
        Assert.Equal(2, (await Read<ChatConversationPage>(http, list)).Items.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/chat/conversations/{his.Id}?workspaceId={team.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/api/chat", new { workspaceId = team.Id, conversationId = his.Id, message = "Hi" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync($"/api/chat/conversations/{his.Id}")).StatusCode);

        // A full conversation asks for a new chat before any model call.
        await db.ChatConversations.Where(c => c.Id == waiting.ConversationId).ExecuteUpdateAsync(s => s.SetProperty(c => c.MessageCount, ChatConversation.MaxMessages - 1));
        var full = await http.PostAsJsonAsync("/api/chat", new { workspaceId = team.Id, conversationId = waiting.ConversationId, message = "More" });
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal(2, provider.Requests.Count);

        // Another tab may have filled it between the preflight and the save.
        var saved = new ChatConversations(db, clock);
        ChatTurn turn = new("More", "Answer", null, [], []);
        Assert.Equal(409, (await Assert.ThrowsAsync<RuleException>(() => saved.SaveTurn(owner, team.Id, waiting.ConversationId, turn))).Status);

        // Deleting one takes its messages and proposals, so its tokens stop working.
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"/api/chat/conversations/{dismissed.ConversationId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/api/chat/conversations/{dismissed.ConversationId}?workspaceId={team.Id}")).StatusCode);
        Assert.False(await db.ChatConversationMessages.AnyAsync(m => m.ConversationId == dismissed.ConversationId));
        Assert.False(await db.ChatActions.AnyAsync(a => a.Id == dismissed.Actions[0].Id));
        Assert.True(await db.ChatActions.AnyAsync(a => a.Id == waiting.Actions[0].Id));
        clock.Now = clock.Now.AddMinutes(-6);   // the token itself hasn't expired: its proposal is gone
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("/api/chat/actions", new { workspaceId = team.Id, token = dismissed.Actions[0].Token })).StatusCode);
        Assert.Equal(new HashSet<Guid> { waiting.ConversationId, his.Id }, (await db.ChatConversations.Select(c => c.Id).ToListAsync()).ToHashSet());
    }

    [PostgresFact]
    public async Task SavedConversationLimitSpansWorkspacesAndIsCheckedBeforeTheModelAndOnSave()
    {
        var owner = await Human("alice");
        var team = await social.CreateWorkspace(owner, new("Editorial", "editorial"));
        var personal = (await social.Me(owner)).Workspaces.Single(w => w.Kind == "Personal");
        db.ChatConversations.AddRange(Enumerable.Range(0, ChatConversation.MaxPerPerson).Select(i =>
            new ChatConversation { ProfileId = owner.Require(), WorkspaceId = personal.Id, Title = $"Chat {i}" }));
        await db.SaveChangesAsync();
        var provider = new ScriptedProvider();
        var clock = new ChatClock();
        using var app = ChatApp(provider, clock);
        using var http = app.Client("alice");
        var full = await http.PostAsJsonAsync("/api/chat", new { workspaceId = team.Id, message = "More" });
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Empty(provider.Requests);
        var saved = new ChatConversations(db, clock);
        ChatTurn turn = new("More", "Answer", null, [], []);
        Assert.Equal(409, (await Assert.ThrowsAsync<RuleException>(() => saved.SaveTurn(owner, team.Id, null, turn))).Status);
    }
}
