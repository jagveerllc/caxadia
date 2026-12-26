using System.Text.Json.Nodes;

namespace Caxadia.Application.Chat;

/// <summary>What a tool answered: its text (untrusted social content) and whether it is an error.</summary>
public sealed record ChatToolResult(string Text, bool IsError);

/// <summary>Caxadia's own tools (the MCP tools, run in process as the signed-in person) for Chat's proposals.</summary>
public interface IChatTools
{
    /// <summary>The arguments as the tool declares them, defaults included; a wrong, missing or unknown one is refused (400).</summary>
    JsonObject Normalize(string name, JsonObject supplied);

    Task<ChatToolResult> Invoke(string name, JsonObject arguments, CancellationToken ct);
}
