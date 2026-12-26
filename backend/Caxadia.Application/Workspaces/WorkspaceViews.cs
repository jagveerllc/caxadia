using System.Text.Json.Serialization;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Workspaces;

/// <summary>Entitlements as the API returns them.</summary>
public sealed record EntitlementsDto(string Tier, IReadOnlyList<string> Features, IReadOnlyDictionary<string, int?> Limits, bool Included)
{
    public static EntitlementsDto From(WorkspaceEntitlements entitlements) =>
        new(entitlements.Tier, entitlements.Features.Order(StringComparer.Ordinal).ToList(), entitlements.Limits, entitlements.Included);
}

/// <summary><c>GET /api/workspaces/{slug}</c>.</summary>
public sealed record WorkspaceDetailDto(WorkspaceDto Workspace, IReadOnlyList<MemberDto> Members);

/// <summary>A member: a person or an agent, and its role.</summary>
public sealed record MemberDto(ProfileDto Profile, string Role)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgentSettingsDto? Agent { get; init; }
}

/// <summary>How the team looks after an agent (<see cref="AgentSettings"/>).</summary>
/// <param name="ResponsibleId">Null as well when that person may no longer publish as the team.</param>
public sealed record AgentSettingsDto(string Approval, int DailyPosts, DateTimeOffset? PausedAt, string? ResponsibleId)
{
    public static AgentSettingsDto Of(AgentSettings settings, IReadOnlyCollection<Membership> members) => new(settings.Approval, settings.DailyPosts, settings.PausedAt,
        members.Any(m => m.ProfileId == settings.ResponsibleId && Rules.CanPublish(m.Role)) ? settings.ResponsibleId : null);
}

/// <summary>Builds <see cref="WorkspaceDto"/>s: entitlements from the plan, and what the person's role allows with it.</summary>
public sealed class WorkspaceViews(ICaxadiaDbContext db, ContentAccess access, TimeProvider time)
{
    public async Task<WorkspaceDto> View(Workspace workspace, string role, CancellationToken ct) => (await Views([(workspace, role)], ct))[0];

    /// <summary>
    /// The profile's workspaces with its role in each: Personal first, then teams by name. A suspended
    /// member publishes nowhere. Always read again, because Chat asks before each of its rounds within one request.
    /// </summary>
    public async Task<WorkspaceDto[]> ForMember(Actor actor, CancellationToken ct)
    {
        var profileId = actor.Require();
        var selected = actor.ConnectorWorkspaceId;
        var suspended = await access.IsSuspended(profileId, ct);
        var rows = await db.Memberships.AsNoTracking().Where(m => m.ProfileId == profileId && (selected == null || m.WorkspaceId == selected))
            .Join(db.Workspaces.AsNoTracking(), m => m.WorkspaceId, w => w.Id, (m, w) => new { Workspace = w, m.Role })
            .OrderBy(r => r.Workspace.Kind).ThenBy(r => r.Workspace.Name).ToListAsync(ct);
        return (await Views([.. rows.Select(r => (r.Workspace, r.Role))], ct)).Select(w => actor.IsWorkspaceKey ? w with
        {
            CanManage = false,
            CanPublish = !suspended && w.CanPublish && actor.Scopes.Overlaps(["post", "article"]),
            CanPublishPosts = !suspended && w.CanPublish && actor.Scopes.Contains("post"),
        } : suspended ? w with { CanPublish = false } : w).ToArray();
    }

    // The author (the person for Personal, the team for Team) is created in the same transaction as the workspace, so its
    // CreatedAt is the workspace's creation time.
    private async Task<WorkspaceDto[]> Views(IReadOnlyList<(Workspace Workspace, string Role)> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Workspace.ProfileId).ToList();
        var created = await db.Authors.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.CreatedAt, ct);
        var active = await access.ActiveProfiles().Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToHashSetAsync(ct);
        var now = time.GetUtcNow();
        return rows.Select(r =>
        {
            var (workspace, role) = r;
            var plan = workspace.PlanAt(now);
            return new WorkspaceDto(workspace.Id, workspace.ProfileId, workspace.Slug, workspace.Name, workspace.Kind == "team" ? "Team" : "Personal", role,
                EntitlementsDto.From(plan), created[workspace.ProfileId],
                CanPublish: plan.Included && Rules.CanPublish(role) && active.Contains(workspace.ProfileId),
                CanManage: plan.Included && Rules.CanManage(role)) { ViewersCanReply = workspace.ViewersCanReply };
        }).ToArray();
    }
}
