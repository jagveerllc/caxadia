using System.Collections.Concurrent;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Jagveer.Platform.Runtime.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Caxadia.Infrastructure.Jobs;

/// <summary>
/// Runs the registered <see cref="IRecurringJob"/>s in the API process. Each run gets its own DI scope and, unless it claims its own work,
/// a transaction holding <c>pg_try_advisory_xact_lock(hashtext('caxadia:job:' || name))</c>: when another replica holds
/// it, this one skips the run. Every job has a loop of its own, so a long one, such as a large export, holds up no other. Runs
/// are spread by up to 10% of the interval. A failure is a line in the log, an error when the job fails again, and the job runs
/// again at its next interval; it never stops the host. <c>Jobs:Enabled=false</c> runs nothing in this process.
/// </summary>
public sealed class RecurringJobHost(
    IServiceScopeFactory scopes,
    IEnumerable<IRecurringJob> jobs,
    IOptions<JobsOptions> options,
    TimeProvider time,
    ILogger<RecurringJobHost> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, FailedTries> tries = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var list = jobs.ToList();
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Jobs:Enabled is false; recurring jobs ({Count}) don't run in this process", list.Count);
            return;
        }
        await Task.WhenAll(list.Select(job => RepeatAsync(job, stoppingToken)));
    }

    private async Task RepeatAsync(IRecurringJob job, CancellationToken stoppingToken)
    {
        try
        {
            // The first run comes a minute after startup (or an interval, if shorter), not a whole interval after every deploy.
            await Task.Delay(Min(job.Interval, FirstRunDelay) + Jitter(job.Interval), time, stoppingToken);
            while (true)
            {
                await TryRunAsync(job, stoppingToken);
                await Task.Delay(job.Interval + Jitter(job.Interval), time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>
    /// One run of <paramref name="job"/> under its lock. True when it ran and committed; false when another process held
    /// the lock or the run failed (logged).
    /// </summary>
    public async Task<bool> TryRunAsync(IRecurringJob job, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (job.ClaimsOwnWork)
            {
                await job.RunAsync(scope.ServiceProvider, cancellationToken);
            }
            else
            {
                var db = scope.ServiceProvider.GetRequiredService<ICaxadiaDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var lockName = "caxadia:job:" + job.Name;
                var locked = await db.Database
                    .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtext({lockName})) AS \"Value\"")
                    .SingleAsync(cancellationToken);
                if (!locked)
                {
                    logger.LogDebug("Recurring job {Job} is running elsewhere; skipped", job.Name);
                    return false;
                }
                await job.RunAsync(scope.ServiceProvider, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            Tries(job).Worked(Step(job));
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Tries(job).Failed(Step(job), ex);
            return false;
        }
    }

    // One for each job, because they run side by side.
    private FailedTries Tries(IRecurringJob job) => tries.GetOrAdd(job.Name, _ => new(time, logger));

    private static string Step(IRecurringJob job) => $"run the job {job.Name}";

    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(1);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Jitter(TimeSpan interval) => interval * (Random.Shared.NextDouble() * 0.1);
}
