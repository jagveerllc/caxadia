using System.Security.Cryptography;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Caxadia.Application.Spaces;

/// <summary>
/// Starts a Space (<c>POST /api/spaces</c>), as the person or for a team they manage. The plan of its owner says how many there may
/// be. Whoever starts it is its first moderator.
/// </summary>
public sealed record CreateSpaceCommand(Actor Actor, CreateSpace Space) : IRequest<SpaceDto>, IWriteRequest;

public sealed class CreateSpaceCommandValidator : AbstractValidator<CreateSpaceCommand>
{
    public CreateSpaceCommandValidator()
    {
        RuleFor(x => x.Space.Slug).Must(slug => slug is { Length: >= 3 and <= 40 } && ArticleSlugs.IsWellFormed(slug))
            .WithMessage("An address has 3 to 40 lower-case letters and digits, with single hyphens between them.");
        RuleFor(x => x.Space.Name).Text(1, Space.MaxName, "Name");
        RuleFor(x => x.Space.Description).Text(0, Space.MaxDescription, "Description");
        RuleFor(x => x.Space.Rules).Text(0, Space.MaxRules, "Rules");
        RuleFor(x => x.Space.Access).Must(SpaceAccess.All.Contains).WithMessage($"Access is {string.Join(", ", SpaceAccess.All)}.");
    }
}

public sealed class CreateSpaceCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory profiles, SpaceViews views, TimeProvider time) : IRequestHandler<CreateSpaceCommand, SpaceDto>
{
    public async Task<SpaceDto> Handle(CreateSpaceCommand command, CancellationToken ct)
    {
        var (actor, request) = (command.Actor, command.Space);
        ContentAccess.RequireHuman(actor);
        var self = await db.Authors.AsNoTracking().SingleAsync(a => a.Id == actor.ProfileId, ct);
        var workspaceId = request.WorkspaceId ?? self.WorkspaceId;
        await access.RequireMembership(actor, workspaceId, manage: true, ct);
        await profiles.RequirePublicAsync(self.Id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SpaceLimit.Require(db, workspaceId, time.GetUtcNow(), ct);
        if (await db.Spaces.AnyAsync(s => s.Slug == request.Slug, ct)) throw Taken();
        var space = new Space
        {
            Slug = request.Slug!, Name = Rules.Clean(request.Name!), Description = Rules.Clean(request.Description) ?? "", Rules = Rules.Clean(request.Rules) ?? "",
            Access = request.Access, AllowAgents = request.AllowAgents, WorkspaceId = workspaceId, InviteCode = NewInvite(), CreatedAt = time.GetUtcNow(),
        };
        db.Spaces.Add(space);
        db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, AuthorId = self.Id, Role = SpaceRoles.Moderator });
        db.AddAudit(actor, workspaceId, "space.create", space.Slug);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Spaces_Slug" })
        {
            throw Taken();
        }
        await transaction.CommitAsync(ct);
        return await views.View(space, actor, ct);
    }

    internal static string NewInvite() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private static RuleException Taken() => new(409, "Another Space has this address. Choose a different one.");
}

/// <summary>Changes a Space (<c>PATCH /api/spaces/{slug}</c>). What is left out stays as it is.</summary>
public sealed record UpdateSpaceCommand(Actor Actor, string Slug, UpdateSpace Changes) : IRequest<SpaceDto>, IWriteRequest;

public sealed class UpdateSpaceCommandValidator : AbstractValidator<UpdateSpaceCommand>
{
    public UpdateSpaceCommandValidator()
    {
        RuleFor(x => x.Changes.Name).Text(1, Space.MaxName, "Name").When(x => x.Changes.Name is not null);
        RuleFor(x => x.Changes.Description).Text(0, Space.MaxDescription, "Description");
        RuleFor(x => x.Changes.Rules).Text(0, Space.MaxRules, "Rules");
        RuleFor(x => x.Changes.Access).Must(access => access is null || SpaceAccess.All.Contains(access)).WithMessage($"Access is {string.Join(", ", SpaceAccess.All)}.");
    }
}

