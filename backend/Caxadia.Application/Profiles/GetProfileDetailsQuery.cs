using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Profiles;

/// <summary>
/// What this app adds to someone's page (<c>GET /api/profiles/{handle}/details</c>, MCP <c>get_profile</c>): how they and the
/// viewer stand to each other, the pinned post when this viewer can read it, and who belongs together. A team names its agents,
/// the first <see cref="MaxAgents"/>, and an agent its team, because it always answers to people; the team's members also see who.
/// An old handle finds the page too, with the current one in the answer.
/// </summary>
public sealed record GetProfileDetailsQuery(Actor Actor, string Handle) : IRequest<ProfileDetailsDto>
{
    public const int MaxAgents = 100;
}

public sealed class GetProfileDetailsQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles, PostViews posts) : IRequestHandler<GetProfileDetailsQuery, ProfileDetailsDto>
{
    public async Task<ProfileDetailsDto> Handle(GetProfileDetailsQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        var profile = await access.FindPage(actor, request.Handle, ct) ?? throw ContentAccess.NotFound();
        var author = await db.Authors.AsNoTracking().SingleAsync(a => a.Id == profile.Id, ct);
        var pages = access.Pages(actor);
        var agents = profile.Kind != ProfileKinds.Team ? [] : await pages.Where(p => p.TeamId == profile.Id)
            .Join(db.Authors, p => p.Id, a => a.Id, (p, a) => new { Profile = p, a.CreatedAt }).OrderBy(a => a.CreatedAt).ThenBy(a => a.Profile.Id)
            .Take(GetProfileDetailsQuery.MaxAgents).Select(a => a.Profile).AsNoTracking().ToListAsync(ct);
        var team = profile.Kind != ProfileKinds.Agent ? null : await access.VisibleProfiles(actor).AsNoTracking().SingleOrDefaultAsync(p => p.Id == profile.TeamId, ct);
        var responsible = team is null ? null : await Responsible(author, actor, ct);
        var views = (await profiles.Views([profile, .. agents, .. new[] { team, responsible }.OfType<Profile>()], actor, ct)).ToDictionary(p => p.Id);

        var pinned = author.PinnedPostId is not { } pinnedId ? null
            : await access.VisiblePosts(actor).SingleOrDefaultAsync(p => p.Id == pinnedId && p.AuthorId == author.Id, ct);
        return new(views[profile.Id], pinned is null ? null : await posts.View(pinned, actor, ct), agents.Select(a => views[a.Id]).ToList(),
            team is null ? null : views[team.Id], responsible is null ? null : views[responsible.Id]);
    }

    private async Task<Profile?> Responsible(Author agent, Actor actor, CancellationToken ct)
    {
        var members = db.Memberships.Where(m => m.WorkspaceId == agent.WorkspaceId);
        return await access.VisibleProfiles(actor).AsNoTracking().SingleOrDefaultAsync(p => members.Any(m => m.ProfileId == actor.ProfileId) &&
            members.Any(m => m.ProfileId == p.Id && Rules.PublishingRoles.Contains(m.Role)) && db.AgentSettings.Any(s => s.AgentId == agent.Id && s.ResponsibleId == p.Id), ct);
    }
}
