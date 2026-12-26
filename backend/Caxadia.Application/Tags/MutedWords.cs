using System.Text;
using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using Caxadia.Domain;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Tags;

/// <summary>
/// Muted words and tags: an account setting of a person signed in to the app. A value is a word, a phrase
/// or a <c>#tag</c>; feeds collapse the posts that contain one (<c>PostDto.MutedWords</c>) and the app shows them on
/// request. A word or phrase matches where it appears in a post's title or text as whole words (so a tag in the text
/// counts, and <c>cat</c> doesn't match "category"), ignoring case and repeated spaces; a <c>#tag</c> matches only posts
/// with that tag. In scripts written without spaces (Chinese, Japanese, Thai, ...) a value matches inside longer text.
/// </summary>
public static partial class MutedWordRules
{
    public const int MaxWords = 100, MaxLength = 100;

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}_]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"^[\p{L}\p{M}\p{N}_]+( [\p{L}\p{M}\p{N}_]+)*$")]
    private static partial Regex WordsOnly();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}\p{IsCJKUnifiedIdeographsExtensionA}\p{IsHiragana}\p{IsKatakana}\p{IsThai}\p{IsLao}\p{IsKhmer}\p{IsMyanmar}\p{IsTibetan}]")]
    private static partial Regex Unspaced();

    /// <summary>NFKC and lower case, as values and post text are compared.</summary>
    public static string Fold(string text)
    {
        try { return text.Normalize(NormalizationForm.FormKC).ToLowerInvariant(); }
        catch (ArgumentException) { return text.ToLowerInvariant(); }   // a lone surrogate can't be normalized
    }

    /// <summary>
    /// The stored form of a value as typed, or null when it can't be muted: trimmed, whitespace collapsed, folded; a
    /// <c>#tag</c> must be a tag (<see cref="PostTags.Normalize"/>). At most <see cref="MaxLength"/> characters.
    /// </summary>
    public static string? Normalize(string? value)
    {
        var text = Fold(Whitespace().Replace(value ?? "", " ").Trim());
        if (text.Length is 0 or > MaxLength) return null;
        if (!text.StartsWith('#')) return text;
        return PostTags.Normalize(text) is { } tag ? "#" + tag : null;
    }

    /// <summary>Words in folded text: runs of letters, marks, digits and underscores.</summary>
    public static List<string> Words(string folded) => Word().Matches(folded).Select(m => m.Value).ToList();

    /// <summary>Whether a value is plain words (matched word by word), rather than text with symbols or unspaced script.</summary>
    public static bool IsPlainWords(string value) => WordsOnly().IsMatch(value) && !Unspaced().IsMatch(value);

    /// <summary>
    /// A pattern for any other value: the value with any whitespace between its parts, not continuing a word at either
    /// end (unless that end is a symbol or in an unspaced script).
    /// </summary>
    public static Regex Pattern(string value)
    {
        static bool Bounded(char c) => (char.IsLetterOrDigit(c) || c == '_') && !Unspaced().IsMatch(c.ToString());
        var body = string.Join(@"\s+", value.Split(' ').Select(Regex.Escape));
        var pattern = (Bounded(value[0]) ? @"(?<![\p{L}\p{M}\p{N}_])" : "") + body + (Bounded(value[^1]) ? @"(?![\p{L}\p{M}\p{N}_])" : "");
        return new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }
}

/// <summary>A person's active muted values, ready to test posts against (one per request).</summary>
public sealed class MutedWordSet
{
    private sealed record Entry(string Value, string? Tag, string[] Words, Regex? Pattern);

    private readonly List<Entry> entries;

    public MutedWordSet(IEnumerable<string> values) =>
        entries = values.Select(v => v.StartsWith('#') ? new Entry(v, v[1..], [], null)
            : MutedWordRules.IsPlainWords(v) ? new Entry(v, null, v.Split(' '), null)
            : new Entry(v, null, [], MutedWordRules.Pattern(v))).ToList();

