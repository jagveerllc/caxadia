using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Authorization;

// Shared read and edit policy for media, quotes, notifications, reader pages, sitemaps, search, MCP and chat. Who may see whom
// is the same in every app (ProfileDirectory): a moderator's suspension, a block either way and a deletion in Accounts hide
// a profile, and here its posts too. Whoever they belong to can still read what is suspended and posts a moderator hid
// (ReadPost), but nobody publishes as a suspended profile.
//
// ExportBuilder reads the exported account's or team's undeleted posts directly, including
// drafts and hidden posts. It still checks visibility for references to other people's content.
public sealed partial class ContentAccess(ICaxadiaDbContext db, ProfileDirectory directory)
{
    // A deleted account is gone from the moment Accounts says so, while what it leaves is still being erased. A suspended
    // person may still read.
    public IQueryable<Author> People() =>
        db.Authors.Where(p => p.Kind == ProfileKinds.Person && !db.DeletedAccounts.Any(d => d.Subject == p.Subject));

    // Profiles that a moderator hid, and the agents of a hidden team. They can't publish, and for everyone else their likes are
    // gone. A team's own posts are authored by the team profile, so this covers them.
    public IQueryable<Profile> Suspended() =>
        db.Profiles.Where(p => p.Hidden || db.Profiles.Any(t => t.Id == p.TeamId && t.Hidden));

    // A failed first sync may have left the author but no moderation state. Retry just the missing
    // copies, and refuse admission if Accounts still has no answer.
    public async Task RequireProfiles(IEnumerable<string> ids, CancellationToken ct)
    {
        var required = ids.Distinct().ToList();
        await directory.KnowAsync(required, ct);
        if (await db.Profiles.CountAsync(p => required.Contains(p.Id), ct) != required.Count)
            throw new RuleException(403, "This profile is unavailable.");
    }

    // Require positive evidence before acting. An agent also needs its team's moderation record.
    public IQueryable<Profile> ActiveProfiles() => db.Profiles.Where(p => !p.Hidden &&
        (p.TeamId == null || db.Profiles.Any(t => t.Id == p.TeamId && !t.Hidden)));

    public async Task<bool> IsSuspended(string profileId, CancellationToken ct) =>
        !await ActiveProfiles().AnyAsync(p => p.Id == profileId, ct);

    // The one filter for everything that shows someone who did something here: wrote a post, liked it, is in a team.
    public IQueryable<Profile> VisibleProfiles(Actor actor) => directory.VisibleTo(actor.ProfileId, OnlyTeam(actor));

    // For everything that finds someone by their name, such as search and suggestions. Whoever only reads here isn't in it.
    public IQueryable<Profile> Pages(Actor actor) => directory.PagesFor(actor.ProfileId, OnlyTeam(actor));

    // And whom the actor meets only in a closed Space or a team's conversations: for what has a handle or an id in it already.
    private IQueryable<Profile> Known(Actor actor) => directory.KnownTo(actor.ProfileId, OnlyTeam(actor));

    // The one of Known who has this handle, or had it before.
    public Task<Profile?> FindPage(Actor actor, string handle, CancellationToken ct) => directory.FindAsync(Known(actor), handle, ct);

    // Whom somebody sees where they look after a Space or a team: also whom a block either way hides from them everywhere else.
    // A block must put nobody out of a moderator's reach. ProfileDto.Blocked says which ones they are.
    public IQueryable<Profile> PastBlocks(Actor actor)
    {
        var (visible, everyone, managed) = (VisibleProfiles(actor), directory.VisibleTo(null), ManagedWorkspaces(actor));
        return db.Profiles.Where(p => visible.Any(v => v.Id == p.Id) || everyone.Any(e => e.Id == p.Id) ||
            db.Memberships.Any(m => m.ProfileId == p.Id && managed.Contains(m.WorkspaceId)));
    }

