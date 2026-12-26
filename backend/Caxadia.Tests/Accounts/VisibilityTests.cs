using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Caxadia.Tests.Accounts;

// A new team exists only for its members until it first publishes to the instance.
public sealed class VisibilityTests : AccountsTest
{
    // Search as a person, and as an assistant with their API key.
    private static async Task<bool> Finds(HttpClient viewer, string handle, HttpClient? key = null)
    {
        static bool Has(JsonElement profiles, string handle) => profiles.EnumerateArray().Any(p => p.GetProperty("handle").GetString() == handle);
        var found = Has((await viewer.GetFromJsonAsync<JsonElement>($"/api/profiles?query={handle[..3]}")).GetProperty("items"), handle);
        if (key is null) return found;
        await using var mcp = await TestApps.ConnectMcp(key);
        var result = await mcp.CallToolAsync("search_profiles", new Dictionary<string, object?> { ["query"] = handle[..3] });
        Assert.NotEqual(true, result.IsError);
        Assert.Equal(found, Has(JsonDocument.Parse(string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text))).RootElement, handle));
        return found;
    }

    [PostgresFact]
    public async Task ProfilesAreListedByKind()
    {
        using var app = App(("Instance:Visibility", "public"));
        var ada = Owner(app);
        await MyId(ada);
        await Agent(ada);
        var mallory = Person(app, "mallory");
        await Post(mallory, new { authorId = await MyId(mallory), body = "Hello" }); // Suggestions leave out the person who asks.
        foreach (var kind in new[] { "person", "team", "agent" })
        {
            var items = (await ada.GetFromJsonAsync<JsonElement>($"/api/profiles?kind={kind}")).GetProperty("items");
            Assert.Equal(kind, Assert.Single(items.EnumerateArray()).GetProperty("kind").GetString());
        }
        Assert.Empty((await app.Client().GetFromJsonAsync<JsonElement>("/api/profiles?kind=team&query=acme")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.GetAsync("/api/profiles?kind=unknown")).StatusCode);
    }

    [PostgresFact]
    public async Task ANewTeam_ExistsOnlyForItsMembers_UntilItFirstPublishesToTheInstance()
    {
        using var app = App(("Instance:Visibility", "public"));
        var (ada, mallory, anonymous) = (Person(app, "ada", Personal(), Team("owner")), Person(app, "mallory"), app.Client());
        var malloryId = await MyId(mallory);
        var malloryKey = app.BearerClient(await PersonalKey(mallory));
        var teamId = await TeamId(ada);
        Assert.True(await Finds(ada, "acme"));

        // For everyone else it answers exactly as a handle or an ID that doesn't exist.
        static async Task<(HttpStatusCode, string?, string?, string?)> Problem(HttpResponseMessage response)
        {
            var body = await Json(response);
            return (response.StatusCode, body.GetProperty("type").GetString(), body.GetProperty("title").GetString(), body.GetProperty("detail").GetString());
        }
        async Task Absent()
        {
            foreach (var viewer in new[] { mallory, anonymous })
            {
                var unknown = await Problem(await viewer.GetAsync("/api/profiles/nosuchteam"));
                Assert.Equal(HttpStatusCode.NotFound, unknown.Item1);
                Assert.Equal(unknown, await Problem(await viewer.GetAsync("/api/profiles/acme")));
                Assert.False(await Finds(viewer, "acme", viewer == mallory ? malloryKey : null));
            }
        }
        async Task<string[]> Mentions(string body) =>
            [.. (await Created(await mallory.PostAsJsonAsync("/api/posts", new { authorId = malloryId, body }))).GetProperty("mentions").EnumerateArray().Select(m => m.GetString()!)];

        await Absent();
        Assert.Empty(await Mentions("Hello @acme"));
        var unknownId = Guid.NewGuid();
        foreach (var kind in new[] { "follow", "block", "mute" })
            Assert.Equal(await Problem(await mallory.PutAsync($"/api/profiles/nosuchteam/{kind}", null)), await Problem(await mallory.PutAsync($"/api/profiles/acme/{kind}", null)));
        Assert.Equal(await Problem(await mallory.PostAsJsonAsync("/api/posts", new { authorId = unknownId, body = "As someone" })),
            await Problem(await mallory.PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "As the team" })));

        // A team-only post doesn't show it.
        await Post(ada, new { authorId = teamId, body = "Members only", audience = "team" });
        await Absent();

        // A post to the instance does, for as long as it is there.
        var first = await Post(ada, new { authorId = teamId, body = "Hello, world" });
        Assert.True(await Finds(mallory, "acme", malloryKey));
        Assert.Equal(["acme"], await Mentions("Hello again @acme"));
        Assert.Equal(HttpStatusCode.NoContent, (await mallory.PutAsync("/api/profiles/acme/mute", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mallory.PostAsJsonAsync("/api/posts", new { authorId = teamId, body = "As the team" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ada.DeleteAsync($"/api/posts/{first}")).StatusCode);
        await Absent();
    }

    [PostgresFact]
    public async Task ATeamsDraftPublishedLater_ShowsTheTeam()
    {
        using var app = App();
        var (ada, mallory) = (Person(app, "ada", Personal(), Team("owner")), Person(app, "mallory"));
        var draft = await Post(ada, new { authorId = await TeamId(ada), kind = "article", title = "Soon", body = "Draft", status = "draft" });
        Assert.Equal(HttpStatusCode.NotFound, (await mallory.GetAsync("/api/profiles/acme")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ada.PatchAsJsonAsync($"/api/posts/{draft}", new { title = "Soon", body = "Out now", status = "published" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mallory.GetAsync("/api/profiles/acme")).StatusCode);
    }

    // An image's address works without a sign-in for a while. What it shows is still checked for the person it was made for.
    [PostgresFact]
    public async Task AnImagesAddress_StopsWorkingForSomeoneWhoLeftTheTeam()
    {
        using var app = App(("Media:SignedUrlMinutes", "1440"));
        var ada = Person(app, "ada", Personal(), Team("owner"));
        var bob = Person(app, "bob", Personal("bob"), Team("member"));
        using var image = new MultipartFormDataContent { { new ByteArrayContent(Media.TestImages.Png()) { Headers = { ContentType = new("image/png") } }, "file", "a.png" } };
        var mediaId = (await Created(await ada.PostAsync("/api/media", image))).GetProperty("id").GetString();
        var post = $"/api/posts/{await Post(ada, new { authorId = await TeamId(ada), body = "Members only", audience = "team", mediaIds = new[] { mediaId } })}";
        var key = app.BearerClient((await MakeKey(bob, "acme")).Secret);
        async Task<string> Address(HttpClient viewer) =>
            (await viewer.GetFromJsonAsync<JsonElement>(post)).GetProperty("post").GetProperty("media")[0].GetProperty("url").GetString()!;
        var (adas, bobs, keys) = (await Address(ada), await Address(bob), await Address(key));
        var browser = app.Client();
        foreach (var address in new[] { adas, bobs, keys }) Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(address)).StatusCode);

        await Workspaces(Person(app, "bob", Personal("bob")));
        foreach (var address in new[] { bobs, keys }) Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync(adas)).StatusCode);
    }
}
