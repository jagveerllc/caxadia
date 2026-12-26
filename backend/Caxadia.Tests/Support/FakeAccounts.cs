using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Caxadia.Application.Entitlements;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.IdentityModel.Tokens;

namespace Caxadia.Tests;

/// <summary>A workspace as Accounts has it. A limit of null is unlimited, and no tier means that it doesn't have Caxadia.</summary>
public sealed record FakeWorkspace(string Id, string Slug, string Name, string Kind = "team", long Revision = 1, string? Tier = "team")
{
    public bool Deleted { get; init; }
    public IReadOnlyList<string> Features { get; init; } = [];
    public IReadOnlyDictionary<string, int?> Limits { get; init; } = new Dictionary<string, int?>();
    public DateTimeOffset? ValidUntil { get; init; }
    public IReadOnlyList<FakeAgent> Agents { get; init; } = [];
}

public sealed record FakeAgent(string Id, string Ref, string Role);

/// <summary>An assistant that someone connected to one workspace: what introspecting its token answers.</summary>
/// <param name="Workspace">The workspace as claim JSON.</param>
public sealed record FakeConnection(string Sub, string Workspace, string Scope)
{
    public string Audience { get; init; } = TestApps.PublicUrl + "/mcp";
    public bool Active { get; init; } = true;
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>What Accounts says no with.</summary>
public sealed record FakeRefusal(int Status, string Code, string Detail = "Refused for the test.", IReadOnlyDictionary<string, string>? Links = null);

/// <summary>
/// Accounts for the tests: its sign-in, and the parts of its service API that Caxadia calls, over the same HTTP client as in
/// production. People and teams made here agree everywhere: in tokens, in the account's list and in the workspace's state.
/// </summary>
public sealed class FakeAccounts(TimeProvider clock) : HttpMessageHandler
{
    public const string Issuer = "https://login.example.org/realms/example";
    private const string Product = "caxadia";

    public static RsaSecurityKey SigningKey { get; } = new(RSA.Create(2048)) { KeyId = "one" };

    // What every workspace made here includes: everything but the paid badge.
    private static readonly string[] Features = [.. EntitlementKeys.Features.All.Except([EntitlementKeys.Features.PaidBadge])];

    private static readonly Dictionary<string, int?> Limits = new() { [EntitlementKeys.Limits.Spaces] = 10, [EntitlementKeys.Limits.StorageMb] = null };

    /// <summary>The bytes of everyone's picture.</summary>
    public static byte[] Picture { get; } = [0xFF, 0xD8, 0xFF];

    private readonly Lock gate = new();
    private readonly Dictionary<(string Workspace, string Subject), string> roles = [];
    private int nextAgent;

    /// <summary>Each person's workspaces as claim JSON. Someone who isn't here has no account.</summary>
    public ConcurrentDictionary<string, string> Accounts { get; } = new();
    public ConcurrentDictionary<string, FakeWorkspace> Workspaces { get; } = new();
    public ConcurrentDictionary<string, FakeConnection> Connections { get; } = new();
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>What was reserved and charged, in order. A release is a charge of nothing.</summary>
    public List<(string Workspace, string Sub, decimal Quantity, string Key)> Holds { get; } = [];
    public List<(string Id, decimal Quantity)> Charges { get; } = [];
    public HashSet<string> Purchases { get; } = [];
    public List<JsonElement> Reports { get; } = [];
    /// <summary>The emails it took, one for each key.</summary>
    public List<JsonElement> Emails { get; } = [];
    /// <summary>Who turned an email off, or has no address.</summary>
    public HashSet<string> WithoutEmail { get; } = [];
    private readonly List<object> deletions = [];
    private readonly List<object> decisions = [];
    private readonly Dictionary<string, ProfileCard?> profiles = [];
    private readonly List<object> profileChanges = [];

    /// <summary>The service API doesn't answer. People can still sign in.</summary>
    public bool Down { get; set; }
    /// <summary>Answers the next call that starts with the pattern, once.</summary>
    public (string Call, FakeRefusal Refusal)? Refuse { get; set; }
    /// <summary>Runs when a call that starts with the pattern arrives, before it is answered.</summary>
    public (string Call, Action Then)? On { get; set; }

