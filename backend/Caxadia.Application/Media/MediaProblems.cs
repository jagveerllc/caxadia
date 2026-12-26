namespace Caxadia.Application.Media;

/// <summary>
/// 400 <c>unsupported-image</c>: not a PNG, JPEG, WebP or GIF image, one that doesn't decode, or one whose header
/// declares more than <c>Media:MaxSourcePixels</c>. <c>allowed</c> lists the accepted types.
/// </summary>
public sealed class UnsupportedImageException : ProblemException
{
    public UnsupportedImageException(string detail)
        : base("unsupported-image", 400, "Unsupported image", detail)
    {
        Extensions = new Dictionary<string, object?> { ["allowed"] = ImageTypes.Allowed };
    }
}

/// <summary>400 <c>alt-text-required</c>: <c>Media:RequireAltText</c> is on and an attached image has no alt text.</summary>
public sealed class AltTextRequiredException : ProblemException
{
    public AltTextRequiredException()
        : base("alt-text-required", 400, "Alt text required", "Describe every image (alt text) before attaching it.")
    {
    }
}

/// <summary>413 <c>file-too-large</c>: an upload over its cap, or what is stored of it. <c>max</c> is the cap in bytes.</summary>
public sealed class FileTooLargeException : ProblemException
{
    public FileTooLargeException(long maxBytes, string what = "The image")
        : base("file-too-large", 413, "File too large", $"{what} is larger than the limit of {FormatSize(maxBytes)}.")
    {
        Extensions = new Dictionary<string, object?> { ["max"] = maxBytes };
    }

    internal static string FormatSize(long bytes) =>
        bytes >= 1L << 30 && bytes % (1L << 30) == 0 ? $"{bytes >> 30} GiB" :
        bytes % (1024 * 1024) == 0 ? $"{bytes / (1024 * 1024)} MiB" : bytes % 1024 == 0 ? $"{bytes / 1024} KiB" : $"{bytes} bytes";
}

/// <summary>409 <c>too-many-unattached-images</c>: the uploader has <c>Media:MaxUnattachedImages</c> (<c>max</c>) uploads no post uses.</summary>
public sealed class TooManyUnattachedImagesException : ProblemException
{
    public TooManyUnattachedImagesException(int max)
        : base("too-many-unattached-images", 409, "Too many images waiting",
            $"{max} of your uploaded images aren't on a post yet. Post some of them, or try again later: unused uploads are deleted after a while.")
    {
        Extensions = new Dictionary<string, object?> { ["max"] = max };
    }
}
