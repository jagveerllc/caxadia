using Caxadia.Application;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Lifecycle;

// The purge of a deleted account or team, on real PostgreSQL with the database storage provider (S3 in
// S3PurgeTests): every row about the person or team goes, children before parents, and what belongs to others stays.
public sealed class PurgeTests : LifecycleTest
{
    private sealed record World(Actor Alice, Actor Bob, Actor Carol, Actor Eve, Team Team, PostDto Post, PostDto Article, PostDto Hidden,
        MediaDto PostImage, MediaDto Loose, MediaDto TeamImage, PostDto TeamPost, PostDto BobPost, PostDto BobReply, PostDto BobQuote,
        PostDto BobMention, Guid ExportId);

    // alice is about to be erased. She is an Admin of carol's team, posts there as the team with her own image; bob reacts to,
    // replies to, quotes, mentions, mutes and follows her; she does the same to bob, exports, and has an API key and a chat action.
    private async Task<World> Seed()
    {
        var (alice, bob, carol, dave, eve) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"), await Person("eve"));
        var t = await Research(carol, alice, dave);
        await social.Join(t.Workspace, alice, "Admin");
        var teamImage = await Upload(alice, "Team chart");
        var teamPost = await PostWithImage(alice, t.ProfileId, "Alice for the team", teamImage.Id, "team");
        await social.Join(t.Workspace, eve, "Member");

        var postImage = await Upload(alice, "A cat");
        var post = await PostWithImage(alice, alice.Require(), "Alice and her cat @bob", postImage.Id);
        var article = await Article(alice, alice.Require(), "Alice's article", "First");
        await social.EditPost(alice, article.Id, new UpdatePost("Second", "Alice's article"));
        var loose = await Upload(alice, "Loose");
        var hidden = await Post(alice, "Alice's hidden post");
        await Hide(hidden.Id);

        var bobPost = await Post(bob, "Bob's post");
        await social.React(alice, bobPost.Id, "like", true);
        await social.React(alice, bobPost.Id, "bookmark", true);
        await Follow(alice, bob.Require());
        await social.Mute(alice, bob.Require());
        await social.Mute(bob, alice.Require());
        await social.React(bob, post.Id, "like", true);
        await social.React(bob, post.Id, "bookmark", true);
        await Follow(bob, alice.Require());
        var reply = await Post(bob, bob.Require(), "Bob replies", replyToId: post.Id);
        var quote = await Post(bob, "Bob quotes alice", post.Id);
        var mention = await Post(bob, "Hello @alice");

        var export = await social.Send(new RequestAccountExportCommand(alice));
        Assert.True(await Run<ExportJob>());
        db.ChatActions.Add(new ChatAction { ActorId = alice.Require(), WorkspaceId = (await db.Authors.SingleAsync(p => p.Id == alice.Require())).WorkspaceId, Name = "create_post", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new(alice, bob, carol, eve, t, post, article, hidden, postImage, loose, teamImage, teamPost, bobPost, reply, quote, mention, export.Id);
    }

    [PostgresFact]
    public async Task ThePurgeErasesEverythingOfTheAccountAndKeepsWhatIsOthers()
    {
        var w = await Seed();
        var alice = w.Alice.Require();
        var workspaceId = (await db.Authors.AsNoTracking().SingleAsync(p => p.Id == alice)).WorkspaceId;
        var ownPosts = new[] { w.Post.Id, w.Article.Id, w.Hidden.Id };
        var ownMedia = await db.MediaObjects.Where(m => m.UploaderId == alice && m.PostId != w.TeamPost.Id).Select(m => m.Id).ToListAsync();
        Assert.Equal(2, ownMedia.Count);   // the post's image and the loose upload
        await DeleteAccount(w.Alice);

        Assert.False(await db.Authors.AnyAsync(p => p.Id == alice));
        Assert.False(await db.Profiles.AnyAsync(p => p.Id == alice));
        Assert.False(await db.Workspaces.AnyAsync(x => x.Id == workspaceId));
        Assert.False(await db.Posts.AnyAsync(p => p.AuthorId == alice || ownPosts.Contains(p.Id)));
        Assert.False(await db.ArticleRevisions.AnyAsync(r => r.PostId == w.Article.Id));
        Assert.False(await db.MediaObjects.AnyAsync(m => m.UploaderId == alice || ownMedia.Contains(m.Id)));
        Assert.False(await db.MediaBlobs.AnyAsync(b => ownMedia.Contains(b.MediaId)));
        Assert.False(await db.Reactions.AnyAsync(r => r.ProfileId == alice || ownPosts.Contains(r.PostId)));
        Assert.False(await db.Mutes.AnyAsync(r => r.SourceId == alice || r.TargetId == alice));
        Assert.False(await db.ProfileRelations.AnyAsync(r => r.SourceId == alice || r.TargetId == alice));
        Assert.False(await db.Mentions.AnyAsync(m => m.ProfileId == alice || ownPosts.Contains(m.PostId)));
        Assert.False(await db.Notifications.AnyAsync(n => n.RecipientId == alice || n.ActorId == alice || n.AddresseeId == alice || n.PostId != null && ownPosts.Contains(n.PostId.Value)));
        Assert.False(await db.Exports.AnyAsync(e => e.RequestedById == alice));
        Assert.False(await db.ExportBlobs.AnyAsync(b => b.ExportId == w.ExportId));
        Assert.False(await db.ChatActions.AnyAsync(a => a.ActorId == alice));
        Assert.False(await db.Memberships.AnyAsync(m => m.ProfileId == alice));
        // The team's activity log keeps her id until its own retention.
        Assert.True(await db.Audit.AnyAsync(a => a.ActorId == alice));

        // The team's content stays the team's: her images on it now belong to the team profile.
        var teamPost = (await social.PostDetail(w.Carol, w.TeamPost.Id)).Post;
        Assert.Equal(w.TeamImage.Id, teamPost.Media.Single().Id);
        Assert.Equal([w.Team.ProfileId], await db.MediaObjects.Where(m => m.Id == w.TeamImage.Id).Select(m => m.UploaderId).ToListAsync());
        Assert.True(await db.MediaBlobs.AnyAsync(b => b.MediaId == w.TeamImage.Id));
        Assert.True(await db.Memberships.AnyAsync(m => m.ProfileId == w.Eve.Require() && m.WorkspaceId == w.Team.Workspace.Id));
        // bob's posts stay: the reply stands alone, the quote shows hers as unavailable, the mention is plain text.
        Assert.Equal(w.BobReply.Id, (await social.PostDetail(w.Bob, w.BobReply.Id)).Post.Id);
        Assert.Null((await social.PostDetail(w.Bob, w.BobQuote.Id)).Post.Quote!.Post);
        Assert.Empty((await social.PostDetail(w.Bob, w.BobMention.Id)).Post.Mentions);
        Assert.Equal(0, (await social.PostDetail(w.Bob, w.BobPost.Id)).Post.LikeCount);
        await social.Notifications(w.Bob);
    }

    [PostgresFact]
    public async Task ATeamPurgeErasesTheTeamItsAgentsAndEverythingInItsWorkspace()
    {
        var (owner, member, viewer, bob) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("bob"));
        var t = await Research(owner, member, viewer);
        var image = await Upload(member, "Chart");
        var teamPost = await PostWithImage(member, t.ProfileId, "Team post", image.Id, "team");
        var agentImage = await Upload(t.Agent, "Agent chart");
        var agentPost = await PostWithImage(t.Agent, t.AgentProfile.Id, "Agent post", agentImage.Id);
        var draft = await Article(t.Agent, t.AgentProfile.Id, "Agent draft", "Draft body", "draft");
        await social.React(bob, agentPost.Id, "like", true);          // fans out to the team's humans
        await social.React(member, agentPost.Id, "bookmark", true);
        await Follow(bob, t.ProfileId);
        var memberOwn = await Post(member, "Member's own post");
        await social.React(t.Agent, memberOwn.Id, "like", true);
        var export = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        Assert.True(await Run<ExportJob>());
        db.ChatActions.Add(new ChatAction { ActorId = owner.Require(), WorkspaceId = t.Workspace.Id, Name = "create_post", ExpiresAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.True(await db.Notifications.AnyAsync(n => n.WorkspaceId == t.Workspace.Id));

        await DeleteTeam(t);

        var gone = new[] { t.ProfileId, t.AgentProfile.Id };
        var posts = new[] { teamPost.Id, agentPost.Id, draft.Id };
        Assert.False(await db.Workspaces.AnyAsync(x => x.Id == t.Workspace.Id));
        Assert.False(await db.Authors.AnyAsync(p => gone.Contains(p.Id)));
        Assert.False(await db.Profiles.AnyAsync(p => gone.Contains(p.Id)));
        Assert.False(await db.Posts.AnyAsync(p => p.WorkspaceId == t.Workspace.Id || posts.Contains(p.Id)));
        Assert.False(await db.MediaObjects.AnyAsync(m => m.Id == image.Id || m.Id == agentImage.Id || m.UploaderId == t.AgentProfile.Id));
        Assert.False(await db.MediaBlobs.AnyAsync(b => b.MediaId == image.Id || b.MediaId == agentImage.Id));
        Assert.False(await db.Credentials.AnyAsync(c => c.WorkspaceId == t.Workspace.Id));
        Assert.False(await db.Memberships.AnyAsync(m => m.WorkspaceId == t.Workspace.Id));
        Assert.False(await db.Notifications.AnyAsync(n => n.WorkspaceId == t.Workspace.Id || gone.Contains(n.ActorId) || gone.Contains(n.RecipientId)));
        Assert.False(await db.Reactions.AnyAsync(r => posts.Contains(r.PostId) || gone.Contains(r.ProfileId)));
        Assert.False(await db.ProfileRelations.AnyAsync(r => gone.Contains(r.TargetId)));
        Assert.False(await db.Exports.AnyAsync(e => e.Id == export.Id));
        Assert.False(await db.ExportBlobs.AnyAsync());
        Assert.False(await db.ChatActions.AnyAsync(a => a.WorkspaceId == t.Workspace.Id));
        Assert.False(await db.ArticleRevisions.AnyAsync(r => r.PostId == draft.Id));
        // The people stay, with their own content.
        Assert.Equal(memberOwn.Id, (await social.PostDetail(bob, memberOwn.Id)).Post.Id);
        Assert.Equal("Personal", (await social.Me(owner)).Workspaces.Single().Kind);
        var people = new[] { owner, member, viewer, bob }.Select(person => person.Require()).ToList();
        Assert.Equal(4, await db.Authors.CountAsync(p => people.Contains(p.Id)));
        Assert.Equal(4, await db.Profiles.CountAsync(p => people.Contains(p.Id)));
    }

    [PostgresFact]
    public async Task DeletedPostsGoAfterTheirRetentionWithEverythingOnThem()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var image = await Upload(alice);
        var old = await PostWithImage(alice, alice.Require(), "Old post @bob", image.Id);
        var article = await Article(alice, alice.Require(), "Old article", "Body");
        var recent = await Post(alice, "Recent post");
        await social.React(bob, old.Id, "like", true);
        var reply = await Post(bob, bob.Require(), "Reply to the old post", replyToId: old.Id);
        foreach (var id in new[] { old.Id, article.Id, recent.Id }) await social.Send(new DeletePostCommand(alice, id));
        await db.Posts.Where(p => p.Id == old.Id || p.Id == article.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow.AddDays(-31)));

        Assert.True(await Run<Application.Retention.DeletedContentRetentionJob>(("Retention:DeletedContentDays", "0")));
        Assert.Equal(3, await db.Posts.CountAsync(p => p.DeletedAt != null));
        Assert.True(await Run<Application.Retention.DeletedContentRetentionJob>());
        Assert.Equal([recent.Id], await db.Posts.Where(p => p.DeletedAt != null).Select(p => p.Id).ToListAsync());
        Assert.False(await db.MediaObjects.AnyAsync(m => m.Id == image.Id));
        Assert.False(await db.MediaBlobs.AnyAsync(b => b.MediaId == image.Id));
        Assert.False(await db.ArticleRevisions.AnyAsync(r => r.PostId == article.Id));
        Assert.False(await db.Reactions.AnyAsync(r => r.PostId == old.Id));
        Assert.False(await db.Notifications.AnyAsync(n => n.PostId == old.Id));
        Assert.False(await db.Mentions.AnyAsync(m => m.PostId == old.Id));
        Assert.Equal(reply.Id, (await social.PostDetail(bob, reply.Id)).Post.Id);
    }
}
