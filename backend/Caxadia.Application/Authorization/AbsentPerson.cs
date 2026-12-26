using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Authorization;

/// <summary>Someone who isn't there to sign in, for a job that acts or reads for them.</summary>
public sealed class AbsentPerson(ContentAccess access, WorkspaceRefresh workspaces)
{
    /// <summary>
    /// The person with the workspaces that Accounts gives them now. Null when they were never here, their account is being
    /// deleted or a moderator suspended them.
    /// </summary>
    /// <exception cref="Jagveer.Platform.Contracts.Problems.AccountsUnavailableException">Accounts can't say. Try again later.</exception>
    public async Task<Actor?> Find(string sub, CancellationToken ct)
    {
        if (await access.People().Where(p => p.Subject == sub).Select(p => p.Id).SingleOrDefaultAsync(ct) is not { } id) return null;
        await workspaces.RefreshAsync(sub, ct);
        return await access.IsSuspended(id, ct) ? null : new Actor(id, sub, false, new HashSet<string>());
    }
}
