using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Scale;

// The post and profile projections as they were before they were batched: one post or profile
// at a time, every count and check its own query. ViewEquivalenceTests compares the batched PostViews/ProfileViews with
// this, field by field, for every kind of viewer, so batching can't change a single visibility decision. It carries its
// own copy of the per-item edit checks (CanEdit, CanEditPost, SeesHidden) too, because ContentAccess now answers
// those through its batched forms. Only ContentAccess's query filters (VisiblePosts, VisibleProfiles, Suspended)
// are shared. Don't "fix" this file to follow later changes: it is the baseline.
public sealed class ReferenceViews(ICaxadiaDbContext db, ContentAccess access, MediaUrls urls, Site site)
{
    public Task<PostDto> View(Post p, Actor actor) => View(p, actor, true);

    public async Task<PostDto[]> Views(IEnumerable<Post> posts, Actor actor)
    {
        var result = new List<PostDto>();
        foreach (var post in posts) result.Add(await View(post, actor));
        return result.ToArray();
    }

    // PostViews.View
    private async Task<PostDto> View(Post p, Actor actor, bool embedQuote)
    {
        var ct = CancellationToken.None;
        var author = await db.Authors.SingleAsync(a => a.Id == p.AuthorId, ct);
        var reactions = await db.Reactions.Where(r => r.PostId == p.Id).ToListAsync(ct);
        // The one intended change (made with the batching): likes and reposts by suspended profiles no longer count.
        // ViewEquivalenceTests checks it on its own.
        var inactive = await access.Suspended().Select(i => i.Id).ToListAsync(ct);
        var view = new PostDto(p.Id, await Profile(author.Id, actor), p.WorkspaceId, p.Body, p.Title, p.Kind, p.Audience, p.Status, p.ReplyToId, p.CreatedAt, p.UpdatedAt,
            reactions.Count(r => r.Kind == "like" && !inactive.Contains(r.ProfileId)), reactions.Count(r => r.Kind == "repost" && !inactive.Contains(r.ProfileId)), await (await access.ModeratedPosts(actor, ct)).CountAsync(r => r.ReplyToId == p.Id, ct),   // changed later (looking after Spaces and teams)
           
            reactions.Any(r => r.Kind == "like" && r.ProfileId == actor.ProfileId), reactions.Any(r => r.Kind == "repost" && r.ProfileId == actor.ProfileId), !actor.IsDelegated && reactions.Any(r => r.Kind == "bookmark" && r.ProfileId == actor.ProfileId), await CanEditPost(actor, p))
        {
            Media = await MediaForPost(p.Id, actor),
            Hidden = p.HiddenAt != null,   // added later (moderation moved to Accounts): the post's column
            EditedAt = p.EditedAt,   // added later (edited marker): a column, the same for every viewer
            Pinned = author.PinnedPostId == p.Id,   // added later (pinned posts): the author's column
            CanDelete = await CanDelete(actor, p),   // added later (a team's managers remove what is written in it)
            ReadCount = p.Status == "published" && await SeesReads(actor, p, author) ? await db.PostReads.Where(r => r.PostId == p.Id).SumAsync(r => r.Count, ct) : null,   // added later (results)
            CommentCount = p.Status != "published" && p.ThreadPosition == 0 && author.Kind != "person" && !actor.IsScoped && await CanEditPost(actor, p)   // added later (comments on drafts)
                ? await db.DraftComments.CountAsync(c => c.PostId == p.Id && access.VisibleProfiles(actor).Any(v => v.Id == c.AuthorId), ct) : null,
        };
        view = await FillQuote(view, p, actor, embedQuote ? quoted => View(quoted, actor, false) : null);
        view = view with { Mentions = await VisibleMentions(p, actor) };
        // Added later (reply context): the post a reply answers, with its author only for a viewer who can
        // read it, one query at a time like the rest of this baseline.
        if (p.ReplyToId is { } parentId)
        {
            var parent = await (await access.ModeratedPosts(actor, ct)).SingleOrDefaultAsync(x => x.Id == parentId, ct);
            view = view with { ReplyTo = new ReplyToDto(parentId, parent is null ? null : await Profile(parent.AuthorId, actor),
                !await db.Posts.AnyAsync(x => x.Id == parentId && x.DeletedAt == null, ct)) };
        }
        // Added later (agent credit): the agent that wrote or changed a team post, named only to a viewer who
        // can see it.
        if (p.AgentId is { } agentId)
        {
            var agent = await access.VisibleProfiles(actor).SingleOrDefaultAsync(a => a.Id == agentId, ct);
            view = view with { ViaAgent = new ViaAgentDto(agent is null ? null : await Profile(agent.Id, actor)) };
        }
        view = await Interaction(view, p, actor);
        view = await ExtendArticle(view, p);
        return view;
    }

