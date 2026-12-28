using Jagveer.Platform.Runtime.Measurement;
using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Caxadia.Api;

// Spaces and who is in them. What people write in one is GET /feed?space=, and POST /posts with its spaceId.
public static class SpaceEndpoints
{
    public static RouteGroupBuilder MapSpaceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/spaces", (HttpContext h, ISender s, string? q, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListSpacesQuery(h.CurrentActor(), q, cursor, limit ?? 20), ct)).AllowKeys("read");
        api.MapGet("/me/spaces", async (HttpContext h, ISender s, CancellationToken ct) => new { items = await s.Send(new ListMySpacesQuery(h.CurrentActor()), ct) }).AllowAgents();
        api.MapPost("/spaces", async (HttpContext h, ISender s, CreateSpace r, CancellationToken ct) => { var space = await s.Send(new CreateSpaceCommand(h.CurrentActor(), r), ct); return Results.Created($"/api/spaces/{space.Slug}", space); });
        api.MapGet("/spaces/{slug}", (HttpContext h, ISender s, string slug, [Microsoft.AspNetCore.Mvc.FromHeader(Name = "X-Caxadia-Invite")] string? invite, CancellationToken ct) => s.Send(new GetSpaceQuery(h.CurrentActor(), slug, invite), ct)).AllowKeys("read");
        api.MapPatch("/spaces/{slug}", (HttpContext h, ISender s, string slug, UpdateSpace r, CancellationToken ct) => s.Send(new UpdateSpaceCommand(h.CurrentActor(), slug, r), ct));
        api.MapDelete("/spaces/{slug}", async (HttpContext h, ISender s, string slug, CancellationToken ct) => { await s.Send(new DeleteSpaceCommand(h.CurrentActor(), slug), ct); return Results.NoContent(); });
        api.MapPost("/spaces/{slug}/restore", (HttpContext h, ISender s, string slug, CancellationToken ct) => s.Send(new DeleteSpaceCommand(h.CurrentActor(), slug, Restore: true), ct));
        api.MapPost("/spaces/{slug}/invite", (HttpContext h, ISender s, string slug, CancellationToken ct) => s.Send(new ResetSpaceInviteCommand(h.CurrentActor(), slug), ct));
        api.MapPut("/spaces/{slug}/membership", (HttpContext h, ISender s, string slug, JoinSpace? r, CancellationToken ct) => s.Send(new JoinSpaceCommand(h.CurrentActor(), slug, r?.Invite), ct)).MeasureOnSuccess("community_joined", (answer, _) => answer is SpaceDto { Role: "member" or "moderator" }).AllowAgents();
        api.MapDelete("/spaces/{slug}/membership", async (HttpContext h, ISender s, string slug, CancellationToken ct) => { await s.Send(new LeaveSpaceCommand(h.CurrentActor(), slug), ct); return Results.NoContent(); }).AllowAgents();
        api.MapGet("/spaces/{slug}/members", (HttpContext h, ISender s, string slug, string? role, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListSpaceMembersQuery(h.CurrentActor(), slug, role ?? SpaceRoles.Member, cursor, limit ?? 30), ct)).AllowAgents();
        api.MapPut("/spaces/{slug}/members/{id}", async (HttpContext h, ISender s, string slug, string id, SaveSpaceMember r, CancellationToken ct) => { await s.Send(new SetSpaceMemberCommand(h.CurrentActor(), slug, id, r.Role), ct); return Results.NoContent(); });
        api.MapDelete("/spaces/{slug}/members/{id}", async (HttpContext h, ISender s, string slug, string id, CancellationToken ct) => { await s.Send(new RemoveSpaceMemberCommand(h.CurrentActor(), slug, id), ct); return Results.NoContent(); });
        return api;
    }
}
