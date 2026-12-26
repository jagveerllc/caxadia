using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

internal static class AgentLookup
{
    // A human manager of the team, and an agent that belongs to and is a member of it; else not found.
    public static async Task RequireAgentManager(ICaxadiaDbContext db, ContentAccess access, Actor actor, Guid workspaceId, string agentId, CancellationToken ct)
    {
        await access.RequireManager(actor, workspaceId, ct);
        await RequireAgent(db, workspaceId, agentId, ct);
    }

    public static async Task RequireAgent(ICaxadiaDbContext db, Guid workspaceId, string agentId, CancellationToken ct)
    {
        if (!await db.Authors.AnyAsync(p => p.Id == agentId && p.WorkspaceId == workspaceId && p.Kind == ProfileKinds.Agent, ct) || !await db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == agentId, ct)) throw ContentAccess.NotFound();
    }
}
