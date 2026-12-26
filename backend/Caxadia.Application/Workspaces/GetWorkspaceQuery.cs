using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Workspaces;

/// <summary>
/// A workspace and its members, humans and agents
/// (<c>GET /api/workspaces/{slug}</c>). Any member may read it, Viewers and agents included; anyone else gets 404. For a
/// manager, who changes the agents here, a team is first brought up to date with Accounts.
/// </summary>
public sealed record GetWorkspaceQuery(Actor Actor, string Slug) : IRequest<WorkspaceDetailDto>;

public sealed class GetWorkspaceQueryHandler(ICaxadiaDbContext db, ContentAccess access, WorkspaceViews views, ProfileViews profiles, TeamRefresh teams,
    ILogger<GetWorkspaceQueryHandler> logger)
    : IRequestHandler<GetWorkspaceQuery, WorkspaceDetailDto>
{
    private static readonly string[] RoleOrder = ["Owner", "Admin", "Member", "Viewer"];

    public async Task<WorkspaceDetailDto> Handle(GetWorkspaceQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        var membership = await access.RequireMembership(actor, workspaceId, false, ct);
        var workspace = await db.Workspaces.SingleAsync(w => w.Id == workspaceId, ct);
        if (workspace.Kind == "team" && actor is { IsAgent: false, IsScoped: false } && Rules.CanManage(membership.Role))
            try
            {
                await teams.Refresh(workspaceId, ct);
            }
            catch (AccountsUnavailableException ex)
            {
                logger.LogWarning(ex, "Workspace {WorkspaceId} is shown as it was last known", workspaceId);
            }
        var memberships = await db.Memberships.Where(m => m.WorkspaceId == workspaceId).ToListAsync(ct);
        var everyone = memberships;
        var memberIds = memberships.Select(m => m.ProfileId).ToArray();
        // Members the viewer has blocked, or who blocked the viewer, are left out, as everywhere else, but not for a manager.
        var visible = !actor.IsScoped && Rules.CanManage(membership.Role) ? access.PastBlocks(actor) : access.VisibleProfiles(actor);
        var memberProfiles = await visible.Where(p => memberIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        memberships = memberships.Where(m => memberProfiles.ContainsKey(m.ProfileId)).ToList();
        memberships = memberships.OrderBy(m => Array.IndexOf(RoleOrder, m.Role)).ThenBy(m => memberProfiles[m.ProfileId].Shown(), StringComparer.OrdinalIgnoreCase).ToList();
        var memberViews = await profiles.Views(memberships.Select(m => memberProfiles[m.ProfileId]), actor, ct);
        var settings = await db.AgentSettings.Where(s => memberIds.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, s => AgentSettingsDto.Of(s, everyone), ct);
        var members = memberships.Select((member, i) => new MemberDto(memberViews[i], member.Role) { Agent = settings.GetValueOrDefault(member.ProfileId) }).ToList();
        return new WorkspaceDetailDto(await views.View(workspace, membership.Role, ct), members);
    }
}
