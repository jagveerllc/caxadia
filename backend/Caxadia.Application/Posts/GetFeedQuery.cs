using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Profiles;
using Caxadia.Application.Search;
using Caxadia.Application.Tags;
using Caxadia.Application.Views;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// A page of readable published posts, newest first (<c>GET /api/feed</c>, MCP <c>read_feed</c>): <c>discover</c>
/// (the default), <c>following</c> or <c>bookmarks</c>, optionally by author, kind, #tag, time or a search, without muted
/// authors, or only the quotes of a readable post (<c>QuoteOf</c>). <c>Authors</c> keeps posts people wrote (<c>humans</c>: no agent authored, wrote or changed them) or the
/// others (<c>agents</c>: an agent's own, and team posts an agent wrote or changed). <c>Replies</c> keeps replies
/// (<c>include</c>, the default), leaves them out (<c>exclude</c>) or keeps only them (<c>only</c>); <c>Media</c> keeps
/// only posts with images (a profile's tabs). <c>Cursor</c> is the previous page's <c>nextCursor</c>. Lists are ordered by publication time, except the plain
/// Following feed (no author, kind, tag, time, team, quoted post or search), which also carries reposts by the profiles the
/// actor follows and the first posts of the actor's Spaces and of team-only conversations in their teams, ordered by activity time. Entries with the viewer's muted words carry them.
/// </summary>
public sealed record GetFeedQuery(Actor Actor, string? Feed, string? Query, string? Author, string? Cursor, int Limit = 20, string? Kind = null, string? Authors = null,
    string? Replies = null, bool Media = false) : IRequest<FeedDto>
{
    // Only posts with this #tag (with or without its #), compared normalized.
    public string? Tag { get; init; }
    // Only posts that quote this one.
    public Guid? QuoteOf { get; init; }
    // Only posts by the profile with this handle (with or without its @), or that had it before.
    public string? From { get; init; }
    // Only posts published at this time or later.
    public DateTimeOffset? Since { get; init; }
    // Only this team's own (team-only) posts, for its members: its workspace's id. Whoever looks after it, or after the Space below, also gets
    // those that a block hides from them elsewhere (ProfileDto.Blocked).
    public Guid? Team { get; init; }
    // Only what was written in this Space.
    public Guid? Space { get; init; }
}

public sealed class GetFeedQueryValidator : AbstractValidator<GetFeedQuery>
{
    public GetFeedQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 50).WithMessage("Limit must be between 1 and 50.");
        RuleFor(x => x.Feed).Must(feed => feed is null or "discover" or "following" or "bookmarks").WithMessage("Unknown feed.");
        RuleFor(x => x.Query).Must(q => (q ?? "").Trim().ToLowerInvariant().Length <= 100).WithMessage("Search is at most 100 characters.");
        RuleFor(x => x.Kind).Must(kind => kind is null or "post" or "article").WithMessage("Unknown post kind.");
        RuleFor(x => x.Authors).Must(authors => authors is null or "all" or "humans" or "agents").WithMessage("Authors is all, humans or agents.");
        RuleFor(x => x.Replies).Must(replies => replies is null or "include" or "exclude" or "only").WithMessage("Replies is include, exclude or only.");
        RuleFor(x => x.Tag).Must(tag => string.IsNullOrEmpty(tag) || PostTags.Normalize(tag) is not null)
            .WithMessage($"A tag is up to {PostTags.MaxLength} letters, digits and underscores, with at least one letter.");
    }
}

public sealed class GetFeedQueryHandler(ICaxadiaDbContext db, ContentAccess access, PostViews views, MutedWords muted, TimeProvider time) : IRequestHandler<GetFeedQuery, FeedDto>
{
    // Entries with the viewer's muted words or tags say so (MutedWords), except in their bookmarks.
    public async Task<FeedDto> Handle(GetFeedQuery request, CancellationToken ct)
    {
        if (request.Actor.IsWorkspaceKey && request.Feed == "bookmarks")
            throw new RuleException(403, "API keys cannot access personal bookmarks.");
        var page = await Page(request, ct);
        if (request.Feed == "bookmarks") return page;
        var marked = await muted.Mark(page.Items, request.Actor, ct);
        // Apply personal filters without exposing the account's muted words to the client.
        return page with { Items = request.Actor.IsWorkspaceKey ? marked.Where(p => p.MutedWords is not { Count: > 0 }).ToArray() : marked };
    }

