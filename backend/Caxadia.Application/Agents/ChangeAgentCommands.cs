using System.Data;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Agents;

/// <summary>
/// Changes how a team looks after an agent (<c>PATCH /api/workspaces/{slug}/agents/{agentId}</c>): its role, which of its
/// posts wait for a person, how many it may write in a day, who answers for it and whether it is paused. For the team's human
/// Owners and Admins; whoever answers for the agent may pause it too and let it write again.
/// <para>
/// A Viewer's credentials are revoked, and nobody calls it or posts a feed as it. Accounts changes the role first and its refusals, such as <c>seat-limit</c> when
/// raising a Viewer, pass through.
/// </para>
/// </summary>
public sealed record ChangeAgentCommand(Actor Actor, string Slug, string AgentId, ChangeAgent Changes) : IRequest<MemberDto>, IWriteRequest;

public sealed class ChangeAgentCommandValidator : AbstractValidator<ChangeAgentCommand>
{
    public ChangeAgentCommandValidator()
    {
        RuleFor(x => x.Changes).Must(c => c != new ChangeAgent()).WithMessage("Say what to change.");
        RuleFor(x => x.Changes.Approval).Must(a => a is null || ApprovalRules.All.Contains(a)).WithMessage($"Unknown value; use {string.Join(", ", ApprovalRules.All)}.");
        RuleFor(x => x.Changes.DailyPosts).InclusiveBetween(1, AgentSettings.MaxDailyPosts).WithMessage($"Choose from 1 to {AgentSettings.MaxDailyPosts} posts a day.");
    }
}

public sealed class ChangeAgentCommandHandler(ICaxadiaDbContext db, ContentAccess access, AgentMemberships memberships, ProfileViews profiles, TimeProvider time)
    : IRequestHandler<ChangeAgentCommand, MemberDto>
{
    public async Task<MemberDto> Handle(ChangeAgentCommand request, CancellationToken ct)
    {
        var (actor, changes) = (request.Actor, request.Changes);
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        ContentAccess.RequireHuman(actor);
        var role = (await access.RequireMembership(actor, workspaceId, false, ct)).Role;
        await AgentLookup.RequireAgent(db, workspaceId, request.AgentId, ct);
        var settings = await db.AgentSettings.SingleAsync(s => s.AgentId == request.AgentId, ct);
        var pauses = changes == new ChangeAgent(Paused: changes.Paused) && settings.ResponsibleId == actor.ProfileId && Rules.CanPublish(role);
        if (!pauses) await access.RequireManager(actor, workspaceId, ct);
        if (changes.Role is not null) Rules.Role("agent", changes.Role);
        if (changes.ResponsibleId is { } person && !await db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == person &&
                Rules.PublishingRoles.Contains(m.Role) && db.Authors.Any(p => p.Id == person && p.Kind == ProfileKinds.Person), ct))
            throw new RuleException(400, "Choose somebody in the team who may publish as it.");

        if (changes.Role is not null) await memberships.Change(actor, request.Slug, request.AgentId, changes.Role, ct);
        if (changes.Paused is { } paused && paused != settings.PausedAt is not null)
        {
            settings.PausedAt = paused ? time.GetUtcNow() : null;
            db.AddAudit(actor, workspaceId, paused ? "agent.pause" : "agent.resume", request.AgentId);
        }
        (settings.Approval, settings.DailyPosts, settings.ResponsibleId) =
            (changes.Approval ?? settings.Approval, changes.DailyPosts ?? settings.DailyPosts, changes.ResponsibleId ?? settings.ResponsibleId);
        if (changes is not { Approval: null, DailyPosts: null, ResponsibleId: null }) db.AddAudit(actor, workspaceId, "agent.change", request.AgentId);
        await db.SaveChangesAsync(ct);

        var profile = await db.Profiles.SingleOrDefaultAsync(p => p.Id == request.AgentId, ct);
        var members = await db.Memberships.AsNoTracking().Where(m => m.WorkspaceId == workspaceId).ToListAsync(ct);
        return new MemberDto(profile is null ? ProfileViews.Unknown(request.AgentId, ProfileKinds.Agent) : await profiles.View(profile, actor, ct), members.Single(m => m.ProfileId == request.AgentId).Role) { Agent = AgentSettingsDto.Of(settings, members) };
    }
}

/// <summary>
/// Removes an agent from its team (a human manager; <c>DELETE /api/workspaces/{slug}/agents/{agentId}</c>) and ends its
/// credentials, calls and feed. Accounts removes it first: 503 <c>accounts-unavailable</c> and nothing changes when it can't be reached.
/// </summary>
public sealed record RemoveAgentCommand(Actor Actor, string Slug, string AgentId) : IRequest<Unit>, IWriteRequest;

public sealed class RemoveAgentCommandHandler(AgentMemberships memberships) : IRequestHandler<RemoveAgentCommand, Unit>
{
    public async Task<Unit> Handle(RemoveAgentCommand request, CancellationToken ct)
    {
        await memberships.Change(request.Actor, request.Slug, request.AgentId, null, ct);
        return Unit.Value;
    }
}

/// <summary>An agent's role change or removal (role null): in Accounts, then here.</summary>
public sealed class AgentMemberships(ICaxadiaDbContext db, ContentAccess access, AccountAgents accounts, AgentConnections connections)
{
    internal async Task Change(Actor actor, string slug, string agentId, string? role, CancellationToken ct)
    {
        var workspaceId = await WorkspaceLookup.IdBySlug(db, slug, ct);
        await AgentLookup.RequireAgentManager(db, access, actor, workspaceId, agentId, ct);
        await ChangeInAccounts(actor, workspaceId, agentId, role, ct);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await access.RequireManager(actor, workspaceId, ct);
        var member = await db.Memberships.SingleOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == agentId, ct) ?? throw ContentAccess.NotFound();
        if (role is null) db.Memberships.Remove(member); else member.Role = role;
        if (role is null or "Viewer") await connections.End(workspaceId, agentId, role is null, ct);
        db.AddAudit(actor, workspaceId, role is null ? "agent.remove" : "agent.role", role is null ? agentId : $"{agentId} as {role}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ChangeInAccounts(Actor actor, Guid workspaceId, string agentId, string? role, CancellationToken ct)
    {
        var team = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.ProfileId).SingleAsync(ct);
        await (role is null ? accounts.Delete(team, agentId, actor.Subject, ct) : accounts.ChangeRole(team, agentId, actor.Subject!, role, ct));
    }
}
