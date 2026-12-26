using Caxadia.Application.Abstractions;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>What Chat uses of the workspace's allowance in Accounts (docs/chat.md, "Workspace usage").</summary>
public sealed class ChatUsage(ICaxadiaDbContext db, IUsageMeter meter, TimeProvider time)
{
    /// <summary>
    /// How many turns without an answer a workspace isn't charged for in one day (UTC). Later ones are charged for what they
    /// used, so that failing on purpose isn't free work.
    /// </summary>
    public const int FreeFailuresPerDay = 20;

    public Turn Start(WorkspaceDto workspace, string subject) => new(this, meter, workspace, subject);

    private async Task<bool> IsFree(Guid workspaceId)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        return await db.Workspaces.Where(w => w.Id == workspaceId && (w.ChatFailuresOn != today || w.ChatFailures < FreeFailuresPerDay))
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.ChatFailures, w => w.ChatFailuresOn == today ? w.ChatFailures + 1 : 1)
                .SetProperty(w => w.ChatFailuresOn, today)) == 1;
    }

    /// <summary>One question and all calls to the model that it takes, paid for once at its end.</summary>
    public sealed class Turn(ChatUsage usage, IUsageMeter meter, WorkspaceDto workspace, string subject)
    {
        private readonly List<UsageHold> holds = [];
        private decimal held, used;

        /// <summary>Before each call: Accounts holds what the turn used so far and the most that this call may cost.</summary>
        public async Task Hold(long next, CancellationToken ct)
        {
            var missing = used + next - held;
            if (missing <= 0) return;
            holds.Add(await meter.ReserveAsync(workspace.ExternalId, subject, "ai_tokens", missing, $"chat:{Guid.NewGuid():N}", ct));
            held += missing;
        }

        public void Use(long quantity) => used += quantity;

        /// <summary>Charges what the turn used, or gives everything back when it failed and the workspace has a free failure left today.</summary>
        public async Task Settle(bool failed)
        {
            if (used > 0 && !(failed && await usage.IsFree(workspace.Id))) holds[0].Use(used);
            foreach (var hold in holds) await hold.DisposeAsync();
        }
    }
}
