using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Threads written in one go: a short post and the ones after it, each a reply to the one before, with their
/// <see cref="Post.ThreadPosition"/>. Until it is published a thread is one thing: it is changed, scheduled, published,
/// declined and deleted through its first post. After that each post is one of its own, and feeds show the first.
/// </summary>
public sealed class PostThreads(ICaxadiaDbContext db, ContentAccess access, MediaAttachments media, PostLinks links, ArticleSaves articles, PostViews views, TimeProvider time)
{
    /// <summary>The most posts of a thread, the first one included.</summary>
    public const int MaxPosts = 25;

    /// <summary>The posts after this one in its thread, in order: of an unpublished one all of them, else those the actor can read.</summary>
    public async Task<List<Post>> After(Post post, Actor actor, CancellationToken ct)
    {
        var first = post.ThreadRootId ?? post.Id;
        var thread = post.PublishedAt is null ? Unpublished([first]) : (await access.ModeratedPosts(actor, ct)).Where(p => p.ThreadRootId == first);
        return await thread.Where(p => p.ThreadPosition > post.ThreadPosition).OrderBy(p => p.ThreadPosition).ToListAsync(ct);
    }

    private IQueryable<Post> Unpublished(List<Guid> first) =>
        db.Posts.Where(p => p.ThreadPosition > 0 && p.PublishedAt == null && p.DeletedAt == null && first.Contains(p.ThreadRootId!.Value));

    /// <summary>
    /// Makes <paramref name="wanted"/> the posts after an unpublished first one, before both are saved: those with an id stay
    /// and keep their images unless it names others, the rest are new, and what is left out is deleted.
    /// </summary>
    public async Task<List<Post>> Write(Post first, IReadOnlyList<ThreadPost> wanted, Actor actor, CancellationToken ct)
    {
        if (first.PublishedAt is not null) throw new RuleException(400, "Change the posts of a published thread one by one.");
        if (wanted.Count > 0 && (first.Kind != "post" || first.ReplyToId is not null)) throw new RuleException(400, "A thread starts with a new short post.");
        if (wanted.Count >= MaxPosts) throw new RuleException(400, $"A thread has at most {MaxPosts} posts.");
        var before = await After(first, actor, ct);
        var thread = new List<Post>();
        foreach (var next in wanted)
        {
            var post = next.Id is not { } id ? new Post { AuthorId = first.AuthorId, ActorId = actor.Require() }
                : before.SingleOrDefault(p => p.Id == id && !thread.Contains(p)) ?? throw new RuleException(400, "A post of this thread is gone. Reload it and try again.");
            (post.WorkspaceId, post.SpaceId, post.Audience, post.Status) = (first.WorkspaceId, first.SpaceId, first.Audience, first.Status);
            (post.ThreadRootId, post.ReplyToId, post.ThreadPosition) = (first.Id, (thread.LastOrDefault() ?? first).Id, thread.Count + 1);
            var images = await media.ReplaceAsync(post, next.MediaIds, actor, ct);
            PostContent.Set(post, next.Body, null, images > 0);
            PostContent.MarkAgent(post, actor);
            post.UpdatedAt = time.GetUtcNow();
            await links.Sync(post, images > 0, ct);
            if (next.Id is null) db.Posts.Add(post);
            thread.Add(post);
        }
        foreach (var post in before.Except(thread)) await Clear(post, ct);
        return thread;
    }

    /// <summary>Refuses a post that is changed through the first one of its thread.</summary>
    public static void RequireFirst(Post post)
    {
        if (post is { ThreadPosition: > 0, PublishedAt: null }) throw new RuleException(400, "Change this through the first post of its thread.");
    }

    /// <summary>Deletes a post, before it is saved, and an unpublished one with the rest of its thread.</summary>
    public async Task Delete(Post post, Actor actor, CancellationToken ct)
    {
        RequireFirst(post);
        List<Post> thread = post.PublishedAt is null ? await After(post, actor, ct) : [];
        foreach (var deleted in thread.Prepend(post)) await Clear(deleted, ct);
    }

    private async Task Clear(Post post, CancellationToken ct)
    {
        await articles.Deleting(post, ct);
        (post.DeletedAt, post.Body, post.Title) = (time.GetUtcNow(), "", null);
        await links.Remove(post.Id, ct);
        await db.DraftComments.Where(c => c.PostId == post.Id).ExecuteDeleteAsync(ct);
        await media.DeleteForPostAsync(post, ct);
    }

    /// <summary>The views of unpublished posts, each with the rest of its thread.</summary>
    public async Task<PostDto[]> Views(IReadOnlyList<Post> posts, Actor actor, CancellationToken ct)
    {
        if (posts.Count == 0) return [];
        // An article that was published before has no thread.
        var after = await Unpublished(posts.Where(p => p.PublishedAt is null).Select(p => p.Id).ToList()).OrderBy(p => p.ThreadPosition).ToListAsync(ct);
        var viewed = await views.Views(posts.Concat(after), actor, ct);
        var threads = after.Zip(viewed.Skip(posts.Count)).ToLookup(p => p.First.ThreadRootId!.Value, p => p.Second);
        return viewed.Take(posts.Count).Select(p => p with { Thread = threads.Contains(p.Id) ? threads[p.Id].ToList() : null }).ToArray();
    }
}
