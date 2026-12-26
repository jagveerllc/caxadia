using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests.Social;

// What the shared packages can email someone who hasn't seen their notifications. When they do is tested there.
public sealed class UnseenNotificationsTests : SocialTest
{
    private readonly TestClock clock = new();
    private readonly FakeWeb web = new();
    private ServiceProvider services = null!;
    private Actor ada = null!, ben = null!;
    private Guid post;

    private async Task World()
    {
        (ada, ben) = (await Person("ada"), await Person("ben"));
        services = web.Services(connection, accounts, clock);
        post = await Write(ada, "Who has a spare ladder?");
    }

    private async Task<T> Send<T>(IRequest<T> request)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task<Guid> Write(Actor actor, string body, Guid? replyTo = null, string audience = "instance", string? author = null) =>
        (await Send(new CreatePostCommand(actor, new CreatePost(author ?? actor.Require(), body, Audience: audience, ReplyToId: replyTo), null))).Id;

    // Somebody else answers, so that nothing repeats within a day.
    private async Task Answer(string body) => await Write(await Person("p" + Guid.NewGuid().ToString("N")[..8]), body, post);

    private async Task Open()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new SeeNotificationsCommand(ada));
    }

    /// <summary>Whom an email that is written this much later may be for, and what it would say.</summary>
    private async Task<string[]> Unseen(TimeSpan later)
    {
        clock.Advance(later);
        await using var scope = services.CreateAsyncScope();
        var notifications = ActivatorUtilities.CreateInstance<UnseenNotifications>(scope.ServiceProvider);
        var (from, to) = (clock.GetUtcNow() - TimeSpan.FromDays(2), clock.GetUtcNow());
        var lines = new List<string>();
        foreach (var person in await notifications.PeopleAsync(from, to, default))
            foreach (var item in await notifications.ReadAsync(person.Sub, person.MailedAt ?? from, to, default))
                lines.Add($"{person.Sub}: {item.Text}{(item.Place is null ? "" : $" ({item.Place})")}");
        return [.. lines.Order()];
    }

    private static TimeSpan Minutes(int count) => TimeSpan.FromMinutes(count);

    [PostgresFact]
    public async Task ItIsWhatSomebodyDidThatConcernsThem()
    {
        await World();
        await Write(ben, "I have one, ask me tomorrow.", post);
        await social.React(ben, post, "like", true);   // Nobody waits for an answer to a like
        Assert.Equal(["ada: Ben replied to your post."], await Unseen(Minutes(1)));
        await using var scope = services.CreateAsyncScope();
        var notifications = ActivatorUtilities.CreateInstance<UnseenNotifications>(scope.ServiceProvider);
        var item = Assert.Single(await notifications.ReadAsync("ada", clock.GetUtcNow().AddDays(-1), clock.GetUtcNow(), default));
        Assert.Equal(("I have one, ask me tomorrow.", $"/posts/{(await db.Posts.SingleAsync(p => p.ReplyToId == post)).Id}"), (item.Quote, item.Url));

        await notifications.SetMailedAsync("ada", clock.GetUtcNow(), default);
        clock.Advance(Minutes(1));
        await Answer("So have I.");
        Assert.Matches("^ada: P[0-9a-f]{8} replied to your post.$", Assert.Single(await Unseen(Minutes(1))));
    }

    [PostgresFact]
    public async Task WhatWasReadIsNotAmongIt()
    {
        await World();
        await Write(ben, "I have one.", post);
        await Send(new MarkNotificationsReadCommand(ada, null));
        Assert.Empty(await Unseen(Minutes(1)));
        await Answer("So have I.");
        await Open();
        await using var scope = services.CreateAsyncScope();
        var reader = Assert.Single(await ActivatorUtilities.CreateInstance<UnseenNotifications>(scope.ServiceProvider).PeopleAsync(clock.GetUtcNow().AddDays(-1), clock.GetUtcNow(), default));
        Assert.True(reader.SeenAt >= reader.LatestAt);   // So the packages send none
    }

    [PostgresFact]
    public async Task ThereIsNothingForWhoLeftOrIsSuspended()
    {
        await World();
        await Write(ben, "I have one.", post);
        await Suspend(ada.Require());
        Assert.Empty(await Unseen(Minutes(1)));
        await Unsuspend(ada.Require());
        Assert.Single(await Unseen(Minutes(1)));
        await DeleteAccount(ada.Require());
        Assert.Empty(await Unseen(Minutes(1)));
    }

    [PostgresFact]
    public async Task ItNamesTheTeamAndTellsNobodyWhoLeftIt()
    {
        await World();
        var cyd = await Person("cyd");
        var team = await Research(ben, cyd, await Person("vera"));
        await social.Join(team.Workspace, ada, "Member");
        var talk = (await Send(new CreatePostCommand(ben, new CreatePost(ben.Require(), "Lunch on Friday?", Audience: "team") { TeamId = team.Workspace.Id }, null))).Id;
        await Write(ada, "Yes!", talk);
        Assert.Equal(["ben: Ada replied to your post. (Research)"], await Unseen(Minutes(1)));
        await Write(cyd, "Me too.", talk);
        Assert.Contains("ada: Cyd replied in a conversation. (Research)", await Unseen(Minutes(1)));

        // She left in Accounts. The app hears of it only when it asks.
        accounts.SetRole(team.Workspace.ExternalId, "ada", null);
        Assert.DoesNotContain(await Unseen(TimeSpan.FromHours(1)), line => line.StartsWith("ada:", StringComparison.Ordinal));
    }
}