    public int CallCount(string prefix) => Calls.Count(c => c.StartsWith(prefix, StringComparison.Ordinal));

    public static FakeWorkspace Team(string id, string slug = "acme", string name = "Acme") =>
        new(id, slug, name) { Features = [EntitlementKeys.Features.PaidBadge, EntitlementKeys.Features.LongForm, EntitlementKeys.Features.TeamPublishing, EntitlementKeys.Features.AgentMembers] };

    /// <summary>
    /// Creates the account the first time it is named, with the subject as its handle: <c>alice</c>, or <c>user-ada</c> for
    /// <c>user|ada</c>. The same subject always gets the same IDs.
    /// </summary>
    public void AddPerson(string subject)
    {
        lock (gate)
        {
            if (Accounts.ContainsKey(subject)) return;
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..16];
            var handle = Regex.Replace(subject.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            Add(new("ws_" + hash, handle.Length is >= 3 and <= 40 ? handle : "person-" + hash, "Personal", "personal", Tier: "pro") { Features = Features, Limits = Limits }, subject);
        }
    }

    /// <summary>The new team's ID.</summary>
    public string AddTeam(string ownerSubject, string name, string handle)
    {
        lock (gate)
        {
            AddPerson(ownerSubject);
            var id = "ws_team_" + handle;
            Add(new(id, handle, name) { Features = Features, Limits = Limits }, ownerSubject);
            return id;
        }
    }

    /// <summary>
    /// Someone changes their profile in Accounts, or a moderator hides it. The app hears of it with the next round of its
    /// Accounts jobs.
    /// </summary>
    public void Describe(string profileId, Func<ProfileCard, ProfileCard> change)
    {
        lock (gate)
        {
            profiles[profileId] = change(Profile(profileId) ?? throw new InvalidOperationException($"The tests' Accounts has no profile {profileId}."));
            Changed(profileId);
        }
    }

    /// <summary>They choose another handle. The old one leads to them.</summary>
    public void Rename(string profileId, string handle) =>
        Describe(profileId, card => card with { Handle = handle, OldHandles = card.Handle is { } old ? [.. card.OldHandles, old] : card.OldHandles });

    /// <summary>Someone follows or blocks someone else in another app, or no longer does.</summary>
    /// <param name="kind">One of <see cref="RelationKinds"/>.</param>
    public void Relate(string profileId, string kind, string targetId, bool on)
    {
        lock (gate)
        {
            if (on && kind == RelationKinds.Block)
                foreach (var (from, to) in new[] { (profileId, targetId), (targetId, profileId) }) Relate(from, RelationKinds.Follow, to, false);
            profileChanges.Add(new
            {
                id = profileChanges.Count + 1, kind, profileId, targetId, on, since = on ? clock.GetUtcNow() : (DateTimeOffset?)null, profile = (ProfileCard?)null,
            });
        }
    }

    /// <summary>The profile is gone, with its follows and blocks.</summary>
    public void Delete(string profileId)
    {
        lock (gate)
        {
            profiles[profileId] = null;
            Changed(profileId);
        }
    }

    private void Changed(string profileId) => profileChanges.Add(new
    {
        id = profileChanges.Count + 1, kind = "profile", profileId, profile = profiles.GetValueOrDefault(profileId),
    });

    // Everyone in a workspace or a token has a profile. A slug is a handle.
    private ProfileCard? Profile(string id)
    {
        if (profiles.TryGetValue(id, out var known)) return known;
        if (Workspaces.TryGetValue(id, out var workspace))
            return profiles[id] = Card(id, workspace.Kind, workspace.Slug, workspace.Name, roles.Keys.FirstOrDefault(r => r.Workspace == id).Subject);
        foreach (var (sub, list) in Accounts)
            foreach (var entry in JsonSerializer.Deserialize<JsonElement>(list).EnumerateArray().Where(e => e.GetProperty("id").GetString() == id))
                return profiles[id] = Card(id, entry.GetProperty("kind").GetString()!, entry.GetProperty("slug").GetString()!, entry.GetProperty("name").GetString()!, sub);
        return null;

        static ProfileCard Card(string id, string kind, string handle, string name, string? sub) => kind == "personal"
            ? new(id, ProfileKinds.Person, handle) { Sub = sub }
            : new(id, ProfileKinds.Team, handle) { Name = name };
    }

