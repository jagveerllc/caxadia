using Caxadia.Api.Auth;
using Caxadia.Api.Chat;
using Caxadia.Application;
using Caxadia.Application.Chat;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;

namespace Caxadia.Api;

// Workspace chat (docs/chat.md).
public static class ChatEndpoints
{
    // An answer costs money, and a person can't read more than this.
    private const int PerMinute = 10;

    public static RouteGroupBuilder MapChatEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/chat/config", (HttpContext h, ChatService chat, Guid? workspaceId, CancellationToken ct) => chat.Config(h.CurrentActor(), workspaceId, ct));
        api.MapPost("/chat", async (HttpContext h, ChatService chat, ChatRequest request, CancellationToken ct) => ChatEvents.AreWanted(h.Request)
            ? new EventStream(ChatEvents.Of(step => chat.Respond(h.CurrentActor(), request, ct, step)))
            : Results.Ok(await chat.Respond(h.CurrentActor(), request, ct))).Limit("chat", PerMinute);
        api.MapPost("/chat/actions", (HttpContext h, ISender s, ChatConfirmation request, CancellationToken ct) =>
            s.Send(new ConfirmChatActionCommand(h.CurrentActor(), request), ct)).Limit("chat", PerMinute);
        api.MapPost("/chat/actions/dismiss", async (HttpContext h, ISender s, ChatConfirmation request, CancellationToken ct) =>
        {
            await s.Send(new DismissChatActionCommand(h.CurrentActor(), request), ct);
            return Results.NoContent();
        });
        // Saved conversations: the person's own, in a workspace they still belong to.
        api.MapGet("/chat/conversations", (HttpContext h, ISender s, Guid workspaceId, string? cursor, int? limit, CancellationToken ct) =>
            s.Send(new ListChatConversationsQuery(h.CurrentActor(), workspaceId, cursor, limit), ct));
        api.MapGet("/chat/conversations/{id:guid}", (HttpContext h, ISender s, Guid id, Guid workspaceId, CancellationToken ct) =>
            s.Send(new GetChatConversationQuery(h.CurrentActor(), workspaceId, id), ct));
        api.MapDelete("/chat/conversations/{id:guid}", async (HttpContext h, ISender s, Guid id, CancellationToken ct) =>
        {
            await s.Send(new DeleteChatConversationCommand(h.CurrentActor(), id), ct);
            return Results.NoContent();
        });
        return api;
    }
}
