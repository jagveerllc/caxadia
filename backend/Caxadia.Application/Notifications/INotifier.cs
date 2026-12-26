using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// The only writer of notifications. It adds the rows to the caller's unit of work, so they are saved
/// with the change that caused them.
/// </summary>
public interface INotifier
{
    /// <summary>
    /// Notifies <paramref name="recipientId"/> that <paramref name="fromId"/> did <paramref name="kind"/>. A human gets
    /// one row. A team profile fans out to one row per human member of the team, and an agent gets its own row plus the
    /// same fan-out; those rows carry the team's <c>WorkspaceId</c>, so each person has their own read state and loses
    /// them with their membership. Nobody is notified about their own action: neither <paramref name="fromId"/> (the
    /// profile shown, such as the author a post was published as) nor the acting profile receives a row, and a
    /// recipient that is one of them gets nothing at all. Every row keeps <c>AddresseeId</c>, the profile it was addressed to.
    /// A row repeating one its recipient got within <see cref="NotificationRules.RepeatWindow"/>
    /// (same addressee, actor, kind and post) is not made again; a recipient's preference for the kind
    /// (<see cref="NotificationPreference"/>) can leave it out; and a like, repost or follow joins the recipient's group of
    /// that kind about that post (or followed profile) while the group is younger than <see cref="NotificationRules.GroupSpan"/>.
    /// What it says of a team or an agent also goes to the team's channel (<see cref="TeamChannel"/>), and an agent that gets a
    /// row is called (<see cref="AgentChannel"/>), as it is by the two methods below.
    /// </summary>
    Task Notify(string recipientId, string fromId, Actor actor, string kind, Post? post, CancellationToken ct);

    /// <summary>
    /// A reply in a team's own (team-only) conversation: a <c>reply</c> to whoever wrote the post it answers, also where they
    /// wrote it as the team, and a <c>conversation</c> notification to everyone else who wrote in it and isn't notified
    /// about this post already (a mention). Only to current members, and never to the whole team: each row carries the
    /// team's <c>WorkspaceId</c> and is addressed to the profile that was answered, or to the team.
    /// </summary>
    Task NotifyConversation(Post reply, Post parent, Actor actor, CancellationToken ct);

    /// <summary>
    /// What an agent wrote <c>waiting</c> for a person: to <paramref name="responsible"/>, or where nobody answers for the
    /// agent to its team's Owners and Admins. It names the agent, not the post, and each of them has at most one unread at a
    /// time for each agent: the next one brings it up again.
    /// </summary>
    Task NotifyWaiting(Post post, string? responsible, CancellationToken ct);

    /// <summary>
    /// A person <c>approved</c> or <c>declined</c> what an agent wrote: only the agent hears about it. Once nothing of that
    /// agent waits any more, the notifications that it did are read.
    /// </summary>
    Task NotifyDecision(Post post, Actor actor, string kind, CancellationToken ct);

    /// <summary>
    /// A person commented on a team's draft: to <paramref name="recipients"/>. Each of them has at most one unread at a time for
    /// the draft, and the next comment brings it up again.
    /// </summary>
    Task NotifyComment(Post draft, IReadOnlyList<string> recipients, Actor actor, CancellationToken ct);

    /// <summary>
    /// The event of a published post is at another time or place: to everyone who is coming. Each of them has at most one
    /// unread at a time for the post, and the next change brings it up again.
    /// </summary>
    Task NotifyEventChanged(Post post, Actor actor, CancellationToken ct);

    /// <summary>
    /// An article is out: to the people who asked to hear of its author's articles (<see cref="Subscription"/>) and can read it,
    /// except those whom it mentions, who hear of that.
    /// </summary>
    Task NotifyArticle(Post article, Actor actor, CancellationToken ct);

    /// <summary>
    /// Somebody asks to join a Space: to its moderators, or where there are none to whoever manages it. Each of them has at most
    /// one unread at a time for the Space, and the next request brings it up again.
    /// </summary>
    Task NotifySpaceRequest(Space space, string fromId, CancellationToken ct);

