using Caxadia.Application;
using Caxadia.Application.Retention;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Lifecycle;

// The records retention job: each Retention:* setting on its own, 0 keeping forever.
public sealed class RetentionTests : LifecycleTest
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [PostgresFact]
    public async Task NotificationsAuditAndChatActionsGoAfterTheirDaysAndZeroKeepsThem()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var workspaceId = (await db.Authors.SingleAsync(p => p.Id == alice.Require())).WorkspaceId;
        db.Notifications.AddRange(
            new Notification { RecipientId = alice.Require(), AddresseeId = alice.Require(), ActorId = bob.Require(), Kind = "follow", CreatedAt = Now.AddDays(-181) },
            new Notification { RecipientId = alice.Require(), AddresseeId = alice.Require(), ActorId = bob.Require(), Kind = "like", CreatedAt = Now.AddDays(-179) });
        db.Audit.AddRange(
            new AuditEntry { ActorId = alice.Require(), WorkspaceId = workspaceId, Action = "old", CreatedAt = Now.AddDays(-366) },
            new AuditEntry { ActorId = alice.Require(), WorkspaceId = workspaceId, Action = "recent", CreatedAt = Now.AddDays(-364) });
        db.ChatActions.AddRange(
            new ChatAction { ActorId = alice.Require(), WorkspaceId = workspaceId, Name = "old", ExpiresAt = Now.AddDays(-8) },
            new ChatAction { ActorId = alice.Require(), WorkspaceId = workspaceId, Name = "recent", ExpiresAt = Now.AddDays(-6) });
        await db.SaveChangesAsync();
        await db.Audit.Where(a => a.Action != "old" && a.Action != "recent").ExecuteDeleteAsync();
        db.ChangeTracker.Clear();

        Assert.True(await Run<RecordsRetentionJob>(("Retention:NotificationDays", "0"), ("Retention:AuditDays", "0"), ("Retention:ChatActionDays", "0")));
        Assert.Equal((2, 2, 2), (await db.Notifications.CountAsync(), await db.Audit.CountAsync(), await db.ChatActions.CountAsync()));

        Assert.True(await Run<RecordsRetentionJob>());
        Assert.Equal(["like"], await db.Notifications.Select(n => n.Kind).ToListAsync());
        Assert.Equal(["recent"], await db.Audit.Select(a => a.Action).ToListAsync());
        Assert.Equal(["recent"], await db.ChatActions.Select(a => a.Name).ToListAsync());

        Assert.True(await Run<RecordsRetentionJob>(("Retention:NotificationDays", "1"), ("Retention:AuditDays", "1"), ("Retention:ChatActionDays", "1")));
        Assert.Equal((0, 0, 0), (await db.Notifications.CountAsync(), await db.Audit.CountAsync(), await db.ChatActions.CountAsync()));
    }

    [PostgresFact]
    public async Task ALinkWhosePageWasNeverReadToTheEndGoes()
    {
        var alice = await Person("alice");
        foreach (var name in new[] { "waiting", "started", "stranded", "read" }) await Post(alice, $"https://harbour.example/{name}");
        await db.PostLinks.Where(l => !l.Url.EndsWith("waiting")).ExecuteUpdateAsync(set => set.SetProperty(l => l.StartedAt, Now.AddMinutes(-50)));
        await db.PostLinks.Where(l => l.Url.EndsWith("stranded") || l.Url.EndsWith("read")).ExecuteUpdateAsync(set => set.SetProperty(l => l.StartedAt, Now.AddHours(-2)));
        await db.PostLinks.Where(l => l.Url.EndsWith("read")).ExecuteUpdateAsync(set => set.SetProperty(l => l.Title, "Seals"));
        Assert.True(await Run<RecordsRetentionJob>());
        Assert.Equal(["read", "started", "waiting"], (await db.PostLinks.Select(l => l.Url).ToListAsync()).Select(url => url.Split('/')[^1]).Order());
    }

    [Fact]
    public void RetentionSettingsAreRefusedOutsideTheirRanges()
    {
        var validator = new RetentionOptionsValidator();
        Assert.True(validator.Validate(null, new RetentionOptions()).Succeeded);
        Assert.True(validator.Validate(null, new RetentionOptions { DeletedContentDays = 0, NotificationDays = 0, AuditDays = 0, ExportDays = 0, ChatActionDays = 0 }).Succeeded);
        var refused = validator.Validate(null, new RetentionOptions { DeletedContentDays = -1, ExportDays = 366 });
        Assert.True(refused.Failed);
        Assert.Equal(2, refused.Failures!.Count());
        Assert.Contains(refused.Failures!, f => f.Contains("Retention:DeletedContentDays must be 0 (keep forever) to 3650"));
    }
}
