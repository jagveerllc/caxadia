using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;

namespace Caxadia.Application.Profiles;

/// <summary>Who has a page here, and who is in which team, for the shared packages.</summary>
public sealed class PublicPeople(ICaxadiaDbContext db) : IPublicProfiles
{
    /// <summary>
    /// Whoever wrote something that everyone may read, the agent behind it and the team of either, and who is listed for
    /// everyone: whoever liked or reposted it or comes to its event, and the members of an open Space. Somebody who only reads,
    /// saves drafts or bookmarks, or writes in a team's own conversations or a closed Space has no page, so nobody else learns
    /// that they are here.
    /// </summary>
    public IQueryable<string> Ids
    {
        get
        {
            var open = Spaces().Where(s => s.Access == SpaceAccess.Open);
            var posts = Published().Where(p => p.Audience == "instance" && (p.SpaceId == null || open.Any(s => s.Id == p.SpaceId)));
            return posts.Select(p => p.AuthorId)
                .Concat(posts.Where(p => p.AgentId != null).Select(p => p.AgentId!))
                .Concat(db.Workspaces.Where(w => posts.Any(p => p.WorkspaceId == w.Id)).Select(w => w.ProfileId))
                .Concat(Listed(posts))
                .Concat(db.SpaceMembers.Where(m => SpaceRoles.In.Contains(m.Role) && open.Any(s => s.Id == m.SpaceId)).Select(m => m.AuthorId));
        }
    }

    /// <summary>
    /// Whom this viewer meets in the Spaces they are in and in their teams' own conversations, and whoever is, was or asks to be
    /// in a Space they look after. They can mute, block and report them, and see whom they let in.
    /// </summary>
    public IQueryable<string> SeenBy(string viewerId)
    {
        var teams = db.Memberships.Where(m => m.ProfileId == viewerId);
        var places = db.SpaceMembers.Where(m => m.AuthorId == viewerId && SpaceRoles.In.Contains(m.Role));
        var managed = Spaces().Where(s => teams.Any(m => m.WorkspaceId == s.WorkspaceId && (m.Role == "Owner" || m.Role == "Admin")));
        var posts = Published().Where(p => p.SpaceId != null && Spaces().Any(s => s.Id == p.SpaceId) && places.Any(m => m.SpaceId == p.SpaceId) ||
            p.Audience == "team" && teams.Any(m => m.WorkspaceId == p.WorkspaceId));
        return db.SpaceMembers.Where(m => managed.Any(s => s.Id == m.SpaceId) ||
                Spaces().Any(s => s.Id == m.SpaceId) && places.Any(p => p.SpaceId == m.SpaceId && (p.Role == SpaceRoles.Moderator || SpaceRoles.In.Contains(m.Role)))).Select(m => m.AuthorId)
            .Concat(posts.Select(p => p.AuthorId))
            .Concat(Listed(posts));
    }

    private IQueryable<Space> Spaces() => db.Spaces.Where(s => s.DeletedAt == null && s.HiddenAt == null);
    private IQueryable<Post> Published() => db.Posts.Where(p => p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null);
    private IQueryable<string> Listed(IQueryable<Post> posts) =>
        db.Reactions.Where(r => (r.Kind == "like" || r.Kind == "repost" || r.Kind == "coming") && posts.Any(p => p.Id == r.PostId)).Select(r => r.ProfileId);

    public IQueryable<TeamMember> Members =>
        from member in db.Memberships
        join workspace in db.Workspaces on member.WorkspaceId equals workspace.Id
        where workspace.Kind == "team"
        select new TeamMember { ProfileId = member.ProfileId, TeamId = workspace.ProfileId };
}
