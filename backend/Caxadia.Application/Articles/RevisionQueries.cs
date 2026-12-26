using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Mentions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Posts;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Articles;

/// <summary>
/// A revision in the list: who saved it (null when that profile isn't visible to you, and on a short post for anyone but
/// its editors) and whether it went live. A short post's versions also carry their <c>Body</c> and
/// <c>ImageCount</c> (an article's body is in its detail).
/// </summary>
public sealed record RevisionDto(int Number, string Title, ProfileDto? Actor, DateTimeOffset CreatedAt, bool Published)
{
    public string? Body { get; init; }                                       // Short posts
    public int? ImageCount { get; init; }                                    // Short posts
}
// Html: an article version rendered (null for a short post's, whose body is plain text).
public sealed record RevisionDetailDto(int Number, string Title, string Body, string? Html, ProfileDto? Actor, DateTimeOffset CreatedAt, bool Published)
{
    public int? ImageCount { get; init; }                                    // Short posts
}
public sealed record RevisionListDto(IReadOnlyList<RevisionDto> Items);

/// <summary>Loads an article only for someone who may edit it; anyone else (and any other post) gets the same 404.</summary>
public sealed class RevisionAccess(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles)
{
    public async Task<Post> EditableArticle(Actor actor, Guid id, CancellationToken ct)
    {
        actor.Require();
        var post = await access.ReadPost(actor, id, ct);
        if (post.Kind != "article" || !await access.CanEditPost(actor, post, ct)) throw ContentAccess.NotFound();
        return post;
    }

    /// <summary>
    /// A post whose history the actor may read, and whether they may edit it. An article's is its editors'
    /// (above); a short post's is everyone's who can read the post (what "Edited" opens), anonymous readers of a public
    /// instance included, but only its editors are told who saved each version.
    /// </summary>
    public async Task<(Post Post, bool Editor)> History(Actor actor, Guid id, CancellationToken ct)
    {
        var post = await access.ReadPost(actor, id, ct);
        var editor = actor.ProfileId is not null && await access.CanEditPost(actor, post, ct);
        if (post.Kind == "article" && !editor)
        {
            actor.Require();
            throw ContentAccess.NotFound();
        }
        return (post, editor);
    }

    public async Task<ArticleRevision> Revision(Guid postId, int number, CancellationToken ct) =>
        await db.ArticleRevisions.SingleOrDefaultAsync(r => r.PostId == postId && r.Number == number, ct) ?? throw ContentAccess.NotFound();

    public async Task<Dictionary<string, ProfileDto>> Actors(Actor actor, IEnumerable<string> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToList();
        var visible = await access.VisibleProfiles(actor).Where(p => wanted.Contains(p.Id)).ToListAsync(ct);
        return (await profiles.Views(visible, actor, ct)).ToDictionary(p => p.Id);
    }
}

/// <summary>
/// A post's kept revisions, newest first (<c>GET /api/posts/{id}/revisions</c>): an article's for its editors only, a
/// short post's edit history for everyone who can read it, with each version's body.
/// </summary>
public sealed record ListRevisionsQuery(Actor Actor, Guid PostId) : IRequest<RevisionListDto>;

public sealed class ListRevisionsQueryHandler(ICaxadiaDbContext db, RevisionAccess revisions) : IRequestHandler<ListRevisionsQuery, RevisionListDto>
{
    public async Task<RevisionListDto> Handle(ListRevisionsQuery request, CancellationToken ct)
    {
        var (post, editor) = await revisions.History(request.Actor, request.PostId, ct);
        var article = post.Kind == "article";
        var rows = await db.ArticleRevisions.Where(r => r.PostId == post.Id).OrderByDescending(r => r.Number)
            .Select(r => new { r.Number, r.Title, r.ActorId, r.CreatedAt, r.Published, Body = article ? null : r.Body, r.ImageCount }).ToListAsync(ct);
        var actors = editor ? await revisions.Actors(request.Actor, rows.Select(r => r.ActorId), ct) : [];
        return new(rows.Select(r => new RevisionDto(r.Number, r.Title, actors.GetValueOrDefault(r.ActorId), r.CreatedAt, r.Published)
            { Body = r.Body, ImageCount = article ? null : r.ImageCount }).ToList());
    }
}

