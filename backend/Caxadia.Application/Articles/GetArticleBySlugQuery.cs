using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Articles;

/// <summary>
/// An article by its reader URL (<c>GET /api/articles/by-slug/{handle}/{slug}</c>): the SPA's <c>/a/:handle/:slug</c>,
/// where a private instance's <c>/read/...</c> links land. The same answer as <c>GET /api/posts/{id}</c> for that
/// article, with the same 404 for anything this actor can't read. An old handle of the author finds it too.
/// </summary>
public sealed record GetArticleBySlugQuery(Actor Actor, string Handle, string Slug) : IRequest<PostDetailDto>;

public sealed class GetArticleBySlugQueryHandler(ICaxadiaDbContext db, ContentAccess access, ISender sender) : IRequestHandler<GetArticleBySlugQuery, PostDetailDto>
{
    public async Task<PostDetailDto> Handle(GetArticleBySlugQuery request, CancellationToken ct)
    {
        var slug = request.Slug.ToLowerInvariant();
        if (!ArticleSlugs.IsWellFormed(slug)) throw ContentAccess.NotFound();
        var author = await access.FindPage(request.Actor, request.Handle, ct) ?? throw ContentAccess.NotFound();
        // Only the id: GetPostQuery decides through ContentAccess whether this actor may read it (a draft only by an editor).
        var id = await db.Posts.Where(p => p.AuthorId == author.Id && p.Kind == "article" && p.Slug == slug).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct)
            ?? throw ContentAccess.NotFound();
        return await sender.Send(new GetPostQuery(request.Actor, id), ct);
    }
}
