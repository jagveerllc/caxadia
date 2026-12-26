namespace Caxadia.Application.Common;

/// <summary>This installation, for pages, feeds and links that leave it.</summary>
/// <param name="Name">The name it shows.</param>
/// <param name="Address">Where people open it, without a trailing slash.</param>
public sealed record Site(string Name, string Address)
{
    /// <summary>The full address of one of its paths. An address that is already full stays as it is.</summary>
    public string Url(string path) => Uri.TryCreate(path, UriKind.Absolute, out var full) && full.Scheme is "http" or "https" ? path : $"{Address}/{path.TrimStart('/')}";

    /// <summary>Whether an address leads into this app.</summary>
    public bool Has(Uri url) => string.Equals(url.Authority, new Uri(Address).Authority, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A published article's own page, or with a post's id a short post's. It never changes unless its author changes their
    /// handle.
    /// </summary>
    public static string ReadPath(string handle, string slug) => $"/read/{Uri.EscapeDataString(handle)}/{Uri.EscapeDataString(slug)}";
}
