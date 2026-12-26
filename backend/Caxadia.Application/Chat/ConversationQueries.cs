using System.Text.Json;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Application.Chat.ChatActionStates;

namespace Caxadia.Application.Chat;

/// <summary>The person's saved conversations in a workspace, most recently used first (<c>GET /api/chat/conversations</c>).</summary>
public sealed record ListChatConversationsQuery(Actor Actor, Guid WorkspaceId, string? Cursor = null, int? Limit = null) : IRequest<ChatConversationPage>;

public sealed class ListChatConversationsQueryHandler(ChatWorkspaces workspaces, ChatConversations conversations) : IRequestHandler<ListChatConversationsQuery, ChatConversationPage>
{
    public async Task<ChatConversationPage> Handle(ListChatConversationsQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        await workspaces.Require(request.Actor, request.WorkspaceId, ct);
        var take = Math.Clamp(request.Limit ?? 20, 1, 50);
        var query = conversations.Own(request.Actor, request.WorkspaceId);
        if (FeedCursor.Parse(request.Cursor, "conversation") is { } after)
        {
            var (at, id) = after;
            query = query.Where(c => c.UpdatedAt < at || c.UpdatedAt == at && c.Id.CompareTo(id) < 0);
        }
        var rows = await query.OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id).Take(take + 1)
            .Select(c => new ChatConversationSummary(c.Id, c.Title, c.MessageCount, c.CreatedAt, c.UpdatedAt)).ToListAsync(ct);
        var next = rows.Count > take ? FeedCursor.Format(rows[take - 1].UpdatedAt, rows[take - 1].Id) : null;
        return new ChatConversationPage(rows.Take(take).ToList(), next);
    }
}

/// <summary>One of the person's saved conversations, with its proposals as they stand now (<c>GET /api/chat/conversations/{id}</c>).</summary>
public sealed record GetChatConversationQuery(Actor Actor, Guid WorkspaceId, Guid Id) : IRequest<ChatConversationDto>;

public sealed class GetChatConversationQueryHandler(ICaxadiaDbContext db, ChatWorkspaces workspaces, ChatConversations conversations, ChatProposals proposals, TimeProvider time)
    : IRequestHandler<GetChatConversationQuery, ChatConversationDto>
{
    public async Task<ChatConversationDto> Handle(GetChatConversationQuery request, CancellationToken ct)
    {
        var (actor, workspaceId, id) = request;
        ContentAccess.RequireHuman(actor);
        await workspaces.Require(actor, workspaceId, ct);
        var conversation = await conversations.Own(actor, workspaceId).SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw ChatConversations.NotFound();
        var messages = await db.ChatConversationMessages.AsNoTracking().Where(m => m.ConversationId == id).OrderBy(m => m.Sequence).ToListAsync(ct);
        var stored = messages.ToDictionary(m => m.Id, ChatConversations.Actions);
        // A proposal that can still be confirmed gets a fresh token from its row.
        var now = time.GetUtcNow();
        var open = stored.Values.SelectMany(a => a).Where(a => a.StateAt(now) == Pending).Select(a => a.Id).ToList();
        var rows = open.Count == 0 ? [] : await db.ChatActions.AsNoTracking()
            .Where(a => open.Contains(a.Id) && a.ActorId == conversation.ProfileId && a.WorkspaceId == workspaceId).ToDictionaryAsync(a => a.Id, ct);
        ChatActionDto Saved(StoredChatAction a) =>
            new(a.Id, rows.TryGetValue(a.Id, out var row) ? proposals.Token(row) : null, a.Name, a.Arguments, a.Summary, a.ExpiresAt, a.StateAt(now));
        return new ChatConversationDto(conversation.Id, conversation.WorkspaceId, conversation.Title, conversation.CreatedAt, conversation.UpdatedAt,
            messages.Select(m => new SavedChatMessage(m.Id, m.Role, m.Content, m.Model,
                m.ToolsJson is null ? [] : JsonSerializer.Deserialize<List<ChatToolTrace>>(m.ToolsJson, ChatJson.Options)!,
                stored[m.Id].Select(Saved).ToList(), m.CreatedAt)).ToList());
    }
}
