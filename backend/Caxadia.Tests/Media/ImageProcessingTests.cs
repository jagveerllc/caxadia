using System.Text;
using Caxadia.Application.Media;
using Caxadia.Infrastructure.Media;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// The SkiaSharp pipeline on its own: type sniffing, the pixel guard, scaling, orientation, cropping and
// re-encoding without metadata.
public sealed class ImageProcessingTests : IDisposable
{
    private static readonly ImageLimits Defaults = new(4096, 40_000_000);
    private readonly SkiaImageProcessor processor = new();

    public void Dispose() => processor.Dispose();

    private Task<ProcessedImage> Process(byte[] content, ImageLimits? limits = null) => processor.ProcessAsync(content, limits ?? Defaults, default);

    [Theory]
    [InlineData("png", ImageTypes.Png)]
    [InlineData("jpeg", ImageTypes.Jpeg)]
    [InlineData("webp", ImageTypes.Webp)]
    [InlineData("gif", ImageTypes.Png)]
    public async Task EachAcceptedTypeIsReencoded(string kind, string expected)
    {
        var input = kind switch { "png" => Png(), "jpeg" => Jpeg(), "webp" => Webp(), _ => TwoFrameGif() };
        var image = await Process(input);
        Assert.Equal(expected, image.ContentType);
        Assert.Equal(expected, ImageTypes.Detect(image.Content));
    }

    [Fact]
    public async Task TheTypeComesFromTheBytesNotTheName()
    {
        Assert.Null(ImageTypes.Detect("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8));
        foreach (var bytes in new[]
                 {
                     "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray(),
                     "plain text, not an image"u8.ToArray(),
                     "BM\0\0\0\0\0\0\0\0"u8.ToArray(),
                     // A GIF header in front of HTML (a polyglot): it sniffs as GIF but doesn't decode.
                     "GIF89a<html><script>alert(1)</script></html>"u8.ToArray(),
                     // Half a JPEG.
                     Jpeg(200, 100)[..300],
                 })
        {
            var refused = await Assert.ThrowsAsync<UnsupportedImageException>(() => Process(bytes));
            Assert.Equal("unsupported-image", refused.Code);
            Assert.Equal(400, refused.Status);
        }
    }

    [Fact]
    public async Task APixelBombIsRefusedFromItsHeader()
    {
        var bomb = PngClaiming(50_000, 50_000);
        var refused = await Assert.ThrowsAsync<UnsupportedImageException>(() => Process(bomb));
        Assert.Contains("50000×50000", refused.Message);
        // Under a smaller guard, an honest image over it is refused too.
        await Assert.ThrowsAsync<UnsupportedImageException>(() => Process(Png(40, 20), new ImageLimits(4096, 799)));
        Assert.Equal(40, (await Process(Png(40, 20), new ImageLimits(4096, 800))).Width);
    }

    [Fact]
    public async Task ImagesAreScaledDownToTheLongestSide()
    {
        var wide = await Process(Jpeg(400, 100), new ImageLimits(64, 40_000_000));
        Assert.Equal((64, 16), (wide.Width, wide.Height));
        var tall = await Process(Png(50, 300), new ImageLimits(150, 40_000_000));
        Assert.Equal((25, 150), (tall.Width, tall.Height));
        var small = await Process(Png(40, 20));
        Assert.Equal((40, 20), (small.Width, small.Height));
        // A large JPEG decodes at a reduced scale, and still comes out at exactly the requested size.
        var photo = await Process(Jpeg(1600, 1200), new ImageLimits(300, 40_000_000));
        Assert.Equal((300, 225), (photo.Width, photo.Height));
    }

    [Fact]
    public async Task JpegExifWithGpsIsStrippedAndItsOrientationApplied()
    {
        // Stored 40 × 20 (red left, blue right) with orientation 6: shown rotated 90° clockwise, so red on top.
        var input = JpegWithExif(40, 20, orientation: 6);
        Assert.Contains(Marker, Encoding.ASCII.GetString(input));
        Assert.Contains((byte)0xE1, JpegMarkers(input));

        var image = await Process(input);
        Assert.Equal((20, 40), (image.Width, image.Height));
        Assert.True(IsReddish(PixelAt(image.Content, 10, 5)), "the top should be the stored left half (red)");
        Assert.True(IsBluish(PixelAt(image.Content, 10, 34)), "the bottom should be the stored right half (blue)");

        var text = Encoding.ASCII.GetString(image.Content);
        Assert.DoesNotContain(Marker, text);
        Assert.DoesNotContain("Exif", text);
        // No APP1 (EXIF, XMP), APP2 (ICC), APP13 (IPTC) or COM segment: only JFIF and the image's own tables.
        var markers = JpegMarkers(image.Content);
        Assert.DoesNotContain((byte)0xE1, markers);
        Assert.DoesNotContain((byte)0xE2, markers);
        Assert.DoesNotContain((byte)0xED, markers);
        Assert.DoesNotContain((byte)0xFE, markers);
    }

    [Theory]
    [InlineData(1, 40, 20, true)]
    [InlineData(3, 40, 20, false)]
    [InlineData(8, 20, 40, false)]
    public async Task EveryOrientationComesOutUpright(ushort orientation, int width, int height, bool redFirst)
    {
        var image = await Process(JpegWithExif(40, 20, orientation));
        Assert.Equal((width, height), (image.Width, image.Height));
        // The first pixel's half: 1 keeps red on the left; 3 (180°) puts blue there; 8 (90° counter-clockwise) puts blue on top.
        Assert.Equal(redFirst, IsReddish(PixelAt(image.Content, 3, 3)));
    }

    [Fact]
    public async Task PngTextChunksAreDropped()
    {
        var input = PngWithText();
        Assert.Contains("tEXt", PngChunks(input));
        var image = await Process(input);
        // Pixels and how to read them (sBIT: significant bits) only; no text, EXIF, ICC profile or timestamp.
        Assert.Empty(PngChunks(image.Content).Except(["IHDR", "sBIT", "IDAT", "IEND"]));
        Assert.DoesNotContain(Marker, Encoding.ASCII.GetString(image.Content));
        // Transparency survives.
        var transparent = await Process(Png(40, 20, alpha: true));
        Assert.Equal(ImageTypes.Png, transparent.ContentType);
    }

    [Fact]
    public async Task AnAnimatedGifKeepsItsFirstFrameAsPng()
    {
        var image = await Process(TwoFrameGif());
        Assert.Equal(ImageTypes.Png, image.ContentType);
        Assert.Equal((4, 4), (image.Width, image.Height));
        Assert.True(IsReddish(PixelAt(image.Content, 1, 1)), "the first frame is red");
    }
}
