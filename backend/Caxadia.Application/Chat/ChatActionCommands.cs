using System.Data;
using System.Text.Json.Nodes;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Entitlements;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Ai;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>
/// Runs a proposed change the person confirmed (<c>POST /api/chat/actions</c>), once: repeating it returns its receipt. It
/// calls no model; membership, role, plan and the target's version are checked again under the locks.
/// </summary>
public sealed record ConfirmChatActionCommand(Actor Actor, ChatConfirmation Confirmation) : IRequest<ChatReceipt>;

public sealed class ConfirmChatActionCommandHandler(ICaxadiaDbContext db, ChatWorkspaces workspaces, ChatProposals proposals,
    IChatTools tools, ChatAccess access, AiModels models, TimeProvider time) : IRequestHandler<ConfirmChatActionCommand, ChatReceipt>
{
    public async Task<ChatReceipt> Handle(ConfirmChatActionCommand request, CancellationToken ct)
    {
        var (actor, confirmation) = request;
        ContentAccess.RequireHuman(actor);
        if (!models.Enabled) throw new RuleException(503, "Chat is not configured on this instance.");
        var proof = proposals.Proof(actor, confirmation);
        if (proof.ExpiresAt <= time.GetUtcNow()) throw new RuleException(410, "This proposal expired. Ask Chat to prepare it again.");
        // A confirmation calls no model and costs nothing. Whether the person may use Chat can be a question to Accounts, so
        // it comes before the row locks. Their role and plan are looked at again under the locks.
        await access.Require(actor, await workspaces.Require(actor, confirmation.WorkspaceId, ct), ct);
        db.ChangeTracker.Clear(); // the locked reads below must see any concurrent role change
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var (row, message) = await proposals.Lock(proof, ct);
        var workspace = await workspaces.Lock(actor, confirmation.WorkspaceId, ct);
        if (!workspace.CanPublish) throw new RuleException(403, "Your current workspace role cannot perform this action.");
        if (!workspace.Entitlements.Included || !workspace.Entitlements.Features.Contains(EntitlementKeys.Features.Ai))
            throw new FeatureNotIncludedException(EntitlementKeys.Features.Ai);
        if (row.ExpiresAt <= time.GetUtcNow()) throw ChatProposals.InvalidToken();
        if (row.ConfirmedAt is not null)
        {
            await transaction.CommitAsync(ct);
            return new ChatReceipt(row.Receipt!);
        }
        var supplied = JsonNode.Parse(row.ArgumentsJson)!.AsObject();
        if (row.Name is "update_post" or "delete_post")
        {
            var targetId = supplied["id"]!.GetValue<Guid>();
            await db.Posts.FromSqlInterpolated($"SELECT * FROM \"Posts\" WHERE \"Id\" = {targetId} FOR UPDATE").ToListAsync(ct);
        }
        var prepared = await proposals.Prepare(actor, workspace, row.Name, supplied, proposal: false, ct);
        if (row.TargetUpdatedAt != prepared.TargetUpdatedAt) throw new RuleException(409, "The target post changed after this proposal. Ask Chat to prepare a new action.");
        var result = await tools.Invoke(row.Name, prepared.Arguments, ct);
        if (result.IsError) throw new RuleException(400, "The action could not be completed: " + result.Text);
        row.ConfirmedAt = time.GetUtcNow();
        row.Receipt = row.Summary;
        ChatConversations.SetState(message, row.Id, ChatActionStates.Done);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ChatReceipt(row.Receipt);
    }
}

/// <summary>
/// Marks a proposal dismissed in its saved conversation (<c>POST /api/chat/actions/dismiss</c>). Nothing runs; a confirmed
/// one stays done.
/// </summary>
public sealed record DismissChatActionCommand(Actor Actor, ChatConfirmation Confirmation) : IRequest<Unit>;

public sealed class DismissChatActionCommandHandler(ICaxadiaDbContext db, ChatWorkspaces workspaces, ChatProposals proposals) : IRequestHandler<DismissChatActionCommand, Unit>
{
    public async Task<Unit> Handle(DismissChatActionCommand request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var proof = proposals.Proof(request.Actor, request.Confirmation);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var (row, message) = await proposals.Lock(proof, ct);
        await workspaces.Lock(request.Actor, row.WorkspaceId, ct);
        if (row.ConfirmedAt is not null) return Unit.Value;
        ChatConversations.SetState(message, row.Id, ChatActionStates.Dismissed);
        db.ChatActions.Remove(row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Unit.Value;
    }
}
