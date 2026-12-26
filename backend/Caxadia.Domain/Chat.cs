namespace Caxadia.Domain;

public sealed class ChatAction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ActorId { get; set; } = "";
    public Guid WorkspaceId { get; set; }
    public string Name { get; set; } = "";
    public string ArgumentsJson { get; set; } = "";
    public string Summary { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? TargetUpdatedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public string? Receipt { get; set; }
    /// <summary>The saved assistant message that proposed it (<see cref="ChatConversationMessage"/>). Both are stored together.</summary>
    public Guid? MessageId { get; set; }
}

/// <summary>
/// A person's saved Chat conversation in one workspace (docs/chat.md). Only the person who had it reads it, and only while
/// still a member of the workspace; it stays until they delete it, their account or the workspace goes.
/// </summary>
public sealed class ChatConversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>The person (their personal profile), never a team or an agent.</summary>
    public string ProfileId { get; set; } = "";
    public Guid WorkspaceId { get; set; }
    /// <summary>From the first question, at most <see cref="MaxTitleLength"/> characters.</summary>
    public string Title { get; set; } = "";
    public int MessageCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public const int MaxTitleLength = 80;
    /// <summary>Messages one conversation keeps; a full one asks for a new chat.</summary>
    public const int MaxMessages = 200;
    public const int MaxPerPerson = 500;
    public const int MaxQuestionLength = 8000;
}

/// <summary>
/// One message of a saved conversation: a question, or an answer with the context it used and the changes it proposed.
/// Deleted with its conversation.
/// </summary>
public sealed class ChatConversationMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    /// <summary>1, 2, ... in the conversation's order.</summary>
    public int Sequence { get; set; }
    /// <summary><c>user</c> or <c>assistant</c>.</summary>
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    /// <summary>The model that answered (assistant messages from a model call).</summary>
    public string? Model { get; set; }
    /// <summary>The read tools the answer used, as JSON <c>[{name, summary}]</c>.</summary>
    public string? ToolsJson { get; set; }
    /// <summary>The changes the answer proposed, as JSON <c>[{id, name, arguments, summary, expiresAt, state}]</c>.</summary>
    public string? ActionsJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
