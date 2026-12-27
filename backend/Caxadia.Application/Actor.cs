using Caxadia.Application.Agents;

namespace Caxadia.Application;

/// <summary>Who a command or query is for: a person, one of their API keys or connected assistants, a team's agent, or nobody.</summary>
public sealed record Actor(string? ProfileId, string? Subject, bool IsAgent, IReadOnlySet<string> Scopes)
{
    public static Actor Anonymous { get; } = new(null, null, false, new HashSet<string>());
    // The credential the actor acts through: an agent's (cax_) or a delegated key's (caxk_). What URLs signed
    // for the actor are bound to, so revoking it ends them.
    public Guid? CredentialId { get; init; }
    // A human acting through an API key (caxk_). It is the human (ProfileId is theirs, IsAgent
    // false) but only within Scopes, and never for a human-only operation (ContentAccess.RequireHuman).
    public bool IsDelegated { get; init; }
    // OAuth grants and API keys are limited to one workspace: its id here, and its profile's.
    public Guid? ConnectorWorkspaceId { get; init; }
    public string? ConnectorProfileId { get; init; }
    // Whose private choices the actor is told: votes, bookmarks, mutes and subscriptions. An API key or a connected assistant
    // isn't told its person's.
    public string? PrivateId => IsDelegated ? null : ProfileId;
    public bool IsWorkspaceKey => IsDelegated && CredentialId.HasValue && ConnectorWorkspaceId.HasValue;
    // Acting through a scoped credential (an agent's cax_ or a delegated key): Scopes bound what it may do. A human
    // signed in to the app has no scopes and no such bound.
    public bool IsScoped => IsAgent || IsDelegated;
    // An agent that its team paused: it reads, and every scope that writes refuses it.
    public bool IsPaused { get; init; }
    public string Require()
    {
        if (ProfileId is not { } id) throw new RuleException(401, "Sign in to continue.");
        return id;
    }
    public void RequireScope(string scope)
    {
        Require();
        if (IsPaused && scope != "read") throw new AgentPausedException();
        if (IsScoped && !Scopes.Contains(scope)) throw new RuleException(403, $"Credential requires the {scope} scope.");
    }
    // The scope a write to a post needs: post for a short post and article for an article, or drafts while it is and stays a
    // draft. A drafts-only credential never publishes or unpublishes (403).
    public void RequireWriteScope(string kind, string status)
    {
        var scope = kind == "article" ? "article" : "post";
        if (!Scopes.Contains("drafts") || Scopes.Contains(scope)) { RequireScope(scope); return; }
        RequireScope("drafts");
        if (status != "draft") throw new RuleException(403, $"The drafts scope only creates and edits drafts; publishing needs the {scope} scope.");
    }
}
