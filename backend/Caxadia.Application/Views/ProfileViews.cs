using Caxadia.Application.Abstractions;
using Caxadia.Application.Workspaces;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Views;

// Profile projections shared by every area. The caller has already decided the profiles are visible (ContentAccess).
// A page of profiles takes two queries however long it is: the follows and blocks between the viewer and them, and the viewer's mutes and
// subscriptions; and up to four more for the paid badges.
public sealed class ProfileViews(ICaxadiaDbContext db, PaidBadges badges)
{
    // Somebody whom Accounts couldn't be asked about yet. Only they and their team see anything of them.
    public static ProfileDto Unknown(string id, string kind) => new(id, kind, null, null, null, null, null);

    public async Task<ProfileDto> View(Profile p, Actor actor, CancellationToken ct) => (await Views([p], actor, ct))[0];

    public async Task<ProfileDto[]> Views(IEnumerable<Profile> profiles, Actor actor, CancellationToken ct)
    {
        var page = profiles.ToList();
        if (page.Count == 0) return [];
        var ids = page.Select(p => p.Id).Distinct().ToList();
        var (relations, muted, subscribed) = (new List<ProfileRelation>(), new HashSet<string>(), new HashSet<string>());
        if (actor.ProfileId is { } self)
        {
            relations = await db.ProfileRelations.AsNoTracking().Where(r => (r.Kind == RelationKinds.Follow || r.Kind == RelationKinds.Block) &&
                (r.SourceId == self && ids.Contains(r.TargetId) || r.TargetId == self && ids.Contains(r.SourceId))).ToListAsync(ct);
        }
        if (actor.PrivateId is { } person)
        {
            var choices = await db.Mutes.Where(m => m.SourceId == person && ids.Contains(m.TargetId)).Select(m => new { Id = m.TargetId, Mute = true })
                .Concat(db.Subscriptions.Where(s => s.SubscriberId == person && ids.Contains(s.AuthorId)).Select(s => new { Id = s.AuthorId, Mute = false })).ToListAsync(ct);
            (muted, subscribed) = (choices.Where(c => c.Mute).Select(c => c.Id).ToHashSet(), choices.Where(c => !c.Mute).Select(c => c.Id).ToHashSet());
        }
        var follows = relations.Where(r => r.Kind == RelationKinds.Follow).ToList();
        var blocked = relations.Where(r => r.Kind == RelationKinds.Block).SelectMany(r => new[] { r.SourceId, r.TargetId }).Where(id => id != actor.ProfileId).ToHashSet();
        var followed = follows.Where(r => r.SourceId == actor.ProfileId).Select(r => r.TargetId).ToHashSet();
        var followers = follows.Where(r => r.TargetId == actor.ProfileId).Select(r => r.SourceId).ToHashSet();
        var paid = await badges.For(page, actor, ct);
        return page.Select(p => new ProfileDto(p.Id, p.Kind, p.Handle, p.Name, p.Picture, p.Bio, paid.GetValueOrDefault(p.Id))
        {
            Suspended = p.Hidden, Following = followed.Contains(p.Id), FollowsYou = followers.Contains(p.Id), Muted = muted.Contains(p.Id), Blocked = blocked.Contains(p.Id), Subscribed = subscribed.Contains(p.Id),
        }).ToArray();
    }
}

public static class ProfileNames
{
    private const string Nameless = "Somebody without a handle";

    // What to call someone in a sentence, as profileName of @jagveerllc/platform/profiles does. Null: Accounts couldn't be asked
    // about them yet.
    public static string Shown(this Profile? profile) => profile?.Name ?? (profile?.Handle is { } handle ? "@" + handle : Nameless);

    public static string Shown(this ProfileDto profile) => profile.Name ?? (profile.Handle is { } handle ? "@" + handle : Nameless);
}
