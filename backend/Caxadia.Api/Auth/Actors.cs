using System.Security.Claims;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Keys;
using Caxadia.Application.Authorization;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Api.Auth;

/// <summary>Turns who signed in into the <see cref="Actor"/> that every command and query takes.</summary>
public static class Actors
{
    // What someone keeps whose profile a moderator hid, besides reading.
    private static readonly HashSet<string> WhileSuspended =
        ["POST /api/bug-reports", "POST /api/me/exports", "PUT /api/settings/{key}", "DELETE /api/workspaces/{slug}/api-keys/{id:guid}"];

    public sealed record AgentsOnly;

    /// <summary>
    /// Team agents may use the route, and people's API keys may not. <c>AllowKeys("read")</c> opens it to both: only where
    /// everything it reads and writes stays within the key's workspace.
    /// </summary>
    public static TBuilder AllowAgents<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.AllowKeys("read").WithMetadata(new AgentsOnly());

    /// <summary>Who this request is for. Anonymous when nobody signed in, on a public instance.</summary>
    public static Actor CurrentActor(this HttpContext context) => context.Features.Get<Actor>() ?? Actor.Anonymous;

    /// <summary>After <c>UseAccounts()</c>, which has checked the token and stored what Accounts says about the person.</summary>
    public static IApplicationBuilder UseActors(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.Identity?.IsAuthenticated == true && context.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>() is not null)
            context.Features.Set(await Find(context));
        await next(context);
    });

    private static async Task<Actor> Find(HttpContext context)
    {
        var (user, services, ct) = (context.User, context.RequestServices, context.RequestAborted);
        // An agent's or a connected assistant's: its handler found it.
        if (context.Features.Get<Actor>() is { } found) return found;
        if (user.IsKey())
        {
            if (context.GetEndpoint()!.Metadata.GetMetadata<AgentsOnly>() is not null) throw new InsufficientScopeException(null);
            return await services.GetRequiredService<ApiKeyActors>().Find(Guid.Parse(user.AgentId()!), ct)
                ?? throw new RuleException(401, "This API key's owner can't use the workspace any more.");
        }

        var db = services.GetRequiredService<ICaxadiaDbContext>();
        var subject = user.FindFirstValue("sub")!;
        var person = await db.Authors.Where(p => p.Subject == subject && db.Memberships.Any(m => m.ProfileId == p.Id && db.Workspaces.Any(w => w.Id == m.WorkspaceId && w.Plan != null)))
            .Select(p => new { p.Id, Profile = db.Profiles.Where(s => s.Id == p.Id).Select(s => (bool?)s.Hidden).FirstOrDefault() })
            .SingleOrDefaultAsync(ct) ?? throw new ProductNotIncludedException();
        var suspended = person.Profile;
        if (suspended is null)
        {
            var access = services.GetRequiredService<ContentAccess>();
            await access.RequireProfiles([person.Id], ct);
            suspended = await access.IsSuspended(person.Id, ct);
        }
        if (suspended == true && !MayWhileSuspended(context)) throw new SuspendedException();
        return new Actor(person.Id, subject, false, new HashSet<string>());
    }

    private static bool MayWhileSuspended(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) ||
        WhileSuspended.Contains($"{context.Request.Method} {(context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}");
}
