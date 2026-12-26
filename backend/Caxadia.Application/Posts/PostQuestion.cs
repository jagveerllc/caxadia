using Caxadia.Domain;

namespace Caxadia.Application.Posts;

/// <summary>
/// The one thing a new short post can ask its readers: to choose an option of a poll, or to come to an event. A poll stays as
/// it was published. The time and place of an event can change, and who comes is told (<c>INotifier.NotifyEventChanged</c>).
/// </summary>
internal static class PostQuestion
{
    public const int MinOptions = 2, MaxOptions = 4, MaxOptionCharacters = 60, MaxPollDays = 14, MaxPlaceCharacters = 120;

    /// <summary>
    /// Sets both on a post before it is saved, once its kind and what it answers are known. Null keeps what is there, a poll without
    /// options or an event without a start takes it off.
    /// </summary>
    /// <returns>True when a published event is now at another time or place.</returns>
    public static bool Set(Post post, SavePoll? poll, SaveEvent? planned, DateTimeOffset now)
    {
        if (poll is null && planned is null) return false;
        if (post.Kind != "post" || (post.ReplyToId ?? post.QuoteOfId) is not null) throw new RuleException(400, "Only a new short post can have a poll or an event.");
        var published = post.PublishedAt is not null;
        if (poll is not null) SetPoll(post, poll, published);
        var moved = planned is not null && SetEvent(post, planned, published, now);
        if (post.PollOptions is not null && post.EventAt is not null) throw new RuleException(400, "A post has a poll or an event, not both.");
        return moved;
    }

    private static void SetPoll(Post post, SavePoll poll, bool published)
    {
        var options = poll.Options.Select(o => Rules.Text(o, 1, MaxOptionCharacters, "An option")).ToArray();
        if (published)
        {
            if (!options.SequenceEqual(post.PollOptions ?? []) || options.Length > 0 && poll.Days != post.PollDays) throw new RuleException(409, "A poll can't change once it is published.");
            return;
        }
        if (options.Length == 0)
        {
            (post.PollOptions, post.PollDays) = (null, null);
            return;
        }
        if (options.Length is < MinOptions or > MaxOptions || options.Distinct(StringComparer.OrdinalIgnoreCase).Count() < options.Length)
            throw new RuleException(400, $"A poll needs {MinOptions} to {MaxOptions} different options.");
        if (poll.Days is < 1 or > MaxPollDays) throw new RuleException(400, $"A poll is open for 1 to {MaxPollDays} days.");
        (post.PollOptions, post.PollDays) = (options, poll.Days);
    }

    private static bool SetEvent(Post post, SaveEvent planned, bool published, DateTimeOffset now)
    {
        if (published && (planned.StartsAt is null) != (post.EventAt is null)) throw new RuleException(409, "An event can't be added or taken off once the post is published.");
        var before = (post.EventAt, post.EventEndsAt, post.EventPlace);
        (DateTimeOffset?, DateTimeOffset?, string?) after = planned.StartsAt is null ? (null, null, null)
            : (Utc(planned.StartsAt), Utc(planned.EndsAt), Rules.Text(planned.Place, 0, MaxPlaceCharacters, "The place"));
        if (after == before) return false;
        (post.EventAt, post.EventEndsAt, post.EventPlace) = after;
        if (post.EventAt <= now) throw new RuleException(400, "Choose a start that is still to come.");
        if (post.EventEndsAt <= post.EventAt) throw new RuleException(400, "An event ends after it starts.");
        return published;
    }

    // The same instant when it is saved and read again, at PostgreSQL's precision.
    private static DateTimeOffset? Utc(DateTimeOffset? at) => at is { } time ? new DateTimeOffset(time.UtcTicks - time.UtcTicks % 10, TimeSpan.Zero) : null;
}
