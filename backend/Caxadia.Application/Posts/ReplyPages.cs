using Caxadia.Application.Authorization;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>Reads a page of the replies to a post, each with the first replies below it.</summary>
public sealed class ReplyPages(ContentAccess access)
{
    /// <summary>How many replies come below each one, and how many levels of them.</summary>
    public const int Below = 2, Levels = 2;

    /// <summary>
    /// The readable replies, oldest first by (creation time, id) and strictly after the cursor, in one query, and one more
    /// for each level below them. The next post of a thread isn't one of them.
    /// </summary>
    public async Task<ReplyPage> Read(Actor actor, Guid postId, string? after, int limit, CancellationToken ct)
    {
        var visible = await access.ModeratedPosts(actor, ct);
        var replies = visible.Where(p => p.ReplyToId == postId && p.ThreadPosition == 0);
        if (FeedCursor.Parse(after, "reply") is { } cursor)
        {
            var (at, cursorId) = cursor;
            replies = replies.Where(p => p.CreatedAt > at || p.CreatedAt == at && p.Id.CompareTo(cursorId) > 0);
        }
        var page = await replies.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Take(limit + 1).ToListAsync(ct);
        var more = page.Count > limit;
        if (more) page.RemoveAt(limit);

        var below = new List<Post>();
        var level = page;
        for (var depth = 0; depth < Levels && level.Count > 0; depth++)
        {
            var ids = level.Select(p => p.Id).ToList();
            var answers = visible.Where(p => p.ReplyToId != null && ids.Contains(p.ReplyToId.Value));
            level = await visible.Where(p => ids.Contains(p.Id))
                .SelectMany(p => answers.Where(a => a.ReplyToId == p.Id).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Take(Below)).ToListAsync(ct);
            below.AddRange(level);
        }
        return new(page, more ? Cursor(page[^1].CreatedAt, page[^1].Id) : null, below);
    }

    internal static string Cursor(DateTimeOffset createdAt, Guid id) => FeedCursor.Format(createdAt, id);
}

/// <summary>The replies of a page, the cursor of the next one, and the replies below them.</summary>
public sealed record ReplyPage(List<Post> Replies, string? Cursor, List<Post> Below)
{
    public IEnumerable<Post> All => Replies.Concat(Below);

    /// <summary>The page's replies with those below in their place, from the views of <see cref="All"/>.</summary>
    public PostDto[] Nest(IEnumerable<PostDto> views)
    {
        var byId = views.ToDictionary(v => v.Id);
        var below = Below.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToLookup(p => p.ReplyToId!.Value);
        return Replies.Select(With).ToArray();

        PostDto With(Post reply)
        {
            var view = byId[reply.Id];
            var answers = below[reply.Id].ToList();
            return answers.Count == 0 ? view : view with
            {
                Replies = answers.Select(With).ToList(),
                RepliesCursor = view.ReplyCount > answers.Count ? ReplyPages.Cursor(answers[^1].CreatedAt, answers[^1].Id) : null,
            };
        }
    }
}
