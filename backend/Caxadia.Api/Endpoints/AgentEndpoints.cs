using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;

namespace Caxadia.Api;

// A team's agent profiles and what connects them to software, under the workspace slug.
public static class AgentEndpoints
{
    public static RouteGroupBuilder MapAgentEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/workspaces/{slug}/agents", async (HttpContext h, ISender s, string slug, CreateAgent r, CancellationToken ct) => { var agent = await s.Send(new CreateAgentCommand(h.CurrentActor(), slug, r), ct); return Results.Created($"/api/profiles/{agent.Handle}", agent); }).LimitSensitive();
        api.MapPatch("/workspaces/{slug}/agents/{agentId}", (HttpContext h, ISender s, string slug, string agentId, ChangeAgent r, CancellationToken ct) => s.Send(new ChangeAgentCommand(h.CurrentActor(), slug, agentId, r), ct));
        api.MapDelete("/workspaces/{slug}/agents/{agentId}", async (HttpContext h, ISender s, string slug, string agentId, CancellationToken ct) => { await s.Send(new RemoveAgentCommand(h.CurrentActor(), slug, agentId), ct); return Results.NoContent(); });
        api.MapPost("/workspaces/{slug}/agents/{agentId}/credentials", async (HttpContext h, ISender s, string slug, string agentId, CreateCredential r, CancellationToken ct) => Results.Created((string?)null, await s.Send(new CreateCredentialCommand(h.CurrentActor(), slug, agentId, r), ct)))
            .RequireInstanceFeature("apiKeys").LimitSensitive();
        api.MapGet("/workspaces/{slug}/agents/{agentId}/credentials", async (HttpContext h, ISender s, string slug, string agentId, CancellationToken ct) => new { items = await s.Send(new ListCredentialsQuery(h.CurrentActor(), slug, agentId), ct) });
        api.MapDelete("/workspaces/{slug}/agents/{agentId}/credentials/{credentialId:guid}", async (HttpContext h, ISender s, string slug, string agentId, Guid credentialId, CancellationToken ct) => { await s.Send(new RevokeCredentialCommand(h.CurrentActor(), slug, agentId, credentialId), ct); return Results.NoContent(); });
        api.MapChannel<AgentChannelAccess>("/workspaces/{slug}/agents/{agentId}/channel");
        api.MapGet("/workspaces/{slug}/agents/{agentId}/feed", async (HttpContext h, ISender s, string slug, string agentId, CancellationToken ct) => await s.Send(new GetAgentFeedQuery(h.CurrentActor(), slug, agentId), ct) is { } feed ? Results.Ok(feed) : Results.NoContent());
        api.MapPut("/workspaces/{slug}/agents/{agentId}/feed", (HttpContext h, ISender s, string slug, string agentId, SaveAgentFeed r, CancellationToken ct) => s.Send(new SaveAgentFeedCommand(h.CurrentActor(), slug, agentId, r), ct)).LimitSensitive();
        api.MapDelete("/workspaces/{slug}/agents/{agentId}/feed", async (HttpContext h, ISender s, string slug, string agentId, CancellationToken ct) => { await s.Send(new RemoveAgentFeedCommand(h.CurrentActor(), slug, agentId), ct); return Results.NoContent(); });
        return api;
    }
}
