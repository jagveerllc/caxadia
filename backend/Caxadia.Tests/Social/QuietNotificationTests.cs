using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// No repeats within the repeat window, groups of likes, reposts and follows,
// choices applied when notifications are made, and the capped count of new ones.
public sealed class QuietNotificationTests : SocialTest
{
    // Moves every notification back in time, as if it had been made that long ago.
    private async Task Age(TimeSpan by)
    {
        await db.Notifications.ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, n => n.CreatedAt - by));
        db.ChangeTracker.Clear();
    }

    private Task<NotificationPageDto> Unread(Actor actor) => social.Send(new ListNotificationsQuery(actor, Unread: true));

    // How many were made, whatever entries they are listed in.
    private Task<int> Made(Actor actor) => db.Notifications.CountAsync(n => n.RecipientId == actor.Require());

    private Task Choose(Actor actor, string kind, string audience) => social.Send(new SetNotificationChoiceCommand(actor, kind, audience));

    private async Task<string[]> Choices(Actor actor) =>
        (await social.Send(new ListNotificationChoicesQuery(actor))).Select(c => $"{c.Id} {c.Value}").ToArray();

    [PostgresFact]
    public async Task RepeatsWithinADayNotifyOnce()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var post = await Post(alice, "Alice's post");

        // Like, unlike, like; follow, unfollow, follow; a mention edited out and back in.
        for (var i = 0; i < 3; i++)
        {
            await social.React(bob, post.Id, "like", true);
            await social.React(bob, post.Id, "like", false);
            await Follow(bob, alice.Require());
            await social.Relate(bob, alice.Require(), "follow", false);
        }
        await social.React(bob, post.Id, "like", true);
        var mention = await Post(bob, "Hello @alice");
        await social.EditPost(bob, mention.Id, new UpdatePost("Hello", null));
        await social.EditPost(bob, mention.Id, new UpdatePost("Hello again @alice", null));
        Assert.Equal(["follow", "like", "mention"], (await social.Notifications(alice)).Select(n => n.Kind).Order());
        // Someone else's like, a repost and another post's like are not repeats.
        await social.React(carol, post.Id, "like", true);
        await social.React(bob, post.Id, "repost", true);
        await social.React(bob, (await Post(alice, "Another")).Id, "like", true);
        Assert.Equal(6, await Made(alice));

        // After the window the same action notifies again.
        await Age(NotificationRules.RepeatWindow + TimeSpan.FromMinutes(1));
        await social.React(bob, post.Id, "like", false);
        await social.React(bob, post.Id, "like", true);
        Assert.Equal(7, await Made(alice));
    }

    [PostgresFact]
    public async Task RepeatsAreCheckedPerRecipient()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var teamPost = await Post(owner, t.ProfileId, "From the team");
        await social.React(carol, teamPost.Id, "like", true);
        await social.React(carol, teamPost.Id, "like", false);
        await social.React(carol, teamPost.Id, "like", true);
        foreach (var member in new[] { owner, bob, viewer }) Assert.Single(await social.Notifications(member));
    }

    [PostgresFact]
    public async Task LikesRepostsAndFollowsAreOneEntryEach()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave"); var erin = await Person("erin");
        var post = await Post(alice, "Alice's post");
        foreach (var person in new[] { bob, carol, dave }) await social.React(person, post.Id, "like", true);
        await social.React(bob, post.Id, "repost", true);
        await Follow(carol, alice.Require());
        await Follow(dave, alice.Require());
        await Post(erin, erin.Require(), "A reply", replyToId: post.Id);

        // Each group once, at its newest.
        var page = (await social.NotificationPage(alice)).Items;
        Assert.Equal(["reply", "follow", "repost", "like"], page.Select(n => n.Kind));
        Assert.Null(page[0].Group);
        var likes = page[3];
        Assert.Equal((3, 3), (likes.Group!.Count, likes.Group.Unread));
        Assert.Equal(["dave", "carol", "bob"], likes.Group.Actors.Select(p => p.Handle));
        Assert.Equal("dave", likes.Actor.Handle);
        Assert.Equal(post.Id, likes.Post!.Id);
        Assert.Equal((2, "dave"), (page[1].Group!.Count, page[1].Actor.Handle));
        Assert.Equal(1, page[2].Group!.Count);
        Assert.Equal(4, await social.NewCount(alice));

        // Paging by groups: each group once, wherever its older notifications fall.
        var first = await social.NotificationPage(alice, limit: 2);
        var second = await social.NotificationPage(alice, first.NextCursor, limit: 2);
        Assert.Equal(["reply", "follow", "repost", "like"], first.Items.Concat(second.Items).Select(n => n.Kind));
        Assert.Null(second.NextCursor);

        // Marking a group read marks its notifications up to the one shown.
        await social.Send(new MarkNotificationsReadCommand(alice, [likes.Id]));
        Assert.Equal(0, (await social.NotificationPage(alice)).Items.Single(n => n.Kind == "like").Group!.Unread);
        Assert.NotNull((await social.NotificationPage(alice)).Items.Single(n => n.Kind == "like").ReadAt);
        Assert.Equal(3, await social.NewCount(alice));
        // One more like joins the group and makes it unread again; only it is unread.
        await social.React(erin, post.Id, "like", true);
        var joined = (await social.NotificationPage(alice)).Items[0];
        Assert.Equal(("like", 4, 1, (string?)null), (joined.Kind, joined.Group!.Count, joined.Group.Unread, joined.ReadAt?.ToString()));
        Assert.Single((await Unread(alice)).Items, n => n.Kind == "like");

        // A muted actor leaves the group; after the group span a like starts a new group.
        await social.Mute(alice, dave.Require());
        Assert.Equal(["erin", "carol", "bob"], (await social.NotificationPage(alice)).Items[0].Group!.Actors.Select(p => p.Handle));
        await Age(NotificationRules.GroupSpan + TimeSpan.FromMinutes(1));
        var frank = await Person("frank");
        await social.React(frank, post.Id, "like", true);
        var likeGroups = (await social.NotificationPage(alice)).Items.Where(n => n.Kind == "like").ToList();
        Assert.Equal([1, 3], likeGroups.Select(g => g.Group!.Count));
    }

    [PostgresFact]
    public async Task TeamNotificationsGroupPerMember()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol"); var dave = await Person("dave");
        var t = await Research(owner, bob, viewer);
        var teamPost = await Post(owner, t.ProfileId, "From the team");
        var ownPost = await Post(owner, "Owner's own post");
        await social.React(carol, teamPost.Id, "like", true);
        await social.React(dave, teamPost.Id, "like", true);
        await social.React(carol, ownPost.Id, "like", true);
        // The team's likes and the owner's own are two groups; each member has the team's.
        var page = (await social.NotificationPage(owner)).Items;
        Assert.Equal([(t.ProfileId, 2), (owner.Require(), 1)], page.Select(n => (n.AddresseeId, n.Group!.Count)).OrderBy(g => g.Item2 == 1));
        Assert.Equal(2, Assert.Single((await social.NotificationPage(viewer)).Items).Group!.Count);
        // Bob liking the team's post joins everyone's group but his own.
        await social.React(bob, teamPost.Id, "like", true);
        Assert.Equal(3, Assert.Single((await social.NotificationPage(viewer)).Items).Group!.Count);
        Assert.Equal(2, Assert.Single((await social.NotificationPage(bob)).Items).Group!.Count);
    }

    [PostgresFact]
    public async Task ChoicesLeaveOutKindsWhenNotificationsAreMade()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dave = await Person("dave");
        Assert.Equal(["like everyone", "repost everyone", "follow everyone", "mention everyone", "conversation everyone"], await Choices(alice));
        Assert.All(await social.Send(new ListNotificationChoicesQuery(alice)), c => Assert.Contains(c.Options, o => o.Id == c.Value));
        var post = await Post(alice, "Alice's post");
        await social.React(bob, post.Id, "like", true);

        // Likes off, follows and mentions only from people alice follows (she follows dave).
        await Choose(alice, "like", "off");
        await Choose(alice, "follow", "following");
        await Choose(alice, "mention", "following");
        Assert.Equal(["like off", "repost everyone", "follow following", "mention following", "conversation everyone"], await Choices(alice));
        await Follow(alice, dave.Require());
        await social.React(carol, post.Id, "like", true);
        await Follow(carol, alice.Require());
        await Follow(dave, alice.Require());
        await Post(carol, "Hi @alice");
        await Post(dave, "Hi @alice");
        // Reposts still notify, and replies always do.
        await social.React(carol, post.Id, "repost", true);
        await Post(carol, carol.Require(), "A reply", replyToId: post.Id);
        // What was made before the change stays.
        Assert.Equal(["like bob", "follow dave", "mention dave", "repost carol", "reply carol"],
            (await social.Notifications(alice)).Reverse().Select(n => $"{n.Kind} {n.Actor.Handle}"));

        // Only what isn't the default is stored.
        await Choose(alice, "like", "everyone");
        await Choose(alice, "repost", "everyone");
        Assert.Equal(2, await db.NotificationPreferences.CountAsync(p => p.ProfileId == alice.Require()));
        Assert.Equal(400, await Status(() => Choose(alice, "repost", "nobody")));
        foreach (var kind in new[] { "reply", "export_ready", "gossip" }) Assert.Equal(404, await Status(() => Choose(alice, kind, "off")));
        Assert.Equal(401, await Status(() => Choices(Actor.Anonymous)));
    }

    [PostgresFact]
    public async Task EachMemberQuietsTheirOwnTeamNotifications()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol"); var dave = await Person("dave");
        var t = await Research(owner, bob, viewer);
        var teamPost = await Post(owner, t.ProfileId, "From the team");
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "From the agent");
        await Choose(owner, "like", "off");
        await Choose(bob, "like", "following");
        await Choose(bob, "repost", "following");
        // The agent follows dave: for a row addressed to the agent, "people I follow" includes whom the agent follows.
        await Follow(t.Agent, dave.Require());
        await social.React(carol, teamPost.Id, "like", true);
        await social.React(dave, teamPost.Id, "repost", true);
        await social.React(dave, agentPost.Id, "like", true);
        string[] Seen(IEnumerable<NotificationDto> items) => items.Select(n => $"{n.Kind} {n.Actor.Handle}").ToArray();
        Assert.Equal(["repost dave"], Seen(await social.Notifications(owner)));
        Assert.Equal(["like dave"], Seen(await social.Notifications(bob)));
        Assert.Equal(["like dave", "repost dave", "like carol"], Seen(await social.Notifications(viewer)));

        // The agent's own row follows the agent's choices; a read-only credential can read them but not change them.
        await Choose(t.Agent, "like", "off");
        await social.React(carol, agentPost.Id, "like", true);
        Assert.Equal(["like dave"], Seen(await social.Notifications(t.Agent)));
        Assert.Equal("like carol", Seen(await social.Notifications(viewer))[0]);
        var reader = (await social.AuthenticateAgent((await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Reader", ["read"]))).Token))!;
        Assert.Contains("like off", await Choices(reader));
        Assert.Equal(403, await Status(() => Choose(reader, "like", "everyone")));
    }

    [PostgresFact]
    public async Task TheCountStopsAtItsCap()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        db.Notifications.AddRange(Enumerable.Range(0, CountNewNotificationsQuery.Cap + 5).Select(i => new Notification
        {
            RecipientId = alice.Require(), AddresseeId = alice.Require(), ActorId = bob.Require(), Kind = "follow", CreatedAt = Base.AddMinutes(i),
        }));
        await db.SaveChangesAsync();
        Assert.Equal(CountNewNotificationsQuery.Cap, await social.NewCount(alice));
        await social.Send(new MarkNotificationsReadCommand(alice));
        Assert.Equal(0, await social.NewCount(alice));
    }

    [PostgresFact]
    public async Task HttpRoutesGroupAndKeepChoices()
    {
        using var app = new TestApps.Oidc(connection, accounts);
        using var alice = app.Client("alice", "Alice");
        using var bob = app.Client("bob", "Bob");
        using var carol = app.Client("carol", "Carol");
        var aliceId = (await alice.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("profile").GetProperty("id").GetString()!;
        var post = await (await alice.PostAsJsonAsync("/api/posts", new { authorId = aliceId, body = "Hello" })).Content.ReadFromJsonAsync<JsonElement>();
        var postId = post.GetProperty("id").GetGuid();
        foreach (var client in new[] { bob, carol }) Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/api/posts/{postId}/like", null)).StatusCode);

        async Task<int> New() => (await alice.GetFromJsonAsync<JsonElement>("/api/notifications/count")).GetProperty("count").GetInt32();
        var page = await alice.GetFromJsonAsync<JsonElement>("/api/notifications");
        var entry = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("@carol and @bob liked your post.", entry.GetProperty("text").GetString());
        var group = entry.GetProperty("group");
        Assert.Equal((2, 2, 2), (group.GetProperty("count").GetInt32(), group.GetProperty("unread").GetInt32(), group.GetProperty("actors").GetArrayLength()));
        Assert.Equal(1, await New());
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostAsJsonAsync("/api/notifications/read", new { ids = new[] { entry.GetProperty("id").GetGuid() } })).StatusCode);
        Assert.Equal(0, await New());

        async Task<JsonElement> Choice(string id) => Assert.Single((await alice.GetFromJsonAsync<JsonElement>("/api/notifications/choices")).GetProperty("items").EnumerateArray(),
            c => c.GetProperty("id").GetString() == id);
        Assert.Equal("everyone", (await Choice("repost")).GetProperty("value").GetString());
        Assert.Equal(["everyone", "following", "off"], (await Choice("repost")).GetProperty("options").EnumerateArray().Select(o => o.GetProperty("id").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PutAsJsonAsync("/api/notifications/choices/repost", new { value = "off" })).StatusCode);
        Assert.Equal("off", (await Choice("repost")).GetProperty("value").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PutAsJsonAsync("/api/notifications/choices/like", new { value = "sometimes" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.PutAsJsonAsync("/api/notifications/choices/reply", new { value = "off" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await bob.PutAsync($"/api/posts/{postId}/repost", null)).StatusCode);
        Assert.Equal(0, await New());

        using var anonymous = app.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/notifications/choices")).StatusCode);
    }
}
