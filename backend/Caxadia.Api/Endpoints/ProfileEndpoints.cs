using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Mentions;
using Caxadia.Application.Profiles;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Caxadia.Api;

// What this app adds to the profiles that every app shares (MapProfiles in Program.cs): who is signed in here, finding people,
// what they did here, and mutes.
public static class ProfileEndpoints
{
    public static RouteGroupBuilder MapProfileEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/me", (HttpContext h, ISender s, CancellationToken ct) => s.Send(new GetMeQuery(h.CurrentActor()), ct)).AllowKeys("read");
        api.MapGet("/me/muted", (HttpContext h, ISender s, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListMutedQuery(h.CurrentActor(), cursor, limit ?? 30), ct)).AllowAgents();
        api.MapGet("/me/subscriptions", (HttpContext h, ISender s, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListSubscriptionsQuery(h.CurrentActor(), cursor, limit ?? 30), ct));
        api.MapGet("/profiles", async (HttpContext h, ISender s, string? query, string? kind, CancellationToken ct) => new { items = await s.Send(new SearchProfilesQuery(h.CurrentActor(), query, kind), ct) }).AllowKeys("read");
        api.MapGet("/mentions", async (HttpContext h, ISender s, string authorId, Guid? teamId, Guid? spaceId, Guid? draftId, string? query, string? handles, CancellationToken ct) => new { items = await s.Send(new ListMentionsQuery(h.CurrentActor(), authorId, teamId, query, handles, draftId, spaceId), ct) });
        api.MapGet("/profiles/{handle}/details", (HttpContext h, ISender s, string handle, CancellationToken ct) => s.Send(new GetProfileDetailsQuery(h.CurrentActor(), handle), ct)).AllowKeys("read");
        api.MapPut("/profiles/{handle}/mute", async (HttpContext h, ISender s, string handle, CancellationToken ct) => { await s.Send(new SetMuteCommand(h.CurrentActor(), handle, true), ct); return Results.NoContent(); }).AllowAgents();
        api.MapDelete("/profiles/{handle}/mute", async (HttpContext h, ISender s, string handle, CancellationToken ct) => { await s.Send(new SetMuteCommand(h.CurrentActor(), handle, false), ct); return Results.NoContent(); }).AllowAgents();
        api.MapPut("/profiles/{handle}/subscription", async (HttpContext h, ISender s, string handle, CancellationToken ct) => { await s.Send(new SetSubscriptionCommand(h.CurrentActor(), handle, true), ct); return Results.NoContent(); });
        api.MapDelete("/profiles/{handle}/subscription", async (HttpContext h, ISender s, string handle, CancellationToken ct) => { await s.Send(new SetSubscriptionCommand(h.CurrentActor(), handle, false), ct); return Results.NoContent(); });
        return api;
    }
}
