using Caxadia.Application.Abstractions;
using Caxadia.Application.Profiles;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>The workspace a chat runs in: one the signed-in person belongs to now, with their role and plan.</summary>
public sealed class ChatWorkspaces(ICaxadiaDbContext db, ISender sender)
{
    public async Task<WorkspaceDto> Require(Actor actor, Guid id, CancellationToken ct)
    {
        var me = await sender.Send(new GetMeQuery(actor), ct);
        return me.Workspaces.SingleOrDefault(w => w.Id == id) ?? throw new RuleException(404, "Workspace not found.");
    }

    /// <summary>
    /// The same, with the membership locked until the transaction ends. Take the conversation's and the proposal's locks
    /// first, so every change to a chat locks in one order.
    /// </summary>
    public async Task<WorkspaceDto> Lock(Actor actor, Guid id, CancellationToken ct)
    {
        await db.Memberships.FromSqlInterpolated($"SELECT * FROM \"Memberships\" WHERE \"WorkspaceId\" = {id} AND \"ProfileId\" = {actor.Require()} FOR SHARE").ToListAsync(ct);
        return await Require(actor, id, ct);
    }
}