/// <summary>
/// One revision (<c>GET /api/posts/{id}/revisions/{n}</c>): an article's with its body rendered, for its editors only; a
/// short post's with its plain body, for everyone who can read it.
/// </summary>
public sealed record GetRevisionQuery(Actor Actor, Guid PostId, int Number) : IRequest<RevisionDetailDto>;

public sealed class GetRevisionQueryHandler(RevisionAccess revisions) : IRequestHandler<GetRevisionQuery, RevisionDetailDto>
{
    public async Task<RevisionDetailDto> Handle(GetRevisionQuery request, CancellationToken ct)
    {
        var (post, editor) = await revisions.History(request.Actor, request.PostId, ct);
        var revision = await revisions.Revision(post.Id, request.Number, ct);
        var actors = editor ? await revisions.Actors(request.Actor, [revision.ActorId], ct) : [];
        var article = post.Kind == "article";
        return new(revision.Number, revision.Title, revision.Body, article ? ArticleRenderer.Html(revision.Body) : null, actors.GetValueOrDefault(revision.ActorId),
            revision.CreatedAt, revision.Published) { ImageCount = article ? null : revision.ImageCount };
    }
}

/// <summary>
/// Puts a revision's title and body back (<c>POST /api/posts/{id}/revisions/{n}/restore</c>). It is an edit by an
/// editor (an agent needs the <c>article</c> scope, as <c>CanEditPost</c> checks), records a new revision when the content changes, and is live at once when the article is
/// published, which needs the <c>long_form</c> entitlement. The status and audience stay as they are.
/// </summary>
public sealed record RestoreRevisionCommand(Actor Actor, Guid PostId, int Number, DateTimeOffset? ExpectedUpdatedAt = null) : IRequest<PostDto>, IWriteRequest;

public sealed class RestoreRevisionCommandHandler(ICaxadiaDbContext db, RevisionAccess revisions, ArticleSaves saves, PostMentions mentions, Tags.PostTags tags, PostViews views, PublishingGates gates, AgentSupervision agents, TimeProvider time)
    : IRequestHandler<RestoreRevisionCommand, PostDto>
{
    public async Task<PostDto> Handle(RestoreRevisionCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await PostVersion.Lock(db, command.PostId, ct);
        var post = await revisions.EditableArticle(actor, command.PostId, ct);
        actor.RequireWriteScope(post.Kind, post.Status);
        PostVersion.Check(post, command.ExpectedUpdatedAt);
        var revision = await revisions.Revision(post.Id, command.Number, ct);
        // A restore of a published team article is live at once, so it needs team_publishing.
        await gates.Author(await db.Authors.SingleAsync(p => p.Id == post.AuthorId, ct), creating: false, post.Status, post.Audience, ct);
        if (post.Status == "published") await agents.Changing(post, actor, ct);
        var (oldBody, oldTitle) = (post.Body, post.Title);
        post.Title = revision.Title;
        post.Body = revision.Body;
        var now = time.GetUtcNow();
        Posts.PostContent.MarkEdited(post, post.PublishedAt != null, oldBody, oldTitle, mediaChanged: false, now);
        Posts.PostContent.MarkAgent(post, actor);
        post.UpdatedAt = PostVersion.Next(post, now);
        if (post.Status == "published") await agents.Changing(post, actor, ct);
        await saves.Saving(post, actor, ct);
        await mentions.Sync(post, actor, ct);   // A restore is an edit, so mentions follow the restored body
        await tags.Sync(post, ct);              // And so do tags
        db.AddAudit(actor, post.WorkspaceId, "article.restore", $"{post.Id}:{revision.Number}");
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return await views.View(post, actor, ct);
    }
}
