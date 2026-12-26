using System.Globalization;
using Caxadia.Application.Common;
using Jagveer.Platform.Runtime;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>
/// Media URLs, relative to the instance's origin:
/// <c>/api/media/{id}/content?v={viewer}&amp;e={unix seconds}&amp;s={base64url HMAC-SHA256 of "media\n{id}\n{v}\n{e}"}</c>,
/// signed with <c>App:SigningSecret</c>. A URL is bound to the one viewer it was made for
/// (a profile id, or <c>0</c> for anonymous) and the content route re-checks that viewer's access on every request, so
/// it never outlives the access it stands for, only the bytes' cache. Anonymous viewers get the unsigned path.
/// An agent's or a delegated token's URL is also bound to the credential it was made through:
/// <c>?v={agent}&amp;c={credential}&amp;e=...&amp;s={HMAC of "media\n{id}\n{v}\n{c}\n{e}"}</c>, and the route
/// re-resolves exactly that credential, so revoking it ends the URL even while the agent holds another.
/// </summary>
public sealed class MediaUrls(AppSecret secret, IOptions<MediaOptions> media, TimeProvider time)
{
    private const string Purpose = "media";

    /// <summary>The <c>v</c> of a URL signed for an anonymous viewer.</summary>
    public const string AnonymousViewer = "0";

    /// <summary>Slack for clocks between replicas, on top of <c>Media:SignedUrlMinutes</c>.</summary>
    private const long SkewSeconds = 60;

    /// <summary>
    /// The URL <paramref name="viewer"/> gets for an image: signed for them, and for an actor acting through a credential
    /// (an agent's, or a delegated API key) bound to that credential too; unsigned when anonymous. A scoped actor
    /// without a credential id gets the unsigned URL, which never shows more than an anonymous reader sees.
    /// </summary>
    public string For(Guid mediaId, Actor viewer) => viewer.ProfileId is not { } id ? Unsigned(mediaId)
        : viewer.CredentialId is { } credential ? Signed(mediaId, id, credential.ToString("D"), Expiry())
        : viewer.IsScoped ? Unsigned(mediaId)
        : Signed(mediaId, id, Expiry());

    public static string Unsigned(Guid mediaId) => $"/api/media/{mediaId:D}/content";

    public string Signed(Guid mediaId, string viewer, long expires)
    {
        var e = expires.ToString(CultureInfo.InvariantCulture);
        return $"{Unsigned(mediaId)}?v={viewer}&e={e}&s={secret.Sign(Purpose, Message(mediaId, viewer, null, e))}";
    }

    public string Signed(Guid mediaId, string viewer, string credential, long expires)
    {
        var e = expires.ToString(CultureInfo.InvariantCulture);
        return $"{Unsigned(mediaId)}?v={viewer}&c={credential}&e={e}&s={secret.Sign(Purpose, Message(mediaId, viewer, credential, e))}";
    }

    /// <summary>
    /// When a URL made now expires: <c>Media:SignedUrlMinutes</c> ahead, rounded down to a sixth of that, so a page
    /// reloaded within a few minutes gets the same URLs and the browser reuses its cached images.
    /// </summary>
    public long Expiry()
    {
        var lifetime = media.Value.SignedUrlMinutes * 60L;
        var step = Math.Max(1, lifetime / 6);
        var earliest = time.GetUtcNow().ToUnixTimeSeconds() + lifetime - step;
        return (earliest / step + 1) * step;
    }

    /// <summary>
    /// Whether the parameters are a valid, unexpired signature for <paramref name="mediaId"/>. <paramref name="viewer"/>
    /// is the profile it was made for, null for anonymous; <paramref name="credential"/> the agent credential it was made
    /// through, null without <c>c</c>; <paramref name="expires"/> its expiry in unix seconds.
    /// </summary>
    public bool TryVerify(Guid mediaId, string? v, string? c, string? e, string? s, out string? viewer, out Guid? credential, out long expires)
    {
        viewer = null;
        credential = null;
        expires = 0;
        if (string.IsNullOrEmpty(v) || string.IsNullOrEmpty(e) || string.IsNullOrEmpty(s))
            return false;
        if (v != AnonymousViewer)
        {
            if (v.Length > 64 || !v.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
                return false;
            viewer = v;
        }
        if (c is not null)
        {
            if (viewer is null || !Guid.TryParseExact(c, "D", out var credentialId) || credentialId.ToString("D") != c)
                return false;
            credential = credentialId;
        }
        if (e.Length > 12 || !e.All(char.IsAsciiDigit) || !long.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out expires))
            return false;
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        // Never further ahead than the current setting allows, whatever was signed (a shortened setting applies at once).
        if (expires <= now || expires > now + media.Value.SignedUrlMinutes * 60L + SkewSeconds)
            return false;
        return secret.Verify(Purpose, Message(mediaId, v, c, e), s);
    }

    private static string Message(Guid mediaId, string viewer, string? credential, string expires) =>
        credential is null ? $"media\n{mediaId:D}\n{viewer}\n{expires}" : $"media\n{mediaId:D}\n{viewer}\n{credential}\n{expires}";
}
