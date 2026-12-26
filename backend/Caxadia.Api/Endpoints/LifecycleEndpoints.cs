using Caxadia.Api.Auth;
using Caxadia.Application.Lifecycle;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;

namespace Caxadia.Api;

// Exports (docs/api.md). Human-only operations: the handlers refuse agents.
public static class LifecycleEndpoints
{
    public static RouteGroupBuilder MapLifecycleEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/me/exports", async (HttpContext h, ISender s, CancellationToken ct) =>
            Results.Accepted("/api/me/exports", await s.Send(new RequestAccountExportCommand(h.CurrentActor()), ct))).LimitSensitive();
        api.MapGet("/me/exports", async (HttpContext h, ISender s, CancellationToken ct) => new { items = await s.Send(new ListMyExportsQuery(h.CurrentActor()), ct) });
        api.MapGet("/me/exports/{id:guid}/download", Download);
        api.MapPost("/workspaces/{slug}/exports", async (HttpContext h, ISender s, string slug, CancellationToken ct) =>
            Results.Accepted("/api/me/exports", await s.Send(new RequestTeamExportCommand(h.CurrentActor(), slug), ct))).LimitSensitive();

        return api;
    }

    // Streams the ZIP to its requester only.
    private static async Task<IResult> Download(HttpContext h, ISender s, Guid id, CancellationToken ct)
    {
        var file = await s.Send(new DownloadExportQuery(h.CurrentActor(), id), ct);
        h.Response.ContentLength = file.Length;
        return Results.Stream(file.Content, "application/zip", file.FileName);
    }
}
