using System.Text.Json.Nodes;
using Caxadia.Application.Chat;
using Jagveer.Platform.Runtime.Ai;

namespace Caxadia.Api.Chat;

/// <summary>A tool that the model may ask for. <paramref name="Input"/> is JSON Schema.</summary>
public sealed record ChatTool(string Name, string? Description, JsonNode Input);

/// <param name="Id">What the provider calls it. Google's may have none.</param>
/// <param name="Arguments">JSON as the model wrote it, which may not be valid.</param>
public sealed record ChatToolCall(string? Id, string Name, string Arguments);

/// <summary>What the model answered.</summary>
/// <param name="Original">The message in the provider's form. It goes back as it came, with its signatures.</param>
/// <param name="Truncated">
/// It stopped at the output limit. The text ends there and there are no calls, because one may lack arguments. When there were
/// any, there is no text either: what came before a call isn't an answer.
/// </param>
public sealed record ChatReply(string Text, IReadOnlyList<ChatToolCall> Calls, JsonObject Original, bool Truncated = false)
{
    internal static ChatReply Cut(string text, bool hadCalls, JsonObject original) => new(hadCalls ? "" : text, [], original, Truncated: true);
}

/// <summary>How a provider writes a conversation with tools.</summary>
public abstract class ChatFormat
{
    public static ChatFormat Of(AiProvider provider) => provider switch
    {
        AiProvider.OpenAI => new OpenAIChat(),
        AiProvider.Anthropic => new AnthropicChat(),
        _ => new GoogleChat()
    };

    public abstract JsonObject Message(ChatMessage said);

    /// <summary>What the calls of one reply found, in their order: JSON objects.</summary>
    public abstract IEnumerable<JsonObject> Results(IReadOnlyList<ChatToolCall> calls, IReadOnlyList<string> results);

    public abstract JsonObject Body(AiModel model, string instruction, JsonArray messages, IReadOnlyList<ChatTool> tools);

    /// <summary>Null when the provider's answer has nothing to use. Values of another type than documented throw.</summary>
    public abstract ChatReply? Read(JsonObject answer);

    protected static JsonArray Each<T>(IEnumerable<T> items, Func<T, JsonNode> write) => new([.. items.Select(write)]);

    /// <summary>The text, or null for any other value: a call with a name that isn't text is a mistake of the model, who hears of it.</summary>
    protected static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Each result has to find its call again.</summary>
    protected static bool HaveIds(IReadOnlyList<ChatToolCall> calls) =>
        calls.All(call => !string.IsNullOrEmpty(call.Id)) && calls.DistinctBy(call => call.Id).Count() == calls.Count;
}

/// <summary>Chat Completions, of OpenAI and many other servers.</summary>
internal sealed class OpenAIChat : ChatFormat
{
    public override JsonObject Message(ChatMessage said) => new() { ["role"] = said.Role, ["content"] = said.Content };

    public override IEnumerable<JsonObject> Results(IReadOnlyList<ChatToolCall> calls, IReadOnlyList<string> results) =>
        calls.Zip(results, (call, result) => new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = result });

    public override JsonObject Body(AiModel model, string instruction, JsonArray messages, IReadOnlyList<ChatTool> tools)
    {
        var body = new JsonObject
        {
            ["model"] = model.Id,
            ["messages"] = new JsonArray([new JsonObject { ["role"] = "system", ["content"] = instruction }, .. messages.Select(message => message!.DeepClone())]),
            ["tools"] = Each(tools, tool => new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = tool.Input.DeepClone() }
            }),
            ["max_completion_tokens"] = ChatProvider.MaxOutputTokens
        };
        if (model.ThinkingLevel is { } level) body["reasoning_effort"] = level.ToString().ToLowerInvariant();
        return body;
    }

    public override ChatReply? Read(JsonObject answer)
    {
        if (answer["choices"] is not JsonArray { Count: > 0 } choices || choices[0]?["message"] is not JsonObject message || Text(message["role"]) != "assistant") return null;
        var calls = (message["tool_calls"] as JsonArray ?? [])
            .Select(call => new ChatToolCall(Text(call?["id"]), Text(call?["function"]?["name"]) ?? "", Text(call?["function"]?["arguments"]) ?? "")).ToList();
        // Some servers answer in parts.
        var text = message["content"] is JsonArray parts ? string.Concat(parts.Select(part => Text(part?["text"]))) : Text(message["content"]) ?? "";
        if (Text(choices[0]!["finish_reason"]) == "length") return ChatReply.Cut(text, calls.Count > 0, message);
        return HaveIds(calls) ? new(text, calls, message) : null;
    }
}

/// <summary>Claude's Messages API.</summary>
internal sealed class AnthropicChat : ChatFormat
{
    public override JsonObject Message(ChatMessage said) => new() { ["role"] = said.Role, ["content"] = said.Content };

