using Caxadia.Application.Media;
using SkiaSharp;

namespace Caxadia.Infrastructure.Media;

/// <summary>
/// <see cref="IImageProcessor"/> with SkiaSharp (MIT; the Linux native library ships in the
/// <c>SkiaSharp.NativeAssets.Linux.NoDependencies</c> package, so the runtime image needs nothing installed). The image
/// is decoded into sRGB pixels and drawn once, through one matrix that applies the EXIF orientation and the
/// scaling, onto an untagged canvas; the encoders then write pixels only, so no EXIF, GPS, XMP, ICC or comment block
/// from the upload survives.
/// </summary>
public sealed class SkiaImageProcessor : IImageProcessor, IDisposable
{
    public const int JpegQuality = 85;
    public const int WebpQuality = 85;

    // A decode holds the whole bitmap in memory (up to Media:MaxSourcePixels × 4 bytes), so at most two run at once.
    private readonly SemaphoreSlim _slots = new(2);

    public async Task<ProcessedImage> ProcessAsync(byte[] content, ImageLimits limits, CancellationToken cancellationToken)
    {
        var type = ImageTypes.Detect(content) ?? throw new UnsupportedImageException("Upload a PNG, JPEG, WebP or GIF image.");
        await _slots.WaitAsync(cancellationToken);
        try
        {
            return Process(content, type, limits);
        }
        finally
        {
            _slots.Release();
        }
    }

    public void Dispose() => _slots.Dispose();

    private static ProcessedImage Process(byte[] content, string type, ImageLimits limits)
    {
        using var data = SKData.CreateCopy(content);
        using var codec = SKCodec.Create(data) ?? throw Undecodable();
        if (codec.EncodedFormat != FormatOf(type))
            throw Undecodable();

        // The header's size, before any pixel is decoded: the decompression-bomb guard.
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        if (width < 1 || height < 1)
            throw Undecodable();
        if ((long)width * height > limits.MaxSourcePixels)
            throw new UnsupportedImageException(
                $"The image is {width}×{height} pixels; at most {limits.MaxSourcePixels:N0} pixels are accepted.");

        // The upright size, and the size it ends up.
        var origin = codec.EncodedOrigin;
        var turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var (uprightWidth, uprightHeight) = turned ? (height, width) : (width, height);
        var scale = Math.Min(1.0, (double)limits.MaxDimension / Math.Max(uprightWidth, uprightHeight));
        var outWidth = Math.Max(1, (int)Math.Round(uprightWidth * scale));
        var outHeight = Math.Max(1, (int)Math.Round(uprightHeight * scale));

        // JPEG decodes at 1/2, 1/4 or 1/8 scale directly, which keeps a large photo's memory down; never below the output.
        var decodeWidth = width;
        var decodeHeight = height;
        if (scale < 1 && codec.EncodedFormat == SKEncodedImageFormat.Jpeg)
        {
            var scaled = codec.GetScaledDimensions((float)scale);
            if (scaled.Width >= Math.Ceiling(width * scale) && scaled.Height >= Math.Ceiling(height * scale) && scaled.Width <= width)
                (decodeWidth, decodeHeight) = (scaled.Width, scaled.Height);
        }

        var opaque = codec.Info.AlphaType == SKAlphaType.Opaque;
        var alphaType = opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var decodeInfo = new SKImageInfo(decodeWidth, decodeHeight, SKColorType.Rgba8888, alphaType, SKColorSpace.CreateSrgb());
        using var decoded = new SKBitmap(decodeInfo);
        // Frame 0 only: an animated GIF or WebP keeps its first frame.
        if (codec.GetPixels(decodeInfo, decoded.GetPixels()) != SKCodecResult.Success)
            throw Undecodable();

        // Orientation, then the scale to the output size.
        var orient = Orientation(origin, decodeWidth, decodeHeight);
        var (decodedUprightWidth, decodedUprightHeight) = turned ? (decodeHeight, decodeWidth) : (decodeWidth, decodeHeight);
        var matrix = SKMatrix.Concat(SKMatrix.CreateScale((float)outWidth / decodedUprightWidth, (float)outHeight / decodedUprightHeight), orient);

        // The output canvas has no color space: the sRGB pixels are written untagged, so no ICC profile is embedded.
        var output = OutputOf(type);
        var outputAlpha = output == SKEncodedImageFormat.Jpeg ? SKAlphaType.Opaque : alphaType;
        using var target = new SKBitmap(new SKImageInfo(outWidth, outHeight, SKColorType.Rgba8888, outputAlpha));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(decoded))
        {
            canvas.Clear(output == SKEncodedImageFormat.Jpeg ? SKColors.White : SKColors.Transparent);
            canvas.SetMatrix(matrix);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var encoded = target.Encode(output, output == SKEncodedImageFormat.Webp ? WebpQuality : JpegQuality)
            ?? throw new InvalidOperationException($"SkiaSharp couldn't encode a {output} image.");
        return new ProcessedImage(encoded.ToArray(), ContentTypeOf(output), outWidth, outHeight);
    }

    /// <summary>Maps stored pixels to upright ones for an EXIF orientation (TIFF tag 274, values 1 to 8).</summary>
    private static SKMatrix Orientation(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity
    };

    private static SKEncodedImageFormat FormatOf(string type) => type switch
    {
        ImageTypes.Png => SKEncodedImageFormat.Png,
        ImageTypes.Jpeg => SKEncodedImageFormat.Jpeg,
        ImageTypes.Gif => SKEncodedImageFormat.Gif,
        ImageTypes.Webp => SKEncodedImageFormat.Webp,
        _ => throw Undecodable()
    };

    // JPEG to JPEG, PNG to PNG, WebP to WebP, GIF (its first frame) to PNG.
    private static SKEncodedImageFormat OutputOf(string type) => type switch
    {
        ImageTypes.Jpeg => SKEncodedImageFormat.Jpeg,
        ImageTypes.Webp => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Png
    };

    private static string ContentTypeOf(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => ImageTypes.Jpeg,
        SKEncodedImageFormat.Webp => ImageTypes.Webp,
        _ => ImageTypes.Png
    };

    private static UnsupportedImageException Undecodable() =>
        new("The image couldn't be read. Upload a complete PNG, JPEG, WebP or GIF image.");
}
