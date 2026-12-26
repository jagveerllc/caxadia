using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Caxadia.Application.Jobs;

/// <summary>
/// Background work that runs every <see cref="Interval"/> in the API process. The host runs each run in
/// its own DI scope, by default inside a database transaction holding the job's advisory lock, so with several replicas one runs
/// it and the others skip. Writes through the scope's <c>ICaxadiaDbContext</c> commit with that transaction.
/// </summary>
public interface IRecurringJob
{
    /// <summary>Unique and stable: it names the lock (<c>caxadia:job:{Name}</c>) and the log lines.</summary>
    string Name { get; }

    TimeSpan Interval { get; }

    /// <summary>Set only when the job claims its own work atomically and can safely run on several replicas.</summary>
    bool ClaimsOwnWork => false;

    Task RunAsync(IServiceProvider scope, CancellationToken ct);
}

/// <summary>The <c>Jobs</c> configuration section.</summary>
public sealed class JobsOptions
{
    public const string SectionName = "Jobs";

    /// <summary>Run recurring jobs in this process. Set false on replicas that should only serve requests.</summary>
    public bool Enabled { get; set; } = true;
}

public static class RecurringJobRegistration
{
    /// <summary>Registers a recurring job for the host (a singleton; it gets its scope in <see cref="IRecurringJob.RunAsync"/>).</summary>
    public static IServiceCollection AddRecurringJob<T>(this IServiceCollection services) where T : class, IRecurringJob
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRecurringJob, T>());
        return services;
    }
}
