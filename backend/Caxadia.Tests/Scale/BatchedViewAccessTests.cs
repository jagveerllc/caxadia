using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Authorization;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Scale;

// The batched views and full-text search, beyond ViewEquivalenceTests' scenario. Team-only quotes of two
// teams on one page, a member removed after the fact, a suspended team (its profile and its agent), a block in the other
// direction on a quote, and real caxk_ tokens (read-only, writer), including the IsScoped rule for the author's own
// hidden post. Every view must equal the per-post reference, page and single.
public sealed class BatchedViewAccessTests : Social.SocialTest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static string J<T>(T value) => JsonSerializer.Serialize(value, Json);

    [PostgresFact]
    public async Task BatchedViewsHoldForTwoTeamsRemovedMembersSuspendedTeamsAndRealTokens()
    {
        social.Dispose();
        social = new SocialHandlers(db, accounts, time: new FixedClock(DateTimeOffset.UtcNow));
        var labels = new Dictionary<Guid, string>();
        async Task<PostDto> L(string name, Task<PostDto> created) { var p = await created; labels[p.Id] = name; return p; }

        var alice = await Person("alice");
        var bob = await Person("bob");
        var vera = await Person("vera");
        var erin = await Person("erin");
        var carol = await Person("carol");
        var dave = await Person("dave");
        var frank = await Person("frank");
        var olga = await Person("olga");
        var research = await Research(alice, bob, vera);
        await social.Join(research.Workspace, erin, "Member");
        var lab = await social.CreateWorkspace(carol, new("Lab", "lab"));
        await social.Join(lab, dave, "Member");
        var labBot = await social.CreateAgent(carol, lab.Slug, new("lab-bot", "Lab bot"));
        var labWriter = (await social.AuthenticateAgent((await social.CreateCredential(carol, lab.Slug, labBot.Id, new("Writer", ["read", "post"]))).Token))!;
        var labReader = (await social.AuthenticateAgent((await social.CreateCredential(carol, lab.Slug, labBot.Id, new("Reader", ["read"]))).Token))!;
        var gone = await social.CreateWorkspace(frank, new("Gone", "gone"));
        var goneBot = await social.CreateAgent(frank, gone.Slug, new("gone-bot", "Gone bot"));
        var goneToken = (await social.CreateCredential(frank, gone.Slug, goneBot.Id, new("Writer", ["read", "post"]))).Token;
        var goneAgent = (await social.AuthenticateAgent(goneToken))!;

        var image = await social.Send(new UploadMediaCommand(alice, Png(), "A team chart", null));
        var plan = await L("research plan", social.CreatePost(alice, new CreatePost(research.ProfileId, "Research plan for @dave @erin @olga", Audience: "team") { MediaIds = [image.Id] }, null));
        await L("research quote", Post(bob, research.ProfileId, "Quoting our plan", "team", quoteOfId: plan.Id));
        await L("research reply (erin)", Post(erin, research.ProfileId, "Erin replies for the team", "team", replyToId: plan.Id));
        var labPlan = await L("lab plan", Post(carol, lab.ExternalId, "Lab plan for @bob", "team"));
        await L("lab quote", Post(dave, lab.ExternalId, "Quoting the lab plan", "team", quoteOfId: labPlan.Id));
        var publicAlice = await L("public alice", Post(alice, "Alice in public for @carol, @frank and @olga"));
        await L("lab quotes alice", Post(carol, lab.ExternalId, "The lab quotes alice", quoteOfId: publicAlice.Id));
        await L("gone agent post", Post(goneAgent, goneBot.Id, "A gone agent's update for @alice"));
        var goneTeamPost = await L("gone team post", Post(frank, gone.ExternalId, "The gone team's post"));
        await L("quote of gone", Post(olga, "Quoting the gone team", quoteOfId: goneTeamPost.Id));
        var olgaPost = await L("olga post", Post(olga, "Olga's post"));
        await L("alice quotes olga", Post(alice, "Alice quotes olga", quoteOfId: olgaPost.Id));
        var aliceHidden = await L("alice hidden", Post(alice, "Alice's post, hidden later"));
        await L("alice draft", social.CreatePost(alice, new CreatePost(alice.Require(), "Draft body", "A draft", "article", Status: "draft"), null));

        await social.React(erin, plan.Id, "like", true);
        await social.React(bob, publicAlice.Id, "like", true);
        await social.React(goneAgent, publicAlice.Id, "like", true);
        await social.React(dave, labPlan.Id, "bookmark", true);

        // After the fact: erin leaves Research, the Gone team is suspended (and its agent with it), olga blocks bob, and
        // alice's post is hidden.
        await social.Leave(research.Workspace, erin);
        await Suspend(gone.ExternalId);
        await social.Relate(olga, bob.Require(), "block", true);
        await Hide(aliceHidden.Id);
        db.ChangeTracker.Clear();
        Assert.Null(await social.AuthenticateAgent(goneToken));

        var (_, aliceReadOnly) = await IssueKey(alice, await PersonalWorkspace(alice));
        var (_, aliceWriter) = await IssueKey(alice, await PersonalWorkspace(alice), "post", "article");
        var (_, bobReadOnly) = await IssueKey(bob, await PersonalWorkspace(bob));
        var viewers = new (string Name, Actor Actor)[]
        {
            ("alice", alice), ("bob", bob), ("vera", vera), ("erin (removed)", erin), ("carol (lab owner)", carol), ("dave (lab member)", dave),
            ("frank (owner of suspended team)", frank), ("olga (blocks bob)", olga), ("anonymous", Actor.Anonymous),
            ("research agent", research.Agent), ("lab agent writer", labWriter), ("lab agent read-only", labReader),
            ("alice caxk_ read-only", aliceReadOnly), ("alice caxk_ writer", aliceWriter), ("bob caxk_ read-only", bobReadOnly),
            ("gone agent (stale actor)", goneAgent),
        };

        var reference = social.Create<ReferenceViews>();
        var views = social.Service<PostViews>();
        var profiles = social.Service<ProfileViews>();
        var access = social.Service<ContentAccess>();
        var posts = await db.Posts.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync();
        posts = posts.Where((_, i) => i % 2 == 1).Reverse().Concat(posts.Where((_, i) => i % 2 == 0)).ToList();
        var everyone = await db.Profiles.OrderBy(p => p.Handle).ToListAsync();
        Assert.Equal(labels.Count, posts.Count);
        string Name(Guid id) => labels.GetValueOrDefault(id, id.ToString());

        foreach (var (viewer, actor) in viewers)
        {
            var page = await views.Views(posts, actor, default);
            for (var i = 0; i < posts.Count; i++)
            {
                var expected = J(await reference.View(posts[i], actor));
                Assert.True(expected == J(page[i]), $"{viewer}, page item {Name(posts[i].Id)}:\nexpected {expected}\nactual   {J(page[i])}");
                Assert.True(expected == J(await views.View(posts[i], actor, default)), $"{viewer}, single {Name(posts[i].Id)}");
            }
            var people = await profiles.Views(everyone, actor, default);
            for (var i = 0; i < everyone.Count; i++)
                Assert.True(J(await reference.Profile(everyone[i].Id, actor)) == J(people[i]), $"{viewer}, profile {everyone[i].Handle}");
            var editable = await access.CanEditPosts(actor, posts, default);
            var sees = await access.SeesHidden(actor, posts, default);
            var authors = await access.CanEdit(actor, everyone.Select(p => p.Id).ToList(), default);
            foreach (var post in posts)
            {
                Assert.True(await reference.CanEditPost(actor, post) == editable[post.Id], $"{viewer}, CanEditPost {Name(post.Id)}");
                Assert.True(await reference.SeesHidden(actor, post) == sees.Contains(post.Id), $"{viewer}, SeesHidden {Name(post.Id)}");
            }
            foreach (var person in everyone)
                Assert.True(await reference.CanEdit(actor, person.Id) == authors.Contains(person.Id), $"{viewer}, CanEdit {person.Handle}");
        }

        // The properties themselves, on one page per viewer.
        async Task<PostDto> On(Actor actor, string label)
        {
            var page = await views.Views(posts, actor, default);
            return page[posts.FindIndex(p => labels[p.Id] == label)];
        }
        // Two teams' team-only quotes on one page: each member sees only their own team's embed.
        Assert.NotNull((await On(bob, "research quote")).Quote!.Post);
        Assert.Null((await On(bobReadOnly, "research quote")).Quote!.Post);
        Assert.Null((await On(bob, "lab quote")).Quote!.Post);
        Assert.NotNull((await On(dave, "lab quote")).Quote!.Post);
        Assert.Null((await On(dave, "research quote")).Quote!.Post);
        Assert.Null((await On(olga, "research quote")).Quote!.Post);
        Assert.Null((await On(labWriter, "research quote")).Quote!.Post);
        Assert.NotNull((await On(labReader, "lab quote")).Quote!.Post);
        // A removed member's next request: no embed of the team's post.
        Assert.Null((await On(erin, "research quote")).Quote!.Post);
        // A suspended team's post is embedded for nobody outside it; its agent's like no longer counts.
        foreach (var actor in new[] { olga, alice })
            Assert.Null((await On(actor, "quote of gone")).Quote!.Post);
        Assert.Equal(1, (await On(carol, "public alice")).LikeCount);
        Assert.False((await On(goneAgent, "gone agent post")).CanEdit);
        Assert.False((await On(frank, "gone team post")).CanEdit);
        // A block in the other direction (olga blocks bob): bob gets no embed of olga's post, alice does.
        Assert.Null((await On(bob, "alice quotes olga")).Quote!.Post);
        Assert.NotNull((await On(alice, "alice quotes olga")).Quote!.Post);
        Assert.False((await On(aliceReadOnly, "alice hidden")).CanEdit);
        Assert.False((await On(aliceReadOnly, "alice draft")).CanEdit);
        // Viewer-specific flags stay per viewer: only dave bookmarked the lab plan.
        Assert.True((await On(dave, "lab plan")).Bookmarked);
        Assert.False((await On(carol, "lab plan")).Bookmarked);
        Assert.False((await On(labWriter, "lab plan")).Bookmarked);
        // Media URLs are signed for this viewer and bound to the credential that fetched them.
        var forBob = (await On(bob, "research plan")).Media[0].Url;
        var forToken = (await On(bobReadOnly, "research plan")).Media[0].Url;
        var forAgent = (await On(research.Agent, "research plan")).Media[0].Url;
        Assert.Contains($"v={bob.ProfileId}", forBob);
        Assert.DoesNotContain("&c=", forBob);
        Assert.Contains($"v={bob.ProfileId}", forToken);
        Assert.Contains($"c={bobReadOnly.CredentialId}", forToken);
        Assert.Contains($"v={research.Agent.ProfileId}", forAgent);
        Assert.Contains($"c={research.Agent.CredentialId}", forAgent);
        // Mentions go through VisibleProfiles(viewer): olga blocks bob, so bob doesn't get her handle as a link.
        Assert.DoesNotContain("olga", (await On(bob, "public alice")).Mentions);
        Assert.Contains("olga", (await On(alice, "public alice")).Mentions);
        Assert.Contains("erin", (await On(bob, "research plan")).Mentions);
    }

    // Full-text post search still composes ContentAccess (drafts, team-only, hidden, deleted, blocks both ways, suspended
    // and deleted authors, anonymous viewers), and odd query text (quotes, tsquery operators, SQL, LIKE wildcards)
    // neither errors nor widens what matches.
    [PostgresFact]
    public async Task SearchShowsOnlyReadablePostsAndSurvivesOddQueries()
    {
        var alice = await Person("alice");
        var bob = await Person("bob");
        var vera = await Person("vera");
        var olga = await Person("olga");
        var sam = await Person("sam");
        var dora = await Person("dora");
        var carol = await Person("carol");
        var team = await Research(alice, bob, vera);

        var visible = await Post(alice, "zebrafinch in public");
        var teamOnly = await Post(alice, team.ProfileId, "zebrafinch for the team", "team");
        await social.CreatePost(alice, new CreatePost(alice.Require(), "zebrafinch draft body", "zebrafinch draft", "article", Status: "draft"), null);
        var hidden = await Post(alice, "zebrafinch to be hidden");
        var deleted = await Post(alice, "zebrafinch to be deleted");
        var olgas = await Post(olga, "zebrafinch by olga");
        await Post(sam, "zebrafinch by sam");
        await Post(dora, "zebrafinch by dora");
        await Hide(hidden.Id);
        await social.Send(new DeletePostCommand(alice, deleted.Id));
        await social.Relate(olga, bob.Require(), "block", true);    // olga blocks bob
        await social.Relate(carol, olga.Require(), "block", true);  // carol blocks olga
        await Suspend(sam.Require());
        await DeleteAccount(dora.Require());

        async Task<HashSet<Guid>> Search(Actor actor, string q)
        {
            var feed = await social.Feed(actor, null, q, null, null, 50);
            Assert.Null(feed.NextCursor);
            return feed.Items.Select(i => i.Id).ToHashSet();
        }

        Assert.Equal(new HashSet<Guid> { visible.Id, teamOnly.Id }, await Search(bob, "zebrafinch"));
        Assert.Equal(new HashSet<Guid> { visible.Id, teamOnly.Id, olgas.Id }, await Search(alice, "zebrafinch"));
        Assert.Equal(new HashSet<Guid> { visible.Id }, await Search(carol, "zebrafinch"));
        Assert.Equal(new HashSet<Guid> { visible.Id, olgas.Id }, await Search(Actor.Anonymous, "zebrafinch"));
        Assert.Equal(new HashSet<Guid> { visible.Id, teamOnly.Id, olgas.Id }, await Search(team.Agent, "zebrafinch"));
        // The prefix form and the title of a draft find nothing more.
        Assert.Equal(new HashSet<Guid> { visible.Id, teamOnly.Id }, await Search(bob, "zebraf"));
        Assert.Empty(await Search(bob, "draft"));
        Assert.Empty(await Search(carol, "team"));
        // Odd text: never an error, never more than bob may read (visible and teamOnly are all he can read).
        var bobs = await Search(bob, "zebrafinch");
        foreach (var q in new[]
                 {
                     "zebrafinch'", "'zebrafinch", "''", "'; DROP TABLE \"Posts\"; --", "\\", "zebrafinch\\", ":*", "zebrafinch:*", "zebrafinch & !x | y",
                     "\"zebrafinch", "zebrafinch <-> in", "-zebrafinch", "or", "(", ")", "!", "&", "|", "zebrafinch:A", "%", "_", "*", "zebrafinch' | 'team",
                 })
        {
            var found = await Search(bob, q);
            Assert.True(found.IsSubsetOf(bobs), $"query {q} found more than bob may read");
        }
        // Profile search: LIKE wildcards are escaped, blocked and inactive profiles stay out.
        Assert.Empty(await social.Profiles(alice, "%"));
        // "_" is a literal underscore, not LIKE's any-character: only handles with one (the agent's) match.
        Assert.All(await social.Profiles(alice, "_"), p => Assert.Contains("_", p.Handle + p.Name));
        Assert.DoesNotContain(await social.Profiles(alice, "_"), p => p.Handle == "alice");
        Assert.Empty(await social.Profiles(alice, "\\"));
        Assert.DoesNotContain(await social.Profiles(bob, "olga"), p => p.Handle == "olga");
        Assert.DoesNotContain(await social.Profiles(alice, "sam"), p => p.Handle == "sam");
        Assert.DoesNotContain(await social.Profiles(alice, "dora"), p => p.Handle == "dora");
    }
}
