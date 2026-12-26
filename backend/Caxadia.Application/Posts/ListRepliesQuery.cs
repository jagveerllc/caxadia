using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A page of a post's readable replies, oldest first, each with the first ones below it (<c>GET /api/posts/{id}/replies</c>, MCP <c>read_replies</c>):
/// <c>Limit</c> (default 50, at most 100) after the previous page's <c>Cursor</c>, the <c>repliesCursor</c> of
/// <c>GET /api/posts/{id}</c> or this list's <c>nextCursor</c>. The post itself must be readable, exactly as for
/// <see cref="GetPostQuery"/>, or deleted with replies that are still readable; else not found.
/// </summary>
public sealed record ListRepliesQuery(Actor Actor, Guid Id, string? Cursor = null, int Limit = 50) : IRequest<FeedDto>;

public sealed class ListRepliesQueryValidator : AbstractValidator<ListRepliesQuery>
{
    public ListRepliesQueryValidator() => RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
}

public sealed class ListRepliesQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, ReplyPages replies) : IRequestHandler<ListRepliesQuery, FeedDto>
{
    public async Task<FeedDto> Handle(ListRepliesQuery request, CancellationToken ct)
    {
        var deleted = !await db.Posts.AnyAsync(p => p.Id == request.Id && p.DeletedAt == null, ct);
        if (!deleted) await access.ReadPost(request.Actor, request.Id, ct, moderating: true);
        var page = await replies.Read(request.Actor, request.Id, request.Cursor, request.Limit, ct);
        if (deleted && page.Replies.Count == 0) throw ContentAccess.NotFound();
        return new(page.Nest(await views.Views(page.All, request.Actor, ct)), page.Cursor);
    }
}