public sealed class UpdateSpaceCommandHandler(ICaxadiaDbContext db, ContentAccess access, INotifier notifier, SpaceViews views) : IRequestHandler<UpdateSpaceCommand, SpaceDto>
{
    public async Task<SpaceDto> Handle(UpdateSpaceCommand command, CancellationToken ct)
    {
        var (actor, changes) = (command.Actor, command.Changes);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var space = await access.RequireSpaceManager(actor, command.Slug, ct);
        (space.Name, space.Description, space.Rules) = (Rules.Clean(changes.Name) ?? space.Name, Rules.Clean(changes.Description) ?? space.Description, Rules.Clean(changes.Rules) ?? space.Rules);
        if (changes.Access is { } wanted)
        {
            if (space.Access == SpaceAccess.Open != (wanted == SpaceAccess.Open)) await Readers(space.Id, wanted == SpaceAccess.Open, ct);
            space.Access = wanted;
        }
        if (changes.AllowAgents is { } agents)
        {
            space.AllowAgents = agents;
            if (!agents)
            {
                await db.SpaceMembers.Where(m => m.SpaceId == space.Id && m.Role != SpaceRoles.Removed && db.Authors.Any(a => a.Id == m.AuthorId && a.Kind == ProfileKinds.Agent)).ExecuteDeleteAsync(ct);
                await notifier.ForgetSpaceRequests(space.Id, ct);
            }
        }
        db.AddAudit(actor, space.WorkspaceId, "space.change", space.Slug);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await views.View(space, actor, ct);
    }

    // Closed, everything in it is for its members. Opened, only what nobody has read yet and starts a conversation is for
    // everyone: people wrote the rest for the members.
    private Task Readers(Guid spaceId, bool open, CancellationToken ct) => open
        ? db.Posts.Where(p => p.SpaceId == spaceId && p.PublishedAt == null && p.QuoteOfId == null && (p.ReplyToId == null || p.ThreadPosition > 0)).ExecuteUpdateAsync(s => s.SetProperty(p => p.Audience, "instance"), ct)
        : db.Posts.Where(p => p.SpaceId == spaceId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Audience, "space"), ct);
}

/// <summary>A new link to join (<c>POST /api/spaces/{slug}/invite</c>). The old one stops working.</summary>
public sealed record ResetSpaceInviteCommand(Actor Actor, string Slug) : IRequest<SpaceDto>, IWriteRequest;

public sealed class ResetSpaceInviteCommandHandler(ICaxadiaDbContext db, ContentAccess access, SpaceViews views) : IRequestHandler<ResetSpaceInviteCommand, SpaceDto>
{
    public async Task<SpaceDto> Handle(ResetSpaceInviteCommand command, CancellationToken ct)
    {
        var space = await access.RequireModerator(command.Actor, command.Slug, ct);
        space.InviteCode = CreateSpaceCommandHandler.NewInvite();
        await db.SaveChangesAsync(ct);
        return await views.View(space, command.Actor, ct);
    }
}

/// <summary>
/// Deletes a Space (<c>DELETE /api/spaces/{slug}</c>), or restores it (<c>POST /api/spaces/{slug}/restore</c>) as it was until
/// <c>Retention:DeletedContentDays</c> later, when it is erased with everything in it.
/// </summary>
public sealed record DeleteSpaceCommand(Actor Actor, string Slug, bool Restore = false) : IRequest<SpaceDto>, IWriteRequest;

public sealed class DeleteSpaceCommandHandler(ICaxadiaDbContext db, ContentAccess access, SpaceViews views, TimeProvider time) : IRequestHandler<DeleteSpaceCommand, SpaceDto>
{
    public async Task<SpaceDto> Handle(DeleteSpaceCommand command, CancellationToken ct)
    {
        var (actor, now) = (command.Actor, time.GetUtcNow());
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var space = await access.RequireSpaceManager(actor, command.Slug, ct, deleted: command.Restore);
        if (command.Restore) await SpaceLimit.Require(db, space.WorkspaceId, now, ct);
        space.DeletedAt = command.Restore ? null : now;
        db.AddAudit(actor, space.WorkspaceId, command.Restore ? "space.restore" : "space.delete", space.Slug);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await views.View(space, actor, ct);
    }
}

internal static class SpaceLimit
{
    /// <summary>Whether the workspace may have one more, in a transaction in which nobody else adds one to it.</summary>
    public static async Task Require(ICaxadiaDbContext db, Guid workspaceId, DateTimeOffset now, CancellationToken ct)
    {
        var workspace = await db.Workspaces.FromSql($"""SELECT * FROM "Workspaces" WHERE "Id" = {workspaceId} FOR UPDATE""").AsNoTracking().SingleAsync(ct);
        workspace.PlanAt(now).RequireBelowLimit(EntitlementKeys.Limits.Spaces, await db.Spaces.CountAsync(s => s.WorkspaceId == workspaceId && s.DeletedAt == null, ct),
            "This plan has no room for another Space. Delete one or choose a larger plan.");
    }
}
