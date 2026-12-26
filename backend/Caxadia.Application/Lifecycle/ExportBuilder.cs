using System.IO.Compression;
using System.Text.Json;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Activity;
using Caxadia.Application.Authorization;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// Writes an export's ZIP. What goes in is decided here, so this is the export's access policy:
/// <list type="bullet">
/// <item>An account export holds the person's own data: who they are here, every post and article authored as them that isn't
/// deleted (drafts, hidden ones and what they wrote under their own name in a team's conversations too: they are its
/// author), revisions, the images on those posts plus their unattached uploads, and their own reactions, comments on drafts, mutes,
/// notifications, memberships and Spaces (those they are in, asked to join or own). Their profile, follows and blocks are in the export that Accounts makes. Never a team's posts or the images on them, even ones they uploaded: those are in the
/// team export.</item>
/// <item>A team export (a human Owner, while the team is active) holds the team and agent profiles, every post in the team
/// workspace that isn't deleted (team-only, drafts and hidden ones, and suspended agents' too: the team is its agents'
/// responsible party), each saying whether a moderator hid it or its author (<c>hidden</c>, <c>authorSuspended</c>), revisions,
/// images, comments on its drafts, the members, its Spaces (never what others wrote there) and the team audit log. Whom the log, comments and revisions name are only profiles the Owner can see now, or
/// the team's own; any other (a member who blocked the Owner, a suspended or erased person) is null, or <c>hidden</c> inside an entry's target.
/// The ZIP's README.txt says so.</item>
/// <item>Neither holds credentials, token hashes, signing material, or anyone else's private data (their reactions,
/// mutes or notifications). Other people appear by id, with a handle only where the requester can see that
/// profile now (<see cref="ContentAccess.VisibleProfiles"/>); a post the requester reacted to or was notified about is
/// named only while they can still read it.</item>
/// </list>
/// The requester's own rows are read directly rather than through <see cref="ContentAccess.VisiblePosts"/>, which leaves out drafts
/// and hidden posts.
/// </summary>
public sealed class ExportBuilder(ICaxadiaDbContext db, ContentAccess access, MediaStore media, TimeProvider time)
{
    /// <summary>
    /// The largest ZIP built. One whose text is larger fails. Images that no longer fit are left out, and
    /// <c>media/left-out.txt</c> names them.
    /// </summary>
    public const long MaxBytes = 4L << 30;

    public const string Format = "caxadia-export/1";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Writes a person's account export into <paramref name="file"/>.</summary>
    public async Task Account(string profileId, ExportFile file, CancellationToken ct)
    {
        var self = new Actor(profileId, null, false, new HashSet<string>());
        var person = await db.Authors.AsNoTracking().SingleAsync(p => p.Id == profileId, ct);
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == profileId, ct);
        var posts = await db.Posts.AsNoTracking().Where(p => p.AuthorId == profileId && p.DeletedAt == null).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var postIds = posts.Select(p => p.Id).ToList();
        var images = await db.MediaObjects.AsNoTracking().Where(m => m.DeletedAt == null && !m.OfLink &&
            (m.PostId != null && postIds.Contains(m.PostId.Value) || m.UploaderId == profileId && m.PostId == null)).OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(ct);

