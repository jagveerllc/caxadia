using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.Mentions;
using Caxadia.Application.Quotes;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Views;

// Post projections shared by every area. The caller has already decided the posts are readable (ContentAccess); reply
// and quote counts, quote embeds, the posts replied to, mentions and CanEdit still go through
// ContentAccess, for this viewer. A page takes a constant number of queries however long it is: the
// quoted posts and the posts replied to, then for the page and its quoted posts together the authors (and their profile
// views, with the authors of the posts replied to), reaction counts grouped (active reactors only), the viewer's
// reactions, reply counts and thread lengths grouped, CanEdit per distinct author, images, the cards of links, quote counts, mentions and
// revision counts, reads and whose the viewer is told, comments on drafts, and the teams the viewer manages, one query each, and the Spaces, the agents behind team posts and the reply and quote policies (Interactions) in
// at most four more. ViewEquivalenceTests holds it to the per-post code it replaced, for every viewer.
public sealed class PostViews(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles, PostQuotes quotes, PostMentions mentions, MediaViews media, PostLinks links, ArticleViews articles, Posts.Interactions interactions, Posts.DraftComments drafts, TimeProvider time)
{
    public async Task<PostDto> View(Post p, Actor actor, CancellationToken ct) => (await Views([p], actor, ct))[0];

    public async Task<PostDto[]> Views(IEnumerable<Post> posts, Actor actor, CancellationToken ct) => (await Views(posts, [], actor, ct)).Posts;

