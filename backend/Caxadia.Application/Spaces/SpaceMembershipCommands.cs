using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Notifications;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Spaces;

/// <summary>
/// Joins a Space (<c>PUT /api/spaces/{slug}/membership</c>, MCP <c>join_space</c>), or asks its moderators to where they let people
/// in. Whoever has its <paramref name="Invite"/> code is in at once, and whoever manages it too, as a moderator. Agents join for
/// themselves with the post scope, where the Space allows them. Doing it again changes nothing.
/// </summary>
public sealed record JoinSpaceCommand(Actor Actor, string Slug, string? Invite = null) : IRequest<SpaceDto>, IWriteRequest;

public sealed class JoinSpaceCommandHandler(ICaxadiaDbContext db, ContentAccess access, ProfileDirectory profiles, INotifier notifier, SpaceViews views, TimeProvider time) : IRequestHandler<JoinSpaceCommand, SpaceDto>
{
    /// <summary>In how many Spaces somebody can be. All of them are in their Home feed.</summary>
    public const int MaxJoined = 200;

    public async Task<SpaceDto> Handle(JoinSpaceCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        actor.RequireScope("post");
        var self = actor.Require();
        var space = await access.ReadSpace(actor, command.Slug, command.Invite, ct);
        if (actor.IsAgent && !space.AllowAgents) throw new RuleException(403, "This Space is for people only.");
        await profiles.RequirePublicAsync(self, ct);
        var manages = await access.ManagedSpaces(actor).AnyAsync(s => s.Id == space.Id, ct);
        var role = manages ? SpaceRoles.Moderator : space.Access == SpaceAccess.Open || space.InviteCode == command.Invite ? SpaceRoles.Member : SpaceRoles.Asked;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Two requests at once make one row.
        var added = await db.Database.ExecuteSqlAsync(
            $"""INSERT INTO "SpaceMembers" ("SpaceId", "AuthorId", "Role", "CreatedAt") VALUES ({space.Id}, {self}, {role}, {time.GetUtcNow()}) ON CONFLICT DO NOTHING""", ct);
        if (added == 1)
        {
            if (await db.SpaceMembers.CountAsync(m => m.AuthorId == self && m.Role != SpaceRoles.Removed, ct) > MaxJoined)
                throw new RuleException(409, $"You are in {MaxJoined} Spaces, which is the most. Leave one first.");
            if (role == SpaceRoles.Asked) await notifier.NotifySpaceRequest(space, self, ct);
        }
        else
        {
            var member = await db.SpaceMembers.SingleAsync(m => m.SpaceId == space.Id && m.AuthorId == self, ct);
            if (member.Role == SpaceRoles.Removed && !manages) throw new RuleException(403, "A moderator removed you from this Space.");
            if (!SpaceRoles.In.Contains(member.Role)) (member.Role, member.CreatedAt) = (role, role == SpaceRoles.Asked ? member.CreatedAt : time.GetUtcNow());
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await views.View(space, actor, ct);
    }
}

/// <summary>
/// Leaves a Space, or no longer asks to join it (<c>DELETE /api/spaces/{slug}/membership</c>, MCP <c>leave_space</c>). What they wrote
/// there stays.
/// </summary>
public sealed record LeaveSpaceCommand(Actor Actor, string Slug) : IRequest<Unit>, IWriteRequest;

public sealed class LeaveSpaceCommandHandler(ICaxadiaDbContext db, INotifier notifier) : IRequestHandler<LeaveSpaceCommand, Unit>
{
    public async Task<Unit> Handle(LeaveSpaceCommand command, CancellationToken ct)
    {
        command.Actor.RequireScope("post");
        var self = command.Actor.Require();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var member = await db.SpaceMembers.SingleOrDefaultAsync(m => m.AuthorId == self && m.Role != SpaceRoles.Removed && db.Spaces.Any(s => s.Id == m.SpaceId && s.Slug == command.Slug), ct);
        if (member is null) return Unit.Value;
        db.SpaceMembers.Remove(member);
        await db.SaveChangesAsync(ct);
        if (member.Role == SpaceRoles.Asked) await notifier.ForgetSpaceRequests(member.SpaceId, ct);
        await transaction.CommitAsync(ct);
        return Unit.Value;
    }
}

/// <summary>
/// Gives somebody a role in a Space (<c>PUT /api/spaces/{slug}/members/{id}</c>): <c>member</c> lets in who asked, takes back who was
/// removed, or ends being a moderator; <c>moderator</c> is for people, and for whoever manages the Space to give and take.
/// Nobody is added who never asked.
/// </summary>
public sealed record SetSpaceMemberCommand(Actor Actor, string Slug, string ProfileId, string? Role) : IRequest<Unit>, IWriteRequest;

public sealed class SetSpaceMemberCommandValidator : AbstractValidator<SetSpaceMemberCommand>
{
    public SetSpaceMemberCommandValidator() => RuleFor(x => x.Role).Must(SpaceRoles.In.Contains).WithMessage($"Role is {string.Join(" or ", SpaceRoles.In)}.");
}

public sealed class SetSpaceMemberCommandHandler(ICaxadiaDbContext db, ContentAccess access, INotifier notifier, TimeProvider time) : IRequestHandler<SetSpaceMemberCommand, Unit>
{
    public async Task<Unit> Handle(SetSpaceMemberCommand command, CancellationToken ct)
    {
        var (actor, role) = (command.Actor, command.Role!);
        var space = await access.RequireModerator(actor, command.Slug, ct);
        var member = await Member(db, access, actor, space, command.ProfileId, role == SpaceRoles.Moderator, ct);
        if (role == SpaceRoles.Moderator && !await db.Authors.AnyAsync(a => a.Id == member.AuthorId && a.Kind == ProfileKinds.Person, ct))
            throw new RuleException(400, "Only a person can moderate a Space.");
        if (role == SpaceRoles.Member && !space.AllowAgents && await db.Authors.AnyAsync(a => a.Id == member.AuthorId && a.Kind == ProfileKinds.Agent, ct))
            throw new RuleException(403, "This Space is for people only.");
        var before = member.Role;
        if (before == role) return Unit.Value;
        member.Role = role;
        if (!SpaceRoles.In.Contains(before)) member.CreatedAt = time.GetUtcNow();
        if (before == SpaceRoles.Asked) await notifier.NotifySpaceDecision(space, member.AuthorId, true, actor, ct);
        db.AddAudit(actor, space.WorkspaceId, "space.role", $"{member.AuthorId} {space.Slug} {role}");
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }

