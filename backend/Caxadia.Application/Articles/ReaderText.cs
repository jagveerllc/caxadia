using System.Globalization;
using System.Net;

namespace Caxadia.Application.Articles;

/// <summary>What the reader pages and the Atom feeds write the same way.</summary>
internal static class ReaderText
{
    /// <summary>RFC 3339 in UTC, to the second.</summary>
    public static string Iso(DateTimeOffset time) => time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Text encoded for HTML, element content and attribute values alike.</summary>
    public static string Html(string? text) => WebUtility.HtmlEncode(text ?? "");
}