    public bool IsEmpty => entries.Count == 0;
    public bool HasTags => entries.Any(e => e.Tag is not null);

    /// <summary>Whether a tag is muted: as itself, or by a muted single word of the same name.</summary>
    public bool MutesTag(string tag) => entries.Any(e => e.Tag == tag || e.Words is [var word] && word == tag);

    /// <summary>The muted values a post matches, in the order they were muted.</summary>
    public List<string> Matches(string? title, string body, IReadOnlyCollection<string> tags)
    {
        if (entries.Count == 0) return [];
        var text = MutedWordRules.Fold(title is null ? body : title + "\n" + body);
        var words = MutedWordRules.Words(text);
        var positions = new Dictionary<string, List<int>>();
        for (var i = 0; i < words.Count; i++)
        {
            if (!positions.TryGetValue(words[i], out var at)) positions[words[i]] = at = [];
            at.Add(i);
        }
        var matched = new List<string>();
        foreach (var entry in entries)
        {
            var hit = entry.Tag is not null ? tags.Contains(entry.Tag)
                : entry.Pattern is { } pattern ? Found(pattern, text)
                : positions.TryGetValue(entry.Words[0], out var starts) &&
                  starts.Any(s => s + entry.Words.Length <= words.Count && entry.Words.Select((w, k) => words[s + k] == w).All(same => same));
            if (hit) matched.Add(entry.Value);
        }
        return matched;
    }

    private static bool Found(Regex pattern, string text)
    {
        try { return pattern.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return false; }
    }
}

/// <summary>Reads a person's muted values and marks the feed entries that contain them.</summary>
public sealed class MutedWords(ICaxadiaDbContext db, TimeProvider time)
{
    /// <summary>The actor's active muted values (none for an agent, which has no account settings).</summary>
    public async Task<MutedWordSet> For(Actor actor, CancellationToken ct)
    {
        if (actor.ProfileId is not { } self || actor.IsAgent) return new([]);
        var now = time.GetUtcNow();
        var values = await db.MutedWords.Where(m => m.ProfileId == self && (m.ExpiresAt == null || m.ExpiresAt > now))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Value).Select(m => m.Value).ToListAsync(ct);
        return new(values);
    }

    /// <summary>
    /// Sets <c>MutedWords</c> on each entry that contains one of the actor's muted values, except posts the actor wrote or
    /// may edit. Tags come from the stored rows, so only one query is added, and only when a tag is muted.
    /// </summary>
    public async Task<IReadOnlyList<PostDto>> Mark(IReadOnlyList<PostDto> items, Actor actor, CancellationToken ct)
    {
        if (items.Count == 0) return items;
        var muted = await For(actor, ct);
        if (muted.IsEmpty) return items;
        var candidates = items.Where(p => !p.CanEdit && p.Author.Id != actor.ProfileId).ToList();
        if (candidates.Count == 0) return items;
        var ids = candidates.Select(p => p.Id).ToList();
        var tags = !muted.HasTags ? Array.Empty<Guid>().ToLookup(id => id, _ => "")
            : (await db.PostTags.Where(t => ids.Contains(t.PostId)).Select(t => new { t.PostId, t.Tag }).ToListAsync(ct)).ToLookup(t => t.PostId, t => t.Tag);
        return items.Select(p =>
        {
            if (!ids.Contains(p.Id)) return p;
            var matches = muted.Matches(p.Title, p.Body, tags[p.Id].ToList());
            return matches.Count == 0 ? p : p with { MutedWords = matches };
        }).ToList();
    }
}

/// <summary>The signed-in person's muted words and tags that haven't expired, oldest first (<c>GET /api/me/muted-words</c>).</summary>
public sealed record ListMutedWordsQuery(Actor Actor) : IRequest<IReadOnlyList<MutedWordDto>>;

