using Caxadia.Application.Abstractions;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Articles;

/// <summary>
/// What every article save does, called by one hook line in post create and update and by revision
/// restore, after their own checks and before saving:
/// <list type="bullet">
/// <item>A save that leaves the article published needs the workspace's <c>long_form</c> entitlement (402
/// <c>feature-not-included</c> otherwise); drafts and unpublishing never do.</item>
/// <item>The first publish fixes the slug.</item>
/// <item>A new article, or a save that changes the title or body, records a revision (the latest 200 are kept); a
/// publish without a content change marks the latest revision published.</item>
/// </list>
/// Short posts are left alone. Nothing is written when the entitlement check fails.
/// </summary>
public sealed class ArticleSaves(ICaxadiaDbContext db, ArticleSlugs slugs, TimeProvider time)
{
    public async Task Saving(Post post, Actor actor, CancellationToken ct)
    {
        if (post.Kind != "article") return;
        // The values as loaded, before this request changed them; an article being created isn't tracked yet.
        var entry = db.ChangeTracker.Entries<Post>().FirstOrDefault(e => ReferenceEquals(e.Entity, post));
        var created = entry is null || entry.State == EntityState.Added;
        var changed = created ||
            entry!.OriginalValues.GetValue<string?>(nameof(Post.Title)) != post.Title ||
            entry.OriginalValues.GetValue<string>(nameof(Post.Body)) != post.Body;

        if (post.Status == "published")
        {
            var workspace = await db.Workspaces.SingleAsync(w => w.Id == post.WorkspaceId, ct);
            workspace.PlanAt(time.GetUtcNow()).Require(EntitlementKeys.Features.LongForm);
            post.Slug ??= await slugs.Next(post.AuthorId, post.Title, ct);
        }

        if (changed)
            await Record(post, actor, created, ct);
        else if (post.Status == "published")
            await MarkLatestPublished(post, actor, ct);
    }

    /// <summary>
    /// Deleting an article clears its title and body, so its history goes too (the slug stays reserved, so the old reader
    /// URL never names another article), and so does its schedule. A short post's edit history goes the same
    /// way. One hook line in post delete.
    /// </summary>
    public async Task Deleting(Post post, CancellationToken ct)
    {
        db.ArticleRevisions.RemoveRange(await db.ArticleRevisions.Where(r => r.PostId == post.Id).ToListAsync(ct));
        PostSchedules.Clear(post);
    }

    private async Task Record(Post post, Actor actor, bool created, CancellationToken ct)
    {
        var latest = created ? 0 : await db.ArticleRevisions.Where(r => r.PostId == post.Id).MaxAsync(r => (int?)r.Number, ct) ?? 0;
        var number = latest + 1;
        var revision = new ArticleRevision
        {
            PostId = post.Id, Number = number, Title = post.Title ?? "", Body = post.Body, ActorId = actor.Require(),
            CreatedAt = time.GetUtcNow(), Published = post.Status == "published"
        };
        // A new article's first revision goes in through the post, so it is inserted with it and never alone when a
        // later check refuses the save before the post is added. A saved post is already tracked: add it directly.
        if (created) post.Revisions.Add(revision);
        else db.ArticleRevisions.Add(revision);
        if (number > ArticleRevision.Kept)
            db.ArticleRevisions.RemoveRange(await db.ArticleRevisions.Where(r => r.PostId == post.Id && r.Number <= number - ArticleRevision.Kept).ToListAsync(ct));
    }

    private async Task MarkLatestPublished(Post post, Actor actor, CancellationToken ct)
    {
        var latest = await db.ArticleRevisions.Where(r => r.PostId == post.Id).OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
        if (latest is null) await Record(post, actor, false, ct);
        else latest.Published = true;
    }
}
