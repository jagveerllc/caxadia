using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Caxadia.Application.Chat;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Caxadia.Api.Chat;

/// <summary>Reuses the same SDK-generated schemas and handlers exposed by /mcp.</summary>
public sealed class ChatToolCatalog(IHttpContextAccessor accessor, IServiceProvider services) : IChatTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver()
    };
    private readonly Dictionary<string, (McpServerTool Tool, MethodInfo Method)> tools = typeof(SocialTools).GetMethods()
        .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
        .Select(m => (Tool: McpServerTool.Create(m, ActivatorUtilities.CreateInstance<SocialTools>(services), new McpServerToolCreateOptions { SerializerOptions = Json }), Method: m))
        .ToDictionary(t => t.Tool.ProtocolTool.Name, StringComparer.Ordinal);

    public bool IsReadOnly(string name) => tools.TryGetValue(name, out var tool) && tool.Tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
    public bool Exists(string name) => tools.ContainsKey(name);
    // Every read, and the writes that Chat can propose. The other writes are MCP's alone.
    public IReadOnlyList<ChatTool> Definitions(bool personal) => [.. tools.Values
        .Where(t => IsReadOnly(t.Tool.ProtocolTool.Name) || ChatProposals.Writes.Contains(t.Tool.ProtocolTool.Name))
        .Where(t => personal || t.Tool.ProtocolTool.Name is not ("set_follow" or "set_reaction"))
        .Select(t => new ChatTool(t.Tool.ProtocolTool.Name, t.Tool.ProtocolTool.Description, JsonNode.Parse(t.Tool.ProtocolTool.InputSchema.GetRawText())!))];

    public JsonObject Normalize(string name, JsonObject supplied)
    {
        if (!tools.TryGetValue(name, out var tool)) throw new RuleException(400, "The AI requested an unavailable tool.");
        var parameters = tool.Method.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)).ToArray();
        if (supplied.Any(p => !parameters.Any(a => a.Name == p.Key))) throw new RuleException(400, "The AI supplied an unsupported tool argument.");
        var result = new JsonObject();
        foreach (var parameter in parameters)
        {
            JsonNode? node;
            if (!supplied.TryGetPropertyValue(parameter.Name!, out node))
            {
                if (!parameter.HasDefaultValue) throw new RuleException(400, $"The AI omitted {parameter.Name}.");
                result[parameter.Name!] = JsonSerializer.SerializeToNode(parameter.DefaultValue, Json);
                continue;
            }
            if (node is null && new NullabilityInfoContext().Create(parameter).ReadState != NullabilityState.Nullable)
                throw new RuleException(400, $"The AI supplied an empty {parameter.Name}.");
            try
            {
                var value = JsonSerializer.Deserialize(node?.ToJsonString() ?? "null", parameter.ParameterType, Json);
                result[parameter.Name!] = JsonSerializer.SerializeToNode(value, parameter.ParameterType, Json);
            }
            catch (JsonException) { throw new RuleException(400, $"The AI supplied an invalid {parameter.Name}."); }
        }
        return result;
    }

    public async Task<ChatToolResult> Invoke(string name, JsonObject arguments, CancellationToken ct)
    {
        if (!tools.TryGetValue(name, out var tool)) throw new RuleException(400, "This tool is not available.");
        // The SDK requires a server context for its normal binding/invocation pipeline. This
        // local context runs no transport loop and has no network connection or client secrets.
        await using var server = McpServer.Create(new StreamServerTransport(Stream.Null, Stream.Null, "Caxadia Chat"), new McpServerOptions(), serviceProvider: services);
        var request = new CallToolRequestParams
        {
            Name = name,
            Arguments = arguments.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value, Json))
        };
        var result = await tool.Tool.InvokeAsync(new RequestContext<CallToolRequestParams>(server, new JsonRpcRequest { Id = new RequestId(Guid.NewGuid().ToString()), Method = "tools/call" }, request)
        { Services = services, User = accessor.HttpContext?.User }, ct);
        return new(string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)), result.IsError == true);
    }
}
