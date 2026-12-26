using Caxadia.Domain;
using Jagveer.Platform.Runtime.Workspaces;

namespace Caxadia.Application.Entitlements;

/// <summary>What a workspace's plan includes now, and Caxadia's sentence for each feature that it can lack.</summary>
public static class Plans
{
    private static readonly IReadOnlyDictionary<string, string> Sentences = new Dictionary<string, string>
    {
        [EntitlementKeys.Features.Ai] = "Chat isn't included in this workspace's plan.",
        [EntitlementKeys.Features.LongForm] = "Publishing articles isn't included in this workspace's plan.",
        [EntitlementKeys.Features.TeamPublishing] = "Publishing as this team isn't included in its plan.",
        [EntitlementKeys.Features.AgentMembers] = "Agent members aren't included in this team's plan.",
    };

    public static WorkspaceEntitlements PlanAt(this Workspace workspace, DateTimeOffset now) => WorkspaceEntitlements.Read(workspace.Plan, now);

    /// <summary>402 <c>feature-not-included</c>, with <c>feature</c> and a link to the plans.</summary>
    public static void Require(this WorkspaceEntitlements plan, string feature) => plan.RequireFeature(feature, Sentence(feature));

    /// <summary>What a person reads when their plan lacks the feature.</summary>
    public static string? Sentence(string feature) => Sentences.GetValueOrDefault(feature);
}
