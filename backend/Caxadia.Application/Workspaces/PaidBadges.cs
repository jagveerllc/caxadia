using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Workspaces;

/// <summary>
/// The paid badge: an active paid membership, never identity verification. For a page of profiles, in a constant number of queries:
/// <list type="bullet">
/// <item>a person: their Personal workspace's <c>paid_badge</c>; otherwise the first team by name with <c>paid_badge</c> where
/// they are a non-Viewer member;</item>
/// <item>a team profile: its own workspace's (<c>source: "team"</c>, <c>team: null</c>);</item>
/// <item>an agent: its team's, while it is a Member.</item>
/// </list>
/// Nothing is shown for a suspended profile, or once the plan ended. A team the viewer may not see (a block, a suspended team)
/// is never named: such a team gives no badge.
/// <para>
/// Where a badge comes from is told only to those who may know it: <c>source: "personal"</c> to the person
/// themselves; <c>source: "team"</c> with the team to the viewer who is a member of that team, so a person in several paid
/// teams shows the first one the viewer shares. Everyone else (anonymous viewers, other people, members of other teams)
/// gets <c>{source: null, team: null}</c>: a paid member, without saying how.
/// </para>
/// </summary>
public sealed class PaidBadges(ICaxadiaDbContext db, ContentAccess access, TimeProvider time)
{
    private static readonly IReadOnlyDictionary<string, PaidBadgeDto> None = new Dictionary<string, PaidBadgeDto>();
    private static readonly PaidBadgeDto Plain = new(null, null);

    public async Task<IReadOnlyDictionary<string, PaidBadgeDto>> For(IReadOnlyCollection<Profile> profiles, Actor viewer, CancellationToken ct)
    {
        var ids = profiles.Where(p => !p.Hidden).Select(p => p.Id).Distinct().ToList();
        var active = ids.Count == 0 ? [] : await db.Authors.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (active.Count == 0) return None;

        // The badge holders' memberships (non-Viewer ones give badges) and the viewer's own (any role), in one query.
        var memberIds = active.Where(p => p.Kind != ProfileKinds.Team).Select(p => p.Id).ToList();
        var lookupIds = viewer.ProfileId is { } viewerId ? memberIds.Append(viewerId).Distinct().ToList() : memberIds;
        var memberships = lookupIds.Count == 0 ? [] : await db.Memberships.AsNoTracking()
            .Where(m => lookupIds.Contains(m.ProfileId)).Select(m => new { m.ProfileId, m.WorkspaceId, m.Role }).ToListAsync(ct);
        var granting = memberships.Where(m => m.Role != "Viewer" && memberIds.Contains(m.ProfileId)).ToList();
        var workspaceIds = active.Select(p => p.WorkspaceId).Concat(granting.Select(m => m.WorkspaceId)).Distinct().ToList();
        var now = time.GetUtcNow();
        var paid = (await db.Workspaces.AsNoTracking().Where(w => workspaceIds.Contains(w.Id) && w.Plan != null).ToListAsync(ct))
            .Where(w => w.PlanAt(now).HasFeature(EntitlementKeys.Features.PaidBadge))
            .ToDictionary(w => w.Id);
        if (paid.Count == 0) return None;

        var viewerTeams = memberships.Where(m => m.ProfileId == viewer.ProfileId && (viewer.ConnectorWorkspaceId == null || m.WorkspaceId == viewer.ConnectorWorkspaceId))
            .Select(m => m.WorkspaceId).ToHashSet();
        var teamProfileIds = paid.Values.Where(w => w.Kind == "team").Select(w => w.ProfileId).ToList();
        var teams = teamProfileIds.Count == 0 ? [] : await access.VisibleProfiles(viewer).Where(p => teamProfileIds.Contains(p.Id))
            .ToListAsync(ct);
        var visibleTeams = teams.ToDictionary(t => t.Id);

        PaidBadgeTeamDto? Team(Workspace w) => visibleTeams.TryGetValue(w.ProfileId, out var t) ? new PaidBadgeTeamDto(t.Handle, t.Shown()) : null;
        // The team named only to its members; anyone else learns only that it is a paid membership.
        PaidBadgeDto ThroughTeam(Workspace w, PaidBadgeTeamDto team) => viewerTeams.Contains(w.Id) ? new PaidBadgeDto("team", team) : Plain;
        var teamsOf = granting.ToLookup(m => m.ProfileId, m => m.WorkspaceId);

        var badges = new Dictionary<string, PaidBadgeDto>();
        foreach (var profile in active)
        {
            var own = paid.GetValueOrDefault(profile.WorkspaceId);
            switch (profile.Kind)
            {
                case ProfileKinds.Person when own is { Kind: "personal" }:
                    badges[profile.Id] = profile.Id == viewer.ProfileId ? new PaidBadgeDto("personal", null) : Plain;
                    break;
                case ProfileKinds.Person:
                    var through = teamsOf[profile.Id].Select(id => paid.GetValueOrDefault(id)).OfType<Workspace>()
                        .Where(w => w.Kind == "team").Select(w => (Workspace: w, Team: Team(w))).Where(t => t.Team is not null)
                        .OrderBy(t => !viewerTeams.Contains(t.Workspace.Id))
                        .ThenBy(t => t.Team!.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Team!.Handle, StringComparer.Ordinal)
                        .FirstOrDefault();
                    if (through.Team is not null) badges[profile.Id] = ThroughTeam(through.Workspace, through.Team);
                    break;
                case ProfileKinds.Team when own is { Kind: "team" }:
                    badges[profile.Id] = new PaidBadgeDto("team", null);
                    break;
                case ProfileKinds.Agent when own is { Kind: "team" } && teamsOf[profile.Id].Contains(own.Id) && Team(own) is { } ofTeam:
                    badges[profile.Id] = ThroughTeam(own, ofTeam);
                    break;
            }
        }
        return badges;
    }
}
