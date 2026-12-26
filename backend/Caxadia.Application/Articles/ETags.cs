using System.Security.Cryptography;
using System.Text;

namespace Caxadia.Application.Articles;

/// <summary>Weak entity tags for the reader pages, feeds, sitemap and stylesheet.</summary>
public static class ETags
{
    /// <summary>A weak validator over the bytes of a response: every input that shapes it (the article, its author,
    /// its cover, the instance name and URL) changes it.</summary>
    public static string Weak(string content) =>
        "W/\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)).AsSpan(0, 16)) + "\"";

    /// <summary>If-None-Match against a weak ETag (weak comparison, RFC 9110 §13.1.2): <c>*</c> or any listed tag.</summary>
    public static bool Matches(string? ifNoneMatch, string etag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch)) return false;
        var opaque = Opaque(etag);
        foreach (var candidate in ifNoneMatch.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (candidate == "*" || Opaque(candidate) == opaque) return true;
        return false;

        static string Opaque(string tag) => tag.StartsWith("W/", StringComparison.Ordinal) ? tag[2..] : tag;
    }
}
