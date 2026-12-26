using System.Net;
using Caxadia.Application;
using Caxadia.Application.Articles;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// A handle that someone gave up in Accounts still leads to them here: to their profile, articles, reader pages and feeds.
public sealed class HandleHistoryTests : SocialTest
{
    private Task Rename(Actor actor, string handle) => Rename(actor.Require(), handle);

    [PostgresFact]
    public async Task AnOldHandleLeadsToTheProfileUnderTheSameAccessRules()
    {
        var alice = await Person("alice"); var carol = await Person("carol");
        await Rename(alice, "alicia");
        foreach (var handle in new[] { "alice", "ALICE", "alicia" })
            Assert.Equal((alice.Require(), "alicia"), ((await Profile(carol, handle)).Id, (await Profile(carol, handle)).Handle));
        await social.Relate(alice, carol.Require(), "block", true);
        foreach (var handle in new[] { "alice", "alicia" }) Assert.Equal(404, await Status(() => Profile(carol, handle)));
    }

    [PostgresFact]
    public async Task ReaderPagesFeedsAndArticleLinksMoveToTheNewHandle()
    {
        var alice = await Person("alice"); var carol = await Person("carol");
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Body", "A piece", "article"), null);
        await Rename(alice, "alicia");

        // The app's /a/ route (a private instance's reader links) finds it under the old handle.
        Assert.Equal(article.Id, (await social.Send(new GetArticleBySlugQuery(carol, "alice", "a-piece"))).Post.Id);

        using var app = new TestApps.Oidc(connection, accounts, "public", ("App:PublicUrl", "https://social.example.org"));
        using var http = app.WithoutRedirects();

        using var page = await http.GetAsync("/read/alice/a-piece");
        Assert.Equal(HttpStatusCode.MovedPermanently, page.StatusCode);
        Assert.Equal("/read/alicia/a-piece", page.Headers.Location?.OriginalString);
        Assert.Equal("public, no-cache", page.Headers.CacheControl?.ToString());
        using var feed = await http.GetAsync("/read/alice/feed.atom");
        Assert.Equal(HttpStatusCode.MovedPermanently, feed.StatusCode);
        Assert.Equal("/read/alicia/feed.atom", feed.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/read/alicia/a-piece")).StatusCode);
        // An article the new handle doesn't have is the one 404, not a redirect.
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/read/alice/no-such-piece")).StatusCode);
    }
}
