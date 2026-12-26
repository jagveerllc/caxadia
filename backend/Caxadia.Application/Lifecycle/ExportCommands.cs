using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Caxadia.Application.Lifecycle;

/// <summary>
/// An export as its requester sees it. <c>WorkspaceSlug</c> names a team export's team.
/// <c>DownloadUrl</c> is set while the file can be downloaded by this person.
/// </summary>
public sealed record ExportDto(Guid Id, string Kind, Guid? WorkspaceId, string? WorkspaceSlug, string State, DateTimeOffset CreatedAt, DateTimeOffset? ReadyAt,
    DateTimeOffset? ExpiresAt, long? ByteLength, string? DownloadUrl);

/// <summary>
/// Asks for an export of the signed-in person's own account (<c>POST /api/me/exports</c>, 202). Not for agents and keys; one pending
/// export per person. Allowed while suspended.
/// </summary>
public sealed record RequestAccountExportCommand(Actor Actor) : IRequest<ExportDto>, IWriteRequest;

public sealed class RequestAccountExportCommandHandler(ICaxadiaDbContext db, ExportViews views, TimeProvider time) : IRequestHandler<RequestAccountExportCommand, ExportDto>
{
    public async Task<ExportDto> Handle(RequestAccountExportCommand request, CancellationToken ct)
    {
        // Agents and delegated (caxk_) tokens are refused: exports are human-only operations.
        ContentAccess.RequireHuman(request.Actor);
        var export = new Export { RequestedById = request.Actor.Require(), Kind = "account", CreatedAt = LifecycleTime.Now(time) };
        await ExportQueue.Add(db, export, ct);
        return await views.View(export, ct);
    }
}

/// <summary>
/// Asks for an export of a team (a human Owner; <c>POST /api/workspaces/{slug}/exports</c>, 202): the team and agent
/// profiles, every team and agent post and article (team-only and drafts included) with revisions and images, the
/// members and the team audit log. Not a member: 404; below Owner: 403.
/// </summary>
public sealed record RequestTeamExportCommand(Actor Actor, string Slug) : IRequest<ExportDto>, IWriteRequest;

public sealed class RequestTeamExportCommandHandler(ICaxadiaDbContext db, ContentAccess access, ExportViews views, TimeProvider time) : IRequestHandler<RequestTeamExportCommand, ExportDto>
{
    public async Task<ExportDto> Handle(RequestTeamExportCommand request, CancellationToken ct)
    {
        var actor = request.Actor;
        ContentAccess.RequireHuman(actor);   // before any lookup, so a token learns nothing about the slug
        var workspaceId = await WorkspaceLookup.IdBySlug(db, request.Slug, ct);
        var membership = await access.RequireMembership(actor, workspaceId, false, ct);
        if (membership.Role != "Owner") throw new RuleException(403, "Only an Owner can export this team.");
        var workspace = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == workspaceId, ct);
        if (workspace.Kind != "team") throw new RuleException(400, "Your Personal workspace is part of your account export.");
        var export = new Export { RequestedById = actor.Require(), Kind = "team", WorkspaceId = workspaceId, CreatedAt = LifecycleTime.Now(time) };
        await ExportQueue.Add(db, export, ct);
        return await views.View(export, ct);
    }
}

/// <summary>
/// The signed-in human's latest 20 exports, newest first (<c>GET /api/me/exports</c>).
/// </summary>
public sealed record ListMyExportsQuery(Actor Actor) : IRequest<ExportDto[]>;

public sealed class ListMyExportsQueryHandler(ICaxadiaDbContext db, ExportViews views) : IRequestHandler<ListMyExportsQuery, ExportDto[]>
{
    public async Task<ExportDto[]> Handle(ListMyExportsQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        var exports = await db.Exports.AsNoTracking().Where(e => e.RequestedById == self)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).Take(20).ToListAsync(ct);
        var result = new List<ExportDto>();
        foreach (var export in exports) result.Add(await views.View(export, ct));
        return result.ToArray();
    }
}

