using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Jobs;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Jobs;
using Caxadia.Infrastructure.Lifecycle;
using Caxadia.Infrastructure.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Caxadia.Tests.Social;

// Scheduled drafts: one with publishAt is published by the job when it is due, as whoever scheduled it
// would publish it then; when that is refused it stays a draft and says why.
public sealed class ScheduledDraftTests : SocialTest
{
    private static DateTimeOffset InAnHour => DateTimeOffset.UtcNow.AddHours(1);

    private Task<PostDto> Schedule(Actor actor, string authorId, string title, DateTimeOffset at, SocialHandlers? handlers = null) =>
        (handlers ?? social).CreatePost(actor, new CreatePost(authorId, $"The body of {title}, for @bob.", title, "article", Status: "draft") { PublishAt = at }, null);

    // Moves a schedule into the past, as the clock would.
    private async Task Due(Guid postId)
    {
        await db.Posts.Where(p => p.Id == postId).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        db.ChangeTracker.Clear();
    }

    // One run of the job through the job host, in its own scope and transaction, as the API runs it.
    private async Task<bool> RunJob()
    {
        await using var services = new ServiceCollection()
            .AddDbContext<CaxadiaDbContext>(o => o.UseNpgsql(connection)).AddScoped<ICaxadiaDbContext>(sp => sp.GetRequiredService<CaxadiaDbContext>())
            .AddCaxadia(accounts, null, null).BuildServiceProvider();
        var host = services.GetServices<IHostedService>().OfType<RecurringJobHost>().Single();
        var ran = await host.TryRunAsync(services.GetServices<IRecurringJob>().OfType<ScheduledPublishing>().Single(), default);
        db.ChangeTracker.Clear();
        return ran;
    }

    private async Task<Post> Stored(Guid id) => await db.Posts.AsNoTracking().SingleAsync(p => p.Id == id);

    [PostgresFact]
    public async Task ADueDraftIsPublishedByTheJobAndOnlyThen()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var at = InAnHour;
        var scheduled = await Schedule(alice, alice.Require(), "Tomorrow", at);
        Assert.Equal(("draft", (DateTimeOffset?)null), (scheduled.Status, scheduled.PublishedAt));
        Assert.True((scheduled.PublishAt!.Value - at).Duration() < TimeSpan.FromMilliseconds(1));
        Assert.Equal(scheduled.PublishAt, (await social.Drafts(alice)).Single().PublishAt);
        Assert.Equal(404, await Status(() => social.PostDetail(bob, scheduled.Id)));

        Assert.True(await RunJob());
        Assert.Equal("draft", (await Stored(scheduled.Id)).Status);   // not due yet