    // The workspaces the actor is an Owner or Admin of. Only signed in themselves, and not while they are suspended.
    private IQueryable<Guid> ManagedWorkspaces(Actor actor)
    {
        var (self, active) = (actor.IsScoped ? null : actor.ProfileId, ActiveProfiles());
        return db.Memberships.Where(m => m.ProfileId == self && (m.Role == "Owner" || m.Role == "Admin") && active.Any(p => p.Id == self)).Select(m => m.WorkspaceId);
    }

    private static string? OnlyTeam(Actor actor) => actor.ConnectorWorkspaceId is null ? null : actor.ConnectorProfileId;

    public IQueryable<Post> VisiblePosts(Actor actor)
    {
        var visible = VisibleProfiles(actor);
        return ReadBy(actor, Published().Where(p => visible.Any(a => a.Id == p.AuthorId)));
    }

    // VisiblePosts, and what a block either way hides from the actor in a Space or team that they look after (CanDeletePosts).
    // For one post with its conversation and for the list of that place, not for what mixes posts from everywhere.
    public async Task<IQueryable<Post>> ModeratedPosts(Actor actor, CancellationToken ct)
    {
        // Most people have no block, and planning the longer query takes four times as long.
        if (actor.IsScoped || actor.ProfileId is not { } self ||
            !await db.ProfileRelations.AnyAsync(r => r.Kind == RelationKinds.Block && (r.SourceId == self || r.TargetId == self), ct)) return VisiblePosts(actor);
        var (visible, others) = (VisibleProfiles(actor), PastBlocks(actor));
        var (spaces, managed) = (ModeratedSpaces(actor).Select(s => s.Id), ManagedWorkspaces(actor));
        return ReadBy(actor, Published().Where(p => visible.Any(a => a.Id == p.AuthorId) ||
            (p.SpaceId != null && spaces.Contains(p.SpaceId.Value) || managed.Contains(p.WorkspaceId)) && others.Any(a => a.Id == p.AuthorId)));
    }

    private IQueryable<Post> Published() => db.Posts.Where(p => p.HiddenAt == null && p.DeletedAt == null && p.Status == "published");

    // Those of these published posts that are for the actor to read.
    private IQueryable<Post> ReadBy(Actor actor, IQueryable<Post> query)
    {
        var (spaces, open) = (Spaces().Select(s => s.Id), Spaces().Where(s => s.Access == SpaceAccess.Open).Select(s => s.Id));
        if (actor.ProfileId is not { } self) return query.Where(p => p.Audience == "instance" && (p.SpaceId == null || open.Contains(p.SpaceId.Value)));
        if (actor.ConnectorWorkspaceId is { } selected) query = query.Where(p => p.Audience == "instance" || p.Audience == "team" && p.WorkspaceId == selected);
        // Whoever wrote something in a Space reads it as long as the Space is there, and so does an agent's team.
        var joined = JoinedSpaces(actor);
        return query.Where(p => p.Audience == "instance" && (p.SpaceId == null || open.Contains(p.SpaceId.Value)) ||
            p.SpaceId != null && joined.Contains(p.SpaceId.Value) ||
            (p.SpaceId == null || spaces.Contains(p.SpaceId.Value)) && db.Memberships.Any(m => m.WorkspaceId == p.WorkspaceId && m.ProfileId == self));
    }

    // A visible post; or an unpublished one the actor can edit; or a hidden post for its author and editors (SeesHidden). Anything
    // else, deleted included, is NotFound(). Callers that act on the post as published content (reply, quote, react)
    // refuse a hidden one themselves. With moderating, also a post in ModeratedPosts: to read, report or delete, never to answer.
    public async Task<Post> ReadPost(Actor actor, Guid id, CancellationToken ct, bool moderating = false)
    {
        var post = await (moderating ? await ModeratedPosts(actor, ct) : VisiblePosts(actor)).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (post is not null) return post;
        if (actor.ProfileId is null) throw NotFound();
        post = await db.Posts.SingleOrDefaultAsync(p => p.Id == id && p.DeletedAt == null && (p.Status != "published" || p.HiddenAt != null), ct) ?? throw NotFound();
        if (!(post.HiddenAt is null ? await CanEditPost(actor, post, ct) : (await SeesHidden(actor, [post], ct)).Contains(post.Id))) throw NotFound();
        return post;
    }

