using System.Text.Json;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Media;
using Caxadia.Application.Quotes;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Caxadia.Application.Posts;

/// <summary>
/// Creates a short post, alone or with the rest of its thread, or an article, published or a draft, as a profile the actor may
/// publish as (<c>POST /api/posts</c>, MCP <c>create_post</c>). Replies take their parent's audience. A team-only post belongs to its
/// team, whether the team's profile, one of its agents or one of its people under their own name wrote it
/// (<see cref="ContentAccess.RequireTeamVoice"/>). Whoever is in a Space writes there under their own name
/// (<see cref="ContentAccess.RequireSpaceVoice"/>), and the Space says who reads it. A UUID idempotency key replays the first result for the same request (409 for a
/// different one), including when two retries race.
/// </summary>
public sealed record CreatePostCommand(Actor Actor, CreatePost Post, string? IdempotencyKey) : IRequest<PostDto>, IWriteRequest;

public sealed class CreatePostCommandHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, PostQuotes quotes, MediaAttachments media, PublishingGates gates, Interactions interactions, PostSchedules schedules, PostThreads threads, PostPublication publication, TimeProvider time) : IRequestHandler<CreatePostCommand, PostDto>
{
    public async Task<PostDto> Handle(CreatePostCommand command, CancellationToken ct)
    {
        var (actor, request, key) = (command.Actor, command.Post, command.IdempotencyKey);
        actor.RequireWriteScope(request.Kind, request.Status);   // The drafts scope only creates drafts
        if (key is not null)
        {
            if (!Guid.TryParse(key, out var requestId)) throw new RuleException(400, "Idempotency-Key must be a UUID.");
            key = requestId.ToString("D");
        }
        // The request hash covers the CreatePost body only (never the actor or key), as stored before the handler migration.
        var hash = Hashing.Sha256(JsonSerializer.Serialize(request));
        if (key is not null)
        {
            var existing = await db.Posts.SingleOrDefaultAsync(p => p.ActorId == actor.ProfileId && p.IdempotencyKey == key, ct);
            if (existing is not null)
            {
                return await Replay(actor, existing, hash, ct);
            }
        }
        Interactions.CheckPolicies(request.Replies, request.Quotes, request.ReplyToId is not null);
        PostContent.CheckStatus(request.Status);
        var author = await access.AuthorizeAuthor(actor, request.AuthorId, ct);
        var parent = request.ReplyToId is { } parentId ? await access.ReadPost(actor, parentId, ct) : null;
        var quoted = request.QuoteOfId is { } quotedId ? await access.ReadPost(actor, quotedId, ct) : null;
        var team = Team(request, author, parent ?? quoted);
        if (team is { } teamId)
        {
            await access.RequireTeamVoice(actor, author, teamId, parent is not null, ct);
            if (request.Kind == "article" && author.Kind == "person") throw new RuleException(400, PostContent.TeamArticlesOnly);
        }
        var space = Space(request, parent, quoted) is { } spaceId ? await access.RequireSpaceVoice(actor, author, spaceId, ct) : null;
        var audience = space is null ? request.Audience : (parent?.Audience ?? quoted?.Audience) == "space" || space.Access != SpaceAccess.Open ? "space" : "instance";
        var post = new Post { AuthorId = author.Id, ActorId = actor.Require(), WorkspaceId = team ?? author.WorkspaceId, SpaceId = space?.Id, Kind = request.Kind, Audience = audience, Status = request.Status, ReplyToId = request.ReplyToId, IdempotencyKey = key, RequestHash = hash };
        PostContent.MarkAgent(post, actor);   // A team post an agent wrote says so
        (post.ReplyPolicy, post.QuotePolicy) = (request.Replies ?? "anyone", request.Quotes ?? "anyone");
        var imageCount = await media.AttachAsync(post, request.MediaIds, actor, ct);
        PostContent.Set(post, request.Body, request.Title, imageCount > 0);
        if (parent is not null)
        {
            if (parent.Status != "published" || parent.HiddenAt != null || post.Kind != "post" || post.Status != "published") throw new RuleException(400, "Replies must be published short posts on published content.");
            if (actor.ConnectorWorkspaceId != null && post.Audience != parent.Audience)
                throw new RuleException(400, "Choose the same audience as the conversation.");
            post.Audience = parent.Audience;
            await interactions.RequireReply(await interactions.Root(parent, ct), author, actor, ct);   // The conversation's policy
            post.ThreadRootId = parent.ThreadRootId ?? parent.Id;
        }
        await schedules.Apply(post, author, actor, request.PublishAt, false, ct);
        await quotes.Attach(post, quoted, ct);
        PostQuestion.Set(post, request.Poll, request.Event, time.GetUtcNow());
        var thread = await threads.Write(post, request.Thread ?? [], actor, ct);
        await gates.Author(author, creating: true, post.Status, post.Audience, ct);   // After every access check (author, parent, quote)
        // The agent quota is reserved under a row lock until this post and its side effects have committed.
        await using var transaction = actor.IsAgent && post.Status == "published" && db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        await publication.Saving(post, author, parent ?? quoted, before: null, imageCount > 0, thread, actor, ct);
        db.Posts.Add(post);
        db.AddAudit(actor, post.WorkspaceId, "post.create", post.Id.ToString());
        try
        {
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (key is not null && error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Posts_ActorId_IdempotencyKey" })
        {
            if (transaction != null) await transaction.RollbackAsync(ct);
            // The competing insert committed while we were writing. SaveChanges rolled back
            // this request's post, audit and notifications together; replay the committed result.
            foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToArray())
                entry.State = EntityState.Detached;
            var committed = await db.Posts.SingleAsync(p => p.ActorId == actor.ProfileId && p.IdempotencyKey == key, ct);
            return await Replay(actor, committed, hash, ct);
        }
        return await View(post, actor, ct);
    }

    // The workspace of the team a team-only post is in: that of the team-only post it answers or quotes, or the one chosen
    // for a conversation's first post (by default its author's own). Null for a post to the instance.
    private static Guid? Team(CreatePost request, Author author, Post? joined)
    {
        Guid? team = joined is { Audience: "team" } ? joined.WorkspaceId
            : request.Audience == "team" && request.ReplyToId is null ? request.TeamId ?? author.WorkspaceId : null;
        if (request.TeamId is { } chosen && chosen != team) throw new RuleException(400, "Choose a team only for a team-only post in that team.");
        return team;
    }

    // The Space a post is in: that of the post it answers, or of one it quotes that not everyone reads, or the one chosen.
    private static Guid? Space(CreatePost request, Post? parent, Post? quoted)
    {
        var space = parent is not null ? parent.SpaceId : quoted is { Audience: "space" } ? quoted.SpaceId : request.SpaceId;
        if (request.SpaceId is { } chosen && chosen != space) throw new RuleException(400, "This belongs where the post it answers or quotes is.");
        if (space is not null && (request.Audience == "team" || quoted is { Audience: "team" })) throw new RuleException(400, "Choose a team or a Space, not both.");
        return space;
    }

    private async Task<PostDto> Replay(Actor actor, Post post, string requestHash, CancellationToken ct)
    {
        if (post.RequestHash != requestHash) throw new RuleException(409, "This idempotency key was used for a different request.");
        if (actor.ConnectorWorkspaceId is { } selected &&
            (post.WorkspaceId != selected || post.HiddenAt != null || !actor.IsWorkspaceKey && post.Status != (post.Kind == "article" ? "draft" : "published")))
            throw new RuleException(409, "The original post is no longer available in this state.");
        return await View(await access.ReadPost(actor, post.Id, ct), actor, ct);
    }

    // A draft or something that waits comes with its thread, as in the lists of both.
    private async Task<PostDto> View(Post post, Actor actor, CancellationToken ct) =>
        post.PublishedAt is null ? (await threads.Views([post], actor, ct))[0] : await views.View(post, actor, ct);
}