    /// <param name="role">Null when they leave the team.</param>
    public void SetRole(string teamId, string subject, string? role)
    {
        lock (gate)
        {
            AddPerson(subject);
            if (role is null) roles.Remove((teamId, subject)); else roles[(teamId, subject)] = role;
            Publish(subject);
        }
    }

    /// <summary>The workspaces that the person's tokens name now.</summary>
    public string Claim(string subject)
    {
        AddPerson(subject);
        return Accounts[subject];
    }

    public void Put(FakeWorkspace workspace) => Workspaces[workspace.Id] = workspace;

    public void Update(string id, Func<FakeWorkspace, FakeWorkspace> change)
    {
        lock (gate)
        {
            var before = Workspaces[id];
            var after = Workspaces[id] = change(before);
            if (after.Slug != before.Slug) Rename(id, after.Slug);
            if (after.Name != before.Name && after.Kind == "team") Describe(id, card => card with { Name = after.Name });
            foreach (var (_, subject) in roles.Keys.Where(r => r.Workspace == id).ToList()) Publish(subject);
        }
    }

    /// <summary>Someone removes an agent in the account center.</summary>
    public void RemoveAgent(string workspaceId, string agentId) =>
        Update(workspaceId, w => w with { Agents = [.. w.Agents.Where(a => a.Id != agentId)] });

    public void DeleteAccount(string subject)
    {
        lock (gate)
        {
            Accounts.TryRemove(subject, out _);
            if (profiles.Values.FirstOrDefault(p => p?.Sub == subject) is { } gone) Delete(gone.Id);
            deletions.Add(new { id = deletions.Count + 1, sub = subject, kind = "account_deleted", deletedAt = clock.GetUtcNow() });
        }
    }

    /// <summary>A moderator hides something, or puts it back.</summary>
    public void Decide(string kind, string itemId, bool hidden, string? sub = null)
    {
        lock (gate) decisions.Add(new { id = decisions.Count + 1, kind, itemId, sub, hidden, decidedAt = clock.GetUtcNow() });
    }

    public static string ClaimEntry(FakeWorkspace workspace, string role) => JsonSerializer.Serialize(new
    {
        id = workspace.Id, slug = workspace.Slug, name = workspace.Name, kind = workspace.Kind, role = role.ToLowerInvariant(), v = workspace.Revision,
        products = workspace.Tier is null ? new Dictionary<string, object>() : new Dictionary<string, object>
        {
            [Product] = new { tier = workspace.Tier, features = workspace.Features, limits = Numbers(workspace), unlimited = Unlimited(workspace) },
        },
        validUntil = workspace.ValidUntil,
    });

    private void Add(FakeWorkspace workspace, string owner)
    {
        Put(workspace);
        roles[(workspace.Id, owner)] = "Owner";
        Publish(owner);
    }

    private void Publish(string subject) => Accounts[subject] =
        $"[{string.Join(',', roles.Where(r => r.Key.Subject == subject).Select(r => ClaimEntry(Workspaces[r.Key.Workspace], r.Value)))}]";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.RequestUri.AbsoluteUri.StartsWith(Issuer, StringComparison.Ordinal)) return SignIn(request.RequestUri.AbsoluteUri[Issuer.Length..]);

