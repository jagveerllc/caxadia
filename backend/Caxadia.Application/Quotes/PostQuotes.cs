using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Quotes;

// Quote posts: the rules when one is created and the per-viewer embed and count.
public sealed class PostQuotes(ContentAccess access, Posts.Interactions interactions)
{
    // Called with the quoted post the actor can read, once the author is authorized, in the team of a team-only one too. A
    // quote is a published short post (not a reply) of a published post or article, and a quote of team-only content is
    // team-only as well.
    public async Task Attach(Post post, Post? quoted, CancellationToken ct)
    {
        if (quoted is null) return;
        if (post.ReplyToId is not null) throw new RuleException(400, "A post can reply or quote, not both.");
        if (quoted.Status != "published" || quoted.HiddenAt != null || post.Kind != "post" || post.Status != "published") throw new RuleException(400, "Quotes must be published short posts of published content.");
        if (quoted.Audience == "team") post.Audience = "team";
        await interactions.RequireQuote(quoted, post.AuthorId, ct);   // Who the quoted post lets quote it
        post.QuoteOfId = quoted.Id;
    }

    // The quoted posts of a page that this viewer can read, by id (one query for the page). A quoted post it can't
    // read, whatever the reason (team-only, draft, hidden, deleted, blocked), is left out.
    public async Task<Dictionary<Guid, Post>> Readable(IEnumerable<Post> posts, Actor actor, CancellationToken ct)
    {
        var ids = posts.Where(p => p.QuoteOfId != null).Select(p => p.QuoteOfId!.Value).Distinct().ToList();
        return ids.Count == 0 ? [] : await access.VisiblePosts(actor).Where(q => ids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
    }

    // How many quotes of each post this viewer can read, by post id (one grouped query for the page).
    public async Task<Dictionary<Guid, int>> Counts(IReadOnlyCollection<Guid> postIds, Actor actor, CancellationToken ct)
    {
        var ids = postIds.Distinct().ToList();
        return await access.VisiblePosts(actor).Where(q => q.QuoteOfId != null && ids.Contains(q.QuoteOfId.Value))
            .GroupBy(q => q.QuoteOfId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    // Fills the quote slots of a post's view for this viewer, from Counts and Readable: the quotes it can read, and the
    // quoted post's own view, or null when the viewer can't read it. `embed` is null inside an embed, so nesting stops at
    // one level.
    public static PostDto Fill(PostDto view, Post post, IReadOnlyDictionary<Guid, int> counts, IReadOnlyDictionary<Guid, Post> readable, Func<Post, PostDto>? embed)
    {
        view = view with { QuoteCount = counts.GetValueOrDefault(post.Id) };
        if (post.QuoteOfId is not { } quotedId) return view;
        var quoted = embed is null ? null : readable.GetValueOrDefault(quotedId);
        return view with { Quote = new QuoteDto(quotedId, quoted is null ? null : embed!(quoted)) };
    }
}
