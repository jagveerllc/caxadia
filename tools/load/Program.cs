// Load driver for docs/performance.md: N virtual users, each signed in as a seeded human through a
// built-in OIDC issuer, run each scenario (Discover, Following, a thread, a profile and its posts, search,
// notifications, or a browsing mix) for a fixed time and report p50/p95/p99 per request kind, plus nginx's own gateway
// errors. The backend must trust the issuer:
//
//   Accounts__Issuer=http://host.docker.internal:17988
//   ASPNETCORE_ENVIRONMENT=Development   (an http:// issuer is refused otherwise)
//
//   dotnet run -c Release -- --app http://localhost:17984 --db '<connection string>' [--users 50] [--duration 30]
//       [--warmup 5] [--scenarios discover,following,...|mix] [--out results.json] [--label before]
//       [--issuer-url http://host.docker.internal:17988] [--issuer-port 17988] [--issuer-bind 0.0.0.0] [--issuer-only]
//       [--key-file $TMPDIR/caxadia-load/issuer-key.pem] [--think-ms 0] [--seed 7]
using System.Globalization;
using System.Text;
using System.Text.Json;
using Caxadia.Load;

var options = Options.Parse(args);
if (options is null) return 2;

var issuer = new Issuer(options.IssuerUrl, options.KeyFile);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
builder.WebHost.UseUrls($"http://{options.IssuerBind}:{options.IssuerPort}");
builder.Logging.ClearProviders();
var app = builder.Build();
app.MapGet("/.well-known/openid-configuration", () => Results.Json(issuer.Discovery()));
app.MapGet("/jwks", () => Results.Text(issuer.Jwks(), "application/json"));
// With --issuer-only, a token for one seeded human, for manual requests (curl) against the backend under test.
if (options.IssuerOnly)
    app.MapGet("/token/{subject}", async (string subject) =>
        await Targets.Person(options.Database!, subject) is { } user ? Results.Text(issuer.Token(user, TimeSpan.FromHours(4))) : Results.NotFound());
await app.StartAsync();
Console.WriteLine($"Issuer {options.IssuerUrl} listening on {options.IssuerBind}:{options.IssuerPort}.");
if (options.IssuerOnly)
{
    await app.WaitForShutdownAsync();
    return 0;
}

try
{
    var targets = await Targets.Sample(options.Database!, options.Users, options.Seed);
    Console.WriteLine($"Targets: {targets.Users.Length} users, {targets.Threads.Length} threads, {targets.Profiles.Length} profiles, " +
                      $"{targets.CommonWords.Length} common and {targets.RareWords.Length} rare search words.");
    var tokens = targets.Users.Select(u => issuer.Token(u, TimeSpan.FromHours(4))).ToArray();
    var driver = new Driver(options, tokens, targets);
    if (await driver.Check() is { } failure)
    {
        Console.Error.WriteLine($"Sign-in check failed: {failure}");
        return 1;
    }

    var results = new List<Result>();
    foreach (var scenario in options.Scenarios)
    {
        Console.WriteLine($"{scenario}: {options.Users} users, {options.Warmup} s warm-up, {options.Duration} s measured...");
        var scenarioResults = await driver.Run(scenario);
        results.AddRange(scenarioResults);
        foreach (var r in scenarioResults)
            Console.WriteLine($"  {r.Name}: {r.Requests} requests, p50 {r.P50} ms, p95 {r.P95} ms, p99 {r.P99} ms, failures {r.Failures}, gateway {r.Gateway}");
    }

    Console.WriteLine();
    Console.WriteLine(Table(results));
    if (options.Out is { } path)
    {
        var report = new
        {
            options.Label, options.App, options.Users, options.Duration, options.Warmup, options.ThinkMs,
            At = DateTimeOffset.UtcNow, Processors = Environment.ProcessorCount, Results = results,
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine($"Wrote {path}.");
    }
    return results.Any(r => r.Gateway > 0) ? 3 : 0;
}
finally
{
    await app.StopAsync();
}

static string Table(IEnumerable<Result> results)
{
    var text = new StringBuilder();
    text.AppendLine("| Request | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | non-2xx | nginx 5xx | Statuses | Load before → after |");
    text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|");
    foreach (var r in results)
        text.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"| {r.Name} | {r.Requests} | {r.PerSecond} | {r.P50} | {r.P95} | {r.P99} | {r.Max} | {r.Failures} | {r.Gateway} | " +
            $"{string.Join(", ", r.Statuses.OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value}"))} | {r.LoadBefore} → {r.LoadAfter} |"));
    return text.ToString();
}

public sealed record Options(
    string App, string? Database, int Users, int Duration, int Warmup, string[] Scenarios, string? Out, string? Label,
    string IssuerUrl, int IssuerPort, string IssuerBind, bool IssuerOnly, int ThinkMs, int Seed, string KeyFile)
{
    public static Options? Parse(string[] args)
    {
        var o = new Options("http://localhost:17984", Environment.GetEnvironmentVariable("CAXADIA_LOAD_DATABASE"), 50, 30, 5, Driver.Scenarios, null, null,
            "http://host.docker.internal:17988", 17988, "0.0.0.0", false, 0, 7,
            Path.Combine(Path.GetTempPath(), "caxadia-load", "issuer-key.pem"));
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            int Number() => int.Parse(Next(), CultureInfo.InvariantCulture);
            o = args[i] switch
            {
                "--app" => o with { App = Next().TrimEnd('/') },
                "--db" => o with { Database = Next() },
                "--users" => o with { Users = Number() },
                "--duration" => o with { Duration = Number() },
                "--warmup" => o with { Warmup = Number() },
                "--scenarios" => o with { Scenarios = Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) },
                "--mix" => o with { Scenarios = ["mix"] },
                "--out" => o with { Out = Next() },
                "--label" => o with { Label = Next() },
                "--issuer-url" => o with { IssuerUrl = Next() },
                "--issuer-port" => o with { IssuerPort = Number() },
                "--issuer-bind" => o with { IssuerBind = Next() },
                "--issuer-only" => o with { IssuerOnly = true },
                "--think-ms" => o with { ThinkMs = Number() },
                "--seed" => o with { Seed = Number() },
                "--key-file" => o with { KeyFile = Next() },
                _ => throw new ArgumentException($"Unknown argument {args[i]}."),
            };
        }
        var unknown = o.Scenarios.Where(s => s != "mix" && !Driver.Scenarios.Contains(s)).ToList();
        if (unknown.Count > 0 || o.Users < 1 || o.Duration < 1 || string.IsNullOrWhiteSpace(o.Database))
        {
            Console.Error.WriteLine("usage: Caxadia.Load --app <url> --db <connection string> [--users 50] [--duration 30] [--warmup 5] " +
                                    $"[--scenarios {string.Join(',', Driver.Scenarios)}|mix] [--mix] [--out file.json] [--label text] " +
                                    "[--issuer-url url] [--issuer-port 17988] [--issuer-bind 0.0.0.0] [--issuer-only] [--key-file pem] [--think-ms 0] [--seed 7]");
            return null;
        }
        return o;
    }
}
