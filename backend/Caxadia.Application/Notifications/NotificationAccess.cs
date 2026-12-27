using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;

namespace Caxadia.Application.Notifications;

// Which of the actor's notifications it may see now: delivery is re-checked on every read, so the list, the unread
// count and marking one read agree.
internal static class NotificationAccess
{
    // The actor's rows whose actor profile it can see (no block either way) and hasn't muted, except those about who asks to join
    // a Space, which are the moderators' work. A row about a post needs a post that it can still read, or one of an agent that
    // was declined, or a draft of a team that somebody commented on, of which the row says nothing. A team's rows (its fan-out,
    // its export) need the membership, and those about a Space that it is in there, or moderates it when somebody asks to join.
    // forExport: the person's own undeleted posts count as readable even when a moderator hid them.
    public static IQueryable<Notification> Visible(ICaxadiaDbContext db, ContentAccess access, Actor actor, bool forExport = false)
    {
        var self = actor.Require();
        var (senders, askers) = (Senders(db, access, actor), access.PastBlocks(actor));
        var posts = access.VisiblePosts(actor);
        var (joined, moderated) = (access.JoinedSpaces(actor), access.ModeratedSpaces(actor).Select(s => s.Id));
        if (forExport)
        {
            var visiblePosts = posts;
            posts = db.Posts.Where(p => p.AuthorId == self && p.DeletedAt == null || visiblePosts.Any(v => v.Id == p.Id));
        }
        return db.Notifications.Where(n => n.RecipientId == self &&
            (n.Kind == "space_request" ? askers.Any(p => p.Id == n.ActorId)
                : senders.Any(p => p.Id == n.ActorId)) &&
            (n.PostId == null || n.Kind == "declined" || posts.Any(p => p.Id == n.PostId) ||
                n.Kind == "comment" && db.Posts.Any(p => p.Id == n.PostId && p.Status != "published" && p.HiddenAt == null && p.DeletedAt == null)) &&
            (n.SpaceId == null || (n.Kind == "space_request" ? moderated.Contains(n.SpaceId.Value) : joined.Contains(n.SpaceId.Value))) &&
            (n.WorkspaceId == null || db.Memberships.Any(m => m.WorkspaceId == n.WorkspaceId && m.ProfileId == self)));
    }

    // Whom the actor hears of: everybody that it can see and hasn't muted.
    public static IQueryable<Profile> Senders(ICaxadiaDbContext db, ContentAccess access, Actor actor)
    {
        var self = actor.Require();
        return access.VisibleProfiles(actor).Where(p => !db.Mutes.Any(m => m.SourceId == self && m.TargetId == p.Id));
    }

    // Of the given notifications, the ungrouped ones and each group's newest, which stands for its group in the list and
    // in the count. Order is (CreatedAt, Id), as pages are.
    public static IQueryable<Notification> GroupHeads(IQueryable<Notification> notifications) =>
        notifications.Where(n => n.GroupId == null ||
            !notifications.Any(m => m.GroupId == n.GroupId && (m.CreatedAt > n.CreatedAt || m.CreatedAt == n.CreatedAt && m.Id.CompareTo(n.Id) > 0)));
}
