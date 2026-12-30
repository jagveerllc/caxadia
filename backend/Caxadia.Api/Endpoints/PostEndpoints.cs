using Jagveer.Platform.Runtime.Measurement;
using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Posts;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Caxadia.Api;

// Feeds, drafts, posts and articles, reactions and reads.
public static class PostEndpoints
{
    public static RouteGroupBuilder MapPostEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/feed", (HttpContext h, ISender s, string? feed, string? q, string? author, string? cursor, int? limit, string? kind, string? authors, string? replies, bool? media, string? tag, Guid? quoteOf, string? from, DateTimeOffset? since, Guid? team, Guid? space, CancellationToken ct) =>
            s.Send(new GetFeedQuery(h.CurrentActor(), feed, q, author, cursor, limit ?? 20, kind, authors, replies, media ?? false) { Tag = tag, QuoteOf = quoteOf, From = from, Since = since, Team = team, Space = space }, ct)).AllowKeys("read");
        api.MapGet("/feed/highlights", async (HttpContext h, ISender s, DateTimeOffset since, int? limit, CancellationToken ct) => new { items = await s.Send(new GetHighlightsQuery(h.CurrentActor(), since, Limit: limit ?? 3), ct) });
        api.MapGet("/drafts", (HttpContext h, ISender s, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListDraftsQuery(h.CurrentActor(), cursor, limit ?? 30), ct)).AllowKeys("read");
        api.MapPost("/posts", async (HttpContext h, ISender s, CreatePost r, CancellationToken ct) => { var post = await s.Send(new CreatePostCommand(h.CurrentActor(), r, h.Request.Headers["Idempotency-Key"].FirstOrDefault()), ct); return Results.Created($"/api/posts/{post.Id}", post); }).MeasureOnSuccess("post_created", (answer, _) => IsNew(answer, "post"))
            .MeasureOnSuccess("article_published", (answer, _) => IsNew(answer, "article")).AllowKeys("read");
        api.MapPost("/posts/reads", async (HttpContext h, ISender s, CountReads r, CancellationToken ct) => { await s.Send(new CountReadsCommand(h.CurrentActor(), r.Ids), ct); return Results.NoContent(); });
        api.MapGet("/posts/{id:guid}", (HttpContext h, ISender s, Guid id, CancellationToken ct) => s.Send(new GetPostQuery(h.CurrentActor(), id), ct)).AllowKeys("read");
        api.MapGet("/posts/{id:guid}/replies", (HttpContext h, ISender s, Guid id, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListRepliesQuery(h.CurrentActor(), id, cursor, limit ?? 50), ct)).AllowKeys("read");
        api.MapPatch("/posts/{id:guid}", (HttpContext h, ISender s, Guid id, UpdatePost r, CancellationToken ct) => s.Send(new UpdatePostCommand(h.CurrentActor(), id, r), ct))
            .MeasureOnSuccess("post_created", (answer, arguments) => IsNew(answer, "post") && Publishes(arguments))
            .MeasureOnSuccess("article_published", (answer, arguments) => IsNew(answer, "article") && Publishes(arguments)).AllowKeys("read");
        api.MapDelete("/posts/{id:guid}", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new DeletePostCommand(h.CurrentActor(), id), ct); return Results.NoContent(); }).AllowAgents();
        api.MapPost("/posts/{id:guid}/decline", (HttpContext h, ISender s, Guid id, DeclinePost? r, CancellationToken ct) => s.Send(new DeclinePostCommand(h.CurrentActor(), id, r?.Reason, r?.ExpectedUpdatedAt), ct));
        // What the people of a team say about a draft of it.
        api.MapGet("/posts/{id:guid}/comments", (HttpContext h, ISender s, Guid id, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListDraftCommentsQuery(h.CurrentActor(), id, cursor, limit ?? 50), ct));
        api.MapPost("/posts/{id:guid}/comments", async (HttpContext h, ISender s, Guid id, AddDraftComment r, CancellationToken ct) => Results.Created($"/api/posts/{id}/comments", await s.Send(new AddDraftCommentCommand(h.CurrentActor(), id, r.Body), ct)));
        api.MapDelete("/posts/{id:guid}/comments/{commentId:guid}", async (HttpContext h, ISender s, Guid id, Guid commentId, CancellationToken ct) => { await s.Send(new DeleteDraftCommentCommand(h.CurrentActor(), id, commentId), ct); return Results.NoContent(); });
        api.MapPut("/posts/{id:guid}/pin", (HttpContext h, ISender s, Guid id, CancellationToken ct) => s.Send(new PinPostCommand(h.CurrentActor(), id, true), ct)).AllowAgents();
        api.MapDelete("/posts/{id:guid}/pin", (HttpContext h, ISender s, Guid id, CancellationToken ct) => s.Send(new PinPostCommand(h.CurrentActor(), id, false), ct)).AllowAgents();
        foreach (var kind in new[] { "like", "repost" })
            api.MapGet($"/posts/{{id:guid}}/{kind}s", (HttpContext h, ISender s, Guid id, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListReactionsQuery(h.CurrentActor(), id, kind, cursor, limit ?? 30), ct)).AllowAgents();
        api.MapGet("/posts/{id:guid}/coming", (HttpContext h, ISender s, Guid id, string? cursor, int? limit, CancellationToken ct) => s.Send(new ListReactionsQuery(h.CurrentActor(), id, "coming", cursor, limit ?? 30), ct)).AllowAgents();
        api.MapPut("/posts/{id:guid}/coming", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new SetReactionCommand(h.CurrentActor(), id, "coming", true), ct); return Results.NoContent(); });
        api.MapDelete("/posts/{id:guid}/coming", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new SetReactionCommand(h.CurrentActor(), id, "coming", false), ct); return Results.NoContent(); });
        api.MapPut("/posts/{id:guid}/vote", (HttpContext h, ISender s, Guid id, Vote r, CancellationToken ct) => s.Send(new VoteCommand(h.CurrentActor(), id, r.Choice), ct));
        foreach (var action in new[] { "like", "repost", "bookmark" })
        {
            api.MapPut($"/posts/{{id:guid}}/{action}", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new SetReactionCommand(h.CurrentActor(), id, action, true), ct); return Results.NoContent(); }).AllowAgents();
            api.MapDelete($"/posts/{{id:guid}}/{action}", async (HttpContext h, ISender s, Guid id, CancellationToken ct) => { await s.Send(new SetReactionCommand(h.CurrentActor(), id, action, false), ct); return Results.NoContent(); }).AllowAgents();
        }
        return api;

        // Published, and not changed since: "Publish changes" sends the same request as the first time.
        static bool IsNew(object? answer, string kind) => answer is PostDto { Status: "published", EditedAt: null } post && post.Kind == kind;
        static bool Publishes(IList<object?> arguments) => arguments.OfType<UpdatePost>().Any(update => update.Status == "published");
    }
}
