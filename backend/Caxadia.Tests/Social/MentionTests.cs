using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Mentions;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// @mentions exist only for profiles that can read the post.
public sealed class MentionTests : SocialTest
{
    private async Task<string[]> MentionedHandles(Guid postId) =>
        await db.Mentions.Where(m => m.PostId == postId).Join(db.Profiles, m => m.ProfileId, p => p.Id, (m, p) => p.Handle!).OrderBy(h => h).ToArrayAsync();

    private async Task<string[]> MentionNotifications(Actor actor) =>
        (await social.Notifications(actor)).Where(n => n.Kind == "mention").Select(n => n.Actor.Handle!).ToArray();

    [Fact]
    public void HandlesAreParsedLikeTheClient()
    {
        Assert.Equal(["bob", "carol", "dave-2"], PostMentions.Handles("Hi @bob and @Carol, (@dave-2) again @bob"));
        Assert.Empty(PostMentions.Handles("mail me at someone@example.com, @@bob, @ab, @bob_smith, x@bob"));
        // A handle can't run past 40 characters, so a longer one is no mention at all.
        Assert.Empty(PostMentions.Handles("@" + new string('a', 41)));
        Assert.Equal(["a" + new string('b', 39)], PostMentions.Handles("@a" + new string('b', 39) + "."));
        // Hyphens are only inside one.
        Assert.Equal(["bob"], PostMentions.Handles("@bob- or @-carol"));
    }

    [PostgresFact]
    public async Task MentionsReachOnlyReadersAndAreRecomputedOnEdit()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var dave = await Person("dave"); var erin = await Person("erin");
        await social.Relate(dave, alice.Require(), "block", true);

        var post = await Post(alice, "Hello @bob @CAROL @dave @nobody-here and a@erin");
        Assert.Equal(["bob", "carol"], await MentionedHandles(post.Id));
        Assert.Equal(["bob", "carol"], post.Mentions);
        Assert.Equal(["alice"], await MentionNotifications(bob));
        Assert.Equal(["alice"], await MentionNotifications(carol));
        Assert.Empty(await social.Notifications(dave));
        Assert.Empty(await social.Notifications(erin));
        // The handles a viewer can't see aren't links for it.
        await social.Relate(erin, carol.Require(), "block", true);
        Assert.Equal(["bob"], (await social.PostDetail(erin, post.Id)).Post.Mentions);

