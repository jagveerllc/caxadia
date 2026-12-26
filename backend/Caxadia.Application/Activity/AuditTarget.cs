using System.Globalization;
using System.Text.RegularExpressions;

namespace Caxadia.Application.Activity;

/// <summary>
/// What an audit entry's target names, read from its text by action (AuditLog's callers write these formats). Whoever shows an entry
/// checks <see cref="ProfileId"/> first: it can be somebody whom the reader may not see now.
/// </summary>
/// <param name="Kind"><c>post</c>, <c>media</c>, <c>credential</c>, <c>api-key</c>, <c>profile</c>, <c>space</c>, <c>team</c> or
/// <c>none</c> for an action this version doesn't know.</param>
/// <param name="ProfileId">The person or agent it is about, or whose API key it is.</param>
/// <param name="Name">What its owner called the API key.</param>
internal sealed partial record AuditTarget(string Kind, Guid? Id = null, string? ProfileId = null, string? Role = null, int? Revision = null, string? Space = null, string? Name = null)
{
    public static AuditTarget Of(string action, string target)
    {
        Guid? first = Guids().Match(target) is { Success: true } guid ? Guid.Parse(guid.Value) : null;
        var role = AsRole().Match(target) is { Success: true } r ? r.Groups[1].Value : null;
        return action switch
        {
            "post.create" or "post.edit" or "post.approve" or "post.decline" or "post.delete" or "post.pin" or "post.unpin" when first is not null => new("post", first),
            "article.restore" when first is not null => new("post", first, Revision: AtRevision().Match(target) is { Success: true } n ? int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture) : null),
            "media.edit" when first is not null => new("media", first),
            "credential.create" or "credential.revoke" when first is not null => new("credential", first),
            "key.create" or "key.revoke" when target.Split(' ', 3) is [_, var owner, .. var name] => new("api-key", first, owner, Name: name.FirstOrDefault()),
            "agent.create" or "agent.change" or "agent.pause" or "agent.resume" or "agent.feed" or "agent.role" or "agent.remove" or "agent.role.accounts" or "agent.remove.accounts"
                => new("profile", ProfileId: target.Split(' ')[0], Role: action == "agent.role.accounts" ? "Viewer" : role),
            "space.create" or "space.change" or "space.delete" or "space.restore" => new("space", Space: target),
            "space.role" or "space.remove" when target.Split(' ') is [var member, var space, ..] parts => new("profile", ProfileId: member, Role: parts.ElementAtOrDefault(2), Space: space),
            "team.viewers-reply.on" or "team.viewers-reply.off" => new("team", first),
            _ => new("none"),
        };
    }

    /// <summary>The target's text for a reader who may not see <see cref="ProfileId"/>: without them and what they called their key.</summary>
    public string Hide(string target) => Kind switch
    {
        "api-key" => $"{Id} hidden",
        "profile" => target.Replace(ProfileId!, "hidden", StringComparison.Ordinal),
        _ => "hidden",
    };

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex Guids();
    [GeneratedRegex(" as (Member|Viewer)$")]
    private static partial Regex AsRole();
    [GeneratedRegex(":(\\d+)$")]
    private static partial Regex AtRevision();
}
