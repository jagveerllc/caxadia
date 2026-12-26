namespace Caxadia.Application.Media;

/// <summary>
/// The image types uploads accept, decided from the bytes, never from the file name or the client's claimed type:
/// PNG, JPEG, GIF and WebP by their signatures. Anything else, SVG included (it can carry script), is refused.
/// </summary>
public static class ImageTypes
{
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Gif = "image/gif";
    public const string Webp = "image/webp";

    public static readonly IReadOnlyList<string> Allowed = [Png, Jpeg, Webp, Gif];

    /// <summary>The image type the bytes start with, or null when they aren't one of <see cref="Allowed"/>.</summary>
    public static string? Detect(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return Png;
        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
            return Jpeg;
        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
            return Gif;
        if (content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
            return Webp;
        return null;
    }
}

/// <summary>How to process one upload: the longest side kept and the header's pixel cap.</summary>
public sealed record ImageLimits(int MaxDimension, long MaxSourcePixels);

/// <summary>A re-encoded image: no metadata, oriented upright, within its limits.</summary>
public sealed record ProcessedImage(byte[] Content, string ContentType, int Width, int Height);

/// <summary>
/// Decodes an upload and re-encodes it: sniffs the type, checks the declared size against
/// <see cref="ImageLimits.MaxSourcePixels"/> before decoding, applies the EXIF orientation, scales down to
/// the limit, and encodes JPEG as JPEG (quality 85), PNG as PNG, WebP as WebP and GIF as PNG (its first frame). Every metadata block (EXIF, GPS, XMP, ICC, comments) is dropped.
/// </summary>
/// <exception cref="UnsupportedImageException">Not an accepted type, too many pixels, or it doesn't decode.</exception>
public interface IImageProcessor
{
    Task<ProcessedImage> ProcessAsync(byte[] content, ImageLimits limits, CancellationToken cancellationToken);
}