        var call = $"{request.Method} {request.RequestUri.PathAndQuery}";
        Calls.Enqueue(call);
        if (On is { } on && Regex.IsMatch(call, "^" + on.Call)) on.Then();
        if (Down) throw new HttpRequestException("Accounts is down for the test.");
        if (Refuse is { } refuse && Regex.IsMatch(call, "^" + refuse.Call))
        {
            Refuse = null;
            return Problem(refuse.Refusal);
        }
        Assert.Equal("Bearer service", request.Headers.Authorization?.ToString());
        var body = request.Content is null ? default : await request.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        lock (gate) return Answer(request.Method.Method, path.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray(), request.RequestUri.Query, body);
    }

    private static HttpResponseMessage SignIn(string page) => page switch
    {
        "/.well-known/openid-configuration" => Ok(new { issuer = Issuer, jwks_uri = Issuer + "/certs", token_endpoint = Issuer + "/token" }),
        "/certs" => Ok(new { keys = new[] { PublicKey() } }),
        "/token" => Ok(new { access_token = "service", expires_in = 300, token_type = "Bearer" }),
        _ => throw new InvalidOperationException($"The tests' sign-in has no {page}."),
    };

    private static object PublicKey()
    {
        var key = SigningKey.Rsa.ExportParameters(false);
        return new { kty = "RSA", use = "sig", alg = "RS256", kid = SigningKey.KeyId, n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) };
    }

    private HttpResponseMessage Answer(string method, string[] path, string query, JsonElement body) => (method, path) switch
    {
        ("GET", ["v1", "accounts", var sub, "workspaces"]) => Accounts.TryGetValue(sub, out var list)
            ? Ok(new { sub, workspaces = JsonSerializer.Deserialize<JsonElement>(list) }) : Missing("account-not-found"),
        ("POST", ["v1", "workspaces", "state"]) => States([.. body.GetProperty("workspaceIds").EnumerateArray().Select(id => id.GetString()!)]),
        ("GET", ["v1", "workspaces", var id]) => Workspaces.TryGetValue(id, out var found) ? Ok(State(found)) : Missing("workspace-not-found"),
        (_, ["v1", "workspaces", var id, "agents", .. var agent]) => Agent(method, id, agent.SingleOrDefault(), body),
        ("POST", ["v1", "profiles"]) => Ok(new { profiles = body.GetProperty("ids").EnumerateArray().Select(id => Profile(id.GetString()!)).OfType<ProfileCard>() }),
        ("GET", ["v1", "profile-changes"]) => Feed(profileChanges, query),
        (_, ["v1", "profiles", var id, var list, var target]) => Relation(method == "PUT", id, list, target),
        ("GET", ["v1", "pictures", _]) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Picture) },
        ("GET", ["v1", "account-deletions"]) => Feed(deletions, query),
        ("GET", ["v1", "report-decisions"]) => Feed(decisions, query),
        ("POST", ["v1", "reports"]) => Report(body),
        ("POST", ["v1", "emails"]) => Email(body),
        ("GET", ["v1", "bug-reports"]) => Ok(new { open = false }),
        ("POST", ["v1", "oauth", "introspect"]) => Introspect(body),
        ("POST", ["v1", "commerce", "access"]) => Ok(new { granted = Purchases.Contains(body.GetProperty("resource").GetString()!) }),
        ("POST", ["v1", "usage", "reservations"]) => Reserve(body),
        ("POST", ["v1", "usage", "reservations", var id, var action]) => Settle(id, action, body),
        _ => throw new InvalidOperationException($"The tests' Accounts has no {method} /{string.Join('/', path)}."),
    };

    private HttpResponseMessage States(string[] ids) => Ok(new
    {
        workspaces = ids.Where(Workspaces.ContainsKey).Select(id => State(Workspaces[id])),
        missing = ids.Where(id => !Workspaces.ContainsKey(id)),
    });

    private object State(FakeWorkspace w) => new
    {
        workspaceId = w.Id, slug = w.Slug, name = w.Name, kind = w.Kind, deleted = w.Deleted, v = w.Revision, tier = w.Tier, features = w.Features,
        limits = Numbers(w), unlimited = Unlimited(w), validUntil = w.ValidUntil, checkedAt = clock.GetUtcNow(),
        agents = w.Agents.Select(a => new { agentId = a.Id, agentRef = a.Ref, name = Profile(a.Id)?.Name, role = a.Role }),
    };

    private static Dictionary<string, int> Numbers(FakeWorkspace w) => w.Limits.Where(l => l.Value is not null).ToDictionary(l => l.Key, l => l.Value!.Value);

    private static IEnumerable<string> Unlimited(FakeWorkspace w) => w.Limits.Where(l => l.Value is null).Select(l => l.Key);

    private HttpResponseMessage Agent(string method, string workspaceId, string? agentId, JsonElement body)
    {
        if (!Workspaces.TryGetValue(workspaceId, out var team) || team.Deleted) return Missing("workspace-not-found");
        var known = team.Agents.SingleOrDefault(a => method == "POST" ? a.Ref == body.GetProperty("agentRef").GetString() : a.Id == agentId);
        if (method == "DELETE")
        {
            Workspaces[workspaceId] = team with { Agents = [.. team.Agents.Where(a => a != known)] };
            return known is null ? Missing("agent-not-found") : new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (method == "PATCH" && known is null) return Missing("agent-not-found");
        // Asking twice for the same agent gives the same one.
        var agent = method == "PATCH" ? known! with { Role = body.GetProperty("role").GetString()! }
            : known ?? new FakeAgent($"agt_{++nextAgent}", body.GetProperty("agentRef").GetString()!, body.GetProperty("role").GetString()!);
        if (known is null)
            profiles[agent.Id] = new(agent.Id, ProfileKinds.Agent, body.GetProperty("handle").GetString()) { TeamId = workspaceId, Name = body.GetProperty("name").GetString() };
        Workspaces[workspaceId] = team with { Agents = [.. team.Agents.Where(a => a != known), agent] };
        return Ok(new { agent = new { agentId = agent.Id, agentRef = agent.Ref, name = profiles[agent.Id]?.Name, handle = profiles[agent.Id]?.Handle, role = agent.Role } });
    }

    private HttpResponseMessage Relation(bool on, string id, string list, string target)
    {
        if (Profile(target) is null) return Missing("profile-not-found");
        Relate(id, list == "follows" ? RelationKinds.Follow : RelationKinds.Block, target, on);
        return new(HttpStatusCode.NoContent);
    }

    private static HttpResponseMessage Feed(List<object> events, string query)
    {
        var after = int.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query)["after"]!);
        return Ok(new { events = events.Skip(after).Take(100), nextCursor = Math.Max(after, Math.Min(events.Count, after + 100)) });
    }

    private HttpResponseMessage Report(JsonElement report)
    {
        Reports.Add(report);
        return Ok(new { id = $"rep_{Reports.Count}" });
    }

    private HttpResponseMessage Email(JsonElement email)
    {
        if (WithoutEmail.Contains(email.GetProperty("accountSub").GetString()!)) return Ok(new { status = "skipped" });
        var key = email.GetProperty("idempotencyKey").GetString();
        if (Emails.TrueForAll(e => e.GetProperty("idempotencyKey").GetString() != key)) Emails.Add(email);
        return Ok(new { status = "queued" });
    }

    private HttpResponseMessage Introspect(JsonElement question)
    {
        if (!Connections.TryGetValue(question.GetProperty("token").GetString()!, out var found) || !found.Active) return Ok(new { active = false });
        return Ok(new
        {
            active = true, sub = found.Sub, client_id = "client", client_name = "Claude", connection_id = "con_1", aud = found.Audience, scope = found.Scope,
            exp = (clock.GetUtcNow() + found.Lifetime).ToUnixTimeSeconds(), workspace = JsonSerializer.Deserialize<JsonElement>(found.Workspace),
        });
    }

    private HttpResponseMessage Reserve(JsonElement hold)
    {
        Holds.Add((hold.GetProperty("workspaceId").GetString()!, hold.GetProperty("accountSub").GetString()!, hold.GetProperty("quantity").GetDecimal(),
            hold.GetProperty("idempotencyKey").GetString()!));
        return Ok(new { reservationId = $"hold-{Holds.Count}", expiresAt = clock.GetUtcNow().AddMinutes(15) });
    }

    private HttpResponseMessage Settle(string id, string action, JsonElement body)
    {
        if (action == "extend") return Ok(new { reservationId = id, expiresAt = clock.GetUtcNow().AddMinutes(15) });
        Charges.Add((id, action == "commit" ? body.GetProperty("quantity").GetDecimal() : 0));
        return Ok(new { chargedUsd = "0.01" });
    }

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };

    private static HttpResponseMessage Missing(string code) => Problem(new(404, code));

    private static HttpResponseMessage Problem(FakeRefusal refusal) => new((HttpStatusCode)refusal.Status)
    {
        Content = JsonContent.Create(new { type = refusal.Code, code = refusal.Code, title = "Refused", detail = refusal.Detail, links = refusal.Links }),
    };

    // The app disposes its HTTP clients. Its restart in a test keeps the same Accounts.
    protected override void Dispose(bool disposing) { }
}
