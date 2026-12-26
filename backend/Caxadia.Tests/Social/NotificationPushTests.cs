using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests.Social;

// What waits for a person's devices. The shared package's own tests say how it gets there.
public sealed class NotificationPushTests : SocialTest
{
    private readonly TestClock clock = new();
    private readonly FakeWeb web = new();
    private ServiceProvider services = null!;
    private Actor ada = null!, ben = null!;
    private Guid post;

    private async Task World(string on = "true")
    {
        (ada, ben) = (await Person("ada"), await Person("ben"));
        services = web.Services(connection, accounts, clock, new ConfigurationBuilder().AddInMemoryCollection([new("Features:push", on)]).Build());
        post = await Write(ada, "Who has a spare ladder?");
        foreach (var person in new[] { "ada", "ben" })
            await db.Database.ExecuteSqlAsync($"""INSERT INTO "PushDevices" ("Id", "Subject", "AddressHash", "Subscription", "ChangedAt") VALUES ({Guid.NewGuid()}, {person}, {person}, '', now())""");
    }

    // With the services' clock, unlike the base class's own.
    private async Task<T> Send<T>(IRequest<T> request)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request);
    }

    private async Task<Guid> Write(Actor actor, string body, Guid? replyTo = null) =>
        (await Send(new CreatePostCommand(actor, new CreatePost(actor.Require(), body, ReplyToId: replyTo), null))).Id;

    /// <summary>What this run has for whom.</summary>
    private async Task<string[]> Run(int seconds = 30)
    {
        clock.Advance(TimeSpan.FromSeconds(seconds));
        await services.Run<NotificationPushJob>();
        var posts = await db.Database.SqlQuery<string>($"""SELECT d."Subject" || ': ' || p."Message" AS "Value" FROM "PushPosts" p JOIN "PushDevices" d ON d."Id" = p."DeviceId" """).ToListAsync();
        await db.Database.ExecuteSqlAsync($"""DELETE FROM "PushPosts" """);
        return [.. posts.Select(p => p.Split(": ", 2)).Select(p => $"{p[0]}: {JsonSerializer.Deserialize<JsonElement>(p[1]).GetProperty("text").GetString()}").Order()];
    }

    [PostgresFact]
    public async Task ItTellsSomebodysDevicesOnce()
    {
        await World();
        await Write(ben, "I have one.", post);
        await social.React(ben, post, "like", true);   // Nobody waits for an answer to a like
        Assert.Equal(["ada: Ben replied to your post."], await Run());
        Assert.Empty(await Run());

        await Write(await Person("cyd"), "Me too.", post);
        Assert.Equal(["ada: Cyd replied to your post."], await Run());
    }

    [PostgresFact]
    public async Task ItLeavesOutWhatTheySawAndMayNotSee()
    {
        await World();
        await Write(ben, "I have one.", post);
        await Send(new SeeNotificationsCommand(ada));
        Assert.Empty(await Run());

        var cyd = await Person("cyd");
        await Write(cyd, "Me too.", post);
        await social.Mute(ada, cyd.Require());
        Assert.Empty(await Run());
    }

    [PostgresFact]
    public async Task ItIsOffUntilTheOperatorTurnsItOn()
    {
        await World("false");
        await Write(ben, "I have one.", post);
        Assert.Empty(await Run());
    }
}
