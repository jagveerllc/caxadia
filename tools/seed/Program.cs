// Fills a migrated, empty Caxadia database with a large synthetic dataset for load tests
// (docs/performance.md): humans with Personal workspaces, teams with members and agents, posts, articles (with their
// first revision), drafts, team-only posts, replies, quotes, mentions, reactions, follows, a few blocks and mutes, and
// notifications. Deterministic for a given --seed and --scale. Rows go in with binary COPY; foreign keys are checked
// once at the end (or row by row with --keep-triggers, or when the role isn't a superuser).
//
//   dotnet run -c Release -- --db 'Host=localhost;Port=17981;Database=caxadia;Username=caxadia;Password=caxadia'
//       [--scale 1] [--seed 42] [--force] [--keep-triggers]
//
// Humans are signed in by subject: human n (from 1) has subject load-{n:D5} and handle u{n:D5}, so a load driver can
// act as the first N of them through any OIDC issuer the backend trusts.
using System.Diagnostics;
using System.Globalization;
using Caxadia.Seed;
using Npgsql;

var options = Options.Parse(args);
if (options is null) return 2;

var builder = new NpgsqlConnectionStringBuilder(options.Connection) { CommandTimeout = 0 };
await using var database = NpgsqlDataSource.Create(builder.ConnectionString);
await using (var count = database.CreateCommand("SELECT count(*) FROM \"Profiles\""))
{
    var existing = (long)(await count.ExecuteScalarAsync())!;
    if (existing > 0 && !options.Force)
    {
        Console.Error.WriteLine($"Profiles already has {existing} rows; refusing to seed (pass --force to add to them anyway).");
        return 1;
    }
}

var clock = Stopwatch.StartNew();
await new Seeder(options, database).Run();
Console.WriteLine($"Done in {clock.Elapsed.TotalSeconds:F0} s.");
return 0;

public sealed record Options(string Connection, double Scale, int Seed, bool Force, bool KeepTriggers)
{
    public static Options? Parse(string[] args)
    {
        string? connection = Environment.GetEnvironmentVariable("CAXADIA_SEED_DATABASE");
        double scale = 1;
        var seed = 42;
        var force = false;
        var keepTriggers = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--db": connection = args[++i]; break;
                case "--scale": scale = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--seed": seed = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--force": force = true; break;
                case "--keep-triggers": keepTriggers = true; break;
                default:
                    Console.Error.WriteLine($"Unknown argument {args[i]}.");
                    connection = null;
                    i = args.Length;
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(connection) || scale <= 0)
        {
            Console.Error.WriteLine("usage: Caxadia.Seed --db <connection string> [--scale 1] [--seed 42] [--force] [--keep-triggers]  (or CAXADIA_SEED_DATABASE)");
            return null;
        }
        return new Options(connection, scale, seed, force, keepTriggers);
    }
}