    // Added later (reply and quote policies): the conversation's reply policy and what this viewer, as its
    // own profile, may do, one question at a time.
    private async Task<PostDto> Interaction(PostDto view, Post p, Actor actor)
    {
        var ct = CancellationToken.None;
        var root = p.ThreadRootId is { } rootId ? await db.Posts.SingleOrDefaultAsync(x => x.Id == rootId, ct) : p;
        var policy = root is null ? "anyone" : root.ReplyPolicy;
        var self = actor.ProfileId;
        bool canReply, canQuote;
        if (self is not { } viewer) (canReply, canQuote) = (policy == "anyone", p.QuotePolicy == "anyone");
        else
        {
            var mentioned = root is not null && await db.Mentions.AnyAsync(m => m.PostId == root.Id && m.ProfileId == viewer, ct);
            var followedByAuthor = root is not null && await db.ProfileRelations.AnyAsync(r => r.SourceId == root.AuthorId && r.TargetId == viewer && r.Kind == "follow", ct);
            canReply = root?.AuthorId == viewer || policy switch
            {
                "anyone" => true,
                "humans" => !actor.IsAgent,
                "mentioned" => mentioned,
                "following" => mentioned || followedByAuthor,
                _ => false,
            };
            canQuote = p.AuthorId == viewer || p.QuotePolicy switch
            {
                "anyone" => true,
                "followers" => await db.ProfileRelations.AnyAsync(r => r.SourceId == viewer && r.TargetId == p.AuthorId && r.Kind == "follow", ct),
                _ => false,
            };
        }
        // Added later (own voice in team-only conversations): there it also takes a place in the team that may write.
        if (p.Audience == "team")
        {
            var role = await db.Memberships.Where(m => m.WorkspaceId == p.WorkspaceId && m.ProfileId == self).Select(m => m.Role).SingleOrDefaultAsync(ct);
            var viewersCanReply = (await db.Workspaces.SingleAsync(w => w.Id == p.WorkspaceId, ct)).ViewersCanReply;
            var publishes = role is "Owner" or "Admin" or "Member";
            var suspended = await db.Workspaces.AnyAsync(w => w.Id == p.WorkspaceId && db.Profiles.Any(t => t.Id == w.ProfileId && t.Hidden), ct);
            canReply &= !suspended && (publishes || role == "Viewer" && viewersCanReply);
            canQuote &= !suspended && publishes;
        }
        return view with { ReplyPolicy = policy, CanReply = canReply && !view.Author.Blocked, QuotePolicy = p.QuotePolicy, CanQuote = canQuote && !view.Author.Blocked };
    }

    // ProfileViews.View
    public async Task<ProfileDto> Profile(string id, Actor actor)
    {
        var p = await db.Profiles.SingleOrDefaultAsync(x => x.Id == id);
        if (p is null) return new(id, (await db.Authors.SingleAsync(a => a.Id == id)).Kind, null, null, null, null, null);
        return new(p.Id, p.Kind, p.Handle, p.Name, p.Picture, p.Bio, null)
        {
            Suspended = p.Hidden,
            Following = await db.ProfileRelations.AnyAsync(r => r.SourceId == actor.ProfileId && r.TargetId == id && r.Kind == "follow"),
            FollowsYou = await db.ProfileRelations.AnyAsync(r => r.SourceId == id && r.TargetId == actor.ProfileId && r.Kind == "follow"),
            Muted = await db.Mutes.AnyAsync(m => m.SourceId == actor.PrivateId && m.TargetId == id),
            Blocked = await db.ProfileRelations.AnyAsync(r => (r.SourceId == id && r.TargetId == actor.ProfileId || r.SourceId == actor.ProfileId && r.TargetId == id) && r.Kind == "block"),   // added later (looking after Spaces and teams)
            Subscribed = await db.Subscriptions.AnyAsync(s => s.SubscriberId == actor.PrivateId && s.AuthorId == id),   // these two changed later (an API key isn't told what its person chose)
        };
    }

    // MediaViews.ForPost
    private async Task<IReadOnlyList<MediaDto>> MediaForPost(Guid postId, Actor viewer)
    {
        var media = await db.MediaObjects.AsNoTracking()
            .Where(m => m.PostId == postId && m.DeletedAt == null)
            .OrderBy(m => m.Position)
            .ToListAsync();
        return media.Select(m => new MediaDto(m.Id, urls.For(m.Id, viewer), m.AltText, m.Width, m.Height, m.ContentType)).ToArray();
    }