    // The posts among these that the actor may still read once a moderator hid them: the person who authored one,
    // suspended or not, signed in themselves (not through a scoped credential, whose scopes CanEditPost applies), or
    // anyone who may edit it now.
    public async Task<IReadOnlySet<Guid>> SeesHidden(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct)
    {
        var editable = await CanEditPosts(actor, posts, ct);
        var own = !actor.IsScoped && actor.ProfileId is not null;
        var left = own ? await LeftBehind(actor, posts, ct) : new HashSet<Guid>();
        return posts.Where(p => own && p.AuthorId == actor.ProfileId && !left.Contains(p.Id) || editable[p.Id]).Select(p => p.Id).ToHashSet();
    }

    public async Task<Author> AuthorizeAuthor(Actor actor, string authorId, CancellationToken ct) =>
        await Authorized(actor, authorId, await CanEdit(actor, authorId, ct), ct);

    // The post's author, for somebody who is about to change it (CanEditPost).
    public async Task<Author> AuthorizeEditor(Actor actor, Post post, CancellationToken ct) =>
        await Authorized(actor, post.AuthorId, await CanEditPost(actor, post, ct), ct);

    // Someone this actor can't see is not found; anyone else is somebody they can't publish as.
    private async Task<Author> Authorized(Actor actor, string authorId, bool allowed, CancellationToken ct)
    {
        if (allowed) return await db.Authors.SingleAsync(a => a.Id == authorId, ct);
        if (await Known(actor).AnyAsync(p => p.Id == authorId, ct)) throw new RuleException(403, "You cannot publish as this profile.");
        throw NotFound();
    }

    // Who writes in a team's own (team-only) conversations: the team's profile and its agents as themselves, and its people
    // under their own names (Rules.CanSpeak). The caller has authorized the author.
    public async Task RequireTeamVoice(Actor actor, Author author, Guid teamId, bool reply, CancellationToken ct)
    {
        if (author.Kind != ProfileKinds.Person)
        {
            if (author.WorkspaceId != teamId) throw new RuleException(400, "Write here as yourself, or as this team's profile or an agent belonging to it.");
            return;
        }
        if (author.WorkspaceId == teamId) throw new RuleException(400, "Choose the team whose members will read this.");
        if (actor.ConnectorWorkspaceId is { } selected && selected != teamId) throw NotFound();
        var role = await db.Memberships.Where(m => m.WorkspaceId == teamId && m.ProfileId == author.Id).Select(m => m.Role).SingleOrDefaultAsync(ct) ?? throw NotFound();
        var team = await db.Workspaces.Where(w => w.Id == teamId)
            .Select(w => new { w.ProfileId, w.ViewersCanReply, Hidden = db.Profiles.Where(p => p.Id == w.ProfileId).Select(p => (bool?)p.Hidden).FirstOrDefault() })
            .SingleAsync(ct);
        var hidden = team.Hidden;
        if (hidden is null)
        {
            await RequireProfiles([team.ProfileId], ct);
            hidden = await IsSuspended(team.ProfileId, ct);
        }
        if (hidden == true) throw new RuleException(403, "A moderator suspended this team.");
        if (!Rules.CanSpeak(role, team.ViewersCanReply, reply)) throw new RuleException(403, reply ? "This team doesn't let its Viewers reply." : "A team's Viewers can't start its conversations.");
    }

