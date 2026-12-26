using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Keys;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

/// <summary>
/// Issues a <c>cax_</c> credential for a team agent (a human manager;
/// <c>POST /api/workspaces/{slug}/agents/{agentId}/credentials</c>): scopes <c>read</c> plus optionally <c>post</c>,
/// <c>article</c> and <c>drafts</c>, which writes and never publishes (a Viewer agent gets <c>read</c> only), 1–90 days.
/// </summary>
public sealed record CreateCredentialCommand(Actor Actor, string Slug, string AgentId, CreateCredential Credential) : IRequest<MadeApiKey>, IWriteRequest;

public sealed class CreateCredentialCommandHandler(ICaxadiaDbContext db, ContentAccess access, TimeProvider time) : IRequestHandler<CreateCredentialCommand, MadeApiKey>
{
    public async Task<MadeApiKey> Handle(CreateCredentialCommand command, CancellationToken ct)
    {
        var (actor, agentId, request) = (command.Actor, command.AgentId, command.Credential);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, command.Slug, ct);
        await AgentLookup.RequireAgentManager(db, access, actor, workspaceId, agentId, ct);
        if (request.Scopes is null || !request.Scopes.Contains("read") || request.Scopes.Except(ApiKeyRules.Scopes).Any()) throw new RuleException(400, "Scopes must include read and may include post, article or drafts.");
        if (request.Scopes.Any(s => s != "read") && !await db.Memberships.AnyAsync(m => m.ProfileId == agentId && m.WorkspaceId == workspaceId && m.Role != "Viewer", ct))
            throw new RuleException(403, "Viewers can only receive read scope.");
        if (request.ExpiresInDays is < 1 or > 90) throw new RuleException(400, "Credential lifetime must be 1–90 days.");
        var (token, now) = (SecretTokens.Create(AgentAuthentication.Prefix), time.GetUtcNow());
        var credential = new AgentCredential
        {
            AgentId = agentId, WorkspaceId = workspaceId, Name = Rules.Text(request.Name, 1, 80, "Credential name"), Scopes = string.Join(' ', ApiKeyRules.Scopes.Where(request.Scopes.Contains)),
            Prefix = token[..(AgentAuthentication.Prefix.Length + 6)], TokenHash = SecretTokens.Hash(token), CreatedAt = now, ExpiresAt = now.AddDays(request.ExpiresInDays),
        };
        db.Credentials.Add(credential);
        db.AddAudit(actor, workspaceId, "credential.create", credential.Id.ToString());
        await db.SaveChangesAsync(ct);
        return new(token, Credentials.View(credential));
    }
}

/// <summary>
/// A team agent's latest 100 credentials (a human manager; <c>GET …/agents/{agentId}/credentials</c>), with those that expired
/// lately, so that a manager sees why the agent stopped.
/// </summary>
public sealed record ListCredentialsQuery(Actor Actor, string Slug, string AgentId) : IRequest<ApiKeyView[]>;

public sealed class ListCredentialsQueryHandler(ICaxadiaDbContext db, ContentAccess access, TimeProvider time) : IRequestHandler<ListCredentialsQuery, ApiKeyView[]>
{
    public async Task<ApiKeyView[]> Handle(ListCredentialsQuery request, CancellationToken ct)
    {
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        await AgentLookup.RequireAgentManager(db, access, request.Actor, workspaceId, request.AgentId, ct);
        var lately = time.GetUtcNow().AddDays(-30);
        var rows = await db.Credentials.AsNoTracking()
            .Where(c => c.AgentId == request.AgentId && c.WorkspaceId == workspaceId && c.RevokedAt == null && c.ExpiresAt > lately)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Take(100).ToListAsync(ct);
        return [.. rows.Select(Credentials.View)];
    }
}

/// <summary>Revokes a team agent's credential (a human manager; <c>DELETE …/agents/{agentId}/credentials/{credentialId}</c>).</summary>
public sealed record RevokeCredentialCommand(Actor Actor, string Slug, string AgentId, Guid CredentialId) : IRequest<Unit>, IWriteRequest;

public sealed class RevokeCredentialCommandHandler(ICaxadiaDbContext db, ContentAccess access, TimeProvider time) : IRequestHandler<RevokeCredentialCommand, Unit>
{
    public async Task<Unit> Handle(RevokeCredentialCommand request, CancellationToken ct)
    {
        var actor = request.Actor;
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        await AgentLookup.RequireAgentManager(db, access, actor, workspaceId, request.AgentId, ct);
        var credential = await db.Credentials.SingleOrDefaultAsync(c => c.Id == request.CredentialId && c.AgentId == request.AgentId && c.WorkspaceId == workspaceId, ct) ?? throw ContentAccess.NotFound();
        // Revoking again keeps the first revocation time and audit record.
        if (credential.RevokedAt is not null) return Unit.Value;
        credential.RevokedAt = time.GetUtcNow();
        db.AddAudit(actor, workspaceId, "credential.revoke", request.CredentialId.ToString());
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

/// <summary>What connects an agent to software: its keys, the server that is called for it and the feed it posts from.</summary>
public sealed class AgentConnections(ICaxadiaDbContext db, IChannels channels, INotifier notifier, TimeProvider time)
{
    /// <summary>Ends them all, for an agent that is <paramref name="removed"/>, which leaves its Spaces too, or becomes a Viewer.</summary>
    public async Task End(Guid workspaceId, string agentId, bool removed, CancellationToken ct)
    {
        if (removed)
        {
            var asked = await db.SpaceMembers.Where(m => m.AuthorId == agentId && m.Role == SpaceRoles.Asked).Select(m => m.SpaceId).ToListAsync(ct);
            await db.SpaceMembers.Where(m => m.AuthorId == agentId).ExecuteDeleteAsync(ct);
            foreach (var spaceId in asked) await notifier.ForgetSpaceRequests(spaceId, ct);
        }
        await Credentials.Revoke(db, workspaceId, agentId, time.GetUtcNow(), ct);
        foreach (var channelId in await db.AgentSettings.Where(s => s.AgentId == agentId).Select(s => s.ChannelId).ToListAsync(ct)) await channels.RemoveAsync(channelId, ct);
        await db.AgentFeeds.Where(f => f.AgentId == agentId).ExecuteDeleteAsync(ct);
    }
}

internal static class Credentials
{
    /// <summary>As a person's own API key looks. Whoever manages the agent may put a new one in its place.</summary>
    public static ApiKeyView View(AgentCredential c) =>
        new(c.Id, c.Name, c.Prefix, c.Scopes.Split(' '), c.CreatedAt, c.ExpiresAt, c.LastUsedAt, Owner: null, Mine: true);

    /// <summary>Ends an agent's credentials in a team, or every agent's.</summary>
    public static Task Revoke(ICaxadiaDbContext db, Guid workspaceId, string? agentId, DateTimeOffset now, CancellationToken ct) =>
        db.Credentials.Where(c => c.WorkspaceId == workspaceId && (agentId == null || c.AgentId == agentId) && c.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.RevokedAt, now), ct);
}
