using Caxadia.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Workspaces;

internal static class WorkspaceLookup
{
    // The workspace a route slug names: its address in Accounts. An unknown slug resolves to Guid.Empty, which every
    // membership check reports as not found, so the actor checks (signed in, human, scope) still come first and an unknown
    // slug looks exactly like a workspace you aren't in. Two have the same one only while a change of it is on its way here:
    // then the newer one is meant.
    public static Task<Guid> IdBySlug(ICaxadiaDbContext db, string? slug, CancellationToken ct)
    {
        var address = (slug ?? "").ToLowerInvariant();
        return db.Workspaces.Where(w => w.Slug == address).OrderByDescending(w => w.Revision).Select(w => w.Id).FirstOrDefaultAsync(ct);
    }
}
