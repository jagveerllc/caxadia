using Caxadia.Application;
using Caxadia.Application.Articles;
using Caxadia.Application.Entitlements;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Domain;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Articles;

// Slugs, revisions, the long_form entitlement, the editor-only revision routes, preview, by-slug and the article
// fields of a post view, through the mediator pipeline on PostgreSQL.
public sealed class ArticleTests : PostgresTest
{
    // A human whose handle is their name, so reader URLs are predictable.
    private async Task<Actor> Named(string name)
    {
        var actor = await Human(name);
        await Describe(actor.Require(), card => card with { Handle = name, Name = name });
        return actor;
    }

    private Task<PostDto> Article(Actor actor, string authorId, string title, string body, string status = "published", string audience = "instance") =>
        social.CreatePost(actor, new CreatePost(authorId, body, title, "article", audience, status), null);

    private Task<PostDto> Edit(Actor actor, Guid id, string title, string body, string? status = null) =>
        social.EditPost(actor, id, new UpdatePost(body, title, status));

    private static async Task<int> Status(Func<Task> action)
    {
        var error = await Record.ExceptionAsync(action);
        return error switch
        {
            RuleException rule => rule.Status,
            ProblemException problem => problem.Status,
            ValidationException => 400,
            null => 200,
            _ => throw error
        };
    }

    // A failed edit leaves its changes on the tracked entity; HTTP throws the scope away, the shared test context must too.
    private async Task<int> Refused(Func<Task> action)
    {
        var status = await Status(action);
        db.ChangeTracker.Clear();
        return status;
    }

    [PostgresFact]
    public async Task SlugsAreSetAtFirstPublishUniquePerAuthorAndNeverChange()
    {
        var alice = await Named("alice"); var bob = await Named("bob");
        var draft = await Article(alice, alice.Require(), "Hello, World!", "First", "draft");
        Assert.Null(draft.Slug);
        Assert.Null(draft.ReadUrl);

        var published = await Edit(alice, draft.Id, "Hello, World!", "First", "published");
        Assert.Equal("hello-world", published.Slug);
        Assert.Equal(TestApps.PublicUrl + "/read/alice/hello-world", published.ReadUrl);
        Assert.NotNull(published.PublishedAt);
        Assert.Equal("hello-world-2", (await Article(alice, alice.Require(), "Hello world", "Second")).Slug);
        var third = await Article(alice, alice.Require(), "HELLO WORLD", "Third");
        Assert.Equal("hello-world-3", third.Slug);
        Assert.Equal("hello-world", (await Article(bob, bob.Require(), "Hello, World!", "Bob's")).Slug);

        // A new title, unpublishing and publishing again keep the slug; while unpublished there is no reader URL.
        var renamed = await Edit(alice, draft.Id, "Something else entirely", "First, revised");
        Assert.Equal("hello-world", renamed.Slug);
        var unpublished = await Edit(alice, draft.Id, "Something else entirely", "First, revised", "draft");
        Assert.Equal("hello-world", unpublished.Slug);
        Assert.Null(unpublished.ReadUrl);
        Assert.Equal("hello-world", (await Edit(alice, draft.Id, "Another title", "First", "published")).Slug);

        // A deleted article keeps its slug, so its old URL never names a different article, but not its history.
        Assert.Equal(1, await db.ArticleRevisions.CountAsync(r => r.PostId == third.Id));
        await social.Send(new DeletePostCommand(alice, third.Id));
        Assert.Equal(0, await db.ArticleRevisions.CountAsync(r => r.PostId == third.Id));
        Assert.Equal("hello-world-4", (await Article(alice, alice.Require(), "Hello world", "Fourth")).Slug);

        // Short posts have none; team-only articles have a slug but no public reader URL.
        Assert.Null((await social.CreatePost(alice, new CreatePost(alice.Require(), "short"), null)).Slug);
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var teamOnly = await Article(alice, team.ExternalId, "Hello world", "Team", audience: "team");
        Assert.Equal("hello-world", teamOnly.Slug);
        Assert.Null(teamOnly.ReadUrl);
        Assert.Equal(TestApps.PublicUrl + "/read/research/hello-world-2", (await Article(alice, team.ExternalId, "Hello world", "Team, public")).ReadUrl);
    }

