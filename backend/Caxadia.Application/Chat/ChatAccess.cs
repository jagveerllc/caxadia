using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Accounts;

namespace Caxadia.Application.Chat;

/// <summary>Whether a person may use Chat in a workspace. Asked before each call to the model, and before a proposal runs.</summary>
public sealed class ChatAccess(Purchases purchases)
{
    /// <summary>What a deployment names in <c>Commerce:Resources</c> to sell Chat on its own.</summary>
    public const string Part = "chat";

    /// <param name="workspace">As it is now, with the person's role and plan.</param>
    /// <exception cref="ProblemException">
    /// 403 <c>role-not-allowed</c>, 402 <c>feature-not-included</c> or <c>purchase-required</c>, or 503
    /// <c>accounts-unavailable</c> when it is for sale and Accounts can't say who bought it.
    /// </exception>
    public async Task Require(Actor actor, WorkspaceDto workspace, CancellationToken ct)
    {
        ContentAccess.RequireHuman(actor);
        if (!workspace.CanPublish)
            throw new ProblemException("role-not-allowed", 403, "Chat is unavailable", "This workspace or your current role doesn't allow Chat.");
        if (!workspace.Entitlements.Features.Contains(EntitlementKeys.Features.Ai))
            throw new FeatureNotIncludedException(EntitlementKeys.Features.Ai, Plans.Sentence(EntitlementKeys.Features.Ai));
        await purchases.RequireAsync(Part, actor.Subject, ct);
    }
}
