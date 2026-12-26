using Caxadia.Application.Common;
using Caxadia.Application.Views;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;

namespace Caxadia.Application.Notifications;

/// <summary>
/// What a notification says and where it leads. The server writes it, so that the page, an email and an assistant say the
/// same.
/// </summary>
/// <param name="Text">The whole sentence: "Ana, Bo and 3 others liked your post."</param>
/// <param name="Place">The team it happened in, where the sentence doesn't name it.</param>
/// <param name="Url">An address in the app.</param>
internal sealed record NotificationText(string Text, string? Quote, string? Place, string Url)
{
    private const int QuoteLength = 280;

    /// <param name="who">The first of those who did it, the newest first.</param>
    /// <param name="count">How many did it.</param>
    /// <param name="addressee">The profile it was addressed to: the reader, or a team or agent of theirs.</param>
    /// <param name="team">The team it came through, if any.</param>
    /// <param name="space">The Space it is about, if any.</param>
    public static NotificationText Of(Notification notification, IReadOnlyList<ProfileDto> who, int count, Profile addressee, Workspace? team, Space? space, PostDto? post)
    {
        var mine = addressee.Id == notification.RecipientId;
        var names = Names(who, count);
        var whom = mine ? "you" : addressee.Shown();
        var whose = mine ? "your" : $"{addressee.Shown()}’s";
        var text = notification.Kind switch
        {
            "export_ready" => team is null ? "Your export is ready." : $"The export of {team.Name} is ready.",
            "space_request" => $"{names} asks to join {space!.Name}.",
            "space_accepted" => $"{names} let {whom} into {space!.Name}.",
            "space_yours" => $"{space!.Name} belongs to you now. The account or team it belonged to was deleted.",
            _ => Sentence(notification.Kind, names, whom, whose),
        };
        var url = notification.Kind switch
        {
            "follow" => count > 1 ? $"/u/{addressee.Handle}/followers" : $"/u/{who[0].Handle}",
            "export_ready" => team is null ? "/settings" : $"/w/{team.Slug}/settings",
            "waiting" => $"/w/{team!.Slug}/approvals",
            "space_request" => $"/s/{space!.Slug}/members",
            "space_accepted" or "space_yours" => $"/s/{space!.Slug}",
            _ => $"/posts/{notification.PostId}",
        };
        var named = notification.Kind == "export_ready" || team?.ProfileId == addressee.Id && notification.Kind is not ("conversation" or "waiting" or "comment");
        return new(text, post is null ? null : notification.Kind == "declined" ? post.DeclineReason : QuoteOf(post.Title, post.Body), named ? null : team?.Name, url);
    }

    public static string QuoteOf(string? title, string body) => TextRules.Shorten(title ?? body, QuoteLength);

    /// <param name="kind">A <see cref="Notification.Kind"/> that somebody caused.</param>
    /// <param name="whose">The same as <paramref name="whom"/>, as the owner of a post.</param>
    public static string Sentence(string kind, string names, string whom, string whose) => kind switch
    {
        "like" => $"{names} liked {whose} post.",
        "repost" => $"{names} reposted {whose} post.",
        "reply" => $"{names} replied to {whose} post.",
        "quote" => $"{names} quoted {whose} post.",
        "coming" => $"{names} will come to {whose} event.",
        "event_changed" => $"{names} changed the time or place of an event that you are coming to.",
        "article" => $"{names} published an article.",
        "mention" => $"{names} mentioned {whom}.",
        "conversation" => $"{names} replied in a conversation.",
        "follow" => $"{names} started following {whom}.",
        "waiting" => $"{names} wrote something that waits for approval.",
        "comment" => $"{names} commented on a draft.",
        "approved" => $"{names} published {whose} post.",
        "declined" => $"{names} declined {whose} post.",
        _ => throw new InvalidOperationException($"No text for the notification kind {kind}."),
    };

    // "Ana", "Ana and Bo", "Ana, Bo and Cy", "Ana, Bo and 3 others".
    private static string Names(IReadOnlyList<ProfileDto> who, int count)
    {
        var names = who.Take(count > who.Count ? 2 : who.Count).Select(p => p.Shown()).ToList();
        if (count - names.Count is > 0 and var others) names.Add(others == 1 ? "1 other" : $"{others} others");
        return names.Count == 1 ? names[0] : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }
}