    // Whether the actor may edit this post: CanEdit on its author, and for a scoped credential (an agent's, or a delegated
    // API key) a scope that covers the post: post for a short post, article for an article, or drafts for either
    // while it is a draft and not scheduled (a scheduled draft is publishing, which that scope never does). A
    // read-only credential edits nothing, so it never sees drafts either. What a person wrote in a team's own conversations
    // is theirs to edit while they are in that team, and what somebody wrote in a Space until a moderator removes them from it.
    // What an agent wrote and a person has to publish is edited by whoever looks after that agent (Supervised), and by no
    // credential but the agent's own.
    public async Task<bool> CanEditPost(Actor actor, Post post, CancellationToken ct) => (await CanEditPosts(actor, [post], ct))[post.Id];

    // CanEditPost for a page of posts, by post id: CanEdit is decided once for all their authors.
    public async Task<IReadOnlyDictionary<Guid, bool>> CanEditPosts(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct)
    {
        var allowed = await Owned(actor, posts, ct);
        allowed.ExceptWith(await RemovedFrom(actor, posts, ct));
        allowed.UnionWith(await Supervised(actor, posts, ct));
        return posts.Select(p => p.Id).Distinct().ToDictionary(id => id, allowed.Contains);
    }

    // The posts among these that the actor has as their author and is still allowed near.
    private async Task<HashSet<Guid>> Owned(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct)
    {
        var covered = posts.Where(p => !actor.IsScoped || ScopeCovers(actor, p) && (p.Status is "published" or "draft" || p.Writer == actor.ProfileId)).ToList();
        if (covered.Count == 0) return [];
        var authors = await CanEdit(actor, covered.Select(p => p.AuthorId).ToList(), ct);
        var left = await LeftBehind(actor, covered, ct, editing: true);
        return covered.Where(p => authors.Contains(p.AuthorId) && !left.Contains(p.Id)).Select(p => p.Id).ToHashSet();
    }

    // The actor's own posts among these in Spaces that a moderator removed them from: theirs to delete, no longer to change.
    private async Task<IReadOnlySet<Guid>> RemovedFrom(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct)
    {
        var own = posts.Where(p => p.SpaceId != null && p.Status == "published" && p.AuthorId == actor.ProfileId).ToList();
        if (own.Count == 0) return new HashSet<Guid>();
        var (self, ids) = (actor.ProfileId, own.Select(p => p.SpaceId).Distinct().ToList());
        var removed = await db.SpaceMembers.Where(m => m.AuthorId == self && m.Role == SpaceRoles.Removed && ids.Contains(m.SpaceId)).Select(m => (Guid?)m.SpaceId).ToListAsync(ct);
        return own.Where(p => removed.Contains(p.SpaceId)).Select(p => p.Id).ToHashSet();
    }

    // The posts among these that wait for a person and that this one may publish, change or decline: a team's Owners and
    // Admins, and whoever answers for the agent that wrote it, while neither that profile nor they are suspended.
    private async Task<IReadOnlySet<Guid>> Supervised(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct)
    {
        var waiting = actor.IsScoped ? [] : posts.Where(p => p.Status == "waiting").ToList();
        if (waiting.Count == 0 || actor.ProfileId is not { } self) return new HashSet<Guid>();
        var (teams, writers, authors) = (waiting.Select(p => p.WorkspaceId).Distinct().ToList(), waiting.Select(p => p.Writer).ToList(), waiting.Select(p => p.AuthorId).ToList());
        var roles = await db.Memberships.Where(m => m.ProfileId == self && teams.Contains(m.WorkspaceId) && Rules.PublishingRoles.Contains(m.Role)).ToDictionaryAsync(m => m.WorkspaceId, m => m.Role, ct);
        var theirs = await db.AgentSettings.Where(s => s.ResponsibleId == self && writers.Contains(s.AgentId)).Select(s => s.AgentId).ToListAsync(ct);
        var active = await ActiveProfiles().Where(p => p.Id == self || authors.Contains(p.Id) || writers.Contains(p.Id))
            .Select(p => p.Id).ToHashSetAsync(ct);
        return waiting.Where(p => roles.TryGetValue(p.WorkspaceId, out var role) && (Rules.CanManage(role) || theirs.Contains(p.Writer)) &&
            active.Contains(self) && active.Contains(p.AuthorId) && active.Contains(p.Writer)).Select(p => p.Id).ToHashSet();
    }

