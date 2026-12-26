using System.Globalization;
using System.Text.RegularExpressions;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Activity;

/// <summary>One entry of a team's activity (A1): who did what, through which credential, to what.</summary>
/// <param name="Action">The audit action (<c>post.create</c>, <c>credential.create</c>, <c>agent.role</c>, ...).</param>
/// <param name="Actor">The profile that acted, a person or an agent; null when the viewer can't see it now (blocked
/// either way, suspended, erased), as in the team export.</param>
/// <param name="Credential">The credential the actor acted through (A2); null when signed in to the app.</param>
/// <param name="Target">What the entry is about; null for an action this version doesn't describe.</param>
public sealed record ActivityEntryDto(Guid Id, DateTimeOffset CreatedAt, string Action, ProfileDto? Actor, ActivityCredentialDto? Credential, ActivityTargetDto? Target);

public sealed record ActivityPageDto(IReadOnlyList<ActivityEntryDto> Items, string? NextCursor);

/// <summary>A credential named by an entry. Kind <c>agent</c>: one of the team's agent credentials, with its Name.
/// Kind <c>personal</c>: a member's API key for the team. Name is null once the credential is gone.</summary>
public sealed record ActivityCredentialDto(Guid Id, string Kind, string? Name);

/// <summary>
/// What an entry is about. Kind is <c>post</c>, <c>profile</c> (an agent, or somebody in one of the team's Spaces), <c>space</c> (Id is
/// its address) or <c>credential</c>.
/// Profile: the profile concerned (a credential's agent), null when the viewer can't see it now. Post: the post while the
/// viewer can read it (null once it is deleted or otherwise out of reach). Role: the role a role change gives. Revision:
/// the article revision a restore brought back. Space: the address of the Space that a role or removal is in.
/// </summary>
public sealed record ActivityTargetDto(string Kind, string? Id, ProfileDto? Profile = null, ActivityPostDto? Post = null, ActivityCredentialDto? Credential = null, string? Role = null, int? Revision = null, string? Space = null);

/// <summary>A post an entry names, as far as the viewer may read it now: an article's title, a short post's opening.</summary>
public sealed record ActivityPostDto(Guid Id, string Kind, string Status, string? Title, string Excerpt);

/// <summary>
/// A team's activity, newest first (<c>GET /api/workspaces/{slug}/activity?actor=&amp;actors=&amp;credential=&amp;cursor=&amp;limit=</c>):
/// the team's audit log as its Owners and Admins read it (human only, like every team administration route). Filters:
/// <paramref name="ActorId"/> one profile; <paramref name="Actors"/> <c>agents</c> or <c>humans</c>; <paramref name="CredentialId"/>
/// what one credential did. Profiles appear as the team page shows them: the team's own profiles (the team and its
/// agents) always, anyone else only while the viewer can see them.
/// </summary>
public sealed record GetTeamActivityQuery(Actor Actor, string Slug, string? ActorId = null, string? Actors = null, Guid? CredentialId = null, string? Cursor = null, int Limit = 50)
    : IRequest<ActivityPageDto>;

public sealed class GetTeamActivityQueryValidator : AbstractValidator<GetTeamActivityQuery>
{
    public GetTeamActivityQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).WithMessage("Limit must be between 1 and 100.");
        RuleFor(x => x.Actors).Must(a => a is null or "agents" or "humans").WithMessage("Actors must be agents or humans.");
    }
}

public sealed partial class GetTeamActivityQueryHandler(ICaxadiaDbContext db, ContentAccess access, ProfileViews profiles) : IRequestHandler<GetTeamActivityQuery, ActivityPageDto>
{
    private const int ExcerptLength = 140;

