using Caxadia.Application.Agents;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Links;
using Caxadia.Application.Mentions;
using Caxadia.Application.Notifications;
using Caxadia.Application.Quotes;
using Caxadia.Application.Tags;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;

namespace Caxadia.Application.Posts;

/// <summary>
/// What saving a post does beyond its row, however it was written: what an agent publishes may have to wait for a person, and
/// the first time a post is published the people it concerns hear about it. Create and update call it last, before they save.
/// A thread is one post here: it waits or is published as a whole.
/// </summary>
public sealed class PostPublication(ContentAccess access, Interactions interactions, AgentSupervision agents, ArticleSaves articles, PostQuotes quotes,
    PostMentions mentions, PostTags tags, PostLinks links, INotifier notifier, TeamChannel channel, TimeProvider time)
{
    /// <param name="answers">The post it replies to or quotes, when this save publishes it for the first time.</param>
    /// <param name="before">Its status until now; null for a new one.</param>
    /// <param name="thread">The posts after it while it wasn't published (<see cref="PostThreads"/>).</param>
    public async Task Saving(Post post, Author author, Post? answers, string? before, IReadOnlyList<Post> thread, Actor actor, CancellationToken ct)
    {
        // A schedule or approval can change without resubmitting the event itself.
        if (post.PublishedAt is null && post.EventAt is not null)
            CheckEventTime(post, post.Status == "published" ? time.GetUtcNow() : post.PublishAt);
        foreach (var next in thread) (next.Status, next.QuotePolicy, next.Audience) = (post.Status, post.QuotePolicy, post.Audience);
        if (before == "published") await agents.Changing(post, actor, ct);
        else if (post.Status == "published") await agents.Publishing(post, thread, actor, waited: before == "waiting", ct);
        var first = post.Status == "published" && post.PublishedAt is null;
        if (first)
        {
            // Supervision may have waited for the agent's lock. Check the exact time we will store.
            var publishedAt = time.GetUtcNow();
            CheckEventTime(post, publishedAt);
            post.PublishedAt = publishedAt;
        }
        await articles.Saving(post, actor, ct);
        var conversation = first && post.ReplyToId is not null && answers is { Audience: "team" };
        if (first && answers is not null && !conversation) await notifier.Notify(answers.AuthorId, author.Id, actor, post.ReplyToId is null ? "quote" : "reply", post, ct);
        await mentions.Sync(post, actor, ct);
        if (conversation) await notifier.NotifyConversation(post, answers!, actor, ct);   // After the mentions: once per person
        if (first && post.Kind == "article") await notifier.NotifyArticle(post, actor, ct);
        if (first) await channel.Published(post, ct);
        await tags.Sync(post, ct);
        await links.Sync(post, ct);
        foreach (var next in thread)
        {
            (next.Status, next.PublishedAt) = (post.Status, post.PublishedAt);
            await mentions.Sync(next, actor, ct);
            await tags.Sync(next, ct);
            await links.Sync(next, ct);
        }
    }

    private static void CheckEventTime(Post post, DateTimeOffset? publication)
    {
        if (publication >= post.EventAt) throw new RuleException(400, "Publish the event before it starts.");
    }

    /// <summary>
    /// The post that one which waited for a person replies to or quotes, as the agent that wrote it finds it now: 409 when it
    /// is gone or no longer lets the agent answer.
    /// </summary>
    public async Task<Post?> StillAnswers(Post post, Author author, CancellationToken ct)
    {
        if ((post.ReplyToId ?? post.QuoteOfId) is not { } id) return null;
        var writer = new Actor(post.ActorId, null, true, new HashSet<string>());
        try
        {
            var answered = await access.ReadPost(writer, id, ct);
            if (post.ReplyToId is null) await quotes.Attach(post, answered, ct);
            else await interactions.RequireReply(await interactions.Root(answered, ct), author, writer, ct);
            return answered;
        }
        catch (ProblemException refused) when (refused is { Status: 404 } or RepliesRestrictedException or QuotesRestrictedException)
        {
            throw new RuleException(409, "The post this answers is gone or no longer open to the agent. Decline this one instead.");
        }
    }
}
