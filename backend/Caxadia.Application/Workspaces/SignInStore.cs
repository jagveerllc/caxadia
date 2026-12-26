using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Caxadia.Application.Workspaces;

/// <summary>
/// Keeps people, their workspaces, roles and plans as Accounts says they are: from their access token, or from Accounts
/// itself for an API key or a job.
/// <list type="bullet">
/// <item>The list is the whole truth about the person: they are a member of exactly the workspaces in it. An older list
/// than the one applied last changes nothing.</item>
/// <item>A workspace's name, slug and plan follow its revision, so one member's older token never undoes what a newer
/// one said.</item>
/// <item>Someone is stored when their Personal workspace is, and a team when it has the app. Their profiles come from
/// Accounts by themselves.</item>
/// <item>A team that Accounts deleted never comes back through a token from before.</item>
/// </list>
/// </summary>
public sealed class SignInStore(ICaxadiaDbContext db, TimeProvider time, ILogger<SignInStore> logger) : ISignInStore
{
    public async Task SaveAsync(SignedInPerson person, SignedInWorkspaces? workspaces, CancellationToken ct)
    {
        if (workspaces is null) return;
        // Someone none of whose workspaces has the app isn't stored for looking in.
        var known = await db.Authors.AnyAsync(a => a.Subject == person.Sub, ct);
        if (known || workspaces.Entries.Any(e => e.Entitlements.Included)) await Save(person.Sub, workspaces, ct);
    }

    public async Task SaveWorkspacesAsync(string sub, SignedInWorkspaces workspaces, CancellationToken ct)
    {
        if (await db.Authors.AnyAsync(a => a.Subject == sub, ct)) await Save(sub, workspaces, ct);
    }

    private async Task Save(string sub, SignedInWorkspaces workspaces, CancellationToken ct)
    {
        // Two people of a new team can both be the first to bring it, and one person can come twice at once. Inside another
        // transaction (a job's) a failed statement ends that one, so there is no second try.
        var retries = db.Database.CurrentTransaction is null ? 1 : 0;
        for (var attempt = 0; ; attempt++)
            try
            {
                await SaveInTransaction(sub, workspaces, ct);
                return;
            }
            catch (DbUpdateException ex) when (attempt < retries && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
            }
    }

    private async Task SaveInTransaction(string sub, SignedInWorkspaces workspaces, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        // Held until the end, so that of two lists the older one never lands on top.
        var person = await db.Authors.FromSql($"""SELECT * FROM "Authors" WHERE "Subject" = {sub} FOR UPDATE""").SingleOrDefaultAsync(ct);
        if (person is not null) await db.ChangeTracker.Context.Entry(person).ReloadAsync(ct);
        else person = AddPerson(sub, workspaces.Entries);
        var now = time.GetUtcNow();
        var asOf = workspaces.IssuedAt < now ? workspaces.IssuedAt : now;
        if (person.WorkspacesAsOf is not { } stored || asOf >= stored)
        {
            person.WorkspacesAsOf = asOf;
            await Apply(person, workspaces.Entries, ct);
            await db.SaveChangesAsync(ct);
        }
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    // Everybody has a Personal workspace, and Accounts names it in every list.
    private Author AddPerson(string sub, IReadOnlyList<ClaimedWorkspace> entries)
    {
        var workspace = new Workspace { ProfileId = entries.First(e => e.Kind == "personal").Id, Kind = "personal" };
        db.Workspaces.Add(workspace);
        return db.Authors.Add(new Author { Id = workspace.ProfileId, Kind = ProfileKinds.Person, Subject = sub, WorkspaceId = workspace.Id }).Entity;
    }

    private async Task Apply(Author person, IReadOnlyList<ClaimedWorkspace> entries, CancellationToken ct)
    {
        var ids = entries.Select(e => e.Id).ToArray();
        // Locked, because other members bring the same teams. In one order, so that two lists never wait for each other.
        var known = (await db.Workspaces.FromSql($"""SELECT * FROM "Workspaces" WHERE "ProfileId" = ANY({ids}) ORDER BY "Id" FOR UPDATE""").ToListAsync(ct))
            .Concat(db.Workspaces.Local).DistinctBy(w => w.ProfileId).ToDictionary(w => w.ProfileId);
        var deleted = await db.DeletedTeams.AsNoTracking().Where(t => ids.Contains(t.ProfileId)).ToDictionaryAsync(t => t.ProfileId, t => t.Revision, ct);
        var roles = new Dictionary<Guid, string>();
        foreach (var entry in entries)
        {
            if (deleted.TryGetValue(entry.Id, out var revision) && revision >= entry.Revision) continue;
            var workspace = known.GetValueOrDefault(entry.Id);
            if (workspace is null && entry.Kind == "team" && entry.Entitlements.Included) workspace = AddTeam(entry.Id);
            if (workspace is null) continue;   // A team without this app
            if (workspace.Kind != entry.Kind || workspace.Kind == "personal" && workspace.Id != person.WorkspaceId)
            {
                logger.LogWarning("Workspace {ProfileId} is someone else's here, so {PersonId} doesn't get it", entry.Id, person.Id);
                continue;
            }
            if (entry.Revision >= workspace.Revision) Describe(workspace, entry.Name, entry.Slug, entry.Entitlements, entry.Revision);
            roles[workspace.Id] = entry.Role;
        }

        foreach (var membership in await db.Memberships.Where(m => m.ProfileId == person.Id).ToListAsync(ct))
            if (roles.Remove(membership.WorkspaceId, out var role)) membership.Role = role;
            else
            {
                db.Memberships.Remove(membership);
                // Whoever leaves a team no longer looks after its Spaces. They stay in them, and the team can choose them again.
                await db.SpaceMembers.Where(m => m.AuthorId == person.Id && m.Role == SpaceRoles.Moderator && db.Spaces.Any(s => s.Id == m.SpaceId && s.WorkspaceId == membership.WorkspaceId))
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, SpaceRoles.Member), ct);
            }
        foreach (var (workspaceId, role) in roles)
            db.Memberships.Add(new Membership { WorkspaceId = workspaceId, ProfileId = person.Id, Role = role });
    }

    /// <summary>What Accounts says about the workspace itself. The caller has compared the revisions.</summary>
    internal static void Describe(Workspace workspace, string name, string slug, WorkspaceEntitlements plan, long revision) =>
        (workspace.Name, workspace.Slug, workspace.Plan, workspace.Revision) = (name, slug, plan.Serialize(), revision);

    private Workspace AddTeam(string profileId)
    {
        var workspace = new Workspace { ProfileId = profileId, Kind = "team" };
        db.Workspaces.Add(workspace);
        db.Authors.Add(new Author { Id = profileId, Kind = ProfileKinds.Team, WorkspaceId = workspace.Id });
        return workspace;
    }
}
