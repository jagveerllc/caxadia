using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Posts;

/// <summary>
/// What people say about a team's post or article before it is published. Those who can edit it read and write the comments,
/// signed in to the app. Nobody comments on their own drafts, which only they see.
/// </summary>
public sealed class DraftComments(ICaxadiaDbContext db, ContentAccess access)
{
    /// <summary>The draft and the profile it is written as. 409 when it has no comments: it is published, or a person's own.</summary>
    public async Task<(Post Post, Author Author)> Draft(Actor actor, Guid postId, CancellationToken ct)
    {
        ContentAccess.RequireHuman(actor);
        var post = await access.ReadPost(actor, postId, ct);
        if (post.Status == "published") throw new RuleException(409, "This is published. Reply to it instead.");
        var author = await access.AuthorizeEditor(actor, post, ct);
        PostThreads.RequireFirst(post);
        if (author.Kind == ProfileKinds.Person) throw new RuleException(409, "Only what a team hasn’t published yet has comments.");
        return (post, author);
    }

    /// <summary>The comments on these drafts, without those of people the actor doesn't see.</summary>
    public IQueryable<DraftComment> On(Actor actor, IReadOnlyCollection<Guid> postIds)
    {
        var visible = access.VisibleProfiles(actor);
        return db.DraftComments.Where(c => postIds.Contains(c.PostId) && visible.Any(p => p.Id == c.AuthorId));
    }

    /// <summary>How many comments each of a page's team drafts has, for a person who can edit them; none for other posts.</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> Counts(Actor actor, IEnumerable<Post> posts, Func<string, string> kindOf, IReadOnlyDictionary<Guid, bool> editable, CancellationToken ct)
    {
        var drafts = actor.IsScoped ? [] : posts.Where(p => p.Status != "published" && p.ThreadPosition == 0 && editable[p.Id] && kindOf(p.AuthorId) != ProfileKinds.Person).Select(p => p.Id).ToList();
        if (drafts.Count == 0) return new Dictionary<Guid, int>();
        var counts = await On(actor, drafts).GroupBy(c => c.PostId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return drafts.ToDictionary(id => id, id => counts.GetValueOrDefault(id));
    }
}
