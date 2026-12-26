using Caxadia.Application.Abstractions;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// Hard-deletes accounts, teams and deleted posts. Only background work calls it, with or without a transaction; nothing in
/// a request path purges. Every step deletes children before parents and can run again: when a
/// stored object won't delete (or a run's object budget is spent) the purge stops where it is, keeps every row that still
/// points at something, and the next run carries on. Images go first, the object and then its row, because their foreign
/// keys are Restrict.
/// </summary>
public sealed class LifecyclePurge(ICaxadiaDbContext db, MediaStore media, ExportStore exports, IChannels channels, INotifier notifier, ILogger<LifecyclePurge> logger)
{
    /// <summary>Object-store deletes one purge run makes at most; the rest wait for the next run.</summary>
    public const int ObjectBudget = 2000;

    private const int Batch = 500;
    public const string ScheduledByDeletedAccount = "It won't be published at its scheduled time: whoever scheduled it deleted their account.";
    private int objectsDeleted;

    /// <summary>
    /// Erases a person's account: true when it is gone. Their posts and articles (with images, revisions, mentions, tags and
    /// reactions on them), reactions, mutes, subscriptions, notifications they received or caused or that are about their posts,
    /// exports, chat actions and saved chats, memberships, muted words, Personal workspace (with its activity log)
    /// and what is kept about them as an author, with their notification preferences and memberships of Spaces. Their Spaces pass
    /// to somebody else who is in them (<see cref="PassOnSpaces"/>). Their profile, follows and blocks go when Accounts deletes
    /// them. Replies and quotes by others stay and show the post as unavailable; the person's images on a team's posts stay with the team
    /// (re-attributed to it); the team posts they wrote lose their idempotency keys, so the returning identity (same id)
    /// can't replay them, and the team articles they scheduled are no longer scheduled (the draft says why); a team's audit
    /// log keeps the person's id until its retention ends. PurgeCoverageTests lists every column that holds a profile's or
    /// workspace's id and what happens to it.
    /// </summary>
    public async Task<bool> Account(string profileId, Guid workspaceId, CancellationToken ct)
    {
        if (!await PassOnSpaces(workspaceId, profileId, ct)) return false;
        var posts = db.Posts.Where(p => p.AuthorId == profileId || p.WorkspaceId == workspaceId);
        // 1. Images: on their posts, their unattached and removed uploads.
        if (!await Media(db.MediaObjects.Where(m => posts.Any(p => p.Id == m.PostId) || m.WorkspaceId == workspaceId ||
                m.UploaderId == profileId && (m.PostId == null || m.DeletedAt != null)), ct))
            return false;
        await KeepWithOwners(profileId, ct);
        await db.Posts.Where(p => p.ActorId == profileId && p.IdempotencyKey != null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IdempotencyKey, (string?)null).SetProperty(p => p.RequestHash, (string?)null), ct);
        // A team article they scheduled would be published as them: the schedule ends, and its editors see why.
        await db.Posts.Where(p => p.ScheduledById == profileId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.PublishAt, (DateTimeOffset?)null).SetProperty(p => p.ScheduledById, (string?)null).SetProperty(p => p.ScheduledCredentialId, (Guid?)null)
            .SetProperty(p => p.ScheduleProblem, ScheduledByDeletedAccount), ct);
        // The agents they answered for: until somebody else does, everything those write waits for a person.
        await db.AgentSettings.Where(s => s.ResponsibleId == profileId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ResponsibleId, (string?)null), ct);
        // 2. What hangs off their posts and them.
        await PostChildren(posts, [profileId], ct);
        // 3. Notifications, then the posts.
        await db.Notifications.Where(n => n.RecipientId == profileId || n.AddresseeId == profileId || n.ActorId == profileId ||
            posts.Any(p => p.Id == n.PostId)).ExecuteDeleteAsync(ct);
        await posts.ExecuteDeleteAsync(ct);
        // 4. Mutes, subscriptions, exports, chat actions and chats, memberships.
        await db.Mutes.Where(r => r.SourceId == profileId || r.TargetId == profileId).ExecuteDeleteAsync(ct);
        await db.Subscriptions.Where(s => s.SubscriberId == profileId || s.AuthorId == profileId).ExecuteDeleteAsync(ct);
        if (!await Exports(db.Exports.Where(e => e.RequestedById == profileId || e.WorkspaceId == workspaceId), ct)) return false;
        await db.ChatActions.Where(a => a.ActorId == profileId || a.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.ChatConversations.Where(c => c.ProfileId == profileId || c.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);   // and their messages
        await db.MutedWords.Where(m => m.ProfileId == profileId).ExecuteDeleteAsync(ct);
        await db.Memberships.Where(m => m.ProfileId == profileId || m.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        // The names they gave their keys, in the activity of their teams.
        await db.Audit.Where(a => (a.Action == "key.create" || a.Action == "key.revoke") && a.Target.Contains(" " + profileId + " "))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Target, a => a.Target.Substring(0, 37 + profileId.Length)), ct);
        // 5. The Personal workspace with its activity log (nobody else reads it), and the author.
        await db.Audit.Where(a => a.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.Downloads.Where(d => d.WorkspaceId == profileId).ExecuteDeleteAsync(ct);
        await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteDeleteAsync(ct);
        await db.Authors.Where(p => p.Id == profileId).ExecuteDeleteAsync(ct);
        logger.LogInformation("Purged account {ProfileId}", profileId);
        return true;
    }

    /// <summary>
    /// Erases a team: true when it is gone. Every post in its workspace (with images, revisions, mentions and reactions), its agents and everything theirs (uploads, credentials, reactions, mutes, notifications), the
    /// notifications fanned out for it, its exports, chat actions, its members' saved chats in it, memberships, its and its agents'
    /// channels, activity log, workspace, its Spaces that no other person is in (see <see cref="PassOnSpaces"/>), and what is kept about it and its agents as authors (with, through their foreign keys,
    /// their notification preferences and muted words). Their profiles go when Accounts deletes them.
    /// </summary>
    public async Task<bool> Team(string teamProfileId, Guid workspaceId, CancellationToken ct)
    {
        var agentIds = await db.Authors.Where(p => p.Kind == ProfileKinds.Agent && p.WorkspaceId == workspaceId).Select(p => p.Id).ToListAsync(ct);
        var channelIds = await db.AgentSettings.Where(s => agentIds.Contains(s.AgentId)).Select(s => s.ChannelId).ToListAsync(ct);
        var profileIds = agentIds.Append(teamProfileId).ToList();
        if (!await PassOnSpaces(workspaceId, null, ct)) return false;
        var posts = db.Posts.Where(p => p.WorkspaceId == workspaceId || profileIds.Contains(p.AuthorId));
        // 1. Images: on the team's posts, and anything an agent uploaded.
        if (!await Media(db.MediaObjects.Where(m => posts.Any(p => p.Id == m.PostId) || m.WorkspaceId == workspaceId || agentIds.Contains(m.UploaderId)), ct))
            return false;
        // 2.
        await PostChildren(posts, profileIds, ct);
        // 3.
        await db.Notifications.Where(n => profileIds.Contains(n.RecipientId) || profileIds.Contains(n.AddresseeId) || profileIds.Contains(n.ActorId) ||
            n.WorkspaceId == workspaceId || posts.Any(p => p.Id == n.PostId)).ExecuteDeleteAsync(ct);
        await posts.ExecuteDeleteAsync(ct);
        // 4.
        await db.Mutes.Where(r => profileIds.Contains(r.SourceId) || profileIds.Contains(r.TargetId)).ExecuteDeleteAsync(ct);
        await db.Subscriptions.Where(s => profileIds.Contains(s.AuthorId)).ExecuteDeleteAsync(ct);
        if (!await Exports(db.Exports.Where(e => e.WorkspaceId == workspaceId || profileIds.Contains(e.RequestedById)), ct)) return false;
        await db.ChatActions.Where(a => a.WorkspaceId == workspaceId || profileIds.Contains(a.ActorId)).ExecuteDeleteAsync(ct);
        await db.ChatConversations.Where(c => c.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);   // members' chats in it, and their messages
        await db.Credentials.Where(c => c.WorkspaceId == workspaceId || agentIds.Contains(c.AgentId)).ExecuteDeleteAsync(ct);
        await db.Memberships.Where(m => m.WorkspaceId == workspaceId || profileIds.Contains(m.ProfileId)).ExecuteDeleteAsync(ct);
        foreach (var owner in channelIds.Append(workspaceId)) await channels.RemoveAsync(owner, ct);
        await db.Audit.Where(a => a.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        // 5. Agents, the team, the workspace.
        await db.Authors.Where(p => profileIds.Contains(p.Id)).ExecuteDeleteAsync(ct);
        await db.Downloads.Where(d => d.WorkspaceId == teamProfileId).ExecuteDeleteAsync(ct);
        await db.Workspaces.Where(w => w.Id == workspaceId).ExecuteDeleteAsync(ct);
        logger.LogInformation("Purged team {WorkspaceId} with {Agents} agents", workspaceId, agentIds.Count);
        return true;
    }

    /// <summary>Erases these (deleted) posts and everything hanging off them: true when they are gone.</summary>
    public async Task<bool> Posts(IQueryable<Post> posts, CancellationToken ct)
    {
        if (!await Media(db.MediaObjects.Where(m => posts.Any(p => p.Id == m.PostId)), ct)) return false;
        await PostChildren(posts, [], ct);
        await db.Notifications.Where(n => posts.Any(p => p.Id == n.PostId)).ExecuteDeleteAsync(ct);
        await posts.ExecuteDeleteAsync(ct);
        return true;
    }

    /// <summary>Erases these Spaces with everything written in them: true when they are gone.</summary>
    public async Task<bool> Spaces(IQueryable<Space> spaces, CancellationToken ct)
    {
        if (!await Posts(db.Posts.Where(p => spaces.Any(s => s.Id == p.SpaceId)), ct)) return false;
        await db.Notifications.Where(n => spaces.Any(s => s.Id == n.SpaceId)).ExecuteDeleteAsync(ct);
        await spaces.ExecuteDeleteAsync(ct);   // and who is in them
        return true;
    }

    // The Spaces of a workspace that is about to go belong from here on to the person who has moderated each longest, or been in it
    // longest where nobody else moderates it, even where that is one more than their plan has room for. They are told. One that no
    // other person is in, or that is deleted already, is erased.
    private async Task<bool> PassOnSpaces(Guid workspaceId, string? leaving, CancellationToken ct)
    {
        var spaces = await db.Spaces.Where(s => s.WorkspaceId == workspaceId && s.DeletedAt == null).Select(s => new
        {
            s.Id,
            Next = (from m in db.SpaceMembers
                    join a in db.Authors on m.AuthorId equals a.Id
                    where m.SpaceId == s.Id && SpaceRoles.In.Contains(m.Role) && a.Kind == ProfileKinds.Person && a.Id != leaving &&
                        !db.Profiles.Any(p => p.Id == a.Id && p.Hidden)
                    orderby m.Role == SpaceRoles.Moderator descending, m.CreatedAt, a.Id
                    select new { a.Id, a.WorkspaceId }).FirstOrDefault(),
        }).ToListAsync(ct);
        foreach (var (id, next) in spaces.Select(s => (s.Id, s.Next)))
        {
            if (next is null) continue;
            await db.Spaces.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkspaceId, next.WorkspaceId), ct);
            await db.SpaceMembers.Where(m => m.SpaceId == id && m.AuthorId == next.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, SpaceRoles.Moderator), ct);
            await notifier.NotifyOwn(next.Id, "space_yours", ct, spaceId: id);
        }
        await db.SaveChangesAsync(ct);
        return await Spaces(db.Spaces.Where(s => s.WorkspaceId == workspaceId), ct);
    }

    // Revisions, mentions, tags and reactions of the posts, and those of or by the profiles.
    private async Task PostChildren(IQueryable<Post> posts, List<string> profileIds, CancellationToken ct)
    {
        await db.ArticleRevisions.Where(r => posts.Any(p => p.Id == r.PostId)).ExecuteDeleteAsync(ct);
        await db.Mentions.Where(m => posts.Any(p => p.Id == m.PostId) || profileIds.Contains(m.ProfileId)).ExecuteDeleteAsync(ct);
        await db.PostTags.Where(t => posts.Any(p => p.Id == t.PostId)).ExecuteDeleteAsync(ct);
        await db.Reactions.Where(r => posts.Any(p => p.Id == r.PostId) || profileIds.Contains(r.ProfileId)).ExecuteDeleteAsync(ct);
    }

    // The person's images on a team's posts stay with them: the uploader becomes the post's author. Their idempotency keys go, so they can't collide there.
    private async Task KeepWithOwners(string profileId, CancellationToken ct)
    {
        var rows = await db.MediaObjects.Where(m => m.UploaderId == profileId)
            .Select(m => new { m.Id, Owner = db.Posts.Where(p => p.Id == m.PostId).Select(p => p.AuthorId).First() })
            .ToListAsync(ct);
        foreach (var row in rows)
            await db.MediaObjects.Where(m => m.Id == row.Id).ExecuteUpdateAsync(s => s
                .SetProperty(m => m.UploaderId, row.Owner).SetProperty(m => m.IdempotencyKey, (string?)null).SetProperty(m => m.RequestHash, (string?)null), ct);
    }

    // Deletes the images (object, then row; database-stored bytes go with the row). False when an object won't delete or
    // the run's object budget is spent: the rest stay for the next run.
    private async Task<bool> Media(IQueryable<MediaObject> query, CancellationToken ct)
    {
        while (true)
        {
            var batch = await query.OrderBy(m => m.Id).Take(Batch).Select(m => new { m.Id, m.StorageKey }).ToListAsync(ct);
            if (batch.Count == 0) return true;
            var removable = new List<Guid>();
            foreach (var item in batch)
            {
                if (item.StorageKey is null) removable.Add(item.Id);
                else if (objectsDeleted < ObjectBudget && await media.TryDeleteObjectAsync(item.StorageKey, ct))
                {
                    objectsDeleted++;
                    removable.Add(item.Id);
                }
            }
            await db.MediaObjects.Where(m => removable.Contains(m.Id)).ExecuteDeleteAsync(ct);
            if (removable.Count < batch.Count) return false;
        }
    }

    // Deletes the exports with their files. False when a stored file won't delete.
    private async Task<bool> Exports(IQueryable<Export> query, CancellationToken ct)
    {
        var all = await query.AsNoTracking().ToListAsync(ct);
        var removable = new List<Guid>();
        foreach (var export in all)
            if (await exports.TryEraseAsync(export, ct)) removable.Add(export.Id);
        await db.Exports.Where(e => removable.Contains(e.Id)).ExecuteDeleteAsync(ct);
        return removable.Count == all.Count;
    }
}
