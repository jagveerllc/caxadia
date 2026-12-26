using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Retention;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Caxadia.Infrastructure.Lifecycle;

public static class LifecycleServiceCollectionExtensions
{
    /// <summary>
    /// Data lifecycle: the <c>Retention:*</c> settings (validated at startup) and the recurring jobs that
    /// build and expire exports and apply retention. They run on the job host
    /// <c>AddCaxadiaMedia</c> registers. The Application services (exports, the purge) are in
    /// <c>AddCaxadiaApplication</c>.
    /// </summary>
    public static IServiceCollection AddCaxadiaLifecycle(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RetentionOptions>, RetentionOptionsValidator>();
        services.AddRecurringJob<ExportJob>();
        services.AddRecurringJob<DeletedContentRetentionJob>();
        services.AddRecurringJob<RecordsRetentionJob>();
        return services;
    }
}
