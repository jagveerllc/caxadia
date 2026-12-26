using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Caxadia.Tests.Articles;

// A private instance's reader surface. The database is unreachable on purpose: these routes
// must answer without looking anything up, so any query would turn the answer into a 500.
public sealed class ReaderPrivateTests
{
    private const string NoDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1";

    private static WebApplicationFactory<Program> App(string visibility) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Production");
        foreach (var (setting, value) in TestApps.Required) b.UseSetting(setting, value);
        b.UseSetting("Instance:Visibility", visibility);
        b.UseSetting("ConnectionStrings:Database", NoDatabase); b.UseSetting("Database:Migrate", "skip");
    });

    private static HttpClient Client(WebApplicationFactory<Program> factory) => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Theory]
    [InlineData("/read/alice/hello-world", "/a/alice/hello-world")]
    [InlineData("/read/Alice/Hello-World", "/a/alice/hello-world")]
    [InlineData("/read/research-team/a-b-c-1", "/a/research-team/a-b-c-1")]
    public async Task ReaderUrlsRedirectIntoTheAppWithoutALookup(string path, string location)
    {
        using var factory = App("private");
        using var http = Client(factory);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            var response = await http.SendAsync(new HttpRequestMessage(method, path));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(location, response.Headers.Location?.OriginalString);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Empty(await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("/read/al/x")]
    [InlineData("/read/alice/not%20a%20slug")]
    [InlineData("/read/alice/a--b")]
    [InlineData("/read/%2F%2Fevil.example/x")]
    [InlineData("/read/alice")]
    [InlineData("/read/alice/hello/extra")]
    [InlineData("/sitemap.xml")]
    [InlineData("/read/feed.atom")]
    [InlineData("/read/alice/feed.atom")]
    public async Task EverythingElseIsTheNotFoundPage(string path)
    {
        using var factory = App("private");
        using var http = Client(factory);
        var response = await http.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("noindex", response.Headers.GetValues("X-Robots-Tag").Single());
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(await (await http.GetAsync("/read/zzz/missing/x")).Content.ReadAsStringAsync(), body);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">", body);
        Assert.DoesNotContain("og:", body);
    }

    [Fact]
    public async Task RobotsDisallowsEverythingAndTheStylesheetIsServed()
    {
        using var factory = App("private");
        using var http = Client(factory);
        var robots = await http.GetAsync("/robots.txt");
        Assert.Equal(HttpStatusCode.OK, robots.StatusCode);
        Assert.Equal("User-agent: *\nDisallow: /\n", await robots.Content.ReadAsStringAsync());
        Assert.Equal("text/plain", robots.Content.Headers.ContentType?.MediaType);

        var css = await http.GetAsync("/read/reader.css");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(css.Headers.ETag);
        var again = new HttpRequestMessage(HttpMethod.Get, "/read/reader.css");
        again.Headers.IfNoneMatch.Add(css.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await http.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task APublicInstanceDoesLookUp()
    {
        // The control for the tests above: with the same unreachable database, a public instance's reader page fails,
        // because it queries. So a private instance's 302 really involved no query.
        using var factory = App("public");
        using var http = Client(factory);
        Assert.Equal(HttpStatusCode.InternalServerError, (await http.GetAsync("/read/alice/hello-world")).StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, (await http.GetAsync("/sitemap.xml")).StatusCode);
        Assert.Contains($"Sitemap: {TestApps.PublicUrl}/sitemap.xml", await (await http.GetAsync("/robots.txt")).Content.ReadAsStringAsync());
    }
}
