namespace Caxadia.Api.Chat;

/// <summary>
/// A question: the saved conversation it continues (none starts one) and the offered model to answer with (none: the
/// default).
/// </summary>
public sealed record ChatRequest(Guid WorkspaceId, string Message, Guid? ConversationId = null, string? Model = null);
