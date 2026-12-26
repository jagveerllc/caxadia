using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Mentions;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Comments on a team's draft (<c>POST /api/posts/{id}/comments</c>). Whoever wrote the draft hears about it, those who
/// commented before and those whose handle is in the comment, while they can edit the draft.
/// </summary>
public sealed record AddDraftCommentCommand(Actor Actor, Guid PostId, string? Body) : IRequest<DraftCommentDto>, IWriteRequest;

public sealed class AddDraftCommentCommandHandler(ICaxadiaDbContext db, ContentAccess access, DraftComments comments, ProfileViews profiles, INotifier notifier, TimeProvider time)
    : IRequestHandler<AddDraftCommentCommand, DraftCommentDto>
{
    public async Task<DraftCommentDto> Handle(AddDraftCommentCommand command, CancellationToken ct)
    {
        var self = command.Actor.Require();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PostVersion.Lock(db, command.PostId, ct);                      // Publishing it deletes its comments
        var (post, author) = await comments.Draft(command.Actor, command.PostId, ct);
        var comment = new DraftComment { PostId = post.Id, AuthorId = self, Body = Rules.Text(command.Body, 1, DraftComment.MaxCharacters, "Comment"), CreatedAt = time.GetUtcNow() };
        var (handles, before) = (PostMentions.Handles(comment.Body), db.DraftComments.Where(c => c.PostId == post.Id).Select(c => c.AuthorId));
        var told = await access.DraftEditors(post, author).Where(p => p.Id != self && (p.Id == post.ActorId || before.Contains(p.Id) || p.Handle != null && handles.Contains(p.Handle))).Select(p => p.Id).ToListAsync(ct);
        await notifier.NotifyComment(post, told, command.Actor, ct);
        db.DraftComments.Add(comment);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == self, ct);
        return new(comment.Id, profile is null ? ProfileViews.Unknown(self, ProfileKinds.Person) : await profiles.View(profile, command.Actor, ct), comment.Body, comment.CreatedAt, CanDelete: true);
    }
}
