using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Spaces;

/// <summary>Spaces as one viewer sees them. The caller has decided that they may (<see cref="ContentAccess"/>).</summary>
public sealed class SpaceViews(ICaxadiaDbContext db, ContentAccess access, Site site)
{
    public async Task<SpaceDto> View(Space space, Actor actor, CancellationToken ct) => (await Views([space], actor, ct))[0];

    public async Task<IReadOnlyList<SpaceDto>> Views(IReadOnlyList<Space> spaces, Actor actor, CancellationToken ct)
    {
        if (spaces.Count == 0) return [];
        var (ids, self) = (spaces.Select(s => s.Id).ToList(), actor.ProfileId);
        var counts = (await db.SpaceMembers.Where(m => ids.Contains(m.SpaceId)).GroupBy(m => new { m.SpaceId, m.Role }).Select(g => new { g.Key.SpaceId, g.Key.Role, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(c => (c.SpaceId, c.Role), c => c.Count);
        // Everybody can see who is in a Space, but only the moderators and the person who asked to join or was removed.
        var roles = self is null ? [] : await db.SpaceMembers
            .Where(m => m.AuthorId == self && ids.Contains(m.SpaceId) && (!actor.IsDelegated || SpaceRoles.In.Contains(m.Role)))
            .ToDictionaryAsync(m => m.SpaceId, m => m.Role, ct);
        var managed = self is null ? [] : await access.ManagedSpaces(actor).Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
        var moderated = self is null ? [] : await access.ModeratedSpaces(actor).Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
        return spaces.Select(s =>
        {
            var (manages, moderates) = (managed.Contains(s.Id), moderated.Contains(s.Id));
            return new SpaceDto(s.Id, s.Slug, s.Name, s.Description, s.Rules, s.Access, s.AllowAgents, SpaceRoles.In.Sum(role => counts.GetValueOrDefault((s.Id, role))), s.CreatedAt)
            {
                Role = roles.GetValueOrDefault(s.Id), CanModerate = moderates, CanManage = manages,
                InviteUrl = moderates ? site.Url($"/s/{s.Slug}#invite={s.InviteCode}") : null,
                AskedCount = moderates ? counts.GetValueOrDefault((s.Id, SpaceRoles.Asked)) : null,
                WorkspaceId = manages ? s.WorkspaceId : null, DeletedAt = manages ? s.DeletedAt : null, Hidden = s.HiddenAt != null,
            };
        }).ToList();
    }
}