        await Due(scheduled.Id);
        Assert.True(await RunJob());
        var published = await Stored(scheduled.Id);
        Assert.Equal(("published", (DateTimeOffset?)null, (string?)null, (string?)null), (published.Status, published.PublishAt, published.ScheduledById, published.ScheduleProblem));
        Assert.NotNull(published.PublishedAt);
        Assert.Equal("tomorrow", published.Slug);
        var read = (await social.PostDetail(bob, scheduled.Id)).Post;
        Assert.Null(read.PublishAt);
        Assert.Null(read.EditedAt);   // its first publication
        // Published as alice would publish it: her audit entry, and bob's mention notifies now.
        Assert.True(await db.Audit.AnyAsync(a => a.Action == "post.edit" && a.Target == scheduled.Id.ToString() && a.ActorId == alice.Require()));
        Assert.True(await db.Notifications.AnyAsync(n => n.RecipientId == bob.Require() && n.Kind == "mention" && n.PostId == scheduled.Id));
    }

    [PostgresFact]
    public async Task AnEventMustStartAfterThePlannedAndActualPublication()
    {
        var alice = await Person("alice");
        var at = InAnHour;
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Meet here", Status: "draft")
            { Event = new(at.AddHours(1)), PublishAt = at }, null);
        Assert.Equal(400, await Status(() => social.EditPost(alice, draft.Id, new(null) { PublishAt = at.AddHours(1) })));
        Assert.Equal(400, await Status(() => social.EditPost(alice, draft.Id, new(null) { Event = new(at.AddMinutes(-5)) })));

        // The job runs late and the event has begun. Keep the draft for the editor to reschedule.
        await Due(draft.Id);
        await db.Posts.Where(p => p.Id == draft.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.EventAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.True(await RunJob());
        var refused = await Stored(draft.Id);
        Assert.Equal("draft", refused.Status);
        Assert.Null(refused.PublishAt);
        Assert.Contains("before it starts", refused.ScheduleProblem);
        var published = await social.EditPost(alice, draft.Id, new(null, Status: "published") { Event = new(at.AddDays(1)) });
        Assert.Equal("published", published.Status);
    }

    [PostgresFact]
    public async Task AThreadIsPublishedAsAWholeOnAnyPlan()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        await PlanWithout(EntitlementKeys.Features.LongForm);
        var scheduled = await social.CreatePost(alice, new CreatePost(alice.Require(), "Tomorrow", Status: "draft") { PublishAt = InAnHour, Thread = [new("And you, @bob?")] }, null);
        Assert.NotNull(scheduled.PublishAt);
        await Due(scheduled.Id);
        Assert.True(await RunJob());

        var read = (await social.PostDetail(bob, scheduled.Id)).Post;
        Assert.Equal(("published", "And you, @bob?"), (read.Status, Assert.Single(read.Thread!).Body));
        Assert.True(await db.Notifications.AnyAsync(n => n.RecipientId == bob.Require() && n.Kind == "mention" && n.PostId == read.Thread![0].Id));
    }

    [PostgresFact]
    public async Task TheJobAndEditorCannotBothWin()
    {
        var alice = await Person("alice");
        var first = await Schedule(alice, alice.Require(), "Scheduled", InAnHour);
        await Due(first.Id);
        Assert.True(await RunJob());
        Assert.Equal(409, await Status(() => social.EditPost(alice, first.Id,
            new UpdatePost(null) { Unschedule = true, ExpectedUpdatedAt = first.UpdatedAt })));
        Assert.Equal(409, await Status(() => social.EditPost(alice, first.Id, new UpdatePost(null) { Unschedule = true })));
        Assert.Equal(409, await Status(() => social.EditPost(alice, first.Id,
            new UpdatePost("Stale draft", Status: "draft") { ExpectedUpdatedAt = first.UpdatedAt })));
        Assert.Equal("published", (await Stored(first.Id)).Status);

        var second = await Schedule(alice, alice.Require(), "Cancel", InAnHour);
        await Due(second.Id);
        var cancelled = await social.EditPost(alice, second.Id,
            new UpdatePost(null) { Unschedule = true, ExpectedUpdatedAt = second.UpdatedAt });
        Assert.Null(cancelled.PublishAt);
        Assert.True(await RunJob());
        Assert.Equal("draft", (await Stored(second.Id)).Status);
        var saved = await social.EditPost(alice, second.Id,
            new UpdatePost("Revised") { ExpectedUpdatedAt = cancelled.UpdatedAt });
        Assert.Equal(409, await Status(() => social.Send(new RestoreRevisionCommand(alice, second.Id, 1, cancelled.UpdatedAt))));
        Assert.Equal("Revised", (await Stored(saved.Id)).Body);
    }

    [PostgresFact]
    public async Task ARescheduleInProgressIsSkippedWhileOtherDueDraftsPublish()
    {
        var alice = await Person("alice");
        var moved = await Schedule(alice, alice.Require(), "Moving", InAnHour);
        var other = await Schedule(alice, alice.Require(), "Ready", InAnHour);
        await Due(moved.Id);
        await Due(other.Id);

        // The scheduled actor has lost access, so a stale attempt would also erase the new
        // editor's schedule when it records the refusal.
        await db.Posts.Where(p => p.Id == moved.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.ScheduledById, "ws_nobody"));
        var later = DateTimeOffset.FromUnixTimeSeconds(InAnHour.ToUnixTimeSeconds());
        await using (var edit = await db.Database.BeginTransactionAsync())
        {
            await db.Posts.Where(p => p.Id == moved.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.PublishAt, later).SetProperty(p => p.ScheduledById, alice.Require()));
            Assert.True(await RunJob());
            await edit.CommitAsync();
        }
        Assert.True(await RunJob());
        var stored = await Stored(moved.Id);
        Assert.Equal(("draft", (DateTimeOffset?)later, (string?)null), (stored.Status, stored.PublishAt, stored.ScheduleProblem));
        Assert.Equal("published", (await Stored(other.Id)).Status);
    }

    [PostgresFact]
    public async Task OnlyADraftInTheNextYearCanBeScheduled()
    {
        var alice = await Person("alice");
        Assert.Equal(400, await Status(() => Schedule(alice, alice.Require(), "Past", DateTimeOffset.UtcNow.AddMinutes(-5))));
        Assert.Equal(400, await Status(() => Schedule(alice, alice.Require(), "Far", DateTimeOffset.UtcNow.AddDays(400))));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "Now and later", "Both", "article") { PublishAt = InAnHour }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(alice.Require(), "A short post") { PublishAt = InAnHour }, null)));

        var live = await social.CreatePost(alice, new CreatePost(alice.Require(), "Live", "Live", "article"), null);
        Assert.Equal(400, await Status(() => social.EditPost(alice, live.Id, new UpdatePost(null) { PublishAt = InAnHour })));
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Draft", "Draft", "article", Status: "draft"), null);
        Assert.Equal(400, await Status(() => social.EditPost(alice, draft.Id, new UpdatePost(null) { PublishAt = InAnHour, Unschedule = true })));
        Assert.Equal(400, await Status(() => social.EditPost(alice, draft.Id, new UpdatePost(null, Status: "published") { PublishAt = InAnHour })));
    }

    [PostgresFact]
    public async Task SavingKeepsTheScheduleUnscheduleOrPublishingNowEndsIt()
    {
        var alice = await Person("alice");
        var first = await Schedule(alice, alice.Require(), "First", InAnHour);
        var saved = await social.EditPost(alice, first.Id, new UpdatePost("A better body", Status: "draft"));
        Assert.Equal(first.PublishAt, saved.PublishAt);
        Assert.Null((await social.EditPost(alice, first.Id, new UpdatePost(null) { Unschedule = true })).PublishAt);

        var second = await Schedule(alice, alice.Require(), "Second", InAnHour);
        var now = await social.EditPost(alice, second.Id, new UpdatePost(null, Status: "published"));
        Assert.Equal(("published", (DateTimeOffset?)null), (now.Status, (await Stored(second.Id)).PublishAt));

        // A deleted draft is never published.
        var third = await Schedule(alice, alice.Require(), "Third", InAnHour);
        await social.Send(new DeletePostCommand(alice, third.Id));
        await db.Posts.Where(p => p.Id == third.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.True(await RunJob());
        Assert.Equal("draft", (await Stored(third.Id)).Status);
    }

    [PostgresFact]
    public async Task WhenTheSchedulerCanNoLongerPublishItStaysADraftAndSaysWhy()
    {
        var owner = await Person("owner"); var member = await Person("member"); var viewer = await Person("viewer");
        var t = await Research(owner, member, viewer);
        var byMember = await Schedule(member, t.ProfileId, "Team news", InAnHour);
        var byAgent = await Schedule(t.Agent, t.ProfileId, "Agent news", InAnHour);
        var stillFine = await Schedule(owner, t.ProfileId, "Owner news", InAnHour);
        // The member leaves the team and the agent's credential is revoked before their time comes.
        await social.Leave(t.Workspace, member);
        await social.RevokeCredential(owner, t.Slug, t.AgentProfile.Id, t.Agent.CredentialId!.Value);
        foreach (var id in new[] { byMember.Id, byAgent.Id, stillFine.Id }) await Due(id);
        Assert.True(await RunJob());

        foreach (var id in new[] { byMember.Id, byAgent.Id })
        {
            var stored = await Stored(id);
            Assert.Equal(("draft", (DateTimeOffset?)null), (stored.Status, stored.PublishAt));
            Assert.StartsWith("It wasn't published at its scheduled time:", stored.ScheduleProblem);
        }
        Assert.Equal("published", (await Stored(stillFine.Id)).Status);
        // The owner, an editor, sees why on the draft; scheduling it again clears that.
        var draft = (await social.Drafts(owner)).Single(d => d.Id == byMember.Id);
        Assert.NotNull(draft.ScheduleProblem);
        Assert.Null((await social.EditPost(owner, byMember.Id, new UpdatePost(null) { PublishAt = InAnHour })).ScheduleProblem);
    }

    [PostgresFact]
    public async Task APlanWithoutArticlesRefusesTheScheduleThenAndAtItsTime()
    {
        var alice = await Person("alice");
        var scheduled = await Schedule(alice, alice.Require(), "Plans change", InAnHour);
        await Due(scheduled.Id);
        await PlanWithout(EntitlementKeys.Features.LongForm);
        Assert.True(await RunJob());
        var stored = await Stored(scheduled.Id);
        Assert.Equal(("draft", (DateTimeOffset?)null), (stored.Status, stored.PublishAt));
        Assert.EndsWith("Publishing articles isn't included in this workspace's plan.", stored.ScheduleProblem);
    }

    [PostgresFact]
    public async Task TheDraftsScopeNeitherSchedulesNorTouchesAScheduledDraft()
    {
        var owner = await Person("owner"); var member = await Person("member"); var viewer = await Person("viewer");
        var t = await Research(owner, member, viewer);
        var token = (await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Drafter", ["read", "drafts"]))).Token;
        var drafter = (await social.AuthenticateAgent(token))!;
        Assert.Equal(403, await Status(() => Schedule(drafter, t.ProfileId, "Not mine to publish", InAnHour)));

        var draft = await social.CreatePost(drafter, new CreatePost(t.ProfileId, "Drafted", "Drafted", "article", Status: "draft"), null);
        Assert.Single(await social.Drafts(drafter));
        await social.EditPost(owner, draft.Id, new UpdatePost(null) { PublishAt = InAnHour });
        // Scheduled, it is publishing: the drafts scope no longer lists, reads or edits it.
        Assert.Empty(await social.Drafts(drafter));
        Assert.Equal(404, await Status(() => social.PostDetail(drafter, draft.Id)));
        Assert.Equal(404, await Status(() => social.EditPost(drafter, draft.Id, new UpdatePost("Sneaky change", Status: "draft"))));
    }
}
