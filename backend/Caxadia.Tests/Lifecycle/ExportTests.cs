using Caxadia.Application;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Lifecycle;

// Account and team exports: what each holds, who may ask and download, and expiry. The leak rule: an
// export never holds anything its requester couldn't read, team-only content only in a team export made by an Owner, and
// never credentials or anyone else's private data.
public sealed class ExportTests : LifecycleTest
{
    [PostgresFact]
    public async Task AnAccountExportHoldsThePersonsOwnDataAndNothingElse()
    {
        var (alice, bob, mallory) = (await Person("alice"), await Person("bob"), await Person("mallory"));
        var (carol, dave) = (await Person("carol"), await Person("dave"));
        // carol's team, with alice as a publishing member and a credentialed agent.
        var t = await Research(carol, alice, dave);
        var teamImage = await Upload(alice, "Team chart");
        var teamPost = await PostWithImage(alice, t.ProfileId, "TEAM-ONLY research notes", teamImage.Id, "team");
        var teamDraft = await Article(alice, t.ProfileId, "Team draft", "TEAM DRAFT body", "draft", "team");

        // alice's own content: a post with an image, a draft article saved twice, a hidden post, a deleted post and
        // an unattached upload.
        var image = await Upload(alice, "A cat");
        var post = await PostWithImage(alice, alice.Require(), "Alice with a cat @bob", image.Id);
        var draft = await Article(alice, alice.Require(), "Draft title", "First body", "draft");
        await social.EditPost(alice, draft.Id, new UpdatePost("Second body", "Draft title"));
        var hidden = await Post(alice, "Alice hidden post");
        await Hide(hidden.Id);
        var deleted = await Post(alice, "DELETED alice post");
        await social.Send(new DeletePostCommand(alice, deleted.Id));
        var loose = await Upload(alice, "Not attached yet");

        // Her reactions and relationships; bob's and mallory's own private data.
        var bobPost = await Post(bob, "Bob post");
        await social.React(alice, bobPost.Id, "like", true);
        await social.React(alice, bobPost.Id, "bookmark", true);
        await social.React(alice, teamPost.Id, "bookmark", true);
        await Follow(alice, bob.Require());
        await social.Mute(alice, mallory.Require());
        db.Subscriptions.Add(new() { SubscriberId = alice.Require(), AuthorId = mallory.Require() });
        await social.React(bob, post.Id, "bookmark", true);
        await social.Relate(bob, dave.Require(), "block", true);
        await social.React(bob, post.Id, "like", true);
        // A team-only post of a team she then leaves: her bookmark of it stays out.
        var other = await social.CreateWorkspace(carol, new("Other", "other"));
        await social.Join(other, alice, "Member");
        var otherPost = await Post(carol, other.ExternalId, "OTHER TEAM secret", "team");
        await social.React(alice, otherPost.Id, "bookmark", true);
        await social.Leave(other, alice);
        var token = (await social.CreateCredential(carol, t.Slug, t.AgentProfile.Id, new("Spare", ["read"]))).Token;
        // Her saved chats: one in her Personal workspace, one in the team she left (it stays out); bob's are his.
        var chat = new ChatConversation { ProfileId = alice.Require(), WorkspaceId = (await social.Me(alice)).Workspaces.Single(w => w.Kind == "Personal").Id, Title = "Plan a post", MessageCount = 2 };
        db.ChatConversations.AddRange(chat,
            new ChatConversation { ProfileId = alice.Require(), WorkspaceId = other.Id, Title = "OTHER TEAM chat" },
            new ChatConversation { ProfileId = bob.Require(), WorkspaceId = (await social.Me(bob)).Workspaces.Single(w => w.Kind == "Personal").Id, Title = "BOB CHAT" });
        db.ChatConversationMessages.AddRange(
            new ChatConversationMessage { ConversationId = chat.Id, Sequence = 1, Role = "user", Content = "Plan a post" },
            new ChatConversationMessage
            {
                ConversationId = chat.Id, Sequence = 2, Role = "assistant", Content = "Review the proposed actions below.", Model = "test-model",
                ActionsJson = $$"""[{"id":"{{Guid.NewGuid()}}","name":"create_post","arguments":{"body":"Planned"},"summary":"Publish as Alice.","expiresAt":"2026-12-19T00:05:00+00:00","state":"done"}]""",
            });
        await db.SaveChangesAsync();

        var export = await social.Send(new RequestAccountExportCommand(alice));
        Assert.Equal(("account", "pending", null), (export.Kind, export.State, export.DownloadUrl));
        using var zip = await Exported(alice, export);

        var posts = Json(zip, "posts.json");
        Assert.Equal(new HashSet<Guid> { post.Id, draft.Id, hidden.Id }, Ids(posts));
        var article = posts.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == draft.Id);
        Assert.Equal(("draft", "Second body"), (article.GetProperty("status").GetString(), article.GetProperty("body").GetString()));
        Assert.Equal(["First body", "Second body"], article.GetProperty("revisions").EnumerateArray().Select(r => r.GetProperty("body").GetString()));
        Assert.True(posts.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == hidden.Id).GetProperty("hidden").GetBoolean());
        var attached = posts.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == post.Id).GetProperty("media").EnumerateArray().Single();
        Assert.Equal(("A cat", $"media/{image.Id:N}.png"), (attached.GetProperty("altText").GetString(), attached.GetProperty("file").GetString()));
        Assert.Equal(await db.MediaBlobs.Where(b => b.MediaId == image.Id).Select(b => b.Bytes).SingleAsync(), Bytes(zip, $"media/{image.Id:N}.png"));

        var profile = Json(zip, "profile.json");
        Assert.Equal("alice", profile.GetProperty("handle").GetString());
        Assert.NotNull(zip.GetEntry($"media/{loose.Id:N}.png"));
        // The team's image is the team's, even though she uploaded it.
        Assert.Null(zip.GetEntry($"media/{teamImage.Id:N}.png"));
        Assert.Equal(2, zip.Entries.Count(e => e.FullName.StartsWith("media/")));

        Assert.Equal(new[] { ("like", bobPost.Id), ("bookmark", bobPost.Id), ("bookmark", teamPost.Id) }.ToHashSet(),
            Json(zip, "reactions.json").EnumerateArray().Select(r => (r.GetProperty("kind").GetString()!, r.GetProperty("postId").GetGuid())).ToHashSet());
        Assert.Equal(["mallory"], Json(zip, "mutes.json").EnumerateArray().Select(m => m.GetProperty("handle").GetString()));
        Assert.Equal(["mallory"], Json(zip, "subscriptions.json").EnumerateArray().Select(s => s.GetProperty("handle").GetString()));
        var notifications = Json(zip, "notifications.json").EnumerateArray().ToList();
        Assert.Contains(notifications, n => n.GetProperty("kind").GetString() == "like" && n.GetProperty("actorHandle").GetString() == "bob");
        Assert.Equal(new[] { ("Personal", "alice", "Owner"), ("Team", "research", "Member") }.ToHashSet(),
            Json(zip, "memberships.json").EnumerateArray().Select(m => (m.GetProperty("kind").GetString()!, m.GetProperty("slug").GetString()!, m.GetProperty("role").GetString()!)).ToHashSet());

        var saved = Assert.Single(Json(zip, "chats.json").EnumerateArray());
        Assert.Equal(("Plan a post", chat.Id), (saved.GetProperty("title").GetString(), saved.GetProperty("id").GetGuid()));
        var messages = saved.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(["user", "assistant"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal(("done", "Planned"), (messages[1].GetProperty("actions")[0].GetProperty("state").GetString(),
            messages[1].GetProperty("actions")[0].GetProperty("arguments").GetProperty("body").GetString()));

        var text = AllText(zip);
        foreach (var never in new[] { "BOB CHAT", "TEAM-ONLY", "TEAM DRAFT", "OTHER TEAM", "DELETED", otherPost.Id.ToString(), teamDraft.Id.ToString(), token, Hashing(token), "tokenHash", dave.Require().ToString() })
            Assert.DoesNotContain(never, text, StringComparison.OrdinalIgnoreCase);

        // Ready, announced to her alone, listed with its download link.
        var listed = (await social.Send(new ListMyExportsQuery(alice))).Single();
        Assert.Equal(("ready", $"/api/me/exports/{export.Id}/download"), (listed.State, listed.DownloadUrl));
        Assert.Single(await db.Notifications.Where(n => n.Kind == "export_ready").ToListAsync(), n => n.RecipientId == alice.Require() && n.WorkspaceId == null);
        Assert.Contains(await social.Notifications(alice), n => n.Kind == "export_ready" && n.Actor.Handle == "alice");
        Assert.Empty(await social.Send(new ListMyExportsQuery(bob)));
    }

    [PostgresFact]
    public async Task ATeamExportIsAnOwnersAndHoldsTheTeamsContentButNoCredentials()
    {
        var (owner, member, viewer, outsider) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("outsider"));
        var t = await Research(owner, member, viewer);
        var image = await Upload(member, "Chart");
        var teamPost = await PostWithImage(member, t.ProfileId, "Team-only findings", image.Id, "team");
        var teamDraft = await Article(member, t.ProfileId, "Team draft", "Team draft body", "draft", "team");
        var agentPost = await Post(t.Agent, t.AgentProfile.Id, "Agent team-only note", "team");
        var agentDraft = await Article(t.Agent, t.AgentProfile.Id, "Agent draft", "Agent draft body", "draft", "team");
        var memberOwn = await Post(member, "Member's own post");
        var issued = await social.CreateCredential(owner, t.Slug, t.AgentProfile.Id, new("Deploy", ["read", "post"]));
        await social.Send(new AddDraftCommentCommand(member, teamDraft.Id, "Ready?"));
        await social.Send(new AddDraftCommentCommand(owner, teamDraft.Id, "Nearly"));

        foreach (var (actor, status) in new[] { (t.Member, 403), (t.Viewer, 403), (t.Agent, 403), (outsider, 404), (Actor.Anonymous, 401) })
            Assert.Equal(status, await Status(() => social.Send(new RequestTeamExportCommand(actor, t.Slug))));
        Assert.Equal(400, await Status(() => social.Send(new RequestTeamExportCommand(owner, "owner"))));

        var export = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        Assert.Equal(("team", t.Workspace.Id, "research"), (export.Kind, export.WorkspaceId, export.WorkspaceSlug));
        using var zip = await Exported(owner, export);

        Assert.Equal("research", Json(zip, "team.json").GetProperty("handle").GetString());
        var agent = Json(zip, "agents.json").EnumerateArray().Single();
        Assert.Equal(("research-bot", "Member"), (agent.GetProperty("handle").GetString(), agent.GetProperty("role").GetString()));
        var posts = Json(zip, "posts.json");
        Assert.Equal(new HashSet<Guid> { teamPost.Id, teamDraft.Id, agentPost.Id, agentDraft.Id }, Ids(posts));
        Assert.Equal("research-bot", posts.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == agentPost.Id).GetProperty("author").GetString());
        Assert.NotNull(zip.GetEntry($"media/{image.Id:N}.png"));
        Assert.Equal(new[] { ("owner", "Owner"), ("member", "Member"), ("viewer", "Viewer"), ("research-bot", "Member") }.ToHashSet(),
            Json(zip, "members.json").EnumerateArray().Select(m => (m.GetProperty("handle").GetString()!, m.GetProperty("role").GetString()!)).ToHashSet());
        Assert.Contains(Json(zip, "audit.json").EnumerateArray(), a => a.GetProperty("action").GetString() == "credential.create");
        Assert.Equal([(teamDraft.Id, member.ProfileId, "Ready?"), (teamDraft.Id, owner.ProfileId, "Nearly")],
            Json(zip, "comments.json").EnumerateArray().Select(c => (c.GetProperty("postId").GetGuid(), c.GetProperty("actorId").GetString(), c.GetProperty("body").GetString())));
        using (var own = await Exported(member, await social.Send(new RequestAccountExportCommand(member))))
            Assert.Equal("Ready?", Assert.Single(Json(own, "comments.json").EnumerateArray()).GetProperty("body").GetString());
        var text = AllText(zip);
        foreach (var never in new[] { issued.Token, Hashing(issued.Token), "tokenHash", "scopes", "Member's own post", memberOwn.Id.ToString() })
            Assert.DoesNotContain(never, text, StringComparison.OrdinalIgnoreCase);

        // Only the Owner who asked downloads it, and only while still an Owner.
        Assert.Equal(404, await Status(() => social.Send(new DownloadExportQuery(member, export.Id))));
        Assert.Equal("account", Assert.Single(await social.Send(new ListMyExportsQuery(member))).Kind);
        Assert.Contains(await social.Notifications(owner), n => n.Kind == "export_ready" && n.WorkspaceId == t.Workspace.Id);
        await social.Join(t.Workspace, outsider, "Owner");
        await social.Join(t.Workspace, owner, "Admin");
        Assert.Equal(404, await Status(() => social.Send(new DownloadExportQuery(owner, export.Id))));
        Assert.Null((await social.Send(new ListMyExportsQuery(owner))).Single().DownloadUrl);
    }

    [PostgresFact]
    public async Task ImagesThatNoLongerFitAreNamedInsteadOfFailingTheExport()
    {
        var alice = await Person("alice");
        var (small, large) = (await Upload(alice, "A cat"), await Upload(alice, "A mountain"));
        await db.MediaObjects.Where(m => m.Id == large.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.ByteLength, ExportBuilder.MaxBytes));

        using var zip = await Exported(alice, await social.Send(new RequestAccountExportCommand(alice)));

        Assert.Equal(new[] { $"media/{small.Id:N}.png", "media/left-out.txt" }, zip.Entries.Select(e => e.FullName).Where(name => name.StartsWith("media/")));
        Assert.Equal($"media/{large.Id:N}.png\n", System.Text.Encoding.UTF8.GetString(Bytes(zip, "media/left-out.txt")));
    }

    [PostgresFact]
    public async Task OnePendingExportAtATimeForPeopleHiddenOnesIncluded()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var t = await Research(owner, member, viewer);
        var first = await social.Send(new RequestAccountExportCommand(owner));
        Assert.Equal(409, await Status(() => social.Send(new RequestAccountExportCommand(owner))));
        Assert.Equal(409, await Status(() => social.Send(new RequestTeamExportCommand(owner, t.Slug))));
        Assert.Equal(409, await Status(() => social.Send(new DownloadExportQuery(owner, first.Id))));
        Assert.Equal(403, await Status(() => social.Send(new RequestAccountExportCommand(t.Agent))));
        Assert.Equal(403, await Status(() => social.Send(new ListMyExportsQuery(t.Agent))));
        Assert.Equal(401, await Status(() => social.Send(new RequestAccountExportCommand(Actor.Anonymous))));
        Assert.True(await Run<ExportJob>());
        var team = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        Assert.True(await Run<ExportJob>());
        Assert.NotNull((await social.Send(new ListMyExportsQuery(owner))).Single(e => e.Id == team.Id).DownloadUrl);

        // A moderator hid the team and the person: both still get what is theirs.
        await Suspend(t.ProfileId);
        await Suspend(member.Require());
        Assert.NotNull((await social.Send(new ListMyExportsQuery(owner))).Single(e => e.Id == team.Id).DownloadUrl);
        Assert.Equal("pending", (await social.Send(new RequestTeamExportCommand(owner, t.Slug))).State);
        Assert.Equal("pending", (await social.Send(new RequestAccountExportCommand(member))).State);
    }

    [PostgresFact]
    public async Task ATeamExportFailsWhenItsRequesterIsNoLongerAnOwnerAndCanBeAskedAgain()
    {
        var (owner, member, viewer, other) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("other"));
        var t = await Research(owner, member, viewer);
        await social.Join(t.Workspace, other, "Owner");
        var export = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        await social.Join(t.Workspace, owner, "Admin");
        Assert.True(await Run<ExportJob>());
        var failed = await db.Exports.AsNoTracking().SingleAsync(e => e.Id == export.Id);
        Assert.Equal(("failed", null, null), (failed.State, failed.ByteLength, failed.ReadyAt));
        Assert.False(await db.ExportBlobs.AnyAsync());
        Assert.False(await db.Notifications.AnyAsync(n => n.Kind == "export_ready"));
        // No longer an Owner, so the team export isn't theirs to see: 404 before its state.
        Assert.Equal(404, await Status(() => social.Send(new DownloadExportQuery(owner, export.Id))));
        Assert.Equal("failed", (await social.Send(new ListMyExportsQuery(owner))).Single().State);
        Assert.Equal("pending", (await social.Send(new RequestAccountExportCommand(owner))).State);
    }

    [PostgresFact]
    public async Task ARefusedExportDoesNotLoseTheNextExportInTheSameBatch()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var team = await Research(owner, member, viewer);
        var first = await social.Send(new RequestTeamExportCommand(owner, team.Slug));
        await social.Join(team.Workspace, owner, "Admin");
        var second = await social.Send(new RequestAccountExportCommand(member));
        await db.Exports.Where(e => e.Id == first.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, second.CreatedAt.AddMinutes(-1)));

        using var zip = await Exported(member, second);
        Assert.Equal("failed", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == first.Id)).State);
        Assert.Equal("member", Json(zip, "profile.json").GetProperty("handle").GetString());
        Assert.True(await Run<ExportJob>());
        Assert.Single(await db.Notifications.Where(n => n.Kind == "export_ready").ToListAsync());
        Assert.Equal("ready", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == second.Id)).State);
    }

    [PostgresFact]
    public async Task ExportsExpireAfterExportDaysAndZeroKeepsThem()
    {
        var alice = await Person("alice");
        var export = await social.Send(new RequestAccountExportCommand(alice));
        using (await Exported(alice, export)) { }
        var ready = await db.Exports.AsNoTracking().SingleAsync(e => e.Id == export.Id);
        Assert.Equal(ready.ReadyAt!.Value.AddDays(7), ready.ExpiresAt);

        await db.Exports.Where(e => e.Id == export.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(410, await Status(() => social.Send(new DownloadExportQuery(alice, export.Id))));
        Assert.True(await Run<ExportJob>());
        Assert.Equal("expired", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == export.Id)).State);
        Assert.False(await db.ExportBlobs.AnyAsync());
        Assert.Equal(410, await Status(() => social.Send(new DownloadExportQuery(alice, export.Id))));
        Assert.Null((await social.Send(new ListMyExportsQuery(alice))).Single().DownloadUrl);

        var kept = await social.Send(new RequestAccountExportCommand(alice));
        using (await Exported(alice, kept, ("Retention:ExportDays", "0"))) { }
        Assert.Null((await db.Exports.AsNoTracking().SingleAsync(e => e.Id == kept.Id)).ExpiresAt);
        Assert.True(await Run<ExportJob>(("Retention:ExportDays", "0")));
        Assert.Equal("ready", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == kept.Id)).State);
    }

    private static string Hashing(string token) => Application.Common.Hashing.Sha256(token);

    // B-02: a file larger than one part is stored and read back part by part, in the database and in an object store.
    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALargeExportIsKeptAndReadInParts(bool inObjects)
    {
        var alice = await Person("alice");
        var objects = new MemoryObjectStore();
        using var handlers = new SocialHandlers(db, accounts, configuration: Settings(inObjects ? [("Storage:Provider", "s3"), ("Storage:S3:Bucket", "files")] : []), objects: inObjects ? objects : null);
        var requested = await handlers.Send(new RequestAccountExportCommand(alice));
        var export = await db.Exports.SingleAsync(e => e.Id == requested.Id);
        var store = handlers.Service<ExportStore>();
        var content = new byte[2 * ExportFile.PartBytes + 12_345];
        new Random(7).NextBytes(content);
        await using (var file = store.Create(export))
        {
            foreach (var chunk in content.Chunk(3_000_000))
            {
                await file.WriteAsync(chunk);
                await file.StoreFullPartsAsync(default);
            }
            await file.FinishAsync(default);
            store.Record(export, file);
        }
        await db.SaveChangesAsync();
        Assert.Equal((content.LongLength, 3), (export.ByteLength!.Value, export.Parts!.Value));
        Assert.Equal(inObjects ? 0 : 3, await db.ExportBlobs.CountAsync());
        Assert.Equal(inObjects ? new[] { 0, 1, 2 }.Select(part => $"exports/{export.Id:N}/{part:D5}") : [], objects.Keys);

        using var copy = new MemoryStream();
        await using (var read = await store.OpenReadAsync(export, default)) await read.CopyToAsync(copy);
        Assert.True(content.AsSpan().SequenceEqual(copy.ToArray()));
        Assert.True(await store.TryEraseAsync(export, default));
        Assert.Empty(objects.Keys);
        Assert.False(await db.ExportBlobs.AnyAsync());
    }

    // B-02: a build that takes the process down is not tried forever.
    [PostgresFact]
    public async Task AnExportWhoseBuildKeepsBeingInterruptedFails()
    {
        var alice = await Person("alice");
        var export = await social.Send(new RequestAccountExportCommand(alice));
        // What ExportJob.MaxAttempts interrupted runs leave behind.
        await db.Exports.ExecuteUpdateAsync(s => s.SetProperty(e => e.Attempts, ExportJob.MaxAttempts));
        Assert.True(await Run<ExportJob>());
        Assert.Equal("failed", (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == export.Id)).State);
        var again = await social.Send(new RequestAccountExportCommand(alice));
        using var zip = await Exported(alice, again);
        Assert.Equal(1, (await db.Exports.AsNoTracking().SingleAsync(e => e.Id == again.Id)).Attempts);
    }
}
