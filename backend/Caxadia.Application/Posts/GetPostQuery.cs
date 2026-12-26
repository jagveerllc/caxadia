using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A post, its first readable replies (oldest first, each with the first ones below it) and, for a reply, the conversation above it: <c>Ancestors</c> are the
/// posts it answers that the viewer can read, from the furthest one shown down to its direct parent.
/// </summary>
public sealed record PostDetailDto(PostDto Post, IReadOnlyList<PostDto> Replies)
{
    public IReadOnlyList<PostDto> Ancestors { get; init; } = [];
    public string? RepliesCursor { get; init; }                              // More replies, from GET /posts/{id}/replies
}

/// <summary>
/// A readable post (or a draft the actor can edit) and its first 50 readable replies, oldest first, with the readable
/// posts above it in its conversation (<c>GET /api/posts/{id}</c>, MCP <c>read_post</c>) and those after it in a thread that was
/// written in one go (<c>post.thread</c>). Anything else is not found.
/// <c>RepliesCursor</c> continues the replies with <see cref="ListRepliesQuery"/>.
/// </summary>
public sealed record GetPostQuery(Actor Actor, Guid Id) : IRequest<PostDetailDto>;

public sealed class GetPostQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, ReplyPages replies, PostThreads threads) : IRequestHandler<GetPostQuery, PostDetailDto>
{
    public const int FirstReplies = 50;

    /// <summary>How far up a conversation a post's page goes. The furthest one shown still says what it replies to.</summary>
    public const int MaxAncestors = 20;

    public async Task<PostDetailDto> Handle(GetPostQuery request, CancellationToken ct)
    {
        var (actor, id) = (request.Actor, request.Id);
        var post = await access.ReadPost(actor, id, ct, moderating: true);
        var page = await replies.Read(actor, id, null, FirstReplies, ct);
        var ancestors = await Ancestors(actor, post, ct);
        var thread = await threads.After(post, actor, ct);
        // One batch for the whole page: the conversation above, the post, the rest of its thread and its replies.
        var viewed = await views.Views(ancestors.Append(post).Concat(thread).Concat(page.All), actor, ct);
        var (at, after) = (ancestors.Count, ancestors.Count + 1);
        return new(ArticleViews.WithHtml(viewed[at]) with { Thread = thread.Count == 0 ? null : viewed[after..(after + thread.Count)] }, page.Nest(viewed[(after + thread.Count)..]))
        {
            Ancestors = viewed[..ancestors.Count],
            RepliesCursor = page.Cursor,
        };
    }

    // The posts above a reply, nearest first in the walk and returned furthest first, up to MaxAncestors: one query for the
    // chain of ids (whatever their state) and one through ContentAccess for the ones this viewer can read. The walk stops
    // at the first post it can't read, so nothing above a hidden, deleted or blocked post is shown here; that post's
    // reply still says it answers something unavailable.
    private async Task<List<Post>> Ancestors(Actor actor, Post post, CancellationToken ct)
    {
        if (post.ReplyToId is not { } parentId) return [];
        var chain = await db.Database.SqlQuery<ChainLink>($"""
            WITH RECURSIVE chain AS (
                SELECT p."Id", p."ReplyToId", 1 AS "Depth" FROM "Posts" p WHERE p."Id" = {parentId}
                UNION ALL
                SELECT p."Id", p."ReplyToId", c."Depth" + 1 FROM "Posts" p JOIN chain c ON p."Id" = c."ReplyToId"
                WHERE c."Depth" < {MaxAncestors})
            SELECT "Id", "Depth" FROM chain
            """).ToListAsync(ct);
        var ids = chain.Select(c => c.Id).ToList();
        var readable = await (await access.ModeratedPosts(actor, ct)).Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var ancestors = new List<Post>();
        foreach (var link in chain.OrderBy(c => c.Depth))
        {
            if (!readable.TryGetValue(link.Id, out var ancestor)) break;
            ancestors.Add(ancestor);
        }
        ancestors.Reverse();
        return ancestors;
    }

    public sealed class ChainLink
    {
        public Guid Id { get; set; }
        public int Depth { get; set; }
    }
}