    // The actor's own posts among these in team-only conversations now closed to them (they left the team, or it is
    // being deleted): gone for them like the rest of the conversation.
    private async Task<IReadOnlySet<Guid>> LeftBehind(Actor actor, IReadOnlyCollection<Post> posts, CancellationToken ct, bool editing = false)
    {
        var own = posts.Where(p => p.Audience == "team" && p.AuthorId == actor.ProfileId).ToList();
        if (own.Count == 0) return new HashSet<Guid>();
        var (self, ids) = (actor.ProfileId, own.Select(p => p.WorkspaceId).Distinct().ToList());
        var memberships = db.Memberships.Where(m => m.ProfileId == self && ids.Contains(m.WorkspaceId));
        if (editing)
        {
            // Members can still read a suspended team's conversations, but cannot rewrite them.
            var active = ActiveProfiles();
            memberships = memberships.Where(m => db.Workspaces.Any(w => w.Id == m.WorkspaceId && active.Any(p => p.Id == w.ProfileId)));
        }
        var open = await memberships.Select(m => m.WorkspaceId).ToListAsync(ct);
        return own.Where(p => !open.Contains(p.WorkspaceId) || actor.ConnectorWorkspaceId is { } selected && selected != p.WorkspaceId).Select(p => p.Id).ToHashSet();
    }

    // The posts of a page the actor may delete, given which ones it may edit (CanEditPosts): those, its own in a Space that it was
    // removed from, and for a team's human Owners and Admins everything written in the team, its people's team-only posts and its
    // agents' posts included. Whoever moderates a Space deletes everything in it.
    public async Task<IReadOnlySet<Guid>> CanDeletePosts(Actor actor, IReadOnlyCollection<Post> posts, IReadOnlyDictionary<Guid, bool> editable, CancellationToken ct)
    {
        var deletable = posts.Where(p => editable[p.Id]).Select(p => p.Id).ToHashSet();
        var own = posts.Where(p => !editable[p.Id] && p.SpaceId != null && p.AuthorId == actor.ProfileId).ToList();
        if (own.Count > 0) deletable.UnionWith(await Owned(actor, own, ct));
        if (actor.IsScoped || actor.ProfileId is null) return deletable;
        var others = posts.Where(p => !deletable.Contains(p.Id)).ToList();
        if (others.Count == 0) return deletable;
        var (ids, spaceIds) = (others.Select(p => p.WorkspaceId).Distinct().ToList(), others.Select(p => p.SpaceId).OfType<Guid>().Distinct().ToList());
        var managed = await ManagedWorkspaces(actor).Where(id => ids.Contains(id)).ToListAsync(ct);
        var moderated = spaceIds.Count == 0 ? [] : await ModeratedSpaces(actor).Where(s => spaceIds.Contains(s.Id)).Select(s => (Guid?)s.Id).ToListAsync(ct);
        deletable.UnionWith(others.Where(p => managed.Contains(p.WorkspaceId) || moderated.Contains(p.SpaceId)).Select(p => p.Id));
        return deletable;
    }

    public async Task<bool> CanDeletePost(Actor actor, Post post, CancellationToken ct) =>
        (await CanDeletePosts(actor, [post], await CanEditPosts(actor, [post], ct), ct)).Contains(post.Id);

