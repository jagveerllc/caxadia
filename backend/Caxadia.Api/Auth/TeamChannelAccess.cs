using Caxadia.Application.Notifications;
using Jagveer.Platform.Runtime.Channels;

namespace Caxadia.Api.Auth;

/// <summary>Whose channel <c>/api/workspaces/{slug}/channel</c> is.</summary>
public sealed class TeamChannelAccess(TeamChannel channel) : IChannelAccess
{
    public Task<ChannelOwner> RequireAsync(HttpContext http, CancellationToken ct) => channel.Owner(http.CurrentActor(), http.GetRouteValue("slug") as string, ct);
}
