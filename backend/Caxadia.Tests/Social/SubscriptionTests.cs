using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Hearing of each new article by somebody. That an unseen notification becomes an email is UnseenNotificationsTests'.
public sealed class SubscriptionTests : SocialTest
{
    private Task Subscribe(Actor actor, string handle, bool on = true) => social.Send(new SetSubscriptionCommand(actor, handle, on));
    private async Task<string[]> Listed(Actor actor) => [.. (await social.Send(new ListSubscriptionsQuery(actor))).Items.Select(p => p.Handle!)];

    private Task<PostDto> Article(Actor actor, string title, string? author = null, string status = "published", string audience = "instance", string body = "Text") =>
        social.CreatePost(actor, new CreatePost(author ?? actor.Require(), body, title, "article", audience, status), null);

    private async Task<string[]> Heard(Actor actor) => [.. (await social.Notifications(actor)).Select(n => $"{n.Text} {n.Quote}")];

    [PostgresFact]
    public async Task ASubscriberHearsOfEachArticleOnceAndOfNothingElse()
    {
        var (ada, ben, cyd) = (await Person("ada"), await Person("ben"), await Person("cyd"));
        await Subscribe(ben, "ada");
        await Subscribe(ben, "ada");   // Again changes nothing
        Assert.True((await Profile(ben, "ada")).Subscribed);
        Assert.False((await Profile(cyd, "ada")).Subscribed);
        Assert.Equal(["ada"], await Listed(ben));

        await Post(ada, "A short post");
        var draft = await Article(ada, "Bread", status: "draft");
        Assert.Empty(await Heard(ben));
        await social.EditPost(ada, draft.Id, new UpdatePost("Text", "Bread", "published"));
        await social.EditPost(ada, draft.Id, new UpdatePost("More text", "Bread again"));
        Assert.Equal(["Ada published an article. Bread again"], await Heard(ben));
        Assert.Empty(await Heard(cyd));
        Assert.Empty(await Heard(ada));

        await Subscribe(ben, "ada", false);
        await Subscribe(ben, "ada", false);   // Nor this
        await Article(ada, "Butter");
        Assert.Single(await Heard(ben));
        Assert.Empty(await Listed(ben));
    }

    [PostgresFact]
    public async Task WhoeverIsMentionedHearsOfThat()
    {
        var (ada, ben) = (await Person("ada"), await Person("ben"));
        await Subscribe(ben, "ada");
        await Article(ada, "Bread", body: "With thanks to @ben");
        Assert.Equal(["Ada mentioned you. Bread"], await Heard(ben));
    }

    [PostgresFact]
    public async Task ATeamsOwnArticlesReachItsMembersOnly()
    {
        var (ada, ben, cyd, dan) = (await Person("ada"), await Person("ben"), await Person("cyd"), await Person("dan"));
        var team = await Research(ada, ben, cyd);
        foreach (var reader in new[] { ada, ben, dan }) await Subscribe(reader, "research");
        await Subscribe(dan, "research-bot");
        await Article(ada, "Inside", team.ProfileId, audience: "team");
        await Article(ada, "Outside", team.ProfileId);
        await Article(team.Agent, "By the agent", team.AgentProfile.Id);
        Assert.Equal(["Research published an article. Outside", "Research published an article. Inside"], await Heard(ben));
        Assert.Equal(["Research bot published an article. By the agent", "Research published an article. Outside"], await Heard(dan));
        Assert.Empty(await Heard(ada));   // Who published it isn't told
    }

    [PostgresFact]
    public async Task ABlockHidesItAndTheSubscriptionCanStillEnd()
    {
        var (ada, ben) = (await Person("ada"), await Person("ben"));
        await Subscribe(ben, "ada");
        await social.Relate(ada, ben.Require(), "block", true);
        await Article(ada, "Bread");
        Assert.Empty(await Heard(ben));
        Assert.Empty(await Listed(ben));
        await Subscribe(ben, "ada", false);
        Assert.False(await db.Subscriptions.AnyAsync());
    }

    [PostgresFact]
    public async Task OnlyAPersonSubscribesToSomebodyElse()
    {
        var (ada, ben, cyd) = (await Person("ada"), await Person("ben"), await Person("cyd"));
        var team = await Research(ada, ben, cyd);
        Assert.Equal(403, await Status(() => Subscribe(team.Agent, "ada")));
        Assert.Equal(400, await Status(() => Subscribe(ada, "ada")));
        Assert.Equal(404, await Status(() => Subscribe(ada, "nobody")));
        Assert.Equal(401, await Status(() => Listed(Actor.Anonymous)));
    }
}