    /// <summary>
    /// A moderator decided about somebody who asked to join: they hear when they are in. Once nobody else asks, the notifications
    /// about the requests are read.
    /// </summary>
    Task NotifySpaceDecision(Space space, string recipientId, bool accepted, Actor actor, CancellationToken ct);

    /// <summary>
    /// Somebody no longer asks to join this Space, without a decision: the unread notifications about it go, or name who else
    /// asks. Writes at once, in the transaction of the caller, who has deleted the request.
    /// </summary>
    Task ForgetSpaceRequests(Guid spaceId, CancellationToken ct);

    /// <summary>
    /// A notice to <paramref name="recipientId"/> about something of their own: <c>export_ready</c>, or <c>space_yours</c> with
    /// the <paramref name="spaceId"/>. One row; its actor and addressee are the recipient. <paramref name="workspaceId"/> (a team
    /// export's team) hides it once they leave that team.
    /// </summary>
    Task NotifyOwn(string recipientId, string kind, CancellationToken ct, Guid? workspaceId = null, Guid? spaceId = null);

}

public sealed class Notifier(ICaxadiaDbContext db, TeamChannel channel, AgentChannel calls, TimeProvider time) : INotifier
{
    public async Task Notify(string recipientId, string fromId, Actor actor, string kind, Post? post, CancellationToken ct)
    {
        var excluded = new HashSet<string> { fromId };
        if (actor.ProfileId is { } self) excluded.Add(self);
        if (excluded.Contains(recipientId)) return;
        var recipient = await db.Authors.AsNoTracking().SingleOrDefaultAsync(p => p.Id == recipientId, ct);
        if (recipient is null) return;
        // Who gets a row: a human itself; an agent itself and its team's humans; a team profile its humans.
        var rows = new List<(string To, Guid? WorkspaceId)>();
        if (recipient.Kind == ProfileKinds.Person) rows.Add((recipientId, null));
        else
        {
            if (recipient.Kind == ProfileKinds.Agent) rows.Add((recipientId, recipient.WorkspaceId));
            var humans = await db.Memberships.Where(m => m.WorkspaceId == recipient.WorkspaceId && db.Authors.Any(p => p.Id == m.ProfileId && p.Kind == ProfileKinds.Person))
                .Select(m => m.ProfileId).ToListAsync(ct);
            rows.AddRange(humans.Where(h => !excluded.Contains(h)).Order().Select(h => (h, (Guid?)recipient.WorkspaceId)));
        }
        if (recipient.Kind != ProfileKinds.Person && post is not null) await channel.Notified(recipient, fromId, kind, post, ct);
        await Add(rows, recipientId, fromId, kind, post?.Id, ct);
        if (recipient.Kind == ProfileKinds.Agent && post is not null && rows.Any(r => r.To == recipientId)) await calls.Notified(recipientId, fromId, kind, post, ct);
    }

    public async Task NotifyConversation(Post reply, Post parent, Actor actor, CancellationToken ct)
    {
        var rootId = reply.ThreadRootId;
        var writers = db.Posts.Where(p => (p.Id == rootId || p.ThreadRootId == rootId) && p.DeletedAt == null).Select(p => p.ActorId);
        var members = await db.Memberships.Where(m => m.WorkspaceId == reply.WorkspaceId && (m.ProfileId == parent.ActorId || writers.Contains(m.ProfileId)))
            .Select(m => m.ProfileId).ToListAsync(ct);
        members.RemoveAll(m => m == reply.AuthorId || m == actor.ProfileId);
        var answered = members.Where(m => m == parent.ActorId).Select(m => (m, (Guid?)reply.WorkspaceId)).ToList();
        await Add(answered, parent.AuthorId, reply.AuthorId, "reply", reply.Id, ct);
        if (answered.Count > 0) await calls.Notified(parent.ActorId, reply.AuthorId, "reply", reply, ct);
        var told = db.Notifications.Local.Where(n => n.PostId == reply.Id).Select(n => n.RecipientId).Append(parent.ActorId).ToHashSet();
        var teamId = await db.Workspaces.Where(w => w.Id == reply.WorkspaceId).Select(w => w.ProfileId).SingleAsync(ct);
        await Add(members.Where(m => !told.Contains(m)).Order().Select(m => (m, (Guid?)reply.WorkspaceId)).ToList(), teamId, reply.AuthorId, "conversation", reply.Id, ct);
    }

