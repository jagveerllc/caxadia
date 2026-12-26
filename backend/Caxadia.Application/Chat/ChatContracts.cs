using System.Text.Json;

namespace Caxadia.Application.Chat;

public sealed record ChatConfirmation(Guid WorkspaceId, string Token);
public sealed record ChatReceipt(string Message);
public sealed record ChatToolTrace(string Name, string Summary, bool Failed = false);
/// <summary>One message as the model reads it.</summary>
public sealed record ChatMessage(string Role, string Content);
/// <summary>
/// A proposal: <c>pending</c> (with a fresh confirmation token while it can still be confirmed), <c>done</c>,
/// <c>dismissed</c> or <c>expired</c>.
/// </summary>
public sealed record ChatActionDto(Guid Id, string? Token, string Name, JsonElement Arguments, string Summary, DateTimeOffset ExpiresAt, string State);
/// <summary>A turn's answer, and the saved conversation that now holds the question and the answer.</summary>
public sealed record ChatResponse(string Message, IReadOnlyList<ChatToolTrace> Tools, IReadOnlyList<ChatActionDto> Actions, Guid ConversationId);

// Saved conversations (docs/chat.md, "Saved conversations").
public sealed record ChatConversationSummary(Guid Id, string Title, int MessageCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record ChatConversationPage(IReadOnlyList<ChatConversationSummary> Items, string? NextCursor);
public sealed record SavedChatMessage(Guid Id, string Role, string Content, string? Model, IReadOnlyList<ChatToolTrace> Tools,
    IReadOnlyList<ChatActionDto> Actions, DateTimeOffset CreatedAt);
public sealed record ChatConversationDto(Guid Id, Guid WorkspaceId, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<SavedChatMessage> Messages);

/// <summary>What a saved answer's <c>ActionsJson</c> holds for each proposal: State is pending, done or dismissed (expiry is read from ExpiresAt).</summary>
internal sealed record StoredChatAction(Guid Id, string Name, JsonElement Arguments, string Summary, DateTimeOffset ExpiresAt, string State)
{
    public string StateAt(DateTimeOffset now) => State == ChatActionStates.Pending && ExpiresAt <= now ? ChatActionStates.Expired : State;
}

internal static class ChatActionStates
{
    public const string Pending = "pending", Done = "done", Dismissed = "dismissed", Expired = "expired";
}

internal static class ChatJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
