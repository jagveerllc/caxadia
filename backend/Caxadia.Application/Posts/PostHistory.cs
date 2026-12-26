using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A short post's edit history, in the revision rows articles use (Title empty, ImageCount set). A post never
/// edited has none, so publishing writes nothing extra: its first edit records the version readers saw until then (as of
/// its last edit, or its publication) and the new one, and each later edit the new one. The latest
/// <see cref="ArticleRevision.Kept"/> are kept; deleting the post deletes them (<see cref="Articles.ArticleSaves.Deleting"/>).
/// Called by one hook line in post update when the edit changed what readers see (<see cref="PostContent.MarkEdited"/>).
/// </summary>
public sealed class PostHistory(ICaxadiaDbContext db)
{
    /// <param name="before">The body and image count readers saw until now, and when that version was saved.</param>
    public async Task Edited(Post post, Actor actor, (string Body, int Images, DateTimeOffset SavedAt) before, int images, DateTimeOffset now, CancellationToken ct)
    {
        if (post.Kind != "post") return;
        var latest = await db.ArticleRevisions.Where(r => r.PostId == post.Id).MaxAsync(r => (int?)r.Number, ct) ?? 0;
        if (latest == 0)
            db.ArticleRevisions.Add(Version(post, ++latest, before.Body, before.Images, post.ActorId, before.SavedAt));
        var number = latest + 1;
        db.ArticleRevisions.Add(Version(post, number, post.Body, images, actor.Require(), now));
        if (number > ArticleRevision.Kept)
            db.ArticleRevisions.RemoveRange(await db.ArticleRevisions.Where(r => r.PostId == post.Id && r.Number <= number - ArticleRevision.Kept).ToListAsync(ct));
    }

    private static ArticleRevision Version(Post post, int number, string body, int images, string actorId, DateTimeOffset at) => new()
    {
        PostId = post.Id, Number = number, Title = "", Body = body, ImageCount = images, ActorId = actorId, CreatedAt = at, Published = true
    };
}