    public async Task NotifyWaiting(Post post, string? responsible, CancellationToken ct)
    {
        var recipients = responsible is { } person ? [person]
            : await db.Memberships.Where(m => m.WorkspaceId == post.WorkspaceId && (m.Role == "Owner" || m.Role == "Admin")).Select(m => m.ProfileId).ToListAsync(ct);
        var unread = await Waiting(post).Where(n => recipients.Contains(n.RecipientId)).ToListAsync(ct);
        foreach (var row in unread) row.CreatedAt = Now();
        var teamId = await db.Workspaces.Where(w => w.Id == post.WorkspaceId).Select(w => w.ProfileId).SingleAsync(ct);
        db.Notifications.AddRange(recipients.Where(r => unread.All(n => n.RecipientId != r)).Order().Select(r =>
            new Notification { RecipientId = r, AddresseeId = teamId, ActorId = post.Writer, Kind = "waiting", WorkspaceId = post.WorkspaceId, CreatedAt = Now() }));
    }

    public async Task NotifyDecision(Post post, Actor actor, string kind, CancellationToken ct)
    {
        var (writer, workspaceId, now) = (post.Writer, post.WorkspaceId, Now());
        db.Notifications.Add(new Notification { RecipientId = writer, AddresseeId = writer, ActorId = actor.Require(), Kind = kind, PostId = post.Id, WorkspaceId = workspaceId, CreatedAt = now });
        await calls.Notified(writer, actor.Require(), kind, post, ct);
        if (await db.Posts.AnyAsync(p => p.WorkspaceId == workspaceId && p.Status == "waiting" && p.DeletedAt == null && p.Id != post.Id && (p.AgentId ?? p.AuthorId) == writer, ct)) return;
        foreach (var row in await Waiting(post).ToListAsync(ct)) row.ReadAt = now;
    }

    public async Task NotifyEventChanged(Post post, Actor actor, CancellationToken ct)
    {
        var self = actor.Require();
        var coming = await db.Reactions.Where(r => r.PostId == post.Id && r.Kind == "coming" && r.ProfileId != self && r.ProfileId != post.AuthorId).Select(r => r.ProfileId).ToListAsync(ct);
        await Once(coming, to => to, new() { ActorId = post.AuthorId, Kind = "event_changed", PostId = post.Id }, ct);
    }

    public async Task NotifyComment(Post draft, IReadOnlyList<string> recipients, Actor actor, CancellationToken ct)
    {
        var teamId = await db.Workspaces.Where(w => w.Id == draft.WorkspaceId).Select(w => w.ProfileId).SingleAsync(ct);
        await Once(recipients, _ => teamId, new() { ActorId = actor.Require(), Kind = "comment", PostId = draft.Id, WorkspaceId = draft.WorkspaceId }, ct);
    }

    public async Task NotifyArticle(Post article, Actor actor, CancellationToken ct)
    {
        var (self, authorId, teamId) = (actor.ProfileId, article.AuthorId, article.Audience == "team" ? article.WorkspaceId : (Guid?)null);
        var told = db.Notifications.Local.Where(n => n.PostId == article.Id).Select(n => n.RecipientId).ToList();
        var subscribers = await db.Subscriptions.Where(s => s.AuthorId == authorId && s.SubscriberId != self && !told.Contains(s.SubscriberId) &&
            (teamId == null || db.Memberships.Any(m => m.WorkspaceId == teamId && m.ProfileId == s.SubscriberId))).Select(s => s.SubscriberId).ToListAsync(ct);
        var now = Now();
        db.Notifications.AddRange(subscribers.Order().Select(to =>
            new Notification { RecipientId = to, AddresseeId = to, ActorId = authorId, Kind = "article", PostId = article.Id, WorkspaceId = teamId, CreatedAt = now }));
    }

