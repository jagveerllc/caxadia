using System.Security.Claims;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Entitlements;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Api.Auth;

/// <summary>What a connected assistant can be allowed, as Accounts' catalog names it.</summary>
public static class ConnectorScopes
{
    public const string Read = "caxadia.read";
    public const string Drafts = "caxadia.drafts";
    public const string Post = "caxadia.post";
}

/// <summary>
/// A connected assistant: it works for a person, as the profile of the one workspace they chose, which has the workspace's id.
/// </summary>
/// <param name="Reader">Reads only. A tool adds the scope that its own operation needs.</param>
/// <param name="Handle">Of that profile, once it has one.</param>
/// <param name="Scopes">What the person allowed, as far as their role and plan do.</param>
public sealed record ConnectorSession(Actor Reader, string? Handle, ClaimedWorkspace Workspace, IReadOnlySet<string> Scopes)
{
    public bool IsPersonal => Workspace.Kind == "personal";
}

public sealed class ConnectorAdmission(ICaxadiaDbContext db, ContentAccess access, Site site, TimeProvider time, IHttpContextAccessor http) : IConnectionAdmission
{
    public async Task<IEnumerable<Claim>?> AdmitAsync(Connection connection, ClaimedWorkspace workspace, CancellationToken ct)
    {
        var row = await (from person in access.People()
                         join member in db.Memberships on person.Id equals member.ProfileId
                         join here in db.Workspaces on member.WorkspaceId equals here.Id
                         where person.Subject == connection.AccountSub && here.ProfileId == workspace.Id
                         select new { person.Id, member.Role, Workspace = here })
            .AsNoTracking().SingleOrDefaultAsync(ct) ?? throw new ConnectionNeedsSignInException(site.Name);
        await access.RequireProfiles([row.Id, workspace.Id], ct);
        var handle = await db.Profiles.Where(p => p.Id == workspace.Id).Select(p => p.Handle).SingleAsync(ct);
        if (await access.IsSuspended(row.Id, ct)) throw new SuspendedException();
        if (await access.IsSuspended(workspace.Id, ct)) throw new RuleException(403, "A moderator hid this team, so assistants can't use it.");
        var plan = row.Workspace.PlanAt(time.GetUtcNow());
        workspace.Require(site.Name, row.Role, row.Workspace.Revision, plan);

        var scopes = connection.Permissions.ToHashSet(StringComparer.Ordinal);
        if (!Rules.CanPublish(row.Role) || workspace.Kind == "team" && !plan.HasFeature(EntitlementKeys.Features.TeamPublishing))
            scopes.ExceptWith([ConnectorScopes.Drafts, ConnectorScopes.Post]);
        var reader = new Actor(row.Id, null, false, new HashSet<string> { "read" }) { IsDelegated = true, ConnectorWorkspaceId = row.Workspace.Id, ConnectorProfileId = workspace.Id };
        var context = http.HttpContext!;
        context.Features.Set(new ConnectorSession(reader, handle, workspace, scopes));
        context.Features.Set(reader);
        return [];
    }
}