    [PostgresFact]
    public async Task RevisionsRecordContentChangesAndKeepTheLatest200()
    {
        var alice = await Named("alice"); var bob = await Named("bob");
        var article = await Article(alice, alice.Require(), "Title", "Body one", "draft");
        Assert.Equal(1, article.RevisionCount);

        await Edit(alice, article.Id, "Title", "Body two");
        await Edit(alice, article.Id, "Title", "Body two");                 // no change: no revision
        var live = await Edit(alice, article.Id, "Title", "Body two", "published");
        Assert.Equal(2, live.RevisionCount);
        var list = await social.Send(new ListRevisionsQuery(alice, article.Id));
        Assert.Equal([2, 1], list.Items.Select(r => r.Number));
        Assert.True(list.Items[0].Published);                           // published without a content change
        Assert.False(list.Items[1].Published);
        Assert.Equal("alice", list.Items[0].Actor!.Handle);
        await Edit(alice, article.Id, "New title", "Body two");
        Assert.Equal(3, (await social.Send(new GetRevisionQuery(alice, article.Id, 3))).Number);
        Assert.Equal(0, (await social.PostDetail(bob, article.Id)).Post.RevisionCount);

        // Revisions 4..200 already exist; the next save is 201 and the oldest goes.
        for (var n = 4; n <= 200; n++)
            db.ArticleRevisions.Add(new ArticleRevision { PostId = article.Id, Number = n, Title = "T", Body = "B" + n, ActorId = alice.Require() });
        await db.SaveChangesAsync();
        await Edit(alice, article.Id, "New title", "Body 201");
        var kept = await db.ArticleRevisions.Where(r => r.PostId == article.Id).Select(r => r.Number).ToListAsync();
        Assert.Equal(ArticleRevision.Kept, kept.Count);
        Assert.Equal(2, kept.Min());
        Assert.Equal(201, kept.Max());
        Assert.Equal(200, (await social.PostDetail(alice, article.Id)).Post.RevisionCount);
    }

