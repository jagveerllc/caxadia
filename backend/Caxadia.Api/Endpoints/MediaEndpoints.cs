using Caxadia.Api.Auth;
using Caxadia.Application;
using Caxadia.Application.Media;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Caxadia.Api;

// Image uploads, alt text, and the content route that serves every image.
public static class MediaEndpoints
{
    /// <summary>The content route's response policy: nothing in the image runs, sniffs or frames.</summary>
    public const string ContentSecurityPolicy = "default-src 'none'; sandbox";

    public static RouteGroupBuilder MapMediaEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/media", Upload).DisableAntiforgery().AllowAgents();
        api.MapPatch("/media/{id:guid}", (HttpContext h, ISender s, Guid id, AltTextRequest r, CancellationToken ct) => s.Send(new UpdateMediaCommand(h.CurrentActor(), id, r.AltText), ct)).AllowAgents();
        api.MapGet("/workspaces/{slug}/files/usage", (HttpContext h, ISender s, string slug, CancellationToken ct) => s.Send(new GetFilesUsageQuery(h.CurrentActor(), slug), ct));
        return api;
    }

    /// <summary>
    /// <c>GET /api/media/{id}/content</c>, outside the <c>/api</c> group, because a browser asks for a picture without a
    /// token: <see cref="GetMediaContentQuery"/> authorizes it from the signed URL alone. Its limit leaves room for a few
    /// people behind one address who scroll through pictures.
    /// </summary>
    public static WebApplication MapMediaContentEndpoint(this WebApplication app)
    {
        app.MapGet("/api/media/{id:guid}/content", Content).AllowAnonymous().Limit("images", perMinute: 3000);
        return app;
    }

    private static async Task<IResult> Upload(HttpContext h, ISender sender, IOptions<MediaOptions> media, CancellationToken ct)
    {
        var actor = h.CurrentActor();
        // The handler's own first check, before the body is read: an anonymous or read-only caller sends nothing large.
        MediaRules.RequireUploader(actor);
        var max = media.Value.MaxImageBytes;
        var upload = await Uploads.ReadAsync(h.Request, max, () => new FileTooLargeException(max), ct);
        var altText = upload.Form.TryGetValue("altText", out var value) ? value.ToString() : null;
        var created = await sender.Send(new UploadMediaCommand(actor, upload.Content, altText, h.Request.Headers["Idempotency-Key"].FirstOrDefault()), ct);
        return Results.Created($"/api/media/{created.Id}", created);
    }

    private static async Task<IResult> Content(
        HttpContext h, ISender sender, ImageDownloads downloads, TimeProvider time, Guid id, string? v, string? c, string? e, [FromQuery(Name = "s")] string? signature, CancellationToken ct)
    {
        var content = await sender.Send(new GetMediaContentQuery(id, v, e, signature, c), ct);
        var known = Matches(h.Request.Headers.IfNoneMatch, content.ETag);
        var stream = known ? null : await downloads.OpenAsync(content, ct);
        var headers = h.Response.Headers;
        // Signed: only this viewer's browser keeps it, never past the signature. Unsigned (anonymous, public instance):
        // any cache may keep it, but asks again every time, so the access check runs on every use.
        headers.CacheControl = content.SignedUntil is { } until
            ? $"private, max-age={Math.Clamp(until - time.GetUtcNow().ToUnixTimeSeconds(), 0, 3600)}"
            : "public, no-cache";
        headers.ETag = content.ETag;
        headers.ContentDisposition = "inline";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers["Referrer-Policy"] = "no-referrer";   // The address has a signature in it
        if (stream is null)
            return Results.StatusCode(StatusCodes.Status304NotModified);
        h.Response.ContentLength = content.Image.ByteLength;
        return Results.Stream(stream, content.Image.ContentType);
    }

    private static bool Matches(Microsoft.Extensions.Primitives.StringValues ifNoneMatch, string etag) =>
        ifNoneMatch.SelectMany(value => (value ?? "").Split(','))
            .Select(tag => tag.Trim())
            .Any(tag => tag == "*" || tag == etag || tag == "W/" + etag);

    public sealed record AltTextRequest(string? AltText);
}
