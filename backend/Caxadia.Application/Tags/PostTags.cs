using System.Text;
using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Articles;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Tags;

/// <summary>
/// #hashtags. A tag is <c>#</c> and up to 50 letters, marks, digits and underscores with at least one
/// letter, found like a mention: not inside a word (nor after <c>&amp;</c>, <c>#</c> or <c>/</c>, so URL fragments and
/// <c>##</c> aren't tags). Tags are stored normalized (NFKC, lower case, without the <c>#</c>) for each published post:
/// a short post's text outside URLs, an article's text outside code and links. Every reader of the rows goes through
/// <c>ContentAccess</c> for the posts they belong to.
/// </summary>
public sealed partial class PostTags(ICaxadiaDbContext db)
{
    // Tags kept per post, and the longest tag.
    public const int MaxTags = 20, MaxLength = 50;

    // The SPA's linkify uses the same pattern (features/posts/post-text.ts), and so does the article renderer. A tag
    // can't continue past 50 characters: a longer run is no tag at all.
    [GeneratedRegex(@"(?<![\p{L}\p{M}\p{N}_&#/])#([\p{L}\p{M}\p{N}_]{1,50})(?![\p{L}\p{M}\p{N}_])")]
    public static partial Regex TagPattern();

    // URLs as the SPA links them: a tag inside one (a fragment, a query) is part of the link, not a tag.
    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase)]
    public static partial Regex UrlPattern();

    [GeneratedRegex(@"^[\p{L}\p{M}\p{N}_]+$")]
    private static partial Regex TagCharacters();

    /// <summary>
    /// The normalized tag for a tag as written (with or without its <c>#</c>), or null when it isn't a tag: NFKC, then
    /// lower case, at most 50 letters, marks, digits and underscores, with a letter.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (value is null) return null;
        var tag = value.Trim();
        if (tag.StartsWith('#')) tag = tag[1..];
        if (tag.Length == 0) return null;
        try { tag = tag.Normalize(NormalizationForm.FormKC).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }   // a lone surrogate can't be normalized
        return tag.Length <= MaxLength && TagCharacters().IsMatch(tag) && tag.Any(char.IsLetter) ? tag : null;
    }

    /// <summary>The distinct tags in plain text (a short post), in order of first appearance, at most <see cref="MaxTags"/>.</summary>
    public static List<string> InText(string text) => InTexts([text]);

    /// <summary>The distinct tags in several runs of text, each read on its own, in order of first appearance.</summary>
    public static List<string> InTexts(IEnumerable<string> texts) =>
        texts.Where(t => t.Contains('#'))
            .SelectMany(t => TagPattern().Matches(UrlPattern().Replace(t, " ")).Select(m => Normalize(m.Groups[1].Value)))
            .OfType<string>().Distinct().Take(MaxTags).ToList();

    /// <summary>A post's tags: a short post's text, or an article's text outside code and links (its title isn't read).</summary>
    public static List<string> Of(Post post) => !post.Body.Contains('#') ? [] : post.Kind == "article" ? ArticleRenderer.Tags(post.Body) : InText(post.Body);

    /// <summary>
    /// Called before saving a created or updated post: recomputes its tag rows from the text (none unless it is published).
    /// </summary>
    public async Task Sync(Post post, CancellationToken ct)
    {
        List<string> tags = post.Status == "published" && post.DeletedAt == null ? Of(post) : [];
        var existing = await db.PostTags.Where(t => t.PostId == post.Id).ToListAsync(ct);
        db.PostTags.RemoveRange(existing.Where(e => !tags.Contains(e.Tag)));
        foreach (var tag in tags.Where(t => existing.All(e => e.Tag != t))) db.PostTags.Add(new PostTag { PostId = post.Id, Tag = tag });
    }
}
