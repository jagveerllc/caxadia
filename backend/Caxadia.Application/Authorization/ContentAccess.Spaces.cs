using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Authorization;

// Spaces: who finds one, who is in it, and who looks after it. An API key or connected assistant is limited to one
// workspace, and to it only what everyone reads exists.
public sealed partial class ContentAccess
{
    // Those that nobody deleted and no moderator of the instance hid.
    private IQueryable<Space> Spaces() => db.Spaces.Where(s => s.DeletedAt == null && s.HiddenAt == null);

    /// <summary>
    /// The Spaces whose name, description and rules the actor sees. One that people only join by invitation is there for whoever
    /// is in it, manages it or has its <paramref name="invite"/> code.
    /// </summary>
    public IQueryable<Space> VisibleSpaces(Actor actor, string? invite = null)
    {
        if (actor.ConnectorWorkspaceId is not null) return Spaces().Where(s => s.Access == SpaceAccess.Open);
        var (joined, managed) = (JoinedSpaces(actor), ManagedSpaces(actor).Select(s => s.Id));
        return Spaces().Where(s => s.Access != SpaceAccess.Invite ||
            invite != null && s.InviteCode == invite || joined.Contains(s.Id) || managed.Contains(s.Id));
    }

    /// <summary>The Spaces the actor is in, whose posts they read.</summary>
    public IQueryable<Guid> JoinedSpaces(Actor actor)
    {
        var self = actor.ConnectorWorkspaceId is null ? actor.ProfileId : null;
        return Spaces().Where(s => db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.AuthorId == self && SpaceRoles.In.Contains(m.Role))).Select(s => s.Id);
    }

    /// <summary>
    /// The Spaces the actor manages, deleted and hidden ones included: the person's own and those of the teams they are an Owner
    /// or Admin of. Only signed in themselves, and not while they are suspended.
    /// </summary>
    public IQueryable<Space> ManagedSpaces(Actor actor)
    {
        var managed = ManagedWorkspaces(actor);
        return db.Spaces.Where(s => managed.Contains(s.WorkspaceId));
    }

    /// <summary>The Spaces in which the actor lets people in and removes posts and people: as one of its moderators, or because they manage it.</summary>
    public IQueryable<Space> ModeratedSpaces(Actor actor)
    {
        var (self, suspended, managed) = (actor.IsScoped ? null : actor.ProfileId, Suspended(), ManagedSpaces(actor).Select(s => s.Id));
        return Spaces().Where(s => managed.Contains(s.Id) ||
            db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.AuthorId == self && m.Role == SpaceRoles.Moderator) && !suspended.Any(p => p.Id == self));
    }

    public async Task<Space> ReadSpace(Actor actor, string slug, string? invite, CancellationToken ct) =>
        await VisibleSpaces(actor, invite).SingleOrDefaultAsync(s => s.Slug == slug, ct) ?? throw NotFound();

    /// <summary>A Space the actor moderates. 403 for one they only see.</summary>
    public async Task<Space> RequireModerator(Actor actor, string slug, CancellationToken ct)
    {
        RequireHuman(actor);
        if (await ModeratedSpaces(actor).SingleOrDefaultAsync(s => s.Slug == slug, ct) is { } space) return space;
        await ReadSpace(actor, slug, null, ct);
        throw new RuleException(403, "Only the moderators of this Space can do this.");
    }

    /// <summary>A Space the actor manages, also a hidden one, and with <paramref name="deleted"/> only a deleted one.</summary>
    public async Task<Space> RequireSpaceManager(Actor actor, string slug, CancellationToken ct, bool deleted = false)
    {
        RequireHuman(actor);
        if (await ManagedSpaces(actor).SingleOrDefaultAsync(s => s.Slug == slug && s.DeletedAt != null == deleted, ct) is { } space) return space;
        await ReadSpace(actor, slug, null, ct);
        throw new RuleException(403, "Only whoever this Space belongs to can do this.");
    }

    /// <summary>The Space that this author writes in: they are in it, under their own name.</summary>
    public async Task<Space> RequireSpaceVoice(Actor actor, Author author, Guid spaceId, CancellationToken ct)
    {
        if (author.Kind == ProfileKinds.Team) throw new RuleException(400, "Write in a Space under your own name.");
        var openOnly = actor.ConnectorWorkspaceId is not null;
        if (await Spaces().SingleOrDefaultAsync(s => s.Id == spaceId && (!openOnly || s.Access == SpaceAccess.Open) &&
                db.SpaceMembers.Any(m => m.SpaceId == spaceId && m.AuthorId == author.Id && SpaceRoles.In.Contains(m.Role)), ct) is { } space) return space;
        var seen = await VisibleSpaces(actor).Where(s => s.Id == spaceId).Select(s => s.Name).SingleOrDefaultAsync(ct) ?? throw NotFound();
        throw new RuleException(403, $"Join {seen} to write in it.");
    }
}
