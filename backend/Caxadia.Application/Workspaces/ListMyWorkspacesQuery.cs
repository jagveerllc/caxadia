using MediatR;

namespace Caxadia.Application.Workspaces;

/// <summary>The actor's workspaces with its role in each: Personal first, then teams by name (<c>GET /api/workspaces</c>).</summary>
public sealed record ListMyWorkspacesQuery(Actor Actor) : IRequest<WorkspaceDto[]>;

public sealed class ListMyWorkspacesQueryHandler(WorkspaceViews views) : IRequestHandler<ListMyWorkspacesQuery, WorkspaceDto[]>
{
    public Task<WorkspaceDto[]> Handle(ListMyWorkspacesQuery request, CancellationToken ct) => views.ForMember(request.Actor, ct);
}