public sealed class ListMutedWordsQueryHandler(ICaxadiaDbContext db, TimeProvider time) : IRequestHandler<ListMutedWordsQuery, IReadOnlyList<MutedWordDto>>
{
    public async Task<IReadOnlyList<MutedWordDto>> Handle(ListMutedWordsQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        var now = time.GetUtcNow();
        return await db.MutedWords.Where(m => m.ProfileId == self && (m.ExpiresAt == null || m.ExpiresAt > now))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Value)
            .Select(m => new MutedWordDto(m.Id, m.Value, m.CreatedAt, m.ExpiresAt)).ToListAsync(ct);
    }
}

/// <summary>
/// Mutes a word, phrase or <c>#tag</c> until <c>ExpiresAt</c> (or for good) (<c>POST /api/me/muted-words</c>). Muting a
/// value again changes when it ends. Expired values are removed here.
/// </summary>
public sealed record AddMutedWordCommand(Actor Actor, AddMutedWord Word) : IRequest<AddedMutedWord>, IWriteRequest;

public sealed record AddedMutedWord(MutedWordDto Word, bool Created);

public sealed class AddMutedWordCommandValidator : AbstractValidator<AddMutedWordCommand>
{
    public AddMutedWordCommandValidator()
    {
        RuleFor(x => x.Word).NotNull().WithMessage("Say what to mute.");
        RuleFor(x => x.Word.Value).Must(v => MutedWordRules.Normalize(v) is not null)
            .WithMessage($"Mute a word, a phrase or a #tag of at most {MutedWordRules.MaxLength} characters.").When(x => x.Word is not null);
    }
}

public sealed class AddMutedWordCommandHandler(ICaxadiaDbContext db, TimeProvider time) : IRequestHandler<AddMutedWordCommand, AddedMutedWord>
{
    public async Task<AddedMutedWord> Handle(AddMutedWordCommand command, CancellationToken ct)
    {
        ContentAccess.RequireHuman(command.Actor);
        var self = command.Actor.Require();
        var value = MutedWordRules.Normalize(command.Word.Value)!;
        var now = time.GetUtcNow();
        if (command.Word.ExpiresAt is { } ends && ends <= now) throw new RuleException(400, "The end of a mute must be in the future.");
        await db.MutedWords.Where(m => m.ProfileId == self && m.ExpiresAt != null && m.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        var word = await db.MutedWords.SingleOrDefaultAsync(m => m.ProfileId == self && m.Value == value, ct);
        var created = word is null;
        if (word is null)
        {
            if (await db.MutedWords.CountAsync(m => m.ProfileId == self, ct) >= MutedWordRules.MaxWords)
                throw new RuleException(400, $"You can mute at most {MutedWordRules.MaxWords} words and tags. Remove one first.");
            word = new MutedWord { ProfileId = self, Value = value, CreatedAt = now };
            db.MutedWords.Add(word);
        }
        word.ExpiresAt = command.Word.ExpiresAt;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (created)
        {
            // The same value muted twice at once: the other request's row stands, with its end.
            db.ChangeTracker.Entries<MutedWord>().ToList().ForEach(e => e.State = EntityState.Detached);
            word = await db.MutedWords.SingleAsync(m => m.ProfileId == self && m.Value == value, ct);
            created = false;
        }
        return new(new MutedWordDto(word.Id, word.Value, word.CreatedAt, word.ExpiresAt), created);
    }
}

/// <summary>Unmutes one of the person's muted values (<c>DELETE /api/me/muted-words/{id}</c>); 404 for anyone else's.</summary>
public sealed record RemoveMutedWordCommand(Actor Actor, Guid Id) : IRequest<Unit>, IWriteRequest;

public sealed class RemoveMutedWordCommandHandler(ICaxadiaDbContext db) : IRequestHandler<RemoveMutedWordCommand, Unit>
{
    public async Task<Unit> Handle(RemoveMutedWordCommand command, CancellationToken ct)
    {
        ContentAccess.RequireHuman(command.Actor);
        var self = command.Actor.Require();
        if (await db.MutedWords.Where(m => m.Id == command.Id && m.ProfileId == self).ExecuteDeleteAsync(ct) == 0)
            throw new RuleException(404, "This muted word was not found.");
        return Unit.Value;
    }
}
