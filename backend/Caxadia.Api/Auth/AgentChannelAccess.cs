using Caxadia.Application.Notifications;
using Jagveer.Platform.Runtime.Channels;

namespace Caxadia.Api.Auth;

/// <summary>Whose server <c>/api/workspaces/{slug}/agents/{agentId}/channel</c> is.</summary>
public sealed class AgentChannelAccess(AgentChannel channel) : IChannelAccess
{
    public Task<ChannelOwner> RequireAsync(HttpContext http, CancellationToken ct) =>
        channel.Owner(http.CurrentActor(), http.GetRouteValue("slug") as string, (string)http.GetRouteValue("agentId")!, ct);
}