    private async Task<FeedDto> Page(GetFeedQuery request, CancellationToken ct)
    {
        var (actor, feed, kind, author, limit) = (request.Actor, request.Feed, request.Kind, request.Author, request.Limit);
        var q = (request.Query ?? "").Trim().ToLowerInvariant();
        var tag = PostTags.Normalize(request.Tag);
        var posts = request.Space is null && request.Team is null ? access.VisiblePosts(actor) : await access.ModeratedPosts(actor, ct);
        if (kind is not null) posts = posts.Where(p => p.Kind == kind);
        if (request.From?.Trim().TrimStart('@').ToLowerInvariant() is { Length: > 0 } handle)
        {
            author = (await access.FindPage(actor, handle, ct))?.Id ?? throw new RuleException(404, $"Nobody you can see has the handle @{handle}.");
        }
        if (author is { } authorId) posts = posts.Where(p => p.AuthorId == authorId);
        if (request.Since is { } since) posts = posts.Where(p => p.PublishedAt >= since);
        if (request.Team is { } team)
        {
            await access.RequireMembership(actor, team, false, ct);
            posts = posts.Where(p => p.Audience == "team" && p.WorkspaceId == team);
        }
        if (request.Space is { } space) posts = posts.Where(p => p.SpaceId == space);
        if (request.QuoteOf is { } quoted)
        {
            await access.ReadPost(actor, quoted, ct);
            posts = posts.Where(p => p.QuoteOfId == quoted);
        }
        // A thread is its first post, except where somebody looks for one of the others.
        var whole = tag is null && q.Length == 0 && request.QuoteOf is null && !request.Media && feed != "bookmarks";
        posts = request.Authors switch                                   // Who wrote it (Post.AgentId, the Agent label)
        {
            "humans" => posts.Where(p => p.AgentId == null && !db.Authors.Any(a => a.Id == p.AuthorId && a.Kind == ProfileKinds.Agent)),
            "agents" => posts.Where(p => p.AgentId != null || db.Authors.Any(a => a.Id == p.AuthorId && a.Kind == ProfileKinds.Agent)),
            _ => posts,
        };
        posts = request.Replies switch                                   // A profile's Posts and Replies tabs
        {
            "exclude" => posts.Where(p => p.ReplyToId == null),
            "only" => posts.Where(p => p.ReplyToId != null),
            _ => posts,
        };
        if (request.Media) posts = posts.Where(p => db.MediaObjects.Any(m => m.PostId == p.Id && !m.OfLink && m.DeletedAt == null));
        if (tag is not null)
        {
            var tagged = db.PostTags.Where(t => t.Tag == tag).Select(t => t.PostId);   // ContentAccess still decides what is shown
            posts = posts.Where(p => tagged.Contains(p.Id));
        }
        if (q.Length > 0)
        {
            var matching = SearchQueries.MatchingPosts(db, q);   // Full-text search; ContentAccess still decides what is shown
            posts = posts.Where(p => matching.Contains(p.Id));
        }
        if (actor.ProfileId is { } feedActor)
            posts = posts.Where(p => !db.Mutes.Any(m => m.SourceId == feedActor && m.TargetId == p.AuthorId));
        if (feed == "following")
        {
            var self = actor.Require();
            if (kind is null && author is null && q.Length == 0 && tag is null && request.QuoteOf is null && request.Since is null && request.Team is null && request.Space is null) return await Following(actor, self, posts, request.Authors, request.Cursor, limit, ct);
            var authors = FollowedOrSelf(self);
            posts = posts.Where(p => authors.Contains(p.AuthorId));
        }
        if (feed == "bookmarks")
        {
            var self = actor.Require();
            posts = posts.Where(p => db.Reactions.Any(r => r.ProfileId == self && r.PostId == p.Id && r.Kind == "bookmark"));
        }
        if (whole) posts = posts.Where(p => p.ThreadPosition == 0);
        if (FeedCursor.Parse(request.Cursor, "feed") is { } cursor)
        {
            var (at, cursorId) = cursor;
            posts = posts.Where(p => p.PublishedAt < at || p.PublishedAt == at && p.Id.CompareTo(cursorId) < 0);
        }
        var rows = await posts.OrderByDescending(p => p.PublishedAt).ThenByDescending(p => p.Id).Take(limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > limit;
        rows = rows.Take(limit).ToList();
        var items = await views.Views(rows, actor, ct);
        return new(items, hasMore ? FeedCursor.Format(rows[^1].PublishedAt!.Value, rows[^1].Id) : null);
    }

    // The actor and the profiles it follows, as one set: a post's author IN this set uses the author index for each of them,
    // where "the actor OR followed" made PostgreSQL scan every post.
    private IQueryable<string> FollowedOrSelf(string self) =>
        db.ProfileRelations.Where(r => r.SourceId == self && r.Kind == RelationKinds.Follow).Select(r => r.TargetId).Concat(db.Authors.Where(p => p.Id == self).Select(p => p.Id));

    // The Following feed: the actor's and followed profiles' posts at their publication time, plus posts reposted by
    // followed profiles the actor can see and hasn't muted, at the repost's time. Every post passes `posts` (readable,
    // author not muted). A post appears once, at its newest activity; when that is a repost the entry names the newest
    // such reposter. Entries are grouped in the database, so a post never repeats across pages either.
    //
    // The entries are read from three covering indexes without any visibility check (IX_Posts_AuthorFeed for the
    // authored ones, IX_Posts_TeamConversations and IX_Posts_Spaces for the conversations of the actor's teams and Spaces,
    // whoever started them, and IX_Reactions_Reposts for the reposts), grouped and ordered, and only the newest candidates are then
    // checked against `posts`: a round asks for the page's size, and while the actor may not read some of them, the next
    // round continues after the last candidate with a larger batch. Visibility is a property of the post alone (a
    // reposter's own visibility and mutes are settled first, as a small set), so checking it after grouping selects
    // exactly the entries the per-entry checks did.
    //
    // A round reads only the entries since a lower bound (a day before the cursor, or before now on the first page), so
    // it doesn't group every entry the followed profiles ever made. Every entry newer than the bound is read, those newer
    // than the cursor included, so a post whose newest activity is within the window has its exact time and one already
    // shown above the cursor stays out; a post whose newest activity is older than the bound ranks below everything the
    // round returns. When a window runs out before the page is full, the next one reaches eight times further back, and
    // after 512 days there is no bound.
    private static readonly TimeSpan FirstWindow = TimeSpan.FromDays(1);
    private static readonly TimeSpan LastWindow = TimeSpan.FromDays(512);

    //
    // With an authors filter `posts` decides each entry too, and the authored entries leave out the profiles that can't
    // pass it (humans: agents; agents: humans, whose posts an agent never writes or changes), so a round isn't filled
    // with entries the filter drops. The replies and media filters are in `posts` as well, so they apply to reposts too.
    private async Task<FeedDto> Following(Actor actor, string self, IQueryable<Post> posts, string? authorsFilter, string? before, int limit, CancellationToken ct)
    {
        var visibleProfiles = access.VisibleProfiles(actor);
        var follows = await db.ProfileRelations.Where(r => r.SourceId == self && r.Kind == RelationKinds.Follow)
            .Select(r => new
            {
                r.TargetId,
                Kind = db.Profiles.Where(p => p.Id == r.TargetId).Select(p => p.Kind).FirstOrDefault(),
                Reposts = visibleProfiles.Any(p => p.Id == r.TargetId) &&
                          !db.Mutes.Any(m => m.SourceId == self && m.TargetId == r.TargetId)
            })
            .ToListAsync(ct);
        var authors = follows.Select(f => (Id: f.TargetId, f.Kind)).Append((Id: self, Kind: actor.IsAgent ? ProfileKinds.Agent : ProfileKinds.Person))
            .Where(a => authorsFilter switch { "humans" => a.Kind != ProfileKinds.Agent, "agents" => a.Kind != ProfileKinds.Person, _ => true })
            .Select(a => a.Id).Distinct().ToList();
        var teams = await db.Memberships.Where(m => m.ProfileId == self).Select(m => m.WorkspaceId).ToListAsync(ct);
        var spaces = await db.SpaceMembers.Where(m => m.AuthorId == self && SpaceRoles.In.Contains(m.Role)).Select(m => (Guid?)m.SpaceId).ToListAsync(ct);
        var reposterIds = follows.Where(f => f.Reposts).Select(f => f.TargetId).ToList();
        IQueryable<FeedEntry> Entries(DateTimeOffset? since)
        {
            var authored = db.Posts.Where(p => authors.Contains(p.AuthorId) && p.ThreadPosition == 0 && p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null);
            var started = db.Posts.Where(p => teams.Contains(p.WorkspaceId) && p.Audience == "team" && p.ReplyToId == null && p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null);
            var inSpaces = db.Posts.Where(p => spaces.Contains(p.SpaceId) && p.ReplyToId == null && p.Status == "published" && p.HiddenAt == null && p.DeletedAt == null);
            var reposted = db.Reactions.Where(r => r.Kind == "repost" && reposterIds.Contains(r.ProfileId));
            if (since is { } bound)
            {
                authored = authored.Where(p => p.PublishedAt >= bound);
                started = started.Where(p => p.PublishedAt >= bound);
                inSpaces = inSpaces.Where(p => p.PublishedAt >= bound);
                reposted = reposted.Where(r => r.CreatedAt >= bound);
            }
            return authored.Select(p => new FeedEntry { PostId = p.Id, At = p.PublishedAt!.Value })
                .Concat(started.Select(p => new FeedEntry { PostId = p.Id, At = p.PublishedAt!.Value }))
                .Concat(inSpaces.Select(p => new FeedEntry { PostId = p.Id, At = p.PublishedAt!.Value }))
                .Concat(reposted.Select(r => new FeedEntry { PostId = r.PostId, At = r.CreatedAt }))
                .GroupBy(e => e.PostId)
                .Select(g => new FeedEntry { PostId = g.Key, At = g.Max(e => e.At) });
        }

        var after = FeedCursor.Parse(before, "feed");
        var now = time.GetUtcNow();
        TimeSpan? window = FirstWindow;
        var page = new List<FeedEntry>();
        var rows = new Dictionary<Guid, Post>();
        for (var batch = limit + 1; ;)
        {
            var round = Entries((after?.At ?? now) - window);
            if (after is { } cursor)
            {
                var (at, cursorId) = cursor;
                round = round.Where(e => e.At < at || e.At == at && e.PostId.CompareTo(cursorId) < 0);
            }
            var candidates = await round.OrderByDescending(e => e.At).ThenByDescending(e => e.PostId).Take(batch).ToListAsync(ct);
            var ids = candidates.Select(c => c.PostId).ToList();
            var readable = candidates.Count == 0 ? [] : await posts.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
            foreach (var candidate in candidates.Where(c => readable.ContainsKey(c.PostId)).Take(limit + 1 - page.Count))
            {
                page.Add(candidate);
                rows[candidate.PostId] = readable[candidate.PostId];
            }
            if (page.Count > limit) break;
            if (candidates.Count > 0) after = (candidates[^1].At, candidates[^1].PostId);
            if (candidates.Count == batch) batch = Math.Min(batch * 4, 1000);
            else if (window is { } span) window = span >= LastWindow ? null : span * 8;
            else break;
        }
        var hasMore = page.Count > limit;
        page = page.Take(limit).ToList();

        var pageIds = page.Select(e => e.PostId).ToList();
        var newest = (await db.Reactions.Where(r => r.Kind == "repost" && reposterIds.Contains(r.ProfileId) && pageIds.Contains(r.PostId))
                .Join(db.Profiles, r => r.ProfileId, p => p.Id, (r, p) => new { r.PostId, r.CreatedAt, Reposter = p })
                .ToListAsync(ct))
            .GroupBy(r => r.PostId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Reposter.Id).First());
        // The page is viewed as one batch, its reposters with its authors.
        var shownReposts = page.Select(e => newest.TryGetValue(e.PostId, out var repost) && repost.CreatedAt >= e.At ? repost : null).ToList();
        var (postViews, reposterViews) = await views.Views(page.Select(e => rows[e.PostId]), shownReposts.Where(r => r is not null).Select(r => r!.Reposter), actor, ct);
        var items = postViews.Select((view, i) => shownReposts[i] is { } repost
            ? view with { RepostedBy = reposterViews[repost.Reposter.Id], RepostedAt = repost.CreatedAt }
            : view).ToList();
        return new(items, hasMore ? FeedCursor.Format(page[^1].At, page[^1].PostId) : null);
    }

    private sealed class FeedEntry
    {
        public Guid PostId { get; init; }
        public DateTimeOffset At { get; init; }
    }
}
