using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Domain;
using Jagveer.Platform.Runtime;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Chat;

/// <summary>What a write would do, checked: the tool's full arguments, a sentence for the person, and the target's version.</summary>
public sealed record PreparedChatAction(JsonObject Arguments, string Summary, DateTimeOffset? TargetUpdatedAt);

/// <summary>What a confirmation token vouches for.</summary>
internal sealed record ChatActionProof(Guid Id, string ActorId, Guid WorkspaceId, DateTimeOffset ExpiresAt, string Digest);

/// <summary>
/// The changes Chat proposes and a person confirms (docs/chat.md, "Data, identity, and confirmation"): checking a proposed
/// write against the selected workspace, and the protected tokens that bind a confirmation to one person, workspace and set
/// of arguments.
/// </summary>
public sealed class ChatProposals(ICaxadiaDbContext db, ContentAccess access, IChatTools tools, AppSecret secret, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int MaxArgumentsLength = 20000;
    /// <summary>The tools that change something and that Chat offers: it proposes what they would do.</summary>
    public static readonly IReadOnlySet<string> Writes = new HashSet<string> { "create_post", "update_post", "delete_post", "set_reaction", "set_follow" };
    private readonly IDataProtector protector = secret.CreateProtector("Caxadia.Chat.Actions.v1");

    /// <summary>A new proposal, not stored yet: it is saved with the answer that made it (<see cref="ChatConversations.SaveTurn"/>).</summary>
    public async Task<ChatAction> Propose(Actor actor, WorkspaceDto workspace, string name, JsonObject supplied, CancellationToken ct)
    {
        var prepared = await Prepare(actor, workspace, name, supplied, proposal: true, ct);
        return new ChatAction
        {
            ActorId = actor.Require(), WorkspaceId = workspace.Id, Name = name,
            ArgumentsJson = prepared.Arguments.ToJsonString(), Summary = prepared.Summary,
            TargetUpdatedAt = prepared.TargetUpdatedAt, ExpiresAt = time.GetUtcNow() + Lifetime
        };
    }

    /// <summary>
    /// Checks a write against the workspace, both when it is proposed and again when it is confirmed. A proposal also gets
    /// the idempotency key its confirmation will use.
    /// </summary>
    public async Task<PreparedChatAction> Prepare(Actor actor, WorkspaceDto workspace, string name, JsonObject supplied, bool proposal, CancellationToken ct)
    {
        if (!Writes.Contains(name)) throw new RuleException(400, "This write tool is not available in Chat.");
        if (!workspace.CanPublish) throw new RuleException(403, "Your workspace role does not allow this action.");
        if (workspace.Kind != "Personal" && name is "set_follow" or "set_reaction") throw new RuleException(403, "Follow and reaction actions require your Personal workspace.");
        if (name == "create_post")
        {
            supplied["authorId"] = workspace.ExternalId;
            if (proposal) supplied["idempotencyKey"] = Guid.NewGuid().ToString();
        }
        var arguments = tools.Normalize(name, supplied);
        var place = name == "create_post" ? await Place(actor, workspace, arguments, ct) : "";
        if (arguments.ToJsonString().Length > MaxArgumentsLength) throw new RuleException(400, "Proposed action arguments are too large.");
        if (name is "update_post" or "delete_post")
        {
            var post = await ReadPost(arguments["id"]!.DeepClone(), "The target post is not available.", ct);
            if (post.GetProperty("workspaceId").GetGuid() != workspace.Id || !post.GetProperty("canEdit").GetBoolean())
                throw new RuleException(403, "Chat can only change posts you can edit in the selected workspace.");
            return new(arguments, $"{(name == "delete_post" ? "Delete" : "Update")} {Quoted(post)} in {workspace.Name}.", post.GetProperty("updatedAt").GetDateTimeOffset());
        }
        if (name == "create_post")
            return new(arguments, $"{(arguments["status"]?.GetValue<string>() == "draft" ? "Save draft" : "Publish")} as {workspace.Name}{place}.", null);
        var enabled = arguments["enabled"]!.GetValue<bool>();
        if (name == "set_follow")
        {
            var profile = await access.FindPage(actor, arguments["handle"]!.GetValue<string>(), ct) ?? throw new RuleException(404, "That profile is not available.");
            return new(arguments, $"{(enabled ? "Follow" : "Unfollow")} @{profile.Handle}.", null);
        }
        var target = Quoted(await ReadPost(arguments["postId"]!.DeepClone(), "That post is not available.", ct));
        var reaction = arguments["kind"]!.GetValue<string>();
        return new(arguments, enabled ? $"Add your {reaction} to {target}." : $"Remove your {reaction} from {target}.", null);
    }

    // Sets who a new post is for, where what it answers or quotes or its Space decides that, and names the Space.
    private async Task<string> Place(Actor actor, WorkspaceDto workspace, JsonObject arguments, CancellationToken ct)
    {
        var reply = arguments["replyToId"] is not null;
        if ((arguments["replyToId"] ?? arguments["quoteOfId"]) is { } answeredId)
        {
            var answered = await ReadPost(answeredId.DeepClone(), "The post it answers is not available.", ct);
            var audience = answered.GetProperty("audience").GetString();
            if (reply && audience == "team" && answered.GetProperty("workspaceId").GetGuid() != workspace.Id)
                throw new RuleException(403, "Team replies must use that team's workspace.");
            if (reply || audience != "instance")
            {
                arguments["audience"] = audience;
                return answered.TryGetProperty("space", out var joined) ? $" in {joined.GetProperty("name").GetString()}" : "";
            }
        }
        if (arguments["spaceId"] is not { } spaceId) return "";
        var id = spaceId.GetValue<Guid>();
        var space = await access.VisibleSpaces(actor).AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new RuleException(404, "That Space is not available.");
        arguments["audience"] = space.Access == SpaceAccess.Open ? "instance" : "space";
        return $" in {space.Name}";
    }

    private static string Quoted(JsonElement post)
    {
        var title = post.GetProperty("title").GetString() ?? post.GetProperty("body").GetString() ?? "Post";
        return $"“{(title.Length > 120 ? TextRules.Cut(title, 120) + "…" : title)}”";
    }

    private async Task<JsonElement> ReadPost(JsonNode id, string unavailable, CancellationToken ct)
    {
        var result = await tools.Invoke("read_post", new JsonObject { ["id"] = id }, ct);
        if (result.IsError) throw new RuleException(404, unavailable);
        using var document = JsonDocument.Parse(result.Text);
        return document.RootElement.GetProperty("post").Clone();
    }

    /// <summary>The proposal's confirmation token: its proof, protected. A saved proposal gets a fresh one each time it is read.</summary>
    public string Token(ChatAction row) =>
        protector.Protect(JsonSerializer.Serialize(new ChatActionProof(row.Id, row.ActorId, row.WorkspaceId, row.ExpiresAt, Digest(row)), ChatJson.Options));

    public ChatActionDto View(ChatAction row) =>
        new(row.Id, Token(row), row.Name, JsonSerializer.Deserialize<JsonElement>(row.ArgumentsJson), row.Summary, row.ExpiresAt, ChatActionStates.Pending);

    /// <summary>What the token vouches for, when it is this person's and names the workspace they sent it with.</summary>
    internal ChatActionProof Proof(Actor actor, ChatConfirmation confirmation)
    {
        var proof = Read(confirmation.Token);
        return proof.ActorId == actor.Require() && proof.WorkspaceId == confirmation.WorkspaceId ? proof
            : throw new RuleException(403, "This action belongs to another account or workspace.");
    }

    // Confirm, dismiss and delete all lock the conversation before touching its proposals.
    // Only lock c in the join. Re-read the action after waiting, since another tab may have
    // confirmed or dismissed it in the meantime.
    internal async Task<(ChatAction Action, ChatConversationMessage Message)> Lock(ChatActionProof proof, CancellationToken ct)
    {
        var conversation = await db.ChatConversations.FromSqlInterpolated($"""
            SELECT c.* FROM "ChatConversations" c
            JOIN "ChatConversationMessages" m ON m."ConversationId" = c."Id"
            JOIN "ChatActions" a ON a."MessageId" = m."Id"
            WHERE a."Id" = {proof.Id}
            FOR UPDATE OF c
            """).SingleOrDefaultAsync(ct) ?? throw InvalidToken();
        var row = await db.ChatActions.FromSqlInterpolated($"SELECT * FROM \"ChatActions\" WHERE \"Id\" = {proof.Id} FOR UPDATE").SingleOrDefaultAsync(ct) ?? throw InvalidToken();
        if (row.ActorId != proof.ActorId || row.WorkspaceId != proof.WorkspaceId || Digest(row) != proof.Digest) throw InvalidToken();
        if (conversation.ProfileId != row.ActorId || conversation.WorkspaceId != row.WorkspaceId) throw InvalidToken();
        return (row, await db.ChatConversationMessages.SingleAsync(m => m.Id == row.MessageId, ct));
    }

    private ChatActionProof Read(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 4096) throw InvalidToken();
        try { return JsonSerializer.Deserialize<ChatActionProof>(protector.Unprotect(token), ChatJson.Options) ?? throw InvalidToken(); }
        catch (Exception error) when (error is CryptographicException or JsonException) { throw InvalidToken(); }
    }

    internal static RuleException InvalidToken() => new(400, "This action token is invalid. Ask Chat to prepare a new proposal.");
    private static string Digest(ChatAction row) => Hashing.Sha256(row.Name + "\n" + row.ArgumentsJson);
}
