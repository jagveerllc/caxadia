using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Articles;

/// <summary>
/// Article slugs: from the title at first publish, ASCII-folded, lowercase, <c>[a-z0-9]+</c> runs
/// joined by <c>-</c>, at most 80 characters, <c>article</c> when nothing is left. Unique per author (<c>-2</c>,
/// <c>-3</c>, ... on a collision, still within 80 characters) and never changed afterwards.
/// </summary>
public sealed partial class ArticleSlugs(ICaxadiaDbContext db)
{
    public const int MaxLength = 80;
    public const string Fallback = "article";

    /// <summary>A free slug for this author's next published article.</summary>
    public async Task<string> Next(string authorId, string? title, CancellationToken ct)
    {
        var root = From(title);
        for (var n = 1; n <= 1000; n++)
        {
            var candidate = n == 1 ? root : WithSuffix(root, n.ToString(CultureInfo.InvariantCulture));
            if (!await db.Posts.AnyAsync(p => p.AuthorId == authorId && p.Slug == candidate, ct)) return candidate;
        }
        return WithSuffix(root, Guid.NewGuid().ToString("N")[..8]);
    }

    /// <summary>The slug a title folds to, before making it unique.</summary>
    public static string From(string? title)
    {
        var decomposed = (title ?? "").Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            folded.Append(c switch
            {
                'ß' => "ss",
                'æ' or 'Æ' => "ae",
                'œ' or 'Œ' => "oe",
                'ø' or 'Ø' => "o",
                'đ' or 'Đ' or 'ð' or 'Ð' => "d",
                'ł' or 'Ł' => "l",
                'þ' or 'Þ' => "th",
                'ı' => "i",
                _ => c.ToString()
            });
        }
        var slug = NotSlug().Replace(folded.ToString().ToLowerInvariant(), "-").Trim('-');
        slug = Truncate(slug, MaxLength);
        return slug.Length == 0 ? Fallback : slug;
    }

    /// <summary>Whether a reader URL segment could be a slug at all (checked before any lookup).</summary>
    public static bool IsWellFormed(string? slug) => slug is { Length: > 0 and <= MaxLength } && SlugPattern().IsMatch(slug);

    private static string WithSuffix(string root, string suffix) => Truncate(root, MaxLength - suffix.Length - 1) + "-" + suffix;

    private static string Truncate(string slug, int length) => slug.Length <= length ? slug : slug[..length].TrimEnd('-');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();
}
