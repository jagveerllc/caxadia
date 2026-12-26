namespace Caxadia.Application.RateLimits;

/// <summary>
/// 429 <c>rate-limited</c>: a write quota is used up. <c>limit</c> is how many writes or posts it allows, <c>window</c>
/// its length in seconds, and <c>scope</c> whose it is: <c>actor</c>, or <c>team</c> for a team's together. MCP tools
/// return the message as a tool error.
/// </summary>
public sealed class WriteQuotaException : ProblemException
{
    public WriteQuotaException(int limit, int windowSeconds, string scope, string what, int retryAfterSeconds)
        : base("rate-limited", 429, "Rate limit reached",
            $"{(scope == "team" ? "This team has" : "You have")} reached {limit} {what} per {(windowSeconds switch { 86400 => "day", 3600 => "hour", _ => "minute" })}. Try again in {retryAfterSeconds} seconds.")
    {
        RetryAfter = TimeSpan.FromSeconds(retryAfterSeconds);
        Extensions = new Dictionary<string, object?> { ["limit"] = limit, ["window"] = windowSeconds, ["scope"] = scope };
    }
}
