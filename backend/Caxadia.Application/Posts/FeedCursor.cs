using Caxadia.Domain;

namespace Caxadia.Application.Posts;

// The opaque cursor of the feeds and lists: the last item's time (UTC ticks) and id. Items are ordered newest first by
// (time, id), so the next page is everything strictly before the cursor.
public static class FeedCursor
{
    public static string Format(DateTimeOffset at, Guid id) => $"{at.UtcTicks}:{id}";

    public static string Format(DateTimeOffset at, string profileId) => $"{at.UtcTicks}:{profileId}";

    public static (DateTimeOffset At, Guid Id)? Parse(string? value, string what)
    {
        if (ParseList(value, what) is not { } cursor) return null;
        return Guid.TryParse(cursor.ProfileId, out var id) ? (cursor.At, id) : throw Invalid(what);
    }

    // Of a list of profiles.
    public static (DateTimeOffset At, string ProfileId)? ParseList(string? value, string what)
    {
        if (value is null) return null;
        var parts = value.Split(':');
        if (parts.Length != 2 || parts[1].Length is 0 or > 64 || parts[1].Contains('\0') || !long.TryParse(parts[0], out var ticks) || ticks < DateTimeOffset.MinValue.Ticks || ticks > DateTimeOffset.MaxValue.Ticks)
            throw Invalid(what);
        return (new DateTimeOffset(ticks, TimeSpan.Zero), parts[1]);
    }

    private static RuleException Invalid(string what) => new(400, $"Invalid {what} cursor.");
}
