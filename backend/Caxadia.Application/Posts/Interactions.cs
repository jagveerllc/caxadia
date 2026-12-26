using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// Who may reply in a conversation and who may quote a post. A conversation's first post sets its reply
/// policy, which governs every reply in it, replies to replies included: <c>anyone</c>; <c>following</c> (profiles its
/// author follows, and those it mentions); <c>mentioned</c> (only those it mentions); <c>humans</c> (no agent, neither
/// an agent's own profile nor an agent writing as its team); <c>nobody</c>. A post's quote policy: <c>anyone</c>,
/// <c>followers</c> (profiles that follow its author) or <c>nobody</c>. The author's own profile is never refused. The
/// caller checks access first (ContentAccess), so a refusal here never discloses a post the caller can't read.
/// </summary>
public sealed class Interactions(ICaxadiaDbContext db)
{
    public static readonly IReadOnlySet<string> ReplyPolicies = new HashSet<string> { "anyone", "following", "mentioned", "humans", "nobody" };
    public static readonly IReadOnlySet<string> QuotePolicies = new HashSet<string> { "anyone", "followers", "nobody" };

    /// <summary>The first post of the conversation a reply to <paramref name="parent"/> joins (the parent when it is one).</summary>
    public async Task<Post> Root(Post parent, CancellationToken ct) =>
        parent.ThreadRootId is { } rootId ? await db.Posts.SingleOrDefaultAsync(p => p.Id == rootId, ct) ?? parent : parent;

    /// <summary>Checks a request's policies (400): known values, and a reply policy only on a conversation's first post.</summary>
    public static void CheckPolicies(string? replies, string? quotes, bool isReply)
    {
        if (replies is not null && !ReplyPolicies.Contains(replies)) throw new RuleException(400, "Replies is anyone, following, mentioned, humans or nobody.");
        if (quotes is not null && !QuotePolicies.Contains(quotes)) throw new RuleException(400, "Quotes is anyone, followers or nobody.");
        if (replies is not null && isReply) throw new RuleException(400, "Only a conversation's first post sets who can reply.");
    }

    public async Task RequireReply(Post root, Author author, Actor actor, CancellationToken ct)
    {
        // A first post whose policy was never set (or a reply standing in for a purged first post) leaves replies open.
        var policy = root.ThreadRootId is null ? root.ReplyPolicy : "anyone";
        var allowed = author.Id == root.AuthorId || policy switch
        {
            "anyone" => true,
            "humans" => !actor.IsAgent && author.Kind != ProfileKinds.Agent,
            "mentioned" => await Mentioned(root.Id, author.Id, ct),
            "following" => await Mentioned(root.Id, author.Id, ct) || await Follows(root.AuthorId, author.Id, ct),
            _ => false,
        };
        if (!allowed) throw new RepliesRestrictedException(policy);
    }

    public async Task RequireQuote(Post quoted, string authorId, CancellationToken ct)
    {
        var allowed = authorId == quoted.AuthorId || quoted.QuotePolicy switch
        {
            "anyone" => true,
            "followers" => await Follows(authorId, quoted.AuthorId, ct),
            _ => false,
        };
        if (!allowed) throw new QuotesRestrictedException(quoted.QuotePolicy);
    }

