using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

/// <summary>
/// Agent credentials (<c>cax_</c>), for the authentication handler, the media route, scheduled articles and feeds. Not a MediatR
/// request: it runs before there is an <see cref="Actor"/>.
/// </summary>
public sealed class AgentAuthentication(ICaxadiaDbContext db, ContentAccess access, TeamRefresh teams, TimeProvider time)
{
    public const string Prefix = "cax_";

    // LastUsedAt is written at most this often per credential, so authentication doesn't write on every request.
    internal static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    /// <summary>The agent a bearer token stands for, or null. Records the use.</summary>
    public async Task<Actor?> Authenticate(string token, CancellationToken ct = default)
    {
        if (!SecretTokens.IsWellFormed(token, Prefix)) return null;
        var hash = SecretTokens.Hash(token);
        var credentialId = await db.Credentials.Where(c => c.TokenHash == hash).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (credentialId is not { } id || await ForCredential(id, ct) is not { } actor) return null;
        var now = time.GetUtcNow();
        var stale = now - TouchInterval;
        await db.Credentials.Where(c => c.Id == id && (c.LastUsedAt == null || c.LastUsedAt < stale))
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.LastUsedAt, now), ct);
        return actor;
    }

    /// <summary>
    /// The agent a credential stands for now, or null: it is unrevoked and unexpired, its agent is still a member of the
    /// team, and neither of them is suspended. The actor has that credential's scopes only (a Viewer agent: read
    /// only, whatever the credential says). While its team has it paused it only reads (<see cref="Actor.IsPaused"/>).
    /// </summary>
    /// <exception cref="FeatureNotIncludedException">402: the team's plan has no agent members.</exception>
    /// <exception cref="AccountsUnavailableException">503: the team can't be checked, so nobody acts in it.</exception>
    public Task<Actor?> ForCredential(Guid credentialId, CancellationToken ct = default) => UpToDate(async () =>
    {
        var now = time.GetUtcNow();
        var credential = await db.Credentials.AsNoTracking().SingleOrDefaultAsync(c => c.Id == credentialId && c.RevokedAt == null && c.ExpiresAt > now, ct);
        if (credential is null || await Current(credential.AgentId, credential.Scopes, ct) is not { } actor) return null;
        return actor with { CredentialId = credential.Id };
    }, ct);

    /// <summary>The agent as it posts what is new in its feed (<see cref="AgentFeed"/>), or null: by the same rules, without a key.</summary>
    /// <inheritdoc cref="ForCredential" path="/exception"/>
    public Task<Actor?> ForFeed(string agentId, CancellationToken ct) => UpToDate(() => Current(agentId, "read post", ct), ct);

    private async Task<Actor?> UpToDate(Func<Task<Actor?>> find, CancellationToken ct)
    {
        if (await find() is not { ProfileId: { } agentId }) return null;
        var workspaceId = await db.Authors.Where(p => p.Id == agentId).Select(p => p.WorkspaceId).SingleAsync(ct);
        await teams.Refresh(workspaceId, ct);
        // Accounts may have removed the agent or changed its role: decide again.
        if (await find() is not { } actor) return null;
        var team = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, ct);
        team.PlanAt(time.GetUtcNow()).Require(EntitlementKeys.Features.AgentMembers);
        return actor;
    }

    private async Task<Actor?> Current(string agentId, string scopes, CancellationToken ct)
    {
        var role = await db.Memberships.Where(m => m.ProfileId == agentId && db.Authors.Any(p => p.Id == agentId && p.Kind == ProfileKinds.Agent && p.WorkspaceId == m.WorkspaceId))
            .Select(m => m.Role).SingleOrDefaultAsync(ct);
        if (role is null || await access.IsSuspended(agentId, ct)) return null;
        var paused = await db.AgentSettings.AnyAsync(s => s.AgentId == agentId && s.PausedAt != null, ct);
        return new Actor(agentId, null, true, (role == "Viewer" ? ["read"] : scopes.Split(' ')).ToHashSet()) { IsPaused = paused };
    }
}
