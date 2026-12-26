using Caxadia.Application.Abstractions;
using Microsoft.EntityFrameworkCore.Storage;

namespace Caxadia.Application.Jobs;

/// <summary>
/// One item of a recurring job in a savepoint of the job host's transaction, so an item that fails is undone alone and the
/// others still commit.
/// </summary>
public static class JobSavepoints
{
    /// <summary>
    /// Runs <paramref name="work"/> in its own savepoint. Null when it succeeded; otherwise what failed, once its changes
    /// are rolled back and the context tracks nothing (the caller decides what to log or record). Cancelling the job isn't a
    /// failure: it passes through and ends the whole run.
    /// </summary>
    public static async Task<Exception?> TryInSavepoint(this ICaxadiaDbContext db, string name, Func<JobSavepoint, Task> work, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw new InvalidOperationException("Recurring jobs run inside the job host's transaction.");
        await transaction.CreateSavepointAsync(name, ct);
        try
        {
            await work(new JobSavepoint(transaction, name));
            await transaction.ReleaseSavepointAsync(name, ct);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await transaction.RollbackToSavepointAsync(name, ct);
            db.ChangeTracker.Clear();
            return ex;
        }
    }
}

/// <summary>The savepoint an item runs in.</summary>
public sealed class JobSavepoint(IDbContextTransaction transaction, string name)
{
    /// <summary>Keeps everything done so far, whatever happens to the rest of the item.</summary>
    public async Task KeepSoFar(CancellationToken ct)
    {
        await transaction.ReleaseSavepointAsync(name, ct);
        await transaction.CreateSavepointAsync(name, ct);
    }
}
