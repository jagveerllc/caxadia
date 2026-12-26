using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Caxadia.Application;
using Caxadia.Application.Keys;
using Caxadia.Infrastructure;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Caxadia.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES"))) Skip = "Set CAXADIA_TEST_POSTGRES to run PostgreSQL integration tests."; }
}

public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute() { if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES"))) Skip = "Set CAXADIA_TEST_POSTGRES to run PostgreSQL integration tests."; }
}

// Each test gets its own database (caxadia_test_<uuid>) with the real migrations applied, dropped afterwards.
public abstract class PostgresTest : IAsyncLifetime
{
    private readonly string name = "caxadia_test_" + Guid.NewGuid().ToString("N");
    private string? admin;
    protected string connection = "";
    protected CaxadiaDbContext db = null!;
    protected SocialHandlers social = null!;
    protected readonly FakeAccounts accounts;

    protected PostgresTest() : this(TimeProvider.System) { }

    protected PostgresTest(TimeProvider clock) => accounts = new FakeAccounts(clock);

    protected Task<Guid> PersonalWorkspace(Actor human) =>
        db.Authors.Where(p => p.Id == human.Require()).Select(p => p.WorkspaceId).SingleAsync();

    // A key as the shared packages keep it, logged as they do. Making one over HTTP is in WorkspaceApiKeyTests.
    protected async Task<(ApiKey Key, Actor Delegated)> IssueKey(Actor human, Guid workspace, params string[] scopes)
    {
        var now = DateTimeOffset.UtcNow;
        var key = new ApiKey
        {
            Id = Guid.CreateVersion7(), Subject = human.Subject!, WorkspaceId = await db.Workspaces.Where(w => w.Id == workspace).Select(w => w.ProfileId).SingleAsync(),
            Name = "Laptop script", Prefix = ApiKeyRules.Prefix, Hash = Guid.NewGuid().ToString("N"), Scopes = ["read", .. scopes], CreatedAt = now, ExpiresAt = now.AddDays(1),
        };
        db.ApiKeys.Add(key);
        await social.Service<IApiKeyRules>().LogAsync(key, false, key.Subject, default);
        var actor = await social.Service<ApiKeyActors>().Find(key.Id);
        Assert.NotNull(actor);
        return (key, actor);
    }

    // A key as people make one: on the API keys page, for the workspace at this address.
    protected static async Task<(Guid Id, string Secret)> MakeKey(HttpClient human, string workspace, params string[] scopes)
    {
        var made = await human.PostAsJsonAsync($"/api/workspaces/{workspace}/api-keys", new { name = "Laptop script", scopes = (string[])["read", .. scopes] });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var body = await made.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("key").GetProperty("id").GetGuid(), body.GetProperty("secret").GetString()!);
    }

    // What a moderator decided in Accounts, once the app has heard of it. For a profile it comes with the profile.
    protected Task Decide(string kind, string itemId, bool hidden)
    {
        if (kind != "profile") accounts.Decide(kind, itemId, hidden);
        else return Describe(itemId, card => card with { Hidden = hidden });
        return social.Hear();
    }

    // Accounts said that they deleted their account, and what they leave here waits to be erased.
    protected async Task DeletionPending(string subject)
    {
        db.DeletedAccounts.Add(new() { Subject = subject, EventId = 1, DeletedAt = DateTimeOffset.UtcNow, RecordedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    // Every workspace's plan has this limit, in Accounts and here.
    protected async Task PlanWith(string limit, int? max)
    {
        foreach (var workspace in await db.Workspaces.ToListAsync())
        {
            accounts.Update(workspace.ProfileId, w => w with { Limits = new Dictionary<string, int?>(w.Limits) { [limit] = max } });
            var plan = WorkspaceEntitlements.Read(workspace.Plan, DateTimeOffset.UtcNow);
            workspace.Plan = (plan with { Limits = new Dictionary<string, int?>(plan.Limits) { [limit] = max } }).Serialize();
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    // Every workspace's plan stops including these features, in Accounts and here.
    protected async Task PlanWithout(params string[] features)
    {
        foreach (var workspace in await db.Workspaces.ToListAsync())
        {
            accounts.Update(workspace.ProfileId, w => w with { Features = [.. w.Features.Except(features)] });
            var plan = WorkspaceEntitlements.Read(workspace.Plan, DateTimeOffset.UtcNow);
            workspace.Plan = (plan with { Features = plan.Features.Except(features).ToHashSet() }).Serialize();
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    protected static async Task<Guid> PersonalWorkspace(HttpClient human)
    {
        var me = await human.GetFromJsonAsync<JsonElement>("/api/me");
        return me.GetProperty("workspaces").EnumerateArray().Single(w => w.GetProperty("kind").GetString() == "Personal")
            .GetProperty("id").GetGuid();
    }

    public async Task InitializeAsync()
    {
        admin = Environment.GetEnvironmentVariable("CAXADIA_TEST_POSTGRES");
        if (admin is null) return;
        await Admin($"CREATE DATABASE {name}", PostgresErrorCodes.DuplicateDatabase);
        connection = new NpgsqlConnectionStringBuilder(admin) { Database = name }.ConnectionString;
        db = NewDb();
        await db.Database.MigrateAsync();
        social = new SocialHandlers(db, accounts);
    }

    public virtual async Task DisposeAsync()
    {
        if (admin is null) return;
        social.Dispose();
        await db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await Admin($"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
    }

    // A statement on the admin database. On a loaded machine (or one that just woke) opening the connection or waiting
    // for the answer can time out: a transient failure is retried, twice. A retry that finds its own earlier attempt's
    // work done (the database already created) counts as done.
    private async Task Admin(string sql, string? doneAlready = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var c = new NpgsqlConnection(admin);
                await c.OpenAsync();
                await using var command = new NpgsqlCommand(sql, c) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync();
                return;
            }
            catch (PostgresException ex) when (attempt > 1 && ex.SqlState == doneAlready)
            {
                return;
            }
            catch (NpgsqlException ex) when (attempt < 3 && ex.IsTransient)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
        }
    }

    protected CaxadiaDbContext NewDb() => new(new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql(connection).Options);

    // Following someone here is public, so whoever did has a page. This one follows somebody that nobody can see, so nothing
    // else about them changes.
    protected async Task GivePage(string profileId)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Profiles" ("Id", "Kind", "OldHandles", "Links", "Hidden") VALUES ('ws_unseen', 'person', ARRAY[]::text[], ARRAY[]::text[], true) ON CONFLICT DO NOTHING
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "ProfileRelations" ("SourceId", "Kind", "TargetId", "Since", "MadeHere") VALUES ({profileId}, 'follow', 'ws_unseen', now(), true)
            """);
    }

    // In this app, where the other one has a page.
    protected async Task Follow(Actor actor, string profileId) =>
        await social.Send(new SetFollowCommand(actor.Require(), (await db.Profiles.AsNoTracking().SingleAsync(p => p.Id == profileId)).Handle!, true));

    // Somebody changes their profile in Accounts, or their team's, and the app hears of it.
    protected Task Describe(string profileId, Func<ProfileCard, ProfileCard> change)
    {
        accounts.Describe(profileId, change);
        return social.Hear();
    }

    protected async Task Rename(string profileId, string handle)
    {
        accounts.Rename(profileId, handle);
        await social.Hear();
    }

    protected async Task<Actor> Human(string subject)
    {
        return new(await social.SignIn(subject), subject, false, new HashSet<string>());
    }
}
