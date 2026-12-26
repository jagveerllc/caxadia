using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Common;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>A finished turn: the question, the answer with its context, and the proposals it made.</summary>
public sealed record ChatTurn(string Question, string Answer, string? Model, IReadOnlyList<ChatToolTrace> Tools, IReadOnlyList<ChatAction> Proposed);

/// <summary>
/// Saved conversations (docs/chat.md, "Saved conversations"). Each turn's question and answer, with the context it used and
/// the changes it proposed, go into the person's conversation in the selected workspace.
/// Only that person reads it, and only while still a member of the workspace. A conversation is locked (FOR UPDATE) while a
/// message is added or a proposal's state changes, so messages keep their order and states aren't lost.
/// </summary>
public sealed partial class ChatConversations(ICaxadiaDbContext db, TimeProvider time)
{
    // How much of a conversation goes to the model again with each question.
    private const int ContextMessages = 20, ContextCharacters = 40000, ContextMessageCharacters = 8000;

    public IQueryable<ChatConversation> Own(Actor actor, Guid workspaceId)
    {
        var person = actor.Require();
        return db.ChatConversations.AsNoTracking().Where(c => c.ProfileId == person && c.WorkspaceId == workspaceId);
    }

    public Task<ChatConversation?> Lock(Guid id, CancellationToken ct) =>
        db.ChatConversations.FromSqlInterpolated($"SELECT * FROM \"ChatConversations\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct);

    /// <summary>
    /// Before a turn that continues a conversation: it is the person's, in this workspace, and has room for a question and its
    /// answer. Returns what was said last, as much as the model gets to read.
    /// </summary>
    public async Task<IReadOnlyList<ChatMessage>> Continue(Actor actor, Guid workspaceId, Guid id, CancellationToken ct)
    {
        var count = await Own(actor, workspaceId).Where(c => c.Id == id).Select(c => (int?)c.MessageCount).SingleOrDefaultAsync(ct) ?? throw NotFound();
        RequireRoom(count);
        var last = await db.ChatConversationMessages.AsNoTracking().Where(m => m.ConversationId == id)
            .OrderByDescending(m => m.Sequence).Take(ContextMessages).ToListAsync(ct);
        var now = time.GetUtcNow();
        var room = ContextCharacters;
        return last.Select(m => new ChatMessage(m.Role, ForModel(m, now))).TakeWhile(m => (room -= m.Content.Length) >= 0)
            .Reverse().SkipWhile(m => m.Role != "user").ToList();
    }

    private static void RequireRoom(int count)
    {
        if (count + 2 > ChatConversation.MaxMessages)
            throw new RuleException(409, "This conversation has reached its length limit. Start a new one to continue.");
    }

    public async Task RequireNewConversation(Actor actor, CancellationToken ct)
    {
        var person = actor.Require();
        if (await db.ChatConversations.CountAsync(c => c.ProfileId == person, ct) >= ChatConversation.MaxPerPerson)
            throw new RuleException(409, $"You can save up to {ChatConversation.MaxPerPerson} conversations. Delete one to start another.");
    }

    // An answer with what became of its proposals, so that a follow-up can say "publish the second one after all".
    private static string ForModel(ChatConversationMessage message, DateTimeOffset now)
    {
        var proposed = Actions(message).Select(a => new { a.Name, a.Arguments, state = a.StateAt(now) }).ToList();
        var text = proposed.Count == 0 ? message.Content
            : $"{message.Content}\nProposed changes and their current state:\n{JsonSerializer.Serialize(proposed, ChatJson.Options)}";
        return text.Length <= ContextMessageCharacters ? text : TextRules.Cut(text, ContextMessageCharacters) + "\n[Shortened]";
    }

    /// <summary>
    /// After a turn: the question and the answer (with its proposals) join the conversation, a new one for the first
    /// question. Returns the conversation's id. The turn ran, so nothing cancels this.
    /// </summary>
    public async Task<Guid> SaveTurn(Actor actor, Guid workspaceId, Guid? conversationId, ChatTurn turn)
    {
        var ct = CancellationToken.None;
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        ChatConversation conversation;
        if (conversationId is { } id)
        {
            conversation = await Lock(id, ct) ?? throw NotFound();   // deleted while the turn ran
            if (conversation.ProfileId != actor.Require() || conversation.WorkspaceId != workspaceId) throw NotFound();
            RequireRoom(conversation.MessageCount);
        }
        else
        {
            // Different workspaces count towards the same limit. Serialize creation only after the model returns.
            var key = "caxadia:chat:" + actor.Require();
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
            await RequireNewConversation(actor, ct);
            conversation = new ChatConversation { ProfileId = actor.Require(), WorkspaceId = workspaceId, Title = Title(turn.Question), CreatedAt = now, UpdatedAt = now };
            db.ChatConversations.Add(conversation);
        }
        Append(conversation, "user", turn.Question, now);
        var reply = Append(conversation, "assistant", turn.Answer, now);
        reply.Model = string.IsNullOrEmpty(turn.Model) ? null : turn.Model;
        if (turn.Tools.Count > 0) reply.ToolsJson = JsonSerializer.Serialize(turn.Tools, ChatJson.Options);
        if (turn.Proposed.Count > 0)
        {
            reply.ActionsJson = JsonSerializer.Serialize(turn.Proposed.Select(a =>
                new StoredChatAction(a.Id, a.Name, JsonSerializer.Deserialize<JsonElement>(a.ArgumentsJson), a.Summary, a.ExpiresAt, ChatActionStates.Pending)), ChatJson.Options);
            foreach (var row in turn.Proposed) row.MessageId = reply.Id;
            db.ChatActions.AddRange(turn.Proposed);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return conversation.Id;
    }

    private ChatConversationMessage Append(ChatConversation conversation, string role, string content, DateTimeOffset now)
    {
        var message = new ChatConversationMessage { ConversationId = conversation.Id, Sequence = ++conversation.MessageCount, Role = role, Content = content, CreatedAt = now };
        conversation.UpdatedAt = now;
        db.ChatConversationMessages.Add(message);
        return message;
    }

    internal static List<StoredChatAction> Actions(ChatConversationMessage message) =>
        message.ActionsJson is null ? [] : JsonSerializer.Deserialize<List<StoredChatAction>>(message.ActionsJson, ChatJson.Options)!;

    internal static void SetState(ChatConversationMessage message, Guid actionId, string state) =>
        message.ActionsJson = JsonSerializer.Serialize(Actions(message).Select(a => a.Id == actionId ? a with { State = state } : a), ChatJson.Options);

    public static RuleException NotFound() => new(404, "Chat conversation not found.");

    // The first question, on one line, cut to the title's length.
    private static string Title(string question) => TextRules.Shorten(Spaces().Replace(question, " ").Trim(), ChatConversation.MaxTitleLength);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
