using System.Text.Json.Nodes;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Chat;
using Caxadia.Application.Common;
using Caxadia.Application.Keys;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.Notifications;
using Caxadia.Application.Profiles;
using Caxadia.Application.RateLimits;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Lifecycle;
using Caxadia.Infrastructure.Media;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Outbound;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Push;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;

namespace Caxadia.Tests;

public static class TestServices
{
    /// <summary>What the app registers below its HTTP routes, with the tests' Accounts. The caller adds the database.</summary>
    /// <param name="objects">The object store, with <c>Storage:Provider</c> set to one.</param>
    public static IServiceCollection AddCaxadia(this IServiceCollection services, FakeAccounts accounts, IConfiguration? settings = null, IObjectStore? objects = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(TestApps.Required.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)))
            .AddConfiguration(settings ?? new ConfigurationBuilder().Build()).Build();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = Environments.Development });
        services.AddSingleton(new Site("Caxadia", TestApps.PublicUrl));
        services.AddSingleton(InstanceConfigurationReader.ReadProduct(configuration, "caxadia", "apiKeys", PostLinks.Feature, NotificationPushJob.Feature));
        services.AddCaxadiaApplication();
        services.AddAccounts<CaxadiaDbContext>(configuration, "caxadia").UseAccounts(accounts);
        services.AddProfiles<PublicPeople>();
        services.AddAuthentication().AddApiKeys<ApiKeyRules>(ApiKeyRules.Prefix, ApiKeyRules.Scopes);
        services.AddPurchases(configuration, part => part == ChatAccess.Part);
        services.AddOutbound(configuration).AddChannels<CaxadiaDbContext>().AddPush<CaxadiaDbContext>();
        // Write quotas off unless the test's settings set them, so tests can write in bulk.
        services.AddOptions<RateLimitsOptions>().Configure(o => o.Off()).Bind(configuration.GetSection(RateLimitsOptions.SectionName));
        // Chat's handlers need what the API registers. Its tests run the API.
        services.AddSingleton<IChatTools, NoChatTools>().AddAi(configuration).AddAppSecret(configuration);
        services.AddCaxadiaMedia(configuration).AddCaxadiaLifecycle(configuration);
        if (objects is not null) services.AddSingleton(objects);
        return services;
    }

    private sealed class NoChatTools : IChatTools
    {
        public JsonObject Normalize(string name, JsonObject supplied) => throw new NotSupportedException();
        public Task<ChatToolResult> Invoke(string name, JsonObject arguments, CancellationToken ct) => throw new NotSupportedException();
    }
}
