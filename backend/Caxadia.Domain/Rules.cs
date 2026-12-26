using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Caxadia.Domain;

public static partial class Rules
{
    // max counts characters as people see them. One can take several code points (a family emoji, stacked accents), so a
    // field in a sized column also says how much it can store.
    public static string Text(string? value, int min, int max, string field, int stored = int.MaxValue)
    {
        var text = Clean(value) ?? "";
        var length = new StringInfo(text).LengthInTextElements;
        if (length < min || length > max || text.EnumerateRunes().Count() > stored) throw new RuleException(400, $"{field} must contain {min}–{max} characters.");
        return text;
    }

    /// <summary>
    /// The text without spaces around it, with every line end as <c>\n</c>, and without the characters that show nothing and
    /// that a feed or the database can't hold: control characters other than tabs, and the two that Unicode keeps out of texts.
    /// </summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static string? Clean(string? value) => value is null ? null : Unshowable().Replace(value.ReplaceLineEndings("\n"), "").Trim();

    [GeneratedRegex(@"[\p{Cc}\uFFFE\uFFFF-[\n\t]]")]
    private static partial Regex Unshowable();

    public static void Role(string kind, string role)
    {
        if (role is not ("Owner" or "Admin" or "Member" or "Viewer")) throw new RuleException(400, "Unknown member role.");
        if (kind == "agent" && role is not ("Member" or "Viewer")) throw new RuleException(400, "Agents cannot own or administer a team.");
    }
    /// <summary>The roles that publish as a team (CanPublish), for queries that need the list.</summary>
    public static readonly string[] PublishingRoles = ["Owner", "Admin", "Member"];
    public static bool CanPublish(string? role) => role is not null && PublishingRoles.Contains(role);
    public static bool CanManage(string? role) => role is "Owner" or "Admin";
    /// <summary>
    /// Whether a person with this role writes under their own name in the team's own (team-only) conversations: whoever
    /// publishes as the team does, and a Viewer only replies, where the team lets its Viewers.
    /// </summary>
    public static bool CanSpeak(string? role, bool viewersCanReply, bool reply) => CanPublish(role) || reply && viewersCanReply && role == "Viewer";
}
