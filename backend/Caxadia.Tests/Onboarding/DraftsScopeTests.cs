using Caxadia.Application;
using Caxadia.Application.Profiles;
using Caxadia.Application.Agents;
using Caxadia.Application.Articles;
using Caxadia.Application.Media;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Onboarding;

// The drafts scope, for agent credentials and API keys alike: create and edit drafts as
// profiles the actor can edit, never publish (403), and no short posts, reactions or follows.
public sealed class DraftsScopeTests : OnboardingTest
{
    // The drafts-only actor, and the profile it writes drafts as: an agent as its team (so a human member can publish
    // them), or alice through her token as herself.
    private async Task<(Actor Writer, string AuthorId, Actor Owner)> DraftsOnly(string kind)
    {
        var alice = await Person("alice");
        if (kind == "workspace") return ((await Token(alice, "drafts")).Delegated, alice.Require(), alice);
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var credential = await social.CreateCredential(alice, team.Slug, agent.Id, new CreateCredential("Drafts", ["read", "drafts"]));
        return ((await social.AuthenticateAgent(credential.Token))!, team.ExternalId, alice);
    }

    [PostgresTheory]
    [InlineData("agent")]
    [InlineData("workspace")]
    public async Task DraftsAreWrittenAndEditedButNeverPublished(string kind)
    {
        var (writer, authorId, owner) = await DraftsOnly(kind);
        Assert.Equal(["drafts", "read"], writer.Scopes.Order());

        // Only agents can upload here. The owner can add an image later when publishing in the app.
        var image = await social.Send(new UploadMediaCommand(writer.IsWorkspaceKey ? owner : writer, Png(), "A chart", null));
        var article = new CreatePost(authorId, "First version", "Notes", "article", Status: "draft") { MediaIds = [image.Id] };
        if (writer.IsWorkspaceKey)
        {
            Assert.Equal(403, await Status(() => social.Send(new UploadMediaCommand(writer, Png(), "No upload", null))));
            Assert.Equal(403, await Status(() => social.CreatePost(writer, article, null)));
            article = article with { MediaIds = null };
        }
        var draft = await social.CreatePost(writer, article, null);
        Assert.True(draft.CanEdit);
        Assert.Contains(await social.Drafts(writer), d => d.Id == draft.Id);
        Assert.Equal("First version", (await social.PostDetail(writer, draft.Id)).Post.Body);
        var edited = await social.EditPost(writer, draft.Id, new UpdatePost("Second version", "Notes", "draft") { MediaIds = article.MediaIds });
        Assert.Equal(("Second version", "draft"), (edited.Body, edited.Status));
        await social.EditPost(writer, draft.Id, new UpdatePost("Third version", "Notes"));
        Assert.Equal(3, (await social.Send(new ListRevisionsQuery(writer, draft.Id))).Items.Count);
        await social.Send(new RestoreRevisionCommand(writer, draft.Id, 1));

        // Publishing is refused, at creation and on edit, and nothing is written by the refused edit.
        Assert.Equal(403, await Status(() => social.CreatePost(writer, new CreatePost(authorId, "Straight out", "Live", "article"), null)));
        Assert.Equal(403, await Status(() => social.EditPost(writer, draft.Id, new UpdatePost("Published by a bot", "Notes", "published"))));
        db.ChangeTracker.Clear();
        var stored = await db.Posts.AsNoTracking().SingleAsync(p => p.Id == draft.Id);
        Assert.Equal(("First version", "draft", (DateTimeOffset?)null), (stored.Body, stored.Status, stored.PublishedAt));
        Assert.Equal(4, await db.ArticleRevisions.CountAsync(r => r.PostId == draft.Id));

        // Once a human publishes it, the drafts scope can't edit, unpublish, restore or delete it.
        var published = await social.EditPost(owner, draft.Id, new UpdatePost("Final", "Notes", "published") { MediaIds = [image.Id] });
        Assert.Equal("published", published.Status);
        Assert.False((await social.PostDetail(writer, draft.Id)).Post.CanEdit);
        Assert.Equal(403, await Status(() => social.EditPost(writer, draft.Id, new UpdatePost("Rewritten", "Notes"))));
        Assert.Equal(403, await Status(() => social.EditPost(writer, draft.Id, new UpdatePost("Final", "Notes", "draft"))));
        Assert.Equal(404, await Status(() => social.Send(new RestoreRevisionCommand(writer, draft.Id, 1))));
        Assert.Equal(404, await Status(() => social.Send(new ListRevisionsQuery(writer, draft.Id))));
        Assert.Equal(403, await Status(() => social.Send(new Application.Posts.DeletePostCommand(writer, draft.Id))));
        Assert.DoesNotContain(await social.Drafts(writer), d => d.Id == draft.Id);

        // A draft of its own can be discarded.
        var scratch = await social.CreatePost(writer, new CreatePost(authorId, "Scratch", "Scratch", "article", Status: "draft"), null);
        await social.Send(new Application.Posts.DeletePostCommand(writer, scratch.Id));
    }

    [PostgresTheory]
    [InlineData("agent")]
    [InlineData("workspace")]
    public async Task TheDraftsScopeMakesNoShortPostsReactionsOrMutes(string kind)
    {
        var (writer, authorId, owner) = await DraftsOnly(kind);
        var bob = await Person("bob");
        var bobPost = await Post(bob, "Bob's post");
        Assert.Equal(403, await Status(() => social.CreatePost(writer, new CreatePost(authorId, "A short post"), null)));
        Assert.Equal(403, await Status(() => social.CreatePost(writer, new CreatePost(authorId, "A reply", ReplyToId: bobPost.Id), null)));
        Assert.Equal(403, await Status(() => social.React(writer, bobPost.Id, "like", true)));
        Assert.Equal(403, await Status(() => social.React(writer, bobPost.Id, "repost", true)));
        Assert.Equal(403, await Status(() => social.Send(new SetMuteCommand(writer, "bob", true))));
        // And it edits nobody else's drafts: the human's short post or another profile's article.
        var ownersPost = await Post(owner, "The owner's post");
        Assert.Equal(403, await Status(() => social.EditPost(writer, ownersPost.Id, new UpdatePost("Changed"))));
        var bobsDraft = await social.CreatePost(bob, new CreatePost(bob.Require(), "Bob's draft", "Bob", "article", Status: "draft"), null);
        Assert.Equal(404, await Status(() => social.PostDetail(writer, bobsDraft.Id)));
    }

    [PostgresFact]
    public async Task AgentCredentialsTakeTheDraftsScopeButAViewerAgentReadsOnly()
    {
        var alice = await Person("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var both = await social.CreateCredential(alice, team.Slug, agent.Id, new CreateCredential("Both", ["read", "article", "drafts"]));
        Assert.Equal("read drafts article", (await db.Credentials.AsNoTracking().SingleAsync(c => c.Id == both.Id)).Scopes);
        Assert.Equal(400, await Status(() => social.CreateCredential(alice, team.Slug, agent.Id, new CreateCredential("Bad", ["read", "publish"]))));

        // With article present, drafts is redundant: the credential publishes.
        var writer = (await social.AuthenticateAgent(both.Token))!;
        Assert.Equal("published", (await social.CreatePost(writer, new CreatePost(agent.Id, "Live", "Live", "article"), null)).Status);

        await social.Send(new ChangeAgentCommand(alice, team.Slug, agent.Id, new("Viewer")));
        Assert.Equal(403, await Status(() => social.CreateCredential(alice, team.Slug, agent.Id, new CreateCredential("Viewer drafts", ["read", "drafts"]))));
    }
}
