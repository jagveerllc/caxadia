using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace Caxadia.Load;

public sealed record Result(string Name, string Scenario, int Requests, double PerSecond, double P50, double P95, double P99, double Max, double Mean,
    int Failures, int Gateway, IReadOnlyDictionary<string, int> Statuses, string? LoadBefore, string? LoadAfter);

// Closed-loop virtual users: each sends its next request as soon as the previous one has been read, for the scenario's
// duration after a warm-up that isn't recorded. A response counts as a gateway error when nginx itself answered
// 502/503/504 with its HTML page (the API's own errors are JSON).
public sealed class Driver(Options options, string[] tokens, Targets targets)
{
    public static readonly string[] Scenarios = ["discover", "following", "thread", "profile", "search", "notifications"];

    private readonly HttpClient http = new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = options.Users + 8,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
    }) { Timeout = TimeSpan.FromSeconds(120) };

    private sealed class Metric
    {
        private readonly List<double> latencies = [];
        private readonly Dictionary<string, int> statuses = [];
        private int gateway;

        public void Add(double milliseconds, int status, bool fromGateway)
        {
            lock (latencies)
            {
                latencies.Add(milliseconds);
                var key = status == 0 ? "exception" : status.ToString();
                statuses[key] = statuses.GetValueOrDefault(key) + 1;
                if (fromGateway) gateway++;
            }
        }

        public Result Summarize(string name, string scenario, double seconds, string? before, string? after)
        {
            var sorted = latencies.Order().ToArray();
            double At(double q) => sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];
            var failures = statuses.Where(s => s.Key is not ("200" or "201" or "204")).Sum(s => s.Value);
            return new Result(name, scenario, sorted.Length, Math.Round(sorted.Length / seconds, 1), Round(At(0.50)), Round(At(0.95)), Round(At(0.99)),
                Round(sorted.LastOrDefault()), Round(sorted.Length == 0 ? 0 : sorted.Average()), failures, gateway, new Dictionary<string, int>(statuses), before, after);
        }

        private static double Round(double value) => Math.Round(value, 1);
    }

    // Every user's sign-in, through the same path as the load: a 200 from /api/me (it also makes the backend fetch the
    // issuer's keys before any timing starts). nginx's own gateway errors are retried a few times, so a run through a
    // flaky proxy (the DNS evidence) still starts and counts them.
    public async Task<string?> Check()
    {
        foreach (var token in tokens)
        {
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, options.App + "/api/me");
                request.Headers.Authorization = new("Bearer", token);
                using var response = await http.SendAsync(request);
                if (response.StatusCode == HttpStatusCode.OK) break;
                var gateway = (int)response.StatusCode is 502 or 503 or 504 && response.Content.Headers.ContentType?.MediaType == "text/html";
                if (gateway && attempt < 10) { await Task.Delay(1000); continue; }
                var body = await response.Content.ReadAsStringAsync();
                return $"GET /api/me answered {(int)response.StatusCode}: {body[..Math.Min(400, body.Length)]}";
            }
        }
        return null;
    }

    public async Task<IReadOnlyList<Result>> Run(string scenario)
    {
        var metrics = new ConcurrentDictionary<string, Metric>();
        foreach (var name in Names(scenario)) metrics[name] = new Metric();
        var warmup = TimeSpan.FromSeconds(options.Warmup);
        var end = warmup + TimeSpan.FromSeconds(options.Duration);
        var before = LoadAverage();
        var clock = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, options.Users).Select(user => Task.Run(async () =>
        {
            var random = new Random(options.Seed * 7919 + user);
            while (clock.Elapsed < end)
            {
                foreach (var (name, path) in Requests(scenario, random))
                {
                    var start = clock.Elapsed;
                    var (status, gateway) = await Send(path, tokens[user]);
                    // Every request that completes after the warm-up counts, so even a scenario slower than the warm-up
                    // has numbers; the last ones may finish after the time is up.
                    if (clock.Elapsed >= warmup) metrics.GetOrAdd(name, _ => new Metric()).Add((clock.Elapsed - start).TotalMilliseconds, status, gateway);
                }
                if (options.ThinkMs > 0) await Task.Delay(options.ThinkMs);
            }
        })));
        var measured = (clock.Elapsed - warmup).TotalSeconds;
        var after = LoadAverage();
        return metrics.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => m.Value.Summarize(m.Key, scenario, measured, before, after)).ToList();
    }

    private static IEnumerable<string> Names(string scenario) => scenario switch
    {
        "profile" => ["profile", "author-feed"],
        "mix" => ["discover", "following", "thread", "profile", "author-feed", "search", "notifications"],
        _ => [scenario],
    };

    private IEnumerable<(string Name, string Path)> Requests(string scenario, Random random)
    {
        switch (scenario)
        {
            case "discover": yield return ("discover", "/api/feed?limit=20"); break;
            case "following": yield return ("following", "/api/feed?feed=following&limit=20"); break;
            case "thread": yield return ("thread", $"/api/posts/{Pick(targets.Threads, random)}"); break;
            case "profile":
                var (id, handle) = Pick(targets.Profiles, random);
                yield return ("profile", $"/api/profiles/{handle}");
                yield return ("author-feed", $"/api/feed?author={id}&limit=20");
                break;
            case "search":
                // Half common words (many matches: the newest 20 of them), half rare ones (a few matches).
                var word = random.Next(2) == 0 ? Pick(targets.CommonWords, random) : Pick(targets.RareWords, random);
                yield return ("search", $"/api/feed?q={Uri.EscapeDataString(word)}&limit=20");
                break;
            case "notifications": yield return ("notifications", "/api/notifications"); break;
            case "mix":
                // A browsing mix: mostly feeds and threads, some profiles, searches and notifications.
                var roll = random.Next(100);
                var pick = roll < 25 ? "discover" : roll < 45 ? "following" : roll < 70 ? "thread" : roll < 82 ? "profile" : roll < 92 ? "notifications" : "search";
                foreach (var request in Requests(pick, random)) yield return request;
                break;
            default: throw new ArgumentException($"Unknown scenario {scenario}.");
        }
    }

    private static T Pick<T>(T[] items, Random random) => items[random.Next(items.Length)];

    private async Task<(int Status, bool Gateway)> Send(string path, string token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, options.App + path);
            request.Headers.Authorization = new("Bearer", token);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead);
            var status = (int)response.StatusCode;
            return (status, status is 502 or 503 or 504 && response.Content.Headers.ContentType?.MediaType == "text/html");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return (0, false);
        }
    }

    // The machine's load average, to report next to the numbers (the machine is shared).
    public static string? LoadAverage()
    {
        try
        {
            if (File.Exists("/proc/loadavg")) return File.ReadAllText("/proc/loadavg").Trim();
            using var process = Process.Start(new ProcessStartInfo("sysctl", "-n vm.loadavg") { RedirectStandardOutput = true });
            var text = process!.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return text.Trim('{', '}', ' ');
        }
        catch (Exception)
        {
            return null;
        }
    }
}
