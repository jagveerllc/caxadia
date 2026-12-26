using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// INotifier's fan-out and self-exclusion, and the notification list, the count of new ones and the read marks with their
// read-time filtering.
public sealed class NotificationTests : SocialTest
{
    private async Task<(string Kind, string Actor, string Addressee, Guid? Workspace)[]> Received(Actor actor) =>
        (await social.Notifications(actor)).Select(n => (n.Kind, n.Actor.Handle!, n.AddresseeId, n.WorkspaceId)).ToArray();

    [PostgresFact]
    public async Task TeamNotificationsFanOutToEveryHumanMemberButTheActor()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var teamPost = await Post(owner, t.ProfileId, "From the team");
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "From the agent");
        var research = t.Workspace.Id;

        // An outsider likes the team's post: every human member gets a row; the team profile and the agent get none.
        await social.React(carol, teamPost.Id, "like", true);
        foreach (var member in new[] { owner, bob, viewer })
            Assert.Equal([("like", "carol", t.ProfileId, (Guid?)research)], await Received(member));
        Assert.False(await db.Notifications.AnyAsync(n => n.RecipientId == t.ProfileId));
        Assert.Empty(await social.Notifications(t.Agent));

        // A reaction to an agent's post reaches the agent and the team's humans.
        await social.React(carol, agentPost.Id, "repost", true);
        Assert.Equal([("repost", "carol", t.AgentProfile.Id, (Guid?)research)], await Received(t.Agent));
        Assert.Contains(("repost", "carol", t.AgentProfile.Id, (Guid?)research), await Received(bob));

        // A member's own action never notifies that member; the rest of the team still hears about it.
        await social.React(bob, teamPost.Id, "like", true);
        Assert.DoesNotContain(await Received(bob), n => n.Actor == "bob");
        Assert.Contains(("like", "bob", t.ProfileId, (Guid?)research), await Received(owner));
        // Following the team fans out too.
        await Follow(carol, t.ProfileId);
        Assert.Contains(("follow", "carol", t.ProfileId, (Guid?)research), await Received(viewer));
        Assert.Equal(3, await social.NewCount(viewer));   // two likes of one post, a repost and a follow

        // Leaving the team ends access to its notifications on the next request.
        await social.Leave(t.Workspace, viewer);
        Assert.Empty(await social.Notifications(viewer));
        Assert.Equal(0, await social.NewCount(viewer));
    }

    [PostgresFact]
    public async Task PostNotificationsShowTheProfileThePostWasPublishedAs()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var byCarol = await Post(carol, "Carol's post");

        // Bob replies, quotes and mentions as the team: Carol sees the team, never Bob.
        await Post(bob, t.ProfileId, "A reply from the team", replyToId: byCarol.Id);
        await Post(bob, t.ProfileId, "A quote from the team", quoteOfId: byCarol.Id);
        await Post(bob, t.ProfileId, "Thanks @carol");
        Assert.Equal(["mention", "quote", "reply"], (await Received(carol)).Select(n => n.Kind).Order());
        Assert.All(await Received(carol), n => Assert.Equal(("research", carol.Require(), (Guid?)null), (n.Actor, n.Addressee, n.Workspace)));
        Assert.False(await db.Notifications.AnyAsync(n => n.ActorId == bob.Require()));
        // The agent publishes as itself; it is shown as the agent.
        await Post(t.Agent, t.AgentProfile.Id, "Agent reply", replyToId: byCarol.Id);
        Assert.Contains(await Received(carol), n => n.Kind == "reply" && n.Actor == "research-bot");

        // The team replying to its own post notifies nobody: neither the team's members nor the acting member.
        var teamPost = await Post(owner, t.ProfileId, "Team post");
        await Post(bob, t.ProfileId, "Team reply to itself", replyToId: teamPost.Id);
        Assert.Empty(await social.Notifications(owner));
        Assert.Empty(await social.Notifications(viewer));
        // A member replying as themselves to the team's post notifies the other members, not themselves.
        await Post(bob, bob.Require(), "Bob's own reply", replyToId: teamPost.Id);
        Assert.Equal([("reply", "bob", t.ProfileId, (Guid?)t.Workspace.Id)], await Received(owner));
        Assert.DoesNotContain(await Received(bob), n => n.Kind == "reply");
    }

    [PostgresFact]
    public async Task ListPagesNewestFirstAndCountsWhatIsNew()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var posts = new List<PostDto>();
        for (var i = 0; i < 35; i++) posts.Add(await Post(alice, $"Post {i}"));
        foreach (var post in posts) await social.React(bob, post.Id, "like", true);

        var first = await social.NotificationPage(alice);
        Assert.Equal(30, first.Items.Count);
        Assert.Equal(posts[34].Id, first.Items[0].PostId);
        var second = await social.NotificationPage(alice, first.NextCursor);
        Assert.Equal(5, second.Items.Count);
        Assert.Null(second.NextCursor);
        Assert.Equal(posts.Select(p => (Guid?)p.Id).Reverse(), first.Items.Concat(second.Items).Select(n => n.PostId));
        Assert.Equal(35, (await social.NotificationPage(alice, limit: 100)).Items.Count);
        foreach (var limit in new[] { 0, 101 }) Assert.Equal(400, await Status(() => social.NotificationPage(alice, limit: limit)));
        Assert.Equal(400, await Status(() => social.NotificationPage(alice, "12:not-a-guid")));

        Assert.Equal(35, await social.NewCount(alice));
        await social.Send(new MarkNotificationsReadCommand(alice, [first.Items[0].Id, first.Items[2].Id]));
        Assert.Equal(33, await social.NewCount(alice));
        Assert.Equal([true, false, true], (await social.NotificationPage(alice, limit: 3)).Items.Select(n => n.ReadAt is not null));
        // Someone else's notification, or one that doesn't exist, marks nothing.
        await social.Send(new MarkNotificationsReadCommand(bob, [first.Items[1].Id]));
        await social.Send(new MarkNotificationsReadCommand(alice, [Guid.NewGuid()]));
        await social.Send(new MarkNotificationsReadCommand(alice, []));
        Assert.Equal(33, await social.NewCount(alice));
        Assert.Equal(400, await Status(() => social.Send(new MarkNotificationsReadCommand(alice, Enumerable.Repeat(Guid.NewGuid(), 101).ToList()))));
        await social.Send(new MarkNotificationsReadCommand(alice));
        Assert.Equal(0, await social.NewCount(alice));
        Assert.Equal(401, await Status(() => social.NewCount(Actor.Anonymous)));
    }

    [PostgresFact]
    public async Task OpeningTheListStartsTheCountOverAndLeavesItUnread()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var post = await Post(owner, "Owner's post");
        await social.React(bob, post.Id, "like", true);
        await Follow(carol, owner.Require());
        Assert.Equal(2, await social.NewCount(owner));

        await social.Send(new SeeNotificationsCommand(owner));
        Assert.Equal(0, await social.NewCount(owner));
        Assert.All(await social.Notifications(owner), n => Assert.Null(n.ReadAt));
        // What comes later is new, also when it joins a group that was seen.
        await social.React(carol, post.Id, "like", true);
        Assert.Equal(1, await social.NewCount(owner));

        // Only a person has a bar that counts; an agent asks for what is unread.
        Assert.Equal(403, await Status(() => social.Send(new SeeNotificationsCommand(t.Agent))));
        Assert.Equal(401, await Status(() => social.Send(new SeeNotificationsCommand(Actor.Anonymous))));
    }

    [PostgresFact]
    public async Task ANotificationSaysWhatHappenedAndWhereItLeads()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer");
        var carol = await Person("carol"); var dave = await Person("dave"); var erin = await Person("erin");
        var t = await Research(owner, bob, viewer);
        async Task<(string Text, string? Quote, string? Place, string? Url)> Newest(Actor actor)
        {
            var item = (await social.Notifications(actor))[0];
            Assert.Equal(item.Actor.Name, item.By);
            return (item.Text, item.Quote, item.Place, item.Url);
        }
        string Name(Actor actor) => db.Profiles.Where(p => p.Id == actor.Require()).Select(p => p.Name!).Single();
        var (team, agent) = (t.Workspace.Name, t.AgentProfile.Name);

        // To a person: what they wrote, or who follows them.
        var post = await Post(owner, "Owner's post");
        await social.React(bob, post.Id, "like", true);
        Assert.Equal(($"{Name(bob)} liked your post.", "Owner's post", null, $"/posts/{post.Id}"), await Newest(owner));
        await social.React(carol, post.Id, "like", true);
        Assert.Equal($"{Name(carol)} and {Name(bob)} liked your post.", (await Newest(owner)).Text);
        await social.React(dave, post.Id, "like", true);
        Assert.Equal($"{Name(dave)}, {Name(carol)} and {Name(bob)} liked your post.", (await Newest(owner)).Text);
        await social.React(erin, post.Id, "like", true);
        Assert.Equal($"{Name(erin)}, {Name(dave)} and 2 others liked your post.", (await Newest(owner)).Text);
        await Follow(carol, owner.Require());
        Assert.Equal(($"{Name(carol)} started following you.", null, null, "/u/carol"), await Newest(owner));
        await Follow(dave, owner.Require());
        Assert.Equal(($"{Name(dave)} and {Name(carol)} started following you.", null, null, "/u/owner/followers"), await Newest(owner));
        var reply = await Post(carol, carol.Require(), "Good point", replyToId: post.Id);
        Assert.Equal(($"{Name(carol)} replied to your post.", "Good point", null, $"/posts/{reply.Id}"), await Newest(owner));
        var mention = await Post(carol, new string('a', 400) + " @owner");
        var mentioned = await Newest(owner);
        Assert.Equal(($"{Name(carol)} mentioned you.", null, $"/posts/{mention.Id}"), (mentioned.Text, mentioned.Place, mentioned.Url));
        Assert.InRange(mentioned.Quote!.Length, 200, 281);

        // To a team or its agent: whose post it is, and for the agent the team it belongs to.
        var teamPost = await Post(owner, t.ProfileId, "From the team");
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "From the agent");
        await social.React(carol, teamPost.Id, "repost", true);
        Assert.Equal(($"{Name(carol)} reposted {team}’s post.", "From the team", null, $"/posts/{teamPost.Id}"), await Newest(viewer));
        var quote = await Post(carol, carol.Require(), "Look at this", quoteOfId: agentPost.Id);
        Assert.Equal(($"{Name(carol)} quoted {agent}’s post.", "Look at this", team, $"/posts/{quote.Id}"), await Newest(viewer));
        Assert.Equal(($"{Name(carol)} quoted your post.", "Look at this", team, $"/posts/{quote.Id}"), await Newest(t.Agent));
        await Follow(erin, t.ProfileId);
        Assert.Equal(($"{Name(erin)} started following {team}.", null, null, "/u/erin"), await Newest(viewer));

        // In a team's own conversation the page says which team.
        var plan = await social.CreatePost(owner, new CreatePost(owner.Require(), "Plan", Audience: "team") { TeamId = t.Workspace.Id }, null);
        await Post(bob, bob.Require(), "First", replyToId: plan.Id);
        var second = await Post(owner, owner.Require(), "Second", replyToId: plan.Id);
        Assert.Equal(($"{Name(owner)} replied in a conversation.", "Second", team, $"/posts/{second.Id}"), await Newest(bob));
    }

    [PostgresFact]
    public async Task DeliveryIsRecheckedAtReadTime()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave");
        var post = await Post(alice, "Alice's post");
        var deletedLater = await Post(alice, "Deleted later");
        await social.React(bob, post.Id, "like", true);
        await social.React(carol, post.Id, "like", true);
        await social.React(dave, deletedLater.Id, "like", true);
        Assert.Equal(2, await social.NewCount(alice));

        await social.Send(new DeletePostCommand(alice, deletedLater.Id));
        await social.Relate(bob, alice.Require(), "block", true);   // blocked by the actor
        await social.Mute(alice, carol.Require());  // muted by the recipient
        Assert.Empty(await social.Notifications(alice));
        Assert.Equal(0, await social.NewCount(alice));
        var hiddenFromAlice = await db.Notifications.FirstAsync(n => n.RecipientId == alice.Require() && n.ActorId == bob.Require());
        await social.Send(new MarkNotificationsReadCommand(alice, [hiddenFromAlice.Id]));
        Assert.True(await db.Notifications.AnyAsync(n => n.Id == hiddenFromAlice.Id && n.ReadAt == null));
        await social.Mute(alice, carol.Require(), false);
        Assert.Equal([("like", "carol", alice.Require(), (Guid?)null)], await Received(alice));
    }

    [PostgresFact]
    public async Task AgentsReadTheirNotificationsAndNeedThePostScopeToMarkThem()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "Agent post");
        await social.React(carol, agentPost.Id, "like", true);
        var reader = (await social.AuthenticateAgent((await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Reader", ["read"]))).Token))!;
        var item = Assert.Single(await social.Notifications(reader));
        Assert.Equal(403, await Status(() => social.Send(new MarkNotificationsReadCommand(reader, [item.Id]))));
        await social.Send(new MarkNotificationsReadCommand(t.Agent, [item.Id]));
        Assert.Equal(0, await social.NewCount(t.Agent));
        // The humans' rows are their own: the agent marking its row read leaves theirs unread.
        Assert.Equal(1, await social.NewCount(owner));
    }

    [PostgresFact]
    public async Task HttpRoutesPageCountAndMarkRead()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var alice = app.Client("alice", "Alice");
        using var bob = app.Client("bob", "Bob");
        var post = await (await alice.PostAsJsonAsync("/api/posts", new { authorId = (await Me(alice)).GetProperty("profile").GetProperty("id").GetString()!, body = "Hello" })).Content.ReadFromJsonAsync<JsonElement>();
        var postId = post.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await bob.PutAsync($"/api/posts/{postId}/like", null)).StatusCode);
        var quote = await bob.PostAsJsonAsync("/api/posts", new { authorId = (await Me(bob)).GetProperty("profile").GetProperty("id").GetString()!, body = "Quoting", quoteOfId = postId });
        Assert.Equal(HttpStatusCode.Created, quote.StatusCode);
        Assert.Equal(postId, (await quote.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("quote").GetProperty("post").GetProperty("id").GetGuid());

        var page = await alice.GetFromJsonAsync<JsonElement>("/api/notifications?limit=1");
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        var cursor = page.GetProperty("nextCursor").GetString();
        var next = await alice.GetFromJsonAsync<JsonElement>($"/api/notifications?limit=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(["quote", "like"], new[] { page, next }.Select(p => p.GetProperty("items")[0].GetProperty("kind").GetString()));
        async Task<int> New() => (await alice.GetFromJsonAsync<JsonElement>("/api/notifications/count")).GetProperty("count").GetInt32();
        Assert.Equal(2, await New());
        var id = page.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostAsJsonAsync("/api/notifications/read", new { ids = new[] { id } })).StatusCode);
        Assert.Equal(1, await New());
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostAsync("/api/notifications/seen", null)).StatusCode);
        Assert.Equal(0, await New());
        Assert.Equal(1, (await alice.GetFromJsonAsync<JsonElement>("/api/notifications?unread=true")).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostAsync("/api/notifications/read", null)).StatusCode);
        Assert.Equal(0, (await alice.GetFromJsonAsync<JsonElement>("/api/notifications?unread=true")).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.GetAsync("/api/notifications?limit=500")).StatusCode);
        Assert.Equal("no-store", (await alice.GetAsync("/api/notifications")).Headers.CacheControl?.ToString());

        // A private instance answers 401 to anonymous requests on every notification route.
        using var anonymous = app.Client();
        foreach (var (method, path) in new[] { ("GET", "/api/notifications"), ("GET", "/api/notifications/count"), ("POST", "/api/notifications/seen"), ("POST", "/api/notifications/read"), ("GET", "/api/notifications/choices") })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(new HttpRequestMessage(new HttpMethod(method), path))).StatusCode);
    }

    private static Task<JsonElement> Me(HttpClient client) => client.GetFromJsonAsync<JsonElement>("/api/me");
}
