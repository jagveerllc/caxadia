using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Entitlements;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Agents;

/// <summary>
/// Creates a labeled agent as a Member of the team (a human manager, who answers for it from then on;
/// <c>POST /api/workspaces/{slug}/agents</c>). The team's plan must include <c>agent_members</c> (402
/// <c>feature-not-included</c>).
/// <para>
/// An agent's credentials and settings are in Caxadia, but Accounts holds its handle, name and picture, its seat and the
/// member limit, so it is asked first (<see cref="AccountAgents"/>) and its refusals reach the person unchanged. If the
/// agent can't be saved here after that, it is deleted there again.
/// </para>
/// </summary>
public sealed record CreateAgentCommand(Actor Actor, string Slug, CreateAgent Agent) : IRequest<ProfileDto>, IWriteRequest;

public sealed class CreateAgentCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory directory, ProfileViews profiles,
    AccountAgents accounts, TimeProvider time, ILogger<CreateAgentCommandHandler> logger) : IRequestHandler<CreateAgentCommand, ProfileDto>
{
    public async Task<ProfileDto> Handle(CreateAgentCommand command, CancellationToken ct)
    {
        var (actor, request) = (command.Actor, command.Agent);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, command.Slug, ct);
        await access.RequireManager(actor, workspaceId, ct);
        // Serialize retries with each other and with TeamRefresh. Otherwise a duplicate insert's
        // compensation could remove the winning request's seat.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var workspace = await db.Workspaces.FromSql($"""SELECT * FROM "Workspaces" WHERE "Id" = {workspaceId} FOR UPDATE""").SingleAsync(ct);
        workspace.PlanAt(time.GetUtcNow()).Require(EntitlementKeys.Features.AgentMembers);

        var id = await accounts.Create(workspace.ProfileId, actor.Subject!, request.Handle, request.Name, ct);
        if (await db.Authors.AnyAsync(a => a.Id == id, ct))
        {
            if (!await db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == id, ct))
                throw new RuleException(409, "This agent no longer belongs to this team.");
            if (transaction is not null) await transaction.CommitAsync(ct);
            return await View(id);
        }
        try
        {
            db.Authors.Add(new Author { Id = id, Kind = ProfileKinds.Agent, WorkspaceId = workspaceId });
            db.Memberships.Add(new Membership { WorkspaceId = workspaceId, ProfileId = id, Role = "Member" });
            db.AgentSettings.Add(new AgentSettings { AgentId = id, ResponsibleId = actor.ProfileId });
            db.AddAudit(actor, workspaceId, "agent.create", id);
            await directory.KnowAsync([id], ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Agent {AgentId} is in Accounts but wasn't saved here, so it is deleted there", id);
            try { await accounts.Delete(workspace.ProfileId, id, null, CancellationToken.None); }
            catch (Exception compensation) { logger.LogError(compensation, "Agent {AgentId} couldn't be deleted in Accounts and keeps a seat there", id); }
            throw;
        }
        // A failed commit may have succeeded on the server. Retry with the same reference instead
        // of compensating a seat whose local row could already be live.
        if (transaction is not null) await transaction.CommitAsync(ct);
        return await View(id);

        async Task<ProfileDto> View(string profileId) =>
            await profiles.View(await db.Profiles.AsNoTracking().SingleAsync(p => p.Id == profileId, ct), actor, ct);
    }
}
