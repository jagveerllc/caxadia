using Caxadia.Application.Abstractions;
using Caxadia.Application.Entitlements;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Scheduled publishing of drafts: <c>publishAt</c> on post create and update, called by one hook line
/// in each after the status is settled and the actor is known to be an editor, before saving.
/// <list type="bullet">
/// <item>Only what stays a draft can be scheduled (400 otherwise), for a time in the future and at most a year
/// ahead (400).</item>
/// <item>Scheduling is publishing later, so it needs what publishing needs now: a credential's <c>post</c> or <c>article</c>
/// scope (the <c>drafts</c> scope is 403), for an article the workspace's <c>long_form</c> feature, and <c>team_publishing</c>
/// for a team's profile (402), and a handle for a post that everyone can read (409). <see cref="ScheduledPublishing"/> checks them all again when the time comes.</item>
/// <item>The schedule remembers who set it and through which credential; saving the draft again keeps it.
/// <c>unschedule</c> cancels it, and publishing the draft (now, or by the job) ends it.</item>
/// </list>
/// </summary>
public sealed class PostSchedules(ICaxadiaDbContext db, PublishingGates gates, TimeProvider time)
{
    /// <summary>How far ahead a draft can be scheduled.</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromDays(365);

    public async Task Apply(Post post, Author author, Actor actor, DateTimeOffset? publishAt, bool unschedule, CancellationToken ct)
    {
        if (publishAt is not null && unschedule) throw new RuleException(400, "Schedule or unschedule, not both.");
        if (post.Status == "published")
        {
            if (publishAt is not null) throw new RuleException(400, "Something scheduled stays a draft until its time: publish it now or schedule it, not both.");
            Clear(post);
            post.ScheduleProblem = null;
            return;
        }
        if (unschedule)
        {
            Clear(post);
            post.ScheduleProblem = null;
            return;
        }
        if (publishAt is not { } at) return;
        if (post.Status != "draft") throw new RuleException(400, "Only a draft can be scheduled.");

        var now = time.GetUtcNow();
        if (at <= now) throw new RuleException(400, "publishAt must be in the future.");
        if (at > now + Horizon) throw new RuleException(400, "publishAt can be at most a year ahead.");
        actor.RequireWriteScope(post.Kind, "published");   // The drafts scope never publishes, not even later
        if (post.Kind == "article") (await db.Workspaces.SingleAsync(w => w.Id == post.WorkspaceId, ct)).PlanAt(now).Require(EntitlementKeys.Features.LongForm);
        await gates.Author(author, creating: false, "published", post.Audience, ct);
        // Return the same instant on save and reload at PostgreSQL timestamp precision.
        post.PublishAt = new DateTimeOffset(at.UtcTicks - at.UtcTicks % 10, TimeSpan.Zero);
        post.ScheduledById = actor.Require();
        post.ScheduledCredentialId = actor.CredentialId;
        post.ScheduleProblem = null;
    }

    /// <summary>Cancels a schedule. A problem from an earlier attempt is the caller's to keep or clear.</summary>
    public static void Clear(Post post)
    {
        post.PublishAt = null;
        post.ScheduledById = null;
        post.ScheduledCredentialId = null;
    }
}
