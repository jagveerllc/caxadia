using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace Caxadia.Tests.Media;

// Images built in the test, so every fixture's content is known: plain encodes, a JPEG carrying an EXIF block with GPS
// coordinates, an orientation and a marker string, a PNG with a tEXt chunk, a two-frame GIF and a header-only bomb.
public static class TestImages
{
    public const string Marker = "CAXADIA-SECRET-MARKER";

    /// <summary>Left half red, right half blue, so a rotation shows in the pixels.</summary>
    public static SKBitmap Halves(int width, int height, bool alpha = false)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, alpha ? SKAlphaType.Premul : SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(alpha ? SKColors.Transparent : SKColors.White);
        using var red = new SKPaint { Color = SKColors.Red };
        using var blue = new SKPaint { Color = SKColors.Blue };
        canvas.DrawRect(0, 0, width / 2f, height, red);
        canvas.DrawRect(width / 2f, 0, width - width / 2f, height, blue);
        return bitmap;
    }

    public static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality = 95)
    {
        using var data = bitmap.Encode(format, quality);
        return data.ToArray();
    }

    public static byte[] Png(int width = 40, int height = 20, bool alpha = false) { using var b = Halves(width, height, alpha); return Encode(b, SKEncodedImageFormat.Png); }
    public static byte[] Jpeg(int width = 40, int height = 20) { using var b = Halves(width, height); return Encode(b, SKEncodedImageFormat.Jpeg); }
    public static byte[] Webp(int width = 40, int height = 20) { using var b = Halves(width, height); return Encode(b, SKEncodedImageFormat.Webp, 90); }

    /// <summary>A JPEG with an APP1 Exif block right after SOI: GPS latitude, an image description and an orientation.</summary>
    public static byte[] JpegWithExif(int width, int height, ushort orientation)
    {
        var jpeg = Jpeg(width, height);
        var exif = ExifBlock(orientation);
        var segment = new List<byte> { 0xFF, 0xE1 };
        segment.AddRange(BigEndian((ushort)(exif.Length + 2)));
        segment.AddRange(exif);
        return [.. jpeg[..2], .. segment, .. jpeg[2..]];
    }

    // "Exif\0\0", a big-endian TIFF header, IFD0 (ImageDescription, Orientation, GPSInfo) and a GPS IFD (latitude).
    private static byte[] ExifBlock(ushort orientation)
    {
        var description = Encoding.ASCII.GetBytes(Marker + "\0");
        const int ifd0 = 8;
        const int ifd0Size = 2 + 3 * 12 + 4;
        var descriptionAt = ifd0 + ifd0Size;
        var gpsAt = descriptionAt + description.Length + (description.Length % 2);
        const int gpsSize = 2 + 2 * 12 + 4;
        var latitudeAt = gpsAt + gpsSize;

        var tiff = new List<byte>();
        tiff.AddRange("MM"u8.ToArray());
        tiff.AddRange(BigEndian((ushort)42));
        tiff.AddRange(BigEndian((uint)ifd0));
        tiff.AddRange(BigEndian((ushort)3));
        Entry(tiff, 0x010E, 2, (uint)description.Length, BigEndian((uint)descriptionAt));
        Entry(tiff, 0x0112, 3, 1, [.. BigEndian(orientation), 0, 0]);
        Entry(tiff, 0x8825, 4, 1, BigEndian((uint)gpsAt));
        tiff.AddRange(BigEndian((uint)0));
        tiff.AddRange(description);
        if (description.Length % 2 == 1) tiff.Add(0);
        tiff.AddRange(BigEndian((ushort)2));
        Entry(tiff, 0x0001, 2, 2, [(byte)'N', 0, 0, 0]);
        Entry(tiff, 0x0002, 5, 3, BigEndian((uint)latitudeAt));
        tiff.AddRange(BigEndian((uint)0));
        foreach (var (numerator, denominator) in new (uint, uint)[] { (51, 1), (30, 1), (2600, 100) })
        {
            tiff.AddRange(BigEndian(numerator));
            tiff.AddRange(BigEndian(denominator));
        }
        return [.. "Exif\0\0"u8.ToArray(), .. tiff];
    }

    private static void Entry(List<byte> tiff, ushort tag, ushort type, uint count, byte[] value)
    {
        tiff.AddRange(BigEndian(tag));
        tiff.AddRange(BigEndian(type));
        tiff.AddRange(BigEndian(count));
        tiff.AddRange(value);
    }

    /// <summary>A PNG with a tEXt chunk (keyword Comment, the marker) after IHDR.</summary>
    public static byte[] PngWithText()
    {
        var png = Png();
        var ihdrEnd = 8 + 4 + 4 + 13 + 4;
        return [.. png[..ihdrEnd], .. Chunk("tEXt", [.. "Comment\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(Marker)]), .. png[ihdrEnd..]];
    }

    /// <summary>A PNG whose header claims <paramref name="width"/> × <paramref name="height"/> over a tiny image's data.</summary>
    public static byte[] PngClaiming(int width, int height)
    {
        var png = Png(4, 4);
        var header = png[16..29];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        return [.. png[..8], .. Chunk("IHDR", header), .. png[33..]];
    }

    /// <summary>A PNG of random black and white pixels, one bit each. With all colors it takes several times as much.</summary>
    public static byte[] Noise(int size)
    {
        var random = new Random(1);
        var row = new byte[(size + 7) / 8 + 1];
        using var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < size; y++)
            {
                random.NextBytes(row);
                row[0] = 0;   // No filter
                zlib.Write(row);
            }
        }
        return [.. Png(4, 4)[..8], .. Chunk("IHDR", [.. BigEndian((uint)size), .. BigEndian((uint)size), 1, 0, 0, 0, 0]), .. Chunk("IDAT", data.ToArray()), .. Chunk("IEND", [])];
    }

    /// <summary>The chunk types of a PNG, in order.</summary>
    public static List<string> PngChunks(byte[] png)
    {
        var types = new List<string>();
        for (var at = 8; at + 8 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            types.Add(Encoding.ASCII.GetString(png, at + 4, 4));
            at += 12 + length;
        }
        return types;
    }

    /// <summary>The marker bytes (0xE0 APP0, 0xE1 APP1, 0xFE COM, ...) of a JPEG's segments before its image data.</summary>
    public static List<byte> JpegMarkers(byte[] jpeg)
    {
        var markers = new List<byte>();
        for (var at = 2; at + 4 <= jpeg.Length && jpeg[at] == 0xFF;)
        {
            var marker = jpeg[at + 1];
            markers.Add(marker);
            if (marker == 0xDA) break;
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        }
        return markers;
    }

    /// <summary>
    /// A 4 × 4 GIF with two frames: red, then blue. LZW with a clear code before every two pixels keeps every code
    /// 3 bits wide, which any decoder reads.
    /// </summary>
    public static byte[] TwoFrameGif()
    {
        var gif = new List<byte>();
        gif.AddRange("GIF89a"u8.ToArray());
        gif.AddRange([4, 0, 4, 0, 0xF1, 0, 0]);                          // 4 × 4, global table of 4 colors
        gif.AddRange([0, 0, 0, 255, 0, 0, 0, 0, 255, 255, 255, 255]);    // black, red, blue, white
        gif.AddRange([0x21, 0xFF, 11, .. "NETSCAPE2.0"u8.ToArray(), 3, 1, 0, 0, 0]);
        foreach (var index in new byte[] { 1, 2 })
        {
            gif.AddRange([0x21, 0xF9, 4, 0x04, 10, 0, 0, 0]);             // 0.1 s, keep the frame
            gif.AddRange([0x2C, 0, 0, 0, 0, 4, 0, 4, 0, 0]);
            gif.Add(2);                                                   // LZW minimum code size
            var data = Lzw(Enumerable.Repeat(index, 16).ToArray());
            gif.Add((byte)data.Length);
            gif.AddRange(data);
            gif.Add(0);
        }
        gif.Add(0x3B);
        return [.. gif];
    }

    private static byte[] Lzw(byte[] pixels)
    {
        const int clear = 4, end = 5;
        var codes = new List<int>();
        for (var i = 0; i < pixels.Length; i++)
        {
            if (i % 2 == 0) codes.Add(clear);
            codes.Add(pixels[i]);
        }
        codes.Add(end);
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var code in codes)
        {
            buffer |= code << bits;
            bits += 3;
            while (bits >= 8) { bytes.Add((byte)(buffer & 0xFF)); buffer >>= 8; bits -= 8; }
        }
        if (bits > 0) bytes.Add((byte)buffer);
        return [.. bytes];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        return [.. BigEndian((uint)data.Length), .. typeBytes, .. data, .. BigEndian(Crc32([.. typeBytes, .. data]))];
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private static byte[] BigEndian(ushort value) { var b = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, value); return b; }
    private static byte[] BigEndian(uint value) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, value); return b; }

    /// <summary>The color at a pixel of an encoded image.</summary>
    public static SKColor PixelAt(byte[] image, int x, int y)
    {
        using var bitmap = SKBitmap.Decode(image);
        return bitmap.GetPixel(x, y);
    }

    public static bool IsReddish(SKColor c) => c.Red > 180 && c.Blue < 90;
    public static bool IsBluish(SKColor c) => c.Blue > 180 && c.Red < 90;
}
