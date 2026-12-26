using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Authorization;
using Caxadia.Application.Keys;
using Caxadia.Application.Common;
using Caxadia.Application.Jobs;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Posts;

/// <summary>
/// Publishes scheduled drafts when they are due, every minute, up to
/// <see cref="BatchSize"/> a run, the longest overdue first. Each is published exactly as <c>PATCH /api/posts/{id}</c>
/// with <c>status: "published"</c> by whoever scheduled it would publish it now: through the same credential (an agent's
/// or an API key, which must still be valid and carry the scope) or as the human signed in, with their
/// rights at that moment (an editor of the author, the plan's features, not suspended), as Accounts
/// knows them then. Mentions notify then, and the audit log names that actor.
/// <para>
/// When that is refused it stays a draft, its schedule ends and <see cref="Post.ScheduleProblem"/> says why
/// (its editors see it on the draft). When Accounts doesn't answer, or anything unexpected fails, it stays scheduled and
/// is tried again next run. Each draft has its own savepoint, so one never undoes another.
/// </para>
/// </summary>
public sealed class ScheduledPublishing(TimeProvider time, ILogger<ScheduledPublishing> logger) : IRecurringJob
{
    public const int BatchSize = 20;

    public string Name => "posts-scheduled";

    public TimeSpan Interval => TimeSpan.FromMinutes(1);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var now = time.GetUtcNow();
        // Pick and lock the same rows in one statement, before any savepoints. Otherwise an editor
        // can move a schedule into the future between selection and publication, or a refusal can
        // clear a newer schedule after rolling back the attempt. An edit in progress wins this run.
        var due = await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Posts"
            WHERE "PublishAt" <= {now} AND "Status" = 'draft' AND "DeletedAt" IS NULL
            ORDER BY "PublishAt", "Id"
            LIMIT {BatchSize} FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        foreach (var id in due)
        {
            var failure = await db.TryInSavepoint($"scheduled_{id:N}", async savepoint =>
            {
                var scheduled = await db.Posts.SingleAsync(p => p.Id == id, ct);
                Actor? actor = null;
                string? refusal = null;
                try
                {
                    actor = scheduled.HiddenAt is null ? await Scheduler(scope, db, scheduled, ct) : null;
                }
                catch (ProblemException ex) when (ex is not AccountsUnavailableException)
                {
                    // The authentication check may itself have just applied a revocation.
                    refusal = ex.Message;
                }
                // Refreshed permissions stay even when publishing then fails.
                await savepoint.KeepSoFar(ct);
                if ((refusal ?? await Publish(scope, scheduled, actor, ct)) is { } reason) throw new RuleException(403, reason);
            }, ct);
            if (failure is null) continue;
            if (failure is AccountsUnavailableException or not ProblemException)
            {
                logger.LogWarning(failure, "Scheduled draft {PostId} wasn't published; it is tried again next run", id);
                continue;
            }
            var problem = failure.Message;

            // Refused: nothing of the attempt stays, and the draft says why.
            var post = await db.Posts.SingleAsync(p => p.Id == id, ct);
            PostSchedules.Clear(post);
            post.UpdatedAt = PostVersion.Next(post, time.GetUtcNow());
            post.ScheduleProblem = Truncate($"It wasn't published at its scheduled time: {problem}");
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Scheduled draft {PostId} wasn't published: {Problem}", id, problem);
        }
    }

    // Null when published; otherwise why it can't be (the attempt is undone by the caller).
    private static async Task<string?> Publish(IServiceProvider scope, Post post, Actor? actor, CancellationToken ct)
    {
        if (post.HiddenAt != null) return "moderators hid it.";
        if (actor is null) return "whoever scheduled it can no longer publish it.";
        if (!await scope.GetRequiredService<ContentAccess>().CanEditPost(actor, post, ct)) return "whoever scheduled it can no longer publish as its author.";
        // The handler itself, not the mediator: the request was rate-limited when it was scheduled.
        var update = scope.GetRequiredService<IRequestHandler<UpdatePostCommand, PostDto>>();
        await update.Handle(new UpdatePostCommand(actor, post.Id, new UpdatePost(null, null, "published")), ct);
        return null;
    }

    // The actor that scheduled the post, as it stands now, or null when it no longer exists or acts (a revoked or expired
    // credential, a removed agent, a deleted account). AccountsUnavailableException when Accounts can't say, so the draft
    // waits for the next run.
    private static async Task<Actor?> Scheduler(IServiceProvider scope, ICaxadiaDbContext db, Post post, CancellationToken ct)
    {
        if (post.ScheduledById is not { } id) return null;
        var profile = await db.Authors.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (profile is null) return null;
        if (profile.Kind == ProfileKinds.Agent)
        {
            if (post.ScheduledCredentialId is not { } credential) return null;
            var agent = await scope.GetRequiredService<AgentAuthentication>().ForCredential(credential, ct);
            return agent?.ProfileId == id ? agent : null;
        }
        if (profile is not { Kind: ProfileKinds.Person, Subject: { } sub }) return null;
        var person = await scope.GetRequiredService<AbsentPerson>().Find(sub, ct);
        if (person is not null && post.ScheduledCredentialId is { } token)
        {
            var delegated = await scope.GetRequiredService<ApiKeyActors>().Find(token, ct);
            return delegated?.ProfileId == id ? delegated : null;
        }
        return person;
    }

    private static string Truncate(string text) => text.Length <= 500 ? text : TextRules.Cut(text, 497) + "...";
}
