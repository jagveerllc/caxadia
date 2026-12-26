using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Posts;
using Caxadia.Application.Views;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Email;
using MediatR;

namespace Caxadia.Application.Notifications;

/// <summary>
/// The daily or weekly summary that a person asked for in Accounts: the most discussed posts of that time by whom they follow
/// and in their teams (<see cref="GetHighlightsQuery"/>).
/// </summary>
public sealed class DigestWriter(AbsentPerson people, ISender sender, Site site) : IDigestWriter
{
    private const int Posts = 7;

    public async Task<Digest?> WriteAsync(string sub, DigestWindow window, CancellationToken ct)
    {
        if (await people.Find(sub, ct) is not { } actor) return null;
        var posts = await sender.Send(new GetHighlightsQuery(actor, window.From, window.To, Posts), ct);
        if (posts.Count == 0) return null;
        var unseen = await sender.Send(new CountNewNotificationsQuery(actor), ct);
        return new($"{(window.Period == DigestPeriod.Daily ? "Today" : "This week")} on {site.Name}")
        {
            Intro = "The most discussed posts by those you follow and in your teams." + unseen switch
            {
                0 => "",
                1 => " One new notification waits for you, too.",
                >= CountNewNotificationsQuery.Cap => $" More than {CountNewNotificationsQuery.Cap - 1} new notifications wait for you, too.",
                _ => $" {unseen} new notifications wait for you, too.",
            },
            Items = [.. posts.Select(p => new EmailItem(Title(p), Text(p), site.Url($"/posts/{p.Id}")))],
            Action = new($"Open {site.Name}", site.Url("/")),
        };
    }

    // An article has a title. What somebody posted starts with who it was.
    private static string Title(PostDto post) => post.Title is { } title ? $"{post.Author.Shown()}: {title}" : $"{post.Author.Shown()} posted";

    private static string Text(PostDto post)
    {
        string[] counts = [Count(post.ReplyCount, "reply", "replies"), Count(post.LikeCount, "like", "likes"), Count(post.RepostCount, "repost", "reposts")];
        var said = post.Title is null ? NotificationText.QuoteOf(null, post.Body) : post.Excerpt;
        return string.Join("\n", new[] { said, string.Join(", ", counts.Where(c => c != "")) }.Where(line => !string.IsNullOrEmpty(line)));
    }

    private static string Count(int count, string one, string many) => count == 0 ? "" : $"{count} {(count == 1 ? one : many)}";
}
