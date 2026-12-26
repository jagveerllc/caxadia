using Caxadia.Api.Auth;
using Caxadia.Api.Chat;
using Caxadia.Application;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Chat;
using Caxadia.Application.Common;
using Caxadia.Application.Instance;
using Caxadia.Application.Jobs;
using Caxadia.Application.Keys;
using Caxadia.Application.Links;
using Caxadia.Application.Notifications;
using Caxadia.Application.Profiles;
using Caxadia.Application.RateLimits;
using Caxadia.Infrastructure;
using Caxadia.Infrastructure.Lifecycle;
using Caxadia.Infrastructure.Media;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Email;
using Jagveer.Platform.Runtime.Hosting;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Outbound;
using Jagveer.Platform.Runtime.Problems;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Push;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Tools;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace Caxadia.Api.Hosting;

public static class CaxadiaServices
{
    public const string Name = "Caxadia";

    /// <summary>Everything the app and its background work need besides the database. Each setting is checked before the process does anything.</summary>
    public static IServiceCollection AddCaxadia(this IServiceCollection services, IConfiguration configuration, InstanceConfiguration instance)
    {
        var name = instance.Instance.Name ?? Name;
        services.AddSingleton(instance);
        services.AddSingleton(provider => new Site(name, provider.GetRequiredService<AppInstance>().PublicUrl));
        services.AddHttpContextAccessor();
        services.AddScoped<ICaxadiaDbContext>(provider => provider.GetRequiredService<CaxadiaDbContext>());

        services
            .AddHosting<CaxadiaDbContext>(configuration)
            .AddProblems()
            .AddAppSecret(configuration)              // Signs image addresses and seals what Chat proposes
            .AddCaxadiaApplication()
            .AddAccounts<CaxadiaDbContext>(configuration, "caxadia")
            .AddProfiles<PublicPeople>()
            .AddAccountsWorker<CaxadiaDbContext>()
            .AddDigests<CaxadiaDbContext, DigestWriter>()
            .AddNotificationEmails<UnseenNotifications>()
            .AddRateLimits(configuration)
            .AddOutbound(configuration)               // Reads the pages that posts link to, and agents' feeds
            .AddChannelWorker<CaxadiaDbContext>()     // Posts what happens to a team to its channel, and calls agents
            .AddPurchases(configuration, part => part == ChatAccess.Part);
        if (instance.Enabled(PostLinks.Feature)) services.AddRecurringJob<LinkPreviewJob>();
        services.AddRecurringJob<AgentFeedJob>();
        if (instance.Enabled(NotificationPushJob.Feature)) services.AddPushWorker<CaxadiaDbContext>().AddRecurringJob<NotificationPushJob>();
        else services.AddPush<CaxadiaDbContext>();
        services.AddCaxadiaMedia(configuration);       // Images and the job host
        services.AddCaxadiaLifecycle(configuration);   // Exports, purges and retention

        services.AddSignIn(options => options.UseKeys(AgentAuthentication.Prefix, AgentHandler.SchemeName))
            .AddScheme<AuthenticationSchemeOptions, AgentHandler>(AgentHandler.SchemeName, null)
            .AddApiKeys<ApiKeyRules>(ApiKeyRules.Prefix, ApiKeyRules.Scopes)
            .AddConnections<ConnectorAdmission>(name, instance.Enabled("mcp") && instance.Enabled("connectors"),
                ConnectorScopes.Read, ConnectorScopes.Drafts, ConnectorScopes.Post);
        services.AddServerInfo(Name, instance).AddMcpServer()
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless).WithTools<SocialTools>()
            .ConfigureAccess(instance.Enabled("connectors"));

        services.Add<InstanceOptions, InstanceOptionsValidator>(configuration, InstanceOptions.SectionName);
        services.Add<RateLimitsOptions, RateLimitsOptionsValidator>(configuration, RateLimitsOptions.SectionName);
        services.AddChat(configuration, instance.Enabled("chat"));
        return services;
    }

    private static void AddChat(this IServiceCollection services, IConfiguration configuration, bool enabled)
    {
        services.AddAi(configuration);
        // Nothing else asks a model here.
        if (!enabled) services.PostConfigure<AiOptions>(ai => ai.Provider = AiProvider.None);
        services.AddScoped<ChatProvider>();
        services.AddScoped<ChatToolCatalog>();
        services.AddScoped<IChatTools>(provider => provider.GetRequiredService<ChatToolCatalog>());
        services.AddScoped<ChatService>();
        // An answer takes up to 90 seconds, and what it used is still charged when the server stops.
        services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMinutes(2));
    }

    private static void Add<TOptions, TValidator>(this IServiceCollection services, IConfiguration configuration, string section)
        where TOptions : class
        where TValidator : class, IValidateOptions<TOptions>
    {
        services.AddOptions<TOptions>().Bind(configuration.GetSection(section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<TOptions>, TValidator>();
    }
}