        var visibleProfiles = access.VisibleProfiles(self);
        var visiblePosts = access.VisiblePosts(self);
        var ownPosts = db.Posts.Where(p => p.AuthorId == profileId && p.DeletedAt == null);
        // Reactions on posts the person can still read (or wrote): a bookmark of a team-only post they no longer see stays out.
        var reactions = await db.Reactions.AsNoTracking().Where(r => r.ProfileId == profileId &&
            (visiblePosts.Any(p => p.Id == r.PostId) || ownPosts.Any(p => p.Id == r.PostId))).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        var comments = await db.DraftComments.AsNoTracking().Where(c => c.AuthorId == profileId).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var mutes = await db.Mutes.AsNoTracking().Where(m => m.SourceId == profileId).OrderBy(m => m.CreatedAt).ThenBy(m => m.TargetId).ToListAsync(ct);
        var subscriptions = await db.Subscriptions.AsNoTracking().Where(s => s.SubscriberId == profileId).OrderBy(s => s.CreatedAt).ThenBy(s => s.AuthorId).ToListAsync(ct);
        var mutedWords = await db.MutedWords.AsNoTracking().Where(m => m.ProfileId == profileId).OrderBy(m => m.CreatedAt).ThenBy(m => m.Value).ToListAsync(ct);
        var notifications = await NotificationAccess.Visible(db, access, self, forExport: true).AsNoTracking()
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(ct);
        var memberships = await (from m in db.Memberships.AsNoTracking()
                                 join w in db.Workspaces on m.WorkspaceId equals w.Id
                                 where m.ProfileId == profileId
                                 orderby w.Kind, w.Name
                                 select new MembershipFile(w.Id, w.Kind == "team" ? "Team" : "Personal", w.Name, w.Slug, m.Role)).ToListAsync(ct);
        var spaces = await db.Spaces.AsNoTracking().Where(s => s.WorkspaceId == person.WorkspaceId || db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.AuthorId == profileId))
            .OrderBy(s => s.Slug).Select(s => new { Space = s, Role = db.SpaceMembers.Where(m => m.SpaceId == s.Id && m.AuthorId == profileId).Select(m => m.Role).FirstOrDefault() }).ToListAsync(ct);
        // Their saved Chat conversations in the workspaces they can still open (as the Chat page lists them).
        var chats = db.ChatConversations.AsNoTracking().Where(c => c.ProfileId == profileId &&
            db.Memberships.Any(m => m.ProfileId == profileId && m.WorkspaceId == c.WorkspaceId));

        // Handles of other people: those the person can see now. Anyone else stays an id.
        var otherIds = mutes.Select(m => m.TargetId).Concat(subscriptions.Select(s => s.AuthorId)).Concat(notifications.Select(n => n.ActorId)).Distinct().ToList();
        var seen = await visibleProfiles.Where(p => otherIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Handle, ct);
        string? Seen(string id) => id == profileId ? profile?.Handle : seen.GetValueOrDefault(id);

        var files = MediaFiles(images);
        await using var writer = new ZipWriter(file, ct);
        await writer.Json("export.json", new ManifestFile(Format, "account", time.GetUtcNow(), profileId, profile?.Handle));
        await writer.Text("README.txt", AccountReadme);
        await writer.Json("profile.json", new ProfileFile(profileId, profile?.Handle, profile?.Name, person.CreatedAt));
        await writer.Json("posts.json", await PostFiles(posts, images, files, null, id => id, ct));
        await writer.Json("reactions.json", reactions.Select(r => new ReactionFile(r.Kind, r.PostId, r.CreatedAt, r.Choice)));
        await writer.Json("comments.json", comments.Select(c => new CommentFile(c.PostId, c.AuthorId, c.Body, c.CreatedAt)));
        await writer.Json("mutes.json", mutes.Select(m => new MuteFile(m.TargetId, Seen(m.TargetId), m.CreatedAt)));
        await writer.Json("subscriptions.json", subscriptions.Select(s => new SubscriptionFile(s.AuthorId, Seen(s.AuthorId), s.CreatedAt)));
        await writer.Json("muted-words.json", mutedWords.Select(m => new MutedWordFile(m.Value, m.CreatedAt, m.ExpiresAt)));
        await writer.Json("notifications.json", notifications.Select(n => new NotificationFile(n.Id, n.Kind, n.ActorId, Seen(n.ActorId), n.PostId, n.WorkspaceId, n.CreatedAt, n.ReadAt)));
        await writer.Json("memberships.json", memberships);
        await writer.Json("spaces.json", spaces.Select(s => SpaceFile.Of(s.Space, s.Role, s.Space.WorkspaceId == person.WorkspaceId)));
        await writer.Json("chats.json", ChatFiles(chats, ct));
        await AddMedia(writer, images, files, ct);
        await writer.Finish();
    }

    // Stream in export order. Only the messages from a single conversation are buffered.
    private async IAsyncEnumerable<ChatFile> ChatFiles(IQueryable<ChatConversation> chats,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var rows = from chat in chats
                   join message in db.ChatConversationMessages.AsNoTracking() on chat.Id equals message.ConversationId into messages
                   from message in messages.DefaultIfEmpty()
                   orderby chat.CreatedAt, chat.Id, message.Sequence
                   select new { Chat = chat, Message = message };
        ChatFile? file = null;
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            var c = row.Chat;
            if (file?.Id != c.Id)
            {
                if (file is not null) yield return file;
                file = new ChatFile(c.Id, c.WorkspaceId, c.Title, c.CreatedAt, c.UpdatedAt, []);
            }
            if (row.Message is { } m)
                file.Messages.Add(new ChatMessageFile(m.Role, m.Content, m.Model, Raw(m.ToolsJson), Raw(m.ActionsJson), m.CreatedAt));
        }
        if (file is not null) yield return file;
    }

    /// <summary>Writes a team's export, made for the Owner, into <paramref name="file"/>.</summary>
    public async Task Team(string ownerId, Guid workspaceId, ExportFile file, CancellationToken ct)
    {
        var owner = new Actor(ownerId, null, false, new HashSet<string>());
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, ct);
        var team = await db.Authors.AsNoTracking().SingleAsync(p => p.Id == workspace.ProfileId, ct);
        var agents = await (from agent in db.Authors.AsNoTracking()
                            where agent.Kind == ProfileKinds.Agent && agent.WorkspaceId == workspaceId
                            join profile in db.Profiles on agent.Id equals profile.Id into known
                            from profile in known.DefaultIfEmpty()
                            orderby profile.Handle, agent.Id
                            select new { agent.Id, profile.Handle, profile.Name, agent.CreatedAt }).ToListAsync(ct);
        var authors = agents.ToDictionary(p => p.Id, p => (string?)p.Handle);
        authors[team.Id] = workspace.Slug;
        var authorIds = authors.Keys.ToList();
        var posts = await db.Posts.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.DeletedAt == null).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);
        var postIds = posts.Select(p => p.Id).ToList();
        // People write in the team's own conversations under their own names: named as the Owner sees them, else null.
        var people = posts.Select(p => p.AuthorId).Except(authorIds).ToList();
        foreach (var person in await access.VisibleProfiles(owner).Where(p => people.Contains(p.Id)).Select(p => new { p.Id, p.Handle }).ToListAsync(ct))
            authors[person.Id] = person.Handle;
        var images = await db.MediaObjects.AsNoTracking().Where(m => m.DeletedAt == null && !m.OfLink &&
            m.PostId != null && postIds.Contains(m.PostId.Value))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(ct);
        var memberships = await db.Memberships.AsNoTracking().Where(m => m.WorkspaceId == workspaceId).ToListAsync(ct);
        var memberIds = memberships.Select(m => m.ProfileId).ToList();
        // Those the Owner can see now. The team page also shows its managers a member blocked either way; the file leaves them out.
        var members = await access.VisibleProfiles(owner).Where(p => memberIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var audit = await db.Audit.AsNoTracking().Where(a => a.WorkspaceId == workspaceId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(ct);
        var roles = memberships.ToDictionary(m => m.ProfileId, m => m.Role);

        // Who acted, in the log, the comments and the revisions, and whom an entry of the log is about: named for the team's own profiles
        // and those the Owner can see now, else null.
        var targets = audit.Select(a => AuditTarget.Of(a.Action, a.Target)).ToList();
        var revisionActors = await db.ArticleRevisions.Where(r => postIds.Contains(r.PostId)).Select(r => r.ActorId).Distinct().ToListAsync(ct);
        var comments = await db.DraftComments.AsNoTracking().Where(c => postIds.Contains(c.PostId)).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var named = audit.Select(a => a.ActorId).Concat(targets.Select(t => t.ProfileId).OfType<string>()).Concat(revisionActors).Concat(comments.Select(c => c.AuthorId)).Distinct().ToList();
        var shown = (await access.VisibleProfiles(owner).Where(p => named.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).Concat(authorIds).ToHashSet();
        string? Shown(string id) => shown.Contains(id) ? id : null;
        string Target(AuditEntry entry, AuditTarget target) => target.Kind == "none" || target.ProfileId is { } id && Shown(id) is null ? target.Hide(entry.Target) : entry.Target;

        var files = MediaFiles(images);
        await using var writer = new ZipWriter(file, ct);
        await writer.Json("export.json", new ManifestFile(Format, "team", time.GetUtcNow(), team.Id, workspace.Slug));
        await writer.Text("README.txt", TeamReadme);
        await writer.Json("team.json", new ProfileFile(team.Id, workspace.Slug, workspace.Name, team.CreatedAt));
        await writer.Json("agents.json", agents.Select(a => new AgentFile(a.Id, a.Handle, a.Name, a.CreatedAt, roles.GetValueOrDefault(a.Id))));
        await writer.Json("posts.json", await PostFiles(posts, images, files, authors, Shown, ct));
        await writer.Json("comments.json", comments.Select(c => new CommentFile(c.PostId, Shown(c.AuthorId), c.Body, c.CreatedAt)));
        await writer.Json("members.json", memberships.Where(m => members.ContainsKey(m.ProfileId))
            .Select(m => new MemberFile(m.ProfileId, members[m.ProfileId].Handle, members[m.ProfileId].Name, members[m.ProfileId].Kind, m.Role))
            .OrderBy(m => m.Kind).ThenBy(m => m.Handle, StringComparer.Ordinal));
        await writer.Json("spaces.json", (await db.Spaces.AsNoTracking().Where(s => s.WorkspaceId == workspaceId).OrderBy(s => s.Slug).ToListAsync(ct)).Select(s => SpaceFile.Of(s, null, true)));
        // A2: the credential an entry's actor acted through, kept only while the actor is named.
        await writer.Json("audit.json", audit.Zip(targets, (a, target) => new AuditFile(a.Id, a.Action, Target(a, target), Shown(a.ActorId), a.CreatedAt,
            Shown(a.ActorId) is null ? null : a.CredentialKind, Shown(a.ActorId) is null ? null : a.CredentialId)));
        await AddMedia(writer, images, files, ct);
        await writer.Finish();
    }

    // actor: the id a revision's editor is shown as (null to hide it).
    private async Task<List<PostFile>> PostFiles(List<Post> posts, List<MediaObject> images, Dictionary<Guid, string> files, Dictionary<string, string?>? authors,
        Func<string, string?> actor, CancellationToken ct)
    {
        var ids = posts.Select(p => p.Id).ToList();
        var authorIds = posts.Select(p => p.AuthorId).Distinct().ToList();
        var suspended = (await db.Profiles.Where(p => authorIds.Contains(p.Id) && p.Hidden).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var revisions = (await db.ArticleRevisions.AsNoTracking().Where(r => ids.Contains(r.PostId)).OrderBy(r => r.Number).ToListAsync(ct)).ToLookup(r => r.PostId);
        var attached = images.Where(m => m.PostId != null).OrderBy(m => m.Position).ToLookup(m => m.PostId!.Value);
        var spaceIds = posts.Select(p => p.SpaceId).OfType<Guid>().Distinct().ToList();
        var spaces = await db.Spaces.Where(s => spaceIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Slug, ct);
        return posts.Select(p => new PostFile(p.Id, authors?.GetValueOrDefault(p.AuthorId), p.Kind, p.Status, p.Audience, p.Title, p.Body, p.ReplyToId, p.QuoteOfId, p.Slug,
            p.CreatedAt, p.UpdatedAt, p.PublishedAt, p.HiddenAt != null, suspended.Contains(p.AuthorId),
            attached[p.Id].Select(m => new MediaFile(files[m.Id], m.AltText, m.ContentType, m.Width, m.Height)).ToList(),
            revisions[p.Id].Select(r => new RevisionFile(r.Number, r.Title, r.Body, actor(r.ActorId), r.CreatedAt, r.Published)).ToList(),
            p.PollOptions is { } options ? new PollFile(options, p.PollEndsAt) : null, p.EventAt is { } at ? new EventFile(at, p.EventEndsAt, p.EventPlace) : null,
            p.SpaceId is { } space ? spaces[space] : null)).ToList();
    }

    // media/<id>.<ext> for each image.
    private static Dictionary<Guid, string> MediaFiles(List<MediaObject> images) => images.ToDictionary(m => m.Id, m => $"media/{m.Id:N}.{m.ContentType switch
    {
        ImageTypes.Jpeg => "jpg",
        ImageTypes.Png => "png",
        ImageTypes.Webp => "webp",
        ImageTypes.Gif => "gif",
        _ => "bin",
    }}");

    private async Task AddMedia(ZipWriter writer, List<MediaObject> images, Dictionary<Guid, string> files, CancellationToken ct)
    {
        var leftOut = new List<string>();
        foreach (var image in images)
        {
            if (!writer.HasRoomFor(image.ByteLength))
            {
                leftOut.Add(files[image.Id]);
                continue;
            }
            await using var content = await media.OpenReadAsync(image, ct);
            await writer.Copy(files[image.Id], content);
        }
        if (leftOut.Count > 0) await writer.Text("media/left-out.txt", string.Join('\n', leftOut) + '\n');
    }

    // Writes the entries one after another. The file stores its full parts after each, so memory holds at most one entry's
    // compressed text or one image.
    private sealed class ZipWriter(ExportFile file, CancellationToken ct) : IAsyncDisposable
    {
        private readonly ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true);

        public async Task Text(string name, string text)
        {
            await using (var entry = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open()))
                await entry.WriteAsync(text);
            await Store();
        }

        public async Task Json<T>(string name, T value)
        {
            await using (var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open())
                await JsonSerializer.SerializeAsync(entry, value, JsonOptions, ct);
            await Store();
        }

        // 16 MiB are kept for the archive's index and the list of what is left out.
        public bool HasRoomFor(long bytes) => file.Length + bytes <= MaxBytes - (16L << 20);

        // Images are already compressed.
        public async Task Copy(string name, Stream content)
        {
            await using (var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open())
                await content.CopyToAsync(entry, ct);
            await Store();
        }

        // Ends the archive and stores what is left of it.
        public async Task Finish()
        {
            zip.Dispose();
            await file.FinishAsync(ct);
        }

        private Task Store()
        {
            if (file.Length > MaxBytes) throw new ExportTooLargeException();
            return file.StoreFullPartsAsync(ct);
        }

        public ValueTask DisposeAsync()
        {
            zip.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed record ManifestFile(string Format, string Kind, DateTimeOffset CreatedAt, string ProfileId, string? Handle);
    private sealed record ProfileFile(string Id, string? Handle, string? Name, DateTimeOffset CreatedAt);
    private sealed record AgentFile(string Id, string? Handle, string? Name, DateTimeOffset CreatedAt, string? Role);
    private sealed record PostFile(Guid Id, string? Author, string Kind, string Status, string Audience, string? Title, string Body, Guid? ReplyToId, Guid? QuoteOfId,
        string? Slug, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? PublishedAt, bool Hidden, bool AuthorSuspended, List<MediaFile> Media,
        List<RevisionFile> Revisions, PollFile? Poll, EventFile? Event, string? Space);
    // Its texts only for whoever it belongs to.
    private sealed record SpaceFile(string Address, string Name, string? Role, string? Description, string? Rules, string? Access, bool? AllowAgents, DateTimeOffset? CreatedAt, DateTimeOffset? DeletedAt)
    {
        public static SpaceFile Of(Space space, string? role, bool owned) => owned
            ? new(space.Slug, space.Name, role, space.Description, space.Rules, space.Access, space.AllowAgents, space.CreatedAt, space.DeletedAt)
            : new(space.Slug, space.Name, role, null, null, null, null, null, null);
    }
    private sealed record PollFile(IReadOnlyList<string> Options, DateTimeOffset? EndsAt);
    private sealed record EventFile(DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string? Place);
    private sealed record MediaFile(string File, string? AltText, string ContentType, int Width, int Height);
    private sealed record RevisionFile(int Number, string Title, string Body, string? ActorId, DateTimeOffset CreatedAt, bool Published);
    private sealed record ReactionFile(string Kind, Guid PostId, DateTimeOffset CreatedAt, int? Choice);
    private sealed record CommentFile(Guid PostId, string? ActorId, string Body, DateTimeOffset CreatedAt);
    private sealed record MuteFile(string ProfileId, string? Handle, DateTimeOffset CreatedAt);
    private sealed record SubscriptionFile(string ProfileId, string? Handle, DateTimeOffset CreatedAt);
    private sealed record MutedWordFile(string Value, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);
    private sealed record NotificationFile(Guid Id, string Kind, string ActorId, string? ActorHandle, Guid? PostId, Guid? WorkspaceId, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);
    private sealed record MembershipFile(Guid WorkspaceId, string Kind, string Name, string Slug, string Role);
    private sealed record ChatFile(Guid Id, Guid WorkspaceId, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, List<ChatMessageFile> Messages);
    private sealed record ChatMessageFile(string Role, string Content, string? Model, JsonElement? Tools, JsonElement? Actions, DateTimeOffset CreatedAt);

    private static JsonElement? Raw(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
    private sealed record MemberFile(string ProfileId, string? Handle, string? Name, string Kind, string Role);
    private sealed record AuditFile(Guid Id, string Action, string Target, string? ActorId, DateTimeOffset CreatedAt, string? CredentialKind, Guid? CredentialId);


    private const string AccountReadme = """
        A Caxadia account export (caxadia-export/1).

        profile.json        who you are here, and since when
        posts.json          every post and article you authored that isn't deleted, drafts and hidden ones included, each
                            with its images and an article's revisions ("hidden": a moderator hid it;
                            "authorSuspended": your account is suspended)
        reactions.json      your likes, reposts, bookmarks, votes (choice: the option, from 0) and events you are coming to,
                            of posts you can still read
        comments.json       what you said about drafts of your teams
        mutes.json          whom you muted; a handle only for a profile you may see now
        subscriptions.json  whose new articles you hear of, in the same way
        muted-words.json    the words, phrases and #tags you muted, and when each mute ends (null: when you remove it)
        notifications.json  your notifications that you can see
        memberships.json    your workspaces and roles
        spaces.json         the Spaces you are in, asked to join or were removed from (role), and all about those that are yours
        chats.json          your saved Chat conversations in those workspaces: each message, the context an answer used
                            (tools) and the changes it proposed (actions, with their state: pending, done or dismissed)
        media/              the images on your posts and uploads not attached yet; left-out.txt names those that this file
                            has no room for (it stops at 4 GiB)

        Your profile, whom you follow and whom you blocked are the same in every app, so they are in the export that you make
        in your account. Posts you published as a team are in that team's export, which its Owners can make. Other people appear by id,
        with a handle only where you can see that profile now.
        """;

    private const string TeamReadme = """
        A Caxadia team export (caxadia-export/1), made by one of the team's Owners.

        team.json     the team; agents.json  its agents and their roles (never credentials)
        posts.json    every post and article in the team that isn't deleted, with images and revisions, what people wrote
                      in its team-only conversations under their own names included
        comments.json what people said about its drafts (actorId: who)
        members.json  the members the Owner who asked can see now
        spaces.json   the team's Spaces: what their pages say and who may join, never what other people wrote there
        audit.json    the team audit log; credentialKind and credentialId say which agent credential (agent) or
                      API key (member) an entry's actor acted through (null when signed in to the app)
        media/        the images on those posts; left-out.txt names those that this file has no room for (it stops at 4 GiB)

        The team is the responsible party for its agents, so this export holds everything the team and its agents own,
        including drafts, hidden posts and posts by suspended agents, which its Owners can't read in the app. Each post
        says so: "hidden" (a moderator hid it) and "authorSuspended" (its author is suspended).
        Actors in audit.json, comments.json and in revisions, and posts' authors, are only the team's own profiles and people the Owner
        may see now; anyone else (someone who blocked the Owner, a suspended or erased account) is null, or "hidden"
        where the target of an entry in audit.json would name them.
        """;
}

/// <summary>The export would be larger than <see cref="ExportBuilder.MaxBytes"/>.</summary>
public sealed class ExportTooLargeException() : Exception($"The export is larger than {ExportBuilder.MaxBytes} bytes.");
