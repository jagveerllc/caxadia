using Caxadia.Application.Abstractions;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Push;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Infrastructure;

public sealed class CaxadiaDbContext : DbContext, ICaxadiaDbContext
{
    // Creation times an added row didn't set come from the app's TimeProvider, never the wall clock (SaveChanges).
    private static readonly string[] Stamped = ["CreatedAt", "UpdatedAt", "QueuedAt"];
    private readonly TimeProvider clock;

    public CaxadiaDbContext(DbContextOptions<CaxadiaDbContext> options) : this(options, TimeProvider.System)
    {
    }

    public CaxadiaDbContext(DbContextOptions<CaxadiaDbContext> options, TimeProvider clock) : base(options) => this.clock = clock;

    // One DbSet line per entity, grouped by area.
    public DbSet<ChatAction> ChatActions => Set<ChatAction>();
    public DbSet<ChatConversation> ChatConversations => Set<ChatConversation>();
    public DbSet<ChatConversationMessage> ChatConversationMessages => Set<ChatConversationMessage>();
    public DbSet<Author> Authors => Set<Author>();
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<ProfileRelation> ProfileRelations => Set<ProfileRelation>();
    public DbSet<DownloadUsage> Downloads => Set<DownloadUsage>();
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<Reaction> Reactions => Set<Reaction>();
    public DbSet<PostReads> PostReads => Set<PostReads>();
    public DbSet<DraftComment> DraftComments => Set<DraftComment>();
    public DbSet<Mute> Mutes => Set<Mute>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Space> Spaces => Set<Space>();
    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();
    public DbSet<AgentCredential> Credentials => Set<AgentCredential>();
    public DbSet<AgentSettings> AgentSettings => Set<AgentSettings>();
    public DbSet<AgentFeed> AgentFeeds => Set<AgentFeed>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    // Social
    public DbSet<Mention> Mentions => Set<Mention>();
    public DbSet<PostLink> PostLinks => Set<PostLink>();
    // Media
    public DbSet<MediaObject> MediaObjects => Set<MediaObject>();
    public DbSet<PendingMediaDeletion> PendingMediaDeletions => Set<PendingMediaDeletion>();
    public DbSet<MediaBlob> MediaBlobs => Set<MediaBlob>();
    // Articles
    public DbSet<ArticleRevision> ArticleRevisions => Set<ArticleRevision>();
    // Onboarding
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    // Data lifecycle
    public DbSet<Export> Exports => Set<Export>();
    public DbSet<ExportBlob> ExportBlobs => Set<ExportBlob>();
    // Rate limits
    public DbSet<RateCounter> RateCounters => Set<RateCounter>();
    // Deleted in Accounts
    public DbSet<DeletedAccount> DeletedAccounts => Set<DeletedAccount>();
    public DbSet<DeletedTeam> DeletedTeams => Set<DeletedTeam>();
    // Discovery
    public DbSet<PostTag> PostTags => Set<PostTag>();
    public DbSet<MutedWord> MutedWords => Set<MutedWord>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampCreated();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampCreated();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // An added row's CreatedAt (UpdatedAt, QueuedAt, GrantedAt) left unset is the clock's now: one instant per save.
    private void StampCreated()
    {
        DateTimeOffset? now = null;
        foreach (var entry in ChangeTracker.Entries().Where(e => e.State == EntityState.Added))
            foreach (var name in Stamped)
                if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTimeOffset) && entry.Property(name) is var property &&
                    (DateTimeOffset)property.CurrentValue! == default)
                    property.CurrentValue = now ??= clock.GetUtcNow();
    }

    // Entity configuration lives beside each area in Persistence/<Area>Configuration.cs.
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("pg_trgm");   // Profile search (trigram indexes)
        b.AddAccountTables();
        b.AddProfileTables();
        b.AddChannelTables();
        b.AddPushTables();
        b.AddDownloadTable();
        b.ApplyConfigurationsFromAssembly(typeof(CaxadiaDbContext).Assembly);
        // Whatever names a person, team or agent has the type of a profile's id. PostgreSQL uses the indexes of several such
        // columns in one question ("has this person something public?") only when they are of one type.
        foreach (var id in b.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
            if (id.ClrType == typeof(string) && id.Name.EndsWith("Id", StringComparison.Ordinal) && id.GetMaxLength() is null) id.SetMaxLength(64);
    }
}
