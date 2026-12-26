using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Scale;

// Batching PostViews and ProfileViews must not change a single visibility decision. One mixed page
// holds every case (team-only content and a team-only quote, quotes of hidden, deleted, blocked, suspended and
// deleted authors' posts, a quote of a quote, mentions of readers and non-readers, images and pictures, drafts,
// articles with revisions, a hidden post, a suspended author with an appeal), and every kind of viewer renders it: the
// owner, a member, a team viewer, an outsider, a blocked person, the suspended and the deleted author,
// anonymous, agents with each scope set and delegated tokens. Each view must equal ReferenceViews' (the per-post code as
// it was) exactly, as JSON: counts, quote embeds, media URLs, mentions, canEdit and moderation state included.
public sealed class ViewEquivalenceTests : Social.SocialTest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // A fixed clock, so a signed media URL's expiry can't move between the two renderings.
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record Scenario(IReadOnlyList<(string Name, Actor Actor)> Viewers, Dictionary<Guid, string> Labels, Guid TeamId, string TeamSlug, string[] Authors);

    private async Task<Scenario> Build()
    {
        social.Dispose();
        social = new SocialHandlers(db, accounts, time: new FixedClock(DateTimeOffset.UtcNow));
        var labels = new Dictionary<Guid, string>();
        async Task<PostDto> Label(string name, Task<PostDto> created) { var post = await created; labels[post.Id] = name; return post; }
        Task<PostDto> Create(Actor actor, CreatePost post) => social.CreatePost(actor, post, null);

        var alice = await Person("alice");
        var bob = await Person("bob");
        var vera = await Person("vera");
        var carol = await Person("carol");
        var mallory = await Person("mallory");
        var sam = await Person("sam");
        var dora = await Person("dora");
        var team = await Research(alice, bob, vera);
        var agent = team.Agent;
        async Task<Actor> Credential(string name, string[] scopes) =>
            (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, team.AgentProfile.Id, new(name, scopes))).Token))!;
        var readOnly = await Credential("Read", ["read"]);
        var draftsOnly = await Credential("Drafts", ["read", "drafts"]);

        // Images on a post and pictures of a person, the team and its agent.
        var first = await social.Send(new UploadMediaCommand(alice, Png(), "A red and blue square", null));
        var second = await social.Send(new UploadMediaCommand(alice, Jpeg(), null, null));
        foreach (var id in new[] { alice.Require(), team.ProfileId, team.AgentProfile.Id })
            await Describe(id, card => card with { Picture = $"picture-of-{id}", Bio = "Somebody" });

        var hello = await Label("hello", Create(alice, new CreatePost(alice.Require(), "Hello @bob @carol @mallory @sam @dora @research @vera and @nobody") { MediaIds = [first.Id, second.Id] }));
        var plans = await Label("team plans", Post(alice, team.ProfileId, "Team plans for @bob, @vera and @carol", audience: "team"));
        await Label("team quote", Post(bob, team.ProfileId, "Quoting our plan", audience: "team", quoteOfId: plans.Id));
        await Label("team reply", Post(bob, team.ProfileId, "A team reply", audience: "team", replyToId: plans.Id));
        await Label("agent post", Post(agent, team.AgentProfile.Id, "An agent update for @alice"));
        var carolQuote = await Label("carol quote", Post(carol, "Carol quotes alice", quoteOfId: hello.Id));
        await Label("quote of a quote", Post(bob, "Quoting carol's quote", quoteOfId: carolQuote.Id));
        var bobReply = await Label("bob reply", Post(bob, bob.Require(), "Reply from bob", replyToId: hello.Id));
        await Label("carol reply", Post(carol, carol.Require(), "Reply from carol", replyToId: hello.Id));
        var article = await Label("article", Create(alice, new CreatePost(alice.Require(), "Long **body** for @bob.", "An article", "article")));
        await social.EditPost(alice, article.Id, new UpdatePost("Long **body** for @bob, edited.", "An article"));
        await Label("draft", Create(alice, new CreatePost(alice.Require(), "Draft body", "A draft", "article", Status: "draft")));
        await Label("scheduled team draft", Create(alice, new CreatePost(team.ProfileId, "Scheduled body", "A scheduled draft", "article", "team", "draft") { PublishAt = DateTimeOffset.UtcNow.AddDays(1) }));
        await Label("team draft", Create(alice, new CreatePost(team.ProfileId, "Team draft body", "A team draft", "article", "team", "draft")));
        await Label("team article", Create(alice, new CreatePost(team.ProfileId, "Team article body", "A team article", "article", "team")));

        var toHide = await Label("hidden (carol)", Post(carol, "Carol's post, hidden later"));
        await Label("quote of hidden", Post(bob, "Quoting carol", quoteOfId: toHide.Id));
        var doomed = await Label("deleted", Post(alice, "Alice's post, deleted later"));
        await Label("quote of deleted", Post(carol, "Quoting the deleted post", quoteOfId: doomed.Id));
        var mallorys = await Label("mallory post", Post(mallory, "Mallory speaks to @carol"));
        await Label("quote of mallory", Post(carol, "Quoting mallory", quoteOfId: mallorys.Id));
        var sams = await Label("sam post", Post(sam, "Sam's post for @alice"));
        await Label("quote of sam", Post(carol, "Quoting sam", quoteOfId: sams.Id));
        var doras = await Label("dora post", Post(dora, "Dora's post"));
        await Label("quote of dora", Post(carol, "Quoting dora", quoteOfId: doras.Id));
        var aliceHidden = await Label("hidden (alice)", Post(alice, "Alice's post, hidden later"));
        // Reply context: replies to each kind of post above, which some viewers can't read once it is hidden, deleted,
        // blocked, suspended or deleted.
        await Label("reply to a reply", Post(alice, alice.Require(), "Alice answers bob", replyToId: bobReply.Id));
        await Label("reply to hidden", Post(bob, bob.Require(), "Bob answers carol", replyToId: toHide.Id));
        await Label("reply to deleted", Post(carol, carol.Require(), "Carol answers the deleted post", replyToId: doomed.Id));
        await Label("reply to mallory", Post(carol, carol.Require(), "Carol answers mallory", replyToId: mallorys.Id));
        await Label("reply to sam", Post(bob, bob.Require(), "Bob answers sam", replyToId: sams.Id));
        await Label("reply to dora", Post(bob, bob.Require(), "Bob answers dora", replyToId: doras.Id));
        await Label("team post by agent", Post(agent, team.ProfileId, "The team, written by its agent"));
        var gated = await Label("replies limited", Create(alice, new CreatePost(alice.Require(), "Only for @bob, @carol and those I follow") { Replies = "following", Quotes = "followers" }));
        var inGated = await Label("reply in limited", Post(bob, bob.Require(), "Bob may answer", replyToId: gated.Id));
        await Label("reply to a reply in limited", Post(alice, alice.Require(), "Alice answers bob", replyToId: inGated.Id));
        await Label("people only", Create(alice, new CreatePost(alice.Require(), "People only, no quotes") { Replies = "humans", Quotes = "nobody" }));
        await Label("mentioned only", Create(bob, new CreatePost(bob.Require(), "Only @vera") { Replies = "mentioned" }));
        await Label("closed", Create(carol, new CreatePost(carol.Require(), "Nobody answers") { Replies = "nobody" }));
        var revised = await Label("team post revised by agent", Post(alice, team.ProfileId, "A team post"));
        await social.EditPost(agent, revised.Id, new UpdatePost("A team post, revised by the agent"));
        await social.Send(new PinPostCommand(alice, hello.Id, true));   // pinned posts: quotes of one show it pinned too
        await social.Send(new PinPostCommand(agent, plans.Id, true));

        foreach (var (actor, post, kind) in new[]
                 {
                     (bob, hello, "like"), (carol, hello, "like"), (carol, hello, "repost"), (sam, hello, "like"), (mallory, hello, "like"),
                     (alice, carolQuote, "bookmark"), (bob, plans, "like"), (vera, plans, "bookmark"), (bob, sams, "repost"), (carol, mallorys, "repost"),
                     (alice, article, "like"), (dora, hello, "repost"),
                 })
            await social.React(actor, post.Id, kind, true);
        foreach (var (actor, target) in new[]
                 {
                     (alice, bob.Require()), (alice, carol.Require()), (carol, alice.Require()), (bob, team.ProfileId), (carol, sam.Require()),
                     (vera, alice.Require()), (mallory, alice.Require()), (bob, carol.Require()), (alice, sam.Require()), (bob, dora.Require()),
                 })
            await Follow(actor, target);
        await social.Mute(carol, bob.Require());

        await Hide(toHide.Id);
        await Hide(aliceHidden.Id);
        await social.Send(new DeletePostCommand(alice, doomed.Id));
        await social.Relate(mallory, alice.Require(), "block", true);
        await social.Relate(mallory, team.AgentProfile.Id, "block", true);   // the agent credit then names nobody for her
        await Suspend(sam.Require());
        await DeleteAccount(dora.Require());
        db.ChangeTracker.Clear();

        var (_, delegatedDrafts) = await IssueKey(bob, team.Workspace.Id, "drafts");
        var (_, delegatedWriter) = await IssueKey(alice, await PersonalWorkspace(alice), "post", "article");
        return new(
        [
            ("alice (owner)", alice), ("bob (member)", bob), ("vera (team viewer)", vera), ("carol (outsider)", carol), ("mallory (blocks alice)", mallory),
            ("sam (suspended)", sam), ("dora (deleted)", dora), ("anonymous", Actor.Anonymous), ("agent writer", agent),
            ("agent read-only", readOnly), ("agent drafts-only", draftsOnly), ("bob delegated drafts", delegatedDrafts), ("alice delegated writer", delegatedWriter),
        ], labels, team.Workspace.Id, team.Slug, [alice.Require(), sam.Require(), team.ProfileId, team.AgentProfile.Id]);
    }

    private static string J<T>(T value) => JsonSerializer.Serialize(value, Json);

    private void Same(string viewer, string what, object expected, object actual) =>
        Assert.True(J(expected) == J(actual), $"{viewer}, {what}:\nexpected {J(expected)}\nactual   {J(actual)}");

    private string Name(Scenario s, Guid id) => s.Labels.GetValueOrDefault(id, id.ToString());

    [PostgresFact]
    public async Task BatchedViewsEqualThePerPostViewsForEveryViewer()
    {
        var s = await Build();
        var reference = social.Create<ReferenceViews>();
        var views = social.Service<PostViews>();
        var profiles = social.Service<ProfileViews>();
        // Every post (drafts, hidden and deleted ones too: the renderer must agree on whatever it's given), in an order that
        // puts quoting posts before and after the posts they quote.
        var posts = await db.Posts.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync();
        posts = posts.Where((_, i) => i % 2 == 1).Reverse().Concat(posts.Where((_, i) => i % 2 == 0)).ToList();
        var everyone = await db.Profiles.Where(p => p.Handle != null).OrderBy(p => p.Handle).ToListAsync();
        Assert.Equal((s.Labels.Count, 8), (posts.Count, everyone.Count));   // dora's profile went with her account

        // The page really holds the cases, so equal views can't be equally empty.
        var by = s.Viewers.ToDictionary(v => v.Name, v => v.Actor);
        async Task<PostDto> As(string viewer, string label) => await views.View(posts.Single(p => s.Labels[p.Id] == label), by[viewer], default);
        Assert.True((await As("sam (suspended)", "sam post")).Author.Suspended);
        Assert.True((await As("alice (owner)", "hidden (alice)")).Hidden);
        Assert.Null((await As("bob (member)", "quote of hidden")).Quote!.Post);
        Assert.NotNull((await As("bob (member)", "team quote")).Quote!.Post);
        Assert.Null((await As("carol (outsider)", "team quote")).Quote!.Post);
        var nested = (await As("carol (outsider)", "quote of a quote")).Quote!.Post!;
        Assert.Equal((s.Labels.Single(l => l.Value == "hello").Key, (PostDto?)null), (nested.Quote!.Id, nested.Quote.Post));
        var hello = await As("alice (owner)", "hello");
        Assert.Contains("bob", hello.Mentions);
        Assert.DoesNotContain("mallory", hello.Mentions);
        // Of hello's four likes (bob, carol, mallory, sam) the suspended sam's doesn't count, for anyone. dora deleted her
        // account: her repost counts until the next job erases it.
        Assert.Equal((2, 2, 3, 2), (hello.ReplyCount, hello.Media.Count, hello.LikeCount, hello.RepostCount));
        Assert.Equal(4, await db.Reactions.CountAsync(r => r.PostId == hello.Id && r.Kind == "like"));
        Assert.Equal((3, 2), ((await As("sam (suspended)", "hello")).LikeCount, (await As("anonymous", "hello")).RepostCount));
        Assert.Contains($"v={by["carol (outsider)"].ProfileId}", (await As("carol (outsider)", "hello")).Media[0].Url);
        Assert.Contains("&c=", (await As("agent writer", "hello")).Media[0].Url);
        Assert.Equal($"picture-of-{s.Authors[0]}", (await As("anonymous", "hello")).Author.Picture);
        Assert.Equal((true, 2), ((await As("alice (owner)", "article")).CanEdit, (await As("alice (owner)", "article")).RevisionCount));
        Assert.Equal((false, 0), ((await As("bob (member)", "article")).CanEdit, (await As("bob (member)", "article")).RevisionCount));
        Assert.True((await As("bob delegated drafts", "team draft")).CanEdit);
        Assert.False((await As("agent read-only", "team draft")).CanEdit);

        foreach (var (viewer, actor) in s.Viewers)
        {
            var page = await views.Views(posts, actor, default);
            for (var i = 0; i < posts.Count; i++)
                Same(viewer, $"page item {Name(s, posts[i].Id)}", await reference.View(posts[i], actor), page[i]);
            foreach (var post in posts)
                Same(viewer, $"single {Name(s, post.Id)}", await reference.View(post, actor), await views.View(post, actor, default));
            var people = await profiles.Views(everyone, actor, default);
            for (var i = 0; i < everyone.Count; i++)
                Same(viewer, $"profile {everyone[i].Handle}", await reference.Profile(everyone[i].Id, actor), people[i]);
            foreach (var person in everyone)
                Same(viewer, $"single profile {person.Handle}", await reference.Profile(person.Id, actor), await profiles.View(person, actor, default));
            // ContentAccess's edit checks, one at a time and batched, against the per-item ones they replaced.
            var access = social.Service<ContentAccess>();
            var editable = await access.CanEditPosts(actor, posts, default);
            var seen = await access.SeesHidden(actor, posts, default);
            var authors = await access.CanEdit(actor, everyone.Select(p => p.Id).ToList(), default);
            foreach (var post in posts)
            {
                var (canEdit, sees) = (await reference.CanEditPost(actor, post), await reference.SeesHidden(actor, post));
                Assert.True(canEdit == await access.CanEditPost(actor, post, default) && canEdit == editable[post.Id], $"{viewer}, CanEditPost {Name(s, post.Id)}");
                Assert.True(sees == seen.Contains(post.Id), $"{viewer}, SeesHidden {Name(s, post.Id)}");
            }
            foreach (var person in everyone)
            {
                var canEdit = await reference.CanEdit(actor, person.Id);
                Assert.True(canEdit == await access.CanEdit(actor, person.Id, default) && canEdit == authors.Contains(person.Id), $"{viewer}, CanEdit {person.Handle}");
            }
        }
    }

    // The handlers that render pages (feeds, a thread, drafts, notifications, profiles, a team's members) give exactly what
    // the reference renders for the same rows.
    [PostgresFact]
    public async Task PagesEqualThePerPostViewsForEveryViewer()
    {
        var s = await Build();
        var reference = social.Create<ReferenceViews>();
        async Task<PostDto> Expected(Guid id, Actor actor) => await reference.View(await db.Posts.SingleAsync(p => p.Id == id), actor);
        Task<ProfileDto> ExpectedProfile(string id, Actor actor) => reference.Profile(id, actor);
        async Task<int> Status(Func<Task> action)
        {
            try { await action(); return 200; }
            catch (RuleException error) { return error.Status; }
        }

        foreach (var (viewer, actor) in s.Viewers)
        {
            var feeds = new List<(string Name, Func<Task<FeedDto>> Load)>
            {
                ("discover", () => social.Feed(actor, null, null, null, null, 50)),
                ("articles", () => social.Feed(actor, null, null, null, null, 50, "article")),
            };
            feeds.AddRange(s.Authors.Select(author => ($"author {author}", (Func<Task<FeedDto>>)(() => social.Feed(actor, null, null, author, null, 50)))));
            if (actor.ProfileId is not null)
            {
                feeds.Add(("following", () => social.Feed(actor, "following", null, null, null, 50)));
                feeds.Add(("following, first page", () => social.Feed(actor, "following", null, null, null, 3)));
                if (actor.IsWorkspaceKey)
                    Assert.Equal(403, await Status(() => social.Feed(actor, "bookmarks", null, null, null, 50)));
                else
                    feeds.Add(("bookmarks", () => social.Feed(actor, "bookmarks", null, null, null, 50)));
            }
            foreach (var (name, load) in feeds)
            {
                var feed = await load();
                foreach (var item in feed.Items)
                {
                    var expected = await Expected(item.Id, actor);
                    if (item.RepostedBy is { } reposter)
                        expected = expected with { RepostedBy = await ExpectedProfile(reposter.Id, actor), RepostedAt = item.RepostedAt };
                    Same(viewer, $"{name} item {Name(s, item.Id)}", expected, item);
                }
            }

            var readable = 0;
            foreach (var id in s.Labels.Keys)
            {
                if (await Status(() => social.PostDetail(actor, id)) != 200) continue;
                readable++;
                var detail = await social.PostDetail(actor, id);
                Same(viewer, $"thread {Name(s, id)}", ArticleViews.WithHtml(await Expected(id, actor)), detail.Post);
                foreach (var reply in detail.Replies.SelectMany(r => (r.Replies ?? []).SelectMany(b => (b.Replies ?? []).Prepend(b)).Prepend(r)))
                    Same(viewer, $"thread {Name(s, id)} reply {Name(s, reply.Id)}", await Expected(reply.Id, actor), reply with { Replies = null, RepliesCursor = null });
            }
            Assert.True(readable > 0, $"{viewer} reads no thread");

            foreach (var person in await social.Profiles(actor, ""))
                Same(viewer, $"profile search {person.Handle}", await ExpectedProfile(person.Id, actor), person with { KnownFollowers = null });
            foreach (var handle in new[] { "alice", "bob", "carol", "mallory", "sam", "dora", "research", "research-bot" })
                if (await Status(() => Details(actor, handle)) == 200)
                {
                    var details = await Details(actor, handle);
                    var profile = details.Profile;
                    Same(viewer, $"profile {handle}", await ExpectedProfile(profile.Id, actor), profile);
                    // Added later (pinned posts): the pin comes as the post's own view, when this viewer can read it.
                    var pinnedId = await db.Authors.Where(p => p.Id == profile.Id).Select(p => p.PinnedPostId).SingleAsync();
                    if (pinnedId is { } pin && await Status(() => social.PostDetail(actor, pin)) == 200)
                    {
                        Assert.True(details.PinnedPost is not null, $"{viewer} profile {handle} has no pin");
                        Same(viewer, $"profile {handle} pin", await Expected(pin, actor), details.PinnedPost!);
                    }
                    else Assert.Null(details.PinnedPost);
                    // An agent's team, when this viewer can see it, and a team's agents.
                    var owner = await db.Profiles.SingleAsync(p => p.Id == profile.Id);
                    var team = owner.Kind == "agent" ? await db.Profiles.SingleOrDefaultAsync(p => p.Id == owner.TeamId) : null;
                    if (team is not null && await Status(() => Details(actor, team.Handle!)) == 200)
                        Same(viewer, $"profile {handle} team", await ExpectedProfile(team.Id, actor), details.Team ?? throw new Xunit.Sdk.XunitException($"{viewer} sees no team on {handle}"));
                    else Assert.Null(details.Team);
                    if (owner.Kind == "team")
                        foreach (var agent in details.Agents)
                            Same(viewer, $"{handle} agent {agent.Handle}", await ExpectedProfile(agent.Id, actor), agent);
                }

            if (actor.ProfileId is null) continue;
            foreach (var person in (await social.Send(new ListMutedQuery(actor, Limit: 100))).Items)
                Same(viewer, $"muted {person.Handle}", await ExpectedProfile(person.Id, actor), person);
            foreach (var draft in await social.Drafts(actor))
                Same(viewer, $"drafts {Name(s, draft.Id)}", await Expected(draft.Id, actor), draft);
            foreach (var notification in (await social.NotificationPage(actor, limit: 100)).Items)
                Same(viewer, $"notification {notification.Kind} from {notification.Actor.Handle}", await ExpectedProfile(notification.Actor.Id, actor), notification.Actor);
            if (await Status(() => social.Workspace(actor, s.TeamSlug)) == 200)
                foreach (var member in (await social.Workspace(actor, s.TeamSlug)).Members)
                    Same(viewer, $"member {member.Profile.Handle}", await ExpectedProfile(member.Profile.Id, actor), member.Profile);
        }
    }
}
