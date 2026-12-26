using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Posts;
using Caxadia.Application.Search;
using Caxadia.Application.Views;
using Caxadia.Domain;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Mentions;

/// <summary>
/// Who a post would mention (<c>GET /api/mentions</c>): the profiles that could read it as this author's, in the own
/// conversations of <paramref name="TeamId"/>, in <paramref name="SpaceId"/> or for everyone, and that the caller sees; or those a comment on the team's draft
/// <paramref name="DraftId"/> would, who are the people who can edit it. With <paramref name="Query"/> up to 8 whose handle or a word of whose name starts with it, those the caller follows
/// first. With <paramref name="Handles"/>, separated by commas, the ones of these that exist.
/// </summary>
public sealed record ListMentionsQuery(Actor Actor, string AuthorId, Guid? TeamId, string? Query, string? Handles, Guid? DraftId = null, Guid? SpaceId = null) : IRequest<ProfileDto[]>;

public sealed class ListMentionsQueryValidator : AbstractValidator<ListMentionsQuery>
{
    public ListMentionsQueryValidator()
    {
        RuleFor(x => x.Query).Must((x, query) => query is null != x.Handles is null).WithMessage("Send either query or handles.");
        RuleFor(x => x.Query).Must(query => query!.Trim().Length is >= 1 and <= 50).WithMessage("Search for 1 to 50 characters.").When(x => x.Query is not null);
        RuleFor(x => x.Handles).Must(handles => handles!.Split(',').Length <= PostMentions.MaxHandles)
            .WithMessage($"Ask for at most {PostMentions.MaxHandles} handles.").When(x => x.Handles is not null);
    }
}

public sealed class ListMentionsQueryHandler(ICaxadiaDbContext db, ContentAccess access, DraftComments comments, ProfileViews profiles) : IRequestHandler<ListMentionsQuery, ProfileDto[]>
{
    private const int Suggested = 8;

    public async Task<ProfileDto[]> Handle(ListMentionsQuery request, CancellationToken ct)
    {
        var self = request.Actor.Require();
        var author = await access.AuthorizeAuthor(request.Actor, request.AuthorId, ct);
        if (request.TeamId is { } team) await access.RequireTeamVoice(request.Actor, author, team, reply: true, ct);
        var space = request.SpaceId is { } spaceId ? await access.RequireSpaceVoice(request.Actor, author, spaceId, ct) : null;
        var post = new Post
        {
            AuthorId = author.Id, WorkspaceId = request.TeamId ?? author.WorkspaceId, SpaceId = space?.Id, Status = "published",
            Audience = request.TeamId is not null ? "team" : space is null or { Access: SpaceAccess.Open } ? "instance" : "space",
        };
        var visible = access.VisibleProfiles(request.Actor);
        var draft = request.DraftId is { } id ? await comments.Draft(request.Actor, id, ct) : default;
        var readers = (draft.Post is null ? access.Readers(post) : access.DraftEditors(draft.Post, draft.Author)).Where(p => visible.Any(v => v.Id == p.Id));
        if (request.Handles is { } list)
        {
            var handles = list.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return await profiles.Views(await readers.Where(p => p.Handle != null && handles.Contains(p.Handle)).OrderBy(p => p.Handle).ToListAsync(ct), request.Actor, ct);
        }

        var start = SearchQueries.StartingWith(request.Query!.Trim().ToLowerInvariant());
        var word = "% " + start;
        var rows = await readers.Where(p => p.Id != self && p.Id != author.Id)
            .Where(p => p.Handle != null && (EF.Functions.Like(p.Handle, start, @"\") || EF.Functions.Like(p.Name!.ToLower(), start, @"\") ||
                EF.Functions.Like(p.Name!.ToLower(), word, @"\")))
            .OrderByDescending(p => db.ProfileRelations.Any(r => r.Kind == RelationKinds.Follow && r.SourceId == self && r.TargetId == p.Id))
            .ThenByDescending(p => EF.Functions.Like(p.Handle!, start, @"\")).ThenBy(p => p.Handle)
            .Take(Suggested).ToListAsync(ct);
        return await profiles.Views(rows, request.Actor, ct);
    }
}