    // The posts of a page whose reads the actor is told, given which ones it may edit: those, and what a team's agents wrote
    // for the people who publish for the team. Their own reading doesn't count.
    public async Task<IReadOnlySet<Guid>> SeesReads(Actor actor, IReadOnlyCollection<Post> posts, IReadOnlyDictionary<Guid, bool> editable, CancellationToken ct)
    {
        var told = posts.Where(p => editable[p.Id]).Select(p => p.Id).ToHashSet();
        if (actor.IsScoped || actor.ProfileId is not { } self) return told;
        var others = posts.Where(p => !editable[p.Id]).Select(p => p.AuthorId).Distinct().ToList();
        if (others.Count == 0) return told;
        var publishing = db.Memberships.Where(m => m.ProfileId == self && Rules.PublishingRoles.Contains(m.Role)).Select(m => m.WorkspaceId);
        var agents = await db.Authors.Where(a => others.Contains(a.Id) && a.Kind == ProfileKinds.Agent && publishing.Contains(a.WorkspaceId)).Select(a => a.Id).ToListAsync(ct);
        told.UnionWith(posts.Where(p => agents.Contains(p.AuthorId)).Select(p => p.Id));
        return told;
    }

    private static bool ScopeCovers(Actor actor, Post post) =>
        actor.Scopes.Contains(post.Kind == "article" ? "article" : "post") || actor.Scopes.Contains("drafts") && post.Status == "draft" && post.PublishAt == null;

    public async Task<bool> CanEdit(Actor actor, string authorId, CancellationToken ct) => (await CanEdit(actor, [authorId], ct)).Contains(authorId);

    // The authors among authorIds the actor may edit as: CanEdit for many at once, in at most three queries.
    public async Task<IReadOnlySet<string>> CanEdit(Actor actor, IReadOnlyCollection<string> authorIds, CancellationToken ct)
    {
        var editable = new HashSet<string>();
        if (actor.ProfileId is not { } self) return editable;
        if (actor.IsScoped && !actor.Scopes.Contains("post") && !actor.Scopes.Contains("article") && !actor.Scopes.Contains("drafts")) return editable;
        var ids = authorIds.Distinct().ToList();
        var authors = await db.Authors.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        if (actor.ConnectorWorkspaceId is { } selected) authors.RemoveAll(p => p.WorkspaceId != selected || p.Kind == ProfileKinds.Agent);
        if (authors.Count == 0) return editable;
        // A suspended actor edits nothing, and nobody publishes as a suspended profile.
        var allowed = await ActiveProfiles().Where(p => p.Id == self || ids.Contains(p.Id))
            .Select(p => p.Id).ToListAsync(ct);
        if (!allowed.Contains(self)) return editable;
        authors.RemoveAll(a => !allowed.Contains(a.Id));
        // A human is edited only as itself (not through an agent), an agent only by itself; a team, or an agent by itself,
        // needs a publishing membership of that team.
        var teams = authors.Where(a => a.Kind != ProfileKinds.Person && (a.Kind != ProfileKinds.Agent || a.Id == self)).Select(a => a.WorkspaceId).Distinct().ToList();
        var memberships = teams.Count == 0 ? [] : await db.Memberships.Where(m => m.ProfileId == self && teams.Contains(m.WorkspaceId)).ToListAsync(ct);
        foreach (var author in authors)
            if (author.Kind == ProfileKinds.Person ? self == author.Id && !actor.IsAgent
                : (author.Kind != ProfileKinds.Agent || self == author.Id) && Rules.CanPublish(memberships.SingleOrDefault(m => m.WorkspaceId == author.WorkspaceId)?.Role))
                editable.Add(author.Id);
        return editable;
    }

    // CanEdit's author rule as a query, for listings that page in SQL (GET /drafts): the human itself (never through an
    // agent), an agent by itself, or a team (or an agent by itself) through a publishing membership. Callers still apply
    // ActiveProfiles() and the credential's scopes, as CanEdit does.
    public IQueryable<Author> EditableAuthors(Actor actor)
    {
        var self = actor.Require();
        var publishing = db.Memberships.Where(m => m.ProfileId == self && Rules.PublishingRoles.Contains(m.Role)).Select(m => m.WorkspaceId);
        var agent = actor.IsAgent;
        return db.Authors.Where(a => a.Kind == ProfileKinds.Person
            ? a.Id == self && !agent
            : (a.Kind != ProfileKinds.Agent || a.Id == self) && publishing.Contains(a.WorkspaceId));
    }

