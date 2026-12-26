using System.Security.Cryptography;
using System.Text;
using Caxadia.Application.Common;
using Caxadia.Application.Links;
using Caxadia.Application.Mentions;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Feeds;
using Jagveer.Platform.Runtime.Outbound;

namespace Caxadia.Application.Agents;

/// <param name="Key">What an <see cref="AgentFeed"/> remembers it by.</param>
/// <param name="Text">The post it makes. Empty where it has nothing to say.</param>
public sealed record FeedEntry(string Key, DateTimeOffset? PublishedAt, string Text);

/// <summary>What a feed answered: its entries in its own order.</summary>
public sealed record FeedAnswer(string Title, IReadOnlyList<FeedEntry> Entries, string? ETag, DateTimeOffset? LastModified);

/// <summary>Reads the feeds that agents post from. A refusal is a <see cref="RuleException"/> with a sentence for the team.</summary>
public sealed class FeedReader(OutboundHttp http)
{
    private const int MaxTitle = 150, MaxSummary = 280, MaxAddress = 300, MaxBytes = 2 * 1024 * 1024;
    private const string UserAgent = "Mozilla/5.0 (compatible; Caxadia feed reader)";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static AgentFeedDto View(AgentFeed feed) => new(feed.Url, feed.Title, feed.Audience, feed.CheckedAt, feed.PostedAt, feed.Error);

    /// <summary>The feed at an address, or the one that the page there names.</summary>
    public async Task<(string Url, FeedAnswer Answer)> Find(string url, CancellationToken ct)
    {
        var response = await Get(new(url), ct);
        if (response.ContentHeaders.ContentType?.MediaType is "text/html" or "application/xhtml+xml" && PageSummary.FeedOf(response.Text) is { } named
            && Uri.TryCreate(response.Url, named, out var address) && address.AbsoluteUri.Length <= AgentFeed.MaxUrl)
            (url, response) = (address.AbsoluteUri, await Get(new(address.AbsoluteUri), ct));
        return (url, Read(response));
    }

    /// <summary>What a feed has now, or null when nothing changed since it was read.</summary>
    public async Task<FeedAnswer?> Check(AgentFeed feed, CancellationToken ct)
    {
        var known = new List<KeyValuePair<string, string>>();
        if (feed.ETag is { } etag) known.Add(new("If-None-Match", etag));
        if (feed.LastModified is { } modified) known.Add(new("If-Modified-Since", modified.ToString("R")));
        var response = await Get(new(feed.Url) { Headers = known }, ct);
        return response.Status == System.Net.HttpStatusCode.NotModified ? null : Read(response);
    }

    private async Task<OutboundResponse> Get(OutboundRequest request, CancellationToken ct)
    {
        try
        {
            var response = await http.SendAsync(request with { Headers = [.. request.Headers, new("Accept", Feed.MediaTypes), new("User-Agent", UserAgent)], MaxBytes = MaxBytes, Timeout = Timeout }, ct);
            return response.IsSuccess || response.Status == System.Net.HttpStatusCode.NotModified ? response : throw new RuleException(400, $"{response.Url.Host} answered {(int)response.Status}.");
        }
        catch (OutboundException refusal)
        {
            throw new RuleException(400, refusal.Message);
        }
    }

    private static FeedAnswer Read(OutboundResponse response)
    {
        try
        {
            var feed = Feed.Read(response.Text, response.Url);
            return new(TextRules.Shorten(feed.Title != "" ? feed.Title : response.Url.Host, AgentFeed.MaxTitle), [.. feed.Items.Select(item => new FeedEntry(Key(item.Id), item.PublishedAt, Text(item)))],
                response.Headers.ETag?.ToString(), response.ContentHeaders.LastModified);
        }
        catch (InvalidDataException refusal)
        {
            throw new RuleException(400, refusal.Message);
        }
    }

    private static string Key(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];

    // The title, how the text begins and the address, within the length of a post. Whoever writes the feed mentions nobody here.
    private static string Text(FeedItem item)
    {
        var (title, summary) = (Plain(item.Title), Plain(item.Summary));
        var address = item.Url?.AbsoluteUri is { Length: <= MaxAddress } url ? url : "";
        var parts = new List<string> { title != "" ? TextRules.Shorten(title, MaxTitle) : TextRules.Shorten(summary, MaxSummary), address };
        var room = Post.MaxShortCharacters - parts.Sum(part => part.Length + 2);
        if (title != "" && room > 40 && !summary.StartsWith(title, StringComparison.OrdinalIgnoreCase)) parts.Insert(1, TextRules.Shorten(summary, Math.Min(room, MaxSummary)));
        return string.Join("\n\n", parts.Where(part => part != ""));
    }

    private static string Plain(string text) => PostMentions.HandlePattern().Replace(text, "$1");
}
