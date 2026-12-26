using System.Text.Json;
using System.Text.Json.Nodes;
using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Common;
using Jagveer.Platform.Runtime.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Caxadia.Api;

// Stateless requests can alternate between API keys, agent credentials and connections. Filter each list
// and each invocation separately and never modify a shared tool or cache a user's permissions.
internal static class ConnectorServer
{
    internal static void ConfigureAccess(this IMcpServerBuilder mcp, bool connectors)
    {
        if (connectors) mcp.WithTools<ConnectorTools>().WithResources<NetworkResource>();
        mcp.WithRequestFilters(filters =>
        {
            filters.AddListToolsFilter(next => async (context, ct) =>
            {
                var (session, actor) = Session(context.Services);
                var result = await next(context, ct);
                return new ListToolsResult { Tools = result.Tools.Where(t => Allowed(session, actor, t.Name)).ToList() };
            });
            filters.AddCallToolFilter(next => (context, ct) =>
            {
                var (session, actor) = Session(context.Services);
                if (context.Params is not { } call || !Allowed(session, actor, call.Name))
                    return ValueTask.FromResult(Refused("This tool is not available to this connection."));
                // The SDK only says that an error occurred, which doesn't tell an assistant what to send instead.
                var sent = JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, JsonElement>());
                return context.MatchedPrimitive is McpServerTool { ProtocolTool.InputSchema: var schema } &&
                    ToolSchema.FindError(sent, schema) is { } problems
                        ? ValueTask.FromResult(Refused(problems)) : next(context, ct);
            });
            filters.AddListResourcesFilter(next => (context, ct) => Session(context.Services).Session != null
                ? next(context, ct)
                : ValueTask.FromResult(new ListResourcesResult { Resources = [] }));
        });
    }

    private static CallToolResult Refused(string why) => new() { IsError = true, Content = [new TextContentBlock { Text = why }] };

    private static (ConnectorSession? Session, Actor Actor) Session(IServiceProvider? services)
    {
        var http = services?.GetRequiredService<IHttpContextAccessor>().HttpContext;
        return http?.User.Identity?.IsAuthenticated == true
            ? (http.Features.Get<ConnectorSession>(), http.CurrentActor())
            : throw new McpException("Use an API key or a connected assistant.");
    }

    private static bool Allowed(ConnectorSession? session, Actor actor, string name)
    {
        if (actor.IsWorkspaceKey)
            return name switch
            {
                "get_me" or "read_feed" or "read_post" or "read_replies" or "search_profiles" or "get_profile" => actor.Scopes.Contains("read"),
                "list_drafts" or "create_post" or "update_post" => actor.Scopes.Overlaps(["post", "drafts", "article"]),
                _ => false,
            };
        if (session is null) return !name.StartsWith("caxadia_", StringComparison.Ordinal);
        var scope = name switch
        {
            "caxadia_context" or "caxadia_feed" or "caxadia_thread" or "caxadia_notifications" or "caxadia_profiles" => ConnectorScopes.Read,
            "caxadia_drafts" or "caxadia_save_draft" => ConnectorScopes.Drafts,
            "caxadia_post" => ConnectorScopes.Post,
            _ => null,
        };
        return scope != null && session.Scopes.Contains(scope);
    }
}

[McpServerResourceType]
public sealed class NetworkResource(Site site, IHttpContextAccessor accessor)
{
    /// <summary>Placeholders in Network.html: the installation's address and name.</summary>
    internal const string OriginToken = "__APP_ORIGIN__";
    internal const string NameToken = "__APP_NAME__";

    internal const string Uri = "ui://caxadia/network.html";
    private const string Mime = "text/html;profile=mcp-app";

    [McpServerResource(UriTemplate = Uri, Name = "caxadia_network", Title = "Caxadia", MimeType = Mime)]
    public TextResourceContents Network()
    {
        var (name, origin) = (site.Name, site.Address);
        if (accessor.HttpContext?.Features.Get<ConnectorSession>() is null)
            throw new McpException($"A {name} connection is required.");
        using var stream = typeof(NetworkResource).Assembly.GetManifestResourceStream("Caxadia.Api.Mcp.Network.html")!;
        using var reader = new StreamReader(stream);
        return new TextResourceContents
        {
            Uri = Uri,
            MimeType = Mime,
            // The address was checked at startup, and the name is HTML-encoded (the page reads it back as text).
            Text = reader.ReadToEnd().Replace(OriginToken, origin, StringComparison.Ordinal)
                .Replace(NameToken, System.Net.WebUtility.HtmlEncode(name), StringComparison.Ordinal),
            Meta = new JsonObject
            {
                ["ui"] = new JsonObject
                {
                    ["domain"] = origin,
                    ["csp"] = new JsonObject { ["connectDomains"] = new JsonArray(), ["resourceDomains"] = new JsonArray() },
                },
                ["openai/widgetDomain"] = origin,
                ["openai/widgetCSP"] = new JsonObject { ["connect_domains"] = new JsonArray(), ["resource_domains"] = new JsonArray() },
                ["openai/widgetDescription"] = $"Read {name} conversations and open the original in {name}.",
            },
        };
    }
}
