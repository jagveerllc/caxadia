using System.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace Caxadia.Seed;

// The dataset, generated table by table and copied in foreign-key order. Profiles are indexed 0..N-1: humans first,
// then team profiles, then agents (two per team). Posts are generated oldest first, so a reply or quote always points at
// an earlier post.
public sealed class Seeder(Options options, NpgsqlDataSource database)
{
    // At scale 1: 50k profiles (500 of them teams, 1,000 agents), 1M posts, 5M reactions, 2M follows.
    private const int BaseProfiles = 50_000, BaseTeams = 500, AgentsPerTeam = 2, BasePosts = 1_000_000, BaseReactions = 5_000_000, BaseFollows = 2_000_000;
    // The load driver signs in as the first of these humans; they get a fuller Following feed and team memberships.
    private const int LoadUsers = 50, LoadUserFollows = 150, NotificationsPerHuman = 20;
    private static readonly TimeSpan Span = TimeSpan.FromDays(365);

    private readonly Random random = new(options.Seed);
    private readonly DateTime now = new(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, DateTimeKind.Utc);
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private int humans, teams, agents, profiles;
    private Guid[] workspaceIds = [], teamWorkspaces = [];
    private string[] profileIds = [], handles = [];   // as Accounts makes them: ws_ for a person or team, agt_ for an agent
    private List<int>[] teamPublishers = [];   // per team: its humans who may publish as it (Owner, Admin, Member)
    private readonly HashSet<long> blocked = [];  // both directions of every block, as Pair(a, b)

    private int posts;
    private Guid[] postIds = [];
    private int[] postAuthor = [];
    private long[] postTicks = [];
    private byte[] postFlags = [];
    private const byte Published = 1, Instance = 2, Article = 4, Reply = 8;
    private List<int>[] humanPosts = [];        // per human: their published instance posts (notification targets)
    private readonly List<int> replies = [];
    private readonly List<(int Post, int Profile)> mentions = [];

    public async Task Run()
    {
        humans = Scaled(BaseProfiles - BaseTeams * (1 + AgentsPerTeam), 60);
        teams = Scaled(BaseTeams, 3);
        agents = teams * AgentsPerTeam;
        profiles = humans + teams + agents;
        posts = Scaled(BasePosts, 1000);
        Console.WriteLine($"Seeding {humans} humans, {teams} teams, {agents} agents, {posts} posts, ~{Scaled(BaseReactions, 1)} reactions, ~{Scaled(BaseFollows, 1)} follows (seed {options.Seed}).");

        await Workspaces();
        await Profiles();
        await Memberships();
        await Relationships();
        await Posts();
        await Revisions();
        await Mentions();
        await Reactions();
        await Notifications();
        if (skipTriggers is true) await Verify();
        Log("ANALYZE");
        await using var analyze = database.CreateCommand("ANALYZE");
        await analyze.ExecuteNonQueryAsync();
    }

    // With the triggers skipped, every foreign key the seed wrote is checked once at the end instead (anti-joins).
    private async Task Verify()
    {
        (string Table, string Column, string Parent)[] keys =
        [
            ("Memberships", "WorkspaceId", "Workspaces"), ("Memberships", "ProfileId", "Authors"),
            ("Mutes", "SourceId", "Authors"), ("Mutes", "TargetId", "Authors"),
            ("Posts", "AuthorId", "Authors"), ("Posts", "WorkspaceId", "Workspaces"),
            ("ArticleRevisions", "PostId", "Posts"), ("Mentions", "PostId", "Posts"), ("Mentions", "ProfileId", "Authors"),
            ("Reactions", "PostId", "Posts"), ("Reactions", "ProfileId", "Authors"),
        ];
        foreach (var (table, column, parent) in keys)
        {
            await using var check = database.CreateCommand(
                $"SELECT count(*) FROM \"{table}\" c WHERE NOT EXISTS (SELECT 1 FROM \"{parent}\" p WHERE p.\"Id\" = c.\"{column}\")");
            var orphans = (long)(await check.ExecuteScalarAsync())!;
            if (orphans > 0) throw new InvalidOperationException($"{orphans} rows of {table}.{column} have no {parent} row.");
        }
        Log("Foreign keys verified");
    }