    /// <summary>
    /// The posts' views, and the views of <paramref name="alsoProfiles"/> (the Following feed's reposters) made in the same
    /// batch as the authors', so they cost no queries of their own.
    /// </summary>
    public async Task<(PostDto[] Posts, IReadOnlyDictionary<string, ProfileDto> Profiles)> Views(IEnumerable<Post> posts, IEnumerable<Profile> alsoProfiles, Actor actor, CancellationToken ct)
    {
        var page = posts.ToList();
        var extra = alsoProfiles.ToList();
        if (page.Count == 0) return ([], (await profiles.Views(extra.DistinctBy(p => p.Id), actor, ct)).ToDictionary(p => p.Id));
        var quoted = await quotes.Readable(page, actor, ct);                                                   // The embeds
        var all = page.Concat(quoted.Values).DistinctBy(p => p.Id).ToList();
        var ids = all.Select(p => p.Id).ToList();
        // Where the viewer looks after a Space or team, a block hides no reply from them, as on the post's own page (ReplyPages).
        var readable = all.Any(p => p.SpaceId is not null || p.Audience == "team") ? await access.ModeratedPosts(actor, ct) : access.VisiblePosts(actor);
        var parents = await Parents(all, readable, ct);                                                        // What replies answer

        var authorIds = all.Select(p => p.AuthorId).Concat(parents.Values.OfType<string>()).Distinct().ToList();
        var authors = await (from author in db.Authors
                             where authorIds.Contains(author.Id)
                             join profile in db.Profiles on author.Id equals profile.Id into known
                             from profile in known.DefaultIfEmpty()
                             select new { author.Id, author.Kind, author.PinnedPostId, Profile = (Profile?)profile }).AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
        var agents = await VisibleAgents(all, actor, ct);                                                      // Who wrote a team's post
        var shownAgents = agents.Select(a => a.Id).ToHashSet();
        var authorViews = (await profiles.Views(authors.Values.Select(a => a.Profile).OfType<Profile>().Concat(agents).Concat(extra).DistinctBy(p => p.Id), actor, ct)).ToDictionary(a => a.Id);
        foreach (var unknown in authors.Values.Where(a => a.Profile is null)) authorViews[unknown.Id] = ProfileViews.Unknown(unknown.Id, unknown.Kind);
        // Likes and reposts by suspended profiles don't count: they are gone for everyone else.
        var suspended = access.Suspended();
        var reactions = (await db.Reactions.Where(r => ids.Contains(r.PostId) && r.Kind != "bookmark" && !suspended.Any(s => s.Id == r.ProfileId))
                .GroupBy(r => new { r.PostId, r.Kind, r.Choice }).Select(g => new { g.Key.PostId, g.Key.Kind, g.Key.Choice, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(r => (r.PostId, r.Kind, r.Choice), r => r.Count);
        var onlyPublic = actor.PrivateId is null;                                                              // Of what the viewer chose
        var mine = actor.ProfileId is { } self
            ? (await db.Reactions.Where(r => r.ProfileId == self && ids.Contains(r.PostId) && (!onlyPublic || r.Kind != "vote" && r.Kind != "bookmark")).Select(r => new { r.PostId, r.Kind, r.Choice }).ToListAsync(ct)).ToDictionary(r => (r.PostId, r.Kind), r => r.Choice)
            : [];
        var replies = await readable.Where(r => r.ReplyToId != null && ids.Contains(r.ReplyToId.Value) && r.ThreadPosition == 0)
            .GroupBy(r => r.ReplyToId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var threads = await readable.Where(r => r.ThreadPosition > 0 && ids.Contains(r.ThreadRootId!.Value))
            .GroupBy(r => r.ThreadRootId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var editable = await access.CanEditPosts(actor, all, ct);
        var deletable = await access.CanDeletePosts(actor, all, editable, ct);
        var images = await media.ForPosts(ids, actor, ct);
        var cards = await links.ForPosts(ids, actor, ct);
        var quoteCounts = await quotes.Counts(ids, actor, ct);
        var mentioned = await mentions.Visible(all, actor, ct);
        var spaces = await Spaces(all, actor, ct);
        var allowed = await interactions.ForViewer(all, spaces, actor, ct);                                            // Reply and quote policies
        var revisions = await articles.RevisionCounts(all.Where(p => p.Kind == "article" && editable[p.Id]).Select(p => p.Id).ToList(), ct);   // A articles

        var told = await access.SeesReads(actor, all, editable, ct);
        var reads = told.Count == 0 ? [] : await db.PostReads.Where(r => told.Contains(r.PostId)).ToDictionaryAsync(r => r.PostId, r => r.Count, ct);
        var comments = await drafts.Counts(actor, all, id => authors[id].Kind, editable, ct);

        var now = time.GetUtcNow();
        PollDto? Poll(Post p)
        {
            if (p.PollOptions is not { } options) return null;
            var votes = options.Select((_, i) => reactions.GetValueOrDefault((p.Id, "vote", i))).ToList();
            var choice = mine.GetValueOrDefault((p.Id, "vote"));
            var known = choice is not null || editable[p.Id] || p.PollEndsAt <= now;
            return new(options.Select((o, i) => new PollOptionDto(o, known ? votes[i] : null)).ToList(), votes.Sum(), p.PollDays!.Value, p.PollEndsAt, choice);
        }

        // A quoted post's embed is viewed with embedQuote false, so quotes nest one level only.
        PostDto View(Post p, bool embedQuote)
        {
            var writer = authorViews[p.AuthorId];
            var view = new PostDto(p.Id, writer, p.WorkspaceId, p.Body, p.Title, p.Kind, p.Audience, p.Status, p.ReplyToId, p.CreatedAt, p.UpdatedAt,
                reactions.GetValueOrDefault((p.Id, "like", null)), reactions.GetValueOrDefault((p.Id, "repost", null)), replies.GetValueOrDefault(p.Id),
                mine.ContainsKey((p.Id, "like")), mine.ContainsKey((p.Id, "repost")), mine.ContainsKey((p.Id, "bookmark")), editable[p.Id])
            {
                CanDelete = deletable.Contains(p.Id),
                Space = p.SpaceId is { } space ? spaces.GetValueOrDefault(space) : null,
                Media = images[p.Id],
                Link = cards.GetValueOrDefault(p.Id),
                ReadCount = p.Status == "published" && told.Contains(p.Id) ? reads.GetValueOrDefault(p.Id) : null,
                CommentCount = comments.TryGetValue(p.Id, out var said) ? said : null,
                Hidden = p.HiddenAt != null, ThreadCount = threads.GetValueOrDefault(p.Id),
                EditedAt = p.EditedAt, Approved = p.ApprovedById != null, DeclineReason = editable[p.Id] ? p.DeclineReason : null,
                ViaAgent = p.AgentId is { } agentId ? new ViaAgentDto(shownAgents.Contains(agentId) ? authorViews[agentId] : null) : null,
                ReplyPolicy = allowed[p.Id].ReplyPolicy, CanReply = allowed[p.Id].CanReply && !writer.Blocked,
                QuotePolicy = p.QuotePolicy, CanQuote = allowed[p.Id].CanQuote && !writer.Blocked,
                Pinned = authors[p.AuthorId].PinnedPostId == p.Id,
                Poll = Poll(p), Event = p.EventAt is not { } at ? null : new(at, p.EventEndsAt, p.EventPlace ?? "", reactions.GetValueOrDefault((p.Id, "coming", null)),
                    mine.ContainsKey((p.Id, "coming")), p.EventOverAt <= now),
            };
            view = PostQuotes.Fill(view, p, quoteCounts, quoted, embedQuote ? q => View(q, false) : null);
            view = view with { Mentions = mentioned[p.Id].ToList() };
            if (p.ReplyToId is { } parentId)
                view = view with { ReplyTo = parents.TryGetValue(parentId, out var parentAuthor)
                    ? new ReplyToDto(parentId, parentAuthor is { } author ? authorViews[author] : null)
                    : new ReplyToDto(parentId, null, Deleted: true) };
            return articles.Extend(view, p, revisions);                                                        // A articles
        }
        return (page.Select(p => View(p, true)).ToArray(), authorViews);
    }

    // The Spaces these posts are in that this viewer sees, and whether they are in there (a query only when there are any).
    private async Task<Dictionary<Guid, PostSpaceDto>> Spaces(IEnumerable<Post> posts, Actor actor, CancellationToken ct)
    {
        var (ids, self) = (posts.Select(p => p.SpaceId).OfType<Guid>().Distinct().ToList(), actor.ProfileId);
        return ids.Count == 0 ? [] : await access.VisibleSpaces(actor).Where(s => ids.Contains(s.Id))
            .Select(s => new PostSpaceDto(s.Id, s.Slug, s.Name, db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.AuthorId == self && SpaceRoles.In.Contains(m.Role)))).ToDictionaryAsync(s => s.Id, ct);
    }

    // The agents that wrote or changed these team posts and that this viewer can see (a query only when there are any). One
    // it can't see (removed from its team, its team suspended, blocked either way) leaves the post saying only "an agent".
    private async Task<List<Profile>> VisibleAgents(IEnumerable<Post> posts, Actor actor, CancellationToken ct)
    {
        var ids = posts.Where(p => p.AgentId != null).Select(p => p.AgentId!).Distinct().ToList();
        return ids.Count == 0 ? [] : await access.VisibleProfiles(actor).Where(a => ids.Contains(a.Id)).ToListAsync(ct);
    }

    // The posts these replies answer, as post id → author id (one query for the page). A post this viewer can't read,
    // whatever the reason (hidden, blocked either way, a suspended author), has no author here, so the reply says only that
    // it answers something unavailable, never who wrote it. A deleted one is left out: the reply says that it was deleted.
    private async Task<Dictionary<Guid, string?>> Parents(IEnumerable<Post> posts, IQueryable<Post> visible, CancellationToken ct)
    {
        var ids = posts.Where(p => p.ReplyToId != null).Select(p => p.ReplyToId!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Posts.Where(p => ids.Contains(p.Id) && p.DeletedAt == null)
            .Select(p => new { p.Id, p.AuthorId, Readable = visible.Any(v => v.Id == p.Id) })
            .ToDictionaryAsync(p => p.Id, p => p.Readable ? p.AuthorId : null, ct);
    }
}
