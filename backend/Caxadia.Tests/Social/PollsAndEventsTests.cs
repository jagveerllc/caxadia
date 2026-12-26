using Caxadia.Application;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

public sealed class PollsAndEventsTests : SocialTest
{
    private static readonly DateTimeOffset Soon = new(DateTimeOffset.UtcNow.AddDays(3).UtcDateTime.Date, TimeSpan.Zero);

    private Task<PostDto> Ask(Actor actor, SavePoll? poll = null, SaveEvent? planned = null, string status = "published", string? replyTo = null) =>
        social.CreatePost(actor, new CreatePost(actor.Require(), "What do you say?", Status: status, ReplyToId: replyTo is null ? null : Guid.Parse(replyTo)) { Poll = poll, Event = planned }, null);

    private Task<PostDto> Vote(Actor actor, Guid post, int choice) => social.Send(new VoteCommand(actor, post, choice));

    private async Task<PostDto> Read(Actor actor, Guid post) => (await social.PostDetail(actor, post)).Post;

    private static int?[] Votes(PostDto post) => [.. post.Poll!.Options.Select(o => o.VoteCount)];

    // As if it was published, or took place, this long ago.
    private async Task Age(Guid post, TimeSpan by)
    {
        await db.Posts.Where(p => p.Id == post).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishedAt, p => p.PublishedAt - by).SetProperty(p => p.EventAt, p => p.EventAt - by));
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task APollCountsOneVoteOfEachPersonAndShowsThemToWhoeverVoted()
    {
        var (ada, ben, cyd, dan) = (await Person("ada"), await Person("ben"), await Person("cyd"), await Person("dan"));
        var post = await Ask(ada, new(["Lake", " Hills ", "Coast"], 3));
        Assert.Equal(["Lake", "Hills", "Coast"], post.Poll!.Options.Select(o => o.Text));
        Assert.Equal(post.PublishedAt!.Value.AddDays(3), post.Poll.EndsAt);
        Assert.Equal([0, 0, 0], Votes(post));                                           // Its author always sees them

        var voted = await Vote(ben, post.Id, 1);
        Assert.Equal((1, 1), (voted.Poll!.Choice, voted.Poll.VoteCount));
        Assert.Equal([0, 1, 0], Votes(voted));
        Assert.Equal(200, await Status(() => Vote(ben, post.Id, 1)));                   // A double click
        Assert.Equal(409, await Status(() => Vote(ben, post.Id, 2)));
        Assert.Equal(400, await Status(() => Vote(cyd, post.Id, 3)));
        await Vote(cyd, post.Id, 0);

        var before = await Read(dan, post.Id);
        Assert.Equal(2, before.Poll!.VoteCount);
        Assert.Equal([null, null, null], Votes(before));
        Assert.Null(before.Poll.Choice);
        Assert.Equal((0, 0), (before.LikeCount, before.RepostCount));
        Assert.Equal(400, await Status(() => social.Send(new ListReactionsQuery(ada, post.Id, "vote"))));   // Not even for its author
        Assert.DoesNotContain(await social.Notifications(ada), n => n.PostId == post.Id);

        await Suspend(cyd.Require());
        Assert.Equal([0, 1, 0], Votes(await Read(ada, post.Id)));
        await Age(post.Id, TimeSpan.FromDays(3));
        Assert.Equal([0, 1, 0], Votes(await Read(dan, post.Id)));
        Assert.Equal(409, await Status(() => Vote(dan, post.Id, 0)));
    }

    [PostgresFact]
    public async Task OnlyPeopleAnswerAndOnlyWhatTheyCanRead()
    {
        var (ada, ben, cyd, dan) = (await Person("ada"), await Person("ben"), await Person("cyd"), await Person("dan"));
        var team = await Research(ada, ben, cyd);
        var poll = await social.CreatePost(ada, new CreatePost(ada.Require(), "Lunch?", Audience: "team") { TeamId = team.Workspace.Id, Poll = new(["Soup", "Salad"]) }, null);
        var open = await Ask(ada, planned: new(Soon));
        Assert.Equal(1, (await Vote(cyd, poll.Id, 1)).Poll!.VoteCount);
        Assert.Equal(404, await Status(() => Vote(dan, poll.Id, 1)));
        Assert.Equal(403, await Status(() => Vote(team.Agent, poll.Id, 1)));
        Assert.Equal(403, await Status(() => social.React(team.Agent, open.Id, "coming", true)));
        Assert.Equal(400, await Status(() => Vote(ben, open.Id, 0)));                   // No poll
        Assert.Equal(409, await Status(() => social.React(ben, poll.Id, "coming", true)));   // No event
        var draft = await Ask(ada, new(["Yes", "No"]), status: "draft");
        Assert.Null(draft.Poll!.EndsAt);
        Assert.Equal(404, await Status(() => Vote(ada, draft.Id, 0)));
    }

    [PostgresFact]
    public async Task WhoComesToAnEventIsListedAndHearsWhenItMoves()
    {
        var (ada, ben, cyd) = (await Person("ada"), await Person("ben"), await Person("cyd"));
        var post = await Ask(ada, planned: new(Soon, Soon.AddHours(2), " By the lake "));
        Assert.Equal(new EventDto(Soon, Soon.AddHours(2), "By the lake", 0, false, false), post.Event);
        await social.React(ben, post.Id, "coming", true);
        await social.React(cyd, post.Id, "coming", true);
        await social.React(ben, post.Id, "like", true);
        var seen = await Read(ben, post.Id);
        Assert.Equal((2, true, 1), (seen.Event!.ComingCount, seen.Event.Coming, seen.LikeCount));
        Assert.Equal(["ben", "cyd"], (await social.Send(new ListReactionsQuery(ada, post.Id, "coming"))).Items.Select(p => p.Handle).Order());
        Assert.Contains((await social.Notifications(ada)).Select(n => n.Text), t => t is "Ben and Cyd will come to your event." or "Cyd and Ben will come to your event.");
        await social.React(cyd, post.Id, "coming", false);

        var moved = await social.EditPost(ada, post.Id, new(null) { Event = new(Soon.AddDays(1), null, "By the lake") });
        Assert.NotNull(moved.EditedAt);
        await social.EditPost(ada, post.Id, new(null) { Event = new(Soon.AddDays(1), null, "At the station") });
        await social.EditPost(ada, post.Id, new("The same, in other words") { Event = new(Soon.AddDays(1), null, "At the station") });
        Assert.Equal(["Ada changed the time or place of an event that you are coming to."], (await social.Notifications(ben)).Select(n => n.Text));   // Once until he reads it
        Assert.Empty(await social.Notifications(cyd));

        await Age(post.Id, TimeSpan.FromDays(5));
        Assert.True((await Read(ben, post.Id)).Event!.Over);
        Assert.Equal(409, await Status(() => social.React(cyd, post.Id, "coming", true)));
        await social.React(ben, post.Id, "coming", false);
        Assert.Equal(0, (await Read(ben, post.Id)).Event!.ComingCount);
    }

    [PostgresFact]
    public async Task APostAsksOneThingAndAPublishedPollStaysAsItIs()
    {
        var ada = await Person("ada");
        Task<int> Refused(SavePoll? poll = null, SaveEvent? planned = null, string? replyTo = null) => Status(() => Ask(ada, poll, planned, replyTo: replyTo));
        Assert.Equal(400, await Refused(new(["Only one"])));
        Assert.Equal(400, await Refused(new(["Yes", "yes"])));
        Assert.Equal(400, await Refused(new(["1", "2", "3", "4", "5"])));
        Assert.Equal(400, await Refused(new(["Yes", new string('x', 61)])));
        Assert.Equal(400, await Refused(new(["Yes", "No"], 15)));
        Assert.Equal(400, await Refused(new(["Yes", "No"]), new(Soon)));
        Assert.Equal(400, await Refused(planned: new(DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal(400, await Refused(planned: new(Soon, Soon)));
        var post = await Ask(ada, new(["Yes", "No"]));
        Assert.Equal(400, await Refused(new(["Yes", "No"]), replyTo: post.Id.ToString()));

        Task<int> Change(SavePoll? poll = null, SaveEvent? planned = null) => Status(() => social.EditPost(ada, post.Id, new("Other words") { Poll = poll, Event = planned }));
        Assert.Equal(200, await Change());
        Assert.Equal(200, await Change(new(["Yes", "No"])));
        Assert.Equal(409, await Change(new(["Yes", "Never"])));
        Assert.Equal(409, await Change(new([])));
        Assert.Equal(409, await Change(planned: new(Soon)));

        // A draft can still ask something else, or nothing.
        var draft = await Ask(ada, new(["Yes", "No"]), status: "draft");
        var planned = await social.EditPost(ada, draft.Id, new(null) { Poll = new([]), Event = new(Soon) });
        Assert.Equal((true, Soon), (planned.Poll is null, planned.Event!.StartsAt));
        Assert.Null((await social.EditPost(ada, draft.Id, new(null) { Event = new(null) })).Event);
    }
}
