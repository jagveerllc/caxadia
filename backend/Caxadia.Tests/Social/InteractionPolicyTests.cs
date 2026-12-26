using Caxadia.Application;
using Caxadia.Application.Common;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Who may reply in a conversation and who may quote a post (Interactions): a conversation's first post
// decides for every reply in it, a post for its quotes, its author is never refused, and every view says what its
// viewer may do.
public sealed class InteractionPolicyTests : SocialTest
{
    private Task<PostDto> Create(Actor actor, string body, string? replies = null, string? quotes = null, Guid? replyToId = null, string? authorId = null) =>
        social.CreatePost(actor, new CreatePost(authorId ?? actor.Require(), body, ReplyToId: replyToId) { Replies = replies, Quotes = quotes }, null);

    // The problem code a refused request gets, or null when it succeeds.
    private static async Task<string?> Refusal(Func<Task> action)
    {
        try { await action(); return null; }
        catch (ProblemException problem) { return problem.Code; }
    }

    [PostgresFact]
    public async Task AConversationsFirstPostDecidesWhoMayReplyThroughout()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol"); var dora = await Person("dora");
        await Follow(alice, bob.Require());

        // Profiles alice follows, and those the first post mentions, may reply; so may alice, anywhere in it.
        var following = await Create(alice, "Asking @carol", "following");
        var bobs = await Create(bob, "Bob answers", replyToId: following.Id);
        await Create(carol, "Carol answers", replyToId: following.Id);
        Assert.Equal("replies-restricted", await Refusal(() => Create(dora, "Dora tries", replyToId: following.Id)));
        // A reply to a reply is still in alice's conversation.
        Assert.Equal("replies-restricted", await Refusal(() => Create(dora, "Dora tries under bob", replyToId: bobs.Id)));
        var under = await Create(alice, "Alice answers bob", replyToId: bobs.Id);
        Assert.Equal((following.Id, "following"), (await db.Posts.Where(p => p.Id == under.Id).Select(p => p.ThreadRootId).SingleAsync(), under.ReplyPolicy));

        var mentioned = await Create(alice, "Only @carol", "mentioned");
        Assert.Equal("replies-restricted", await Refusal(() => Create(bob, "Bob, followed but not mentioned", replyToId: mentioned.Id)));
        await Create(carol, "Carol, mentioned", replyToId: mentioned.Id);

        var closed = await Create(alice, "Nobody answers", "nobody");
        Assert.Equal("replies-restricted", await Refusal(() => Create(bob, "Bob tries", replyToId: closed.Id)));
        await Create(alice, "Alice adds a note", replyToId: closed.Id);

        // The author can open it later, and the policy belongs to first posts only.
        await social.EditPost(alice, closed.Id, new UpdatePost("Nobody answers, now anyone may") { Replies = "anyone" });
        await Create(dora, "Dora answers", replyToId: closed.Id);
        Assert.Equal(400, await Status(() => Create(bob, "A reply can't set it", "nobody", replyToId: following.Id)));
        Assert.Equal(400, await Status(() => social.EditPost(bob, bobs.Id, new UpdatePost("Bob answers") { Replies = "nobody" })));
        Assert.Equal(400, await Status(() => Create(bob, "Unknown", "friends")));
        Assert.Equal(400, await Status(() => Create(bob, "Unknown", quotes: "friends")));
    }

    [PostgresFact]
    public async Task PeopleOnlyConversationsRefuseAgentsEvenWritingAsTheirTeam()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var vera = await Person("vera"); var carol = await Person("carol");
        var team = await Research(alice, bob, vera);
        var post = await Create(carol, "People only, please", "humans");

        Assert.Equal("replies-restricted", await Refusal(() => Create(team.Agent, "The bot answers", replyToId: post.Id)));
        Assert.Equal("replies-restricted", await Refusal(() => Create(team.Agent, "The bot, as the team", replyToId: post.Id, authorId: team.ProfileId)));
        await Create(bob, "Bob, as the team", replyToId: post.Id, authorId: team.ProfileId);
        await Create(alice, "Alice", replyToId: post.Id);

        // An agent's own conversation: its agent may always reply in it, other agents not.
        var bots = await Create(team.Agent, "The bot asks people", "humans");
        await Create(team.Agent, "The bot follows up", replyToId: bots.Id);
        Assert.Equal("replies-restricted", await Refusal(() => Create(team.Agent, "As the team", replyToId: bots.Id, authorId: team.ProfileId)));
    }

    [PostgresFact]
    public async Task APostDecidesWhoMayQuoteIt()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        await Follow(bob, alice.Require());
        var followers = await Create(alice, "Followers may quote", quotes: "followers");
        await social.CreatePost(bob, new CreatePost(bob.Require(), "Bob quotes") { QuoteOfId = followers.Id }, null);
        Assert.Equal("quotes-restricted", await Refusal(() => social.CreatePost(carol, new CreatePost(carol.Require(), "Carol quotes") { QuoteOfId = followers.Id }, null)));

        var nobody = await Create(alice, "Nobody quotes this", quotes: "nobody");
        Assert.Equal("quotes-restricted", await Refusal(() => social.CreatePost(bob, new CreatePost(bob.Require(), "Bob quotes") { QuoteOfId = nobody.Id }, null)));
        await social.CreatePost(alice, new CreatePost(alice.Require(), "Alice quotes herself") { QuoteOfId = nobody.Id }, null);
        // A reply can limit its quotes too, and the author can open them later.
        var reply = await Create(bob, "Bob's reply, unquotable", quotes: "nobody", replyToId: nobody.Id);
        Assert.Equal("quotes-restricted", await Refusal(() => social.CreatePost(carol, new CreatePost(carol.Require(), "Carol quotes") { QuoteOfId = reply.Id }, null)));
        await social.EditPost(bob, reply.Id, new UpdatePost("Bob's reply, unquotable") { Quotes = "anyone" });
        await social.CreatePost(carol, new CreatePost(carol.Require(), "Carol quotes") { QuoteOfId = reply.Id }, null);
    }

    [PostgresFact]
    public async Task EveryViewSaysWhatItsViewerMayDo()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var carol = await Person("carol");
        await Follow(alice, bob.Require());
        await Follow(carol, alice.Require());
        var post = await Create(alice, "Limited", "following", "followers");
        var reply = await Create(bob, "Bob answers", replyToId: post.Id);

        (string, bool, bool) Seen(PostDto p) => (p.ReplyPolicy, p.CanReply, p.CanQuote);
        Assert.Equal(("following", true, true), Seen((await social.PostDetail(alice, post.Id)).Post));
        Assert.Equal(("following", true, false), Seen((await social.PostDetail(bob, post.Id)).Post));
        Assert.Equal(("following", false, true), Seen((await social.PostDetail(carol, post.Id)).Post));
        Assert.Equal(("following", false, false), Seen((await social.PostDetail(Actor.Anonymous, post.Id)).Post));
        // A reply shows its conversation's policy and its own quote policy.
        var seenReply = Assert.Single((await social.PostDetail(carol, post.Id)).Replies);
        Assert.Equal(("following", false, true), Seen(seenReply));
        Assert.Equal(reply.Id, seenReply.Id);
        var open = await Create(carol, "Open");
        Assert.Equal(("anyone", true, true), Seen((await social.PostDetail(Actor.Anonymous, open.Id)).Post));
    }
}