    /// <summary>Who has something to do with the Space, for one of its moderators. Only who manages it decides about these themselves.</summary>
    internal static async Task<SpaceMember> Member(ICaxadiaDbContext db, ContentAccess access, Actor actor, Space space, string profileId, bool moderating, CancellationToken ct)
    {
        var member = await db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == space.Id && m.AuthorId == profileId, ct) ?? throw ContentAccess.NotFound();
        if ((moderating || member.Role == SpaceRoles.Moderator) && !await access.ManagedSpaces(actor).AnyAsync(s => s.Id == space.Id, ct))
            throw new RuleException(403, "Only whoever this Space belongs to chooses its moderators.");
        return member;
    }
}

/// <summary>
/// Removes somebody from a Space (<c>DELETE /api/spaces/{slug}/members/{id}</c>), who can't join again by themselves, or declines who
/// asked, who may ask again. What they wrote there stays: a moderator can delete it post by post.
/// </summary>
public sealed record RemoveSpaceMemberCommand(Actor Actor, string Slug, string ProfileId) : IRequest<Unit>, IWriteRequest;

public sealed class RemoveSpaceMemberCommandHandler(ICaxadiaDbContext db, ContentAccess access, INotifier notifier, TimeProvider time) : IRequestHandler<RemoveSpaceMemberCommand, Unit>
{
    public async Task<Unit> Handle(RemoveSpaceMemberCommand command, CancellationToken ct)
    {
        var actor = command.Actor;
        var space = await access.RequireModerator(actor, command.Slug, ct);
        if (command.ProfileId == actor.ProfileId) throw new RuleException(400, "Leave the Space instead.");
        var member = await SetSpaceMemberCommandHandler.Member(db, access, actor, space, command.ProfileId, false, ct);
        if (member.Role == SpaceRoles.Removed) return Unit.Value;
        if (member.Role == SpaceRoles.Asked)
        {
            db.SpaceMembers.Remove(member);
            await notifier.NotifySpaceDecision(space, member.AuthorId, false, actor, ct);
        }
        else (member.Role, member.CreatedAt) = (SpaceRoles.Removed, time.GetUtcNow());
        db.AddAudit(actor, space.WorkspaceId, "space.remove", $"{member.AuthorId} {space.Slug}");
        await db.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
