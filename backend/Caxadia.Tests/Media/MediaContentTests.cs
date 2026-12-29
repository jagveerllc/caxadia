using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// GET /api/media/{id}/content over HTTP: it sits outside the /api group's private-instance filter, so
// these tests are its whole matrix. Every URL is fetched without credentials, as a browser's <img> does: the signed
// viewer is all the route knows.
public sealed partial class MediaContentTests : PostgresTest
{
    private sealed record Fixture(
        Actor Alice, Actor Bob, Actor Carol, Actor Dave, Actor Mallory, Actor Erin, WorkspaceDto Team,
        Guid Public, Guid TeamOnly, Guid Draft, Guid Hidden, Guid Deleted, Guid Loose);

    // alice posts publicly, as her team (team-only), an article draft, a post an operator hid and a post she deleted;
    // she has an unattached upload. bob follows her, carol and dave are her teammates, mallory is an
    // outsider and alice blocks erin.
    private async Task<Fixture> Seed()
    {
        var (alice, bob, carol, dave, mallory, erin) = (await Human("alice"), await Human("bob"), await Human("carol"), await Human("dave"), await Human("mallory"), await Human("erin"));
        foreach (var known in new[] { alice, erin }) await GivePage(known.Require());
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, carol, "Member");
        await social.Join(team, dave, "Member");
        await Follow(bob, alice.Require());
        await social.Relate(alice, erin.Require(), "block", true);

