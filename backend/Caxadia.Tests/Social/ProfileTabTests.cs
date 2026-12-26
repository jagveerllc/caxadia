using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Caxadia.Tests.Social;

// The feed's replies and media filters behind a profile's Posts, Replies, Articles and Media tabs.
public sealed class ProfileTabTests : SocialTest
{
    private static Guid[] Ids(FeedDto feed) => feed.Items.Select(p => p.Id).ToArray();

    private async Task AttachImage(Guid postId, Actor uploader, bool deleted = false)
    {
        db.MediaObjects.Add(new MediaObject
        {
            UploaderId = uploader.Require(), PostId = postId, WorkspaceId = await db.Posts.Where(p => p.Id == postId).Select(p => p.WorkspaceId).SingleAsync(), ContentType = "image/png", Width = 1, Height = 1, ByteLength = 1,
            AttachedAt = Base, DeletedAt = deleted ? Base : null,
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task AProfilesTabsSplitItsPostsRepliesArticlesAndImages()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var top = await Post(alice, "A first post"); await PublishedAt(top.Id, 1);
        var other = await Post(bob, "Bob's post"); await PublishedAt(other.Id, 2);
        var reply = await Post(alice, alice.Require(), "A reply to Bob", replyToId: other.Id); await PublishedAt(reply.Id, 3);
        var article = await social.CreatePost(alice, new CreatePost(alice.Require(), "Long form", Title: "An article", Kind: "article"), null);
        await PublishedAt(article.Id, 4);
        var pictured = await Post(alice, "With a picture"); await PublishedAt(pictured.Id, 5);
        await AttachImage(pictured.Id, alice);
        var removed = await Post(alice, "Its picture was removed"); await PublishedAt(removed.Id, 6);
        await AttachImage(removed.Id, alice, deleted: true);
        var pictureReply = await Post(alice, alice.Require(), "A reply with a picture", replyToId: other.Id); await PublishedAt(pictureReply.Id, 7);
        await AttachImage(pictureReply.Id, alice);

        var viewer = await Person("carol");
        var author = alice.Require();
        Assert.Equal([pictureReply.Id, removed.Id, pictured.Id, article.Id, reply.Id, top.Id], Ids(await social.Feed(viewer, null, null, author, null)));
        Assert.Equal([removed.Id, pictured.Id, article.Id, top.Id], Ids(await social.Feed(viewer, null, null, author, null, replies: "exclude")));
        Assert.Equal([pictureReply.Id, reply.Id], Ids(await social.Feed(viewer, null, null, author, null, replies: "only")));
        Assert.Equal([pictureReply.Id, pictured.Id], Ids(await social.Feed(viewer, null, null, author, null, media: true)));
        Assert.Equal([pictured.Id], Ids(await social.Feed(viewer, null, null, author, null, replies: "exclude", media: true)));
        Assert.Equal([article.Id], Ids(await social.Feed(viewer, null, null, author, null, kind: "article")));

        // The filters page like any list, and work on every feed (here Following, whose reposts they filter too).
        var page1 = await social.Feed(viewer, null, null, author, null, 1, replies: "exclude");
        Assert.Equal([removed.Id], Ids(page1));
        Assert.Equal([pictured.Id], Ids(await social.Feed(viewer, null, null, author, page1.NextCursor, 1, replies: "exclude")));
        await Follow(viewer, bob.Require());
        await Repost(bob, reply.Id, 8);
        await Repost(bob, top.Id, 9);
        Assert.Equal([top.Id, other.Id], Ids(await social.Feed(viewer, "following", null, null, null, replies: "exclude")));
        Assert.Equal([reply.Id], Ids(await social.Feed(viewer, "following", null, null, null, replies: "only")));

        Assert.Equal(400, await Status(() => social.Feed(viewer, null, null, author, null, replies: "some")));
    }

    [PostgresFact]
    public async Task TheFeedRouteTakesTheFilters()
    {
        var alice = await Person("alice");
        var top = await Post(alice, "Top");
        var reply = await Post(alice, alice.Require(), "Reply", replyToId: top.Id);
        using var app = new TestApps.Oidc(connection, accounts);
        using var http = app.Client("alice");
        using var only = await http.GetAsync($"/api/feed?author={alice.Require()}&replies=only&media=false");
        var items = JsonDocument.Parse(await only.Content.ReadAsStringAsync()).RootElement.GetProperty("items");
        Assert.Equal([reply.Id.ToString()], items.EnumerateArray().Select(p => p.GetProperty("id").GetString()));
        using var media = await http.GetAsync($"/api/feed?author={alice.Require()}&media=true");
        Assert.Equal(0, JsonDocument.Parse(await media.Content.ReadAsStringAsync()).RootElement.GetProperty("items").GetArrayLength());
        using var refused = await http.GetAsync("/api/feed?replies=nope");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }
}
