using Caxadia.Application.Abstractions;
using Caxadia.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Articles;

/// <summary>
/// The article fields of a post view, added by one hook line in <c>PostViews</c>:
/// <c>PublishedAt</c> and, while it is published to the whole instance, the absolute <c>ReadUrl</c>;
/// for articles the <c>Excerpt</c>, the <c>Slug</c> once published and <c>RevisionCount</c> for editors (0 for everyone else);
/// any scheduled draft's <c>PublishAt</c> and a failed schedule's <c>ScheduleProblem</c>, for editors only.
/// <c>Html</c> is added only where one article is shown in full (<see cref="WithHtml"/>).
/// </summary>
public sealed class ArticleViews(ICaxadiaDbContext db, Site site)
{
    /// <summary>Revision counts of the articles a viewer may edit, by post id (one grouped query for a page).</summary>
    public async Task<Dictionary<Guid, int>> RevisionCounts(IReadOnlyCollection<Guid> editableArticleIds, CancellationToken ct)
    {
        var ids = editableArticleIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.ArticleRevisions.Where(r => ids.Contains(r.PostId))
            .GroupBy(r => r.PostId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
    }

    /// <summary>The article fields, with <paramref name="revisionCounts"/> from <see cref="RevisionCounts"/>.</summary>
    public PostDto Extend(PostDto view, Domain.Post post, IReadOnlyDictionary<Guid, int> revisionCounts)
    {
        var page = post.Kind == "article" ? post.Slug : post.Id.ToString("D");
        view = view with
        {
            PublishedAt = post.PublishedAt,
            ReadUrl = page is not null && post.Status == "published" && post.Audience == "instance" && view.Author.Handle is { } handle ? site.Url(Site.ReadPath(handle, page)) : null,
        };
        if (view.CanEdit) view = view with { PublishAt = post.PublishAt, ScheduleProblem = post.ScheduleProblem };
        if (post.Kind != "article") return view;
        return view with
        {
            Excerpt = ArticleRenderer.Excerpt(post.Body),
            Slug = post.Slug,
            RevisionCount = view.CanEdit ? revisionCounts.GetValueOrDefault(post.Id) : 0
        };
    }

    /// <summary>
    /// The rendered body, for the detail of one article (in-app reading, by-slug and MCP <c>read_post</c>), with the
    /// mentions this viewer may see linked.
    /// </summary>
    public static PostDto WithHtml(PostDto view) => view.Kind == "article" ? view with { Html = ArticleRenderer.Html(view.Body, view.Mentions) } : view;
}
