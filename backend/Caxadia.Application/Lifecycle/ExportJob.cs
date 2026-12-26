using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Application.Notifications;
using Caxadia.Application.Retention;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// Builds pending exports and expires old ones. Each run first erases the files of ready exports
/// past <c>Retention:ExportDays</c> (0 keeps them), then builds up to <see cref="BatchSize"/> pending exports, oldest
/// first: the ZIP is stored with the storage provider, the export becomes ready, the requester gets <c>export_ready</c>
/// and their earlier exports of the same account or team expire. An export that can't be built (its team was deleted or
/// the requester stopped being its Owner, it is too large, or storage failed) becomes failed, and the person can ask
/// again. So does one whose build ended <see cref="MaxAttempts"/> times with the process, or for which Accounts didn't answer
/// that many times. Each export has its own savepoint, so one failure never undoes another.
/// </summary>
public sealed class ExportJob(IServiceScopeFactory scopes, IOptions<RetentionOptions> options, TimeProvider time, ILogger<ExportJob> logger) : IRecurringJob
{
    public const int BatchSize = 3;
    public const int MaxAttempts = 3;

    public string Name => "lifecycle-exports";

    public TimeSpan Interval => TimeSpan.FromMinutes(1);

    public async Task RunAsync(IServiceProvider scope, CancellationToken ct)
    {
        var db = scope.GetRequiredService<ICaxadiaDbContext>();
        var store = scope.GetRequiredService<ExportStore>();
        await Expire(db, store, ct);

        // Each request is tracked only when its turn comes: a rollback discards everything tracked.
        var pending = await db.Exports.AsNoTracking().Where(e => e.State == "pending").OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).Take(BatchSize).ToListAsync(ct);
        foreach (var export in pending)
        {
            var attempt = await CountAttempt(export.Id, ct);
            var failure = attempt > MaxAttempts
                ? new InvalidOperationException($"{MaxAttempts} builds were interrupted.")
                : await db.TryInSavepoint($"export_{export.Id:N}", async savepoint =>
                {
                    db.Exports.Attach(export);
                    if (export.Kind == "team")
                    {
                        // A team's whole content isn't left to what the requester's last visit said: ask Accounts who they are now.
                        var sub = await db.Authors.Where(p => p.Id == export.RequestedById).Select(p => p.Subject).SingleOrDefaultAsync(ct);
                        if (sub is not null) await scope.GetRequiredService<WorkspaceRefresh>().RefreshAsync(sub, ct);
                        // What it said stays when the export is then refused or fails.
                        await savepoint.KeepSoFar(ct);
                    }
                    await Build(scope, db, store, export, ct);
                    await db.SaveChangesAsync(ct);
                }, ct);
            if (failure is null) continue;
            if (failure is AccountsUnavailableException && attempt < MaxAttempts)
            {
                logger.LogWarning("Accounts can't say who owns the team of export {ExportId}; trying again at the next run: {Message}", export.Id, failure.Message);
                continue;
            }

            logger.LogError(failure, "Export {ExportId} failed", export.Id);
            var failed = await db.Exports.SingleAsync(e => e.Id == export.Id, ct);
            await store.TryEraseAsync(failed, ct);
            failed.State = "failed";
            await db.SaveChangesAsync(ct);
        }
    }

    // Counted on a connection of its own, so the count stays when the build takes the process (and this run's transaction)
    // down with it.
    private async Task<int> CountAttempt(Guid exportId, CancellationToken ct)
    {
        await using var own = scopes.CreateAsyncScope();
        var db = own.ServiceProvider.GetRequiredService<ICaxadiaDbContext>();
        await db.Exports.Where(e => e.Id == exportId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Attempts, e => e.Attempts + 1), ct);
        return await db.Exports.Where(e => e.Id == exportId).Select(e => e.Attempts).SingleAsync(ct);
    }

    private async Task Build(IServiceProvider scope, ICaxadiaDbContext db, ExportStore store, Export export, CancellationToken ct)
    {
        var builder = scope.GetRequiredService<ExportBuilder>();
        await using var file = store.Create(export);
        if (export.Kind == "team")
        {
            // Checked again now: the requester may have stopped being an Owner, or the team may be gone, since asking.
            var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(w => w.Id == export.WorkspaceId, ct);
            if (workspace is null || !await TeamExports.IsOwner(db, export.RequestedById, workspace.Id, ct))
                throw new InvalidOperationException("The requester is no longer an Owner of the team.");
            await builder.Team(export.RequestedById, workspace.Id, file, ct);
        }
        else
        {
            await builder.Account(export.RequestedById, file, ct);
        }
        store.Record(export, file);
        var now = LifecycleTime.Now(time);
        export.State = "ready";
        export.ReadyAt = now;
        export.ExpiresAt = options.Value.ExportDays > 0 ? now.AddDays(options.Value.ExportDays) : null;
        // The newest replaces the ones before it, so asking again and again doesn't pile up copies.
        await db.Exports.Where(e => e.RequestedById == export.RequestedById && e.Kind == export.Kind && e.WorkspaceId == export.WorkspaceId && e.State == "ready" && e.Id != export.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, now), ct);
        await scope.GetRequiredService<INotifier>().NotifyOwn(export.RequestedById, "export_ready", ct, export.Kind == "team" ? export.WorkspaceId : null);
        logger.LogInformation("Export {ExportId} ({Kind}) is ready: {Bytes} bytes", export.Id, export.Kind, export.ByteLength);
    }

    // Ready exports past their time lose their file and become expired. A file the store won't delete keeps its export
    // ready-but-past-expiry (downloads already answer 410) until a later run.
    private async Task Expire(ICaxadiaDbContext db, ExportStore store, CancellationToken ct)
    {
        var now = LifecycleTime.Now(time);
        var due = await db.Exports.Where(e => e.State == "ready" && e.ExpiresAt != null && e.ExpiresAt <= now).OrderBy(e => e.ExpiresAt).Take(100).ToListAsync(ct);
        foreach (var export in due)
        {
            if (!await store.TryEraseAsync(export, ct)) continue;
            export.State = "expired";
            export.StorageKey = null;
        }
        if (due.Count > 0) await db.SaveChangesAsync(ct);
    }
}
