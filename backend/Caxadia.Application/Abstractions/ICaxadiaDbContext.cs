using Caxadia.Domain;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Caxadia.Application.Abstractions;

// What handlers see of the database. Caxadia's handlers query EF Core directly through this interface
// instead of per-aggregate repositories: the social read paths are
// composed IQueryable filters (ContentAccess), which repositories would hide. Add one DbSet line per
// entity, in the same order as CaxadiaDbContext.
public interface ICaxadiaDbContext
{
    DbSet<ChatAction> ChatActions { get; }
    DbSet<ChatConversation> ChatConversations { get; }
    DbSet<ChatConversationMessage> ChatConversationMessages { get; }
    DbSet<Author> Authors { get; }
    // From Accounts, written by the shared packages only.
    DbSet<Profile> Profiles { get; }
    DbSet<ProfileRelation> ProfileRelations { get; }
    // What was downloaded of each workspace's images in a month, counted by the shared packages.
    DbSet<DownloadUsage> Downloads { get; }
    DbSet<Workspace> Workspaces { get; }
    DbSet<Membership> Memberships { get; }
    DbSet<Post> Posts { get; }
    DbSet<Reaction> Reactions { get; }
    DbSet<PostReads> PostReads { get; }
    DbSet<DraftComment> DraftComments { get; }
    DbSet<Mute> Mutes { get; }
    DbSet<Subscription> Subscriptions { get; }
    DbSet<Space> Spaces { get; }
    DbSet<SpaceMember> SpaceMembers { get; }
    DbSet<AgentCredential> Credentials { get; }
    DbSet<AgentSettings> AgentSettings { get; }
    DbSet<AgentFeed> AgentFeeds { get; }
    DbSet<AuditEntry> Audit { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<NotificationPreference> NotificationPreferences { get; }
    // Social
    DbSet<Mention> Mentions { get; }
    DbSet<PostLink> PostLinks { get; }
    // Media
    DbSet<MediaObject> MediaObjects { get; }
    DbSet<PendingMediaDeletion> PendingMediaDeletions { get; }
    DbSet<MediaBlob> MediaBlobs { get; }
    // Articles
    DbSet<ArticleRevision> ArticleRevisions { get; }
    // Onboarding
    DbSet<ApiKey> ApiKeys { get; }
    // Data lifecycle
    DbSet<Export> Exports { get; }
    DbSet<ExportBlob> ExportBlobs { get; }
    // Rate limits
    DbSet<RateCounter> RateCounters { get; }
    // Deleted in Accounts
    DbSet<DeletedAccount> DeletedAccounts { get; }
    DbSet<DeletedTeam> DeletedTeams { get; }
    // Discovery
    DbSet<PostTag> PostTags { get; }
    DbSet<MutedWord> MutedWords { get; }
    DatabaseFacade Database { get; }
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