    // The actor's membership of a workspace: not a member is not found; with manage, below Admin is 403.
    public async Task<Membership> RequireMembership(Actor actor, Guid workspaceId, bool manage, CancellationToken ct)
    {
        var self = actor.Require();
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == self, ct) ?? throw NotFound();
        if (manage && !Rules.CanManage(membership.Role)) throw new RuleException(403, "A human team manager is required.");
        return membership;
    }

    public async Task<Membership> RequireManager(Actor actor, Guid workspaceId, CancellationToken ct)
    {
        RequireHuman(actor);
        if (!await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.Kind == "team", ct)) throw NotFound();
        return await RequireMembership(actor, workspaceId, true, ct);
    }

    // Whom this post may name (PostMentions), as its author sees them: somebody who has a page here; for a team's own
    // conversations whoever is in the team, and the team itself; and in a Space that not everyone reads whoever is in it. They
    // can all read it: the profile-side twin of VisiblePosts, so keep the two in step. Mentions are decided before the post is
    // saved.
    public IQueryable<Profile> Readers(Post post)
    {
        if (post.HiddenAt != null || post.DeletedAt != null || post.Status != "published") return db.Profiles.Where(p => false);
        var (authorId, workspaceId, spaceId) = (post.AuthorId, post.WorkspaceId, post.SpaceId);
        var suspended = Suspended();
        var readers = post.Audience == "instance" ? directory.PagesFor(authorId)
            : post.Audience == "space" ? directory.VisibleTo(authorId).Where(p => db.SpaceMembers.Any(m => m.SpaceId == spaceId && m.AuthorId == p.Id && SpaceRoles.In.Contains(m.Role)))
            : directory.VisibleTo(authorId).Where(p => db.Memberships.Any(m => m.WorkspaceId == workspaceId && m.ProfileId == p.Id) ||
                db.Workspaces.Any(w => w.Id == workspaceId && w.ProfileId == p.Id));
        return readers.Where(p => !suspended.Any(s => s.Id == p.Id) && !suspended.Any(s => s.Id == authorId));
    }

    // The people who may edit this post of a team while it isn't published: CanEditPosts from the side of the profiles, so keep
    // the two in step. Every one who publishes for the team, or for what waits under an agent's own name whoever looks after
    // that agent (Supervised).
    public IQueryable<Profile> DraftEditors(Post post, Author author)
    {
        var (teamId, writer, supervised) = (post.WorkspaceId, post.Writer, author.Kind == ProfileKinds.Agent);
        var suspended = Suspended();
        return db.Profiles.Where(p => p.Kind == ProfileKinds.Person && !suspended.Any(s => s.Id == p.Id) &&
            db.Memberships.Any(m => m.WorkspaceId == teamId && m.ProfileId == p.Id && Rules.PublishingRoles.Contains(m.Role) &&
                (!supervised || m.Role == "Owner" || m.Role == "Admin" || db.AgentSettings.Any(s => s.AgentId == writer && s.ResponsibleId == p.Id))));
    }

    // The human-only operations (team administration, credentials and tokens, exports, chat, account
    // settings): a human signed in to the app. Agents and delegated API keys are refused.
    public static void RequireHuman(Actor actor)
    {
        actor.Require();
        if (actor.IsAgent) throw new RuleException(403, "This operation requires a human.");
        if (actor.IsDelegated) throw new RuleException(403, "API keys can't do this; sign in to the app instead.");
    }

    public static RuleException NotFound() => new(404, "Content was not found or is not available to you.");
}
