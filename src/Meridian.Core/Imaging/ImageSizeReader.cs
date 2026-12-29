using System.Buffers.Binary;

namespace Meridian.Core.Imaging;

/// <summary>Reads the pixel size from a PNG, JPEG, GIF or BMP header without decoding the image.</summary>
public static class ImageSizeReader
{
    public static (int Width, int Height)? TryRead(ReadOnlySpan<byte> d)
    {
        (int, int)? result = null;
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G')
            result = (BinaryPrimitives.ReadInt32BigEndian(d[16..]), BinaryPrimitives.ReadInt32BigEndian(d[20..]));
        else if (d.Length >= 10 && d[0] == (byte)'G' && d[1] == (byte)'I' && d[2] == (byte)'F')
            result = (BinaryPrimitives.ReadUInt16LittleEndian(d[6..]), BinaryPrimitives.ReadUInt16LittleEndian(d[8..]));
        else if (d.Length >= 26 && d[0] == (byte)'B' && d[1] == (byte)'M')
            result = BinaryPrimitives.ReadInt32LittleEndian(d[14..]) == 12
                ? (BinaryPrimitives.ReadUInt16LittleEndian(d[18..]), BinaryPrimitives.ReadUInt16LittleEndian(d[20..]))
                : (BinaryPrimitives.ReadInt32LittleEndian(d[18..]), Math.Abs(Math.Max(-int.MaxValue, BinaryPrimitives.ReadInt32LittleEndian(d[22..]))));
        else if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8)
            result = Jpeg(d);
        return result is { Item1: > 0, Item2: > 0 } ? result : null;
    }

    /// <summary>The size as the picture is shown, with the camera's rotation applied.</summary>
    public static (int Width, int Height)? TryReadOriented(ReadOnlySpan<byte> d) =>
        TryRead(d) is not { } size ? null
        : ExifOrientation.SwapsAxes(ExifOrientation.Read(d)) ? (size.Height, size.Width) : size;

    private static (int, int)? Jpeg(ReadOnlySpan<byte> d)
    {
        var i = 2;
        while (i + 3 < d.Length)
        {
            if (d[i] != 0xFF) return null;
            var marker = d[i + 1];
            if (marker == 0xFF) { i++; continue; }                                   // fill byte
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD9) { i += 2; continue; } // no length
            var length = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
                return i + 8 < d.Length
                    ? ((int)BinaryPrimitives.ReadUInt16BigEndian(d[(i + 7)..]), (int)BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]))
                    : null;
            if (length < 2) return null;
            i += 2 + length;
        }
        return null;
    }
}
