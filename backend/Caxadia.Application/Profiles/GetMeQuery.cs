using Caxadia.Application.Abstractions;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Profiles;

/// <summary>The actor's profile and workspaces (<c>GET /api/me</c>, MCP <c>get_me</c>; chat reads the workspaces from it).</summary>
public sealed record GetMeQuery(Actor Actor) : IRequest<MeDto>;

public sealed class GetMeQueryHandler(ICaxadiaDbContext db, ProfileViews profiles, WorkspaceViews workspaces) : IRequestHandler<GetMeQuery, MeDto>
{
    public async Task<MeDto> Handle(GetMeQuery request, CancellationToken ct)
    {
        var id = request.Actor.Require();
        var profile = await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        return new(profile is null ? ProfileViews.Unknown(id, request.Actor.IsAgent ? ProfileKinds.Agent : ProfileKinds.Person) : await profiles.View(profile, request.Actor, ct),
            await workspaces.ForMember(request.Actor, ct), await db.ProfileRelations.CountAsync(r => r.SourceId == id && r.Kind == RelationKinds.Follow, ct));
    }
}