    public async Task NotifySpaceRequest(Space space, string fromId, CancellationToken ct)
    {
        var moderators = await db.SpaceMembers.Where(m => m.SpaceId == space.Id && m.Role == SpaceRoles.Moderator).Select(m => m.AuthorId).ToListAsync(ct);
        if (moderators.Count == 0)
            moderators = await db.Memberships.Where(m => m.WorkspaceId == space.WorkspaceId && (m.Role == "Owner" || m.Role == "Admin")).Select(m => m.ProfileId).ToListAsync(ct);
        await Once(moderators, to => to, new() { ActorId = fromId, Kind = "space_request", SpaceId = space.Id }, ct);
    }

    public async Task NotifySpaceDecision(Space space, string recipientId, bool accepted, Actor actor, CancellationToken ct)
    {
        if (accepted) db.Notifications.Add(new Notification { RecipientId = recipientId, AddresseeId = recipientId, ActorId = actor.Require(), Kind = "space_accepted", SpaceId = space.Id, CreatedAt = Now() });
        var next = await LastAsking(space.Id, recipientId, ct);
        foreach (var row in await SpaceRequests(space.Id).ToListAsync(ct))
            if (next is null) row.ReadAt = Now();
            else if (row.ActorId == recipientId) row.ActorId = next;
    }

