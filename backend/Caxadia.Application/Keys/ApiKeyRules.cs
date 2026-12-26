using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Keys;

/// <summary>
/// Who may make API keys (<c>caxk_</c>) for a workspace, and what those may do. A team's Owners and Admins see and revoke its
/// members' keys. Each change is in the workspace's activity.
/// </summary>
public sealed class ApiKeyRules(ICaxadiaDbContext db, ApiKeyOwners owners, TimeProvider time) : IApiKeyRules
{
    public const string Prefix = "caxk_";

    /// <summary>In the order in which people see them. Every key has the first.</summary>
    public static readonly string[] Scopes = ["read", "post", "drafts", "article"];

    public async Task<KeyPermit?> FindAsync(string sub, string workspace, bool making, CancellationToken ct)
    {
        var id = await WorkspaceLookup.IdBySlug(db, workspace, ct);
        if (await owners.Find(sub, id, ct) is not { } owner) return null;
        if (making)
        {
            owner.Workspace.PlanAt(time.GetUtcNow()).RequireIncluded();
            if (owner.Scopes.Count == 0) throw new RuleException(403, "A moderator hid this team, so nobody can make keys for it.");
        }
        return new(owner.Workspace.ProfileId, owner.Scopes, owner.Workspace.Kind == "team" && Rules.CanManage(owner.Role));
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadNamesAsync(IReadOnlyCollection<string> subs, CancellationToken ct) =>
        await (from person in db.Authors
               join profile in db.Profiles on person.Id equals profile.Id
               where subs.Contains(person.Subject) && profile.Handle != null
               select new { person.Subject, Name = profile.Name ?? "@" + profile.Handle }).ToDictionaryAsync(x => x.Subject!, x => x.Name, ct);

    public async Task LogAsync(ApiKey key, bool revoked, string by, CancellationToken ct)
    {
        var workspace = await db.Workspaces.Where(w => w.ProfileId == key.WorkspaceId).Select(w => w.Id).SingleAsync(ct);
        var people = await db.Authors.Where(p => p.Subject == by || p.Subject == key.Subject).ToDictionaryAsync(p => p.Subject!, p => p.Id, ct);
        db.Audit.Add(new AuditEntry
        {
            ActorId = people[by], WorkspaceId = workspace, Action = revoked ? "key.revoke" : "key.create",
            Target = $"{key.Id} {people[key.Subject]} {key.Name}",   // Nothing else has its name once it is revoked.
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <param name="Scopes">What their keys may do now. None while a moderator hides them or the team, or the plan doesn't have the app.</param>
public sealed record ApiKeyOwner(string ProfileId, Workspace Workspace, string Role, IReadOnlyCollection<string> Scopes);

/// <summary>
/// The people whom API keys act for. Whether a key is known and not expired is for the shared packages, and what its person and
/// their plan allow is asked here: when a key is made and each time it is used.
/// </summary>
public sealed class ApiKeyOwners(ICaxadiaDbContext db, ContentAccess access, TimeProvider time)
{
    /// <summary>Someone in a workspace, or null when they aren't in it.</summary>
    internal async Task<ApiKeyOwner?> Find(string sub, Guid workspaceId, CancellationToken ct)
    {
        var active = access.ActiveProfiles();
        var row = await (from person in access.People().Where(p => p.Subject == sub)
                         join member in db.Memberships on person.Id equals member.ProfileId
                         join workspace in db.Workspaces on member.WorkspaceId equals workspace.Id
                         where workspace.Id == workspaceId && (workspace.Kind == "team" || workspace.ProfileId == person.Id)
                         select new
                         {
                             person.Id, member.Role, Workspace = workspace,
                             Suspended = !active.Any(p => p.Id == person.Id) || !active.Any(p => p.Id == workspace.ProfileId),
                         }).AsNoTracking().SingleOrDefaultAsync(ct);
        return row is null ? null : new(row.Id, row.Workspace, row.Role, row.Suspended ? [] : ScopesOf(row.Workspace, row.Role));
    }

    // Drafting stays available on plans without long-form publishing.
    private string[] ScopesOf(Workspace workspace, string role)
    {
        var plan = workspace.PlanAt(time.GetUtcNow());
        if (!plan.Included) return [];
        if (!Rules.CanPublish(role) || workspace.Kind == "team" && !plan.HasFeature(EntitlementKeys.Features.TeamPublishing)) return ["read"];
        return plan.HasFeature(EntitlementKeys.Features.LongForm) ? ApiKeyRules.Scopes : ["read", "post", "drafts"];
    }
}

/// <summary>Turns a key into the <see cref="Actor"/> it stands for, for requests, signed image addresses and scheduled articles.</summary>
public sealed class ApiKeyActors(ICaxadiaDbContext db, ApiKeys keys, ApiKeyOwners owners)
{
    /// <summary>
    /// The person a key acts for now, within what the key may do and what their role and plan allow. Null when the key is gone or
    /// expired, or its person is hidden, deleted or no longer in the workspace.
    /// </summary>
    public async Task<Actor?> Find(Guid keyId, CancellationToken ct = default)
    {
        if (await keys.FindAsync(keyId, ct) is not { } key) return null;
        var workspaceId = await db.Workspaces.Where(w => w.ProfileId == key.WorkspaceId).Select(w => w.Id).SingleOrDefaultAsync(ct);
        if (await owners.Find(key.Subject, workspaceId, ct) is not { Scopes.Count: > 0 } owner) return null;
        return new Actor(owner.ProfileId, null, false, key.Scopes.Intersect(owner.Scopes).ToHashSet())
        {
            IsDelegated = true, CredentialId = key.Id, ConnectorWorkspaceId = workspaceId, ConnectorProfileId = key.WorkspaceId,
        };
    }
}
