using Caxadia.Application.Common;
using Caxadia.Application.Jobs;
using Caxadia.Application.Media;
using Caxadia.Infrastructure.Jobs;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Caxadia.Infrastructure.Media;

public static class MediaServiceCollectionExtensions
{
    /// <summary>
    /// Media: the <c>Storage:*</c>, <c>Media:*</c> and <c>Jobs:*</c> settings (validated at startup), the object store, the
    /// SkiaSharp image processor, the media jobs and the host of the recurring jobs. The Application services (signed URLs, views,
    /// attachments, the store) are in <c>AddCaxadiaApplication</c>.
    /// </summary>
    public static IServiceCollection AddCaxadiaMedia(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddStorage(configuration);
        services.AddDownloads();
        services.AddOptions<MediaOptions>().Bind(configuration.GetSection(MediaOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<MediaOptions>, MediaOptionsValidator>();
        services.AddOptions<JobsOptions>().Bind(configuration.GetSection(JobsOptions.SectionName)).ValidateOnStart();

        services.AddSingleton<IImageProcessor, SkiaImageProcessor>();

        services.AddRecurringJob<MediaCleanupJob>();
        services.AddHostedService<RecurringJobHost>();
        return services;
    }
}