/// <summary>A ready export's ZIP, opened for streaming to its requester. The caller disposes it.</summary>
public sealed record ExportDownload(Stream Content, long Length, string FileName) : IDisposable
{
    public void Dispose() => Content.Dispose();
}

/// <summary>
/// Opens a ready export for its requester (<c>GET /api/me/exports/{id}/download</c>). Anyone else's export, and a team
/// export once the requester is no longer the team's Owner, is 404; the
/// requester's own export that isn't ready is 409, and an expired one 410.
/// </summary>
public sealed record DownloadExportQuery(Actor Actor, Guid Id) : IRequest<ExportDownload>;

public sealed class DownloadExportQueryHandler(ICaxadiaDbContext db, ExportStore store, TimeProvider time) : IRequestHandler<DownloadExportQuery, ExportDownload>
{
    public async Task<ExportDownload> Handle(DownloadExportQuery request, CancellationToken ct)
    {
        ContentAccess.RequireHuman(request.Actor);
        var self = request.Actor.Require();
        var export = await db.Exports.AsNoTracking().SingleOrDefaultAsync(e => e.Id == request.Id && e.RequestedById == self, ct) ?? throw ContentAccess.NotFound();
        if (export.Kind == "team" && !await TeamExports.IsOwner(db, self, export.WorkspaceId, ct)) throw ContentAccess.NotFound();
        if (export.State == "expired" || export.State == "ready" && export.ExpiresAt <= time.GetUtcNow())
            throw new RuleException(410, "This export has expired. Ask for a new one.");
        if (export.State != "ready") throw new RuleException(409, "This export isn't ready.");
        var slug = await db.Workspaces.Where(w => export.Kind == "team" ? w.Id == export.WorkspaceId : w.ProfileId == self).Select(w => w.Slug).SingleAsync(ct);
        var content = await store.OpenReadAsync(export, ct);
        return new ExportDownload(content, export.ByteLength ?? 0, $"caxadia-{export.Kind}-{slug}-{export.CreatedAt:yyyyMMdd}.zip");
    }
}

/// <summary>Builds <see cref="ExportDto"/>s.</summary>
public sealed class ExportViews(ICaxadiaDbContext db, TimeProvider time)
{
    public async Task<ExportDto> View(Export export, CancellationToken ct)
    {
        string? slug = null;
        var downloadable = export.State == "ready" && (export.ExpiresAt is null || export.ExpiresAt > time.GetUtcNow());
        if (export.WorkspaceId is { } workspaceId)
        {
            slug = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Slug).SingleOrDefaultAsync(ct);
            downloadable = downloadable && await TeamExports.IsOwner(db, export.RequestedById, workspaceId, ct);
        }
        return new ExportDto(export.Id, export.Kind, export.WorkspaceId, slug, export.State, export.CreatedAt, export.ReadyAt, export.ExpiresAt, export.ByteLength,
            downloadable ? $"/api/me/exports/{export.Id}/download" : null);
    }
}

internal static class ExportQueue
{
    // Queues the export. A second pending one for the same person is 409, also when two requests race (the partial
    // unique index).
    public static async Task Add(ICaxadiaDbContext db, Export export, CancellationToken ct)
    {
        if (await db.Exports.AnyAsync(e => e.RequestedById == export.RequestedById && e.State == "pending", ct)) throw Pending();
        db.Exports.Add(export);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Exports_RequestedById_Pending" })
        {
            db.Exports.Entry(export).State = EntityState.Detached;
            throw Pending();
        }
    }

    private static RuleException Pending() => new(409, "An export is already being prepared. Wait for it to finish before asking for another.");
}

internal static class TeamExports
{
    // Whether the profile is a human Owner of the team now.
    public static Task<bool> IsOwner(ICaxadiaDbContext db, string profileId, Guid? workspaceId, CancellationToken ct) =>
        db.Memberships.AnyAsync(m => m.WorkspaceId == workspaceId && m.ProfileId == profileId && m.Role == "Owner", ct);
}
