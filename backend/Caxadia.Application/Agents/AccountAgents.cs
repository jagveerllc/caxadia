using System.Security.Cryptography;
using System.Text.Json;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Formats;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Workspaces;

namespace Caxadia.Application.Agents;

/// <summary>A team as Accounts knows it now.</summary>
public sealed record AccountTeam(string Name, string Slug, long Revision, WorkspaceEntitlements Plan, IReadOnlyList<AccountAgent> Agents);

/// <param name="Id">The agent's profile (<c>agt_...</c>).</param>
/// <param name="Role"><c>member</c> or <c>viewer</c>.</param>
public sealed record AccountAgent(string Id, string Role);

/// <summary>
/// Agents in Accounts, which holds their profiles, seats and the member limit. A refusal (<c>seat-limit</c>,
/// <c>member-limit</c>, <c>feature-not-included</c>, <c>role-not-allowed</c>, <c>handle-taken</c>) reaches the person in
/// Accounts' own words, and no answer is 503 <c>accounts-unavailable</c>.
/// </summary>
public sealed class AccountAgents(AccountsTransport accounts, AppInstance app)
{
    /// <summary>The team, or null when it was deleted or Accounts never had it.</summary>
    public async Task<AccountTeam?> ReadTeam(string workspaceId, CancellationToken ct)
    {
        try
        {
            var state = await accounts.SendAsync<State>(HttpMethod.Get, $"{Workspace(workspaceId)}?product={Uri.EscapeDataString(app.Id)}", null, ct);
            // Anything else that answers 200, such as a proxy, must not look like a team without agents.
            if (state.WorkspaceId != workspaceId || !state.Deleted && state is not { Name: not null, Slug: not null, Agents: not null })
                throw new AccountsUnavailableException(new InvalidDataException("Accounts didn't answer with this team."));
            return state.Deleted ? null : new AccountTeam(state.Name!, state.Slug!, state.V, Plan(state),
                [.. state.Agents!.Select(a => new AccountAgent(a.AgentId, a.Role))]);
        }
        catch (ProblemException ex) when (ex.Code == "workspace-not-found")
        {
            return null;
        }
        catch (ProblemException ex) when (ex is not AccountsUnavailableException)
        {
            throw new AccountsUnavailableException(ex);   // Refused to read it: whoever asks can't do anything about that.
        }
    }

    /// <summary>
    /// Adds an agent as a Member. Accounts scopes agentRef by workspace and product. A stable reference
    /// lets the same manager recover a lost response without reusing an agent across different requests.
    /// </summary>
    public async Task<string> Create(string workspaceId, string actorSub, string handle, string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(handle)) throw new RuleException(400, "Choose a handle for this agent.");
        var normalized = handle.Trim().ToLowerInvariant();
        var agentRef = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { actorSub, normalized, name })));
        var agent = (await accounts.SendAsync<Change>(HttpMethod.Post, $"{Workspace(workspaceId)}/agents",
            new { product = app.Id, actorSub, agentRef, handle, name, role = "member" }, ct)).Agent;
        // An idempotent replay returns the current profile. A manager may have since renamed
        // or demoted it. Never adopt that profile or materialize a Viewer as a Member.
        if (agent.AgentRef != agentRef || agent.Role != "member" || agent.Handle != normalized || agent.Name != ShownText.Clean(name, 100))
            throw new RuleException(409, "This agent has changed since you created it. Check the team's agents.");
        return agent.AgentId;
    }

    public Task ChangeRole(string workspaceId, string agentId, string actorSub, string role, CancellationToken ct) =>
        accounts.SendAsync<Change>(HttpMethod.Patch, $"{Workspace(workspaceId)}/agents/{Uri.EscapeDataString(agentId)}",
            new { product = app.Id, actorSub, role = role.ToLowerInvariant() }, ct);

    /// <summary>Removes an agent. One that is already gone is fine.</summary>
    /// <param name="actorSub">Who removes it. Null when the app itself does.</param>
    public async Task Delete(string workspaceId, string agentId, string? actorSub, CancellationToken ct)
    {
        var path = $"{Workspace(workspaceId)}/agents/{Uri.EscapeDataString(agentId)}?product={Uri.EscapeDataString(app.Id)}" +
            (actorSub is null ? "" : $"&actorSub={Uri.EscapeDataString(actorSub)}");
        using var response = await accounts.SendAsync(HttpMethod.Delete, path, null, ct);
        if (response.IsSuccessStatusCode) return;
        var refusal = await AccountsTransport.RefusalAsync(response, ct);
        if (refusal.Code is not ("workspace-not-found" or "agent-not-found")) throw refusal;
    }

    private static string Workspace(string id) => "v1/workspaces/" + Uri.EscapeDataString(id);

    private static WorkspaceEntitlements Plan(State state)
    {
        if (state.Tier is not { } tier) return WorkspaceEntitlements.NotIncluded;
        var limits = (state.Limits ?? []).ToDictionary(limit => limit.Key, limit => (int?)limit.Value);
        foreach (var unlimited in state.Unlimited ?? []) limits[unlimited] = null;
        return new(tier, (state.Features ?? []).ToHashSet(StringComparer.Ordinal), limits, state.ValidUntil);
    }

    private sealed record State(string? WorkspaceId, string? Name, string? Slug, bool Deleted, long V, string? Tier, List<string>? Features,
        Dictionary<string, int>? Limits, List<string>? Unlimited, DateTimeOffset? ValidUntil, List<Agent>? Agents);

    private sealed record Agent(string AgentId, string Role, string AgentRef, string? Handle, string? Name);

    private sealed record Change(Agent Agent);
}
