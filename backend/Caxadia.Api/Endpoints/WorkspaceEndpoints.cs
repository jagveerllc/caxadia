using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Activity;
using Caxadia.Application.Posts;
using Caxadia.Application.Workspaces;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Caxadia.Api;

// Workspaces, their activity and their members' API keys. Workspace routes take the workspace slug: the
// handle of its profile. docs/api.md lists them.
public static class WorkspaceEndpoints
{
    public static RouteGroupBuilder MapWorkspaceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/workspaces", (HttpContext h, ISender s, CancellationToken ct) => s.Send(new ListMyWorkspacesQuery(h.CurrentActor()), ct)).AllowKeys("read");

        var workspace = api.MapGroup("/workspaces/{slug}");
        workspace.MapGet("", (HttpContext h, ISender s, string slug, CancellationToken ct) => s.Send(new GetWorkspaceQuery(h.CurrentActor(), slug), ct)).AllowAgents();
        workspace.MapPatch("", (HttpContext h, ISender s, string slug, UpdateTeam r, CancellationToken ct) => s.Send(new UpdateTeamCommand(h.CurrentActor(), slug, r), ct));
        // The team's activity (its audit log), for its human Owners and Admins.
        workspace.MapGet("/activity", (HttpContext h, ISender s, string slug, string? actor, string? actors, Guid? credential, string? cursor, int? limit, CancellationToken ct) => s.Send(new GetTeamActivityQuery(h.CurrentActor(), slug, actor, actors, credential, cursor, limit ?? 50), ct));
        // How what the team and its agents published did, for those who may publish as the team.
        workspace.MapGet("/results", (HttpContext h, ISender s, string slug, int? days, string? cursor, int? limit, CancellationToken ct) => s.Send(new GetTeamResultsQuery(h.CurrentActor(), slug, days ?? 30, cursor, limit ?? 20), ct));
        workspace.MapChannel<TeamChannelAccess>("/channel");
        // What the team's agents wrote and this person may publish or decline (PATCH /posts/{id}, POST /posts/{id}/decline).
        workspace.MapGet("/waiting", (HttpContext h, ISender s, string slug, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListWaitingPostsQuery(h.CurrentActor(), slug, cursor, limit ?? 30), ct));
        return api;
    }
}
