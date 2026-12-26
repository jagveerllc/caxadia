using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Tags;
using MediatR;

namespace Caxadia.Api;

// Discovery: trending tags, and the signed-in person's muted words and tags. A tag's posts are GET /feed?tag=.
public static class TagEndpoints
{
    public static RouteGroupBuilder MapTagEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tags/trending", async (HttpContext h, ISender s, CancellationToken ct) => new { items = await s.Send(new TrendingTagsQuery(h.CurrentActor()), ct) }).AllowAgents();
        api.MapGet("/me/muted-words", async (HttpContext h, ISender s, CancellationToken ct) => new { items = await s.Send(new ListMutedWordsQuery(h.CurrentActor()), ct) });
        api.MapPost("/me/muted-words", async (HttpContext h, ISender s, AddMutedWord r, CancellationToken ct) =>
        {
            var added = await s.Send(new AddMutedWordCommand(h.CurrentActor(), r), ct);
            return added.Created ? Results.Created($"/api/me/muted-words/{added.Word.Id}", added.Word) : Results.Ok(added.Word);
        });
        api.MapDelete("/me/muted-words/{id:guid}", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new RemoveMutedWordCommand(h.CurrentActor(), id), ct); return Results.NoContent(); });
        return api;
    }
}