    [PostgresFact]
    public async Task RevisionRoutesAreForEditorsOnly()
    {
        var alice = await Named("alice"); var bob = await Named("bob"); var carol = await Named("carol"); var mallory = await Named("mallory");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, bob, "Member");
        await social.Join(team, carol, "Viewer");
        var agent = await social.CreateAgent(alice, team.Slug, new("writer-bot", "Writer"));
        async Task<Actor> Bot(params string[] scopes) =>
            (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("c", scopes))).Token))!;
        var writer = await Bot("read", "article");
        var poster = await Bot("read", "post");
        var reader = await Bot("read");

        var article = await Article(alice, team.ExternalId, "Team piece", "Version one");
        await Edit(bob, article.Id, "Team piece", "Version two");
        var draft = await Article(alice, team.ExternalId, "Embargoed", "Secret plan", "draft", "team");

        foreach (var editor in new[] { alice, bob, writer })
        {
            Assert.Equal(2, (await social.Send(new ListRevisionsQuery(editor, article.Id))).Items.Count);
            Assert.Equal("Version one", (await social.Send(new GetRevisionQuery(editor, article.Id, 1))).Body);
            Assert.Single((await social.Send(new ListRevisionsQuery(editor, draft.Id))).Items);
        }
        Assert.Contains("<p>Version one</p>", (await social.Send(new GetRevisionQuery(alice, article.Id, 1))).Html);
        Assert.Equal("bob", (await social.Send(new ListRevisionsQuery(alice, article.Id))).Items[0].Actor!.Handle);

        // Everyone else gets the same 404 for a published article, a draft or a post that doesn't exist.
        foreach (var outsider in new[] { carol, mallory, poster, reader })
            foreach (var id in new[] { article.Id, draft.Id, Guid.NewGuid() })
            {
                Assert.Equal(404, await Refused(() => social.Send(new ListRevisionsQuery(outsider, id))));
                Assert.Equal(404, await Refused(() => social.Send(new GetRevisionQuery(outsider, id, 1))));
                Assert.Equal(404, await Refused(() => social.Send(new RestoreRevisionCommand(outsider, id, 1))));
            }
        Assert.Equal(401, await Refused(() => social.Send(new ListRevisionsQuery(Actor.Anonymous, article.Id))));
        Assert.Equal(404, await Refused(() => social.Send(new GetRevisionQuery(alice, article.Id, 99))));
        var shortPost = await social.CreatePost(alice, new CreatePost(alice.Require(), "short"), null);
        // A short post's history is its readers' (PostHistoryTests): one never edited has none.
        Assert.Empty((await social.Send(new ListRevisionsQuery(alice, shortPost.Id))).Items);
        Assert.Equal(404, await Refused(() => social.Send(new GetRevisionQuery(alice, shortPost.Id, 1))));

        // Restore is an edit: live at once on a published article, recorded as a new revision by whoever restored it.
        var restored = await social.Send(new RestoreRevisionCommand(writer, article.Id, 1));
        Assert.Equal("Version one", restored.Body);
        Assert.Equal("published", restored.Status);
        Assert.Equal("Version one", (await social.PostDetail(mallory, article.Id)).Post.Body);
        var newest = (await social.Send(new ListRevisionsQuery(alice, article.Id))).Items[0];
        Assert.Equal(3, newest.Number);
        Assert.Equal(agent.Id, newest.Actor!.Id);
        Assert.True(newest.Published);
        // Restoring what is already there records nothing.
        await social.Send(new RestoreRevisionCommand(alice, article.Id, 3));
        Assert.Equal(3, (await social.Send(new ListRevisionsQuery(alice, article.Id))).Items.Count);
    }

    [PostgresFact]
    public async Task PublishingNeedsLongFormButDraftsAndReadingDoNot()
    {
        var alice = await Named("alice"); var bob = await Named("bob");
        var live = await Article(alice, alice.Require(), "Live", "Published while entitled");
        await Edit(alice, live.Id, "Live", "Second version");
        var waiting = await Article(alice, alice.Require(), "Waiting", "A draft", "draft");

        // Her plan changes to one without articles, as Accounts' next answer says.
        await PlanWithout(EntitlementKeys.Features.LongForm);
        var error = await Assert.ThrowsAsync<FeatureNotIncludedException>(() =>
            social.CreatePost(alice, new CreatePost(alice.Require(), "New", "New", "article"), null));
        Assert.Equal(402, error.Status);
        Assert.Equal("feature-not-included", error.Code);
        Assert.Equal(EntitlementKeys.Features.LongForm, error.Feature);
        db.ChangeTracker.Clear();

        // Drafts can always be written and edited; short posts are unaffected.
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Draft body", "Draft", "article", Status: "draft"), null);
        Assert.Equal("draft", (await social.EditPost(alice, draft.Id, new UpdatePost("Edited draft", "Draft"))).Status);
        await social.CreatePost(alice, new CreatePost(alice.Require(), "A short post"), null);

        // Publishing a draft, editing a published article or restoring into one needs the entitlement.
        Assert.Equal(402, await Refused(() => social.EditPost(alice, waiting.Id, new UpdatePost("A draft", "Waiting", "published"))));
        Assert.Equal(402, await Refused(() => social.EditPost(alice, live.Id, new UpdatePost("Changed", "Live"))));
        Assert.Equal(402, await Refused(() => social.Send(new RestoreRevisionCommand(alice, live.Id, 1))));
        Assert.Equal(2, await db.ArticleRevisions.CountAsync(r => r.PostId == live.Id));
        Assert.Null((await db.Posts.SingleAsync(p => p.Id == waiting.Id)).Slug);

        // The published article stays readable, in detail and in feeds; unpublishing is always allowed.
        Assert.Equal("Second version", (await social.PostDetail(bob, live.Id)).Post.Body);
        Assert.Contains((await social.Feed(Actor.Anonymous, null, null, null, null, kind: "article")).Items, p => p.Id == live.Id);
        Assert.Equal("draft", (await social.EditPost(alice, live.Id, new UpdatePost("Second version", "Live", "draft"))).Status);
        Assert.Equal(402, await Refused(() => social.EditPost(alice, live.Id, new UpdatePost("Second version", "Live", "published"))));
    }

    [PostgresFact]
    public async Task DetailCarriesHtmlAndFeedsCarryExcerpts()
    {
        var alice = await Named("alice"); var bob = await Named("bob");
        var article = await Article(alice, alice.Require(), "Rendered", "# Heading\n\nSome *text* and <script>alert(1)</script>.");
        var post = await social.CreatePost(alice, new CreatePost(alice.Require(), "Short *post*"), null);

        var detail = (await social.PostDetail(bob, article.Id)).Post;
        Assert.Contains("<h1>Heading</h1>", detail.Html);
        Assert.Contains("&lt;script&gt;", detail.Html);
        Assert.Equal("Heading. Some text and <script>alert(1)</script>.", detail.Excerpt);
        var item = Assert.Single((await social.Feed(bob, null, null, null, null, kind: "article")).Items);
        Assert.Null(item.Html);
        Assert.Equal(detail.Excerpt, item.Excerpt);
        Assert.Equal(article.PublishedAt, item.PublishedAt);

        var shortDetail = (await social.PostDetail(bob, post.Id)).Post;
        Assert.Null(shortDetail.Html);
        Assert.Null(shortDetail.Excerpt);
        Assert.NotNull(shortDetail.PublishedAt);
        Assert.Equal(0, shortDetail.RevisionCount);
    }

    [PostgresFact]
    public async Task BySlugFollowsNormalAccess()
    {
        var alice = await Named("alice"); var bob = await Named("bob"); var mallory = await Named("mallory");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, bob, "Viewer");
        var open = await Article(alice, alice.Require(), "Open letter", "For everyone");
        var closed = await Article(alice, team.ExternalId, "Closed memo", "For the team", audience: "team");
        var unpublished = await Article(alice, alice.Require(), "Withdrawn", "Was public");
        await Edit(alice, unpublished.Id, "Withdrawn", "Was public", "draft");

        Assert.Equal(open.Id, (await social.Send(new GetArticleBySlugQuery(mallory, "alice", "open-letter"))).Post.Id);
        Assert.Equal(open.Id, (await social.Send(new GetArticleBySlugQuery(Actor.Anonymous, "ALICE", "Open-Letter"))).Post.Id);
        Assert.NotNull((await social.Send(new GetArticleBySlugQuery(mallory, "alice", "open-letter"))).Post.Html);
        Assert.Equal(closed.Id, (await social.Send(new GetArticleBySlugQuery(bob, "research", "closed-memo"))).Post.Id);
        Assert.Equal(unpublished.Id, (await social.Send(new GetArticleBySlugQuery(alice, "alice", "withdrawn"))).Post.Id);

        foreach (var (actor, handle, slug) in new[]
                 {
                     (mallory, "research", "closed-memo"), (Actor.Anonymous, "research", "closed-memo"), (mallory, "alice", "withdrawn"),
                     (mallory, "alice", "no-such-slug"), (mallory, "nobody", "open-letter"), (mallory, "alice", "bad slug!"),
                 })
            Assert.Equal(404, await Refused(() => social.Send(new GetArticleBySlugQuery(actor, handle, slug))));
        await social.Relate(alice, mallory.Require(), "block", true);
        Assert.Equal(404, await Refused(() => social.Send(new GetArticleBySlugQuery(mallory, "alice", "open-letter"))));
    }

    // An autosave holds the article's row until it commits. The delete waits for it, then removes what it added too.
    [PostgresFact]
    public async Task ADeleteWaitsForASaveInProgressAndLeavesNoRevisionBehind()
    {
        var alice = await Named("alice");
        var draft = await Article(alice, alice.Require(), "Notes", "First", "draft");
        await using var other = NewDb();
        using var saving = new SocialHandlers(other, accounts);
        Task delete;
        await using (var save = await other.Database.BeginTransactionAsync())
        {
            await saving.EditPost(alice, draft.Id, new UpdatePost("Second", "Notes", null));
            delete = social.Send(new DeletePostCommand(alice, draft.Id));
            await Task.Delay(300);
            Assert.False(delete.IsCompleted);
            await save.CommitAsync();
        }
        await delete;
        db.ChangeTracker.Clear();
        Assert.NotNull((await db.Posts.IgnoreQueryFilters().SingleAsync(p => p.Id == draft.Id)).DeletedAt);
        Assert.Equal(0, await db.ArticleRevisions.CountAsync(r => r.PostId == draft.Id));
    }

    [PostgresFact]
    public async Task PreviewRendersForHumansOnly()
    {
        var alice = await Named("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("writer-bot", "Writer"));
        var bot = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, agent.Id, new("c", ["read", "article"]))).Token))!;

        var preview = await social.Send(new PreviewArticleQuery(alice, "Title", "**bold** [x](javascript:alert(1))"));
        Assert.Equal("<p><strong>bold</strong> x</p>\n", preview.Html);
        Assert.Equal(403, await Status(() => social.Send(new PreviewArticleQuery(bot, null, "text"))));
        Assert.Equal(401, await Status(() => social.Send(new PreviewArticleQuery(Actor.Anonymous, null, "text"))));
        Assert.Equal(400, await Status(() => social.Send(new PreviewArticleQuery(alice, null, new string('a', 50_001)))));
        Assert.Equal(200, await Status(() => social.Send(new PreviewArticleQuery(alice, null, new string('a', 50_000)))));
    }
}