    // When one profile started to follow, block or mute another: spread over the dataset's time. From the pair, so it uses no
    // draw of the shared generator and a seed's other rows stay as they were.
    private DateTime Since(int source, int target) =>
        now - Span + Span * ((uint)(source * 73856093 ^ target * 19349663) / (double)uint.MaxValue);

    private int Scaled(int count, int minimum) => Math.Max(minimum, (int)Math.Round(count * options.Scale));

    private int Team(int t) => humans + t;
    private int Agent(int t, int k) => humans + teams + t * AgentsPerTeam + k;
    private static long Pair(int a, int b) => (long)a << 32 | (uint)b;

    // Version-4-shaped GUIDs from the seeded generator, so a seed always gives the same ids.
    private static Guid NewId(Random r)
    {
        Span<byte> bytes = stackalloc byte[16];
        r.NextBytes(bytes);
        bytes[7] = (byte)(bytes[7] & 0x0F | 0x40);
        bytes[8] = (byte)(bytes[8] & 0x3F | 0x80);
        return new Guid(bytes);
    }

    // A recent-biased pick from a list ordered oldest first: replies and quotes mostly answer recent posts.
    private int Recent(List<int> list) => list[list.Count - 1 - (int)(list.Count * Math.Pow(random.NextDouble(), 4))];

    private void Log(string step, long rows = -1) =>
        Console.WriteLine($"[{clock.Elapsed.TotalSeconds,6:F0} s] {step}{(rows >= 0 ? $": {rows:N0} rows" : "")}");

    private bool? skipTriggers;

