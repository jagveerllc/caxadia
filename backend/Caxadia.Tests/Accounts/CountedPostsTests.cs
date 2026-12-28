using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests.Accounts;

/// <summary>What is counted, for a person who accepted analytics on the installation's website.</summary>
public sealed class CountedPostsTests : AccountsTest
{
    private const string Stream = "G-ABC1234567";

    [PostgresFact]
    public async Task APostAndAnArticle_CountOnce_WhenTheyArePublished()
    {
        var google = new Google();
        using var app = new TestApps.Oidc(connection, accounts, "private",
            ("Analytics:Enabled", "true"), ("Analytics:Website", "https://example.org"), ("Analytics:MeasurementId", Stream), ("Analytics:ApiSecret", "a_secret-of-the-stream"))
        {
            ConfigureServices = services => services.AddHttpClient("analytics").ConfigurePrimaryHttpMessageHandler(() => google)
        };
        accounts.Accounts["user|ada"] = Claim(Personal(plan: ProPlan));
        using var ada = app.Client("user|ada", "Ada");
        ada.BaseAddress = new Uri(TestApps.PublicUrl);
        ada.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        var end = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds();
        ada.DefaultRequestHeaders.Add("Cookie",
            $"__Host-jv-consent=v1.yes.{end}; __Host-jv-ga=v1.{Stream}.1234.5678.999.{end}; __Host-jv-activation=v1.{Stream}.{end}");
        var authorId = await MyId(ada);

        await Post(ada, new { authorId, body = "Now" });
        var post = $"/api/posts/{await Post(ada, new { authorId, body = "Later", status = "draft" })}";
        await Change(post, new { body = "A little later" });
        await Change(post, new { body = "A little later", status = "published" });
        await Change(post, new { body = "Corrected", status = "published" });
        var article = $"/api/posts/{await Post(ada, new { authorId, kind = "article", title = "Long", body = "Form", status = "draft" })}";
        await Change(article, new { title = "Long", body = "Form", status = "published" });
        await Change(article, new { title = "Long", body = "Another form", status = "published" });

        for (var i = 0; i < 200 && google.Actions.Count < 3; i++) await Task.Delay(10);
        await Task.Delay(100);
        Assert.Equal(["post_created", "post_created", "article_published"], google.Actions);

        async Task Change(string url, object change) => Assert.Equal(HttpStatusCode.OK, (await ada.PatchAsJsonAsync(url, change)).StatusCode);
    }

    private sealed class Google : HttpMessageHandler
    {
        public ConcurrentQueue<string?> Actions { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            foreach (var sent in (await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("events").EnumerateArray())
                Actions.Enqueue(sent.GetProperty("name").GetString());
            return new(HttpStatusCode.NoContent);
        }
    }
}