        async Task<Guid> Posted(CreatePost post)
        {
            var image = await social.Send(new UploadMediaCommand(alice, Png(), "Red and blue", null));
            await social.CreatePost(alice, post with { MediaIds = [image.Id] }, null);
            return image.Id;
        }
        var pub = await Posted(new(alice.Require(), "Public"));
        var teamOnly = await Posted(new(team.ExternalId, "Team only", Audience: "team"));
        var draft = await Posted(new(alice.Require(), "Draft body", "Draft", "article", Status: "draft"));
        var hidden = await Posted(new(alice.Require(), "Hidden"));
        var hiddenPost = (await db.MediaObjects.SingleAsync(m => m.Id == hidden)).PostId;
        await db.Posts.Where(p => p.Id == hiddenPost).ExecuteUpdateAsync(s => s.SetProperty(p => p.HiddenAt, DateTimeOffset.UtcNow));
        var deleted = await Posted(new(alice.Require(), "Deleted"));
        await social.Send(new DeletePostCommand(alice, (await db.MediaObjects.SingleAsync(m => m.Id == deleted)).PostId!.Value));
        var loose = (await social.Send(new UploadMediaCommand(alice, Png(), null, null))).Id;
        return new(alice, bob, carol, dave, mallory, erin, team, pub, teamOnly, draft, hidden, deleted, loose);
    }

    private static string For(TestApps.Oidc app, Guid media, Actor? viewer) =>
        viewer is null ? MediaUrls.Unsigned(media) : app.Services.GetRequiredService<MediaUrls>().For(media, viewer);

    private static string Signed(TestApps.Oidc app, Guid media, string viewer, DateTimeOffset expires) =>
        app.Services.GetRequiredService<MediaUrls>().Signed(media, viewer, expires.ToUnixTimeSeconds());

    // The 404 body without its per-request trace id: every refusal must be byte-identical to an unknown image's.
    private static async Task<string> NotFoundBody(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore, "a refusal is never cached");
        return TraceId().Replace(await response.Content.ReadAsStringAsync(), "");
    }

    [GeneratedRegex(",?\"traceId\":\"[^\"]*\"")]
    private static partial Regex TraceId();

    [PostgresFact]
    public async Task OnAPrivateInstanceEachViewerSeesExactlyWhatTheyMayRead()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var unknown = await NotFoundBody(await browser.GetAsync(For(app, Guid.NewGuid(), f.Alice)));

        // A hidden post's editors still read it, images included, with its moderation state.
        var cases = new (string Who, Actor? Viewer, Guid Media, bool Readable)[]
        {
            ("owner", f.Alice, f.Public, true), ("owner", f.Alice, f.TeamOnly, true), ("owner's draft", f.Alice, f.Draft, true),
            ("owner, hidden", f.Alice, f.Hidden, true), ("owner, deleted", f.Alice, f.Deleted, false), ("uploader", f.Alice, f.Loose, true),
            ("follower", f.Bob, f.Public, true), ("follower", f.Bob, f.TeamOnly, false), ("follower", f.Bob, f.Draft, false),
            ("follower", f.Bob, f.Hidden, false), ("follower", f.Bob, f.Deleted, false), ("follower", f.Bob, f.Loose, false),
            ("team member", f.Carol, f.TeamOnly, true), ("team member", f.Carol, f.Draft, false), ("team member", f.Carol, f.Loose, false),
            ("outsider", f.Mallory, f.Public, true), ("outsider", f.Mallory, f.TeamOnly, false),
            ("blocked", f.Erin, f.Public, false), ("blocked", f.Erin, f.TeamOnly, false),
            ("anonymous", null, f.Public, false), ("anonymous", null, f.Loose, false),
        };
        foreach (var (who, viewer, media, readable) in cases)
        {
            var response = await browser.GetAsync(For(app, media, viewer));
            if (readable)
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{who} should read {media}: {(int)response.StatusCode}");
            else
                Assert.True(await NotFoundBody(response) == unknown, $"{who} must get the standard not-found for {media}");
        }
        // Signed for anonymous ("0") is still anonymous, and a private instance shows anonymous nothing.
        Assert.Equal(unknown, await NotFoundBody(await browser.GetAsync(Signed(app, f.Public, "0", DateTimeOffset.UtcNow.AddMinutes(10)))));
    }

    [PostgresFact]
    public async Task ASignedUrlStopsWorkingWhenItsViewerLosesAccess()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var dave = For(app, f.TeamOnly, f.Dave);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(dave)).StatusCode);
        await social.Leave(f.Team, f.Dave);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(dave)).StatusCode);

        // A deleted viewer loses the team's image even while their membership awaits the purge.
        var carol = For(app, f.TeamOnly, f.Carol);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(carol)).StatusCode);
        await DeletionPending(f.Carol.Subject!);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(carol)).StatusCode);

        // A block after signing, and the post's deletion after signing.
        var bob = For(app, f.Public, f.Bob);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(bob)).StatusCode);
        await social.Relate(f.Bob, f.Alice.Require(), "block", true);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(bob)).StatusCode);
        var alice = For(app, f.Public, f.Alice);
        await social.Send(new DeletePostCommand(f.Alice, (await db.MediaObjects.SingleAsync(m => m.Id == f.Public)).PostId!.Value));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(alice)).StatusCode);
    }

    [PostgresFact]
    public async Task BadExpiredOrTamperedSignaturesAreTheStandardNotFound()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var unknown = await NotFoundBody(await browser.GetAsync(For(app, Guid.NewGuid(), f.Alice)));
        var good = For(app, f.Public, f.Bob);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(good)).StatusCode);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(new Uri("http://x"), good).Query);
        var (v, e, s) = (query["v"]!, query["e"]!, query["s"]!);
        var path = MediaUrls.Unsigned(f.Public);
        var bad = new[]
        {
            // The viewer swapped for someone who may read more: the signature no longer matches.
            $"{path}?v={f.Alice.Require()}&e={e}&s={s}",
            // The same signature on another image.
            $"{MediaUrls.Unsigned(f.TeamOnly)}?v={v}&e={e}&s={s}",
            // A later expiry, a changed signature, a missing part, a non-canonical viewer.
            $"{path}?v={v}&e={long.Parse(e) + 60}&s={s}",
            $"{path}?v={v}&e={e}&s={(s[0] == 'A' ? 'B' : 'A')}{s[1..]}",
            $"{path}?v={v}&e={e}",
            $"{path}?v={v}&s={s}",
            $"{path}?e={e}&s={s}",
            $"{path}?v={v.ToUpperInvariant()}&e={e}&s={s}",
            $"{path}?v=&e={e}&s={s}",
            $"{path}?v={v}&e=-1&s={s}",
            // Correctly signed, but expired, or further ahead than Media:SignedUrlMinutes allows.
            Signed(app, f.Public, v, DateTimeOffset.UtcNow.AddSeconds(-5)),
            Signed(app, f.Public, v, DateTimeOffset.UtcNow.AddMinutes(40)),
            // Correctly signed for a team profile (which never views anything) and for no profile at all.
            Signed(app, f.Public, f.Team.ExternalId, DateTimeOffset.UtcNow.AddMinutes(10)),
            Signed(app, f.Public, Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow.AddMinutes(10)),
        };
        foreach (var url in bad)
            Assert.True(await NotFoundBody(await browser.GetAsync(url)) == unknown, url);
        // A URL signed by another server's key (another App:SigningSecret) is just as unknown.
        using var other = new TestApps.Oidc(connection, accounts, settings: [("App:SigningSecret", new string('x', 32))]);
        Assert.Equal(unknown, await NotFoundBody(await browser.GetAsync(For(other, f.Public, f.Bob))));
    }

    [PostgresFact]
    public async Task SignedResponsesArePrivateSandboxedAndRevalidated()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var response = await browser.GetAsync(For(app, f.Public, f.Bob));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Private);
        Assert.False(cache.NoStore || cache.Public);
        Assert.True(cache.NoCache);
        Assert.Null(cache.MaxAge);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("default-src 'none'; sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("inline", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        var stored = (await db.MediaBlobs.AsNoTracking().SingleAsync(b => b.MediaId == f.Public)).Bytes;
        Assert.Equal(stored, await response.Content.ReadAsByteArrayAsync());

        // A conditional request is answered 304 only after the same access check.
        var etag = response.Headers.ETag!;
        using var revalidate = new HttpRequestMessage(HttpMethod.Get, For(app, f.Public, f.Bob));
        revalidate.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await browser.SendAsync(revalidate)).StatusCode);
        using var blocked = new HttpRequestMessage(HttpMethod.Get, For(app, f.Public, f.Erin));
        blocked.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(blocked)).StatusCode);
    }

    [PostgresFact]
    public async Task ExistingSignedAndUnsignedLinksRecheckVisibilityBeforeAnsweringConditionalRequests()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts, "public");
        using var browser = app.Client();
        var id = (await db.MediaObjects.AsNoTracking().SingleAsync(m => m.Id == f.Public)).PostId!.Value;
        var links = new[] { For(app, f.Public, f.Bob), For(app, f.Public, null) };
        var prior = await browser.GetAsync(links[0]);
        prior.EnsureSuccessStatusCode();
        foreach (var hidden in new[] { true, true, false })
        {
            accounts.Decide("post", id.ToString(), hidden);
            await app.Services.RunAccountsJobs();
            foreach (var link in links)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, link);
                request.Headers.IfNoneMatch.Add(prior.Headers.ETag!);
                var response = await browser.SendAsync(request);
                Assert.Equal(hidden ? HttpStatusCode.NotFound : HttpStatusCode.NotModified, response.StatusCode);
            }
        }
    }

    [PostgresFact]
    public async Task OnAPublicInstanceAnonymousReadsPublicImagesUnsignedAndNothingElse()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts, "public");
        using var browser = app.Client();

        var response = await browser.GetAsync(MediaUrls.Unsigned(f.Public));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.Public && response.Headers.CacheControl.NoCache, response.Headers.CacheControl.ToString());
        Assert.Equal("default-src 'none'; sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        using (var revalidate = new HttpRequestMessage(HttpMethod.Get, MediaUrls.Unsigned(f.Public)))
        {
            revalidate.Headers.IfNoneMatch.Add(response.Headers.ETag!);
            Assert.Equal(HttpStatusCode.NotModified, (await browser.SendAsync(revalidate)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(Signed(app, f.Public, "0", DateTimeOffset.UtcNow.AddMinutes(10)))).StatusCode);
        foreach (var media in new[] { f.TeamOnly, f.Draft, f.Hidden, f.Deleted, f.Loose })
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(MediaUrls.Unsigned(media))).StatusCode);

        // What anonymous gets in the API is the unsigned URL, and once the post is gone the revalidation fails.
        var post = await (await browser.GetAsync($"/api/posts/{(await db.MediaObjects.SingleAsync(m => m.Id == f.Public)).PostId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(MediaUrls.Unsigned(f.Public), post.GetProperty("post").GetProperty("media")[0].GetProperty("url").GetString());
        await social.Send(new DeletePostCommand(f.Alice, (await db.MediaObjects.SingleAsync(m => m.Id == f.Public)).PostId!.Value));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(MediaUrls.Unsigned(f.Public))).StatusCode);
    }

    [PostgresFact]
    public async Task TheApiHandsEachViewerUrlsThatWorkOnlyForThem()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var bob = app.Client("bob");
        using var browser = app.Client();
        var postId = (await db.MediaObjects.SingleAsync(m => m.Id == f.Public)).PostId;
        var post = (await bob.GetFromJsonAsync<JsonElement>($"/api/posts/{postId}")).GetProperty("post");
        var image = post.GetProperty("media")[0];
        Assert.Equal("Red and blue", image.GetProperty("altText").GetString());
        var url = image.GetProperty("url").GetString()!;
        Assert.Contains($"v={f.Bob.Require()}", url);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(url)).StatusCode);
        // The URL stands for bob whoever holds it, so it ends with bob's access: here, alice blocking him.
        await social.Relate(f.Alice, f.Bob.Require(), "block", true);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);
    }

    [PostgresFact]
    public async Task AgentUrlsFollowTheirCredentialTheAgentsMembershipAndScopes()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var agent = await social.CreateAgent(f.Alice, f.Team.Slug, new("research-bot", "Research bot"));
        var poster = await social.CreateCredential(f.Alice, f.Team.Slug, agent.Id, new("Post", ["read", "post"]));
        var actor = (await social.AuthenticateAgent(poster.Token))!;
        var teamDraftImage = await social.Send(new UploadMediaCommand(f.Alice, Png(), null, null));
        await social.CreatePost(f.Alice, new(f.Team.ExternalId, "Team draft", "Plan", "article", "team", "draft") { MediaIds = [teamDraftImage.Id] }, null);

        var team = For(app, f.TeamOnly, actor);
        var draft = For(app, teamDraftImage.Id, actor);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(team)).StatusCode);
        // A team article draft is editable only with the article scope (ContentAccess.CanEditPost). URLs are bound to the
        // credential they were made through, so another credential's scope doesn't widen them.
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(draft)).StatusCode);
        var writer = await social.CreateCredential(f.Alice, f.Team.Slug, agent.Id, new("Article", ["read", "article"]));
        var writerActor = (await social.AuthenticateAgent(writer.Token))!;
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(draft)).StatusCode);
        var writerDraft = For(app, teamDraftImage.Id, writerActor);
        var writerTeam = For(app, f.TeamOnly, writerActor);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(writerDraft)).StatusCode);

        // Revoking a credential ends what was signed through it, at once, whatever else the agent holds; removing the agent
        // from the team ends the rest.
        await social.RevokeCredential(f.Alice, f.Team.Slug, agent.Id, poster.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(team)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(writerTeam)).StatusCode);
        await social.CreateCredential(f.Alice, f.Team.Slug, agent.Id, new("Again", ["read"]));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(team)).StatusCode);
        await social.Send(new RemoveAgentCommand(f.Alice, f.Team.Slug, agent.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(writerTeam)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(writerDraft)).StatusCode);
    }

    [PostgresFact]
    public async Task AQuoteMayBeJustAnImageWhichFollowsTheQuotesAudience()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts);
        using var browser = app.Client();
        var teamPost = (await db.MediaObjects.SingleAsync(m => m.Id == f.TeamOnly)).PostId!.Value;
        var image = await social.Send(new UploadMediaCommand(f.Alice, Png(), "Our chart", null));
        // Quoting team-only content makes the quote team-only (as replies do), and its image with it.
        var quote = await social.CreatePost(f.Alice, new(f.Team.ExternalId, "") { QuoteOfId = teamPost, MediaIds = [image.Id] }, null);
        Assert.Equal(("team", ""), (quote.Audience, quote.Body));
        Assert.Equal(image.Id, Assert.Single(quote.Media).Id);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(For(app, image.Id, f.Carol))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(For(app, image.Id, f.Bob))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(For(app, image.Id, f.Mallory))).StatusCode);
        // Without an image, a quote still needs its text.
        var publicPost = (await db.MediaObjects.SingleAsync(m => m.Id == f.Public)).PostId!.Value;
        Assert.Equal(400, (await Assert.ThrowsAsync<RuleException>(() => social.CreatePost(f.Bob, new(f.Bob.Require(), "") { QuoteOfId = publicPost }, null))).Status);
        // The quoted post's images come with its embed, signed for the viewer of the quote.
        var bobsImage = await social.Send(new UploadMediaCommand(f.Bob, Png(), null, null));
        var bobsQuote = await social.CreatePost(f.Bob, new(f.Bob.Require(), "Look") { QuoteOfId = publicPost, MediaIds = [bobsImage.Id] }, null);
        var seenByMallory = (await social.PostDetail(f.Mallory, bobsQuote.Id)).Post;
        var embedded = Assert.Single(seenByMallory.Quote!.Post!.Media);
        Assert.Contains($"v={f.Mallory.Require()}", embedded.Url);
    }

    // The plan's monthly_delivery_mb: everybody else stops there, the workspace's members at twice as much.
    [PostgresFact]
    public async Task TheMonthsDownloadsStopVisitorsFirst()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts, "public");
        using var browser = app.Client();
        await PlanWith("monthly_delivery_mb", 1);
        var bytes = await db.MediaObjects.Where(m => m.Id == f.Public).Select(m => m.ByteLength).SingleAsync();
        async Task Downloaded(long most) => await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "DownloadUsage" VALUES ({f.Alice.Require()}, {new DateOnly(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1)}, {most})
            ON CONFLICT ("WorkspaceId", "Month") DO UPDATE SET "Bytes" = EXCLUDED."Bytes"
            """);

        await Downloaded(1024 * 1024 - bytes);
        var first = await browser.GetAsync(For(app, f.Public, null));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(For(app, f.Public, f.Alice))).StatusCode);
        // A missing blob would fail the request if either refusal or revalidation opened it.
        await db.MediaBlobs.Where(b => b.MediaId == f.Public).ExecuteDeleteAsync();
        var refused = await browser.GetAsync(For(app, f.Public, f.Bob));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("download-limit", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        // A browser that has it asks again and is sent nothing, so nothing counts.
        using var again = new HttpRequestMessage(HttpMethod.Get, For(app, f.Public, null)) { Headers = { IfNoneMatch = { first.Headers.ETag! } } };
        Assert.Equal(HttpStatusCode.NotModified, (await browser.SendAsync(again)).StatusCode);

        Assert.True((await social.Send(new GetFilesUsageQuery(f.Alice, "alice"))).DownloadedBytes >= 1024 * 1024 + bytes);
    }

    // Without the limit in the plan, one visitor stops at RateLimits:VisitorDownloadsMb. Nobody else does.
    [PostgresFact]
    public async Task OneVisitorHasAShareOfWhatHasNoLimit()
    {
        var f = await Seed();
        using var app = new TestApps.Oidc(connection, accounts, "public", ("RateLimits:VisitorDownloadsMb", "512"));
        using var browser = app.Client();
        await PlanWith("monthly_delivery_mb", null);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(For(app, f.Public, null))).StatusCode);
        while (app.Services.GetRequiredService<VisitorShares>().TryTake("unknown", f.Alice.Require(), null, 1024)) { }
        var refused = await browser.GetAsync(For(app, f.Public, null));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("rate-limited", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(For(app, f.Public, f.Alice))).StatusCode);
    }

    [PostgresFact]
    public async Task UploadsAndAltTextOverHttp()
    {
        using var app = new TestApps.Oidc(connection, accounts, "public", ("Media:MaxImageBytes", "200000"));
        using var alice = app.Client("alice", "Alice");
        using var anonymous = app.Client();
        static MultipartFormDataContent Form(byte[] bytes, string? altText = null)
        {
            var form = new MultipartFormDataContent { { new ByteArrayContent(bytes) { Headers = { ContentType = new("application/octet-stream") } }, "file", "photo.jpg" } };
            if (altText is not null) form.Add(new StringContent(altText), "altText");
            return form;
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/media", Form(Png()))).StatusCode);
        var created = await alice.PostAsync("/api/media", Form(JpegWithExif(40, 20, 6), "Rotated"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var media = (await created.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal(("image/jpeg", 20, 40, "Rotated"), (media.GetProperty("contentType").GetString(), media.GetProperty("width").GetInt32(),
            media.GetProperty("height").GetInt32(), media.GetProperty("altText").GetString()));
        var id = media.GetProperty("id").GetGuid();
        var content = await anonymous.GetAsync(media.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.DoesNotContain(Marker, System.Text.Encoding.ASCII.GetString(await content.Content.ReadAsByteArrayAsync()));
        // Unattached: only its uploader, even on a public instance.
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(MediaUrls.Unsigned(id))).StatusCode);

        var patched = await alice.PatchAsJsonAsync($"/api/media/{id}", new { altText = "Described" });
        Assert.Equal("Described", (await patched.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("altText").GetString());
        var post = await alice.PostAsJsonAsync("/api/posts", new { authorId = (await alice.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("profile").GetProperty("id").GetString()!, body = "", mediaIds = new[] { id } });
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(MediaUrls.Unsigned(id))).StatusCode);

        var tooLarge = await alice.PostAsync("/api/media", Form(new byte[250_000]));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal("file-too-large", (await tooLarge.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PostAsJsonAsync("/api/media", new { file = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PostAsync("/api/media", new MultipartFormDataContent { { new StringContent("x"), "other" } })).StatusCode);
        var unsupported = await alice.PostAsync("/api/media", Form("<svg onload=alert(1)/>"u8.ToArray()));
        Assert.Equal("unsupported-image", (await unsupported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [PostgresFact]
    public async Task AgentsUploadOverHttpAndAttachThroughMcp()
    {
        var alice = await Human("alice");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        var credential = await social.CreateCredential(alice, team.Slug, agent.Id, new("MCP", ["read", "post"]));
        var reader = await social.CreateCredential(alice, team.Slug, agent.Id, new("Read", ["read"]));
        using var app = new TestApps.Oidc(connection, accounts);
        using var http = app.Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential.Token);
        using var readOnly = app.Client();
        readOnly.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", reader.Token);
        using var browser = app.Client();

        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsync("/api/media", new MultipartFormDataContent { { new ByteArrayContent(Png()), "file", "a.png" } })).StatusCode);
        var upload = await http.PostAsync("/api/media", new MultipartFormDataContent { { new ByteArrayContent(Png()), "file", "a.png" }, { new StringContent("Chart"), "altText" } });
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
        var mediaId = (await upload.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var client = await TestApps.ConnectMcp(http);
        var created = await client.CallToolAsync("create_post", new Dictionary<string, object?>
        {
            ["authorId"] = agent.Id.ToString(), ["body"] = "", ["idempotencyKey"] = Guid.NewGuid().ToString(), ["audience"] = "instance", ["mediaIds"] = new[] { mediaId }
        });
        Assert.NotEqual(true, created.IsError);
        var postId = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)created.Content[0]).Text).RootElement.GetProperty("id").GetGuid();
        var read = await client.CallToolAsync("read_post", new Dictionary<string, object?> { ["id"] = postId.ToString() });
        var image = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)read.Content[0]).Text).RootElement.GetProperty("post").GetProperty("media")[0];
        Assert.Equal("Chart", image.GetProperty("altText").GetString());
        var url = image.GetProperty("url").GetString()!;
        Assert.Contains($"v={agent.Id}", url);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(url)).StatusCode);

        // update_post without mediaIds keeps the image; with [] it removes it (and then the text rule applies).
        var kept = await client.CallToolAsync("update_post", new Dictionary<string, object?> { ["id"] = postId.ToString(), ["body"] = "Now with text" });
        Assert.NotEqual(true, kept.IsError);
        Assert.Equal(1, await db.MediaObjects.CountAsync(m => m.PostId == postId && m.DeletedAt == null));
        var cleared = await client.CallToolAsync("update_post", new Dictionary<string, object?> { ["id"] = postId.ToString(), ["body"] = "Text only", ["mediaIds"] = Array.Empty<Guid>() });
        Assert.NotEqual(true, cleared.IsError);
        Assert.Equal(0, await db.MediaObjects.CountAsync(m => m.PostId == postId && m.DeletedAt == null));
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);
    }
}
