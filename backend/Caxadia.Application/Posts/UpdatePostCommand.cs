using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Replaces a post's or article's content, and optionally its status or (before first publication) its audience
/// (<c>PATCH /api/posts/{id}</c>, MCP <c>update_post</c>). Only someone who may publish as its author can, and for what an
/// agent wrote and a person has to publish, whoever looks after that agent. A body or title
/// left out keeps the current one, so a change of only the policies or the schedule sends neither. An edit
/// of a published short post records its history; <c>publishAt</c> and <c>unschedule</c> schedule a draft. Publishing the first
/// post of a thread publishes all of it.
/// </summary>
public sealed record UpdatePostCommand(Actor Actor, Guid Id, UpdatePost Changes) : IRequest<PostDto>, IWriteRequest;

public sealed class UpdatePostCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, MediaAttachments media, PublishingGates gates, PostHistory history, PostSchedules schedules, PostThreads threads, PostPublication publication, AgentSupervision agents, INotifier notifier, TimeProvider time) : IRequestHandler<UpdatePostCommand, PostDto>
{
    public async Task<PostDto> Handle(UpdatePostCommand command, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        Post post;
        try
        {
            post = await Update(command, ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch when (transaction is not null)
        {
            // Rolling back SQL leaves the proposed edits tracked. A later command in the same
            // scope must not save them. A surrounding transaction manages its own tracked state.
            db.ChangeTracker.Clear();
            throw;
        }
        return post.PublishedAt is null ? (await threads.Views([post], command.Actor, ct))[0] : await views.View(post, command.Actor, ct);
    }

    private async Task<Post> Update(UpdatePostCommand command, CancellationToken ct)
    {
        var (actor, request) = (command.Actor, command.Changes);
        await PostVersion.Lock(db, command.Id, ct);
        var post = await access.ReadPost(actor, command.Id, ct);
        actor.RequireWriteScope(post.Kind, post.Status);                     // Drafts edits a draft and keeps it one
        actor.RequireWriteScope(post.Kind, request.Status ?? post.Status);
        PostContent.CheckStatus(request.Status);
        var author = await access.AuthorizeEditor(actor, post, ct);
        PostThreads.RequireFirst(post);
        PostVersion.Check(post, request.ExpectedUpdatedAt);
        if (request.Unschedule && post.Status == "published")
            throw new RuleException(409, "This is already published.");
        await gates.Author(author, creating: false, request.Status ?? post.Status, request.Audience ?? post.Audience, ct);
        if (request.Audience is { } audience && audience != post.Audience && post.PublishedAt != null) throw new RuleException(400, "Published audiences cannot change; create a new post instead.");
        if (request.Audience is { } newAudience && newAudience != post.Audience)
        {
            // What a person writes in a team's own conversations belongs to that team from the start.
            if (author.Kind == "person" || post.SpaceId is not null || newAudience == "space") throw new RuleException(400, post.Kind == "article" ? PostContent.TeamArticlesOnly : "Who can see a draft can't change. Write a new one instead.");
            post.Audience = newAudience;
        }
        // Removing the outside mention or taking an article down must not remove its approval requirement.
        // PostPublication also checks the proposed content.
        if (post.Status == "published") await agents.Changing(post, actor, ct);
        var before = post.Status;
        if (request.Status is { } status) post.Status = status;
        if (post is { Kind: "post", Status: "draft" } && (before == "published" || (post.ReplyToId ?? post.QuoteOfId) is not null))
            throw new RuleException(400, "A published post, a reply or a quote can't become a draft.");
        if (before == "draft" && post is { Status: "published", Audience: "team" }) await access.RequireTeamVoice(actor, author, post.WorkspaceId, reply: false, ct);
        if (post is { PublishedAt: null, Status: "published", SpaceId: { } spaceId }) await access.RequireSpaceVoice(actor, author, spaceId, ct);
        Interactions.CheckPolicies(request.Replies, request.Quotes, post.ReplyToId is not null);   // Changeable any time
        if (request.Replies is { } replies) post.ReplyPolicy = replies;
        if (request.Quotes is { } quotes) post.QuotePolicy = quotes;
        var (wasPublished, oldBody, oldTitle, lastSaved) = (post.PublishedAt != null, post.Body, post.Title, post.EditedAt ?? post.PublishedAt ?? post.CreatedAt);
        var oldMedia = request.MediaIds is null ? null
            : await db.MediaObjects.Where(m => m.PostId == post.Id && !m.OfLink && m.DeletedAt == null).OrderBy(m => m.Position).Select(m => m.Id).ToListAsync(ct);
        var imageCount = await media.ReplaceAsync(post, request.MediaIds, actor, ct);
        PostContent.Set(post, request.Body ?? post.Body, request.Title ?? post.Title, imageCount > 0);   // Left out, they stay
        var now = time.GetUtcNow();
        if (PostContent.MarkEdited(post, wasPublished, oldBody, oldTitle, oldMedia is not null && !oldMedia.SequenceEqual(request.MediaIds!), now))
            await history.Edited(post, actor, (oldBody, oldMedia?.Count ?? imageCount, lastSaved), imageCount, now, ct);
        var moved = PostQuestion.Set(post, request.Poll, request.Event, now);
        if (moved) post.EditedAt = now;
        PostContent.MarkAgent(post, actor);
        var thread = request.Thread is { } wanted ? await threads.Write(post, wanted, actor, ct) : post.PublishedAt is null ? await threads.After(post, actor, ct) : [];
        post.UpdatedAt = PostVersion.Next(post, now);
        await schedules.Apply(post, author, actor, request.PublishAt, request.Unschedule, ct);
        var approved = before is "waiting" or "declined" && post.Status == "published" && !actor.IsAgent;
        var answers = approved ? await publication.StillAnswers(post, author, ct) : null;   // Everyone else publishes an answer as they write it
        await publication.Saving(post, author, answers, before, imageCount > 0, thread, actor, ct);
        if (before != "published" && post.Status == "published") await db.DraftComments.Where(c => c.PostId == post.Id).ExecuteDeleteAsync(ct);
        if (approved)
        {
            foreach (var published in thread.Prepend(post)) (published.ApprovedById, published.DeclineReason) = (actor.Require(), null);
            await notifier.NotifyDecision(post, actor, "approved", ct);
        }
        if (moved) await notifier.NotifyEventChanged(post, actor, ct);
        db.AddAudit(actor, post.WorkspaceId, approved ? "post.approve" : "post.edit", post.Id.ToString());
        await db.SaveChangesAsync(ct);
        return post;
    }
}