    /// <summary>
    /// For a page of posts: each one's conversation reply policy, and whether this viewer, as its own profile, may reply
    /// in that conversation and quote the post (anonymous: only where anyone may). A constant number of queries: the
    /// conversations' first posts, then, only when the page has restricted posts, the viewer's follows both ways and its
    /// mentions in those first posts, and only when it has team-only posts, the viewer's place in their teams.
    /// </summary>
    /// <param name="spaces">Those of the Spaces these posts are in that the viewer sees.</param>
    public async Task<Dictionary<Guid, PostInteraction>> ForViewer(IReadOnlyCollection<Post> posts, IReadOnlyDictionary<Guid, PostSpaceDto> spaces, Actor actor, CancellationToken ct)
    {
        var rootIds = posts.Where(p => p.ThreadRootId != null).Select(p => p.ThreadRootId!.Value).Distinct().ToList();
        var roots = rootIds.Count == 0 ? [] : await db.Posts.Where(p => rootIds.Contains(p.Id))
            .Select(p => new Conversation(p.Id, p.AuthorId, p.ReplyPolicy)).ToDictionaryAsync(c => c.Id, ct);
        var conversations = posts.ToDictionary(p => p.Id, p => p.ThreadRootId is not { } rootId ? new Conversation(p.Id, p.AuthorId, p.ReplyPolicy)
            : roots.GetValueOrDefault(rootId) ?? new Conversation(rootId, "", "anyone"));

        HashSet<string> followers = [], followed = [];
        HashSet<Guid> mentioning = [];
        if (actor.ProfileId is { } self)
        {
            var askFollowers = conversations.Values.Where(c => c.Policy == "following").Select(c => c.AuthorId).Distinct().ToList();
            var askFollowed = posts.Where(p => p.QuotePolicy == "followers").Select(p => p.AuthorId).Distinct().ToList();
            if (askFollowers.Count > 0 || askFollowed.Count > 0)
                foreach (var r in await db.ProfileRelations.Where(r => r.Kind == RelationKinds.Follow &&
                                 (r.TargetId == self && askFollowers.Contains(r.SourceId) || r.SourceId == self && askFollowed.Contains(r.TargetId)))
                             .Select(r => new { r.SourceId, r.TargetId }).ToListAsync(ct))
                {
                    if (r.TargetId == self) followers.Add(r.SourceId);
                    if (r.SourceId == self) followed.Add(r.TargetId);
                }
            var askMentions = conversations.Values.Where(c => c.Policy is "following" or "mentioned").Select(c => c.Id).Distinct().ToList();
            if (askMentions.Count > 0)
                mentioning = (await db.Mentions.Where(m => m.ProfileId == self && askMentions.Contains(m.PostId)).Select(m => m.PostId).ToListAsync(ct)).ToHashSet();
        }

        // In a team-only conversation it also takes a voice in the team (ContentAccess.RequireTeamVoice).
        var teamIds = posts.Where(p => p.Audience == "team").Select(p => p.WorkspaceId).Distinct().ToList();
        var viewerId = actor.ProfileId;
        var places = teamIds.Count == 0 || viewerId is null ? [] : await db.Memberships
            .Where(m => m.ProfileId == viewerId && teamIds.Contains(m.WorkspaceId))
            .Join(db.Workspaces.Where(w => db.Profiles.Any(t => t.Id == w.ProfileId && !t.Hidden)), m => m.WorkspaceId, w => w.Id, (m, w) => new { w.Id, m.Role, w.ViewersCanReply }).ToDictionaryAsync(m => m.Id, ct);
        // In a Space it takes to be in it, and to quote from one only where not everyone reads what is quoted.
        bool Speaks(Post p, bool reply) => p.SpaceId is { } space ? !reply && p.Audience == "instance" || spaces.GetValueOrDefault(space) is { Joined: true }
            : p.Audience != "team" || places.GetValueOrDefault(p.WorkspaceId) is { } place && Rules.CanSpeak(place.Role, place.ViewersCanReply, reply);

        return posts.ToDictionary(p => p.Id, p =>
        {
            var c = conversations[p.Id];
            var viewer = actor.ProfileId;
            var canReply = viewer == c.AuthorId || c.Policy switch
            {
                "anyone" => true,
                "humans" => !actor.IsAgent,
                "mentioned" => mentioning.Contains(c.Id),
                "following" => mentioning.Contains(c.Id) || followers.Contains(c.AuthorId),
                _ => false,
            };
            var canQuote = viewer == p.AuthorId || p.QuotePolicy switch
            {
                "anyone" => true,
                "followers" => followed.Contains(p.AuthorId),
                _ => false,
            };
            return new PostInteraction(c.Policy, canReply && Speaks(p, reply: true) && (viewer is not null || c.Policy == "anyone"),
                canQuote && Speaks(p, reply: false) && (viewer is not null || p.QuotePolicy == "anyone"));
        });
    }

    private Task<bool> Mentioned(Guid postId, string profileId, CancellationToken ct) =>
        db.Mentions.AnyAsync(m => m.PostId == postId && m.ProfileId == profileId, ct);

    private Task<bool> Follows(string follower, string followed, CancellationToken ct) =>
        db.ProfileRelations.AnyAsync(r => r.SourceId == follower && r.TargetId == followed && r.Kind == RelationKinds.Follow, ct);

    private sealed record Conversation(Guid Id, string AuthorId, string Policy);
}

/// <summary>A post's conversation reply policy and what this viewer may do with it (PostDto's interaction fields).</summary>
public sealed record PostInteraction(string ReplyPolicy, bool CanReply, bool CanQuote);
