using Jagveer.Platform.Runtime.Downloads;

namespace Caxadia.Application.Entitlements;

/// <summary>
/// Caxadia's entitlement keys: what Accounts' catalog fills for <c>products.caxadia</c>.
/// docs/workspaces.md documents each one. Keys are lowercase; unknown keys in a claim are ignored.
/// </summary>
public static class EntitlementKeys
{
    public static class Features
    {
        /// <summary>
        /// The paid badge on the workspace's profile (and, for a team, its publishing members'). It means an active
        /// paid membership, never identity verification.
        /// </summary>
        public const string PaidBadge = "paid_badge";

        /// <summary>Publishing long-form articles owned by the workspace. Existing articles stay readable without it.</summary>
        public const string LongForm = "long_form";

        /// <summary>Creating posts as a team's shared profile, and saving one published. Deleting and unpublishing never need it.</summary>
        public const string TeamPublishing = "team_publishing";

        /// <summary>A team's agent members: creating one, and an agent credential authenticating.</summary>
        public const string AgentMembers = "agent_members";

        /// <summary>Workspace Chat, when a provider is configured. Every model call also needs a usage reservation.</summary>
        public const string Ai = "ai";

        /// <summary>Every feature Caxadia knows.</summary>
        public static readonly IReadOnlyList<string> All = [PaidBadge, LongForm, TeamPublishing, AgentMembers, Ai];
    }

    public static class Limits
    {
        /// <summary>Members per team, agents included. Accounts enforces it, and seats.</summary>
        public const string Members = "members";

        /// <summary>Spaces that belong to the workspace. Joining one needs nothing of a plan.</summary>
        public const string Spaces = "spaces";

        /// <summary>What the workspace's images take together, in MiB.</summary>
        public const string StorageMb = "storage_mb";

        /// <summary>What is downloaded of them in a month, in MiB. A plan without it has no limit.</summary>
        public const string MonthlyDeliveryMb = DownloadMeter.PlanLimit;

        public static readonly IReadOnlyList<string> All = [Members, Spaces, StorageMb, MonthlyDeliveryMb];
    }
}
