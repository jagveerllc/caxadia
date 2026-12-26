using Caxadia.Application.Abstractions;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Agents;

/// <summary>
/// Brings a team up to date when nobody signs in for it: before one of its agents acts, and when a manager opens it. Its
/// plan, name and slug follow the revision, as in <see cref="SignInStore"/>. An agent that Accounts no longer has is
/// removed here, and one it made a Viewer becomes one, with their connections ended. Nothing here adds an agent or
/// raises its role: a manager does that here, and Accounts is asked first.
/// </summary>
public sealed class TeamRefresh(ICaxadiaDbContext db, AccountAgents accounts, AgentConnections connections, IMemoryCache cache, TimeProvider time, ILogger<TeamRefresh> logger)
{
    // How long an agent goes on working where it was removed, or without the plan its team had. The same as for API keys.
    private static readonly TimeSpan AskAgain = TimeSpan.FromMinutes(10);

    /// <summary>Asks Accounts, unless this server did so in the last 10 minutes, and stores the answer.</summary>
    /// <exception cref="AccountsUnavailableException">503. Nothing was stored.</exception>
    public async Task Refresh(Guid workspaceId, CancellationToken ct)
    {
        var key = (typeof(TeamRefresh), workspaceId);
        if (cache.TryGetValue(key, out _)) return;
        var profileId = await db.Workspaces.Where(w => w.Id == workspaceId && w.Kind == "team").Select(w => w.ProfileId).SingleAsync(ct);
        var asked = time.GetUtcNow();
        await Store(workspaceId, await accounts.ReadTeam(profileId, ct), asked, ct);
        cache.Set(key, true, AskAgain);
    }

    private async Task Store(Guid workspaceId, AccountTeam? team, DateTimeOffset asked, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var workspace = await db.Workspaces.FromSql($"""SELECT * FROM "Workspaces" WHERE "Id" = {workspaceId} FOR UPDATE""").SingleAsync(ct);
        await db.ChangeTracker.Context.Entry(workspace).ReloadAsync(ct);
        if (team is null)
        {
            // Deleted: the worker erases it. Until then it has no plan, so nobody works in it.
            logger.LogInformation("Accounts doesn't have team {ProfileId}", workspace.ProfileId);
            workspace.Plan = null;
        }
        else
        {
            if (team.Revision >= workspace.Revision) SignInStore.Describe(workspace, team.Name, team.Slug, team.Plan, team.Revision);
            await StoreAgents(workspace, team.Agents, asked, ct);
        }
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    private async Task StoreAgents(Workspace workspace, IReadOnlyList<AccountAgent> listed, DateTimeOffset asked, CancellationToken ct)
    {
        var agents = await (from member in db.Memberships
                            join agent in db.Authors on member.ProfileId equals agent.Id
                            where member.WorkspaceId == workspace.Id && agent.Kind == ProfileKinds.Agent
                            select new { Member = member, Agent = agent }).ToListAsync(ct);
        foreach (var local in agents)
        {
            var found = listed.FirstOrDefault(a => a.Id == local.Agent.Id);
            if (found is not null)
            {
                if (found.Role != "viewer" || local.Member.Role == "Viewer") continue;
                local.Member.Role = "Viewer";
            }
            else if (local.Agent.CreatedAt >= asked) continue;   // Added since the answer
            else db.Memberships.Remove(local.Member);

            logger.LogInformation("Accounts {Change} agent {AgentId} of team {ProfileId}", found is null ? "removed" : "lowered", local.Agent.Id, workspace.ProfileId);
            await connections.End(workspace.Id, local.Agent.Id, found is null, ct);
            db.Audit.Add(new AuditEntry
            {
                ActorId = local.Agent.Id, WorkspaceId = workspace.Id, Action = found is null ? "agent.remove.accounts" : "agent.role.accounts",
                Target = local.Agent.Id, CreatedAt = asked,
            });
        }
    }
}
