using Caxadia.Application.Authorization;
using FluentValidation;
using MediatR;

namespace Caxadia.Application.Articles;

public sealed record ArticlePreviewDto(string Html);

/// <summary>
/// Renders a draft's body with the article renderer, so the editor shows exactly what readers will get
/// (<c>POST /api/articles/preview</c>). Signed-in humans only; nothing is stored.
/// </summary>
public sealed record PreviewArticleQuery(Actor Actor, string? Title, string? Body) : IRequest<ArticlePreviewDto>;

public sealed class PreviewArticleQueryValidator : AbstractValidator<PreviewArticleQuery>
{
    public PreviewArticleQueryValidator()
    {
        RuleFor(x => x.Body).Must(body => (body ?? "").Length <= 50_000).WithMessage("Body must be at most 50000 characters.");
        RuleFor(x => x.Title).Must(title => (title ?? "").Length <= 1_000).WithMessage("Title is too long.");
    }
}

public sealed class PreviewArticleQueryHandler : IRequestHandler<PreviewArticleQuery, ArticlePreviewDto>
{
    public Task<ArticlePreviewDto> Handle(PreviewArticleQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        return Task.FromResult(new ArticlePreviewDto(ArticleRenderer.Html(request.Body ?? "")));
    }
}