    // All of them in one message, or the model stops asking for several at once.
    public override IEnumerable<JsonObject> Results(IReadOnlyList<ChatToolCall> calls, IReadOnlyList<string> results) =>
    [
        new()
        {
            ["role"] = "user",
            ["content"] = Each(calls.Zip(results), x => new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = x.First.Id, ["content"] = x.Second })
        }
    ];

    public override JsonObject Body(AiModel model, string instruction, JsonArray messages, IReadOnlyList<ChatTool> tools)
    {
        var body = new JsonObject
        {
            ["model"] = model.Id,
            ["max_tokens"] = ChatProvider.MaxOutputTokens,
            ["system"] = instruction,
            ["messages"] = messages.DeepClone(),
            ["tools"] = Each(tools, tool => new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = tool.Input.DeepClone() })
        };
        // It has no level below low.
        if (model.ThinkingLevel is { } level)
            body["output_config"] = new JsonObject { ["effort"] = (level == AiThinkingLevel.Minimal ? AiThinkingLevel.Low : level).ToString().ToLowerInvariant() };
        return body;
    }

    public override ChatReply? Read(JsonObject answer)
    {
        if (answer["content"] is not JsonArray content || Text(answer["role"]) != "assistant") return null;
        var message = new JsonObject { ["role"] = "assistant", ["content"] = content.DeepClone() };
        var blocks = content.ToLookup(block => Text(block?["type"]));
        var text = string.Concat(blocks["text"].Select(block => Text(block!["text"])));
        var calls = blocks["tool_use"].Select(call => new ChatToolCall(Text(call!["id"]), Text(call["name"]) ?? "", call["input"]?.ToJsonString() ?? "{}")).ToList();
        return Text(answer["stop_reason"]) switch
        {
            "tool_use" => calls.Count > 0 && HaveIds(calls) ? new(text, calls, message) : null,
            "max_tokens" => ChatReply.Cut(text, calls.Count > 0, message),
            "end_turn" => new(text, [], message),
            "refusal" => new("", [], message),   // What came before it isn't an answer.
            _ => null
        };
    }
}

/// <summary>Gemini's <c>generateContent</c>, of the Gemini API and Vertex AI.</summary>
internal sealed class GoogleChat : ChatFormat
{
    public override JsonObject Message(ChatMessage said) => Content(said.Role == "user" ? "user" : "model", new JsonObject { ["text"] = said.Content });

    // All of them in one message.
    public override IEnumerable<JsonObject> Results(IReadOnlyList<ChatToolCall> calls, IReadOnlyList<string> results) =>
        [Content("user", [.. calls.Zip(results, Result)])];

    private static JsonObject Result(ChatToolCall call, string result)
    {
        var response = new JsonObject { ["name"] = call.Name, ["response"] = JsonNode.Parse(result) };
        if (call.Id is not null) response["id"] = call.Id;
        return new() { ["functionResponse"] = response };
    }

    public override JsonObject Body(AiModel model, string instruction, JsonArray messages, IReadOnlyList<ChatTool> tools)
    {
        var generation = new JsonObject { ["maxOutputTokens"] = ChatProvider.MaxOutputTokens };
        if (model.ThinkingLevel is { } level) generation["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = level.ToString().ToUpperInvariant() };
        return new()
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = instruction }) },
            ["contents"] = messages.DeepClone(),
            ["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = Each(tools, tool => new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parametersJsonSchema"] = tool.Input.DeepClone() })
            }),
            ["generationConfig"] = generation
        };
    }

    public override ChatReply? Read(JsonObject answer)
    {
        if (answer["candidates"] is not JsonArray { Count: > 0 } candidates) return null;
        var reason = Text(candidates[0]?["finishReason"]);
        var parts = candidates[0]?["content"]?["parts"] as JsonArray ?? [];
        var message = Content("model", [.. parts.Select(part => part?.DeepClone())]);
        var shown = parts.Where(part => !IsThought(part)).ToList();
        var text = string.Concat(shown.Select(part => Text(part?["text"])));
        if (reason == "MAX_TOKENS") return ChatReply.Cut(text, parts.Any(IsCall), message);
        // A call inside a thought isn't one to run, and without it the results would go to the wrong calls.
        if (reason is not (null or "STOP") || parts.Any(part => IsThought(part) && IsCall(part))) return null;
        var calls = shown.Where(IsCall).Select(part => part!["functionCall"]!)
            .Select(call => new ChatToolCall(Text(call["id"]), Text(call["name"]) ?? "", call["args"]?.ToJsonString() ?? "{}")).ToList();
        return new(text, calls, message);
    }

    private static bool IsThought(JsonNode? part) => part?["thought"]?.GetValue<bool>() == true;

    private static bool IsCall(JsonNode? part) => part?["functionCall"] is not null;

    private static JsonObject Content(string role, params JsonNode?[] parts) => new() { ["role"] = role, ["parts"] = new JsonArray(parts) };
}
