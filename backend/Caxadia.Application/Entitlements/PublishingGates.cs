using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Entitlements;

/// <summary>
/// What publishing needs of the author besides access. Deleting and unpublishing need none of it. Called in post create,
/// schedule, update and revision restore, after their access checks, so someone who may not publish as this author still gets
/// the same 403 or 404.
/// <list type="bullet">
/// <item>The <c>team_publishing</c> gate: creating a post with a team's shared profile as its author needs the team's plan to
/// include it, and so does saving one in a published state. An agent publishing as itself needs <c>agent_members</c>
/// instead.</item>
/// <item>A post that everyone can read needs an author with a handle.</item>
/// </list>
/// </summary>
public sealed class PublishingGates(ICaxadiaDbContext db, ProfileDirectory profiles, TimeProvider time)
{
    public async Task Author(Author author, bool creating, string status, string audience, CancellationToken ct)
    {
        if (status == "published" && audience == "instance") await profiles.RequirePublicAsync(author.Id, ct);
        if (author.Kind != ProfileKinds.Team || !creating && status != "published") return;
        var workspace = await db.Workspaces.SingleAsync(w => w.Id == author.WorkspaceId, ct);
        workspace.PlanAt(time.GetUtcNow()).Require(EntitlementKeys.Features.TeamPublishing);
    }
}
