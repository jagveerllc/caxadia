using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Quote posts: the create rules and the per-viewer embed, which never reveals what the viewer can't read.
public sealed class QuoteTests : SocialTest
{
    [PostgresFact]
    public async Task QuotesFollowTheCreateRules()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var viewer = await Person("viewer");
        var owner = await Person("owner"); var outsider = await Person("outsider");
        var t = await Research(owner, alice, viewer);
        var original = await Post(bob, "Worth quoting");

        var quote = await Post(alice, "Agreed", original.Id);
        Assert.Equal((original.Id, original.Id, "instance"), (quote.Quote!.Id, quote.Quote.Post!.Id, quote.Audience));
        Assert.Equal(1, (await social.PostDetail(bob, original.Id)).Post.QuoteCount);
        Assert.Equal(original.Id, (await db.Posts.SingleAsync(p => p.Id == quote.Id)).QuoteOfId);

        // Unreadable, missing and draft content.
        var teamOnly = await Post(alice, t.ProfileId, "Team-only plans", "team");
        Assert.Equal(404, await Status(() => Post(outsider, "Leak?", teamOnly.Id)));
        Assert.Equal(404, await Status(() => Post(outsider, "Missing", Guid.NewGuid())));
        var draft = await social.CreatePost(bob, new CreatePost(bob.Require(), "Draft body", "Draft", "article", Status: "draft"), null);
        Assert.Equal(400, await Status(() => Post(bob, "Quoting my own draft", draft.Id)));
        Assert.Equal(404, await Status(() => Post(alice, "Quoting someone's draft", draft.Id)));
        // A quote is a published short post, not a reply, an article or a draft.
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Body", "Title", "article") { QuoteOfId = original.Id }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Body", "Title", "article", Status: "draft") { QuoteOfId = original.Id }, null)));

        // Team-only content: the team's people under their own names, its profile and its agents may quote it, and the quote
        // stays team-only.
        var asMyself = await Post(alice, "As myself", teamOnly.Id);
        Assert.Equal(("team", t.Workspace.Id, teamOnly.Id), (asMyself.Audience, asMyself.WorkspaceId, asMyself.Quote!.Post!.Id));
        var asTeam = await Post(alice, t.ProfileId, "As the team, asking for everyone", "instance", teamOnly.Id);
        Assert.Equal(("team", teamOnly.Id), (asTeam.Audience, asTeam.Quote!.Post!.Id));
        var byAgent = await Post(t.Agent, t.AgentProfile.Id, "As the team's agent", "instance", teamOnly.Id);
        Assert.Equal("team", byAgent.Audience);
        Assert.Equal(404, await Status(() => social.PostDetail(outsider, asTeam.Id)));
        // A team may make a team-only quote of public content.
        Assert.Equal("team", (await Post(alice, t.ProfileId, "Internal note", "team", original.Id)).Audience);
        // A viewer can read team-only content but can't publish as the team.
        Assert.Equal(403, await Status(() => Post(viewer, t.ProfileId, "Viewer", "team", teamOnly.Id)));
        // Quoting and replying at once is refused (checked last: it leaves the reply's notification unsaved).
        Assert.Equal(400, await Status(() => Post(alice, alice.Require(), "Both", replyToId: original.Id, quoteOfId: original.Id)));
    }

    [PostgresFact]
    public async Task EmbedsAreResolvedPerViewer()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var owner = await Person("owner"); var viewer = await Person("viewer"); var dave = await Person("dave");
        var t = await Research(owner, alice, viewer);
        var byBob = await Post(bob, "Bob's thought");
        var quote = await Post(alice, "Quoting Bob", byBob.Id);
        PostDto Seen(PostDetailDto detail) => detail.Post;

        // Everyone who can read the quote sees the embed while the original is readable.
        foreach (var reader in new[] { alice, bob, carol, dave })
            Assert.Equal(byBob.Id, Seen(await social.PostDetail(reader, quote.Id)).Quote!.Post!.Id);
        // A block either way: the quote stays readable, the embed is unavailable (not the post, not its text).
        await social.Relate(carol, bob.Require(), "block", true);
        await social.Relate(bob, dave.Require(), "block", true);
        foreach (var reader in new[] { carol, dave })
        {
            var view = Seen(await social.PostDetail(reader, quote.Id));
            Assert.Equal(new QuoteDto(byBob.Id, null), view.Quote);
        }
        Assert.NotNull(Seen(await social.PostDetail(alice, quote.Id)).Quote!.Post);

        // Hidden and deleted originals are unavailable to everyone, their author included.
        var hidden = await Post(bob, "Hidden later");
        var quotesHidden = await Post(alice, "Quoting", hidden.Id);
        await Hide(hidden.Id);
        var deleted = await Post(bob, "Deleted later");
        var quotesDeleted = await Post(alice, "Quoting", deleted.Id);
        await social.Send(new DeletePostCommand(bob, deleted.Id));
        foreach (var reader in new[] { alice, bob })
        {
            Assert.Null(Seen(await social.PostDetail(reader, quotesHidden.Id)).Quote!.Post);
            Assert.Null(Seen(await social.PostDetail(reader, quotesDeleted.Id)).Quote!.Post);
        }
        // An article quoted and then unpublished is unavailable too.
        var article = await social.CreatePost(bob, new CreatePost(bob.Require(), "Article body", "Article", "article"), null);
        var quotesArticle = await Post(alice, "Read this", article.Id);
        await social.EditPost(bob, article.Id, new UpdatePost("Article body", "Article", "draft"));
        Assert.Null(Seen(await social.PostDetail(bob, quotesArticle.Id)).Quote!.Post);

        // Team-only: members see the team's quote and its embed; a removed member loses both on the next request.
        var plans = await Post(alice, t.ProfileId, "Team plans", "team");
        var teamQuote = await Post(alice, t.ProfileId, "Re plans", "team", plans.Id);
        Assert.Equal(plans.Id, Seen(await social.PostDetail(viewer, teamQuote.Id)).Quote!.Post!.Id);
        Assert.DoesNotContain(teamQuote.Id, (await social.Feed(carol, null, null, null, null)).Items.Select(p => p.Id));
        await social.Leave(t.Workspace, viewer);
        Assert.Equal(404, await Status(() => social.PostDetail(viewer, teamQuote.Id)));
        Assert.Equal(404, await Status(() => social.PostDetail(viewer, plans.Id)));
    }

    [PostgresFact]
    public async Task NestingStopsAtOneLevelAndCountsOnlyReadableQuotes()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        var owner = await Person("owner"); var viewer = await Person("viewer");
        var t = await Research(owner, alice, viewer);
        var original = await Post(bob, "Original");
        var first = await Post(alice, "First quote", original.Id);
        var second = await Post(carol, "Quote of a quote", first.Id);

        var view = (await social.PostDetail(carol, second.Id)).Post;
        Assert.Equal(first.Id, view.Quote!.Post!.Id);
        Assert.Equal(new QuoteDto(original.Id, null), view.Quote.Post.Quote);

        // A team-only quote counts only for the team's members.
        await Post(alice, t.ProfileId, "Internal take", "team", original.Id);
        Assert.Equal(1, (await social.PostDetail(carol, original.Id)).Post.QuoteCount);
        Assert.Equal(2, (await social.PostDetail(viewer, original.Id)).Post.QuoteCount);
        // A quote by someone the viewer blocked doesn't count for that viewer.
        await social.Relate(carol, alice.Require(), "block", true);
        Assert.Equal(0, (await social.PostDetail(carol, original.Id)).Post.QuoteCount);
        Assert.Equal(1, (await social.PostDetail(bob, original.Id)).Post.QuoteCount);
        // Feed entries carry the same embed.
        var entry = Assert.Single((await social.Feed(bob, null, "\"quote of a quote\"", null, null)).Items);
        Assert.Equal(first.Id, entry.Quote!.Post!.Id);
    }
}
