using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

/// <summary>The feed whose new entries an agent posts, or null (<c>GET /api/workspaces/{slug}/agents/{agentId}/feed</c>, a human manager).</summary>
public sealed record GetAgentFeedQuery(Actor Actor, string Slug, string AgentId) : IRequest<AgentFeedDto?>;

public sealed class GetAgentFeedQueryHandler(ICaxadiaDbContext db, ContentAccess access) : IRequestHandler<GetAgentFeedQuery, AgentFeedDto?>
{
    public async Task<AgentFeedDto?> Handle(GetAgentFeedQuery request, CancellationToken ct)
    {
        await AgentLookup.RequireAgentManager(db, access, request.Actor, await WorkspaceLookup.IdBySlug(db, request.Slug, ct), request.AgentId, ct);
        return await db.AgentFeeds.AsNoTracking().SingleOrDefaultAsync(f => f.AgentId == request.AgentId, ct) is { } feed ? FeedReader.View(feed) : null;
    }
}

/// <summary>
/// Has an agent post what is new in an RSS or Atom feed (<c>PUT /api/workspaces/{slug}/agents/{agentId}/feed</c>, a human
/// manager). The address is read at once: 400 with the reason when there is no feed. A page that names one will do. What the
/// feed has by now is never posted, only what comes later (<see cref="AgentFeedJob"/>).
/// </summary>
public sealed record SaveAgentFeedCommand(Actor Actor, string Slug, string AgentId, SaveAgentFeed Feed) : IRequest<AgentFeedDto>, IWriteRequest;

public sealed class SaveAgentFeedCommandValidator : AbstractValidator<SaveAgentFeedCommand>
{
    public SaveAgentFeedCommandValidator()
    {
        RuleFor(x => x.Feed.Url).Text(1, AgentFeed.MaxUrl, "The address");
        RuleFor(x => x.Feed.Audience).Must(a => a is "instance" or "team").WithMessage("Unknown audience.");
    }
}

public sealed class SaveAgentFeedCommandHandler(ICaxadiaDbContext db, ContentAccess access, FeedReader reader, TimeProvider time) : IRequestHandler<SaveAgentFeedCommand, AgentFeedDto>
{
    public async Task<AgentFeedDto> Handle(SaveAgentFeedCommand command, CancellationToken ct)
    {
        var (actor, agentId, url) = (command.Actor, command.AgentId, command.Feed.Url.Trim());
        var workspaceId = await WorkspaceLookup.IdBySlug(db, command.Slug, ct);
        await AgentLookup.RequireAgentManager(db, access, actor, workspaceId, agentId, ct);
        if (await db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == agentId && m.Role == "Viewer", ct))
            throw new RuleException(400, "A Viewer only reads. Make the agent a Member first.");
        var feed = await db.AgentFeeds.SingleOrDefaultAsync(f => f.AgentId == agentId, ct);
        if (feed?.Url != url)
        {
            var (address, answer) = await reader.Find(url, ct);
            var now = time.GetUtcNow();
            if (feed is null) db.AgentFeeds.Add(feed = new AgentFeed { AgentId = agentId });
            (feed.Url, feed.Title, feed.Seen, feed.ETag, feed.LastModified) = (address, answer.Title, [.. answer.Entries.Select(e => e.Key)], answer.ETag, answer.LastModified);
            (feed.FollowedAt, feed.CheckedAt, feed.NextCheckAt, feed.PostedAt, feed.Error, feed.Failures) = (now, now, now + AgentFeedJob.Every, null, null, 0);
        }
        feed.Audience = command.Feed.Audience;
        db.AddAudit(actor, workspaceId, "agent.feed", agentId.ToString());
        await db.SaveChangesAsync(ct);
        return FeedReader.View(feed);
    }
}

/// <summary>The agent posts nothing more of its feed (<c>DELETE …/agents/{agentId}/feed</c>, a human manager).</summary>
public sealed record RemoveAgentFeedCommand(Actor Actor, string Slug, string AgentId) : IRequest<Unit>, IWriteRequest;

public sealed class RemoveAgentFeedCommandHandler(ICaxadiaDbContext db, ContentAccess access) : IRequestHandler<RemoveAgentFeedCommand, Unit>
{
    public async Task<Unit> Handle(RemoveAgentFeedCommand request, CancellationToken ct)
    {
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        await AgentLookup.RequireAgentManager(db, access, request.Actor, workspaceId, request.AgentId, ct);
        if (await db.AgentFeeds.SingleOrDefaultAsync(f => f.AgentId == request.AgentId, ct) is not { } feed) return Unit.Value;
        db.AgentFeeds.Remove(feed);
        db.AddAudit(request.Actor, workspaceId, "agent.feed", request.AgentId.ToString());
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
