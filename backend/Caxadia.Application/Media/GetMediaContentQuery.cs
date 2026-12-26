using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Authorization;
using Caxadia.Application.Instance;
using Caxadia.Application.Keys;
using Caxadia.Domain;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>Authorized metadata only. ImageDownloads opens the bytes after cache and quota checks.</summary>
public sealed record MediaContent(MediaObject Image, long? SignedUntil, string? ViewerId)
{
    public string ETag => $"\"{Image.Id:N}\"";
}

/// <summary>
/// An image's bytes for <c>GET /api/media/{id}/content</c>. The route sits outside the <c>/api</c>
/// group, so this is its whole authorization; it never looks at the request's credentials, only at the URL's viewer:
/// <list type="bullet">
/// <item>with <c>v</c>, <c>e</c> and <c>s</c>: a valid, unexpired signature for this image, then the viewer it names
/// (anonymous for <c>0</c>); an agent viewer, or a human's delegated token, also needs <c>c</c>, the credential the URL
/// was made through;</item>
/// <item>with none of them: anonymous;</item>
/// <item>anonymous on a private instance: nothing.</item>
/// </list>
/// Then, on every request, that viewer's access as ContentAccess decides it now: an attachment needs its post readable
/// (or a draft the viewer may edit), an unattached upload the viewer to be its uploader,
/// and a deleted image never. Every refusal is the same not-found.
/// </summary>
public sealed record GetMediaContentQuery(Guid MediaId, string? Viewer, string? Expires, string? Signature, string? Credential = null)
    : IRequest<MediaContent>;

public sealed class GetMediaContentQueryHandler(
    ICaxadiaDbContext db, ContentAccess access, MediaUrls urls, AgentAuthentication agents, ApiKeyActors keys,
    IOptions<InstanceOptions> instance)
    : IRequestHandler<GetMediaContentQuery, MediaContent>
{
    public async Task<MediaContent> Handle(GetMediaContentQuery request, CancellationToken ct)
    {
        Actor viewer;
        long? signedUntil = null;
        if (request.Viewer is null && request.Expires is null && request.Signature is null && request.Credential is null)
            viewer = Actor.Anonymous;
        else if (urls.TryVerify(request.MediaId, request.Viewer, request.Credential, request.Expires, request.Signature, out var profileId, out var credentialId, out var expires))
        {
            viewer = profileId is { } id ? await Viewer(id, credentialId, ct) ?? throw ContentAccess.NotFound() : Actor.Anonymous;
            signedUntil = expires;
        }
        else
            throw ContentAccess.NotFound();
        if (viewer.ProfileId is null && instance.Value.IsPrivate)
            throw ContentAccess.NotFound();

        var media = await db.MediaObjects.AsNoTracking().SingleOrDefaultAsync(m => m.Id == request.MediaId && m.DeletedAt == null, ct)
            ?? throw ContentAccess.NotFound();
        if (!await CanRead(viewer, media, ct))
            throw ContentAccess.NotFound();
        return new MediaContent(media, signedUntil, viewer.ProfileId);
    }

    /// <summary>
    /// The actor a URL's viewer stands for now: a human as themselves; an agent only through the credential its URL was
    /// made with, resolved exactly as its bearer token would be now (AgentAuthentication.ForCredential: unrevoked,
    /// unexpired, still a member, not suspended, with that credential's scopes); and a human's workspace API
    /// key likewise through ApiKeyActors.Find (unrevoked, unexpired, the human neither suspended nor gone).
    /// So revocation, lost membership or suspension ends what was signed through a credential. The credential must
    /// belong to the URL's viewer. A team profile never views anything.
    /// </summary>
    private async Task<Actor?> Viewer(string profileId, Guid? credentialId, CancellationToken ct)
    {
        if (credentialId is { } credential)
        {
            var bound = await agents.ForCredential(credential, ct) ?? await keys.Find(credential, ct);
            return bound?.ProfileId == profileId ? bound : null;
        }
        return await access.People().AnyAsync(p => p.Id == profileId, ct)
            ? new Actor(profileId, null, false, new HashSet<string>())
            : null;
    }

    private async Task<bool> CanRead(Actor viewer, MediaObject media, CancellationToken ct)
    {
        if (media.PostId is { } postId)
        {
            try
            {
                await access.ReadPost(viewer, postId, ct, moderating: true);
                return true;
            }
            catch (RuleException error) when (error.Status == 404)
            {
                return false;
            }
        }
        return !viewer.IsWorkspaceKey && viewer.ProfileId is { } self && self == media.UploaderId;
    }
}
