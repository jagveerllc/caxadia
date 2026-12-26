using Caxadia.Api.Auth;
using Caxadia.Application.Articles;
using MediatR;

namespace Caxadia.Api;

// Article preview, revisions and the by-slug lookup, inside /api and its private-instance filter.
public static class ArticleEndpoints
{
    public sealed record PreviewRequest(string? Title, string? Body);

    public static RouteGroupBuilder MapArticleEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/articles/preview", (HttpContext h, ISender s, PreviewRequest r, CancellationToken ct) => s.Send(new PreviewArticleQuery(h.CurrentActor(), r.Title, r.Body), ct));
        api.MapGet("/articles/by-slug/{handle}/{slug}", (HttpContext h, ISender s, string handle, string slug, CancellationToken ct) => s.Send(new GetArticleBySlugQuery(h.CurrentActor(), handle, slug), ct)).AllowAgents();
        api.MapGet("/posts/{id:guid}/revisions", (HttpContext h, ISender s, Guid id, CancellationToken ct) => s.Send(new ListRevisionsQuery(h.CurrentActor(), id), ct)).AllowAgents();
        api.MapGet("/posts/{id:guid}/revisions/{number:int}", (HttpContext h, ISender s, Guid id, int number, CancellationToken ct) => s.Send(new GetRevisionQuery(h.CurrentActor(), id, number), ct)).AllowAgents();
        api.MapPost("/posts/{id:guid}/revisions/{number:int}/restore", (HttpContext h, ISender s, Guid id, int number, DateTimeOffset? expectedUpdatedAt, CancellationToken ct) => s.Send(new RestoreRevisionCommand(h.CurrentActor(), id, number, expectedUpdatedAt), ct)).AllowAgents();
        return api;
    }
}