    private async Task Copy(string table, string columns, Action<NpgsqlBinaryImporter> rows)
    {
        await using var connection = await database.OpenConnectionAsync();
        // Foreign-key triggers make COPY about eight times slower (a lookup per row and key). The rows are consistent by
        // construction and Verify() checks every key afterwards, so the triggers are skipped when the role may (a
        // superuser, as the postgres image's POSTGRES_USER is); otherwise they run.
        if (skipTriggers is not false && !options.KeepTriggers)
        {
            try
            {
                await using var replica = new NpgsqlCommand("SET session_replication_role = replica", connection);
                await replica.ExecuteNonQueryAsync();
                skipTriggers = true;
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
            {
                Console.WriteLine("Not a superuser: foreign keys are checked row by row (slower).");
                skipTriggers = false;
            }
        }
        await using var importer = await connection.BeginBinaryImportAsync($"COPY \"{table}\" ({columns}) FROM STDIN (FORMAT BINARY)");
        rows(importer);
        var written = await importer.CompleteAsync();
        Log(table, (long)written);
    }

    private static void Uuid(NpgsqlBinaryImporter w, Guid value) => w.Write(value, NpgsqlDbType.Uuid);
    private static void Uuid(NpgsqlBinaryImporter w, Guid? value) { if (value is { } v) w.Write(v, NpgsqlDbType.Uuid); else w.WriteNull(); }
    private static void None(NpgsqlBinaryImporter w) => w.Write(Array.Empty<string>(), NpgsqlDbType.Array | NpgsqlDbType.Text);
    private static void Text(NpgsqlBinaryImporter w, string? value) { if (value is null) w.WriteNull(); else w.Write(value, NpgsqlDbType.Text); }
    private static void Time(NpgsqlBinaryImporter w, DateTime? value) { if (value is { } v) w.Write(v, NpgsqlDbType.TimestampTz); else w.WriteNull(); }

    public static string Subject(int human) => $"load-{human + 1:D5}";

    private async Task Workspaces()
    {
        profileIds = new string[profiles];
        workspaceIds = new Guid[profiles];
        handles = new string[profiles];
        teamWorkspaces = new Guid[teams];
        for (var i = 0; i < humans; i++)
        {
            workspaceIds[i] = NewId(random);
            profileIds[i] = $"ws_{workspaceIds[i]:N}";
            handles[i] = $"u{i + 1:D5}";
        }
        for (var t = 0; t < teams; t++)
        {
            teamWorkspaces[t] = NewId(random);
            profileIds[Team(t)] = $"ws_{teamWorkspaces[t]:N}";
            workspaceIds[Team(t)] = teamWorkspaces[t];
            handles[Team(t)] = $"team{t + 1:D4}";
            for (var k = 0; k < AgentsPerTeam; k++)
            {
                profileIds[Agent(t, k)] = $"agt_{NewId(random):N}";
                workspaceIds[Agent(t, k)] = teamWorkspaces[t];
                handles[Agent(t, k)] = $"bot{t + 1:D4}-{k + 1}";
            }
        }
        // ProfileId is the workspace's id in Accounts: tools/load names it in its tokens' workspaces claim.
        await Copy("Workspaces", "\"Id\", \"Slug\", \"Name\", \"Kind\", \"ProfileId\", \"Revision\", \"ViewersCanReply\"", w =>
        {
            for (var i = 0; i < humans; i++)
            {
                w.StartRow(); Uuid(w, workspaceIds[i]); Text(w, handles[i]);
                Text(w, "Personal"); Text(w, "personal"); Text(w, profileIds[i]); w.Write(0L, NpgsqlDbType.Bigint); w.Write(false, NpgsqlDbType.Boolean);
            }
            for (var t = 0; t < teams; t++)
            {
                w.StartRow(); Uuid(w, teamWorkspaces[t]); Text(w, handles[Team(t)]);
                Text(w, TeamName(t)); Text(w, "team"); Text(w, profileIds[Team(t)]); w.Write(0L, NpgsqlDbType.Bigint); w.Write(false, NpgsqlDbType.Boolean);
            }
        });
    }

    private static string TeamName(int t) => $"Team {t + 1}";

    private string Kind(int i) => i < humans ? "person" : i < humans + teams ? "team" : "agent";

    // This app's own row for each, and the copy of their profile from Accounts.
    private async Task Profiles()
    {
        var names = new Random(options.Seed + 1);
        await Copy("Authors", "\"Id\", \"Subject\", \"Kind\", \"WorkspaceId\", \"CreatedAt\"", w =>
        {
            for (var i = 0; i < profiles; i++)
            {
                w.StartRow();
                Text(w, profileIds[i]); Text(w, i < humans ? Subject(i) : null); Text(w, Kind(i)); Uuid(w, workspaceIds[i]);
                Time(w, now - Span - TimeSpan.FromDays(30) + TimeSpan.FromMinutes(names.Next(30 * 24 * 60)));
            }
        });
        await Copy("Profiles", "\"Id\", \"Sub\", \"TeamId\", \"Handle\", \"OldHandles\", \"Name\", \"Bio\", \"Links\", \"Kind\", \"Hidden\"", w =>
        {
            for (var i = 0; i < profiles; i++)
            {
                var agent = i - humans - teams;
                var (name, bio) = i < humans ? (Words.PersonName(names), names.Next(3) == 0 ? Words.Sentence(names, 5, 12) : null)
                    : agent < 0 ? (TeamName(i - humans), null)
                    : ($"Bot {agent % AgentsPerTeam + 1} of {TeamName(agent / AgentsPerTeam)}", "Automated posts.");
                w.StartRow();
                Text(w, profileIds[i]); Text(w, i < humans ? Subject(i) : null); Text(w, agent < 0 ? null : profileIds[Team(agent / AgentsPerTeam)]);
                Text(w, handles[i]); None(w); Text(w, name); Text(w, bio); None(w); Text(w, Kind(i)); w.Write(false, NpgsqlDbType.Boolean);
            }
        });
    }

    // Each team's Owner answers for its agents, which publish without asking.
    private async Task AgentSettings(IReadOnlyList<int> owners)
    {
        var channels = new Random(options.Seed + 4);
        await Copy("AgentSettings", "\"AgentId\", \"Approval\", \"DailyPosts\", \"ResponsibleId\", \"ChannelId\"", w =>
        {
            for (var t = 0; t < teams; t++)
                for (var k = 0; k < AgentsPerTeam; k++) { w.StartRow(); Text(w, profileIds[Agent(t, k)]); Text(w, "never"); w.Write(100, NpgsqlDbType.Integer); Text(w, profileIds[owners[t]]); Uuid(w, NewId(channels)); }
        });
    }

    // Every human owns its Personal workspace. Each team has 3-20 humans (an Owner, an Admin from four, the rest mostly
    // Members, some Viewers) and its agents as Members; every load user is in two teams so team-only posts reach them.
    private async Task Memberships()
    {
        var members = new Dictionary<int, string>[teams];
        teamPublishers = new List<int>[teams];
        for (var t = 0; t < teams; t++)
        {
            members[t] = [];
            var size = random.Next(3, 21);
            while (members[t].Count < Math.Min(size, humans))
            {
                var human = random.Next(humans);
                if (members[t].ContainsKey(human)) continue;
                members[t][human] = members[t].Count == 0 ? "Owner" : members[t].Count == 1 && size >= 4 ? "Admin" : random.Next(4) == 0 ? "Viewer" : "Member";
            }
        }
        for (var u = 0; u < Math.Min(LoadUsers, humans); u++)
            for (var joined = 0; joined < 2; joined++)
                members[random.Next(teams)].TryAdd(u, "Member");
        for (var t = 0; t < teams; t++)
            teamPublishers[t] = members[t].Where(m => m.Value != "Viewer").Select(m => m.Key).ToList();

        await Copy("Memberships", "\"WorkspaceId\", \"ProfileId\", \"Role\"", w =>
        {
            for (var i = 0; i < humans; i++) { w.StartRow(); Uuid(w, workspaceIds[i]); Text(w, profileIds[i]); Text(w, "Owner"); }
            for (var t = 0; t < teams; t++)
            {
                foreach (var (human, role) in members[t]) { w.StartRow(); Uuid(w, teamWorkspaces[t]); Text(w, profileIds[human]); Text(w, role); }
                for (var k = 0; k < AgentsPerTeam; k++) { w.StartRow(); Uuid(w, teamWorkspaces[t]); Text(w, profileIds[Agent(t, k)]); Text(w, "Member"); }
            }
        });
        await AgentSettings(members.Select(m => m.First(p => p.Value == "Owner").Key).ToList());
    }

    // A few blocks and mutes between other humans than the load users, then follows: the load users follow 150
    // profiles each, the rest a spread around the average that makes the total; targets are skewed so a few profiles
    // are popular. Nobody follows across a block. Blocks and follows are copies from Accounts, mutes are this app's.
    private async Task Relationships()
    {
        var popular = Enumerable.Range(0, profiles).ToArray();
        random.Shuffle(popular);
        await Copy("Mutes", "\"SourceId\", \"TargetId\", \"CreatedAt\"", w =>
        {
            foreach (var (a, b) in Pairs(Math.Max(1, humans / 250))) { w.StartRow(); Text(w, profileIds[a]); Text(w, profileIds[b]); Time(w, Since(a, b)); }
        });
        await Copy("ProfileRelations", "\"SourceId\", \"TargetId\", \"Kind\", \"Since\", \"MadeHere\"", w =>
        {
            void Relation(string kind, int source, int target)
            {
                w.StartRow(); Text(w, profileIds[source]); Text(w, profileIds[target]); Text(w, kind); Time(w, Since(source, target)); w.Write(true, NpgsqlDbType.Boolean);
            }
            foreach (var (a, b) in Pairs(Math.Max(1, humans / 500)))
            {
                blocked.Add(Pair(a, b)); blocked.Add(Pair(b, a));
                Relation("block", a, b);
            }
            var loadUsers = Math.Min(LoadUsers, humans);
            var average = Math.Max(1.0, (Scaled(BaseFollows, 1) - loadUsers * (double)LoadUserFollows) / Math.Max(1, humans - loadUsers));
            var targets = new HashSet<int>();
            for (var source = 0; source < humans; source++)
            {
                var degree = source < loadUsers ? LoadUserFollows : (int)Math.Round(average * (0.2 + 1.6 * random.NextDouble()));
                degree = Math.Min(degree, profiles - 1);
                targets.Clear();
                for (var attempts = 0; targets.Count < degree && attempts < degree * 20; attempts++)
                {
                    var target = popular[(int)(profiles * Math.Pow(random.NextDouble(), 2.5))];
                    if (target == source || blocked.Contains(Pair(source, target)) || !targets.Add(target)) continue;
                    Relation("follow", source, target);
                }
            }
        });
    }

    // Different pairs of humans, none of them a load user.
    private IEnumerable<(int A, int B)> Pairs(int count)
    {
        var others = Math.Max(1, humans - LoadUsers);
        var made = new HashSet<long>();
        while (made.Count < count)
        {
            var (a, b) = (LoadUsers + random.Next(others), LoadUsers + random.Next(others));
            if (a != b && a < humans && b < humans && made.Add(Pair(a, b))) yield return (a, b);
        }
    }

    // The per-post generator: a post's text depends only on its index, so the revisions pass makes the same text again.
    private Random PostRandom(int post) => new(unchecked(options.Seed * 1_000_003 + post));

    // Title and body of a post; for human posts to the instance, sometimes one or two @mentions of other humans (never
    // across a block, so every mention row is one the author's readers could see).
    private (string? Title, string Body, List<int> Mentioned) Content(int post, bool article, bool mentionable)
    {
        var r = PostRandom(post);
        var mentioned = new List<int>();
        if (mentionable && r.Next(12) == 0)
        {
            var count = r.Next(1, 3);
            for (var attempt = 0; mentioned.Count < count && attempt < 10; attempt++)
            {
                var human = r.Next(humans);
                if (human != postAuthor[post] && !mentioned.Contains(human) && !blocked.Contains(Pair(postAuthor[post], human))) mentioned.Add(human);
            }
        }
        var names = mentioned.Select(m => handles[m]).ToList();
        return article ? (Words.Title(r), Words.Article(r, names), mentioned) : (null, Words.ShortPost(r, names), mentioned);
    }

    private async Task Posts()
    {
        postIds = new Guid[posts];
        postAuthor = new int[posts];
        postTicks = new long[posts];
        postFlags = new byte[posts];
        humanPosts = Enumerable.Range(0, humans).Select(_ => new List<int>()).ToArray();
        var authors = Enumerable.Range(0, humans).ToArray();
        random.Shuffle(authors);
        var instancePublished = new List<int>();
        var teamPublished = Enumerable.Range(0, teams).Select(_ => new List<int>()).ToArray();
        var start = now - Span;
        var step = Span.Ticks / posts;

        await Copy("Posts", "\"Id\", \"AuthorId\", \"ActorId\", \"WorkspaceId\", \"Body\", \"Title\", \"Kind\", \"Audience\", \"Status\", \"ReplyToId\", " +
                            "\"CreatedAt\", \"UpdatedAt\", \"PublishedAt\", \"HiddenAt\", \"DeletedAt\", \"IdempotencyKey\", \"RequestHash\", \"QuoteOfId\", \"Slug\", \"ReplyPolicy\", \"QuotePolicy\"", w =>
        {
            for (var i = 0; i < posts; i++)
            {
                postIds[i] = NewId(random);
                postTicks[i] = start.Ticks + i * step + random.NextInt64(step);
                var u = random.NextDouble();
                int author, actor;
                int? team = null, replyTo = null, quoteOf = null;
                var article = false;
                var draft = false;
                var human = authors[(int)(humans * Math.Pow(random.NextDouble(), 2.0))];
                if (u < 0.02) { author = actor = human; article = draft = true; }                   // a draft article
                else if (u < 0.09)                                                                     // a team's post: 5% team-only, 2% public
                {
                    var t = random.Next(teams);
                    var asAgent = random.Next(10) < 4;
                    author = asAgent ? Agent(t, random.Next(AgentsPerTeam)) : Team(t);
                    actor = asAgent || teamPublishers[t].Count == 0 ? author : teamPublishers[t][random.Next(teamPublishers[t].Count)];
                    if (u < 0.07)
                    {
                        team = t;
                        if (random.Next(10) < 3 && teamPublished[t].Count > 0) replyTo = Recent(teamPublished[t]);
                    }
                    article = replyTo is null && random.Next(100) < (team is null ? 15 : 10);
                }
                else
                {
                    author = actor = human;
                    if (u < 0.29 && instancePublished.Count > 0) replyTo = Recent(instancePublished);
                    else if (u < 0.32 && instancePublished.Count > 0) quoteOf = Recent(instancePublished);
                    else if (u < 0.40) article = true;
                }

                postAuthor[i] = author;
                var flags = (byte)((draft ? 0 : Published) | (team is null ? Instance : 0) | (article ? Article : 0) | (replyTo is null ? 0 : Reply));
                postFlags[i] = flags;
                var (title, body, mentioned) = Content(i, article, author < humans && team is null && !draft);
                foreach (var m in mentioned) mentions.Add((i, m));
                if (!draft)
                {
                    if (team is { } t) teamPublished[t].Add(i);
                    else instancePublished.Add(i);
                    if (team is null && author < humans) humanPosts[author].Add(i);
                    if (replyTo is not null && team is null) replies.Add(i);
                }

                var at = new DateTime(postTicks[i], DateTimeKind.Utc);
                w.StartRow();
                Uuid(w, postIds[i]); Text(w, profileIds[author]); Text(w, profileIds[actor]); Uuid(w, workspaceIds[author]);
                Text(w, body); Text(w, title); Text(w, article ? "article" : "post"); Text(w, team is null ? "instance" : "team");
                Text(w, draft ? "draft" : "published"); Uuid(w, replyTo is { } parent ? postIds[parent] : null);
                Time(w, at); Time(w, at); Time(w, draft ? null : at); Time(w, null); Time(w, null); Text(w, null); Text(w, null);
                Uuid(w, quoteOf is { } quoted ? postIds[quoted] : null);
                Text(w, article && !draft ? Words.Slug(title!, i) : null); Text(w, "anyone"); Text(w, "anyone");
                if ((i + 1) % 200_000 == 0) Log($"Posts: {i + 1:N0} generated");
            }
        });
    }

    // Every article has its first revision, as ArticleSaves records it on create (published once it went live).
    private async Task Revisions() =>
        await Copy("ArticleRevisions", "\"Id\", \"PostId\", \"Number\", \"Title\", \"Body\", \"ActorId\", \"CreatedAt\", \"Published\", \"ImageCount\"", w =>
        {
            var ids = new Random(options.Seed + 2);
            for (var i = 0; i < posts; i++)
            {
                if ((postFlags[i] & Article) == 0) continue;
                var draft = (postFlags[i] & Published) == 0;
                var (title, body, _) = Content(i, true, postAuthor[i] < humans && (postFlags[i] & Instance) != 0 && !draft);
                w.StartRow();
                Uuid(w, NewId(ids)); Uuid(w, postIds[i]); w.Write(1, NpgsqlDbType.Integer); Text(w, title); Text(w, body);
                Text(w, profileIds[postAuthor[i]]); Time(w, new DateTime(postTicks[i], DateTimeKind.Utc)); w.Write(!draft, NpgsqlDbType.Boolean); w.Write(0, NpgsqlDbType.Integer);
            }
        });

    private async Task Mentions() =>
        await Copy("Mentions", "\"PostId\", \"ProfileId\", \"CreatedAt\"", w =>
        {
            foreach (var (post, profile) in mentions)
            {
                w.StartRow(); Uuid(w, postIds[post]); Text(w, profileIds[profile]); Time(w, new DateTime(postTicks[post], DateTimeKind.Utc));
            }
        });

    // Reactions by humans on published instance posts. Each post's share follows a Pareto draw, so a few posts are
    // very popular; 70% likes, 15% reposts, 15% bookmarks, each within three days of the post (never in the future).
    private async Task Reactions()
    {
        var weight = new double[posts];
        var total = 0.0;
        for (var i = 0; i < posts; i++)
        {
            if ((postFlags[i] & (Published | Instance)) != (Published | Instance)) continue;
            weight[i] = 1 / Math.Pow(1 - random.NextDouble(), 1 / 1.4);
            total += weight[i];
        }
        var wanted = (double)Scaled(BaseReactions, 1);
        var cap = Math.Max(1, Math.Min(20_000, humans / 4));
        await Copy("Reactions", "\"ProfileId\", \"PostId\", \"Kind\", \"CreatedAt\"", w =>
        {
            var chosen = new HashSet<int>();
            for (var i = 0; i < posts; i++)
            {
                if (weight[i] == 0) continue;
                var share = wanted * weight[i] / total;
                var count = Math.Min(cap, (int)share + (random.NextDouble() < share % 1 ? 1 : 0));
                chosen.Clear();
                var room = Math.Max(0, Math.Min(TimeSpan.FromDays(3).Ticks, now.Ticks - postTicks[i]));
                while (chosen.Count < count)
                {
                    var human = random.Next(humans);
                    if (!chosen.Add(human)) continue;
                    var roll = random.Next(100);
                    w.StartRow();
                    Text(w, profileIds[human]); Uuid(w, postIds[i]); Text(w, roll < 70 ? "like" : roll < 85 ? "repost" : "bookmark");
                    Time(w, new DateTime(postTicks[i] + (room == 0 ? 0 : random.NextInt64(room)), DateTimeKind.Utc));
                }
            }
        });
    }

    // Twenty notifications per human over the last 60 days, 60% read: follows, likes and reposts of the human's own
    // posts, and replies (pointing at a real reply and its author).
    private async Task Notifications()
    {
        var ids = new Random(options.Seed + 3);
        await Copy("Notifications", "\"Id\", \"RecipientId\", \"ActorId\", \"PostId\", \"Kind\", \"CreatedAt\", \"ReadAt\", \"AddresseeId\"", w =>
        {
            for (var recipient = 0; recipient < humans; recipient++)
            {
                for (var n = 0; n < NotificationsPerHuman; n++)
                {
                    var roll = random.Next(100);
                    int actor;
                    int? post = null;
                    string kind;
                    if (roll >= 35 && roll < 80 && humanPosts[recipient].Count > 0)
                    {
                        post = humanPosts[recipient][random.Next(humanPosts[recipient].Count)];
                        actor = random.Next(humans);
                        kind = random.Next(10) < 7 ? "like" : "repost";
                    }
                    else if (roll >= 80 && replies.Count > 0)
                    {
                        post = replies[random.Next(replies.Count)];
                        actor = postAuthor[post.Value];
                        kind = "reply";
                    }
                    else
                    {
                        actor = random.Next(humans);
                        kind = "follow";
                    }
                    if (actor == recipient || blocked.Contains(Pair(recipient, actor))) continue;
                    var at = now - TimeSpan.FromMinutes(random.Next(60 * 24 * 60));
                    w.StartRow();
                    Uuid(w, NewId(ids)); Text(w, profileIds[recipient]); Text(w, profileIds[actor]); Uuid(w, post is { } p ? postIds[p] : null);
                    Text(w, kind); Time(w, at); Time(w, random.Next(10) < 6 ? at.AddMinutes(random.Next(1, 120)) : null);
                    Text(w, profileIds[recipient]);
                }
            }
        });
    }
}
