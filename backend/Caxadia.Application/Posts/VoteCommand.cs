using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A person's vote in the poll of a post they can read (<c>PUT /api/posts/{id}/vote</c>), and then the post with the votes so far.
/// The first one counts: another choice is 409, and so is a poll that is over. Nobody is told who voted for what.
/// </summary>
public sealed record VoteCommand(Actor Actor, Guid PostId, int Choice) : IRequest<PostDto>, IWriteRequest;

public sealed class VoteCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, TimeProvider time) : IRequestHandler<VoteCommand, PostDto>
{
    public async Task<PostDto> Handle(VoteCommand command, CancellationToken ct)
    {
        var (actor, id, choice, now) = (command.Actor, command.PostId, command.Choice, time.GetUtcNow());
        ContentAccess.RequireHuman(actor);
        var self = actor.Require();
        var post = await access.ReadPost(actor, id, ct);
        if (post.Status != "published" || post.HiddenAt != null) throw ContentAccess.NotFound();
        if (post.PollOptions is not { } options || choice < 0 || choice >= options.Length) throw new RuleException(400, "Choose one of the poll's options.");
        if (post.PollEndsAt <= now) throw new RuleException(409, "This poll is over.");
        await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "Reactions" ("ProfileId", "PostId", "Kind", "Choice", "CreatedAt") VALUES ({self}, {id}, 'vote', {choice}, {now}) ON CONFLICT DO NOTHING""", ct);
        if (!await db.Reactions.AnyAsync(r => r.ProfileId == self && r.PostId == id && r.Kind == "vote" && r.Choice == choice, ct))
            throw new RuleException(409, "You already voted in this poll.");
        return await views.View(post, actor, ct);
    }
}
