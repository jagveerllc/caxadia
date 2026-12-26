using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Workspaces;

/// <summary>
/// Changes a team's own settings in this app (a human Owner or Admin; <c>PATCH /api/workspaces/{slug}</c>); one left null
/// stays. Its name, members and plan are in Accounts.
/// </summary>
public sealed record UpdateTeamCommand(Actor Actor, string Slug, UpdateTeam Changes) : IRequest<WorkspaceDto>, IWriteRequest;

public sealed class UpdateTeamCommandHandler(ICaxadiaDbContext db, ContentAccess access, WorkspaceViews views) : IRequestHandler<UpdateTeamCommand, WorkspaceDto>
{
    public async Task<WorkspaceDto> Handle(UpdateTeamCommand request, CancellationToken ct)
    {
        var (actor, changes) = (request.Actor, request.Changes);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        var membership = await access.RequireManager(actor, workspaceId, ct);
        var workspace = await db.Workspaces.SingleAsync(w => w.Id == workspaceId, ct);
        if (changes.ViewersCanReply is { } viewersCanReply && viewersCanReply != workspace.ViewersCanReply)
        {
            workspace.ViewersCanReply = viewersCanReply;
            db.AddAudit(actor, workspaceId, viewersCanReply ? "team.viewers-reply.on" : "team.viewers-reply.off", workspaceId.ToString());
            await db.SaveChangesAsync(ct);
        }
        return await views.View(workspace, membership.Role, ct);
    }
}
