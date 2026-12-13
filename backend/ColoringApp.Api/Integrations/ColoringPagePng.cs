using System.Buffers.Binary;
using System.IO.Compression;
using StbImageSharp;

namespace ColoringApp.Api.Integrations;

internal static class ColoringPagePng
{
    public const int Width = 1024;
    public const int Height = 1536;
    public const int ByteLimit = 16 * 1024 * 1024;
    public const int ThumbnailWidth = 256;
    public const int ThumbnailHeight = 384;
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static void Verify(byte[] png) => Decode(png, ColorComponents.Default);

    public static byte[] CreateThumbnail(byte[] png, CancellationToken cancellationToken)
    {
        var image = Decode(png, ColorComponents.RedGreenBlueAlpha);
        const int scale = Width / ThumbnailWidth;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            Span<byte> scanline = stackalloc byte[1 + ThumbnailWidth * 3];
            scanline[0] = 0; // Unfiltered RGB scanline.
            for (var y = 0; y < ThumbnailHeight; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < ThumbnailWidth; x++)
                {
                    var red = 0;
                    var green = 0;
                    var blue = 0;
                    for (var dy = 0; dy < scale; dy++)
                    {
                        var offset = ((y * scale + dy) * Width + x * scale) * 4;
                        for (var dx = 0; dx < scale; dx++, offset += 4)
                        {
                            var alpha = image.Data[offset + 3];
                            var white = (255 - alpha) * 255;
                            red += image.Data[offset] * alpha + white;
                            green += image.Data[offset + 1] * alpha + white;
                            blue += image.Data[offset + 2] * alpha + white;
                        }
                    }

                    // Average each source block on white so thin strokes remain visible.
                    const int divisor = scale * scale * 255;
                    scanline[1 + x * 3] = (byte)((red + divisor / 2) / divisor);
                    scanline[2 + x * 3] = (byte)((green + divisor / 2) / divisor);
                    scanline[3 + x * 3] = (byte)((blue + divisor / 2) / divisor);
                }
                zlib.Write(scanline);
            }
        }

        using var thumbnail = new MemoryStream();
        thumbnail.Write(Signature);
        Span<byte> header = [0, 0, 0, 0, 0, 0, 0, 0, 8, 2, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(header, ThumbnailWidth);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], ThumbnailHeight);
        WriteChunk(thumbnail, "IHDR"u8, header);
        WriteChunk(thumbnail, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(thumbnail, "IEND"u8, []);
        return thumbnail.ToArray();
    }

    private static ImageResult Decode(byte[] png, ColorComponents components)
    {
        if (png.Length is < 45 or > ByteLimit || !png.AsSpan(0, 8).SequenceEqual(Signature) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) != 13 ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)) != Width ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)) != Height ||
            !HasCompleteStaticImage(png))
        {
            throw new InvalidDataException();
        }

        var decoded = ImageResult.FromMemory(png, components);
        if (decoded.Width != Width || decoded.Height != Height)
        {
            throw new InvalidDataException();
        }
        return decoded;
    }

    // The decoder stops at the first image. Require complete chunks and one static PNG.
    private static bool HasCompleteStaticImage(ReadOnlySpan<byte> png)
    {
        var offset = Signature.Length;
        var hasImageData = false;
        while (png.Length - offset >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png[offset..]);
            if (length > png.Length - offset - 12)
            {
                return false;
            }

            var chunk = png.Slice(offset + 4, (int)length + 4);
            offset += (int)length + 12;
            if (~UpdateChecksum(uint.MaxValue, chunk) != BinaryPrimitives.ReadUInt32BigEndian(png[(offset - 4)..]))
            {
                return false;
            }

            var type = chunk[..4];
            if (type.SequenceEqual("acTL"u8))
            {
                return false;
            }
            if (type.SequenceEqual("IDAT"u8))
            {
                hasImageData = true;
            }
            if (type.SequenceEqual("IEND"u8))
            {
                return hasImageData && length == 0 && offset == png.Length;
            }
        }
        return false;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        output.Write(word);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~UpdateChecksum(UpdateChecksum(uint.MaxValue, type), data));
        output.Write(word);
    }

    private static uint UpdateChecksum(uint checksum, ReadOnlySpan<byte> chunk)
    {
        foreach (var value in chunk)
        {
            checksum ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                checksum = (checksum & 1) == 0 ? checksum >> 1 : (checksum >> 1) ^ 0xedb88320u;
            }
        }
        return checksum;
    }
}