    // PostQuotes.Fill
    private async Task<PostDto> FillQuote(PostDto view, Post post, Actor actor, Func<Post, Task<PostDto>>? embed)
    {
        var readable = access.VisiblePosts(actor);
        view = view with { QuoteCount = await readable.CountAsync(q => q.QuoteOfId == post.Id) };
        if (post.QuoteOfId is not { } quotedId) return view;
        var quoted = embed is null ? null : await readable.SingleOrDefaultAsync(q => q.Id == quotedId);
        return view with { Quote = new QuoteDto(quotedId, quoted is null ? null : await embed!(quoted)) };
    }

    // PostMentions.Visible
    private async Task<IReadOnlyList<string>> VisibleMentions(Post post, Actor actor)
    {
        if (!post.Body.Contains('@')) return [];
        var visible = access.VisibleProfiles(actor);
        return await db.Mentions.Where(m => m.PostId == post.Id).Join(visible, m => m.ProfileId, p => p.Id, (m, p) => p.Handle!).OrderBy(h => h).ToListAsync();
    }

    // ArticleViews.Extend
    private async Task<PostDto> ExtendArticle(PostDto view, Post post)
    {
        var isPublic = post.Status == "published" && post.Audience == "instance";
        view = view with { PublishedAt = post.PublishedAt, ReadUrl = isPublic && view.Author.Handle is { } handle ? site.Url(Site.ReadPath(handle, post.Slug ?? post.Id.ToString("D"))) : null };
        if (post.Kind != "article") return view;
        if (view.CanEdit) view = view with { PublishAt = post.PublishAt, ScheduleProblem = post.ScheduleProblem };
        return view with
        {
            Excerpt = ArticleRenderer.Excerpt(post.Body),
            Slug = post.Slug,
            RevisionCount = view.CanEdit ? await db.ArticleRevisions.CountAsync(r => r.PostId == post.Id) : 0
        };
    }

    // ContentAccess.SeesHidden, CanEditPost and CanEdit, one post at a time. In SeesHidden the
    // author's own exception is for the human signed in themselves, not a scoped credential.
    public async Task<bool> SeesHidden(Actor actor, Post post) =>
        !actor.IsScoped && actor.ProfileId == post.AuthorId ||
        await CanEditPost(actor, post);

    private async Task<bool> SeesReads(Actor actor, Post post, Author author) =>
        await CanEditPost(actor, post) || !actor.IsScoped && author.Kind == "agent" &&
            await db.Memberships.AnyAsync(m => m.ProfileId == actor.ProfileId && m.WorkspaceId == author.WorkspaceId && Rules.PublishingRoles.Contains(m.Role));

    private async Task<bool> CanDelete(Actor actor, Post post) =>
        await CanEditPost(actor, post) || !actor.IsScoped && actor.ProfileId is { } self &&
            await db.Memberships.AnyAsync(m => m.ProfileId == self && m.WorkspaceId == post.WorkspaceId && (m.Role == "Owner" || m.Role == "Admin")) &&
            await db.Profiles.AnyAsync(p => p.Id == self && !p.Hidden);

    public async Task<bool> CanEditPost(Actor actor, Post post) =>
        (!actor.IsScoped || ScopeCovers(actor, post)) && await CanEdit(actor, post.AuthorId);

    private static bool ScopeCovers(Actor actor, Post post) =>
        post.Kind == "article"
            ? actor.Scopes.Contains("article") || actor.Scopes.Contains("drafts") && post.Status == "draft" && post.PublishAt == null
            : actor.Scopes.Contains("post");

    public async Task<bool> CanEdit(Actor actor, string authorId)
    {
        if (actor.ProfileId is not { } self) return false;
        if (actor.IsScoped && !actor.Scopes.Contains("post") && !actor.Scopes.Contains("article") && !actor.Scopes.Contains("drafts")) return false;
        var author = await db.Authors.SingleOrDefaultAsync(p => p.Id == authorId);
        if (author is null) return false;
        if (actor.ConnectorWorkspaceId is { } selected && (author.WorkspaceId != selected || author.Kind == "agent")) return false;
        // Both must have a profile that no moderator hid: someone whose account is gone has none.
        if (await access.IsSuspended(self, default) || await access.IsSuspended(authorId, default)) return false;
        if (author.Kind == "person") return self == authorId && !actor.IsAgent;
        if (author.Kind == "agent" && self != authorId) return false;
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.WorkspaceId == author.WorkspaceId && m.ProfileId == self);
        return Rules.CanPublish(membership?.Role);
    }
}
