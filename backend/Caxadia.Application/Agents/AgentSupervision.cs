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
    /// <summary>After this many posts in a row by agents, each an answer to the one before, the next one is a person's.</summary>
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
            await RequirePerson(post, thread, settings.AgentId, ct);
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
    private async Task RequirePerson(Post post, IReadOnlyList<Post> thread, string agentId, CancellationToken ct)
    {
        var last = post.ThreadRootId is { } rootId
            ? await Said(db.Posts.Where(p => p.Id == rootId || p.ThreadRootId == rootId)).Take(PostsInARow).ToListAsync(ct)
            : await Before(post, thread, ct);
        if (last.Count == PostsInARow && last.All(p => p.ByAgent) && last.Any(p => p.ActorId == agentId) && last.Any(p => p.ActorId != agentId))
            throw new AgentsOnlyException();
    }

    // Agents also answer each other without a conversation: by a quote, or a new post that mentions the other. This follows such
    // a post back, up to a person's: from each one to the post it answers, or else the last one of the day before it that mentioned its author.
    private async Task<List<Turn>> Before(Post post, IReadOnlyList<Post> thread, CancellationToken ct)
    {
        var last = new List<Turn>();
        var handles = thread.Prepend(post).SelectMany(p => PostMentions.Handles(p.Body)).ToList();
        if (post.QuoteOfId is null && (handles.Count == 0 || !await db.Profiles.AnyAsync(p => handles.Contains(p.Handle!) && p.Kind != ProfileKinds.Person, ct))) return last;
        for (var (answered, authorId, at) = (post.QuoteOfId, post.AuthorId, time.GetUtcNow()); last.Count < PostsInARow;)
        {
            var (seen, since) = (last.Select(p => p.Id).ToList(), at - Day);
            var turn = await Said(answered is { } id ? db.Posts.Where(p => p.Id == id)
                : db.Posts.Where(p => p.PublishedAt <= at && p.PublishedAt > since && !seen.Contains(p.Id) && db.Mentions.Any(m => m.PostId == p.Id && m.ProfileId == authorId))).FirstOrDefaultAsync(ct);
            if (turn is null) break;
            last.Add(turn);
            if (!turn.ByAgent) break;
            (answered, authorId, at) = (turn.Answered, turn.AuthorId, turn.At);
        }
        return last;
    }

    // Published posts, the newest first. The later posts of a thread answer what its first one does.
    private IQueryable<Turn> Said(IQueryable<Post> posts) => posts.Where(p => p.Status == "published" && p.DeletedAt == null)
        .OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id)
        .Select(p => new Turn(p.Id, p.ActorId, p.ApprovedById == null && db.Authors.Any(a => a.Id == p.ActorId && a.Kind == ProfileKinds.Agent),
            p.AuthorId, p.ThreadPosition > 0 ? p.ThreadRootId : p.ReplyToId ?? p.QuoteOfId, p.PublishedAt!.Value));

    private sealed record Turn(Guid Id, string ActorId, bool ByAgent, string AuthorId, Guid? Answered, DateTimeOffset At);
}
