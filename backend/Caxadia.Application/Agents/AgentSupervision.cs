using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Mentions;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

/// <summary>
/// What a team's rules for an agent (<see cref="AgentSettings"/>) do to what it sends out, as itself or as the team. Nothing
/// here holds a person.
/// </summary>
public sealed class AgentSupervision(ICaxadiaDbContext db, ContentAccess access, INotifier notifier, TeamChannel channel, TimeProvider time)
{
    /// <summary>After this many posts in a row by agents, the next one in the conversation is a person's.</summary>
    public const int PostsInARow = 5;

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>
    /// Called with a post, and the rest of its thread, that <paramref name="actor"/> is about to publish. It may be one too many today (429
    /// <c>rate-limited</c>), or in a conversation that only agents are having (403 <c>agents-only</c>). Where a person has to
    /// publish it, its status is <c>waiting</c> from here on, and they are told unless it waited already.
    /// </summary>
    public async Task Publishing(Post post, IReadOnlyList<Post> thread, Actor actor, bool waited, CancellationToken ct)
    {
        if (!actor.IsAgent) return;
        var settings = await db.AgentSettings.FromSql($"""SELECT * FROM "AgentSettings" WHERE "AgentId" = {actor.Require()} FOR UPDATE""")
            .AsNoTracking().SingleAsync(ct);
        if (settings.PausedAt is not null) throw new AgentPausedException();
        var responsible = await Responsible(settings, post.WorkspaceId, ct);
        var waits = await Waits(settings, responsible, post, ct);
        foreach (var next in thread) waits = waits || await Waits(settings, responsible, next, ct);
        if (!waited || !waits) await CountSubmission(settings, ct);
        if (!waits)
        {
            await RequirePerson(post, settings.AgentId, ct);
            return;
        }
        (post.Status, post.DeclineReason) = ("waiting", null);
        if (waited) return;
        await notifier.NotifyWaiting(post, responsible, ct);
        await channel.Waiting(post, ct);
    }

    /// <summary>
    /// Called with a change that <paramref name="actor"/> made to a post, before it is saved. An agent can't rewrite what is
    /// out there where a person would have to publish it: 403 <c>approval-needed</c>.
    /// </summary>
    public async Task Changing(Post post, Actor actor, CancellationToken ct)
    {
        if (!actor.IsAgent) return;
        var settings = await Settings(actor, ct);
        if (await Waits(settings, await Responsible(settings, post.WorkspaceId, ct), post, ct)) throw new ApprovalNeededException();
    }

    private Task<AgentSettings> Settings(Actor actor, CancellationToken ct) => db.AgentSettings.AsNoTracking().SingleAsync(s => s.AgentId == actor.ProfileId, ct);

    // Whoever answers for the agent, while they may publish as its team.
    private async Task<string?> Responsible(AgentSettings settings, Guid workspaceId, CancellationToken ct) =>
        settings.ResponsibleId is { } id && await db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == id && Rules.PublishingRoles.Contains(m.Role), ct)
            ? id : null;

    private async Task<bool> Waits(AgentSettings settings, string? responsible, Post post, CancellationToken ct)
    {
        if (responsible is null || settings.Approval == ApprovalRules.Always) return true;
        if (settings.Approval == ApprovalRules.Never || post.Audience == "team") return false;
        var teamId = post.WorkspaceId;
        var outside = db.Authors.Where(p => p.WorkspaceId != teamId && !db.Memberships.Any(m => m.WorkspaceId == teamId && m.ProfileId == p.Id));
        if ((post.ReplyToId ?? post.QuoteOfId) is { } answered && await db.Posts.AnyAsync(p => p.Id == answered && outside.Any(o => o.Id == p.AuthorId), ct)) return true;
        var handles = PostMentions.Handles(post.Body);
        return handles.Count > 0 && await access.Readers(post).AnyAsync(p => handles.Contains(p.Handle!) && outside.Any(o => o.Id == p.Id), ct);
    }

    // The submitting agent may be publishing an old draft, or a teammate’s. Edits and deletion cannot
    // free a slot. The settings row stays locked through SaveChanges even when multiple workers publish.
    private async Task CountSubmission(AgentSettings settings, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var recent = settings.SubmittedAt.Where(at => at > now - Day).Order().ToArray();
        if (recent.Length >= settings.DailyPosts)
        {
            var freeAt = recent[^settings.DailyPosts] + Day;
            throw new WriteQuotaException(settings.DailyPosts, (int)Day.TotalSeconds, "actor", "posts", (int)Math.Max(1, Math.Ceiling((freeAt - now).TotalSeconds)));
        }
        DateTimeOffset[] submitted = [.. recent, now];
        await db.AgentSettings.Where(s => s.AgentId == settings.AgentId).ExecuteUpdateAsync(update => update.SetProperty(s => s.SubmittedAt, submitted), ct);
    }

    // Two agents that answer each other would go on for ever. What a person published for an agent counts as a person's.
    private async Task RequirePerson(Post post, string agentId, CancellationToken ct)
    {
        if (post.ThreadRootId is not { } rootId) return;
        var last = await db.Posts.Where(p => (p.Id == rootId || p.ThreadRootId == rootId) && p.Status == "published" && p.DeletedAt == null)
            .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id).Take(PostsInARow)
            .Select(p => new { p.ActorId, ByAgent = p.ApprovedById == null && db.Authors.Any(a => a.Id == p.ActorId && a.Kind == ProfileKinds.Agent) }).ToListAsync(ct);
        if (last.Count == PostsInARow && last.All(p => p.ByAgent) && last.Any(p => p.ActorId == agentId) && last.Any(p => p.ActorId != agentId))
            throw new AgentsOnlyException();
    }
}
