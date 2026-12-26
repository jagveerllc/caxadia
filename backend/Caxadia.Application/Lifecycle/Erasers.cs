using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// Erases a person who deleted their account. The shared worker calls it and repeats it until it returns. Requests as them
/// are refused, and nobody sees them, from the moment the deletion is known.
/// </summary>
public sealed class AccountEraser(ICaxadiaDbContext db, LifecyclePurge purge) : IAccountEraser
{
    public async Task EraseAsync(string sub, CancellationToken ct)
    {
        if (await db.Authors.AsNoTracking().SingleOrDefaultAsync(a => a.Subject == sub, ct) is not { } person) return;
        if (!await purge.Account(person.Id, person.WorkspaceId, ct)) throw Unfinished();
    }

    internal static InvalidOperationException Unfinished() => new("Some stored images or exports are still there. The rest is erased once they are gone.");
}

/// <summary>Erases the teams that were deleted in Accounts.</summary>
public sealed class TeamEraser(ICaxadiaDbContext db, LifecyclePurge purge, TimeProvider time) : ITeamEraser
{
    public async Task<IReadOnlyList<string>> ListAsync(string? after, int limit, CancellationToken ct) =>
        await db.Workspaces.Where(w => w.Kind == "team" && (after == null || string.Compare(w.ProfileId, after) > 0))
            .OrderBy(w => w.ProfileId).Select(w => w.ProfileId).Take(limit).ToListAsync(ct);

    public async Task EraseAsync(string workspaceId, long? revision, CancellationToken ct)
    {
        if (await Close(workspaceId, revision, ct) is not { } team) return;
        db.ChangeTracker.Clear();
        if (!await purge.Team(team.ProfileId, team.Id, ct)) throw AccountEraser.Unfinished();
    }

    // At once, before the erasing, which can take several runs: nobody is in the team or works in it, and no token from
    // before brings it back. Its profile goes by itself when Accounts deletes it.
    private async Task<Workspace?> Close(string profileId, long? revision, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var team = await db.Workspaces.FromSql($"""SELECT * FROM "Workspaces" WHERE "ProfileId" = {profileId} AND "Kind" = 'team' FOR UPDATE""").SingleOrDefaultAsync(ct);
        if (team is null) return null;
        var now = time.GetUtcNow();
        if (!await db.DeletedTeams.AnyAsync(t => t.ProfileId == profileId, ct))
            db.DeletedTeams.Add(new DeletedTeam { ProfileId = profileId, Revision = revision ?? team.Revision, DeletedAt = now });
        team.Plan = null;
        await db.SaveChangesAsync(ct);
        await db.Memberships.Where(m => m.WorkspaceId == team.Id).ExecuteDeleteAsync(ct);
        await Credentials.Revoke(db, team.Id, null, now, ct);
        await transaction.CommitAsync(ct);
        return team;
    }
}
