using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Caxadia.Tests.Lifecycle;

// What the purges cover (docs/api.md, "Account deletion" and "Team deletion"): every table of the model, and
// every column in it that holds a profile's or a workspace's id, with what LifecyclePurge.Account (a person, and their
// Personal workspace) and LifecyclePurge.Team (a team profile, its agents and its workspace) do about it. A new table, or a
// new column holding such an id, fails TheModelIsClassified until it is listed here; ThePurgesLeaveNoRowPointingAtWhatTheyErased
// then checks on PostgreSQL that, after each purge, no row of an erased column points at what was purged.
public sealed class PurgeCoverageTests : LifecycleTest
{
    private enum Ref { Profile, Workspace }

    // The purge leaves no row holding the id (the row is deleted, or the id cleared). Any other value is the reviewed reason
    // the column keeps it.
    private const string Erased = "erased";

    private sealed record Column(Type Entity, string Property, Ref Ref, string Account, string Team);

    private static readonly Column[] Columns =
    [
        new(typeof(Author), nameof(Author.Id), Ref.Profile, Erased, Erased),
        new(typeof(Author), nameof(Author.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(Workspace), nameof(Workspace.Id), Ref.Workspace, Erased, Erased),
        new(typeof(Workspace), nameof(Workspace.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(Membership), nameof(Membership.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(Membership), nameof(Membership.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(Mute), nameof(Mute.SourceId), Ref.Profile, Erased, Erased),
        new(typeof(Mute), nameof(Mute.TargetId), Ref.Profile, Erased, Erased),
        new(typeof(Subscription), nameof(Subscription.SubscriberId), Ref.Profile, Erased, "only people have them"),
        new(typeof(Subscription), nameof(Subscription.AuthorId), Ref.Profile, Erased, Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.AuthorId), Ref.Profile, Erased, Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.ActorId), Ref.Profile, "a team's post the person wrote stays the team's", Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.AgentId), Ref.Profile, Erased, Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.ScheduledById), Ref.Profile, Erased, Erased),
        new(typeof(Domain.Post), nameof(Domain.Post.ApprovedById), Ref.Profile, "that somebody checked a team's post stays with the post", Erased),
        new(typeof(Reaction), nameof(Reaction.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(Mention), nameof(Mention.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(DraftComment), nameof(DraftComment.AuthorId), Ref.Profile, Erased, Erased),
        new(typeof(ArticleRevision), nameof(ArticleRevision.ActorId), Ref.Profile, "a version of a team's article the person wrote stays with the article", Erased),
        new(typeof(MediaObject), nameof(MediaObject.UploaderId), Ref.Profile, Erased, Erased),
        new(typeof(MediaObject), nameof(MediaObject.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(AgentCredential), nameof(AgentCredential.AgentId), Ref.Profile, Erased, Erased),
        new(typeof(AgentCredential), nameof(AgentCredential.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(AgentSettings), nameof(AgentSettings.AgentId), Ref.Profile, Erased, Erased),
        new(typeof(AgentFeed), nameof(AgentFeed.AgentId), Ref.Profile, Erased, Erased),
        new(typeof(AgentSettings), nameof(AgentSettings.ResponsibleId), Ref.Profile, Erased, Erased),
        new(typeof(AuditEntry), nameof(AuditEntry.ActorId), Ref.Profile, "a team's activity log keeps who acted until Retention:AuditDays", Erased),
        new(typeof(AuditEntry), nameof(AuditEntry.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(Notification), nameof(Notification.RecipientId), Ref.Profile, Erased, Erased),
        new(typeof(Notification), nameof(Notification.ActorId), Ref.Profile, Erased, Erased),
        new(typeof(Notification), nameof(Notification.AddresseeId), Ref.Profile, Erased, Erased),
        new(typeof(Notification), nameof(Notification.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(NotificationPreference), nameof(NotificationPreference.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(Export), nameof(Export.RequestedById), Ref.Profile, Erased, Erased),
        new(typeof(Export), nameof(Export.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(ChatAction), nameof(ChatAction.ActorId), Ref.Profile, Erased, Erased),
        new(typeof(ChatAction), nameof(ChatAction.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(ChatConversation), nameof(ChatConversation.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(ChatConversation), nameof(ChatConversation.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(MutedWord), nameof(MutedWord.ProfileId), Ref.Profile, Erased, Erased),
        new(typeof(Space), nameof(Space.WorkspaceId), Ref.Workspace, Erased, Erased),
        new(typeof(SpaceMember), nameof(SpaceMember.AuthorId), Ref.Profile, Erased, Erased),
        new(typeof(Channel), nameof(Channel.OwnerId), Ref.Workspace, "only a team has a channel", Erased),
    ];

    // Internal to the shared packages.
    private static readonly Type ChannelPost = Shared("Channels.ChannelPost"), PushDevice = Shared("Push.PushDevice"), PushPost = Shared("Push.PushPost");

    private static Type Shared(string name) => typeof(Channel).Assembly.GetType($"Jagveer.Platform.Runtime.{name}", throwOnError: true)!;

    // Id columns that hold neither (a post, credential, image, notification or export):
    // what they point at goes with its own owner. A row's own Id is never listed.
    private static readonly HashSet<(Type, string)> Others =
    [
        (typeof(Author), nameof(Author.PinnedPostId)), (typeof(AgentSettings), nameof(AgentSettings.ChannelId)),
        (typeof(Domain.Post), nameof(Domain.Post.ReplyToId)), (typeof(Domain.Post), nameof(Domain.Post.ThreadRootId)), (typeof(Domain.Post), nameof(Domain.Post.QuoteOfId)),
        (typeof(Domain.Post), nameof(Domain.Post.ScheduledCredentialId)),
        (typeof(Reaction), nameof(Reaction.PostId)), (typeof(Mention), nameof(Mention.PostId)), (typeof(PostTag), nameof(PostTag.PostId)), (typeof(PostReads), nameof(PostReads.PostId)), (typeof(DraftComment), nameof(DraftComment.PostId)), (typeof(PostLink), nameof(PostLink.PostId)),
        (typeof(ArticleRevision), nameof(ArticleRevision.PostId)), (typeof(MediaObject), nameof(MediaObject.PostId)), (typeof(MediaBlob), nameof(MediaBlob.MediaId)),
        (typeof(AuditEntry), nameof(AuditEntry.CredentialId)),
        (typeof(Notification), nameof(Notification.PostId)), (typeof(Notification), nameof(Notification.GroupId)),
        (typeof(ExportBlob), nameof(ExportBlob.ExportId)),
        (typeof(ChatAction), nameof(ChatAction.MessageId)), (typeof(ChatConversationMessage), nameof(ChatConversationMessage.ConversationId)),
        (typeof(Domain.Post), nameof(Domain.Post.SpaceId)), (typeof(Notification), nameof(Notification.SpaceId)), (typeof(SpaceMember), nameof(SpaceMember.SpaceId)),
        (ChannelPost, "ReceiverId"), (PushPost, "ReceiverId"),
    ];

    // Tables with no column of the kind, and why the purges need nothing from them.
    private static readonly Dictionary<Type, string> Unkeyed = new()
    {
        [typeof(PostTag)] = "a post's tags: deleted with the post (cascade)",
        [typeof(PostReads)] = "how often a post was read: deleted with the post (cascade)",
        [typeof(PostLink)] = "the page a post links to: deleted with the post (cascade); its picture is an image of the post",
        [typeof(MediaBlob)] = "an image's bytes: deleted with the image (cascade)",
        [typeof(DownloadUsage)] = "what was downloaded of a workspace's images in a month: deleted with the workspace, by its ID in Accounts",
        [typeof(PendingMediaDeletion)] = "orphaned object key only, retained until the bytes can be erased",
        [typeof(ExportBlob)] = "an export's file: deleted with the export (cascade)",
        [typeof(ChatConversationMessage)] = "a saved chat's messages: deleted with the conversation (cascade)",
        [ChannelPost] = "what a team's channel hasn't posted yet: deleted with the channel (cascade)",
        [PushDevice] = "where a person is told what happens: deleted with their account by AccountsWorker",
        [PushPost] = "what a device hasn't got yet: deleted with the device (cascade)",
        [typeof(RateCounter)] = "write quota windows; their keys name profiles and workspaces, and the cleanup job deletes old windows",
        [typeof(DeletedAccount)] = "the tombstone of a deleted subject: kept, so a token issued before the deletion is refused",
        [typeof(DeletedTeam)] = "the tombstone of a deleted team: kept, so a token issued before the deletion doesn't bring it back",
        [typeof(FeedCursor)] = "how far one of Accounts' lists was read",
        [typeof(Jagveer.Platform.Runtime.Profiles.Profile)] = "a copy of a profile in Accounts: it goes when Accounts deletes the profile",
        [typeof(ProfileRelation)] = "a copy of a follow or block in Accounts: it goes with either profile",
        [typeof(ApiKey)] = "a person's key for a workspace: the packages' worker deletes it with either",
        [typeof(UsageSettlement)] = "a charge by reservation ID only, kept until Accounts has confirmed it",
    };

    // The same for tables of the shared packages whose types only they can name.
    private static readonly Dictionary<string, string> UnkeyedByName = new()
    {
        ["WorkspaceAddress"] = "the addresses that a workspace had: the packages' worker deletes a person's after the purge",
        ["PlanEnd"] = "when a person's plan ends: the packages' worker deletes it after the purge",
    };

    // Rows these purges can't meet for that kind of target, so the seed can't hold them before the purge either.
    private static readonly HashSet<(Type, string)> NotForAccounts =
    [
        (typeof(Domain.Post), nameof(Domain.Post.AgentId)),                         // a person is never an agent
        (typeof(AgentCredential), nameof(AgentCredential.AgentId)), (typeof(AgentSettings), nameof(AgentSettings.AgentId)), (typeof(AgentFeed), nameof(AgentFeed.AgentId)),
        (typeof(AgentCredential), nameof(AgentCredential.WorkspaceId)), // agents belong to teams
        (typeof(Notification), nameof(Notification.WorkspaceId)),     // only a team's rows carry one
        (typeof(Export), nameof(Export.WorkspaceId)),                 // only a team export carries one
    ];

    private static readonly HashSet<(Type, string)> NotForTeams =
    [
        (typeof(ChatAction), nameof(ChatAction.ActorId)),             // people chat, never a team or an agent
        (typeof(DraftComment), nameof(DraftComment.AuthorId)),        // and only they comment on drafts
        (typeof(ChatConversation), nameof(ChatConversation.ProfileId)),
        (typeof(Export), nameof(Export.RequestedById)),               // and exports' requesters
        (typeof(AgentSettings), nameof(AgentSettings.ResponsibleId)), // and whoever looks after an agent
        (typeof(Domain.Post), nameof(Domain.Post.ApprovedById)),
    ];

    // A workspace's ID here is a Guid, a profile's is Accounts' string.
    private static bool IsId(IReadOnlyProperty property) =>
        (Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) == typeof(Guid) || property.ClrType == typeof(List<Guid>) ||
        property.ClrType == typeof(string) && property.Name.EndsWith("Id", StringComparison.Ordinal);

    [Fact]
    public void TheModelIsClassified()
    {
        using var context = new CaxadiaDbContext(new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql("Host=unused").Options);
        var problems = new List<string>();
        var entities = context.Model.GetEntityTypes().ToList();
        foreach (var entity in entities)
        {
            var type = entity.ClrType;
            var unkeyed = Unkeyed.ContainsKey(type) || UnkeyedByName.ContainsKey(type.Name);
            if (!unkeyed && Columns.All(c => c.Entity != type))
                problems.Add($"{type.Name}: a new table. List its profile and workspace columns in Columns, or the table in Unkeyed.");
            foreach (var property in entity.GetProperties().Where(IsId))
            {
                if (unkeyed && property.ClrType == typeof(string)) continue;
                if (property.Name == "Id" && type != typeof(Author) && type != typeof(Workspace)) continue;
                if (!Others.Contains((type, property.Name)) && Columns.All(c => (c.Entity, c.Property) != (type, property.Name)))
                    problems.Add($"{type.Name}.{property.Name}: a new id column. Classify it in Columns (and make the purges cover it) or in Others.");
            }
        }
        foreach (var (type, property) in Columns.Select(c => (c.Entity, c.Property)).Concat(Others))
            if (entities.SingleOrDefault(e => e.ClrType == type)?.FindProperty(property) is null)
                problems.Add($"{type.Name}.{property}: listed here but not in the model any more.");
        // Keep the billing queue free of identity and content, even when the profile itself has been erased.
        var settlement = entities.Single(e => e.ClrType == typeof(UsageSettlement));
        Assert.Equal(["DueAt", "Quantity", "ReservationId"], settlement.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
        var deletions = entities.Single(e => e.ClrType == typeof(PendingMediaDeletion));
        Assert.Equal(["QueuedAt", "StorageKey"], deletions.GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
        // The tables said to go with their parent do, through their foreign key.
        foreach (var child in new[] { typeof(PostTag), typeof(PostLink), typeof(MediaBlob), typeof(ExportBlob), typeof(ChatConversationMessage), ChannelPost, PushPost })
            if (entities.Single(e => e.ClrType == child).GetForeignKeys().Any(fk => fk.DeleteBehavior != DeleteBehavior.Cascade))
                problems.Add($"{child.Name}: no longer deleted with its parent.");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    // How many rows of each column hold one of these ids, by Entity.Property.
    private async Task<Dictionary<string, long>> References(Func<Column, bool> which, string[] profiles, Guid[] workspaces)
    {
        var counts = new Dictionary<string, long>();
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        foreach (var column in Columns.Where(which))
        {
            var entity = db.Model.FindEntityType(column.Entity)!;
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            var name = entity.FindProperty(column.Property)!.GetColumnName(table)!;
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM \"{table.Name}\" WHERE \"{name}\" = ANY(@ids)", c);
            command.Parameters.AddWithValue("ids", column.Ref == Ref.Profile ? (object)profiles : workspaces);
            counts[$"{column.Entity.Name}.{column.Property}"] = (long)(await command.ExecuteScalarAsync())!;
        }
        return counts;
    }

    private async Task<bool> Purge(Func<LifecyclePurge, Task<bool>> purge)
    {
        var done = await purge(social.Service<LifecyclePurge>());
        db.ChangeTracker.Clear();
        return done;
    }

    private static Domain.Post Scheduled(string authorId, string actorId, Guid workspaceId) => new()
    {
        AuthorId = authorId, ActorId = actorId, WorkspaceId = workspaceId, Kind = "article", Title = "Later", Body = "Soon", Status = "draft",
        PublishAt = DateTimeOffset.UtcNow.AddDays(1), ScheduledById = actorId,
    };

    // alice is erased first, then the research team (carol's, with alice as a Member and its agent). Before each purge every
    // erased column holds at least one row pointing at it (apart from those it can't meet, NotForAccounts and NotForTeams);
    // after it, none.
    [PostgresFact]
    public async Task ThePurgesLeaveNoRowPointingAtWhatTheyErased()
    {
        var (alice, bob, carol, dave, eve) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"), await Person("eve"));
        var t = await Research(carol, alice, bob);
        var (a, team, agent) = (alice.Require(), t.ProfileId, t.AgentProfile.Id);
        var personal = (await db.Authors.AsNoTracking().SingleAsync(p => p.Id == a)).WorkspaceId;
        var teamWorkspace = t.Workspace.Id;
        var now = DateTimeOffset.UtcNow;

        // alice: her posts (one hidden), a team post with her image, follows and mutes both ways, a reaction, a mention, an upload, an export, and her own rows of every per-person feature.
        var own = await Post(alice, "Alice's post");
        var bobPost = await Post(bob, "Bob's post @alice @research @research-bot");
        await social.React(alice, bobPost.Id, "like", true);
        await Follow(alice, bob.Require());
        await Follow(bob, a);
        await social.Mute(alice, bob.Require());
        await social.Mute(bob, a);
        db.Subscriptions.AddRange(new() { SubscriberId = a, AuthorId = bob.Require() }, new() { SubscriberId = bob.Require(), AuthorId = a });
        await Hide(own.Id);
        var image = await Upload(alice, "Team chart");
        await PostWithImage(alice, team, "Alice for the team", image.Id);
        await Upload(alice, "Loose");
        await social.Send(new RequestAccountExportCommand(alice));
        Assert.True(await Run<ExportJob>());
        var draft = Scheduled(team, a, teamWorkspace);
        db.Posts.Add(draft);
        db.DraftComments.AddRange(new() { PostId = draft.Id, AuthorId = a, Body = "Ready?" }, new() { PostId = draft.Id, AuthorId = carol.Require(), Body = "Yes" });
        db.NotificationPreferences.Add(new NotificationPreference { ProfileId = a, Kind = "like", Audience = "off" });
        db.MutedWords.Add(new MutedWord { ProfileId = a, Value = "spoilers", CreatedAt = now });
        db.ChatActions.Add(new ChatAction { ActorId = a, WorkspaceId = personal, Name = "create_post", ExpiresAt = now.AddMinutes(5) });
        var aliceChat = new ChatConversation { ProfileId = a, WorkspaceId = personal, Title = "Alice's chat", MessageCount = 1 };
        db.ChatConversations.Add(aliceChat);
        db.ChatConversationMessages.Add(new ChatConversationMessage { ConversationId = aliceChat.Id, Sequence = 1, Role = "user", Content = "Hello" });
        db.ChatConversations.Add(new ChatConversation { ProfileId = a, WorkspaceId = teamWorkspace, Title = "Alice's chat in the team" });
        var orphan = $"media/{Guid.NewGuid():N}";
        db.PendingMediaDeletions.Add(new PendingMediaDeletion { StorageKey = orphan });
        db.Set<UsageSettlement>().Add(new() { ReservationId = "waiting", Quantity = 123, DueAt = now.AddDays(1) });

        // A Space of hers that bob moderates too, one of the team's in which only its agent is, with a post by bob in each.
        foreach (var (owner, member, role) in new[] { (personal, a, SpaceRoles.Moderator), (teamWorkspace, agent, SpaceRoles.Member) })
        {
            var space = new Space { Slug = member == a ? "garden" : "lab", Name = "A Space", WorkspaceId = owner, InviteCode = "code" };
            db.Spaces.Add(space);
            db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, AuthorId = member, Role = role });
            if (member == a) db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, AuthorId = bob.Require(), Role = SpaceRoles.Moderator });
            db.Posts.Add(new Domain.Post { AuthorId = bob.Require(), ActorId = bob.Require(), WorkspaceId = await PersonalWorkspace(bob), SpaceId = space.Id, Body = "In a Space", PublishedAt = now });
        }

        // The team: its posts (one by its agent, as the team), the agent's own post and article, an image, a
        // follower, who also mutes it, a follow, a mute and a reaction by its agent, mentions, a hidden post, a team export, a
        // scheduled draft, a chat action, and its profiles' own rows.
        await social.Send(new ChangeAgentCommand(carol, t.Slug, agent, new(ResponsibleId: a)));
        var teamPost = await Post(carol, team, "The team's post");
        await Post(t.Agent, team, "The agent, as the team");
        await Post(t.Agent, agent, "The agent's own post");
        await Article(t.Agent, agent, "The agent's article", "Body");
        await PostWithImage(t.Agent, agent, "The agent's chart", (await Upload(t.Agent, "Agent chart")).Id);
        await Follow(eve, team);
        await social.Mute(eve, team);
        db.Subscriptions.AddRange(new() { SubscriberId = eve.Require(), AuthorId = team }, new() { SubscriberId = eve.Require(), AuthorId = agent });
        await social.Mute(t.Agent, bob.Require());
        await Follow(t.Agent, bob.Require());
        await social.React(t.Agent, bobPost.Id, "like", true);
        await Hide(teamPost.Id);
        await social.Send(new RequestTeamExportCommand(carol, t.Slug));
        Assert.True(await Run<ExportJob>());
        db.Posts.Add(Scheduled(team, agent, teamWorkspace));
        db.ChatActions.Add(new ChatAction { ActorId = carol.Require(), WorkspaceId = teamWorkspace, Name = "create_post", ExpiresAt = now.AddMinutes(5) });
        var carolChat = new ChatConversation { ProfileId = carol.Require(), WorkspaceId = teamWorkspace, Title = "Carol's chat in the team", MessageCount = 1 };
        db.ChatConversations.Add(carolChat);
        db.ChatConversationMessages.Add(new ChatConversationMessage { ConversationId = carolChat.Id, Sequence = 1, Role = "user", Content = "Hello" });
        db.NotificationPreferences.Add(new NotificationPreference { ProfileId = agent, Kind = "like", Audience = "off" });
        db.MutedWords.Add(new MutedWord { ProfileId = agent, Value = "spoilers", CreatedAt = now });
        db.Set<Channel>().AddRange(new() { OwnerId = teamWorkspace }, new() { OwnerId = (await db.AgentSettings.AsNoTracking().SingleAsync(s => s.AgentId == agent)).ChannelId });
        db.AgentFeeds.Add(new AgentFeed { AgentId = agent, Url = "https://harbour.example/feed" });
        foreach (var workspace in new[] { personal, teamWorkspace, await PersonalWorkspace(bob) })
            db.Downloads.Add(new() { WorkspaceId = (await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspace)).ProfileId, Month = new(2026, 12, 1), Bytes = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // The account.
        bool ForAccount(Column c) => c.Account == Erased;
        var before = await References(ForAccount, [a], [personal]);
        Assert.Empty(before.Where(r => r.Value == 0 && !NotForAccounts.Any(n => $"{n.Item1.Name}.{n.Item2}" == r.Key)).Select(r => r.Key));
        Assert.True(await Purge(p => p.Account(a, personal, default)));
        Assert.Empty((await References(ForAccount, [a], [personal])).Where(r => r.Value > 0).Select(r => $"{r.Key}: {r.Value}"));
        // What stays the team's: the post she wrote for it, and its log of who did it.
        var kept = await References(c => c.Account != Erased, [a], []);
        Assert.True(kept["Post.ActorId"] > 0 && kept["AuditEntry.ActorId"] > 0);
        // Her Space is bob's now, with what he wrote there.
        Assert.Equal(await PersonalWorkspace(bob), (await db.Spaces.SingleAsync(s => s.Slug == "garden")).WorkspaceId);

        // The team.
        bool ForTeam(Column c) => c.Team == Erased;
        before = await References(ForTeam, [team, agent], [teamWorkspace]);
        Assert.Empty(before.Where(r => r.Value == 0 && !NotForTeams.Any(n => $"{n.Item1.Name}.{n.Item2}" == r.Key)).Select(r => r.Key));
        Assert.True(await Purge(p => p.Team(team, teamWorkspace, default)));
        Assert.Empty((await References(ForTeam, [team, agent], [teamWorkspace])).Where(r => r.Value > 0).Select(r => $"{r.Key}: {r.Value}"));
        Assert.False(await db.Set<Channel>().AnyAsync());
        Assert.Equal(await PersonalWorkspace(bob), (await db.Workspaces.SingleAsync(w => w.ProfileId == db.Downloads.Single().WorkspaceId)).Id);
        // Nobody moderates the team's Space but the team, so it went with what was written there.
        Assert.Equal(["garden"], await db.Posts.Where(p => p.SpaceId != null).Join(db.Spaces, p => p.SpaceId, s => s.Id, (_, s) => s.Slug).ToListAsync());
        // Saved chats went with their conversations' owner or workspace, messages included.
        Assert.False(await db.ChatConversationMessages.AnyAsync());
        // Neither purge loses a charge that Accounts hasn't confirmed.
        Assert.Equal(123, (await db.Set<UsageSettlement>().SingleAsync()).Quantity);
        // An orphaned object is already inaccessible. Neither purge loses the last key needed to erase its bytes.
        Assert.True(await db.PendingMediaDeletions.AnyAsync(d => d.StorageKey == orphan));
        // Everyone else stays, with their own content.
        Assert.Equal(4, await db.Authors.CountAsync(p => p.Kind == "person"));
        Assert.True(await db.Posts.AnyAsync(p => p.Id == bobPost.Id));
    }
}