        // A draft mentions nobody; publishing it does; an edit adds and removes mentions and notifies only new ones.
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Thanks @bob", "Draft", "article", Status: "draft"), null);
        Assert.Empty(await MentionedHandles(article.Id));
        Assert.Single(await MentionNotifications(bob));
        await social.EditPost(alice, article.Id, new UpdatePost("Thanks @bob", "Draft", "published"));
        Assert.Equal(["bob"], await MentionedHandles(article.Id));
        Assert.Equal(2, (await MentionNotifications(bob)).Length);
        await social.EditPost(alice, article.Id, new UpdatePost("Thanks @carol and @bob", "Draft"));
        await social.EditPost(alice, article.Id, new UpdatePost("Thanks @carol", "Draft"));
        Assert.Equal(["carol"], await MentionedHandles(article.Id));
        Assert.Equal(2, (await MentionNotifications(bob)).Length);
        Assert.Equal(2, (await MentionNotifications(carol)).Length);
        // Unpublishing removes the mentions; a mention notification about it is no longer shown.
        await social.EditPost(alice, article.Id, new UpdatePost("Thanks @carol", "Draft", "draft"));
        Assert.Empty(await MentionedHandles(article.Id));
        Assert.Single(await MentionNotifications(carol));
    }

    [PostgresFact]
    public async Task TeamOnlyPostsMentionOnlyTheTeam()
    {
        var owner = await Person("owner"); var bob = await Person("bob"); var viewer = await Person("viewer"); var carol = await Person("carol");
        var t = await Research(owner, bob, viewer);
        var post = await Post(owner, t.ProfileId, "For @bob and @carol, cc @research-bot", "team");
        Assert.Equal(["bob", "research-bot"], await MentionedHandles(post.Id));
        Assert.Empty(await social.Notifications(carol));
        // Bob hears about his own mention, and as a member about the team agent's; both come from the team profile.
        var toBob = (await social.Notifications(bob)).Select(n => (n.Kind, n.Actor.Handle, n.AddresseeId, n.WorkspaceId)).OrderBy(n => n.WorkspaceId.HasValue).ToList();
        Assert.Equal([("mention", "research", bob.Require(), (Guid?)null), ("mention", "research", t.AgentProfile.Id, (Guid?)t.Workspace.Id)], toBob);
        Assert.Single(await social.Notifications(t.Agent));

        // The team's agent mentions the team in a team-only post: every human member but the poster hears about it.
        var byAgent = await Post(t.Agent, t.AgentProfile.Id, "Summary for @research", "team");
        Assert.Equal(["research"], await MentionedHandles(byAgent.Id));
        foreach (var member in new[] { owner, bob, viewer })
            Assert.Contains(await social.Notifications(member), n => n.Kind == "mention" && n.PostId == byAgent.Id && n.Actor.Handle == "research-bot");

        // A removed agent no longer reads the team's posts, so it can't be mentioned in them.
        await social.Send(new RemoveAgentCommand(owner, t.Slug, t.AgentProfile.Id));
        var later = await Post(owner, t.ProfileId, "Ping @research-bot", "team");
        Assert.Empty(await MentionedHandles(later.Id));
    }

    [PostgresFact]
    public async Task OnlyTheFirstTenNewMentionsNotify()
    {
        var alice = await Person("alice");
        var people = new List<Actor>();
        for (var i = 0; i < 12; i++) people.Add(await Person($"person-{i:00}"));
        var body = string.Join(" ", Enumerable.Range(0, 12).Select(i => $"@person-{i:00}"));
        var post = await Post(alice, body);
        Assert.Equal(12, (await MentionedHandles(post.Id)).Length);
        Assert.Equal(10, await db.Notifications.CountAsync(n => n.Kind == "mention" && n.PostId == post.Id));
        Assert.Empty(await social.Notifications(people[10]));
        Assert.Single(await social.Notifications(people[9]));
    }

    private async Task<string[]> Offered(Actor actor, string author, string? query, string? handles = null, Guid? team = null) =>
        (await social.Send(new ListMentionsQuery(actor, author, team, query, handles))).Select(p => p.Handle!).ToArray();

    [PostgresFact]
    public async Task WritingOffersWhoeverCouldReadThePostFollowedFirst()
    {
        var alice = await Person("alice"); var ann = await Person("ann"); var andy = await Person("andy"); var zoe = await Person("zoe");
        var member = await Person("anton"); var viewer = await Person("vera");
        var team = await Research(alice, member, viewer);
        await db.Profiles.Where(p => p.Id == zoe.ProfileId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Name, "Zoe An_derson"));
        await Follow(alice, zoe.Require());

        Assert.Equal(["zoe", "andy", "ann", "anton"], await Offered(alice, alice.Require(), "AN"));  // A word of the name counts too
        Assert.Equal(["zoe"], await Offered(alice, alice.Require(), "an_"));                          // No wildcards
        Assert.Empty(await Offered(alice, alice.Require(), "alice"));                                 // Not oneself
        // Only the team reads its own conversations, whether one writes there as oneself or as the team.
        Assert.Equal(["anton"], await Offered(alice, alice.Require(), "an", team: team.Workspace.Id));
        Assert.Equal(["anton"], await Offered(alice, team.Workspace.ExternalId, "an", team: team.Workspace.Id));
        Assert.Equal(404, await Status(() => Offered(ann, ann.Require(), "an", team: team.Workspace.Id)));
        // Finished handles: the ones that would be mentioned.
        Assert.Equal(["ann", "zoe"], await Offered(alice, alice.Require(), null, "zoe,Ann,nobody-here"));
        Assert.Equal(["vera"], await Offered(alice, team.Workspace.ExternalId, null, "vera,ann", team.Workspace.Id));

        await social.Relate(ann, alice.Require(), "block", true);
        await Suspend(andy.Require());
        Assert.Equal(["zoe", "anton"], await Offered(alice, alice.Require(), "an"));
        Assert.Empty(await Offered(alice, alice.Require(), null, "ann,andy"));

        Assert.Equal(403, await Status(() => Offered(alice, zoe.Require(), "an")));                   // Not as someone else
        Assert.Equal(400, await Status(() => Offered(alice, alice.Require(), " ")));
        Assert.Equal(400, await Status(() => Offered(alice, alice.Require(), "an", "ann")));
    }
}
