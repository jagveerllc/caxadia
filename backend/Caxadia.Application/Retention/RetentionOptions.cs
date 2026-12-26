using Microsoft.Extensions.Options;

namespace Caxadia.Application.Retention;

/// <summary>
/// The <c>Retention</c> configuration section: how long deleted content and records are kept,
/// in days. Zero disables that scheduled cleanup.
/// </summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";
    public const int LongestDays = 3650;

    /// <summary>Deleted posts and articles are erased (with their media, revisions, mentions, reactions and notifications) after this.</summary>
    public int DeletedContentDays { get; set; } = 30;

    /// <summary>Notifications are erased this long after they were made.</summary>
    public int NotificationDays { get; set; } = 180;

    /// <summary>Team audit log entries are erased this long after they were written.</summary>
    public int AuditDays { get; set; } = 365;

    /// <summary>A ready export can be downloaded for this long, then its file is erased.</summary>
    public int ExportDays { get; set; } = 7;

    /// <summary>Chat's proposed actions are erased this long after they expired (the daily retention job).</summary>
    public int ChatActionDays { get; set; } = 7;

    /// <summary>The cutoff for a setting: rows older than this go. Null at zero skips the scheduled cleanup.</summary>
    public static DateTimeOffset? Before(DateTimeOffset now, int days) => days > 0 ? now.AddDays(-days) : null;
}

/// <summary>Fails startup on retention periods outside their ranges.</summary>
public sealed class RetentionOptionsValidator : IValidateOptions<RetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, RetentionOptions options)
    {
        var errors = new List<string>();
        void Range(string key, int value, int max)
        {
            if (value < 0 || value > max)
                errors.Add($"Retention:{key} must be 0 (keep forever) to {max} days.");
        }
        Range(nameof(options.DeletedContentDays), options.DeletedContentDays, RetentionOptions.LongestDays);
        Range(nameof(options.NotificationDays), options.NotificationDays, RetentionOptions.LongestDays);
        Range(nameof(options.AuditDays), options.AuditDays, RetentionOptions.LongestDays);
        Range(nameof(options.ExportDays), options.ExportDays, 365);
        Range(nameof(options.ChatActionDays), options.ChatActionDays, 365);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
