using Caxadia.Domain;
using FluentValidation;

namespace Caxadia.Application.Common;

public static class TextRules
{
    // Rules.Text as a validator rule: the same grapheme count and the same message.
    public static IRuleBuilderOptionsConditions<T, string?> Text<T>(this IRuleBuilder<T, string?> rule, int min, int max, string field, int stored = int.MaxValue) =>
        rule.Custom((value, context) =>
        {
            try { Rules.Text(value, min, max, field, stored); }
            catch (RuleException error) { context.AddFailure(error.Message); }
        });

    /// <summary>
    /// At most <paramref name="length"/> UTF-16 units of <paramref name="value"/>, never ending inside a surrogate pair:
    /// an emoji at the cut stays whole or goes, so no lone surrogate reaches JSON or the database.
    /// </summary>
    public static string Cut(string value, int length) =>
        value.Length <= length ? value : value[..(length > 0 && char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];

    /// <summary>The same, with an ellipsis for what was cut.</summary>
    public static string Shorten(string value, int length) => value.Length <= length ? value : Cut(value, length - 1).TrimEnd() + "…";
}