    public async Task ForgetSpaceRequests(Guid spaceId, CancellationToken ct)
    {
        if (await LastAsking(spaceId, null, ct) is not { } next) await SpaceRequests(spaceId).ExecuteDeleteAsync(ct);
        else
            await SpaceRequests(spaceId).Where(n => !db.SpaceMembers.Any(m => m.SpaceId == spaceId && m.Role == SpaceRoles.Asked && m.AuthorId == n.ActorId))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ActorId, next), ct);
    }

    private IQueryable<Notification> SpaceRequests(Guid spaceId) => db.Notifications.Where(n => n.SpaceId == spaceId && n.Kind == "space_request" && n.ReadAt == null);

    private Task<string?> LastAsking(Guid spaceId, string? except, CancellationToken ct) =>
        db.SpaceMembers.Where(m => m.SpaceId == spaceId && m.Role == SpaceRoles.Asked && m.AuthorId != except).OrderByDescending(m => m.CreatedAt).Select(m => m.AuthorId).FirstOrDefaultAsync(ct);

    // One unread like this for each of them, from whoever did it last.
    private async Task Once(IReadOnlyList<string> recipients, Func<string, string> addressee, Notification like, CancellationToken ct)
    {
        var now = Now();
        var unread = await db.Notifications.Where(n => n.PostId == like.PostId && n.SpaceId == like.SpaceId && n.Kind == like.Kind && n.ReadAt == null && recipients.Contains(n.RecipientId)).ToListAsync(ct);
        foreach (var row in unread) (row.ActorId, row.CreatedAt) = (like.ActorId, now);
        db.Notifications.AddRange(recipients.Except(unread.Select(n => n.RecipientId)).Order().Select(to =>
            new Notification { RecipientId = to, AddresseeId = addressee(to), ActorId = like.ActorId, Kind = like.Kind, PostId = like.PostId, WorkspaceId = like.WorkspaceId, SpaceId = like.SpaceId, CreatedAt = now }));
    }

    // The unread notifications that something of the agent behind this post waits.
    private IQueryable<Notification> Waiting(Post post)
    {
        var (writer, workspaceId) = (post.Writer, post.WorkspaceId);
        return db.Notifications.Where(n => n.WorkspaceId == workspaceId && n.ActorId == writer && n.Kind == "waiting" && n.ReadAt == null);
    }

    // Leaves in the list only what it added.
    private async Task Add(List<(string To, Guid? WorkspaceId)> rows, string recipientId, string fromId, string kind, Guid? postId, CancellationToken ct)
    {
        var now = Now();
        await Quiet(rows, recipientId, fromId, kind, postId, now, ct);
        if (rows.Count == 0) return;
        var groups = NotificationRules.GroupedKinds.Contains(kind) ? await OpenGroups(rows.Select(r => r.To).ToList(), recipientId, kind, postId, now, ct) : null;
        foreach (var (to, workspaceId) in rows)
        {
            var id = Guid.NewGuid();
            db.Notifications.Add(new Notification
            {
                Id = id, RecipientId = to, AddresseeId = recipientId, ActorId = fromId, Kind = kind, PostId = postId, WorkspaceId = workspaceId,
                CreatedAt = now, GroupId = groups is null ? null : groups.GetValueOrDefault(to, id),
            });
        }
    }

    // Drops the rows their recipient's preference leaves out, and the rows repeating one made within the repeat window
    // (saved, or added to this unit of work).
    private async Task Quiet(List<(string To, Guid? WorkspaceId)> rows, string addresseeId, string fromId, string kind, Guid? postId, DateTimeOffset now, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var targets = rows.Select(r => r.To).ToList();
        if (NotificationRules.PreferenceKinds.Contains(kind))
        {
            var audiences = await db.NotificationPreferences.Where(p => targets.Contains(p.ProfileId) && p.Kind == kind).ToDictionaryAsync(p => p.ProfileId, p => p.Audience, ct);
            if (audiences.Count > 0)
            {
                // "People I follow": the recipient follows the actor, or the profile the row was addressed to does (a team's
                // notifications: its team profile or the agent).
                var followers = !audiences.ContainsValue(NotificationRules.Following) ? [] : await db.ProfileRelations
                    .Where(r => r.Kind == RelationKinds.Follow && r.TargetId == fromId && (targets.Contains(r.SourceId) || r.SourceId == addresseeId)).Select(r => r.SourceId).ToListAsync(ct);
                rows.RemoveAll(r => audiences.GetValueOrDefault(r.To) switch
                {
                    NotificationRules.Off => true,
                    NotificationRules.Following => !followers.Contains(r.To) && !followers.Contains(addresseeId),
                    _ => false,
                });
                if (rows.Count == 0) return;
                targets = rows.Select(r => r.To).ToList();
            }
        }
        var since = now - NotificationRules.RepeatWindow;
        var repeated = await db.Notifications.Where(n => targets.Contains(n.RecipientId) && n.ActorId == fromId && n.CreatedAt > since &&
                n.AddresseeId == addresseeId && n.Kind == kind && n.PostId == postId)
            .Select(n => n.RecipientId).ToListAsync(ct);
        repeated.AddRange(db.Notifications.Local.Where(n => n.ActorId == fromId && n.AddresseeId == addresseeId && n.Kind == kind && n.PostId == postId &&
            n.CreatedAt > since).Select(n => n.RecipientId));
        rows.RemoveAll(r => repeated.Contains(r.To));
    }

    // Each recipient's open group of this kind about this post (or followed profile): one its first row started within
    // the group span.
    private async Task<Dictionary<string, Guid>> OpenGroups(List<string> recipients, string addresseeId, string kind, Guid? postId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - NotificationRules.GroupSpan;
        var starts = await db.Notifications.Where(n => recipients.Contains(n.RecipientId) && n.Kind == kind && n.PostId == postId && n.GroupId == n.Id &&
                n.CreatedAt > since && n.AddresseeId == addresseeId)
            .OrderByDescending(n => n.CreatedAt).Select(n => new { n.RecipientId, n.Id }).ToListAsync(ct);
        var groups = new Dictionary<string, Guid>();
        foreach (var start in starts) groups.TryAdd(start.RecipientId, start.Id);
        return groups;
    }

    // Now, at PostgreSQL's precision, so a repeat or group check compares what it stored.
    private DateTimeOffset Now()
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % 10));
    }

    public Task NotifyOwn(string recipientId, string kind, CancellationToken ct, Guid? workspaceId = null, Guid? spaceId = null)
    {
        db.Notifications.Add(new Notification { RecipientId = recipientId, AddresseeId = recipientId, ActorId = recipientId, Kind = kind, WorkspaceId = workspaceId, SpaceId = spaceId, CreatedAt = Now() });
        return Task.CompletedTask;
    }
}
