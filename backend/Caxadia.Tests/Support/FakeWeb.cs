using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Jobs;
using Caxadia.Infrastructure;
using Jagveer.Platform.Runtime.Outbound;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Caxadia.Tests;

/// <summary>The web that the app's own requests reach in a test: the pages it was given, by address. Any other answers 404.</summary>
public sealed class FakeWeb : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, Task<HttpResponseMessage>>> pages = [];
    public ConcurrentQueue<string> Asked { get; } = [];
    public Func<HttpRequestMessage, Task<HttpResponseMessage>> this[string url] { set => pages[url] = value; }

    public static Func<HttpRequestMessage, Task<HttpResponseMessage>> Html(string html) => _ => Answer(Encoding.UTF8.GetBytes(html), "text/html");
    public static Func<HttpRequestMessage, Task<HttpResponseMessage>> Image(byte[] bytes) => _ => Answer(bytes, "image/png");
    public static Task<HttpResponseMessage> Answer(byte[] body, string type) =>
        Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(body) { Headers = { ContentType = new(type) } } });

    /// <summary>The app's services with this web, over connections of their own.</summary>
    public ServiceProvider Services(string connection, FakeAccounts accounts, TimeProvider? clock = null, IConfiguration? settings = null)
    {
        var services = new ServiceCollection().AddDbContext<CaxadiaDbContext>(o => o.UseNpgsql(connection)).AddScoped<ICaxadiaDbContext>(s => s.GetRequiredService<CaxadiaDbContext>())
            .AddCaxadia(accounts, settings);
        services.AddSingleton(clock ?? TimeProvider.System).AddHttpClient(OutboundHttp.ClientName).ConfigurePrimaryHttpMessageHandler(() => this);
        return services.BuildServiceProvider();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Asked.Enqueue(request.RequestUri!.AbsoluteUri);
        return pages.TryGetValue(request.RequestUri.AbsoluteUri, out var page) ? page(request) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    protected override void Dispose(bool disposing) { }   // Used by several clients
}

public static class JobRuns
{
    /// <summary>One run of a job.</summary>
    public static async Task Run<TJob>(this ServiceProvider services) where TJob : IRecurringJob
    {
        await using var scope = services.CreateAsyncScope();
        await ActivatorUtilities.CreateInstance<TJob>(services).RunAsync(scope.ServiceProvider, default);
    }
}
