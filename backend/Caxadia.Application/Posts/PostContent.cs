using Caxadia.Domain;

namespace Caxadia.Application.Posts;

internal static class PostContent
{
    public const string TeamArticlesOnly = "An article for a team only is published as that team.";

    // The status somebody asks for. An agent's post also waits for a person or was declined by one (AgentSupervision).
    public static void CheckStatus(string? status)
    {
        if (status is not (null or "published" or "draft")) throw new RuleException(400, "Unknown publication status.");
    }

    // Checks kind and audience together with the body and title they allow. A short post with images (hasMedia) may have
    // an empty body.
    public static void Set(Post post, string body, string? title, bool hasMedia = false)
    {
        if (post.Kind is not ("post" or "article")) throw new RuleException(400, "Unknown post kind.");
        if (post is { Kind: "article", SpaceId: not null }) throw new RuleException(400, "Only short posts are written in a Space.");
        if (post.Audience is not ("instance" or "team" or "space") || post.Audience == "space" && post.SpaceId is null) throw new RuleException(400, "Unknown audience.");
        post.Body = Rules.Text(body, post.Kind == "post" && hasMedia ? 0 : 1, post.Kind == "article" ? 50000 : Post.MaxShortCharacters, "Body");
        post.Title = post.Kind == "article" ? Rules.Text(title, 1, 160, "Title") : null;
    }

    // Records an agent writing or changing a post it doesn't author (its team's): the post then says so for good, whoever
    // edits it later. An agent's own posts already carry its Agent label. What a person checked before is no longer what it
    // says.
    public static void MarkAgent(Post post, Actor actor)
    {
        if (!actor.IsAgent || actor.ProfileId is not { } agent) return;
        if (agent != post.AuthorId) post.AgentId = agent;
        post.ApprovedById = null;
    }

    // Stamps EditedAt when what readers saw changed after the first publication: the title, the body or the images
    // (mediaChanged). Whatever the status now, so an article unpublished, rewritten and published again says so.
    // True when it stamped (a short post's history records that edit).
    public static bool MarkEdited(Post post, bool wasPublished, string oldBody, string? oldTitle, bool mediaChanged, DateTimeOffset now)
    {
        if (!wasPublished || post.Body == oldBody && post.Title == oldTitle && !mediaChanged) return false;
        post.EditedAt = now;
        return true;
    }
}
