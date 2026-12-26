using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Application.Tags;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Email;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// "Since you were last here" on Home, and the summary by email that is made of the same posts.
public sealed class HighlightTests : SocialTest
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private Actor ada = null!, ben = null!, cyd = null!;

    private async Task World()
    {
        (ada, ben, cyd) = (await Person("ada"), await Person("ben"), await Person("cyd"));
        await Follow(ada, ben.Require());
    }

    private async Task<PostDto> Posted(Actor actor, string body, double hoursAgo, params Actor[] likes)
    {
        var post = await Post(actor, body);
        await At(post.Id, hoursAgo);
        foreach (var person in likes) await social.React(person, post.Id, "like", true);
        return post;
    }

    private Task At(Guid post, double hoursAgo) =>
        db.Posts.Where(p => p.Id == post).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishedAt, Now.AddHours(-hoursAgo)));

    private async Task<string[]> Missed(double hours = 24, int limit = 3) =>
        [.. (await social.Send(new GetHighlightsQuery(ada, Now.AddHours(-hours), Limit: limit))).Select(p => p.Body)];

    private Task<Digest?> Summary(DigestPeriod period = DigestPeriod.Daily, string sub = "ada") =>
        social.Create<DigestWriter>().WriteAsync(sub, new(period, Now.AddDays(-1), Now), default);

    [PostgresFact]
    public async Task TheMostDiscussedPostsOfThoseTheyFollowComeFirst()
    {
        await World();
        await Posted(ben, "Before", 30, ada, cyd);
        await Posted(ben, "Quiet", 1);
        await Posted(ben, "Liked", 9, cyd);
        var asked = await Posted(ben, "Who comes along?", 8);
        await Post(cyd, cyd.Require(), "I do", replyToId: asked.Id);
        await Post(ada, ada.Require(), "Me too", replyToId: asked.Id);
        await Posted(cyd, "From someone they don't follow", 2, ben);
        await Posted(ada, "Their own", 2, ben, cyd);
        Assert.Equal(["Who comes along?", "Liked", "Quiet"], await Missed());
        Assert.Equal(["Who comes along?"], await Missed(limit: 1));
        Assert.Equal(["Who comes along?", "Before", "Liked", "Quiet"], await Missed(48, 10));
        Assert.Equal(400, await Status(() => Missed(limit: 11)));
    }

    [PostgresFact]
    public async Task ItKeepsOutWhatTheyMayNotOrDoNotWantToSee()
    {
        await World();
        await Posted(ben, "About football", 1, cyd);
        var hidden = await Posted(ben, "Hidden", 1, cyd);
        await Hide(hidden.Id);
        var gone = await Posted(ben, "Deleted", 1, cyd);
        await social.Send(new DeletePostCommand(ben, gone.Id));
        await Posted(ben, "Kept", 1);
        await social.Send(new AddMutedWordCommand(ada, new("football", null)));
        Assert.Equal(["Kept"], await Missed());
        await social.Mute(ada, ben.Require());
        Assert.Empty(await Missed());
    }

    [PostgresFact]
    public async Task ATeamsConversationsAreForItsPeople()
    {
        await World();
        var team = await Research(cyd, ben, await Person("vera"));
        var talk = await social.CreatePost(cyd, new CreatePost(cyd.Require(), "Lunch?", Audience: "team") { TeamId = team.Workspace.Id }, null);
        await At(talk.Id, 1);
        Assert.Empty(await Missed());
        await social.Join(team.Workspace, ada, "Viewer");
        Assert.Equal(["Lunch?"], await Missed());
    }

    [PostgresFact]
    public async Task TheSummaryListsThemWithWhatHappened()
    {
        await World();
        Assert.Null(await Summary());
        var post = await Posted(ben, "Who comes along?", 8, ada, cyd);
        await Post(cyd, cyd.Require(), "I do", replyToId: post.Id);
        await Post(cyd, "Hello @ada");
        var summary = await Summary();
        Assert.Equal(("Today on Caxadia", "The most discussed posts by those you follow and in your teams. One new notification waits for you, too."), (summary!.Subject, summary.Intro));
        Assert.Equal(new EmailItem("Ben posted", "Who comes along?\n1 reply, 2 likes", $"{TestApps.PublicUrl}/posts/{post.Id}"), Assert.Single(summary.Items));
        Assert.Equal("This week on Caxadia", (await Summary(DigestPeriod.Weekly))!.Subject);

        Assert.Null(await Summary(sub: "nobody"));
        await Suspend(ada.Require());
        Assert.Null(await Summary());
    }
}