    public async Task<ActivityPageDto> Handle(GetTeamActivityQuery request, CancellationToken ct)
    {
        var actor = request.Actor;
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        await access.RequireManager(actor, workspaceId, ct);

        var entries = db.Audit.AsNoTracking().Where(a => a.WorkspaceId == workspaceId);
        if (request.ActorId is { } actorId) entries = entries.Where(a => a.ActorId == actorId);
        if (request.Actors == "agents") entries = entries.Where(a => db.Authors.Any(p => p.Id == a.ActorId && p.Kind == ProfileKinds.Agent));
        if (request.Actors == "humans") entries = entries.Where(a => db.Authors.Any(p => p.Id == a.ActorId && p.Kind == ProfileKinds.Person));
        if (request.CredentialId is { } credentialId) entries = entries.Where(a => a.CredentialId == credentialId);
        if (FeedCursor.Parse(request.Cursor, "activity") is { } cursor)
        {
            var (at, id) = cursor;
            entries = entries.Where(a => a.CreatedAt < at || a.CreatedAt == at && a.Id.CompareTo(id) < 0);
        }
        var rows = await entries.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(request.Limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > request.Limit;
        rows = rows.Take(request.Limit).ToList();
        var items = await Describe(actor, workspaceId, rows, ct);
        return new(items, hasMore ? FeedCursor.Format(rows[^1].CreatedAt, rows[^1].Id) : null);
    }

    // The page's entries with everything they name looked up in a fixed number of queries.
    private async Task<IReadOnlyList<ActivityEntryDto>> Describe(Actor viewer, Guid workspaceId, List<AuditEntry> rows, CancellationToken ct)
    {
        var parsed = rows.Select(r => (Row: r, Target: Parse(r.Action, r.Target))).ToList();
        var mediaIds = parsed.Where(p => p.Target.Kind == "media").Select(p => p.Target.Id!.Value).Distinct().ToList();
        var mediaPosts = mediaIds.Count == 0 ? new Dictionary<Guid, Guid?>()
            : await db.MediaObjects.AsNoTracking().Where(m => mediaIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.PostId, ct);

        // Profiles: actors and the profiles targets name, as the team page shows them to this viewer.
        var credentialIds = parsed.SelectMany(p => new[] { p.Row.CredentialKind == AuditCredentialKinds.Agent ? p.Row.CredentialId : null, p.Target.Kind == "credential" ? p.Target.Id : null })
            .OfType<Guid>().Distinct().ToList();
        var credentials = credentialIds.Count == 0 ? new Dictionary<Guid, AgentCredential>()
            : await db.Credentials.AsNoTracking().Where(c => credentialIds.Contains(c.Id) && c.WorkspaceId == workspaceId).ToDictionaryAsync(c => c.Id, ct);
        var keyIds = rows.Where(r => r.CredentialKind == AuditCredentialKinds.Member).Select(r => r.CredentialId!.Value).Distinct().ToList();
        var keys = keyIds.Count == 0 ? new Dictionary<Guid, string>() : await db.ApiKeys.Where(k => keyIds.Contains(k.Id)).ToDictionaryAsync(k => k.Id, k => k.Name, ct);
        var profileIds = parsed.Select(p => p.Row.ActorId)
            .Concat(parsed.Select(p => p.Target.ProfileId).OfType<string>())
            .Concat(credentials.Values.Select(c => c.AgentId))
            .Distinct().ToList();
        var shown = await access.PastBlocks(viewer).AsNoTracking().Where(p => profileIds.Contains(p.Id)).ToListAsync(ct);
        var views = (await profiles.Views(shown, viewer, ct)).ToDictionary(v => v.Id);

        // Posts: those the viewer may read now, as GET /posts/{id} decides (published and visible, or an unpublished or
        // hidden post they may edit).
        var postIds = parsed.Select(p => p.Target.Kind switch
        {
            "post" => p.Target.Id,
            "media" => mediaPosts.GetValueOrDefault(p.Target.Id!.Value),
            _ => null,
        }).OfType<Guid>().Distinct().ToList();
        var readable = new Dictionary<Guid, Post>();
        if (postIds.Count > 0)
        {
            foreach (var post in await (await access.ModeratedPosts(viewer, ct)).AsNoTracking().Where(p => postIds.Contains(p.Id)).ToListAsync(ct)) readable[post.Id] = post;
            var others = await db.Posts.AsNoTracking().Where(p => postIds.Contains(p.Id) && p.DeletedAt == null && (p.Status != "published" || p.HiddenAt != null)).ToListAsync(ct);
            others = others.Where(p => !readable.ContainsKey(p.Id)).ToList();
            if (others.Count > 0)
            {
                var editable = await access.CanEditPosts(viewer, others.Where(p => p.HiddenAt == null).ToList(), ct);
                var hidden = await access.SeesHidden(viewer, others.Where(p => p.HiddenAt != null).ToList(), ct);
                foreach (var post in others)
                    if (post.HiddenAt == null ? editable.GetValueOrDefault(post.Id) : hidden.Contains(post.Id)) readable[post.Id] = post;
            }
        }

        ProfileDto? Profile(string? id) => id is null ? null : views.GetValueOrDefault(id);
        ActivityCredentialDto? Credential(Guid? id, string? kind)
        {
            if (id is not { } value || kind is null) return null;
            return new ActivityCredentialDto(value, kind,
                kind == AuditCredentialKinds.Agent ? credentials.GetValueOrDefault(value)?.Name : keys.GetValueOrDefault(value));
        }
        ActivityPostDto? PostView(Guid? id) => id is { } value && readable.TryGetValue(value, out var post)
            ? new ActivityPostDto(post.Id, post.Kind, post.Status, post.Title, Excerpt(post.Body))
            : null;

        return parsed.Select(p =>
        {
            var (row, target) = p;
            var actorView = Profile(row.ActorId);
            ActivityTargetDto? described = target.Kind switch
            {
                "post" => new("post", target.Id?.ToString(), Post: PostView(target.Id), Revision: target.Revision),
                "media" => mediaPosts.GetValueOrDefault(target.Id!.Value) is { } postId
                    ? new("post", postId.ToString(), Post: PostView(postId))
                    : new("post", null),
                "credential" => new("credential", target.Id?.ToString(), Profile: Profile(credentials.GetValueOrDefault(target.Id!.Value)?.AgentId),
                    Credential: new ActivityCredentialDto(target.Id!.Value, AuditCredentialKinds.Agent, credentials.GetValueOrDefault(target.Id!.Value)?.Name)),
                "api-key" => new("credential", target.Id?.ToString(), Profile: Profile(target.ProfileId), Credential: new(target.Id!.Value, AuditCredentialKinds.Member, target.Name)),
                "profile" => new("profile", target.ProfileId, Profile: Profile(target.ProfileId), Role: target.Role, Space: target.Space),
                "space" => new("space", target.Space),
                _ => null,
            };
            // A hidden profile is not named by id either: its id would identify it.
            if (described is { Kind: "profile" } && described.Profile is null) described = described with { Id = null };
            return new ActivityEntryDto(row.Id, row.CreatedAt, row.Action, actorView,
                actorView is null ? null : Credential(row.CredentialId, row.CredentialKind), described);
        }).ToList();
    }

    private sealed record ParsedTarget(string Kind, Guid? Id, string? ProfileId = null, string? Role = null, int? Revision = null, string? Space = null, string? Name = null);

    // What an audit target names, by action (AuditLog's callers write these formats).
    private static ParsedTarget Parse(string action, string target)
    {
        var guids = Guids().Matches(target).Select(m => Guid.Parse(m.Value)).ToList();
        var role = Role().Match(target) is { Success: true } r ? r.Groups[1].Value : null;
        Guid? first = guids.Count > 0 ? guids[0] : null;
        return action switch
        {
            "post.create" or "post.edit" or "post.approve" or "post.decline" or "post.delete" or "post.pin" or "post.unpin" when first is not null => new("post", first),
            "article.restore" when first is not null => new("post", first, Revision: Revision().Match(target) is { Success: true } n ? int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture) : null),
            "media.edit" when first is not null => new("media", first),
            "credential.create" or "credential.revoke" when first is not null => new("credential", first),
            "key.create" or "key.revoke" when target.Split(' ', 3) is [_, var owner, .. var name] => new("api-key", first, owner, Name: name.FirstOrDefault()),
            "agent.create" or "agent.change" or "agent.pause" or "agent.resume" or "agent.feed" or "agent.role" or "agent.remove" or "agent.role.accounts" or "agent.remove.accounts"
                => new("profile", null, target.Split(' ')[0], action == "agent.role.accounts" ? "Viewer" : role),
            "space.create" or "space.change" or "space.delete" or "space.restore" => new("space", null, Space: target),
            "space.role" or "space.remove" when target.Split(' ') is [var member, var space, ..] parts => new("profile", null, member, parts.ElementAtOrDefault(2), Space: space),
            _ => new("none", null),
        };
    }

    // The first characters of a post's text, on one line, cut at a whole character.
    private static string Excerpt(string body)
    {
        var text = Whitespace().Replace(body, " ").Trim();
        var info = new StringInfo(text);
        return info.LengthInTextElements <= ExcerptLength ? text : info.SubstringByTextElements(0, ExcerptLength - 1).TrimEnd() + "…";
    }

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex Guids();
    [GeneratedRegex(" as (Member|Viewer)$")]
    private static partial Regex Role();
    [GeneratedRegex(":(\\d+)$")]
    private static partial Regex Revision();
    [GeneratedRegex("\\s+")]
    private static partial Regex Whitespace();
}
