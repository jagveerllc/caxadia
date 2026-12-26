using Jagveer.Platform.Runtime.Storage;
using Microsoft.Extensions.Options;

namespace Caxadia.Application.Media;

/// <summary>The <c>Media</c> configuration section: image uploads, attachments and their URLs.</summary>
public sealed class MediaOptions
{
    public const string SectionName = "Media";

    /// <summary>Images per post or article.</summary>
    public int MaxImagesPerPost { get; set; } = 4;

    /// <summary>The largest image upload in bytes; at most <c>Storage:MaxFileBytes</c>.</summary>
    public long MaxImageBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Stored images are scaled down so their longest side is at most this many pixels.</summary>
    public int MaxDimension { get; set; } = 4096;

    /// <summary>
    /// The most pixels (width × height) an uploaded image may declare, read from its header before anything is decoded:
    /// the decompression-bomb guard.
    /// </summary>
    public long MaxSourcePixels { get; set; } = 40_000_000;

    /// <summary>Refuse to attach an image without alt text (400 <c>alt-text-required</c>). The composer always asks.</summary>
    public bool RequireAltText { get; set; }

    /// <summary>Unattached uploads are deleted after this many hours; 0 keeps them.</summary>
    public int UnattachedHours { get; set; } = 24;

    /// <summary>The most uploads one person or agent may have waiting to be attached (409 <c>too-many-unattached-images</c>).</summary>
    public int MaxUnattachedImages { get; set; } = 40;

    /// <summary>How long a signed media URL works, in minutes.</summary>
    public int SignedUrlMinutes { get; set; } = 30;
}

/// <summary>
/// Fails startup on media settings outside their ranges, or an image cap above <c>Storage:MaxFileBytes</c>.
/// </summary>
public sealed class MediaOptionsValidator(IOptions<StorageOptions> storage) : IValidateOptions<MediaOptions>
{
    public ValidateOptionsResult Validate(string? name, MediaOptions options)
    {
        var errors = new List<string>();
        if (options.MaxImagesPerPost is < 1 or > 20)
            errors.Add("Media:MaxImagesPerPost must be 1 to 20.");
        // Unusable Storage settings are reported by their own validator, once; this one then checks the range alone.
        long maxFileBytes;
        try
        {
            maxFileBytes = storage.Value.MaxFileBytes;
        }
        catch (OptionsValidationException)
        {
            maxFileBytes = StorageOptions.LargestMaxFileBytes;
        }
        if (options.MaxImageBytes < 1 || options.MaxImageBytes > maxFileBytes)
            errors.Add($"Media:MaxImageBytes must be between 1 and Storage:MaxFileBytes ({maxFileBytes}).");
        if (options.MaxDimension is < 64 or > 16384)
            errors.Add("Media:MaxDimension must be 64 to 16384.");
        if (options.MaxSourcePixels is < 1 or > 250_000_000)
            errors.Add("Media:MaxSourcePixels must be 1 to 250000000.");
        if (options.UnattachedHours is < 0 or > 8760)
            errors.Add("Media:UnattachedHours must be 0 (keep) to 8760.");
        if (options.MaxUnattachedImages < options.MaxImagesPerPost || options.MaxUnattachedImages > 1000)
            errors.Add("Media:MaxUnattachedImages must be Media:MaxImagesPerPost to 1000.");
        if (options.SignedUrlMinutes is < 1 or > 1440)
            errors.Add("Media:SignedUrlMinutes must be 1 to 1440.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
