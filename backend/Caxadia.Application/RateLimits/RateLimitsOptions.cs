using Microsoft.Extensions.Options;

namespace Caxadia.Application.RateLimits;

/// <summary>
/// The write quotas in the <c>RateLimits</c> section. Every replica shares them (counters in PostgreSQL); 0 turns one off.
/// The section's limits on requests are the shared packages'.
/// </summary>
public sealed class RateLimitsOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>The quotas of one actor profile (a human, through the app or an API key, or an agent).</summary>
    public ActorQuotas Actor { get; set; } = new();

    /// <summary>The quotas of a team in aggregate: everything published as the team profile or its agents, and every write by its agents.</summary>
    public TeamQuotas Team { get; set; } = new();

    public sealed class ActorQuotas
    {
        public int WritesPerMinute { get; set; } = 30;
        public int PostsPerHour { get; set; } = 120;
    }

    public sealed class TeamQuotas
    {
        public int WritesPerMinute { get; set; } = 60;
        public int PostsPerHour { get; set; } = 300;
    }

    /// <summary>Every limit off (tests that write in bulk).</summary>
    public void Off() => (Actor.WritesPerMinute, Actor.PostsPerHour, Team.WritesPerMinute, Team.PostsPerHour) = (0, 0, 0, 0);
}

/// <summary>Refuses a negative limit, or one too large to mean anything (0 is off).</summary>
public sealed class RateLimitsOptionsValidator : IValidateOptions<RateLimitsOptions>
{
    public const int Max = 1_000_000;

    public ValidateOptionsResult Validate(string? name, RateLimitsOptions options)
    {
        var failures = new[]
            {
                ("RateLimits:Actor:WritesPerMinute", options.Actor.WritesPerMinute), ("RateLimits:Actor:PostsPerHour", options.Actor.PostsPerHour),
                ("RateLimits:Team:WritesPerMinute", options.Team.WritesPerMinute), ("RateLimits:Team:PostsPerHour", options.Team.PostsPerHour),
            }
            .Where(s => s.Item2 is < 0 or > Max).Select(s => $"{s.Item1} must be between 0 (off) and {Max:N0}.").ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
