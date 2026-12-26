using Caxadia.Application.Agents;
using Caxadia.Application.Keys;
using Caxadia.Application.Articles;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Jobs;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Links;
using Caxadia.Application.Media;
using Caxadia.Application.Mentions;
using Caxadia.Application.Notifications;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.Quotes;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Reports;
using Caxadia.Application.Spaces;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Handlers;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Reports;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Application;

public static class DependencyInjection
{
    // The handlers, validators and the scoped services they share. Program.cs and the tests' mediator both use it,
    // so tests run the same pipeline (validation included) as HTTP, MCP and chat. Needs ICaxadiaDbContext and Accounts
    // (AddAccounts, AddPurchases) and the app's secret (AddAppSecret) registered.
    public static IServiceCollection AddCaxadiaApplication(this IServiceCollection services)
    {
        services.AddHandlers(typeof(DependencyInjection).Assembly, handlers => handlers
            .AddOpenBehavior(typeof(WriteQuotaBehavior<,>))              // After validation
            .AddBehavior<IPipelineBehavior<SetFollowCommand, Unit>, FollowNotifications>());
        services.AddScoped<ContentAccess>();
        services.AddScoped<AbsentPerson>();
        services.AddScoped<ProfileViews>();
        services.AddScoped<ProfilePages>();                              // Whom somebody muted, who liked a post
        services.AddScoped<PostViews>();
        services.AddScoped<Posts.ReplyPages>();
        services.AddScoped<WorkspaceViews>();
        services.AddScoped<SpaceViews>();
        // Social
        services.AddScoped<INotifier, Notifier>();
        services.AddScoped<AgentChannel>();
        services.AddScoped<TeamChannel>();                               // Their tables and worker are the host's: AddChannelWorker
        services.AddScoped<PostQuotes>();
        services.AddScoped<Posts.Interactions>();
        services.AddScoped<PostMentions>();
        services.AddScoped<AgentSupervision>();
        services.AddScoped<PostPublication>();
        // Media: signed URLs, the media projections, attachments and the byte store. The image processor,
        // the object store, the Storage/Media/Jobs settings and the job host come from Infrastructure (AddCaxadiaMedia).
        services.AddSingleton<MediaUrls>();
        services.AddScoped<MediaViews>();
        services.AddScoped<MediaAttachments>();
        services.AddScoped<MediaStore>();
        services.AddScoped<ImageStorage>();
        services.AddScoped<ImageDownloads>();
        // The cards of pages that posts link to (OutboundHttp is the host's: AddOutbound)
        services.AddScoped<PostLinks>();
        services.AddSingleton<FeedReader>();
        // Articles
        services.AddSingleton<SitemapCache>();
        services.AddScoped<ArticleSlugs>();
        services.AddScoped<ArticleSaves>();
        services.AddScoped<ArticleViews>();
        services.AddScoped<RevisionAccess>();
        // Writing: short posts' edit history, threads and scheduled drafts
        services.AddScoped<Posts.PostHistory>();
        services.AddScoped<Posts.PostThreads>();
        services.AddScoped<Posts.DraftComments>();
        services.AddScoped<PostSchedules>();
        services.AddRecurringJob<ScheduledPublishing>();
        // Data lifecycle: exports and purges. The Retention settings and the lifecycle jobs come from
        // Infrastructure (AddCaxadiaLifecycle).
        services.AddScoped<ExportStore>();
        services.AddScoped<ExportViews>();
        services.AddScoped<ExportBuilder>();
        services.AddScoped<LifecyclePurge>();
        // Rate limits: the write quotas and their counters' cleanup
        services.AddScoped<WriteQuotas>();
        services.AddRecurringJob<RateCounterCleanupJob>();
        // Accounts: who people are, their workspaces and plans, agents' seats, reports and what was deleted there
        services.AddScoped<ISignInStore, SignInStore>();
        services.AddScoped<AccountAgents>();
        services.AddScoped<TeamRefresh>();
        services.AddScoped<AgentConnections>();
        services.AddScoped<AgentMemberships>();
        services.AddScoped<AgentAuthentication>();
        services.AddScoped<ApiKeyOwners>();
        services.AddScoped<ApiKeyActors>();
        services.AddScoped<Entitlements.PublishingGates>();
        services.AddScoped<PaidBadges>();
        services.AddReports<ReportableContent>();
        services.AddScoped<IAccountEraser, AccountEraser>();
        services.AddScoped<ITeamEraser, TeamEraser>();
        // Workspace chat: proposals and saved conversations (the model loop and its tools are the API's)
        services.AddScoped<Chat.ChatAccess>();
        services.AddScoped<Chat.ChatWorkspaces>();
        services.AddScoped<Chat.ChatProposals>();
        services.AddScoped<Chat.ChatConversations>();
        services.AddScoped<Chat.ChatUsage>();
        // Discovery: hashtags, trending tags (cached per process) and muted words
        services.AddScoped<Tags.PostTags>();
        services.AddScoped<Tags.MutedWords>();
        services.AddSingleton<Tags.TrendingTagsCache>();
        return services;
    }
}
