using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Profiles;
using FluentValidation;
using MediatR;

namespace Caxadia.Application.Posts;

/// <summary>
/// A page of the profiles that liked or reposted a readable post or are coming to its event, newest first (<c>GET /api/posts/{id}/likes|reposts|coming</c>):
/// <c>Limit</c> (default 30, at most 100) after the previous page's <c>Cursor</c>. Only profiles this viewer can see
/// are listed, so the post's count can be higher. Bookmarks and votes are private: nobody can list them.
/// </summary>
public sealed record ListReactionsQuery(Actor Actor, Guid PostId, string Kind, string? Cursor = null, int Limit = 30) : IRequest<ProfilePageDto>;

public sealed class ListReactionsQueryValidator : AbstractValidator<ListReactionsQuery>
{
    public ListReactionsQueryValidator()
    {
        RuleFor(x => x.Kind).Must(kind => kind is "like" or "repost" or "coming").WithMessage("Choose like, repost or coming.");
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
    }
}

public sealed class ListReactionsQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfilePages pages) : IRequestHandler<ListReactionsQuery, ProfilePageDto>
{
    public async Task<ProfilePageDto> Handle(ListReactionsQuery request, CancellationToken ct)
    {
        await access.ReadPost(request.Actor, request.PostId, ct, moderating: true);
        var entries = db.Reactions.Where(r => r.PostId == request.PostId && r.Kind == request.Kind).Select(r => new ProfilePages.Entry { ProfileId = r.ProfileId, At = r.CreatedAt });
        return await pages.Page(entries, access.VisibleProfiles(request.Actor), request.Cursor, request.Limit, request.Actor, ct);
    }
}
