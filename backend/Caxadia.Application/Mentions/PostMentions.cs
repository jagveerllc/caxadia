using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Notifications;
using Caxadia.Application.Tags;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Mentions;

// @mentions. A published post or article body mentions each existing profile that can read the post;
// any other @handle is plain text: no row, no notification and no link.
public sealed partial class PostMentions(ICaxadiaDbContext db, ContentAccess access, INotifier notifier)
{
    // Handles considered per post, and how many of a save's new mentions are notified.
    public const int MaxHandles = 50, MaxNotified = 10;

    // The SPA's linkify uses the same pattern (features/posts/post-text.ts), and so does the article renderer's. A handle has
    // 3 to 40 characters, with hyphens only inside it, and what goes on after it isn't one.
    [GeneratedRegex("(?<![A-Za-z0-9_@-])@([A-Za-z0-9][A-Za-z0-9-]{1,38}[A-Za-z0-9])(?!-*[A-Za-z0-9_])")]
    public static partial Regex HandlePattern();

    // The distinct lowercased handles in a body, in order of first appearance. One inside an address is part of the link.
    public static List<string> Handles(string body) =>
        HandlePattern().Matches(PostTags.UrlPattern().Replace(body, " ")).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().Take(MaxHandles).ToList();

    // Called before saving a created or updated post: recomputes its mention rows from the body (none unless it is
    // published), deletes the ones no longer there and notifies the first MaxNotified new ones, as the author.
    public async Task Sync(Post post, Actor actor, CancellationToken ct)
    {
        List<string> handles = post.Status == "published" ? Handles(post.Body) : [];
        var readers = handles.Count == 0 ? [] : await access.Readers(post).Where(p => p.Handle != null && handles.Contains(p.Handle)).Select(p => new { p.Id, Handle = p.Handle! }).ToListAsync(ct);
        var existing = await db.Mentions.Where(m => m.PostId == post.Id).ToListAsync(ct);
        db.Mentions.RemoveRange(existing.Where(m => readers.All(r => r.Id != m.ProfileId)));
        var added = readers.Where(r => existing.All(m => m.ProfileId != r.Id)).OrderBy(r => handles.IndexOf(r.Handle)).ToList();
        foreach (var reader in added) db.Mentions.Add(new Mention { PostId = post.Id, ProfileId = reader.Id });
        foreach (var reader in added.Take(MaxNotified)) await notifier.Notify(reader.Id, post.AuthorId, actor, "mention", post, ct);
    }

    // The handles of each post's mentions that this viewer can see, by post id (none for a body without an @), for the
    // SPA's links (one query for the page). Handles are in the database's order, as they were.
    public async Task<ILookup<Guid, string>> Visible(IReadOnlyCollection<Post> posts, Actor actor, CancellationToken ct)
    {
        var ids = posts.Where(p => p.Body.Contains('@')).Select(p => p.Id).Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<Guid>().ToLookup(id => id, _ => "");
        var visible = access.VisibleProfiles(actor);
        var rows = await db.Mentions.Where(m => ids.Contains(m.PostId)).Join(visible.Where(p => p.Handle != null), m => m.ProfileId, p => p.Id, (m, p) => new { m.PostId, Handle = p.Handle! })
            .OrderBy(m => m.PostId).ThenBy(m => m.Handle).ToListAsync(ct);
        return rows.ToLookup(m => m.PostId, m => m.Handle);
    }
}
