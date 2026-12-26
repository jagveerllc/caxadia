using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Caxadia.Application.Chat;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Ai;

namespace Caxadia.Api.Chat;

/// <summary>A call to the model that hasn't been sent yet: what it may cost has to be held first.</summary>
/// <param name="Input">About how many tokens it has. What the call is charged is what the provider counts.</param>
public sealed record PreparedChatRequest(AiModel Model, JsonObject Body, long Input)
{
    public long Most => Model.Reserve(Input, ChatProvider.MaxOutputTokens);
}

/// <param name="Reply">Null when there is nothing to use, such as when the provider blocked it. The call has its price anyway.</param>
/// <param name="Usage">Null when the provider didn't say.</param>
public sealed record ChatCompletion(ChatReply? Reply, AiUsage? Usage);

/// <summary>What the model gets to read in one turn of Chat, in the form of its provider.</summary>
public sealed class ChatPrompt(ChatFormat format, string instruction, IReadOnlyList<ChatTool> tools, IEnumerable<ChatMessage> said)
{
    private readonly JsonArray messages = [.. said.Select(format.Message)];

    /// <summary>The model asked for something. The results are JSON objects, one for each call, in their order.</summary>
    public void Add(ChatReply reply, IReadOnlyList<string> results)
    {
        messages.Add(reply.Original.DeepClone());
        foreach (var message in format.Results(reply.Calls, results)) messages.Add(message);
    }

    internal JsonObject Body(AiModel model) => format.Body(model, instruction, messages, tools);
}

/// <summary>Asks the model of <c>Ai:*</c> with tools. A person never reads what the provider said about a failure: that is in the log.</summary>
public sealed class ChatProvider(AiConnection connection, ILogger<ChatProvider> logger)
{
    /// <summary>Thinking counts too. An answer may have 32,000 characters (about 8,000 tokens), and a proposed article 20,000.</summary>
    public const int MaxOutputTokens = 16384;
    private const int MaxRequestBytes = 512 * 1024;
    // As it is sent.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ChatFormat format = ChatFormat.Of(connection.Provider);

    public ChatPrompt Begin(string instruction, IReadOnlyList<ChatTool> tools, IEnumerable<ChatMessage> said) => new(format, instruction, tools, said);

    public PreparedChatRequest Prepare(ChatPrompt prompt, AiModel model)
    {
        var body = prompt.Body(model);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, Json).Length;
        if (bytes > MaxRequestBytes) throw new RuleException(400, "This conversation is too large. Start a shorter conversation.");
        return new(model, body, (bytes + 3) / 4);
    }

    /// <summary>Sends it. When this throws, nobody knows of a cost, so nothing is charged.</summary>
    /// <param name="ct">The turn's deadline. One call may take nearly all of it: an article takes the slower models over a minute.</param>
    public async Task<ChatCompletion> Complete(PreparedChatRequest prepared, CancellationToken ct)
    {
        JsonElement answer;
        try
        {
            answer = await connection.SendAsync(prepared.Model, prepared.Body, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Chat got no answer from {Model}: {Reason}", prepared.Model.Id, $"{ex.Message} {ex.InnerException?.Message}".Trim());
            throw ex is OperationCanceledException ? new RuleException(504, "The AI provider timed out. Try again later.")
                : new RuleException(502, "The AI provider couldn't answer. Try again later.");
        }
        return new(Read(answer), AiUsage.Read(connection.Provider, answer));
    }

    private ChatReply? Read(JsonElement answer)
    {
        try
        {
            return JsonObject.Create(answer) is { } known ? format.Read(known) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;   // Another form than the provider's documentation says.
        }
    }
}
