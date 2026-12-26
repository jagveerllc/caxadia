using System.Data;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>
/// Deletes one of the person's conversations, its messages and the proposals in it, whose tokens stop working
/// (<c>DELETE /api/chat/conversations/{id}</c>).
/// </summary>
public sealed record DeleteChatConversationCommand(Actor Actor, Guid Id) : IRequest<Unit>;

public sealed class DeleteChatConversationCommandHandler(ICaxadiaDbContext db, ChatWorkspaces workspaces, ChatConversations conversations) : IRequestHandler<DeleteChatConversationCommand, Unit>
{
    public async Task<Unit> Handle(DeleteChatConversationCommand request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var person = request.Actor.Require();
        var id = request.Id;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var conversation = await conversations.Lock(id, ct);
        if (conversation is null || conversation.ProfileId != person) throw ChatConversations.NotFound();
        await workspaces.Lock(request.Actor, conversation.WorkspaceId, ct);
        var messages = db.ChatConversationMessages.Where(m => m.ConversationId == id);
        await db.ChatActions.Where(a => a.MessageId != null && messages.Any(m => m.Id == a.MessageId)).ExecuteDeleteAsync(ct);
        await db.ChatConversations.Where(c => c.Id == id).ExecuteDeleteAsync(ct);   // its messages through their foreign key
        await transaction.CommitAsync(ct);
        return Unit.Value;
    }
}
