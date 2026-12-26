using System.Text.RegularExpressions;
using Npgsql;

namespace Caxadia.Load;

// What the virtual users ask for, sampled from the seeded database so every request hits real data: the users to sign
// in as (the seed's load-NNNNN subjects), threads that have replies, active authors, and search words both common and
// rare in post bodies.
public sealed partial record Targets(
    User[] Users, Guid[] Threads, (string Id, string Handle)[] Profiles, string[] CommonWords, string[] RareWords)
{
    public static async Task<Targets> Sample(string connection, int users, int seed)
    {
        await using var database = NpgsqlDataSource.Create(connection);
        var people = await People(database, "LIKE 'load-%'", ("n", users));
        if (people.Count < users) throw new InvalidOperationException($"Only {people.Count} seeded load users (load-NNNNN); seed the database first or lower --users.");

        // Block sampling (TABLESAMPLE) keeps these cheap on a million posts; a small database falls back to a plain scan.
        var threads = await Sampled(database, seed,
            "SELECT DISTINCT \"ReplyToId\" FROM (SELECT \"ReplyToId\" FROM \"Posts\" {0} WHERE \"ReplyToId\" IS NOT NULL AND \"Audience\" = 'instance' AND \"Status\" = 'published' LIMIT 2000) s LIMIT 500",
            r => r.GetGuid(0));
        var profiles = await Sampled(database, seed,
            "SELECT DISTINCT p.\"Id\", p.\"Handle\" FROM (SELECT \"AuthorId\" FROM \"Posts\" {0} WHERE \"Audience\" = 'instance' AND \"Status\" = 'published' LIMIT 2000) s " +
            "JOIN \"Profiles\" p ON p.\"Id\" = s.\"AuthorId\" WHERE p.\"Kind\" = 'person' AND NOT p.\"Hidden\" LIMIT 500",
            r => (r.GetString(0), r.GetString(1)));
        var bodies = await Sampled(database, seed, "SELECT \"Body\" FROM \"Posts\" {0} WHERE \"Kind\" = 'post' AND \"Status\" = 'published' LIMIT 3000", r => r.GetString(0));
        if (threads.Count == 0 || profiles.Count == 0 || bodies.Count == 0) throw new InvalidOperationException("The database has no published posts to sample.");

        var counts = bodies.SelectMany(b => WordPattern().Matches(b.ToLowerInvariant()).Select(m => m.Value))
            .GroupBy(w => w).Select(g => (Word: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Word, StringComparer.Ordinal).ToList();
        var common = counts.Take(25).Select(c => c.Word).ToArray();
        var rare = counts.Where(c => c.Count == 1).Select(c => c.Word).Take(200).ToArray();
        if (rare.Length == 0) rare = counts.TakeLast(50).Select(c => c.Word).ToArray();
        return new Targets(people.ToArray(), threads.ToArray(), profiles.ToArray(), common, rare);
    }

    /// <summary>One seeded human, for a token on request.</summary>
    public static async Task<User?> Person(string connection, string subject)
    {
        await using var database = NpgsqlDataSource.Create(connection);
        return (await People(database, "= @subject", ("n", 1), ("subject", subject))).SingleOrDefault();
    }

    // With the workspaces claim Accounts would put in their token: every workspace they are a member of, with every feature.
    private static Task<List<User>> People(NpgsqlDataSource database, string subject, params (string Name, object Value)[] parameters) =>
        Rows(database, """
            SELECT p."Sub", p."Name", (
                SELECT jsonb_agg(jsonb_build_object('id', w."ProfileId", 'slug', w."Slug", 'name', w."Name", 'kind', w."Kind", 'role', lower(m."Role"), 'v', 1,
                    'products', '{"caxadia": {"tier": "team", "features": ["long_form", "team_publishing", "agent_members", "ai"], "limits": {}, "unlimited": []}}'::jsonb))
                FROM "Memberships" m JOIN "Workspaces" w ON w."Id" = m."WorkspaceId" WHERE m."ProfileId" = p."Id")::text
            FROM "Profiles" p WHERE p."Sub"
            """ + $" {subject} ORDER BY p.\"Sub\" LIMIT @n", r => new User(r.GetString(0), r.GetString(1), r.GetString(2)), parameters);

    [GeneratedRegex("[a-z]{3,}")]
    private static partial Regex WordPattern();

    private static async Task<List<T>> Sampled<T>(NpgsqlDataSource database, int seed, string sql, Func<NpgsqlDataReader, T> read)
    {
        var rows = await Rows(database, string.Format(sql, $"TABLESAMPLE SYSTEM (5) REPEATABLE ({seed})"), read);
        return rows.Count > 0 ? rows : await Rows(database, string.Format(sql, ""), read);
    }

    private static async Task<List<T>> Rows<T>(NpgsqlDataSource database, string sql, Func<NpgsqlDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        await using var command = database.CreateCommand(sql);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(read(reader));
        return rows;
    }
}

/// <summary>A seeded human to sign in as. <paramref name="Workspaces"/> is the <c>workspaces</c> claim, as JSON.</summary>
public sealed record User(string Subject, string Name, string Workspaces);
